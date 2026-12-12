<script lang="ts" setup>
import {onMounted, ref} from 'vue';
import {Search, Download, Megaphone, ChevronLeft, ChevronRight, RotateCw} from '@lucide/vue';
import {api, getToken} from '../lib/api';
import {toast} from '../lib/toast';
import {runPending} from '../lib/pending';

interface Call {
  id: string;
  kind: string;          // call=呼叫学生,notice=通知
  student_name: string;
  content: string;
  reason: string;
  location: string;
  teacher_name: string;
  classroom_name: string | null;
  status: string;
  created_at: string;
}

const items = ref<Call[]>([]);
const total = ref(0);
const page = ref(1);
const pageSize = 20;
const loading = ref(false);
const exporting = ref(false);
const filterClassroom = ref('');
const filterTeacher = ref('');
const activeFilter = ref(false);

const statusText: Record<string, string> = {
  pending: '待入队', queued: '待播', playing: '播放中', played: '已播', cancelled: '已撤销', expired: '已过期',
};

async function load() {
  loading.value = true;
  try {
    const params = new URLSearchParams({page: String(page.value), page_size: String(pageSize)});
    if (filterClassroom.value) params.set('classid', filterClassroom.value);
    if (filterTeacher.value) params.set('teacher_id', filterTeacher.value);
    const r = await api<{ items: Call[]; total: number }>(`/api/admin/calls?${params}`);
    items.value = r.items;
    total.value = r.total;
  } finally {
    loading.value = false;
  }
}

onMounted(load);

async function exportCsv() {
  await runPending(exporting, async () => {
    try {
      const params = new URLSearchParams();
      if (filterClassroom.value) params.set('classid', filterClassroom.value);
      if (filterTeacher.value) params.set('teacher_id', filterTeacher.value);
      const token = getToken('admin');
      const res = await fetch(`/api/admin/calls/export?${params}`, {
        headers: {Authorization: `Bearer ${token}`},
      });
      if (!res.ok) throw new Error('导出失败');
      const blob = await res.blob();
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = 'calls.csv';
      a.click();
      URL.revokeObjectURL(url);
    } catch (e: any) {
      toast(e.message ?? '导出失败', 'error');
    }
  });
}

function fmt(t: string) {
  const d = new Date(t);
  return d.toLocaleString('zh-CN', {hour12: false});
}
</script>

