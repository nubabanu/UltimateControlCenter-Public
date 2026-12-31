<script setup>
import { ref, computed, onMounted, onUnmounted, watch, defineAsyncComponent } from 'vue';
import { store, api, notify, switchTab, loadCustomization, loadDashboard } from '../stores/appStore';
import { useViewPref } from '../utils/viewPrefs';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from '../components/BreezeIcon.vue';
import SystemSettingsOmnisearchBar from '../components/SystemSettingsOmnisearchBar.vue';
import ConfigDiffAndCheckpointsModal from '../components/ConfigDiffAndCheckpointsModal.vue';
import LiveConfigJsonInspectorDrawer from '../components/LiveConfigJsonInspectorDrawer.vue';

const GuidesSystemView = defineAsyncComponent(() => import('./GuidesSystemView.vue'));
const CustomizationStudioView = defineAsyncComponent(() => import('../components/CustomizationStudioView.vue'));
const MetadataManagerCard = defineAsyncComponent(() => import('../components/MetadataManagerCard.vue'));
const Wave5CloudPerksStudioPanel = defineAsyncComponent(() => import('../components/Wave5CloudPerksStudioPanel.vue'));
const Wave7PortabilityStudioPanel = defineAsyncComponent(() => import('../components/Wave7PortabilityStudioPanel.vue'));
const SystemSoftwareUpdaterPanel = defineAsyncComponent(() => import('../components/SystemSoftwareUpdaterPanel.vue'));

const section = useViewPref('setupHub', 'section', 'companions'); // companions | connections | portability
const overview = ref(null);
const loadingOverview = ref(false);
const verifyCompBusy = ref(false);
const syncHdrBusy = ref(false);
const syncApoBusy = ref(false);
const syncRtssBusy = ref(false);
const rtssCustomDraft = ref(230);
const showCompMatrix = ref(false);

const connReport = ref(null);
const testingConns = ref(false);
const resettingSec = ref('');

// Shared Modals (Checkpoints / Visual Diff / Live JSON Inspector)
const checkpointsModal = ref({
  open: false,
  mode: 'checkpoints',
  diffKind: 'friendpack',
  payloadText: '',
  checkpointId: ''
});
const jsonInspector = ref({ open: false, configId: 'pc-profile' });

const eqPill = computed(() => overview.value?.calibrationPills?.equalizerApo || null);
const hdrPill = computed(() => overview.value?.calibrationPills?.hdrPeakNits || null);
const rtssPill = computed(() => overview.value?.calibrationPills?.rtssVrr || null);
const compMatrix = computed(() => overview.value?.companionMatrix || null);

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-setup') return;
  if (nav.subTab && ['companions', 'connections', 'portability'].includes(nav.subTab)) {
    section.value = nav.subTab;
  }
  store.pendingNav = null;
}, { immediate: true });

async function loadOverview(refresh = false) {
  loadingOverview.value = true;
  try {
    const r = await api(`/api/system-control/overview${refresh ? '?refresh=1' : ''}`);
    if (r?.ok) {
      overview.value = r;
      if (r.calibrationPills?.rtssVrr?.customGlobalFps > 0) {
        rtssCustomDraft.value = r.calibrationPills.rtssVrr.customGlobalFps;
      }
    }
  } catch {}
  finally {
    loadingOverview.value = false;
  }
}

async function verifyAndRepairCompanions() {
  verifyCompBusy.value = true;
  try {
    notify('Verifying companion binaries, PE headers & auto-healing config hooks…');
    const r = await api('/api/system-control/companions/verify-repair', {});
    notify(r?.message || 'Verified companions!', !r?.ok);
    await loadOverview(true);
    showCompMatrix.value = true;
  } finally {
    verifyCompBusy.value = false;
  }
}

async function quickSyncHdrNits() {
  syncHdrBusy.value = true;
  try {
    const r = await api('/api/wave7/hdr/sync-all-engines', {});
    notify(r?.message || 'Synchronized HDR Peak-Nits across all engines!', !r?.ok);
    await loadOverview(false);
  } finally {
    syncHdrBusy.value = false;
  }
}

