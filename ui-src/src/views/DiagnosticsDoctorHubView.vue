<script setup>
import { ref, onMounted, onUnmounted, watch, defineAsyncComponent } from 'vue';
import { store, api, notify, TOKEN, loadNotifState, loadCustomization, loadLiveEventHistory } from '../stores/appStore';
import { useViewPref } from '../utils/viewPrefs';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from '../components/BreezeIcon.vue';
import SystemSettingsOmnisearchBar from '../components/SystemSettingsOmnisearchBar.vue';
import ConfigDiffAndCheckpointsModal from '../components/ConfigDiffAndCheckpointsModal.vue';
import LiveConfigJsonInspectorDrawer from '../components/LiveConfigJsonInspectorDrawer.vue';

const SystemHealthPanel = defineAsyncComponent(() => import('../components/SystemHealthPanel.vue'));
const SelfDoctorPanel = defineAsyncComponent(() => import('../components/SelfDoctorPanel.vue'));
const Wave7PortabilityStudioPanel = defineAsyncComponent(() => import('../components/Wave7PortabilityStudioPanel.vue'));
const GuidesSystemView = defineAsyncComponent(() => import('./GuidesSystemView.vue'));
const EcosystemHubPanel = defineAsyncComponent(() => import('../components/EcosystemHubPanel.vue'));

const section = useViewPref('doctorHub', 'section', 'doctor'); // doctor | telemetry | rollback | updater

const masterBusy = ref(false);
const masterReport = ref(null);
const bundleBusy = ref(false);

const telemetry = ref(null);
const telemLoading = ref(false);
const autoPollTelem = ref(true);
const togglingWatcher = ref('');
const resettingNotif = ref(false);
let telemTimer = null;

const checkpointsModal = ref({ open: false, mode: 'checkpoints' });
const jsonInspector = ref({ open: false, configId: 'notification-policy' });

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-doctor') return;
  if (nav.subTab && ['doctor', 'telemetry', 'rollback', 'updater', 'health'].includes(nav.subTab)) {
    section.value = nav.subTab;
  }
  store.pendingNav = null;
}, { immediate: true });

watch(section, (sec) => {
  if (sec === 'telemetry') loadTelemetry();
});

async function runMasterHealSweep() {
  masterBusy.value = true;
  try {
    notify('Running 5-Pillar Master Heal & Verify Sweep (10-Probe BIST + Path Doctor + Audio/HDR Guard + Companions + JSON Integrity)…');
    const r = await api('/api/system-control/master-heal', {});
    if (r?.ok) {
      masterReport.value = r;
      notify(r.summary || 'Master Heal & Verify complete!', !r.overallHealthy);
      refreshFaultBadge();
    }
  } catch (err) {
    notify(`Master Heal error: ${err?.message || err}`, true);
  } finally {
    masterBusy.value = false;
  }
}

async function downloadSanitizedSupportBundleZip() {
  bundleBusy.value = true;
  try {
    const resp = await fetch(`/api/system-control/support-bundle.zip?token=${encodeURIComponent(TOKEN)}`);
    if (!resp.ok) throw new Error(`HTTP ${resp.status}`);
    const blob = await resp.blob();
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `UCC-Sanitized-Support-Bundle-${new Date().toISOString().slice(0, 10)}.zip`;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1500);
    notify('Downloaded sanitized Diagnostic Support Bundle (.ZIP — zero secrets, tokens, or personal user paths)!');
  } catch (err) {
    notify(`Support bundle export failed: ${err?.message || err}`, true);
  } finally {
    bundleBusy.value = false;
  }
}

async function loadTelemetry() {
  telemLoading.value = true;
  try {
    const r = await api('/api/system-control/telemetry');
    if (r?.ok) telemetry.value = r;
  } catch {}
  finally {
    telemLoading.value = false;
  }
}

async function registerMissingLinks() {
  if (!(await askConfirm('Register the missing UCC links for your Windows account. Existing link handlers and movie file associations stay unchanged.', 'Register missing links'))) return;
  const r = await api('/api/system-control/links/register', { registerMissing: true });
  notify(r?.message || 'Link registration could not be checked.', !r?.ok);
  await loadTelemetry();
}

