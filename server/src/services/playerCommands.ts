import {pool} from '../db.js';

export type PlayerAction = 'dismiss' | 'on_class';

/**
 * 面向 S 端的指令队列(远程确认上课 / 下课)。
 *
 * 原实现是"写接口 → WebSocket 推送"一步到位,轮询模式下没有推送通道,
 * 因此改为先落库、由 S 端在 /api/player/sync 里拉取,拉取即标记 delivered_at 作为回执。
 * WebSocket 模式下仍然照推(即时到达),落库只是多一层保险 —— 两条通道都只是"让 S 端执行动作",
 * 重复执行是幂等的,不会因为双通道而重复播报。
 */

export async function enqueuePlayerCommand(classid: string, action: PlayerAction): Promise<void> {
    await pool.query(
        `INSERT INTO player_commands (classid, action)
         VALUES ($1, $2)`,
        [classid, action],
    );
}

/** 取出该教室未投递的指令并标记已投递(轮询通道用;UPDATE ... RETURNING 保证取走即回执) */
export async function takePendingCommands(classid: string): Promise<{ id: string; action: PlayerAction }[]> {
    const {rows} = await pool.query(
        `UPDATE player_commands
         SET delivered_at = now()
         WHERE classid = $1
           AND delivered_at IS NULL
         RETURNING id, action`,
        [classid],
    );
    return rows.map((r) => ({id: String(r.id), action: r.action as PlayerAction}));
}

/** 清理已投递的历史指令(定时任务调用,避免表无限增长) */
export async function cleanupPlayerCommands(): Promise<number> {
    const {rowCount} = await pool.query(
        `DELETE
         FROM player_commands
         WHERE delivered_at IS NOT NULL
           AND delivered_at < now() - interval '1 day'`,
    );
    return rowCount ?? 0;
}
