import {pool} from '../db.js';
import {HttpError} from '../middleware.js';
import {newUuid} from '../crypto.js';

// ---- 教师管理 ----

export async function listTeachers(): Promise<any[]> {
    const {rows} = await pool.query(
        `SELECT t.id,
                t.name,
                t.disabled,
                t.created_at,
                (SELECT CAST(count(*) AS INTEGER) FROM teacher_classroom tc WHERE tc.teacher_id = t.id) AS classroom_count,
                (SELECT CAST(count(*) AS INTEGER) FROM teacher_tokens tk WHERE tk.teacher_id = t.id)    AS device_count
         FROM teachers t
         ORDER BY t.created_at ASC`,
    );
    return rows;
}

export async function createTeacher(name: string): Promise<string> {
    const id = newUuid();
    const n = name.trim();
    if (!n) throw new HttpError(400, '姓名不能为空');
    await pool.query(`INSERT INTO teachers (id, name)
                      VALUES ($1, $2)`, [id, n]);
    return id;
}

export async function updateTeacher(id: string, patch: { name?: string; disabled?: boolean }): Promise<void> {
    const sets: string[] = [];
    const values: unknown[] = [];
    if (patch.name !== undefined) {
        sets.push(`name = $${values.length + 1}`);
        values.push(patch.name.trim() || null);
    }
    if (patch.disabled !== undefined) {
        sets.push(`disabled = $${values.length + 1}`);
        values.push(patch.disabled);
    }
    if (sets.length === 0) return;
    values.push(id);
    await pool.query(`UPDATE teachers
                      SET ${sets.join(', ')}
                      WHERE id = $${values.length}`, values);
}

/** 物理删除教师:应用层级联删除 tokens/bind_codes/授权;calls.teacher_id 置空 */
export async function deleteTeacher(id: string): Promise<void> {
    await pool.query('DELETE FROM teacher_tokens WHERE teacher_id = $1', [id]);
    await pool.query('DELETE FROM bind_codes WHERE teacher_id = $1', [id]);
    await pool.query('DELETE FROM teacher_classroom WHERE teacher_id = $1', [id]);
    await pool.query('UPDATE calls SET teacher_id = NULL WHERE teacher_id = $1', [id]);
    const {rowCount} = await pool.query('DELETE FROM teachers WHERE id = $1', [id]);
    if ((rowCount ?? 0) === 0) throw new HttpError(404, '教师不存在');
}

export async function listTeacherDevices(teacherId: string): Promise<any[]> {
    const {rows} = await pool.query(
        `SELECT id, token, device_info, created_at, last_used_at
         FROM teacher_tokens
         WHERE teacher_id = $1
         ORDER BY created_at DESC`,
        [teacherId],
    );
    // 不返回完整 token,仅返回前 8 位便于识别
    return rows.map((r) => ({...r, token_prefix: r.token.slice(0, 8)}));
}

export async function revokeDevice(tokenId: number, teacherId: string): Promise<void> {
    const {rowCount} = await pool.query(
        `DELETE
         FROM teacher_tokens
         WHERE id = $1
           AND teacher_id = $2`,
        [tokenId, teacherId],
    );
    if ((rowCount ?? 0) === 0) throw new HttpError(404, '设备不存在');
}

export async function revokeAllDevices(teacherId: string): Promise<number> {
    const {rowCount} = await pool.query(`DELETE
                                         FROM teacher_tokens
                                         WHERE teacher_id = $1`, [teacherId]);
    return rowCount ?? 0;
}

// ---- 授权管理 ----

export async function authorizeClassrooms(teacherId: string, classroomIds: string[]): Promise<void> {
    for (const cid of classroomIds) {
        await pool.query(
            `INSERT INTO teacher_classroom (teacher_id, classroom_id)
             VALUES ($1, $2) ON CONFLICT DO NOTHING`,
            [teacherId, cid],
        );
    }
}

export async function unauthorizeClassroom(teacherId: string, classid: string): Promise<void> {
    await pool.query(
        `DELETE
         FROM teacher_classroom
         WHERE teacher_id = $1
           AND classroom_id = $2`,
        [teacherId, classid],
    );
}

