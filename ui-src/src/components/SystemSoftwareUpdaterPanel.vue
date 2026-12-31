<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { api, notify } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const scanning = ref(false);
const scanData = ref(null);
const job = ref(null);
const categoryFilter = ref('all');
const search = ref('');
const includeRunning = ref(false);
const selectedIds = ref([]);
const rebuildingVenv = ref(false);
let pollTimer = null;
let generation = 0;
const checkingApproval = ref(false);
const ready = computed(() => !scanning.value && scanData.value?.scanStatus === 'ok');

const items = computed(() => ready.value ? scanData.value?.items || [] : []);

const categories = computed(() => {
  const counts = new Map();
  for (const it of items.value) {
    const c = it.category || 'Apps & Utilities';
    counts.set(c, (counts.get(c) || 0) + 1);
  }
  return Array.from(counts.entries()).map(([name, count]) => ({ name, count }));
});

const filteredItems = computed(() => {
  const q = search.value.trim().toLowerCase();
  return items.value.filter((it) => {
    if (categoryFilter.value === 'safe' && it.isRunning) return false;
    if (categoryFilter.value !== 'all' && categoryFilter.value !== 'safe' && it.category !== categoryFilter.value) return false;
    if (!q) return true;
    return (
      String(it.name || '').toLowerCase().includes(q) ||
      String(it.packageId || '').toLowerCase().includes(q) ||
      String(it.category || '').toLowerCase().includes(q)
    );
  });
});

function isSelected(pkgId) {
  return selectedIds.value.includes(pkgId);
}

function toggleSelect(pkgId) {
  const idx = selectedIds.value.indexOf(pkgId);
  if (idx >= 0) selectedIds.value.splice(idx, 1);
  else selectedIds.value.push(pkgId);
}

function selectAllVisibleSafe() {
  selectedIds.value = filteredItems.value
    .filter((x) => includeRunning.value || !x.isRunning)
    .map((x) => x.packageId);
}

function stopPolling() {
  if (pollTimer) {
    clearInterval(pollTimer);
    pollTimer = null;
  }
}

function ensurePolling() {
  if (pollTimer) return;
  pollTimer = setInterval(async () => {
    try {
      const st = await api('/api/setup/system-updates/status');
      job.value = st;
      if (!st?.running) {
        stopPolling();
        await scanSystemUpdates(true);
        window.dispatchEvent(new CustomEvent('ucc-refresh-companions'));
      }
    } catch {
      stopPolling();
    }
  }, 1500);
}

async function scanSystemUpdates(force = false) {
  const current = ++generation;
  scanning.value = true;
  selectedIds.value = [];
  try {
    const r = await api(`/api/setup/system-updates${force ? '?refresh=1' : ''}`);
    if (current !== generation) return;
    if (!r?.ok) throw new Error(r?.message || 'Scan unavailable.');
    scanData.value = r;
    if (r?.job) {
      job.value = r.job;
      if (r.job.running) ensurePolling();
    }
  } catch (err) {
    if (current !== generation) return;
    scanData.value = { scanStatus: 'failed', totalCount: 0, message: 'Rescan before updating.' };
    notify(`Windows app update scan failed · ${err?.message || err}`, true);
  } finally {
    if (current === generation) scanning.value = false;
  }
}

async function submitUpdates(rows) {
  if (!ready.value || job.value?.running || checkingApproval.value) return;
  const current = generation;
  const allowOpen = !!includeRunning.value;
  const chosen = rows.filter(x => ((allowOpen && !x.isCompanion) || !x.isRunning) && x.packageId && x.installedVersion && x.availableVersion);
  if (!chosen.length) return notify('No eligible versions in this selection. Close the app or rescan.');
  const approved = chosen.map(x => ({ id: x.packageId, installed: x.installedVersion, offered: x.availableVersion, exePath: x.exePath, observedExeVersion: x.observedExeVersion }));
  const description = chosen.map(x => `${x.name} · ${x.packageId} · ${x.installedVersion} → ${x.availableVersion}${x.isRunning ? ' · OPEN' : ''}${x.isCompanion ? `\nUCC file · ${x.exePath || 'unavailable'} · ${x.observedExeVersion || 'version unknown'}` : ''}`).join('\n');
  checkingApproval.value = true;
  try {
    if (!(await askConfirm(`${description}\n\n${allowOpen ? 'Open applications may close or restart. Running UCC companions will still be skipped.' : 'Applications detected as open will be skipped.'}`, 'Review WinGet updates'))) return;
    if (current !== generation || !ready.value || allowOpen !== includeRunning.value) return;
    const r = await api('/api/setup/system-updates/apply', { approved, includeRunning: allowOpen });
    notify(r?.message || 'Check update details.', !r?.ok);
    if (r?.job) job.value = r.job;
    if (r?.started) ensurePolling();
  } finally { checkingApproval.value = false; }
}
function updateAllSafe() { return submitUpdates(items.value); }
function updateSelected() { return submitUpdates(items.value.filter(x => selectedIds.value.includes(x.packageId))); }
function updateSingle(item) { return submitUpdates([item]); }

