import type {WebSocket} from 'ws';
import {pool} from '../db.js';
import type {CallRow} from '../types.js';

// ---- 连接注册表 ----
// S 端:一个教室一个(或多)连接
const sClients = new Map<string, Set<WebSocket>>();
// C 端:一个教师多设备连接
const cClients = new Map<string, Set<WebSocket>>();

export function registerS(classid: string, ws: WebSocket): void {
    if (!sClients.has(classid)) sClients.set(classid, new Set());
    sClients.get(classid)!.add(ws);
}

export function unregisterS(classid: string, ws: WebSocket): void {
    const set = sClients.get(classid);
    if (set) {
        set.delete(ws);
        if (set.size === 0) sClients.delete(classid);
    }
}

export function registerC(teacherId: string, ws: WebSocket): void {
    if (!cClients.has(teacherId)) cClients.set(teacherId, new Set());
    cClients.get(teacherId)!.add(ws);
}

export function unregisterC(teacherId: string, ws: WebSocket): void {
    const set = cClients.get(teacherId);
    if (set) {
        set.delete(ws);
        if (set.size === 0) cClients.delete(teacherId);
    }
}

// 在线判定已迁至 services/presence.ts(基于 classrooms.last_seen_at 的持久化判定):
// 轮询模式下 S 端没有长连接,内存注册表无法体现其存在;Serverless 环境更没有进程内存可用。
// 下面的 sClients 仍用于 WebSocket 推送,但不再作为"是否在线"的依据。

function send(ws: WebSocket, msg: unknown): void {
    if (ws.readyState === ws.OPEN) {
        ws.send(JSON.stringify(msg));
    }
}

// ---- 消息广播 ----

/** 推送给教室 S 端:新呼叫入队 */
export function broadcastCallCreated(call: CallRow): void {
    const set = sClients.get(call.classid);
    if (set) {
        for (const ws of set) send(ws, {type: 'call.created', call});
    }
}

/** 推送给教室 S 端:撤销(播放中立即停止) */
export function broadcastCallCancel(call: CallRow): void {
    const set = sClients.get(call.classid);
    if (set) {
        for (const ws of set) send(ws, {type: 'call.cancel', call});
    }
}

/**
 * 推送给教室 S 端:播放器指令(远程"确认下课"/"确认上课")。
 * action: dismiss=确认下课(释放播报) | on_class=确认上课(停止并回到静默)
 */
export function broadcastPlayerCommand(classid: string, action: 'dismiss' | 'on_class'): void {
    const set = sClients.get(classid);
    if (set) {
        for (const ws of set) send(ws, {type: 'player.command', action});
    }
}

/** 推送给授权该教室的所有 C 端:队列变化(异步,fire-and-forget) */
export function broadcastQueueUpdated(classid: string): void {
    void (async () => {
        try {
            const {rows} = await pool.query(
                `SELECT teacher_id
                 FROM teacher_classroom
                 WHERE classroom_id = $1`,
                [classid],
            );
            for (const r of rows) {
                const set = cClients.get(r.teacher_id);
                if (set) {
                    for (const ws of set) send(ws, {type: 'queue.updated', classid});
                }
            }
        } catch (err) {
            console.error('[wsHub] 队列广播失败:', err);
        }
    })();
}