async function quickSyncEqualizerApo() {
  syncApoBusy.value = true;
  try {
    const r = await api('/api/wave7/eq-apo/bind-dual-mics', {});
    notify(r?.message || 'Synchronized Equalizer APO device chain!', !r?.ok);
    await loadOverview(false);
  } finally {
    syncApoBusy.value = false;
  }
}

async function quickSyncRtssVrr() {
  syncRtssBusy.value = true;
  try {
    if (rtssPill.value?.needsAdminRepair) {
      notify('Accept the Windows UAC prompt once to upgrade Set-RtssCaps.ps1 (Universal VRR + Uncap + PassiveWait=0)…');
    }
    const r = await api('/api/system-control/rtss-vrr/sync', {});
    notify(r?.message || 'Synchronized RTSS Display-Aware VRR caps!', !r?.ok);
    await loadOverview(false);
  } finally {
    syncRtssBusy.value = false;
  }
}

async function configureRtssPolicy(patch) {
  syncRtssBusy.value = true;
  try {
    const r = await api('/api/system-control/rtss-vrr/configure', patch);
    if (r?.ok && overview.value?.calibrationPills) {
      overview.value.calibrationPills.rtssVrr = r.pill;
      if (r.pill?.customGlobalFps > 0) rtssCustomDraft.value = r.pill.customGlobalFps;
    } else {
      await loadOverview(false);
    }
    notify(r?.message || 'Applied RTSS VRR policy live!', !r?.ok);
  } catch (err) {
    notify(`RTSS policy update failed: ${err?.message || err}`, true);
  } finally {
    syncRtssBusy.value = false;
  }
}

async function runTestAllConnections() {
  testingConns.value = true;
  try {
    const r = await api('/api/system-control/connections/test-all', {});
    if (r?.ok) {
      connReport.value = r;
      notify(r.summary || 'Connection health probe complete!');
    }
  } catch (err) {
    notify(`Connection test failed: ${err?.message || err}`, true);
  } finally {
    testingConns.value = false;
  }
}

async function resetSectionOnly(secId, label) {
  if (!(await askConfirm(`Reset ONLY '${label}' back to hardware-optimal defaults?\n\nAll other settings stay untouched, and an automatic Checkpoint will be saved first.`, `Reset ${label}`))) return;
  resettingSec.value = secId;
  try {
    const r = await api('/api/system-control/reset-section', { sectionId: secId });
    notify(r?.message || `Reset ${label} to optimal defaults!`, !r?.ok);
    await Promise.all([loadCustomization(), loadDashboard(true), loadOverview(false)]);
  } finally {
    resettingSec.value = '';
  }
}

function openDiffPreviewFor(kind, text) {
  checkpointsModal.value = {
    open: true,
    mode: 'diff',
    diffKind: kind,
    payloadText: text || '',
    checkpointId: ''
  };
}

function onLiveRefreshCompanions() {
  loadOverview(true);
}

onMounted(() => {
  loadOverview(false);
  window.addEventListener('ucc-refresh-companions', onLiveRefreshCompanions);
});

onUnmounted(() => {
  window.removeEventListener('ucc-refresh-companions', onLiveRefreshCompanions);
});
</script>

