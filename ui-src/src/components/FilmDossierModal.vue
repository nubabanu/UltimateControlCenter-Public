<script setup>
import { reviewFilmRemoval, filmText as tx } from '../composables/filmRemoval';
import { askConfirm } from '../composables/useConfirm';
import { confirmPlayback, needsWindowsMix } from '../composables/confirmPlayback';
import { ref, computed, watch, onMounted, onUnmounted, nextTick } from 'vue';
import {
  store, api, notify, filmPosterUrl, setItemProgress, refreshItemMetacritic,
  openAutoTuneModal, openExternalUrl, loadFilms, openWatchOrPlayTogether,
  openCollectionPicker, getItemLabels, resolveCustomLinks, navigateToFeature, castMediaToSmartTv, TOKEN
} from '../stores/appStore';
import { uiLang } from '../composables/useI18n';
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

const id = store.filmDossierId;
const film = computed(() => store.films.find(f => f.id === id) || null);
const dialog = ref(null);
const previousFocus = document.activeElement;
let mounted = true;
const current = () => mounted && store.filmDossierId === id && !!film.value;
const section = ref('info');
const tabs = computed(() => [
  ['info',tx('Overview','Überblick','Genel bakış')],
  ['player',tx('Playback','Wiedergabe','Oynatma')],
  ['text',tx('Subtitles','Untertitel','Altyazılar')],
  ['audio',tx('Dubbing','Synchronfassung','Dublaj')],
  ['files',tx('Files & links','Dateien & Links','Dosyalar ve bağlantılar')]
]);
const langs = computed(() => {
  const names = new Intl.DisplayNames([uiLang.value || 'en'], {type:'language'});
  return SUB_LANGS.map(item => ({code:item.code,label:names.of(item.code) || item.label}));
});
const working = computed(()=>tx('Working…','In Bearbeitung…','İşleniyor…'));
const off = computed(() => tx('Off','Aus','Kapalı'));
const noScore = computed(() => tx('Unrated','Ohne Wertung','Puan yok'));
const states = computed(() => [['unstarted',tx('Unseen','Ungesehen','İzlenmedi')],['in_progress',tx('In progress','Begonnen','Devam ediyor')],['finished',tx('Finished','Gesehen','İzlendi')]]);
const status = ref('');
const bannerSection=ref('');

const activePage = ref(null);
watch(section, async () => {
  status.value='';
  await nextTick();
  if (activePage.value) activePage.value.scrollTop=0;
  if (['player','text'].includes(section.value) && !probeData.value) inspectStreams();
});
function trapFocus(e) {
  const controls=[...dialog.value.querySelectorAll('button:enabled,input:enabled,textarea:enabled,select:enabled,a[href],summary')]
    .filter(x=>x.getClientRects().length);
  if(e.shiftKey && document.activeElement===controls[0]) { e.preventDefault(); controls.at(-1)?.focus(); }
  else if(!e.shiftKey && document.activeElement===controls.at(-1)) { e.preventDefault(); controls[0]?.focus(); }
}
onMounted(()=>dialog.value?.querySelector('[data-film-close]')?.focus());
onUnmounted(()=>{mounted=false; if (previousFocus?.isConnected) previousFocus.focus({preventScroll:true});});
const customFilmLinks = computed(() => {
  const f = film.value;
  if (!f) return [];
  const existing = new Set([f.imdbUrl, f.metacriticUrl].filter(Boolean).map(url => url.replaceAll('+', '%20')));
  return resolveCustomLinks('film', f).filter(link => !existing.has(link.resolvedUrl.replaceAll('+', '%20')))
    .map(link => link.id === 'lnk_imdb_film' && link.label === 'IMDb' && f.imdbUrl
      ? { ...link, label: tx('Search IMDb','IMDb durchsuchen','IMDb’de ara') } : link);
});
const householdProf = computed(() => store.customization?.state?.profile || {
  householdMode: 'couple',
  primaryUserName: 'Player 1',
  partnerUserName: 'Partner'
});
const isSoloMode = computed(() => householdProf.value.householdMode === 'solo');

const probeData = ref(null);
const altCutsLoading = ref(false);
const altCutsData = ref(null);
const subLang = ref('de');
const subBusy = ref(false);
const subStatusBanner = ref(null); // { ok, warn, text }
watch(subStatusBanner,()=>{bannerSection.value=section.value;},{flush:'sync'});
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

const filmDualSubPref = ref('off');

const whisperBusy = ref(false);
const alignBusy = ref(false);
const alignSubFiles = ref([]);
const selectedAlignSub = ref('');
const manualShiftMs = ref(0);

// Couple Watched Review State (3-State: unstarted | in_progress | finished)
const revStatus = ref('unstarted');
const revResumeAt = ref('');

const revWife = ref(0);
const revHusband = ref(0);
const revNotes = ref('');
const revSaving = ref(false);

// Safe Delete Confirm State

const deleteMode = ref('fileOnly');
const deleteBusy = ref(false);

// Cast (Actors + Roles + Photos) & Directors (+ Photos)
const castLoading = ref(false);
const castState = ref('');
const people = computed(()=>['directors','cast'].flatMap(group =>
  (castData.value[group]?.length ? castData.value[group] : (film.value?.[group==='cast'?'stars':'directors']||[]).map(name=>({name})))
  .map((person,i)=>({...person, group, key:[group,i,person.name,person.role,person.photoUrl].join('|')}))));
const castInfo = computed(()=>({
  failed:tx('Could not refresh credits.','Mitwirkende konnten nicht geladen werden.','Kadro alınamadı.'),
  unidentified:tx('Film identity unconfirmed.','Film nicht eindeutig erkannt.','Film kimliği doğrulanmadı.'),
  empty:tx('No credits returned.','Keine Mitwirkenden gefunden.','Kadro bilgisi bulunamadı.')
}[castState.value] || ''));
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
  if (!f || castLoading.value) return;
  castLoading.value = true;
  try {
    const q = new URLSearchParams({
      imdbId: f.imdbId || '',
      title: f.title || '',
      year: f.year || '',
      refresh: refresh ? '1' : '0'
    });
    const r = await api(`/api/cinema/cast/${encodeURIComponent(f.id)}?${q.toString()}`);
    if (!current()) return;
    if (r?.ok && (r.directors?.length || r.cast?.length)) {
      castData.value = { directors:r.directors||[],cast:r.cast||[] };
      brokenImgs.value={};
      castState.value='';
    } else castState.value=r?.state || (r?.ok?'empty':'failed');
  } catch {castState.value='failed';}
  finally {castLoading.value=false;}
}

