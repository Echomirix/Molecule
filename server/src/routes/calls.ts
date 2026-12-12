import {Hono} from 'hono';
import type {AppEnv} from '../middleware.js';
import {HttpError, requireClassroomAccess, requireTeacher} from '../middleware.js';
import {cancelCall, createCall, getCall, listCalls, listQueue, requeueCall} from '../services/calls.js';
import {isOnline} from '../services/presence.js';
import type {CallKind, CallStatus} from '../types.js';
import {getClassroomStatus} from '../services/classrooms.js';
import {hasQueuePush} from '../broadcast.js';

export const callsRouter = new Hono<AppEnv>();
callsRouter.use(requireTeacher);

/** POST /api/calls — 创建呼叫或通知，立即入队 */
callsRouter.post('/', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const {classid, kind: rawKind, student_name, reason, location, content} = body ?? {};
    const dismissDelaySec = body?.dismiss_delay_sec === undefined ? 3 : body.dismiss_delay_sec;
    if (!classid) throw new HttpError(400, '缺少教室');
    if (!Number.isInteger(dismissDelaySec) || dismissDelaySec < 0 || dismissDelaySec > 300) {
        throw new HttpError(400, '收起延迟必须是 0 到 300 秒的整数');
    }

    const kind: CallKind = rawKind === 'notice' ? 'notice' : 'call';
    const isNotice = kind === 'notice';

    const contentText = content ? String(content).trim() : '';
    const studentText = student_name ? String(student_name).trim() : '';

    if (isNotice && !contentText) throw new HttpError(400, '缺少通知内容');
    if (!isNotice && !studentText) throw new HttpError(400, '缺少学生姓名');
    if (contentText.length > 500) throw new HttpError(400, '通知内容过长(最多 500 字)');

    const cid = String(classid);
    await requireClassroomAccess(c, cid);
    const teacher = c.get('teacher');
    const call = await createCall({
        classid: cid,
        teacherId: teacher.teacherId,
        teacherName: teacher.teacherName,
        kind,
        // 通知没有学生/地点/原因
        studentName: isNotice ? '' : studentText,
        content: contentText,
        reason: isNotice ? '' : (reason ? String(reason).trim() : ''),
        location: isNotice ? '' : (location ? String(location).trim() : '办公室'),
        dismissDelaySec,
    });
    return c.json({call, classroom_online: await isOnline(cid)}, 201);
});

/** DELETE /api/calls/:id — 撤销本人呼叫 */
callsRouter.delete('/:id', async (c) => {
    const call = await cancelCall({
        callId: c.req.param('id'),
        teacherId: c.get('teacher').teacherId,
    });
    return c.json({call});
});

/** POST /api/calls/:id/requeue — 将历史记录立即重新入队 */
callsRouter.post('/:id/requeue', async (c) => {
    const id = c.req.param('id');
    const existing = await getCall(id);
    await requireClassroomAccess(c, existing.classid);
    const call = await requeueCall(id);
    return c.json({call, classroom_online: await isOnline(existing.classid)});
});

/** GET /api/calls/queue — 当前教室未播队列(实时) */
callsRouter.get('/queue', async (c) => {
    const classid = c.req.query('classid') ?? '';
    if (!classid) throw new HttpError(400, '缺少教室');
    await requireClassroomAccess(c, classid);
    const [items, classroomStatus] = await Promise.all([listQueue(classid), getClassroomStatus(classid)]);
    return c.json({items, classroom_status: classroomStatus, websocket: hasQueuePush()});
});

/** GET /api/calls — 队列/历史分页查询 */
callsRouter.get('/', async (c) => {
    const classid = c.req.query('classid') ?? '';
    if (!classid) throw new HttpError(400, '缺少教室');
    await requireClassroomAccess(c, classid);

    const page = Math.max(1, Number(c.req.query('page')) || 1);
    const pageSize = Math.min(100, Math.max(1, Number(c.req.query('page_size')) || 20));

    // 兼容 ?status=a,b 与 ?status=a&status=b 两种写法(后者用 queries 取全部值)
    const raw = c.req.queries('status');
    const status = raw && raw.length > 0 ? raw.flatMap((s) => s.split(',')) : undefined;

    const result = await listCalls({classid, status: status as CallStatus[] | undefined, page, pageSize});
    return c.json(result);
});
