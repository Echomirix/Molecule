import {pool} from '../db.js';
import {HttpError} from '../middleware.js';
import {config, PENDING_GRACE_MS} from '../config.js';
import type {CallKind, CallRow, CallStatus} from '../types.js';
// 走广播门面而非 wsHub:后者依赖 Node 专有的 ws 包,直接 import 会拖进 Workers 构建
import {broadcastCallCancel, broadcastCallCreated, broadcastQueueUpdated} from '../broadcast.js';

function rowToCall(r: any): CallRow {
    return {
        id: String(r.id),
        classid: r.classid,
        teacher_id: r.teacher_id,
        kind: r.kind === 'notice' ? 'notice' : 'call',
        student_name: r.student_name ?? '',
        content: r.content ?? '',
        reason: r.reason,
        location: r.location,
        teacher_name: r.teacher_name,
        status: r.status,
        created_at: r.created_at instanceof Date ? r.created_at.toISOString() : String(r.created_at),
        pushed_at: r.pushed_at instanceof Date ? r.pushed_at.toISOString() : (r.pushed_at ? String(r.pushed_at) : null),
        played_at: r.played_at instanceof Date ? r.played_at.toISOString() : (r.played_at ? String(r.played_at) : null),
        cancelled_at: r.cancelled_at instanceof Date ? r.cancelled_at.toISOString() : (r.cancelled_at ? String(r.cancelled_at) : null),
    };
}

/** 创建呼叫/通知:进入 pending,8 秒后转 queued 并推送 S 端 */
export async function createCall(params: {
    classid: string;
    teacherId: string;
    teacherName: string;
    kind: CallKind;
    studentName: string;
    content: string;
    reason: string;
    location: string;
}): Promise<CallRow> {
    const pendingExpireAt = new Date(Date.now() + PENDING_GRACE_MS);
    const {rows} = await pool.query(
        `INSERT INTO calls (classid, teacher_id, kind, student_name, content, reason, location, teacher_name, status,
                            pending_expire_at)
         VALUES ($1, $2, $3, $4, $5, $6, $7, $8, 'pending', $9) RETURNING *`,
        [
            params.classid, params.teacherId, params.kind, params.studentName, params.content,
            params.reason, params.location, params.teacherName, pendingExpireAt,
        ],
    );
    const call = rowToCall(rows[0]);

    // 8 秒后仍为 pending 则转 queued 并推送(方案 §8.2 反悔期)
    schedulePendingFinalize(call.id, 'pending 转 queued');

    return call;
}

/**
 * 安排"反悔期到期"处理。
 *
 * - server:用 setTimeout 精确触发,推送最及时;
 * - serverless:边缘平台没有长驻进程,定时器不可用 —— 交由 finalizeExpiredPending
 *   在读取时懒计算(见 /api/player/sync)。两条路径都以 status='pending' 为条件,
 *   同时生效也不会重复处理。
 */
function schedulePendingFinalize(callId: string, label: string): void {
    if (config.runtime !== 'server') return;
    setTimeout(() => {
        finalizePending(callId).catch((err) => console.error(`[calls] ${label}失败:`, err));
    }, PENDING_GRACE_MS);
}

/**
 * 反悔期懒计算:把已过期的 pending 批量转 queued 并推送。
 *
 * serverless 下这是唯一的转队路径(没有 setTimeout);server 下可作为定时器的兜底。
 * 传入 classid 时只处理该教室,供 S 端轮询时顺手推进自己的队列。
 */
