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
import {readFileSync} from 'node:fs';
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
db.exec(readFileSync(join(serverRoot, 'migrations', '0001_init.sql'), 'utf8'));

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

check('0001_init.sql 可应用(含 DEFAULT strftime 表达式)', () => {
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
    // finalizeExpiredPending 就是这种写法:$n 同时用作写入值和比较下界
    const now = new Date().toISOString();
    db.prepare('INSERT INTO calls (classid, status, pending_expire_at) VALUES (?, ?, ?)')
        .run('c1', 'pending', '2026-01-01T00:00:00.000Z');
    const rows = db.prepare(
        `UPDATE calls
         SET status = 'queued', pushed_at = ?1
         WHERE status = 'pending' AND pending_expire_at <= ?1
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

console.log('');
console.log(`通过 ${passed} 项${failures.length ? `,失败 ${failures.length} 项` : ''}`);
if (failures.length) {
    console.log('失败明细:');
    for (const f of failures) console.log('  - ' + f);
    process.exit(1);
}
process.exit(0);
