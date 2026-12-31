<script setup>
import { ref, computed, watch, onMounted } from 'vue';
import { store, TOKEN, api, notify, loadGames, openExternalUrl } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  embedded: { type: Boolean, default: false },
  defaultTab: { type: String, default: 'emulators' },
  allowedTabs: { type: Array, default: () => [] }
});
const isTabAllowed = (id) => !props.allowedTabs?.length || props.allowedTabs.includes(id);

const activeTab = ref(props.defaultTab || 'add'); // add | emulators | cloud | scripts | sessions | backup
const loading = ref(false);
const overview = ref(null);
const busy = ref(false);

// 1. Add Custom Game / UWP State
const customForm = ref(emptyCustomGame());
const uwpApps = ref([]);
const uwpLoading = ref(false);
const uwpFilter = ref('');

function emptyCustomGame() {
  return {
    id: '',
    name: '',
    launchKind: 'exe',
    targetPath: '',
    installDir: '',
    workingDir: '',
    arguments: '',
    source: 'PC',
    platform: 'PC (Windows)',
    developer: '',
    releaseYear: 0,
    genres: '',
    tags: '',
    coverArt: '',
    heroArt: '',
    summary: ''
  };
}

// 2. Emulators & ROM Scanner State
const selectedEmu = ref(null);
const emuForm = ref({ id: '', name: '', platformsLabel: '', exePath: '', defaultArgs: '"{ImagePath}"', extensionsCsv: '', isCustom: false });
const romFolderForm = ref({
  id: '',
  folderPath: '',
  platform: 'PlayStation 2',
  emulatorId: 'pcsx2',
  retroArchCore: '',
  extensionsCsv: ''
});
const romScanning = ref(false);

const PLATFORM_OPTIONS = [
  'PlayStation 2', 'PlayStation 3', 'PlayStation 4', 'PlayStation 1', 'PSP', 'PS Vita',
  'Nintendo Switch', 'Nintendo Wii U', 'Nintendo Wii', 'GameCube', 'Nintendo 64',
  'SNES', 'NES', 'Nintendo 3DS', 'Nintendo DS', 'Game Boy Advance', 'Game Boy / GBC',
  'Xbox 360', 'Original Xbox', 'Sega Genesis', 'Sega Saturn', 'Dreamcast',
  'Arcade', 'PC Engine', 'ScummVM / Classic PC', 'MS-DOS'
];

// 3. Global Settings & Cloud Sync State
const settingsForm = ref({
  globalPreLaunchScript: '',
  globalPostLaunchScript: '',
  globalPostExitScript: '',
  autoCloseStoreClients: false,
  closeEpic: true,
  closeEa: true,
  closeUbisoft: true,
  closeGog: true,
  closeBattleNet: false,
  closeAmazon: true,
  autoCloseGraceSec: 12,
  mergeDuplicatesByDefault: true,
  playniteRetired: false,
  playniteMigratedAt: '',
  steamId64: '',
  steamWebApiKey: '',
  lastSteamCloudSyncAt: '',
  lastSteamCloudCount: 0
});
const cloudSyncBusy = ref(false);
const retireBusy = ref(false);

async function toggleRetirePlaynite(retire) {
  retireBusy.value = true;
  try {
    const r = await api('/api/playnite-parity/retire-playnite', { retire });
    notify(r?.message || 'Updated Playnite background state.', !r?.ok);
    if (r?.ok) {
      store.artCacheRev++;
      await Promise.all([loadOverview(), loadGames(true)]);
    }
  } finally {
    retireBusy.value = false;
  }
}

// 4. Sessions & Backups
const sessionsList = ref([]);
const activeLiveSessions = ref([]);

const filteredUwpApps = computed(() => {
  const q = uwpFilter.value.trim().toLowerCase();
  if (!q) return uwpApps.value;
  return uwpApps.value.filter(a => `${a.name} ${a.packageFamily}`.toLowerCase().includes(q));
});

async function loadOverview() {
  loading.value = true;
  try {
    const r = await api('/api/playnite-parity/overview');
    if (r?.ok) {
      overview.value = r;
      if (r.settings) settingsForm.value = { ...settingsForm.value, ...r.settings };
      sessionsList.value = r.playtime?.sessions || [];
      activeLiveSessions.value = r.playtime?.activeSessions || [];
    }
  } finally {
    loading.value = false;
  }
}

onMounted(() => {
  if (props.embedded) {
    activeTab.value = props.defaultTab || props.allowedTabs?.[0] || 'emulators';
    loadOverview();
  }
});

watch(() => props.defaultTab, dt => {
  if (props.embedded && dt) activeTab.value = dt;
});

watch(() => store.playniteModal?.open, open => {
  if (props.embedded) return;
  if (open) {
    activeTab.value = store.playniteModal.tab || 'add';
    customForm.value = emptyCustomGame();
    if (store.playniteModal.prefillPath) {
      const p = store.playniteModal.prefillPath;
      customForm.value.targetPath = p;
      customForm.value.launchKind = /^https?:\/\/|^[a-z0-9.+-]+:\/\//i.test(p) ? 'url' : 'exe';
      customForm.value.name = store.playniteModal.prefillName || p.split(/[\\/]/).pop().replace(/\.[^.]+$/, '');
      if (customForm.value.launchKind === 'exe' && p.includes('\\')) {
        customForm.value.installDir = p.slice(0, p.lastIndexOf('\\'));
        customForm.value.workingDir = customForm.value.installDir;
      }
    }
    loadOverview();
  }
});

function closeModal() {
  store.playniteModal.open = false;
}

