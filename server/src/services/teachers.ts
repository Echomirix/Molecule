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
    classrooms: AuthorizedClassroom[];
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
    if (new Date(code.expires_at).getTime() <= Date.now()) throw new Error('BIND_EXPIRED');
    if (code.disabled) throw new Error('TEACHER_DISABLED');

    // 兑换后任何响应所需查询失败，都不能留下已消费但客户端未收到 token 的绑定码。
    const classrooms = await authorizedClassrooms(code.teacher_id);
    const teacherToken = randomToken();
    const results = await pool.batch([
        // PostgreSQL 对绑定码行加锁并串行化并发兑换；D1 batch 在事务内顺序执行。
        {sql: 'UPDATE bind_codes SET used = used WHERE token = $1', params: [bindToken]},
        {
            sql: `INSERT INTO teacher_tokens (teacher_id, token, device_info)
                  SELECT bc.teacher_id, $2, $3
                  FROM bind_codes bc
                           JOIN teachers t ON t.id = bc.teacher_id
                  WHERE bc.token = $1 AND bc.used = false AND bc.expires_at > ${pool.nowSql()} AND t.disabled = false
                  RETURNING token`,
            params: [bindToken, teacherToken, deviceInfo ?? null],
        },
        {
            sql: `UPDATE bind_codes SET used = true
                  WHERE token = $1 AND EXISTS (SELECT 1 FROM teacher_tokens WHERE token = $2)`,
            params: [bindToken, teacherToken],
        },
    ]);
    if (results[1]?.rows.length !== 1) {
        // 原子 batch 没有创建 token；码仍未消费，可准确区分失败原因。
        const current = await pool.query(
            `SELECT bc.used, bc.expires_at, t.disabled
             FROM bind_codes bc JOIN teachers t ON t.id = bc.teacher_id
             WHERE bc.token = $1`,
            [bindToken],
        );
        if (current.rows.length === 0) throw new Error('BIND_NOT_FOUND');
        if (current.rows[0].used) throw new Error('BIND_USED');
        if (new Date(current.rows[0].expires_at).getTime() <= Date.now()) throw new Error('BIND_EXPIRED');
        if (current.rows[0].disabled) throw new Error('TEACHER_DISABLED');
        throw new Error('BIND_FAILED');
    }
    return {teacher_token: teacherToken, teacher_name: code.name, teacher_id: code.teacher_id, classrooms};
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
