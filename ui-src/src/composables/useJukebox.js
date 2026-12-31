import { reactive, watch } from 'vue';
import {
  api, TOKEN, ostCoverUrl, universalStreamUrl, universalCoverUrl,
  universalOnlineStreamUrl, universalFileStreamUrl, notify, store
} from '../stores/appStore';

let lastAutoChainKey = '';
async function maybeApplyUniversalMusicChain(track, albumMeta) {
  try {
    // Respect active gameplay: NEVER drop GPU to Quiet or force 2.0 Stereo while a game is running!
    if (store.dash?.isGameActive || store.dash?.activeGame || store.overlayStatus?.isGameActive) return;
    if (!store.dash) {
      const ov = await api('/api/overlay/status').catch(() => null);
      if (ov?.isGameActive || ov?.live?.isGameActive || ov?.metrics?.isGameActive || ov?.activeGame || ov?.live?.activeGame) return;
    }
    const key = `${albumMeta?.id || track.album || ''}|${track.artist || ''}|${track.source || ''}`;
    if (key === lastAutoChainKey) return;
    const q = new URLSearchParams({
      id: String(albumMeta?.id || track.id || track.album || 'universal'),
      title: `${track.artist || ''} ${track.album || track.title || ''}`.trim(),
      genre: track.format || '',
      lossless: /^(flac|wav|alac|ost)$/i.test(String(track.format || '')) ? '1' : '0'
    });
    const recipe = await api(`/api/autotune/music?${q.toString()}`);
    if (recipe) {
      const applyRes = await api('/api/autotune/music', { recipe, saveOverride: false });
      if (!applyRes?.skippedForGame) lastAutoChainKey = key;
    }
  } catch {}
}

export const jukebox = reactive({
  active: false,
  album: null,
  trackIndex: 0,
  playing: false,
  shuffle: false,
  curTimeSec: 0,
  durTimeSec: 0,
  seekPermille: 0,
  volumePct: 85,
  vocalMode: 'vocals', // 'vocals' | 'instrumental'
  queueModalOpen: false,
  inspectedAlbum: null
});

let audioEl = null;
let canvasEl = null;
let audioCtx = null;
let analyser = null;
let bound = false;

export function fmtSec(sec) {
  if (!sec || !isFinite(sec) || sec < 0) return '0:00';
  const m = Math.floor(sec / 60);
  const s = Math.floor(sec % 60);
  return `${m}:${s < 10 ? '0' : ''}${s}`;
}

export function bindJukeboxDom(audioDom, canvasDom) {
  audioEl = audioDom;
  canvasEl = canvasDom;
  ensureMediaSessionHandlers();
  if (!audioEl) return;

  audioEl.addEventListener('timeupdate', () => {
    jukebox.curTimeSec = audioEl.currentTime || 0;
    jukebox.durTimeSec = audioEl.duration || 0;
    if (audioEl.duration && isFinite(audioEl.duration)) {
      jukebox.seekPermille = Math.round((audioEl.currentTime / audioEl.duration) * 1000);
    }
  });
  audioEl.addEventListener('play', () => {
    jukebox.playing = true;
    syncMediaSessionAndBackend();
    scheduleSpectrumLoop();
  });
  audioEl.addEventListener('pause', () => {
    jukebox.playing = false;
    syncMediaSessionAndBackend();
  });
  audioEl.addEventListener('ended', () => jukeboxNext());
}

let spectrumRafRunning = false;
let cachedIndigo = '#7c8cff';
let cachedTeal = '#22c2bc';
let lastColorReadMs = 0;
let lastPlayheadSyncMs = 0;

function scheduleSpectrumLoop() {
  if (spectrumRafRunning) return;
  spectrumRafRunning = true;
  requestAnimationFrame(drawLoop);
}

function ensureSpectrum() {
  if (bound || !audioEl) return;
  try {
    audioCtx = new (window.AudioContext || window.webkitAudioContext)();
    const src = audioCtx.createMediaElementSource(audioEl);
    analyser = audioCtx.createAnalyser();
    analyser.fftSize = 64;
    src.connect(analyser);
    analyser.connect(audioCtx.destination);
    bound = true;
    scheduleSpectrumLoop();
  } catch {}
}

