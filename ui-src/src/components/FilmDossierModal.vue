<script setup>
import { askConfirm } from '../composables/useConfirm';
import { confirmPlayback, needsWindowsMix } from '../composables/confirmPlayback';
import { ref, computed, watch, onUnmounted } from 'vue';
import {
  store, api, notify, filmPosterUrl, setItemProgress, refreshItemMetacritic,
  openAutoTuneModal, quickAutoTuneAndLaunch, openExternalUrl, loadFilms, openWatchOrPlayTogether,
  openCollectionPicker, getItemLabels, resolveCustomLinks, navigateToFeature, castMediaToSmartTv, TOKEN
} from '../stores/appStore';
import { setViewPref } from '../utils/viewPrefs';
import MetacriticBadge from './MetacriticBadge.vue';
import BreezeIcon from './BreezeIcon.vue';
import ParentsGuidePanel from './ParentsGuidePanel.vue';

const SUB_LANGS = [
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

const film = computed(() => store.films.find(f => f.id === store.filmDossierId) || null);
const customFilmLinks = computed(() => {
  const f = film.value;
  if (!f) return [];
  const existing = new Set([f.imdbUrl, f.metacriticUrl].filter(Boolean).map(url => url.replaceAll('+', '%20')));
  return resolveCustomLinks('film', f).filter(link => !existing.has(link.resolvedUrl.replaceAll('+', '%20')))
    .map(link => link.id === 'lnk_imdb_film' && link.label === 'IMDb' && f.imdbUrl
      ? { ...link, label: 'Search IMDb' } : link);
});
const householdProf = computed(() => store.customization?.state?.profile || {
  householdMode: 'couple',
  primaryUserName: 'Player 1',
  partnerUserName: 'Partner'
});
const isSoloMode = computed(() => householdProf.value.householdMode === 'solo');

function jumpToEditFilmLinks() {
  store.filmDossierId = null;
  navigateToFeature({ tab: 'tab-setup', subTab: 'connections' });
}
const probeData = ref(null);
const altCutsLoading = ref(false);
const altCutsData = ref(null);
const subLang = ref('de');
const subBusy = ref(false);
const subStatusBanner = ref(null); // { ok, warn, text }
const subFileInput = ref(null);
const dubLang = ref('tr');
const dubBusy = ref(false);
const dubUploadPct = ref(0);
const dubMuxBusy = ref('');
const dubAlignBusy = ref('');
const dubFileInput = ref(null);
const liveSubLangs = ref([]);
const liveDubFiles = ref([]);
const dubSearchLoading = ref(false);
const dubSearchResults = ref(null);
const filmAudioPref = ref('');
const filmSubPref = ref('');
const launchSubChanged = ref(false);
const filmDualSubPref = ref('off');
const langSaving = ref(false);
const whisperBusy = ref(false);
const alignBusy = ref(false);
const alignSubFiles = ref([]);
const selectedAlignSub = ref('');
const manualShiftMs = ref(0);

// Couple Watched Review State (3-State: unstarted | in_progress | finished)
const revStatus = ref('unstarted');
const revResumeAt = ref('');
const revWatched = ref(false);
const revWife = ref(0);
const revHusband = ref(0);
const revNotes = ref('');
const revSaving = ref(false);

// Safe Delete Confirm State
const deleteOpen = ref(false);
const deleteMode = ref('fileOnly');
const deleteBusy = ref(false);

// Cast (Actors + Roles + Photos) & Directors (+ Photos)
const castLoading = ref(false);
const castData = ref({ directors: [], cast: [] });
const brokenImgs = ref({});

const liveCoupleAvg = computed(() => {
  const w = Number(revWife.value) || 0;
  const h = Number(revHusband.value) || 0;
  if (w > 0 && h > 0) return ((w + h) / 2).toFixed(1);
  return Math.max(w, h) > 0 ? String(Math.max(w, h)) : '';
});

function initials(name) {
  return (name || '?').split(/\s+/).slice(0, 2).map(s => s[0]?.toUpperCase() || '').join('');
}

async function loadCast(f, refresh = false) {
  if (!f) return;
  castLoading.value = true;
  castData.value = { directors: [], cast: [] };
  brokenImgs.value = {};
  try {
    const q = new URLSearchParams({
      imdbId: f.imdbId || '',
      title: f.title || '',
      year: f.year || '',
      refresh: refresh ? '1' : '0'
    });
    const r = await api(`/api/cinema/cast/${encodeURIComponent(f.id)}?${q.toString()}`);
    if (r?.ok) castData.value = { directors: r.directors || [], cast: r.cast || [] };
  } catch {}
  castLoading.value = false;
}

let listingRequest = 0;
async function loadSubAndDubState(f) {
  const request = ++listingRequest;
  if (!f?.filePath) {
    liveSubLangs.value = f?.externalSubLangs || [];
    liveDubFiles.value = [];
    return;
  }
  try {
    const r = await api(`/api/cinema/dubs?path=${encodeURIComponent(f.filePath)}`);
    if (request !== listingRequest || film.value?.filePath !== f.filePath) return;
    if (r?.ok) {
      liveSubLangs.value = r.externalSubLangs || [];
      liveDubFiles.value = r.dubFiles || [];
    }
    const sf = await api(`/api/wave4/cinema/sub-files?path=${encodeURIComponent(f.filePath)}`);
    if (request !== listingRequest || film.value?.filePath !== f.filePath) return;
    alignSubFiles.value = sf?.files || [];
    if (r?.ok && Array.isArray(sf?.files)) syncFilmSubDubToStore(f.id, r.externalSubLangs || [], r.externalDubLangs || []);
    if (!alignSubFiles.value.some(f => f.filePath === selectedAlignSub.value)) {
      // The synchronous selection watcher clears old timing previews. Keep the
      // current fetch/import warning when the listing selects its first SRT.
      const operation = (subBusy.value || alignBusy.value) ? subStatusBanner.value : null;
      selectedAlignSub.value = alignSubFiles.value[0]?.filePath || '';
      if (operation) subStatusBanner.value = operation;
    }
  } catch {
    if (request === listingRequest) subStatusBanner.value = { ok: false, text: 'Could not verify external subtitle files.' };
  }
}

function sameStrArr(a, b) {
  const aa = Array.isArray(a) ? a : [];
  const bb = Array.isArray(b) ? b : [];
  if (aa.length !== bb.length) return false;
  for (let i = 0; i < aa.length; i++) {
    if (String(aa[i]) !== String(bb[i])) return false;
  }
  return true;
}

function syncFilmSubDubToStore(filmId, extSubs, extDubs) {
  const idx = store.films.findIndex(x => x.id === filmId);
  if (idx !== -1) {
    const cur = store.films[idx];
    const nextSubs = extSubs || [];
    const nextDubs = extDubs || [];
    const nextHasSub = nextSubs.length > 0 || alignSubFiles.value.length > 0;
    const nextHasDub = nextDubs.length > 0;
    if (
      !!cur.hasExternalSub === nextHasSub &&
      !!cur.hasExternalDub === nextHasDub &&
      sameStrArr(cur.externalSubLangs, nextSubs) &&
      sameStrArr(cur.externalDubLangs, nextDubs)
    ) {
      return;
    }
    cur.hasExternalSub = nextHasSub;
    cur.externalSubLangs = nextSubs;
    cur.hasExternalDub = nextHasDub;
    cur.externalDubLangs = nextDubs;
  }
}

watch(() => `${store.filmDossierId || ''}::${film.value?.id || ''}`, () => {
  const f = film.value;
  probeData.value = null;
  altCutsData.value = null;
  deleteOpen.value = false;
  deleteMode.value = 'fileOnly';
  subStatusBanner.value = null;
  dubSearchResults.value = null;
  selectedAlignSub.value = '';
  alignSubFiles.value = [];
  liveDubFiles.value = [];
  filmDualSubPref.value = f?.preferredDualSubLang || 'off';
  if (f) {
    revStatus.value = f.watchStatus || (f.isWatched ? 'finished' : 'unstarted');
    revResumeAt.value = f.resumeAt || '';
    revWatched.value = revStatus.value === 'finished';
    revWife.value = f.wifeScore || 0;
    revHusband.value = f.husbandScore || 0;
    revNotes.value = f.notes || '';
    filmAudioPref.value = f.preferredAudioLang || '';
    filmSubPref.value = f.preferredSubLang || '';
    launchSubChanged.value = false;
    liveSubLangs.value = f.externalSubLangs || [];
    subLang.value = (f.preferredSubLang && f.preferredSubLang !== 'off') ? f.preferredSubLang : (store.cinemaSettings?.preferredSubLang || 'de');
    dubLang.value = f.preferredAudioLang || store.cinemaSettings?.preferredAudioLang || 'tr';
    loadCast(f, false);
    loadSubAndDubState(f);
  }
}, { immediate: true });

function autoPlayFilmFromModal() {
  const f = film.value;
  if (!f) return;
  const dualSub = filmDualSubPref.value || f.preferredDualSubLang || 'off';
  store.filmDossierId = null;
  quickAutoTuneAndLaunch('film', { ...f, launchAudioLang: filmAudioPref.value, launchSubLang: launchSubChanged.value ? filmSubPref.value : undefined, secondarySubLang: dualSub });
}

async function saveFilmLangPrefs() {
  if (!film.value) return;
  langSaving.value = true;
  try {
    const r = await api('/api/cinema/review', {
      id: film.value.id,
      preferredAudioLang: filmAudioPref.value,
      preferredSubLang: filmSubPref.value,
      preferredDualSubLang: filmDualSubPref.value
    });
    if (r?.ok) {
      const idx = store.films.findIndex(x => x.id === film.value.id);
      if (idx !== -1) {
        store.films[idx] = {
          ...store.films[idx],
          preferredAudioLang: filmAudioPref.value,
          preferredSubLang: filmSubPref.value,
          preferredDualSubLang: filmDualSubPref.value
        };
      }
      if (filmSubPref.value && filmSubPref.value !== 'off') subLang.value = filmSubPref.value;
      notify(`Saved film languages (Audio: ${filmAudioPref.value ? filmAudioPref.value.toUpperCase() : 'Default'} | Text: ${filmSubPref.value ? filmSubPref.value.toUpperCase() : 'Default'} | 2nd Sub: ${(filmDualSubPref.value || 'off').toUpperCase()})`);
    } else {
      notify(r?.message || 'Could not save film languages.', true);
    }
  } catch (err) {
    notify(err?.message || 'Could not save film languages.', true);
  } finally {
    langSaving.value = false;
  }
}

async function playFilm(profile, player, startFromZero = false) {
  if (!film.value) return;
  if (!(await confirmPlayback(player))) return;
  const r = await api('/api/cinema/play', { confirmWindowsMix: needsWindowsMix(player),
    path: film.value.filePath,
    profile,
    player,
    resumeAt: startFromZero ? '' : (revResumeAt.value || ''),
    startFromZero,
    audioLang: filmAudioPref.value || '',
    subLang: launchSubChanged.value ? filmSubPref.value : '',
    secondarySubLang: filmDualSubPref.value || 'off'
  });
  notify(r.message, !r.ok);
  if (r.ok) store.filmDossierId = null;
}

async function generateWhisperOfflineSrt() {
  if (!film.value?.filePath || whisperBusy.value || alignBusy.value || subBusy.value) return;
  whisperBusy.value = true;
  subStatusBanner.value = { ok: true, warn: true, text: `Running Cloud GPU Turbo / Local Whisper STT (${subLang.value.toUpperCase()}) on film audio...` };
  try {
    let r = await api('/api/wave5/gpu-media/subtitles', {
      path: film.value.filePath,
      lang: subLang.value || 'auto'
    }).catch(() => null);
    if (!r || (!r.ok && !r.srtPath && !r.needsWhisperInstall)) {
      const rFallback = await api('/api/wave4/cinema/whisper-srt', {
        path: film.value.filePath,
        lang: subLang.value || 'auto'
      }).catch(() => null);
      if (rFallback) r = rFallback;
    }
    subStatusBanner.value = { ok: !!r?.ok, warn: !!r?.needsWhisperInstall, text: r?.message || 'Whisper completed.' };
    notify(r?.message || 'Whisper subtitle generation finished.', !r?.ok);
    if (r?.ok) await loadSubAndDubState(film.value);
  } catch (err) {
    subStatusBanner.value = { ok: false, warn: false, text: err?.message || 'Whisper subtitle generation failed.' };
  } finally {
    whisperBusy.value = false;
  }
}

let alignmentVersion = 0;
watch([selectedAlignSub, () => film.value?.filePath, () => store.filmDossierId], () => {
  ++alignmentVersion;
  manualShiftMs.value = 0;
  subStatusBanner.value = null;
  alignBusy.value = false;
}, { flush: 'sync' });
watch([() => film.value?.filePath, () => store.filmDossierId], () => { ++listingRequest; }, {flush:'sync'});
onUnmounted(() => { ++alignmentVersion; ++listingRequest; });
function alignmentError(err) {
  const text = err?.message || 'The subtitle operation could not be verified. Check the current file.';
  subStatusBanner.value = { ok: false, warn: true, text };
  notify(text, true);
}
async function runSubAutoAlign(dryRun = true, explicitShift = null) {
  if (!film.value?.filePath || !selectedAlignSub.value || alignBusy.value || subBusy.value || whisperBusy.value) return;
  const version = ++alignmentVersion;
  const payload = { path: film.value.filePath, subPath: selectedAlignSub.value };
  const current = () => version === alignmentVersion && payload.path === film.value?.filePath && payload.subPath === selectedAlignSub.value;
  alignBusy.value = true;
  try {
    if (typeof explicitShift === 'number') {
      if (!Number.isInteger(explicitShift)) return notify('Enter a whole number of milliseconds.', true);
      payload.manualShiftMs = explicitShift;
    }
    let r = await api('/api/wave4/cinema/auto-align-sub', { ...payload, dryRun: true });
    if (!current()) return;
    if (r?.ok && r.hasChange && (!r.reviewId || r.subPath !== payload.subPath)) {
      return alignmentError(new Error('The timing preview did not match the selected file. Check it again.'));
    }
    if (!dryRun && r?.ok && r.hasChange && r.reviewId) {
      if (!await askConfirm({ title: 'Save the reviewed subtitle timing?',
        message: r.message + ' This changes the SRT file. UCC keeps the original for restore.',
        confirmText: 'Save timing', cancelText: 'Keep current timing' }) || !current()) return;
      r = await api('/api/wave4/cinema/auto-align-sub', { ...payload, dryRun: false, reviewId: r.reviewId });
      if (!current()) return;
    }
    if (!dryRun && r?.ok) manualShiftMs.value = 0;
    else if (typeof r?.recommendedShiftMs === 'number') manualShiftMs.value = r.recommendedShiftMs;
    subStatusBanner.value = { ok: !!r?.ok, warn: false, text: r?.message || 'Subtitle alignment complete.' };
    notify(r?.message || 'Subtitle alignment finished.', !r?.ok);
    await loadSubAndDubState(film.value);
  } catch (error) {
    if (current()) alignmentError(error);
  } finally { if (current()) alignBusy.value = false; }
}

async function rollbackAlignedSub() {
  if (!alignSubFiles.value.some(f => f.filePath === selectedAlignSub.value && f.hasAlignBackup)) return;
  if (!selectedAlignSub.value || alignBusy.value || subBusy.value || whisperBusy.value) return;
  const version = ++alignmentVersion;
  const subPath = selectedAlignSub.value;
  const current = () => version === alignmentVersion && subPath === selectedAlignSub.value;
  alignBusy.value = true;
  try {
    if (!await askConfirm({ title: 'Restore the original subtitle?', message: subPath,
      confirmText: 'Restore original' }) || !current()) return;
    const r = await api('/api/wave4/cinema/rollback-sub-align', { subPath });
    if (!current()) return;
    if (r?.ok) manualShiftMs.value = 0;
    subStatusBanner.value = { ok: !!r?.ok, warn: false, text: r?.message || 'Restored original subtitle.' };
    notify(r?.message || 'Restored original subtitle.', !r?.ok);
    await loadSubAndDubState(film.value);
  } catch (error) {
    if (current()) alignmentError(error);
  } finally { if (current()) alignBusy.value = false; }
}

async function healSelectedSrt() {
  if (!film.value?.filePath || alignBusy.value || subBusy.value || whisperBusy.value) return;
  alignBusy.value = true;
  try {
    notify(`Verifying & auto-healing ${subLang.value.toUpperCase()} subtitle for '${film.value.title}'...`);
    const r = await api('/api/cinema/subtitles/heal', {
      videoPath: film.value.filePath,
      srtPath: selectedAlignSub.value || '',
      lang: subLang.value || 'de',
      healAll: false,
      domain: 'films'
    });
    const warn = r?.timingReviewCount > 0;
    subStatusBanner.value = { ok: !!r?.ok && !warn, warn, text: r?.message || 'Subtitle auto-heal finished.' };
    notify(r?.message || 'Subtitle auto-heal finished.', !r?.ok || warn);
    await loadSubAndDubState(film.value);
    loadFilms(true, false);
  } finally {
    alignBusy.value = false;
  }
}

async function translateSelectedSrt(targetLang) {
  if (!selectedAlignSub.value || alignBusy.value || subBusy.value || whisperBusy.value) return;
  alignBusy.value = true;
  try {
    notify(`Translating ${selectedAlignSub.value.split(/[\\/]/).pop()} -> ${targetLang.toUpperCase()} via Cloud Turbo...`);
    const r = await api('/api/wave5/locales/translate', {
      targetLang,
      srtPath: selectedAlignSub.value,
      mediaPath: film.value?.filePath || ''
    });
    subStatusBanner.value = { ok: !!r?.ok, warn: false, text: r?.message || `Translated subtitle to ${targetLang.toUpperCase()}.` };
    notify(r?.message || `Translated subtitle to ${targetLang.toUpperCase()}.`, !r?.ok);
    if (r?.ok) await loadSubAndDubState(film.value);
  } catch (err) {
    notify(err?.message || 'Subtitle translation failed.', true);
  } finally {
    alignBusy.value = false;
  }
}

async function patchSub() {
  if (!film.value || alignBusy.value || subBusy.value || whisperBusy.value) return;
  const target = film.value;
  subBusy.value = true;
  subStatusBanner.value = null;
  try {
    const lbl = SUB_LANGS.find(x => x.code === subLang.value)?.label || subLang.value.toUpperCase();
    notify(`Searching OpenSubtitles & embedded MKV tracks for ${lbl}...`);
    const r = await api('/api/cinema/subpatch', {
      path: film.value.filePath,
      lang: subLang.value,
      imdbId: film.value.imdbId || ''
    });
    if (film.value?.id !== target.id || film.value?.filePath !== target.filePath) return;
    if (r.ok && !r.openedSearch) {
      liveSubLangs.value = r.externalSubLangs || liveSubLangs.value;
      syncFilmSubDubToStore(film.value.id, liveSubLangs.value, liveDubFiles.value.map(d => String(d.lang || '').toUpperCase()));
      const verified = r.synced === true || r.timingEvidence === 'embedded-timestamps';
      subStatusBanner.value = { ok: verified, warn: !verified, text: r.message };
      notify(r.message, !verified);
      await loadSubAndDubState(target);
      loadFilms(true, false);
    } else if (r.openedSearch) {
      subStatusBanner.value = {
        ok: false,
        warn: true,
        text: `${r.message} Download the .ZIP or .SRT in your browser, then click '+ Import .SRT / .ZIP' right here to attach it to this film!`
      };
      notify(r.message, true);
    } else {
      subStatusBanner.value = { ok: false, warn: false, text: r.message || 'Subtitle search failed.' };
      notify(r.message || 'Subtitle search failed.', true);
    }
  } catch (err) {
    if (film.value?.id !== target.id || film.value?.filePath !== target.filePath) return;
    subStatusBanner.value = { ok: false, warn: false, text: err?.message || 'Subtitle search failed.' };
    notify(err?.message || 'Subtitle search failed.', true);
  } finally {
    subBusy.value = false;
  }
}

async function onSubFilePicked(ev) {
  const file = ev?.target?.files?.[0];
  if (ev?.target) ev.target.value = '';
  if (!file || !film.value || alignBusy.value || subBusy.value || whisperBusy.value) return;
  const target = film.value;
  subBusy.value = true;
  subStatusBanner.value = null;
  try {
    const qs = new URLSearchParams({
      path: film.value.filePath,
      lang: subLang.value,
      fileName: file.name
    });
    const resp = await fetch(`/api/cinema/import-subtitle?${qs.toString()}`, {
      method: 'POST',
      headers: { 'X-UCC-Token': TOKEN, 'Content-Type': 'application/octet-stream' },
      body: file
    });
    const r = await resp.json();
    if (film.value?.id !== target.id || film.value?.filePath !== target.filePath) return;
    if (r?.ok) {
      liveSubLangs.value = r.externalSubLangs || [];
      syncFilmSubDubToStore(film.value.id, liveSubLangs.value, liveDubFiles.value.map(d => String(d.lang || '').toUpperCase()));
      subStatusBanner.value = { ok: false, warn: true, text: r.message };
      notify(r.message, true);
      await loadSubAndDubState(target);
      loadFilms(true, false);
    } else {
      subStatusBanner.value = { ok: false, warn: false, text: r?.message || 'Could not import subtitle.' };
      notify(r?.message || 'Could not import subtitle.', true);
    }
  } catch (err) {
    if (film.value?.id !== target.id || film.value?.filePath !== target.filePath) return;
    subStatusBanner.value = { ok: false, warn: false, text: err?.message || 'Subtitle upload failed.' };
    notify(err?.message || 'Subtitle upload failed.', true);
  } finally {
    subBusy.value = false;
  }
}

async function onDubFilePicked(ev) {
  const file = ev?.target?.files?.[0];
  if (ev?.target) ev.target.value = '';
  if (!file || !film.value) return;
  dubBusy.value = true;
  dubUploadPct.value = 0;
  subStatusBanner.value = null;
  try {
    notify(`Attaching ${dubLang.value.toUpperCase()} dubbing audio '${file.name}'...`);
    const qs = new URLSearchParams({
      path: film.value.filePath,
      lang: dubLang.value,
      fileName: file.name
    });
    const r = await new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open('POST', `/api/cinema/import-dub-audio?${qs.toString()}`, true);
      xhr.setRequestHeader('X-UCC-Token', TOKEN);
      xhr.setRequestHeader('Content-Type', 'application/octet-stream');
      xhr.upload.onprogress = (pe) => {
        if (pe.lengthComputable && pe.total > 0) {
          dubUploadPct.value = Math.min(100, Math.round((pe.loaded / pe.total) * 100));
        }
      };
      xhr.onload = () => {
        dubUploadPct.value = 100;
        try {
          const parsed = JSON.parse(xhr.responseText || '{}');
          resolve(parsed);
        } catch {
          reject(new Error(`Dub upload returned HTTP ${xhr.status}`));
        }
      };
      xhr.onerror = () => reject(new Error('Network error while uploading dubbing audio.'));
      xhr.onabort = () => reject(new Error('Dubbing audio upload aborted.'));
      xhr.send(file);
    });
    if (r?.ok) {
      liveDubFiles.value = r.dubFiles || [];
      filmAudioPref.value = r.preferredAudioLang || dubLang.value;
      syncFilmSubDubToStore(film.value.id, liveSubLangs.value, r.externalDubLangs || []);
      subStatusBanner.value = { ok: true, warn: false, text: r.message };
      notify(r.message, false);
      loadFilms(true, false);
    } else {
      const errMsg = r?.message || 'Could not attach dubbing audio.';
      subStatusBanner.value = { ok: false, warn: false, text: errMsg };
      notify(errMsg, true);
    }
  } catch (err) {
    const errMsg = err?.message || 'Dubbing audio upload failed.';
    subStatusBanner.value = { ok: false, warn: false, text: errMsg };
    notify(errMsg, true);
  } finally {
    dubBusy.value = false;
    dubUploadPct.value = 0;
  }
}

