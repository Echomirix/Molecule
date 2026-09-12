import {pool} from '../db.js';
import {HttpError} from '../middleware.js';
import {dedupeNames} from '../utils.js';

export interface Student {
    id: number;
    name: string;
}

export async function listStudents(classid: string): Promise<Student[]> {
    const {rows} = await pool.query(
        `SELECT id, name
         FROM students
         WHERE classid = $1
         ORDER BY id ASC`,
        [classid],
    );
    return rows;
}

export async function addStudent(classid: string, name: string): Promise<Student> {
    const trimmed = name.trim();
    if (!trimmed) throw new HttpError(400, '姓名不能为空');
    const {rows} = await pool.query(
        `INSERT INTO students (classid, name)
         VALUES ($1, $2) ON CONFLICT DO NOTHING RETURNING id, name`,
        [classid, trimmed],
    );
    if (rows.length === 0) throw new HttpError(409, `学生「${trimmed}」已存在`);
    return rows[0];
}

export async function deleteStudent(classid: string, id: number): Promise<void> {
    const {rowCount} = await pool.query(
        `DELETE
         FROM students
         WHERE classid = $1
           AND id = $2`,
        [classid, id],
    );
    if ((rowCount ?? 0) === 0) throw new HttpError(404, '学生不存在');
}

/** 批量导入:去重,返回 {added, skipped} */
export async function batchImportStudents(classid: string, names: string[]): Promise<{
    added: number;
    skipped: number;
    list: Student[]
}> {
    const existing = await listStudents(classid);
    const existingNames = new Set(existing.map((s) => s.name));
    const {toAdd, skipped} = dedupeNames(names, existingNames);
    if (toAdd.length === 0) return {added: 0, skipped, list: existing};

    for (const name of toAdd) {
        await pool.query(`INSERT INTO students (classid, name)
                          VALUES ($1, $2) ON CONFLICT DO NOTHING`, [classid, name]);
    }
    return {added: toAdd.length, skipped, list: await listStudents(classid)};
}
