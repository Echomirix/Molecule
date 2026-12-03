<script lang="ts" setup>
import {onMounted, ref} from 'vue';
import {api} from '../lib/api';

interface Stats {
  classrooms: number;
  teachers: number;
  todayCalls: number;
  onlineClassrooms: number;
}

const stats = ref<Stats | null>(null);
const error = ref('');

onMounted(async () => {
  try {
    stats.value = await api('/api/admin/dashboard');
  } catch (e: any) {
    error.value = e.message;
  }
});

const cards = [
  {key: 'teachers' as const, label: '教师总数', icon: 'fa-user-tie', color: '#0a84ff'},
  {key: 'classrooms' as const, label: '教室总数', icon: 'fa-chalkboard', color: '#5856d6'},
  {key: 'onlineClassrooms' as const, label: '教室在线', icon: 'fa-wifi', color: '#34c759'},
  {key: 'todayCalls' as const, label: '今日呼叫', icon: 'fa-bullhorn', color: '#ff9500'},
];
</script>

<template>
  <div>
    <p v-if="error" class="error">{{ error }}</p>
    <div v-else class="grid">
      <div v-for="c in cards" :key="c.key" class="stat card">
        <div :style="{ background: c.color }" class="stat-icon">
          <i :class="`fa-solid ${c.icon}`"/>
        </div>
        <div class="stat-num">{{ stats ? stats[c.key] : '—' }}</div>
        <div class="stat-label">{{ c.label }}</div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(180px, 1fr));
  gap: 16px;
}

.stat {
  padding: 20px;
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.stat-icon {
  width: 44px;
  height: 44px;
  border-radius: 12px;
  color: #fff;
  display: flex;
  align-items: center;
  justify-content: center;
  font-size: 20px;
  margin-bottom: 4px;
}

.stat-num {
  font-size: 32px;
  font-weight: 700;
  letter-spacing: -0.02em;
}

.stat-label {
  font-size: 14px;
  color: var(--text-tertiary);
}

.error {
  color: var(--red);
  padding: 20px;
}
</style>
