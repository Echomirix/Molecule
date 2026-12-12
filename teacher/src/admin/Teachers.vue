<script lang="ts" setup>
import {computed, onMounted, ref} from 'vue';
import {Plus, Search, ToggleLeft, ToggleRight, LoaderCircle, Monitor, QrCode, Smartphone, Pencil, Trash2, X, Check, Copy, CircleAlert, UserRound} from '@lucide/vue';
import {api} from '../lib/api';
import {bindCodeQrSvg} from '../lib/bind-qr';
import {copyText} from '../lib/clipboard';
import {toast} from '../lib/toast';
import Modal from '../components/Modal.vue';
import {runPending} from '../lib/pending';
import {SwitchRoot, SwitchThumb} from 'reka-ui';

interface Teacher {
  id: string;
  name: string;
  disabled: boolean;
  classroom_count: number;
  device_count: number;
  created_at: string;
}

function deviceName(ua: string | null) {
  if (!ua) return '未记录浏览器信息';
  const system = /iPhone|iPad/.test(ua) ? 'iOS' : /Android/.test(ua) ? 'Android'
    : /Windows/.test(ua) ? 'Windows' : /Macintosh/.test(ua) ? 'macOS' : /Linux/.test(ua) ? 'Linux' : '';
  const browser = /MicroMessenger/.test(ua) ? '微信' : /Edg(A|iOS)?\//.test(ua) ? 'Edge'
    : /Firefox|FxiOS/.test(ua) ? 'Firefox' : /Chrome|CriOS/.test(ua) ? 'Chrome' : /Safari/.test(ua) ? 'Safari' : '';
  return [system, browser].filter(Boolean).join(' · ') || '其他设备';
}

function deviceTime(value: string | null) {
  return value ? new Date(value).toLocaleString('zh-CN', {hour12: false}) : '暂无记录';
}

interface Device {
  id: number;
  token_prefix: string;
  device_info: string | null;
  last_used_at: string | null;
  created_at: string;
}

interface Classroom {
  classid: string;
  name: string;
  online: boolean;
}

const teachers = ref<Teacher[]>([]);
const searchQuery = ref('');
const filteredTeachers = computed(() => {
  const query = searchQuery.value.trim().toLocaleLowerCase();
  return query ? teachers.value.filter(t => t.name.toLocaleLowerCase().includes(query)) : teachers.value;
});
const classrooms = ref<Classroom[]>([]);
const loading = ref(true);

// 弹窗状态
const showCreate = ref(false);
const showEdit = ref(false);
const showDelete = ref(false);
const showBindCode = ref(false);
const showDevices = ref(false);
const showAuthorize = ref(false);

const current = ref<Teacher | null>(null);
const formName = ref('');
const bindCode = ref('');
const generatingBindCode = ref(false);
const creating = ref(false);
const editing = ref(false);
const deleting = ref(false);
const authorizing = ref(false);
const revoking = ref(false);
const disabling = ref(new Set<string>());
const devicesLoading = ref(false);
const devicesError = ref('');
const authorizeLoading = ref(false);
const authorizeLoadError = ref('');
const bindCodeQr = computed(() => bindCode.value
  ? `data:image/svg+xml;charset=utf-8,${encodeURIComponent(bindCodeQrSvg(bindCode.value))}`
  : '');
const devices = ref<Device[]>([]);
const authorizeIds = ref<string[]>([]);
/** 打开弹窗时该教师已授权的教室,用于提交时算差异(新增 / 取消) */
const originalIds = ref<string[]>([]);

async function load() {
  loading.value = true;
  try {
    [teachers.value, classrooms.value] = await Promise.all([
      api<{ items: Teacher[] }>('/api/admin/teachers').then((r) => r.items),
      api<{ items: Classroom[] }>('/api/admin/classrooms').then((r) => r.items),
    ]);
  } catch (e: any) {
    toast(e.message ?? '加载教师列表失败', 'error');
  } finally {
    loading.value = false;
  }
}

onMounted(load);

function notify(m: string, t: 'success' | 'error' | 'info' = 'success') {
  toast(m, t);
}

