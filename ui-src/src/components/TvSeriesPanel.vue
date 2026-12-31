<script setup>
import { askConfirm } from '../composables/useConfirm';
function showExperience(file){
  window.dispatchEvent(new CustomEvent('ucc-experience',{detail:{kind:'tv',file,tab:0}}));
}
import { ref, computed, onMounted, onUnmounted, watch } from 'vue';
import { store, api, notify, openCollectionPicker, getItemLabels, openAutoTuneModal, quickAutoTuneAndLaunch, openWatchOrPlayTogether, openExternalUrl, resolveCustomLinks, navigateToFeature, switchTab, matchPctForMode, castMediaToSmartTv, getActiveMediaDownload, formatDownloadingBadge, getUnmatchedActiveDownloadsForDomain, ensureSavedLibraryOnDownloadStart, freezeCatalogSubtreesRaw } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';
import IosDownloadOverlay from './IosDownloadOverlay.vue';
import UniversalFacetBar from './UniversalFacetBar.vue';
import ParentsGuidePanel from './ParentsGuidePanel.vue';
import GlassStudioRibbon from './GlassStudioRibbon.vue';
import { showPosterQuickMenu } from './CardContextMenu.vue';
import { useViewPref, setViewPref } from '../utils/viewPrefs';
import { applyFacetFilters, sortFacetItems, createEmptyFacetState, countActiveFilters } from '../utils/facetEngine';
import { buildTvLibrarySchema } from '../utils/facetSchemas';

const emit = defineEmits(['open-discover']);
const householdProf = computed(() => store.customization?.state?.profile || {
  householdMode: 'couple',
  primaryUserName: 'Player 1',
  partnerUserName: 'Partner'
});
const isSoloMode = computed(() => householdProf.value.householdMode === 'solo');
const customTvLinks = computed(() => detail.value ? resolveCustomLinks('tv', detail.value) : []);

function jumpToEditTvLinks() {
  modalOpen.value = false;
  navigateToFeature({ tab: 'tab-setup', subTab: 'connections' });
}

const seriesList = ref([]);
const defaultRoot = ref('TV Series Folder');
const statusFilter = useViewPref('tvseries', 'statusFilter', 'all'); // all | last_watched | in_progress | unstarted | finished | local
const sortSel = useViewPref('tvseries', 'sortSel', 'recent');
const searchLocal = useViewPref('tvseries', 'searchLocal', '');
const tvFacetState = useViewPref('tvseries', 'facetState', createEmptyFacetState('recent', 'desc'));
const tvFacetSchema = buildTvLibrarySchema({
  getLabels: s => getItemLabels('tv', s.id)
});

// TVMaze Live Search
const onlineQuery = ref('');
const onlineBusy = ref(false);
const onlineResults = ref([]);

// Selected Series Modal
const modalOpen = ref(false);
const modalLoading = ref(false);
const detail = ref(null);
const activeSeason = ref(1);
const editStatus = ref('unstarted');
const editResume = ref('');
const editLastEp = ref('');
const editWife = ref(0);
const editHusband = ref(0);
const editNotes = ref('');
const editAudioLang = ref('');
const editSubLang = ref('');
const launchSubChanged = ref(false);
const saving = ref(false);

