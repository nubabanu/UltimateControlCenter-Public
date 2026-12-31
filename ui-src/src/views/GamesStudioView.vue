<script setup>
import { ref, computed, watch, onMounted, onUnmounted, nextTick } from 'vue';
import {
  store, api, notify, gameCoverUrl, fallbackGameSvgUrl, setAmbientAura,
  openAutoTuneModal, quickAutoTuneAndLaunch, installOwnedGame, jumpToHydraDownload,
  launchTool, loadGames, switchTab, navigateToFeature, openWatchOrPlayTogether, openCollectionPicker, getItemLabels,
  removeFromSavedLibrary, setItemProgress, openPlayniteModal, openUpdatesModal, openExternalUrl,
  getActiveMediaDownload, formatDownloadingBadge, getUnmatchedActiveDownloadsForDomain
} from '../stores/appStore';
import MetacriticBadge from '../components/MetacriticBadge.vue';
import BreezeIcon from '../components/BreezeIcon.vue';
import IosDownloadOverlay from '../components/IosDownloadOverlay.vue';
import UniversalFacetBar from '../components/UniversalFacetBar.vue';
import { showPosterQuickMenu } from '../components/CardContextMenu.vue';
import { useViewPref } from '../utils/viewPrefs';
import { applyFacetFilters, sortFacetItems, createEmptyFacetState, countActiveFilters } from '../utils/facetEngine';
import { buildGamesLibrarySchema } from '../utils/facetSchemas';

const viewMode = useViewPref('games', 'viewMode', 'grid'); // grid | details | table
const groupBy = useViewPref('games', 'groupBy', 'none'); // none | source | status | genre | year | developer | installed
const mergeDuplicates = useViewPref('games', 'mergeDuplicates', true);
let playniteMergeHydrated = false;
onMounted(async () => {
  try {
    const r = await api('/api/playnite-parity/settings');
    if (r?.ok && r.settings && typeof r.settings.mergeDuplicatesByDefault === 'boolean') {
      mergeDuplicates.value = r.settings.mergeDuplicatesByDefault;
    }
  } catch {}
  playniteMergeHydrated = true;
});
watch(mergeDuplicates, async (val) => {
  if (!playniteMergeHydrated) return;
  try {
    const r = await api('/api/playnite-parity/settings');
    if (r?.ok && r.settings && r.settings.mergeDuplicatesByDefault !== !!val) {
      await api('/api/playnite-parity/settings', { ...r.settings, mergeDuplicatesByDefault: !!val });
    }
  } catch {}
});
const filter = useViewPref('games', 'filter', 'all');
const gamesHubSavesMode = useViewPref('gamesHub', 'savesMode', 'saves');
function openAddGameOrRoms() {
  gamesHubSavesMode.value = 'emulators';
  navigateToFeature({ tab: 'tab-games', subTab: 'saves' });
}
const customScanDir = ref('');
const shownLimit = ref(180);
const detailsShownLimit = ref(240);
const rootElRef = ref(null);
const gamesScrollSentinel = ref(null);
const detailsSidebarRef = ref(null);
const detailsSidebarSentinel = ref(null);
let gamesGridObserver = null;
let detailsListObserver = null;

// Multilingual E5-Small / Trilingual Semantic Search State (280ms debounced)
const semanticGameHits = ref(new Map());
let semGameTimer = null;
let semGameSeq = 0;

// Drag-and-drop Add Game state
const dragActive = ref(false);

// Bulk Multi-Select state
const bulkMode = ref(false);
const selectedIds = ref([]);
const bulkStatus = ref('');
const bulkTag = ref('');
const bulkCollectionId = ref('');
const bulkBusy = ref(false);

// Details Split-View state
const detailsSelectedId = ref('');
const detailsCopyId = ref('');
const detailsTrailer = ref(null);
const detailsTrailerOpen = ref(false);
const detailsTrailerBusy = ref(false);

const STATUS_LABELS = {
  unstarted: 'Not Played',
  plan_to_play: 'Plan to Play',
  in_progress: 'Playing',
  played: 'Played',
  finished: 'Beaten',
  mastered: '100% Completed',
  on_hold: 'On Hold',
  abandoned: 'Abandoned',
  shelved: 'Shelved'
};

const gameCollections = computed(() =>
  (store.collectionsData?.collections || []).filter(c => c.domain === 'game' || c.domain === 'mixed')
);
const gameFacetState = useViewPref('games', 'facetState', createEmptyFacetState('match', 'desc'));
const gameFacetSchema = buildGamesLibrarySchema({
  getCollections: g => gameCollections.value.filter(c => (c.items || []).some(it => it.domain === 'game' && String(it.itemId) === String(g.id))).map(c => c.name),
  getLabels: g => getItemLabels('game', g.id)
});

const addedOnlyGames = computed(() => {
  const existingNames = new Set(store.games.map(g => (g.name || '').toLowerCase()));
  const existingIds = new Set(store.games.map(g => String(g.steamAppId || g.id || '')));
  return (store.savedLibrary || []).filter(it =>
    it.domain === 'game' &&
    !existingNames.has((it.title || '').toLowerCase()) &&
    !existingIds.has(String(it.sourceId || it.id || ''))
  );
});

function normDupTitle(name) {
  return String(name || '').toLowerCase().replace(/[^a-z0-9]+/g, '');
}

const rawPool = computed(() => {
  const normalizedAdded = addedOnlyGames.value.map(ag => ({
    id: `added_${ag.id}`,
    _savedId: ag.id,
    _isAddedOnly: true,
    _coverUrl: ag.coverUrl || '',
    name: ag.title,
    sortTitle: ag.title,
    source: ag.source || 'Added',
    isInstalled: false,
    isHidden: false,
    hdrStatus: 'SDR',
    genres: ag.genres || [],
    metacriticScore: ag.metacriticScore || 0,
    matchPct: 80,
    _searchBlob: `${ag.title || ''} ${ag.source || ''} ${(ag.genres || []).join(' ')}`.toLowerCase()
  }));
  const liveDlGames = getUnmatchedActiveDownloadsForDomain('game', [...normalizedAdded, ...store.games]).map(dl => ({
    id: `dl_${dl.uid}`,
    _isAddedOnly: true,
    _isDownloadingOnly: true,
    _activeDl: dl,
    _coverUrl: dl.coverUrl || '',
    name: dl.cleanTitle,
    sortTitle: dl.cleanTitle,
    source: dl.engine || 'Downloading',
    isInstalled: false,
    isHidden: false,
    hdrStatus: 'SDR',
    genres: dl.genres || [],
    metacriticScore: dl.metacriticScore || 0,
    matchPct: 95,
    _searchBlob: `${dl.cleanTitle || ''} ${dl.rawTitle || ''} ${dl.engine || ''} ${(dl.genres || []).join(' ')}`.toLowerCase()
  }));
  return [...liveDlGames, ...normalizedAdded, ...store.games];
});

const splitTargets = useViewPref('games', 'splitTargets', []);
const previousSplit = ref(null);
function changeGrouping(id, split) {
  previousSplit.value = [...splitTargets.value];
  splitTargets.value = split ? [...new Set([...splitTargets.value, id])] : splitTargets.value.filter(x => x !== id);
}
function undoGrouping() {
  if (previousSplit.value) splitTargets.value = previousSplit.value;
  previousSplit.value = null;
}
function targetSummary(game) {
  const sources = rawPool.value.filter(g => g.sharedTargetId === game.sharedTargetId);
  return sources.map(g => g.name + ' · ' + (g.profileFile ? 'Profile' : g.source || 'Folder') + ' · ' + g.dir).join('\n')
    + '\nSame executable · ' + game.sharedSeconds + ' tracked seconds after overlap removal';
}

// DuplicateHider Multi-Store Merging
const gameFacetPool = computed(() => {
  const base = rawPool.value;
  if (!mergeDuplicates.value) return base;

  const byKey = new Map();
  const out = [];
  for (const g of base) {
    if (g._isAddedOnly || g.isHidden || g.isEmulatorRom) {
      out.push(g);
      continue;
    }
    if (g.sharedTargetId && splitTargets.value.includes(g.sharedTargetId)) {
      out.push(g);
      continue;
    }
    const key = g.sharedTargetId ? 'exe:' + g.sharedTargetId : normDupTitle(g.name);
    if (!key || key.length < 2) {
      out.push(g);
      continue;
    }
    if (!byKey.has(key)) byKey.set(key, []);
    byKey.get(key).push(g);
  }

  for (const group of byKey.values()) {
    if (group.length === 1) {
      out.push(group[0]);
      continue;
    }
    const sorted = [...group].sort((a, b) =>
      Number(b.sharedTargetId === b.id && !!b.id) - Number(a.sharedTargetId === a.id && !!a.id) ||
      (b.isInstalled !== false ? 1 : 0) - (a.isInstalled !== false ? 1 : 0) ||
      (b.playtimeHours || 0) - (a.playtimeHours || 0) ||
      (a.source === 'Steam' ? -1 : (b.source === 'Steam' ? 1 : 0))
    );
    const primary = { ...sorted[0] };
    primary._copies = sorted;
    primary._allStores = [...new Set(sorted.map(x => x.source || 'PC'))];
    primary._extraStoresCount = Math.max(0, primary._allStores.length - 1);
    primary.playtimeHours = Math.round(Math.max(...sorted.map(x => x.playtimeHours || 0)) * 10) / 10;
    if (primary.sharedTargetId) {
      primary.playtimeHours = primary.sharedHours;
      primary.localTrackedHours = primary.sharedSeconds / 3600;
      primary.playCount = primary.sharedPlayCount;
      primary.isFavorite = sorted.some(g => g.isFavorite);
      primary._searchBlob = sorted.map(g => g._searchBlob || g.name).join(' ').toLowerCase();
    }
    out.push(primary);
  }
  return out;
});

watch([filter, mergeDuplicates, groupBy], () => {
  shownLimit.value = 180;
  detailsShownLimit.value = 240;
});