// ---- 全局记录查询 ----

export async function listGlobalCalls(params: {
    classid?: string;
    teacherId?: string;
    from?: string;
    to?: string;
    page: number;
    pageSize: number;
}): Promise<{ items: any[]; total: number; page: number; page_size: number }> {
    const where: string[] = [];
    const values: unknown[] = [];
    if (params.classid) {
        where.push(`c.classid = $${values.length + 1}`);
        values.push(params.classid);
    }
    if (params.teacherId) {
        where.push(`c.teacher_id = $${values.length + 1}`);
        values.push(params.teacherId);
    }
    if (params.from) {
        where.push(`c.created_at >= $${values.length + 1}`);
        values.push(params.from);
    }
    if (params.to) {
        where.push(`c.created_at <= $${values.length + 1}`);
        values.push(params.to);
    }
    const whereSql = where.length ? `WHERE ${where.join(' AND ')}` : '';

    const {rows: countRows} = await pool.query(
        `SELECT CAST(count(*) AS INTEGER) AS total
         FROM calls c ${whereSql}`,
        values,
    );
    const total = countRows[0].total;
    const offset = (params.page - 1) * params.pageSize;
    const {rows} = await pool.query(
        `SELECT c.*, cr.name AS classroom_name
         FROM calls c
                  LEFT JOIN classrooms cr ON cr.classid = c.classid
             ${whereSql}
         ORDER BY c.created_at DESC, c.id DESC
             LIMIT $${values.length + 1}
         OFFSET $${values.length + 2}`,
        [...values, params.pageSize, offset],
    );
    return {items: rows, total, page: params.page, page_size: params.pageSize};
}

// ---- 审计日志 ----

export async function listAuditLogs(params: {
    adminId?: string;
    action?: string;
    page: number;
    pageSize: number;
}): Promise<{ items: any[]; total: number; page: number; page_size: number }> {
    const where: string[] = [];
    const values: unknown[] = [];
    if (params.adminId) {
        where.push(`admin_id = $${values.length + 1}`);
        values.push(params.adminId);
    }
    if (params.action) {
        where.push(`action = $${values.length + 1}`);
        values.push(params.action);
    }
    const whereSql = where.length ? `WHERE ${where.join(' AND ')}` : '';
    const {rows: countRows} = await pool.query(`SELECT CAST(count(*) AS INTEGER) AS total
                                                FROM audit_logs ${whereSql}`, values);
    const total = countRows[0].total;
    const offset = (params.page - 1) * params.pageSize;
    const {rows} = await pool.query(
        `SELECT *
         FROM audit_logs ${whereSql}
         ORDER BY created_at DESC, id DESC LIMIT $${values.length + 1}
         OFFSET $${values.length + 2}`,
        [...values, params.pageSize, offset],
    );
    return {items: rows, total, page: params.page, page_size: params.pageSize};
}

// ---- 仪表盘 ----

export async function dashboardStats(): Promise<{
    classrooms: number;
    teachers: number;
    todayCalls: number;
    onlineClassrooms: number;
}> {
    // "今天 0 点"由应用层算好:date_trunc('day', now()) 是 PostgreSQL 专有写法,
    // D1/SQLite 里没有 date_trunc / now
    const startOfDay = new Date();
    startOfDay.setHours(0, 0, 0, 0);

    const [classrooms, teachers, todayCalls] = await Promise.all([
        pool.query(`SELECT CAST(count(*) AS INTEGER) AS c
                    FROM classrooms`),
        pool.query(`SELECT CAST(count(*) AS INTEGER) AS c
                    FROM teachers`),
        pool.query(`SELECT CAST(count(*) AS INTEGER) AS c
                    FROM calls
                    WHERE created_at >= $1`, [startOfDay]),
    ]);
    return {
        classrooms: classrooms.rows[0].c,
        teachers: teachers.rows[0].c,
        todayCalls: todayCalls.rows[0].c,
        onlineClassrooms: 0, // 由路由层填充在线数
    };
}
