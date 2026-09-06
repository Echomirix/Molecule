import { Router } from 'express';
import { requireTeacher, requireClassroomAccess, HttpError } from '../middleware.js';
import { createCall, cancelCall, listCalls, listQueue } from '../services/calls.js';
import { isSOnline } from '../services/wsHub.js';

export const callsRouter = Router();
callsRouter.use(requireTeacher);

/** POST /api/calls — 创建呼叫(pending 8s) */
callsRouter.post('/', async (req, res, next) => {
  try {
    const { classid, student_name, reason, location } = req.body ?? {};
    if (!classid) throw new HttpError(400, '缺少教室');
    if (!student_name || !String(student_name).trim()) throw new HttpError(400, '缺少学生姓名');
    await requireClassroomAccess(req, classid);
    const call = await createCall({
      classid,
      teacherId: req.teacher!.teacherId,
      teacherName: req.teacher!.teacherName,
      studentName: String(student_name).trim(),
      reason: reason ? String(reason).trim() : '',
      location: location ? String(location).trim() : '办公室',
    });
    res.status(201).json({ call, classroom_online: isSOnline(classid) });
  } catch (err) {
    next(err);
  }
});

/** DELETE /api/calls/:id — 撤销本人呼叫 */
callsRouter.delete('/:id', async (req, res, next) => {
  try {
    const call = await cancelCall({ callId: req.params.id, teacherId: req.teacher!.teacherId });
    res.json({ call });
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
    res.json({ items });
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
    const result = await listCalls({ classid, status: status as any, page, pageSize });
    res.json(result);
  } catch (err) {
    next(err);
  }
});
