import {Hono} from 'hono';
import type {AppEnv} from '../middleware.js';
import {HttpError, requireClassroomAccess, requireTeacher} from '../middleware.js';
import {getClassroomStatus, registerClassroom} from '../services/classrooms.js';
import {broadcastPlayerCommand} from '../broadcast.js';
import {isOnline} from '../services/presence.js';
import {enqueuePlayerCommand} from '../services/playerCommands.js';

export const classroomsRouter = new Hono<AppEnv>();

/** POST /api/classrooms/register — S 端注册生成 classid(无需教师鉴权) */
classroomsRouter.post('/register', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const classroom = await registerClassroom(body?.name ? String(body.name) : '');
    return c.json({classid: classroom.classid, name: classroom.name}, 201);
});

/** GET /api/classrooms/:id/status — 教室状态(教师需授权) */
classroomsRouter.get('/:id/status', requireTeacher, async (c) => {
    const id = c.req.param('id');
    await requireClassroomAccess(c, id);
    try {
        return c.json(await getClassroomStatus(id));
    } catch (err) {
        if ((err as any)?.message === '教室不存在') throw new HttpError(404, '教室不存在');
        throw err;
    }
});

/**
 * POST /api/classrooms/:id/confirm — 确认上课 / 下课
 * 鉴权:教师 token(Bearer) + 教室码(classid,须已授权给该教师)。
 * body: { action: 'dismiss' | 'on_class' }
 */
classroomsRouter.post('/:id/confirm', requireTeacher, async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const action = String(body?.action ?? '');
    if (action !== 'dismiss' && action !== 'on_class') {
        throw new HttpError(400, "action 必须是 'dismiss'(确认下课)或 'on_class'(确认上课)");
    }
    const classid = c.req.param('id');
    await requireClassroomAccess(c, classid);

    // 双通道:先落库(轮询模式唯一的发现途径),再 WebSocket 推送(常驻模式下即时到达)。
    // 两条通道都只是"让 S 端执行动作",重复执行是幂等的,不会重复播报。
    await enqueuePlayerCommand(classid, action);
    broadcastPlayerCommand(classid, action);

    return c.json({ok: true, classid, action, classroom_online: await isOnline(classid)});
});
