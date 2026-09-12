import {test} from 'node:test';
import assert from 'node:assert/strict';
import {bearerToken, signAdminToken, verifyAdminToken} from './middleware.js';
import type {Request} from 'express';

test('admin token 签名后可校验', () => {
    const token = signAdminToken('abc-123');
    const payload = verifyAdminToken(token);
    assert.ok(payload);
    assert.equal(payload!.adminId, 'abc-123');
});

test('admin token 被篡改后校验失败', () => {
    const token = signAdminToken('abc-123');
    const tampered = token.slice(0, -1) + (token.endsWith('0') ? '1' : '0');
    assert.equal(verifyAdminToken(tampered), null);
});

test('bearerToken 解析 Authorization 头', () => {
    const req = {headers: {authorization: 'Bearer mytoken123'}} as unknown as Request;
    assert.equal(bearerToken(req), 'mytoken123');
    const req2 = {headers: {}} as unknown as Request;
    assert.equal(bearerToken(req2), null);
});
