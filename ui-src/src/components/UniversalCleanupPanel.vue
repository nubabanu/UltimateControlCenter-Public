<script setup>
import { ref, computed, watch, nextTick, onMounted, onUnmounted } from 'vue';
import { store, api, notify, loadDashboard, loadBrainDashboard, loadGames, loadFilms } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  focusMode: { type: String, default: 'all' } // 'all' | 'apps'
});

const loading = ref(false);
const data = ref(null);
const filter = ref(props.focusMode === 'apps' ? 'apps' : 'all'); // all | apps | films | tv | music | games | unused | games3gate | cache | systmp

watch(() => props.focusMode, (nextMode) => {
  filter.value = nextMode === 'apps' ? 'apps' : 'all';
});
const search = ref('');
const hideZeroGbGames = ref(true);
const confirmItem = ref(null);
const busyKey = ref('');
const maxShow = ref(100);
const selectedBatchCleanup = ref([]); // [{ key, kind, path, dir, steamAppId, title }]
const batchCleanBusy = ref(false);
const cleanupListRef = ref(null);
const cleanupScrollSentinel = ref(null);
let cleanupObserver = null;

const cleanupFilterCount = computed(() =>
  (filter.value !== 'all' ? 1 : 0) +
  (search.value.trim() ? 1 : 0) +
  (!hideZeroGbGames.value ? 1 : 0)
);

function clearAllCleanupFilters() {
  filter.value = 'all';
  search.value = '';
  hideZeroGbGames.value = true;
  maxShow.value = 100;
}

function setupCleanupInfiniteScroll() {
  if (cleanupObserver) { cleanupObserver.disconnect(); cleanupObserver = null; }
  if (typeof IntersectionObserver === 'undefined' || !cleanupScrollSentinel.value) return;
  cleanupObserver = new IntersectionObserver(
    entries => {
      if (entries.some(e => e.isIntersecting) && visibleGroups.value.length > maxShow.value) {
        maxShow.value = Math.min(visibleGroups.value.length, maxShow.value + 100);
      }
    },
    { root: cleanupListRef.value || null, rootMargin: '380px 0px', threshold: 0.01 }
  );
  cleanupObserver.observe(cleanupScrollSentinel.value);
}

function onCleanupListScroll(ev) {
  const el = ev?.target;
  if (!el || visibleGroups.value.length <= maxShow.value) return;
  if (el.scrollHeight - (el.scrollTop + el.clientHeight) <= 280) {
    maxShow.value = Math.min(visibleGroups.value.length, maxShow.value + 100);
  }
}

watch(cleanupScrollSentinel, async () => {
  await nextTick();
  setupCleanupInfiniteScroll();
});

function isCleanupSelected(key) {
  return selectedBatchCleanup.value.some(x => x.key === key);
}
function toggleCleanupSelect(item) {
  const i = selectedBatchCleanup.value.findIndex(x => x.key === item.key);
  if (i >= 0) selectedBatchCleanup.value.splice(i, 1);
  else selectedBatchCleanup.value.push(item);
}
function selectAllVisibleSafeExtras() {
  const out = [];
  for (const g of visibleGroups.value.slice(0, maxShow.value)) {
    for (const ex of g.extras || []) {
      if (ex.canAutoDelete && ex.actionKind && ex.actionKind !== 'none' && ex.path)
        out.push({ key: ex.path, kind: ex.actionKind, path: ex.path, dir: ex.dir || ex.path, steamAppId: ex.steamAppId || '', title: g.title });
    }
  }
  for (const u of visibleUnused.value) {
    if (u.actionKind && u.actionKind !== 'clearShaderCache' && u.path)
      out.push({ key: u.path, kind: u.actionKind, path: u.path, dir: u.path, steamAppId: u.steamAppId || '', title: u.title });
  }
  selectedBatchCleanup.value = out;
}
async function runBatchCleanupSelected() {
  if (!selectedBatchCleanup.value.length || batchCleanBusy.value) return;
  if (!(await askConfirm(`Safely recycle/clean ${selectedBatchCleanup.value.length} selected item(s) (100% Recycle Bin recoverable)?`, 'Recycle Selected Items'))) return;
  batchCleanBusy.value = true;
  try {
    const r = await api('/api/cleanup/action-batch', { items: selectedBatchCleanup.value });
    notify(r?.message || 'Batch cleanup complete.', !r?.ok);
    selectedBatchCleanup.value = [];
    await scan(true);
  } finally { batchCleanBusy.value = false; }
}

// Deep System, All-Drive, Cache, Recycle Bin & Archive Bloat Scanner (v10.17)
const deepLoading = ref(false);
const deepData = ref(null);
const deepMinMb = ref(500);
const deepSelectedTargets = ref([]);
const deepSelectedArchives = ref([]);
const deepCleanBusy = ref(false);
const deepCleanMsg = ref('');
const deepCleanIsErr = ref(false);
const expandedDriveTop = ref({});
const driveTopData = ref({});
const driveTopLoading = ref({});

const deepTotalGb = computed(() => deepData.value?.summary?.totalReclaimableGb || 0);

// v10.46 Installed Bloatware, Harmful App & Long-Unused Windows Program Uninstaller
const appsLoading = ref(false);
const appsData = ref(null);
const appsUnusedDays = ref(90);
const appsIncludeGames = ref(false);
const appsPreferSilent = ref(true);
const appsCatFilter = ref('recommended'); // recommended | harmful | bloatware | unused | all | ignored
const appsSort = ref('priority'); // priority | size | unused | oldest | name
const appsSearch = ref('');
const selectedAppIds = ref([]);
const appsUninstallBusy = ref(false);
const appBusyId = ref('');

const installedActionableCount = computed(() => {
  const s = appsData.value?.summary;
  if (!s) return 0;
  return (s.harmfulCount || 0) + (s.bloatwareCount || 0) + (s.unusedCount || 0);
});

const visibleInstalledApps = computed(() => {
  const list = appsData.value?.apps || [];
  const q = (appsSearch.value.trim() || search.value.trim()).toLowerCase();
  const filtered = list.filter(a => {
    if (appsCatFilter.value === 'ignored') {
      if (!a.ignored) return false;
    } else if (appsCatFilter.value === 'recommended') {
      if (a.ignored || (a.category !== 'harmful' && a.category !== 'bloatware' && a.category !== 'unused')) return false;
    } else if (appsCatFilter.value === 'harmful') {
      if (a.ignored || a.category !== 'harmful') return false;
    } else if (appsCatFilter.value === 'bloatware') {
      if (a.ignored || a.category !== 'bloatware') return false;
    } else if (appsCatFilter.value === 'unused') {
      if (a.ignored || a.category !== 'unused') return false;
    }
    if (!q) return true;
    return `${a.name} ${a.publisher} ${a.riskBadge} ${a.reason} ${a.installLocation}`.toLowerCase().includes(q);
  });

  const sorted = [...filtered];
  if (appsSort.value === 'size') {
    sorted.sort((a, b) => (b.sizeMb || 0) - (a.sizeMb || 0));
  } else if (appsSort.value === 'unused') {
    sorted.sort((a, b) => (b.unusedDays ?? -1) - (a.unusedDays ?? -1));
  } else if (appsSort.value === 'oldest') {
    sorted.sort((a, b) => String(a.installedDate || '9999').localeCompare(String(b.installedDate || '9999')));
  } else if (appsSort.value === 'name') {
    sorted.sort((a, b) => String(a.name || '').localeCompare(String(b.name || '')));
  }
  return sorted;
});

function appCategoryBadgeClass(app) {
  if (app.ignored) return 'badge-teal';
  if (app.category === 'harmful') return 'badge-rose';
  if (app.category === 'bloatware') return 'badge-amber';
  if (app.category === 'unused') return 'badge-cyan';
  if (app.isCompanionTool) return 'badge-teal';
  if (app.isRunningNow) return 'badge-emerald';
  return 'badge-purple';
}

