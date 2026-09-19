import {Hono} from 'hono';
import type {Context} from 'hono';
import type {AppEnv} from '../middleware.js';
import {clientIp, HttpError, requireAdmin, signAdminToken} from '../middleware.js';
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

export const adminRouter = new Hono<AppEnv>();

/**
 * 审计日志写入。柯里化保留原有的调用形式(audit(...)(c)),
 * adminId 与客户端 IP 都从请求上下文取,调用处不必重复传。
 */
function audit(action: string, targetType: string, targetId: string, detail?: any) {
    return (c: Context<AppEnv>) => auditLog({
        adminId: c.get('admin')?.adminId ?? null,
        action,
        targetType,
        targetId,
        detail,
        ip: clientIp(c),
    });
}

/** POST /api/admin/login — 管理员登录,返回 admin_token */
adminRouter.post('/login', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const {rows} = await pool.query(`SELECT *
                                     FROM admins
                                     WHERE username = $1`, [String(body?.username ?? '')]);
    if (rows.length === 0) throw new HttpError(401, '用户名或密码错误');
    const admin = rows[0];
    const ok = await verifyPassword(String(body?.password ?? ''), admin.password_hash);
    if (!ok) throw new HttpError(401, '用户名或密码错误');
    return c.json({
        admin_token: await signAdminToken(admin.id),
        must_change_password: admin.must_change_password,
    });
});

// ---- 以下均需 admin 鉴权 ----
adminRouter.use(requireAdmin);

/** POST /api/admin/password — 修改密码(首次登录强制) */
adminRouter.post('/password', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const p = String(body?.new_password ?? '');
    if (p.length < 8 || !/[a-zA-Z]/.test(p) || !/\d/.test(p)) {
        throw new HttpError(400, '密码至少 8 位且含字母和数字');
    }
    const adminId = c.get('admin').adminId;
    const hash = await hashPassword(p);
    await pool.query(`UPDATE admins
                      SET password_hash        = $1,
                          must_change_password = false
                      WHERE id = $2`, [hash, adminId]);
    await audit('admin.change_password', 'admin', adminId)(c);
    return c.json({ok: true});
});

/** GET /api/admin/dashboard */
adminRouter.get('/dashboard', async (c) => {
    const stats = await dashboardStats();
    const classrooms = await listClassrooms();
    stats.onlineClassrooms = classrooms.filter((x) => x.online).length;
    return c.json(stats);
});

// ---- 教师管理 ----

adminRouter.get('/teachers', async (c) => c.json({items: await listTeachers()}));

adminRouter.post('/teachers', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const id = await createTeacher(String(body?.name ?? ''));
    await audit('teacher.create', 'teacher', id, {name: body?.name})(c);
    return c.json({id}, 201);
});

adminRouter.patch('/teachers/:id', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const id = c.req.param('id');
    await updateTeacher(id, {name: body?.name, disabled: body?.disabled});
    await audit('teacher.update', 'teacher', id, body)(c);
    return c.json({ok: true});
});

adminRouter.delete('/teachers/:id', async (c) => {
    const id = c.req.param('id');
    await deleteTeacher(id);
    await audit('teacher.delete', 'teacher', id)(c);
    return c.json({ok: true});
});

/** POST /api/admin/teachers/:id/bind-code — 生成绑定码 */
adminRouter.post('/teachers/:id/bind-code', async (c) => {
    const id = c.req.param('id');
    const token = await createBindCode(id);
    await audit('bindcode.create', 'teacher', id)(c);
    return c.json({bind_token: token});
});

/** DELETE /api/admin/teachers/:id/devices/:token_id — 吊销某设备(注册在集合路由之前) */
adminRouter.delete('/teachers/:id/devices/:token_id', async (c) => {
    const id = c.req.param('id');
    const tokenId = c.req.param('token_id');
    await revokeDevice(Number(tokenId), id);
    await audit('device.revoke', 'teacher', id, {token_id: tokenId})(c);
    return c.json({ok: true});
});

/** GET /api/admin/teachers/:id/devices — 已绑定设备列表 */
adminRouter.get('/teachers/:id/devices', async (c) => c.json({
    items: await listTeacherDevices(c.req.param('id')),
}));

/** DELETE /api/admin/teachers/:id/devices — 吊销全部设备 */
adminRouter.delete('/teachers/:id/devices', async (c) => {
    const id = c.req.param('id');
    const n = await revokeAllDevices(id);
    await audit('device.revoke_all', 'teacher', id, {count: n})(c);
    return c.json({revoked: n});
});

