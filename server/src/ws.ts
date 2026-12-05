import type {IncomingMessage, Server} from 'node:http';
import {WebSocket, WebSocketServer} from 'ws';
import {pool} from './db.js';
import {registerC, registerS, unregisterC, unregisterS,} from './services/wsHub.js';
import {expireOldCalls, listQueued, markPlayed, markPlaying, resetPlayingOnConnect,} from './services/calls.js';
import {ensureClassroom} from './services/classrooms.js';
import {touchClassroom} from './services/presence.js';

/**
 * WebSocket 中转:
 *  - 教师端连接:  /ws?token=<teacher_token>   鉴权后按教师注册,接收队列推送
 *  - 教室播报端连接:  /ws?classid=<classid>       校验教室存在后按教室注册,接收 call.created/cancel
 */
export function attachWebSocket(server: Server): WebSocketServer {
    const wss = new WebSocketServer({noServer: true});

    server.on('upgrade', (req: IncomingMessage, socket, head) => {
        const url = new URL(req.url ?? '', 'http://localhost');
        if (url.pathname !== '/ws') {
            socket.destroy();
            return;
        }
        const token = url.searchParams.get('token');
        const classid = url.searchParams.get('classid');

        // 区分 C / S
        if (classid) {
            handleSUpgrade(req, socket, head, classid, wss);
        } else if (token) {
            handleCUpgrade(req, socket, head, token, wss);
        } else {
            socket.destroy();
        }
    });

    wss.on('connection', (ws, req) => {
        const meta = (ws as any)._meta as { kind: 's' | 'c'; classid?: string; teacherId?: string };
        if (!meta) {
            ws.close(4000, '未识别连接');
            return;
        }
        // 心跳标记:收到协议层 Pong 即视为存活(判定与清理见 startHeartbeat)。
        // ws 库不会自动维护这个标记,必须自己挂 pong 监听。
        (ws as any).isAlive = true;
        ws.on('pong', () => {
            (ws as any).isAlive = true;
        });

        if (meta.kind === 's') {
            handleSConnection(ws, meta.classid!);
        } else {
            handleCConnection(ws, meta.teacherId!);
        }
    });

    return wss;
}

function handleSUpgrade(req: IncomingMessage, socket: any, head: Buffer, classid: string, wss: WebSocketServer): void {
    void (async () => {
        // 校验 classid 为合法 UUID;不存在则自动注册(教室播报端首次连接即登记教室)
        if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(classid)) {
            socket.write('HTTP/1.1 400 Bad Request\r\n\r\n');
            socket.destroy();
            return;
        }
        await ensureClassroom(classid);
        wss.handleUpgrade(req, socket, head, (ws) => {
            (ws as any)._meta = {kind: 's', classid};
            wss.emit('connection', ws, req);
        });
    })().catch((err) => {
        console.error('[ws] S 升级处理失败:', err);
        socket.destroy();
    });
}

function handleCUpgrade(req: IncomingMessage, socket: any, head: Buffer, token: string, wss: WebSocketServer): void {
    void (async () => {
        const {rows} = await pool.query(
            `SELECT t.id, t.disabled
             FROM teacher_tokens tk
                      JOIN teachers t ON t.id = tk.teacher_id
             WHERE tk.token = $1`,
            [token],
        );
        if (rows.length === 0 || rows[0].disabled) {
            socket.write('HTTP/1.1 401 Unauthorized\r\n\r\n');
            socket.destroy();
            return;
        }
        wss.handleUpgrade(req, socket, head, (ws) => {
            (ws as any)._meta = {kind: 'c', teacherId: rows[0].id};
            wss.emit('connection', ws, req);
        });
    })();
}

function handleSConnection(ws: WebSocket, classid: string): void {
    registerS(classid, ws);
    void (async () => {
        await touchClassroom(classid); // 建连即刷新在线时间(在线判定见 services/presence.ts)
        await expireOldCalls();
        // 上线时仅回收过期租约，并推送当前 queued 列表补播。
        await resetPlayingOnConnect(classid);
        const queued = await listQueued(classid);
        if (queued.length > 0) {
            ws.send(JSON.stringify({type: 'queue.sync', calls: queued}));
        }
    })().catch((err) => console.error('[ws] S 上线补播失败:', err));

    ws.on('message', (data) => {
        void handleSMessage(ws, classid, data).catch((err) => console.error('[ws] S 消息处理失败:', err));
    });
    ws.on('close', () => unregisterS(classid, ws));
    ws.on('error', () => unregisterS(classid, ws));
}

async function handleSMessage(ws: WebSocket, classid: string, data: any): Promise<void> {
    let msg: any;
    try {
        msg = JSON.parse(data.toString());
    } catch {
        return;
    }
    switch (msg.type) {
        case 'call.playing':
            await markPlaying(String(msg.call_id), classid);
            break;
        case 'call.played':
            await markPlayed(String(msg.call_id), classid);
            break;
        case 'player.status':
            // 教室播报端 30 秒心跳:刷新在线时间。
            // 在线判定已从内存连接注册表改为 classrooms.last_seen_at,
            // 因此这里必须落库 —— 否则只有轮询模式能体现在线,WS 模式反而判为离线。
            await touchClassroom(classid);
            break;
        default:
            break;
    }
}

function handleCConnection(ws: WebSocket, teacherId: string): void {
    registerC(teacherId, ws);
    ws.on('close', () => unregisterC(teacherId, ws));
    ws.on('error', () => unregisterC(teacherId, ws));
    // 教师端只接收推送,不处理上行(除心跳 pong)
    ws.on('message', (data) => {
        try {
            const msg = JSON.parse(data.toString());
            if (msg.type === 'ping') ws.send(JSON.stringify({type: 'pong'}));
        } catch { /* ignore */
        }
    });
}

/**
 * 心跳:每 30 秒对所有连接发一次协议层 Ping,并断开上一轮没回 Pong 的连接。
 *
 * 半开连接(TCP 已断但进程收不到 close,常见于 NAT 超时、代理/防火墙静默丢包、
 * 网线被拔)只能靠这个发现 —— 否则连接会一直留在 wsHub 注册表里,推送发不出去;
 * 同时 教室播报端的 last_seen_at 也不再刷新,在线判定(services/presence.ts)会把它判为离线。
 *
 * 必须在 attachWebSocket 返回后、连接建立前启动(connect 监听已在 attachWebSocket 里挂好)。
 */
export function startHeartbeat(wss: WebSocketServer): NodeJS.Timeout {
    return setInterval(() => {
        for (const ws of wss.clients) {
            if (ws.readyState !== WebSocket.OPEN) continue;
            if ((ws as any).isAlive === false) {
                ws.terminate(); // 连续两轮无响应:直接断开,触发 close → 从注册表移除
                continue;
            }
            (ws as any).isAlive = false;
            ws.ping();
        }
    }, 30_000);
}
