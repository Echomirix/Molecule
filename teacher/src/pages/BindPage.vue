<script lang="ts" setup>
import {ref} from 'vue';
import {api} from '../lib/api';
import {setTeacher, setTeacherToken, type TeacherInfo} from '../lib/store';
import {toast} from '../lib/toast';

const emit = defineEmits<{ (e: 'bound'): void }>();

const code = ref('');
const loading = ref(false);
const mode = ref<'input' | 'scan'>('input');

interface BindResponse extends TeacherInfo {
  teacher_token: string;
}

async function doBind() {
  if (!code.value.trim()) return;
  loading.value = true;
  try {
    const res = await api<BindResponse>('/api/auth/bind', {
      method: 'POST',
      body: {token: code.value.trim()},
      kind: 'teacher',
    });
    setTeacherToken(res.teacher_token);
    setTeacher({teacher_id: res.teacher_id, teacher_name: res.teacher_name, classrooms: res.classrooms});
    toast(`欢迎，${res.teacher_name}`, 'success');
    emit('bound');
  } catch (e: any) {
    toast(e.message ?? '绑定失败', 'error');
  } finally {
    loading.value = false;
  }
}
</script>

<template>
  <div class="bind">
    <div class="bind-card">
      <div class="logo">
        <img alt="教室呼叫" src="/bind.png"/>
      </div>
      <h1 class="display" style="text-align: center">教室呼叫</h1>
      <p class="caption" style="text-align: center; margin-top: 6px">教师端 · 扫码绑定身份后开始使用</p>

      <div class="segmented">
        <button :class="{ on: mode === 'input' }" class="seg" @click="mode = 'input'">输入绑定码</button>
        <button :class="{ on: mode === 'scan' }" class="seg" @click="mode = 'scan'">扫码绑定</button>
      </div>

      <template v-if="mode === 'input'">
        <input
            v-model="code" class="field" placeholder="粘贴绑定码"
            @keyup.enter="doBind"
        />
        <button :disabled="loading || !code.trim()" class="btn btn-primary" style="width: 100%; margin-top: 16px"
                @click="doBind">
          {{ loading ? '绑定中…' : '绑定' }}
        </button>
      </template>
      <template v-else>
        <div class="scan-hint">
          <i class="fa-solid fa-camera"/>
          <p>扫码绑定需配合浏览器摄像头权限</p>
          <p class="caption">当前版本请使用「输入绑定码」方式,或联系电教管理员</p>
        </div>
      </template>

      <p class="caption" style="text-align: center; margin-top: 20px">
        没有绑定码?请联系电教管理员生成
      </p>
    </div>
  </div>
</template>

<style scoped>
.bind {
  min-height: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 24px 16px;
}

.bind-card {
  width: 100%;
  max-width: 360px;
  background: var(--bg-elevated);
  border-radius: 20px;
  padding: 36px 24px;
  box-shadow: var(--shadow-card);
  display: flex;
  flex-direction: column;
}

/* Logo 为图片(public/bind.png),尺寸与圆角沿用原图标占位 */
.logo {
  width: 80px;
  height: 80px;
  margin: 0 auto 20px;
}

.logo img {
  width: 100%;
  height: 100%;
  border-radius: 22px;
  object-fit: cover;
  display: block;
}

.segmented {
  display: flex;
  background: var(--fill);
  border-radius: 10px;
  padding: 3px;
  margin: 24px 0 16px;
}

.seg {
  flex: 1;
  padding: 8px 0;
  border-radius: 8px;
  font-size: 14px;
  font-weight: 500;
  color: var(--text-secondary);
  transition: all 200ms var(--spring-damped);
}

.seg.on {
  background: #fff;
  color: var(--text-primary);
  box-shadow: 0 1px 3px rgba(0, 0, 0, 0.1);
}

.scan-hint {
  text-align: center;
  color: var(--text-secondary);
  padding: 24px 0;
}

.scan-hint i {
  font-size: 40px;
  color: var(--gray-2);
  margin-bottom: 12px;
}
</style>
