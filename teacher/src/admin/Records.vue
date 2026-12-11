<script lang="ts" setup>
import {onMounted, ref} from 'vue';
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
      <input v-model="filterClassroom" class="field" placeholder="教室 ID"/>
      <input v-model="filterTeacher" class="field" placeholder="教师 ID"/>
      <button class="btn btn-primary" @click="page = 1; load()">查询</button>
      <button :disabled="exporting" class="btn btn-secondary" @click="exportCsv"><i class="fa-solid fa-file-csv"/> {{ exporting ? '导出中…' : '导出' }}</button>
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
              <i v-if="c.kind === 'notice'"
                 class="fa-solid fa-bullhorn kind-icon"/>{{ c.kind === 'notice' ? '通知' : c.student_name }}
            </td>
            <td>{{ c.kind === 'notice' ? '—' : c.location }}</td>
            <td>{{ (c.kind === 'notice' ? c.content : c.reason) || '—' }}</td>
            <td>{{ c.teacher_name || '—' }}</td>
            <td>{{ c.classroom_name || '—' }}</td>
            <td><span :class="`st-${c.status}`" class="badge">{{ statusText[c.status] || c.status }}</span></td>
            <td class="time">{{ fmt(c.created_at) }}</td>
          </tr>
          </tbody>
        </table>
      </div>
      <div class="pager">
        <button :disabled="page <= 1" class="btn btn-secondary" @click="page--; load()">上一页</button>
        <span class="caption">第 {{ page }} 页 · 共 {{ total }} 条</span>
        <button :disabled="page * pageSize >= total" class="btn btn-secondary" @click="page++; load()">下一页</button>
      </div>
    </template>
  </div>
</template>

<style scoped>
.toolbar {
  display: flex;
  gap: 12px;
  margin-bottom: 16px;
  flex-wrap: wrap;
}

.toolbar .field {
  max-width: 180px;
}

.table-wrap {
  overflow-x: auto;
}

.table {
  width: 100%;
  min-width: 1000px;
  table-layout: fixed;
  border-collapse: collapse;
  font-size: 14px;
}

.table th, .table td {
  padding: 12px 16px;
  text-align: left;
}

.table thead th {
  white-space: nowrap;
  color: var(--text-tertiary);
  font-weight: 500;
  border-bottom: 1px solid var(--separator);
}

.table th:nth-child(1) { width: 14%; }
.table th:nth-child(2),
.table th:nth-child(4),
.table th:nth-child(5),
.table th:nth-child(6) { width: 10%; }
.table th:nth-child(3) { width: 28%; }
.table th:nth-child(7) { width: 18%; }

.table td {
  white-space: normal;
  overflow-wrap: anywhere;
  vertical-align: top;
}

.table tbody tr + tr td {
  border-top: 1px solid var(--separator);
}

.strong {
  font-weight: 600;
}

.kind-icon {
  color: var(--blue);
  margin-right: 6px;
}

.time {
  color: var(--text-secondary);
  font-size: 13px;
}

.badge {
  display: inline-block;
  white-space: nowrap;
  font-size: 12px;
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

.pager {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: center;
  gap: 16px;
  margin-top: 16px;
}

.empty {
  text-align: center;
  color: var(--text-tertiary);
  padding: 40px;
}
</style>
