<script setup>
import PlaybackSignal from './PlaybackSignal.vue';
import { translatePhrase as tr } from '../composables/useI18n';
async function locateCompanion(){
  checkingCompanion.value=true;
  try {
    const data=await api('/api/experience',{kind:'game',action:'companions'});
    if(data?.ok)installedCompanion.value=data.tool;
    else notify(tr('Inspection stopped'),'warning');
  }finally{checkingCompanion.value=false;}
}
function showExperience(){window.dispatchEvent(new CustomEvent('ucc-experience',{detail:{kind:'game',tab:3}}));}
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { api, notify, openExternalUrl } from '../stores/appStore';
import HardwareCompanions from './HardwareCompanions.vue';
import { startVisibilityAwarePoll } from '../utils/visibilityPoll';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const installedCompanion=ref(null), checkingCompanion=ref(false);
const state = ref(null);
const loading = ref(false);
const configBusyId = ref('');
const autoConfigAllBusy = ref(false);
const selectedToolIds = ref([]);
const job = ref({ running: false, currentId: '', currentTool: '', completed: 0, total: 0, logs: [], results: [] });
let pollTimer = null;
let generation = 0;
const inspection=ref(null), reading=ref(false), inspectionError=ref('');
const statusFilter=ref('all'), toolQuery=ref('');
let checkGeneration=0;
const levels = {all:'All tools',signal:'UCC received data',running:'Running',related:'Related process',setup:'Setup evidence',
  installed:'Installation only',missing:'Missing',attention:'Review setup',unchecked:'Unchecked'};
const evidenceFor=item=>inspection.value?.observations?.[item.id];
const levelFor=item=>evidenceFor(item)?.level||'unchecked';
const matchesStatus=(item,key)=>key==='all'||(key==='attention'?item.installed&&!item.configured:levelFor(item)===key);
const counts=computed(()=>Object.fromEntries(Object.keys(levels).map(key=>[key,(state.value?.items||[]).filter(t=>matchesStatus(t,key)).length])));
const readTime=when=>when?new Date(when).toLocaleTimeString():'—';
async function checkActivity() {
  const requestId=++checkGeneration, inventoryId=generation;
  reading.value=true;
  inspectionError.value='';
  try {
    const data=await api('/api/setup/evidence');
    if(requestId!==checkGeneration||inventoryId!==generation)return;
    if(!data?.ok||!data.observations)throw new Error(data?.message||tr('Activity is unavailable.'));
    inspection.value=data;
  }catch(error){
    if(requestId===checkGeneration&&inventoryId===generation){
      inspection.value=null;
      inspectionError.value=error.message||tr('Activity is unavailable.');
      statusFilter.value='all';
    }
  }finally{if(requestId===checkGeneration)reading.value=false;}
}

const checkingApproval = ref(false);
const wingetOK = computed(() => !loading.value && state.value?.scanStatus === 'ok');
const canUpgrade = computed(() => wingetOK.value ? (state.value.items || []).filter(t => t.installed && t.updateAvailable &&
  t.wingetId && t.installedVersion && t.availableVersion && !t.isRunning && t.installMethod === 'winget') : []);

function stopPolling() {
  if (pollTimer) {
    pollTimer.stop();
    pollTimer = null;
  }
}

function startPolling() {
  stopPolling();
  pollTimer = startVisibilityAwarePoll(async () => {
    try {
      const r = await api('/api/setup/status');
      if (r?.ok && r.job) {
        const wasRunning = job.value.running;
        job.value = r.job;
        if (wasRunning && !r.job.running) {
          stopPolling();
          await loadState(true);
          const results = r.job.results || [];
          const confirmed = results.filter(x => x.ok && !x.pending && x.verified !== false && x.status !== 'pending').length;
          const pending = results.filter(x => x.pending || x.status === 'pending' || x.verified === false).length;
          notify(`Setup results · ${confirmed} confirmed · ${pending} pending · ${results.length - confirmed - pending} failed`, confirmed < results.length);
        }
      }
    } catch {}
  }, 1200);
}

