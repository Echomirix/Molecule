<script lang="ts" setup>
import {ref} from 'vue';
import {AudioLines, CircleAlert, ArrowRight, ShieldCheck, LoaderCircle} from '@lucide/vue';
import {api, setToken} from '../lib/api';

const emit = defineEmits<{ (e: 'login'): void }>();

const username = ref('');
const password = ref('');
const error = ref('');
const loading = ref(false);
const mustChange = ref(false);
const newPassword = ref('');

async function doLogin() {
  if (loading.value) return;
  error.value = '';
  if (!username.value || !password.value) {
    error.value = '请输入用户名和密码';
    return;
  }
  loading.value = true;
  try {
    const res = await api<{ admin_token: string; must_change_password: boolean }>('/api/admin/login', {
      method: 'POST',
      body: {username: username.value, password: password.value},
      kind: 'admin',
    });
    setToken('admin', res.admin_token);
    if (res.must_change_password) {
      mustChange.value = true;
    } else {
      emit('login');
    }
  } catch (e: any) {
    error.value = e.message ?? '登录失败';
  } finally {
    loading.value = false;
  }
}

async function doChangePassword() {
  if (loading.value) return;
  error.value = '';
  if (newPassword.value.length < 8 || !/[a-zA-Z]/.test(newPassword.value) || !/\d/.test(newPassword.value)) {
    error.value = '密码至少 8 位且含字母和数字';
    return;
  }
  loading.value = true;
  try {
    await api('/api/admin/password', {method: 'POST', body: {new_password: newPassword.value}});
    mustChange.value = false;
    emit('login');
  } catch (e: any) {
    error.value = e.message ?? '修改失败';
  } finally {
    loading.value = false;
  }
}
</script>

<template>
  <div class="login-layout">
    <div class="login-card">
      <div class="logo">
        <img src="/bind.png" alt="" />
      </div>
      <div class="login-brand">
        <span><AudioLines :size="17" /></span>
        <strong>Molecule</strong>
        <small>管理控制台</small>
      </div>
      <h1 class="login-title">{{ mustChange ? '设置新密码' : '欢迎回来' }}</h1>
      <p class="login-subtitle">
        {{ mustChange ? '首次登录需要更新管理员密码' : '登录以管理教师、教室和播报记录' }}
      </p>

      <template v-if="!mustChange">
        <label class="form-label">
          管理员账号
          <input v-model="username" autocomplete="username" class="field" placeholder="输入用户名" type="text" />
        </label>
        <label class="form-label">
          密码
          <input
            v-model="password"
            autocomplete="current-password"
            class="field"
            placeholder="输入密码"
            type="password"
            @keyup.enter="doLogin" />
        </label>
        <button :disabled="loading" class="btn btn-primary login-submit" @click="doLogin">
          {{ loading ? '正在登录…' : '登录管理后台' }}
          <LoaderCircle v-if="loading" class="spin" :size="17" />
          <ArrowRight v-else :size="17" />
        </button>
      </template>

      <template v-else>
        <div class="notice">
          <ShieldCheck :size="17" />
          至少 8 位，并同时包含字母和数字
        </div>
        <label class="form-label">
          新密码
          <input
            v-model="newPassword"
            class="field"
            placeholder="创建新密码"
            type="password"
            @keyup.enter="doChangePassword" />
        </label>
        <button :disabled="loading" class="btn btn-primary login-submit" @click="doChangePassword">
          {{ loading ? '正在保存…' : '保存并继续' }}
          <LoaderCircle v-if="loading" class="spin" :size="17" />
          <ArrowRight v-else :size="17" />
        </button>
      </template>

      <p v-if="error" class="error">
        <CircleAlert :size="16" />
        {{ error }}
      </p>
    </div>
  </div>
</template>

<style scoped>
.login-layout {
  width: 100%;
  max-width: 430px;
  padding: 16px;
}
.login-card {
  position: relative;
  width: 100%;
  padding: 34px 34px 25px;
  background: rgba(255, 255, 255, 0.93);
  border: 1px solid #e5ebf3;
  border-radius: 24px;
  box-shadow: 0 22px 70px #29466b14;
  display: flex;
  flex-direction: column;
}

.logo {
  width: 54px;
  height: 54px;
  border-radius: 17px;
  overflow: hidden;
  display: flex;
  align-items: center;
  justify-content: center;
  margin: 0 auto 13px;
  background: #fff;
}

.logo img {
  width: 100%;
  height: 100%;
  object-fit: contain;
}

.login-brand {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 7px;
  color: #51647c;
  font-size: 0.75rem;
}
.login-brand span {
  display: grid;
  place-items: center;
  width: 25px;
  height: 25px;
  border-radius: 8px;
  background: #eaf2ff;
  color: #176bc6;
}
.login-brand strong {
  font-size: 0.75rem;
  color: #354963;
}
.login-brand small {
  padding-left: 7px;
  border-left: 1px solid #e1e7ef;
  color: var(--text-tertiary);
}
.login-title {
  margin: 25px 0 6px;
  color: #1b2b42;
  font-size: 1.5625rem;
  line-height: 1.2;
  font-weight: 700;
  text-align: center;
  letter-spacing: -0.035em;
}
.login-subtitle {
  margin: 0 0 24px;
  color: var(--text-tertiary);
  text-align: center;
  font-size: 0.8125rem;
}
.form-label {
  display: grid;
  gap: 8px;
  margin: 0 0 14px;
  color: #65758b;
  font-size: 0.75rem;
  font-weight: 600;
}
.login-submit {
  width: 100%;
  min-height: 47px;
  display: flex;
  justify-content: center;
  gap: 9px;
  margin-top: 8px;
  border-radius: 13px;
  font-size: 0.875rem;
  background: #076be5;
}

.notice {
  display: flex;
  align-items: center;
  gap: 8px;
  margin: 0 0 17px;
  padding: 11px 12px;
  border: 1px solid #f0e1bf;
  border-radius: 12px;
  background: #fff8e9;
  color: #886727;
  font-size: 0.75rem;
}

.error {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 7px;
  margin-top: 14px;
  padding: 10px;
  border-radius: 11px;
  background: #fff0ef;
  font-size: 0.875rem;
  color: var(--red);
  text-align: center;
}
.login-foot {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 6px;
  margin-top: 25px;
  padding-top: 17px;
  border-top: 1px solid #edf0f5;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.spin {
  animation: spin 0.8s linear infinite;
}
@keyframes spin {
  to {
    transform: rotate(360deg);
  }
}
@media (max-width: 480px) {
  .login-card {
    padding: 28px 22px 21px;
    border-radius: 21px;
  }
}
</style>
