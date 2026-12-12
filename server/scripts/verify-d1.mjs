/**
 * D1(SQLite)侧的真实验证。
 *
 * 为什么需要:本地没有 Cloudflare 环境,但 D1 就是 SQLite —— Node 内置的 node:sqlite
 * 足以把"迁移脚本能否建表""两端共用的 SQL 约定是否被 SQLite 接受"这类问题在本地跑到答案,
 * 而不是等部署上去才发现(那时排查成本高得多)。
 *
 * 用法(在 server 目录下):
 *   node scripts/verify-d1.mjs
 */
import {readFileSync, readdirSync} from 'node:fs';
import {dirname, join, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';

// 以脚本自身位置定位文件,而不是 process.cwd() —— 否则从仓库根目录执行
// (npm run verify)就会找不到 migrations/。
const serverRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');

// node:sqlite 在 Node 22.5 起提供(需 --experimental-sqlite),Node 24 起稳定。
// 用动态 import 是为了在旧版本上给出清晰提示,而不是抛一个 "Cannot find module"。
let DatabaseSync;
try {
    ({DatabaseSync} = await import('node:sqlite'));
} catch {
    console.error('本脚本需要 Node 24+(推荐),或 Node 22.5+ 并附加 --experimental-sqlite');
    process.exit(1);
}

const db = new DatabaseSync(':memory:');
const migrationsDir = join(serverRoot, 'migrations');
const migrations = readdirSync(migrationsDir).filter((name) => /^\d+_.*\.sql$/.test(name)).sort();
for (const name of migrations) db.exec(readFileSync(join(migrationsDir, name), 'utf8'));

let passed = 0;
const failures = [];

function check(name, fn) {
    try {
        const note = fn();
        passed++;
        console.log(`  ok    ${name}${note ? '  →  ' + note : ''}`);
    } catch (e) {
        failures.push(`${name} -> ${e.message}`);
        console.log(`  FAIL  ${name}\n        ${e.message}`);
    }
}

function eq(actual, expected, label) {
    if (actual !== expected) throw new Error(`${label}:期望 ${expected},实际 ${actual}`);
}

function insertCalls() {
    const ins = db.prepare('INSERT INTO calls (classid, status) VALUES (?, ?)');
    ins.run('c1', 'played');
    ins.run('c1', 'queued');
}

console.log('== 迁移与时间格式 ==');

check(`${migrations.join('、')} 可应用(含 DEFAULT strftime 表达式)`, () => {
    db.prepare('INSERT INTO classrooms (classid, name) VALUES (?, ?)').run('c1', '测试教室');
    const row = db.prepare('SELECT created_at FROM classrooms WHERE classid = ?').get('c1');
    // 必须与 new Date().toISOString() 逐字符同格式,否则字符串比较会错乱
    if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/.test(row.created_at)) {
        throw new Error(`默认时间格式不符:${row.created_at}`);
    }
    return row.created_at;
});

check('service 层不传 created_at 时,默认值仍然生效', () => {
    // teachers 的 INSERT 就没传 created_at(原先依赖 PostgreSQL 的 DEFAULT now())
    db.prepare('INSERT INTO teachers (id, name) VALUES (?, ?)').run('t-default', '默认值老师');
    const row = db.prepare('SELECT created_at FROM teachers WHERE id = ?').get('t-default');
    if (!row.created_at) throw new Error('created_at 为空');
    return row.created_at;
});

check('时间字符串比较 = 时间先后', () => {
    const older = '2026-09-18T10:00:00.000Z';
    const newer = '2026-09-19T09:59:59.999Z';
    eq(db.prepare('SELECT ? > ? AS later').get(newer, older).later, 1, '较晚的时间应更大');

    // 反面教材:如果默认值写成 CURRENT_TIMESTAMP(空格分隔),比较会整体失真 ——
    // 这正是本脚本要守住的东西
    const spaced = '2026-09-19 09:59:59';
    eq(db.prepare('SELECT ? > ? AS later').get(spaced, newer).later, 0,
        '空格格式应小于 T 格式(说明全库格式必须统一)');
});

console.log('== 两端共用 SQL 的约定(db.ts 顶部)==');

check('占位符复用:?1 出现两次共用同一个值', () => {
    const r = db.prepare('SELECT ?1 AS a, ?1 AS b').get(42);
    eq(r.a, 42, 'a');
    eq(r.b, 42, 'b');
});