function drawLoop(nowMs = 0) {
  if (!jukebox.active || !jukebox.playing || document.hidden) {
    spectrumRafRunning = false;
    return;
  }
  // 30 Hz high-precision playhead update for silky-smooth YouTube Music synchronized lyric transitions
  if (audioEl && nowMs - lastPlayheadSyncMs >= 33) {
    lastPlayheadSyncMs = nowMs;
    const ct = audioEl.currentTime || 0;
    if (Math.abs(ct - jukebox.curTimeSec) >= 0.015) {
      jukebox.curTimeSec = ct;
    }
    const dur = audioEl.duration || 0;
    if (dur > 0 && isFinite(dur)) {
      jukebox.durTimeSec = dur;
      jukebox.seekPermille = Math.round((ct / dur) * 1000);
    }
  }
  if (bound && canvasEl && analyser) {
    if (nowMs - lastColorReadMs > 2000) {
      const cs = getComputedStyle(document.documentElement);
      cachedIndigo = cs.getPropertyValue('--indigo').trim() || '#7c8cff';
      cachedTeal = cs.getPropertyValue('--teal').trim() || '#22c2bc';
      lastColorReadMs = nowMs;
    }
    const ctx = canvasEl.getContext('2d');
    const bins = new Uint8Array(analyser.frequencyBinCount);
    analyser.getByteFrequencyData(bins);
    ctx.clearRect(0, 0, canvasEl.width, canvasEl.height);
    const grad = ctx.createLinearGradient(0, canvasEl.height, 0, 0);
    grad.addColorStop(0, cachedIndigo);
    grad.addColorStop(1, cachedTeal);
    ctx.fillStyle = grad;
    const barCount = 24;
    const w = canvasEl.width / barCount;
    for (let i = 0; i < barCount; i++) {
      const val = bins[i] / 255;
      const h = Math.max(2, val * (canvasEl.height - 4));
      ctx.fillRect(i * w + 1, canvasEl.height - h - 1, w - 2, h);
    }
  }
  requestAnimationFrame(drawLoop);
}

export async function playOstAlbum(albumId, startTrack = 0) {
  const r = await api(`/api/music/album?id=${encodeURIComponent(albumId)}`);
  if (!r.ok || !r.album) return;
  if (Array.isArray(r.album.tracks)) {
    r.album.tracks = r.album.tracks.map(t => ({
      ...t,
      filePath: t.filePath || t.path || ''
    }));
  }
  jukebox.album = r.album;
  startTrackAtIndex(startTrack);
}

export function resolveTrackPlaybackUrl(tr, mode = 'vocals') {
  if (!tr) return '';
  if (mode === 'instrumental' && tr.instrumentalPath) {
    return universalFileStreamUrl(tr.instrumentalPath);
  }
  if (tr.originalStreamUrl) return tr.originalStreamUrl;
  if (tr.streamUrl) return tr.streamUrl;
  if (tr.source === 'local') {
    if (tr.filePath && String(tr.id || '').startsWith('trk_')) {
      return universalFileStreamUrl(tr.filePath);
    }
    return universalStreamUrl(tr.itemId || tr.id);
  }
  if (tr.source === 'online') {
    return universalOnlineStreamUrl(tr.queryOrUrl || tr.sourceUrl || `${tr.artist || ''} ${tr.title || ''}`.trim());
  }
  if (tr.source === 'ost' && tr.albumId) {
    return `/api/music/stream?albumId=${encodeURIComponent(tr.albumId)}&track=${tr.trackIndex >= 0 ? tr.trackIndex : 0}&token=${encodeURIComponent(TOKEN)}`;
  }
  return `/api/music/stream?albumId=${encodeURIComponent(jukebox.album?.id || '')}&track=${tr.index}&token=${encodeURIComponent(TOKEN)}`;
}

