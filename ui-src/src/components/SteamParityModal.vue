<script setup>
import { ref, computed, watch, onMounted, onUnmounted } from 'vue';
import {
  store, TOKEN, api, notify, openExternalUrl, gameCoverUrl, loadGames, quickAutoTuneAndLaunch
} from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  embedded: { type: Boolean, default: false },
  defaultTab: { type: String, default: '' },
  allowedTabs: { type: Array, default: () => [] },
  targetGame: { type: Object, default: null }
});

const embeddedTab = ref(props.defaultTab || props.allowedTabs?.[0] || 'recording');
const isTabAllowed = (id) => !props.allowedTabs?.length || props.allowedTabs.includes(id);

const activeTab = computed({
  get: () => props.embedded ? embeddedTab.value : (store.steamParityModal?.tab || 'recording'),
  set: v => {
    if (props.embedded) embeddedTab.value = v;
    else if (store.steamParityModal) store.steamParityModal.tab = v;
  }
});

function close() {
  if (store.steamParityModal) store.steamParityModal.open = false;
}

const installedGames = computed(() =>
  (store.games || []).filter(g => g.isInstalled !== false).sort((a, b) => (a.name || '').localeCompare(b.name || ''))
);

// ================= 1. GAME RECORDING & CLIP TRIMMER =================
const recData = ref(null);
const recBusy = ref(false);
const selectedRec = ref(null);
const videoEl = ref(null);
const markerLabel = ref('');
const trimStart = ref(0);
const trimEnd = ref(15);
const trimTitle = ref('');
let recPollTimer = null;

async function loadRecording() {
  try {
    const r = await api('/api/steam-parity/recording/dashboard');
    if (r?.ok) {
      recData.value = r;
      if (!selectedRec.value && r.recordings?.length) {
        selectRecordingForPlayback(r.recordings[0]);
      } else if (selectedRec.value) {
        const refreshed = (r.recordings || []).find(x => x.id === selectedRec.value.id);
        if (refreshed) selectedRec.value = refreshed;
      }
    }
  } catch {}
}

function selectRecordingForPlayback(item) {
  selectedRec.value = item;
  trimStart.value = 0;
  trimEnd.value = Math.max(1, Math.round((item?.durationSec || 15) * 10) / 10);
  trimTitle.value = `${item?.gameName || 'Clip'}_Highlight`;
}

function recStreamUrl(id) {
  return `/api/steam-parity/recording/stream?id=${encodeURIComponent(id)}&token=${encodeURIComponent(TOKEN)}`;
}

function jumpVideoTo(sec) {
  if (videoEl.value) {
    videoEl.value.currentTime = Math.max(0, Number(sec || 0));
    videoEl.value.play().catch(() => {});
  }
}

async function startOrStopRec() {
  recBusy.value = true;
  try {
    const isRec = !!recData.value?.isRecording;
    const payload = isRec ? {} : { gameName: props.targetGame?.name || undefined };
    const r = await api(isRec ? '/api/steam-parity/recording/stop' : '/api/steam-parity/recording/start', payload);
    notify(r?.message || (isRec ? 'Stopped recording.' : 'Started recording.'), !r?.ok);
    await loadRecording();
    if (!isRec && r?.session) selectedRec.value = null;
    if (isRec && r?.recording) selectRecordingForPlayback(r.recording);
  } finally {
    recBusy.value = false;
  }
}

async function saveRecConfig() {
  if (!recData.value?.config) return;
  const r = await api('/api/steam-parity/recording/config', recData.value.config);
  if (r?.ok) recData.value = r;
  notify(r?.ok !== false ? 'Saved Game Recording settings.' : (r?.message || 'Failed to save Game Recording settings.'), r?.ok === false);
}

async function dropMarkerNow() {
  const r = await api('/api/steam-parity/recording/marker', { kind: 'bookmark', label: markerLabel.value });
  notify(r?.message || 'Dropped marker.', !r?.ok);
  if (r?.ok) { markerLabel.value = ''; await loadRecording(); }
}

async function toggleReplayBuffer() {
  recBusy.value = true;
  try {
    const next = !recData.value?.isReplayActive;
    const r = await api('/api/steam-parity/recording/replay/toggle', { enabled: next });
    notify(r?.message || (next ? 'Instant Replay Buffer active.' : 'Instant Replay Buffer stopped.'), !r?.ok);
    if (r?.dashboard) recData.value = r.dashboard;
    else await loadRecording();
  } finally {
    recBusy.value = false;
  }
}

async function saveReplayNow() {
  recBusy.value = true;
  try {
    const r = await api('/api/steam-parity/recording/replay/save', { label: markerLabel.value || 'Instant Replay Highlight' });
    notify(r?.message || 'Saved Instant Replay clip!', !r?.ok);
    if (r?.dashboard) recData.value = r.dashboard;
    else await loadRecording();
    if (r?.clip) selectRecordingForPlayback(r.clip);
  } finally {
    recBusy.value = false;
  }
}

async function exportClipNow() {
  if (!selectedRec.value) return;
  recBusy.value = true;
  try {
    const r = await api('/api/steam-parity/recording/trim', {
      recordingId: selectedRec.value.id,
      startSec: Number(trimStart.value || 0),
      endSec: Number(trimEnd.value || 10),
      title: trimTitle.value
    });
    notify(r?.message || 'Clip exported.', !r?.ok);
    await loadRecording();
    if (r?.clip) selectRecordingForPlayback(r.clip);
  } finally {
    recBusy.value = false;
  }
}

async function deleteRecItem(id) {
  if (!(await askConfirm('Permanently delete this gameplay recording / replay clip from disk?', 'Delete Gameplay Recording'))) return;
  const r = await api('/api/steam-parity/recording/delete', { id });
  notify(r?.message || 'Deleted recording.', !r?.ok);
  if (selectedRec.value?.id === id) selectedRec.value = null;
  await loadRecording();
}

// ================= 2. IN-GAME NOTES, PINNED OVERLAY & TIMER =================
const notesState = ref(null);
const noteForm = ref({
  id: '',
  gameId: 'global',
  gameName: 'Global Quick Note',
  heading: 'Quest / Boss Checklist',
  content: '[ ] Check boss elemental weakness\n[ ] Grab secret shrine key',
  pinned: true,
  opacityPct: 80,
  x: 36,
  y: 140,
  width: 350,
  height: 230
});
const timerMinutes = ref(25);
const timerLabel = ref('Session / Boss Respawn Timer');

async function loadNotes() {
  const r = await api('/api/steam-parity/notes');
  if (r?.ok) {
    notesState.value = r;
    if (r.timer?.label) timerLabel.value = r.timer.label;
  }
}

function editExistingNote(n) {
  noteForm.value = { ...n };
}

function startBlankNote() {
  const gid = props.targetGame?.id || store.steamParityModal?.prefillGameId || 'global';
  const g = props.targetGame || (store.games || []).find(x => x.id === gid);
  noteForm.value = {
    id: '',
    gameId: g ? g.id : 'global',
    gameName: g ? g.name : 'Global Quick Note',
    heading: g ? `${g.name} Notes` : 'Quick Checklist',
    content: '[ ] Step 1\n[ ] Step 2',
    pinned: true,
    opacityPct: 80,
    x: 36,
    y: 140,
    width: 350,
    height: 230
  };
}

function onNoteGameSelect() {
  if (noteForm.value.gameId === 'global') {
    noteForm.value.gameName = 'Global Quick Note';
  } else {
    const g = (store.games || []).find(x => x.id === noteForm.value.gameId);
    if (g) noteForm.value.gameName = g.name;
  }
}

async function saveNoteNow() {
  const r = await api('/api/steam-parity/notes/save', noteForm.value);
  notify(r?.message || 'Saved note.', !r?.ok);
  if (r?.state) notesState.value = r.state;
  if (r?.note) noteForm.value = { ...r.note };
}

async function quickToggleNotePin(n) {
  const r = await api('/api/steam-parity/notes/save', { ...n, pinned: !n.pinned });
  if (r?.state) notesState.value = r.state;
  notify(r?.message || 'Updated pin state.');
}

async function deleteNoteNow(id) {
  const r = await api('/api/steam-parity/notes/delete', { id });
  if (r?.state) notesState.value = r.state;
  notify(r?.message || 'Deleted note.');
}

async function toggleNoteLine(noteId, idx) {
  const r = await api('/api/steam-parity/notes/checklist', { noteId, lineIndex: idx });
  if (r?.ok) notesState.value = r;
}

async function togglePinnedVis() {
  const r = await api('/api/steam-parity/notes/toggle-visible', {});
  notify(r?.message, !r?.ok);
  await loadNotes();
}

async function togglePinnedLock() {
  const r = await api('/api/steam-parity/notes/toggle-clickthrough', {});
  notify(r?.message, !r?.ok);
  await loadNotes();
}

async function timerCmd(action, presetMin = null) {
  const sec = presetMin ? presetMin * 60 : Math.max(1, Number(timerMinutes.value || 25)) * 60;
  if (presetMin) timerMinutes.value = presetMin;
  // When resuming a paused timer (action==='start' with remainingSec > 0 and no preset clicked), omit durationSec so remaining time is NOT reset!
  const isResumingPaused = action === 'start' && !presetMin && (notesState.value?.timer?.remainingSec || 0) > 0 && !notesState.value?.timer?.running;
  const r = await api('/api/steam-parity/timer', {
    action,
    durationSec: (!isResumingPaused && ['start', 'set', 'reset'].includes(action)) ? sec : undefined,
    label: timerLabel.value
  });
  if (r?.ok) notesState.value = r;
}

// ================= 3. STORAGE MANAGER & CROSS-DRIVE MOVER =================
const storageData = ref(null);
const storageQuery = ref('');
const moveGameId = ref('');
const moveTargetDrive = ref('');
const moveBusy = ref(false);
const movePlan = ref(null);

