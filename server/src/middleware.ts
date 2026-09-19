import type {NextFunction, Request, Response} from 'express';
import {pool} from './db.js';
// ---- 无状态 admin_token(签名 + 过期时间,登录时签发) ----
import {createHmac, timingSafeEqual} from 'node:crypto';

export class HttpError extends Error {
    status: number;

    constructor(status: number, message: string) {
        super(message);
        this.status = status;
    }
}

/** 从 Authorization: Bearer <token> 提取 token,缺失返回 null */
export function bearerToken(req: Request): string | null {
    const header = req.headers.authorization;
    if (!header) return null;
    const m = /^Bearer\s+(.+)$/i.exec(header);
    return m ? m[1].trim() : null;
}

/** teacher_token 鉴权中间件:校验 token 有效 + 教师未禁用,注入 req.teacher */
export async function requireTeacher(req: Request, _res: Response, next: NextFunction): Promise<void> {
    try {
        const token = bearerToken(req);
        if (!token) throw new HttpError(401, '未认证');
        const {rows} = await pool.query(
            `SELECT t.id, t.name, t.disabled
             FROM teacher_tokens tk
                      JOIN teachers t ON t.id = tk.teacher_id
             WHERE tk.token = $1`,
            [token],
        );
        if (rows.length === 0) throw new HttpError(401, '会话无效');
        const t = rows[0];
        if (t.disabled) throw new HttpError(401, '账号已停用');
        // 更新 last_used_at(异步,不阻塞)。
        // 时间由应用层传入而非 SQL 里的 now():D1/SQLite 没有 now() 函数,
        // 统一参数化之后同一条语句在两种运行时都能跑(约定见 db.ts 顶部)。
        pool.query('UPDATE teacher_tokens SET last_used_at = $2 WHERE token = $1', [token, new Date()]).catch(() => {
        });
        req.teacher = {teacherId: t.id, teacherName: t.name};
        next();
    } catch (err) {
        next(err);
    }
}

/** 校验当前教师对目标 classid 有授权,否则 403 */
export async function requireClassroomAccess(req: Request, classid: string): Promise<void> {
    const teacherId = req.teacher!.teacherId;
    const {rows} = await pool.query(
        `SELECT 1
         FROM teacher_classroom
         WHERE teacher_id = $1
           AND classroom_id = $2`,
        [teacherId, classid],
    );
    if (rows.length === 0) throw new HttpError(403, '无该教室权限');
}

/** admin_token 鉴权:方案 §9 采用会话式 admin_token 存 sessionStorage。此处用无状态签名 token 简化,
 *  登录时签发,中间件校验。见 admin.ts 的签发/校验实现。 */
export async function requireAdmin(req: Request, _res: Response, next: NextFunction): Promise<void> {
    try {
        const token = bearerToken(req);
        if (!token) throw new HttpError(401, '未认证');
        const payload = verifyAdminToken(token);
        if (!payload) throw new HttpError(401, '会话无效或已过期');
        // 校验管理员仍存在且未被删除
        const {rows} = await pool.query('SELECT id, username FROM admins WHERE id = $1', [payload.adminId]);
        if (rows.length === 0) throw new HttpError(401, '账号不存在');
        req.admin = {adminId: rows[0].id, username: rows[0].username};
        next();
    } catch (err) {
        next(err);
    }
}

const ADMIN_SECRET = process.env.ADMIN_TOKEN_SECRET ?? 'call-system-dev-secret';
const ADMIN_TTL_MS = 12 * 60 * 60_000; // 12 小时

interface AdminTokenPayload {
    adminId: string;
    exp: number;
}

export function signAdminToken(adminId: string): string {
    const exp = Date.now() + ADMIN_TTL_MS;
    const body = `${adminId}.${exp}`;
    const sig = createHmac('sha256', ADMIN_SECRET).update(body).digest('hex');
    return `${body}.${sig}`;
}

export function verifyAdminToken(token: string): AdminTokenPayload | null {
    const parts = token.split('.');
    if (parts.length !== 3) return null;
    const [adminId, expStr, sig] = parts;
    const exp = Number(expStr);
    if (!Number.isFinite(exp) || exp < Date.now()) return null;
    const body = `${adminId}.${expStr}`;
    const expect = createHmac('sha256', ADMIN_SECRET).update(body).digest('hex');
    const a = Buffer.from(sig, 'hex');
    const b = Buffer.from(expect, 'hex');
    if (a.length !== b.length || !timingSafeEqual(a, b)) return null;
    return {adminId, exp};
}

/** 统一错误处理中间件 */
export function errorHandler(err: unknown, _req: Request, res: Response, _next: NextFunction): void {
    if (err instanceof HttpError) {
        res.status(err.status).json({error: err.message});
        return;
    }
    console.error('[error] 未处理异常:', err);
    res.status(500).json({error: '服务器内部错误'});
}
