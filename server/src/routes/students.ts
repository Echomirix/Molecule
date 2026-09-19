import {Hono} from 'hono';
import type {AppEnv} from '../middleware.js';
import {HttpError, requireClassroomAccess, requireTeacher} from '../middleware.js';
import {addStudent, batchImportStudents, deleteStudent, listStudents} from '../services/students.js';

export const studentsRouter = new Hono<AppEnv>();
studentsRouter.use(requireTeacher);

/** 教室来自查询串或请求体(后者需调用方先解析 JSON),校验授权后返回 */
async function requireAccess(c: any, body: any): Promise<string> {
    const classid = String(c.req.query('classid') ?? body?.classid ?? '');
    if (!classid) throw new HttpError(400, '缺少教室');
    await requireClassroomAccess(c, classid);
    return classid;
}

/** GET /api/students?classid= — 名单 */
studentsRouter.get('/', async (c) => {
    const classid = await requireAccess(c, null);
    return c.json({items: await listStudents(classid)});
});

/** POST /api/students — 新增单个 */
studentsRouter.post('/', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const classid = await requireAccess(c, body);
    const student = await addStudent(classid, String(body?.name ?? ''));
    return c.json({student}, 201);
});

/** POST /api/students/batch-import — 批量导入(去重) */
studentsRouter.post('/batch-import', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const classid = await requireAccess(c, body);
    const names: string[] = Array.isArray(body?.names) ? body.names.map(String) : [];
    return c.json(await batchImportStudents(classid, names));
});

/** DELETE /api/students/:id — 删除 */
studentsRouter.delete('/:id', async (c) => {
    const classid = c.req.query('classid') ?? '';
    if (!classid) throw new HttpError(400, '缺少教室');
    await requireClassroomAccess(c, classid);
    await deleteStudent(classid, Number(c.req.param('id')));
    return c.json({ok: true});
});