async function autoSyncDubAudioDelay(dubItem = null) {
  const targetDub = dubItem || liveDubFiles.value[0];
  if (!film.value?.filePath || !targetDub?.filePath || dubAlignBusy.value) return;
  dubAlignBusy.value = targetDub.filePath;
  try {
    const r = await api('/api/wave4/cinema/align-dub', {
      path: film.value.filePath,
      dubPath: targetDub.filePath,
      lang: targetDub.lang || dubLang.value
    });
    subStatusBanner.value = { ok: !!r?.ok, warn: false, text: r?.message || 'Auto-synced dubbing audio delay.' };
    notify(r?.message || 'Auto-synced dubbing audio delay!', !r?.ok);
    if (r?.ok) await loadSubAndDubState(film.value);
  } catch (err) {
    const errMsg = err?.message || 'Dubbing audio auto-sync failed.';
    subStatusBanner.value = { ok: false, warn: false, text: errMsg };
    notify(errMsg, true);
  } finally {
    dubAlignBusy.value = '';
  }
}

async function mergeDubIntoMkv(dubItem) {
  if (!film.value || !dubItem) return;
  dubMuxBusy.value = dubItem.filePath;
  try {
    notify(`Losslessly embedding ${String(dubItem.lang || '').toUpperCase()} dubbing audio into MKV via FFmpeg (0 quality loss)...`);
    const r = await api('/api/cinema/mux-dub-audio', {
      path: film.value.filePath,
      dubPath: dubItem.filePath,
      lang: dubItem.lang
    });
    notify(r?.message || 'MKV mux finished.', !r?.ok);
    if (r?.ok) {
      liveDubFiles.value = r.dubFiles || [];
      subStatusBanner.value = { ok: true, warn: false, text: r.message };
      await loadFilms(true, false);
      if (r.newFilmId && r.newFilmId !== film.value?.id) {
        store.filmDossierId = r.newFilmId;
      }
      await inspectStreams();
    }
  } catch (err) {
    notify(err?.message || 'MKV dub merge failed.', true);
  } finally {
    dubMuxBusy.value = '';
  }
}

