<script setup>
import { ref, computed, watch, nextTick, onMounted, onUnmounted } from 'vue';
import {
  store, api, notify, setAmbientAura, openExternalUrl, runAskGameCheck, switchTab, navigateToFeature,
  openCollectionPicker, getItemLabels, isInSavedLibrary, toggleSavedLibrary, addToSavedLibrary, matchPctForMode,
  openHydraModal, getActiveMediaDownload, formatDownloadingBadge, ensureSavedLibraryOnDownloadStart, pollDownloadsBadge, freezeCatalogItemsRaw
} from '../stores/appStore';
import { playUniversalTrack } from '../composables/useJukebox';
import { QUALITY_TIERS, estimateMbForCount, estimateMbForSeconds, formatSize } from '../utils/musicQuality';
import BreezeIcon from '../components/BreezeIcon.vue';
import DiscoverFilmPoster from '../components/DiscoverFilmPoster.vue';
import IosDownloadOverlay from '../components/IosDownloadOverlay.vue';
import DownloadsStatusStrip from '../components/DownloadsStatusStrip.vue';
import UniversalFacetBar from '../components/UniversalFacetBar.vue';
import ParentsGuidePanel from '../components/ParentsGuidePanel.vue';
import Wave6OpenMediaHubPanel from '../components/Wave6OpenMediaHubPanel.vue';
import { showPosterQuickMenu } from '../components/CardContextMenu.vue';
import { useViewPref, setViewPref } from '../utils/viewPrefs';
import {
  applyFacetFilters, sortFacetItems, createEmptyFacetState, countActiveFilters,
  extractPlainQueryForServer, parseSearchDsl
} from '../utils/facetEngine';
import { buildFilmsDiscoverSchema, buildTvDiscoverSchema, buildGamesDiscoverSchema, buildMusicDiscoverSchema } from '../utils/facetSchemas';

const props = defineProps({
  section: { type: String, default: '' }, // '' = standalone, 'films'|'tv'|'games'|'music' = embedded inside section
  embedded: { type: Boolean, default: false }
});

const dc = store.discoverCache;
const activeSection = useViewPref('discover', 'activeSection', dc.activeSection || 'films');
const effectiveSection = computed(() => props.section || activeSection.value);

// === FILMS STATE (persisted across tab switches & restarts via useViewPref + backend cache) ===
const filmQuery = useViewPref('discover', 'filmQuery', dc.filmQuery || '');
const filmGenre = useViewPref('discover', 'filmGenre', dc.filmGenre || 'all');
const filmRating = useViewPref('discover', 'filmRating', dc.filmRating || '7');
const filmQuality = useViewPref('discover', 'filmQuality', dc.filmQuality || 'all');
const filmSort = useViewPref('discover', 'filmSort', dc.filmSort || 'rating');
const loadingFilms = ref(false);
const discoveredFilms = ref(dc.films || []);
const filmPage = ref(dc.filmPage || 1);
const filmTotalCount = ref(dc.filmTotalCount || 0);
const filmHasMore = ref(!!dc.filmHasMore);
const filmRelaxedNote = ref('');
const selectedFilm = ref(null);
const remuxLoading = ref(false);
const remuxList = ref([]);
const remuxError = ref('');
const discAltCutsLoading = ref(false);
const discAltCutsData = ref(null);
const musicTracksModal = ref(null);
const previewAudio = ref(null);
const playingPreviewUrl = ref('');
const modalNotice = ref({ text: '', isErr: false, missingKind: '' });

// Per-Modal Download Quality & Edition Selectors
const filmModalQualityFilter = ref('all'); // all | 2160p | 1080p | 720p
const tvModalQualityFilter = ref('all'); // all | 2160p | 1080p | 720p | sd
const tvModalPacksOnly = ref(false);
const gameModalSizeFilter = ref('all'); // all | compact | standard | full
const gameModalSort = ref('default'); // default | smallest | largest
const showEmbeddedOpenArchive = ref(false);
const discoverCacheTooltip = ref('Clear cached Discover search pages & metadata');
const clearCacheBusy = ref(false);

async function loadDiscoverCacheStats() {
  try {
    const r = await api('/api/discover/cache-stats');
    if (r?.ok) {
      const entries = r.totalEntries ?? r.entries ?? r.count ?? 0;
      const mb = r.sizeMb != null ? ` (${r.sizeMb} MB)` : '';
      discoverCacheTooltip.value = r.summary || `Discover Cache: ${entries} cached page(s)${mb} — click to clear`;
    }
  } catch {}
}

async function clearDiscoverCacheNow() {
  if (clearCacheBusy.value) return;
  clearCacheBusy.value = true;
  try {
    const r = await api('/api/discover/cache-clear', {});
    notify(r?.message || 'Cleared Discover search cache!', r?.ok === false);
    await loadDiscoverCacheStats();
  } catch (err) {
    notify(`Cache clear failed: ${err?.message || err}`, true);
  } finally {
    clearCacheBusy.value = false;
  }
}

onMounted(() => {
  loadDiscoverCacheStats();
});

function parseSizeGbFromLabel(raw) {
  const txt = String(raw || '');
  const m = txt.match(/([\d.,]+)\s*(TB|GB|GiB|MB|MiB|KB)/i);
  if (!m) return 0;
  const val = parseFloat(m[1].replace(',', '.')) || 0;
  const u = m[2].toLowerCase();
  if (u.startsWith('t')) return val * 1024;
  if (u.startsWith('g')) return val;
  if (u.startsWith('m')) return val / 1024;
  return val / (1024 * 1024);
}

const filteredFilmModalTorrents = computed(() => {
  const list = selectedFilm.value?.torrents || [];
  const qf = filmModalQualityFilter.value;
  if (qf === 'all') return list;
  return list.filter(t => {
    const q = String(t.quality || '').toLowerCase();
    if (qf === '2160p') return q.includes('2160') || q.includes('4k');
    if (qf === '1080p') return q.includes('1080');
    return q.includes('720') || q.includes('480');
  });
});

const filteredFilmModalRemuxes = computed(() => {
  const list = remuxList.value || [];
  const qf = filmModalQualityFilter.value;
  if (qf === 'all') return list;
  return list.filter(x => {
    const nm = String(x.name || '').toLowerCase();
    if (qf === '2160p') return nm.includes('2160') || nm.includes('4k') || nm.includes('uhd') || nm.includes('remux');
    if (qf === '1080p') return nm.includes('1080');
    return nm.includes('720') || nm.includes('480');
  });
});

const filteredTvModalDownloads = computed(() => {
  let list = tvDownloads.value || [];
  if (tvModalPacksOnly.value) list = list.filter(d => d.isSeasonPack);
  const qf = tvModalQualityFilter.value;
  if (qf === 'all') return list;
  return list.filter(d => {
    const q = `${d.quality || ''} ${d.name || ''}`.toLowerCase();
    if (qf === '2160p') return q.includes('2160') || q.includes('4k') || q.includes('uhd');
    if (qf === '1080p') return q.includes('1080');
    if (qf === '720p') return q.includes('720');
    return !q.includes('2160') && !q.includes('4k') && !q.includes('1080') && !q.includes('720');
  });
});

const filteredGameModalOptions = computed(() => {
  let list = [...(gameSourcesModal.value?.options || [])];
  const sf = gameModalSizeFilter.value;
  if (sf !== 'all') {
    list = list.filter(o => {
      const gb = parseSizeGbFromLabel(o.fileSize);
      if (gb <= 0) return true;
      if (sf === 'compact') return gb < 10;
      if (sf === 'standard') return gb >= 10 && gb <= 40;
      return gb > 40;
    });
  }
  if (gameModalSort.value === 'smallest') {
    list.sort((a, b) => (parseSizeGbFromLabel(a.fileSize) || 99999) - (parseSizeGbFromLabel(b.fileSize) || 99999));
  } else if (gameModalSort.value === 'largest') {
    list.sort((a, b) => parseSizeGbFromLabel(b.fileSize) - parseSizeGbFromLabel(a.fileSize));
  }
  return list;
});

const customMusicDossierLinks = computed(() =>
  (store.customization?.state?.customLinks || []).filter(l => l.enabled && (l.scope === 'music' || l.scope === 'global'))
);

function resolveCustomLinkUrl(tpl, title, extra = '') {
  const full = extra ? `${extra} ${title}`.trim() : String(title || '').trim();
  return String(tpl || '')
    .replace(/\{q\}/g, encodeURIComponent(full))
    .replace(/\{title\}/g, encodeURIComponent(String(title || '')))
    .replace(/\{year\}/g, '');
}

function setModalNotice(text, isErr = false, missingKind = '') {
  modalNotice.value = { text, isErr, missingKind };
}

function clearModalNotice() {
  modalNotice.value = { text: '', isErr: false, missingKind: '' };
}

// === TV SERIES STATE (persisted in store.discoverCache + disk cached on backend) ===
const tvQuery = useViewPref('discover', 'tvQuery', dc.tvQuery || '');
const tvGenre = useViewPref('discover', 'tvGenre', dc.tvGenre || 'all');
const tvRating = useViewPref('discover', 'tvRating', dc.tvRating || '7');
const tvStatus = useViewPref('discover', 'tvStatus', dc.tvStatus || 'all');
const loadingTv = ref(false);
const discoveredTv = ref(dc.tvShows || []);
const tvPage = ref(dc.tvPage || 1);
const tvTotalCount = ref(dc.tvTotalCount || 0);
const tvHasMore = ref(!!dc.tvHasMore);
const tvRelaxedNote = ref('');
const selectedTv = ref(null);
const tvSeasonNum = ref(1);
const tvSeasonCount = ref(1);
const tvDownloadsLoading = ref(false);
const tvDownloads = ref([]);
const tvDownloadsError = ref('');
const TV_QUICK_PICKS = ['Severance', 'Andor', 'Chernobyl', 'Dark', 'Better Call Saul', 'Shogun', 'Slow Horses', 'The Wire'];

// === GAMES STATE (persisted in store.discoverCache + disk cached on backend) ===
const gameQuery = useViewPref('discover', 'gameQuery', dc.gameQuery || '');
const gameLoading = ref(false);
const gameResultBadge = ref(dc.gameResultBadge || 'Ready');
const hideInstalledGames = useViewPref('discover', 'hideInstalledGames', false);
const gameItems = ref(dc.games || []);
const gameCustomJsonMatches = ref([]);
const gameSkip = ref(dc.gameSkip || 0);
const gameTotalMatches = ref(dc.gameTotalMatches || 0);
const gameHasMore = ref(!!dc.gameHasMore);
const gameRelaxedNote = ref('');
const gameSourcesModal = ref(null);
const hydraServerGenre = useViewPref('discover', 'hydraServerGenre', '');
const hydraServerTag = useViewPref('discover', 'hydraServerTag', '');
const hydraServerDev = useViewPref('discover', 'hydraServerDev', '');
const hydraServerDeckOnly = useViewPref('discover', 'hydraServerDeckOnly', false);
const GAME_QUICK_PICKS = [
  'Split Fiction',
  'It Takes Two',
  'Victoria 3',
  'Crusader Kings III',
  'Manor Lords',
  'Clair Obscur Expedition 33',
  'Lorelei and the Laser Eyes',
  'Sekiro',
  "Baldur's Gate 3"
];

// === MUSIC STATE (persisted in store.discoverCache + disk cached on backend) ===
const musicSearchQuery = useViewPref('discover', 'musicQuery', dc.musicQuery || 'Christopher Tin');
const musicAlbumItems = ref(dc.music || []);
const musicAlbumLoading = ref(false);
const musicAlbumOffset = ref(dc.musicOffset || 0);
const musicAlbumTotal = ref(dc.musicTotal || 0);
const musicAlbumHasMore = ref(!!dc.musicHasMore);
const musicAlbumSource = ref(dc.musicSource || 'Deezer');
const musicDlQuality = useViewPref('discover', 'musicDlQuality', 'flac');
const musicRecs = ref(dc.musicRecs || []);
const musicQuickChips = [
  'Christopher Tin',
  'Jordi Savall',
  'Andreas Waldetoft',
  'Clair Obscur',
  'Hans Zimmer',
  'Ludwig Göransson',
  'Altın Gün',
  'Tsuyoshi Yamamoto'
];

// === UNIFIED DISCOVER FACET STATE + LIBRARY-PARITY SHELVES, VIEW MODES & GROUPING ===
const infiniteScroll = useViewPref('discover', 'infiniteScroll', true);
const discViewMode = useViewPref('discover', 'viewMode', 'grid'); // grid | table
const discGroupBy = useViewPref('discover', 'groupBy', 'none'); // none | decade | genre | status
const filmShelf = useViewPref('discover', 'filmShelf', 'all'); // all | unowned | saved | 4k | 1080p | top_imdb | mc_must | classic | thriller_4k | scifi | datenight | crime
const tvShelf = useViewPref('discover', 'tvShelf', 'all'); // all | untracked | saved | running | ended | top_rated | classic
const gameShelf = useViewPref('discover', 'gameShelf', 'all'); // all | unowned | saved | deck | proton | mc_must | top_steam | coop | has_ach | classic
const musicShelf = useViewPref('discover', 'musicShelf', 'all'); // all | unowned | saved | ost | lp | ep_single | clean | classic

const filmFacetState = useViewPref('discover', 'filmFacetState', createEmptyFacetState('imdb', 'desc'));
const tvFacetState = useViewPref('discover', 'tvFacetState', createEmptyFacetState('rating', 'desc'));
const gameFacetState = useViewPref('discover', 'gameFacetState', createEmptyFacetState('popularity', 'desc'));
const musicFacetState = useViewPref('discover', 'musicFacetState', createEmptyFacetState('popularity', 'desc'));

// Upgrade any legacy 'default' sort keys saved from older versions so the single unified Sort dropdown always shows the active sort
if (!filmFacetState.value?.sort || filmFacetState.value.sort === 'default') filmFacetState.value.sort = 'imdb';
if (!tvFacetState.value?.sort || tvFacetState.value.sort === 'default') tvFacetState.value.sort = 'rating';
if (!gameFacetState.value?.sort || gameFacetState.value.sort === 'default') {
  gameFacetState.value.sort = 'popularity';
  if (!gameFacetState.value.sortDir || gameFacetState.value.sortDir === 'asc') gameFacetState.value.sortDir = 'desc';
}
if (!musicFacetState.value?.sort || musicFacetState.value.sort === 'default') {
  musicFacetState.value.sort = 'popularity';
  if (!musicFacetState.value.sortDir || musicFacetState.value.sortDir === 'asc') musicFacetState.value.sortDir = 'desc';
}
// Migrate any legacy separate query fields into the unified facet bar once if facet query is empty
if (!filmFacetState.value.query && filmQuery.value) { filmFacetState.value.query = filmQuery.value; filmQuery.value = ''; }
if (!tvFacetState.value.query && tvQuery.value) { tvFacetState.value.query = tvQuery.value; tvQuery.value = ''; }
if (!gameFacetState.value.query && gameQuery.value) { gameFacetState.value.query = gameQuery.value; gameQuery.value = ''; }
if (!musicFacetState.value.query && musicSearchQuery.value && musicSearchQuery.value !== 'Christopher Tin') {
  musicFacetState.value.query = musicSearchQuery.value;
}

const collectionsByDomain = dom =>
  (store.collectionsData?.collections || []).filter(c => c.domain === dom || c.domain === 'mixed');

const localAlbumKeySet = computed(() => {
  const s = new Set();
  for (const a of store.universalMusicLibrary?.albums || []) {
    s.add(String(a.album || '').toLowerCase().replace(/[^a-z0-9]+/g, ''));
  }
  return s;
});

const filmFacetSchema = buildFilmsDiscoverSchema({
  getCollections: f => collectionsByDomain('film').filter(c => (c.items || []).some(it => String(it.itemId) === String(f.imdbId || f.title))).map(c => c.name),
  getLabels: f => getItemLabels('film', f.imdbId || f.title),
  isSaved: f => isInSavedLibrary('film', f.imdbId || f.title),
  getMatchPct: f => matchPctForMode(f)
});
const tvFacetSchema = buildTvDiscoverSchema({
  getCollections: s => collectionsByDomain('tv').filter(c => (c.items || []).some(it => String(it.itemId) === `tvmaze_${s.tvMazeId}` || String(it.itemId) === String(s.tvMazeId))).map(c => c.name),
  getLabels: s => getItemLabels('tv', `tvmaze_${s.tvMazeId}`),
  isSaved: s => isInSavedLibrary('tv', `tvmaze_${s.tvMazeId}`),
  getMatchPct: s => matchPctForMode(s)
});
const gameFacetSchema = buildGamesDiscoverSchema({
  getCollections: g => collectionsByDomain('game').filter(c => (c.items || []).some(it => String(it.itemId) === String(g.objectId || g.title))).map(c => c.name),
  getLabels: g => getItemLabels('game', String(g.objectId || g.title)),
  isSaved: g => isInSavedLibrary('game', String(g.objectId || g.title)),
  getMatchPct: g => g.matchPct || 75
});
const musicFacetSchema = buildMusicDiscoverSchema({
  getCollections: a => collectionsByDomain('music').filter(c => (c.items || []).some(it => String(it.itemId) === `dz_alb_${a.id}`)).map(c => c.name),
  getLabels: a => getItemLabels('music', `dz_alb_${a.id}`),
  isSaved: a => isInSavedLibrary('music', `dz_alb_${a.id}`),
  isDownloaded: a => localAlbumKeySet.value.has(String(a.title || '').toLowerCase().replace(/[^a-z0-9]+/g, '')),
  getMatchPct: a => a.matchPct || 78
});
const hydrateBusy = ref(false);
const autoHydrating = ref(false);
const gameModalEnrichBusy = ref(false);
const rootAnchorRef = ref(null);
const scrollSentinelRef = ref(null);
const MAX_SPARSE_AUTO_PAGES = 12;
const MIN_VIEWPORT_CARDS = 24;
const sparseAutoPages = ref({ films: 0, tv: 0, games: 0, music: 0 });
const hydratedKeys = { films: new Set(), tv: new Set(), games: new Set(), music: new Set() };
let scrollObserver = null;
let boundScrollEl = null;
let smartFillBusy = false;
let lastScrollCheckTs = 0;
let filmReqSeq = 0, tvReqSeq = 0, gameReqSeq = 0, musicReqSeq = 0;
let filmDebounce = null, tvDebounce = null, gameDebounce = null, musicDebounce = null;

function dedupeMerge(existing, incoming, keyFn) {
  const out = [];
  const seen = new Set();
  for (const it of [...existing, ...incoming]) {
    const k = String(keyFn(it) || '');
    if (!k) {
      out.push(it);
      continue;
    }
    if (seen.has(k)) continue;
    seen.add(k);
    out.push(it);
  }
  return out;
}

function extractServerYearAndMinRatingFromDsl(rawQuery, ratingField = 'imdb') {
  const dsl = parseSearchDsl(rawQuery || '');
  let minYear = 0, maxYear = 0, minRating = 0;
  for (const o of dsl.ops) {
    if (o.neg) continue;
    if (o.field === 'year') {
      if (o.op === 'range') {
        if (o.min) minYear = Math.max(minYear, Math.floor(o.min));
        if (o.max) maxYear = maxYear > 0 ? Math.min(maxYear, Math.floor(o.max)) : Math.floor(o.max);
      } else if ((o.op === '>=' || o.op === '>') && o.num) minYear = Math.max(minYear, Math.floor(o.num));
      else if ((o.op === '<=' || o.op === '<') && o.num) maxYear = Math.floor(o.num);
      else if (o.op === ':' && o.num) { minYear = Math.floor(o.num); maxYear = Math.floor(o.num); }
    } else if (o.field === 'decade' && /^\d{4}s?$/i.test(String(o.val || ''))) {
      const dec = parseInt(String(o.val).slice(0, 4), 10);
      minYear = dec;
      maxYear = dec + 9;
    } else if ((o.field === ratingField || o.field === 'rating' || o.field === 'imdb') && (o.op === '>=' || o.op === '>') && o.num) {
      minRating = Math.max(minRating, o.num);
    }
  }
  return { minYear, maxYear, minRating };
}

const filmServerParams = computed(() => {
  const st = filmFacetState.value || {};
  const q = extractPlainQueryForServer(st.query || '');
  const dsl = extractServerYearAndMinRatingFromDsl(st.query, 'imdb');
  const shelf = filmShelf.value;
  const incGenres = st.facets?.genres?.include || [];
  let genre = incGenres[0] || 'all';
  let minRating = Number(st.ranges?.imdbRating?.min || dsl.minRating || 0);
  let quality = 'all';
  const incQual = st.facets?.quality?.include || [];
  if (incQual.some(x => x.includes('2160'))) quality = '2160p';
  else if (incQual.some(x => x.includes('1080'))) quality = '1080p';
  else if (incQual.some(x => x.includes('720'))) quality = '720p';

  let minYear = Number(st.ranges?.year?.min || dsl.minYear || 0);
  let maxYear = Number(st.ranges?.year?.max || dsl.maxYear || 0);
  const incDecade = st.facets?.decade?.include || [];
  if (incDecade.length === 1 && /^\d{4}s$/.test(incDecade[0])) {
    const d0 = parseInt(incDecade[0].slice(0, 4), 10);
    if (!minYear) minYear = d0;
    if (!maxYear) maxYear = d0 + 9;
  }

  if (shelf === '4k') quality = '2160p';
  else if (shelf === '1080p') quality = '1080p';
  else if (shelf === 'top_imdb') minRating = Math.max(minRating, 8);
  else if (shelf === 'classic') maxYear = maxYear > 0 ? Math.min(maxYear, 1979) : 1979;
  else if (shelf === 'thriller_4k') { genre = incGenres[0] || 'Thriller'; minRating = Math.max(minRating, 8); quality = '2160p'; }
  else if (shelf === 'scifi') { genre = incGenres[0] || 'Sci-Fi'; minRating = Math.max(minRating, 8); }
  else if (shelf === 'datenight') { genre = incGenres[0] || 'Romance'; minRating = Math.max(minRating, 7); }
  else if (shelf === 'crime') { genre = incGenres[0] || 'Crime'; minRating = Math.max(minRating, 8); }

  const rawSort = st.sort || 'imdb';
  const sort = rawSort === 'year_asc' ? 'year' : (rawSort === 'random' ? 'imdb' : rawSort);
  const order = rawSort === 'year_asc' ? 'asc' : (st.sortDir || (rawSort === 'title' ? 'asc' : 'desc'));
  return { q, genre, minRating: Math.floor(minRating), quality, sort, order, minYear, maxYear };
});

const tvServerParams = computed(() => {
  const st = tvFacetState.value || {};
  const q = extractPlainQueryForServer(st.query || '');
  const dsl = extractServerYearAndMinRatingFromDsl(st.query, 'rating');
  const shelf = tvShelf.value;
  const genre = st.facets?.genres?.include?.[0] || 'all';
  let status = st.facets?.showStatus?.include?.[0] || 'all';
  let minRating = Number(st.ranges?.rating?.min || dsl.minRating || 0);
  let minYear = Number(st.ranges?.year?.min || dsl.minYear || 0);
  let maxYear = Number(st.ranges?.year?.max || dsl.maxYear || 0);
  const incDecade = st.facets?.decade?.include || [];
  if (incDecade.length === 1 && /^\d{4}s$/.test(incDecade[0])) {
    const d0 = parseInt(incDecade[0].slice(0, 4), 10);
    if (!minYear) minYear = d0;
    if (!maxYear) maxYear = d0 + 9;
  }
  const language = st.facets?.language?.include?.[0] || '';
  const network = st.facets?.network?.include?.[0] || '';

  if (shelf === 'running') status = 'Running';
  else if (shelf === 'ended') status = 'Ended';
  else if (shelf === 'top_rated') minRating = Math.max(minRating, 8);
  else if (shelf === 'classic') maxYear = maxYear > 0 ? Math.min(maxYear, 1999) : 1999;

  const rawSort = st.sort || 'rating';
  const sort = rawSort === 'year_asc' ? 'year' : (rawSort === 'random' ? 'rating' : rawSort);
  const order = rawSort === 'year_asc' ? 'asc' : (st.sortDir || (rawSort === 'title' ? 'asc' : 'desc'));
  return { q, genre, minRating, status, sort, order, minYear, maxYear, language, network };
});

