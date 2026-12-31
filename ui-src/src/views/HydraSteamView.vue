<script setup>
import { ref, computed, watch, nextTick, onMounted, onUnmounted } from 'vue';
import { store, api, notify, setAmbientAura, runAskGameCheck, loadGames, openExternalUrl, switchTab, navigateToFeature, openHydraModal, freezeCatalogItemsRaw } from '../stores/appStore';
import BreezeIcon from '../components/BreezeIcon.vue';
import DownloadsStatusStrip from '../components/DownloadsStatusStrip.vue';

const query = ref('');
const hydraSort = ref('popularity:desc');
const resultBadge = ref('Ready');
const sourcesModal = ref(null);
const pcProfile = ref(null);
const showNonGameArchives = ref(false);
const customExtractVault = ref('');
const loadingHydra = ref(false);
const modalNotice = ref({ text: '', isErr: false, missingKind: '' });
const loadingLaunchers = ref(false);
const showMissingLaunchers = ref(false);
const hydraSkip = ref(0);
const hydraHasMore = ref(false);
const hydraTotalMatches = ref(0);
const hydraRootRef = ref(null);
const hydraScrollSentinel = ref(null);
let hydraObserver = null;

const gameVaultLabel = computed(() => pcProfile.value?.primaryGameVault || 'Game Vault');
const allLaunchers = computed(() => store.launchersData?.launchers || []);
const missingLaunchersCount = computed(() => allLaunchers.value.filter(l => !l.installed).length);
const visibleLaunchers = computed(() => showMissingLaunchers.value ? allLaunchers.value : allLaunchers.value.filter(l => l.installed));

const gameArchives = computed(() => (store.hydraArchives || []).filter(a => a.isLikelyGame !== false));
const nonGameArchives = computed(() => (store.hydraArchives || []).filter(a => a.isLikelyGame === false));
const visibleArchives = computed(() => showNonGameArchives.value ? (store.hydraArchives || []) : gameArchives.value);

function mcClass(score) {
  return score >= 75 ? 'mc-green' : (score >= 50 ? 'mc-yellow' : 'mc-red');
}

function setupHydraInfiniteScroll() {
  if (hydraObserver) { hydraObserver.disconnect(); hydraObserver = null; }
  if (typeof IntersectionObserver === 'undefined' || !hydraScrollSentinel.value) return;
  const mainRoot = hydraRootRef.value?.closest('.main-content') || null;
  hydraObserver = new IntersectionObserver(
    entries => {
      if (entries.some(e => e.isIntersecting) && hydraHasMore.value && !loadingHydra.value) {
        searchHydra(query.value.trim(), true);
      }
    },
    { root: mainRoot, rootMargin: '850px 0px', threshold: 0.01 }
  );
  hydraObserver.observe(hydraScrollSentinel.value);
}

watch(hydraScrollSentinel, () => setupHydraInfiniteScroll());

onMounted(async () => {
  loadProfile();
  loadLaunchers();
  loadSteamAndArchives();
  if (!store.hydraItems.length) searchHydra('', false);
  await nextTick();
  setupHydraInfiniteScroll();
});

onUnmounted(() => {
  if (hydraObserver) hydraObserver.disconnect();
});

async function loadLaunchers() {
  loadingLaunchers.value = true;
  try {
    const r = await api('/api/launchers/all');
    if (r?.ok) store.launchersData = r;
  } finally {
    loadingLaunchers.value = false;
  }
}

async function launchGameApp(launcher, mode = 'default') {
  const r = await api('/api/launchers/launch', { id: launcher.id, mode });
  notify(r?.message || 'Launcher triggered.', !r?.ok);
  setTimeout(loadLaunchers, 1800);
}

async function loadProfile() {
  try {
    const r = await api('/api/system/profile');
    if (r?.ok && r.profile) pcProfile.value = r.profile;
  } catch {}
}

async function loadSteamAndArchives() {
  store.steamStatus = await api('/api/steam/status');
  store.hydraArchives = freezeCatalogItemsRaw(await api('/api/hydra/archives'));
}

