import {readFileSync} from 'node:fs';
import {test} from 'node:test';
import assert from 'node:assert/strict';
import ts from 'typescript';

const source = readFileSync(new URL('../src/pages/SettingsPage.vue', import.meta.url), 'utf8');
const script = source.match(/<script[^>]*>([\s\S]*?)<\/script>/)[1].replace(/^import .*;\r?$/gm, '');
const {outputText} = ts.transpileModule(script, {compilerOptions: {target: ts.ScriptTarget.ES2022}});
const factory = new Function(
  'defineEmits',
  'computed', 'watch', 'ref', 'api', 'getQueuePollSeconds', 'setQueuePollSeconds',
  'clearAuth', 'currentClassroom', 'setCurrentClassid', 'setTeacher', 'store', 'toast', 'disconnectWs',
  `${outputText}\nreturn {addStudent, addingStudent, newStudentName, showAddStudent, doImport, importingStudents, importText, doRemoveStudent, deletingStudent, deleteTarget, addPreset, addingPreset, presetValue, presetKind};`,
);

function setup(api) {
  const classroom = {value: {classid: 'room-1'}};
  const store = {teacher: {classrooms: []}};
  return factory(
    () => () => {},
    fn => ({get value() { return fn(); }}), () => {}, value => ({value}), api,
    () => 5, () => 5000, () => {}, classroom, () => {}, () => {}, store, () => {}, () => {},
  );
}

test('添加学生的慢请求期间阻止并发提交，结束后允许重试', async () => {
  let finish;
  let posts = 0;
  const controller = setup((url, options = {}) => {
    if (options.method === 'POST') {
      posts++;
      return new Promise((resolve, reject) => { finish = {resolve, reject}; });
    }
    return Promise.resolve({items: []});
  });
  controller.newStudentName.value = '小明';
  controller.showAddStudent.value = true;

  const first = controller.addStudent();
  const second = controller.addStudent();
  assert.equal(posts, 1);
  assert.equal(controller.addingStudent.value, true);
  finish.reject(new Error('网络暂时不可用'));
  await Promise.all([first, second]);
  assert.equal(controller.addingStudent.value, false);

  const retry = controller.addStudent();
  assert.equal(posts, 2);
  finish.resolve({});
  await retry;
  assert.equal(controller.addingStudent.value, false);
});

test('添加学生按钮显示进行状态并在请求中禁用，同时锁定弹窗关闭', () => {
  assert.match(source, /:busy="addingStudent" title="添加学生"/);
  assert.match(source, /:disabled="addingStudent \|\| !newStudentName\.trim\(\)"[^>]*@click="addStudent"/);
  assert.match(source, /\{\{ addingStudent \? '添加中…' : '添加' \}\}/);
});

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((done, fail) => { resolve = done; reject = fail; });
  return {promise, resolve, reject};
}

function writeHarness(operation, setupForm) {
  const writes = [];
  let pending;
  const controller = setup((url, options = {}) => {
    if (options.method === 'POST' || options.method === 'DELETE') {
      writes.push({url, options});
      pending = deferred();
      return pending.promise;
    }
    return Promise.resolve({items: []});
  });
  setupForm(controller);
  return {controller, writes, run: () => controller[operation](), get pending() { return pending; }};
}

test('批量导入、添加预设和删除学生在慢请求期间均阻止重入，失败后可重试', async () => {
  const cases = [
    {operation: 'doImport', state: 'importingStudents', setup: c => { c.importText.value = '小红\n小蓝'; }},
    {operation: 'addPreset', state: 'addingPreset', setup: c => { c.presetValue.value = '订正作业'; }},
    {operation: 'doRemoveStudent', state: 'deletingStudent', setup: c => { c.deleteTarget.value = {id: 8, name: '小明'}; }},
  ];
  for (const item of cases) {
    const harness = writeHarness(item.operation, item.setup);
    const first = harness.run();
    const duplicate = harness.run();
    assert.equal(harness.writes.length, 1, `${item.operation} 重入时只发送一次`);
    assert.equal(harness.controller[item.state].value, true);
    harness.pending.reject(new Error('网络暂时不可用'));
    await Promise.all([first, duplicate]);
    assert.equal(harness.controller[item.state].value, false);
    const retry = harness.run();
    assert.equal(harness.writes.length, 2, `${item.operation} 失败后允许重试`);
    harness.pending.resolve({added: 2, skipped: 0});
    await retry;
    assert.equal(harness.controller[item.state].value, false);
  }
});