const filteredStorageGames = computed(() => {
  const list = storageData.value?.games || [];
  const q = storageQuery.value.trim().toLowerCase();
  return q ? list.filter(g => g.name.toLowerCase().includes(q) || g.drive.toLowerCase().includes(q) || g.source.toLowerCase().includes(q)) : list.slice(0, 120);
});

async function loadStorage() {
  const r = await api('/api/steam-parity/storage');
  if (r?.ok) {
    storageData.value = r;
    if (props.targetGame?.id) {
      moveGameId.value = props.targetGame.id;
    } else if (!moveGameId.value && r.games?.length) {
      moveGameId.value = store.steamParityModal?.prefillGameId || r.games[0].id;
    }
    if (!moveTargetDrive.value && r.drives?.length > 1) {
      moveTargetDrive.value = r.drives[1].drive;
    } else if (!moveTargetDrive.value && r.drives?.length) {
      moveTargetDrive.value = r.drives[0].drive;
    }
  }
}

async function runMoveGame(dryRun) {
  if (!moveGameId.value || !moveTargetDrive.value) return;
  moveBusy.value = true;
  try {
    const r = await api('/api/steam-parity/storage/move', {
      gameId: moveGameId.value,
      targetDrive: moveTargetDrive.value,
      dryRun
    });
    if (dryRun) movePlan.value = r;
    notify(r?.message || 'Storage operation completed.', !r?.ok);
    if (!dryRun && r?.ok) {
      movePlan.value = null;
      await Promise.all([loadStorage(), loadGames(true)]);
    }
  } finally {
    moveBusy.value = false;
  }
}

// ================= 4. STEAM INPUT CONTROLLER REMAPPER =================
const inputState = ref(null);
const selectedProfile = ref(null);
const newTplId = ref('classic-rpg');
const newTplGameId = ref('');

async function loadSteamInput() {
  const r = await api('/api/steam-parity/input');
  if (r?.ok) {
    inputState.value = r;
    if (!selectedProfile.value && r.profiles?.length) {
      selectedProfile.value = JSON.parse(JSON.stringify(r.profiles[0]));
    }
  }
}

async function createProfileFromTemplate() {
  const g = (store.games || []).find(x => x.id === newTplGameId.value);
  const exe = g?.exe ? g.exe.split(/[\\/]/).pop().replace(/\.exe$/i, '') : '';
  const r = await api('/api/steam-parity/input/template', {
    label: g ? `${g.name} Controller Remap` : 'Universal Controller Profile',
    templateId: newTplId.value,
    gameId: g?.id || '',
    exeMatch: exe
  });
  if (r?.ok) {
    inputState.value = r;
    if (r.profiles?.length) selectedProfile.value = JSON.parse(JSON.stringify(r.profiles[0]));
    notify('Created controller profile from template.');
  }
}

async function saveCurrentInputProfile() {
  if (!selectedProfile.value) return;
  const r = await api('/api/steam-parity/input/save', selectedProfile.value);
  if (r?.ok) {
    inputState.value = r;
    notify(`Saved controller profile '${selectedProfile.value.gameName}'.`);
  }
}

async function deleteInputProfile(id) {
  const r = await api('/api/steam-parity/input/delete', { id });
  if (r?.ok) {
    inputState.value = r;
    selectedProfile.value = r.profiles?.[0] ? JSON.parse(JSON.stringify(r.profiles[0])) : null;
  }
}

async function toggleInputTestMode() {
  const next = !inputState.value?.globalTestMode;
  const r = await api('/api/steam-parity/input/test-mode', {
    enabled: next,
    profileId: selectedProfile.value?.id || ''
  });
  if (r?.ok) inputState.value = r;
  notify(next ? 'Controller Desktop Test Mode ON — hold LB+RB for Radial Menu!' : 'Controller Desktop Test Mode OFF.');
}

// ================= 5. WORKSHOP, FILE VERIFIER & LAUNCH OPTIONS =================
const wsAppQuery = ref('294100');
const wsTextQuery = ref('');
const wsSort = ref('trend');
const wsBusy = ref(false);
const wsResult = ref(null);

const wsFilterCount = computed(() =>
  (wsTextQuery.value.trim() ? 1 : 0) +
  (wsSort.value !== 'trend' ? 1 : 0) +
  (wsAppQuery.value.trim() && wsAppQuery.value.trim() !== '294100' ? 1 : 0)
);

function clearWorkshopFilters() {
  wsTextQuery.value = '';
  wsSort.value = 'trend';
  wsResult.value = null;
}

function clearStorageFilters() {
  storageQuery.value = '';
}

function clearParityDealsFilters() {
  dealSearch.value = '';
  loadDeals(true);
}

const verifyGameId = ref('');
const verifyBusy = ref(false);
const verifyReport = ref(null);

const launchOptsData = ref(null);
const launchOptsText = ref('');
const syncSteamVdf = ref(true);

async function searchWorkshop() {
  wsBusy.value = true;
  try {
    const q = new URLSearchParams({ app: wsAppQuery.value, q: wsTextQuery.value, sort: wsSort.value });
    const r = await api(`/api/steam-parity/workshop/search?${q.toString()}`);
    wsResult.value = r;
    notify(r?.message || 'Workshop search complete.', !r?.ok);
  } finally {
    wsBusy.value = false;
  }
}

async function installWorkshopMod(item, mode) {
  wsBusy.value = true;
  try {
    const r = await api('/api/steam-parity/workshop/install', {
      appId: item.appId,
      publishedFileId: item.publishedFileId,
      mode
    });
    notify(r?.message || 'Workshop action completed.', !r?.ok);
  } finally {
    wsBusy.value = false;
  }
}

async function loadLaunchOptionsFor(gid) {
  if (!gid) return;
  const r = await api(`/api/steam-parity/launch-options?gameId=${encodeURIComponent(gid)}`);
  if (r?.ok) {
    launchOptsData.value = r;
    launchOptsText.value = r.effectiveArgs || '';
  }
}

async function saveLaunchOptionsNow() {
  if (!verifyGameId.value) return;
  const r = await api('/api/steam-parity/launch-options', {
    gameId: verifyGameId.value,
    launchOptions: launchOptsText.value,
    syncToSteamVdf: syncSteamVdf.value
  });
  notify(r?.message || 'Saved launch options.', !r?.ok);
  await loadLaunchOptionsFor(verifyGameId.value);
}

async function runVerifyIntegrity(triggerStoreValidate, rebuildBaseline = false) {
  if (!verifyGameId.value) return;
  verifyBusy.value = true;
  try {
    const r = await api('/api/steam-parity/integrity/verify', {
      gameId: verifyGameId.value,
      triggerStoreValidate,
      rebuildBaseline
    });
    verifyReport.value = r;
    notify(r?.message || 'Verification finished.', !r?.ok);
  } finally {
    verifyBusy.value = false;
  }
}

// ================= 6. DYNAMIC SMART COLLECTIONS =================
const dynData = ref(null);
const dynForm = ref({
  id: '',
  name: '',
  description: '',
  color: 'cyan',
  installedOnly: true,
  unplayedOnly: false,
  coOpOnly: false,
  favoritesOnly: false,
  hdrReadyOnly: false,
  minRating: 80,
  maxEstHours: 0,
  genresCsv: '',
  titleQuery: '',
  sortBy: 'rating'
});

async function loadDynamicCollections(selId = '') {
  const q = selId ? `?selectedId=${encodeURIComponent(selId)}` : '';
  const r = await api(`/api/steam-parity/dynamic-collections${q}`);
  if (r?.ok) dynData.value = r;
}

async function saveDynamicRule() {
  const genres = dynForm.value.genresCsv.split(',').map(s => s.trim()).filter(Boolean);
  const r = await api('/api/steam-parity/dynamic-collections/save', {
    ...dynForm.value,
    genresAny: genres
  });
  if (r?.ok) {
    dynData.value = r;
    dynForm.value.id = '';
    dynForm.value.name = '';
    notify('Saved Dynamic Smart Collection!');
  } else {
    notify(r?.message || 'Failed saving collection.', true);
  }
}

async function deleteDynamicRule(id) {
  const r = await api('/api/steam-parity/dynamic-collections/delete', { id });
  if (r?.ok) dynData.value = r;
}

// ================= 7. REMOTE PLAY & STREAMING HUB =================
const remoteData = ref(null);
const remoteBusy = ref(false);

async function loadRemotePlay() {
  const r = await api('/api/steam-parity/remote-play');
  if (r?.ok) remoteData.value = r;
}

async function remoteAct(action, extra = {}) {
  remoteBusy.value = true;
  try {
    const r = await api('/api/steam-parity/remote-play/action', { action, ...extra });
    if (r?.status) remoteData.value = r.status;
    notify(r?.message || 'Remote Play updated.', !r?.ok);
  } finally {
    remoteBusy.value = false;
  }
}

// ================= 8. DEALS, VALVE A2S SERVERS & STEAM REPLAY =================
const subEight = ref('replay'); // replay | deals | servers
const replayData = ref(null);
const dealsData = ref(null);
const dealSearch = ref('');
const watchTitle = ref('');
const watchTargetPrice = ref(14.99);
const dealsBusy = ref(false);

const serversData = ref(null);
const customServerHost = ref('');
const customServerNick = ref('');
const singleServerResult = ref(null);
const serverBusy = ref(false);

async function loadReplay() {
  const r = await api('/api/steam-parity/replay');
  if (r?.ok) replayData.value = r;
}

