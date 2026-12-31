<script setup>
import { ref, onMounted } from 'vue';
import { api, notify } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from '../components/BreezeIcon.vue';

const hwTier = ref(null);
const globalBlurBusy = ref(false);
const globalBlurMsg = ref('');
const highFpsBusy = ref(false);
const highFpsMsg = ref('');
const dllScan = ref(null);
const dllScanBusy = ref(false);
const optiRel = ref(null);
const optiDlBusy = ref(false);
const optiDlMsg = ref('');
const targetGameDir = ref('');
const casMsg = ref('');
const hdrMods = ref(null);
const hdrCheckBusy = ref(false);
const hdrUpdateAllBusy = ref(false);
const hdrSingleBusy = ref('');
const hdrUpdateMsg = ref('');
const dllActionBusy = ref('');

async function updateSingleRenoDxShader(item) {
  hdrSingleBusy.value = item.id || item.localPath;
  try {
    const r = await api('/api/mods/update-apply', { localPath: item.localPath, sourceUrl: item.sourceUrl });
    hdrUpdateMsg.value = r?.message || '';
    notify(r?.message || 'Updated RenoDX shader.', !r?.ok);
    if (r?.ok) await checkRenoDxShaders();
  } finally {
    hdrSingleBusy.value = '';
  }
}

async function restoreRenoDxBackup(localPath = '') {
  if (!localPath && !(await askConfirm('Restore ALL backed-up RenoDX .addon64.bak / .addon32.bak files across every game?', 'Restore RenoDX Backups'))) return;
  hdrSingleBusy.value = localPath || 'restore-all';
  try {
    const r = await api('/api/mods/restore-hdr-bak', localPath ? { localPath } : {});
    hdrUpdateMsg.value = r?.message || '';
    notify(r?.message || 'Restored RenoDX backup(s).', !r?.ok);
    if (r?.ok) await checkRenoDxShaders();
  } finally {
    hdrSingleBusy.value = '';
  }
}

async function pickTargetGameDir() {
  const r = await api('/api/playnite-parity/pick-folder', { title: 'Select Optional Target Game Folder for OptiScaler / CAS Staging' });
  if (r?.ok && r.path) targetGameDir.value = r.path;
}

async function replaceSingleDll(item) {
  const picked = await api('/api/playnite-parity/pick-file', {
    title: `Select Replacement ${item.fileName} for ${item.game}`,
    filter: 'DLL Files (*.dll)|*.dll|All Files (*.*)|*.*'
  });
  if (!picked?.ok || !picked.path) return;
  dllActionBusy.value = item.fullPath;
  try {
    const r = await api('/api/limitless/dll-update', {
      targetDllPath: item.fullPath,
      replacementDllPath: picked.path,
      gameLabel: item.game
    });
    notify(r?.message || 'Updated upscaler DLL.', !r?.ok);
    if (r?.ok) await runDllScan();
  } finally {
    dllActionBusy.value = '';
  }
}

async function revertSingleDll(item) {
  dllActionBusy.value = item.fullPath;
  try {
    const r = await api('/api/limitless/dll-revert', { gameId: item.game });
    notify(r?.message || 'Reverted upscaler DLL.', !r?.ok);
    if (r?.ok) await runDllScan();
  } finally {
    dllActionBusy.value = '';
  }
}

async function checkRenoDxShaders() {
  hdrCheckBusy.value = true;
  try {
    const r = await api('/api/mods/updates');
    if (r?.ok) hdrMods.value = r;
    const cnt = (r?.hdrAddons || []).filter(x => x.hasUpdate).length;
    notify(`Checked ${(r?.hdrAddons || []).length} RenoDX HDR game shader(s): ${cnt} update(s) ready.`);
  } finally {
    hdrCheckBusy.value = false;
  }
}

async function updateAllRenoDxShaders() {
  hdrUpdateAllBusy.value = true;
  hdrUpdateMsg.value = '';
  try {
    notify('Downloading each unique RenoDX shader once and updating all matching games (.bak protected)...');
    const r = await api('/api/mods/update-all-hdr', {});
    hdrUpdateMsg.value = r?.message || '';
    notify(r?.message || 'RenoDX batch shader update completed.', !r?.ok);
    if (r?.ok) await checkRenoDxShaders();
  } finally {
    hdrUpdateAllBusy.value = false;
  }
}

async function loadHwTier() {
  try {
    const r = await api('/api/tuning/hardware-tier');
    if (r?.ok && r.hardware) hwTier.value = r.hardware;
  } catch {}
}

