<script lang="ts" setup>
import {computed, onMounted, ref} from 'vue';
import {api} from '../lib/api';
import {getQueuePollSeconds, setQueuePollSeconds} from '../lib/prefs';
import type {TeacherInfo} from '../lib/store';
import {clearAuth, currentClassroom, setCurrentClassid, setTeacher, store} from '../lib/store';
import {toast} from '../lib/toast';
import {disconnectWs} from '../lib/ws';
import Modal from '../components/Modal.vue';
import QrScanner from '../components/QrScanner.vue';

// 名单
const students = ref<{ id: number; name: string }[]>([]);
const showImport = ref(false);
const importText = ref('');
const importPreview = ref<{ added: number; skipped: number } | null>(null);
const showAddStudent = ref(false);
const newStudentName = ref('');
const addingStudent = ref(false);
const showDeleteStudent = ref(false);
const deleteTarget = ref<{ id: number; name: string } | null>(null);
const deletingStudent = ref(false);
const importingStudents = ref(false);

// 预设
const reasonPresets = ref<string[]>([]);
const locationPresets = ref<string[]>([]);
const showAddPreset = ref(false);
const presetKind = ref<'reason' | 'location'>('reason');
const presetValue = ref('');
const addingPreset = ref(false);

const cid = computed(() => currentClassroom.value?.classid ?? '');

/** 取当前教室;没有授权教室时提示并中断(与 CallPage 的 openConfirm 写法一致) */
function requireClassroom(): string | null {
  if (cid.value) return cid.value;
  toast('尚未授权任何教室,请联系电教管理员', 'error');
  return null;
}

// ---- 扫码添加教室 ----
const showScan = ref(false);
/** 查询中(扫到内容后、确认弹窗弹出前) */
const looking = ref(false);
/** 绑定中(确认弹窗里点了确认之后) */
const binding = ref(false);
/**
 * 待确认的教室。
 * 二维码里只有编号,名称必须回服务器查 —— 教师看到名称才能确认自己扫对了,
 * 所以这里存的是查询结果,而不是直接拿二维码内容去绑定。
 */
const scanResult = ref<{ classid: string; name: string; already_bound: boolean } | null>(null);
// 弹窗显隐用独立状态,不写成 :model-value="!!scanResult" + 自定义 update handler ——
// Modal 内部在 show 变为 true 时也会 emit update,那个写法会把 scanResult 立刻清空,
// 表现为"扫到了但弹窗一闪即逝/完全不出现"。用 v-model 与页面其他弹窗保持一致。
const showConfirm = ref(false);

/** 扫到内容:先查教室信息,弹确认窗;真正绑定在 doBind 里 */
async function onScanned(text: string) {
  if (looking.value || binding.value) return;
  showScan.value = false; // 先关摄像头(释放设备),再走网络
  const classid = text.trim();
  if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(classid)) {
    toast('二维码内容不是有效的教室编号', 'error');
    return;
  }

  looking.value = true;
  try {
    const r = await api<{ classroom: { classid: string; name: string }; already_bound: boolean }>(
      `/api/classrooms/lookup?classid=${classid}`, {kind: 'teacher'},
    );
    scanResult.value = {...r.classroom, already_bound: r.already_bound};
    showConfirm.value = true;
  } catch (e: any) {
    toast(e.message ?? '识别失败', 'error');
  } finally {
    looking.value = false;
  }
}

/** 关闭确认弹窗(取消或绑定完成后) */
function closeConfirm() {
  showConfirm.value = false;
  scanResult.value = null;
}

/** 确认绑定:把教室加进自己的列表 */
async function doBind() {
  if (binding.value) return;
  const target = scanResult.value;
  if (!target) return;

  binding.value = true;
  try {
    const r = await api<{ classroom: { classid: string; name: string } }>('/api/classrooms/bind', {
      method: 'POST', body: {classid: target.classid}, kind: 'teacher',
    });
    // store 里的教室列表来自 /api/auth/me,重新拉一次它才会包含刚绑定的教室
    setTeacher(await api<TeacherInfo>('/api/auth/me', {kind: 'teacher'}));
    setCurrentClassid(r.classroom.classid); // 顺手切到刚绑定的教室
    closeConfirm();
    toast(`已绑定「${r.classroom.name || '未命名教室'}」`, 'success');
  } catch (e: any) {
    toast(e.message ?? '绑定失败', 'error');
  } finally {
    binding.value = false;
  }
}

