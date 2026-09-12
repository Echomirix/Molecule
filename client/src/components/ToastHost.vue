<script lang="ts" setup>
import {toastState} from '../lib/toast';
</script>

<template>
  <Teleport to="body">
    <div class="toast-stack">
      <TransitionGroup name="toast">
        <div v-for="t in toastState.items" :key="t.id" :class="`toast-${t.type}`" class="toast">
          <i v-if="t.type === 'success'" class="fa-solid fa-circle-check"/>
          <i v-else-if="t.type === 'error'" class="fa-solid fa-circle-exclamation"/>
          <i v-else class="fa-solid fa-circle-info"/>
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
  max-width: 86vw;
}

.toast-success i {
  color: var(--green);
}

.toast-error i {
  color: var(--red);
}

.toast-info i {
  color: var(--blue);
}

.toast-enter-active, .toast-leave-active {
  transition: all 300ms var(--spring);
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
