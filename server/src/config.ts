import 'dotenv/config';

export interface Config {
    ip: string;
    port: number;
    databaseUrl: string;
    adminInitUser: string;
    adminInitPass: string;
    devMode: boolean;
    clientDevUrl: string;
    autoMigrate: boolean;
}

function requireEnv(name: string, fallback?: string): string {
    const v = process.env[name];
    if (v !== undefined && v !== '') return v;
    if (fallback !== undefined) return fallback;
    throw new Error(`缺少环境变量 ${name}`);
}

export const config: Config = {
    ip: requireEnv('IP', '0.0.0.0'),
    port: Number(process.env.PORT ?? 3000),
    databaseUrl: requireEnv('DATABASE_URL', 'postgres://postgres:postgres@localhost:5432/callsystem'),
    adminInitUser: requireEnv('ADMIN_INIT_USER', 'admin'),
    adminInitPass: requireEnv('ADMIN_INIT_PASS', 'change-me-please'),
    // DEV=1 由 scripts/dev.mjs 注入:开发模式下不托管 public/ 构建产物,页面跳转到 Vite dev server
    devMode: process.env.DEV === '1',
    clientDevUrl: requireEnv('CLIENT_DEV_URL', 'http://localhost:5173'),
    // 启动时自动应用 schema(幂等 DDL);需要手工控制迁移时设 AUTO_MIGRATE=0
    autoMigrate: process.env.AUTO_MIGRATE !== '0',
};

// 业务常量(与方案 §8.2 等对应)
export const PENDING_GRACE_MS = 8_000; // 8 秒反悔期
export const PLAYING_TIMEOUT_MS = 30_000; // playing 30 秒未确认 -> 回退 queued
export const HISTORY_RETENTION_DAYS = 30; // 历史保留 30 天
export const BIND_CODE_TTL_MS = 5 * 60_000; // 绑定码 5 分钟有效
