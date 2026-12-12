import type {Context, MiddlewareHandler} from 'hono';
import type {ContentfulStatusCode} from 'hono/utils/http-status';
import {pool} from './db.js';
import {fromHex, toHex} from './crypto.js';

export class HttpError extends Error {
    status: number;

    constructor(status: number, message: string) {
        super(message);
        this.status = status;
    }
}

/** 请求级数据(经 c.set / c.get 传递,替代 Express 往 req 上挂属性) */
export interface TeacherInfo {
    teacherId: string;
    teacherName: string;
}

export interface AdminInfo {
    adminId: string;
    username: string;
}

export type AppEnv = {
    Variables: {
        teacher: TeacherInfo;
        admin: AdminInfo;
    };
};

/**
 * 从 Authorization 头的值里取出 Bearer token;缺失或格式不对返回 null。
 * 拆成纯函数是为了可单测 —— 不必构造 Context。
 */
export function parseBearer(header: string | undefined): string | null {
    if (!header) return null;
    const m = /^Bearer\s+(.+)$/i.exec(header);
    return m ? m[1]!.trim() : null;
}

export function bearerToken(c: Context): string | null {
    return parseBearer(c.req.header('authorization'));
}

/** teacher_token 鉴权:校验 token 有效 + 教师未禁用,写入 c.get('teacher') */
export const requireTeacher: MiddlewareHandler<AppEnv> = async (c, next) => {
    const token = bearerToken(c);
    if (!token) throw new HttpError(401, '未认证');
    const {rows} = await pool.query(
        `SELECT t.id, t.name, t.disabled, tk.last_used_at
         FROM teacher_tokens tk
                  JOIN teachers t ON t.id = tk.teacher_id
         WHERE tk.token = $1`,
        [token],
    );
    if (rows.length === 0) throw new HttpError(401, '会话无效');
    const t = rows[0];
    if (t.disabled) throw new HttpError(401, '账号已停用');
    // 每 5 分钟最多写一次。条件更新让并发请求只有第一个请求能刷新时间戳。
    const lastUsedAt = t.last_used_at instanceof Date ? t.last_used_at.getTime() : Date.parse(String(t.last_used_at ?? ''));
    if (!Number.isFinite(lastUsedAt) || lastUsedAt <= Date.now() - 5 * 60_000) {
        pool.query(
            'UPDATE teacher_tokens SET last_used_at = $2 WHERE token = $1 AND (last_used_at IS NULL OR last_used_at <= $3)',
            [token, new Date(), new Date(Date.now() - 5 * 60_000)],
        ).catch(() => {});
    }
    c.set('teacher', {teacherId: t.id, teacherName: t.name});
    await next();
};

/** 校验当前教师对目标 classid 有授权,否则 403 */
export async function requireClassroomAccess(c: Context<AppEnv>, classid: string): Promise<void> {
    const teacherId = c.get('teacher').teacherId;
    const {rows} = await pool.query(
        `SELECT 1
         FROM teacher_classroom
         WHERE teacher_id = $1
           AND classroom_id = $2`,
        [teacherId, classid],
    );
    if (rows.length === 0) throw new HttpError(403, '无该教室权限');
}

// ---- 无状态 admin_token(签名 + 过期时间,登录时签发) ----

// 与 config.ts 同理:边缘运行时没有 process 全局,直接访问会抛 ReferenceError。
// Workers 侧需开启 nodejs_compat,并用 `wrangler secret put ADMIN_TOKEN_SECRET` 设置该值;
// 没设时会退回下面的开发默认值 —— 生产部署必须显式配置,否则签名密钥是公开的。
// 这里必须用 || 而不是 ??:.env 里写了 ADMIN_TOKEN_SECRET=(空值)时,
// ?? 会保留空串当作密钥 —— 那不是"没配置",而是一个人人可猜的密钥。
const ADMIN_SECRET =
    (globalThis as { process?: { env?: Record<string, string | undefined> } })
        .process?.env?.ADMIN_TOKEN_SECRET || 'molecule-dev-secret';
