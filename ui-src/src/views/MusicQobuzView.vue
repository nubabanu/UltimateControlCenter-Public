<script setup>
function showExperience(track){
  const t=track || jukebox.album?.tracks?.[jukebox.trackIndex];
  const file=t?.filePath || t?.path || t?.raw?.filePath || t?.raw?.path || '';
  const id=t?.experienceKey || t?.raw?.experienceKey || '';
  if (t && !id && !file) return notify('Choose an available local recording to review its settings.',true);
  window.dispatchEvent(new CustomEvent('ucc-experience',{detail:{kind:'music',id,file,tab:0}}));
}
import { ref, computed, watch, nextTick, onMounted, onUnmounted } from 'vue';
import {
  store, api, notify, ostCoverUrl, universalCoverUrl, setAmbientAura,
  loadMusicOverview, loadUniversalMusic, loadCollections, openCollectionPicker,
  openAutoTuneModal, switchTab,
  isInSavedLibrary, toggleSavedLibrary, removeFromSavedLibrary,
  getActiveMediaDownload, formatDownloadingBadge, getUnmatchedActiveDownloadsForDomain, pollDownloadsBadge
} from '../stores/appStore';
import {
  jukebox, playOstAlbum, openOstAlbumInspector, playRandomOstTrack,
  playUniversalTrack, playCustomMusicAlbum, fmtSec
} from '../composables/useJukebox';
import BreezeIcon from '../components/BreezeIcon.vue';
import IosDownloadOverlay from '../components/IosDownloadOverlay.vue';
import KaraokeLyricsPanel from '../components/KaraokeLyricsPanel.vue';
import MusicImportHub from '../components/MusicImportHub.vue';
import MediaBridgePanel from '../components/MediaBridgePanel.vue';
import Wave6OpenMediaHubPanel from '../components/Wave6OpenMediaHubPanel.vue';
import CloudDiscoveryView from './CloudDiscoveryView.vue';
import UniversalFacetBar from '../components/UniversalFacetBar.vue';
import { QUALITY_TIERS, estimateMbForSeconds, estimateMbForCount, formatSize } from '../utils/musicQuality';
import { useViewPref } from '../utils/viewPrefs';
import { applyFacetFilters, sortFacetItems, createEmptyFacetState, countActiveFilters } from '../utils/facetEngine';
import { buildMusicLocalSchema, buildMusicOstSchema } from '../utils/facetSchemas';

// Top-level tabs: library | search | discover | import | qobuz (optional, only if installed)
const subTab = useViewPref('music', 'subTab', 'library');

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-music') return;
  if (nav.subTab) subTab.value = nav.subTab;
  store.pendingNav = null;
}, { immediate: true });
// Unified Library view modes: albums | songs | artists | saved
const libView = useViewPref('music', 'libView', 'albums');
// Source filter inside My Music: all | downloaded | ost | playlist | lossless
const sourceFilter = useViewPref('music', 'sourceFilter', 'all');
const libSearch = useViewPref('music', 'libSearch', '');
const artistFilter = ref('');
const showHiddenOst = ref(false);
const hiddenOstIds = useViewPref('music', 'hiddenOstIds', []);
const hiddenQobuzIds = useViewPref('music', 'hiddenQobuzIds', []);

const localFacetState = useViewPref('music', 'localFacetState', createEmptyFacetState('title', 'asc'));
const ostFacetState = useViewPref('music', 'ostFacetState', createEmptyFacetState('lossless', 'desc'));
const localFacetSchema = buildMusicLocalSchema();
const ostFacetSchema = buildMusicOstSchema();

const musicLibExternalFilterCount = computed(() =>
  (sourceFilter.value !== 'all' ? 1 : 0) +
  (libSearch.value.trim() ? 1 : 0) +
  (artistFilter.value.trim() ? 1 : 0) +
  (showHiddenOst.value ? 1 : 0)
);
const musicLibTotalFilterCount = computed(() =>
  musicLibExternalFilterCount.value +
  countActiveFilters(ostFacetState.value) +
  countActiveFilters(localFacetState.value)
);

function clearAllMusicLibraryFilters() {
  sourceFilter.value = 'all';
  libSearch.value = '';
  artistFilter.value = '';
  showHiddenOst.value = false;
  ostFacetState.value.query = '';
  ostFacetState.value.facets = {};
  ostFacetState.value.ranges = {};
  ostFacetState.value.advisories = {};
  ostFacetState.value.hideUnknownAdvisory = false;
  ostFacetState.value.sort = 'lossless';
  ostFacetState.value.sortDir = 'desc';
  localFacetState.value.query = '';
  localFacetState.value.facets = {};
  localFacetState.value.ranges = {};
  localFacetState.value.advisories = {};
  localFacetState.value.hideUnknownAdvisory = false;
  localFacetState.value.sort = 'title';
  localFacetState.value.sortDir = 'asc';
  semanticMusicHits.value = new Map();
}

function clearMusicAcquireFilters() {
  uQuery.value = '';
  uMode.value = 'track';
  uSort.value = 'default';
  uResults.value = [];
  uSourceNote.value = '';
}

// Flat OST tracks (loaded lazily once for unified Songs & Artists views)
const ostTracksFlat = ref([]);
const ostTracksLoaded = ref(false);
const ostTracksLoading = ref(false);

// Search & Acquire state
const uQuery = ref('');
const uMode = useViewPref('music', 'uMode', 'track'); // track | album | url
const uQuality = useViewPref('music', 'uQuality', 'flac');
const uTargetCol = useViewPref('music', 'uTargetCol', '');
const uSearching = ref(false);
const uResults = ref([]);
const uSort = useViewPref('music', 'uSort', 'default'); // default | year_desc | year_asc | title | artist | duration
const uSourceNote = ref('');
const uJobs = ref([]);
const uActiveCount = ref(0);
let pollTimer = null;

// Optional Qobuz state (confined to Qobuz tab!)
const qobuzSearch = ref('');
const qobuzTracksModal = ref(null);
const analyzeBusy = ref(false);
const analyzeStatus = ref(null);
let analyzeTimer = null;

function isRecentDl(ts) {
  return Number(ts || 0) >= Math.floor(Date.now() / 1000) - 7 * 86400;
}

async function pollAnalyzeStatus() {
  try {
    const r = await api('/api/metadata/status');
    analyzeStatus.value = r || null;
    analyzeBusy.value = !!r?.running;
    if (r?.running && !analyzeTimer) {
      analyzeTimer = setInterval(pollAnalyzeStatus, 2500);
    } else if (!r?.running && analyzeTimer) {
      clearInterval(analyzeTimer);
      analyzeTimer = null;
      await Promise.all([loadUniversalMusic(true), loadMusicOverview(false)]);
    }
  } catch {}
}

async function startGentleAudioAnalyze() {
  const r = await api('/api/metadata/enrich/start', { domain: 'music', maxItems: 0, forceRefresh: false });
  notify(r?.message || 'Started gentle single-threaded audio analysis (1 track at a time, 1.5s cooldown).', !r?.ok);
  await pollAnalyzeStatus();
}

async function stopGentleAudioAnalyze() {
  await api('/api/metadata/enrich/stop', {});
  notify('Stopping audio analysis after current track...');
  await pollAnalyzeStatus();
}

async function retryIncompleteAlbum(album) {
  const r = await api('/api/music/universal/retry-incomplete', { album: album.title, editionKey: album.raw?.editionKey, quality: uQuality.value || 'flac' });
  notify(r?.message || 'Done.', !r?.ok);
  if (r?.ok) {
    localAlbumModal.value = null;
    await Promise.all([pollDownloads(), loadUniversalMusic(true)]);
  }
}

// Modals & Infinite Scroll / Karaoke / Semantic State
const localAlbumModal = ref(null);
const pendingDelete = ref(null); // { kind: 'local-track'|'local-album'|'ost-album'|'ost-track'|'collection'|'saved', ... }
const songLimit = ref(180);
const showKaraokeDrawer = ref(false);
const songsScrollRef = ref(null);
const songsScrollSentinel = ref(null);
let songsObserver = null;

// Multilingual E5-Small / Trilingual Semantic Search State (280ms debounced)
const semanticMusicHits = ref(new Map());
let semMusicTimer = null;
let semMusicSeq = 0;

function normMusicKey(s) {
  return String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, '');
}

function getMusicSemanticHit(item) {
  if (!item || !semanticMusicHits.value.size) return null;
  return semanticMusicHits.value.get(String(item.id))
    || semanticMusicHits.value.get(String(item.itemId || ''))
    || semanticMusicHits.value.get(String(item.albumId || ''))
    || semanticMusicHits.value.get(`title:${normMusicKey(item.title)}`)
    || semanticMusicHits.value.get(`title:${normMusicKey(`${item.artist || ''} ${item.title || ''}`)}`)
    || null;
}

const activeMusicQuery = computed(() => {
  const lq = libSearch.value.trim();
  if (lq) return lq;
  if (libView.value === 'songs') return String(localFacetState.value?.query || '').trim();
  return String(ostFacetState.value?.query || '').trim();
});

watch(activeMusicQuery, (q) => {
  if (semMusicTimer) {
    clearTimeout(semMusicTimer);
    semMusicTimer = null;
  }
  if (q.length < 3) {
    if (semanticMusicHits.value.size) semanticMusicHits.value = new Map();
    return;
  }
  const seq = ++semMusicSeq;
  semMusicTimer = setTimeout(async () => {
    try {
      const r = await api('/api/wave4/semantic/search', { query: q, domain: 'music', topK: 40, limit: 40 });
      if (seq !== semMusicSeq) return;
      const map = new Map();
      for (const h of (r?.hits || [])) {
        if (h?.id) map.set(String(h.id), h);
        if (h?.title) map.set(`title:${normMusicKey(h.title)}`, h);
      }
      semanticMusicHits.value = map;
    } catch {}
  }, 280);
});

function setupSongsInfiniteScroll() {
  if (songsObserver) { songsObserver.disconnect(); songsObserver = null; }
  if (typeof IntersectionObserver === 'undefined' || !songsScrollSentinel.value) return;
  songsObserver = new IntersectionObserver(
    entries => {
      if (entries.some(e => e.isIntersecting) && filteredSongs.value.length > songLimit.value) {
        songLimit.value = Math.min(filteredSongs.value.length, songLimit.value + 250);
      }
    },
    { root: songsScrollRef.value || null, rootMargin: '400px 0px', threshold: 0.01 }
  );
  songsObserver.observe(songsScrollSentinel.value);
}

function onSongsListScroll(ev) {
  const el = ev?.target;
  if (!el || filteredSongs.value.length <= songLimit.value) return;
  if (el.scrollHeight - (el.scrollTop + el.clientHeight) <= 320) {
    songLimit.value = Math.min(filteredSongs.value.length, songLimit.value + 250);
  }
}

watch([libView, songsScrollSentinel], async () => {
  await nextTick();
  setupSongsInfiniteScroll();
});

function clearQobuzTabFilters() {
  qobuzSearch.value = '';
  qobuzTracksModal.value = null;
}

const sortedUResults = computed(() => {
  const arr = [...uResults.value];
  const s = uSort.value;
  if (s === 'default') return arr;
  const yrOf = it => {
    if (Number(it.releaseYear) > 0) return Number(it.releaseYear);
    const m = String(it.releaseDate || it.year || it.title || '').match(/\b(19\d\d|20\d\d)\b/);
    return m ? Number(m[1]) : 0;
  };
  if (s === 'year_asc' || s === 'year_desc') {
    const dir = s === 'year_asc' ? 1 : -1;
    return arr.sort((a, b) => {
      const ya = yrOf(a);
      const yb = yrOf(b);
      if (ya <= 0 && yb > 0) return 1;
      if (yb <= 0 && ya > 0) return -1;
      return (ya - yb) * dir;
    });
  }
  if (s === 'title') return arr.sort((a, b) => String(a.title || '').localeCompare(String(b.title || '')));
  if (s === 'artist') return arr.sort((a, b) => String(a.artist || '').localeCompare(String(b.artist || '')));
  if (s === 'duration') return arr.sort((a, b) => ((b.trackCount || b.durationSec || 0) - (a.trackCount || a.durationSec || 0)));
  return arr;
});

