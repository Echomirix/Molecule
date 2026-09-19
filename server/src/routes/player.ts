import {Router} from 'express';
import {HttpError} from '../middleware.js';
import {ensureClassroom} from '../services/classrooms.js';
import {finalizeExpiredPending, listCancelledSince, listQueued, markPlayed, markPlaying} from '../services/calls.js';
import {takePendingCommands} from '../services/playerCommands.js';
import {touchClassroom} from '../services/presence.js';

export const playerRouter = Router();

const UUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * GET /api/player/sync?classid=&since=
 *
 * S 端在"边缘 / 轮询模式"下的唯一拉取入口:把原 WebSocket 的四种下行
 * (call.created / call.cancel / queue.sync / player.command)合并为一次请求。
 *
 *   queue     当前待播列表(全量对账,替代 queue.sync 与 call.created)
 *   cancelled since 之后被撤销的 id(让正在播报的那条尽快停下)
 *   commands  未投递的远程指令(确认上课 / 下课),取出即标记已投递
 *
 * 鉴权与 WebSocket 一致:以 classid 识别教室(不校验教师 token),与 /ws?classid= 同一信任模型。
 * 每次调用都会刷新 last_seen_at —— 这就是轮询模式下"在线"的判定依据。
 */
playerRouter.get('/sync', async (req, res, next) => {
    try {
        const classid = String(req.query.classid ?? '');
        if (!UUID_RE.test(classid)) throw new HttpError(400, 'classid 必须是 UUID');

        const sinceRaw = String(req.query.since ?? '');
        let since: Date | null = null;
        if (sinceRaw) {
            since = new Date(sinceRaw);
            if (Number.isNaN(since.getTime())) throw new HttpError(400, 'since 不是合法时间');
        }

        await ensureClassroom(classid);

        // 反悔期懒计算:边缘环境没有定时器,过期的 pending 在这里推进为 queued
        await finalizeExpiredPending(classid);

        const [queue, cancelled, commands] = await Promise.all([
            listQueued(classid),
            listCancelledSince(classid, since),
            takePendingCommands(classid),
        ]);
        await touchClassroom(classid);

        res.json({
            server_time: new Date().toISOString(),
            queue,
            cancelled,
            commands,
        });
    } catch (err) {
        next(err);
    }
});

/**
 * GET /api/player/ping?classid= — 极轻量保活
 *
 * 用途:S 端在"待机"期间(如上课中,见设置里的"仅课间轮询")不拉取任何数据,
 * 但仍需定期刷新在线时间 —— 否则教师端会把这个教室显示成"离线",而它其实只是待机。
 * 不做任何查询,只更新 last_seen_at。
 */
playerRouter.get('/ping', async (req, res, next) => {
    try {
        const classid = String(req.query.classid ?? '');
        if (!UUID_RE.test(classid)) throw new HttpError(400, 'classid 必须是 UUID');
        await touchClassroom(classid);
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});

/**
 * POST /api/player/report — S 端上报播放状态(轮询模式)
 * body: { classid, call_id, event: 'playing' | 'played' }
 *
 * WebSocket 模式下这两个事件走上行消息(见 ws.ts 的 handleSMessage),
 * 轮询模式没有上行通道,因此补一个 HTTP 入口 —— 落到同一对服务函数上,
 * 状态机语义完全一致(含 markPlayed 对 queued 的宽容处理)。
 */
playerRouter.post('/report', async (req, res, next) => {
    try {
        const classid = String(req.body?.classid ?? '');
        const callId = String(req.body?.call_id ?? '');
        const event = String(req.body?.event ?? '');

        if (!UUID_RE.test(classid)) throw new HttpError(400, 'classid 必须是 UUID');
        if (!callId) throw new HttpError(400, '缺少 call_id');
        if (event !== 'playing' && event !== 'played') {
            throw new HttpError(400, "event 必须是 'playing' 或 'played'");
        }

        // 上报本身也是 S 端"活着"的证据(与 sync 一样刷新在线时间)
        await touchClassroom(classid);

        if (event === 'playing') await markPlaying(callId, classid);
        else await markPlayed(callId, classid);

        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});