// 创建
async function doCreate() {
  await runPending(creating, async () => {
    try {
      await api('/api/admin/teachers', {method: 'POST', body: {name: formName.value}});
      showCreate.value = false;
      notify('已创建教师');
      load();
    } catch (e: any) { notify(e.message ?? '创建失败', 'error'); }
  });
}

// 编辑/禁用
async function doEdit() {
  await runPending(editing, async () => {
    try {
      await api(`/api/admin/teachers/${current.value!.id}`, {
        method: 'PATCH',
        body: {name: formName.value, disabled: current.value!.disabled},
      });
      showEdit.value = false;
      notify('已保存');
      load();
    } catch (e: any) { notify(e.message ?? '保存失败', 'error'); }
  });
}

function toggleCurrentDisabled() {
  if (!editing.value && current.value) current.value.disabled = !current.value.disabled;
}

async function toggleDisable(t: Teacher) {
  if (disabling.value.has(t.id)) return;
  disabling.value = new Set(disabling.value).add(t.id);
  try {
    await api(`/api/admin/teachers/${t.id}`, {method: 'PATCH', body: {disabled: !t.disabled}});
    t.disabled = !t.disabled;
    notify(t.disabled ? '已禁用' : '已启用');
    await load();
  } catch (e: any) { notify(e.message ?? '操作失败', 'error'); }
  finally {
    const next = new Set(disabling.value);
    next.delete(t.id);
    disabling.value = next;
  }
}

// 删除
async function doDelete() {
  await runPending(deleting, async () => {
    try {
      await api(`/api/admin/teachers/${current.value!.id}`, {method: 'DELETE'});
      showDelete.value = false;
      notify('已删除教师');
      load();
    } catch (e: any) { notify(e.message ?? '删除失败', 'error'); }
  });
}

// 绑定码
async function doGenBindCode() {
  const teacherId = current.value?.id;
  if (!teacherId || generatingBindCode.value) return;
  generatingBindCode.value = true;
  try {
    const r = await api<{ bind_token: string }>(`/api/admin/teachers/${teacherId}/bind-code`, {
      method: 'POST',
      body: {}
    });
    if (showBindCode.value && current.value?.id === teacherId) bindCode.value = r.bind_token;
  } catch (error: any) {
    toast(error.message ?? '生成绑定码失败', 'error');
  } finally {
    generatingBindCode.value = false;
  }
}

async function copyBindCode() {
  // 非安全上下文(如 http://内网IP)不提供 navigator.clipboard,交给 copyText 降级处理
  if (await copyText(bindCode.value)) notify('绑定码已复制', 'info');
  else notify('复制失败,请手动选中文本复制', 'error');
}

// 设备
async function openDevices(t: Teacher, afterRevoke = false) {
  if (revoking.value && !afterRevoke) return;
  current.value = t;
  showDevices.value = true;
  devices.value = [];
  devicesError.value = '';
  devicesLoading.value = true;
  try {
    const r = await api<{ items: Device[] }>(`/api/admin/teachers/${t.id}/devices`);
    if (current.value?.id === t.id) devices.value = r.items;
  } catch (e: any) {
    if (current.value?.id === t.id) devicesError.value = e.message ?? '加载设备失败';
  } finally {
    if (current.value?.id === t.id) devicesLoading.value = false;
  }
}

async function revokeDevice(d: Device) {
  const teacher = current.value;
  if (!teacher) return;
  await runPending(revoking, async () => {
    try {
      await api(`/api/admin/teachers/${teacher.id}/devices/${d.id}`, {method: 'DELETE'});
      notify('已吊销该设备');
      await openDevices(teacher, true);
    } catch (e: any) { notify(e.message ?? '吊销失败', 'error'); }
  });
}

async function revokeAll() {
  const teacher = current.value;
  if (!teacher) return;
  await runPending(revoking, async () => {
    try {
      await api(`/api/admin/teachers/${teacher.id}/devices`, {method: 'DELETE'});
      notify('已吊销全部设备');
      await openDevices(teacher, true);
    } catch (e: any) { notify(e.message ?? '吊销失败', 'error'); }
  });
}

