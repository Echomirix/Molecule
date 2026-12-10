import {test} from 'node:test';
import assert from 'node:assert/strict';
import {Hono} from 'hono';
import {parseBearer, signAdminToken, verifyAdminToken} from './middleware.js';

test('通配路由不能跳过注册在路径前缀上的鉴权中间件', async () => {
    const app = new Hono();
    app.use('/admin/*', async (c) => c.json({error: '未认证'}, 401));
    app.get('/admin*', (c) => c.json({private: true}));
    for (const path of ['/admin', '/admin/private']) {
        assert.equal((await app.request(path)).status, 401, path);
    }
});

test('含编码换行的未匹配路径仍执行全局中间件', async () => {
    const app = new Hono();
    let checks = 0;
    app.use('*', async (_c, next) => {
        checks++;
        await next();
    });
    app.get('/known', (c) => c.text('ok'));
    const paths = ['/%0A', '/%0D', '/%E2%80%A8missing', '/%E2%80%A9missing'];
    for (const path of paths) assert.equal((await app.request(path)).status, 404);
    assert.equal(checks, paths.length);
});

// admin token 的签名/校验改成了 Web Crypto,因此这两个函数现在都是异步的
test('管理员登录保持 24 小时，超过有效期后拒绝访问', async (t) => {
    const issuedAt = 1_800_000_000_000;
    const clock = t.mock.method(Date, 'now', () => issuedAt);
    const token = await signAdminToken('admin-day');
    const day = 24 * 60 * 60_000;
    clock.mock.mockImplementation(() => issuedAt + day - 1);
    assert.ok(await verifyAdminToken(token), '24 小时内令牌应仍然有效');
    clock.mock.mockImplementation(() => issuedAt + day + 1);
    assert.equal(await verifyAdminToken(token), null, '24 小时后令牌应过期');
});

test('admin token 签名后可校验', async () => {
    const token = await signAdminToken('abc-123');
    const payload = await verifyAdminToken(token);
    assert.ok(payload);
    assert.equal(payload!.adminId, 'abc-123');
});

test('admin token 被篡改后校验失败', async () => {
    const token = await signAdminToken('abc-123');
    const tampered = token.slice(0, -1) + (token.endsWith('0') ? '1' : '0');
    assert.equal(await verifyAdminToken(tampered), null);
});

test('格式非法的 token 返回 null,不抛错', async () => {
    const bogus = ['', 'a', 'a.b', 'a.b.c.d', 'abc.notanumber.00', 'abc.12345.zz'];
    for (const bad of bogus) {
        assert.equal(await verifyAdminToken(bad), null, `应拒绝:${bad}`);
    }
});

test('同一 adminId 两次签发的 token 都有效', async () => {
    // exp 精度到毫秒,同一毫秒内两次签发可能相同;此处只要求两者都可校验
    const a = await signAdminToken('same-id');
    const b = await signAdminToken('same-id');
    assert.ok(await verifyAdminToken(a));
    assert.ok(await verifyAdminToken(b));
});

test('parseBearer 解析 Authorization 头', () => {
    assert.equal(parseBearer('Bearer mytoken123'), 'mytoken123');
    assert.equal(parseBearer('bearer   spaced  '), 'spaced');
    // 大小写不敏感
    assert.equal(parseBearer('BEARER  XYZ'), 'XYZ');
    // 以下都不构成合法 token
    assert.equal(parseBearer(undefined), null);
    assert.equal(parseBearer(''), null);
    assert.equal(parseBearer('Basic abc'), null);
    assert.equal(parseBearer('Bearer '), null);
    assert.equal(parseBearer('Bearer'), null);
});