test('设置表单字段在对应提交期间禁用', () => {
  assert.match(source, /:disabled="importingStudents"\s+class="field import-area"/);
  assert.match(source, /:disabled="addingStudent" class="field" placeholder="学生姓名"/);
  assert.match(source, /:disabled="addingPreset"\s+:placeholder=/);
});

function controllerFromPage(path, bindings, returned) {
  const component = readFileSync(new URL(path, import.meta.url), 'utf8');
  const pageScript = component.match(/<script[^>]*>([\s\S]*?)<\/script>/)[1].replace(/^import .*;\r?$/gm, '');
  const {outputText: js} = ts.transpileModule(pageScript, {compilerOptions: {target: ts.ScriptTarget.ES2022}});
  return new Function(...Object.keys(bindings), `${js}\nreturn ${returned};`)(...Object.values(bindings));
}

test('队列撤销需确认，过时的确认无效，提交后锁定到刷新完成', async () => {
  let deleteCount = 0;
  let refreshStarted;
  const refreshing = deferred();
  const refreshSignal = new Promise(resolve => { refreshStarted = resolve; });
  const classroom = {value: {classid: 'room-1'}};
  const c = {id: 'call-1', playback_revision: 0, teacher_id: 'teacher-1'};
  const controller = controllerFromPage('../src/pages/QueuePage.vue', {
    onBeforeUnmount: () => {}, onMounted: () => {}, ref: value => ({value}), watch: () => {},
    api: (url, options = {}) => {
      if (options.method === 'DELETE') { deleteCount++; return Promise.resolve({}); }
      if (url.includes('/queue?')) { refreshStarted(); return refreshing.promise; }
      return Promise.resolve(null);
    }, getQueuePollMs: () => 1000, currentClassroom: classroom,
    store: {teacher: {teacher_id: 'teacher-1'}}, toast: () => {}, connectWs: () => {}, disconnectWs: () => {},
    onWsMessage: () => () => {}, lastSeenText: () => '', playbackStatusText: () => '',
  }, '{cancelTarget, confirmCancel, cancelling, items}');

  controller.items.value = [c];
  controller.cancelTarget.value = {...c, playback_revision: -1};
  await controller.confirmCancel();
  assert.equal(controller.cancelTarget.value, null);
  controller.cancelTarget.value = c;
  assert.equal(deleteCount, 0);
  const first = controller.confirmCancel();
  const duplicate = controller.confirmCancel();
  assert.equal(deleteCount, 1);
  await refreshSignal;
  assert.equal(controller.cancelling.value.has(c.id), true);
  assert.equal(controller.cancelTarget.value, null);
  await controller.confirmCancel();
  assert.equal(deleteCount, 1);
  refreshing.resolve({items: [], classroom_status: {online: true}});
  await Promise.all([first, duplicate]);
  assert.equal(controller.cancelling.value.has(c.id), false);
});

test('撤销成功但队列刷新失败时，已撤销条目仍从列表移除', async () => {
  const classroom = {value: {classid: 'room-1'}};
  const c = {id: 'call-2', playback_revision: 0, teacher_id: 'teacher-1'};
  let queueLoads = 0;
  const controller = controllerFromPage('../src/pages/QueuePage.vue', {
    onBeforeUnmount: () => {}, onMounted: () => {}, ref: value => ({value}), watch: () => {},
    api: (url, options = {}) => {
      if (options.method === 'DELETE') return Promise.resolve({});
      if (url.includes('/queue?')) { queueLoads++; return Promise.reject(new Error('503')); }
      return Promise.resolve(null);
    }, getQueuePollMs: () => 1000, currentClassroom: classroom,
    store: {teacher: {teacher_id: 'teacher-1'}}, toast: () => {}, connectWs: () => {}, disconnectWs: () => {},
    onWsMessage: () => () => {}, lastSeenText: () => '', playbackStatusText: () => '',
  }, '{cancel, cancelling, items}');
  controller.items.value = [c];
  await controller.cancel(c);
  assert.equal(queueLoads, 1);
  assert.equal(controller.items.value.some(item => item.id === c.id), false);
  assert.equal(controller.cancelling.value.has(c.id), false);
});