async function removeDubFile(dubItem) {
  if (!film.value || !dubItem) return;
  const r = await api('/api/cinema/remove-dub-audio', {
    path: film.value.filePath,
    dubPath: dubItem.filePath
  });
  notify(r?.message || 'Removed dubbing file.', !r?.ok);
  if (r?.ok) {
    liveDubFiles.value = r.dubFiles || [];
    syncFilmSubDubToStore(film.value.id, liveSubLangs.value, r.externalDubLangs || []);
    loadFilms(true, false);
  }
}

async function searchDubbedReleases() {
  if (!film.value) return;
  dubSearchLoading.value = true;
  try {
    const qs = new URLSearchParams({
      title: film.value.title || '',
      year: film.value.year || '',
      imdbId: film.value.imdbId || '',
      lang: dubLang.value
    });
    const r = await api(`/api/cinema/search-dubbed?${qs.toString()}`);
    dubSearchResults.value = r;
    if (r?.message && (!r.results || !r.results.length)) notify(r.message, false);
  } catch (err) {
    notify(err?.message || 'Dubbed release search failed.', true);
  } finally {
    dubSearchLoading.value = false;
  }
}

async function downloadDubbedRelease(item) {
  if (!item?.magnet) return;
  const r = await api('/api/cinema/film-magnet', {
    magnet: item.magnet,
    label: item.title
  });
  notify(r?.message || 'Started dubbed film download!', !r?.ok);
}

