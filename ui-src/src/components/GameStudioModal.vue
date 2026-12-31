<script setup>
import { reviewFiles, requestDlc, requestBatch, syncPolicy, settings as dlcOptions } from '../composables/dlcActions';
import { ref, computed, watch, defineAsyncComponent } from 'vue';
import {
  store, TOKEN, api, notify, gameCoverUrl, fallbackGameSvgUrl, setItemProgress,
  refreshItemMetacritic, openAutoTuneModal, quickAutoTuneAndLaunch, installOwnedGame, jumpToHydraDownload,
  runAskGameCheck, openExternalUrl, loadGames, switchTab, navigateToFeature, openWatchOrPlayTogether,
  openCollectionPicker, getItemLabels, resolveCustomLinks, openHydraModal, openDlcModal, openUpdatesModal
} from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import { setViewPref } from '../utils/viewPrefs';
import MetacriticBadge from './MetacriticBadge.vue';
import BreezeIcon from './BreezeIcon.vue';
import GameEditStudioSection from './GameEditStudioSection.vue';

const SteamParityModal = defineAsyncComponent(() => import('./SteamParityModal.vue'));
const dossierTab = ref('overview'); // overview | graphics | mods | input

const game = computed(() => store.games.find(g => g.id === store.gameStudioId) || null);
const customGameLinks = computed(() => game.value ? resolveCustomLinks('game', game.value) : []);
const householdProf = computed(() => store.customization?.state?.profile || {
  householdMode: 'couple',
  primaryUserName: 'Player 1',
  partnerUserName: 'Partner'
});
const isSoloMode = computed(() => householdProf.value.householdMode === 'solo');

async function deleteThisGameSave(snapshotId) {
  hydraToolBusy.value = true;
  try {
    const r = await api('/api/hydra-parity/saves/delete', { snapshotId });
    notify(r?.message || 'Deleted save snapshot.', !r?.ok);
    if (game.value) await loadGameHydraExtras(game.value);
  } finally {
    hydraToolBusy.value = false;
  }
}

function jumpToEditLinks() {
  store.gameStudioId = null;
  navigateToFeature({ tab: 'tab-setup', subTab: 'connections' });
}
const cap240 = ref(230);
const cap480 = ref(460);
const cap120 = ref(116);
const rtssHookEnabled = ref(null);
const changingCaps = ref(false);
const uniqueCap = computed(() => game.value?.rtssIdentityCount === 1 && !!game.value?.rtssTableStamp);
const activeDisplayRtssSummary = ref('');

function applyPerGameCapPreset(c240, c480, c120) {
  cap240.value = c240;
  cap480.value = c480;
  cap120.value = c120;
}

async function editGameCap(action) {
  const item = game.value;
  if (!item || changingCaps.value || !uniqueCap.value) return;
  const currentHook = rtssHookEnabled.value;
  const values = [cap240.value, cap480.value, cap120.value];
  if (action === 'setRtssHook' && typeof currentHook !== 'boolean') return;
  if (action === 'setRtssCaps' && !values.every(x => Number.isInteger(x) && x >= 0 && x <= 1000)) {
    notify('Enter whole numbers between 0 and 1000.', true);
    return;
  }
  const impact = action === 'setRtssHook'
    ? (currentHook ? 'Disable' : 'Enable') + ' the per-game RTSS hook. This writes the hook preference. The OSD and frame limit are left alone.'
    : (action === 'undoRtssCaps' ? 'Restore the previous cap template.' : 'Save ' + values.join(' / ') + ' FPS for the three display presets.') +
      ' This edits only the selected entry in rtss-caps.json. Nothing is applied to running games.';
  changingCaps.value = true;
  try {
    if (!(await askConfirm(impact, item.name))) return;
    if (item.id !== game.value?.id || item.exe !== game.value?.exe) return;
    const r = await api('/api/games/action', {
      action, reviewed:true, id:item.id, exe:item.exe, name:item.name, rtssTableStamp:item.rtssTableStamp,
      currentHook, enabled:!currentHook, cap240:values[0], cap480:values[1], cap120:values[2]
    });
    notify(r?.message || 'Could not verify this profile.', !r?.ok);
    await loadGames(true);
  } finally { changingCaps.value = false; }
}

// Multi-Source Achievements State
const achLoading = ref(false);
const achData = ref(null);
const achFilter = ref('all'); // all | unlocked | locked
const gogAchBusy = ref(false);
const dlcLoading = ref(false);
const dlcData = ref(null);
const dlcFilter = ref('all'); // all | free | installed | sale
const selectedFreeDlcIds = ref([]);
const dlcBatchBusy = ref(false);
const paradoxGameMatch = ref(null);
const paradoxBusy = ref(false);
const localDlcBusyKey = ref('');
const dealData = ref(null);
const dealLoading = ref(false);

const advOptiOpen = ref(false);
const advOptiBusy = ref(false);
const advOptiForm = ref({
  proxyDll: 'dxgi.dll',
  qualityRatio: 'Auto',
  sharpness: 0.35,
  inputApi: 'Auto',
  dxgiSpoof: false
});

function openGameUpdatesCenter() {
  if (!game.value) return;
  const gid = game.value.id;
  store.gameStudioId = null;
  openUpdatesModal('scanner', gid);
}

function openGameAntiCheatAudit() {
  if (!game.value) return;
  const gid = game.value.id;
  store.gameStudioId = null;
  store.dlcModalGameId = gid;
  store.dlcModalTab = 'anticheat';
  openDlcModal('anticheat', gid);
}

function openGameDepotBloatSizes() {
  if (!game.value) return;
  const gid = game.value.id;
  store.gameStudioId = null;
  store.dlcModalGameId = gid;
  store.dlcModalTab = 'depots';
  store.pendingNav = { tab: 'tab-cleanup', subTab: 'depots', gameId: gid };
  navigateToFeature({ tab: 'tab-cleanup', subTab: 'depots', gameId: gid });
}

async function applyAdvancedOptiScaler() {
  const g = game.value;
  if (!g || advOptiBusy.value) return;
  advOptiBusy.value = true;
  try {
    const r = await api('/api/games/optiscaler-advanced', {
      gameId: g.id,
      gameName: g.name || '',
      gameDir: g.dir || '',
      exeName: g.exeName || '',
      bitness: g.bitness || 64,
      proxyDll: advOptiForm.value.proxyDll,
      qualityRatio: advOptiForm.value.qualityRatio,
      sharpness: Number(advOptiForm.value.sharpness),
      inputApi: advOptiForm.value.inputApi,
      dxgiSpoof: !!advOptiForm.value.dxgiSpoof
    });
    notify(r?.message || 'Applied Advanced OptiScaler configuration.', !r?.ok);
    if (r?.ok) {
      await Promise.all([loadUpscalerState(g), loadGames(true)]);
    }
  } finally {
    advOptiBusy.value = false;
  }
}

async function toggleLocalDlcPack(pack, ecosystemHint = '') {
  const g = game.value;
  if (!g || !pack || localDlcBusyKey.value) return;
  const rel = pack.relativePath || pack.infoFile || pack.manifestFile || pack.fileName || String(pack.id || '');
  const key = `${ecosystemHint}:${rel}`;
  localDlcBusyKey.value = key;
  try {
    const curEnabled = pack.enabled !== false && !pack.disabled;
    const ok = await reviewFiles({
      gameId: g.id, gameDir: g.dir || '', relativePath: rel, enabled: !curEnabled
    });
    if (ok) await loadStoreDlcs();
  } finally {
    localDlcBusyKey.value = '';
  }
}

const steamGameAppId = computed(() => String(game.value?.steamAppId || game.value?.resolvedSteamAppId || '').trim());

const claimableFreeSteamDlcs = computed(() =>
  (dlcData.value?.steam?.items || []).filter(x => x.isFree && !x.depotDetected)
);

const filteredSteamDlcs = computed(() => {
  const list = dlcData.value?.steam?.items || [];
  if (dlcFilter.value === 'free') return list.filter(x => x.isFree);
  if (dlcFilter.value === 'installed') return list.filter(x => x.depotDetected);
  if (dlcFilter.value === 'sale') return list.filter(x => (x.discountPct || 0) > 0);
  return list;
});

function toggleFreeDlcSelect(appId) {
  const id = String(appId || '');
  if (!id) return;
  const idx = selectedFreeDlcIds.value.indexOf(id);
  if (idx >= 0) selectedFreeDlcIds.value.splice(idx, 1);
  else selectedFreeDlcIds.value.push(id);
}

function selectAllFreeDlcs() {
  selectedFreeDlcIds.value = claimableFreeSteamDlcs.value.map(x => String(x.appId));
}

function clearFreeDlcSelection() {
  selectedFreeDlcIds.value = [];
}

async function claimFreeDlcsBatch(ids) {
  const cleanIds = (ids || []).map(x => String(x).trim()).filter(Boolean);
  if (!cleanIds.length || dlcBatchBusy.value) return;
  dlcBatchBusy.value = true;
  try {
    await requestBatch(cleanIds.map(dlcAppId => ({ dlcAppId, parentSteamAppId: steamGameAppId.value, gameDir: game.value?.dir || '' })));
  } catch (e) {
    notify(`Could not request free DLCs: ${e?.message || e}`, true);
  } finally {
    dlcBatchBusy.value = false;
  }
}

function normalizeGameMatchKey(s) {
  return String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, '');
}

async function loadParadoxMatchForGame(g) {
  if (!g) { paradoxGameMatch.value = null; return; }
  try {
    const r = await api('/api/dlc-integrity/paradox');
    const games = r?.games || [];
    const target = normalizeGameMatchKey(g.name);
    const hit = games.find(pg => {
      const fk = normalizeGameMatchKey(pg.folderName);
      return fk && target && (fk === target || target.includes(fk) || fk.includes(target));
    }) || null;
    paradoxGameMatch.value = hit;
  } catch {
    paradoxGameMatch.value = null;
  }
}

async function toggleGameParadoxDlc(relativePath, enabled) {
  const pg = paradoxGameMatch.value;
  if (!pg || paradoxBusy.value) return;
  paradoxBusy.value = true;
  try {
    const r = await api('/api/dlc-integrity/paradox/toggle', {
      folderName: pg.folderName,
      kind: 'dlc',
      relativePath,
      enabled: !!enabled
    });
    notify(r?.message || 'Updated Paradox DLC.', !r?.ok);
    if (r?.state?.games) {
      paradoxGameMatch.value = r.state.games.find(x => x.folderName === pg.folderName) || pg;
    }
  } finally {
    paradoxBusy.value = false;
  }
}

async function toggleAllGameParadoxDlcs(enabled) {
  const pg = paradoxGameMatch.value;
  if (!pg || paradoxBusy.value) return;
  paradoxBusy.value = true;
  try {
    const r = await api('/api/dlc-integrity/paradox/toggle-all', {
      folderName: pg.folderName,
      kind: 'dlc',
      enabled: !!enabled
    });
    notify(r?.message || 'Updated all Paradox DLCs.', !r?.ok);
    if (r?.state?.games) {
      paradoxGameMatch.value = r.state.games.find(x => x.folderName === pg.folderName) || pg;
    }
  } finally {
    paradoxBusy.value = false;
  }
}

async function loadDealsForGame() {
  const g = game.value;
  if (!g) return;
  dealLoading.value = true;
  try {
    const q = new URLSearchParams({
      title: g.name || '',
      steamAppId: String(g.steamAppId || g.resolvedSteamAppId || '')
    });
    const r = await api(`/api/dlc-integrity/deals?${q.toString()}`);
    if (r?.ok) dealData.value = r;
  } finally {
    dealLoading.value = false;
  }
}

async function claimFreeDlcFromModal(dlcAppId, uri, name) {
  await requestDlc({ dlcAppId, parentSteamAppId: steamGameAppId.value, gameDir: game.value?.dir || '', name, storeUrl: uri });
}

// Couple Co-Op Journal State
const journal = ref({ gameId: '', gameName: '', whereWeLeftOff: '', hisRating: 0, herRating: 0, sharedRating: 0, bosses: [], updatedAt: '' });
const newBossName = ref('');
const journalSaving = ref(false);

// v6.1 Adaptive Tune, CapFrameX & QoL State
const qolData = ref(null);
const qolLoading = ref(false);
const tuneBusy = ref(false);
const tuneResult = ref(null);
const upscalerState = ref(null);
const upscalerBusy = ref(false);
const engineResult = ref(null);
const engineBusy = ref(false);
const benchCompare = ref(null);
const qualityMode = ref('optimal');
const pcgwInfo = ref(null);
const pcgwBusy = ref(false);
const enrichGameBusy = ref(false);
const gameSaves = ref([]);
const gameShots = ref([]);
const gameDllReport = ref(null);
const hydraToolBusy = ref(false);

// Wave 4: Anti-Cheat-Safe NVIDIA DLSS 3/4 Inspector & 21:9 Ultrawide Hor+ FOV Studio
const dlssInfo = ref(null);
const dlssPresetPick = ref('K');
const dlssVaultPick = ref('');
const dlssBusy = ref(false);
const uwInfo = ref(null);
const uwResPick = ref('3440x1440');
const uwBusy = ref(false);

async function loadWave4GameHardware(g) {
  if (!g || g.isInstalled === false) {
    dlssInfo.value = null;
    uwInfo.value = null;
    return;
  }
  try {
    const q = new URLSearchParams({ gameName: g.name || '', gameDir: g.dir || '' });
    const [dl, uw] = await Promise.all([
      api(`/api/wave4/hardware/dlss?${q.toString()}`).catch(() => null),
      api(`/api/wave4/hardware/ultrawide?${q.toString()}`).catch(() => null)
    ]);
    dlssInfo.value = dl;
    if (dl?.activePreset) dlssPresetPick.value = dl.activePreset === 'Default' ? 'K' : dl.activePreset;
    uwInfo.value = uw;
    if (uw?.detectedDisplay?.width >= 2500 && uw.detectedDisplay.width / Math.max(1, uw.detectedDisplay.height) >= 2.1) {
      uwResPick.value = `${uw.detectedDisplay.width}x${uw.detectedDisplay.height}`;
    }
  } catch {}
}

async function applyGameDlss() {
  const g = game.value;
  if (!g || dlssBusy.value) return;
  dlssBusy.value = true;
  try {
    const r = await api('/api/wave4/hardware/dlss/apply', {
      gameName: g.name || '',
      gameDir: g.dir || '',
      preset: dlssPresetPick.value,
      vaultDllPath: dlssVaultPick.value || null
    });
    notify(r?.message || 'Applied DLSS preset.', !r?.ok);
    if (r?.inspection) dlssInfo.value = r.inspection;
  } finally {
    dlssBusy.value = false;
  }
}

async function rollbackGameDlss() {
  const g = game.value;
  if (!g || dlssBusy.value) return;
  dlssBusy.value = true;
  try {
    const r = await api('/api/wave4/hardware/dlss/rollback', {
      gameName: g.name || '',
      gameDir: g.dir || ''
    });
    notify(r?.message || 'Restored original DLSS.', !r?.ok);
    if (r?.inspection) dlssInfo.value = r.inspection;
  } finally {
    dlssBusy.value = false;
  }
}

async function applyGameUltrawide() {
  const g = game.value;
  if (!g || uwBusy.value) return;
  uwBusy.value = true;
  try {
    const [wStr, hStr] = String(uwResPick.value || '3440x1440').split('x');
    const r = await api('/api/wave4/hardware/ultrawide/apply', {
      gameName: g.name || '',
      gameDir: g.dir || '',
      targetWidth: Number(wStr) || 3440,
      targetHeight: Number(hStr) || 1440
    });
    notify(r?.message || 'Applied Ultrawide Hor+ FOV fix.', !r?.ok);
    if (r?.inspection) uwInfo.value = r.inspection;
  } finally {
    uwBusy.value = false;
  }
}