export function startTrackAtIndex(idx) {
  if (!jukebox.album || !jukebox.album.tracks?.length || !audioEl) return;
  ensureSpectrum();
  if (audioCtx && audioCtx.state === 'suspended') audioCtx.resume();

  const len = jukebox.album.tracks.length;
  jukebox.trackIndex = ((idx % len) + len) % len;
  const tr = jukebox.album.tracks[jukebox.trackIndex];

  const desiredMode = (tr.activeStemMode === 'instrumental' && tr.instrumentalPath) ? 'instrumental' : 'vocals';
  jukebox.vocalMode = desiredMode;
  audioEl.src = resolveTrackPlaybackUrl(tr, desiredMode);
  audioEl.volume = jukebox.volumePct / 100;
  if (tr.source === 'online') notify(`Buffering online stream: ${tr.title}...`);
  audioEl.play().then(() => {
    jukebox.playing = true;
    const recSource = tr.source === 'local' ? 'local' : (tr.source === 'online' ? 'online' : 'ost');
    api('/api/music/history/record', {
      source: recSource,
      trackId: String(tr.itemId || tr.id || ''),
      albumId: String(tr.albumId || (recSource === 'ost' && !jukebox.album?.isVirtual ? (jukebox.album?.id || '') : '')),
      trackIndex: tr.trackIndex >= 0 ? tr.trackIndex : (tr.index ?? 0),
      title: tr.title || 'Track',
      artist: tr.artist || jukebox.album?.gameName || '',
      album: tr.album || jukebox.album?.albumTitle || '',
      format: tr.format || jukebox.album?.primaryFormat || '',
      coverUrl: tr.coverUrl || jukebox.album?.coverUrl || '',
      queryOrUrl: tr.queryOrUrl || ''
    }).then(() => {
      api('/api/quick-hub').then(q => { if (q) store.quickHub = q; }).catch(() => {});
    }).catch(() => {});
    syncMediaSessionAndBackend();
  }).catch(e => notify('Audio error: ' + e.message, true));
  jukebox.active = true;
  syncMediaSessionAndBackend();
}

export function switchCurrentTrackStem(targetMode = 'instrumental', instrumentalPath = '') {
  if (!jukebox.album || !jukebox.album.tracks?.length) return false;
  const tr = jukebox.album.tracks[jukebox.trackIndex];
  if (!tr) return false;
  if (instrumentalPath) tr.instrumentalPath = instrumentalPath;
  if (targetMode === 'instrumental' && !tr.instrumentalPath) return false;

  const nextMode = targetMode === 'instrumental' ? 'instrumental' : 'vocals';
  tr.activeStemMode = nextMode;
  jukebox.vocalMode = nextMode;

  if (!audioEl) return true;
  const savedTime = audioEl.currentTime || jukebox.curTimeSec || 0;
  const wasPlaying = !audioEl.paused || jukebox.playing;
  const nextSrc = resolveTrackPlaybackUrl(tr, nextMode);
  if (!nextSrc) return false;

  const restorePosAndPlay = () => {
    try {
      if (savedTime > 0 && (!isFinite(audioEl.duration) || savedTime < audioEl.duration)) {
        audioEl.currentTime = savedTime;
      }
    } catch {}
    if (wasPlaying) {
      audioEl.play().then(() => { jukebox.playing = true; syncMediaSessionAndBackend(); }).catch(() => {});
    }
  };

  audioEl.addEventListener('loadedmetadata', restorePosAndPlay, { once: true });
  audioEl.src = nextSrc;
  audioEl.volume = jukebox.volumePct / 100;
  audioEl.load();
  return true;
}

