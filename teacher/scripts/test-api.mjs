import {readFileSync} from 'node:fs';
import {test} from 'node:test';
import assert from 'node:assert/strict';
import ts from 'typescript';

// 直接执行实际的 API 模块，模拟浏览器存储与重新打开标签页。
const source = readFileSync(new URL('../src/lib/api.ts', import.meta.url), 'utf8');
const {outputText} = ts.transpileModule(source, {
  compilerOptions: {module: ts.ModuleKind.ESNext, target: ts.ScriptTarget.ES2022},
});
const {getToken, setToken, clearToken, api} = await import(
  `data:text/javascript;base64,${Buffer.from(outputText).toString('base64')}`
);

function storage() {
  const values = new Map();
  return {
    getItem: (key) => values.get(key) ?? null,
    setItem: (key, value) => values.set(key, String(value)),
    removeItem: (key) => values.delete(key),
  };
}

function setup(t) {
  globalThis.localStorage = storage();
  globalThis.sessionStorage = storage();
  const now = 1_800_000_000_000;
  const clock = t.mock.method(Date, 'now', () => now);
  return {now, clock};
}

test('管理员令牌关闭标签页后保留，24 小时内请求仍携带凭据', async (t) => {
  const {now, clock} = setup(t);
  const token = `admin.${now + 86_400_000}.signature`;
  setToken('admin', token);
  globalThis.sessionStorage = storage();
  clock.mock.mockImplementation(() => now + 86_400_000 - 1);
  assert.equal(getToken('admin'), token);
  t.mock.method(globalThis, 'fetch', async (_path, options) => {
    assert.equal(options.headers.Authorization, `Bearer ${token}`);
    return new Response('{}');
  });
  await api('/api/admin/calls');
  clock.mock.mockImplementation(() => now + 86_400_000 + 1);
  assert.equal(getToken('admin'), null);
  assert.equal(localStorage.getItem('admin_token'), null);
});

test('已有管理员会话迁移到持久存储，退出时清除两处凭据', (t) => {
  const {now} = setup(t);
  const token = `admin.${now + 100_000}.signature`;
  sessionStorage.setItem('admin_token', token);
  assert.equal(getToken('admin'), token);
  assert.equal(localStorage.getItem('admin_token'), token);
  assert.equal(sessionStorage.getItem('admin_token'), null);
  sessionStorage.setItem('admin_token', token);
  clearToken('admin');
  assert.equal(localStorage.getItem('admin_token'), null);
  assert.equal(sessionStorage.getItem('admin_token'), null);
  assert.equal(getToken('admin'), null);
});

test('过期或格式错误的管理员令牌不再使用，教师令牌保持原行为', (t) => {
  const {now} = setup(t);
  for (const token of [`admin.${now - 1}.sig`, 'invalid', 'admin.NaN.sig', 'admin.Infinity.sig']) {
    setToken('admin', token);
    assert.equal(getToken('admin'), null);
  }
  setToken('teacher', 'teacher-token');
  assert.equal(getToken('teacher'), 'teacher-token');
  clearToken('teacher');
  assert.equal(getToken('teacher'), null);
});

test('教师令牌跨年及重开标签页仍保留，身份恢复请求继续携带原令牌', async (t) => {
  const {now, clock} = setup(t);
  setToken('teacher', 'permanent-teacher-token');
  globalThis.sessionStorage = storage();
  clock.mock.mockImplementation(() => now + 20 * 365 * 86_400_000);
  t.mock.method(globalThis, 'fetch', async (_path, options) => {
    assert.equal(options.headers.Authorization, 'Bearer permanent-teacher-token');
    return new Response('{}');
  });
  await api('/api/auth/me', {kind:'teacher'});
  assert.equal(getToken('teacher'), 'permanent-teacher-token');
});

test('身份恢复遇到断网、服务器错误或 403 时保留教师令牌，明确 401 才清除', async (t) => {
  setup(t);
  let status = 503;
  let networkError = false;
  let unauthorized = 0;
  t.mock.method(globalThis, 'fetch', async () => {
    if (networkError) throw new TypeError('Failed to fetch');
    return new Response('{"error":"test"}', {status});
  });
  setToken('teacher', 'permanent-teacher-token');
  const restore = () => api('/api/auth/me', {kind:'teacher',onUnauthorized:()=>unauthorized++});
  for (status of [503, 403]) {
    await assert.rejects(restore);
    assert.equal(getToken('teacher'), 'permanent-teacher-token');
  }
  networkError = true;
  await assert.rejects(restore);
  assert.equal(getToken('teacher'), 'permanent-teacher-token');
  assert.equal(unauthorized, 0);
  networkError = false;
  status = 401;
  await assert.rejects(restore);
  assert.equal(getToken('teacher'), null);
  assert.equal(unauthorized, 1);
});
