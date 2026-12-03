import {pool} from '../db.js';
import {S_ONLINE_WINDOW_MS} from '../config.js';

/**
 * 教室播报端在线状态(持久化)。
 *
 * 原实现是 wsHub 里的内存连接注册表,只在 WebSocket 模式下成立 —— 进程内有连接即在线。
 * 边缘/轮询模式下 教室播报端没有长连接,"最近一次拉取时间"才是它存在的依据;而且内存状态
 * 在 Serverless 中根本不复存在。因此统一改为 classrooms.last_seen_at:
 * 两种模式共用一套判定,也顺带让服务端具备横向扩容的能力。
 *
 * 注意:在线窗口的比较在应用层算成时间戳下界(见 onlineThreshold),
 * 而不是在 SQL 里写 now() - interval —— D1/SQLite 没有这些函数。
 */

/**
 * 在线判定的时间下界:last_seen_at 早于它即视为离线。
 * 应用层算好再传参,两种运行时的 SQL 就完全一致了。
 */
function onlineThreshold(): Date {
    return new Date(Date.now() - S_ONLINE_WINDOW_MS);
}

/** 刷新 教室播报端活跃时间(WebSocket 建连/心跳、轮询拉取时调用) */
export async function touchClassroom(classid: string): Promise<void> {
    await pool.query(`UPDATE classrooms
                      SET last_seen_at = $2
                      WHERE classid = $1`, [classid, new Date()]);
}

/** 单个教室是否在线 */
export async function isOnline(classid: string): Promise<boolean> {
    const {rows} = await pool.query(
        `SELECT 1
         FROM classrooms
         WHERE classid = $1
           AND last_seen_at IS NOT NULL
           AND last_seen_at > $2`,
        [classid, onlineThreshold()],
    );
    return rows.length > 0;
}

/** 全部在线教室:列表接口一次查完,避免逐条 isOnline 造成的 N+1 */
export async function listOnlineClassids(): Promise<Set<string>> {
    const {rows} = await pool.query(
        `SELECT classid
         FROM classrooms
         WHERE last_seen_at IS NOT NULL
           AND last_seen_at > $1`,
        [onlineThreshold()],
    );
    return new Set<string>(rows.map((r) => String(r.classid)));
}
