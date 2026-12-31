<script setup>
import { ref, computed, watch, onMounted, onUnmounted } from 'vue';
import { store, api, notify, openExternalUrl, loadGames, switchTab } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  embedded: { type: Boolean, default: false },
  defaultTab: { type: String, default: 'scanner' }
});
const embeddedTab = ref(props.defaultTab || 'scanner');

const activeTab = computed({
  get: () => props.embedded ? embeddedTab.value : (store.updatesModal?.tab || 'scanner'),
  set: (v) => {
    if (props.embedded) embeddedTab.value = v;
    else if (store.updatesModal) store.updatesModal.tab = v;
  }
});

const busy = ref(false);
const scanBusy = ref(false);
const checkBusy = ref(false);
const patchBusy = ref(false);
const updateAllBusy = ref(false);
const batchPatchBusy = ref(false);
const dropScanBusy = ref(false);
const hdrBatchBusy = ref(false);

async function runBatchUpdateAllHdrShaders() {
  if (!(await askConfirm({ title: 'Update all HDR shaders?', message: 'This replaces installed RenoDX files across the library. Review the shader sources first. Close all games before continuing.', confirmText: 'Update shaders', danger: true }))) return;
  hdrBatchBusy.value = true;
  try {
    notify('Downloading each unique upstream RenoDX HDR shader once and updating all matching games (.bak protected)...');
    const r = await api('/api/mods/update-all-hdr', {});
    notify(r?.message || 'Updated RenoDX HDR shaders.', !r?.ok);
    if (r?.ok) updateAllSummary.value = null;
  } finally {
    hdrBatchBusy.value = false;
  }
}

// Inventory & Dashboard State
const inventory = ref({
  totalInstalled: 0,
  counts: { steam: 0, drmFree: 0, gog: 0, epic: 0, other: 0, updatesAvailable: 0, deltaPatchesReady: 0, fullRedownloadsReady: 0, patchesAnnouncedOnly: 0 },
  games: []
});
const dashboard = ref({
  activeUpgradeJobs: [],
  history: [],
  legendary: null,
  automation: {
    autoWatchDropFolder: false,
    dropFolderPath: '',
    pendingDropArchives: 0,
    idleAutoScanEnabled: false,
    idleAutoPatchDeltasEnabled: false,
    idleScanIntervalHours: 6,
    maxAutoPatchSizeGb: 12,
    lastAutoScanIso: '',
    lastDropAppliedNote: ''
  }
});
const updateAllSummary = ref(null);

// Tab 1: Universal Scanner Filters
const channelFilter = ref('all'); // all | updates | DRM-Free | GOG | Epic | Steam
const searchQuery = ref('');
const scanCap = ref(80);
const shownLimit = ref(120);

// Tab 2: In-Place Patcher & Per-Game Override
const selectedGameId = ref('');
const singleCheckResult = ref(null);
const localPatchPath = ref('');
const localTargetVer = ref('');
const overrideForm = ref({
  customInstalledVersion: '',
  gitHubRepo: '',
  pinnedSteamAppId: '',
  pinnedGogProductId: '',
  ignoreUpdates: false
});

let pollTimer = null;
let inventoryGeneration = 0;
let dashboardGeneration = 0;
let targetGeneration = 0;
let checkGeneration = 0;
let pickerGeneration = 0;
let reviewGeneration = 0;
const fileReview = ref(null);
const reviewSearch = ref('');
const reviewCount = ref(100);
const matchingChanges = computed(() => {
  const keyword = reviewSearch.value.trim().toLowerCase();
  const all = fileReview.value?.changes || [];
  return keyword ? all.filter(x => x.relative.toLowerCase().includes(keyword)) : all;
});
function resetTarget() {
  targetGeneration++;
  pickerGeneration++;
  checkGeneration++;
  reviewGeneration++;
  fileReview.value = null;
  localPatchPath.value = '';
  localTargetVer.value = '';
  singleCheckResult.value = null;
  checkBusy.value = false;
}

function close() {
  if (store.updatesModal) store.updatesModal.open = false;
  stopPolling();
}

function stopPolling() {
  if (pollTimer) {
    clearInterval(pollTimer);
    pollTimer = null;
  }
}

function startPolling() {
  stopPolling();
  pollTimer = setInterval(async () => {
    if (!props.embedded && !store.updatesModal?.open) {
      stopPolling();
      return;
    }
    if (activeTab.value === 'jobs' || (dashboard.value.activeUpgradeJobs || []).some(j => !j.finishedAt && !j.isError)) {
      await loadDashboardOnly();
    }
  }, 2500);
}

const displayInstalledCount = computed(() =>
  inventory.value.totalInstalled || (store.games || []).filter(g => g.isInstalled !== false).length
);

onUnmounted(() => {
  resetTarget();
  inventoryGeneration++;
  stopPolling();
  window.removeEventListener('ucc-refresh-updates', onLiveRefreshUpdates);
});

function applyPrefillGameFilter(gid) {
  if (!gid) return;
  selectedGameId.value = gid;
  syncOverrideFormFromSelected();
  const matched = (inventory.value.games || []).find(g => g.id === gid) || (store.games || []).find(g => g.id === gid);
  if (matched?.name) {
    channelFilter.value = 'all';
    searchQuery.value = matched.name;
  }
}

async function loadInventory(force = false) {
  const request = ++inventoryGeneration;
  const r = await api(`/api/updates/inventory?channel=all${force ? '&refresh=1' : ''}`);
  if (r?.ok) {
    if (request !== inventoryGeneration) return;
    inventory.value = r;
    if (!selectedGameId.value && r.games?.length) {
      const firstDrm = r.games.find(g => g.channel === 'DRM-Free') || r.games[0];
      selectedGameId.value = firstDrm.id;
      syncOverrideFormFromSelected();
    }
  }
}

async function loadDashboardOnly() {
  const request = ++dashboardGeneration;
  try {
    const d = await api('/api/updates/dashboard');
    if (request === dashboardGeneration && d?.ok) dashboard.value = d;
  } catch {}
}

async function loadAllModalData() {
  busy.value = true;
  try {
    const requested = store.updatesModal?.prefillGameId;
    if (requested) applyPrefillGameFilter(requested);
    await Promise.all([loadInventory(), loadDashboardOnly()]);
    if (requested && requested === selectedGameId.value) {
      applyPrefillGameFilter(requested);
      if (activeTab.value === 'patcher') {
        await checkSelectedGameUpstream();
      }
    }
  } finally {
    busy.value = false;
  }
}

function onLiveRefreshUpdates() {
  if (props.embedded || store.updatesModal?.open) {
    Promise.all([loadInventory(false), loadDashboardOnly()]).catch(() => {});
  }
}

onMounted(() => {
  window.addEventListener('ucc-refresh-updates', onLiveRefreshUpdates);
  if (props.embedded) {
    loadAllModalData();
    startPolling();
  }
});

watch(() => store.updatesModal?.prefillGameId, (gid) => {
  if (gid && (props.embedded || store.updatesModal?.open)) {
    applyPrefillGameFilter(gid);
  }
});

watch(() => store.updatesModal?.open, (open) => {
  if (props.embedded) return;
  if (open) {
    loadAllModalData();
    startPolling();
  } else {
    resetTarget();
    inventoryGeneration++;
    stopPolling();
  }
});

const selectedGame = computed(() =>
  (inventory.value.games || []).find(g => g.id === selectedGameId.value) || null
);

function syncOverrideFormFromSelected() {
  const g = selectedGame.value;
  if (!g) return;
  singleCheckResult.value = g.upstream || null;
  overrideForm.value = {
    customInstalledVersion: g.versionSource === 'User Pinned' ? (g.localVersion || '') : '',
    gitHubRepo: g.gitHubRepo || '',
    pinnedSteamAppId: g.steamAppId || '',
    pinnedGogProductId: g.gogProductId || '',
    ignoreUpdates: !!g.ignoreUpdates
  };
}

watch([selectedGameId, () => selectedGame.value?.targetStamp, () => selectedGame.value?.installDir], () => {
  resetTarget();
  syncOverrideFormFromSelected();
}, { flush: 'sync' });
watch([localPatchPath, localTargetVer], () => { pickerGeneration++; }, { flush: 'sync' });

const updatesFilterCount = computed(() =>
  (channelFilter.value !== 'all' ? 1 : 0) + (searchQuery.value.trim() ? 1 : 0)
);

function clearAllUpdaterFilters() {
  channelFilter.value = 'all';
  searchQuery.value = '';
}

