<script lang="ts" setup>
import {Camera} from '@lucide/vue';
import {ref} from 'vue';
import {api} from '../lib/api';
import {parseBindCode} from '../lib/bind-code';
import {setTeacher, setTeacherToken, type TeacherInfo} from '../lib/store';
import {toast} from '../lib/toast';
import QrScanner from '../components/QrScanner.vue';

const emit = defineEmits<{ (e: 'bound'): void }>();

const code = ref('');
const loading = ref(false);
const mode = ref<'input' | 'scan'>('input');
const scanning = ref(false);

interface BindResponse extends TeacherInfo {
  teacher_token: string;
}

async function doBind() {
  if (loading.value || !code.value.trim()) return;
  const token = parseBindCode(code.value, window.location.origin);
  if (!token) {
    toast('绑定码格式不正确，请粘贴管理员生成的完整绑定码。', 'error');
    return;
  }
  loading.value = true;
  try {
    const res = await api<BindResponse>('/api/auth/bind', {
      method: 'POST',
      body: {token},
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

async function onScanned(text: string) {
  if (loading.value) return;
  scanning.value = false;
  mode.value = 'input';
  const token = parseBindCode(text, window.location.origin);
  if (!token) {
    const value = text.trim();
    const isClassroomId = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value);
    toast(isClassroomId ? '这是教室二维码，不能用于绑定教师身份。请扫描管理员生成的绑定码。' : '二维码不是有效的教师身份绑定码，请扫描管理员生成的绑定码。', 'error');
    return;
  }
  code.value = token;
  await doBind();
}
</script>

<template>
  <div class="bind">
    <div class="bind-card">
      <div class="logo">
        <img alt="教室呼叫" src="/bind.png" />
      </div>
      <h1 class="display" style="text-align: center">教室呼叫</h1>
      <p class="caption" style="text-align: center; margin-top: 6px">使用管理员提供的绑定码登录教师端</p>

      <div class="segmented">
        <button
          :disabled="loading"
          :class="{ on: mode === 'input' }"
          class="seg"
          @click="
            mode = 'input';
            scanning = false;
          ">
          输入绑定码
        </button>
        <button
          :disabled="loading"
          :class="{ on: mode === 'scan' }"
          class="seg"
          @click="
            mode = 'scan';
            scanning = true;
          ">
          扫码绑定
        </button>
      </div>

      <template v-if="mode === 'input'">
        <input
          v-model="code"
          aria-label="绑定码"
          :disabled="loading"
          class="field"
          placeholder="粘贴绑定码"
          @keyup.enter="doBind" />
        <button
          :disabled="loading || !code.trim()"
          class="btn btn-primary"
          style="width: 100%; margin-top: 16px"
          @click="doBind">
          {{ loading ? '绑定中…' : '绑定' }}
        </button>
      </template>
      <template v-else>
        <div class="scan-hint">
          <Camera :size="32" />
          <p>将管理员生成的教师绑定码放入取景框</p>
          <p class="caption">请允许浏览器使用摄像头；也可以切换到「输入绑定码」</p>
        </div>
      </template>

      <p class="caption" style="text-align: center; margin-top: 20px">没有绑定码？请联系电教管理员。</p>
    </div>
    <QrScanner
      v-if="scanning"
      tip="请扫描管理员生成的教师身份绑定码"
      @detected="onScanned"
      @close="
        scanning = false;
        mode = 'input';
      " />
  </div>
</template>

<style scoped>
.bind {
  width: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 24px 16px;
}

.bind-card {
  width: 100%;
  max-width: 400px;
  background: var(--bg-elevated);
  border-radius: 20px;
  padding: 36px 24px;
  box-shadow:
    0 16px 56px #2035620d,
    var(--shadow-card);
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
  min-height: 42px;
  border-radius: 8px;
  font-size: 0.875rem;
  font-weight: 500;
  color: var(--text-secondary);
  transition: background 160ms var(--spring-damped);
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

.scan-hint svg {
  font-size: 2.5rem;
  color: var(--gray-2);
  margin-bottom: 12px;
}
</style>
