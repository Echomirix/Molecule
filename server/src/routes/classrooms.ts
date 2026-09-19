import {Router} from 'express';
import {HttpError, requireClassroomAccess, requireTeacher} from '../middleware.js';
import {getClassroomStatus, registerClassroom} from '../services/classrooms.js';
import {broadcastPlayerCommand} from '../services/wsHub.js';
import {isOnline} from '../services/presence.js';
import {enqueuePlayerCommand} from '../services/playerCommands.js';

export const classroomsRouter = Router();

/** POST /api/classrooms/register — S 端注册生成 classid(无需教师鉴权) */
classroomsRouter.post('/register', async (req, res, next) => {
    try {
        const {name} = req.body ?? {};
        const classroom = await registerClassroom(name ? String(name) : '');
        res.status(201).json({classid: classroom.classid, name: classroom.name});
    } catch (err) {
        next(err);
    }
});

/** GET /api/classrooms/:id/status — 教室状态(教师需授权) */
classroomsRouter.get('/:id/status', requireTeacher, async (req, res, next) => {
    try {
        await requireClassroomAccess(req, req.params.id);
        const status = await getClassroomStatus(req.params.id);
        res.json(status);
    } catch (err) {
        if ((err as any)?.message === '教室不存在') next(new HttpError(404, '教室不存在'));
        else next(err);
    }
});

/**
 * POST /api/classrooms/:id/confirm — 确认上课 / 下课
 * 鉴权:教师 token(Bearer) + 教室码(classid,须已授权给该教师)。
 * 指令经 WebSocket(player.command)下发给该教室的 S 端。
 * body: { action: 'dismiss' | 'on_class' }
 */
classroomsRouter.post('/:id/confirm', requireTeacher, async (req, res, next) => {
    try {
        const action = String(req.body?.action ?? '');
        if (action !== 'dismiss' && action !== 'on_class') {
            throw new HttpError(400, "action 必须是 'dismiss'(确认下课)或 'on_class'(确认上课)");
        }
        const classid = req.params.id;
        await requireClassroomAccess(req, classid);

        // 双通道:先落库(轮询模式唯一的发现途径),再 WebSocket 推送(常驻模式下即时到达)。
        // 两条通道都只是"让 S 端执行动作",重复执行是幂等的,不会重复播报。
        await enqueuePlayerCommand(classid, action);
        broadcastPlayerCommand(classid, action);

        const online = await isOnline(classid);
        res.json({ok: true, classid, action, classroom_online: online});
    } catch (err) {
        next(err);
    }
});
