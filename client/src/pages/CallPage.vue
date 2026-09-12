<script lang="ts" setup>
import {computed, onMounted, ref, watch} from 'vue';
import {api} from '../lib/api';
import {currentClassroom, setCurrentClassid, store} from '../lib/store';
import {toast} from '../lib/toast';
import Modal from '../components/Modal.vue';
import PickerField from '../components/PickerField.vue';

// 消息格式:call=呼叫学生,notice=发送通知
type MsgMode = 'call' | 'notice';
const mode = ref<MsgMode>('call');

// 表单
const studentName = ref('');
const reason = ref('无');
const location = ref('办公室');
const noticeContent = ref('');
const students = ref<string[]>([]);
const reasonPresets = ref<string[]>([]);
const locationPresets = ref<string[]>([]);

// 二次确认弹窗
const showConfirm = ref(false);
const submitting = ref(false);

// 8 秒反悔期
const pendingCall = ref<{ id: string; countdown: number } | null>(null);
let countdownTimer: ReturnType<typeof setInterval> | null = null;

const classroom = computed(() => currentClassroom.value);
const hasClassroom = computed(() => !!classroom.value);
const hasMultipleRooms = computed(() => (store.teacher?.classrooms.length ?? 0) > 1);

async function loadPresets() {
  const cid = classroom.value?.classid;
  if (!cid) return;
  try {
    const [s, r, l] = await Promise.all([
      api<{
        items: { name: string }[]
      }>(`/api/students?classid=${cid}`, {kind: 'teacher'}).then((x) => x.items.map((i) => i.name)),
      api<{
        items: { value: string }[]
      }>(`/api/presets?classid=${cid}&kind=reason`, {kind: 'teacher'}).then((x) => x.items.map((i) => i.value)),
      api<{
        items: { value: string }[]
      }>(`/api/presets?classid=${cid}&kind=location`, {kind: 'teacher'}).then((x) => x.items.map((i) => i.value)),
    ]);
    students.value = s;
    reasonPresets.value = r;
    locationPresets.value = l;
    // 默认地点:优先预设"办公室",否则用预设第一项
    if (locationPresets.value.length > 0 && !locationPresets.value.includes(location.value)) {
      location.value = locationPresets.value.includes('办公室') ? '办公室' : locationPresets.value[0];
    }
  } catch (e: any) {
    toast(e.message ?? '加载失败', 'error');
  }
}

onMounted(loadPresets);
watch(() => classroom.value?.classid, loadPresets);

function openConfirm() {
  if (!classroom.value) {
    toast('尚未授权教室,请联系电教管理员', 'error');
    return;
  }
  if (mode.value === 'notice') {
    if (!noticeContent.value.trim()) {
      toast('请填写通知内容', 'error');
      return;
    }
  } else if (!studentName.value.trim()) {
    toast('请填写学生姓名', 'error');
    return;
  }
  showConfirm.value = true;
}

async function doCall() {
  submitting.value = true;
  const isNotice = mode.value === 'notice';
  const what = isNotice ? '通知' : '呼叫';
  try {
    const cid = classroom.value!.classid;
    const body = isNotice
        ? {classid: cid, kind: 'notice', content: noticeContent.value.trim()}
        : {
          classid: cid,
          kind: 'call',
          student_name: studentName.value.trim(),
          reason: reason.value === '无' ? '' : reason.value,
          location: location.value,
        };
    const res = await api<{ call: { id: string }; classroom_online: boolean }>('/api/calls', {
      method: 'POST',
      body,
      kind: 'teacher',
    });
    showConfirm.value = false;
    if (isNotice) noticeContent.value = '';
    // 进入 5 秒反悔期
    pendingCall.value = {id: res.call.id, countdown: 5};
    if (!res.classroom_online) toast(`教室当前不在线,${what}已入队`, 'info');
    else toast(`${what}已提交`, 'success');
    startCountdown();
  } catch (e: any) {
    toast(e.message ?? '发送失败', 'error');
  } finally {
    submitting.value = false;
  }
}

function startCountdown() {
  stopCountdown();
  countdownTimer = setInterval(() => {
    if (!pendingCall.value) return;
    pendingCall.value.countdown -= 1;
    if (pendingCall.value.countdown <= 0) {
      stopCountdown();
      pendingCall.value = null;
      // 反悔期结束,呼叫已入队
    }
  }, 1000);
}

function stopCountdown() {
  if (countdownTimer) {
    clearInterval(countdownTimer);
    countdownTimer = null;
  }
}

