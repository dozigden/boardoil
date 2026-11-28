<template>
  <section class="build-summary" aria-label="Build summary">
    <p class="build-summary-line">
      <template v-for="(item, index) in summaryItems" :key="item.label">
        <span :class="['build-summary-item', { 'build-summary-item--mismatch': buildMetadataInSync === false }]">
          <strong>{{ item.label }}</strong>
          <span>{{ formatBuildInfo(item.buildInfo) }}</span>
        </span>
        <span v-if="index < summaryItems.length - 1" class="build-summary-separator" aria-hidden="true">|</span>
      </template>
    </p>
    <p class="build-summary-format">version (channel/build) commit</p>
    <p v-if="loading" class="build-summary-status">Loading backend metadata...</p>
    <p v-else-if="errorMessage" class="build-summary-status build-summary-status--error" role="alert">{{ errorMessage }}</p>
  </section>
</template>

<script setup lang="ts">
import { computed } from 'vue';
import { getFrontendBuildInfo, type BuildInfo } from '../api/versionApi';
import { areBuildMetadataInSync, formatBuildInfo, getBuildSummaryItems } from './buildSummaryMetadata';

const props = defineProps<{
  backendBuildInfo: BuildInfo | null;
  loading?: boolean;
  errorMessage?: string | null;
}>();

const frontendBuildInfo = getFrontendBuildInfo();
const buildMetadataInSync = computed(() => areBuildMetadataInSync(frontendBuildInfo, props.backendBuildInfo));
const summaryItems = computed(() => getBuildSummaryItems(frontendBuildInfo, props.backendBuildInfo, buildMetadataInSync.value));
</script>

<style scoped>
.build-summary {
  --build-summary-label-width: 5.5rem;
  --build-summary-col-gap: 0.5rem;
  display: grid;
  gap: 0.25rem;
}

.build-summary-line {
  margin: 0;
  display: flex;
  align-items: baseline;
  flex-wrap: wrap;
  gap: 0.4rem;
  color: var(--bo-ink-default);
}

.build-summary-item {
  display: inline-grid;
  grid-template-columns: var(--build-summary-label-width) minmax(0, auto);
  column-gap: var(--build-summary-col-gap);
  align-items: baseline;
  overflow-wrap: anywhere;
}

.build-summary-item strong {
  color: var(--bo-ink-strong);
}

.build-summary-item--mismatch,
.build-summary-item--mismatch strong {
  color: var(--bo-colour-danger-ink);
}

.build-summary-separator {
  color: var(--bo-ink-muted);
  margin: 0 0.1rem 0 0.2rem;
}

.build-summary-status {
  margin: 0;
  color: var(--bo-ink-default);
}

.build-summary-status--error {
  color: var(--bo-colour-danger-ink);
}

.build-summary-format {
  margin: 0;
  padding-inline-start: calc(var(--build-summary-label-width) + var(--build-summary-col-gap));
  color: var(--bo-ink-muted);
  font-size: 0.82rem;
  text-transform: none;
}
</style>
