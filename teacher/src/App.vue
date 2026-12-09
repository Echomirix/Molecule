<script lang="ts" setup>
import {onMounted, ref} from 'vue';
import {api} from './lib/api';
import {clearAuth, isBound, setTeacher, type TeacherInfo} from './lib/store';
import ToastHost from './components/ToastHost.vue';
import BindPage from './pages/BindPage.vue';
import CallPage from './pages/CallPage.vue';
import QueuePage from './pages/QueuePage.vue';
import HistoryPage from './pages/HistoryPage.vue';
import SettingsPage from './pages/SettingsPage.vue';

type Tab = 'call' | 'queue' | 'history' | 'settings';

const bound = ref(false);
const restoring = ref(true);
const restoreError = ref('');
const tab = ref<Tab>('call');

async function restoreIdentity() {
  restoring.value = true;
  restoreError.value = '';
  // 本地有 token 时先向服务器恢复教师身份与授权教室;
  // 否则刷新/重开后 store.teacher 为空,教室信息与 classid 都取不到。
  if (isBound.value) {
    try {
      const me = await api<TeacherInfo>('/api/auth/me', {kind: 'teacher', onUnauthorized: clearAuth});
      setTeacher(me);
      bound.value = true;
    } catch {
      bound.value = false;
      // 只有服务端明确返回 401 才会清理身份；断网或服务器故障保留长期令牌。
      if (isBound.value) restoreError.value = '暂时无法连接服务器，已保留教师登录状态，请稍后重试。';
    }
  }
  restoring.value = false;
}

onMounted(() => {
  void restoreIdentity();
  // 注册 service worker
  if ('serviceWorker' in navigator) {
    navigator.serviceWorker.register('/sw.js').catch(() => {
    });
  }
});

function onBound() {
  bound.value = true;
  tab.value = 'call';
}

const tabs: { key: Tab; label: string; icon: string }[] = [
  {key: 'call', label: '呼叫', icon: 'fa-bullhorn'},
  {key: 'queue', label: '队列', icon: 'fa-list-ol'},
  {key: 'history', label: '历史', icon: 'fa-clock-rotate-left'},
  {key: 'settings', label: '设置', icon: 'fa-gear'},
];
</script>

<template>
  <div v-if="restoring" class="boot">
    <i class="fa-solid fa-circle-notch fa-spin"/>
  </div>

  <div v-else-if="restoreError" class="restore-error">
    <p>{{ restoreError }}</p>
    <button class="btn btn-primary" @click="restoreIdentity">重试</button>
  </div>

  <div v-else-if="!bound" class="bind-wrap">
    <BindPage @bound="onBound"/>
  </div>

  <div v-else class="app">
    <main class="page">
      <Transition mode="out-in" name="page">
        <CallPage v-if="tab === 'call'" key="call"/>
        <QueuePage v-else-if="tab === 'queue'" key="queue"/>
        <HistoryPage v-else-if="tab === 'history'" key="history"/>
        <SettingsPage v-else key="settings"/>
      </Transition>
    </main>

    <nav class="tabbar material">
      <button
          v-for="t in tabs" :key="t.key"
          :class="{ active: tab === t.key }" class="tab"
          @click="tab = t.key"
      >
        <i :class="`fa-solid ${t.icon}`"/>
        <span>{{ t.label }}</span>
      </button>
    </nav>
  </div>

  <ToastHost/>
</template>

<style scoped>
.restore-error {
  min-height: 100vh;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 20px;
  padding: 24px;
  text-align: center;
  color: var(--text-secondary);
}

.boot {
  min-height: 100vh;
  display: flex;
  align-items: center;
  justify-content: center;
  color: var(--text-tertiary);
  font-size: 28px;
}

.bind-wrap {
  min-height: 100%;
}

.app {
  min-height: 100%;
  display: flex;
  flex-direction: column;
}

.page {
  flex: 1;
  overflow-y: auto;
  -webkit-overflow-scrolling: touch;
  padding-bottom: 16px;
}

.tabbar {
  display: flex;
  flex-shrink: 0;
  width: 100%;
  height: calc(50px + env(safe-area-inset-bottom));
  padding-bottom: env(safe-area-inset-bottom);
  border-top: 1px solid var(--separator);
  position: sticky;
  bottom: 0;
  z-index: 20;
}

.tab {
  flex: 1;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 1px;
  font-size: 10px;
  color: var(--text-tertiary);
  transition: color 120ms ease-out;
}

.tab i {
  font-size: 22px;
}

.tab.active {
  color: var(--blue);
}

.tab:active {
  transform: scale(0.92);
}

/* 页面切换:淡入 + 轻微上移 */
.page-enter-active, .page-leave-active {
  transition: opacity 160ms ease, transform 160ms var(--spring-damped);
}

.page-enter-from {
  opacity: 0;
  transform: translateY(6px);
}

.page-leave-to {
  opacity: 0;
  transform: translateY(-4px);
}

@media (min-width: 720px) {
  .app {
    max-width: 480px;
    margin: 0 auto;
    box-shadow: 0 0 40px rgba(0, 0, 0, 0.08);
  }

  .tabbar {
    width: 100%;
    margin: 0 auto;
  }
}
</style>
