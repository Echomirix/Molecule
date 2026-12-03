import type {WebSocket} from 'ws';
import type {Broadcaster} from '../broadcast.js';
import {pool} from '../db.js';

// ---- 连接注册表 ----
// 教室播报端:一个教室一个(或多)连接
const sClients = new Map<string, Set<WebSocket>>();
// 教师端:一个教师多设备连接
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
// 轮询模式下 教室播报端没有长连接,内存注册表无法体现其存在;Serverless 环境更没有进程内存可用。
// 下面的 sClients 仍用于 WebSocket 推送,但不再作为"是否在线"的依据。

function send(ws: WebSocket, msg: unknown): void {
    if (ws.readyState === ws.OPEN) {
        ws.send(JSON.stringify(msg));
    }
}

/**
 * Broadcaster 的 WebSocket 实现。
 *
 * 由 index.ts 在常驻模式下注入(见 broadcast.ts),边缘模式不注入。
 * 注意:业务层不得 import 本模块 —— 否则会把 Node 专有的 ws 包带进 Workers 构建。
 * 需要广播的模块一律通过 broadcast.ts 的门面调用。
 */
export const wsBroadcaster: Broadcaster = {
    callCreated(call) {
        const set = sClients.get(call.classid);
        if (set) {
            for (const ws of set) send(ws, {type: 'call.created', call});
        }
    },

    callCancel(call) {
        const set = sClients.get(call.classid);
        if (set) {
            for (const ws of set) send(ws, {type: 'call.cancel', call});
        }
    },

    playerCommand(classid, action) {
        const set = sClients.get(classid);
        if (set) {
            for (const ws of set) send(ws, {type: 'player.command', action});
        }
    },

    queueUpdated(classid) {
        // 异步 fire-and-forget:查授权列表要访问数据库,不能阻塞调用方的请求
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
    },
};