async function toggleWatcherLive(row) {
  if (togglingWatcher.value) return;
  const notice = {
    p2pPartyServerEnabled: 'Start a network listener for Friends & Party. Windows Firewall may ask you to allow access.',
    bootRealtekMultiStream: 'Open Realtek output configuration. The driver may require Windows approval or a restart.',
    perGameAutoPilotEqHz: 'Allow automatic audio and display profile changes when a game runs.',
    bootPinUccToIgpu: 'Change the Windows graphics preference for UCC.',
    autoLaunchHwInfo: 'Allow UCC to open HWiNFO when telemetry is requested. Windows may require approval.',
  }[row.key];
  if (!row.enabled && notice && !(await askConfirm(notice, row.title))) return;
  togglingWatcher.value = row.key;
  try {
    const next = !row.enabled;
    const r = await api('/api/system-control/watchers/toggle', { key: row.key, enabled: next });
    notify(r?.message || `${next ? 'Resumed' : 'Paused'} ${row.title}`, !r?.ok);
    await Promise.all([loadTelemetry(), loadCustomization()]);
  } finally {
    togglingWatcher.value = '';
  }
}

async function resetNotificationPolicyOnly() {
  if (!(await askConfirm('Reset ONLY Pop-Up Notification Policy & all 10 event categories back to Rich Pop-Up defaults?\n\nAn automatic Checkpoint will be saved first.', 'Reset Pop-Up Policy'))) return;
  resettingNotif.value = true;
  try {
    const r = await api('/api/system-control/reset-section', { sectionId: 'notifications_popups' });
    notify(r?.message || 'Restored Pop-Up Notification Policy!', !r?.ok);
    await loadNotifState();
  } finally {
    resettingNotif.value = false;
  }
}

async function refreshFaultBadge() {
  try {
    const f = await api('/api/diagnostics/faults?all=0');
    if (f?.ok) store.doctorFaultCount = f.unresolvedCount || 0;
  } catch {}
}

function onLiveRefreshLedger() {
  refreshFaultBadge();
  loadLiveEventHistory().catch(() => {});
}

onMounted(() => {
  refreshFaultBadge();
  if (section.value === 'telemetry') loadTelemetry();
  window.addEventListener('ucc-refresh-ledger', onLiveRefreshLedger);
  telemTimer = setInterval(() => {
    if (section.value === 'telemetry' && autoPollTelem.value) {
      loadTelemetry();
    }
  }, 4000);
});

onUnmounted(() => {
  if (telemTimer) clearInterval(telemTimer);
  window.removeEventListener('ucc-refresh-ledger', onLiveRefreshLedger);
});
</script>

