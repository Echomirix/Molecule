import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {DatabaseSync, type SQLInputValue} from 'node:sqlite';
import {test, type TestContext} from 'node:test';
import {setBroadcaster} from '../broadcast.js';
import {setDbDriver} from '../db.js';
import {D1Driver} from '../db/d1.js';
import {playerRouter} from '../routes/player.js';
import {cancelCall, createCall, listQueued, markPlayed, requeueCall} from './calls.js';

const classid = '11111111-2222-3333-4444-555555555555';
const teacherId = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee';
const entry = {
    classid, teacherId, teacherName: '张老师', kind: 'call' as const,
    studentName: '学生', content: '', reason: '', location: '办公室',
};

function setup(t: TestContext) {
    const db = new DatabaseSync(':memory:');
    t.after(() => {
        setBroadcaster(null);
        db.close();
    });
    db.exec(readFileSync(new URL('../../migrations/0001_init.sql', import.meta.url), 'utf8'));
    db.prepare('INSERT INTO classrooms (classid) VALUES (?)').run(classid);

    setDbDriver(new D1Driver({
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
    }));
    const events: string[] = [];
    setBroadcaster({
        callCreated: (call) => events.push(`入队:${call.id}`),
        callCancel: (call) => events.push(`撤销:${call.id}`),
        queueUpdated: () => events.push('刷新队列'),
        playerCommand: () => {},
    });
    return {db, events};
}

test('呼叫和通知创建后立即进入待播队列，并广播给播放器', async (t) => {
    const {events} = setup(t);
    const call = await createCall(entry);
    const notice = await createCall({...entry, kind: 'notice', content: '测试通知'});
    assert.equal(call.status, 'queued');
    assert.equal(notice.status, 'queued');
    assert.ok(call.pushed_at);
    assert.deepEqual((await listQueued(classid)).map((item) => item.id), [call.id, notice.id]);
    assert.deepEqual(events, [`入队:${call.id}`, '刷新队列', `入队:${notice.id}`, '刷新队列']);
});

test('重播立即入队，并发重播同一条只广播一次', async (t) => {
    const {events} = setup(t);
    const call = await createCall(entry);
    await markPlayed(call.id, classid);
    events.length = 0;

    const attempts = await Promise.allSettled([requeueCall(call.id), requeueCall(call.id)]);
    assert.equal(attempts.filter((result) => result.status === 'fulfilled').length, 1);
    const [requeued] = await listQueued(classid);
    assert.equal(requeued.id, call.id);
    assert.ok(requeued.pushed_at);
    assert.equal(requeued.played_at, null);
    assert.deepEqual(events, [`入队:${call.id}`, '刷新队列']);
});

test('本人撤销待播呼叫时通知已收到呼叫的播放器', async (t) => {
    const {events} = setup(t);
    const call = await createCall(entry);
    events.length = 0;
    await assert.rejects(cancelCall({callId: call.id, teacherId: 'other'}), /只能撤销自己/);
    const result = await cancelCall({callId: call.id, teacherId});
    assert.equal(result.status, 'cancelled');
    assert.equal((await listQueued(classid)).length, 0);
    assert.deepEqual(events, [`撤销:${call.id}`, '刷新队列']);
});

test('首次轮询立即交付旧版待处理呼叫，且不会重复广播', async (t) => {
    const {db, events} = setup(t);
    db.prepare("INSERT INTO calls (classid, status, pending_expire_at) VALUES (?, 'pending', ?)")
        .run(classid, '2099-01-01T00:00:00.000Z');
    db.prepare("INSERT INTO calls (classid, status) VALUES (?, 'pending')").run(classid);

    for (let i = 0; i < 2; i++) {
        const response = await playerRouter.request(`/sync?classid=${classid}`);
        assert.equal(response.status, 200);
        const body = await response.json();
        assert.deepEqual(body.queue.map((call: {status: string}) => call.status), ['queued', 'queued']);
    }
    assert.deepEqual(events, ['入队:1', '入队:2', '刷新队列']);
});
