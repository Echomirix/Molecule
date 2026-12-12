<script lang="ts" setup>
import {onBeforeUnmount, onMounted, ref, watch} from 'vue';
import {api} from '../lib/api';
import {currentClassroom} from '../lib/store';
import {toast} from '../lib/toast';
import Modal from '../components/Modal.vue';
import {BellRing, Clock3, MapPin, Megaphone, RotateCw, UserRound} from '@lucide/vue';

interface Call {
  id: string;
  kind: string;          // call=呼叫学生,notice=通知
  student_name: string;
  content: string;
  reason: string;
  location: string;
  teacher_name: string;
  status: string;
  played_at: string | null;
  created_at: string;
}

const items = ref<Call[]>([]);
const total = ref(0);
const page = ref(1);
const pageSize = 20;
const loading = ref(false);
const loadingMore = ref(false);
const done = ref(false);

async function load(reset = false) {
  const cid = currentClassroom.value?.classid;
  if (!cid) return;
  if (reset) {
    page.value = 1;
    done.value = false;
    loading.value = true;
  } else {
    loadingMore.value = true;
  }
  try {
    const r = await api<{ items: Call[]; total: number }>(
        `/api/calls?classid=${cid}&status=played,cancelled,expired&page=${page.value}&page_size=${pageSize}`,
        {kind: 'teacher'},
    );
    if (reset) {
      items.value = r.items;
    } else {
      items.value = items.value.concat(r.items);
    }
    total.value = r.total;
    if (items.value.length >= r.total) done.value = true;
  } catch (e: any) {
    toast(e.message ?? '加载失败', 'error');
  } finally {
    loading.value = false;
    loadingMore.value = false;
  }
}

function loadMore() {
  if (loadingMore.value || done.value) return;
  page.value += 1;
  load(false);
}

function onScroll() {
  const el = document.scrollingElement || document.documentElement;
  if (el.scrollTop + el.clientHeight >= el.scrollHeight - 200) {
    loadMore();
  }
}

function fmt(t: string | null) {
  if (!t) return '';
  return new Date(t).toLocaleString('zh-CN', {hour12: false});
}

function statusLabel(status: string) {
  const labels: Record<string, string> = {played: '已播', cancelled: '已撤销', expired: '已过期'};
  return labels[status] || status;
}

function isToday(timestamp: string) {
  const shanghaiDay = (value: string | Date) =>
      new Date(new Date(value).getTime() + 8 * 60 * 60_000).toISOString().slice(0, 10);
  return shanghaiDay(timestamp) === shanghaiDay(new Date());
}

// ---- 重复播报 ----
const showRepeat = ref(false);
const repeatTarget = ref<Call | null>(null);
const repeating = ref(false);

function openRepeat(c: Call) {
  repeatTarget.value = c;
  showRepeat.value = true;
}

async function doRepeat() {
  if (repeating.value) return;
  const c = repeatTarget.value;
  if (!c) return;
  repeating.value = true;
  try {
    const r = await api<{ classroom_online: boolean }>(`/api/calls/${c.id}/requeue`, {
      method: 'POST',
      kind: 'teacher',
    });
    showRepeat.value = false;
    toast(r.classroom_online ? '已重新加入播报队列' : '教室当前不在线,已加入队列', 'success');
    load(true);
  } catch (e: any) {
    toast(e.message ?? '重复播报失败', 'error');
  } finally {
    repeating.value = false;
  }
}

onMounted(() => {
  load(true);
  window.addEventListener('scroll', onScroll);
});
onBeforeUnmount(() => window.removeEventListener('scroll', onScroll));
watch(() => currentClassroom.value?.classid, () => load(true));
</script>