async function loadState(forceRefresh = false) {
  const current = ++generation;
  loading.value = true;
  inspection.value=null;
  try {
    const r = await api(forceRefresh ? '/api/setup/companions?refresh=1' : '/api/setup/companions');
    if (generation !== current) return;
    if (!r?.ok) throw new Error('Scan unavailable');
    if (r?.ok) {
      state.value = r;
      inspection.value=null;
      void checkActivity();
      if (r.job) {
        job.value = r.job;
        if (r.job.running) startPolling();
      }
    }
  } catch {
    if (generation !== current) return;
    state.value = { ...(state.value || {}), scanStatus: 'failed', updatesAvailableCount: 0, message: 'Scan failed. Rescan to update.' };
    notify('Could not scan companion tools.', true);
  } finally {
    if (generation === current) loading.value = false;
  }
}

async function installTool(item) {
  const r = await api('/api/setup/install', { id: item.id });
  notify(r?.message || 'Install started.', !r?.ok);
  if (r?.started) {
    job.value = { ...job.value, running: true, currentId: item.id, currentTool: item.name, completed: 0, total: 1 };
    startPolling();
  }
}

async function installAllMissing() {
  const missing = (state.value?.items || []).filter(x => !x.installed);
  if (!missing.length || !(await askConfirm(missing.map(x => x.name).join('\n'), 'Install these missing tools?'))) return;
  const r = await api('/api/setup/install-batch', { ids: missing.map(x => x.id) });
  notify(r?.message || 'Install queue started.', !r?.ok);
  if (r?.started) {
    job.value = { ...job.value, running: true, completed: 0, total: r.count || 1 };
    startPolling();
  }
}

function toggleToolSelect(id) {
  const i = selectedToolIds.value.indexOf(id);
  if (i >= 0) selectedToolIds.value.splice(i, 1);
  else selectedToolIds.value.push(id);
}

async function installBatchIds(ids) {
  if (!ids?.length) { notify('Select at least 1 missing tool first.', true); return; }
  const r = await api('/api/setup/install-batch', { ids });
  notify(r?.message || 'Batch install started.', !r?.ok);
  if (r?.started) {
    selectedToolIds.value = [];
    job.value = { ...job.value, running: true, completed: 0, total: r.count || ids.length };
    startPolling();
  }
}

async function updateInstalledTools(ids = []) {
  if (checkingApproval.value || job.value.running || !wingetOK.value) return;
  const current = generation;
  const selected = canUpgrade.value.filter(t => !ids.length || ids.includes(t.id));
  const approved = selected.map(t => ({ id: t.id, packageId: t.wingetId, installed: t.installedVersion, offered: t.availableVersion, exePath: t.exePath, observedExeVersion: t.observedExeVersion }));
  if (!approved.length) return;
  checkingApproval.value = true;
  try {
    const list = selected.map(t => `${t.name} · ${t.wingetId} · ${t.installedVersion} → ${t.availableVersion}\nUCC file · ${t.exePath || 'unavailable'} · ${t.observedExeVersion || 'version unknown'}`).join('\n');
    if (!(await askConfirm(`${list}\n\nWinGet will check each version again and skip open tools. UCC will leave your tool settings alone.`, 'Review companion updates'))) return;
    if (current !== generation || !wingetOK.value) return;
    const r = await api('/api/setup/update-installed', { approved });
    notify(r?.message || 'Check update details.', !r?.ok);
    if (r?.started) {
      job.value = { ...job.value, running: true, completed: 0, total: r.count || 1 };
      startPolling();
    }
  } finally { checkingApproval.value = false; }
}

async function uninstallTool(item) {
  if (!(await askConfirm(`Uninstall '${item.name}' via winget?`, `Uninstall ${item.name}`))) return;
  configBusyId.value = item.id;
  try {
    const r = await api('/api/setup/uninstall', { id: item.id });
    notify(r?.message || `Uninstalled ${item.name}.`, !r?.ok);
    await loadState();
  } finally {
    configBusyId.value = '';
  }
}

