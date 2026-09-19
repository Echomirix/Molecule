/**
 * 随机数与密码哈希。
 *
 * 全部基于 Web Crypto(全局 crypto),不使用 node:crypto —— 后者在边缘运行时不存在,
 * 而前者在 Node 18+ 与 Workers 上都是标准全局对象。因此两端共用同一份实现,无需注入。
 */

/**
 * PBKDF2 迭代次数。
 *
 * 取 100,000 而不是 OWASP 当前推荐的更高值,是被运行环境约束的:
 * Cloudflare Workers 对单次请求的 CPU 预算有限,高迭代数的 PBKDF2 会把预算吃穿,
 * 导致"首次创建管理员"这类操作直接失败 —— 现象就是部署成功、迁移也应用了,
 * 但表里始终没有账号。
 *
 * 迭代次数写在哈希串里(pbkdf2$<迭代次数>$...),校验时按存储值计算,
 * 所以将来调整这个常量不会让已有密码失效。
 */
const PBKDF2_ITERATIONS = 100_000;
const PBKDF2_HASH = 'SHA-256';
const SALT_BYTES = 16;
const KEY_BITS = 256;

/**
 * 生成随机 token(教师会话/绑定码),hex 长度 64。
 */
export function randomToken(): string {
    return toHex(crypto.getRandomValues(new Uint8Array(32)));
}

export function newUuid(): string {
    return crypto.randomUUID();
}

/**
 * 密码哈希:PBKDF2-HMAC-SHA256。
 *
 * 为什么不用 bcrypt:bcryptjs 虽是纯 JS、能打包进 Workers,但 cost=10 约需 100ms
 * JS 执行时间,而 Workers 免费版每请求 CPU 上限只有 10ms —— 管理员登录会直接失败。
 * PBKDF2 由 Web Crypto 以原生代码实现,不计入 JS 侧的 CPU 时间,免费版也能跑。
 *
 * 存储格式自描述,便于日后调整迭代次数或更换算法:
 *   pbkdf2$<迭代次数>$<盐 hex>$<摘要 hex>
 */
export async function hashPassword(plain: string): Promise<string> {
    const salt = crypto.getRandomValues(new Uint8Array(SALT_BYTES));
    const digest = await pbkdf2(plain, salt, PBKDF2_ITERATIONS);
    return `pbkdf2$${PBKDF2_ITERATIONS}$${toHex(salt)}$${toHex(digest)}`;
}

/**
 * 校验密码。任何无法解析的存储值(旧版 bcrypt 哈希、被截断的字段、空串)一律返回 false,
 * 不抛错 —— 免得把"数据格式不对"变成登录接口的 500。
 */
export async function verifyPassword(plain: string, stored: string): Promise<boolean> {
    const parts = stored.split('$');
    if (parts.length !== 4 || parts[0] !== 'pbkdf2') return false;

    const iterations = Number(parts[1]);
    if (!Number.isInteger(iterations) || iterations <= 0) return false;

    const salt = fromHex(parts[2]!);
    const expected = fromHex(parts[3]!);
    if (!salt || !expected) return false;

    const actual = await pbkdf2(plain, salt, iterations);
    return constantTimeEqual(actual, expected);
}

async function pbkdf2(plain: string, salt: Uint8Array, iterations: number): Promise<Uint8Array> {
    const key = await crypto.subtle.importKey(
        'raw',
        new TextEncoder().encode(plain),
        'PBKDF2',
        false,
        ['deriveBits'],
    );
    const bits = await crypto.subtle.deriveBits(
        // TypeScript 5.7 起 Uint8Array 带上 ArrayBufferLike 泛型,不再自动匹配 BufferSource
        // (纯类型层面的收紧,运行时完全兼容),因此这里做一次断言。
        {name: 'PBKDF2', salt: salt as BufferSource, iterations, hash: PBKDF2_HASH},
        key,
        KEY_BITS,
    );
    return new Uint8Array(bits);
}

/** 常数时间比较:长度不同直接 false,否则累积 XOR 全程不提前返回 */
function constantTimeEqual(a: Uint8Array, b: Uint8Array): boolean {
    if (a.length !== b.length) return false;
    let diff = 0;
    for (let i = 0; i < a.length; i++) diff |= a[i]! ^ b[i]!;
    return diff === 0;
}

/** 字节转小写 hex(admin token 的签名编码也要用,故导出) */
export function toHex(bytes: Uint8Array): string {
    return Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
}

/** hex 转字节;非法输入返回 null(调用方据此判定签名格式错误,而非抛错) */
export function fromHex(hex: string): Uint8Array | null {
    if (hex.length === 0 || hex.length % 2 !== 0 || !/^[0-9a-f]+$/i.test(hex)) return null;
    const out = new Uint8Array(hex.length / 2);
    for (let i = 0; i < out.length; i++) out[i] = parseInt(hex.slice(i * 2, i * 2 + 2), 16);
    return out;
}