const gameServerParams = computed(() => {
  const st = gameFacetState.value || {};
  const q = extractPlainQueryForServer(st.query || '');
  const dsl = parseSearchDsl(st.query || '');
  const shelf = gameShelf.value;
  const genresSet = new Set(st.facets?.genres?.include || []);
  const tagsSet = new Set(st.facets?.tags?.include || []);
  const devsSet = new Set(st.facets?.developers?.include || []);
  const deckSet = new Set();
  const protonSet = new Set();

  for (const feat of st.facets?.features?.include || []) {
    if (feat === 'Deck: Verified') deckSet.add('verified');
    else if (feat === 'Deck: Playable') deckSet.add('playable');
    else if (feat === 'Deck: Unsupported') deckSet.add('unsupported');
    else if (feat.startsWith('Proton: ')) protonSet.add(feat.slice(8).toLowerCase());
    else if (feat === 'Co-Op Capable') tagsSet.add('Co-op');
  }
  for (const o of dsl.ops) {
    if (o.neg) continue;
    if (o.field === 'genre' && o.val) genresSet.add(o.val);
    else if ((o.field === 'tag' || o.field === 'kw') && o.val) tagsSet.add(o.val);
    else if ((o.field === 'dev' || o.field === 'developer') && o.val) devsSet.add(o.val);
    else if (o.field === 'deck' && o.val) deckSet.add(o.val.toLowerCase());
  }
  if (hydraServerGenre.value.trim()) genresSet.add(hydraServerGenre.value.trim());
  if (hydraServerTag.value.trim()) tagsSet.add(hydraServerTag.value.trim());
  if (hydraServerDev.value.trim()) devsSet.add(hydraServerDev.value.trim());
  if (hydraServerDeckOnly.value || shelf === 'deck') deckSet.add('verified');
  if (shelf === 'proton') { protonSet.add('platinum'); protonSet.add('gold'); }
  if (shelf === 'coop') tagsSet.add('Co-op');

  const rawSort = st.sort || 'popularity';
  const sort = rawSort === 'year_asc' ? 'year' : (rawSort === 'random' ? 'popularity' : rawSort);
  const order = rawSort === 'year_asc' ? 'asc' : (st.sortDir || (rawSort === 'title' ? 'asc' : 'desc'));
  return {
    q,
    genres: Array.from(genresSet).join(','),
    tags: Array.from(tagsSet).join(','),
    developers: Array.from(devsSet).join(','),
    deck: Array.from(deckSet).join(','),
    proton: Array.from(protonSet).join(','),
    sort,
    order
  };
});

const musicServerParams = computed(() => {
  const st = musicFacetState.value || {};
  const plainQ = extractPlainQueryForServer(st.query || '');
  const shelf = musicShelf.value;
  const genreInc = st.facets?.genre?.include?.[0] || '';
  const artistInc = st.facets?.artist?.include?.[0] || '';
  const fallbackQ = shelf === 'ost' ? 'Original Game Soundtrack' : (genreInc || artistInc || 'Soundtrack');
  const q = plainQ || fallbackQ;
  const rawSort = st.sort || 'popularity';
  const sort = rawSort === 'year_asc' ? 'year' : (rawSort === 'random' ? 'popularity' : rawSort);
  const order = rawSort === 'year_asc' ? 'asc' : (st.sortDir || ((rawSort === 'title' || rawSort === 'artist') ? 'asc' : 'desc'));
  return { q, sort, order, hasExplicitQuery: Boolean(plainQ) };
});

function scheduleFilmSearch() {
  if (filmDebounce) clearTimeout(filmDebounce);
  filmDebounce = setTimeout(() => loadDiscoverFilms(false, false), 360);
}
function scheduleTvSearch() {
  if (tvDebounce) clearTimeout(tvDebounce);
  tvDebounce = setTimeout(() => loadDiscoverTv(false, false), 360);
}
function scheduleGameSearch() {
  if (gameDebounce) clearTimeout(gameDebounce);
  gameDebounce = setTimeout(() => loadDiscoverGames(gameServerParams.value.q, false, false), 360);
}
function scheduleMusicSearch() {
  if (musicDebounce) clearTimeout(musicDebounce);
  musicDebounce = setTimeout(() => searchLiveMusic(musicServerParams.value.q, false, false), 360);
}

watch(filmServerParams, (next, prev) => {
  if (!prev) return;
  if (JSON.stringify(next) === JSON.stringify(prev)) return;
  if (isTmdbActiveForSection('films')) {
    syncTmdbSortFromFacet('films');
    runTmdbDiscover('movie', false);
    return;
  }
  if (next.q !== prev.q && next.sort === prev.sort && next.order === prev.order && next.genre === prev.genre && next.quality === prev.quality && next.minRating === prev.minRating) {
    scheduleFilmSearch();
  } else {
    loadDiscoverFilms(false, false);
  }
});

watch(tvServerParams, (next, prev) => {
  if (!prev) return;
  if (JSON.stringify(next) === JSON.stringify(prev)) return;
  if (isTmdbActiveForSection('tv')) {
    syncTmdbSortFromFacet('tv');
    runTmdbDiscover('tv', false);
    return;
  }
  if (next.q !== prev.q && next.sort === prev.sort && next.order === prev.order && next.genre === prev.genre && next.status === prev.status && next.minRating === prev.minRating) {
    scheduleTvSearch();
  } else {
    loadDiscoverTv(false, false);
  }
});

watch(gameServerParams, (next, prev) => {
  if (!prev) return;
  if (JSON.stringify(next) === JSON.stringify(prev)) return;
  if (next.q !== prev.q && next.sort === prev.sort && next.order === prev.order && next.genres === prev.genres && next.tags === prev.tags && next.deck === prev.deck) {
    scheduleGameSearch();
  } else {
    loadDiscoverGames(next.q, false, false);
  }
});

watch(musicServerParams, (next, prev) => {
  if (!prev) return;
  if (JSON.stringify(next) === JSON.stringify(prev)) return;
  if (next.q !== prev.q && next.sort === prev.sort && next.order === prev.order) {
    scheduleMusicSearch();
  } else {
    searchLiveMusic(next.q, false, false);
  }
});

function syncTmdbSortFromFacet(sec) {
  const st = sec === 'tv' ? tvFacetState.value : filmFacetState.value;
  const rawSort = st?.sort || 'imdb';
  const dir = rawSort === 'year_asc' ? 'asc' : (st?.sortDir || 'desc');
  const dateField = sec === 'tv' ? 'first_air_date' : 'primary_release_date';
  const titleField = sec === 'tv' ? 'name' : 'original_title';
  if (rawSort === 'year' || rawSort === 'year_asc') tmdbSort.value = `${dateField}.${dir}`;
  else if (rawSort === 'title') tmdbSort.value = `${titleField}.${dir}`;
  else if (rawSort === 'votes') tmdbSort.value = `vote_count.${dir}`;
  else if (rawSort === 'download_count' || rawSort === 'popularity') tmdbSort.value = `popularity.${dir}`;
  else tmdbSort.value = `vote_average.${dir}`;
}

function scrollToDiscoverTop() {
  rootAnchorRef.value?.scrollIntoView({ behavior: 'smooth', block: 'start' });
}
const tmdbHasKey = ref(false);
const tmdbMode = useViewPref('discover', 'tmdbMode', false);
const tmdbMaxCert = useViewPref('discover', 'tmdbMaxCert', 'PG-13');
const tmdbMinVotes = useViewPref('discover', 'tmdbMinVotes', 500);
const tmdbMinRuntime = useViewPref('discover', 'tmdbMinRuntime', '');
const tmdbMaxRuntime = useViewPref('discover', 'tmdbMaxRuntime', '');
const tmdbLang = useViewPref('discover', 'tmdbLang', '');
const tmdbYearMin = useViewPref('discover', 'tmdbYearMin', '');
const tmdbYearMax = useViewPref('discover', 'tmdbYearMax', '');
const tmdbSort = useViewPref('discover', 'tmdbSort', 'vote_average.desc');
const tmdbBusy = ref(false);
const tmdbResults = ref([]);
const tmdbTotal = ref(0);
const tmdbPage = ref(1);
const tmdbHasMore = ref(false);

function isTmdbActiveForSection(sec) {
  return Boolean(tmdbHasKey.value && tmdbMode.value && (sec === 'films' || sec === 'tv'));
}

async function loadTmdbStatus() {
  try {
    const r = await api('/api/metadata/tmdb-config');
    if (r?.ok) tmdbHasKey.value = Boolean(r.hasKey);
  } catch {}
}

async function runTmdbDiscover(mediaType = (effectiveSection.value === 'tv' ? 'tv' : 'movie'), append = false) {
  if (tmdbBusy.value) return;
  const resolvedType = (mediaType === 'tv' || mediaType === 'movie')
    ? mediaType
    : (effectiveSection.value === 'tv' ? 'tv' : 'movie');
  const nextPage = append === true ? tmdbPage.value + 1 : 1;
  tmdbBusy.value = true;
  try {
    const qs = new URLSearchParams({ type: resolvedType, sort_by: tmdbSort.value, page: String(nextPage) });
    if (tmdbMinVotes.value) qs.set('vote_count.gte', String(tmdbMinVotes.value));
    if (tmdbMaxCert.value && resolvedType === 'movie') {
      qs.set('certification_country', 'US');
      qs.set('certification.lte', tmdbMaxCert.value);
    }
    if (tmdbMinRuntime.value) qs.set('with_runtime.gte', String(tmdbMinRuntime.value));
    if (tmdbMaxRuntime.value) qs.set('with_runtime.lte', String(tmdbMaxRuntime.value));
    if (tmdbLang.value) qs.set('with_original_language', tmdbLang.value.trim());
    if (tmdbYearMin.value) qs.set(resolvedType === 'tv' ? 'first_air_date.gte' : 'primary_release_date.gte', `${tmdbYearMin.value}-01-01`);
    if (tmdbYearMax.value) qs.set(resolvedType === 'tv' ? 'first_air_date.lte' : 'primary_release_date.lte', `${tmdbYearMax.value}-12-31`);
    const r = await api(`/api/metadata/tmdb-discover?${qs.toString()}`);
    if (r?.ok && !r?.needsKey) {
      const inc = r.results || [];
      tmdbResults.value = append === true
        ? dedupeMerge(tmdbResults.value, inc, x => x.tmdbId || `${x.title}|${x.year}`)
        : inc;
      tmdbPage.value = nextPage;
      tmdbTotal.value = r.totalResults || tmdbResults.value.length;
      const totalPages = r.totalPages || Math.ceil((tmdbTotal.value || 0) / 20);
      tmdbHasMore.value = inc.length > 0 && (r.hasMore !== undefined ? !!r.hasMore : nextPage < totalPages);
      if (!append) notify(`TMDB returned ${tmdbTotal.value.toLocaleString()} server-side matches!`);
    } else if (!append) {
      notify(r?.message || 'TMDB Discover failed.', !r?.needsKey);
    }
  } finally {
    tmdbBusy.value = false;
  }
}

async function refreshDiscoverGameMetadata() {
  const it = gameSourcesModal.value?.item;
  if (!it) return;
  gameModalEnrichBusy.value = true;
  try {
    const r = await api('/api/metadata/enrich/single', {
      domain: 'game',
      id: `disc_${it.objectId || it.title}`,
      steamAppId: String(it.objectId || ''),
      title: it.title || ''
    });
    if (r?.ok && r.data) {
      const d = r.data;
      const patch = {
        esrb: d.esrb || it.esrb || '',
        pegi: d.pegi || it.pegi || '',
        usk: d.usk || it.usk || '',
        esrbDescriptors: d.esrbDescriptors || it.esrbDescriptors || [],
        pegiDescriptors: d.pegiDescriptors || it.pegiDescriptors || [],
        deckStatus: d.deckStatus !== undefined ? d.deckStatus : it.deckStatus,
        scorePct: d.scorePct || it.scorePct || 0,
        voteCount: d.voteCount || it.voteCount || 0,
        tags: (d.tags || []).length ? d.tags : (it.tags || []),
        pcgwEngine: d.pcgwEngine || it.pcgwEngine || '',
        pcgwHdr: d.pcgwHdr || it.pcgwHdr || '',
        pcgwUltrawide: d.pcgwUltrawide || it.pcgwUltrawide || '',
        pcgwApis: d.pcgwApis || it.pcgwApis || ''
      };
      gameSourcesModal.value = { ...gameSourcesModal.value, item: { ...it, ...patch } };
      gameItems.value = freezeCatalogItemsRaw(gameItems.value.map(g => String(g.objectId) === String(it.objectId) ? { ...g, ...patch } : g));
      dc.games = gameItems.value;
      notify('Refreshed Steam ratings, descriptors, tags, Deck status & PCGW specs!');
    } else {
      notify(r?.message || 'Could not fetch Steam/PCGW specs for this title.', true);
    }
  } finally {
    gameModalEnrichBusy.value = false;
  }
}

const refinedFilms = computed(() => {
  void store.tasteMode;
  const shelf = filmShelf.value;
  const base = discoveredFilms.value.filter(f => {
    if (shelf === 'unowned' && f.alreadyOwned) return false;
    if (shelf === 'saved' && !isInSavedLibrary('film', f.imdbId || f.title)) return false;
    if (shelf === '4k' && !f.has4K) return false;
    if (shelf === '1080p' && !(f.torrents || []).some(t => t.quality === '1080p')) return false;
    if (shelf === 'top_imdb' && (f.rating || 0) < 8.0) return false;
    if (shelf === 'mc_must' && (f.metacriticScore || 0) < 81) return false;
    if (shelf === 'classic' && (!f.year || Number(f.year) >= 1980)) return false;
    return true;
  });
  const filtered = applyFacetFilters(base, filmFacetSchema, filmFacetState.value);
  return sortFacetItems(filtered, filmFacetSchema, filmFacetState.value);
});

const refinedTv = computed(() => {
  void store.tasteMode;
  const shelf = tvShelf.value;
  const base = discoveredTv.value.filter(s => {
    if (shelf === 'untracked' && s.alreadyTracked) return false;
    if (shelf === 'saved' && !isInSavedLibrary('tv', `tvmaze_${s.tvMazeId}`)) return false;
    if (shelf === 'running' && String(s.showStatus || '').toLowerCase() !== 'running') return false;
    if (shelf === 'ended' && String(s.showStatus || '').toLowerCase() !== 'ended') return false;
    if (shelf === 'top_rated' && (s.imdbRating || s.rating || 0) < 8.0) return false;
    if (shelf === 'classic' && (!s.year || Number(s.year) >= 2000)) return false;
    return true;
  });
  const filtered = applyFacetFilters(base, tvFacetSchema, tvFacetState.value);
  return sortFacetItems(filtered, tvFacetSchema, tvFacetState.value);
});

const refinedGames = computed(() => {
  const shelf = gameShelf.value;
  const base = gameItems.value.filter(it => {
    if ((hideInstalledGames.value || shelf === 'unowned') && it.installedOnSteam) return false;
    if (shelf === 'saved' && !isInSavedLibrary('game', String(it.objectId || it.title))) return false;
    if (shelf === 'deck' && it.deckStatus !== 3) return false;
    if (shelf === 'proton' && !['platinum', 'gold'].includes(String(it.protonTier || '').toLowerCase())) return false;
    if (shelf === 'mc_must' && (it.metacriticScore || 0) < 85) return false;
    if (shelf === 'top_steam' && (it.scorePct || 0) < 90) return false;
    if (shelf === 'has_ach' && !it.hasAchievements) return false;
    if (shelf === 'classic' && (!it.releaseYear || Number(it.releaseYear) >= 2005)) return false;
    return true;
  });
  return sortFacetItems(applyFacetFilters(base, gameFacetSchema, gameFacetState.value), gameFacetSchema, gameFacetState.value);
});

const refinedMusic = computed(() => {
  const shelf = musicShelf.value;
  const base = musicAlbumItems.value.filter(a => {
    if (shelf === 'unowned' && localAlbumKeySet.value.has(String(a.title || '').toLowerCase().replace(/[^a-z0-9]+/g, ''))) return false;
    if (shelf === 'saved' && !isInSavedLibrary('music', `dz_alb_${a.id}`)) return false;
    if (shelf === 'ost' && !/soundtrack|score|ost|game/i.test(`${a.genre || ''} ${a.title || ''}`)) return false;
    if (shelf === 'lp' && String(a.recordType || 'album').toLowerCase() !== 'album') return false;
    if (shelf === 'ep_single' && !['ep', 'single'].includes(String(a.recordType || '').toLowerCase())) return false;
    if (shelf === 'clean' && a.explicit === 'explicit') return false;
    if (shelf === 'classic' && (!a.releaseYear || Number(a.releaseYear) >= 1990)) return false;
    return true;
  });
  return sortFacetItems(applyFacetFilters(base, musicFacetSchema, musicFacetState.value), musicFacetSchema, musicFacetState.value);
});

function groupDiscoverItems(items, domain) {
  const mode = discGroupBy.value;
  if (!mode || mode === 'none') return [{ key: 'all', label: '', items }];
  const buckets = new Map();
  for (const it of items) {
    let lbl = 'Other';
    if (mode === 'decade') {
      const y = Number(it.year || it.releaseYear || 0);
      lbl = y >= 1880 ? `${Math.floor(y / 10) * 10}s` : 'Unknown Year';
    } else if (mode === 'genre') {
      lbl = (it.genres && it.genres[0]) || it.genre || 'Uncategorized';
    } else if (mode === 'status') {
      if (domain === 'films') lbl = it.has4K ? '4K UHD (2160p)' : '1080p / HD';
      else if (domain === 'tv') lbl = it.showStatus || 'Series';
      else if (domain === 'games') lbl = it.deckStatus === 3 ? 'Deck Verified' : (it.deckStatus === 2 ? 'Deck Playable' : (it.protonTier ? `Proton ${it.protonTier.toUpperCase()}` : 'PC Catalog'));
      else lbl = String(it.recordType || 'album').toUpperCase();
    }
    if (!buckets.has(lbl)) buckets.set(lbl, []);
    buckets.get(lbl).push(it);
  }
  return Array.from(buckets.entries())
    .sort((a, b) => mode === 'decade' ? b[0].localeCompare(a[0]) : b[1].length - a[1].length)
    .map(([label, list]) => ({ key: label, label: `${label} (${list.length})`, items: list }));
}

const groupedFilms = computed(() => groupDiscoverItems(refinedFilms.value, 'films'));
const groupedTv = computed(() => groupDiscoverItems(refinedTv.value, 'tv'));
const groupedGames = computed(() => groupDiscoverItems(refinedGames.value, 'games'));
const groupedMusic = computed(() => groupDiscoverItems(refinedMusic.value, 'music'));

function surpriseDiscoverPick(sec = effectiveSection.value) {
  if (sec === 'films') {
    if (!refinedFilms.value.length) { notify('No films match active filters.', true); return; }
    openFilmModal(refinedFilms.value[Math.floor(Math.random() * refinedFilms.value.length)]);
  } else if (sec === 'tv') {
    if (!refinedTv.value.length) { notify('No TV series match active filters.', true); return; }
    openTvModal(refinedTv.value[Math.floor(Math.random() * refinedTv.value.length)]);
  } else if (sec === 'games') {
    if (!refinedGames.value.length) { notify('No games match active filters.', true); return; }
    openGameSources(refinedGames.value[Math.floor(Math.random() * refinedGames.value.length)]);
  } else if (sec === 'music') {
    if (!refinedMusic.value.length) { notify('No albums match active filters.', true); return; }
    openAlbumTracks(refinedMusic.value[Math.floor(Math.random() * refinedMusic.value.length)]);
  }
}

function openDiscoverFilmQuickMenu(evt, m) {
  const saved = isInSavedLibrary('film', m.imdbId || m.title);
  showPosterQuickMenu(evt, {
    title: m.title,
    subtitle: `${m.year || 'Film'}${m.rating > 0 ? ' • ★ ' + m.rating.toFixed(1) : ''}${m.has4K ? ' • 4K UHD' : ''}`,
    actions: [
      { label: 'Choose Quality & Download Sources', icon: 'download', hue: 'emerald', run: () => openFilmModal(m) },
      m.trailerUrl ? { label: 'Stream 4K HDR Trailer in MPC-HC64', icon: 'play', hue: 'cyan', run: () => streamTrailerMpc(m.trailerUrl) } : null,
      { label: saved ? 'Remove from Saved Film Library' : 'Save to Film Library (Watchlist)', icon: saved ? 'x' : 'plus', hue: saved ? 'rose' : 'indigo', run: () => toggleSavedLibrary('film', { id: m.imdbId || m.title, title: m.title, year: m.year, coverUrl: m.posterUrl || '', imdbId: m.imdbId || '', rating: m.rating || 0, metacriticScore: m.metacriticScore || 0, genres: m.genres || [], source: 'Discover', sourceUrl: m.trailerUrl || '' }) },
      { label: 'Collections & Custom Labels', icon: 'tag', hue: 'teal', run: () => openCollectionPicker('film', { itemId: m.imdbId || m.title, title: m.title, subtitle: String(m.year || ''), coverUrl: m.posterUrl || '', source: 'film' }) },
      m.imdbUrl ? { label: 'Open Official IMDb Page', icon: 'globe', hue: 'gold', run: () => openExternalUrl(m.imdbUrl) } : null
    ]
  });
}

function openDiscoverTvQuickMenu(evt, sh) {
  showPosterQuickMenu(evt, {
    title: sh.title,
    subtitle: `${sh.year || 'TV Series'}${sh.network ? ` • ${sh.network}` : ''}`,
    actions: [
      { label: 'Browse Seasons & Download Packs', icon: 'download', hue: 'emerald', run: () => openTvModal(sh) },
      !sh.alreadyTracked ? { label: '+ Track in TV Series Library', icon: 'plus', hue: 'cyan', run: () => trackTvShow(sh) } : null,
      { label: 'Collections & Custom Labels', icon: 'tag', hue: 'teal', run: () => openCollectionPicker('tv', { itemId: `tvmaze_${sh.tvMazeId}`, title: sh.title, subtitle: String(sh.year || 'TV'), coverUrl: sh.posterUrl || '', source: 'tv' }) },
      sh.imdbUrl ? { label: 'Open Official IMDb Page', icon: 'globe', hue: 'gold', run: () => openExternalUrl(sh.imdbUrl) } : null
    ]
  });
}

function openDiscoverGameQuickMenu(evt, it) {
  const saved = isInSavedLibrary('game', String(it.objectId || it.title));
  showPosterQuickMenu(evt, {
    title: it.title,
    subtitle: `${it.releaseYear || 'PC'} • AppID ${it.objectId}`,
    actions: [
      { label: 'Inspect 24 Hydra Sources & PC Specs', icon: 'download', hue: 'emerald', run: () => openGameSources(it) },
      { label: 'Check PC, 4K HDR & FPS Readiness (AI)', icon: 'sparkles', hue: 'violet', run: () => runAskGameCheck(it.title, it.objectId) },
      { label: saved ? 'Remove from Saved Games Library' : 'Add to Games Library (No Download Yet)', icon: saved ? 'x' : 'plus', hue: saved ? 'rose' : 'indigo', run: () => toggleSavedLibrary('game', { id: String(it.objectId || it.title), title: it.title, coverUrl: it.coverUrl || '', source: 'Hydra / Discover', sourceId: String(it.objectId || ''), genres: it.genres || [], metacriticScore: it.metacriticScore || 0 }) },
      { label: 'Collections & Custom Labels', icon: 'tag', hue: 'teal', run: () => openCollectionPicker('game', { itemId: String(it.objectId || it.title), title: it.title, subtitle: 'Discover / Hydra', coverUrl: it.coverUrl || '', source: 'game' }) },
      { label: 'Open Steam Store Page', icon: 'globe', hue: 'cyan', run: () => hydraAct('steamUri', { cmd: 'store', appId: it.objectId }) }
    ]
  });
}

function openDiscoverMusicQuickMenu(evt, al) {
  const saved = isInSavedLibrary('music', `dz_alb_${al.id}`);
  showPosterQuickMenu(evt, {
    title: al.title,
    subtitle: `${al.artist}${al.releaseYear ? ` • ${al.releaseYear}` : ''}`,
    actions: [
      { label: 'Stream Tracks & 30s Previews', icon: 'play', hue: 'emerald', run: () => openAlbumTracks(al) },
      { label: `Download Full Album (${musicDlQuality.value.toUpperCase().replace('_', ' ')})`, icon: 'download', hue: 'indigo', run: () => downloadUniversalAlbum(al) },
      { label: saved ? 'Remove from Saved Music Library' : 'Save Album to Music Library', icon: saved ? 'x' : 'plus', hue: saved ? 'rose' : 'cyan', run: () => toggleSavedLibrary('music', { id: `dz_alb_${al.id}`, title: al.title, subtitle: al.artist || '', coverUrl: al.coverUrl || '', source: al.source || 'Deezer', sourceId: String(al.id), sourceUrl: `${al.artist} ${al.title}`, trackCount: al.trackCount || 0, isAlbum: true }) },
      { label: 'Add to Playlist / Custom Labels', icon: 'tag', hue: 'teal', run: () => openCollectionPicker('music', { itemId: `dz_alb_${al.id}`, title: al.title, subtitle: al.artist, coverUrl: al.coverUrl || '', source: 'online', queryOrPath: `${al.artist} ${al.title}` }) }
    ]
  });
}

