<script lang="ts" setup>
import {computed, watch, ref} from 'vue';
import {api} from '../lib/api';
import {getQueuePollSeconds, setQueuePollSeconds} from '../lib/prefs';
import type {TeacherInfo} from '../lib/store';
import {clearAuth, currentClassroom, setCurrentClassid, setTeacher, store} from '../lib/store';
import {toast} from '../lib/toast';
import {disconnectWs} from '../lib/ws';
import Modal from '../components/Modal.vue';
import QrScanner from '../components/QrScanner.vue';
import {ArrowRight, Building2, Check, Clock3, FileUp, LogOut, Plus, QrCode, Settings2, Trash2, UserRound, Users} from '@lucide/vue';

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

const emit = defineEmits<{ 'open-call': [classid: string] }>();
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
  const target = cid.value;
  if (!target) return;
  try {
    const r = await api<{
      items: { id: number; name: string }[]
    }>(`/api/students?classid=${cid.value}`, {kind: 'teacher'});
    if (target !== cid.value) return;
    students.value = r.items;
  } catch (e: any) {
    toast(e.message ?? '加载名单失败', 'error');
  }
}

async function loadPresets() {
  const target = cid.value;
  if (!target) return;
  try {
    const [r, l] = await Promise.all([
      api<{
        items: { value: string }[]
      }>(`/api/presets?classid=${cid.value}&kind=reason`, {kind: 'teacher'}).then((x) => x.items.map((i) => i.value)),
      api<{
        items: { value: string }[]
      }>(`/api/presets?classid=${cid.value}&kind=location`, {kind: 'teacher'}).then((x) => x.items.map((i) => i.value)),
    ]);
    if (target !== cid.value) return;
    reasonPresets.value = r;
    locationPresets.value = l;
  } catch (e: any) {
    toast(e.message ?? '加载预设失败', 'error');
  }
}