let listingRequest = 0;
async function loadSubAndDubState(f, preferred = null) {
  if (!current()) return;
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
    const files = alignSubFiles.value;
    selectedAlignSub.value = files.find(item => item.filePath === preferred)?.filePath ||
      files.find(item => item.filePath === selectedAlignSub.value)?.filePath || (files.length === 1 ? files[0].filePath : '');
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

const baseline = ref({});
function values() {
  return {watchStatus:revStatus.value, resumeAt:revStatus.value==='in_progress'?revResumeAt.value.trim():'',
    husbandScore:revHusband.value, ...(!isSoloMode.value ? {wifeScore:revWife.value}:{}), notes:revNotes.value,
    preferredAudioLang:filmAudioPref.value, preferredSubLang:filmSubPref.value, preferredDualSubLang:filmDualSubPref.value};
}
const changes=computed(()=>Object.fromEntries(Object.entries(values()).filter(([k,v])=>v!==baseline.value[k])));
const dirty=computed(()=>Object.keys(changes.value).length>0);
const diaryDirty=computed(()=>Object.keys(changes.value).some(k=>!k.startsWith('preferred')));
const launching=ref(false);
const busy=computed(()=>revSaving.value || launching.value || deleteBusy.value || !!dubMuxBusy.value || !!dubAlignBusy.value ||
  dubBusy.value || subBusy.value || alignBusy.value || whisperBusy.value);
const selectedFile=computed(()=>alignSubFiles.value.find(f=>f.filePath===selectedAlignSub.value));
const probeBusy=ref(false);
const probeError=ref('');
const supportsDual=computed(()=>String(store.cinemaSettings?.cinemaPlayer||'mpv').toLowerCase()==='mpv');
const evidence=ref(null);
const evidenceRows=computed(()=>{
  const r=evidence.value;
  if(!r)return [];
  const missing=tx('Unverified','Ungeprüft','Doğrulanmadı');
  return [
    [tx('Search','Suche','Arama'),r.openedSearch?tx('Browser requested','Browser angefordert','Tarayıcı istendi'):r.source || (r.savedPath?tx('File','Datei','Dosya'):missing)],
    [tx('Saved','Gespeichert','Kaydedildi'),r.savedPath?.split(/[\\/]/).pop() || '–'],
    [tx('Edition','Fassung','Sürüm'),r.matchedSource?tx('Matched','Zugeordnet','Eşleşti'):missing],
    [tx('Timing','Timing','Zamanlama'),r.timingEvidence==='embedded-timestamps'?tx('Original timestamps','Originalzeiten','Orijinal zamanlar'):
      r.synced?tx('Measured','Gemessen','Ölçüldü'):missing]
  ];
});
const spoken=ref('auto');
const audioIndex=ref(null);
const reference=ref(null);
const anchors=ref([['',''],['',''],['','']]);
const archive=ref(null);
const archiveEntry=ref(null);
const primary=computed(()=>filmSubPref.value || (store.cinemaSettings?.subtitlesMode==='off'?'off':store.cinemaSettings?.preferredSubLang || 'de'));
function changeStatus(value) {
  revStatus.value=value;
  if(value!=='in_progress')revResumeAt.value='';
}
function resetDual(){
  if(primary.value==='off'||primary.value===filmDualSubPref.value) filmDualSubPref.value='off';
}
watch(() => film.value?.id, () => {
  const f = film.value;
  probeData.value = null;
  altCutsData.value = null;

  deleteMode.value = 'fileOnly';
  subStatusBanner.value = null;
  dubSearchResults.value = null;
  selectedAlignSub.value = '';
  alignSubFiles.value = [];
  liveDubFiles.value = [];
  filmDualSubPref.value = f?.preferredDualSubLang || '';
  if (f) {
    revStatus.value = f.watchStatus || (f.isWatched ? 'finished' : 'unstarted');
    revResumeAt.value = revStatus.value==='in_progress' ? (f.resumeAt || '') : '';

    revWife.value = f.wifeScore || 0;
    revHusband.value = f.husbandScore || 0;
    revNotes.value = f.notes || '';
    filmAudioPref.value = f.preferredAudioLang || '';
    filmSubPref.value = f.preferredSubLang || '';

    liveSubLangs.value = f.externalSubLangs || [];
    subLang.value = (f.preferredSubLang && f.preferredSubLang !== 'off') ? f.preferredSubLang : (store.cinemaSettings?.preferredSubLang || 'de');
    dubLang.value = f.preferredAudioLang || store.cinemaSettings?.preferredAudioLang || 'tr';
    baseline.value=values();
    loadCast(f, false);
    loadSubAndDubState(f);
  }
}, { immediate: true });

async function saveReview() {
  if(!current() || revSaving.value || !dirty.value) return false;
  const patch={...changes.value};
  if('resumeAt' in patch && !patch.watchStatus)patch.watchStatus=revStatus.value;
  if(patch.resumeAt && !/^\d{1,2}:[0-5]\d:[0-5]\d$/.test(patch.resumeAt)){
    status.value=tx('Enter HH:MM:SS','Bitte HH:MM:SS eingeben','SS:DD:SS girin');
    return false;
  }
  revSaving.value=true;
  try {
    const r=await api('/api/cinema/review',{id,...patch});
    if(!current())return false;
    if(!r?.ok)throw new Error(r?.message || 'Save failed');
    for(const key of [...Object.keys(patch),'isWatched','coupleScore','lastWatched','lastWatchedTs'])
      if(key in r)film.value[key]=r[key];
    if('watchStatus' in patch) {
      revResumeAt.value=r.resumeAt||'';
      film.value.resumeAt=revResumeAt.value;
      if(revStatus.value!=='in_progress')film.value.progressPct=revStatus.value==='finished'?100:0;
    }
    if('notes' in patch) revNotes.value=r.notes??patch.notes;
    baseline.value=values();
    status.value=tx('Saved for this film','Für diesen Film gespeichert','Bu film için kaydedildi');
    return true;
  } catch(e) {status.value=tx('Save failed','Speichern fehlgeschlagen','Kaydedilemedi')+' · '+e.message;return false;}
  finally {revSaving.value=false;}
}

async function canLeave() {
  if(busy.value) return false;
  return !dirty.value || await askConfirm({title:tx('Discard unsaved changes?','Änderungen verwerfen?','Değişiklikler silinsin mi?'),
    message:film.value?.title,confirmText:tx('Discard','Verwerfen','Vazgeç'),cancelText:tx('Keep editing','Weiter bearbeiten','Düzenlemeye dön'),danger:true});
}
async function requestClose(){
  if(await canLeave() && store.filmDossierId===id)store.filmDossierId=null;
}
defineExpose({requestClose});
async function leaveFor(action) {
  if(!await canLeave() || !current())return;
  const target=film.value;
  store.filmDossierId=null;
  if(action==='profile')openAutoTuneModal('film',target);
  if(action==='party')openWatchOrPlayTogether('film',target);
  if(action==='links')navigateToFeature({tab:'tab-setup',subTab:'connections'});
}
async function playFilm(player='SmartCinema',startFromZero=false, dub=null) {
  if(!current() || busy.value || !await confirmPlayback(player))return;
  if(diaryDirty.value && (!await askConfirm({title:tx('Save before playing?','Vor dem Start speichern?','Oynatmadan önce kaydedilsin mi?'),
    message:tx('This saves all edits for this film.','Alle Änderungen für diesen Film werden gespeichert.','Bu filmdeki tüm değişiklikler kaydedilir.')}) || !await saveReview()))return;
  if(!current())return;
  launching.value=true;
  try {
    const arg=key=>key in changes.value ? changes.value[key] || 'default' : undefined;
    const r=await api('/api/cinema/play',{path:film.value.filePath, profile:'Auto',player,startFromZero,
      resumeAt:startFromZero?'':revResumeAt.value, confirmWindowsMix:needsWindowsMix(player),
      dubPath:dub?.filePath, audioLang:dub?.lang || arg('preferredAudioLang'), subLang:arg('preferredSubLang'), secondarySubLang:arg('preferredDualSubLang')});
    if(!current())return;
    if(!r?.ok)throw new Error(r?.message || 'Player unavailable');
    notify(r.message);
    store.filmDossierId=null;
  } catch(e){status.value=tx('Playback failed','Wiedergabe fehlgeschlagen','Oynatma başarısız')+' · '+e.message;}
  finally {launching.value=false;}
}
function clearSubtitleResult() {
  evidence.value=null;
  subStatusBanner.value=null;
}
async function generateWhisper(cloud) {
  if(!current() || busy.value || audioIndex.value==null)return;
  if(cloud && !await askConfirm({title:tx('Send audio to the configured provider?','Ton an den eingerichteten Anbieter senden?','Ses sağlayıcıya gönderilsin mi?'),
    message:tx('The configured fallback policy applies.','Die eingestellte Ausweichregel gilt.','Yapılandırılan yedekleme kuralı uygulanır.')}))return;
  if(!current())return;
  whisperBusy.value=true;
  clearSubtitleResult();
  try {
    const r=await api(cloud?'/api/wave5/gpu-media/subtitles':'/api/wave4/cinema/whisper-srt',
      {path:film.value.filePath,lang:spoken.value,audioStreamIndex:audioIndex.value});
    if(!current())return;
    evidence.value=r.ok?{...r,savedPath:r.srtPath,source:r.provider||'Whisper'}:null;
    subStatusBanner.value={ok:r.ok,warn:true,text:r.message};
    if(r?.ok)await loadSubAndDubState(film.value,r.srtPath);
  } catch(e){alignmentError(e);}
  finally {whisperBusy.value=false;}
}

let alignmentVersion = 0;
watch([selectedAlignSub, () => film.value?.filePath, () => store.filmDossierId], () => {
  ++alignmentVersion;
  manualShiftMs.value = 0;
  reference.value=null;
  anchors.value=[['',''],['',''],['','']];
}, { flush: 'sync' });
watch([() => film.value?.filePath, () => store.filmDossierId], () => { ++listingRequest; }, {flush:'sync'});
onUnmounted(() => { ++alignmentVersion; ++listingRequest; });
function alignmentError(err) {
  const text = err?.message || 'The subtitle operation could not be verified. Check the current file.';
  subStatusBanner.value = { ok: false, warn: true, text };

}
async function runSubAutoAlign(dryRun = true, explicitShift = null) {
  if (!film.value?.filePath || !selectedAlignSub.value || alignBusy.value || subBusy.value || whisperBusy.value) return;
  const version = ++alignmentVersion;
  const payload = { path: film.value.filePath, subPath: selectedAlignSub.value, referenceIndex:reference.value };
  if(explicitShift==='dialogue'){
    if(anchors.value.flat().some(v=>typeof v!=='number'||v<0))return alignmentError(new Error(tx('Enter all six times.','Alle sechs Zeiten eingeben.','Altı zamanı da girin.')));
    payload.anchors=anchors.value.map(pair=>pair.map(Number));
  }
  const current = () => version === alignmentVersion && payload.path === film.value?.filePath && payload.subPath === selectedAlignSub.value;
  alignBusy.value = true;
  clearSubtitleResult();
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
      if (!await askConfirm({ title: tx('Save the reviewed subtitle timing?','Geprüfte Zeiten speichern?','Kontrol edilen zamanlama kaydedilsin mi?'),
        message: r.message+' '+tx('UCC keeps the original.','UCC bewahrt das Original auf.','UCC orijinali saklar.'),
        confirmText: tx('Save timing','Zeiten speichern','Zamanlamayı kaydet'), cancelText:tx('Keep current timing','Bisheriges Timing behalten','Şimdiki zamanlamayı koru') }) || !current()) return;
      r = await api('/api/wave4/cinema/auto-align-sub', { ...payload, dryRun: false, reviewId: r.reviewId });
      if (!current()) return;
    }
    if (!dryRun && r?.ok) manualShiftMs.value = 0;
    if(r?.method && !r.message?.includes(r.method))r.message+=' '+r.method;

    subStatusBanner.value = { ok: !!r?.ok, warn: false, text: r?.message || 'Subtitle alignment complete.' };

    await loadSubAndDubState(film.value);
  } catch (error) {
    if (current()) alignmentError(error);
  } finally { if (current()) alignBusy.value = false; }
}

