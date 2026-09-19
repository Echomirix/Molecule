import {test} from 'node:test';
import assert from 'node:assert/strict';
import type {Broadcaster} from './broadcast.js';
import {
    broadcastCallCancel,
    broadcastCallCreated,
    broadcastPlayerCommand,
    broadcastQueueUpdated,
    setBroadcaster,
} from './broadcast.js';
import type {CallRow} from './types.js';

const fakeCall = (classid: string) => ({classid}) as unknown as CallRow;

/**
 * 门面最重要的性质:未注入实现时必须能安全调用。
 *
 * 边缘模式不注入实现(没有长连接可推,由轮询投递),而业务代码照旧调用这些函数 ——
 * 一旦这里抛错,建呼叫、撤销、队列广播这些主流程会全部失败。
 * 推送只是加速,落库才是本体,这个前提不能被破坏。
 */
test('未注入实现时,所有广播调用都不抛错', () => {
    setBroadcaster(null);
    assert.doesNotThrow(() => broadcastCallCreated(fakeCall('c1')));
    assert.doesNotThrow(() => broadcastCallCancel(fakeCall('c1')));
    assert.doesNotThrow(() => broadcastPlayerCommand('c1', 'dismiss'));
    assert.doesNotThrow(() => broadcastQueueUpdated('c1'));
});

test('注入后按对应方法转发', () => {
    const seen: string[] = [];
    const spy: Broadcaster = {
        callCreated: (c) => seen.push(`created:${c.classid}`),
        callCancel: (c) => seen.push(`cancel:${c.classid}`),
        playerCommand: (id, action) => seen.push(`cmd:${id}:${action}`),
        queueUpdated: (id) => seen.push(`queue:${id}`),
    };

    setBroadcaster(spy);
    broadcastCallCreated(fakeCall('c1'));
    broadcastCallCancel(fakeCall('c2'));
    broadcastPlayerCommand('c3', 'on_class');
    broadcastQueueUpdated('c4');
    setBroadcaster(null); // 复位,避免影响其他用例

    assert.deepEqual(seen, ['created:c1', 'cancel:c2', 'cmd:c3:on_class', 'queue:c4']);
});

test('重新注入会替换旧实现,而不是叠加', () => {
    const first: string[] = [];
    const second: string[] = [];

    setBroadcaster({
        callCreated: () => first.push('first'),
        callCancel: () => {
        },
        playerCommand: () => {
        },
        queueUpdated: () => {
        },
    });
    setBroadcaster({
        callCreated: () => second.push('second'),
        callCancel: () => {
        },
        playerCommand: () => {
        },
        queueUpdated: () => {
        },
    });

    broadcastCallCreated(fakeCall('c1'));
    setBroadcaster(null);

    assert.deepEqual(first, []);
    assert.deepEqual(second, ['second']);
});
