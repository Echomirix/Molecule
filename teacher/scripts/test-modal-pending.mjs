import {readFileSync} from 'node:fs';
import {test} from 'node:test';
import assert from 'node:assert/strict';
import ts from 'typescript';

const component = readFileSync(new URL('../src/components/Modal.vue', import.meta.url), 'utf8');
const script = component.match(/<script[^>]*>([\s\S]*?)<\/script>/)[1].replace(/^import .*;\r?$/gm, '');
const {outputText} = ts.transpileModule(script, {compilerOptions: {target: ts.ScriptTarget.ES2022}});
const factory = new Function('ref', 'watch', 'onMounted', 'onBeforeUnmount', 'defineProps', 'withDefaults', 'defineEmits',
  outputText + '\nreturn {props, show, close, onKeydown};');

function setup(busy) {
  const props = {modelValue: true, busy};
  const controller = factory(value => ({value}), () => {}, () => {}, () => {}, () => props,
    (value, defaults) => ({...defaults, ...value}), () => () => {});
  return controller;
}

test('提交期间，关闭按钮、遮罩共用的关闭入口和 Escape 均不能关闭弹窗', () => {
  const controller = setup(true);
  controller.close();
  assert.equal(controller.show.value, true);
  controller.onKeydown({key: 'Escape'});
  assert.equal(controller.show.value, true);
});

test('空闲弹窗仍可直接关闭或通过 Escape 关闭', () => {
  const controller = setup(false);
  controller.close();
  assert.equal(controller.show.value, false);
  controller.show.value = true;
  controller.onKeydown({key: 'Escape'});
  assert.equal(controller.show.value, false);
});

test('请求结束后恢复关闭能力', () => {
  const controller = setup(true);
  controller.close();
  assert.equal(controller.show.value, true);
  controller.props.busy = false;
  controller.close();
  assert.equal(controller.show.value, false);
});
