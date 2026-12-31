<script setup>
import { ref, reactive, onMounted } from 'vue';
import { api, notify, loadDashboard } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const loading = ref(false);
const busyAction = ref('');
const confirmUndo = ref(false);
const status = ref(null);
const ledger = ref(null);
const ledgerSearch = ref('');
const excludeInput = ref('');
const sessionRestore = ref(null);
const lastBanner = ref('');
const customFolder = ref('');
const customFolderName = ref('');

const cfg = reactive({
  enabled: true,
  autoOptimizeNewGamesOnScan: false,
  preLaunchDllAndEngineHealer: false,
  pinAllGamesToDiscreteGpu: true,
  highDpiOverrideLegacyX86: true,
  enable4GbLaaOnUnsignedX86: true,
  skipSteamBinariesForLaa: true,
  optimizeUnityGfxJobs: true,
  autoUnpackDormantSfxFolders: false,
  autoMonitorMaxRefreshOnHotplug: false,
  autoAudioHijackGuardOnHotplug: false,
  autoPeripheralRawInputOnHotplug: false,
  enforceHighPerfPowerAndUsbNoSleep: true,
  enforceRawMouseInput: true,
  friendPcOsMutationsApproved: false,
  laptopBatteryEcoAutopilot: true,
  bluetoothStereoMicGuardEnabled: true,
  allowControllerHeadphoneJack: false,
  offloadBgWebHelpersOnHybridGpu: true
});

const gamePolicies = [
  { key: 'autoOptimizeNewGamesOnScan', title: 'Auto-Optimize Newly Installed Games', desc: 'Automatically detects new Steam, Epic, GOG, Hydra & DRM-Free installs in the background.' },
  { key: 'preLaunchDllAndEngineHealer', title: 'Include DLL and game configuration repairs', desc: 'Use only in the file optimization pass. This can change game files or quarantine a corrupt configuration. The ordinary Play button skips these repairs.' },
  { key: 'pinAllGamesToDiscreteGpu', title: 'Pin Every Game to High-Performance dGPU', desc: 'Writes DirectX UserGpuPreferences GpuPreference=2 so no game ever lands on slow integrated graphics.' },
  { key: 'highDpiOverrideLegacyX86', title: '4K / High-DPI Scaling Protection (Classic 32-Bit)', desc: 'Applies ~ HIGHDPIAWARE on legacy 32-bit games lacking <dpiAware> manifests when Windows scaling > 100%.' },
  { key: 'enable4GbLaa' + 'OnUnsignedX86', title: '4 GB LargeAddressAware Upgrade (Unsigned x86 Classics)', desc: 'Upgrades unsigned non-SFX 32-bit classics from 2 GB -> 4 GB virtual RAM with .ucc_laa_bak backup & PE checksum recalculation.' },
  { key: 'skipSteamBinariesForLaa', title: 'Leave Steam Binaries Untouched for LAA', desc: 'Skips 4 GB LAA header edits inside steamapps folders so Steam verification & VAC/EAC signatures remain 100% pristine.' },
  { key: 'optimizeUnityGfxJobs', title: 'Unity Multithreaded Render Jobs (boot.config)', desc: 'Enables gfx-enable-gfx-jobs=1 with .ucc_boot_bak backup across Unity games to reduce DX11 render-thread bottlenecks.' },
  { key: 'autoUnpackDormantSfxFolders', title: 'Auto-Unpack Dormant 7z / RAR SFX Game Folders', desc: 'Extracts unextracted split/SFX classic game archives in-place and safely recycles leftover split parts.' }
];

const hotplugPolicies = [
  { key: 'autoMonitorMaxRefreshOnHotplug', title: 'Monitor Hotplug Max-Hz Auto-Upgrader', desc: 'Detects newly plugged-in or switched monitors stuck at 60 Hz and upgrades them to maximum native refresh rate (120–480 Hz).' },
  { key: 'autoAudioHijackGuardOnHotplug', title: 'CoreAudio Real-Time Default Hijack Shield', desc: 'Blocks DualSense/Xbox controllers, Steam Streaming, idle Voicemeeter, and standby HDMI outputs from stealing your default headset or mic.' },
  { key: 'bluetoothStereoMicGuardEnabled', title: 'Bluetooth Stereo-Preserving Mic Guard (No 8 kHz Mono Drop)', desc: 'Prevents Bluetooth Hands-Free AG Audio from dropping A2DP Stereo headphones into 8 kHz mono by routing voice capture to your desk/laptop/webcam mic.' },
  { key: 'allowControllerHeadphoneJack', title: 'Allow DualSense / Xbox Controller 3.5mm Headphone Jack', desc: 'Enable if you intentionally plug wired headphones into your controller jack so CoreAudio Hijack Shield leaves controller audio active.' },
  { key: 'autoPeripheralRawInputOnHotplug', title: 'USB Mouse, Keyboard & Controller Hotplug Guard', desc: 'Re-verifies 1:1 Raw Mouse Input (Enhance Pointer Precision OFF) and disables USB Selective Suspend whenever new peripherals connect.' }
];

