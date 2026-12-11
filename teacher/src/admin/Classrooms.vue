<script lang="ts" setup>
import {onBeforeUnmount, onMounted, ref} from 'vue';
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
      <p>暂无教室</p>
      <p class="caption" style="margin-top: 8px">教室播报端首次连接后会自动登记</p>
    </div>
    <div v-else class="grid">
      <div v-for="c in classrooms" :key="c.classid" class="card room">
        <div class="room-head">
          <i class="fa-solid fa-chalkboard room-icon"/>
          <span :class="{ on: c.online }" :title="c.online ? '在线' : '离线'" class="dot"/>
        </div>
        <div class="room-name">{{ c.name || '未命名教室' }}</div>
        <div class="room-id">{{ c.classid.slice(0, 8) }}…</div>
        <div class="caption">{{ playbackStatusText(c) }}</div>
        <div class="caption">{{ lastSeenText(c.last_seen_at) }}</div>
        <div class="room-actions">
          <button class="btn btn-secondary" @click="copyClassid(c)">复制</button>
          <button class="icon-btn" title="改名" @click="openRename(c)"><i class="fa-solid fa-pen"/></button>
          <button class="icon-btn danger" title="删除" @click="openDelete(c)"><i class="fa-solid fa-trash"/></button>
        </div>
      </div>
    </div>

    <Modal v-model="showRename" :busy="renaming" title="教室改名">
      <input v-model="newName" :disabled="renaming" class="field" placeholder="教室名称"/>
      <template #footer>
        <button :disabled="renaming" class="btn btn-secondary" @click="showRename = false">取消</button>
        <button :disabled="renaming" class="btn btn-primary" @click="doRename">{{ renaming ? '保存中…' : '保存' }}</button>
      </template>
    </Modal>

    <!-- 删除教室确认 -->
    <Modal v-model="showDelete" :busy="deleting" title="删除教室">
      <p style="color: var(--text-secondary)">
        确定删除教室「{{ current?.name || current?.classid.slice(0, 8) }}」吗?
      </p>
      <p class="caption" style="margin-top: 10px; color: var(--red); line-height: 1.6">
        将同时删除该教室的<b>学生名单、预设选项、教师授权和全部呼叫记录</b>,且不可恢复。
        若教室端仍在运行,它会重新注册为一个新的教室编号。
      </p>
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
  grid-template-columns: repeat(auto-fill, minmax(min(220px, 100%), 1fr));
  gap: 16px;
}

.room {
  min-width: 0;
  overflow-wrap: anywhere;
  padding: 18px;
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.room-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
}

.room-icon {
  width: 44px;
  height: 44px;
  border-radius: 12px;
  background: rgba(88, 86, 214, 0.12);
  color: #5856d6;
  font-size: 20px;
  display: flex;
  align-items: center;
  justify-content: center;
}

.room-name {
  font-size: 18px;
  font-weight: 700;
  letter-spacing: -0.01em;
}

.room-id {
  font-size: 13px;
  color: var(--text-tertiary);
  font-family: ui-monospace, monospace;
}

.room-actions {
  display: flex;
  gap: 8px;
  margin-top: 8px;
  align-items: center;
}

.room-actions .btn {
  flex: 1;
}

.dot {
  width: 10px;
  height: 10px;
  border-radius: 50%;
  background: var(--gray-4);
}

.dot.on {
  background: var(--green);
}

.icon-btn {
  width: 36px;
  height: 36px;
  border-radius: 50%;
  display: flex;
  align-items: center;
  justify-content: center;
  color: var(--text-secondary);
}

.icon-btn:hover {
  background: var(--fill);
}

.icon-btn.danger {
  color: var(--red);
}

.empty {
  text-align: center;
  color: var(--text-tertiary);
  padding: 40px;
}
</style>
