<script lang="ts" setup>
import {onMounted, ref} from 'vue';
import {Activity, ArrowRight, BellRing, Building2, CircleAlert, Clock3, UsersRound, Wifi, RefreshCw} from '@lucide/vue';
import {api} from '../lib/api';

interface Stats { classrooms:number; teachers:number; todayCalls:number; onlineClassrooms:number }
interface Call { id:string; kind:string; student_name:string; content:string; classroom_name:string|null; teacher_name:string; status:string; created_at:string }
const stats = ref<Stats|null>(null);
const calls = ref<Call[]>([]);
const error = ref('');
const loading = ref(true);
const emit = defineEmits<{(event:'navigate', page:'records'):void}>();
const statusLabel:Record<string,string> = {queued:'待播',playing:'播放中',played:'已播',cancelled:'已撤销',expired:'已过期',pending:'待入队'};
async function load(){
  loading.value=true; error.value='';
  try {
    const [summary,recent]=await Promise.all([
      api<Stats>('/api/admin/dashboard'),
      api<{items:Call[]}>('/api/admin/calls?page=1&page_size=6'),
    ]);
    stats.value=summary; calls.value=recent.items;
  } catch(e:any) { error.value=e.message??'加载概况失败'; }
  finally { loading.value=false; }
}
onMounted(load);
function formatTime(value:string){return new Date(value).toLocaleString('zh-CN',{month:'numeric',day:'numeric',hour:'2-digit',minute:'2-digit',hour12:false});}
</script>

<template>
  <div class="dashboard">
    <div v-if="error" class="notice-error">
      <CircleAlert :size="18" />
      {{ error }}
    </div>
    <div class="stats-grid">
      <article class="stat-card">
        <div class="stat-top">
          <span>教室</span>
          <span class="stat-icon blue"><Building2 :size="19" /></span>
        </div>
        <strong>{{ loading ? '—' : stats?.classrooms }}</strong>
        <small>{{ stats?.onlineClassrooms ?? 0 }} 间在线</small>
      </article>
      <article class="stat-card">
        <div class="stat-top">
          <span>教师</span>
          <span class="stat-icon violet"><UsersRound :size="19" /></span>
        </div>
        <strong>{{ loading ? '—' : stats?.teachers }}</strong>
        <small>教师账号总数</small>
      </article>
      <article class="stat-card">
        <div class="stat-top">
          <span>今日呼叫</span>
          <span class="stat-icon amber"><BellRing :size="19" /></span>
        </div>
        <strong>{{ loading ? '—' : stats?.todayCalls }}</strong>
        <small>呼叫与通知总数</small>
      </article>
      <article class="stat-card">
        <div class="stat-top">
          <span>在线教室</span>
          <span class="stat-icon green"><Wifi :size="19" /></span>
        </div>
        <strong>{{ loading ? '—' : stats?.onlineClassrooms }}</strong>
        <small>共 {{ stats?.classrooms ?? '—' }} 间教室</small>
      </article>
    </div>
    <section class="recent-card">
      <header class="section-head">
        <div>
          <div class="section-kicker">
            <Activity :size="15" />
            活动
          </div>
          <h2>最近记录</h2>
        </div>
        <button class="view-all" @click="emit('navigate', 'records')">
          查看全部
          <ArrowRight :size="15" />
        </button>
      </header>
      <div v-if="loading" class="state-row">
        <span class="spinner" />
        <span>正在载入记录</span>
      </div>
      <div v-else-if="!calls.length" class="state-row">
        <Clock3 :size="18" />
        还没有呼叫记录
      </div>
      <div v-else class="recent-list">
        <article v-for="call in calls" :key="call.id" class="recent-row">
          <span class="recent-mark" :class="call.kind === 'notice' ? 'notice-mark' : 'call-mark'">
            <BellRing v-if="call.kind === 'notice'" :size="17" />
            <UsersRound v-else :size="17" />
          </span>
          <div class="recent-main">
            <strong>
              {{ call.kind === 'notice' ? call.content || '文字通知' : call.student_name || '学生呼叫' }}
            </strong>
            <span>{{ call.teacher_name || '未知教师' }} · {{ call.classroom_name || '未命名教室' }}</span>
          </div>
          <span class="status-pill" :class="'status-' + call.status">
            {{ statusLabel[call.status] || call.status }}
          </span>
          <time>{{ formatTime(call.created_at) }}</time>
        </article>
      </div>
      <footer class="recent-footer">
        <span>显示最近 {{ calls.length }} 条</span>
        <button aria-label="刷新概况" title="刷新概况" @click="load">
          <RefreshCw :size="14" />
          刷新
        </button>
      </footer>
    </section>
  </div>
</template>

