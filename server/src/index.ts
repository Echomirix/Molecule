import type {Server} from 'node:http';
import {readFileSync} from 'node:fs';
import {join} from 'node:path';
import {Hono} from 'hono';
import {serve} from '@hono/node-server';
import {serveStatic} from '@hono/node-server/serve-static';
import {closeDb, ensureDatabase, pool, setDbDriver} from './db.js';
import {PgDriver} from './db/pg.js';
import {config, HISTORY_RETENTION_DAYS, PLAYING_TIMEOUT_MS} from './config.js';
import {errorHandler} from './middleware.js';
import type {AppEnv} from './middleware.js';
import {authRouter} from './routes/auth.js';
import {callsRouter} from './routes/calls.js';
import {studentsRouter} from './routes/students.js';
import {presetsRouter} from './routes/presets.js';
import {classroomsRouter} from './routes/classrooms.js';
import {playerRouter} from './routes/player.js';
import {adminRouter} from './routes/admin.js';
import {attachWebSocket, startHeartbeat} from './ws.js';
import {cleanupHistory, recoverPending, recoverPlayingTimeout} from './services/calls.js';
import {cleanupPlayerCommands} from './services/playerCommands.js';
import {hashPassword} from './crypto.js';
import {ensureSchema} from './schema.js';
import {setBroadcaster} from './broadcast.js';
import {wsBroadcaster} from './services/wsHub.js';

// 注入数据驱动。必须早于任何一次查询 —— 业务代码通过 db.ts 的 pool 门面访问,
// 因此这里选什么驱动,services 层是无感的。
setDbDriver(new PgDriver(config.databaseUrl));

// 注入广播实现。与驱动同理:业务层只认 broadcast.ts 的门面。
// 边缘模式没有长连接,保持空实现 —— 数据已落库,由 /api/player/sync 轮询投递。
if (config.runtime === 'server') setBroadcaster(wsBroadcaster);

const app = new Hono<AppEnv>();

// 简单请求日志
app.use('*', async (c, next) => {
    if (c.req.method !== 'GET') console.log(`[http] ${c.req.method} ${c.req.path}`);
    await next();
});

// API 路由
app.route('/api/auth', authRouter);
app.route('/api/calls', callsRouter);
app.route('/api/students', studentsRouter);
app.route('/api/presets', presetsRouter);
app.route('/api/classrooms', classroomsRouter);
app.route('/api/player', playerRouter); // S 端轮询通道(边缘模式;WS 模式不使用)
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
} else {
    // 静态托管(C 端构建产物 + 电教后台,由 client 构建输出到 public/);
    // 文件不存在时 serveStatic 会自动让行,交给下面的 notFound
    app.use('*', serveStatic({root: './public'}));

    // /admin 显式路由(电教后台入口)
    app.get('/admin', serveStatic({root: './public', path: 'admin.html'}));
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
    if (path.startsWith('/api') || path.startsWith('/ws') || config.devMode) {
        return c.json({error: '接口不存在'}, 404);
    }
    return c.html(indexHtml());
});

app.onError(errorHandler);

// index.html 只在首次访问时读一次:SPA 回退是高频路径,不宜每次读盘
let cachedIndexHtml: string | null = null;

function indexHtml(): string {
    if (cachedIndexHtml === null) {
        cachedIndexHtml = readFileSync(join(process.cwd(), 'public', 'index.html'), 'utf8');
    }
    return cachedIndexHtml;
}

// @hono/node-server 返回底层 http.Server,WebSocket 的 upgrade 监听仍可挂在上面。
// 返回类型声明是 ServerType = http.Server | Http2Server 的联合;默认配置下就是
// http.Server,而 ws 的 noServer 模式只需要能挂 'upgrade' 监听,故断言为 http.Server。
const server = serve({
    fetch: app.fetch,
    port: config.port,
    hostname: config.ip,
}) as unknown as Server;

// 边缘平台是请求级执行环境,无法持有长连接:RUNTIME=serverless 时不启用 WebSocket,
// S 端改走 GET /api/player/sync 轮询。两种模式共用同一套 REST 接口、状态机与数据访问代码。
const wss = config.runtime === 'server' ? attachWebSocket(server) : null;