<template>
  <div class="history-page">
    <div class="history-summary">
      <div>
        <span class="eyebrow">最近 30 天</span>
        <h2>{{ currentClassroom?.name || '当前教室' }}</h2>
      </div>
      <div class="history-count">
        <strong>{{ total }}</strong>
        <span>条记录</span>
      </div>
    </div>
    <div v-if="loading" class="empty-state">
      <span class="loader" />
      <p>正在加载历史</p>
    </div>
    <div v-else-if="items.length === 0" class="empty-state">
      <span class="empty-symbol"><Clock3 :size="22" /></span>
      <strong>还没有历史记录</strong>
      <p>完成播报后，记录会出现在这里。</p>
    </div>
    <div v-else class="history-list">
      <article v-for="c in items" :key="c.id" class="history-item">
        <div class="history-main">
          <div class="history-top">
            <span class="history-type">
              <Megaphone v-if="c.kind === 'notice'" :size="15" />
              <UserRound v-else :size="15" />
              {{ c.kind === 'notice' ? '文字通知' : '学生呼叫' }}
            </span>
            <span :class="['badge', `st-${c.status}`]">{{ statusLabel(c.status) }}</span>
          </div>
          <h3>{{ c.kind === 'notice' ? '通知' : c.student_name }}</h3>
          <p v-if="c.kind === 'notice'" class="history-content">{{ c.content }}</p>
          <p v-else class="history-content history-location">
            <span>
              <MapPin :size="14" />
              {{ c.location }}
            </span>
            <span v-if="c.reason">{{ c.reason }}</span>
          </p>
          <div class="history-foot">
            <span>
              <UserRound :size="13" />
              {{ c.teacher_name || '教师' }}
            </span>
            <span>
              <Clock3 :size="13" />
              {{ fmt(c.played_at || c.created_at) }}
            </span>
          </div>
        </div>
        <button v-if="c.status !== 'expired' && isToday(c.created_at)" class="repeat-btn" @click="openRepeat(c)">
          <RotateCw :size="15" />
          重复播报
        </button>
      </article>
      <div v-if="loadingMore" class="load-more">
        <span class="loader" />
        <span>正在加载更多</span>
      </div>
      <div v-else-if="done && items.length > 0" class="end-note">已显示全部记录</div>
    </div>

    <!-- 重复播报二次确认 -->
    <Modal v-model="showRepeat" :busy="repeating" title="重复播报">
      <p class="caption" style="margin-bottom: 12px">
        将把下面这条重新推送到「{{ currentClassroom?.name || '当前教室' }}」的播报队列
      </p>
      <div class="repeat-card">
        <div class="repeat-name">
          <Megaphone v-if="repeatTarget?.kind === 'notice'" :size="16" class="kind-icon" />
          {{ repeatTarget?.kind === 'notice' ? '通知' : repeatTarget?.student_name }}
        </div>
        <div v-if="repeatTarget?.kind === 'notice'" class="repeat-body">{{ repeatTarget?.content }}</div>
        <div v-else class="repeat-body">
          {{ repeatTarget?.location }}
          <template v-if="repeatTarget?.reason">· {{ repeatTarget?.reason }}</template>
        </div>
      </div>
      <template #footer>
        <button :disabled="repeating" class="btn btn-secondary" @click="showRepeat = false">取消</button>
        <button :disabled="repeating" class="btn btn-primary" @click="doRepeat">
          {{ repeating ? '提交中…' : '确认重复播报' }}
        </button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.history-page {
  padding: 8px 0 28px;
}
.history-summary {
  display: flex;
  align-items: flex-end;
  justify-content: space-between;
  gap: 16px;
  margin-bottom: 18px;
}
.eyebrow {
  font-size: 0.75rem;
  font-weight: 650;
  letter-spacing: 0.04em;
  color: #7e8ba0;
}
.history-summary h2 {
  margin-top: 4px;
  font-size: 1.375rem;
  letter-spacing: -0.03em;
}
.history-count {
  display: flex;
  align-items: baseline;
  gap: 7px;
  color: #7d899d;
}
.history-count strong {
  font-size: 1.625rem;
  color: #1c293d;
  font-variant-numeric: tabular-nums;
}
.history-list {
  display: grid;
  gap: 12px;
}
.history-item {
  display: flex;
  align-items: flex-start;
  gap: 14px;
  min-width: 0;
  padding: 18px;
  background: var(--surface, #fff);
  border: 1px solid var(--line, #e7eaf0);
  border-radius: 18px;
  box-shadow: 0 8px 24px rgba(30, 48, 82, 0.035);
}
.history-main {
  flex: 1;
  min-width: 0;
}
.history-top {
  display: flex;
  align-items: center;
  gap: 10px;
}
.history-type {
  display: flex;
  align-items: center;
  gap: 6px;
  color: #78869b;
  font-size: 0.75rem;
  font-weight: 600;
}
.history-main h3 {
  margin-top: 8px;
  font-size: 1.125rem;
  line-height: 1.35;
  overflow-wrap: anywhere;
}
.history-content {
  margin-top: 6px;
  color: #65738a;
  font-size: 0.875rem;
  line-height: 1.55;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
}
.history-location {
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
}
.history-location span:first-child {
  display: flex;
  align-items: center;
  gap: 5px;
}
.history-foot {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
  margin-top: 13px;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.history-foot span {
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
.st-played {
  background: #e8f7ef;
  color: #22895d;
}
.st-cancelled {
  background: #fff0ee;
  color: #c6473e;
}
.st-expired {
  background: #eef0f4;
  color: #717d91;
}
.repeat-btn {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  flex: none;
  padding: 9px 12px;
  border-radius: 11px;
  background: #edf4ff;
  color: #286fc5;
  font-size: 0.75rem;
  font-weight: 650;
  transition:
    transform 0.12s ease,
    background 0.15s ease;
}
.repeat-btn:hover {
  background: #e2edff;
}
.repeat-btn:active {
  transform: scale(0.97);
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
.loader {
  width: 22px;
  height: 22px;
  border: 2px solid #d5e0ef;
  border-top-color: #4588d5;
  border-radius: 50%;
  animation: history-spin 0.8s linear infinite;
}
.load-more,
.end-note {
  display: flex;
  justify-content: center;
  align-items: center;
  gap: 8px;
  padding: 20px;
  color: var(--text-tertiary);
  font-size: 0.8125rem;
}
.repeat-card {
  padding: 15px;
  border: 1px solid var(--line, #e7eaf0);
  border-radius: 15px;
  background: #f8faff;
}
.repeat-name {
  display: flex;
  align-items: center;
  gap: 7px;
  font-size: 1rem;
  font-weight: 650;
  overflow-wrap: anywhere;
}
.repeat-body {
  margin-top: 7px;
  color: #68758a;
  font-size: 0.875rem;
  line-height: 1.55;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
}
.repeat-name .kind-icon {
  color: #3177ce;
}
.page-head {
  padding: 0;
  margin: 0;
}
.page-head .title {
  display: none;
}
@keyframes history-spin {
  to {
    transform: rotate(360deg);
  }
}
@media (max-width: 520px) {
  .history-item {
    flex-direction: column;
    gap: 12px;
  }
  .repeat-btn {
    align-self: flex-end;
  }
  .history-summary h2 {
    font-size: 1.1875rem;
  }
}
@media (prefers-reduced-motion: reduce) {
  .loader {
    animation: none;
  }
  .repeat-btn {
    transition: none;
  }
}
.repeat-card {
  border: 1px solid var(--separator);
  border-radius: var(--radius-md);
  padding: 12px 14px;
  background: var(--bg-elevated);
}

.repeat-name {
  font-size: 1.0625rem;
  font-weight: 700;
}

.repeat-body {
  font-size: 0.875rem;
  color: var(--text-secondary);
  margin-top: 4px;
  line-height: 1.5;
  word-break: break-word;
}

@keyframes spin {
  to {
    transform: rotate(1turn);
  }
}
</style>