check('$n → ?n 机械替换后仍可执行(D1Driver 的转法)', () => {
    const sqlite = 'SELECT $1 AS a, $2 AS b'.replace(/\$(\d+)/g, '?$1');
    const r = db.prepare(sqlite).get('x', 'y');
    eq(r.a, 'x', 'a');
    eq(r.b, 'y', 'b');
});

check('IN 展开(替代 PostgreSQL 的 = ANY($n::type[]))', () => {
    insertCalls();
    const statuses = ['played', 'cancelled'];
    const placeholders = statuses.map((_, i) => `?${i + 1}`).join(', ');
    const rows = db.prepare(`SELECT status FROM calls WHERE status IN (${placeholders})`).all(...statuses);
    eq(rows.length, 1, '应只匹配到 played 一条');
    eq(rows[0].status, 'played', 'status');
});

check('CAST(count(*) AS INTEGER)(替代 ::int)', () => {
    eq(db.prepare('SELECT CAST(count(*) AS INTEGER) AS total FROM calls').get().total, 2, 'total');
});

check('UPDATE ... RETURNING(状态机到处在用)', () => {
    const noMatch = db.prepare('UPDATE calls SET status = ?2 WHERE status = ?1 RETURNING classid')
        .all('nonexistent', 'playing');
    eq(noMatch.length, 0, '无匹配时应返回空');

    const matched = db.prepare('UPDATE calls SET status = ?2 WHERE status = ?1 RETURNING classid')
        .all('played', 'playing');
    eq(matched.length, 1, '应更新一条');
    eq(matched[0].classid, 'c1', 'classid');
});

check('多占位符复用(置 pushed_at 与比较用同一个时间点)', () => {
    // 同一个编号参数可以同时用于写入与比较。
    const now = new Date().toISOString();
    db.prepare('INSERT INTO calls (classid, status, pushed_at) VALUES (?, ?, ?)')
        .run('c1', 'playing', '2026-01-01T00:00:00.000Z');
    const rows = db.prepare(
        `UPDATE calls
         SET status = 'queued', pushed_at = ?1
         WHERE status = 'playing' AND pushed_at <= ?1
         RETURNING pushed_at`,
    ).all(now);
    eq(rows.length, 1, '应转队一条');
    eq(rows[0].pushed_at, now, 'pushed_at 应等于传入的时间');
});

check('ON CONFLICT DO NOTHING(重复授权)', () => {
    const ins = db.prepare('INSERT INTO teacher_classroom (teacher_id, classroom_id) VALUES (?, ?) ON CONFLICT DO NOTHING');
    ins.run('t-default', 'c1');
    ins.run('t-default', 'c1');
    eq(db.prepare('SELECT CAST(count(*) AS INTEGER) AS n FROM teacher_classroom').get().n, 1, '重复插入应被忽略');
});

check('级联删除(classrooms → calls / students / presets)', () => {
    db.prepare('INSERT INTO students (classid, name) VALUES (?, ?)').run('c1', '张三');
    db.prepare('DELETE FROM classrooms WHERE classid = ?').run('c1');
    eq(db.prepare('SELECT CAST(count(*) AS INTEGER) AS n FROM calls').get().n, 0, 'calls');
    eq(db.prepare('SELECT CAST(count(*) AS INTEGER) AS n FROM students').get().n, 0, 'students');
});

check('jsonb → TEXT(audit_logs.detail 存 JSON 字符串)', () => {
    db.prepare('INSERT INTO audit_logs (action, detail) VALUES (?, ?)')
        .run('teacher.create', JSON.stringify({name: '张老师'}));
    const row = db.prepare('SELECT detail FROM audit_logs LIMIT 1').get();
    eq(JSON.parse(row.detail).name, '张老师', 'detail 应能解析回对象');
});

