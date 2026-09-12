<script lang="ts" setup>
import {computed, onBeforeUnmount, onMounted, ref} from 'vue';

const props = withDefaults(defineProps<{
  modelValue: string;
  options: string[];
  placeholder?: string;
  allowCustom?: boolean;
}>(), {placeholder: '', allowCustom: true});

const emit = defineEmits<{ (e: 'update:modelValue', v: string): void }>();

const open = ref(false);
const query = ref(props.modelValue);
const root = ref<HTMLElement>();

const filtered = computed(() => {
  const q = query.value.trim();
  if (!q) return props.options.slice(0, 50);
  return props.options.filter((o) => o.includes(q)).slice(0, 50);
});

function select(o: string) {
  query.value = o;
  emit('update:modelValue', o);
  open.value = false;
}

function onFocus() {
  open.value = true;
}

function onClickOutside(e: MouseEvent) {
  if (root.value && !root.value.contains(e.target as Node)) open.value = false;
}

onMounted(() => document.addEventListener('click', onClickOutside));
onBeforeUnmount(() => document.removeEventListener('click', onClickOutside));

function onInput() {
  emit('update:modelValue', query.value);
  open.value = true;
}
</script>

<template>
  <div ref="root" class="picker">
    <input
        v-model="query"
        :placeholder="placeholder"
        class="field"
        @focus="onFocus"
        @input="onInput"
    />
    <Transition name="pop">
      <div v-if="open && filtered.length > 0" class="dropdown">
        <button v-for="o in filtered" :key="o" class="option" type="button" @mousedown.prevent="select(o)">
          {{ o }}
        </button>
      </div>
    </Transition>
  </div>
</template>

<style scoped>
.picker {
  position: relative;
}

.dropdown {
  position: absolute;
  top: calc(100% + 4px);
  left: 0;
  right: 0;
  max-height: 220px;
  overflow-y: auto;
  background: #fff;
  border-radius: 12px;
  box-shadow: 0 8px 28px rgba(0, 0, 0, 0.14);
  z-index: 50;
  padding: 6px;
}

.option {
  display: block;
  width: 100%;
  text-align: left;
  padding: 10px 12px;
  border-radius: 8px;
  font-size: 16px;
}

.option:hover {
  background: var(--gray-6);
}

.pop-enter-active, .pop-leave-active {
  transition: opacity 160ms ease, transform 160ms var(--spring);
}

.pop-enter-from, .pop-leave-to {
  opacity: 0;
  transform: scale(0.98) translateY(-4px);
  transform-origin: top;
}
</style>
