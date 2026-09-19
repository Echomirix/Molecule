// .env 的加载必须在最前:config.ts 在模块求值阶段就读取环境变量
import 'dotenv/config';
import type {Server} from 'node:http';
import {readFileSync} from 'node:fs';
import {join} from 'node:path';
import {serve} from '@hono/node-server';
import {serveStatic} from '@hono/node-server/serve-static';
import {closeDb, ensureDatabase, pool, setDbDriver} from './db.js';
import {PgDriver} from './db/pg.js';
import {config, HISTORY_RETENTION_DAYS, PLAYING_TIMEOUT_MS} from './config.js';
import {createApp} from './app.js';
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

// index.html 只在首次访问时读一次:SPA 回退是高频路径,不宜每次读盘
let cachedIndexHtml: string | null = null;

function indexHtml(): string {
    if (cachedIndexHtml === null) {
        cachedIndexHtml = readFileSync(join(process.cwd(), 'public', 'index.html'), 'utf8');
    }
    return cachedIndexHtml;
}

// 与 worker.ts 共用同一套路由与中间件,差别只在静态托管与定时任务
const app = createApp({
    // C 端 SPA fallback:其余非 API 路径回 index.html
    notFound: (c) => c.html(indexHtml()),
});

if (!config.devMode) {
    // 静态托管(C 端构建产物 + 电教后台,由 client 构建输出到 public/)。
    // 这些中间件注册在 createApp 之后仍然生效:它们参与"匹配",而 notFound 只在无匹配时兜底。
    app.use('*', serveStatic({root: './public'}));

    // /admin 显式路由(电教后台入口)
    app.get('/admin', serveStatic({root: './public', path: 'admin.html'}));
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

    // 定时任务只对常驻进程有意义;边缘平台改用 Cron Triggers(见 worker.ts)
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
