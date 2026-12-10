<script lang="ts" setup>
import {onBeforeUnmount, onMounted, ref, watch} from 'vue';
import {api} from '../lib/api';
import {currentClassroom} from '../lib/store';
import {toast} from '../lib/toast';
import Modal from '../components/Modal.vue';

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
    <div class="page-head">
      <h1 class="title">呼叫历史</h1>
      <p class="caption">{{ currentClassroom?.name || '' }} · 历史记录(保留 30 天)</p>
    </div>

    <div v-if="loading" class="empty">加载中…</div>
    <div v-else-if="items.length === 0" class="empty">
      <i class="fa-solid fa-clock-rotate-left empty-icon"/>
      <p>暂无历史记录</p>
    </div>
    <div v-else class="list">
      <div v-for="c in items" :key="c.id" class="card item">
        <div class="item-main">
          <div class="item-head">
            <span class="item-name">
              <i v-if="c.kind === 'notice'"
                 class="fa-solid fa-bullhorn kind-icon"/>{{ c.kind === 'notice' ? '通知' : c.student_name }}
            </span>
            <span :class="`st-${c.status}`" class="badge">
              {{ statusLabel(c.status) }}
            </span>
          </div>
          <div v-if="c.kind === 'notice'" class="item-meta notice-text">{{ c.content }}</div>
          <div v-else class="item-meta">
            <i class="fa-solid fa-location-dot"/> {{ c.location }}
            <template v-if="c.reason"> · {{ c.reason }}</template>
          </div>
          <div class="item-foot caption">{{ c.teacher_name }} · {{ fmt(c.played_at || c.created_at) }}</div>
          <div class="item-actions">
            <button v-if="c.status !== 'expired' && isToday(c.created_at)" class="repeat-btn" @click="openRepeat(c)">
              <i class="fa-solid fa-rotate-right"/> 重复播报
            </button>
          </div>
        </div>
      </div>
      <div v-if="loadingMore" class="empty">加载更多…</div>
      <div v-else-if="done && items.length > 0" class="empty caption">没有更多了</div>
    </div>

    <!-- 重复播报二次确认 -->
    <Modal v-model="showRepeat" :busy="repeating" title="重复播报">
      <p class="caption" style="margin-bottom: 12px">
        将把下面这条重新推送到「{{ currentClassroom?.name || '当前教室' }}」的播报队列
      </p>
      <div class="repeat-card">
        <div class="repeat-name">
          <i v-if="repeatTarget?.kind === 'notice'" class="fa-solid fa-bullhorn kind-icon"/>
          {{ repeatTarget?.kind === 'notice' ? '通知' : repeatTarget?.student_name }}
        </div>
        <div v-if="repeatTarget?.kind === 'notice'" class="repeat-body">{{ repeatTarget?.content }}</div>
        <div v-else class="repeat-body">
          {{ repeatTarget?.location }}
          <template v-if="repeatTarget?.reason"> · {{ repeatTarget?.reason }}</template>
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
  padding: 0 16px;
}

.page-head {
  padding: 20px 0 12px;
}

.page-head .title {
  margin-bottom: 2px;
}

.list {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.item {
  padding: 14px 16px;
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

.item-actions {
  display: flex;
  justify-content: flex-end;
  margin-top: 10px;
}

.repeat-btn {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  background: rgba(10, 132, 255, 0.1);
  color: var(--blue);
  font-weight: 600;
  font-size: 14px;
  padding: 8px 16px;
  border-radius: 999px;
}

.repeat-btn:active {
  transform: scale(0.95);
}

.repeat-card {
  border: 1px solid var(--separator);
  border-radius: var(--radius-md);
  padding: 12px 14px;
  background: var(--bg-elevated);
}

.repeat-name {
  font-size: 17px;
  font-weight: 700;
}

.repeat-body {
  font-size: 14px;
  color: var(--text-secondary);
  margin-top: 4px;
  line-height: 1.5;
  word-break: break-word;
}

.badge {
  font-size: 11px;
  padding: 2px 10px;
  border-radius: 999px;
}

.st-played {
  background: rgba(52, 199, 89, 0.14);
  color: #248a3d;
}

.st-cancelled {
  background: rgba(255, 59, 48, 0.12);
  color: var(--red);
}

.st-expired {
  background: rgba(142, 142, 147, 0.16);
  color: var(--text-secondary);
}

.empty {
  text-align: center;
  color: var(--text-tertiary);
  padding: 40px 0;
}

.empty-icon {
  font-size: 44px;
  color: var(--gray-4);
  margin-bottom: 12px;
  display: block;
}
</style>
