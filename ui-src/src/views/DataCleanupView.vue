<script setup>
import { defineAsyncComponent, watch, onMounted } from 'vue';
import UniversalCleanupPanel from '../components/UniversalCleanupPanel.vue';
import { store, switchTab } from '../stores/appStore';
import BreezeIcon from '../components/BreezeIcon.vue';
import { useViewPref } from '../utils/viewPrefs';

const SteamParityModal = defineAsyncComponent(() => import('../components/SteamParityModal.vue'));
const DlcIntegrityModal = defineAsyncComponent(() => import('../components/DlcIntegrityModal.vue'));
const SystemSoftwareUpdaterPanel = defineAsyncComponent(() => import('../components/SystemSoftwareUpdaterPanel.vue'));

const section = useViewPref('cleanupHub', 'section', 'cleanup'); // cleanup | apps | updates | storage | depots

function consumePendingNav(nav) {
  if (!nav) return;
  if (nav.tab && nav.tab !== 'tab-cleanup') return;
  if (nav.subTab && ['cleanup', 'apps', 'updates', 'storage', 'depots'].includes(nav.subTab)) {
    section.value = nav.subTab;
  }
  if (nav.gameId) {
    store.dlcModalGameId = nav.gameId;
    store.dlcModalTab = 'depots';
    if (store.dlcModal) store.dlcModal.prefillGameId = nav.gameId;
  }
  store.pendingNav = null;
}

onMounted(() => {
  if (store.pendingNav) consumePendingNav(store.pendingNav);
});

watch(() => store.pendingNav, (nav) => {
  if (nav) consumePendingNav(nav);
}, { deep: true, immediate: true });
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Storage Manager, Cross-Drive Mover &amp; Data Cleanup</h1>
        <p class="section-desc">
          One unified disk &amp; drive cockpit: per-drive space breakdown, 1-click byte-verified cross-drive game relocation, Steam depot analyzer, and Recycle-Bin-safe duplicate &amp; leftover cleanup.
        </p>
      </div>
      <div class="btn-row">
        <button class="btn btn-sm btn-amber" :class="section === 'cleanup' ? 'tab-active' : 'tab-idle'" @click="section = 'cleanup'">
          <BreezeIcon name="layers" :size="13" /> Duplicates &amp; Data Cleanup
        </button>
        <button class="btn btn-sm btn-rose" :class="section === 'apps' ? 'tab-active' : 'tab-idle'" @click="section = 'apps'">
          <BreezeIcon name="trash" :size="13" /> Bloatware, Harmful &amp; Unused Apps
        </button>
        <button class="btn btn-sm btn-purple" :class="section === 'updates' ? 'tab-active' : 'tab-idle'" @click="section = 'updates'">
          <BreezeIcon name="download" :size="13" /> All-PC App Updater (winget)
        </button>
        <button class="btn btn-sm btn-emerald" :class="section === 'storage' ? 'tab-active' : 'tab-idle'" @click="section = 'storage'">
          <BreezeIcon name="database" :size="13" /> Multi-Drive Manager &amp; Game Mover
        </button>
        <button class="btn btn-sm btn-cyan" :class="section === 'depots' ? 'tab-active' : 'tab-idle'" @click="section = 'depots'">
          Steam Depot Disk Analyzer
        </button>
        <button class="btn btn-sm btn-indigo" @click="switchTab('tab-downloads')">Downloads Queue</button>
      </div>
    </div>

    <UniversalCleanupPanel v-if="section === 'cleanup' || section === 'apps'" :focus-mode="section === 'apps' ? 'apps' : 'all'" />
    <SystemSoftwareUpdaterPanel v-else-if="section === 'updates'" />
    <SteamParityModal v-else-if="section === 'storage'" :embedded="true" :allowed-tabs="['storage']" default-tab="storage" />
    <DlcIntegrityModal v-else :embedded="true" :allowed-tabs="['depots']" default-tab="depots" />
  </section>
</template>