// 授权
async function openAuthorize(t: Teacher) {
  current.value = t;
  authorizeIds.value = [];
  originalIds.value = [];
  authorizeLoadError.value = '';
  authorizeLoading.value = true;
  showAuthorize.value = true;
  try {
    // 回填已授权教室(复选框选中):取消勾选即为取消授权
    const r = await api<{ items: Classroom[] }>(`/api/admin/teachers/${t.id}/classrooms`);
    const ids = r.items.map((c) => c.classid);
    if (current.value?.id === t.id) {
      authorizeIds.value = ids;
      originalIds.value = [...ids];
    }
  } catch (e: any) {
    if (current.value?.id === t.id) authorizeLoadError.value = e.message ?? '加载已授权教室失败';
  } finally {
    if (current.value?.id === t.id) authorizeLoading.value = false;
  }
}

async function doAuthorize() {
  if (authorizeLoading.value || authorizeLoadError.value || !current.value) return;
  await runPending(authorizing, async () => {
    const id = current.value!.id;
    const next = new Set(authorizeIds.value);
    const prev = new Set(originalIds.value);
    const toAdd = Array.from(next).filter((cid) => !prev.has(cid));
    const toRemove = Array.from(prev).filter((cid) => !next.has(cid));

    // 没有任何变化就直接关窗,避免产生空的授权/取消请求与审计记录
    if (toAdd.length === 0 && toRemove.length === 0) {
      showAuthorize.value = false;
      return;
    }

    try {
      // 只提交变化部分:新增走批量接口,取消逐个删除(后端暂未提供批量取消)
      if (toAdd.length > 0) {
        await api(`/api/admin/teachers/${id}/authorize`, {
          method: 'POST',
          body: {classroom_ids: toAdd},
        });
      }
      for (const cid of toRemove) {
        await api(`/api/admin/teachers/${id}/authorize/${cid}`, {method: 'DELETE'});
      }
      showAuthorize.value = false;
      notify(`已更新授权(新增 ${toAdd.length} · 取消 ${toRemove.length})`);
      load();
    } catch (e: any) {
      notify(e.message ?? '更新授权失败', 'error');
    }
  });
}

function openCreate() {
  formName.value = '';
  showCreate.value = true;
}

function openEdit(t: Teacher) {
  current.value = {...t};
  formName.value = t.name;
  showEdit.value = true;
}

function openDelete(t: Teacher) {
  current.value = t;
  showDelete.value = true;
}

function openBindCode(t: Teacher) {
  current.value = t;
  bindCode.value = '';
  showBindCode.value = true;
}
</script>