const QUALITY_OPTIONS = QUALITY_TIERS.map(t => ({
  id: t.id,
  label: `${t.label} (~${t.avgSongMb} MB/song)`
}));

const qobuzInstalled = computed(() => !!store.musicOverview?.qobuz?.installed);
const addedMusicItems = computed(() => (store.savedLibrary || []).filter(x => x.domain === 'music'));
const musicCollections = computed(() =>
  (store.collectionsData?.collections || []).filter(c => c.domain === 'music' || c.domain === 'mixed')
);
const localTracks = computed(() => store.universalMusicLibrary?.tracks || []);
const localAlbumsRaw = computed(() => store.universalMusicLibrary?.albums || []);
const ostAlbumsRaw = computed(() => store.musicOverview?.ostLibrary?.albums || []);
const hiddenOstSet = computed(() => new Set(Array.isArray(hiddenOstIds.value) ? hiddenOstIds.value : []));
const hiddenQobuzSet = computed(() => new Set(Array.isArray(hiddenQobuzIds.value) ? hiddenQobuzIds.value : []));

const visibleQobuzPlaylists = computed(() =>
  (store.musicOverview?.qobuz?.playlists || []).filter(pl => !hiddenQobuzSet.value.has(pl.id))
);

// Unified Albums: Downloaded Offline Albums + Custom Playlists + Game OST Albums (Downloaded & Playlists pinned FIRST!)
const unifiedAlbums = computed(() => {
  const list = [];

  for (const la of localAlbumsRaw.value) {
    list.push({
      uid: 'dl_'+(la.editionKey || la.album),
      kind: 'downloaded',
      priority: 0,
      id: la.editionKey || la.album,
      title: la.album,
      artist: la.artist || 'Downloaded Library',
      albumTitle: la.album,
      gameName: la.artist || 'Downloaded Library',
      format: la.primaryFormat || 'FLAC',
      primaryFormat: la.primaryFormat || 'FLAC',
      isLossless: !!la.isLossless,
      trackCount: la.trackCount || 0,
      totalSizeMb: la.totalMb || 0,
      coverUrl: la.coverTrackId ? universalCoverUrl(la.coverTrackId) : '',
      bpm: la.bpm || 0,
      musicalKey: la.musicalKey || '',
      energy: la.energy || 0,
      mood: Array.isArray(la.mood) ? la.mood : [],
      genre: la.genre || '',
      releaseYear: la.releaseYear || 0,
      explicit: la.explicit || '',
      incompleteCount: la.incompleteCount || 0,
      incompleteFiles: la.incompleteFiles || [],
      downloadedTs: la.downloadedTs || 0,
      isExternalFolder: !!la.isExternalFolder,
      raw: la
    });
  }

  for (const col of musicCollections.value) {
    const cnt = (col.items || []).filter(i => i.domain === 'music').length;
    list.push({
      uid: `col_${col.id}`,
      kind: 'playlist',
      priority: 1,
      id: col.id,
      title: col.name,
      artist: 'Custom Album / Playlist',
      albumTitle: col.name,
      gameName: 'Custom Playlist',
      format: 'MIX',
      primaryFormat: 'MIX',
      isLossless: false,
      trackCount: cnt,
      totalSizeMb: 0,
      coverUrl: col.coverUrl || '',
      bpm: 0,
      musicalKey: '',
      energy: 0,
      mood: [],
      incompleteCount: 0,
      color: col.color || 'indigo',
      raw: col
    });
  }

  for (const a of ostAlbumsRaw.value) {
    const isHidden = hiddenOstSet.value.has(a.id);
    if (isHidden && !showHiddenOst.value) continue;
    list.push({
      uid: `ost_${a.id}`,
      kind: 'ost',
      priority: 2,
      id: a.id,
      title: a.albumTitle,
      artist: a.gameName,
      albumTitle: a.albumTitle,
      gameName: a.gameName,
      format: a.primaryFormat || 'OST',
      primaryFormat: a.primaryFormat || 'OST',
      isLossless: !!a.isLossless,
      trackCount: a.trackCount || 0,
      totalSizeMb: a.totalSizeMb || 0,
      coverUrl: ostCoverUrl(a.id),
      bpm: a.bpm || 0,
      musicalKey: a.musicalKey || '',
      energy: a.energy || 0,
      mood: Array.isArray(a.mood) ? a.mood : [],
      genre: a.genre || '',
      releaseYear: a.releaseYear || 0,
      sampleRate: a.sampleRate || 0,
      bitDepth: a.bitDepth || 0,
      bitrateKbps: a.bitrateKbps || 0,
      explicit: a.explicit || '',
      downloadedTs: a.downloadedTs || 0,
      incompleteCount: 0,
      isHidden,
      raw: a
    });
  }

  const unmatchedMusicDls = getUnmatchedActiveDownloadsForDomain('music', list);
  const seenDlAlbums = new Set();
  const dlAlbums = [];
  for (const dl of unmatchedMusicDls) {
    const albTitle = dl.isAlbum ? dl.cleanTitle : (dl.cleanAlbum && dl.cleanAlbum !== 'Singles' ? dl.cleanAlbum : dl.cleanTitle);
    const key = `${(dl.cleanArtist || '').toLowerCase()}::${(albTitle || '').toLowerCase()}`;
    if (seenDlAlbums.has(key)) continue;
    seenDlAlbums.add(key);
    const fmtShort = String(dl.qualityLabel || 'FLAC').split(' ')[0].toUpperCase();
    dlAlbums.push({
      uid: `dl_live_${dl.uid}`,
      kind: 'downloading',
      _isDownloadingOnly: true,
      _activeDl: dl,
      priority: -1,
      id: dl.jobId || dl.uid,
      title: albTitle,
      artist: dl.cleanArtist || 'Downloading Music',
      albumTitle: albTitle,
      gameName: dl.cleanArtist || 'Downloading Music',
      format: fmtShort,
      primaryFormat: fmtShort,
      isLossless: /flac|wav|alac/i.test(fmtShort),
      trackCount: dl.totalTracks || 1,
      totalSizeMb: 0,
      coverUrl: dl.coverUrl || '',
      bpm: 0,
      musicalKey: '',
      energy: 0,
      mood: [],
      incompleteCount: 0,
      isHidden: false,
      raw: dl
    });
  }

  return [...dlAlbums, ...list];
});

