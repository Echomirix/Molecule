<script lang="ts" setup>
import {onBeforeUnmount, onMounted, ref, watch} from 'vue';
import {api} from '../lib/api';
import Modal from '../components/Modal.vue';
import {getQueuePollMs} from '../lib/prefs';
import {currentClassroom, store} from '../lib/store';
import {toast} from '../lib/toast';
import {connectWs, disconnectWs, onWsMessage, wsConnected} from '../lib/ws';
import {lastSeenText, playbackStatusText, type ClassroomPlaybackStatus} from '../lib/playerStatus';
import {BellRing, Clock3, MapPin, Megaphone, Radio, RotateCw, UserRound, X} from '@lucide/vue';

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
  playback_revision: number;
  created_at: string;
}

const items = ref<Call[]>([]);
const loading = ref(true);
const playbackStatus = ref<ClassroomPlaybackStatus | null>(null);
const cancelling = ref(new Set<string>());
const cancelTarget = ref<Call | null>(null);
const cancelledRevisions = ref(new Map<string, number>());
let loadingPromise: Promise<void> | null = null;
let refreshQueued = false;
let queuePageUnmounted = false;
let lastSync = 0;

const statusText: Record<string, string> = {
  pending: '待入队', queued: '待播', playing: '播放中',
};

/** @param silent 轮询兜底调用时为 true:失败不弹 toast,避免弱网时刷屏 */
async function load(silent = false) {
  if (queuePageUnmounted) return;
  if (loadingPromise) {
    // 慢网时丢弃定时轮询，避免请求连续超过轮询周期后形成永不结束的补刷循环。
    if (silent) return loadingPromise;
    refreshQueued = true;
    return loadingPromise;
  }

  loadingPromise = (async () => {
    let requestSilent = silent;
    do {
      refreshQueued = false;
      const cid = currentClassroom.value?.classid;
      if (!cid) {
        loading.value = false;
        return;
      }
      try {
        const response = await api<{items: Call[]; classroom_status: ClassroomPlaybackStatus; websocket?: boolean}>(
          `/api/calls/queue?classid=${cid}`, {kind: 'teacher'},
        );
        if (!queuePageUnmounted && cid === currentClassroom.value?.classid) {
          items.value = response.items.filter(item => {
            const cancelledRevision = cancelledRevisions.value.get(item.id);
            return cancelledRevision === undefined || item.playback_revision > cancelledRevision;
          });
          playbackStatus.value = response.classroom_status;
          lastSync = Date.now();
          if (response.websocket && !document.hidden) connectWs();
          else disconnectWs();
        }
      } catch (e: any) {
        if (!requestSilent) toast(e.message ?? '加载失败', 'error');
      } finally {
        loading.value = false;
      }
      requestSilent = false;
    } while (refreshQueued && !queuePageUnmounted);
  })().finally(() => { loadingPromise = null; });
  return loadingPromise;
}

function isMine(c: Call): boolean {
  return c.teacher_id === store.teacher?.teacher_id;
}

async function confirmCancel() {
  const target = cancelTarget.value;
  if (!target || cancelling.value.size) return;
  const current = items.value.find(item => item.id === target.id);
  if (!current || current.playback_revision !== target.playback_revision) {
    cancelTarget.value = null;
    toast('队列已更新，请重新选择要撤销的消息。', 'info');
    return;
  }
  await cancel(target);
}

async function cancel(c: Call) {
  const revision = c.playback_revision;
  const cancelledRevision = cancelledRevisions.value.get(c.id);
  if (cancelledRevision !== undefined && revision <= cancelledRevision) return;
  if (cancelling.value.has(c.id)) return;
  cancelling.value = new Set(cancelling.value).add(c.id);
  try {
    await api(`/api/calls/${c.id}`, {method: 'DELETE', kind: 'teacher'});
    cancelTarget.value = null;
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
  if (msg.type === 'queue.updated' && msg.classid === currentClassroom.value?.classid && !document.hidden) load();
});

// 兜底轮询:WebSocket 推送在断线重连/弱网期间可能丢失,定时重查保证队列状态不会卡住。
// 间隔可在「设置 → 队列刷新」里调整(存浏览器本地,下次进入本页生效)。
let pollTimer: ReturnType<typeof setInterval> | null = null;

function onVisibilityChange() {
  if (document.hidden) disconnectWs();
  else load(true);
}

onMounted(() => {
  if (!document.hidden) load();
  document.addEventListener('visibilitychange', onVisibilityChange);
  pollTimer = setInterval(() => {
    if (document.hidden) return;
    // 推送不包含播放器在线状态，连接正常时仍低频同步。
    if (wsConnected() && Date.now() - lastSync < 30_000) return;
    load(true);
  }, getQueuePollMs());
});
onBeforeUnmount(() => {
  queuePageUnmounted = true;
  refreshQueued = false;
  off();
  document.removeEventListener('visibilitychange', onVisibilityChange);
  disconnectWs();
  if (pollTimer) clearInterval(pollTimer);
  pollTimer = null;
});
watch(() => currentClassroom.value?.classid, () => {
  cancelTarget.value = null;
  loading.value = true;
  playbackStatus.value = null;
  items.value = [];
  load();
});
</script>

