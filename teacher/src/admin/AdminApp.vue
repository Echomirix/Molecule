<script lang="ts" setup>
import {DialogRoot, DialogPortal, DialogOverlay, DialogContent, DialogTitle, DialogClose, DialogTrigger} from 'reka-ui';
import {computed, onMounted, ref} from 'vue';
import {AudioLines, ChartNoAxesCombined, UsersRound, PanelsTopLeft, Clock3, ScrollText, LogOut, Menu, X} from '@lucide/vue';
import {clearToken, getToken} from '../lib/api';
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
const mobileMenu = ref(false);
onMounted(() => { authed.value = !!getToken('admin'); });
function onLogin() { authed.value = true; page.value = 'dashboard'; }
function onLogout() { mobileMenu.value = false; authed.value = false; clearToken('admin'); toast('已退出登录', 'info'); }
const nav = [
  {key: 'dashboard' as const, label: '总览', icon: ChartNoAxesCombined, caption: '系统运行概况'},
  {key: 'teachers' as const, label: '教师', icon: UsersRound, caption: '账号与设备'},
  {key: 'classrooms' as const, label: '教室', icon: PanelsTopLeft, caption: '状态与授权'},
  {key: 'records' as const, label: '记录', icon: Clock3, caption: '呼叫与通知'},
  {key: 'audit' as const, label: '日志', icon: ScrollText, caption: '管理操作'},
];
const current = computed(() => nav.find(item => item.key === page.value) ?? nav[0]);
function navigate(key: Page) {
  page.value = key;
  mobileMenu.value = false;
  window.scrollTo(0, 0);
}
</script>

<template>
  <div v-if="!authed" class="login-wrap"><AdminLogin @login="onLogin" /></div>
  <div v-else class="admin-shell">
    <aside class="sidebar">
      <button class="brand" @click="navigate('dashboard')">
        <span class="brand-mark"><AudioLines :size="22" :stroke-width="2.2" /></span>
        <span class="brand-copy">
          <strong>Molecule</strong>
          <small>管理控制台</small>
        </span>
      </button>
      <div class="nav-label">工作区</div>
      <nav class="side-nav" aria-label="管理导航">
        <button
          v-for="item in nav"
          :key="item.key"
          :aria-current="page === item.key ? 'page' : undefined"
          :class="{ active: page === item.key }"
          class="nav-item"
          @click="navigate(item.key)">
          <component :is="item.icon" :size="19" :stroke-width="1.8" />
          <span>{{ item.label }}</span>
        </button>
      </nav>
      <div class="sidebar-foot">
        <div class="admin-profile">
          <span class="profile-avatar">管</span>
          <span>
            <strong>管理员</strong>
            <small>系统管理账户</small>
          </span>
        </div>
        <button class="logout-link" @click="onLogout">
          <LogOut :size="17" />
          退出登录
        </button>
      </div>
    </aside>
    <main class="main">
      <header class="topbar">
        <DialogRoot v-model:open="mobileMenu">
          <DialogTrigger class="mobile-menu" aria-label="打开导航"><Menu :size="21" /></DialogTrigger>
          <DialogPortal>
            <DialogOverlay class="mobile-nav-scrim" />
            <DialogContent class="mobile-nav" :aria-describedby="undefined">
              <div class="mobile-brand">
                <span class="brand-mark"><AudioLines :size="21" /></span>
                <DialogTitle>Molecule</DialogTitle>
                <DialogClose aria-label="关闭导航" class="close-menu"><X :size="19" /></DialogClose>
              </div>
              <nav aria-label="管理导航">
                <button
                  v-for="item in nav"
                  :key="item.key"
                  :class="{ active: page === item.key }"
                  :aria-current="page === item.key ? 'page' : undefined"
                  class="nav-item"
                  @click="navigate(item.key)">
                  <component :is="item.icon" :size="19" />
                  <span>{{ item.label }}</span>
                </button>
                <button class="logout-link" @click="onLogout">
                  <LogOut :size="17" />
                  退出登录
                </button>
              </nav>
            </DialogContent>
          </DialogPortal>
        </DialogRoot>
        <div class="breadcrumb">
          <span>教室呼叫</span>
          <span class="crumb-slash">·</span>
          <strong>管理控制台</strong>
        </div>
      </header>
      <Transition name="page">
        <section :key="page" class="content">
          <header class="page-heading">
            <div>
              <h1>{{ current.label }}</h1>
              <p>{{ current.caption }}</p>
            </div>
          </header>
          <Dashboard v-if="page === 'dashboard'" @navigate="navigate" />
          <Teachers v-else-if="page === 'teachers'" />
          <Classrooms v-else-if="page === 'classrooms'" />
          <Records v-else-if="page === 'records'" />
          <AuditLogs v-else-if="page === 'audit'" />
        </section>
      </Transition>
    </main>
    <ToastHost />
  </div>
