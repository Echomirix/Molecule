import {Hono} from 'hono';
import type {Context} from 'hono';
import {config} from './config.js';
import {errorHandler} from './middleware.js';
import type {AppEnv} from './middleware.js';
import {authRouter} from './routes/auth.js';
import {callsRouter} from './routes/calls.js';
import {studentsRouter} from './routes/students.js';
import {presetsRouter} from './routes/presets.js';
import {classroomsRouter} from './routes/classrooms.js';
import {playerRouter} from './routes/player.js';
import {adminRouter} from './routes/admin.js';
import {expireOldCalls} from './services/calls.js';

export interface AppOptions {
    /**
     * 未匹配的非 API 路径如何处理(SPA 回退)。
     *
     * 各运行时的静态托管方式不同 —— Node 读 public/index.html,Workers 走 ASSETS 绑定 ——
     * 因此由入口注入;未提供时统一返回 JSON 404。
     */
    notFound?: (c: Context) => Response | Promise<Response>;
}

/**
 * 构造应用。
 *
 * 抽成工厂是为了让两种入口共用同一套路由与中间件:
 *   - Node 常驻:index.ts(另挂静态文件与 WebSocket)
 *   - Workers:worker.ts(另挂 ASSETS 与 Cron Triggers)
 *
 * API 的路径、请求体、响应体与状态码在两种运行时下完全一致 ——
 * 这正是同一套代码能同时部署的前提。
 *
 * 本模块不得引入任何 Node 专有依赖(它是 Workers 打包的入口模块之一)。
 */
export function createApp(opts: AppOptions = {}): Hono<AppEnv> {
    const app = new Hono<AppEnv>();

    // 简单请求日志
    app.use('*', async (c, next) => {
        if (c.req.method !== 'GET') console.log(`[http] ${c.req.method} ${c.req.path}`);
        await next();
    });

    app.use('/api/*', async (c, next) => {
        if (c.req.path.startsWith('/api/calls') || c.req.path.startsWith('/api/player/')
            || c.req.path.startsWith('/api/admin/calls')) await expireOldCalls();
        await next();
    });

    // API 路由
    app.route('/api/auth', authRouter);
    app.route('/api/calls', callsRouter);
    app.route('/api/students', studentsRouter);
    app.route('/api/presets', presetsRouter);
    app.route('/api/classrooms', classroomsRouter);
    app.route('/api/player', playerRouter); // 教室播报端轮询通道(边缘模式;WS 模式不使用)
    app.route('/api/admin', adminRouter);

    // 健康检查
    app.get('/api/health', (c) => c.json({ok: true}));

    if (config.devMode) {
        // 开发模式:页面导航重定向到 Vite dev server,避免访问到 public/ 中的构建产物。
        // 仅拦截 HTML 导航;静态资源与 API 不受影响(资源实际由 Vite 提供)。
        //
        // Hono 的路径只支持字符串与通配符,不支持正则 —— 所以用通配中间件 + 内部判断,
        // 而不是原先 Express 的 app.get(/^\/(?!api|ws).*/)。
        app.use('*', async (c, next) => {
            const path = c.req.path;
            if (path.startsWith('/api') || path.startsWith('/ws')) return next();
            if (/\.[a-z0-9]+$/i.test(path)) return next();
            if (!c.req.header('accept')?.includes('text/html')) return next();
            const search = new URL(c.req.url).search;
            return c.redirect(config.clientDevUrl + path + search, 302);
        });
    }

    /**
     * 兜底路由。
     *
     * 关键点:/api 与 /ws 下的未匹配路径必须保持 404,不能被 SPA 回退吞掉 ——
     * 否则前端调错接口时会拿到一份 HTML,再当作 JSON 解析,报出难以定位的错误。
     * (原 Express 版本的 fallback 里有这个判断,迁移时不能丢。)
     */
    app.notFound((c) => {
        const path = c.req.path;
        if (path.startsWith('/api') || path.startsWith('/ws') || config.devMode || !opts.notFound) {
            return c.json({error: '接口不存在'}, 404);
        }
        return opts.notFound(c);
    });

    app.onError(errorHandler);
    return app;
}
