import {Router} from 'express';
import {HttpError, requireClassroomAccess, requireTeacher} from '../middleware.js';
import {cancelCall, createCall, getCall, listCalls, listQueue, requeueCall} from '../services/calls.js';
import {isOnline} from '../services/presence.js';
import type {CallKind} from '../types.js';

export const callsRouter = Router();
callsRouter.use(requireTeacher);

/** POST /api/calls — 创建呼叫/通知(pending 8s) */
callsRouter.post('/', async (req, res, next) => {
    try {
        const {classid, kind: rawKind, student_name, reason, location, content} = req.body ?? {};
        if (!classid) throw new HttpError(400, '缺少教室');

        const kind: CallKind = rawKind === 'notice' ? 'notice' : 'call';
        const isNotice = kind === 'notice';

        const contentText = content ? String(content).trim() : '';
        const studentText = student_name ? String(student_name).trim() : '';

        if (isNotice && !contentText) throw new HttpError(400, '缺少通知内容');
        if (!isNotice && !studentText) throw new HttpError(400, '缺少学生姓名');
        if (contentText.length > 500) throw new HttpError(400, '通知内容过长(最多 500 字)');

        await requireClassroomAccess(req, classid);
        const call = await createCall({
            classid,
            teacherId: req.teacher!.teacherId,
            teacherName: req.teacher!.teacherName,
            kind,
            // 通知没有学生/地点/原因
            studentName: isNotice ? '' : studentText,
            content: contentText,
            reason: isNotice ? '' : (reason ? String(reason).trim() : ''),
            location: isNotice ? '' : (location ? String(location).trim() : '办公室'),
        });
        res.status(201).json({call, classroom_online: await isOnline(classid)});
    } catch (err) {
        next(err);
    }
});

/** DELETE /api/calls/:id — 撤销本人呼叫 */
callsRouter.delete('/:id', async (req, res, next) => {
    try {
        const call = await cancelCall({callId: req.params.id, teacherId: req.teacher!.teacherId});
        res.json({call});
    } catch (err) {
        next(err);
    }
});

/** POST /api/calls/:id/requeue — 重复播报(把历史记录重新入队,走 8 秒反悔期) */
callsRouter.post('/:id/requeue', async (req, res, next) => {
    try {
        const existing = await getCall(req.params.id);
        await requireClassroomAccess(req, existing.classid);
        const call = await requeueCall(req.params.id);
        res.json({call, classroom_online: await isOnline(existing.classid)});
    } catch (err) {
        next(err);
    }
});

/** GET /api/calls/queue — 当前教室未播队列(实时) */
callsRouter.get('/queue', async (req, res, next) => {
    try {
        const classid = String(req.query.classid ?? '');
        if (!classid) throw new HttpError(400, '缺少教室');
        await requireClassroomAccess(req, classid);
        const items = await listQueue(classid);
        res.json({items});
    } catch (err) {
        next(err);
    }
});

/** GET /api/calls — 队列/历史分页查询 */
callsRouter.get('/', async (req, res, next) => {
    try {
        const classid = String(req.query.classid ?? '');
        if (!classid) throw new HttpError(400, '缺少教室');
        await requireClassroomAccess(req, classid);
        const page = Math.max(1, Number(req.query.page) || 1);
        const pageSize = Math.min(100, Math.max(1, Number(req.query.page_size) || 20));
        const statusRaw = req.query.status;
        const status = statusRaw ? (Array.isArray(statusRaw) ? statusRaw.map(String) : String(statusRaw).split(',')) : undefined;
        const result = await listCalls({classid, status: status as any, page, pageSize});
        res.json(result);
    } catch (err) {
        next(err);
    }
});