</template>

<style scoped>
.login-wrap {
  min-height: 100vh;
  display: grid;
  place-items: center;
  padding: 24px;
  background: radial-gradient(ellipse at 15% 0%, #e5efff, transparent 48%), #f4f6fa;
}
.admin-shell {
  min-height: 100vh;
  display: flex;
  background: #f4f6fa;
  color: #182438;
}
.sidebar {
  position: sticky;
  top: 0;
  width: 244px;
  height: 100dvh;
  overflow-y: auto;
  flex-shrink: 0;
  display: flex;
  flex-direction: column;
  padding: 25px 16px 18px;
  background: rgba(250, 252, 255, 0.78);
  backdrop-filter: blur(24px) saturate(155%);
  border-right: 1px solid rgba(136, 153, 177, 0.18);
}
.brand,
.mobile-brand {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 3px 9px 27px;
  text-align: left;
}
.brand-mark {
  width: 42px;
  height: 42px;
  display: grid;
  place-items: center;
  background: #076be5;
  color: white;
  border-radius: 14px;
  box-shadow: 0 5px 14px #076be533;
}
.brand-copy,
.admin-profile > span:last-child {
  display: grid;
  gap: 3px;
}
.brand-copy strong,
.mobile-brand strong {
  font-size: 1.0625rem;
  letter-spacing: -0.025em;
}
.brand-copy small,
.admin-profile small {
  font-size: 0.75rem;
  color: var(--text-tertiary);
}
.nav-label,
.eyebrow {
  font-size: 0.75rem;
  font-weight: 700;
  letter-spacing: 0.12em;
  color: var(--text-tertiary);
}
.nav-label {
  padding: 0 12px 10px;
}
.side-nav {
  display: grid;
  gap: 5px;
}
.nav-item {
  height: 44px;
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 0 12px;
  text-align: left;
  color: #67758a;
  border-radius: 12px;
  transition:
    background 0.16s ease,
    color 0.16s ease,
    transform 0.16s ease;
}
.nav-item:hover {
  background: #edf3fc;
  color: #263b58;
}
.nav-item:active {
  transform: scale(0.985);
}
.nav-item.active {
  background: #e5efff;
  color: #075fcf;
  font-weight: 650;
}
.sidebar-foot {
  margin-top: auto;
  display: grid;
  gap: 12px;
}
.admin-profile {
  display: flex;
  align-items: center;
  gap: 11px;
  padding: 13px 10px;
  border-top: 1px solid #e8edf4;
}
.profile-avatar {
  width: 35px;
  height: 35px;
  display: grid;
  place-items: center;
  border-radius: 12px;
  background: #e9eff9;
  color: #526782;
  font-weight: 650;
}
.admin-profile strong {
  font-size: 0.8125rem;
}
.admin-profile small {
  font-size: 0.75rem;
}
.logout-link {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 10px 12px;
  border-radius: 11px;
  color: #78869a;
  text-align: left;
}
.logout-link:hover {
  background: #fff0ef;
  color: #cb5149;
}
.main {
  min-width: 0;
  flex: 1;
}
.topbar {
  height: 64px;
  position: sticky;
  top: 0;
  z-index: 5;
  display: flex;
  align-items: center;
  gap: 16px;
  padding: 0 36px;
  background: rgba(250, 252, 255, 0.78);
  backdrop-filter: blur(20px);
  border-bottom: 1px solid rgba(136, 153, 177, 0.16);
}
.breadcrumb {
  display: flex;
  align-items: center;
  gap: 11px;
  font-size: 0.8125rem;
  color: var(--text-tertiary);
}
.breadcrumb strong {
  font-weight: 650;
  color: #34445c;
}
.crumb-slash {
  color: #c2cad5;
}
.topbar-caption {
  margin-left: auto;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.content {
  max-width: 1440px;
  margin: 0 auto;
  padding: 33px 38px 48px;
}
.page-heading {
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 27px;
}
.page-heading h1 {
  margin: 0 0 3px;
  font-size: 1.875rem;
  line-height: 1.12;
  letter-spacing: -0.035em;
  font-weight: 720;
  color: #17253b;
}
.page-heading p {
  margin: 0;
  color: var(--text-tertiary);
  font-size: 0.875rem;
}
.mobile-menu,
.mobile-nav-scrim {
  display: none;
}
.page-enter-active {
  transition:
    opacity 0.13s ease,
    transform 0.13s ease;
}
.page-enter-from {
  opacity: 0;
  transform: translateY(4px);
}
@media (max-width: 900px) {
  .sidebar {
    width: 216px;
  }
  .content {
    padding: 28px 24px 40px;
  }
  .topbar {
    padding: 0 24px;
  }
}
@media (max-width: 680px) {
  .sidebar {
    display: none;
  }
  .topbar {
    height: 58px;
    padding: 0 15px;
  }
  .mobile-menu {
    display: grid;
    place-items: center;
    width: 36px;
    height: 36px;
    border-radius: 11px;
    color: #586a80;
  }
  .topbar-caption {
    display: none;
  }
  .content {
    padding: 24px 16px 36px;
  }
  .page-heading {
    margin-bottom: 20px;
  }
  .page-heading h1 {
    font-size: 1.6875rem;
  }
}
@media (prefers-reduced-motion: reduce) {
  .page-enter-active,
  .nav-item {
    transition: none;
  }
}
.mobile-nav {
  position: fixed;
  inset: 0 auto 0 0;
  z-index: 31;
  overflow-y: auto;
  width: min(18rem, 88vw);
  overflow: auto;
  background: var(--material);
  backdrop-filter: blur(28px) saturate(165%);
  padding: calc(1rem + env(safe-area-inset-top)) 1rem 1rem;
  box-shadow: 10px 0 40px #1024451c;
  animation: slide-in 210ms var(--spring-damped);
}
.mobile-nav-scrim {
  display: block;
  position: fixed;
  inset: 0;
  z-index: 30;
  background: #12243e52;
  backdrop-filter: none;
}
.mobile-nav nav {
  display: grid;
  gap: 0.35rem;
}
.mobile-brand {
  display: flex;
  align-items: center;
  gap: 0.7rem;
  margin-bottom: 1rem;
}
.mobile-brand h2 {
  font-size: 1.2rem;
}
.close-menu {
  margin-left: auto;
  display: grid;
  place-items: center;
  width: 44px;
  height: 44px;
}
.mobile-menu {
  width: 44px;
  height: 44px;
}
.mobile-nav[data-state='closed'] {
  animation: slide-out 160ms ease-in;
}
@keyframes slide-in {
  from {
    transform: translateX(-100%);
  }
}
@keyframes slide-out {
  to {
    transform: translateX(-100%);
  }
}
</style>
