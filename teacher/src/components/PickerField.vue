<script lang="ts" setup>
import {computed, ref} from 'vue';
import {ComboboxRoot, ComboboxAnchor, ComboboxInput, ComboboxTrigger, ComboboxPortal,
  ComboboxContent, ComboboxViewport, ComboboxItem} from 'reka-ui';
import {Check, ChevronDown} from '@lucide/vue';

const props = defineProps<{modelValue: string; options: string[]; placeholder?: string; id?: string}>();
const emit = defineEmits<{ (e: 'update:modelValue', value: string): void }>();
const filter = ref('');
const matches = computed(() => props.options.filter(value => value.includes(filter.value.trim())).slice(0, 50));

function type(value: string) {
  filter.value = value;
  emit('update:modelValue', value);
}
</script>

<template>
  <ComboboxRoot
    class="picker"
    open-on-focus
    open-on-click
    ignore-filter
    :reset-search-term-on-blur="false"
    :reset-search-term-on-select="false"
    @update:open="
      (open) => {
        if (!open) filter = '';
      }
    "
    @update:model-value="
      (value) => {
        if (typeof value === 'string') emit('update:modelValue', value);
      }
    ">
    <ComboboxAnchor class="anchor">
      <ComboboxInput
        :id="id"
        :model-value="modelValue"
        :placeholder="placeholder"
        :aria-label="placeholder"
        autocomplete="off"
        class="field"
        @update:model-value="type" />
      <ComboboxTrigger v-if="options.length" class="picker-toggle" :aria-label="'展开' + placeholder">
        <ChevronDown :size="17" />
      </ComboboxTrigger>
    </ComboboxAnchor>
    <ComboboxPortal>
      <ComboboxContent
        v-if="matches.length"
        class="picker-menu"
        align="start"
        position="popper"
        :side-offset="6"
        :collision-padding="12">
        <ComboboxViewport>
          <ComboboxItem v-for="value in matches" :key="value" :value="value" class="picker-option">
            {{ value }}
            <Check v-if="value === modelValue" :size="17" />
          </ComboboxItem>
        </ComboboxViewport>
      </ComboboxContent>
    </ComboboxPortal>
  </ComboboxRoot>
</template>

<style scoped>
.picker {
  min-width: 0;
}
.anchor {
  display: flex;
  align-items: center;
  position: relative;
}
.field {
  padding-right: 2.6rem;
}
.picker-toggle {
  position: absolute;
  right: 0;
  width: 42px;
  height: 100%;
  color: var(--text-secondary);
}
</style>
