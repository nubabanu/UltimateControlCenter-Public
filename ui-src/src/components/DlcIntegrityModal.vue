<script setup>
import { ref, computed, watch, onMounted } from 'vue';
import { store, api, notify, openExternalUrl } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  embedded: { type: Boolean, default: false },
  defaultTab: { type: String, default: 'free-dlcs' },
  allowedTabs: { type: Array, default: () => [] }
});
const embeddedTab = ref(props.defaultTab || props.allowedTabs?.[0] || 'free-dlcs');
const isTabAllowed = (id) => !props.allowedTabs?.length || props.allowedTabs.includes(id);

const activeTab = computed({
  get: () => props.embedded ? embeddedTab.value : (store.dlcModalTab || store.dlcModal?.tab || 'free-dlcs'),
  set: (v) => {
    if (props.embedded) embeddedTab.value = v;
    else {
      store.dlcModalTab = v;
      if (store.dlcModal) store.dlcModal.tab = v;
    }
  }
});

const busy = ref(false);

// Tab 0: Per-Game Multi-Store & Local Engine DLC Inspector
const selectedExplorerGameId = ref('');
const explorerResult = ref(null);

// Tab 1: Library-Wide Official Free DLC Claimer
const maxScanGames = ref(60);
const freeScanResult = ref(null);

// Tab 2: Deep Authenticode DLL Signature & Anti-Cheat Safety Guard
const selectedAuditGameId = ref('');
const customAuditDir = ref('');
const auditResult = ref(null);

// Tab 3: Per-Depot & Optional DLC Disk-Space Analyzer
const selectedDepotGameId = ref('');
const depotResult = ref(null);

// Tab 4: Official Paradox Interactive Playset, Owned-DLC Toggle & Launcher v2 Repair
const paradoxState = ref({ paradoxDocsFound: false, launcherV2Installed: false, gamesCount: 0, games: [] });
const activePdxFolder = ref('');

const installedGames = computed(() =>
  (store.games || []).filter(g => g.isInstalled !== false).slice().sort((a, b) => String(a.name || '').localeCompare(String(b.name || '')))
);

const selectedPdxGame = computed(() =>
  (paradoxState.value.games || []).find(g => g.folderName === activePdxFolder.value) || (paradoxState.value.games || [])[0] || null
);

function close() {
  store.dlcModal.open = false;
}

async function applyPrefillSelection() {
  const targetGameId = store.dlcModalGameId || store.dlcModal?.prefillGameId || (props.embedded && store.pendingNav?.gameId ? store.pendingNav.gameId : '');
  if (!props.embedded && store.dlcModalTab && store.dlcModal) {
    store.dlcModal.tab = store.dlcModalTab;
  }
  if (targetGameId) {
    selectedExplorerGameId.value = targetGameId;
    selectedAuditGameId.value = targetGameId;
    selectedDepotGameId.value = targetGameId;
    if (activeTab.value === 'game-explorer') await runPerGameDlcExplorer();
    else if (activeTab.value === 'anticheat') await runAntiCheatAudit();
    else if (activeTab.value === 'depots') await runDepotAnalyzer();
  }
}

async function loadInitial() {
  const r = await api('/api/dlc-integrity/paradox');
  if (r?.ok) {
    paradoxState.value = r;
    if (!activePdxFolder.value && r.games?.length) activePdxFolder.value = r.games[0].folderName;
  }
  await applyPrefillSelection();
}

onMounted(() => {
  if (props.embedded || store.dlcModal?.open) loadInitial();
});

watch(() => store.dlcModal?.open, (open) => {
  if (!props.embedded && open) loadInitial();
});

watch([() => store.dlcModalGameId, () => store.dlcModalTab], ([gid]) => {
  if ((props.embedded || store.dlcModal?.open) && gid) {
    applyPrefillSelection();
  }
});

