import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {DatabaseSync, type SQLInputValue} from 'node:sqlite';
import {test, type TestContext} from 'node:test';
import {setBroadcaster} from '../broadcast.js';
import {setDbDriver} from '../db.js';
import {D1Driver} from '../db/d1.js';
import {createApp} from '../app.js';
import {playerRouter} from '../routes/player.js';
import {getClassroomStatus, listClassrooms} from './classrooms.js';
import {cancelCall, createCall, expireOldCalls, listQueued, markPlayed, requeueCall, reportPlayback, recoverPlayingTimeout, resetPlayingOnConnect, startOfBusinessDay} from './calls.js';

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
    db.exec(readFileSync(new URL('../../migrations/0002_playback_lease.sql', import.meta.url), 'utf8'));
    db.exec(readFileSync(new URL('../../migrations/0003_daily_expiry.sql', import.meta.url), 'utf8'));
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

test('久候的 queued 条目从实际 playing 上报开始计时，心跳可续租', async (t) => {
    const {db} = setup(t);
    const call = await createCall(entry);
    db.prepare('UPDATE calls SET pushed_at = ? WHERE id = ?').run('2000-01-01T00:00:00.000Z', call.id);
    assert.equal((await reportPlayback(call.id, classid, 'playing', 'attempt-a', 0)).accepted, true);
    assert.equal(await recoverPlayingTimeout(), 0);
    db.prepare('UPDATE calls SET playback_started_at = ?, playback_heartbeat_at = ? WHERE id = ?')
        .run('2000-01-01T00:00:00.000Z', '2000-01-01T00:00:00.000Z', call.id);
    assert.equal((await reportPlayback(call.id, classid, 'heartbeat', 'attempt-a', 0)).accepted, true);
    assert.equal(await recoverPlayingTimeout(), 0);
    assert.equal(db.prepare('SELECT status FROM calls WHERE id = ?').get(call.id)?.status, 'playing');
});

test('旧版 playing 无租约时间可恢复，queued 心跳不能偷建租约', async (t) => {
    const {db} = setup(t);
    const call = await createCall(entry);
    assert.equal((await reportPlayback(call.id, classid, 'heartbeat', 'attempt-a', 0)).accepted, false);
    db.prepare("UPDATE calls SET status = 'playing', pushed_at = ? WHERE id = ?")
        .run('2099-01-01T00:00:00.000Z', call.id);
    assert.equal(await recoverPlayingTimeout(), 1);
    assert.equal(db.prepare('SELECT status FROM calls WHERE id = ?').get(call.id)?.status, 'queued');
});

test('超时回队向仍在线的播报端补推呼叫，教室队列只刷新一次', async (t) => {
    const {db, events} = setup(t);
    const a = await createCall(entry);
    const b = await createCall(entry);
    await reportPlayback(a.id, classid, 'playing', 'attempt-a', 0);
    await reportPlayback(b.id, classid, 'playing', 'attempt-b', 0);
    events.length = 0;
    assert.equal(await recoverPlayingTimeout(), 0);
    assert.deepEqual(events, []);
    db.prepare('UPDATE calls SET playback_heartbeat_at = ? WHERE id IN (?, ?)')
        .run('2000-01-01T00:00:00.000Z', a.id, b.id);
    assert.equal(await recoverPlayingTimeout(), 2);
    assert.deepEqual(events, [`入队:${a.id}`, `入队:${b.id}`, '刷新队列']);
    assert.equal(await recoverPlayingTimeout(), 0);
    assert.deepEqual(events, [`入队:${a.id}`, `入队:${b.id}`, '刷新队列']);
});

test('超时、重连和迟到完成回执按播放尝试与修订号判定', async (t) => {
    const {db} = setup(t);
    const call = await createCall(entry);
    assert.equal((await reportPlayback(call.id, classid, 'playing', 'attempt-a', 0)).accepted, true);
    await resetPlayingOnConnect(classid);
    assert.equal(db.prepare('SELECT status FROM calls WHERE id = ?').get(call.id)?.status, 'playing');
    db.prepare('UPDATE calls SET playback_heartbeat_at = ? WHERE id = ?').run('2000-01-01T00:00:00.000Z', call.id);
    assert.equal(await recoverPlayingTimeout(), 1);
    assert.equal((await reportPlayback(call.id, classid, 'played', 'attempt-a', 0)).accepted, true);
    assert.equal((await reportPlayback(call.id, classid, 'played', 'attempt-a', 0)).accepted, true);
    const replay = await requeueCall(call.id);
    assert.equal(replay.playback_revision, 1);
    assert.equal((await reportPlayback(call.id, classid, 'played', 'attempt-a', 0)).accepted, false);
    assert.equal((await reportPlayback(call.id, classid, 'playing', 'attempt-b', 1)).accepted, true);
    assert.equal((await reportPlayback(call.id, classid, 'played', 'attempt-a', 1)).accepted, false);
    assert.equal((await reportPlayback(call.id, classid, 'played', 'attempt-b', 1)).accepted, true);
});

