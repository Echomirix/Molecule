<script lang="ts" setup>
import {computed, onMounted, ref} from 'vue';
import {api} from '../lib/api';
import {bindCodeQrSvg} from '../lib/bind-qr';
import {copyText} from '../lib/clipboard';
import {toast} from '../lib/toast';
import Modal from '../components/Modal.vue';
import {runPending} from '../lib/pending';

interface Teacher {
  id: string;
  name: string;
  disabled: boolean;
  classroom_count: number;
  device_count: number;
  created_at: string;
}

interface Device {
  id: number;
  token_prefix: string;
  device_info: string | null;
  last_used_at: string;
  created_at: string;
}

interface Classroom {
  classid: string;
  name: string;
  online: boolean;
}

const teachers = ref<Teacher[]>([]);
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
  current.value = t;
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
      <input class="field search" placeholder="搜索教师…" type="search"/>
      <button class="btn btn-primary" @click="openCreate">
        <i class="fa-solid fa-plus"/> 新增教师
      </button>
    </div>

    <div v-if="loading" class="empty">加载中…</div>
    <div v-else-if="teachers.length === 0" class="empty">暂无教师</div>
    <div v-else class="list">
      <div v-for="t in teachers" :key="t.id" class="card item">
        <div class="item-main">
          <div class="avatar">{{ t.name.slice(0, 1) }}</div>
          <div class="item-info">
            <div class="item-name">
              {{ t.name }}
              <span v-if="t.disabled" class="badge badge-off">已禁用</span>
            </div>
            <div class="item-meta">{{ t.classroom_count }} 间教室 · {{ t.device_count }} 台设备</div>
          </div>
        </div>
        <div class="item-actions">
          <button :disabled="disabling.has(t.id)" :title="disabling.has(t.id) ? '处理中…' : (t.disabled ? '启用' : '禁用')" class="icon-btn" @click="toggleDisable(t)">
            <i :class="`fa-solid ${disabling.has(t.id) ? 'fa-spinner fa-spin' : (t.disabled ? 'fa-toggle-off' : 'fa-toggle-on')}`"
               :style="t.disabled ? '' : 'color: var(--green)'"/>
          </button>
          <button class="icon-btn" title="授权教室" @click="openAuthorize(t)"><i class="fa-solid fa-chalkboard"/>
          </button>
          <button class="icon-btn" title="绑定码" @click="openBindCode(t)"><i class="fa-solid fa-qrcode"/></button>
          <button class="icon-btn" title="设备" @click="openDevices(t)"><i class="fa-solid fa-mobile-screen"/></button>
          <button class="icon-btn" title="编辑" @click="openEdit(t)"><i class="fa-solid fa-pen"/></button>
          <button class="icon-btn danger" title="删除" @click="openDelete(t)"><i class="fa-solid fa-trash"/></button>
        </div>
      </div>
    </div>

    <!-- 创建 -->
    <Modal v-model="showCreate" :busy="creating" title="新增教师">
      <input v-model="formName" :disabled="creating" class="field" placeholder="教师姓名"/>
      <template #footer>
        <button :disabled="creating" class="btn btn-secondary" @click="showCreate = false">取消</button>
        <button :disabled="creating || !formName.trim()" class="btn btn-primary" @click="doCreate">{{ creating ? '创建中…' : '创建' }}</button>
      </template>
    </Modal>

    <!-- 编辑 -->
    <Modal v-model="showEdit" :busy="editing" title="编辑教师">
      <input v-model="formName" :disabled="editing" class="field" placeholder="教师姓名"/>
      <div :aria-disabled="editing" class="switch-row" @click="toggleCurrentDisabled">
        <div>
          <div class="switch-label">停用账号</div>
          <div class="switch-desc">停用后该教师所有设备立即退出</div>
        </div>
        <div :class="{ on: !current!.disabled }" class="switch">
          <div class="knob"/>
        </div>
      </div>
      <template #footer>
        <button :disabled="editing" class="btn btn-secondary" @click="showEdit = false">取消</button>
        <button :disabled="editing || !formName.trim()" class="btn btn-primary" @click="doEdit">{{ editing ? '保存中…' : '保存' }}</button>
      </template>
    </Modal>

    <!-- 删除确认 -->
    <Modal v-model="showDelete" :busy="deleting" title="删除教师">
      <p style="color: var(--text-secondary)">确定删除教师「{{ current?.name }}」吗?</p>
      <p class="caption" style="margin-top: 8px">历史呼叫记录将保留,但无法关联教师详情。</p>
      <template #footer>
        <button :disabled="deleting" class="btn btn-secondary" @click="showDelete = false">取消</button>
        <button :disabled="deleting" class="btn btn-danger" @click="doDelete">{{ deleting ? '删除中…' : '删除' }}</button>
      </template>
    </Modal>

    <!-- 绑定码 -->
    <Modal v-model="showBindCode" :busy="generatingBindCode" title="生成绑定码">
      <p class="caption" style="margin-bottom: 12px">为教师「{{ current?.name }}」生成一次性绑定码(5 分钟有效)</p>
      <button :disabled="generatingBindCode" class="btn btn-primary" style="width: 100%" @click="doGenBindCode">
        <i class="fa-solid fa-qrcode"/> {{ generatingBindCode ? '生成中…' : '生成绑定码' }}
      </button>
      <div v-if="bindCode" class="bindcode-box">
        <img :src="bindCodeQr" class="bindcode-qr" width="246" height="246" alt="教师身份绑定二维码"/>
        <p class="caption">教师打开绑定页，选择「扫码绑定」扫描此码。一次性使用，5 分钟内有效。</p>
        <code class="bindcode">{{ bindCode }}</code>
        <button class="btn btn-secondary" style="margin-top: 12px" @click="copyBindCode">复制绑定码</button>
      </div>
      <template #footer>
        <button :disabled="generatingBindCode" class="btn btn-secondary" @click="showBindCode = false">{{ generatingBindCode ? '生成中…' : '关闭' }}</button>
      </template>
    </Modal>

    <!-- 设备列表 -->
    <Modal v-model="showDevices" :busy="revoking" :title="`设备 · ${current?.name}`">
      <div v-if="devicesLoading" class="empty">加载设备中…</div>
      <div v-else-if="devicesError" class="empty">
        {{ devicesError }}
        <button class="btn btn-secondary" style="margin-top: 12px" @click="current && openDevices(current)">重试</button>
      </div>
      <div v-else-if="devices.length === 0" class="empty">暂无绑定设备</div>
      <div v-else class="group">
        <div v-for="d in devices" :key="d.id" class="row" style="justify-content: space-between">
          <div class="device-info">
            <div class="item-name">{{ d.device_info || '未知设备' }}</div>
            <div class="item-meta">token {{ d.token_prefix }}…</div>
          </div>
          <button :disabled="revoking || devicesLoading" class="btn btn-secondary device-revoke" style="min-height: 32px; padding: 0 12px" @click="revokeDevice(d)">{{ revoking ? '处理中…' : '吊销' }}
          </button>
        </div>
      </div>
      <template #footer>
        <button v-if="devices.length > 0" :disabled="revoking || devicesLoading" class="btn btn-danger" @click="revokeAll">{{ revoking ? '处理中…' : '吊销全部' }}</button>
        <button :disabled="revoking" class="btn btn-secondary" @click="showDevices = false">关闭</button>
      </template>
    </Modal>

    <!-- 授权 -->
    <Modal v-model="showAuthorize" :busy="authorizing" :title="`授权 · ${current?.name}`">
      <div v-if="authorizeLoading" class="empty">加载授权信息中…</div>
      <div v-else-if="authorizeLoadError" class="empty">
        {{ authorizeLoadError }}
        <button class="btn btn-secondary" style="margin-top: 12px" @click="current && openAuthorize(current)">重试</button>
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
            <input v-model="authorizeIds" :disabled="authorizing" :value="c.classid" class="checkbox" type="checkbox"/>
            <div class="classroom-info">
              <div class="item-name">{{ c.name || '未命名教室' }}</div>
              <div class="item-meta classid">{{ c.classid }}</div>
            </div>
            <span :class="{ on: c.online }" class="dot"/>
          </label>
        </div>
      </template>
      <template #footer>
        <button :disabled="authorizing" class="btn btn-secondary" @click="showAuthorize = false">取消</button>
        <button :disabled="authorizing || authorizeLoading || !!authorizeLoadError" class="btn btn-primary" @click="doAuthorize">{{ authorizing ? '保存中…' : '保存授权' }}</button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
  margin-bottom: 16px;
}