watch(() => gameFacetState.value?.query, (rawQ) => {
  detailsShownLimit.value = 240;
  if (semGameTimer) {
    clearTimeout(semGameTimer);
    semGameTimer = null;
  }
  const q = String(rawQ || '').trim();
  if (q.length < 3) {
    if (semanticGameHits.value.size) semanticGameHits.value = new Map();
    return;
  }
  const seq = ++semGameSeq;
  semGameTimer = setTimeout(async () => {
    try {
      const r = await api('/api/wave4/semantic/search', { query: q, domain: 'game', topK: 40, limit: 40 });
      if (seq !== semGameSeq) return;
      const map = new Map();
      for (const h of (r?.hits || [])) {
        if (h?.id) map.set(String(h.id), h);
        if (h?.title) map.set(`title:${normDupTitle(h.title)}`, h);
      }
      semanticGameHits.value = map;
    } catch {}
  }, 280);
});

function getGameSemanticHit(g) {
  if (!g || !semanticGameHits.value.size) return null;
  const byId = semanticGameHits.value.get(String(g.id));
  if (byId) return byId;
  if (Array.isArray(g._copies)) {
    for (const cp of g._copies) {
      const h = semanticGameHits.value.get(String(cp.id));
      if (h) return h;
    }
  }
  return semanticGameHits.value.get(`title:${normDupTitle(g.name)}`) || null;
}

function setupGamesInfiniteObservers() {
  if (gamesGridObserver) { gamesGridObserver.disconnect(); gamesGridObserver = null; }
  if (detailsListObserver) { detailsListObserver.disconnect(); detailsListObserver = null; }
  if (typeof IntersectionObserver === 'undefined') return;

  const mainRoot = rootElRef.value?.closest('.main-content') || null;
  gamesGridObserver = new IntersectionObserver(
    entries => {
      if (entries.some(e => e.isIntersecting) && filteredGames.value.length > shownLimit.value) {
        shownLimit.value = Math.min(filteredGames.value.length, shownLimit.value + 240);
      }
    },
    { root: mainRoot, rootMargin: '900px 0px', threshold: 0.01 }
  );
  if (gamesScrollSentinel.value) gamesGridObserver.observe(gamesScrollSentinel.value);

  detailsListObserver = new IntersectionObserver(
    entries => {
      if (entries.some(e => e.isIntersecting) && filteredGames.value.length > detailsShownLimit.value) {
        detailsShownLimit.value = Math.min(filteredGames.value.length, detailsShownLimit.value + 240);
      }
    },
    { root: detailsSidebarRef.value || null, rootMargin: '450px 0px', threshold: 0.01 }
  );
  if (detailsSidebarSentinel.value) detailsListObserver.observe(detailsSidebarSentinel.value);
}

function onDetailsSidebarScroll(ev) {
  const el = ev?.target;
  if (!el || filteredGames.value.length <= detailsShownLimit.value) return;
  if (el.scrollHeight - (el.scrollTop + el.clientHeight) <= 360) {
    detailsShownLimit.value = Math.min(filteredGames.value.length, detailsShownLimit.value + 240);
  }
}

watch([viewMode, gamesScrollSentinel, detailsSidebarSentinel], async () => {
  await nextTick();
  setupGamesInfiniteObservers();
});

onMounted(async () => {
  await nextTick();
  setupGamesInfiniteObservers();
});

onUnmounted(() => {
  if (semGameTimer) clearTimeout(semGameTimer);
  if (gamesGridObserver) gamesGridObserver.disconnect();
  if (detailsListObserver) detailsListObserver.disconnect();
});

const hiddenCount = computed(() => store.games.filter(g => g.isHidden).length);
const romsCount = computed(() => store.games.filter(g => g.isEmulatorRom && !g.isHidden).length);
const customCount = computed(() => store.games.filter(g => g.isCustomGame && !g.isHidden).length);
const duplicateMergedSavings = computed(() => Math.max(0, rawPool.value.filter(g => !g.isHidden).length - gameFacetPool.value.filter(g => !g.isHidden).length));

const nonHiddenGames = computed(() => store.games.filter(g => !g.isHidden));
const installedCount = computed(() => nonHiddenGames.value.filter(g => g.isInstalled !== false).length);
const cloudCount = computed(() => nonHiddenGames.value.filter(g => g.isInstalled === false).length);
const steamCount = computed(() => nonHiddenGames.value.filter(g => g.verifiedSteamInstall || (!g.isInstalled && g.source === 'Steam')).length);
const epicCount = computed(() => nonHiddenGames.value.filter(g => (g.source || '').toLowerCase().includes('epic')).length);
const gogCount = computed(() => nonHiddenGames.value.filter(g => (g.source || '').toLowerCase().includes('gog')).length);
const ubiCount = computed(() => nonHiddenGames.value.filter(g => (g.source || '').toLowerCase().includes('ubisoft')).length);

const filteredGames = computed(() => {
  const pool = filter.value === 'hidden' ? rawPool.value : gameFacetPool.value;
  const quickFiltered = pool.filter(g => {
    if (filter.value === 'hidden') return !!g.isHidden;
    if (g.isHidden) return false;

    const inst = g.isInstalled !== false;
    const isDlNow = !!getActiveMediaDownload('game', g);
    const allSrc = (g._allStores ? g._allStores.join(' ') : (g.source || 'PC')).toLowerCase();
    if (filter.value === 'added_only' && !g._isAddedOnly) return false;
    if (filter.value === 'installed' && !inst && !isDlNow) return false;
    if (filter.value === 'cloud' && (inst || g._isAddedOnly)) return false;
    if (filter.value === 'roms' && !g.isEmulatorRom) return false;
    if (filter.value === 'custom' && !g.isCustomGame) return false;
    if (filter.value === 'fav' && !g.isFavorite) return false;
    if (filter.value === 'hdr_any' && g.hdrStatus === 'SDR') return false;
    if (filter.value === 'weekend' && !g.shelfBeatWeekend) return false;
    if (filter.value === 'crt_arcade' && !g.shelfCrtArcade) return false;
    if (filter.value === 'couch_coop' && !g.shelfCouchCoop) return false;
    if (filter.value === 'steam' && !(g.verifiedSteamInstall || (!g.isInstalled && g.source === 'Steam'))) return false;
    if (filter.value === 'epic' && !allSrc.includes('epic')) return false;
    if (filter.value === 'gog' && !allSrc.includes('gog')) return false;
    if (filter.value === 'ubisoft' && !allSrc.includes('ubisoft')) return false;
    if (filter.value === 'optiscaler' && !g.hasOptiScaler) return false;
    if (filter.value === 'mc_must' && (g.metacriticScore || 0) < 85) return false;
    if (filter.value === 'has_ach' && !(g.achievementsTotal > 0)) return false;
    if (filter.value === 'cloud_coop_mod' && !g.hasCloudCoopMod) return false;
    return true;
  });

  const literalFaceted = applyFacetFilters(quickFiltered, gameFacetSchema, gameFacetState.value);
  const qStr = String(gameFacetState.value?.query || '').trim();
  const pinDownloadingFirst = (arr) => {
    if (gameFacetState.value?.sort && gameFacetState.value.sort !== 'match') return arr;
    const dlList = [];
    const rest = [];
    for (const item of arr) {
      if (getActiveMediaDownload('game', item)) dlList.push(item);
      else rest.push(item);
    }
    return dlList.length ? [...dlList, ...rest] : arr;
  };
  if (qStr.length >= 3 && semanticGameHits.value.size > 0) {
    const literalIds = new Set(literalFaceted.map(x => String(x.id)));
    const nonQueryState = { ...gameFacetState.value, query: '' };
    const facetEligiblePool = applyFacetFilters(quickFiltered, gameFacetSchema, nonQueryState);
    const minScore = literalFaceted.length < 10 ? 1 : 35;
    const semExtras = [];
    for (const cand of facetEligiblePool) {
      if (literalIds.has(String(cand.id))) continue;
      const hit = getGameSemanticHit(cand);
      if (hit && (hit.scorePct || 0) >= minScore) {
        semExtras.push({ cand, score: hit.scorePct || 0 });
      }
    }
    semExtras.sort((a, b) => b.score - a.score);
    const sortedLiteral = sortFacetItems(literalFaceted, gameFacetSchema, gameFacetState.value);
    return pinDownloadingFirst([...sortedLiteral, ...semExtras.map(x => x.cand)]);
  }
  return pinDownloadingFirst(sortFacetItems(literalFaceted, gameFacetSchema, gameFacetState.value));
});

const visibleGames = computed(() => filteredGames.value.slice(0, shownLimit.value));

const gamesExternalFilterCount = computed(() =>
  (filter.value !== 'all' ? 1 : 0) + (groupBy.value !== 'none' ? 1 : 0)
);
const gamesTotalFilterCount = computed(() =>
  gamesExternalFilterCount.value + countActiveFilters(gameFacetState.value)
);

function clearAllGamesLibraryFilters() {
  filter.value = 'all';
  groupBy.value = 'none';
  gameFacetState.value.query = '';
  gameFacetState.value.facets = {};
  gameFacetState.value.ranges = {};
  gameFacetState.value.advisories = {};
  gameFacetState.value.hideUnknownAdvisory = false;
  gameFacetState.value.sort = 'match';
  gameFacetState.value.sortDir = 'desc';
  semanticGameHits.value = new Map();
  shownLimit.value = 180;
  detailsShownLimit.value = 240;
}

