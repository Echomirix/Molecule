import {pool} from '../db.js';
import {HttpError} from '../middleware.js';

export type PresetKind = 'reason' | 'location';

export interface Preset {
    id: number;
    kind: PresetKind;
    value: string;
}

export async function listPresets(classid: string, kind?: PresetKind): Promise<Preset[]> {
    const {rows} = kind
        ? await pool.query(`SELECT id, kind, value
                            FROM presets
                            WHERE classid = $1
                              AND kind = $2
                            ORDER BY id ASC`, [classid, kind])
        : await pool.query(`SELECT id, kind, value
                            FROM presets
                            WHERE classid = $1
                            ORDER BY kind, id ASC`, [classid]);
    return rows;
}

export async function addPreset(classid: string, kind: PresetKind, value: string): Promise<Preset> {
    if (kind !== 'reason' && kind !== 'location') throw new HttpError(400, '预设类型无效');
    const trimmed = value.trim();
    if (!trimmed) throw new HttpError(400, '预设值不能为空');
    const {rows} = await pool.query(
        `INSERT INTO presets (classid, kind, value)
         VALUES ($1, $2, $3) RETURNING id, kind, value`,
        [classid, kind, trimmed],
    );
    return rows[0];
}

export async function deletePreset(classid: string, id: number): Promise<void> {
    const {rowCount} = await pool.query(
        `DELETE
         FROM presets
         WHERE classid = $1
           AND id = $2`,
        [classid, id],
    );
    if ((rowCount ?? 0) === 0) throw new HttpError(404, '预设不存在');
}
