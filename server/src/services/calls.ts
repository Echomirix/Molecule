import {pool} from '../db.js';
import {HttpError} from '../middleware.js';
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
        playback_revision: Number(r.playback_revision ?? 0),
        playback_id: r.playback_id ?? null,
        playback_started_at: r.playback_started_at instanceof Date ? r.playback_started_at.toISOString() : (r.playback_started_at ?? null),
        playback_heartbeat_at: r.playback_heartbeat_at instanceof Date ? r.playback_heartbeat_at.toISOString() : (r.playback_heartbeat_at ?? null),
        created_at: r.created_at instanceof Date ? r.created_at.toISOString() : String(r.created_at),
        pushed_at: r.pushed_at instanceof Date ? r.pushed_at.toISOString() : (r.pushed_at ? String(r.pushed_at) : null),
        played_at: r.played_at instanceof Date ? r.played_at.toISOString() : (r.played_at ? String(r.played_at) : null),
        cancelled_at: r.cancelled_at instanceof Date ? r.cancelled_at.toISOString() : (r.cancelled_at ? String(r.cancelled_at) : null),
        expired_at: r.expired_at instanceof Date ? r.expired_at.toISOString() : (r.expired_at ? String(r.expired_at) : null),
    };
}

/** 北京时间当天零点对应的 UTC 时刻；上海当前没有夏令时。 */
export function startOfBusinessDay(now = new Date()): Date {
    return new Date(Math.floor((now.getTime() + 8 * 60 * 60_000) / 86_400_000) * 86_400_000 - 8 * 60 * 60_000);
}

/** 原子地结束跨日仍未播完的记录，并通知在线播报端停播。 */
export async function expireOldCalls(now = new Date()): Promise<number> {
    const {rows} = await pool.query(
        `UPDATE calls SET status = 'expired', expired_at = $2
         WHERE status IN ('pending', 'queued', 'playing') AND created_at < $1
         RETURNING *`, [startOfBusinessDay(now), now],
    );
    const classrooms = new Set<string>();
    for (const row of rows) {
        const call = rowToCall(row);
        broadcastCallCancel(call);
        classrooms.add(call.classid);
    }
    for (const id of classrooms) broadcastQueueUpdated(id);
    return rows.length;
}

/** 创建呼叫或通知，立即入队并推送 教室播报端。 */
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
    const {rows} = await pool.query(
        `INSERT INTO calls (classid, teacher_id, kind, student_name, content, reason, location, teacher_name, status,
                            pushed_at)
         VALUES ($1, $2, $3, $4, $5, $6, $7, $8, 'queued', $9) RETURNING *`,
        [
            params.classid, params.teacherId, params.kind, params.studentName, params.content,
            params.reason, params.location, params.teacherName, new Date(),
        ],
    );
    const call = rowToCall(rows[0]);

    broadcastCallCreated(call);
    broadcastQueueUpdated(call.classid);
    return call;
}

/** 升级兼容旧版待处理呼叫。常驻服务启动时恢复全部，轮询时只恢复当前教室。 */
export async function recoverLegacyPending(classid?: string): Promise<void> {
    const params = classid === undefined ? [new Date(), startOfBusinessDay()] : [new Date(), startOfBusinessDay(), classid];
    const scope = classid === undefined ? '' : ' AND classid = $3';
    const {rows} = await pool.query(
        `UPDATE calls
         SET status = 'queued',
             pushed_at = $1,
             pending_expire_at = NULL
         WHERE status = 'pending' AND created_at >= $2${scope} RETURNING *`,
        params,
    );

    const classrooms = new Set<string>();
    for (const row of rows) {
        const call = rowToCall(row);
        broadcastCallCreated(call);
        classrooms.add(call.classid);
    }
    for (const id of classrooms) broadcastQueueUpdated(id);
}