watch(cid, () => {
  students.value = [];
  reasonPresets.value = [];
  locationPresets.value = [];
  importPreview.value = null;
  importText.value = '';
  loadStudents();
  loadPresets();
}, {immediate: true});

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
    <section class="settings-card identity-card">
      <div class="identity-mark">{{ (store.teacher?.teacher_name || '师').slice(0, 1) }}</div>
      <div class="identity-copy">
        <span class="eyebrow">教师账号</span>
        <strong>{{ store.teacher?.teacher_name || '教师' }}</strong>
        <span>{{ store.teacher?.classrooms.length || 0 }} 间已授权教室</span>
      </div>
      <UserRound :size="19" class="identity-icon" />
    </section>

    <div class="settings-grid">
      <div class="settings-stack">
        <section class="settings-card rooms-card">
          <header class="section-head">
            <span class="section-icon"><Building2 :size="18" /></span>
            <div>
              <h2>授权教室</h2>
              <p>点击教室切换，点击箭头前往呼叫页</p>
            </div>
            <span class="section-count">{{ store.teacher?.classrooms.length || 0 }}</span>
          </header>
          <div v-if="!store.teacher?.classrooms?.length" class="settings-empty">
            <Building2 :size="19" />
            <span>尚未授权任何教室</span>
          </div>
          <div
            v-for="c in store.teacher?.classrooms"
            :key="c.classid"
            :class="['room-option', { selected: c.classid === currentClassroom?.classid }]">
            <button
              class="room-select"
              :aria-pressed="c.classid === currentClassroom?.classid"
              @click="setCurrentClassid(c.classid)">
              <span class="room-check"><Check v-if="c.classid === currentClassroom?.classid" :size="14" /></span>
              <span class="room-option-copy">
                <strong>{{ c.name || '未命名教室' }}</strong>
                <small>{{ c.classid }}</small>
              </span>
            </button>
            <button
              class="room-arrow"
              :aria-label="`前往${c.name || c.classid}的呼叫页`"
              @click="emit('open-call', c.classid)">
              <ArrowRight :size="17" />
            </button>
          </div>
          <button class="settings-action" :disabled="looking || binding" @click="showScan = true">
            <QrCode :size="17" />
            <span>{{ looking ? '正在识别…' : '扫描二维码添加教室' }}</span>
            <ArrowRight :size="15" class="action-arrow" />
          </button>
        </section>

        <section class="settings-card refresh-card">
          <header class="section-head">
            <span class="section-icon"><Clock3 :size="18" /></span>
            <div>
              <h2>队列刷新</h2>
              <p>网络推送中断时的自动同步频率</p>
            </div>
          </header>
          <div class="refresh-setting">
            <span>刷新间隔</span>
            <div class="refresh-input">
              <input
                aria-label="队列刷新间隔（秒）"
                v-model.number="pollSeconds"
                class="field"
                max="120"
                min="1"
                type="number"
                @change="savePoll" />
              <span>秒</span>
            </div>
          </div>
          <p class="setting-note">范围 1–120 秒，保存在此浏览器中。</p>
        </section>
      </div>
      <div class="settings-stack">
        <section class="settings-card roster-card">
          <header class="section-head">
            <span class="section-icon green"><Users :size="18" /></span>
            <div>
              <h2>学生名单</h2>
              <p>当前教室 · {{ students.length }} 位学生</p>
            </div>
          </header>
          <div class="action-pair">
            <button class="secondary-action" @click="openImport">
              <FileUp :size="16" />
              批量导入
            </button>
            <button class="secondary-action" @click="openAddStudent">
              <Plus :size="16" />
              添加学生
            </button>
          </div>
          <div v-if="students.length" class="student-list">
            <button
              v-for="s in students"
              :key="s.id"
              class="student-chip"
              :aria-label="`删除学生 ${s.name}`"
              @click="confirmRemove(s)">
              {{ s.name }}
              <Trash2 :size="13" />
            </button>
          </div>
          <div v-else class="settings-empty compact"><span>名单为空，添加或导入学生后即可快速呼叫。</span></div>
        </section>

        <section class="settings-card presets-card">
          <header class="section-head">
            <span class="section-icon violet"><Settings2 :size="18" /></span>
            <div>
              <h2>呼叫预设</h2>
              <p>常用地点和呼叫原因</p>
            </div>
          </header>
          <div class="preset-group">
            <div class="preset-heading">
              <span>地点</span>
              <button class="text-action" @click="openAddPreset('location')">
                <Plus :size="15" />
                添加
              </button>
            </div>
            <div class="preset-values">
              <span v-for="value in locationPresets" :key="value">{{ value }}</span>
              <small v-if="!locationPresets.length">暂无地点预设</small>
            </div>
          </div>
          <div class="preset-group">
            <div class="preset-heading">
              <span>原因</span>
              <button class="text-action" @click="openAddPreset('reason')">
                <Plus :size="15" />
                添加
              </button>
            </div>
            <div class="preset-values">
              <span v-for="value in reasonPresets" :key="value">{{ value }}</span>
              <small v-if="!reasonPresets.length">暂无原因预设</small>
            </div>
          </div>
        </section>

        <button :disabled="loggingOut" class="logout-action" @click="logout">
          <LogOut :size="17" />
          <span>{{ loggingOut ? '正在退出…' : '退出教师账号' }}</span>
        </button>
        <div class="about-row">
          <img src="/settings-anon.png" alt="" aria-hidden="true" />
          <div>
            <div class="about-name">Molecule</div>
            <div class="about-caption">教室呼叫系统</div>
          </div>
        </div>
      </div>
    </div>

    <QrScanner v-if="showScan" @detected="onScanned" @close="showScan = false" />

    <!-- 二级确认:二维码里只有编号,名称是刚查出来的,让教师核对后再绑定 -->
    <Modal v-model="showConfirm" :busy="binding" title="确认添加教室">
      <div v-if="scanResult" style="text-align: center; padding: 4px 0 8px">
        <Building2 :size="30" class="bind-classroom-icon" />
        <div style="font-size: 1.0625rem; font-weight: 600; margin: 12px 0 8px">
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

    <!-- 批量导入弹窗 -->
    <Modal v-model="showImport" :busy="importingStudents" title="批量导入名单">
      <p class="caption" style="margin-bottom: 12px">每行一个姓名,自动去重</p>
      <textarea
        v-model="importText"
        @input="importPreview = null"
        :disabled="importingStudents"
        class="field import-area"
        placeholder="张三&#10;李四&#10;王五"
        rows="8" />
      <div v-if="importPreview" class="preview">
        将新增
        <b>{{ importPreview.added }}</b>
        人,跳过
        <b>{{ importPreview.skipped }}</b>
        个重复
      </div>
      <template #footer>
        <button :disabled="importingStudents" class="btn btn-secondary" @click="showImport = false">取消</button>
        <button
          v-if="!importPreview"
          :disabled="importingStudents || !importText.trim()"
          class="btn btn-primary"
          @click="previewImport">
          预览
        </button>
        <button v-else :disabled="importingStudents" class="btn btn-primary" @click="doImport">
          {{ importingStudents ? '导入中…' : '确认导入' }}
        </button>
      </template>
    </Modal>

    <!-- 添加学生 -->
    <Modal v-model="showAddStudent" :busy="addingStudent" title="添加学生">
      <input v-model="newStudentName" :disabled="addingStudent" class="field" placeholder="学生姓名" />
      <template #footer>
        <button :disabled="addingStudent" class="btn btn-secondary" @click="showAddStudent = false">取消</button>
        <button :disabled="addingStudent || !newStudentName.trim()" class="btn btn-primary" @click="addStudent">
          {{ addingStudent ? '添加中…' : '添加' }}
        </button>
      </template>
    </Modal>

    <!-- 添加预设 -->
    <Modal
      v-model="showAddPreset"
      :busy="addingPreset"
      :title="presetKind === 'reason' ? '添加原因预设' : '添加地点预设'">
      <input
        v-model="presetValue"
        :disabled="addingPreset"
        :placeholder="presetKind === 'reason' ? '如:订正作业' : '如:教务处'"
        class="field" />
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
        <button :disabled="deletingStudent" class="btn btn-secondary" @click="showDeleteStudent = false">
          取消
        </button>
        <button :disabled="deletingStudent" class="btn btn-danger" @click="doRemoveStudent">
          {{ deletingStudent ? '删除中…' : '删除' }}
        </button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.import-area {
  resize: vertical;
}

