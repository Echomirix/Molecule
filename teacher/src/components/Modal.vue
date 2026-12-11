<script lang="ts" setup>
import {onBeforeUnmount, onMounted, ref, watch} from 'vue';

const props = withDefaults(defineProps<{
  modelValue: boolean;
  title?: string;
  /** 请求处理中禁止关闭，避免重开弹窗后重复提交。 */
  busy?: boolean;
  /** 底部是否固定(行动按钮区) */
  footer?: boolean;
}>(), {title: '', footer: true, busy: false});

const emit = defineEmits<{
  (e: 'update:modelValue', v: boolean): void;
}>();

const show = ref(props.modelValue);

watch(() => props.modelValue, (v) => {
  show.value = v;
});
watch(show, (v) => emit('update:modelValue', v));

function close() {
  if (props.busy) return;
  show.value = false;
}

function onKeydown(e: KeyboardEvent) {
  if (e.key === 'Escape') close();
}

onMounted(() => window.addEventListener('keydown', onKeydown));
onBeforeUnmount(() => window.removeEventListener('keydown', onKeydown));
</script>

<template>
  <Teleport to="body">
    <Transition name="modal">
      <div v-if="show" class="modal-scrim" @click.self="close">
        <div aria-modal="true" :aria-busy="busy" class="modal-sheet" role="dialog">
          <div class="modal-grabber"/>
          <div class="modal-header">
            <h2 v-if="title" class="modal-title">{{ title }}</h2>
            <button :disabled="busy" aria-label="关闭" class="modal-close" @click="close">
              <i class="fa-solid fa-xmark"/>
            </button>
          </div>
          <div class="modal-body">
            <slot/>
          </div>
          <div v-if="footer" class="modal-footer">
            <slot name="footer"/>
          </div>
        </div>
      </div>
    </Transition>
  </Teleport>
</template>

<style scoped>
.modal-scrim {
  position: fixed;
  inset: 0;
  background: rgba(0, 0, 0, 0.4);
  display: flex;
  align-items: flex-end;
  justify-content: center;
  z-index: 1000;
}

.modal-sheet {
  width: 100%;
  max-width: 480px;
  max-height: 85vh;
  overflow: auto;
  background: #fff;
  border-radius: 20px 20px 0 0;
  padding: 8px 16px calc(16px + env(safe-area-inset-bottom));
  display: flex;
  flex-direction: column;
  box-shadow: 0 -4px 24px rgba(0, 0, 0, 0.12);
}

.modal-grabber {
  width: 36px;
  height: 5px;
  border-radius: 3px;
  background: var(--gray-3);
  margin: 0 auto 8px;
}

.modal-header {
  display: flex;
  gap: 12px;
  align-items: center;
  justify-content: space-between;
  min-height: 44px;
}

.modal-title {
  min-width: 0;
  overflow-wrap: anywhere;
  font-size: 17px;
  font-weight: 600;
}

.modal-close {
  flex-shrink: 0;
  width: 30px;
  height: 30px;
  border-radius: 50%;
  background: var(--fill);
  color: var(--text-secondary);
  display: flex;
  align-items: center;
  justify-content: center;
}

.modal-close:disabled {
  opacity: 0.4;
  cursor: not-allowed;
}

.modal-body {
  min-width: 0;
  overflow-wrap: anywhere;
  padding: 4px 0 12px;
}

.modal-footer {
  display: flex;
  gap: 12px;
  padding-top: 8px;
}

.modal-footer > * {
  flex: 1;
}

/* spring 动效:从底部滑入 */
.modal-enter-active {
  transition: opacity 240ms var(--spring-damped);
}

.modal-enter-active .modal-sheet {
  transition: transform 360ms var(--spring);
}

.modal-leave-active {
  transition: opacity 200ms ease;
}

.modal-leave-active .modal-sheet {
  transition: transform 240ms var(--spring-damped);
}

.modal-enter-from, .modal-leave-to {
  opacity: 0;
}

.modal-enter-from .modal-sheet {
  transform: translateY(100%);
}

.modal-leave-to .modal-sheet {
  transform: translateY(100%);
}

@media (min-width: 520px) {
  .modal-scrim {
    align-items: center;
  }

  .modal-sheet {
    border-radius: 20px;
  }

  .modal-enter-from .modal-sheet, .modal-leave-to .modal-sheet {
    transform: translateY(20px) scale(0.98);
  }
}
</style>