<template>
  <div>
    <div class="toolbar">
      <label class="filter-input">
        <Search :size="16" />
        <input v-model="filterClassroom" placeholder="教室编号" />
      </label>
      <label class="filter-input">
        <Search :size="16" />
        <input v-model="filterTeacher" placeholder="教师编号" />
      </label>
      <button
        class="btn btn-primary"
        @click="
          page = 1;
          load();
        ">
        <Search :size="16" />
        筛选
      </button>
      <button :disabled="exporting" class="btn btn-secondary" @click="exportCsv">
        <Download :size="16" />
        {{ exporting ? '导出中…' : '导出 CSV' }}
      </button>
    </div>

    <div v-if="loading" class="empty">加载中…</div>
    <div v-else-if="items.length === 0" class="empty">暂无记录</div>
    <template v-else>
      <div class="table-wrap card">
        <table class="table">
          <thead>
            <tr>
              <th>对象</th>
              <th>地点</th>
              <th>原因 / 内容</th>
              <th>教师</th>
              <th>教室</th>
              <th>状态</th>
              <th>时间</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="c in items" :key="c.id">
              <td class="strong">
                <Megaphone v-if="c.kind === 'notice'" :size="15" class="kind-icon" />
                {{ c.kind === 'notice' ? '通知' : c.student_name }}
              </td>
              <td>{{ c.kind === 'notice' ? '—' : c.location }}</td>
              <td>{{ (c.kind === 'notice' ? c.content : c.reason) || '—' }}</td>
              <td>{{ c.teacher_name || '—' }}</td>
              <td>{{ c.classroom_name || '—' }}</td>
              <td>
                <span :class="`st-${c.status}`" class="badge">{{ statusText[c.status] || c.status }}</span>
              </td>
              <td class="time">{{ fmt(c.created_at) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div class="mobile-records">
        <article v-for="c in items" :key="c.id" class="record-card">
          <div class="record-top">
            <span class="record-kind">
              <Megaphone v-if="c.kind === 'notice'" :size="15" />
              {{ c.kind === 'notice' ? '文字通知' : '学生呼叫' }}
            </span>
            <span :class="`st-${c.status}`" class="badge">{{ statusText[c.status] || c.status }}</span>
          </div>
          <strong class="record-subject">
            {{ c.kind === 'notice' ? c.content || '文字通知' : c.student_name || '学生' }}
          </strong>
          <div v-if="c.kind !== 'notice'" class="record-reason">
            <span>地点</span>
            {{ c.location || '—' }}
            <template v-if="c.reason">
              <i>·</i>
              {{ c.reason }}
            </template>
          </div>
          <div class="record-meta">
            <span>{{ c.teacher_name || '—' }} · {{ c.classroom_name || '未命名教室' }}</span>
            <time>{{ fmt(c.created_at) }}</time>
          </div>
        </article>
      </div>
      <div class="pager">
        <button
          :disabled="page <= 1"
          class="btn btn-secondary"
          @click="
            page--;
            load();
          ">
          <ChevronLeft :size="16" />
          上一页
        </button>
        <span class="caption">第 {{ page }} 页 · 共 {{ total }} 条</span>
        <button
          :disabled="page * pageSize >= total"
          class="btn btn-secondary"
          @click="
            page++;
            load();
          ">
          下一页
          <ChevronRight :size="16" />
        </button>
      </div>
    </template>
  </div>
</template>

<style scoped>
.toolbar {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 10px;
  margin-bottom: 16px;
}
.filter-input {
  height: 43px;
  min-width: 0;
  display: flex;
  align-items: center;
  gap: 9px;
  padding: 0 13px;
  background: #fff;
  border: 1px solid #e4eaf2;
  border-radius: 12px;
  color: var(--text-tertiary);
}
.filter-input:focus-within {
  border-color: var(--text-tertiary);
  box-shadow: 0 0 0 3px #1675e515;
}
.toolbar > .btn {
  justify-content: center;
}
.filter-input input {
  width: 100%;
  min-width: 0;
  border: 0;
  outline: 0;
  background: transparent;
  color: #33445b;
  font: inherit;
  font-size: 0.8125rem;
}
.table-wrap {
  overflow-x: auto;
  background: rgba(255, 255, 255, 0.9);
  border: 1px solid #e7edf4;
  border-radius: 18px;
  box-shadow: 0 5px 18px #20365108;
}
.table {
  width: 100%;
  min-width: 960px;
  table-layout: fixed;
  border-collapse: collapse;
  font-size: 0.8125rem;
}
.table th,
.table td {
  padding: 14px 15px;
  text-align: left;
  border-bottom: 1px solid #edf0f5;
}
.table th {
  color: var(--text-tertiary);
  font-size: 0.75rem;
  font-weight: 650;
  white-space: nowrap;
  background: #fbfcfe;
}
.table th:nth-child(1) {
  width: 14%;
}
.table th:nth-child(2) {
  width: 10%;
}
.table th:nth-child(3) {
  width: 27%;
}
.table th:nth-child(4) {
  width: 13%;
}
.table th:nth-child(5) {
  width: 12%;
}
.table th:nth-child(6) {
  width: 10%;
}
.table th:nth-child(7) {
  width: 14%;
}
.table td {
  vertical-align: top;
  overflow-wrap: anywhere;
  color: #46566c;
}
.table tbody tr:last-child td {
  border-bottom: 0;
}
.table tbody tr:hover {
  background: #fafcff;
}
.strong {
  font-weight: 620;
  color: #2b3c54 !important;
}
.kind-icon {
  display: inline-block;
  margin: 0 6px -3px 0;
  color: #7e58c4;
}
.time {
  font-size: 0.75rem;
  color: #8794a5 !important;
  font-variant-numeric: tabular-nums;
}
.badge {
  display: inline-flex;
  padding: 5px 9px;
  border-radius: 99px;
  background: #f1f3f6;
  color: #7c8999;
  font-size: 0.75rem;
  font-weight: 600;
  white-space: nowrap;
}
.st-queued {
  background: #edf4ff;
  color: #3676c4;
}
.st-playing {
  background: #fff4e2;
  color: #a96d16;
}
.st-played {
  background: #eaf7ef;
  color: #31855b;
}
.st-cancelled {
  background: #fff0ef;
  color: #bd5c54;
}
.st-expired {
  background: #f0f2f5;
  color: #7d8999;
}
.pager {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: center;
  gap: 12px;
  margin-top: 17px;
}
.caption {
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.empty {
  min-height: 180px;
  display: grid;
  place-items: center;
  color: var(--text-tertiary);
  font-size: 0.8125rem;
}
.mobile-records {
  display: none;
}
@media (max-width: 680px) {
  .toolbar > .btn {
    min-width: 0;
    padding: 0 10px;
    font-size: 0.75rem;
    gap: 6px;
  }
  .table-wrap {
    display: none;
  }
  .mobile-records {
    display: grid;
    gap: 10px;
  }
  .record-card {
    display: grid;
    gap: 10px;
    padding: 15px;
    background: rgba(255, 255, 255, 0.94);
    border: 1px solid #e7edf4;
    border-radius: 16px;
    box-shadow: 0 4px 14px #20365107;
  }
  .record-top,
  .record-meta {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
  }
  .record-kind {
    display: flex;
    align-items: center;
    gap: 6px;
    color: #8260bd;
    font-size: 0.75rem;
    font-weight: 600;
  }
  .record-subject {
    font-size: 0.875rem;
    line-height: 1.5;
    color: #2c3d54;
    overflow-wrap: anywhere;
  }
  .record-reason {
    display: flex;
    flex-wrap: wrap;
    gap: 7px;
    color: #65748a;
    font-size: 0.75rem;
  }
  .record-reason span {
    color: var(--text-tertiary);
  }
  .record-reason i {
    font-style: normal;
    color: #bbc4cf;
  }
  .record-meta {
    padding-top: 9px;
    border-top: 1px solid #eef1f5;
    color: var(--text-tertiary);
    font-size: 0.75rem;
  }
  .record-meta time {
    flex: none;
    font-variant-numeric: tabular-nums;
  }
}
@media (min-width: 970px) {
  .toolbar {
    grid-template-columns: repeat(2, minmax(0, 15rem)) auto auto;
    justify-content: start;
  }
  .toolbar .btn {
    font-size: 0.9375rem;
  }
}
.record-meta,
.record-reason {
  overflow-wrap: anywhere;
  flex-wrap: wrap;
}
.record-meta span {
  min-width: 0;
}
.table td,
.table th {
  font-size: 0.875rem;
}
.table .time {
  font-size: 0.8125rem;
}
.table th:nth-child(4),
.table th:nth-child(5) {
  width: 10%;
}
.table th:nth-child(7) {
  width: 19%;
}
</style>
