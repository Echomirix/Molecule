import {createServer} from 'node:http';
import express from 'express';
import {pool} from './db.js';
import {config, HISTORY_RETENTION_DAYS, PLAYING_TIMEOUT_MS} from './config.js';
import {errorHandler} from './middleware.js';
import {authRouter} from './routes/auth.js';
import {callsRouter} from './routes/calls.js';
import {studentsRouter} from './routes/students.js';
import {presetsRouter} from './routes/presets.js';
import {classroomsRouter} from './routes/classrooms.js';
import {adminRouter} from './routes/admin.js';
import {attachWebSocket, startHeartbeat} from './ws.js';
import {cleanupHistory, recoverPending, recoverPlayingTimeout} from './services/calls.js';
import {hashPassword} from './crypto.js';
import {ensureSchema} from './schema.js';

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
const wss = attachWebSocket(server);

async function ensureInitialAdmin(): Promise<void> {
    const {rows} = await pool.query(`SELECT count(*) ::int AS c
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
    startHeartbeat(wss);

    // 定时任务:playing 超时回退(每 30s)
    setInterval(() => {
        recoverPlayingTimeout().then((n) => {
            if (n > 0) console.log(`[cron] playing 超时回退 ${n} 条`);
        }).catch((err) => console.error('[cron] playing 回退失败:', err));
    }, PLAYING_TIMEOUT_MS);

    // 定时任务:30 天历史清理(每小时)
    setInterval(() => {
        cleanupHistory().then((n) => {
            if (n > 0) console.log(`[cron] 清理历史 ${n} 条`);
        }).catch((err) => console.error('[cron] 历史清理失败:', err));
    }, 60 * 60_000);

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
        pool.end().then(() => process.exit(0));
    });
});