// --- Tab 1: Free DLCs ---
async function scanFreeDlcs() {
  busy.value = true;
  try {
    const r = await api('/api/dlc-integrity/scan-free-dlcs', { maxGames: maxScanGames.value });
    freeScanResult.value = r;
    notify(r?.message || 'Free DLC scan finished.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function runPerGameDlcExplorer(force = false) {
  const g = installedGames.value.find(x => x.id === selectedExplorerGameId.value);
  if (!g) return;
  busy.value = true;
  try {
    const q = new URLSearchParams({
      title: g.name || '',
      steamAppId: String(g.steamAppId || ''),
      gameDir: g.dir || '',
      refresh: force ? '1' : '0'
    });
    explorerResult.value = await api(`/api/dlc-integrity/game-dlcs?${q.toString()}`);
  } finally {
    busy.value = false;
  }
}

async function toggleExplorerLocalDlc(pack, ecosystemHint = '') {
  const g = installedGames.value.find(x => x.id === selectedExplorerGameId.value);
  if (!g || !pack || busy.value) return;
  busy.value = true;
  try {
    const curEnabled = pack.enabled !== false && !pack.disabled;
    const rel = pack.relativePath || pack.infoFile || pack.manifestFile || String(pack.id || '');
    const r = await api('/api/dlc-integrity/toggle-local-dlc', {
      gameId: g.id,
      gameName: g.name || '',
      gameDir: g.dir || '',
      dlcId: String(pack.id || pack.appName || ''),
      dlcName: pack.name || pack.appName || '',
      ecosystem: pack.ecosystem || ecosystemHint || 'Local',
      relativePath: rel,
      filePath: pack.fullPath || pack.filePath || '',
      enabled: !curEnabled
    });
    notify(r?.message || `${!curEnabled ? 'Enabled' : 'Disabled'} local DLC '${pack.name || rel}'.`, !r?.ok);
    if (r?.ok) await runPerGameDlcExplorer(true);
  } finally {
    busy.value = false;
  }
}

async function claimFreeSteamDlc(item) {
  const r = await api('/api/dlc-integrity/claim-free-dlc', {
    dlcAppId: String(item.dlcAppId || item.appId || ''),
    store: item.store || 'Steam',
    storeUrl: item.storeUrl || item.installUri || ''
  });
  notify(r?.message || `Triggered official Free DLC claim for ${item.dlcName || item.name}!`, !r?.ok);
}

async function claimAllFreeSteamDlcs() {
  const steamIds = (freeScanResult.value?.items || [])
    .filter(it => !it.alreadyInstalled && (it.store || 'Steam') === 'Steam' && it.dlcAppId)
    .map(it => String(it.dlcAppId));
  if (!steamIds.length) { notify('No unclaimed Free Steam DLCs in current scan.', true); return; }
  busy.value = true;
  try {
    const r = await api('/api/dlc-integrity/claim-free-dlc-batch', { dlcAppIds: steamIds });
    notify(r?.message || `Triggered official claim for ${steamIds.length} Free Steam DLC(s)!`, !r?.ok);
  } finally {
    busy.value = false;
  }
}

// --- Tab 2: Anti-Cheat & Authenticode DLL Audit ---
async function pickCustomAuditFolder() {
  const r = await api('/api/playnite-parity/pick-folder', { title: 'Select Game Installation Folder to Audit' });
  if (r?.ok && r.path) {
    customAuditDir.value = r.path;
    selectedAuditGameId.value = '';
    await runAntiCheatAudit();
  }
}

async function runAntiCheatAudit() {
  const g = installedGames.value.find(x => x.id === selectedAuditGameId.value);
  const dir = g?.dir || customAuditDir.value.trim();
  if (!dir) { notify('Select an installed game or folder first.', true); return; }
  busy.value = true;
  try {
    const r = await api('/api/dlc-integrity/audit-dlls', {
      gameDir: dir,
      gameName: g?.name || '',
      steamAppId: String(g?.steamAppId || '')
    });
    auditResult.value = r;
    notify(r?.verdictText || r?.message || 'Audit completed.', r?.verdictLevel === 'danger');
  } finally {
    busy.value = false;
  }
}

async function toggleProxyQuarantine(mode) {
  if (!auditResult.value?.gameDir) return;
  busy.value = true;
  try {
    const r = await api('/api/dlc-integrity/proxy-quarantine', {
      gameDir: auditResult.value.gameDir,
      mode
    });
    if (r?.audit) auditResult.value = r.audit;
    notify(r?.message || 'Updated proxy DLLs.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

// --- Tab 3: Depot & Disk Bloat Analyzer ---
async function runDepotAnalyzer() {
  const g = installedGames.value.find(x => x.id === selectedDepotGameId.value);
  if (!g) return;
  busy.value = true;
  try {
    const q = new URLSearchParams({
      steamAppId: String(g.steamAppId || ''),
      gameDir: g.dir || '',
      gameName: g.name || ''
    });
    const r = await api(`/api/dlc-integrity/depots?${q.toString()}`);
    depotResult.value = r;
  } finally {
    busy.value = false;
  }
}

async function openLocalDir(dir) {
  if (!dir) return;
  await api('/api/setup/open-dir', { dir });
}

// --- Tab 4: Paradox Studio ---
async function toggleParadoxItem(folderName, kind, relativePath, enabled) {
  const r = await api('/api/dlc-integrity/paradox/toggle', {
    folderName,
    kind,
    relativePath,
    enabled
  });
  if (r?.state) paradoxState.value = r.state;
  notify(r?.message || 'Updated Paradox load order.', !r?.ok);
}

async function toggleAllParadoxItems(folderName, kind, enabled) {
  busy.value = true;
  try {
    const r = await api('/api/dlc-integrity/paradox/toggle-all', {
      folderName,
      kind,
      enabled
    });
    if (r?.state) paradoxState.value = r.state;
    notify(r?.message || `Updated all Paradox ${kind}s.`, !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function repairParadox(folderName = '') {
  busy.value = true;
  try {
    const r = await api('/api/dlc-integrity/paradox/repair', { folderName: folderName || null });
    if (r?.state) paradoxState.value = r.state;
    notify(r?.message || 'Paradox Launcher repair complete.', !r?.ok);
  } finally {
    busy.value = false;
  }
}
</script>

<template>
  <div v-if="embedded || store.dlcModal?.open" :class="embedded ? '' : 'modal-backdrop'" :style="embedded ? '' : 'z-index:1110;'" @click.self="!embedded && close()">
    <div :class="embedded ? 'card accent-indigo' : 'modal-box wide'" :style="embedded ? '' : 'max-width:1040px;max-height:89vh;display:flex;flex-direction:column;'">
      <div v-if="embedded" class="card-title" style="margin-bottom:8px;">
        <span>Official Free DLC Claimer, Anti-Cheat Authenticode Guard &amp; Paradox Studio</span>
        <span class="badge badge-indigo">100% Store Safe</span>
      </div>
      <div v-else style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:10px;flex-wrap:wrap;">
        <div>
          <h3 style="font-size:17px;font-weight:800;display:flex;align-items:center;gap:8px;">
            <BreezeIcon name="layers" :size="17" />
            <span>Official DLC, Free Add-Ons, Anti-Cheat Signature Guard &amp; Paradox Studio</span>
          </h3>
          <div style="font-size:11.5px;color:var(--text-muted);">
            100% Official Store Safe • Free DLC Claimer • WinVerifyTrust Authenticode DLL Verification • Depot Disk Bloat Analyzer • Paradox Playset &amp; Launcher v2 Repair
          </div>
        </div>
        <button class="btn btn-sm btn-rose" @click="close" title="Close (Esc)"><BreezeIcon name="x" :size="14" /></button>
      </div>

      <div v-if="!embedded || allowedTabs.length !== 1" class="btn-row" style="margin-bottom:12px;padding-bottom:8px;border-bottom:1px solid var(--border);flex-wrap:wrap;gap:6px;">
        <button v-if="isTabAllowed('game-explorer')" class="btn btn-sm btn-teal" :class="activeTab === 'game-explorer' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'game-explorer'">
          Per-Game Multi-Store DLC Explorer
        </button>
        <button v-if="isTabAllowed('free-dlcs')" class="btn btn-sm btn-emerald" :class="activeTab === 'free-dlcs' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'free-dlcs'">
          Official Free DLC Claimer
        </button>
        <button v-if="isTabAllowed('anticheat')" class="btn btn-sm btn-cyan" :class="activeTab === 'anticheat' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'anticheat'">
          Anti-Cheat &amp; Authenticode DLL Audit
        </button>
        <button v-if="isTabAllowed('depots')" class="btn btn-sm btn-amber" :class="activeTab === 'depots' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'depots'">
          Depot &amp; DLC Disk-Space Analyzer
        </button>
        <button v-if="isTabAllowed('paradox')" class="btn btn-sm btn-indigo" :class="activeTab === 'paradox' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'paradox'">
          Paradox Interactive Studio ({{ paradoxState.gamesCount }})
        </button>
      </div>

      <div style="overflow-y:auto;flex:1;padding-right:4px;">
        <!-- ==================== TAB 0: PER-GAME MULTI-STORE & LOCAL ENGINE DLC EXPLORER ==================== -->
        <div v-if="activeTab === 'game-explorer'">
          <div class="card accent-teal" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Per-Game Multi-Store &amp; Local Engine DLC Explorer (Steam • GOG • Epic / Legendary • EA / Frostbite • Ubisoft • Paradox)</span>
            </div>
            <div class="toolbar" style="margin-top:8px;">
              <select v-model="selectedExplorerGameId" class="select" style="flex:2;" @change="runPerGameDlcExplorer(false)">
                <option value="">Choose any installed game across any launcher or engine...</option>
                <option v-for="g in installedGames" :key="g.id" :value="g.id">{{ g.name }} ({{ g.source }})</option>
              </select>
              <button class="btn btn-sm btn-teal" :disabled="busy || !selectedExplorerGameId" @click="runPerGameDlcExplorer(true)">
                {{ busy ? 'Inspecting Stores & Folders...' : 'Inspect All DLCs & Local Packs' }}
              </button>
            </div>
          </div>

          <div v-if="explorerResult?.ok" class="card">
            <div class="card-title" style="flex-wrap:wrap;gap:6px;">
              <span>{{ explorerResult.title }} {{ explorerResult.steamAppId ? `(Steam #${explorerResult.steamAppId})` : '' }}</span>
              <div class="btn-row" style="flex-wrap:wrap;">
                <span class="badge badge-cyan">Steam Catalog: {{ explorerResult.summary?.totalSteamDlcs || 0 }} (Installed: {{ explorerResult.summary?.installedSteamDlcs || 0 }})</span>
                <span class="badge badge-purple">GOG: {{ explorerResult.summary?.localGogDlcsInstalled || 0 }} local / {{ explorerResult.summary?.gogCatalogDlcs || 0 }} store</span>
                <span class="badge badge-indigo">Epic/Legendary: {{ explorerResult.summary?.localEpicAddonsInstalled || 0 }} local</span>
                <span class="badge badge-amber">Engine/EA/Ubi/Paradox Packs: {{ explorerResult.summary?.localEnginePacksInstalled || 0 }}</span>
              </div>
            </div>

            <div v-if="explorerResult.localPacks?.length" style="margin-top:10px;">
              <strong style="font-size:12px;color:var(--text-amber);">Installed Local Engine, EA / Frostbite, Ubisoft &amp; Paradox DLC Packs ({{ explorerResult.localPacks.length }})</strong>
              <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(250px,1fr));gap:6px;margin-top:6px;max-height:200px;overflow-y:auto;">
                <div v-for="lp in explorerResult.localPacks" :key="lp.ecosystem + lp.id" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:6px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:6px;font-size:11.5px;">
                  <div style="min-width:0;flex:1;">
                    <div style="font-weight:700;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ lp.name }}</div>
                    <div style="font-size:10.5px;" :style="{ color: (lp.enabled === false || lp.disabled) ? 'var(--text-amber)' : 'var(--text-emerald)' }">
                      {{ (lp.enabled === false || lp.disabled) ? '⏸ Disabled' : '✓' }} {{ lp.ecosystem }} • {{ lp.relativePath }}
                    </div>
                  </div>
                  <button
                    class="btn btn-sm"
                    :class="(lp.enabled === false || lp.disabled) ? 'btn-emerald' : 'btn-amber'"
                    style="padding:2px 7px;font-size:10px;flex-shrink:0;"
                    :disabled="busy"
                    @click="toggleExplorerLocalDlc(lp, lp.ecosystem || 'Local')"
                  >{{ (lp.enabled === false || lp.disabled) ? 'Enable' : 'Disable' }}</button>
                </div>
              </div>
            </div>

            <div v-if="explorerResult.gog?.installedLocal?.length || explorerResult.epic?.installedAddons?.length" style="margin-top:10px;">
              <strong style="font-size:12px;color:var(--text-emerald);">Installed Local GOG &amp; Epic/Legendary Add-Ons</strong>
              <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(250px,1fr));gap:6px;margin-top:6px;">
                <div v-for="lg in (explorerResult.gog?.installedLocal || [])" :key="'g-' + lg.id" style="padding:6px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:6px;font-size:11.5px;">
                  <strong>{{ lg.name }}</strong>
                  <div style="font-size:10.5px;color:var(--text-emerald);">✓ GOG Local Manifest ({{ lg.infoFile }})</div>
                </div>
                <div v-for="ea in (explorerResult.epic?.installedAddons || [])" :key="'e-' + ea.appName" style="padding:6px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:6px;font-size:11.5px;">
                  <strong>{{ ea.name }}</strong>
                  <div style="font-size:10.5px;color:var(--text-cyan);">✓ {{ ea.source || 'Epic' }} ({{ ea.manifestFile }})</div>
                </div>
              </div>
            </div>

            <div v-if="explorerResult.steam?.items?.length" style="margin-top:10px;">
              <strong style="font-size:12px;color:var(--text-cyan);">Official Steam DLC Catalog ({{ explorerResult.steam.items.length }})</strong>
              <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(265px,1fr));gap:6px;margin-top:6px;max-height:280px;overflow-y:auto;">
                <div v-for="d in explorerResult.steam.items" :key="d.appId" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:6px 8px;background:var(--surface-row);border:1px solid var(--border);border-radius:6px;font-size:11.5px;">
                  <div style="min-width:0;flex:1;">
                    <div style="font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="d.name">{{ d.name }}</div>
                    <div style="font-size:10.5px;color:var(--text-muted);">
                      <span v-if="d.depotDetected" style="color:var(--text-emerald);font-weight:700;">✓ Installed</span>
                      <span v-else-if="d.isFree" style="color:var(--text-emerald);font-weight:700;">FREE</span>
                      <span v-else>{{ d.price || 'Store' }}</span>
                    </div>
                  </div>
                  <div class="btn-row" style="gap:4px;">
                    <button v-if="d.isFree && !d.depotDetected" class="btn btn-sm btn-emerald" @click="claimFreeSteamDlc({ store: 'Steam', dlcAppId: d.appId, dlcName: d.name })">Claim Free</button>
                    <button v-else class="btn btn-sm btn-indigo" @click="openExternalUrl(d.storeUrl)">Store</button>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </div>

        <!-- ==================== TAB 1: LIBRARY FREE DLC CLAIMER ==================== -->
        <div v-if="activeTab === 'free-dlcs'">
          <div class="card accent-emerald" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Library-Wide 1-Click Official Free DLC &amp; Add-On Finder</span>
              <div class="btn-row">
                <select v-model.number="maxScanGames" class="select" style="width:220px;">
                  <option :value="30">Top 30 Installed Games</option>
                  <option :value="60">Top 60 Installed Games</option>
                  <option :value="120">Top 120 Installed Games</option>
                  <option :value="500">All Installed Steam &amp; GOG Games</option>
                </select>
                <button class="btn btn-sm btn-emerald" :disabled="busy" @click="scanFreeDlcs">
                  {{ busy ? 'Scanning Official Store DLCs...' : 'Scan Installed Games for Free DLCs' }}
                </button>
              </div>
            </div>
            <div class="card-sub">
              Scans your installed Steam &amp; GOG games for 100% official Free Expansions, Free Character/Map Packs, HD Texture Packs, Free Soundtracks, and Mod Tools — checking local <code>appmanifest</code> depots and <code>goggame-*.info</code> manifests to see which ones you haven't installed yet!
            </div>
          </div>

          <div v-if="freeScanResult" class="card">
            <div class="card-title">
              <span>Found {{ freeScanResult.totalFreeDlcsFound }} Official Free DLCs ({{ freeScanResult.unclaimedFreeDlcsCount }} Ready to Claim / Install)</span>
              <button
                v-if="(freeScanResult.items || []).some(it => !it.alreadyInstalled && (it.store || 'Steam') === 'Steam')"
                class="btn btn-sm btn-emerald"
                :disabled="busy"
                @click="claimAllFreeSteamDlcs"
              >
                1-Click Claim All Free Steam DLCs
              </button>
            </div>
            <div v-if="freeScanResult.items?.length" style="max-height:52vh;overflow-y:auto;display:flex;flex-direction:column;gap:6px;margin-top:8px;">
              <div v-for="it in freeScanResult.items" :key="it.dlcAppId" class="setting-row" style="background:var(--surface-row);padding:7px 10px;border-radius:var(--radius-sm);">
                <div style="min-width:0;flex:1;">
                  <span class="badge" :class="it.store === 'GOG' ? 'badge-purple' : 'badge-cyan'" style="margin-right:5px;">{{ it.store || 'Steam' }}</span>
                  <span class="badge badge-indigo" style="margin-right:6px;">{{ it.parentGameName }}</span>
                  <strong>{{ it.dlcName }}</strong>
                  <span v-if="it.releaseDate" style="font-size:11px;color:var(--text-muted);margin-left:8px;">{{ it.releaseDate }}</span>
                </div>
                <div class="btn-row">
                  <span v-if="it.alreadyInstalled" class="badge badge-emerald">✓ Installed</span>
                  <button v-else class="btn btn-sm btn-emerald" @click="claimFreeSteamDlc(it)">{{ it.store === 'GOG' ? 'Claim Free on GOG' : '1-Click Official Install' }}</button>
                  <button class="btn btn-sm btn-indigo" @click="openExternalUrl(it.storeUrl)">Store</button>
                  <button v-if="it.store !== 'GOG'" class="btn btn-sm btn-indigo" @click="openExternalUrl(`https://steamdb.info/app/${it.dlcAppId}/`)">SteamDB</button>
                </div>
              </div>
            </div>
            <div v-else style="font-size:12px;color:var(--text-muted);margin-top:8px;">No uninstalled free DLCs found in the scanned batch.</div>
          </div>
        </div>

        <!-- ==================== TAB 2: ANTI-CHEAT & AUTHENTICODE DLL AUDIT ==================== -->
        <div v-else-if="activeTab === 'anticheat'">
          <div class="card accent-sky" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Cryptographic Authenticode Signature (<code>WinVerifyTrust</code>) &amp; Anti-Cheat Safety Guard</span>
              <button class="btn btn-sm btn-cyan" @click="pickCustomAuditFolder">Browse Any Folder</button>
            </div>
            <div class="card-sub">
              Verifies official Valve / Epic Games / Ubisoft digital signatures on <code>steam_api64.dll</code>, <code>EOSSDK-Win64-Shipping.dll</code>, and <code>uplay_r1/r2_loader.dll</code>, detects active proxy wrappers (<code>dxgi.dll</code>, <code>version.dll</code>, <code>winmm.dll</code>, <code>dinput8.dll</code>), and checks for EasyAntiCheat / BattlEye / EA AntiCheat before multiplayer!
            </div>
            <div class="toolbar" style="margin-top:8px;">
              <select v-model="selectedAuditGameId" class="select" style="flex:2;" @change="runAntiCheatAudit">
                <option value="">Choose an installed game to verify...</option>
                <option v-for="g in installedGames" :key="g.id" :value="g.id">{{ g.name }} ({{ g.source }})</option>
              </select>
              <button class="btn btn-sm btn-cyan" :disabled="busy || (!selectedAuditGameId && !customAuditDir)" @click="runAntiCheatAudit">
                {{ busy ? 'Verifying Signatures...' : 'Verify Signatures & Anti-Cheat' }}
              </button>
            </div>
          </div>

          <div v-if="auditResult?.ok" class="card">
            <div style="padding:10px 12px;border-radius:var(--radius-sm);background:var(--surface-row);margin-bottom:10px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
              <div>
                <strong :style="{ color: auditResult.verdictLevel === 'danger' ? 'var(--text-rose)' : (auditResult.verdictLevel === 'warning' ? 'var(--text-amber)' : 'var(--text-emerald)') }">
                  {{ auditResult.verdictText }}
                </strong>
                <div v-if="auditResult.antiCheats?.length" style="margin-top:4px;display:flex;gap:5px;flex-wrap:wrap;">
                  <span v-for="ac in auditResult.antiCheats" :key="ac" class="badge badge-amber">🛡 {{ ac }}</span>
                </div>
              </div>
              <div class="btn-row">
                <button v-if="auditResult.activeProxyCount > 0" class="btn btn-sm btn-amber" :disabled="busy" @click="toggleProxyQuarantine('quarantine')">
                  Quarantine Proxy Mods ({{ auditResult.activeProxyCount }})
                </button>
                <button v-if="auditResult.quarantinedProxyFiles?.length" class="btn btn-sm btn-emerald" :disabled="busy" @click="toggleProxyQuarantine('restore')">
                  Restore Offline Mods ({{ auditResult.quarantinedProxyFiles.length }})
                </button>
                <button v-if="auditResult.steamValidateUri" class="btn btn-sm btn-cyan" @click="openExternalUrl(auditResult.steamValidateUri)">
                  Official Steam Verify Files
                </button>
              </div>
            </div>

            <div class="grid-2" style="gap:10px;">
              <div class="card" style="padding:10px;">
                <strong style="font-size:12.5px;">Storefront SDK DLLs ({{ auditResult.sdkDlls?.length || 0 }})</strong>
                <div v-if="auditResult.sdkDlls?.length" style="margin-top:8px;display:flex;flex-direction:column;gap:6px;">
                  <div v-for="s in auditResult.sdkDlls" :key="s.relativePath" style="padding:6px 8px;background:var(--surface-row);border-radius:var(--radius-sm);font-size:11.5px;">
                    <div style="display:flex;justify-content:space-between;gap:6px;">
                      <strong>{{ s.fileName }}</strong>
                      <span class="badge" :class="s.signatureValid ? 'badge-emerald' : 'badge-rose'">
                        {{ s.signatureValid ? `✓ Signed: ${s.signer}` : '✕ UNSIGNED / MODIFIED' }}
                      </span>
                    </div>
                    <div style="color:var(--text-muted);font-family:Consolas,monospace;font-size:10.5px;margin-top:2px;">{{ s.relativePath }} ({{ s.sizeKb }} KB)</div>
                  </div>
                </div>
                <div v-else style="font-size:11.5px;color:var(--text-muted);margin-top:6px;">DRM-free or standalone executable (no storefront SDK DLLs in folder).</div>
              </div>

              <div class="card" style="padding:10px;">
                <strong style="font-size:12.5px;">Proxy / Sideload Wrapper DLLs ({{ auditResult.proxyDlls?.length || 0 }})</strong>
                <div v-if="auditResult.proxyDlls?.length" style="margin-top:8px;display:flex;flex-direction:column;gap:6px;">
                  <div v-for="p in auditResult.proxyDlls" :key="p.relativePath" style="padding:6px 8px;background:var(--surface-row);border-radius:var(--radius-sm);font-size:11.5px;">
                    <div style="display:flex;justify-content:space-between;gap:6px;">
                      <strong>{{ p.fileName }}</strong>
                      <span class="badge badge-gold">{{ p.modRole }}</span>
                    </div>
                    <div style="color:var(--text-muted);font-family:Consolas,monospace;font-size:10.5px;margin-top:2px;">{{ p.relativePath }} ({{ p.sizeKb }} KB • {{ p.signer }})</div>
                  </div>
                </div>
                <div v-else style="font-size:11.5px;color:var(--text-emerald);margin-top:6px;">0 proxy wrapper DLLs present — 100% pure vanilla folder.</div>
              </div>
            </div>
          </div>
        </div>

        <!-- ==================== TAB 3: DEPOT & DLC DISK-SPACE ANALYZER ==================== -->
        <div v-else-if="activeTab === 'depots'">
          <div class="card accent-amber" style="margin-bottom:12px;">
            <div class="card-title"><span>Per-Depot &amp; Optional DLC Disk-Space Analyzer</span></div>
            <div class="card-sub">Inspect exact Steam <code>InstalledDepots</code> sizes on disk and spot large optional 4K Texture Packs, Bonus Soundtracks/Artbooks, or foreign voiceover archives:</div>
            <div class="toolbar" style="margin-top:8px;">
              <select v-model="selectedDepotGameId" class="select" style="flex:1;" @change="runDepotAnalyzer">
                <option value="">Choose an installed game to inspect depots &amp; optional bloat...</option>
                <option v-for="g in installedGames" :key="g.id" :value="g.id">{{ g.name }} ({{ g.sizeGb || '?' }} GB)</option>
              </select>
              <button class="btn btn-sm btn-amber" :disabled="busy || !selectedDepotGameId" @click="runDepotAnalyzer">Analyze Disk Depots</button>
            </div>
          </div>

          <div v-if="depotResult?.ok" class="grid-2" style="gap:10px;">
            <div class="card">
              <div class="card-title">
                <span>Installed Steam Depots ({{ depotResult.totalDepotsCount }} • {{ depotResult.totalDepotsGb }} GB)</span>
                <button v-if="depotResult.steamPropertiesUri" class="btn btn-sm btn-cyan" @click="openExternalUrl(depotResult.steamPropertiesUri)">Manage in Steam</button>
              </div>
              <div v-if="depotResult.depots?.length" style="display:flex;flex-direction:column;gap:5px;margin-top:8px;">
                <div v-for="d in depotResult.depots" :key="d.depotId" class="setting-row" style="background:var(--surface-row);padding:6px 9px;border-radius:var(--radius-sm);font-size:12px;">
                  <div>
                    <strong>{{ d.label }}</strong>
                    <span class="badge badge-indigo" style="margin-left:6px;">Depot {{ d.depotId }}</span>
                  </div>
                  <div class="btn-row">
                    <span class="badge badge-gold">{{ d.sizeGb >= 0.1 ? `${d.sizeGb} GB` : `${d.sizeMb} MB` }}</span>
                    <button class="btn btn-sm btn-indigo" @click="openExternalUrl(d.steamDbDepotUrl)">SteamDB</button>
                  </div>
                </div>
              </div>
              <div v-else style="font-size:12px;color:var(--text-muted);margin-top:6px;">Non-Steam title or no local <code>appmanifest</code> depots found.</div>
            </div>

            <div class="card">
              <div class="card-title">
                <span>Optional DLC / Soundtrack / 4K / Language Folders ({{ depotResult.optionalPacksGb }} GB)</span>
              </div>
              <div v-if="depotResult.optionalPacks?.length" style="display:flex;flex-direction:column;gap:5px;margin-top:8px;">
                <div v-for="o in depotResult.optionalPacks" :key="o.fullPath" class="setting-row" style="background:var(--surface-row);padding:6px 9px;border-radius:var(--radius-sm);font-size:12px;">
                  <div style="min-width:0;flex:1;">
                    <strong style="word-break:break-all;">{{ o.name }}</strong>
                    <span class="badge badge-cyan" style="margin-left:6px;">{{ o.kind }}</span>
                  </div>
                  <div class="btn-row">
                    <span class="badge badge-amber">{{ o.sizeGb >= 0.1 ? `${o.sizeGb} GB` : `${o.sizeMb} MB` }}</span>
                    <button v-if="o.kind === 'folder'" class="btn btn-sm btn-cyan" @click="openLocalDir(o.fullPath)">Open</button>
                  </div>
                </div>
              </div>
              <div v-else style="font-size:12px;color:var(--text-emerald);margin-top:6px;">No oversized optional OST/Artbook/Voiceover bloat detected in game directory.</div>
            </div>
          </div>
        </div>

        <!-- ==================== TAB 4: OFFICIAL PARADOX INTERACTIVE STUDIO ==================== -->
        <div v-else-if="activeTab === 'paradox'">
          <div class="card accent-indigo" style="margin-bottom:12px;">
            <div class="card-title">
              <span>Official Paradox Interactive Playset, Owned-DLC Toggle &amp; Launcher v2 Repair</span>
              <button class="btn btn-sm btn-emerald" :disabled="busy" @click="repairParadox('')">
                🔧 1-Click Verify &amp; Repair Paradox Launcher v2 Locks
              </button>
            </div>
            <div class="card-sub">
              Safely manages <code>Documents\Paradox Interactive\*\dlc_load.json</code> &amp; inspects <code>launcher-v2.sqlite</code> playsets and stuck <code>knex_migrations_lock</code> entries (with automatic <code>.bak</code> backups — zero DRM modification):
            </div>
            <div v-if="paradoxState.games?.length" class="btn-row" style="margin-top:8px;flex-wrap:wrap;">
              <button
                v-for="pg in paradoxState.games"
                :key="pg.folderName"
                class="btn btn-sm btn-indigo"
                :class="selectedPdxGame?.folderName === pg.folderName ? 'tab-active' : 'tab-idle'"
                @click="activePdxFolder = pg.folderName"
              >
                {{ pg.folderName }}
                <span v-if="pg.migrationLocked" class="badge badge-rose" style="margin-left:4px;">Locked!</span>
              </button>
            </div>
          </div>

          <div v-if="selectedPdxGame" class="card">
            <div class="card-title">
              <span>{{ selectedPdxGame.folderName }} {{ selectedPdxGame.activePlaysetName ? `• Active Playset: ${selectedPdxGame.activePlaysetName}` : '' }}</span>
              <div class="btn-row">
                <span class="badge" :class="selectedPdxGame.isInstalledOnDisk ? 'badge-emerald' : 'badge-purple'">
                  {{ selectedPdxGame.isInstalledOnDisk ? 'Installed on Disk' : 'Docs Profile Found' }}
                </span>
                <button class="btn btn-sm btn-cyan" @click="openLocalDir(selectedPdxGame.docsDir)">Open Docs Folder</button>
                <button class="btn btn-sm btn-amber" :disabled="busy" @click="repairParadox(selectedPdxGame.folderName)">Repair This Game's Launcher DB</button>
              </div>
            </div>

            <div class="grid-2" style="gap:10px;margin-top:10px;">
              <div class="card" style="padding:10px;">
                <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
                  <strong style="font-size:12.5px;">Owned / Tracked DLCs in <code>dlc_load.json</code> ({{ selectedPdxGame.ownedDlcs?.length || 0 }})</strong>
                  <div v-if="selectedPdxGame.ownedDlcs?.length" class="btn-row">
                    <button class="btn btn-sm btn-emerald" :disabled="busy" @click="toggleAllParadoxItems(selectedPdxGame.folderName, 'dlc', true)">Enable All</button>
                    <button class="btn btn-sm btn-amber" :disabled="busy" @click="toggleAllParadoxItems(selectedPdxGame.folderName, 'dlc', false)">Disable All</button>
                  </div>
                </div>
                <div v-if="selectedPdxGame.ownedDlcs?.length" style="max-height:36vh;overflow-y:auto;margin-top:8px;display:flex;flex-direction:column;gap:5px;">
                  <label v-for="d in selectedPdxGame.ownedDlcs" :key="d.relativePath" style="display:flex;justify-content:space-between;align-items:center;gap:8px;padding:5px 8px;background:var(--surface-row);border-radius:var(--radius-sm);font-size:12px;cursor:pointer;">
                    <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ d.name }}</span>
                    <input type="checkbox" :checked="d.enabled" @change="toggleParadoxItem(selectedPdxGame.folderName, 'dlc', d.relativePath, $event.target.checked)" />
                  </label>
                </div>
                <div v-else style="font-size:11.5px;color:var(--text-muted);margin-top:6px;">All installed DLCs enabled by default (0 entries in <code>disabled_dlcs</code>).</div>
              </div>

              <div class="card" style="padding:10px;">
                <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
                  <strong style="font-size:12.5px;">SQLite Playset Mods ({{ selectedPdxGame.mods?.length || 0 }})</strong>
                  <div v-if="selectedPdxGame.mods?.length" class="btn-row">
                    <button class="btn btn-sm btn-emerald" :disabled="busy" @click="toggleAllParadoxItems(selectedPdxGame.folderName, 'mod', true)">Enable All</button>
                    <button class="btn btn-sm btn-amber" :disabled="busy" @click="toggleAllParadoxItems(selectedPdxGame.folderName, 'mod', false)">Disable All</button>
                  </div>
                </div>
                <div v-if="selectedPdxGame.mods?.length" style="max-height:36vh;overflow-y:auto;margin-top:8px;display:flex;flex-direction:column;gap:5px;">
                  <label v-for="m in selectedPdxGame.mods" :key="m.id" style="display:flex;justify-content:space-between;align-items:center;gap:8px;padding:5px 8px;background:var(--surface-row);border-radius:var(--radius-sm);font-size:12px;cursor:pointer;">
                    <div style="min-width:0;flex:1;">
                      <div style="font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ m.name }}</div>
                      <div style="font-size:10.5px;color:var(--text-muted);">v{{ m.version || '?' }} • {{ m.source }}</div>
                    </div>
                    <input v-if="m.registryPath" type="checkbox" :checked="m.enabledInDlcLoad" @change="toggleParadoxItem(selectedPdxGame.folderName, 'mod', m.registryPath, $event.target.checked)" />
                  </label>
                </div>
                <div v-else style="font-size:11.5px;color:var(--text-muted);margin-top:6px;">No local/Workshop mods registered in <code>launcher-v2.sqlite</code>.</div>
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>