async function runGlobalZeroBlur(dryRun) {
  globalBlurBusy.value = true;
  try {
    const r = await api('/api/tuning/zero-blur-global', { dryRun });
    globalBlurMsg.value = r?.message || '';
    notify(r?.message || 'Zero-Blur done', !r?.ok);
  } finally {
    globalBlurBusy.value = false;
  }
}

async function undoGlobalZeroBlur() {
  globalBlurBusy.value = true;
  try {
    const r = await api('/api/tuning/zero-blur-undo', {});
    globalBlurMsg.value = r?.message || '';
    notify(r?.message || 'Zero-Blur reverted', !r?.ok);
  } finally {
    globalBlurBusy.value = false;
  }
}

async function runGlobalHighFps(dryRun) {
  highFpsBusy.value = true;
  try {
    const r = await api('/api/tuning/high-fps-global', { dryRun });
    highFpsMsg.value = r?.message || '';
    notify(r?.message || 'High-FPS 200+ done', !r?.ok);
  } finally {
    highFpsBusy.value = false;
  }
}

async function undoGlobalHighFps() {
  highFpsBusy.value = true;
  try {
    const r = await api('/api/tuning/high-fps-undo', {});
    highFpsMsg.value = r?.message || '';
    notify(r?.message || 'High-FPS 200+ reverted', !r?.ok);
  } finally {
    highFpsBusy.value = false;
  }
}

async function runDllScan() {
  dllScanBusy.value = true;
  try {
    const r = await api('/api/limitless/dll-scan');
    if (r?.ok) dllScan.value = r;
    notify(`Scanned upscaler DLLs: ${r?.totalFound || 0} found (${r?.updateRecommendedCount || 0} update recommended).`);
  } finally {
    dllScanBusy.value = false;
  }
}

async function checkOptiRelease() {
  const r = await api('/api/limitless/optiscaler-release');
  if (r?.ok) optiRel.value = r;
  notify(r?.online ? `Latest official OptiScaler: ${r.tag} (${r.assetSizeMb} MB)` : 'OptiScaler GitHub check offline fallback.');
}

async function downloadAndStageOptiScaler() {
  optiDlBusy.value = true;
  optiDlMsg.value = '';
  try {
    const payload = targetGameDir.value.trim() ? { targetGameDir: targetGameDir.value.trim() } : {};
    const r = await api('/api/limitless/optiscaler-download', payload);
    optiDlMsg.value = r?.message || '';
    notify(r?.message || 'OptiScaler download finished', !r?.ok);
    if (r?.ok) checkOptiRelease();
  } finally {
    optiDlBusy.value = false;
  }
}

async function stageSpatialCas() {
  const payload = targetGameDir.value.trim() ? { targetGameDir: targetGameDir.value.trim() } : {};
  const r = await api('/api/limitless/spatial-cas-stage', payload);
  casMsg.value = r?.message || '';
  notify(r?.message || 'CAS preset staged', !r?.ok);
}

