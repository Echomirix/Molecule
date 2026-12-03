import {Hono} from 'hono';
import type {AppEnv} from '../middleware.js';
import {HttpError, requireClassroomAccess, requireTeacher} from '../middleware.js';
import {getClassroom, getClassroomStatus, registerClassroom} from '../services/classrooms.js';
import {authorizeClassrooms} from '../services/admin.js';
import {authorizedClassrooms} from '../services/teachers.js';
import {broadcastPlayerCommand} from '../broadcast.js';
import {isOnline} from '../services/presence.js';
import {enqueuePlayerCommand} from '../services/playerCommands.js';

export const classroomsRouter = new Hono<AppEnv>();

const UUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * GET /api/classrooms/lookup?classid= — 只查教室信息,不建立绑定
 *
 * 用于扫码后的二级确认:二维码里只有教室编号,名称得回服务器查,教师看到名称
 * 才能确认自己扫的是不是想加的教室。与 /:id/status 的区别在于这里不要求已授权
 * —— 恰恰是"尚未绑定"的教室才需要走这条路径。
 */
classroomsRouter.get('/lookup', requireTeacher, async (c) => {
    const classid = (c.req.query('classid') ?? '').trim();
    if (!UUID_RE.test(classid)) {
        throw new HttpError(400, '教室编号格式不正确,请确认扫的是教室端设置页的二维码');
    }

    const classroom = await getClassroom(classid);
    if (!classroom) {
        throw new HttpError(404, '教室不存在,请确认扫的是教室端设置页的二维码');
    }

    // 已在本教师列表中时给出提示,避免重复绑定后困惑"为什么没变化"
    const bound = (await authorizedClassrooms(c.get('teacher').teacherId))
        .some((x) => x.classid === classid);

    return c.json({
        classroom,
        classroom_online: await isOnline(classid),
        already_bound: bound,
    });
});

/**
 * POST /api/classrooms/bind — 教师扫描教室端二维码后自助登记该教室
 *
 * body: { classid }
 *
 * 二维码由 教室播报端设置页生成,内容就是教室编号。这一条把该教室加进当前教师的
 * 教室列表(teacher_classroom),省去管理员在后台逐个勾选。
 *
 * 安全说明:这属于"自助授权"—— 拿到二维码(拍照、截屏)就能绑定该教室。
 * 校园内网场景下可以接受,但它确实把授权的决定权从管理员交给了持码人。
 * 若要收紧,可以在这里加一条策略(例如仅允许绑定已由管理员预授权的教室)。
 */
classroomsRouter.post('/bind', requireTeacher, async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const classid = String(body?.classid ?? '').trim();
    if (!UUID_RE.test(classid)) {
        throw new HttpError(400, '教室编号格式不正确,请确认扫的是教室端设置页的二维码');
    }

    const classroom = await getClassroom(classid);
    if (!classroom) {
        throw new HttpError(404, '教室不存在,请确认扫的是教室端设置页的二维码');
    }

    // 幂等:已在列表中时重复绑定不会报错(ON CONFLICT DO NOTHING)
    await authorizeClassrooms(c.get('teacher').teacherId, [classid]);
    return c.json({classroom, classroom_online: await isOnline(classid)});
});

/** POST /api/classrooms/register — 教室播报端注册生成 classid(无需教师鉴权) */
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
    // 两条通道都只是"让 教室播报端执行动作",重复执行是幂等的,不会重复播报。
    await enqueuePlayerCommand(classid, action);
    broadcastPlayerCommand(classid, action);

    return c.json({ok: true, classid, action, classroom_online: await isOnline(classid)});
});
