<script setup>
import { confirmPlayback, needsWindowsMix } from '../composables/confirmPlayback';
import { ref, computed, watch, onMounted, onUnmounted, nextTick, defineAsyncComponent } from 'vue';
import {
  store, api, notify, filmPosterUrl, setAmbientAura, loadFilms,
  openAutoTuneModal, quickAutoTuneAndLaunch, loadDashboard, switchTab, openWatchOrPlayTogether,
  openCollectionPicker, getItemLabels, removeFromSavedLibrary, matchPctForMode, castMediaToSmartTv,
  getActiveMediaDownload, formatDownloadingBadge, getUnmatchedActiveDownloadsForDomain
} from '../stores/appStore';
import MetacriticBadge from '../components/MetacriticBadge.vue';
import CloudDiscoveryView from './CloudDiscoveryView.vue';
import DiscoverFilmPoster from '../components/DiscoverFilmPoster.vue';
import BreezeIcon from '../components/BreezeIcon.vue';
import IosDownloadOverlay from '../components/IosDownloadOverlay.vue';
import UniversalFacetBar from '../components/UniversalFacetBar.vue';
import GlassStudioRibbon from '../components/GlassStudioRibbon.vue';
import { showPosterQuickMenu } from '../components/CardContextMenu.vue';
import { askConfirm } from '../composables/useConfirm';
import { useViewPref, setViewPref } from '../utils/viewPrefs';
import { applyFacetFilters, sortFacetItems, createEmptyFacetState, countActiveFilters } from '../utils/facetEngine';
import { buildFilmsLibrarySchema } from '../utils/facetSchemas';

const subTab = useViewPref('cinema', 'subTab', 'library'); // library | discover
const mediaTab = useViewPref('cinema', 'mediaTab', 'films'); // legacy ref kept for compatibility

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-cinema') return;
  if (nav.subTab && ['library', 'discover'].includes(nav.subTab)) {
    subTab.value = nav.subTab;
  }
  store.pendingNav = null;
}, { immediate: true });

const addedOnlyFilms = computed(() => {
  const existingImdb = new Set(store.films.map(f => (f.imdbId || '').toLowerCase()).filter(Boolean));
  const existingTitles = new Set(store.films.map(f => (f.title || '').toLowerCase()));
  return (store.savedLibrary || []).filter(it =>
    it.domain === 'film' &&
    !(it.imdbId && existingImdb.has(it.imdbId.toLowerCase())) &&
    !existingTitles.has((it.title || '').toLowerCase())
  );
});
const search = useViewPref('cinema', 'search', '');
const genreSel = useViewPref('cinema', 'genreSel', 'all');
const runtimeSel = useViewPref('cinema', 'runtimeSel', 'all');
const collectionSel = useViewPref('cinema', 'collectionSel', 'all');
const labelSel = useViewPref('cinema', 'labelSel', 'all');
const sortSel = useViewPref('cinema', 'sortSel', 'match');

const filmCollections = computed(() =>
  (store.collectionsData?.collections || []).filter(c => c.domain === 'film' || c.domain === 'mixed')
);
const allLabels = computed(() => store.collectionsData?.labels || []);
const filmFacetState = useViewPref('cinema', 'facetState', createEmptyFacetState('match', 'desc'));
const filmFacetSchema = buildFilmsLibrarySchema({
  getCollections: f => filmCollections.value.filter(c => (c.items || []).some(it => it.domain === 'film' && String(it.itemId) === String(f.id))).map(c => c.name),
  getLabels: f => getItemLabels('film', f.id)
});
const filmFacetPool = computed(() => {
  const normalizedAdded = addedOnlyFilms.value.map(af => ({
    id: `added_${af.id}`,
    _savedId: af.id,
    _isAddedOnly: true,
    posterUrl: af.coverUrl || '',
    imdbId: af.imdbId || (/^tt\d+$/i.test(af.id) ? af.id : ''),
    title: af.title,
    year: af.year || '',
    imdbRating: af.rating || 0,
    metacriticScore: af.metacriticScore || 0,
    genres: af.genres || [],
    matchPct: 80,
    hasExternalSub: false,
    _searchBlob: `${af.title || ''} ${af.year || ''} ${(af.genres || []).join(' ')}`.toLowerCase()
  }));
  const liveDlFilms = getUnmatchedActiveDownloadsForDomain('film', [...normalizedAdded, ...store.films]).map(dl => ({
    id: `dl_${dl.uid}`,
    _isAddedOnly: true,
    _isDownloadingOnly: true,
    _activeDl: dl,
    posterUrl: dl.coverUrl || '',
    title: dl.cleanTitle,
    year: dl.year || '',
    imdbRating: dl.rating || 0,
    metacriticScore: dl.metacriticScore || 0,
    genres: dl.genres || [],
    matchPct: 95,
    hasExternalSub: false,
    _searchBlob: `${dl.cleanTitle || ''} ${dl.rawTitle || ''} ${dl.year || ''} ${(dl.genres || []).join(' ')}`.toLowerCase()
  }));
  return [...liveDlFilms, ...normalizedAdded, ...store.films];
});
const filter = useViewPref('cinema', 'filter', 'all');
const ytUrl = ref('');
const rouletteWinner = ref(null);
const shownLimit = ref(60);
const cinemaRootRef = ref(null);
const cinemaScrollSentinel = ref(null);
let cinemaObserver = null;

// Multilingual E5-Small / Trilingual Semantic Search State (280ms debounced)
const semanticFilmHits = ref(new Map());
let semFilmTimer = null;
let semFilmSeq = 0;

function normFilmTitle(s) {
  return String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, '');
}

function getFilmSemanticHit(f) {
  if (!f || !semanticFilmHits.value.size) return null;
  return semanticFilmHits.value.get(String(f.id)) || semanticFilmHits.value.get(`title:${normFilmTitle(f.title)}`) || null;
}

watch(() => filmFacetState.value?.query, (rawQ) => {
  if (semFilmTimer) {
    clearTimeout(semFilmTimer);
    semFilmTimer = null;
  }
  const q = String(rawQ || '').trim();
  if (q.length < 3) {
    if (semanticFilmHits.value.size) semanticFilmHits.value = new Map();
    return;
  }
  const seq = ++semFilmSeq;
  semFilmTimer = setTimeout(async () => {
    try {
      const r = await api('/api/wave4/semantic/search', { query: q, domain: 'film', topK: 40, limit: 40 });
      if (seq !== semFilmSeq) return;
      const map = new Map();
      for (const h of (r?.hits || [])) {
        if (h?.id) map.set(String(h.id), h);
        if (h?.title) map.set(`title:${normFilmTitle(h.title)}`, h);
      }
      semanticFilmHits.value = map;
    } catch {}
  }, 280);
});

function setupCinemaInfiniteScroll() {
  if (cinemaObserver) { cinemaObserver.disconnect(); cinemaObserver = null; }
  if (typeof IntersectionObserver === 'undefined' || !cinemaScrollSentinel.value) return;
  const mainRoot = cinemaRootRef.value?.closest('.main-content') || null;
  cinemaObserver = new IntersectionObserver(
    entries => {
      if (entries.some(e => e.isIntersecting) && filteredFilms.value.length > shownLimit.value) {
        shownLimit.value = Math.min(filteredFilms.value.length, shownLimit.value + 60);
      }
    },
    { root: mainRoot, rootMargin: '900px 0px', threshold: 0.01 }
  );
  cinemaObserver.observe(cinemaScrollSentinel.value);
}

watch([subTab, cinemaScrollSentinel], async () => {
  await nextTick();
  setupCinemaInfiniteScroll();
});

onUnmounted(() => {
  if (semFilmTimer) clearTimeout(semFilmTimer);
  if (cinemaObserver) cinemaObserver.disconnect();
});
const showDiary = ref(false);
const liveRemoteBarOpen = ref(false);
const livePlayerState = ref(null);
const livePlayerBusy = ref(false);
const mediaSyncBusy = ref(false);
const showJellyfinKeyCfg = ref(false);
const jellyfinApiKeyDraft = ref('');
const batchSubBusy = ref(false);

async function checkLiveCinemaPlayer(silent = false) {
  if (livePlayerBusy.value) return;
  livePlayerBusy.value = true;
  try {
    const r = await api('/api/cinema/live-player');
    if (r) livePlayerState.value = r;
    if (!silent) {
      notify(r?.active
        ? `Live ${String(r.player || 'player').toUpperCase()}: ${r.filename || 'Playing'} (${r.positionFormatted || '0:00'} / ${r.durationFormatted || '0:00'})`
        : 'No active solo mpv, MPC-HC, or VLC session detected right now.');
    }
  } finally {
    livePlayerBusy.value = false;
  }
}

async function sendLivePlayerControl(command, value = '') {
  if (livePlayerBusy.value) return;
  livePlayerBusy.value = true;
  try {
    const r = await api('/api/cinema/live-player/control', { command, value: String(value) });
    notify(r?.message || `Sent ${command} to live player.`, !r?.ok);
    const fresh = await api('/api/cinema/live-player').catch(() => null);
    if (fresh) livePlayerState.value = fresh;
  } finally {
    livePlayerBusy.value = false;
  }
}

async function syncKodiTwoWay() {
  if (mediaSyncBusy.value) return;
  mediaSyncBusy.value = true;
  try {
    const r = await api('/api/cinema/kodi/sync', {});
    notify(r?.message || 'Completed Kodi 2-way watched/resume sync.', !r?.ok);
    if (r?.ok) await loadFilms(false, false);
  } finally {
    mediaSyncBusy.value = false;
  }
}

async function triggerKodiScan() {
  if (mediaSyncBusy.value) return;
  mediaSyncBusy.value = true;
  try {
    const r = await api('/api/cinema/kodi/scan', {});
    notify(r?.message || 'Triggered Kodi VideoLibrary.Scan.', !r?.ok);
  } finally {
    mediaSyncBusy.value = false;
  }
}

async function syncJellyfinTwoWay() {
  if (mediaSyncBusy.value) return;
  mediaSyncBusy.value = true;
  try {
    const r = await api('/api/cinema/jellyfin/sync', {});
    notify(r?.message || 'Completed Jellyfin 2-way watched/resume sync.', !r?.ok);
    if (r?.ok) await loadFilms(false, false);
  } finally {
    mediaSyncBusy.value = false;
  }
}

async function triggerJellyfinRefresh() {
  if (mediaSyncBusy.value) return;
  mediaSyncBusy.value = true;
  try {
    const r = await api('/api/cinema/jellyfin/refresh', {});
    notify(r?.message || 'Triggered Jellyfin library refresh.', !r?.ok);
  } finally {
    mediaSyncBusy.value = false;
  }
}

