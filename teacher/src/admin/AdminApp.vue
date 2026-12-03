<script lang="ts" setup>
import {computed, onMounted, ref} from 'vue';
import {getToken} from '../lib/api';
import {toast} from '../lib/toast';
import ToastHost from '../components/ToastHost.vue';
import AdminLogin from './AdminLogin.vue';
import Dashboard from './Dashboard.vue';
import Teachers from './Teachers.vue';
import Classrooms from './Classrooms.vue';
import Records from './Records.vue';
import AuditLogs from './AuditLogs.vue';

type Page = 'dashboard' | 'teachers' | 'classrooms' | 'records' | 'audit';

const authed = ref(false);
const page = ref<Page>('dashboard');

onMounted(() => {
  authed.value = !!getToken('admin');
});

function onLogin() {
  authed.value = true;
  page.value = 'dashboard';
}

function onLogout() {
  authed.value = false;
  sessionStorage.removeItem('admin_token');
  toast('已退出登录', 'info');
}

const nav: { key: Page; label: string; icon: string }[] = [
  {key: 'dashboard', label: '仪表盘', icon: 'fa-gauge-high'},
  {key: 'teachers', label: '教师', icon: 'fa-user-tie'},
  {key: 'classrooms', label: '教室', icon: 'fa-chalkboard'},
  {key: 'records', label: '记录', icon: 'fa-clock-rotate-left'},
  {key: 'audit', label: '日志', icon: 'fa-scroll'},
];

const currentTitle = computed(() => nav.find((n) => n.key === page.value)?.label ?? '');
</script>

<template>
  <div v-if="!authed" class="login-wrap">
    <AdminLogin @login="onLogin"/>
  </div>

  <div v-else class="admin">
    <!-- 桌面侧边栏 -->
    <aside class="sidebar material">
      <div class="brand">
        <i class="fa-solid fa-bullhorn brand-icon"/>
        <div>
          <div class="brand-name">教室呼叫</div>
          <div class="brand-sub">管理后台</div>
        </div>
      </div>
      <nav class="side-nav">
        <button
            v-for="n in nav" :key="n.key"
            :class="{ active: page === n.key }" class="side-item"
            @click="page = n.key"
        >
          <i :class="`fa-solid ${n.icon}`"/>
          <span>{{ n.label }}</span>
        </button>
      </nav>
      <div class="side-foot">
        <button class="side-item" @click="onLogout">
          <i class="fa-solid fa-arrow-right-from-bracket"/>
          <span>退出</span>
        </button>
      </div>
    </aside>

    <!-- 主内容 -->
    <main class="main">
      <header class="topbar material">
        <h1 class="topbar-title">{{ currentTitle }}</h1>
        <button class="logout-btn" title="退出登录" @click="onLogout">
          <i class="fa-solid fa-arrow-right-from-bracket"/>
        </button>
      </header>
      <div class="content">
        <Dashboard v-if="page === 'dashboard'"/>
        <Teachers v-else-if="page === 'teachers'"/>
        <Classrooms v-else-if="page === 'classrooms'"/>
        <Records v-else-if="page === 'records'"/>
        <AuditLogs v-else-if="page === 'audit'"/>
      </div>
    </main>

    <!-- 移动端底部导航 -->
    <nav class="tabbar material">
      <button
          v-for="n in nav" :key="n.key"
          :class="{ active: page === n.key }" class="tab"
          @click="page = n.key"
      >
        <i :class="`fa-solid ${n.icon}`"/>
        <span>{{ n.label }}</span>
      </button>
    </nav>
  </div>

  <ToastHost/>
</template>

<style scoped>
.login-wrap {
  min-height: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
}

.admin {
  display: flex;
  min-height: 100%;
}

.sidebar {
  width: 240px;
  flex-shrink: 0;
  display: flex;
  flex-direction: column;
  border-right: 1px solid var(--separator);
  padding: 20px 12px;
  gap: 24px;
}

.brand {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 4px 8px;
}

.brand-icon {
  width: 40px;
  height: 40px;
  border-radius: 10px;
  background: var(--blue);
  color: #fff;
  display: flex;
  align-items: center;
  justify-content: center;
  font-size: 18px;
}

.brand-name {
  font-weight: 700;
  font-size: 17px;
}

.brand-sub {
  font-size: 12px;
  color: var(--text-tertiary);
}

.side-nav {
  display: flex;
  flex-direction: column;
  gap: 4px;
  flex: 1;
}

.side-item {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 12px 14px;
  border-radius: var(--radius-sm);
  color: var(--text-secondary);
  font-size: 16px;
  transition: background 120ms ease-out;
}

.side-item i {
  width: 22px;
  text-align: center;
}

.side-item:hover {
  background: var(--fill);
}

.side-item.active {
  background: var(--blue);
  color: #fff;
  font-weight: 600;
}

.side-foot {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.main {
  flex: 1;
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.topbar {
  height: 56px;
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 0 20px;
  border-bottom: 1px solid var(--separator);
  position: sticky;
  top: 0;
  z-index: 10;
}

.topbar-title {
  font-size: 20px;
  font-weight: 700;
  letter-spacing: -0.01em;
}

.logout-btn {
  width: 36px;
  height: 36px;
  border-radius: 50%;
  background: var(--fill);
  color: var(--text-secondary);
  display: flex;
  align-items: center;
  justify-content: center;
}

.content {
  padding: 20px;
  flex: 1;
}

.tabbar {
  display: none;
}

@media (max-width: 720px) {
  .sidebar {
    display: none;
  }

  .logout-btn {
    display: none;
  }

  .content {
    padding: 16px;
    padding-bottom: 76px;
  }

  .tabbar {
    display: flex;
    position: fixed;
    bottom: 0;
    left: 0;
    right: 0;
    height: calc(56px + env(safe-area-inset-bottom));
    padding-bottom: env(safe-area-inset-bottom);
    border-top: 1px solid var(--separator);
    z-index: 20;
  }

  .tab {
    flex: 1;
    display: flex;
    flex-direction: column;
    align-items: center;
    justify-content: center;
    gap: 2px;
    font-size: 11px;
    color: var(--text-tertiary);
  }

  .tab i {
    font-size: 20px;
  }

  .tab.active {
    color: var(--blue);
  }
}
</style>
