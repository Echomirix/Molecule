import type {CallRow} from './types.js';

/**
 * 广播通道门面(与 db.ts 的驱动注入同一模式)。
 *
 * 为什么需要这一层:WebSocket 推送只是"可选优化" —— 轮询模式下 教室播报端靠
 * GET /api/player/sync 拉取、教师端靠前端刷新,没有推送功能依然完整。但 services 层
 * 原本静态 import 了 services/wsHub,而 wsHub 依赖 Node 专有的 ws 包 ——
 * 这会让边缘(Workers)构建直接失败,即使边缘模式根本不推送。
 *
 * 于是把广播抽成注入点:
 * - 常驻模式(server):入口注入 wsHub 实现,推送即时到达;
 * - 边缘模式(serverless):不注入,保持空实现 —— 数据已落库,由轮询投递。
 *
 * 业务代码只调用本模块的 broadcastXxx,不需要知道自己跑在哪。
 */
export interface Broadcaster {
    /** 推送给教室 教室播报端:新呼叫入队 */
    callCreated(call: CallRow): void;

    /** 推送给教室 教室播报端:撤销(播放中立即停止) */
    callCancel(call: CallRow): void;

    /** 推送给教室 教室播报端:播放器指令(dismiss=确认下课 | on_class=确认上课) */
    playerCommand(classid: string, action: 'dismiss' | 'on_class'): void;

    /** 推送给授权该教室的所有 教师端:队列变化 */
    queueUpdated(classid: string): void;
}

/** 空实现:边缘模式使用。没有长连接可推,数据已落库,由轮询同步。 */
const noopBroadcaster: Broadcaster = {
    callCreated: () => {
    },
    callCancel: () => {
    },
    playerCommand: () => {
    },
    queueUpdated: () => {
    },
};

let current: Broadcaster = noopBroadcaster;

/**
 * 注入广播实现。入口在服务启动前调用一次(传 null 恢复空实现)。
 * 未注入时不抛错、不静默丢数据 —— 落库始终是第一位的,推送只是加速。
 */
export function setBroadcaster(b: Broadcaster | null): void {
    current = b ?? noopBroadcaster;
}

export function hasQueuePush(): boolean {
    return current !== noopBroadcaster;
}

export function broadcastCallCreated(call: CallRow): void {
    current.callCreated(call);
}

export function broadcastCallCancel(call: CallRow): void {
    current.callCancel(call);
}

export function broadcastPlayerCommand(classid: string, action: 'dismiss' | 'on_class'): void {
    current.playerCommand(classid, action);
}

export function broadcastQueueUpdated(classid: string): void {
    current.queueUpdated(classid);
}
