import {Router} from 'express';
import {bearerToken, HttpError, requireTeacher} from '../middleware.js';
import {authorizedClassrooms, bindTeacher, revokeToken} from '../services/teachers.js';

export const authRouter = Router();

/** POST /api/auth/bind — 用 bind_token 换取 teacher_token(无需鉴权) */
authRouter.post('/bind', async (req, res, next) => {
    try {
        const token = (req.body?.token ?? '').trim();
        if (!token) throw new HttpError(400, '缺少绑定码');
        try {
            const result = await bindTeacher(token, req.headers['user-agent']);
            res.json({
                teacher_token: result.teacher_token,
                teacher_name: result.teacher_name,
                teacher_id: result.teacher_id,
                classrooms: await authorizedClassrooms(result.teacher_id),
            });
        } catch (err: any) {
            const msg = err?.message;
            if (msg === 'BIND_NOT_FOUND') throw new HttpError(404, '绑定码不存在');
            if (msg === 'BIND_USED') throw new HttpError(409, '绑定码已被使用');
            if (msg === 'BIND_EXPIRED') throw new HttpError(410, '绑定码已过期,请联系管理员重新生成');
            if (msg === 'TEACHER_DISABLED') throw new HttpError(403, '账号已被停用,请联系管理员');
            throw err;
        }
    } catch (err) {
        next(err);
    }
});

/** DELETE /api/auth/session — 退出当前设备 */
authRouter.delete('/session', requireTeacher, async (req, res, next) => {
    try {
        const token = bearerToken(req)!;
        await revokeToken(token);
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});

/** GET /api/auth/me — 当前教师信息 + 授权教室列表 */
authRouter.get('/me', requireTeacher, async (req, res, next) => {
    try {
        const classrooms = await authorizedClassrooms(req.teacher!.teacherId);
        res.json({teacher_id: req.teacher!.teacherId, teacher_name: req.teacher!.teacherName, classrooms});
    } catch (err) {
        next(err);
    }
});
