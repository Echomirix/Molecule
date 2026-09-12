import {Router} from 'express';
import {HttpError, requireAdmin, signAdminToken} from '../middleware.js';
import {hashPassword, verifyPassword} from '../crypto.js';
import {pool} from '../db.js';
import {auditLog} from '../audit.js';
import {
    authorizeClassrooms,
    createTeacher,
    dashboardStats,
    deleteTeacher,
    listAuditLogs,
    listGlobalCalls,
    listTeacherDevices,
    listTeachers,
    revokeAllDevices,
    revokeDevice,
    unauthorizeClassroom,
    updateTeacher,
} from '../services/admin.js';
import {authorizedClassrooms, createBindCode} from '../services/teachers.js';
import {deleteClassroom, listClassrooms, renameClassroom} from '../services/classrooms.js';

export const adminRouter = Router();

function audit(action: string, targetType: string, targetId: string, detail?: any) {
    return (req: any) => auditLog({
        adminId: req.admin?.adminId ?? null,
        action, targetType, targetId, detail, ip: req.ip,
    });
}

/** POST /api/admin/login — 管理员登录,返回 admin_token */
adminRouter.post('/login', async (req, res, next) => {
    try {
        const {username, password} = req.body ?? {};
        const {rows} = await pool.query(`SELECT *
                                         FROM admins
                                         WHERE username = $1`, [String(username ?? '')]);
        if (rows.length === 0) throw new HttpError(401, '用户名或密码错误');
        const admin = rows[0];
        const ok = await verifyPassword(String(password ?? ''), admin.password_hash);
        if (!ok) throw new HttpError(401, '用户名或密码错误');
        res.json({admin_token: signAdminToken(admin.id), must_change_password: admin.must_change_password});
    } catch (err) {
        next(err);
    }
});

// ---- 以下均需 admin 鉴权 ----
adminRouter.use(requireAdmin);

