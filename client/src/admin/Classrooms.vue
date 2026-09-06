<script setup lang="ts">
import { ref, onMounted } from 'vue';
import { api } from '../lib/api';
import { toast } from '../lib/toast';
import Modal from '../components/Modal.vue';

interface Classroom { classid: string; name: string; online: boolean; }

const classrooms = ref<Classroom[]>([]);
const loading = ref(true);
const showRename = ref(false);
const current = ref<Classroom | null>(null);
const newName = ref('');

async function load() {
  loading.value = true;
  try {
    classrooms.value = await api<{ items: Classroom[] }>('/api/admin/classrooms').then((r) => r.items);
  } finally {
    loading.value = false;
  }
}
onMounted(load);

function openRename(c: Classroom) { current.value = c; newName.value = c.name; showRename.value = true; }

async function doRename() {
  await api(`/api/admin/classrooms/${current.value!.classid}`, { method: 'PATCH', body: { name: newName.value } });
  toast('已改名', 'success');
  showRename.value = false;
  load();
}

async function copyClassid(c: Classroom) {
  await navigator.clipboard.writeText(c.classid);
  toast('教室编号已复制', 'info');
}
</script>

<template>
  <div>
    <div v-if="loading" class="empty">加载中…</div>
    <div v-else-if="classrooms.length === 0" class="empty">
      <p>暂无教室</p>
      <p class="caption" style="margin-top: 8px">教室端(S 端)首次启动注册后会自动出现在这里</p>
    </div>
    <div v-else class="grid">
      <div v-for="c in classrooms" :key="c.classid" class="card room">
        <div class="room-head">
          <i class="fa-solid fa-chalkboard room-icon" />
          <span class="dot" :class="{ on: c.online }" :title="c.online ? '在线' : '离线'" />
        </div>
        <div class="room-name">{{ c.name || '未命名教室' }}</div>
        <div class="room-id">{{ c.classid.slice(0, 8) }}…</div>
        <div class="room-actions">
          <button class="btn btn-secondary" @click="copyClassid(c)">复制编号</button>
          <button class="icon-btn" title="改名" @click="openRename(c)"><i class="fa-solid fa-pen" /></button>
        </div>
      </div>
    </div>

    <Modal v-model="showRename" title="教室改名">
      <input v-model="newName" class="field" placeholder="教室名称" />
      <template #footer>
        <button class="btn btn-secondary" @click="showRename = false">取消</button>
        <button class="btn btn-primary" @click="doRename">保存</button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
  gap: 16px;
}
.room { padding: 18px; display: flex; flex-direction: column; gap: 8px; }
.room-head { display: flex; align-items: center; justify-content: space-between; }
.room-icon {
  width: 44px; height: 44px; border-radius: 12px;
  background: rgba(88, 86, 214, 0.12); color: #5856d6;
  font-size: 20px; display: flex; align-items: center; justify-content: center;
}
.room-name { font-size: 18px; font-weight: 700; letter-spacing: -0.01em; }
.room-id { font-size: 13px; color: var(--text-tertiary); font-family: ui-monospace, monospace; }
.room-actions { display: flex; gap: 8px; margin-top: 8px; align-items: center; }
.room-actions .btn { flex: 1; }
.dot { width: 10px; height: 10px; border-radius: 50%; background: var(--gray-4); }
.dot.on { background: var(--green); }
.icon-btn {
  width: 36px; height: 36px; border-radius: 50%;
  display: flex; align-items: center; justify-content: center;
  color: var(--text-secondary);
}
.icon-btn:hover { background: var(--fill); }
.empty { text-align: center; color: var(--text-tertiary); padding: 40px; }
</style>