const filteredRows = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  return (inventory.value.games || []).filter(g => {
    if (channelFilter.value === 'updates' && !g.hasUpdate) return false;
    if (channelFilter.value === 'delta_patches' && g.updateDeliveryType !== 'delta_patch') return false;
    if (channelFilter.value === 'full_redownloads' && g.updateDeliveryType !== 'full_redownload') return false;
    if (channelFilter.value === 'announced' && g.updateDeliveryType !== 'patch_announced') return false;
    if (!['all', 'updates', 'delta_patches', 'full_redownloads', 'announced'].includes(channelFilter.value) && g.channel !== channelFilter.value) return false;
    if (q) {
      const blob = `${g.name || ''} ${g.channel || ''} ${g.localVersion || ''} ${g.versionSource || ''} ${g.installDir || ''} ${g.upstream?.latestVersion || ''} ${g.upstream?.summaryNote || ''}`.toLowerCase();
      if (!blob.includes(q)) return false;
    }
    return true;
  });
});

const deltaPatchCount = computed(() => Number(inventory.value.counts?.deltaPatchesReady || 0));
const fullRedownloadCount = computed(() => Number(inventory.value.counts?.fullRedownloadsReady || 0));
const announcedOnlyCount = computed(() => Number(inventory.value.counts?.patchesAnnouncedOnly || 0));

function isLauncherProtocolLink(c, lnk) {
  const k = String(c?.kind || '').toLowerCase();
  const u = String(lnk?.uri || '').toLowerCase();
  return k === 'gog-client-unmanaged' || u.startsWith('goggalaxy://') || u.startsWith('steam://');
}