async function undoCall() {
  if (!pendingCall.value) return;
  const id = pendingCall.value.id;
  stopCountdown();
  pendingCall.value = null;
  try {
    await api(`/api/calls/${id}`, {method: 'DELETE', kind: 'teacher'});
    toast('已撤销,未进入队列', 'info');
  } catch (e: any) {
    toast(e.message ?? '撤销失败', 'error');
  }
}
</script>

<template>
  <div class="call-page">
    <!-- 教室选择器(多教室时) -->
    <div v-if="hasMultipleRooms" class="section-label" style="padding-top: 8px">当前教室</div>
    <div v-if="hasMultipleRooms" class="group" style="margin: 0 16px">
      <label class="row">
        <i class="fa-solid fa-chalkboard" style="color: var(--text-tertiary)"/>
        <select v-model="store.currentClassid" class="plain-select" @change="setCurrentClassid(store.currentClassid)">
          <option v-for="c in store.teacher!.classrooms" :key="c.classid" :value="c.classid">
            {{ c.name || c.classid.slice(0, 8) }}
          </option>
        </select>
      </label>
    </div>

    <!-- 未授权教室提示 -->
    <div v-if="!hasClassroom" class="no-room">
      <i class="fa-solid fa-circle-exclamation"/>
      <div>
        <div class="no-room-title">尚未授权任何教室</div>
        <div class="caption">请联系电教管理员为你的账号授权教室后再使用</div>
      </div>
    </div>

    <!-- 8 秒反悔期横幅 -->
    <Transition name="banner">
      <div v-if="pendingCall" class="pending-banner">
        <i class="fa-solid fa-hourglass-half fa-spin"/>
        <div class="pending-text">
          <div class="pending-title">已提交</div>
          <div class="pending-sub">{{ pendingCall.countdown }} 秒后可进入队列</div>
        </div>
        <button class="undo-btn" @click="undoCall">撤销</button>
      </div>
    </Transition>

    <!-- 消息格式切换 -->
    <div class="msg-switch">
      <button :class="{ on: mode === 'call' }" class="seg" @click="mode = 'call'">
        <i class="fa-solid fa-user"/> 呼叫学生
      </button>
      <button :class="{ on: mode === 'notice' }" class="seg" @click="mode = 'notice'">
        <i class="fa-solid fa-bullhorn"/> 发送通知
      </button>
    </div>

    <!-- 呼叫学生表单 -->
    <template v-if="mode === 'call'">
      <div class="section-label">呼叫学生</div>
      <div class="group form-group">
        <div class="form-row">
          <label class="form-label">学生姓名</label>
          <PickerField v-model="studentName" :options="students" placeholder="搜索或输入姓名"/>
        </div>
        <div class="form-row">
          <label class="form-label">呼叫地点</label>
          <PickerField v-model="location" :options="locationPresets" placeholder="选择或输入地点"/>
        </div>
        <div class="form-row">
          <label class="form-label">呼叫原因</label>
          <PickerField v-model="reason" :options="reasonPresets" placeholder="选择或输入原因"/>
        </div>
      </div>
    </template>

    <!-- 发送通知表单 -->
    <template v-else>
      <div class="section-label">通知内容</div>
      <div class="group form-group">
        <div class="form-row">
          <textarea v-model="noticeContent" class="field notice-area" maxlength="500" placeholder="请班长课间到办公室..."
                    rows="4"/>
          <div class="notice-count caption">{{ noticeContent.length }}/500</div>
        </div>
      </div>
    </template>

    <div class="section-label">{{ mode === 'call' ? '呼叫老师' : '发送者' }}</div>
    <div class="group" style="margin: 0 16px">
      <div class="row">
        <i class="fa-solid fa-user-tie" style="color: var(--text-tertiary)"/>
        <span>{{ store.teacher?.teacher_name }}</span>
        <span class="caption" style="margin-left: auto">自动带出</span>
      </div>
    </div>

    <div class="call-btn-wrap">
      <button :disabled="!!pendingCall || !hasClassroom" class="btn btn-primary call-btn" @click="openConfirm">
        <i :class="mode === 'call' ? 'fa-solid fa-bullhorn' : 'fa-solid fa-paper-plane'"/>
        {{ pendingCall ? '发送中…' : (mode === 'call' ? '呼叫' : '发送通知') }}
      </button>
    </div>

    <!-- 二次确认弹窗(自实现) -->
    <Modal v-model="showConfirm" :title="mode === 'call' ? '确认呼叫' : '确认发送通知'">
      <div class="confirm-body">
        <template v-if="mode === 'call'">
          <div class="confirm-student">
            <i class="fa-solid fa-user"/>
            <span class="confirm-name">{{ studentName }}</span>
          </div>
          <div class="confirm-rows">
            <div class="confirm-row">
              <span class="confirm-label">地点</span>
              <span>{{ location }}</span>
            </div>
            <div class="confirm-row">
              <span class="confirm-label">原因</span>
              <span>{{ reason === '无' ? '—' : reason }}</span>
            </div>
            <div class="confirm-row">
              <span class="confirm-label">老师</span>
              <span>{{ store.teacher?.teacher_name }}</span>
            </div>
          </div>
        </template>
        <template v-else>
          <div class="confirm-notice">
            <i class="fa-solid fa-bullhorn"/>
            <p>{{ noticeContent }}</p>
          </div>
          <div class="confirm-rows">
            <div class="confirm-row">
              <span class="confirm-label">发送者</span>
              <span>{{ store.teacher?.teacher_name }}</span>
            </div>
          </div>
        </template>
      </div>
      <template #footer>
        <button class="btn btn-secondary" @click="showConfirm = false">取消</button>
        <button :disabled="submitting" class="btn btn-primary" @click="doCall">
          {{ submitting ? '提交中…' : (mode === 'call' ? '确认呼叫' : '确认发送') }}
        </button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.call-page {
  padding-bottom: 24px;
}