async function loadStudents() {
  if (!cid.value) return;
  try {
    const r = await api<{
      items: { id: number; name: string }[]
    }>(`/api/students?classid=${cid.value}`, {kind: 'teacher'});
    students.value = r.items;
  } catch (e: any) {
    toast(e.message ?? '加载名单失败', 'error');
  }
}

async function loadPresets() {
  if (!cid.value) return;
  try {
    const [r, l] = await Promise.all([
      api<{
        items: { value: string }[]
      }>(`/api/presets?classid=${cid.value}&kind=reason`, {kind: 'teacher'}).then((x) => x.items.map((i) => i.value)),
      api<{
        items: { value: string }[]
      }>(`/api/presets?classid=${cid.value}&kind=location`, {kind: 'teacher'}).then((x) => x.items.map((i) => i.value)),
    ]);
    reasonPresets.value = r;
    locationPresets.value = l;
  } catch (e: any) {
    toast(e.message ?? '加载预设失败', 'error');
  }
}

onMounted(() => {
  loadStudents();
  loadPresets();
});

// 名单操作
function openAddStudent() {
  if (!requireClassroom()) return;
  newStudentName.value = '';
  showAddStudent.value = true;
}

async function addStudent() {
  if (addingStudent.value) return;
  const classid = requireClassroom();
  if (!classid) return;
  addingStudent.value = true;
  try {
    await api('/api/students', {method: 'POST', body: {classid, name: newStudentName.value}, kind: 'teacher'});
    showAddStudent.value = false;
    newStudentName.value = '';
    toast('已添加', 'success');
    loadStudents();
  } catch (e: any) {
    toast(e.message ?? '添加失败', 'error');
  } finally {
    addingStudent.value = false;
  }
}

function confirmRemove(s: { id: number; name: string }) {
  deleteTarget.value = s;
  showDeleteStudent.value = true;
}

async function doRemoveStudent() {
  if (deletingStudent.value || !deleteTarget.value) return;
  const classid = requireClassroom();
  if (!classid) return;
  deletingStudent.value = true;
  try {
    await api(`/api/students/${deleteTarget.value!.id}?classid=${classid}`, {method: 'DELETE', kind: 'teacher'});
    showDeleteStudent.value = false;
    toast('已删除', 'success');
    loadStudents();
  } catch (e: any) {
    toast(e.message ?? '删除失败', 'error');
  } finally {
    deletingStudent.value = false;
  }
}

// 批量导入
function openImport() {
  // 没有授权教室就别打开弹窗:否则填完名单、点确认才失败,提示也不明确
  if (!requireClassroom()) return;
  importPreview.value = null; // 清掉上次取消时残留的预览
  showImport.value = true;
}

function previewImport() {
  const names = importText.value.split('\n').map((s) => s.trim()).filter(Boolean);
  const existing = new Set(students.value.map((s) => s.name));
  const deduped = [...new Set(names)];
  const added = deduped.filter((n) => !existing.has(n)).length;
  const skipped = deduped.length - added;
  importPreview.value = {added, skipped};
}

async function doImport() {
  if (importingStudents.value) return;
  const classid = requireClassroom();
  if (!classid) return;
  importingStudents.value = true;
  try {
    const names = importText.value.split('\n').map((s) => s.trim()).filter(Boolean);
    const r = await api<{ added: number; skipped: number }>('/api/students/batch-import', {
      method: 'POST', body: {classid, names}, kind: 'teacher',
    });
    toast(`新增 ${r.added} 人,跳过 ${r.skipped} 个重复`, 'success');
    showImport.value = false;
    importText.value = '';
    importPreview.value = null;
    loadStudents();
  } catch (e: any) {
    toast(e.message ?? '导入失败', 'error');
  } finally {
    importingStudents.value = false;
  }
}

