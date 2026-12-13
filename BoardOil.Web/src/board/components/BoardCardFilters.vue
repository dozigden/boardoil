<template>
  <header :class="[rootClasses, { 'board-filters--mobile-toolbar': mobileToolbar }]">
    <div v-if="!mobileToolbar || !selectionMode" class="board-main-controls">
      <div class="board-search-pane">
        <label class="board-search-field">
          <input
            ref="searchInput"
            :value="searchText"
            type="search"
            aria-label="Search cards"
            placeholder="Search"
            maxlength="200"
            @input="emit('update:searchText', ($event.target as HTMLInputElement).value)"
          />
        </label>
        <button
          v-if="mobileToolbar && searchText"
          type="button"
          class="btn btn--secondary board-mobile-search-clear"
          aria-label="Clear search"
          @click="clearSearch"
        >
          <X :size="16" aria-hidden="true" />
        </button>
      </div>

      <div class="board-controls-pane">
        <BoardCardFilterPicker
          v-if="availableTagNames.length > 0 || availableSlicks.length > 0 || availableCardTypes.length > 0"
          :available-tag-names="availableTagNames"
          :available-slicks="availableSlicks"
          :available-card-types="availableCardTypes"
          :tag-filter-states="tagFilterStates"
          :slick-filter-states="slickFilterStates"
          :card-type-filter-states="cardTypeFilterStates"
          :has-active-filters="hasActiveOptionFilters"
          :icon-only="mobileToolbar"
          :open="pickerOpen"
          @update:tag-filter-states="emit('update:tagFilterStates', $event)"
          @update:slick-filter-states="emit('update:slickFilterStates', $event)"
          @update:card-type-filter-states="emit('update:cardTypeFilterStates', $event)"
          @update:open="emit('update:pickerOpen', $event)"
        >
          <template v-if="mobileToolbar" #actions>
            <div class="board-mobile-filter-actions">
              <button
                type="button"
                class="btn btn--secondary"
                :disabled="!hasActiveOptionFilters"
                @click="emit('clearOptionFilters')"
              >
                Reset filters
              </button>
            </div>
          </template>
        </BoardCardFilterPicker>

        <div v-if="!mobileToolbar" class="board-filters-summary">
          <button
            type="button"
            class="btn btn--secondary board-clear-filters"
            aria-label="Clear card filters"
            title="Clear filters"
            :disabled="!hasActiveFilters"
            @click="emit('clear')"
          >
            <X :size="16" aria-hidden="true" />
            <span class="board-clear-filters-label">Clear</span>
          </button>
        </div>
      </div>
    </div>

    <div
      v-if="mobileToolbar"
      class="board-mobile-actions"
      :class="{ 'board-mobile-actions--selecting': selectionMode }"
    >
      <template v-if="selectionMode">
        <BoDropdown
          label="Selection actions"
          text="Actions"
          show-chevron
          button-class="board-mobile-control btn--mobile-inset"
          :disabled="disableSelectionMenuAction"
        >
          <template #default="{ close }">
            <BoDropdownItem :icon="Pencil" :disabled="disableBulkEditAction" @click="openBulkEditFromMenu(close)">
              Edit selected
            </BoDropdownItem>
            <BoDropdownItem :icon="Archive" :disabled="disableArchiveAction" @click="openArchiveFromMenu(close)">
              Archive selected
            </BoDropdownItem>
            <BoDropdownItem :icon="ArrowRightLeft" @click="openInvertSelectionFromMenu(close)">
              Invert selection
            </BoDropdownItem>
            <span class="bo-dropdown-divider" aria-hidden="true"></span>
            <BoDropdownItem :icon="Trash2" danger :disabled="selectedCount === 0" @click="openBulkDeleteFromMenu(close)">
              Delete selected
            </BoDropdownItem>
          </template>
        </BoDropdown>
        <output class="board-mobile-selection-count">{{ selectedCount }} selected</output>
      </template>
      <button
        type="button"
        class="btn btn--secondary btn--mobile-inset board-mobile-control"
        :title="selectionMode ? 'Done selecting cards' : 'Select cards'"
        @click="toggleMobileSelectionMode"
      >
        {{ selectionMode ? 'Done' : 'Select' }}
      </button>
      <button
        v-if="!selectionMode"
        type="button"
        class="btn btn--secondary btn--mobile-inset board-mobile-control"
        aria-label="View archived cards"
        :disabled="disableArchiveAction"
        @click="emit('openArchived')"
      >
        Archived
      </button>
    </div>

    <div v-else-if="showSelectionToggle" class="board-selection-pane">
      <div v-if="selectionMode" class="btn-group board-selection-edit-group">
        <button
          type="button"
          class="btn board-selection-edit-main"
          :class="{ 'btn--secondary': selectedCount === 0 }"
          :disabled="disableBulkEditAction"
          @click="emit('openBulkEdit')"
        >
          <Pencil :size="16" aria-hidden="true" />
          Edit
        </button>
        <BoDropdown
          label="More selected card actions"
          :icon="ChevronDown"
          :icon-size="14"
          icon-only
          align="right"
          button-class="board-selection-edit-caret"
          :disabled="disableSelectionMenuAction"
        >
          <template #default="{ close }">
            <BoDropdownItem :icon="ArrowRightLeft" @click="openInvertSelectionFromMenu(close)">
              Invert selection
            </BoDropdownItem>
            <span class="bo-dropdown-divider" aria-hidden="true"></span>
            <BoDropdownItem :icon="Trash2" danger :disabled="selectedCount === 0" @click="openBulkDeleteFromMenu(close)">
              Delete selected
            </BoDropdownItem>
          </template>
        </BoDropdown>
      </div>
      <label
        class="board-selection-toggle"
        :title="selectionMode ? 'Done selecting cards' : 'Select cards'"
      >
        <input
          type="checkbox"
          class="board-selection-toggle-input"
          :checked="selectionMode"
          aria-label="Toggle card selection mode"
          @change="emit('toggleSelectionMode')"
        />
        <span class="board-selection-toggle-switch" aria-hidden="true" />
        <span class="board-selection-toggle-label">
          Select
        </span>
        <span v-if="selectionMode && selectedCount > 0" class="board-selection-toggle-count">
          {{ selectedCount }}
        </span>
      </label>
    </div>
  </header>
