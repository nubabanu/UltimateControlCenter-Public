<script setup>
import { ref, onMounted } from 'vue';
import { api, notify } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const emit = defineEmits(['check-app-updates']);

const checkingOutdated = ref(false);
const syncingFriendCloud = ref(false);
const state = ref(null);
const job = ref(null);

async function loadStatus(checkOutdated = false) {
  if (checkOutdated) checkingOutdated.value = true;
  try {
    const r = await api(`/api/devops/status${checkOutdated ? '?checkOutdated=1' : ''}`);
    if (r?.ok) {
      state.value = r;
      job.value = r.job;
    }
  } catch (err) {
    notify(`Update status unavailable: ${err?.message || err}`, true);
  } finally {
    checkingOutdated.value = false;
  }
}

async function syncFriendCloud() {
  syncingFriendCloud.value = true;
  try {
    const r = await api('/api/devops/sync-friend-cloud', {});
    notify(r?.message || 'Synced live Cloud Edge cascades & checked engine release!', !r?.ok);
    emit('check-app-updates');
    await loadStatus(false);
  } catch (err) {
    notify(`Cloud sync failed: ${err?.message || err}`, true);
  } finally {
    syncingFriendCloud.value = false;
  }
}

onMounted(() => loadStatus(false));
</script>

<template>
  <div class="card accent-purple" style="grid-column: 1 / -1;">
    <div class="card-title">
      <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
        <BreezeIcon name="cpu" :size="15" />
        <span>Updates and cloud sync</span>
        <span v-if="state?.runtimeStack" class="badge badge-emerald">
          {{ state.runtimeStack.displayVersion }} • {{ state.runtimeStack.dotnetRuntime }}
        </span>
        <span class="badge badge-cyan">
          Friend Portable Mode (Cloud &amp; Self-Updater Sync Ready)
        </span>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-emerald" :disabled="syncingFriendCloud || job?.running" @click="syncFriendCloud">
          <BreezeIcon name="globe" :size="12" /> {{ syncingFriendCloud ? 'Syncing Edge & Engine…' : '1-Click Sync Cloud Cascades & Check Engine Update' }}
        </button>
      </div>
    </div>


    <!-- UNIVERSAL RUNTIME & AI MODEL STACK SUMMARY (VISIBLE TO BOTH YOU & ALL FRIENDS) -->
    <div v-if="state?.runtimeStack" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:8px;margin-top:10px;">
      <div class="sub-box">
        <div style="font-size:10.8px;opacity:0.74;">Self-Contained .NET Engine</div>
        <strong style="font-size:12.5px;">{{ state.runtimeStack.dotnetRuntime }} ({{ state.runtimeStack.osArchitecture }})</strong>
      </div>
      <div class="sub-box">
        <div style="font-size:10.8px;opacity:0.74;">Active Local Semantic ONNX</div>
        <strong style="font-size:12.5px;">{{ state.runtimeStack.semanticModel || 'Trilingual BM25 Ready' }}</strong>
      </div>
      <div class="sub-box">
        <div style="font-size:10.8px;opacity:0.74;">Active Offline Voice STT</div>
        <strong style="font-size:12.5px;">{{ state.runtimeStack.whisperModel || 'Windows Speech Fallback' }}</strong>
      </div>
      <div class="sub-box">
        <div style="font-size:10.8px;opacity:0.74;">Cloud Edge Relay &amp; Hot-Config</div>
        <strong style="font-size:12.5px;">{{ state.runtimeStack.primaryRelay }} ({{ state.runtimeStack.hotConfigActive ? 'Live ✓' : 'Standby' }})</strong>
      </div>
    </div>

  </div>
</template>

<style scoped>
.sub-box { background: var(--surface-row); border: 1px solid var(--border-subtle); border-radius: 10px; padding: 9px 10px; }
</style>
