<script setup>
import { ref, computed, watch, onMounted } from 'vue';
import {
  store, TOKEN, api, notify, openExternalUrl, applyInjectedCustomCss, switchTab, loadGames, pollDownloadsBadge
} from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  embedded: { type: Boolean, default: false },
  defaultTab: { type: String, default: 'saves' },
  allowedTabs: { type: Array, default: () => [] }
});
const embeddedTab = ref(props.defaultTab || props.allowedTabs?.[0] || 'saves');
const isTabAllowed = (id) => !props.allowedTabs?.length || props.allowedTabs.includes(id);

const activeTab = computed({
  get: () => props.embedded ? embeddedTab.value : (store.hydraModal?.tab || 'sources'),
  set: (v) => {
    if (props.embedded) embeddedTab.value = v;
    else if (store.hydraModal) store.hydraModal.tab = v;
  }
});

const loading = ref(false);
const busy = ref(false);

// 1. Sources & Pipeline
const sourcesState = ref({
  torrentBackend: 'embedded',
  stopSeedingOnComplete: true,
  autoExtractAndInstall: true,
  autoCreateDesktopShortcut: false,
  autoOptimizeOnInstall: true,
  autoPickLargestDriveOnLowSpace: true,
  segmentedConnections: 6,
  builtInSources: [],
  customSources: [],
  enabledBuiltInCount: 24,
  builtInCount: 24,
  totalCustomItems: 0
});
const newJsonUrl = ref('');
const newJsonName = ref('');

// 2. Debrid & Selective Torrent / Direct Download
const debrid = ref({
  preferredProvider: 'none',
  autoRouteMagnets: true,
  autoUnrestrictHosters: true,
  hasRealDebrid: false,
  hasTorBox: false,
  hasAllDebrid: false,
  realDebridMask: '',
  torBoxMask: '',
  allDebridMask: ''
});
const rdInput = ref('');
const tbInput = ref('');
const adInput = ref('');
const debridVerifyMsg = ref('');

const dlUri = ref('');
const dlTitle = ref('');
const torrentPreview = ref(null);
const previewBusy = ref(false);

// 3. CommonRedist & PE DLL Preflight
const redistState = ref({ allHealthy: true, installedCount: 0, totalCount: 0, packages: [] });
const dllScanPath = ref('');
const dllScanResult = ref(null);

// 4. Headless Epic (Legendary)
const legState = ref({ installed: false, exePath: '', signedIn: false, epicDisplayName: '', legendaryInstalledGames: 0, epicLoginUrl: '' });
const legAuthCode = ref('');
const legGames = ref([]);
const legLoadingGames = ref(false);

// 5. Save Sync & Emulator Memory Cards
const saveSync = ref({
  config: { autoBackupOnGameExit: true, includeEmulatorSaves: true, maxSnapshotsPerGame: 10, localVaultDir: '', cloudMirrorFolder: '' },
  totalSnapshots: 0,
  totalTrackedGames: 0,
  emulatorSaveRoots: [],
  snapshots: []
});
const manualSaveGameId = ref('');

// 6. Souvenirs, Screenshots & RetroAchievements
const shotsState = ref({ autoCaptureSouvenirs: true, totalCount: 0, souvenirsCount: 0, items: [] });
const souvenirsOnly = ref(false);
const raCfg = ref({ autoCaptureSouvenirs: true, username: '', hasApiKey: false, apiKeyMask: '' });
const raKeyInput = ref('');
const raSummary = ref(null);

// 7. Custom CSS Themes & Gamer Profile
const themesState = ref({ activePresetId: 'none', customCss: '', effectiveCss: '', presets: [] });
const newPresetName = ref('');
const profileData = ref(null);
const reviewGameId = ref('');
const reviewScore = ref(9);
const reviewRec = ref(true);
const reviewText = ref('');

function close() {
  store.hydraModal.open = false;
}

function shotImgUrl(id) {
  return `/api/hydra-parity/screenshots/image?id=${encodeURIComponent(id)}&token=${encodeURIComponent(TOKEN)}`;
}

function fmtBytes(bytes) {
  const b = Number(bytes || 0);
  if (b >= 1024 * 1024 * 1024) return `${(b / (1024 * 1024 * 1024)).toFixed(2)} GB`;
  if (b >= 1024 * 1024) return `${(b / (1024 * 1024)).toFixed(1)} MB`;
  if (b >= 1024) return `${(b / 1024).toFixed(0)} KB`;
  return `${b} B`;
}

async function loadOverview() {
  loading.value = true;
  try {
    const r = await api('/api/hydra-parity/overview');
    if (r?.ok) {
      if (r.sources) sourcesState.value = r.sources;
      if (r.debrid) {
        debrid.value = r.debrid;
        rdInput.value = r.debrid.realDebridMask || '';
        tbInput.value = r.debrid.torBoxMask || '';
        adInput.value = r.debrid.allDebridMask || '';
      }
      if (r.commonRedist) redistState.value = r.commonRedist;
      if (r.legendary) legState.value = r.legendary;
      if (r.retroAchievements) {
        raCfg.value = r.retroAchievements;
        raKeyInput.value = r.retroAchievements.apiKeyMask || '';
      }
      if (r.saveSync) saveSync.value = r.saveSync;
      if (r.themes) themesState.value = r.themes;
    }
    await Promise.all([loadScreenshots(), loadProfile()]);
  } finally {
    loading.value = false;
  }
}

async function loadScreenshots() {
  const r = await api(`/api/hydra-parity/screenshots?souvenirsOnly=${souvenirsOnly.value ? '1' : '0'}&limit=80`);
  if (r?.ok) shotsState.value = r;
}

async function loadProfile() {
  const r = await api('/api/hydra-parity/profile');
  if (r?.ok) profileData.value = r;
}

onMounted(() => {
  if (props.embedded) loadOverview();
});

watch(() => props.defaultTab, dt => {
  if (props.embedded && dt) embeddedTab.value = dt;
});

watch(() => store.hydraModal?.open, (isOpen) => {
  if (props.embedded) return;
  if (isOpen) {
    if (store.hydraModal.prefillUri) {
      dlUri.value = store.hydraModal.prefillUri;
      dlTitle.value = store.hydraModal.prefillTitle || '';
      torrentPreview.value = null;
    }
    loadOverview();
  }
});

// --- Tab 1 Actions ---
async function savePipelineSettings() {
  const r = await api('/api/hydra-parity/pipeline-settings', {
    torrentBackend: sourcesState.value.torrentBackend,
    stopSeedingOnComplete: sourcesState.value.stopSeedingOnComplete,
    autoExtractAndInstall: sourcesState.value.autoExtractAndInstall,
    autoCreateDesktopShortcut: sourcesState.value.autoCreateDesktopShortcut,
    autoOptimizeOnInstall: !!sourcesState.value.autoOptimizeOnInstall,
    autoPickLargestDriveOnLowSpace: !!sourcesState.value.autoPickLargestDriveOnLowSpace,
    segmentedConnections: sourcesState.value.segmentedConnections
  });
  if (r?.ok) {
    sourcesState.value = r;
    notify('Saved Hydra download & auto-install pipeline settings!');
  }
}

