import {readFileSync} from 'node:fs';
import {createHash} from 'node:crypto';
import {test} from 'node:test';
import assert from 'node:assert/strict';
import ts from 'typescript';
import jsQR from 'jsqr';

const source = readFileSync(new URL('../src/lib/bind-qr.ts', import.meta.url), 'utf8');
const {outputText} = ts.transpileModule(source, {compilerOptions:{module:ts.ModuleKind.ESNext,target:ts.ScriptTarget.ES2022}});
const {bindCodeQrSvg} = await import(`data:text/javascript;base64,${Buffer.from(outputText).toString('base64')}`);

function decode(svg) {
  const scale = 6;
  const width = 41 * scale;
  const pixels = new Uint8ClampedArray(width * width * 4).fill(255);
  for (const match of svg.matchAll(/M(\d+),(\d+)h1v1h-1z/g)) {
    const x = Number(match[1]) * scale;
    const y = Number(match[2]) * scale;
    for (let dy = 0; dy < scale; dy++) {
      for (let dx = 0; dx < scale; dx++) {
        const index = ((y + dy) * width + x + dx) * 4;
        pixels[index] = pixels[index + 1] = pixels[index + 2] = 17;
      }
    }
  }
  return jsQR(pixels, width, width, {inversionAttempts:'dontInvert'})?.data;
}

test('后台绑定二维码可由现有扫码解码器读取，内容保持原始绑定码', () => {
  for (const token of ['0'.repeat(64), 'f'.repeat(64), '0123456789abcdef'.repeat(4), ...Array.from({length:32},(_,i)=>createHash('sha256').update(`binding-fixture-${i}`).digest('hex'))]) {
    assert.equal(decode(bindCodeQrSvg(token)), token);
  }
});

test('只允许教师绑定码，不将任意输入拼入 SVG', () => {
  for (const input of ['', 'a'.repeat(63), 'a'.repeat(65), '<script>', '11111111-2222-3333-4444-555555555555']) {
    assert.throws(()=>bindCodeQrSvg(input), /绑定码格式不正确/);
  }
});
