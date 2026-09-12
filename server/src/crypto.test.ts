import {test} from 'node:test';
import assert from 'node:assert/strict';
import {hashPassword, newUuid, randomToken, verifyPassword} from './crypto.js';

test('randomToken 生成唯一 64 位 hex', () => {
    const a = randomToken();
    const b = randomToken();
    assert.match(a, /^[0-9a-f]{64}$/);
    assert.notEqual(a, b);
});

test('newUuid 生成合法 UUID', () => {
    assert.match(newUuid(), /^[0-9a-f-]{36}$/);
});

test('密码哈希与校验', async () => {
    const hash = await hashPassword('Secret123');
    assert.notEqual(hash, 'Secret123');
    assert.equal(await verifyPassword('Secret123', hash), true);
    assert.equal(await verifyPassword('wrong', hash), false);
});