async function installStarterPack(pack) {
  if (!pack.missingCount) {
    await loadState(true);
    notify('Review each installed tool below. No settings changed.');
    return;
  }
  const r = await api('/api/setup/install-pack', { packId: pack.id });
  notify(r?.message || `Starting ${pack.name}…`, !r?.ok);
  if (r?.started) {
    job.value = { ...job.value, running: true, completed: 0, total: r.count || 1 };
    startPolling();
  } else {
    await loadState();
  }
}

async function configureTool(item) {
  const impact = {
    eqapo: 'Open the Equalizer APO Device Selector. Windows may ask for permission. UCC grants no file permissions. Only enable the playback or recording devices you choose.',
    mpv: 'Check the player configuration, shaders and display settings. Existing edits may be kept.',
    qbittorrent: 'Restart qBittorrent and enable its local Web UI. Active transfers may pause.',
    rtss: 'Open RTSS to supply frame data.',
    hwinfo: 'Set SharedMemorySupport to 1 for the current Windows user. Restart sensors manually if needed.',
    ludusavi: 'Create a vault configuration if missing. Existing custom backup paths stay in place.'
  };
  if (!(await askConfirm(impact[item.id] || item.configStatus || 'This action may change local settings.', `Configure ${item.name}`))) return;
  configBusyId.value = item.id;
  try {
    const r = await api('/api/setup/configure', { id: item.configAction || item.id });
    notify(r?.message || `Configured ${item.name}.`, !r?.ok);
    await loadState();
  } finally {
    configBusyId.value = '';
  }
}

async function autoConfigureAllInstalled() {
  if (!(await askConfirm('Check mpv settings, restart qBittorrent with its Web UI, create missing Ludusavi settings, enable the HWiNFO shared memory preference and open RTSS where installed. You can also configure each tool separately.', 'Review companion configuration'))) return;
  autoConfigAllBusy.value = true;
  try {
    const r = await api('/api/setup/auto-configure-all', {});
    notify([r?.message, ...(r?.details || [])].filter(Boolean).join('\n') || 'No result returned.', !r?.ok);
    await loadState();
  } finally {
    autoConfigAllBusy.value = false;
  }
}

async function applyMpvTier(tier) {
  autoConfigAllBusy.value = true;
  try {
    const r = await api('/api/setup/mpv-tier', { tier, forceRewrite: true });
    notify(r?.message || `Updated mpv shader preset (${tier}).`, !r?.ok);
    await loadState();
  } finally {
    autoConfigAllBusy.value = false;
  }
}

async function launchCompanion(item, folder = false) {
  const r = await api('/api/setup/launch', { id: item.id, folder });
  notify(r?.message || 'Launched.', !r?.ok);
}

function methodLabel(item) {
  if (item.installMethod === 'github_zip') return 'Auto-Install (GitHub)';
  if (item.installMethod === 'direct_installer') return 'Download & Run Setup';
  if (item.installMethod === 'pip_venv') return 'Install (Python)';
  return state.value?.wingetAvailable ? 'Install (winget)' : 'Download';
}

const grouped = computed(() => {
  const items = state.value?.items || [];
  const order = ['Core', 'Friends & Multiplayer', 'Gaming & Perf', 'Audio & Co-Op', 'Cinema & Music', 'Displays', 'AI & Smart Hub'];
  const map = new Map();
  for (const cat of order) map.set(cat, []);
  const query=toolQuery.value.trim().toLowerCase();
  for (const it of items) {
    if(!matchesStatus(it,statusFilter.value))continue;
    if(query&&![it.id,it.name,it.category,it.description,evidenceFor(it)?.purpose].some(t=>t?.toLowerCase().includes(query)))continue;
    if (!map.has(it.category)) map.set(it.category, []);
    map.get(it.category).push(it);
  }
  return Array.from(map.entries()).filter(([, list]) => list.length > 0);
});

