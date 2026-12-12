<script lang="ts" setup>
import {CircleCheck, CircleAlert, Info} from '@lucide/vue';
import {toastState} from '../lib/toast';
</script>

<template>
  <Teleport to="body">
    <div class="toast-stack" role="status" aria-live="polite">
      <TransitionGroup name="toast">
        <div v-for="t in toastState.items" :key="t.id" :class="`toast-${t.type}`" class="toast">
          <component
            :is="t.type === 'success' ? CircleCheck : t.type === 'error' ? CircleAlert : Info"
            :size="19" />
          <span>{{ t.text }}</span>
        </div>
      </TransitionGroup>
    </div>
  </Teleport>
</template>

<style scoped>
.toast-stack {
  position: fixed;
  top: calc(12px + env(safe-area-inset-top));
  left: 50%;
  transform: translateX(-50%);
  display: flex;
  flex-direction: column;
  gap: 8px;
  z-index: 2000;
  pointer-events: none;
}

.toast {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 12px 18px;
  border-radius: 999px;
  background: rgba(28, 28, 30, 0.86);
  backdrop-filter: blur(20px) saturate(180%);
  -webkit-backdrop-filter: blur(20px) saturate(180%);
  color: #fff;
  font-size: 15px;
  font-weight: 500;
  box-shadow: 0 4px 16px rgba(0, 0, 0, 0.18);
  width: max-content;
  overflow-wrap: anywhere;
  max-width: 86vw;
}

.toast-success svg {
  color: var(--green);
}

.toast-error svg {
  color: var(--red);
}

.toast-info svg {
  color: var(--blue);
}

.toast-enter-active,
.toast-leave-active {
  transition:
    transform 220ms var(--spring-damped),
    opacity 160ms ease;
}

.toast-enter-from {
  opacity: 0;
  transform: translateY(-16px) scale(0.9);
}

.toast-leave-to {
  opacity: 0;
  transform: translateY(-8px) scale(0.95);
}
</style>