async function restoreContent() {
  const subPath=selectedAlignSub.value;
  if(!selectedFile.value?.hasContentBackup || !await askConfirm({title:tx('Restore previous subtitle?','Vorherige Untertitel wiederherstellen?','Önceki altyazı geri yüklensin mi?'),message:subPath}))return;
  if(!current() || selectedAlignSub.value!==subPath)return;
  alignBusy.value=true;
  clearSubtitleResult();
  try {
    const r=await api('/api/cinema/restore-subtitle',{path:film.value.filePath,subPath});
    subStatusBanner.value={ok:r.ok,text:r.message};
    await loadSubAndDubState(film.value);
  } catch(e){alignmentError(e);}
  finally{alignBusy.value=false;}
}
async function rollbackAlignedSub() {
  if (!alignSubFiles.value.some(f => f.filePath === selectedAlignSub.value && f.hasAlignBackup)) return;
  if (!selectedAlignSub.value || alignBusy.value || subBusy.value || whisperBusy.value) return;
  const version = ++alignmentVersion;
  const subPath = selectedAlignSub.value;
  const current = () => version === alignmentVersion && subPath === selectedAlignSub.value;
  alignBusy.value = true;
  clearSubtitleResult();
  try {
    if (!await askConfirm({ title: tx('Restore the original subtitle?','Original wiederherstellen?','Orijinal altyazı geri yüklensin mi?'), message: subPath,
      confirmText: tx('Restore','Wiederherstellen','Geri yükle') }) || !current()) return;
    const r = await api('/api/wave4/cinema/rollback-sub-align', { subPath });
    if (!current()) return;
    if (r?.ok) manualShiftMs.value = 0;
    subStatusBanner.value = { ok: !!r?.ok, warn: false, text: r?.message || 'Restored original subtitle.' };

    await loadSubAndDubState(film.value);
  } catch (error) {
    if (current()) alignmentError(error);
  } finally { if (current()) alignBusy.value = false; }
}

async function healSelectedSrt() {
  if(!selectedFile.value || !await askConfirm({title:tx('Check and repair this subtitle?','Diese Untertitel prüfen und reparieren?','Bu altyazı kontrol edilip onarılsın mı?'),message:selectedAlignSub.value}))return;
  if (!current() || !film.value?.filePath || alignBusy.value || subBusy.value || whisperBusy.value) return;
  alignBusy.value = true;
  clearSubtitleResult();
  try {

    const r = await api('/api/cinema/subtitles/heal', {
      videoPath: film.value.filePath,
      srtPath: selectedAlignSub.value || '',
      lang: selectedFile.value?.language || subLang.value,
      healAll: false,
      domain: 'films'
    });
    const warn = r?.timingReviewCount > 0;
    subStatusBanner.value = { ok: !!r?.ok && !warn, warn, text: r?.message || 'Subtitle auto-heal finished.' };

    await loadSubAndDubState(film.value);
    loadFilms(true, false);
  } catch(e) {alignmentError(e);} finally {
    alignBusy.value = false;
  }
}

async function translateSelectedSrt(targetLang) {
  const path=selectedAlignSub.value;
  if(!await askConfirm({title:tx('Send subtitle text for translation?','Untertitel zur Übersetzung senden?','Altyazı çeviri için gönderilsin mi?'),message:path+' → '+targetLang.toUpperCase()}))return;
  if(!current() || path!==selectedAlignSub.value)return;
  if (!selectedAlignSub.value || alignBusy.value || subBusy.value || whisperBusy.value) return;
  alignBusy.value = true;
  clearSubtitleResult();
  try {

    const r = await api('/api/wave5/locales/translate', {
      targetLang,
      srtPath: selectedAlignSub.value,
      mediaPath: film.value?.filePath || ''
    });
    subStatusBanner.value = { ok: !!r?.ok, warn: false, text: r?.message || `Translated subtitle to ${targetLang.toUpperCase()}.` };

    if (r?.ok) await loadSubAndDubState(film.value);
  } catch(e){alignmentError(e);} finally {
    alignBusy.value = false;
  }
}

async function patchSub() {
  if (!film.value || alignBusy.value || subBusy.value || whisperBusy.value) return;
  const target = film.value;
  subBusy.value = true;
  clearSubtitleResult();
  try {

    const r = await api('/api/cinema/subpatch', {
      path: film.value.filePath,
      lang: subLang.value,
      imdbId: film.value.imdbId || ''
    });
    if (!current() || film.value?.id !== target.id || film.value?.filePath !== target.filePath) return;
    evidence.value=r;
    if (r.ok && !r.openedSearch) {
      liveSubLangs.value = r.externalSubLangs || liveSubLangs.value;
      syncFilmSubDubToStore(film.value.id, liveSubLangs.value, liveDubFiles.value.map(d => String(d.lang || '').toUpperCase()));
      const verified = r.synced === true || r.timingEvidence === 'embedded-timestamps';
      subStatusBanner.value = { ok: verified, warn: !verified, text: r.message };

      await loadSubAndDubState(target,r.savedPath);
      loadFilms(true, false);
    } else if (r.openedSearch) {
      subStatusBanner.value = {
        ok: false,
        warn: true,
        text: r.message
      };

    } else {
      subStatusBanner.value = { ok: false, warn: false, text: r.message || 'Subtitle search failed.' };

    }
  } catch (err) {
    if (!current() || film.value?.id !== target.id || film.value?.filePath !== target.filePath) return;
    subStatusBanner.value = { ok: false, warn: false, text: err?.message || 'Subtitle search failed.' };

  } finally {
    subBusy.value = false;
  }
}