const ADMIN_TTL_MS = 24 * 60 * 60_000; // 24 小时

export interface AdminTokenPayload {
    adminId: string;
    exp: number;
}

/**
 * HMAC 密钥。用 Web Crypto 而非 node:crypto 的 createHmac —— 后者在 Workers 里不存在。
 *
 * subtle.sign / subtle.verify 由原生代码实现:一是不计入 JS 侧 CPU(免费版 10ms 的额度
 * 不会被签名运算吃掉),二是 verify 本身就是常数时间的签名比对,不需要手写比较。
 */
async function hmacKey(): Promise<CryptoKey> {
    return crypto.subtle.importKey(
        'raw',
        new TextEncoder().encode(ADMIN_SECRET),
        {name: 'HMAC', hash: 'SHA-256'},
        false,
        ['sign', 'verify'],
    );
}

export async function signAdminToken(adminId: string): Promise<string> {
    const exp = Date.now() + ADMIN_TTL_MS;
    const body = `${adminId}.${exp}`;
    const key = await hmacKey();
    const sig = await crypto.subtle.sign('HMAC', key, new TextEncoder().encode(body));
    return `${body}.${toHex(new Uint8Array(sig))}`;
}

export async function verifyAdminToken(token: string): Promise<AdminTokenPayload | null> {
    const parts = token.split('.');
    if (parts.length !== 3) return null;
    const [adminId, expStr, sigHex] = parts as [string, string, string];

    const exp = Number(expStr);
    if (!Number.isFinite(exp) || exp < Date.now()) return null;

    const sig = fromHex(sigHex);
    if (!sig) return null;

    const key = await hmacKey();
    const ok = await crypto.subtle.verify(
        'HMAC',
        key,
        sig as BufferSource,
        new TextEncoder().encode(`${adminId}.${expStr}`),
    );
    return ok ? {adminId, exp} : null;
}

/** admin_token 鉴权:校验签名与过期时间,并确认管理员仍存在 */
export const requireAdmin: MiddlewareHandler<AppEnv> = async (c, next) => {
    const token = bearerToken(c);
    if (!token) throw new HttpError(401, '未认证');
    const payload = await verifyAdminToken(token);
    if (!payload) throw new HttpError(401, '会话无效或已过期');
    const {rows} = await pool.query('SELECT id, username FROM admins WHERE id = $1', [payload.adminId]);
    if (rows.length === 0) throw new HttpError(401, '账号不存在');
    c.set('admin', {adminId: rows[0].id, username: rows[0].username});
    await next();
};

/**
 * 客户端 IP(审计日志用)。
 *
 * Hono 本身不提供客户端地址,而 Express 的 req.ip 是 Node 专有。改为读头:
 * 边缘平台给 cf-connecting-ip,反向代理给 x-forwarded-for / x-real-ip。
 * 直连且没有代理头时返回 null —— 总比记录一个错误的地址好。
 */
export function clientIp(c: Context): string | null {
    const direct = c.req.header('cf-connecting-ip') ?? c.req.header('x-real-ip');
    if (direct) return direct;
    const forwarded = c.req.header('x-forwarded-for');
    return forwarded ? (forwarded.split(',')[0]?.trim() || null) : null;
}

/**
 * 统一错误处理(app.onError)。
 *
 * Hono 的 handler 抛出的异常都会汇聚到这里,因此各路由里不再需要
 * try/catch + next(err) 这套样板,直接 throw 即可。
 */
export function errorHandler(err: Error, c: Context): Response {
    if (err instanceof HttpError) {
        return c.json({error: err.message}, err.status as ContentfulStatusCode);
    }
    console.error('[error] 未处理异常:', err);
    return c.json({error: '服务器内部错误'}, 500);
}