async function rollbackGameUltrawide() {
  const g = game.value;
  if (!g || uwBusy.value) return;
  uwBusy.value = true;
  try {
    const r = await api('/api/wave4/hardware/ultrawide/rollback', {
      gameName: g.name || '',
      gameDir: g.dir || ''
    });
    notify(r?.message || 'Restored original aspect config.', !r?.ok);
    if (r?.inspection) uwInfo.value = r.inspection;
  } finally {
    uwBusy.value = false;
  }
}

async function loadGameHydraExtras(g) {
  if (!g) { gameSaves.value = []; gameShots.value = []; gameDllReport.value = null; return; }
  try {
    const [sv, sh] = await Promise.all([
      api(`/api/hydra-parity/saves?gameId=${encodeURIComponent(g.id)}`),
      api(`/api/hydra-parity/screenshots?gameId=${encodeURIComponent(g.id)}&steamAppId=${encodeURIComponent(g.steamAppId || '')}&limit=12`)
    ]);
    gameSaves.value = sv?.snapshots || [];
    gameShots.value = sh?.items || [];
  } catch {}
}

async function createShortcutForGame(desktop, startMenu, steamNonSteam) {
  const g = game.value;
  if (!g?.exe) { notify('No local executable path set for this game.', true); return; }
  hydraToolBusy.value = true;
  try {
    const r = await api('/api/hydra-parity/shortcuts/create', {
      gameName: g.name,
      exePath: g.exe,
      launchArgs: g.launchArgs || '',
      desktop,
      startMenu,
      steamNonSteam
    });
    notify(r?.message || 'Created shortcut.', !r?.ok);
  } finally {
    hydraToolBusy.value = false;
  }
}

async function checkGamePeDlls() {
  const g = game.value;
  const target = g?.exe || g?.dir;
  if (!target) { notify('Game is not installed locally.', true); return; }
  hydraToolBusy.value = true;
  try {
    const r = await api('/api/hydra-parity/dependencies/scan', { path: target });
    gameDllReport.value = r;
    notify(r?.message || 'DLL check finished.', !r?.ok || !r?.healthy);
  } finally {
    hydraToolBusy.value = false;
  }
}

async function snapshotThisGameSave() {
  const g = game.value;
  if (!g) return;
  hydraToolBusy.value = true;
  try {
    const r = await api('/api/hydra-parity/saves/backup', {
      gameId: g.id,
      gameName: g.name,
      source: g.source || 'PC',
      gameDir: g.dir || ''
    });
    notify(r?.message || 'Save snapshot complete.', !r?.ok);
    await loadGameHydraExtras(g);
  } finally {
    hydraToolBusy.value = false;
  }
}

async function restoreThisGameSave(snapshotId) {
  hydraToolBusy.value = true;
  try {
    const r = await api('/api/hydra-parity/saves/restore', { snapshotId });
    notify(r?.message || 'Restored save.', !r?.ok);
  } finally {
    hydraToolBusy.value = false;
  }
}

async function snapThisGameScreenshot() {
  const g = game.value;
  if (!g) return;
  const r = await api('/api/hydra-parity/screenshots/capture', {
    gameId: g.id,
    gameName: g.name,
    steamAppId: String(g.steamAppId || '')
  });
  notify(r?.message || 'Captured screenshot.', !r?.ok);
  await loadGameHydraExtras(g);
}
const gameLangState = ref({
  loading: false,
  busy: false,
  supported: false,
  steamRunning: false,
  language: 'english',
  languages: [],
  steamUrl: '',
  message: ''
});

async function loadGameLanguage(g) {
  if (!g || g.isInstalled === false) {
    gameLangState.value = { loading: false, busy: false, supported: false, steamRunning: false, language: 'english', languages: [], steamUrl: '', message: '' };
    return;
  }
  gameLangState.value.loading = true;
  try {
    const r = await api('/api/games/action', {
      action: 'getGameLanguage',
      id: g.id,
      name: g.name,
      source: g.source || '',
      steamAppId: String(g.steamAppId || g.resolvedSteamAppId || '')
    });
    gameLangState.value = {
      loading: false,
      busy: false,
      supported: !!r?.supported,
      steamRunning: !!r?.steamRunning,
      language: r?.language || 'english',
      languages: r?.languages || [],
      steamUrl: r?.steamUrl || '',
      message: r?.message || ''
    };
  } catch {
    gameLangState.value.loading = false;
  }
}

async function applyGameLanguage() {
  const g = game.value;
  if (!g || !gameLangState.value.supported) return;
  gameLangState.value.busy = true;
  try {
    const r = await api('/api/games/action', {
      action: 'setGameLanguage',
      id: g.id,
      name: g.name,
      source: g.source || '',
      steamAppId: String(g.steamAppId || g.resolvedSteamAppId || ''),
      language: gameLangState.value.language
    });
    if (r?.message) gameLangState.value.message = r.message;
    if (r?.steamRunning !== undefined) gameLangState.value.steamRunning = !!r.steamRunning;
    notify(r?.message || (r?.ok ? 'Updated game language.' : 'Could not update game language.'), !r?.ok);
  } finally {
    gameLangState.value.busy = false;
  }
}

async function refreshGameRatingsAndTags() {
  const g = game.value;
  if (!g) return;
  enrichGameBusy.value = true;
  try {
    const r = await api('/api/metadata/enrich/single', {
      domain: 'game',
      id: g.id,
      steamAppId: String(g.steamAppId || ''),
      title: g.name
    });
    if (r?.ok && r.data) {
      const idx = store.games.findIndex(x => x.id === g.id);
      if (idx !== -1) {
        const d = r.data;
        store.games[idx] = {
          ...store.games[idx],
          esrb: d.esrb || store.games[idx].esrb,
          pegi: d.pegi || store.games[idx].pegi,
          usk: d.usk || store.games[idx].usk,
          esrbDescriptors: d.esrbDescriptors || store.games[idx].esrbDescriptors,
          pegiDescriptors: d.pegiDescriptors || store.games[idx].pegiDescriptors,
          deckStatus: d.deckStatus !== undefined ? d.deckStatus : store.games[idx].deckStatus,
          scorePct: d.scorePct || store.games[idx].scorePct,
          voteCount: d.voteCount || store.games[idx].voteCount,
          tags: (d.tags || []).length ? d.tags : store.games[idx].tags,
          steamCategories: (d.steamCategories || []).length ? d.steamCategories : store.games[idx].steamCategories,
          pcgwEngine: d.pcgwEngine || store.games[idx].pcgwEngine,
          pcgwApis: d.pcgwApis || store.games[idx].pcgwApis,
          pcgwHdr: d.pcgwHdr || store.games[idx].pcgwHdr,
          pcgwUltrawide: d.pcgwUltrawide || store.games[idx].pcgwUltrawide,
          enrichedV2: true
        };
      }
      notify('Refreshed Steam ratings, tags, Deck status & PCGamingWiki specs!');
    } else {
      notify(r?.message || 'Could not refresh ratings/tags.', true);
    }
  } finally {
    enrichGameBusy.value = false;
  }
}
const showImporter = ref(false);
const importText = ref('');
const importSource = ref('r/OptimizedGaming');
const importBusy = ref(false);
const tuneOpts = ref({
  zeroBlur: true,
  graphicsByVram: true,
  includeEnginePerf: true,
  syncHdrNits: true,
  rawMouse: true,
  exclusiveFullscreenVsyncOff: true,
  skipIntros: true
});

async function loadGameQol(g) {
  if (!g || g.isInstalled === false) { qolData.value = null; return; }
  qolLoading.value = true;
  tuneResult.value = null;
  try {
    const q = new URLSearchParams({
      gameId: g.id || '',
      name: g.name || '',
      dir: g.dir || '',
      exe: g.exeName || '',
      engine: g.engine || '',
      nucleus: g.nucleusHandler || '',
      appId: g.steamAppId || g.resolvedSteamAppId || ''
    });
    qolData.value = await api(`/api/tuning/game-qol?${q.toString()}`);
    if (qolData.value?.recommendedQualityMode) qualityMode.value = qolData.value.recommendedQualityMode;
  } catch { qolData.value = null; }
  qolLoading.value = false;
}

async function loadUpscalerState(g) {
  if (!g || g.isInstalled === false) { upscalerState.value = null; return; }
  try {
    const q = new URLSearchParams({
      gameId: g.id || '',
      name: g.name || '',
      dir: g.dir || '',
      exe: g.exeName || '',
      is480: g.isEsports480 ? '1' : '0'
    });
    upscalerState.value = await api(`/api/tuning/upscaler?${q.toString()}`);
    if (upscalerState.value) {
      if (upscalerState.value.proxyDll) advOptiForm.value.proxyDll = upscalerState.value.proxyDll;
      if (upscalerState.value.qualityRatio) advOptiForm.value.qualityRatio = upscalerState.value.qualityRatio;
      if (typeof upscalerState.value.sharpness === 'number') advOptiForm.value.sharpness = upscalerState.value.sharpness;
      if (upscalerState.value.inputApi) advOptiForm.value.inputApi = upscalerState.value.inputApi;
      if (typeof upscalerState.value.dxgiSpoof === 'boolean') advOptiForm.value.dxgiSpoof = upscalerState.value.dxgiSpoof;
    }
  } catch { upscalerState.value = null; }
}

async function applyEnginePerf(dryRun) {
  const g = game.value;
  if (!g) return;
  engineBusy.value = true;
  try {
    const r = await api('/api/limitless/engine-apply', {
      gameId: g.id,
      gameName: g.name,
      gameDir: g.dir || '',
      exeName: g.exeName || '',
      engineType: 'auto',
      dryRun
    });
    engineResult.value = r;
    notify(r.message, !r.ok);
  } finally {
    engineBusy.value = false;
  }
}

async function revertEnginePerf() {
  const g = game.value;
  if (!g) return;
  engineBusy.value = true;
  try {
    const r = await api('/api/limitless/engine-revert', { gameId: g.id });
    engineResult.value = r;
    notify(r.message, !r.ok);
  } finally {
    engineBusy.value = false;
  }
}

async function loadBenchCompare(g) {
  if (!g || g.isInstalled === false) { benchCompare.value = null; return; }
  try {
    const r = await api(`/api/limitless/benchmark-compare?gameName=${encodeURIComponent(g.name || '')}`);
    benchCompare.value = (r?.ok && r?.hasComparison !== false && r?.verdict) ? r : null;
  } catch { benchCompare.value = null; }
}

async function switchUpscalerMode(mode) {
  const g = game.value;
  if (!g) return;
  upscalerBusy.value = true;
  try {
    const r = await api('/api/tuning/upscaler-apply', {
      gameId: g.id,
      gameName: g.name,
      gameDir: g.dir || '',
      exeName: g.exeName || '',
      mode
    });
    notify(r.message, !r.ok);
    if (r.ok) await loadUpscalerState(g);
  } finally {
    upscalerBusy.value = false;
  }
}

async function revertUpscalerMode() {
  const g = game.value;
  if (!g) return;
  upscalerBusy.value = true;
  try {
    const r = await api('/api/tuning/upscaler-revert', { gameId: g.id });
    notify(r.message, !r.ok);
    if (r.ok) await loadUpscalerState(g);
  } finally {
    upscalerBusy.value = false;
  }
}

async function applyAdaptiveTune(dryRun) {
  const g = game.value;
  if (!g) return;
  tuneBusy.value = true;
  try {
    const r = await api('/api/tuning/game-apply', {
      gameId: g.id,
      gameName: g.name,
      gameDir: g.dir || '',
      exeName: g.exeName || '',
      engine: g.engine || '',
      ...tuneOpts.value,
      qualityMode: qualityMode.value,
      dryRun
    });
    tuneResult.value = r;
    notify(r.message, !r.ok);
    if (!dryRun && r.ok) await loadGameQol(g);
  } finally {
    tuneBusy.value = false;
  }
}

async function revertAdaptiveTune() {
  const g = game.value;
  if (!g) return;
  tuneBusy.value = true;
  try {
    const r = await api('/api/tuning/game-revert', { gameId: g.id });
    tuneResult.value = r;
    notify(r.message, !r.ok);
    if (r.ok) await loadGameQol(g);
  } finally {
    tuneBusy.value = false;
  }
}

async function applyCuratedProfile(dryRun) {
  const g = game.value;
  if (!g) return;
  tuneBusy.value = true;
  try {
    const r = await api('/api/tuning/optimized-apply', {
      gameId: g.id,
      gameName: g.name,
      gameDir: g.dir || '',
      exeName: g.exeName || '',
      engine: g.engine || '',
      dryRun
    });
    tuneResult.value = r;
    notify(r.message, !r.ok);
    if (!dryRun && r.ok) await loadGameQol(g);
  } finally {
    tuneBusy.value = false;
  }
}

async function copyCuratedChecklist() {
  const p = qolData.value?.optimizedProfile;
  if (!p) return;
  const lines = [`${p.title} — Optimized Settings (${p.source} | ${p.estimatedGain})`];
  if (p.upscalerTip) lines.push(`Upscaler: ${p.upscalerTip}`);
  for (const s of (p.settings || [])) lines.push(`• ${s.name}: ${s.value} (${s.impact}) — ${s.why}`);
  try {
    await navigator.clipboard.writeText(lines.join('\n'));
    notify(`Copied ${p.title} optimized checklist!`, false);
  } catch {
    notify('Could not access clipboard.', true);
  }
}

function searchSourceUrl(kind) {
  const q = encodeURIComponent(game.value?.name || '');
  if (kind === 'reddit') return `https://www.reddit.com/r/OptimizedGaming/search/?q=${q}&restrict_sr=1`;
  if (kind === 'pcopt') return `https://pcoptimizedsettings.com/?s=${q}`;
  return `https://www.youtube.com/results?search_query=${q}+optimized+settings+Digital+Foundry+BenchmarKing`;
}

async function pullPcgwSpecs() {
  const g = game.value;
  if (!g) return;
  pcgwBusy.value = true;
  try {
    const r = await api(`/api/tuning/pcgw-info?name=${encodeURIComponent(g.name)}`);
    pcgwInfo.value = r;
    notify(r?.ok ? `Loaded PCGamingWiki info for ${r.title}!` : (r?.message || 'PCGW lookup failed'), !r?.ok);
  } finally {
    pcgwBusy.value = false;
  }
}

async function submitGuideImport() {
  const g = game.value;
  if (!g || !importText.value.trim()) return;
  importBusy.value = true;
  try {
    const r = await api('/api/tuning/optimized-import', {
      gameName: g.name,
      rawText: importText.value,
      sourceLabel: importSource.value
    });
    notify(r?.message || 'Import complete', !r?.ok);
    if (r?.ok) {
      showImporter.value = false;
      importText.value = '';
      await loadGameQol(g);
    }
  } finally {
    importBusy.value = false;
  }
}

async function clearImportedGuide() {
  const g = game.value;
  if (!g) return;
  const r = await api('/api/tuning/optimized-clear', { gameName: g.name });
  notify(r?.message || 'Removed custom guide', !r?.ok);
  await loadGameQol(g);
}

const filteredAchItems = computed(() => {
  const items = achData.value?.items || [];
  if (achFilter.value === 'unlocked') return items.filter(a => a.unlocked);
  if (achFilter.value === 'locked') return items.filter(a => !a.unlocked);
  return items;
});