async function saveJellyfinApiKey() {
  const apiKey = jellyfinApiKeyDraft.value.trim();
  if (!apiKey || mediaSyncBusy.value) return;
  mediaSyncBusy.value = true;
  try {
    const r = await api('/api/cinema/jellyfin/configure', { apiKey });
    notify(r?.message || 'Saved Jellyfin API Key.', !r?.ok);
    if (r?.ok) {
      jellyfinApiKeyDraft.value = '';
      showJellyfinKeyCfg.value = false;
    }
  } finally {
    mediaSyncBusy.value = false;
  }
}
const subAuditOpen = ref(false);
const subAuditBusy = ref(false);
const subHealBusy = ref(false);
const subAuditData = ref(null);
const quickDeleteFilm = ref(null);

async function scanFilmSubtitleHealth(force = false) {
  subAuditOpen.value = true;
  subAuditBusy.value = true;
  try {
    const r = await api(`/api/cinema/subtitles/audit?domain=films&force=${force ? '1' : '0'}`);
    if (r?.ok) {
      subAuditData.value = r;
      notify(r.issueCount > 0
        ? `Subtitle Health Scan: ${r.healthyCount}/${r.totalScanned} healthy • ${r.issueCount} mismatched/drifted/ad-spam subtitle(s) ready for 1-click healing!`
        : `All ${r.totalScanned} scanned movie subtitles are 100% matched & healthy!`);
    } else {
      notify(r?.message || 'Subtitle audit failed.', true);
    }
  } catch (err) {
    notify(err?.message || 'Subtitle audit failed.', true);
  } finally {
    subAuditBusy.value = false;
  }
}

async function healFilmSubtitles(finding = null) {
  subHealBusy.value = true;
  try {
    const payload = finding
      ? { srtPath: finding.srtPath, videoPath: finding.videoPath, lang: (finding.lang || 'de').toLowerCase(), healAll: false, domain: 'films' }
      : { healAll: true, domain: 'films', maxHeal: 50 };
    const r = await api('/api/cinema/subtitles/heal', payload);
    notify(r?.message || 'Subtitle auto-heal complete.', !r?.ok);
    await Promise.all([scanFilmSubtitleHealth(false), loadFilms(true, false)]);
  } catch (err) {
    notify(err?.message || 'Subtitle auto-heal failed.', true);
  } finally {
    subHealBusy.value = false;
  }
}

function openDossierForVideoPath(videoPath) {
  if (!videoPath) return;
  const targetNorm = String(videoPath).toLowerCase();
  const hit = store.films.find(f => String(f.filePath || '').toLowerCase() === targetNorm);
  if (hit) store.filmDossierId = hit.id;
}
const quickDeleteBusy = ref(false);
const bulkFilmMode = ref(false);
const selectedFilmIds = ref([]);
const bulkFilmColId = ref('');
const bulkFilmBusy = ref(false);

function toggleFilmSelect(id, ev) {
  ev?.stopPropagation();
  const i = selectedFilmIds.value.indexOf(id);
  if (i >= 0) selectedFilmIds.value.splice(i, 1);
  else selectedFilmIds.value.push(id);
}

function selectAllVisibleFilms() {
  selectedFilmIds.value = filteredFilms.value.slice(0, shownLimit.value).filter(f => !f._isAddedOnly).map(f => f.id);
}

async function runBulkFilmFlag(flag, targetVal) {
  const targets = store.films.filter(f => selectedFilmIds.value.includes(f.id));
  if (!targets.length) { notify('Select at least 1 local film first.', true); return; }
  bulkFilmBusy.value = true;
  let changed = 0;
  try {
    for (const f of targets) {
      const cur = flag === 'watchlist' ? !!f.isWatchlist : !!f.isWatched;
      if (cur !== targetVal) {
        const r = await api('/api/cinema/user-state', { id: f.id, flag });
        if (r?.ok) {
          if (flag === 'watchlist') f.isWatchlist = !!r.isWatchlist;
          else f.isWatched = !!r.isWatched;
          changed++;
        }
      }
    }
    notify(`Updated ${flag} on ${changed}/${targets.length} selected film(s).`);
  } finally {
    bulkFilmBusy.value = false;
  }
}

async function runBulkFilmAddToCol() {
  const colId = bulkFilmColId.value;
  const targets = store.films.filter(f => selectedFilmIds.value.includes(f.id));
  if (!colId || !targets.length) return;
  bulkFilmBusy.value = true;
  let added = 0;
  try {
    for (const f of targets) {
      const r = await api('/api/collections/item', {
        collectionId: colId, action: 'add', domain: 'film', itemId: f.id,
        title: f.title, subtitle: f.year ? String(f.year) : 'Film', coverUrl: filmPosterUrl(f), source: 'film'
      });
      if (r?.ok) added++;
    }
    notify(`Added ${added} film(s) to collection!`);
  } finally {
    bulkFilmBusy.value = false;
  }
}

async function runBulkFilmSubs() {
  const targets = store.films.filter(f => selectedFilmIds.value.includes(f.id) && f.filePath);
  if (!targets.length) { notify('Select at least 1 local film first.', true); return; }
  batchSubBusy.value = true;
  try {
    const r = await api('/api/cinema/subpatch-batch', {
      items: targets.map(f => ({ filePath: f.filePath, imdbId: f.imdbId || '' })),
      lang: cinForm.value.preferredSubLang,
      maxCount: targets.length
    });
    notify(r?.message || 'Batch subtitle fetch complete.', !r?.ok);
    if (r?.downloaded > 0) loadFilms(true, false);
  } finally {
    batchSubBusy.value = false;
  }
}

async function runBulkFilmMoveToVault() {
  const targets = store.films.filter(f => selectedFilmIds.value.includes(f.id) && f.driveBadge === 'Downloads');
  if (!targets.length) { notify('No selected films are currently in Downloads.', false); return; }
  bulkFilmBusy.value = true;
  let moved = 0;
  try {
    for (const f of targets) {
      const r = await api('/api/cinema/move-to-library', { id: f.id, path: f.filePath });
      if (r?.ok) moved++;
    }
    notify(`Moved ${moved}/${targets.length} film(s) to Films vault!`);
    if (moved > 0) await loadFilms(true);
  } finally {
    bulkFilmBusy.value = false;
  }
}

async function runBulkFilmRecycle() {
  const targets = store.films.filter(f => selectedFilmIds.value.includes(f.id));
  if (!targets.length) return;
  if (!(await askConfirm({
    title: 'Move Selected Films to Recycle Bin',
    message: `Move ${targets.length} selected film video file(s) to Windows Recycle Bin?`,
    confirmLabel: 'Move to Recycle Bin',
    hue: 'rose',
    icon: 'trash'
  }))) return;
  bulkFilmBusy.value = true;
  let del = 0;
  try {
    for (const f of targets) {
      const r = await api('/api/cinema/delete', { id: f.id, path: f.filePath, mode: 'fileOnly' });
      if (r?.ok) del++;
    }
    notify(`Moved ${del}/${targets.length} film(s) to Recycle Bin.`);
    selectedFilmIds.value = [];
    if (del > 0) await loadFilms(true, false);
  } finally {
    bulkFilmBusy.value = false;
  }
}

function openFilmQuickMenu(evt, f) {
  if (f._isAddedOnly) {
    showPosterQuickMenu(evt, {
      title: f.title,
      subtitle: f.year ? String(f.year) : 'Added Film',
      actions: [
        { label: 'Find & Download in Discover', icon: 'download', hue: 'gold', run: () => { subTab.value = 'discover'; } },
        { label: 'Collections & Labels', icon: 'tag', hue: 'teal', run: () => openCollectionPicker('film', { itemId: f._savedId, title: f.title, subtitle: f.year || 'Film', coverUrl: f.posterUrl || '', source: 'film' }) },
        { label: 'Remove from Saved Library', icon: 'x', hue: 'rose', run: () => removeFromSavedLibrary('film', f._savedId) }
      ]
    });
    return;
  }
  showPosterQuickMenu(evt, {
    title: f.title,
    subtitle: `${f.year || 'Film'}${f.runtimeMin ? ` • ${f.runtimeMin}m` : ''}`,
    actions: [
      { label: f.resumeAt && f.watchStatus !== 'finished' ? `Resume (${f.resumeAt})` : 'Play with Experience settings', icon: 'play', hue: 'emerald', run: () => quickAutoTuneAndLaunch('film', f) },
      { label: 'Watch Together With Friends', icon: 'users', hue: 'pink', run: () => openWatchOrPlayTogether('film', f) },
      { label: 'Stream Wirelessly to Smart TV', icon: 'wifi', hue: 'indigo', run: () => castMediaToSmartTv(f.filePath, f.title, 'video') },
      { label: 'Custom Auto-Tune Recipe', icon: 'sliders', hue: 'cyan', run: () => openAutoTuneModal('film', f) },
      { label: 'Cast, Notes, Scores & Subtitles', icon: 'info', hue: 'gold', run: () => { store.filmDossierId = f.id; } },
      { label: 'Collections & Labels', icon: 'tag', hue: 'teal', run: () => openCollectionPicker('film', { itemId: f.id, title: f.title, subtitle: f.year ? String(f.year) : 'Film', coverUrl: filmPosterUrl(f), source: 'film' }) },
      { label: f.isWatchlist ? 'Remove from Watchlist' : 'Add to ♥ Watchlist', icon: 'heart', hue: 'pink', run: () => toggleFlag(f, 'watchlist') },
      { label: f.isWatched ? 'Mark Unwatched' : 'Mark ✓ Watched', icon: 'check', hue: 'emerald', run: () => toggleFlag(f, 'watched') },
      { label: 'Move to Recycle Bin…', icon: 'trash', hue: 'rose', run: () => { quickDeleteFilm.value = f; } }
    ]
  });
}

const SUB_LANGS = [
  { code: 'de', label: 'German (Default)' },
  { code: 'en', label: 'English' },
  { code: 'tr', label: 'Turkish' },
  { code: 'fr', label: 'French' },
  { code: 'es', label: 'Spanish' },
  { code: 'it', label: 'Italian' },
  { code: 'pt', label: 'Portuguese' },
  { code: 'ja', label: 'Japanese' },
  { code: 'ko', label: 'Korean' },
  { code: 'ru', label: 'Russian' },
  { code: 'ar', label: 'Arabic' },
  { code: 'nl', label: 'Dutch' },
  { code: 'pl', label: 'Polish' }
];

const watchedFilmsList = computed(() => {
  return [...store.films]
    .filter(f => f.isWatched)
    .sort((a, b) => (b.coupleScore || 0) - (a.coupleScore || 0) || (b.lastWatchedTs || 0) - (a.lastWatchedTs || 0));
});

const missingSubCount = computed(() => store.films.filter(f => !f.hasExternalSub).length);

watch([search, genreSel, runtimeSel, collectionSel, labelSel, sortSel, filter], () => {
  shownLimit.value = 60;
});

