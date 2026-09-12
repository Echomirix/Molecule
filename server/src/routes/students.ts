import {Router} from 'express';
import {HttpError, requireClassroomAccess, requireTeacher} from '../middleware.js';
import {addStudent, batchImportStudents, deleteStudent, listStudents} from '../services/students.js';

export const studentsRouter = Router();
studentsRouter.use(requireTeacher);

async function requireAccess(req: any): Promise<string> {
    const classid = String(req.query.classid ?? req.body?.classid ?? '');
    if (!classid) throw new HttpError(400, '缺少教室');
    await requireClassroomAccess(req, classid);
    return classid;
}

/** GET /api/students?classid= — 名单 */
studentsRouter.get('/', async (req, res, next) => {
    try {
        const classid = await requireAccess(req);
        res.json({items: await listStudents(classid)});
    } catch (err) {
        next(err);
    }
});

/** POST /api/students — 新增单个 */
studentsRouter.post('/', async (req, res, next) => {
    try {
        const classid = await requireAccess(req);
        const name = String(req.body?.name ?? '');
        const student = await addStudent(classid, name);
        res.status(201).json({student});
    } catch (err) {
        next(err);
    }
});

/** POST /api/students/batch-import — 批量导入(去重) */
studentsRouter.post('/batch-import', async (req, res, next) => {
    try {
        const classid = await requireAccess(req);
        const names: string[] = Array.isArray(req.body?.names) ? req.body.names.map(String) : [];
        const result = await batchImportStudents(classid, names);
        res.json(result);
    } catch (err) {
        next(err);
    }
});

/** DELETE /api/students/:id — 删除 */
studentsRouter.delete('/:id', async (req, res, next) => {
    try {
        const classid = String(req.query.classid ?? '');
        if (!classid) throw new HttpError(400, '缺少教室');
        await requireClassroomAccess(req, classid);
        await deleteStudent(classid, Number(req.params.id));
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});
