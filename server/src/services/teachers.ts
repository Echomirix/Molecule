import {pool} from '../db.js';
import {newUuid, randomToken} from '../crypto.js';
import {BIND_CODE_TTL_MS} from '../config.js';

export interface TeacherRow {
    id: string;
    name: string;
    disabled: boolean;
    created_at: string;
}

export interface AuthorizedClassroom {
    classid: string;
    name: string;
    online: boolean;
}

/** 教师已授权的教室列表(带名称与在线状态) */
export async function authorizedClassrooms(teacherId: string): Promise<AuthorizedClassroom[]> {
    const {rows} = await pool.query(
        `SELECT c.classid, c.name
         FROM teacher_classroom tc
                  JOIN classrooms c ON c.classid = tc.classroom_id
         WHERE tc.teacher_id = $1
         ORDER BY c.created_at ASC`,
        [teacherId],
    );
    return rows.map((r) => ({classid: r.classid, name: r.name, online: false}));
}

/** 教师是否被授权某教室 */
export async function isAuthorized(teacherId: string, classid: string): Promise<boolean> {
    const {rows} = await pool.query(
        `SELECT 1
         FROM teacher_classroom
         WHERE teacher_id = $1
           AND classroom_id = $2`,
        [teacherId, classid],
    );
    return rows.length > 0;
}

// ---- 绑定流程 ----

/** 创建教师,返回 id */
export async function createTeacher(name: string): Promise<string> {
    const id = newUuid();
    await pool.query(`INSERT INTO teachers (id, name)
                      VALUES ($1, $2)`, [id, name.trim()]);
    return id;
}

/** 生成一次性绑定码(5 分钟有效) */
export async function createBindCode(teacherId: string): Promise<string> {
    const token = randomToken();
    await pool.query(
        `INSERT INTO bind_codes (teacher_id, token, expires_at)
         VALUES ($1, $2, $3)`,
        [teacherId, token, new Date(Date.now() + BIND_CODE_TTL_MS)],
    );
    return token;
}

export interface BindResult {
    teacher_token: string;
    teacher_name: string;
    teacher_id: string;
}

/** 用 bind_token 换取 teacher_token(一次性) */
export async function bindTeacher(bindToken: string, deviceInfo?: string): Promise<BindResult> {
    const {rows} = await pool.query(
        `SELECT bc.id AS code_id, bc.teacher_id, bc.expires_at, bc.used, t.name, t.disabled
         FROM bind_codes bc
                  JOIN teachers t ON t.id = bc.teacher_id
         WHERE bc.token = $1`,
        [bindToken],
    );
    if (rows.length === 0) throw new Error('BIND_NOT_FOUND');
    const code = rows[0];
    if (code.used) throw new Error('BIND_USED');
    if (new Date(code.expires_at).getTime() < Date.now()) throw new Error('BIND_EXPIRED');
    if (code.disabled) throw new Error('TEACHER_DISABLED');

    const teacherToken = randomToken();
    await pool.query(
        `UPDATE bind_codes
         SET used = true
         WHERE id = $1`,
        [code.code_id],
    );
    await pool.query(
        `INSERT INTO teacher_tokens (teacher_id, token, device_info)
         VALUES ($1, $2, $3)`,
        [code.teacher_id, teacherToken, deviceInfo ?? null],
    );
    return {teacher_token: teacherToken, teacher_name: code.name, teacher_id: code.teacher_id};
}

/** 退出当前设备:删除该 token */
export async function revokeToken(token: string): Promise<void> {
    await pool.query(`DELETE
                      FROM teacher_tokens
                      WHERE token = $1`, [token]);
}

/** 用 teacher_token 查询教师信息(供 /api/auth/me) */
export async function teacherByToken(token: string): Promise<{ teacher_id: string; name: string } | null> {
    const {rows} = await pool.query(
        `SELECT t.id, t.name, t.disabled
         FROM teacher_tokens tk
                  JOIN teachers t ON t.id = tk.teacher_id
         WHERE tk.token = $1`,
        [token],
    );
    if (rows.length === 0) return null;
    return {teacher_id: rows[0].id, name: rows[0].name};
}
