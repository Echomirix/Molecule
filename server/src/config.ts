import 'dotenv/config';

export interface Config {
  port: number;
  databaseUrl: string;
  adminInitUser: string;
  adminInitPass: string;
}

function requireEnv(name: string, fallback?: string): string {
  const v = process.env[name];
  if (v !== undefined && v !== '') return v;
  if (fallback !== undefined) return fallback;
  throw new Error(`缺少环境变量 ${name}`);
}

export const config: Config = {
  port: Number(process.env.PORT ?? 3000),
  databaseUrl: requireEnv('DATABASE_URL', 'postgres://postgres:postgres@localhost:5432/callsystem'),
  adminInitUser: requireEnv('ADMIN_INIT_USER', 'admin'),
  adminInitPass: requireEnv('ADMIN_INIT_PASS', 'change-me-please'),
};

// 业务常量(与方案 §8.2 等对应)
export const PENDING_GRACE_MS = 8_000; // 8 秒反悔期
export const PLAYING_TIMEOUT_MS = 30_000; // playing 30 秒未确认 -> 回退 queued
export const HISTORY_RETENTION_DAYS = 30; // 历史保留 30 天
export const BIND_CODE_TTL_MS = 5 * 60_000; // 绑定码 5 分钟有效