// Grouped sections for Playnite Group-By support
const groupedSections = computed(() => {
  const list = visibleGames.value;
  if (groupBy.value === 'none') return [{ key: 'all', label: '', items: list }];

  const map = new Map();
  for (const g of list) {
    let grp = 'Other';
    if (groupBy.value === 'source') grp = g.source || 'PC';
    else if (groupBy.value === 'status') grp = STATUS_LABELS[g.completionStatus || 'unstarted'] || 'Not Played';
    else if (groupBy.value === 'genre') grp = (g.genres && g.genres[0]) ? g.genres[0] : 'Uncategorized';
    else if (groupBy.value === 'year') grp = g.releaseYear > 1950 ? String(g.releaseYear) : 'Unknown Year';
    else if (groupBy.value === 'developer') grp = g.developer || 'Unknown Studio';
    else if (groupBy.value === 'installed') grp = g._isAddedOnly ? 'Added (Not Downloaded)' : (g.isInstalled !== false ? 'Installed on Disk' : 'Owned Cloud Library');

    if (!map.has(grp)) map.set(grp, []);
    map.get(grp).push(g);
  }
  return Array.from(map.entries())
    .sort((a, b) => b[1].length - a[1].length)
    .map(([key, items]) => ({ key, label: `${key} (${items.length})`, items }));
});

// Details Split-View Active Game & Selected Store Copy
const detailsPrimaryGame = computed(() => {
  const list = filteredGames.value;
  if (!list.length) return null;
  return list.find(g => g.id === detailsSelectedId.value) || list[0];
});

const detailsActiveGame = computed(() => {
  const p = detailsPrimaryGame.value;
  if (!p) return null;
  if (p._copies?.length && detailsCopyId.value) {
    const found = p._copies.find(c => c.id === detailsCopyId.value);
    if (found) return found;
  }
  return p;
});

watch(detailsPrimaryGame, p => {
  detailsCopyId.value = p?.id || '';
  detailsTrailerOpen.value = false;
  detailsTrailer.value = null;
  if (p && !p._isAddedOnly) setAmbientAura(gameCoverUrl(p));
});

async function loadDetailsTrailer() {
  const g = detailsActiveGame.value;
  if (!g) return;
  if (detailsTrailerOpen.value) { detailsTrailerOpen.value = false; return; }
  detailsTrailerOpen.value = true;
  detailsTrailerBusy.value = true;
  try {
    const q = new URLSearchParams({
      id: g.id || '',
      steamAppId: String(g.steamAppId || g.resolvedSteamAppId || ''),
      title: g.name || ''
    });
    detailsTrailer.value = await api(`/api/playnite-parity/trailer?${q.toString()}`);
  } finally {
    detailsTrailerBusy.value = false;
  }
}

const detailsPreflight = ref(null);
const detailsPreflightBusy = ref(false);

async function runDetailsPreflight() {
  const g = detailsActiveGame.value;
  if (!g) return;
  detailsPreflightBusy.value = true;
  try {
    const r = await api('/api/diagnostics/workbench/preflight/game', {
      gameName: g.name,
      dir: g.dir || '',
      exe: g.exe || '',
      source: g.source || 'PC'
    });
    if (r?.ok) {
      detailsPreflight.value = r.result;
      notify(`${g.name} Preflight: ${r.result.healthScore}/100 (${r.result.failCount} fail, ${r.result.warnCount} warn)`, r.result.failCount > 0);
    }
  } catch (e) {
    notify(`Preflight failed: ${e?.message || e}`, true);
  } finally {
    detailsPreflightBusy.value = false;
  }
}

async function fixDetailsPreflight() {
  const g = detailsActiveGame.value;
  if (!g) return;
  detailsPreflightBusy.value = true;
  try {
    const r = await api('/api/diagnostics/workbench/action', {
      action: 'preflight_fix_game',
      gameName: g.name,
      dir: g.dir || '',
      exe: g.exe || '',
      source: g.source || 'PC'
    });
    if (r?.afterPreflight) detailsPreflight.value = r.afterPreflight;
    notify(r?.message || 'Preflight repair complete!', !r?.ok);
  } catch (e) {
    notify(`Preflight fix failed: ${e?.message || e}`, true);
  } finally {
    detailsPreflightBusy.value = false;
  }
}

async function runCustomGameAction(g, act) {
  const r = await api('/api/playnite-parity/custom-action/run', { gameId: g.id, actionId: act.id });
  notify(r?.message || `Ran ${act.name}`, !r?.ok);
}

// Table View column sorting helper
function sortTableBy(sortKey) {
  if (gameFacetState.value.sort === sortKey) {
    gameFacetState.value.sortDir = gameFacetState.value.sortDir === 'asc' ? 'desc' : 'asc';
  } else {
    gameFacetState.value.sort = sortKey;
    gameFacetState.value.sortDir = sortKey === 'name' ? 'asc' : 'desc';
  }
}

// Favorites & Quick Hide/Unhide
async function toggleFav(g, ev) {
  ev?.stopPropagation();
  const r = await api('/api/games/action', { action: 'toggleFavorite', id: g.id, name: g.name });
  g.isFavorite = !!r.isFavorite;
  notify(r.message, !r.ok);
}

async function toggleHideSingle(g, ev) {
  ev?.stopPropagation();
  const nextHidden = !g.isHidden;
  const r = await api('/api/playnite-parity/override/save', { gameId: g.id, hidden: nextHidden });
  notify(nextHidden ? `Hidden '${g.name}' (viewable anytime via Hidden chip).` : `Unhid '${g.name}'!`, !r?.ok);
  if (r?.ok) await loadGames(true);
}

// Bulk Multi-Select Helpers
function isSelected(id) {
  return selectedIds.value.includes(id);
}

function toggleSelect(id, ev) {
  ev?.stopPropagation();
  const idx = selectedIds.value.indexOf(id);
  if (idx >= 0) selectedIds.value.splice(idx, 1);
  else selectedIds.value.push(id);
}

function selectAllVisible() {
  selectedIds.value = visibleGames.value.filter(g => !g._isAddedOnly).map(g => g.id);
}

function openGameQuickMenu(evt, g) {
  if (g._isAddedOnly) {
    showPosterQuickMenu(evt, {
      title: g.name,
      subtitle: 'Added Game',
      actions: [
        { label: 'Download via Hydra (24 Sources)', icon: 'download', hue: 'emerald', run: () => jumpToHydraDownload(g.name) },
        { label: 'Collections & Labels', icon: 'tag', hue: 'teal', run: () => openCollectionPicker('game', { itemId: g._savedId, title: g.name, subtitle: 'Added Game', coverUrl: g._coverUrl || '', source: 'game' }) },
        { label: 'Remove from Saved Library', icon: 'x', hue: 'rose', run: () => removeFromSavedLibrary('game', g._savedId) }
      ]
    });
    return;
  }
  const inst = g.isInstalled !== false;
  showPosterQuickMenu(evt, {
    title: g.name,
    subtitle: `${g.source || 'PC'}${g.playtimeHours > 0 ? ` • ${g.playtimeHours}h` : ''}`,
    actions: [
      inst
        ? { label: 'Play with Experience settings', icon: 'play', hue: 'emerald', run: () => quickAutoTuneAndLaunch('game', g) }
        : { label: `Install via ${g.source || 'Store'}`, icon: 'download', hue: 'emerald', run: () => installOwnedGame(g) },
      !inst ? { label: 'Download via Hydra (No Launcher)', icon: 'download', hue: 'cyan', run: () => jumpToHydraDownload(g.name) } : null,
      g.sharedTargetId && mergeDuplicates.value ? { label: g._copies ? 'Split identical launch targets' : 'Group identical launch targets', icon: 'layers', hue: 'cyan', run: () => changeGrouping(g.sharedTargetId, !!g._copies) } : null,
      { label: 'Play Together With Friends', icon: 'users', hue: 'pink', run: () => openWatchOrPlayTogether('game', g) },
      { label: 'Open 4-Tab Game Dossier & Mods', icon: 'settings', hue: 'cyan', run: () => { store.gameStudioId = g.id; } },
      { label: 'Custom Hardware Auto-Tune Recipe', icon: 'sliders', hue: 'teal', run: () => openAutoTuneModal('game', g) },
      { label: 'Collections & Labels', icon: 'tag', hue: 'indigo', run: () => openCollectionPicker('game', { itemId: g.id, title: g.name, subtitle: g.source || 'PC', coverUrl: gameCoverUrl(g), source: 'game' }) },
      { label: g.isFavorite ? 'Remove ★ Favorite' : 'Mark ★ Favorite', icon: 'star', hue: 'gold', run: () => toggleFav(g) },
      { label: g.isHidden ? 'Unhide Game' : 'Hide Game', icon: 'eye', hue: 'amber', run: () => toggleHideSingle(g) }
    ]
  });
}

function clearSelection() {
  selectedIds.value = [];
}

async function runBulkPatch(extra) {
  if (!selectedIds.value.length) {
    notify('Select at least 1 game first.', true);
    return;
  }
  bulkBusy.value = true;
  try {
    const r = await api('/api/playnite-parity/bulk-edit', {
      gameIds: selectedIds.value,
      ...extra
    });
    notify(r?.message || 'Bulk update complete!', !r?.ok);
    if (r?.ok) {
      bulkTag.value = '';
      await loadGames(true);
    }
  } finally {
    bulkBusy.value = false;
  }
}

// Drag-and-Drop .exe / .lnk / URL support
function onDragOver(e) {
  e.preventDefault();
  dragActive.value = true;
}

function onDragLeave(e) {
  if (e.currentTarget === e.target) dragActive.value = false;
}

function onDropFile(e) {
  e.preventDefault();
  dragActive.value = false;
  const uri = e.dataTransfer?.getData('text/uri-list') || e.dataTransfer?.getData('text/plain') || '';
  const file = e.dataTransfer?.files?.[0];
  if (file) {
    const filePath = file.path || file.name || '';
    const cleanName = (file.name || '').replace(/\.[^.]+$/, '');
    openPlayniteModal('add', filePath, cleanName);
  } else if (uri.trim()) {
    openPlayniteModal('add', uri.trim(), '');
  }
}

function surpriseGame() {
  const pool = filteredGames.value;
  if (!pool.length) { notify('No games match current filter.', true); return; }
  store.gameStudioId = pool[Math.floor(Math.random() * pool.length)].id;
}

