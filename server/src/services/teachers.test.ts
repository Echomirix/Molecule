import {listTeacherDevices} from './admin.js';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {DatabaseSync, type SQLInputValue} from 'node:sqlite';
import {test, type TestContext} from 'node:test';
import {createApp} from '../app.js';
import {setDbDriver} from '../db.js';
import {D1Driver, type D1PreparedStatement} from '../db/d1.js';

const teacherId = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee';

function setup(t: TestContext) {
    const db = new DatabaseSync(':memory:');
    t.after(() => {
        setDbDriver(null as any);
        db.close();
    });
    db.exec(readFileSync(new URL('../../migrations/0001_init.sql', import.meta.url), 'utf8'));
    let batchTail = Promise.resolve();
    let beforeInsert: (() => void) | null = null;
    let driver: D1Driver;
    driver = new D1Driver({
        prepare(sql) {
            const statement = db.prepare(sql);
            let bindings: Record<string, SQLInputValue> = {};
            return {
                bind(...values: SQLInputValue[]) {
                    bindings = Object.fromEntries(values.map((value, i) => [String(i + 1), value]));
                    return this;
                },
                async all<T>() {
                    return {results: statement.all(bindings) as T[]};
                },
            };
        },
        async batch<T>(statements: D1PreparedStatement[]) {
            const execution = batchTail.then(async () => {
                db.exec('BEGIN');
                try {
                    const results: Array<{results?: T[]; meta?: {changes?: number}}> = [];
                    for (let index = 0; index < statements.length; index++) {
                        const statement = statements[index]!;
                        if (index === 1 && beforeInsert) {
                            const hook = beforeInsert;
                            beforeInsert = null;
                            hook();
                        }
                        const result = await statement.all<T>();
                        results.push({results: result.results, meta: {changes: db.prepare('SELECT changes() AS changes').get()?.changes as number}});
                    }
                    db.exec('COMMIT');
                    return results;
                } catch (error) {
                    db.exec('ROLLBACK');
                    throw error;
                }
            });
            batchTail = execution.then(() => undefined, () => undefined);
            return execution;
        },
    });
    setDbDriver(driver);
    db.prepare('INSERT INTO teachers (id, name) VALUES (?, ?)').run(teacherId, '张老师');
    return {db, app: createApp(), driver, beforeNextInsert: (hook: () => void) => { beforeInsert = hook; }};
}

function addCode(db: DatabaseSync, token: string, expiresAt = '2099-01-01T00:00:00.000Z', used = 0) {
    db.prepare('INSERT INTO bind_codes (teacher_id, token, expires_at, used) VALUES (?, ?, ?, ?)')
        .run(teacherId, token, expiresAt, used);
}

function bind(app: ReturnType<typeof createApp>, token: string) {
    return app.request('/api/auth/bind', {
        method: 'POST', headers: {'Content-Type': 'application/json'}, body: JSON.stringify({token}),
    });
}

test('绑定成功、重复使用、过期和停用状态返回正确结果', async (t) => {
    const {db, app} = setup(t);
    addCode(db, 'valid-code');
    addCode(db, 'used-code', '2099-01-01T00:00:00.000Z', 1);
    addCode(db, 'expired-code', '2000-01-01T00:00:00.000Z');
    addCode(db, 'disabled-code');
    db.prepare('UPDATE teachers SET disabled = 1 WHERE id = ?').run(teacherId);

    assert.equal((await bind(app, 'valid-code')).status, 403);
    db.prepare('UPDATE teachers SET disabled = 0 WHERE id = ?').run(teacherId);
    assert.equal((await bind(app, 'valid-code')).status, 200);
    assert.equal((await bind(app, 'valid-code')).status, 409);
    assert.equal((await bind(app, 'used-code')).status, 409);
    assert.equal((await bind(app, 'expired-code')).status, 410);
    db.prepare('UPDATE teachers SET disabled = 1 WHERE id = ?').run(teacherId);
    assert.equal((await bind(app, 'disabled-code')).status, 403);
    assert.equal(db.prepare('SELECT used FROM bind_codes WHERE token = ?').get('disabled-code')?.used, 0);
});

test('绑定码恰好到期时返回410而非内部错误', async (t) => {
    const {db, app} = setup(t);
    const expiration = '2000-01-01T00:00:00.000Z';
    addCode(db, 'boundary-code', expiration);
    const originalNow = Date.now;
    Date.now = () => new Date(expiration).getTime();
    try {
        assert.equal((await bind(app, 'boundary-code')).status, 410);
    } finally {
        Date.now = originalNow;
    }
    assert.equal(db.prepare('SELECT used FROM bind_codes WHERE token = ?').get('boundary-code')?.used, 0);
});

test('数据库执行兑换时绑定码已到期则不会发放会话或消费绑定码', async (t) => {
    const {db, app, driver, beforeNextInsert} = setup(t);
    const initialTime = Date.parse('2030-01-01T00:00:00.000Z');
    let executionTime = initialTime;
    db.function('bind_execution_time', () => new Date(executionTime).toISOString());
    Object.defineProperty(driver, 'nowSql', {value: () => 'bind_execution_time()'});
    t.mock.method(Date, 'now', () => executionTime);
    addCode(db, 'queued-expiration-code', new Date(initialTime + 1000).toISOString());
    beforeNextInsert(() => {
        executionTime = initialTime + 2000;
    });

    assert.equal((await bind(app, 'queued-expiration-code')).status, 410);
    assert.equal(db.prepare('SELECT used FROM bind_codes WHERE token = ?').get('queued-expiration-code')?.used, 0);
    assert.equal(db.prepare('SELECT count(*) AS count FROM teacher_tokens').get()?.count, 0);
});