export async function finalizeExpiredPending(classid?: string): Promise<CallRow[]> {
    const params: unknown[] = [];
    let scope = '';
    if (classid) {
        params.push(classid);
        scope = ` AND classid = $${params.length}`;
    }
    // 时间下界由应用层算好(D1/SQLite 没有 now())。
    // 同一个占位符复用两次:PostgreSQL 与 SQLite 的编号参数都允许这样写。
    params.push(new Date());
    const nowParam = `$${params.length}`;

    const {rows} = await pool.query(
        `UPDATE calls
         SET status = 'queued',
             pushed_at = ${nowParam}
         WHERE status = 'pending'
           AND pending_expire_at IS NOT NULL
           AND pending_expire_at <= ${nowParam}${scope} RETURNING *`,
        params,
    );
    const calls = rows.map(rowToCall);
    for (const call of calls) {
        broadcastCallCreated(call);
        broadcastQueueUpdated(call.classid);
    }

    return calls;
}

/**
 * S 端轮询:since 之后被撤销的呼叫 id。
 *
 * 用途是让"正在播报的那条"在撤销后停下 —— WebSocket 模式下靠 call.cancel 推送,
 * 轮询模式下这是唯一的发现途径。since 为空(首次同步)时只回看最近 5 分钟,
 * 避免把陈年历史一次拉出来。
 */
export async function listCancelledSince(classid: string, since: Date | null): Promise<string[]> {
    // since 为空(首次同步)时回看最近 5 分钟。
    // 下界在应用层算好 —— D1/SQLite 没有 now() - interval 这种写法。
    const from = since ?? new Date(Date.now() - 5 * 60_000);
    const {rows} = await pool.query(
        `SELECT id
         FROM calls
         WHERE classid = $1
           AND status = 'cancelled'
           AND cancelled_at IS NOT NULL
           AND cancelled_at > $2
         ORDER BY cancelled_at DESC
         LIMIT 50`,
        [classid, from],
    );
    return rows.map((r) => String(r.id));
}

/** 8 秒反悔期到期:若仍 pending,转 queued,推送 S 端与 C 端 */
export async function finalizePending(callId: string): Promise<void> {
    const {rows} = await pool.query(
        `UPDATE calls
         SET status = 'queued',
             pushed_at = $2
         WHERE id = $1
           AND status = 'pending' RETURNING *`,
        [callId, new Date()],
    );
    if (rows.length === 0) return; // 已被撤销或已处理
    const call = rowToCall(rows[0]);
    broadcastCallCreated(call);
    broadcastQueueUpdated(call.classid);
}

/** 服务器重启恢复:扫描 pending 到期未处理的记录,批量转 queued;未到期的重设定时器 */
export async function recoverPending(): Promise<void> {
    // 边缘环境没有"进程启动"这一事件,也不存在定时器;
    // 已到期的 pending 由 finalizeExpiredPending 在读取时懒计算,无需启动恢复。
    if (config.runtime !== 'server') return;

    // 已到期 -> 转 queued 并推送(时间下界应用层算好)
    const now = new Date();
    const {rows: expired} = await pool.query(
        `UPDATE calls
         SET status = 'queued',
             pushed_at = $1
         WHERE status = 'pending'
           AND pending_expire_at <= $1 RETURNING *`,
        [now],
    );
    for (const r of expired) {
        const call = rowToCall(r);
        broadcastCallCreated(call);
        broadcastQueueUpdated(call.classid);
    }
    // 未到期 -> 重设定时器
    const {rows: pending} = await pool.query(
        `SELECT id, pending_expire_at
         FROM calls
         WHERE status = 'pending'
           AND pending_expire_at > $1`,
        [now],
    );
    for (const r of pending) {
        const delay = Math.max(0, new Date(r.pending_expire_at).getTime() - Date.now());
        setTimeout(() => {
            finalizePending(String(r.id)).catch((err) => console.error('[calls] 恢复后 pending 转 queued 失败:', err));
        }, delay);
    }
    if (expired.length || pending.length) {
        console.log(`[calls] pending 恢复:到期 ${expired.length} 条转队列,${pending.length} 条重设定时器`);
    }
}

