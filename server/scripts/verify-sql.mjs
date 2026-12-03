/**
 * SQL 方言统一后的真实验证脚本。
 *
 * 目的:把「两端共用 SQL」的四条约定(见 src/db.ts 顶部)涉及的每条语句
 * 都在真实数据库上执行一遍 —— 光靠肉眼检查改不出来的错误(占位符编号错位、
 * 参数个数与占位符不匹配、类型转换方言)只有跑起来才会暴露。
 *
 * 用法(务必指向测试库,库名带 test_ 前缀):
 *   cd server
 *   npm run build
 *   DATABASE_URL=postgres://user:pass@host:5432/test_molecule node scripts/verify-sql.mjs
 *
 * 脚本会在末尾删除自己写入的测试数据,不留痕迹。
 */
import assert from 'node:assert/strict';
import {closeDb, pool, setDbDriver} from '../dist/db.js';
import {PgDriver} from '../dist/db/pg.js';
import * as presence from '../dist/services/presence.js';
import * as calls from '../dist/services/calls.js';
import * as playerCommands from '../dist/services/playerCommands.js';
import * as classrooms from '../dist/services/classrooms.js';
import * as admin from '../dist/services/admin.js';

const url = process.env.DATABASE_URL;
if (!url) {
    console.error('缺少 DATABASE_URL');
    process.exit(1);
}
if (!/\/test_/.test(url)) {
    console.error('拒绝执行:DATABASE_URL 指向的不是 test_ 前缀的测试库 ->', url.replace(/:[^:@/]+@/, ':***@'));
    process.exit(1);
}

setDbDriver(new PgDriver(url));

const CLASSID = '11111111-2222-3333-4444-555555555555';
const TEACHER = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee';
const other = '99999999-8888-7777-6666-555555555555';

let passed = 0;
const failures = [];

async function step(name, fn) {
    try {
        const r = await fn();
        passed++;
        console.log(`  ok    ${name}`);
        return r;
    } catch (e) {
        failures.push(`${name} -> ${e.message}`);
        console.log(`  FAIL  ${name}\n        ${e.message}`);
        return undefined;
    }
}

console.log('== 教室与在线状态(presence)==');
await step('ensureClassroom', () => classrooms.ensureClassroom(CLASSID));
await step('touchClassroom', () => presence.touchClassroom(CLASSID));
await step('isOnline', () => presence.isOnline(CLASSID));
await step('listOnlineClassids', () => presence.listOnlineClassids());
await step('getClassroomStatus', () => classrooms.getClassroomStatus(CLASSID));
await step('listClassrooms', () => classrooms.listClassrooms());

console.log('== 呼叫生命周期(calls)==');
const created = await step('createCall', () => calls.createCall({
    classid: CLASSID,
    teacherId: TEACHER,
    teacherName: '验证脚本',
    kind: 'call',
    studentName: '张三',
    content: '',
    reason: '验证',
    location: '办公室',
}));
const callId = created?.id;

await step('新呼叫立即入队', async () => {
    assert.equal(created?.status, 'queued');
    assert.ok(created.pushed_at);
});
await step('listQueue', () => calls.listQueue(CLASSID));
await step('listQueued', () => calls.listQueued(CLASSID));
await step('markPlaying', () => calls.markPlaying(callId, CLASSID));
await step('markPlayed', () => calls.markPlayed(callId, CLASSID));

// 覆盖 IN 展开(原来是 = ANY($n::call_status[]))
await step('listCalls(status 数组)', () => calls.listCalls({
    classid: CLASSID,
    status: ['played', 'cancelled'],
    page: 1,
    pageSize: 10,
}));
await step('listCalls(单值 status)', () => calls.listCalls({
    classid: CLASSID,
    status: 'played',
    page: 1,
    pageSize: 10,
}));
await step('listCalls(无 status)', () => calls.listCalls({classid: CLASSID, page: 1, pageSize: 10}));

await step('历史呼叫立即重新入队', async () => {
    const requeued = await calls.requeueCall(callId);
    assert.equal(requeued.status, 'queued');
    assert.ok(requeued.pushed_at);
});
await step('recoverLegacyPending(按教室)', () => calls.recoverLegacyPending(CLASSID));
await step('recoverLegacyPending(全部)', () => calls.recoverLegacyPending());
await step('resetPlayingOnConnect', () => calls.resetPlayingOnConnect(CLASSID));

// 撤销:覆盖 cancelled_at 与 listCancelledSince 的时间下界
const created2 = await step('createCall(第二条)', () => calls.createCall({
    classid: CLASSID,
    teacherId: TEACHER,
    teacherName: '验证脚本',
    kind: 'notice',
    studentName: '',
    content: '这是一条通知',
    reason: '',
    location: '',
}));
await step('cancelCall', () => calls.cancelCall({callId: created2?.id, teacherId: TEACHER}));
await step('listCancelledSince(since=null)', () => calls.listCancelledSince(CLASSID, null));
await step('listCancelledSince(since=日期)', () => calls.listCancelledSince(CLASSID, new Date(Date.now() - 60_000)));

// 非本人撤销应当抛 403 —— 顺便验证 teacher_id 比较没被改坏
await step('cancelCall 非本人应失败', async () => {
    try {
        await calls.cancelCall({callId: created2?.id, teacherId: other});
        throw new Error('本应抛出 403');
    } catch (e) {
        if (!/只能撤销自己/.test(e.message)) throw e;
    }
});

console.log('== 定时任务用到的语句 ==');
await step('recoverPlayingTimeout', () => calls.recoverPlayingTimeout());
await step('cleanupHistory', () => calls.cleanupHistory());

console.log('== 教室播报端指令队列(playerCommands)==');
await step('enqueuePlayerCommand', () => playerCommands.enqueuePlayerCommand(CLASSID, 'dismiss'));
await step('takePendingCommands', () => playerCommands.takePendingCommands(CLASSID));
await step('cleanupPlayerCommands', () => playerCommands.cleanupPlayerCommands());

console.log('== 管理端统计与分页(admin)==');
await step('dashboardStats', () => admin.dashboardStats());
await step('listTeachers', () => admin.listTeachers());
await step('listGlobalCalls', () => admin.listGlobalCalls({page: 1, pageSize: 10}));
await step('listAuditLogs', () => admin.listAuditLogs({page: 1, pageSize: 10}));

console.log('== 鉴权中间件用到的语句(middleware)==');
await step('teacher_tokens.last_used_at', () => pool.query(
    'UPDATE teacher_tokens SET last_used_at = $2 WHERE token = $1',
    ['verify-sql-nonexistent-token', new Date()],
));

console.log('== 清理测试数据 ==');
await step('清理', async () => {
    await pool.query('DELETE FROM player_commands WHERE classid = $1', [CLASSID]);
    await pool.query('DELETE FROM calls WHERE classid = $1', [CLASSID]);
    await pool.query('DELETE FROM classrooms WHERE classid = $1', [CLASSID]);
});

await closeDb();

console.log('');
console.log(`通过 ${passed} 项${failures.length ? `,失败 ${failures.length} 项` : ''}`);
if (failures.length) {
    console.log('失败明细:');
    for (const f of failures) console.log('  - ' + f);
    process.exit(1);
}
process.exit(0);