const cinForm = ref({
  cinemaPlayer: 'mpv',
  mpvUpscaler: 'FSRCNNX_x2_16-0-4-1',
  outputRoles: { headphones: '', secondHeadphones: '', speakers: '', tv: '' },
  visualProfile: 'Reference35mm',
  textureFormat: 16,
  hdrDisplayNits: 1200,
  hdrOsdBrightness: 1,
  hdrPreferDoVi: true,
  colorHex: '#c8c8c8',
  fontSize: 18,
  autoDownload: true,
  preferredAudioLang: 'de',
  secondaryAudioLang: 'en',
  preferredSubLang: 'de',
  secondarySubLang: 'en',
  dualSubMode: 'off',
  subtitlesMode: 'auto',
  autoFetchSubOnPlay: true,
  translateMissingSubtitles: false,
  audioSyncDelayMs: 0,
  audioTarget: 'Desk'
});
const wave4DefaultSecSub = ref('off');
const cinemaDevices = ref([]);
const cinemaRoles = { headphones: 'Headphones 1', secondHeadphones: 'Headphones 2', speakers: 'Room speakers', tv: 'TV speakers' };
const cinemaBase = ref(null);
const savingCinema = ref(false);
const syncMpc = ref(false);
const cloneSettings = value => JSON.parse(JSON.stringify(value));
const cinemaDelta = computed(() => {
  if (!cinemaBase.value) return {};
  const data = { ...cinForm.value, dualSubMode: wave4DefaultSecSub.value || 'off' };
  const diff = Object.fromEntries(Object.entries(data).filter(([k, v]) =>
    JSON.stringify(v) !== JSON.stringify(cinemaBase.value[k])));
  if (syncMpc.value) diff.copyLanguagesToMpc = true;
  return diff;
});
const cinemaChanges = computed(() => Object.keys(cinemaDelta.value).length);
const endpointName = id => id ? (cinemaDevices.value.find(d => d.id === id)?.name || 'Disconnected device') : 'Auto';
async function refreshCinemaDevices() {
  const latest = await api('/api/cinema/settings').catch(() => null);
  if (!latest) return notify('Could not check connected outputs.', true);
  cinemaDevices.value = latest.audioOutputs || [];
}

function readCinemaForm(s, fallback) {
  store.cinemaSettings = s;
  if (!s) return;
  cinemaDevices.value = s.audioOutputs || [];
  wave4DefaultSecSub.value = s.dualSubExplicit || s.dualSubMode && s.dualSubMode !== 'off'
    ? s.dualSubMode || 'off' : fallback || 'off';

  cinForm.value = {
    cinemaPlayer: s.cinemaPlayer === 'mpchc' ? 'mpchc' : 'mpv',
    mpvUpscaler: s.mpvUpscaler || 'FSRCNNX_x2_16-0-4-1',
    outputRoles: { headphones: '', secondHeadphones: '', speakers: '', tv: '', ...(s.outputRoles || {}) },
    visualProfile: s.activeVisualProfile === 'Restoration4K' ? 'Restoration4K' : 'Reference35mm',
    textureFormat: s.mpcvr.textureFormat,
    hdrDisplayNits: s.mpcvr.hdrDisplayNits,
    hdrOsdBrightness: s.mpcvr.hdrOsdBrightness,
    hdrPreferDoVi: !!s.mpcvr.hdrPreferDoVi,
    colorHex: (s.subtitlesAndOsd.colorHex || '#c8c8c8').toLowerCase(),
    fontSize: s.subtitlesAndOsd.fontSize,
    autoDownload: !!s.subtitlesAndOsd.autoDownload,
    preferredAudioLang: s.preferredAudioLang || 'de',
    secondaryAudioLang: s.secondaryAudioLang || 'en',
    preferredSubLang: s.preferredSubLang || 'de',
    secondarySubLang: s.secondarySubLang || 'en',
    dualSubMode: wave4DefaultSecSub.value,
    subtitlesMode: s.subtitlesMode === 'off' ? 'off' : 'auto',
    autoFetchSubOnPlay: s.autoFetchSubOnPlay !== false,
    translateMissingSubtitles: !!s.translateMissingSubtitles,
    audioSyncDelayMs: s.subtitlesAndOsd.audioSyncDelayMs ?? s.audioSyncDelayMs ?? 0,
    audioTarget: s.lavAudio.hdmiAtmosBitstream ? 'TV' : 'Desk'
  };
  cinemaBase.value = cloneSettings(cinForm.value);
  syncMpc.value = false;
}

onMounted(async () => {
  const [s, w4] = await Promise.all([
    api('/api/cinema/settings').catch(() => null),
    api('/api/wave4/status').catch(() => null)
  ]);
  readCinemaForm(s, w4?.config?.defaultSecondarySubLang);
  await nextTick();
  setupCinemaInfiniteScroll();
});

const NOW_SEC_THRESHOLD = () => Math.floor(Date.now() / 1000) - 7 * 86400;
function isRecentDl(ts) {
  return Number(ts || 0) >= NOW_SEC_THRESHOLD();
}

async function moveFilmToLibrary(f) {
  notify(`Moving '${f.title}' from Downloads to your Films library...`);
  const r = await api('/api/cinema/move-to-library', { id: f.id, path: f.filePath });
  notify(r?.message || 'Done.', !r?.ok);
  if (r?.ok) await loadFilms(true);
}

const altCutCount = computed(() => store.films.filter(f => f.isAlternateCut || (f.editions || []).length > 0).length);
const duplicateCutKeys = computed(() => {
  const counts = {};
  for (const f of store.films) {
    if (!f.baseFilmKey) continue;
    counts[f.baseFilmKey] = (counts[f.baseFilmKey] || 0) + 1;
  }
  return new Set(Object.keys(counts).filter(k => counts[k] >= 2));
});

const cinemaExternalFilterCount = computed(() => (filter.value !== 'all' ? 1 : 0));
const cinemaTotalFilterCount = computed(() => cinemaExternalFilterCount.value + countActiveFilters(filmFacetState.value));

function clearAllCinemaLibraryFilters() {
  filter.value = 'all';
  search.value = '';
  genreSel.value = 'all';
  runtimeSel.value = 'all';
  collectionSel.value = 'all';
  labelSel.value = 'all';
  filmFacetState.value.query = '';
  filmFacetState.value.facets = {};
  filmFacetState.value.ranges = {};
  filmFacetState.value.advisories = {};
  filmFacetState.value.hideUnknownAdvisory = false;
  filmFacetState.value.sort = 'match';
  filmFacetState.value.sortDir = 'desc';
  semanticFilmHits.value = new Map();
  shownLimit.value = 60;
}

const filteredFilms = computed(() => {
  const pool = filmFacetPool.value;
  const quickFiltered = pool.filter(f => {
    if (filter.value === 'added_only' && !f._isAddedOnly) return false;
    if (filter.value === 'watchlist' && !f.isWatchlist) return false;
    if (filter.value === 'watched' && !f.isWatched && f.watchStatus !== 'finished') return false;
    if (filter.value === 'in_progress' && f.watchStatus !== 'in_progress') return false;
    if (filter.value === 'unstarted' && (f.isWatched || f.watchStatus === 'in_progress' || f.watchStatus === 'finished')) return false;
    if (filter.value === 'last_watched' && !(f.lastWatchedTs > 0)) return false;
    if (filter.value === 'unwatched' && f.isWatched) return false;
    if (filter.value === 'mc_must' && (f.metacriticScore || 0) < 81) return false;
    if (filter.value === 'top_imdb' && (f.imdbRating || 0) < 8.0) return false;
    if (filter.value === '4k' && !f.is4K) return false;
    if (filter.value === 'hdr' && !f.isHdrOrDoVi) return false;
    if (filter.value === '35mm' && !f.isArchivalMaster) return false;
    if (filter.value === 'alt_cuts' && !f.isAlternateCut && !(f.editions || []).length) return false;
    if (filter.value === 'nosub' && f.hasExternalSub) return false;
    return true;
  });

  const literalFaceted = applyFacetFilters(quickFiltered, filmFacetSchema, filmFacetState.value);
  let faceted = literalFaceted;
  const qStr = String(filmFacetState.value?.query || '').trim();
  if (qStr.length >= 3 && semanticFilmHits.value.size > 0) {
    const literalIds = new Set(literalFaceted.map(x => String(x.id)));
    const nonQueryState = { ...filmFacetState.value, query: '' };
    const eligiblePool = applyFacetFilters(quickFiltered, filmFacetSchema, nonQueryState);
    const minScore = literalFaceted.length < 10 ? 1 : 35;
    const semExtras = [];
    for (const cand of eligiblePool) {
      if (literalIds.has(String(cand.id))) continue;
      const hit = getFilmSemanticHit(cand);
      if (hit && (hit.scorePct || 0) >= minScore) {
        semExtras.push({ cand, score: hit.scorePct || 0 });
      }
    }
    semExtras.sort((a, b) => b.score - a.score);
    if (semExtras.length) {
      const sortedLit = (filmFacetState.value?.sort && filmFacetState.value.sort !== 'match')
        ? sortFacetItems([...literalFaceted], filmFacetSchema, filmFacetState.value)
        : [...literalFaceted].sort((a, b) => (matchPctForMode(a) - matchPctForMode(b)) * (filmFacetState.value?.sortDir === 'asc' ? 1 : -1));
      return [...sortedLit, ...semExtras.map(x => x.cand)];
    }
  }

  if (filmFacetState.value?.sort && filmFacetState.value.sort !== 'match') {
    return sortFacetItems(faceted, filmFacetSchema, filmFacetState.value);
  }
  const dir = filmFacetState.value?.sortDir === 'asc' ? 1 : -1;
  faceted.sort((a, b) => {
    const aDl = getActiveMediaDownload('film', a) ? 1 : 0;
    const bDl = getActiveMediaDownload('film', b) ? 1 : 0;
    if (aDl !== bDl) return bDl - aDl;
    return (matchPctForMode(a) - matchPctForMode(b)) * dir;
  });
  return faceted;
});