check('TEXT PRIMARY KEY 允许 NULL —— 应用层必须自己传 id', () => {
    // 这条守卫的来历:admins.id 没有 DEFAULT,而 INSERT 漏传了 id。
    // PostgreSQL 有 DEFAULT gen_random_uuid() 会自动补上,SQLite 则静默写入 NULL ——
    // 于是"登录能成功、但之后所有走 requireAdmin 的请求都报账号不存在"。
    // 两端行为不同,本地(Node + PG)测不出来,因此在这里把平台行为钉住。

    // 1. 显式传 id 时一切正常(应用层现在就是这么做的)
    const id = crypto.randomUUID();
    db.prepare('INSERT INTO admins (id, username, password_hash, must_change_password) VALUES (?, ?, ?, 1)')
        .run(id, 'with-id', 'x');
    eq(db.prepare('SELECT id FROM admins WHERE username = ?').get('with-id').id, id, '显式传入的 id');

    // 2. 不传 id 时确实会变成 NULL —— 这正是要避开的坑;若哪天不再是 NULL,
    //    说明 SQLite 行为变了,这条断言会提醒我们重新审视上面的假设
    db.prepare('INSERT INTO admins (username, password_hash, must_change_password) VALUES (?, ?, 1)')
        .run('without-id', 'x');
    eq(db.prepare('SELECT id FROM admins WHERE username = ?').get('without-id').id, null,
        '漏传 id 时应为 NULL(平台的宽容行为,不是可依赖的默认值)');

    // 3. 对照:INTEGER PRIMARY KEY 才是自增别名,省略即自动生成
    //    (students.classid 有外键,先备一个教室)
    db.prepare('INSERT INTO classrooms (classid, name) VALUES (?, ?)').run('c-pk', '主键对照教室');
    const auto = db.prepare('INSERT INTO students (classid, name) VALUES (?, ?) RETURNING id')
        .get('c-pk', '自增对照');
    if (typeof auto.id !== 'number' || auto.id <= 0) {
        throw new Error(`INTEGER PRIMARY KEY 应自动生成正整数,实际:${auto.id}`);
    }
    return `自增得到 id=${auto.id}`;
});

check('热路径索引覆盖过期、租约回收和撤销增量查询', () => {
    db.prepare('INSERT INTO classrooms (classid, name) VALUES (?, ?)').run('c-index', '索引验证教室');
    const call = db.prepare(`INSERT INTO calls
        (classid, status, created_at, cancelled_at, expired_at, playback_heartbeat_at)
        VALUES (?, ?, ?, ?, ?, ?)`);
    for (let i = 0; i < 2000; i++) {
        const status = i % 100 === 0 ? 'queued' : i % 101 === 0 ? 'playing'
            : i % 30 === 0 ? 'cancelled' : i % 31 === 0 ? 'expired' : 'played';
        const timestamp = new Date(Date.UTC(2020, 0, 1) + i * 86_400_000).toISOString();
        call.run('c-index', status, timestamp, status === 'cancelled' ? timestamp : null,
            status === 'expired' ? timestamp : null, status === 'playing' ? timestamp : null);
    }
    db.exec('ANALYZE');
    const plans = [
        ['过期扫描', `UPDATE calls SET status = 'expired', expired_at = ?2
             WHERE status IN ('queued', 'playing') AND created_at < ?1 RETURNING *`,
        ['2027-01-01T00:00:00.000Z', '2027-01-01T00:00:00.000Z'], 'idx_calls_active_created'],
        ['租约回收', `UPDATE calls SET status = 'queued'
             WHERE status = 'playing' AND created_at >= ?2
               AND COALESCE(playback_heartbeat_at, playback_started_at) < ?1 RETURNING *`,
        ['2027-01-01T00:00:00.000Z', '2020-01-01T00:00:00.000Z'], 'idx_calls_playing_created'],
        ['撤销增量', `SELECT id FROM calls
             WHERE classid = ?1 AND status IN ('cancelled', 'expired')
               AND COALESCE(cancelled_at, expired_at) > ?2
             ORDER BY COALESCE(cancelled_at, expired_at) DESC`,
        ['c-index', '2020-01-01T00:00:00.000Z'], 'idx_calls_recent_terminal'],
    ];
    for (const [label, sql, params, index] of plans) {
        const details = db.prepare(`EXPLAIN QUERY PLAN ${sql}`).all(...params).map((row) => row.detail);
        if (!details.some((detail) => detail.includes(index))) {
            throw new Error(`${label} 未使用 ${index}: ${details.join(' | ')}`);
        }
        console.log(`        ${label}: ${details.join(' | ')}`);
    }
    eq(db.prepare("SELECT count(*) AS n FROM sqlite_master WHERE type='index' AND name='idx_classrooms_last_seen'").get().n,
        0, '不保留高频 last_seen_at 写索引');
    return '三个热查询均使用部分索引，last_seen_at 心跳不再改写索引';
});

console.log('');
console.log(`通过 ${passed} 项${failures.length ? `,失败 ${failures.length} 项` : ''}`);
if (failures.length) {
    console.log('失败明细:');
    for (const f of failures) console.log('  - ' + f);
    process.exit(1);
}
process.exit(0);
