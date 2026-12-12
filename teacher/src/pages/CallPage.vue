<script lang="ts" setup>
import {computed, onMounted, ref, watch} from 'vue';
import {api} from '../lib/api';
import {currentClassroom, setCurrentClassid, store} from '../lib/store';
import {toast} from '../lib/toast';
import Modal from '../components/Modal.vue';
import PickerField from '../components/PickerField.vue';
import {ToggleGroupItem, ToggleGroupRoot, SelectRoot, SelectTrigger, SelectValue, SelectPortal, SelectContent, SelectViewport, SelectItem, SelectItemText, SelectItemIndicator} from 'reka-ui';
import {Monitor, Check, ChevronDown, Building2, Clock3, Megaphone, Send, UserRound} from '@lucide/vue';

// 消息格式:call=呼叫学生,notice=发送通知
type MsgMode = 'call' | 'notice';
const mode = ref<MsgMode>('call');

// 表单
const studentName = ref('');
const reason = ref('无');
const location = ref('办公室');
const noticeContent = ref('');
const dismissDelaySec = ref(3);
const students = ref<string[]>([]);
const reasonPresets = ref<string[]>([]);
const locationPresets = ref<string[]>([]);

// 二次确认弹窗
const showConfirm = ref(false);
const submitting = ref(false);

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
    if (cid !== classroom.value?.classid) return;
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
  if (submitting.value) return;
  if (!isDismissDelayValid()) {
    toast('播完后停留时间须为 0–300 秒的整数', 'error');
    return;
  }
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
  if (submitting.value) return;
  if (!isDismissDelayValid()) {
    toast('播完后停留时间须为 0–300 秒的整数', 'error');
    return;
  }
  submitting.value = true;
  const isNotice = mode.value === 'notice';
  const what = isNotice ? '通知' : '呼叫';
  try {
    const cid = classroom.value!.classid;
    const body = isNotice
        ? {classid: cid, kind: 'notice', content: noticeContent.value.trim(), dismiss_delay_sec: dismissDelaySec.value}
        : {
          classid: cid,
          kind: 'call',
          student_name: studentName.value.trim(),
          reason: reason.value === '无' ? '' : reason.value,
          location: location.value,
          dismiss_delay_sec: dismissDelaySec.value,
        };
    const res = await api<{ classroom_online: boolean }>('/api/calls', {
      method: 'POST',
      body,
      kind: 'teacher',
    });
    showConfirm.value = false;
    if (isNotice) noticeContent.value = '';
    if (!res.classroom_online) toast(`教室当前不在线,${what}已入队`, 'info');
    else toast(`${what}已入队`, 'success');
  } catch (e: any) {
    toast(e.message ?? '发送失败', 'error');
  } finally {
    submitting.value = false;
  }
}

function isDismissDelayValid(): boolean {
  return Number.isInteger(dismissDelaySec.value) && dismissDelaySec.value >= 0 && dismissDelaySec.value <= 300;
}

function setMode(value: unknown) {
  if (!submitting.value && typeof value === 'string' && (value === 'call' || value === 'notice')) mode.value = value;
}
</script>