// 预设操作
function openAddPreset(kind: 'reason' | 'location') {
  if (!requireClassroom()) return;
  presetKind.value = kind;
  presetValue.value = '';
  showAddPreset.value = true;
}

async function addPreset() {
  if (addingPreset.value) return;
  const classid = requireClassroom();
  if (!classid) return;
  addingPreset.value = true;
  try {
    await api('/api/presets', {
      method: 'POST',
      body: {classid, kind: presetKind.value, value: presetValue.value},
      kind: 'teacher'
    });
    showAddPreset.value = false;
    presetValue.value = '';
    toast('已添加预设', 'success');
    loadPresets();
  } catch (e: any) {
    toast(e.message ?? '添加失败', 'error');
  } finally {
    addingPreset.value = false;
  }
}

// 队列刷新间隔(秒)。存在浏览器本地,队列页下次进入时按新值轮询。
const pollSeconds = ref(getQueuePollSeconds());
const loggingOut = ref(false);

function savePoll() {
  const n = Number(pollSeconds.value);
  if (!Number.isFinite(n) || n <= 0) {
    pollSeconds.value = getQueuePollSeconds();
    toast('刷新间隔需要是大于 0 的数字', 'error');
    return;
  }
  const ms = setQueuePollSeconds(n);
  pollSeconds.value = Math.round(ms / 1000); // 回填钳制后的值(如超出范围)
  toast(`队列刷新间隔已设为 ${pollSeconds.value} 秒`, 'success');
}

// 退出(取消本机绑定)
function logout() {
  if (loggingOut.value) return;
  loggingOut.value = true;
  // 先把吊销请求发出去(token 此刻还在,api 会在返回 Promise 前同步发起 fetch),
  // 再立刻清理本地状态并跳转 —— 退出是本地行为,不能由网络决定。
  // 原实现把 clearAuth/reload 放在 await 之后:网络慢或服务器不可达时会一直
  // 停在设置页、没有任何反馈,看起来就是"点了没反应"。
  api('/api/auth/session', {method: 'DELETE', kind: 'teacher', keepalive: true})
    .catch(() => { /* 吊销失败不影响本地退出 */
    });
  disconnectWs();
  clearAuth();
  location.reload();
}
</script>

