<script setup>
import { ref, computed, onMounted } from 'vue';
import { api, notify } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  displayMode: { type: String, default: 'all' } // all | path_doctor_only | portability_only
});

const emit = defineEmits(['profile-changed', 'preview-blueprint-diff']);

const loading = ref(false);
const state = ref(null);

const scanBusy = ref(false);
const lastScanResult = ref(null);

const portableBusy = ref(false);
const apoBusy = ref(false);
const apoBindingsDraft = ref({});

const vramBusy = ref(false);
const luduBusy = ref(false);
const luduTimeMachineOpen = ref(false);
const luduBackups = ref([]);
const luduBackupsNote = ref('');
const hdrSyncBusy = ref(false);

const newRosterGame = ref('');
const rosterBusy = ref(false);

// Friend Blueprint & Cross-PC Encrypted Sync modals/inputs
const blueprintModalOpen = ref(false);
const blueprintImportText = ref('');
const blueprintBusy = ref(false);

const syncPassphrase = ref('');
const syncIncludeSaves = ref(true);
const syncBusy = ref(false);
const syncFileInput = ref(null);

const cfg = computed(() => state.value?.config || {});
const drives = computed(() => state.value?.storageAndVolumes?.drives || []);
const apo = computed(() => state.value?.equalizerApoStudio || {});
const aiHub = computed(() => state.value?.localAiHub || {});
const vramGuard = computed(() => state.value?.vramWatchdog || {});
const ludu = computed(() => state.value?.ludusaviAndSaves || {});
const comp = computed(() => state.value?.competitiveRoster || {});
const portable = computed(() => state.value?.portableMode || {});

const pathFindings = computed(() => {
  if (lastScanResult.value?.findings) return lastScanResult.value.findings;
  return state.value?.pathDoctor?.findings || [];
});

async function loadStatus(force = false) {
  loading.value = true;
  try {
    const modeParam = encodeURIComponent(props.displayMode || 'all');
    const r = await api(`/api/wave7/status?mode=${modeParam}${force ? '&refresh=1' : ''}`);
    if (r?.ok) {
      state.value = r;
      const draft = {};
      for (const ep of (r.equalizerApoStudio?.endpoints || [])) {
        draft[ep.guid] = ep.assignedInclude || '';
      }
      apoBindingsDraft.value = draft;
    }
  } catch (err) {
    notify(`Portability Studio load error: ${err?.message || err}`, true);
  } finally {
    loading.value = false;
  }
}

async function saveConfigPatch(patch) {
  try {
    const r = await api('/api/wave7/config', patch);
    if (r?.ok) {
      if (state.value && r.config) state.value.config = r.config;
      notify(r.message || 'Saved Portability & Self-Healing setting.');
      emit('profile-changed');
    }
  } catch (err) {
    notify(err?.message || 'Failed to update Wave 7 config.', true);
  }
}

async function runPathDoctor(autoHeal = true) {
  scanBusy.value = true;
  try {
    const r = await api('/api/wave7/path-doctor/scan', { autoHeal });
    if (r?.ok) {
      lastScanResult.value = r;
      notify(r.message || 'Path Doctor scan complete.');
      await loadStatus();
      emit('profile-changed');
    } else {
      notify(r?.message || 'Path Doctor scan failed.', true);
    }
  } finally {
    scanBusy.value = false;
  }
}

async function toggleDriveManualWake(driveRoot, allowWake) {
  const letter = String(driveRoot || '').slice(0, 2).toUpperCase();
  const current = new Set((state.value?.storageAndVolumes?.manualWakeAllowedDrives || []).map(x => String(x).slice(0, 2).toUpperCase()));
  if (allowWake) current.add(letter);
  else current.delete(letter);
  await saveConfigPatch({ manualWakeAllowedDrives: Array.from(current) });
  await loadStatus();
}

async function togglePortableMode(enabled, dualMerge) {
  portableBusy.value = true;
  try {
    const r = await api('/api/wave7/portable-mode', { enabled, dualLibraryMerge: dualMerge });
    notify(r?.message || 'Updated Portable SSD/USB Mode.', !r?.ok);
    await loadStatus();
    emit('profile-changed');
  } finally {
    portableBusy.value = false;
  }
}

async function bindDualPinkMics() {
  apoBusy.value = true;
  try {
    const r = await api('/api/wave7/eq-apo/bind-dual-mics', {});
    notify(r?.message || 'Dual Pink Mics bound in Equalizer APO.', !r?.ok);
    await loadStatus();
  } finally {
    apoBusy.value = false;
  }
}

async function applyPerDeviceEq() {
  apoBusy.value = true;
  try {
    const r = await api('/api/wave7/eq-apo/apply-per-device', { bindings: apoBindingsDraft.value });
    notify(r?.message || 'Applied per-device Equalizer APO bindings.', !r?.ok);
    await loadStatus();
  } finally {
    apoBusy.value = false;
  }
}

async function freeAiVramNow() {
  vramBusy.value = true;
  try {
    const r = await api('/api/wave7/local-ai/unload-vram', {});
    notify(r?.message || 'Freed Local AI GPU VRAM.', !r?.ok);
    await loadStatus();
  } finally {
    vramBusy.value = false;
  }
}