async function saveReview(overrideStatus = null) {
  if (!film.value) return;
  revSaving.value = true;
  try {
    const st = overrideStatus !== null ? overrideStatus : revStatus.value;
    const r = await api('/api/cinema/review', {
      id: film.value.id,
      watchStatus: st,
      resumeAt: revResumeAt.value,
      isWatched: st === 'finished',
      wifeScore: Number(revWife.value) || 0,
      husbandScore: Number(revHusband.value) || 0,
      notes: revNotes.value
    });
    if (r?.ok) {
      revStatus.value = r.watchStatus || st;
      revWatched.value = !!r.isWatched;
      film.value.watchStatus = revStatus.value;
      film.value.resumeAt = r.resumeAt || '';
      film.value.isWatched = !!r.isWatched;
      film.value.wifeScore = r.wifeScore;
      film.value.husbandScore = r.husbandScore;
      film.value.coupleScore = r.coupleScore;
      film.value.notes = r.notes;
      film.value.lastWatched = r.lastWatched;
      film.value.lastWatchedTs = r.lastWatchedTs;
    }
    notify(r.message, !r.ok);
  } catch (err) {
    notify(err?.message || 'Could not save review.', true);
  } finally {
    revSaving.value = false;
  }
}

async function confirmDeleteFilm() {
  if (!film.value) return;
  deleteBusy.value = true;
  try {
    const delId = film.value.id;
    const effMode = (deleteMode.value === 'folder' && film.value.hasDedicatedFolder === false) ? 'fileAndSidecars' : deleteMode.value;
    const r = await api('/api/cinema/delete', {
      id: delId,
      path: effMode === 'folder' ? film.value.folderPath : film.value.filePath,
      filePath: film.value.filePath,
      mode: effMode
    });
    notify(r.message, !r.ok);
    if (r?.ok) {
      deleteOpen.value = false;
      store.filmDossierId = null;
      store.films = store.films.filter(x => x.id !== delId);
      loadFilms(true, false);
    }
  } catch (err) {
    notify(err?.message || 'Could not delete film.', true);
  } finally {
    deleteBusy.value = false;
  }
}

async function inspectStreams() {
  if (!film.value) return;
  const r = await api('/api/cinema/inspect', { path: film.value.filePath });
  if (r.ok) probeData.value = r;
  else notify(r.message, true);
}

async function checkAlternateCuts() {
  if (!film.value) return;
  altCutsLoading.value = true;
  try {
    const q = new URLSearchParams({
      title: film.value.title || '',
      year: film.value.year || '',
      imdbId: film.value.imdbId || ''
    });
    const r = await api(`/api/cinema/alternate-cuts?${q.toString()}`);
    if (r?.ok) altCutsData.value = r;
    else notify(r?.message || 'Alternate cuts lookup failed.', true);
  } finally {
    altCutsLoading.value = false;
  }
}

async function openFolder() {
  if (!film.value) return;
  await api('/api/cinema/open-folder', { path: film.value.folderPath });
}

function onFilmAdvisoriesUpdated(patch) {
  if (!film.value || !patch) return;
  const idx = store.films.findIndex(f => f.id === film.value.id);
  if (idx !== -1) {
    store.films[idx] = {
      ...store.films[idx],
      certificate: patch.certificate || store.films[idx].certificate,
      fsk: patch.fsk || store.films[idx].fsk,
      bbfc: patch.bbfc || store.films[idx].bbfc,
      ratingReason: patch.ratingReason || store.films[idx].ratingReason,
      parentsGuide: patch.parentsGuide || store.films[idx].parentsGuide,
      keywords: patch.keywords || store.films[idx].keywords,
      countries: patch.countries || store.films[idx].countries,
      languages: patch.languages || store.films[idx].languages,
      studios: patch.studios || store.films[idx].studios,
      enrichedV2: true
    };
  }
}
</script>