.form-group {
  margin: 0 16px;
  padding: 4px 16px;
}

.form-row {
  padding: 12px 0;
}

.form-row + .form-row {
  border-top: 1px solid var(--separator);
}

.form-label {
  display: block;
  font-size: 13px;
  color: var(--text-tertiary);
  margin-bottom: 8px;
}

.plain-select {
  width: 100%;
  border: none;
  background: none;
  font-size: 17px;
  outline: none;
}

.no-room {
  display: flex;
  align-items: center;
  gap: 12px;
  margin: 12px 16px 0;
  padding: 14px 16px;
  border-radius: var(--radius-md);
  background: rgba(255, 149, 0, 0.12);
  color: #b26a00;
}

.no-room i {
  font-size: 22px;
}

.no-room-title {
  font-weight: 600;
  font-size: 15px;
}

/* 消息格式切换 */
.msg-switch {
  display: flex;
  background: var(--fill);
  border-radius: 10px;
  padding: 3px;
  margin: 12px 16px 0;
}

.seg {
  flex: 1;
  padding: 9px 0;
  border-radius: 8px;
  font-size: 14px;
  font-weight: 500;
  color: var(--text-secondary);
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 6px;
  transition: all 200ms var(--spring-damped);
}

.seg.on {
  background: #fff;
  color: var(--text-primary);
  box-shadow: 0 1px 3px rgba(0, 0, 0, 0.1);
}

.notice-area {
  resize: vertical;
  min-height: 96px;
  line-height: 1.5;
}

.notice-count {
  margin-top: 6px;
  text-align: right;
}

.confirm-notice {
  display: flex;
  gap: 12px;
  padding: 16px 0;
  font-size: 17px;
  line-height: 1.6;
}

.confirm-notice i {
  color: var(--blue);
  font-size: 20px;
  margin-top: 2px;
  flex-shrink: 0;
}

.confirm-notice p {
  flex: 1;
  word-break: break-word;
}

.call-btn-wrap {
  padding: 24px 16px;
}

.call-btn {
  width: 100%;
  min-height: 52px;
  font-size: 18px;
  border-radius: 14px;
}

.pending-banner {
  display: flex;
  align-items: center;
  gap: 12px;
  margin: 12px 16px 0;
  padding: 14px 16px;
  border-radius: var(--radius-md);
  background: rgba(10, 132, 255, 0.12);
  color: var(--blue);
}

.pending-title {
  font-weight: 600;
  font-size: 15px;
}

.pending-sub {
  font-size: 13px;
  opacity: 0.8;
}

.undo-btn {
  margin-left: auto;
  background: #fff;
  color: var(--red);
  font-weight: 600;
  padding: 8px 16px;
  border-radius: 999px;
  flex-shrink: 0;
}

.undo-btn:active {
  transform: scale(0.95);
}

.confirm-body {
  padding-top: 8px;
}

.confirm-student {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 10px;
  padding: 20px;
}

.confirm-name {
  font-size: 28px;
  font-weight: 700;
  letter-spacing: -0.02em;
}

.confirm-rows {
  border-top: 1px solid var(--separator);
}

.confirm-row {
  display: flex;
  justify-content: space-between;
  padding: 12px 0;
  font-size: 16px;
}

.confirm-label {
  color: var(--text-tertiary);
}

.banner-enter-active, .banner-leave-active {
  transition: all 300ms var(--spring);
}

.banner-enter-from, .banner-leave-to {
  opacity: 0;
  transform: translateY(-10px);
}
</style>
