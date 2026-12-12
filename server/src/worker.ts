import {setDbDriver} from './db.js';
import {D1Driver} from './db/d1.js';
import type {D1Database} from './db/d1.js';
import {createApp} from './app.js';
import {ensureInitialAdmin} from './bootstrap.js';
import {cleanupHistory, expireOldCalls, recoverPlayingTimeout} from './services/calls.js';
import {cleanupPlayerCommands} from './services/playerCommands.js';

/**
 * Workers 环境绑定。
 *
 * 只声明用到的成员,不引入 @cloudflare/workers-types —— 那套全局类型会与 @types/node
 * 互相冲突,而本项目要在一次 tsc 里同时编译两种运行时。
 */
export interface WorkerEnv {
    /** D1 数据库绑定(见 wrangler.toml 的 d1_databases) */
    DB: D1Database;
    /** 设为 1 时记录 D1 每次调用的 rows_read / rows_written */
    D1_LOG_METRICS?: string;
    /** 静态资源绑定(Workers Assets);未配置时为 undefined */
    ASSETS?: { fetch(request: Request): Promise<Response> };
}

/** Cron 触发事件(只用到时间戳,这里不引 workers-types 的完整定义) */
interface ScheduledEvent {
    scheduledTime: number;
}

/** Workers 的执行上下文(只用到 waitUntil) */
interface ExecutionContext {
    waitUntil(promise: Promise<unknown>): void;
}

/**
 * 应用实例在模块级构造一次,由 isolate 复用 —— 与 Node 侧"启动时构造一次"等价。
 * 路由、中间件、错误处理全部来自 app.ts,与常驻模式完全同一份代码。
 */
const app = createApp({
    // 静态资源交给 ASSETS 绑定(Wrangler 的 assets 配置);未绑定时保持 404
    notFound: (c) => {
        const assets = (c.env as unknown as WorkerEnv | undefined)?.ASSETS;
        return assets ? assets.fetch(c.req.raw) : c.json({error: '接口不存在'}, 404);
    },
});

/**
 * 初始管理员是否已确保创建。
 *
 * Workers 没有"进程启动"这一刻,只能在首个请求时补上初始管理员 —— 否则会出现
 * 表结构就绪但 admins 表为空、谁都无法登录的情况。用 isolate 级标志避免每次请求
 * 都查一遍;冷启动重跑也无害(ensureInitialAdmin 内部有 count 检查)。
 * 失败时把标志置回 false,让下一次请求重试 —— 例如迁移尚未应用时。
 */
let adminInitialized = false;

export default {
    async fetch(request: Request, env: WorkerEnv, ctx: ExecutionContext): Promise<Response> {
        // D1 驱动按请求注入:绑定是请求级的,而注入本身只是一次赋值。
        // 不注入 Broadcaster —— 边缘模式没有长连接,门面会自动空转,由轮询投递。
        setDbDriver(new D1Driver(env.DB, env.D1_LOG_METRICS === '1' ? 'request' : undefined));

        if (!adminInitialized) {
            adminInitialized = true;
            try {
                await ensureInitialAdmin();
            } catch (err) {
                adminInitialized = false;
                console.error(
                    '[init] 创建初始管理员失败。若提示表不存在,'
                    + '请先执行:`npx wrangler d1 migrations apply molecule --remote`',
                    err,
                );
            }
        }

        // Hono 的 fetch 签名对 Bindings 有额外泛型约束,这里按运行时实际情况传入
        return app.fetch(request, env as never, ctx as never);
    },

    /**
     * 分钟级轮询负责过期和播放租约。每天 UTC 16:05(北京时间 00:05)清理终态历史和旧指令。
     */
    async scheduled(event: ScheduledEvent, env: WorkerEnv, ctx: ExecutionContext): Promise<void> {
        setDbDriver(new D1Driver(env.DB, env.D1_LOG_METRICS === '1' ? 'cron' : undefined));
        ctx.waitUntil((async () => {
            const expired = await expireOldCalls();
            const rolled = await recoverPlayingTimeout();
            const scheduledAt = new Date(event.scheduledTime);
            const isDailyCleanup = scheduledAt.getUTCHours() === 16 && scheduledAt.getUTCMinutes() === 5;
            let history = 0;
            let commands = 0;
            if (isDailyCleanup) {
                history = await cleanupHistory();
                commands = await cleanupPlayerCommands();
            }
            if (expired > 0 || rolled > 0 || history > 0 || commands > 0) {
                console.log(`[cron] 过期 ${expired} 条,playing 回退 ${rolled} 条,清理历史 ${history} 条,清理指令 ${commands} 条`);
            }
        })());
    },
};