<template>
  <section class="view-pane">
    <SystemSettingsOmnisearchBar
      placeholder="Search Crash Doctor, 10-Probe BIST, Path Healer, RAM/Watcher Profiler, Undo Ledger, Pop-Up Toggles, or Self-Updater…"
      @open-checkpoints="checkpointsModal = { open: true, mode: 'checkpoints' }"
      @open-json-inspector="jsonInspector = { open: true, configId: section === 'rollback' ? 'notification-policy' : 'watchers-config' }"
    />

    <!-- HERO MASTER HEAL & SUPPORT BUNDLE BAR -->
    <div class="card accent-teal" style="margin-bottom:12px;">
      <div class="card-title" style="margin-bottom:4px;">
        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          <BreezeIcon name="shield" :size="16" />
          <span>Master System Doctor, Live Resource Profiler &amp; Rollback Hub</span>
          <span v-if="store.doctorFaultCount > 0" class="badge badge-rose">{{ store.doctorFaultCount }} Active Fault(s)</span>
          <span v-else class="badge badge-emerald">0 Active Faults ✓</span>
        </div>
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-emerald" :disabled="masterBusy" @click="runMasterHealSweep">
            <BreezeIcon name="sparkles" :size="13" />
            {{ masterBusy ? 'Running 5-Pillar Master Heal…' : '1-Click Master Heal & Verify System' }}
          </button>
          <button class="btn btn-sm btn-cyan" :disabled="bundleBusy" @click="downloadSanitizedSupportBundleZip">
            <BreezeIcon name="download" :size="13" />
            {{ bundleBusy ? 'Packaging .ZIP…' : 'Export Sanitized Support Bundle (.ZIP)' }}
          </button>
          <button class="btn btn-sm btn-purple" @click="store.eventDrawerOpen = true; store.unreadEventCount = 0">
            <BreezeIcon name="bell" :size="13" /> Live Applied Feed ({{ store.liveEvents.length }})
          </button>
        </div>
      </div>
      <div class="card-sub" style="margin-bottom:0;">
        Chains <strong>10-Probe Hardware BIST</strong> + <strong>Wave 7 Path &amp; Shortcut Doctor</strong> + <strong>Equalizer APO / HDR Peak-Nits Guard</strong> + <strong>Companion Binary Verification</strong> + <strong>Active JSON Config Integrity Check</strong> in one sweep.
      </div>

      <div v-if="masterReport?.pillars?.length" style="margin-top:10px;display:grid;grid-template-columns:repeat(auto-fit,minmax(210px,1fr));gap:8px;">
        <div
          v-for="p in masterReport.pillars"
          :key="p.id"
          style="padding:8px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);"
        >
          <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;margin-bottom:3px;">
            <strong style="font-size:11.8px;">{{ p.title }}</strong>
            <span class="badge" :class="p.ok ? 'badge-emerald' : 'badge-amber'">{{ p.ok ? 'PASS' : 'WARN' }} • {{ p.durationMs }}ms</span>
          </div>
          <div style="font-size:11px;color:var(--text-muted);">{{ p.summary }}</div>
        </div>
      </div>
    </div>

    <!-- SINGLE-LEVEL FOCUSED SUB-TABS -->
    <div class="hub-subnav" role="tablist" aria-label="Diagnostics, Doctor and Rollback sections">
      <button class="btn btn-sm btn-teal" :class="section === 'doctor' ? 'tab-active' : 'tab-idle'" @click="section = 'doctor'">
        <BreezeIcon name="activity" :size="13" /> 1. Crash Doctor, 10-Probe BIST &amp; Path Healer
      </button>
      <button class="btn btn-sm btn-cyan cockpit-only" :class="section === 'telemetry' ? 'tab-active' : 'tab-idle'" @click="section = 'telemetry'">
        <BreezeIcon name="cpu" :size="13" /> 2. Live App Resource &amp; 15-Watcher Profiler
      </button>
      <button class="btn btn-sm btn-amber" :class="section === 'rollback' ? 'tab-active' : 'tab-idle'" @click="section = 'rollback'">
        <BreezeIcon name="undo" :size="13" /> 3. Undo Ledger, Pop-Up Policy &amp; Logs
      </button>
      <button class="btn btn-sm btn-purple" :class="section === 'updater' ? 'tab-active' : 'tab-idle'" @click="section = 'updater'">
        <BreezeIcon name="refresh" :size="13" /> 4. Update Center
      </button>
      <button class="btn btn-sm btn-emerald" :class="section === 'health' ? 'tab-active' : 'tab-idle'" @click="section = 'health'">
        <BreezeIcon name="shield" :size="13" /> 5. System Health
      </button>
    </div>

    <!-- =================================================================== -->
    <!-- 1. CRASH DOCTOR, 10-PROBE BIST, WORKBENCH & WAVE 7 PATH DOCTOR      -->
    <!-- =================================================================== -->
    <SystemHealthPanel v-if="section === 'health'" @backups="checkpointsModal = { open: true, mode: 'checkpoints' }" />
    <div v-else-if="section === 'doctor'">
      <Wave7PortabilityStudioPanel display-mode="path_doctor_only" />
      <SelfDoctorPanel />
    </div>

    <!-- =================================================================== -->
    <!-- 2. LIVE UCC SUBSYSTEM RESOURCE MONITOR & 15-WATCHER PROFILER        -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'telemetry'">
      <div class="card accent-cyan" style="margin-bottom:14px;">
        <div class="card-title">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="cpu" :size="15" />
            <span>Live UCC Process, WebView2, Cache Footprint &amp; Subsystem Latency Monitor</span>
          </div>
          <div class="btn-row">
            <label style="font-size:11.8px;display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
              <input type="checkbox" v-model="autoPollTelem" /> Live 4s Refresh
            </label>
            <button class="btn btn-sm btn-cyan" :disabled="telemLoading" @click="loadTelemetry">
              <BreezeIcon name="refresh" :size="12" /> Refresh Now
            </button>
          </div>
        </div>

        <div v-if="telemetry?.process" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(175px,1fr));gap:9px;margin-bottom:12px;">
          <div class="stat-tile">
            <div class="stat-lbl">UCC Host Working Set</div>
            <div class="stat-val">{{ telemetry.process.workingSetMb }} MB</div>
            <div class="stat-sub">Private: {{ telemetry.process.privateMb }} MB • GC Heap: {{ telemetry.process.gcHeapMb }} MB</div>
          </div>
          <div class="stat-tile">
            <div class="stat-lbl">WebView2 UI Engine</div>
            <div class="stat-val">{{ telemetry.process.webViewWorkingSetMb }} MB</div>
            <div class="stat-sub">{{ telemetry.process.webViewProcessCount }} msedgewebview2 process(es)</div>
          </div>
          <div class="stat-tile">
            <div class="stat-lbl">Threads, Handles &amp; CPU</div>
            <div class="stat-val">{{ telemetry.process.threadCount }} thr / {{ telemetry.process.handleCount }} hnd</div>
            <div class="stat-sub">Total CPU: {{ telemetry.process.cpuSeconds }}s • {{ telemetry.process.priorityClass }}</div>
          </div>
          <div class="stat-tile">
            <div class="stat-lbl">Config vs. Cache Disk Size</div>
            <div class="stat-val">{{ telemetry.storageFootprint?.activeConfigsMb }} MB cfg</div>
            <div class="stat-sub">Metadata/Caches: {{ telemetry.storageFootprint?.metadataAndCachesMb }} MB</div>
          </div>
          <div class="stat-tile">
            <div class="stat-lbl">Session Uptime &amp; PID</div>
            <div class="stat-val">{{ telemetry.process.uptimeFormatted }}</div>
            <div class="stat-sub">PID {{ telemetry.process.pid }}</div>
          </div>
        </div>

        <div v-if="telemetry?.subsystemLatencies?.length" style="display:flex;gap:8px;flex-wrap:wrap;">
          <span
            v-for="lat in telemetry.subsystemLatencies"
            :key="lat.name"
            class="badge"
            :class="lat.ok ? 'badge-emerald' : 'badge-rose'"
            style="padding:4px 9px;font-size:11.3px;"
          >
            {{ lat.name }}: <strong>{{ lat.latencyMs }} ms</strong>
          </span>
        </div>
      </div>

      <!-- 15-SERVICE STARTUP & BACKGROUND WATCHER PROFILER -->
      <div class="card accent-purple cockpit-only">
        <div class="card-title">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="zap" :size="15" />
            <span>Startup &amp; background services</span>
            <span v-if="telemetry?.watchers" class="badge badge-emerald">
              {{ telemetry.watchers.filter(w => w.enabled).length }}/{{ telemetry.watchers.length }} Enabled
            </span>
          </div>
        </div>
        <div class="card-sub">
          Elapsed from the start of this UCC process. Opening from the tray can delay the first frame.
          Windows sign-in and launcher time are separate. Missing stages have no measurement.
        </div>
        <div v-if="telemetry?.bootStagesMs" style="display:flex;flex-wrap:wrap;gap:8px;margin:12px 0;">
          <div v-for="(elapsed, stage) in telemetry.bootStagesMs" :key="stage" style="padding:6px 10px;border:1px solid var(--border);border-radius:6px;">
            <div class="text-muted" style="font-size:11px;">{{ stage }}</div>
            <strong style="font-variant-numeric:tabular-nums;">{{ elapsed.toLocaleString() }} ms</strong>
          </div>
        </div>
        <div class="card-sub">
          The table shows saved choices. Only a live check can confirm a running loop. Startup choices take effect on the next launch.
        </div>

        <div v-if="telemetry?.protocolLinks?.rows?.length" style="display:flex;flex-wrap:wrap;gap:8px;align-items:center;margin:10px 0;">
          <strong>Windows links</strong>
          <span v-for="handler in telemetry.protocolLinks.rows" :key="handler.scheme" class="badge">{{ handler.scheme }} · {{ handler.status }}</span>
          <button v-if="telemetry.protocolLinks.rows.some(h => h.status === 'Missing')" class="btn btn-sm" @click="registerMissingLinks">Register missing links</button>
        </div>
        <div v-if="telemetry?.watchers?.length" style="overflow-x:auto;">
          <table class="data-table">
            <thead>
              <tr>
                <th>Background Watcher / Startup Guard</th>
                <th>Status</th>
                <th>Cadence</th>
                <th>Last change here</th>
                <th>Setting</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="w in telemetry.watchers" :key="w.key">
                <td><strong>{{ w.title }}</strong></td>
                <td>
                  <span class="badge" :class="w.enabled ? 'badge-emerald' : 'badge-amber'">
                    {{ !w.enabled ? 'Off' : w.loopAlive === true ? 'Running' : w.loopAlive === false ? 'Enabled · inactive' : 'Enabled' }}
                  </span>
                </td>
                <td style="font-size:11.5px;">{{ w.cadence }}</td>
                <td style="font-size:11px;color:var(--text-muted);">
                  {{ w.lastToggleIso ? new Date(w.lastToggleIso).toLocaleTimeString() : '—' }}
                </td>
                <td>
                  <button
                    class="btn btn-sm"
                    :class="w.enabled ? 'btn-amber' : 'btn-emerald'"
                    :disabled="!!togglingWatcher"
                    @click="toggleWatcherLive(w)"
                  >
                    <BreezeIcon :name="w.enabled ? 'pause' : 'play'" :size="11" />
                    {{ w.enabled ? 'Disable' : 'Enable' }}
                  </button>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- 3. UNDO LEDGER, POP-UP POLICY & ACTIVITY LOGS                       -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'rollback'">
      <div class="card accent-amber" style="margin-bottom:12px;">
        <div class="card-title" style="margin-bottom:0;">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="undo" :size="15" />
            <span>Quick Configuration Checkpoints &amp; Granular Pop-Up Reset</span>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-teal" @click="checkpointsModal = { open: true, mode: 'checkpoints' }">
              <BreezeIcon name="bookmark" :size="12" /> Open Configuration Checkpoints Vault
            </button>
            <button class="btn btn-sm btn-amber" :disabled="resettingNotif" @click="resetNotificationPolicyOnly">
              <BreezeIcon name="undo" :size="12" /> Reset Pop-Up Policy Only
            </button>
          </div>
        </div>
      </div>

      <GuidesSystemView mode="safety" />
    </div>

    <!-- =================================================================== -->
    <!-- 4. IN-APP SILENT SELF-UPDATER & OPT-IN TELEMETRY                    -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'updater'">
      <EcosystemHubPanel forced-section="updates" />
    </div>

    <ConfigDiffAndCheckpointsModal
      :open="checkpointsModal.open"
      :initial-mode="checkpointsModal.mode"
      @close="checkpointsModal.open = false"
    />

    <LiveConfigJsonInspectorDrawer
      :open="jsonInspector.open"
      :initial-config-id="jsonInspector.configId"
      @close="jsonInspector.open = false"
    />
  </section>
</template>

<style scoped>
.hub-subnav {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  padding: 0 0 12px 0;
  align-items: center;
}
.stat-tile {
  padding: 9px 11px;
  border-radius: 9px;
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
}
.stat-lbl {
  font-size: 11px;
  color: var(--text-muted);
}
.stat-val {
  font-size: 16px;
  font-weight: 800;
  color: var(--text-main);
  margin: 2px 0;
}
.stat-sub {
  font-size: 10.8px;
  color: var(--text-muted);
}
</style>