</template>

<script setup lang="ts">
import { Archive, ArrowRightLeft, ChevronDown, Pencil, Trash2, X } from '@lucide/vue';
import { computed, useTemplateRef } from 'vue';
import BoDropdown from '../../shared/components/BoDropdown.vue';
import BoDropdownItem from '../../shared/components/BoDropdownItem.vue';
import type { CardType, Slick } from '../../shared/types/boardTypes';
import type { TagFilterStateMap } from '../../shared/types/tagFilterTypes';
import BoardCardFilterPicker from './BoardCardFilterPicker.vue';

const props = withDefaults(defineProps<{
  searchText: string;
  availableTagNames: string[];
  availableSlicks?: Slick[];
  availableCardTypes?: CardType[];
  tagFilterStates: TagFilterStateMap;
  slickFilterStates?: TagFilterStateMap;
  cardTypeFilterStates?: TagFilterStateMap;
  pickerOpen: boolean;
  hasActiveFilters: boolean;
  selectionMode?: boolean;
  selectedCount?: number;
  disableBulkEditAction?: boolean;
  disableArchiveAction?: boolean;
  disableSelectionMenuAction?: boolean;
  mobileToolbar?: boolean;
  showSelectionToggle?: boolean;
  embedded?: boolean;
}>(), {
  selectionMode: false,
  selectedCount: 0,
  disableBulkEditAction: false,
  disableArchiveAction: false,
  disableSelectionMenuAction: false,
  mobileToolbar: false,
  showSelectionToggle: true,
  embedded: false,
  availableSlicks: () => [],
  availableCardTypes: () => [],
  slickFilterStates: () => ({}),
  cardTypeFilterStates: () => ({})
});

const emit = defineEmits<{
  'update:searchText': [value: string];
  'update:tagFilterStates': [value: TagFilterStateMap];
  'update:slickFilterStates': [value: TagFilterStateMap];
  'update:cardTypeFilterStates': [value: TagFilterStateMap];
  'update:pickerOpen': [value: boolean];
  clear: [];
  clearOptionFilters: [];
  toggleSelectionMode: [];
  openArchived: [];
  openArchive: [];
  openBulkEdit: [];
  openBulkDelete: [];
  invertSelection: [];
}>();

const searchInput = useTemplateRef<HTMLInputElement>('searchInput');

function clearSearch() {
  emit('update:searchText', '');
  searchInput.value?.focus();
}

function toggleMobileSelectionMode() {
  emit('update:pickerOpen', false);
  emit('toggleSelectionMode');
}