async function toggleSourceItem(kind, id, enabled) {
  const r = await api('/api/hydra-parity/sources/toggle', { kind, id, enabled });
  if (r?.ok) sourcesState.value = r;
}

async function addCustomJsonFeed() {
  if (!newJsonUrl.value.trim()) return;
  busy.value = true;
  try {
    const r = await api('/api/hydra-parity/sources/add', { url: newJsonUrl.value.trim(), name: newJsonName.value.trim() });
    notify(r?.message || 'Synced feed.', !r?.ok);
    if (r?.ok) {
      newJsonUrl.value = '';
      newJsonName.value = '';
      if (r.state) sourcesState.value = r.state;
    }
  } finally {
    busy.value = false;
  }
}

async function pickLocalJsonFeed() {
  const r = await api('/api/playnite-parity/pick-file', { title: 'Select Hydra JSON Source File', filter: 'JSON Feeds (*.json)|*.json|All Files (*.*)|*.*' });
  if (r?.ok && r.path) newJsonUrl.value = r.path;
}

async function refreshAllCustomFeeds() {
  busy.value = true;
  try {
    const r = await api('/api/hydra-parity/sources/refresh-all', {});
    notify(r?.message || 'Refreshed feeds.', !r?.ok);
    if (r?.state) sourcesState.value = r.state;
  } finally {
    busy.value = false;
  }
}

async function removeCustomFeed(id) {
  const r = await api('/api/hydra-parity/sources/delete', { id });
  if (r?.ok) {
    sourcesState.value = r;
    notify('Removed custom JSON feed.');
  }
}

// --- Tab 2 Actions ---
async function saveDebrid() {
  const r = await api('/api/hydra-parity/debrid/save', {
    preferredProvider: debrid.value.preferredProvider,
    autoRouteMagnets: debrid.value.autoRouteMagnets,
    autoUnrestrictHosters: debrid.value.autoUnrestrictHosters,
    realDebridToken: rdInput.value,
    torBoxToken: tbInput.value,
    allDebridToken: adInput.value
  });
  if (r?.ok) {
    debrid.value = r;
    rdInput.value = r.realDebridMask || '';
    tbInput.value = r.torBoxMask || '';
    adInput.value = r.allDebridMask || '';
    notify('Saved Debrid settings!');
  }
}