export function playUniversalTrack(track, queueTracks = null, albumMeta = null) {
  if (!track) return;
  const list = (Array.isArray(queueTracks) && queueTracks.length ? queueTracks : [track]).map((t, idx) => {
    const filePath = t.filePath || t.path || t.raw?.filePath || t.raw?.path || '';
    const src = t.directStreamUrl ? 'online'
      : t.source === 'local' || filePath ? 'local'
      : t.source === 'ost' || (t.albumId && t.trackIndex >= 0 && !t.sourceUrl) ? 'ost'
      : 'online';
    const id = String(t.itemId || t.id || `trk_${idx}`);
    const cover = t.coverUrl || (src === 'local' && t.coverPath ? universalCoverUrl(id) : '') || (src === 'ost' && t.albumId ? ostCoverUrl(t.albumId) : '');
    const baseStreamUrl = t.directStreamUrl ? t.directStreamUrl
      : src === 'local' ? ((t.itemId || t.id) && !String(t.itemId || t.id).startsWith('trk_') ? universalStreamUrl(id) : (filePath ? universalFileStreamUrl(filePath) : universalStreamUrl(id)))
      : src === 'ost' && t.albumId ? `/api/music/stream?albumId=${encodeURIComponent(t.albumId)}&track=${t.trackIndex >= 0 ? t.trackIndex : 0}&token=${encodeURIComponent(TOKEN)}`
      : universalOnlineStreamUrl(t.queryOrUrl || t.queryOrPath || t.sourceUrl || `${t.artist || ''} - ${t.title || ''}`.trim());
    return {
      index: idx,
      id,
      itemId: id,
      title: t.title || 'Track',
      artist: t.artist || t.subtitle || '',
      album: t.album || albumMeta?.albumTitle || 'Custom Queue',
      format: src === 'online' ? 'ONLINE' : (t.format || (src === 'local' ? 'LOCAL' : 'OST')),
      sizeMb: t.sizeMb ?? 0,
      source: src,
      coverUrl: cover,
      albumId: t.albumId || '',
      trackIndex: t.trackIndex ?? -1,
      filePath,
      instrumentalPath: t.instrumentalPath || t.raw?.instrumentalPath || '',
      activeStemMode: t.activeStemMode || 'vocals',
      queryOrUrl: t.queryOrUrl || t.queryOrPath || t.sourceUrl || `${t.artist || ''} - ${t.title || ''}`.trim(),
      durationSec: t.durationSec || 0,
      originalStreamUrl: baseStreamUrl,
      streamUrl: baseStreamUrl
    };
  });

  const targetId = String(track.itemId || track.id || '');
  let startIdx = list.findIndex(x => x.id === targetId && targetId !== '');
  if (startIdx < 0) startIdx = list.findIndex(x => x.title === track.title);
  if (startIdx < 0) startIdx = 0;

  const chosen = list[startIdx];
  jukebox.album = {
    id: albumMeta?.id || chosen.album || 'queue',
    gameName: albumMeta?.gameName || chosen.artist || (chosen.source === 'online' ? 'Online Stream' : 'Offline Library'),
    albumTitle: albumMeta?.albumTitle || chosen.album || chosen.title,
    primaryFormat: albumMeta?.primaryFormat || chosen.format,
    isVirtual: true,
    coverUrl: albumMeta?.coverUrl || chosen.coverUrl || '',
    tracks: list
  };
  startTrackAtIndex(startIdx);
  maybeApplyUniversalMusicChain(chosen, jukebox.album);
}

export function playCustomMusicAlbum(col, startIndex = 0) {
  if (!col || !Array.isArray(col.items)) return;
  const musicItems = col.items.filter(it => it.domain === 'music');
  if (!musicItems.length) {
    notify(`'${col.name}' has no music tracks yet.`, true);
    return;
  }
  const localTracks = store.universalMusicLibrary?.tracks || [];
  const enriched = musicItems.map((it) => {
    const isOst = it.source === 'ost' && String(it.itemId).includes('::');
    const [ostAlbId, ostIdxStr] = isOst ? String(it.itemId).split('::') : ['', '-1'];
    const matchLocal = localTracks.find(lt =>
      lt.id === it.itemId ||
      (it.queryOrPath && lt.sourceUrl && lt.sourceUrl === it.queryOrPath) ||
      (lt.title.toLowerCase() === (it.title || '').toLowerCase() && lt.artist.toLowerCase() === (it.subtitle || '').toLowerCase())
    );
    if (matchLocal) {
      return {
        ...it,
        id: matchLocal.id,
        itemId: matchLocal.id,
        artist: matchLocal.artist || it.subtitle,
        album: matchLocal.album || col.name,
        format: matchLocal.format,
        sizeMb: matchLocal.sizeMb,
        filePath: matchLocal.filePath || matchLocal.path || '',
        instrumentalPath: matchLocal.instrumentalPath || '',
        source: 'local',
        coverUrl: matchLocal.coverPath ? universalCoverUrl(matchLocal.id) : it.coverUrl
      };
    }
    if (isOst) {
      return {
        ...it,
        albumId: ostAlbId,
        trackIndex: Number(ostIdxStr) >= 0 ? Number(ostIdxStr) : (it.trackIndex >= 0 ? it.trackIndex : 0),
        source: 'ost',
        format: 'OST',
        coverUrl: it.coverUrl || ostCoverUrl(ostAlbId)
      };
    }
    // Check if it's an entire OST album ID
    const ostAlb = (store.musicOverview?.ostLibrary?.albums || []).find(a => a.id === it.itemId);
    if (ostAlb) {
      return {
        ...it,
        albumId: ostAlb.id,
        trackIndex: 0,
        source: 'ost',
        format: ostAlb.primaryFormat || 'OST',
        coverUrl: it.coverUrl || ostCoverUrl(ostAlb.id)
      };
    }
    return {
      ...it,
      artist: it.subtitle || '',
      album: col.name,
      source: it.source === 'local' ? 'local' : 'online',
      format: it.source === 'local' ? 'LOCAL' : 'ONLINE',
      queryOrUrl: it.queryOrPath || `${it.subtitle || ''} - ${it.title || ''}`.trim()
    };
  });

  const idx = Math.max(0, Math.min(startIndex, enriched.length - 1));
  playUniversalTrack(enriched[idx], enriched, {
    id: col.id,
    gameName: 'Custom Album',
    albumTitle: col.name,
    primaryFormat: enriched[idx].format,
    coverUrl: col.coverUrl || enriched.find(x => x.coverUrl)?.coverUrl || ''
  });
}

