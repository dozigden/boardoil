<template>
  <FixedChromeDialog :open="open" title="About BoardOil" close-label="Close About" @close="emit('close')">
    <BuildSummary
      :backend-build-info="backendBuildInfo"
      :loading="loadingBackendBuildInfo"
      :error-message="backendBuildInfoLoadError"
    />

    <template #actions>
      <div class="fixed-chrome-dialog-actions fixed-chrome-dialog-actions--end">
        <button type="button" class="btn" @click="emit('close')">Close</button>
      </div>
    </template>
  </FixedChromeDialog>
</template>

<script setup lang="ts">
import { ref, watch } from 'vue';
import { getBackendBuildInfo, type BuildInfo } from '../../shared/api/versionApi';
import BuildSummary from '../../shared/components/BuildSummary.vue';
import FixedChromeDialog from '../../shared/components/FixedChromeDialog.vue';

const props = defineProps<{
  open: boolean;
}>();

const emit = defineEmits<{
  close: [];
}>();

const backendBuildInfo = ref<BuildInfo | null>(null);
const loadingBackendBuildInfo = ref(false);
const backendBuildInfoLoadError = ref<string | null>(null);

watch(
  () => props.open,
  async isOpen => {
    if (!isOpen || backendBuildInfo.value || loadingBackendBuildInfo.value) {
      return;
    }

    loadingBackendBuildInfo.value = true;
    backendBuildInfoLoadError.value = null;

    const result = await getBackendBuildInfo();
    if (result.ok) {
      backendBuildInfo.value = result.data;
    } else {
      backendBuildInfoLoadError.value = result.error.message;
    }

    loadingBackendBuildInfo.value = false;
  },
  { immediate: true }
);
</script>
