<template>
  <div
    ref="rootRef"
    class="bo-dropdown"
    :class="`bo-dropdown--align-${align}`"
    :data-placement="verticalPlacement"
    @keydown.escape.prevent.stop="close"
  >
    <button
      ref="triggerRef"
      type="button"
      class="btn btn--secondary bo-dropdown-trigger"
      :class="[buttonClass, { 'btn--icon': effectiveIsIconOnly }]"
      :disabled="disabled"
      :aria-expanded="isOpen"
      :aria-controls="menuId"
      :aria-label="triggerAriaLabel"
      :title="label"
      :aria-haspopup="popup"
      @click="toggleOpen"
    >
      <slot name="icon">
        <component v-if="icon" :is="icon" :size="iconSize" aria-hidden="true" />
      </slot>
      <slot name="trigger">
        <span v-if="triggerText">{{ triggerText }}</span>
      </slot>
      <ChevronDown v-if="showChevron && !effectiveIsIconOnly" class="bo-dropdown-chevron" :size="14" aria-hidden="true" />
    </button>
    <Teleport v-if="teleport" to="body">
      <div
        v-if="isOpen"
        ref="panelRef"
        :id="menuId"
        class="bo-dropdown-panel"
        :role="panelRole"
        :aria-label="label"
        :style="panelStyle"
        @keydown.escape.prevent.stop="close"
      >
        <div class="bo-dropdown-content">
          <slot :close="close" :open="isOpen" />
        </div>
      </div>
    </Teleport>
    <div
      v-else-if="isOpen"
      ref="panelRef"
      :id="menuId"
      class="bo-dropdown-panel"
      :role="panelRole"
      :aria-label="label"
      :style="panelStyle"
    >
      <div class="bo-dropdown-content">
        <slot :close="close" :open="isOpen" />
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ChevronDown } from '@lucide/vue';
import { computed, nextTick, onBeforeUnmount, onMounted, ref, useSlots, watch } from 'vue';
import type { Component } from 'vue';
import { useClickOutside } from '../composables/useClickOutside';

const props = withDefaults(defineProps<{
  label: string;
  triggerLabel?: string;
  text?: string | null;
  icon?: Component | null;
  iconSize?: number;
  align?: 'left' | 'right' | 'center';
  iconOnly?: boolean;
  showChevron?: boolean;
  disabled?: boolean;
  buttonClass?: string | string[] | Record<string, boolean> | null;
  panelRole?: string;
  popup?: boolean | 'menu' | 'dialog';
  teleport?: boolean;
}>(), {
  align: 'left',
  iconOnly: false,
  showChevron: false,
  disabled: false,
  text: null,
  icon: null,
  iconSize: 18,
  buttonClass: null,
  panelRole: 'menu',
  popup: 'menu',
  teleport: true
});
const slots = useSlots();

const rootRef = ref<HTMLElement | null>(null);
const triggerRef = ref<HTMLElement | null>(null);
const panelRef = ref<HTMLElement | null>(null);
const isOpen = ref(false);
const verticalPlacement = ref<'top' | 'bottom'>('bottom');
const panelTop = ref(0);
const panelLeft = ref(0);
const panelMaxHeightPx = ref<number | null>(null);
const menuId = `bo-dropdown-${Math.random().toString(36).slice(2, 10)}`;
const triggerText = computed(() => {
  if (props.text !== null) {
    return props.text;
  }

  return props.iconOnly ? null : props.label;
});
const isIconOnly = computed(() => props.iconOnly || !triggerText.value);
const hasCustomTrigger = computed(() => slots.trigger !== undefined);
const effectiveIsIconOnly = computed(() => isIconOnly.value && !hasCustomTrigger.value);
const triggerAriaLabel = computed(() => props.triggerLabel ?? (effectiveIsIconOnly.value ? props.label : undefined));
const panelStyle = computed(() => ({
  top: `${panelTop.value}px`,
  left: `${panelLeft.value}px`,
  '--bo-dropdown-max-height': panelMaxHeightPx.value === null ? undefined : `${panelMaxHeightPx.value}px`
}));

function setOpen(next: boolean) {
  if (props.disabled && next) {
    return;
  }

  isOpen.value = next;
}

function toggleOpen() {
  setOpen(!isOpen.value);
}

function close() {
  setOpen(false);
}

function focusTrigger() {
  triggerRef.value?.focus({ preventScroll: true });
}

defineExpose({ focusTrigger });

function resetPlacementState() {
  verticalPlacement.value = 'bottom';
  panelTop.value = 0;
  panelLeft.value = 0;
  panelMaxHeightPx.value = null;
}

