import {pool} from '../db.js';
import {S_ONLINE_WINDOW_MS} from '../config.js';

/**
 * S 端在线状态(持久化)。
 *
 * 原实现是 wsHub 里的内存连接注册表,只在 WebSocket 模式下成立 —— 进程内有连接即在线。
 * 边缘/轮询模式下 S 端没有长连接,"最近一次拉取时间"才是它存在的依据;而且内存状态
 * 在 Serverless 中根本不复存在。因此统一改为 classrooms.last_seen_at:
 * 两种模式共用一套判定,也顺带让服务端具备横向扩容的能力。
 *
 * 注意:时间比较统一用 EXTRACT(EPOCH ...) 的数值形式,而不是 interval 字面量,
 * 便于将来迁移到 SQLite/D1 时保持同一条 SQL。
 */

/** 刷新 S 端活跃时间(WebSocket 建连/心跳、轮询拉取时调用) */
export async function touchClassroom(classid: string): Promise<void> {
    await pool.query(`UPDATE classrooms
                      SET last_seen_at = now()
                      WHERE classid = $1`, [classid]);
}

/** 单个教室是否在线 */
export async function isOnline(classid: string): Promise<boolean> {
    const {rows} = await pool.query(
        `SELECT 1
         FROM classrooms
         WHERE classid = $1
           AND last_seen_at IS NOT NULL
           AND EXTRACT(EPOCH FROM (now() - last_seen_at)) * 1000 < $2`,
        [classid, S_ONLINE_WINDOW_MS],
    );
    return rows.length > 0;
}

/** 全部在线教室:列表接口一次查完,避免逐条 isOnline 造成的 N+1 */
export async function listOnlineClassids(): Promise<Set<string>> {
    const {rows} = await pool.query(
        `SELECT classid
         FROM classrooms
         WHERE last_seen_at IS NOT NULL
           AND EXTRACT(EPOCH FROM (now() - last_seen_at)) * 1000 < $1`,
        [S_ONLINE_WINDOW_MS],
    );
    return new Set<string>(rows.map((r) => String(r.classid)));
}