async function saveEngine() {
  if (savingCinema.value || !cinemaChanges.value) return;
  const delta = cloneSettings(cinemaDelta.value);
  const external = ['visualProfile','textureFormat','hdrDisplayNits','hdrOsdBrightness','hdrPreferDoVi',
    'colorHex','fontSize','audioSyncDelayMs','audioTarget','autoDownload','copyLanguagesToMpc'];
  const changes = Object.entries(delta).flatMap(([key, value]) => {
    const old = cinemaBase.value[key];
    if (key === 'outputRoles') return Object.entries(value)
      .filter(([role, id]) => id !== old[role])
      .map(([role, id]) => cinemaRoles[role] + ' · ' + endpointName(old[role]) + ' → ' + endpointName(id));
    if (key === 'copyLanguagesToMpc') return ['Copy current language preferences to MPC-HC'];
    const label = key.replace(/[A-Z]/g, c => ' ' + c.toLowerCase());
    return [(external.includes(key) ? 'MPC-HC · ' : 'UCC · ') + label + ' · ' + old + ' → ' + value];
  });
  const hardware = Object.keys(delta).some(k => external.includes(k));
  if (delta.visualProfile) changes.push('MPC-HC · scaling, dithering and pre/post shaders will change as a group.');
  if (delta.audioTarget) changes.push('MPC-HC · AC-3, E-AC-3, TrueHD and DTS bitstream flags change together.');
  if (!await askConfirm({
    title: hardware ? 'Review permanent player settings' : 'Review UCC playback preferences',
    message: changes.join('\n'), confirmLabel: 'Save changes', hue: 'teal'
  })) return;
  savingCinema.value = true;
  try {
    const r = await api('/api/cinema/settings', delta);
    if (!r?.ok) return notify(r?.message || 'No settings saved.', true);
    const latest = await api('/api/cinema/settings');
    const before = wave4DefaultSecSub.value;
    readCinemaForm(latest, before);
    const mismatched = Object.keys(delta).filter(k => k !== 'copyLanguagesToMpc' &&
      JSON.stringify(cinemaBase.value?.[k]) !== JSON.stringify(delta[k]));
    if (!latest || mismatched.length) return notify('Could not confirm all changes. Check ' + (mismatched.join(', ') || 'Cinema settings'), true);
    notify(r.message);
  } catch (e) { notify(e.message || 'Check the current player settings before retrying.', true); }
  finally { savingCinema.value = false; }
}

async function batchFetchMissingSubs() {
  const missing = store.films.filter(f => !f.hasExternalSub && f.filePath);
  if (!missing.length) { notify('All films already have external .SRT subtitles!'); return; }
  const targets = missing.map(f => ({ filePath: f.filePath, imdbId: f.imdbId || '' }));
  batchSubBusy.value = true;
  try {
    notify(`Batch-fetching ${cinForm.value.preferredSubLang.toUpperCase()} subtitles for ${targets.length} film(s)...`);
    const r = await api('/api/cinema/subpatch-batch', { items: targets, lang: cinForm.value.preferredSubLang, maxCount: targets.length });
    notify(r.message, !r.ok);
    if (r?.downloaded > 0) loadFilms(true, false);
  } catch (err) {
    notify(err?.message || 'Batch subtitle fetch failed.', true);
  } finally {
    batchSubBusy.value = false;
  }
}

async function saveDiaryRow(f) {
  const r = await api('/api/cinema/review', {
    id: f.id,
    isWatched: !!f.isWatched,
    wifeScore: Number(f.wifeScore) || 0,
    husbandScore: Number(f.husbandScore) || 0,
    notes: f.notes || ''
  });
  if (r?.ok) {
    f.coupleScore = r.coupleScore;
    f.lastWatched = r.lastWatched;
  }
  notify(r.message, !r.ok);
}

async function confirmQuickDelete(mode) {
  const f = quickDeleteFilm.value;
  if (!f) return;
  quickDeleteBusy.value = true;
  try {
    const r = await api('/api/cinema/delete', {
      id: f.id,
      path: mode === 'folder' ? f.folderPath : f.filePath,
      filePath: f.filePath,
      mode
    });
    notify(r.message, !r.ok);
    if (r?.ok) {
      store.films = store.films.filter(x => x.id !== f.id);
      quickDeleteFilm.value = null;
    }
  } catch (err) {
    notify(err?.message || 'Could not delete film.', true);
  } finally {
    quickDeleteBusy.value = false;
  }
}

async function toggleFlag(f, flag, ev) {
  ev?.stopPropagation();
  const r = await api('/api/cinema/user-state', { id: f.id, flag });
  if (flag === 'watchlist') f.isWatchlist = !!r.isWatchlist;
  else f.isWatched = !!r.isWatched;
  notify(r.message, !r.ok);
}

async function playFilm(path, profile = 'Auto', player = 'SmartCinema') {
  if (!(await confirmPlayback(player))) return;
  const r = await api('/api/cinema/play', { confirmWindowsMix: needsWindowsMix(player), path, profile, player });
  notify(r.message, !r.ok);
}

async function mediaAct(action, extra = {}) {
  const r = await api('/api/cinema/media', { action, ...extra });
  notify(r.message, !r.ok);
  loadDashboard(false);
}

async function ytDownload(dest) {
  if (!ytUrl.value.trim()) return;
  notify('Downloading 4K MKV via yt-dlp + FFmpeg 9.1...');
  store.consoleOpen = true;
  const r = await api('/api/cinema/media', { action: 'downloadUrlYtDlp', url: ytUrl.value.trim(), dest });
  notify(r.message, !r.ok);
  if (dest === 'films') loadFilms(true, false);
}

function spinRoulette() {
  // Strictly restrict Movie Roulette to locally downloaded films with a real filePath (never _isAddedOnly placeholders!)
  const localOnly = filteredFilms.value.filter(f => !f._isAddedOnly && !!f.filePath);
  const unwatchedWl = store.films.filter(f => f.isWatchlist && !f.isWatched && !!f.filePath);
  let pool = localOnly.filter(f => !f.isWatched);
  if (filter.value === 'all' && unwatchedWl.length >= 2) pool = unwatchedWl;
  if (!pool.length) pool = localOnly;
  if (!pool.length) { notify('No downloaded local films in current filter!', true); return; }
  rouletteWinner.value = pool[Math.floor(Math.random() * pool.length)];
}
const AvDesk = defineAsyncComponent(() => import('../components/AvDesk.vue'));
</script>