.search {
  max-width: 240px;
  min-width: 0;
  flex: 1 1 160px;
}

.toolbar .btn,
.device-revoke {
  flex-shrink: 0;
}

.list {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.item {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 14px 16px;
  gap: 12px;
}

.item-main {
  display: flex;
  flex: 1;
  min-width: 0;
  align-items: center;
  gap: 12px;
}

.item-info,
.device-info,
.classroom-info {
  flex: 1;
  min-width: 0;
  overflow-wrap: anywhere;
}

.avatar {
  flex-shrink: 0;
  width: 44px;
  height: 44px;
  border-radius: 50%;
  background: var(--fill);
  color: var(--blue);
  font-size: 18px;
  font-weight: 600;
  display: flex;
  align-items: center;
  justify-content: center;
}

.item-name {
  font-weight: 600;
  display: flex;
  flex-wrap: wrap;
  overflow-wrap: anywhere;
  align-items: center;
  gap: 8px;
}

.classid {
  font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
  font-size: 11px;
  word-break: break-all;
}

.item-meta {
  font-size: 13px;
  color: var(--text-tertiary);
  margin-top: 2px;
}

.item-actions {
  display: flex;
  flex-shrink: 0;
  flex-wrap: wrap;
  max-width: 100%;
  gap: 4px;
}

.icon-btn {
  width: 36px;
  height: 36px;
  border-radius: 50%;
  display: flex;
  align-items: center;
  justify-content: center;
  color: var(--text-secondary);
  transition: background 120ms ease-out;
}

.icon-btn:hover {
  background: var(--fill);
}

.icon-btn.danger {
  color: var(--red);
}

.badge {
  flex-shrink: 0;
  white-space: nowrap;
  font-size: 11px;
  padding: 2px 8px;
  border-radius: 999px;
}

.badge-off {
  background: rgba(255, 59, 48, 0.12);
  color: var(--red);
}

.empty {
  text-align: center;
  color: var(--text-tertiary);
  padding: 40px;
}

.switch-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-top: 16px;
}