test('旧版本的迟到轮询隐藏，同一呼叫重播的新版本仍可显示和撤销', async () => {
  const classroom = {value: {classid: 'room-1'}};
  const oldCall = {id: 'call-reused', playback_revision: 0, teacher_id: 'teacher-1'};
  const replayedCall = {...oldCall, playback_revision: 1};
  const queueResponses = [
    [oldCall],
    [oldCall, replayedCall],
    [replayedCall],
  ];
  let deleteCount = 0;
  const controller = controllerFromPage('../src/pages/QueuePage.vue', {
    onBeforeUnmount: () => {}, onMounted: () => {}, ref: value => ({value}), watch: () => {},
    api: (url, options = {}) => {
      if (options.method === 'DELETE') { deleteCount++; return Promise.resolve({}); }
      if (url.includes('/queue?')) return Promise.resolve({items: queueResponses.shift() ?? [], classroom_status: {online: true}});
      return Promise.resolve(null);
    }, getQueuePollMs: () => 1000, currentClassroom: classroom,
    store: {teacher: {teacher_id: 'teacher-1'}}, toast: () => {}, connectWs: () => {}, disconnectWs: () => {},
    onWsMessage: () => () => {}, lastSeenText: () => '', playbackStatusText: () => '',
  }, '{cancel, items, load}');

  controller.items.value = [oldCall];
  await controller.cancel(oldCall);
  assert.equal(deleteCount, 1);
  assert.deepEqual(controller.items.value, []);

  await controller.load();
  assert.deepEqual(controller.items.value.map(item => item.playback_revision), [1]);
  await controller.cancel(oldCall);
  assert.equal(deleteCount, 1, '已取消的旧版本不会再次发送 DELETE');

  await controller.cancel(replayedCall);
  assert.equal(deleteCount, 2, '更高 revision 的重播仍允许撤销');
  assert.deepEqual(controller.items.value, []);
});