async function syncLudusaviNow() {
  luduBusy.value = true;
  try {
    const r = await api('/api/wave7/ludusavi/sync', {});
    notify(r?.message || 'Synchronized Ludusavi config.yaml.', !r?.ok);
    await loadStatus();
  } finally {
    luduBusy.value = false;
  }
}

async function backupAllLudusaviSavesNow() {
  luduBusy.value = true;
  try {
    const r = await api('/api/wave7/ludusavi/backup-now', {});
    notify(r?.message || 'Completed Ludusavi --api save backup pass.', !r?.ok);
    await loadStatus();
    if (luduTimeMachineOpen.value) {
      const cat = await api('/api/wave7/ludusavi/backups').catch(() => null);
      if (cat) {
        luduBackups.value = cat.games || cat.items || [];
        luduBackupsNote.value = cat.message || '';
      }
    }
  } finally {
    luduBusy.value = false;
  }
}

async function toggleLudusaviTimeMachine() {
  if (luduTimeMachineOpen.value) {
    luduTimeMachineOpen.value = false;
    return;
  }
  luduTimeMachineOpen.value = true;
  luduBusy.value = true;
  try {
    const r = await api('/api/wave7/ludusavi/backups');
    luduBackups.value = r?.games || r?.items || [];
    luduBackupsNote.value = r?.message || '';
    if (r && !r.ok) notify(r.message || 'Could not load Ludusavi Save Time-Machine.', true);
  } finally {
    luduBusy.value = false;
  }
}

async function restoreLatestLudusaviSave(g) {
  const gameName = g?.gameName || g?.name || '';
  if (!gameName) return;
  if (!(await askConfirm(`Restore latest Ludusavi save snapshot for "${gameName}"?`, 'Restore Game Save Snapshot'))) return;
  luduBusy.value = true;
  try {
    const r = await api('/api/wave7/ludusavi/restore', { gameName });
    notify(r?.message || `Restored latest save backup for ${gameName}.`, !r?.ok);
    await loadStatus();
  } finally {
    luduBusy.value = false;
  }
}

async function importRescuedSaves(sourcePath) {
  luduBusy.value = true;
  try {
    const r = await api('/api/wave7/ludusavi/import-rescued', { sourcePath });
    notify(r?.message || 'Imported rescued save files into Save Vault.', !r?.ok);
    await loadStatus();
  } finally {
    luduBusy.value = false;
  }
}

async function addCompetitiveGame() {
  const g = newRosterGame.value.trim();
  if (g.length < 2) return;
  const next = Array.from(new Set([...(comp.value.roster || []), g]));
  newRosterGame.value = '';
  await saveRoster(next);
}

async function removeCompetitiveGame(name) {
  const next = (comp.value.roster || []).filter(g => g !== name);
  await saveRoster(next);
}

async function saveRoster(games) {
  rosterBusy.value = true;
  try {
    const r = await api('/api/wave7/competitive/roster', { games });
    notify(r?.message || 'Updated Competitive High-Hz Roster.', !r?.ok);
    await loadStatus();
  } finally {
    rosterBusy.value = false;
  }
}

async function syncAllEnginesHdrNits() {
  hdrSyncBusy.value = true;
  try {
    const r = await api('/api/wave7/hdr/sync-all-engines', {});
    notify(r?.message || 'Synchronized HDR Peak Nits across all engines.', !r?.ok);
  } finally {
    hdrSyncBusy.value = false;
  }
}

function downloadBlob(bytesOrText, fileName, mime) {
  const blob = new Blob([bytesOrText], { type: mime });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  document.body.appendChild(a);
  a.click();
  document.body.removeChild(a);
  setTimeout(() => URL.revokeObjectURL(url), 1500);
}

async function exportFriendBlueprint() {
  blueprintBusy.value = true;
  try {
    const r = await api('/api/wave7/blueprint/export');
    if (r?.ok && r.blueprintJson) {
      downloadBlob(r.blueprintJson, r.fileName || 'UCC-Friend-Blueprint.ucc-blueprint.json', 'application/json');
      notify('Downloaded sanitized zero-secret Friend Blueprint (.ucc-blueprint.json)!');
    }
  } finally {
    blueprintBusy.value = false;
  }
}

async function importFriendBlueprint() {
  if (!blueprintImportText.value.trim()) return;
  blueprintBusy.value = true;
  try {
    const r = await api('/api/wave7/blueprint/import', { blueprintJson: blueprintImportText.value });
    notify(r?.message || 'Imported Friend Blueprint.', !r?.ok);
    if (r?.ok) {
      blueprintModalOpen.value = false;
      blueprintImportText.value = '';
      await loadStatus();
    }
  } finally {
    blueprintBusy.value = false;
  }
}