const osPolicies = [
  { key: 'enforceHighPerfPowerAndUsbNoSleep', title: 'High-Performance Power Plan + PCIe/USB No-Sleep', desc: 'Activates High Performance power scheme with PCIe ASPM OFF and USB Selective Suspend Disabled (0) to prevent micro-dropouts.' },
  { key: 'laptopBatteryEcoAutopilot', title: 'Laptop Battery Eco-Autopilot (Auto-Pause High-Perf on Battery)', desc: 'On laptops running unplugged on battery power, preserves battery-saving OS power plans automatically and restores High Performance on AC charger.' },
  { key: 'enforceRawMouseInput', title: '1:1 Raw Mouse Input & Windows Game Mode (DVR OFF)', desc: 'Locks MouseSpeed=0 (zero OS acceleration curve), enables Windows Game Mode, and disables background GameDVR capture overhead.' },
  { key: 'friendPcOsMutationsApproved', title: 'Allow Windows and device settings changes on this PC', desc: 'Enable the selected Windows power, input, display, GPU preference and audio policies on this PC. A one-time sweep cannot grant this permission.' },
  { key: 'offloadBgWebHelpersOnHybridGpu', title: 'Hybrid Multi-GPU Background VRAM Offload', desc: 'On PCs with both iGPU + dGPU, pins background web helpers (SteamWebHelper, Razer, Spotify, EpicWebHelper) to iGPU while keeping OBS Studio on dGPU.' }
];

function applyStatusPayload(s) {
  if (!s || !s.ok) return;
  status.value = s;
  if (s.config) {
    for (const k of Object.keys(cfg)) {
      if (typeof s.config[k] === 'boolean') cfg[k] = s.config[k];
    }
  }
}

async function fetchStatus() {
  loading.value = true;
  try {
    const [r, sr, lg] = await Promise.all([
      api('/api/auto-optimizer/status'),
      api('/api/autotune/session-restore').catch(() => null),
      api('/api/auto-optimizer/ledger').catch(() => null)
    ]);
    applyStatusPayload(r);
    if (sr?.ok) sessionRestore.value = sr;
    if (lg?.ok) ledger.value = lg;
  } catch (err) {
    notify(`Failed to load Auto-Optimizer status: ${err?.message || err}`, true);
  } finally {
    loading.value = false;
  }
}

async function setPolicyGroup(list, val) {
  for (const p of list) cfg[p.key] = !!val;
  await saveConfigToggle();
}

async function undoCategory(cat, label) {
  if (!(await askConfirm(`Rollback ONLY '${label}' back to pre-optimization backups (leaving all other categories untouched)?`, `Rollback ${label}`))) return;
  busyAction.value = `undo-${cat}`;
  try {
    const r = await api('/api/auto-optimizer/undo-category', { category: cat });
    lastBanner.value = r?.message || `Rolled back ${label}!`;
    notify(lastBanner.value, !r?.ok);
    await fetchStatus();
  } finally {
    busyAction.value = '';
  }
}

async function undoSingleGame(target) {
  if (!target) return;
  busyAction.value = 'undo-one';
  try {
    const r = await api('/api/auto-optimizer/undo-game', { target });
    lastBanner.value = r?.message || `Reverted ${target}!`;
    notify(lastBanner.value, !r?.ok);
    await fetchStatus();
  } finally {
    busyAction.value = '';
  }
}

async function toggleExcludeGame(target, excluded) {
  const clean = String(target || '').trim();
  if (!clean) return;
  busyAction.value = 'exclude';
  try {
    const r = await api('/api/auto-optimizer/exclude-game', { target: clean, excluded: !!excluded });
    lastBanner.value = r?.message || 'Updated exclusion list.';
    notify(lastBanner.value, !r?.ok);
    if (excluded && clean === excludeInput.value.trim()) excludeInput.value = '';
    await fetchStatus();
  } finally {
    busyAction.value = '';
  }
}

function filteredLedgerTargets() {
  const set = new Map();
  const add = (list, badge) => {
    for (const p of (list || [])) {
      const key = String(p || '');
      if (!key) continue;
      if (!set.has(key)) set.set(key, { path: key, leaf: key.split(/[\\/]/).pop() || key, tags: [] });
      if (!set.get(key).tags.includes(badge)) set.get(key).tags.push(badge);
    }
  };
  add(ledger.value?.gpuPins, 'dGPU');
  add(ledger.value?.highDpi, 'High-DPI');
  add(ledger.value?.laaPatched, '4GB-LAA');
  add(ledger.value?.unityBootConfigs, 'UnityJobs');
  const q = ledgerSearch.value.trim().toLowerCase();
  return [...set.values()].filter(x => !q || x.path.toLowerCase().includes(q) || x.tags.some(t => t.toLowerCase().includes(q)));
}

async function toggleSessionRestore(nextVal) {
  try {
    const r = await api('/api/autotune/session-restore', { autoRestoreOnExit: !!nextVal });
    if (r?.state) sessionRestore.value = r.state;
    notify(r?.message || 'Updated post-session auto-restore setting.', !r?.ok);
  } catch (err) {
    notify(`Update failed: ${err?.message || err}`, true);
  }
}