const failedResults = computed(() => (job.value.results || []).filter(r => !r.ok));
const progressPct = computed(() => job.value.total > 0 ? Math.round((job.value.completed / job.value.total) * 100) : 0);

function onLiveEventRefresh(e) {
  const targets = e?.detail?.refreshTargets;
  if (Array.isArray(targets) && targets.includes('companions')) {
    loadState();
  }
}

onMounted(() => {
  loadState();
  window.addEventListener('ucc-live-event', onLiveEventRefresh);
});
onUnmounted(() => {
  checkGeneration++;generation++;
  stopPolling();
  window.removeEventListener('ucc-live-event', onLiveEventRefresh);
});
</script>

<template>
  <HardwareCompanions />
  <div class="card accent-cyan" style="margin-bottom:16px;">
    <div class="card-title">
      <span>CreamInstaller · CreamAPI</span>
      <span class="badge">{{tr('Read-only inspection')}}</span>
      <div class="btn-row">
        <button class="btn" :disabled="checkingCompanion" @click="locateCompanion">{{tr(checkingCompanion?'Checking…':'Check installation')}}</button>
        <button class="btn btn-cyan" @click="showExperience">{{tr('Inspect game library')}}</button>
      </div>
    </div>
    <p v-if="installedCompanion&&!installedCompanion.installed">{{tr('No installation found in standard folders or checked drive roots.')}}</p>
    <p v-for="entry in installedCompanion?.locations||[]" :key="entry.fullName">{{entry.fullName}} · {{entry.version||tr('Version unknown')}}</p>
    <p>{{tr('Review local files and possible conflicts. Verify DLC in your official launcher.')}}</p>
  </div>
  <div class="card accent-cyan" style="margin-bottom:16px;">
    <div class="card-title">
      <span>Companion Setup Hub (Auto-Installer &amp; Quick Launcher)</span>
      <div class="btn-row" style="gap:6px;">
        <span v-if="state" class="badge" :class="state.installedCount === state.totalCount ? 'badge-emerald' : 'badge-cyan'">
          {{ state.installedCount }} / {{ state.totalCount }} Installed
        </span>
        <span v-if="state" class="badge badge-gold">
          {{ state.bundledScriptsCount }} Bundled Scripts
        </span>
        <button
          v-if="state"
          class="btn btn-sm btn-teal"
          :disabled="autoConfigAllBusy || job.running"
          title="Auto-configure mpv 4K HDR shaders, qBittorrent WebUI+No-Seed, Ludusavi Save Vault, HWiNFO Shared Memory & RTSS"
          @click="autoConfigureAllInstalled"
        >
          <BreezeIcon name="zap" :size="12" /> {{ autoConfigAllBusy ? 'Configuring…' : 'Auto-Configure & Connect All' }}
        </button>
        <button
          v-if="selectedToolIds.length > 0"
          class="btn btn-sm btn-lime"
          :disabled="job.running"
          @click="installBatchIds(selectedToolIds)"
        >
          Install Selected ({{ selectedToolIds.length }})
        </button>
        <button v-if="canUpgrade.length" class="btn btn-sm btn-indigo" :disabled="job.running || checkingApproval" @click="updateInstalledTools([])">
          Update Outdated ({{ canUpgrade.length }})
        </button>
        <span v-if="state && !loading" class="badge" :class="wingetOK ? 'badge-cyan' : 'badge-amber'" :title="state.message || ''">
          {{ wingetOK ? (state.updatesAvailableCount || 0) + ' available via WinGet' : 'WinGet unavailable · ' + (state.scanStatus || 'unknown') }}
        </span>
        <button
          v-if="state && state.missingCount > 0"
          class="btn btn-sm btn-emerald"
          :disabled="job.running"
          @click="installAllMissing"
        >
          {{ job.running ? `Installing (${job.completed}/${job.total})…` : `Install All Missing (${state.missingCount})` }}
        </button>
        <button class="btn btn-sm btn-cyan" :disabled="loading" @click="loadState(true)">
          <BreezeIcon name="refresh" :size="12" /> {{ loading ? 'Checking…' : 'Check Updates / Rescan' }}
        </button>
      </div>
    </div>
    <div class="card-sub">
      {{ tr('Choose the tools your setup needs. Category totals count installations. Expand a tool to see its purpose and a practical check. Use Check activity for a local check, or Check Updates / Rescan to refresh the inventory.') }}
    </div>

    <!-- Configurable Hardware-Matched mpv Cinema Quality Tier Selector -->
    <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;padding:7px 10px;border-radius:8px;background:var(--surface-subtle);border:1px solid var(--border-subtle);margin-bottom:10px;">
      <span style="font-size:11.3px;color:var(--text-muted);">
        <strong style="color:var(--text-main);">mpv Cinema Quality Preset:</strong> Auto-matched to GPU VRAM (change anytime, backs up prior <code>mpv.conf</code>):
      </span>
      <div class="btn-row" style="gap:5px;">
        <button class="btn btn-sm btn-emerald" :disabled="autoConfigAllBusy" @click="applyMpvTier('auto')">Auto-Match My GPU</button>
        <button class="btn btn-sm btn-copper" :disabled="autoConfigAllBusy" @click="applyMpvTier('ultra')">Ultra Neural (10+ GB)</button>
        <button class="btn btn-sm btn-cyan" :disabled="autoConfigAllBusy" @click="applyMpvTier('balanced')">Balanced (6–9 GB)</button>
        <button class="btn btn-sm btn-teal" :disabled="autoConfigAllBusy" @click="applyMpvTier('smooth_laptop')">Smooth Laptop / iGPU</button>
      </div>
    </div>

    <!-- 4 Curated 1-Click Friend Starter Packs -->
    <div v-if="state?.starterPacks?.length" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(220px,1fr));gap:8px;margin-bottom:12px;">
      <div
        v-for="pack in state.starterPacks"
        :key="pack.id"
        style="padding:9px 11px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;justify-content:space-between;gap:6px;"
      >
        <div>
          <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
            <strong style="font-size:12px;color:var(--text-main);">{{ pack.name }}</strong>
            <span class="badge" :class="pack.allReady ? 'badge-emerald' : 'badge-cyan'" style="font-size:10px;">
              {{ pack.installedCount }}/{{ pack.totalCount }}
            </span>
          </div>
          <div style="font-size:10.8px;color:var(--text-muted);margin-top:3px;line-height:1.35;">{{ pack.description }}</div>
        </div>
        <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
          <span style="font-size:10.2px;color:var(--text-dim);">{{ pack.badge }}</span>
          <button
            class="btn btn-sm"
            :class="pack.allReady ? 'btn-teal' : 'btn-emerald'"
            :disabled="job.running"
            style="padding:2px 8px;font-size:10.8px;"
            @click="installStarterPack(pack)"
          >
            {{ pack.missingCount > 0 ? `1-Click Install (${pack.missingCount})` : (pack.needsConfigCount > 0 ? 'Review tools below' : 'Installed') }}
          </button>
        </div>
      </div>
    </div>

    <!-- Live Install Queue / Progress / Error Log -->
    <div v-if="job.running || (job.logs && job.logs.length > 0)" class="job-panel" :class="{ running: job.running }">
      <div class="job-head">
        <strong>
          <template v-if="job.running">Installing {{ job.currentTool }} ({{ job.completed }} / {{ job.total }})</template>
          <template v-else>Last Setup Run ({{ job.results?.filter(r => r.ok).length || 0 }} succeeded, {{ failedResults.length }} failed)</template>
        </strong>
        <span v-if="job.running" class="badge badge-cyan">{{ progressPct }}%</span>
        <button v-else class="btn btn-sm btn-rose" style="padding:1px 7px;font-size:10.5px;" @click="job.logs = []; job.results = []">Dismiss</button>
      </div>
      <div v-if="job.running" class="bar-track" style="margin:6px 0 8px;">
        <div class="bar-fill" :style="{ width: Math.max(4, progressPct) + '%' }"></div>
      </div>
      <div v-if="failedResults.length" class="fail-list">
        <div v-for="fr in failedResults" :key="fr.id" class="fail-row">
          <span><strong>{{ fr.name }}:</strong> {{ fr.message }}</span>
          <button v-if="fr.officialUrl" class="btn btn-sm btn-cyan" style="padding:1px 7px;font-size:10.5px;" @click="openExternalUrl(fr.officialUrl)">Official Page</button>
        </div>
      </div>
      <pre class="job-log">{{ (job.logs || []).slice(-10).join('\n') }}</pre>
    </div>

    <div v-if="!state" style="font-size:12px;color:var(--text-muted);padding:6px 0;">
      Scanning installed companion tools…
    </div>

    <div v-else class="setup-groups">
      <div class="tool-activity">
        <div class="tool-status">
          <strong>{{tr('Activity at last check')}} · {{readTime(inspection?.checkedUtc)}}</strong>
          <button class="btn btn-sm btn-cyan" :disabled="loading||reading" @click="checkActivity">{{tr(reading?'Checking…':'Check activity')}}</button>
          <input v-model="toolQuery" type="search" :placeholder="tr('Find a companion')" :aria-label="tr('Find a companion')" />
        </div>
        <div class="tool-status">
          <button v-for="(label,key) in levels" v-show="key==='all'||counts[key]>0||statusFilter===key" :key="key"
            class="btn btn-sm" :class="statusFilter===key?'btn-teal':''" :aria-pressed="statusFilter===key"
            @click="statusFilter=key">{{tr(label)}} · {{counts[key]}}</button>
        </div>
        <div class="setup-desc">{{tr('Installation and configuration were scanned at')}} {{readTime(inspection?.inventoryUtc)}}.
          {{tr('Activity checks match executable paths, recent RTSS game frames, HWiNFO shared memory reads and mpv playback reports. They do not start tools. A running process does not prove a feature is working. Review setup can overlap other groups.')}}</div>
        <div v-if="inspectionError" role="alert">{{inspectionError}}</div>
        <button v-if="!grouped.length" class="btn btn-sm" @click="toolQuery='';statusFilter='all'">{{tr('No matches. Clear filters')}}</button>
      </div>
      <div v-for="[cat, list] in grouped" :key="cat" class="setup-group">
        <div class="setup-group-title">
          <span>{{ cat }}</span>
          <div style="display:flex;align-items:center;gap:6px;">
            <button
              v-if="list.some(x => !x.installed)"
              class="btn btn-sm btn-cyan"
              style="padding:1px 7px;font-size:10px;"
              :disabled="job.running"
              @click="installBatchIds(list.filter(x => !x.installed).map(x => x.id))"
            >
              Install {{ cat }} Missing ({{ list.filter(x => !x.installed).length }})
            </button>
            <span class="setup-group-cnt">{{ list.filter(x => x.installed).length }}/{{ list.length }}</span>
          </div>
        </div>
        <div class="setup-grid">
          <div v-for="item in list" :key="item.id" class="setup-row" :class="{ installed: item.installed, active: job.running && job.currentId === item.id }">
            <div style="min-width:0;display:flex;align-items:flex-start;gap:7px;">
              <input v-if="!item.installed" type="checkbox" :checked="selectedToolIds.includes(item.id)" @change="toggleToolSelect(item.id)" style="margin-top:3px;" />
              <div style="min-width:0;">
                <div class="setup-name">
                  <span>{{ item.name }}</span>
                  <span v-if="item.installed && item.installedVersion && !item.updateAvailable" class="badge badge-cyan" style="font-size:9.8px;padding:1px 5px;">v{{ item.installedVersion.replace(/^v/i, '') }}</span>
                  <span v-if="evidenceFor(item)" class="badge" :class="levelFor(item)==='signal'?'badge-emerald':levelFor(item)==='running'?'badge-cyan':'badge-muted'">{{tr(levels[levelFor(item)])}}</span>
                  <span v-if="item.installed && item.isRunning && item.updateAvailable" class="badge badge-amber">{{tr('Update skipped · possible open process')}}</span>
                  <span v-if="item.observedExeVersion && item.observedExeVersion !== item.installedVersion" class="badge badge-cyan">Executable · {{ item.observedExeVersion }}</span>
                  <span v-if="wingetOK && item.installed && item.updateAvailable" class="badge badge-gold" style="font-size:9.8px;padding:1px 6px;">
                    v{{ (item.installedVersion || '?').replace(/^v/i, '') }} → v{{ (item.availableVersion || 'New').replace(/^v/i, '') }}
                  </span>
                  <span v-if="item.installed && item.configured && item.configStatus && item.configStatus!=='Installed'" class="badge badge-cyan" style="font-size:10px;padding:1px 6px;">{{item.id==='mpv'&&inspection?.player?tr('Configuration and shader file found'):item.configStatus}}</span>
                  <span v-else-if="item.installed && !item.configured" class="badge badge-amber" style="font-size:10px;padding:1px 6px;">{{ item.configStatus || 'Needs Config' }}</span>
                </div>
                <div class="setup-desc">{{ item.description }}</div>
                <details v-if="evidenceFor(item)" class="tool-details">
                  <summary>{{tr('What UCC checked and how to verify')}}</summary>
                  <div>{{tr(evidenceFor(item).purpose)}}</div>
                  <div><strong>{{tr('Observed')}}</strong> · {{tr(evidenceFor(item).detail)}}</div>
                  <PlaybackSignal v-if="item.id==='mpv'&&inspection?.player" :player="inspection.player" />
                  <div><strong>{{tr('How to check')}}</strong> · {{tr(evidenceFor(item).check)}}</div>
                  <div v-if="item.exePath" class="tool-path"><strong>{{tr('Detected path')}}</strong> · <code>{{item.exePath}}</code></div>
                </details>
              </div>
            </div>
            <div class="setup-actions">
              <template v-if="!item.installed">
                <button
                  class="btn btn-sm btn-cyan"
                  :disabled="job.running"
                  @click="installTool(item)"
                >
                  {{ job.running && job.currentId === item.id ? 'Installing…' : methodLabel(item) }}
                </button>
              </template>
              <template v-else>
                <div class="btn-row" style="gap:4px;">
                  <button
                    v-if="item.configAction"
                    class="btn btn-sm"
                    :class="item.configured ? 'btn-teal' : 'btn-amber'"
                    style="padding:3px 7px;font-size:10.5px;"
                    :disabled="configBusyId === item.id || job.running"
                    @click="configureTool(item)"
                  >
                    {{ configBusyId === item.id ? '…' : (item.configured ? 'Re-Cfg' : 'Configure') }}
                  </button>
                  <button
                    v-if="canUpgrade.some(t => t.id === item.id)"
                    class="btn btn-sm btn-indigo"
                    style="padding:3px 8px;font-size:10.5px;"
                    :disabled="job.running"
                    :title="`Upgrade ${item.name} to ${item.availableVersion || 'latest version'} via winget upgrade`"
                    @click="updateInstalledTools([item.id])"
                  >Update</button>
                  <button
                    class="btn btn-sm btn-emerald"
                    style="padding:3px 8px;font-size:10.5px;"
                    @click="launchCompanion(item, item.isCliOnly)"
                  >
                    {{ item.isCliOnly ? 'CLI' : 'Open' }}
                  </button>
                  <button
                    v-if="!item.isCliOnly"
                    class="btn btn-sm btn-cyan"
                    style="padding:3px 6px;"
                    title="Open install folder"
                    @click="launchCompanion(item, true)"
                  >
                    <BreezeIcon name="folder" :size="11" />
                  </button>
                  <button
                    v-if="item.installMethod === 'winget'"
                    class="btn btn-sm btn-rose"
                    style="padding:3px 6px;"
                    :disabled="configBusyId === item.id || job.running"
                    title="Uninstall this companion via winget"
                    @click="uninstallTool(item)"
                  >
                    <BreezeIcon name="trash" :size="11" />
                  </button>
                </div>
              </template>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.tool-activity{display:grid;gap:8px;padding:12px;border:1px solid var(--border-subtle);border-radius:8px;background:var(--surface-subtle)}