async function searchHydra(q, append = false) {
  if (loadingHydra.value) return;
  const nextSkip = append ? hydraSkip.value + 72 : 0;
  const [sb, so] = String(hydraSort.value || 'popularity:desc').split(':');
  loadingHydra.value = true;
  try {
    if (!append) resultBadge.value = q ? `Searching '${q}'...` : 'Loading Catalog...';
    const r = await api(`/api/hydra/search?q=${encodeURIComponent(q)}&take=72&skip=${nextSkip}&sortBy=${encodeURIComponent(sb || 'popularity')}&sortOrder=${encodeURIComponent(so || 'desc')}`);
    if (!r?.ok) { notify(r?.message || 'Hydra search failed', true); return; }
    const incoming = freezeCatalogItemsRaw(r.items || []);
    if (append) {
      const seen = new Set(store.hydraItems.map(x => String(x.objectId || x.title)));
      const merged = [...store.hydraItems];
      for (const it of incoming) {
        const k = String(it.objectId || it.title);
        if (!seen.has(k)) { seen.add(k); merged.push(it); }
      }
      store.hydraItems = freezeCatalogItemsRaw(merged);
    } else {
      store.hydraItems = incoming;
    }
    hydraSkip.value = nextSkip;
    hydraHasMore.value = !!r.hasMore && incoming.length > 0;
    hydraTotalMatches.value = r.totalCatalogueMatches || 0;
    resultBadge.value = r.mode === 'hot'
      ? `${store.hydraItems.length} Trending`
      : `${store.hydraItems.length}${hydraTotalMatches.value ? ' of ' + hydraTotalMatches.value : ''} matches`;
  } catch (err) {
    resultBadge.value = 'Search Error';
    notify(err?.message || 'Hydra search failed', true);
  } finally {
    loadingHydra.value = false;
  }
}

async function hydraAct(action, extra = {}) {
  const r = await api('/api/hydra/action', { action, ...extra });
  notify(r.message, !r.ok);
  modalNotice.value = { text: r.message, isErr: !r.ok, missingKind: r?.missingHandler ? 'magnet' : '' };
}

async function browseExtractVault() {
  const r = await api('/api/playnite-parity/pick-folder', {
    title: 'Choose Game Extract Destination Folder',
    initialDir: customExtractVault.value || gameVaultLabel.value || ''
  });
  if (r?.ok && r.path) {
    customExtractVault.value = r.path;
    notify(`Archive extraction target set to: ${r.path}`);
  } else if (!r?.cancelled && r?.message) {
    notify(r.message, true);
  }
}

async function autoInstallArchiveToLibrary(a) {
  notify(`Auto-extracting ${a.name}, running PE DLL preflight & registering in Installed Games Library...`);
  const r = await api('/api/hydra-parity/auto-install', { path: a.fullPath });
  notify(r?.message || 'Auto-install completed.', !r?.ok);
  if (r?.ok) loadGames(true);
}

async function extractArchive(a) {
  const target = customExtractVault.value.trim() || gameVaultLabel.value;
  notify(`Extracting ${a.name} via 7z.exe -> ${target} & running Playbook Auto-Optimizer...`);
  store.consoleOpen = true;
  const r = await api('/api/hydra/action', { action: 'extractAndOptimizeArchive', archivePath: a.fullPath, targetVault: customExtractVault.value.trim() });
  notify(r.message, !r.ok);
  if (r.ok) loadGames(true);
}

async function openSources(it) {
  modalNotice.value = { text: '', isErr: false, missingKind: '' };
  sourcesModal.value = { loading: true, item: it, options: [], error: '' };
  const r = await api(`/api/hydra/sources?shop=${encodeURIComponent(it.shop)}&objectId=${encodeURIComponent(it.objectId)}`);
  sourcesModal.value = {
    loading: false,
    item: it,
    options: r?.options || [],
    error: r?.ok === false ? (r.message || 'Failed to fetch Hydra sources.') : ''
  };
}

function copyText(txt) {
  navigator.clipboard.writeText(txt);
  notify('Copied link to clipboard');
  modalNotice.value = { text: 'Link copied to clipboard.', isErr: false, missingKind: '' };
}
</script>

