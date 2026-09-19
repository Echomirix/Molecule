import bcrypt from 'bcryptjs';

/**
 * 生成随机 token(教师会话/绑定码),hex 长度 64。
 *
 * 用 Web Crypto(全局 crypto)而非 node:crypto:前者在 Node 18+ 与边缘运行时
 * 都是标准全局对象,后者在 Workers 里不存在。同一个实现两端通用,无需注入。
 */
export function randomToken(): string {
    const bytes = crypto.getRandomValues(new Uint8Array(32));
    return Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
}

export function newUuid(): string {
    return crypto.randomUUID();
}

// 密码哈希仍用 bcryptjs:它是纯 JS 实现,不依赖 node:crypto,能直接打包进 Workers。
// 换成 Web Crypto 的 PBKDF2 会让已入库的 bcrypt 哈希全部失效(管理员必须重置密码),
// 属于需要单独确认的迁移决策,不在本次改动范围内。
export async function hashPassword(plain: string): Promise<string> {
    return bcrypt.hash(plain, 10);
}

export async function verifyPassword(plain: string, hash: string): Promise<boolean> {
    return bcrypt.compare(plain, hash);
}
