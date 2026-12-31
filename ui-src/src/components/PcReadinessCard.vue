<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { api, notify, switchTab, navigateToFeature, loadDashboard } from '../stores/appStore';
import { startVisibilityAwarePoll } from '../utils/visibilityPoll';
import BreezeIcon from './BreezeIcon.vue';
import { askConfirm } from '../composables/useConfirm';
const setupResults = ref([]);

const props = defineProps({
  compact: { type: Boolean, default: false }
});

const report = ref(null);
const loading = ref(false);
const busyAction = ref('');
const showReady = ref(false);
const showOptional = ref(false);
const dismissedCompact = ref(false);
let pollTimer = null;

function openDoctorTab() {
  navigateToFeature({ tab: 'tab-setup', subTab: 'companions' });
}

function stopPoll() {
  if (pollTimer) {
    pollTimer.stop();
    pollTimer = null;
  }
}

function startPoll() {
  stopPoll();
  pollTimer = startVisibilityAwarePoll(async () => {
    try {
      const r = await api('/api/setup/readiness');
      if (r?.ok) {
        const wasRunning = report.value?.job?.running;
        report.value = r;
        if (wasRunning && !r.job?.running) {
          stopPoll();
          loadDashboard(true);
          notify('Automated setup step completed — PC Readiness updated!');
        }
      }
    } catch {}
  }, 1800);
}

async function loadReadiness() {
  loading.value = true;
  try {
    const r = await api('/api/setup/readiness');
    if (r?.ok) {
      report.value = r;
      if (r.job?.running) startPoll();
    }
  } catch {}
  finally {
    loading.value = false;
  }
}