<template>
  <div class="settings-page">
    <div class="page-head">
      <h1 class="title">设置</h1>
    </div>

    <!-- 身份 -->
    <div class="section-label">身份</div>
    <div class="group" style="margin: 0 16px">
      <div class="row">
        <div class="avatar">{{ store.teacher?.teacher_name?.slice(0, 1) }}</div>
        <div>
          <div class="row-title">{{ store.teacher?.teacher_name }}</div>
          <div class="caption">教师</div>
        </div>
      </div>
    </div>

    <!-- 授权教室 -->
    <div class="section-label">授权教室</div>
    <div class="group" style="margin: 0 16px">
      <div v-if="!store.teacher?.classrooms?.length" class="row">
        <i class="fa-solid fa-circle-exclamation" style="color: #ff9500"/>
        <span style="color: var(--text-secondary)">尚未授权任何教室,请联系电教管理员</span>
      </div>
      <label v-for="c in store.teacher?.classrooms" :key="c.classid" class="row" style="cursor: pointer">
        <i class="fa-solid fa-chalkboard" style="color: var(--text-tertiary)"/>
        <div>
          <div class="row-title">{{ c.name || '未命名教室' }}</div>
          <div class="caption classid">{{ c.classid }}</div>
        </div>
        <span :class="{ on: c.classid === currentClassroom?.classid }" class="dot" style="margin-left: auto"/>
      </label>
      <!-- 扫教室端设置页的二维码即可绑定:省去管理员在后台逐个勾选 -->
      <button class="row" :disabled="looking || binding" @click="showScan = true">
        <i class="fa-solid fa-qrcode" style="color: var(--blue)"/>
        <span style="color: var(--blue)">
          {{ looking ? '正在识别…' : '添加教室(扫教室端二维码)' }}
        </span>
      </button>
    </div>

    <QrScanner v-if="showScan" @detected="onScanned" @close="showScan = false"/>

    <!-- 二级确认:二维码里只有编号,名称是刚查出来的,让教师核对后再绑定 -->
    <Modal v-model="showConfirm" :busy="binding" title="确认添加教室">
      <div v-if="scanResult" style="text-align: center; padding: 4px 0 8px">
        <i class="fa-solid fa-chalkboard" style="color: var(--blue); font-size: 30px"/>
        <div style="font-size: 17px; font-weight: 600; margin: 12px 0 8px">
          {{ scanResult.name || '未命名教室' }}
        </div>
        <div class="caption classid" style="justify-content: center">{{ scanResult.classid }}</div>
        <p v-if="scanResult.already_bound" class="caption" style="margin-top: 12px; color: #ff9500">
          该教室已在你的列表中,重复绑定不会有变化
        </p>
      </div>
      <template #footer>
        <button :disabled="binding" class="btn btn-secondary" @click="closeConfirm">取消</button>
        <button :disabled="binding" class="btn btn-primary" @click="doBind">
          {{ binding ? '绑定中…' : '确认绑定' }}
        </button>
      </template>
    </Modal>

    <!-- 学生名单 -->
    <div class="section-label">学生名单 · {{ students.length }} 人</div>
    <div class="group" style="margin: 0 16px">
      <button class="row" @click="openImport">
        <i class="fa-solid fa-file-import" style="color: var(--blue)"/>
        <span style="color: var(--blue)">批量导入名单</span>
      </button>
      <button class="row" @click="openAddStudent">
        <i class="fa-solid fa-plus" style="color: var(--blue)"/>
        <span style="color: var(--blue)">添加学生</span>
      </button>
    </div>
    <div v-if="students.length > 0" class="student-chips">
      <span v-for="s in students" :key="s.id" class="chip" @click="confirmRemove(s)">
        {{ s.name }}
        <i class="fa-solid fa-xmark chip-x"/>
      </span>
    </div>

    <!-- 预设 -->
    <div class="section-label">预设选项</div>
    <div class="group" style="margin: 0 16px">
      <button class="row" @click="openAddPreset('reason')">
        <i class="fa-solid fa-plus" style="color: var(--blue)"/>
        <span style="color: var(--blue)">添加原因预设</span>
      </button>
      <button class="row" @click="openAddPreset('location')">
        <i class="fa-solid fa-plus" style="color: var(--blue)"/>
        <span style="color: var(--blue)">添加地点预设</span>
      </button>
    </div>
    <div v-if="reasonPresets.length || locationPresets.length" class="preset-area">
      <div v-if="reasonPresets.length" class="preset-line caption">原因:{{ reasonPresets.join('、') }}</div>
      <div v-if="locationPresets.length" class="preset-line caption">地点:{{ locationPresets.join('、') }}</div>
    </div>

    <!-- 队列刷新 -->
    <div class="section-label">队列刷新</div>
    <div class="group" style="margin: 0 16px">
      <div class="row">
        <i class="fa-solid fa-rotate" style="color: var(--blue)"/>
        <div style="flex: 1">
          <div class="row-title">刷新间隔</div>
          <div class="caption">秒(1-120)。队列页的兜底轮询,实时更新仍走推送</div>
        </div>
        <input v-model.number="pollSeconds" class="field poll-input" max="120" min="1"
               type="number" @change="savePoll"/>
      </div>
    </div>

    <!-- 退出 -->
    <div class="section-label"></div>
    <div class="group" style="margin: 0 16px">
      <button :disabled="loggingOut" class="row" @click="logout">
        <i class="fa-solid fa-arrow-right-from-bracket" style="color: var(--red)"/>
        <span style="color: var(--red)">{{ loggingOut ? '正在退出…' : '退出登录' }}</span>
      </button>
    </div>

    <div class="about-row">
      <img src="/settings-anon.png" alt="" aria-hidden="true"/>
      <div>
        <div class="about-name">Molecule</div>
        <div class="about-caption">教室呼叫系统</div>
      </div>
    </div>

    <!-- 批量导入弹窗 -->
    <Modal v-model="showImport" :busy="importingStudents" title="批量导入名单">
      <p class="caption" style="margin-bottom: 12px">每行一个姓名,自动去重</p>
      <textarea v-model="importText" :disabled="importingStudents" class="field import-area" placeholder="张三&#10;李四&#10;王五" rows="8"/>
      <div v-if="importPreview" class="preview">
        将新增 <b>{{ importPreview.added }}</b> 人,跳过 <b>{{ importPreview.skipped }}</b> 个重复
      </div>
      <template #footer>
        <button :disabled="importingStudents" class="btn btn-secondary" @click="showImport = false">取消</button>
        <button v-if="!importPreview" :disabled="importingStudents || !importText.trim()" class="btn btn-primary" @click="previewImport">
          预览
        </button>
        <button v-else :disabled="importingStudents" class="btn btn-primary" @click="doImport">
          {{ importingStudents ? '导入中…' : '确认导入' }}
        </button>
      </template>
    </Modal>

    <!-- 添加学生 -->
    <Modal v-model="showAddStudent" :busy="addingStudent" title="添加学生">
      <input v-model="newStudentName" :disabled="addingStudent" class="field" placeholder="学生姓名"/>
      <template #footer>
        <button :disabled="addingStudent" class="btn btn-secondary" @click="showAddStudent = false">取消</button>
        <button :disabled="addingStudent || !newStudentName.trim()" class="btn btn-primary" @click="addStudent">
          {{ addingStudent ? '添加中…' : '添加' }}
        </button>
      </template>
    </Modal>

    <!-- 添加预设 -->
    <Modal v-model="showAddPreset" :busy="addingPreset" :title="presetKind === 'reason' ? '添加原因预设' : '添加地点预设'">
      <input v-model="presetValue" :disabled="addingPreset" :placeholder="presetKind === 'reason' ? '如:订正作业' : '如:教务处'" class="field"/>
      <template #footer>
        <button :disabled="addingPreset" class="btn btn-secondary" @click="showAddPreset = false">取消</button>
        <button :disabled="addingPreset || !presetValue.trim()" class="btn btn-primary" @click="addPreset">
          {{ addingPreset ? '添加中…' : '添加' }}
        </button>
      </template>
    </Modal>

    <!-- 删除学生确认 -->
    <Modal v-model="showDeleteStudent" :busy="deletingStudent" title="删除学生">
      <p style="color: var(--text-secondary)">确定从名单删除「{{ deleteTarget?.name }}」吗?</p>
      <template #footer>
        <button :disabled="deletingStudent" class="btn btn-secondary" @click="showDeleteStudent = false">取消</button>
        <button :disabled="deletingStudent" class="btn btn-danger" @click="doRemoveStudent">
          {{ deletingStudent ? '删除中…' : '删除' }}
        </button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.settings-page {
  padding-bottom: 24px;
}