async function loadDeals(refresh = false) {
  dealsBusy.value = true;
  try {
    const q = new URLSearchParams({ q: dealSearch.value, refresh: refresh ? '1' : '0' });
    const r = await api(`/api/steam-parity/deals?${q.toString()}`);
    if (r?.ok) dealsData.value = r;
  } finally {
    dealsBusy.value = false;
  }
}

async function addWatchlistNow(titleOverride = '', appId = '', csId = '') {
  const title = titleOverride || watchTitle.value;
  if (!title.trim()) return;
  dealsBusy.value = true;
  try {
    const r = await api('/api/steam-parity/watchlist/add', {
      title,
      targetPrice: Number(watchTargetPrice.value || 14.99),
      steamAppId: appId,
      cheapSharkGameId: csId
    });
    notify(r?.message || 'Added to Watchlist.', !r?.ok);
    if (r?.ok) {
      watchTitle.value = '';
      if (dealsData.value) dealsData.value.watchlist = r.watchlist;
    }
  } finally {
    dealsBusy.value = false;
  }
}

async function removeWatchItem(id) {
  const r = await api('/api/steam-parity/watchlist/remove', { id });
  if (r?.ok && dealsData.value) dealsData.value.watchlist = r.watchlist;
}

async function loadSavedServers(live = true) {
  serverBusy.value = true;
  try {
    const r = await api(`/api/steam-parity/servers?live=${live ? '1' : '0'}`);
    if (r?.ok) serversData.value = r.servers || [];
  } finally {
    serverBusy.value = false;
  }
}

async function querySingleA2s() {
  if (!customServerHost.value.trim()) return;
  serverBusy.value = true;
  try {
    const r = await api('/api/steam-parity/servers/query', { hostPort: customServerHost.value });
    singleServerResult.value = r;
  } finally {
    serverBusy.value = false;
  }
}

async function saveA2sFavorite(remove = false, hpOverride = '') {
  const hp = hpOverride || customServerHost.value;
  if (!hp.trim()) return;
  serverBusy.value = true;
  try {
    const r = await api('/api/steam-parity/servers/save', {
      hostPort: hp,
      nickname: customServerNick.value || hp,
      remove
    });
    if (r?.ok) serversData.value = r.servers || [];
  } finally {
    serverBusy.value = false;
  }
}

function applyTargetGameBinding(g) {
  if (!g) return;
  verifyGameId.value = g.id;
  moveGameId.value = g.id;
  newTplGameId.value = g.id;
  const appId = g.steamAppId || g.resolvedSteamAppId;
  wsAppQuery.value = appId ? String(appId) : (g.name || '');
}

function hydrateTab(tab) {
  const boundGame = props.targetGame || ((store.steamParityModal?.prefillGameId)
    ? (store.games || []).find(x => x.id === store.steamParityModal.prefillGameId)
    : null);
  if (boundGame) {
    applyTargetGameBinding(boundGame);
  } else if (!verifyGameId.value && installedGames.value.length) {
    verifyGameId.value = installedGames.value[0].id;
  }

  if (tab === 'recording') loadRecording();
  else if (tab === 'notes') { loadNotes(); if (boundGame) startBlankNote(); }
  else if (tab === 'storage') loadStorage();
  else if (tab === 'input') loadSteamInput();
  else if (tab === 'workshop') { loadLaunchOptionsFor(verifyGameId.value); }
  else if (tab === 'collections') loadDynamicCollections();
  else if (tab === 'remote') loadRemotePlay();
  else if (tab === 'replay') { loadReplay(); loadDeals(false); loadSavedServers(false); }
}

watch(() => props.targetGame, g => {
  if (g) {
    applyTargetGameBinding(g);
    if (activeTab.value === 'workshop') loadLaunchOptionsFor(g.id);
    else if (activeTab.value === 'notes') startBlankNote();
  }
}, { immediate: true });

watch(() => props.defaultTab, dt => {
  if (props.embedded && dt) {
    embeddedTab.value = dt;
    hydrateTab(dt);
  }
});

onMounted(() => {
  if (props.embedded) {
    hydrateTab(activeTab.value);
    recPollTimer = setInterval(() => {
      if (activeTab.value === 'recording' && (recData.value?.isRecording || recData.value?.isReplayActive)) loadRecording();
      if (activeTab.value === 'notes' && notesState.value?.timer?.running) loadNotes();
    }, 1500);
  }
});

watch(() => store.steamParityModal?.open, isOpen => {
  if (props.embedded) return;
  if (recPollTimer) { clearInterval(recPollTimer); recPollTimer = null; }
  if (isOpen) {
    hydrateTab(activeTab.value);
    recPollTimer = setInterval(() => {
      if (activeTab.value === 'recording' && (recData.value?.isRecording || recData.value?.isReplayActive)) loadRecording();
      if (activeTab.value === 'notes' && notesState.value?.timer?.running) loadNotes();
    }, 1500);
  }
});

watch(activeTab, t => {
  if (props.embedded || store.steamParityModal?.open) hydrateTab(t);
});

watch(verifyGameId, gid => {
  if (gid && (props.embedded || store.steamParityModal?.open) && activeTab.value === 'workshop') {
    verifyReport.value = null;
    loadLaunchOptionsFor(gid);
  }
});

onUnmounted(() => {
  if (recPollTimer) clearInterval(recPollTimer);
});
</script>