async function exportEncryptedCrossPcSync() {
  syncBusy.value = true;
  try {
    const r = await api('/api/wave7/cross-pc-sync/export', {
      passphrase: syncPassphrase.value,
      includeSaves: syncIncludeSaves.value
    });
    if (r?.ok && r.base64) {
      const binStr = atob(r.base64);
      const bytes = new Uint8Array(binStr.length);
      for (let i = 0; i < binStr.length; i++) bytes[i] = binStr.charCodeAt(i);
      downloadBlob(bytes, r.fileName || 'UCC-CrossPC-Sync.ucc-sync', 'application/octet-stream');
      notify(r.message || 'Exported encrypted Cross-PC Sync bundle!');
    } else {
      notify(r?.message || 'Export failed.', true);
    }
  } finally {
    syncBusy.value = false;
  }
}

function triggerSyncFilePick() {
  syncFileInput.value?.click();
}

async function onSyncFileChosen(ev) {
  const file = ev.target?.files?.[0];
  if (!file) return;
  syncBusy.value = true;
  try {
    const buf = await file.arrayBuffer();
    const bytes = new Uint8Array(buf);
    let binary = '';
    const chunk = 0x8000;
    for (let i = 0; i < bytes.length; i += chunk) {
      binary += String.fromCharCode(...bytes.subarray(i, i + chunk));
    }
    const base64 = btoa(binary);
    const r = await api('/api/wave7/cross-pc-sync/import', {
      passphrase: syncPassphrase.value,
      base64
    });
    notify(r?.message || 'Cross-PC Sync import finished.', !r?.ok);
    if (r?.ok) await loadStatus();
  } catch (err) {
    notify(`Import failed: ${err?.message || err}`, true);
  } finally {
    syncBusy.value = false;
    if (ev.target) ev.target.value = '';
  }
}

onMounted(() => {
  loadStatus();
});
</script>

