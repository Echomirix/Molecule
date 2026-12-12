<script lang="ts" setup>
import {onMounted, ref} from 'vue';
import {ScrollText, ChevronLeft, ChevronRight, CalendarClock, ChevronDown} from '@lucide/vue';
import {api} from '../lib/api';

interface Log {
  id: string;
  action: string;
  target_type: string | null;
  target_id: string | null;
  detail: any;
  ip: string | null;
  created_at: string;
}

const items = ref<Log[]>([]);
const total = ref(0);
const page = ref(1);
const pageSize = 20;
const loading = ref(false);

const actionText: Record<string, string> = {
  'teacher.create': '创建教师',
  'teacher.update': '编辑教师',
  'teacher.delete': '删除教师',
  'teacher.authorize': '授权教室',
  'teacher.unauthorize': '取消授权',
  'device.revoke': '吊销设备',
  'device.revoke_all': '吊销全部设备',
  'bindcode.create': '生成绑定码',
  'admin.change_password': '修改密码',
  'classroom.rename': '教室改名',
  'classroom.delete': '删除教室',
};

async function load() {
  loading.value = true;
  try {
    const r = await api<{
      items: Log[];
      total: number
    }>(`/api/admin/audit-logs?page=${page.value}&page_size=${pageSize}`);
    items.value = r.items;
    total.value = r.total;
  } finally {
    loading.value = false;
  }
}

onMounted(load);

function fmt(t: string) {
  return new Date(t).toLocaleString('zh-CN', {hour12: false});
}

const targetLabels: Record<string, string> = {teacher: '教师', classroom: '教室', admin: '管理员'};

function detailText(log: Log): string {
  const lines: string[] = [];
  if (log.target_id) {
    const label = targetLabels[log.target_type ?? ''] ?? '对象';
    lines.push(label + '编号　' + log.target_id);
  }
  let detail = log.detail;
  if (typeof detail === 'string') {
    try { detail = JSON.parse(detail); } catch { /* 保留纯文本日志 */ }
  }
  if (detail != null && typeof detail === 'object') {
    const labels: Record<string, string> = {
      name: '名称', disabled: '停用', classroom_ids: '教室编号', classid: '教室编号',
      token_id: '设备编号', count: '数量',
    };
    for (const [key, value] of Object.entries(detail)) {
      const text = typeof value === 'boolean' ? (value ? '是' : '否')
        : typeof value === 'object' ? JSON.stringify(value) : String(value);
      lines.push((labels[key] ?? key) + '　' + text);
    }
  } else if (detail != null && String(detail).trim()) {
    lines.push(String(detail));
  }
  return lines.join('\n');
}
</script>

<template>
  <div>
    <div v-if="loading" class="empty">加载中…</div>
    <div v-else-if="items.length === 0" class="empty">暂无日志</div>
    <template v-else>
      <div class="group">
        <div v-for="l in items" :key="l.id" class="row log-row">
          <span class="log-icon"><ScrollText :size="17" /></span>
          <div class="log-main">
            <div class="log-action">{{ actionText[l.action] || l.action }}</div>
            <details v-if="detailText(l)" class="log-detail">
              <summary>
                查看操作详情
                <ChevronDown :size="13" />
              </summary>
              <code>{{ detailText(l) }}</code>
            </details>
            <span v-else class="caption">无附加信息</span>
          </div>
          <div class="log-meta">
            <div class="log-time">
              <CalendarClock :size="14" />
              {{ fmt(l.created_at) }}
            </div>
            <div class="log-ip">{{ l.ip || '' }}</div>
          </div>
        </div>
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
.group {
  overflow: hidden;
  background: rgba(255, 255, 255, 0.9);
  border: 1px solid #e7edf4;
  border-radius: 18px;
  box-shadow: 0 5px 18px #20365108;
}
.log-row {
  display: flex;
  align-items: flex-start;
  gap: 13px;
  padding: 17px 19px;
  border-bottom: 1px solid #eef1f5;
}
.log-row:last-child {
  border-bottom: 0;
}
.log-icon {
  width: 35px;
  height: 35px;
  flex: none;
  display: grid;
  place-items: center;
  border-radius: 12px;
  background: #f0f4fa;
  color: #7186a1;
}
.log-main {
  flex: 1;
  min-width: 0;
  display: grid;
  gap: 6px;
}
.log-action {
  color: #34455d;
  font-size: 0.8125rem;
  font-weight: 620;
  overflow-wrap: anywhere;
}
.log-detail {
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.log-detail summary {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  cursor: pointer;
  list-style: none;
}
.log-detail summary::-webkit-details-marker {
  display: none;
}
.log-detail[open] summary svg {
  transform: rotate(180deg);
}
.log-detail code {
  display: block;
  max-height: 180px;
  overflow: auto;
  margin-top: 8px;
  padding: 11px 12px;
  background: #f4f6fa;
  border-radius: 10px;
  color: #596a80;
  font:
    11px/1.6 ui-monospace,
    monospace;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}
.log-meta {
  flex: none;
  max-width: 42%;
  display: grid;
  justify-items: end;
  gap: 5px;
  text-align: right;
  overflow-wrap: anywhere;
}
.log-time {
  display: flex;
  align-items: center;
  gap: 5px;
  color: #758398;
  font-size: 0.75rem;
  font-variant-numeric: tabular-nums;
}
.log-ip {
  color: var(--text-tertiary);
  font-size: 0.75rem;
  overflow-wrap: anywhere;
}
.pager {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: center;
  gap: 12px;
  margin-top: 17px;
}
.empty {
  min-height: 180px;
  display: grid;
  place-items: center;
  color: var(--text-tertiary);
  font-size: 0.8125rem;
}
@media (max-width: 600px) {
  .log-row {
    padding: 14px 12px;
    gap: 9px;
  }
  .log-meta {
    max-width: 42%;
  }
  .log-time {
    font-size: 0.75rem;
    flex-wrap: wrap;
    justify-content: flex-end;
  }
}
</style>