/** 撤销呼叫:仅本人(pending/queued/playing);playing 时通知 S 端立即停止 */
export async function cancelCall(params: {
    callId: string;
    teacherId: string;
}): Promise<CallRow> {
    const {rows} = await pool.query(`SELECT *
                                     FROM calls
                                     WHERE id = $1`, [params.callId]);
    if (rows.length === 0) throw new HttpError(404, '呼叫不存在');
    const existing = rowToCall(rows[0]);
    if (existing.teacher_id !== params.teacherId) throw new HttpError(403, '只能撤销自己发起的呼叫');
    if (existing.status === 'played' || existing.status === 'cancelled') {
        throw new HttpError(409, '该呼叫已播报完成或已撤销');
    }
    const {rows: updated} = await pool.query(
        `UPDATE calls
         SET status = 'cancelled',
             cancelled_at = $2
         WHERE id = $1 RETURNING *`,
        [params.callId, new Date()],
    );
    const call = rowToCall(updated[0]);
    if (existing.status === 'playing') {
        broadcastCallCancel(call); // 通知 S 端立即停止并播撤销提示音
    }
    broadcastQueueUpdated(call.classid);
    return call;
}

/** 读取单条记录(供路由做权限校验) */
export async function getCall(callId: string): Promise<CallRow> {
    const {rows} = await pool.query(`SELECT *
                                     FROM calls
                                     WHERE id = $1`, [callId]);
    if (rows.length === 0) throw new HttpError(404, '记录不存在');
    return rowToCall(rows[0]);
}

/**
 * 重复播报:把已播/已撤销的历史记录重置为 pending,重新走 8 秒反悔期后入队推送。
 * 复用同一条记录(不复制数据),历史里该条的 played_at 会被清空。
 */
export async function requeueCall(callId: string): Promise<CallRow> {
    const existing = await getCall(callId);
    if (existing.status === 'pending' || existing.status === 'queued' || existing.status === 'playing') {
        throw new HttpError(409, '该条已在队列中,无需重复播报');
    }

    const pendingExpireAt = new Date(Date.now() + PENDING_GRACE_MS);
    const {rows} = await pool.query(
        `UPDATE calls
         SET status = 'pending',
             pending_expire_at = $2,
             pushed_at         = NULL,
             played_at         = NULL,
             cancelled_at      = NULL
         WHERE id = $1 RETURNING *`,
        [callId, pendingExpireAt],
    );
    const call = rowToCall(rows[0]);

    schedulePendingFinalize(call.id, '重复播报转队列');

    broadcastQueueUpdated(call.classid);
    return call;
}

/** 查询队列/历史,分页 */
export async function listCalls(params: {
    classid: string;
    status?: CallStatus | CallStatus[];
    page: number;
    pageSize: number;
}): Promise<{ items: CallRow[]; total: number; page: number; page_size: number }> {
    const statuses = params.status ? (Array.isArray(params.status) ? params.status : [params.status]) : null;
    const where: string[] = ['classid = $1'];
    const values: unknown[] = [params.classid];
    if (statuses && statuses.length > 0) {
        // 展开成 IN ($2,$3,…),而不是 PostgreSQL 的 = ANY($n::call_status[]):
        // 数组参数与自定义枚举类型都是 PG 专有,D1/SQLite 执行不了
        const placeholders = statuses.map((_, i) => `$${values.length + 1 + i}`).join(', ');
        where.push(`status IN (${placeholders})`);
        values.push(...statuses);
    }
    const whereSql = where.join(' AND ');

    // CAST(... AS INTEGER) 而非 ::int —— 前者两端通用
    const {rows: countRows} = await pool.query(`SELECT CAST(count(*) AS INTEGER) AS total
                                                FROM calls
                                                WHERE ${whereSql}`, values);
    const total = countRows[0].total;

    const offset = (params.page - 1) * params.pageSize;
    const {rows} = await pool.query(
        `SELECT *
         FROM calls
         WHERE ${whereSql}
         ORDER BY created_at DESC, id DESC LIMIT $${values.length + 1}
         OFFSET $${values.length + 2}`,
        [...values, params.pageSize, offset],
    );
    return {
        items: rows.map(rowToCall),
        total,
        page: params.page,
        page_size: params.pageSize,
    };
}

