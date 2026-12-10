<script lang="ts" setup>
import {onBeforeUnmount, onMounted, ref, watch} from 'vue';
import {api} from '../lib/api';
import {getQueuePollMs} from '../lib/prefs';
import {currentClassroom, store} from '../lib/store';
import {toast} from '../lib/toast';
import {connectWs, onWsMessage} from '../lib/ws';
import {lastSeenText, playbackStatusText, type ClassroomPlaybackStatus} from '../lib/playerStatus';

interface Call {
  id: string;
  kind: string;          // call=呼叫学生,notice=通知
  student_name: string;
  content: string;
  reason: string;
  location: string;
  teacher_name: string;
  teacher_id: string | null;
  status: string;
  playback_revision?: number;
  created_at: string;
}

const items = ref<Call[]>([]);
const loading = ref(true);
const playbackStatus = ref<ClassroomPlaybackStatus | null>(null);
const cancelling = ref(new Set<string>());
const cancelledRevisions = ref(new Map<string, number>());

const statusText: Record<string, string> = {
  pending: '待入队', queued: '待播', playing: '播放中',
};

/** @param silent 轮询兜底调用时为 true:失败不弹 toast,避免弱网时刷屏 */
async function load(silent = false) {
  const cid = currentClassroom.value?.classid;
  if (!cid) return;
  try {
    const [r, status] = await Promise.all([
      api<{ items: Call[] }>(`/api/calls/queue?classid=${cid}`, {kind: 'teacher'}),
      api<ClassroomPlaybackStatus>(`/api/classrooms/${cid}/status`, {kind: 'teacher'}).catch(() => null),
    ]);
    if (cid !== currentClassroom.value?.classid) return;
    items.value = r.items.filter(item => {
      const cancelledRevision = cancelledRevisions.value.get(item.id);
      return cancelledRevision === undefined || (item.playback_revision ?? 0) > cancelledRevision;
    });
    playbackStatus.value = status;
  } catch (e: any) {
    if (!silent) toast(e.message ?? '加载失败', 'error');
  } finally {
    loading.value = false;
  }
}

function isMine(c: Call): boolean {
  return c.teacher_id === store.teacher?.teacher_id;
}

async function cancel(c: Call) {
  const revision = c.playback_revision ?? 0;
  const cancelledRevision = cancelledRevisions.value.get(c.id);
  if (cancelledRevision !== undefined && revision <= cancelledRevision) return;
  if (cancelling.value.has(c.id)) return;
  cancelling.value = new Set(cancelling.value).add(c.id);
  try {
    await api(`/api/calls/${c.id}`, {method: 'DELETE', kind: 'teacher'});
    cancelledRevisions.value = new Map(cancelledRevisions.value).set(
      c.id, Math.max(cancelledRevision ?? -1, revision),
    );
    items.value = items.value.filter(item => item.id !== c.id);
    toast('已撤销', 'info');
    await load();
  } catch (e: any) {
    toast(e.message ?? '撤销失败', 'error');
  } finally {
    const next = new Set(cancelling.value);
    next.delete(c.id);
    cancelling.value = next;
  }
}

function fmt(t: string) {
  return new Date(t).toLocaleTimeString('zh-CN', {hour: '2-digit', minute: '2-digit'});
}

const off = onWsMessage((msg) => {
  if (msg.type === 'queue.updated') load();
});

// 兜底轮询:WebSocket 推送在断线重连/弱网期间可能丢失,定时重查保证队列状态不会卡住。
// 间隔可在「设置 → 队列刷新」里调整(存浏览器本地,下次进入本页生效)。
let pollTimer: ReturnType<typeof setInterval> | null = null;

onMounted(() => {
  load();
  connectWs();
  pollTimer = setInterval(() => {
    if (!document.hidden) load(true);
  }, getQueuePollMs());
});
onBeforeUnmount(() => {
  off();
  if (pollTimer) clearInterval(pollTimer);
  pollTimer = null;
});
watch(() => currentClassroom.value?.classid, () => {
  loading.value = true;
  playbackStatus.value = null;
  items.value = [];
  load();
});
</script>