async function triggerSessionRestoreNow(keep = false) {
  const p = sessionRestore.value?.pending;
  if (!p?.id) return;
  const details = [p.title, p.note,
    p.expectedScreen && ('Display · ' + p.expectedScreen + ' → ' + p.beforeScreen),
    p.expectedGpu && ('UCC GPU preset · ' + p.expectedGpu + ' → ' + p.priorGpuProfile),
    keep ? 'Current settings stay unchanged. Discard this recovery record?' :
      'Only values still matching the recorded change are eligible. GPU labels describe the UCC preset. Check hardware readings separately.'
  ].filter(Boolean);
  if (!await askConfirm(details.join('\n'), keep ? 'Keep current settings?' : 'Review session recovery')) return;
  busyAction.value = 'session-restore';
  try {
    const r = await api('/api/autotune/session-restore', { restoreNow: !keep, clear: keep, id: p.id });
    if (r?.state) sessionRestore.value = r.state;
    lastBanner.value = r?.message || 'Restored pre-session desktop rig state!';
    notify(lastBanner.value, !r?.ok);
    loadDashboard(false);
  } finally {
    busyAction.value = '';
  }
}

async function saveConfigToggle() {
  try {
    const r = await api('/api/auto-optimizer/config', { ...cfg });
    if (r?.status) applyStatusPayload(r.status);
    notify(r?.message || 'Saved Auto-Optimizer settings!', !r?.ok);
  } catch (err) {
    notify(`Save failed: ${err?.message || err}`, true);
  }
}