<template>
  <div class="wave7-studio-wrap">
    <!-- 1. UNIVERSAL PATH DOCTOR, VOLUME GUID SHIELD & ZERO-ADMIN STORAGE HEALTH -->
    <div v-if="props.displayMode !== 'portability_only'" class="card accent-emerald" style="margin-bottom:16px;">
      <div class="card-title">
        <span style="display:flex;align-items:center;gap:7px;">
          <BreezeIcon name="shield" :size="15" />
          <span>Universal Path Doctor, Physical Volume GUID Shield &amp; Sleeping HDD Guard</span>
        </span>
        <div class="btn-row" style="flex-wrap:wrap;">
          <span class="badge badge-emerald">{{ drives.length }} Drive(s) Tracked by GUID</span>
          <button class="btn btn-sm btn-emerald" :disabled="scanBusy" @click="runPathDoctor(true)">
            <BreezeIcon name="sparkles" :size="11" />
            {{ scanBusy ? 'Scanning NTFS FileIds…' : 'Scan & Auto-Heal Moved Paths Now' }}
          </button>
          <button class="btn btn-sm btn-cyan" :disabled="loading" @click="loadStatus(true)">
            <BreezeIcon name="refresh" :size="11" /> Refresh
          </button>
        </div>
      </div>
      <div class="card-sub">
        Zero hardcoded drive paths: tracks physical <code>\\?\Volume{GUID}\</code> mounts so drive-letter changes heal in &lt;50 ms, matches renamed/moved folders via 64-bit NTFS <code>FileId</code> + 12 KB <code>XxHash64</code> fingerprints, repairs broken Desktop/Start Menu <code>.lnk</code> shortcuts, and detects mechanical HDDs via zero-admin Win32 <code>SeekPenalty</code> without waking sleeping platters.
      </div>

      <div class="grid-2" style="margin-bottom:10px;">
        <div class="setting-row">
          <div>
            <div class="setting-label">Auto-Heal Moved Folders, Drive Letters &amp; Shortcuts on Boot</div>
            <div class="setting-hint">Runs silently in background (&lt;40 ms) and pops up only when a broken path is healed</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="cfg.autoHealPathsOnBoot !== false" @change="saveConfigPatch({ autoHealPathsOnBoot: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Zero-Admin NVMe Thermal Watchdog ({{ cfg.nvmeThermalAlertThresholdC || 70 }} °C)</div>
            <div class="setting-hint">Reads kernel <code>IOCTL_STORAGE_QUERY_PROPERTY</code> temperature with 0 UAC prompts</div>
          </div>
          <div style="display:flex;align-items:center;gap:8px;">
            <input
              type="range"
              min="55"
              max="85"
              step="1"
              style="width:95px;"
              :value="cfg.nvmeThermalAlertThresholdC || 70"
              @change="saveConfigPatch({ nvmeThermalAlertThresholdC: Number($event.target.value) })"
            />
            <label class="switch">
              <input type="checkbox" :checked="cfg.nvmeThermalWatchdogEnabled !== false" @change="saveConfigPatch({ nvmeThermalWatchdogEnabled: $event.target.checked })" />
              <span class="slider-tog"></span>
            </label>
          </div>
        </div>
      </div>

      <!-- LIVE DRIVE HARDWARE & SEEK-PENALTY TABLE -->
      <div v-if="drives.length" style="overflow-x:auto;margin-bottom:8px;">
        <table style="width:100%;border-collapse:collapse;font-size:11.5px;">
          <thead>
            <tr style="text-align:left;color:var(--text-muted);border-bottom:1px solid var(--border);">
              <th style="padding:5px 8px;">Drive</th>
              <th style="padding:5px 8px;">Media Type (Win32 IOCTL)</th>
              <th style="padding:5px 8px;">Free / Capacity</th>
              <th style="padding:5px 8px;">Temp</th>
              <th style="padding:5px 8px;">Sleep Shield</th>
              <th style="padding:5px 8px;">Physical Volume GUID</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="d in drives" :key="d.driveRoot" style="border-bottom:1px solid rgba(255,255,255,0.05);">
              <td style="padding:6px 8px;">
                <strong>{{ d.driveRoot }}</strong>
                <span v-if="d.volumeLabel" style="color:var(--text-muted);margin-left:5px;">({{ d.volumeLabel }})</span>
              </td>
              <td style="padding:6px 8px;">
                <span class="badge" :class="d.isMechanicalHdd ? 'badge-gold' : 'badge-cyan'">
                  {{ d.isMechanicalHdd ? 'Mechanical HDD (SeekPenalty)' : 'NVMe / SSD (0 SeekPenalty)' }}
                </span>
              </td>
              <td style="padding:6px 8px;">{{ d.freeGb }} GB / {{ d.totalGb }} GB</td>
              <td style="padding:6px 8px;">
                <span v-if="d.temperatureCelsius != null" class="badge" :class="d.temperatureCelsius >= (cfg.nvmeThermalAlertThresholdC || 70) ? 'badge-rose' : 'badge-emerald'">
                  {{ d.temperatureCelsius }} °C
                </span>
                <span v-else style="color:var(--text-muted);">Sleep-Safe / N/A</span>
              </td>
              <td style="padding:6px 8px;">
                <template v-if="d.isMechanicalHdd">
                  <span class="badge" :class="d.sleepProtected ? 'badge-emerald' : 'badge-gold'" style="margin-right:6px;">
                    {{ d.sleepProtected ? 'Protected (No Spin-Up)' : 'Wake Allowed' }}
                  </span>
                  <button
                    class="btn btn-sm"
                    :class="d.sleepProtected ? 'btn-amber' : 'btn-emerald'"
                    style="padding:1px 7px;font-size:10.5px;"
                    @click="toggleDriveManualWake(d.driveRoot, d.sleepProtected)"
                  >
                    {{ d.sleepProtected ? 'Allow Wake' : 'Protect Sleep' }}
                  </button>
                </template>
                <span v-else style="color:var(--text-emerald);">Always Instant</span>
              </td>
              <td style="padding:6px 8px;font-family:monospace;font-size:10.5px;color:var(--text-muted);">
                {{ d.volumeGuid || '—' }}
              </td>
            </tr>
          </tbody>
        </table>
      </div>

      <div v-if="lastScanResult" style="font-size:11.5px;padding:7px 10px;border-radius:8px;background:var(--surface-row);display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <span>
          <BreezeIcon name="check-circle" :size="12" style="display:inline;vertical-align:-2px;margin-right:4px;color:var(--text-emerald);" />
          <strong>{{ lastScanResult.message }}</strong>
          ({{ lastScanResult.indexedFolders || 0 }} folders fingerprinted • {{ lastScanResult.scannedVaults || 0 }} vaults)
        </span>
        <span class="badge badge-emerald">{{ lastScanResult.healedCount || 0 }} Healed</span>
      </div>

      <div v-if="pathFindings.length" style="margin-top:8px;max-height:150px;overflow-y:auto;display:flex;flex-direction:column;gap:5px;">
        <div v-for="f in pathFindings" :key="f.id" style="font-size:11.5px;padding:6px 9px;border-radius:7px;background:var(--surface-row);display:flex;justify-content:space-between;align-items:center;gap:8px;">
          <div style="min-width:0;flex:1;">
            <span class="badge badge-cyan" style="margin-right:6px;">{{ f.domain }}</span>
            <strong>{{ f.itemName }}</strong>:
            <code style="color:var(--text-amber);">{{ f.oldPath }}</code>
            <span v-if="f.newPath"> → <code style="color:var(--text-emerald);">{{ f.newPath }}</code></span>
          </div>
          <span class="badge" :class="f.healed ? 'badge-emerald' : 'badge-gold'">
            {{ f.healed ? `Healed (${f.matchMethod})` : f.matchMethod }}
          </span>
        </div>
      </div>
    </div>

    <template v-if="props.displayMode !== 'path_doctor_only'">
    <!-- 2. ZERO-CONFIG MULTI-CACHE LOCAL AI HUB, GGUF 4KB VRAM MATH & 0-MB GAME-LAUNCH UNLOADER -->
    <div class="card accent-cyan" style="margin-bottom:16px;">
      <div class="card-title">
        <span style="display:flex;align-items:center;gap:7px;">
          <BreezeIcon name="cpu" :size="15" />
          <span>Zero-Config Local AI Model Hub &amp; Instant 0-MB Game-Launch GPU VRAM Guard</span>
        </span>
        <div class="btn-row" style="flex-wrap:wrap;">
          <span v-if="aiHub.gpuName" class="badge badge-cyan">{{ aiHub.gpuName }} ({{ aiHub.gpuVramGb }} GB • Safe Budget {{ aiHub.safeVramBudgetGb }} GB)</span>
          <span class="badge badge-emerald">{{ aiHub.totalDiscovered || 0 }} Local Model(s)</span>
          <button class="btn btn-sm btn-amber" :disabled="vramBusy" @click="freeAiVramNow">
            <BreezeIcon name="zap" :size="11" />
            {{ vramBusy ? 'Evicting VRAM…' : 'Free 100% AI GPU VRAM Now' }}
          </button>
        </div>
      </div>
      <div class="card-sub">
        Zero-copy auto-discovery across <code>GameTools\LocalAI</code>, <code>ExtraAiModelDirs</code>, HuggingFace, LM Studio, <code>LLAMA_CACHE</code> &amp; Ollama with 4 KB GGUF header VRAM calculation — and instant 100% GPU VRAM eviction (+ automatic Cloud Turbo Copilot handoff) the moment any 3D game launches.
      </div>

      <div class="grid-2" style="margin-bottom:10px;">
        <div class="setting-row">
          <div>
            <div class="setting-label">Auto-Unload 100% Local AI VRAM When Any 3D Game Starts</div>
            <div class="setting-hint">{{ vramGuard.lastNote || 'Calls llama-server /models/unload + Ollama keep_alive:0 automatically' }}</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="cfg.autoUnloadAiVramOnGameLaunch !== false" @change="saveConfigPatch({ autoUnloadAiVramOnGameLaunch: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Also Park <code>llama-server</code> Process on Game Launch</div>
            <div class="setting-hint">Frees the final ~420 MB Vulkan driver context so games get 100.0% of VRAM</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="cfg.fullStopLlamaSubprocessOnGameLaunch !== false" @change="saveConfigPatch({ fullStopLlamaSubprocessOnGameLaunch: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
      </div>

      <div v-if="(aiHub.models || []).length" style="overflow-x:auto;">
        <table style="width:100%;border-collapse:collapse;font-size:11.5px;">
          <thead>
            <tr style="text-align:left;color:var(--text-muted);border-bottom:1px solid var(--border);">
              <th style="padding:5px 8px;">Model File</th>
              <th style="padding:5px 8px;">Source</th>
              <th style="padding:5px 8px;">Arch / Quant</th>
              <th style="padding:5px 8px;">Weights</th>
              <th style="padding:5px 8px;">Est. VRAM (4K / 16K Ctx)</th>
              <th style="padding:5px 8px;">GPU Fit</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="m in aiHub.models" :key="m.fullPath" style="border-bottom:1px solid rgba(255,255,255,0.05);">
              <td style="padding:6px 8px;">
                <strong>{{ m.fileName }}</strong>
                <div style="font-size:10px;color:var(--text-muted);font-family:monospace;">{{ m.fullPath }}</div>
              </td>
              <td style="padding:6px 8px;"><span class="badge badge-purple">{{ m.ecosystem }}</span></td>
              <td style="padding:6px 8px;">{{ m.architecture }} • <code>{{ m.quantization }}</code></td>
              <td style="padding:6px 8px;">{{ m.fileSizeGb }} GB</td>
              <td style="padding:6px 8px;">
                <strong>{{ m.estimatedVram4kCtxGb }} GB</strong> / {{ m.estimatedVram16kCtxGb }} GB
              </td>
              <td style="padding:6px 8px;">
                <span v-if="m.isOptimalForCurrentGpu" class="badge badge-emerald">★ Optimal Default</span>
                <span v-else-if="m.fitsCurrentGpu80Pct" class="badge badge-cyan">Fits 82% Budget</span>
                <span v-else class="badge badge-gold">Needs {{ m.minRecommendedGpuVramGb }}+ GB</span>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- 3. NATIVE MULTI-DEVICE EQUALIZER APO STUDIO & DUAL PINK MIC AUTO-BIND -->
    <div class="card accent-gold" style="margin-bottom:16px;">
      <div class="card-title">
        <span style="display:flex;align-items:center;gap:7px;">
          <BreezeIcon name="headphones" :size="15" />
          <span>Native Multi-Device Equalizer APO Studio &amp; Dual Rear/Front Pink Mic Auto-Bind</span>
        </span>
        <div class="btn-row" style="flex-wrap:wrap;">
          <span class="badge" :class="apo.installed ? 'badge-emerald' : 'badge-gold'">
            {{ apo.installed ? 'Equalizer APO Active' : 'Equalizer APO Optional' }}
          </span>
          <span v-if="apo.installed" class="badge" :class="apo.bothPinkMicsCovered ? 'badge-emerald' : 'badge-amber'">
            {{ apo.bothPinkMicsCovered ? 'Rear + Front Pink Mics Bound ✓' : 'Single Mic Bound' }}
          </span>
          <button v-if="apo.installed" class="btn btn-sm btn-emerald" :disabled="apoBusy" @click="bindDualPinkMics">
            <BreezeIcon name="mic" :size="11" />
            {{ apoBusy ? 'Binding…' : 'Bind Both Rear & Front Pink Mics' }}
          </button>
          <button v-if="apo.installed && (apo.endpoints || []).length" class="btn btn-sm btn-cyan" :disabled="apoBusy" @click="applyPerDeviceEq">
            <BreezeIcon name="save" :size="11" /> Apply Simultaneous Per-Device EQ
          </button>
        </div>
      </div>
      <div class="card-sub">
        Uses Equalizer APO native <code>Device: &lt;Name&gt;; &lt;GUID&gt;</code> blocks so Headphone EQ, Speakers/TV EQ, and Studio Mic RNNoise/Gate curves stay active simultaneously with <strong>0 ms switching lag</strong> — and binds both Rear &amp; Front Pink Realtek mic jacks automatically.
      </div>

      <div class="setting-row" style="margin-bottom:8px;">
        <div>
          <div class="setting-label">Auto-Keep Both Rear &amp; Front Pink Microphones Bound on Boot</div>
          <div class="setting-hint">Active Headphone Curve: <code>{{ apo.activeHeadphoneEqFile || 'mmx330pro-active.txt' }}</code> • Active Mic Curve: <code>{{ apo.activeMicEqFile || 'mmx330pro-mic.txt' }}</code></div>
        </div>
        <label class="switch">
          <input type="checkbox" :checked="cfg.autoBindDualPinkMicsInApo !== false" @change="saveConfigPatch({ autoBindDualPinkMicsInApo: $event.target.checked })" />
          <span class="slider-tog"></span>
        </label>
      </div>

      <div v-if="(apo.endpoints || []).length" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(300px,1fr));gap:8px;">
        <div v-for="ep in apo.endpoints" :key="ep.id" style="background:var(--surface-row);padding:8px 10px;border-radius:8px;display:flex;justify-content:space-between;align-items:center;gap:8px;">
          <div style="min-width:0;flex:1;">
            <div style="font-size:12px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
              <span class="badge" :class="ep.flow === 'Capture' ? 'badge-purple' : 'badge-cyan'" style="margin-right:5px;">{{ ep.flow }}</span>
              {{ ep.name }}
            </div>
            <div style="font-size:10px;color:var(--text-muted);font-family:monospace;">
              {{ ep.guid }} • {{ ep.apoHooked ? 'APO Hooked ✓' : 'Direct WASAPI' }}
            </div>
          </div>
          <select class="select" style="max-width:165px;font-size:11px;" v-model="apoBindingsDraft[ep.guid]">
            <option value="">Bypass / Flat (0 dB)</option>
            <option v-for="fn in (apo.availableIncludeFiles || [])" :key="fn" :value="fn">{{ fn }}</option>
          </select>
        </div>
      </div>
    </div>

    <!-- 4. ZERO-FOOTPRINT PORTABLE SSD MODE, FRIEND BLUEPRINT & ENCRYPTED CROSS-PC SYNC -->
    <div class="grid-2" style="margin-bottom:16px;">
      <div class="card accent-purple">
        <div class="card-title">
          <span style="display:flex;align-items:center;gap:7px;">
            <BreezeIcon name="folder" :size="15" />
            <span>Zero-Footprint Portable SSD Mode &amp; Friend Blueprint</span>
          </span>
          <span class="badge" :class="portable.enabled ? 'badge-emerald' : 'badge-cyan'">
            {{ portable.enabled ? 'Portable USB Active' : 'Desktop Mode' }}
          </span>
        </div>
        <div class="card-sub">
          Plug an external NVMe/USB drive into any PC via <code>Start-UCC-Portable.cmd</code> (leaves 0 AppData trace on host exit) — or share a zero-secret <code>.ucc-blueprint.json</code> preset with friends.
        </div>

        <div class="setting-row">
          <div>
            <div class="setting-label">Zero-Footprint Portable SSD / USB Mode</div>
            <div class="setting-hint">Isolates WebView2 UDF to auto-wiped temp &amp; uses portable Ludusavi YAML</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="!!portable.enabled" :disabled="portableBusy" @change="togglePortableMode($event.target.checked, portable.dualLibraryMerge !== false)" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Dual Host + Portable Library Merge</div>
            <div class="setting-hint">Shows portable SSD games/films alongside the host PC's installed Steam/Epic/GOG games</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="portable.dualLibraryMerge !== false" :disabled="portableBusy" @change="togglePortableMode(!!portable.enabled, $event.target.checked)" />
            <span class="slider-tog"></span>
          </label>
        </div>

        <div class="btn-row" style="margin-top:10px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-emerald" :disabled="blueprintBusy" @click="exportFriendBlueprint">
            <BreezeIcon name="download" :size="11" /> Export .ucc-blueprint.json (0 Secrets)
          </button>
          <button class="btn btn-sm btn-cyan" @click="blueprintModalOpen = !blueprintModalOpen">
            <BreezeIcon name="plus" :size="11" /> Import Friend Blueprint
          </button>
        </div>

        <div v-if="blueprintModalOpen" style="margin-top:10px;padding-top:10px;border-top:1px solid var(--border);">
          <textarea
            v-model="blueprintImportText"
            class="input"
            rows="4"
            style="width:100%;font-family:monospace;font-size:11px;margin-bottom:6px;"
            placeholder="Paste .ucc-blueprint.json contents here (local drive paths &amp; hardware stay 100% untouched)…"
          ></textarea>
          <div class="btn-row">
            <button class="btn btn-sm btn-purple" :disabled="blueprintBusy || !blueprintImportText.trim()" @click="emit('preview-blueprint-diff', blueprintImportText)">
              <BreezeIcon name="eye" :size="11" /> Preview Before -> After Diff
            </button>
            <button class="btn btn-sm btn-emerald" :disabled="blueprintBusy" @click="importFriendBlueprint">Apply Blueprint Directly</button>
            <button class="btn btn-sm btn-rose" @click="blueprintModalOpen = false">Cancel</button>
          </div>
        </div>
      </div>

      <div class="card accent-cyan">
        <div class="card-title">
          <span style="display:flex;align-items:center;gap:7px;">
            <BreezeIcon name="link" :size="15" />
            <span>AES-256-GCM Cross-PC Identity &amp; Save Sync</span>
          </span>
          <span class="badge badge-emerald">Hardware-Clean Split</span>
        </div>
        <div class="card-sub">
          Syncs watched movies/episodes, game journal, collections, taste weights &amp; recent Ludusavi save snapshots across your desktop, laptop, or living-room PC — <strong>never overwriting local drive letters, monitor nits, or audio GUIDs</strong>.
        </div>

        <div class="setting-row">
          <div>
            <div class="setting-label">Encryption Passphrase (PBKDF2-SHA256 + AES-256-GCM)</div>
            <div class="setting-hint">Used to encrypt &amp; authenticate your <code>.ucc-sync</code> bundle</div>
          </div>
          <input
            type="password"
            class="input"
            style="width:175px;padding:5px 9px;"
            v-model="syncPassphrase"
            placeholder="Passphrase (optional)"
          />
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Bundle Recent Ludusavi Save Snapshots (up to 24 MB)</div>
            <div class="setting-hint">Includes latest game save <code>.zip</code> backups alongside watch progress</div>
          </div>
          <label class="switch">
            <input type="checkbox" v-model="syncIncludeSaves" />
            <span class="slider-tog"></span>
          </label>
        </div>

        <div class="btn-row" style="margin-top:10px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-emerald" :disabled="syncBusy" @click="exportEncryptedCrossPcSync">
            <BreezeIcon name="download" :size="11" /> {{ syncBusy ? 'Encrypting…' : 'Export Encrypted .ucc-sync' }}
          </button>
          <button class="btn btn-sm btn-cyan" :disabled="syncBusy" @click="triggerSyncFilePick">
            <BreezeIcon name="folder" :size="11" /> Import .ucc-sync Bundle
          </button>
          <input ref="syncFileInput" type="file" accept=".ucc-sync,application/octet-stream" style="display:none;" @change="onSyncFileChosen" />
        </div>
      </div>
    </div>

    <!-- 5. LUDUSAVI AUTO-SYNC, RESCUED SAVE IMPORTER & MULTI-GAME 480HZ / ALL-ENGINE HDR SYNC -->
    <div class="grid-2" style="margin-bottom:16px;">
      <div class="card accent-lime">
        <div class="card-title">
          <span style="display:flex;align-items:center;gap:7px;">
            <BreezeIcon name="save" :size="15" />
            <span>Auto-Synced Ludusavi Vault &amp; Rescued Save Importer</span>
          </span>
          <div class="btn-row">
            <span class="badge badge-emerald">{{ ludu.backedUpGamesCount || 0 }} Games in Vault</span>
            <button class="btn btn-sm btn-emerald" :disabled="luduBusy" @click="syncLudusaviNow">
              <BreezeIcon name="refresh" :size="11" /> Sync config.yaml
            </button>
          </div>
        </div>
        <div class="card-sub">
          Automatically keeps Ludusavi <code>config.yaml</code> synchronized with your dynamic <code>PcProfile</code> game roots and <code>{{ ludu.saveBackupRoot || 'SaveBackups' }}</code> vault.
        </div>

        <div class="setting-row">
          <div>
            <div class="setting-label">Auto-Sync Ludusavi <code>config.yaml</code> on Startup</div>
            <div class="setting-hint" style="font-family:monospace;font-size:10.5px;">{{ ludu.configYamlPath }}</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="cfg.autoSyncLudusaviConfig !== false" @change="saveConfigPatch({ autoSyncLudusaviConfig: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>

        <div class="btn-row" style="margin-top:8px;flex-wrap:wrap;gap:6px;">
          <button class="btn btn-sm btn-emerald" :disabled="luduBusy" @click="backupAllLudusaviSavesNow">
            <BreezeIcon name="save" :size="11" /> {{ luduBusy ? 'Working…' : '1-Click Backup All Saves (--api)' }}
          </button>
          <button class="btn btn-sm btn-cyan" :class="luduTimeMachineOpen ? 'tab-active' : 'tab-idle'" :disabled="luduBusy" @click="toggleLudusaviTimeMachine">
            <BreezeIcon name="database" :size="11" /> {{ luduTimeMachineOpen ? 'Hide Save Time-Machine' : 'Browse Save Time-Machine' }}
          </button>
        </div>

        <div v-if="luduTimeMachineOpen" style="margin-top:8px;padding:8px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border);max-height:220px;overflow-y:auto;display:flex;flex-direction:column;gap:6px;">
          <div v-if="!luduBackups.length" style="font-size:11.5px;color:var(--text-muted);">
            {{ luduBackupsNote || 'No backed-up games found in Ludusavi Save Vault yet.' }}
          </div>
          <div
            v-for="g in luduBackups"
            :key="g.gameName || g.name"
            style="display:flex;justify-content:space-between;align-items:center;gap:8px;padding:5px 7px;border-radius:6px;background:var(--surface-card);font-size:11.5px;"
          >
            <div style="min-width:0;flex:1;">
              <strong>{{ g.gameName || g.name }}</strong>
              <div style="font-size:10.5px;color:var(--text-muted);">
                {{ g.backupCount || (g.backups?.length || 1) }} snapshot(s)
                <template v-if="g.totalBackupMb != null"> • {{ g.totalBackupMb }} MB</template>
                <template v-if="g.latestBackupWhen"> • {{ g.latestBackupWhen }}</template>
              </div>
            </div>
            <button class="btn btn-sm btn-amber" :disabled="luduBusy" @click="restoreLatestLudusaviSave(g)">
              <BreezeIcon name="undo" :size="11" /> Restore Latest
            </button>
          </div>
        </div>

        <div v-if="(ludu.rescuedSaveFolders || []).length" style="margin-top:8px;display:flex;flex-direction:column;gap:6px;">
          <div style="font-size:11px;color:var(--text-muted);font-weight:600;">Detected Rescued Save Folders in Protected Vaults:</div>
          <div
            v-for="rs in ludu.rescuedSaveFolders"
            :key="rs.sourcePath"
            style="background:var(--surface-row);padding:7px 10px;border-radius:8px;display:flex;justify-content:space-between;align-items:center;gap:8px;font-size:11.5px;"
          >
            <div>
              <strong>{{ rs.name }}</strong> ({{ rs.fileCount }} files • {{ rs.sizeMb }} MB)
              <div style="font-size:10px;color:var(--text-muted);font-family:monospace;">{{ rs.sourcePath }}</div>
            </div>
            <button
              class="btn btn-sm"
              :class="rs.alreadyImported ? 'btn-cyan' : 'btn-emerald'"
              :disabled="luduBusy"
              @click="importRescuedSaves(rs.sourcePath)"
            >
              {{ rs.alreadyImported ? 'Re-Sync to Vault ✓' : '1-Click Archive to Save Vault' }}
            </button>
          </div>
        </div>
      </div>

      <div class="card accent-gold">
        <div class="card-title">
          <span style="display:flex;align-items:center;gap:7px;">
            <BreezeIcon name="crosshair" :size="15" />
            <span>Multi-Game 480 Hz Competitive Roster &amp; All-Engine HDR Sync</span>
          </span>
          <button class="btn btn-sm btn-gold" :disabled="hdrSyncBusy" @click="syncAllEnginesHdrNits">
            <BreezeIcon name="sparkles" :size="11" />
            {{ hdrSyncBusy ? 'Syncing Nits…' : 'Sync All-Engine HDR Nits' }}
          </button>
        </div>
        <div class="card-sub">
          Generalizes 480 Hz Esports Competitive Mode across your entire competitive roster ({{ (comp.installedCompetitiveGames || []).length }} installed match(es)) and syncs your {{ comp.peakNitsDesk4k || 1000 }} / {{ comp.peakNitsDesk480 || 650 }} / {{ comp.peakNitsTv || 800 }} nits across Unreal Engine, RenoDX, Luma &amp; Special K.
        </div>

        <div style="display:flex;flex-wrap:wrap;gap:6px;margin-bottom:10px;">
          <span
            v-for="g in (comp.roster || [])"
            :key="g"
            class="badge badge-cyan"
            style="display:inline-flex;align-items:center;gap:5px;padding:3px 8px;"
          >
            <span>{{ g }}</span>
            <button
              type="button"
              style="background:none;border:none;color:inherit;cursor:pointer;padding:0;display:inline-flex;"
              title="Remove from competitive roster"
              @click="removeCompetitiveGame(g)"
            >
              <BreezeIcon name="x" :size="10" />
            </button>
          </span>
        </div>

        <div style="display:flex;gap:6px;">
          <input
            v-model="newRosterGame"
            type="text"
            class="input"
            style="flex:1;padding:5px 9px;"
            placeholder="Add competitive game (e.g. Marvel Rivals, The Finals, Deadlock)…"
            @keyup.enter="addCompetitiveGame"
          />
          <button class="btn btn-sm btn-cyan" :disabled="rosterBusy || !newRosterGame.trim()" @click="addCompetitiveGame">
            <BreezeIcon name="plus" :size="11" /> Add Game
          </button>
        </div>
      </div>
    </div>
    </template>
  </div>
</template>