async function scanCustomFolder() {
  const folder = customScanDir.value.trim();
  if (!folder) return;
  notify(`Scanning & profiling ${folder}...`);
  const r = await api('/api/games/action', { action: 'scanAndOptimizeFolder', folder });
  notify(r.message, !r.ok);
  loadGames(true);
}
</script>

<template>
  <section
    ref="rootElRef"
    class="view-pane"
    :class="{ 'drop-highlight': dragActive }"
    @dragover="onDragOver"
    @dragleave="onDragLeave"
    @drop="onDropFile"
  >
    <div class="section-header">
      <div>
        <h1 class="section-title">Games Library ({{ nonHiddenGames.length + addedOnlyGames.length }})</h1>
        <p class="section-desc">
          {{ installedCount }} Installed • {{ cloudCount }} Owned Cloud • {{ addedOnlyGames.length }} Added<template v-if="romsCount"> • {{ romsCount }} Console ROMs</template><template v-if="mergeDuplicates && duplicateMergedSavings > 0"> • {{ duplicateMergedSavings }} Store Duplicates Merged</template>
        </p>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-emerald" @click="openAddGameOrRoms" title="Manually add any .exe, shortcut, UWP app, scan 21 console emulators/ROMs, or drag-and-drop onto this page">
          <BreezeIcon name="plus" :size="13" /> Add Game / ROMs
        </button>
        <button class="btn btn-sm btn-teal" @click="navigateToFeature({ tab: 'tab-games', subTab: 'updates' })" title="Check &amp; patch DRM-Free, GOG, Epic, Steam &amp; RenoDX HDR updates">
          <BreezeIcon name="refresh" :size="13" /> Check Updates
        </button>
        <button class="btn btn-sm btn-gold" @click="store.tvMode = true" title="Open 10-Foot Controller Fullscreen Console Mode">
          10-Foot Mode
        </button>
        <button class="btn btn-sm btn-indigo" @click="surpriseGame">Surprise Pick</button>
        <button class="btn btn-sm btn-purple" @click="store.assistantPrefill = 'Recommend an installed game from my library or check PC readiness'; switchTab('tab-assistant')">Ask AI</button>
      </div>
    </div>

    <div v-if="dragActive" class="card accent-emerald" style="margin-bottom:12px;text-align:center;padding:16px;font-weight:800;color:var(--text-emerald);">
      Drop Executable, Shortcut (.lnk), or URL Here to Add Game to Your Library!
    </div>

    <!-- Single Clean View, Group & Folder Scan Bar (zero duplicate modal buttons) -->
    <div class="card accent-emerald" style="margin-bottom:12px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
        <div class="btn-row" style="flex-wrap:wrap;">
          <!-- 3 Playnite View Modes -->
          <span style="font-size:11.5px;font-weight:700;color:var(--text-muted);">View:</span>
          <button class="btn btn-sm btn-cyan" :class="viewMode === 'grid' ? 'tab-active' : 'tab-idle'" @click="viewMode = 'grid'">Poster Grid</button>
          <button class="btn btn-sm btn-cyan" :class="viewMode === 'details' ? 'tab-active' : 'tab-idle'" @click="viewMode = 'details'">Details Split</button>
          <button class="btn btn-sm btn-cyan" :class="viewMode === 'table' ? 'tab-active' : 'tab-idle'" @click="viewMode = 'table'">List / Table</button>

          <span style="color:var(--border);margin:0 3px;">|</span>
          <span style="font-size:11.5px;font-weight:700;color:var(--text-muted);">Group:</span>
          <select class="select" v-model="groupBy" style="padding:4px 8px;font-size:11.8px;">
            <option value="none">No Grouping</option>
            <option value="source">Store / Platform</option>
            <option value="status">Completion Status</option>
            <option value="genre">Primary Genre</option>
            <option value="year">Release Year</option>
            <option value="developer">Developer</option>
            <option value="installed">Install State</option>
          </select>

          <label class="chip" :class="{ active: mergeDuplicates }" style="cursor:pointer;" title="DuplicateHider: Merges duplicate multi-store copies (e.g. Steam + Epic + GOG) into 1 unified card">
            <input type="checkbox" v-model="mergeDuplicates" style="display:none;" />
            Merge Duplicates{{ duplicateMergedSavings > 0 ? ` (-${duplicateMergedSavings})` : '' }}
          </label>

          <button v-if="previousSplit" class="btn btn-sm" @click="undoGrouping">Undo grouping</button>
          <button class="btn btn-sm btn-amber" :class="bulkMode ? 'tab-active' : 'tab-idle'" @click="bulkMode = !bulkMode; if (!bulkMode) clearSelection()">
            {{ bulkMode ? `Bulk Select ON (${selectedIds.length})` : 'Bulk Edit' }}
          </button>
        </div>

        <div v-if="store.uiMode !== 'streamlined'" class="btn-row" style="flex-wrap:wrap;">
          <input type="text" class="input" v-model="customScanDir" placeholder="Scan new game folder..." style="width:190px;padding:4px 8px;font-size:11.8px;" />
          <button class="btn btn-sm btn-emerald" @click="scanCustomFolder">Scan Folder</button>
        </div>
      </div>
    </div>

    <!-- BULK MULTI-SELECT ACTION BAR -->
    <div v-if="bulkMode" class="card accent-amber" style="margin-bottom:12px;padding:10px 14px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <div class="btn-row" style="flex-wrap:wrap;">
          <strong style="color:var(--text-amber);">{{ selectedIds.length }} Selected</strong>
          <button class="btn btn-sm btn-cyan" @click="selectAllVisible">Select Visible ({{ visibleGames.filter(g => !g._isAddedOnly).length }})</button>
          <button class="btn btn-sm btn-amber" @click="clearSelection">Clear</button>
          <select class="select" v-model="bulkStatus" style="padding:3px 7px;font-size:11.5px;">
            <option value="">Set Status…</option>
            <option v-for="(lbl, key) in STATUS_LABELS" :key="key" :value="key">{{ lbl }}</option>
          </select>
          <button v-if="bulkStatus" class="btn btn-sm btn-emerald" :disabled="bulkBusy" @click="runBulkPatch({ completionStatus: bulkStatus })">Apply Status</button>

          <input class="input" v-model="bulkTag" placeholder="+ Add tag(s) CSV..." style="width:140px;padding:3px 7px;font-size:11.5px;" />
          <button v-if="bulkTag.trim()" class="btn btn-sm btn-cyan" :disabled="bulkBusy" @click="runBulkPatch({ addTags: bulkTag })">+ Tag</button>

          <select v-if="gameCollections.length" class="select" v-model="bulkCollectionId" style="padding:3px 7px;font-size:11.5px;">
            <option value="">+ Collection…</option>
            <option v-for="c in gameCollections" :key="c.id" :value="c.id">{{ c.name }}</option>
          </select>
          <button v-if="bulkCollectionId" class="btn btn-sm btn-teal" :disabled="bulkBusy" @click="runBulkPatch({ collectionId: bulkCollectionId })">Add</button>
        </div>
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-gold" :disabled="bulkBusy" @click="runBulkPatch({ isFavorite: true })">★ Favorite</button>
          <button class="btn btn-sm btn-lime" :disabled="bulkBusy" @click="runBulkPatch({ isFavorite: false })">Unfav</button>
          <button class="btn btn-sm btn-pink" :disabled="bulkBusy" @click="runBulkPatch({ userRating: 'love' })">♥ Love</button>
          <button class="btn btn-sm btn-teal" :disabled="bulkBusy" @click="runBulkPatch({ userRating: 'like' })">👍 Like</button>
          <button class="btn btn-sm btn-rose" :disabled="bulkBusy" @click="runBulkPatch({ userRating: 'dislike' })">👎 Dislike</button>
          <button class="btn btn-sm btn-amber" :disabled="bulkBusy" @click="runBulkPatch({ hidden: true })">Hide</button>
          <button class="btn btn-sm btn-emerald" :disabled="bulkBusy" @click="runBulkPatch({ hidden: false })">Unhide</button>
        </div>
      </div>
    </div>

    <UniversalFacetBar
      :schema="gameFacetSchema"
      :items="gameFacetPool"
      :state="gameFacetState"
      :total-filtered="filteredGames.length"
      :show-enrich="true"
      :external-active-count="gamesExternalFilterCount"
      default-sort="match"
      default-sort-dir="desc"
      @reset="clearAllGamesLibraryFilters"
      @enriched="loadGames(true)"
      @changed="shownLimit = 180"
    />

    <!-- Store, Shelf, ROM, Custom & Hidden Filter Chips -->
    <div class="btn-row" style="margin-bottom:13px;flex-wrap:wrap;">
      <button class="chip" :class="{ active: filter === 'all' }" @click="filter = 'all'">All My Games ({{ nonHiddenGames.length + addedOnlyGames.length }})</button>
      <button class="chip" :class="{ active: filter === 'installed' }" @click="filter = 'installed'">Installed ({{ installedCount }})</button>
      <button class="chip indigo" :class="{ active: filter === 'added_only' }" @click="filter = 'added_only'">Added / Wishlist ({{ addedOnlyGames.length }})</button>
      <button class="chip" :class="{ active: filter === 'cloud' }" @click="filter = 'cloud'">Not Installed / Cloud ({{ cloudCount }})</button>
      <button class="chip" :class="{ active: filter === 'steam' }" @click="filter = 'steam'">Steam ({{ steamCount }})</button>
      <button class="chip" :class="{ active: filter === 'epic' }" @click="filter = 'epic'">Epic ({{ epicCount }})</button>
      <button class="chip" :class="{ active: filter === 'gog' }" @click="filter = 'gog'">GOG ({{ gogCount }})</button>
      <button class="chip" :class="{ active: filter === 'ubisoft' }" @click="filter = 'ubisoft'">Ubisoft ({{ ubiCount }})</button>
      <button v-if="romsCount > 0" class="chip" :class="{ active: filter === 'roms' }" @click="filter = 'roms'">Console ROMs ({{ romsCount }})</button>
      <button v-if="customCount > 0" class="chip" :class="{ active: filter === 'custom' }" @click="filter = 'custom'">Custom Added ({{ customCount }})</button>
      <button class="chip" :class="{ active: filter === 'mc_must' }" @click="filter = 'mc_must'">Metacritic 85+</button>
      <button class="chip" :class="{ active: filter === 'fav' }" @click="filter = 'fav'">★ Favorites</button>
      <button class="chip" :class="{ active: filter === 'hdr_any' }" @click="filter = 'hdr_any'">1200-Nit HDR</button>
      <button class="chip" :class="{ active: filter === 'has_ach' }" @click="filter = 'has_ach'">Achievements ({{ nonHiddenGames.filter(g => g.achievementsTotal > 0).length }})</button>
      <button class="chip" :class="{ active: filter === 'couch_coop' }" @click="filter = 'couch_coop'">Couch Co-Op</button>
      <button class="chip" :class="{ active: filter === 'weekend' }" @click="filter = 'weekend'">Beat &lt;10h</button>
      <button class="chip" :class="{ active: filter === 'crt_arcade' }" @click="filter = 'crt_arcade'">480Hz CRT</button>
      <button class="chip" :class="{ active: filter === 'optiscaler' }" @click="filter = 'optiscaler'">FSR 4</button>
      <button v-if="hiddenCount > 0 || filter === 'hidden'" class="chip copper" :class="{ active: filter === 'hidden' }" @click="filter = filter === 'hidden' ? 'all' : 'hidden'">
        Hidden ({{ hiddenCount }})
      </button>
      <button
        class="btn btn-sm btn-amber"
        :class="gamesTotalFilterCount > 0 ? 'tab-active' : 'tab-idle'"
        :disabled="gamesTotalFilterCount === 0"
        title="Reset all active store chips, grouping, search &amp; facet filters"
        @click="clearAllGamesLibraryFilters"
      >
        <BreezeIcon name="x" :size="11" /> Clear All Filters{{ gamesTotalFilterCount > 0 ? ` (${gamesTotalFilterCount})` : '' }}
      </button>
    </div>

    <div style="font-size:12px;color:var(--text-muted);margin-bottom:10px;display:flex;justify-content:space-between;align-items:center;">
      <span>Showing <strong>{{ viewMode === 'details' ? Math.min(detailsShownLimit, filteredGames.length) : visibleGames.length }}</strong> of <strong>{{ filteredGames.length }}</strong> matching games</span>
      <button v-if="viewMode !== 'details' && filteredGames.length > shownLimit" class="btn btn-sm btn-cyan" @click="shownLimit = filteredGames.length">
        Show All {{ filteredGames.length }} Matching Games
      </button>
    </div>

    <!-- =================================================================== -->
    <!-- VIEW MODE 1: PLAYNITE CLASSIC DETAILS SPLIT VIEW (MASTER + DOSSIER) -->
    <!-- =================================================================== -->
    <div v-if="viewMode === 'details'" class="pn-details-layout">
      <div ref="detailsSidebarRef" class="pn-details-sidebar card" @scroll.passive="onDetailsSidebarScroll">
        <div
          v-for="g in filteredGames.slice(0, detailsShownLimit)"
          :key="g.id"
          class="pn-sidebar-row"
          :class="{ active: detailsPrimaryGame?.id === g.id }"
          @click="detailsSelectedId = g.id"
        >
          <input v-if="bulkMode && !g._isAddedOnly" type="checkbox" :checked="isSelected(g.id)" @click.stop="toggleSelect(g.id, $event)" />
          <div style="position:relative;flex-shrink:0;">
            <img
              :src="g._isAddedOnly ? (g._coverUrl || fallbackGameSvgUrl(g.name, g.source)) : gameCoverUrl(g)"
              @error="$event.target.src = fallbackGameSvgUrl(g.name, g.source)"
              class="pn-sidebar-thumb"
              loading="lazy"
            />
            <IosDownloadOverlay :download="getActiveMediaDownload('game', g)" :compact="true" />
          </div>
          <div style="min-width:0;flex:1;">
            <div style="font-size:12.3px;font-weight:700;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :style="g.isInstalled === false ? 'color:var(--text-muted);' : 'color:var(--text-main);'">
              {{ g.isFavorite ? '★ ' : '' }}{{ g.name }}
            </div>
            <div style="font-size:10.5px;color:var(--text-dim);display:flex;gap:5px;align-items:center;flex-wrap:wrap;">
              <span>{{ g.source }}<template v-if="g._extraStoresCount > 0"> +{{ g._extraStoresCount }}</template></span>
              <span v-if="g.playtimeHours > 0">• {{ g.playtimeHours }}h</span>
              <span v-if="g.metacriticScore > 0">• MC {{ g.metacriticScore }}</span>
              <span v-if="getGameSemanticHit(g)" class="badge badge-cyan" style="font-size:9px;padding:0 4px;">Semantic Match</span>
            </div>
          </div>
        </div>
        <div v-if="filteredGames.length > detailsShownLimit" style="text-align:center;padding:8px;">
          <button class="btn btn-sm btn-cyan" @click="detailsShownLimit = Math.min(filteredGames.length, detailsShownLimit + 240)">
            Load More ({{ detailsShownLimit }} / {{ filteredGames.length }})
          </button>
        </div>
        <div ref="detailsSidebarSentinel" style="width:100%;height:4px;pointer-events:none;"></div>
      </div>

      <div v-if="detailsActiveGame" class="pn-details-pane card">
        <!-- Hero Wallpaper Banner -->
        <div class="pn-hero-banner">
          <img
            :src="gameCoverUrl(detailsActiveGame, 'hero')"
            @error="$event.target.src = gameCoverUrl(detailsActiveGame, 'cover')"
            class="pn-hero-img"
          />
          <div class="pn-hero-overlay">
            <div style="position:relative;flex-shrink:0;border-radius:8px;overflow:hidden;">
              <img
                :src="detailsActiveGame._isAddedOnly ? (detailsActiveGame._coverUrl || fallbackGameSvgUrl(detailsActiveGame.name, detailsActiveGame.source)) : gameCoverUrl(detailsActiveGame, 'cover')"
                @error="$event.target.src = fallbackGameSvgUrl(detailsActiveGame.name, detailsActiveGame.source)"
                class="pn-hero-poster"
              />
              <IosDownloadOverlay :download="getActiveMediaDownload('game', detailsActiveGame)" />
            </div>
            <div style="min-width:0;flex:1;">
              <h2 style="font-size:22px;font-weight:900;margin:0 0 6px 0;">{{ detailsActiveGame.name }}</h2>
              <div style="display:flex;gap:6px;flex-wrap:wrap;align-items:center;">
                <span class="score-pill score-match">{{ detailsActiveGame.matchPct || 85 }}% Match</span>
                <MetacriticBadge :score="detailsActiveGame.metacriticScore" :url="detailsActiveGame.metacriticUrl" />
                <span v-if="detailsActiveGame.scorePct > 0" class="score-pill score-steam">{{ detailsActiveGame.scorePct }}%</span>
                <span class="badge" :class="detailsActiveGame.isInstalled !== false ? 'badge-emerald' : 'badge-indigo'">
                  {{ detailsActiveGame.isInstalled !== false ? `Installed (${detailsActiveGame.source})` : `Cloud (${detailsActiveGame.source})` }}
                </span>
                <span v-if="detailsActiveGame.hdrStatus && detailsActiveGame.hdrStatus !== 'SDR'" class="badge badge-gold">{{ detailsActiveGame.hdrStatus }}</span>
                <span v-if="detailsActiveGame.playtimeHours > 0" class="badge badge-cyan">{{ detailsActiveGame.playtimeHours }} hrs played</span>
                <span v-if="detailsActiveGame.achievementsTotal > 0" class="badge badge-gold">Ach {{ detailsActiveGame.achievementsUnlocked }}/{{ detailsActiveGame.achievementsTotal }}</span>
              </div>
            </div>
          </div>
        </div>

        <!-- Multi-Store Duplicate Copy Switcher -->
        <div v-if="detailsPrimaryGame?._copies?.length > 1" style="margin:12px 0;padding:8px 12px;background:var(--surface-row);border:1px solid var(--border);border-radius:8px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          <strong style="font-size:12px;color:var(--text-cyan);">Owned Store Copies ({{ detailsPrimaryGame._copies.length }}):</strong>
          <button
            v-for="cp in detailsPrimaryGame._copies"
            :key="cp.id"
            class="btn btn-sm btn-emerald"
            :class="detailsActiveGame.id === cp.id ? 'tab-active' : 'tab-idle'"
            @click="detailsCopyId = cp.id"
          >
            {{ cp.source }} ({{ cp.isInstalled !== false ? 'Installed' : 'Cloud' }}{{ cp.playtimeHours > 0 ? ` • ${cp.playtimeHours}h` : '' }})
          </button>
        </div>

        <!-- Primary Action Bar -->
        <div class="btn-row" style="margin:12px 0;flex-wrap:wrap;">
          <button v-if="detailsActiveGame._isAddedOnly" class="btn btn-emerald" @click="jumpToHydraDownload(detailsActiveGame.name)">
            <BreezeIcon name="download" :size="13" /> Download via Hydra
          </button>
          <button v-else-if="detailsActiveGame.isInstalled !== false" class="btn btn-emerald" @click="quickAutoTuneAndLaunch('game', detailsActiveGame)">
            <BreezeIcon name="play" :size="13" /> Play ({{ detailsActiveGame.source }})
          </button>
          <template v-else>
            <button class="btn btn-emerald" @click="installOwnedGame(detailsActiveGame)">
              <BreezeIcon name="download" :size="13" /> Install ({{ detailsActiveGame.source }})
            </button>
            <button class="btn btn-cyan" @click="jumpToHydraDownload(detailsActiveGame.name)" title="Download directly inside Ultimate Control Center via 24 built-in sources (no external launcher needed)">
              <BreezeIcon name="download" :size="13" /> Hydra (No Launcher)
            </button>
          </template>

          <button
            v-for="act in (detailsActiveGame.additionalActions || [])"
            :key="act.id"
            class="btn btn-sm btn-teal"
            @click="runCustomGameAction(detailsActiveGame, act)"
          >
            <BreezeIcon name="play" :size="11" /> {{ act.name }}
          </button>

          <button v-if="!detailsActiveGame._isAddedOnly" class="btn btn-pink" @click="openWatchOrPlayTogether('game', detailsActiveGame)" title="Play Together With Friends (Shared Library Version Check, DRM-Free UDP LAN Relay &amp; 120 FPS Couch Stream)">
            <BreezeIcon name="users" :size="13" /> Play Together
          </button>
          <button v-if="!detailsActiveGame._isAddedOnly && detailsActiveGame.isInstalled !== false" class="btn btn-teal" :disabled="detailsPreflightBusy" @click="runDetailsPreflight" title="Zero-LLM Pre-Launch Preflight: Checks missing PE DLLs, proxy bitness, 0-byte configs, unextracted archives, dGPU pin, High-DPI, 4GB LAA, Unity jobs &amp; crash dumps">
            <BreezeIcon name="activity" :size="13" /> {{ detailsPreflightBusy ? 'Checking…' : 'Preflight Check' }}
          </button>
          <button v-if="!detailsActiveGame._isAddedOnly" class="btn btn-cyan" @click="store.gameStudioId = detailsActiveGame.id">
            <BreezeIcon name="settings" :size="13" /> Open 4-Tab Game Dossier
          </button>
          <button v-if="!detailsActiveGame._isAddedOnly" class="btn btn-gold" @click="loadDetailsTrailer">
            <BreezeIcon name="film" :size="13" /> {{ detailsTrailerOpen ? 'Hide Trailer' : 'Watch HD Trailer' }}
          </button>
          <button v-if="!detailsActiveGame._isAddedOnly" class="btn btn-sm btn-cyan" @click="openAutoTuneModal('game', detailsActiveGame)">
            Hardware Recipe
          </button>
          <button v-if="!detailsActiveGame._isAddedOnly" class="btn btn-sm btn-gold" :class="detailsActiveGame.isFavorite ? 'tab-active' : 'tab-idle'" @click="toggleFav(detailsActiveGame)">
            ★ {{ detailsActiveGame.isFavorite ? 'Favorited' : 'Favorite' }}
          </button>
          <button v-if="!detailsActiveGame._isAddedOnly" class="btn btn-sm btn-amber" @click="toggleHideSingle(detailsActiveGame)">
            {{ detailsActiveGame.isHidden ? 'Unhide' : 'Hide' }}
          </button>
        </div>

        <!-- Inline Zero-LLM Pre-Launch Preflight Strip -->
        <div v-if="detailsPreflight && detailsPreflight.name === detailsActiveGame.name" class="card" :class="detailsPreflight.failCount > 0 ? 'accent-rose' : (detailsPreflight.warnCount > 0 ? 'accent-amber' : 'accent-emerald')" style="margin-bottom:12px;padding:10px 12px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;">
            <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
              <span class="badge" :class="detailsPreflight.failCount > 0 ? 'badge-rose' : (detailsPreflight.warnCount > 0 ? 'badge-amber' : 'badge-emerald')">
                Preflight {{ detailsPreflight.healthScore }}/100
              </span>
              <strong style="font-size:12.4px;">Pre-Launch Health &amp; Optimization Check ({{ detailsPreflight.arch }})</strong>
            </div>
            <div class="btn-row">
              <button v-if="detailsPreflight.failCount + detailsPreflight.warnCount > 0" class="btn btn-sm btn-emerald" :disabled="detailsPreflightBusy" @click="fixDetailsPreflight">
                <BreezeIcon name="zap" :size="12" /> 1-Click Fix &amp; Re-Verify
              </button>
              <button class="btn btn-sm btn-rose" @click="detailsPreflight = null"><BreezeIcon name="x" :size="11" /></button>
            </div>
          </div>
          <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(260px,1fr));gap:5px;font-size:11.4px;">
            <div v-for="c in detailsPreflight.checks" :key="c.id" style="padding:5px 8px;border-radius:6px;background:var(--surface-row);">
              <span class="badge" :class="c.status === 'pass' ? 'badge-emerald' : (c.status === 'fail' ? 'badge-rose' : (c.status === 'warn' ? 'badge-amber' : 'badge-cyan'))" style="margin-right:5px;">{{ c.status.toUpperCase() }}</span>
              <strong>{{ c.title }}</strong>
              <div style="color:var(--text-muted);margin-top:2px;">{{ c.detail }}</div>
            </div>
          </div>
        </div>

        <!-- Inline Trailer in Details View -->
        <div v-if="detailsTrailerOpen" style="margin-bottom:12px;padding:10px;background:var(--bg-panel);border:1px solid var(--border);border-radius:10px;">
          <div v-if="detailsTrailerBusy" style="font-size:12px;color:var(--text-cyan);">Loading official HD trailer...</div>
          <video
            v-else-if="detailsTrailer?.ok && detailsTrailer.isDirectVideo && detailsTrailer.videoUrl"
            :src="detailsTrailer.videoUrl"
            :poster="detailsTrailer.thumbnailUrl || ''"
            controls
            autoplay
            style="width:100%;max-height:340px;border-radius:8px;background:var(--bg-oled);display:block;"
          ></video>
          <div v-else style="font-size:12px;color:var(--text-muted);">
            {{ detailsTrailer?.message || 'No direct Steam trailer stream found.' }}
            <button v-if="detailsTrailer?.youtubeSearchUrl" class="btn btn-sm btn-purple" style="margin-left:8px;" @click="openExternalUrl(detailsTrailer.youtubeSearchUrl)">Open YouTube Trailer</button>
          </div>
        </div>

        <!-- 8-State Completion Bar -->
        <div v-if="!detailsActiveGame._isAddedOnly" class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;gap:5px;">
          <span style="font-size:11.5px;color:var(--text-muted);font-weight:700;">Status:</span>
          <button
            v-for="(lbl, key) in STATUS_LABELS"
            :key="key"
            class="btn btn-sm btn-cyan"
            :class="(detailsActiveGame.completionStatus || 'unstarted') === key ? 'tab-active' : 'tab-idle'"
            @click="setItemProgress('game', detailsActiveGame.id, key, null, detailsActiveGame.genres || [])"
          >{{ lbl }}</button>
        </div>

        <p v-if="detailsActiveGame.summary" style="font-size:13px;line-height:1.6;color:var(--text-main);margin-bottom:12px;">
          {{ detailsActiveGame.summary }}
        </p>

        <!-- Metadata Specs Grid -->
        <div class="grid-2" style="gap:10px;font-size:12px;">
          <div style="background:var(--surface-row);padding:10px 12px;border-radius:8px;line-height:1.7;">
            <div><strong style="color:var(--text-muted);">Genres:</strong> {{ (detailsActiveGame.genres || []).join(' • ') || '–' }}</div>
            <div><strong style="color:var(--text-muted);">Developer:</strong> {{ detailsActiveGame.developer || '–' }}</div>
            <div><strong style="color:var(--text-muted);">Publisher:</strong> {{ detailsActiveGame.publisher || '–' }}</div>
            <div><strong style="color:var(--text-muted);">Release Year:</strong> {{ detailsActiveGame.releaseYear || '–' }}</div>
            <div v-if="detailsActiveGame.series"><strong style="color:var(--text-muted);">Series:</strong> {{ detailsActiveGame.series }}</div>
          </div>
          <div style="background:var(--surface-row);padding:10px 12px;border-radius:8px;line-height:1.7;">
            <div><strong style="color:var(--text-muted);">Playtime:</strong> {{ detailsActiveGame.playtimeHours || 0 }} hrs<template v-if="detailsActiveGame.playCount > 0"> ({{ detailsActiveGame.playCount }} sessions)</template></div>
            <div><strong style="color:var(--text-muted);">Last Played:</strong> {{ detailsActiveGame.lastPlayed || 'Never' }}</div>
            <div><strong style="color:var(--text-muted);">HLTB Estimate:</strong> {{ detailsActiveGame.estHours ? `${detailsActiveGame.estHours} hrs` : '–' }}</div>
            <div><strong style="color:var(--text-muted);">Disk Size:</strong> {{ detailsActiveGame.sizeGb ? `${detailsActiveGame.sizeGb} GB` : '–' }}</div>
            <div v-if="detailsActiveGame.dir" style="white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="detailsActiveGame.dir"><strong style="color:var(--text-muted);">Folder:</strong> {{ detailsActiveGame.dir }}</div>
          </div>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- VIEW MODE 2: PLAYNITE SORTABLE LIST / TABLE VIEW (WITH GROUPING)    -->
    <!-- =================================================================== -->
    <div v-else-if="viewMode === 'table'">
      <div v-for="grp in groupedSections" :key="grp.key" style="margin-bottom:16px;">
        <div v-if="grp.label" class="pn-group-heading">{{ grp.label }}</div>
        <div class="card" style="padding:0;overflow-x:auto;">
          <table style="width:100%;border-collapse:collapse;font-size:12.2px;">
            <thead>
              <tr style="text-align:left;color:var(--text-muted);border-bottom:1px solid var(--border);background:var(--surface-row);">
                <th v-if="bulkMode" style="padding:8px 10px;width:32px;"></th>
                <th style="padding:8px 10px;cursor:pointer;" @click="sortTableBy('name')">Title ↕</th>
                <th style="padding:8px 10px;">Store</th>
                <th style="padding:8px 10px;">Status</th>
                <th style="padding:8px 10px;cursor:pointer;" @click="sortTableBy('played')">Hours ↕</th>
                <th style="padding:8px 10px;cursor:pointer;" @click="sortTableBy('recent')">Last Played ↕</th>
                <th style="padding:8px 10px;cursor:pointer;" @click="sortTableBy('metacritic')">MC ↕</th>
                <th style="padding:8px 10px;cursor:pointer;" @click="sortTableBy('score')">Steam % ↕</th>
                <th style="padding:8px 10px;">HDR / Tech</th>
                <th style="padding:8px 10px;cursor:pointer;" @click="sortTableBy('size')">Size ↕</th>
                <th style="padding:8px 10px;cursor:pointer;" @click="sortTableBy('year')">Year ↕</th>
                <th style="padding:8px 10px;text-align:right;">Actions</th>
              </tr>
            </thead>
            <tbody>
              <tr
                v-for="g in grp.items"
                :key="g.id"
                style="border-bottom:1px solid var(--border-subtle);"
                @mouseenter="setAmbientAura(g._isAddedOnly ? (g._coverUrl || '') : gameCoverUrl(g))"
              >
                <td v-if="bulkMode" style="padding:6px 10px;">
                  <input v-if="!g._isAddedOnly" type="checkbox" :checked="isSelected(g.id)" @change="toggleSelect(g.id)" />
                </td>
                <td style="padding:7px 10px;font-weight:700;cursor:pointer;" @click="g._isAddedOnly ? jumpToHydraDownload(g.name) : (store.gameStudioId = g.id)">
                  <span v-if="g.isFavorite" style="color:var(--text-gold);margin-right:4px;">★</span>
                  {{ g.name }}
                  <span v-if="getGameSemanticHit(g)" class="badge badge-cyan" style="margin-left:5px;font-size:9.5px;">Semantic Match</span>
                </td>
                <td style="padding:7px 10px;">
                  <span class="badge" :class="g.isInstalled !== false ? 'badge-emerald' : 'badge-indigo'">{{ g.source }}</span>
                  <span v-if="g._extraStoresCount > 0" class="badge badge-cyan" style="margin-left:4px;" :title="g._allStores.join(' • ')">+{{ g._extraStoresCount }}</span>
                </td>
                <td style="padding:7px 10px;color:var(--text-muted);">
                  <span v-if="getActiveMediaDownload('game', g)" class="badge badge-emerald" style="cursor:pointer;font-weight:800;" @click.stop="switchTab('tab-downloads')">{{ formatDownloadingBadge(getActiveMediaDownload('game', g)) }}</span>
                  <template v-else>{{ STATUS_LABELS[g.completionStatus || 'unstarted'] || g.completionStatus }}</template>
                </td>
                <td style="padding:7px 10px;">{{ g.playtimeHours > 0 ? `${g.playtimeHours}h` : '–' }}</td>
                <td style="padding:7px 10px;color:var(--text-muted);">{{ g.lastPlayed || '–' }}</td>
                <td style="padding:7px 10px;"><MetacriticBadge v-if="g.metacriticScore > 0" :score="g.metacriticScore" :url="g.metacriticUrl" /><span v-else>–</span></td>
                <td style="padding:7px 10px;">{{ g.scorePct > 0 ? `${g.scorePct}%` : '–' }}</td>
                <td style="padding:7px 10px;">
                  <span v-if="g.hdrStatus && g.hdrStatus !== 'SDR'" class="badge badge-gold">{{ g.hdrStatus }}</span>
                  <span v-else style="color:var(--text-dim);">SDR</span>
                </td>
                <td style="padding:7px 10px;color:var(--text-muted);">{{ g.sizeGb > 0 ? `${g.sizeGb} GB` : '–' }}</td>
                <td style="padding:7px 10px;color:var(--text-muted);">{{ g.releaseYear > 1950 ? g.releaseYear : '–' }}</td>
                <td style="padding:7px 10px;text-align:right;white-space:nowrap;">
                  <button v-if="g._isAddedOnly" class="btn btn-sm btn-emerald" @click="jumpToHydraDownload(g.name)">Download</button>
                  <button v-else-if="g.isInstalled !== false" class="btn btn-sm btn-emerald" @click="quickAutoTuneAndLaunch('game', g)">Play</button>
                  <template v-else>
                    <button class="btn btn-sm btn-indigo" @click="installOwnedGame(g)">Install</button>
                    <button class="btn btn-sm btn-cyan" style="margin-left:4px;" title="Download directly inside Ultimate Control Center (no external launcher needed)" @click="jumpToHydraDownload(g.name)">Hydra</button>
                  </template>
                  <button v-if="!g._isAddedOnly" class="btn btn-sm btn-cyan" style="margin-left:4px;" @click="store.gameStudioId = g.id">Studio</button>
                  <button v-if="filter === 'hidden'" class="btn btn-sm btn-amber" style="margin-left:4px;" @click="toggleHideSingle(g)">Unhide</button>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- VIEW MODE 3: POSTER GRID VIEW (WITH GROUPING, MULTI-STORE & BULK)   -->
    <!-- =================================================================== -->
    <div v-else-if="!store.games.length && !addedOnlyGames.length && !store.dash" class="ucc-shimmer-grid">
      <div v-for="n in 12" :key="n" class="ucc-skeleton-card"></div>
    </div>
    <template v-else>
      <div v-for="grp in groupedSections" :key="grp.key" style="margin-bottom:18px;">
        <div v-if="grp.label" class="pn-group-heading">{{ grp.label }}</div>
        <div class="poster-grid">
          <div
            v-for="g in grp.items"
            :key="g.id"
            class="poster-card"
            :class="{ 'selected-card': bulkMode && isSelected(g.id) }"
            @mouseenter="setAmbientAura(g._isAddedOnly ? (g._coverUrl || '') : gameCoverUrl(g))"
            @contextmenu.prevent="openGameQuickMenu($event, g)"
          >
            <div class="poster-wrap" style="cursor:pointer;" @click="bulkMode && !g._isAddedOnly ? toggleSelect(g.id) : (g._isDownloadingOnly ? switchTab('tab-downloads') : (g._isAddedOnly ? jumpToHydraDownload(g.name) : (store.gameStudioId = g.id)))">
              <div v-if="!g._isAddedOnly && !bulkMode" class="poster-quick-dock" @click.stop>
                <button v-if="g.isInstalled !== false" class="btn btn-sm btn-emerald" title="Play with Experience settings" @click="quickAutoTuneAndLaunch('game', g)"><BreezeIcon name="play" :size="12" /></button>
                <button v-else class="btn btn-sm btn-cyan" title="Download via Hydra (24 Sources)" @click="jumpToHydraDownload(g.name)"><BreezeIcon name="download" :size="12" /></button>
                <button class="btn btn-sm btn-pink" title="Play Together With Friends" @click="openWatchOrPlayTogether('game', g)"><BreezeIcon name="users" :size="12" /></button>
                <button class="btn btn-sm btn-teal" title="Hardware Auto-Tune Recipe" @click="openAutoTuneModal('game', g)"><BreezeIcon name="sliders" :size="12" /></button>
                <button class="btn btn-sm btn-cyan" title="4-Tab Game Dossier &amp; Mods" @click="store.gameStudioId = g.id"><BreezeIcon name="settings" :size="12" /></button>
              </div>
              <img v-if="g._isAddedOnly && g._coverUrl" class="poster-img" loading="lazy" :src="g._coverUrl" :alt="g.name" @error="$event.target.src = fallbackGameSvgUrl(g.name, g.source)" />
              <img v-else-if="g._isDownloadingOnly" class="poster-img" loading="lazy" :src="fallbackGameSvgUrl(g.name, g.source)" :alt="g.name" />
              <div v-else-if="g._isAddedOnly" class="poster-img" style="display:flex;align-items:center;justify-content:center;background:var(--bg-input);color:var(--text-indigo);font-size:12px;font-weight:700;">ADDED</div>
              <img v-else class="poster-img" loading="lazy" :src="gameCoverUrl(g)" :alt="g.name" @error="$event.target.src = fallbackGameSvgUrl(g.name, g.source)" />
              <IosDownloadOverlay :download="getActiveMediaDownload('game', g)" />
              <div class="poster-overlay-top">
                <div style="display:flex;gap:4px;flex-wrap:wrap;align-items:center;">
                  <input v-if="bulkMode && !g._isAddedOnly" type="checkbox" :checked="isSelected(g.id)" @click.stop="toggleSelect(g.id, $event)" style="width:16px;height:16px;cursor:pointer;" />
                  <span
                    v-if="getActiveMediaDownload('game', g)"
                    class="badge badge-emerald"
                    style="cursor:pointer;font-weight:800;"
                    title="Click to open Downloads &amp; Queue"
                    @click.stop="switchTab('tab-downloads')"
                  >{{ formatDownloadingBadge(getActiveMediaDownload('game', g)) }}</span>
                  <span v-else-if="g._isAddedOnly" class="badge badge-indigo">Added</span>
                  <span v-if="g.isHidden" class="badge badge-amber">Hidden</span>
                  <span v-if="getGameSemanticHit(g)" class="badge badge-cyan" :title="`Multilingual E5 / Concept Match (${getGameSemanticHit(g).scorePct}%)`">Semantic Match</span>
                  <span v-if="g.downloadedTs && g.downloadedTs >= (Date.now()/1000 - 7*86400)" class="badge badge-emerald">NEW</span>
                  <MetacriticBadge :score="g.metacriticScore" :url="g.metacriticUrl" />
                  <span v-if="g.scorePct > 0" class="score-pill score-steam">{{ g.scorePct }}%</span>
                  <span v-if="g.completionStatus === 'finished' || g.completionStatus === 'mastered'" class="badge badge-emerald">✓</span>
                </div>
                <button v-if="!g._isAddedOnly" class="poster-icon-btn" :class="{ 'active-fav': g.isFavorite }" @click="toggleFav(g, $event)" title="Toggle Favorite">★</button>
              </div>
              <div class="poster-gradient-bottom">
                <span class="score-pill score-match" :title="(g.matchReasons || []).join(' • ')">{{ g.matchPct || 80 }}%</span>
                <span v-if="g.isInstalled === false" class="badge badge-indigo">{{ g.source }}</span>
                <span v-else class="badge badge-emerald">{{ g.source }}</span>
                <span v-if="g._extraStoresCount > 0" class="badge badge-cyan" :title="`Owned across: ${g._allStores.join(' • ')}`">+{{ g._extraStoresCount }} Store</span>
                <span v-if="g.hdrStatus !== 'SDR'" class="badge badge-gold">{{ g.hdrStatus }}</span>
                <span v-if="g.esrb" class="badge badge-amber" :title="(g.esrbDescriptors || []).join(' • ')">ESRB {{ g.esrb }}</span>
                <span v-if="g.usk" class="badge badge-copper" :title="(g.uskDescriptors || []).join(' • ')">USK {{ g.usk }}</span>
                <span v-if="g.deckStatus === 3" class="badge badge-teal" title="Steam Deck Verified">Deck ✓</span>
                <span v-if="g.hasSingleInstanceCoopMod" class="badge badge-lime" :title="`${g.coopModName} — Click Mods for Solo vs. 1-Proc Co-Op!`">1P-CoOp</span>
                <span v-else-if="g.hasCloudCoopMod" class="badge badge-indigo" :title="`Cloud Co-Op Ready: ${g.cloudCoopModName} (${g.cloudCoopModPlayers}) — ${g.cloudCoopModSummary}`">Cloud {{ g.cloudCoopModPlayers }}</span>
                <span v-else-if="g.nucleusHandler" class="badge badge-pink" title="Nucleus 2-Screen / Split-Screen Ready">Split</span>
                <span v-if="g.achievementsTotal > 0" class="badge badge-gold" :title="`Achievements (${g.achievementsSource}): ${g.achievementsUnlocked}/${g.achievementsTotal} (${g.achievementsPct}%)`">Ach {{ g.achievementsUnlocked }}/{{ g.achievementsTotal }}</span>
                <span v-if="g.hasJournal" class="badge badge-pink" :title="`Couple Journal: ${g.journalWhereLeftOff || 'Saved progress notes'}`">Notes</span>
                <span v-if="g.sizeGb > 0" class="badge badge-amber">{{ g.sizeGb }}GB</span>
                <span v-if="g.playtimeHours > 0" class="badge badge-cyan">{{ g.playtimeHours }}h</span>
                <span v-for="lbl in getItemLabels('game', g.id).slice(0, 2)" :key="lbl" class="badge badge-teal">{{ lbl }}</span>
              </div>
            </div>
            <div class="poster-body">
              <div>
                <div class="poster-title" :title="g.name">{{ g.name }}</div>
                <button v-if="g.sharedTargetId && mergeDuplicates" class="btn btn-sm btn-cyan" :title="targetSummary(g)" @click.stop="changeGrouping(g.sharedTargetId, !!g._copies)">{{ g._copies ? g._copies.length + ' records · Split' : 'Same EXE · Group' }}</button>
                <div class="poster-sub">{{ (g.genres || []).slice(0, 3).join(' • ') || (g.developer || `${g.source} Library`) }}</div>
              </div>
              <div v-if="g._isAddedOnly" class="btn-row">
                <button v-if="getActiveMediaDownload('game', g)" class="btn btn-sm btn-emerald" style="flex:1;" @click="switchTab('tab-downloads')">
                  <BreezeIcon name="download" :size="12" /> {{ formatDownloadingBadge(getActiveMediaDownload('game', g)) }}
                </button>
                <button v-else class="btn btn-sm btn-emerald" style="flex:1;" @click="jumpToHydraDownload(g.name)"><BreezeIcon name="download" :size="12" /> Download</button>
                <button v-if="g._savedId" class="btn btn-sm btn-teal" title="Add to Collection / Custom Labels" @click="openCollectionPicker('game', { itemId: g._savedId, title: g.name, subtitle: 'Added Game', coverUrl: g._coverUrl || '', source: 'game' })"><BreezeIcon name="tag" :size="12" /></button>
                <button v-if="g._savedId" class="btn btn-sm btn-rose" title="Remove from Library" @click="removeFromSavedLibrary('game', g._savedId)"><BreezeIcon name="x" :size="12" /></button>
              </div>
              <div v-else-if="g.isHidden" class="btn-row">
                <button class="btn btn-sm btn-amber" style="flex:1;" @click="toggleHideSingle(g)">Unhide Game</button>
                <button class="btn btn-sm btn-cyan" @click="store.gameStudioId = g.id" title="Open 4-Tab Game Dossier"><BreezeIcon name="settings" :size="13" /></button>
              </div>
              <div v-else-if="g.isInstalled !== false" class="btn-row">
                <button class="btn btn-sm btn-emerald" style="flex:1;" title="Play with current session settings" @click="quickAutoTuneAndLaunch('game', g)"><BreezeIcon name="play" :size="12" /> Play</button>
                <button class="btn btn-sm btn-pink" title="Play Together With Friends (LAN Relay / Parity Check / Couch Stream)" @click="openWatchOrPlayTogether('game', g)"><BreezeIcon name="users" :size="12" /></button>
                <button class="btn btn-sm btn-teal" title="Add to Collection / Custom Labels" @click="openCollectionPicker('game', { itemId: g.id, title: g.name, subtitle: g.source || 'PC', coverUrl: gameCoverUrl(g), source: 'game' })"><BreezeIcon name="tag" :size="12" /></button>
                <button class="btn btn-sm btn-lime" title="Open 4-Tab Game Dossier (Graphics, HDR, Mods, Workshop, Controller &amp; Drive Move)" @click="store.gameStudioId = g.id"><BreezeIcon name="settings" :size="13" /></button>
              </div>
              <div v-else class="btn-row">
                <button v-if="getActiveMediaDownload('game', g)" class="btn btn-sm btn-emerald" style="flex:1;" @click="switchTab('tab-downloads')">
                  <BreezeIcon name="download" :size="12" /> {{ formatDownloadingBadge(getActiveMediaDownload('game', g)) }}
                </button>
                <button v-else class="btn btn-sm btn-emerald" style="flex:1;" :title="`1-Click Install via ${g.source}`" @click="installOwnedGame(g)"><BreezeIcon name="download" :size="12" /> Install</button>
                <button class="btn btn-sm btn-teal" title="Add to Collection / Custom Labels" @click="openCollectionPicker('game', { itemId: g.id, title: g.name, subtitle: g.source || 'PC', coverUrl: gameCoverUrl(g), source: 'game' })"><BreezeIcon name="tag" :size="12" /></button>
                <button class="btn btn-sm btn-cyan" title="Fast Download via Hydra (24 Sources)" @click="jumpToHydraDownload(g.name)"><BreezeIcon name="download" :size="12" /> Hydra</button>
                <button class="btn btn-sm btn-gold" title="4-Tab Game Dossier, Video Trailer, Edit Metadata/Art & Pre-Tune" @click="store.gameStudioId = g.id"><BreezeIcon name="info" :size="13" /></button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div v-if="filteredGames.length > shownLimit" style="margin-top:18px;display:flex;justify-content:center;gap:12px;">
        <button class="btn btn-cyan" @click="shownLimit += 240">Load 240 More Games ({{ shownLimit }} / {{ filteredGames.length }})</button>
        <button class="btn btn-cyan" @click="shownLimit = filteredGames.length">Show All {{ filteredGames.length }} Games</button>
      </div>
    </template>
    <div v-if="viewMode !== 'details'" ref="gamesScrollSentinel" style="width:100%;height:4px;pointer-events:none;"></div>
  </section>