function resetFacetStateObj(st, sort = 'imdb', sortDir = 'desc') {
  st.query = '';
  st.facets = {};
  st.ranges = {};
  st.advisories = {};
  st.hideUnknownAdvisory = false;
  st.sort = sort;
  st.sortDir = sortDir;
}

const filmExternalFilterCount = computed(() =>
  (filmShelf.value !== 'all' ? 1 : 0) +
  (discGroupBy.value !== 'none' ? 1 : 0) +
  (tmdbMode.value ? 1 : 0)
);
const filmTotalFilterCount = computed(() => filmExternalFilterCount.value + countActiveFilters(filmFacetState.value));

function clearAllFilmDiscoverFilters() {
  filmQuery.value = '';
  filmGenre.value = 'all';
  filmRating.value = '0';
  filmQuality.value = 'all';
  filmSort.value = 'imdb';
  filmShelf.value = 'all';
  discGroupBy.value = 'none';
  filmRelaxedNote.value = '';
  tmdbMode.value = false;
  tmdbMaxCert.value = '';
  tmdbMinVotes.value = 0;
  tmdbMinRuntime.value = '';
  tmdbMaxRuntime.value = '';
  tmdbLang.value = '';
  tmdbYearMin.value = '';
  tmdbYearMax.value = '';
  resetFacetStateObj(filmFacetState.value, 'imdb', 'desc');
  sparseAutoPages.value.films = 0;
  loadDiscoverFilms(false, false);
}

const tvExternalFilterCount = computed(() =>
  (tvShelf.value !== 'all' ? 1 : 0) +
  (discGroupBy.value !== 'none' ? 1 : 0) +
  (tmdbMode.value ? 1 : 0)
);
const tvTotalFilterCount = computed(() => tvExternalFilterCount.value + countActiveFilters(tvFacetState.value));

function clearAllTvDiscoverFilters() {
  tvQuery.value = '';
  tvGenre.value = 'all';
  tvRating.value = '0';
  tvStatus.value = 'all';
  tvShelf.value = 'all';
  discGroupBy.value = 'none';
  tvRelaxedNote.value = '';
  tmdbMode.value = false;
  tmdbMinVotes.value = 0;
  tmdbLang.value = '';
  tmdbYearMin.value = '';
  tmdbYearMax.value = '';
  resetFacetStateObj(tvFacetState.value, 'rating', 'desc');
  sparseAutoPages.value.tv = 0;
  loadDiscoverTv(false, false);
}

const gameExternalFilterCount = computed(() =>
  (gameShelf.value !== 'all' ? 1 : 0) +
  (hideInstalledGames.value ? 1 : 0) +
  (discGroupBy.value !== 'none' ? 1 : 0) +
  (hydraServerGenre.value.trim() ? 1 : 0) +
  (hydraServerTag.value.trim() ? 1 : 0) +
  (hydraServerDev.value.trim() ? 1 : 0) +
  (hydraServerDeckOnly.value ? 1 : 0)
);
const gameTotalFilterCount = computed(() => gameExternalFilterCount.value + countActiveFilters(gameFacetState.value));

function clearAllGameDiscoverFilters() {
  gameQuery.value = '';
  gameShelf.value = 'all';
  hideInstalledGames.value = false;
  discGroupBy.value = 'none';
  hydraServerGenre.value = '';
  hydraServerTag.value = '';
  hydraServerDev.value = '';
  hydraServerDeckOnly.value = false;
  gameRelaxedNote.value = '';
  resetFacetStateObj(gameFacetState.value, 'popularity', 'desc');
  sparseAutoPages.value.games = 0;
  loadDiscoverGames('', false, false);
}

const musicExternalFilterCount = computed(() =>
  (musicShelf.value !== 'all' ? 1 : 0) +
  (discGroupBy.value !== 'none' ? 1 : 0)
);
const musicTotalFilterCount = computed(() => musicExternalFilterCount.value + countActiveFilters(musicFacetState.value));

function clearAllMusicDiscoverFilters() {
  musicSearchQuery.value = '';
  musicShelf.value = 'all';
  discGroupBy.value = 'none';
  resetFacetStateObj(musicFacetState.value, 'popularity', 'desc');
  sparseAutoPages.value.music = 0;
  searchLiveMusic('Soundtrack', false, false);
}

function hasFacetGroupActive(state, ...keys) {
  for (const k of keys) {
    const g = state?.facets?.[k];
    if ((g?.include?.length || 0) > 0 || (g?.exclude?.length || 0) > 0) return true;
  }
  return false;
}

function hasRangeActive(state, ...keys) {
  for (const k of keys) {
    const r = state?.ranges?.[k];
    if (!r) continue;
    if ((r.min !== null && r.min !== '' && r.min !== undefined) || (r.max !== null && r.max !== '' && r.max !== undefined)) return true;
  }
  return false;
}

function stateNeedsHydration(domain) {
  if (domain === 'films' || domain === 'tv') {
    const st = domain === 'films' ? filmFacetState.value : tvFacetState.value;
    if (st?.hideUnknownAdvisory) return true;
    if (Object.values(st?.advisories || {}).some(v => v && v !== 'any')) return true;
    if (hasFacetGroupActive(st, 'keywords', 'countries', 'certs')) return true;
    if (hasRangeActive(st, 'metacritic')) return true;
    if (st?.sort === 'metacritic') return true;
    if (/\b(nudity|violence|profanity|alcohol|drugs|fright|frightening|fsk|cert|kw|keyword|tag|country|origin|mc|metacritic)\b/i.test(st?.query || '')) return true;
    return false;
  }
  if (domain === 'games') {
    const st = gameFacetState.value;
    if (hasFacetGroupActive(st, 'age', 'descriptors')) return true;
    if (hasRangeActive(st, 'scorePct', 'metacritic')) return true;
    if (st?.sort === 'score' || st?.sort === 'metacritic') return true;
    if (/\b(esrb|pegi|usk|cert|rating_age|score|reviewpct|mc|metacritic)\b/i.test(st?.query || '')) return true;
    return false;
  }
  if (domain === 'music') {
    const st = musicFacetState.value;
    if (hasRangeActive(st, 'year')) return true;
    if (st?.sort === 'year') return true;
    if (/\b(year|decade)\b/i.test(st?.query || '')) return true;
    return false;
  }
  return false;
}

function itemHasHydratedMeta(domain, item) {
  if (item?.hydrated) return true;
  if (domain === 'films' || domain === 'tv') {
    const pg = item?.parentsGuide;
    return Boolean(pg && typeof pg === 'object' && Object.keys(pg).length > 0);
  }
  if (domain === 'games') {
    return Boolean(item?.esrb || item?.pegi || item?.usk || (item?.scorePct || 0) > 0);
  }
  if (domain === 'music') {
    return Boolean((item?.releaseYear || 0) > 0);
  }
  return true;
}

function getUnhydratedCandidates(domain, silent) {
  const normMus = x => String(x || '').toLowerCase().replace(/[^a-z0-9]/g, '');
  if (domain === 'films') {
    return discoveredFilms.value.filter(m => m.imdbId && (!silent || (!itemHasHydratedMeta('films', m) && !hydratedKeys.films.has(m.imdbId))));
  }
  if (domain === 'tv') {
    return discoveredTv.value.filter(s => (s.imdbId || s.tvMazeId) && (!silent || (!itemHasHydratedMeta('tv', s) && !hydratedKeys.tv.has(s.imdbId || `mz:${s.tvMazeId}`))));
  }
  if (domain === 'games') {
    return gameItems.value.filter(g => g.objectId && (!silent || (!itemHasHydratedMeta('games', g) && !hydratedKeys.games.has(String(g.objectId)))));
  }
  if (domain === 'music') {
    return musicAlbumItems.value.filter(a => (a.artist || a.title) && (!silent || (!itemHasHydratedMeta('music', a) && !hydratedKeys.music.has(`${normMus(a.artist)}|${normMus(a.title)}`))));
  }
  return [];
}

async function hydrateDiscoverPage(domain, { silent = false, maxChunks = 1 } = {}) {
  if (hydrateBusy.value) return;
  const normMus = x => String(x || '').toLowerCase().replace(/[^a-z0-9]/g, '');
  const initialCandidates = getUnhydratedCandidates(domain, silent);
  if (!initialCandidates.length) return;

  hydrateBusy.value = true;
  if (silent) autoHydrating.value = true;
  let totalHydratedThisRun = 0;
  let chunksRun = 0;

  try {
    while (chunksRun < maxChunks) {
      if (silent && domain !== effectiveSection.value) break;
      const candidates = getUnhydratedCandidates(domain, silent);
      const batch = candidates.slice(0, 120);
      if (!batch.length) break;
      chunksRun++;

      let itemsPayload = [];
      if (domain === 'films') {
        batch.forEach(m => hydratedKeys.films.add(m.imdbId));
        itemsPayload = batch.map(m => ({ imdbId: m.imdbId || '' }));
      } else if (domain === 'tv') {
        batch.forEach(s => hydratedKeys.tv.add(s.imdbId || `mz:${s.tvMazeId}`));
        itemsPayload = batch.map(s => ({ imdbId: s.imdbId || '', tvMazeId: s.tvMazeId || 0 }));
      } else if (domain === 'games') {
        batch.forEach(g => hydratedKeys.games.add(String(g.objectId)));
        itemsPayload = batch.map(g => ({ steamAppId: String(g.objectId || '') }));
      } else if (domain === 'music') {
        batch.forEach(a => hydratedKeys.music.add(`${normMus(a.artist)}|${normMus(a.title)}`));
        itemsPayload = batch.map(a => ({ artist: a.artist || '', title: a.title || '' }));
      }

      const r = await api('/api/metadata/hydrate-batch', { domain, items: itemsPayload });
      if (r?.ok && r.data) {
        totalHydratedThisRun += Number(r.hydrated || 0);
        const map = r.data;
        if (domain === 'films') {
          discoveredFilms.value = freezeCatalogItemsRaw(discoveredFilms.value.map(m => {
            const hit = map[m.imdbId];
            if (!hit) return m;
            return {
              ...m,
              hydrated: true,
              certificate: hit.certificate || m.certificate,
              fsk: hit.fsk || m.fsk,
              metacriticScore: hit.metacriticScore || m.metacriticScore,
              parentsGuide: hit.parentsGuide || m.parentsGuide,
              keywords: (hit.keywords || []).length ? hit.keywords : m.keywords,
              countries: (hit.countries || []).length ? hit.countries : m.countries,
              languages: (hit.languages || []).length ? hit.languages : m.languages
            };
          }));
          dc.films = discoveredFilms.value;
        } else if (domain === 'tv') {
          discoveredTv.value = freezeCatalogItemsRaw(discoveredTv.value.map(s => {
            const hit = map[s.imdbId] || map[`mz:${s.tvMazeId}`];
            if (!hit) return s;
            return {
              ...s,
              hydrated: true,
              certificate: hit.certificate || s.certificate,
              fsk: hit.fsk || s.fsk,
              parentsGuide: hit.parentsGuide || s.parentsGuide,
              keywords: (hit.keywords || []).length ? hit.keywords : s.keywords,
              countries: (hit.countries || []).length ? hit.countries : s.countries,
              network: hit.network || s.network
            };
          }));
          dc.tvShows = discoveredTv.value;
        } else if (domain === 'games') {
          gameItems.value = freezeCatalogItemsRaw(gameItems.value.map(g => {
            const hit = map[String(g.objectId || '')];
            if (!hit) return g;
            return {
              ...g,
              hydrated: true,
              esrb: hit.esrb || g.esrb || '',
              pegi: hit.pegi || g.pegi || '',
              usk: hit.usk || g.usk || '',
              esrbDescriptors: (hit.esrbDescriptors || []).length ? hit.esrbDescriptors : (g.esrbDescriptors || []),
              pegiDescriptors: (hit.pegiDescriptors || []).length ? hit.pegiDescriptors : (g.pegiDescriptors || []),
              uskDescriptors: (hit.uskDescriptors || []).length ? hit.uskDescriptors : (g.uskDescriptors || []),
              tags: (hit.tags || []).length ? hit.tags : (g.tags || []),
              steamCategories: (hit.steamCategories || []).length ? hit.steamCategories : (g.steamCategories || []),
              deckStatus: hit.deckStatus !== undefined && hit.deckStatus !== null ? hit.deckStatus : g.deckStatus,
              scorePct: hit.scorePct || g.scorePct || 0,
              voteCount: hit.voteCount || g.voteCount || 0,
              releaseYear: hit.releaseYear || g.releaseYear || 0
            };
          }));
          dc.games = gameItems.value;
        } else if (domain === 'music') {
          musicAlbumItems.value = freezeCatalogItemsRaw(musicAlbumItems.value.map(a => {
            const hit = map[`${normMus(a.artist)}|${normMus(a.title)}`];
            if (!hit) return a;
            return {
              ...a,
              hydrated: true,
              explicit: hit.explicit || a.explicit,
              genre: hit.genre || a.genre,
              releaseYear: hit.releaseYear || a.releaseYear,
              rank: hit.rank || a.rank
            };
          }));
          dc.music = musicAlbumItems.value;
        }
      } else {
        break;
      }

      // Once we already have plenty of matching cards on screen (>= 36), pause background chunks until user scrolls
      if (silent && refinedCountForSection(domain) >= 36) break;
    }

    if (!silent) {
      notify(totalHydratedThisRun > 0
        ? `Hydrated ${totalHydratedThisRun} ${domain} cards with ratings, advisories & tags!`
        : 'All loaded cards are already hydrated.');
    }
  } catch (e) {
    if (!silent) notify('Hydration failed: ' + (e?.message || e), true);
  } finally {
    hydrateBusy.value = false;
    autoHydrating.value = false;
  }
}

async function maybeAutoHydrateSection(sec) {
  if (!stateNeedsHydration(sec)) return;
  // Drain up to 10 chunks (1,200 already-loaded items!) progressively until we fill the screen with >= 36 matches
  await hydrateDiscoverPage(sec, { silent: true, maxChunks: 10 });
}

function mcClass(score) {
  return score >= 75 ? 'mc-green' : (score >= 50 ? 'mc-yellow' : 'mc-red');
}

function ensureSectionLoaded(sec) {
  if (sec === 'films') {
    if (!discoveredFilms.value.length && !loadingFilms.value) loadDiscoverFilms(false, false);
  } else if (sec === 'tv') {
    if (!discoveredTv.value.length && !loadingTv.value) loadDiscoverTv(false, false);
  } else if (sec === 'games') {
    if (!gameItems.value.length && !gameLoading.value) loadDiscoverGames(gameServerParams.value.q, false, false);
  } else if (sec === 'music') {
    if (!musicAlbumItems.value.length && !musicAlbumLoading.value) searchLiveMusic(musicServerParams.value.q, false, false);
    if (!musicRecs.value.length) loadCuratedMusic();
  }
}

function isSectionBusy(sec) {
  if (isTmdbActiveForSection(sec)) return tmdbBusy.value;
  if (sec === 'films') return loadingFilms.value;
  if (sec === 'tv') return loadingTv.value;
  if (sec === 'games') return gameLoading.value;
  return musicAlbumLoading.value;
}

function sectionHasMore(sec) {
  if (isTmdbActiveForSection(sec)) return tmdbHasMore.value;
  if (sec === 'films') return filmHasMore.value;
  if (sec === 'tv') return tvHasMore.value;
  if (sec === 'games') return gameHasMore.value;
  return musicAlbumHasMore.value;
}

function hasActiveClientFilter(sec) {
  if (sec === 'films') return countActiveFilters(filmFacetState.value) > 0;
  if (sec === 'tv') return countActiveFilters(tvFacetState.value) > 0;
  if (sec === 'games') return hideInstalledGames.value || countActiveFilters(gameFacetState.value) > 0;
  return countActiveFilters(musicFacetState.value) > 0;
}

function refinedCountForSection(sec) {
  if (sec === 'films') return refinedFilms.value.length;
  if (sec === 'tv') return refinedTv.value.length;
  if (sec === 'games') return refinedGames.value.length;
  return refinedMusic.value.length;
}

function getScrollContainer() {
  return rootAnchorRef.value?.closest('.main-content') || null;
}

function viewportHasRoomForMore() {
  const el = getScrollContainer();
  if (!el) return false;
  return el.scrollHeight <= el.clientHeight + 260;
}

async function triggerAutoNextPage(sec = effectiveSection.value) {
  if (!infiniteScroll.value || sec === 'open') return;
  if (isSectionBusy(sec)) return;

  if (isTmdbActiveForSection(sec)) {
    if (!tmdbHasMore.value) return;
    await runTmdbDiscover(sec === 'tv' ? 'tv' : 'movie', true);
    return;
  }

  // Hydrate metadata asynchronously in the background without freezing infinite scroll!
  if (!hydrateBusy.value && stateNeedsHydration(sec) && getUnhydratedCandidates(sec, true).length > 0) {
    hydrateDiscoverPage(sec, { silent: true, maxChunks: 2 }).catch(() => {});
  }

  if (!sectionHasMore(sec)) return;
  if ((sparseAutoPages.value[sec] || 0) >= MAX_SPARSE_AUTO_PAGES) return;

  const beforeRefined = refinedCountForSection(sec);
  if (sec === 'films') await loadDiscoverFilms(true, false, true);
  else if (sec === 'tv') await loadDiscoverTv(true, false, true);
  else if (sec === 'games') await loadDiscoverGames(gameServerParams.value.q, true, false, true);
  else if (sec === 'music') await searchLiveMusic(musicServerParams.value.q, true, false, true);

  const afterRefined = refinedCountForSection(sec);
  if (hasActiveClientFilter(sec) && afterRefined <= beforeRefined) {
    sparseAutoPages.value[sec] = (sparseAutoPages.value[sec] || 0) + 1;
  } else {
    sparseAutoPages.value[sec] = 0;
  }
}

async function maybeSmartFillFilteredViewport(sec = effectiveSection.value) {
  if (!infiniteScroll.value || smartFillBusy || sec === 'open') return;
  smartFillBusy = true;
  try {
    await nextTick();
    let safetyHops = 0;
    while (
      infiniteScroll.value &&
      sec === effectiveSection.value &&
      safetyHops < MAX_SPARSE_AUTO_PAGES &&
      (sparseAutoPages.value[sec] || 0) < MAX_SPARSE_AUTO_PAGES
    ) {
      const needMoreCards = hasActiveClientFilter(sec)
        ? refinedCountForSection(sec) < MIN_VIEWPORT_CARDS
        : viewportHasRoomForMore();
      if (!needMoreCards) break;

      const hasUnhydrated = stateNeedsHydration(sec) && getUnhydratedCandidates(sec, true).length > 0;
      if (!hasUnhydrated && !sectionHasMore(sec)) break;
      if (isSectionBusy(sec)) break;
      if (!sectionHasMore(sec) && hydrateBusy.value) break;

      safetyHops++;
      await triggerAutoNextPage(sec);
      await nextTick();
    }
  } finally {
    smartFillBusy = false;
  }
}

function onContainerScrollOrWheel(ev) {
  if (!infiniteScroll.value) return;
  const now = Date.now();
  if (now - lastScrollCheckTs < 140) return;
  const sec = effectiveSection.value;
  if (sec === 'open' || isSectionBusy(sec)) return;

  const el = getScrollContainer();
  if (!el) return;
  const nearBottom = (el.scrollHeight - (el.scrollTop + el.clientHeight)) <= 1100;
  const wheelDownOnShortPage = ev?.type === 'wheel' && ev.deltaY > 0 && el.scrollHeight <= el.clientHeight + 120;
  if (nearBottom || wheelDownOnShortPage) {
    lastScrollCheckTs = now;
    // Active user scroll/wheel always unlocks another scan wave!
    if ((sparseAutoPages.value[sec] || 0) >= MAX_SPARSE_AUTO_PAGES) {
      sparseAutoPages.value[sec] = 0;
    }
    if (hasActiveClientFilter(sec) && refinedCountForSection(sec) < MIN_VIEWPORT_CARDS) {
      maybeSmartFillFilteredViewport(sec);
    } else {
      triggerAutoNextPage(sec);
    }
  }
}

function teardownScrollListeners() {
  if (scrollObserver) {
    scrollObserver.disconnect();
    scrollObserver = null;
  }
  if (boundScrollEl) {
    boundScrollEl.removeEventListener('scroll', onContainerScrollOrWheel);
    boundScrollEl.removeEventListener('wheel', onContainerScrollOrWheel);
    boundScrollEl = null;
  }
  window.removeEventListener('resize', onContainerScrollOrWheel);
}

function setupScrollObserver() {
  teardownScrollListeners();
  const rootEl = getScrollContainer();
  if (rootEl) {
    boundScrollEl = rootEl;
    rootEl.addEventListener('scroll', onContainerScrollOrWheel, { passive: true });
    rootEl.addEventListener('wheel', onContainerScrollOrWheel, { passive: true });
  }
  window.addEventListener('resize', onContainerScrollOrWheel, { passive: true });

  if (typeof IntersectionObserver !== 'undefined') {
    scrollObserver = new IntersectionObserver(
      entries => {
        if (entries.some(e => e.isIntersecting)) {
          if (hasActiveClientFilter(effectiveSection.value) && refinedCountForSection(effectiveSection.value) < MIN_VIEWPORT_CARDS) {
            maybeSmartFillFilteredViewport(effectiveSection.value);
          } else {
            triggerAutoNextPage(effectiveSection.value);
          }
        }
      },
      { root: rootEl, rootMargin: '1100px 0px', threshold: 0.01 }
    );
    if (scrollSentinelRef.value) scrollObserver.observe(scrollSentinelRef.value);
  }
}

watch(
  () => [effectiveSection.value, filmFacetState.value, tvFacetState.value, gameFacetState.value, musicFacetState.value, hideInstalledGames.value],
  async () => {
    const sec = effectiveSection.value;
    sparseAutoPages.value[sec] = 0;
    await maybeAutoHydrateSection(sec);
    await maybeSmartFillFilteredViewport(sec);
  },
  { deep: true }
);

watch(scrollSentinelRef, el => {
  if (scrollObserver && el) {
    scrollObserver.disconnect();
    scrollObserver.observe(el);
  }
});

onMounted(async () => {
  loadTmdbStatus();
  ensureSectionLoaded(effectiveSection.value);
  await nextTick();
  setupScrollObserver();
  await maybeAutoHydrateSection(effectiveSection.value);
  await maybeSmartFillFilteredViewport(effectiveSection.value);
});

onUnmounted(() => {
  stopPreview();
  teardownScrollListeners();
  if (filmDebounce) clearTimeout(filmDebounce);
  if (tvDebounce) clearTimeout(tvDebounce);
  if (gameDebounce) clearTimeout(gameDebounce);
  if (musicDebounce) clearTimeout(musicDebounce);
});

function setSection(sec) {
  activeSection.value = sec;
  dc.activeSection = sec;
  ensureSectionLoaded(sec);
}

function refreshActiveSection() {
  const sec = effectiveSection.value;
  if (sec === 'films') loadDiscoverFilms(false, true);
  else if (sec === 'tv') loadDiscoverTv(false, true);
  else if (sec === 'games') loadDiscoverGames(gameServerParams.value.q, false, true);
  else searchLiveMusic(musicServerParams.value.q, false, true);
}