<template>
  <div class="queue-page">
    <div class="page-head">
      <h1 class="title">呼叫队列</h1>
      <p class="caption">{{ currentClassroom?.name || '' }} · 尚未播报的呼叫</p>
      <div v-if="playbackStatus" class="playback-status" role="status">
        <p>{{ playbackStatusText(playbackStatus) }}</p>
        <p class="caption">{{ lastSeenText(playbackStatus.last_seen_at) }}</p>
      </div>
    </div>

    <div v-if="loading" class="empty">加载中…</div>
    <div v-else-if="items.length === 0" class="empty">
      <i class="fa-solid fa-inbox empty-icon"/>
      <p>队列为空</p>
    </div>
    <div v-else class="list">
      <div v-for="c in items" :key="c.id" class="card item">
        <div class="item-main">
          <div class="item-head">
            <span class="item-name">
              <i v-if="c.kind === 'notice'"
                 class="fa-solid fa-bullhorn kind-icon"/>{{ c.kind === 'notice' ? '通知' : c.student_name }}
            </span>
            <span :class="`st-${c.status}`" class="badge">{{ statusText[c.status] || c.status }}</span>
          </div>
          <div v-if="c.kind === 'notice'" class="item-meta notice-text">{{ c.content }}</div>
          <div v-else class="item-meta">
            <i class="fa-solid fa-location-dot"/> {{ c.location }}
            <template v-if="c.reason"> · {{ c.reason }}</template>
          </div>
          <div class="item-foot">
            <span class="caption">{{ c.teacher_name }} · {{ fmt(c.created_at) }}</span>
          </div>
        </div>
        <button v-if="isMine(c)" :disabled="cancelling.has(c.id)" class="cancel-btn" @click="cancel(c)">
          {{ cancelling.has(c.id) ? '撤销中…' : '撤销' }}
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.queue-page {
  padding: 0 16px;
}

.page-head {
  padding: 20px 0 12px;
}

.page-head .title {
  margin-bottom: 2px;
}

.playback-status {
  margin-top: 12px;
  color: var(--text-secondary);
  font-size: 14px;
  line-height: 1.6;
}

.list {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.item {
  display: flex;
  align-items: center;
  padding: 14px 16px;
  gap: 12px;
}

.item-main {
  flex: 1;
  min-width: 0;
}

.item-head {
  display: flex;
  align-items: center;
  gap: 10px;
}

.item-name {
  font-size: 18px;
  font-weight: 700;
  letter-spacing: -0.01em;
}

.item-meta {
  font-size: 14px;
  color: var(--text-secondary);
  margin-top: 2px;
}

.notice-text {
  line-height: 1.5;
  word-break: break-word;
}

.kind-icon {
  color: var(--blue);
  margin-right: 6px;
  font-size: 15px;
}

.item-foot {
  margin-top: 6px;
}

.badge {
  font-size: 11px;
  padding: 2px 10px;
  border-radius: 999px;
  background: var(--fill);
  color: var(--text-secondary);
}

.st-queued {
  background: rgba(10, 132, 255, 0.12);
  color: var(--blue);
}

.st-playing {
  background: rgba(255, 149, 0, 0.14);
  color: var(--orange);
}

.st-pending {
  background: rgba(142, 142, 147, 0.16);
  color: var(--text-secondary);
}

.cancel-btn {
  flex-shrink: 0;
  background: rgba(255, 59, 48, 0.1);
  color: var(--red);
  font-weight: 600;
  padding: 8px 16px;
  border-radius: 999px;
}

.cancel-btn:active {
  transform: scale(0.94);
}

.empty {
  text-align: center;
  color: var(--text-tertiary);
  padding: 60px 0;
}

.empty-icon {
  font-size: 44px;
  color: var(--gray-4);
  margin-bottom: 12px;
  display: block;
}
</style>