function openBulkEditFromMenu(close: () => void) {
  close();
  emit('openBulkEdit');
}

function openArchiveFromMenu(close: () => void) {
  close();
  emit('openArchive');
}

function openBulkDeleteFromMenu(close: () => void) {
  close();
  emit('openBulkDelete');
}

function openInvertSelectionFromMenu(close: () => void) {
  close();
  emit('invertSelection');
}

const rootClasses = computed(() => (
  props.embedded
    ? ['board-filters', 'board-filters--embedded']
    : ['panel', 'panel--compact', 'board-filters']
));

const hasActiveOptionFilters = computed(() =>
  Object.keys(props.tagFilterStates).length > 0
  || Object.keys(props.slickFilterStates).length > 0
  || Object.keys(props.cardTypeFilterStates).length > 0
);
</script>

<style scoped>
.board-filters {
  --bo-board-filter-control-height: 2.3rem;
  margin-top: 0;
  width: 100%;
  display: flex;
  align-items: center;
  gap: 0.6rem;
}

.board-filters:not(.board-filters--embedded) {
  margin-inline: 1.5rem;
}

.board-filters--embedded {
  margin-inline: 0;
  padding: 0.45rem 0.6rem;
}

.board-main-controls {
  display: flex;
  align-items: center;
  gap: 0.6rem;
  min-width: 0;
  flex: 1 1 auto;
}

.board-search-pane {
  display: flex;
  align-items: center;
  width: min(100%, 22rem);
  flex: 0 1 22rem;
}

.board-search-field {
  flex: 0 1 auto;
  width: 100%;
  min-width: 0;
}

.board-controls-pane {
  display: flex;
  align-items: center;
  justify-content: flex-start;
  gap: 0.6rem;
  flex: 0 1 auto;
}

.board-filters-summary {
  display: flex;
  align-items: center;
  justify-content: flex-start;
  gap: 0.5rem;
  flex-wrap: wrap;
}

.board-clear-filters {
  min-height: var(--bo-board-filter-control-height);
  padding: 0 0.65rem;
}

.board-selection-toggle {
  min-height: var(--bo-board-filter-control-height);
  padding: 0 0.3rem;
  display: inline-flex;
  align-items: center;
  gap: 0.45rem;
  cursor: pointer;
  user-select: none;
}

.board-selection-toggle-input {
  position: absolute;
  width: 1px;
  height: 1px;
  opacity: 0;
  pointer-events: none;
}

.board-selection-toggle-switch {
  position: relative;
  width: 2.2rem;
  height: 1.25rem;
  border-radius: 999px;
  background: color-mix(in srgb, var(--bo-border-default) 85%, transparent);
  border: 1px solid var(--bo-border-default);
  transition: background-color 140ms ease, border-color 140ms ease;
}

.board-selection-toggle-switch::after {
  content: '';
  position: absolute;
  top: 1px;
  left: 1px;
  width: calc(1.25rem - 4px);
  height: calc(1.25rem - 4px);
  border-radius: 50%;
  background: var(--bo-surface-panel);
  box-shadow: 0 1px 2px color-mix(in srgb, var(--bo-mix-dark) 20%, transparent);
  transition: transform 140ms ease;
}

.board-selection-toggle-input:checked + .board-selection-toggle-switch {
  background: color-mix(in srgb, var(--bo-colour-brand) 84%, var(--bo-colour-brand-strong));
  border-color: var(--bo-colour-brand);
}

.board-selection-toggle-input:checked + .board-selection-toggle-switch::after {
  transform: translateX(0.95rem);
}

.board-selection-toggle:focus-within {
  outline: 2px solid var(--bo-focus-ring);
  outline-offset: 2px;
  border-radius: 10px;
}

.board-selection-toggle-input:checked ~ .board-selection-toggle-label {
  color: var(--bo-selection-accent);
}

.board-selection-toggle-label {
  font-size: 0.9rem;
  font-weight: 600;
  color: var(--bo-text-default, var(--bo-ink-default));
}

.board-selection-pane {
  margin-left: auto;
  flex: 0 0 auto;
  display: inline-flex;
  align-items: center;
  gap: 0.45rem;
}

.board-selection-edit-group {
  min-height: var(--bo-board-filter-control-height);
}

.board-selection-edit-main {
  min-height: var(--bo-board-filter-control-height);
  padding: 0 0.65rem;
}