async function onSubFilePicked(ev) {
  const file=ev?.target?.files?.[0] || archive.value?.file;
  if(ev?.target){ev.target.value='';archive.value=null;archiveEntry.value=null;}
  if(!file || !current() || busy.value)return;
  const target=film.value;
  const qs=new URLSearchParams({path:target.filePath,lang:subLang.value,fileName:file.name});
  if(archiveEntry.value!=null)qs.set('entry',String(archiveEntry.value));
  subBusy.value=true;
  try {
    const source=archive.value?.choices.find(c=>c.index===archiveEntry.value)?.name || file.name;
    if(!await askConfirm({title:tx('Check language and edition','Sprache und Fassung prüfen','Dil ve sürümü kontrol et'),
      message:[target.title,source,'→ '+subLang.value.toUpperCase()+' · SRT'].join('\n')}) || !current())return;
    async function send(){
      const resp=await fetch('/api/cinema/import-subtitle?'+qs,{method:'POST',
        headers:{'X-UCC-Token':TOKEN,'Content-Type':'application/octet-stream'},body:file});
      return resp.json();
    }
    clearSubtitleResult();
    let r=await send();
    if(!current())return;
    if(r.choices) {archive.value={file,choices:r.choices};return;}
    if(r.confirmReplace){
      if(!await askConfirm({title:tx('Back up and replace?','Sichern und ersetzen?','Yedekle ve değiştir?'),
        message:[r.source,r.outPath,r.message].join('\n'),danger:true}) || !current())return;
      qs.set('replace','true');
      r=await send();
    }
    if(!current())return;
    evidence.value=r.ok?r:null;
    subStatusBanner.value={ok:!!r.ok,warn:!!r.ok,text:r.message};
    if(r.ok){
      archive.value=null;
      archiveEntry.value=null;
      await loadSubAndDubState(target,r.savedPath);
      loadFilms(true,false);
    }
  } catch(e){alignmentError(e);}
  finally{subBusy.value=false;}
}

const dubSource = ref(null);
const dubTrack = ref(null);

async function onDubFilePicked(ev, selection = null) {
  const file = selection?.file || ev?.target?.files?.[0];
  if (ev?.target) ev.target.value = '';
  if (!file || !film.value || dubBusy.value) return;
  const target = film.value;
  dubSource.value = null;
  dubBusy.value = true;
  dubUploadPct.value = 0;
  subStatusBanner.value = null;
  try {

    const qs = new URLSearchParams({
      path: film.value.filePath,
      lang: dubLang.value,
      fileName: file.name
    });
    if (selection) qs.set('audioIndex', String(dubTrack.value));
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
    if (!current() || film.value?.id !== target.id) return;
    if (r?.choose) {
      dubSource.value = { file, tracks: r.tracks };
      dubTrack.value = null;
      return;
    }
    if (r?.ok) {
      liveDubFiles.value = r.dubFiles || [];
      syncFilmSubDubToStore(film.value.id, liveSubLangs.value, r.externalDubLangs || []);
      subStatusBanner.value = { ok: true, warn: false, text: r.message };

      loadFilms(true, false);
    } else {
      const errMsg = r?.message || 'Could not attach dubbing audio.';
      subStatusBanner.value = { ok: false, warn: false, text: errMsg };

    }
  } catch (err) {
    const errMsg = err?.message || 'Dubbing audio upload failed.';
    subStatusBanner.value = { ok: false, warn: false, text: errMsg };

  } finally {
    dubBusy.value = false;
    dubUploadPct.value = 0;
  }
}

async function autoSyncDubAudioDelay(dubItem = null) {
  const targetDub = dubItem;
  if (!film.value?.filePath || !targetDub?.filePath || dubAlignBusy.value) return;
  dubAlignBusy.value = targetDub.filePath;
  try {
    const r = await api('/api/wave4/cinema/align-dub', {
      path: film.value.filePath,
      dubPath: targetDub.filePath,
      lang: targetDub.lang || dubLang.value
    });
    subStatusBanner.value = { ok: !!r?.ok, warn: false, text: r?.message || 'Auto-synced dubbing audio delay.' };

    if (r?.ok) await loadSubAndDubState(film.value);
  } catch (err) {
    const errMsg = err?.message || 'Dubbing audio auto-sync failed.';
    subStatusBanner.value = { ok: false, warn: false, text: errMsg };

  } finally {
    dubAlignBusy.value = '';
  }
}

async function mergeDubIntoMkv(dubItem) {
  if (!film.value || !dubItem) return;
  dubMuxBusy.value = dubItem.filePath;
  try {
    const target = film.value;
    const payload = { path: target.filePath, dubPath: dubItem.filePath, lang: dubItem.lang };
    const plan = await api('/api/cinema/mux-dub-audio', payload);
    if (!current() || film.value?.id !== target.id) return;
    if (!plan?.preview) return alignmentError(new Error(plan?.message || 'Cannot prepare a copy.'));
    if (!await askConfirm({ title: tx('Create a separate MKV?', 'Separate MKV erstellen?', 'Ayrı bir MKV oluşturulsun mu?'),
      message: [plan.source, '+ ' + plan.dub, '→ ' + plan.output, tx('Both originals will be kept.', 'Beide Originale bleiben erhalten.', 'İki orijinal dosya da korunur.')].join('\n') })) return;
    if (!current() || film.value?.id !== target.id) return;
    const r = await api('/api/cinema/mux-dub-audio', { ...payload, confirmed: true });
    subStatusBanner.value={ok:r.ok,warn:r.warning,text:r.message};

    if (r.ok) await loadFilms(true, false);
  } catch(e){alignmentError(e);} finally {
    dubMuxBusy.value = '';
  }
}