async function pickLocalFile(title, filter, onPicked) {
  const r = await api('/api/playnite-parity/pick-file', { title, filter });
  if (r?.ok && r.path) onPicked(r.path);
}

async function pickLocalFolder(title, initialDir, onPicked) {
  const r = await api('/api/setup/pick-folder', { title, initialDir: initialDir || '' });
  if (r?.ok && r.path) onPicked(r.path);
}

function onTargetPicked(path) {
  customForm.value.targetPath = path;
  if (!customForm.value.name) {
    customForm.value.name = path.split(/[\\/]/).pop().replace(/\.[^.]+$/, '');
  }
  const slash = Math.max(path.lastIndexOf('\\'), path.lastIndexOf('/'));
  if (slash > 0 && !customForm.value.installDir) {
    customForm.value.installDir = path.slice(0, slash);
    customForm.value.workingDir = customForm.value.installDir;
  }
}

async function saveCustomGame() {
  busy.value = true;
  try {
    const r = await api('/api/playnite-parity/custom-games/save', customForm.value);
    notify(r?.message || 'Saved custom game!', !r?.ok);
    if (r?.ok) {
      customForm.value = emptyCustomGame();
      store.artCacheRev++;
      await Promise.all([loadOverview(), loadGames(true)]);
    }
  } finally {
    busy.value = false;
  }
}

function editExistingCustom(cg) {
  customForm.value = {
    id: cg.id,
    name: cg.name || '',
    launchKind: cg.launchKind || 'exe',
    targetPath: cg.targetPath || '',
    installDir: cg.installDir || '',
    workingDir: cg.workingDir || '',
    arguments: cg.arguments || '',
    source: cg.source || 'PC',
    platform: cg.platform || 'PC (Windows)',
    developer: cg.developer || '',
    releaseYear: cg.releaseYear || 0,
    genres: (cg.genres || []).join(', '),
    tags: (cg.tags || []).join(', '),
    coverArt: cg.coverArt || '',
    heroArt: cg.heroArt || '',
    summary: cg.summary || ''
  };
}

async function removeCustomGame(id) {
  const r = await api('/api/playnite-parity/custom-games/delete', { id });
  notify(r?.message || 'Removed.', !r?.ok);
  if (r?.ok) await Promise.all([loadOverview(), loadGames(true)]);
}

async function scanUwp() {
  uwpLoading.value = true;
  try {
    const r = await api('/api/playnite-parity/uwp-apps');
    if (r?.ok) uwpApps.value = r.apps || [];
  } finally {
    uwpLoading.value = false;
  }
}

async function quickAddUwp(app) {
  const r = await api('/api/playnite-parity/custom-games/save', {
    name: app.name,
    launchKind: 'uwp',
    targetPath: app.appUserModelId,
    installDir: app.installDir || '',
    source: 'Microsoft Store',
    platform: 'PC (UWP)'
  });
  notify(r?.message || `Added ${app.name}!`, !r?.ok);
  if (r?.ok) await Promise.all([loadOverview(), loadGames(true)]);
}

// Emulators & ROMs
function openEmuEditor(e) {
  selectedEmu.value = e;
  emuForm.value = {
    id: e?.id || '',
    name: e?.name || '',
    platformsLabel: e?.platformsLabel || 'Custom Console',
    exePath: e?.exePath || '',
    defaultArgs: e?.defaultArgs || '"{ImagePath}"',
    extensionsCsv: (e?.defaultExtensions || []).join(', '),
    isCustom: e ? !!e.isCustom : true
  };
}

async function saveEmuProfile() {
  busy.value = true;
  try {
    const r = await api('/api/playnite-parity/emulators/save', emuForm.value);
    notify(r?.message || 'Saved emulator profile.', !r?.ok);
    if (r?.ok) {
      selectedEmu.value = null;
      await Promise.all([loadOverview(), loadGames(true)]);
    }
  } finally {
    busy.value = false;
  }
}

async function addRomFolderAndScan() {
  if (!romFolderForm.value.folderPath.trim()) {
    notify('Select a ROM directory first.', true);
    return;
  }
  romScanning.value = true;
  try {
    const r = await api('/api/playnite-parity/roms/folder', { action: 'save', ...romFolderForm.value });
    notify(r?.message || 'Scanned ROMs!', !r?.ok);
    if (r?.ok) {
      romFolderForm.value.folderPath = '';
      await Promise.all([loadOverview(), loadGames(true)]);
    }
  } finally {
    romScanning.value = false;
  }
}

async function removeRomFolder(id) {
  romScanning.value = true;
  try {
    const r = await api('/api/playnite-parity/roms/folder', { action: 'delete', id });
    notify(r?.message || 'Removed ROM folder.', !r?.ok);
    await Promise.all([loadOverview(), loadGames(true)]);
  } finally {
    romScanning.value = false;
  }
}

async function rescanAllRoms() {
  romScanning.value = true;
  try {
    const r = await api('/api/playnite-parity/roms/scan', {});
    notify(r?.message || 'ROM scan complete!', !r?.ok);
    await Promise.all([loadOverview(), loadGames(true)]);
  } finally {
    romScanning.value = false;
  }
}

// Cloud Sync & Global Settings
async function syncSteamCloud() {
  cloudSyncBusy.value = true;
  try {
    const r = await api('/api/playnite-parity/cloud-sync', {
      steamId64: settingsForm.value.steamId64,
      steamWebApiKey: settingsForm.value.steamWebApiKey
    });
    notify(r?.message || 'Cloud sync finished.', !r?.ok);
    await Promise.all([loadOverview(), loadGames(true)]);
  } finally {
    cloudSyncBusy.value = false;
  }
}

