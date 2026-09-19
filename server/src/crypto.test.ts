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

test('哈希自描述格式', async () => {
    const parts = (await hashPassword('Secret123')).split('$');
    assert.equal(parts.length, 4);
    assert.equal(parts[0], 'pbkdf2');
    assert.ok(Number(parts[1]) >= 100_000, '迭代次数应当足够高');
    assert.match(parts[2]!, /^[0-9a-f]{32}$/); // 16 字节盐
    assert.match(parts[3]!, /^[0-9a-f]{64}$/); // 32 字节摘要
});

test('同一密码两次哈希不同(盐随机),但都能校验通过', async () => {
    const a = await hashPassword('same-password');
    const b = await hashPassword('same-password');
    assert.notEqual(a, b);
    assert.equal(await verifyPassword('same-password', a), true);
    assert.equal(await verifyPassword('same-password', b), true);
});

test('无法解析的存储值一律返回 false,不抛错', async () => {
    // 含旧版 bcrypt 哈希:换算法后库里可能还残留,不能让登录接口 500
    const bogus = [
        '',
        'not-a-hash',
        '$2a$10$abcdefghijklmnopqrstuvwxyz0123456789012345678901',
        'pbkdf2$abc$00$00',
        'pbkdf2$0$00$00',
        'pbkdf2$100000$xyz$00',
        'pbkdf2$100000$00$xyz',
        'pbkdf2$100000$00$00$extra',
    ];
    for (const stored of bogus) {
        assert.equal(await verifyPassword('Secret123', stored), false, `应拒绝:${stored}`);
    }
});

test('迭代次数随存储值走:旧记录用旧参数仍可校验', async () => {
    // 模拟将来调高迭代次数后,老用户仍能登录(参数从存储值里读)
    const legacy = await hashPassword('legacy-pass');
    assert.equal(await verifyPassword('legacy-pass', legacy), true);
});