function isSmartDeltaCandidate(c) {
  if (!c || isDeltaCandidate(c)) return false;
  if (c.supportsSmartDelta) return true;
  const title = String(c.releaseTitle || '');
  const forcesSolid = /\.(rar|7z)\b/i.test(title);
  const links = c.links || [];
  if (!forcesSolid && links.some(l => !l.isMagnet && (l.isDirectInApp || l.debridCached || /(pixeldrain\.com|gofile\.io|buzzheavier\.com|bzzhr\.|bhvr\.cc|mediafire\.com|\.zip(\?|$|#))/i.test(String(l.uri || ''))) && !/\.(rar|7z|exe|iso)(\?|$|#)/i.test(String(l.uri || '')))) {
    return true;
  }
  return links.some(l => l.isMagnet) && /\b(portable|pre-?instalado|pre-?installed|steam-?rip|папка\s+игры)\b/i.test(title) && !/\b(fitgirl|dodi|repack|elamigos)\b/i.test(title);
}

function isDeltaCandidate(c) {
  if (!c) return false;
  const k = String(c.kind || '').toLowerCase();
  if (['gog-client-unmanaged', 'steam-official', 'legendary-epic', 'gog-official'].includes(k)) return false;
  if (typeof c.deltaDeclared === 'boolean') return c.deltaDeclared;
  if (['hydra-patch'].includes(k)) return true;
  if (c.isPatchOnly) return true;
  return /\b(update\s+only|patch\s+only|hotfix\s+only|fix\s+only|crack\s*fix|delta\s+patch)\b/i.test(String(c.releaseTitle || ''));
}

const visibleRows = computed(() => filteredRows.value.slice(0, shownLimit.value));

function channelBadgeClass(ch) {
  if (ch === 'DRM-Free') return 'badge-amber';
  if (ch === 'GOG') return 'badge-purple';
  if (ch === 'Epic') return 'badge-indigo';
  if (ch === 'Steam') return 'badge-cyan';
  return 'badge-teal';
}

function phaseBadgeClass(phase, isErr) {
  if (isErr || phase === 'Error') return 'badge-rose';
  if (phase === 'Completed') return 'badge-emerald';
  if (phase === 'ReadyForPatchInstaller') return 'badge-amber';
  return 'badge-cyan';
}

async function runBatchScan(scope) {
  scanBusy.value = true;
  try {
    notify(`Scanning ${scope === 'drmfree-and-gog' ? 'DRM-Free, GOG & Epic' : scope} installed builds against upstream feeds...`);
    const r = await api('/api/updates/scan', { scope, maxGames: Number(scanCap.value || 80) });
    if (r?.inventory?.ok) inventory.value = r.inventory;
    else await loadInventory();
    if ((r?.updatesFoundCount || 0) > 0) channelFilter.value = 'updates';
    notify(r?.message || 'Upstream version scan completed.', !r?.ok);
  } finally {
    scanBusy.value = false;
  }
}

async function runUnifiedUpdateAll() {
  updateAllBusy.value = true;
  try {
    notify('Running Unified Multi-Launcher + Headless Epic + RenoDX HDR Shaders + DRM-Free/GOG Update Runner...');
    const r = await api('/api/updates/update-all', { wakeStoreClients: false });
    updateAllSummary.value = r;
    await Promise.all([loadInventory(), loadDashboardOnly()]);
    notify(r?.message || 'Unified update pass complete.', !r?.ok);
  } finally {
    updateAllBusy.value = false;
  }
}

const batchReview = ref(null);
async function runBatchAutoPatchReady(patchesOnly = true) {
  batchPatchBusy.value = true;
  try {
    const options = { patchesOnly: !!patchesOnly, includeFullBuilds: !patchesOnly };
    const r = await api('/api/updates/auto-patch-batch', options);
    if (!r?.ok) return notify(r?.message || 'Could not check the batch.', true);
    batchReview.value = { ...r, options };
  } finally { batchPatchBusy.value = false; }
}
async function submitBatch() {
  const plan = batchReview.value;
  if (!plan?.offers?.length || batchPatchBusy.value) return;
  batchPatchBusy.value = true;
  try {
    const r = await api('/api/updates/auto-patch-batch', { ...plan.options, review: plan.review });
    notify(r?.message || 'Check the package list again.', !r?.ok);
    batchReview.value = null;
    await loadDashboardOnly();
    if (r?.startedCount) activeTab.value = 'jobs';
  } finally { batchPatchBusy.value = false; }
}

async function updateAutoCfg(patch) {
  const cur = dashboard.value.automation || {};
  const next = {
    autoWatchDropFolder: cur.autoWatchDropFolder ?? false,
    dropFolderPath: cur.customDropFolderPath ?? '',
    idleAutoScanEnabled: cur.idleAutoScanEnabled ?? false,
    idleAutoPatchDeltasEnabled: cur.idleAutoPatchDeltasEnabled ?? false,
    idleScanIntervalHours: Number(cur.idleScanIntervalHours ?? 6),
    maxAutoPatchSizeGb: Number(cur.maxAutoPatchSizeGb ?? 12),
    ...patch
  };
  const r = await api('/api/updates/automation', next);
  if (r?.automation) dashboard.value.automation = r.automation;
  notify(r?.message || 'Updated automatic updater settings.', !r?.ok);
}

async function openAutoDropFolder() {
  const r = await api('/api/updates/open-drop-folder', {});
  notify(r?.message || 'Opened Auto-Patch Drop Folder.', !r?.ok);
  await loadDashboardOnly();
}

async function scanAutoDropFolderNow() {
  dropScanBusy.value = true;
  try {
    const r = await api('/api/updates/scan-drop-folder', {});
    notify(r?.message || 'Checked drop folder.', !r?.ok);
    await Promise.all([loadInventory(), loadDashboardOnly(), loadGames(true)]);
    if ((r?.appliedCount || 0) > 0) activeTab.value = 'history';
  } finally {
    dropScanBusy.value = false;
  }
}

async function openGameInPatcher(gameRow, autoCheck = true) {
  selectedGameId.value = gameRow.id;
  syncOverrideFormFromSelected();
  activeTab.value = 'patcher';
  if (autoCheck) await checkSelectedGameUpstream();
}

async function checkSelectedGameUpstream() {
  if (!selectedGameId.value) return;
  const current = ++checkGeneration;
  const game = selectedGame.value;
  if (!game) return;
  checkBusy.value = true;
  try {
    const r = await api('/api/updates/check-game', { gameId: selectedGameId.value, includeHydra: true });
    if (current !== checkGeneration || (r?.result?.gameId && game.id !== r.result.gameId)) return;
    if (r?.result?.targetStamp && r.result.targetStamp !== game.targetStamp) {
      await loadInventory(true);
      return;
    }
    if (r?.ok && r.result) {
      singleCheckResult.value = r.result;
      await loadInventory();
      if (current !== checkGeneration) return;
      notify(r.result.summaryNote || (r.result.updateAvailable ? `New build ${r.result.latestVersion} available!` : 'Version check finished.'));
    }
  } finally {
    if (current === checkGeneration) checkBusy.value = false;
  }
}

async function triggerRemoteInPlaceUpgrade(candidate, lnk) {
  if (!selectedGame.value || !lnk?.uri) return;
  const target = targetGeneration;
  const game = selectedGame.value;
  const payload = {
    gameId: game.id, targetStamp: game.targetStamp, uri: lnk.uri,
    targetVersion: candidate.detectedVersion || singleCheckResult.value?.latestVersion || '',
    sourceLabel: `${candidate.sourceName} (${lnk.label})`
  };
  if (!payload.targetStamp || (singleCheckResult.value?.targetStamp && singleCheckResult.value.targetStamp !== payload.targetStamp)) {
    notify('Refresh this installation first.', true);
    return;
  }
  const launcher = isLauncherProtocolLink(candidate, lnk);
  if (!(await askConfirm({
    title: launcher ? 'Request launcher update' : 'Download for review',
    message: `${game.name}\n${game.installDir}\n${candidate.releaseTitle || candidate.sourceName}\n${candidate.fileSize || 'Size unknown'} · ${lnk.label}\n\n${launcher ? 'The launcher controls what downloads and changes. Verify the result there.' : 'This may download a full build. You can inspect each file before applying.'}`,
    confirmText: launcher ? 'Request update' : 'Download for review'
  }))) return;
  if (target !== targetGeneration || payload.gameId !== selectedGameId.value || payload.targetStamp !== selectedGame.value?.targetStamp) return;
  patchBusy.value = true;
  try {
    const r = await api('/api/updates/apply-remote', payload);
    if (r?.ok) {
      notify(r.message || 'Request submitted.');
      await loadDashboardOnly();
      if (!r.launchedExternalUpdater) {
        activeTab.value = 'jobs';
      }
    } else if ((r?.requiresBrowserFallback || r?.download?.requiresBrowserFallback) && /^https?:\/\//i.test(lnk.uri)) {
      notify(`${r.message || 'Hoster requires browser session.'} Opening link in browser — once downloaded, apply the archive below in 1 click!`, true);
      openExternalUrl(lnk.uri);
    } else {
      notify(r?.message || 'Could not start remote in-place update.', true);
    }
  } finally {
    patchBusy.value = false;
  }
}

async function pickPatchArchiveFile() {
  const current = ++pickerGeneration;
  const r = await api('/api/playnite-parity/pick-file', {
    title: 'Select Patch / Update Archive or Setup (.zip, .7z, .rar, .exe)',
    filter: 'Patch Archives & Installers (*.zip;*.7z;*.rar;*.exe)|*.zip;*.7z;*.rar;*.exe|All Files (*.*)|*.*'
  });
  if (current === pickerGeneration && r?.ok && r.path) localPatchPath.value = r.path;
}

async function pickPatchFolder() {
  const current = ++pickerGeneration;
  const r = await api('/api/playnite-parity/pick-folder', { title: 'Select Extracted Patch Folder' });
  if (current === pickerGeneration && r?.ok && r.path) localPatchPath.value = r.path;
}

async function applyLocalPatchNow() {
  if (!selectedGame.value) { notify('Select an installed game first.', true); return; }
  if (!localPatchPath.value.trim()) { notify('Select or paste a local patch archive (.zip/.7z/.rar) or folder path first.', true); return; }
  patchBusy.value = true;
  try {
    const current = targetGeneration;
    const r = await api('/api/updates/apply-local', {
      gameId: selectedGame.value.id, targetStamp: selectedGame.value.targetStamp,
      path: localPatchPath.value.trim(), targetVersion: localTargetVer.value.trim() || null
    });
    await loadDashboardOnly();
    if (current !== targetGeneration) return;
    notify(r?.message || 'Could not read the package.', !r?.ok);
    if (r?.ok && r.upgradeJob) {
      activeTab.value = 'jobs';
      if (r.requiresReview) await reviewFiles('review', r.upgradeJob.id);
    }
  } finally {
    patchBusy.value = false;
  }
}

async function armStandaloneShield() {
  if (!selectedGame.value) return;
  busy.value = true;
  try {
    notify(`Snapshotting 5-Layer Mod, Upscaler DLL & Config Shield for ${selectedGame.value.name}...`);
    const r = await api('/api/updates/arm-shield', { gameId: selectedGame.value.id });
    notify(r?.message || 'Mod & Config Shield snapshotted!', !r?.ok);
    await Promise.all([loadInventory(), loadDashboardOnly()]);
  } finally {
    busy.value = false;
  }
}

async function reviewFiles(endpoint, id) {
  const request = ++reviewGeneration;
  busy.value = true;
  try {
    let r = await api(`/api/updates/${endpoint}`, { id });
    if (request !== reviewGeneration) return;
    if (endpoint === 'recovery' && r?.confirmExit) {
      if (!(await askConfirm({ title: 'Release the installation?', message: r.message, confirmText: 'Installer closed' }))) return;
      if (request !== reviewGeneration) return;
      r = await api('/api/updates/recovery', { id, review: r.review });
    }
    if (endpoint === 'recovery' && !r?.requiresReview) {
      notify(r?.message || 'Could not reconcile this operation.', !r?.ok);
      await Promise.all([loadInventory(true), loadDashboardOnly()]);
      return;
    }
    if (!r?.ok || !r.requiresReview) return notify(r?.message || 'Review unavailable.', true);
    reviewSearch.value = '';
    reviewCount.value = 100;
    fileReview.value = { ...r, endpoint, id };
  } finally { busy.value = false; }
}

async function commitReviewed() {
  const p = fileReview.value;
  if (!p?.review || !p.changes?.length || p.conflicts?.length || busy.value) return;
  busy.value = true;
  try {
    const r = await api(`/api/updates/${p.endpoint}`, { id: p.id, review: p.review });
    notify(r?.message || 'Could not verify changes.', !r?.ok);
    fileReview.value = null;
    await Promise.all([loadInventory(true), loadDashboardOnly(), loadGames(true)]);
  } finally { busy.value = false; }
}

async function discardPackage(id) {
  const r = await api('/api/updates/review', { id, cancel: true });
  notify(r?.message || 'Could not discard the preview.', !r?.ok);
  await loadDashboardOnly();
}

function restoreShieldMods(targetId) { return reviewFiles('restore-shield-mods', targetId); }

async function saveTrackingOverride() {
  if (!selectedGame.value) return;
  busy.value = true;
  try {
    const r = await api('/api/updates/override', {
      gameId: selectedGame.value.id,
      customInstalledVersion: overrideForm.value.customInstalledVersion.trim(),
      gitHubRepo: overrideForm.value.gitHubRepo.trim(),
      pinnedSteamAppId: overrideForm.value.pinnedSteamAppId.trim(),
      pinnedGogProductId: overrideForm.value.pinnedGogProductId.trim(),
      ignoreUpdates: !!overrideForm.value.ignoreUpdates
    });
    notify(r?.message || 'Saved game update tracking settings.', !r?.ok);
    await loadInventory();
  } finally {
    busy.value = false;
  }
}

function rollbackUpdate(rec) { return reviewFiles('rollback', rec.id); }

async function deleteShield(rec) {
  if (!(await askConfirm({ title: 'Remove this backup?', danger: true, message: `${rec.gameName}\n${rec.shieldBackupDir}\nUndo and restoration from this backup will be unavailable.`, confirmText: 'Remove backup' }))) return;
  busy.value = true;
  try {
    const r = await api('/api/updates/delete-shield', { id: rec.id });
    notify(r?.message || 'Cleaned shield backup.', !r?.ok);
    await Promise.all([loadInventory(), loadDashboardOnly()]);
  } finally {
    busy.value = false;
  }
}

async function deleteAllVerifiedShields() {
  if (!(await askConfirm('Delete ALL verified .ucc-update-shield backup folders to reclaim disk space?', 'Delete Shield Backup Folders'))) return;
  busy.value = true;
  try {
    const r = await api('/api/updates/delete-all-shields', {});
    notify(r?.message || 'Cleaned all verified shield backups.', !r?.ok);
    await Promise.all([loadInventory(), loadDashboardOnly()]);
  } finally {
    busy.value = false;
  }
}

async function runPatchInstaller(job) {
  if (job.phase !== 'ReadyForPatchInstaller' || !(await askConfirm({
    title: 'Run this external installer?', danger: true,
    message: `${job.gameName}\n${job.patchInstallerExe}\nSHA-256 · ${job.installerHash}\nTarget · ${job.installDir}\n\nVerify the publisher and destination. The wizard controls which files change. UCC cannot undo this installation.`,
    confirmText: 'Open installer'
  }))) return;
  const r = await api('/api/updates/run-installer', { jobId: job.id });
  notify(r?.message || 'Launched patch installer.', !r?.ok);
  await loadDashboardOnly();
}

async function openDir(dir) {
  if (!dir) return;
  await api('/api/setup/open-dir', { dir });
}
</script>

<template>
  <div v-if="embedded || store.updatesModal?.open" :class="embedded ? '' : 'modal-backdrop'" @click.self="!embedded && close()" :style="embedded ? '' : 'z-index:1160;'">
    <div :class="embedded ? 'card accent-teal' : 'modal-box'" :style="embedded ? 'margin-bottom:14px;' : 'max-width:1160px;width:96vw;max-height:90vh;display:flex;flex-direction:column;overflow:hidden;'">
      <div v-if="fileReview" class="modal-backdrop" style="z-index:1250" @click.stop>
        <section class="modal-box" role="dialog" aria-modal="true" aria-label="Review file operations" style="width:min(92vw,900px);max-height:86vh;display:flex;flex-direction:column;gap:12px">
          <h2 style="margin:0;font-size:16px">{{ fileReview.label }}</h2>
          <code style="overflow-wrap:anywhere">{{ fileReview.directory }}</code>
          <div>{{ fileReview.changes.length }} changes · {{ fileReview.kept.length }} protected · {{ fileReview.conflicts.length }} conflicts</div>
          <input class="input" v-model="reviewSearch" placeholder="Find a file" aria-label="Filter reviewed files" />
          <div style="overflow:auto;min-height:72px;max-height:48vh;overflow-wrap:anywhere">
            <div v-if="fileReview.conflicts.length" role="alert" style="color:var(--text-rose)">
              Newer edits or missing backups prevent this operation.
              <div v-for="item in fileReview.conflicts" :key="item">{{ item }}</div>
            </div>
            <details v-if="fileReview.kept.length"><summary>Protected files</summary>
              <div v-for="item in fileReview.kept" :key="item">{{ item }}</div>
            </details>
            <details v-for="c in matchingChanges.slice(0, reviewCount)" :key="c.relative" style="padding:6px;border-bottom:1px solid var(--border)">
              <summary style="cursor:pointer"><b>{{ c.action }}</b> · {{ c.relative }} · {{ c.bytes.toLocaleString() }} bytes</summary>
              <div>Before · {{ c.before || 'Absent' }}</div><div>After · {{ c.after || 'Absent' }}</div>
            </details>
            <button type="button" class="btn btn-sm" v-if="matchingChanges.length > reviewCount" @click="reviewCount += 100">Next 100 files</button>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm" :disabled="busy" @click="fileReview = null">Cancel</button>
            <button class="btn btn-sm btn-amber" :disabled="busy || !fileReview.changes.length || fileReview.conflicts.length > 0" @click="commitReviewed">
              {{ busy ? 'Verifying…' : `Apply all ${fileReview.changes.length} changes` }}
            </button>
          </div>
        </section>
      </div>
      <div v-if="batchReview" class="modal-backdrop" style="z-index:1250" @click.stop>
        <section class="modal-box" role="dialog" aria-modal="true" aria-label="Review packages" style="width:min(94vw,800px);max-height:86vh;display:flex;flex-direction:column;gap:12px">
          <h2 style="margin:0;font-size:16px">Review {{ batchReview.offers.length }} downloads · {{ (batchReview.offers.reduce((sum,o) => sum + o.bytes, 0) / 1e9).toFixed(3) }} GB</h2>
          <div>{{ batchReview.limit ? batchReview.limit + ' GB per package' : 'No size limit' }} · Only unambiguous archives from your linked GitHub repositories with known sizes. Review the files after downloading.</div>
          <div style="overflow:auto;min-height:72px;max-height:48vh;overflow-wrap:anywhere">
            <div v-for="o in batchReview.offers" :key="o.id" style="padding:6px;border-bottom:1px solid var(--border)">
              <strong>{{ o.name }} · {{ o.version }}</strong> · {{ o.bytes.toLocaleString() }} bytes
              <div>{{ o.source }} · {{ o.label }} · {{ o.delta ? 'Patch label' : 'Full or unclassified build' }}</div>
              <code>{{ o.digest || 'No published checksum' }}</code>
            </div>
            <details v-if="batchReview.skipped.length" open><summary>{{ batchReview.skipped.length }} individual checks</summary>
              <div v-for="(item,index) in batchReview.skipped" :key="index">{{ item }}</div>
            </details>
          </div>
          <div class="btn-row">
            <button type="button" class="btn btn-sm" :disabled="batchPatchBusy" @click="batchReview = null">Cancel</button>
            <button type="button" class="btn btn-sm btn-amber" :disabled="batchPatchBusy || !batchReview.offers.length" @click="submitBatch">Download reviewed packages</button>
          </div>
        </section>
      </div>
      <!-- Header -->
      <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;padding-bottom:10px;border-bottom:1px solid var(--border);flex-wrap:wrap;">
        <div>
          <h2 style="margin:0;font-size:16px;font-weight:800;color:var(--text-main);display:flex;align-items:center;gap:8px;">
            <BreezeIcon name="refresh" :size="17" />
            Universal Game &amp; DRM-Free Update Center ({{ displayInstalledCount }} Installed Games)
          </h2>
          <div style="font-size:11.5px;color:var(--text-muted);margin-top:2px;">
            Installed builds · source checks · file previews · verified undo
          </div>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-lime" :disabled="hdrBatchBusy" @click="runBatchUpdateAllHdrShaders" title="Downloads each unique upstream RenoDX .addon64/.addon32 shader once and updates all matching HDR-modded games with .bak rollback safety!">
            {{ hdrBatchBusy ? 'Updating HDR Shaders...' : 'Update All RenoDX Shaders (.bak)' }}
          </button>
          <button class="btn btn-sm btn-teal" :disabled="updateAllBusy" @click="runUnifiedUpdateAll" title="Checks store queues, build evidence and HDR shader offers without starting installs.">
            <BreezeIcon name="refresh" :size="13" />
            {{ updateAllBusy ? 'Scanning All...' : 'Check launchers & HDR mods' }}
          </button>
          <button class="btn btn-sm btn-emerald" :disabled="batchPatchBusy" @click="runBatchAutoPatchReady(true)" title="Review exact packages and sizes. Store-managed downloads need a separate launcher action.">
            <BreezeIcon name="zap" :size="13" />
            {{ batchPatchBusy ? 'Checking…' : `Review patch packages (${deltaPatchCount})` }}
          </button>
          <button class="btn btn-sm" :disabled="batchPatchBusy" @click="runBatchAutoPatchReady(false)">Review full builds too</button>
          <button v-if="!embedded" class="btn btn-sm btn-rose" @click="close"><BreezeIcon name="x" :size="14" /> Close</button>
        </div>
      </div>

      <!-- Unified Update-All Result Banner -->
      <div v-if="updateAllSummary" class="card accent-emerald" style="margin-top:10px;padding:9px 13px;display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
        <div style="font-size:12px;">
          <strong style="color:var(--text-emerald);">Source checks</strong>
          <span style="margin-left:6px;color:var(--text-main);">{{ updateAllSummary.message }}</span>
        </div>
        <button class="btn btn-sm btn-rose" @click="updateAllSummary = null">Dismiss</button>
      </div>

      <!-- 4 Studio Tabs -->
      <div class="btn-row" style="padding:10px 0;border-bottom:1px solid var(--border);flex-wrap:wrap;gap:6px;">
        <button class="btn btn-sm btn-emerald" :class="activeTab === 'scanner' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'scanner'">
          1. Version &amp; Update Scanner ({{ displayInstalledCount }})
        </button>
        <button class="btn btn-sm btn-teal" :class="activeTab === 'patcher' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'patcher'">
          2. Patch review &amp; sources
        </button>
        <button class="btn btn-sm btn-cyan" :class="activeTab === 'jobs' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'jobs'">
          3. Active Update Jobs ({{ dashboard.activeUpgradeJobs?.length || 0 }})
        </button>
        <button class="btn btn-sm btn-amber" :class="activeTab === 'history' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'history'">
          4. Update Ledger &amp; reviewable undo ({{ dashboard.history?.length || 0 }})
        </button>
      </div>

      <div v-if="dashboard.ledgerError" role="alert" class="callout warn">{{ dashboard.ledgerError }}</div>
      <button v-if="dashboard.pending?.length && activeTab !== 'jobs'" class="btn btn-sm btn-amber" @click="activeTab = 'jobs'">
        Review {{ dashboard.pending.length }} reserved installation(s) in Update Jobs
      </button>
      <!-- Scrollable Body -->
      <div style="overflow-y:auto;padding-top:12px;flex:1;">

        <!-- TAB 1: UNIVERSAL VERSION & UPDATE SCANNER -->
        <div v-if="activeTab === 'scanner'" style="display:flex;flex-direction:column;gap:10px;">
          <!-- Hands-Free Automation & Drop-Folder Watcher Strip -->
          <div class="card accent-purple" style="padding:10px 14px;">
            <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;margin-bottom:7px;">
              <div>
                <strong style="font-size:12.8px;color:var(--text-main);">Hands-Free Auto-Updater &amp; Drop-Folder Watcher (Pauses Automatically During 3D Games)</strong>
                <div style="font-size:11.2px;color:var(--text-muted);margin-top:1px;">
                  Drop any <code>.zip</code> / <code>.7z</code> / <code>.rar</code> patch into <code>{{ dashboard.automation?.dropFolderPath || 'Downloads\\UCC-AutoPatches' }}</code> to prepare a preview. Original files stay in place.
                  <span v-if="dashboard.automation?.lastDropAppliedNote" class="badge badge-emerald" style="margin-left:5px;">Last Drop: {{ dashboard.automation.lastDropAppliedNote }}</span>
                  <span v-if="dashboard.automation?.lastAutoScanIso" class="badge badge-cyan" style="margin-left:5px;">Last Idle Scan: {{ dashboard.automation.lastAutoScanIso }}</span>
                </div>
              </div>
              <div class="btn-row" style="flex-wrap:wrap;gap:6px;">
                <button class="btn btn-sm btn-cyan" @click="openAutoDropFolder">Open Auto-Patch Drop Folder</button>
                <button class="btn btn-sm btn-teal" :disabled="dropScanBusy" @click="scanAutoDropFolderNow">
                  {{ dropScanBusy ? 'Applying...' : `Prepare previews (${dashboard.automation?.pendingDropArchives || 0})` }}
                </button>
              </div>
            </div>
            <div style="display:flex;align-items:center;gap:16px;flex-wrap:wrap;font-size:11.6px;">
              <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;">
                <input type="checkbox" :checked="!!dashboard.automation?.autoWatchDropFolder" @change="updateAutoCfg({ autoWatchDropFolder: $event.target.checked })" />
                Auto-Watch Drop Folder
              </label>
              <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;">
                <input type="checkbox" :checked="!!dashboard.automation?.idleAutoScanEnabled" @change="updateAutoCfg({ idleAutoScanEnabled: $event.target.checked })" />
                Idle Desktop Auto-Scan
              </label>
              <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;">
                <input type="checkbox" :checked="!!dashboard.automation?.idleAutoPatchDeltasEnabled" @change="updateAutoCfg({ idleAutoPatchDeltasEnabled: $event.target.checked })" />
                Prepare patch list after idle scans
                <small v-if="dashboard.automation?.lastBatchNote">{{ dashboard.automation.lastBatchNote }}</small>
              </label>
              <label style="display:inline-flex;align-items:center;gap:5px;color:var(--text-muted);">
                Every:
                <select class="select" style="padding:3px 7px;font-size:11.3px;" :value="dashboard.automation?.idleScanIntervalHours ?? 6" @change="updateAutoCfg({ idleScanIntervalHours: Number($event.target.value) })">
                  <option :value="2">2 hours</option>
                  <option :value="6">6 hours</option>
                  <option :value="12">12 hours</option>
                  <option :value="24">24 hours</option>
                </select>
              </label>
              <label style="display:inline-flex;align-items:center;gap:5px;color:var(--text-muted);" title="Prevents auto-downloading 100+ GB full-game re-downloads unless you explicitly choose No Size Cap">
                Per-package size limit
                <select class="select" style="padding:3px 7px;font-size:11.3px;" :value="dashboard.automation?.maxAutoPatchSizeGb ?? 12" @change="updateAutoCfg({ maxAutoPatchSizeGb: Number($event.target.value) })">
                  <option :value="5">≤ 5 GB</option>
                  <option :value="12">≤ 12 GB (Smart Default)</option>
                  <option :value="35">≤ 35 GB</option>
                  <option :value="0">No cap · known sizes only</option>
                </select>
              </label>
            </div>
          </div>

          <div class="card accent-cyan" style="padding:11px 14px;">
            <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
              <div style="flex:1;min-width:260px;">
                <div style="font-weight:700;font-size:13px;">Multi-Channel Installed Version Fingerprinter &amp; Upstream Build Scanner</div>
                <div style="font-size:11.5px;color:var(--text-muted);margin-top:2px;">
                  Reads folder version tags (<code>v1.4.0</code>, <code>v2023.06.17</code>), GOG Galaxy SQLite + <code>goggame-*.info</code>, Epic <code>.item</code> + Legendary, Unity <code>bundleVersion</code>, Unreal <code>Build.version</code>, Steam <code>buildid</code> &amp; PE <code>.exe</code> versions — and compares against GOG Public Builds API, Hydra 24-Source Feeds, Steam Patchnotes &amp; GitHub Releases.
                </div>
              </div>
              <div class="btn-row" style="flex-wrap:wrap;">
                <label style="font-size:11.5px;color:var(--text-muted);display:flex;align-items:center;gap:5px;">
                  Batch Cap:
                  <select v-model.number="scanCap" class="select" style="padding:4px 7px;font-size:11.5px;">
                    <option :value="40">40 games</option>
                    <option :value="80">80 games</option>
                    <option :value="220">220 games</option>
                    <option :value="500">All (500)</option>
                  </select>
                </label>
                <button class="btn btn-sm btn-amber" :disabled="scanBusy" @click="runBatchScan('drmfree-and-gog')">
                  {{ scanBusy ? 'Scanning Upstream...' : 'Scan DRM-Free, GOG & Epic Updates' }}
                </button>
                <button class="btn btn-sm btn-cyan" :disabled="scanBusy" @click="runBatchScan('all')">
                  Scan All Channels
                </button>
              </div>
            </div>
          </div>

          <!-- Filter Chips & Search -->
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
            <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
              <button class="chip" :class="{ active: channelFilter === 'all' }" @click="channelFilter = 'all'">
                All Installed ({{ inventory.totalInstalled }})
              </button>
              <button class="chip emerald" :class="{ active: channelFilter === 'delta_patches' }" @click="channelFilter = 'delta_patches'" title="Packages labeled as patches. Check size and source.">
                Delta Patches Only ({{ deltaPatchCount }})
              </button>
              <button class="chip amber" :class="{ active: channelFilter === 'full_redownloads' }" @click="channelFilter = 'full_redownloads'" title="Upstream only hosts a complete newer build archive (full re-download, not a delta patch)">
                Full Re-Downloads ({{ fullRedownloadCount }})
              </button>
              <button class="chip cyan" :class="{ active: channelFilter === 'announced' }" @click="channelFilter = 'announced'" title="Official patch announced upstream — drop a local patch archive or wait for patch upload">
                Patch Announced ({{ announcedOnlyCount }})
              </button>
              <button class="chip" :class="{ active: channelFilter === 'updates' }" @click="channelFilter = 'updates'">
                All Updates ({{ inventory.counts?.updatesAvailable || 0 }})
              </button>
              <button class="chip amber" :class="{ active: channelFilter === 'DRM-Free' }" @click="channelFilter = 'DRM-Free'">
                DRM-Free ({{ inventory.counts?.drmFree || 0 }})
              </button>
              <button class="chip" :class="{ active: channelFilter === 'GOG' }" @click="channelFilter = 'GOG'">
                GOG ({{ inventory.counts?.gog || 0 }})
              </button>
              <button class="chip indigo" :class="{ active: channelFilter === 'Epic' }" @click="channelFilter = 'Epic'">
                Epic ({{ inventory.counts?.epic || 0 }})
              </button>
              <button class="chip" :class="{ active: channelFilter === 'Steam' }" @click="channelFilter = 'Steam'">
                Steam ({{ inventory.counts?.steam || 0 }})
              </button>
            </div>
            <div class="btn-row" style="gap:6px;">
              <input
                v-model="searchQuery"
                class="input"
                placeholder="Search game title, version, folder, or patch note..."
                style="width:275px;padding:5px 10px;font-size:12px;"
              />
              <button
                class="btn btn-sm btn-amber"
                :class="updatesFilterCount > 0 ? 'tab-active' : 'tab-idle'"
                :disabled="updatesFilterCount === 0"
                title="Clear update channel filter &amp; search query"
                @click="clearAllUpdaterFilters"
              >
                <BreezeIcon name="x" :size="11" /> Clear All Filters{{ updatesFilterCount > 0 ? ` (${updatesFilterCount})` : '' }}
              </button>
            </div>
          </div>

          <!-- Games Version Inventory List -->
          <div style="display:flex;flex-direction:column;gap:7px;">
            <div
              v-for="g in visibleRows"
              :key="g.id"
              class="card"
              :class="g.hasUpdate ? 'accent-emerald' : ''"
              style="padding:10px 13px;display:flex;justify-content:space-between;align-items:center;gap:12px;flex-wrap:wrap;"
            >
              <div style="min-width:240px;flex:1.4;">
                <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                  <strong style="font-size:13.2px;color:var(--text-main);">{{ g.name }}</strong>
                  <span class="badge" :class="channelBadgeClass(g.channel)">{{ g.channel }}</span>
                  <span class="badge badge-teal" :title="`Detected via ${g.versionSource}`">{{ g.localVersion }}</span>
                  <span v-if="g.localBuildDate" style="font-size:10.8px;color:var(--text-muted);">({{ g.localBuildDate }} • {{ g.versionSource }})</span>
                  <span v-if="g.ignoreUpdates" class="badge badge-copper">Pinned / Ignored</span>
                </div>
                <div style="font-size:11px;color:var(--text-muted);margin-top:3px;word-break:break-all;">
                  {{ g.installDir }}
                </div>
                <div v-if="g.protectedBadges?.length" style="display:flex;gap:5px;flex-wrap:wrap;margin-top:5px;">
                  <span v-for="b in g.protectedBadges" :key="b" class="badge badge-purple" style="font-size:10px;" title="Automatically backed up and preserved during in-place updates">
                    Detected · {{ b }}
                  </span>
                </div>
              </div>

              <!-- Upstream Comparison Verdict -->
              <div style="min-width:210px;flex:1;">
                <template v-if="g.hasUpdate">
                  <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                    <span v-if="g.updateDeliveryType === 'launcher'" class="badge badge-cyan">Check {{ g.channel }} · launcher controls the download</span>
                    <span v-else-if="g.updateDeliveryType === 'delta_patch'" class="badge badge-emerald">
                      DELTA PATCH: {{ g.upstream?.latestVersion || 'Ready' }}{{ g.deltaPatchCandidateSize ? ` (${g.deltaPatchCandidateSize})` : '' }}
                    </span>
                    <span v-else-if="g.updateDeliveryType === 'full_redownload'" class="badge badge-amber" title="Upstream only hosts a full build archive, not a small delta patch">
                      FULL RE-DOWNLOAD{{ g.fullBuildCandidateSize ? ` (${g.fullBuildCandidateSize})` : '' }}: {{ g.upstream?.latestVersion || 'New Build' }}
                    </span>
                    <span v-else class="badge badge-cyan">
                      PATCH ANNOUNCED: {{ g.upstream?.latestVersion || 'New Patch' }}
                    </span>
                    <span v-if="g.upstream?.latestSource" style="font-size:11px;color:var(--text-cyan);">{{ g.upstream.latestSource }}</span>
                  </div>
                  <div style="font-size:11.2px;color:var(--text-main);margin-top:3px;">
                    {{ g.upstream?.summaryNote || 'Newer build detected upstream.' }}
                  </div>
                </template>
                <template v-else-if="g.upstream?.updateConfidence === 'patch-announced'">
                  <span class="badge badge-amber">Official Patch News ({{ g.upstream.officialPatchDate }})</span>
                  <div style="font-size:11px;color:var(--text-muted);margin-top:3px;">{{ g.upstream.officialPatchTitle }}</div>
                </template>
                <template v-else-if="g.upstream?.updateConfidence==='up-to-date'">
                  <span class="badge badge-teal">Up to Date {{ g.upstream.latestVersion ? `(${g.upstream.latestVersion})` : '' }}</span>
                  <div style="font-size:10.8px;color:var(--text-muted);margin-top:2px;">
                    {{ g.upstream.summaryNote || `Checked ${g.upstream.checkedAtIso}` }}
                  </div>
                </template>
                <template v-else-if="g.upstream?.checkedAtIso || g.steamEvidence?.checkLauncher">
                  <span class="badge badge-amber">Unverified</span>
                  <div>{{g.upstream?.summaryNote||'Check Steam for the current build.'}}</div>
                </template>
                <template v-else>
                  <span style="font-size:11.2px;color:var(--text-muted);">Click Check &amp; Patch to query upstream feeds</span>
                </template>
              </div>

              <!-- Row Actions -->
              <div class="btn-row" style="flex-wrap:wrap;">
                <button
                  class="btn btn-sm"
                  :class="g.updateDeliveryType === 'delta_patch' ? 'btn-emerald' : (g.updateDeliveryType === 'full_redownload' ? 'btn-amber' : 'btn-cyan')"
                  @click="openGameInPatcher(g, true)"
                >
                  {{ g.updateDeliveryType === 'delta_patch' ? 'Review package' : (g.updateDeliveryType === 'full_redownload' ? 'Full Re-Download / Local Patch' : (g.hasUpdate ? 'Sources & Local Patch' : 'Check & Patch')) }}
                </button>
                <button v-if="g.canRollback" class="btn btn-sm btn-purple" @click="activeTab = 'history'">
                  Rollback Ready
                </button>
                <button v-if="g.installDir" class="btn btn-sm btn-cyan" @click="openDir(g.installDir)" title="Open installed game directory">
                  Folder
                </button>
              </div>
            </div>

            <div v-if="filteredRows.length > shownLimit" style="text-align:center;padding:8px;">
              <button class="btn btn-sm btn-cyan" @click="shownLimit += 200">
                Show More ({{ filteredRows.length - shownLimit }} remaining)
              </button>
            </div>
            <div v-if="!filteredRows.length && !busy" class="card" style="padding:18px;text-align:center;color:var(--text-muted);">
              No installed games match the current filter.
            </div>
          </div>
        </div>

        <!-- TAB 2: SAFE IN-PLACE DRM-FREE PATCHER, UPSTREAM SOURCES & TRACKING OVERRIDES -->
        <div v-else-if="activeTab === 'patcher'" style="display:flex;flex-direction:column;gap:12px;">
          <!-- Target Game Picker -->
          <div class="card accent-amber" style="padding:12px 14px;">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
              <div style="flex:1;min-width:260px;">
                <label style="font-size:11.5px;font-weight:700;color:var(--text-muted);display:block;margin-bottom:4px;">Target Installed Game:</label>
                <select v-model="selectedGameId" class="select" style="width:100%;padding:6px 10px;font-size:13px;">
                  <option v-for="g in inventory.games" :key="g.id" :value="g.id">
                    [{{ g.channel }}] {{ g.name }} — Local: {{ g.localVersion }} {{ g.hasUpdate ? ` -> UPDATE: ${g.upstream?.latestVersion || 'Ready'}` : '' }}
                  </option>
                </select>
              </div>
              <div class="btn-row" style="flex-wrap:wrap;">
                <button class="btn btn-cyan" :disabled="checkBusy || !selectedGame" @click="checkSelectedGameUpstream">
                  <BreezeIcon name="refresh" :size="13" />
                  {{ checkBusy ? 'Querying GOG + Hydra + Steam + GitHub...' : 'Check Upstream Builds & Sources Now' }}
                </button>
                <button class="btn btn-purple" :disabled="busy || !selectedGame" @click="armStandaloneShield" title="Snapshots RenoDX/OptiScaler/SpecialK/BepInEx/ASI mods, upgraded DLSS/FSR/XeSS DLL versions, and tuned in-folder configs before running Steam/Epic/GOG Verify or external patchers!">
                  Snapshot Mod &amp; Config Shield
                </button>
                <button class="btn btn-teal" :disabled="busy || !selectedGame" @click="restoreShieldMods(selectedGame?.id, selectedGame?.name)" title="Restores shielded mods, blocks upscaler DLL downgrades, and merges tuned configs after Steam Verify or an external .exe patcher!">
                  Restore Shielded Mods &amp; Configs
                </button>
                <button v-if="selectedGame?.installDir" class="btn btn-cyan" @click="openDir(selectedGame.installDir)">Open Game Folder</button>
              </div>
            </div>

            <div v-if="selectedGame" style="margin-top:9px;font-size:11.8px;display:flex;gap:8px;flex-wrap:wrap;align-items:center;">
              <span class="badge" :class="channelBadgeClass(selectedGame.channel)">{{ selectedGame.channel }}</span>
              <span>Installed Version: <strong style="color:var(--text-emerald);">{{ selectedGame.localVersion }}</strong> ({{ selectedGame.versionSource }})</span>
              <span v-if="selectedGame.localBuildDate" style="color:var(--text-muted);">• Build Date: {{ selectedGame.localBuildDate }}</span>
              <span v-if="selectedGame.steamAppId" style="color:var(--text-muted);">• SteamID: {{ selectedGame.steamAppId }}</span>
              <span v-if="selectedGame.gogProductId" style="color:var(--text-muted);">• GOG ID: {{ selectedGame.gogProductId }}</span>
              <span v-for="b in (selectedGame.protectedBadges || [])" :key="b" class="badge badge-purple">Detected · {{ b }}</span>
            </div>
          </div>

          <!-- Panel A: Live Upstream Builds & 1-Click Remote In-Place Upgrade -->
          <div class="card">
            <div class="card-title">
              <span>Available sources and packages</span>
              <span v-if="singleCheckResult?.updateAvailable" class="badge badge-emerald">Newer Build: {{ singleCheckResult.latestVersion }}</span>
            </div>

            <div v-if="singleCheckResult" style="margin-bottom:10px;padding:8px 11px;background:var(--surface-row);border-radius:var(--radius-sm);font-size:12px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
              <div>
                <strong>Verdict:</strong> {{ singleCheckResult.summaryNote || 'Checked upstream catalogs.' }}
                <span v-if="singleCheckResult.officialPatchTitle" style="color:var(--text-cyan);margin-left:6px;">
                  • Latest Steam Patchnote: "{{ singleCheckResult.officialPatchTitle }}" ({{ singleCheckResult.officialPatchDate }})
                </span>
              </div>
              <button v-if="singleCheckResult.officialPatchUrl" class="btn btn-sm btn-lime" @click="openExternalUrl(singleCheckResult.officialPatchUrl)">
                Read Official Patchnotes
              </button>
            </div>

            <div v-if="singleCheckResult?.candidates?.length" style="display:flex;flex-direction:column;gap:8px;max-height:300px;overflow-y:auto;">
              <div
                v-for="(c, idx) in singleCheckResult.candidates"
                :key="idx"
                style="padding:9px 11px;background:var(--surface-row);border:1px solid var(--border);border-radius:var(--radius-sm);display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;"
              >
                <div style="min-width:240px;flex:1;">
                  <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                    <span class="badge" :class="c.isNewerThanLocal ? 'badge-emerald' : 'badge-cyan'">{{ c.sourceName }}</span>
                    <span v-if="c.isNewerThanLocal" class="badge badge-emerald">NEWER: {{ c.detectedVersion || 'New Build' }}</span>
                    <span v-else-if="c.detectedVersion" class="badge badge-teal">v{{ c.detectedVersion }}</span>
                    <span v-if="isDeltaCandidate(c)" class="badge badge-emerald">PATCH LABEL</span>
                    <span v-else-if="isSmartDeltaCandidate(c)" class="badge badge-teal">PARTIAL DOWNLOAD POSSIBLE</span>
                    <span v-else-if="c.kind === 'gog-client-unmanaged'" class="badge badge-cyan">GOG GALAXY (IF OWNED)</span>
                    <span v-else class="badge badge-amber">SOLID FULL ARCHIVE</span>
                    <span v-if="c.fileSize" style="font-size:11px;color:var(--text-muted);">{{ c.fileSize }}</span>
                    <span v-if="c.publishedDate" style="font-size:11px;color:var(--text-muted);">• {{ c.publishedDate }}</span>
                  </div>
                  <div style="font-size:12.2px;font-weight:600;margin-top:3px;">{{ c.releaseTitle }}</div>
                  <div v-if="c.newerReason" style="font-size:11px;color:var(--text-emerald);margin-top:1px;">{{ c.newerReason }}</div>
                </div>

                <div class="btn-row" style="flex-wrap:wrap;">
                  <template v-for="(lnk, lIdx) in (c.links || []).slice(0, 4)" :key="lIdx">
                    <button
                      class="btn btn-sm"
                      :class="isDeltaCandidate(c) ? 'btn-emerald' : (isSmartDeltaCandidate(c) ? 'btn-teal' : (isLauncherProtocolLink(c, lnk) ? 'btn-cyan' : 'btn-amber'))"
                      :disabled="patchBusy"
                      @click="triggerRemoteInPlaceUpgrade(c, lnk)"
                      title="Check the destination, provider and size before continuing"
                    >
                      {{ isLauncherProtocolLink(c, lnk) ? 'Open launcher' : 'Download for review' }} · {{ lnk.label }}
                    </button>
                    <button
                      v-if="!lnk.isMagnet && lnk.uri.startsWith('http')"
                      class="btn btn-sm btn-cyan"
                      @click="openExternalUrl(lnk.uri)"
                      title="Open link in browser (then apply downloaded archive below)"
                    >
                      Browser
                    </button>
                  </template>
                </div>
              </div>
            </div>
            <div v-else style="font-size:12px;color:var(--text-muted);">
              Click <strong>Check Upstream Builds &amp; Sources Now</strong> above to query GOG Content-System Builds, Hydra 24-Source Cloud Feeds, Custom JSON Sources, Steam Official Patchnotes, Legendary Epic CDN, and GitHub Releases for this game.
            </div>
          </div>

          <!-- Panel B: Apply Local Patch Archive (.zip/.7z/.rar/.exe) or Extracted Folder In-Place -->
          <div class="grid-2">
            <div class="card accent-emerald">
              <div class="card-title">
                <span>Inspect a local update</span>
              </div>
              <div style="font-size:11.5px;color:var(--text-muted);line-height:1.45;margin-bottom:9px;">
                Select a trusted package. Check the game, destination and file list before applying.
                UCC records each replacement for undo and leaves current saves alone. External installers control their own changes.
              </div>
              <div style="display:flex;gap:6px;margin-bottom:7px;flex-wrap:wrap;">
                <input
                  v-model="localPatchPath"
                  class="input"
                  placeholder="Path to patch .zip / .7z / .rar / .exe or extracted update folder..."
                  style="flex:1;min-width:210px;"
                />
                <button class="btn btn-sm btn-lime" @click="pickPatchArchiveFile">Browse File</button>
                <button class="btn btn-sm btn-lime" @click="pickPatchFolder">Browse Folder</button>
              </div>
              <div style="display:flex;gap:8px;align-items:center;flex-wrap:wrap;">
                <input
                  v-model="localTargetVer"
                  class="input"
                  placeholder="Target Version Stamp (e.g. 1.6.1 — optional, auto-detected)"
                  style="width:270px;"
                />
                <button class="btn btn-emerald" :disabled="patchBusy || !selectedGame" @click="applyLocalPatchNow">
                  {{ patchBusy ? 'Preparing preview…' : 'Preview changes' }}
                </button>
              </div>
            </div>

            <!-- Panel C: Per-Game Version Pin, GitHub Releases Repo & Store ID Override -->
            <div class="card">
              <div class="card-title">
                <span>Per-Game Version Pin, GitHub Releases Feed &amp; Store IDs</span>
              </div>
              <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;margin-bottom:8px;">
                <div>
                  <label style="font-size:11px;color:var(--text-muted);">Custom Installed Version Override</label>
                  <input v-model="overrideForm.customInstalledVersion" class="input" placeholder="e.g. 1.4.0 (leave blank for auto)" />
                </div>
                <div>
                  <label style="font-size:11px;color:var(--text-muted);">GitHub Releases Repo (owner/repo)</label>
                  <input v-model="overrideForm.gitHubRepo" class="input" placeholder="e.g. HarbourMasters/Shipwright" />
                </div>
                <div>
                  <label style="font-size:11px;color:var(--text-muted);">Pinned Steam AppID</label>
                  <input v-model="overrideForm.pinnedSteamAppId" class="input" placeholder="e.g. 2366980" />
                </div>
                <div>
                  <label style="font-size:11px;color:var(--text-muted);">Pinned GOG Product ID</label>
                  <input v-model="overrideForm.pinnedGogProductId" class="input" placeholder="e.g. 1207658924" />
                </div>
              </div>
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
                <label style="font-size:12px;display:flex;align-items:center;gap:6px;cursor:pointer;">
                  <input type="checkbox" v-model="overrideForm.ignoreUpdates" />
                  Pin current version (ignore upstream update alerts for this game)
                </label>
                <button class="btn btn-sm btn-cyan" :disabled="busy || !selectedGame" @click="saveTrackingOverride">
                  Save Tracking Settings
                </button>
              </div>
            </div>
          </div>
        </div>

        <!-- TAB 3: ACTIVE UPDATE JOBS & MULTI-LAUNCHER QUEUE -->
        <div v-else-if="activeTab === 'jobs'" style="display:flex;flex-direction:column;gap:10px;">
          <div v-for="p in dashboard.pending" :key="p.id" class="card accent-amber" style="overflow-wrap:anywhere">
            <strong>{{ p.gameName }} · {{ p.kind }} · {{ p.running ? 'Waiting for installer' : 'Recovery pending' }}</strong>
            <div>{{ p.installDir }}</div>
            <div>Backup · {{ p.shieldBackupDir }}</div>
            <div v-if="!p.running">
              <p>{{ p.kind === 'installer' ? 'Check that every installer has exited before releasing this installation.' : 'UCC will check the receipt first. Review any remaining file changes before reversing them.' }}</p>
              <button class="btn btn-sm btn-amber" :disabled="busy" @click="reviewFiles('recovery', p.id)">
                {{ p.kind === 'installer' ? 'Review installer exit' : 'Review recovery' }}
              </button>
            </div>
          </div>
          <div class="card accent-cyan" style="padding:11px 14px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
            <div>
              <strong style="font-size:13px;">Live In-Place Upgrade Pipeline &amp; Headless Legendary Status</strong>
              <div style="font-size:11.5px;color:var(--text-muted);margin-top:2px;">
                Headless Epic CLI (Legendary):
                <strong :style="{ color: dashboard.legendary?.installed ? 'var(--text-emerald)' : 'var(--text-amber)' }">
                  {{ dashboard.legendary?.installed ? `Installed (${dashboard.legendary.loggedInUser || 'Ready'})` : 'Not Installed' }}
                </strong>
                • Underlying segmented HTTP / Debrid / MonoTorrent byte streams also appear in Downloads &amp; Queue.
              </div>
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-cyan" @click="close(); switchTab('tab-downloads')">Open Full Downloads &amp; Queue</button>
              <button class="btn btn-sm btn-cyan" @click="loadDashboardOnly">Refresh</button>
            </div>
          </div>

          <div v-if="dashboard.activeUpgradeJobs?.length" style="display:flex;flex-direction:column;gap:8px;">
            <div
              v-for="j in dashboard.activeUpgradeJobs"
              :key="j.id"
              class="card"
              :class="j.isError ? 'accent-rose' : (j.phase === 'Completed' ? 'accent-emerald' : 'accent-cyan')"
              style="padding:11px 14px;"
            >
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
                <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
                  <strong style="font-size:13.5px;">{{ j.gameName }}</strong>
                  <span class="badge badge-teal">Target: {{ j.targetVersion }}</span>
                  <span class="badge" :class="phaseBadgeClass(j.phase, j.isError)">{{ j.phase }}</span>
                  <span style="font-size:11px;color:var(--text-muted);">{{ j.sourceLabel }} • Started {{ j.startedAt }}</span>
                </div>
                <div class="btn-row" style="flex-wrap:wrap;">
                  <button v-if="j.phase === 'ReviewRequired'" class="btn btn-sm btn-teal" :disabled="busy" @click="reviewFiles('review', j.id)">Review changes</button>
                  <button v-if="j.phase === 'ReadyForPatchInstaller'" class="btn btn-sm btn-amber" :disabled="busy" @click="runPatchInstaller(j)">Review installer</button>
                  <button v-if="['ReadyForPatchInstaller','ReviewRequired'].includes(j.phase)" class="btn btn-sm" :disabled="busy" @click="discardPackage(j.id)">Discard preview</button>
                  <button v-if="j.shieldDir && j.phase !== 'InstallerRunning' && !dashboard.pending?.some(p => p.id === j.id)" class="btn btn-sm btn-teal" :disabled="busy" @click="restoreShieldMods(j.id)">Review shield restore</button>
                  <button v-if="j.installDir" class="btn btn-sm btn-cyan" @click="openDir(j.installDir)">Open Game Folder</button>
                </div>
              </div>
              <div style="font-size:11.8px;color:var(--text-muted);margin-top:5px;">{{ j.detail }}</div>
            </div>
          </div>
          <div v-else class="card" style="padding:20px;text-align:center;color:var(--text-muted);">
            No active in-place upgrade jobs running right now. Start a remote or local in-place patch from Tab 1 or Tab 2.
          </div>
        </div>

        <!-- TAB 4: UPDATE LEDGER & 1-CLICK ROLLBACK SHIELD -->
        <div v-else-if="activeTab === 'history'" style="display:flex;flex-direction:column;gap:10px;">
          <div class="card accent-amber" style="padding:11px 14px;display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
            <div>
              <strong style="font-size:13px;">File history &amp; undo</strong>
              <div style="font-size:11.5px;color:var(--text-muted);margin-top:2px;">
                Every file overwritten during an in-place DRM-free upgrade is backed up inside <code>.ucc-update-shield\&lt;timestamp&gt;\</code> alongside your RenoDX/Luma HDR addons, OptiScaler/Special K configs, and in-folder saves. If a game patch introduces a bug, roll back to your exact prior build in 1 click!
              </div>
            </div>
            <button
              v-if="(dashboard.history || []).some(h => h.canRollback)"
              class="btn btn-sm btn-rose"
              :disabled="busy"
              @click="deleteAllVerifiedShields"
            >
              Delete All Verified Shield Backups
            </button>
          </div>

          <div v-if="dashboard.history?.length" style="display:flex;flex-direction:column;gap:8px;">
            <div
              v-for="h in dashboard.history"
              :key="h.id"
              class="card"
              style="padding:11px 14px;display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;"
            >
              <div style="min-width:260px;flex:1;">
                <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
                  <strong style="font-size:13.5px;">{{ h.gameName }}</strong>
                  <span class="badge badge-amber">{{ h.previousVersion || 'Prior' }}</span>
                  <span style="color:var(--text-muted);">-></span>
                  <span class="badge badge-amber">Requested · {{ h.newVersion }}</span>
                  <span style="font-size:11px;color:var(--text-muted);">{{ h.updatedAtIso }} • {{ h.sourceLabel }}</span>
                </div>
                <div style="font-size:11.3px;color:var(--text-muted);margin-top:4px;">
                  {{ h.filesUpdated }} game file(s) updated •
                  <strong style="color:var(--text-cyan);">{{ h.protectedModsRestored }} mod file(s) restored</strong>
                  <template v-if="h.protectedUpscalersPreserved">
                    • <strong style="color:var(--text-purple);">{{ h.protectedUpscalersPreserved }} upscaler DLL(s) version-guarded</strong>
                  </template>
                  <template v-if="h.protectedConfigsPreserved">
                    • <strong style="color:var(--text-amber);">{{ h.protectedConfigsPreserved }} tuned config(s) preserved</strong>
                  </template>
                  • <strong style="color:var(--text-emerald);">{{ h.protectedSavesPreserved }} save file(s) shielded</strong>
                </div>
                <div v-if="h.shieldSummaryNote" style="font-size:11px;color:var(--text-cyan);margin-top:2px;">
                  {{ h.shieldSummaryNote }}
                </div>
                <div style="font-size:10.8px;color:var(--text-muted);margin-top:2px;word-break:break-all;">{{ h.installDir }}</div>
              </div>

              <div class="btn-row" style="flex-wrap:wrap;">
                <button
                  v-if="h.canRollback"
                  class="btn btn-sm btn-teal"
                  :disabled="busy"
                  @click="restoreShieldMods(h.id, h.gameName)"
                  title="Re-applies shielded mods, version-guarded upscaler DLLs & tuned configs without rolling back the game patch!"
                >
                  Re-Apply Mods &amp; Configs
                </button>
                <button
                  v-if="h.canRollback"
                  class="btn btn-sm btn-amber"
                  :disabled="busy"
                  @click="rollbackUpdate(h)"
                  title="Restores all backed-up pre-patch binaries/files and reverts version stamp!"
                >
                  Review undo
                </button>
                <button
                  v-if="h.canRollback"
                  class="btn btn-sm btn-rose"
                  :disabled="busy"
                  @click="deleteShield(h)"
                  title="Deletes the .ucc-update-shield backup folder once you've verified the new patch works great"
                >
                  Clean Shield Backup
                </button>
                <span v-else class="badge badge-teal">Automatic undo unavailable</span>
                <button v-if="h.installDir" class="btn btn-sm btn-cyan" @click="openDir(h.installDir)">Folder</button>
              </div>
            </div>
          </div>
          <div v-else class="card" style="padding:20px;text-align:center;color:var(--text-muted);">
            No in-place upgrades recorded yet. Upgraded games and their 1-click rollback shields will appear here.
          </div>
        </div>

      </div>
    </div>
  </div>
</template>
