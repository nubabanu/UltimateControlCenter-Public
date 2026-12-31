import { reactive, watch } from 'vue';
import {
  api, TOKEN, ostCoverUrl, universalStreamUrl, universalCoverUrl,
  universalOnlineStreamUrl, universalFileStreamUrl, notify, store
} from '../stores/appStore';

let lastAutoChainKey = '';
async function maybeApplyUniversalMusicChain(track, albumMeta, generation) {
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
    if (recipe && generation === audioGeneration) {
      const applyRes = await api('/api/autotune/music', { recipe, saveOverride: false });
      if (applyRes?.ok && !applyRes.skippedForGame) lastAutoChainKey = key;
      else if (!applyRes?.skippedForGame) notify(applyRes?.message || 'The optional legacy music settings could not be verified.',true);
    }
  } catch { notify('The optional legacy music settings could not be prepared.',true); }
}

export const jukebox = reactive({
  active: false,
  preparing: false,
  alternative: '',
  direct: null,
  route: '',
  repeat: 'off',
  error: '',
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
  canvasEl = canvasDom;
  if (audioEl===audioDom && audioEl)return;
  if(audioEl){audioEl.pause();bound=false;analyser=null;audioCtx?.close?.().catch(()=>{});audioCtx=null;}
  audioEl = audioDom;
  ensureMediaSessionHandlers();
  if (!audioEl) return;

  audioEl.addEventListener('timeupdate', () => {
    if(audioEl!==audioDom)return;
    if (jukebox.direct || jukebox.preparing) return;
    jukebox.curTimeSec = audioEl.currentTime || 0;
    jukebox.durTimeSec = audioEl.duration || 0;
    if (audioEl.duration && isFinite(audioEl.duration)) {
      jukebox.seekPermille = Math.round((audioEl.currentTime / audioEl.duration) * 1000);
    }
  });
  audioEl.addEventListener('play', () => {
    if(audioEl!==audioDom)return;
    if (jukebox.direct || jukebox.preparing || !jukebox.active) return;
    jukebox.playing = true;
    syncMediaSessionAndBackend();
    scheduleSpectrumLoop();
  });
  audioEl.addEventListener('pause', () => {
    if(audioEl!==audioDom)return;
    if (jukebox.direct || jukebox.preparing || !jukebox.active) return;
    jukebox.playing = false;
    syncMediaSessionAndBackend();
  });
  audioEl.addEventListener('ended', () => {
    if(audioEl!==audioDom)return;
    if (!jukebox.direct && !jukebox.preparing && jukebox.active && audioEl.ended) finishTrack();
  });
  audioEl.addEventListener('error', () => {
    if(audioEl!==audioDom)return;
    if (!jukebox.direct && !jukebox.preparing && jukebox.active && audioEl.getAttribute('src')) {
      jukebox.playing = false;
      syncMediaSessionAndBackend();
      playbackError('Could not decode this recording. Check its source in Experience.');
    }
  });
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

let audioGeneration=0;
let webOwner=0;
let webAttempt=0;
let historyGeneration=0;
let handoff=null;
let handoffEpoch=0;
let stateVersion=0;
let pendingPause=null;
let volumeChanging=false;
let volumeRevision=0;
async function afterHandoff() {
  while(handoff)await handoff.catch(()=>{});
}
const controlUrl = '/api/experience/music-transport';
function playbackError(message) {
  jukebox.error = message || 'Playback could not be verified.';
  notify(jukebox.error, true);
  return false;
}
function stateForSession(session) {
  if (!session?.sessionId) return;
  jukebox.direct = session;
  if(!volumeChanging && Number.isFinite(session.volume))jukebox.volumePct=session.volume;
  jukebox.active = true;
  jukebox.playing = !session.paused;
  jukebox.curTimeSec = session.seconds || 0;
  jukebox.durTimeSec = session.duration || 0;
  jukebox.seekPermille = session.duration > 0 ? Math.min(1000,Math.round(session.seconds * 1000 / session.duration)) : 0;
  jukebox.route = ['mpv · WASAPI', session.device, session.layout, session.dynamics,
    session.audioMs ? session.audioMs + ' ms' : '', session.pauseOnDisconnect ? 'Pause on disconnect' : ''].filter(Boolean).join(' · ');
  jukebox.alternative = session.alternative || '';
  jukebox.vocalMode = session.instrumental ? 'instrumental' : 'vocals';
  syncOsMedia();
}
function adoptSession(session) {
  if (!session?.sessionId) return;
  if (audioEl) { audioEl.pause(); audioEl.removeAttribute('src'); }
  jukebox.album = { id: session.key, albumTitle: 'Local playback', isVirtual: true, tracks: [
    { id: session.key, experienceKey: session.key, source: 'local', index: 0, title: session.title }
  ] };
  jukebox.trackIndex = 0;
  clearTimeout(volumeTimer);
  volumeChanging=false;
  jukebox.volumePct = session.volume;
  stateForSession(session);
}
function monitorMusic(state) {
  if (!state?.ok || jukebox.preparing || handoff) return;
  const id = jukebox.direct?.sessionId;
  if (state.session) {
    if (state.session.sessionId === id) stateForSession(state.session);
    else adoptSession(state.session);
  } else if (id && state.lastEnd?.sessionId === id) {
    jukebox.direct = null;
    jukebox.playing = false;
    syncOsMedia();
    if (state.lastEnd.reason === 'ended') finishTrack();
    else if (state.lastEnd.reason !== 'stopped') playbackError('Playback ended unexpectedly. Check the recording and output. The queue is paused.');
  }
}
function finishTrack() {
  jukebox.playing = false;
  const count = jukebox.album?.tracks?.length || 0;
  if (jukebox.repeat === 'one') return startTrackAtIndex(jukebox.trackIndex);
  if (jukebox.shuffle && count > 1) return jukeboxNext();
  if (count && (jukebox.trackIndex + 1 < count || jukebox.repeat === 'all')) return jukeboxNext();
  jukebox.curTimeSec = jukebox.durTimeSec || 0;
  jukebox.seekPermille = 1000;
  syncMediaSessionAndBackend();
}
let controlSeq = 0;
async function musicCommand(action,value=0,sessionId=jukebox.direct?.sessionId) {
  if (!sessionId) return false;
  const seq = ++controlSeq;
  ++stateVersion;
  try {
    const result = await api(controlUrl, { action,sessionId,value });
    if (sessionId !== jukebox.direct?.sessionId || (seq!==controlSeq && action!=='stop')) return !!result?.ok;
    if (!result?.ok) return playbackError(result?.message || 'Player command failed.');
    if(seq===controlSeq)jukebox.error='';
    if (action === 'stop') {
      jukebox.direct=null;
      jukebox.playing=false;
    } else if (seq === controlSeq && result.session?.sessionId === sessionId) stateForSession(result.session);
    return true;
  } catch (e) { return seq===controlSeq && jukebox.direct?.sessionId===sessionId ? playbackError(e?.message) : false; }
}
async function resolvePlayback(track,album) {
  if (track.source === 'online') return { ok:true, dynamics:'original' };
  const albumId = track.source==='local' ? '' : track.albumId || (!album?.isVirtual ? album?.id : '');
  const index = track.trackIndex >= 0 ? track.trackIndex : track.index;
  const rule = await api('/api/experience/music-rules',{file:track.filePath, albumId, trackIndex:index,
    trackId:track.itemId || track.id, expectedKey:track.experienceKey || ''});
  if (!rule?.ok) throw Error(rule?.message || 'Source unavailable. Refresh the library.');
  if (rule.empty && !rule.alternative) throw Error('Empty source. Check download progress or choose another recording.');
  return rule;
}
const trackIsLocal=tr=>tr.source!=='online';
async function preflightWebAudio(url) {
  const probe=document.createElement('audio');
  try {
    await new Promise((resolve,reject)=>{
      const timer=setTimeout(()=>reject(Error('Timed out while checking the recording.')),6000);
      probe.oncanplay=()=>{clearTimeout(timer);resolve();};
      probe.onerror=()=>{clearTimeout(timer);reject(Error('Web Audio could not decode the selected recording.'));};
      probe.preload='auto';
      probe.src=url;
    });
  } finally {probe.oncanplay=probe.onerror=null;probe.removeAttribute('src');probe.load();}
}
function browserEffects(rule) {
  if (!analyser || !audioCtx) {
    if (rule.dynamics !== 'original') throw Error('Web Audio filters unavailable. Choose mpv in Experience.');
    return;
  }
  analyser.disconnect();
  if (rule.dynamics==='night') {
    const compressor=audioCtx.createDynamicsCompressor();
    compressor.threshold.value=-18;
    compressor.ratio.value=4;
    compressor.attack.value=0.015;
    compressor.release.value=0.25;
    analyser.connect(compressor).connect(audioCtx.destination);
  } else if(rule.dynamics==='voice') {
    const gain=audioCtx.createGain(), eq=audioCtx.createBiquadFilter();
    gain.gain.value=10**(-3/20);
    eq.type='peaking';eq.frequency.value=2200;eq.gain.value=3;
    analyser.connect(gain).connect(eq).connect(audioCtx.destination);
  } else analyser.connect(audioCtx.destination);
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
  if (!jukebox.active || !jukebox.playing || jukebox.direct || document.hidden) {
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

export async function playOstAlbum(albumId, startTrack = 0, expectedKey = '', expectedTitle = '') {
  const request = ++albumGeneration;
  let r;
  try { r = await api(`/api/music/album?id=${encodeURIComponent(albumId)}`); }
  catch (error) {return request===albumGeneration ? playbackError(error?.message) : false;}
  if (request !== albumGeneration) return false;
  if (!r?.ok || !r.album?.tracks?.length) return playbackError('Refresh this local album before playing.');
  r.album.tracks = r.album.tracks.map((t,index) => ({
    ...t, index, source:'ost', albumId, trackIndex:t.index ?? index, filePath:t.filePath || t.path || ''
  }));
  const idx=expectedKey ? r.album.tracks.findIndex(t=>t.experienceKey===expectedKey) : startTrack;
  if (!Number.isInteger(idx) || idx<0 || idx>=r.album.tracks.length) return playbackError('This track is no longer in the album.');
  if (!expectedKey && expectedTitle && r.album.tracks[idx].title !== expectedTitle)
    return playbackError('The album order changed. Select the track again.');
  return startTrackAtIndex(idx,r.album);
}

export function resolveTrackPlaybackUrl(tr, mode = 'vocals') {
  if (!tr) return '';
  if (mode === 'instrumental' && tr.instrumentalPath) {
    return universalFileStreamUrl(tr.instrumentalPath);
  }
  if (tr.localAlternative) return universalFileStreamUrl(tr.localAlternative);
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

let albumGeneration=0;
function recordHistory(tr) {
  const generation=++historyGeneration;
    const recSource = tr.source === 'local' ? 'local' : (tr.source === 'online' ? 'online' : 'ost');
    api('/api/music/history/record', {
      source: recSource,
      trackId: String(tr.itemId || tr.id || ''),
      experienceKey: tr.experienceKey || '',
      albumId: String(tr.albumId || (recSource === 'ost' && !jukebox.album?.isVirtual ? (jukebox.album?.id || '') : '')),
      trackIndex: tr.trackIndex >= 0 ? tr.trackIndex : (tr.index ?? 0),
      title: tr.title || 'Track',
      artist: tr.artist || jukebox.album?.gameName || '',
      album: tr.album || jukebox.album?.albumTitle || '',
      format: tr.localAlternative?'mp3':tr.format || jukebox.album?.primaryFormat || '',
      coverUrl: tr.coverUrl || jukebox.album?.coverUrl || '',
      queryOrUrl: tr.queryOrUrl || ''
    }).then(() => {
      api('/api/quick-hub').then(q => { if (q && generation===historyGeneration) store.quickHub = q; }).catch(() => {});
    }).catch(() => {});
}

async function startDirect(id,gen,revision='',scope='title',matchFile='',seek=0) {
  if (handoff) await afterHandoff();
  if (gen!==audioGeneration)return null;
  const previous = jukebox.direct?.sessionId || '';
  const requestedVolume=jukebox.volumePct;
  const prepared=await api('/api/experience',{kind:'music',action:'prepare',id,revision,scope,matchFile,volumePct:requestedVolume});
  if (!prepared?.ok || !prepared.sessionId) throw Error(prepared?.message || 'mpv could not prepare the track.');
  const sessionId=prepared.sessionId;
  if(gen!==audioGeneration) {
    await api(controlUrl,{action:'cancel',sessionId}).catch(()=>{});
    return null;
  }
  const browserPlaying=audioEl && !audioEl.paused && !previous;
  if (browserPlaying) audioEl.pause();
  ++handoffEpoch;
  let release;
  handoff=new Promise(resolve=>{ release=resolve; });
  try {
    const accepted=await api(controlUrl,{action:'start',sessionId,expectedId:previous,value:seek});
    if(!accepted?.ok || accepted.session?.sessionId!==sessionId) throw Error(accepted?.message || 'Playback did not start.');
    if(gen!==audioGeneration) {
      await api(controlUrl,{action:'stop',sessionId}).catch(()=>{});
      if(jukebox.direct?.sessionId===previous) {jukebox.direct=null;jukebox.playing=false;}
      return null;
    }
    if (audioEl) {audioEl.removeAttribute('src');audioEl.load();}
    if (jukebox.volumePct!==requestedVolume) {
      const updated=await api(controlUrl,{action:'volume',sessionId,value:jukebox.volumePct});
      if(updated?.ok && updated.session?.sessionId===sessionId) return updated.session;
    }
    return accepted.session;
  } catch(error) {
    // A reply may be lost after the host has switched players. Query the
    // owned session before resuming the browser or reporting a failure.
    const current=await api(controlUrl,{action:'status'}).catch(()=>null);
    if(current?.session?.sessionId===sessionId) {
      if(gen===audioGeneration) {
        if(audioEl){audioEl.pause();audioEl.removeAttribute('src');audioEl.load();}
        return current.session;
      }
      await api(controlUrl,{action:'stop',sessionId}).catch(()=>{});
      if(jukebox.direct?.sessionId===previous) {jukebox.direct=null;jukebox.playing=false;}
    } else if (browserPlaying && gen===audioGeneration && current?.ok && !current.session) {
      await audioEl.play().catch(()=>{});
    }
    throw error;
  } finally {
    handoff=null;
    ++handoffEpoch;
    release();
  }
}

export async function playExperienceTrack(id,revision,scope) {
  const gen=++audioGeneration;
  ++albumGeneration;
  jukebox.preparing=true;
  jukebox.error='';
  try {
    const session=await startDirect(id,gen,revision,scope);
    if(!session || gen!==audioGeneration)throw Error('Playback cancelled.');
    adoptSession(session);
    recordHistory(jukebox.album.tracks[0]);
    return session;
  } finally {
    if (gen===audioGeneration) {jukebox.preparing=false;syncMediaSessionAndBackend();}
  }
}
export async function startTrackAtIndex(idx,album=jukebox.album,stem=null) {
  if (!album?.tracks?.length || !audioEl || !Number.isInteger(idx)) return false;
  const index = ((idx % album.tracks.length) + album.tracks.length) % album.tracks.length;
  const tr = album.tracks[index];
  const mode = stem?.mode || ((tr.activeStemMode === 'instrumental' && tr.instrumentalPath) ? 'instrumental' : 'vocals');
  const gen=++audioGeneration;
  ++albumGeneration;
  pendingPause=null;
  jukebox.preparing=true;
  jukebox.error='';
  try {
    const single=tr.experienceKey && !tr.filePath && tr.experienceKey===tr.id;
    const rule=single?{external:true,key:tr.experienceKey,dynamics:'original'}:await resolvePlayback(tr,album);
    if(handoff)await afterHandoff();
    if(gen!==audioGeneration)return false;
    if(rule.file) {tr.filePath=rule.file;tr.experienceKey=rule.key;}
    tr.localAlternative=rule.alternative || '';
    if (rule.external) {
      const session=await startDirect(rule.key,gen,'','title',mode==='instrumental'?tr.instrumentalPath:'',stem?.at || 0);
      if(!session || gen!==audioGeneration)return false;
      stateForSession(session);
      if (stem?.paused) await musicCommand('pause');
    } else {
      ensureSpectrum();
      if(audioCtx?.state==='suspended')await audioCtx.resume();
      const url=mode==='instrumental' ? universalFileStreamUrl(tr.instrumentalPath) :
        (tr.localAlternative||rule.file) ? universalFileStreamUrl(tr.localAlternative||rule.file) : resolveTrackPlaybackUrl(tr,mode);
      if(!url)throw Error('No compatible recording.');
      if(gen!==audioGeneration)return false;
      if ((!analyser || !audioCtx) && rule.dynamics!=='original')
        throw Error('Web Audio filters unavailable. Choose mpv in Experience.');
      const previous=audioEl.getAttribute('src');
      const position=audioEl.currentTime;
      const resume=previous && !audioEl.paused && !jukebox.direct;
      const previousRule=jukebox.album?.tracks?.[jukebox.trackIndex]?.webEffects || {dynamics:'original'};
      try {
        if(jukebox.direct) {
          if (typeof document!=='undefined' && document.createElement && trackIsLocal(tr)) await preflightWebAudio(url);
          if(gen!==audioGeneration || !await musicCommand('stop'))return false;
        }
        if(gen!==audioGeneration)return false;
        audioEl.pause();
        browserEffects(rule);
        webAttempt=gen;
        audioEl.src=url;
        audioEl.volume=jukebox.volumePct / 100;
        if(stem?.at)audioEl.currentTime=stem.at;
        if(!stem?.paused)await audioEl.play();
        if(gen!==audioGeneration){
          if (webAttempt===gen && audioEl.getAttribute('src')===url) {
            audioEl.pause();
            audioEl.removeAttribute('src');
            audioEl.load();
            jukebox.playing=false;
            syncMediaSessionAndBackend();
          }
          return false;
        }
        tr.webEffects={dynamics:rule.dynamics};
      } catch(error) {
        if(gen===audioGeneration) {
          audioEl.pause();
          audioEl.removeAttribute('src');
          audioEl.load();
          if(previous && !jukebox.direct) {
            browserEffects(previousRule);
            audioEl.src=previous;
            if(position)audioEl.currentTime=position;
            if(resume)await audioEl.play().catch(()=>{});
          }
        }
        throw error;
      }
      jukebox.alternative=tr.localAlternative?.split(/[\\/]/).pop() || '';
      jukebox.route='Web Audio · Windows default · '+rule.dynamics;
      jukebox.playing=!audioEl.paused;
      jukebox.vocalMode=mode;
      jukebox.curTimeSec=audioEl.currentTime || 0;
      jukebox.durTimeSec=Number.isFinite(audioEl.duration)?audioEl.duration:0;
      jukebox.seekPermille=jukebox.durTimeSec ? Math.round(jukebox.curTimeSec*1000/jukebox.durTimeSec) : 0;
      scheduleSpectrumLoop();
    }
    if(gen!==audioGeneration)return false;
    if (!jukebox.direct)webOwner=gen;
    jukebox.album=album;
    jukebox.trackIndex=index;
    tr.activeStemMode=mode;
    jukebox.active=true;
    if(jukebox.alternative)notify('Empty original. Using local MP3 · '+jukebox.alternative);
    if (pendingPause===gen) {
      if(jukebox.direct)await musicCommand('pause');else audioEl.pause();
      jukebox.playing=jukebox.direct ? !jukebox.direct.paused : !audioEl.paused;
      pendingPause=null;
    }
    if (!stem && jukebox.playing)recordHistory(tr);
    if (rule.legacyMusicChain && jukebox.playing)await maybeApplyUniversalMusicChain(tr,album,gen);
    return true;
  } catch(error) {
    if(gen===audioGeneration) {
      if(!jukebox.direct)jukebox.playing=!audioEl.paused;
      return playbackError(error?.message);
    }
    return false;
  } finally {
    if(gen===audioGeneration){jukebox.preparing=false;syncMediaSessionAndBackend();}
  }
}

export async function switchCurrentTrackStem(targetMode = 'instrumental', instrumentalPath = '') {
  const tr=jukebox.album?.tracks?.[jukebox.trackIndex];
  if (!tr || jukebox.preparing) return false;
  if (instrumentalPath) tr.instrumentalPath=instrumentalPath;
  if (targetMode==='instrumental' && !tr.instrumentalPath) return false;
  return startTrackAtIndex(jukebox.trackIndex,jukebox.album,{
    mode:targetMode==='instrumental'?'instrumental':'vocals',at:jukebox.curTimeSec,paused:!jukebox.playing
  });
}

export function playUniversalTrack(track, queueTracks = null, albumMeta = null) {
  if (!track) return;
  const list = (Array.isArray(queueTracks) && queueTracks.length ? queueTracks : [track]).map((t, idx) => {
    const filePath = t.filePath || t.path || t.raw?.filePath || t.raw?.path || '';
    const src = t.directStreamUrl ? 'online'
      : ['ost','local','online'].includes(t.source) ? t.source
      : t.albumId && t.trackIndex >= 0 && !t.sourceUrl ? 'ost'
      : filePath ? 'local'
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
      experienceKey: t.experienceKey || t.raw?.experienceKey || '',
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
  const sourceRows = Array.isArray(queueTracks) && queueTracks.length ? queueTracks : [track];
  let startIdx = sourceRows.indexOf(track);
  if (startIdx < 0 && track.experienceKey) startIdx = list.findIndex(x=>x.experienceKey===track.experienceKey);
  if (startIdx < 0 && targetId) {
    const matches=list.filter(x=>x.id===targetId);
    if (matches.length===1) startIdx=list.indexOf(matches[0]);
  }
  if (startIdx < 0 && track.filePath) startIdx=list.findIndex(x=>x.filePath===track.filePath);
  if (startIdx < 0) return playbackError('Could not identify this recording in the queue. Select it again.');
  const chosen = list[startIdx];
  const expected = track.experienceKey || track.raw?.experienceKey;
  const path = track.filePath || track.path || track.raw?.filePath || track.raw?.path;
  if ((expected && expected !== chosen.experienceKey) ||
      (path && path.toLowerCase() !== chosen.filePath.toLowerCase()) ||
      (['ost','local','online'].includes(track.source) && track.source !== chosen.source))
    return playbackError('The selected recording changed. Refresh the queue before playing.');
  const album = {
    id: albumMeta?.id || chosen.album || 'queue',
    gameName: albumMeta?.gameName || chosen.artist || (chosen.source === 'online' ? 'Online Stream' : 'Offline Library'),
    albumTitle: albumMeta?.albumTitle || chosen.album || chosen.title,
    primaryFormat: albumMeta?.primaryFormat || chosen.format,
    isVirtual: true,
    coverUrl: albumMeta?.coverUrl || chosen.coverUrl || '',
    tracks: list
  };
  return startTrackAtIndex(startIdx,album);

}

export async function playCustomMusicAlbum(col, startIndex = 0) {
  const items = (col?.items || []).filter(it => it.domain === 'music');
  if (!items.length) return playbackError('This collection has no music tracks.');
  const request = ++albumGeneration;
  const localTracks = store.universalMusicLibrary?.tracks || [];
  const enriched = [];
  let chosen = null;
  try {
    for (const [pos,it] of items.entries()) {
      if (request !== albumGeneration) return false;
      const before = enriched.length;
      const [albumId,index] = String(it.itemId||'').split('::');
      const ost = it.source==='ost' || (!it.source && (store.musicOverview?.ostLibrary?.albums||[]).some(a=>a.id===albumId));
      if (ost) {
        const r = await api('/api/music/album?id='+encodeURIComponent(albumId));
        if (request !== albumGeneration) return false;
        const tracks=r?.album?.tracks || [];
        const wanted=it.experienceKey ? tracks.filter(t=>t.experienceKey===it.experienceKey)
          : index!=null ? tracks.filter(t=>Number(index)===t.index) : tracks;
        if(!wanted.length || (index!=null && !it.experienceKey && it.title && wanted[0].title!==it.title))
          throw Error('A soundtrack entry moved or was removed. Select the track again.');
        for(const t of wanted) enriched.push({...t,albumId,trackIndex:t.index,source:'ost',
          itemId:albumId+'::'+t.index,artist:r.album.gameName,album:r.album.albumTitle,
          filePath:t.filePath||t.path||'',coverUrl:ostCoverUrl(albumId)});
      } else {
        const found=localTracks.filter(lt=>it.experienceKey
          ? lt.experienceKey===it.experienceKey
          : lt.id===it.itemId || (it.queryOrPath && lt.filePath===it.queryOrPath));
        if (it.source==='online' && it.queryOrPath) {
          enriched.push({...it,artist:it.subtitle,source:'online',queryOrUrl:it.queryOrPath});
        } else if(found.length===1 && it.source!=='online') {
          const t=found[0];
          enriched.push({...t,itemId:t.id,source:'local',coverUrl:t.coverPath?universalCoverUrl(t.id):it.coverUrl});
        } else if (it.source==='online') throw Error('This online recording is missing its original reference.');
        else {
          // Leave a missing local item visible. It must never become an online search.
          enriched.push({...it,artist:it.subtitle,source:'local',format:'LOCAL'});
        }
      }
      if(pos===startIndex)chosen=enriched[before];
    }
    if (!chosen) throw Error('Select an available track in the collection.');
    return playUniversalTrack(chosen,enriched,{id:col.id,gameName:'Custom Album',albumTitle:col.name,
      primaryFormat:chosen.format,coverUrl:col.coverUrl || enriched.find(x=>x.coverUrl)?.coverUrl || ''});
  } catch(e) {if(request===albumGeneration)return playbackError(e?.message);return false;}
}

export function jukeboxTogglePlay() {
  if (jukebox.preparing || !jukebox.album) return;
  if (jukebox.direct) return musicCommand('toggle');
  if (!audioEl) return;
  if (audioEl.paused) {
    if(!audioEl.getAttribute('src'))return startTrackAtIndex(jukebox.trackIndex);
    audioEl.play().catch(e=>playbackError(e.message));
  } else audioEl.pause();
}

export async function jukeboxStop() {
  const gen=++audioGeneration;
  ++albumGeneration;
  if(handoff)await afterHandoff();
  if(gen!==audioGeneration)return false;
  jukebox.preparing=false;
  // Retire the browser owner before pause can publish and redeliver queued keys.
  webOwner=gen;
  if (audioEl) { audioEl.pause(); audioEl.removeAttribute('src'); audioEl.load(); }
  if (jukebox.direct && !await musicCommand('stop')) {
    if (gen===audioGeneration) await refreshMusicOwner();
    if (jukebox.direct) return false;
  }
  if (gen!==audioGeneration) return false;
  jukebox.curTimeSec=0;
  jukebox.seekPermille=0;
  jukebox.playing=false;
  jukebox.route='';
  jukebox.alternative='';
  syncMediaSessionAndBackend();
  return true;
}

export function jukeboxNext() {
  const count=jukebox.album?.tracks?.length || 0;
  if (!count) return;
  const change=jukebox.shuffle && count>1 ? 1+Math.floor(Math.random()*(count-1)) : 1;
  return startTrackAtIndex(jukebox.trackIndex+change);
}
export function jukeboxPrev() {
  if(!jukebox.album)return;
  if(jukebox.curTimeSec>3)return jukeboxSeekTo(0);
  return startTrackAtIndex(jukebox.trackIndex-1);
}
export function jukeboxSeekTo(permille) {
  if(!Number.isFinite(Number(permille)) || !jukebox.durTimeSec)return;
  const position=Math.min(1000,Math.max(0,Number(permille)))*jukebox.durTimeSec/1000;
  if (jukebox.direct) return musicCommand('seek',position);
  if(audioEl && Number.isFinite(audioEl.duration))audioEl.currentTime=position;
}
let volumeTimer;
export function jukeboxSetVolume(pct) {
  if(!Number.isFinite(Number(pct)))return;
  jukebox.volumePct=Math.min(100,Math.max(0,Number(pct)));
  if(audioEl)audioEl.volume=jukebox.volumePct/100;
  clearTimeout(volumeTimer);
  const id=jukebox.direct?.sessionId;
  const rev=++volumeRevision;
  volumeChanging=!!id;
  if(id)volumeTimer=setTimeout(async()=>{
    try {if(id===jukebox.direct?.sessionId)await musicCommand('volume',jukebox.volumePct,id);}
    finally {if(rev===volumeRevision)volumeChanging=false;}
  },75);
}
export async function jukeboxClose() {
  if (!await jukeboxStop())return;
  jukebox.active=false;
  jukebox.album=null;
  jukebox.trackIndex=0;
  jukebox.durTimeSec=0;
  jukebox.queueModalOpen=false;
  jukebox.inspectedAlbum=null;
  jukebox.vocalMode='vocals';
  jukebox.error='';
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
  if (!albums.length) return playbackError('There are no local soundtracks to shuffle.');
  const request=++albumGeneration;
  const pick = albums[Math.floor(Math.random() * albums.length)];
  let r;
  try { r = await api(`/api/music/album?id=${encodeURIComponent(pick.id)}`); }
  catch (error) {return request===albumGeneration ? playbackError(error?.message) : false;}
  if (request !== albumGeneration) return false;
  if (!r?.ok || !r.album?.tracks?.length) return playbackError(r?.message || 'No playable recording in this album.');
  return startTrackAtIndex(Math.floor(Math.random() * r.album.tracks.length),r.album);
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

function executeMediaKey(action,fromNative=false) {
  const now=performance.now();
  const bucket=['play','pause','playPause'].includes(action)?'toggle':action;
  const last=lastActionBucketTs[bucket];
  if(last && last.fromNative!==fromNative && now-last.at<280)return false;
  lastActionBucketTs[bucket]={at:now,fromNative};
  if(action==='stop')return jukeboxStop();
  if(jukebox.preparing && bucket==='toggle') {
    const pause=action==='pause' || (action==='playPause' && pendingPause!==audioGeneration);
    pendingPause=pause?audioGeneration:null;
    if(jukebox.direct)return musicCommand(pause?'pause':'play');
    if(pause && audioEl){audioEl.pause();jukebox.playing=false;}
    return true;
  }
  if(!jukebox.active || !jukebox.album)return false;
  switch (action) {
    case 'play': return jukebox.direct ? musicCommand('play') : jukebox.playing || jukeboxTogglePlay();
    case 'pause': return jukebox.direct ? musicCommand('pause') : !jukebox.playing || jukeboxTogglePlay();
    case 'playPause': return jukeboxTogglePlay();
    case 'next': return jukeboxNext();
    case 'prev': return jukeboxPrev();
    default: return false;
  }
}
export function handleGlobalJukeboxMediaKey(action) {
  return executeMediaKey(action) !== false;
}

export async function refreshMusicOwner() {
  const gen=audioGeneration, version=++stateVersion;
  try {
    const res=await api(controlUrl,{action:'status'});
    if (gen===audioGeneration && version===stateVersion && !jukebox.preparing)monitorMusic(res);
  } catch { /* Reconcile on the next heartbeat. */ }
}
const receipts=new Set();
let syncing=false, syncAgain=false;
const ownerId=()=>jukebox.direct?.sessionId || (jukebox.active ? 'web-'+webOwner : '');
async function publishPlaybackState() {
  if(syncing){syncAgain=true;return;}
  syncing=true;
  const owner=ownerId(), gen=audioGeneration, command=controlSeq, transition=handoffEpoch, version=++stateVersion;
  const tr=jukebox.album?.tracks?.[jukebox.trackIndex];
  try {
    const result=await api('/api/audio/jukebox-state',{active:!!jukebox.active,playing:!!(jukebox.active&&jukebox.playing),
      title:tr?.title || jukebox.album?.albumTitle || '',onMusicTab:store.activeTab==='tab-music',
      owner,receipt:[...receipts]});
    if (gen!==audioGeneration || owner!==ownerId())return;
    if (version===stateVersion && command===controlSeq && transition===handoffEpoch)monitorMusic(result?.music);
    if(owner!==ownerId())return;
    for(const entry of result?.pendingCommands || []) {
      if(!entry?.id || receipts.has(entry.id))continue;
      receipts.add(entry.id);
      if(receipts.size>24)receipts.delete(receipts.values().next().value);
      if(entry.owner===owner) {
        const action=executeMediaKey(entry.action,true);
        const generation=audioGeneration;
        await action;
        if (generation!==audioGeneration) break;
      }
    }
  } catch { /* Unacknowledged commands expire at the host. */ }
  finally {
    syncing=false;
    if(syncAgain){syncAgain=false;publishPlaybackState();}
  }
}
function syncOsMedia() {
  try {
    if (typeof navigator !== 'undefined' && 'mediaSession' in navigator) {
      if (!jukebox.active || !jukebox.album) {
        navigator.mediaSession.playbackState = 'none';
        navigator.mediaSession.metadata = null;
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

}
function syncMediaSessionAndBackend() {
  syncOsMedia();
  publishPlaybackState();
}

function ensureMediaSessionHandlers() {
  if (typeof window !== 'undefined') {
    window.__uccDrainMediaKeys = () => publishPlaybackState();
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
      const seek=t=>{if(jukebox.durTimeSec)jukeboxSeekTo(t*1000/jukebox.durTimeSec);};
      safeBind('seekbackward', d=>seek(jukebox.curTimeSec-(d?.seekOffset||10)));
      safeBind('seekforward', d=>seek(jukebox.curTimeSec+(d?.seekOffset||10)));
      safeBind('seekto', d=>seek(d?.seekTime));
    }
  } catch {}

  watch(() => store.activeTab, () => { syncMediaSessionAndBackend(); });

  if (!stateHeartbeatTimer && typeof window !== 'undefined') {
    refreshMusicOwner();
    let counter=0;
    stateHeartbeatTimer = setInterval(() => {
      if(jukebox.direct) {
        publishPlaybackState();
      } else if(++counter%5===0 && (jukebox.active || store.activeTab==='tab-music')) {
        syncMediaSessionAndBackend();
      }
    }, 450);
  }
}