<template>
  <div class="queue-page">
    <div v-if="playbackStatus" class="queue-status" role="status">
      <div class="status-icon"><Radio :size="19" /></div>
      <div class="status-copy">
        <strong>{{ playbackStatusText(playbackStatus) }}</strong>
        <span>{{ currentClassroom?.name || '当前教室' }} · {{ lastSeenText(playbackStatus.last_seen_at) }}</span>
      </div>
      <span :class="['status-indicator', { offline: !playbackStatus.online }]" />
    </div>
    <div class="queue-summary">
      <div>
        <span class="eyebrow">正在等待播报</span>
        <h2>{{ currentClassroom?.name || '当前教室' }}</h2>
      </div>
      <div class="queue-count">
        <strong>{{ items.length }}</strong>
        <span>条消息</span>
      </div>
    </div>
    <div v-if="loading" class="empty-state">
      <span class="loader" />
      <p>正在同步队列</p>
    </div>
    <div v-else-if="items.length === 0" class="empty-state">
      <div class="empty-symbol"><BellRing :size="24" /></div>
      <strong>队列暂时为空</strong>
      <p>新呼叫和通知会显示在这里。</p>
    </div>
    <div v-else class="queue-list">
      <article v-for="c in items" :key="c.id" class="queue-item">
        <span :class="['item-rail', c.status]" />
        <div class="item-main">
          <div class="item-head">
            <span class="item-kind">
              <Megaphone v-if="c.kind === 'notice'" :size="15" />
              <UserRound v-else :size="15" />
              {{ c.kind === 'notice' ? '文字通知' : '学生呼叫' }}
            </span>
            <span :class="['badge', `st-${c.status}`]">{{ statusText[c.status] || c.status }}</span>
          </div>
          <h3 class="item-title">{{ c.kind === 'notice' ? '通知' : c.student_name }}</h3>
          <p v-if="c.kind === 'notice'" class="item-body notice-text">{{ c.content }}</p>
          <p v-else class="item-body">
            <span>
              <MapPin :size="14" />
              {{ c.location }}
            </span>
            <span v-if="c.reason">{{ c.reason }}</span>
          </p>
          <div class="item-foot">
            <span>
              <UserRound :size="13" />
              {{ c.teacher_name || '教师' }}
            </span>
            <span>
              <Clock3 :size="13" />
              {{ fmt(c.created_at) }}
            </span>
          </div>
        </div>
        <button
          v-if="isMine(c)"
          :disabled="cancelling.has(c.id)"
          :aria-label="cancelling.has(c.id) ? '正在撤销' : '撤销此消息'"
          class="cancel-btn"
          @click="cancelTarget = c">
          <span>{{ cancelling.has(c.id) ? '撤销中…' : '撤销' }}</span>
          <X v-if="!cancelling.has(c.id)" :size="15" />
          <span v-else class="loader-small" />
        </button>
      </article>
    </div>
    <Modal
      :model-value="!!cancelTarget"
      :busy="cancelling.size > 0"
      :title="cancelTarget?.kind === 'notice' ? '撤销文字通知' : '撤销学生呼叫'"
      @update:model-value="cancelTarget = null">
      <div v-if="cancelTarget" class="cancel-summary">
        <p>确定撤销发往「{{ currentClassroom?.name || '当前教室' }}」的这条消息吗？</p>
        <p v-if="cancelTarget.kind === 'notice'">{{ cancelTarget.content }}</p>
        <p v-else>{{ [cancelTarget.student_name, cancelTarget.location, cancelTarget.reason].filter(Boolean).join(' · ') }}</p>
      </div>
      <template #footer>
        <button class="btn btn-secondary" :disabled="cancelling.size > 0" @click="cancelTarget = null">取消</button>
        <button class="btn btn-danger" :disabled="cancelling.size > 0" @click="confirmCancel">
          {{ cancelling.size ? '撤销中…' : '确认撤销' }}
        </button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.cancel-summary {
  display: grid;
  gap: 12px;
  overflow-wrap: anywhere;
}
.cancel-summary p:last-child {
  color: var(--text-secondary);
  white-space: pre-wrap;
}
.queue-status {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 13px 16px;
  margin-bottom: 26px;
  background: rgba(255, 255, 255, 0.78);
  border: 1px solid var(--line, #e7eaf0);
  border-radius: 16px;
}
.status-icon {
  width: 38px;
  height: 38px;
  display: grid;
  place-items: center;
  border-radius: 12px;
  background: #e9f2ff;
  color: #2672d5;
}
.status-copy {
  flex: 1;
  min-width: 0;
  display: grid;
  gap: 2px;
}
.status-copy strong {
  font-size: 0.875rem;
}
.status-copy span {
  font-size: 0.75rem;
  color: #78859a;
  overflow-wrap: anywhere;
}
.status-indicator {
  width: 9px;
  height: 9px;
  border-radius: 50%;
  background: #2cb779;
  box-shadow: 0 0 0 4px rgba(44, 183, 121, 0.12);
}
.status-indicator.offline {
  background: #e2a13c;
  box-shadow: 0 0 0 4px rgba(226, 161, 60, 0.14);
}
.queue-summary {
  display: flex;
  align-items: flex-end;
  justify-content: space-between;
  gap: 16px;
  margin-bottom: 18px;
}
.eyebrow {
  font-size: 0.75rem;
  font-weight: 650;
  color: #7e8ba0;
  letter-spacing: 0.04em;
}
.queue-summary h2 {
  margin-top: 4px;
  font-size: 1.375rem;
  letter-spacing: -0.03em;
}
.queue-count {
  display: flex;
  align-items: baseline;
  gap: 7px;
  color: #7d899d;
}
.queue-count strong {
  font-size: 1.625rem;
  color: #1c293d;
  font-variant-numeric: tabular-nums;
}
.queue-list {
  display: grid;
  gap: 12px;
}
.queue-item {
  position: relative;
  display: flex;
  align-items: flex-start;
  gap: 16px;
  min-width: 0;
  padding: 18px 18px 17px 20px;
  background: var(--surface, #fff);
  border: 1px solid var(--line, #e7eaf0);
  border-radius: 18px;
  box-shadow: 0 8px 24px rgba(30, 48, 82, 0.035);
  overflow: hidden;
}
.item-rail {
  position: absolute;
  left: 0;
  top: 0;
  bottom: 0;
  width: 3px;
  background: #8aa9d0;
}
.item-rail.queued {
  background: #438be4;
}
.item-rail.playing {
  background: #26ad78;
  box-shadow: 0 0 14px rgba(38, 173, 120, 0.35);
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
.item-kind {
  display: flex;
  align-items: center;
  gap: 6px;
  color: #79869b;
  font-size: 0.75rem;
  font-weight: 600;
}
.item-title {
  margin-top: 8px;
  font-size: 1.1875rem;
  line-height: 1.3;
  letter-spacing: -0.02em;
  overflow-wrap: anywhere;
}
.item-body {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 9px;
  margin-top: 6px;
  color: #637189;
  font-size: 0.875rem;
  overflow-wrap: anywhere;
}
.item-body > span {
  display: inline-flex;
  align-items: center;
  gap: 5px;
}
.notice-text {
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  line-height: 1.55;
}
.item-foot {
  display: flex;
  flex-wrap: wrap;
  gap: 13px;
  margin-top: 13px;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.item-foot span {
  display: inline-flex;
  align-items: center;
  gap: 5px;
}
.badge {
  padding: 4px 9px;
  border-radius: 999px;
  font-size: 0.75rem;
  font-weight: 650;
  white-space: nowrap;
}
.st-queued {
  background: #eaf2ff;
  color: #286fc5;
}
.st-playing {
  background: #e8f7ef;
  color: #22895d;
}
.st-pending {
  background: #f0f1f4;
  color: #717d91;
}
.cancel-btn {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  flex: none;
  padding: 8px 11px;
  border-radius: 11px;
  background: #fff1ef;
  color: #c6473e;
  font-size: 0.75rem;
  font-weight: 600;
  transition:
    transform 0.12s ease,
    background 0.15s ease;
}
.cancel-btn:hover:not(:disabled) {
  background: #ffe5e2;
}
.cancel-btn:active:not(:disabled) {
  transform: scale(0.97);
}
.cancel-btn:disabled {
  opacity: 0.55;
  cursor: wait;
}
.empty-state {
  min-height: 245px;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 8px;
  text-align: center;
  color: #7d899c;
  background: rgba(255, 255, 255, 0.56);
  border: 1px dashed #d9e0ea;
  border-radius: 20px;
}
.empty-state > strong {
  color: #26344a;
}
.empty-state p {
  font-size: 0.8125rem;
}
.empty-symbol {
  width: 50px;
  height: 50px;
  display: grid;
  place-items: center;
  margin-bottom: 5px;
  border-radius: 16px;
  background: #edf4ff;
  color: #387bc9;
}
.loader,
.loader-small {
  border: 2px solid #d5e0ef;
  border-top-color: #4588d5;
  border-radius: 50%;
  animation: spin 0.8s linear infinite;
}
.loader {
  width: 23px;
  height: 23px;
}
.loader-small {
  width: 14px;
  height: 14px;
}
.page-head {
  padding: 0;
  margin: 0 0 24px;
}
.page-head .title {
  display: none;
}
.queue-page {
  padding: 8px 0 28px;
}

@keyframes spin {
  to {
    transform: rotate(1turn);
  }
}
</style>