async function saveGlobalSettings() {
  busy.value = true;
  try {
    const r = await api('/api/playnite-parity/settings', settingsForm.value);
    notify(r?.message || 'Saved global Playnite Studio settings!', !r?.ok);
    if (r?.ok) await loadOverview();
  } finally {
    busy.value = false;
  }
}

// Backups & Export
async function createBackupNow() {
  busy.value = true;
  try {
    const r = await api('/api/playnite-parity/backups/create', {});
    notify(r?.message || 'Backup created!', !r?.ok);
    await loadOverview();
  } finally {
    busy.value = false;
  }
}

async function restoreBackup(zipPath) {
  busy.value = true;
  try {
    const r = await api('/api/playnite-parity/backups/restore', { zipPath });
    notify(r?.message || 'Backup restored!', !r?.ok);
    if (r?.ok) {
      store.artCacheRev++;
      await Promise.all([loadOverview(), loadGames(true)]);
    }
  } finally {
    busy.value = false;
  }
}

async function pickAndRestoreBackup() {
  await pickLocalFile('Select UCC Library Backup (.zip)', 'ZIP Archives (*.zip)|*.zip', path => restoreBackup(path));
}

function downloadExport(fmt) {
  const url = `/api/playnite-parity/export?format=${encodeURIComponent(fmt)}&token=${encodeURIComponent(TOKEN)}`;
  window.open(url, '_blank');
  notify(`Exporting full Games Library as .${fmt.toUpperCase()}...`);
}

function fmtDur(sec) {
  const s = Number(sec || 0);
  if (s < 60) return `${s}s`;
  const m = Math.round(s / 60);
  if (m < 60) return `${m} min`;
  return `${(s / 3600).toFixed(1)} hrs`;
}
</script>

