import {Hono} from 'hono';
import {pool} from '../db.js';
import {HttpError} from '../middleware.js';
import {listCancelledSince, listQueued, reportPlayback, type PlaybackEvent} from '../services/calls.js';
import {takePendingCommands} from '../services/playerCommands.js';
import {touchClassroom} from '../services/presence.js';

// 教室以 classid 识别,不使用教师/管理员上下文,故不需要 AppEnv
export const playerRouter = new Hono();

const UUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function serializeStatus(snapshot: any): string {
    const phases = ['in_class', 'buffering', 'breaking', 'after_school'];
    const reasons = ['on_class', 'waiting_confirmation', 'waiting_schedule', 'buffering',
        'near_class', 'playing', 'idle', 'offline'];
    if (!snapshot || typeof snapshot !== 'object' || Array.isArray(snapshot)
        || !phases.includes(snapshot.phase)
        || !reasons.includes(snapshot.reason)
        || !Number.isInteger(snapshot.queue_count) || snapshot.queue_count < 0 || snapshot.queue_count > 10000
        || typeof snapshot.buffer_seconds !== 'number' || !Number.isFinite(snapshot.buffer_seconds)
        || snapshot.buffer_seconds < 0 || snapshot.buffer_seconds > 86400
        || typeof snapshot.classisland_connected !== 'boolean') {
        throw new HttpError(400, '播放器状态无效');
    }
    return JSON.stringify({
        phase: snapshot.phase,
        reason: snapshot.reason,
        queue_count: snapshot.queue_count,
        buffer_seconds: snapshot.buffer_seconds,
        classisland_connected: snapshot.classisland_connected,
    });
}

function recordPoll(classid: string, raw?: string, interval?: string) {
    let snapshot: string | null = null;
    if (raw !== undefined) {
        let parsed: unknown;
        try { parsed = JSON.parse(raw); }
        catch { throw new HttpError(400, '播放器状态无效'); }
        snapshot = serializeStatus(parsed);
    }
    // 短周期最多间隔约 75 秒落库，给 90 秒在线窗口留余量。
    // 未声明周期或慢轮询时每次保活，避免两个周期之间误报离线。
    const seconds = Number(interval);
    return recordPresence(classid, snapshot, seconds > 0 && seconds <= 35 ? 40 : 0);
}

async function recordPresence(classid: string, snapshot: string | null, throttleSeconds: number) {
    const now = new Date();
    const cutoff = new Date(now.getTime() - throttleSeconds * 1000);
    if (snapshot === null) {
        await pool.query(`INSERT INTO classrooms (classid, name, last_seen_at) VALUES ($1, '', $2)
            ON CONFLICT (classid) DO UPDATE SET last_seen_at = excluded.last_seen_at
            WHERE classrooms.last_seen_at IS NULL OR classrooms.last_seen_at <= $3`, [classid, now, cutoff]);
        return;
    }
    await pool.query(`INSERT INTO classrooms (classid, name, last_seen_at, player_status, player_status_at)
        VALUES ($1, '', $2, $3, $2)
        ON CONFLICT (classid) DO UPDATE SET last_seen_at = excluded.last_seen_at,
            player_status = excluded.player_status, player_status_at = excluded.player_status_at
        WHERE classrooms.player_status IS NULL OR classrooms.player_status <> excluded.player_status
           OR classrooms.player_status_at IS NULL OR classrooms.player_status_at <= $4
           OR classrooms.last_seen_at IS NULL OR classrooms.last_seen_at <= $4`,
        [classid, now, snapshot, cutoff]);
}

