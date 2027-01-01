import { reactive, markRaw } from 'vue';
import { setViewPref } from '../utils/viewPrefs';
import { translatePhrase, setUiLanguage } from '../composables/useI18n';

// Marks each plain object element in pure read-only catalog arrays with markRaw() so Vue skips
// allocating tens of thousands of recursive ES6 Proxies across large catalogs.
export function freezeCatalogItemsRaw(items) {
  if (!Array.isArray(items)) return items || [];
  for (let i = 0; i < items.length; i++) {
    const it = items[i];
    if (it && typeof it === 'object' && !Object.isFrozen(it)) {
      markRaw(it);
    }
  }
  return items;
}

// Preserves top-level reactive scalar toggles (e.g. g.isFavorite, f.isWatched, f.isWatchlist, f.watchStatus)
// while marking all nested sub-objects & arrays (parentsGuide, cast, tags, genres, torrents, editions, etc.) raw.
export function freezeCatalogSubtreesRaw(items) {
  if (!Array.isArray(items)) return items || [];
  for (let i = 0; i < items.length; i++) {
    const it = items[i];
    if (!it || typeof it !== 'object') continue;
    const keys = Object.keys(it);
    for (let k = 0; k < keys.length; k++) {
      const sub = it[keys[k]];
      if (sub && typeof sub === 'object' && !Object.isFrozen(sub)) {
        markRaw(sub);
      }
    }
  }
  return items;
}

export const TOKEN = new URLSearchParams(window.location.search).get('token') || '';

export const store = reactive({
  activeTab: 'tab-overview',
  navHistory: ['tab-overview'],
  navIndex: 0,
  ambientAuraUrl: '',

  // Live Hardware & Notification Policy State
  dash: null,
  notifState: {
    uiMode: 'rich_popup', // rich_popup (default!) | minimal_toast | errors_only | silent_inline
    popupsMasterEnabled: true,
    desktopToastWhenMinimized: true,
    popupSoundEnabled: true,
    popupPosition: 'bottom-right',
    popupDurationSec: 6,
    autoRefreshRelatedViews: true,
    categories: {
      downloadStarted: true,
      downloadFinished: true,
      actionApplied: true,
      sceneAutotune: true,
      hardwareAudioDisplay: true,
      pathHealed: true,
      vramAutoUnload: true,
      storageThermalHealth: true,
      portableAndSync: true,
      errorWarning: true
    },
    windowsToastsSilenced: false,
    gameBarSilenced: true,
    amdToastsSilenced: true,
    scriptPopupsSilenced: true,
    globalSilenceActive: false
  },
  inlineStatus: {
    text: 'Live Events & Auto-Updates Armed',
    isError: false,
    updatedAt: ''
  },
  toasts: [],
  liveEvents: [],
  activePopups: [],
  unreadEventCount: 0,
  eventDrawerOpen: false,
  eventStreamConnected: false,
  padCount: 0,
  controllerBatteries: [],
  undoState: null,
  tvMode: false,
  tasteMode: 'couple', // couple | wife | husband

  // Domain Libraries & Data
  occasions: [],
  games: [],
  films: [],
  gameCatalogReady:false,
  filmCatalogReady:false,
  tvSeries: [],
  musicOverview: null,
  universalMusicLibrary: null,
  quickHub: null,
  collectionsData: { collections: [], labels: [], itemLabels: {} },
  savedLibrary: [],
  brainData: null,
  vortexData: null,
  hydraItems: [],
  hydraArchives: [],
  launchersData: null,
  steamStatus: null,
  discoverCache: {
    activeSection: 'films',
    films: [],
    filmQuery: '',
    filmGenre: 'all',
    filmRating: '7',
    filmQuality: 'all',
    filmSort: 'rating',
    filmPage: 1,
    filmTotalCount: 0,
    filmHasMore: false,
    tvShows: [],
    tvQuery: '',
    tvGenre: 'all',
    tvRating: '7',
    tvStatus: 'all',
    tvPage: 1,
    tvTotalCount: 0,
    tvHasMore: false,
    games: [],
    gameQuery: '',
    gameSkip: 0,
    gameTotalMatches: 0,
    gameHasMore: false,
    gameResultBadge: 'Ready',
    music: [],
    musicQuery: 'Christopher Tin',
    musicOffset: 0,
    musicTotal: 0,
    musicHasMore: false,
    musicSource: 'Deezer',
    musicRecs: []
  },
  coopStatus: null,
  audioState: null,
  cinemaSettings: null,
  overlaysState: null,
  encyclopedia: [],
  adminState: null,
  customization: null,
  householdProfiles: null,
  aiToolCount: 40,
  logs: [],
  consoleOpen: false,

  // Interactive Modals & Cross-Tab Prefills
  uiMode: 'cockpit', // 'streamlined' | 'cockpit'
  layoutPopoverOpen: false,
  firstRunWizardOpen: false,
  partyPrefill: null, // { kind: 'game'|'film'|'tv', id, title, filePath }
  omniboxOpen: false,
  omniboxPrefill: '',
  assistantPrefill: '',
  askGameModal: { open: false, loading: false, query: '', html: '', error: '' },
  autoTuneModal: {
    open: false,
    domain: 'game', // game | film | music
    title: '',
    subtitle: '',
    loading: false,
    recipe: null
  },
  gameStudioId: null,
  filmDossierId: null,
  openTvSeriesId: null,
  downloadsDrawerOpen: false,
  activeDownloadsCount: 0,
  downloadsStatus: null,
  musicDownloads: [],
  activeUpgradeJobs: [],
  smartTvCastBusy: false,
  cancelAllBusy: false,
  perfBadgeCount: null,
  doctorFaultCount: 0,
  collectionModal: { open: false, domain: 'music', item: null },
  playniteModal: { open: false, tab: 'add', prefillPath: '', prefillName: '' },
  hydraModal: { open: false, tab: 'sources', prefillUri: '', prefillTitle: '' },
  dlcModal: { open: false, tab: 'free-dlcs', prefillGameId: '' },
  dlcModalTab: 'free-dlcs',
  dlcModalGameId: '',
  pendingNav: null,
  updatesModal: { open: false, tab: 'scanner', prefillGameId: '' },
  steamParityModal: { open: false, tab: 'recording', prefillGameId: '' },
  artCacheRev: 1,
  infoModal: { open: false, title: '', message: '', isPre: false }
});

export const TAB_TITLES = {
  'tab-overview': 'Home & Scenes',
  'tab-quick': 'Quick & Continue',
  'tab-assistant': 'AI Assistant',
  'tab-friends': 'Friends & Party',
  'tab-brain': 'Insights & Stats',
  'tab-games': 'Games',
  'tab-cinema': 'Movies',
  'tab-tvseries': 'TV Series',
  'tab-music': 'Music',
  'tab-collections': 'Collections & Lists',
  'tab-downloads': 'Downloads & Queue',
  'tab-perf': 'Performance & Benchmarks',
  'tab-drivers': 'Drivers & System Updates',
  'tab-displays': 'Displays & TV',
  'tab-audio': 'Audio & Mic',
  'tab-devices': 'Devices & Input',
  'tab-cleanup': 'Storage & Data Cleanup',
  'tab-setup': 'Setup, Connections & Portability',
  'tab-customize': 'Customization & Automations',
  'tab-doctor': 'Diagnostics, Doctor & Rollback',
  'tab-system': 'Setup, Connections & Portability',
  'tab-manual': 'Help & Interactive Manual (F1)'
};

const SKIPPED_API_LOG_PATHS = new Set([
  '/api/dashboard',
  '/api/diagnostics/faults',
  '/api/diagnostics/ui-error',
  '/api/party/dashboard',
  '/api/assistant/chat-stream',
  '/api/assistant/status',
  '/api/ecosystem/voice/mic-status',
  '/api/controllers/battery',
  '/api/undo/state',
  '/api/setup/status',
  '/api/downloads/status',
  '/api/downloads/recent-all',
  '/api/audio/router/status',
  '/api/audio/state',
  '/api/audio/apps',
  '/api/audio/keyboard-media',
  '/api/audio/jukebox-state',
  '/api/devices/controller-live',
  '/api/metadata/status',
  '/api/perf/driver-install-status',
  '/api/perf/job-status',
  '/api/perf/hwinfo-sensors',
  '/api/experience/live-resources',
  '/api/overlay/status',
  '/api/watchers/status',
  '/api/music/universal/downloads',
  '/api/updates/dashboard',
  '/api/updates/inventory',
  '/api/multiplayer/dashboard',
  '/api/steam-parity/recording/dashboard',
  '/api/steam-parity/recording/stream',
  '/api/steam-parity/notes',
  '/api/games/art',
  '/api/music/universal/online-stream',
  '/api/music/universal/file-stream',
  '/api/music/stream',
  '/api/wave4/semantic/search',
  '/api/wave5/hot-config',
  '/api/wave5/locales/overrides'
]);