test('撤销与中断的回执可确认且不会被旧完成上报覆盖', async (t) => {
    const {db} = setup(t);
    const call = await createCall(entry);
    await reportPlayback(call.id, classid, 'playing', 'attempt-a', 0);
    assert.equal((await reportPlayback(call.id, classid, 'interrupted', 'attempt-a', 0)).accepted, true);
    assert.equal((await reportPlayback(call.id, classid, 'played', 'attempt-a', 0)).accepted, false);
    await reportPlayback(call.id, classid, 'playing', 'attempt-b', 0);
    await cancelCall({callId: call.id, teacherId});
    assert.equal((await reportPlayback(call.id, classid, 'played', 'attempt-b', 0)).accepted, false);
    assert.equal(db.prepare('SELECT status FROM calls WHERE id = ?').get(call.id)?.status, 'cancelled');
});

test('旧版空播放标识与空修订号覆盖所有上报分支', async (t) => {
    const {db} = setup(t);
    const call = await createCall(entry);
    assert.equal((await reportPlayback(call.id, classid, 'playing')).accepted, true);
    assert.equal((await reportPlayback(call.id, classid, 'heartbeat')).accepted, true);
    assert.equal((await reportPlayback(call.id, classid, 'interrupted')).accepted, true);
    assert.equal((await reportPlayback(call.id, classid, 'playing')).accepted, true);
    assert.equal((await reportPlayback(call.id, classid, 'played')).accepted, true);
    assert.equal(db.prepare('SELECT status FROM calls WHERE id = ?').get(call.id)?.status, 'played');
});