/** 队列页专用:未播(pending+queued+playing)按入队顺序 */
export async function listQueue(classid: string): Promise<CallRow[]> {
    const {rows} = await pool.query(
        `SELECT *
         FROM calls
         WHERE classid = $1
           AND status IN ('pending', 'queued', 'playing')
         ORDER BY created_at ASC, id ASC`,
        [classid],
    );
    return rows.map(rowToCall);
}

/** S 端拉取待播(queued)列表补播 */
export async function listQueued(classid: string): Promise<CallRow[]> {
    const {rows} = await pool.query(
        `SELECT *
         FROM calls
         WHERE classid = $1
           AND status = 'queued'
         ORDER BY created_at ASC, id ASC`,
        [classid],
    );
    return rows.map(rowToCall);
}

/** S 端上报:开始播报某条 */
export async function markPlaying(callId: string, classid: string): Promise<void> {
    await pool.query(
        `UPDATE calls
         SET status = 'playing'
         WHERE id = $1
           AND classid = $2
           AND status = 'queued'`,
        [callId, classid],
    );
    broadcastQueueUpdated(classid);
}

/** S 端上报:播报完成 */
export async function markPlayed(callId: string, classid: string): Promise<void> {
    // 条件放宽到 ('playing','queued'):
    // S 端的 call.playing 上报可能因 WebSocket 未就绪而丢失(ServerClient 会静默返回),
    // 此时服务端仍认为该条是 queued。若这里严格要求 status='playing',
    // 播完的呼叫就既不更新也不广播,永远停在"待播" —— 这正是"队列不更新,
    // 只有发下一条广播时才刷新"的成因。S 端明确报了 played,就应当落库并广播。
    const {rows} = await pool.query(
        `UPDATE calls
         SET status = 'played',
             played_at = $3
         WHERE id = $1
           AND classid = $2
           AND status IN ('playing', 'queued') RETURNING classid`,
        [callId, classid, new Date()],
    );
    if (rows.length > 0) broadcastQueueUpdated(rows[0].classid);
}

/** S 端上线:重置该教室所有 playing -> queued(防崩溃遗留卡死) */
export async function resetPlayingOnConnect(classid: string): Promise<void> {
    const {rowCount} = await pool.query(
        `UPDATE calls
         SET status = 'queued'
         WHERE classid = $1
           AND status = 'playing'`,
        [classid],
    );
    // 播放中的条目被退回队列,C 端显示也要跟着变
    if ((rowCount ?? 0) > 0) broadcastQueueUpdated(classid);
}

/** playing 超时回退:30 秒未确认 played -> queued(方案 §6) */
export async function recoverPlayingTimeout(): Promise<number> {
    const {rows} = await pool.query(
        `UPDATE calls
         SET status = 'queued'
         WHERE status = 'playing'
           AND pushed_at IS NOT NULL
           AND pushed_at < $1
         RETURNING classid`,
        // 30 秒前的时间点,应用层算好(D1/SQLite 没有 now() - interval)
        [new Date(Date.now() - 30_000)],
    );
    // 回退会让条目重新出现在 C 端队列里,逐教室广播
    for (const r of rows) broadcastQueueUpdated(r.classid);
    return rows.length;
}

/** 30 天历史清理(仅已播/已撤销) */
export async function cleanupHistory(): Promise<number> {
    const {rowCount} = await pool.query(
        `DELETE
         FROM calls
         WHERE status IN ('played', 'cancelled')
           AND created_at < $1`,
        // 30 天前的时间点,应用层算好
        [new Date(Date.now() - 30 * 24 * 60 * 60_000)],
    );
    return rowCount ?? 0;
}