<template>
  <section ref="cinemaRootRef" class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Movies ({{ store.films.length + addedOnlyFilms.length }}) — Library, Editions &amp; Discover</h1>
        <p class="section-desc">{{ store.films.length }} Local Vault • {{ addedOnlyFilms.length }} Added (Not Downloaded) — Per-Film 35mm/4K Shaders, Resume Playback &amp; built-in Discover &amp; Acquire.</p>
      </div>
      <div class="btn-row">
        <AvDesk kind="film" />
        <button class="btn btn-gold" :class="subTab === 'library' ? 'tab-active' : 'tab-idle'" @click="subTab = 'library'">
          <BreezeIcon name="film" :size="13" /> Library ({{ store.films.length + addedOnlyFilms.length }})
        </button>
        <button class="btn btn-indigo" :class="subTab === 'discover' ? 'tab-active' : 'tab-idle'" @click="subTab = 'discover'">
          <BreezeIcon name="compass" :size="13" /> Discover &amp; Acquire
        </button>
        <button class="btn btn-emerald" @click="subTab = 'library'; showDiary = !showDiary">
          {{ showDiary ? '✕ Hide Diary' : `Watched Diary (${watchedFilmsList.length})` }}
        </button>
        <button class="btn btn-pink" @click="setViewPref('brain', 'subTab', 'diary'); switchTab('tab-brain')">Films + TV Diary</button>
        <button class="btn btn-pink" @click="spinRoulette">Roulette</button>
        <button
          class="btn btn-cyan"
          :class="liveRemoteBarOpen ? 'tab-active' : 'tab-idle'"
          @click="subTab = 'library'; liveRemoteBarOpen = !liveRemoteBarOpen; if (liveRemoteBarOpen) checkLiveCinemaPlayer(true)"
        >
          <BreezeIcon name="radio" :size="13" /> Live Remote &amp; 2-Way Sync
        </button>
        <button class="btn btn-gold" @click="mediaAct('launchKodi')">Kodi</button>
        <button
          v-if="store.customization?.state?.endpoints?.mediaServerEnabled !== false"
          class="btn"
          :class="store.dash?.flags?.jellyfinRunning ? 'btn-rose' : 'btn-emerald'"
          @click="mediaAct(store.dash?.flags?.jellyfinRunning ? 'stopJellyfin' : 'startJellyfin')"
        >
          {{ store.dash?.flags?.jellyfinRunning ? `Stop ${store.customization?.state?.endpoints?.mediaServerName || 'Jellyfin'}` : `Start ${store.customization?.state?.endpoints?.mediaServerName || 'Jellyfin'}` }}
        </button>
      </div>
    </div>

    <CloudDiscoveryView v-if="subTab === 'discover'" section="films" :embedded="true" />

    <template v-else>
    <!-- LIVE SOLO PLAYER IPC REMOTE + KODI & JELLYFIN 2-WAY WATCHED/RESUME SYNC BAR -->
    <div v-if="liveRemoteBarOpen" class="card accent-cyan" style="margin-bottom:14px;padding:11px 14px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          <BreezeIcon name="tv" :size="15" />
          <strong style="font-size:13.2px;">Live Player Remote &amp; Jellyfin / Kodi 2-Way Sync</strong>
          <span v-if="livePlayerState?.active" class="badge badge-emerald">
            {{ String(livePlayerState.player || 'player').toUpperCase() }} • {{ livePlayerState.paused ? 'PAUSED' : 'PLAYING' }}
            <template v-if="livePlayerState.positionFormatted"> • {{ livePlayerState.positionFormatted }} / {{ livePlayerState.durationFormatted || '—' }}</template>
          </span>
          <span v-else-if="livePlayerState" class="badge badge-teal">Player Idle</span>
          <span v-if="livePlayerState?.active && livePlayerState.filename" style="font-size:11.5px;color:var(--text-muted);max-width:260px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">
            {{ livePlayerState.filename }}
          </span>
        </div>
        <button class="btn btn-sm btn-rose" @click="liveRemoteBarOpen = false" title="Close Remote Bar">
          <BreezeIcon name="x" :size="12" />
        </button>
      </div>

      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
          <button class="btn btn-sm btn-cyan" :disabled="livePlayerBusy" @click="checkLiveCinemaPlayer(false)">
            <BreezeIcon name="refresh" :size="11" /> {{ livePlayerBusy ? 'Probing…' : 'Check Live Player' }}
          </button>
          <template v-if="livePlayerState?.active">
            <button class="btn btn-sm btn-emerald" :disabled="livePlayerBusy" @click="sendLivePlayerControl('toggle_pause', '')">
              <BreezeIcon :name="livePlayerState.paused ? 'play' : 'pause'" :size="11" /> Play/Pause
            </button>
            <button class="btn btn-sm btn-teal" :disabled="livePlayerBusy" @click="sendLivePlayerControl('seek_relative', '-10')">-10s</button>
            <button class="btn btn-sm btn-teal" :disabled="livePlayerBusy" @click="sendLivePlayerControl('seek_relative', '10')">+10s</button>
            <button class="btn btn-sm btn-indigo" :disabled="livePlayerBusy" @click="sendLivePlayerControl('nudge_sub_delay', '-0.1')">Sub -0.1s</button>
            <button class="btn btn-sm btn-indigo" :disabled="livePlayerBusy" @click="sendLivePlayerControl('nudge_sub_delay', '0.1')">Sub +0.1s</button>
            <button class="btn btn-sm btn-gold" :disabled="livePlayerBusy" @click="sendLivePlayerControl('shader_preset', 'fsrcnnx')">
              <BreezeIcon name="sparkles" :size="11" /> 4K FSRCNNX
            </button>
          </template>
        </div>

        <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
          <button class="btn btn-sm btn-gold" :disabled="mediaSyncBusy" @click="syncKodiTwoWay">
            <BreezeIcon name="refresh" :size="11" /> Sync Kodi 2-Way
          </button>
          <button class="btn btn-sm btn-amber" :disabled="mediaSyncBusy" @click="triggerKodiScan">Kodi Scan</button>
          <button class="btn btn-sm btn-emerald" :disabled="mediaSyncBusy" @click="syncJellyfinTwoWay">
            <BreezeIcon name="refresh" :size="11" /> Sync Jellyfin 2-Way
          </button>
          <button class="btn btn-sm btn-teal" :disabled="mediaSyncBusy" @click="triggerJellyfinRefresh">Refresh Jellyfin</button>
          <button class="btn btn-sm btn-indigo" @click="showJellyfinKeyCfg = !showJellyfinKeyCfg">
            <BreezeIcon name="settings" :size="11" /> Jellyfin Key
          </button>
        </div>
      </div>

      <div v-if="showJellyfinKeyCfg" class="btn-row" style="margin-top:8px;padding-top:8px;border-top:1px solid var(--border-subtle);gap:6px;flex-wrap:wrap;">
        <input
          v-model="jellyfinApiKeyDraft"
          type="password"
          class="input"
          style="flex:1;min-width:220px;padding:4px 8px;font-size:12px;"
          placeholder="Paste Jellyfin API Key (Dashboard -> API Keys) for 2-way watched &amp; resume sync…"
          @keydown.enter="saveJellyfinApiKey"
        />
        <button class="btn btn-sm btn-emerald" :disabled="mediaSyncBusy || !jellyfinApiKeyDraft.trim()" @click="saveJellyfinApiKey">
          <BreezeIcon name="save" :size="11" /> Save Jellyfin API Key
        </button>
      </div>
    </div>

    <GlassStudioRibbon
      ribbon-id="cinema_engine_studio"
      title="Playback, subtitles &amp; streaming"
      icon="film"
      hue="teal"
      :default-open="false"
      :pills="[
        { text: cinForm.cinemaPlayer === 'mpv' ? 'mpv' : 'MPC-HC64', cls: 'badge-teal' },
        { text: `Sub: ${(cinForm.preferredSubLang || 'en').toUpperCase()}`, cls: 'badge-cyan' },
        { text: 'MPC-HC · ' + cinForm.hdrDisplayNits + ' nits', cls: 'badge-gold' }
      ]"
    >
    <div class="grid-2">
      <div class="card accent-gold">
        <div class="card-title"><span>Instant 4K HDR Video / Trailer Streamer &amp; Downloader (yt-dlp + FFmpeg 9.1)</span></div>
        <div class="card-sub">Paste any YouTube, trailer, or video URL to stream live in MPC-HC64 4K HDR + HeSuVi, or save MKV directly to your film library.</div>
        <div class="btn-row" style="margin-bottom:10px;">
          <input type="text" class="input" v-model="ytUrl" placeholder="https://www.youtube.com/watch?v=..." style="flex:1;" />
        </div>
        <div class="btn-row">
          <button class="btn btn-gold" @click="mediaAct('streamUrlMpc', { url: ytUrl.trim() })">Stream Live in MPC-HC64 4K HDR</button>
          <button class="btn btn-cyan" @click="ytDownload('films')">Download 4K MKV to {{ store.dash?.profile?.primaryFilmDir || 'Films Folder' }}</button>
          <button class="btn btn-gold" @click="ytDownload('downloads')">Save to Downloads</button>
        </div>
        <div v-if="store.customization?.state?.endpoints?.mediaServerEnabled !== false && store.dash?.network" style="margin-top:10px;font-size:12px;color:var(--text-muted);">
          <strong>{{ store.dash?.profile?.tvDisplayLabel || 'TV' }} {{ store.customization?.state?.endpoints?.mediaServerName || 'Jellyfin' }} URL:</strong>
          {{ store.customization?.state?.endpoints?.mediaServerUrl || `http://${store.dash.network.lanIp}:8096` }}
        </div>
      </div>

      <div class="card accent-teal">
        <div class="card-title"><span>Playback preferences · Movies and TV</span></div>
        <div class="grid-2" style="grid-template-columns:1fr 1fr;gap:10px;margin-bottom:10px;">
          <div>
            <div class="setting-hint">Playback Engine</div>
            <select class="select" v-model="cinForm.cinemaPlayer" style="width:100%;">
              <option value="mpv">mpv · Per-title picture &amp; sound</option>
              <option value="mpchc">MPC-HC64 + MPC-VR (Jinc2m Fallback)</option>
            </select>
          </div>
          <div>
            <div class="setting-hint">mpv · Upscaling when needed</div>
            <select class="select" v-model="cinForm.mpvUpscaler" style="width:100%;">
              <option value="FSRCNNX_x2_16-0-4-1">FSRCNNX ×2 when installed · D3D11</option>
              <option value="ArtCNN_C4F32">ArtCNN when installed · Vulkan</option>
              <option value="EWA_Lanczos">EWA Lanczos</option>
            </select>
          </div>
          <div>
            <div class="setting-hint">MPC-HC64 Shader Profile</div>
            <select class="select" v-model="cinForm.visualProfile" style="width:100%;">
              <option value="Reference35mm">Reference 35mm (Preserve Grain)</option>
              <option value="Restoration4K">4K Restoration (SuperRes + Deband)</option>
            </select>
          </div>
          <div>
            <div class="setting-hint">MPC-HC · Precision and target nits</div>
            <div class="btn-row">
              <select class="select" v-model.number="cinForm.textureFormat">
                <option :value="16">16-Bit Float (FP16)</option>
                <option :value="10">10-Bit Integer</option>
              </select>
              <input type="number" class="input" v-model.number="cinForm.hdrDisplayNits" step="50" style="width:76px;" />
            </div>
          </div>
          <div>
            <div class="setting-hint">MPC-HC · Subtitle color and size</div>
            <div class="btn-row">
              <input type="color" v-model="cinForm.colorHex" style="width:30px;height:28px;border:none;background:none;cursor:pointer;" />
              <button class="btn btn-sm btn-gold" @click="cinForm.colorHex = '#c8c8c8'">Silver</button>
              <button class="btn btn-sm btn-gold" @click="cinForm.colorHex = '#fff1cc'">Cream</button>
              <input type="number" class="input" v-model.number="cinForm.fontSize" style="width:56px;" />
            </div>
          </div>
          <div>
            <div class="setting-hint">MPC-HC · Subtitle level and HDMI</div>
            <div class="btn-row">
              <select class="select" v-model.number="cinForm.hdrOsdBrightness">
                <option :value="1">Medium</option>
                <option :value="2">Dim</option>
                <option :value="0">Bright White</option>
              </select>
              <select class="select" v-model="cinForm.audioTarget">
                <option value="Desk">Decode to PCM</option>
                <option value="TV">Bitstream to decoder</option>
              </select>
            </div>
          </div>
        </div>
        <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;gap:6px;margin-top:6px;">
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;">
            <span>Default Audio:</span>
            <select class="select" v-model="cinForm.preferredAudioLang" style="padding:3px 6px;font-size:11.5px;">
              <option v-for="l in SUB_LANGS" :key="l.code" :value="l.code">{{ l.label }}</option>
            </select>
          </label>
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;">
            <span>2nd:</span>
            <select class="select" v-model="cinForm.secondaryAudioLang" style="padding:3px 6px;font-size:11.5px;">
              <option v-for="l in SUB_LANGS" :key="l.code" :value="l.code">{{ l.label }}</option>
            </select>
          </label>
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;" title="Applies globally to Films &amp; TV Series (overridable per title)">
            <span>Text Mode:</span>
            <select class="select" v-model="cinForm.subtitlesMode" style="padding:3px 6px;font-size:11.5px;">
              <option value="auto">Auto / On</option>
              <option value="off">Off</option>
            </select>
          </label>
        </div>
        <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;gap:6px;margin-top:6px;">
          <span class="card-sub">For mpv, set SDR → HDR, peak brightness and audio delay per display in Picture &amp; sound. Auto preserves SDR.</span>
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;">
            <span>Default Sub:</span>
            <select class="select" v-model="cinForm.preferredSubLang" style="padding:3px 6px;font-size:11.5px;">
              <option v-for="l in SUB_LANGS" :key="l.code" :value="l.code">{{ l.label }}</option>
            </select>
          </label>
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;">
            <span>2nd:</span>
            <select class="select" v-model="cinForm.secondarySubLang" style="padding:3px 6px;font-size:11.5px;">
              <option v-for="l in SUB_LANGS" :key="l.code" :value="l.code">{{ l.label }}</option>
            </select>
          </label>
        </div>
        <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;gap:8px;margin-top:8px;">
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;" title="Default top/secondary bilingual subtitle language in mpv (--secondary-sid)">
            <span>Default Secondary Sub (Dual-Sub):</span>
            <select class="select" v-model="wave4DefaultSecSub" style="padding:3px 6px;font-size:11.5px;">
              <option value="off">Off (Single Subtitle)</option>
              <option v-for="l in SUB_LANGS" :key="`dual-${l.code}`" :value="l.code">{{ l.label }}</option>
            </select>
          </label>
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;" title="MPC-HC audio lip-sync delay offset in milliseconds (negative = advance audio, positive = delay audio)">
            <span>MPC-HC · Audio delay (ms)</span>
            <input type="number" step="25" min="-5000" max="5000" class="input" v-model.number="cinForm.audioSyncDelayMs" style="width:78px;padding:3px 6px;font-size:11.5px;" />
          </label>
        </div>
        <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;gap:8px;margin-top:8px;">
          <label style="font-size:12px;display:flex;align-items:center;gap:6px;cursor:pointer;"><input type="checkbox" v-model="cinForm.hdrPreferDoVi" /> MPC-HC · Prefer Dolby Vision RPU</label>
          <label style="font-size:12px;display:flex;align-items:center;gap:6px;cursor:pointer;"><input type="checkbox" v-model="cinForm.autoDownload" /> MPC-HC · Auto-download subtitles</label>
          <label style="font-size:12px;display:flex;align-items:center;gap:6px;cursor:pointer;"><input type="checkbox" v-model="cinForm.autoFetchSubOnPlay" /> Search for missing subtitles online at play</label>
          <label style="font-size:12px;"><input type="checkbox" v-model="cinForm.translateMissingSubtitles" /> Allow subtitle text to be sent for online translation if a language is missing</label>
          <label style="font-size:12px;"><input type="checkbox" v-model="syncMpc" /> Copy language order to MPC-HC</label>
        </div>
        <div class="btn-row" style="align-items:end;flex-wrap:wrap;gap:8px;margin-top:12px;">
          <div style="width:100%" class="card-sub">TV playback outputs for this PC · A two-output scene mirrors all sound on its first device until the film closes. Windows defaults stay unchanged.</div>
          <label v-for="(label, role) in cinemaRoles" :key="role" style="display:grid;min-width:145px;flex:1;gap:4px;font-size:12px;">
            {{ label }}
            <select class="select" v-model="cinForm.outputRoles[role]" style="max-width:100%;width:100%;">
              <option value="">Auto · unique match</option>
              <option v-if="cinForm.outputRoles[role] && !cinemaDevices.some(d => d.id === cinForm.outputRoles[role])" :value="cinForm.outputRoles[role]" disabled>Saved device offline</option>
              <option v-for="d in cinemaDevices" :key="d.id" :value="d.id">{{ d.name }} · {{ d.channels }} ch{{ d.muted ? ' · muted' : '' }}</option>
            </select>
          </label>
          <button class="btn btn-sm" @click="refreshCinemaDevices">Refresh outputs</button>
          <button class="btn btn-sm btn-emerald" :disabled="savingCinema || !cinemaChanges" @click="saveEngine">{{ savingCinema ? 'Verifying…' : 'Review changes (' + cinemaChanges + ')' }}</button>
        </div>
      </div>
    </div>
    </GlassStudioRibbon>

    <!-- WATCHED FILMS COUPLE DIARY (SCORES + NOTES + QUICK EDIT/DELETE) -->
    <div v-if="showDiary" class="card accent-emerald" style="margin-bottom:16px;">
      <div class="card-title">
        <span>Watched Films Diary ({{ watchedFilmsList.length }} Films — Wife &amp; Husband Scores + Notes)</span>
        <button class="btn btn-sm btn-rose" @click="showDiary = false">✕ Close</button>
      </div>
      <div v-if="!watchedFilmsList.length" style="font-size:12.5px;color:var(--text-muted);padding:10px 0;">
        No films marked watched yet — click <strong>✓</strong> on any poster or open a film to log Wife's Score, Husband's Score &amp; Notes!
      </div>
      <div v-else style="max-height:360px;overflow-y:auto;display:flex;flex-direction:column;gap:8px;padding-right:4px;">
        <div v-for="wf in watchedFilmsList" :key="wf.id" style="display:flex;gap:12px;align-items:center;background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:10px;padding:8px 10px;flex-wrap:wrap;">
          <img :src="filmPosterUrl(wf)" style="width:42px;height:62px;object-fit:cover;border-radius:6px;cursor:pointer;" @click="store.filmDossierId = wf.id" />
          <div style="flex:1;min-width:210px;">
            <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
              <strong data-no-i18n style="font-size:13.5px;color: var(--text-main);cursor:pointer;" @click="store.filmDossierId = wf.id">{{ wf.title }} {{ wf.year ? `(${wf.year})` : '' }}</strong>
              <span v-if="wf.coupleScore > 0" class="badge badge-purple">Couple {{ wf.coupleScore }}/10</span>
              <span v-if="wf.lastWatched" style="font-size:10.5px;color:var(--text-muted);">{{ wf.lastWatched }}</span>
            </div>
            <input type="text" class="input" v-model="wf.notes" placeholder="Film notes..." style="width:100%;margin-top:5px;padding:4px 8px;font-size:12px;" />
          </div>
          <div class="btn-row" style="gap:6px;">
            <label style="font-size:11.5px;">W <input type="number" min="0" max="10" class="input" v-model.number="wf.wifeScore" style="width:46px;padding:3px 5px;" /></label>
            <label style="font-size:11.5px;">H <input type="number" min="0" max="10" class="input" v-model.number="wf.husbandScore" style="width:46px;padding:3px 5px;" /></label>
            <button class="btn btn-sm btn-emerald" @click="saveDiaryRow(wf)">Save</button>
            <button class="btn btn-sm btn-rose" title="Delete film to Recycle Bin" @click="quickDeleteFilm = wf">Del</button>
          </div>
        </div>
      </div>
    </div>

    <UniversalFacetBar
      :schema="filmFacetSchema"
      :items="filmFacetPool"
      :state="filmFacetState"
      :total-filtered="filteredFilms.length"
      :show-enrich="true"
      :external-active-count="cinemaExternalFilterCount"
      default-sort="match"
      default-sort-dir="desc"
      @reset="clearAllCinemaLibraryFilters"
      @enriched="loadFilms(false, false)"
      @changed="shownLimit = 60"
    />

    <div class="btn-row" style="margin-bottom:13px;">
      <button v-for="[val, lbl] in [['all',`All (${store.films.length + addedOnlyFilms.length})`],['added_only',`Added (${addedOnlyFilms.length})`],['last_watched','Last Watched'],['in_progress','Started'],['unstarted','Not Started'],['watched','Finished'],['watchlist','♥ Watchlist'],['mc_must','Metacritic 81+'],['top_imdb','IMDb 8.0+'],['4k','4K UHD'],['hdr','DoVi / HDR'],['35mm','35mm / Criterion'],['alt_cuts',`Editions / Cuts (${altCutCount})`],['nosub','Missing .SRT']]" :key="val" class="chip" :class="[val === 'added_only' || val === 'alt_cuts' ? 'indigo' : 'gold', { active: filter === val }]" @click="filter = val">
        {{ lbl }}
      </button>
      <button
        class="btn btn-sm btn-amber"
        :class="cinemaTotalFilterCount > 0 ? 'tab-active' : 'tab-idle'"
        :disabled="cinemaTotalFilterCount === 0"
        title="Reset all active movie shelf chips, search &amp; facet filters"
        @click="clearAllCinemaLibraryFilters"
      >
        <BreezeIcon name="x" :size="11" /> Clear All Filters{{ cinemaTotalFilterCount > 0 ? ` (${cinemaTotalFilterCount})` : '' }}
      </button>
      <button class="btn btn-sm btn-cyan" :disabled="batchSubBusy" @click="batchFetchMissingSubs">
        {{ batchSubBusy ? 'Fetching...' : `Batch Fetch ${cinForm.preferredSubLang.toUpperCase()} .SRT (${missingSubCount})` }}
      </button>
      <button class="btn btn-sm btn-teal" :class="subAuditOpen ? 'tab-active' : 'tab-idle'" :disabled="subAuditBusy" title="Audit all movie subtitles for wrong movie/TV episode matches (e.g. 48m sub on 162m film), 4-cue forced tracks, 25<->23.976 FPS speed drift &amp; ad spam" @click="scanFilmSubtitleHealth(false)">
        <BreezeIcon name="subtitles" :size="11" /> {{ subAuditBusy ? 'Scanning Subs...' : `Scan & Heal Subtitles${subAuditData?.issueCount ? ` (${subAuditData.issueCount})` : ''}` }}
      </button>
      <button class="btn btn-sm btn-amber" :class="bulkFilmMode ? 'tab-active' : 'tab-idle'" @click="bulkFilmMode = !bulkFilmMode; if (!bulkFilmMode) selectedFilmIds = []">
        {{ bulkFilmMode ? `Bulk Select ON (${selectedFilmIds.length})` : 'Bulk Edit Films' }}
      </button>
      <button class="btn btn-sm btn-gold" @click="loadFilms(true, false)"><BreezeIcon name="refresh" :size="11" /> Rescan SSDs</button>
      <button v-if="store.dash?.profile?.isOwnerRig === true" class="btn btn-sm btn-gold" @click="loadFilms(true, true)">Deep Scan Archive HDD</button>
      <span v-if="store.customization?.state?.profile?.householdMode !== 'solo'" style="display:inline-flex;align-items:center;gap:3px;margin-left:auto;">
        <span style="font-size:11px;color:var(--text-dim);margin-right:3px;">Rank For:</span>
        <button v-for="[mk, ml] in [['couple','Both'],['wife', store.customization?.state?.profile?.partnerUserName || 'Partner'],['husband', store.customization?.state?.profile?.primaryUserName || 'Primary']]" :key="mk" class="btn btn-sm" :class="[mk === 'wife' ? 'btn-pink' : mk === 'husband' ? 'btn-cyan' : 'btn-emerald', store.tasteMode === mk ? 'tab-active' : 'tab-idle']" :title="`Rank film Smart Match % for ${ml}`" @click="store.tasteMode = mk">{{ ml }}</button>
      </span>
    </div>

    <div style="font-size:12px;color:var(--text-muted);margin-bottom:10px;display:flex;justify-content:space-between;align-items:center;">
      <span>Showing <strong>{{ Math.min(shownLimit, filteredFilms.length) }}</strong> of <strong>{{ filteredFilms.length }}</strong> matching films</span>
      <button v-if="filteredFilms.length > shownLimit" class="btn btn-sm btn-gold" @click="shownLimit = filteredFilms.length">
        Show All {{ filteredFilms.length }} Films
      </button>
    </div>

    <!-- 7-LAYER LIBRARY SUBTITLE HEALTH AUDITOR & 1-CLICK AUTO-HEALER -->
    <div v-if="subAuditOpen" class="card accent-teal" style="margin-bottom:14px;padding:12px 14px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          <BreezeIcon name="subtitles" :size="15" />
          <strong style="font-size:13.5px;">7-Layer Library Subtitle Health Auditor &amp; Auto-Healer</strong>
          <template v-if="subAuditData">
            <span class="badge badge-emerald">{{ subAuditData.healthyCount }} Healthy</span>
            <span v-if="subAuditData.brokenOrWrongCount > 0" class="badge badge-rose">{{ subAuditData.brokenOrWrongCount }} Wrong Cut / Forced / Corrupt</span>
            <span v-if="subAuditData.driftOrFormatCount > 0" class="badge badge-amber">{{ subAuditData.driftOrFormatCount }} FPS Drift / Format</span>
            <span v-if="subAuditData.adSpamCount > 0" class="badge badge-indigo">{{ subAuditData.adSpamCount }} Ad-Spam</span>
            <span class="badge badge-cyan">{{ subAuditData.totalScanned }} Scanned ({{ subAuditData.scannedMs }} ms)</span>
          </template>
        </div>
        <div class="btn-row">
          <button
            v-if="subAuditData?.issueCount > 0"
            class="btn btn-sm btn-emerald"
            :disabled="subHealBusy"
            title="Automatically backs up originals to .ucc_sub_bak and heals every mismatched, drifted, or ad-polluted .SRT!"
            @click="healFilmSubtitles(null)"
          >
            <BreezeIcon name="sparkles" :size="11" /> {{ subHealBusy ? 'Auto-Healing Library...' : `1-Click Heal All (${subAuditData.issueCount})` }}
          </button>
          <button class="btn btn-sm btn-cyan" :disabled="subAuditBusy" @click="scanFilmSubtitleHealth(true)">
            <BreezeIcon name="refresh" :size="11" /> Re-Probe Durations
          </button>
          <button class="btn btn-sm btn-rose" @click="subAuditOpen = false"><BreezeIcon name="x" :size="12" /></button>
        </div>
      </div>
      <div v-if="subAuditBusy" style="font-size:12px;color:var(--text-muted);padding:6px 0;">
        Auditing external .SRT / .ASS / .VTT files against exact FFprobe video runtimes, dialogue cue density, PAL/NTSC 25↔23.976 FPS ratios, and injected ad spam...
      </div>
      <div v-else-if="subAuditData && !subAuditData.findings?.length" style="font-size:12.5px;color:var(--text-emerald);padding:4px 0;">
        ✓ All {{ subAuditData.totalScanned }} movie subtitles match their exact film runtime, dialogue density, and framerate!
      </div>
      <div v-else-if="subAuditData?.findings?.length" style="max-height:260px;overflow-y:auto;display:flex;flex-direction:column;gap:6px;padding-right:4px;">
        <div
          v-for="fd in subAuditData.findings"
          :key="fd.srtPath"
          style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:8px;padding:7px 10px;font-size:12px;"
        >
          <div style="min-width:0;flex:1;">
            <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
              <strong data-no-i18n style="cursor:pointer;color:var(--text-main);" @click="openDossierForVideoPath(fd.videoPath)">{{ fd.title }}{{ fd.year ? ` (${fd.year})` : '' }}</strong>
              <span class="badge badge-cyan">{{ fd.lang }}</span>
              <span class="badge" :class="fd.severity === 'critical' ? 'badge-rose' : 'badge-amber'">{{ fd.issueCode }}</span>
              <span style="color:var(--text-muted);font-size:11px;">{{ fd.cueCount }} cues • {{ fd.subSpanMin }}m sub vs {{ fd.videoDurationMin }}m film ({{ fd.coveragePct }}%)</span>
            </div>
            <div style="font-size:11px;color:var(--text-muted);margin-top:2px;">{{ fd.summary }} — <code>{{ fd.srtFileName }}</code></div>
          </div>
          <div class="btn-row" style="gap:5px;">
            <button class="btn btn-sm btn-gold" @click="openDossierForVideoPath(fd.videoPath)">Dossier</button>
            <button class="btn btn-sm btn-emerald" :disabled="subHealBusy" @click="healFilmSubtitles(fd)">
              {{ subHealBusy ? 'Healing...' : '1-Click Heal' }}
            </button>
          </div>
        </div>
      </div>
    </div>

    <div v-if="bulkFilmMode" class="card accent-amber" style="margin-bottom:12px;padding:10px 14px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <div class="btn-row" style="flex-wrap:wrap;">
          <strong style="color:var(--text-amber);">{{ selectedFilmIds.length }} Selected</strong>
          <button class="btn btn-sm btn-cyan" @click="selectAllVisibleFilms">Select Visible</button>
          <button class="btn btn-sm btn-amber" @click="selectedFilmIds = []">Clear</button>
          <button class="btn btn-sm btn-pink" :disabled="bulkFilmBusy" @click="runBulkFilmFlag('watchlist', true)">♥ Watchlist ON</button>
          <button class="btn btn-sm btn-indigo" :disabled="bulkFilmBusy" @click="runBulkFilmFlag('watchlist', false)">Watchlist OFF</button>
          <button class="btn btn-sm btn-emerald" :disabled="bulkFilmBusy" @click="runBulkFilmFlag('watched', true)">✓ Watched ON</button>
          <button class="btn btn-sm btn-teal" :disabled="bulkFilmBusy" @click="runBulkFilmFlag('watched', false)">Unwatched</button>
          <select v-if="filmCollections.length" class="select" v-model="bulkFilmColId" style="padding:3px 7px;font-size:11.5px;">
            <option value="">+ Collection…</option>
            <option v-for="c in filmCollections" :key="c.id" :value="c.id">{{ c.name }}</option>
          </select>
          <button v-if="bulkFilmColId" class="btn btn-sm btn-teal" :disabled="bulkFilmBusy" @click="runBulkFilmAddToCol">Add</button>
        </div>
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" :disabled="batchSubBusy" @click="runBulkFilmSubs">Fetch Subs (Selected)</button>
          <button class="btn btn-sm btn-amber" :disabled="bulkFilmBusy" @click="runBulkFilmMoveToVault">Move Downloads -> Vault</button>
          <button class="btn btn-sm btn-rose" :disabled="bulkFilmBusy" @click="runBulkFilmRecycle">Recycle Selected</button>
        </div>
      </div>
    </div>

    <div v-if="!filmFacetPool.length && !store.dash" class="ucc-shimmer-grid">
      <div v-for="n in 12" :key="n" class="ucc-skeleton-card"></div>
    </div>

    <div v-else class="poster-grid">
      <div
        v-for="f in filteredFilms.slice(0, shownLimit)"
        :key="f.id"
        class="poster-card"
        @mouseenter="setAmbientAura(f._isAddedOnly ? (f.posterUrl || '') : filmPosterUrl(f))"
        @contextmenu.prevent="openFilmQuickMenu($event, f)"
      >
        <div class="poster-wrap" style="cursor:pointer;" @click="bulkFilmMode && !f._isAddedOnly ? toggleFilmSelect(f.id, $event) : (f._isDownloadingOnly ? switchTab('tab-downloads') : (f._isAddedOnly ? (subTab = 'discover') : (store.filmDossierId = f.id)))">
          <div v-if="!f._isAddedOnly && !bulkFilmMode" class="poster-quick-dock" @click.stop>
            <button class="btn btn-sm btn-emerald" title="Play with Experience settings" @click="quickAutoTuneAndLaunch('film', f)"><BreezeIcon name="play" :size="12" /></button>
            <button class="btn btn-sm btn-pink" title="Watch Together With Friends" @click="openWatchOrPlayTogether('film', f)"><BreezeIcon name="users" :size="12" /></button>
            <button class="btn btn-sm btn-indigo" title="Stream Wirelessly to Smart TV" @click="castMediaToSmartTv(f.filePath, f.title, 'video')"><BreezeIcon name="wifi" :size="12" /></button>
            <button class="btn btn-sm btn-cyan" title="Custom Auto-Tune Recipe" @click="openAutoTuneModal('film', f)"><BreezeIcon name="sliders" :size="12" /></button>
          </div>
          <DiscoverFilmPoster v-if="f._isAddedOnly && !f._isDownloadingOnly" :film="f" />
          <img v-else-if="f._isDownloadingOnly && f.posterUrl" class="poster-img" loading="lazy" :src="f.posterUrl" :alt="f.title" />
          <div v-else-if="f._isDownloadingOnly" class="poster-img" style="display:flex;flex-direction:column;align-items:center;justify-content:center;background:linear-gradient(145deg,#121826,#1e293b);padding:14px;text-align:center;">
            <span data-no-i18n style="font-size:13px;font-weight:800;color:#f1f5f9;">{{ f.title }}</span>
            <span v-if="f.year" style="font-size:11px;color:#94a3b8;margin-top:4px;">{{ f.year }}</span>
          </div>
          <img v-else class="poster-img" loading="lazy" :src="filmPosterUrl(f)" :alt="f.title" />
          <IosDownloadOverlay :download="getActiveMediaDownload('film', f)" />
          <div class="poster-overlay-top">
            <div style="display:flex;gap:4px;flex-wrap:wrap;align-items:center;">
              <input v-if="bulkFilmMode && !f._isAddedOnly" type="checkbox" :checked="selectedFilmIds.includes(f.id)" @click.stop="toggleFilmSelect(f.id, $event)" />
              <span
                v-if="getActiveMediaDownload('film', f)"
                class="badge badge-emerald"
                style="cursor:pointer;font-weight:800;"
                title="Click to open Downloads &amp; Queue"
                @click.stop="switchTab('tab-downloads')"
              >{{ formatDownloadingBadge(getActiveMediaDownload('film', f)) }}</span>
              <span v-else-if="f._isAddedOnly" class="badge badge-indigo">Added</span>
              <span v-if="getFilmSemanticHit(f)" class="badge badge-cyan" :title="`Multilingual E5 / Concept Match (${getFilmSemanticHit(f).scorePct}%)`">Semantic Match</span>
              <span v-if="isRecentDl(f.downloadedTs)" class="badge badge-emerald">NEW</span>
              <span v-if="f.driveBadge === 'Downloads'" class="badge badge-amber" title="Sitting in Downloads folder — click Move to transfer to Films vault">Downloads</span>
              <span v-if="f.imdbRating > 0" class="score-pill score-imdb">★ {{ f.imdbRating.toFixed(1) }}</span>
              <MetacriticBadge :score="f.metacriticScore" :reviews="f.metacriticReviews" :url="f.metacriticUrl" />
            </div>
            <div v-if="!f._isAddedOnly" style="display:flex;gap:4px;">
              <button class="poster-icon-btn" :class="{ 'active-heart': f.isWatchlist }" @click="toggleFlag(f, 'watchlist', $event)" title="Watchlist">♥</button>
              <button class="poster-icon-btn" :class="{ 'active-watched': f.isWatched }" @click="toggleFlag(f, 'watched', $event)" title="Watched">✓</button>
            </div>
          </div>
          <div class="poster-gradient-bottom">
            <span class="score-pill score-match" :title="(f.matchReasons || []).join(' • ')">{{ matchPctForMode(f) || 85 }}%</span>
            <span v-if="f.runtimeMin > 0" class="badge badge-cyan">{{ f.runtimeMin }}m</span>
            <span v-if="f.watchStatus === 'in_progress'" class="badge badge-amber">In Progress{{ f.resumeAt ? ' ' + f.resumeAt : '' }}</span>
            <span v-if="f.coupleScore > 0" class="badge badge-purple" :title="`Wife: ${f.wifeScore || '-'}/10 • Husband: ${f.husbandScore || '-'}/10`">C {{ f.coupleScore }}</span>
            <span v-if="f.notes" class="badge badge-emerald" :title="f.notes">Note</span>
            <span v-if="f.is4K" class="badge badge-gold">4K</span>
            <span v-if="f.isHdrOrDoVi" class="badge badge-gold">HDR</span>
            <span v-if="f.editionLabel" class="badge badge-indigo" :title="(f.editions || []).join(' • ')">{{ f.editionLabel }}</span>
            <span v-if="f.certificate" class="badge badge-amber" :title="f.ratingReason || 'US Certification'">{{ f.certificate }}</span>
            <span v-if="f.fsk" class="badge badge-copper" title="German FSK Age Rating">FSK {{ f.fsk }}</span>
            <span v-if="(f.externalSubLangs || []).length" class="badge badge-teal" :title="`Attached external subtitles: ${f.externalSubLangs.join(', ')}`">SUB {{ f.externalSubLangs.slice(0, 2).join('·') }}</span>
            <span v-if="(f.externalDubLangs || []).length" class="badge badge-pink" :title="`Attached external dubbing audio: ${f.externalDubLangs.join(', ')}`">DUB {{ f.externalDubLangs.slice(0, 2).join('·') }}</span>
            <span v-if="f.baseFilmKey && duplicateCutKeys.has(f.baseFilmKey)" class="badge badge-amber" title="Multiple editions/copies of this film exist in your library">Multi-Cut</span>
            <span v-for="lbl in getItemLabels('film', f.id).slice(0, 2)" :key="lbl" class="badge badge-teal">{{ lbl }}</span>
          </div>
        </div>
        <div class="poster-body">
          <div>
            <div class="poster-title" data-no-i18n :title="f.title">{{ f.title }}</div>
            <div class="poster-sub">
              {{ f.year ? f.year + ' • ' : '' }}{{ (f.genres || []).slice(0, 2).join('/') || (f.recommendedProfile === 'Reference35mm' ? '35mm Grain' : '4K SuperRes') }}{{ f.directors?.[0] ? ' • ' + f.directors[0] : '' }}
            </div>
            <div v-if="f.stars?.length" class="poster-cast" style="font-size:10.5px;color:var(--text-cyan);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;margin-top:2px;" :title="f.stars.join(', ')">
              {{ f.stars.slice(0, 3).join(', ') }}
            </div>
          </div>
          <div v-if="f._isAddedOnly" class="btn-row">
            <button v-if="getActiveMediaDownload('film', f)" class="btn btn-sm btn-emerald" style="flex:1;" @click="switchTab('tab-downloads')">
              <BreezeIcon name="download" :size="12" /> {{ formatDownloadingBadge(getActiveMediaDownload('film', f)) }}
            </button>
            <button v-else class="btn btn-sm btn-gold" style="flex:1;" @click="subTab = 'discover'"><BreezeIcon name="download" :size="12" /> Get</button>
            <button v-if="f._savedId" class="btn btn-sm btn-teal" title="Add to Collection / Custom Labels" @click="openCollectionPicker('film', { itemId: f._savedId, title: f.title, subtitle: f.year || 'Film', coverUrl: f.posterUrl || '', source: 'film' })"><BreezeIcon name="tag" :size="12" /></button>
            <button v-if="f._savedId" class="btn btn-sm btn-rose" title="Remove from Library" @click="removeFromSavedLibrary('film', f._savedId)"><BreezeIcon name="x" :size="12" /></button>
          </div>
          <div v-else class="btn-row">
            <button class="btn btn-sm btn-emerald" style="flex:1;" :title="f.resumeAt && f.watchStatus !== 'finished' ? `Resume from ${f.resumeAt} (cross-engine mpv / MPC-HC64)` : 'Play with current picture and sound settings'" @click="quickAutoTuneAndLaunch('film', f)">
              <BreezeIcon name="play" :size="12" /> {{ f.resumeAt && f.watchStatus !== 'finished' ? `Resume` : 'Play' }}
            </button>
            <button class="btn btn-sm btn-indigo" title="Stream Movie Wirelessly to Any Smart TV over Wi-Fi (Zero HDMI Cable Needed!)" @click="castMediaToSmartTv(f.filePath, f.title, 'video')">Wi-Fi</button>
            <button class="btn btn-sm btn-pink" title="Watch Together With Friends (Zero-Download Stream or Dual-Local 4K HDR mpv Sync)" @click="openWatchOrPlayTogether('film', f)"><BreezeIcon name="users" :size="12" /></button>
            <button class="btn btn-sm btn-cyan" title="Play on TV · TV speakers · mpv" @click="playFilm(f.filePath, 'Auto', 'TvSpeakersCinema')"><BreezeIcon name="tv" :size="13" /></button>
            <button class="btn btn-sm btn-purple" title="Play on TV · mirror Windows audio to two headsets · mpv" @click="playFilm(f.filePath, 'Auto', 'CoupleCouchTv')"><BreezeIcon name="headphones" :size="13" /></button>
            <button class="btn btn-sm btn-teal" title="Add to Collection / Custom Labels" @click="openCollectionPicker('film', { itemId: f.id, title: f.title, subtitle: f.year ? String(f.year) : 'Film', coverUrl: filmPosterUrl(f), source: 'film' })"><BreezeIcon name="tag" :size="12" /></button>
            <button v-if="f.driveBadge === 'Downloads'" class="btn btn-sm btn-amber" title="Move from Downloads into Films Library Folder" @click="moveFilmToLibrary(f)">Move</button>
            <button class="btn btn-sm btn-gold" title="Cast, Roles, Notes, Scores & Subtitles" @click="store.filmDossierId = f.id"><BreezeIcon name="info" :size="13" /></button>
            <button class="btn btn-sm btn-rose" title="Delete Film (Recycle Bin)" @click="quickDeleteFilm = f"><BreezeIcon name="trash" :size="13" /></button>
          </div>
        </div>
      </div>
    </div>

    <div v-if="filteredFilms.length > shownLimit" style="margin-top:18px;display:flex;justify-content:center;gap:12px;">
      <button class="btn btn-cyan" @click="shownLimit += 60">Load 60 More Films ({{ shownLimit }} / {{ filteredFilms.length }})</button>
      <button class="btn btn-purple" @click="shownLimit = filteredFilms.length">Show All {{ filteredFilms.length }} Films</button>
    </div>
    <div ref="cinemaScrollSentinel" style="width:100%;height:4px;pointer-events:none;"></div>

    <!-- Quick Safe Delete Confirm Modal -->
    <div v-if="quickDeleteFilm" class="modal-backdrop" @click.self="quickDeleteFilm = null">
      <div class="modal-box" style="max-width:560px;">
        <h3 style="font-size:16px;font-weight:800;color:var(--text-rose);margin-bottom:8px;">Move Film to Windows Recycle Bin?</h3>
          <p style="font-size:13px;margin-bottom:8px;"><strong data-no-i18n>{{ quickDeleteFilm.title }}</strong> ({{ quickDeleteFilm.sizeGb || '?' }} GB)</p>
        <p style="font-size:11.5px;color:var(--text-muted);word-break:break-all;margin-bottom:10px;">{{ quickDeleteFilm.filePath }}</p>
        <div v-if="quickDeleteFilm.hasDedicatedFolder === false" style="font-size:11.5px;color:var(--text-amber);background:var(--amber-dim);border:1px solid var(--amber-border);border-radius:8px;padding:7px 10px;margin-bottom:12px;">
          Standalone file inside shared folder <strong>{{ quickDeleteFilm.folderPath }}</strong> — only this film (and optional matching <code>.srt</code> sidecars) will be moved to Recycle Bin; your library folder stays intact.
        </div>
        <div class="btn-row" style="justify-content:flex-end;flex-wrap:wrap;">
          <button class="btn btn-sm btn-teal" @click="quickDeleteFilm = null">Cancel</button>
          <button class="btn btn-sm btn-amber" :disabled="quickDeleteBusy" @click="confirmQuickDelete('fileOnly')">Delete Video Only</button>
          <button
            v-if="quickDeleteFilm.hasDedicatedFolder === false"
            class="btn btn-sm btn-rose"
            :disabled="quickDeleteBusy"
            @click="confirmQuickDelete('fileAndSidecars')"
          >
            Delete Video + Subtitles
          </button>
          <button
            v-else
            class="btn btn-sm btn-rose"
            :disabled="quickDeleteBusy"
            @click="confirmQuickDelete('folder')"
          >
            Delete Whole Folder
          </button>
        </div>
      </div>
    </div>

    <!-- Movie Roulette Modal -->
    <div v-if="rouletteWinner" class="modal-backdrop" @click.self="rouletteWinner = null">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
          <h3 style="font-size:17px;font-weight:800;">Tonight's Feature Presentation: <span data-no-i18n>{{ rouletteWinner.title }} ({{ rouletteWinner.year }})</span></h3>
          <button class="btn btn-sm btn-rose" @click="rouletteWinner = null" title="Close"><BreezeIcon name="x" :size="12" /></button>
        </div>
        <div style="display:flex;gap:18px;align-items:flex-start;flex-wrap:wrap;">
          <img :src="filmPosterUrl(rouletteWinner)" style="width:165px;aspect-ratio:2/3;object-fit:cover;border-radius:12px;border:2px solid var(--gold);" />
          <div style="flex:1;min-width:240px;">
            <div class="btn-row" style="margin-bottom:10px;">
              <span v-if="rouletteWinner.imdbRating > 0" class="score-pill score-imdb">IMDb ★ {{ rouletteWinner.imdbRating.toFixed(1) }}</span>
              <MetacriticBadge :score="rouletteWinner.metacriticScore" :reviews="rouletteWinner.metacriticReviews" :url="rouletteWinner.metacriticUrl" />
              <span class="score-pill score-match">{{ rouletteWinner.matchPct }}% Match</span>
              <span v-if="rouletteWinner.runtimeMin > 0" class="badge badge-gold">{{ rouletteWinner.runtimeMin }} min</span>
            </div>
            <p style="font-size:13px;color:var(--text-muted);line-height:1.5;margin-bottom:12px;">{{ rouletteWinner.plot || '' }}</p>
            <div class="btn-row" style="flex-wrap:wrap;">
              <button class="btn btn-cyan" @click="playFilm(rouletteWinner.filePath, 'Auto', 'TvSpeakersCinema'); rouletteWinner = null">TV + TV Speakers</button>
              <button class="btn btn-emerald" @click="playFilm(rouletteWinner.filePath, 'Auto', 'TvPlusSpeakersCinema'); rouletteWinner = null">TV + Room speakers · Mirror</button>
              <button class="btn btn-purple" @click="playFilm(rouletteWinner.filePath, 'Auto', 'CoupleCouchTv'); rouletteWinner = null">TV + 2 headphones · Mirror</button>
              <button class="btn btn-gold" @click="quickAutoTuneAndLaunch('film', rouletteWinner); rouletteWinner = null">Play here</button>
              <button class="btn btn-pink" @click="spinRoulette">Spin Again!</button>
            </div>
          </div>
        </div>
      </div>
    </div>
    </template>
  </section>
</template>
