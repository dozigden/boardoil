<template>
  <FixedChromeDialog
    :open="state.open"
    :title="state.title"
    class="confirm-dialog"
    close-label="Cancel confirmation"
    @close="cancel"
    @submit="accept"
  >
    <p class="confirm-dialog-message">{{ state.message }}</p>
    <template #actions>
      <section class="fixed-chrome-dialog-actions fixed-chrome-dialog-actions--end">
        <button type="button" class="btn btn--secondary" @click="cancel">{{ state.cancelLabel }}</button>
        <button type="submit" class="btn" :class="{ 'btn--danger': state.danger }">{{ state.confirmLabel }}</button>
      </section>
    </template>
  </FixedChromeDialog>
</template>

<script setup lang="ts">
import FixedChromeDialog from './FixedChromeDialog.vue';
import { useConfirmDialogState } from '../composables/useConfirm';

const { state, accept, cancel } = useConfirmDialogState();
</script>

<style scoped>
.confirm-dialog-message {
  margin: 0 0 0.8rem;
  white-space: pre-line;
}

@media (max-width: 720px) {
  .fixed-chrome-dialog.confirm-dialog {
    width: min(24rem, calc(100vw - 2rem));
    height: fit-content;
    max-height: calc(100vh - 2rem);
    max-height: calc(100dvh - 2rem);
    margin: auto;
    border-radius: 14px;
  }

  .confirm-dialog :deep(.fixed-chrome-dialog__surface) {
    height: auto;
    max-height: inherit;
    border-radius: inherit;
  }

  .confirm-dialog :deep(.fixed-chrome-dialog__header) {
    padding-inline-end: 1rem;
  }

  .confirm-dialog :deep(.fixed-chrome-dialog__close) {
    display: none;
  }

  .confirm-dialog .confirm-dialog-message {
    margin-bottom: 0;
  }

  .confirm-dialog .fixed-chrome-dialog-actions > .btn {
    min-height: 2.75rem;
  }
}
</style>