const SECRET_KV_RE = /\b(token|api_?key|access_?token|auth(?:orization)?|password|passwd|secret|client_?secret|cookie)\s*([:=])\s*([^&\s;"']+)/gi;
const BEARER_RE = /\bBearer\s+[A-Za-z0-9\-._~+/]+=*/gi;
const LONG_HEX_RE = /\b[a-fA-F0-9]{32,}\b/g;

export function redactLogText(input) {
  if (!input) return '';
  return String(input)
    .replace(SECRET_KV_RE, '$1$2[REDACTED]')
    .replace(BEARER_RE, 'Bearer [REDACTED]')
    .replace(LONG_HEX_RE, '[REDACTED]');
}

function cleanApiPath(path) {
  return String(path || '/api').split('?')[0];
}

function shouldSkipApiLog(path) {
  const p = cleanApiPath(path).toLowerCase();
  if (SKIPPED_API_LOG_PATHS.has(p)) return true;
  return p.startsWith('/api/logs')
    || p.startsWith('/api/cinema/poster/')
    || p.startsWith('/api/music/cover/')
    || p.startsWith('/api/music/universal/cover/')
    || p.startsWith('/api/music/universal/stream/')
    || p.startsWith('/api/music/universal/file-stream');
}

function nowTimeStr() {
  const d = new Date();
  const pad = n => String(n).padStart(2, '0');
  return `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
}

let _logSendChain = Promise.resolve();
let _logRefreshTimer = null;

export function scheduleRefreshLogs(delayMs = 160) {
  if (_logRefreshTimer) clearTimeout(_logRefreshTimer);
  _logRefreshTimer = setTimeout(() => {
    _logRefreshTimer = null;
    refreshLogs();
  }, delayMs);
}

export function logActivity(category, title, detail = '', isError = false) {
  const safeCat = redactLogText(category || 'UI').replace(/[\r\n]+/g, ' ').trim().slice(0, 28) || 'UI';
  const safeTitle = redactLogText(title || '').replace(/[\r\n]+/g, ' ').trim().slice(0, 180);
  if (!safeTitle) return;
  const safeDetail = detail ? redactLogText(String(detail).trim()).slice(0, 600) : '';
  const entry = {
    time: nowTimeStr(),
    category: safeCat,
    title: safeTitle,
    detail: safeDetail,
    isError: !!isError
  };
  store.logs.unshift(entry);
  if (store.logs.length > 500) store.logs.length = 500;

  // Send sequentially using raw fetch so /api/logs/event never recurses through api()
  _logSendChain = _logSendChain.then(() =>
    fetch('/api/logs/event', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-UCC-Token': TOKEN },
      body: JSON.stringify({ category: safeCat, title: safeTitle, detail: safeDetail, isError: !!isError })
    }).catch(() => {})
  );
}

export async function api(path, body = undefined, request = undefined) {
  const method = body !== undefined ? 'POST' : 'GET';
  const opts = {
    method,
    headers: { 'X-UCC-Token': TOKEN }
  };
  if (body !== undefined) {
    opts.headers['Content-Type'] = 'application/json';
    opts.body = JSON.stringify(body);
  }
  if (request?.signal) opts.signal = request.signal;
  const skipped = shouldSkipApiLog(path);
  const shortPath = cleanApiPath(path);
  let resp;
  try {
    resp = await fetch(path, opts);
  } catch (err) {
    if (request?.signal?.aborted) throw err;
    if (!skipped) {
      logActivity('API Error', `${method} ${shortPath} -> network error`, err?.message || String(err), true);
    }
    throw err;
  }

  let data;
  try {
    data = await resp.json();
  } catch (err) {
    if (request?.signal?.aborted) throw err;
    if (!skipped) {
      logActivity('API Error', `${method} ${shortPath} -> ${resp.status} (invalid JSON)`, resp.statusText || err?.message || '', true);
      scheduleRefreshLogs(180);
    }
    throw err;
  }

  if (!skipped) {
    if (!resp.ok) {
      logActivity('API Error', `${method} ${shortPath} -> ${resp.status}`, data?.message || resp.statusText || '', true);
    } else if (data && data.ok === false && data.message) {
      logActivity('Error', `${method} ${shortPath} -> failed`, data.message, true);
    }
    scheduleRefreshLogs(180);
  }
  return data;
}

const _popupTimers = new Map();
const _recentPopupKeys = new Map();

export function isPopupCategoryAllowed(category, isErr = false) {
  const ns = store.notifState || {};
  if (ns.globalSilenceActive || ns.popupsMasterEnabled === false) return false;
  const mode = ns.uiMode || 'rich_popup';
  if (mode === 'silent_inline') return false;
  if (mode === 'errors_only') return isErr || category === 'error_warning';
  const cats = ns.categories || {};
  const map = {
    download_started: cats.downloadStarted,
    download_finished: cats.downloadFinished,
    action_applied: cats.actionApplied,
    scene_autotune: cats.sceneAutotune,
    hardware_audio_display: cats.hardwareAudioDisplay,
    path_healed: cats.pathHealed,
    vram_unloaded: cats.vramAutoUnload,
    storage_thermal: cats.storageThermalHealth,
    portable_sync: cats.portableAndSync,
    error_warning: cats.errorWarning
  };
  return (category in map ? map[category] : cats[category]) !== false;
}

export function dismissLivePopup(id) {
  const t = _popupTimers.get(id);
  if (t) {
    clearTimeout(t);
    _popupTimers.delete(id);
  }
  const idx = store.activePopups.findIndex(p => p.id === id);
  if (idx >= 0) store.activePopups.splice(idx, 1);
}

export function pausePopupTimer(id, paused) {
  const existing = _popupTimers.get(id);
  if (paused) {
    if (existing) {
      clearTimeout(existing);
      _popupTimers.delete(id);
    }
    return;
  }
  const still = store.activePopups.find(p => p.id === id);
  if (!still) return;
  const ms = Math.max(2500, Math.min(15000, Number(store.notifState?.popupDurationSec || 6) * 1000));
  _popupTimers.set(id, setTimeout(() => dismissLivePopup(id), ms));
}

export function pushLivePopup(ev) {
  if (!ev || ev.suppressPopup) return;
  const isErr = ev.severity === 'error' || ev.category === 'error_warning';
  if (!isPopupCategoryAllowed(ev.category, isErr)) return;

  const now = Date.now();
  const dedupeKey = `${ev.category}|${String(ev.title || '').toLowerCase()}|${String(ev.summary || '').toLowerCase()}`;
  const prev = _recentPopupKeys.get(dedupeKey) || 0;
  if (now - prev < 900) return;
  _recentPopupKeys.set(dedupeKey, now);
  if (_recentPopupKeys.size > 60) {
    for (const [k, ts] of _recentPopupKeys.entries()) {
      if (now - ts > 4000) _recentPopupKeys.delete(k);
    }
  }

  if (store.activePopups.some(p => p.id === ev.id)) return;
  store.activePopups.unshift(ev);
  while (store.activePopups.length > 4) {
    const dropped = store.activePopups.pop();
    if (dropped) {
      const dt = _popupTimers.get(dropped.id);
      if (dt) { clearTimeout(dt); _popupTimers.delete(dropped.id); }
    }
  }

  const baseSec = Number(store.notifState?.popupDurationSec || 6);
  const durMs = Math.max(3000, Math.min(16000, (isErr ? baseSec + 2 : baseSec) * 1000));
  _popupTimers.set(ev.id, setTimeout(() => dismissLivePopup(ev.id), durMs));
}

let _eventSource = null;
let _eventReconnectTimer = null;
let _eventReconnectMs = 1500;
let _latestEventSeq = 0;
const _refreshDebounceTimers = new Map();

function triggerAutoRefreshes(targets, ev) {
  if (ev?.category === 'display_switch' && String(ev?.afterValue || '').toLowerCase() === 'desk') {
    if (store.tvMode && store.dash?.profile?.autoCloseTvConsoleOnDeskSwitch !== false) {
      store.tvMode = false;
    }
    store.layoutPopoverOpen = false;
  }
  if (store.notifState?.autoRefreshRelatedViews === false) return;
  const list = Array.isArray(targets) ? targets : [];
  for (const rawTarget of list) {
    const t = String(rawTarget || '').toLowerCase().trim();
    if (!t) continue;
    if (_refreshDebounceTimers.has(t)) clearTimeout(_refreshDebounceTimers.get(t));
    _refreshDebounceTimers.set(t, setTimeout(() => {
      _refreshDebounceTimers.delete(t);
      if (t === 'downloads') {
        pollDownloadsBadge().catch(() => {});
        window.dispatchEvent(new CustomEvent('ucc-refresh-downloads', { detail: ev }));
      } else if (t === 'updates') {
        pollDownloadsBadge().catch(() => {});
        window.dispatchEvent(new CustomEvent('ucc-refresh-updates', { detail: ev }));
        window.dispatchEvent(new CustomEvent('ucc-refresh-downloads', { detail: ev }));
      } else if (t === 'games') {
        loadGames(true).catch(() => {});
      } else if (t === 'films' || t === 'cinema') {
        loadFilms(true, false).catch(() => {});
      } else if (t === 'tv') {
        loadTvSeries(true).catch(() => {});
        api('/api/quick-hub').then(r => { if (r) store.quickHub = r; }).catch(() => {});
        window.dispatchEvent(new CustomEvent('ucc-refresh-tv', { detail: ev }));
      } else if (t === 'music') {
        loadUniversalMusic(true).catch(() => {});
        loadMusicOverview(true).catch(() => {});
      } else if (t === 'collections') {
        loadCollections().catch(() => {});
      } else if (t === 'quickhub') {
        api('/api/quick-hub').then(r => { if (r) store.quickHub = r; }).catch(() => {});
      } else if (t === 'dashboard') {
        loadDashboard(true).catch(() => {});
      } else if (t === 'displays' || t === 'hdr') {
        window.dispatchEvent(new CustomEvent('ucc-refresh-displays', { detail: ev }));
      } else if (t === 'perf' || t === 'drivers') {
        window.dispatchEvent(new CustomEvent('ucc-refresh-perf', { detail: ev }));
      } else if (t === 'devices') {
        window.dispatchEvent(new CustomEvent('ucc-refresh-devices', { detail: ev }));
      } else if (t === 'audio') {
        api('/api/audio/state').then(r => { if (r) store.audioState = r; }).catch(() => {});
      } else if (t === 'customization') {
        loadCustomization().catch(() => {});
      } else if (t === 'ledger') {
        loadLiveEventHistory().catch(() => {});
        window.dispatchEvent(new CustomEvent('ucc-refresh-ledger', { detail: ev }));
      } else if (t === 'party') {
        window.dispatchEvent(new CustomEvent('ucc-refresh-party', { detail: ev }));
      } else if (t === 'wave5') {
        window.dispatchEvent(new CustomEvent('ucc-refresh-wave5', { detail: ev }));
      } else if (t === 'companions') {
        window.dispatchEvent(new CustomEvent('ucc-refresh-companions', { detail: ev }));
      } else if (t === 'ai') {
        window.dispatchEvent(new CustomEvent('ucc-refresh-ai', { detail: ev }));
      } else if (t === 'vortex') {
        api('/api/vortex/overview').then(v => { if (v?.ok) store.vortexData = v; }).catch(() => {});
      }
    }, 420));
  }
  try {
    window.dispatchEvent(new CustomEvent('ucc-live-event', { detail: ev }));
  } catch {}
}

export async function loadLiveEventHistory() {
  try {
    const r = await api('/api/events/history?limit=120');
    if (r?.ok) {
      if (Array.isArray(r.events)) store.liveEvents = r.events;
      if (typeof r.latestSeq === 'number' && r.latestSeq > _latestEventSeq) _latestEventSeq = r.latestSeq;
      if (r.notifState) {
        store.notifState = {
          ...store.notifState,
          ...r.notifState,
          categories: { ...store.notifState.categories, ...(r.notifState.categories || {}) }
        };
      }
    }
  } catch {}
}

export function startLiveEventStream() {
  stopLiveEventStream();
  loadLiveEventHistory().catch(() => {});

  const connect = () => {
    try {
      const qs = new URLSearchParams({ token: TOKEN });
      if (_latestEventSeq > 0) qs.set('sinceSeq', String(_latestEventSeq));
      const es = new EventSource(`/api/events/stream?${qs.toString()}`);
      _eventSource = es;

      es.addEventListener('ready', (msg) => {
        store.eventStreamConnected = true;
        _eventReconnectMs = 1500;
        try {
          const d = JSON.parse(msg.data);
          if (typeof d.latestSeq === 'number' && d.latestSeq > _latestEventSeq) _latestEventSeq = d.latestSeq;
        } catch {}
      });

      es.addEventListener('live_event', (msg) => {
        try {
          const ev = JSON.parse(msg.data);
          if (!ev?.id) return;
          if (typeof ev.seq === 'number' && ev.seq > _latestEventSeq) _latestEventSeq = ev.seq;
          if (!store.liveEvents.some(x => x.id === ev.id)) {
            store.liveEvents.unshift(ev);
            if (store.liveEvents.length > 250) store.liveEvents.length = 250;
            if (!store.eventDrawerOpen) store.unreadEventCount++;
          }
          store.inlineStatus = {
            text: ev.title + (ev.afterValue ? ` (${ev.afterValue})` : ''),
            isError: ev.severity === 'error',
            updatedAt: ev.timestamp || new Date().toLocaleTimeString()
          };
          pushLivePopup(ev);
          triggerAutoRefreshes(ev.refreshTargets, ev);
        } catch {}
      });

      es.onerror = () => {
        store.eventStreamConnected = false;
        try { es.close(); } catch {}
        if (_eventSource === es) _eventSource = null;
        if (_eventReconnectTimer) clearTimeout(_eventReconnectTimer);
        _eventReconnectTimer = setTimeout(connect, _eventReconnectMs);
        _eventReconnectMs = Math.min(8000, Math.round(_eventReconnectMs * 1.6));
      };
    } catch {
      store.eventStreamConnected = false;
    }
  };
  connect();
}

export function stopLiveEventStream() {
  if (_eventReconnectTimer) { clearTimeout(_eventReconnectTimer); _eventReconnectTimer = null; }
  if (_eventSource) {
    try { _eventSource.close(); } catch {}
    _eventSource = null;
  }
  store.eventStreamConnected = false;
}

export function executeLiveEventJump(ev) {
  const jt = ev?.jumpTarget;
  if (!jt) return;
  if (jt.modal === 'game' && jt.itemId) {
    switchTab(jt.tab || 'tab-games');
    store.gameStudioId = jt.itemId;
    return;
  }
  if (jt.modal === 'film' && jt.itemId) {
    switchTab(jt.tab || 'tab-cinema');
    store.filmDossierId = jt.itemId;
    return;
  }
  navigateToFeature({ tab: jt.tab, subTab: jt.subTab, modal: jt.modal, modalTab: jt.modalTab, gameId: jt.gameId || jt.itemId || '' });
}

export async function executeLiveEventUndo(ev) {
  const u = ev?.undo;
  if (!u || !u.kind) return;
  try {
    let r;
    if (u.kind === 'revert_ledger' && u.ledgerEntryId) {
      r = await api('/api/diagnostics/workbench/action', { action: 'revert_ledger_entry', entryId: u.ledgerEntryId });
    } else if (u.kind === 'undo_last_switch') {
      r = await api('/api/undo/revert', {});
    } else if (u.kind === 'custom_tweak_undo') {
      const ep = u.endpoint || '/api/customization/tweaks/run';
      const payload = u.payload || { id: u.tweakId || u.ledgerEntryId || u.id || '', mode: 'undo' };
      r = await api(ep, payload);
    } else if (u.kind === 'api_post' && u.endpoint) {
      r = await api(u.endpoint, u.payload || {});
    }
    if (r && r.ok === true) {
      ev.undone = true;
      const inHist = store.liveEvents.find(x => x.id === ev.id);
      if (inHist) inHist.undone = true;
      notify(r?.message || `Reverted '${ev.title}'!`);
      loadDashboard(true).catch(() => {});
    } else {
      notify(r?.message || 'Could not undo change.', true);
    }
  } catch (err) {
    notify(err?.message || 'Undo request failed.', true);
  }
}

export async function toggleMasterPopupsQuick() {
  const next = !store.notifState?.popupsMasterEnabled;
  await updateNotifPolicy({ popupsMasterEnabled: next });
}

function inferNotifyCategory(msg, isErr) {
  if (isErr) return 'error_warning';
  const s = String(msg || '').toLowerCase();
  if (/(started downloading|queued|sent magnet|downloading|installing)/.test(s)) return 'download_started';
  if (/(finished downloading|download complete|installed|ready in)/.test(s)) return 'download_finished';
  if (/(auto-tuned|scene|occasion|activating)/.test(s)) return 'scene_autotune';
  if (/(gpu|audio|mic|speaker|headset|display|monitor|tv|hdr|480hz)/.test(s)) return 'hardware_audio_display';
  return 'action_applied';
}

function isTrivialUiNotice(text, isErr, opts) {
  if (isErr || opts?.recordInFeed === true || opts?.undo || opts?.beforeValue || opts?.afterValue) return false;
  if (opts?.recordInFeed === false) return true;
  const s = String(text || '').trim();
  if (!s) return true;
  if (/^(Language:|Dil:|Sprache:|Copied\b|Buffering\b|Searching\b|Loading\b|Fetching\b|Scanning\b|Waking\b|Connecting\b|Opening\b|Reverting last\b)/i.test(s) && /(\.\.\.|…)$/.test(s)) {
    return true;
  }
  if (/^(Language:|Dil:|Sprache:|Copied link|Copied message)/i.test(s)) return true;
  return false;
}

// Unified feedback engine: updates inline TopBar ticker + Activity Log + Applied Feed + rich toggleable pop-ups!
export function notify(msg, isErr = false, opts = {}) {
  if (!msg) return;
  const rawMsg = String(msg || '');
  const rawClean = rawMsg.length > 220 ? rawMsg.slice(0, 220) + '…' : rawMsg;
  const cat = opts.category || inferNotifyCategory(rawMsg, isErr);
  const trivial = isTrivialUiNotice(rawMsg, isErr, opts);
  const translated = String(translatePhrase(rawMsg) || rawMsg);
  const clean = translated.length > 260 ? translated.slice(0, 260) + '…' : translated;
  const rawTitle = opts.title || (isErr ? 'Action Error' : 'Action Applied');
  const cleanTitle = String(translatePhrase(String(rawTitle)) || rawTitle);

  store.inlineStatus = {
    text: clean,
    isError: !!isErr,
    updatedAt: new Date().toLocaleTimeString()
  };
  logActivity(isErr ? 'Error' : 'Notice', clean, '', !!isErr);

  // Deduplicate only when the latest event has the exact same title or summary within 800ms
  const nowMs = Date.now();
  const latest = store.liveEvents[0];
  if (
    latest &&
    (nowMs - Number(latest.unixMs || 0)) < 800 &&
    (latest.title === clean || latest.summary === clean || latest.title === rawClean || latest.summary === rawClean) &&
    !isErr &&
    !opts.force
  ) {
    return;
  }

  const ev = {
    id: 'ui_' + nowMs + '_' + Math.random().toString(36).slice(2, 6),
    timestamp: nowTimeStr(),
    fullTimestamp: new Date().toLocaleString(),
    unixMs: nowMs,
    category: cat,
    severity: isErr ? 'error' : (opts.severity || 'success'),
    title: cleanTitle,
    summary: clean,
    beforeValue: opts.beforeValue ? String(translatePhrase(String(opts.beforeValue))) : '',
    afterValue: opts.afterValue ? String(translatePhrase(String(opts.afterValue))) : '',
    details: Array.isArray(opts.details) ? opts.details.map(d => translatePhrase(String(d || ''))) : [],
    refreshTargets: opts.refreshTargets || [],
    jumpTarget: opts.jumpTarget || null,
    undo: opts.undo || null,
    source: opts.source || 'UI'
  };

  if (!trivial) {
    store.liveEvents.unshift(ev);
    if (store.liveEvents.length > 250) store.liveEvents.length = 250;
    if (!store.eventDrawerOpen) store.unreadEventCount++;
  }

  const mode = store.notifState?.uiMode || 'rich_popup';
  const masterOn = store.notifState?.popupsMasterEnabled !== false && !store.notifState?.globalSilenceActive;
  if (mode === 'rich_popup' && masterOn) {
    pushLivePopup(ev);
    return;
  }

  const shouldShowPill = mode === 'minimal_toast' || (mode === 'errors_only' && isErr);
  if (shouldShowPill && masterOn && isPopupCategoryAllowed(cat, isErr)) {
    const id = nowMs + Math.random();
    store.toasts.push({ id, text: clean, isErr });
    setTimeout(() => {
      const idx = store.toasts.findIndex(t => t.id === id);
      if (idx >= 0) store.toasts.splice(idx, 1);
    }, 1700);
  }
}

export function sendHostMsg(msg) {
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.postMessage(msg);
  } else if (msg === 'QUIT_APP') {
    window.close();
  }
}

export function setAmbientAura(url) {
  store.ambientAuraUrl = url || '';
}

export function matchPctForMode(item) {
  if (!item) return 0;
  if (store.tasteMode === 'wife' && item.wifeMatchPct > 0) return item.wifeMatchPct;
  if (store.tasteMode === 'husband' && item.husbandMatchPct > 0) return item.husbandMatchPct;
  return item.coupleMatchPct || item.matchPct || 0;
}

const LEGACY_TAB_REDIRECTS = {
  'tab-coop': { tab: 'tab-games', scope: 'gamesHub', key: 'section', val: 'coop' },
  'tab-vortex': { tab: 'tab-games', scope: 'gamesHub', key: 'section', val: 'mods' },
  'tab-GamesBatch': { tab: 'tab-games', scope: 'gamesHub', key: 'section', val: 'mods' },
  'tab-batch-tweaks': { tab: 'tab-games', scope: 'gamesHub', key: 'section', val: 'mods' },
  'tab-hydra': { tab: 'tab-games', scope: 'gamesHub', key: 'section', val: 'saves' },
  'tab-system': { tab: 'tab-setup', scope: 'setupHub', key: 'section', val: 'companions' },
  'tab-automations': { tab: 'tab-customize', scope: 'customizeHub', key: 'section', val: 'automations' },
  'tab-safety': { tab: 'tab-doctor', scope: 'doctorHub', key: 'section', val: 'rollback' },
  'tab-tools': { tab: 'tab-manual', scope: 'manualHub', key: 'section', val: 'directory' },
  'tab-metadata': { tab: 'tab-setup', scope: 'setupHub', key: 'section', val: 'connections' }
};

function resolveLegacySystemNavigation(tab, subTab) {
  if (tab !== 'tab-system') return { tab, subTab };
  const s = String(subTab || '').trim().toLowerCase();
  if (['customize', 'buttons', 'appearance'].includes(s)) return { tab: 'tab-customize', subTab: 'appearance' };
  if (['ecosystem', 'profile', 'profiles', 'sounds', 'profiles_sounds'].includes(s)) return { tab: 'tab-customize', subTab: 'profiles_sounds' };
  if (['hotkeys', 'remote', 'voice', 'hotkeys_remote'].includes(s)) return { tab: 'tab-customize', subTab: 'hotkeys_remote' };
  if (['automations', 'tweaks', 'rules'].includes(s)) return { tab: 'tab-customize', subTab: 'automations' };
  if (['doctor', 'bist', 'crashes', 'workbench'].includes(s)) return { tab: 'tab-doctor', subTab: 'doctor' };
  if (['telemetry'].includes(s)) return { tab: 'tab-doctor', subTab: 'telemetry' };
  if (['safety', 'rollback', 'ledger'].includes(s)) return { tab: 'tab-doctor', subTab: 'rollback' };
  if (['updates', 'updater'].includes(s)) return { tab: 'tab-doctor', subTab: 'updater' };
  if (['tools', 'encyclopedia', 'directory'].includes(s)) return { tab: 'tab-manual', subTab: 'directory' };
  if (['metadata', 'links', 'connections', 'wave5'].includes(s)) return { tab: 'tab-setup', subTab: 'connections' };
  if (['portability', 'wave7'].includes(s)) return { tab: 'tab-setup', subTab: 'portability' };
  if (['wave6', 'open_media'].includes(s)) return { tab: 'tab-downloads', subTab: 'open_media' };
  return { tab: 'tab-setup', subTab: 'companions' };
}

export function navigateToFeature(target) {
  if (!target) return;
  if (typeof target === 'string') {
    switchTab(target);
    return;
  }
  let { tab, subTab, modal, modalTab, gameId } = target;
  const resolved = resolveLegacySystemNavigation(tab, subTab);
  tab = resolved.tab;
  subTab = resolved.subTab;

  if (modal === 'layout') {
    store.layoutPopoverOpen = true;
    return;
  }
  if (modal === 'wizard') {
    store.firstRunWizardOpen = true;
    return;
  }
  if (tab === 'tab-games' && subTab) {
    const s = String(subTab).trim().toLowerCase();
    if (s === 'batch' || s === 'tweaks') {
      setViewPref('gamesHub', 'section', 'mods');
      setViewPref('gamesHub', 'modsMode', 'tweaks');
      subTab = 'mods';
    } else if (s === 'vortex') {
      setViewPref('gamesHub', 'section', 'mods');
      setViewPref('gamesHub', 'modsMode', 'vortex');
      subTab = 'mods';
    } else if (s === 'workshop') {
      setViewPref('gamesHub', 'section', 'mods');
      setViewPref('gamesHub', 'modsMode', 'workshop');
      subTab = 'mods';
    } else if (s === 'launchers' || s === 'emulators' || s === 'sources') {
      setViewPref('gamesHub', 'section', 'saves');
      setViewPref('gamesHub', 'savesMode', s);
      subTab = 'saves';
    } else if (s === 'radar' || s === 'deals') {
      setViewPref('gamesHub', 'section', 'discover');
      setViewPref('gamesHub', 'discoverMode', s);
      subTab = 'discover';
    } else if (s === 'multiplayer') {
      setViewPref('gamesHub', 'section', 'coop');
      setViewPref('gamesHub', 'coopSubMode', 'multiplayer');
      subTab = 'coop';
    } else {
      setViewPref('gamesHub', 'section', subTab);
    }
  } else if (tab === 'tab-cinema' && subTab) setViewPref('cinema', 'subTab', subTab);
  else if (tab === 'tab-tvseries' && subTab) setViewPref('tvhub', 'subTab', subTab);
  else if (tab === 'tab-music' && subTab) setViewPref('music', 'subTab', subTab);
  else if (tab === 'tab-brain' && subTab) setViewPref('brain', 'subTab', subTab);
  else if (tab === 'tab-collections' && subTab) setViewPref('collectionsHub', 'viewSection', subTab);
  else if (tab === 'tab-cleanup' && subTab) setViewPref('cleanupHub', 'section', subTab);
  else if (tab === 'tab-perf' && subTab) setViewPref('perfHub', 'section', subTab === 'firmware' ? 'live' : subTab);
  else if (tab === 'tab-friends' && subTab) setViewPref('friendsHub', 'section', subTab);
  else if (tab === 'tab-downloads' && subTab) setViewPref('downloadsHub', 'section', subTab);
  else if (tab === 'tab-setup' && subTab) setViewPref('setupHub', 'section', subTab);
  else if (tab === 'tab-customize' && subTab) setViewPref('customizeHub', 'section', subTab);
  else if (tab === 'tab-doctor' && subTab) setViewPref('doctorHub', 'section', subTab);
  else if (tab === 'tab-manual' && subTab) setViewPref('manualHub', 'section', subTab);

  if (subTab || gameId) {
    store.pendingNav = { tab, subTab: subTab || '', gameId: gameId || '', ts: Date.now() };
  }

  if (tab) switchTab(tab);
  if (modal === 'steamParity') openSteamParityModal(modalTab || 'recording', gameId || '');
  else if (modal === 'updates') openUpdatesModal(modalTab || 'scanner', gameId || '');
  else if (modal === 'dlc') openDlcModal(modalTab || 'free-dlcs', gameId || '');
  else if (modal === 'playnite') openPlayniteModal(modalTab || 'add');
  else if (modal === 'hydra') openHydraModal(modalTab || 'sources');
}

export function openWatchOrPlayTogether(kind, item) {
  if (!item) return;
  store.gameStudioId = null;
  store.filmDossierId = null;
  store.partyPrefill = {
    kind, // 'game' | 'film' | 'tv'
    id: String(item.id || ''),
    title: item.name || item.title || 'Media',
    filePath: item.filePath || ''
  };
  setViewPref('friendsHub', 'section', kind === 'game' ? 'games' : 'watch');
  switchTab('tab-friends');
}

let _pendingTransitionTab = '';

function shouldUseTabViewTransition() {
  return typeof document !== 'undefined'
    && typeof document.startViewTransition === 'function'
    && !document.hidden
    && typeof window !== 'undefined'
    && !window.matchMedia?.('(prefers-reduced-motion: reduce)')?.matches
    && !(typeof navigator !== 'undefined' && navigator.webdriver);
}

function commitActiveTab(nextTab) {
  if (shouldUseTabViewTransition()) {
    try {
      _pendingTransitionTab = nextTab;
      const vt = document.startViewTransition(() => {
        _pendingTransitionTab = '';
        store.activeTab = nextTab;
      });
      vt?.finished?.finally?.(() => {
        if (_pendingTransitionTab === nextTab) _pendingTransitionTab = '';
      });
      return;
    } catch {
      _pendingTransitionTab = '';
    }
  }
  store.activeTab = nextTab;
}

export function switchTab(tabId, opts = {}) {
  if (!tabId) return;
  const redir = LEGACY_TAB_REDIRECTS[tabId];
  if (redir) {
    setViewPref(redir.scope, redir.key, redir.val);
    tabId = redir.tab;
  }
  if (opts.fromHistory) {
    commitActiveTab(tabId);
    logActivity('Nav', `Opened ${TAB_TITLES[tabId] || tabId}`);
    return;
  }
  const currentEffectiveTab = _pendingTransitionTab || store.activeTab;
  if (currentEffectiveTab === tabId) {
    if (redir) logActivity('Nav', `Opened ${TAB_TITLES[tabId] || tabId} (${redir.val})`);
    return;
  }
  // Truncate forward stack when navigating to a new page after going Back
  if (store.navIndex < store.navHistory.length - 1) {
    store.navHistory.splice(store.navIndex + 1);
  }
  store.navHistory.push(tabId);
  if (store.navHistory.length > 50) {
    store.navHistory.shift();
  }
  store.navIndex = store.navHistory.length - 1;
  commitActiveTab(tabId);
  logActivity('Nav', `Opened ${TAB_TITLES[tabId] || tabId}`);
}

export function canGoBack() {
  return store.navIndex > 0;
}

export function canGoForward() {
  return store.navIndex < store.navHistory.length - 1;
}

export function goBack() {
  if (store.navIndex <= 0) return;
  store.navIndex--;
  const targetTab = store.navHistory[store.navIndex];
  commitActiveTab(targetTab);
  logActivity('Nav', `Back to ${TAB_TITLES[targetTab] || targetTab}`);
}

export function goForward() {
  if (store.navIndex >= store.navHistory.length - 1) return;
  store.navIndex++;
  const targetTab = store.navHistory[store.navIndex];
  commitActiveTab(targetTab);
  logActivity('Nav', `Forward to ${TAB_TITLES[targetTab] || targetTab}`);
}

export function gameCoverUrl(g, kind = 'cover') {
  const p = new URLSearchParams({
    id: g.id || '',
    playniteId: g.playniteId || '',
    steamAppId: g.steamAppId || '',
    storeGameId: g.storeGameId || '',
    source: g.source || '',
    kind,
    title: g.name || 'Game',
    token: TOKEN
  });
  if (g.hasCustomArt) p.set('rev', String(store.artCacheRev || 1));
  return `/api/games/art?${p.toString()}`;
}

export function openPlayniteModal(tab = 'add', prefillPath = '', prefillName = '') {
  store.playniteModal = { open: true, tab, prefillPath, prefillName };
}

export function openHydraModal(tab = 'sources', prefillUri = '', prefillTitle = '') {
  store.hydraModal = { open: true, tab, prefillUri, prefillTitle };
}

export function openDlcModal(tab = 'free-dlcs', prefillGameId = '') {
  store.dlcModalTab = tab;
  store.dlcModalGameId = prefillGameId;
  store.dlcModal = { open: true, tab, prefillGameId };
}

export function openUpdatesModal(tab = 'scanner', prefillGameId = '') {
  store.updatesModal = { open: true, tab, prefillGameId };
}

export function openSteamParityModal(tab = 'recording', prefillGameId = '') {
  store.steamParityModal = { open: true, tab, prefillGameId };
}

export function applyInjectedCustomCss(cssText = '') {
  if (typeof document === 'undefined') return;
  let el = document.getElementById('ucc-custom-css-theme');
  if (!cssText || !cssText.trim()) {
    if (el) el.remove();
    return;
  }
  if (!el) {
    el = document.createElement('style');
    el.id = 'ucc-custom-css-theme';
    document.head.appendChild(el);
  }
  el.textContent = cssText;
}

export async function loadCustomCssTheme() {
  try {
    const r = await api('/api/hydra-parity/themes');
    if (r?.ok) applyInjectedCustomCss(r.effectiveCss || '');
  } catch {}
}

export function fallbackGameSvgUrl(title, source = '') {
  const p = new URLSearchParams({
    title: title || 'Game',
    source: source || 'ULTIMATE LIBRARY',
    svgOnly: '1',
    token: TOKEN
  });
  return `/api/games/art?${p.toString()}`;
}

export async function installOwnedGame(g) {
  if (!g) return;
  notify(`Starting ${g.source || 'Store'} installer for ${g.name}...`);
  const r = await api('/api/games/action', {
    action: 'installGame',
    id: g.id,
    name: g.name,
    source: g.source || 'PC',
    steamAppId: g.steamAppId || '',
    storeGameId: g.storeGameId || '',
    playniteId: g.playniteId || ''
  });
  if (r?.fallbackToHydra) {
    await jumpToHydraDownload(r.fallbackQuery || g.name);
    notify(r.message || `Opened Built-In 24-Source Downloader for ${g.name}!`, false);
    return;
  }
  notify(r?.message || 'Triggered game installer.', !r?.ok);
  if (r?.ok) {
    pollDownloadsBadge().catch(() => {});
    setTimeout(() => { pollDownloadsBadge().catch(() => {}); }, 2500);
  }
}

export async function jumpToHydraDownload(title) {
  if (!title) return;
  store.gameStudioId = null;
  store.omniboxOpen = false;
  store.discoverCache.gameQuery = title;
  setViewPref('discover', 'gameQuery', title);
  setViewPref('gamesHub', 'discoverMode', 'catalog');
  navigateToFeature({ tab: 'tab-games', subTab: 'discover' });
  notify(`Searching Hydra + Custom JSON download sources for '${title}'...`);
  const r = await api(`/api/hydra/search?q=${encodeURIComponent(title)}&take=24`);
  if (r.ok) store.hydraItems = freezeCatalogItemsRaw(r.items || []);
}

export function stripApiSessionToken(url) {
  const s = String(url || '');
  if (!s.startsWith('/api/')) return s;
  return s
    .replace(/([?&])token=[^&#]*(&?)/gi, (_, p1, p2) => (p1 === '?' && p2 === '&' ? '?' : p2 ? p1 : ''))
    .replace(/[?&]$/, '');
}

export function resolveApiMediaUrl(url) {
  const s = String(url || '');
  if (!s) return '';
  if (!s.startsWith('/api/')) return s;
  const clean = stripApiSessionToken(s);
  return `${clean}${clean.includes('?') ? '&' : '?'}token=${encodeURIComponent(TOKEN)}`;
}

export function filmPosterUrl(f) {
  return `/api/cinema/poster/${encodeURIComponent(f.id)}?token=${encodeURIComponent(TOKEN)}`;
}

export function ostCoverUrl(albumId) {
  return `/api/music/cover/${encodeURIComponent(albumId)}?token=${encodeURIComponent(TOKEN)}`;
}

export function universalStreamUrl(trackId) {
  return `/api/music/universal/stream/${encodeURIComponent(trackId)}?token=${encodeURIComponent(TOKEN)}`;
}

export function universalCoverUrl(trackId) {
  return `/api/music/universal/cover/${encodeURIComponent(trackId)}?token=${encodeURIComponent(TOKEN)}`;
}

export function universalOnlineStreamUrl(queryOrUrl) {
  return `/api/music/universal/online-stream?q=${encodeURIComponent(queryOrUrl || '')}&token=${encodeURIComponent(TOKEN)}`;
}

export function universalFileStreamUrl(filePath) {
  return `/api/music/universal/file-stream?path=${encodeURIComponent(filePath || '')}&token=${encodeURIComponent(TOKEN)}`;
}

export async function loadCollections() {
  try {
    const r = await api('/api/collections');
    if (r?.ok) {
      store.collectionsData = {
        collections: r.collections || [],
        labels: r.labels || [],
        itemLabels: r.itemLabels || {}
      };
    }
  } catch {}
}

export async function loadTvSeries(rescan = false) {
  try {
    const r = await api(`/api/tvseries/list?rescan=${rescan ? '1' : '0'}`);
    if (r?.ok) {
      store.tvSeries = freezeCatalogSubtreesRaw(r.series || []);
    }
  } catch {}
}

export function openCollectionPicker(domain, item) {
  if (!item) return;
  store.collectionModal = {
    open: true,
    domain: domain || 'music',
    item: {
      itemId: String(item.itemId ?? item.id ?? ''),
      experienceKey: item.experienceKey || '',
      title: item.title || item.name || item.albumTitle || 'Untitled',
      subtitle: item.subtitle || item.artist || item.gameName || item.year || '',
      coverUrl: stripApiSessionToken(item.coverUrl || ''),
      source: item.source || domain || 'music',
      queryOrPath: item.queryOrPath || item.sourceUrl || '',
      trackIndex: item.trackIndex ?? -1,
      durationSec: item.durationSec ?? 0
    }
  };
}

export function getItemLabels(domain, itemId) {
  const map = store.collectionsData?.itemLabels || {};
  const key = `${domain}:${itemId}`;
  return map[key] || map[key.toLowerCase()] || [];
}

export function getItemCollections(domain, itemId) {
  const cols = store.collectionsData?.collections || [];
  const sid = String(itemId);
  return cols.filter(c => (c.items || []).some(it => it.domain === domain && String(it.itemId) === sid));
}

export async function loadSavedLibrary() {
  try {
    const r = await api('/api/library/saved');
    if (r?.ok) store.savedLibrary = r.items || [];
  } catch {}
}

export function isInSavedLibrary(domain, id) {
  const sid = String(id ?? '');
  return (store.savedLibrary || []).some(x => x.domain === domain && String(x.id) === sid);
}

export async function addToSavedLibrary(domain, item) {
  if (!item) return { ok: false };
  const payload = {
    domain,
    id: String(item.id ?? item.itemId ?? item.objectId ?? item.imdbId ?? item.title ?? ''),
    title: item.title || item.name || 'Untitled',
    subtitle: item.subtitle || item.artist || '',
    year: String(item.year || ''),
    coverUrl: stripApiSessionToken(item.coverUrl || item.posterUrl || ''),
    source: item.source || '',
    sourceId: String(item.sourceId ?? item.objectId ?? ''),
    sourceUrl: item.sourceUrl || item.trailerUrl || '',
    imdbId: item.imdbId || '',
    rating: Number(item.rating || item.imdbRating || 0),
    metacriticScore: Number(item.metacriticScore || 0),
    genres: Array.isArray(item.genres) ? item.genres : [],
    durationSec: Number(item.durationSec || 0),
    trackCount: Number(item.trackCount || 0),
    isAlbum: !!item.isAlbum
  };
  const r = await api('/api/library/add', payload);
  notify(r?.message || (r?.ok ? 'Added to Library.' : 'Could not add to Library.'), !r?.ok);
  if (r?.ok) await loadSavedLibrary();
  return r;
}

export async function removeFromSavedLibrary(domain, id) {
  const r = await api('/api/library/remove', { domain, id: String(id ?? '') });
  notify(r?.message || (r?.ok ? 'Removed from Library.' : 'Could not remove.'), !r?.ok);
  if (r?.ok) await loadSavedLibrary();
  return r;
}

export async function toggleSavedLibrary(domain, item) {
  const id = String(item?.id ?? item?.itemId ?? item?.objectId ?? item?.imdbId ?? item?.title ?? '');
  if (isInSavedLibrary(domain, id)) return await removeFromSavedLibrary(domain, id);
  return await addToSavedLibrary(domain, item);
}

export async function ensureSavedLibraryOnDownloadStart(domain, item) {
  try {
    if (item && domain) {
      const id = String(item.id ?? item.itemId ?? item.objectId ?? item.imdbId ?? (item.tvMazeId ? `tvmaze_${item.tvMazeId}` : '') ?? item.title ?? item.name ?? '').trim();
      const titleLower = String(item.title || item.name || '').trim().toLowerCase();
      const alreadyLocal =
        (domain === 'film' && store.films.some(f => (item.imdbId && String(f.imdbId || '').toLowerCase() === String(item.imdbId).toLowerCase()) || String(f.title || '').toLowerCase() === titleLower)) ||
        (domain === 'game' && store.games.some(g => String(g.name || '').toLowerCase() === titleLower || (id && String(g.steamAppId || g.id || '') === id))) ||
        (domain === 'tv' && (store.tvSeries || []).some(s => String(s.title || '').toLowerCase() === titleLower || (item.tvMazeId && Number(s.tvMazeId) === Number(item.tvMazeId))));
      if (!alreadyLocal && id && !isInSavedLibrary(domain, id)) {
        const payload = {
          domain,
          id,
          title: item.title || item.name || 'Untitled',
          subtitle: item.subtitle || item.artist || '',
          year: String(item.year || item.releaseYear || ''),
          coverUrl: stripApiSessionToken(item.coverUrl || item.posterUrl || item.headerUrl || ''),
          source: item.source || 'Downloading',
          sourceId: String(item.sourceId ?? item.objectId ?? item.tvMazeId ?? ''),
          sourceUrl: item.sourceUrl || item.trailerUrl || '',
          imdbId: item.imdbId || '',
          rating: Number(item.rating || item.imdbRating || 0),
          metacriticScore: Number(item.metacriticScore || 0),
          genres: Array.isArray(item.genres) ? item.genres : [],
          durationSec: Number(item.durationSec || 0),
          trackCount: Number(item.trackCount || 0),
          isAlbum: !!item.isAlbum
        };
        const r = await api('/api/library/add', payload);
        if (r?.ok) await loadSavedLibrary();
      }
    }
  } catch {}
  pollDownloadsBadge().catch(() => {});
}

export async function loadUniversalMusic(rescan = false) {
  try {
    const r = await api(`/api/music/universal/library${rescan ? '?rescan=1' : ''}`);
    if (r?.ok) store.universalMusicLibrary = r;
  } catch {}
}

export function openExternalUrl(url) {
  if (!url) return;
  api('/api/games/action', { action: 'openUrl', url });
}

export async function refreshLogs() {
  try {
    await _logSendChain;
    const l = await api('/api/logs');
    if (Array.isArray(l)) store.logs = l;
  } catch {}
}

export async function clearLogs() {
  if (_logRefreshTimer) {
    clearTimeout(_logRefreshTimer);
    _logRefreshTimer = null;
  }
  await _logSendChain;
  await fetch('/api/logs/clear', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-UCC-Token': TOKEN },
    body: '{}'
  }).catch(() => {});
  store.logs = [];
}

export async function loadNotifState() {
  try {
    const r = await api('/api/notifications/state');
    if (r) {
      store.notifState = {
        ...store.notifState,
        ...r,
        categories: { ...store.notifState.categories, ...(r.categories || {}) }
      };
    }
  } catch {}
}

export async function updateNotifPolicy(patch) {
  const r = await api('/api/notifications/update', patch);
  if (r.state) {
    store.notifState = {
      ...store.notifState,
      ...r.state,
      categories: { ...store.notifState.categories, ...(r.state.categories || {}) }
    };
  }
  notify(r.message, !r.ok);
}

export async function loadDashboard(forceGpu = false) {
  try {
    store.dash = await api('/api/dashboard' + (forceGpu ? '?forceGpu=1' : ''));
  } catch {}
}

export async function loadOccasions() {
  try {
    store.occasions = await api('/api/occasions');
  } catch {}
}

import { askConfirm as reviewScene } from '../composables/useConfirm';
export async function runOccasion(id) {
  const occ = store.occasions.find(x => x.id === id);
  if (!occ) {notify('Refresh Home to load the scene.',true);return;}
  const plan=occ.steps.filter(x=>x.enabled).map(x=>{
    const action=({gamemode_on:'Review Windows Game Mode manually',oled_1300nit:'Turn off uniform brightness, outer dimming and LED',
      gpu_347w:'Request Tuned GPU profile',audio_solo_71:'Route to headset and request 8 channels at 24 bits'})[x.id];
    return [action||x.label,x.stepType||x.id,x.paramValue].filter(Boolean).join(' · ');
  });
  if(!plan.length){notify('Enable at least one step first.',true);return;}
  if(!await reviewScene([occ.title,...plan,'Some settings affect the whole PC and persist. Undo covers only recorded display, audio and GPU selections. Continue?'].join('\n')))return;
  notify(`Activating ${occ ? occ.title : id}...`);
  const r = await api('/api/occasions/run', { id });
  notify(r.message, !r.ok);
  loadDashboard(false);
  if (r.ok && r.targetTab && r.targetTab !== 'tab-overview') {
    switchTab(r.targetTab);
  }
}

export async function loadGames(force = false) {
  const list = await api('/api/games' + (force ? '?refresh=1' : ''));
  if (Array.isArray(list)) {
    freezeCatalogSubtreesRaw(list);
    for (let i = 0; i < list.length; i++) {
      const g = list[i];
      if (Array.isArray(g.genres)) Object.freeze(g.genres);
      if (Array.isArray(g.tags)) Object.freeze(g.tags);
      if (Array.isArray(g.matchReasons)) Object.freeze(g.matchReasons);
      g._searchBlob = `${g.name || ''} ${g.source || ''} ${(g.genres || []).join(' ')} ${(g.tags || []).join(' ')} ${g.developer || ''} ${g.engine || ''} ${g.dir || ''}`.toLowerCase();
    }
    store.games = list;
    store.gameCatalogReady=true;
  }
}

export async function loadFilms(refresh = false, deepHdd = false) {
  if (deepHdd) notify('Scanning all configured movie drives…');
  const list = await api(`/api/cinema/films?refresh=${refresh ? 1 : 0}&deepHdd=${deepHdd ? 1 : 0}`);
  if (Array.isArray(list)) {
    freezeCatalogSubtreesRaw(list);
    for (let i = 0; i < list.length; i++) {
      const f = list[i];
      if (Array.isArray(f.genres)) Object.freeze(f.genres);
      if (Array.isArray(f.directors)) Object.freeze(f.directors);
      if (Array.isArray(f.stars)) Object.freeze(f.stars);
      if (Array.isArray(f.matchReasons)) Object.freeze(f.matchReasons);
      f._searchBlob = `${f.title || ''} ${f.year || ''} ${(f.genres || []).join(' ')} ${(f.directors || []).join(' ')} ${(f.stars || []).join(' ')} ${f.plot || ''} ${f.filePath || ''}`.toLowerCase();
    }
    store.films = list;
    store.filmCatalogReady=true;
  }
}

export async function loadMusicOverview(refresh = false) {
  store.musicOverview = await api('/api/music/overview' + (refresh ? '?refresh=1' : ''));
}

export async function loadBrainDashboard() {
  const b = await api('/api/intelligence/dashboard');
  if (b && typeof b === 'object') {
    // Keep b.weights reactive for slider bindings while marking read-only analytical subtrees raw
    if (b.summary && typeof b.summary === 'object' && !Object.isFrozen(b.summary)) markRaw(b.summary);
    if (b.dna && typeof b.dna === 'object' && !Object.isFrozen(b.dna)) markRaw(b.dna);
    if (Array.isArray(b.topUnplayedGems)) freezeCatalogItemsRaw(b.topUnplayedGems);
    if (Array.isArray(b.topFilms)) freezeCatalogItemsRaw(b.topFilms);
  }
  store.brainData = b;
}

export async function castMediaToSmartTv(filePath, title = '', kind = 'video', tvId = null) {
  if (!filePath) {
    notify('No local media file path to stream.', true);
    return null;
  }
  if (store.smartTvCastBusy) {
    notify('Smart TV wireless stream connection is already in progress…');
    return null;
  }
  store.smartTvCastBusy = true;
  try {
    notify(`Connecting wireless stream for '${title || 'Media'}' to Smart TV...`);
    const r = await api('/api/smart-tv/cast', { filePath, title, kind, tvId });
    notify(r?.message || 'Wireless stream ready.', !r?.ok);
    return r;
  } finally {
    store.smartTvCastBusy = false;
  }
}

export async function sysToggle(feature, extra = {}) {
  const r = await api('/api/system/toggle', { feature, ...extra });
  if (feature === 'switchDisplay' && r?.ok) {
    if (String(r.mode || '').toLowerCase() === 'desk') {
      if (store.tvMode && store.dash?.profile?.autoCloseTvConsoleOnDeskSwitch !== false) {
        store.tvMode = false;
      }
      store.layoutPopoverOpen = false;
    }
    window.dispatchEvent(new CustomEvent('ucc-refresh-displays', { detail: r }));
  }
  notify(r.message, !r.ok);
  loadDashboard(false);
  return r;
}

export async function launchTool(tool) {
  if (tool === 'verifyAfterBios') {
    navigateToFeature({ tab: 'tab-perf', subTab: 'firmware' });
    return;
  }
  notify(`Running ${tool}...`);
  const r = await api('/api/tools/launch', { tool });
  notify(r.message, !r.ok);
  if (tool === 'scanNewGamesNow') loadGames(true);
  if (tool.startsWith('llama')) setTimeout(() => loadDashboard(false), 1200);
}

export async function setItemProgress(domain, id, status, rating, genres = []) {
  const r = await api('/api/intelligence/progress', { domain, id, status, rating, genres });
  notify(r.message, !r.ok);
  if (domain === 'game') await loadGames(false);
  if (domain === 'film') await loadFilms(false, false);
  api('/api/quick-hub').then(q => { if (q) store.quickHub = q; }).catch(() => {});
  if (store.activeTab === 'tab-brain') loadBrainDashboard();
}

export async function refreshItemMetacritic(domain, id, title, imdbId = null) {
  notify(`Fetching live Metacritic Metascore for ${title}...`);
  const r = await api('/api/metacritic/refresh', { domain, id, title, imdbId });
  notify(r.message, !r.ok);
  if (r.ok) {
    if (domain === 'game') await loadGames(true);
    if (domain === 'film') await loadFilms(false, false);
  }
}

// --- AUTOMATIC OPTIMAL SETTINGS STUDIO & 1-CLICK AUTO-TUNE LAUNCHER ---
export async function openAutoTuneModal(domain, item) {
  const eng = item.engine && String(item.engine).toLowerCase() !== 'unknown' ? item.engine : 'PC';
  store.autoTuneModal = {
    open: true,
    domain,
    title: item.name || item.title || item.albumTitle || 'Item',
    subtitle: domain === 'game' ? `${eng} • ${item.hdrStatus || 'SDR'}`
      : domain === 'film' ? `${item.year || ''} • ${item.is4K ? '4K UHD' : 'HD'} ${item.isHdrOrDoVi ? 'HDR/DoVi' : ''}`
      : domain === 'tv' ? `${item.year || ''} • TV Series${item.episodeCode ? ' • ' + item.episodeCode : ''}`
      : `${item.primaryFormat || 'Hi-Res Audio'}`,
    loading: true,
    recipe: null,
    matrix: null,
    matrixLoading: true
  };

  try {
    let recipe;
    if (domain === 'game') {
      recipe = await api(`/api/autotune/game?id=${encodeURIComponent(item.id)}`);
    } else if (domain === 'film') {
      recipe = await api(`/api/autotune/film?id=${encodeURIComponent(item.id)}`);
    } else if (domain === 'tv') {
      const q = new URLSearchParams({
        id: item.id,
        title: item.title || item.name || '',
        year: String(item.year || ''),
        genres: Array.isArray(item.genres) ? item.genres.join(', ') : (item.genres || '')
      });
      recipe = await api(`/api/autotune/tv?${q.toString()}`);
      if (recipe) {
        if (item.episodeCode) recipe.episodeCode = item.episodeCode;
        if (item.filePath) recipe.filePath = item.filePath;
      }
    } else {
      const q = new URLSearchParams({
        id: item.id,
        title: `${item.gameName || ''} ${item.albumTitle || item.name || ''}`,
        genre: item.artistsPreview || item.primaryFormat || '',
        lossless: item.isLossless === false ? '0' : '1'
      });
      recipe = await api(`/api/autotune/music?${q.toString()}`);
    }
    store.autoTuneModal.recipe = recipe;
  } catch (err) {
    notify(`Could not load Auto-Tune recipe: ${err?.message || err}`, true);
  } finally {
    store.autoTuneModal.loading = false;
  }

  try {
    const mq = new URLSearchParams({
      domain,
      id: String(item.id || ''),
      title: String(item.name || item.title || item.albumTitle || '')
    });
    const mx = await api(`/api/autotune/experience-matrix?${mq.toString()}`);
    if (mx?.ok) store.autoTuneModal.matrix = mx;
  } catch {} finally {
    store.autoTuneModal.matrixLoading = false;
  }
}

// Ordinary Play honors the Experience profile. Machine-wide recipes are
// available separately in their preview, never as a side effect of Play.
const pendingLaunches = new Set();
export async function quickAutoTuneAndLaunch(domain, item) {
  if (!item?.id || !['game', 'film', 'tv'].includes(domain)) return;
  const key = [domain, item.id, item.episodeCode || ''].join('|');
  if (pendingLaunches.has(key)) return;
  pendingLaunches.add(key);
  try {
    const result = await api('/api/library/play', {
      kind: domain, id: String(item.id), episodeCode: item.episodeCode || undefined,
      subLang: item.launchSubLang || undefined, audioLang: item.launchAudioLang || undefined,
      secondarySubLang: item.secondarySubLang || undefined,
      experienceKey:item.experienceKey||undefined, stamp:item.stamp||undefined, measureWithMpv:item.measureWithMpv===true||undefined
    });
    notify(result?.message || (result?.ok ? 'Playback requested.' : 'Launch failed.'), !result?.ok);
    if (domain === 'game' && result?.ok) loadDashboard(false);
    return result;
  } catch (err) {
    notify('Launch failed. ' + (err?.message || err), true);
  } finally {
    pendingLaunches.delete(key);
  }
}

export async function runAskGameCheck(name = '', steamAppId = '') {
  const clean = String(name || '').trim();
  store.gameStudioId = null;
  store.omniboxOpen = false;
  store.assistantPrefill = clean
    ? `Check PC, 4K HDR, FPS, upscaler & co-op readiness on my rig for ${clean}${steamAppId ? ` (Steam AppID ${steamAppId})` : ''}`
    : '';
  switchTab('tab-assistant');
}

export async function pollDownloadsBadge() {
  try {
    const prevCount = Number(store.activeDownloadsCount || 0);
    const [dRes, mRes, uRes] = await Promise.allSettled([
      api('/api/downloads/status'),
      api('/api/music/universal/downloads'),
      api('/api/updates/dashboard')
    ]);
    const d = dRes.status === 'fulfilled' ? dRes.value : null;
    const m = mRes.status === 'fulfilled' ? mRes.value : null;
    const upd = uRes.status === 'fulfilled' ? uRes.value : null;
    if (d?.ok) store.downloadsStatus = d;
    if (m?.ok) store.musicDownloads = m.jobs || [];
    if (upd?.ok || Array.isArray(upd?.activeUpgradeJobs)) store.activeUpgradeJobs = upd.activeUpgradeJobs || [];
    const musicAct = Number(m?.activeCount || 0);
    const directAct = (d?.directDownloads || []).filter(x => String(x.state || '').toLowerCase() === 'downloading').length;
    const steamAct = (d?.steam?.activeDownloads || []).length;
    const hydraAct = (d?.hydraJobs || []).filter(j => !['Completed', 'Error', 'Cancelled', 'ReadyToInstallSetup'].includes(j.status || '')).length;
    const qbitAct = (d?.qbittorrent?.items || []).filter(t => (t.pct || 0) < 100 && !t.isPaused && !String(t.state || '').toLowerCase().includes('paused') && !String(t.state || '').toLowerCase().includes('stopped')).length;
    const patchAct = (store.activeUpgradeJobs || []).filter(j => !j.done && !j.failed && !j.cancelled && !j.finishedAt && !j.isError && !j.linkedHydraJobId).length;
    const nextCount = musicAct + directAct + steamAct + hydraAct + qbitAct + patchAct;
    store.activeDownloadsCount = nextCount;
    if (prevCount > 0 && nextCount < prevCount) {
      loadGames(true).catch(() => {});
      loadFilms(true, false).catch(() => {});
      loadTvSeries(true).catch(() => {});
      loadUniversalMusic(true).catch(() => {});
      window.dispatchEvent(new CustomEvent('ucc-refresh-tv'));
    }
  } catch {}
}

function normalizeDlMatchText(raw) {
  return String(raw || '')
    .toLowerCase()
    .replace(/\b(2160p|1080p|720p|480p|4k|uhd|hdr|hdr10|dovi|bluray|blu-ray|bdrip|remux|webrip|web-dl|hdtv|amzn|nf|dsnp|atvp|x264|x265|hevc|h264|h265|10bit|aac|ddp5|atmos|dts|repack|fitgirl|dodi|steamrip|gog|elamigos|portable|complete|proper|extended|multi\d+)\b/gi, ' ')
    .replace(/\bs\d{1,2}(?:e\d{1,3})?\b|\bseason\s*\d{1,2}\b/gi, ' ')
    .replace(/\(\s*(19|20)\d{2}\s*\)|\[\s*(19|20)\d{2}\s*\]/g, ' ')
    .replace(/\.(mkv|mp4|avi|zip|7z|rar|iso|flac|mp3|m4a|opus|ogg|wav)\b/gi, ' ')
    .replace(/[^a-z0-9\u00c0-\u024f]+/gi, ' ')
    .trim();
}

export function cleanReleaseTitleForDisplay(raw) {
  const src = String(raw || '').trim();
  if (!src) return { title: 'Downloading Item', year: '', seasonTag: '' };
  const noExt = src.replace(/\.(mkv|mp4|avi|zip|7z|rar|iso|torrent|flac|mp3|m4a|opus|ogg|wav)$/i, '');
  const seasonMatch = noExt.match(/\b(S\d{1,2}(?:E\d{1,3})?|Season[\s._-]*\d{1,2})\b/i);
  const seasonTag = seasonMatch ? seasonMatch[1].replace(/[._-]+/g, ' ').toUpperCase() : '';

  let year = '';
  const tokens = noExt.split(/[\s._-]+/).filter(Boolean);
  const stopRe = /^(2160p|1080p|720p|480p|4k|uhd|hdr|hdr10|dovi|bluray|bdrip|remux|webrip|web-dl|hdtv|x264|x265|hevc|h264|h265|repack|fitgirl|dodi|steamrip|elamigos|multi\d+|s\d{1,2}(?:e\d{1,3})?|season|complete)$/i;
  const kept = [];
  for (let i = 0; i < tokens.length; i++) {
    const tok = tokens[i].replace(/^[([{]+|[)\]}]+$/g, '');
    if (!tok) continue;
    if (/^(19\d{2}|20[0-2]\d|2030)$/.test(tok) && i >= 1) {
      year = tok;
      break;
    }
    if (stopRe.test(tok) && kept.length >= 1) break;
    if (/^v?\d+\.\d+(?:\.\d+)*$/i.test(tok) && kept.length >= 1) break;
    kept.push(tok);
  }
  const joined = (kept.length ? kept.join(' ') : noExt.replace(/[._]+/g, ' ')).replace(/\s+/g, ' ').trim();
  return {
    title: joined || src,
    year,
    seasonTag
  };
}

function inferDownloadDomain(rawTitle, rawPath = '', explicitDomain = '') {
  const exp = String(explicitDomain || '').toLowerCase().trim();
  if (['game', 'film', 'tv', 'music'].includes(exp)) return exp;
  const title = String(rawTitle || '');
  const pathStr = String(rawPath || '');
  if (/\.(flac|mp3|m4a|opus|ogg|wav|alac|aiff)$/i.test(title) || /[\\/]music([\\/]|$)/i.test(pathStr)) return 'music';
  if (/\bS\d{1,2}(?:E\d{1,3})?\b|\bSeason[\s._-]*\d{1,2}\b|\bComplete[\s._-]+Series\b/i.test(title) || /[\\/](tv|series|shows)([\\/]|$)/i.test(pathStr)) return 'tv';
  if (/\b(2160p|1080p|720p|4K|UHD|BluRay|BDRip|REMUX|WEB-DL|WEBRip|HDTV|YTS|AMZN)\b/i.test(title) || /\.(mkv|mp4|avi)$/i.test(title) || /[\\/](films|movies|cinema)([\\/]|$)/i.test(pathStr)) return 'film';
  return 'game';
}

function dlTextContainsTitle(candidateRaw, targetNorm, yearStr = '') {
  if (!targetNorm || targetNorm.length < 2) return false;
  const candNorm = normalizeDlMatchText(candidateRaw);
  if (!candNorm) return false;
  if (candNorm !== targetNorm) {
    const paddedCand = ` ${candNorm} `;
    const paddedTgt = ` ${targetNorm} `;
    if (!paddedCand.includes(paddedTgt) && !(candNorm.length >= 4 && paddedTgt.includes(paddedCand))) return false;
  }
  if (yearStr && /^(19\d{2}|20[0-2]\d|2030)$/.test(yearStr)) {
    const yrMatch = String(candidateRaw || '').match(/\b(19\d{2}|20[0-2]\d|2030)\b/);
    if (yrMatch && yrMatch[1] !== yearStr) return false;
  }
  return true;
}

export function getAllNormalizedActiveDownloads() {
  const out = [];
  const d = store.downloadsStatus;

  if (d) {
    for (const st of (d.steam?.activeDownloads || [])) {
      out.push({
        uid: `steam_${st.appId || st.name}`,
        domain: 'game',
        appId: String(st.appId || '').trim(),
        rawTitle: String(st.name || 'Steam Download'),
        engine: 'Steam',
        state: 'downloading',
        pct: Math.max(0, Math.min(100, Math.round(Number(st.progressPct ?? st.pct ?? 0)))),
        speedText: st.speedText || ''
      });
    }

    for (const upg of (store.activeUpgradeJobs || [])) {
      if (upg.done || upg.failed || upg.cancelled || upg.finishedAt || upg.isError || upg.linkedHydraJobId) continue;
      out.push({
        uid: `upg_${upg.id || upg.gameName}`,
        domain: 'game',
        gameId: String(upg.gameId || ''),
        rawTitle: String(upg.gameName || 'Game Patch'),
        engine: 'Patch',
        state: 'downloading',
        pct: Math.max(0, Math.min(100, Math.round(Number(upg.progressPct || 0)))),
        speedText: upg.phase || ''
      });
    }

    for (const h of (d.hydraJobs || [])) {
      const st = String(h.status || '').toLowerCase();
      if (['completed', 'error', 'cancelled', 'readytoinstallsetup'].includes(st)) continue;
      const rawTitle = String(h.gameTitle || h.fileName || 'Download');
      const rawPath = String(h.targetPath || h.saveDir || '');
      const dom = inferDownloadDomain(rawTitle, rawPath, h.domain);
      out.push({
        uid: `hydra_${h.id || rawTitle}`,
        domain: dom,
        rawTitle,
        engine: h.kind === 'monotorrent' ? 'Torrent' : (h.kind === 'legendary' ? 'Epic' : 'Hydra'),
        state: st === 'paused' || st === 'passwordrequired' ? 'paused' : 'downloading',
        pct: Math.max(0, Math.min(100, Math.round(Number(h.progressPct || 0)))),
        speedText: Number(h.speedMbps || 0) > 0 ? `${h.speedMbps} MB/s` : ''
      });
    }

    for (const dir of (d.directDownloads || [])) {
      const st = String(dir.state || '').toLowerCase();
      if (!['downloading', 'queued', 'paused'].includes(st)) continue;
      const rawTitle = String(dir.title || dir.fileName || 'Direct Download');
      const dom = inferDownloadDomain(rawTitle, dir.savePath || '', dir.domain);
      out.push({
        uid: `dir_${dir.id || rawTitle}`,
        domain: dom,
        rawTitle,
        engine: 'HTTP',
        state: st === 'paused' ? 'paused' : 'downloading',
        pct: Math.max(0, Math.min(100, Math.round(Number(dir.pct || 0)))),
        speedText: Number(dir.speedMbps || 0) > 0 ? `${dir.speedMbps} MB/s` : ''
      });
    }

    for (const qb of (d.qbittorrent?.items || [])) {
      const pct = Number(qb.pct || 0);
      if (pct >= 100) continue;
      const stStr = String(qb.state || '').toLowerCase();
      const isPaused = !!qb.isPaused || stStr.includes('paused') || stStr.includes('stopped');
      const rawTitle = String(qb.name || 'Torrent Download');
      const dom = inferDownloadDomain(rawTitle, qb.savePath || '');
      out.push({
        uid: `qb_${qb.hash || rawTitle}`,
        domain: dom,
        rawTitle,
        engine: 'Torrent',
        state: isPaused ? 'paused' : 'downloading',
        pct: Math.max(0, Math.min(100, Math.round(pct))),
        speedText: Number(qb.speedMbps || 0) > 0 ? `${qb.speedMbps} MB/s` : ''
      });
    }
  }

  for (const mj of (store.musicDownloads || [])) {
    const st = String(mj.state || '').toLowerCase();
    if (!['queued', 'downloading', 'converting', 'paused'].includes(st)) continue;
    out.push({
      uid: `mus_${mj.id || mj.title}`,
      jobId: String(mj.id || ''),
      domain: 'music',
      rawTitle: String(mj.title || 'Music Download'),
      artist: String(mj.artist || ''),
      album: String(mj.album || ''),
      albumId: String(mj.albumId || ''),
      coverUrl: String(mj.coverUrl || ''),
      isAlbum: !!mj.isAlbum,
      qualityLabel: String(mj.qualityLabel || 'FLAC'),
      completedTracks: Number(mj.completedTracks || 0),
      totalTracks: Math.max(1, Number(mj.totalTracks || 1)),
      trackProgress: Number(mj.totalTracks || 1) > 1 ? `${mj.completedTracks || 0}/${mj.totalTracks} tracks` : '',
      engine: mj.qualityLabel || 'Music',
      state: st === 'paused' ? 'paused' : 'downloading',
      pct: Math.max(0, Math.min(100, Math.round(Number(mj.pct || 0)))),
      speedText: String(mj.speed || '')
    });
  }

  return out;
}

export function getActiveMediaDownload(domain, item) {
  if (!item) return null;
  if (item._activeDl) return item._activeDl;

  const all = getAllNormalizedActiveDownloads();
  if (!all.length) return null;

  if (domain === 'music') {
    const musicJobs = all.filter(x => x.domain === 'music');
    if (!musicJobs.length) return null;
    const itemId = String(item.id ?? item.itemId ?? '').trim();
    const normTitle = normalizeDlMatchText(item.title || item.albumTitle || item.name || '');
    const normAlbum = normalizeDlMatchText(item.album || item.albumTitle || '');
    const normArtist = normalizeDlMatchText(item.artist || item.gameName || '');
    const isAlbumCard = item.trackCount !== undefined || item.recordType !== undefined || ['downloaded', 'ost', 'downloading', 'playlist'].includes(item.kind) && !item.filePath;

    for (const mj of musicJobs) {
      if (mj.albumId && itemId && (itemId === mj.albumId || itemId === `dz_alb_${mj.albumId}`)) return mj;
      const mjTitleNorm = normalizeDlMatchText(mj.rawTitle);
      const mjAlbumNorm = normalizeDlMatchText(mj.album);
      const mjArtistNorm = normalizeDlMatchText(mj.artist);
      const artistOk = !normArtist || !mjArtistNorm || dlTextContainsTitle(mj.artist, normArtist) || dlTextContainsTitle(item.artist || '', mjArtistNorm);
      if (isAlbumCard) {
        if (mj.isAlbum && normTitle && (dlTextContainsTitle(mj.rawTitle, normTitle) || (mjAlbumNorm && dlTextContainsTitle(mj.album, normTitle))) && artistOk) {
          return mj;
        }
        if (!mj.isAlbum && normTitle && mjAlbumNorm && mjAlbumNorm !== 'singles' && dlTextContainsTitle(mj.album, normTitle) && artistOk) {
          return mj;
        }
      } else {
        if (!mj.isAlbum && normTitle && dlTextContainsTitle(mj.rawTitle, normTitle) && artistOk) return mj;
        if (mj.isAlbum && normAlbum && (dlTextContainsTitle(mj.rawTitle, normAlbum) || (mjAlbumNorm && dlTextContainsTitle(mj.album, normAlbum))) && artistOk) return mj;
      }
      if (mjTitleNorm && normTitle && mjTitleNorm === normTitle && artistOk) return mj;
    }
    return null;
  }

  const rawTitle = String(item.title || item.name || '').trim();
  const normTitle = normalizeDlMatchText(rawTitle);
  const yearStr = String(item.year || item.releaseYear || '').trim();
  const appId = domain === 'game' ? String(item.steamAppId || item.objectId || item.sourceId || '').trim() : '';
  const gameId = domain === 'game' ? String(item.id || '').trim() : '';

  for (const dl of all) {
    if (domain === 'game') {
      if (appId && dl.appId && appId === dl.appId) return dl;
      if (gameId && dl.gameId && gameId === dl.gameId) return dl;
      if (dl.domain === 'game' && dlTextContainsTitle(dl.rawTitle, normTitle)) return dl;
    } else if (domain === 'film' || domain === 'tv') {
      if (dl.domain !== domain) continue;
      if (dlTextContainsTitle(dl.rawTitle, normTitle, domain === 'film' ? yearStr : '')) return dl;
    }
  }
  return null;
}

function lookupCachedDownloadArt(domain, cleanTitle, yearStr = '') {
  const norm = normalizeDlMatchText(cleanTitle);
  if (!norm) return { coverUrl: '', genres: [], rating: 0, metacriticScore: 0 };

  for (const sv of (store.savedLibrary || [])) {
    if (sv.domain === domain && dlTextContainsTitle(sv.title, norm)) {
      return {
        coverUrl: sv.coverUrl || '',
        genres: Array.isArray(sv.genres) ? sv.genres : [],
        rating: Number(sv.rating || 0),
        metacriticScore: Number(sv.metacriticScore || 0),
        year: sv.year || yearStr
      };
    }
  }

  const dc = store.discoverCache || {};
  if (domain === 'film') {
    const hit = (dc.films || []).find(m => dlTextContainsTitle(m.title, norm, yearStr));
    if (hit) return { coverUrl: hit.posterUrl || '', genres: hit.genres || [], rating: hit.rating || 0, metacriticScore: hit.metacriticScore || 0, year: String(hit.year || yearStr) };
  } else if (domain === 'tv') {
    const hit = (dc.tvShows || []).find(s => dlTextContainsTitle(s.title, norm));
    if (hit) return { coverUrl: hit.posterUrl || '', genres: hit.genres || [], rating: hit.rating || 0, metacriticScore: hit.metacriticScore || 0, year: String(hit.year || yearStr) };
  } else if (domain === 'game') {
    const pool = [...(store.hydraItems || []), ...(dc.games || [])];
    const hit = pool.find(g => dlTextContainsTitle(g.title || g.name, norm));
    if (hit) return { coverUrl: hit.coverUrl || hit.headerUrl || '', genres: hit.genres || [], rating: 0, metacriticScore: hit.metacriticScore || 0, year: String(hit.releaseYear || yearStr) };
  }
  return { coverUrl: '', genres: [], rating: 0, metacriticScore: 0, year: yearStr };
}

export function getUnmatchedActiveDownloadsForDomain(domain, existingItems = []) {
  const candidates = getAllNormalizedActiveDownloads().filter(x => x.domain === domain);
  if (!candidates.length) return [];

  const unmatched = [];
  const seenKeys = new Set();

  for (const dl of candidates) {
    if (domain === 'music') {
      const alreadyMatched = existingItems.some(it => {
        const hit = getActiveMediaDownload('music', it);
        return hit && hit.uid === dl.uid;
      });
      if (alreadyMatched) continue;
      const dedupeKey = `${normalizeDlMatchText(dl.artist)}|${normalizeDlMatchText(dl.rawTitle)}`;
      if (seenKeys.has(dedupeKey)) continue;
      seenKeys.add(dedupeKey);
      unmatched.push({
        ...dl,
        cleanTitle: dl.rawTitle,
        cleanArtist: dl.artist || 'Downloading Music',
        cleanAlbum: dl.album || (dl.isAlbum ? dl.rawTitle : 'Singles')
      });
      continue;
    }

    const parsed = cleanReleaseTitleForDisplay(dl.rawTitle);
    const normClean = normalizeDlMatchText(parsed.title || dl.rawTitle);
    if (!normClean) continue;

    const matchesExisting = existingItems.some(it => {
      const exTitle = String(it.title || it.name || '').trim();
      const exNorm = normalizeDlMatchText(exTitle);
      if (!exNorm) return false;
      if (domain === 'game' && dl.appId && String(it.steamAppId || it.objectId || '') === dl.appId) return true;
      return dlTextContainsTitle(dl.rawTitle, exNorm) || dlTextContainsTitle(exTitle, normClean);
    });
    if (matchesExisting) continue;

    if (seenKeys.has(normClean)) continue;
    seenKeys.add(normClean);

    const art = lookupCachedDownloadArt(domain, parsed.title, parsed.year);
    unmatched.push({
      ...dl,
      cleanTitle: parsed.title,
      year: art.year || parsed.year || '',
      seasonTag: parsed.seasonTag || '',
      coverUrl: art.coverUrl || '',
      genres: art.genres || [],
      rating: art.rating || 0,
      metacriticScore: art.metacriticScore || 0
    });
  }

  return unmatched;
}

export function formatDownloadingBadge(dl) {
  if (!dl) return '';
  let lang = 'en';
  try {
    const raw = localStorage.getItem('ucc_vp_app_uiLang');
    const parsed = raw ? JSON.parse(raw) : '';
    if (['en', 'tr', 'de'].includes(parsed)) lang = parsed;
  } catch {}
  const base = dl.state === 'paused'
    ? (lang === 'tr' ? 'Duraklatıldı' : lang === 'de' ? 'Pausiert' : 'Paused')
    : (lang === 'tr' ? 'İniyor…' : lang === 'de' ? 'Lädt herunter…' : 'Downloading…');
  return dl.pct > 0 ? `${base} ${dl.pct}%` : base;
}

export async function cancelAllDownloadsGlobal() {
  if (store.cancelAllBusy) return;
  store.cancelAllBusy = true;
  try {
    const r = await api('/api/downloads/cancel-all', {});
    notify(r?.message || 'Cancelled all active downloads.', !r?.ok);
    await pollDownloadsBadge();
    window.dispatchEvent(new CustomEvent('ucc-refresh-downloads'));
    return r;
  } finally {
    store.cancelAllBusy = false;
  }
}

export async function loadCustomization() {
  try {
    const [r, ai] = await Promise.all([
      api('/api/customization/dashboard'),
      api('/api/assistant/status').catch(() => null)
    ]);
    if (r?.ok) {
      store.customization = r;
      const defLang = r?.state?.profile?.defaultUiLang;
      if (['tr', 'de', 'en'].includes(defLang) && !localStorage.getItem('ucc_vp_app_uiLang')) {
        setUiLanguage(defLang);
      }
    }
    if (ai?.toolCount > 0) store.aiToolCount = ai.toolCount;
  } catch {}
}

export function resolveCustomLinks(scope, ctx = {}) {
  const all = store.customization?.state?.customLinks || [];
  const title = String(ctx.title || ctx.name || '').trim();
  const q = encodeURIComponent(title);
  const appId = encodeURIComponent(String(ctx.steamAppId || ''));
  const imdb = encodeURIComponent(String(ctx.imdbId || ''));
  const yr = encodeURIComponent(String(ctx.year || ''));
  return all
    .filter(l => l.enabled !== false && (l.scope === scope || l.scope === 'global') && l.urlTemplate)
    .map(l => ({
      ...l,
      resolvedUrl: l.urlTemplate
        .replace(/\{q\}/gi, q)
        .replace(/\{urlencoded_title\}/gi, q)
        .replace(/\{title\}/gi, title)
        .replace(/\{steamAppId\}/gi, appId)
        .replace(/\{imdbId\}/gi, imdb)
        .replace(/\{year\}/gi, yr)
    }));
}

export async function executeCustomQuickButton(btn, extras = {}) {
  if (!btn) return;
  const type = String(btn.actionType || 'tab');
  const payload = String(btn.actionPayload || '').trim();
  if (type === 'tab') {
    switchTab(payload || 'tab-overview');
  } else if (type === 'subtab') {
    const [tab, subTab] = payload.split(':');
    navigateToFeature({ tab: tab || 'tab-overview', subTab: subTab || '' });
  } else if (type === 'scene') {
    if (payload) await runOccasion(payload);
  } else if (type === 'panic_desk') {
    if (typeof extras.panicDeskSolo === 'function') await extras.panicDeskSolo();
    else {
      const r = await api('/api/undo/desk-solo', {});
      notify(r.message, !r.ok);
    }
  } else if (type === 'tv_console') {
    store.tvMode = !store.tvMode;
  } else if (type === 'display_toggle') {
    await sysToggle('switchDisplay', { mode: payload || 'Toggle' });
  } else if (type === 'overlay_toggle') {
    if (typeof extras.toggleOverlayQuick === 'function') await extras.toggleOverlayQuick();
    else await api('/api/overlay/toggle', {});
  } else if (type === 'builtin_tool') {
    if (payload === 'rebootUefiBios' && typeof extras.openBiosConfirm === 'function') extras.openBiosConfirm();
    else await launchTool(payload);
  } else if (type === 'url') {
    if (payload) await openExternalUrl(payload);
  } else if (type === 'exe' || type === 'script') {
    const tmpId = 'tmp_quick_' + Date.now() + '_' + Math.random().toString(36).slice(2, 6);
    const r = await api('/api/customization/rules/save', {
      id: tmpId,
      name: btn.label,
      enabled: false,
      triggerType: 'manual',
      actionType: type === 'exe' ? 'launch_target' : 'run_script',
      actionValue: payload
    });
    if (r?.ok) {
      const created = (r.dashboard?.state?.automationRules || []).find(x => x.id === tmpId)
        || (r.dashboard?.state?.automationRules || []).slice(-1)[0];
      if (created?.id) {
        try {
          const runR = await api('/api/customization/rules/test', { id: created.id });
          notify(runR?.message || `Executed ${btn.label}`, !runR?.ok);
        } finally {
          await api('/api/customization/rules/delete', { id: created.id });
        }
      }
    }
  }
}

async function runBackgroundBatchBounded(taskFns, maxConcurrency = 2) {
  let idx = 0;
  const workers = Array.from({ length: Math.min(maxConcurrency, taskFns.length) }, async () => {
    while (idx < taskFns.length) {
      const fn = taskFns[idx++];
      try { await fn(); } catch {}
    }
  });
  await Promise.all(workers);
}

export async function refreshAll() {
  loadCustomCssTheme().catch(() => {});
  loadCustomization().catch(() => {});
  await Promise.all([
    loadNotifState(),
    loadOccasions(),
    loadDashboard(true)
  ]);
  // Bound background hydration to 2 concurrent HTTP/1.1 sockets so WebView2/Chromium always keeps
  // 3+ sockets free for instant <5ms lazy view chunk imports and interactive user clicks!
  runBackgroundBatchBounded([
    () => loadCollections(),
    () => loadSavedLibrary(),
    () => api('/api/diagnostics/faults?all=0').then(f => {
      if (f?.ok) store.doctorFaultCount = f.unresolvedCount || 0;
    }),
    () => refreshLogs(),
    () => loadGames(false),
    () => loadFilms(false, false),
    () => loadTvSeries(false),
    () => loadMusicOverview(false),
    () => loadUniversalMusic(false),
    () => api('/api/quick-hub').then(q => { if (q) store.quickHub = q; }),
    () => api('/api/vortex/overview').then(v => { if (v?.ok) store.vortexData = v; }),
    () => api('/api/perf/overview').then(p => {
      if (p?.ok) store.perfBadgeCount = (p.drivers?.problemCount || 0) + (p.drivers?.outdatedCount || 0);
    })
  ], 1).catch(() => {});
}

// --- Zero-Copy WebView2 PostSharedBufferToScript Live Telemetry Bridge ---
// Layout: Float64Array[11] = [seq, tsMs, fps, frameTimeMs, cpuPct, gpuPct, vramUsedMb, ramUsedGb, padCount, isGameActive, windowMinimized]
let _sharedTelemetryListenersBound = false;
let _sharedTelemetryTimer = null;
let _lastSharedTelemetrySeq = -1;

function readWebViewSharedTelemetryTick(forcePatch = false) {
  if (typeof window === 'undefined') return;
  const buf = window.__uccSharedTelemetryF64;
  if (!(buf instanceof Float64Array) || buf.length < 11) return;

  const minimized = Boolean(buf[10]);
  if (Boolean(window.__uccWindowMinimized) !== minimized) {
    window.__uccWindowMinimized = minimized;
    try {
      window.dispatchEvent(new CustomEvent('ucc-window-visibility', { detail: { minimized } }));
    } catch {}
  }

  // Pause all Vue reactive store mutations while hidden or minimized to tray/taskbar
  if ((typeof document !== 'undefined' && document.hidden) || minimized) return;

  const seq = buf[0];
  if (!Number.isFinite(seq) || seq <= 0) return;
  if (!forcePatch && seq === _lastSharedTelemetrySeq) return;
  _lastSharedTelemetrySeq = seq;

  const fps = Number.isFinite(buf[2]) && buf[2] >= 0 ? Math.round(buf[2] * 10) / 10 : 0;
  const frameTimeMs = Number.isFinite(buf[3]) && buf[3] >= 0 ? Math.round(buf[3] * 100) / 100 : 0;
  const cpuPct = Number.isFinite(buf[4]) && buf[4] >= 0 ? Math.round(buf[4] * 10) / 10 : 0;
  const gpuPct = Number.isFinite(buf[5]) && buf[5] >= 0 ? Math.round(buf[5] * 10) / 10 : 0;
  const vramUsedMb = Number.isFinite(buf[6]) && buf[6] >= 0 ? Math.round(buf[6]) : 0;
  const ramUsedGb = Number.isFinite(buf[7]) && buf[7] >= 0 ? Math.round(buf[7] * 100) / 100 : 0;
  const padCount = Number.isFinite(buf[8]) && buf[8] >= 0 ? Math.round(buf[8]) : store.padCount;
  const isGameActive = Boolean(buf[9]);

  if (store.padCount !== padCount) store.padCount = padCount;

  const dash = store.dash;
  if (dash && typeof dash === 'object') {
    if (!dash.liveTelemetry || typeof dash.liveTelemetry !== 'object') {
      dash.liveTelemetry = {
        seq: 0,
        tsMs: 0,
        fps: 0,
        frameTimeMs: 0,
        cpuPct: 0,
        gpuPct: 0,
        vramUsedMb: 0,
        ramUsedGb: 0,
        padCount: 0,
        isGameActive: false
      };
    }
    const lt = dash.liveTelemetry;
    lt.seq = seq;
    lt.tsMs = buf[1];
    lt.fps = fps;
    lt.frameTimeMs = frameTimeMs;
    lt.cpuPct = cpuPct;
    lt.gpuPct = gpuPct;
    lt.vramUsedMb = vramUsedMb;
    lt.ramUsedGb = ramUsedGb;
    lt.padCount = padCount;
    lt.isGameActive = isGameActive;

    dash.fps = fps;
    dash.frameTimeMs = frameTimeMs;
    dash.cpuPct = cpuPct;
    dash.gpuPct = gpuPct;
    dash.vramUsedMb = vramUsedMb;
    dash.ramUsedGb = ramUsedGb;
    if (dash.isGameActive !== isGameActive) dash.isGameActive = isGameActive;

    if (dash.gpu && typeof dash.gpu === 'object') {
      dash.gpu.gpuPct = gpuPct;
      dash.gpu.vramUsedMb = vramUsedMb;
      if (dash.gpu.telemetry && typeof dash.gpu.telemetry === 'object') {
        dash.gpu.telemetry.gpuPct = gpuPct;
        dash.gpu.telemetry.vramUsedMb = vramUsedMb;
      }
    }
  }
}

function ensureSharedTelemetryReader() {
  if (_sharedTelemetryTimer !== null || typeof window === 'undefined') return;
  _sharedTelemetryTimer = window.setInterval(() => readWebViewSharedTelemetryTick(false), 500);
}

export function initWebViewSharedTelemetryBridge() {
  if (typeof window === 'undefined') return;

  if (window.__uccSharedTelemetryF64 instanceof Float64Array) {
    ensureSharedTelemetryReader();
    readWebViewSharedTelemetryTick(true);
  }

  if (_sharedTelemetryListenersBound) return;
  _sharedTelemetryListenersBound = true;

  if (typeof document !== 'undefined' && typeof document.addEventListener === 'function') {
    document.addEventListener('visibilitychange', () => {
      if (!document.hidden && !window.__uccWindowMinimized) {
        readWebViewSharedTelemetryTick(true);
      }
    });
  }

  window.chrome?.webview?.addEventListener?.('sharedbufferreceived', (e) => {
    try {
      const rawBuf = typeof e?.getBuffer === 'function' ? e.getBuffer() : e?.buffer;
      if (!rawBuf) return;
      window.__uccSharedTelemetryF64 = new Float64Array(rawBuf);
      _lastSharedTelemetrySeq = -1;
      ensureSharedTelemetryReader();
      readWebViewSharedTelemetryTick(true);
    } catch {}
  });
}

initWebViewSharedTelemetryBridge();