async function loadInstalledApps(forceRefresh = false) {
  appsLoading.value = true;
  try {
    const qs = `?unusedDays=${appsUnusedDays.value}&includeGames=${appsIncludeGames.value ? '1' : '0'}${forceRefresh ? '&refresh=1' : ''}`;
    const r = await api(`/api/cleanup/installed-apps${qs}`);
    if (r?.ok) {
      appsData.value = r;
      const validSet = new Set((r.apps || []).map(a => a.id));
      selectedAppIds.value = selectedAppIds.value.filter(id => validSet.has(id));
      if (appsCatFilter.value === 'recommended' && installedActionableCount.value === 0 && (r.apps || []).length > 0) {
        appsCatFilter.value = 'all';
      }
    }
  } catch (e) {
    notify(`Installed apps scan failed: ${e?.message || e}`, true);
  } finally {
    appsLoading.value = false;
  }
}

function toggleSelectedApp(id) {
  const idx = selectedAppIds.value.indexOf(id);
  if (idx >= 0) selectedAppIds.value.splice(idx, 1);
  else selectedAppIds.value.push(id);
}

function selectAppsByGroup(group) {
  const list = appsData.value?.apps || [];
  if (group === 'harmful_bloat') {
    selectedAppIds.value = list
      .filter(a => !a.ignored && !a.isCompanionTool && (a.category === 'harmful' || a.category === 'bloatware'))
      .map(a => a.id);
  } else if (group === 'unused') {
    selectedAppIds.value = list
      .filter(a => !a.ignored && !a.isCompanionTool && a.category === 'unused')
      .map(a => a.id);
  } else {
    selectedAppIds.value = [];
  }
}

async function toggleIgnoreInstalledApp(app, nextIgnored = true) {
  if (!app?.id || appBusyId.value) return;
  appBusyId.value = app.id;
  try {
    const r = await api('/api/cleanup/installed-apps/ignore', { appId: app.id, ignored: nextIgnored });
    notify(r?.message || 'Updated app status.', !r?.ok);
    await loadInstalledApps(true);
    window.dispatchEvent(new CustomEvent('ucc-refresh-ledger'));
  } catch (e) {
    notify(`Could not update app ignore status: ${e?.message || e}`, true);
  } finally {
    appBusyId.value = '';
  }
}

async function uninstallSingleApp(app) {
  if (!app?.id || appsUninstallBusy.value || appBusyId.value) return;
  const warnExtra = app.isCompanionTool
    ? ' Note: this is a UCC Companion Tool.'
    : (app.isRunningNow ? ' Running window(s) will be closed politely first.' : '');
  const ok = await askConfirm(
    `Uninstall '${app.name}'${app.sizeLabel && app.sizeLabel !== '—' ? ` (${app.sizeLabel})` : ''}?${warnExtra}`,
    'Confirm Program Uninstall'
  );
  if (!ok) return;
  appBusyId.value = app.id;
  try {
    const r = await api('/api/cleanup/installed-apps/uninstall', {
      appIds: [app.id],
      preferSilent: appsPreferSilent.value
    });
    notify(r?.message || `Uninstall finished for ${app.name}.`, !r?.ok && !r?.partialOk);
    selectedAppIds.value = selectedAppIds.value.filter(x => x !== app.id);
    await loadInstalledApps(true);
    loadDashboard(false);
    window.dispatchEvent(new CustomEvent('ucc-refresh-ledger'));
  } catch (e) {
    notify(`Uninstall failed: ${e?.message || e}`, true);
  } finally {
    appBusyId.value = '';
  }
}

async function uninstallSelectedAppsBatch() {
  if (!selectedAppIds.value.length || appsUninstallBusy.value) return;
  const byId = new Map((appsData.value?.apps || []).map(a => [a.id, a]));
  const names = selectedAppIds.value.map(id => byId.get(id)?.name || id).slice(0, 5);
  const more = selectedAppIds.value.length > 5 ? ` (+${selectedAppIds.value.length - 5} more)` : '';
  const ok = await askConfirm(
    `Uninstall ${selectedAppIds.value.length} selected program(s): ${names.join(', ')}${more}? Protected drivers, Visual C++ runtimes, and core Windows components remain untouched.`,
    'Confirm Batch Program Uninstall'
  );
  if (!ok) return;
  appsUninstallBusy.value = true;
  try {
    const r = await api('/api/cleanup/installed-apps/uninstall', {
      appIds: selectedAppIds.value,
      preferSilent: appsPreferSilent.value
    });
    notify(r?.message || 'Batch program uninstall finished.', !r?.ok && !r?.partialOk);
    selectedAppIds.value = [];
    await loadInstalledApps(true);
    loadDashboard(false);
    window.dispatchEvent(new CustomEvent('ucc-refresh-ledger'));
  } catch (e) {
    notify(`Batch uninstall failed: ${e?.message || e}`, true);
  } finally {
    appsUninstallBusy.value = false;
  }
}

async function loadDeepStorageBloat(forceRefresh = false) {
  deepLoading.value = true;
  try {
    const qs = `?minArchiveMb=${deepMinMb.value}${forceRefresh ? '&refresh=1' : ''}`;
    const r = await api(`/api/cleanup/deep-bloat${qs}`);
    if (r?.ok) {
      deepData.value = r;
      // Pre-select ONLY safe caches by default (never pre-check permanent Recycle Bin emptying or Review items!)
      deepSelectedTargets.value = (r.targets || [])
        .filter(t => t.safety === 'safe' && t.cleanKind !== 'cleanWinUpdateUac')
        .map(t => t.id);
      deepSelectedArchives.value = [];
    }
  } catch (e) {
    notify(`Deep storage scan failed: ${e?.message || e}`, true);
  } finally {
    deepLoading.value = false;
  }
}

function toggleDeepTarget(id) {
  const i = deepSelectedTargets.value.indexOf(id);
  if (i >= 0) deepSelectedTargets.value.splice(i, 1);
  else deepSelectedTargets.value.push(id);
}

function selectDeepTargetsByKind(kind) {
  const list = deepData.value?.targets || [];
  if (kind === 'safe') {
    deepSelectedTargets.value = list.filter(t => t.safety === 'safe').map(t => t.id);
  } else if (kind === 'recycle') {
    deepSelectedTargets.value = list.filter(t => t.group === 'recycle').map(t => t.id);
  } else if (kind === 'all') {
    deepSelectedTargets.value = list.map(t => t.id);
  } else {
    deepSelectedTargets.value = [];
  }
}

function toggleDeepArchive(path) {
  const i = deepSelectedArchives.value.indexOf(path);
  if (i >= 0) deepSelectedArchives.value.splice(i, 1);
  else deepSelectedArchives.value.push(path);
}

async function toggleDriveTop(drv) {
  const next = !expandedDriveTop.value[drv];
  expandedDriveTop.value = { ...expandedDriveTop.value, [drv]: next };
  if (next && !driveTopData.value[drv] && !driveTopLoading.value[drv]) {
    driveTopLoading.value = { ...driveTopLoading.value, [drv]: true };
    try {
      const r = await api(`/api/cleanup/drive-top-folders?drive=${encodeURIComponent(drv)}`);
      if (r?.ok) driveTopData.value = { ...driveTopData.value, [drv]: r.folders || [] };
    } catch {} finally {
      driveTopLoading.value = { ...driveTopLoading.value, [drv]: false };
    }
  }
}

function deepSafetyBadge(s) {
  if (s === 'safe') return 'badge-emerald';
  if (s === 'permanent_trash') return 'badge-rose';
  if (s === 'uac_toggle') return 'badge-cyan';
  if (s === 'review') return 'badge-amber';
  return 'badge-cyan';
}

function deepSafetyLabel(s) {
  if (s === 'safe') return 'Safe Cache';
  if (s === 'permanent_trash') return 'Permanent Empty';
  if (s === 'uac_toggle') return 'Reversible UAC';
  if (s === 'review') return 'Review';
  return 'Info';
}