// --- TV Series ---
async function loadDiscoverTv(append = false, forceRefresh = false, fromAutoScroll = false) {
  if (tvDebounce) { clearTimeout(tvDebounce); tvDebounce = null; }
  if (!fromAutoScroll) sparseAutoPages.value.tv = 0;
  const reqId = ++tvReqSeq;
  const sp = tvServerParams.value;
  const startPage = append ? tvPage.value + 1 : 1;
  const fetchTwoPages = !sp.q && (!append || hasActiveClientFilter('tv'));
  loadingTv.value = true;
  try {
    const mkUrl = (pg) => {
      const qs = new URLSearchParams({
        q: sp.q,
        genre: sp.genre,
        minRating: String(sp.minRating),
        status: sp.status,
        sort: sp.sort,
        order: sp.order,
        page: String(pg),
        limit: '60'
      });
      if (sp.minYear > 0) qs.set('minYear', String(sp.minYear));
      if (sp.maxYear > 0) qs.set('maxYear', String(sp.maxYear));
      if (sp.language) qs.set('language', sp.language);
      if (sp.network) qs.set('network', sp.network);
      if (forceRefresh) qs.set('refresh', '1');
      return `/api/discover/tvseries?${qs.toString()}`;
    };
    const [r1, r2] = await Promise.all([
      api(mkUrl(startPage)),
      fetchTwoPages ? api(mkUrl(startPage + 1)).catch(() => null) : Promise.resolve(null)
    ]);
    if (reqId !== tvReqSeq) return;
    if (!r1?.ok) { notify(r1?.message || 'TV series discovery failed', true); return; }
    const p2Items = (r2?.ok && Array.isArray(r2.items)) ? r2.items : [];
    const incoming = dedupeMerge(r1.items || [], p2Items, s => s.tvMazeId || s.title);
    tvRelaxedNote.value = r1.autoRelaxed ? (r1.relaxedNote || '') : '';
    discoveredTv.value = freezeCatalogItemsRaw(append ? dedupeMerge(discoveredTv.value, incoming, s => s.tvMazeId || s.title) : incoming);
    tvPage.value = p2Items.length > 0 ? (startPage + 1) : startPage;
    tvTotalCount.value = r1.totalCount || discoveredTv.value.length;
    tvHasMore.value = (p2Items.length > 0 ? !!r2.hasMore : !!r1.hasMore) && incoming.length > 0;
    Object.assign(dc, {
      tvShows: discoveredTv.value, tvQuery: sp.q, tvGenre: sp.genre,
      tvRating: String(sp.minRating), tvStatus: sp.status,
      tvPage: tvPage.value, tvTotalCount: tvTotalCount.value, tvHasMore: tvHasMore.value
    });
  } catch (err) {
    if (reqId === tvReqSeq) notify(err?.message || 'TV series discovery failed', true);
  } finally {
    if (reqId === tvReqSeq) loadingTv.value = false;
  }
  if (reqId === tvReqSeq) {
    maybeAutoHydrateSection('tv').catch(() => {});
    if (!fromAutoScroll) maybeSmartFillFilteredViewport('tv').catch(() => {});
  }
}

async function openTvModal(sh) {
  clearModalNotice();
  selectedTv.value = sh;
  tvSeasonNum.value = 1;
  tvSeasonCount.value = 1;
  tvDownloads.value = [];
  tvDownloadsError.value = '';
  try {
    const det = await api(`/api/tvseries/details/tvmaze_${sh.tvMazeId}?tvMazeId=${sh.tvMazeId}&title=${encodeURIComponent(sh.title)}`);
    const seasons = det?.seasons || [];
    if (seasons.length) {
      tvSeasonCount.value = Math.max(...seasons.map(s => s.season || s.number || 1));
    }
  } catch {}
}

async function searchTvSeasonLinks() {
  if (!selectedTv.value) return;
  tvDownloadsLoading.value = true;
  tvDownloadsError.value = '';
  try {
    const prefLang = store.cinemaSettings?.preferredSubLang || store.customization?.state?.profile?.preferredSubtitleLang || 'en';
    const r = await api(`/api/tvseries/season-downloads?title=${encodeURIComponent(selectedTv.value.title)}&season=${tvSeasonNum.value}&imdbId=${encodeURIComponent(selectedTv.value.imdbId || '')}&lang=${encodeURIComponent(prefLang)}`);
    if (!r?.ok) {
      tvDownloadsError.value = r?.message || 'Season source lookup failed.';
      tvDownloads.value = [];
      return;
    }
    tvDownloads.value = r.results || [];
    if (!tvDownloads.value.length) tvDownloadsError.value = `No releases found for Season ${tvSeasonNum.value}.`;
  } finally {
    tvDownloadsLoading.value = false;
  }
}

async function trackTvShow(sh) {
  const r = await api('/api/tvseries/save', {
    tvMazeId: sh.tvMazeId,
    title: sh.title,
    year: sh.year,
    imdbId: sh.imdbId,
    rating: sh.rating || 0,
    showStatus: sh.showStatus || '',
    posterUrl: sh.posterUrl || '',
    genres: sh.genres || [],
    summary: sh.summary || '',
    watchStatus: 'unstarted'
  });
  notify(r?.message || (r?.ok ? `Added ${sh.title} to TV Tracker.` : 'Could not save series.'), !r?.ok);
  setModalNotice(r?.message || (r?.ok ? `Saved "${sh.title}" to your TV Series Tracker.` : 'Save failed.'), !r?.ok, '');
  if (r?.ok) {
    discoveredTv.value = freezeCatalogItemsRaw(discoveredTv.value.map(x => x.tvMazeId === sh.tvMazeId ? { ...x, alreadyTracked: true } : x));
    dc.tvShows = discoveredTv.value;
    if (selectedTv.value && selectedTv.value.tvMazeId === sh.tvMazeId) {
      selectedTv.value = { ...selectedTv.value, alreadyTracked: true };
    }
    await addToSavedLibrary('tv', {
      id: `tvmaze_${sh.tvMazeId}`,
      title: sh.title,
      year: String(sh.year || ''),
      coverUrl: sh.posterUrl || '',
      imdbId: sh.imdbId || '',
      rating: sh.rating || 0,
      genres: sh.genres || [],
      source: 'TVMaze'
    });
  }
}

async function openTvMagnet(magnet, label) {
  const r = await api('/api/tvseries/magnet', { magnet, label });
  notify(r?.message || 'Magnet action triggered.', !r?.ok);
  setModalNotice(r?.message || 'Done.', !r?.ok, r?.missingHandler ? 'magnet' : '');
  if (r?.ok && selectedTv.value) {
    ensureSavedLibraryOnDownloadStart('tv', {
      id: selectedTv.value.tvMazeId ? `tvmaze_${selectedTv.value.tvMazeId}` : selectedTv.value.title,
      tvMazeId: selectedTv.value.tvMazeId,
      title: selectedTv.value.title,
      year: selectedTv.value.year,
      posterUrl: selectedTv.value.posterUrl,
      imdbId: selectedTv.value.imdbId,
      rating: selectedTv.value.rating,
      genres: selectedTv.value.genres,
      source: 'TVMaze'
    });
  }
}

// --- Films ---
async function loadDiscoverFilms(append = false, forceRefresh = false, fromAutoScroll = false) {
  if (filmDebounce) { clearTimeout(filmDebounce); filmDebounce = null; }
  if (!fromAutoScroll) sparseAutoPages.value.films = 0;
  const reqId = ++filmReqSeq;
  const sp = filmServerParams.value;
  const startPage = append ? filmPage.value + 1 : 1;
  const pageBatchCount = !sp.q
    ? (hasActiveClientFilter('films') ? 4 : (!append ? 2 : 1))
    : 1;
  loadingFilms.value = true;
  try {
    const mkUrl = (pg) => {
      const qs = new URLSearchParams({
        q: sp.q,
        genre: sp.genre,
        minRating: String(sp.minRating),
        quality: sp.quality,
        sort: sp.sort,
        order: sp.order,
        page: String(pg),
        limit: '50'
      });
      if (sp.minYear > 0) qs.set('minYear', String(sp.minYear));
      if (sp.maxYear > 0) qs.set('maxYear', String(sp.maxYear));
      if (forceRefresh) qs.set('refresh', '1');
      return `/api/discover/films?${qs.toString()}`;
    };
    const pageOffsets = Array.from({ length: pageBatchCount }, (_, idx) => startPage + idx);
    const responses = await Promise.all(pageOffsets.map((pg, idx) => idx === 0 ? api(mkUrl(pg)) : api(mkUrl(pg)).catch(() => null)));
    const r1 = responses[0];
    if (reqId !== filmReqSeq) return;
    if (!r1?.ok) { notify(r1?.message || 'Film discovery failed', true); return; }
    let incoming = [];
    let lastValidPage = startPage;
    let lastHasMore = !!r1.hasMore;
    for (let i = 0; i < responses.length; i++) {
      const rp = responses[i];
      if (rp?.ok && Array.isArray(rp.items) && rp.items.length > 0) {
        incoming = dedupeMerge(incoming, rp.items, m => m.imdbId || `${m.title}|${m.year}`);
        lastValidPage = startPage + i;
        lastHasMore = !!rp.hasMore;
      }
    }
    filmRelaxedNote.value = r1.autoRelaxed ? (r1.relaxedNote || '') : '';
    discoveredFilms.value = freezeCatalogItemsRaw(append ? dedupeMerge(discoveredFilms.value, incoming, m => m.imdbId || `${m.title}|${m.year}`) : incoming);
    filmPage.value = lastValidPage;
    filmTotalCount.value = r1.totalCount || discoveredFilms.value.length;
    filmHasMore.value = lastHasMore && incoming.length > 0;
    Object.assign(dc, {
      films: discoveredFilms.value, filmQuery: sp.q, filmGenre: sp.genre,
      filmRating: String(sp.minRating), filmQuality: sp.quality, filmSort: sp.sort,
      filmPage: filmPage.value, filmTotalCount: filmTotalCount.value, filmHasMore: filmHasMore.value
    });
  } catch (err) {
    if (reqId === filmReqSeq) notify(err?.message || 'Film discovery failed', true);
  } finally {
    if (reqId === filmReqSeq) loadingFilms.value = false;
  }
  if (reqId === filmReqSeq) {
    maybeAutoHydrateSection('films').catch(() => {});
    if (!fromAutoScroll) maybeSmartFillFilteredViewport('films').catch(() => {});
  }
}

function applyFilmShelf(shelfKey) {
  activeSection.value = 'films';
  filmShelf.value = filmShelf.value === shelfKey ? 'all' : shelfKey;
}

function openFilmModal(m) {
  selectedFilm.value = m;
  remuxList.value = [];
  remuxError.value = '';
  discAltCutsData.value = null;
  clearModalNotice();
}

async function checkDiscoverAltCuts() {
  if (!selectedFilm.value) return;
  discAltCutsLoading.value = true;
  try {
    const q = new URLSearchParams({
      title: selectedFilm.value.title || '',
      year: String(selectedFilm.value.year || ''),
      imdbId: selectedFilm.value.imdbId || ''
    });
    const r = await api(`/api/cinema/alternate-cuts?${q.toString()}`);
    if (r?.ok) discAltCutsData.value = r;
    else notify(r?.message || 'Alternate cuts lookup failed.', true);
  } finally {
    discAltCutsLoading.value = false;
  }
}

async function searchRemux() {
  if (!selectedFilm.value) return;
  remuxLoading.value = true;
  remuxError.value = '';
  try {
    const q = `${selectedFilm.value.title} ${selectedFilm.value.year}`;
    const r = await api(`/api/discover/remux?q=${encodeURIComponent(q)}`);
    if (!r?.ok) {
      remuxError.value = r?.message || 'Remux index unreachable or blocked on this network.';
      remuxList.value = [];
      return;
    }
    remuxList.value = r.results || [];
    if (!remuxList.value.length) remuxError.value = 'No additional Remux releases found for this title.';
  } catch (err) {
    remuxError.value = err?.message || 'Remux search failed.';
    remuxList.value = [];
  } finally {
    remuxLoading.value = false;
  }
}

// --- Games ---
async function loadDiscoverGames(q, append = false, forceRefresh = false, fromAutoScroll = false) {
  if (gameDebounce) { clearTimeout(gameDebounce); gameDebounce = null; }
  if (!fromAutoScroll) sparseAutoPages.value.games = 0;
  const reqId = ++gameReqSeq;
  const sp = gameServerParams.value;
  const effectiveQ = q !== undefined ? q : sp.q;
  const nextSkip = append ? gameSkip.value + 72 : 0;
  gameLoading.value = true;
  try {
    if (!append) gameResultBadge.value = effectiveQ ? `Searching '${effectiveQ}'...` : 'Loading 227k+ Catalogue...';
    const qs = new URLSearchParams({
      q: effectiveQ || '',
      take: '72',
      skip: String(nextSkip),
      sortBy: sp.sort,
      sortOrder: sp.order
    });
    if (sp.genres) qs.set('genres', sp.genres);
    if (sp.tags) qs.set('tags', sp.tags);
    if (sp.developers) qs.set('developers', sp.developers);
    if (sp.deck) qs.set('deck', sp.deck);
    if (sp.proton) qs.set('proton', sp.proton);
    if (forceRefresh) qs.set('refresh', '1');
    const r = await api(`/api/hydra/search?${qs.toString()}`);
    if (reqId !== gameReqSeq) return;
    if (!r?.ok) {
      gameResultBadge.value = 'Search Error';
      if (r?.message) notify(r.message, true);
      return;
    }
    const incoming = r.items || [];
    gameRelaxedNote.value = r.autoRelaxed ? (r.relaxedNote || '') : '';
    gameCustomJsonMatches.value = r.customJsonMatches || [];
    gameItems.value = freezeCatalogItemsRaw(append ? dedupeMerge(gameItems.value, incoming, g => g.objectId || g.title) : incoming);
    store.hydraItems = gameItems.value;
    gameSkip.value = nextSkip;
    gameTotalMatches.value = r.totalCatalogueMatches || 0;
    gameHasMore.value = !!r.hasMore && incoming.length > 0;
    gameResultBadge.value = r.mode === 'hot'
      ? `${gameItems.value.length} Trending${gameTotalMatches.value ? ' / ' + gameTotalMatches.value.toLocaleString() : ''}`
      : `${gameItems.value.length}${gameTotalMatches.value ? ' of ' + gameTotalMatches.value.toLocaleString() : ''} matches`;
    Object.assign(dc, {
      games: gameItems.value, gameQuery: q, gameSkip: gameSkip.value,
      gameTotalMatches: gameTotalMatches.value, gameHasMore: gameHasMore.value,
      gameResultBadge: gameResultBadge.value
    });
  } catch (err) {
    if (reqId === gameReqSeq) {
      gameResultBadge.value = 'Search Error';
      notify(err?.message || 'Game search failed.', true);
    }
    return;
  } finally {
    if (reqId === gameReqSeq) gameLoading.value = false;
  }
  if (reqId === gameReqSeq) {
    maybeAutoHydrateSection('games').catch(() => {});
    if (!fromAutoScroll) maybeSmartFillFilteredViewport('games').catch(() => {});
  }
}

const filteredGameItems = computed(() => {
  if (!hideInstalledGames.value) return gameItems.value;
  return gameItems.value.filter(it => !it.installedOnSteam);
});

async function openGameSources(it) {
  clearModalNotice();
  gameSourcesModal.value = { loading: true, item: it, options: [], inspect: null, error: '' };
  const [r, insp] = await Promise.all([
    api(`/api/hydra/sources?shop=${encodeURIComponent(it.shop)}&objectId=${encodeURIComponent(it.objectId)}&title=${encodeURIComponent(it.title || '')}`),
    api(`/api/hydra-parity/store-inspect?shop=${encodeURIComponent(it.shop)}&objectId=${encodeURIComponent(it.objectId)}&title=${encodeURIComponent(it.title || '')}`)
  ]);
  gameSourcesModal.value = {
    loading: false,
    item: it,
    inspect: insp?.ok ? insp : null,
    options: r?.options || insp?.downloadSources?.options || [],
    error: r?.ok === false ? (r.message || 'Failed to load Hydra sources.') : ''
  };
}

async function startInAppGameDownload(link, gameTitle) {
  if (!link?.uri) return;
  const srcGame = gameSourcesModal.value?.item || null;
  if (link.isMagnet || String(link.uri).toLowerCase().endsWith('.torrent')) {
    const r = await api('/api/hydra-parity/torrent/start', {
      uri: link.uri,
      gameTitle: gameTitle || ''
    });
    notify(r?.message || 'Started torrent.', !r?.ok);
    setModalNotice(r?.message || 'Started.', !r?.ok, '');
    if (r?.ok) {
      if (srcGame) ensureSavedLibraryOnDownloadStart('game', { ...srcGame, source: 'Hydra / Torrent' });
      else pollDownloadsBadge().catch(() => {});
      gameSourcesModal.value = null;
      switchTab('tab-downloads');
    }
  } else {
    const r = await api('/api/hydra-parity/download/direct-or-hoster', {
      url: link.uri,
      gameTitle: gameTitle || ''
    });
    if (r?.ok) {
      notify(r.message);
      if (srcGame) ensureSavedLibraryOnDownloadStart('game', { ...srcGame, source: 'Hydra / Direct' });
      else pollDownloadsBadge().catch(() => {});
      gameSourcesModal.value = null;
      switchTab('tab-downloads');
    } else if (r?.requiresBrowserFallback) {
      setModalNotice(r.message, true, '');
      openExternalUrl(link.uri);
    } else {
      notify(r?.message || 'Direct download failed.', true);
      setModalNotice(r?.message || 'Failed.', true, '');
    }
  }
}

async function hydraAct(action, extra = {}) {
  const r = await api('/api/hydra/action', { action, ...extra });
  notify(r.message, !r.ok);
  setModalNotice(r.message, !r.ok, r?.missingHandler ? 'magnet' : '');
}

function formatFilmLinkLabel(t) {
  const parts = [t.quality, t.type];
  if (t.codec) parts.push(t.codec);
  if (t.bitDepth === '10') parts.push('10-bit');
  if (t.audio) parts.push(t.audio);
  const seedTxt = (t.seeds >= 100) ? '100+ seeds' : `${t.seeds} seeds`;
  return `${parts.filter(Boolean).join(' ')} (${t.size} • ${seedTxt})`;
}

function copyText(txt) {
  navigator.clipboard.writeText(txt);
  notify('Copied link to clipboard');
  setModalNotice('Link copied to clipboard.', false, '');
}

// --- Music ---
async function searchLiveMusic(q, append = false, forceRefresh = false, fromAutoScroll = false) {
  if (musicDebounce) { clearTimeout(musicDebounce); musicDebounce = null; }
  if (!fromAutoScroll) sparseAutoPages.value.music = 0;
  const reqId = ++musicReqSeq;
  const sp = musicServerParams.value;
  const effectiveQ = (q !== undefined && q !== null && String(q).trim()) ? String(q).trim() : sp.q;
  const nextOffset = append ? musicAlbumOffset.value + 72 : 0;
  musicAlbumLoading.value = true;
  try {
    const qs = new URLSearchParams({
      q: effectiveQ,
      limit: '72',
      offset: String(nextOffset),
      sort: sp.sort,
      order: sp.order
    });
    if (forceRefresh) qs.set('refresh', '1');
    const r = await api(`/api/discover/music/search?${qs.toString()}`);
    if (reqId !== musicReqSeq) return;
    if (!r?.ok) {
      notify(r?.message || 'Music search failed', true);
      return;
    }
    const incoming = r.items || [];
    musicAlbumItems.value = freezeCatalogItemsRaw(append ? dedupeMerge(musicAlbumItems.value, incoming, a => `${a.source || 'dz'}:${a.id || a.title}`) : incoming);
    musicAlbumOffset.value = nextOffset;
    musicAlbumTotal.value = r.total || musicAlbumItems.value.length;
    musicAlbumHasMore.value = !!r.hasMore && incoming.length > 0;
    musicAlbumSource.value = r.source || 'Deezer';
    Object.assign(dc, {
      music: musicAlbumItems.value, musicQuery: q || '', musicOffset: musicAlbumOffset.value,
      musicTotal: musicAlbumTotal.value, musicHasMore: musicAlbumHasMore.value,
      musicSource: musicAlbumSource.value
    });
  } catch (err) {
    if (reqId === musicReqSeq) notify(err?.message || 'Music search failed', true);
  } finally {
    if (reqId === musicReqSeq) musicAlbumLoading.value = false;
  }
  if (reqId === musicReqSeq) {
    maybeAutoHydrateSection('music').catch(() => {});
    if (!fromAutoScroll) maybeSmartFillFilteredViewport('music').catch(() => {});
  }
}

async function loadCuratedMusic() {
  const res = await api('/api/discover/music');
  musicRecs.value = freezeCatalogItemsRaw(Array.isArray(res) ? res : (res?.items || []));
  dc.musicRecs = musicRecs.value;
}

async function openMagnet(uri, domainOverride = '', titleOverride = '') {
  const sec = effectiveSection.value;
  const dom = domainOverride || (sec === 'films' ? 'film' : (sec === 'tv' ? 'tv' : 'game'));
  const seriesTitle = dom === 'tv' ? (selectedTv.value?.title || '') : '';
  const r = await api('/api/downloads/magnet', {
    magnet: uri,
    domain: dom,
    title: titleOverride || selectedFilm.value?.title || selectedTv.value?.title || '',
    seriesTitle
  });
  notify(r.message, !r.ok);
  setModalNotice(r.message, !r.ok, r?.missingHandler ? 'magnet' : '');
  if (r?.ok) {
    if (dom === 'film' && selectedFilm.value) {
      ensureSavedLibraryOnDownloadStart('film', {
        id: selectedFilm.value.imdbId || selectedFilm.value.title,
        title: selectedFilm.value.title,
        year: selectedFilm.value.year,
        posterUrl: selectedFilm.value.posterUrl,
        imdbId: selectedFilm.value.imdbId,
        rating: selectedFilm.value.rating,
        metacriticScore: selectedFilm.value.metacriticScore,
        genres: selectedFilm.value.genres,
        source: 'Discover'
      });
    } else if (dom === 'tv' && selectedTv.value) {
      ensureSavedLibraryOnDownloadStart('tv', {
        id: selectedTv.value.tvMazeId ? `tvmaze_${selectedTv.value.tvMazeId}` : selectedTv.value.title,
        tvMazeId: selectedTv.value.tvMazeId,
        title: selectedTv.value.title,
        year: selectedTv.value.year,
        posterUrl: selectedTv.value.posterUrl,
        imdbId: selectedTv.value.imdbId,
        rating: selectedTv.value.rating,
        genres: selectedTv.value.genres,
        source: 'TVMaze'
      });
    } else {
      pollDownloadsBadge().catch(() => {});
    }
  }
}

async function streamTrailerMpc(url) {
  const r = await api('/api/cinema/media', { action: 'streamUrlMpc', url });
  notify(r.message, !r.ok);
  setModalNotice(r.message, !r.ok, '');
}

async function openQobuz(uri) {
  const r = await api('/api/music/action', { action: 'deepLink', uri });
  notify(r.message, !r.ok);
  setModalNotice(r.message, !r.ok, r?.missingHandler ? 'qobuz' : '');
}

async function downloadUniversalAlbum(al) {
  const r = await api('/api/music/universal/download', {
    queryOrUrl: `ytsearch1:${al.artist} ${al.title} full album`,
    title: al.title,
    artist: al.artist || '',
    album: al.title || 'Album',
    coverUrl: al.coverUrl || '',
    quality: musicDlQuality.value,
    isAlbum: true,
    albumId: al.source === 'Deezer' ? String(al.id || '') : ''
  });
  notify(r?.message || 'Album download queued.', !r?.ok);
  setModalNotice(r?.message || 'Queued.', !r?.ok, r?.missingTool ? 'yt-dlp' : '');
  if (r?.ok) pollDownloadsBadge().catch(() => {});
}

async function downloadUniversalTrack(al, tr) {
  const r = await api('/api/music/universal/download', {
    queryOrUrl: `${al.artist} - ${tr.title}`,
    title: tr.title,
    artist: al.artist || '',
    album: al.title || 'Singles',
    coverUrl: al.coverUrl || '',
    quality: musicDlQuality.value,
    isAlbum: false
  });
  notify(r?.message || 'Track download queued.', !r?.ok);
  setModalNotice(r?.message || 'Queued.', !r?.ok, r?.missingTool ? 'yt-dlp' : '');
  if (r?.ok) pollDownloadsBadge().catch(() => {});
}

function streamUniversalTrack(al, tr) {
  playUniversalTrack({
    id: `disc_${al.id}_${tr.number}`,
    title: tr.title,
    artist: al.artist || '',
    album: al.title || 'Online Stream',
    coverUrl: al.coverUrl || '',
    source: 'online',
    queryOrUrl: `${al.artist} - ${tr.title}`,
    durationSec: tr.durationSec || 0
  });
}

async function openAlbumTracks(al) {
  stopPreview();
  clearModalNotice();
  musicTracksModal.value = { loading: true, album: al, tracks: [], error: '' };
  const r = await api(`/api/discover/music/tracks?albumId=${encodeURIComponent(al.id)}&source=${encodeURIComponent(al.source || 'Deezer')}`);
  musicTracksModal.value = {
    loading: false,
    album: al,
    tracks: r?.tracks || [],
    error: r?.ok === false ? (r.message || 'Track previews unavailable.') : ''
  };
}