<template>
  <section ref="hydraRootRef" class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">All Game Launchers, Steam Downloads &amp; Hydra Hub</h1>
        <p class="section-desc">Live status &amp; 1-click launch for every installed game app, Steam download monitor, 24-source Hydra finder, and {{ gameVaultLabel }} extractor.</p>
      </div>
      <div class="btn-row" style="flex-shrink:0;">
        <button class="btn btn-cyan" @click="openHydraModal('sources')">
          <BreezeIcon name="sliders" :size="13" /> Hydra Studio (JSON Sources • Debrid • MonoTorrent • Legendary)
        </button>
        <button class="btn btn-emerald" @click="navigateToFeature({ tab: 'tab-games', subTab: 'discover' })">
          <BreezeIcon name="compass" :size="13" /> Browse in Games → Discover
        </button>
        <button class="btn btn-cyan" @click="hydraAct('openSpieleFolder')">Open {{ gameVaultLabel }}</button>
      </div>
    </div>

    <!-- All Detected Game Launchers Strip -->
    <DownloadsStatusStrip />
    <div class="card accent-indigo" style="margin-bottom:14px;">
      <div class="card-title">
        <span>All Installed Game Launchers</span>
        <div class="btn-row" style="gap:6px;">
          <span v-if="store.launchersData" class="badge badge-cyan">{{ store.launchersData.installedCount }} / {{ store.launchersData.totalCount }} Installed</span>
          <span v-if="store.launchersData?.runningCount" class="badge badge-emerald">{{ store.launchersData.runningCount }} Running</span>
          <button v-if="missingLaunchersCount" class="chip" :class="{ active: showMissingLaunchers }" @click="showMissingLaunchers = !showMissingLaunchers">
            {{ showMissingLaunchers ? 'Hide' : 'Show' }} Not Installed ({{ missingLaunchersCount }})
          </button>
          <button class="btn btn-sm btn-cyan" :disabled="loadingLaunchers" @click="loadLaunchers">
            <BreezeIcon name="refresh" :size="12" /> {{ loadingLaunchers ? 'Scanning...' : 'Rescan' }}
          </button>
        </div>
      </div>
      <div class="card-sub">Auto-detected via Windows registry &amp; local folders on any PC. Steam exposes real-time download bytes on disk; other launchers report running status, installed counts, and 1-click launch.</div>

      <div v-if="!store.launchersData" style="font-size:12px;color:var(--text-muted);padding:4px 0;">Scanning installed game launchers...</div>
      <div v-else class="launcher-grid">
        <div v-for="ln in visibleLaunchers" :key="ln.id" class="launcher-tile" :class="{ running: ln.running, missing: !ln.installed }">
          <div class="launcher-head">
            <strong class="launcher-name">{{ ln.name }}</strong>
            <span class="badge" :class="ln.running ? 'badge-emerald' : (ln.installed ? '' : 'badge-amber')">
              {{ ln.running ? 'Running' : (ln.installed ? 'Standby' : 'Not Installed') }}
            </span>
          </div>
          <div class="launcher-meta">
            <span v-if="ln.countLabel" class="launcher-cnt">{{ ln.countLabel }}</span>
            <span v-if="ln.statusNote" class="launcher-note">{{ ln.statusNote }}</span>
          </div>
          <div class="btn-row" style="margin-top:6px;gap:5px;">
            <button v-if="ln.installed" class="btn btn-sm btn-cyan" style="flex:1;" @click="launchGameApp(ln, 'default')">
              {{ ln.running ? 'Focus / Open' : 'Launch' }}
            </button>
            <button v-else class="btn btn-sm btn-cyan" style="flex:1;" @click="launchGameApp(ln, 'default')">
              Download
            </button>
            <button v-if="ln.installed && ln.id === 'playnite'" class="btn btn-sm btn-purple" @click="launchGameApp(ln, 'fullscreen')" title="Launch Playnite 4K Fullscreen">
              4K FS
            </button>
            <button v-if="ln.installed && ln.installDir" class="btn btn-sm btn-cyan" @click="launchGameApp(ln, 'folder')" title="Open install folder">
              <BreezeIcon name="folder" :size="12" />
            </button>
          </div>
        </div>
      </div>
    </div>

    <div class="grid-2">
      <div class="card accent-cyan">
        <div class="card-title">
          <span>Steam Library Summary &amp; Unified Downloads Queue</span>
          <span class="badge" :class="store.steamStatus?.steamRunning ? 'badge-emerald' : ''">{{ store.steamStatus?.steamRunning ? 'Steam Running' : 'Steam Standby' }}</span>
        </div>
        <div class="card-sub">
          <template v-if="store.steamStatus">
            {{ store.steamStatus.installedSteamGames }} installed Steam titles across {{ store.steamStatus.libraryCount || 1 }} drive(s) • {{ store.steamStatus.totalPlaytimeHours }} hrs tracked.
          </template>
          <template v-else>Scanning Steam library manifests...</template>
        </div>
        <div style="font-size:12px;color:var(--text-muted);margin-bottom:10px;">
          All live Steam updates, No-Seed qBittorrent torrents, direct HTTP/HTTPS links, and Music downloads are managed together in <strong>Downloads &amp; Queue</strong>.
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" @click="switchTab('tab-downloads')">
            <BreezeIcon name="download" :size="12" /> Open Downloads &amp; Queue{{ store.activeDownloadsCount > 0 ? ` (${store.activeDownloadsCount})` : '' }}
          </button>
          <button class="btn btn-sm btn-indigo" @click="hydraAct('steamUri', { cmd: 'downloads' })">Open Steam Client Queue</button>
        </div>
      </div>

      <div class="card accent-emerald">
        <div class="card-title">
          <span>Game Archive Extractor ({{ gameVaultLabel }})</span>
          <div class="btn-row">
            <button v-if="nonGameArchives.length" class="chip" :class="{ active: showNonGameArchives }" @click="showNonGameArchives = !showNonGameArchives">
              {{ showNonGameArchives ? 'Hide' : 'Show' }} Mods/Video ({{ nonGameArchives.length }})
            </button>
            <button class="btn btn-sm btn-cyan" @click="loadSteamAndArchives"><BreezeIcon name="refresh" :size="12" /> Scan</button>
          </div>
        </div>
        <div class="card-sub">Only likely game archives are shown by default (mods/patches and 4K video files in Downloads are filtered out unless toggled).</div>
        <div class="btn-row" style="gap:6px;margin-bottom:8px;align-items:center;">
          <span style="font-size:11px;color:var(--text-muted);font-weight:700;">Extract to:</span>
          <input v-model="customExtractVault" type="text" class="input" style="flex:1;padding:3px 8px;font-size:11.5px;" :placeholder="`Default: ${gameVaultLabel}`" />
          <button class="btn btn-sm btn-indigo" @click="browseExtractVault">Browse…</button>
          <button v-if="customExtractVault" class="btn btn-sm btn-cyan" @click="customExtractVault = ''">Default</button>
        </div>
        <div style="max-height:145px;overflow-y:auto;">
          <template v-if="visibleArchives.length">
            <div v-for="(a, i) in visibleArchives" :key="i" class="setting-row" style="padding:6px 0;">
              <div style="min-width:0;flex:1;">
                <div style="font-size:12.2px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="a.name">{{ a.name }}</div>
                <div style="font-size:11px;color:var(--text-muted);display:flex;gap:5px;align-items:center;margin-top:2px;">
                  <span>{{ a.sizeGb }} GB • {{ a.modified }}</span>
                  <span class="badge badge-indigo">{{ a.location || 'Downloads' }}</span>
                  <span v-if="a.category === 'mod_or_patch'" class="badge badge-gold">Mod / Patch</span>
                  <span v-else-if="a.category === 'video_archive'" class="badge badge-purple">Video File</span>
                </div>
              </div>
              <div class="btn-row">
                <button class="btn btn-sm btn-cyan" title="Extract, detect Game.exe, check DLLs &amp; register in Games Library automatically" @click="autoInstallArchiveToLibrary(a)">
                  Auto-Install &amp; Add
                </button>
                <button class="btn btn-sm" :class="a.isLikelyGame === false ? 'btn-gold' : 'btn-emerald'" @click="extractArchive(a)">
                  {{ a.isLikelyGame === false ? 'Extract Anyway' : 'Extract & Patch' }}
                </button>
              </div>
            </div>
          </template>
          <div v-else style="font-size:12px;color:var(--text-dim);">No pending game archives right now.<template v-if="nonGameArchives.length"> ({{ nonGameArchives.length }} mod/video archive(s) hidden.)</template></div>
        </div>
      </div>
    </div>

    <div class="toolbar">
      <input type="text" class="input" v-model="query" placeholder="Search 227,000+ games across SteamRip, FitGirl, GOG, DODI, OnlineFix Co-Op..." @keydown.enter="searchHydra(query.trim(), false)" />
      <select class="select" v-model="hydraSort" @change="searchHydra(query.trim(), false)" title="Sort Hydra 227k+ Game Catalogue">
        <option value="popularity:desc">Sort: Popularity / Trending</option>
        <option value="year:desc">Sort: Release Year (Newest ↓)</option>
        <option value="year:asc">Sort: Oldest First (Year ↑)</option>
        <option value="score:desc">Sort: Steam Review Score %</option>
        <option value="hydraScore:desc">Sort: Hydra Community Score</option>
        <option value="title:asc">Sort: Title (A–Z)</option>
        <option value="title:desc">Sort: Title (Z–A)</option>
      </select>
      <button class="btn btn-purple" @click="searchHydra(query.trim(), false)"><BreezeIcon name="search" :size="13" /> Search All 24 Sources</button>
      <button
        class="btn btn-amber"
        :class="(query.trim() || hydraSort !== 'popularity:desc') ? 'tab-active' : 'tab-idle'"
        :disabled="!query.trim() && hydraSort === 'popularity:desc'"
        title="Clear Hydra search &amp; sort and reload trending catalog"
        @click="query = ''; hydraSort = 'popularity:desc'; searchHydra('', false)"
      >
        <BreezeIcon name="x" :size="12" /> Clear All Filters
      </button>
      <span class="badge badge-emerald">{{ resultBadge }}</span>
    </div>

    <div class="poster-grid">
      <div v-for="it in store.hydraItems" :key="it.objectId" class="poster-card" @mouseenter="setAmbientAura(it.coverUrl)">
        <div class="poster-wrap" style="cursor:pointer;" @click="openSources(it)">
          <img class="poster-img" loading="lazy" :src="it.coverUrl" :alt="it.title" @error="$event.target.src = it.headerUrl" />
          <div class="poster-overlay-top">
            <span class="badge" :class="it.installedOnSteam ? 'badge-emerald' : 'badge-cyan'">{{ it.installedOnSteam ? '✓ Installed' : `AppID ${it.objectId}` }}</span>
            <span v-if="it.metacriticScore > 0" class="mc-badge" :class="mcClass(it.metacriticScore)" @click.stop="it.metacriticUrl && openExternalUrl(it.metacriticUrl)" title="Official Metacritic Metascore">MC {{ it.metacriticScore }}</span>
          </div>
          <div class="poster-gradient-bottom">
            <span class="badge badge-indigo">24 Sources</span>
          </div>
        </div>
        <div class="poster-body">
          <div>
            <div class="poster-title" :title="it.title">{{ it.title }}</div>
            <div class="poster-sub">{{ (it.genres || []).slice(0, 2).join(' • ') || (it.installedOnSteam ? 'Installed on Steam' : 'Hydra Catalogue') }}</div>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-cyan" style="flex:1;" @click="openSources(it)"><BreezeIcon name="download" :size="12" /> Sources</button>
            <button class="btn btn-sm btn-purple" title="Check PC & HDR Readiness" @click="runAskGameCheck(it.title, it.objectId)"><BreezeIcon name="info" :size="13" /> Check</button>
          </div>
        </div>
      </div>
    </div>

    <div v-if="hydraHasMore" style="margin-top:16px;display:flex;justify-content:center;">
      <button class="btn btn-cyan" :disabled="loadingHydra" @click="searchHydra(query.trim(), true)">
        {{ loadingHydra ? 'Loading More...' : `Load More Games (${store.hydraItems.length}${hydraTotalMatches ? ' / ' + hydraTotalMatches : ''})` }}
      </button>
    </div>
    <div ref="hydraScrollSentinel" style="width:100%;height:4px;pointer-events:none;"></div>

    <!-- Hydra Release Sources Modal -->
    <div v-if="sourcesModal" class="modal-backdrop" @click.self="sourcesModal = null">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
          <h3 style="font-size:16.5px;font-weight:800;">Download &amp; Install Hub — {{ sourcesModal.item.title }}</h3>
          <button class="btn btn-sm btn-rose" @click="sourcesModal = null" title="Close"><BreezeIcon name="x" :size="14" /></button>
        </div>
        <div v-if="sourcesModal.loading" style="padding:18px;color:var(--text-emerald);">Querying all 24 Hydra sources...</div>
        <template v-else>
          <div class="btn-row" style="margin-bottom:12px;">
            <button class="btn btn-sm btn-purple" @click="runAskGameCheck(sourcesModal.item.title, sourcesModal.item.objectId)"><BreezeIcon name="info" :size="12" /> Check HDR / FPS / Co-Op Readiness</button>
            <button class="btn btn-sm btn-cyan" @click="hydraAct('steamUri', { cmd: 'store', appId: sourcesModal.item.objectId })"><BreezeIcon name="globe" :size="12" /> Steam Store</button>
            <button v-if="sourcesModal.item.metacriticUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(sourcesModal.item.metacriticUrl)">Metacritic ({{ sourcesModal.item.metacriticScore }})</button>
          </div>
          <div v-if="modalNotice.text" class="explain-box" style="margin-bottom:10px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;" :style="{ borderColor: modalNotice.isErr ? 'rgba(218,68,83,0.45)' : 'rgba(39,174,96,0.45)', color: modalNotice.isErr ? 'var(--text-rose)' : 'var(--text-emerald)' }">
            <span>{{ modalNotice.text }}</span>
            <button v-if="modalNotice.missingKind" class="btn btn-sm btn-cyan" @click="sourcesModal = null; switchTab('tab-system')">Open Companion Setup</button>
          </div>
          <div v-if="sourcesModal.error" style="color:var(--text-rose);font-size:12.5px;margin-bottom:10px;">{{ sourcesModal.error }}</div>
          <div style="max-height:54vh;overflow-y:auto;">
            <div v-for="(o, idx) in sourcesModal.options" :key="idx" class="card" style="margin-bottom:9px;padding:11px 14px;">
              <div style="display:flex;justify-content:space-between;margin-bottom:7px;flex-wrap:wrap;gap:6px;">
                <div><span class="badge badge-emerald" style="margin-right:6px;">{{ o.sourceName }}</span><strong>{{ o.title }}</strong></div>
                <div><span class="badge badge-gold">{{ o.fileSize }}</span> <span v-if="o.uploadDate" class="badge badge-indigo">{{ o.uploadDate }}</span></div>
              </div>
              <div class="btn-row">
                <template v-for="(l, li) in (o.links || [])" :key="li">
                  <button class="btn btn-sm" :class="l.isMagnet ? 'btn-emerald' : 'btn-cyan'" @click="hydraAct('openUri', { uri: l.uri })">{{ l.label }}</button>
                  <button class="btn btn-sm btn-cyan" @click="copyText(l.uri)" title="Copy link"><BreezeIcon name="copy" :size="12" /></button>
                </template>
              </div>
            </div>
            <div v-if="!sourcesModal.options.length" style="color:var(--text-muted);">No community links published yet for this AppID.</div>
          </div>
        </template>
      </div>
    </div>
  </section>
</template>

<style scoped>
.launcher-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(265px, 1fr));
  gap: 8px;
}
.launcher-tile {
  background: var(--surface-row);
  border: 1px solid var(--border);
  border-radius: 8px;
  padding: 9px 11px;
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  min-width: 0;
}
.launcher-tile.running {
  border-color: rgba(39, 174, 96, 0.48);
}
.launcher-tile.missing {
  opacity: 0.72;
}
.launcher-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 6px;
}
.launcher-name {
  font-size: 12.5px;
  color: var(--text-main);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.launcher-meta {
  display: flex;
  flex-direction: column;
  gap: 1px;
  margin-top: 4px;
}
.launcher-cnt {
  font-size: 11.5px;
  font-weight: 600;
  color: var(--text-cyan);
}
.launcher-note {
  font-size: 10.6px;
  color: var(--text-dim);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
</style>