.page-head {
  padding: 20px 16px 8px;
}

.row-title {
  font-weight: 500;
}

.classid {
  font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
  font-size: 11px;
  word-break: break-all;
}

.avatar {
  width: 48px;
  height: 48px;
  border-radius: 50%;
  background: var(--fill);
  color: var(--blue);
  font-size: 20px;
  font-weight: 600;
  display: flex;
  align-items: center;
  justify-content: center;
}

.dot {
  width: 12px;
  height: 12px;
  border-radius: 50%;
  background: var(--gray-4);
}

.dot.on {
  background: var(--blue);
}

.student-chips {
  padding: 12px 16px;
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.chip {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 6px 14px;
  border-radius: 999px;
  background: var(--bg-elevated);
  font-size: 14px;
  color: var(--text-primary);
  cursor: pointer;
}

.chip-x {
  color: var(--text-tertiary);
  font-size: 12px;
}

.chip:active {
  transform: scale(0.95);
}

.preset-area {
  padding: 12px 16px;
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.import-area {
  resize: vertical;
}

.preview {
  margin-top: 12px;
  font-size: 14px;
  color: var(--text-secondary);
}

.about-row {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 12px;
  margin-top: 24px;
  color: var(--text-tertiary);
}

.about-row img {
  width: 40px;
  height: 40px;
  object-fit: contain;
}

.about-name {
  font-size: 14px;
}

.about-caption {
  font-size: 12px;
}
.poll-input {
  width: 76px;
  text-align: center;
}
</style>