/** POST /api/admin/password — 修改密码(首次登录强制) */
adminRouter.post('/password', async (req, res, next) => {
    try {
        const {new_password} = req.body ?? {};
        const p = String(new_password ?? '');
        if (p.length < 8 || !/[a-zA-Z]/.test(p) || !/\d/.test(p)) throw new HttpError(400, '密码至少 8 位且含字母和数字');
        const hash = await hashPassword(p);
        await pool.query(`UPDATE admins
                          SET password_hash        = $1,
                              must_change_password = false
                          WHERE id = $2`, [hash, req.admin!.adminId]);
        await audit('admin.change_password', 'admin', req.admin!.adminId)(req);
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});

/** GET /api/admin/dashboard */
adminRouter.get('/dashboard', async (_req, res, next) => {
    try {
        const stats = await dashboardStats();
        const classrooms = await listClassrooms();
        stats.onlineClassrooms = classrooms.filter((c) => c.online).length;
        res.json(stats);
    } catch (err) {
        next(err);
    }
});

// ---- 教师管理 ----

adminRouter.get('/teachers', async (_req, res, next) => {
    try {
        res.json({items: await listTeachers()});
    } catch (err) {
        next(err);
    }
});

adminRouter.post('/teachers', async (req, res, next) => {
    try {
        const id = await createTeacher(String(req.body?.name ?? ''));
        await audit('teacher.create', 'teacher', id, {name: req.body?.name})(req);
        res.status(201).json({id});
    } catch (err) {
        next(err);
    }
});

adminRouter.patch('/teachers/:id', async (req, res, next) => {
    try {
        await updateTeacher(req.params.id, {name: req.body?.name, disabled: req.body?.disabled});
        await audit('teacher.update', 'teacher', req.params.id, req.body)(req);
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});

adminRouter.delete('/teachers/:id', async (req, res, next) => {
    try {
        await deleteTeacher(req.params.id);
        await audit('teacher.delete', 'teacher', req.params.id)(req);
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});

/** POST /api/admin/teachers/:id/bind-code — 生成绑定码 */
adminRouter.post('/teachers/:id/bind-code', async (req, res, next) => {
    try {
        const token = await createBindCode(req.params.id);
        await audit('bindcode.create', 'teacher', req.params.id)(req);
        res.json({bind_token: token});
    } catch (err) {
        next(err);
    }
});

/** GET /api/admin/teachers/:id/devices — 已绑定设备列表 */
adminRouter.get('/teachers/:id/devices', async (req, res, next) => {
    try {
        res.json({items: await listTeacherDevices(req.params.id)});
    } catch (err) {
        next(err);
    }
});

/** DELETE /api/admin/teachers/:id/devices/:token_id — 吊销某设备 */
adminRouter.delete('/teachers/:id/devices/:token_id', async (req, res, next) => {
    try {
        await revokeDevice(Number(req.params.token_id), req.params.id);
        await audit('device.revoke', 'teacher', req.params.id, {token_id: req.params.token_id})(req);
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});

/** DELETE /api/admin/teachers/:id/devices — 吊销全部设备 */
adminRouter.delete('/teachers/:id/devices', async (req, res, next) => {
    try {
        const n = await revokeAllDevices(req.params.id);
        await audit('device.revoke_all', 'teacher', req.params.id, {count: n})(req);
        res.json({revoked: n});
    } catch (err) {
        next(err);
    }
});

/** GET /api/admin/teachers/:id/classrooms — 该教师已授权的教室(授权弹窗回填用) */
adminRouter.get('/teachers/:id/classrooms', async (req, res, next) => {
    try {
        res.json({items: await authorizedClassrooms(req.params.id)});
    } catch (err) {
        next(err);
    }
});

/** POST /api/admin/teachers/:id/authorize — 授权教室(body: classroom_ids[]) */
adminRouter.post('/teachers/:id/authorize', async (req, res, next) => {
    try {
        const ids: string[] = Array.isArray(req.body?.classroom_ids) ? req.body.classroom_ids.map(String) : [];
        await authorizeClassrooms(req.params.id, ids);
        await audit('teacher.authorize', 'teacher', req.params.id, {classroom_ids: ids})(req);
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});

/** DELETE /api/admin/teachers/:id/authorize/:classid — 取消授权 */
adminRouter.delete('/teachers/:id/authorize/:classid', async (req, res, next) => {
    try {
        await unauthorizeClassroom(req.params.id, req.params.classid);
        await audit('teacher.unauthorize', 'teacher', req.params.id, {classid: req.params.classid})(req);
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});

// ---- 教室管理 ----

adminRouter.get('/classrooms', async (_req, res, next) => {
    try {
        res.json({items: await listClassrooms()});
    } catch (err) {
        next(err);
    }
});

/** PATCH /api/admin/classrooms/:id — 教室改名 */
adminRouter.patch('/classrooms/:id', async (req, res, next) => {
    try {
        await renameClassroom(req.params.id, String(req.body?.name ?? ''));
        await audit('classroom.rename', 'classroom', req.params.id, {name: req.body?.name})(req);
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});

/** DELETE /api/admin/classrooms/:id — 删除教室(级联删除名单/预设/授权/呼叫记录,不可恢复) */
adminRouter.delete('/classrooms/:id', async (req, res, next) => {
    try {
        await deleteClassroom(req.params.id);
        await audit('classroom.delete', 'classroom', req.params.id)(req);
        res.json({ok: true});
    } catch (err) {
        if ((err as any)?.message === '教室不存在') next(new HttpError(404, '教室不存在'));
        else next(err);
    }
});

// ---- 全局记录 ----

adminRouter.get('/calls', async (req, res, next) => {
    try {
        const page = Math.max(1, Number(req.query.page) || 1);
        const pageSize = Math.min(100, Math.max(1, Number(req.query.page_size) || 20));
        const result = await listGlobalCalls({
            classid: req.query.classid ? String(req.query.classid) : undefined,
            teacherId: req.query.teacher_id ? String(req.query.teacher_id) : undefined,
            from: req.query.from ? String(req.query.from) : undefined,
            to: req.query.to ? String(req.query.to) : undefined,
            page, pageSize,
        });
        res.json(result);
    } catch (err) {
        next(err);
    }
});

/** GET /api/admin/calls/export — CSV 导出 */
adminRouter.get('/calls/export', async (req, res, next) => {
    try {
        const result = await listGlobalCalls({
            classid: req.query.classid ? String(req.query.classid) : undefined,
            teacherId: req.query.teacher_id ? String(req.query.teacher_id) : undefined,
            from: req.query.from ? String(req.query.from) : undefined,
            to: req.query.to ? String(req.query.to) : undefined,
            page: 1, pageSize: 10000,
        });
        const header = ['id', '教室', '类型', '学生', '内容', '原因', '地点', '呼叫老师', '状态', '创建时间', '播报时间'];
        const lines = [header.join(',')];
        for (const c of result.items) {
            const isNotice = c.kind === 'notice';
            lines.push([
                c.id, csvCell(c.classroom_name ?? c.classid), isNotice ? '通知' : '呼叫',
                csvCell(c.student_name), csvCell(c.content), csvCell(c.reason), csvCell(c.location),
                csvCell(c.teacher_name), c.status,
                csvCell(c.created_at), csvCell(c.played_at ?? ''),
            ].join(','));
        }
        res.setHeader('Content-Type', 'text/csv; charset=utf-8');
        res.setHeader('Content-Disposition', 'attachment; filename="calls.csv"');
        res.send('\uFEFF' + lines.join('\n'));
    } catch (err) {
        next(err);
    }
});

function csvCell(v: unknown): string {
    const s = String(v ?? '');
    if (/[",\n]/.test(s)) return '"' + s.replace(/"/g, '""') + '"';
    return s;
}

// ---- 审计日志 ----

adminRouter.get('/audit-logs', async (req, res, next) => {
    try {
        const page = Math.max(1, Number(req.query.page) || 1);
        const pageSize = Math.min(100, Math.max(1, Number(req.query.page_size) || 20));
        const result = await listAuditLogs({
            adminId: req.query.admin_id ? String(req.query.admin_id) : undefined,
            action: req.query.action ? String(req.query.action) : undefined,
            page, pageSize,
        });
        res.json(result);
    } catch (err) {
        next(err);
    }
});
