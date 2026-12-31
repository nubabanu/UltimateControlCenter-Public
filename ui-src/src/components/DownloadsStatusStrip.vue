<script setup>
import { computed } from 'vue';
import { store, switchTab, cancelAllDownloadsGlobal } from '../stores/appStore';
import { t } from '../composables/useI18n';
import BreezeIcon from './BreezeIcon.vue';

const status = computed(() => store.downloadsStatus);
const handlers = computed(() => status.value?.handlers || null);
const steamActive = computed(() => (status.value?.steam?.activeDownloads || []).length);
</script>

<template>
  <div class="dl-strip" @click="switchTab('tab-downloads')">
    <div class="dl-strip-badges">
      <span class="dl-strip-title">
        <BreezeIcon name="download" :size="13" />
        Downloads &amp; Client Status
      </span>
      <template v-if="handlers">
        <span class="badge" :class="handlers.magnet ? 'badge-emerald' : 'badge-amber'">
          Magnet: {{ handlers.magnet ? 'Ready' : 'Not Installed' }}
        </span>
        <span class="badge" :class="handlers.hydra ? 'badge-emerald' : ''">
          Hydra: {{ handlers.hydra ? 'Ready' : 'Optional' }}
        </span>
        <span class="badge" :class="steamActive > 0 ? 'badge-emerald' : ''">
          Steam: {{ steamActive }} active
        </span>
      </template>
      <span v-if="store.activeDownloadsCount > 0" class="badge badge-indigo">
        {{ store.activeDownloadsCount }} active
      </span>
    </div>
    <div class="btn-row" @click.stop>
      <button
        v-if="store.activeDownloadsCount > 0"
        type="button"
        class="btn btn-sm btn-rose"
        :disabled="store.cancelAllBusy"
        title="Cancel all active Music, Hydra, Direct HTTP &amp; Torrent downloads"
        @click.stop="cancelAllDownloadsGlobal()"
      >
        <BreezeIcon name="x" :size="11" /> {{ t('dl.cancelAll', 'Cancel All') }}
      </button>
      <button type="button" class="btn btn-sm btn-indigo" @click.stop="switchTab('tab-downloads')">
        Open Downloads &amp; Queue
      </button>
    </div>
  </div>
</template>

<style scoped>
.dl-strip {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  background: var(--surface-row);
  border: 1px solid var(--border);
  border-radius: 10px;
  padding: 7px 12px;
  margin-bottom: 12px;
  cursor: pointer;
}
.dl-strip:hover {
  border-color: var(--accent);
}
.dl-strip-badges {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
}
.dl-strip-title {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  font-size: 12px;
  font-weight: 700;
  color: var(--text-main);
  margin-right: 4px;
}
</style>