async function runFix(action, label = '') {
  if (!action || busyAction.value) return;
  busyAction.value = action;
  try {
    const payload = { action };
    if (action === 'install_essentials' || action === 'create_media_folders') {
      const plan = report.value;
      const folders = (plan?.essentialFolders || []).filter(f => ['link','create'].includes(f.status));
      const offline = (plan?.essentialFolders || []).filter(f => f.status === 'offline');
      const tools = action === 'install_essentials' ? plan?.essentialTools || [] : [];
      payload.reviewed = true;
      payload.folders = [];
      payload.tools = [];
      if (offline.length) notify('Unavailable folders will stay unchanged · ' + offline.map(f => f.path).join(' · '), true);
      if (folders.length && await askConfirm(folders.map(f => f.kind + ' · ' + f.status + ' · ' + f.path).join('\n') + '\nUse these folders in your saved profile?', 'Review media folders'))
        payload.folders = folders.map(f => f.path);
      if (tools.length && await askConfirm(tools.map(t => t.name).join('\n') + '\nInstall missing tools? Downloads, installer windows and Windows permission prompts may follow.', 'Review companion installers'))
        payload.tools = tools.map(t => t.id);
      if (action === 'install_essentials' && plan?.modelMissing && plan.recommendedAiModelId &&
          await askConfirm('Download ' + plan.recommendedAiModelName + '? This optional local AI model may require several GB.', 'Optional model download'))
        payload.modelId = plan.recommendedAiModelId;
      if (!payload.folders.length && !payload.tools.length && !payload.modelId) return;
      if (!await askConfirm([...payload.folders,...payload.tools,payload.modelId].filter(Boolean).join('\n'), 'Apply these selected setup steps?')) return;
    } else if (action === 'open_eqapo_configurator' && !await askConfirm('Open Device Selector? Windows may ask for permission. UCC does not grant folder access. Choose devices in the selector.', 'Equalizer APO')) return;
    const r = await api('/api/setup/readiness/fix', payload);
    setupResults.value = r?.outcomes || [];
    notify(r?.message || `${label || 'Auto-setup'} started.`, !r?.ok);
    await loadReadiness();
    if (report.value?.job?.running) startPoll();
    loadDashboard(true);
  } catch (err) {
    notify(`Setup failed: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

const actionItems = computed(() => (report.value?.items || []).filter(i => i.status === 'action_needed'));
const optionalItems = computed(() => (report.value?.items || []).filter(i => i.status === 'optional_hardware'));
const readyItems = computed(() => (report.value?.items || []).filter(i => i.status === 'ready'));

onMounted(loadReadiness);
onUnmounted(stopPoll);
</script>

<template>
  <div v-if="setupResults.length" role="status" class="card">
    <div v-for="row in setupResults" :key="row.label">{{ row.label }} · {{ row.ok ? (row.started ? 'Requested' : 'Done') : 'Needs attention' }} · {{ row.detail }}</div>
  </div>
  <!-- COMPACT BANNER FOR HOME & SCENES (Visible automatically when any subsystem needs setup!) -->
  <div
    v-if="props.compact && report && actionItems.length > 0 && !dismissedCompact"
    class="card accent-amber"
    style="margin-bottom:13px;padding:11px 14px;"
  >
    <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
      <div style="display:flex;align-items:center;gap:9px;flex-wrap:wrap;">
        <span class="badge badge-amber">{{ actionItems.length }} Setup Item{{ actionItems.length > 1 ? 's' : '' }} Detected</span>
        <strong style="font-size:12.6px;color:var(--text-main);">
          PC Readiness Doctor ({{ report.gpuName }} • {{ report.telemetryBackend }}): {{ report.readyCount }}/{{ report.totalCount }} Ready
        </strong>
        <span style="font-size:11.6px;color:var(--text-muted);">
          Missing: {{ actionItems.map(x => x.title.split('(')[0].trim()).join(' • ') }}
        </span>
      </div>
      <div class="btn-row" style="gap:6px;">
        <button
          v-if="report.canOneClickEssentialSetup"
          class="btn btn-sm btn-emerald"
          :disabled="!!busyAction || report.job?.running"
          @click="runFix('install_essentials', '1-Click Auto-Setup')"
        >
          {{ report.job?.running ? `Installing (${report.job.completed}/${report.job.total})…` : 'Review essential setup…' }}
        </button>
        <button class="btn btn-sm btn-cyan" @click="openDoctorTab">
          See What &amp; Why →
        </button>
        <button class="btn btn-sm btn-rose" style="padding:2px 7px;" title="Dismiss for this session" @click="dismissedCompact = true"><BreezeIcon name="x" :size="12" /></button>
      </div>
    </div>
  </div>

  <!-- FULL INTERACTIVE DOCTOR CARD FOR SYSTEM, SETUP & HELP -->
  <div v-else-if="!props.compact" class="card" :class="actionItems.length === 0 ? 'accent-emerald' : 'accent-amber'" style="margin-bottom:16px;">
    <div class="card-title">
      <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
        <BreezeIcon name="zap" :size="16" style="color:var(--emerald);" />
        <span>PC Readiness &amp; Any-PC Guided Auto-Setup Doctor</span>
        <span v-if="report" class="badge" :class="actionItems.length === 0 ? 'badge-emerald' : 'badge-amber'">
          {{ report.readyCount }} / {{ report.totalCount }} Ready
        </span>
        <span v-if="report" class="badge badge-cyan">
          {{ report.gpuName }} • {{ report.telemetryBackend }}
        </span>
      </div>
      <div class="btn-row" style="gap:6px;">
        <button
          v-if="report && report.canOneClickEssentialSetup"
          class="btn btn-sm btn-emerald"
          :disabled="!!busyAction || report.job?.running"
          @click="runFix('install_essentials', '1-Click Essential Setup')"
        >
          {{ report.job?.running ? `Setting Up (${report.job.completed}/${report.job.total})…` : 'Review essential setup…' }}
        </button>
        <button class="btn btn-sm btn-cyan" :disabled="loading" @click="loadReadiness">
          <BreezeIcon name="refresh" :size="12" /> {{ loading ? 'Checking…' : 'Re-Check PC' }}
        </button>
      </div>
    </div>
    <div class="card-sub">
      Automatically inspects every subsystem on <strong>{{ report?.machineName || 'this PC' }}</strong> (NVIDIA NVML / AMD ADL2 / Intel DXGI telemetry, RTSS frame-time overlay, GPU-matched Local AI, SmartCinema 4K player, media CLI tools, folders, qBittorrent, Equalizer APO &amp; displays). Anything not working yet explains <strong>what</strong> is affected, <strong>why</strong>, and gives a <strong>1-click automated fix</strong>.
    </div>

    <div v-if="report?.job?.running" class="rd-job">
      <div style="display:flex;justify-content:space-between;align-items:center;font-size:11.8px;margin-bottom:5px;">
        <strong>Auto-Installing: {{ report.job.currentTool }} ({{ report.job.completed }} / {{ report.job.total }})</strong>
        <span class="badge badge-cyan">Live</span>
      </div>
      <pre class="rd-log">{{ (report.job.logs || []).slice(-5).join('\n') }}</pre>
    </div>

    <div v-if="!report" style="font-size:12px;color:var(--text-muted);padding:6px 0;">
      Auditing hardware, telemetry drivers, libraries &amp; companion tools…
    </div>

    <template v-else>
      <!-- 1. ACTION NEEDED ITEMS (Always Expanded!) -->
      <div v-if="actionItems.length > 0" class="rd-section">
        <div class="rd-sec-head">
          <span class="badge badge-amber">Action Needed ({{ actionItems.length }})</span>
          <span style="font-size:11.4px;color:var(--text-muted);">Click any green button below for automated setup, or follow the numbered steps.</span>
        </div>
        <div class="rd-list">
          <div v-for="it in actionItems" :key="it.id" class="rd-item rd-warn">
            <div class="rd-item-top">
              <div>
                <div class="rd-title">
                  <span class="badge badge-amber" style="font-size:10px;">SETUP NEEDED</span>
                  <strong>{{ it.title }}</strong>
                  <span class="rd-cat">{{ it.category }}</span>
                </div>
                <div class="rd-summary">{{ it.summary }}</div>
              </div>
              <div class="btn-row" style="gap:6px;">
                <button
                  v-if="it.fixAction"
                  class="btn btn-sm btn-emerald"
                  :disabled="!!busyAction || report.job?.running"
                  @click="runFix(it.fixAction, it.fixLabel)"
                >
                  {{ busyAction === it.fixAction ? 'Working…' : it.fixLabel }}
                </button>
                <button v-if="it.tab && !['tab-system', 'tab-setup'].includes(it.tab)" class="btn btn-sm btn-cyan" @click="switchTab(it.tab)">Open Tab →</button>
              </div>
            </div>
            <div class="rd-explain">
              <div><strong>What doesn't work yet:</strong> {{ it.whatDoesntWork }}</div>
              <div><strong>Why:</strong> {{ it.why }}</div>
              <div v-if="it.steps && it.steps.length" class="rd-steps">
                <strong>Steps:</strong>
                <span v-for="st in it.steps" :key="st" class="rd-step-pill">{{ st }}</span>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div v-else class="rd-all-good">
        <span class="badge badge-emerald">100% Core Subsystems Ready</span>
        <span>No setup issues detected. Confirm audio and playback in Experience.</span>
      </div>

      <!-- 2. OPTIONAL HARDWARE / ADD-ONS -->
      <div v-if="optionalItems.length > 0" class="rd-section" style="margin-top:10px;">
        <button class="btn btn-sm btn-cyan" style="margin-bottom:6px;" @click="showOptional = !showOptional">
          {{ showOptional ? '▾ Hide' : '▸ Show' }} Optional Hardware &amp; Add-Ons ({{ optionalItems.length }})
        </button>
        <div v-if="showOptional" class="rd-list">
          <div v-for="it in optionalItems" :key="it.id" class="rd-item">
            <div class="rd-item-top">
              <div>
                <div class="rd-title">
                  <span class="badge badge-cyan" style="font-size:10px;">OPTIONAL</span>
                  <strong>{{ it.title }}</strong>
                </div>
                <div class="rd-summary">{{ it.summary }}</div>
              </div>
              <button
                v-if="it.fixAction"
                class="btn btn-sm btn-cyan"
                :disabled="!!busyAction || report.job?.running"
                @click="runFix(it.fixAction, it.fixLabel)"
              >
                {{ it.fixLabel }}
              </button>
            </div>
            <div class="rd-explain">
              <div><strong>Note:</strong> {{ it.whatDoesntWork }}</div>
              <div><strong>Why:</strong> {{ it.why }}</div>
              <div v-if="it.steps && it.steps.length" class="rd-steps">
                <span v-for="st in it.steps" :key="st" class="rd-step-pill">{{ st }}</span>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- 3. READY SUBSYSTEMS -->
      <div v-if="readyItems.length > 0" class="rd-section" style="margin-top:8px;">
        <button class="btn btn-sm btn-cyan" @click="showReady = !showReady">
          {{ showReady ? '▾ Hide' : '▸ Show' }} Verified Working Subsystems ({{ readyItems.length }})
        </button>
        <div v-if="showReady" class="rd-ready-grid" style="margin-top:7px;">
          <div v-for="it in readyItems" :key="it.id" class="rd-ready-tile">
            <div style="display:flex;align-items:center;gap:6px;margin-bottom:2px;">
              <span class="badge badge-emerald" style="font-size:9.8px;padding:1px 6px;">READY</span>
              <strong style="font-size:11.8px;color:var(--text-main);">{{ it.title }}</strong>
            </div>
            <div style="font-size:11.1px;color:var(--text-muted);">{{ it.summary }}</div>
          </div>
        </div>
      </div>
    </template>
  </div>
</template>

<style scoped>
.rd-job {
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 8px 10px;
  margin-bottom: 10px;
}
.rd-log {
  margin: 0;
  font-size: 10.8px;
  color: var(--text-muted);
  max-height: 90px;
  overflow-y: auto;
  white-space: pre-wrap;
}
.rd-sec-head {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  margin-bottom: 7px;
}
.rd-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.rd-item {
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 9px 11px;
}
.rd-item.rd-warn {
  border-left: 3px solid var(--amber);
}
.rd-item-top {
  display: flex;
  justify-content: space-between;
  align-items: flex-start;
  gap: 10px;
  flex-wrap: wrap;
}
.rd-title {
  display: flex;
  align-items: center;
  gap: 7px;
  flex-wrap: wrap;
  font-size: 12.4px;
  color: var(--text-main);
}
.rd-cat {
  font-size: 10.6px;
  color: var(--text-muted);
}
.rd-summary {
  font-size: 11.4px;
  color: var(--text-muted);
  margin-top: 2px;
}
.rd-explain {
  margin-top: 7px;
  padding-top: 7px;
  border-top: 1px solid var(--border-subtle);
  font-size: 11.4px;
  color: var(--text-main);
  display: flex;
  flex-direction: column;
  gap: 3px;
}
.rd-steps {
  display: flex;
  flex-wrap: wrap;
  gap: 5px;
  align-items: center;
  margin-top: 2px;
}
.rd-step-pill {
  background: var(--bg-input);
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-sm);
  padding: 2px 7px;
  font-size: 10.9px;
  color: var(--text-muted);
}
.rd-all-good {
  display: flex;
  align-items: center;
  gap: 9px;
  flex-wrap: wrap;
  padding: 8px 10px;
  border-radius: var(--radius);
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  font-size: 11.8px;
  color: var(--text-main);
}
.rd-ready-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(290px, 1fr));
  gap: 7px;
}
.rd-ready-tile {
  background: var(--surface-subtle);
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-sm);
  padding: 7px 9px;
}
</style>