export function jukeboxTogglePlay() {
  if (!audioEl || !jukebox.album) {
    if (store.activeTab === 'tab-music') playRandomOstTrack();
    return;
  }
  if (audioEl.paused) {
    audioEl.play().catch(() => {});
    jukebox.playing = true;
  } else {
    audioEl.pause();
    jukebox.playing = false;
  }
  syncMediaSessionAndBackend();
}

export function jukeboxStop() {
  if (!audioEl || !jukebox.album) return;
  if (!audioEl.paused || (audioEl.currentTime || 0) > 0.5) {
    audioEl.pause();
    audioEl.currentTime = 0;
    jukebox.curTimeSec = 0;
    jukebox.seekPermille = 0;
    jukebox.playing = false;
    syncMediaSessionAndBackend();
  } else {
    jukeboxClose();
  }
}

export function jukeboxNext() {
  if (!jukebox.album) return;
  const next = jukebox.shuffle
    ? Math.floor(Math.random() * jukebox.album.tracks.length)
    : jukebox.trackIndex + 1;
  startTrackAtIndex(next);
}

export function jukeboxPrev() {
  if (!audioEl || !jukebox.album) return;
  if (audioEl.currentTime > 3) {
    audioEl.currentTime = 0;
    return;
  }
  startTrackAtIndex(jukebox.trackIndex - 1);
}

export function jukeboxSeekTo(permille) {
  if (!audioEl || !audioEl.duration || !isFinite(audioEl.duration)) return;
  audioEl.currentTime = (parseFloat(permille) / 1000) * audioEl.duration;
}

export function jukeboxSetVolume(pct) {
  jukebox.volumePct = pct;
  if (audioEl) audioEl.volume = pct / 100;
}

export function jukeboxClose() {
  if (audioEl) {
    audioEl.pause();
    audioEl.removeAttribute('src');
  }
  jukebox.playing = false;
  jukebox.active = false;
  syncMediaSessionAndBackend();
}

export async function openOstAlbumInspector(albumId) {
  const r = await api(`/api/music/album?id=${encodeURIComponent(albumId)}`);
  if (r.ok && r.album) {
    jukebox.inspectedAlbum = r.album;
    jukebox.queueModalOpen = true;
  }
}

export async function playRandomOstTrack() {
  const albums = store.musicOverview?.ostLibrary?.albums || [];
  if (!albums.length) return;
  const pick = albums[Math.floor(Math.random() * albums.length)];
  const r = await api(`/api/music/album?id=${encodeURIComponent(pick.id)}`);
  if (r.ok && r.album?.tracks?.length) {
    jukebox.album = r.album;
    startTrackAtIndex(Math.floor(Math.random() * r.album.tracks.length));
  }
}

export function currentJukeboxCover() {
  if (!jukebox.album) return '';
  const tr = jukebox.album.tracks?.[jukebox.trackIndex];
  if (tr?.coverUrl) return tr.coverUrl;
  if (jukebox.album.coverUrl) return jukebox.album.coverUrl;
  if (jukebox.album.isVirtual) return '';
  return ostCoverUrl(jukebox.album.id);
}

// ============================================================================
// WINDOWS SMTC (navigator.mediaSession) + NATIVE C# GLOBAL MEDIA KEY BRIDGE
// ============================================================================
let mediaSessionBound = false;
let stateHeartbeatTimer = null;
const lastActionBucketTs = { toggle: 0, stop: 0, next: 0, prev: 0 };