async function ensureInitialAdmin(): Promise<void> {
    const {rows} = await pool.query(`SELECT CAST(count(*) AS INTEGER) AS c
                                     FROM admins`);
    if (rows[0].c === 0) {
        const hash = await hashPassword(config.adminInitPass);
        await pool.query(
            `INSERT INTO admins (username, password_hash, must_change_password)
             VALUES ($1, $2, true)`,
            [config.adminInitUser, hash],
        );
        console.log(`[init] 已创建初始管理员: ${config.adminInitUser}(首次登录需改密)`);
    }
}

async function start(): Promise<void> {
    // 数据库不存在时自动创建(需要账号有 CREATEDB 权限);
    // 与建表同属迁移范畴,因此由 AUTO_MIGRATE 一并控制
    if (config.autoMigrate) await ensureDatabase();

    // 验证数据库连接
    await pool.query('SELECT 1');
    console.log('[init] 数据库连接正常');

    // 应用 schema(schema.sql 全部为 IF NOT EXISTS,可重复执行)
    // 放在建初始管理员之前:否则 admins 表不存在会直接启动失败。
    // 表已存在时不会执行任何 DDL,因此生产账号可以没有建表权限。
    if (config.autoMigrate) {
        try {
            const applied = await ensureSchema();
            console.log(applied ? '[init] schema 已应用' : '[init] schema 已存在,跳过应用');
        } catch (err) {
            console.error(
                '[init] 应用 schema 失败:数据库账号可能没有建表权限'
                + '(PostgreSQL 15+ 起 public schema 默认不再向普通角色授予 CREATE)。\n'
                + '      用超级用户执行一次授权即可:GRANT CREATE ON SCHEMA public TO <账号>;\n'
                + '      若表结构已由 DBA 手工迁移完成,也可在 .env 设置 AUTO_MIGRATE=0 跳过自动应用。',
            );
            throw err;
        }
    }

    await ensureInitialAdmin();

    // 启动时恢复 pending / playing 状态
    await recoverPending();

    // WS 心跳:定期 Ping 并断开半开连接(原本 startHeartbeat 从未被调用,
    // 导致 S 端"莫名离线"后仍被算作在线、推送静默丢失)
    if (wss) startHeartbeat(wss);

    // 定时任务只对常驻进程有意义;边缘平台改用 Cron Triggers(见 worker 入口)
    if (config.runtime === 'server') {
        // playing 超时回退(每 30s)
        setInterval(() => {
            recoverPlayingTimeout().then((n) => {
                if (n > 0) console.log(`[cron] playing 超时回退 ${n} 条`);
            }).catch((err) => console.error('[cron] playing 回退失败:', err));
        }, PLAYING_TIMEOUT_MS);

        // 历史清理(每小时):30 天前的呼叫记录 + 已投递的 S 端指令
        setInterval(() => {
            cleanupHistory().then((n) => {
                if (n > 0) console.log(`[cron] 清理历史 ${n} 条`);
            }).catch((err) => console.error('[cron] 历史清理失败:', err));
            cleanupPlayerCommands().then((n) => {
                if (n > 0) console.log(`[cron] 清理 S 端指令 ${n} 条`);
            }).catch((err) => console.error('[cron] 指令清理失败:', err));
        }, 60 * 60_000);
    }

    console.log(`[server] 教室呼叫系统服务器已启动: http://127.0.0.1:${config.port}`);
    if (config.devMode) {
        console.log(`[server] 开发模式:前端由 Vite 提供(${config.clientDevUrl}),页面请求将自动跳转`);
    }
    console.log(`[server] 历史保留 ${HISTORY_RETENTION_DAYS} 天`);
}

start().catch((err) => {
    console.error('[server] 启动失败:', err);
    process.exit(1);
});

// 优雅退出
process.on('SIGINT', () => {
    console.log('[server] 正在退出...');
    server.close(() => {
        closeDb().then(() => process.exit(0));
    });
});
