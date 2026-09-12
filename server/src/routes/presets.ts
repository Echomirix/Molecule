import {Router} from 'express';
import {HttpError, requireClassroomAccess, requireTeacher} from '../middleware.js';
import {addPreset, deletePreset, listPresets, PresetKind} from '../services/presets.js';

export const presetsRouter = Router();
presetsRouter.use(requireTeacher);

async function requireAccess(req: any): Promise<string> {
    const classid = String(req.query.classid ?? req.body?.classid ?? '');
    if (!classid) throw new HttpError(400, '缺少教室');
    await requireClassroomAccess(req, classid);
    return classid;
}

/** GET /api/presets?classid=&kind= — 预设列表 */
presetsRouter.get('/', async (req, res, next) => {
    try {
        const classid = await requireAccess(req);
        const kind = req.query.kind ? String(req.query.kind) as PresetKind : undefined;
        res.json({items: await listPresets(classid, kind)});
    } catch (err) {
        next(err);
    }
});

/** POST /api/presets — 新增预设 */
presetsRouter.post('/', async (req, res, next) => {
    try {
        const classid = await requireAccess(req);
        const kind = String(req.body?.kind ?? '') as PresetKind;
        const value = String(req.body?.value ?? '');
        const preset = await addPreset(classid, kind, value);
        res.status(201).json({preset});
    } catch (err) {
        next(err);
    }
});

/** DELETE /api/presets/:id — 删除预设 */
presetsRouter.delete('/:id', async (req, res, next) => {
    try {
        const classid = String(req.query.classid ?? '');
        if (!classid) throw new HttpError(400, '缺少教室');
        await requireClassroomAccess(req, classid);
        await deletePreset(classid, Number(req.params.id));
        res.json({ok: true});
    } catch (err) {
        next(err);
    }
});
