import {readFileSync} from 'node:fs';
import {test} from 'node:test';
import assert from 'node:assert/strict';
import ts from 'typescript';

const source = readFileSync(new URL('../src/lib/bind-code.ts', import.meta.url), 'utf8');
const {outputText} = ts.transpileModule(source, {
  compilerOptions: {module: ts.ModuleKind.ESNext, target: ts.ScriptTarget.ES2022},
});
const {parseBindCode} = await import(`data:text/javascript;base64,${Buffer.from(outputText).toString('base64')}`);
const token = 'a'.repeat(64);
const origin = 'https://teacher.example';

test('接受管理员生成的原始 64 位十六进制绑定码', () => {
  assert.equal(parseBindCode(` ${token.toUpperCase()} `), token);
});

test('只接受明确标记为教师绑定的 JSON', () => {
  assert.equal(parseBindCode(JSON.stringify({type: 'teacher-bind', token}), origin), token);
  assert.equal(parseBindCode(JSON.stringify({type: 'teacher-bind', bind: token}), origin), token);
  assert.equal(parseBindCode(JSON.stringify({type: 'classroom', token}), origin), null);
  assert.equal(parseBindCode(JSON.stringify({token}), origin), null);
  assert.equal(parseBindCode(JSON.stringify({type: 'teacher-bind', token: 'g'.repeat(64)}), origin), null);
});

test('仅解析同源 URL 的 bind 参数', () => {
  assert.equal(parseBindCode(`${origin}/bind?bind=${token}`, origin), token);
  assert.equal(parseBindCode(`/bind?bind=${token}`, origin), token);
  assert.equal(parseBindCode(`https://attacker.example/bind?bind=${token}`, origin), null);
  assert.equal(parseBindCode(`//attacker.example/bind?bind=${token}`, origin), null);
});

test('拒绝空值、教室 UUID、长度错误和容易混淆的输入', () => {
  for (const value of ['', '   ', 'a'.repeat(63), 'a'.repeat(65), '0x' + token,
    '123e4567-e89b-12d3-a456-426614174000', 'not a bind code']) {
    assert.equal(parseBindCode(value, origin), null, JSON.stringify(value));
  }
});