/**
 * GET /api/player/sync?classid=&since=
 *
 * 教室播报端在"边缘 / 轮询模式"下的唯一拉取入口:把原 WebSocket 的四种下行
 * (call.created / call.cancel / queue.sync / player.command)合并为一次请求。
 *
 *   queue     当前待播列表(全量对账,替代 queue.sync 与 call.created)
 *   cancelled since 之后被撤销的 id(让正在播报的那条尽快停下)
 *   commands  未投递的远程指令(确认上课 / 下课),取出即标记已投递
 *
 * 鉴权与 WebSocket 一致:以 classid 识别教室(不校验教师 token),与 /ws?classid= 同一信任模型。
 * 可携带 snapshot 及 interval_sec，状态变化立即写入，稳定时合并心跳。
 */
playerRouter.get('/sync', async (c) => {
    const classid = c.req.query('classid') ?? '';
    if (!UUID_RE.test(classid)) throw new HttpError(400, 'classid 必须是 UUID');

    const sinceRaw = c.req.query('since') ?? '';
    let since: Date | null = null;
    if (sinceRaw) {
        since = new Date(sinceRaw);
        if (Number.isNaN(since.getTime())) throw new HttpError(400, 'since 不是合法时间');
    }

    const cursor = new Date();
    await recordPoll(classid, c.req.query('snapshot'), c.req.query('interval_sec'));

    const [queue, cancelled, commands] = await Promise.all([
        listQueued(classid),
        listCancelledSince(classid, since),
        takePendingCommands(classid),
    ]);
    return c.json({
        // 在查询前取游标，避免漏掉本轮查询过程中发生的撤销。
        server_time: cursor.toISOString(),
        queue,
        cancelled,
        commands,
    });
});

/**
 * GET /api/player/ping?classid= — 极轻量保活
 *
 * 用途:教室播报端在"待机"期间(如上课中,见设置里的"仅课间轮询")不拉取任何数据,
 * 但仍需定期刷新在线时间 —— 否则教师端会把这个教室显示成"离线",而它其实只是待机。
 * 仅更新在线时间与可选状态，不读取播报队列。
 */
playerRouter.get('/ping', async (c) => {
    const classid = c.req.query('classid') ?? '';
    if (!UUID_RE.test(classid)) throw new HttpError(400, 'classid 必须是 UUID');
    await recordPoll(classid, c.req.query('snapshot'), c.req.query('interval_sec'));
    return c.json({ok: true});
});

/** 持久化播放器等待原因与连接诊断，兼作在线心跳。 */
playerRouter.post('/status', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const classid = String(body?.classid ?? '');
    if (!UUID_RE.test(classid)) throw new HttpError(400, 'classid 必须是 UUID');
    const snapshot = body?.snapshot;
    await recordPresence(classid, serializeStatus(snapshot), 40);
    return c.json({ok: true});
});

/**
 * POST /api/player/report — 两种传输模式共用的可确认播放上报。
 * playback_id 与 revision 用于区分播放尝试，防止旧回执覆盖重播状态。
 */
playerRouter.post('/report', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const classid = String(body?.classid ?? '');
    const callId = String(body?.call_id ?? '');
    const event = String(body?.event ?? '');

    if (!UUID_RE.test(classid)) throw new HttpError(400, 'classid 必须是 UUID');
    if (!callId) throw new HttpError(400, '缺少 call_id');
    if (event !== 'playing' && event !== 'played' && event !== 'heartbeat' && event !== 'interrupted') {
        throw new HttpError(400, 'event 无效');
    }
    const playbackId = body?.playback_id;
    const revision = body?.revision;
    if (typeof playbackId !== 'string' || playbackId.trim().length < 1 || playbackId.length > 128) {
        throw new HttpError(400, 'playback_id 无效');
    }
    if (!Number.isSafeInteger(revision) || revision < 0 || revision > 2147483647) {
        throw new HttpError(400, 'revision 无效');
    }

    // 上报本身也是 教室播报端"活着"的证据(与 sync 一样刷新在线时间)
    await touchClassroom(classid);

    const result = await reportPlayback(callId, classid, event as PlaybackEvent, playbackId, revision);
    return c.json({ok: true, ...result});
});