async function runWholePcHardwareAdmin() {
  if(!await askConfirm({title:'Windows administrator approval',message:'Apply system-wide kernel, USB, network and pagefile preferences? Windows will request permission.'}))return;
  busyAction.value = 'hw-admin';
  try {
    notify('Applying Hardware-Adaptive Kernel, USB/NIC Zero-Sleep & Fastest-NVMe Pagefile rules (approve Windows UAC)...');
    const r = await api('/api/perf/optimize', { action: 'applyWholePcHardwareAdmin' });
    lastBanner.value = r?.message || 'Applied Hardware-Adaptive Kernel, USB/NIC & NVMe Pagefile optimizations!';
    notify(lastBanner.value, !r?.ok);
    await fetchStatus();
  } catch (err) {
    notify(`Elevated optimization failed: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

async function runMasterOptimize() {
  const effects = gamePolicies.filter(p=>cfg[p.key]).map(p=>p.title);
  if (!await askConfirm({title:'Review permanent changes',message:[cfg.friendPcOsMutationsApproved?'Windows power, display, audio and input policies may change.':'Windows and device policies will be skipped.', 'This can change files and registry preferences for all included games.', ...effects].join('\n')}))return;
  busyAction.value = 'run-all';
  confirmUndo.value = false;
  try {
    notify('Running full-PC, all-devices & all-games Auto-Optimizer...');
    const r = await api('/api/auto-optimizer/run-all', {
      includeOsAndPower: true,
      includeDevices: true,
      includeAllGames: true,
      unpackDormantSfx: cfg.autoUnpackDormantSfxFolders
    });
    if (r?.status) applyStatusPayload(r.status);
    else await fetchStatus();
    lastBanner.value = r?.message || 'Full auto-optimization complete!';
    notify(lastBanner.value, !r?.ok);
    loadDashboard(false);
  } catch (err) {
    notify(`Auto-Optimizer error: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

async function runGameScan(onlyNew) {
  busyAction.value = onlyNew ? 'scan-new' : 'scan-all';
  confirmUndo.value = false;
  try {
    const r = await api('/api/auto-optimizer/scan-games', {
      onlyNew,
      unpackDormantSfx: !onlyNew
    });
    lastBanner.value = r?.message || 'Game scan complete!';
    notify(lastBanner.value, !r?.ok);
    await fetchStatus();
  } catch (err) {
    notify(`Game scan failed: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

async function pinCurrentAudio() {
  busyAction.value = 'pin-audio';
  try {
    const r = await api('/api/auto-optimizer/pin-audio', {});
    if (r?.status) applyStatusPayload(r.status);
    lastBanner.value = r?.message || 'Pinned current playback & mic defaults!';
    notify(lastBanner.value, !r?.ok);
  } catch (err) {
    notify(`Pin audio failed: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

async function executeUndoAll() {
  busyAction.value = 'undo';
  try {
    const r = await api('/api/auto-optimizer/undo-all', {});
    if (r?.status) applyStatusPayload(r.status);
    else await fetchStatus();
    confirmUndo.value = false;
    lastBanner.value = r?.message || 'Rolled back all backed-up auto-optimizations!';
    notify(lastBanner.value, !r?.ok);
  } catch (err) {
    notify(`Rollback failed: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

async function pickCustomFolder() {
  try {
    const r = await api('/api/playnite-parity/pick-folder', {
      title: 'Select Game Folder to Auto-Optimize & Self-Heal',
      initialDir: customFolder.value || ''
    });
    if (r?.ok && r.path) customFolder.value = r.path;
  } catch {}
}

async function optimizeCustomFolder() {
  if (!customFolder.value.trim()) return;
  busyAction.value = 'folder';
  try {
    const r = await api('/api/auto-optimizer/optimize-folder', {
      gameName: customFolderName.value.trim(),
      folder: customFolder.value.trim()
    });
    lastBanner.value = r?.message || 'Optimized game folder!';
    notify(lastBanner.value, !r?.ok);
    await fetchStatus();
  } catch (err) {
    notify(`Folder optimization failed: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

function catBadgeClass(cat) {
  const c = String(cat || '').toLowerCase();
  if (c === 'game') return 'badge-lime';
  if (c === 'display') return 'badge-cyan';
  if (c === 'audio') return 'badge-teal';
  if (c === 'peripheral') return 'badge-purple';
  return 'badge-amber';
}

function formatGpuBadge(hw) {
  if (!hw?.gpuName) return '';
  const hasGb = /\(\s*\d+(\.\d+)?\s*GB\s*\)/i.test(hw.gpuName);
  const base = hasGb ? hw.gpuName : `${hw.gpuName} (${hw.vramGb} GB)`;
  return `${base} • ${hw.systemDpiPct}% DPI`;
}

onMounted(fetchStatus);
</script>

<template>
  <div style="display:flex;flex-direction:column;gap:12px;">
    <!-- HERO MASTER CARD -->
    <div class="card accent-lime" style="padding:14px 16px;">
      <div style="display:flex;justify-content:space-between;align-items:flex-start;flex-wrap:wrap;gap:12px;">
        <div>
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <strong style="font-size:15px;color:var(--text-main);">Universal Future-Games, Future-Devices &amp; Friend-PC Auto-Optimizer</strong>
            <span class="badge" :class="cfg.enabled ? 'badge-emerald' : 'badge-amber'">
              {{ cfg.enabled ? (status?.watchersActive ? 'Real-Time Guardians Active' : 'Enabled (Ready)') : 'Paused by User' }}
            </span>
            <span v-if="status?.hardware?.gpuName" class="badge badge-cyan">
              {{ formatGpuBadge(status.hardware) }}
            </span>
            <span v-if="status?.hardware?.hasHybridMultiGpu" class="badge badge-purple">Hybrid iGPU + dGPU</span>
          </div>
          <div v-if="sessionRestore" style="margin-top:8px;padding:7px 10px;border-radius:7px;background:var(--surface-subtle);border:1px solid var(--border);display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;font-size:11.5px;">
            <div>
              <strong>Auto-restore · manual recipes</strong>
              <span class="badge" :class="sessionRestore.autoRestoreOnExit ? 'badge-emerald' : 'badge-amber'" style="margin-left:6px;">
                {{ sessionRestore.autoRestoreOnExit ? 'After confirmed exit' : 'Off' }}
              </span>
              <span v-if="sessionRestore.hasPendingSession" class="badge badge-cyan" style="margin-left:6px;">
                {{ sessionRestore.pending?.review ? 'Review' : 'Tracking' }} · {{ sessionRestore.pending?.title || 'Active Session' }}
              </span>
              <div v-if="sessionRestore.pending?.note" style="margin-top:5px">{{sessionRestore.pending.note}}</div>
              <span v-else-if="sessionRestore.lastRestoredSummary" style="color:var(--text-muted);margin-left:6px;">
                {{ sessionRestore.lastRestoredSummary }}
              </span>
            </div>
            <div class="btn-row" style="gap:6px;">
              <label class="switch" title="Automatically restore GPU profile, Display mode, EQ & HDR nits 5s after a game or movie exits (keeps couch TV powered on)">
                <input type="checkbox" :checked="!!sessionRestore.autoRestoreOnExit" @change="toggleSessionRestore($event.target.checked)" />
                <span class="slider-tog"></span>
              </label>
              <button v-if="sessionRestore.pending?.recoverable" class="btn btn-sm btn-amber" :disabled="!!busyAction" @click="triggerSessionRestoreNow(false)">Review restoration</button>
              <button v-if="sessionRestore.hasPendingSession" class="btn btn-sm" :disabled="!!busyAction" @click="triggerSessionRestoreNow(true)">Keep current settings</button>
            </div>
          </div>
          <div style="font-size:12px;color:var(--text-muted);margin-top:4px;">
            Recovery checks the original display and UCC GPU preset. New manual changes are kept. Other driver, TV, audio, player and game file settings may persist. Review their backups in Undo.
          </div>
        </div>
        <label style="display:flex;align-items:center;gap:7px;font-size:12.5px;font-weight:700;cursor:pointer;">
          <input type="checkbox" v-model="cfg.enabled" @change="saveConfigToggle" />
          <span>Master Auto-Optimizer Enabled</span>
        </label>
      </div>

      <!-- DETECTED HARDWARE BLUEPRINT CARD (ANY PC: RYZEN / X3D DUAL-CCD / INTEL / NVIDIA / RADEON / ARC / LAPTOP) -->
      <div v-if="status?.rigBlueprint" style="margin-top:10px;padding:10px 12px;border-radius:8px;background:var(--surface-subtle);border:1px solid var(--border);font-size:11.5px;display:flex;flex-direction:column;gap:5px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
          <strong style="color:var(--text-main);font-size:12.5px;">
            Detected Hardware Blueprint: {{ status.rigBlueprint.cpuName }} • {{ status.rigBlueprint.gpuName }} • {{ status.rigBlueprint.totalRamGb }} GB RAM
          </strong>
          <div style="display:flex;gap:6px;flex-wrap:wrap;">
            <span class="badge" :class="status.rigBlueprint.isDualCcdAsymmetricX3D ? 'badge-amber' : 'badge-emerald'">
              {{ status.rigBlueprint.isDualCcdAsymmetricX3D ? 'Dual-CCD 3D V-Cache Safe' : (status.rigBlueprint.isModernCppcOrSpeedShift ? 'CPPC2 / SpeedShift Dynamic' : 'Desktop Max Clock') }}
            </span>
            <span class="badge badge-cyan">
              {{ status.rigBlueprint.recommendedHagsEnabled ? 'HAGS Recommended: ON' : 'HAGS Recommended: OFF' }}
            </span>
          </div>
        </div>
        <div style="color:var(--text-muted);"><strong>CPU &amp; Power:</strong> {{ status.rigBlueprint.cpuStrategySummary }}</div>
        <div style="color:var(--text-muted);"><strong>GPU &amp; Scheduler:</strong> {{ status.rigBlueprint.gpuStrategySummary }}</div>
        <div style="color:var(--text-muted);"><strong>Memory, NIC &amp; NVMe:</strong> {{ status.rigBlueprint.memoryAndStorageStrategySummary }}</div>
      </div>

      <!-- ACTION BAR -->
      <div class="btn-row" style="margin-top:12px;flex-wrap:wrap;gap:8px;">
        <button class="btn btn-lime" :disabled="!!busyAction" @click="runMasterOptimize">
          <BreezeIcon name="zap" :size="13" />
          {{ busyAction === 'run-all' ? 'Optimizing PC, Devices & Games…' : '1-Click Optimize Entire PC, All Games & Devices' }}
        </button>
        <button class="btn btn-copper" :disabled="!!busyAction" @click="runWholePcHardwareAdmin" title="Applies UAC-only Kernel mmcss=10, PowerThrottlingOff=1, USB/NIC Device Manager Zero-Sleep, GPU ULPS/RTX-HAGS & RAM-scaled Fastest-NVMe Pagefile tailored to THIS PC">
          <BreezeIcon name="zap" :size="13" />
          {{ busyAction === 'hw-admin' ? 'Applying Kernel/NIC/NVMe (UAC)…' : 'Unlock Kernel, NIC & NVMe Pagefile for This Hardware (UAC)' }}
        </button>
        <button class="btn btn-emerald" :disabled="!!busyAction" @click="runGameScan(false)">
          <BreezeIcon name="check" :size="13" />
          {{ busyAction === 'scan-all' ? 'Scanning All Games…' : 'Scan & Heal All Installed Games' }}
        </button>
        <button class="btn btn-cyan" :disabled="!!busyAction" @click="runGameScan(true)">
          {{ busyAction === 'scan-new' ? 'Checking New Games…' : 'Quick-Scan New Games Only' }}
        </button>
        <button class="btn btn-teal" :disabled="!!busyAction" @click="pinCurrentAudio">
          {{ busyAction === 'pin-audio' ? 'Pinning Audio…' : 'Pin Current Headset & Mic Defaults' }}
        </button>
        <button class="btn btn-amber" :disabled="loading || !!busyAction" @click="fetchStatus">
          <BreezeIcon name="refresh" :size="13" /> Refresh
        </button>
        <template v-if="!confirmUndo">
          <button class="btn btn-rose" :disabled="!!busyAction" @click="confirmUndo = true">
            1-Click Undo All Backups
          </button>
        </template>
        <template v-else>
          <button class="btn btn-rose" :disabled="!!busyAction" @click="executeUndoAll">
            {{ busyAction === 'undo' ? 'Restoring Backups…' : 'Confirm Rollback All' }}
          </button>
          <button class="btn btn-cyan" :disabled="!!busyAction" @click="confirmUndo = false">
            Cancel
          </button>
        </template>
      </div>

      <div v-if="lastBanner" style="margin-top:10px;padding:8px 11px;border-radius:7px;background:var(--surface-row);border:1px solid var(--accent-border);font-size:12px;color:var(--text-main);">
        {{ lastBanner }}
      </div>

      <!-- 6 TELEMETRY COUNTERS -->
      <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(145px,1fr));gap:8px;margin-top:12px;">
        <div style="padding:8px 10px;background:var(--surface-row);border-radius:7px;">
          <div style="font-size:11px;color:var(--text-muted);">Verified / Fingerprinted</div>
          <div style="font-size:17px;font-weight:800;color:var(--text-main);">{{ status?.stats?.optimizedGamesFingerprinted ?? 0 }} Games</div>
        </div>
        <div style="padding:8px 10px;background:var(--surface-row);border-radius:7px;">
          <div style="font-size:11px;color:var(--text-muted);">dGPU Pinned (Backed Up)</div>
          <div style="font-size:17px;font-weight:800;color:var(--cyan);">{{ status?.stats?.dgpuPinnedGames ?? 0 }}</div>
        </div>
        <div style="padding:8px 10px;background:var(--surface-row);border-radius:7px;">
          <div style="font-size:11px;color:var(--text-muted);">4K High-DPI Protected</div>
          <div style="font-size:17px;font-weight:800;color:var(--emerald);">{{ status?.stats?.highDpiProtectedGames ?? 0 }}</div>
        </div>
        <div style="padding:8px 10px;background:var(--surface-row);border-radius:7px;">
          <div style="font-size:11px;color:var(--text-muted);">4 GB LAA Classics (.bak)</div>
          <div style="font-size:17px;font-weight:800;color:var(--amber);">{{ status?.stats?.laa4GbUpgradedClassics ?? 0 }}</div>
        </div>
        <div style="padding:8px 10px;background:var(--surface-row);border-radius:7px;">
          <div style="font-size:11px;color:var(--text-muted);">Unity Multithreaded Jobs</div>
          <div style="font-size:17px;font-weight:800;color:var(--purple);">{{ status?.stats?.unityGfxJobsGames ?? 0 }}</div>
        </div>
        <div style="padding:8px 10px;background:var(--surface-row);border-radius:7px;">
          <div style="font-size:11px;color:var(--text-muted);">Auto-Healed Runtime DLLs</div>
          <div style="font-size:17px;font-weight:800;color:var(--teal);">{{ status?.stats?.autoHealedRuntimeDlls ?? 0 }}</div>
        </div>
      </div>

      <!-- PER-CATEGORY GRANULAR ROLLBACK BAR -->
      <div class="btn-row" style="margin-top:10px;padding-top:9px;border-top:1px solid var(--border);flex-wrap:wrap;gap:6px;align-items:center;">
        <span style="font-size:11.3px;font-weight:700;color:var(--text-muted);">Per-Category Rollback:</span>
        <button class="btn btn-sm btn-cyan" :disabled="!!busyAction || !(ledger?.gpuPins?.length)" @click="undoCategory('gpu_pins', 'dGPU Pins')">
          Undo GPU Pins ({{ ledger?.gpuPins?.length || 0 }})
        </button>
        <button class="btn btn-sm btn-emerald" :disabled="!!busyAction || !(ledger?.highDpi?.length)" @click="undoCategory('high_dpi', '4K High-DPI Overrides')">
          Undo High-DPI ({{ ledger?.highDpi?.length || 0 }})
        </button>
        <button class="btn btn-sm btn-amber" :disabled="!!busyAction || !(ledger?.laaPatched?.length)" @click="undoCategory('laa_4gb', '4GB LAA Binaries')">
          Undo 4GB LAA ({{ ledger?.laaPatched?.length || 0 }})
        </button>
        <button class="btn btn-sm btn-purple" :disabled="!!busyAction || !(ledger?.unityBootConfigs?.length)" @click="undoCategory('unity_jobs', 'Unity GFX Jobs')">
          Undo Unity Jobs ({{ ledger?.unityBootConfigs?.length || 0 }})
        </button>
      </div>
    </div>

    <!-- LIVE DISPLAY MAX-HZ & PROTECTED AUDIO SHIELD STATE -->
    <div class="grid-2" style="gap:12px;">
      <div class="card accent-cyan">
        <div class="card-title"><span>Live Display Max-Hz &amp; VRR Hotplug Monitor</span></div>
        <div v-if="(status?.monitors || []).length" style="display:flex;flex-direction:column;gap:7px;margin-top:8px;">
          <div v-for="m in status.monitors" :key="m.deviceName" style="display:flex;justify-content:space-between;align-items:center;padding:7px 10px;background:var(--surface-row);border-radius:7px;gap:8px;flex-wrap:wrap;">
            <div>
              <strong style="font-size:12.5px;">{{ m.deviceName }} — {{ m.width }}×{{ m.height }} @ {{ m.activeHz }}Hz</strong>
              <div style="font-size:11px;color:var(--text-muted);">{{ m.adapterString }} • Max Native: {{ m.maxSupportedHz }}Hz • VRR Sweet-Spot Cap: {{ m.vrrSweetSpotCap }} FPS</div>
            </div>
            <span class="badge" :class="m.stuckAtLowHz ? 'badge-amber' : 'badge-emerald'">
              {{ m.stuckAtLowHz ? `Upgradeable -> ${m.maxSupportedHz}Hz` : `Max ${m.activeHz}Hz Active ✓` }}
            </span>
          </div>
        </div>
        <div v-else style="font-size:12px;color:var(--text-muted);margin-top:6px;">Inspecting active display topology…</div>
      </div>

      <div class="card accent-teal">
        <div class="card-title"><span>CoreAudio Real-Time Anti-Hijack Defaults</span></div>
        <div style="display:flex;flex-direction:column;gap:7px;margin-top:8px;font-size:12px;">
          <div style="padding:7px 10px;background:var(--surface-row);border-radius:7px;">
            <div style="color:var(--text-muted);font-size:11px;">Protected Primary Playback Output</div>
            <strong>{{ status?.audioDefaults?.protectedRenderName || status?.audioDefaults?.currentRenderName || 'Auto-detecting…' }}</strong>
            <div style="font-size:11px;color:var(--text-muted);">Live Windows Default: {{ status?.audioDefaults?.currentRenderName || '—' }}</div>
          </div>
          <div style="padding:7px 10px;background:var(--surface-row);border-radius:7px;">
            <div style="color:var(--text-muted);font-size:11px;">Protected Primary Microphone Input</div>
            <strong>{{ status?.audioDefaults?.protectedCaptureName || status?.audioDefaults?.currentCaptureName || 'Auto-detecting…' }}</strong>
            <div style="font-size:11px;color:var(--text-muted);">Live Windows Default: {{ status?.audioDefaults?.currentCaptureName || '—' }}</div>
          </div>
        </div>
      </div>
    </div>

    <!-- ON-DEMAND SINGLE GAME FOLDER OPTIMIZER & SELF-HEALER -->
    <div class="card accent-purple">
      <div class="card-title"><span>On-Demand Single Game Folder Auto-Optimizer &amp; DLL Self-Healer</span></div>
      <div class="card-sub">Point to any newly copied DRM-Free, GOG, Epic, or Steam game folder to pin dGPU, fix 4K DPI/4GB LAA, enable Unity GFX jobs, and heal missing DLLs in 1 click.</div>
      <div style="display:flex;gap:8px;flex-wrap:wrap;align-items:center;margin-top:8px;">
        <input class="input" v-model="customFolderName" placeholder="Optional Game Title" style="width:190px;" />
        <input class="input" v-model="customFolder" placeholder="Paste or browse game folder path (e.g. D:\Games\MyNewGame)..." style="flex:1;min-width:240px;" />
        <button class="btn btn-sm btn-cyan" @click="pickCustomFolder">Browse…</button>
        <button class="btn btn-sm btn-purple" :disabled="!customFolder.trim() || !!busyAction" @click="optimizeCustomFolder">
          {{ busyAction === 'folder' ? 'Optimizing…' : 'Optimize & Self-Heal Folder' }}
        </button>
      </div>
    </div>

    <!-- GRANULAR TOGGLEABLE POLICIES (14 INDIVIDUAL SWITCHES + GROUP BULK TOGGLES) -->
    <div class="grid-2" style="gap:12px;">
      <div class="card accent-emerald">
        <div class="card-title">
          <span>Future-Games Engine, Binary &amp; Pre-Launch Rules</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-emerald" @click="setPolicyGroup(gamePolicies, true)">Enable All</button>
            <button class="btn btn-sm btn-amber" @click="setPolicyGroup(gamePolicies, false)">Disable All</button>
          </div>
        </div>
        <div style="display:flex;flex-direction:column;gap:7px;margin-top:8px;">
          <label v-for="p in gamePolicies" :key="p.key" style="display:flex;align-items:flex-start;gap:9px;padding:7px 9px;background:var(--surface-row);border-radius:7px;cursor:pointer;">
            <input type="checkbox" v-model="cfg[p.key]" @change="saveConfigToggle" style="margin-top:3px;" />
            <div>
              <div style="font-size:12.5px;font-weight:700;color:var(--text-main);">{{ p.title }}</div>
              <div style="font-size:11px;color:var(--text-muted);">{{ p.desc }}</div>
            </div>
          </label>
        </div>
      </div>

      <div style="display:flex;flex-direction:column;gap:12px;">
        <div class="card accent-cyan">
          <div class="card-title">
            <span>Real-Time Future-Device Hotplug Guardians</span>
            <div class="btn-row">
              <button class="btn btn-sm btn-cyan" @click="setPolicyGroup(hotplugPolicies, true)">Enable All</button>
              <button class="btn btn-sm btn-amber" @click="setPolicyGroup(hotplugPolicies, false)">Disable All</button>
            </div>
          </div>
          <div style="display:flex;flex-direction:column;gap:7px;margin-top:8px;">
            <label v-for="p in hotplugPolicies" :key="p.key" style="display:flex;align-items:flex-start;gap:9px;padding:7px 9px;background:var(--surface-row);border-radius:7px;cursor:pointer;">
              <input type="checkbox" v-model="cfg[p.key]" @change="saveConfigToggle" style="margin-top:3px;" />
              <div>
                <div style="font-size:12.5px;font-weight:700;color:var(--text-main);">{{ p.title }}</div>
                <div style="font-size:11px;color:var(--text-muted);">{{ p.desc }}</div>
              </div>
            </label>
          </div>
        </div>

        <div class="card accent-amber">
          <div class="card-title">
            <span>OS, Power, Raw Input &amp; Friend-PC Policies</span>
            <div class="btn-row">
              <button class="btn btn-sm btn-emerald" @click="setPolicyGroup(osPolicies, true)">Enable All</button>
              <button class="btn btn-sm btn-amber" @click="setPolicyGroup(osPolicies, false)">Disable All</button>
            </div>
          </div>
          <div style="display:flex;flex-direction:column;gap:7px;margin-top:8px;">
            <label v-for="p in osPolicies" :key="p.key" style="display:flex;align-items:flex-start;gap:9px;padding:7px 9px;background:var(--surface-row);border-radius:7px;cursor:pointer;">
              <input type="checkbox" v-model="cfg[p.key]" @change="saveConfigToggle" style="margin-top:3px;" />
              <div>
                <div style="font-size:12.5px;font-weight:700;color:var(--text-main);">{{ p.title }}</div>
                <div style="font-size:11px;color:var(--text-muted);">{{ p.desc }}</div>
              </div>
            </label>
          </div>
        </div>
      </div>
    </div>

    <!-- PER-GAME ROLLBACK INSPECTOR & EXCLUSION LIST -->
    <div class="card accent-teal">
      <div class="card-title">
        <span>Per-Game Optimization Ledger &amp; Sweep Exclusions ({{ filteredLedgerTargets().length }} Modified • {{ (ledger?.excludedGames || []).length }} Excluded)</span>
        <input class="input" v-model="ledgerSearch" placeholder="Filter modified games or tags…" style="width:230px;padding:4px 8px;font-size:11.5px;" />
      </div>
      <div style="display:flex;gap:8px;flex-wrap:wrap;align-items:center;margin:8px 0;">
        <input class="input" v-model="excludeInput" placeholder="Exclude a game name, folder, or .exe path from future auto-sweeps…" style="flex:1;min-width:240px;" />
        <button class="btn btn-sm btn-amber" :disabled="!excludeInput.trim() || !!busyAction" @click="toggleExcludeGame(excludeInput, true)">
          + Exclude Game From Sweeps
        </button>
      </div>
      <div v-if="(ledger?.excludedGames || []).length" style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:8px;">
        <span style="font-size:11px;color:var(--text-muted);align-self:center;">Excluded:</span>
        <button
          v-for="ex in ledger.excludedGames"
          :key="ex"
          class="btn btn-sm btn-rose"
          @click="toggleExcludeGame(ex, false)"
          title="Click to re-include in automated sweeps"
        >
          {{ ex.split(/[\\/]/).pop() || ex }} ✕
        </button>
      </div>
      <div v-if="filteredLedgerTargets().length" style="max-height:220px;overflow-y:auto;display:flex;flex-direction:column;gap:5px;">
        <div
          v-for="item in filteredLedgerTargets().slice(0, 60)"
          :key="item.path"
          style="display:flex;justify-content:space-between;align-items:center;gap:8px;padding:6px 9px;background:var(--surface-row);border-radius:6px;font-size:11.5px;flex-wrap:wrap;"
        >
          <div style="min-width:0;flex:1;">
            <strong>{{ item.leaf }}</strong>
            <span v-for="t in item.tags" :key="t" class="badge badge-cyan" style="margin-left:5px;">{{ t }}</span>
            <div style="font-size:10.5px;color:var(--text-muted);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ item.path }}</div>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-amber" :disabled="!!busyAction" @click="undoSingleGame(item.path)">Undo This Game</button>
            <button class="btn btn-sm btn-indigo" :disabled="!!busyAction" @click="toggleExcludeGame(item.path, true)">Exclude</button>
          </div>
        </div>
      </div>
      <div v-else style="font-size:11.5px;color:var(--text-muted);">No matching modified game entries in the backup ledger.</div>
    </div>

    <!-- RECENT AUTO-HEAL & HOTPLUG GUARDIAN LEDGER -->
    <div class="card accent-indigo">
      <div class="card-title">
        <span>Recent Auto-Optimization &amp; Hotplug Guardian Log ({{ (status?.recentEvents || []).length }})</span>
        <span v-if="status?.stats?.lastFullSweepAt" style="font-size:11px;color:var(--text-muted);font-weight:500;">
          Last Full Sweep: {{ status.stats.lastFullSweepAt }}
        </span>
      </div>
      <div v-if="(status?.recentEvents || []).length" style="display:flex;flex-direction:column;gap:5px;margin-top:8px;max-height:240px;overflow-y:auto;">
        <div v-for="(ev, idx) in status.recentEvents" :key="idx" style="display:flex;align-items:center;gap:8px;padding:6px 9px;background:var(--surface-row);border-radius:6px;font-size:11.5px;flex-wrap:wrap;">
          <span style="color:var(--text-muted);font-family:monospace;font-size:11px;">{{ ev.timestamp }}</span>
          <span class="badge" :class="catBadgeClass(ev.category)">{{ ev.category }}</span>
          <strong style="color:var(--text-main);">{{ ev.target }}</strong>
          <span style="color:var(--text-muted);">— {{ ev.action }}</span>
        </div>
      </div>
      <div v-else style="font-size:12px;color:var(--text-muted);margin-top:6px;">
        No auto-heal or hotplug events recorded yet in this profile ledger. Click <strong>1-Click Optimize Entire PC, All Games &amp; Devices</strong> above to run a full baseline sweep.
      </div>
    </div>
  </div>
</template>
