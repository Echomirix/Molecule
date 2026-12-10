<script lang="ts" setup>
import {ref} from 'vue';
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
  <div class="login-card card">
    <div class="logo">
      <img src="/bind.png" alt=""/>
    </div>
    <h1 class="login-title">管理后台</h1>
    <p class="caption" style="text-align: center; margin-bottom: 24px">教室呼叫系统 · 管理控制台</p>

    <template v-if="!mustChange">
      <input v-model="username" autocomplete="username" class="field" placeholder="用户名" type="text"/>
      <input
          v-model="password" autocomplete="current-password" class="field" placeholder="密码"
          style="margin-top: 12px" type="password"
          @keyup.enter="doLogin"
      />
      <button :disabled="loading" class="btn btn-primary" style="width: 100%; margin-top: 20px" @click="doLogin">
        {{ loading ? '登录中…' : '登录' }}
      </button>
    </template>

    <template v-else>
      <p class="notice">首次登录需修改初始密码</p>
      <input v-model="newPassword" class="field" placeholder="新密码(至少 8 位,含字母和数字)" type="password"
             @keyup.enter="doChangePassword"/>
      <button :disabled="loading" class="btn btn-primary" style="width: 100%; margin-top: 20px"
              @click="doChangePassword">
        {{ loading ? '提交中…' : '修改并进入' }}
      </button>
    </template>

    <p v-if="error" class="error">{{ error }}</p>
  </div>
</template>

<style scoped>
.login-card {
  width: 100%;
  max-width: 360px;
  padding: 36px 24px;
  margin: 0 16px;
  display: flex;
  flex-direction: column;
}

.logo {
  width: 72px;
  height: 72px;
  border-radius: 20px;
  overflow: hidden;
  display: flex;
  align-items: center;
  justify-content: center;
  margin: 0 auto 20px;
}

.logo img {
  width: 100%;
  height: 100%;
  object-fit: contain;
}

.login-title {
  font-size: 24px;
  font-weight: 700;
  text-align: center;
  letter-spacing: -0.01em;
}

.notice {
  font-size: 14px;
  color: var(--orange);
  background: rgba(255, 149, 0, 0.12);
  padding: 10px 14px;
  border-radius: var(--radius-sm);
  margin-bottom: 12px;
}

.error {
  margin-top: 14px;
  font-size: 14px;
  color: var(--red);
  text-align: center;
}
</style>