test('队列与播放器状态由单个请求返回，并发刷新最多补发一次', async () => {
  const classroom = {value: {classid: 'room-1'}};
  const queuePage = readFileSync(new URL('../src/pages/QueuePage.vue', import.meta.url), 'utf8');
  const first = deferred();
  let queueRequests = 0;
  let connections = 0;
  const controller = controllerFromPage('../src/pages/QueuePage.vue', {
    onBeforeUnmount: () => {}, onMounted: () => {}, ref: value => ({value}), watch: () => {},
    api: (url) => {
      queueRequests++;
      return queueRequests === 1 ? first.promise : Promise.resolve({items: [], websocket: true, classroom_status: {online: false, reason: 'offline'}});
    }, getQueuePollMs: () => 1000, currentClassroom: classroom,
    store: {teacher: {teacher_id: 'teacher-1'}}, toast: () => {}, document: {hidden: false},
    connectWs: () => { connections++; }, disconnectWs: () => {},
    onWsMessage: () => () => {}, lastSeenText: () => '', playbackStatusText: () => '',
  }, '{load, playbackStatus}');
  const initial = controller.load(true);
  const duplicate = controller.load(false);
  const skippedPoll = controller.load(true);
  assert.equal(queueRequests, 1, '并发轮询不堆叠请求');
  first.resolve({items: [], classroom_status: {online: true, reason: 'idle'}});
  await Promise.all([initial, duplicate, skippedPoll]);
  assert.equal(queueRequests, 2, '请求期间收到多次刷新只补发一次');
  assert.equal(connections, 1, '仅明确支持推送的响应触发连接');
  assert.equal(controller.playbackStatus.value.online, false, '使用补发请求中的合并状态');
  assert.match(queuePage, /classroom_status:\s*ClassroomPlaybackStatus/);
  assert.doesNotMatch(queuePage, /api<ClassroomPlaybackStatus>\([^\n]*\/status/);
});

test('历史重复播报慢请求期间只发送一次，失败后恢复重试', async () => {
  let posts = 0;
  let pending;
  const classroom = {value: {classid: 'room-1', name: '一班'}};
  const controller = controllerFromPage('../src/pages/HistoryPage.vue', {
    onBeforeUnmount: () => {}, onMounted: () => {}, ref: value => ({value}), watch: () => {},
    api: (url, options = {}) => {
      if (options.method === 'POST') { posts++; pending = deferred(); return pending.promise; }
      return Promise.resolve({items: [], total: 0});
    }, currentClassroom: classroom, toast: () => {}, Modal: {},
  }, '{doRepeat, repeating, repeatTarget, showRepeat}');
  controller.repeatTarget.value = {id: 'call-1', kind: 'call', student_name: '小明'};
  controller.showRepeat.value = true;
  const first = controller.doRepeat();
  await controller.doRepeat();
  assert.equal(posts, 1);
  assert.equal(controller.repeating.value, true);
  pending.reject(new Error('网络暂时不可用'));
  await first;
  assert.equal(controller.repeating.value, false);
  const retry = controller.doRepeat();
  assert.equal(posts, 2);
  pending.resolve({classroom_online: true});
  await retry;
  assert.equal(controller.repeating.value, false);
});

test('呼叫确认慢请求期间只发送一次，失败后恢复重试', async () => {
  let posts = 0;
  let pending;
  const bodies = [];
  const classroom = {value: {classid: 'room-1'}};
  const controller = controllerFromPage('../src/pages/CallPage.vue', {
    computed: fn => ({get value() { return fn(); }}), onMounted: () => {}, ref: value => ({value}), watch: () => {},
    api: (url, options = {}) => { posts++; bodies.push(options.body); pending = deferred(); return pending.promise; },
    currentClassroom: classroom, setCurrentClassid: () => {}, store: {teacher: {teacher_name: '老师', classrooms: []}},
    toast: () => {}, Modal: {}, PickerField: {},
  }, '{doCall, submitting, mode, studentName, noticeContent, dismissDelaySec}');
  controller.studentName.value = '小明';
  controller.noticeContent.value = '请课间到办公室';
  const first = controller.doCall();
  await controller.doCall();
  assert.equal(posts, 1);
  assert.equal(controller.submitting.value, true);
  assert.equal(bodies[0].dismiss_delay_sec, 3, '默认停留时间一并提交');
  pending.reject(new Error('网络暂时不可用'));
  await first;
  assert.equal(controller.submitting.value, false);
  const retry = controller.doCall();
  assert.equal(posts, 2);
  pending.resolve({classroom_online: true});
  await retry;
  assert.equal(controller.submitting.value, false);
});

test('呼叫和通知都发送播完后停留秒数，支持 0 和 300 秒边界', async () => {
  const bodies = [];
  const controller = controllerFromPage('../src/pages/CallPage.vue', {
    computed: fn => ({get value() { return fn(); }}), onMounted: () => {}, ref: value => ({value}), watch: () => {},
    api: async (_url, options = {}) => { bodies.push(options.body); return {classroom_online: true}; },
    currentClassroom: {value: {classid: 'room-1'}}, setCurrentClassid: () => {},
    store: {teacher: {teacher_name: '老师', classrooms: []}}, toast: () => {}, Modal: {}, PickerField: {},
  }, '{doCall, mode, studentName, noticeContent, dismissDelaySec}');

  for (const mode of ['call', 'notice']) {
    controller.mode.value = mode;
    controller.dismissDelaySec.value = 0;
    await controller.doCall();
    controller.dismissDelaySec.value = 300;
    await controller.doCall();
  }
  assert.deepEqual(bodies.map(body => body.dismiss_delay_sec), [0, 300, 0, 300]);
  assert.deepEqual(bodies.map(body => body.kind), ['call', 'call', 'notice', 'notice']);
});

test('停留时间超出范围、含小数或为空时拒绝发送', async () => {
  let posts = 0;
  const messages = [];
  const controller = controllerFromPage('../src/pages/CallPage.vue', {
    computed: fn => ({get value() { return fn(); }}), onMounted: () => {}, ref: value => ({value}), watch: () => {},
    api: async () => { posts++; return {classroom_online: true}; },
    currentClassroom: {value: {classid: 'room-1'}}, setCurrentClassid: () => {},
    store: {teacher: {teacher_name: '老师', classrooms: []}}, toast: (message) => messages.push(message), Modal: {}, PickerField: {},
  }, '{doCall, dismissDelaySec}');

  for (const value of [-1, 301, 1.5, Number.NaN, '']) {
    controller.dismissDelaySec.value = value;
    await controller.doCall();
  }
  assert.equal(posts, 0);
  assert.equal(messages.length, 5);
});

test('停留时间控件提交期间禁用，确认窗展示当前值和范围说明', () => {
  const component = readFileSync(new URL('../src/pages/CallPage.vue', import.meta.url), 'utf8');
  assert.match(component, /v-model\.number="dismissDelaySec"/);
  assert.match(component, /:disabled="submitting"\s+class="delay-input"\s+max="300"\s+min="0"\s+step="1"/);
  assert.equal((component.match(/<span>\{\{ dismissDelaySec \}\} 秒<\/span>/g) ?? []).length, 2);
  assert.match(component, /语音播完后开始计时/);
});
