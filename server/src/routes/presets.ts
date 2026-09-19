import {Hono} from 'hono';
import type {AppEnv} from '../middleware.js';
import {HttpError, requireClassroomAccess, requireTeacher} from '../middleware.js';
import {addPreset, deletePreset, listPresets, PresetKind} from '../services/presets.js';

export const presetsRouter = new Hono<AppEnv>();
presetsRouter.use(requireTeacher);

/** 教室来自查询串或请求体(后者需调用方先解析 JSON),校验授权后返回 */
async function requireAccess(c: any, body: any): Promise<string> {
    const classid = String(c.req.query('classid') ?? body?.classid ?? '');
    if (!classid) throw new HttpError(400, '缺少教室');
    await requireClassroomAccess(c, classid);
    return classid;
}

/** GET /api/presets?classid=&kind= — 预设列表 */
presetsRouter.get('/', async (c) => {
    const classid = await requireAccess(c, null);
    const kindRaw = c.req.query('kind');
    const kind = kindRaw ? (kindRaw as PresetKind) : undefined;
    return c.json({items: await listPresets(classid, kind)});
});

/** POST /api/presets — 新增预设 */
presetsRouter.post('/', async (c) => {
    const body: any = await c.req.json().catch(() => ({}));
    const classid = await requireAccess(c, body);
    const kind = String(body?.kind ?? '') as PresetKind;
    const value = String(body?.value ?? '');
    const preset = await addPreset(classid, kind, value);
    return c.json({preset}, 201);
});

/** DELETE /api/presets/:id — 删除预设 */
presetsRouter.delete('/:id', async (c) => {
    const classid = c.req.query('classid') ?? '';
    if (!classid) throw new HttpError(400, '缺少教室');
    await requireClassroomAccess(c, classid);
    await deletePreset(classid, Number(c.req.param('id')));
    return c.json({ok: true});
});
