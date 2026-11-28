<template>
  <section class="support-view">
    <header class="support-header">
      <h2>Support</h2>
      <button type="button" class="btn btn--secondary" :disabled="loading" @click="load">
        Refresh
      </button>
    </header>

    <LoadingIndicator v-if="loading" label="Loading support information..." />
    <template v-else>
      <section class="panel panel-stack panel-stack--cozy" aria-labelledby="support-boardoil-title">
        <h3 id="support-boardoil-title">BoardOil</h3>
        <BuildSummary :backend-build-info="buildInfo" :error-message="buildError" />
      </section>

      <p v-if="databaseError" class="error" role="alert">{{ databaseError }}</p>
      <section v-else-if="info" class="panel panel-stack panel-stack--cozy" aria-labelledby="support-database-title">
        <h3 id="support-database-title">Database</h3>
        <dl class="support-facts">
          <dt>Provider</dt><dd>{{ info.database.provider }}</dd>
          <dt>Version</dt><dd>{{ info.database.version }}</dd>
          <dt>Journal mode</dt><dd>{{ info.database.journalMode.toUpperCase() }}</dd>
          <dt>Allocated size</dt><dd>{{ info.database.sizeBytes.toLocaleString() }} bytes</dd>
        </dl>
      </section>
    </template>
  </section>
</template>

<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { getSupportInfo } from '../../shared/api/supportApi';
import { getBackendBuildInfo, type BuildInfo } from '../../shared/api/versionApi';
import type { SupportInfo } from '../../shared/types/supportTypes';
import BuildSummary from '../../shared/components/BuildSummary.vue';
import LoadingIndicator from '../../shared/components/LoadingIndicator.vue';

const info = ref<SupportInfo | null>(null);
const buildInfo = ref<BuildInfo | null>(null);
const loading = ref(true);
const databaseError = ref('');
const buildError = ref('');

async function load() {
  loading.value = true;
  databaseError.value = '';
  buildError.value = '';
  try {
    const [supportResult, buildResult] = await Promise.all([getSupportInfo(), getBackendBuildInfo()]);
    if (supportResult.ok) {
      info.value = supportResult.data;
    } else {
      databaseError.value = supportResult.error.message;
    }

    if (buildResult.ok) {
      buildInfo.value = buildResult.data;
    } else {
      buildInfo.value = null;
      buildError.value = buildResult.error.message;
    }
  } finally {
    loading.value = false;
  }
}

onMounted(load);
</script>

<style scoped>
.support-view { display: flex; flex-direction: column; gap: 1rem; }
.support-header { display: flex; justify-content: space-between; align-items: center; gap: 1rem; }
.support-facts { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: 0.75rem 2rem; margin: 0; }
.support-facts dt { color: var(--bo-ink-muted); }
.support-facts dd { margin: 0; overflow-wrap: anywhere; }
</style>