function togglePreview(url) {
  if (!url) return;
  if (playingPreviewUrl.value === url && previewAudio.value) {
    previewAudio.value.pause();
    playingPreviewUrl.value = '';
    return;
  }
  if (!previewAudio.value) previewAudio.value = new Audio();
  previewAudio.value.src = url;
  previewAudio.value.volume = 0.65;
  previewAudio.value.onended = () => { playingPreviewUrl.value = ''; };
  previewAudio.value.play().catch(() => { notify('Preview playback failed.', true); playingPreviewUrl.value = ''; });
  playingPreviewUrl.value = url;
}

function stopPreview() {
  if (previewAudio.value) {
    previewAudio.value.pause();
    previewAudio.value.src = '';
  }
  playingPreviewUrl.value = '';
}
</script>

<template>
  <component :is="embedded ? 'div' : 'section'" :class="embedded ? '' : 'view-pane'">
    <div ref="rootAnchorRef"></div>
    <div v-if="!embedded" class="section-header">
      <div>
        <h1 class="section-title">Discover &amp; Acquire — Films, TV Series, Games &amp; Music</h1>
        <p class="section-desc">Cached search across IMDb + Metacritic 4K films, TVMaze TV series, 225,000+ Hydra games, and Deezer / iTunes albums.</p>
      </div>
      <div class="btn-row">
        <button class="btn btn-gold" :class="(effectiveSection === 'films') ? 'tab-active' : 'tab-idle'" @click="setSection('films')">
          <BreezeIcon name="film" :size="14" /> Films ({{ discoveredFilms.length }})
        </button>
        <button class="btn btn-indigo" :class="(effectiveSection === 'tv') ? 'tab-active' : 'tab-idle'" @click="setSection('tv')">
          <BreezeIcon name="tv" :size="14" /> TV Series ({{ discoveredTv.length }})
        </button>
        <button class="btn btn-emerald" :class="(effectiveSection === 'games') ? 'tab-active' : 'tab-idle'" @click="setSection('games')">
          <BreezeIcon name="gamepad" :size="14" /> Games ({{ filteredGameItems.length }})
        </button>
        <button class="btn btn-purple" :class="(effectiveSection === 'music') ? 'tab-active' : 'tab-idle'" @click="setSection('music')">
          <BreezeIcon name="music" :size="14" /> Music ({{ musicAlbumItems.length }})
        </button>
        <button class="btn btn-teal" :class="(effectiveSection === 'open') ? 'tab-active' : 'tab-idle'" @click="setSection('open')">
          <BreezeIcon name="globe" :size="14" /> Open Archive, Indie &amp; FLAC Radio
        </button>
        <button
          class="btn btn-sm btn-teal"
          :class="infiniteScroll ? 'tab-active' : 'tab-idle'"
          title="Toggle Hybrid Auto-Infinite Scroll vs Manual Load More pagination"
          @click="infiniteScroll = !infiniteScroll; if (infiniteScroll) sparseAutoPages[effectiveSection] = 0"
        >
          {{ infiniteScroll ? '∞ Auto-Scroll: ON' : '∞ Auto-Scroll: OFF' }}
        </button>
        <button class="btn btn-sm btn-amber" :disabled="clearCacheBusy" :title="discoverCacheTooltip" @click="clearDiscoverCacheNow">
          Clear Discover Cache
        </button>
        <button class="btn btn-sm btn-cyan" @click="refreshActiveSection" title="Bypass cache and fetch fresh results">
          <BreezeIcon name="refresh" :size="13" /> Refresh
        </button>
      </div>
    </div>

    <DownloadsStatusStrip v-if="effectiveSection !== 'music'" />

    <!-- ==================== TAB 1: FILMS ==================== -->
    <div v-show="effectiveSection === 'films'" class="card accent-gold">
      <div class="card-title">
        <span>Unowned Films — Live IMDb + Metacritic, 4K Trailers &amp; Magnets</span>
        <div class="btn-row" style="flex-wrap:wrap;">
          <span v-if="filmTotalCount" class="badge badge-gold">{{ discoveredFilms.length }} / {{ filmTotalCount.toLocaleString() }} films</span>
          <span style="font-size:11.2px;font-weight:700;color:var(--text-muted);">View:</span>
          <button class="btn btn-sm btn-cyan" :class="discViewMode === 'grid' ? 'tab-active' : 'tab-idle'" @click="discViewMode = 'grid'">Poster Grid</button>
          <button class="btn btn-sm btn-cyan" :class="discViewMode === 'table' ? 'tab-active' : 'tab-idle'" @click="discViewMode = 'table'">List / Table</button>
          <select class="select" v-model="discGroupBy" style="padding:3px 7px;font-size:11.5px;" title="Group films like Library">
            <option value="none">Group: None</option>
            <option value="decade">Group: Decade</option>
            <option value="genre">Group: Primary Genre</option>
            <option value="status">Group: Quality (4K / 1080p)</option>
          </select>
          <button class="btn btn-sm btn-pink" @click="surpriseDiscoverPick('films')" title="Pick a random film matching active filters">Surprise Pick</button>
          <button v-if="embedded" class="btn btn-sm btn-teal" :class="showEmbeddedOpenArchive ? 'tab-active' : 'tab-idle'" @click="showEmbeddedOpenArchive = !showEmbeddedOpenArchive">
            {{ showEmbeddedOpenArchive ? 'Hide Public-Domain Archive' : 'Public-Domain Classics (Archive.org)' }}
          </button>
          <button
            v-if="tmdbHasKey"
            class="btn btn-sm btn-sky"
            :class="tmdbMode ? 'tab-active' : 'tab-idle'"
            @click="tmdbMode = !tmdbMode; if (tmdbMode) { syncTmdbSortFromFacet('films'); if (!tmdbResults.length) runTmdbDiscover('movie'); }"
          >
            {{ tmdbMode ? 'TMDB Server: ON' : 'Use TMDB Server' }}
          </button>
          <button v-else class="btn btn-sm btn-indigo" title="Optional free TMDB v3 key unlocks server-side keyword/cert/runtime Discover" @click="navigateToFeature({ tab: 'tab-setup', subTab: 'connections' })">Optional TMDB</button>
          <button v-if="embedded" class="btn btn-sm btn-amber" :disabled="clearCacheBusy" :title="discoverCacheTooltip" @click="clearDiscoverCacheNow">Clear Discover Cache</button>
          <button v-if="embedded" class="btn btn-sm btn-cyan" @click="refreshActiveSection" title="Bypass cache and fetch fresh results"><BreezeIcon name="refresh" :size="12" /></button>
        </div>
      </div>

      <div v-if="embedded && showEmbeddedOpenArchive && effectiveSection === 'films'" style="margin:10px 0;">
        <Wave6OpenMediaHubPanel default-tab="archive" default-archive-domain="film" :compact="true" />
      </div>

      <!-- ONE Single Unified Search + Sort + Facet + Advisory Bar (Zero Duplication!) -->
      <UniversalFacetBar
        :schema="filmFacetSchema"
        :items="discoveredFilms"
        :state="filmFacetState"
        :total-filtered="refinedFilms.length"
        :show-hydrate="discoveredFilms.length > 0"
        :hydrate-busy="hydrateBusy"
        :external-active-count="filmExternalFilterCount"
        default-sort="imdb"
        default-sort-dir="desc"
        @reset="clearAllFilmDiscoverFilters"
        @hydrate="hydrateDiscoverPage('films')"
      />

      <!-- Library-Parity Quick Shelf Chips & Household Rank-For Selector -->
      <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;align-items:center;">
        <button v-for="[sk, sl] in [['all','All Catalog'],['unowned','Unowned Only'],['saved','Saved / Watchlist'],['4k','4K UHD (2160p)'],['1080p','1080p BluRay'],['top_imdb','IMDb 8.0+'],['mc_must','Metacritic 81+'],['classic','Classic Pre-1980'],['thriller_4k','4K Thrillers'],['scifi','Sci-Fi (8.0+)'],['datenight','Date-Night'],['crime','Crime & Mystery']]" :key="sk" class="chip" :class="[sk === 'saved' || sk === 'crime' ? 'indigo' : (sk === 'datenight' ? 'pink' : 'gold'), { active: filmShelf === sk }]" @click="filmShelf = sk">
          {{ sl }}
        </button>
        <span v-if="store.customization?.state?.profile?.householdMode !== 'solo'" style="display:inline-flex;align-items:center;gap:3px;margin-left:auto;">
          <span style="font-size:11px;color:var(--text-dim);margin-right:3px;">Rank For:</span>
          <button v-for="[mk, ml] in [['couple','Both'],['wife', store.customization?.state?.profile?.partnerUserName || 'Partner'],['husband', store.customization?.state?.profile?.primaryUserName || 'Primary']]" :key="mk" class="btn btn-sm" :class="[mk === 'wife' ? 'btn-pink' : mk === 'husband' ? 'btn-cyan' : 'btn-emerald', store.tasteMode === mk ? 'tab-active' : 'tab-idle']" :title="`Rank film Smart Match % for ${ml}`" @click="store.tasteMode = mk">{{ ml }}</button>
        </span>
      </div>

      <div v-if="tmdbHasKey && tmdbMode" class="card accent-sky" style="margin-top:6px;margin-bottom:10px;padding:9px 11px;">
        <div class="btn-row" style="flex-wrap:wrap;gap:6px;margin-bottom:8px;">
          <select class="select" v-model="tmdbMaxCert"><option value="">Any Cert</option><option value="G">≤ G</option><option value="PG">≤ PG</option><option value="PG-13">≤ PG-13</option><option value="R">≤ R</option></select>
          <input type="number" class="input" v-model="tmdbMinVotes" placeholder="Min votes" style="width:92px;" />
          <input type="number" class="input" v-model="tmdbMinRuntime" placeholder="Min min" style="width:82px;" />
          <input type="number" class="input" v-model="tmdbMaxRuntime" placeholder="Max min" style="width:82px;" />
          <input type="text" class="input" v-model="tmdbLang" placeholder="Lang (en,ja,de)" style="width:110px;" />
          <input type="number" class="input" v-model="tmdbYearMin" placeholder="From yr" style="width:84px;" />
          <input type="number" class="input" v-model="tmdbYearMax" placeholder="To yr" style="width:84px;" />
          <select class="select" v-model="tmdbSort" @change="runTmdbDiscover('movie', false)">
            <option value="vote_average.desc">TMDB: Highest Rated</option>
            <option value="vote_average.asc">TMDB: Lowest Rated</option>
            <option value="popularity.desc">TMDB: Most Popular</option>
            <option value="vote_count.desc">TMDB: Most Voted</option>
            <option value="primary_release_date.desc">TMDB: Release Year (Newest ↓)</option>
            <option value="primary_release_date.asc">TMDB: Oldest First (Year ↑)</option>
            <option value="original_title.asc">TMDB: Title (A–Z)</option>
            <option value="original_title.desc">TMDB: Title (Z–A)</option>
          </select>
          <button class="btn btn-sm btn-sky" :disabled="tmdbBusy" @click="runTmdbDiscover('movie', false)">{{ tmdbBusy ? 'Querying...' : `Query TMDB (${tmdbResults.length} / ${tmdbTotal})` }}</button>
        </div>
        <div v-if="tmdbResults.length" class="poster-grid">
          <div v-for="tr in tmdbResults" :key="tr.tmdbId" class="poster-card">
            <div class="poster-wrap">
              <DiscoverFilmPoster :film="tr" />
              <div class="poster-overlay-top"><span v-if="tr.rating > 0" class="score-pill score-imdb">★ {{ tr.rating.toFixed(1) }}</span><span class="badge badge-amber">{{ tr.votes }}</span></div>
            </div>
            <div class="poster-body">
              <div class="poster-title" data-no-i18n>{{ tr.title }} ({{ tr.year }})</div>
              <div class="btn-row">
                <button class="btn btn-sm btn-indigo" style="flex:1;" @click="filmFacetState.query = tr.title; tmdbMode = false; loadDiscoverFilms(false)">Find Links</button>
              </div>
            </div>
          </div>
        </div>
        <div v-if="tmdbResults.length && tmdbHasMore" style="margin-top:10px;display:flex;justify-content:center;">
          <button class="btn btn-sm btn-sky" :disabled="tmdbBusy" @click="runTmdbDiscover('movie', true)">
            {{ tmdbBusy ? 'Loading Next TMDB Page…' : `Load More TMDB Movies (Page ${tmdbPage + 1} • ${tmdbResults.length} / ${tmdbTotal})` }}
          </button>
        </div>
      </div>

      <div v-if="autoHydrating && effectiveSection === 'films'" class="discover-autohydrate-note">
        <BreezeIcon name="sparkles" :size="12" /> Auto-hydrating live IMDb Parents Guide, FSK/MPAA ratings &amp; plot keywords for loaded films…
      </div>

      <div v-if="filmRelaxedNote" style="margin:8px 0;padding:8px 11px;border-radius:8px;background:var(--amber-dim);border:1px solid var(--amber-border);font-size:12px;display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;">
        <span><strong>Auto-Expanded Search:</strong> {{ filmRelaxedNote }}</span>
        <button class="btn btn-sm btn-amber" @click="clearAllFilmDiscoverFilters">Reset All Filters</button>
      </div>

      <div v-if="loadingFilms && !discoveredFilms.length" style="padding:18px;color:var(--text-gold);">Searching 79,500+ films...</div>
      <template v-else-if="refinedFilms.length">
        <div v-if="discViewMode === 'table'" class="table-wrap">
          <table class="data-table">
            <thead>
              <tr>
                <th>Title</th>
                <th>Year</th>
                <th>IMDb</th>
                <th>MC</th>
                <th>Match</th>
                <th>Runtime</th>
                <th>Quality</th>
                <th>Seeds</th>
                <th>Cert / FSK</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="m in refinedFilms" :key="m.imdbId || `${m.title}|${m.year}`" style="cursor:pointer;" @click="openFilmModal(m)" @contextmenu.prevent="openDiscoverFilmQuickMenu($event, m)">
                <td><strong data-no-i18n>{{ m.title }}</strong> <span v-if="m.alreadyOwned" class="badge badge-emerald" style="margin-left:4px;">In Vault</span></td>
                <td>{{ m.year || '–' }}</td>
                <td>{{ m.rating > 0 ? '★ ' + m.rating.toFixed(1) : '–' }}</td>
                <td>{{ m.metacriticScore > 0 ? m.metacriticScore : '–' }}</td>
                <td>{{ matchPctForMode(m) }}%</td>
                <td>{{ m.runtimeMin > 0 ? `${m.runtimeMin}m` : '–' }}</td>
                <td><span class="badge" :class="m.has4K ? 'badge-gold' : 'badge-cyan'">{{ m.has4K ? '4K UHD' : '1080p' }}</span></td>
                <td>{{ m.maxSeeds || 0 }}</td>
                <td>{{ [m.certificate, m.fsk ? `FSK ${m.fsk}` : ''].filter(Boolean).join(' • ') || '–' }}</td>
                <td @click.stop>
                  <div class="btn-row" style="gap:4px;">
                    <button class="btn btn-sm btn-cyan" @click="openFilmModal(m)">Sources</button>
                    <button class="btn btn-sm" :class="isInSavedLibrary('film', m.imdbId || m.title) ? 'btn-emerald' : 'btn-indigo'" @click="toggleSavedLibrary('film', { id: m.imdbId || m.title, title: m.title, year: m.year, coverUrl: m.posterUrl || '', imdbId: m.imdbId || '', rating: m.rating || 0, metacriticScore: m.metacriticScore || 0, genres: m.genres || [], source: 'Discover', sourceUrl: m.trailerUrl || '' })">{{ isInSavedLibrary('film', m.imdbId || m.title) ? '✓' : '+' }}</button>
                  </div>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
        <template v-else>
          <div v-for="grp in groupedFilms" :key="grp.key" style="margin-bottom:14px;">
            <div v-if="grp.label" style="font-size:13px;font-weight:800;color:var(--text-gold);margin:8px 0 8px;">{{ grp.label }}</div>
            <div class="poster-grid discover-poster-grid">
              <div v-for="m in grp.items" :key="m.imdbId || `${m.title}|${m.year}`" class="poster-card" @mouseenter="setAmbientAura(m.posterUrl)" @contextmenu.prevent="openDiscoverFilmQuickMenu($event, m)">
                <div class="poster-wrap" style="cursor:pointer;" @click="openFilmModal(m)">
                  <DiscoverFilmPoster :film="m" />
                  <IosDownloadOverlay :download="getActiveMediaDownload('film', m)" />
                  <div class="poster-overlay-top">
                    <div style="display:flex;gap:4px;align-items:center;">
                      <span v-if="m.rating > 0" class="score-pill score-imdb">★ {{ m.rating.toFixed(1) }}</span>
                      <span v-if="m.metacriticScore > 0" class="mc-badge" :class="mcClass(m.metacriticScore)" @click.stop="m.metacriticUrl && openExternalUrl(m.metacriticUrl)" title="Official Metacritic Metascore">MC {{ m.metacriticScore }}</span>
                    </div>
                    <span
                      v-if="getActiveMediaDownload('film', m)"
                      class="badge badge-emerald"
                      style="cursor:pointer;font-weight:800;"
                      title="Click to open Downloads &amp; Queue"
                      @click.stop="switchTab('tab-downloads')"
                    >{{ formatDownloadingBadge(getActiveMediaDownload('film', m)) }}</span>
                    <span v-else class="badge" :class="m.alreadyOwned ? 'badge-emerald' : ''">{{ m.alreadyOwned ? '✓ In Vault' : 'Unowned' }}</span>
                  </div>
                  <div class="poster-gradient-bottom">
                    <span class="score-pill score-match" :title="(m.matchReasons || []).join(' • ')">{{ matchPctForMode(m) }}% Match</span>
                    <span class="badge" :class="{ 'badge-gold': m.has4K }">{{ m.has4K ? '4K 2160p' : '1080p' }}</span>
                    <span v-if="m.runtimeMin > 0" class="badge badge-cyan">{{ m.runtimeMin }}m</span>
                    <span v-if="m.certificate" class="badge badge-amber">{{ m.certificate }}</span>
                    <span v-if="m.fsk" class="badge badge-copper">FSK {{ m.fsk }}</span>
                  </div>
                </div>
                <div class="poster-body">
                  <div>
                    <div class="poster-title" data-no-i18n>{{ m.title }}<template v-if="m.year"> ({{ m.year }})</template></div>
                    <div class="poster-sub">{{ (m.genres || []).slice(0, 3).join(' • ') }}</div>
                  </div>
                  <div class="btn-row">
                    <button
                      class="btn btn-sm"
                      :class="isInSavedLibrary('film', m.imdbId || m.title) ? 'btn-emerald' : 'btn-indigo'"
                      :title="isInSavedLibrary('film', m.imdbId || m.title) ? 'Saved in Film Library (click to remove)' : 'Add to Film Library without downloading yet'"
                      @click="toggleSavedLibrary('film', { id: m.imdbId || m.title, title: m.title, year: m.year, coverUrl: m.posterUrl || '', imdbId: m.imdbId || '', rating: m.rating || 0, metacriticScore: m.metacriticScore || 0, genres: m.genres || [], source: 'Discover', sourceUrl: m.trailerUrl || '' })"
                    >
                      <BreezeIcon :name="isInSavedLibrary('film', m.imdbId || m.title) ? 'check' : 'plus'" :size="12" />
                    </button>
                    <button class="btn btn-sm btn-cyan" style="flex:1;" @click="openFilmModal(m)"><BreezeIcon name="download" :size="12" /> Sources</button>
                    <button class="btn btn-sm btn-teal" title="Add to Collection / Custom Labels" @click="openCollectionPicker('film', { itemId: m.imdbId || m.title, title: m.title, subtitle: String(m.year || ''), coverUrl: m.posterUrl || '', source: 'film' })"><BreezeIcon name="tag" :size="12" /></button>
                    <button v-if="m.trailerUrl" class="btn btn-sm btn-cyan" @click="streamTrailerMpc(m.trailerUrl)" title="Stream 4K Trailer in MPC-HC64 HDR"><BreezeIcon name="play" :size="12" /> 4K</button>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </template>
      </template>
      <div v-else style="padding:18px;color:var(--text-muted);">
        No loaded films matched your active filters ({{ discoveredFilms.length }} scanned).
        <button v-if="filmHasMore" class="btn btn-sm btn-cyan" style="margin-left:8px;" :disabled="loadingFilms" @click="loadDiscoverFilms(true)">Scan Next Page</button>
      </div>

      <div class="discover-footer-bar">
        <span class="discover-footer-stat">
          Showing <strong>{{ refinedFilms.length }}</strong> matching • <strong>{{ discoveredFilms.length }}</strong> loaded<template v-if="filmTotalCount"> of {{ filmTotalCount.toLocaleString() }}</template>
          <template v-if="sparseAutoPages.films >= MAX_SPARSE_AUTO_PAGES && filmHasMore"> • Auto-fill paused after scanning {{ MAX_SPARSE_AUTO_PAGES }} sparse pages</template>
        </span>
        <div class="btn-row">
          <button
            class="chip teal"
            :class="{ active: infiniteScroll }"
            title="Automatically load more results as you scroll near the bottom"
            @click="infiniteScroll = !infiniteScroll; if (infiniteScroll) sparseAutoPages.films = 0"
          >
            {{ infiniteScroll ? '∞ Auto-Scroll: ON' : '∞ Auto-Scroll: OFF' }}
          </button>
          <button v-if="filmHasMore" class="btn btn-sm btn-cyan" :disabled="loadingFilms" @click="loadDiscoverFilms(true)">
            {{ loadingFilms ? 'Loading Next Page...' : `Load More Films (${discoveredFilms.length}${filmTotalCount ? ' / ' + filmTotalCount.toLocaleString() : ''})` }}
          </button>
          <button v-if="discoveredFilms.length > 40" class="btn btn-sm btn-indigo" @click="scrollToDiscoverTop">
            <BreezeIcon name="arrow-up" :size="12" /> Top
          </button>
        </div>
      </div>
    </div>

    <!-- ==================== TAB 1.5: TV SERIES ==================== -->
    <div v-show="effectiveSection === 'tv'" class="card accent-indigo">
      <div class="card-title">
        <span>Discover TV Series — TVMaze + IMDb Ratings, Tracker &amp; Season Packs</span>
        <div class="btn-row" style="flex-wrap:wrap;">
          <span v-if="tvTotalCount" class="badge badge-indigo">{{ discoveredTv.length }} / {{ tvTotalCount.toLocaleString() }} shows</span>
          <span style="font-size:11.2px;font-weight:700;color:var(--text-muted);">View:</span>
          <button class="btn btn-sm btn-cyan" :class="discViewMode === 'grid' ? 'tab-active' : 'tab-idle'" @click="discViewMode = 'grid'">Poster Grid</button>
          <button class="btn btn-sm btn-cyan" :class="discViewMode === 'table' ? 'tab-active' : 'tab-idle'" @click="discViewMode = 'table'">List / Table</button>
          <select class="select" v-model="discGroupBy" style="padding:3px 7px;font-size:11.5px;" title="Group TV series">
            <option value="none">Group: None</option>
            <option value="decade">Group: Decade</option>
            <option value="genre">Group: Primary Genre</option>
            <option value="status">Group: Air Status</option>
          </select>
          <button class="btn btn-sm btn-pink" @click="surpriseDiscoverPick('tv')" title="Pick a random TV series matching active filters">Surprise Pick</button>
          <button v-if="!embedded" class="btn btn-sm btn-cyan" @click="switchTab('tab-tvseries')">Open TV Library</button>
          <button v-else class="btn btn-sm btn-cyan" @click="refreshActiveSection" title="Refresh catalog"><BreezeIcon name="refresh" :size="12" /> Refresh</button>
          <button
            v-if="tmdbHasKey"
            class="btn btn-sm btn-sky"
            :class="tmdbMode ? 'tab-active' : 'tab-idle'"
            @click="tmdbMode = !tmdbMode; if (tmdbMode) { syncTmdbSortFromFacet('tv'); if (!tmdbResults.length) runTmdbDiscover('tv'); }"
          >
            {{ tmdbMode ? 'TMDB Server: ON' : 'Use TMDB Server' }}
          </button>
        </div>
      </div>

      <!-- ONE Single Unified Search + Sort + Facet + Advisory Bar (Zero Duplication!) -->
      <UniversalFacetBar
        :schema="tvFacetSchema"
        :items="discoveredTv"
        :state="tvFacetState"
        :total-filtered="refinedTv.length"
        :show-hydrate="discoveredTv.length > 0"
        :hydrate-busy="hydrateBusy"
        :external-active-count="tvExternalFilterCount"
        default-sort="rating"
        default-sort-dir="desc"
        @reset="clearAllTvDiscoverFilters"
        @hydrate="hydrateDiscoverPage('tv')"
      />

      <!-- Library-Parity Quick Shelf Chips, Picks & Household Rank-For -->
      <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;align-items:center;">
        <button v-for="[sk, sl] in [['all','All Series'],['untracked','Untracked Only'],['saved','Saved / Watchlist'],['running','Running'],['ended','Ended'],['top_rated','Rating 8.0+'],['classic','Classic Pre-2000']]" :key="sk" class="chip indigo" :class="{ active: tvShelf === sk }" @click="tvShelf = sk">
          {{ sl }}
        </button>
        <span style="color:var(--border);margin:0 2px;">|</span>
        <span style="font-size:11px;color:var(--text-dim);font-weight:700;">Picks:</span>
        <button v-for="t in TV_QUICK_PICKS" :key="t" class="chip" :class="{ active: tvFacetState.query === t }" @click="tvFacetState.query = (tvFacetState.query === t ? '' : t)">
          {{ t }}
        </button>
        <span v-if="store.customization?.state?.profile?.householdMode !== 'solo'" style="display:inline-flex;align-items:center;gap:3px;margin-left:auto;">
          <span style="font-size:11px;color:var(--text-dim);margin-right:3px;">Rank For:</span>
          <button v-for="[mk, ml] in [['couple','Both'],['wife', store.customization?.state?.profile?.partnerUserName || 'Partner'],['husband', store.customization?.state?.profile?.primaryUserName || 'Primary']]" :key="mk" class="btn btn-sm" :class="[mk === 'wife' ? 'btn-pink' : mk === 'husband' ? 'btn-cyan' : 'btn-emerald', store.tasteMode === mk ? 'tab-active' : 'tab-idle']" @click="store.tasteMode = mk">{{ ml }}</button>
        </span>
      </div>

      <div v-if="tmdbHasKey && tmdbMode" class="card accent-sky" style="margin-top:6px;margin-bottom:10px;padding:9px 11px;">
        <div class="btn-row" style="flex-wrap:wrap;gap:6px;margin-bottom:8px;">
          <input type="number" class="input" v-model="tmdbMinVotes" placeholder="Min votes" style="width:92px;" />
          <input type="text" class="input" v-model="tmdbLang" placeholder="Lang (en,ja,de)" style="width:110px;" />
          <input type="number" class="input" v-model="tmdbYearMin" placeholder="From yr" style="width:84px;" />
          <input type="number" class="input" v-model="tmdbYearMax" placeholder="To yr" style="width:84px;" />
          <select class="select" v-model="tmdbSort" @change="runTmdbDiscover('tv', false)">
            <option value="vote_average.desc">TMDB: Highest Rated</option>
            <option value="vote_average.asc">TMDB: Lowest Rated</option>
            <option value="popularity.desc">TMDB: Most Popular</option>
            <option value="vote_count.desc">TMDB: Most Voted</option>
            <option value="first_air_date.desc">TMDB: Release Year (Newest ↓)</option>
            <option value="first_air_date.asc">TMDB: Oldest First (Year ↑)</option>
            <option value="name.asc">TMDB: Title (A–Z)</option>
            <option value="name.desc">TMDB: Title (Z–A)</option>
          </select>
          <button class="btn btn-sm btn-sky" :disabled="tmdbBusy" @click="runTmdbDiscover('tv', false)">{{ tmdbBusy ? 'Querying...' : `Query TMDB TV (${tmdbResults.length} / ${tmdbTotal})` }}</button>
        </div>
        <div v-if="tmdbResults.length" class="poster-grid">
          <div v-for="tr in tmdbResults" :key="tr.tmdbId" class="poster-card">
            <div class="poster-wrap">
              <img v-if="tr.posterUrl" class="poster-img" loading="lazy" :src="tr.posterUrl" :alt="tr.title" />
              <div class="poster-overlay-top"><span class="score-pill score-imdb">★ {{ tr.rating.toFixed(1) }}</span><span class="badge badge-amber">{{ tr.votes }}</span></div>
            </div>
            <div class="poster-body">
              <div class="poster-title">{{ tr.title }} ({{ tr.year }})</div>
              <div class="btn-row">
                <button class="btn btn-sm btn-indigo" style="flex:1;" @click="tvFacetState.query = tr.title; tmdbMode = false; loadDiscoverTv(false, false)">Find on TVMaze</button>
              </div>
            </div>
          </div>
        </div>
        <div v-if="tmdbResults.length && tmdbHasMore" style="margin-top:10px;display:flex;justify-content:center;">
          <button class="btn btn-sm btn-sky" :disabled="tmdbBusy" @click="runTmdbDiscover('tv', true)">
            {{ tmdbBusy ? 'Loading Next TMDB TV Page…' : `Load More TMDB Series (Page ${tmdbPage + 1} • ${tmdbResults.length} / ${tmdbTotal})` }}
          </button>
        </div>
      </div>

      <div v-if="autoHydrating && effectiveSection === 'tv'" class="discover-autohydrate-note">
        <BreezeIcon name="sparkles" :size="12" /> Auto-hydrating live IMDb TV Parents Guide, TV-MA/FSK ratings &amp; keywords for loaded series…
      </div>

      <div v-if="tvRelaxedNote" style="margin:8px 0;padding:8px 11px;border-radius:8px;background:var(--amber-dim);border:1px solid var(--amber-border);font-size:12px;display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;">
        <span><strong>Auto-Expanded Search:</strong> {{ tvRelaxedNote }}</span>
        <button class="btn btn-sm btn-amber" @click="clearAllTvDiscoverFilters">Reset All Filters</button>
      </div>

      <div v-if="loadingTv && !discoveredTv.length" style="padding:18px;color:var(--text-cyan);">Searching 15,000+ TVMaze series...</div>
      <template v-else-if="refinedTv.length">
        <div v-if="discViewMode === 'table'" class="table-wrap">
          <table class="data-table">
            <thead>
              <tr>
                <th>Series</th>
                <th>Year</th>
                <th>Rating</th>
                <th>MC</th>
                <th>Match</th>
                <th>Status</th>
                <th>Network</th>
                <th>Ep Min</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="sh in refinedTv" :key="sh.tvMazeId" style="cursor:pointer;" @click="openTvModal(sh)" @contextmenu.prevent="openDiscoverTvQuickMenu($event, sh)">
                <td><strong>{{ sh.title }}</strong> <span v-if="sh.alreadyTracked" class="badge badge-emerald" style="margin-left:4px;">Tracked</span></td>
                <td>{{ sh.year || '–' }}</td>
                <td>{{ sh.rating > 0 ? `★ ${sh.rating.toFixed(1)}` : '–' }}</td>
                <td>{{ sh.metacriticScore > 0 ? sh.metacriticScore : '–' }}</td>
                <td>{{ matchPctForMode(sh) }}%</td>
                <td>{{ sh.showStatus || '–' }}</td>
                <td>{{ sh.network || '–' }}</td>
                <td>{{ sh.runtimeMin > 0 ? `${sh.runtimeMin}m` : '–' }}</td>
                <td @click.stop>
                  <div class="btn-row" style="gap:4px;">
                    <button class="btn btn-sm btn-cyan" @click="openTvModal(sh)">Seasons</button>
                    <button v-if="!sh.alreadyTracked" class="btn btn-sm btn-emerald" @click="trackTvShow(sh)">+ Track</button>
                  </div>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
        <template v-else>
          <div v-for="grp in groupedTv" :key="grp.key" style="margin-bottom:14px;">
            <div v-if="grp.label" style="font-size:13px;font-weight:800;color:var(--text-indigo);margin:8px 0 8px;">{{ grp.label }}</div>
            <div class="poster-grid discover-poster-grid">
              <div v-for="sh in grp.items" :key="sh.tvMazeId" class="poster-card" @mouseenter="sh.posterUrl && setAmbientAura(sh.posterUrl)" @contextmenu.prevent="openDiscoverTvQuickMenu($event, sh)">
                <div class="poster-wrap" style="cursor:pointer;" @click="openTvModal(sh)">
                  <img v-if="sh.posterUrl" class="poster-img" loading="lazy" :src="sh.posterUrl" :alt="sh.title" />
                  <div v-else class="poster-img" style="display:flex;align-items:center;justify-content:center;background:var(--bg-input);color:var(--text-dim);font-size:12px;font-weight:700;">NO ART</div>
                  <IosDownloadOverlay :download="getActiveMediaDownload('tv', sh)" />
                  <div class="poster-overlay-top">
                    <div style="display:flex;gap:4px;align-items:center;">
                      <span v-if="sh.rating > 0" class="score-pill score-imdb">★ {{ sh.rating.toFixed(1) }}</span>
                      <span v-if="sh.metacriticScore > 0" class="mc-badge" :class="mcClass(sh.metacriticScore)">MC {{ sh.metacriticScore }}</span>
                    </div>
                    <span class="badge" :class="sh.alreadyTracked ? 'badge-emerald' : 'badge-cyan'">{{ sh.alreadyTracked ? '✓ Tracked' : (sh.showStatus || 'Series') }}</span>
                  </div>
                  <div class="poster-gradient-bottom">
                    <span class="score-pill score-match">{{ matchPctForMode(sh) }}% Match</span>
                    <span v-if="sh.year" class="badge badge-gold">{{ sh.year }}</span>
                    <span v-if="sh.network" class="badge badge-purple">{{ sh.network }}</span>
                    <span v-else-if="sh.genres?.[0]" class="badge badge-purple">{{ sh.genres[0] }}</span>
                    <span v-if="sh.certificate" class="badge badge-amber">{{ sh.certificate }}</span>
                    <span v-if="sh.fsk" class="badge badge-copper">FSK {{ sh.fsk }}</span>
                  </div>
                </div>
                <div class="poster-body">
                  <div>
                    <div class="poster-title" :title="sh.title">{{ sh.title }}</div>
                    <div class="poster-sub">{{ (sh.genres || []).slice(0, 3).join(' • ') || 'TV Series' }}</div>
                  </div>
                  <div class="btn-row">
                    <button class="btn btn-sm btn-cyan" style="flex:1;" @click="openTvModal(sh)"><BreezeIcon name="tv" :size="12" /> Seasons</button>
                    <button class="btn btn-sm btn-teal" title="Add to Collection / Custom Labels" @click="openCollectionPicker('tv', { itemId: `tvmaze_${sh.tvMazeId}`, title: sh.title, subtitle: String(sh.year || 'TV'), coverUrl: sh.posterUrl || '', source: 'tv' })"><BreezeIcon name="tag" :size="12" /></button>
                    <button v-if="!sh.alreadyTracked" class="btn btn-sm btn-cyan" @click="trackTvShow(sh)" title="Add to TV Series Tracker">+ Track</button>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </template>
      </template>
      <div v-else style="padding:18px;color:var(--text-muted);">
        No TV series matched your active filters ({{ discoveredTv.length }} scanned).
        <button v-if="tvHasMore" class="btn btn-sm btn-cyan" style="margin-left:8px;" :disabled="loadingTv" @click="loadDiscoverTv(true, false)">Scan Next Page</button>
      </div>

      <div class="discover-footer-bar">
        <span class="discover-footer-stat">
          Showing <strong>{{ refinedTv.length }}</strong> matching • <strong>{{ discoveredTv.length }}</strong> loaded<template v-if="tvTotalCount"> of {{ tvTotalCount.toLocaleString() }}</template>
          <template v-if="sparseAutoPages.tv >= MAX_SPARSE_AUTO_PAGES && tvHasMore"> • Auto-fill paused after scanning {{ MAX_SPARSE_AUTO_PAGES }} sparse pages</template>
        </span>
        <div class="btn-row">
          <button
            class="chip teal"
            :class="{ active: infiniteScroll }"
            title="Automatically load more results as you scroll near the bottom"
            @click="infiniteScroll = !infiniteScroll; if (infiniteScroll) sparseAutoPages.tv = 0"
          >
            {{ infiniteScroll ? '∞ Auto-Scroll: ON' : '∞ Auto-Scroll: OFF' }}
          </button>
          <button v-if="tvHasMore" class="btn btn-sm btn-cyan" :disabled="loadingTv" @click="loadDiscoverTv(true, false)">
            {{ loadingTv ? 'Loading More...' : `Load More Series (${discoveredTv.length}${tvTotalCount ? ' / ' + tvTotalCount.toLocaleString() : ''})` }}
          </button>
          <button v-if="discoveredTv.length > 40" class="btn btn-sm btn-indigo" @click="scrollToDiscoverTop">
            <BreezeIcon name="arrow-up" :size="12" /> Top
          </button>
        </div>
      </div>
    </div>

    <!-- ==================== TAB 2: GAMES ==================== -->
    <div v-show="effectiveSection === 'games'" class="card accent-emerald">
      <div class="card-title">
        <span>Unowned Games — Live 227,000+ Hydra Catalogue + Custom JSON Feeds + Debrid &amp; MonoTorrent</span>
        <div class="btn-row" style="flex-wrap:wrap;">
          <span class="badge badge-emerald">{{ gameResultBadge }}</span>
          <span style="font-size:11.2px;font-weight:700;color:var(--text-muted);">View:</span>
          <button class="btn btn-sm btn-cyan" :class="discViewMode === 'grid' ? 'tab-active' : 'tab-idle'" @click="discViewMode = 'grid'">Poster Grid</button>
          <button class="btn btn-sm btn-cyan" :class="discViewMode === 'table' ? 'tab-active' : 'tab-idle'" @click="discViewMode = 'table'">List / Table</button>
          <select class="select" v-model="discGroupBy" style="padding:3px 7px;font-size:11.5px;" title="Group games like Library">
            <option value="none">Group: None</option>
            <option value="decade">Group: Decade</option>
            <option value="genre">Group: Primary Genre</option>
            <option value="status">Group: Deck / Proton</option>
          </select>
          <button class="btn btn-sm btn-pink" @click="surpriseDiscoverPick('games')" title="Pick a random game matching active filters">Surprise Pick</button>
          <button v-if="embedded" class="btn btn-sm btn-cyan" @click="refreshActiveSection" title="Refresh catalog"><BreezeIcon name="refresh" :size="12" /></button>
          <button class="btn btn-sm btn-cyan" @click="setViewPref('gamesHub', 'savesMode', 'sources'); navigateToFeature({ tab: 'tab-games', subTab: 'saves' })"><BreezeIcon name="sliders" :size="12" /> JSON Sources, Debrid &amp; Saves Studio</button>
          <button v-if="embedded" class="btn btn-sm btn-teal" :class="showEmbeddedOpenArchive ? 'tab-active' : 'tab-idle'" @click="showEmbeddedOpenArchive = !showEmbeddedOpenArchive">
            {{ showEmbeddedOpenArchive ? 'Hide Indie & Co-Op Mods' : 'itch.io Free Indie & Thunderstore Mods' }}
          </button>
        </div>
      </div>
      <div v-if="embedded && showEmbeddedOpenArchive && effectiveSection === 'games'" style="margin:8px 0 12px;">
        <Wave6OpenMediaHubPanel default-tab="indie" default-archive-domain="game" :compact="true" />
      </div>

      <!-- ONE Single Unified Search + Sort + Facet Bar (Zero Duplication!) -->
      <UniversalFacetBar
        :schema="gameFacetSchema"
        :items="gameItems"
        :state="gameFacetState"
        :total-filtered="refinedGames.length"
        :show-hydrate="gameItems.length > 0"
        :hydrate-busy="hydrateBusy"
        :external-active-count="gameExternalFilterCount"
        default-sort="popularity"
        default-sort-dir="desc"
        @reset="clearAllGameDiscoverFilters"
        @hydrate="hydrateDiscoverPage('games')"
      />

      <!-- Library-Parity Quick Shelf Chips & Taste Picks -->
      <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;align-items:center;">
        <button v-for="[sk, sl] in [['all','All 227k+ Games'],['unowned','Unowned Only'],['saved','Saved / Wishlist'],['deck','Deck Verified'],['proton','Proton Platinum / Gold'],['mc_must','Metacritic 85+'],['top_steam','Steam 90%+'],['coop','Co-Op Capable'],['has_ach','Achievements'],['classic','Classic Pre-2005']]" :key="sk" class="chip emerald" :class="{ active: gameShelf === sk }" @click="gameShelf = sk">
          {{ sl }}
        </button>
      </div>
      <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;align-items:center;">
        <span style="font-size:11px;color:var(--text-dim);font-weight:700;">Taste Picks:</span>
        <button v-for="t in GAME_QUICK_PICKS" :key="t" class="chip" :class="{ active: gameFacetState.query === t }" @click="gameFacetState.query = (gameFacetState.query === t ? '' : t)">
          {{ t }}
        </button>
      </div>

      <div v-if="gameCustomJsonMatches.length" class="card accent-indigo" style="margin-bottom:10px;padding:10px 12px;">
        <div style="font-size:12.5px;font-weight:700;margin-bottom:6px;">Offline Custom JSON Feed Matches ({{ gameCustomJsonMatches.length }})</div>
        <div v-for="(cm, ci) in gameCustomJsonMatches.slice(0, 8)" :key="ci" class="setting-row" style="padding:5px 0;">
          <div><span class="badge badge-indigo">{{ cm.sourceName }}</span> <strong style="margin-left:6px;">{{ cm.title }}</strong> <span class="badge badge-gold">{{ cm.fileSize }}</span></div>
          <div class="btn-row">
            <button v-for="(lk, li) in (cm.links || [])" :key="li" class="btn btn-sm btn-emerald" @click="startInAppGameDownload(lk, cm.title)">
              <BreezeIcon name="download" :size="11" /> {{ lk.label }}
            </button>
          </div>
        </div>
      </div>

      <div v-if="gameRelaxedNote" style="margin:8px 0;padding:8px 11px;border-radius:8px;background:var(--amber-dim);border:1px solid var(--amber-border);font-size:12px;display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;">
        <span><strong>Auto-Expanded Search:</strong> {{ gameRelaxedNote }}</span>
        <button class="btn btn-sm btn-amber" @click="clearAllGameDiscoverFilters">Reset All Filters</button>
      </div>

      <div v-if="autoHydrating && effectiveSection === 'games'" class="discover-autohydrate-note">
        <BreezeIcon name="sparkles" :size="12" /> Auto-hydrating ESRB/PEGI/USK age ratings, descriptors &amp; Steam review scores…
      </div>

      <div v-if="gameLoading && !gameItems.length" style="padding:18px;color:var(--text-emerald);">Searching 227,000+ Hydra &amp; Steam titles...</div>
      <template v-else-if="refinedGames.length">
        <div v-if="discViewMode === 'table'" class="table-wrap">
          <table class="data-table">
            <thead>
              <tr>
                <th>Game</th>
                <th>Year</th>
                <th>MC</th>
                <th>Steam %</th>
                <th>Match</th>
                <th>Deck / Proton</th>
                <th>Genres</th>
                <th>Age</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="it in refinedGames" :key="it.objectId" style="cursor:pointer;" @click="openGameSources(it)" @contextmenu.prevent="openDiscoverGameQuickMenu($event, it)">
                <td><strong>{{ it.title }}</strong> <span v-if="it.installedOnSteam" class="badge badge-emerald" style="margin-left:4px;">Installed</span></td>
                <td>{{ it.releaseYear > 0 ? it.releaseYear : '–' }}</td>
                <td>{{ it.metacriticScore > 0 ? it.metacriticScore : '–' }}</td>
                <td>{{ it.scorePct > 0 ? `${it.scorePct}%` : '–' }}</td>
                <td>{{ it.matchPct || 75 }}%</td>
                <td>
                  <span v-if="it.deckStatus === 3" class="badge badge-teal">Deck ✓</span>
                  <span v-else-if="it.deckStatus === 2" class="badge badge-sky">Playable</span>
                  <span v-if="it.protonTier" class="badge badge-indigo" style="margin-left:3px;">{{ it.protonTier }}</span>
                </td>
                <td>{{ (it.genres || []).slice(0, 2).join(', ') || '–' }}</td>
                <td>{{ [it.esrb ? `ESRB ${it.esrb}` : '', it.usk ? `USK ${it.usk}` : ''].filter(Boolean).join(' • ') || '–' }}</td>
                <td @click.stop>
                  <div class="btn-row" style="gap:4px;">
                    <button class="btn btn-sm btn-cyan" @click="openGameSources(it)">Sources</button>
                    <button class="btn btn-sm" :class="isInSavedLibrary('game', String(it.objectId || it.title)) ? 'btn-emerald' : 'btn-indigo'" @click="toggleSavedLibrary('game', { id: String(it.objectId || it.title), title: it.title, coverUrl: it.coverUrl || '', source: 'Hydra / Discover', sourceId: String(it.objectId || ''), genres: it.genres || [], metacriticScore: it.metacriticScore || 0 })">{{ isInSavedLibrary('game', String(it.objectId || it.title)) ? '✓' : '+' }}</button>
                  </div>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
        <template v-else>
          <div v-for="grp in groupedGames" :key="grp.key" style="margin-bottom:14px;">
            <div v-if="grp.label" style="font-size:13px;font-weight:800;color:var(--text-emerald);margin:8px 0 8px;">{{ grp.label }}</div>
            <div class="poster-grid discover-poster-grid">
              <div v-for="it in grp.items" :key="it.objectId" class="poster-card" @mouseenter="setAmbientAura(it.coverUrl)" @contextmenu.prevent="openDiscoverGameQuickMenu($event, it)">
                <div class="poster-wrap" style="cursor:pointer;" @click="openGameSources(it)">
                  <img class="poster-img" loading="lazy" :src="it.coverUrl" :alt="it.title" @error="$event.target.src = it.headerUrl" />
                  <IosDownloadOverlay :download="getActiveMediaDownload('game', it)" />
                  <div class="poster-overlay-top">
                    <span
                      v-if="getActiveMediaDownload('game', it)"
                      class="badge badge-emerald"
                      style="cursor:pointer;font-weight:800;"
                      title="Click to open Downloads &amp; Queue"
                      @click.stop="switchTab('tab-downloads')"
                    >{{ formatDownloadingBadge(getActiveMediaDownload('game', it)) }}</span>
                    <span v-else class="badge" :class="it.installedOnSteam ? 'badge-emerald' : 'badge-cyan'">{{ it.installedOnSteam ? '✓ Installed' : `AppID ${it.objectId}` }}</span>
                    <span v-if="it.metacriticScore > 0" class="mc-badge" :class="mcClass(it.metacriticScore)" @click.stop="it.metacriticUrl && openExternalUrl(it.metacriticUrl)" title="Official Metacritic Metascore">MC {{ it.metacriticScore }}</span>
                  </div>
                  <div class="poster-gradient-bottom">
                    <span class="score-pill score-match">{{ it.matchPct || 75 }}%</span>
                    <span v-if="it.releaseYear > 0" class="badge badge-gold">{{ it.releaseYear }}</span>
                    <span v-if="it.scorePct > 0" class="score-pill score-steam">{{ it.scorePct }}%</span>
                    <span v-if="it.esrb" class="badge badge-amber">ESRB {{ it.esrb }}</span>
                    <span v-if="it.usk" class="badge badge-copper">USK {{ it.usk }}</span>
                    <span v-if="it.deckStatus === 3" class="badge badge-teal">Deck ✓</span>
                    <span v-else-if="it.deckStatus === 2" class="badge badge-sky">Deck ~</span>
                  </div>
                </div>
                <div class="poster-body">
                  <div>
                    <div class="poster-title" :title="it.title">{{ it.title }}</div>
                    <div class="poster-sub">{{ (it.genres || []).slice(0, 2).join(' • ') || (it.installedOnSteam ? 'Already in Steam library' : 'Ready to acquire & auto-tune') }}</div>
                  </div>
                  <div class="btn-row">
                    <button
                      class="btn btn-sm"
                      :class="isInSavedLibrary('game', String(it.objectId || it.title)) ? 'btn-emerald' : 'btn-indigo'"
                      :title="isInSavedLibrary('game', String(it.objectId || it.title)) ? 'Added to Games Library (click to remove)' : 'Add to Games Library without downloading yet (like Hydra)'"
                      @click="toggleSavedLibrary('game', { id: String(it.objectId || it.title), title: it.title, coverUrl: it.coverUrl || '', source: 'Hydra / Discover', sourceId: String(it.objectId || ''), genres: it.genres || [], metacriticScore: it.metacriticScore || 0 })"
                    >
                      <BreezeIcon :name="isInSavedLibrary('game', String(it.objectId || it.title)) ? 'check' : 'plus'" :size="12" />
                    </button>
                    <button class="btn btn-sm btn-cyan" style="flex:1;" @click="openGameSources(it)"><BreezeIcon name="download" :size="12" /> Sources</button>
                    <button class="btn btn-sm btn-teal" title="Add to Collection / Custom Labels" @click="openCollectionPicker('game', { itemId: String(it.objectId || it.title), title: it.title, subtitle: 'Discover / Hydra', coverUrl: it.coverUrl || '', source: 'game' })"><BreezeIcon name="tag" :size="12" /></button>
                    <button class="btn btn-sm btn-purple" title="Check PC, HDR & FPS Readiness" @click="runAskGameCheck(it.title, it.objectId)"><BreezeIcon name="info" :size="13" /> Check</button>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </template>
      </template>
      <div v-else style="padding:18px;color:var(--text-muted);">
        No loaded games matched your active filters ({{ gameItems.length }} scanned).
        <button v-if="gameHasMore" class="btn btn-sm btn-cyan" style="margin-left:8px;" :disabled="gameLoading" @click="loadDiscoverGames(gameServerParams.q, true)">Scan Next Page</button>
      </div>

      <div class="discover-footer-bar">
        <span class="discover-footer-stat">
          Showing <strong>{{ refinedGames.length }}</strong> matching • <strong>{{ gameItems.length }}</strong> loaded<template v-if="gameTotalMatches"> of {{ gameTotalMatches.toLocaleString() }}</template>
          <template v-if="sparseAutoPages.games >= MAX_SPARSE_AUTO_PAGES && gameHasMore"> • Auto-fill paused after scanning {{ MAX_SPARSE_AUTO_PAGES }} sparse pages</template>
        </span>
        <div class="btn-row">
          <button
            class="chip teal"
            :class="{ active: infiniteScroll }"
            title="Automatically load more results as you scroll near the bottom"
            @click="infiniteScroll = !infiniteScroll; if (infiniteScroll) sparseAutoPages.games = 0"
          >
            {{ infiniteScroll ? '∞ Auto-Scroll: ON' : '∞ Auto-Scroll: OFF' }}
          </button>
          <button v-if="gameHasMore" class="btn btn-sm btn-cyan" :disabled="gameLoading" @click="loadDiscoverGames(gameServerParams.q, true)">
            {{ gameLoading ? 'Loading Next Page...' : `Load More Games (${gameItems.length}${gameTotalMatches ? ' / ' + gameTotalMatches.toLocaleString() : ''})` }}
          </button>
          <button v-if="gameItems.length > 24" class="btn btn-sm btn-indigo" @click="scrollToDiscoverTop">
            <BreezeIcon name="arrow-up" :size="12" /> Top
          </button>
        </div>
      </div>
    </div>

    <!-- ==================== TAB 3: MUSIC & OSTs ==================== -->
    <div v-show="effectiveSection === 'music'" class="card accent-indigo">
      <div class="card-title">
        <span>Universal Album Discovery — Stream Online, Download (Any Quality) &amp; Custom Albums</span>
        <div class="btn-row" style="flex-wrap:wrap;">
          <span class="badge badge-indigo">{{ musicAlbumItems.length }} / {{ musicAlbumTotal }} ({{ musicAlbumSource }})</span>
          <span style="font-size:11.2px;font-weight:700;color:var(--text-muted);">View:</span>
          <button class="btn btn-sm btn-cyan" :class="discViewMode === 'grid' ? 'tab-active' : 'tab-idle'" @click="discViewMode = 'grid'">Album Grid</button>
          <button class="btn btn-sm btn-cyan" :class="discViewMode === 'table' ? 'tab-active' : 'tab-idle'" @click="discViewMode = 'table'">List / Table</button>
          <select class="select" v-model="discGroupBy" style="padding:3px 7px;font-size:11.5px;" title="Group albums">
            <option value="none">Group: None</option>
            <option value="decade">Group: Decade</option>
            <option value="genre">Group: Genre</option>
            <option value="status">Group: Release Type</option>
          </select>
          <select v-model="musicDlQuality" class="select" style="padding:3px 6px;font-size:11.2px;" title="Output format &amp; estimated size for Downloads">
            <option v-for="q in QUALITY_TIERS" :key="q.id" :value="q.id">{{ q.short }} (~{{ q.avgSongMb }} MB/song)</option>
          </select>
          <button class="btn btn-sm btn-pink" @click="surpriseDiscoverPick('music')" title="Pick a random album matching active filters">Surprise Pick</button>
          <button v-if="embedded" class="btn btn-sm btn-cyan" @click="refreshActiveSection" title="Refresh catalog"><BreezeIcon name="refresh" :size="12" /></button>
          <button v-else class="btn btn-sm btn-cyan" @click="switchTab('tab-music')">Open Music &amp; Downloads Hub</button>
        </div>
      </div>

      <!-- ONE Single Unified Search + Sort + Facet Bar (Zero Duplication!) -->
      <UniversalFacetBar
        :schema="musicFacetSchema"
        :items="musicAlbumItems"
        :state="musicFacetState"
        :total-filtered="refinedMusic.length"
        :show-hydrate="musicAlbumItems.length > 0"
        :hydrate-busy="hydrateBusy"
        :external-active-count="musicExternalFilterCount"
        default-sort="popularity"
        default-sort-dir="desc"
        @reset="clearAllMusicDiscoverFilters"
        @hydrate="hydrateDiscoverPage('music')"
      />

      <!-- Library-Parity Quick Shelf Chips & Composer/Artist Taste Picks -->
      <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;align-items:center;">
        <button v-for="[sk, sl] in [['all','All Albums'],['unowned','New / Unowned'],['saved','Saved in Library'],['ost','Soundtracks / OST'],['lp','Album / LP Only'],['ep_single','Singles & EPs'],['clean','Clean Only'],['classic','Classic Pre-1990']]" :key="sk" class="chip indigo" :class="{ active: musicShelf === sk }" @click="musicShelf = sk">
          {{ sl }}
        </button>
      </div>
      <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;align-items:center;">
        <span style="font-size:11px;color:var(--text-dim);font-weight:700;">Taste Picks:</span>
        <button v-for="c in musicQuickChips" :key="c" class="chip indigo" :class="{ active: musicFacetState.query === c }" @click="musicFacetState.query = (musicFacetState.query === c ? '' : c)">
          {{ c }}
        </button>
      </div>

      <details v-if="musicRecs.length" style="margin-bottom:10px;border:1px solid var(--border);border-radius:8px;padding:8px 12px;background:var(--surface-row);">
        <summary style="cursor:pointer;font-size:12.2px;font-weight:700;color:var(--text-purple);">Curated Taste-Pillar Starter Picks ({{ musicRecs.length }})</summary>
        <div class="grid-2" style="margin-top:10px;margin-bottom:0;">
          <div v-for="(m, i) in musicRecs" :key="i" class="card" style="padding:11px 13px;display:flex;flex-direction:column;justify-content:space-between;gap:8px;">
            <div>
              <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;margin-bottom:3px;">
                <strong style="font-size:12.8px;color:var(--text-main);">{{ m.title }}</strong>
                <span class="score-pill score-match" :title="(m.matchReasons || []).join(' • ')">{{ matchPctForMode(m) }}%</span>
              </div>
              <div style="font-size:11.5px;color:var(--text-purple);margin-bottom:3px;">{{ m.artist }} • {{ m.pillar }}</div>
              <div style="font-size:11.2px;color:var(--text-muted);">{{ m.why }}</div>
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-purple" @click="openQobuz(m.qobuzUri)"><BreezeIcon name="music" :size="12" /> Qobuz</button>
              <button class="btn btn-sm btn-gold" @click="openExternalUrl('https://www.youtube.com/results?search_query=' + encodeURIComponent(m.ytQuery))"><BreezeIcon name="play" :size="12" /> Sample</button>
            </div>
          </div>
        </div>
      </details>

      <div v-if="autoHydrating && effectiveSection === 'music'" class="discover-autohydrate-note">
        <BreezeIcon name="sparkles" :size="12" /> Auto-hydrating album release years &amp; genres…
      </div>

      <div v-if="musicAlbumLoading && !musicAlbumItems.length" style="padding:18px;color:var(--text-purple);">Searching Deezer + iTunes live album catalog...</div>
      <template v-else-if="refinedMusic.length">
        <div v-if="discViewMode === 'table'" class="table-wrap">
          <table class="data-table">
            <thead>
              <tr>
                <th>Album</th>
                <th>Artist</th>
                <th>Year</th>
                <th>Genre</th>
                <th>Tracks</th>
                <th>Type</th>
                <th>Source</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="al in refinedMusic" :key="`${al.source}_${al.id}`" style="cursor:pointer;" @click="openAlbumTracks(al)" @contextmenu.prevent="openDiscoverMusicQuickMenu($event, al)">
                <td><strong>{{ al.title }}</strong> <span v-if="al.explicit === 'explicit'" class="badge badge-amber" style="margin-left:4px;">E</span></td>
                <td>{{ al.artist }}</td>
                <td>{{ al.releaseYear > 0 ? al.releaseYear : '–' }}</td>
                <td>{{ al.genre || '–' }}</td>
                <td>{{ al.trackCount || '–' }}</td>
                <td>{{ al.recordType || 'album' }}</td>
                <td>{{ al.source }}</td>
                <td @click.stop>
                  <div class="btn-row" style="gap:4px;">
                    <button class="btn btn-sm btn-emerald" @click="openAlbumTracks(al)">Tracks</button>
                    <button class="btn btn-sm btn-indigo" @click="downloadUniversalAlbum(al)">DL</button>
                  </div>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
        <template v-else>
          <div v-for="grp in groupedMusic" :key="grp.key" style="margin-bottom:14px;">
            <div v-if="grp.label" style="font-size:13px;font-weight:800;color:var(--text-purple);margin:8px 0 8px;">{{ grp.label }}</div>
            <div class="poster-grid discover-poster-grid">
              <div v-for="al in grp.items" :key="`${al.source}_${al.id}`" class="poster-card" @mouseenter="al.coverUrl && setAmbientAura(al.coverUrl)" @contextmenu.prevent="openDiscoverMusicQuickMenu($event, al)">
                <div class="poster-wrap square" style="cursor:pointer;" @click="openAlbumTracks(al)">
                  <img v-if="al.coverUrl" class="poster-img" loading="lazy" :src="al.coverUrl" :alt="al.title" />
                  <div v-else class="poster-img" style="display:flex;align-items:center;justify-content:center;background:var(--bg-input);color:var(--text-dim);font-size:12px;font-weight:700;">NO ART</div>
                  <IosDownloadOverlay :download="getActiveMediaDownload('music', al)" />
                  <div class="poster-overlay-top">
                    <span class="badge badge-purple">{{ al.trackCount || '?' }} tracks</span>
                    <span v-if="al.explicit === 'explicit'" class="badge badge-amber">E</span>
                    <span v-if="al.releaseYear" class="badge badge-gold">{{ al.releaseYear }}</span>
                  </div>
                  <div class="poster-gradient-bottom">
                    <span class="score-pill score-match">{{ al.matchPct || 78 }}%</span>
                    <span class="badge badge-indigo">{{ al.source }}</span>
                    <span v-if="al.genre" class="badge badge-purple">{{ al.genre }}</span>
                    <span v-else-if="al.recordType" class="badge badge-indigo">{{ al.recordType }}</span>
                  </div>
                </div>
                <div class="poster-body">
                  <div>
                    <div class="poster-title" :title="al.title">{{ al.title }}</div>
                    <div class="poster-sub">{{ al.artist }}</div>
                  </div>
                  <div class="btn-row">
                    <button
                      class="btn btn-sm"
                      :class="isInSavedLibrary('music', `dz_alb_${al.id}`) ? 'btn-emerald' : 'btn-indigo'"
                      :title="isInSavedLibrary('music', `dz_alb_${al.id}`) ? 'Saved in Music Library (click to remove)' : 'Add album to Music Library without downloading yet'"
                      @click="toggleSavedLibrary('music', { id: `dz_alb_${al.id}`, title: al.title, subtitle: al.artist || '', coverUrl: al.coverUrl || '', source: al.source || 'Deezer', sourceId: String(al.id), sourceUrl: `${al.artist} ${al.title}`, trackCount: al.trackCount || 0, isAlbum: true })"
                    >
                      <BreezeIcon :name="isInSavedLibrary('music', `dz_alb_${al.id}`) ? 'check' : 'plus'" :size="12" />
                    </button>
                    <button class="btn btn-sm btn-emerald" style="flex:1;" @click="openAlbumTracks(al)"><BreezeIcon name="play" :size="12" /> Tracks</button>
                    <button class="btn btn-sm btn-indigo" @click="downloadUniversalAlbum(al)" :title="`Download full album (${musicDlQuality.toUpperCase().replace('_',' ')})`"><BreezeIcon name="download" :size="12" /></button>
                    <button class="btn btn-sm btn-teal" title="Add to Custom Album / Labels" @click="openCollectionPicker('music', { itemId: `dz_alb_${al.id}`, title: al.title, subtitle: al.artist, coverUrl: al.coverUrl || '', source: 'online', queryOrPath: `${al.artist} ${al.title}` })"><BreezeIcon name="tag" :size="12" /></button>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </template>
      </template>
      <div v-else style="padding:18px;color:var(--text-muted);">
        No loaded albums matched your active filters ({{ musicAlbumItems.length }} scanned).
        <button v-if="musicAlbumHasMore" class="btn btn-sm btn-cyan" style="margin-left:8px;" :disabled="musicAlbumLoading" @click="searchLiveMusic(musicServerParams.q, true)">Scan Next Page</button>
      </div>

      <div class="discover-footer-bar">
        <span class="discover-footer-stat">
          Showing <strong>{{ refinedMusic.length }}</strong> matching • <strong>{{ musicAlbumItems.length }}</strong> loaded<template v-if="musicAlbumTotal"> of {{ musicAlbumTotal.toLocaleString() }}</template>
          <template v-if="sparseAutoPages.music >= MAX_SPARSE_AUTO_PAGES && musicAlbumHasMore"> • Auto-fill paused after scanning {{ MAX_SPARSE_AUTO_PAGES }} sparse pages</template>
        </span>
        <div class="btn-row">
          <button
            class="chip teal"
            :class="{ active: infiniteScroll }"
            title="Automatically load more results as you scroll near the bottom"
            @click="infiniteScroll = !infiniteScroll; if (infiniteScroll) sparseAutoPages.music = 0"
          >
            {{ infiniteScroll ? '∞ Auto-Scroll: ON' : '∞ Auto-Scroll: OFF' }}
          </button>
          <button v-if="musicAlbumHasMore" class="btn btn-sm btn-cyan" :disabled="musicAlbumLoading" @click="searchLiveMusic(musicServerParams.q, true)">
            {{ musicAlbumLoading ? 'Loading More Albums...' : `Load More Albums (${musicAlbumItems.length}${musicAlbumTotal ? ' / ' + musicAlbumTotal.toLocaleString() : ''})` }}
          </button>
          <button v-if="musicAlbumItems.length > 24" class="btn btn-sm btn-indigo" @click="scrollToDiscoverTop">
            <BreezeIcon name="arrow-up" :size="12" /> Top
          </button>
        </div>
      </div>
    </div>

    <!-- ==================== TAB 5: OPEN ARCHIVE, INDIE GAMES, MODS & FLAC RADIO ==================== -->
    <div v-if="effectiveSection === 'open'">
      <Wave6OpenMediaHubPanel default-tab="archive" />
    </div>

    <!-- Shared IntersectionObserver Sentinel for Hybrid Infinite Scroll -->
    <div ref="scrollSentinelRef" class="discover-scroll-sentinel" aria-hidden="true"></div>

    <!-- Discovered Film Download Modal -->
    <div v-if="selectedFilm" class="modal-backdrop" @click.self="selectedFilm = null">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
          <h3 style="font-size:17px;font-weight:800;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <span data-no-i18n>{{ selectedFilm.title }}<template v-if="selectedFilm.year"> ({{ selectedFilm.year }})</template></span>
            <span v-if="selectedFilm.rating > 0" class="score-pill score-imdb">★ {{ selectedFilm.rating.toFixed(1) }}</span>
            <span v-if="selectedFilm.metacriticScore > 0" class="mc-badge" :class="mcClass(selectedFilm.metacriticScore)">MC {{ selectedFilm.metacriticScore }}</span>
            <span class="score-pill score-match">{{ matchPctForMode(selectedFilm) }}% Match</span>
          </h3>
          <button class="btn btn-sm btn-rose" @click="selectedFilm = null" title="Close"><BreezeIcon name="x" :size="14" /></button>
        </div>
        <div style="display:flex;gap:18px;align-items:flex-start;flex-wrap:wrap;margin-bottom:14px;">
          <DiscoverFilmPoster :film="selectedFilm" style="width:150px;aspect-ratio:2/3;object-fit:cover;border-radius:10px;border:1px solid var(--gold);" />
          <div style="flex:1;min-width:250px;">
            <p style="font-size:13px;line-height:1.55;margin-bottom:10px;">{{ selectedFilm.plot || 'No plot summary.' }}</p>
            <ParentsGuidePanel
              domain="film"
              :item-id="selectedFilm.imdbId || ''"
              :imdb-id="selectedFilm.imdbId || ''"
              :certificate="selectedFilm.certificate || ''"
              :fsk="selectedFilm.fsk || ''"
              :bbfc="selectedFilm.bbfc || ''"
              :rating-reason="selectedFilm.ratingReason || ''"
              :parents-guide="selectedFilm.parentsGuide || {}"
              :countries="selectedFilm.countries || []"
              :languages="selectedFilm.languages || []"
              :studios="selectedFilm.studios || []"
              :keywords="selectedFilm.keywords || []"
              @updated="p => { selectedFilm = { ...selectedFilm, ...p }; discoveredFilms = discoveredFilms.map(x => x.imdbId === selectedFilm.imdbId ? { ...x, ...p } : x); }"
            />
            <div class="explain-box" style="margin-bottom:12px;">
              <strong class="rec">Why Our White-Box Engine Picked This:</strong><br />
              {{ (selectedFilm.matchReasons || []).join(' • ') }}
            </div>
            <div class="btn-row">
              <button v-if="selectedFilm.trailerUrl" class="btn btn-sm btn-cyan" @click="streamTrailerMpc(selectedFilm.trailerUrl)"><BreezeIcon name="play" :size="12" /> Stream 4K HDR Trailer in MPC-HC64</button>
              <button v-if="selectedFilm.imdbUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(selectedFilm.imdbUrl)"><BreezeIcon name="globe" :size="12" /> Open IMDb Page</button>
              <button v-if="selectedFilm.metacriticUrl && selectedFilm.metacriticScore > 0" class="btn btn-sm btn-emerald" @click="openExternalUrl(selectedFilm.metacriticUrl)">Metacritic ({{ selectedFilm.metacriticScore }})</button>
              <button class="btn btn-sm btn-indigo" :disabled="discAltCutsLoading" @click="checkDiscoverAltCuts">
                {{ discAltCutsLoading ? 'Checking...' : 'Check Alternate Cuts' }}
              </button>
              <button class="btn btn-sm btn-gold" @click="searchRemux"><BreezeIcon name="search" :size="12" /> Find 4K Remux / Atmos</button>
            </div>
          </div>
        </div>
        <div v-if="discAltCutsData" class="card accent-indigo" style="margin-bottom:10px;padding:9px 11px;font-size:12px;">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:6px;">
            <strong>Official Cuts &amp; Editions</strong>
            <div class="btn-row" style="gap:4px;flex-wrap:wrap;">
              <button v-if="discAltCutsData.wikiUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(discAltCutsData.wikiUrl)">Wikipedia</button>
              <button v-if="discAltCutsData.links?.imdbAlternateUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(discAltCutsData.links.imdbAlternateUrl)">IMDb Alt Versions</button>
              <button v-if="discAltCutsData.links?.blurayComUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(discAltCutsData.links.blurayComUrl)">Blu-ray.com</button>
              <button v-if="discAltCutsData.links?.justWatchUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(discAltCutsData.links.justWatchUrl)">JustWatch</button>
            </div>
          </div>
          <div v-if="discAltCutsData.mentionedCuts?.length" style="display:flex;gap:5px;flex-wrap:wrap;margin-bottom:5px;">
            <span v-for="c in discAltCutsData.mentionedCuts" :key="c" class="badge badge-indigo">{{ c }}</span>
            <span v-for="rt in (discAltCutsData.runtimesMin || [])" :key="rt" class="badge badge-gold">{{ rt }} min</span>
          </div>
          <div v-if="discAltCutsData.snippets?.length" style="color:var(--text-muted);line-height:1.45;display:flex;flex-direction:column;gap:3px;">
            <div v-for="(sn, idx) in discAltCutsData.snippets" :key="idx">• {{ sn }}</div>
          </div>
          <div v-else style="color:var(--text-muted);">No alternate cut mentions found in Wikipedia — check IMDb Alt Versions or Blu-ray.com above.</div>
        </div>
        <div v-if="modalNotice.text" class="explain-box" style="margin-bottom:10px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;" :style="{ borderColor: modalNotice.isErr ? 'rgba(218,68,83,0.45)' : 'rgba(39,174,96,0.45)', color: modalNotice.isErr ? 'var(--text-rose)' : 'var(--text-emerald)' }">
          <span>{{ modalNotice.text }}</span>
          <button v-if="modalNotice.missingKind" class="btn btn-sm btn-cyan" @click="selectedFilm = null; switchTab('tab-system')">Open Companion Setup</button>
        </div>
        <div class="card">
          <div class="card-title" style="flex-wrap:wrap;gap:8px;">
            <span>Choose Film Quality ({{ filteredFilmModalTorrents.length }} Listed<template v-if="filteredFilmModalRemuxes.length"> + {{ filteredFilmModalRemuxes.length }} Remux/Extra</template>)</span>
            <div class="btn-row" style="gap:4px;flex-wrap:wrap;">
              <button class="chip" :class="{ active: filmModalQualityFilter === 'all' }" @click="filmModalQualityFilter = 'all'">All Qualities</button>
              <button class="chip gold" :class="{ active: filmModalQualityFilter === '2160p' }" @click="filmModalQualityFilter = '2160p'">4K / 2160p / Remux</button>
              <button class="chip emerald" :class="{ active: filmModalQualityFilter === '1080p' }" @click="filmModalQualityFilter = '1080p'">1080p Full HD</button>
              <button class="chip teal" :class="{ active: filmModalQualityFilter === '720p' }" @click="filmModalQualityFilter = '720p'">720p / Compact</button>
            </div>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;gap:6px;">
            <template v-for="(t, i) in filteredFilmModalTorrents" :key="i">
              <button class="btn btn-sm" :class="t.quality === '2160p' ? 'btn-gold' : 'btn-emerald'" @click="openMagnet(t.magnet)">
                <BreezeIcon name="download" :size="12" /> {{ formatFilmLinkLabel(t) }}
              </button>
              <button class="btn btn-sm btn-cyan" @click="copyText(t.magnet)" title="Copy magnet link"><BreezeIcon name="copy" :size="12" /> Copy</button>
            </template>
          </div>
          <div v-if="!remuxLoading && !remuxError && !remuxList.length" style="margin-top:8px;font-size:11.5px;color:var(--text-muted);">
            Click <strong>Find 4K Remux / Atmos</strong> above to search additional entries.
          </div>
          <div v-if="remuxLoading" style="margin-top:10px;color:var(--text-gold);font-size:12px;">Searching 4K Remux / archive releases...</div>
          <div v-else-if="remuxError" style="margin-top:10px;color:var(--text-rose);font-size:12px;">{{ remuxError }}</div>
          <div v-else-if="filteredFilmModalRemuxes.length" style="margin-top:10px;max-height:240px;overflow-y:auto;">
            <div v-for="(x, i) in filteredFilmModalRemuxes" :key="i" class="setting-row" style="padding:5px 0;gap:8px;">
              <span style="font-size:12px;min-width:0;flex:1;">{{ x.name }} <span class="badge badge-gold">{{ x.sizeGb }} GB</span> <span class="badge badge-emerald">{{ x.seeds }} seeds</span></span>
              <div class="btn-row" style="gap:4px;flex-shrink:0;">
                <button class="btn btn-sm btn-cyan" @click="openMagnet(x.magnet)"><BreezeIcon name="download" :size="11" /> Open</button>
                <button class="btn btn-sm btn-cyan" @click="copyText(x.magnet)" title="Copy magnet link"><BreezeIcon name="copy" :size="11" /></button>
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- Discovered Game Release Sources Modal -->
    <div v-if="gameSourcesModal" class="modal-backdrop" @click.self="gameSourcesModal = null">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
          <h3 style="font-size:16.5px;font-weight:800;">Download &amp; Install Hub — {{ gameSourcesModal.item.title }}</h3>
          <button class="btn btn-sm btn-rose" @click="gameSourcesModal = null" title="Close"><BreezeIcon name="x" :size="14" /></button>
        </div>
        <div v-if="gameSourcesModal.loading" style="padding:18px;color:var(--text-emerald);">Querying all 24 Hydra sources...</div>
        <template v-else>
          <div class="btn-row" style="margin-bottom:12px;">
            <button class="btn btn-sm btn-purple" @click="runAskGameCheck(gameSourcesModal.item.title, gameSourcesModal.item.objectId)"><BreezeIcon name="info" :size="12" /> Check HDR / FPS / Co-Op Readiness</button>
            <button class="btn btn-sm btn-cyan" @click="hydraAct('steamUri', { cmd: 'store', appId: gameSourcesModal.item.objectId })"><BreezeIcon name="globe" :size="12" /> Steam Store</button>
            <button class="btn btn-sm btn-indigo" @click="openExternalUrl('https://www.gog.com/en/games?query=' + encodeURIComponent(gameSourcesModal.item.title))">GOG</button>
            <button class="btn btn-sm btn-indigo" @click="openExternalUrl('https://store.epicgames.com/en-US/browse?q=' + encodeURIComponent(gameSourcesModal.item.title))">Epic</button>
            <button v-if="gameSourcesModal.item.metacriticUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(gameSourcesModal.item.metacriticUrl)">Metacritic ({{ gameSourcesModal.item.metacriticScore }})</button>
            <button class="btn btn-sm btn-emerald" :disabled="gameModalEnrichBusy" @click="refreshDiscoverGameMetadata">
              {{ gameModalEnrichBusy ? 'Loading...' : '↻ Ratings, Tags & PCGW' }}
            </button>
          </div>
          <div v-if="gameSourcesModal.item.esrb || gameSourcesModal.item.pegi || gameSourcesModal.item.usk || gameSourcesModal.item.pcgwEngine || (gameSourcesModal.item.tags || []).length" class="card accent-sky" style="margin-bottom:10px;padding:8px 11px;display:flex;flex-direction:column;gap:5px;">
            <div style="display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
              <span v-if="gameSourcesModal.item.scorePct > 0" class="score-pill score-steam">{{ gameSourcesModal.item.scorePct }}% ({{ (gameSourcesModal.item.voteCount || 0).toLocaleString() }})</span>
              <span v-if="gameSourcesModal.item.esrb" class="badge badge-amber">ESRB {{ gameSourcesModal.item.esrb }}</span>
              <span v-if="gameSourcesModal.item.pegi" class="badge badge-amber">PEGI {{ gameSourcesModal.item.pegi }}</span>
              <span v-if="gameSourcesModal.item.usk" class="badge badge-copper">USK {{ gameSourcesModal.item.usk }}</span>
              <span v-if="gameSourcesModal.item.deckStatus === 3" class="badge badge-teal">Deck Verified</span>
              <span v-else-if="gameSourcesModal.item.deckStatus === 2" class="badge badge-sky">Deck Playable</span>
              <span v-if="gameSourcesModal.item.pcgwEngine && gameSourcesModal.item.pcgwEngine !== 'Unknown'" class="badge badge-copper">{{ gameSourcesModal.item.pcgwEngine }}</span>
              <span v-if="gameSourcesModal.item.pcgwHdr && /true|native|yes/i.test(gameSourcesModal.item.pcgwHdr)" class="badge badge-gold">PCGW HDR</span>
              <span v-if="gameSourcesModal.item.pcgwUltrawide && /true|native|yes/i.test(gameSourcesModal.item.pcgwUltrawide)" class="badge badge-sky">Ultrawide</span>
            </div>
            <div v-if="(gameSourcesModal.item.esrbDescriptors || []).length" style="font-size:11px;color:var(--text-amber);">
              <strong>Descriptors:</strong> {{ gameSourcesModal.item.esrbDescriptors.slice(0, 8).join(' • ') }}
            </div>
            <div v-if="(gameSourcesModal.item.tags || []).length" style="display:flex;gap:4px;flex-wrap:wrap;">
              <span v-for="tg in gameSourcesModal.item.tags.slice(0, 12)" :key="tg" class="badge badge-violet" style="font-size:10px;">{{ tg }}</span>
            </div>
          </div>
          <div v-if="modalNotice.text" class="explain-box" style="margin-bottom:10px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;" :style="{ borderColor: modalNotice.isErr ? 'rgba(218,68,83,0.45)' : 'rgba(39,174,96,0.45)', color: modalNotice.isErr ? 'var(--text-rose)' : 'var(--text-emerald)' }">
            <span>{{ modalNotice.text }}</span>
            <button v-if="modalNotice.missingKind" class="btn btn-sm btn-cyan" @click="gameSourcesModal = null; switchTab('tab-system')">Open Companion Setup</button>
          </div>
          <div v-if="gameSourcesModal.inspect" class="card accent-emerald" style="margin-bottom:10px;padding:10px 12px;">
            <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:6px;">
              <div>
                <strong>Pre-Download Store &amp; Rig Compatibility Inspector</strong>
                <span v-if="gameSourcesModal.inspect.releaseDate" class="badge badge-indigo" style="margin-left:6px;">{{ gameSourcesModal.inspect.releaseDate }}</span>
                <span v-if="gameSourcesModal.inspect.developers?.length" class="badge badge-sky" style="margin-left:5px;">{{ gameSourcesModal.inspect.developers[0] }}</span>
              </div>
              <span v-if="gameSourcesModal.inspect.rigCheck" class="badge" :class="gameSourcesModal.inspect.rigCheck.diskOk && gameSourcesModal.inspect.rigCheck.ramOk ? 'badge-emerald' : 'badge-amber'">
                {{ gameSourcesModal.inspect.rigCheck.verdict }} • Vault Free: {{ gameSourcesModal.inspect.rigCheck.freeVaultGb }} GB
              </span>
            </div>
            <div v-if="gameSourcesModal.inspect.shortDescription" style="font-size:12px;color:var(--text-muted);margin-bottom:8px;">
              {{ gameSourcesModal.inspect.shortDescription }}
            </div>
            <div v-if="gameSourcesModal.inspect.screenshots?.length" style="display:flex;gap:6px;overflow-x:auto;padding-bottom:4px;margin-bottom:8px;">
              <img
                v-for="(sc, si) in gameSourcesModal.inspect.screenshots.slice(0, 6)"
                :key="si"
                :src="sc.thumb"
                style="height:78px;border-radius:var(--radius-sm);border:1px solid var(--border);cursor:pointer;flex-shrink:0;"
                @click="openExternalUrl(sc.full)"
              />
            </div>
            <details v-if="gameSourcesModal.inspect.minimumRequirements || gameSourcesModal.inspect.recommendedRequirements" style="font-size:11.5px;">
              <summary style="cursor:pointer;color:var(--text-cyan);font-weight:700;">View PC Minimum &amp; Recommended Requirements + Trailer</summary>
              <div class="grid-2" style="gap:10px;margin-top:6px;">
                <pre style="white-space:pre-wrap;font-size:11px;color:var(--text-muted);background:var(--surface-row);padding:8px;border-radius:var(--radius-sm);">{{ gameSourcesModal.inspect.minimumRequirements || 'Minimum specs N/A' }}</pre>
                <pre style="white-space:pre-wrap;font-size:11px;color:var(--text-muted);background:var(--surface-row);padding:8px;border-radius:var(--radius-sm);">{{ gameSourcesModal.inspect.recommendedRequirements || 'Recommended specs N/A' }}</pre>
              </div>
              <video v-if="gameSourcesModal.inspect.trailerUrl" :src="gameSourcesModal.inspect.trailerUrl" controls preload="none" style="width:100%;max-height:240px;margin-top:8px;border-radius:var(--radius-sm);"></video>
            </details>
          </div>
          <div v-if="gameSourcesModal.error" style="color:var(--text-rose);font-size:12.5px;margin-bottom:10px;">{{ gameSourcesModal.error }}</div>
          <div v-if="gameSourcesModal.options?.length" class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;justify-content:space-between;">
            <div class="btn-row" style="gap:4px;flex-wrap:wrap;">
              <span style="font-size:11.5px;color:var(--text-dim);font-weight:700;">Edition / Size:</span>
              <button class="chip" :class="{ active: gameModalSizeFilter === 'all' }" @click="gameModalSizeFilter = 'all'">All ({{ gameSourcesModal.options.length }})</button>
              <button class="chip teal" :class="{ active: gameModalSizeFilter === 'compact' }" @click="gameModalSizeFilter = 'compact'">Compact (&lt;10 GB)</button>
              <button class="chip emerald" :class="{ active: gameModalSizeFilter === 'standard' }" @click="gameModalSizeFilter = 'standard'">Standard (10–40 GB)</button>
              <button class="chip gold" :class="{ active: gameModalSizeFilter === 'full' }" @click="gameModalSizeFilter = 'full'">Full / Ultra (40+ GB)</button>
            </div>
            <select class="select" style="max-width:170px;font-size:11.5px;padding:3px 7px;" v-model="gameModalSort">
              <option value="default">Sort: Source Priority</option>
              <option value="smallest">Sort: Smallest Size First</option>
              <option value="largest">Sort: Largest / Full First</option>
            </select>
          </div>
          <div style="max-height:50vh;overflow-y:auto;">
            <div v-for="(o, idx) in filteredGameModalOptions" :key="idx" class="card" style="margin-bottom:9px;padding:11px 14px;">
              <div style="display:flex;justify-content:space-between;margin-bottom:7px;flex-wrap:wrap;gap:6px;">
                <div>
                  <span class="badge" :class="o.isCustomJson ? 'badge-indigo' : 'badge-emerald'" style="margin-right:6px;">{{ o.sourceName }}</span>
                  <strong>{{ o.title }}</strong>
                </div>
                <div><span class="badge badge-gold">{{ o.fileSize }}</span> <span v-if="o.uploadDate" class="badge badge-indigo">{{ o.uploadDate }}</span></div>
              </div>
              <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
                <template v-for="(l, li) in (o.links || [])" :key="li">
                  <button class="btn btn-sm" :class="l.debridCached ? 'btn-gold' : (l.isMagnet ? 'btn-emerald' : 'btn-cyan')" @click="startInAppGameDownload(l, gameSourcesModal.item.title)">
                    <BreezeIcon name="download" :size="11" /> In-App: {{ l.label }}
                  </button>
                  <button v-if="l.isMagnet" class="btn btn-sm btn-indigo" title="Preview files inside torrent &amp; uncheck optional language/4K packs" @click="gameSourcesModal = null; openHydraModal('debrid', l.uri, gameSourcesModal.item.title)">
                    Select Files
                  </button>
                  <button class="btn btn-sm btn-cyan" title="Open with OS default handler / browser" @click="hydraAct('openUri', { uri: l.uri })">Ext</button>
                  <button class="btn btn-sm btn-cyan" @click="copyText(l.uri)" title="Copy link"><BreezeIcon name="copy" :size="12" /></button>
                </template>
              </div>
            </div>
            <div v-if="!gameSourcesModal.options.length && !gameSourcesModal.error" style="color:var(--text-muted);">No community links published yet for this AppID — add a Custom JSON feed in Hydra Studio!</div>
          </div>
        </template>
      </div>
    </div>

    <!-- Music Album Tracks & Official 30s Preview Modal -->
    <div v-if="musicTracksModal" class="modal-backdrop" @click.self="stopPreview(); musicTracksModal = null">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
          <h3 style="font-size:16.5px;font-weight:800;">{{ musicTracksModal.album.title }} — {{ musicTracksModal.album.artist }}</h3>
          <button class="btn btn-sm btn-rose" @click="stopPreview(); musicTracksModal = null" title="Close"><BreezeIcon name="x" :size="14" /></button>
        </div>
        <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
          <select v-model="musicDlQuality" class="select" style="padding:4px 7px;font-size:11.5px;">
            <option v-for="q in QUALITY_TIERS" :key="q.id" :value="q.id">
              {{ q.short }} (~{{ formatSize(estimateMbForCount(musicTracksModal.tracks?.length || musicTracksModal.album?.trackCount || 10, q.id)) }})
            </option>
          </select>
          <button class="btn btn-sm btn-emerald" @click="downloadUniversalAlbum(musicTracksModal.album)"><BreezeIcon name="download" :size="12" /> Download Full Album (~{{ formatSize(estimateMbForSeconds((musicTracksModal.tracks || []).reduce((s, t) => s + (t.durationSec || 225), 0) || (musicTracksModal.album?.trackCount || 10) * 225, musicDlQuality)) }})</button>
          <button class="btn btn-sm btn-teal" @click="openCollectionPicker('music', { itemId: `dz_alb_${musicTracksModal.album.id}`, title: musicTracksModal.album.title, subtitle: musicTracksModal.album.artist, coverUrl: musicTracksModal.album.coverUrl || '', source: 'online', queryOrPath: `${musicTracksModal.album.artist} ${musicTracksModal.album.title}` })"><BreezeIcon name="plus" :size="12" /> Add Album</button>
          <button v-if="store.musicOverview?.qobuz?.installed" class="btn btn-sm btn-indigo" @click="openQobuz(musicTracksModal.album.qobuzUri)"><BreezeIcon name="music" :size="12" /> Open in Qobuz</button>
          <button v-if="musicTracksModal.album.externalUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(musicTracksModal.album.externalUrl)"><BreezeIcon name="globe" :size="12" /> Open on {{ musicTracksModal.album.source }}</button>
          <button class="btn btn-sm btn-indigo" @click="openExternalUrl('https://bandcamp.com/search?q=' + encodeURIComponent(musicTracksModal.album.artist + ' ' + musicTracksModal.album.title))">Bandcamp</button>
          <button class="btn btn-sm btn-gold" @click="openExternalUrl('https://www.youtube.com/results?search_query=' + encodeURIComponent(musicTracksModal.album.ytQuery))"><BreezeIcon name="play" :size="12" /> YouTube</button>
          <button
            v-for="cl in customMusicDossierLinks"
            :key="cl.id"
            class="btn btn-sm"
            :class="`btn-${cl.hue || 'cyan'}`"
            @click="openExternalUrl(resolveCustomLinkUrl(cl.urlTemplate, musicTracksModal.album.title, musicTracksModal.album.artist))"
          >
            {{ cl.label }}
          </button>
          <button v-if="musicTracksModal.album.externalUrl" class="btn btn-sm btn-indigo" @click="copyText(musicTracksModal.album.externalUrl)"><BreezeIcon name="copy" :size="12" /> Copy Link</button>
        </div>
        <div v-if="modalNotice.text" class="explain-box" style="margin-bottom:10px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;" :style="{ borderColor: modalNotice.isErr ? 'rgba(218,68,83,0.45)' : 'rgba(39,174,96,0.45)', color: modalNotice.isErr ? 'var(--text-rose)' : 'var(--text-emerald)' }">
          <span>{{ modalNotice.text }}</span>
          <button v-if="modalNotice.missingKind" class="btn btn-sm btn-cyan" @click="stopPreview(); musicTracksModal = null; switchTab('tab-system')">Open Companion Setup</button>
        </div>
        <div v-if="musicTracksModal.loading" style="padding:14px;color:var(--text-purple);">Loading tracklist &amp; stream options...</div>
        <div v-else-if="musicTracksModal.error" style="color:var(--text-rose);font-size:12px;">{{ musicTracksModal.error }}</div>
        <div v-else style="max-height:50vh;overflow-y:auto;">
          <div v-for="tr in musicTracksModal.tracks" :key="tr.number + tr.title" class="setting-row" style="padding:6px 0;gap:6px;">
            <span style="font-size:12.5px;min-width:0;flex:1;"><strong>{{ tr.number }}.</strong> {{ tr.title }} <span class="badge badge-cyan">{{ Math.floor((tr.durationSec || 0)/60) }}:{{ String((tr.durationSec || 0)%60).padStart(2,'0') }}</span></span>
            <div class="btn-row" style="gap:4px;flex-shrink:0;">
              <button class="btn btn-sm btn-emerald" @click="streamUniversalTrack(musicTracksModal.album, tr)"><BreezeIcon name="play" :size="11" /> Stream</button>
              <button class="btn btn-sm btn-indigo" @click="downloadUniversalTrack(musicTracksModal.album, tr)"><BreezeIcon name="download" :size="11" /> Save</button>
              <button class="btn btn-sm btn-teal" title="Add track to Custom Album / Labels" @click="openCollectionPicker('music', { itemId: `disc_${musicTracksModal.album.id}_${tr.number}`, title: tr.title, subtitle: musicTracksModal.album.artist, coverUrl: musicTracksModal.album.coverUrl || '', source: 'online', queryOrPath: `${musicTracksModal.album.artist} - ${tr.title}`, durationSec: tr.durationSec || 0 })"><BreezeIcon name="plus" :size="11" /></button>
              <button v-if="tr.previewUrl" class="btn btn-sm btn-rose" :class="playingPreviewUrl === tr.previewUrl ? 'tab-active' : 'tab-idle'" @click="togglePreview(tr.previewUrl)">
                {{ playingPreviewUrl === tr.previewUrl ? 'Stop' : '30s' }}
              </button>
            </div>
          </div>
          <div v-if="!musicTracksModal.tracks.length" style="color:var(--text-muted);font-size:12px;">No tracklist returned for this album.</div>
        </div>
      </div>
    </div>
    <!-- TV Series Details & Season Links Modal -->
    <div v-if="selectedTv" class="modal-backdrop" @click.self="selectedTv = null">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
          <h3 style="font-size:17px;font-weight:800;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <span>{{ selectedTv.title }} <template v-if="selectedTv.year">({{ selectedTv.year }})</template></span>
            <span v-if="selectedTv.rating > 0" class="score-pill score-imdb">★ {{ selectedTv.rating.toFixed(1) }}</span>
            <span class="badge badge-cyan">{{ selectedTv.showStatus || 'Series' }}</span>
          </h3>
          <button class="btn btn-sm btn-rose" @click="selectedTv = null" title="Close"><BreezeIcon name="x" :size="14" /></button>
        </div>
        <div style="display:flex;gap:18px;align-items:flex-start;flex-wrap:wrap;margin-bottom:14px;">
          <img v-if="selectedTv.posterUrl" :src="selectedTv.posterUrl" style="width:140px;aspect-ratio:2/3;object-fit:cover;border-radius:10px;border:1px solid var(--accent);" />
          <div style="flex:1;min-width:250px;">
            <p style="font-size:13px;line-height:1.55;margin-bottom:10px;">{{ selectedTv.summary || 'No summary available.' }}</p>
            <ParentsGuidePanel
              domain="tv"
              :item-id="String(selectedTv.tvMazeId || '')"
              :imdb-id="selectedTv.imdbId || ''"
              :tv-maze-id="selectedTv.tvMazeId || 0"
              :certificate="selectedTv.certificate || ''"
              :fsk="selectedTv.fsk || ''"
              :bbfc="selectedTv.bbfc || ''"
              :rating-reason="selectedTv.ratingReason || ''"
              :parents-guide="selectedTv.parentsGuide || {}"
              :countries="selectedTv.countries || []"
              :languages="selectedTv.languages || []"
              :studios="selectedTv.studios || []"
              :network="selectedTv.network || ''"
              :keywords="selectedTv.keywords || []"
              @updated="p => { selectedTv = { ...selectedTv, ...p }; discoveredTv = discoveredTv.map(x => x.tvMazeId === selectedTv.tvMazeId ? { ...x, ...p } : x); }"
            />
            <div class="btn-row" style="flex-wrap:wrap;">
              <button class="btn btn-sm btn-emerald" @click="trackTvShow(selectedTv)">
                {{ selectedTv.alreadyTracked ? '✓ Tracked in TV Library' : '+ Track in TV Library' }}
              </button>
              <button v-if="selectedTv.imdbUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(selectedTv.imdbUrl)">
                <BreezeIcon name="globe" :size="12" /> Open IMDb Page
              </button>
              <select class="select" v-model.number="tvSeasonNum">
                <option v-for="sn in tvSeasonCount" :key="sn" :value="sn">Season {{ sn }}</option>
              </select>
              <button class="btn btn-sm btn-cyan" @click="searchTvSeasonLinks">
                <BreezeIcon name="search" :size="12" /> Find Season {{ tvSeasonNum }} Links
              </button>
            </div>
          </div>
        </div>
        <div v-if="modalNotice.text" class="explain-box" style="margin-bottom:10px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;" :style="{ borderColor: modalNotice.isErr ? 'rgba(218,68,83,0.45)' : 'rgba(39,174,96,0.45)', color: modalNotice.isErr ? 'var(--text-rose)' : 'var(--text-emerald)' }">
          <span>{{ modalNotice.text }}</span>
          <button v-if="modalNotice.missingKind" class="btn btn-sm btn-cyan" @click="selectedTv = null; switchTab('tab-system')">Open Companion Setup</button>
        </div>
        <div class="card">
          <div class="card-title" style="flex-wrap:wrap;gap:8px;">
            <span>Choose Season {{ tvSeasonNum }} Quality ({{ filteredTvModalDownloads.length }} / {{ tvDownloads.length }})</span>
            <div class="btn-row" style="gap:4px;flex-wrap:wrap;">
              <button class="chip" :class="{ active: tvModalQualityFilter === 'all' }" @click="tvModalQualityFilter = 'all'">All</button>
              <button class="chip gold" :class="{ active: tvModalQualityFilter === '2160p' }" @click="tvModalQualityFilter = '2160p'">4K / 2160p</button>
              <button class="chip emerald" :class="{ active: tvModalQualityFilter === '1080p' }" @click="tvModalQualityFilter = '1080p'">1080p HD</button>
              <button class="chip teal" :class="{ active: tvModalQualityFilter === '720p' }" @click="tvModalQualityFilter = '720p'">720p</button>
              <button class="chip" :class="{ active: tvModalQualityFilter === 'sd' }" @click="tvModalQualityFilter = 'sd'">SD / Compact</button>
              <button class="chip indigo" :class="{ active: tvModalPacksOnly }" @click="tvModalPacksOnly = !tvModalPacksOnly">
                {{ tvModalPacksOnly ? '✓ Season Packs Only' : 'Season Packs Only' }}
              </button>
            </div>
          </div>
          <div v-if="tvDownloadsLoading" style="color:var(--text-cyan);font-size:12px;">Searching season releases...</div>
          <div v-else-if="tvDownloadsError" style="color:var(--text-rose);font-size:12px;">{{ tvDownloadsError }}</div>
          <div v-else-if="filteredTvModalDownloads.length" style="max-height:260px;overflow-y:auto;">
            <div v-for="(d, i) in filteredTvModalDownloads" :key="i" class="setting-row" style="padding:5px 0;gap:8px;">
              <span style="font-size:12px;min-width:0;flex:1;">
                <span class="badge" :class="d.isSeasonPack ? 'badge-gold' : ''" style="margin-right:4px;">{{ d.isSeasonPack ? 'Pack' : 'Ep' }}</span>
                {{ d.name }}
                <span class="badge badge-cyan" style="margin-left:4px;">{{ d.quality }}</span>
                <span class="badge badge-amber" style="margin-left:4px;">{{ d.sizeGb }} GB • {{ d.seeds >= 100 ? '100+ seeds' : d.seeds + ' seeds' }}</span>
              </span>
              <div class="btn-row" style="gap:4px;flex-shrink:0;">
                <button class="btn btn-sm btn-cyan" @click="openTvMagnet(d.magnet, d.name)"><BreezeIcon name="download" :size="11" /> Open</button>
                <button class="btn btn-sm btn-cyan" @click="copyText(d.magnet)" title="Copy magnet link"><BreezeIcon name="copy" :size="11" /></button>
              </div>
            </div>
          </div>
          <div v-else style="font-size:12px;color:var(--text-muted);">Pick a season and click <strong>Find Season Links</strong> above.</div>
        </div>
      </div>
    </div>
  </component>
</template>

<style scoped>
.discover-poster-grid .poster-card {
  content-visibility: auto;
  contain-intrinsic-size: 0 360px;
}
.discover-footer-bar {
  margin-top: 14px;
  padding: 9px 12px;
  border-radius: var(--radius-sm);
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
}
.discover-footer-stat {
  font-size: 12px;
  color: var(--text-muted);
}
.discover-autohydrate-note {
  margin: 6px 0 8px;
  padding: 6px 10px;
  border-radius: var(--radius-sm);
  background: var(--sky-dim);
  border: 1px solid var(--sky);
  color: var(--text-sky);
  font-size: 11.5px;
  display: inline-flex;
  align-items: center;
  gap: 6px;
}
.discover-scroll-sentinel {
  width: 100%;
  height: 4px;
  pointer-events: none;
}
</style>
