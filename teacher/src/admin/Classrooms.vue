<script lang="ts" setup>
import {onBeforeUnmount, onMounted, ref} from 'vue';
import {PanelsTopLeft, Pencil, Trash2, Copy, Wifi, WifiOff} from '@lucide/vue';
import {api} from '../lib/api';
import {copyText} from '../lib/clipboard';
import {toast} from '../lib/toast';
import Modal from '../components/Modal.vue';
import {runPending} from '../lib/pending';
import {lastSeenText, playbackStatusText, type ClassroomPlaybackStatus} from '../lib/playerStatus';

interface Classroom extends ClassroomPlaybackStatus {
  classid: string;
  name: string;
  online: boolean;
}

const classrooms = ref<Classroom[]>([]);
const loading = ref(true);
const showRename = ref(false);
const showDelete = ref(false);
const deleting = ref(false);
const renaming = ref(false);
const current = ref<Classroom | null>(null);
const newName = ref('');

async function load(silent = false) {
  if (!silent) loading.value = true;
  try {
    classrooms.value = await api<{ items: Classroom[] }>('/api/admin/classrooms').then((r) => r.items);
  } catch (error: any) {
    if (!silent) toast(error.message ?? '加载教室失败', 'error');
  } finally {
    if (!silent) loading.value = false;
  }
}

let refreshTimer: ReturnType<typeof setInterval> | null = null;
onMounted(() => {
  load();
  refreshTimer = setInterval(() => {
    if (!document.hidden) load(true);
  }, 10_000);
});
onBeforeUnmount(() => {
  if (refreshTimer) clearInterval(refreshTimer);
});

function openRename(c: Classroom) {
  current.value = c;
  newName.value = c.name;
  showRename.value = true;
}

async function doRename() {
  await runPending(renaming, async () => {
    try {
      await api(`/api/admin/classrooms/${current.value!.classid}`, {method: 'PATCH', body: {name: newName.value}});
      toast('已改名', 'success');
      showRename.value = false;
      load();
    } catch (e: any) { toast(e.message ?? '改名失败', 'error'); }
  });
}

async function copyClassid(c: Classroom) {
  // 非安全上下文(如 http://内网IP)不提供 navigator.clipboard,交给 copyText 降级处理
  if (await copyText(c.classid)) toast('教室编号已复制', 'info');
  else toast('复制失败,请手动选中文本复制', 'error');
}

function openDelete(c: Classroom) {
  current.value = c;
  showDelete.value = true;
}

async function doDelete() {
  await runPending(deleting, async () => {
    try {
      await api(`/api/admin/classrooms/${current.value!.classid}`, {method: 'DELETE'});
      toast('教室已删除', 'success');
      showDelete.value = false;
      load();
    } catch (e: any) { toast(e.message ?? '删除失败', 'error'); }
  });
}
</script>