:deep(.board-selection-edit-caret) {
  --bo-btn-bg: var(--bo-colour-brand);
  --bo-btn-border: var(--bo-colour-brand);
  --bo-btn-ink: var(--bo-ink-on-brand);
  --bo-btn-bg-hover: var(--bo-colour-brand-strong);
  --bo-btn-border-hover: var(--bo-colour-brand-strong);
  --bo-btn-ink-hover: var(--bo-ink-on-brand);
  min-height: var(--bo-board-filter-control-height);
  min-width: 2rem;
  padding: 0;
  line-height: 1;
}

.board-selection-toggle-count {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-width: 1.25rem;
  height: 1.25rem;
  padding: 0 0.34rem;
  border-radius: 999px;
  background: color-mix(in oklab, var(--bo-selection-accent) 18%, var(--bo-surface-panel));
  border: 1px solid color-mix(in oklab, var(--bo-selection-accent) 58%, var(--bo-border-default));
  color: var(--bo-selection-accent);
  font-size: 0.76rem;
  line-height: 1;
}

.board-search-field input {
  min-height: var(--bo-board-filter-control-height);
}

.board-filters--mobile-toolbar {
  --bo-board-filter-control-height: 2.75rem;
}

.board-filters--mobile-toolbar .board-search-pane {
  position: relative;
  min-width: 0;
}

.board-filters--mobile-toolbar .board-controls-pane {
  flex: 0 0 auto;
}

.board-filters--mobile-toolbar .board-search-field:has(+ .board-mobile-search-clear) input {
  padding-right: 2.75rem;
}

.board-filters--mobile-toolbar .board-search-field input::-webkit-search-cancel-button {
  display: none;
}

.board-mobile-search-clear {
  --bo-btn-bg: transparent;
  --bo-btn-border: transparent;
  position: absolute;
  inset-block: 0;
  right: 0;
  width: 2.75rem;
}

.board-mobile-actions {
  display: flex;
  align-items: center;
  gap: 0.35rem;
  flex: 0 0 auto;
}

.board-mobile-actions--selecting {
  display: grid;
  grid-template-columns: 1fr auto 1fr;
  flex: 1 1 auto;
}

.board-mobile-actions--selecting > .bo-dropdown {
  justify-self: start;
}

.board-mobile-actions--selecting > .board-mobile-control {
  justify-self: end;
}

.board-mobile-selection-count {
  color: var(--bo-selection-accent);
  font-weight: 600;
  text-align: center;
}

.board-mobile-control,
.board-mobile-actions :deep(.board-mobile-control) {
  min-height: var(--bo-board-filter-control-height);
  padding: 0 0.6rem;
  font-weight: 600;
  white-space: nowrap;
}

.board-mobile-filter-actions {
  position: sticky;
  top: 0;
  z-index: 1;
  display: flex;
  justify-content: flex-end;
  padding: 0.35rem;
  background: var(--bo-surface-base);
  border-bottom: 1px solid var(--bo-border-soft);
}

@media (max-width: 767px) {
  .board-filters:not(.board-filters--embedded) {
    margin-inline: 0;
    gap: 0.5rem;
    align-items: center;
    border-top: none;
    border-left: none;
    border-right: none;
    border-radius: 0 0 10px 10px;
    padding: 0.5rem 0.75rem;
  }

  .board-filters--embedded {
    padding: 0.1rem 0.4rem 0.12rem;
    gap: 0.35rem;
  }

  .board-main-controls {
    gap: 0.35rem;
  }

  .board-search-pane {
    width: 100%;
    flex-basis: auto;
  }

  .board-controls-pane {
    align-items: center;
    justify-content: flex-start;
    gap: 0.35rem;
    min-width: 0;
    flex-wrap: nowrap;
  }

  .board-filters-summary {
    flex: 0 0 auto;
  }

  .board-clear-filters {
    padding: 0 0.5rem;
  }

  .board-selection-pane {
    padding-left: 0.3rem;
  }

  .board-selection-toggle-label {
    display: none;
  }

}

@media (max-width: 360px) {
  .board-filters--mobile-toolbar,
  .board-filters--mobile-toolbar .board-main-controls,
  .board-mobile-actions {
    gap: 0.25rem;
  }

  .board-mobile-control,
  .board-mobile-actions :deep(.board-mobile-control) {
    padding-inline: 0.4rem;
    font-size: 0.875rem;
  }
}
</style>