function updatePlacement() {
  const trigger = triggerRef.value;
  const panel = panelRef.value;
  if (!trigger || !panel) {
    return;
  }

  const viewportPadding = 12;
  const gap = 6;
  const triggerRect = trigger.getBoundingClientRect();
  const panelRect = panel.getBoundingClientRect();
  const viewport = window.visualViewport;
  const viewportLeft = viewport?.offsetLeft ?? 0;
  const viewportTop = viewport?.offsetTop ?? 0;
  const viewportRight = viewportLeft + (viewport?.width ?? window.innerWidth);
  const viewportBottom = viewportTop + (viewport?.height ?? window.innerHeight);

  const minTop = viewportTop + viewportPadding;
  const maxBottom = viewportBottom - viewportPadding;
  const belowTop = Math.max(triggerRect.bottom + gap, minTop);
  const aboveBottom = Math.min(triggerRect.top - gap, maxBottom);
  const spaceBelow = Math.max(0, maxBottom - belowTop);
  const spaceAbove = Math.max(0, aboveBottom - minTop);
  const contentHeight = Math.max(panelRect.height, panel.scrollHeight + panel.offsetHeight - panel.clientHeight);
  const fitsBelow = contentHeight <= spaceBelow;
  const fitsAbove = contentHeight <= spaceAbove;
  const shouldOpenUp = !fitsBelow && (fitsAbove || spaceAbove > spaceBelow);
  verticalPlacement.value = shouldOpenUp ? 'top' : 'bottom';

  const availablePanelHeight = Math.max(1, Math.floor(shouldOpenUp ? spaceAbove : spaceBelow));
  panelMaxHeightPx.value = availablePanelHeight;

  const panelWidth = panelRect.width;
  const panelHeight = Math.min(contentHeight, availablePanelHeight);

  let nextLeft = triggerRect.left;
  if (props.align === 'right') {
    nextLeft = triggerRect.right - panelWidth;
  }
  if (props.align === 'center') {
    nextLeft = triggerRect.left + ((triggerRect.width - panelWidth) / 2);
  }

  const minLeft = viewportLeft + viewportPadding;
  const maxLeft = viewportRight - viewportPadding - panelWidth;
  panelLeft.value = Math.round(Math.min(Math.max(nextLeft, minLeft), Math.max(minLeft, maxLeft)));

  panelTop.value = Math.round(
    shouldOpenUp
      ? aboveBottom - panelHeight
      : belowTop
  );
}

watch(isOpen, async open => {
  if (!open) {
    resetPlacementState();
    return;
  }

  await nextTick();
  updatePlacement();
});

useClickOutside(
  () => [rootRef.value, panelRef.value].filter((element): element is HTMLElement => element !== null),
  close,
  () => isOpen.value
);

watch(
  () => props.disabled,
  nextDisabled => {
    if (nextDisabled) {
      isOpen.value = false;
    }
  }
);

onMounted(() => {
  window.addEventListener('resize', updatePlacement);
  window.addEventListener('scroll', updatePlacement, true);
  window.visualViewport?.addEventListener('resize', updatePlacement);
  window.visualViewport?.addEventListener('scroll', updatePlacement);
});

onBeforeUnmount(() => {
  window.removeEventListener('resize', updatePlacement);
  window.removeEventListener('scroll', updatePlacement, true);
  window.visualViewport?.removeEventListener('resize', updatePlacement);
  window.visualViewport?.removeEventListener('scroll', updatePlacement);
});
</script>

<style scoped>
.bo-dropdown {
  position: relative;
  display: inline-flex;
  align-items: center;
  vertical-align: middle;
}

.bo-dropdown-trigger {
  user-select: none;
  gap: 0.4rem;
}

.bo-dropdown-chevron {
  flex: 0 0 auto;
  margin-left: auto;
}

.bo-dropdown-panel {
  position: fixed;
  min-width: 11rem;
  max-width: calc(100vw - 1.5rem);
  max-height: var(--bo-dropdown-max-height, min(56vh, 22rem));
  overflow: auto;
  background: var(--bo-surface-base);
  border: 1px solid var(--bo-border-default);
  border-radius: 8px;
  padding: 0.35rem;
  box-shadow: var(--bo-shadow-pop);
  z-index: 10;
}

.bo-dropdown-content {
  display: grid;
  gap: 0.1rem;
}

:deep(.bo-dropdown-item) {
  width: 100%;
  text-align: left;
  white-space: nowrap;
  text-decoration: none;
  color: var(--bo-dropdown-item-ink, var(--bo-ink-default));
  border-radius: 6px;
  padding: 0.45rem 0.55rem;
  border: 1px solid transparent;
  background: var(--bo-surface-base);
  font: inherit;
  cursor: pointer;
}

:deep(.bo-dropdown-item:hover),
:deep(.bo-dropdown-item:focus-visible) {
  background: var(--bo-surface-energy);
  color: var(--bo-dropdown-item-hover-ink, var(--bo-colour-energy));
}

:deep(.bo-dropdown-item:disabled) {
  opacity: 0.6;
  cursor: not-allowed;
}

:deep(.bo-dropdown-divider) {
  height: 1px;
  background: var(--bo-border-soft);
  margin: 0.2rem 0.15rem;
}

:deep(.bo-dropdown-item:has(.bo-dropdown-item-meta)) {
  display: flex;
  align-items: center;
  gap: 0.6rem;
}

:deep(.bo-dropdown-item .bo-dropdown-item-main) {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

:deep(.bo-dropdown-item .bo-dropdown-item-meta) {
  margin-left: auto;
  flex: 0 0 auto;
}
</style>
