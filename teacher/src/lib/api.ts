/** 通用 fetch 封装:自动携带 token,401 时回调 */

export class ApiError extends Error {
    status: number;

    constructor(status: number, message: string) {
        super(message);
        this.status = status;
    }
}

export type TokenKind = 'teacher' | 'admin';

function clearAdminToken(): void {
    localStorage.removeItem('admin_token');
    sessionStorage.removeItem('admin_token');
}

function getAdminToken(): string | null {
    const token = localStorage.getItem('admin_token') ?? sessionStorage.getItem('admin_token');
    if (!token) return null;
    const parts = token.split('.');
    const exp = Number(parts[1]);
    // 服务端仍负责验证签名；此处只清理过期凭据并兼容旧版标签页会话。
    if (parts.length !== 3 || !Number.isFinite(exp) || exp <= Date.now()) {
        clearAdminToken();
        return null;
    }
    localStorage.setItem('admin_token', token);
    sessionStorage.removeItem('admin_token');
    return token;
}

const tokenStore = {
    teacher: {
        get: () => localStorage.getItem('teacher_token'),
        set: (v: string) => localStorage.setItem('teacher_token', v),
        clear: () => localStorage.removeItem('teacher_token')
    },
    admin: {
        get: getAdminToken,
        set: (v: string) => {
            localStorage.setItem('admin_token', v);
            sessionStorage.removeItem('admin_token');
        },
        clear: clearAdminToken
    },
};

export function getToken(kind: TokenKind): string | null {
    return tokenStore[kind].get();
}

export function setToken(kind: TokenKind, v: string): void {
    tokenStore[kind].set(v);
}

export function clearToken(kind: TokenKind): void {
    tokenStore[kind].clear();
}

interface RequestOptions {
    method?: string;
    body?: unknown;
    kind?: TokenKind;
    onUnauthorized?: () => void;
    /** 页面即将卸载时仍要把请求发出去(如退出登录的 token 吊销) */
    keepalive?: boolean;
}

/** 按路径推断默认 token:/api/admin/* 用管理员 token,其余(教师端)用 teacher_token。
 *  此前默认 admin,导致教师端漏传 kind 时带错 token 而 401。 */
function defaultKind(path: string): TokenKind {
    return path.startsWith('/api/admin') ? 'admin' : 'teacher';
}

export async function api<T = any>(path: string, opts: RequestOptions = {}): Promise<T> {
    const {method = 'GET', body, kind = defaultKind(path), onUnauthorized, keepalive} = opts;
    const headers: Record<string, string> = {};
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    const token = getToken(kind);
    if (token) headers.Authorization = `Bearer ${token}`;

    const res = await fetch(path, {
        method,
        headers,
        body: body !== undefined ? JSON.stringify(body) : undefined,
        keepalive,
    });

    if (res.status === 401 && onUnauthorized) {
        clearToken(kind);
        onUnauthorized();
    }

    let data: any = null;
    const text = await res.text();
    if (text) {
        try {
            data = JSON.parse(text);
        } catch {
            data = {error: text};
        }
    }

    if (!res.ok) {
        throw new ApiError(res.status, data?.error ?? `请求失败(${res.status})`);
    }
    return data as T;
}
