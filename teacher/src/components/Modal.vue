<script lang="ts" setup>
import {DialogRoot, DialogPortal, DialogOverlay, DialogContent, DialogTitle, DialogClose} from 'reka-ui';
import {X} from '@lucide/vue';

const props = withDefaults(defineProps<{
  modelValue: boolean;
  title?: string;
  busy?: boolean;
  footer?: boolean;
}>(), {title: '', footer: true, busy: false});
const emit = defineEmits<{ (e: 'update:modelValue', value: boolean): void }>();

function updateOpen(open: boolean) {
  if (!open && props.busy) return;
  emit('update:modelValue', open);
}
</script>

<template>
  <DialogRoot :open="modelValue" @update:open="updateOpen">
    <DialogPortal>
      <DialogOverlay class="modal-scrim" />
      <DialogContent
        class="modal-sheet"
        :aria-busy="busy"
        :aria-describedby="undefined"
        @escape-key-down="busy && $event.preventDefault()"
        @interact-outside="busy && $event.preventDefault()">
        <div class="modal-header">
          <DialogTitle class="modal-title">{{ title }}</DialogTitle>
          <DialogClose class="modal-close" aria-label="关闭" :disabled="busy"><X :size="18" /></DialogClose>
        </div>
        <div class="modal-body"><slot /></div>
        <div v-if="footer" class="modal-footer"><slot name="footer" /></div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>

<style scoped>
.modal-scrim {
  position: fixed;
  inset: 0;
  background: rgb(12 23 42 / 34%);
  z-index: 1000;
  animation: dim 160ms ease-out;
}
.modal-sheet {
  position: fixed;
  z-index: 1001;
  top: 50%;
  left: 50%;
  transform: translate(-50%, -50%);
  width: min(30rem, 100% - 2rem);
  max-height: min(90dvh, 56rem);
  display: flex;
  flex-direction: column;
  overflow: auto;
  border-radius: 24px;
  background: white;
  box-shadow: var(--shadow-sheet);
  outline: none;
  animation: appear 210ms var(--spring-damped);
}
.modal-header,
.modal-footer {
  display: flex;
  align-items: center;
  gap: 12px;
  flex: none;
  padding: 1.25rem 1.5rem;
}
.modal-header {
  justify-content: space-between;
}
.modal-title {
  font-size: 1.2rem;
  line-height: 1.35;
  letter-spacing: -0.015em;
  overflow-wrap: anywhere;
}
.modal-close {
  display: grid;
  place-items: center;
  width: 36px;
  height: 36px;
  flex: none;
  border-radius: 50%;
  color: var(--text-secondary);
  background: var(--fill);
}
.modal-close:disabled {
  opacity: 0.45;
}
.modal-body {
  padding: 0 1.5rem 1rem;
  overflow: auto;
  overflow-wrap: anywhere;
  overscroll-behavior: contain;
}
.modal-footer {
  padding-top: 0.5rem;
}
.modal-footer :deep(.btn) {
  flex: 1;
  padding-inline: 0.5rem;
}
.modal-sheet[data-state='closed'],
.modal-scrim[data-state='closed'] {
  animation-direction: reverse;
  animation-duration: 140ms;
  animation-name: dim-out;
}
@keyframes dim {
  from {
    opacity: 0;
  }
}
@keyframes dim-out {
  from {
    opacity: 0;
  }
  to {
    opacity: 1;
  }
}
@keyframes appear {
  from {
    opacity: 0;
    transform: translate(-50%, -48%) scale(0.975);
  }
}
@media (max-width: 540px) {
  .modal-sheet {
    inset: auto 0 0;
    width: 100%;
    transform: none;
    border-radius: 24px 24px 0 0;
    padding-bottom: env(safe-area-inset-bottom);
    animation-name: sheet-in;
  }
  .modal-sheet[data-state='closed'] {
    animation-name: sheet-out;
  }
  .modal-close {
    width: 44px;
    height: 44px;
  }
  @keyframes sheet-in {
    from {
      transform: translateY(100%);
    }
  }
  @keyframes sheet-out {
    from {
      transform: translateY(100%);
    }
    to {
      transform: translateY(0);
    }
  }
}
</style>