const LANG_OPTIONS = [
  { code: 'de', label: 'German' },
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

// Season Pack Downloader (empty string = inherit canonical global preferredSubLang!)
const dlBusy = ref(false);
const dlResults = ref([]);
const dlLang = ref('');
const effectiveDlLang = computed(() =>
  dlLang.value || store.cinemaSettings?.preferredSubLang || store.customization?.state?.profile?.preferredSubtitleLang || 'de'
);
const brokenPhotos = ref({});

// TV Series Subtitle Health Auditor & Season Sync Studio
const tvSubAuditOpen = ref(false);
const tvSubAuditBusy = ref(false);
const tvSubHealBusy = ref(false);
const tvSubAuditData = ref(null);
const seasonSubBusy = ref(false);
const epSubBusyCode = ref('');

async function scanTvSubtitleHealth(force = false) {
  tvSubAuditOpen.value = true;
  tvSubAuditBusy.value = true;
  try {
    const r = await api(`/api/cinema/subtitles/audit?domain=tv&force=${force ? '1' : '0'}`);
    if (r?.ok) {
      tvSubAuditData.value = r;
      notify(r.issueCount > 0
        ? `TV Subtitle Scan: ${r.healthyCount}/${r.totalScanned} healthy, ${r.issueCount} mismatched/drifted episode subtitle(s) ready to heal!`
        : `All ${r.totalScanned} scanned TV episode subtitles are 100% matched & healthy!`);
    } else {
      notify(r?.message || 'TV subtitle audit failed.', true);
    }
  } catch (err) {
    notify(err?.message || 'TV subtitle audit failed.', true);
  } finally {
    tvSubAuditBusy.value = false;
  }
}

async function healTvSubtitles(finding = null) {
  tvSubHealBusy.value = true;
  try {
    const payload = finding
      ? { srtPath: finding.srtPath, videoPath: finding.videoPath, lang: (finding.lang || 'de').toLowerCase(), healAll: false, domain: 'tv' }
      : { healAll: true, domain: 'tv', maxHeal: 50 };
    const r = await api('/api/cinema/subtitles/heal', payload);
    notify(r?.message || 'TV subtitle auto-heal complete.', !r?.ok);
    await scanTvSubtitleHealth(false);
  } catch (err) {
    notify(err?.message || 'TV subtitle heal failed.', true);
  } finally {
    tvSubHealBusy.value = false;
  }
}

async function loadSeries(rescan = false) {
  try {
    const r = await api(`/api/tvseries/list?rescan=${rescan ? '1' : '0'}`);
    if (r?.ok) {
      seriesList.value = freezeCatalogSubtreesRaw(r.series || []);
      store.tvSeries = seriesList.value;
      if (r.defaultSeriesRoot) defaultRoot.value = r.defaultSeriesRoot;
    }
  } catch {}
}

async function maybeOpenPendingTvSeries() {
  const targetId = store.openTvSeriesId;
  if (!targetId || !seriesList.value.length) return;
  const match = seriesList.value.find(s =>
    s.id === targetId || (s.tvMazeId && String(s.tvMazeId) === String(targetId))
  );
  if (match) {
    store.openTvSeriesId = null;
    await openShowModal(match, false);
  } else {
    store.openTvSeriesId = null;
  }
}

watch(() => store.openTvSeriesId, () => {
  if (store.openTvSeriesId && seriesList.value.length) maybeOpenPendingTvSeries();
});

function onLiveRefreshTv() {
  loadSeries(true);
}

onMounted(async () => {
  window.addEventListener('ucc-refresh-tv', onLiveRefreshTv);
  await loadSeries(true);
  await maybeOpenPendingTvSeries();
});

onUnmounted(() => {
  ++showRequest;
  closeTimingReview();
  window.removeEventListener('ucc-refresh-tv', onLiveRefreshTv);
});

const tvLibExternalFilterCount = computed(() => (statusFilter.value !== 'all' ? 1 : 0));
const tvLibTotalFilterCount = computed(() => tvLibExternalFilterCount.value + countActiveFilters(tvFacetState.value));

function clearAllTvLibraryFilters() {
  statusFilter.value = 'all';
  searchLocal.value = '';
  tvFacetState.value.query = '';
  tvFacetState.value.facets = {};
  tvFacetState.value.ranges = {};
  tvFacetState.value.advisories = {};
  tvFacetState.value.hideUnknownAdvisory = false;
  tvFacetState.value.sort = 'recent';
  tvFacetState.value.sortDir = 'desc';
}

const addedOnlyTv = computed(() => {
  const existingTitles = new Set(seriesList.value.map(s => (s.title || '').toLowerCase()));
  return (store.savedLibrary || [])
    .filter(it => it.domain === 'tv' && !existingTitles.has((it.title || '').toLowerCase()))
    .map(it => ({
      id: it.id || `added_tv_${it.title}`,
      _savedId: it.id,
      _isAddedOnly: true,
      tvMazeId: Number(String(it.sourceId || '').replace(/\D+/g, '')) || 0,
      title: it.title,
      year: it.year || '',
      posterUrl: it.coverUrl || '',
      rating: it.rating || 0,
      genres: it.genres || [],
      watchStatus: 'unstarted',
      localEpisodeCount: 0,
      matchPct: 82
    }));
});

const tvLibraryPool = computed(() => {
  const baseKnown = [...addedOnlyTv.value, ...seriesList.value];
  const liveDlTv = getUnmatchedActiveDownloadsForDomain('tv', baseKnown).map(dl => ({
    id: `dl_tv_${dl.uid}`,
    _isDownloadingOnly: true,
    _activeDl: dl,
    tvMazeId: 0,
    title: dl.cleanTitle,
    year: dl.year || '',
    posterUrl: dl.coverUrl || '',
    rating: dl.rating || 0,
    genres: dl.genres || [],
    watchStatus: 'unstarted',
    localEpisodeCount: 0,
    lastWatchedEp: dl.seasonTag || '',
    matchPct: 95
  }));
  return [...liveDlTv, ...baseKnown];
});

const filteredSeries = computed(() => {
  const base = tvLibraryPool.value.filter(s => {
    const isDlNow = !!getActiveMediaDownload('tv', s);
    if (statusFilter.value === 'in_progress' && s.watchStatus !== 'in_progress') return false;
    if (statusFilter.value === 'unstarted' && s.watchStatus !== 'unstarted') return false;
    if (statusFilter.value === 'finished' && s.watchStatus !== 'finished') return false;
    if (statusFilter.value === 'last_watched' && !(s.lastWatchedTs > 0)) return false;
    if (statusFilter.value === 'local' && !(s.localEpisodeCount > 0) && !isDlNow) return false;
    if (statusFilter.value === 'added_only' && s.localEpisodeCount > 0) return false;
    return true;
  });
  const sorted = sortFacetItems(applyFacetFilters(base, tvFacetSchema, tvFacetState.value), tvFacetSchema, tvFacetState.value);
  const dlFirst = [];
  const rest = [];
  for (const s of sorted) {
    if (getActiveMediaDownload('tv', s)) dlFirst.push(s);
    else rest.push(s);
  }
  return dlFirst.length ? [...dlFirst, ...rest] : sorted;
});

const liveCouple = computed(() => {
  const w = Number(editWife.value) || 0;
  const h = Number(editHusband.value) || 0;
  if (w > 0 && h > 0) return ((w + h) / 2).toFixed(1);
  return Math.max(w, h) > 0 ? String(Math.max(w, h)) : '';
});

const currentSeasonObj = computed(() => {
  if (!detail.value?.seasons?.length) return null;
  return detail.value.seasons.find(x => x.season === activeSeason.value) || detail.value.seasons[0];
});

async function searchOnlineShows() {
  const q = onlineQuery.value.trim();
  if (!q) return;
  onlineBusy.value = true;
  try {
    const r = await api(`/api/tvseries/search?q=${encodeURIComponent(q)}`);
    if (r?.ok) onlineResults.value = r.results || [];
    else notify(r.message || 'TVMaze search failed', true);
  } catch (err) {
    notify(err?.message || 'TVMaze search failed', true);
  } finally {
    onlineBusy.value = false;
  }
}

async function trackShow(sh) {
  const r = await api('/api/tvseries/save', {
    tvMazeId: sh.tvMazeId,
    title: sh.title,
    year: sh.year,
    imdbId: sh.imdbId,
    rating: sh.rating,
    showStatus: sh.showStatus,
    posterUrl: sh.posterUrl,
    genres: sh.genres,
    summary: sh.summary,
    watchStatus: 'unstarted'
  });
  notify(r.message, !r.ok);
  await loadSeries(false);
}

let showRequest = 0;
watch(modalOpen, open => {
  if (!open) { ++showRequest; modalLoading.value = false; closeTimingReview(); }
}, { flush: 'sync' });
async function openShowModal(s, fromOnline = false) {
  const request = ++showRequest;
  modalOpen.value = true;
  modalLoading.value = true;
  detail.value = null;
  dlResults.value = [];
  brokenPhotos.value = {};
  try {
    const id = fromOnline ? `tvmaze_${s.tvMazeId}` : s.id;
    const mz = s.tvMazeId || 0;
    const r = await api(`/api/tvseries/details/${encodeURIComponent(id)}?tvMazeId=${mz}&title=${encodeURIComponent(s.title || '')}`);
    if (request !== showRequest || !modalOpen.value) return;
    if (r?.ok) {
      detail.value = {
        ...r,
        certificate: r.certificate || s.certificate || '',
        fsk: r.fsk || s.fsk || '',
        bbfc: r.bbfc || s.bbfc || '',
        ratingReason: r.ratingReason || s.ratingReason || '',
        parentsGuide: (r.parentsGuide && Object.keys(r.parentsGuide).length) ? r.parentsGuide : (s.parentsGuide || {}),
        countries: (r.countries || []).length ? r.countries : (s.countries || []),
        languages: (r.languages || []).length ? r.languages : (s.languages || []),
        studios: (r.studios || []).length ? r.studios : (s.studios || []),
        network: r.network || s.network || '',
        keywords: (r.keywords || []).length ? r.keywords : (s.keywords || [])
      };
      const t = r.tracked || s;
      editStatus.value = t.watchStatus || 'unstarted';
      editResume.value = t.resumeAt || '';
      editLastEp.value = t.lastWatchedEp || '';
      editWife.value = t.wifeScore || 0;
      editHusband.value = t.husbandScore || 0;
      editNotes.value = t.notes || '';
      editAudioLang.value = t.preferredAudioLang || '';
      editSubLang.value = t.preferredSubLang || '';
      launchSubChanged.value = false;
      activeSeason.value = r.seasons?.[0]?.season || 1;
    } else {
      notify(r?.message || 'Could not load TV show details.', true);
    }
  } catch (err) {
    if (request === showRequest) notify(`Could not load TV show details: ${err?.message || err}`, true);
  } finally {
    if (request === showRequest) modalLoading.value = false;
  }
}

async function saveShowReview() {
  if (!detail.value) return;
  saving.value = true;
  try {
    const r = await api('/api/tvseries/save', {
      id: detail.value.id,
      tvMazeId: detail.value.tvMazeId || 0,
      title: detail.value.title,
      imdbId: detail.value.imdbId || '',
      posterUrl: detail.value.posterUrl || '',
      summary: detail.value.summary || '',
      rating: detail.value.rating || 0,
      showStatus: detail.value.showStatus || '',
      totalSeasons: detail.value.seasons?.length || 0,
      totalEpisodes: (detail.value.seasons || []).reduce((acc, sn) => acc + (sn.episodeCount || 0), 0),
      watchStatus: editStatus.value,
      resumeAt: editResume.value,
      lastWatchedEp: editLastEp.value,
      wifeScore: Number(editWife.value) || 0,
      husbandScore: Number(editHusband.value) || 0,
      notes: editNotes.value,
      preferredAudioLang: editAudioLang.value,
      preferredSubLang: editSubLang.value
    });
    notify(r.message, !r.ok);
    await loadSeries(false);
  } catch (err) {
    notify(err?.message || 'Could not save TV show review.', true);
  } finally {
    saving.value = false;
  }
}

async function toggleEpisode(ep) {
  if (!detail.value) return;
  const nextVal = !ep.watched;
  const r = await api('/api/tvseries/save', {
    id: detail.value.id,
    tvMazeId: detail.value.tvMazeId || 0,
    title: detail.value.title,
    imdbId: detail.value.imdbId || '',
    posterUrl: detail.value.posterUrl || '',
    totalSeasons: detail.value.seasons?.length || 0,
    totalEpisodes: (detail.value.seasons || []).reduce((acc, sn) => acc + (sn.episodeCount || 0), 0),
    toggleEpisode: ep.code,
    episodeWatched: nextVal
  });
  if (r?.ok) {
    ep.watched = nextVal;
    if (nextVal) {
      editLastEp.value = ep.code;
      editStatus.value = r.series?.watchStatus || 'in_progress';
    }
    notify(`${ep.code} marked ${nextVal ? 'Watched ✓' : 'Unwatched'}`);
    loadSeries(false);
  }
}

async function markEpisodesBatch(episodes, watched, label) {
  if (!detail.value || !episodes?.length) return;
  const codes = episodes.map(e => e.code).filter(Boolean);
  const r = await api('/api/tvseries/save', {
    id: detail.value.id,
    tvMazeId: detail.value.tvMazeId || 0,
    title: detail.value.title,
    imdbId: detail.value.imdbId || '',
    posterUrl: detail.value.posterUrl || '',
    totalSeasons: detail.value.seasons?.length || 0,
    totalEpisodes: (detail.value.seasons || []).reduce((acc, sn) => acc + (sn.episodeCount || 0), 0),
    batchEpisodes: codes,
    episodeWatched: watched
  });
  if (r?.ok) {
    for (const ep of episodes) ep.watched = watched;
    editStatus.value = r.series?.watchStatus || (watched ? 'in_progress' : 'unstarted');
    notify(`${label}: marked ${codes.length} episode(s) ${watched ? 'Watched ✓' : 'Unwatched'}`);
    loadSeries(false);
  }
}

async function batchFetchSeasonSubs() {
  if (timingBusy.value || seasonSubBusy.value || epSubBusyCode.value) return;
  closeTimingReview();
  const localEps = (currentSeasonObj.value?.episodes || []).filter(e => e.hasLocalFile && e.localPath);
  if (!localEps.length) { notify('No downloaded local episodes in this season to fetch subtitles for.', true); return; }
  const targetLang = (editSubLang.value && editSubLang.value !== 'off')
    ? editSubLang.value
    : effectiveDlLang.value;
  seasonSubBusy.value = true;
  try {
    notify(`Batch-fetching verified ${targetLang.toUpperCase()} subtitles for ${localEps.length} episode(s) in Season ${activeSeason.value}...`);
    const r = await api('/api/cinema/subpatch-batch', {
      items: localEps.map(e => ({ filePath: e.localPath, imdbId: detail.value?.imdbId || '' })),
      lang: targetLang,
      maxCount: localEps.length
    });
    notify(r?.message || 'Batch subtitle fetch complete.', !r?.ok);
    if (r?.downloaded > 0 && detail.value) {
      await openShowModal(detail.value, false);
    }
  } finally {
    seasonSubBusy.value = false;
  }
}

const timingRows = ref([]);
const timingBusy = ref(false);
let timingEpoch = 0;
function closeTimingReview() {
  timingEpoch++;
  timingRows.value = [];
  timingBusy.value = false;
}
watch([detail, activeSeason], closeTimingReview, { flush: 'sync' });
async function previewEpisodeRow(row, epoch) {
  row.preview = null;
  row.checked = false;
  row.status = 'Reading reference cues…';
  try {
    const result = await api('/api/wave4/cinema/auto-align-sub', { path: row.path, subPath: row.subPath, dryRun: true });
    if (epoch !== timingEpoch) return;
    row.status = result?.message || 'No timing result.';
    if (result?.ok && result.hasChange && result.reviewId && result.subPath === row.subPath) {
      row.preview = result;
      row.checked = true;
    }
  } catch (error) {
    row.status = 'Could not check the timing. ' + String(error?.message || '');
  }
}
async function reviewEpisodeTiming(episodes) {
  if (timingBusy.value || seasonSubBusy.value || epSubBusyCode.value) return;
  if (!episodes.length) return notify('No local episodes in this season to check.', true);
  const epoch = ++timingEpoch;
  timingBusy.value = true;
  const paths = new Set();
  timingRows.value = episodes.filter(ep => {
    const key = ep.localPath.replaceAll('/', '\\').toLowerCase();
    if (paths.has(key)) return false;
    paths.add(key);
    return true;
  }).map(ep => ({ path: ep.localPath, code: ep.code, subPath: '', files: [], status: 'Waiting' }));
  try {
    for (const row of timingRows.value) {
      if (epoch !== timingEpoch) break;
      try {
        const listing = await api('/api/wave4/cinema/sub-files?path=' + encodeURIComponent(row.path));
        if (epoch !== timingEpoch) break;
        row.files = listing?.files || [];
        if (!row.files.length) { row.status = 'No matching SRT for this episode.'; continue; }
        const language = (editSubLang.value && editSubLang.value !== 'off') ? editSubLang.value : effectiveDlLang.value;
        const aliases = { de: ['de','deu','ger','german'], en: ['en','eng','english'], tr: ['tr','tur','turkish'] };
        const preferred = row.files.filter(f => (aliases[language] || [language]).includes(f.fileName.toLowerCase().split('.').at(-2)));
        row.subPath = preferred.length === 1 ? preferred[0].filePath : row.files.length === 1 ? row.files[0].filePath : '';
        if (!row.subPath) { row.status = 'Choose a subtitle and check it.'; continue; }
        await previewEpisodeRow(row, epoch);
      } catch {
        row.status = 'Could not read the subtitle list.';
      }
    }
  } finally { if (epoch === timingEpoch) timingBusy.value = false; }
}
function batchSyncSeasonSubs() {
  return reviewEpisodeTiming((currentSeasonObj.value?.episodes || []).filter(ep => ep.hasLocalFile && ep.localPath));
}
async function checkOneTiming(row) {
  if (timingBusy.value || !row.subPath) return;
  const epoch = timingEpoch;
  timingBusy.value = true;
  try { await previewEpisodeRow(row, epoch); }
  finally { if (epoch === timingEpoch) timingBusy.value = false; }
}
const reviewedEpisodes = computed(() => timingRows.value.filter(row => row.checked && row.preview?.reviewId && row.preview.subPath === row.subPath));
async function saveEpisodeTiming(restoreRow = null) {
  if (timingBusy.value) return;
  const epoch = timingEpoch;
  if (!modalOpen.value || (restoreRow && (!timingRows.value.includes(restoreRow) ||
      !restoreRow.files.some(f=>f.filePath===restoreRow.subPath && f.hasAlignBackup)))) return;
  const seen = new Set();
  const selected = (restoreRow ? [restoreRow] : reviewedEpisodes.value).filter(row => {
    const id = row.subPath.toLowerCase();
    if (seen.has(id)) return false;
    seen.add(id);
    return true;
  }).map(row => ({ row, path: row.path, subPath: row.subPath, reviewId: row.preview?.reviewId }));
  if (!selected.length) return;
  timingBusy.value = true;
  try {
    if (!await askConfirm({ title: restoreRow ? 'Restore the original subtitle?' : 'Save reviewed subtitle timing?',
      message: restoreRow ? restoreRow.subPath : 'Update ' + selected.length + ' selected SRT files. UCC keeps each original for restore.',
      confirmText: restoreRow ? 'Restore original' : 'Save selected' })) return;
    for (const {row, path, subPath, reviewId} of selected) {
      if (epoch !== timingEpoch || !modalOpen.value) break;
      if (!timingRows.value.includes(row) || row.path !== path || row.subPath !== subPath ||
          (!restoreRow && (!row.checked || row.preview?.reviewId !== reviewId))) continue;
      try {
        const r = restoreRow ? await api('/api/wave4/cinema/rollback-sub-align', { subPath: row.subPath }) :
          await api('/api/wave4/cinema/auto-align-sub', { path: row.path, subPath: row.subPath, dryRun: false, reviewId: row.preview.reviewId });
        row.status = r?.message || 'The result could not be verified. Check the file.';
        const file = row.files.find(f => f.filePath === row.subPath);
        if (file && r?.ok) file.hasAlignBackup = !restoreRow;
      } catch { row.status = 'The result could not be verified. Check the file.'; }
      row.checked = false;
      row.preview = null;
    }
  } finally { if (epoch === timingEpoch) timingBusy.value = false; }
}

async function rescanThisShow() {
  if (!detail.value) return;
  await loadSeries(true);
  await openShowModal(detail.value, false);
  notify(`Rescanned local episodes for '${detail.value?.title || 'series'}'.`);
}

async function playLocalEpisode(seriesId, epCode, filePath, resumeAt = '', startFromZero = false) {
  const r = await api('/api/tvseries/play-episode', {
    seriesId, epCode, filePath, resumeAt, startFromZero,
    audioLang: editAudioLang.value || '',
    subLang: launchSubChanged.value ? editSubLang.value : ''
  });
  notify(r.message, !r.ok);
  loadSeries(false);
}

async function playNextFromCard(s, ev) {
  ev?.stopPropagation();
  await quickAutoTuneAndLaunch('tv', s);
  loadSeries(false);
}

async function fetchEpisodeGermanSub(ep, ev) {
  ev?.stopPropagation();
  if (timingBusy.value || seasonSubBusy.value || epSubBusyCode.value) return;
  closeTimingReview();
  const targetLang = (editSubLang.value && editSubLang.value !== 'off')
    ? editSubLang.value
    : effectiveDlLang.value;
  epSubBusyCode.value = ep.code;
  try {
    notify(`Fetching & verifying ${targetLang.toUpperCase()} subtitle for ${ep.code}...`);
    const r = await api('/api/cinema/subpatch', {
      path: ep.localPath,
      lang: targetLang,
      imdbId: detail.value?.imdbId || ''
    });
    if (r?.ok && Array.isArray(r.externalSubLangs)) {
      ep.externalSubLangs = r.externalSubLangs;
    }
    notify(r?.message || 'Subtitle search finished.', !r?.ok && !r?.openedSearch);
  } finally {
    epSubBusyCode.value = '';
  }
}

function syncEpisodeSubtitle(ep, ev) {
  ev?.stopPropagation();
  if (ep?.localPath) return reviewEpisodeTiming([ep]);
}

async function findSeasonPacks() {
  if (!detail.value || !currentSeasonObj.value) return;
  dlBusy.value = true;
  dlResults.value = [];
  try {
    const sn = currentSeasonObj.value.season;
    notify(`Searching Season ${sn} packs for '${detail.value.title}'...`);
    const r = await api(`/api/tvseries/season-downloads?title=${encodeURIComponent(detail.value.title)}&season=${sn}&imdbId=${encodeURIComponent(detail.value.imdbId || '')}&lang=${encodeURIComponent(effectiveDlLang.value)}`);
    if (r?.ok) {
      dlResults.value = r.results || [];
      notify(`Found ${dlResults.value.length} release(s) for Season ${sn}!`);
    }
  } catch (err) {
    notify(err?.message || 'Season search failed.', true);
  } finally {
    dlBusy.value = false;
  }
}

async function launchMagnet(item) {
  const r = await api('/api/tvseries/magnet', {
    magnet: item.magnet,
    label: item.title,
    seriesTitle: detail.value?.title || ''
  });
  notify(r.message, !r.ok);
  if (r?.ok && detail.value) {
    ensureSavedLibraryOnDownloadStart('tv', detail.value);
  }
}

async function copyMagnet(item) {
  try {
    await navigator.clipboard.writeText(item.magnet);
    notify('Copied magnet link to clipboard!');
  } catch {
    notify('Copy failed — use Download button directly.', true);
  }
}

function statusBadge(st) {
  if (st === 'finished') return { cls: 'badge-emerald', txt: 'Finished' };
  if (st === 'in_progress') return { cls: 'badge-cyan', txt: '▶ Started' };
  return { cls: 'badge-amber', txt: 'Not Started' };
}

function openSeriesQuickMenu(evt, s) {
  showPosterQuickMenu(evt, {
    title: s.title,
    subtitle: `${s.year || 'TV Series'}${s.localEpisodeCount > 0 ? ` • ${s.localEpisodeCount} local eps` : ''}`,
    actions: [
      s.localEpisodeCount > 0 && s.nextLocalEpisode
        ? { label: s.resumeEpisode && s.resumeAt ? `Resume ${s.resumeEpisode} (${s.resumeAt})` : `Play Next: ${s.nextLocalEpisode}`, icon: 'play', hue: 'emerald', run: () => playNextFromCard(s) }
        : null,
      { label: 'Episodes, Cast & Season Pack Downloads', icon: 'list', hue: 'indigo', run: () => openShowModal(s, false) },
      s.localEpisodeCount > 0 ? { label: 'Watch Together With Friends', icon: 'users', hue: 'pink', run: () => openWatchOrPlayTogether('tv', s) } : null,
      { label: 'Custom Auto-Tune Recipe', icon: 'sliders', hue: 'cyan', run: () => openAutoTuneModal('tv', s) },
      { label: 'Collections & Labels', icon: 'tag', hue: 'teal', run: () => openCollectionPicker('tv', { itemId: s.id, title: s.title, subtitle: s.year ? String(s.year) : 'TV Series', coverUrl: s.posterUrl || '', source: 'tv' }) }
    ]
  });
}
</script>

<template>
  <div>
    <GlassStudioRibbon
      ribbon-id="tv_series_studio"
      title="TV Series Folder Scanner, Watched Diary &amp; Season Acquire"
      icon="tv"
      hue="indigo"
      :default-open="false"
      :pills="[
        { text: `${seriesList.length} Series`, cls: 'badge-indigo' },
        { text: defaultRoot, cls: 'badge-cyan' }
      ]"
    >
      <template #actions>
        <button class="btn btn-sm btn-teal" :disabled="tvSubAuditBusy" @click="scanTvSubtitleHealth(false)">
          <BreezeIcon name="subtitles" :size="12" /> {{ tvSubAuditBusy ? 'Scanning Subs...' : 'Scan & Heal TV Subs' }}
        </button>
        <button class="btn btn-sm btn-indigo" @click="emit('open-discover')">
          <BreezeIcon name="compass" :size="12" /> + Discover Shows
        </button>
        <button class="btn btn-sm btn-cyan" @click="loadSeries(true)"><BreezeIcon name="refresh" :size="11" /> Rescan</button>
      </template>
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <div style="font-size:12.5px;color:var(--text-muted);">
          Track local &amp; added series with Last Watched, scores, notes &amp; cast photos. Local auto-detect folder: <code>{{ defaultRoot }}</code>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-pink" @click="setViewPref('brain', 'subTab', 'diary'); switchTab('tab-brain')">
            Watched Diary (Films + TV)
          </button>
          <button class="btn btn-sm btn-indigo" @click="emit('open-discover')">
            <BreezeIcon name="compass" :size="12" /> + Find &amp; Add Shows in Discover
          </button>
          <button class="btn btn-sm btn-cyan" @click="loadSeries(true)"><BreezeIcon name="refresh" :size="11" /> Rescan Local Folders</button>
        </div>
      </div>
    </GlassStudioRibbon>

    <!-- TV SERIES LIBRARY SUBTITLE HEALTH AUDITOR & 1-CLICK AUTO-HEALER -->
    <div v-if="tvSubAuditOpen" class="card accent-teal" style="margin-bottom:14px;padding:11px 14px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          <BreezeIcon name="subtitles" :size="15" />
          <strong style="font-size:13.5px;">TV Episode Subtitle Match &amp; Sync Auditor</strong>
          <template v-if="tvSubAuditData">
            <span class="badge badge-emerald">{{ tvSubAuditData.healthyCount }} Healthy</span>
            <span v-if="tvSubAuditData.issueCount > 0" class="badge badge-amber">{{ tvSubAuditData.issueCount }} Need Healing</span>
            <span class="badge badge-cyan">{{ tvSubAuditData.totalScanned }} Scanned ({{ tvSubAuditData.scannedMs }} ms)</span>
          </template>
        </div>
        <div class="btn-row">
          <button
            v-if="tvSubAuditData?.issueCount > 0"
            class="btn btn-sm btn-emerald"
            :disabled="tvSubHealBusy"
            @click="healTvSubtitles(null)"
          >
            <BreezeIcon name="sparkles" :size="11" /> {{ tvSubHealBusy ? 'Healing All...' : `1-Click Heal All (${tvSubAuditData.issueCount})` }}
          </button>
          <button class="btn btn-sm btn-cyan" :disabled="tvSubAuditBusy" @click="scanTvSubtitleHealth(true)">
            <BreezeIcon name="refresh" :size="11" /> Re-Probe
          </button>
          <button class="btn btn-sm btn-rose" @click="tvSubAuditOpen = false"><BreezeIcon name="x" :size="12" /></button>
        </div>
      </div>
      <div v-if="tvSubAuditBusy" style="font-size:12px;color:var(--text-muted);padding:6px 0;">
        Checking all TV Series episode subtitles for wrong episodes, forced-only tracks, PAL/NTSC 25↔23.976 FPS speed drift &amp; ad spam...
      </div>
      <div v-else-if="tvSubAuditData && !tvSubAuditData.findings?.length" style="font-size:12.5px;color:var(--text-emerald);padding:4px 0;">
        ✓ Every scanned TV Series episode subtitle matches its video runtime, dialogue density, and framerate!
      </div>
      <div v-else-if="tvSubAuditData?.findings?.length" style="max-height:220px;overflow-y:auto;display:flex;flex-direction:column;gap:6px;">
        <div
          v-for="fd in tvSubAuditData.findings"
          :key="fd.srtPath"
          style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:8px;padding:6px 10px;font-size:12px;"
        >
          <div style="min-width:0;flex:1;">
            <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
              <strong>{{ fd.title }}</strong>
              <span v-if="fd.episodeCode" class="badge badge-indigo">{{ fd.episodeCode }}</span>
              <span class="badge badge-cyan">{{ fd.lang }}</span>
              <span class="badge" :class="fd.severity === 'critical' ? 'badge-rose' : 'badge-amber'">{{ fd.issueCode }}</span>
              <span style="color:var(--text-muted);font-size:11px;">{{ fd.cueCount }} cues • {{ fd.subSpanMin }}m / {{ fd.videoDurationMin }}m ({{ fd.coveragePct }}%)</span>
            </div>
            <div style="font-size:11px;color:var(--text-muted);margin-top:2px;">{{ fd.summary }}</div>
          </div>
          <button class="btn btn-sm btn-emerald" :disabled="tvSubHealBusy" @click="healTvSubtitles(fd)">
            {{ tvSubHealBusy ? 'Healing...' : '1-Click Heal' }}
          </button>
        </div>
      </div>
    </div>

    <UniversalFacetBar
      :schema="tvFacetSchema"
      :items="seriesList"
      :state="tvFacetState"
      :total-filtered="filteredSeries.length"
      :show-enrich="true"
      :external-active-count="tvLibExternalFilterCount"
      default-sort="recent"
      default-sort-dir="desc"
      @reset="clearAllTvLibraryFilters"
      @enriched="loadSeries(false)"
    />

    <div class="btn-row" style="margin-bottom:13px;">
      <button v-for="[v, l] in [['all',`All Series (${seriesList.length})`],['local','Downloaded / Local'],['added_only','Added (Not Downloaded)'],['last_watched','Last Watched'],['in_progress','Started'],['unstarted','Not Started'],['finished','Finished']]" :key="v" class="chip" :class="{ active: statusFilter === v }" @click="statusFilter = v">
        {{ l }}
      </button>
      <button
        v-if="tvLibTotalFilterCount > 0"
        class="btn btn-sm btn-amber"
        title="Reset all active TV status chips, search &amp; facet filters"
        @click="clearAllTvLibraryFilters"
      >
        <BreezeIcon name="x" :size="11" /> Clear All Filters ({{ tvLibTotalFilterCount }})
      </button>
      <span v-if="!isSoloMode" style="display:inline-flex;align-items:center;gap:3px;margin-left:auto;">
        <span style="font-size:11px;color:var(--text-dim);margin-right:3px;">Rank For:</span>
        <button v-for="[mk, ml] in [['couple','Both'],['wife', householdProf.partnerUserName || 'Partner'],['husband', householdProf.primaryUserName || 'Primary']]" :key="mk" class="btn btn-sm" :class="[mk === 'wife' ? 'btn-pink' : mk === 'husband' ? 'btn-cyan' : 'btn-emerald', store.tasteMode === mk ? 'tab-active' : 'tab-idle']" :title="`Rank recommendations for ${ml}`" @click="store.tasteMode = mk">{{ ml }}</button>
      </span>
    </div>

    <div v-if="!filteredSeries.length" class="card accent-indigo" style="text-align:center;padding:28px;color:var(--text-muted);">
      <div style="margin-bottom:12px;">No tracked TV series in this view yet — discover acclaimed shows, track episodes, and grab season packs in 1 click!</div>
      <button class="btn btn-indigo" @click="emit('open-discover')">
        <BreezeIcon name="compass" :size="13" /> + Find &amp; Add Shows in Discover
      </button>
    </div>

    <div v-else class="poster-grid">
      <div v-for="s in filteredSeries" :key="s.id" class="poster-card" @click="s._isDownloadingOnly ? switchTab('tab-downloads') : openShowModal(s, !!s._isAddedOnly && s.tvMazeId > 0)" @contextmenu.prevent="openSeriesQuickMenu($event, s)" style="cursor:pointer;">
        <div class="poster-wrap">
          <div v-if="!s._isDownloadingOnly" class="poster-quick-dock" @click.stop>
            <button v-if="s.localEpisodeCount > 0 && s.nextLocalEpisode" class="btn btn-sm btn-emerald" title="Play Next Local Episode" @click="playNextFromCard(s, $event)"><BreezeIcon name="play" :size="12" /></button>
            <button v-if="s.localEpisodeCount > 0" class="btn btn-sm btn-pink" title="Watch Together With Friends" @click="openWatchOrPlayTogether('tv', s)"><BreezeIcon name="users" :size="12" /></button>
            <button class="btn btn-sm btn-cyan" title="Auto-Tune Recipe" @click="openAutoTuneModal('tv', s)"><BreezeIcon name="sliders" :size="12" /></button>
            <button class="btn btn-sm btn-indigo" title="Episodes &amp; Season Packs" @click="openShowModal(s, !!s._isAddedOnly && s.tvMazeId > 0)"><BreezeIcon name="list" :size="12" /></button>
          </div>
          <img v-if="s.posterUrl" class="poster-img" loading="lazy" :src="s.posterUrl" :alt="s.title" />
          <div v-else class="poster-img" style="display:flex;flex-direction:column;align-items:center;justify-content:center;background:linear-gradient(135deg,var(--bg-oled),var(--bg-card));padding:12px;text-align:center;">
            <span style="font-size:12px;font-weight:700;color:var(--text-dim);">{{ s._isDownloadingOnly ? 'DOWNLOADING' : 'NO POSTER' }}</span>
            <span style="font-size:13px;font-weight:800;color: var(--text-main);margin-top:8px;">{{ s.title }}</span>
          </div>
          <IosDownloadOverlay :download="getActiveMediaDownload('tv', s)" />
          <div class="poster-overlay-top">
            <span
              v-if="getActiveMediaDownload('tv', s)"
              class="badge badge-cyan"
              style="cursor:pointer;"
              title="Open Downloads &amp; Queue Manager"
              @click.stop="switchTab('tab-downloads')"
            >⬇ {{ formatDownloadingBadge(getActiveMediaDownload('tv', s)) }}</span>
            <span v-else class="badge" :class="statusBadge(s.watchStatus).cls">{{ statusBadge(s.watchStatus).txt }}</span>
            <span v-if="s.downloadedTs && s.downloadedTs >= (Date.now()/1000 - 7*86400)" class="badge badge-emerald">NEW</span>
            <span v-if="matchPctForMode(s)" class="badge badge-teal" :title="(s.matchReasons || []).join(' • ')">{{ matchPctForMode(s) }}%</span>
            <span v-if="s.coupleScore > 0" class="badge badge-pink">Couple {{ s.coupleScore }}</span>
          </div>
          <div class="poster-gradient-bottom">
            <span v-if="s.lastWatchedEp" class="badge badge-cyan">{{ s.lastWatchedEp }}</span>
            <span v-if="s.resumeAt" class="badge badge-amber">At {{ s.resumeAt }}</span>
            <span v-if="s.localEpisodeCount > 0" class="badge badge-emerald">{{ s.localEpisodeCount }} eps</span>
            <span v-if="s.certificate" class="badge badge-amber">{{ s.certificate }}</span>
            <span v-if="s.fsk" class="badge badge-copper">FSK {{ s.fsk }}</span>
            <span v-if="s.watchedCount > 0" class="badge badge-cyan">{{ s.watchedCount }}/{{ s.totalEpisodes || '?' }}</span>
            <span v-for="lbl in getItemLabels('tv', s.id).slice(0, 2)" :key="lbl" class="badge badge-teal">{{ lbl }}</span>
          </div>
        </div>
        <div class="poster-body">
          <div class="poster-title" :title="s.title">{{ s.title }}</div>
          <div class="poster-sub">
            {{ s.year || '' }}{{ s.rating ? ` • ★ ${s.rating}` : '' }}{{ s.lastWatched ? ` • ${s.lastWatched.slice(0,10)}` : '' }}
          </div>
          <div class="btn-row" style="gap:4px;margin-top:6px;">
            <button v-if="s.localEpisodeCount > 0" class="btn btn-sm btn-emerald" style="flex:1;" @click="playNextFromCard(s, $event)">
              {{ s.resumeEpisode && s.resumeAt ? `▶ Resume ${s.resumeEpisode} (${s.resumeAt})` : (s.nextLocalEpisode ? `▶ Play Next (${s.nextLocalEpisode})` : '▶ Play Next Episode') }}
            </button>
            <button v-else-if="getActiveMediaDownload('tv', s)" class="btn btn-sm btn-emerald" style="flex:1;" @click.stop="switchTab('tab-downloads')">
              <BreezeIcon name="download" :size="12" /> {{ formatDownloadingBadge(getActiveMediaDownload('tv', s)) }}
            </button>
            <button v-if="s.localEpisodeCount > 0" class="btn btn-sm btn-pink" title="Watch Series Together With Friends (Zero-Download Stream or Dual-Local mpv Sync)" @click.stop="openWatchOrPlayTogether('tv', s)">
              <BreezeIcon name="users" :size="12" />
            </button>
            <button class="btn btn-sm btn-cyan" title="Auto-Optimal Recipe &amp; Star-Rated Combo Matrix" @click.stop="openAutoTuneModal('tv', s)">
              <BreezeIcon name="sliders" :size="12" />
            </button>
            <button class="btn btn-sm btn-teal" title="Add to Collection / Custom Labels" @click.stop="openCollectionPicker('tv', { itemId: s.id, title: s.title, subtitle: s.year ? String(s.year) : 'TV Series', coverUrl: s.posterUrl || '', source: 'tv' })">
              <BreezeIcon name="tag" :size="12" />
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- TV SERIES DOSSIER, EPISODES, CAST & 1-CLICK SEASON PACK DOWNLOADER MODAL -->
    <div v-if="modalOpen" class="modal-backdrop" @click.self="modalOpen = false">
      <div class="modal-box wide" style="max-width:980px;">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;gap:8px;">
          <h2 style="font-size:17px;font-weight:800;">{{ detail?.title || 'Loading...' }} — Tracker, Cast &amp; Season Packs</h2>
          <div class="btn-row">
            <button v-if="detail && detail.localEpisodeCount > 0" class="btn btn-sm btn-emerald" @click="playNextFromCard(detail, $event)">
              ▶ Play Next Episode
            </button>
            <button v-if="detail && detail.localEpisodeCount > 0" class="btn btn-sm btn-pink" @click="modalOpen = false; openWatchOrPlayTogether('tv', detail)">
              <BreezeIcon name="users" :size="12" /> Watch Together
            </button>
            <button v-if="detail" class="btn btn-sm btn-cyan" @click="openAutoTuneModal('tv', detail)">
              <BreezeIcon name="sliders" :size="12" /> Auto-Optimal Recipe
            </button>
            <button v-if="detail" class="btn btn-sm btn-teal" @click="openCollectionPicker('tv', { itemId: detail.id, title: detail.title, subtitle: detail.year ? String(detail.year) : 'TV Series', coverUrl: detail.posterUrl || '', source: 'tv' })">
              <BreezeIcon name="tag" :size="12" /> + Collection / Label
            </button>
            <button v-if="detail" class="btn btn-sm btn-indigo" @click="rescanThisShow" title="Rescan local episode files for this series">Rescan Folder</button>
            <button class="btn btn-sm btn-rose" @click="modalOpen = false" title="Close"><BreezeIcon name="x" :size="14" /></button>
          </div>
        </div>

        <div v-if="modalLoading" style="padding:30px;text-align:center;color:var(--text-muted);">Loading seasons, episodes &amp; cast photos...</div>
        <template v-else-if="detail">
          <div style="display:flex;gap:16px;flex-wrap:wrap;margin-bottom:12px;">
            <img v-if="detail.posterUrl" :src="detail.posterUrl" style="width:130px;aspect-ratio:2/3;object-fit:cover;border-radius:10px;border:1px solid var(--border-glow);" />
            <div style="flex:1;min-width:250px;">
              <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:6px;">
                <span v-if="detail.rating > 0" class="score-pill score-imdb">★ {{ detail.rating }}</span>
                <span v-if="detail.showStatus" class="badge badge-cyan">{{ detail.showStatus }}</span>
                <span class="badge badge-gold">{{ detail.seasons?.length || 0 }} Season(s)</span>
                <span v-if="detail.imdbId" class="badge badge-gold">{{ detail.imdbId }}</span>
              </div>
              <p style="font-size:12.5px;line-height:1.5;color:var(--text-muted);">{{ detail.summary || 'No summary available.' }}</p>
              <div class="btn-row" style="margin-top:8px;flex-wrap:wrap;">
                <button
                  v-for="cl in customTvLinks"
                  :key="cl.id"
                  class="btn btn-sm"
                  :class="cl.hue ? `btn-${cl.hue}` : 'btn-cyan tab-idle'"
                  @click="openExternalUrl(cl.resolvedUrl)"
                >{{ cl.label }}</button>
                <button class="btn btn-sm btn-lime" @click="jumpToEditTvLinks">+ Edit Links</button>
              </div>
            </div>
          </div>

          <ParentsGuidePanel
            domain="tv"
            :item-id="detail.id || ''"
            :imdb-id="detail.imdbId || ''"
            :tv-maze-id="detail.tvMazeId || 0"
            :certificate="detail.certificate || ''"
            :fsk="detail.fsk || ''"
            :bbfc="detail.bbfc || ''"
            :rating-reason="detail.ratingReason || ''"
            :parents-guide="detail.parentsGuide || {}"
            :countries="detail.countries || []"
            :languages="detail.languages || []"
            :studios="detail.studios || []"
            :network="detail.network || ''"
            :keywords="detail.keywords || []"
            @updated="p => { detail = { ...detail, ...p }; loadSeries(false); }"
          />

          <!-- 3-State Status + Last Watched Episode + Resume Timestamp + Couple Scores + Notes -->
          <div class="card accent-pink" style="margin-bottom:12px;padding:10px 13px;">
            <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;margin-bottom:8px;">
              <div class="btn-row">
                <button class="btn btn-sm btn-amber" :class="(editStatus === 'unstarted') ? 'tab-active' : 'tab-idle'" @click="editStatus = 'unstarted'">Not Started</button>
                <button class="btn btn-sm btn-cyan" :class="(editStatus === 'in_progress') ? 'tab-active' : 'tab-idle'" @click="editStatus = 'in_progress'">Started / Not Finished</button>
                <button class="btn btn-sm btn-emerald" :class="(editStatus === 'finished') ? 'tab-active' : 'tab-idle'" @click="editStatus = 'finished'">Finished</button>
              </div>
              <button class="btn btn-sm btn-emerald" :disabled="saving" @click="saveShowReview">{{ saving ? 'Saving...' : 'Save Status, Scores & Notes' }}</button>
            </div>
            <div class="btn-row" style="gap:12px;margin-bottom:8px;flex-wrap:wrap;">
              <label style="font-size:12px;">Last Ep: <input type="text" class="input" v-model="editLastEp" placeholder="S01E03" style="width:74px;padding:3px 6px;" /></label>
              <label style="font-size:12px;">Resume At: <input type="text" class="input" v-model="editResume" placeholder="00:24:10" style="width:82px;padding:3px 6px;" /></label>
              <label v-if="!isSoloMode" style="font-size:12px;">{{ householdProf.partnerUserName || 'Partner' }}: <input type="number" min="0" max="10" class="input" v-model.number="editWife" style="width:48px;padding:3px 5px;" /></label>
              <label style="font-size:12px;">{{ householdProf.primaryUserName || 'Primary' }}: <input type="number" min="0" max="10" class="input" v-model.number="editHusband" style="width:48px;padding:3px 5px;" /></label>
              <span v-if="liveCouple" class="badge badge-pink">{{ isSoloMode ? 'Score' : 'Shared' }} {{ liveCouple }}/10</span>
            </div>
            <div class="btn-row" style="gap:10px;margin-bottom:8px;flex-wrap:wrap;">
              <label style="font-size:12px;display:flex;align-items:center;gap:5px;">
                <strong>Audio:</strong>
                <select class="select" v-model="editAudioLang" style="padding:3px 6px;font-size:11.5px;">
                  <option value="">Global Default ({{ (store.cinemaSettings?.preferredAudioLang || 'de').toUpperCase() }})</option>
                  <option v-for="l in LANG_OPTIONS" :key="'ta-' + l.code" :value="l.code">{{ l.label }}</option>
                </select>
              </label>
              <label style="font-size:12px;display:flex;align-items:center;gap:5px;">
                <strong>Text / Sub:</strong>
                <select class="select" v-model="editSubLang" @change="launchSubChanged = true" style="padding:3px 6px;font-size:11.5px;">
                  <option value="">Global Default ({{ store.cinemaSettings?.subtitlesMode === 'off' ? 'OFF' : (store.cinemaSettings?.preferredSubLang || 'de').toUpperCase() }})</option>
                  <option value="off">Off (No Subtitles)</option>
                  <option v-for="l in LANG_OPTIONS" :key="'ts-' + l.code" :value="l.code">{{ l.label }}</option>
                </select>
              </label>
              <span style="font-size:11px;color:var(--text-dim);">Applies to Play, Resume &amp; Next Episode</span>
            </div>
            <textarea class="input" v-model="editNotes" rows="2" style="width:100%;font-size:12px;" placeholder="Series notes, where we stopped, favorite episodes..."></textarea>
          </div>

          <!-- Cast With Roles & Photos -->
          <div v-if="detail.cast?.length" class="card accent-gold" style="margin-bottom:12px;padding:10px 13px;">
            <strong style="font-size:12.5px;display:block;margin-bottom:6px;">Cast (Roles &amp; Photos)</strong>
            <div style="display:flex;gap:8px;overflow-x:auto;padding-bottom:4px;">
              <div v-for="c in detail.cast" :key="c.name" style="min-width:138px;display:flex;align-items:center;gap:7px;background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:8px;padding:5px 7px;flex-shrink:0;">
                <img v-if="c.photoUrl && !brokenPhotos[c.name]" :src="c.photoUrl" referrerpolicy="no-referrer" @error="brokenPhotos[c.name] = true" style="width:36px;height:46px;object-fit:cover;border-radius:5px;" />
                <div style="min-width:0;">
                  <div style="font-size:11.5px;font-weight:700;color: var(--text-main);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;max-width:85px;">{{ c.name }}</div>
                  <div style="font-size:10px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;max-width:85px;">{{ c.role }}</div>
                </div>
              </div>
            </div>
          </div>

          <!-- Season Tabs + 1-Click Season Pack Downloader + Episode Checklist -->
          <div class="card accent-indigo" style="padding:10px 13px;">
            <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;margin-bottom:8px;">
              <div class="btn-row">
                <button
                  v-for="sn in detail.seasons"
                  :key="sn.season"
                  class="chip"
                  :class="{ active: activeSeason === sn.season }"
                  @click="activeSeason = sn.season; dlResults = []"
                >
                  Season {{ sn.season }} ({{ sn.episodeCount }})
                </button>
              </div>
              <div class="btn-row" style="flex-wrap:wrap;">
                <button v-if="currentSeasonObj?.episodes?.length" class="btn btn-sm btn-emerald" @click="markEpisodesBatch(currentSeasonObj.episodes, true, `Season ${activeSeason}`)">Mark S{{ activeSeason }} Watched</button>
                <button v-if="currentSeasonObj?.episodes?.length" class="btn btn-sm btn-amber" @click="markEpisodesBatch(currentSeasonObj.episodes, false, `Season ${activeSeason}`)">Unmark S{{ activeSeason }}</button>
                <button v-if="detail.seasons?.length > 1" class="btn btn-sm btn-teal" @click="markEpisodesBatch(detail.seasons.flatMap(s => s.episodes || []), true, 'Entire Series')">Mark All Seasons</button>
                <button v-if="detail.seasons?.length > 1" class="btn btn-sm btn-rose" @click="markEpisodesBatch(detail.seasons.flatMap(s => s.episodes || []), false, 'Entire Series')">Reset Series</button>
                <button v-if="currentSeasonObj?.episodes?.some(e => e.hasLocalFile)" class="btn btn-sm btn-cyan" :disabled="seasonSubBusy || timingBusy || !!epSubBusyCode" @click="batchFetchSeasonSubs">{{ seasonSubBusy ? 'Working...' : `Batch Subs S${activeSeason}` }}</button>
                <button v-if="currentSeasonObj?.episodes?.some(e => e.hasLocalFile)" class="btn btn-sm btn-teal" :disabled="seasonSubBusy || timingBusy || !!epSubBusyCode" title="Check each local episode against a full embedded reference" @click="batchSyncSeasonSubs">Review S{{ activeSeason }} timing</button>
                <select class="select" v-model="dlLang" style="padding:4px 7px;font-size:11.5px;">
                  <option value="">Global Default ({{ effectiveDlLang.toUpperCase() }})</option>
                  <option value="de">Prefer German</option>
                  <option value="en">Prefer English</option>
                  <option value="tr">Prefer Turkish</option>
                  <option value="fr">Prefer French</option>
                  <option value="es">Prefer Spanish</option>
                  <option value="ja">Prefer Japanese</option>
                  <option value="ko">Prefer Korean</option>
                </select>
                <button class="btn btn-sm btn-emerald" :disabled="dlBusy" @click="findSeasonPacks">
                  {{ dlBusy ? 'Searching...' : `Find Season ${activeSeason} Packs` }}
                </button>
              </div>
            </div>

            <!-- Season Pack Search Results -->
            <section v-if="timingRows.length" class="card accent-teal" style="margin:8px 0;padding:10px">
              <div class="btn-row" style="flex-wrap:wrap">
                <strong>Subtitle timing · {{ activeSeason }}</strong>
                <button class="btn btn-sm btn-emerald" :disabled="timingBusy || !reviewedEpisodes.length" @click="saveEpisodeTiming()">Save selected ({{reviewedEpisodes.length}})</button>
                <button class="btn btn-sm" @click="closeTimingReview">{{timingBusy ? 'Stop after this file' : 'Close review'}}</button>
              </div>
              <div style="max-height:270px;overflow:auto">
                <div v-for="row in timingRows" :key="row.path" style="padding:8px 0;border-bottom:1px solid var(--border-subtle);font-size:12px">
                  <div class="btn-row" style="flex-wrap:wrap">
                    <label><input v-model="row.checked" type="checkbox" :disabled="timingBusy || !row.preview"> {{row.code}}</label>
                    <select v-if="row.files.length" class="select" v-model="row.subPath" :disabled="timingBusy" style="max-width:min(420px,70%)" @change="row.checked=false; row.preview=null; row.status='Check this subtitle before saving.'">
                      <option disabled value="">Choose subtitle</option>
                      <option v-for="f in row.files" :key="f.filePath" :value="f.filePath">{{f.fileName}}</option>
                    </select>
                    <button v-if="row.subPath" class="btn btn-sm" :disabled="timingBusy" @click="checkOneTiming(row)">Check</button>
                    <button v-if="row.files.some(f=>f.filePath===row.subPath && f.hasAlignBackup)" class="btn btn-sm" :disabled="timingBusy" @click="saveEpisodeTiming(row)">Restore original</button>
                  </div>
                  <span style="overflow-wrap:anywhere">{{row.status}}</span>
                </div>
              </div>
            </section>

            <div v-if="dlResults.length" style="background:var(--emerald-dim);border:1px solid var(--emerald);border-radius:9px;padding:8px 10px;margin-bottom:10px;max-height:190px;overflow-y:auto;">
              <div style="font-size:11.5px;font-weight:700;color:var(--text-emerald);margin-bottom:6px;">Season {{ activeSeason }} Releases (Full Packs Ranked First — Opens in BitTorrent Web):</div>
              <div v-for="(it, idx) in dlResults" :key="idx" style="display:flex;justify-content:space-between;align-items:center;gap:8px;padding:4px 0;border-bottom:1px solid var(--border-subtle);font-size:11.5px;">
                <div style="min-width:0;flex:1;">
                  <span v-if="it.isSeasonPack" class="badge badge-emerald" style="margin-right:4px;">PACK</span>
                  <span v-if="it.isGerman" class="badge badge-gold" style="margin-right:4px;">DE</span>
                  <span class="badge badge-cyan" style="margin-right:4px;">{{ it.quality }}</span>
                  <strong style="color: var(--text-main);">{{ it.title }}</strong>
                  <span style="color:var(--text-muted);margin-left:6px;">{{ it.sizeGb }} GB • {{ it.seeds }} seeds ({{ it.source }})</span>
                </div>
                <div class="btn-row" style="gap:4px;">
                  <button class="btn btn-sm btn-emerald" style="padding:2px 8px;font-size:11px;" @click="launchMagnet(it)">Download</button>
                  <button class="btn btn-sm btn-cyan" style="padding:2px 7px;font-size:11px;" @click="copyMagnet(it)">Copy</button>
                </div>
              </div>
            </div>

            <!-- Episodes List -->
            <div v-if="currentSeasonObj" style="max-height:220px;overflow-y:auto;display:flex;flex-direction:column;gap:5px;">
              <div v-for="ep in currentSeasonObj.episodes" :key="ep.code" style="display:flex;align-items:center;justify-content:space-between;gap:8px;background:var(--surface-row);padding:6px 9px;border-radius:7px;font-size:12px;">
                <label style="display:flex;align-items:center;gap:8px;cursor:pointer;flex:1;min-width:0;">
                  <input type="checkbox" :checked="ep.watched" @change="toggleEpisode(ep)" />
                  <span class="badge badge-cyan">{{ ep.code }}</span>
                  <strong :style="ep.watched ? 'text-decoration:line-through;color:var(--text-emerald);' : 'color: var(--text-main);'" style="white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ ep.name }}</strong>
                  <span v-if="ep.airdate" style="font-size:10.5px;color:var(--text-muted);">{{ ep.airdate }}</span>
                  <span v-for="sl in (ep.externalSubLangs || [])" :key="`${ep.code}_sub_${sl}`" class="badge badge-emerald" style="font-size:9.5px;padding:1px 5px;" title="Verified subtitle on disk">{{ sl }}</span>
                  <span v-if="ep.resumeAt" class="badge badge-amber" style="font-size:10px;">At {{ ep.resumeAt }}</span>
                </label>
                <div v-if="ep.hasLocalFile" class="btn-row" style="gap:4px;">
                  <button class="btn btn-sm btn-cyan" @click.stop="showExperience(ep.localPath)">Experience</button>
                  <button class="btn btn-sm btn-cyan" style="padding:2px 7px;font-size:10.5px;" :disabled="seasonSubBusy || timingBusy || !!epSubBusyCode" :title="`Fetch verified ${((editSubLang && editSubLang !== 'off') ? editSubLang : effectiveDlLang).toUpperCase()} subtitle for ${ep.code}`" @click="fetchEpisodeGermanSub(ep, $event)">{{ epSubBusyCode === ep.code ? '...' : `Sub ${((editSubLang && editSubLang !== 'off') ? editSubLang : effectiveDlLang).toUpperCase()}` }}</button>
                  <button v-if="(ep.externalSubLangs || []).length" class="btn btn-sm btn-teal" style="padding:2px 7px;font-size:10.5px;" :disabled="!!epSubBusyCode || timingBusy || seasonSubBusy" title="Review subtitle timing without writing to disk" @click="syncEpisodeSubtitle(ep, $event)">Review timing</button>
                  <button class="btn btn-sm btn-indigo" style="padding:2px 7px;font-size:10.5px;" title="Stream Episode Wirelessly to Any Smart TV over Wi-Fi (Zero HDMI Cable Needed!)" @click="castMediaToSmartTv(ep.localPath, `${detail.title} ${ep.code}`, 'video')">Wi-Fi TV</button>
                  <button v-if="ep.resumeAt" class="btn btn-sm btn-amber" style="padding:2px 7px;font-size:10.5px;" title="Start episode from 00:00:00" @click="playLocalEpisode(detail.id, ep.code, ep.localPath, '', true)">↺</button>
                  <button class="btn btn-sm btn-emerald" style="padding:2px 9px;font-size:11px;" @click="playLocalEpisode(detail.id, ep.code, ep.localPath, ep.resumeAt || '', false)">{{ ep.resumeAt ? 'Resume' : 'Play' }}</button>
                </div>
              </div>
            </div>
          </div>
        </template>
      </div>
    </div>
  </div>
</template>