async function removeDubFile(dubItem) {
  if (!film.value || !dubItem) return;
  if (!await askConfirm({title:tx('Recycle this dub?', 'Tonspur entfernen?', 'Dublaj kaldırılsın mı?'), message:dubItem.filePath, danger:true})) return;
  if(!current())return;
  const r = await api('/api/cinema/remove-dub-audio', {
    path: film.value.filePath,
    dubPath: dubItem.filePath
  });
  notify(r?.message || 'Removed dubbing file.', !r?.ok);
  if (r?.ok && current()) {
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

async function confirmDeleteFilm() {
  if (!await canLeave() || !current()) return;
  deleteBusy.value = true;
  try {
    const target = film.value;
    const delId = target.id;
    const r = await reviewFilmRemoval([target], deleteMode.value);
    if (r.cancelled || store.filmDossierId !== delId) return;
    notify(r.message, !r.ok);
    if (r?.ok) {

      store.filmDossierId = null;

    }
  } catch (err) {
    notify(err?.message || 'Could not delete film.', true);
  } finally {
    deleteBusy.value = false;
  }
}

async function inspectStreams() {
  if(!current() || probeBusy.value)return;
  probeBusy.value=true;
  probeError.value='';
  try {
    const r=await api('/api/cinema/inspect',{path:film.value.filePath});
    if(!current())return;
    if(!r.ok)throw new Error(r.message);
    probeData.value=r;
    reference.value=null;
    audioIndex.value=r.audioStreams?.length===1?r.audioStreams[0].index:null;
  } catch(e){probeError.value=e.message || 'Track inspection failed';probeData.value=null;audioIndex.value=null;}
  finally{probeBusy.value=false;}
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
    if (!current())return;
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
  <div class="modal-backdrop" @click.self="requestClose">
    <div ref="dialog" class="modal-box film-panel" role="dialog" aria-modal="true" aria-labelledby="film-title" @keydown.tab="trapFocus">
      <header class="line">
        <h2 id="film-title" data-no-i18n>{{ film?.title || tx('Unavailable','Nicht verfügbar','Kullanılamıyor') }} <small>{{ film?.year }}</small></h2>
        <button v-if="film" class="primary" :disabled="busy" @click="playFilm()">
          <BreezeIcon name="play" :size="16" /> {{ revResumeAt ? tx('Resume','Fortsetzen','Devam et')+' · '+revResumeAt : tx('Play','Starten','Oynat') }}
        </button>
        <button data-film-close :aria-label="tx('Close','Schließen','Kapat')" @click="requestClose"><BreezeIcon name="x" :size="20"/></button>
      </header>
      <template v-if="film">
        <nav class="line" :aria-label="tx('Film details','Filmdetails','Film ayrıntıları')">
          <button :disabled="busy" v-for="[key,caption] in tabs" :key="key" :aria-pressed="section===key" @click="section=key">{{ caption }}</button>
        </nav>
        <div ref="activePage" class="film-body">
          <section v-if="section==='info'">
            <div class="hero">
              <img v-if="!brokenImgs.poster" :src="filmPosterUrl(film)" alt="" @error="brokenImgs.poster=true">
              <div>
                <div class="line">
                  <button v-if="film.imdbUrl" @click="openExternalUrl(film.imdbUrl)">IMDb</button>
                  <span v-if="film.imdbRating>0">★ {{ film.imdbRating }} · {{ (film.imdbVotes||0).toLocaleString() }}</span>
                  <MetacriticBadge :score="film.metacriticScore" :reviews="film.metacriticReviews" :url="film.metacriticUrl" />
                  <button v-if="!film.metacriticScore && film.imdbId" @click="refreshItemMetacritic('film',film.id,film.title,film.imdbId)">Metacritic</button>
                  <span>{{ [...(film.genres||[]),film.runtimeMin>0 && film.runtimeMin+' min',film.certificate,film.fsk && 'FSK '+film.fsk,...(film.editions||[])].filter(Boolean).join(' · ') }}</span>
                </div>
                <p data-no-i18n>{{ film.plot || film.filePath }}</p>
                <div class="line">
                  <span v-if="film.matchPct!=null" :title="(film.matchReasons||[]).join(' · ')">{{ film.matchPct }}% {{ tx('match','Treffer','uyum') }}</span>
                  <button v-for="[key,name] in [['love',tx('Love','Favorit','Favori')],['like',tx('Like','Gefällt mir','Beğendim')],['dislike',tx('Dislike','Gefällt mir nicht','Beğenmedim')]]" :key="key" :aria-pressed="film.userRating===key" @click="setItemProgress('film',film.id,null,key,film.genres||[])">{{ name }}</button>
                  <button @click="openCollectionPicker('film',{itemId:film.id,title:film.title,subtitle:String(film.year||'Film'),coverUrl:filmPosterUrl(film),source:'film'})">+ {{ tx('Collection','Sammlung','Koleksiyon') }}</button>
                  <span>{{ getItemLabels('film',film.id).join(' · ') }}</span>
                </div>
              </div>
            </div>
            <fieldset :disabled="busy">
              <legend>{{ tx('Viewing diary','Filmtagebuch','İzleme günlüğü') }}</legend>
              <div class="line">
                <button v-for="[key,name] in states" :key="key" :aria-pressed="revStatus===key" @click="changeStatus(key)">{{ name }}</button>
                <small v-if="film.lastWatched && revStatus!=='unstarted'">{{ tx('Last watched','Zuletzt gesehen','Son izleme') }} · {{ film.lastWatched }}</small>
              </div>
              <div class="columns">
                <label v-if="revStatus==='in_progress'">{{ tx('Resume at','Fortsetzen bei','Devam zamanı') }}
                  <input v-model="revResumeAt" placeholder="HH:MM:SS" maxlength="8">
                </label>
                <label>{{ householdProf.primaryUserName }} · {{ tx('Rating','Wertung','Puan') }}
                  <select v-model="revHusband"><option :value="0">{{ noScore }}</option><option v-for="n in 10" :key="n" :value="n">{{ n }}/10</option></select>
                </label>
                <label v-if="!isSoloMode">{{ householdProf.partnerUserName }} · {{ tx('Rating','Wertung','Puan') }}
                  <select v-model="revWife"><option :value="0">{{ noScore }}</option><option v-for="n in 10" :key="n" :value="n">{{ n }}/10</option></select>
                </label>
                <span v-if="!isSoloMode && revWife && revHusband">Ø {{ liveCoupleAvg }}/10</span>
              </div>
              <label>{{ tx('Notes','Notizen','Notlar') }}<textarea v-model="revNotes" rows="3" /></label>
            </fieldset>
            <div class="line">
              <h3>{{ tx('Director & cast','Regie und Besetzung','Yönetmen ve oyuncular') }}</h3>
              <button :disabled="castLoading" @click="loadCast(film,true)">{{ castLoading ? working : tx('Refresh','Aktualisieren','Yenile') }}</button>
            </div>
            <p v-if="castInfo" role="status">{{ castInfo }}</p>
            <div class="people">
              <div v-for="person in people" :key="person.key" class="person">
                <img v-if="person.photoUrl && !brokenImgs[person.key]" :src="person.photoUrl" alt="" loading="lazy" @error="brokenImgs[person.key]=true">
                <span v-else class="avatar">{{ initials(person.name) }}</span>
                <div><b data-no-i18n>{{ person.name }}</b><br><small>{{ person.group==='directors'?tx('Director','Regie','Yönetmen'):person.role || tx('Cast','Besetzung','Oyuncu') }}</small></div>
              </div>
            </div>
            <details><summary>{{ tx('Content guide & metadata','Inhaltshinweise und Filmdaten','İçerik rehberi ve film bilgisi') }}</summary>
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
              <p>{{ (film.matchReasons||[]).join(' · ') }}</p>
            </details>
          </section>
          <section v-if="section==='player'">
            <div class="line">
              <h3>{{ tx('Playback on this PC','Wiedergabe auf diesem PC','Bu bilgisayarda oynat') }}</h3>
              <button :disabled="busy" @click="playFilm('SmartCinema',true)">{{ tx('Start over','Von Anfang an','Baştan oynat') }}</button>
              <button :disabled="busy" @click="leaveFor('profile')">{{ tx('Edit profile','Profil bearbeiten','Profili düzenle') }}</button>
            </div>
            <fieldset :disabled="busy">
              <legend>{{ tx('Track preferences','Sprachwünsche','Dil tercihleri') }} · {{ store.cinemaSettings?.cinemaPlayer || 'Smart Cinema' }}</legend>
              <div class="columns">
                <label>{{ tx('Audio','Ton','Ses') }}
                  <select v-model="filmAudioPref">
                    <option value="">{{ tx('Default','Standard','Varsayılan') }} · {{ (store.cinemaSettings?.preferredAudioLang||'de').toUpperCase() }}</option>
                    <option v-for="l in langs" :key="l.code" :value="l.code">{{ l.label }}</option>
                  </select>
                </label>
                <label>{{ tx('Subtitles','Untertitel','Altyazılar') }}
                  <select v-model="filmSubPref" @change="resetDual">
                    <option value="">{{ tx('Profile / default','Profil / Standard','Profil / varsayılan') }}</option><option value="off">{{ off }}</option>
                    <option v-for="l in langs" :key="l.code" :value="l.code">{{ l.label }}</option>
                  </select>
                </label>
                <label>{{ tx('Second subtitle','Zweiter Untertitel','İkinci altyazı') }} · mpv
                  <select v-model="filmDualSubPref" :disabled="primary==='off' || !supportsDual">
                    <option value="">{{ tx('Default','Standard','Varsayılan') }}</option><option value="off">{{ off }}</option>
                    <option v-for="l in langs" :key="l.code" :value="l.code" :disabled="l.code===primary">{{ l.label }}</option>
                  </select>
                </label>
              </div>
              <p>{{ tx('Play uses unsaved language choices once. Save to remember them for this film. Saved choices take precedence over Experience and global settings.',
                'Starten nutzt neue Sprachwünsche einmalig. Speichern merkt sie für diesen Film. Filmwünsche haben Vorrang vor Profil und Standard.',
                'Yeni dil seçimleri bir kez kullanılır. Bu film için kaydedilen seçimler profil ve genel ayarlardan önce gelir.') }}</p>
              <small>{{ tx('The player chooses available tracks. Only mpv can add downloaded subtitles during playback. Restart VLC or MPC-HC to load new files.',
                'Der Player wählt verfügbare Spuren. Nur mpv kann Untertitel während der Wiedergabe hinzufügen. VLC oder MPC-HC dafür neu starten.',
                'Oynatıcı mevcut parçaları seçer. Yeni altyazıları mpv oynatma sırasında ekleyebilir. VLC veya MPC-HC’yi yeniden başlatın.') }}</small>
            </fieldset>
          </section>
          <section v-if="section==='text'||section==='player'">
            <div class="line">
              <h3>{{ tx('Tracks in this file','Spuren in dieser Datei','Bu dosyadaki parçalar') }}</h3>
              <button :disabled="probeBusy" @click="inspectStreams">{{ probeBusy ? working : tx('Inspect tracks','Spuren prüfen','Parçaları incele') }}</button>
            </div>
            <p v-if="probeError" role="alert">{{ tx('Tracks unknown','Spuren unbekannt','Parçalar bilinmiyor') }} · {{ probeError }}</p>
            <div v-if="probeData">
              <small>{{ [probeData.resolution,probeData.videoCodec,probeData.pixelFormat,probeData.dynamicRange,probeData.bitrateMbps+' Mbps',probeData.durationMin+' min'].join(' · ') }}</small>
              <div class="columns">
                <div v-for="[name,tracks] in [[tx('Audio','Ton','Ses'),probeData.audioStreams],[tx('Embedded text','Eingebettete Untertitel','Gömülü altyazılar'),probeData.embeddedSubtitles]]" :key="name">
                  <b>{{ name }} · {{ tracks?.length||0 }}</b>
                  <div v-for="track in tracks" :key="track.streamIndex" data-no-i18n>#{{ track.streamIndex }} · {{ track.lang }} · {{ track.codec }} {{ track.channels ? track.channels+' ch' : '' }} {{ track.title }} {{ track.commentary?tx('Commentary','Kommentar','Yorum'):'' }} {{ track.partial ? '◐' : '' }} {{ track.isDefault?'★':'' }}</div>
                </div>
              </div>
              <small>★ {{ tx('Default','Standard','Varsayılan') }} · ◐ {{ tx('Partial','Teilspur','Kısmi') }}</small>
              <p v-if="!probeData.activeTracks?.length">{{ tx('Active playback track unconfirmed','Aktive Wiedergabespur unbestätigt','Etkin parça doğrulanmadı') }}</p>
              <div v-else>
                <b>{{ tx('Selected in mpv at inspection','Bei Prüfung in mpv gewählt','Kontrol sırasında mpv seçimi') }}</b>
                <div v-for="t in probeData.activeTracks" :key="t.track" data-no-i18n>{{ t.track }} #{{ t.id }} · {{ t.lang }} {{ t.title }} {{ t.file }} {{ t.visible===false?off:'' }}</div>
              </div>
            </div>
            <p>{{ tx('External subtitle tags','Externe Untertitel nach Dateiname','Harici altyazı etiketleri') }} · {{ liveSubLangs.map(l=>l==='SRT'?tx('Unknown','Unbekannt','Bilinmiyor'):l).join(' · ') || '0' }}</p>
          </section>
          <section v-if="section==='player'">
            <h3>{{ tx('TV connected to this PC','TV am PC','Bilgisayara bağlı TV') }}</h3>
            <p>{{ tx('These scenes use mpv and your assigned Windows outputs. Two outputs mirror all PC audio and may have different delays.',
             'Diese Modi nutzen mpv und die gewählten Windows-Ausgänge. Zwei Ausgänge spiegeln den gesamten PC-Ton, eventuell zeitversetzt.',
             'Bu modlar mpv ve seçili Windows çıkışlarını kullanır. İki çıkış tüm bilgisayar sesini farklı gecikmelerle yansıtabilir.') }}</p>
            <div class="line">
              <button :disabled="busy" @click="playFilm('TvSpeakersCinema')">{{ tx('TV speakers','TV-Lautsprecher','TV hoparlörleri') }}</button>
              <button :disabled="busy" @click="playFilm('TvPlusSpeakersCinema')">{{ tx('TV + room speakers','TV + Raumlautsprecher','TV + oda hoparlörleri') }}</button>
              <button :disabled="busy" @click="playFilm('CoupleCouchTv')">{{ tx('Two headsets','Zwei Kopfhörer','İki kulaklık') }}</button>
            </div>
            <h3>{{ tx('Other devices','Andere Geräte','Diğer cihazlar') }}</h3>
            <p>{{ tx('The receiver or party player chooses its own tracks. Local overrides are not transferred.',
             'Empfänger oder Gruppenplayer wählen ihre Spuren selbst. Lokale Einstellungen werden nicht übertragen.',
             'Alıcı veya grup oynatıcısı kendi parçalarını seçer. Yerel tercihler aktarılmaz.') }}</p>
            <div class="line">
              <button @click="castMediaToSmartTv(film.filePath,film.title,'video')">{{ tx('Stream to TV over Wi-Fi','Über WLAN an TV senden','Wi-Fi ile TV’ye yayınla') }}</button>
              <button @click="leaveFor('party')">{{ tx('Watch together','Zusammen schauen','Birlikte izle') }}</button>
            </div>
          </section>
          <section v-if="section==='text'">
            <fieldset :disabled="busy">
              <legend>{{ tx('Find or import subtitles','Untertitel suchen oder importieren','Altyazı bul veya içe aktar') }}</legend>
              <div class="line">
                <label>{{ tx('File language','Dateisprache','Dosya dili') }}
                  <select v-model="subLang"><option v-for="l in langs" :key="l.code" :value="l.code">{{ l.label }}</option></select>
                </label>
                <button @click="patchSub">{{ tx('Search online','Online suchen','Çevrimiçi ara') }}</button>
                <button @click="subFileInput.click()">{{ tx('Import file','Datei importieren','Dosya al') }}</button>
                <input hidden ref="subFileInput" type="file" accept=".srt,.zip,.ass,.ssa,.vtt,.sub" @change="onSubFilePicked">
              </div>
              <small>SRT · ASS · SSA · VTT · MicroDVD SUB · ZIP → SRT · {{ tx('SRT conversion may lose styling and placement. Check the language, cut and timing.','Bei der SRT-Konvertierung können Formatierung und Position verloren gehen. Sprache, Fassung und Timing prüfen.','SRT dönüşümünde biçim ve konum kaybolabilir. Dili, sürümü ve zamanlamayı kontrol edin.') }}</small>
              <div v-if="archive" class="line">
                <label>ZIP<select v-model="archiveEntry"><option disabled :value="null">{{ tx('Choose file','Datei wählen','Dosya seç') }}</option><option v-for="item in archive.choices" :key="item.index" :value="item.index">{{ item.name }} · {{ item.length }} B</option></select></label>
                <button :disabled="archiveEntry==null" @click="onSubFilePicked()">{{ tx('Import selected','Auswahl importieren','Seçileni al') }}</button>
                <button @click="archive=null">{{ tx('Cancel','Abbrechen','İptal') }}</button>
              </div>
            </fieldset>
            <div v-if="evidenceRows.length" class="columns" role="status">
              <div v-for="[key,value] in evidenceRows" :key="key"><b>{{ key }}</b><br><span data-no-i18n>{{ value }}</span></div>
            </div>
            <fieldset v-if="alignSubFiles.length" :disabled="busy">
              <legend>{{ tx('Review timing','Timing prüfen','Zamanlamayı kontrol et') }}</legend>
              <label>{{ tx('Subtitle file to edit','Zu bearbeitende Datei','Düzenlenecek dosya') }}
                <select v-model="selectedAlignSub" @change="clearSubtitleResult">
                  <option disabled value="">{{ tx('Choose file','Datei wählen','Dosya seç') }}</option>
                  <option v-for="file in alignSubFiles" :key="file.filePath" :value="file.filePath">{{ file.fileName }}</option>
                </select>
              </label>
              <template v-if="selectedFile">
                <p>{{ tx('Checks cue times against a full embedded track. Audio is not analyzed. Sparse cues, scene cuts or offsets over 120 seconds can prevent alignment.',
                  'Vergleicht Zeitmarken mit einer vollständigen eingebetteten Spur. Kein Tonabgleich. Wenige Dialoge, Schnitte oder über 120 Sekunden Versatz können den Abgleich verhindern.',
                  'Zamanları tam gömülü altyazıyla karşılaştırır. Ses incelenmez. Az diyalog, farklı kurgu veya 120 saniyeyi aşan farklar eşleşmeyi engelleyebilir.') }}</p>
                <div class="line">
                  <label>{{ tx('Reference','Referenzspur','Referans') }}
                    <select v-model="reference">
                      <option :value="null">{{ tx('Automatic','Automatisch','Otomatik') }}</option>
                      <option v-for="t in probeData?.embeddedSubtitles" :key="t.streamIndex" :value="t.streamIndex" :disabled="t.partial">#{{ t.streamIndex }} · {{ t.lang }} · {{ t.codec }} {{ t.title }}</option>
                    </select>
                  </label>
                  <button @click="runSubAutoAlign(true)">{{ tx('Preview','Vorschau','Önizle') }}</button>
                  <button @click="runSubAutoAlign(false)">{{ tx('Review & apply','Prüfen und anwenden','İncele ve uygula') }}</button>
                </div>
                <details>
                  <summary>{{ tx('Manual timing','Manueller Abgleich','Elle zamanlama') }}</summary>
                  <div class="line">
                    <label>{{ tx('Offset in ms (+ later)','Versatz in ms (+ später)','Fark, ms (+ sonra)') }}<input type="number" step="1" min="-120000" max="120000" v-model.number="manualShiftMs"></label>
                    <button @click="manualShiftMs-=500">−500 ms</button><button @click="manualShiftMs+=500">+500 ms</button>
                    <button :disabled="!manualShiftMs" @click="runSubAutoAlign(false,manualShiftMs)">{{ tx('Review offset','Versatz prüfen','Farkı incele') }}</button>
                  </div>
                  <p>{{ tx('For drifting subtitles, enter matching start times in seconds near the beginning, middle and end.',
                    'Bei Drift die Startzeiten derselben Dialoge am Anfang, in der Mitte und am Ende in Sekunden eingeben.',
                    'Zaman kayması için başta, ortada ve sonda aynı konuşmaların başlangıcını saniye olarak girin.') }}</p>
                  <div v-for="(pair,i) in anchors" :key="i" class="columns">
                    <label>{{ i+1 }} · {{ tx('Subtitle','Untertitel','Altyazı') }} (s)<input type="number" min="0" step="0.001" v-model.number="pair[0]"></label>
                    <label>{{ i+1 }} · {{ tx('Speech','Sprache','Konuşma') }} (s)<input type="number" min="0" step="0.001" v-model.number="pair[1]"></label>
                  </div>
                  <button @click="runSubAutoAlign(false,'dialogue')">{{ tx('Check three points','Drei Punkte prüfen','Üç noktayı incele') }}</button>
                </details>
                <div class="line">
                  <button @click="healSelectedSrt">{{ tx('Check & repair','Prüfen und reparieren','Kontrol et ve onar') }}</button>
                  <button @click="translateSelectedSrt(subLang)">{{ tx('Translate online','Online übersetzen','Çevrimiçi çevir') }} → {{ subLang.toUpperCase() }}</button>
                  <button v-if="selectedFile.hasAlignBackup" @click="rollbackAlignedSub">{{ tx('Undo timing changes','Timing zurücksetzen','Zamanlamayı geri al') }}</button>
                  <button v-if="selectedFile.hasContentBackup" @click="restoreContent">{{ tx('Restore previous file','Vorherige Datei wiederherstellen','Önceki dosyayı geri yükle') }}</button>
                </div>
              </template>
            </fieldset>
            <details>
              <summary>{{ tx('Transcribe audio with Whisper','Ton mit Whisper transkribieren','Whisper ile sesi yazıya dök') }}</summary>
              <p>{{ tx('Creates subtitles in the spoken language. Existing files are kept.','Erstellt Untertitel in der gesprochenen Sprache. Bestehende Dateien bleiben erhalten.','Konuşma dilinde altyazı oluşturur. Mevcut dosyalar korunur.') }}</p>
              <fieldset :disabled="busy">
                <div class="columns">
                  <label>{{ tx('Source audio','Quelltonspur','Kaynak ses') }}<select v-model="audioIndex">
                    <option disabled :value="null">{{ tx('Select track','Tonspur wählen','Parça seç') }}</option>
                    <option v-for="a in probeData?.audioStreams" :key="a.index" :value="a.index">#{{ a.streamIndex }} · {{ a.lang }} {{ a.title }} · {{ a.codec }} {{ a.channels }}ch</option>
                  </select></label>
                  <label>{{ tx('Spoken language','Gesprochene Sprache','Konuşma dili') }}<select v-model="spoken">
                    <option value="auto">{{ tx('Detect','Erkennen','Algıla') }}</option>
                    <option v-for="l in langs" :key="l.code" :value="l.code">{{ l.label }}</option>
                  </select></label>
                </div>
                <div class="line">
                  <button :disabled="audioIndex==null" @click="generateWhisper(false)">{{ tx('Transcribe locally','Lokal transkribieren','Cihazda işle') }}</button>
                  <button :disabled="audioIndex==null" @click="generateWhisper(true)">{{ tx('Use configured cloud service','Cloud-Dienst verwenden','Bulut hizmetini kullan') }}</button>
                </div>
              </fieldset>
            </details>
          </section>
          <section v-if="section==='audio'">
            <fieldset :disabled="busy">
              <legend>{{ tx('Attach another audio track','Weitere Tonspur hinzufügen','Başka ses parçası ekle') }}</legend>
              <div class="line">
                <label>{{ tx('Dub language','Sprache der Tonspur','Dublaj dili') }}<select v-model="dubLang" @change="dubSource=null;dubSearchResults=null">
                  <option v-for="l in langs" :key="l.code" :value="l.code">{{ l.label }}</option>
                </select></label>
                <input hidden type="file" ref="dubFileInput" accept=".ac3,.eac3,.dts,.aac,.m4a,.mp3,.mka,.mkv,.mp4,.flac,.wav" @change="onDubFilePicked">
                <button @click="dubFileInput.click()">{{ tx('Choose audio or video','Ton oder Video wählen','Ses veya video seç') }}</button>
                <button :disabled="dubSearchLoading" @click="searchDubbedReleases">{{ tx('Find dubbed editions','Synchronfassungen suchen','Dublajlı sürüm ara') }}</button>
              </div>
              <div v-if="dubSource" class="line">
                <label>{{ tx('Source audio','Quelltonspur','Kaynak ses') }}
                  <select v-model="dubTrack"><option :value="null" disabled>{{ tx('Select track','Tonspur wählen','Parça seç') }}</option>
                    <option v-for="a in dubSource.tracks" :key="a.index" :value="a.index">#{{ a.index+1 }} · {{ a.lang }} · {{ a.title }} · {{ a.codec }} {{ a.channels }}ch</option>
                  </select>
                </label>
                <button :disabled="dubTrack==null" @click="onDubFilePicked(null,dubSource)">{{ tx('Attach track','Tonspur hinzufügen','Sesi ekle') }}</button>
              </div>
            </fieldset>
            <p>{{ tx('Check dialogue timing before creating a separate MKV copy with this track as the default. Both originals are kept.',
              'Dialoge vor dem Erstellen der separaten MKV mit neuer Standardtonspur prüfen. Beide Originale bleiben erhalten.',
              'Bu parçanın varsayılan olduğu ayrı MKV kopyasını oluşturmadan önce konuşma zamanlarını kontrol edin. İki orijinal dosya da korunur.') }}</p>
            <fieldset v-for="df in liveDubFiles" :key="df.filePath" :disabled="busy">
              <legend data-no-i18n>{{ df.fileName }}</legend>
              <div class="line">
                <button @click="playFilm('SmartCinema',false,df)">{{ tx('Play','Starten','Oynat') }} · {{ df.lang }}</button>
                <button @click="autoSyncDubAudioDelay(df)">{{ tx('Sync audio','Ton abgleichen','Sesi eşleştir') }}</button>
                <button @click="mergeDubIntoMkv(df)">{{ tx('Create MKV copy','MKV-Kopie erstellen','MKV kopyası oluştur') }}</button>
                <button class="danger" @click="removeDubFile(df)">{{ tx('Remove track','Tonspur entfernen','Parçayı kaldır') }}</button>
              </div>
            </fieldset>
            <div v-if="dubSearchResults">
              <p>{{ dubSearchResults.message }}</p>
              <div v-for="(dr,i) in dubSearchResults.results" :key="i" class="line">
                <span data-no-i18n>{{ dr.title }} · {{ dr.quality }} · {{ dr.sizeGb }} GB · {{ dr.seeds }} · {{ dr.source }}</span>
                <button @click="downloadDubbedRelease(dr)">{{ tx('Download','Herunterladen','İndir') }}</button>
              </div>
            </div>
          </section>
          <section v-if="section==='files'">
            <h3>{{ tx('Local file','Lokale Datei','Yerel dosya') }}</h3>
            <p data-no-i18n>{{ film.filePath }} · {{ film.sizeGb }} GB</p>
            <div class="line">
              <button @click="openFolder">{{ tx('Open folder','Ordner öffnen','Klasörü aç') }}</button>
              <button :disabled="altCutsLoading" @click="checkAlternateCuts">{{ altCutsLoading?working:tx('Research other editions','Andere Fassungen recherchieren','Diğer sürümleri araştır') }}</button>
            </div>
            <div v-if="altCutsData">
              <p>{{ tx('Unverified references. Your edition may differ.','Ungeprüfte Hinweise. Deine Fassung kann abweichen.','Doğrulanmamış bilgi. Sürümünüz farklı olabilir.') }}</p>
              <p>{{ [...(altCutsData.mentionedCuts||[]),...(altCutsData.runtimesMin||[]),...(altCutsData.snippets||[])].join(' · ') }}</p>
              <div class="line"><template v-for="[key,url] in [['Wikipedia',altCutsData.wikiUrl],['IMDb · '+tx('Editions','Fassungen','Sürümler'),altCutsData.links?.imdbAlternateUrl],['Blu-ray',altCutsData.links?.blurayComUrl],['JustWatch',altCutsData.links?.justWatchUrl]]" :key="key">
                <button v-if="url" @click="openExternalUrl(url)">{{ key }}</button>
              </template></div>
            </div>
            <h3>{{ tx('External links','Externe Links','Dış bağlantılar') }}</h3>
            <div class="line">
              <button v-if="film.metacriticUrl" @click="openExternalUrl(film.metacriticUrl)">Metacritic</button>
              <button v-for="cl in customFilmLinks" :key="cl.id" @click="openExternalUrl(cl.resolvedUrl)">{{ cl.label }}</button>
              <button @click="leaveFor('links')">{{ tx('Edit links','Links bearbeiten','Bağlantıları düzenle') }}</button>
            </div>
            <details>
              <summary class="danger">{{ tx('Remove files from disk','Dateien vom Datenträger entfernen','Dosyaları diskten kaldır') }}</summary>
              <fieldset :disabled="busy">
                <label>{{ tx('Files to review','Auswahl prüfen','İncelenecek dosyalar') }}
                  <select v-model="deleteMode">
                    <option value="fileOnly">{{ tx('Video only','Nur Video','Yalnız video') }}</option>
                    <option value="fileAndSidecars">{{ tx('Video and related files','Video und zugehörige Dateien','Video ve ilgili dosyalar') }}</option>
                    <option v-if="film.hasDedicatedFolder" value="folder">{{ tx('Entire folder','Gesamter Ordner','Tüm klasör') }}</option>
                  </select>
                </label>
                <button class="danger" @click="confirmDeleteFilm">{{ tx('Review affected files','Betroffene Dateien prüfen','Etkilenen dosyaları incele') }}</button>
              </fieldset>
            </details>
          </section>
        </div>
        <footer aria-live="polite">
          <div v-if="subStatusBanner && bannerSection===section" :class="{warning:subStatusBanner.warn||!subStatusBanner.ok}">
            <b>{{ subStatusBanner.warn ? tx('Review','Prüfen','İncele') : subStatusBanner.ok ? tx('Result','Ergebnis','Sonuç') : tx('Failed','Fehler','Hata') }}</b>
            <div v-if="uiLang==='en'" data-no-i18n>{{ subStatusBanner.text }}</div>
            <details v-else><summary>{{ tx('Technical details','Technische Details','Teknik ayrıntılar') }}</summary><span data-no-i18n>{{ subStatusBanner.text }}</span></details>
          </div>
          <div v-if="busy || status || dirty" class="line">
            <span>{{ busy?working+(dubBusy?' '+dubUploadPct+'%':''):status }}</span>
            <template v-if="dirty">
              <span>{{ tx('Unsaved changes','Nicht gespeichert','Kaydedilmedi') }}</span>
              <button class="primary" :disabled="busy" @click="saveReview">{{ tx('Save for this film','Für diesen Film speichern','Bu film için kaydet') }}</button>
            </template>
          </div>
        </footer>
      </template>
    </div>
  </div>
</template>

<style scoped>
.modal-box.film-panel {
  --line:color-mix(in srgb,var(--text-main) 22%,transparent);
  --quiet:color-mix(in srgb,var(--text-main) 82%,var(--bg-card));
  display:flex; flex-direction:column; padding:0; width:min(980px,96vw); max-width:96vw;
  height:min(850px,93dvh); max-height:93dvh; overflow:hidden; background:var(--bg-card);
  color:var(--text-main); font-size:15px; line-height:1.55; overflow-wrap:anywhere;
}
.film-panel * {min-width:0;box-sizing:border-box}
.film-body {overflow:auto; overscroll-behavior:contain; padding:4px 24px 24px; flex:1}
header, nav, footer {padding:12px 24px;flex-shrink:0}
header {padding-top:18px}
nav {border-bottom:1px solid var(--line); padding-top:0}
footer {max-height:27%;overflow:auto;background:var(--bg-input)}
footer:empty {display:none}
footer .line>span:first-child {flex:1}
section, fieldset, details, .columns, .line + .line, details > button {margin-top:16px}
h2,h3 {font-size:1.1em;font-weight:650;margin:0;line-height:1.3}
h2 {font-size:1.46em;flex:1}
h3 {margin-right:auto}
h3:not(.line h3) {margin:20px 0 10px}
p {margin:10px 0}
p,small {color:var(--quiet)}
small {font-size:.92em}
.line,.person {display:flex;gap:8px;align-items:center;flex-wrap:wrap}
.people,.columns {display:grid;grid-template-columns:repeat(auto-fit,minmax(min(215px,100%),1fr));gap:14px;align-items:center;margin:14px 0}
.person {flex-wrap:nowrap}
.person img,.avatar {width:46px;height:54px;object-fit:cover;border-radius:8px;flex-shrink:0}
.avatar {display:grid;place-items:center;background:var(--bg-input)}
.hero {display:flex;align-items:flex-start;gap:20px}
.hero>img {width:134px;aspect-ratio:2/3;object-fit:cover;border-radius:8px;flex-shrink:0}
fieldset {border:1px solid var(--line);border-radius:10px;padding:12px 16px 16px}
legend {font-size:1.08em;padding:0 6px;font-weight:650;max-width:100%}
label {display:grid;gap:5px;font-weight:550;max-width:100%}
.line label {flex:1 1 190px}
.line:has(>label) {align-items:end;margin-bottom:12px}
.film-panel :is(button,input,select,textarea) {font:inherit;color:inherit;background:var(--bg-input);
  border:1px solid var(--line);border-radius:7px;min-height:40px;padding:7px 12px;max-width:100%;white-space:normal}
.film-panel button {cursor:pointer;display:inline-flex;align-items:center;justify-content:center;gap:6px;line-height:1.26}
.film-panel :is(input,textarea,select) {width:100%;font-weight:400}
textarea {resize:vertical}
.film-panel nav button {border-color:transparent;background:none}
.film-panel button:hover:enabled,.film-panel button[aria-pressed=true] {border-color:var(--gold);background:color-mix(in srgb,var(--gold) 13%,var(--bg-input))}
.film-panel button[aria-pressed=true] {box-shadow:inset 0 -3px var(--gold);font-weight:650}
.film-panel button.primary {font-weight:700;background:var(--gold);color:#171717;padding-inline:18px}
.film-panel button.primary:hover:enabled {background:color-mix(in srgb,var(--gold) 75%,white)}
.film-panel :is(button,input,select,textarea):disabled {cursor:wait;opacity:.65}
.film-panel :focus-visible {outline:3px solid var(--gold);outline-offset:2px}
.warning, .film-panel .danger {border-inline-start:4px solid #e86c65;padding-inline-start:12px}
details {border-top:1px solid var(--line);padding-top:12px}
summary {cursor:pointer;font-weight:600;padding:8px}
@media (max-width:680px){
  header,nav,footer,.film-body {padding:8px 12px}
  .film-panel nav {gap:3px;flex-wrap:wrap}
  .film-panel nav button {flex:auto;padding:5px 8px;min-height:34px}
  .hero>img {width:76px}
  .hero {gap:12px}
  .modal-box.film-panel {font-size:14px}
  header h2 {flex-basis:100%;font-size:1.2em;max-height:3em;overflow:auto}
  header button:first-of-type {flex:1}
  fieldset {padding:10px}
}
</style>