test('HTTP 上报返回可确认结果，错误状态快照不会更新教室', async (t) => {
    const {db} = setup(t);
    const app = createApp();
    const call = await createCall(entry);
    const report = (event: string, playbackId: string, revision: number) => app.request('/api/player/report', {
        method: 'POST', headers: {'Content-Type': 'application/json'},
        body: JSON.stringify({classid, call_id: call.id, event, playback_id: playbackId, revision}),
    });
    assert.deepEqual(await (await report('playing', 'attempt-a', 0)).json(),
        {ok: true, accepted: true, status: 'playing'});
    await cancelCall({callId: call.id, teacherId});
    assert.deepEqual(await (await report('played', 'attempt-a', 0)).json(),
        {ok: true, accepted: false, status: 'cancelled'});

    const status = (classroom: string, snapshot: unknown) => app.request('/api/player/status', {
        method: 'POST', headers: {'Content-Type': 'application/json'},
        body: JSON.stringify({classid: classroom, snapshot}),
    });
    const snapshot = {phase: 'breaking', reason: 'idle', queue_count: 2,
        buffer_seconds: 4.5, classisland_connected: false};
    assert.equal((await status(classid, {...snapshot, phase: 'waiting'})).status, 400);
    assert.equal((await status(classid, {...snapshot, reason: 'other'})).status, 400);
    assert.equal(db.prepare('SELECT player_status FROM classrooms WHERE classid = ?').get(classid)?.player_status, null);
    assert.equal((await status('invalid', snapshot)).status, 400);
    for (const phase of ['in_class', 'buffering', 'breaking', 'after_school']) {
        assert.equal((await status(classid, {...snapshot, phase})).status, 200);
    }
    assert.equal((await status(classid, snapshot)).status, 200);
    const classroom = await getClassroomStatus(classid);
    assert.deepEqual(classroom.player_status, snapshot);
    assert.ok(classroom.player_status_at);
    assert.ok(classroom.last_seen_at);
    assert.deepEqual((await listClassrooms())[0].player_status, snapshot);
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

test('跨北京时间午夜后未完成呼叫与通知过期，广播停播且迟到回执无效', async (t) => {
    const {db, events} = setup(t);
    const queued = await createCall(entry);
    const playing = await createCall({...entry, kind: 'notice', content: '通知'});
    await reportPlayback(playing.id, classid, 'playing', 'attempt', 0);
    const pending = await createCall(entry);
    db.prepare("UPDATE calls SET status = 'pending' WHERE id = ?").run(pending.id);
    const yesterday = new Date(Date.now() - 24 * 60 * 60_000).toISOString();
    db.prepare('UPDATE calls SET created_at = ? WHERE id IN (?, ?, ?)')
        .run(yesterday, queued.id, playing.id, pending.id);
    events.length = 0;
    assert.equal(await expireOldCalls(), 3);
    assert.deepEqual(db.prepare('SELECT status FROM calls ORDER BY id').all().map((r) => r.status),
        ['expired', 'expired', 'expired']);
    assert.deepEqual(events, [`撤销:${queued.id}`, `撤销:${playing.id}`, `撤销:${pending.id}`, '刷新队列']);
    for (const event of ['playing', 'played', 'heartbeat', 'interrupted'] as const) {
        assert.deepEqual(await reportPlayback(playing.id, classid, event, 'attempt', 0),
            {accepted: false, status: 'expired'});
    }
    await assert.rejects(requeueCall(queued.id), /过期|当天/);
    assert.equal((await listQueued(classid)).length, 0);
    assert.equal(await expireOldCalls(), 0);
});

test('北京时间 00:00 为过期边界，已播和已撤销记录保留终态', async (t) => {
    const {db} = setup(t);
    assert.equal(startOfBusinessDay(new Date('2026-12-03T15:59:59.999Z')).toISOString(),
        '2026-12-02T16:00:00.000Z');
    assert.equal(startOfBusinessDay(new Date('2026-12-03T16:00:00.000Z')).toISOString(),
        '2026-12-03T16:00:00.000Z');
    const oldQueued = await createCall(entry);
    const newQueued = await createCall(entry);
    const played = await createCall(entry);
    const cancelled = await createCall(entry);
    db.prepare('UPDATE calls SET created_at = ? WHERE id IN (?, ?, ?)')
        .run('2026-12-03T15:59:59.999Z', oldQueued.id, played.id, cancelled.id);
    db.prepare('UPDATE calls SET created_at = ? WHERE id = ?')
        .run('2026-12-03T16:00:00.000Z', newQueued.id);
    db.prepare("UPDATE calls SET status = 'played' WHERE id = ?").run(played.id);
    db.prepare("UPDATE calls SET status = 'cancelled' WHERE id = ?").run(cancelled.id);
    assert.equal(await expireOldCalls(new Date('2026-12-03T16:00:00.000Z')), 1);
    assert.deepEqual(db.prepare('SELECT status FROM calls ORDER BY id').all().map((r) => r.status),
        ['expired', 'queued', 'played', 'cancelled']);
});

test('D1 过期迁移保留播放租约和已删除最高 id 的自增高水位', (t) => {
    const db = new DatabaseSync(':memory:');
    t.after(() => db.close());
    db.exec('PRAGMA foreign_keys = ON');
    db.exec(readFileSync(new URL('../../migrations/0001_init.sql', import.meta.url), 'utf8'));
    db.exec(readFileSync(new URL('../../migrations/0002_playback_lease.sql', import.meta.url), 'utf8'));
    db.prepare('INSERT INTO classrooms (classid) VALUES (?)').run(classid);
    db.prepare("INSERT INTO calls (classid, status, playback_revision, playback_id) VALUES (?, 'playing', 3, 'lease')")
        .run(classid);
    db.prepare('INSERT INTO calls (classid) VALUES (?)').run(classid);
    db.prepare('DELETE FROM calls WHERE id = 2').run();
    assert.equal(db.prepare("SELECT seq FROM sqlite_sequence WHERE name = 'calls'").get()?.seq, 2);
    db.exec(readFileSync(new URL('../../migrations/0003_daily_expiry.sql', import.meta.url), 'utf8'));
    assert.deepEqual({...db.prepare('SELECT id, status, playback_revision, playback_id, expired_at FROM calls').get()},
        {id: 1, status: 'playing', playback_revision: 3, playback_id: 'lease', expired_at: null});
    db.prepare("UPDATE calls SET status = 'expired' WHERE id = 1").run();
    db.prepare('INSERT INTO calls (classid) VALUES (?)').run(classid);
    assert.ok(Number(db.prepare('SELECT MAX(id) AS id FROM calls').get()?.id) > 2);
    assert.equal(db.prepare("SELECT COUNT(*) AS count FROM classrooms WHERE classid = '__calls_sequence_migration__'").get()?.count, 0);
});

test('轮询请求在 cron 未运行时触发过期并返回停播 id', async (t) => {
    const {db} = setup(t);
    const call = await createCall(entry);
    db.prepare('UPDATE calls SET created_at = ? WHERE id = ?')
        .run(new Date(Date.now() - 24 * 60 * 60_000).toISOString(), call.id);
    const response = await createApp().request(`/api/player/sync?classid=${classid}`);
    assert.equal(response.status, 200);
    const body = await response.json();
    assert.deepEqual(body.queue, []);
    assert.deepEqual(body.cancelled, [call.id]);
    assert.equal(db.prepare('SELECT status FROM calls WHERE id = ?').get(call.id)?.status, 'expired');
});