test('兑换前读取教室失败时不消费绑定码且可重试', async (t) => {
    const {db, app} = setup(t);
    addCode(db, 'classroom-query-failure-code');
    db.exec('ALTER TABLE teacher_classroom RENAME TO teacher_classroom_unavailable');

    assert.equal((await bind(app, 'classroom-query-failure-code')).status, 500);
    assert.equal(db.prepare('SELECT used FROM bind_codes WHERE token = ?').get('classroom-query-failure-code')?.used, 0);
    assert.equal(db.prepare('SELECT count(*) AS count FROM teacher_tokens').get()?.count, 0);
    db.exec('ALTER TABLE teacher_classroom_unavailable RENAME TO teacher_classroom');
    assert.equal((await bind(app, 'classroom-query-failure-code')).status, 200);
});

test('并发兑换同一绑定码只成功一次', async (t) => {
    const {db, app} = setup(t);
    addCode(db, 'racing-code');
    const responses = await Promise.all([bind(app, 'racing-code'), bind(app, 'racing-code')]);
    assert.deepEqual(responses.map((response) => response.status).sort(), [200, 409]);
    assert.equal(db.prepare('SELECT count(*) AS count FROM teacher_tokens').get()?.count, 1);
});

test('发放会话失败时事务回滚且绑定码仍可重试', async (t) => {
    const {db, app} = setup(t);
    addCode(db, 'retry-code');
    db.exec(`CREATE TRIGGER reject_teacher_token BEFORE INSERT ON teacher_tokens
             BEGIN SELECT RAISE(FAIL, 'simulated insert failure'); END`);
    assert.equal((await bind(app, 'retry-code')).status, 500);
    assert.equal(db.prepare('SELECT used FROM bind_codes WHERE token = ?').get('retry-code')?.used, 0);
    assert.equal(db.prepare('SELECT count(*) AS count FROM teacher_tokens').get()?.count, 0);
    db.exec('DROP TRIGGER reject_teacher_token');
    assert.equal((await bind(app, 'retry-code')).status, 200);
});

test('教师会话长期有效，主动退出后立即失效', async (t) => {
    const {db, app} = setup(t);
    addCode(db, 'long-lived-code');
    const result = await (await bind(app, 'long-lived-code')).json() as {teacher_token: string};
    db.prepare('UPDATE teacher_tokens SET created_at = ? WHERE token = ?')
        .run('2000-01-01T00:00:00.000Z', result.teacher_token);
    const auth = {Authorization: `Bearer ${result.teacher_token}`};
    assert.equal((await app.request('/api/auth/me', {headers: auth})).status, 200);
    assert.equal((await app.request('/api/auth/session', {method: 'DELETE', headers: auth})).status, 200);
    assert.equal((await app.request('/api/auth/me', {headers: auth})).status, 401);
});

test('教师最近使用时间五分钟内不反复写入，时间较旧时节流更新', async (t) => {
    const {db, app} = setup(t);
    addCode(db, 'last-used-throttle');
    const result = await (await bind(app, 'last-used-throttle')).json() as {teacher_token: string};
    const token = result.teacher_token;
    const oldTimestamp = new Date(Date.now() - 60_000).toISOString();
    db.prepare('UPDATE teacher_tokens SET last_used_at = ? WHERE token = ?').run(oldTimestamp, token);
    const auth = {Authorization: `Bearer ${token}`};
    assert.equal((await app.request('/api/auth/me', {headers: auth})).status, 200);
    await new Promise(resolve => setTimeout(resolve, 0));
    assert.equal(db.prepare('SELECT last_used_at FROM teacher_tokens WHERE token = ?').get(token)?.last_used_at, oldTimestamp,
        '最近五分钟内保留原时间戳');

    const expiredTimestamp = new Date(Date.now() - 6 * 60_000).toISOString();
    db.prepare('UPDATE teacher_tokens SET last_used_at = ? WHERE token = ?').run(expiredTimestamp, token);
    assert.equal((await app.request('/api/auth/me', {headers: auth})).status, 200);
    await new Promise(resolve => setTimeout(resolve, 0));
    const updated = db.prepare('SELECT last_used_at FROM teacher_tokens WHERE token = ?').get(token)?.last_used_at;
    assert.notEqual(updated, expiredTimestamp, '超过五分钟后刷新最近使用时间');

});

test('管理端设备列表返回绑定时间和 UA，不返回完整教师凭据', async t => {
    const {db} = setup(t);
    db.prepare('INSERT INTO teacher_tokens (teacher_id, token, device_info) VALUES (?, ?, ?)')
        .run(teacherId, '12345678-private', 'Test Browser');
    const [device] = await listTeacherDevices(teacherId);
    assert.equal(device.device_info, 'Test Browser');
    assert.ok(device.created_at);
    assert.equal(device.token_prefix, '12345678');
    assert.equal('token' in device, false);
});