</template>

<style scoped>
.drop-highlight {
  outline: 2px dashed var(--emerald);
  outline-offset: -6px;
}
.selected-card {
  outline: 2px solid var(--gold);
}
.pn-group-heading {
  font-size: 14px;
  font-weight: 800;
  color: var(--text-cyan);
  margin: 6px 0 10px 0;
  padding-bottom: 5px;
  border-bottom: 1px solid var(--border);
}
.pn-details-layout {
  display: grid;
  grid-template-columns: 310px 1fr;
  gap: 14px;
  align-items: start;
}
@media (max-width: 980px) {
  .pn-details-layout {
    grid-template-columns: 1fr;
  }
}
.pn-details-sidebar {
  max-height: 76vh;
  overflow-y: auto;
  padding: 6px;
  display: flex;
  flex-direction: column;
  gap: 3px;
}
.pn-sidebar-row {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 5px 7px;
  border-radius: 7px;
  cursor: pointer;
  border: 1px solid transparent;
}
.pn-sidebar-row:hover {
  background: var(--surface-row);
}
.pn-sidebar-row.active {
  background: var(--surface-row);
  border-color: var(--cyan);
}
.pn-sidebar-thumb {
  width: 28px;
  height: 38px;
  object-fit: cover;
  border-radius: 4px;
  flex-shrink: 0;
}
.pn-details-pane {
  padding: 14px;
}
.pn-hero-banner {
  position: relative;
  border-radius: 12px;
  overflow: hidden;
  min-height: 210px;
  border: 1px solid var(--border);
  background: var(--bg-oled);
}
.pn-hero-img {
  width: 100%;
  height: 225px;
  object-fit: cover;
  opacity: 0.42;
  display: block;
}
.pn-hero-overlay {
  position: absolute;
  inset: 0;
  display: flex;
  align-items: flex-end;
  gap: 16px;
  padding: 16px;
  background: linear-gradient(to top, var(--bg-card) 8%, transparent 92%);
}
.pn-hero-poster {
  width: 96px;
  aspect-ratio: 2 / 3;
  object-fit: cover;
  border-radius: 8px;
  border: 1px solid var(--border);
  flex-shrink: 0;
}
</style>