<template>
  <div v-if="film" class="modal-backdrop" @click.self="store.filmDossierId = null; probeData = null">
    <div class="modal-box wide" style="max-width:980px;">
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
        <h2 style="font-size:17px;font-weight:800;"><span data-no-i18n>{{ film.title }} {{ film.year ? `(${film.year})` : '' }}</span> — Official IMDb, Cast, Scores &amp; Subtitles</h2>
        <button class="btn btn-sm btn-rose" @click="store.filmDossierId = null; probeData = null" title="Close"><BreezeIcon name="x" :size="14" /></button>
      </div>

      <div style="display:flex;gap:18px;align-items:flex-start;flex-wrap:wrap;margin-bottom:14px;">
        <img :src="filmPosterUrl(film)" style="width:154px;aspect-ratio:2/3;object-fit:cover;border-radius:10px;border:1px solid var(--gold);" />
        <div style="flex:1;min-width:260px;">
          <div style="display:flex;gap:6px;flex-wrap:wrap;align-items:center;margin-bottom:10px;">
            <span v-if="film.imdbRating > 0" class="score-pill score-imdb">IMDb ★ {{ film.imdbRating.toFixed(1) }} ({{ (film.imdbVotes || 0).toLocaleString() }} votes)</span>
            <MetacriticBadge :score="film.metacriticScore" :reviews="film.metacriticReviews" :url="film.metacriticUrl" />
            <button v-if="!film.metacriticScore && film.imdbId" class="btn btn-sm btn-gold" style="padding:1px 7px;font-size:10.5px;" @click="refreshItemMetacritic('film', film.id, film.title, film.imdbId)">
              <BreezeIcon name="refresh" :size="11" /> Check Metacritic
            </button>
            <span class="score-pill score-match">{{ film.matchPct }}% Match</span>
            <span v-if="film.runtimeMin > 0" class="badge badge-gold">{{ film.runtimeMin }} min</span>
            <span v-if="film.sizeGb > 0" class="badge badge-amber">{{ film.sizeGb }} GB</span>
            <span v-if="film.certificate" class="badge badge-amber" :title="film.ratingReason || 'US Certification'">{{ film.certificate }}</span>
            <span v-if="film.fsk" class="badge badge-copper" title="German FSK Age Rating">FSK {{ film.fsk }}</span>
            <span v-if="film.isWatched" class="badge badge-emerald">✓ Watched</span>
            <span v-if="film.coupleScore > 0" class="badge badge-pink">{{ isSoloMode ? 'Score' : 'Shared' }} {{ film.coupleScore }}/10</span>
            <span v-for="ed in (film.editions || [])" :key="'ed-'+ed" class="badge badge-indigo">{{ ed }}</span>
            <span v-for="g in (film.genres || [])" :key="g" class="badge badge-gold">{{ g }}</span>
          </div>

          <ParentsGuidePanel
            domain="film"
            :item-id="film.id"
            :imdb-id="film.imdbId || ''"
            :certificate="film.certificate || ''"
            :fsk="film.fsk || ''"
            :bbfc="film.bbfc || ''"
            :rating-reason="film.ratingReason || ''"
            :parents-guide="film.parentsGuide || {}"
            :countries="film.countries || []"
            :languages="film.languages || []"
            :studios="film.studios || []"
            :keywords="film.keywords || []"
            @updated="onFilmAdvisoriesUpdated"
          />

          <p style="font-size:13px;line-height:1.55;margin-bottom:10px;">{{ film.plot || film.filePath }}</p>

          <div class="explain-box" style="margin-bottom:10px;">
            <strong class="rec">Why It Matches Your Taste:</strong> {{ (film.matchReasons || []).join(' • ') }}
          </div>

          <div class="btn-row">
            <strong style="font-size:12px;color:var(--text-muted);">Taste Engine:</strong>
            <button class="btn btn-sm btn-pink" :class="(film.userRating === 'love') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('film', film.id, null, 'love', film.genres || [])">Love</button>
            <button class="btn btn-sm btn-emerald" :class="(film.userRating === 'like') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('film', film.id, null, 'like', film.genres || [])">Like</button>
            <button class="btn btn-sm btn-amber" :class="(film.userRating === 'dislike') ? 'tab-active' : 'tab-idle'" @click="setItemProgress('film', film.id, null, 'dislike', film.genres || [])">Dislike</button>
            <button class="btn btn-sm btn-teal" @click="openCollectionPicker('film', { itemId: film.id, title: film.title, subtitle: film.year ? String(film.year) : 'Film', coverUrl: filmPosterUrl(film), source: 'film' })">
              <BreezeIcon name="tag" :size="12" /> + Collection / Label
            </button>
          </div>
          <div v-if="getItemLabels('film', film.id).length" style="display:flex;gap:5px;flex-wrap:wrap;margin-top:6px;">
            <span v-for="lbl in getItemLabels('film', film.id)" :key="lbl" class="badge badge-teal">{{ lbl }}</span>
          </div>
        </div>
      </div>

      <!-- 3-STATE WATCH STATUS (NOT STARTED / STARTED-NOT-FINISHED / FINISHED) + RESUME + SCORES + NOTES -->
      <div class="card accent-pink" style="margin-bottom:12px;padding:11px 14px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
          <div class="btn-row">
            <button class="btn btn-sm btn-gold" :class="(revStatus === 'unstarted') ? 'tab-active' : 'tab-idle'" @click="saveReview('unstarted')">Not Started</button>
            <button class="btn btn-sm btn-cyan" :class="(revStatus === 'in_progress') ? 'tab-active' : 'tab-idle'" @click="saveReview('in_progress')">Started / Not Finished</button>
            <button class="btn btn-sm btn-emerald" :class="(revStatus === 'finished') ? 'tab-active' : 'tab-idle'" @click="saveReview('finished')">Finished / Watched</button>
          </div>
          <div class="btn-row">
            <span v-if="liveCoupleAvg" class="badge badge-pink" style="font-size:12px;">{{ isSoloMode ? 'Score' : 'Shared' }}: {{ liveCoupleAvg }}/10</span>
            <button class="btn btn-sm btn-emerald" :disabled="revSaving" @click="saveReview(null)">
              {{ revSaving ? 'Saving...' : 'Save Scores & Notes' }}
            </button>
          </div>
        </div>
        <div class="btn-row" style="margin-bottom:8px;gap:14px;flex-wrap:wrap;">
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;">
            <span><strong>Resume At:</strong></span>
            <input type="text" class="input" v-model="revResumeAt" placeholder="00:47:10" style="width:84px;padding:4px 7px;" />
          </label>
          <label v-if="!isSoloMode" style="font-size:12.5px;display:flex;align-items:center;gap:6px;">
            <span><strong>{{ householdProf.partnerUserName || 'Partner' }}'s Score:</strong></span>
            <input type="number" min="0" max="10" step="1" class="input" v-model.number="revWife" style="width:58px;padding:4px 7px;" />
            <span style="color:var(--text-muted);">/10</span>
          </label>
          <label style="font-size:12.5px;display:flex;align-items:center;gap:6px;">
            <span><strong>{{ householdProf.primaryUserName || 'Primary' }}'s Score:</strong></span>
            <input type="number" min="0" max="10" step="1" class="input" v-model.number="revHusband" style="width:58px;padding:4px 7px;" />
            <span style="color:var(--text-muted);">/10</span>
          </label>
          <span v-if="film.lastWatched" style="font-size:11.5px;color:var(--text-muted);">Last Watched: {{ film.lastWatched }}</span>
        </div>
        <textarea
          class="input"
          v-model="revNotes"
          rows="2"
          style="width:100%;resize:vertical;font-size:12.5px;"
          placeholder="Write your film notes here."
        ></textarea>
      </div>

      <!-- DIRECTORS & ACTORS WITH ROLES & PHOTOS -->
      <div class="card accent-gold" style="margin-bottom:12px;padding:11px 14px;">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:8px;">
          <strong style="font-size:13.5px;color: var(--text-main);">Directors &amp; Cast (Roles + Photos)</strong>
          <button class="btn btn-sm btn-gold" style="padding:2px 8px;font-size:11px;" :disabled="castLoading" @click="loadCast(film, true)"><BreezeIcon name="refresh" :size="11" /> Refresh Cast</button>
        </div>
        <div v-if="castLoading" style="font-size:12px;color:var(--text-muted);">Loading directors, actors, roles &amp; photos from Wikidata...</div>
        <template v-else-if="castData.directors.length || castData.cast.length">
          <div v-if="castData.directors.length" style="margin-bottom:10px;">
            <div style="font-size:11px;font-weight:700;color:var(--gold);text-transform:uppercase;letter-spacing:0.6px;margin-bottom:6px;">Director(s)</div>
            <div style="display:flex;gap:10px;flex-wrap:wrap;">
              <div v-for="d in castData.directors" :key="d.name" class="person-card dir">
                <img
                  v-if="d.photoUrl && !brokenImgs[d.name]"
                  :src="d.photoUrl"
                  referrerpolicy="no-referrer"
                  loading="lazy"
                  @error="brokenImgs[d.name] = true"
                  class="person-photo"
                />
                <div v-else class="person-photo person-fallback">{{ initials(d.name) }}</div>
                <div class="person-info">
                  <div class="person-name" :title="d.name">{{ d.name }}</div>
                  <div class="person-role">Director</div>
                </div>
              </div>
            </div>
          </div>

          <div v-if="castData.cast.length">
            <div style="font-size:11px;font-weight:700;color:var(--text-cyan);text-transform:uppercase;letter-spacing:0.6px;margin-bottom:6px;">Cast ({{ castData.cast.length }})</div>
            <div class="cast-grid">
              <div v-for="c in castData.cast" :key="c.name" class="person-card">
                <img
                  v-if="c.photoUrl && !brokenImgs[c.name]"
                  :src="c.photoUrl"
                  referrerpolicy="no-referrer"
                  loading="lazy"
                  @error="brokenImgs[c.name] = true"
                  class="person-photo"
                />
                <div v-else class="person-photo person-fallback">{{ initials(c.name) }}</div>
                <div class="person-info">
                  <div class="person-name" :title="c.name">{{ c.name }}</div>
                  <div class="person-role" :title="c.role">{{ c.role || 'Cast' }}</div>
                </div>
              </div>
            </div>
          </div>
        </template>
        <div v-else style="font-size:12px;color:var(--text-muted);">
          <div v-if="film.directors?.length"><strong>Director:</strong> {{ film.directors.join(', ') }}</div>
          <div v-if="film.stars?.length"><strong>Cast:</strong> {{ film.stars.join(', ') }}</div>
          <div v-if="!film.directors?.length && !film.stars?.length">No cast information available.</div>
        </div>
      </div>

      <!-- Auto-Optimal Cinema Banner -->
      <div class="card accent-cyan" style="margin-bottom:12px;padding:11px 14px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
        <div>
          <div style="font-weight:700;font-size:13px;color: var(--text-main);">Playback settings</div>
          <div style="font-size:11.5px;color:var(--text-muted);">Play uses your Experience profile. A subtitle choice made here takes priority for this launch.</div>
        </div>
        <div class="btn-row">
          <button v-if="revResumeAt && revStatus !== 'finished'" class="btn btn-emerald" @click="playFilm('Auto', 'SmartCinema', false)">
            <BreezeIcon name="play" :size="13" /> Resume {{ revResumeAt }}
          </button>
          <button v-if="revResumeAt" class="btn btn-amber" @click="playFilm('Auto', 'SmartCinema', true)" title="Ignore saved position and restart from 00:00:00">
            Start Over
          </button>
          <button v-if="!(revResumeAt && revStatus !== 'finished')" class="btn btn-gold" @click="autoPlayFilmFromModal">Play</button>
          <button v-if="film.filePath" class="btn btn-teal" title="Stream wirelessly to any Smart TV over Wi-Fi (Zero HDMI cable needed — DLNA Direct-Play or Smart TV Browser)" @click="castMediaToSmartTv(film.filePath, film.title, 'video')">
            <BreezeIcon name="tv" :size="13" /> Cast to TV (Wi-Fi)
          </button>
          <button class="btn btn-pink" @click="openWatchOrPlayTogether('film', film)"><BreezeIcon name="users" :size="13" /> Watch Together</button>
          <button class="btn btn-cyan" @click="openAutoTuneModal('film', film)">Customize Recipe</button>
        </div>
        <div class="btn-row" style="width:100%;gap:8px;padding-top:8px;border-top:1px solid var(--border-subtle);flex-wrap:wrap;">
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;">
            <strong>Audio:</strong>
            <select class="select" v-model="filmAudioPref" style="padding:3px 7px;font-size:11.5px;">
              <option value="">Global Default ({{ (store.cinemaSettings?.preferredAudioLang || 'de').toUpperCase() }})</option>
              <option v-for="l in SUB_LANGS" :key="'a-' + l.code" :value="l.code">{{ l.label }}</option>
            </select>
          </label>
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;">
            <strong>Text / Sub:</strong>
            <select class="select" v-model="filmSubPref" @change="launchSubChanged = true" style="padding:3px 7px;font-size:11.5px;">
              <option value="">Global Default ({{ store.cinemaSettings?.subtitlesMode === 'off' ? 'OFF' : (store.cinemaSettings?.preferredSubLang || 'de').toUpperCase() }})</option>
              <option value="off">Off (No Subtitles)</option>
              <option v-for="l in SUB_LANGS" :key="'s-' + l.code" :value="l.code">{{ l.label }}</option>
            </select>
          </label>
          <label style="font-size:12px;display:flex;align-items:center;gap:5px;" title="Top-of-screen bilingual secondary subtitle in mpv (--secondary-sid)">
            <strong>Dual Sub (Top):</strong>
            <select class="select" v-model="filmDualSubPref" style="padding:3px 7px;font-size:11.5px;">
              <option value="off">Off (Single Sub)</option>
              <option v-for="l in SUB_LANGS" :key="'ds-' + l.code" :value="l.code">+ Top {{ l.label }}</option>
            </select>
          </label>
          <button class="btn btn-sm btn-emerald" :disabled="langSaving" @click="saveFilmLangPrefs">
            {{ langSaving ? 'Saving...' : 'Save Lang' }}
          </button>
          <span style="font-size:11px;color:var(--text-dim);">Track support depends on the player. Dual subtitles require mpv.</span>
        </div>
      </div>

      <!-- SUBTITLES (.SRT / .ZIP) & DUBBING AUDIO (DUBLAJ) STUDIO -->
      <div class="card accent-teal" style="margin-bottom:12px;padding:11px 14px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
          <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
            <strong style="font-size:13px;color:var(--text-main);">Subtitles &amp; Dubbing (Dublaj) Studio</strong>
            <span v-if="liveSubLangs.length" class="badge badge-emerald">✓ Subtitles On Disk: {{ liveSubLangs.join(' • ') }}</span>
            <span v-else-if="alignSubFiles.length" class="badge badge-emerald">External SRT found</span>
            <span v-else class="badge badge-amber">No external subtitles detected</span>
            <span v-if="liveDubFiles.length" class="badge badge-pink">✓ Dub Audio Attached: {{ liveDubFiles.map(d => String(d.lang || '').toUpperCase()).join(' • ') }}</span>
          </div>
          <span style="font-size:11px;color:var(--text-muted);">UTF-8 Turkish / German auto-conversion • Lossless MKV dub mux</span>
        </div>

        <div v-if="subStatusBanner" style="margin-bottom:9px;padding:7px 10px;border-radius:8px;font-size:12px;line-height:1.45;" :style="subStatusBanner.ok ? 'background:rgba(16,185,129,0.14);border:1px solid rgba(16,185,129,0.45);color:var(--text-emerald);' : (subStatusBanner.warn ? 'background:var(--amber-dim);border:1px solid var(--amber-border);color:var(--text-amber);' : 'background:var(--rose-dim);border:1px solid rgba(244,63,94,0.45);color:var(--text-rose);')">
          {{ subStatusBanner.text }}
        </div>

        <!-- Row 1: Subtitles Online Fetch + Local .SRT/.ASS/.ZIP Upload -->
        <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;gap:7px;">
          <span style="font-size:12px;font-weight:700;min-width:74px;">Subtitles:</span>
          <select class="select" v-model="subLang" style="padding:4px 7px;font-size:12px;">
            <option v-for="l in SUB_LANGS" :key="'st-'+l.code" :value="l.code">{{ l.label }}</option>
          </select>
          <button class="btn btn-sm btn-cyan" :disabled="subBusy || alignBusy || whisperBusy" @click="patchSub">
            {{ subBusy ? 'Searching...' : 'Auto-Fetch .SRT Online' }}
          </button>
          <input ref="subFileInput" type="file" accept=".srt,.ass,.ssa,.vtt,.sub,.zip" style="display:none;" @change="onSubFilePicked" />
          <button class="btn btn-sm btn-emerald" :disabled="subBusy || alignBusy || whisperBusy" title="Attach any downloaded .SRT, .ASS, .VTT, or .ZIP subtitle package — automatically converts Turkish/German encoding to clean UTF-8!" @click="subFileInput?.click()">
            + Import .SRT / .ZIP File
          </button>
          <button class="btn btn-sm btn-purple" :disabled="whisperBusy || alignBusy || subBusy" title="Generate .SRT subtitles directly from film audio via Cloud GPU Turbo or Local Whisper STT" @click="generateWhisperOfflineSrt">
            {{ whisperBusy ? 'Whisper Transcribing...' : '✦ Generate Turbo / Whisper .SRT' }}
          </button>
        </div>

        <!-- Row 1B: Out-of-Sync Subtitle Voice-Activity Auto-Aligner & ±ms Shifter -->
        <div v-if="alignSubFiles.length" class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;gap:6px;padding:6px 8px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);">
          <span style="font-size:11.5px;font-weight:700;color:var(--text-cyan);">Sync .SRT:</span>
          <select v-model="selectedAlignSub" :disabled="alignBusy || subBusy || whisperBusy" class="select" style="padding:3px 7px;font-size:11.5px;max-width:210px;">
            <option v-for="sf in alignSubFiles" :key="sf.filePath" :value="sf.filePath">{{ sf.fileName }}</option>
          </select>
          <button class="btn btn-sm btn-cyan" :disabled="alignBusy || subBusy || whisperBusy" title="Compare timing against a full embedded subtitle track without editing the SRT" @click="runSubAutoAlign(true, null)">
            {{ alignBusy ? 'Scanning...' : 'Detect Drift & FPS' }}
          </button>
          <button class="btn btn-sm btn-emerald" :disabled="alignBusy || subBusy || whisperBusy" title="Review the offset and speed, then choose whether to save" @click="runSubAutoAlign(false, null)">
            Review &amp; Save
          </button>
          <button class="btn btn-sm btn-gold" :disabled="alignBusy || subBusy || whisperBusy" title="Verify runtime match &amp; replace broken/wrong-cut/forced .SRT automatically (.ucc_sub_bak saved)" @click="healSelectedSrt">
            Verify &amp; Heal
          </button>
          <input v-model.number="manualShiftMs" type="number" step="100" class="input" style="width:76px;padding:3px 6px;font-size:11.5px;" title="Shift in milliseconds (+ delays subs, - shows subs earlier)" />
          <span style="font-size:11px;color:var(--text-muted);">ms</span>
          <button class="btn btn-sm btn-emerald" :disabled="alignBusy || subBusy || whisperBusy || !manualShiftMs" @click="runSubAutoAlign(false, Number(manualShiftMs))">Review Shift</button>
          <button class="btn btn-sm btn-teal" :disabled="alignBusy || subBusy || whisperBusy" @click="runSubAutoAlign(false, -500)">-500ms</button>
          <button class="btn btn-sm btn-teal" :disabled="alignBusy || subBusy || whisperBusy" @click="runSubAutoAlign(false, 500)">+500ms</button>
          <button v-if="alignSubFiles.find(x => x.filePath === selectedAlignSub)?.hasAlignBackup" class="btn btn-sm btn-amber" :disabled="alignBusy || subBusy || whisperBusy" @click="rollbackAlignedSub">Restore Original</button>
          <button class="btn btn-sm btn-purple" :disabled="alignBusy || subBusy || whisperBusy" title="Translate selected .SRT subtitle into Turkish (.tr.srt) via Cloud Turbo" @click="translateSelectedSrt('tr')">→ TR .SRT</button>
          <button class="btn btn-sm btn-indigo" :disabled="alignBusy || subBusy || whisperBusy" title="Translate selected .SRT subtitle into German (.de.srt) via Cloud Turbo" @click="translateSelectedSrt('de')">→ DE .SRT</button>
        </div>

        <!-- Row 2: External Dubbing Audio Attach + Lossless MKV Mux + Dubbed Release Search -->
        <div class="btn-row" style="flex-wrap:wrap;gap:7px;">
          <span style="font-size:12px;font-weight:700;min-width:74px;">Dubbing:</span>
          <select class="select" v-model="dubLang" style="padding:4px 7px;font-size:12px;">
            <option v-for="l in SUB_LANGS" :key="'db-'+l.code" :value="l.code">{{ l.label }}</option>
          </select>
          <input ref="dubFileInput" type="file" accept=".ac3,.eac3,.aac,.mka,.mp3,.dts,.flac,.wav,.ogg,.opus,.m4a,.mp4,.mkv,.avi,.webm" style="display:none;" @change="onDubFilePicked" />
          <button class="btn btn-sm btn-pink" :disabled="dubBusy" title="Pick an external dubbing audio track (.ac3/.aac/.mka/.mp3/.dts) OR even a dubbed .mp4/.mkv video file (FFmpeg automatically extracts its audio track!)" @click="dubFileInput?.click()">
            {{ dubBusy ? `Uploading Dub (${dubUploadPct}%)...` : '+ Attach Dub Audio (.AC3 / .MP3 / .MKA / .MP4)' }}
          </button>
          <button v-if="liveDubFiles.length" class="btn btn-sm btn-teal" :disabled="!!dubAlignBusy" title="Cross-correlate voice onset envelope between original film audio and dub track to fix lip-sync delay automatically" @click="autoSyncDubAudioDelay(liveDubFiles[0])">
            {{ dubAlignBusy ? 'Syncing Dub...' : 'Auto-Sync Dub Audio Delay' }}
          </button>
          <button class="btn btn-sm btn-indigo" :disabled="dubSearchLoading" @click="searchDubbedReleases">
            {{ dubSearchLoading ? 'Searching...' : `Find ${dubLang.toUpperCase()} Dubbed / Dual Release` }}
          </button>
        </div>

        <!-- Live 0-100% XHR Dubbing Audio Upload Progress Bar -->
        <div v-if="dubBusy" style="margin-top:8px;padding:7px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);">
          <div style="display:flex;justify-content:space-between;align-items:center;font-size:11.5px;margin-bottom:4px;">
            <span>Uploading &amp; attaching {{ dubLang.toUpperCase() }} dubbing audio…</span>
            <strong style="color:var(--text-pink);">{{ dubUploadPct }}%</strong>
          </div>
          <div class="bar-track" style="height:6px;">
            <div class="bar-fill emerald" :style="{ width: `${Math.max(3, dubUploadPct)}%`, transition: 'width 0.15s ease' }"></div>
          </div>
        </div>

        <!-- Attached Dubbing Audio Files List -->
        <div v-if="liveDubFiles.length" style="margin-top:9px;display:flex;flex-direction:column;gap:6px;">
          <div v-for="df in liveDubFiles" :key="df.filePath" style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:8px;padding:6px 10px;font-size:12px;">
            <div>
              <span class="badge badge-pink" style="margin-right:6px;">{{ String(df.lang || '').toUpperCase() }} DUB</span>
              <strong>{{ df.fileName }}</strong>
              <span style="color:var(--text-muted);margin-left:6px;">({{ df.sizeMb }} MB • Auto-loaded in mpv / MPC-HC / VLC)</span>
            </div>
            <div class="btn-row" style="gap:5px;">
              <button class="btn btn-sm btn-emerald" @click="filmAudioPref = df.lang; playFilm('Auto', 'SmartCinema', false)">Play With Dub</button>
              <button class="btn btn-sm btn-teal" :disabled="!!dubAlignBusy" title="Automatically detect & align dubbing audio delay against original film dialog" @click="autoSyncDubAudioDelay(df)">
                {{ dubAlignBusy === df.filePath ? 'Syncing...' : 'Auto-Sync Dub Audio Delay' }}
              </button>
              <button class="btn btn-sm btn-cyan" :disabled="!!dubMuxBusy" title="Permanently embed this dubbing track inside the movie MKV with 0 quality loss (works on Smart TV Wi-Fi Cast &amp; Watch Parties!)" @click="mergeDubIntoMkv(df)">
                {{ dubMuxBusy === df.filePath ? 'Merging MKV...' : 'Merge Into MKV (Lossless)' }}
              </button>
              <button class="btn btn-sm btn-rose" title="Move external dub sidecar to Recycle Bin" @click="removeDubFile(df)">×</button>
            </div>
          </div>
        </div>

        <!-- Dubbed / Dual-Audio Release Finder Results -->
        <div v-if="dubSearchResults" style="margin-top:9px;border-top:1px solid var(--border-subtle);padding-top:8px;">
          <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;">
            <strong style="font-size:12px;color:var(--text-cyan);">{{ dubSearchResults.lang }} Dubbed / Dual-Audio Releases ({{ (dubSearchResults.results || []).length }})</strong>
            <button class="btn btn-sm btn-rose" style="padding:1px 7px;font-size:11px;" @click="dubSearchResults = null">Close</button>
          </div>
          <div v-if="!(dubSearchResults.results || []).length" style="font-size:11.5px;color:var(--text-muted);">
            {{ dubSearchResults.message }}
          </div>
          <div v-else style="max-height:175px;overflow-y:auto;display:flex;flex-direction:column;gap:5px;padding-right:4px;">
            <div v-for="(dr, idx) in dubSearchResults.results" :key="idx" style="display:flex;justify-content:space-between;align-items:center;gap:8px;background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:7px;padding:5px 9px;font-size:11.5px;">
              <div style="min-width:0;flex:1;">
                <div style="font-weight:700;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="dr.title">{{ dr.title }}</div>
                <div style="display:flex;gap:5px;align-items:center;margin-top:2px;color:var(--text-muted);">
                  <span v-if="dr.isDubMatch" class="badge badge-pink">{{ dr.lang }} Dub / Dual</span>
                  <span class="badge badge-gold">{{ dr.quality }}</span>
                  <span>{{ dr.sizeGb }} GB</span>
                  <span>• {{ dr.seeds }} seeds</span>
                  <span>• {{ dr.source }}</span>
                </div>
              </div>
              <button class="btn btn-sm btn-emerald" @click="downloadDubbedRelease(dr)">Download</button>
            </div>
          </div>
        </div>
      </div>

      <!-- FFprobe Stream Inspector Output -->
      <div v-if="probeData" class="card accent-cyan" style="margin-bottom:12px;font-size:12.5px;line-height:1.7;">
        <div><strong>Video:</strong> {{ probeData.resolution }} • {{ probeData.videoCodec }} ({{ probeData.pixelFormat }}) • {{ probeData.bitrateMbps }} Mbps • <span class="badge badge-gold">{{ probeData.dynamicRange }}</span></div>
        <div><strong>Audio Streams:</strong> {{ (probeData.audioTracks || []).join(' | ') || 'None' }}</div>
        <div><strong>Embedded Subtitles ({{ (probeData.embeddedSubtitles || []).length }}):</strong> {{ (probeData.embeddedSubtitles || []).map(s => `${s.lang} (${s.codec})`).join(', ') || 'None' }}</div>
      </div>

      <!-- Official Alternate Cuts / Editions Lookup -->
      <div v-if="altCutsData" class="card accent-indigo" style="margin-bottom:12px;padding:10px 12px;font-size:12px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:6px;">
          <strong>Known Official Cuts &amp; Editions (Director's Cut / Extended / Unrated)</strong>
          <div class="btn-row" style="gap:4px;flex-wrap:wrap;">
            <button v-if="altCutsData.wikiUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(altCutsData.wikiUrl)">Wikipedia</button>
            <button v-if="altCutsData.links?.imdbAlternateUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(altCutsData.links.imdbAlternateUrl)">IMDb Alt Versions</button>
            <button v-if="altCutsData.links?.blurayComUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(altCutsData.links.blurayComUrl)">Blu-ray.com</button>
            <button v-if="altCutsData.links?.justWatchUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(altCutsData.links.justWatchUrl)">JustWatch</button>
          </div>
        </div>
        <div v-if="altCutsData.mentionedCuts?.length" style="display:flex;gap:5px;flex-wrap:wrap;margin-bottom:6px;">
          <span v-for="c in altCutsData.mentionedCuts" :key="c" class="badge badge-indigo">{{ c }}</span>
          <span v-for="rt in (altCutsData.runtimesMin || [])" :key="rt" class="badge badge-gold">{{ rt }} min</span>
        </div>
        <div v-if="altCutsData.snippets?.length" style="display:flex;flex-direction:column;gap:4px;color:var(--text-muted);line-height:1.45;">
          <div v-for="(sn, idx) in altCutsData.snippets" :key="idx">• {{ sn }}</div>
        </div>
        <div v-else style="color:var(--text-muted);">
          No alternate cut mentions found in Wikipedia text — check IMDb Alternate Versions or Blu-ray.com above for complete release editions.
        </div>
      </div>

      <!-- Playback shortcuts, title links and deletion -->
      <div class="btn-row" style="justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-cyan" @click="playFilm('Auto', 'TvSpeakersCinema')">TV + Speakers</button>
          <button class="btn btn-emerald" @click="playFilm('Auto', 'TvPlusSpeakersCinema')">TV + Room speakers · Mirror</button>
          <button class="btn btn-purple" @click="playFilm('Auto', 'CoupleCouchTv')">TV + 2 headsets · Mirror</button>
          <button class="btn btn-sm btn-teal" @click="inspectStreams">Audio and subtitle tracks</button>
          <button class="btn btn-sm btn-indigo" :disabled="altCutsLoading" @click="checkAlternateCuts">
            {{ altCutsLoading ? 'Checking...' : 'Alternate Cuts' }}
          </button>
          <button v-if="film.imdbUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(film.imdbUrl)">IMDb</button>
          <button v-if="film.metacriticUrl" class="btn btn-sm btn-emerald" title="Open Official Metacritic Page" @click="openExternalUrl(film.metacriticUrl)">MC</button>
          <button
            v-for="cl in customFilmLinks"
            :key="cl.id"
            class="btn btn-sm"
            :class="cl.hue ? `btn-${cl.hue}` : 'btn-cyan tab-idle'"
            @click="openExternalUrl(cl.resolvedUrl)"
          >{{ cl.label }}</button>
          <button class="btn btn-sm btn-lime" @click="jumpToEditFilmLinks">+ Edit Links</button>
          <button class="btn btn-sm btn-gold" @click="openFolder">Folder</button>
        </div>
        <button class="btn btn-sm btn-rose" @click="deleteOpen = !deleteOpen">Delete Film</button>
      </div>

      <!-- Safe Windows Recycle Bin Confirmation Panel -->
      <div v-if="deleteOpen" class="card" style="margin-top:10px;border-color:rgba(218,68,83,0.7);background:var(--rose-dim);">
        <div style="font-size:13px;font-weight:800;color:var(--text-rose);margin-bottom:6px;">
          Move '<span data-no-i18n>{{ film.title }}</span>' to Windows Recycle Bin (100% Recoverable — ~{{ film.sizeGb || '?' }} GB)
        </div>
        <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;word-break:break-all;">
          <strong>Target:</strong> {{ (deleteMode === 'folder' && film.hasDedicatedFolder !== false) ? film.folderPath : film.filePath }}
          <span v-if="film.hasDedicatedFolder === false" style="color:var(--text-amber);display:block;margin-top:3px;">
            Standalone file in shared root ({{ film.folderPath }}) — root folder stays protected.
          </span>
        </div>
        <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;">
          <div class="btn-row">
            <label style="font-size:12px;cursor:pointer;display:flex;align-items:center;gap:5px;">
              <input type="radio" value="fileOnly" v-model="deleteMode" /> Video file only
            </label>
            <label v-if="film.hasDedicatedFolder === false" style="font-size:12px;cursor:pointer;display:flex;align-items:center;gap:5px;">
              <input type="radio" value="fileAndSidecars" v-model="deleteMode" /> Video + matching .srt subtitles
            </label>
            <label v-else style="font-size:12px;cursor:pointer;display:flex;align-items:center;gap:5px;">
              <input type="radio" value="folder" v-model="deleteMode" /> Entire movie folder
            </label>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-rose" @click="deleteOpen = false">Cancel</button>
            <button class="btn btn-sm btn-rose" :disabled="deleteBusy" @click="confirmDeleteFilm">
              {{ deleteBusy ? 'Deleting...' : 'Move to Recycle Bin' }}
            </button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.cast-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(175px, 1fr));
  gap: 8px;
  max-height: 250px;
  overflow-y: auto;
  padding-right: 4px;
}
.person-card {
  display: flex;
  align-items: center;
  gap: 9px;
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
  border-radius: 10px;
  padding: 6px 8px;
  min-width: 0;
}
.person-card.dir {
  border-color: rgba(250, 204, 21, 0.45);
  min-width: 195px;
}
.person-photo {
  width: 46px;
  height: 58px;
  border-radius: 7px;
  object-fit: cover;
  object-position: top center;
  flex-shrink: 0;
  border: 1px solid rgba(255, 255, 255, 0.14);
}
.person-fallback {
  display: flex;
  align-items: center;
  justify-content: center;
  background: linear-gradient(135deg, var(--bg-card-hover), var(--bg-oled));
  color: var(--text-cyan);
  font-weight: 800;
  font-size: 14px;
}
.person-info {
  min-width: 0;
  flex: 1;
}
.person-name {
  font-size: 12px;
  font-weight: 700;
  color: var(--text-main);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.person-role {
  font-size: 10.5px;
  color: var(--text-muted);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  margin-top: 2px;
}
</style>