/** GET /api/admin/teachers/:id/classrooms — 该教师已授权的教室(授权弹窗回填用) */
adminRouter.get('/teachers/:id/classrooms', async (c) => c.json({
    items: await authorizedClassrooms(c.req.param('id')),
}));

/** POST /api/admin/teachers/:id/authorize — 授权教室(body: classroom_ids[]) */
adminRouter.post('/teachers/:id/authorize', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const id = c.req.param('id');
    const ids: string[] = Array.isArray(body?.classroom_ids) ? body.classroom_ids.map(String) : [];
    await authorizeClassrooms(id, ids);
    await audit('teacher.authorize', 'teacher', id, {classroom_ids: ids})(c);
    return c.json({ok: true});
});

/** DELETE /api/admin/teachers/:id/authorize/:classid — 取消授权 */
adminRouter.delete('/teachers/:id/authorize/:classid', async (c) => {
    const id = c.req.param('id');
    const classid = c.req.param('classid');
    await unauthorizeClassroom(id, classid);
    await audit('teacher.unauthorize', 'teacher', id, {classid})(c);
    return c.json({ok: true});
});

// ---- 教室管理 ----

adminRouter.get('/classrooms', async (c) => c.json({items: await listClassrooms()}));

/** PATCH /api/admin/classrooms/:id — 教室改名 */
adminRouter.patch('/classrooms/:id', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const id = c.req.param('id');
    await renameClassroom(id, String(body?.name ?? ''));
    await audit('classroom.rename', 'classroom', id, {name: body?.name})(c);
    return c.json({ok: true});
});

/** DELETE /api/admin/classrooms/:id — 删除教室(级联删除名单/预设/授权/呼叫记录,不可恢复) */
adminRouter.delete('/classrooms/:id', async (c) => {
    const id = c.req.param('id');
    try {
        await deleteClassroom(id);
    } catch (err) {
        if ((err as any)?.message === '教室不存在') throw new HttpError(404, '教室不存在');
        throw err;
    }
    await audit('classroom.delete', 'classroom', id)(c);
    return c.json({ok: true});
});

// ---- 全局记录 ----

/** 查询串里的筛选条件(全局记录列表与导出共用) */
function globalCallFilters(c: Context) {
    const q = (k: string) => {
        const v = c.req.query(k);
        return v ? String(v) : undefined;
    };
    return {classid: q('classid'), teacherId: q('teacher_id'), from: q('from'), to: q('to')};
}

adminRouter.get('/calls', async (c) => {
    const page = Math.max(1, Number(c.req.query('page')) || 1);
    const pageSize = Math.min(100, Math.max(1, Number(c.req.query('page_size')) || 20));
    return c.json(await listGlobalCalls({...globalCallFilters(c), page, pageSize}));
});

/** GET /api/admin/calls/export — CSV 导出 */
adminRouter.get('/calls/export', async (c) => {
    const result = await listGlobalCalls({...globalCallFilters(c), page: 1, pageSize: 10000});
    const header = ['id', '教室', '类型', '学生', '内容', '原因', '地点', '呼叫老师', '状态', '创建时间', '播报时间'];
    const lines = [header.join(',')];
    for (const call of result.items) {
        const isNotice = call.kind === 'notice';
        lines.push([
            call.id, csvCell(call.classroom_name ?? call.classid), isNotice ? '通知' : '呼叫',
            csvCell(call.student_name), csvCell(call.content), csvCell(call.reason), csvCell(call.location),
            csvCell(call.teacher_name), call.status,
            csvCell(call.created_at), csvCell(call.played_at ?? ''),
        ].join(','));
    }
    // 前缀 BOM,保证 Excel 按 UTF-8 识别中文
    return c.body('\uFEFF' + lines.join('\n'), 200, {
        'Content-Type': 'text/csv; charset=utf-8',
        'Content-Disposition': 'attachment; filename="calls.csv"',
    });
});

function csvCell(v: unknown): string {
    const s = String(v ?? '');
    if (/[",\n]/.test(s)) return '"' + s.replace(/"/g, '""') + '"';
    return s;
}

// ---- 审计日志 ----

adminRouter.get('/audit-logs', async (c) => {
    const page = Math.max(1, Number(c.req.query('page')) || 1);
    const pageSize = Math.min(100, Math.max(1, Number(c.req.query('page_size')) || 20));
    const adminId = c.req.query('admin_id');
    const action = c.req.query('action');
    return c.json(await listAuditLogs({
        adminId: adminId ? String(adminId) : undefined,
        action: action ? String(action) : undefined,
        page, pageSize,
    }));
});