async function loadAchievements(g, refresh = false) {
  if (!g) return;
  achLoading.value = true;
  try {
    const q = new URLSearchParams({
      appId: g.steamAppId || g.resolvedSteamAppId || '',
      name: g.name || '',
      dir: g.dir || '',
      playniteId: g.playniteId || '',
      refresh: refresh ? '1' : '0'
    });
    achData.value = await api(`/api/achievements?${q.toString()}`);
  } catch { achData.value = null; }
  achLoading.value = false;
}

async function installOfflineGogEmuNow() {
  if (gogAchBusy.value) return;
  gogAchBusy.value = true;
  try {
    notify('Installing NemirtingasGalaxyEmu (x64 + x86) for Offline GOG Achievements...');
    const r = await api('/api/achievements/gog-offline/install-emu', {});
    notify(r?.message || 'Installed Offline GOG Emu.', !r?.ok);
    if (game.value) await loadAchievements(game.value, true);
  } catch (err) {
    notify(`GOG Emu install error: ${err?.message || err}`, true);
  } finally {
    gogAchBusy.value = false;
  }
}

async function toggleOfflineGogAchievements(enable) {
  const g = game.value;
  if (!g || gogAchBusy.value) return;
  gogAchBusy.value = true;
  try {
    const endpoint = enable ? '/api/achievements/gog-offline/enable' : '/api/achievements/gog-offline/disable';
    const r = await api(endpoint, {
      dir: g.dir || '',
      name: g.name || '',
      appId: g.steamAppId || g.resolvedSteamAppId || ''
    });
    notify(r?.message || (enable ? 'Enabled Offline GOG Achievements!' : 'Restored original Galaxy DLL.'), !r?.ok);
    await loadAchievements(g, true);
  } catch (err) {
    notify(`GOG Offline Achievements error: ${err?.message || err}`, true);
  } finally {
    gogAchBusy.value = false;
  }
}

async function loadJournal(g) {
  if (!g) return;
  try {
    const r = await api(`/api/journal?gameId=${encodeURIComponent(g.id)}&name=${encodeURIComponent(g.name)}`);
    if (r?.ok && r.entry) journal.value = r.entry;
    else journal.value = { gameId: g.id, gameName: g.name, whereWeLeftOff: '', hisRating: 0, herRating: 0, sharedRating: 0, bosses: [], updatedAt: '' };
  } catch {}
}

function addBoss() {
  const nm = newBossName.value.trim();
  if (!nm) return;
  journal.value.bosses = [...(journal.value.bosses || []), { id: String(Date.now()), name: nm, done: false }];
  newBossName.value = '';
}

function removeBoss(id) {
  journal.value.bosses = (journal.value.bosses || []).filter(b => b.id !== id);
}

async function saveJournal() {
  if (!game.value) return;
  journalSaving.value = true;
  try {
    journal.value.gameId = game.value.id;
    journal.value.gameName = game.value.name;
    const r = await api('/api/journal/save', journal.value);
    if (r?.ok && r.entry) journal.value = r.entry;
    notify(r.message, !r.ok);
    loadGames(true);
  } catch (err) {
    notify(err?.message || 'Could not save journal.', true);
  } finally {
    journalSaving.value = false;
  }
}

async function loadStoreDlcs() {
  const g = game.value;
  if (!g) return;
  dlcLoading.value = true;
  selectedFreeDlcIds.value = [];
  try {
    const q = new URLSearchParams({
      title: g.name || '',
      steamAppId: g.steamAppId || g.resolvedSteamAppId || '',
      gameDir: g.dir || ''
    });
    const [r] = await Promise.all([
      api(`/api/games/dlcs?${q.toString()}`),
      syncPolicy().catch(() => notify('Cannot read Steam preferences. Requests paused. Check DLC dashboard → Settings.', true)),
      loadParadoxMatchForGame(g)
    ]);
    if (r?.ok) dlcData.value = r;
    else notify(r?.message || 'Could not load official store DLCs.', true);
  } finally {
    dlcLoading.value = false;
  }
}

watch(dossierTab, t => {
  if (t === 'mods' && game.value && !dlcData.value && !dlcLoading.value) {
    loadStoreDlcs();
  }
});

const showAmdAdrenalin = computed(() =>
  String(store.dash?.gpu?.name || '').toLowerCase().includes('amd') ||
  String(store.dash?.gpu?.name || '').toLowerCase().includes('radeon') ||
  store.dash?.profile?.isAmdGpu === true
);

const adrenalinGuide = computed(() => {
  const g = game.value;
  if (!g) return null;
  const name = String(g.name || '').toLowerCase();
  const eng = String(g.engine || '').toLowerCase();
  const genres = (g.genres || []).join(' ').toLowerCase();
  const isEsports = !!g.isEsports480 || /counter-strike|cs2|ultrakill|dusk|valorant|doom eternal|severed|apex/.test(name);
  const isRetro = !!g.shelfCrtArcade || /hollow knight|celeste|baba|retro|arcade|pixel|cuphead|shovel knight/.test(name);
  const isSoftTaa = !!g.hasOptiScaler || /unreal|redengine|cyb|rdr2|red dead|wukong|lies of p|alan wake|stalker|horizon/.test(`${name} ${eng}`);
  const isClassic = /source|creation|dx9|direct3d 9|dx11|skyrim|fallout|dark souls remastered|portal/.test(`${name} ${eng}`);

  if (isEsports) {
    return {
      archetype: 'Competitive / 480Hz Esports',
      chips: ['Anti-Lag: ON', 'AFMF: OFF', 'RIS: OFF', 'Chill: OFF', '1080p 480Hz + RTSS 460'],
      note: 'Lowest input lag & motion persistence. Skip driver overrides other than Anti-Lag 1.'
    };
  }
  if (isRetro) {
    return {
      archetype: '60 FPS Retro / CRT / Precision',
      chips: ['Anti-Lag: ON', 'FreeSync: ON', 'AFMF: OFF', 'Boost: OFF'],
      note: 'Keep frame pacing locked at 60 FPS; optionally pair with 480Hz CRT Beam (ShaderBeam).'
    };
  }
  if (isSoftTaa) {
    return {
      archetype: 'Soft TAA / Upscaled AAA',
      chips: ['Anti-Lag: ON', 'AFMF: OFF', 'RIS: 15–25% (only if CAS OFF)', 'Chill: OFF'],
      note: g.hasOptiScaler
        ? 'OptiScaler detected — keep Adrenalin RIS OFF to avoid double-sharpening over CAS/RCAS.'
        : 'Enable RIS 15–25% only if TAA looks soft; keep RSR & Boost OFF.'
    };
  }
  if (isClassic) {
    return {
      archetype: 'Classic DX9 / DX11 Engine',
      chips: ['Anti-Lag: ON', 'AFMF: OFF', 'V-Sync: App (or Always On if tearing)'],
      note: 'If V-Sync stutters in-game, prefer Special K / DXVK / RTSS over forcing driver AA/AF.'
    };
  }
  return {
    archetype: 'Global Gaming Baseline (No Override Needed)',
    chips: ['Anti-Lag: ON', 'FreeSync: ON', 'AFMF: OFF', 'RSR: OFF', 'Chill: OFF', 'Boost: OFF'],
    note: `Let Ultimate Control Center handle RTSS VRR caps (${cap240.value}/${cap480.value}/${cap120.value}), Display Hz, HDR & GPU OC/Quiet (${genres ? genres : 'standard'}).`
  };
});

async function openAmdAdrenalin() {
  const r = await api('/api/perf/launch-tool', { id: 'adrenalin' });
  notify(r?.message || 'Opening AMD Adrenalin…', !r?.ok);
}

watch(game, g => {
  if (g) {
    cap240.value = g.fpsCap4K240 ?? 230;
    cap480.value = g.fpsCapFHD480 ?? 460;
    cap120.value = g.fpsCapTV120 ?? 116;
    rtssHookEnabled.value = typeof g.rtssHookEnabled === 'boolean' ? g.rtssHookEnabled : null;
    achData.value = null;
    achFilter.value = 'all';
    dlcData.value = null;
    dealData.value = null;
    dlcFilter.value = 'all';
    selectedFreeDlcIds.value = [];
    paradoxGameMatch.value = null;
    gameDllReport.value = null;
    loadGameHydraExtras(g);
    if (dossierTab.value === 'mods') loadStoreDlcs();
    loadAchievements(g, false);
    loadJournal(g);
    engineResult.value = null;
    benchCompare.value = null;
    loadGameQol(g);
    loadUpscalerState(g);
    loadBenchCompare(g);
    loadGameLanguage(g);
    loadWave4GameHardware(g);
    api('/api/system-control/overview').then(ov => {
      if (ov?.calibrationPills?.rtssVrr?.summary) {
        activeDisplayRtssSummary.value = ov.calibrationPills.rtssVrr.summary;
      }
    }).catch(() => {});
  }
}, { immediate: true });

async function gameAct(action, extra = {}) {
  if (!game.value) return;
  notify(`Running ${action} on ${game.value.name}...`);
  const r = await api('/api/games/action', { action, ...game.value, ...extra });
  notify(r.message, !r.ok);
  if (!['launch', 'launchPlaynite', 'launchCrt480', 'launchVulkan', 'openFolder', 'openUrl'].includes(action)) {
    await loadGames(true);
  }
}

async function steamVerify(appId) {
  const r = await api('/api/hydra/action', { action: 'steamUri', cmd: 'validate', appId });
  notify(r.message, !r.ok);
}

function jumpHydra(title) {
  store.gameStudioId = null;
  jumpToHydraDownload(title);
}

function autoPlayFromModal() {
  const g = game.value;
  if (!g) return;
  store.gameStudioId = null;
  quickAutoTuneAndLaunch('game', g);
}

function installFromModal() {
  const g = game.value;
  if (!g) return;
  store.gameStudioId = null;
  installOwnedGame(g);
}

async function launchOnTarget(displayMode, audioMode, launchAction) {
  const g = game.value;
  if (!g) return;
  store.gameStudioId = null;
  notify(`Switching to ${displayMode} (${audioMode}) & launching ${g.name}...`);
  const r = await api('/api/coop/session', {
    displayMode,
    audioMode,
    launchAction,
    gameId: g.id,
    modId: g.coopModId || null
  });
  notify(r.message, !r.ok);
}

async function toggleGameCoopMod() {
  const g = game.value;
  if (!g || !g.coopModId) return;
  const r = await api('/api/coop/mod-toggle', { modId: g.coopModId, enabled: !g.coopModEnabled });
  notify(r.message, !r.ok);
  await loadGames(true);
}

const mediaBridgeBusy = ref(false);
async function openDossierMediaBridge(kind) {
  const g = game.value;
  if (!g || mediaBridgeBusy.value) return;
  mediaBridgeBusy.value = true;
  try {
    const r = await api('/api/ecosystem/media/resolve', { title: g.name || '', kind });
    if (!r?.ok) { notify(r?.message || 'Could not resolve media.', true); return; }
    if (kind === 'trailer' && r.watchUrl) {
      openExternalUrl(r.watchUrl);
      notify(r.message || `Opening 4K trailer for ${g.name}`);
    } else if (kind === 'ost') {
      if (r.hasLocalOst) {
        notify(r.message);
        store.gameStudioId = null;
        switchTab('tab-music');
      } else {
        const url = r.youTubeMusicUrl || r.qobuzUrl;
        if (url) openExternalUrl(url);
        notify(r.message);
      }
    }
  } finally { mediaBridgeBusy.value = false; }
}
</script>

