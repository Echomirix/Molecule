<script lang="ts" setup>
import {onMounted, ref} from 'vue';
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

function detailText(d: any): string {
  if (!d) return '';
  try {
    return JSON.stringify(d);
  } catch {
    return String(d);
  }
}
</script>

<template>
  <div>
    <div v-if="loading" class="empty">加载中…</div>
    <div v-else-if="items.length === 0" class="empty">暂无日志</div>
    <template v-else>
      <div class="group">
        <div v-for="l in items" :key="l.id" class="row log-row">
          <i class="fa-solid fa-scroll log-icon"/>
          <div class="log-main">
            <div class="log-action">{{ actionText[l.action] || l.action }}</div>
            <div class="log-detail">{{ detailText(l.detail) }}</div>
          </div>
          <div class="log-meta">
            <div class="log-time">{{ fmt(l.created_at) }}</div>
            <div class="log-ip">{{ l.ip || '' }}</div>
          </div>
        </div>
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
.log-row {
  align-items: flex-start;
}

.log-icon {
  flex-shrink: 0;
  color: var(--text-tertiary);
  margin-top: 4px;
}

.log-main {
  flex: 1;
  min-width: 0;
}

.log-action {
  overflow-wrap: anywhere;
  font-weight: 600;
  font-size: 15px;
}

.log-detail {
  font-size: 12px;
  color: var(--text-tertiary);
  font-family: ui-monospace, monospace;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  max-width: 100%;
}

.log-meta {
  min-width: 0;
  max-width: 45%;
  overflow-wrap: anywhere;
  text-align: right;
  flex-shrink: 0;
}

.log-time {
  font-size: 13px;
  color: var(--text-secondary);
}

.log-ip {
  font-size: 12px;
  color: var(--text-tertiary);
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