async function verifyDebridProvider(provider) {
  await saveDebrid();
  busy.value = true;
  try {
    const r = await api('/api/hydra-parity/debrid/verify', { provider });
    debridVerifyMsg.value = r?.message || '';
    notify(r?.message || 'Verified.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function pickTorrentFile() {
  const r = await api('/api/playnite-parity/pick-file', { title: 'Select .torrent File', filter: 'Torrent Files (*.torrent)|*.torrent|All Files (*.*)|*.*' });
  if (r?.ok && r.path) {
    dlUri.value = r.path;
    await previewTorrentTree();
  }
}

async function previewTorrentTree() {
  const u = dlUri.value.trim();
  if (!u) return;
  previewBusy.value = true;
  torrentPreview.value = null;
  try {
    const r = await api('/api/hydra-parity/torrent/preview', { uri: u, timeoutSec: 18 });
    torrentPreview.value = r;
    if (!r?.ok) notify(r?.message || 'Preview timed out — you can still click Start Download directly.', true);
  } finally {
    previewBusy.value = false;
  }
}

const selectedTorrentSavings = computed(() => {
  const files = torrentPreview.value?.files || [];
  return files.filter(f => !f.selected).reduce((acc, f) => acc + (f.sizeBytes || 0), 0);
});

async function startSmartInAppDownload(forceMode = '') {
  const u = dlUri.value.trim();
  if (!u) return;
  busy.value = true;
  try {
    const isTorrentOrMagnet = u.toLowerCase().startsWith('magnet:') || u.toLowerCase().endsWith('.torrent');
    let r;
    if (isTorrentOrMagnet) {
      const indices = torrentPreview.value?.files?.length
        ? torrentPreview.value.files.filter(f => f.selected).map(f => f.index)
        : null;
      r = await api('/api/hydra-parity/torrent/start', {
        uri: u,
        gameTitle: dlTitle.value.trim() || torrentPreview.value?.name || '',
        selectedFileIndices: indices,
        forceMode: forceMode || null
      });
    } else {
      r = await api('/api/hydra-parity/download/direct-or-hoster', {
        url: u,
        gameTitle: dlTitle.value.trim() || ''
      });
      if (!r?.ok && r?.requiresBrowserFallback && r?.fallbackUrl) {
        notify(r.message, true);
        openExternalUrl(r.fallbackUrl);
        return;
      }
    }
    notify(r?.message || 'Started download.', !r?.ok);
    if (r?.ok) {
      pollDownloadsBadge().catch(() => {});
      close();
      switchTab('tab-downloads');
    }
  } finally {
    busy.value = false;
  }
}

// --- Tab 3 Actions ---
async function installRedist(pkgId) {
  busy.value = true;
  try {
    notify('Installing redistributable package...');
    const r = await api('/api/hydra-parity/common-redist/install', { packageId: pkgId });
    if (r?.status) redistState.value = r.status;
    notify(r?.message || 'Done.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function pickExeForDllScan() {
  const r = await api('/api/playnite-parity/pick-file', { title: 'Select Game Executable (.exe)', filter: 'Executables (*.exe)|*.exe|All Files (*.*)|*.*' });
  if (r?.ok && r.path) {
    dllScanPath.value = r.path;
    await runDllPreflight();
  }
}

async function runDllPreflight() {
  if (!dllScanPath.value.trim()) return;
  busy.value = true;
  try {
    const r = await api('/api/hydra-parity/dependencies/scan', { path: dllScanPath.value.trim() });
    dllScanResult.value = r;
    notify(r?.message || 'Scan finished.', !r?.ok || !r?.healthy);
  } finally {
    busy.value = false;
  }
}

// --- Tab 4 Actions ---
async function installLegendaryCli() {
  busy.value = true;
  try {
    notify('Downloading official open-source Legendary CLI from GitHub...');
    const r = await api('/api/hydra-parity/legendary/install', {});
    if (r?.state) legState.value = r.state;
    notify(r?.message || 'Installed Legendary CLI.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function submitLegendaryAuth() {
  if (!legAuthCode.value.trim()) return;
  busy.value = true;
  try {
    const r = await api('/api/hydra-parity/legendary/auth', { code: legAuthCode.value.trim() });
    if (r?.state) legState.value = r.state;
    notify(r?.message || 'Auth completed.', !r?.ok);
    if (r?.ok) {
      legAuthCode.value = '';
      await fetchLegendaryGames();
    }
  } finally {
    busy.value = false;
  }
}

async function fetchLegendaryGames() {
  legLoadingGames.value = true;
  try {
    const r = await api('/api/hydra-parity/legendary/games');
    if (r?.ok) {
      legGames.value = r.games || [];
      if (r.signedIn === false || r.installed === false) notify(r.message || 'Sign into Epic in Legendary first.');
    } else {
      notify(r?.message || 'Could not load Epic games.', true);
    }
  } finally {
    legLoadingGames.value = false;
  }
}

async function runLegendaryGameAction(g, mode) {
  const r = await api('/api/hydra-parity/legendary/action', { appName: g.appName, title: g.title, mode });
  notify(r?.message || 'Triggered Legendary.', !r?.ok);
  if (r?.ok && mode === 'install') {
    pollDownloadsBadge().catch(() => {});
    close();
    switchTab('tab-downloads');
  }
}

// --- Tab 5 Actions ---
async function saveSaveSyncSettings() {
  const r = await api('/api/hydra-parity/saves/config', saveSync.value.config);
  if (r?.ok) {
    saveSync.value = r;
    notify('Saved Automated Post-Exit Save Sync configuration!');
  }
}

async function pickCloudMirrorFolder() {
  const r = await api('/api/setup/pick-folder', { title: 'Choose Cloud / NAS / OneDrive / Google Drive Save Mirror Folder', initialDir: saveSync.value.config.cloudMirrorFolder || '' });
  if (r?.ok && r.path) {
    saveSync.value.config.cloudMirrorFolder = r.path;
    await saveSaveSyncSettings();
  }
}

async function manualSnapshotSelectedGame() {
  const g = store.games.find(x => x.id === manualSaveGameId.value);
  if (!g) return;
  busy.value = true;
  try {
    const r = await api('/api/hydra-parity/saves/backup', {
      gameId: g.id,
      gameName: g.name,
      source: g.source || 'PC',
      gameDir: g.dir || ''
    });
    notify(r?.message || 'Save backup complete.', !r?.ok);
    const st = await api('/api/hydra-parity/saves');
    if (st?.ok) saveSync.value = st;
  } finally {
    busy.value = false;
  }
}

async function restoreSavePoint(id) {
  busy.value = true;
  try {
    const r = await api('/api/hydra-parity/saves/restore', { snapshotId: id });
    notify(r?.message || 'Restored save snapshot.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function deleteSavePoint(id) {
  if (!(await askConfirm('Permanently delete this game save backup snapshot from disk?', 'Delete Save Backup Snapshot'))) return;
  busy.value = true;
  try {
    const r = await api('/api/hydra-parity/saves/delete', { snapshotId: id });
    notify(r?.message || 'Deleted save snapshot.', !r?.ok);
    const st = await api('/api/hydra-parity/saves');
    if (st?.ok) saveSync.value = st;
  } finally {
    busy.value = false;
  }
}

// --- Tab 6 Actions ---
async function snapNow() {
  const r = await api('/api/hydra-parity/screenshots/capture', {});
  notify(r?.message || 'Captured screenshot.', !r?.ok);
  await loadScreenshots();
}

async function removeShot(id) {
  await api('/api/hydra-parity/screenshots/delete', { id });
  await loadScreenshots();
}

async function saveRaConfig() {
  const r = await api('/api/hydra-parity/retroachievements/config', {
    autoCaptureSouvenirs: raCfg.value.autoCaptureSouvenirs,
    username: raCfg.value.username,
    webApiKey: raKeyInput.value
  });
  if (r?.ok) {
    raCfg.value = r;
    raKeyInput.value = r.apiKeyMask || '';
    notify('Saved Achievement Souvenirs & RetroAchievements configuration!');
    if (r.hasApiKey && r.username) await loadRaSummary();
  }
}

async function loadRaSummary() {
  const r = await api('/api/hydra-parity/retroachievements/summary');
  raSummary.value = r;
  if (!r?.ok || r?.configured === false) notify(r?.message || 'RetroAchievements lookup failed.', !r?.ok);
}

// --- Tab 7 Actions ---
async function selectThemePreset(presetId) {
  const r = await api('/api/hydra-parity/themes/save', {
    activePresetId: presetId,
    customCss: themesState.value.customCss
  });
  if (r?.ok) {
    themesState.value = r;
    applyInjectedCustomCss(r.effectiveCss || '');
    notify(`Applied CSS theme preset '${presetId}'!`);
  }
}

async function saveCustomCss(asNewPreset = false) {
  const payload = {
    activePresetId: themesState.value.activePresetId,
    customCss: themesState.value.customCss
  };
  if (asNewPreset && newPresetName.value.trim()) payload.saveAsPresetName = newPresetName.value.trim();
  const r = await api('/api/hydra-parity/themes/save', payload);
  if (r?.ok) {
    themesState.value = r;
    newPresetName.value = '';
    applyInjectedCustomCss(r.effectiveCss || '');
    notify('Applied live Custom CSS theme!');
  }
}

async function deleteUserPreset(id) {
  const r = await api('/api/hydra-parity/themes/save', { deletePresetId: id });
  if (r?.ok) {
    themesState.value = r;
    applyInjectedCustomCss(r.effectiveCss || '');
  }
}

async function saveProfileSettings() {
  if (!profileData.value?.profile) return;
  const p = profileData.value.profile;
  const r = await api('/api/hydra-parity/profile/save', {
    displayName: p.displayName,
    tagline: p.tagline,
    avatarEmoji: p.avatarEmoji,
    favoriteGameId: p.favoriteGameId || ''
  });
  if (r?.ok) {
    profileData.value = r;
    notify('Saved Gamer Profile Showcase!');
  }
}

async function submitPersonalReview() {
  const g = store.games.find(x => x.id === reviewGameId.value);
  if (!g) return;
  const r = await api('/api/hydra-parity/profile/save', {
    review: {
      gameId: g.id,
      gameName: g.name,
      scoreOutOf10: reviewScore.value,
      recommended: reviewRec.value,
      reviewText: reviewText.value
    }
  });
  if (r?.ok) {
    profileData.value = r;
    reviewText.value = '';
    notify(`Saved your ${reviewScore.value}/10 review for ${g.name}!`);
  }
}

function exportProfileHtml() {
  window.open(`/api/hydra-parity/profile/export-html?token=${encodeURIComponent(TOKEN)}`, '_blank');
}
</script>

<template>
  <div v-if="embedded || store.hydraModal?.open" :class="embedded ? '' : 'modal-backdrop'" :style="embedded ? '' : 'z-index:1100;'" @click.self="!embedded && close()">
    <div :class="embedded ? '' : 'modal-box wide'" :style="embedded ? '' : 'max-width:1060px;max-height:90vh;display:flex;flex-direction:column;'">
      <div v-if="!embedded" style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:10px;flex-wrap:wrap;">
        <div>
          <h3 style="font-size:17px;font-weight:800;display:flex;align-items:center;gap:8px;">
            <BreezeIcon name="download" :size="17" />
            <span>Hydra &amp; Acquisition Studio — Sources, Debrid, Torrents, Saves, Souvenirs &amp; Themes</span>
          </h3>
          <div style="font-size:11.5px;color:var(--text-muted);">
            100% Native Standalone Hydra Neo Parity • Zero-Setup MonoTorrent • 6x Segmented HTTP • Auto-Extract &amp; Register • Auto Save Timeline
          </div>
        </div>
        <button class="btn btn-sm btn-rose" @click="close" title="Close (Esc)"><BreezeIcon name="x" :size="14" /></button>
      </div>

      <!-- Navigation Bar -->
      <div v-if="!embedded || allowedTabs.length !== 1" class="btn-row" style="margin-bottom:12px;padding-bottom:8px;border-bottom:1px solid var(--border);flex-wrap:wrap;gap:6px;">
        <button v-if="isTabAllowed('sources')" class="btn btn-sm btn-emerald" :class="activeTab === 'sources' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'sources'">
          JSON Sources ({{ sourcesState.enabledBuiltInCount + sourcesState.customSources.length }})
        </button>
        <button v-if="isTabAllowed('debrid')" class="btn btn-sm btn-cyan" :class="activeTab === 'debrid' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'debrid'">
          Debrid &amp; Torrent File Picker
        </button>
        <button v-if="isTabAllowed('redist')" class="btn btn-sm btn-copper" :class="activeTab === 'redist' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'redist'">
          CommonRedist &amp; DLL Check
        </button>
        <button v-if="isTabAllowed('legendary')" class="btn btn-sm btn-indigo" :class="activeTab === 'legendary' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'legendary'">
          Headless Epic (Legendary)
        </button>
        <button v-if="isTabAllowed('saves')" class="btn btn-sm btn-amber" :class="activeTab === 'saves' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'saves'">
          Auto Save Timeline ({{ saveSync.totalSnapshots }})
        </button>
        <button v-if="isTabAllowed('souvenirs')" class="btn btn-sm btn-gold" :class="activeTab === 'souvenirs' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'souvenirs'">
          Souvenirs &amp; Retro ({{ shotsState.totalCount }})
        </button>
        <button v-if="isTabAllowed('themes')" class="btn btn-sm btn-purple" :class="activeTab === 'themes' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'themes'">
          CSS Themes &amp; Gamer Profile
        </button>
      </div>

      <div style="overflow-y:auto;flex:1;padding-right:4px;">
        <!-- ==================== TAB 1: JSON SOURCES & PIPELINE ==================== -->
        <div v-if="activeTab === 'sources'">
          <div class="card accent-emerald" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Automated Download, Zero-Seed &amp; Auto-Install Pipeline</span>
              <button class="btn btn-sm btn-emerald" @click="savePipelineSettings">Save Pipeline</button>
            </div>
            <div class="grid-2" style="gap:10px;margin-top:8px;">
              <label class="setting-row">
                <span>BitTorrent Engine</span>
                <select v-model="sourcesState.torrentBackend" class="select" style="width:230px;">
                  <option value="embedded">Built-In MonoTorrent (Zero Setup)</option>
                  <option value="qbittorrent">External qBittorrent WebUI</option>
                </select>
              </label>
              <label class="setting-row">
                <span>Parallel HTTP Range Segments</span>
                <input type="number" min="1" max="16" class="input" v-model.number="sourcesState.segmentedConnections" style="width:80px;" />
              </label>
              <label class="setting-row">
                <span>Zero-Seed Auto-Stop at 100%</span>
                <input type="checkbox" v-model="sourcesState.stopSeedingOnComplete" />
              </label>
              <label class="setting-row">
                <span>Auto-Extract (.7z/.rar/.zip) &amp; Add to Games Library</span>
                <input type="checkbox" v-model="sourcesState.autoExtractAndInstall" />
              </label>
              <label class="setting-row">
                <span>Auto-Create Desktop Shortcut (.lnk) on Portable Install</span>
                <input type="checkbox" v-model="sourcesState.autoCreateDesktopShortcut" />
              </label>
              <label class="setting-row">
                <span>Auto-Optimize Graphics &amp; HDR Nits on Install</span>
                <input type="checkbox" v-model="sourcesState.autoOptimizeOnInstall" />
              </label>
              <label class="setting-row">
                <span>Auto-Pick Largest Free Drive When Space Is Low</span>
                <input type="checkbox" v-model="sourcesState.autoPickLargestDriveOnLowSpace" />
              </label>
            </div>
          </div>

          <div class="card accent-indigo" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Subscribe to Any Custom Hydra JSON Source URL or Local .JSON Feed</span>
              <button v-if="sourcesState.customSources.length" class="btn btn-sm btn-cyan" :disabled="busy" @click="refreshAllCustomFeeds"><BreezeIcon name="refresh" :size="11" /> Sync All Feeds</button>
            </div>
            <div class="card-sub">Supports standard Hydra JSON feeds (<code>{ "name": "...", "downloads": [{ "title", "uris", "fileSize", "uploadDate" }] }</code>) — cached locally for instant offline search!</div>
            <div class="toolbar" style="margin-top:8px;">
              <input class="input" v-model="newJsonUrl" placeholder="https://example.com/source.json or C:\path\to\feed.json" style="flex:2;" />
              <input class="input" v-model="newJsonName" placeholder="Optional label" style="flex:1;" />
              <button class="btn btn-sm btn-cyan" @click="pickLocalJsonFeed">Browse .JSON</button>
              <button class="btn btn-sm btn-emerald" :disabled="busy || !newJsonUrl.trim()" @click="addCustomJsonFeed">+ Add &amp; Sync</button>
            </div>

            <div v-if="sourcesState.customSources.length" style="margin-top:10px;display:flex;flex-direction:column;gap:6px;">
              <div v-for="c in sourcesState.customSources" :key="c.id" class="setting-row" style="background:var(--surface-row);padding:7px 10px;border-radius:var(--radius-sm);">
                <div style="min-width:0;flex:1;">
                  <strong>{{ c.name }}</strong>
                  <span class="badge badge-emerald" style="margin-left:6px;">{{ (c.itemCount || 0).toLocaleString() }} items</span>
                  <span v-if="c.lastSyncedIso" style="font-size:11px;color:var(--text-muted);margin-left:8px;">Synced {{ c.lastSyncedIso }}</span>
                  <div style="font-size:11px;color:var(--text-dim);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ c.url }}</div>
                  <div v-if="c.lastError" style="font-size:11px;color:var(--text-rose);">{{ c.lastError }}</div>
                </div>
                <div class="btn-row">
                  <label style="font-size:11.5px;display:flex;align-items:center;gap:4px;cursor:pointer;">
                    <input type="checkbox" :checked="c.enabled" @change="toggleSourceItem('custom', c.id, $event.target.checked)" /> Enabled
                  </label>
                  <button class="btn btn-sm btn-rose" @click="removeCustomFeed(c.id)">Remove</button>
                </div>
              </div>
            </div>
            <div v-else style="font-size:11.5px;color:var(--text-muted);margin-top:6px;">No custom JSON feeds added yet — all 24 built-in sources below are active out-of-the-box.</div>
          </div>

          <div class="card">
            <div class="card-title">
              <span>Built-In Hydra Catalogue Sources ({{ sourcesState.enabledBuiltInCount }} / {{ sourcesState.builtInCount }} Enabled)</span>
            </div>
            <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:6px;margin-top:8px;">
              <label v-for="s in sourcesState.builtInSources" :key="s.id" style="display:flex;align-items:center;justify-content:space-between;gap:8px;padding:6px 9px;background:var(--surface-row);border-radius:var(--radius-sm);cursor:pointer;font-size:12px;">
                <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ s.name }}</span>
                <span style="display:flex;align-items:center;gap:6px;flex-shrink:0;">
                  <span class="badge badge-indigo" style="font-size:9.5px;">{{ s.category }}</span>
                  <input type="checkbox" :checked="s.enabled" @change="toggleSourceItem('builtin', s.id, $event.target.checked)" />
                </span>
              </label>
            </div>
          </div>
        </div>

        <!-- ==================== TAB 2: DEBRID & SELECTIVE FILE PICKER ==================== -->
        <div v-else-if="activeTab === 'debrid'">
          <div class="card accent-sky" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Native Debrid Integrations (Real-Debrid • TorBox • AllDebrid)</span>
              <button class="btn btn-sm btn-emerald" @click="saveDebrid">Save Debrid Config</button>
            </div>
            <div class="card-sub">Convert magnets &amp; supported file-hoster links into max-speed cached HTTPS streams with zero P2P exposure:</div>
            <div class="grid-2" style="gap:10px;margin-top:8px;">
              <label class="setting-row">
                <span>Preferred Debrid Service</span>
                <select v-model="debrid.preferredProvider" class="select" style="width:200px;">
                  <option value="none">Disabled (Use Direct / MonoTorrent)</option>
                  <option value="realdebrid">Real-Debrid</option>
                  <option value="torbox">TorBox (Instant Cache Check)</option>
                  <option value="alldebrid">AllDebrid (Instant Cache Check)</option>
                </select>
              </label>
              <div class="btn-row" style="justify-content:flex-end;">
                <label style="font-size:12px;display:flex;align-items:center;gap:5px;"><input type="checkbox" v-model="debrid.autoRouteMagnets" /> Auto-Route Magnets</label>
                <label style="font-size:12px;display:flex;align-items:center;gap:5px;"><input type="checkbox" v-model="debrid.autoUnrestrictHosters" /> Auto-Unrestrict Hosters</label>
              </div>
            </div>
            <div style="display:flex;flex-direction:column;gap:7px;margin-top:10px;">
              <div class="toolbar">
                <span style="width:110px;font-size:12px;font-weight:700;">Real-Debrid Key</span>
                <input type="password" class="input" v-model="rdInput" placeholder="Paste Real-Debrid API token (real-debrid.com/apitoken)" style="flex:1;" />
                <button class="btn btn-sm btn-cyan" :disabled="busy" @click="verifyDebridProvider('realdebrid')">Verify RD</button>
              </div>
              <div class="toolbar">
                <span style="width:110px;font-size:12px;font-weight:700;">TorBox Key</span>
                <input type="password" class="input" v-model="tbInput" placeholder="Paste TorBox API token (torbox.app/settings)" style="flex:1;" />
                <button class="btn btn-sm btn-cyan" :disabled="busy" @click="verifyDebridProvider('torbox')">Verify TorBox</button>
              </div>
              <div class="toolbar">
                <span style="width:110px;font-size:12px;font-weight:700;">AllDebrid Key</span>
                <input type="password" class="input" v-model="adInput" placeholder="Paste AllDebrid API key (alldebrid.com/apikeys)" style="flex:1;" />
                <button class="btn btn-sm btn-cyan" :disabled="busy" @click="verifyDebridProvider('alldebrid')">Verify AllDebrid</button>
              </div>
            </div>
            <div v-if="debridVerifyMsg" style="margin-top:8px;font-size:12px;color:var(--text-emerald);">{{ debridVerifyMsg }}</div>
          </div>

          <div class="card accent-emerald">
            <div class="card-title">
              <span>Smart In-App Downloader &amp; Pre-Download Torrent File Picker</span>
              <button class="btn btn-sm btn-cyan" @click="pickTorrentFile">Browse .torrent File</button>
            </div>
            <div class="card-sub">Paste any <code>magnet:</code> link, <code>.torrent</code> path, Pixeldrain file/album, Gofile folder, or direct HTTP archive URL. For torrents, click <strong>Inspect Files</strong> to skip optional language/4K packs before downloading!</div>
            <div class="toolbar" style="margin-top:8px;">
              <input class="input" v-model="dlUri" placeholder="magnet:?xt=urn:btih:... or https://pixeldrain.com/u/... or direct .7z/.zip URL" style="flex:2;" />
              <input class="input" v-model="dlTitle" placeholder="Game title (for Auto-Install)" style="flex:1;" />
            </div>
            <div class="btn-row" style="margin-top:8px;">
              <button
                v-if="dlUri.trim().toLowerCase().startsWith('magnet:') || dlUri.trim().toLowerCase().endsWith('.torrent')"
                class="btn btn-sm btn-indigo"
                :disabled="previewBusy"
                @click="previewTorrentTree"
              >
                {{ previewBusy ? 'Resolving File Tree...' : 'Inspect & Select Files Inside Torrent' }}
              </button>
              <button class="btn btn-sm btn-emerald" :disabled="busy || !dlUri.trim()" @click="startSmartInAppDownload()">
                <BreezeIcon name="download" :size="12" /> Start In-App Download
              </button>
              <button
                v-if="debrid.preferredProvider !== 'none' && dlUri.trim().toLowerCase().startsWith('magnet:')"
                class="btn btn-sm btn-gold"
                :disabled="busy"
                @click="startSmartInAppDownload('debrid')"
              >
                Force Debrid Cloud Stream
              </button>
            </div>

            <div v-if="torrentPreview" style="margin-top:12px;background:var(--bg-panel);border:1px solid var(--border);border-radius:var(--radius-sm);padding:10px;">
              <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:8px;">
                <strong>{{ torrentPreview.name || 'Torrent Contents' }}</strong>
                <div v-if="torrentPreview.files?.length" class="btn-row">
                  <span class="badge badge-gold">Total: {{ fmtBytes(torrentPreview.totalSizeBytes) }}</span>
                  <span v-if="selectedTorrentSavings > 0" class="badge badge-emerald">Saving {{ fmtBytes(selectedTorrentSavings) }} skipped!</span>
                  <button class="btn btn-sm btn-cyan" @click="torrentPreview.files.forEach(f => f.selected = true)">Select All</button>
                  <button class="btn btn-sm btn-cyan" @click="torrentPreview.files.forEach(f => f.selected = !f.isOptional)">Skip Optional Packs</button>
                </div>
              </div>
              <div v-if="torrentPreview.files?.length" style="max-height:220px;overflow-y:auto;display:flex;flex-direction:column;gap:4px;">
                <label v-for="f in torrentPreview.files" :key="f.index" style="display:flex;align-items:center;justify-content:space-between;gap:8px;font-size:11.5px;padding:4px 7px;background:var(--surface-row);border-radius:4px;cursor:pointer;">
                  <span style="display:flex;align-items:center;gap:6px;min-width:0;flex:1;">
                    <input type="checkbox" v-model="f.selected" />
                    <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ f.path }}</span>
                    <span v-if="f.isOptional" class="badge badge-amber" style="font-size:9.5px;">Optional</span>
                  </span>
                  <span style="color:var(--text-muted);flex-shrink:0;">{{ f.sizeMb }} MB</span>
                </label>
              </div>
              <div v-else style="font-size:12px;color:var(--text-amber);">{{ torrentPreview.message }}</div>
            </div>
          </div>
        </div>

        <!-- ==================== TAB 3: COMMONREDIST & PE DLL PREFLIGHT ==================== -->
        <div v-else-if="activeTab === 'redist'">
          <div class="card accent-copper" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Gaming CommonRedist Health ({{ redistState.installedCount }} / {{ redistState.totalCount }} Verified)</span>
              <span class="badge" :class="redistState.allHealthy ? 'badge-emerald' : 'badge-amber'">
                {{ redistState.allHealthy ? 'All Gaming Runtimes Present' : 'Missing Runtime(s) Detected' }}
              </span>
            </div>
            <div class="card-sub">Prevents silent portable/repack launch failures (<code>VCRUNTIME140_1.dll</code>, <code>XINPUT1_3.dll</code>, <code>d3dx9_43.dll</code>, <code>openal32.dll</code>):</div>
            <div style="display:flex;flex-direction:column;gap:6px;margin-top:10px;">
              <div v-for="p in redistState.packages" :key="p.id" class="setting-row" style="background:var(--surface-row);padding:8px 11px;border-radius:var(--radius-sm);">
                <div>
                  <strong>{{ p.name }}</strong>
                  <span class="badge" :class="p.installed ? 'badge-emerald' : 'badge-rose'" style="margin-left:8px;">
                    {{ p.installed ? '✓ Installed' : 'Missing' }}
                  </span>
                  <span v-if="p.hasCachedInstaller" class="badge badge-cyan" style="margin-left:6px;">Local Installer Cached</span>
                  <div v-if="p.missingDlls?.length" style="font-size:11px;color:var(--text-rose);margin-top:2px;">Missing: {{ p.missingDlls.join(', ') }}</div>
                </div>
                <button class="btn btn-sm" :class="p.installed ? 'btn-cyan' : 'btn-emerald'" :disabled="busy" @click="installRedist(p.id)">
                  {{ p.installed ? 'Reinstall / Repair' : '1-Click Install' }}
                </button>
              </div>
            </div>
          </div>

          <div class="card">
            <div class="card-title">
              <span>PE Binary Import Table DLL Preflight Scanner</span>
              <button class="btn btn-sm btn-cyan" @click="pickExeForDllScan">Browse Game .EXE</button>
            </div>
            <div class="card-sub">Inspects any game executable's PE32/PE32+ Import Directory to verify every required DLL exists in the game folder or Windows System32/SysWOW64:</div>
            <div class="toolbar" style="margin-top:8px;">
              <input class="input" v-model="dllScanPath" placeholder="C:\Games\MyGame\Game.exe or Game Folder" style="flex:1;" />
              <button class="btn btn-sm btn-emerald" :disabled="busy || !dllScanPath.trim()" @click="runDllPreflight">Scan PE Imports</button>
            </div>
            <div v-if="dllScanResult" style="margin-top:10px;background:var(--bg-panel);border:1px solid var(--border);border-radius:var(--radius-sm);padding:10px;font-size:12px;">
              <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;">
                <strong :style="{ color: dllScanResult.healthy ? 'var(--text-emerald)' : 'var(--text-rose)' }">{{ dllScanResult.message }}</strong>
                <span v-if="dllScanResult.architecture" class="badge badge-sky">{{ dllScanResult.architecture }}</span>
              </div>
              <div v-if="dllScanResult.missingDlls?.length" style="color:var(--text-rose);margin-bottom:6px;">
                Missing DLLs: <strong>{{ dllScanResult.missingDlls.join(', ') }}</strong>
              </div>
              <div v-if="dllScanResult.importedDlls?.length" style="font-size:11px;color:var(--text-muted);font-family:Consolas,monospace;">
                Verified Imports ({{ dllScanResult.importedCount }}): {{ dllScanResult.importedDlls.join(' • ') }}
              </div>
            </div>
          </div>
        </div>

        <!-- ==================== TAB 4: HEADLESS EPIC (LEGENDARY) ==================== -->
        <div v-else-if="activeTab === 'legendary'">
          <div class="card accent-indigo" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Headless Epic Games Store Client (Legendary CLI — 0 MB Epic Launcher Bloat)</span>
              <span class="badge" :class="legState.installed ? 'badge-emerald' : 'badge-amber'">
                {{ legState.installed ? (legState.signedIn ? `Signed In: ${legState.epicDisplayName || 'Epic Account'}` : 'Legendary Ready (Sign In Optional)') : 'Legendary Not Found' }}
              </span>
            </div>
            <div class="card-sub">
              Binary: <code>{{ legState.exePath || 'Not detected' }}</code> • Download, update, and launch your Epic Games directly into <code>{{ store.dash?.profile?.primaryGameVault || 'Games Vault' }}</code> without starting EpicGamesLauncher!
            </div>
            <div class="toolbar" style="margin-top:10px;">
              <button v-if="!legState.installed" class="btn btn-sm btn-emerald" :disabled="busy" @click="installLegendaryCli">1-Click Install Official Legendary CLI</button>
              <button class="btn btn-sm btn-cyan" @click="openExternalUrl(legState.epicLoginUrl)">1. Open Epic Authorization Code Page</button>
              <input class="input" v-model="legAuthCode" placeholder="2. Paste authorizationCode (or full JSON) here..." style="flex:1;" />
              <button class="btn btn-sm btn-emerald" :disabled="busy || !legAuthCode.trim()" @click="submitLegendaryAuth">Sign In Headlessly</button>
              <button class="btn btn-sm btn-indigo" :disabled="legLoadingGames || !legState.installed" @click="fetchLegendaryGames">
                {{ legLoadingGames ? 'Loading...' : 'Load Owned Epic Games' }}
              </button>
            </div>
          </div>

          <div v-if="legGames.length" class="card">
            <div class="card-title"><span>Owned Epic Games via Legendary ({{ legGames.length }})</span></div>
            <div style="max-height:44vh;overflow-y:auto;display:flex;flex-direction:column;gap:5px;margin-top:8px;">
              <div v-for="g in legGames" :key="g.appName" class="setting-row" style="background:var(--surface-row);padding:6px 10px;border-radius:var(--radius-sm);">
                <div>
                  <strong>{{ g.title }}</strong>
                  <span class="badge badge-indigo" style="margin-left:6px;">{{ g.appName }}</span>
                </div>
                <div class="btn-row">
                  <button class="btn btn-sm btn-cyan" @click="runLegendaryGameAction(g, 'install')">Install to Vault</button>
                  <button class="btn btn-sm btn-emerald" @click="runLegendaryGameAction(g, 'launch')">Direct Launch</button>
                </div>
              </div>
            </div>
          </div>
        </div>

        <!-- ==================== TAB 5: AUTO POST-EXIT SAVE SYNC & MEMORY CARDS ==================== -->
        <div v-else-if="activeTab === 'saves'">
          <div class="card accent-amber" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Automated Post-Exit Save Versioning &amp; Cloud/Folder Mirror</span>
              <button class="btn btn-sm btn-emerald" @click="saveSaveSyncSettings">Save Config</button>
            </div>
            <div class="card-sub">Automatically snapshots changed PC saves &amp; Console Emulator memory cards every time you close a game, with SHA-256 deduplication and 1-click timeline restore:</div>
            <div class="grid-2" style="gap:10px;margin-top:8px;">
              <label class="setting-row">
                <span>Auto-Snapshot Saves When Any Game Exits</span>
                <input type="checkbox" v-model="saveSync.config.autoBackupOnGameExit" />
              </label>
              <label class="setting-row">
                <span>Include Emulator Memory Cards (PCSX2, RPCS3, Dolphin, RetroArch…)</span>
                <input type="checkbox" v-model="saveSync.config.includeEmulatorSaves" />
              </label>
              <label class="setting-row">
                <span>Max Versioned Snapshots Kept Per Game</span>
                <input type="number" min="2" max="50" class="input" v-model.number="saveSync.config.maxSnapshotsPerGame" style="width:80px;" />
              </label>
              <div class="setting-row">
                <span>Local Vault: <code style="font-size:11px;">{{ saveSync.config.localVaultDir }}</code></span>
              </div>
            </div>
            <div class="toolbar" style="margin-top:8px;">
              <input class="input" v-model="saveSync.config.cloudMirrorFolder" placeholder="Optional Cloud / NAS / OneDrive / Google Drive Mirror Folder..." style="flex:1;" />
              <button class="btn btn-sm btn-cyan" @click="pickCloudMirrorFolder">Pick Cloud Mirror Folder</button>
            </div>
            <div v-if="saveSync.emulatorSaveRoots?.length" style="margin-top:8px;display:flex;gap:5px;flex-wrap:wrap;">
              <span style="font-size:11px;color:var(--text-muted);">Detected Emulator Save Folders:</span>
              <span v-for="(er, idx) in saveSync.emulatorSaveRoots" :key="idx" class="badge badge-teal">{{ er.item2 || er.label || er.Item2 }}</span>
            </div>
          </div>

          <div class="card">
            <div class="card-title">
              <span>Point-in-Time Save Timeline ({{ saveSync.totalSnapshots }} Snapshots across {{ saveSync.totalTrackedGames }} Games)</span>
            </div>
            <div class="toolbar" style="margin-top:8px;">
              <select v-model="manualSaveGameId" class="select" style="flex:1;">
                <option value="">Select an installed game to snapshot right now...</option>
                <option v-for="g in store.games.filter(x => x.isInstalled !== false).slice(0, 300)" :key="g.id" :value="g.id">{{ g.name }} ({{ g.source }})</option>
              </select>
              <button class="btn btn-sm btn-emerald" :disabled="busy || !manualSaveGameId" @click="manualSnapshotSelectedGame">+ Snapshot Saves Now</button>
            </div>

            <div v-if="saveSync.snapshots?.length" style="margin-top:10px;max-height:36vh;overflow-y:auto;display:flex;flex-direction:column;gap:6px;">
              <div v-for="s in saveSync.snapshots" :key="s.id" class="setting-row" style="background:var(--surface-row);padding:7px 10px;border-radius:var(--radius-sm);">
                <div>
                  <strong>{{ s.gameName }}</strong>
                  <span class="badge badge-amber" style="margin-left:6px;">{{ s.createdIso }}</span>
                  <span class="badge badge-amber" style="margin-left:5px;">{{ fmtBytes(s.sizeBytes) }}</span>
                  <span class="badge badge-sky" style="margin-left:5px;">{{ s.trigger }}</span>
                  <span v-if="s.mirrorZipPath" class="badge badge-emerald" style="margin-left:5px;">Cloud Mirrored</span>
                </div>
                <div class="btn-row">
                  <button class="btn btn-sm btn-amber" :disabled="busy" @click="restoreSavePoint(s.id)">Restore This Point</button>
                  <button class="btn btn-sm btn-rose" :disabled="busy" title="Delete snapshot" @click="deleteSavePoint(s.id)">Delete</button>
                </div>
              </div>
            </div>
            <div v-else style="margin-top:8px;font-size:12px;color:var(--text-muted);">No save snapshots yet — play and exit any game (or click Snapshot Saves Now above) to record your first restore point.</div>
          </div>
        </div>

        <!-- ==================== TAB 6: SOUVENIRS, SCREENSHOTS & RETROACHIEVEMENTS ==================== -->
        <div v-else-if="activeTab === 'souvenirs'">
          <div class="card accent-gold" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Achievement "Souvenirs" Auto-Capture &amp; RetroAchievements.org</span>
              <div class="btn-row">
                <button class="btn btn-sm btn-cyan" @click="snapNow">📸 Snap Screenshot Now (Ctrl+Alt+P)</button>
                <button class="btn btn-sm btn-emerald" @click="saveRaConfig">Save Settings</button>
              </div>
            </div>
            <div class="grid-2" style="gap:10px;margin-top:8px;">
              <label class="setting-row">
                <span>Auto-Capture "Souvenir" Screenshot on Every Achievement Unlock</span>
                <input type="checkbox" v-model="raCfg.autoCaptureSouvenirs" />
              </label>
              <div class="toolbar">
                <input class="input" v-model="raCfg.username" placeholder="RetroAchievements Username" style="flex:1;" />
                <input type="password" class="input" v-model="raKeyInput" placeholder="RetroAchievements Web API Key" style="flex:1;" />
                <button class="btn btn-sm btn-gold" @click="loadRaSummary">Check RA</button>
              </div>
            </div>
            <div v-if="raSummary?.ok && raSummary?.configured !== false" style="margin-top:8px;font-size:12px;color:var(--text-gold);">
              RetroAchievements: <strong>{{ raSummary.user }}</strong> • {{ raSummary.totalPoints }} pts ({{ raSummary.totalTruePoints }} hardcore) • Rank #{{ raSummary.rank || 'N/A' }}
            </div>
          </div>

          <div class="card">
            <div class="card-title">
              <span>In-Game Screenshots &amp; Achievement Souvenirs Gallery ({{ shotsState.items?.length || 0 }})</span>
              <label style="font-size:12px;display:flex;align-items:center;gap:5px;cursor:pointer;">
                <input type="checkbox" v-model="souvenirsOnly" @change="loadScreenshots" /> Show Achievement Souvenirs Only ({{ shotsState.souvenirsCount }})
              </label>
            </div>
            <div v-if="shotsState.items?.length" style="display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:10px;margin-top:10px;">
              <div v-for="sh in shotsState.items" :key="sh.id" class="card" style="padding:8px;">
                <img :src="shotImgUrl(sh.id)" :alt="sh.gameName" style="width:100%;aspect-ratio:16/9;object-fit:cover;border-radius:var(--radius-sm);border:1px solid var(--border);" loading="lazy" />
                <div style="margin-top:6px;font-size:12px;font-weight:700;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ sh.gameName }}</div>
                <div v-if="sh.isSouvenir" style="font-size:11px;color:var(--text-gold);">🏆 {{ sh.achievementTitle }}</div>
                <div style="display:flex;justify-content:space-between;align-items:center;margin-top:4px;font-size:10.5px;color:var(--text-muted);">
                  <span>{{ sh.capturedIso }}</span>
                  <button class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="removeShot(sh.id)" title="Delete Screenshot"><BreezeIcon name="x" :size="12" /></button>
                </div>
              </div>
            </div>
            <div v-else style="margin-top:8px;font-size:12px;color:var(--text-muted);">No screenshots captured yet — click <strong>Snap Screenshot Now</strong> or unlock any in-game achievement!</div>
          </div>
        </div>

        <!-- ==================== TAB 7: CSS THEME STORE & GAMER PROFILE SHOWCASE ==================== -->
        <div v-else-if="activeTab === 'themes'">
          <div class="card accent-violet" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Hydra Custom CSS Theme Store &amp; Live Style Injector</span>
              <button class="btn btn-sm btn-emerald" @click="saveCustomCss(false)">Apply Live CSS</button>
            </div>
            <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(215px,1fr));gap:8px;margin-top:8px;">
              <div
                v-for="pr in themesState.presets"
                :key="pr.id"
                class="card"
                style="padding:10px;cursor:pointer;"
                :style="{ borderColor: themesState.activePresetId === pr.id ? 'var(--emerald)' : 'var(--border)' }"
                @click="selectThemePreset(pr.id)"
              >
                <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
                  <strong style="font-size:12.5px;">{{ pr.name }}</strong>
                  <span v-if="themesState.activePresetId === pr.id" class="badge badge-emerald">Active</span>
                  <button v-else-if="!pr.isBuiltIn" class="btn btn-sm btn-rose" style="padding:1px 5px;" @click.stop="deleteUserPreset(pr.id)" title="Remove Item"><BreezeIcon name="x" :size="12" /></button>
                </div>
                <div style="font-size:11px;color:var(--text-muted);margin-top:4px;">{{ pr.description }}</div>
              </div>
            </div>

            <div style="margin-top:10px;">
              <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:4px;">Custom CSS Override (live-injected into app DOM — override <code>--bg-oled</code>, <code>--bg-card</code>, <code>--accent</code>, glass blur, fonts, etc.):</div>
              <textarea class="input" v-model="themesState.customCss" rows="4" placeholder=":root { /* custom CSS rules */ }" style="width:100%;font-family:Consolas,monospace;font-size:11.5px;"></textarea>
              <div class="toolbar" style="margin-top:6px;">
                <input class="input" v-model="newPresetName" placeholder="Save custom CSS as new preset name..." style="flex:1;" />
                <button class="btn btn-sm btn-purple" :disabled="!newPresetName.trim()" @click="saveCustomCss(true)">+ Save Preset</button>
              </div>
            </div>
          </div>

          <div v-if="profileData" class="card accent-emerald">
            <div class="card-title">
              <span>Gamer Profile Showcase &amp; Personal Game Reviews</span>
              <div class="btn-row">
                <button class="btn btn-sm btn-cyan" @click="exportProfileHtml">Export Shareable HTML Profile Card</button>
                <button class="btn btn-sm btn-emerald" @click="saveProfileSettings">Save Profile</button>
              </div>
            </div>
            <div class="toolbar" style="margin-top:8px;flex-wrap:wrap;">
              <input class="input" v-model="profileData.profile.avatarEmoji" style="width:60px;text-align:center;font-size:18px;" title="Avatar Emoji" />
              <input class="input" v-model="profileData.profile.displayName" placeholder="Gamer Handle" style="width:190px;font-weight:700;" />
              <input class="input" v-model="profileData.profile.tagline" placeholder="Profile Tagline / Rig Specs" style="flex:1;min-width:190px;" />
              <select class="select" v-model="profileData.profile.favoriteGameId" style="max-width:230px;" title="Featured / Favorite Showcase Game">
                <option value="">Featured Favorite Game (Optional)…</option>
                <option v-for="g in store.games.slice(0, 400)" :key="`fav-${g.id}`" :value="g.id">{{ g.name }}</option>
              </select>
            </div>

            <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(130px,1fr));gap:8px;margin-top:10px;">
              <div class="card" style="padding:10px;text-align:center;">
                <div style="font-size:20px;font-weight:800;color:var(--text-emerald);">{{ profileData.stats.totalGames }}</div>
                <div style="font-size:11px;color:var(--text-muted);">Total Games</div>
              </div>
              <div class="card" style="padding:10px;text-align:center;">
                <div style="font-size:20px;font-weight:800;color:var(--text-cyan);">{{ profileData.stats.installedGames }}</div>
                <div style="font-size:11px;color:var(--text-muted);">Installed Ready</div>
              </div>
              <div class="card" style="padding:10px;text-align:center;">
                <div style="font-size:20px;font-weight:800;color:var(--text-gold);">{{ profileData.stats.totalPlaytimeHours }} h</div>
                <div style="font-size:11px;color:var(--text-muted);">Total Playtime</div>
              </div>
              <div class="card" style="padding:10px;text-align:center;">
                <div style="font-size:20px;font-weight:800;color:var(--text-amber);">{{ profileData.stats.souvenirsUnlocked }}</div>
                <div style="font-size:11px;color:var(--text-muted);">Souvenirs</div>
              </div>
              <div class="card" style="padding:10px;text-align:center;">
                <div style="font-size:20px;font-weight:800;color:var(--text-purple);">{{ profileData.stats.reviewsWritten }}</div>
                <div style="font-size:11px;color:var(--text-muted);">Reviews</div>
              </div>
            </div>

            <div style="margin-top:12px;padding-top:10px;border-top:1px solid var(--border);">
              <strong style="font-size:12.5px;">Write a Personal Game Review</strong>
              <div class="toolbar" style="margin-top:6px;">
                <select v-model="reviewGameId" class="select" style="flex:2;">
                  <option value="">Choose game to review...</option>
                  <option v-for="g in store.games.slice(0, 400)" :key="g.id" :value="g.id">{{ g.name }}</option>
                </select>
                <label style="font-size:12px;">Score: <input type="number" min="1" max="10" class="input" v-model.number="reviewScore" style="width:58px;" /> /10</label>
                <label style="font-size:12px;display:flex;align-items:center;gap:4px;"><input type="checkbox" v-model="reviewRec" /> Recommended</label>
                <button class="btn btn-sm btn-emerald" :disabled="!reviewGameId" @click="submitPersonalReview">Publish Review</button>
              </div>
              <textarea class="input" v-model="reviewText" rows="2" placeholder="Your review notes, HDR/performance impressions, favorite moments..." style="width:100%;margin-top:6px;font-size:12px;"></textarea>

              <div v-if="profileData.profile.reviews?.length" style="margin-top:10px;display:flex;flex-direction:column;gap:6px;">
                <div v-for="rv in profileData.profile.reviews" :key="rv.gameId" style="background:var(--surface-row);padding:8px 10px;border-radius:var(--radius-sm);font-size:12px;">
                  <div style="display:flex;justify-content:space-between;">
                    <strong>{{ rv.gameName }}</strong>
                    <span class="badge" :class="rv.recommended ? 'badge-emerald' : 'badge-rose'">{{ rv.scoreOutOf10 }}/10 • {{ rv.recommended ? 'Recommended' : 'Not Rec' }}</span>
                  </div>
                  <div v-if="rv.reviewText" style="color:var(--text-muted);margin-top:3px;">{{ rv.reviewText }}</div>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>