const filteredUnifiedAlbums = computed(() => {
  const q = libSearch.value.trim().toLowerCase();
  const af = artistFilter.value.trim().toLowerCase();
  const baseEligible = unifiedAlbums.value.filter(a => {
    const isDlNow = a.kind === 'downloading' || !!getActiveMediaDownload('music', a);
    if (sourceFilter.value === 'downloaded' && a.kind !== 'downloaded' && !isDlNow) return false;
    if (sourceFilter.value === 'ost' && a.kind !== 'ost') return false;
    if (sourceFilter.value === 'playlist' && a.kind !== 'playlist') return false;
    if (sourceFilter.value === 'lossless' && !a.isLossless) return false;
    if (af && a.artist.toLowerCase() !== af) return false;
    return true;
  });

  const base = baseEligible.filter(a => {
    if (q) {
      const moodStr = (a.mood || []).join(' ');
      const hay = `${a.title} ${a.artist} ${a.format} ${a.musicalKey || ''} ${moodStr} ${a.genre || ''}`.toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });

  const literalFiltered = applyFacetFilters(base, ostFacetSchema, ostFacetState.value);
  let merged = literalFiltered;
  const semQ = activeMusicQuery.value;
  if (semQ.length >= 3 && semanticMusicHits.value.size > 0) {
    const seen = new Set(literalFiltered.map(x => x.uid));
    const nonQueryOstState = { ...ostFacetState.value, query: '' };
    const facetEligible = applyFacetFilters(baseEligible, ostFacetSchema, nonQueryOstState);
    const minScore = literalFiltered.length < 10 ? 1 : 35;
    const extras = [];
    for (const cand of facetEligible) {
      if (seen.has(cand.uid)) continue;
      const hit = getMusicSemanticHit(cand);
      if (hit && (hit.scorePct || 0) >= minScore) extras.push({ cand, score: hit.scorePct || 0 });
    }
    extras.sort((a, b) => b.score - a.score);
    if (extras.length) merged = [...literalFiltered, ...extras.map(x => x.cand)];
  }

  // When user chooses any explicit global metric sort (Year, Oldest, Title, Artist, Tracks, Size, BPM, Energy, Downloaded), sort ALL albums together!
  const sk = String(ostFacetState.value?.sort || 'lossless');
  const pinnedDl = merged.filter(x => x.kind === 'downloading' || !!getActiveMediaDownload('music', x));
  const restMerged = merged.filter(x => x.kind !== 'downloading' && !getActiveMediaDownload('music', x));
  if (sk !== 'lossless') {
    return [...pinnedDl, ...sortFacetItems(restMerged, ostFacetSchema, ostFacetState.value)];
  }
  const pinned = sortFacetItems(restMerged.filter(x => x.priority < 2), ostFacetSchema, ostFacetState.value);
  const ostSorted = sortFacetItems(restMerged.filter(x => x.priority === 2), ostFacetSchema, ostFacetState.value);
  return [...pinnedDl, ...pinned, ...ostSorted];
});

// Unified Songs: Downloaded Offline Tracks + All 4,034 Game OST Tracks!
const unifiedSongs = computed(() => {
  const out = [];
  for (const t of localTracks.value) {
    out.push({
      uid: `dl_${t.id}`,
      kind: 'downloaded',
      source: 'local',
      id: t.id,
      itemId: t.id,
      experienceKey: t.experienceKey || '',
      filePath: t.filePath || t.path || '',
      instrumentalPath: t.instrumentalPath || '',
      title: t.title,
      artist: t.artist || 'Unknown Artist',
      album: t.album || 'Singles',
      format: t.format || 'FLAC',
      isLossless: ['FLAC', 'WAV', 'ALAC', 'AIFF'].includes((t.format || '').toUpperCase()),
      sizeMb: t.sizeMb || 0,
      durationSec: t.durationSec || 0,
      coverUrl: t.coverPath ? universalCoverUrl(t.id) : '',
      bpm: t.bpm || 0,
      musicalKey: t.musicalKey || '',
      energy: t.energy || 0,
      mood: Array.isArray(t.mood) ? t.mood : [],
      genre: t.genre || '',
      sampleRate: t.sampleRate || 0,
      bitDepth: t.bitDepth || 0,
      bitrateKbps: t.bitrateKbps || 0,
      downloadedTs: t.downloadedTs || 0,
      isExternalFolder: !!t.isExternalFolder,
      raw: t
    });
  }
  if (sourceFilter.value !== 'downloaded' && sourceFilter.value !== 'playlist') {
    for (const t of ostTracksFlat.value) {
      if (!showHiddenOst.value && hiddenOstSet.value.has(t.albumId)) continue;
      out.push({
        uid: `ost_${t.albumId}_${t.trackIndex}`,
        kind: 'ost',
        source: 'ost',
        id: t.id,
        itemId: t.itemId,
        experienceKey: t.experienceKey || '',
        albumId: t.albumId,
        trackIndex: t.trackIndex,
        filePath: t.filePath || t.path || '',
        title: t.title,
        artist: t.artist || 'Game OST',
        album: t.album || 'Soundtrack',
        format: t.format || 'OST',
        isLossless: !!t.isLossless,
        sizeMb: t.sizeMb || 0,
        durationSec: 0,
        coverUrl: t.hasCover ? ostCoverUrl(t.albumId) : '',
        bpm: t.bpm || 0,
        musicalKey: t.musicalKey || '',
        energy: t.energy || 0,
        mood: Array.isArray(t.mood) ? t.mood : [],
        genre: t.genre || '',
        downloadedTs: t.downloadedTs || 0,
        raw: t
      });
    }
  }
  const unmatchedSongs = getUnmatchedActiveDownloadsForDomain('music', out);
  const dlSongRows = unmatchedSongs.map(dl => {
    const fmtShort = String(dl.qualityLabel || 'FLAC').split(' ')[0].toUpperCase();
    return {
      uid: `dlsong_${dl.uid}`,
      kind: 'downloading',
      _isDownloadingOnly: true,
      _activeDl: dl,
      source: 'downloading',
      id: dl.jobId || dl.uid,
      itemId: dl.jobId || dl.uid,
      filePath: '',
      title: dl.cleanTitle,
      artist: dl.cleanArtist || 'Downloading Music',
      album: dl.cleanAlbum || 'Singles',
      format: fmtShort,
      isLossless: /flac|wav|alac/i.test(fmtShort),
      sizeMb: 0,
      durationSec: 0,
      coverUrl: dl.coverUrl || '',
      bpm: 0,
      musicalKey: '',
      energy: 0,
      mood: [],
      downloadedTs: Math.floor(Date.now() / 1000),
      raw: dl
    };
  });
  return [...dlSongRows, ...out];
});

const filteredSongs = computed(() => {
  const q = libSearch.value.trim().toLowerCase();
  const af = artistFilter.value.trim().toLowerCase();
  const baseEligible = unifiedSongs.value.filter(t => {
    const isDlNow = t.kind === 'downloading' || !!getActiveMediaDownload('music', t);
    if (sourceFilter.value === 'downloaded' && t.kind !== 'downloaded' && !isDlNow) return false;
    if (sourceFilter.value === 'ost' && t.kind !== 'ost') return false;
    if (sourceFilter.value === 'playlist') return false;
    if (sourceFilter.value === 'lossless' && !t.isLossless) return false;
    if (af && t.artist.toLowerCase() !== af) return false;
    return true;
  });

  const base = baseEligible.filter(t => {
    if (q) {
      const hay = `${t.title} ${t.artist} ${t.album} ${t.format} ${t.musicalKey || ''} ${(t.mood || []).join(' ')} ${t.genre || ''}`.toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });

  const literalSongs = applyFacetFilters(base, localFacetSchema, localFacetState.value);
  let filteredSongsAll = literalSongs;
  const semQ = activeMusicQuery.value;
  if (semQ.length >= 3 && semanticMusicHits.value.size > 0) {
    const seen = new Set(literalSongs.map(x => x.uid));
    const nonQueryLocalState = { ...localFacetState.value, query: '' };
    const facetEligible = applyFacetFilters(baseEligible, localFacetSchema, nonQueryLocalState);
    const minScore = literalSongs.length < 10 ? 1 : 35;
    const extras = [];
    for (const cand of facetEligible) {
      if (seen.has(cand.uid)) continue;
      const hit = getMusicSemanticHit(cand);
      if (hit && (hit.scorePct || 0) >= minScore) extras.push({ cand, score: hit.scorePct || 0 });
    }
    extras.sort((a, b) => b.score - a.score);
    if (extras.length) filteredSongsAll = [...literalSongs, ...extras.map(x => x.cand)];
  }

  if (localFacetState.value?.sort === 'downloaded') {
    const dir = localFacetState.value?.sortDir === 'asc' ? 1 : -1;
    return [...filteredSongsAll].sort((a, b) => ((a.downloadedTs || 0) - (b.downloadedTs || 0)) * dir);
  }
  const activeSongRows = filteredSongsAll.filter(x => x.kind === 'downloading' || !!getActiveMediaDownload('music', x));
  const dlSorted = sortFacetItems(filteredSongsAll.filter(x => x.kind === 'downloaded' && !getActiveMediaDownload('music', x)), localFacetSchema, localFacetState.value);
  const ostSorted = sortFacetItems(filteredSongsAll.filter(x => x.kind === 'ost' && !getActiveMediaDownload('music', x)), localFacetSchema, localFacetState.value);
  return [...activeSongRows, ...dlSorted, ...ostSorted];
});

// Unified Artists (Downloaded + Game OSTs)
const unifiedArtists = computed(() => {
  const map = new Map();
  for (const a of unifiedAlbums.value) {
    if (a.kind === 'playlist') continue;
    if (sourceFilter.value === 'downloaded' && a.kind !== 'downloaded') continue;
    if (sourceFilter.value === 'ost' && a.kind !== 'ost') continue;
    if (sourceFilter.value === 'lossless' && !a.isLossless) continue;
    const key = a.artist.toLowerCase();
    if (!map.has(key)) {
      map.set(key, { name: a.artist, kind: a.kind, albums: 0, tracks: 0, sizeMb: 0, coverUrl: a.coverUrl || '' });
    }
    const row = map.get(key);
    row.albums += 1;
    row.tracks += a.trackCount || 0;
    row.sizeMb += a.totalSizeMb || 0;
    if (!row.coverUrl && a.coverUrl) row.coverUrl = a.coverUrl;
    if (a.kind === 'downloaded') row.kind = 'downloaded';
  }
  const q = libSearch.value.trim().toLowerCase();
  return [...map.values()]
    .filter(x => !q || x.name.toLowerCase().includes(q))
    .sort((a, b) => (a.kind === 'downloaded' ? -1 : 1) - (b.kind === 'downloaded' ? -1 : 1) || b.tracks - a.tracks);
});

const totalTrackCount = computed(() => localTracks.value.length + (store.musicOverview?.ostLibrary?.totalTracks || 0));
const totalSizeLabel = computed(() => {
  const mb = (store.universalMusicLibrary?.totalMb || 0) + ((store.musicOverview?.ostLibrary?.totalSizeGb || 0) * 1024);
  return mb >= 1024 ? `${(mb / 1024).toFixed(1)} GB` : `${Math.round(mb)} MB`;
});

async function loadOstTracksFlat(force = false) {
  if (ostTracksLoading.value || (ostTracksLoaded.value && !force)) return;
  ostTracksLoading.value = true;
  try {
    const r = await api('/api/music/ost/tracks');
    if (r?.ok) {
      ostTracksFlat.value = r.tracks || [];
      ostTracksLoaded.value = true;
    }
  } catch {}
  ostTracksLoading.value = false;
}

function setLibView(v) {
  libView.value = v;
  songLimit.value = 180;
  if (v === 'songs' && !ostTracksLoaded.value) loadOstTracksFlat(false);
}

function estimateResultSize(item) {
  if (item.isAlbum) return formatSize(estimateMbForCount(item.trackCount || 10, uQuality.value));
  return formatSize(estimateMbForSeconds((item.durationSec || 0) > 0 ? item.durationSec : 225, uQuality.value));
}

async function pollDownloads() {
  try {
    const r = await api('/api/music/universal/downloads');
    if (r?.ok) {
      const prevActive = uActiveCount.value;
      uJobs.value = r.jobs || [];
      store.musicDownloads = uJobs.value;
      uActiveCount.value = r.activeCount || 0;
      if (prevActive > 0 && uActiveCount.value === 0) {
        await Promise.all([loadUniversalMusic(true), loadCollections(), pollDownloadsBadge()]);
      }
      if (uActiveCount.value > 0 && !pollTimer) pollTimer = setInterval(pollDownloads, 1200);
      else if (uActiveCount.value === 0 && pollTimer) { clearInterval(pollTimer); pollTimer = null; }
    }
  } catch {}
}

onMounted(async () => {
  if (subTab.value === 'qobuz' && !qobuzInstalled.value) subTab.value = 'library';
  await Promise.all([loadUniversalMusic(false), loadCollections(), pollDownloads()]);
  if (libView.value === 'songs') loadOstTracksFlat(false);
  await nextTick();
  setupSongsInfiniteScroll();
});

onUnmounted(() => {
  if (pollTimer) { clearInterval(pollTimer); pollTimer = null; }
  if (analyzeTimer) { clearInterval(analyzeTimer); analyzeTimer = null; }
  if (semMusicTimer) { clearTimeout(semMusicTimer); semMusicTimer = null; }
  if (songsObserver) { songsObserver.disconnect(); songsObserver = null; }
});

function editionTracks(alb) {
  const members=new Set(alb.raw?.trackIds || []);
  if (alb.raw?.editionKey) return localTracks.value.filter(t=>t.editionKey===alb.raw.editionKey);
  return localTracks.value.filter(t=>members.has(t.id));
}
function playUnifiedAlbum(alb) {
  if (alb.kind === 'downloaded') {
    const tracks = editionTracks(alb);
    if (!tracks.length) return;
    playUniversalTrack(tracks[0], tracks, { id: alb.uid, gameName: alb.artist, albumTitle: alb.title, primaryFormat: alb.format, coverUrl: alb.coverUrl });
  } else if (alb.kind === 'playlist') {
    playCustomMusicAlbum(alb.raw, 0);
  } else {
    playOstAlbum(alb.id, 0);
  }
}

function inspectUnifiedAlbum(alb) {
  if (alb.kind === 'downloaded') {
    const tracks = editionTracks(alb);
    localAlbumModal.value = { album: alb, tracks };
  } else if (alb.kind === 'playlist') {
    switchTab('tab-collections');
  } else {
    openOstAlbumInspector(alb.id);
  }
}

function mapSongToJukeboxTrack(s) {
  return {
    experienceKey:s.experienceKey||s.raw?.experienceKey||'',
    id: s.id,
    itemId: s.itemId,
    albumId: s.albumId || '',
    trackIndex: s.trackIndex ?? -1,
    filePath: s.filePath || s.path || s.raw?.filePath || s.raw?.path || '',
    instrumentalPath: s.instrumentalPath || s.raw?.instrumentalPath || '',
    title: s.title,
    artist: s.artist,
    album: s.album,
    format: s.format,
    sizeMb: s.sizeMb || 0,
    source: s.source,
    coverUrl: s.coverUrl || '',
    durationSec: s.durationSec || 0
  };
}

function playSongRow(song) {
  const all = filteredSongs.value;
  let idx = all.indexOf(song);
  if (idx < 0 && song.experienceKey) idx = all.findIndex(t => t.experienceKey === song.experienceKey);
  if (idx < 0 && !song.experienceKey && song.uid) idx = all.findIndex(t => t.uid === song.uid);
  const start = idx >= 60 ? idx - 30 : 0;
  const queue = all.slice(start, start + 120).map(mapSongToJukeboxTrack);
  const chosen = mapSongToJukeboxTrack(song);
  if (idx < 0) queue.unshift(chosen);
  else queue[idx - start] = chosen;
  playUniversalTrack(chosen, queue, { id: 'unified-songs', gameName: song.artist, albumTitle: song.album, primaryFormat: song.format, coverUrl: song.coverUrl });
}

async function openMusicItemFolder(pathOrDir) {
  const target = String(pathOrDir || '').trim();
  if (!target) {
    await openMusicFolder();
    return;
  }
  const r = await api('/api/setup/open-dir', { dir: target });
  notify(r?.message || `Opened ${target}`, !r?.ok);
}

function resolveAlbumFolderPath(alb) {
  if (!alb) return '';
  if (alb.raw?.folderPath) return alb.raw.folderPath;
  if (alb.kind === 'downloaded') {
    const trk = editionTracks(alb)[0];
    if (trk?.filePath) return trk.filePath.replace(/[\\/][^\\/]+$/, '');
  }
  return store.universalMusicLibrary?.libraryDir || '';
}

function hideOstAlbum(id, title) {
  const cur = new Set(Array.isArray(hiddenOstIds.value) ? hiddenOstIds.value : []);
  if (cur.has(id)) {
    cur.delete(id);
    notify(`Unhid '${title}'.`);
  } else {
    cur.add(id);
    notify(`Hidden '${title}' from My Music (click Show Hidden anytime to restore).`);
  }
  hiddenOstIds.value = [...cur];
}

function hideQobuzPlaylist(id, name) {
  const cur = new Set(Array.isArray(hiddenQobuzIds.value) ? hiddenQobuzIds.value : []);
  cur.add(id);
  hiddenQobuzIds.value = [...cur];
  notify(`Hidden Qobuz playlist '${name}'.`);
}

function askDeleteLocalTrack(t) {
  pendingDelete.value = {
    kind: 'local-track',
    id: t.id,
    title: t.title,
    subtitle: `${t.artist || ''} • ${t.album || ''}`.trim()
  };
}

function askDeleteOstTrack(t) {
  pendingDelete.value = {
    kind: 'ost-track',
    albumId: t.albumId,
    trackIndex: t.trackIndex,
    title: t.title,
    subtitle: `${t.artist} • ${t.album}`
  };
}

function askDeleteAlbum(alb) {
  if (alb.kind === 'downloaded') {
    pendingDelete.value = {
      kind: 'local-album',
      album: alb.title,
      editionKey: alb.raw?.editionKey,
      folderPath: alb.raw?.folderPath,
      title: alb.title,
      trackCount: alb.trackCount,
      incompleteCount: alb.incompleteCount || 0
    };
  } else if (alb.kind === 'playlist') {
    pendingDelete.value = {
      kind: 'collection',
      id: alb.id,
      title: alb.title,
      trackCount: alb.trackCount
    };
  } else {
    pendingDelete.value = {
      kind: 'ost-album',
      id: alb.id,
      title: alb.title,
      gameName: alb.artist,
      trackCount: alb.trackCount
    };
  }
}

async function confirmPendingDelete() {
  const d = pendingDelete.value;
  pendingDelete.value = null;
  if (!d) return;

  if (d.kind === 'local-track') {
    const r = await api('/api/music/universal/delete-track', { id: d.id });
    notify(r.message, !r.ok);
    if (r.ok) {
      await loadUniversalMusic(true);
      if (localAlbumModal.value) {
        const left = editionTracks(localAlbumModal.value.album);
        if (!left.length) localAlbumModal.value = null;
        else localAlbumModal.value = { ...localAlbumModal.value, tracks: left };
      }
    }
  } else if (d.kind === 'local-album') {
    const r = await api('/api/music/universal/delete-album', { album: d.album, editionKey: d.editionKey });
    notify(r.message, !r.ok);
    if (r.ok) {
      localAlbumModal.value = null;
      await loadUniversalMusic(true);
    }
  } else if (d.kind === 'ost-album') {
    const r = await api('/api/music/ost/delete-album', { id: d.id });
    notify(r.message, !r.ok);
    if (r.ok) {
      await Promise.all([loadMusicOverview(false), ostTracksLoaded.value ? loadOstTracksFlat(true) : Promise.resolve()]);
    }
  } else if (d.kind === 'ost-track') {
    const r = await api('/api/music/ost/delete-track', { albumId: d.albumId, trackIndex: d.trackIndex });
    notify(r.message, !r.ok);
    if (r.ok) {
      await Promise.all([loadMusicOverview(false), loadOstTracksFlat(true)]);
    }
  } else if (d.kind === 'collection') {
    const r = await api('/api/collections/delete', { id: d.id });
    notify(r.message || 'Deleted custom album.', !r.ok);
    if (r.ok) await loadCollections();
  }
}

async function runUniversalSearch() {
  const q = uQuery.value.trim();
  if (!q) return;
  uSearching.value = true;
  uResults.value = [];
  uSourceNote.value = '';
  try {
    const detectedMode = /^https?:\/\//i.test(q) ? 'url' : uMode.value;
    const r = await api('/api/music/universal/search', { query: q, mode: detectedMode });
    if (r?.ok) {
      uResults.value = r.results || [];
      uSourceNote.value = r.source || '';
      if (!uResults.value.length) notify('No matching tracks or albums found.', true);
    } else {
      notify(r?.message || 'Search failed.', true);
    }
  } catch (err) {
    notify(err?.message || 'Search failed.', true);
  } finally {
    uSearching.value = false;
  }
}

async function searchQobuzFromTab() {
  const q = qobuzSearch.value.trim();
  const r = await api(`/api/music/qobuz-search?q=${encodeURIComponent(q)}`);
  qobuzTracksModal.value = { title: `Synced Qobuz Matches for '${q || 'All'}' (${r.count || 0})`, tracks: r.tracks || [], uri: 'qobuzapp://search/all' };
}

function streamResultOnline(item) {
  if (item.isAlbum) {
    notify('Pick a track to stream online, or click Download Album to save every track offline.');
    return;
  }
  playUniversalTrack({
    id: item.id,
    title: item.title,
    artist: item.artist,
    album: item.album || 'Online Stream',
    coverUrl: item.coverUrl || '',
    source: 'online',
    queryOrUrl: item.sourceUrl || `${item.artist} - ${item.title}`,
    durationSec: item.durationSec || 0
  });
}

const busyMusicDlKeys = ref(new Set());

async function downloadResult(item) {
  const dlKey = String(item.albumId || item.sourceUrl || `${item.artist || ''}::${item.title || ''}`).toLowerCase();
  if (busyMusicDlKeys.value.has(dlKey)) return;
  busyMusicDlKeys.value.add(dlKey);
  try {
    const chosenCol = musicCollections.value.find(c => c.id === uTargetCol.value);
    const r = await api('/api/music/universal/download', {
      queryOrUrl: item.sourceUrl || `${item.artist} - ${item.title}`,
      title: item.title,
      artist: item.artist || '',
      album: item.album || (chosenCol ? chosenCol.name : 'Singles'),
      coverUrl: item.coverUrl || '',
      quality: uQuality.value,
      isAlbum: !!item.isAlbum,
      albumId: item.albumId || '',
      durationSec: item.durationSec || 0,
      targetCollectionId: uTargetCol.value || ''
    });
    notify(r?.message || 'Download request sent.', !r?.ok);
    if (r?.ok) await pollDownloads();
  } finally {
    busyMusicDlKeys.value.delete(dlKey);
  }
}

async function downloadDirectUrl() {
  const q = uQuery.value.trim();
  if (!/^https?:\/\//i.test(q)) {
    await runUniversalSearch();
    return;
  }
  await downloadResult({
    title: q,
    artist: '',
    album: 'Downloads',
    sourceUrl: q,
    isAlbum: q.includes('playlist') || q.includes('/sets/') || q.includes('/album/')
  });
}

async function pauseMusicJob(id) {
  const r = await api('/api/music/universal/pause', { id });
  notify(r?.message || 'Paused track download.', !r?.ok);
  pollDownloads();
}

async function resumeMusicJob(id) {
  const r = await api('/api/music/universal/resume', { id });
  notify(r?.message || 'Resumed track download.', !r?.ok);
  pollDownloads();
}

async function bulkMusicQueueAction(action) {
  const targets = uJobs.value.filter(j => {
    if (action === 'pause') return j.state === 'downloading' || j.state === 'converting' || j.state === 'queued';
    if (action === 'resume') return j.state === 'paused' || j.state === 'failed';
    return j.state === 'downloading' || j.state === 'converting' || j.state === 'queued' || j.state === 'paused';
  });
  if (!targets.length) { notify(`No jobs to ${action}.`); return; }
  for (const j of targets) {
    await api(`/api/music/universal/${action}`, { id: j.id });
  }
  notify(`${action.toUpperCase()}: applied to ${targets.length} music download(s).`);
  pollDownloads();
}

async function analyzeSingleSong(t) {
  notify(`Analyzing BPM / Key / Mood for '${t.title}'...`);
  const r = await api('/api/metadata/enrich/single', {
    domain: 'music',
    artist: t.artist || '',
    title: t.title || '',
    filePath: t.raw?.filePath || t.filePath || ''
  });
  notify(r?.message || `Analyzed '${t.title}'!`, !r?.ok);
  if (r?.ok) await loadUniversalMusic(true);
}

async function retryAllIncompleteAlbums() {
  const inc = unifiedAlbums.value.filter(a => (a.incompleteCount || 0) > 0);
  if (!inc.length) { notify('No incomplete albums detected!'); return; }
  let count = 0;
  for (const a of inc) {
    const r = await api('/api/music/universal/retry-incomplete', { album: a.title, editionKey: a.raw?.editionKey, quality: uQuality.value || 'flac' });
    if (r?.ok) count++;
  }
  notify(`Queued retry for ${count}/${inc.length} incomplete album(s)!`);
  pollDownloads();
}

async function cancelDownload(id) {
  const r = await api('/api/music/universal/cancel', { id });
  notify(r.message, !r.ok);
  await pollDownloads();
}

async function clearFinishedDownloads() {
  await api('/api/music/universal/clear-finished', {});
  await pollDownloads();
}

async function openMusicFolder() {
  const r = await api('/api/music/universal/open-folder', {});
  notify(r.message, !r.ok);
}

async function browseMusicSaveDir() {
  const r = await api('/api/setup/pick-folder', {
    title: 'Choose Canonical Music Library Download Folder',
    initialDir: store.universalMusicLibrary?.libraryDir || ''
  });
  if (r?.ok && r.path) {
    const saved = await api('/api/setup/download-locations', { musicDir: r.path });
    if (saved?.ok) {
      await loadUniversalMusic(true);
      notify(`Updated canonical Music Library folder to: ${r.path}`);
    } else {
      notify(saved?.message || 'Failed to update Music Library folder.', true);
    }
  } else if (!r?.cancelled && r?.message) {
    notify(r.message, true);
  }
}

async function musicAct(action, extra = {}) {
  const r = await api('/api/music/action', { action, ...extra });
  notify(r.message, !r.ok);
  if (action === 'setAudioMode' || action === 'coupleMusicLounge') loadMusicOverview(false);
}

async function openPlaylistTracks(pl) {
  const r = await api(`/api/music/qobuz-playlist?id=${encodeURIComponent(pl.id)}`);
  qobuzTracksModal.value = { title: `${pl.name} (${r.count || 0} Tracks)`, tracks: r.tracks || [], uri: pl.deepLink };
}

async function rescanAllMusic() {
  await Promise.all([loadUniversalMusic(true), loadMusicOverview(true), loadCollections()]);
  if (ostTracksLoaded.value) await loadOstTracksFlat(true);
  notify('Music library rescanned.');
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Unified Music Hub</h1>
        <p class="section-desc">
          {{ unifiedAlbums.length }} Albums • {{ totalTrackCount }} Songs • {{ totalSizeLabel }} — Downloaded music, custom playlists, and game OSTs in one clean library.
        </p>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-cyan" @click="showExperience()">Experience</button>
        <button class="btn btn-indigo" :class="subTab === 'library' ? 'tab-active' : 'tab-idle'" @click="subTab = 'library'">
          <BreezeIcon name="music" :size="13" /> My Music ({{ totalTrackCount }})
        </button>
        <button class="btn btn-cyan" :class="subTab === 'search' ? 'tab-active' : 'tab-idle'" @click="subTab = 'search'">
          <BreezeIcon name="search" :size="13" /> Search &amp; Acquire
          <span v-if="uActiveCount > 0" class="badge badge-emerald" style="margin-left:4px;">{{ uActiveCount }}</span>
        </button>
        <button class="btn btn-emerald" :class="subTab === 'discover' ? 'tab-active' : 'tab-idle'" @click="subTab = 'discover'">
          <BreezeIcon name="compass" :size="13" /> Discover
        </button>
        <button class="btn btn-gold" :class="subTab === 'openradio' ? 'tab-active' : 'tab-idle'" @click="subTab = 'openradio'">
          <BreezeIcon name="globe" :size="13" /> FLAC Radio &amp; Open Audio
        </button>
        <button class="btn btn-teal" :class="subTab === 'import' ? 'tab-active' : 'tab-idle'" @click="subTab = 'import'">
          <BreezeIcon name="download" :size="13" /> Import
        </button>
        <button v-if="qobuzInstalled" class="btn btn-purple" :class="subTab === 'qobuz' ? 'tab-active' : 'tab-idle'" @click="subTab = 'qobuz'">
          Qobuz (Optional)
        </button>
        <button
          class="btn btn-pink"
          :class="subTab === 'lyrics' ? 'tab-active' : 'tab-idle'"
          title="Open YouTube Music-Style Synchronized Lyrics, Up Next Queue &amp; Song/Instrumental Switcher"
          @click="subTab = subTab === 'lyrics' ? 'library' : 'lyrics'; showKaraokeDrawer = false"
        >
          <BreezeIcon name="mic" :size="13" /> Now Playing &amp; Lyrics
          <span v-if="jukebox.playing" class="badge badge-emerald" style="margin-left:4px;">LIVE</span>
        </button>
        <button class="btn btn-pink" @click="musicAct('coupleMusicLounge')">Couple Lounge</button>
        <button class="btn btn-indigo" @click="openMusicFolder" title="Open Downloaded Music Folder"><BreezeIcon name="folder" :size="13" /></button>
      </div>
    </div>

    <KaraokeLyricsPanel v-if="showKaraokeDrawer && subTab !== 'lyrics'" @close="showKaraokeDrawer = false" />

    <!-- Active downloads mini banner visible everywhere -->
    <div v-if="uActiveCount > 0 && subTab !== 'search'" class="card accent-teal" style="margin-bottom:12px;padding:8px 12px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
      <span style="font-size:12.5px;"><strong>{{ uActiveCount }} download(s) running</strong> — {{ uJobs[0]?.title }} ({{ Math.round(uJobs[0]?.pct || 0) }}%)</span>
      <div class="btn-row">
        <button class="btn btn-sm btn-amber" @click="bulkMusicQueueAction('pause')">Pause All</button>
        <button class="btn btn-sm btn-rose" @click="bulkMusicQueueAction('cancel')">Cancel All</button>
        <button class="btn btn-sm btn-teal" @click="subTab = 'search'">View Queue</button>
      </div>
    </div>

    <!-- EMBEDDED TABS -->
    <KaraokeLyricsPanel v-if="subTab === 'lyrics'" :full-stage="true" :closable="true" @close="subTab = 'library'" />
    <CloudDiscoveryView v-else-if="subTab === 'discover'" section="music" :embedded="true" />
    <Wave6OpenMediaHubPanel v-else-if="subTab === 'openradio'" default-tab="radio" default-archive-domain="music" :compact="true" />
    <div v-else-if="subTab === 'import'">
      <MediaBridgePanel />
      <MusicImportHub @imported="subTab = 'library'; loadUniversalMusic(true); pollDownloads()" />
    </div>

    <!-- SEARCH & ACQUIRE TAB -->
    <template v-else-if="subTab === 'search'">
      <div
        v-if="store.universalMusicLibrary && (!store.universalMusicLibrary.ytDlpInstalled || !store.universalMusicLibrary.ffmpegInstalled)"
        class="card"
        style="border:1px dashed var(--amber);margin-bottom:14px;display:flex;justify-content:space-between;align-items:center;gap:12px;"
      >
        <div style="font-size:12.5px;">
          <strong style="color:var(--text-amber);">Optional downloader tools missing:</strong>
          <span style="color:var(--text-muted);margin-left:6px;">
            yt-dlp: {{ store.universalMusicLibrary.ytDlpInstalled ? 'Ready' : 'Not installed' }} •
            FFmpeg: {{ store.universalMusicLibrary.ffmpegInstalled ? 'Ready' : 'Not installed' }}.
          </span>
        </div>
        <button class="btn btn-sm btn-amber" @click="switchTab('tab-system')">Open Companion Setup</button>
      </div>

      <div class="card accent-indigo" style="margin-bottom:14px;">
        <div class="card-title">
          <span>Search &amp; Download Music (Saves Directly to My Music)</span>
          <span v-if="uSourceNote" class="badge badge-indigo">{{ uSourceNote }}</span>
        </div>
        <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:10px;">
          Stream online instantly or save offline in 8 quality/size tiers. Lossy web streams wrapped as FLAC/WAV keep original source detail.
        </div>

        <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;">
          <button v-for="[m, l] in [['track','Track Search'],['album','Album Search'],['url','Paste URL / Playlist']]" :key="m" class="chip indigo" :class="{ active: uMode === m }" @click="uMode = m">{{ l }}</button>
          <select v-model="uQuality" class="select" title="Output format & size tier">
            <option v-for="q in QUALITY_OPTIONS" :key="q.id" :value="q.id">{{ q.label }}</option>
          </select>
          <select v-model="uTargetCol" class="select" title="Optionally auto-add to a custom playlist">
            <option value="">Auto-add to: None (My Music folder)</option>
            <option v-for="c in musicCollections" :key="c.id" :value="c.id">Auto-add to: {{ c.name }}</option>
          </select>
          <span v-if="store.universalMusicLibrary?.freeSpaceGb > 0" class="badge badge-cyan">{{ store.universalMusicLibrary.freeSpaceGb }} GB free</span>
        </div>

        <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;align-items:center;">
          <span style="font-size:11.5px;color:var(--text-muted);font-weight:700;">Music Library Folder:</span>
          <input
            :value="store.universalMusicLibrary?.libraryDir || 'Music\\UCC Library'"
            type="text"
            class="input"
            readonly
            style="flex:1;min-width:220px;padding:4px 9px;font-size:11.5px;opacity:0.9;"
          />
          <button class="btn btn-sm btn-indigo" @click="browseMusicSaveDir">Change Folder…</button>
        </div>

        <div class="btn-row">
          <input
            v-model="uQuery"
            type="text"
            class="input"
            style="flex:1;"
            :placeholder="uMode === 'url' ? 'Paste YouTube, SoundCloud, Bandcamp, or playlist URL...' : uMode === 'album' ? 'Search any album...' : 'Search any song or artist...'"
            @keydown.enter="runUniversalSearch"
          />
          <button class="btn btn-indigo" :disabled="uSearching" @click="runUniversalSearch">
            <BreezeIcon name="search" :size="13" /> {{ uSearching ? 'Searching...' : 'Search' }}
          </button>
          <select v-model="uSort" class="select" title="Sort search results">
            <option value="default">Sort: Relevance</option>
            <option value="year_desc">Sort: Release Year (Newest ↓)</option>
            <option value="year_asc">Sort: Oldest First (Year ↑)</option>
            <option value="title">Sort: Title (A–Z)</option>
            <option value="artist">Sort: Artist (A–Z)</option>
            <option value="duration">Sort: Longest / Most Tracks</option>
          </select>
          <button
            class="btn btn-amber"
            :class="(uQuery.trim() || uMode !== 'track' || uSort !== 'default' || uResults.length) ? 'tab-active' : 'tab-idle'"
            :disabled="!uQuery.trim() && uMode === 'track' && uSort === 'default' && !uResults.length"
            @click="clearMusicAcquireFilters"
          >
            <BreezeIcon name="x" :size="12" /> Clear All Filters
          </button>
          <button v-if="uMode === 'url' && /^https?:\/\//i.test(uQuery.trim())" class="btn btn-emerald" @click="downloadDirectUrl">
            <BreezeIcon name="download" :size="13" /> Download URL Now
          </button>
        </div>

        <div v-if="sortedUResults.length" style="margin-top:12px;display:grid;grid-template-columns:repeat(auto-fill, minmax(290px, 1fr));gap:9px;max-height:460px;overflow-y:auto;">
          <div
            v-for="item in sortedUResults"
            :key="item.id"
            style="display:flex;gap:10px;align-items:center;padding:8px;background:var(--surface-row);border:1px solid var(--border);border-radius:8px;"
          >
            <img v-if="item.coverUrl" :src="item.coverUrl" loading="lazy" style="width:52px;height:52px;border-radius:6px;object-fit:cover;flex-shrink:0;" />
            <div v-else style="width:52px;height:52px;border-radius:6px;background:var(--bg-input);display:flex;align-items:center;justify-content:center;color:var(--text-indigo);flex-shrink:0;">
              <BreezeIcon name="music" :size="20" />
            </div>
            <div style="min-width:0;flex:1;">
              <div style="font-weight:700;font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="item.title">{{ item.title }}</div>
              <div style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ item.artist }}<span v-if="item.album && !item.isAlbum"> • {{ item.album }}</span></div>
              <div style="font-size:10.5px;color:var(--text-dim);margin-bottom:5px;">{{ item.isAlbum ? `${item.trackCount || '?'} tracks • Album` : (item.durationSec ? fmtSec(item.durationSec) : 'Track') }} • {{ item.source }}</div>
              <div class="btn-row" style="gap:4px;">
                <button v-if="!item.isAlbum" class="btn btn-sm btn-emerald" style="padding:2px 8px;font-size:10.5px;" @click="streamResultOnline(item)"><BreezeIcon name="play" :size="11" /> Stream</button>
                <button class="btn btn-sm btn-indigo" style="padding:2px 8px;font-size:10.5px;" @click="downloadResult(item)"><BreezeIcon name="download" :size="11" /> {{ item.isAlbum ? 'Album' : uQuality.toUpperCase().replace('_', ' ') }} (~{{ estimateResultSize(item) }})</button>
                <button
                  class="btn btn-sm"
                  :class="isInSavedLibrary('music', item.id) ? 'btn-emerald' : 'btn-indigo'"
                  style="padding:2px 7px;font-size:10.5px;"
                  :title="isInSavedLibrary('music', item.id) ? 'Saved (click to remove)' : 'Save to My Music -> Saved'"
                  @click="toggleSavedLibrary('music', { id: item.id, title: item.title, subtitle: item.artist || '', coverUrl: item.coverUrl || '', source: item.source || 'Web', sourceUrl: item.sourceUrl || `${item.artist} - ${item.title}`, durationSec: item.durationSec || 0, trackCount: item.trackCount || 0, isAlbum: !!item.isAlbum })"
                ><BreezeIcon :name="isInSavedLibrary('music', item.id) ? 'check' : 'plus'" :size="11" /></button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- Download Queue -->
      <div v-if="uJobs.length" class="card accent-teal">
        <div class="card-title">
          <span>Downloads Queue ({{ uActiveCount }} active / {{ uJobs.length }} total)</span>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-amber" @click="bulkMusicQueueAction('pause')">Pause All</button>
            <button class="btn btn-sm btn-emerald" @click="bulkMusicQueueAction('resume')">Resume All</button>
            <button class="btn btn-sm btn-rose" @click="bulkMusicQueueAction('cancel')">Cancel All</button>
            <button class="btn btn-sm btn-indigo" @click="clearFinishedDownloads">Clear Finished</button>
            <button class="btn btn-sm btn-indigo" @click="openMusicFolder">Open Folder</button>
          </div>
        </div>
        <div style="display:flex;flex-direction:column;gap:8px;">
          <div v-for="j in uJobs" :key="j.id" style="background:var(--surface-row);border:1px solid var(--border);border-radius:7px;padding:8px 10px;">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:5px;flex-wrap:wrap;">
              <div style="min-width:0;flex:1;">
                <strong style="font-size:12.5px;">{{ j.title }}</strong>
                <span style="font-size:11px;color:var(--text-muted);margin-left:6px;">{{ j.qualityLabel }} • {{ j.completedTracks }}/{{ j.totalTracks }} track(s){{ j.speed ? ` • ${j.speed}` : '' }}</span>
              </div>
              <div class="btn-row">
                <span class="badge" :class="j.state === 'completed' ? 'badge-emerald' : j.state === 'failed' ? 'badge-rose' : j.state === 'cancelled' ? 'badge-amber' : 'badge-indigo'">{{ j.state }} {{ Math.round(j.pct || 0) }}%</span>
                <button v-if="j.state === 'downloading' || j.state === 'converting' || j.state === 'queued'" class="btn btn-sm btn-amber" @click="pauseMusicJob(j.id)">Pause</button>
                <button v-if="j.state === 'paused' || j.state === 'failed'" class="btn btn-sm btn-emerald" @click="resumeMusicJob(j.id)">Resume</button>
                <button v-if="j.state === 'downloading' || j.state === 'converting' || j.state === 'queued' || j.state === 'paused'" class="btn btn-sm btn-rose" @click="cancelDownload(j.id)">Cancel</button>
              </div>
            </div>
            <div style="height:6px;background:var(--bg-input);border-radius:4px;overflow:hidden;">
              <div :style="{ width: `${Math.min(100, Math.max(2, j.pct || 0))}%`, height: '100%', background: j.state === 'completed' ? 'var(--emerald)' : j.state === 'failed' ? 'var(--crimson)' : 'var(--indigo)', transition: 'width 0.25s ease' }"></div>
            </div>
            <div v-if="j.currentTrack || j.error" style="font-size:10.5px;margin-top:4px;" :style="{ color: j.error ? 'var(--text-crimson)' : 'var(--text-dim)' }">{{ j.error || j.currentTrack }}</div>
          </div>
        </div>
      </div>
    </template>

    <!-- OPTIONAL QOBUZ TAB (COMPLETELY ISOLATED FROM MY MUSIC) -->
    <template v-else-if="subTab === 'qobuz' && qobuzInstalled && store.musicOverview?.qobuz">
      <div class="grid-2" style="margin-bottom:14px;">
        <div class="card accent-indigo">
          <div class="card-title">
            <span>Qobuz Studio (Optional Integration)</span>
            <span class="badge" :class="store.musicOverview.qobuz.exclusiveMode ? 'badge-teal' : 'badge-emerald'">
              {{ store.musicOverview.qobuz.exclusiveMode ? 'Solo WASAPI Exclusive (192kHz)' : 'Couple + EQ Shared Mode' }}
            </span>
          </div>
          <div class="card-sub">{{ store.musicOverview.qobuz.synergyWarning }}</div>
          <div class="btn-row" style="margin-bottom:10px;">
            <button class="btn btn-emerald" @click="musicAct('setAudioMode', { exclusive: false, relaunch: true })">Couple &amp; EQ Shared Mode</button>
            <button class="btn btn-teal" @click="musicAct('setAudioMode', { exclusive: true, relaunch: true })">Solo 24-Bit/192kHz Exclusive</button>
            <button class="btn btn-indigo" @click="musicAct('launchQobuz')">Open Qobuz</button>
          </div>
          <div style="font-size:12px;color:var(--text-muted);">Account: {{ store.musicOverview.qobuz.accountLabel }} ({{ store.musicOverview.qobuz.storeRegion }}) • Output: {{ store.musicOverview.qobuz.currentOutput }}</div>
        </div>

        <div class="card accent-cyan">
          <div class="card-title"><span>Qobuz Desktop Transport &amp; SQLite Search</span></div>
          <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-indigo" @click="musicAct('mediaKey', { key: 'prev' })">Prev</button>
            <button class="btn btn-sm btn-emerald" @click="musicAct('mediaKey', { key: 'playPause' })">Play / Pause</button>
            <button class="btn btn-sm btn-indigo" @click="musicAct('mediaKey', { key: 'next' })">Next</button>
            <button class="btn btn-sm btn-indigo" @click="musicAct('deepLink', { uri: 'qobuzapp://discover' })">Discover</button>
            <button class="btn btn-sm btn-indigo" @click="musicAct('deepLink', { uri: 'qobuzapp://user-library' })">My Qobuz</button>
          </div>
          <div class="btn-row">
            <input v-model="qobuzSearch" type="text" class="input" placeholder="Search synced Qobuz tracks..." style="flex:1;" @keydown.enter="searchQobuzFromTab" />
            <button class="btn btn-sm btn-teal" @click="searchQobuzFromTab">Search Qobuz DB</button>
            <button
              class="btn btn-sm btn-amber"
              :class="qobuzSearch.trim() ? 'tab-active' : 'tab-idle'"
              :disabled="!qobuzSearch.trim()"
              title="Clear Qobuz search query"
              @click="clearQobuzTabFilters"
            >
              <BreezeIcon name="x" :size="11" /> Clear All Filters
            </button>
          </div>
        </div>
      </div>

      <div v-if="visibleQobuzPlaylists.length">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;flex-wrap:wrap;gap:6px;">
          <h2 style="font-size:15.5px;font-weight:700;color:var(--text-indigo);">Synced Qobuz Playlists ({{ visibleQobuzPlaylists.length }})</h2>
          <div v-if="hiddenQobuzSet.size" class="btn-row" style="flex-wrap:wrap;">
            <button
              v-for="hid in (store.musicOverview?.qobuz?.playlists || []).filter(p => hiddenQobuzSet.has(p.id))"
              :key="'unh-' + hid.id"
              class="btn btn-sm btn-amber"
              @click="hiddenQobuzIds = hiddenQobuzIds.filter(x => x !== hid.id)"
              title="Click to restore this individual hidden Qobuz playlist"
            >↺ {{ hid.name }}</button>
            <button class="btn btn-sm btn-indigo" @click="hiddenQobuzIds = []">Restore All Hidden ({{ hiddenQobuzSet.size }})</button>
          </div>
        </div>
        <div class="poster-grid" style="grid-template-columns:repeat(auto-fill, minmax(205px, 1fr));">
          <div v-for="pl in visibleQobuzPlaylists" :key="pl.id" class="poster-card" @mouseenter="setAmbientAura(pl.coverUrl || '')">
            <div class="poster-wrap square" style="cursor:pointer;" @click="openPlaylistTracks(pl)">
              <div v-if="(pl.mosaicCovers || []).length >= 4" class="mosaic-grid">
                <img v-for="(u, idx) in pl.mosaicCovers.slice(0, 4)" :key="idx" loading="lazy" :src="u" alt="" />
              </div>
              <img v-else-if="pl.coverUrl" class="poster-img" loading="lazy" :src="pl.coverUrl" alt="" />
              <div v-else style="width:100%;height:100%;display:flex;align-items:center;justify-content:center;background:var(--bg-input);font-size:12px;font-weight:700;color:var(--text-dim);">NO ART</div>
              <div class="poster-overlay-top"><span class="badge badge-indigo">{{ pl.tracksCount }} tracks</span></div>
              <div class="poster-gradient-bottom"><span class="badge badge-gold">{{ pl.durationMin }} min</span></div>
            </div>
            <div class="poster-body">
              <div>
                <div class="poster-title">{{ pl.name }}</div>
                <div class="poster-sub">{{ pl.artistsPreview || 'Qobuz Synced Playlist' }}</div>
              </div>
              <div class="btn-row">
                <button class="btn btn-sm btn-indigo" style="flex:1;" @click="musicAct('deepLink', { uri: pl.deepLink })"><BreezeIcon name="play" :size="12" /> Qobuz</button>
                <button class="btn btn-sm btn-indigo" title="View Tracks" @click="openPlaylistTracks(pl)"><BreezeIcon name="list" :size="13" /></button>
                <button class="btn btn-sm btn-rose" title="Hide Playlist" @click="hideQobuzPlaylist(pl.id, pl.name)"><BreezeIcon name="x" :size="12" /></button>
              </div>
            </div>
          </div>
        </div>
      </div>
    </template>

    <!-- UNIFIED MY MUSIC TAB (DEFAULT) -->
    <template v-else>
      <!-- Unified Control Bar -->
      <div class="card accent-indigo" style="margin-bottom:14px;padding:12px;">
        <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;gap:8px;margin-bottom:10px;">
          <div class="btn-row" style="flex-wrap:wrap;">
            <button v-for="[vk, vl] in [['albums', `Albums (${unifiedAlbums.length})`], ['songs', `Songs (${totalTrackCount})`], ['artists', `Artists (${unifiedArtists.length})`], ['saved', `Saved Online (${addedMusicItems.length})`]]" :key="vk" class="btn btn-sm btn-indigo" :class="libView === vk ? 'tab-active' : 'tab-idle'" @click="setLibView(vk)">{{ vl }}</button>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <template v-if="libView === 'artists'">
              <input v-model="libSearch" type="text" class="input" placeholder="Search artists or games..." style="width:220px;padding:5px 10px;font-size:12px;" />
              <button
                class="btn btn-sm btn-amber"
                :class="musicLibTotalFilterCount > 0 ? 'tab-active' : 'tab-idle'"
                :disabled="musicLibTotalFilterCount === 0"
                title="Clear artist search &amp; all active music filters"
                @click="clearAllMusicLibraryFilters"
              >
                <BreezeIcon name="x" :size="11" /> Clear All Filters{{ musicLibTotalFilterCount > 0 ? ` (${musicLibTotalFilterCount})` : '' }}
              </button>
            </template>
            <button v-if="artistFilter" class="btn btn-sm btn-amber" @click="artistFilter = ''">Artist: {{ artistFilter }} ✕</button>
            <button
              v-if="analyzeBusy"
              class="btn btn-sm btn-rose"
              title="Stop gentle single-threaded audio analyzer after current track"
              @click="stopGentleAudioAnalyze"
            >
              Stop Analyze ({{ analyzeStatus?.done || 0 }}/{{ analyzeStatus?.goal || '?' }})
            </button>
            <button
              v-else
              class="btn btn-sm btn-teal"
              title="Single-threaded BelowNormal priority with 1.5s cooldown — skips zero-header files cleanly"
              @click="startGentleAudioAnalyze"
            >
              Analyze Gently
            </button>
            <button
              v-if="unifiedAlbums.some(a => (a.incompleteCount || 0) > 0)"
              class="btn btn-sm btn-amber"
              @click="retryAllIncompleteAlbums"
            >Retry All Incomplete Albums</button>
            <button class="btn btn-sm btn-purple" @click="playRandomOstTrack">Random</button>
            <button class="btn btn-sm btn-indigo" @click="rescanAllMusic"><BreezeIcon name="refresh" :size="11" /> Rescan</button>
          </div>
        </div>

        <div class="btn-row" style="flex-wrap:wrap;gap:6px;align-items:center;">
          <button v-for="[sk, sl] in [['all','All Sources'],['downloaded', `Downloaded (${localAlbumsRaw.length} alb / ${localTracks.length} songs)`],['ost', `Game OSTs (${ostAlbumsRaw.length})`],['playlist', `Playlists (${musicCollections.length})`],['lossless','Lossless Only']]" :key="sk" class="chip" :class="{ active: sourceFilter === sk }" @click="sourceFilter = sk">{{ sl }}</button>
          <button v-if="hiddenOstSet.size > 0" class="btn btn-sm btn-amber" :class="showHiddenOst ? 'tab-active' : 'tab-idle'" @click="showHiddenOst = !showHiddenOst">
            {{ showHiddenOst ? 'Hide Hidden' : `Show Hidden (${hiddenOstSet.size})` }}
          </button>
          <button
            class="btn btn-sm btn-amber"
            :class="musicLibTotalFilterCount > 0 ? 'tab-active' : 'tab-idle'"
            :disabled="musicLibTotalFilterCount === 0"
            title="Clear all source chips, artist filter, search &amp; facet filters"
            @click="clearAllMusicLibraryFilters"
          >
            <BreezeIcon name="x" :size="11" /> Clear All Filters{{ musicLibTotalFilterCount > 0 ? ` (${musicLibTotalFilterCount})` : '' }}
          </button>
        </div>
      </div>

      <!-- Facet Bar (applies uniformly to ALL album views & downloaded songs!) -->
      <UniversalFacetBar
        v-if="libView === 'albums'"
        :schema="ostFacetSchema"
        :items="unifiedAlbums"
        :state="ostFacetState"
        :total-filtered="filteredUnifiedAlbums.length"
        :show-enrich="true"
        :external-active-count="musicLibExternalFilterCount"
        default-sort="lossless"
        default-sort-dir="desc"
        @reset="clearAllMusicLibraryFilters"
        @enriched="rescanAllMusic"
      />
      <UniversalFacetBar
        v-else-if="libView === 'songs'"
        :schema="localFacetSchema"
        :items="unifiedSongs"
        :state="localFacetState"
        :total-filtered="filteredSongs.length"
        :show-enrich="true"
        :external-active-count="musicLibExternalFilterCount"
        default-sort="title"
        default-sort-dir="asc"
        @reset="clearAllMusicLibraryFilters"
        @enriched="loadUniversalMusic(true)"
      />

      <!-- VIEW 1: UNIFIED ALBUMS GRID (Downloaded & Playlists pinned FIRST!) -->
      <template v-if="libView === 'albums'">
        <div v-if="!filteredUnifiedAlbums.length" class="card" style="text-align:center;padding:28px;color:var(--text-muted);">
          No albums match your filter. Try <strong>Search &amp; Acquire</strong> to download music or reset filters above.
        </div>
        <div v-else class="poster-grid" style="grid-template-columns:repeat(auto-fill, minmax(210px, 1fr));">
          <div
            v-for="a in filteredUnifiedAlbums"
            :key="a.uid"
            class="poster-card"
            :style="a.isHidden ? 'opacity:0.58;' : ''"
            @mouseenter="setAmbientAura(a.coverUrl || '')"
          >
            <div class="poster-wrap square" style="cursor:pointer;" @click="a._isDownloadingOnly ? switchTab('tab-downloads') : inspectUnifiedAlbum(a)">
              <img v-if="a.coverUrl" class="poster-img" loading="lazy" :src="a.coverUrl" :alt="a.title" />
              <div v-else style="width:100%;height:100%;aspect-ratio:1/1;display:flex;flex-direction:column;align-items:center;justify-content:center;background:var(--bg-input);color:var(--text-indigo);gap:6px;">
                <BreezeIcon name="music" :size="28" />
                <span style="font-size:10.5px;color:var(--text-dim);font-weight:700;">{{ a.kind === 'playlist' ? 'PLAYLIST' : a.format }}</span>
              </div>
              <IosDownloadOverlay :download="getActiveMediaDownload('music', a)" />
              <div class="poster-overlay-top" style="display:flex;justify-content:space-between;width:calc(100% - 12px);gap:4px;">
                <div style="display:flex;gap:4px;align-items:center;flex-wrap:wrap;">
                  <span
                    v-if="getActiveMediaDownload('music', a)"
                    class="badge badge-emerald"
                    style="cursor:pointer;font-weight:800;"
                    @click.stop="switchTab('tab-downloads')"
                  >{{ formatDownloadingBadge(getActiveMediaDownload('music', a)) }}</span>
                  <span v-else class="badge" :class="a.kind === 'downloaded' ? 'badge-emerald' : a.kind === 'playlist' ? 'badge-teal' : a.isLossless ? 'badge-gold' : 'badge-purple'">
                    {{ a.kind === 'downloaded' ? `DL • ${a.format}` : a.kind === 'playlist' ? 'PLAYLIST' : a.format }}
                  </span>
                  <span v-if="getMusicSemanticHit(a)" class="badge badge-cyan" :title="`Multilingual E5 / Concept Match (${getMusicSemanticHit(a).scorePct}%)`">Semantic Match</span>
                  <span v-if="isRecentDl(a.downloadedTs)" class="badge badge-emerald">NEW</span>
                </div>
                <button
                  v-if="a.incompleteCount > 0"
                  type="button"
                  class="badge badge-amber"
                  style="cursor:pointer;border:none;"
                  :title="`Click to clean & re-download incomplete file(s): ${(a.incompleteFiles || []).join(', ')}`"
                  @click.stop="retryIncompleteAlbum(a)"
                >
                  {{ a.incompleteCount }} incomplete ↻
                </button>
              </div>
              <div class="poster-gradient-bottom">
                <span class="badge badge-indigo">{{ a.trackCount }} tracks</span>
                <span v-if="a.totalSizeMb > 0" class="badge badge-indigo">{{ a.totalSizeMb >= 1024 ? (a.totalSizeMb / 1024).toFixed(2) + ' GB' : a.totalSizeMb + ' MB' }}</span>
              </div>
            </div>
            <div class="poster-body">
              <div>
                <div class="poster-title" :title="a.artist">{{ a.artist }}</div>
                <div class="poster-sub" :title="a.title">{{ a.title }}</div>
                <div v-if="a.bpm > 0 || (a.musicalKey && a.musicalKey !== 'Unknown') || (a.mood || []).length || a.energy > 0" style="display:flex;gap:3px;flex-wrap:wrap;margin:4px 0 6px;">
                  <span v-if="a.bpm > 0" class="badge badge-amber" style="font-size:9px;padding:1px 5px;">{{ a.bpm }} BPM</span>
                  <span v-if="a.musicalKey && a.musicalKey !== 'Unknown'" class="badge badge-gold" style="font-size:9px;padding:1px 5px;">{{ a.musicalKey }}</span>
                  <span v-if="a.energy > 0" class="badge badge-cyan" style="font-size:9px;padding:1px 5px;">E{{ a.energy }}</span>
                  <span v-for="md in (a.mood || []).slice(0, 2)" :key="md" class="badge badge-pink" style="font-size:9px;padding:1px 5px;">{{ md }}</span>
                </div>
              </div>
              <div v-if="a._isDownloadingOnly" class="btn-row" style="gap:4px;">
                <button class="btn btn-sm btn-emerald" style="flex:1;" @click="switchTab('tab-downloads')">
                  <BreezeIcon name="download" :size="12" /> {{ formatDownloadingBadge(getActiveMediaDownload('music', a)) }}
                </button>
              </div>
              <div v-else class="btn-row" style="gap:4px;">
                <button class="btn btn-sm btn-emerald" style="flex:1;" @click="playUnifiedAlbum(a)"><BreezeIcon name="play" :size="12" /> Play</button>
                <button v-if="a.kind === 'ost'" class="btn btn-sm btn-teal" title="Add to Custom Playlist" @click="openCollectionPicker('music', { itemId: a.id, title: a.title, subtitle: a.artist, coverUrl: a.coverUrl, source: 'ost' })"><BreezeIcon name="plus" :size="12" /></button>
                <button class="btn btn-sm btn-cyan" title="Audiophile Chain" @click="openAutoTuneModal('music', a.raw)"><BreezeIcon name="sliders" :size="12" /></button>
                <button class="btn btn-sm btn-indigo" title="View Tracks" @click="inspectUnifiedAlbum(a)"><BreezeIcon name="list" :size="12" /></button>
                <button v-if="a.kind !== 'playlist'" class="btn btn-sm btn-teal" title="Open Installed Album Folder in Explorer" @click="openMusicItemFolder(resolveAlbumFolderPath(a))"><BreezeIcon name="folder" :size="12" /></button>
                <button class="btn btn-sm btn-rose" :title="a.kind === 'ost' ? 'Hide or Delete OST Album' : 'Delete Album'" @click="askDeleteAlbum(a)"><BreezeIcon name="trash" :size="12" /></button>
              </div>
            </div>
          </div>
        </div>
      </template>

      <!-- VIEW 2: UNIFIED SONGS LIST (Downloaded + All 4,034 OST Tracks!) -->
      <template v-else-if="libView === 'songs'">
        <div class="card">
          <div class="card-title">
            <span>All Songs ({{ filteredSongs.length }} matching{{ ostTracksLoading ? ' — loading OST tracks...' : '' }})</span>
            <div class="btn-row">
              <button v-if="filteredSongs.length" class="btn btn-sm btn-emerald" @click="playSongRow(filteredSongs[0])">
                <BreezeIcon name="play" :size="12" /> Play Queue ({{ Math.min(120, filteredSongs.length) }})
              </button>
            </div>
          </div>
          <div v-if="!filteredSongs.length" style="font-size:12.5px;color:var(--text-dim);padding:12px 0;">
            No songs match your search or filter.
          </div>
          <div v-else ref="songsScrollRef" style="max-height:62vh;overflow-y:auto;" @scroll.passive="onSongsListScroll">
            <div v-for="t in filteredSongs.slice(0, songLimit)" :key="t.uid" class="setting-row" style="padding:7px 4px;">
              <div style="display:flex;align-items:center;gap:9px;min-width:0;flex:1;">
                <div style="position:relative;width:36px;height:36px;border-radius:6px;overflow:hidden;flex-shrink:0;">
                  <img v-if="t.coverUrl" :src="t.coverUrl" loading="lazy" style="width:36px;height:36px;object-fit:cover;display:block;" />
                  <div v-else style="width:36px;height:36px;background:var(--bg-input);display:flex;align-items:center;justify-content:center;color:var(--text-teal);"><BreezeIcon name="music" :size="15" /></div>
                  <IosDownloadOverlay :download="getActiveMediaDownload('music', t)" :compact="true" />
                </div>
                <div style="min-width:0;flex:1;">
                  <div style="font-weight:700;font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                    {{ t.title }}
                    <span v-if="getActiveMediaDownload('music', t)" class="badge badge-emerald" style="margin-left:5px;font-size:9px;padding:0 5px;cursor:pointer;" @click.stop="switchTab('tab-downloads')">{{ formatDownloadingBadge(getActiveMediaDownload('music', t)) }}</span>
                    <span v-if="getMusicSemanticHit(t)" class="badge badge-cyan" style="margin-left:5px;font-size:9px;padding:0 5px;">Semantic Match</span>
                  </div>
                  <div style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                    {{ t.artist }} • {{ t.album }} • {{ t.format }}<template v-if="t.sizeMb > 0"> ({{ t.sizeMb }} MB)</template>
                    <span class="badge" :class="t.kind === 'downloading' ? 'badge-emerald' : (t.kind === 'downloaded' ? 'badge-emerald' : 'badge-purple')" style="margin-left:4px;font-size:9px;padding:0 5px;">{{ t.kind === 'downloading' ? 'DOWNLOADING' : (t.kind === 'downloaded' ? 'DL' : 'OST') }}</span>
                    <span v-if="!t._isDownloadingOnly && isRecentDl(t.downloadedTs)" class="badge badge-emerald" style="margin-left:4px;font-size:9px;padding:0 5px;">NEW</span>
                  </div>
                  <div v-if="t.bpm > 0 || (t.musicalKey && t.musicalKey !== 'Unknown') || (t.mood || []).length || t.energy > 0" style="display:flex;gap:4px;flex-wrap:wrap;margin-top:2px;">
                    <span v-if="t.bpm > 0" class="badge badge-amber" style="font-size:9px;padding:0 5px;">{{ t.bpm }} BPM</span>
                    <span v-if="t.musicalKey && t.musicalKey !== 'Unknown'" class="badge badge-gold" style="font-size:9px;padding:0 5px;">{{ t.musicalKey }}</span>
                    <span v-if="t.energy > 0" class="badge badge-cyan" style="font-size:9px;padding:0 5px;">E{{ t.energy }}</span>
                    <span v-for="md in (t.mood || []).slice(0, 2)" :key="md" class="badge badge-pink" style="font-size:9px;padding:0 5px;">{{ md }}</span>
                  </div>
                </div>
              </div>
              <div v-if="t._isDownloadingOnly" class="btn-row" style="gap:4px;">
                <button class="btn btn-sm btn-emerald" @click="switchTab('tab-downloads')"><BreezeIcon name="download" :size="11" /> {{ formatDownloadingBadge(getActiveMediaDownload('music', t)) }}</button>
              </div>
              <div v-else class="btn-row" style="gap:4px;">
                <button class="btn btn-sm btn-emerald" @click="playSongRow(t)"><BreezeIcon name="play" :size="11" /> Play</button>
                <button class="btn btn-sm btn-cyan" title="Analyze BPM / Key / Mood for this single track" @click="analyzeSingleSong(t)">BPM</button>
                <button class="btn btn-sm btn-teal" title="Add to Custom Playlist" @click="openCollectionPicker('music', { itemId: t.itemId, experienceKey: t.experienceKey, title: t.title, subtitle: t.artist, coverUrl: t.coverUrl, source: t.source, trackIndex: t.trackIndex ?? -1, durationSec: t.durationSec || 0 })"><BreezeIcon name="plus" :size="11" /></button>
                <button v-if="t.filePath || t.path || t.raw?.filePath || t.raw?.path" class="btn btn-sm btn-cyan" @click.stop="showExperience(t)">Experience</button>
                <button class="btn btn-sm btn-indigo" title="Show Installed Track File in Explorer" @click="openMusicItemFolder(t.filePath || t.raw?.filePath || t.raw?.path)"><BreezeIcon name="folder" :size="11" /></button>
                <button class="btn btn-sm btn-rose" title="Move Track to Recycle Bin" @click="t.kind === 'downloaded' ? askDeleteLocalTrack(t.raw) : askDeleteOstTrack(t)"><BreezeIcon name="trash" :size="11" /></button>
              </div>
            </div>
            <div v-if="filteredSongs.length > songLimit" style="text-align:center;padding:10px;">
              <button class="btn btn-sm btn-indigo" @click="songLimit += 250">Show More ({{ filteredSongs.length - songLimit }} remaining)</button>
            </div>
            <div ref="songsScrollSentinel" style="width:100%;height:4px;pointer-events:none;"></div>
          </div>
        </div>
      </template>

      <!-- VIEW 3: UNIFIED ARTISTS -->
      <template v-else-if="libView === 'artists'">
        <div class="poster-grid" style="grid-template-columns:repeat(auto-fill, minmax(210px, 1fr));">
          <div
            v-for="ar in unifiedArtists"
            :key="ar.name"
            class="card"
            style="cursor:pointer;display:flex;gap:10px;align-items:center;padding:10px;"
            @click="artistFilter = ar.name; libView = 'albums'"
          >
            <img v-if="ar.coverUrl" :src="ar.coverUrl" loading="lazy" style="width:48px;height:48px;border-radius:50%;object-fit:cover;flex-shrink:0;" />
            <div v-else style="width:48px;height:48px;border-radius:50%;background:var(--bg-input);display:flex;align-items:center;justify-content:center;color:var(--text-indigo);flex-shrink:0;"><BreezeIcon name="music" :size="18" /></div>
            <div style="min-width:0;flex:1;">
              <div style="font-weight:700;font-size:13px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ ar.name }}</div>
              <div style="font-size:11px;color:var(--text-muted);">{{ ar.albums }} album(s) • {{ ar.tracks }} tracks</div>
              <span class="badge" :class="ar.kind === 'downloaded' ? 'badge-emerald' : 'badge-purple'" style="font-size:9px;margin-top:3px;">{{ ar.kind === 'downloaded' ? 'Downloaded' : 'Game OST' }}</span>
            </div>
          </div>
        </div>
      </template>

      <!-- VIEW 4: SAVED ONLINE (NOT DOWNLOADED YET) -->
      <template v-else-if="libView === 'saved'">
        <div class="card">
          <div class="card-title">
            <span>Saved Online (Not Downloaded Yet — {{ addedMusicItems.length }})</span>
            <button class="btn btn-sm btn-indigo" @click="subTab = 'search'">+ Search Music</button>
          </div>
          <div v-if="!addedMusicItems.length" style="font-size:12.5px;color:var(--text-dim);padding:10px 0;">
            Save songs or albums from <strong>Search &amp; Acquire</strong> or <strong>Discover</strong> to keep them here before downloading.
          </div>
          <div v-else style="display:grid;grid-template-columns:repeat(auto-fill, minmax(275px, 1fr));gap:8px;">
            <div v-for="am in addedMusicItems" :key="am.id" style="display:flex;gap:10px;align-items:center;padding:8px;background:var(--surface-row);border:1px solid var(--border);border-radius:8px;">
              <img v-if="am.coverUrl" :src="am.coverUrl" style="width:46px;height:46px;border-radius:6px;object-fit:cover;flex-shrink:0;" />
              <div v-else style="width:46px;height:46px;border-radius:6px;background:var(--bg-input);display:flex;align-items:center;justify-content:center;color:var(--text-indigo);flex-shrink:0;"><BreezeIcon name="music" :size="18" /></div>
              <div style="min-width:0;flex:1;">
                <div style="font-weight:700;font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ am.title }}</div>
                <div style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ am.subtitle || am.source }} • {{ am.isAlbum ? `${am.trackCount || '?'} tracks` : 'Track' }}</div>
                <div class="btn-row" style="gap:4px;margin-top:4px;">
                  <button v-if="!am.isAlbum" class="btn btn-sm btn-emerald" style="padding:2px 7px;font-size:10.5px;" @click="playUniversalTrack({ id: am.id, title: am.title, artist: am.subtitle, coverUrl: am.coverUrl, source: 'online', queryOrUrl: am.sourceUrl || `${am.subtitle} - ${am.title}` })"><BreezeIcon name="play" :size="10" /> Stream</button>
                  <button class="btn btn-sm btn-indigo" style="padding:2px 7px;font-size:10.5px;" @click="downloadResult({ title: am.title, artist: am.subtitle, album: am.title, coverUrl: am.coverUrl, sourceUrl: am.sourceUrl || `${am.subtitle} - ${am.title}`, isAlbum: am.isAlbum, albumId: am.source === 'Deezer' ? am.sourceId : '' })"><BreezeIcon name="download" :size="10" /> ~{{ estimateResultSize(am) }}</button>
                  <button class="btn btn-sm btn-rose" style="padding:2px 6px;font-size:10.5px;" title="Remove" @click="removeFromSavedLibrary('music', am.id)"><BreezeIcon name="trash" :size="10" /></button>
                </div>
              </div>
            </div>
          </div>
        </div>
      </template>
    </template>

    <!-- Local Downloaded Album Inspector Modal -->
    <div v-if="localAlbumModal" class="modal-backdrop" @click.self="localAlbumModal = null" style="z-index:1150;">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;gap:10px;">
          <div>
            <h3 style="font-size:16px;font-weight:800;">{{ localAlbumModal.album.title }}</h3>
            <div style="font-size:11.5px;color:var(--text-muted);">{{ localAlbumModal.album.artist }} • {{ localAlbumModal.tracks.length }} track(s) • {{ localAlbumModal.album.totalSizeMb }} MB</div>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-emerald" @click="playUnifiedAlbum(localAlbumModal.album); localAlbumModal = null"><BreezeIcon name="play" :size="12" /> Play Album</button>
            <button class="btn btn-sm btn-indigo" title="Open Installed Album Folder in Explorer" @click="openMusicItemFolder(resolveAlbumFolderPath(localAlbumModal.album))"><BreezeIcon name="folder" :size="12" /> Open Folder</button>
            <button class="btn btn-sm btn-rose" @click="askDeleteAlbum(localAlbumModal.album)"><BreezeIcon name="trash" :size="12" /> Delete Album</button>
            <button class="btn btn-sm btn-rose" @click="localAlbumModal = null" title="Close"><BreezeIcon name="x" :size="12" /></button>
          </div>
        </div>
        <div v-if="localAlbumModal.album.incompleteCount > 0" class="card" style="border:1px dashed var(--amber);padding:8px 10px;margin-bottom:10px;font-size:12px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
          <div>
            <strong style="color:var(--text-amber);">Incomplete download file(s) found in folder:</strong>
            <span style="color:var(--text-muted);margin-left:6px;">{{ (localAlbumModal.album.incompleteFiles || []).join(', ') }}</span>
          </div>
          <button class="btn btn-sm btn-amber" @click="retryIncompleteAlbum(localAlbumModal.album)"><BreezeIcon name="refresh" :size="11" /> Retry Incomplete</button>
        </div>
        <div style="max-height:55vh;overflow-y:auto;">
          <div v-for="(t, idx) in localAlbumModal.tracks" :key="t.id" class="setting-row" style="padding:7px 4px;">
            <div style="min-width:0;flex:1;">
              <div style="font-weight:700;font-size:12.5px;">{{ idx + 1 }}. {{ t.title }}</div>
              <div style="font-size:11px;color:var(--text-muted);">{{ t.artist }} • {{ t.format }} • {{ t.sizeMb }} MB</div>
            </div>
            <div class="btn-row" style="gap:4px;">
              <button class="btn btn-sm btn-emerald" @click="playUniversalTrack(t, localAlbumModal.tracks)">Play</button>
              <button v-if="t.filePath || t.path || t.raw?.filePath || t.raw?.path" class="btn btn-sm btn-cyan" @click.stop="showExperience(t)">Experience</button>
                <button class="btn btn-sm btn-indigo" title="Show Installed Track File in Explorer" @click="openMusicItemFolder(t.filePath || t.path)"><BreezeIcon name="folder" :size="11" /></button>
              <button class="btn btn-sm btn-rose" title="Move Track to Recycle Bin" @click="askDeleteLocalTrack(t)"><BreezeIcon name="trash" :size="11" /></button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- Qobuz Tracks Modal -->
    <div v-if="qobuzTracksModal" class="modal-backdrop" @click.self="qobuzTracksModal = null">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
          <h3 style="font-size:16px;font-weight:800;">{{ qobuzTracksModal.title }}</h3>
          <div class="btn-row">
            <button class="btn btn-sm btn-purple" @click="musicAct('deepLink', { uri: qobuzTracksModal.uri })">Open in Qobuz</button>
            <button class="btn btn-sm btn-rose" @click="qobuzTracksModal = null" title="Close"><BreezeIcon name="x" :size="12" /></button>
          </div>
        </div>
        <div style="max-height:56vh;overflow-y:auto;">
          <div v-for="(t, idx) in qobuzTracksModal.tracks" :key="idx" class="setting-row" style="padding:6px 4px;">
            <div style="display:flex;align-items:center;gap:10px;min-width:0;flex:1;">
              <span style="width:24px;font-size:11px;color:var(--text-dim);">{{ idx + 1 }}</span>
              <img v-if="t.coverUrl" :src="t.coverUrl" style="width:34px;height:34px;border-radius:6px;object-fit:cover;" />
              <div style="min-width:0;">
                <div style="font-weight:600;font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ t.title }}</div>
                <div style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ t.artist }} • {{ t.album }} • {{ t.genre }} ({{ fmtSec(t.durationSec) }})</div>
              </div>
            </div>
            <button class="btn btn-sm btn-purple" @click="musicAct('deepLink', { uri: t.albumDeepLink })">Qobuz</button>
          </div>
        </div>
      </div>
    </div>

    <!-- Unified Delete / Hide Confirm Modal -->
    <div v-if="pendingDelete" class="modal-backdrop" @click.self="pendingDelete = null" style="z-index:1250;">
      <div class="modal-box" style="max-width:460px;">
        <h3 style="font-size:15.5px;font-weight:800;margin-bottom:8px;">
          {{ pendingDelete.kind === 'ost-album' ? 'Hide or Delete Game OST Album?' : pendingDelete.kind === 'collection' ? 'Delete Custom Playlist?' : 'Move to Windows Recycle Bin?' }}
        </h3>
        <p style="font-size:12.5px;color:var(--text-muted);line-height:1.5;margin-bottom:14px;">
          <template v-if="pendingDelete.kind === 'local-album'">
            Move {{ pendingDelete.trackCount }} tracks from <strong>{{ pendingDelete.title }}</strong> to the Windows Recycle Bin? Other files and incomplete downloads stay in place.
            <br /><code>{{ pendingDelete.folderPath }}</code>
          </template>
          <template v-else-if="pendingDelete.kind === 'ost-album'">
            <strong>{{ pendingDelete.gameName }} — {{ pendingDelete.title }}</strong> ({{ pendingDelete.trackCount }} tracks).<br />
            Choose <strong>Hide</strong> to remove it only from Music Hub (reversible), or <strong>Delete Files</strong> to move its folder to the Windows Recycle Bin (note: game launchers may re-check missing files inside game folders).
          </template>
          <template v-else-if="pendingDelete.kind === 'collection'">
            Delete custom playlist <strong>{{ pendingDelete.title }}</strong> ({{ pendingDelete.trackCount }} tracks)? Your audio files on disk are NOT deleted.
          </template>
          <template v-else>
            Move <strong>{{ pendingDelete.title }}</strong> ({{ pendingDelete.subtitle }}) to the Windows Recycle Bin? You can restore it later.
          </template>
        </p>
        <div class="btn-row" style="justify-content:flex-end;flex-wrap:wrap;">
          <button class="btn btn-sm btn-rose" @click="pendingDelete = null">Cancel</button>
          <button v-if="pendingDelete.kind === 'ost-album'" class="btn btn-sm btn-amber" @click="hideOstAlbum(pendingDelete.id, pendingDelete.title); pendingDelete = null">
            {{ hiddenOstSet.has(pendingDelete.id) ? 'Unhide' : 'Hide from Hub' }}
          </button>
          <button class="btn btn-sm btn-rose" @click="confirmPendingDelete">
            {{ pendingDelete.kind === 'collection' ? 'Delete Playlist' : 'Move to Recycle Bin' }}
          </button>
        </div>
      </div>
    </div>
  </section>
</template>