export function handleGlobalJukeboxMediaKey(action) {
  const now = performance.now();
  const bucket = (action === 'play' || action === 'pause' || action === 'playPause') ? 'toggle' : action;
  if (lastActionBucketTs[bucket] && (now - lastActionBucketTs[bucket]) < 280) {
    return false;
  }
  lastActionBucketTs[bucket] = now;

  if (action === 'play') {
    if (audioEl && jukebox.album) {
      if (audioEl.paused) { audioEl.play().catch(() => {}); jukebox.playing = true; syncMediaSessionAndBackend(); }
    } else if (store.activeTab === 'tab-music') {
      playRandomOstTrack();
    }
    return true;
  }
  if (action === 'pause') {
    if (audioEl && !audioEl.paused) { audioEl.pause(); jukebox.playing = false; syncMediaSessionAndBackend(); }
    return true;
  }
  if (action === 'playPause') {
    jukeboxTogglePlay();
    return true;
  }
  if (action === 'stop') {
    jukeboxStop();
    return true;
  }
  if (action === 'next') {
    jukeboxNext();
    return true;
  }
  if (action === 'prev') {
    jukeboxPrev();
    return true;
  }
  return false;
}

function syncMediaSessionAndBackend() {
  try {
    if (typeof navigator !== 'undefined' && 'mediaSession' in navigator) {
      if (!jukebox.active || !jukebox.album) {
        navigator.mediaSession.playbackState = 'none';
      } else {
        const tr = jukebox.album.tracks?.[jukebox.trackIndex];
        const cover = currentJukeboxCover();
        const absCover = cover ? new URL(cover, window.location.origin).href : '';
        if (typeof MediaMetadata !== 'undefined') {
          navigator.mediaSession.metadata = new MediaMetadata({
            title: tr?.title || jukebox.album.albumTitle || 'Soundtrack',
            artist: tr?.artist || jukebox.album.gameName || 'Ultimate Control Center',
            album: jukebox.album.albumTitle || 'Hi-Res Jukebox',
            artwork: absCover ? [{ src: absCover, sizes: '512x512', type: 'image/png' }] : []
          });
        }
        navigator.mediaSession.playbackState = jukebox.playing ? 'playing' : 'paused';
      }
    }
  } catch {}

  const tr = jukebox.album?.tracks?.[jukebox.trackIndex];
  api('/api/audio/jukebox-state', {
    active: !!jukebox.active,
    playing: !!(jukebox.active && jukebox.playing),
    title: tr?.title || jukebox.album?.albumTitle || '',
    onMusicTab: store.activeTab === 'tab-music'
  }).then(res => {
    if (Array.isArray(res?.pendingCommands)) {
      for (const cmd of res.pendingCommands) handleGlobalJukeboxMediaKey(cmd);
    }
  }).catch(() => {});
}

function ensureMediaSessionHandlers() {
  if (typeof window !== 'undefined') {
    window.__uccHandleMediaKey = (action) => handleGlobalJukeboxMediaKey(action);
  }
  if (mediaSessionBound) return;
  mediaSessionBound = true;

  try {
    if (typeof navigator !== 'undefined' && 'mediaSession' in navigator) {
      const safeBind = (act, fn) => { try { navigator.mediaSession.setActionHandler(act, fn); } catch {} };
      safeBind('play', () => handleGlobalJukeboxMediaKey('play'));
      safeBind('pause', () => handleGlobalJukeboxMediaKey('pause'));
      safeBind('stop', () => handleGlobalJukeboxMediaKey('stop'));
      safeBind('previoustrack', () => handleGlobalJukeboxMediaKey('prev'));
      safeBind('nexttrack', () => handleGlobalJukeboxMediaKey('next'));
      safeBind('seekbackward', (d) => { if (audioEl) audioEl.currentTime = Math.max(0, (audioEl.currentTime || 0) - (d?.seekOffset || 10)); });
      safeBind('seekforward', (d) => { if (audioEl && isFinite(audioEl.duration)) audioEl.currentTime = Math.min(audioEl.duration, (audioEl.currentTime || 0) + (d?.seekOffset || 10)); });
      safeBind('seekto', (d) => { if (audioEl && typeof d?.seekTime === 'number' && isFinite(d.seekTime)) audioEl.currentTime = d.seekTime; });
    }
  } catch {}

  watch(() => store.activeTab, () => { syncMediaSessionAndBackend(); });

  if (!stateHeartbeatTimer && typeof window !== 'undefined') {
    stateHeartbeatTimer = setInterval(() => {
      if (jukebox.active || store.activeTab === 'tab-music') {
        syncMediaSessionAndBackend();
      }
    }, 2200);
  }
}