<style scoped>
.dashboard {
  display: grid;
  gap: 22px;
}
.stats-grid {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 15px;
}
.stat-card,
.recent-card {
  background: rgba(255, 255, 255, 0.88);
  border: 1px solid #e8edf4;
  border-radius: 19px;
  box-shadow: 0 5px 18px #20365108;
}
.stat-card {
  min-width: 0;
  padding: 19px 20px 18px;
  display: grid;
  gap: 8px;
}
.stat-top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  color: #75849a;
  font-size: 0.8125rem;
  font-weight: 550;
}
.stat-card > strong {
  font-size: 1.9375rem;
  line-height: 1.1;
  letter-spacing: -0.04em;
  font-weight: 700;
  color: #1a2940;
}
.stat-card > small {
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.stat-icon {
  width: 36px;
  height: 36px;
  display: grid;
  place-items: center;
  border-radius: 12px;
}
.blue {
  color: #076be5;
  background: #eaf2ff;
}
.violet {
  color: #7055c5;
  background: #f1edff;
}
.amber {
  color: #bd7a16;
  background: #fff4e2;
}
.green {
  color: #25855b;
  background: #eaf7ef;
}
.recent-card {
  overflow: hidden;
}
.section-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  padding: 21px 23px;
  border-bottom: 1px solid #edf0f5;
}
.section-kicker {
  display: flex;
  align-items: center;
  gap: 7px;
  color: var(--text-tertiary);
  font-size: 0.75rem;
  font-weight: 650;
  letter-spacing: 0.06em;
}
.section-head h2 {
  margin: 7px 0 0;
  color: #213149;
  font-size: 1.1875rem;
  letter-spacing: -0.025em;
}
.view-all {
  display: flex;
  align-items: center;
  gap: 6px;
  color: #176bc6;
  font-size: 0.75rem;
  font-weight: 600;
}
.view-all:hover {
  color: #094f9e;
}
.recent-list {
  padding: 0 22px;
}
.recent-row {
  min-height: 74px;
  display: flex;
  align-items: center;
  gap: 14px;
  border-bottom: 1px solid #f0f2f6;
}
.recent-row:last-child {
  border-bottom: 0;
}
.recent-mark {
  width: 37px;
  height: 37px;
  flex: none;
  display: grid;
  place-items: center;
  border-radius: 13px;
}
.call-mark {
  color: #076be5;
  background: #edf4ff;
}
.notice-mark {
  color: #8358c4;
  background: #f4effc;
}
.recent-main {
  min-width: 0;
  flex: 1;
  display: grid;
  gap: 5px;
}
.recent-main strong {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: #2a3950;
  font-size: 0.875rem;
  font-weight: 620;
}
.recent-main span {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.recent-row time {
  width: 94px;
  text-align: right;
  color: var(--text-tertiary);
  font-size: 0.75rem;
  font-variant-numeric: tabular-nums;
}
.status-pill {
  padding: 5px 9px;
  border-radius: 99px;
  background: #f1f3f6;
  color: #7d8999;
  font-size: 0.75rem;
  white-space: nowrap;
}
.status-played {
  background: #eaf7ef;
  color: #31855b;
}
.status-playing {
  background: #fff3df;
  color: #a96d16;
}
.status-queued,
.status-pending {
  background: #edf4ff;
  color: #3776c8;
}
.status-cancelled {
  background: #fff0ef;
  color: #bd5c54;
}
.recent-footer {
  min-height: 44px;
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 0 23px;
  background: #fafbfd;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.recent-footer button {
  display: flex;
  align-items: center;
  gap: 5px;
  color: var(--text-tertiary);
}
.state-row {
  min-height: 130px;
  display: flex;
  justify-content: center;
  align-items: center;
  gap: 9px;
  color: var(--text-tertiary);
  font-size: 0.8125rem;
}
.spinner {
  width: 15px;
  height: 15px;
  border: 2px solid #dce5f1;
  border-top-color: #076be5;
  border-radius: 50%;
  animation: spin 0.8s linear infinite;
}
@keyframes spin {
  to {
    transform: rotate(360deg);
  }
}
.notice-error {
  display: flex;
  gap: 8px;
  align-items: center;
  padding: 13px 16px;
  background: #fff1ef;
  color: #b75049;
  border-radius: 13px;
  font-size: 0.8125rem;
}
@media (max-width: 940px) {
  .stats-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
@media (max-width: 580px) {
  .stats-grid {
    gap: 10px;
  }
  .stat-card {
    padding: 15px;
  }
  .stat-card > strong {
    font-size: 1.6875rem;
  }
  .recent-row {
    gap: 9px;
  }
  .recent-list {
    padding: 0 13px;
  }
  .recent-row time {
    width: auto;
  }
  .recent-row .status-pill {
    display: none;
  }
  .recent-footer {
    padding: 0 14px;
  }
}
</style>