function deepActionLabel(t) {
  if (t.cleanKind === 'emptyRecycle') return 'Empty Trash';
  if (t.cleanKind === 'recyclePath' || t.cleanKind === 'cleanOldDistZips') return 'Recycle';
  if (t.cleanKind === 'clearShaderCache') return 'Clear Shaders';
  if (t.cleanKind === 'cleanWinUpdateUac') return 'Clean (UAC)';
  return 'Clean';
}

async function runDeepClean(opts, confirmText = '') {
  if (deepCleanBusy.value) return;
  if (confirmText && !(await askConfirm(confirmText, 'Confirm Deep Storage Cleanup'))) return;
  deepCleanBusy.value = true;
  deepCleanMsg.value = 'Running deep storage cleanup (in-use files are skipped safely)…';
  deepCleanIsErr.value = false;
  try {
    const r = await api('/api/cleanup/deep-bloat/clean', opts);
    deepCleanMsg.value = r?.message || 'Deep storage cleanup finished.';
    deepCleanIsErr.value = !r?.ok;
    notify(deepCleanMsg.value, !r?.ok);
    await loadDeepStorageBloat(true);
    loadDashboard(false);
  } catch (e) {
    deepCleanMsg.value = 'Deep cleanup failed: ' + (e?.message || e);
    deepCleanIsErr.value = true;
    notify(deepCleanMsg.value, true);
  } finally {
    deepCleanBusy.value = false;
  }
}

async function runDeepCleanSingleTarget(t) {
  const isPerm = t.cleanKind === 'emptyRecycle';
  const prompt = isPerm
    ? `Permanently empty ${t.label} (${t.sizeLabel})? Files already inside this Recycle Bin cannot be restored after emptying.`
    : (t.safety === 'review'
      ? `Clear ${t.label} (${t.sizeLabel})? ${t.description}`
      : '');
  await runDeepClean({ targetIds: [t.id] }, prompt);
}

async function runDeepCleanSelectedTargets() {
  if (!deepSelectedTargets.value.length) return;
  const targets = (deepData.value?.targets || []).filter(t => deepSelectedTargets.value.includes(t.id));
  const hasPerm = targets.some(t => t.cleanKind === 'emptyRecycle');
  const prompt = hasPerm
    ? `Clean ${targets.length} selected target(s)? Warning: selected Recycle Bin(s) will be PERMANENTLY emptied.`
    : `Clean ${targets.length} selected cache/temp target(s)? Active/in-use files are skipped automatically.`;
  await runDeepClean({ targetIds: deepSelectedTargets.value }, prompt);
}

async function runDeepRecycleArchives(paths) {
  if (!paths?.length) return;
  const prompt = `Move ${paths.length} leftover archive/installer file(s) safely to the Windows Recycle Bin (100% recoverable)?`;
  await runDeepClean({ archivePaths: paths }, prompt);
}

function onEscKey(e) {
  if (e.key === 'Escape' && confirmItem.value) confirmItem.value = null;
}

onUnmounted(() => {
  window.removeEventListener('keydown', onEscKey);
  if (cleanupObserver) cleanupObserver.disconnect();
});

async function scan(force = false) {
  loading.value = true;
  try {
    const r = await api(`/api/cleanup/scan${force ? '?refresh=1' : ''}`);
    if (r?.ok) data.value = r;
    else notify(r?.message || 'Cleanup scan failed.', true);
  } catch (err) {
    notify(`Cleanup scan failed: ${err?.message || err}`, true);
  } finally {
    loading.value = false;
  }
}

onMounted(async () => {
  window.addEventListener('keydown', onEscKey);
  scan(false);
  loadInstalledApps(false);
  loadDeepStorageBloat(false);
  await nextTick();
  setupCleanupInfiniteScroll();
});

function matchesSearch(text) {
  const q = search.value.trim().toLowerCase();
  if (!q) return true;
  return String(text || '').toLowerCase().includes(q);
}

const visibleGroups = computed(() => {
  if (!data.value) return [];
  const all = [
    ...(filter.value === 'all' || filter.value === 'films' ? data.value.films || [] : []),
    ...(filter.value === 'all' || filter.value === 'tv' ? data.value.tv || [] : []),
    ...(filter.value === 'all' || filter.value === 'music' ? data.value.music || [] : []),
    ...(filter.value === 'all' || filter.value === 'games' ? data.value.games || [] : [])
  ];
  return all.filter(g => {
    if (g.domain === 'games' && hideZeroGbGames.value && g.isZeroGb) return false;
    const blob = `${g.title} ${g.subtitle} ${g.keep?.path || ''} ${(g.extras || []).map(e => `${e.path} ${e.tag} ${e.label}`).join(' ')}`;
    return matchesSearch(blob);
  });
});

const visibleUnused = computed(() => {
  if (!data.value) return [];
  const out = [];
  if (filter.value === 'all' || filter.value === 'unused') {
    for (const u of data.value.unused || []) {
      if (u.category === 'unused') out.push(u);
    }
  }
  if (filter.value === 'all' || filter.value === 'cache') {
    for (const u of data.value.unused || []) {
      if (u.category === 'cache') out.push(u);
    }
  }
  if (filter.value === 'all' || filter.value === 'games3gate') {
    for (const u of data.value.games3Gate || []) out.push(u);
  }
  return out.filter(u => matchesSearch(`${u.title} ${u.badge} ${u.path} ${u.reason}`));
});

function domainBadgeClass(d) {
  if (d === 'films') return 'badge-gold';
  if (d === 'tv') return 'badge-cyan';
  if (d === 'music') return 'badge-purple';
  if (d === 'games' || d === 'games3gate') return 'badge-rose';
  if (d === 'cache') return 'badge-amber';
  return 'badge-emerald';
}

function domainLabel(d) {
  if (d === 'films') return 'Film';
  if (d === 'tv') return 'TV';
  if (d === 'music') return 'Music';
  if (d === 'games') return 'Game';
  return d;
}

async function openFolder(path) {
  if (!path) return;
  try {
    const r = await api('/api/cleanup/action', { kind: 'openFolder', path });
    if (!r?.ok) notify(r?.message || 'Could not open folder.', true);
  } catch (err) {
    notify(`Open failed: ${err?.message || err}`, true);
  }
}

async function executeConfirmed() {
  if (!confirmItem.value) return;
  const it = confirmItem.value;
  confirmItem.value = null;
  busyKey.value = it.path || it.title;
  try {
    const r = await api('/api/cleanup/action', {
      kind: it.actionKind,
      path: it.path || '',
      dir: it.dir || it.path || '',
      steamAppId: it.steamAppId || '',
      backupFirst: true
    });
    notify(r?.message || 'Cleanup action complete.', !r?.ok);
    if (r?.ok) {
      await scan();
      await Promise.all([loadBrainDashboard(), loadFilms(true, false), loadGames(false)]);
    }
  } catch (err) {
    notify(`Cleanup failed: ${err?.message || err}`, true);
  } finally {
    busyKey.value = '';
  }
}
</script>

