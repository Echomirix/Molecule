import {readFileSync} from 'node:fs';
import {test} from 'node:test';
import assert from 'node:assert/strict';
import ts from 'typescript';

const component = readFileSync(new URL('../src/components/Modal.vue', import.meta.url), 'utf8');
const script = component.match(/<script[^>]*>([\s\S]*?)<\/script>/)[1].replace(/^import .*;\r?$/gm, '');
const {outputText} = ts.transpileModule(script, {compilerOptions: {target: ts.ScriptTarget.ES2022}});
const factory = new Function('defineProps', 'withDefaults', 'defineEmits',
  outputText + '\nreturn updateOpen;');

test('请求期间阻止关闭弹窗，结束后可正常关闭和重新打开', () => {
  const props = {modelValue: true, busy: true};
  const events = [];
  const updateOpen = factory(() => props, value => value, () => (...args) => events.push(args));
  updateOpen(false);
  assert.deepEqual(events, []);
  props.busy = false;
  updateOpen(false);
  updateOpen(true);
  assert.deepEqual(events, [['update:modelValue', false], ['update:modelValue', true]]);
});
