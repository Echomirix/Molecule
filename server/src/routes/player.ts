import {Hono} from 'hono';
import {pool} from '../db.js';
import {HttpError} from '../middleware.js';
import {ensureClassroom} from '../services/classrooms.js';
import {listCancelledSince, listQueued, reportPlayback, recoverLegacyPending, type PlaybackEvent} from '../services/calls.js';
import {takePendingCommands} from '../services/playerCommands.js';
import {touchClassroom} from '../services/presence.js';

// 教室以 classid 识别,不使用教师/管理员上下文,故不需要 AppEnv
export const playerRouter = new Hono();

const UUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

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
 * 每次调用都会刷新 last_seen_at —— 这就是轮询模式下"在线"的判定依据。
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

    await ensureClassroom(classid);

    await recoverLegacyPending(classid);

    const [queue, cancelled, commands] = await Promise.all([
        listQueued(classid),
        listCancelledSince(classid, since),
        takePendingCommands(classid),
    ]);
    await touchClassroom(classid);

    return c.json({
        server_time: new Date().toISOString(),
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
 * 路由本身只更新 last_seen_at；全局请求中间件会先检查跨日未播完记录并标记过期。
 */
playerRouter.get('/ping', async (c) => {
    const classid = c.req.query('classid') ?? '';
    if (!UUID_RE.test(classid)) throw new HttpError(400, 'classid 必须是 UUID');
    await touchClassroom(classid);
    return c.json({ok: true});
});

/** 持久化播放器等待原因与连接诊断，兼作在线心跳。 */
playerRouter.post('/status', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const classid = String(body?.classid ?? '');
    if (!UUID_RE.test(classid)) throw new HttpError(400, 'classid 必须是 UUID');
    const snapshot = body?.snapshot;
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
    const value = {
        phase: snapshot.phase,
        reason: snapshot.reason,
        queue_count: snapshot.queue_count,
        buffer_seconds: snapshot.buffer_seconds,
        classisland_connected: snapshot.classisland_connected,
    };
    await ensureClassroom(classid);
    const now = new Date();
    await pool.query(`UPDATE classrooms SET player_status = $2, player_status_at = $3, last_seen_at = $3
                      WHERE classid = $1`, [classid, JSON.stringify(value), now]);
    return c.json({ok: true});
});

/**
 * POST /api/player/report — 两种传输模式共用的可确认播放上报。
 * 旧客户端仍可只发送 classid、call_id、playing/played 事件。
 * 新客户端附带 playback_id 与 revision，按播放尝试去重并防止旧回执覆盖重播。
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
    const playbackId = body?.playback_id === undefined || body?.playback_id === null ? null : body.playback_id;
    const revision = body?.revision === undefined || body?.revision === null ? null : body.revision;
    if (playbackId !== null && (typeof playbackId !== 'string' || playbackId.length < 1 || playbackId.length > 128)) {
        throw new HttpError(400, 'playback_id 无效');
    }
    if (revision !== null && (!Number.isInteger(revision) || revision < 0)) {
        throw new HttpError(400, 'revision 无效');
    }

    // 上报本身也是 教室播报端"活着"的证据(与 sync 一样刷新在线时间)
    await touchClassroom(classid);

    const result = await reportPlayback(callId, classid, event as PlaybackEvent, playbackId, revision);
    return c.json({ok: true, ...result});
});
