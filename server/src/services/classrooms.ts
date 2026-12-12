import {pool} from '../db.js';
import {newUuid} from '../crypto.js';
import {S_ONLINE_WINDOW_MS} from '../config.js';

export interface ClassroomStatus {
    classid: string;
    name: string;
    online: boolean;
    last_seen_at: string | null;
    player_status: Record<string, unknown> | null;
    player_status_at: string | null;
}

function dateString(value: unknown): string | null {
    return value instanceof Date ? value.toISOString() : value == null ? null : String(value);
}

function toStatus(row: any, online: boolean): ClassroomStatus {
    let playerStatus: Record<string, unknown> | null = null;
    if (typeof row.player_status === 'string') {
        try { playerStatus = JSON.parse(row.player_status); } catch { /* 旧数据不可解析时显示未知 */ }
    }
    return {
        classid: String(row.classid), name: row.name, online,
        last_seen_at: dateString(row.last_seen_at),
        player_status: playerStatus,
        player_status_at: dateString(row.player_status_at),
    };
}

export async function registerClassroom(name?: string): Promise<{ classid: string; name: string }> {
    const classid = newUuid();
    const {rows} = await pool.query(
        `INSERT INTO classrooms (classid, name)
         VALUES ($1, $2) RETURNING classid, name`,
        [classid, name?.trim() || ''],
    );
    return rows[0];
}

export async function classroomExists(classid: string): Promise<boolean> {
    const {rows} = await pool.query(`SELECT 1
                                     FROM classrooms
                                     WHERE classid = $1`, [classid]);
    return rows.length > 0;
}

/** 确保教室存在:教室播报端首次连接时自动登记(不存在则插入空名称教室) */
export async function ensureClassroom(classid: string): Promise<void> {
    await pool.query(
        `INSERT INTO classrooms (classid, name)
         VALUES ($1, '') ON CONFLICT (classid) DO NOTHING`,
        [classid],
    );
}

/**
 * 按编号取教室基本信息,不存在返回 null。
 * 与 getClassroomStatus 的区别:不带在线判定(少一次查询),
 * 供"先校验存在性再操作"的场景使用(如扫码绑定)。
 */
export async function getClassroom(classid: string): Promise<{ classid: string; name: string } | null> {
    const {rows} = await pool.query(`SELECT classid, name
                                     FROM classrooms
                                     WHERE classid = $1`, [classid]);
    if (rows.length === 0) return null;
    return {classid: rows[0].classid, name: rows[0].name};
}

export async function getClassroomStatus(classid: string): Promise<ClassroomStatus> {
    const {rows} = await pool.query(`SELECT classid, name, last_seen_at, player_status, player_status_at
                                     FROM classrooms
                                     WHERE classid = $1`, [classid]);
    if (rows.length === 0) throw new Error('教室不存在');
    return toStatus(rows[0], isOnlineFromLastSeen(rows[0].last_seen_at));
}

function isOnlineFromLastSeen(lastSeenAt: unknown): boolean {
    if (!lastSeenAt) return false;
    const timestamp = lastSeenAt instanceof Date ? lastSeenAt.getTime() : new Date(String(lastSeenAt)).getTime();
    return Number.isFinite(timestamp) && timestamp > Date.now() - S_ONLINE_WINDOW_MS;
}

export async function listClassrooms(): Promise<ClassroomStatus[]> {
    const {rows} = await pool.query(`SELECT classid, name, last_seen_at, player_status, player_status_at
                                     FROM classrooms
                                     ORDER BY created_at ASC`);
    return rows.map((row) => toStatus(row, isOnlineFromLastSeen(row.last_seen_at)));
}

export async function renameClassroom(classid: string, name: string): Promise<void> {
    await pool.query(`UPDATE classrooms
                      SET name = $1
                      WHERE classid = $2`, [name.trim(), classid]);
}

/**
 * 删除教室。schema 里 students / presets / calls / teacher_classroom 均以
 * ON DELETE CASCADE 引用 classrooms,因此这一条 DELETE 会级联清空该教室的全部关联数据
 * (学生名单、预设、教师授权、呼叫记录)。调用方需自行提示用户不可恢复。
 */
export async function deleteClassroom(classid: string): Promise<void> {
    const {rowCount} = await pool.query(`DELETE
                                         FROM classrooms
                                         WHERE classid = $1`, [classid]);
    if ((rowCount ?? 0) === 0) throw new Error('教室不存在');
}