async function cancelQueue() {
  const r = await api('/api/setup/system-updates/cancel', {});
  notify(r?.message || 'Stopping update queue…');
}

async function rebuildPythonAudioVenv() {
  if (!(await askConfirm('Atomically upgrade or rebuild the isolated Audio Analyzer venv onto Python 3.15+ with the latest librosa, scipy & soundfile wheels? Your existing venv stays untouched until verification passes.', 'Upgrade Python 3.15+ Audio Analyzer Venv'))) return;
  rebuildingVenv.value = true;
  try {
    notify('Building & verifying isolated Python 3.15+ Audio Analyzer venv…');
    const r = await api('/api/setup/audio-analyzer/rebuild', { forceRebuild: true });
    notify(r?.message || 'Audio Analyzer Python 3.15+ venv ready!', !r?.ok);
    window.dispatchEvent(new CustomEvent('ucc-refresh-companions'));
  } catch (err) {
    notify(`Audio Analyzer venv upgrade failed: ${err?.message || err}`, true);
  } finally {
    rebuildingVenv.value = false;
  }
}

onMounted(() => {
  scanSystemUpdates(false);
});

onUnmounted(stopPolling);
</script>

<template>
  <div class="card accent-cyan" style="margin-bottom:14px;">
    <div class="card-title">
      <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
        <BreezeIcon name="download" :size="15" />
        <span>Windows apps · WinGet</span>
        <span v-if="scanData && !scanning" class="badge" :class="ready ? 'badge-cyan' : 'badge-amber'">
          {{ ready ? (scanData.totalCount || 0) + ' available via WinGet' : 'WinGet unavailable · ' + (scanData.scanStatus || 'unknown') }}
        </span>
        <span v-if="ready && scanData?.safeCount > 0" class="badge badge-emerald">
          {{ scanData.safeCount }} without an active process
        </span>
        <span v-if="ready && scanData?.runningCount > 0" class="badge badge-indigo">
          {{ scanData.runningCount }} Currently Open
        </span>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-purple" :disabled="rebuildingVenv || job?.running" @click="rebuildPythonAudioVenv">
          <BreezeIcon name="sparkles" :size="12" /> {{ rebuildingVenv ? 'Upgrading Python 3.15+ Venv…' : '1-Click Upgrade Python 3.15+ Audio Venv' }}
        </button>
        <button class="btn btn-sm btn-cyan" :disabled="scanning || job?.running" @click="scanSystemUpdates(true)">
          <BreezeIcon name="refresh" :size="12" /> {{ scanning ? 'Scanning PC…' : 'Check WinGet' }}
        </button>
        <button
          v-if="ready && (includeRunning ? scanData.totalCount : scanData.safeCount) > 0 && !job?.running" :disabled="checkingApproval"
          class="btn btn-sm btn-emerald"
          @click="updateAllSafe"
        >
          <BreezeIcon name="check-circle" :size="12" /> {{ includeRunning ? 'Review all updates' : 'Update safe selection' }} ({{ includeRunning ? scanData.totalCount : scanData.safeCount }})
        </button>
        <button v-if="selectedIds.length > 0 && !job?.running" class="btn btn-sm btn-amber" @click="updateSelected">
          Update Selected ({{ selectedIds.length }})
        </button>
        <button v-if="job?.running" class="btn btn-sm btn-rose" @click="cancelQueue">
          <BreezeIcon name="square" :size="12" /> Stop Queue
        </button>
      </div>
    </div>

    <div class="card-sub">
      WinGet checks its own source. Portable apps and unknown versions may require manual checks.
      <span v-if="scanData?.scannedAt"> · {{ scanData.scannedAt }}</span>
      <span v-if="scanData && !ready && !scanning"> · {{ scanData.message }}</span>
    </div>

    <div v-if="job?.running || (job?.logs?.length && job?.total > 0)" style="margin-top:10px;padding:10px;background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:9px;">
      <div style="display:flex;justify-content:space-between;align-items:center;font-size:12px;margin-bottom:6px;">
        <strong>{{ job.running ? `Upgrading ${job.currentName || job.currentPackageId} (${job.completed}/${job.total})…` : `Last Update Queue Finished (${job.completed}/${job.total})` }}</strong>
        <span class="badge badge-cyan">{{ job.pct || 0 }}%</span>
      </div>
      <div style="height:6px;background:rgba(255,255,255,0.08);border-radius:999px;overflow:hidden;margin-bottom:8px;">
        <div :style="{ width: `${job.pct || 0}%`, height: '100%', background: 'var(--accent-emerald)', transition: 'width 0.25s ease' }" />
      </div>
      <div style="max-height:110px;overflow-y:auto;font-family:monospace;font-size:11px;opacity:0.86;display:flex;flex-direction:column;gap:2px;">
        <div v-for="(ln, idx) in (job.logs || []).slice(-10)" :key="idx">{{ ln }}</div>
      </div>
    </div>

    <div v-if="(scanData?.totalCount || 0) > 0" style="margin-top:10px;">
      <div style="display:flex;gap:8px;align-items:center;flex-wrap:wrap;margin-bottom:8px;">
        <button class="chip" :class="{ active: categoryFilter === 'all' }" @click="categoryFilter = 'all'">
          All ({{ items.length }})
        </button>
        <button class="chip" :class="{ active: categoryFilter === 'safe' }" @click="categoryFilter = 'safe'">
          Safe Ready ({{ scanData.safeCount }})
        </button>
        <button
          v-for="cat in categories"
          :key="cat.name"
          class="chip"
          :class="{ active: categoryFilter === cat.name }"
          @click="categoryFilter = cat.name"
        >
          {{ cat.name }} ({{ cat.count }})
        </button>
        <input
          v-model="search"
          class="input"
          style="max-width:230px;padding:4px 8px;font-size:11.5px;margin-left:auto;"
          placeholder="Filter program or winget ID…"
        />
        <label style="font-size:11.5px;display:flex;align-items:center;gap:5px;cursor:pointer;">
          <input v-model="includeRunning" type="checkbox" /> Include Open Apps
        </label>
        <button class="btn btn-sm btn-indigo" @click="selectAllVisibleSafe">Select Visible</button>
      </div>

      <div style="overflow-x:auto;max-height:310px;overflow-y:auto;">
        <table class="data-table">
          <thead>
            <tr>
              <th style="width:28px;"></th>
              <th>Program</th>
              <th>Category</th>
              <th>Installed &rarr; Latest</th>
              <th>State</th>
              <th style="text-align:right;">Action</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="it in filteredItems" :key="it.packageId">
              <td>
                <input type="checkbox" :checked="isSelected(it.packageId)" @change="toggleSelect(it.packageId)" />
              </td>
              <td>
                <strong>{{ it.name }}</strong>
                <div style="font-family:monospace;font-size:10.5px;opacity:0.72;">{{ it.packageId }}</div>
              </td>
              <td>
                <span class="badge" :class="it.isCompanion ? 'badge-emerald' : 'badge-indigo'">{{ it.category }}</span>
              </td>
              <td>
                <code>{{ it.installedVersion }}</code>
                <span class="badge badge-gold" style="margin-left:6px;">&rarr; {{ it.availableVersion }}</span>
              </td>
              <td>
                <span v-if="it.isRunning" class="badge badge-amber" :title="it.runningNote">Open Now</span>
                <span v-else class="badge badge-emerald">No process detected</span>
              </td>
              <td style="text-align:right;">
                <button class="btn btn-sm btn-cyan" :disabled="job?.running" @click="updateSingle(it)">
                  Update
                </button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  </div>
</template>