<template>
  <div v-if="embedded || store.playniteModal?.open" :class="embedded ? '' : 'modal-backdrop'" @click.self="!embedded && closeModal()">
    <div :class="embedded ? '' : 'modal-box wide'" :style="embedded ? '' : 'max-width:1040px;'">
      <div v-if="!embedded" style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:12px;flex-wrap:wrap;">
        <div>
          <h2 style="font-size:17px;font-weight:800;">Playnite Studio Hub — Standalone Games, Emulators, Scripts, Sessions &amp; Backups</h2>
          <div style="font-size:11.8px;color:var(--text-muted);">
            100% standalone native game-manager engine — works with or without Playnite installed.
          </div>
        </div>
        <button class="btn btn-sm btn-rose" @click="closeModal" title="Close"><BreezeIcon name="x" :size="14" /></button>
      </div>

      <!-- Sub-Navigation Tabs -->
      <div v-if="!embedded || allowedTabs.length !== 1" class="btn-row" style="margin-bottom:14px;flex-wrap:wrap;">
        <button v-if="isTabAllowed('add')" class="btn btn-sm btn-emerald" :class="activeTab === 'add' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'add'">
          <BreezeIcon name="plus" :size="12" /> Add Custom Game / UWP ({{ overview?.customGames?.length || 0 }})
        </button>
        <button v-if="isTabAllowed('emulators')" class="btn btn-sm btn-purple" :class="activeTab === 'emulators' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'emulators'">
          <BreezeIcon name="gamepad" :size="12" /> 21 Emulators &amp; ROMs ({{ overview?.romCount || 0 }} ROMs)
        </button>
        <button v-if="isTabAllowed('cloud')" class="btn btn-sm btn-indigo" :class="activeTab === 'cloud' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'cloud'">
          <BreezeIcon name="database" :size="12" /> Standalone Store &amp; Cloud Sync
        </button>
        <button v-if="isTabAllowed('scripts')" class="btn btn-sm btn-cyan" :class="activeTab === 'scripts' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'scripts'">
          <BreezeIcon name="sliders" :size="12" /> Global Scripts &amp; Auto-Close Clients
        </button>
        <button v-if="isTabAllowed('sessions')" class="btn btn-sm btn-amber" :class="activeTab === 'sessions' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'sessions'">
          <BreezeIcon name="activity" :size="12" /> Playtime &amp; Session Log ({{ overview?.playtime?.totalSessionsCount || 0 }})
        </button>
        <button v-if="isTabAllowed('backup')" class="btn btn-sm btn-teal" :class="activeTab === 'backup' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'backup'">
          <BreezeIcon name="download" :size="12" /> Library .ZIP Backup &amp; Export
        </button>
      </div>

      <!-- TAB 1: MANUAL ADD GAME / SHORTCUT / UWP -->
      <div v-if="activeTab === 'add'">
        <div class="card accent-emerald" style="margin-bottom:12px;">
          <div class="card-title">
            <span>{{ customForm.id ? `Editing Custom Game: ${customForm.name}` : 'Add Custom Game, Modded Launcher, Shortcut, URL, or UWP App' }}</span>
            <button v-if="customForm.id" class="btn btn-sm btn-cyan" @click="customForm = emptyCustomGame()">+ New Entry</button>
          </div>
          <div class="card-sub">Tip: You can also drag-and-drop any <code>.exe</code>, <code>.lnk</code>, or <code>.bat</code> directly onto the Games Library grid!</div>

          <div class="grid-2" style="gap:10px;margin-bottom:10px;">
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">Game Title *</label>
              <input class="input" v-model="customForm.name" placeholder="e.g. S.T.A.L.K.E.R. Anomaly GAMMA" style="width:100%;" />
            </div>
            <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;">
              <div>
                <label style="font-size:11.5px;color:var(--text-muted);">Launch Kind</label>
                <select class="select" v-model="customForm.launchKind" style="width:100%;">
                  <option value="exe">Executable / .bat / .lnk</option>
                  <option value="uwp">Microsoft Store / UWP App</option>
                  <option value="url">URL / Store Protocol URI</option>
                  <option value="script">PowerShell Script (.ps1)</option>
                </select>
              </div>
              <div>
                <label style="font-size:11.5px;color:var(--text-muted);">Store / Source Badge</label>
                <input class="input" v-model="customForm.source" placeholder="PC / Modpack / GOG" style="width:100%;" />
              </div>
            </div>
          </div>

          <div style="margin-bottom:10px;">
            <label style="font-size:11.5px;color:var(--text-muted);">
              {{ customForm.launchKind === 'uwp' ? 'UWP AppUserModelId (e.g. Microsoft.MinecraftUWP_8wekyb3d8bbwe!App)' : (customForm.launchKind === 'url' ? 'Target URL / Protocol URI' : 'Executable / Shortcut Path *') }}
            </label>
            <div class="btn-row">
              <input class="input" v-model="customForm.targetPath" placeholder="D:\Games\MyGame\Game.exe" style="flex:1;" />
              <button v-if="customForm.launchKind === 'exe' || customForm.launchKind === 'script'" class="btn btn-sm btn-cyan" @click="pickLocalFile('Select Game Executable or Shortcut', 'Executables & Shortcuts (*.exe;*.bat;*.cmd;*.lnk;*.ps1)|*.exe;*.bat;*.cmd;*.lnk;*.ps1|All Files (*.*)|*.*', onTargetPicked)">
                Browse…
              </button>
            </div>
          </div>

          <div class="grid-2" style="gap:10px;margin-bottom:10px;">
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">Install Folder</label>
              <div class="btn-row">
                <input class="input" v-model="customForm.installDir" placeholder="D:\Games\MyGame" style="flex:1;" />
                <button class="btn btn-sm btn-cyan" @click="pickLocalFolder('Select Install Folder', customForm.installDir, p => { customForm.installDir = p; if (!customForm.workingDir) customForm.workingDir = p; })">Folder…</button>
              </div>
            </div>
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">CLI Launch Arguments (Optional)</label>
              <input class="input" v-model="customForm.arguments" placeholder="-dx12 -skipintro -fullscreen" style="width:100%;" />
            </div>
          </div>

          <div class="grid-2" style="gap:10px;margin-bottom:10px;">
            <div style="display:grid;grid-template-columns:1fr 100px;gap:8px;">
              <div>
                <label style="font-size:11.5px;color:var(--text-muted);">Developer</label>
                <input class="input" v-model="customForm.developer" placeholder="Studio Name" style="width:100%;" />
              </div>
              <div>
                <label style="font-size:11.5px;color:var(--text-muted);">Year</label>
                <input type="number" class="input" v-model.number="customForm.releaseYear" placeholder="2024" style="width:100%;" />
              </div>
            </div>
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">Genres (comma-separated)</label>
              <input class="input" v-model="customForm.genres" placeholder="Action, RPG, Open World" style="width:100%;" />
            </div>
          </div>

          <div class="grid-2" style="gap:10px;margin-bottom:10px;">
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">Cover Poster Image (URL or Local File)</label>
              <div class="btn-row">
                <input class="input" v-model="customForm.coverArt" placeholder="https://... or C:\covers\cover.jpg" style="flex:1;" />
                <button class="btn btn-sm btn-cyan" @click="pickLocalFile('Select Cover Image', 'Images (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp', p => customForm.coverArt = p)">Image…</button>
              </div>
            </div>
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">Hero / Background Banner (URL or Local File)</label>
              <div class="btn-row">
                <input class="input" v-model="customForm.heroArt" placeholder="https://... or C:\covers\hero.jpg" style="flex:1;" />
                <button class="btn btn-sm btn-cyan" @click="pickLocalFile('Select Hero Image', 'Images (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp', p => customForm.heroArt = p)">Image…</button>
              </div>
            </div>
          </div>

          <div class="btn-row">
            <button class="btn btn-emerald" :disabled="busy" @click="saveCustomGame">
              {{ busy ? 'Saving...' : (customForm.id ? 'Update Custom Game' : '+ Add Game to Library') }}
            </button>
            <button class="btn btn-indigo" :disabled="uwpLoading" @click="scanUwp">
              {{ uwpLoading ? 'Scanning Windows Apps...' : 'Scan Installed Microsoft Store / UWP Apps' }}
            </button>
          </div>
        </div>

        <!-- Installed UWP Picker -->
        <div v-if="uwpApps.length" class="card accent-indigo" style="margin-bottom:12px;">
          <div class="card-title">
            <span>Installed Microsoft Store / UWP Packages ({{ filteredUwpApps.length }})</span>
            <input class="input" v-model="uwpFilter" placeholder="Filter UWP apps..." style="width:220px;padding:3px 8px;font-size:11.5px;" />
          </div>
          <div style="max-height:175px;overflow-y:auto;display:grid;grid-template-columns:repeat(auto-fill,minmax(260px,1fr));gap:6px;">
            <div v-for="app in filteredUwpApps" :key="app.appUserModelId" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:6px 9px;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;">
              <div style="min-width:0;flex:1;">
                <div style="font-size:12px;font-weight:700;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="app.name">{{ app.name }}</div>
                <div style="font-size:10px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ app.packageFamily }}</div>
              </div>
              <button class="btn btn-sm btn-emerald" @click="quickAddUwp(app)">+ Add</button>
            </div>
          </div>
        </div>

        <!-- Existing Manually Added Games -->
        <div v-if="overview?.customGames?.length" class="card accent-indigo">
          <div class="card-title"><span>Your Manually Added Games ({{ overview.customGames.length }})</span></div>
          <div style="display:flex;flex-direction:column;gap:6px;max-height:185px;overflow-y:auto;">
            <div v-for="cg in overview.customGames" :key="cg.id" style="display:flex;justify-content:space-between;align-items:center;gap:8px;padding:6px 10px;background:var(--surface-row);border-radius:7px;">
              <div style="min-width:0;flex:1;">
                <strong>{{ cg.name }}</strong>
                <span class="badge badge-cyan" style="margin-left:6px;">{{ cg.source }} • {{ cg.launchKind.toUpperCase() }}</span>
                <div style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ cg.targetPath }}</div>
              </div>
              <div class="btn-row">
                <button class="btn btn-sm btn-cyan" @click="editExistingCustom(cg)">Edit</button>
                <button class="btn btn-sm btn-rose" @click="removeCustomGame(cg.id)">Delete</button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- TAB 2: CONSOLE EMULATORS & AUTOMATED ROM SCANNER -->
      <div v-else-if="activeTab === 'emulators'">
        <div class="card accent-purple" style="margin-bottom:12px;">
          <div class="card-title">
            <span>Automated Console ROM Folder Importer ({{ overview?.romCount || 0 }} ROMs Indexed)</span>
            <button class="btn btn-sm btn-cyan" :disabled="romScanning" @click="rescanAllRoms">
              {{ romScanning ? 'Scanning...' : '↻ Rescan All ROM Folders' }}
            </button>
          </div>
          <div class="card-sub">
            Point to any ROM folder (<code>.iso</code>, <code>.chd</code>, <code>.rvz</code>, <code>.nsp</code>, <code>.xci</code>, <code>.wua</code>, <code>.sfc</code>, <code>.gba</code>, <code>.nds</code>, <code>.z64</code>, RPCS3 <code>EBOOT.BIN</code>) — Ultimate Control Center strips dump tags, fetches artwork, and adds every ROM as a 1-click playable card in your Games Library!
          </div>

          <div style="display:grid;grid-template-columns:1.5fr 1fr 1fr;gap:8px;margin-bottom:8px;">
            <div class="btn-row">
              <input class="input" v-model="romFolderForm.folderPath" placeholder="D:\ROMs\PS2" style="flex:1;" />
              <button class="btn btn-sm btn-indigo" @click="pickLocalFolder('Select ROM Directory', romFolderForm.folderPath, p => romFolderForm.folderPath = p)">Browse…</button>
            </div>
            <select class="select" v-model="romFolderForm.platform">
              <option v-for="pl in PLATFORM_OPTIONS" :key="pl" :value="pl">{{ pl }}</option>
            </select>
            <select class="select" v-model="romFolderForm.emulatorId">
              <option v-for="e in (overview?.emulators || [])" :key="e.id" :value="e.id">
                {{ e.name }}{{ e.installed ? ' (Installed ✓)' : '' }}
              </option>
            </select>
          </div>
          <div class="btn-row" style="margin-bottom:8px;">
            <input v-if="romFolderForm.emulatorId === 'retroarch'" class="input" v-model="romFolderForm.retroArchCore" placeholder="Optional RetroArch core DLL (e.g. bsnes_libretro.dll — auto-mapped if blank)" style="flex:1;" />
            <input class="input" v-model="romFolderForm.extensionsCsv" placeholder="Optional custom extensions (leave blank for emulator defaults)" style="flex:1;" />
            <button class="btn btn-emerald" :disabled="romScanning" @click="addRomFolderAndScan">+ Add ROM Folder &amp; Scan</button>
          </div>

          <div v-if="overview?.romFolders?.length" style="display:flex;flex-direction:column;gap:5px;margin-top:8px;">
            <div v-for="rf in overview.romFolders" :key="rf.id" style="display:flex;justify-content:space-between;align-items:center;gap:8px;padding:6px 10px;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;font-size:12px;">
              <div>
                <strong>{{ rf.platform }}</strong> → <code>{{ rf.folderPath }}</code>
                <span class="badge badge-purple" style="margin-left:6px;">{{ rf.emulatorId }}</span>
                <span class="badge badge-emerald" style="margin-left:4px;">{{ rf.lastCount }} ROMs</span>
              </div>
              <button class="btn btn-sm btn-rose" @click="removeRomFolder(rf.id)">Remove</button>
            </div>
          </div>
        </div>

        <!-- Emulator Profile Editor Drawer -->
        <div v-if="selectedEmu !== null" class="card accent-cyan" style="margin-bottom:12px;">
          <div class="card-title">
            <span>Configure Emulator: {{ emuForm.name || 'Custom Emulator' }}</span>
            <button class="btn btn-sm btn-amber" @click="selectedEmu = null">Cancel</button>
          </div>
          <div class="grid-2" style="gap:8px;margin-bottom:8px;">
            <div v-if="emuForm.isCustom">
              <label style="font-size:11.5px;color:var(--text-muted);">Emulator Name</label>
              <input class="input" v-model="emuForm.name" placeholder="My Custom Emulator" style="width:100%;" />
            </div>
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">Executable Path (.exe)</label>
              <div class="btn-row">
                <input class="input" v-model="emuForm.exePath" placeholder="D:\Emulators\PCSX2\pcsx2-qt.exe" style="flex:1;" />
                <button class="btn btn-sm btn-cyan" @click="pickLocalFile('Select Emulator Executable', 'Executables (*.exe)|*.exe', p => emuForm.exePath = p)">Browse…</button>
              </div>
            </div>
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">CLI Launch Template (<code>{ImagePath}</code>, <code>{ImageDir}</code>, <code>{ImageNameNoExt}</code>)</label>
              <input class="input" v-model="emuForm.defaultArgs" style="width:100%;font-family:Consolas,monospace;" />
            </div>
          </div>
          <button class="btn btn-sm btn-emerald" :disabled="busy" @click="saveEmuProfile">Save Emulator Profile</button>
        </div>

        <!-- 21 Built-In Emulator Profiles Grid -->
        <div class="card accent-indigo">
          <div class="card-title">
            <span>Built-In Console Emulator Profiles ({{ overview?.installedEmulatorsCount || 0 }} / {{ overview?.emulators?.length || 21 }} Configured)</span>
            <button class="btn btn-sm btn-purple" @click="openEmuEditor(null)">+ Add Custom Emulator</button>
          </div>
          <div style="max-height:270px;overflow-y:auto;display:grid;grid-template-columns:repeat(auto-fill,minmax(290px,1fr));gap:8px;">
            <div v-for="e in (overview?.emulators || [])" :key="e.id" style="padding:8px 10px;background:var(--surface-row);border:1px solid var(--border);border-radius:8px;display:flex;flex-direction:column;justify-content:space-between;gap:6px;">
              <div>
                <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
                  <strong style="font-size:12.5px;">{{ e.name }}</strong>
                  <span class="badge" :class="e.installed ? 'badge-emerald' : 'badge-amber'">{{ e.installed ? 'Ready ✓' : 'Set Path / Download' }}</span>
                </div>
                <div style="font-size:11px;color:var(--text-cyan);margin-top:2px;">{{ e.platformsLabel }}</div>
                <div v-if="e.exePath" style="font-size:10.5px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;margin-top:2px;" :title="e.exePath">{{ e.exePath }}</div>
              </div>
              <div class="btn-row">
                <button class="btn btn-sm btn-cyan" @click="openEmuEditor(e)">Configure Path / Args</button>
                <button v-if="e.officialUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(e.officialUrl)">Official Site</button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- TAB 3: STANDALONE MULTI-STORE & CLOUD SYNC (ZERO PLAYNITE REQUIRED) -->
      <div v-else-if="activeTab === 'cloud'">
        <div class="card accent-emerald" style="margin-bottom:12px;">
          <div class="card-title">
            <span>Background Playnite Retirement &amp; Standalone Vault Migration</span>
            <span class="badge" :class="settingsForm.playniteRetired ? 'badge-emerald' : 'badge-amber'">
              {{ settingsForm.playniteRetired ? 'Playnite Retired • 0 MB Background RAM' : 'Playnite Background Active' }}
            </span>
          </div>
          <div style="font-size:12px;color:var(--text-muted);line-height:1.55;margin-bottom:10px;">
            Permanently migrates all Playnite cloud records (Epic, Ubisoft, GOG &amp; Steam), cover/hero/logo artwork, Epic CDN art index, and <code>SuccessStory</code> achievements into Ultimate Control Center's standalone vault, turns off Playnite tray/auto-start, and prevents display/couch scripts from spawning Playnite (~635 MB RAM saved).
            <span v-if="settingsForm.playniteMigratedAt" style="color:var(--text-emerald);"> • Migrated {{ settingsForm.playniteMigratedAt }}</span>
          </div>
          <div class="btn-row">
            <button class="btn btn-emerald" :disabled="retireBusy" @click="toggleRetirePlaynite(true)">
              {{ retireBusy ? 'Migrating & Closing Playnite...' : (settingsForm.playniteRetired ? '↻ Re-Sync Vault & Ensure Playnite Closed' : 'Migrate All Data & Retire Background Playnite (~635 MB RAM)') }}
            </button>
            <button v-if="settingsForm.playniteRetired" class="btn btn-sm btn-cyan" :disabled="retireBusy" @click="toggleRetirePlaynite(false)">
              Re-Enable Playnite Integration
            </button>
          </div>
        </div>

        <div class="card accent-indigo" style="margin-bottom:12px;">
          <div class="card-title">
            <span>100% Standalone Multi-Store Scanners (Active Automatically)</span>
            <span class="badge badge-emerald">10 Native Store Importers Active</span>
          </div>
          <div style="font-size:12px;color:var(--text-muted);line-height:1.6;">
            Ultimate Control Center directly scans local manifests, SQLite databases, and Windows registries for:
            <strong style="color:var(--text-main);">Steam</strong> (<code>libraryfolders.vdf</code>),
            <strong style="color:var(--text-main);">Epic Games</strong> (<code>*.item</code>),
            <strong style="color:var(--text-main);">GOG Galaxy</strong> (<code>galaxy-2.0.db</code> installed + owned cloud &amp; Registry),
            <strong style="color:var(--text-main);">Heroic</strong> (Legendary / GOG / Nile),
            <strong style="color:var(--text-main);">EA App</strong>,
            <strong style="color:var(--text-main);">Ubisoft Connect</strong>,
            <strong style="color:var(--text-main);">Battle.net</strong>,
            <strong style="color:var(--text-main);">Amazon Games</strong> (<code>GameInstallInfo.sqlite</code> installed + owned cloud),
            <strong style="color:var(--text-main);">Xbox / PC Game Pass</strong> (<code>MicrosoftGame.Config</code>),
            <strong style="color:var(--text-main);">Rockstar</strong>, and
            <strong style="color:var(--text-main);">itch.io</strong> (<code>butler.db</code>) — even on a PC where Playnite has never been installed!
          </div>
        </div>

        <div class="card accent-cyan">
          <div class="card-title">
            <span>Standalone Uninstalled Steam Cloud Library Sync</span>
            <span class="badge badge-cyan">{{ overview?.standaloneCloudCount || 0 }} Synced Standalone Cloud Titles</span>
          </div>
          <div class="card-sub">
            Pulls your entire owned uninstalled Steam Cloud library directly via your auto-detected <code>SteamID64</code> (public profile XML or optional Steam Web API Key for private profiles).
          </div>
          <div class="grid-2" style="gap:10px;margin-bottom:10px;">
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">17-Digit SteamID64 (Auto-Detected from Local Steam)</label>
              <input class="input" v-model="settingsForm.steamId64" placeholder="76561198000000000" style="width:100%;" />
            </div>
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">Optional Steam Web API Key (Only needed if Game Details are Private)</label>
              <input type="password" class="input" v-model="settingsForm.steamWebApiKey" placeholder="Optional — steamcommunity.com/dev/apikey" style="width:100%;" />
            </div>
          </div>
          <div class="btn-row">
            <button class="btn btn-emerald" :disabled="cloudSyncBusy" @click="syncSteamCloud">
              {{ cloudSyncBusy ? 'Syncing Steam Cloud...' : '↻ Sync Owned Steam Cloud Library Now' }}
            </button>
            <button class="btn btn-sm btn-indigo" @click="openExternalUrl('https://steamcommunity.com/dev/apikey')">Get Free Steam API Key</button>
            <span v-if="settingsForm.lastSteamCloudSyncAt" style="font-size:11.5px;color:var(--text-muted);">
              Last sync: {{ settingsForm.lastSteamCloudSyncAt }} ({{ settingsForm.lastSteamCloudCount }} games)
            </span>
          </div>
        </div>
      </div>

      <!-- TAB 4: GLOBAL SCRIPTS, DUPLICATE MERGING & AUTO-CLOSE LAUNCHERS -->
      <div v-else-if="activeTab === 'scripts'">
        <div class="card accent-cyan" style="margin-bottom:12px;">
          <div class="card-title"><span>Auto-Close Third-Party Store Clients &amp; Library Defaults</span></div>
          <div style="display:flex;flex-direction:column;gap:8px;font-size:12.5px;">
            <label style="display:flex;align-items:center;gap:8px;cursor:pointer;">
              <input type="checkbox" v-model="settingsForm.autoCloseStoreClients" />
              <strong>Automatically close third-party launcher clients after you exit the game</strong>
              <span style="font-size:11.2px;color:var(--text-muted);">(only closes clients that weren't already open before launching the game)</span>
            </label>
            <div v-if="settingsForm.autoCloseStoreClients" class="btn-row" style="padding-left:22px;flex-wrap:wrap;gap:12px;">
              <label><input type="checkbox" v-model="settingsForm.closeEpic" /> Epic Games</label>
              <label><input type="checkbox" v-model="settingsForm.closeEa" /> EA App</label>
              <label><input type="checkbox" v-model="settingsForm.closeUbisoft" /> Ubisoft Connect</label>
              <label><input type="checkbox" v-model="settingsForm.closeGog" /> GOG Galaxy</label>
              <label><input type="checkbox" v-model="settingsForm.closeAmazon" /> Amazon Games</label>
              <label><input type="checkbox" v-model="settingsForm.closeBattleNet" /> Battle.net</label>
              <label>Grace delay (sec): <input type="number" min="3" max="120" class="input" v-model.number="settingsForm.autoCloseGraceSec" style="width:64px;padding:2px 6px;" /></label>
            </div>
            <label style="display:flex;align-items:center;gap:8px;cursor:pointer;">
              <input type="checkbox" v-model="settingsForm.mergeDuplicatesByDefault" />
              <strong>Merge Multi-Store Duplicate Copies (<code>DuplicateHider</code>) by default in Games Library</strong>
            </label>
          </div>
        </div>

        <div class="card accent-indigo">
          <div class="card-title"><span>Global PowerShell Hooks (Run for Every Game — Exposes <code>$env:UCC_GAME_NAME</code>, <code>$env:UCC_GAME_DIR</code>, <code>$env:UCC_GAME_EXE</code>)</span></div>
          <div style="display:grid;gap:9px;">
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">Global Before Game Launch Script</label>
              <textarea class="input" rows="2" v-model="settingsForm.globalPreLaunchScript" placeholder="# Optional PowerShell commands run right before any game starts" style="width:100%;font-family:Consolas,monospace;font-size:11.5px;"></textarea>
            </div>
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">Global After Game Process Starts Script</label>
              <textarea class="input" rows="2" v-model="settingsForm.globalPostLaunchScript" placeholder="# Optional PowerShell commands run once game process is live" style="width:100%;font-family:Consolas,monospace;font-size:11.5px;"></textarea>
            </div>
            <div>
              <label style="font-size:11.5px;color:var(--text-muted);">Global After Game Exits Script</label>
              <textarea class="input" rows="2" v-model="settingsForm.globalPostExitScript" placeholder="# Optional PowerShell commands run automatically when game closes" style="width:100%;font-family:Consolas,monospace;font-size:11.5px;"></textarea>
            </div>
          </div>
          <div class="btn-row" style="margin-top:10px;">
            <button class="btn btn-emerald" :disabled="busy" @click="saveGlobalSettings">Save Global Library &amp; Script Settings</button>
          </div>
        </div>
      </div>

      <!-- TAB 5: LIVE PLAYTIME & SESSION HISTORY (GAMEACTIVITY PARITY) -->
      <div v-else-if="activeTab === 'sessions'">
        <div v-if="activeLiveSessions.length" class="card accent-emerald" style="margin-bottom:12px;">
          <div class="card-title"><span>Live Active Gaming Session</span></div>
          <div v-for="a in activeLiveSessions" :key="a.gameId" style="font-size:12.5px;">
            <strong style="color:var(--text-emerald);">● {{ a.gameName }}</strong> ({{ a.source }}) — Running for <strong>{{ fmtDur(a.runningSec) }}</strong>
          </div>
        </div>

        <div class="card accent-indigo">
          <div class="card-title">
            <span>Timestamped Gaming Session History (<code>GameActivity</code> Engine — Auto-Tracks Steam, DRM-Free, GOG, Epic &amp; Emulators)</span>
            <button class="btn btn-sm btn-cyan" @click="loadOverview"><BreezeIcon name="refresh" :size="12" /> Refresh</button>
          </div>
          <div v-if="!sessionsList.length" style="font-size:12px;color:var(--text-muted);padding:10px 0;">
            No completed sessions logged in the new native session tracker yet — launch any game or emulator ROM and Ultimate Control Center will automatically record exact start/end timestamps, playtime duration, AVG FPS, 1% Low, and peak GPU temperature!
          </div>
          <div v-else style="max-height:340px;overflow-y:auto;">
            <table style="width:100%;border-collapse:collapse;font-size:12px;">
              <thead>
                <tr style="text-align:left;color:var(--text-muted);border-bottom:1px solid var(--border);">
                  <th style="padding:6px;">Game</th>
                  <th style="padding:6px;">Store</th>
                  <th style="padding:6px;">Started</th>
                  <th style="padding:6px;">Duration</th>
                  <th style="padding:6px;">Telemetry</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="s in sessionsList" :key="s.sessionId" style="border-bottom:1px solid var(--border-subtle);">
                  <td style="padding:6px;font-weight:700;">{{ s.gameName }}</td>
                  <td style="padding:6px;"><span class="badge badge-indigo">{{ s.source }}</span></td>
                  <td style="padding:6px;color:var(--text-muted);">{{ s.startIso }}</td>
                  <td style="padding:6px;color:var(--text-cyan);font-weight:700;">{{ fmtDur(s.durationSec) }}</td>
                  <td style="padding:6px;color:var(--text-emerald);">
                    <span v-if="s.avgFps > 0">{{ s.avgFps }} FPS (1% {{ s.onePctLow || '–' }})</span>
                    <span v-if="s.maxGpuTempC > 0"> • {{ s.maxGpuTempC }}°C</span>
                    <span v-if="!s.avgFps && !s.maxGpuTempC" style="color:var(--text-dim);">Tracked</span>
                  </td>
                </tr>
              </tbody>
            </table>
          </div>
        </div>
      </div>

      <!-- TAB 6: LIBRARY BACKUP, RESTORE & EXPORT -->
      <div v-else-if="activeTab === 'backup'">
        <div class="card accent-teal" style="margin-bottom:12px;">
          <div class="card-title">
            <span>1-Click Portable Library Data Backup &amp; Export</span>
            <span class="badge badge-teal">{{ overview?.backups?.backupDir || 'SaveBackups' }}</span>
          </div>
          <div class="card-sub">
            Snapshots all custom game edits, uploaded cover/hero/logo artwork, custom games, emulator &amp; ROM profiles, playtime sessions, journals, collections, taste weights, and per-game Auto-Tune recipes into a portable <code>.zip</code> archive.
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-emerald" :disabled="busy" @click="createBackupNow">
              <BreezeIcon name="download" :size="13" /> {{ busy ? 'Creating Backup...' : 'Create Library Backup (.ZIP) Now' }}
            </button>
            <button class="btn btn-cyan" :disabled="busy" @click="pickAndRestoreBackup">Restore from .ZIP File…</button>
            <button class="btn btn-indigo" @click="downloadExport('csv')">Export Full Library (.CSV)</button>
            <button class="btn btn-purple" @click="downloadExport('json')">Export Full Library (.JSON)</button>
          </div>
        </div>

        <div class="card accent-indigo">
          <div class="card-title"><span>Saved Library Backups ({{ overview?.backups?.backups?.length || 0 }})</span></div>
          <div v-if="!(overview?.backups?.backups?.length)" style="font-size:12px;color:var(--text-muted);">
            No library backups created yet. Click <strong>Create Library Backup (.ZIP) Now</strong> above to create your first snapshot.
          </div>
          <div v-else style="display:flex;flex-direction:column;gap:6px;max-height:240px;overflow-y:auto;">
            <div v-for="b in overview.backups.backups" :key="b.fullPath" style="display:flex;justify-content:space-between;align-items:center;gap:8px;padding:7px 10px;background:var(--surface-row);border:1px solid var(--border);border-radius:7px;font-size:12px;">
              <div>
                <strong>{{ b.fileName }}</strong>
                <span class="badge badge-teal" style="margin-left:6px;">{{ b.sizeMb }} MB</span>
                <span style="color:var(--text-muted);margin-left:8px;">{{ b.createdAt }}</span>
              </div>
              <button class="btn btn-sm btn-amber" :disabled="busy" @click="restoreBackup(b.fullPath)">Restore This Snapshot</button>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>
