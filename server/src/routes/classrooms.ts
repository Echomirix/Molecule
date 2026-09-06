import { Router } from 'express';
import { requireTeacher, requireClassroomAccess, HttpError } from '../middleware.js';
import { registerClassroom, getClassroomStatus } from '../services/classrooms.js';

export const classroomsRouter = Router();

/** POST /api/classrooms/register — S 端注册生成 classid(无需教师鉴权) */
classroomsRouter.post('/register', async (req, res, next) => {
  try {
    const { name } = req.body ?? {};
    const classroom = await registerClassroom(name ? String(name) : '');
    res.status(201).json({ classid: classroom.classid, name: classroom.name });
  } catch (err) { next(err); }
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