<template>
  <div>
    <div v-if="loading" class="empty">加载中…</div>
    <div v-else-if="classrooms.length === 0" class="empty">
      <span class="empty-icon"><PanelsTopLeft :size="23" /></span>
      <strong>暂无教室</strong>
      <p class="caption">播报端首次连接后会自动登记教室</p>
    </div>
    <div v-else class="grid">
      <article v-for="c in classrooms" :key="c.classid" class="room-card">
        <div class="room-head">
          <span class="room-icon"><PanelsTopLeft :size="20" /></span>
          <span :class="{ on: c.online }" class="online-label">
            <span class="dot" />
            {{ c.online ? '在线' : '离线' }}
          </span>
        </div>
        <div class="room-name">{{ c.name || '未命名教室' }}</div>
        <div class="room-id">编号 {{ c.classid.slice(0, 8) }}…</div>
        <div class="room-status">{{ playbackStatusText(c) }}</div>
        <div class="room-seen">{{ lastSeenText(c.last_seen_at) }}</div>
        <div class="room-actions">
          <button class="copy-button" @click="copyClassid(c)">
            <Copy :size="15" />
            复制编号
          </button>
          <button class="icon-btn" title="改名" @click="openRename(c)"><Pencil :size="16" /></button>
          <button class="icon-btn danger" title="删除" @click="openDelete(c)"><Trash2 :size="16" /></button>
        </div>
      </article>
    </div>

    <Modal v-model="showRename" :busy="renaming" title="教室改名">
      <label class="form-label">
        教室名称
        <input v-model="newName" :disabled="renaming" class="field" placeholder="输入名称" maxlength="80" />
      </label>
      <template #footer>
        <button :disabled="renaming" class="btn btn-secondary" @click="showRename = false">取消</button>
        <button :disabled="renaming" class="btn btn-primary" @click="doRename">
          {{ renaming ? '保存中…' : '保存' }}
        </button>
      </template>
    </Modal>

    <!-- 删除教室确认 -->
    <Modal v-model="showDelete" :busy="deleting" title="删除教室">
      <div class="delete-warning">
        <Trash2 :size="18" />
        <div>
          <strong>删除「{{ current?.name || current?.classid.slice(0, 8) }}」？</strong>
          <p>学生名单、预设、授权及呼叫记录会一并删除。此操作无法撤销。</p>
        </div>
      </div>
      <template #footer>
        <button :disabled="deleting" class="btn btn-secondary" @click="showDelete = false">取消</button>
        <button :disabled="deleting" class="btn btn-danger" @click="doDelete">
          {{ deleting ? '删除中…' : '确认删除' }}
        </button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(min(260px, 100%), 1fr));
  gap: 15px;
}
.room-card {
  min-width: 0;
  padding: 19px;
  background: rgba(255, 255, 255, 0.9);
  border: 1px solid #e7edf4;
  border-radius: 18px;
  box-shadow: 0 5px 18px #20365108;
  transition:
    box-shadow 0.16s ease,
    border-color 0.16s ease;
}
.room-card:hover {
  border-color: #d9e5f3;
  box-shadow: 0 9px 24px #20365110;
}
.room-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
}
.room-icon {
  width: 42px;
  height: 42px;
  display: grid;
  place-items: center;
  border-radius: 14px;
  background: #edf4ff;
  color: #2673ca;
}
.online-label {
  display: inline-flex;
  align-items: center;
  gap: 7px;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.online-label:has(.dot.on) {
  color: #32845e;
}
.dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: #c2cbd5;
}
.dot.on {
  background: #32a56c;
  box-shadow: 0 0 0 3px #32a56c1a;
}
.room-name {
  margin-top: 17px;
  color: #26374e;
  font-size: 1.0625rem;
  font-weight: 650;
  overflow-wrap: anywhere;
}
.room-id {
  margin-top: 5px;
  color: var(--text-tertiary);
  font:
    11px ui-monospace,
    monospace;
}
.room-status {
  margin-top: 16px;
  color: #617188;
  font-size: 0.8125rem;
}
.room-seen {
  margin-top: 5px;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.room-actions {
  display: flex;
  align-items: center;
  gap: 7px;
  margin-top: 16px;
  padding-top: 13px;
  border-top: 1px solid #eef1f5;
}
.copy-button {
  height: 34px;
  display: flex;
  align-items: center;
  gap: 7px;
  padding: 0 11px;
  margin-right: auto;
  background: #f1f5fa;
  color: #58708c;
  border-radius: 10px;
  font-size: 0.75rem;
}
.copy-button:hover {
  background: #e7eff9;
  color: #2869b7;
}
.icon-btn {
  width: 35px;
  height: 35px;
  display: grid;
  place-items: center;
  border-radius: 10px;
  color: #78869a;
}
.icon-btn:hover {
  background: #edf3fc;
  color: #1d5fae;
}
.icon-btn.danger:hover {
  background: #fff0ef;
  color: #c5544b;
}
.empty {
  min-height: 230px;
  display: flex;
  flex-direction: column;
  justify-content: center;
  align-items: center;
  gap: 10px;
  color: var(--text-tertiary);
  text-align: center;
}
.empty strong {
  color: #3b4c63;
}
.empty-icon {
  width: 50px;
  height: 50px;
  display: grid;
  place-items: center;
  border-radius: 16px;
  background: #edf4ff;
  color: #3378cc;
}
.form-label {
  display: grid;
  gap: 8px;
  margin-bottom: 13px;
  color: #738197;
  font-size: 0.75rem;
  font-weight: 600;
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
  color: #743d38;
  font-size: 0.875rem;
}
.delete-warning p {
  margin: 0;
  color: #956c67;
  font-size: 0.75rem;
  line-height: 1.55;
}
</style>