<template>
  <div class="call-page">
    <section class="compose-card">
      <header class="compose-head">
        <div class="room-context">
          <span class="eyebrow">发送至</span>
          <strong v-if="!hasMultipleRooms">{{ classroom?.name || '当前教室' }}</strong>
        </div>
        <SelectRoot v-if="hasMultipleRooms" :model-value="store.currentClassid" :disabled="submitting"
                    @update:model-value="value => { if (typeof value === 'string') setCurrentClassid(value) }">
          <SelectTrigger class="room-select-wrap" aria-label="选择教室">
            <Monitor :size="17" />
            <SelectValue class="room-name" />
            <ChevronDown :size="16" />
          </SelectTrigger>
          <SelectPortal>
            <SelectContent class="picker-menu room-menu" position="popper" align="end" :side-offset="6" :collision-padding="12">
              <SelectViewport>
                <SelectItem v-for="c in store.teacher!.classrooms" :key="c.classid" :value="c.classid" class="picker-option">
                  <SelectItemText>{{ c.name || c.classid.slice(0, 8) }}</SelectItemText>
                  <SelectItemIndicator><Check :size="17" /></SelectItemIndicator>
                </SelectItem>
              </SelectViewport>
            </SelectContent>
          </SelectPortal>
        </SelectRoot>
      </header>

      <div v-if="!hasClassroom" class="no-room" role="status">
        <Building2 :size="20" />
        <div>
          <strong>还没有可用教室</strong>
          <p>请联系管理员为你的账号授权教室。</p>
        </div>
      </div>

      <ToggleGroupRoot
        :model-value="mode"
        :disabled="submitting"
        aria-label="消息类型"
        class="mode-switch"
        type="single"
        @update:model-value="setMode">
        <ToggleGroupItem class="mode-option" value="call">
          <UserRound :size="17" />
          <span>呼叫学生</span>
        </ToggleGroupItem>
        <ToggleGroupItem class="mode-option" value="notice">
          <Megaphone :size="17" />
          <span>文字通知</span>
        </ToggleGroupItem>
      </ToggleGroupRoot>

      <div v-if="mode === 'call'" class="form-fields">
        <label class="field-block">
          <span class="field-label">学生姓名</span>
          <PickerField v-model="studentName" :options="students" placeholder="搜索或输入学生姓名" />
        </label>
        <label class="field-block">
          <span class="field-label">呼叫地点</span>
          <PickerField v-model="location" :options="locationPresets" placeholder="选择或输入地点" />
        </label>
        <label class="field-block">
          <span class="field-label">呼叫原因</span>
          <PickerField v-model="reason" :options="reasonPresets" placeholder="选择或输入原因" />
        </label>
      </div>
      <div v-else class="field-block notice-block">
        <label class="field-label" for="notice-content">通知内容</label>
        <textarea
          id="notice-content"
          v-model="noticeContent"
          class="field notice-area"
          maxlength="500"
          placeholder="写下要传达给教室的内容"
          rows="4" />
        <span class="count">{{ noticeContent.length }} / 500</span>
      </div>

      <div class="detail-grid">
        <div class="detail-item">
          <label for="dismiss-delay">
            <Clock3 :size="16" />
            播完后停留
          </label>
          <div class="delay-control">
            <input
              id="dismiss-delay"
              v-model.number="dismissDelaySec"
              :disabled="submitting"
              class="delay-input"
              max="300"
              min="0"
              step="1"
              type="number" />
            <span>秒</span>
          </div>
        </div>
      </div>
      <p class="hint">语音播完后开始计时，0–300 秒可选。</p>
      <footer class="submit-row">
        <button :disabled="submitting || !hasClassroom" class="submit-button" @click="openConfirm">
          <span>{{ submitting ? '正在发送…' : mode === 'call' ? '确认呼叫' : '发送通知' }}</span>
          <Send v-if="!submitting" :size="17" />
          <span v-else class="button-spinner" aria-hidden="true" />
        </button>
      </footer>
    </section>

    <Modal v-model="showConfirm" :busy="submitting" :title="mode === 'call' ? '确认呼叫' : '确认发送通知'">
      <div class="confirm-body">
        <template v-if="mode === 'call'">
          <div class="confirm-student">
            <UserRound :size="19" />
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
            <div class="confirm-row">
              <span class="confirm-label">播完后停留</span>
              <span>{{ dismissDelaySec }} 秒</span>
            </div>
          </div>
        </template>
        <template v-else>
          <div class="confirm-notice">
            <Megaphone :size="20" />
            <p>{{ noticeContent }}</p>
          </div>
          <div class="confirm-rows">
            <div class="confirm-row">
              <span class="confirm-label">发送者</span>
              <span>{{ store.teacher?.teacher_name }}</span>
            </div>
            <div class="confirm-row">
              <span class="confirm-label">播完后停留</span>
              <span>{{ dismissDelaySec }} 秒</span>
            </div>
          </div>
        </template>
      </div>
      <template #footer>
        <button :disabled="submitting" class="btn btn-secondary" @click="showConfirm = false">取消</button>
        <button :disabled="submitting" class="btn btn-primary" @click="doCall">
          {{ submitting ? '提交中…' : mode === 'call' ? '确认呼叫' : '确认发送' }}
        </button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.compose-card {
  min-width: 0;
  background: var(--surface, #fff);
  border: 1px solid var(--line, #e7eaf0);
  border-radius: 24px;
  box-shadow: 0 14px 38px rgba(30, 48, 82, 0.06);
}
.compose-card {
  padding: clamp(22px, 3vw, 34px);
}
.compose-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  margin-bottom: 24px;
}
.eyebrow {
  font-size: 0.8125rem;
  font-weight: 650;
  letter-spacing: 0.04em;
  color: var(--ink-muted, #68758a);
}
.room-select-wrap {
  display: flex;
  align-items: center;
  gap: 9px;
  max-width: 50%;
  min-width: 0;
  padding: 10px 13px;
  border: 1px solid var(--line, #e7eaf0);
  border-radius: 13px;
  color: var(--ink-soft, #46546b);
}
.room-name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.no-room {
  display: flex;
  gap: 14px;
  align-items: center;
  margin-bottom: 20px;
  padding: 16px;
  border-radius: 16px;
  background: #fff7e8;
  color: #87540a;
}
.no-room strong {
  display: block;
}
.no-room p {
  font-size: 0.875rem;
  margin-top: 3px;
  color: #896d42;
}
.mode-switch {
  display: flex;
  gap: 6px;
  padding: 5px;
  background: #f1f3f7;
  border-radius: 15px;
  margin-bottom: 24px;
}
.mode-option {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 9px;
  min-height: 45px;
  flex: 1;
  border-radius: 11px;
  color: #68758a;
  font-weight: 600;
  transition:
    background 0.18s ease,
    color 0.18s ease,
    box-shadow 0.18s ease;
}
.mode-option[data-state='on'] {
  background: #fff;
  color: #172338;
  box-shadow: 0 2px 8px rgba(24, 43, 75, 0.1);
}
.mode-option:focus-visible {
  outline: 3px solid rgba(7, 107, 229, 0.24);
  outline-offset: 2px;
}
.form-fields {
  display: grid;
  gap: 18px;
}
.field-block {
  min-width: 0;
  display: grid;
  gap: 8px;
}
.field-label {
  font-size: 0.875rem;
  font-weight: 650;
  color: #44536a;
}
.notice-block {
  position: relative;
  margin-bottom: 14px;
}
.notice-area {
  min-height: 144px;
  resize: vertical;
  line-height: 1.55;
  padding-bottom: 30px;
}
.count {
  position: absolute;
  right: 13px;
  bottom: 11px;
  color: var(--text-tertiary);
  font-size: 0.75rem;
}
.detail-grid {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 12px;
  margin-top: 22px;
  padding-top: 18px;
  border-top: 1px solid #edf0f4;
}
.detail-item {
  min-width: 0;
  display: grid;
  gap: 9px;
}
.detail-item > span,
.detail-item > label {
  display: flex;
  align-items: center;
  gap: 7px;
  font-size: 0.8125rem;
  color: #758198;
}
.detail-item strong {
  font-size: 0.9375rem;
  font-weight: 600;
  overflow-wrap: anywhere;
}
.delay-control {
  display: flex;
  align-items: center;
  gap: 8px;
}
.delay-input {
  width: 82px;
  height: 38px;
  padding: 0 10px;
  border: 1px solid var(--line, #e7eaf0);
  border-radius: 10px;
  background: #fff;
  font: inherit;
}
.hint {
  margin-top: 13px;
  color: var(--text-tertiary);
  font-size: 0.75rem;
  line-height: 1.5;
}
.submit-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 14px;
  margin-top: 24px;
}
.submit-button {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 10px;
  min-height: 48px;
  padding: 0 19px;
  border-radius: 14px;
  background: var(--blue, #076be5);
  color: white;
  font-weight: 650;
  box-shadow: 0 6px 16px rgba(7, 107, 229, 0.2);
  transition:
    transform 0.12s ease,
    background 0.15s ease,
    opacity 0.15s ease;
}
.submit-button:hover:not(:disabled) {
  background: #075cc4;
}
.submit-button:active:not(:disabled) {
  transform: scale(0.98);
}
.submit-button:disabled {
  opacity: 0.58;
  cursor: not-allowed;
}
.button-spinner {
  width: 16px;
  height: 16px;
  border: 2px solid rgba(255, 255, 255, 0.4);
  border-top-color: #fff;
  border-radius: 50%;
  animation: spin 0.8s linear infinite;
}
.room-context {
  display: grid;
  gap: 4px;
}
.room-context strong {
  font-size: 1rem;
  font-weight: 650;
  letter-spacing: -0.015em;
  overflow-wrap: anywhere;
}
.room-select-wrap {
  margin-left: auto;
}
@keyframes spin {
  to {
    transform: rotate(360deg);
  }
}
.confirm-notice {
  display: flex;
  gap: 12px;
  padding: 16px 0;
  font-size: 1.0625rem;
  line-height: 1.6;
}
.confirm-notice svg {
  color: var(--blue);
  flex: none;
  margin-top: 3px;
}
.confirm-notice p {
  flex: 1;
  min-width: 0;
  overflow-wrap: anywhere;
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
  min-width: 0;
  overflow-wrap: anywhere;
  font-size: 1.75rem;
  font-weight: 700;
  letter-spacing: -0.02em;
}
.confirm-rows {
  border-top: 1px solid var(--separator);
}
.confirm-row {
  display: flex;
  justify-content: space-between;
  gap: 20px;
  padding: 12px 0;
  font-size: 1rem;
}
.confirm-row > span:last-child {
  min-width: 0;
  text-align: right;
  overflow-wrap: anywhere;
}
.confirm-label {
  flex: none;
  color: var(--text-tertiary);
}
@media (max-width: 760px) {
  .call-page {
    display: flex;
    flex-direction: column;
    flex: 1;
    gap: 12px;
    padding: 0;
  }
  .compose-card {
    width: 100%;
    flex: 1;
    display: flex;
    flex-direction: column;
    padding: 16px;
    border-radius: 20px;
  }
  .compose-head {
    margin-bottom: 12px;
  }
  .mode-switch {
    gap: 4px;
    padding: 3px;
    margin-bottom: 15px;
  }
  .mode-option {
    min-height: 40px;
    gap: 7px;
  }
  .form-fields {
    gap: 11px;
  }
  .field-block {
    gap: 6px;
  }
  .detail-grid {
    gap: 10px;
    margin-top: 12px;
    padding-top: 12px;
  }
  .hint {
    margin-top: 8px;
  }
  .submit-row {
    align-items: stretch;
    flex-direction: column;
    margin-top: auto;
    padding-top: 14px;
  }
  .submit-row .submit-button {
    width: 100%;
    min-height: 50px;
    border-radius: 15px;
  }
}
@media (max-width: 760px) and (max-height: 700px) {
  .compose-card {
    padding: 12px;
  }
  .compose-head {
    margin-bottom: 8px;
  }
  .mode-switch {
    margin-bottom: 10px;
  }
  .form-fields {
    gap: 7px;
  }
  .field-block {
    gap: 4px;
  }
  .detail-grid {
    margin-top: 8px;
    padding-top: 8px;
  }
  .detail-item {
    gap: 6px;
  }
  .hint {
    margin-top: 5px;
  }
  .submit-row {
    padding-top: 8px;
  }
  .submit-row .submit-button {
    min-height: 48px;
  }
}
@media (prefers-reduced-motion: reduce) {
  .mode-option,
  .submit-button {
    transition: none;
  }
  .button-spinner {
    animation: none;
  }
}
.detail-item {
  display: flex;
  align-items: center;
  gap: 9px;
}
.detail-grid {
  grid-template-columns: 1fr;
}
.detail-item {
  justify-content: space-between;
}
.detail-item > label {
  font-size: 0.92rem;
  color: var(--text-secondary);
}
.submit-button {
  width: 100%;
}
.room-select-wrap {
  max-width: 75%;
}
.room-select-wrap[data-state="open"] { border-color: var(--blue); }
.field-block {
  min-width: 0;
  overflow-wrap: anywhere;
}
</style>