.tool-status{display:flex;align-items:center;gap:6px;flex-wrap:wrap}
.tool-status input{margin-left:auto;min-width:0;max-width:100%;padding:5px 8px;font-size:12px;color:var(--text-main);border:1px solid var(--border-subtle);border-radius:6px;background:var(--surface-subtle)}
.tool-status button[aria-pressed=true]{border-color:#57d3be}
.tool-details{font-size:12px;line-height:1.55;margin-top:3px;white-space:normal;overflow-wrap:anywhere}
.tool-details summary{cursor:pointer;color:var(--text-main)}
.tool-details div{margin-top:5px}.tool-path code{user-select:text;white-space:normal}

.job-panel {
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  border-radius: 8px;
  padding: 9px 11px;
  margin-bottom: 12px;
}
.job-panel.running {
  border-color: rgba(61, 174, 233, 0.45);
}
.job-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  font-size: 12px;
  color: var(--text-main);
  margin-bottom: 4px;
}
.fail-list {
  display: flex;
  flex-direction: column;
  gap: 4px;
  margin: 4px 0 6px;
}
.fail-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 8px;
  font-size: 11px;
  color: var(--text-rose);
  background: rgba(218, 68, 83, 0.08);
  border: 1px solid rgba(218, 68, 83, 0.28);
  border-radius: 6px;
  padding: 4px 8px;
}
.job-log {
  margin: 0;
  font-size: 10.5px;
  line-height: 1.4;
  color: var(--text-muted);
  white-space: pre-wrap;
  word-break: break-word;
  max-height: 130px;
  overflow-y: auto;
}
.setup-groups {
  display: flex;
  flex-direction: column;
  gap: 12px;
}
.setup-group-title {
  display: flex;
  justify-content: space-between;
  align-items: center;
  font-size: 11px;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.06em;
  color: var(--text-muted);
  margin-bottom: 6px;
}
.setup-group-cnt {
  color: var(--text-cyan);
  font-variant-numeric: tabular-nums;
}
.setup-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, 300px), 1fr));
  gap: 8px;
}
.setup-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 10px;
  background: var(--surface-row);
  border: 1px solid var(--border);
  border-radius: 8px;
  padding: 8px 10px;
}
.setup-row:has(.tool-details[open]) {
  grid-column:1 / -1;
  align-items:flex-start;
  flex-wrap:wrap;
  padding:12px;
}
.setup-row:has(.tool-details[open]) > div:first-child { flex:1 1 420px; }
.setup-row:has(.tool-details[open]) .tool-details { max-width:110ch; }
.setup-row.installed {
  border-color: rgba(39, 174, 96, 0.28);
}
.setup-row.active {
  border-color: rgba(61, 174, 233, 0.6);
}
.setup-name {
  display: flex;
  align-items: center;
  gap: 6px;
  font-size: 12.5px;
  font-weight: 600;
  color: var(--text-main);
  flex-wrap: wrap;
}
.setup-desc {
  font-size: 11px;
  color: var(--text-muted);
  margin-top: 2px;
  line-height: 1.35;
}
.setup-actions {
  flex-shrink: 0;
}
</style>