<template>
  <section class="view-pane">
    <SystemSettingsOmnisearchBar
      placeholder="Search Setup, Companions, Vault Paths, API Keys, Torznab/Prowlarr, Wave 5 Cloud, or Portability…"
      @open-checkpoints="checkpointsModal = { open: true, mode: 'checkpoints', diffKind: 'friendpack', payloadText: '', checkpointId: '' }"
      @open-json-inspector="jsonInspector = { open: true, configId: section === 'connections' ? 'wave5-cloud-perks' : (section === 'portability' ? 'wave7-portability-studio' : 'pc-profile') }"
    />

    <!-- CALIBRATION & QUICK-SYNC STATUS PILLS BAR -->
    <div class="calib-bar">
      <div class="calib-pill" :class="eqPill?.healthy ? 'ok' : 'warn'">
        <BreezeIcon name="headphones" :size="14" />
        <div style="min-width:0;flex:1;">
          <div style="font-weight:700;font-size:11.8px;">Per-Device Equalizer APO Calibration</div>
          <div style="font-size:11px;opacity:0.86;">{{ eqPill?.summary || 'Checking Equalizer APO endpoints…' }}</div>
        </div>
        <button v-if="eqPill?.installed" class="btn btn-sm btn-teal" :disabled="syncApoBusy" @click="quickSyncEqualizerApo">
          {{ syncApoBusy ? 'Syncing…' : 'Quick-Sync APO' }}
        </button>
      </div>

      <div class="calib-pill" :class="hdrPill?.healthy !== false ? 'ok' : 'warn'">
        <BreezeIcon name="monitor" :size="14" />
        <div style="min-width:0;flex:1;">
          <div style="font-weight:700;font-size:11.8px;">All-Engine HDR Peak-Nits Sync</div>
          <div style="font-size:11px;opacity:0.86;">{{ hdrPill?.summary || 'Checking Desk & TV HDR luminance targets…' }}</div>
        </div>
        <button class="btn btn-sm btn-gold" :disabled="syncHdrBusy" @click="quickSyncHdrNits">
          {{ syncHdrBusy ? 'Syncing…' : 'Sync Nits' }}
        </button>
      </div>

      <div v-if="rtssPill?.installed" class="calib-pill" :class="rtssPill?.healthy ? 'ok' : 'warn'" style="flex-wrap:wrap;">
        <BreezeIcon name="zap" :size="14" />
        <div style="min-width:180px;flex:1;">
          <div style="font-weight:700;font-size:11.8px;">RTSS Display-Aware VRR Frame Pacing</div>
          <div style="font-size:11px;opacity:0.86;">{{ rtssPill?.summary || 'Checking RTSS VRR limits…' }}</div>
        </div>
        <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
          <button
            class="btn btn-sm"
            :class="rtssPill?.enabled !== false ? 'btn-emerald' : 'btn-amber'"
            :disabled="syncRtssBusy"
            title="Toggle RTSS Auto-Sync ON or OFF (turning OFF uncaps RTSS live while keeping 60/120 physics-locked games safe)"
            @click="configureRtssPolicy({ enabled: rtssPill?.enabled === false })"
          >
            {{ rtssPill?.enabled !== false ? 'Auto-Sync: ON' : 'OFF (Uncapped)' }}
          </button>
          <select
            v-if="rtssPill?.enabled !== false"
            class="input"
            style="width:auto;min-width:155px;padding:3px 7px;font-size:11.2px;height:26px;"
            :value="rtssPill?.policyMode || 'auto_vrr'"
            :disabled="syncRtssBusy"
            @change="configureRtssPolicy({ policyMode: $event.target.value, customGlobalFps: rtssCustomDraft })"
          >
            <option value="auto_vrr">Auto VRR (~96% Hz • {{ rtssPill?.autoVrrTargetForDisplay || 230 }} FPS)</option>
            <option value="uncapped_safe">Uncapped (0 FPS • 60/120 Physics Safe)</option>
            <option value="uncapped_all">Full Uncap (0 FPS Everywhere)</option>
            <option value="custom_fps">Custom Global FPS…</option>
          </select>
          <template v-if="rtssPill?.enabled !== false && rtssPill?.policyMode === 'custom_fps'">
            <input
              v-model.number="rtssCustomDraft"
              type="number"
              min="30"
              max="1000"
              class="input"
              style="width:68px;padding:3px 6px;font-size:11.2px;height:26px;"
            />
            <button
              class="btn btn-sm btn-cyan"
              :disabled="syncRtssBusy"
              @click="configureRtssPolicy({ policyMode: 'custom_fps', customGlobalFps: rtssCustomDraft })"
            >
              Apply
            </button>
          </template>
          <button
            class="btn btn-sm"
            :class="rtssPill?.needsAdminRepair ? 'btn-amber' : 'btn-emerald'"
            :disabled="syncRtssBusy"
            @click="quickSyncRtssVrr"
          >
            {{ syncRtssBusy ? 'Syncing…' : (rtssPill?.needsAdminRepair ? 'Repair & Sync (UAC)' : 'Sync Now') }}
          </button>
        </div>
      </div>
    </div>

    <!-- FOCUSED SINGLE-LEVEL SUB-TABS -->
    <div class="hub-subnav" role="tablist" aria-label="Setup, Connections and Portability sections">
      <button class="btn btn-sm btn-emerald" :class="section === 'companions' ? 'tab-active' : 'tab-idle'" @click="section = 'companions'">
        <BreezeIcon name="download" :size="13" /> 1. Companions, Vault Paths &amp; Rig Profile
        <span v-if="compMatrix" class="hub-pill">{{ compMatrix.installedCount }}/{{ compMatrix.totalCount }}</span>
      </button>
      <button class="btn btn-sm btn-cyan" :class="section === 'connections' ? 'tab-active' : 'tab-idle'" @click="section = 'connections'">
        <BreezeIcon name="link" :size="13" /> 2. Connections, API Keys &amp; Cloud Vault
      </button>
      <button class="btn btn-sm btn-purple" :class="section === 'portability' ? 'tab-active' : 'tab-idle'" @click="section = 'portability'">
        <BreezeIcon name="folder" :size="13" /> 3. Portability, Backups &amp; Friend Sharing
        <span v-if="overview?.checkpointCount" class="hub-pill">{{ overview.checkpointCount }} ckpt</span>
      </button>
      <button
        class="btn btn-sm btn-gold"
        style="margin-left:auto;"
        title="Open Media Discovery (Archive.org, Lossless FLAC Radio &amp; Indie Feeds) now lives directly inside Downloads &amp; Media!"
        @click="switchTab('tab-downloads')"
      >
        <BreezeIcon name="globe" :size="13" /> Open Media &amp; FLAC Radio in Downloads &rarr;
      </button>
    </div>

    <!-- =================================================================== -->
    <!-- 1. COMPANIONS, VAULT PATHS & RIG PROFILE                            -->
    <!-- =================================================================== -->
    <div v-if="section === 'companions'">
      <!-- UPGRADED COMPANION DEPENDENCY & BINARY VERSION MATRIX CARD -->
      <div class="card accent-emerald cockpit-only" style="margin-bottom:14px;">
        <div class="card-title">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="check-circle" :size="15" />
            <span>Companion Dependency, Binary Size &amp; Version Matrix</span>
            <span v-if="compMatrix" class="badge badge-emerald">
              {{ compMatrix.healthyBinaryCount }}/{{ compMatrix.installedCount }} Binaries Verified ({{ compMatrix.totalInstalledBinariesMb }} MB)
            </span>
            <span v-if="compMatrix?.updateAvailableCount > 0" class="badge badge-amber">
              {{ compMatrix.updateAvailableCount }} Update(s) Available
            </span>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-emerald" :disabled="verifyCompBusy" @click="verifyAndRepairCompanions">
              <BreezeIcon name="sparkles" :size="12" /> {{ verifyCompBusy ? 'Verifying & Healing…' : '1-Click Verify / Repair All Companions' }}
            </button>
            <button class="btn btn-sm btn-cyan" @click="showCompMatrix = !showCompMatrix">
              <BreezeIcon name="list" :size="12" /> {{ showCompMatrix ? 'Hide Binary Table' : 'Inspect Binary Paths & Versions' }}
            </button>
          </div>
        </div>
        <div class="card-sub">
          Audits exact on-disk executable paths, PE file versions vs. upstream releases, binary disk footprint, and config integration health across all companion tools.
        </div>

        <div v-if="showCompMatrix && compMatrix?.items?.length" style="overflow-x:auto;margin-top:8px;max-height:310px;overflow-y:auto;">
          <table class="data-table">
            <thead>
              <tr>
                <th>Companion</th>
                <th>Category</th>
                <th>Binary Status</th>
                <th>Installed / Upstream</th>
                <th>Size</th>
                <th>Resolved Executable Path</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="c in compMatrix.items" :key="c.id">
                <td><strong>{{ c.name }}</strong></td>
                <td><span class="badge badge-indigo">{{ c.category }}</span></td>
                <td>
                  <span v-if="c.binaryVerified" class="badge badge-emerald">Verified ✓</span>
                  <span v-else-if="c.installed" class="badge badge-amber">Path Missing</span>
                  <span v-else class="badge badge-cyan">Not Installed</span>
                </td>
                <td>
                  <code>{{ c.installedVersion || (c.installed ? 'Detected' : '—') }}</code>
                  <span v-if="c.updateAvailable && c.availableVersion" class="badge badge-gold" style="margin-left:5px;">
                    &rarr; {{ c.availableVersion }}
                  </span>
                </td>
                <td>{{ c.binarySizeMb > 0 ? `${c.binarySizeMb} MB` : '—' }}</td>
                <td style="font-family:monospace;font-size:10.8px;color:var(--text-muted);max-width:340px;overflow:hidden;text-overflow:ellipsis;">
                  {{ c.exePath || 'Auto-resolved on install' }}
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <SystemSoftwareUpdaterPanel />

      <GuidesSystemView mode="setup" :hide-portability-panel="true" :hide-header="true" />
    </div>

    <!-- =================================================================== -->
    <!-- 2. CONNECTIONS, API KEYS & CLOUD VAULT                              -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'connections'">
      <!-- 1-CLICK TEST ALL CONNECTIONS HEALTH MATRIX -->
      <div class="card accent-cyan cockpit-only" style="margin-bottom:14px;">
        <div class="card-title">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="wifi" :size="15" />
            <span>Unified Connections &amp; API Keys Health Matrix</span>
            <span v-if="connReport" class="badge" :class="connReport.offlineCount === 0 ? 'badge-emerald' : 'badge-amber'">
              {{ connReport.healthyCount }}/{{ connReport.configuredCount }} Healthy ({{ connReport.totalMs }} ms)
            </span>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-emerald" :disabled="testingConns" @click="runTestAllConnections">
              <BreezeIcon name="zap" :size="12" /> {{ testingConns ? 'Probing All Endpoints…' : '1-Click Test All Connections' }}
            </button>
            <button
              class="btn btn-sm btn-amber"
              :disabled="resettingSec === 'connections_endpoints'"
              title="Reset ONLY local qBittorrent/Jellyfin/Subtitle/DoH endpoints to clean defaults (+Auto-Checkpoint)"
              @click="resetSectionOnly('connections_endpoints', 'Local Connection Endpoints')"
            >
              <BreezeIcon name="undo" :size="12" /> Reset Local Endpoints Only
            </button>
            <button
              class="btn btn-sm btn-amber"
              :disabled="resettingSec === 'wave5_cloud'"
              title="Reset ONLY Wave 5 Cloud AI/Voice/LiveKit settings to defaults (+Auto-Checkpoint)"
              @click="resetSectionOnly('wave5_cloud', 'Wave 5 Cloud Settings')"
            >
              <BreezeIcon name="undo" :size="12" /> Reset Cloud Cascade Only
            </button>
          </div>
        </div>
        <div class="card-sub">
          Simultaneously verifies qBittorrent, Jellyfin/Plex, Torznab/Prowlarr indexers, TMDB, SteamGridDB/IGDB, OpenSubtitles/SubDL, UCC Cloud Relay, Local AI, and Wave 5 Cloud AI/Voice/LiveKit keys with live round-trip latency badges.
        </div>

        <div v-if="connReport?.items?.length" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(275px,1fr));gap:8px;margin-top:8px;">
          <div
            v-for="it in connReport.items"
            :key="it.id"
            style="padding:8px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:4px;"
          >
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
              <strong style="font-size:12.2px;">{{ it.name }}</strong>
              <div style="display:flex;gap:4px;align-items:center;">
                <span v-if="it.latencyMs > 0" class="badge badge-cyan">{{ it.latencyMs }} ms</span>
                <span
                  class="badge"
                  :class="it.status === 'healthy' ? 'badge-emerald' : (it.status === 'unconfigured' ? 'badge-indigo' : 'badge-rose')"
                >
                  {{ it.status === 'healthy' ? 'Healthy ✓' : (it.status === 'unconfigured' ? 'Optional' : 'Offline') }}
                </span>
              </div>
            </div>
            <div style="font-size:11px;color:var(--text-muted);">{{ it.detail }}</div>
          </div>
        </div>
      </div>

      <!-- LOCAL ENDPOINTS, TORZNAB/PROWLARR INDEXERS & DOSSIER LINKS -->
      <CustomizationStudioView forced-section="links" />

      <!-- METADATA PROVIDERS (TMDB, STEAMGRIDDB, IGDB) -->
      <div style="margin-top:14px;margin-bottom:14px;">
        <MetadataManagerCard />
      </div>

      <!-- WAVE 5 CLOUD AI, NEURAL VOICE, LIVEKIT SFU, MODAL/FAL GPU & CONFIGCAT -->
      <Wave5CloudPerksStudioPanel />
    </div>

    <!-- =================================================================== -->
    <!-- 3. PORTABILITY, BACKUPS & FRIEND SHARING                            -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'portability'">
      <div class="card accent-teal" style="margin-bottom:14px;">
        <div class="card-title">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="bookmark" :size="15" />
            <span>Configuration Checkpoints, Selective Diff Imports &amp; Section Reset</span>
            <span class="badge badge-teal">{{ overview?.checkpointCount || 0 }} Rolling Checkpoints</span>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button
              class="btn btn-sm btn-emerald"
              @click="checkpointsModal = { open: true, mode: 'checkpoints', diffKind: 'friendpack', payloadText: '', checkpointId: '' }"
            >
              <BreezeIcon name="bookmark" :size="12" /> Open Checkpoints Vault
            </button>
            <button
              class="btn btn-sm btn-purple"
              @click="checkpointsModal = { open: true, mode: 'diff', diffKind: 'friendpack', payloadText: '', checkpointId: '' }"
            >
              <BreezeIcon name="eye" :size="12" /> Visual Diff Importer (.friendpack / .blueprint)
            </button>
            <button
              class="btn btn-sm btn-amber"
              :disabled="resettingSec === 'wave7_portability'"
              @click="resetSectionOnly('wave7_portability', 'Portability & Watchdog Settings')"
            >
              <BreezeIcon name="undo" :size="12" /> Reset Portability Section Only
            </button>
          </div>
        </div>
        <div class="card-sub">
          Every export below strips personal drive paths, tokens, and credentials automatically — and every import offers a <strong>Before &rarr; After Diff Preview</strong> with automatic pre-import checkpointing.
        </div>
      </div>

      <!-- FRIEND PACK EXPORTER/IMPORTER + 1-CLICK CLEAN PORTABLE .ZIP BUILDER -->
      <div style="margin-bottom:14px;">
        <CustomizationStudioView
          forced-section="friend_sharing"
          @preview-friendpack-diff="txt => openDiffPreviewFor('friendpack', txt)"
        />
      </div>

      <!-- PORTABLE SSD/USB MODE, RIG BLUEPRINT, AES-256-GCM CROSS-PC SYNC, LUDUSAVI & PER-DEVICE APO -->
      <Wave7PortabilityStudioPanel
        display-mode="portability_only"
        @profile-changed="loadOverview(false)"
        @preview-blueprint-diff="txt => openDiffPreviewFor('blueprint', txt)"
      />
    </div>

    <ConfigDiffAndCheckpointsModal
      :open="checkpointsModal.open"
      :initial-mode="checkpointsModal.mode"
      :initial-diff-kind="checkpointsModal.diffKind"
      :initial-payload-text="checkpointsModal.payloadText"
      :initial-checkpoint-id="checkpointsModal.checkpointId"
      @close="checkpointsModal.open = false"
      @applied="loadOverview(false)"
    />

    <LiveConfigJsonInspectorDrawer
      :open="jsonInspector.open"
      :initial-config-id="jsonInspector.configId"
      @close="jsonInspector.open = false"
      @saved="loadOverview(false)"
    />
  </section>
</template>

<style scoped>
.calib-bar {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(320px, 1fr));
  gap: 10px;
  margin-bottom: 12px;
}
.calib-pill {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 9px 12px;
  border-radius: 10px;
  background: var(--surface-subtle);
  border: 1px solid var(--border);
}
.calib-pill.ok {
  border-color: rgba(16, 185, 129, 0.45);
}
.calib-pill.warn {
  border-color: rgba(245, 158, 11, 0.6);
}
.hub-subnav {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  padding: 0 0 12px 0;
  align-items: center;
}
.hub-pill {
  font-size: 10.5px;
  opacity: 0.9;
  padding: 0 6px;
  border-radius: 999px;
  background: var(--surface-row);
}
</style>
