<script setup lang="ts">
import { ref, onMounted, onBeforeUnmount, watch } from 'vue';
import { api } from '../lib/api';
import { currentClassroom } from '../lib/store';
import { toast } from '../lib/toast';

interface Call {
  id: string;
  student_name: string;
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
      `/api/calls?classid=${cid}&status=played,cancelled&page=${page.value}&page_size=${pageSize}`,
      { kind: 'teacher' },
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
  return new Date(t).toLocaleString('zh-CN', { hour12: false });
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
      <p class="caption">{{ currentClassroom?.name || '' }} · 已播报记录(保留 30 天)</p>
    </div>

    <div v-if="loading" class="empty">加载中…</div>
    <div v-else-if="items.length === 0" class="empty">
      <i class="fa-solid fa-clock-rotate-left empty-icon" />
      <p>暂无历史记录</p>
    </div>
    <div v-else class="list">
      <div v-for="c in items" :key="c.id" class="card item">
        <div class="item-main">
          <div class="item-head">
            <span class="item-name">{{ c.student_name }}</span>
            <span class="badge" :class="c.status === 'cancelled' ? 'st-cancelled' : 'st-played'">
              {{ c.status === 'cancelled' ? '已撤销' : '已播' }}
            </span>
          </div>
          <div class="item-meta">
            <i class="fa-solid fa-location-dot" /> {{ c.location }}
            <template v-if="c.reason"> · {{ c.reason }}</template>
          </div>
          <div class="item-foot caption">{{ c.teacher_name }} · {{ fmt(c.played_at || c.created_at) }}</div>
        </div>
      </div>
      <div v-if="loadingMore" class="empty">加载更多…</div>
      <div v-else-if="done && items.length > 0" class="empty caption">没有更多了</div>
    </div>
  </div>
</template>

<style scoped>
.history-page { padding: 0 16px; }
.page-head { padding: 20px 0 12px; }
.page-head .title { margin-bottom: 2px; }
.list { display: flex; flex-direction: column; gap: 12px; }
.item { padding: 14px 16px; }
.item-head { display: flex; align-items: center; gap: 10px; }
.item-name { font-size: 18px; font-weight: 700; letter-spacing: -0.01em; }
.item-meta { font-size: 14px; color: var(--text-secondary); margin-top: 2px; }
.item-foot { margin-top: 6px; }
.badge { font-size: 11px; padding: 2px 10px; border-radius: 999px; }
.st-played { background: rgba(52,199,89,0.14); color: #248a3d; }
.st-cancelled { background: rgba(255,59,48,0.12); color: var(--red); }
.empty { text-align: center; color: var(--text-tertiary); padding: 40px 0; }
.empty-icon { font-size: 44px; color: var(--gray-4); margin-bottom: 12px; display: block; }
</style>
