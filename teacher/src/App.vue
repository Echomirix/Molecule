<script lang="ts" setup>
import {onMounted, ref} from 'vue';
import {api} from './lib/api';
import {store, clearAuth, isBound, setCurrentClassid, setTeacher, type TeacherInfo} from './lib/store';
import ToastHost from './components/ToastHost.vue';
import BindPage from './pages/BindPage.vue';
import CallPage from './pages/CallPage.vue';
import QueuePage from './pages/QueuePage.vue';
import HistoryPage from './pages/HistoryPage.vue';
import SettingsPage from './pages/SettingsPage.vue';

import {AudioLines, History, ListOrdered, LoaderCircle, Megaphone, Settings2, WifiOff} from '@lucide/vue';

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

const tabs = [
  {key: 'call', label: '呼叫', icon: Megaphone},
  {key: 'queue', label: '队列', icon: ListOrdered},
  {key: 'history', label: '历史', icon: History},
  {key: 'settings', label: '设置', icon: Settings2},
] as const;

function navigate(key: Tab) {
  if (tab.value === key) return;
  tab.value = key;
  window.scrollTo(0, 0);
}

function openCall(classid: string) {
  setCurrentClassid(classid);
  navigate('call');
}
</script>

<template>
  <div v-if="restoring" class="boot" role="status" aria-label="正在恢复身份">
    <LoaderCircle class="spin" :size="30" />
  </div>
  <div v-else-if="restoreError" class="boot">
    <WifiOff :size="32" />
    <p>{{ restoreError }}</p>
    <button class="btn btn-primary" @click="restoreIdentity">重试</button>
  </div>
  <div v-else-if="!bound" class="bind-wrap"><BindPage @bound="onBound" /></div>
  <template v-else>
    <header class="teacher-bar">
      <div class="shell chrome">
        <div class="wordmark">
          <span><AudioLines :size="22" /></span>
          Molecule
        </div>
        <nav class="tabbar material" aria-label="教师端导航">
          <button
            v-for="t in tabs"
            :key="t.key"
            class="tab"
            :aria-current="tab === t.key ? 'page' : undefined"
            @click="navigate(t.key)">
            <component :is="t.icon" :size="19" />
            {{ t.label }}
          </button>
        </nav>
        <button class="identity" title="账户设置" @click="navigate('settings')">
          <span class="avatar" aria-hidden="true">{{ store.teacher?.teacher_name?.slice(0, 1) || '师' }}</span>
          <span class="name">{{ store.teacher?.teacher_name }}</span>
        </button>
      </div>
    </header>
    <main class="shell page" :class="{ compose: tab === 'call' }">
      <CallPage v-if="tab === 'call'" />
      <QueuePage v-else-if="tab === 'queue'" />
      <HistoryPage v-else-if="tab === 'history'" />
      <SettingsPage v-else @open-call="openCall" />
    </main>
  </template>
  <ToastHost />
</template>

<style scoped>
.boot,
.bind-wrap {
  min-height: 100dvh;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 1rem;
  padding: 1rem;
}
.boot {
  color: var(--text-secondary);
  text-align: center;
}
.shell {
  width: min(100% - 3rem, 1040px);
  margin-inline: auto;
}
.teacher-bar {
  position: sticky;
  top: 0;
  z-index: 30;
  padding-top: env(safe-area-inset-top);
  background: var(--material);
  backdrop-filter: blur(22px) saturate(165%);
  box-shadow: 0 1px 0 rgb(20 35 60 / 5%);
}
.chrome {
  display: grid;
  grid-template-columns: 1fr auto 1fr;
  align-items: center;
  min-height: 4.5rem;
}
.wordmark,
.identity,
.tabbar,
.tab {
  display: flex;
  align-items: center;
  gap: 0.55rem;
}
.wordmark {
  font-size: 1.25rem;
  font-weight: 700;
  letter-spacing: -0.045em;
}
.wordmark span,
.avatar {
  display: grid;
  place-items: center;
  width: 2.15rem;
  height: 2.15rem;
  flex: none;
}
.wordmark span {
  background: linear-gradient(145deg, #329aff, #055cda);
  color: white;
  border-radius: 11px;
}
.identity {
  justify-self: end;
  min-width: 0;
  max-width: 90%;
  font-size: 0.9rem;
  font-weight: 550;
}
.avatar {
  border-radius: 50%;
  color: #1458ae;
  background: #e0edff;
}
.name {
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.tabbar {
  gap: 0.25rem;
  background: transparent;
  backdrop-filter: none;
}
.tab {
  min-height: 42px;
  padding-inline: 1rem;
  border-radius: 13px;
  font-size: 0.94rem;
  font-weight: 550;
  color: var(--text-secondary);
}
.tab:hover {
  background: var(--fill);
}
.tab[aria-current] {
  color: var(--blue);
  background: #e7f1ff;
}
.page {
  padding-block: clamp(1.5rem, 4vw, 3rem) 4rem;
}
@media (max-width: 760px) {
  .shell {
    width: calc(100% - 2rem);
  }
  .chrome {
    min-height: 3.75rem;
    display: flex;
    justify-content: space-between;
    gap: 1rem;
  }
  .teacher-bar {
    position: static;
    backdrop-filter: none;
    background: transparent;
    box-shadow: none;
  }
  .page {
    padding-block: 0.65rem calc(7rem + env(safe-area-inset-bottom));
  }
  .page.compose {
    display: flex;
    flex-direction: column;
    min-height: calc(100dvh - 9.75rem - env(safe-area-inset-top) - env(safe-area-inset-bottom));
    padding-bottom: 0.5rem;
  }
  .tabbar {
    position: fixed;
    z-index: 40;
    inset: auto 0 calc(0.75rem + env(safe-area-inset-bottom));
    margin: auto;
    width: min(26rem, 100% - 2rem);
    padding: 6px;
    background: var(--material);
    backdrop-filter: blur(26px) saturate(175%);
    border-radius: 26px;
    border: 1px solid #ffffffaa;
    box-shadow:
      0 5px 25px #15335c1c,
      0 1px 4px #15335c12;
  }
  .tab {
    flex: 1;
    flex-direction: column;
    justify-content: center;
    min-height: 52px;
    gap: 3px;
    padding: 0;
    font-size: 0.75rem;
    border-radius: 20px;
  }
  .tab svg {
    width: 21px;
    height: 21px;
  }
}
@media (max-width: 760px) and (max-height: 700px) {
  .chrome {
    min-height: 3.25rem;
  }
  .page.compose {
    min-height: calc(100dvh - 11rem - env(safe-area-inset-top) - env(safe-area-inset-bottom));
    padding-top: 0.25rem;
  }
}
.page.compose {
  max-width: 44rem;
  animation: call-enter 180ms ease-out;
}
@keyframes call-enter {
  from { opacity: 0; }
  to { opacity: 1; }
}
</style>