<template>
  <div v-if="embedded || store.steamParityModal?.open" :class="embedded ? '' : 'modal-backdrop'" @click.self="!embedded && close()" :style="embedded ? '' : 'z-index:1160;'">
    <div :class="embedded ? '' : 'modal-box'" :style="embedded ? '' : 'max-width:1180px;width:95vw;max-height:90vh;overflow-y:auto;'">
      <div v-if="!embedded" style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:10px;flex-wrap:wrap;">
        <div>
          <strong style="font-size:16px;color:var(--text-main);">Steam Client &amp; Overlay Parity Studio (Universal Across All {{ store.games.length || 1460 }} Games)</strong>
          <div style="font-size:11.5px;color:var(--text-muted);">
            GPU Game Recording + Timeline Trimmer • Pinned Click-Through Notes &amp; Timer • Storage Drive Mover • Steam Input &amp; Radial Menu • Workshop &amp; File Verifier • Smart Collections • Remote Play • Deals, A2S Servers &amp; Replay
          </div>
        </div>
        <button class="btn btn-sm btn-rose" @click="close"><BreezeIcon name="x" :size="14" /> Close</button>
      </div>

      <!-- Pillar Navigation Strip (hidden when single embedded tab) -->
      <div v-if="!embedded || allowedTabs.length !== 1" class="btn-row" style="margin-bottom:14px;padding-bottom:10px;border-bottom:1px solid var(--border-subtle);flex-wrap:wrap;gap:6px;">
        <button v-if="isTabAllowed('recording')" class="chip" :class="{ active: activeTab === 'recording' }" @click="activeTab = 'recording'">Game Recording &amp; Clips</button>
        <button v-if="isTabAllowed('notes')" class="chip" :class="{ active: activeTab === 'notes' }" @click="activeTab = 'notes'">Pinned Notes &amp; Timer</button>
        <button v-if="isTabAllowed('storage')" class="chip" :class="{ active: activeTab === 'storage' }" @click="activeTab = 'storage'">Storage Drive Mover</button>
        <button v-if="isTabAllowed('input')" class="chip" :class="{ active: activeTab === 'input' }" @click="activeTab = 'input'">Steam Input &amp; Radial</button>
        <button v-if="isTabAllowed('workshop')" class="chip" :class="{ active: activeTab === 'workshop' }" @click="activeTab = 'workshop'">Workshop, Verify &amp; Launch Args</button>
        <button v-if="isTabAllowed('collections')" class="chip" :class="{ active: activeTab === 'collections' }" @click="activeTab = 'collections'">Dynamic Smart Collections</button>
        <button v-if="isTabAllowed('remote')" class="chip" :class="{ active: activeTab === 'remote' }" @click="activeTab = 'remote'">Remote Play &amp; Sunshine</button>
        <button v-if="isTabAllowed('replay')" class="chip" :class="{ active: activeTab === 'replay' }" @click="activeTab = 'replay'">Replay, Deals &amp; Servers</button>
      </div>

      <!-- ================================================================ -->
      <!-- TAB 1: GAME RECORDING, TIMELINE MARKERS & MP4 CLIP TRIMMER       -->
      <!-- ================================================================ -->
      <div v-if="activeTab === 'recording'">
        <div class="card" :class="recData?.isRecording ? 'accent-rose' : (recData?.isReplayActive ? 'accent-purple' : 'accent-teal')" style="margin-bottom:12px;">
          <div class="card-title" style="flex-wrap:wrap;gap:8px;">
            <span>Zero-Copy DXGI GPU Game Recording &amp; Instant Replay Buffer (Ctrl+Alt+R Rec • Ctrl+Alt+B Save Replay / Bookmark)</span>
            <div class="btn-row">
              <span class="badge" :class="recData?.isRecording ? 'badge-rose' : 'badge-emerald'">
                {{ recData?.isRecording ? `REC LIVE (${recData.liveDurationSec}s)` : 'Rec Standby' }}
              </span>
              <span v-if="recData?.isReplayActive" class="badge badge-purple">
                REPLAY RING ({{ recData.replayAvailableSec ?? 0 }}s / {{ recData?.config?.replayBufferSeconds ?? 60 }}s • {{ recData.replayEncoder }})
              </span>
              <span class="badge badge-cyan">{{ recData?.captureBackendUsed || 'ddagrab' }} • {{ recData?.usedStorageGb ?? 0 }} / {{ recData?.config?.maxStorageGb ?? 25 }} GB</span>
              <button class="btn btn-sm" :class="recData?.isReplayActive ? 'btn-amber' : 'btn-purple'" :disabled="recBusy" @click="toggleReplayBuffer">
                {{ recData?.isReplayActive ? 'Stop Replay Buffer' : `Enable ${recData?.config?.replayBufferSeconds ?? 60}s Replay Buffer` }}
              </button>
              <button v-if="recData?.isReplayActive" class="btn btn-sm btn-gold" :disabled="recBusy" @click="saveReplayNow">
                Save Last {{ recData?.config?.replayBufferSeconds ?? 60 }}s Clip (Ctrl+Alt+B)
              </button>
              <button class="btn btn-sm" :class="recData?.isRecording ? 'btn-rose' : 'btn-emerald'" :disabled="recBusy" @click="startOrStopRec">
                {{ recData?.isRecording ? 'Stop & Save MP4' : 'Start Recording Now' }}
              </button>
            </div>
          </div>

          <div v-if="recData?.isRecording || recData?.isReplayActive" style="display:flex;gap:8px;align-items:center;margin-bottom:10px;flex-wrap:wrap;">
            <input class="input" v-model="markerLabel" placeholder="Highlight / Bookmark label (e.g. Boss Phase 2 / Clutch Moment)..." style="flex:1;min-width:220px;" @keyup.enter="recData?.isRecording ? dropMarkerNow() : saveReplayNow()" />
            <button v-if="recData?.isRecording" class="btn btn-sm btn-gold" @click="dropMarkerNow">+ Drop Timeline Marker</button>
            <button v-if="recData?.isReplayActive" class="btn btn-sm btn-gold" :disabled="recBusy" @click="saveReplayNow">Save Instant Replay MP4</button>
          </div>

          <div v-if="recData?.config" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(155px,1fr));gap:8px;align-items:end;">
            <label style="font-size:11.5px;color:var(--text-muted);">
              Capture Backend
              <select class="select" v-model="recData.config.captureBackend" style="width:100%;margin-top:3px;" @change="saveRecConfig">
                <option value="ddagrab">Zero-Copy DXGI ddagrab (VRAM)</option>
                <option value="gdigrab">Classic GDI Primary Screen</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Recording Mode
              <select class="select" v-model="recData.config.mode" style="width:100%;margin-top:3px;" @change="saveRecConfig">
                <option value="manual">On-Demand (Ctrl+Alt+R)</option>
                <option value="background">Auto Background When 3D Game Runs</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              GPU Hardware Codec (HEVC / AV1 / H.264)
              <select class="select" v-model="recData.config.preferredEncoder" style="width:100%;margin-top:3px;" @change="saveRecConfig">
                <option value="auto">Auto GPU HEVC (AMF / NVENC / QSV)</option>
                <option value="hevc_amf">AMD AMF HEVC (4K Recommended)</option>
                <option value="av1_amf">AMD AMF AV1 (RDNA 3+)</option>
                <option value="h264_amf">AMD AMF H.264</option>
                <option value="hevc_nvenc">NVIDIA NVENC HEVC</option>
                <option value="av1_nvenc">NVIDIA NVENC AV1 (RTX 40+)</option>
                <option value="h264_nvenc">NVIDIA NVENC H.264</option>
                <option value="hevc_qsv">Intel QuickSync HEVC (Arc / iGPU)</option>
                <option value="av1_qsv">Intel QuickSync AV1 (Arc)</option>
                <option value="h264_qsv">Intel QuickSync H.264</option>
                <option value="libx264">CPU x264 Ultrafast</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Instant Replay Window
              <select class="select" v-model.number="recData.config.replayBufferSeconds" style="width:100%;margin-top:3px;" @change="saveRecConfig">
                <option :value="30">Last 30 Seconds</option>
                <option :value="60">Last 60 Seconds (Default)</option>
                <option :value="90">Last 90 Seconds</option>
                <option :value="120">Last 120 Seconds</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Framerate
              <select class="select" v-model.number="recData.config.fps" style="width:100%;margin-top:3px;" @change="saveRecConfig">
                <option :value="60">60 FPS</option>
                <option :value="30">30 FPS</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Bitrate (Mbps)
              <input type="number" class="input" min="5" max="100" v-model.number="recData.config.bitrateMbps" style="width:100%;margin-top:3px;" @change="saveRecConfig" />
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Storage Cap (GB)
              <input type="number" class="input" min="2" max="250" v-model.number="recData.config.maxStorageGb" style="width:100%;margin-top:3px;" @change="saveRecConfig" />
            </label>
          </div>
        </div>

        <div class="grid-2">
          <div class="card">
            <div class="card-title"><span>Timeline Player &amp; Lossless MP4 Clip Trimmer</span></div>
            <div v-if="!selectedRec" style="font-size:12px;color:var(--text-muted);padding:16px 0;">
              Click <strong>Start Recording Now</strong> (or press <code>Ctrl+Alt+R</code> in any game) to capture footage with automatic Achievement &amp; Stutter timeline markers.
            </div>
            <template v-else>
              <video
                ref="videoEl"
                :src="recStreamUrl(selectedRec.id)"
                controls
                style="width:100%;max-height:290px;border-radius:8px;background:var(--bg-deep);margin-bottom:8px;"
              ></video>
              <div style="font-size:12px;margin-bottom:8px;">
                <strong>{{ selectedRec.gameName }}</strong> • {{ selectedRec.durationSec }}s • {{ (selectedRec.sizeBytes / 1048576).toFixed(1) }} MB • {{ selectedRec.encoderUsed }}
              </div>
              <div v-if="selectedRec.markers?.length" style="display:flex;flex-wrap:wrap;gap:5px;margin-bottom:10px;">
                <button
                  v-for="m in selectedRec.markers"
                  :key="m.id"
                  class="btn btn-sm"
                  :class="m.kind === 'achievement' ? 'btn-gold' : (m.kind === 'spike' ? 'btn-rose' : 'btn-cyan')"
                  @click="jumpVideoTo(m.offsetSec)"
                >
                  @{{ m.offsetSec }}s: {{ m.label }}
                </button>
              </div>
              <div style="display:grid;grid-template-columns:90px 90px 1fr auto;gap:6px;align-items:end;">
                <label style="font-size:11px;color:var(--text-muted);">Start (s)<input type="number" step="0.5" min="0" class="input" v-model.number="trimStart" style="width:100%;" /></label>
                <label style="font-size:11px;color:var(--text-muted);">End (s)<input type="number" step="0.5" min="0.5" class="input" v-model.number="trimEnd" style="width:100%;" /></label>
                <label style="font-size:11px;color:var(--text-muted);">Clip Name<input class="input" v-model="trimTitle" style="width:100%;" /></label>
                <button class="btn btn-sm btn-emerald" :disabled="recBusy" @click="exportClipNow">Export Clip</button>
              </div>
            </template>
          </div>

          <div class="card">
            <div class="card-title"><span>Saved Recordings &amp; Trimmed Clips ({{ recData?.recordings?.length || 0 }})</span></div>
            <div style="display:flex;flex-direction:column;gap:6px;max-height:390px;overflow-y:auto;">
              <div
                v-for="r in (recData?.recordings || [])"
                :key="r.id"
                style="padding:8px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;justify-content:space-between;align-items:center;gap:8px;"
              >
                <div style="min-width:0;cursor:pointer;flex:1;" @click="selectRecordingForPlayback(r)">
                  <div style="font-weight:700;font-size:12.3px;color:var(--text-main);">
                    <span v-if="r.isClip" class="badge badge-emerald" style="margin-right:5px;">CLIP</span>{{ r.gameName }}
                  </div>
                  <div style="font-size:11px;color:var(--text-muted);">
                    {{ r.startedIso }} • {{ r.durationSec }}s • {{ (r.sizeBytes / 1048576).toFixed(1) }} MB • {{ r.markers?.length || 0 }} markers
                  </div>
                </div>
                <div class="btn-row">
                  <button class="btn btn-sm btn-cyan" @click="selectRecordingForPlayback(r)">Play</button>
                  <button class="btn btn-sm btn-rose" @click="deleteRecItem(r.id)">Delete</button>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- ================================================================ -->
      <!-- TAB 2: IN-GAME NOTES, PINNED CLICK-THROUGH OVERLAY & TIMER       -->
      <!-- ================================================================ -->
      <div v-else-if="activeTab === 'notes'">
        <div class="card accent-teal" style="margin-bottom:12px;">
          <div class="card-title" style="flex-wrap:wrap;gap:8px;">
            <span>Pin-to-Game Translucent Windows &amp; In-Game Countdown Timer</span>
            <div class="btn-row">
              <button class="btn btn-sm" :class="notesState?.pinnedVisible ? 'btn-emerald' : 'btn-amber'" @click="togglePinnedVis">
                {{ notesState?.pinnedVisible ? 'Overlay Visible (Ctrl+Alt+N)' : 'Overlay Hidden (Ctrl+Alt+N)' }}
              </button>
              <button class="btn btn-sm" :class="notesState?.clickThroughLocked ? 'btn-cyan' : 'btn-gold'" @click="togglePinnedLock">
                {{ notesState?.clickThroughLocked ? 'Click-Through LOCKED' : 'Drag Mode UNLOCKED' }}
              </button>
              <button class="btn btn-sm btn-purple" @click="startBlankNote">+ New Game Note</button>
            </div>
          </div>

          <!-- Live Countdown Timer Row -->
          <div style="display:flex;flex-wrap:wrap;gap:8px;align-items:center;padding:8px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);">
            <strong style="font-family:monospace;font-size:17px;color:var(--text-cyan);min-width:80px;">{{ notesState?.timer?.formatted || '25:00' }}</strong>
            <input class="input" v-model="timerLabel" style="max-width:210px;" placeholder="Timer label..." />
            <input type="number" min="1" max="360" class="input" v-model.number="timerMinutes" style="width:74px;" />
            <span style="font-size:11.5px;color:var(--text-muted);">min</span>
            <button class="btn btn-sm btn-emerald" @click="timerCmd('start')">Start</button>
            <button class="btn btn-sm btn-cyan" @click="timerCmd('pause')">Pause</button>
            <button class="btn btn-sm btn-amber" @click="timerCmd('reset')">Reset</button>
            <button class="btn btn-sm btn-cyan" @click="timerCmd('start', 15)">15m</button>
            <button class="btn btn-sm btn-cyan" @click="timerCmd('start', 45)">45m</button>
            <button class="btn btn-sm btn-gold" :class="notesState?.timer?.pinnedToOverlay ? 'tab-active' : 'tab-idle'" @click="timerCmd('pin')">
              {{ notesState?.timer?.pinnedToOverlay ? 'Pinned on Game HUD' : 'Pin Timer to Game' }}
            </button>
          </div>
        </div>

        <div class="grid-2">
          <div class="card">
            <div class="card-title"><span>Note &amp; Checklist Editor (Supports <code>[ ]</code> / <code>[x]</code>)</span></div>
            <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;margin-bottom:8px;">
              <select class="select" v-model="noteForm.gameId" @change="onNoteGameSelect">
                <option value="global">Global Quick Note (All Games)</option>
                <option v-for="g in installedGames" :key="g.id" :value="g.id">{{ g.name }}</option>
              </select>
              <input class="input" v-model="noteForm.heading" placeholder="Note heading (e.g. Boss Codes / Build)..." />
            </div>
            <textarea class="input" rows="7" v-model="noteForm.content" style="width:100%;font-family:monospace;margin-bottom:8px;" placeholder="[ ] Task 1&#10;[ ] Door code: 0451"></textarea>
            <div style="display:grid;grid-template-columns:repeat(4,1fr);gap:8px;margin-bottom:10px;">
              <label style="font-size:11px;color:var(--text-muted);">Opacity ({{ noteForm.opacityPct }}%)<input type="range" min="25" max="98" v-model.number="noteForm.opacityPct" style="width:100%;" /></label>
              <label style="font-size:11px;color:var(--text-muted);">Screen X<input type="number" class="input" v-model.number="noteForm.x" style="width:100%;" /></label>
              <label style="font-size:11px;color:var(--text-muted);">Screen Y<input type="number" class="input" v-model.number="noteForm.y" style="width:100%;" /></label>
              <label style="font-size:11px;color:var(--text-muted);">Width<input type="number" class="input" v-model.number="noteForm.width" style="width:100%;" /></label>
            </div>
            <div class="btn-row">
              <label style="display:inline-flex;align-items:center;gap:6px;font-size:12px;cursor:pointer;">
                <input type="checkbox" v-model="noteForm.pinned" /> Pin Translucent Window Over Game
              </label>
              <button class="btn btn-emerald" style="margin-left:auto;" @click="saveNoteNow">Save &amp; Sync Overlay</button>
            </div>
          </div>

          <div class="card">
            <div class="card-title"><span>Saved Game Notes ({{ notesState?.notes?.length || 0 }})</span></div>
            <div style="display:flex;flex-direction:column;gap:8px;max-height:380px;overflow-y:auto;">
              <div v-for="n in (notesState?.notes || [])" :key="n.id" style="padding:9px 11px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);">
                <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;margin-bottom:5px;">
                  <div>
                    <strong style="font-size:12.5px;color:var(--text-main);">{{ n.heading }}</strong>
                    <span class="badge badge-teal" style="margin-left:6px;">{{ n.gameName }}</span>
                  </div>
                  <div class="btn-row">
                    <button class="btn btn-sm btn-gold" :class="n.pinned ? 'tab-active' : 'tab-idle'" @click="quickToggleNotePin(n)">{{ n.pinned ? 'Pinned' : 'Pin' }}</button>
                    <button class="btn btn-sm btn-cyan" @click="editExistingNote(n)">Edit</button>
                    <button class="btn btn-sm btn-rose" @click="deleteNoteNow(n.id)">Del</button>
                  </div>
                </div>
                <div style="font-size:11.8px;color:var(--text-muted);display:flex;flex-direction:column;gap:3px;">
                  <div
                    v-for="(ln, idx) in (n.content || '').split('\n').slice(0, 6)"
                    :key="idx"
                    style="cursor:pointer;"
                    @click="toggleNoteLine(n.id, idx)"
                  >{{ ln }}</div>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- ================================================================ -->
      <!-- TAB 3: STEAM STORAGE MANAGER & CROSS-DRIVE GAME MOVER            -->
      <!-- ================================================================ -->
      <div v-else-if="activeTab === 'storage'">
        <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(230px,1fr));gap:10px;margin-bottom:12px;">
          <div v-for="d in (storageData?.drives || [])" :key="d.drive" class="card accent-cyan" style="padding:10px 12px;">
            <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:4px;">
              <strong>{{ d.label }}</strong>
              <span class="badge badge-emerald">{{ d.freeGb }} GB Free</span>
            </div>
            <div class="bar-track" style="height:6px;margin-bottom:6px;">
              <div class="bar-fill cyan" :style="{ width: Math.min(100, d.usedPct) + '%' }"></div>
            </div>
            <div style="font-size:11px;color:var(--text-muted);">
              Steam: <strong>{{ d.steamGb }}G</strong> • DRM-Free: <strong>{{ d.drmFreeGb }}G</strong> • Other: <strong>{{ d.otherLaunchersGb }}G</strong> / {{ d.totalGb }}G
            </div>
          </div>
        </div>

        <div class="card accent-emerald" style="margin-bottom:12px;">
          <div class="card-title"><span>1-Click Verified Cross-Drive Game Mover (Steam + DRM-Free + GOG + Standalone)</span></div>
          <div style="display:grid;grid-template-columns:2fr 1fr auto auto;gap:8px;align-items:end;">
            <label style="font-size:11.5px;color:var(--text-muted);">
              Installed Game to Relocate
              <select class="select" v-model="moveGameId" style="width:100%;margin-top:3px;">
                <option v-for="g in (storageData?.games || [])" :key="g.id" :value="g.id">[{{ g.drive }} • {{ g.sizeGb }} GB] {{ g.name }} ({{ g.source }})</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Destination Drive
              <select class="select" v-model="moveTargetDrive" style="width:100%;margin-top:3px;">
                <option v-for="d in (storageData?.drives || [])" :key="d.drive" :value="d.drive">{{ d.label }} ({{ d.freeGb }} GB free)</option>
              </select>
            </label>
            <button class="btn btn-cyan" :disabled="moveBusy" @click="runMoveGame(true)">Check Move Plan</button>
            <button class="btn btn-emerald" :disabled="moveBusy" @click="runMoveGame(false)">{{ moveBusy ? 'Moving...' : 'Move Across Drives' }}</button>
          </div>
          <div v-if="movePlan" class="explain-box" style="margin-top:8px;">
            <strong>{{ movePlan.ok ? 'Pre-Flight Verified:' : 'Blocked:' }}</strong> {{ movePlan.message }}
          </div>
        </div>

        <div class="card">
          <div class="card-title" style="flex-wrap:wrap;gap:8px;">
            <span>Installed Games by Disk Footprint ({{ storageData?.installedCount || 0 }})</span>
            <div class="btn-row" style="margin-left:auto;">
              <input class="input" v-model="storageQuery" placeholder="Filter by game, drive, or store..." style="max-width:260px;" />
              <button
                class="btn btn-sm btn-amber"
                :class="storageQuery.trim() ? 'tab-active' : 'tab-idle'"
                :disabled="!storageQuery.trim()"
                title="Clear storage game filter"
                @click="clearStorageFilters"
              >
                <BreezeIcon name="x" :size="11" /> Clear All Filters
              </button>
            </div>
          </div>
          <div style="max-height:300px;overflow-y:auto;display:flex;flex-direction:column;gap:5px;">
            <div
              v-for="g in filteredStorageGames"
              :key="g.id"
              style="padding:6px 10px;border-radius:7px;background:var(--surface-row);display:flex;justify-content:space-between;align-items:center;gap:8px;font-size:12px;"
            >
              <div style="min-width:0;flex:1;">
                <strong>{{ g.name }}</strong>
                <span class="badge badge-teal" style="margin-left:6px;">{{ g.source }}</span>
                <span style="color:var(--text-muted);font-size:11px;margin-left:8px;">{{ g.dir }}</span>
              </div>
              <div class="btn-row">
                <span class="badge badge-cyan">{{ g.sizeGb }} GB</span>
                <button class="btn btn-sm btn-cyan" @click="moveGameId = g.id">Select to Move</button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- ================================================================ -->
      <!-- TAB 4: STEAM INPUT PER-GAME CONTROLLER REMAPPER & RADIAL MENU    -->
      <!-- ================================================================ -->
      <div v-else-if="activeTab === 'input'">
        <div class="card accent-purple" style="margin-bottom:12px;">
          <div class="card-title" style="flex-wrap:wrap;gap:8px;">
            <span>Steam Input Universal Controller-to-Keyboard/Mouse &amp; 8-Slot Radial Menu</span>
            <div class="btn-row">
              <span class="badge badge-cyan">{{ inputState?.lastEvent || 'Ready' }}</span>
              <button class="btn btn-sm" :class="inputState?.globalTestMode ? 'btn-gold' : 'btn-emerald'" @click="toggleInputTestMode">
                {{ inputState?.globalTestMode ? 'Stop Desktop Test Mode' : 'Test Profile Live Now' }}
              </button>
            </div>
          </div>
          <div style="display:grid;grid-template-columns:1.4fr 1.4fr auto;gap:8px;align-items:end;">
            <label style="font-size:11.5px;color:var(--text-muted);">
              Target Game (Auto-activates when game is focused)
              <select class="select" v-model="newTplGameId" style="width:100%;margin-top:3px;">
                <option value="">Universal / Manual .exe Profile</option>
                <option v-for="g in installedGames" :key="g.id" :value="g.id">{{ g.name }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Controller Template
              <select class="select" v-model="newTplId" style="width:100%;margin-top:3px;">
                <option v-for="t in (inputState?.templates || [])" :key="t.id" :value="t.id">{{ t.label }}</option>
              </select>
            </label>
            <button class="btn btn-purple" @click="createProfileFromTemplate">+ Create Profile</button>
          </div>
        </div>

        <div v-if="selectedProfile" class="grid-2">
          <div class="card">
            <div class="card-title">
              <span>Edit Profile: {{ selectedProfile.gameName }}</span>
              <div class="btn-row">
                <select class="select" style="max-width:190px;" :value="selectedProfile.id" @change="selectedProfile = JSON.parse(JSON.stringify(inputState.profiles.find(p => p.id === $event.target.value)))">
                  <option v-for="p in (inputState?.profiles || [])" :key="p.id" :value="p.id">{{ p.gameName }}</option>
                </select>
                <button class="btn btn-sm btn-rose" @click="deleteInputProfile(selectedProfile.id)">Delete</button>
              </div>
            </div>
            <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;margin-bottom:8px;">
              <label style="font-size:11px;color:var(--text-muted);">Profile Name<input class="input" v-model="selectedProfile.gameName" style="width:100%;" /></label>
              <label style="font-size:11px;color:var(--text-muted);">Target Process Stem (.exe)<input class="input" v-model="selectedProfile.exeMatch" placeholder="e.g. witcher2" style="width:100%;" /></label>
              <label style="font-size:11px;color:var(--text-muted);">
                Left Stick
                <select class="select" v-model="selectedProfile.leftStickMode" style="width:100%;">
                  <option value="WASD">WASD Movement</option>
                  <option value="ArrowKeys">Arrow Keys</option>
                  <option value="MouseCursor">Mouse Cursor</option>
                  <option value="Disabled">Passthrough</option>
                </select>
              </label>
              <label style="font-size:11px;color:var(--text-muted);">
                Right Stick
                <select class="select" v-model="selectedProfile.rightStickMode" style="width:100%;">
                  <option value="MouseCursor">Smooth Mouse Aim</option>
                  <option value="ScrollWheel">Scroll Wheel</option>
                  <option value="ArrowKeys">Arrow Keys</option>
                  <option value="Disabled">Passthrough</option>
                </select>
              </label>
              <label style="font-size:11px;color:var(--text-muted);">Deadzone ({{ selectedProfile.deadzonePct }}%)<input type="range" min="5" max="40" v-model.number="selectedProfile.deadzonePct" style="width:100%;" /></label>
              <label style="font-size:11px;color:var(--text-muted);">Mouse Speed ({{ selectedProfile.mouseSensitivity }})<input type="range" min="4" max="45" v-model.number="selectedProfile.mouseSensitivity" style="width:100%;" /></label>
            </div>
            <div style="display:grid;grid-template-columns:repeat(4,1fr);gap:6px;margin-bottom:10px;">
              <label v-for="btn in (inputState?.supportedButtons || [])" :key="btn" style="font-size:10.5px;color:var(--text-muted);">
                {{ btn }}
                <input class="input" v-model="selectedProfile.buttonBindings[btn]" style="width:100%;padding:3px 6px;font-size:11px;" />
              </label>
            </div>
            <button class="btn btn-emerald" @click="saveCurrentInputProfile">Save Controller Profile</button>
          </div>

          <div class="card accent-cyan">
            <div class="card-title">
              <span>On-Screen 8-Slot Radial Virtual Menu</span>
              <select class="select" v-model="selectedProfile.radialChord" style="max-width:150px;">
                <option value="LB+RB">Hold LB + RB</option>
                <option value="Back+RB">Hold Back + RB</option>
                <option value="HoldBack">Hold Back</option>
                <option value="Disabled">Disabled</option>
              </select>
            </div>
            <div class="card-sub">Hold the Radial Chord and flick either stick to trigger Quick Save, Map, Screenshot, Bookmark, or any key!</div>
            <div style="display:grid;grid-template-columns:1fr 1fr;gap:7px;margin-bottom:10px;">
              <div v-for="slot in selectedProfile.radialSlots" :key="slot.index" style="padding:6px 8px;border-radius:7px;background:var(--surface-row);border:1px solid var(--border-subtle);">
                <div style="font-size:10.5px;color:var(--text-cyan);margin-bottom:3px;">Sector {{ slot.index + 1 }}</div>
                <input class="input" v-model="slot.label" placeholder="Slot label" style="width:100%;margin-bottom:4px;font-size:11.5px;" />
                <input class="input" v-model="slot.action" placeholder="key:F5 or cmd:screenshot" style="width:100%;font-size:11px;font-family:monospace;" />
              </div>
            </div>
            <button class="btn btn-emerald" @click="saveCurrentInputProfile">Save Radial Menu Slots</button>
          </div>
        </div>
      </div>

      <!-- ================================================================ -->
      <!-- TAB 5: STEAM WORKSHOP, FILE INTEGRITY VERIFIER & LAUNCH OPTIONS  -->
      <!-- ================================================================ -->
      <div v-else-if="activeTab === 'workshop'">
        <div class="grid-2" style="margin-bottom:12px;">
          <div class="card accent-amber">
            <div class="card-title"><span>Verify Integrity of Game Files (All Stores + DRM-Free)</span></div>
            <select class="select" v-model="verifyGameId" style="width:100%;margin-bottom:8px;">
              <option v-for="g in installedGames" :key="g.id" :value="g.id">{{ g.name }} ({{ g.source }})</option>
            </select>
            <div class="btn-row" style="flex-wrap:wrap;">
              <button class="btn btn-sm btn-emerald" :disabled="verifyBusy" @click="runVerifyIntegrity(false, false)">
                {{ verifyBusy ? 'Scanning PE & SHA-256...' : 'Verify Local Files & SHA-256' }}
              </button>
              <button class="btn btn-sm btn-cyan" :disabled="verifyBusy" @click="runVerifyIntegrity(true, false)">+ Trigger Steam Depot Validate</button>
              <button class="btn btn-sm btn-cyan" :disabled="verifyBusy" @click="runVerifyIntegrity(false, true)">Rebuild Clean Baseline</button>
            </div>
            <div v-if="verifyReport" class="explain-box" style="margin-top:8px;">
              <strong :class="verifyReport.healthy ? 'pro' : 'con'">{{ verifyReport.healthy ? '100% INTACT:' : 'ISSUES FOUND:' }}</strong>
              {{ verifyReport.message }}
            </div>
          </div>

          <div class="card accent-cyan">
            <div class="card-title"><span>Two-Way Launch Options (UCC + Steam localconfig.vdf)</span></div>
            <input class="input" v-model="launchOptsText" placeholder="e.g. -novid -skipintro -dx12" style="width:100%;font-family:monospace;margin-bottom:7px;" />
            <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;">
              <button v-for="p in (launchOptsData?.presets || [])" :key="p.args" class="btn btn-sm btn-cyan" @click="launchOptsText = (launchOptsText + ' ' + p.args).trim()">+ {{ p.label }}</button>
            </div>
            <div class="btn-row">
              <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:5px;">
                <input type="checkbox" v-model="syncSteamVdf" /> Sync to Steam <code>localconfig.vdf</code>
              </label>
              <button class="btn btn-sm btn-emerald" style="margin-left:auto;" @click="saveLaunchOptionsNow">Save Launch Options</button>
            </div>
          </div>
        </div>

        <div class="card accent-lime">
          <div class="card-title"><span>In-App Steam Workshop Mod Browser &amp; Downloader</span></div>
          <div style="display:grid;grid-template-columns:1.2fr 1.5fr 170px auto auto;gap:8px;margin-bottom:10px;">
            <input class="input" v-model="wsAppQuery" placeholder="Game Name or Steam AppID (e.g. 294100 RimWorld)" @keyup.enter="searchWorkshop" />
            <input class="input" v-model="wsTextQuery" placeholder="Search Workshop mods (e.g. UI, HD, Co-Op)..." @keyup.enter="searchWorkshop" />
            <select class="select" v-model="wsSort">
              <option value="trend">Trending This Week</option>
              <option value="totaluniquesubscribers">Most Subscribed</option>
              <option value="mostrecent">Most Recent</option>
            </select>
            <button class="btn btn-emerald" :disabled="wsBusy" @click="searchWorkshop">{{ wsBusy ? 'Loading...' : 'Search Workshop' }}</button>
            <button
              class="btn btn-amber"
              :class="wsFilterCount > 0 ? 'tab-active' : 'tab-idle'"
              :disabled="wsFilterCount === 0"
              title="Clear Workshop search &amp; sort filters"
              @click="clearWorkshopFilters"
            >
              <BreezeIcon name="x" :size="12" /> Clear All Filters{{ wsFilterCount > 0 ? ` (${wsFilterCount})` : '' }}
            </button>
          </div>

          <div v-if="wsResult?.items?.length" style="display:grid;grid-template-columns:repeat(auto-fill,minmax(255px,1fr));gap:9px;max-height:330px;overflow-y:auto;">
            <div v-for="m in wsResult.items" :key="m.publishedFileId" style="padding:8px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:6px;">
              <div style="display:flex;gap:8px;align-items:center;">
                <img v-if="m.previewUrl" :src="m.previewUrl" alt="" style="width:52px;height:52px;object-fit:cover;border-radius:6px;flex-shrink:0;" />
                <div style="min-width:0;">
                  <div style="font-weight:700;font-size:12px;color:var(--text-main);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ m.title }}</div>
                  <div style="font-size:10.8px;color:var(--text-muted);">by {{ m.author }} • #{{ m.publishedFileId }}</div>
                </div>
              </div>
              <div class="btn-row" style="margin-top:auto;">
                <button class="btn btn-sm btn-emerald" @click="installWorkshopMod(m, 'steam')">Subscribe in Steam</button>
                <button class="btn btn-sm btn-cyan" @click="installWorkshopMod(m, 'steamcmd')">SteamCMD DL</button>
                <button class="btn btn-sm btn-lime" @click="openExternalUrl(m.workshopUrl)">Web</button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- ================================================================ -->
      <!-- TAB 6: LIVE AUTO-UPDATING DYNAMIC SMART COLLECTIONS              -->
      <!-- ================================================================ -->
      <div v-else-if="activeTab === 'collections'">
        <div class="card accent-indigo" style="margin-bottom:12px;">
          <div class="card-title"><span>Create / Edit Live Auto-Updating Smart Collection Rule</span></div>
          <div style="display:grid;grid-template-columns:1.3fr 1.5fr 1fr 1fr auto;gap:8px;margin-bottom:8px;align-items:end;">
            <label style="font-size:11px;color:var(--text-muted);">Collection Name<input class="input" v-model="dynForm.name" placeholder="e.g. Installed Co-Op 85+" style="width:100%;" /></label>
            <label style="font-size:11px;color:var(--text-muted);">Genres / Tags (comma-separated)<input class="input" v-model="dynForm.genresCsv" placeholder="RPG, Strategy, Horror..." style="width:100%;" /></label>
            <label style="font-size:11px;color:var(--text-muted);">Min Score (0-100)<input type="number" class="input" min="0" max="100" v-model.number="dynForm.minRating" style="width:100%;" /></label>
            <label style="font-size:11px;color:var(--text-muted);">Max Hours (0=any)<input type="number" class="input" min="0" max="300" v-model.number="dynForm.maxEstHours" style="width:100%;" /></label>
            <button class="btn btn-emerald" @click="saveDynamicRule">+ Save Smart Rule</button>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;gap:14px;font-size:12px;">
            <label><input type="checkbox" v-model="dynForm.installedOnly" /> Installed Only</label>
            <label><input type="checkbox" v-model="dynForm.coOpOnly" /> Co-Op Only</label>
            <label><input type="checkbox" v-model="dynForm.unplayedOnly" /> Unplayed Backlog (&lt;15m)</label>
            <label><input type="checkbox" v-model="dynForm.hdrReadyOnly" /> HDR / RenoDX Ready</label>
            <label><input type="checkbox" v-model="dynForm.favoritesOnly" /> Favorites Only</label>
          </div>
        </div>

        <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;gap:6px;">
          <div
            v-for="c in (dynData?.collections || [])"
            :key="c.rule.id"
            style="display:inline-flex;align-items:center;gap:4px;"
          >
            <button
              class="btn btn-sm btn-cyan"
              :class="dynData?.selectedId === c.rule.id ? 'tab-active' : 'tab-idle'"
              @click="loadDynamicCollections(c.rule.id)"
            >
              {{ c.rule.name }} ({{ c.count }})
            </button>
            <button class="btn btn-sm btn-rose" style="padding:2px 6px;" title="Delete rule" @click="deleteDynamicRule(c.rule.id)"><BreezeIcon name="x" :size="12" /></button>
          </div>
        </div>

        <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(210px,1fr));gap:8px;max-height:360px;overflow-y:auto;">
          <div
            v-for="g in (dynData?.selectedItems || [])"
            :key="g.id"
            style="padding:8px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;gap:8px;align-items:center;cursor:pointer;"
            @click="store.gameStudioId = g.id; close()"
          >
            <img :src="gameCoverUrl(g)" alt="" style="width:42px;height:56px;object-fit:cover;border-radius:5px;flex-shrink:0;" />
            <div style="min-width:0;">
              <div style="font-weight:700;font-size:12px;color:var(--text-main);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ g.name }}</div>
              <div style="font-size:10.8px;color:var(--text-muted);">{{ g.source }} • {{ g.score || '--' }}% • {{ g.isInstalled ? 'Installed' : 'Cloud' }}</div>
            </div>
          </div>
        </div>
      </div>

      <!-- ================================================================ -->
      <!-- TAB 7: REMOTE PLAY & SUNSHINE / MOONLIGHT STREAMING HUB          -->
      <!-- ================================================================ -->
      <div v-else-if="activeTab === 'remote'">
        <div class="grid-2" style="margin-bottom:12px;">
          <div class="card accent-cyan">
            <div class="card-title">
              <span>Sunshine / Moonlight 120 FPS HDR Host &amp; Tailscale Mesh</span>
              <span class="badge" :class="remoteData?.sunshineRunning ? 'badge-emerald' : 'badge-amber'">
                {{ remoteData?.sunshineRunning ? 'Sunshine Live' : (remoteData?.sunshineInstalled ? 'Stopped' : 'Not Installed') }}
              </span>
            </div>
            <div style="display:flex;gap:12px;align-items:center;margin-bottom:10px;">
              <div v-if="remoteData?.qrSvg" class="qr-wrap" v-html="remoteData.qrSvg"></div>
              <div style="font-size:12px;">
                <div>Home LAN IP: <strong>{{ remoteData?.lanIp || '--' }}</strong></div>
                <div>Tailscale Mesh IP: <strong>{{ remoteData?.tailscaleIp || 'Not connected' }}</strong></div>
                <div style="font-size:11px;color:var(--text-muted);margin-top:4px;">Scan with Moonlight on iOS / Android / Steam Deck / Tablet for &lt;3 ms hardware-encoded streaming.</div>
              </div>
            </div>
            <div class="btn-row" style="flex-wrap:wrap;">
              <button v-if="remoteData?.sunshineInstalled && !remoteData?.sunshineRunning" class="btn btn-sm btn-emerald" :disabled="remoteBusy" @click="remoteAct('start-sunshine')">Start Sunshine Host</button>
              <button v-if="remoteData?.sunshineRunning" class="btn btn-sm btn-rose" :disabled="remoteBusy" @click="remoteAct('stop-sunshine')">Stop Sunshine</button>
              <button v-if="!remoteData?.sunshineInstalled" class="btn btn-sm btn-cyan" :disabled="remoteBusy" @click="remoteAct('install-sunshine')">1-Click Install Sunshine (winget)</button>
              <button v-if="remoteData?.sunshineInstalled" class="btn btn-sm btn-gold" @click="remoteAct('open-sunshine-pin')">Open PIN Pairing (:47990)</button>
            </div>
          </div>

          <div class="card accent-teal">
            <div class="card-title"><span>Client Display Resolution Matcher (Zero Black Bars)</span></div>
            <div class="card-sub">Temporarily match your host resolution/Hz to your phone, tablet, or handheld while streaming, then restore 4K 240 Hz in 1 click.</div>
            <div class="btn-row" style="flex-wrap:wrap;margin-bottom:10px;">
              <button
                v-for="pr in (remoteData?.clientResPresets || [])"
                :key="pr.id"
                class="btn btn-sm btn-cyan"
                :disabled="remoteBusy"
                @click="remoteAct('match-resolution', { width: pr.w, height: pr.h, hz: pr.hz })"
              >{{ pr.label }}</button>
            </div>
            <button class="btn btn-sm btn-emerald" :disabled="remoteBusy" @click="remoteAct('restore-resolution')">Restore Native 4K 240 Hz Display</button>
          </div>
        </div>

        <div class="card">
          <div class="card-title"><span>Installed Co-Op Games Ready for Steam Remote Play Together / Moonlight ({{ remoteData?.coopReadyGames?.length || 0 }})</span></div>
          <div style="display:flex;flex-wrap:wrap;gap:6px;">
            <button
              v-for="g in (remoteData?.coopReadyGames || [])"
              :key="g.id"
              class="btn btn-sm btn-pink"
              @click="g.steamAppId ? remoteAct('launch-remote-together', { steamAppId: g.steamAppId }) : (store.gameStudioId = g.id, close())"
            >{{ g.name }} ({{ g.source }})</button>
          </div>
        </div>
      </div>

      <!-- ================================================================ -->
      <!-- TAB 8: STEAM REPLAY WRAP-UP, CROSS-STORE DEALS & A2S SERVERS     -->
      <!-- ================================================================ -->
      <div v-else-if="activeTab === 'replay'">
        <div class="btn-row" style="margin-bottom:12px;">
          <button class="btn btn-sm btn-gold" :class="subEight === 'replay' ? 'tab-active' : 'tab-idle'" @click="subEight = 'replay'; loadReplay()">Gaming Replay Wrap-Up</button>
          <button class="btn btn-sm btn-emerald" :class="subEight === 'deals' ? 'tab-active' : 'tab-idle'" @click="subEight = 'deals'; loadDeals(false)">Cross-Store Specials &amp; Price Watchlist</button>
          <button class="btn btn-sm btn-cyan" :class="subEight === 'servers' ? 'tab-active' : 'tab-idle'" @click="subEight = 'servers'; loadSavedServers(true)">Valve A2S Multiplayer Server Browser</button>
        </div>

        <!-- 8A. STEAM REPLAY -->
        <div v-if="subEight === 'replay' && replayData">
          <div class="card accent-gold" style="margin-bottom:12px;">
            <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
              <div>
                <div style="font-size:11.5px;color:var(--text-gold);font-weight:700;">YOUR MULTI-STORE GAMING REPLAY ARCHETYPE</div>
                <div style="font-size:20px;font-weight:800;color:var(--text-main);">{{ replayData.archetype }}</div>
              </div>
              <div class="btn-row" style="flex-wrap:wrap;">
                <span class="badge badge-gold">{{ replayData.totalHours }} Total Hours</span>
                <span class="badge badge-cyan">{{ replayData.totalGames }} Games ({{ replayData.installedGames }} Installed)</span>
                <span class="badge badge-emerald">{{ replayData.playedGames }} Played ({{ replayData.backlogPlayedPct }}%)</span>
                <span class="badge badge-purple">{{ replayData.hdrEnhancedCount }} HDR Ready</span>
              </div>
            </div>
          </div>

          <div class="grid-2">
            <div class="card">
              <div class="card-title"><span>Top 12 Most-Played Games Across All Launchers</span></div>
              <div style="display:flex;flex-direction:column;gap:6px;">
                <div v-for="g in replayData.topGames" :key="g.id" style="font-size:12px;">
                  <div style="display:flex;justify-content:space-between;margin-bottom:2px;">
                    <span><strong>#{{ g.rank }} {{ g.name }}</strong> <span style="color:var(--text-muted);">({{ g.source }})</span></span>
                    <strong>{{ g.hours }} h ({{ g.sharePct }}%)</strong>
                  </div>
                  <div class="bar-track" style="height:5px;">
                    <div class="bar-fill gold" :style="{ width: Math.max(3, Math.min(100, g.sharePct * 2.2)) + '%' }"></div>
                  </div>
                </div>
              </div>
            </div>

            <div class="card">
              <div class="card-title"><span>Store &amp; Genre DNA Breakdown</span></div>
              <div style="display:flex;flex-wrap:wrap;gap:6px;margin-bottom:12px;">
                <span v-for="s in replayData.storeBreakdown" :key="s.source" class="badge badge-cyan">
                  {{ s.source }}: {{ s.games }} games ({{ s.hours }} h)
                </span>
              </div>
              <div style="display:flex;flex-direction:column;gap:6px;">
                <div v-for="gn in replayData.topGenres" :key="gn.genre" style="display:flex;justify-content:space-between;font-size:12px;padding:4px 8px;border-radius:6px;background:var(--surface-row);">
                  <span>{{ gn.genre }}</span>
                  <strong style="color:var(--text-emerald);">{{ gn.weightedScore }} pts</strong>
                </div>
              </div>
            </div>
          </div>
        </div>

        <!-- 8B. CROSS-STORE DEALS & HISTORICAL-LOW WATCHLIST -->
        <div v-else-if="subEight === 'deals'">
          <div class="card accent-emerald" style="margin-bottom:12px;">
            <div style="display:grid;grid-template-columns:1.4fr auto auto 1.4fr 100px auto;gap:8px;align-items:end;">
              <label style="font-size:11px;color:var(--text-muted);">Search Live Sales (Steam / GOG / Epic / Humble)<input class="input" v-model="dealSearch" placeholder="Search deals..." @keyup.enter="loadDeals(true)" style="width:100%;" /></label>
              <button class="btn btn-cyan" :disabled="dealsBusy" @click="loadDeals(true)">Search Deals</button>
              <button
                class="btn btn-amber"
                :class="dealSearch.trim() ? 'tab-active' : 'tab-idle'"
                :disabled="!dealSearch.trim() || dealsBusy"
                title="Clear Cross-Store Deals search filter"
                @click="clearParityDealsFilters"
              >
                <BreezeIcon name="x" :size="12" /> Clear All Filters
              </button>
              <label style="font-size:11px;color:var(--text-muted);">Add Game to Historical-Low Watchlist<input class="input" v-model="watchTitle" placeholder="e.g. Baldur's Gate 3" style="width:100%;" /></label>
              <label style="font-size:11px;color:var(--text-muted);">Target ($)<input type="number" step="1" class="input" v-model.number="watchTargetPrice" style="width:100%;" /></label>
              <button class="btn btn-emerald" :disabled="dealsBusy" @click="addWatchlistNow()">+ Watch Price</button>
            </div>

            <div v-if="dealsData?.watchlist?.length" style="display:flex;flex-wrap:wrap;gap:6px;margin-top:10px;">
              <span v-for="w in dealsData.watchlist" :key="w.id" class="badge badge-gold" style="display:inline-flex;align-items:center;gap:6px;padding:4px 8px;">
                <strong>{{ w.title }}</strong> • Now: ${{ w.currentBestPrice }} • All-Time Low: ${{ w.historicalLowPrice }} • Target: ${{ w.targetPrice }}
                <button v-if="w.bestStoreUrl" class="btn btn-sm btn-indigo" style="padding:0 5px;" @click="openExternalUrl(w.bestStoreUrl)">Open</button>
                <button style="background:none;border:none;color:var(--text-rose);cursor:pointer;font-weight:700;" @click="removeWatchItem(w.id)" title="Remove Item"><BreezeIcon name="x" :size="12" /></button>
              </span>
            </div>
          </div>

          <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(250px,1fr));gap:9px;max-height:360px;overflow-y:auto;">
            <div v-for="(d, idx) in (dealsData?.deals || [])" :key="idx" style="padding:8px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:6px;">
              <div style="display:flex;justify-content:space-between;align-items:start;gap:6px;">
                <strong style="font-size:12px;color:var(--text-main);">{{ d.title }}</strong>
                <span class="badge badge-emerald">-{{ d.savingsPct }}%</span>
              </div>
              <div style="font-size:11.5px;color:var(--text-muted);">
                {{ d.storeName }} • <strong style="color:var(--text-emerald);">${{ d.salePrice }}</strong> <span style="text-decoration:line-through;">${{ d.normalPrice }}</span>
                <span v-if="d.alreadyOwned" class="badge badge-purple" style="margin-left:5px;">Owned</span>
              </div>
              <div class="btn-row" style="margin-top:auto;">
                <button class="btn btn-sm btn-cyan" @click="openExternalUrl(d.dealUrl)">View Deal</button>
                <button v-if="!d.alreadyOwned" class="btn btn-sm btn-cyan" @click="addWatchlistNow(d.title, d.steamAppId, d.cheapSharkGameId)">+ Watch</button>
              </div>
            </div>
          </div>
        </div>

        <!-- 8C. VALVE A2S DEDICATED SERVER BROWSER -->
        <div v-else-if="subEight === 'servers'">
          <div class="card accent-cyan" style="margin-bottom:12px;">
            <div class="card-title"><span>Native UDP Valve A2S Dedicated Server Query (CS2, TF2, Rust, Valheim, Zomboid, ARK, Garry's Mod)</span></div>
            <div style="display:grid;grid-template-columns:1.3fr 1.2fr auto auto auto;gap:8px;align-items:end;">
              <label style="font-size:11px;color:var(--text-muted);">Server IP:Port<input class="input" v-model="customServerHost" placeholder="e.g. 185.242.115.38:27015" @keyup.enter="querySingleA2s" style="width:100%;" /></label>
              <label style="font-size:11px;color:var(--text-muted);">Favorite Nickname<input class="input" v-model="customServerNick" placeholder="Optional label..." style="width:100%;" /></label>
              <button class="btn btn-cyan" :disabled="serverBusy" @click="querySingleA2s">Ping A2S Live</button>
              <button class="btn btn-emerald" :disabled="serverBusy" @click="saveA2sFavorite(false)">+ Save Favorite</button>
              <button class="btn btn-cyan" :disabled="serverBusy" @click="loadSavedServers(true)">Refresh All</button>
            </div>
            <div v-if="singleServerResult" class="explain-box" style="margin-top:8px;">
              <template v-if="singleServerResult.reachable">
                <strong class="pro">{{ singleServerResult.serverName }}</strong> • {{ singleServerResult.gameName }} • Map: <strong>{{ singleServerResult.map }}</strong> • Players: <strong>{{ singleServerResult.players }}/{{ singleServerResult.maxPlayers }}</strong> • Ping: <strong>{{ singleServerResult.pingMs }} ms</strong>
                <button class="btn btn-sm btn-emerald" style="margin-left:10px;" @click="openExternalUrl(singleServerResult.connectUri)">Join via Steam</button>
              </template>
              <template v-else>
                <span>{{ singleServerResult.hostPort }}: {{ singleServerResult.message }}</span>
              </template>
            </div>
          </div>

          <div style="display:flex;flex-direction:column;gap:7px;">
            <div v-for="s in (serversData || [])" :key="s.entry.hostPort" style="padding:9px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
              <div>
                <strong>{{ s.live?.reachable ? s.live.serverName : s.entry.nickname }}</strong>
                <span style="font-size:11.5px;color:var(--text-muted);margin-left:8px;">{{ s.entry.hostPort }}</span>
                <div style="font-size:11.3px;color:var(--text-muted);">
                  <template v-if="s.live?.reachable">
                    {{ s.live.gameName }} • Map: <strong>{{ s.live.map }}</strong> • Players: <strong>{{ s.live.players }}/{{ s.live.maxPlayers }}</strong> • Ping: <strong style="color:var(--text-emerald);">{{ s.live.pingMs }} ms</strong>
                  </template>
                  <template v-else>{{ s.live?.message || 'Click Refresh All to query live UDP A2S ping & player count' }}</template>
                </div>
              </div>
              <div class="btn-row">
                <button v-if="s.live?.connectUri" class="btn btn-sm btn-emerald" @click="openExternalUrl(s.live.connectUri)">Connect</button>
                <button class="btn btn-sm btn-rose" @click="saveA2sFavorite(true, s.entry.hostPort)">Remove</button>
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.qr-wrap {
  width: 92px;
  height: 92px;
  background: white;
  padding: 4px;
  border-radius: 8px;
  flex-shrink: 0;
  overflow: hidden;
}
.qr-wrap :deep(svg) {
  width: 100%;
  height: 100%;
  display: block;
}
</style>