.switch-label {
  font-size: 17px;
}

.switch-desc {
  font-size: 13px;
  color: var(--text-tertiary);
}

.switch {
  width: 51px;
  height: 31px;
  border-radius: 999px;
  background: var(--gray-4);
  position: relative;
  transition: background 200ms ease;
  flex-shrink: 0;
}

.switch.on {
  background: var(--green);
}

.knob {
  position: absolute;
  top: 2px;
  left: 2px;
  width: 27px;
  height: 27px;
  border-radius: 50%;
  background: #fff;
  box-shadow: 0 1px 3px rgba(0, 0, 0, 0.2);
  transition: transform 240ms var(--spring);
}

.switch.on .knob {
  transform: translateX(20px);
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

.bindcode-box .caption {
  margin-bottom: 12px;
}

.bindcode {
  display: block;
  padding: 14px;
  background: var(--gray-6);
  border-radius: var(--radius-sm);
  font-size: 13px;
  word-break: break-all;
  font-family: ui-monospace, monospace;
}

.checkbox {
  flex-shrink: 0;
  width: 22px;
  height: 22px;
  accent-color: var(--blue);
}

.dot {
  flex-shrink: 0;
  width: 10px;
  height: 10px;
  border-radius: 50%;
  background: var(--gray-4);
  margin-left: auto;
}

.dot.on {
  background: var(--green);
}

@media (max-width: 720px) {
  .item {
    flex-wrap: wrap;
  }

  .item-main {
    flex-basis: 100%;
  }

  .item-actions {
    margin-left: auto;
  }
}
</style>