<template>
  <div v-if="game" class="modal-backdrop" @click.self="store.gameStudioId = null">
    <div class="modal-box wide">
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
        <h2 style="font-size:17px;font-weight:800;">{{ game.name }} — {{ game.matchPct || 85 }}% Match • Complete Auto-Tune &amp; Mod Studio</h2>
        <button class="btn btn-sm btn-rose" @click="store.gameStudioId = null" title="Close"><BreezeIcon name="x" :size="14" /></button>
      </div>

      <div style="display:flex;gap:16px;margin-bottom:14px;align-items:flex-start;flex-wrap:wrap;">
        <img
          :src="gameCoverUrl(game)"
          @error="$event.target.src = fallbackGameSvgUrl(game.name, game.source)"
          style="width:122px;aspect-ratio:2/3;object-fit:cover;border-radius:10px;border:1px solid var(--border-glow);"
        />
        <div style="font-size:12.5px;color:var(--text-muted);line-height:1.65;flex:1;min-width:260px;">
          <div style="display:flex;gap:6px;flex-wrap:wrap;align-items:center;margin-bottom:6px;">
            <span class="score-pill score-match">{{ game.matchPct || 85 }}% Match</span>
            <MetacriticBadge :score="game.metacriticScore" :url="game.metacriticUrl" />
            <button v-if="!game.metacriticScore" class="btn btn-sm btn-gold" style="padding:1px 7px;font-size:10.5px;" @click="refreshItemMetacritic('game', game.id, game.name)">
              <BreezeIcon name="refresh" :size="11" /> Fetch Metacritic
            </button>
            <button class="btn btn-sm btn-emerald" style="padding:1px 7px;font-size:10.5px;" :disabled="enrichGameBusy" @click="refreshGameRatingsAndTags" title="Refresh ESRB/PEGI/USK, Content Descriptors, Steam Tags, Deck Status & PCGamingWiki specs">
              {{ enrichGameBusy ? 'Refreshing...' : '↻ Ratings, Tags & PCGW' }}
            </button>
            <button class="btn btn-sm btn-purple" style="padding:1px 7px;font-size:10.5px;" :disabled="mediaBridgeBusy" @click="openDossierMediaBridge('ost')" title="Find Local FLAC OST first, or open YouTube Music / Qobuz OST fallback">
              ♪ Auto-OST
            </button>
            <button class="btn btn-sm btn-cyan" style="padding:1px 7px;font-size:10.5px;" :disabled="mediaBridgeBusy" @click="openDossierMediaBridge('trailer')" title="Open 4K Official Trailer (supports optional YouTube Premium browser cookies)">
              ▶ 4K Trailer
            </button>
            <span v-if="game.scorePct > 0" class="score-pill score-steam">{{ game.scorePct }}% ({{ (game.voteCount || 0).toLocaleString() }} reviews)</span>
            <span :class="game.isInstalled === false ? 'badge badge-purple' : 'badge badge-emerald'">
              {{ game.isInstalled === false ? `Owned on ${game.source} (Not Installed)` : `Installed (${game.source})` }}
            </span>
            <span class="badge badge-gold">{{ game.hdrStatus }}</span>
            <span v-if="game.sizeGb > 0" class="badge badge-amber">{{ game.sizeGb }} GB</span>
            <span v-if="game.esrb" class="badge badge-amber">ESRB {{ game.esrb }}</span>
            <span v-if="game.pegi" class="badge badge-amber">PEGI {{ game.pegi }}</span>
            <span v-if="game.usk" class="badge badge-copper">USK {{ game.usk }}</span>
            <span v-if="game.deckStatus === 3" class="badge badge-teal">Deck Verified</span>
            <span v-else-if="game.deckStatus === 2" class="badge badge-sky">Deck Playable</span>
            <span v-if="game.pcgwEngine && game.pcgwEngine !== 'Unknown'" class="badge badge-copper">{{ game.pcgwEngine }}</span>
            <span v-if="game.pcgwHdr && /true|native|yes/i.test(game.pcgwHdr)" class="badge badge-gold">PCGW HDR</span>
            <span v-if="game.pcgwUltrawide && /true|native|yes/i.test(game.pcgwUltrawide)" class="badge badge-sky">Ultrawide</span>
            <span v-for="gn in (game.genres || [])" :key="gn" class="badge badge-cyan">{{ gn }}</span>
          </div>
          <div v-if="(game.esrbDescriptors || []).length || (game.pegiDescriptors || []).length" style="font-size:11.5px;color:var(--text-amber);margin-bottom:5px;">
            <strong>Content Descriptors:</strong> {{ [...new Set([...(game.esrbDescriptors || []), ...(game.pegiDescriptors || [])])].slice(0, 8).join(' • ') }}
          </div>
          <div v-if="(game.tags || []).length" style="display:flex;gap:4px;flex-wrap:wrap;margin-bottom:6px;">
            <span v-for="tg in game.tags.slice(0, 12)" :key="tg" class="badge badge-violet" style="font-size:10px;">{{ tg }}</span>
          </div>
          <div v-if="game.isInstalled !== false"><strong style="color: var(--text-main);">Path:</strong> {{ game.dir }} ({{ game.exeName }} • {{ game.bitness }}-bit{{ game.engine && String(game.engine).toLowerCase() !== 'unknown' ? ' ' + game.engine : '' }})</div>
          <div v-else><strong style="color: var(--text-main);">Store Account:</strong> Owned in your {{ game.source }} library{{ game.developer ? ` • Developer: ${game.developer}` : '' }}</div>
          <div>
            <strong style="color: var(--text-main);">Ludusavi Save Safety:</strong>
            <span v-if="game.ludusaviBackedUp" style="color:var(--emerald);"> Backed Up in Ludusavi Save Vault ✓</span>
            <span v-else-if="game.hasInFolderSaves" style="color:var(--gold);"> Has In-Folder Saves — Backup Before Uninstalling</span>
            <span v-else> Standard AppData/Cloud Saves</span>
          </div>
          <div class="explain-box" style="margin-top:6px;">
            <strong class="rec">Transparent Match Breakdown:</strong> {{ (game.matchReasons || []).join(' • ') || 'Installed in your library' }}
          </div>
        </div>
      </div>

      <!-- Auto-Optimal Hardware Recipe OR Cloud Install Banner -->
      <div v-if="game.isInstalled !== false" class="card accent-cyan" style="margin-bottom:12px;padding:11px 14px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
        <div>
          <div style="font-weight:700;font-size:13.5px;color: var(--text-main);">Game session</div>
          <div style="font-size:11.5px;color:var(--text-muted);">Play uses your Experience settings. Review extra system changes separately in Inspect Recipe.</div>
        </div>
        <div class="btn-row">
          <button class="btn btn-cyan" @click="autoPlayFromModal">Play</button>
          <button class="btn btn-pink" @click="openWatchOrPlayTogether('game', game)"><BreezeIcon name="users" :size="13" /> Play Together</button>
          <button class="btn btn-emerald" @click="openAutoTuneModal('game', game)">Inspect Recipe</button>
          <button class="btn btn-sm btn-cyan" @click="gameAct('openFolder')">Folder</button>
        </div>
      </div>
      <div v-else class="card accent-purple" style="margin-bottom:12px;padding:11px 14px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
        <div>
          <div style="font-weight:700;font-size:13.5px;color: var(--text-main);">Ready to Download &amp; Auto-Optimize ({{ game.source }} Owned Title)</div>
          <div style="font-size:11.5px;color:var(--text-muted);">Install natively via {{ game.source }} in 1 click, grab a direct repack via Hydra (24 sources), or pre-save your optimal hardware recipe now!</div>
        </div>
        <div class="btn-row">
          <button class="btn btn-emerald" @click="installFromModal">1-Click Install ({{ game.source }})</button>
          <button class="btn btn-cyan" @click="jumpHydra(game.name)">Hydra Fast Download</button>
          <button class="btn btn-pink" @click="openWatchOrPlayTogether('game', game)"><BreezeIcon name="users" :size="13" /> Play Together</button>
          <button class="btn btn-emerald" @click="openAutoTuneModal('game', game)">Pre-Configure Recipe</button>
        </div>
      </div>

      <!-- CLEAN 4-TAB GAME DOSSIER BAR -->
      <div class="btn-row" style="margin-bottom:14px;padding-bottom:10px;border-bottom:1px solid var(--border);flex-wrap:wrap;gap:6px;">
        <button class="btn btn-sm btn-emerald" :class="dossierTab === 'overview' ? 'tab-active' : 'tab-idle'" @click="dossierTab = 'overview'">
          <BreezeIcon name="play" :size="12" /> 1. Play &amp; Overview
        </button>
        <button class="btn btn-sm btn-cyan" :class="dossierTab === 'graphics' ? 'tab-active' : 'tab-idle'" @click="dossierTab = 'graphics'">
          <BreezeIcon name="sliders" :size="12" /> 2. Graphics, HDR &amp; FPS
        </button>
        <button class="btn btn-sm btn-lime" :class="dossierTab === 'mods' ? 'tab-active' : 'tab-idle'" @click="dossierTab = 'mods'">
          <BreezeIcon name="layers" :size="12" /> 3. Mods, Workshop, DLC &amp; Verify
        </button>
        <button class="btn btn-sm btn-cyan" :class="dossierTab === 'input' ? 'tab-active' : 'tab-idle'" @click="dossierTab = 'input'">
          <BreezeIcon name="gamepad" :size="12" /> 4. Controller, Notes, Saves &amp; Move
        </button>
      </div>

      <!-- ================= TAB 1: PLAY & OVERVIEW ================= -->
      <div v-if="dossierTab === 'overview'">

      <!-- Cloud Co-Op Mod Callout for Uninstalled Games -->
      <div v-if="game.isInstalled === false && game.hasCloudCoopMod" class="card accent-cyan" style="margin-bottom:12px;padding:10px 14px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
          <div>
            <strong style="color:var(--text-cyan);">Single-Instance Co-Op Mod Ready Once Downloaded: {{ game.cloudCoopModName }} ({{ game.cloudCoopModPlayers }})</strong>
            <div style="font-size:11.5px;color:var(--text-muted);margin-top:2px;">{{ game.cloudCoopModSummary }}</div>
          </div>
          <button v-if="game.cloudCoopModUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(game.cloudCoopModUrl)">View Mod Page</button>
        </div>
      </div>

      <!-- Backlog Completion (Full 8 Playnite Statuses) & Taste-Learning Bar -->
      <div class="card" style="margin-bottom:12px;padding:11px 14px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
          <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
            <strong style="font-size:12px;color:var(--text-muted);">Status:</strong>
            <button class="btn btn-sm btn-purple" :class="(!game.completionStatus || game.completionStatus === 'unstarted') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, 'unstarted', null, game.genres || [])">Not Played</button>
            <button class="btn btn-sm btn-indigo" :class="(game.completionStatus === 'plan_to_play') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, 'plan_to_play', null, game.genres || [])">Plan to Play</button>
            <button class="btn btn-sm btn-cyan" :class="(game.completionStatus === 'in_progress') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, 'in_progress', null, game.genres || [])">Playing</button>
            <button class="btn btn-sm btn-teal" :class="(game.completionStatus === 'played') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, 'played', null, game.genres || [])">Played</button>
            <button class="btn btn-sm btn-emerald" :class="(game.completionStatus === 'finished') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, 'finished', null, game.genres || [])">✓ Beaten</button>
            <button class="btn btn-sm btn-gold" :class="(game.completionStatus === 'mastered') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, 'mastered', null, game.genres || [])">★ 100% Completed</button>
            <button class="btn btn-sm btn-amber" :class="(game.completionStatus === 'on_hold') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, 'on_hold', null, game.genres || [])">On Hold</button>
            <button class="btn btn-sm btn-rose" :class="(game.completionStatus === 'abandoned') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, 'abandoned', null, game.genres || [])">Abandoned</button>
          </div>
          <div class="btn-row">
            <strong style="font-size:12px;color:var(--text-muted);">Train Taste Engine:</strong>
            <button class="btn btn-sm btn-pink" :class="(game.userRating === 'love') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, null, 'love', game.genres || [])">Love (+6)</button>
            <button class="btn btn-sm btn-emerald" :class="(game.userRating === 'like') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, null, 'like', game.genres || [])">Like (+3)</button>
            <button class="btn btn-sm btn-amber" :class="(game.userRating === 'dislike') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('game', game.id, null, 'dislike', game.genres || [])">Not For Us (-6)</button>
            <button class="btn btn-sm btn-teal" @click="openCollectionPicker('game', { itemId: game.id, title: game.name, subtitle: game.source || 'PC', coverUrl: gameCoverUrl(game), source: 'game' })">
              <BreezeIcon name="tag" :size="12" /> + Collection / Label
            </button>
          </div>
          <div v-if="getItemLabels('game', game.id).length" style="display:flex;gap:5px;flex-wrap:wrap;margin-top:6px;">
            <span v-for="lbl in getItemLabels('game', game.id)" :key="lbl" class="badge badge-teal">{{ lbl }}</span>
          </div>
        </div>
      </div>

      <!-- Game Audio & Text Language Controls -->
      <div v-if="game.isInstalled !== false" class="card accent-teal" style="margin-bottom:12px;padding:10px 14px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
          <div style="min-width:200px;flex:1;">
            <strong style="font-size:12.5px;color:var(--text-main);">Game Audio &amp; Text Language</strong>
            <div style="font-size:11.2px;color:var(--text-muted);margin-top:2px;">
              {{ gameLangState.loading ? 'Checking store manifest...' : (gameLangState.message || 'Set language inside launcher or in-game Options.') }}
            </div>
          </div>
          <div v-if="gameLangState.supported" class="btn-row" style="flex-wrap:wrap;">
            <select class="select" v-model="gameLangState.language" style="padding:4px 8px;font-size:12px;">
              <option v-for="l in gameLangState.languages" :key="l.code" :value="l.code">{{ l.label }}</option>
            </select>
            <button class="btn btn-sm btn-emerald" :disabled="gameLangState.busy" @click="applyGameLanguage">
              {{ gameLangState.busy ? 'Applying...' : 'Apply Language' }}
            </button>
            <button v-if="gameLangState.steamUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(gameLangState.steamUrl)">
              Open in Steam
            </button>
          </div>
        </div>
      </div>

      <template v-if="game.isInstalled !== false">
        <!-- Solo vs. Co-Op Mode Switcher (Shown for every game with Single-Instance Co-Op Mod or Nucleus Handler!) -->
        <div v-if="game.hasSingleInstanceCoopMod || game.nucleusHandler" class="card accent-purple" style="margin-bottom:12px;">
          <div class="card-title">
            <span>Solo vs. Co-Op Launch Modes (All Installed Options)</span>
            <span v-if="game.hasSingleInstanceCoopMod" class="badge" :class="game.coopModEnabled ? 'badge-emerald' : 'badge-gold'">
              {{ game.coopModName }}: {{ game.coopModEnabled ? 'ON' : 'OFF (Pure Solo)' }}
            </span>
          </div>
          <div v-if="game.coopModHowToJoin" style="font-size:11.5px;color:var(--text-cyan);margin-bottom:8px;">
            How to join: {{ game.coopModHowToJoin }}
          </div>
          <div class="btn-row" style="margin-bottom:6px;">
            <button v-if="game.hasSingleInstanceCoopMod" class="btn btn-emerald" :title="game.coopModCoopDesc" @click="launchOnTarget('KeepCurrent', 'KeepCurrent', 'launchCoopSingle')">
              Play Local Co-Op (1-Process Mod)
            </button>
            <button class="btn btn-cyan" :title="game.coopModSoloDesc || 'Launch 100% pure vanilla singleplayer!'" @click="launchOnTarget('KeepCurrent', 'KeepCurrent', 'launchSolo')">
              Play Pure Solo (Vanilla)
            </button>
            <button v-if="game.hasSingleInstanceCoopMod && !['dark-souls-remastered', 'left-4-dead-2'].includes(game.coopModId)" class="btn btn-sm btn-lime" @click="toggleGameCoopMod">
              {{ game.coopModEnabled ? 'Switch Mod OFF (Solo)' : 'Switch Mod ON (Co-Op)' }}
            </button>
          </div>
          <div v-if="game.coopModSoloDesc || game.coopModCoopDesc" style="font-size:11px;color:var(--text-muted);line-height:1.45;">
            <div v-if="game.coopModSoloDesc"><strong>Pure Solo:</strong> {{ game.coopModSoloDesc }}</div>
            <div v-if="game.coopModCoopDesc"><strong>Co-Op Mod:</strong> {{ game.coopModCoopDesc }}</div>
          </div>
        </div>

        <!-- Direct Launch Modes & Universal Multi-Monitor / Split-Screen Targets -->
        <div class="card" style="margin-bottom:12px;">
          <div class="card-title"><span>Direct Launch, Screen Picker (Desk / TV / Both) &amp; Split-Screen</span></div>
          <div class="btn-row" style="margin-bottom:8px;">
            <button class="btn btn-cyan" @click="gameAct('launch'); store.gameStudioId = null"><BreezeIcon name="play" :size="13" /> Direct Modded Play</button>
            <button v-if="game.playniteId" class="btn btn-emerald" @click="gameAct('launchPlaynite'); store.gameStudioId = null"><BreezeIcon name="play" :size="13" /> Play via Store / Launcher Hook</button>
            <button class="btn btn-purple" @click="gameAct('launchCrt480'); store.gameStudioId = null"><BreezeIcon name="tv" :size="13" /> 480Hz CRT ShaderBeam</button>
            <button class="btn btn-copper" @click="gameAct('launchVulkan'); store.gameStudioId = null"><BreezeIcon name="zap" :size="13" /> Vulkan Mode</button>
            <button v-if="game.steamAppId" class="btn btn-emerald" @click="steamVerify(game.steamAppId)">Verify Steam Files</button>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-cyan" title="Switch Desk display to native high-res target & launch" @click="launchOnTarget('Desk32_240', 'KeepCurrent', 'launchGame')"><BreezeIcon name="monitor" :size="13" /> {{ store.dash?.profile?.deskDisplayLabel || 'Desk Display' }}</button>
            <button class="btn btn-sm btn-purple" title="Switch Desk display to high-refresh esports mode & launch" @click="launchOnTarget('Desk32_480', 'KeepCurrent', 'launchGame')"><BreezeIcon name="crosshair" :size="13" /> {{ store.dash?.profile?.isOwnerRig !== false ? '1080p 480Hz' : 'Esports Mode' }}</button>
            <button class="btn btn-sm btn-gold" @click="launchOnTarget('Tv48', 'KeepCurrent', 'launchGame')"><BreezeIcon name="tv" :size="13" /> Play on {{ store.dash?.profile?.tvDisplayLabel || 'TV' }}</button>
            <button class="btn btn-sm btn-emerald" @click="launchOnTarget('Desk32', 'DualHeadphonesSplit', 'launchNucleus')"><BreezeIcon name="users" :size="13" /> Desk Split-Screen</button>
            <button class="btn btn-sm btn-purple" @click="launchOnTarget('Tv48', 'DualHeadphonesSplit', 'launchNucleus')"><BreezeIcon name="users" :size="13" /> TV Split-Screen</button>
            <button class="btn btn-sm btn-purple" @click="launchOnTarget('BothExtend', 'DualHeadphonesSplit', 'launchNucleus')"><BreezeIcon name="users" :size="13" /> Both Screens</button>
          </div>
        </div>
      </template>
      </div>

      <!-- ================= TAB 2: GRAPHICS, HDR & FPS ================= -->
      <div v-if="dossierTab === 'graphics'">
      <template v-if="game.isInstalled !== false">
        <!-- HDR & FSR4/DXVK Mod Patchers -->
        <div class="grid-2" style="margin-bottom:12px;">
          <div class="card">
            <div class="card-title"><span>Offline 16-Bit HDR Injection</span></div>
            <div class="btn-row">
              <button v-if="game.hasRenoOrLuma" class="btn btn-rose" @click="gameAct('removeHdr')">Remove RenoDX / Luma HDR</button>
              <button v-else-if="game.hasSpecialK" class="btn btn-rose" @click="gameAct('removeSpecialK')">Remove Special K HDR</button>
              <template v-else>
                <button class="btn btn-sm btn-gold" @click="gameAct('installRenoDx', { kind: game.bitness === 32 ? 'unity32' : 'unity64' })">+ RenoDX Unity</button>
                <button class="btn btn-sm btn-gold" @click="gameAct('installRenoDx', { kind: 'ue_ext' })">+ RenoDX UE</button>
                <button class="btn btn-sm btn-gold" @click="gameAct('installSpecialK')">+ Special K HDR</button>
              </template>
            </div>
          </div>

          <div class="card">
            <div class="card-title">
              <span>FSR 4 (Zero FG), DXVK &amp; 480Hz</span>
              <button class="btn btn-sm btn-cyan" style="padding:2px 8px;font-size:10.5px;" @click="advOptiOpen = !advOptiOpen">
                {{ advOptiOpen ? '▾ Hide Advanced OptiScaler' : '▸ Advanced OptiScaler Studio' }}
              </button>
            </div>
            <div class="btn-row">
              <button v-if="game.hasOptiScaler" class="btn btn-sm btn-rose" @click="gameAct('removeOptiScaler')">Remove FSR 4</button>
              <button v-else class="btn btn-sm btn-lime" @click="gameAct('installOptiScaler')">+ OptiScaler FSR 4</button>
              <button v-if="game.hasDxvk" class="btn btn-sm btn-rose" @click="gameAct('removeDxvk')">Remove DXVK</button>
              <button v-else class="btn btn-sm btn-lime" @click="gameAct('installDxvk')">+ DXVK 3.2</button>
              <button class="btn btn-sm btn-emerald" :class="(game.isEsports480) ? 'tab-active' : 'tab-idle'" @click="gameAct('toggleEsports480', { enable: !game.isEsports480 })">
                480Hz: {{ game.isEsports480 ? 'ON' : 'OFF' }}
              </button>
            </div>
            <div v-if="advOptiOpen" style="margin-top:10px;padding:9px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);">
              <div style="font-size:11.5px;font-weight:700;color:var(--text-cyan);margin-bottom:7px;">Advanced OptiScaler Studio (Proxy DLL • Ratio • CAS Sharpness • Input API • RTX Spoof)</div>
              <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(130px,1fr));gap:8px;margin-bottom:8px;">
                <label style="font-size:11px;color:var(--text-muted);display:flex;flex-direction:column;gap:3px;">
                  <span>Proxy DLL</span>
                  <select v-model="advOptiForm.proxyDll" class="select" style="font-size:11.5px;padding:3px 6px;">
                    <option value="dxgi.dll">dxgi.dll</option>
                    <option value="winmm.dll">winmm.dll</option>
                    <option value="version.dll">version.dll</option>
                    <option value="d3d12.dll">d3d12.dll</option>
                  </select>
                </label>
                <label style="font-size:11px;color:var(--text-muted);display:flex;flex-direction:column;gap:3px;">
                  <span>Quality Ratio</span>
                  <select v-model="advOptiForm.qualityRatio" class="select" style="font-size:11.5px;padding:3px 6px;">
                    <option value="Auto">Auto</option>
                    <option value="1.3x">1.3x (Ultra Quality)</option>
                    <option value="1.5x">1.5x (Quality)</option>
                    <option value="1.7x">1.7x (Balanced)</option>
                    <option value="2.0x">2.0x (Performance)</option>
                  </select>
                </label>
                <label style="font-size:11px;color:var(--text-muted);display:flex;flex-direction:column;gap:3px;">
                  <span>Input API</span>
                  <select v-model="advOptiForm.inputApi" class="select" style="font-size:11.5px;padding:3px 6px;">
                    <option value="Auto">Auto</option>
                    <option value="DLSS">DLSS</option>
                    <option value="FSR">FSR</option>
                    <option value="XeSS">XeSS</option>
                  </select>
                </label>
                <label style="font-size:11px;color:var(--text-muted);display:flex;flex-direction:column;gap:3px;">
                  <span>Sharpness ({{ Number(advOptiForm.sharpness).toFixed(2) }})</span>
                  <input v-model.number="advOptiForm.sharpness" type="range" min="0" max="1" step="0.05" style="width:100%;margin-top:4px;" />
                </label>
              </div>
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
                <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:6px;cursor:pointer;">
                  <input v-model="advOptiForm.dxgiSpoof" type="checkbox" />
                  <span>DXGI RTX Spoof (unlocks DLSS inputs on AMD/Intel GPUs)</span>
                </label>
                <button class="btn btn-sm btn-emerald" :disabled="advOptiBusy" @click="applyAdvancedOptiScaler">
                  {{ advOptiBusy ? 'Applying…' : 'Apply OptiScaler Studio' }}
                </button>
              </div>
            </div>
          </div>
        </div>

        <!-- Per-Display RTSS Caps -->
        <div class="card" style="margin-bottom:12px;">
          <div class="card-title" style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
            <span>RTSS display templates · <code>0</code> means uncapped</span>
            <span v-if="activeDisplayRtssSummary" class="badge badge-cyan" style="font-weight:500;">{{ activeDisplayRtssSummary }}</span>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;margin-bottom:8px;">
            <p style="flex-basis:100%;margin:0;">These presets are used by display sync when you enable it. Save changes only the template. For temporary limits on any display, use Experience → Pace with RTSS.</p>
            <p v-if="!uniqueCap" class="badge badge-amber">Shared or unavailable executable name. No RTSS profile edits. Use the in-game limiter.</p>
            <label style="font-size:12px;">Primary / 240Hz: <input type="number" min="0" max="1000" class="input" v-model.number="cap240" style="width:74px;" /></label>
            <label style="font-size:12px;">High-Hz / 480Hz: <input type="number" min="0" max="1000" class="input" v-model.number="cap480" style="width:74px;" /></label>
            <label style="font-size:12px;">Couch TV / 120Hz: <input type="number" min="0" max="1000" class="input" v-model.number="cap120" style="width:74px;" /></label>
            <button class="btn btn-sm btn-emerald" :disabled="!uniqueCap||changingCaps" @click="editGameCap('setRtssCaps')">Review &amp; save template</button>
            <button v-if="game.rtssCanUndo" class="btn btn-sm" :disabled="!uniqueCap||changingCaps" @click="editGameCap('undoRtssCaps')">Undo template</button>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;margin-bottom:8px;">
            <span style="font-size:11.2px;color:var(--text-muted);margin-right:4px;">Fill inputs only</span>
            <button class="btn btn-sm btn-teal" @click="applyPerGameCapPreset(230, 460, 116)">Auto VRR (230 / 460 / 116)</button>
            <button class="btn btn-sm btn-amber" @click="applyPerGameCapPreset(0, 0, 116)">Uncap Monitor (0 / 0 • TV 116)</button>
            <button class="btn btn-sm btn-gold" @click="applyPerGameCapPreset(0, 0, 0)">Uncap Everywhere (0 / 0 / 0)</button>
            <button class="btn btn-sm btn-cyan" @click="applyPerGameCapPreset(120, 120, 116)">120 FPS template</button>
            <button class="btn btn-sm btn-indigo" @click="applyPerGameCapPreset(60, 60, 60)">60 FPS template</button>
          </div>
          <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;padding-top:8px;border-top:1px solid var(--border);">
            <div style="font-size:11.5px;color:var(--text-muted);">
              <span>RTSS D3D12/DXGI Hook:</span>
              <span class="badge" :class="rtssHookEnabled ? 'badge-emerald' : 'badge-amber'" style="margin-left:6px;">
                {{ rtssHookEnabled == null ? 'Unknown · check RTSS' : rtssHookEnabled ? 'Hook allowed' : 'Hook disabled' }}
              </span>
            </div>
            <button class="btn btn-sm" :class="rtssHookEnabled ? 'btn-amber' : 'btn-emerald'" :disabled="!uniqueCap||changingCaps||rtssHookEnabled==null" @click="editGameCap('setRtssHook')">
              {{ rtssHookEnabled ? 'Disable RTSS hook' : 'Enable RTSS Hook' }}
            </button>
          </div>
        </div>

        <!-- WAVE 4: ANTI-CHEAT-SAFE NVIDIA DLSS 3/4 INSPECTOR & 21:9 ULTRAWIDE FOV STUDIO -->
        <div class="grid-2" style="margin-bottom:12px;">
          <div class="card accent-emerald">
            <div class="card-title">
              <span>NVIDIA DLSS 3 / 4 Transformer Inspector</span>
              <span v-if="dlssInfo?.antiCheatProtected" class="badge badge-crimson">Anti-Cheat Shield Locked</span>
              <span v-else-if="dlssInfo?.dlssDetected" class="badge badge-emerald">Preset: {{ dlssInfo.activePreset || 'Default' }}</span>
              <span v-else class="badge badge-indigo">No nvngx_dlss.dll</span>
            </div>
            <div v-if="dlssInfo?.antiCheatProtected" style="font-size:11.5px;color:var(--text-rose);margin-bottom:8px;">
              {{ dlssInfo.antiCheatReason }}
            </div>
            <template v-else>
              <div v-if="dlssInfo?.dlls?.length" style="font-size:11.5px;margin-bottom:8px;display:flex;flex-direction:column;gap:4px;">
                <div v-for="d in dlssInfo.dlls" :key="d.relativePath" style="display:flex;justify-content:space-between;gap:6px;">
                  <span><strong>{{ d.fileName }}</strong> ({{ d.role }})</span>
                  <span class="badge badge-cyan">{{ d.generation }}</span>
                </div>
              </div>
              <div v-else style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;">
                No shipped NVIDIA DLSS DLL detected in this game folder (you can still pre-stage single-player NGX Preset K override or use OptiScaler FSR 4 above).
              </div>
              <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;">
                <select v-model="dlssPresetPick" class="select" style="flex:1;min-width:180px;font-size:11.5px;">
                  <option v-for="pr in (dlssInfo?.availablePresets || [])" :key="pr.id" :value="pr.id">{{ pr.label }}</option>
                </select>
                <select v-if="dlssInfo?.vaultDlls?.length" v-model="dlssVaultPick" class="select" style="font-size:11.5px;max-width:180px;">
                  <option value="">Keep Game DLL</option>
                  <option v-for="vd in dlssInfo.vaultDlls" :key="vd.fullPath" :value="vd.fullPath">Swap: {{ vd.generation }}</option>
                </select>
              </div>
              <div class="btn-row">
                <button class="btn btn-sm btn-emerald" :disabled="dlssBusy" @click="applyGameDlss">
                  {{ dlssBusy ? 'Applying...' : `Apply DLSS Preset ${dlssPresetPick}` }}
                </button>
                <button v-if="dlssInfo?.hasRollbackBackup" class="btn btn-sm btn-amber" :disabled="dlssBusy" @click="rollbackGameDlss">
                  Rollback Original DLSS
                </button>
              </div>
            </template>
          </div>

          <div class="card accent-cyan">
            <div class="card-title">
              <span>21:9 (3440×1440) &amp; 32:9 Ultrawide Hor+ FOV</span>
              <span v-if="uwInfo?.horPlusYfovApplied" class="badge badge-emerald">Hor+ YFOV Active</span>
              <span v-else-if="uwInfo?.detectedDisplay" class="badge badge-cyan">{{ uwInfo.detectedDisplay.label }}</span>
            </div>
            <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;">
              Eliminates zoomed-in Unreal Engine Vert- FOV cropping (<code>AspectRatio_MaintainYFOV</code>) and configures borderless ultrawide resolution with 1-click rollback.
            </div>
            <div v-if="uwInfo?.antiCheatProtected" style="font-size:11.5px;color:var(--text-rose);margin-bottom:8px;">
              {{ uwInfo.antiCheatReason }}
            </div>
            <template v-else>
              <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;">
                <select v-model="uwResPick" class="select" style="font-size:11.5px;">
                  <option value="3440x1440">21:9WQHD — 3440 × 1440</option>
                  <option value="2560x1080">21:9 WFHD — 2560 × 1080</option>
                  <option value="3840x1600">21:9 UWQHD+ — 3840 × 1600</option>
                  <option value="5120x1440">32:9 DQHD — 5120 × 1440</option>
                </select>
                <button class="btn btn-sm btn-cyan" :disabled="uwBusy" @click="applyGameUltrawide">
                  {{ uwBusy ? 'Patching...' : 'Apply Hor+ Ultrawide Fix' }}
                </button>
                <button v-if="uwInfo?.hasRollbackBackup" class="btn btn-sm btn-amber" :disabled="uwBusy" @click="rollbackGameUltrawide">
                  Rollback
                </button>
              </div>
            </template>
            <div v-if="uwInfo?.communityFix" style="font-size:11.2px;padding:6px 8px;border-radius:6px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
              <span><strong>{{ uwInfo.communityFix.toolName }}:</strong> {{ uwInfo.communityFix.note }}</span>
              <button class="btn btn-sm btn-indigo" @click="openExternalUrl(uwInfo.communityFix.url)">Open Patch</button>
            </div>
          </div>
        </div>
      </template>
      </div>

      <!-- ================= TAB 3: MODS, WORKSHOP, DLC & VERIFY ================= -->
      <div v-if="dossierTab === 'mods'">
      <!-- UNCAPPED MULTI-STORE OFFICIAL DLCs, FREE ADD-ONS, STEAMDB, DEALS & ANTI-CHEAT GUARD -->
      <div class="card accent-indigo" style="margin-bottom:12px;">
        <div class="card-title">
          <span>Official DLCs, Free Add-Ons &amp; Depots {{ dlcData ? `(Steam ${dlcData.steam?.totalDlcCount || 0} • GOG ${dlcData.gog?.totalCount || 0})` : '' }}</span>
          <div class="btn-row" style="flex-wrap:wrap;gap:4px;">
            <button v-if="game.isInstalled !== false" class="btn btn-sm btn-emerald" @click="openGameUpdatesCenter">Check Updates &amp; DRM-Free Patcher</button>
            <button v-if="game.isInstalled !== false" class="btn btn-sm btn-cyan" @click="openGameAntiCheatAudit">Anti-Cheat &amp; Signature Audit</button>
            <button v-if="game.isInstalled !== false" class="btn btn-sm btn-amber" @click="openGameDepotBloatSizes">Depot &amp; Bloat Sizes</button>
            <button class="btn btn-sm btn-gold" :disabled="dealLoading" @click="loadDealsForGame">{{ dealLoading ? 'Checking...' : '💲 Deals &amp; Hist. Low' }}</button>
            <button v-if="steamGameAppId" class="btn btn-sm btn-teal" title="Open the game in Steam. Choose Properties → DLC to select owned add-ons." @click="openExternalUrl(`steam://nav/games/details/${steamGameAppId}`)">Manage Owned in Steam</button>
            <button v-if="dlcData?.storeLinks?.steamDbAppUrl" class="btn btn-sm btn-indigo" @click="openExternalUrl(dlcData.storeLinks.steamDbAppUrl)">SteamDB</button>
            <button v-if="dlcData?.storeLinks?.steamUrl" class="btn btn-sm btn-indigo" @click="openExternalUrl(dlcData.storeLinks.steamUrl)">Steam</button>
            <button v-if="dlcData?.storeLinks?.gogUrl" class="btn btn-sm btn-indigo" @click="openExternalUrl(dlcData.storeLinks.gogUrl)">GOG</button>
            <button v-if="dlcData?.storeLinks?.epicUrl" class="btn btn-sm btn-indigo" @click="openExternalUrl(dlcData.storeLinks.epicUrl)">Epic</button>
            <button v-if="dlcData?.storeLinks?.pcgwUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(dlcData.storeLinks.pcgwUrl)">PCGW</button>
            <button class="btn btn-sm btn-indigo" :disabled="dlcLoading" @click="loadStoreDlcs">
              {{ dlcLoading ? 'Loading All DLCs...' : (dlcData ? '↻ Refresh All DLCs' : 'Load All Official DLCs') }}
            </button>
          </div>
        </div>

        <div v-if="dealData" style="margin-bottom:8px;padding:7px 10px;background:var(--surface-row);border-radius:var(--radius-sm);font-size:11.5px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
          <div>
            <span v-if="dealData.historicalLow" class="badge badge-gold" style="margin-right:6px;">Historical Low: ${{ dealData.historicalLow.priceUsd }} ({{ dealData.historicalLow.dateIso }})</span>
            <span v-else style="color:var(--text-muted);">Live Authorized Store Deals:</span>
          </div>
          <div class="btn-row">
            <button v-for="dl in (dealData.deals || []).slice(0, 4)" :key="dl.gameId" class="btn btn-sm btn-emerald" @click="openExternalUrl(dl.dealUrl)">
              {{ dl.title }} — ${{ dl.cheapestUsd }}
            </button>
          </div>
        </div>

        <div v-if="!dlcData" style="font-size:12px;color:var(--text-muted);">
          Full uncapped official DLC &amp; expansion explorer across Steam, GOG &amp; Epic — with official download requests, depot disk sizes, SteamDB deep links, and Anti-Cheat DLL Authenticode signature verification.
        </div>
        <div v-else-if="!(dlcData.steam?.items?.length) && !(dlcData.gog?.items?.length) && !(dlcData.gog?.installedLocal?.length) && !(dlcData.epic?.installedAddons?.length) && !(dlcData.epic?.catalogAddons?.length) && !(dlcData.localPacks?.length) && !((paradoxGameMatch?.ownedDlcs || paradoxGameMatch?.dlcs || []).length)" style="font-size:12px;color:var(--text-muted);">
          No DLC listings returned directly from Steam or GOG APIs — use the SteamDB, Epic, GOG, Steam, or PCGW buttons above to browse official add-ons.
        </div>
        <div v-else style="display:flex;flex-direction:column;gap:8px;">
          <div v-if="dlcData.steam?.items?.length" class="btn-row" style="gap:5px;flex-wrap:wrap;align-items:center;">
            <button class="chip" :class="{ active: dlcFilter === 'all' }" @click="dlcFilter = 'all'">All ({{ dlcData.steam.items.length }})</button>
            <button class="chip emerald" :class="{ active: dlcFilter === 'free' }" @click="dlcFilter = 'free'">Official Free ({{ dlcData.steam.items.filter(x => x.isFree).length }})</button>
            <button class="chip teal" :class="{ active: dlcFilter === 'installed' }" @click="dlcFilter = 'installed'">Depot matches ({{ dlcData.steam.items.filter(x => x.depotDetected).length }})</button>
            <button class="chip amber" :class="{ active: dlcFilter === 'sale' }" @click="dlcFilter = 'sale'">On Sale ({{ dlcData.steam.items.filter(x => x.discountPct > 0).length }})</button>
            <template v-if="dlcOptions.destination !== 'Store only' && claimableFreeSteamDlcs.length">
              <span style="margin-left:auto;display:flex;gap:4px;flex-wrap:wrap;">
                <button class="btn btn-sm btn-cyan" style="padding:2px 7px;font-size:10.5px;" @click="selectedFreeDlcIds.length === claimableFreeSteamDlcs.length ? clearFreeDlcSelection() : selectAllFreeDlcs()">
                  {{ selectedFreeDlcIds.length === claimableFreeSteamDlcs.length ? 'Clear Selection' : `Select All Free (${claimableFreeSteamDlcs.length})` }}
                </button>
                <button v-if="selectedFreeDlcIds.length" class="btn btn-sm btn-lime" style="padding:2px 8px;font-size:10.5px;" :disabled="dlcBatchBusy" @click="claimFreeDlcsBatch(selectedFreeDlcIds)">
                  {{ dlcBatchBusy ? 'Requesting…' : `Review selected (${selectedFreeDlcIds.length})` }}
                </button>
                <button class="btn btn-sm btn-emerald" style="padding:2px 8px;font-size:10.5px;" :disabled="dlcBatchBusy" @click="claimFreeDlcsBatch(claimableFreeSteamDlcs.map(x => x.appId))">
                  {{ dlcBatchBusy ? 'Requesting…' : `Review all free (${claimableFreeSteamDlcs.length})` }}
                </button>
              </span>
            </template>
          </div>
          <div style="max-height:260px;overflow-y:auto;display:flex;flex-direction:column;gap:8px;">
            <template v-if="filteredSteamDlcs.length">
              <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(255px,1fr));gap:6px;">
                <div v-for="d in filteredSteamDlcs" :key="'st-' + d.appId" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:6px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;">
                  <input
                    v-if="dlcOptions.destination !== 'Store only' && d.isFree && !d.depotDetected"
                    type="checkbox"
                    :checked="selectedFreeDlcIds.includes(String(d.appId))"
                    title="Select this official Free DLC for batch requests"
                    @change="toggleFreeDlcSelect(d.appId)"
                  />
                  <div style="min-width:0;flex:1;">
                    <div style="font-size:11.8px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="d.name">{{ d.name }}</div>
                    <div style="font-size:10.5px;color:var(--text-muted);display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
                      <span v-if="d.isFree" style="color:var(--text-emerald);font-weight:700;">FREE</span>
                      <span v-else-if="d.price">{{ d.price }}</span>
                      <span v-if="d.discountPct > 0" class="badge badge-emerald" style="font-size:9.5px;">-{{ d.discountPct }}%</span>
                      <span v-if="d.releaseDate">• {{ d.releaseDate }}</span>
                      <span v-if="d.depotDetected" style="color:var(--text-emerald);">• Depot match{{ d.depotSizeMb > 0 ? ` (${d.depotSizeMb} MB)` : '' }}</span>
                    </div>
                  </div>
                  <div class="btn-row" style="gap:3px;flex-shrink:0;">
                    <button v-if="dlcOptions.destination !== 'Store only' && d.isFree && !d.depotDetected" class="btn btn-sm btn-emerald" style="padding:2px 6px;font-size:10px;" @click="claimFreeDlcFromModal(d.appId, d.steamInstallUri, d.name)">Request free</button>
                    <button v-else class="btn btn-sm btn-indigo" style="padding:2px 6px;font-size:10px;" @click="openExternalUrl(d.storeUrl)">Store</button>
                    <button class="btn btn-sm btn-indigo" style="padding:2px 5px;font-size:10px;" title="Open on SteamDB" @click="openExternalUrl(d.steamDbUrl)">DB</button>
                  </div>
                </div>
              </div>
            </template>
            <template v-if="dlcData.gog?.installedLocal?.length">
              <div style="font-size:10.5px;font-weight:700;text-transform:uppercase;letter-spacing:0.5px;color:var(--text-emerald);">Installed Local GOG DLCs ({{ dlcData.gog.installedLocal.length }})</div>
              <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(240px,1fr));gap:6px;">
                <div v-for="lg in dlcData.gog.installedLocal" :key="'gog-loc-' + lg.id" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:6px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;">
                  <div style="min-width:0;flex:1;">
                    <div style="font-size:11.8px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="lg.name">{{ lg.name }}</div>
                    <div style="font-size:10.5px;" :style="{ color: (lg.enabled === false || lg.disabled) ? 'var(--text-amber)' : 'var(--text-emerald)' }">
                      {{ (lg.enabled === false || lg.disabled) ? '⏸ Disabled Locally' : '✓ Installed Locally' }} (GOG ID {{ lg.id }})
                    </div>
                  </div>
                  <span class="badge">Manage in Galaxy</span>
                </div>
              </div>
            </template>
            <template v-if="dlcData.gog?.items?.length">
              <div style="font-size:10.5px;font-weight:700;text-transform:uppercase;letter-spacing:0.5px;color:var(--text-indigo);">GOG Store Catalog ({{ dlcData.gog.totalCount }} matched)</div>
              <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(240px,1fr));gap:6px;">
                <div v-for="d in dlcData.gog.items" :key="'gog-' + d.id" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:6px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;">
                  <div style="min-width:0;flex:1;">
                    <div style="font-size:11.8px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="d.name">{{ d.name }}</div>
                    <div style="font-size:10.5px;color:var(--text-muted);display:flex;gap:5px;flex-wrap:wrap;">
                      <span v-if="d.price">{{ d.price }}</span>
                      <span v-if="d.releaseDate">• {{ d.releaseDate }}</span>
                      <span v-if="d.installed" style="color:var(--text-emerald);">• Installed Locally</span>
                    </div>
                  </div>
                  <button class="btn btn-sm btn-indigo" style="padding:2px 7px;font-size:10.5px;" @click="openExternalUrl(d.storeUrl)">GOG</button>
                </div>
              </div>
            </template>
            <template v-if="dlcData.epic?.installedAddons?.length">
              <div style="font-size:10.5px;font-weight:700;text-transform:uppercase;letter-spacing:0.5px;color:var(--text-cyan);">Installed Epic / Legendary Add-Ons ({{ dlcData.epic.installedAddons.length }})</div>
              <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(240px,1fr));gap:6px;">
                <div v-for="ea in dlcData.epic.installedAddons" :key="'ep-' + ea.appName" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:6px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;">
                  <div style="min-width:0;flex:1;">
                    <div style="font-size:11.8px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="ea.name || ea.appName">{{ ea.name || ea.appName }}</div>
                    <div style="font-size:10.5px;color:var(--text-emerald);">✓ Installed Locally<template v-if="ea.version"> • {{ ea.version }}</template></div>
                  </div>
                </div>
              </div>
            </template>
            <template v-if="dlcData.epic?.catalogAddons?.length">
              <div style="font-size:10.5px;font-weight:700;text-transform:uppercase;letter-spacing:0.5px;color:var(--text-indigo);">Epic / Legendary Catalog Add-Ons ({{ dlcData.epic.catalogAddons.length }})</div>
              <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(240px,1fr));gap:6px;">
                <div v-for="ec in dlcData.epic.catalogAddons" :key="'epc-' + ec.id" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:6px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;">
                  <div style="min-width:0;flex:1;">
                    <div style="font-size:11.8px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="ec.name">{{ ec.name }}</div>
                    <div style="font-size:10.5px;" :style="{ color: ec.installed ? 'var(--text-emerald)' : 'var(--text-muted)' }">{{ ec.installed ? '✓ Installed via Legendary' : 'Epic Catalog Add-On' }}</div>
                  </div>
                </div>
              </div>
            </template>
            <template v-if="(paradoxGameMatch?.ownedDlcs || paradoxGameMatch?.dlcs || []).length">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
                <div style="font-size:10.5px;font-weight:700;text-transform:uppercase;letter-spacing:0.5px;color:var(--text-teal);">
                  Owned Paradox DLC Toggle ({{ paradoxGameMatch.folderName }} • {{ (paradoxGameMatch?.ownedDlcs || paradoxGameMatch?.dlcs || []).filter(x => x.enabled).length }}/{{ (paradoxGameMatch?.ownedDlcs || paradoxGameMatch?.dlcs || []).length }} Enabled)
                </div>
                <div class="btn-row" style="gap:4px;">
                  <button class="btn btn-sm btn-emerald" style="padding:2px 7px;font-size:10px;" :disabled="paradoxBusy" @click="toggleAllGameParadoxDlcs(true)">Enable All</button>
                  <button class="btn btn-sm btn-amber" style="padding:2px 7px;font-size:10px;" :disabled="paradoxBusy" @click="toggleAllGameParadoxDlcs(false)">Disable All</button>
                </div>
              </div>
              <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:5px;">
                <label v-for="pd in (paradoxGameMatch?.ownedDlcs || paradoxGameMatch?.dlcs || [])" :key="'pdx-' + pd.relativePath" style="display:flex;align-items:center;gap:6px;padding:5px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;font-size:11.3px;cursor:pointer;">
                  <input type="checkbox" :checked="pd.enabled" :disabled="paradoxBusy" @change="toggleGameParadoxDlc(pd.relativePath, $event.target.checked)" />
                  <span style="white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="pd.name">{{ pd.name }}</span>
                </label>
              </div>
            </template>
            <template v-if="dlcData.localPacks?.length">
              <div style="font-size:10.5px;font-weight:700;text-transform:uppercase;letter-spacing:0.5px;color:var(--text-amber);">Installed Engine, EA / Frostbite, Ubisoft &amp; Paradox Local DLC Packs ({{ dlcData.localPacks.length }})</div>
              <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(240px,1fr));gap:6px;">
                <div v-for="lp in dlcData.localPacks" :key="'lp-' + lp.ecosystem + '-' + lp.id" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:6px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;">
                  <div style="min-width:0;flex:1;">
                    <div style="font-size:11.8px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="lp.name">{{ lp.name }}</div>
                    <div style="font-size:10.5px;" :style="{ color: (lp.enabled === false || lp.disabled) ? 'var(--text-amber)' : 'var(--text-emerald)' }">
                      {{ (lp.enabled === false || lp.disabled) ? '⏸ Disabled' : '✓' }} {{ lp.ecosystem }} ({{ lp.relativePath }})
                    </div>
                  </div>
                  <button v-if="lp.canToggle"
                    class="btn btn-sm"
                    :class="(lp.enabled === false || lp.disabled) ? 'btn-emerald' : 'btn-amber'"
                    style="padding:2px 7px;font-size:10px;flex-shrink:0;"
                    :disabled="!!localDlcBusyKey"
                    @click="toggleLocalDlcPack(lp, lp.ecosystem || 'Local')"
                  >{{ (lp.enabled === false || lp.disabled) ? 'Enable' : 'Disable' }}</button>
                </div>
              </div>
            </template>
          </div>
        </div>
      </div>

      <SteamParityModal :embedded="true" :target-game="game" :allowed-tabs="['workshop']" default-tab="workshop" />
      </div>

      <!-- MULTI-SOURCE ACHIEVEMENTS EXPLORER (shown in Overview Tab) -->
      <div v-if="dossierTab === 'overview'" class="card accent-gold" style="margin-bottom:12px;">
        <div class="card-title">
          <span>Achievements {{ achData && achData.total > 0 ? `(${achData.unlocked} / ${achData.total} • ${achData.pct}%)` : '' }}</span>
          <div class="btn-row">
            <span v-if="achData?.source && achData.source !== 'None'" class="badge badge-gold">{{ achData.source }}</span>
            <button class="btn btn-sm btn-cyan" :class="(achFilter === 'all') ? 'tab-active' : 'tab-idle'" @click="achFilter = 'all'">All</button>
            <button class="btn btn-sm btn-emerald" :class="(achFilter === 'unlocked') ? 'tab-active' : 'tab-idle'" @click="achFilter = 'unlocked'">Unlocked</button>
            <button class="btn btn-sm btn-purple" :class="(achFilter === 'locked') ? 'tab-active' : 'tab-idle'" @click="achFilter = 'locked'">Locked</button>
            <button class="btn btn-sm btn-cyan" @click="loadAchievements(game, true)" title="Refresh Live Data"><BreezeIcon name="refresh" :size="12" /></button>
          </div>
        </div>
        <div v-if="achLoading" style="font-size:12px;color:var(--text-muted);">Scanning Steam stats, RUNE/CODEX/Goldberg/GSE, GOG Galaxy, SOR4/Lies of P/Celeste saves &amp; Playnite achievements...</div>
        <div
          v-else-if="achData?.gogOffline?.hasGalaxyDll"
          style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;padding:8px 10px;margin-bottom:10px;border-radius:8px;border:1px solid var(--border-subtle);"
          :style="achData.gogOffline.enabled ? 'background:var(--emerald-dim);border-color:var(--emerald);' : 'background:var(--amber-dim);border-color:var(--amber);'"
        >
          <div style="font-size:11.5px;color:var(--text-main);line-height:1.35;flex:1;min-width:220px;">
            <strong :style="achData.gogOffline.enabled ? 'color:var(--text-emerald);' : 'color:var(--text-amber);'">
              {{ achData.gogOffline.enabled ? 'Offline GOG Achievements Active ✓' : 'Standalone GOG Build — Offline Achievements Not Persisted Yet' }}
            </strong>
            <div style="color:var(--text-muted);font-size:11px;margin-top:2px;">{{ achData.gogOffline.message }}</div>
          </div>
          <div class="btn-row">
            <button
              v-if="!achData.gogOffline.enabled && !achData.gogOffline.emuAvailable"
              class="btn btn-sm btn-cyan"
              :disabled="gogAchBusy"
              title="1-click download/install NemirtingasGalaxyEmu (x64 + x86) so Offline GOG Achievements work on any PC without Nucleus Co-Op"
              @click="installOfflineGogEmuNow"
            >
              {{ gogAchBusy ? 'Installing Emu…' : 'Install Offline GOG Emu' }}
            </button>
            <button
              v-else-if="!achData.gogOffline.enabled && achData.gogOffline.compatible"
              class="btn btn-sm btn-emerald"
              :disabled="gogAchBusy"
              title="Reversibly swaps Galaxy64.dll with NemirtingasGalaxyEmu (.ucc_orig backup preserved) so all achievements save locally and pop live trophies"
              @click="toggleOfflineGogAchievements(true)"
            >
              {{ gogAchBusy ? 'Enabling…' : 'Enable Offline GOG Achievements' }}
            </button>
            <button
              v-else-if="achData.gogOffline.enabled"
              class="btn btn-sm btn-amber"
              :disabled="gogAchBusy"
              title="Restore original Galaxy64.dll from .ucc_orig backup (earned achievements stay safe in AppData)"
              @click="toggleOfflineGogAchievements(false)"
            >
              {{ gogAchBusy ? 'Restoring…' : 'Restore Original Galaxy DLL' }}
            </button>
          </div>
        </div>
        <template v-if="!achLoading && achData && achData.total > 0">
          <div class="bar-track" style="height:6px;margin-bottom:10px;">
            <div class="bar-fill emerald" :style="{ width: (achData.pct || 0) + '%' }"></div>
          </div>
          <div style="max-height:230px;overflow-y:auto;display:grid;grid-template-columns:repeat(auto-fill,minmax(265px,1fr));gap:7px;padding-right:4px;">
            <div
              v-for="a in filteredAchItems"
              :key="a.apiName"
              style="display:flex;gap:8px;align-items:center;padding:6px 8px;border-radius:8px;border:1px solid var(--border-subtle);"
              :style="a.unlocked ? 'background:var(--emerald-dim);border-color:var(--emerald);' : 'background:var(--surface-row);opacity:0.72;'"
            >
              <img v-if="a.iconUrl" :src="a.iconUrl" style="width:36px;height:36px;border-radius:6px;object-fit:cover;flex-shrink:0;" @error="$event.target.style.display='none'" />
              <div v-else style="width:36px;height:36px;border-radius:6px;background:rgba(255,255,255,0.06);display:flex;align-items:center;justify-content:center;font-size:18px;flex-shrink:0;">
                {{ a.unlocked ? '✓' : '·' }}
              </div>
              <div style="min-width:0;flex:1;">
                <div style="font-size:12px;font-weight:700;color: var(--text-main);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="a.title">
                  {{ a.unlocked ? '✓ ' : '' }}{{ a.title }}
                </div>
                <div style="font-size:10.5px;color:var(--text-muted);line-height:1.3;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden;" :title="a.description">
                  {{ a.description || (a.hidden && !a.unlocked ? 'Hidden achievement' : a.apiName) }}
                </div>
                <div v-if="a.unlockDate" style="font-size:10px;color:var(--text-emerald);margin-top:2px;">Unlocked {{ a.unlockDate }}</div>
              </div>
            </div>
          </div>
        </template>
        <div v-else-if="!achLoading" style="font-size:12px;color:var(--text-muted);">
          No local Steam/Emulator achievement cache found for this title yet (launch the game once or sync Steam to populate its schema).
        </div>
      </div>

      <!-- v6.1 ADAPTIVE HARDWARE TUNE, CAPFRAMEX 1% LOWS & QOL PATCHER (shown in Graphics Tab) -->
      <div v-if="dossierTab === 'graphics' && game.isInstalled !== false" class="card accent-emerald" style="margin-bottom:12px;">
        <div class="card-title">
          <span>Adaptive Config Tuner, CapFrameX 1% Lows &amp; QoL Patcher</span>
          <div class="btn-row">
            <span v-if="qolData?.hardware" class="badge badge-cyan">
              {{ qolData.hardware.gpuTier }} • {{ qolData.hardware.vramGb }}GB • {{ qolData.hardware.activeHz }}Hz → {{ qolData.hardware.recommendedVrrCap }} cap
            </span>
            <button v-if="qolData?.hasBackup" class="btn btn-sm btn-amber" :disabled="tuneBusy" @click="revertAdaptiveTune">Undo Last Tune</button>
          </div>
        </div>
        <div v-if="qolLoading" style="font-size:12px;color:var(--text-muted);">Scanning config targets &amp; CapFrameX captures...</div>
        <template v-else-if="qolData">
          <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;">
            Recommended upscaler: <strong style="color:var(--text-cyan);">{{ qolData.hardware?.recommendedUpscaler }}</strong>
            • Textures: <strong style="color:var(--text-emerald);">{{ qolData.hardware?.textureBudget }}</strong>
            • Matched configs: <strong>{{ qolData.configTargets?.length || 0 }}</strong>
          </div>
          <div v-if="qolData.telemetry?.captures?.length" class="explain-box" style="margin:0 0 8px 0;">
            <strong class="rec">Latest CapFrameX ({{ qolData.telemetry.captures[0].file }}):</strong>
            {{ qolData.telemetry.captures[0].avgFps }} avg • {{ qolData.telemetry.captures[0].onePctLow }} 1% low • {{ qolData.telemetry.captures[0].pointOnePctLow }} 0.1% low • {{ qolData.telemetry.captures[0].stutterPct }}% stutter
            <div style="font-size:11px;color:var(--text-muted);margin-top:2px;">{{ qolData.telemetry.captures[0].actions?.[0] }}</div>
          </div>

          <div v-if="qolData.qualityModes?.length" style="margin-bottom:9px;">
            <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:5px;">
              <strong>1. Pick Preset</strong>
              <span v-if="qolData.recommendedQualityReason" style="color:var(--text-cyan);"> — ★ {{ qolData.recommendedQualityReason }}</span>
            </div>
            <div class="btn-row">
              <button
                v-for="qm in qolData.qualityModes"
                :key="qm.id"
                class="btn btn-sm"
                :class="qualityMode === qm.id ? 'btn-emerald' : (qolData.recommendedQualityMode === qm.id ? 'btn-gold' : 'btn-cyan tab-idle')"
                :title="qm.hint"
                @click="qualityMode = qm.id"
              >
                {{ qualityMode === qm.id ? '✓ ' : (qolData.recommendedQualityMode === qm.id ? '★ ' : '') }}{{ qm.label }}
              </button>
            </div>
          </div>
          <div style="display:flex;flex-wrap:wrap;gap:10px 14px;font-size:12px;margin-bottom:9px;">
            <label style="cursor:pointer;"><input type="checkbox" v-model="tuneOpts.graphicsByVram" /> Preset Graphics</label>
            <label style="cursor:pointer;"><input type="checkbox" v-model="tuneOpts.includeEnginePerf" /> Engine Perf CVars</label>
            <label style="cursor:pointer;"><input type="checkbox" v-model="tuneOpts.zeroBlur" /> Zero-Blur Pack</label>
            <label style="cursor:pointer;"><input type="checkbox" v-model="tuneOpts.syncHdrNits" /> Sync HDR Nits ({{ qolData.activePeakNits || 1200 }}n)</label>
            <label style="cursor:pointer;"><input type="checkbox" v-model="tuneOpts.rawMouse" /> Raw Mouse</label>
            <label style="cursor:pointer;"><input type="checkbox" v-model="tuneOpts.exclusiveFullscreenVsyncOff" /> Exclusive FS + VSync OFF</label>
            <label style="cursor:pointer;"><input type="checkbox" v-model="tuneOpts.skipIntros" /> Skip Intros</label>
          </div>
          <div class="btn-row" style="margin-bottom:10px;">
            <button class="btn btn-sm btn-cyan" :disabled="tuneBusy" @click="applyAdaptiveTune(true)">Preview Best Settings</button>
            <button class="btn btn-sm btn-emerald" :disabled="tuneBusy" @click="applyAdaptiveTune(false)">Apply Best Settings (1 Backup)</button>
            <button v-if="qolData.pcgwUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(qolData.pcgwUrl)">PCGamingWiki</button>
            <button class="btn btn-sm btn-purple" :disabled="pcgwBusy" @click="pullPcgwSpecs">{{ pcgwBusy ? 'Pulling...' : 'Pull PCGW Specs' }}</button>
            <button class="btn btn-sm btn-cyan" @click="openExternalUrl(searchSourceUrl('reddit'))">r/OptimizedGaming</button>
            <button class="btn btn-sm btn-cyan" @click="openExternalUrl(searchSourceUrl('pcopt'))">PC Optimized</button>
            <button class="btn btn-sm btn-copper" @click="openExternalUrl(searchSourceUrl('yt'))">DF / BenchmarKing</button>
            <button class="btn btn-sm btn-gold" @click="showImporter = !showImporter">{{ showImporter ? 'Close Importer' : 'Import Guide' }}</button>
          </div>

          <!-- v7.0 UNIFIED PROFILE BREAKDOWN (read-only table — no duplicate Apply buttons!) -->
          <div v-if="qolData.optimizedProfile" style="margin-bottom:10px;padding:10px 12px;border-radius:var(--radius);background:var(--bg-panel);border:1px solid var(--border);">
            <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:5px;">
              <div style="font-size:12.5px;font-weight:700;color: var(--text-main);">
                {{ qolData.optimizedProfile.isCustomImported ? 'Imported Guide:' : (qolData.optimizedProfile.isAutoBaseline ? 'Auto Engine Baseline:' : 'Curated DF/HUB Settings:') }}
                {{ qolData.optimizedProfile.title }}
                <span class="badge badge-gold" style="margin-left:5px;">{{ qolData.optimizedProfile.estimatedGain }}</span>
                <span class="badge" :class="qolData.optimizedProfile.isCustomImported ? 'badge-emerald' : (qolData.optimizedProfile.isAutoBaseline ? 'badge-cyan' : 'badge-purple')" style="margin-left:4px;">{{ qolData.optimizedProfile.source }}</span>
              </div>
              <div class="btn-row">
                <button class="btn btn-sm btn-cyan" :disabled="tuneBusy" @click="applyCuratedProfile(true)">Dry-Run Preview</button>
                <button class="btn btn-sm btn-emerald" :disabled="tuneBusy" @click="applyCuratedProfile(false)">1-Click Apply Curated PCGW/Optimized Profile</button>
                <button v-if="qolData.optimizedProfile.isCustomImported" class="btn btn-sm btn-rose" @click="clearImportedGuide">Remove Custom</button>
                <button class="btn btn-sm btn-cyan" @click="copyCuratedChecklist">Copy Checklist</button>
              </div>
            </div>
            <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:5px;">
              {{ qolData.optimizedProfile.summary }}
              <span v-if="qolData.optimizedProfile.upscalerTip" style="color:var(--text-cyan);"> • {{ qolData.optimizedProfile.upscalerTip }}</span>
            </div>
            <div v-if="qolData.optimizedProfile.targets" style="display:flex;flex-wrap:wrap;gap:6px;font-size:10.5px;margin-bottom:6px;">
              <span class="badge badge-cyan">{{ store.dash?.profile?.deskDisplayLabel || 'Desk High-Hz' }}: {{ qolData.optimizedProfile.targets.desk4k240 }}</span>
              <span class="badge badge-emerald">{{ store.dash?.profile?.tvDisplayLabel || 'Couch TV' }}: {{ qolData.optimizedProfile.targets.tv4k120 }}</span>
              <span class="badge badge-purple">Esports High-Hz: {{ qolData.optimizedProfile.targets.desk1080p480 }}</span>
            </div>
            <div style="display:grid;gap:3px;max-height:190px;overflow-y:auto;font-size:11px;">
              <div v-for="(s, si) in (qolData.optimizedProfile.settings || [])" :key="si" style="display:grid;grid-template-columns:165px 125px 1fr;gap:8px;padding:2px 4px;border-bottom:1px solid rgba(255,255,255,0.05);">
                <strong style="color:var(--text-main);">{{ s.name }}</strong>
                <span :style="{ color: s.isBigWin ? 'var(--text-gold)' : (s.isFree ? 'var(--text-emerald)' : 'var(--text-cyan)'), fontWeight: 700 }">{{ s.value }}</span>
                <span style="color:var(--text-muted);"><em>{{ s.impact }}</em> — {{ s.why }}</span>
              </div>
            </div>
          </div>
          <div v-if="pcgwInfo" style="margin-top:8px;font-size:11.5px;background:var(--bg-panel);padding:8px 10px;border-radius:var(--radius-sm);border:1px solid var(--border);">
            <template v-if="pcgwInfo.ok">
              <div style="font-weight:700;color:var(--text-purple);margin-bottom:3px;">
                {{ pcgwInfo.title }} • Engine: <span style="color: var(--text-main);">{{ pcgwInfo.engine }}</span> • API: <span style="color:var(--text-cyan);">{{ pcgwInfo.apis }}</span>
              </div>
              <div style="display:flex;flex-wrap:wrap;gap:6px;margin-bottom:4px;font-size:10.5px;">
                <span class="badge badge-gold">HDR: {{ pcgwInfo.hdr }}</span>
                <span class="badge badge-emerald">Ultrawide: {{ pcgwInfo.ultrawide }}</span>
                <span class="badge badge-gold">High FPS: {{ pcgwInfo.highFps }}</span>
                <span class="badge badge-purple">FOV: {{ pcgwInfo.fov }}</span>
              </div>
              <div v-if="pcgwInfo.configPaths?.length" style="color:var(--text-muted);font-family:Consolas,monospace;font-size:10.5px;">
                Configs: {{ pcgwInfo.configPaths.join('  |  ') }}
              </div>
            </template>
            <div v-else style="color:var(--text-rose);">{{ pcgwInfo.message }}</div>
          </div>
          <div v-if="showImporter" style="margin-top:8px;padding:9px 10px;border-radius:var(--radius-sm);background:var(--bg-panel);border:1px solid var(--border);">
            <div style="font-size:11.5px;color:var(--text-gold);font-weight:700;margin-bottom:5px;">
              Paste Optimized Settings (from r/OptimizedGaming, PC Optimized Settings, or YouTube)
            </div>
            <div style="display:flex;gap:8px;margin-bottom:6px;align-items:center;">
              <input class="input" v-model="importSource" placeholder="Source label (e.g. r/OptimizedGaming)" style="width:220px;padding:4px 7px;font-size:11.5px;" />
              <button class="btn btn-sm btn-emerald" :disabled="importBusy || !importText.trim()" @click="submitGuideImport">{{ importBusy ? 'Saving...' : 'Parse & Save to Game' }}</button>
            </div>
            <textarea class="input" v-model="importText" rows="5" placeholder="Shadows: Medium (+10% FPS)&#10;Global Illumination | High | Sweet spot&#10;* **Reflections:** Medium&#10;Textures: Ultra (free on 16GB VRAM)" style="width:100%;font-size:11.5px;font-family:Consolas,monospace;"></textarea>
          </div>
          <div v-if="tuneResult" style="margin-top:8px;font-size:11.5px;background:var(--bg-panel);border:1px solid var(--border);padding:7px 10px;border-radius:var(--radius-sm);">
            <div :style="{ color: tuneResult.ok ? 'var(--text-emerald)' : 'var(--text-rose)', fontWeight: 700 }">{{ tuneResult.message }}</div>
            <div v-for="(c, ci) in (tuneResult.changes || []).slice(0, 6)" :key="ci" style="color:var(--text-muted);font-family:Consolas,monospace;font-size:10.5px;">• {{ c }}</div>
          </div>
        </template>

        <!-- v6.2 OPTISCALER LIVE UPSCALER RECOMMENDATION & 1-CLICK SWITCHER (ZERO FG) -->
        <div v-if="upscalerState" style="margin-top:11px;padding-top:10px;border-top:1px solid var(--border-subtle);">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;">
            <div style="font-size:12.5px;font-weight:700;color: var(--text-main);">
              Upscaler Picker (Frame Gen Locked OFF)
              <span class="badge badge-cyan" style="margin-left:6px;">Live: {{ upscalerState.currentLabel }}</span>
              <span v-if="upscalerState.recommendedMode" class="badge badge-gold" style="margin-left:4px;">★ Rec: {{ upscalerState.recommendedLabel }}</span>
            </div>
            <button v-if="upscalerState.hasBackup" class="btn btn-sm btn-amber" :disabled="upscalerBusy" @click="revertUpscalerMode">Undo Upscaler</button>
          </div>
          <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:7px;">
            {{ upscalerState.rationale }}
            <span v-if="upscalerState.runnerUpLabel" style="color:var(--text-cyan);"> • Runner-up: {{ upscalerState.runnerUpLabel }}</span>
          </div>
          <div v-if="upscalerState.hasOptiScaler" class="btn-row">
            <button
              v-for="opt in (upscalerState.options || [])"
              :key="opt.id"
              class="btn btn-sm"
              :class="upscalerState.currentMode === opt.id ? 'btn-emerald' : (upscalerState.recommendedMode === opt.id ? 'btn-gold' : 'btn-cyan tab-idle')"
              :disabled="upscalerBusy"
              :title="opt.hint"
              @click="switchUpscalerMode(opt.id)"
            >
              {{ upscalerState.currentMode === opt.id ? '✓ ' : (upscalerState.recommendedMode === opt.id ? '★ ' : '') }}{{ opt.label }}
            </button>
          </div>
          <div v-else style="font-size:11px;color:var(--text-dim);">
            No <code>OptiScaler.ini</code> installed in this game folder yet — use the recommendation above inside the game menu, or install OptiScaler below for 1-click switching.
          </div>
        </div>

        <!-- v7.47 PER-GAME AMD ADRENALIN CHEAT-SHEET (NON-DESTRUCTIVE; NEVER TOUCHES gmdb.blb) -->
        <div v-if="showAmdAdrenalin && adrenalinGuide" style="margin-top:11px;padding-top:10px;border-top:1px solid var(--border-subtle);">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:5px;">
            <div style="font-size:12.5px;font-weight:700;color:var(--text-main);">
              AMD Adrenalin Guide
              <span class="badge badge-copper" style="margin-left:6px;">{{ adrenalinGuide.archetype }}</span>
            </div>
            <button class="btn btn-sm btn-emerald" @click="openAmdAdrenalin">Open AMD Adrenalin</button>
          </div>
          <div class="btn-row" style="gap:5px;margin-bottom:4px;">
            <span v-for="c in adrenalinGuide.chips" :key="c" class="badge" :class="c.includes('OFF') ? 'badge-cyan' : 'badge-emerald'">{{ c }}</span>
          </div>
          <div style="font-size:11px;color:var(--text-muted);">{{ adrenalinGuide.note }}</div>
        </div>

        <!-- v7.0 ADVANCED: Manual Engine Overrides & CapFrameX Compare (collapsed — main Apply Best Settings covers UE automatically!) -->
        <details style="margin-top:11px;padding-top:10px;border-top:1px solid var(--border-subtle);">
          <summary style="font-size:12px;font-weight:700;color:var(--text-muted);cursor:pointer;">
            ▸ Advanced: Manual Engine Overrides (Creation / RE / REDengine) &amp; CapFrameX Before/After
          </summary>
          <div style="margin-top:8px;">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;">
              <div style="font-size:12px;color:var(--text-muted);">
                UE4/5 CVars are already included in <strong>Apply Best Settings</strong> above. Use this only for manual Creation / RE / REDengine overrides.
              </div>
              <div class="btn-row">
                <button class="btn btn-sm btn-cyan" :disabled="engineBusy" @click="applyEnginePerf(true)">Preview Engine</button>
                <button class="btn btn-sm btn-emerald" :disabled="engineBusy" @click="applyEnginePerf(false)">Apply Engine Tune</button>
                <button class="btn btn-sm btn-amber" :disabled="engineBusy" @click="revertEnginePerf">Undo Engine</button>
              </div>
            </div>
            <div v-if="engineResult" style="font-size:11px;background:var(--bg-panel);border:1px solid var(--border);padding:6px 9px;border-radius:var(--radius-sm);margin-bottom:6px;">
              <div :style="{ color: engineResult.ok ? 'var(--text-emerald)' : 'var(--text-rose)', fontWeight: 700 }">{{ engineResult.message }}</div>
              <div v-for="(c, ci) in (engineResult.changes || []).slice(0, 8)" :key="ci" style="color:var(--text-muted);font-family:Consolas,monospace;font-size:10.5px;">• {{ c }}</div>
            </div>
            <div v-if="benchCompare" class="explain-box" style="margin:6px 0 0 0;">
              <strong :class="benchCompare.verdict === 'IMPROVED' ? 'pro' : (benchCompare.verdict === 'REGRESSED' ? 'con' : 'rec')">
                CapFrameX Before/After ({{ benchCompare.verdict }}):
              </strong>
              {{ benchCompare.message }}
              <button v-if="benchCompare.shouldRevert" class="btn btn-sm btn-amber" style="margin-left:8px;padding:1px 7px;" @click="revertEnginePerf">Revert Last Tune</button>
            </div>
          </div>
        </details>
      </div>

      <!-- PROGRESS JOURNAL & BOSS TRACKER -->
      <div v-if="dossierTab === 'overview'" class="card accent-pink" style="margin-bottom:12px;">
        <div class="card-title">
          <span>{{ isSoloMode ? `${householdProf.primaryUserName}'s Progress Journal & Boss Tracker` : `${householdProf.partnerUserName} & ${householdProf.primaryUserName} Co-Op Journal & Boss Tracker` }}</span>
          <div class="btn-row">
            <span v-if="journal.updatedAt" style="font-size:11px;color:var(--text-muted);">Saved {{ journal.updatedAt }}</span>
            <button class="btn btn-sm btn-emerald" :disabled="journalSaving" @click="saveJournal">
              {{ journalSaving ? 'Saving...' : 'Save Journal' }}
            </button>
          </div>
        </div>
        <div style="display:grid;grid-template-columns:1.35fr 1fr;gap:12px;">
          <div>
            <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:4px;">Where you left off / Next goal / Build notes:</div>
            <textarea
              class="input"
              v-model="journal.whereWeLeftOff"
              rows="3"
              style="width:100%;resize:vertical;font-size:12px;"
              placeholder="e.g., Beat Ornstein & Smough, next stop Painted World..."
            ></textarea>
            <div class="btn-row" style="margin-top:8px;">
              <label style="font-size:11.5px;">{{ householdProf.primaryUserName || 'P1' }} (1–10): <input type="number" min="0" max="10" class="input" v-model.number="journal.hisRating" style="width:52px;padding:3px 6px;" /></label>
              <label v-if="!isSoloMode" style="font-size:11.5px;">{{ householdProf.partnerUserName || 'P2' }} (1–10): <input type="number" min="0" max="10" class="input" v-model.number="journal.herRating" style="width:52px;padding:3px 6px;" /></label>
              <span v-if="journal.sharedRating > 0" class="badge badge-pink">Score: {{ journal.sharedRating }}/10</span>
            </div>
          </div>
          <div>
            <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:4px;">Boss / Chapter Checklist ({{ (journal.bosses || []).filter(b => b.done).length }}/{{ (journal.bosses || []).length }}):</div>
            <div class="btn-row" style="margin-bottom:6px;">
              <input type="text" class="input" v-model="newBossName" placeholder="Add boss or chapter..." style="flex:1;padding:4px 8px;font-size:12px;" @keyup.enter="addBoss" />
              <button class="btn btn-sm btn-emerald" @click="addBoss">+ Add</button>
            </div>
            <div style="max-height:110px;overflow-y:auto;display:flex;flex-direction:column;gap:4px;">
              <div v-for="b in (journal.bosses || [])" :key="b.id" style="display:flex;align-items:center;justify-content:space-between;gap:6px;background:var(--surface-row);padding:4px 8px;border-radius:6px;font-size:12px;">
                <label style="display:flex;align-items:center;gap:6px;cursor:pointer;flex:1;">
                  <input type="checkbox" v-model="b.done" />
                  <span :style="b.done ? 'text-decoration:line-through;color:var(--text-emerald);' : 'color: var(--text-main);'">{{ b.name }}</span>
                </label>
                <button class="btn btn-sm btn-rose" style="padding:1px 6px;font-size:10px;" @click="removeBoss(b.id)" title="Delete Boss / Milestone"><BreezeIcon name="x" :size="12" /></button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- ================= TAB 4: CONTROLLER, NOTES, SAVES & MOVE ================= -->
      <div v-if="dossierTab === 'input'">
        <GameEditStudioSection :game="game" />
        <SteamParityModal :embedded="true" :target-game="game" :allowed-tabs="['input', 'notes', 'storage']" default-tab="input" />
      </div>

      <!-- HYDRA PARITY TOOLKIT: SHORTCUTS, PE DLL PREFLIGHT, AUTO SAVE TIMELINE & SOUVENIRS GALLERY -->
      <div v-if="dossierTab === 'input'" class="card accent-cyan" style="margin-top:12px;margin-bottom:12px;">
        <div class="card-title">
          <span>Shortcuts, Save Timeline ({{ gameSaves.length }}), Souvenirs ({{ gameShots.length }}) &amp; DLL Preflight</span>
          <div class="btn-row">
            <button v-if="game.exe" class="btn btn-sm btn-cyan" :disabled="hydraToolBusy" @click="createShortcutForGame(true, false, false)">+ Desktop .lnk</button>
            <button v-if="game.exe" class="btn btn-sm btn-indigo" :disabled="hydraToolBusy" @click="createShortcutForGame(false, false, true)">+ Add to Steam</button>
            <button v-if="game.isInstalled !== false" class="btn btn-sm btn-copper" :disabled="hydraToolBusy" @click="checkGamePeDlls">Check DLLs</button>
            <button class="btn btn-sm btn-emerald" :disabled="hydraToolBusy" @click="snapshotThisGameSave">+ Save Snapshot Now</button>
            <button class="btn btn-sm btn-gold" @click="snapThisGameScreenshot">📸 Snap</button>
            <button class="btn btn-sm btn-purple" @click="store.gameStudioId = null; openHydraModal('themes')">Review / Profile</button>
          </div>
        </div>
        <div v-if="gameDllReport" style="font-size:11.5px;margin-top:6px;padding:6px 9px;background:var(--surface-row);border-radius:var(--radius-sm);" :style="{ color: gameDllReport.healthy ? 'var(--text-emerald)' : 'var(--text-rose)' }">
          {{ gameDllReport.message }}
        </div>
        <div v-if="gameSaves.length" style="margin-top:8px;display:flex;gap:6px;flex-wrap:wrap;align-items:center;">
          <span style="font-size:11px;color:var(--text-muted);">Save Restore Points:</span>
          <span v-for="sv in gameSaves.slice(0, 6)" :key="sv.id" style="display:inline-flex;align-items:center;gap:2px;">
            <button class="btn btn-sm btn-amber" :disabled="hydraToolBusy" :title="`Restore save snapshot (${sv.trigger})`" @click="restoreThisGameSave(sv.id)">
              ↺ {{ sv.createdIso }}
            </button>
            <button class="btn btn-sm btn-rose" style="padding:2px 6px;" :disabled="hydraToolBusy" title="Delete snapshot" @click="deleteThisGameSave(sv.id)"><BreezeIcon name="x" :size="12" /></button>
          </span>
        </div>
        <div v-if="gameShots.length" style="margin-top:8px;display:flex;gap:8px;overflow-x:auto;padding-bottom:4px;">
          <div v-for="sh in gameShots" :key="sh.id" style="width:155px;flex-shrink:0;">
            <img :src="`/api/hydra-parity/screenshots/image?id=${encodeURIComponent(sh.id)}&token=${encodeURIComponent(TOKEN)}`" style="width:155px;aspect-ratio:16/9;object-fit:cover;border-radius:var(--radius-sm);border:1px solid var(--border);" />
            <div style="font-size:10px;color:var(--text-gold);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ sh.isSouvenir ? `🏆 ${sh.achievementTitle}` : sh.capturedIso }}</div>
          </div>
        </div>
      </div>

      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-purple" @click="runAskGameCheck(game.name, game.steamAppId || '')">PC Readiness Report</button>
        <button v-if="game.metacriticUrl" class="btn btn-sm btn-emerald" @click="openExternalUrl(game.metacriticUrl)">Metacritic</button>
        <button
          v-for="cl in customGameLinks"
          :key="cl.id"
          class="btn btn-sm"
          :class="cl.hue ? `btn-${cl.hue}` : 'btn-cyan tab-idle'"
          @click="openExternalUrl(cl.resolvedUrl)"
        >{{ cl.label }}</button>
        <button class="btn btn-sm btn-lime" title="Add or remove custom links (ProtonDB, HLTB, Nexus, SteamDB...)" @click="jumpToEditLinks">+ Edit Links</button>
        <button class="btn btn-sm btn-cyan" @click="jumpHydra(game.name)">Hydra Downloads</button>
        <button v-if="game.isInstalled !== false" class="btn btn-sm btn-cyan" @click="gameAct('openFolder')">Folder</button>
      </div>
    </div>
  </div>
</template>