<template>
  <div>
    <div class="toolbar">
      <label class="search-field">
        <Search :size="17" />
        <input v-model="searchQuery" placeholder="搜索教师姓名" type="search" />
        <button v-if="searchQuery" aria-label="清除搜索" @click="searchQuery = ''"><X :size="15" /></button>
      </label>
      <button class="btn btn-primary" @click="openCreate">
        <Plus :size="17" />
        新增教师
      </button>
    </div>

    <div v-if="loading" class="empty">加载中…</div>
    <div v-else-if="!filteredTeachers.length" class="empty-state">
      <span class="empty-icon"><UserRound :size="23" /></span>
      <strong>{{ searchQuery ? '没有匹配的教师' : '暂无教师账号' }}</strong>
      <span>{{ searchQuery ? '试试其他姓名关键词' : '添加教师后，可管理教室授权和绑定设备。' }}</span>
      <button v-if="!searchQuery" class="btn btn-primary" @click="openCreate">
        <Plus :size="17" />
        新增教师
      </button>
    </div>
    <div v-else class="list">
      <article v-for="t in filteredTeachers" :key="t.id" class="teacher-card">
        <div class="item-main">
          <div class="avatar">{{ t.name.slice(0, 1) || '教' }}</div>
          <div class="item-info">
            <div class="item-name">
              {{ t.name }}
              <span :class="t.disabled ? 'account-disabled' : 'account-enabled'" class="account-state">
                <span />
                {{ t.disabled ? '已停用' : '正常' }}
              </span>
            </div>
            <div class="item-meta">
              <span>
                <Monitor :size="14" />
                {{ t.classroom_count }} 间教室
              </span>
              <span>
                <Smartphone :size="14" />
                {{ t.device_count }} 台设备
              </span>
            </div>
          </div>
        </div>
        <div class="item-actions">
          <button
            :disabled="disabling.has(t.id)"
            :title="t.disabled ? '启用账号' : '停用账号'"
            class="icon-btn toggle-action"
            @click="toggleDisable(t)">
            <LoaderCircle v-if="disabling.has(t.id)" class="spin" :size="17" />
            <component :is="t.disabled ? ToggleLeft : ToggleRight" v-else :size="19" />
          </button>
          <button class="icon-btn" title="授权教室" @click="openAuthorize(t)"><Monitor :size="17" /></button>
          <button class="icon-btn" title="生成绑定码" @click="openBindCode(t)"><QrCode :size="17" /></button>
          <button class="icon-btn" title="查看设备" @click="openDevices(t)"><Smartphone :size="17" /></button>
          <button class="icon-btn" title="编辑教师" @click="openEdit(t)"><Pencil :size="16" /></button>
          <button class="icon-btn danger" title="删除教师" @click="openDelete(t)"><Trash2 :size="16" /></button>
        </div>
      </article>
    </div>

    <!-- 创建 -->
    <Modal v-model="showCreate" :busy="creating" title="新增教师">
      <label class="form-label">
        教师姓名
        <input v-model="formName" :disabled="creating" class="field" placeholder="例如：张老师" maxlength="80" />
      </label>
      <template #footer>
        <button :disabled="creating" class="btn btn-secondary" @click="showCreate = false">取消</button>
        <button :disabled="creating || !formName.trim()" class="btn btn-primary" @click="doCreate">
          {{ creating ? '创建中…' : '创建' }}
        </button>
      </template>
    </Modal>

    <!-- 编辑 -->
    <Modal v-model="showEdit" :busy="editing" title="编辑教师">
      <label class="form-label">
        教师姓名
        <input v-model="formName" :disabled="editing" class="field" placeholder="教师姓名" maxlength="80" />
      </label>
      <div class="switch-row">
        <div>
          <div class="switch-label">启用教师账号</div>
          <div class="switch-desc">停用后该教师的所有设备会立即退出</div>
        </div>
        <SwitchRoot
          :model-value="!current!.disabled"
          :disabled="editing"
          aria-label="教师账号启用状态"
          class="account-switch"
          @update:model-value="toggleCurrentDisabled">
          <SwitchThumb class="account-switch-thumb" />
        </SwitchRoot>
        <span class="switch-value">{{ current?.disabled ? '已停用' : '已启用' }}</span>
      </div>
      <template #footer>
        <button :disabled="editing" class="btn btn-secondary" @click="showEdit = false">取消</button>
        <button :disabled="editing || !formName.trim()" class="btn btn-primary" @click="doEdit">
          {{ editing ? '保存中…' : '保存修改' }}
        </button>
      </template>
    </Modal>

    <!-- 删除确认 -->
    <Modal v-model="showDelete" :busy="deleting" title="删除教师">
      <div class="delete-warning">
        <CircleAlert :size="19" />
        <div>
          <strong>确定删除「{{ current?.name }}」？</strong>
          <p>历史呼叫记录会保留，但将无法关联教师账号。</p>
        </div>
      </div>
      <template #footer>
        <button :disabled="deleting" class="btn btn-secondary" @click="showDelete = false">取消</button>
        <button :disabled="deleting" class="btn btn-danger" @click="doDelete">
          {{ deleting ? '删除中…' : '删除' }}
        </button>
      </template>
    </Modal>

    <!-- 绑定码 -->
    <Modal v-model="showBindCode" :busy="generatingBindCode" title="生成绑定码">
      <p class="caption" style="margin-bottom: 12px">为教师「{{ current?.name }}」生成一次性绑定码(5 分钟有效)</p>
      <button :disabled="generatingBindCode" class="btn btn-primary" style="width: 100%" @click="doGenBindCode">
        <QrCode :size="17" />
        {{ generatingBindCode ? '生成中…' : '生成绑定码' }}
      </button>
      <div v-if="bindCode" class="bindcode-box">
        <img :src="bindCodeQr" class="bindcode-qr" width="246" height="246" alt="教师身份绑定二维码" />
        <p class="caption">教师打开绑定页，选择「扫码绑定」扫描此码。一次性使用，5 分钟内有效。</p>
        <code class="bindcode">{{ bindCode }}</code>
        <button class="btn btn-secondary" style="margin-top: 12px" @click="copyBindCode">
          <Copy :size="16" />
          复制绑定码
        </button>
      </div>
      <template #footer>
        <button :disabled="generatingBindCode" class="btn btn-secondary" @click="showBindCode = false">
          {{ generatingBindCode ? '生成中…' : '关闭' }}
        </button>
      </template>
    </Modal>

    <!-- 设备列表 -->
    <Modal v-model="showDevices" :busy="revoking" :title="`设备 · ${current?.name}`">
      <div v-if="devicesLoading" class="empty">加载设备中…</div>
      <div v-else-if="devicesError" class="empty">
        {{ devicesError }}
        <button class="btn btn-secondary" style="margin-top: 12px" @click="current && openDevices(current)">
          重试
        </button>
      </div>
      <div v-else-if="devices.length === 0" class="empty">暂无绑定设备</div>
      <div v-else class="group">
        <div v-for="d in devices" :key="d.id" class="row" style="justify-content: space-between">
          <div class="device-info">
            <div class="item-name">{{ deviceName(d.device_info) }}</div>
            <div class="device-time">绑定时间　{{ deviceTime(d.created_at) }}</div>
            <div class="device-time">最近使用　{{ deviceTime(d.last_used_at) }}</div>
            <details v-if="d.device_info" class="device-ua">
              <summary>查看 User-Agent</summary>
              <code>{{ d.device_info }}</code>
            </details>
            <div class="device-time">设备编号　{{ d.id }}</div>
          </div>
          <button
            :disabled="revoking || devicesLoading"
            class="btn btn-secondary device-revoke"
            style="min-height: 32px; padding: 0 12px"
            @click="revokeDevice(d)">
            {{ revoking ? '处理中…' : '吊销' }}
          </button>
        </div>
      </div>
      <template #footer>
        <button
          v-if="devices.length > 0"
          :disabled="revoking || devicesLoading"
          class="btn btn-danger"
          @click="revokeAll">
          {{ revoking ? '处理中…' : '吊销全部' }}
        </button>
        <button :disabled="revoking" class="btn btn-secondary" @click="showDevices = false">关闭</button>
      </template>
    </Modal>

    <!-- 授权 -->
    <Modal v-model="showAuthorize" :busy="authorizing" :title="`授权 · ${current?.name}`">
      <div v-if="authorizeLoading" class="empty">加载授权信息中…</div>
      <div v-else-if="authorizeLoadError" class="empty">
        {{ authorizeLoadError }}
        <button class="btn btn-secondary" style="margin-top: 12px" @click="current && openAuthorize(current)">
          重试
        </button>
      </div>
      <template v-else>
        <p class="caption" style="margin-bottom: 12px">
          勾选即授权,取消勾选即取消授权。已授权的教室默认选中(当前 {{ originalIds.length }} 间)。
        </p>
        <div v-if="classrooms.length === 0" class="empty">
          暂无可授权的教室。请先启动教室 教室播报端(首次连接会自动登记教室),再回到此处授权。
        </div>
        <div v-else class="group">
          <label v-for="c in classrooms" :key="c.classid" class="row" style="cursor: pointer">
            <input
              v-model="authorizeIds"
              :disabled="authorizing"
              :value="c.classid"
              class="checkbox"
              type="checkbox" />
            <div class="classroom-info">
              <div class="item-name">{{ c.name || '未命名教室' }}</div>
              <div class="item-meta classid">{{ c.classid }}</div>
            </div>
            <span :class="{ on: c.online }" class="dot" />
          </label>
        </div>
      </template>
      <template #footer>
        <button :disabled="authorizing" class="btn btn-secondary" @click="showAuthorize = false">取消</button>
        <button
          :disabled="authorizing || authorizeLoading || !!authorizeLoadError"
          class="btn btn-primary"
          @click="doAuthorize">
          {{ authorizing ? '保存中…' : '保存授权' }}
        </button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.toolbar {
  display: flex;
  align-items: center;
  gap: 12px;
  margin-bottom: 18px;
}
.search-field {
  height: 46px;
  max-width: 420px;
  min-width: 180px;
  flex: 1;
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 0 14px;
  background: #fff;
  border: 1px solid #e2e9f1;
  border-radius: 14px;
  color: var(--text-tertiary);
  box-shadow: 0 2px 7px #233a5505;
}
.search-field:focus-within {
  border-color: var(--text-tertiary);
  box-shadow: 0 0 0 3px #1474e516;
}
.search-field input {
  min-width: 0;
  flex: 1;
  outline: 0;
  border: 0;
  background: transparent;
  color: #25364e;
  font: inherit;
  font-size: 0.875rem;
}
.search-field input::placeholder {
  color: #a0aaba;
}
.search-field button {
  display: grid;
  place-items: center;
  color: var(--text-tertiary);
}
.list {
  display: grid;
  gap: 11px;
}
.teacher-card {
  min-width: 0;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 18px;
  padding: 17px 18px;
  background: rgba(255, 255, 255, 0.9);
  border: 1px solid #e8edf4;
  border-radius: 17px;
  box-shadow: 0 4px 15px #20365106;
  transition:
    box-shadow 0.16s ease,
    border-color 0.16s ease;
}
.teacher-card:hover {
  border-color: #dbe5f1;
  box-shadow: 0 8px 22px #2036510d;
}
.item-main {
  display: flex;
  align-items: center;
  flex: 1;
  min-width: 0;
  gap: 13px;
}
.avatar {
  width: 46px;
  height: 46px;
  flex: none;
  display: grid;
  place-items: center;
  border-radius: 15px;
  background: linear-gradient(145deg, #edf4ff, #e3edfc);
  color: #1769c8;
  font-size: 1.1875rem;
  font-weight: 650;
}
.item-info {
  min-width: 0;
  display: grid;
  gap: 8px;
}
.item-name {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 9px;
  overflow-wrap: anywhere;
  color: #26374e;
  font-weight: 630;
  font-size: 0.9375rem;
}
.account-state {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  padding: 4px 8px;
  border-radius: 99px;
  font-size: 0.75rem;
  font-weight: 600;
  white-space: nowrap;
}
.account-state > span {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: currentColor;
}
.account-enabled {
  background: #eaf7f0;
  color: #32815c;
}
.account-disabled {
  background: #f1f3f6;
  color: var(--text-tertiary);
}
.item-meta {
  display: flex;
  flex-wrap: wrap;
  gap: 14px;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.item-meta span {
  display: inline-flex;
  align-items: center;
  gap: 5px;
}
.item-actions {
  display: flex;
  align-items: center;
  flex: none;
  gap: 6px;
  padding-left: 8px;
  border-left: 1px solid #edf0f5;
}
.icon-btn {
  width: 34px;
  height: 34px;
  display: grid;
  place-items: center;
  border-radius: 11px;
  color: #718097;
  transition:
    background 0.15s ease,
    color 0.15s ease,
    transform 0.12s ease;
}
.icon-btn:focus-visible {
  outline: 2px solid var(--blue);
  outline-offset: -2px;
}
.device-time, .device-ua {
  font-size: .8125rem;
  line-height: 1.6;
  margin-top: .32rem;
  color: var(--text-secondary);
}
.device-ua summary { color: var(--blue); cursor: pointer; }
.device-ua code { display: block; margin-top: .4rem; font-size: .75rem; overflow-wrap: anywhere; }
.icon-btn:hover {
  background: #edf3fc;
  color: #1d5fae;
}
.icon-btn:active {
  transform: scale(0.94);
}
.icon-btn.danger:hover {
  background: #fff0ef;
  color: #c5544b;
}
.toggle-action {
  color: #7d8a9c;
}
.toggle-action:has(svg.lucide-toggle-right) {
  color: #26845c;
}
.spin {
  animation: spin 0.8s linear infinite;
}
@keyframes spin {
  to {
    transform: rotate(360deg);
  }
}
.empty-state {
  min-height: 260px;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 9px;
  padding: 30px;
  background: rgba(255, 255, 255, 0.72);
  border: 1px dashed #dbe4ef;
  border-radius: 20px;
  text-align: center;
}
.empty-state strong {
  font-size: 0.9375rem;
  color: #34445a;
}
.empty-state > span:not(.empty-icon) {
  color: var(--text-tertiary);
  font-size: 0.8125rem;
}
.empty-icon {
  width: 48px;
  height: 48px;
  display: grid;
  place-items: center;
  margin-bottom: 5px;
  background: #edf4ff;
  color: #3378cc;
  border-radius: 16px;
}
.form-label {
  display: grid;
  gap: 8px;
  margin-bottom: 12px;
  color: #738197;
  font-size: 0.75rem;
  font-weight: 600;
}
.form-label .field {
  font-weight: 450;
}
.item .switch-row {
  display: flex;
  align-items: center;
  gap: 13px;
  padding: 15px 0;
  border-top: 1px solid #edf0f5;
}
.item .switch-value {
  margin-left: auto;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.account-switch {
  width: 43px;
  height: 25px;
  flex: none;
  padding: 3px;
  background: #c9d1dc;
  border: 0;
  border-radius: 99px;
  display: flex;
  align-items: center;
  transition: background 0.18s ease;
}
.account-switch[data-state='checked'] {
  background: #2fac70;
}
.account-switch:disabled {
  opacity: 0.55;
}
.account-switch-thumb {
  display: block;
  width: 19px;
  height: 19px;
  background: #fff;
  border-radius: 50%;
  box-shadow: 0 1px 3px #172a412b;
  transform: translateX(0);
  transition: transform 0.18s ease;
}
.account-switch[data-state='checked'] .account-switch-thumb {
  transform: translateX(18px);
}
.delete-warning {
  display: flex;
  align-items: flex-start;
  gap: 12px;
  padding: 15px;
  background: #fff5f2;
  border: 1px solid #fbe0db;
  color: #c15b51;
  border-radius: 14px;
}
.delete-warning > div {
  display: grid;
  gap: 6px;
}
.delete-warning strong {
  font-size: 0.875rem;
  color: #743d38;
}
.delete-warning p {
  margin: 0;
  color: #956c67;
  font-size: 0.75rem;
  line-height: 1.55;
}
.bindcode-box {
  margin-top: 16px;
  text-align: center;
}
.bindcode-qr {
  display: block;
  max-width: 100%;
  height: auto;
  margin: 0 auto 12px;
}
.bindcode {
  display: block;
  padding: 14px;
  background: #f3f6fa;
  border-radius: 12px;
  font-size: 0.8125rem;
  overflow-wrap: anywhere;
  font-family: ui-monospace, monospace;
}
.device-info,
.classroom-info {
  flex: 1;
  min-width: 0;
  overflow-wrap: anywhere;
}
.device-revoke {
  flex: none;
}
.classroom-info {
  display: grid;
  gap: 3px;
}
.classroom-info .item-name {
  display: block;
}
.classid {
  font:
    11px ui-monospace,
    monospace;
  color: var(--text-tertiary);
  overflow-wrap: anywhere;
}
.checkbox {
  flex: none;
  width: 19px;
  height: 19px;
  accent-color: #076be5;
}
.dot {
  flex: none;
  width: 8px;
  height: 8px;
  margin-left: auto;
  border-radius: 50%;
  background: #c1c9d3;
}
.dot.on {
  background: #31a66b;
  box-shadow: 0 0 0 3px #31a66b1c;
}
.empty {
  display: grid;
  place-items: center;
  min-height: 120px;
  color: var(--text-tertiary);
  font-size: 0.8125rem;
}
.badge-off {
  padding: 3px 8px;
  border-radius: 99px;
  background: #f1f3f6;
  color: #7c8796;
  font-size: 0.75rem;
}
@media (max-width: 760px) {
  .toolbar {
    align-items: stretch;
    flex-wrap: wrap;
  }
  .search-field {
    max-width: none;
    flex-basis: 100%;
  }
  .teacher-card {
    align-items: flex-start;
    flex-wrap: wrap;
    padding: 15px;
  }
  .item-main {
    flex-basis: 100%;
  }
  .item-actions {
    justify-content: flex-end;
    width: 100%;
    padding: 8px 0 0;
    border-left: 0;
    border-top: 1px solid #edf0f5;
  }
  .item .switch-row {
    flex-wrap: wrap;
  }
}
@media (prefers-reduced-motion: reduce) {
  .teacher-card,
  .icon-btn {
    transition: none;
  }
  .spin {
    animation-duration: 2s;
  }
}
</style>