.preview {
  margin-top: 12px;
  font-size: 0.875rem;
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
  font-size: 0.875rem;
}

.about-caption {
  font-size: 0.75rem;
}
.poll-input {
  width: 76px;
  text-align: center;
}
.settings-page {
  padding: 8px 0 34px;
}
.settings-card {
  min-width: 0;
  background: var(--surface, #fff);
  border: 1px solid var(--line, #e7eaf0);
  border-radius: 20px;
  box-shadow: 0 10px 30px rgba(30, 48, 82, 0.045);
}
.identity-card {
  display: flex;
  align-items: center;
  gap: 15px;
  padding: 18px 21px;
  margin-bottom: 18px;
}
.identity-mark {
  width: 50px;
  height: 50px;
  flex: none;
  display: grid;
  place-items: center;
  border-radius: 17px;
  background: linear-gradient(145deg, #4c98f0, #1d65c7);
  color: #fff;
  font-size: 1.25rem;
  font-weight: 700;
  box-shadow: 0 7px 16px rgba(43, 112, 199, 0.2);
}
.identity-copy {
  display: grid;
  gap: 3px;
  min-width: 0;
}
.identity-copy strong {
  font-size: 1.125rem;
  overflow-wrap: anywhere;
}
.identity-copy > span:last-child {
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.identity-icon {
  margin-left: auto;
  color: var(--text-tertiary);
}
.settings-grid {
  display: grid;
  grid-template-columns: minmax(0, 0.94fr) minmax(0, 1.06fr);
  gap: 16px;
  align-items: start;
}
.rooms-card,
.roster-card,
.presets-card,
.refresh-card {
  padding: 20px;
}
.section-head {
  display: flex;
  align-items: center;
  gap: 12px;
  margin-bottom: 17px;
}
.section-icon {
  width: 38px;
  height: 38px;
  flex: none;
  display: grid;
  place-items: center;
  border-radius: 12px;
  background: #edf4ff;
  color: #387bc9;
}
.section-icon.green {
  background: #eaf7ef;
  color: #28885a;
}
.section-icon.violet {
  background: #f0edff;
  color: #7461ca;
}
.section-head > div {
  min-width: 0;
  flex: 1;
}
.section-head h2 {
  font-size: 1rem;
  letter-spacing: -0.015em;
}
.section-head p {
  margin-top: 3px;
  color: var(--text-tertiary);
  font-size: 0.75rem;
  overflow-wrap: anywhere;
}
.section-count {
  min-width: 27px;
  height: 27px;
  display: grid;
  place-items: center;
  padding: 0 7px;
  border-radius: 9px;
  background: #f1f4f8;
  color: #647289;
  font-size: 0.75rem;
  font-weight: 650;
}
.settings-stack {
  min-width: 0;
  overflow-wrap: anywhere;
  display: grid;
  gap: 15px;
}
.room-option {
  width: 100%;
  display: flex;
  align-items: center;
  border-radius: 12px;
  transition: background 0.15s ease;
}
.room-select {
  flex: 1;
  min-width: 0;
  display: flex;
  align-items: center;
  gap: 11px;
  padding: 11px 9px;
  text-align: left;
  border-radius: 12px;
}
.room-option:not(.selected) .room-select:hover {
  background: #f7f9fc;
}
.room-option.selected {
  background: #f0f6ff;
}
.room-check {
  width: 20px;
  height: 20px;
  flex: none;
  display: grid;
  place-items: center;
  border: 1px solid #d5dce7;
  border-radius: 50%;
  color: white;
}
.room-option.selected .room-check {
  border-color: var(--blue, #076be5);
  background: var(--blue, #076be5);
}
.room-option-copy {
  flex: 1;
  min-width: 0;
  display: grid;
  gap: 3px;
}
.room-option-copy strong {
  font-size: 0.875rem;
  font-weight: 600;
  overflow-wrap: anywhere;
}
.room-option-copy small {
  color: var(--text-tertiary);
  font-size: 0.75rem;
  font-family: ui-monospace, monospace;
  overflow-wrap: anywhere;
}
.room-arrow {
  flex: 0 0 44px;
  height: 44px;
  display: grid;
  place-items: center;
  border-radius: 12px;
  color: var(--blue);
}
.room-arrow:hover {
  background: #dfecff;
}
.room-option button:focus-visible {
  outline-offset: -3px;
}
.settings-action {
  width: 100%;
  display: flex;
  align-items: center;
  gap: 9px;
  margin-top: 9px;
  padding: 13px 10px;
  border: 1px dashed #cbd8e8;
  border-radius: 13px;
  color: #286fc5;
  font-size: 0.8125rem;
  font-weight: 600;
  text-align: left;
}
.settings-action:disabled {
  opacity: 0.58;
}
.action-arrow {
  margin-left: auto;
}
.settings-empty {
  display: flex;
  align-items: center;
  gap: 9px;
  padding: 14px;
  color: var(--text-tertiary);
  font-size: 0.8125rem;
}
.settings-empty.compact {
  padding: 6px 1px;
}
.action-pair {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 9px;
}
.secondary-action {
  min-height: 40px;
  display: flex;
  justify-content: center;
  align-items: center;
  gap: 7px;
  padding: 0 10px;
  border: 1px solid var(--line, #e7eaf0);
  border-radius: 12px;
  color: #40516a;
  font-size: 0.75rem;
  font-weight: 600;
  transition: background 0.14s ease;
}
.secondary-action:hover {
  background: #f7f9fc;
}
.student-list {
  display: flex;
  flex-wrap: wrap;
  gap: 7px;
  margin-top: 14px;
}
.student-chip {
  max-width: 100%;
  display: inline-flex;
  align-items: center;
  gap: 7px;
  padding: 7px 9px;
  border-radius: 10px;
  background: #f3f6fa;
  color: #4c5b70;
  font-size: 0.75rem;
  overflow-wrap: anywhere;
}
.student-chip svg {
  flex: none;
  color: var(--text-tertiary);
}
.preset-group + .preset-group {
  margin-top: 15px;
  padding-top: 14px;
  border-top: 1px solid #edf0f4;
}
.preset-heading {
  display: flex;
  align-items: center;
  justify-content: space-between;
  color: #526177;
  font-size: 0.8125rem;
  font-weight: 650;
}
.text-action {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 6px 8px;
  border-radius: 9px;
  color: #286fc5;
  font-size: 0.75rem;
  font-weight: 600;
}
.text-action:hover {
  background: #edf4ff;
}
.preset-values {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-top: 8px;
}
.preset-values > span {
  padding: 5px 8px;
  border-radius: 8px;
  background: #f3f6fa;
  color: #68758a;
  font-size: 0.75rem;
  overflow-wrap: anywhere;
}
.preset-values small {
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.refresh-setting {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  color: #4d5b71;
  font-size: 0.8125rem;
}
.refresh-input {
  display: flex;
  align-items: center;
  gap: 7px;
  color: var(--text-tertiary);
}
.refresh-input .field {
  width: 76px;
  min-height: 38px;
  padding: 7px 9px;
  text-align: center;
  font-size: 0.875rem;
}
.setting-note {
  margin-top: 9px;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.logout-action {
  width: 100%;
  min-height: 46px;
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 9px;
  border: 1px solid #f0d9d6;
  border-radius: 14px;
  background: #fff;
  color: #c34e46;
  font-size: 0.8125rem;
  font-weight: 600;
}
.logout-action:disabled {
  opacity: 0.55;
}
.settings-page .about-row {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 9px;
  margin: 1px 0 0;
  color: var(--text-tertiary);
}
.settings-page .about-row img {
  width: 31px;
  height: 31px;
  object-fit: contain;
}
.settings-page .about-name {
  font-size: 0.75rem;
}
.settings-page .about-caption {
  font-size: 0.75rem;
}
.bind-classroom-icon {
  color: #387bc9;
}
.classid {
  overflow-wrap: anywhere;
}
@media (max-width: 760px) {
  .settings-grid {
    grid-template-columns: 1fr;
  }
  .identity-card {
    padding: 15px;
  }
  .settings-stack {
    gap: 13px;
  }
}
@media (prefers-reduced-motion: reduce) {
  .room-option,
  .secondary-action {
    transition: none;
  }
}
</style>