/**
 * 教室播报端轮询:since 之后被撤销的呼叫 id。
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
           AND status IN ('cancelled', 'expired')
           AND COALESCE(cancelled_at, expired_at) > $2
         ORDER BY COALESCE(cancelled_at, expired_at) DESC`,
        [classid, from],
    );
    return rows.map((r) => String(r.id));
}

/** 撤销本人未完成的呼叫，并通知已接收该呼叫的播放器。 */
export async function cancelCall(params: {
    callId: string;
    teacherId: string;
}): Promise<CallRow> {
    const {rows} = await pool.query(`SELECT *
                                     FROM calls
                                     WHERE id = $1`, [params.callId]);
    if (rows.length === 0) throw new HttpError(404, '呼叫不存在');
    if (rows[0].teacher_id !== params.teacherId) throw new HttpError(403, '只能撤销自己发起的呼叫');
    const {rows: updated} = await pool.query(
        `UPDATE calls
         SET status = 'cancelled',
             cancelled_at = $2
         WHERE id = $1
           AND teacher_id = $3
           AND status IN ('pending', 'queued', 'playing') AND created_at >= $4 RETURNING *`,
        [params.callId, new Date(), params.teacherId, startOfBusinessDay()],
    );
    if (updated.length === 0) throw new HttpError(409, '该呼叫已播报完成或已撤销');
    const call = rowToCall(updated[0]);
    broadcastCallCancel(call);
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

/** 当天已播或已撤销的记录才可重新入队。 */
export async function requeueCall(callId: string): Promise<CallRow> {
    const {rows} = await pool.query(
        `UPDATE calls
         SET status = 'queued',
             pending_expire_at = NULL,
             pushed_at         = $2,
             played_at         = NULL,
             cancelled_at      = NULL,
             playback_revision = playback_revision + 1,
             playback_id = NULL,
             playback_started_at = NULL,
             playback_heartbeat_at = NULL
         WHERE id = $1
           AND status IN ('played', 'cancelled') AND created_at >= $3 RETURNING *`,
        [callId, new Date(), startOfBusinessDay()],
    );
    if (rows.length === 0) {
        const existing = await getCall(callId);
        if (new Date(existing.created_at) < startOfBusinessDay() || existing.status === 'expired') {
            throw new HttpError(409, '该记录已过期，不能重复播报');
        }
        throw new HttpError(409, '该条已在队列中,无需重复播报');
    }
    const call = rowToCall(rows[0]);
    broadcastCallCreated(call);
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
           AND status IN ('pending', 'queued', 'playing') AND created_at >= $2
         ORDER BY created_at ASC, id ASC`,
        [classid, startOfBusinessDay()],
    );
    return rows.map(rowToCall);
}

/** 教室播报端拉取待播(queued)列表补播 */
export async function listQueued(classid: string): Promise<CallRow[]> {
    const {rows} = await pool.query(
        `SELECT *
         FROM calls
         WHERE classid = $1
           AND status = 'queued' AND created_at >= $2
         ORDER BY created_at ASC, id ASC`,
        [classid, startOfBusinessDay()],
    );
    return rows.map(rowToCall);
}

export type PlaybackEvent = 'playing' | 'played' | 'heartbeat' | 'interrupted';

/** 原子状态转移使重复回执、撤销及重播后的旧回执不会覆盖新状态。 */
export async function reportPlayback(callId: string, classid: string, event: PlaybackEvent,
                                     playbackId: string | null = null, revision: number | null = null): Promise<{accepted: boolean; status?: string}> {
    const now = new Date();
    const identity = `(playback_id = $4 OR (CAST($4 AS TEXT) IS NULL AND playback_id IS NULL))`;
    const revisionGuard = `(CAST($5 AS INTEGER) IS NULL OR playback_revision = $5)`;
    let sql: string;
    if (event === 'playing') {
        sql = `UPDATE calls SET status = 'playing', playback_id = $4,
               playback_started_at = CASE WHEN status = 'playing' THEN playback_started_at ELSE $3 END,
               playback_heartbeat_at = $3
               WHERE id = $1 AND classid = $2 AND created_at >= $6 AND ${revisionGuard}
               AND (status = 'queued' OR (status = 'playing' AND ${identity}))
               RETURNING status`;
    } else if (event === 'played') {
        // queued 可接受丢失 playing 回执，或超时回队后同一次播放的迟到完成。
        sql = `UPDATE calls SET status = 'played', played_at = $3
               WHERE id = $1 AND classid = $2 AND created_at >= $6 AND ${revisionGuard}
               AND status IN ('queued', 'playing') AND ${identity}
               RETURNING status`;
    } else if (event === 'heartbeat') {
        sql = `UPDATE calls SET playback_heartbeat_at = $3
               WHERE id = $1 AND classid = $2 AND created_at >= $6 AND ${revisionGuard}
               AND status = 'playing' AND ${identity}
               RETURNING status`;
    } else {
        sql = `UPDATE calls SET status = 'queued', playback_id = NULL,
               playback_started_at = NULL, playback_heartbeat_at = NULL
               WHERE id = $1 AND classid = $2 AND created_at >= $5
               AND (CAST($4 AS INTEGER) IS NULL OR playback_revision = $4)
               AND status = 'playing'
               AND (playback_id = $3 OR (CAST($3 AS TEXT) IS NULL AND playback_id IS NULL))
               RETURNING status`;
    }
    const params = event === 'interrupted'
        ? [callId, classid, playbackId, revision, startOfBusinessDay(now)]
        : [callId, classid, now, playbackId, revision, startOfBusinessDay(now)];
    const {rows} = await pool.query(sql, params);
    if (rows.length > 0) {
        if (event !== 'heartbeat') broadcastQueueUpdated(classid);
        return {accepted: true, status: rows[0].status};
    }
    await expireOldCalls(now);
    const {rows: current} = await pool.query(
        'SELECT status, playback_revision, playback_id FROM calls WHERE id = $1 AND classid = $2',
        [callId, classid],
    );
    const row = current[0];
    if (!row) return {accepted: false};
    const same = (revision === null || Number(row.playback_revision) === revision) && row.playback_id === playbackId;
    return {accepted: event === 'played' && row.status === 'played' && same, status: row.status};
}

/** 兼容旧版 WebSocket 客户端。 */
export async function markPlaying(callId: string, classid: string): Promise<void> {
    await reportPlayback(callId, classid, 'playing');
}

export async function markPlayed(callId: string, classid: string): Promise<void> {
    await reportPlayback(callId, classid, 'played');
}

/** 重连只恢复已过期租约；有效播放由原连接或播放器继续完成。 */
export async function resetPlayingOnConnect(classid: string): Promise<void> {
    await recoverPlayingTimeout(classid);
}

/** 30 秒无播放心跳时回队；旧数据缺少时间戳时安全恢复。 */
export async function recoverPlayingTimeout(classid?: string): Promise<number> {
    const scope = classid === undefined ? '' : ' AND classid = $2';
    const cutoffParam = classid === undefined ? '$2' : '$3';
    const params = classid === undefined
        ? [new Date(Date.now() - 30_000), startOfBusinessDay()]
        : [new Date(Date.now() - 30_000), classid, startOfBusinessDay()];
    const {rows} = await pool.query(
        `UPDATE calls SET status = 'queued'
         WHERE status = 'playing' AND created_at >= ${cutoffParam}${scope}
           AND (COALESCE(playback_heartbeat_at, playback_started_at) < $1
                OR (playback_heartbeat_at IS NULL AND playback_started_at IS NULL))
         RETURNING *`, params,
    );
    const classrooms = new Set<string>();
    for (const row of rows) {
        const call = rowToCall(row);
        broadcastCallCreated(call);
        classrooms.add(call.classid);
    }
    for (const id of classrooms) broadcastQueueUpdated(id);
    return rows.length;
}

/** 30 天历史清理(终态) */
export async function cleanupHistory(): Promise<number> {
    const {rowCount} = await pool.query(
        `DELETE
         FROM calls
         WHERE status IN ('played', 'cancelled', 'expired')
           AND created_at < $1`,
        // 30 天前的时间点,应用层算好
        [new Date(Date.now() - 30 * 24 * 60 * 60_000)],
    );
    return rowCount ?? 0;
}
