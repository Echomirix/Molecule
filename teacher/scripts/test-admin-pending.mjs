import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import ts from 'typescript';

const source = await readFile(new URL('../src/admin/Teachers.vue', import.meta.url), 'utf8');
const script = source.match(/<script[^>]*>([\s\S]*?)<\/script>/)[1].replace(/^import .*;\r?$/gm, '');
const {outputText} = ts.transpileModule(script, {compilerOptions: {target: ts.ScriptTarget.ES2022}});
const pendingSource = await readFile(new URL('../src/lib/pending.ts', import.meta.url), 'utf8');
const pendingOutput = ts.transpileModule(pendingSource.replace('export async function', 'async function'), {
  compilerOptions: {target: ts.ScriptTarget.ES2022},
}).outputText;
const runPending = new Function(`${pendingOutput}\nreturn runPending;`)();
const factory = new Function('computed', 'onMounted', 'ref', 'api', 'bindCodeQrSvg', 'copyText', 'toast', 'runPending',
  `${outputText}\nreturn {doCreate, creating, formName, showCreate, toggleDisable, toggleCurrentDisabled, openEdit, editing, current};`);

function setup(api) {
  const messages = [];
  return Object.assign(factory(fn => ({get value() { return fn(); }}), () => {}, value => ({value}), api,
    () => '', async () => true, (message, type) => messages.push({message, type}), runPending), {messages});
}

let finish;
let posts = 0;
let failPost = false;
const controller = setup((url, options = {}) => {
  if (options.method === 'POST') {
    posts++;
    if (failPost) return Promise.reject(new Error('网络暂时不可用'));
    return new Promise((resolve, reject) => { finish = {resolve, reject}; });
  }
  return Promise.resolve({items: []});
});
controller.formName.value = '测试教师';
controller.showCreate.value = true;

const first = controller.doCreate();
const duplicate = controller.doCreate();
assert.equal(posts, 1, '真实 doCreate 路径在慢请求期间只发送一次创建请求');
assert.equal(controller.creating.value, true, '真实提交路径立即设置进行状态');
finish.resolve({});
await Promise.all([first, duplicate]);
assert.equal(controller.creating.value, false, '成功后释放进行状态');

failPost = true;
await controller.doCreate();
assert.equal(controller.creating.value, false, '失败后释放进行状态');
failPost = false;
const retry = controller.doCreate();
assert.equal(posts, 3, '失败后允许再次创建');
finish.resolve({});
await retry;

const teacher = {id: 'teacher-1', name: '测试教师', disabled: false};
await controller.toggleDisable(teacher);
assert.equal(teacher.disabled, true, '禁用成功后立即更新本地状态');
assert.equal(controller.messages.at(-1).message, '已禁用', '禁用成功提示方向正确');
await controller.toggleDisable(teacher);
assert.equal(teacher.disabled, false, '启用成功后立即更新本地状态');
assert.equal(controller.messages.at(-1).message, '已启用', '启用成功提示方向正确');

controller.openEdit(teacher);
controller.editing.value = true;
controller.toggleCurrentDisabled();
assert.equal(teacher.disabled, false, '编辑提交期间停用开关不可改动目标对象');

assert.match(source, /<Modal v-model="showCreate" :busy="creating" title="新增教师">/);
assert.match(source, /:disabled="creating" class="btn btn-secondary" @click="showCreate = false">取消/);
assert.match(source, /:disabled="creating \|\| !formName\.trim\(\)" class="btn btn-primary" @click="doCreate">\s*\{\{ creating \? '创建中…' : '创建' \}\}/);
assert.match(source, /:disabled="revoking" class="btn btn-secondary" @click="showDevices = false">/);
assert.match(source, /authorizeLoadError\.value \|\| !current\.value\) return/);
assert.match(source, /await openDevices\(teacher, true\)/);
assert.match(source, /t\.disabled = !t\.disabled;\s*notify\(t\.disabled \? '已禁用' : '已启用'\);\s*await load\(\);/);
assert.match(source, /function toggleCurrentDisabled\(\) \{\s*if \(!editing\.value && current\.value\)/);
assert.match(source.replace(/\s+/g, " "), /<SwitchRoot :model-value="!current!\.disabled" :disabled="editing" aria-label="教师账号启用状态" class="account-switch" @update:model-value="toggleCurrentDisabled">/);
assert.match(source, /toast\(e\.message \?\? '加载教师列表失败', 'error'\)/);
console.log('后台真实创建流程防重复、失败重试及按钮状态回归检查通过');