<template>
  <div class="cleanup-hub">
    <!-- Top Summary Strip -->
    <div v-if="data?.summary" class="grid-4" style="margin-bottom:12px;">
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--rose);">{{ data.summary.totalReclaimableGb.toFixed(1) }} GB</div>
        <div class="stat-lbl">Total Reclaimable (Scanned {{ data.scannedAt }})</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--gold);">{{ data.summary.duplicateFilmsCount }} / {{ data.summary.duplicateTvCount }}</div>
        <div class="stat-lbl">Dup Films ({{ data.summary.duplicateFilmsGb }} GB) • TV ({{ data.summary.duplicateTvGb }} GB)</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--violet);">{{ data.summary.duplicateMusicCount }} / {{ data.summary.duplicateGamesInstalledCount }}</div>
        <div class="stat-lbl">Dup Music ({{ data.summary.duplicateMusicGb }} GB) • Games x2 ({{ data.summary.duplicateGamesGb }} GB)</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--cyan);">{{ data.summary.unusedCount }} + {{ data.summary.games3GateCount }}</div>
        <div class="stat-lbl">Unused ({{ data.summary.unusedGb }} GB) • 3-Gate Games ({{ data.summary.games3GateGb }} GB)</div>
      </div>
    </div>

    <!-- Filter & Search Bar -->
    <div class="card accent-cyan" style="margin-bottom:12px;padding:10px 13px;">
      <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="chip" :class="{ active: filter === 'all' }" @click="filter = 'all'">All</button>
          <button class="chip" :class="{ active: filter === 'apps' }" @click="filter = 'apps'">{{ `Bloatware & Unused Apps (${installedActionableCount})` }}</button>
          <button class="chip" :class="{ active: filter === 'films' }" @click="filter = 'films'">Films ({{ data?.summary?.duplicateFilmsCount || 0 }})</button>
          <button class="chip" :class="{ active: filter === 'tv' }" @click="filter = 'tv'">TV ({{ data?.summary?.duplicateTvCount || 0 }})</button>
          <button class="chip" :class="{ active: filter === 'music' }" @click="filter = 'music'">Music &amp; OSTs ({{ data?.summary?.duplicateMusicCount || 0 }})</button>
          <button class="chip" :class="{ active: filter === 'games' }" @click="filter = 'games'">Games ({{ data?.summary?.duplicateGamesAllCount || 0 }})</button>
          <button class="chip" :class="{ active: filter === 'unused' }" @click="filter = 'unused'">Unused &amp; Leftovers</button>
          <button class="chip" :class="{ active: filter === 'games3gate' }" @click="filter = 'games3gate'">3-Gate Games ({{ data?.summary?.games3GateCount || 0 }})</button>
          <button class="chip" :class="{ active: filter === 'cache' }" @click="filter = 'cache'">Caches &amp; Partial AI</button>
          <button class="chip" :class="{ active: filter === 'systmp' }" @click="filter = 'systmp'">Deep System, Drives &amp; Caches ({{ deepTotalGb.toFixed(1) }} GB)</button>
        </div>
        <button class="btn btn-sm btn-cyan" :disabled="loading || deepLoading || appsLoading" @click="scan(true); loadInstalledApps(true); loadDeepStorageBloat(true);">
          {{ (loading || deepLoading || appsLoading) ? 'Scanning…' : '↻ Rescan All' }}
        </button>
      </div>
      <div style="display:flex;align-items:center;gap:12px;flex-wrap:wrap;">
        <input
          v-model="search"
          class="input"
          style="flex:1;min-width:220px;padding:6px 10px;font-size:12px;"
          placeholder="Filter by title, artist, folder, drive, format (FLAC, 4K, HDR, .part, rescue)…"
        />
        <label style="display:inline-flex;align-items:center;gap:6px;font-size:11.6px;color:var(--text-muted);cursor:pointer;">
          <input type="checkbox" v-model="hideZeroGbGames" />
          Hide 0 GB Multi-Store Games
        </label>
        <button
          class="btn btn-sm btn-amber"
          :class="cleanupFilterCount > 0 ? 'tab-active' : 'tab-idle'"
          :disabled="cleanupFilterCount === 0"
          title="Clear domain filter, search &amp; 0 GB toggle"
          @click="clearAllCleanupFilters"
        >
          <BreezeIcon name="x" :size="11" /> Clear All Filters{{ cleanupFilterCount > 0 ? ` (${cleanupFilterCount})` : '' }}
        </button>
        <button class="btn btn-sm btn-cyan" @click="selectAllVisibleSafeExtras">Select All Safe Visible</button>
        <button v-if="selectedBatchCleanup.length" class="btn btn-sm btn-rose" :disabled="batchCleanBusy" @click="runBatchCleanupSelected">
          {{ batchCleanBusy ? 'Recycling…' : `Batch Recycle Selected (${selectedBatchCleanup.length})` }}
        </button>
        <button v-if="selectedBatchCleanup.length" class="btn btn-sm btn-amber" @click="selectedBatchCleanup = []">Clear Sel</button>
        <span class="badge badge-emerald">100% Recycle Bin Safe</span>
      </div>
    </div>

    <div v-if="loading && !data" class="card" style="padding:26px;text-align:center;color:var(--text-muted);">
      Scanning Films, TV Series, Music, OSTs, Games, Downloads, Partial AI Models &amp; Shader Cache…
    </div>

    <!-- Duplicates Section -->
    <div v-if="filter !== 'apps' && visibleGroups.length" class="card accent-amber" style="margin-bottom:12px;">
      <div class="card-title">
        <span>Duplicates Across Libraries ({{ visibleGroups.length }} groups)</span>
        <span class="badge badge-amber">Green = Recommended Keep</span>
      </div>
      <div ref="cleanupListRef" class="cleanup-list" @scroll.passive="onCleanupListScroll">
        <div v-for="g in visibleGroups.slice(0, maxShow)" :key="g.id" class="cleanup-group">
          <div class="cleanup-group-head">
            <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
              <span class="badge" :class="domainBadgeClass(g.domain)">{{ domainLabel(g.domain) }}</span>
              <strong style="font-size:12.8px;color:var(--text-main);">{{ g.title }}</strong>
              <span style="font-size:11px;color:var(--text-muted);">• {{ g.subtitle }}</span>
              <span v-if="g.isMultiCut && !g.isZeroGb" class="badge badge-cyan">Review Cuts</span>
            </div>
            <span class="badge" :class="g.reclaimableGb > 0 ? 'badge-amber' : 'badge-cyan'">
              {{ g.reclaimableGb > 0 ? `${g.reclaimableGb} GB reclaimable` : '0 GB wasted' }}
            </span>
          </div>

          <div class="cleanup-row is-keep">
            <span class="badge badge-emerald">KEEP</span>
            <div class="cleanup-path-col">
              <div style="font-size:11.4px;color:var(--text-main);">{{ g.keep.label }} • {{ g.keep.sizeGb }} GB — <span style="color:var(--text-emerald);">{{ g.keep.reason }}</span></div>
              <div class="cleanup-path">{{ g.keep.path || '(Cloud Store Entry)' }}</div>
            </div>
            <button v-if="g.keep.path" class="btn btn-sm btn-cyan" @click="openFolder(g.keep.path)">Open</button>
          </div>

          <div v-for="(ex, ei) in g.extras" :key="ei" class="cleanup-row">
            <input v-if="ex.canAutoDelete && ex.actionKind !== 'none' && ex.path" type="checkbox" :checked="isCleanupSelected(ex.path)" @change="toggleCleanupSelect({ key: ex.path, kind: ex.actionKind, path: ex.path, dir: ex.dir || ex.path, steamAppId: ex.steamAppId || '', title: g.title })" style="cursor:pointer;" />
            <span class="badge" :class="ex.actionKind === 'none' ? 'badge-cyan' : 'badge-rose'">{{ ex.tag }}</span>
            <div class="cleanup-path-col">
              <div style="font-size:11.4px;color:var(--text-main);">{{ ex.label }} • {{ ex.sizeGb }} GB</div>
              <div class="cleanup-path">{{ ex.path || '(Cloud Store Listing Only)' }}</div>
            </div>
            <div class="btn-row">
              <button v-if="ex.path" class="btn btn-sm btn-cyan" @click="openFolder(ex.path)">Open</button>
              <button
                v-if="ex.canAutoDelete && ex.actionKind !== 'none'"
                class="btn btn-sm btn-rose"
                :disabled="busyKey === ex.path"
                @click="confirmItem = { title: g.title, label: ex.tag, path: ex.path, dir: ex.dir, steamAppId: ex.steamAppId, sizeLabel: `${ex.sizeGb} GB`, actionKind: ex.actionKind, safety: ex.actionKind === 'steamUninstall' || ex.actionKind === 'recycleGameFolder' ? 'Runs Ludusavi save backup first' : 'Moves to Windows Recycle Bin (100% recoverable)' }"
              >
                {{ ex.actionKind === 'steamUninstall' || ex.actionKind === 'recycleGameFolder' ? 'Safe Uninstall' : 'Recycle' }}
              </button>
            </div>
          </div>
        </div>
        <button v-if="visibleGroups.length > maxShow" class="btn btn-sm btn-cyan" @click="maxShow += 100" style="align-self:center;margin-top:6px;">
          Show More ({{ visibleGroups.length - maxShow }} remaining)
        </button>
        <div ref="cleanupScrollSentinel" style="width:100%;height:4px;pointer-events:none;"></div>
      </div>
    </div>

    <!-- Unused, Leftovers, 3-Gate Games & Caches -->
    <div v-if="filter !== 'apps' && visibleUnused.length" class="card accent-rose">
      <div class="card-title">
        <span>Unused Data, Leftovers, 3-Gate Games &amp; Caches ({{ visibleUnused.length }} items)</span>
        <span class="badge badge-rose">24h Active Download Guard</span>
      </div>
      <div class="cleanup-list">
        <div v-for="u in visibleUnused" :key="u.id" class="cleanup-row">
          <input v-if="u.actionKind !== 'clearShaderCache' && u.path" type="checkbox" :checked="isCleanupSelected(u.path)" @change="toggleCleanupSelect({ key: u.path, kind: u.actionKind, path: u.path, dir: u.path, steamAppId: u.steamAppId || '', title: u.title })" style="cursor:pointer;" />
          <span class="badge" :class="domainBadgeClass(u.category)">{{ u.badge }}</span>
          <div class="cleanup-path-col">
            <div style="font-size:12px;font-weight:700;color:var(--text-main);">
              {{ u.title }} <span class="badge badge-amber" style="margin-left:4px;">{{ u.sizeLabel }}</span>
            </div>
            <div style="font-size:11px;color:var(--text-muted);">{{ u.reason }}</div>
            <div class="cleanup-path">{{ u.path }}</div>
          </div>
          <div class="btn-row">
            <button v-if="u.path && u.actionKind !== 'clearShaderCache'" class="btn btn-sm btn-lime" @click="openFolder(u.path)">Open</button>
            <button
              class="btn btn-sm"
              :class="u.actionKind === 'clearShaderCache' ? 'btn-amber' : 'btn-rose'"
              :disabled="busyKey === u.path"
              @click="confirmItem = { title: u.title, label: u.badge, path: u.path, dir: u.path, steamAppId: u.steamAppId, sizeLabel: u.sizeLabel, actionKind: u.actionKind, safety: u.safety }"
            >
              {{ u.actionKind === 'clearShaderCache' ? 'Clear Cache' : (u.actionKind === 'steamUninstall' || u.actionKind === 'recycleGameFolder' ? 'Safe Uninstall' : 'Recycle') }}
            </button>
          </div>
        </div>
      </div>
    </div>

    <div v-if="data && filter !== 'systmp' && filter !== 'apps' && !visibleGroups.length && !visibleUnused.length" class="card" style="padding:28px;text-align:center;color:var(--text-muted);margin-bottom:12px;">
      No library duplicates or unused items match this filter.
    </div>

    <!-- v10.46 Installed Bloatware, Actively Harmful Apps & Long-Unused Windows Program Uninstaller -->
    <div v-if="filter === 'all' || filter === 'apps'" class="card accent-rose" style="margin-top:12px;">
      <div class="card-title">
        <span>Bloatware, Actively Harmful Apps &amp; Long-Unused Program Uninstaller</span>
        <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
          <span v-if="(appsData?.summary?.harmfulCount || 0) > 0" class="badge badge-rose">
            {{ `${appsData.summary.harmfulCount} Harmful / PUP` }}
          </span>
          <span v-if="(appsData?.summary?.bloatwareCount || 0) > 0" class="badge badge-amber">
            {{ `${appsData.summary.bloatwareCount} OEM / Store Bloat` }}
          </span>
          <span class="badge badge-cyan">
            {{ `${appsData?.summary?.unusedCount || 0} Unused (${appsUnusedDays}d+)` }}
          </span>
          <span class="badge badge-emerald">Drivers &amp; Runtimes Protected</span>
          <button class="btn btn-sm btn-cyan" :disabled="appsLoading || appsUninstallBusy" @click="loadInstalledApps(true)">
            <BreezeIcon name="refresh" :size="11" /> {{ appsLoading ? 'Scanning…' : 'Rescan Programs' }}
          </button>
        </div>
      </div>
      <div class="card-sub">
        Audits installed Windows programs and Store packages against Windows UserAssist launch history: flags actively harmful trial antivirus/adware/hijackers, pre-installed OEM &amp; Store bloatware, and desktop apps unused for months — while locking out GPU/chipset drivers, Visual C++ runtimes, Steam, and core Windows components.
      </div>

      <!-- Summary Tiles -->
      <div v-if="appsData?.summary" class="grid-4" style="margin-bottom:10px;">
        <div class="stat-tile">
          <div class="stat-num" style="color:var(--rose);">{{ appsData.summary.harmfulCount }}</div>
          <div class="stat-lbl">Actively Harmful / Trial AV / PUPs</div>
        </div>
        <div class="stat-tile">
          <div class="stat-num" style="color:var(--amber);">{{ appsData.summary.bloatwareCount }}</div>
          <div class="stat-lbl">{{ `OEM & Store Bloatware (${appsData.summary.harmfulAndBloatGb.toFixed(2)} GB)` }}</div>
        </div>
        <div class="stat-tile">
          <div class="stat-num" style="color:var(--cyan);">{{ appsData.summary.unusedCount }}</div>
          <div class="stat-lbl">{{ `Long-Unused ${appsUnusedDays}d+ (${appsData.summary.unusedSizeGb.toFixed(2)} GB)` }}</div>
        </div>
        <div class="stat-tile">
          <div class="stat-num" style="color:var(--emerald);">{{ appsData.summary.totalCount }}</div>
          <div class="stat-lbl">{{ `Total Programs (${appsData.summary.totalSizeGb.toFixed(1)} GB • ${appsData.scanMs} ms)` }}</div>
        </div>
      </div>

      <!-- Category Chips, Threshold & Bulk Controls -->
      <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
        <div class="btn-row" style="flex-wrap:wrap;gap:6px;">
          <button class="chip" :class="{ active: appsCatFilter === 'recommended' }" @click="appsCatFilter = 'recommended'">
            {{ `Recommended Removals (${installedActionableCount})` }}
          </button>
          <button class="chip" :class="{ active: appsCatFilter === 'harmful' }" @click="appsCatFilter = 'harmful'">
            {{ `Actively Harmful (${appsData?.summary?.harmfulCount || 0})` }}
          </button>
          <button class="chip" :class="{ active: appsCatFilter === 'bloatware' }" @click="appsCatFilter = 'bloatware'">
            {{ `OEM & Store Bloat (${appsData?.summary?.bloatwareCount || 0})` }}
          </button>
          <button class="chip" :class="{ active: appsCatFilter === 'unused' }" @click="appsCatFilter = 'unused'">
            {{ `Long-Unused (${appsData?.summary?.unusedCount || 0})` }}
          </button>
          <button class="chip" :class="{ active: appsCatFilter === 'all' }" @click="appsCatFilter = 'all'">
            {{ `All Programs (${appsData?.summary?.totalCount || 0})` }}
          </button>
          <button v-if="(appsData?.summary?.ignoredCount || 0) > 0" class="chip" :class="{ active: appsCatFilter === 'ignored' }" @click="appsCatFilter = 'ignored'">
            {{ `Kept Intentionally (${appsData.summary.ignoredCount})` }}
          </button>
        </div>

        <div class="btn-row" style="gap:6px;flex-wrap:wrap;align-items:center;">
          <span style="font-size:11px;color:var(--text-muted);">Unused After:</span>
          <button
            v-for="d in [60, 90, 180, 365]"
            :key="d"
            class="chip"
            :class="{ active: appsUnusedDays === d }"
            @click="appsUnusedDays = d; loadInstalledApps(true);"
          >
            {{ `${d}+ Days` }}
          </button>
        </div>
      </div>

      <!-- Search, Sort, Options & Batch Uninstall Strip -->
      <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:10px;">
        <input
          v-model="appsSearch"
          class="input"
          style="flex:1;min-width:210px;padding:6px 10px;font-size:12px;"
          placeholder="Search installed programs, publisher, OEM bloatware, or path…"
        />
        <select v-model="appsSort" class="input" style="width:auto;padding:5px 9px;font-size:11.6px;">
          <option value="priority">Sort: Risk &amp; Unused Priority</option>
          <option value="size">Sort: Largest Size First</option>
          <option value="unused">Sort: Longest Unused First</option>
          <option value="oldest">Sort: Oldest Installed First</option>
          <option value="name">Sort: Name (A–Z)</option>
        </select>
        <label style="display:inline-flex;align-items:center;gap:5px;font-size:11.4px;color:var(--text-muted);cursor:pointer;" title="Uses official QuietUninstallString or non-blocking MSI /qb-! /norestart when supported">
          <input v-model="appsPreferSilent" type="checkbox" />
          Quiet / Non-Blocking Uninstall
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;font-size:11.4px;color:var(--text-muted);cursor:pointer;" title="Games are hidden by default because 3-Gate Games backs up saves via Ludusavi before uninstalling">
          <input v-model="appsIncludeGames" type="checkbox" @change="loadInstalledApps(true)" />
          Include Installed Games
        </label>
        <button
          v-if="((appsData?.summary?.harmfulCount || 0) + (appsData?.summary?.bloatwareCount || 0)) > 0"
          class="btn btn-sm btn-amber"
          :disabled="appsUninstallBusy"
          @click="selectAppsByGroup('harmful_bloat')"
        >
          Select Harmful &amp; Bloatware
        </button>
        <button
          v-if="(appsData?.summary?.unusedCount || 0) > 0"
          class="btn btn-sm btn-cyan"
          :disabled="appsUninstallBusy"
          @click="selectAppsByGroup('unused')"
        >
          Select Long-Unused
        </button>
        <button
          v-if="selectedAppIds.length > 0"
          class="btn btn-sm btn-rose"
          :disabled="appsUninstallBusy"
          @click="uninstallSelectedAppsBatch"
        >
          <BreezeIcon name="trash" :size="11" />
          {{ appsUninstallBusy ? 'Uninstalling…' : `Uninstall Selected (${selectedAppIds.length})` }}
        </button>
        <button
          v-if="selectedAppIds.length > 0"
          class="btn btn-sm btn-amber"
          :disabled="appsUninstallBusy"
          @click="selectedAppIds = []"
        >
          Clear Sel
        </button>
      </div>

      <div v-if="appsLoading && !appsData" style="padding:18px;text-align:center;color:var(--text-cyan);font-size:12.3px;">
        Auditing installed Win32 programs, Windows Store bloatware &amp; UserAssist last-launch timestamps…
      </div>
      <div v-else-if="visibleInstalledApps.length > 0" class="cleanup-list">
        <div v-for="app in visibleInstalledApps" :key="app.id" class="cleanup-row">
          <input
            type="checkbox"
            :checked="selectedAppIds.includes(app.id)"
            :disabled="appsUninstallBusy || appBusyId === app.id"
            style="cursor:pointer;"
            @change="toggleSelectedApp(app.id)"
          />
          <span class="badge" :class="appCategoryBadgeClass(app)">
            {{ app.ignored ? 'Kept Intentionally' : app.riskBadge }}
          </span>
          <div class="cleanup-path-col">
            <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;font-size:12px;font-weight:700;color:var(--text-main);">
              <span>{{ app.name }}</span>
              <span v-if="app.version" style="font-size:10.8px;font-weight:500;color:var(--text-muted);">{{ `v${app.version}` }}</span>
              <span v-if="app.sizeLabel && app.sizeLabel !== '—'" class="badge badge-amber">{{ app.sizeLabel }}</span>
              <span class="badge badge-purple">{{ app.scope === 'Store' ? 'Store App' : (app.scope === 'User' ? 'User App' : 'System-Wide') }}</span>
              <span v-if="app.isCompanionTool" class="badge badge-teal">Companion Tool</span>
              <span v-if="app.isRunningNow" class="badge badge-emerald">Active Now</span>
            </div>
            <div style="font-size:11px;color:var(--text-muted);margin-top:1px;">
              <span v-if="app.publisher">{{ `${app.publisher} • ` }}</span>
              <span v-if="app.isRunningNow">Running in current session</span>
              <span v-else-if="app.lastUsedDate">{{ `Last used: ${app.lastUsedDate} (${app.unusedDays ?? 0}d ago)` }}</span>
              <span v-else-if="app.installedDate">{{ `Installed: ${app.installedDate} (${app.installedAgeDays ?? 0}d ago)` }}</span>
              <span v-else>Activity timestamp not recorded by Explorer</span>
            </div>
            <div v-if="app.reason" style="font-size:11px;margin-top:1px;" :style="{ color: app.category === 'harmful' ? 'var(--text-rose)' : 'var(--text-cyan)' }">
              {{ app.reason }}
            </div>
            <div v-if="app.installLocation" class="cleanup-path">{{ app.installLocation }}</div>
          </div>
          <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
            <button v-if="app.installLocation" class="btn btn-sm btn-cyan" @click="openFolder(app.installLocation)">Open</button>
            <button
              v-if="!app.ignored && (app.category === 'harmful' || app.category === 'bloatware' || app.category === 'unused')"
              class="btn btn-sm btn-teal"
              :disabled="appBusyId === app.id || appsUninstallBusy"
              title="Mark as intentional keep so it is excluded from bloatware and unused recommendations"
              @click="toggleIgnoreInstalledApp(app, true)"
            >
              Keep
            </button>
            <button
              v-else-if="app.ignored"
              class="btn btn-sm btn-teal"
              :disabled="appBusyId === app.id || appsUninstallBusy"
              @click="toggleIgnoreInstalledApp(app, false)"
            >
              Restore Check
            </button>
            <button
              class="btn btn-sm btn-rose"
              :disabled="appBusyId === app.id || appsUninstallBusy"
              @click="uninstallSingleApp(app)"
            >
              <BreezeIcon name="trash" :size="11" />
              {{ appBusyId === app.id ? 'Uninstalling…' : 'Uninstall' }}
            </button>
          </div>
        </div>
      </div>
      <div v-else-if="appsData" style="padding:14px 4px;font-size:12.2px;color:var(--text-emerald);">
        Zero harmful bloatware or matching unused programs found for this filter! Switch to "All Programs" anytime to browse every installed desktop application.
      </div>
    </div>

    <!-- v10.17 Deep All-Drive Storage, Temp, Caches, Recycle Bins, Hibernate & Leftover Archives Scanner -->
    <div v-if="filter === 'all' || filter === 'systmp'" class="card accent-emerald" style="margin-top:12px;">
      <div class="card-title">
        <span>All-Drive Deep Storage Bloat, System Caches, Recycle Bins &amp; Leftover Archives</span>
        <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
          <span class="badge" :class="deepLoading ? 'badge-cyan' : 'badge-amber'">
            {{ deepLoading ? 'Scanning all drives…' : `${deepTotalGb.toFixed(2)} GB Reclaimable` }}
          </span>
          <span v-if="deepData?.scanMs" class="badge badge-cyan">{{ (deepData.scanMs / 1000).toFixed(1) }}s</span>
          <button class="btn btn-sm btn-cyan" :disabled="deepLoading || deepCleanBusy" @click="loadDeepStorageBloat(true)">
            <BreezeIcon name="refresh" :size="11" /> Rescan All Drives
          </button>
        </div>
      </div>
      <div class="card-sub">
        Scans every mounted drive for NVMe SLC headroom, Windows <code>%TEMP%</code>, CrashDumps, Windows Update caches, old GPU driver extracts (<code>/AMD</code> / <code>/NVIDIA</code>), npm/uv/pip/NuGet/HuggingFace/Discord caches, Steam leftover downloads, per-drive Recycle Bins, <code>hiberfil.sys</code>, and large leftover archives — with individual &amp; bulk controls.
      </div>

      <!-- 1. All-Drive Free-Space & NVMe SLC Headroom Strip -->
      <div v-if="deepData?.drives?.length" style="margin-bottom:14px;">
        <div style="font-size:11.2px;font-weight:700;text-transform:uppercase;letter-spacing:.5px;color:var(--text-muted);margin-bottom:6px;">
          Mounted Fixed Drives &amp; NVMe SLC Headroom ({{ deepData.drives.length }} Drives)
        </div>
        <div class="deep-drives-grid">
          <div v-for="d in deepData.drives" :key="d.drive" class="deep-drive-card">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;margin-bottom:4px;">
              <strong style="font-size:12.6px;color:var(--text-main);">{{ d.drive }} <span style="font-weight:500;color:var(--text-muted);">({{ d.label }})</span></strong>
              <span class="badge" :class="d.healthTier === 'critical' ? 'badge-rose' : (d.healthTier === 'tight' ? 'badge-amber' : 'badge-emerald')">
                {{ d.freePct }}% Free
              </span>
            </div>
            <div class="deep-bar-track">
              <div class="deep-bar-fill" :class="d.healthTier === 'critical' ? 'fill-rose' : (d.healthTier === 'tight' ? 'fill-amber' : 'fill-emerald')" :style="{ width: `${Math.min(100, d.usedPct)}%` }"></div>
            </div>
            <div style="display:flex;justify-content:space-between;font-size:11px;color:var(--text-muted);margin-top:4px;">
              <span>{{ d.usedGb }} / {{ d.totalGb }} GB used</span>
              <strong style="color:var(--text-main);">{{ d.freeGb }} GB free</strong>
            </div>
            <div style="font-size:10.5px;color:var(--text-muted);margin-top:3px;">{{ d.advice }}</div>
            <div style="margin-top:6px;">
              <button class="btn btn-sm btn-cyan" :disabled="driveTopLoading[d.drive]" @click="toggleDriveTop(d.drive)">
                {{ driveTopLoading[d.drive] ? 'Measuring…' : (expandedDriveTop[d.drive] ? 'Hide Top Folders' : 'Inspect Top Folders') }}
              </button>
              <div v-if="expandedDriveTop[d.drive]" style="margin-top:6px;display:flex;flex-direction:column;gap:4px;">
                <div v-if="driveTopLoading[d.drive]" style="font-size:11px;color:var(--text-cyan);">Measuring top folders on {{ d.drive }}…</div>
                <div v-for="tf in (driveTopData[d.drive] || d.topFolders || [])" :key="tf.path" style="display:flex;justify-content:space-between;align-items:center;gap:6px;font-size:11px;padding:4px 6px;border-radius:var(--radius-sm);background:var(--surface-subtle);">
                  <span style="min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">
                    <strong style="color:var(--text-main);">{{ tf.name }}</strong>
                    <span v-if="tf.isRescueOrArchive" class="badge badge-amber" style="margin-left:5px;">Review / Rescue</span>
                  </span>
                  <span style="display:inline-flex;align-items:center;gap:6px;flex-shrink:0;">
                    <span class="badge badge-cyan">{{ tf.isPartialEstimate ? '≥' : '' }}{{ tf.sizeGb }} GB</span>
                    <button class="btn btn-sm btn-teal" @click="openFolder(tf.path)">Open</button>
                  </span>
                </div>
                <div v-if="!driveTopLoading[d.drive] && !(driveTopData[d.drive] || d.topFolders || []).length" style="font-size:11px;color:var(--text-muted);">No large root folders (&ge;0.25 GB) found.</div>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- 2. System, Temp, Recycle Bins, GPU, Dev/AI & Steam Caches (Bi-Directional Individual <-> Bulk) -->
      <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
        <div style="font-size:11.2px;font-weight:700;text-transform:uppercase;letter-spacing:.5px;color:var(--text-muted);">
          System Temp, Recycle Bins, GPU, Dev/AI &amp; Steam Caches ({{ deepData?.targets?.length || 0 }} Detected)
        </div>
        <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-emerald" :disabled="deepCleanBusy || deepLoading" @click="selectDeepTargetsByKind('safe')">Select Safe Caches</button>
          <button class="btn btn-sm btn-amber" :disabled="deepCleanBusy || deepLoading" @click="selectDeepTargetsByKind('recycle')">Select Recycle Bins</button>
          <button class="btn btn-sm btn-cyan" :disabled="deepCleanBusy || deepLoading" @click="selectDeepTargetsByKind('none')">Clear Sel</button>
          <button class="btn btn-sm btn-emerald" :disabled="deepCleanBusy || !deepData?.summary?.safeCacheGb" @click="runDeepClean({ mode: 'clean_all_safe' }, `Clean ALL safe temp & package caches (${(deepData?.summary?.safeCacheGb || 0).toFixed(2)} GB)? Active/in-use files are skipped safely.`)">
            Clean All Safe Caches ({{ (deepData?.summary?.safeCacheGb || 0).toFixed(2) }} GB)
          </button>
          <button class="btn btn-sm btn-rose" :disabled="deepCleanBusy || !deepData?.summary?.recycleTotalGb" @click="runDeepClean({ mode: 'empty_all_recycle' }, `Permanently empty ALL Recycle Bins across all drives (${(deepData?.summary?.recycleTotalGb || 0).toFixed(2)} GB)? This cannot be undone.`)">
            Empty All Recycle Bins ({{ (deepData?.summary?.recycleTotalGb || 0).toFixed(2) }} GB)
          </button>
          <button v-if="deepSelectedTargets.length" class="btn btn-sm btn-copper" :disabled="deepCleanBusy" @click="runDeepCleanSelectedTargets">
            {{ deepCleanBusy ? 'Cleaning…' : `Clean Selected (${deepSelectedTargets.length})` }}
          </button>
        </div>
      </div>

      <div v-if="deepCleanMsg" class="explain-box" style="margin-bottom:10px;font-size:12px;" :style="{ color: deepCleanIsErr ? 'var(--text-rose)' : 'var(--text-emerald)' }">
        {{ deepCleanMsg }}
      </div>

      <div v-if="deepLoading && !deepData" style="color:var(--text-cyan);font-size:12.3px;padding:12px 0;">
        Measuring %TEMP%, Recycle Bins, GPU driver extracts, npm/uv/pip/NuGet/HuggingFace caches, Steam libraries &amp; large archives across all fixed drives…
      </div>
      <div v-else-if="deepData?.targets?.length" class="cleanup-list" style="margin-bottom:12px;">
        <div v-for="t in deepData.targets" :key="t.id" class="cleanup-row">
          <input type="checkbox" :checked="deepSelectedTargets.includes(t.id)" @change="toggleDeepTarget(t.id)" style="cursor:pointer;" />
          <span class="badge" :class="deepSafetyBadge(t.safety)">{{ deepSafetyLabel(t.safety) }}</span>
          <div class="cleanup-path-col">
            <div style="font-size:12px;font-weight:700;color:var(--text-main);">
              {{ t.label }}
              <span class="badge badge-amber" style="margin-left:5px;">{{ t.sizeLabel }}</span>
              <span v-if="t.fileCount > 0" style="font-size:10.6px;font-weight:500;color:var(--text-muted);margin-left:5px;">({{ t.fileCount.toLocaleString() }} files)</span>
            </div>
            <div style="font-size:11px;color:var(--text-muted);">{{ t.description }}</div>
            <div class="cleanup-path">{{ t.path }}</div>
          </div>
          <div class="btn-row">
            <button v-if="t.cleanKind !== 'emptyRecycle' && t.path" class="btn btn-sm btn-cyan" @click="openFolder(t.path)">Open</button>
            <button
              class="btn btn-sm"
              :class="t.cleanKind === 'emptyRecycle' ? 'btn-rose' : (t.safety === 'review' ? 'btn-amber' : 'btn-emerald')"
              :disabled="deepCleanBusy"
              @click="runDeepCleanSingleTarget(t)"
            >
              {{ deepActionLabel(t) }}
            </button>
          </div>
        </div>
      </div>
      <div v-else-if="deepData" style="color:var(--text-emerald);font-size:12.3px;margin-bottom:12px;">
        All system temp folders, package caches, and Recycle Bins are clean!
      </div>

      <!-- 3. Windows System Footprint (hiberfil.sys reversible UAC toggle + pagefile visibility) -->
      <div v-if="deepData?.sysFiles?.length" style="margin-bottom:12px;">
        <div style="font-size:11.2px;font-weight:700;text-transform:uppercase;letter-spacing:.5px;color:var(--text-muted);margin-bottom:6px;">
          Windows System Footprint (Hibernation &amp; Virtual Memory)
        </div>
        <div style="display:flex;flex-direction:column;gap:6px;">
          <div v-for="sf in deepData.sysFiles" :key="sf.id" class="cleanup-row">
            <span class="badge" :class="deepSafetyBadge(sf.safety)">{{ deepSafetyLabel(sf.safety) }}</span>
            <div class="cleanup-path-col">
              <div style="font-size:12px;font-weight:700;color:var(--text-main);">
                {{ sf.label }} <span class="badge badge-cyan" style="margin-left:5px;">{{ sf.sizeLabel }}</span>
              </div>
              <div style="font-size:11px;color:var(--text-muted);">{{ sf.description }}</div>
            </div>
            <div v-if="sf.cleanKind === 'toggleHibernate'" class="btn-row">
              <button
                class="btn btn-sm"
                :class="sf.hibernateEnabled ? 'btn-amber' : 'btn-emerald'"
                :disabled="deepCleanBusy"
                @click="runDeepClean({ mode: 'toggle_hibernate', hibernateEnable: !sf.hibernateEnabled }, sf.hibernateEnabled ? `Disable Windows Hibernation (powercfg /h off via UAC) to reclaim ${sf.sizeLabel} immediately? You can re-enable anytime.` : 'Re-enable Windows Hibernation (powercfg /h on via UAC)?')"
              >
                {{ sf.hibernateEnabled ? 'Disable Hibernate (UAC)' : 'Re-Enable Hibernate (UAC)' }}
              </button>
            </div>
          </div>
        </div>
      </div>

      <!-- 4. Large Leftover Archives & Installers Across ALL Drives (Exact .iso/.rar/.7z/.zip/.msi/.part1.exe) -->
      <div>
        <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;">
          <div style="font-size:11.2px;font-weight:700;text-transform:uppercase;letter-spacing:.5px;color:var(--text-muted);">
            Large Leftover Archives &amp; Installers Across All Drives ({{ deepData?.archives?.length || 0 }} • {{ (deepData?.summary?.archivesTotalGb || 0).toFixed(2) }} GB)
          </div>
          <div class="btn-row" style="gap:6px;flex-wrap:wrap;align-items:center;">
            <span style="font-size:11px;color:var(--text-muted);">Min Size:</span>
            <button v-for="mb in [100, 250, 500, 1000]" :key="mb" class="chip" :class="{ active: deepMinMb === mb }" @click="deepMinMb = mb; loadDeepStorageBloat(true);">
              {{ mb >= 1000 ? '1 GB' : `${mb} MB` }}
            </button>
            <button v-if="deepData?.archives?.length" class="btn btn-sm btn-cyan" @click="deepSelectedArchives = deepSelectedArchives.length === deepData.archives.length ? [] : deepData.archives.map(a => a.path)">
              {{ deepSelectedArchives.length === deepData.archives.length ? 'Deselect Archives' : 'Select All Archives' }}
            </button>
            <button v-if="deepSelectedArchives.length" class="btn btn-sm btn-rose" :disabled="deepCleanBusy" @click="runDeepRecycleArchives(deepSelectedArchives)">
              Recycle Selected Archives ({{ deepSelectedArchives.length }})
            </button>
          </div>
        </div>
        <div v-if="deepData?.archives?.length" class="cleanup-list">
          <div v-for="a in deepData.archives" :key="a.id" class="cleanup-row">
            <input type="checkbox" :checked="deepSelectedArchives.includes(a.path)" @change="toggleDeepArchive(a.path)" style="cursor:pointer;" />
            <span class="badge badge-gold">{{ a.ext.toUpperCase() }}</span>
            <div class="cleanup-path-col">
              <div style="font-size:12px;font-weight:700;color:var(--text-main);">
                {{ a.name }}
                <span class="badge badge-amber" style="margin-left:5px;">{{ a.sizeLabel }}</span>
                <span style="font-size:10.6px;font-weight:500;color:var(--text-muted);margin-left:5px;">• {{ a.drive }} • {{ a.ageDays }}d old</span>
              </div>
              <div class="cleanup-path">{{ a.path }}</div>
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-cyan" @click="openFolder(a.path)">Open</button>
              <button class="btn btn-sm btn-rose" :disabled="deepCleanBusy" @click="runDeepRecycleArchives([a.path])">Recycle</button>
            </div>
          </div>
        </div>
        <div v-else-if="deepData" style="font-size:12px;color:var(--text-emerald);">
          No leftover archives/installers (&ge; {{ deepMinMb }} MB, older than 24h) found across your drives!
        </div>
      </div>
    </div>

    <!-- Safe Confirmation Modal -->
    <div v-if="confirmItem" class="modal-backdrop" @click.self="confirmItem = null">
      <div class="modal-box">
        <h3 style="font-size:15.5px;font-weight:800;margin-bottom:8px;">
          Confirm Cleanup — {{ confirmItem.title }} ({{ confirmItem.sizeLabel }})
        </h3>
        <div style="font-size:12px;color:var(--text-muted);margin-bottom:8px;">
          <strong>{{ confirmItem.label }}</strong><br />
          <code style="word-break:break-all;">{{ confirmItem.path }}</code>
        </div>
        <div style="margin-bottom:14px;">
          <span class="badge badge-emerald">{{ confirmItem.safety }}</span>
        </div>
        <div class="btn-row">
          <button class="btn btn-rose" @click="executeConfirmed">
            {{ confirmItem.actionKind === 'clearShaderCache' ? 'Clear Shader Cache' : (confirmItem.actionKind === 'steamUninstall' || confirmItem.actionKind === 'recycleGameFolder' ? 'Snapshot Saves & Uninstall' : 'Move to Recycle Bin') }}
          </button>
          <button class="btn btn-amber" @click="confirmItem = null">Cancel</button>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.cleanup-hub { display: flex; flex-direction: column; }
