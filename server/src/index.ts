import {createServer} from 'node:http';
import express from 'express';
import {closeDb, ensureDatabase, pool, setDbDriver} from './db.js';
import {PgDriver} from './db/pg.js';
import {config, HISTORY_RETENTION_DAYS, PLAYING_TIMEOUT_MS} from './config.js';
import {errorHandler} from './middleware.js';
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

const app = express();
app.use(express.json());

// 简单请求日志
app.use((req, _res, next) => {
    if (req.method !== 'GET') console.log(`[http] ${req.method} ${req.path}`);
    next();
});

// API 路由
app.use('/api/auth', authRouter);
app.use('/api/calls', callsRouter);
app.use('/api/students', studentsRouter);
app.use('/api/presets', presetsRouter);
app.use('/api/classrooms', classroomsRouter);
app.use('/api/player', playerRouter); // S 端轮询通道(边缘模式;WS 模式不使用)
app.use('/api/admin', adminRouter);

// 健康检查
app.get('/api/health', (_req, res) => {
    res.json({ok: true});
});

if (config.devMode) {
    // 开发模式:页面导航重定向到 Vite dev server,避免访问到 public/ 中的构建产物
    // 仅拦截 HTML 导航;静态资源与 API 不受影响(资源实际由 Vite 提供)
    app.get(/^\/(?!api(?:\/|$)|ws(?:\/|$)).*/, (req, res, next) => {
        if (/\.[a-z0-9]+$/i.test(req.path) || !req.accepts('html')) return next();
        res.redirect(302, config.clientDevUrl + req.originalUrl);
    });
} else {
    // 静态托管(C 端构建产物 + 电教后台,由 client 构建输出到 public/)
    app.use(express.static('public'));

    // /admin 显式路由(电教后台入口)
    app.get('/admin', (_req, res) => {
        res.sendFile('public/admin.html', {root: process.cwd()});
    });

    // C 端 SPA fallback(其余非 API 路径回 index.html)
    app.get('*', (req, res, next) => {
        if (req.path.startsWith('/api') || req.path.startsWith('/ws')) return next();
        res.sendFile('public/index.html', {root: process.cwd()});
    });
}

app.use(errorHandler);

const server = createServer(app);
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

    server.listen(config.port, config.ip, () => {
        console.log(`[server] 教室呼叫系统服务器已启动: http://127.0.0.1:${config.port}`);
        if (config.devMode) {
            console.log(`[server] 开发模式:前端由 Vite 提供(${config.clientDevUrl}),页面请求将自动跳转`);
        }
        console.log(`[server] 历史保留 ${HISTORY_RETENTION_DAYS} 天`);
    });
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