onMounted(() => {
  loadHwTier();
});
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Batch Game Tweaks &amp; Upscaler DLL Scanner</h1>
        <p class="section-desc">
          Library-wide backup-protected config sweeps (Zero-Blur &amp; High-FPS 200+ for closed games) plus installed DLSS / FSR / XeSS / OptiScaler / DXVK DLL version auditing with anti-cheat guardrails.
        </p>
      </div>
      <div v-if="hwTier" class="btn-row">
        <span class="badge badge-cyan">{{ hwTier.gpuTier }} • {{ hwTier.vramGb }} GB VRAM</span>
        <span class="badge badge-emerald">{{ hwTier.activeWidth }}×{{ hwTier.activeHeight }} @ {{ hwTier.activeHz }}Hz → {{ hwTier.recommendedVrrCap }} FPS cap</span>
      </div>
    </div>

    <!-- Global Zero-Blur & Batch High-FPS 200+ -->
    <div class="grid-2" style="margin-bottom:14px;">
      <div class="card accent-emerald">
        <div class="card-title">
          <span>Portable Global Zero-Blur Sweep</span>
          <span class="badge badge-emerald">MD5 Unique Backups</span>
        </div>
        <div class="card-sub">
          Disables Motion Blur, Depth of Field, Chromatic Aberration, Film Grain, and Lens Flare across closed UE / Source / Unity configs. Never touches running or online anti-cheat binaries.
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" :disabled="globalBlurBusy" @click="runGlobalZeroBlur(true)">Preview Zero-Blur</button>
          <button class="btn btn-sm btn-emerald" :disabled="globalBlurBusy" @click="runGlobalZeroBlur(false)">Apply Zero-Blur Everywhere</button>
          <button class="btn btn-sm btn-amber" :disabled="globalBlurBusy" @click="undoGlobalZeroBlur">Undo Zero-Blur</button>
        </div>
        <div v-if="globalBlurMsg" style="margin-top:8px;font-size:12px;color:var(--text-emerald);">{{ globalBlurMsg }}</div>
      </div>

      <div class="card accent-copper">
        <div class="card-title">
          <span>Batch High-FPS 200+ Sweep (All Closed UE Games)</span>
          <span class="badge badge-copper">Zero Frame Gen</span>
        </div>
        <div class="card-sub">
          Keeps Ultra Textures/Anisotropy on 12 GB+ VRAM, tunes heavy Atmosphere / Reflections / AO / Shadows / Effects to Medium, and sets <code>VolumetricFog.GridPixelSize=16</code> &amp; <code>CSM.MaxCascades=3</code>.
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" :disabled="highFpsBusy" @click="runGlobalHighFps(true)">Preview High-FPS All</button>
          <button class="btn btn-sm btn-emerald" :disabled="highFpsBusy" @click="runGlobalHighFps(false)">Apply High-FPS 200+ All</button>
          <button class="btn btn-sm btn-amber" :disabled="highFpsBusy" @click="undoGlobalHighFps">Undo High-FPS All</button>
        </div>
        <div v-if="highFpsMsg" style="margin-top:8px;font-size:12px;color:var(--text-amber);">{{ highFpsMsg }}</div>
      </div>
    </div>

    <!-- RenoDX 16-Bit HDR Shader Deduplicated Batch Updater -->
    <div class="card accent-gold" style="margin-bottom:14px;">
      <div class="card-title">
        <span>RenoDX 16-Bit HDR Shader Batch Updater (Deduplicated + .bak Protected)</span>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" :disabled="hdrCheckBusy" @click="checkRenoDxShaders">
            {{ hdrCheckBusy ? 'Checking Upstream...' : 'Check All RenoDX Shaders' }}
          </button>
          <button class="btn btn-sm btn-emerald" :disabled="hdrUpdateAllBusy" @click="updateAllRenoDxShaders">
            {{ hdrUpdateAllBusy ? 'Updating Shaders...' : '1-Click Update All RenoDX Shaders' }}
          </button>
          <button class="btn btn-sm btn-amber" :disabled="!!hdrSingleBusy" @click="restoreRenoDxBackup('')">
            Restore All .bak Backups
          </button>
        </div>
      </div>
      <div class="card-sub">
        Checks all installed <code>.addon64</code> / <code>.addon32</code> RenoDX HDR shaders against upstream snapshot servers, downloads each unique shader URL once, skips running games, and saves a <code>.bak</code> rollback backup in every game folder.
      </div>
      <div v-if="hdrUpdateMsg" style="font-size:12px;color:var(--text-emerald);margin-bottom:6px;">{{ hdrUpdateMsg }}</div>
      <div v-if="hdrMods?.hdrAddons?.length" style="font-size:11.6px;color:var(--text-muted);">
        <div>
          Tracked RenoDX games: <strong>{{ hdrMods.hdrAddons.length }}</strong> •
          Outdated game copies: <strong style="color:var(--text-amber);">{{ hdrMods.hdrAddons.filter(x => x.hasUpdate).length }}</strong> •
          Up to date: <strong style="color:var(--text-emerald);">{{ hdrMods.hdrAddons.filter(x => !x.hasUpdate && x.remoteSizeKb > 0).length }}</strong>
        </div>
        <div style="max-height:220px;overflow-y:auto;margin-top:8px;display:flex;flex-direction:column;gap:5px;">
          <div v-for="h in hdrMods.hdrAddons" :key="h.id || h.localPath" style="display:flex;justify-content:space-between;align-items:center;gap:8px;background:var(--surface-row);padding:5px 9px;border-radius:6px;font-size:11.3px;flex-wrap:wrap;">
            <div style="min-width:0;flex:1;">
              <strong style="color:var(--text-main);">{{ h.game }}</strong> — <code>{{ h.modName }}</code> ({{ h.localSizeKb }} KB vs {{ h.remoteSizeKb }} KB)
            </div>
            <div class="btn-row">
              <button v-if="h.hasUpdate" class="btn btn-sm btn-emerald" :disabled="!!hdrSingleBusy" @click="updateSingleRenoDxShader(h)">Update (.bak)</button>
              <span v-else class="badge badge-emerald">{{ h.status }}</span>
              <button class="btn btn-sm btn-amber" :disabled="!!hdrSingleBusy" @click="restoreRenoDxBackup(h.localPath)" title="Restore pre-update .bak shader for this game">Restore .bak</button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- Upscaler DLL Scanner & Portable OptiScaler / CAS Stager -->
    <div class="card accent-lime">
      <div class="card-title">
        <span>Upscaler DLL Scanner &amp; Official OptiScaler / Spatial CAS Stager</span>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" :disabled="dllScanBusy" @click="runDllScan">
            <BreezeIcon name="search" :size="12" /> {{ dllScanBusy ? 'Scanning...' : 'Scan Game DLLs' }}
          </button>
          <button class="btn btn-sm btn-purple" @click="checkOptiRelease">Check OptiScaler Release</button>
          <button class="btn btn-sm btn-lime" :disabled="optiDlBusy" @click="downloadAndStageOptiScaler">
            {{ optiDlBusy ? 'Downloading...' : 'Download & Stage OptiScaler' }}
          </button>
          <button class="btn btn-sm btn-emerald" @click="stageSpatialCas">Stage Spatial CAS Preset</button>
        </div>
      </div>
      <div class="card-sub">
        <template v-if="hwTier">
          Detected <strong>{{ hwTier.gpuName }}</strong> • Recommended Upscaler: <code>{{ hwTier.recommendedUpscaler }}</code> • Texture Budget: <code>{{ hwTier.textureBudget }}</code>.
        </template>
        <template v-else>
          Audits DLSS, FSR, XeSS, OptiScaler, and DXVK DLL versions across installed games and stages official releases safely with Frame Gen locked OFF.
        </template>
      </div>
      <div style="display:flex;gap:6px;align-items:center;flex-wrap:wrap;margin-bottom:8px;">
        <input class="input" v-model="targetGameDir" placeholder="Optional: target single game folder for OptiScaler / CAS (leave blank = global stage)…" style="flex:1;min-width:240px;font-size:11.5px;padding:4px 8px;" />
        <button class="btn btn-sm btn-cyan" @click="pickTargetGameDir">Pick Game Folder…</button>
        <button v-if="targetGameDir" class="btn btn-sm btn-amber" @click="targetGameDir = ''">Global Stage</button>
      </div>
      <div v-if="optiRel" style="font-size:11.5px;color:var(--text-cyan);margin-bottom:6px;">
        Official OptiScaler: <strong>{{ optiRel.tag }}</strong> ({{ optiRel.recommendedBackend }} backend • Frame Gen OFF • {{ optiRel.staged ? 'Staged locally ✓' : 'Not staged yet' }})
        <span v-if="optiRel.assetName"> — {{ optiRel.assetName }} ({{ optiRel.assetSizeMb }} MB)</span>
      </div>
      <div v-if="optiDlMsg" style="font-size:11.5px;color:var(--text-gold);margin-bottom:6px;">{{ optiDlMsg }}</div>
      <div v-if="casMsg" style="font-size:11.5px;color:var(--text-emerald);margin-bottom:6px;">{{ casMsg }}</div>
      <div v-if="dllScan" style="max-height:360px;overflow-y:auto;margin-top:6px;display:flex;flex-direction:column;gap:5px;">
        <div style="font-size:11.6px;color:var(--text-muted);margin-bottom:2px;">
          {{ dllScan.totalFound }} upscaler DLL(s) detected across installed games • <strong>{{ dllScan.updateRecommendedCount }}</strong> update recommended
        </div>
        <div v-for="(item, idx) in (dllScan.items || []).slice(0, 80)" :key="idx" style="display:flex;justify-content:space-between;align-items:center;gap:8px;background:var(--surface-row);padding:5px 9px;border-radius:6px;font-size:11.3px;flex-wrap:wrap;">
          <div style="min-width:0;flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">
            <strong>{{ item.game }}</strong> — <code>{{ item.fileName }}</code> ({{ item.kind }} v{{ item.version }} • {{ item.sizeKb }} KB)
          </div>
          <div class="btn-row">
            <span class="badge" :class="item.antiCheatBlocked ? 'badge-rose' : (item.status === 'Update Recommended' ? 'badge-amber' : 'badge-emerald')">{{ item.status }}</span>
            <button v-if="!item.antiCheatBlocked && item.fullPath" class="btn btn-sm btn-cyan" :disabled="dllActionBusy === item.fullPath" @click="replaceSingleDll(item)">Update DLL…</button>
            <button v-if="!item.antiCheatBlocked && item.fullPath" class="btn btn-sm btn-amber" :disabled="dllActionBusy === item.fullPath" @click="revertSingleDll(item)">Revert</button>
          </div>
        </div>
      </div>
      <div v-else style="font-size:12px;color:var(--text-muted);padding:6px 0;">
        Click <strong>Scan Game DLLs</strong> above to inspect upscaler DLL versions across your installed library.
      </div>
    </div>
  </section>
</template>