.cleanup-list { display: flex; flex-direction: column; gap: 8px; max-height: 540px; overflow-y: auto; padding-right: 4px; }
.cleanup-group { background: var(--bg-input); border: 1px solid var(--border); border-radius: var(--radius); padding: 8px 10px; display: flex; flex-direction: column; gap: 6px; }
.cleanup-group-head { display: flex; justify-content: space-between; align-items: center; gap: 8px; flex-wrap: wrap; }
.cleanup-row { display: flex; align-items: center; gap: 9px; flex-wrap: wrap; padding: 6px 8px; border-radius: var(--radius-sm); background: var(--surface-subtle); border: 1px solid var(--border-subtle); }
.cleanup-row.is-keep { border-left: 3px solid var(--emerald); }
.cleanup-path-col { min-width: 0; flex: 1; }
.cleanup-path { font-size: 10.6px; color: var(--text-muted); font-family: Consolas, monospace; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.deep-drives-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(250px, 1fr)); gap: 9px; }
.deep-drive-card { background: var(--bg-input); border: 1px solid var(--border); border-radius: var(--radius); padding: 9px 11px; }
.deep-bar-track { height: 7px; border-radius: 99px; background: var(--surface-subtle); overflow: hidden; border: 1px solid var(--border-subtle); }
.deep-bar-fill { height: 100%; border-radius: 99px; transition: width 0.25s ease; }
.fill-emerald { background: var(--emerald); }
.fill-amber { background: var(--amber); }
.fill-rose { background: var(--rose); }
</style>
