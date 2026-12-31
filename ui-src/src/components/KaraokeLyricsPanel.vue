<script setup>
import { ref, computed, watch, nextTick, onMounted, onUnmounted } from 'vue';
import { api, notify } from '../stores/appStore';
import {
  jukebox, jukeboxTogglePlay, jukeboxPrev, jukeboxNext, jukeboxSeekTo,
  startTrackAtIndex, switchCurrentTrackStem, currentJukeboxCover, fmtSec
} from '../composables/useJukebox';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  tvMode: { type: Boolean, default: false },
  fullStage: { type: Boolean, default: false },
  closable: { type: Boolean, default: true }
});
const emit = defineEmits(['close']);

const rightTab = ref('lyrics'); // 'lyrics' | 'upnext' | 'sync'
const loading = ref(false);
const lyricsData = ref(null);
const localOffsetMs = ref(0);
const customDraft = ref('');
const savingCustom = ref(false);
const stemBusy = ref(false);
const autoSyncBusy = ref(false);
const transcribeBusy = ref(false);
const instrumentalByKey = ref({});
const listEl = ref(null);
const userScrollPaused = ref(false);
let scrollResumeTimer = null;

// Live Qobuz Desktop Hi-Res -> YouTube-Music-Style Synchronized Lyrics Bridge
const qobuzLiveTrack = ref(null);
const qobuzPlayheadSec = ref(0);
const followLiveQobuz = ref(false);
const qobuzBusy = ref(false);
let qobuzPollTimer = null;
let qobuzPollInFlight = false;

const localJukeboxTrack = computed(() => {
  if (!jukebox.album || !jukebox.album.tracks?.length) return null;
  return jukebox.album.tracks[jukebox.trackIndex] || null;
});

const isQobuzDriving = computed(() => {
  if (!qobuzLiveTrack.value) return false;
  if (followLiveQobuz.value) return true;
  if (!localJukeboxTrack.value) return true;
  if (!jukebox.playing && qobuzLiveTrack.value.isPlaying) return true;
  return false;
});

const currentTrack = computed(() =>
  isQobuzDriving.value ? qobuzLiveTrack.value : localJukeboxTrack.value
);

async function pollLiveQobuz() {
  if (qobuzPollInFlight) return;
  if (!followLiveQobuz.value && localJukeboxTrack.value && jukebox.playing) return;
  qobuzPollInFlight = true;
  try {
    const r = await api('/api/qobuz/live-now-playing?lyrics=0');
    const hasActiveTrack = Boolean(r?.ok && (r?.hasTrack ?? r?.running) && String(r?.title || '').trim());
    if (hasActiveTrack) {
      qobuzPlayheadSec.value = Number(r.estimatedPositionSec || 0);
      qobuzLiveTrack.value = {
        title: r.title,
        artist: r.artist || '',
        album: r.album || '',
        durationSec: Number(r.durationSec || 0),
        coverUrl: r.coverUrl || '',
        isPlaying: r.isPlaying !== false,
        isHiRes: !!r.isHiRes,
        format: r.bitDepth && r.sampleRate
          ? `${r.bitDepth}-bit / ${Math.round(r.sampleRate / 100) / 10}kHz`
          : (r.isHiRes ? 'Hi-Res FLAC' : ''),
        isQobuzLive: true
      };
    } else {
      qobuzLiveTrack.value = null;
      if (followLiveQobuz.value) followLiveQobuz.value = false;
    }
  } catch {} finally {
    qobuzPollInFlight = false;
  }
}

async function sendQobuzTransport(action) {
  if (qobuzBusy.value) return;
  qobuzBusy.value = true;
  try {
    const r = await api('/api/qobuz/transport', { action });
    if (r && !r.ok) notify(r.message || 'Qobuz transport command failed.', true);
    setTimeout(pollLiveQobuz, 350);
  } finally {
    qobuzBusy.value = false;
  }
}

async function nudgeQobuzPlayhead(deltaSec) {
  if (qobuzBusy.value) return;
  const maxDur = qobuzLiveTrack.value?.durationSec || 0;
  let nextPos = Math.max(0, qobuzPlayheadSec.value + deltaSec);
  if (maxDur > 0) nextPos = Math.min(maxDur, nextPos);
  qobuzBusy.value = true;
  try {
    const r = await api('/api/qobuz/sync-playhead', { positionSec: nextPos });
    if (r?.ok) {
      qobuzPlayheadSec.value = typeof r.estimatedPositionSec === 'number' ? r.estimatedPositionSec : nextPos;
    } else {
      notify(r?.message || 'Could not sync Qobuz playhead.', true);
    }
  } finally {
    qobuzBusy.value = false;
  }
}

onMounted(() => {
  pollLiveQobuz();
  qobuzPollTimer = setInterval(pollLiveQobuz, 1500);
});

onUnmounted(() => {
  if (scrollResumeTimer) clearTimeout(scrollResumeTimer);
  if (qobuzPollTimer) clearInterval(qobuzPollTimer);
});

const queueTracks = computed(() => jukebox.album?.tracks || []);

const coverArtUrl = computed(() => {
  const tr = currentTrack.value;
  if (tr?.isQobuzLive) return tr.coverUrl || '';
  return tr?.coverUrl || currentJukeboxCover() || jukebox.album?.coverUrl || '';
});

const trackKey = computed(() => {
  const tr = currentTrack.value;
  if (!tr) return '';
  if (tr.isQobuzLive) {
    return `qobuz|${tr.artist || ''}|${tr.title || ''}`;
  }
  const artist = tr.artist || jukebox.album?.gameName || '';
  return `${artist}|${tr.title || ''}|${tr.id || tr.index || 0}`;
});

const displayTitle = computed(() =>
  lyricsData.value?.cleanTitle || currentTrack.value?.title || 'Select a song to start'
);

const displayArtist = computed(() =>
  lyricsData.value?.cleanArtist || currentTrack.value?.artist || (currentTrack.value?.isQobuzLive ? 'Qobuz Hi-Res Desktop' : (jukebox.album?.gameName || 'Unified Music Jukebox'))
);

const displayAlbum = computed(() =>
  currentTrack.value?.album || (currentTrack.value?.isQobuzLive ? '' : (jukebox.album?.albumTitle || ''))
);

const currentInstrumentalPath = computed(() => {
  const tr = currentTrack.value;
  if (!tr) return '';
  return tr.instrumentalPath || (tr.filePath ? instrumentalByKey.value[tr.filePath] : '') || instrumentalByKey.value[trackKey.value] || '';
});

const activeVocalMode = computed(() =>
  (jukebox.vocalMode === 'instrumental' && currentInstrumentalPath.value) ? 'instrumental' : 'vocals'
);

const hasLocalAudioFile = computed(() => !!currentTrack.value?.filePath);

const syncQualityBadge = computed(() => {
  const d = lyricsData.value;
  if (!d?.ok) return null;
  if (d.source === 'local_lrc_sidecar') return { text: 'Local .LRC Exact', cls: 'badge-emerald' };
  if (d.durationMatch === 'auto_synced_to_audio' || d.source === 'vocal_onset_synced' || d.source === 'lrclib_live_vocal_synced') {
    return { text: 'Vocal-Onset Synced ✓', cls: 'badge-emerald' };
  }
  if (d.durationMatch === 'ai_transcribed_exact') return { text: 'Whisper AI Exact .LRC ✓', cls: 'badge-emerald' };
  if (d.synced && d.durationMatch === 'exact') return { text: 'Studio Duration Match ✓', cls: 'badge-emerald' };
  if (d.synced && d.durationMatch === 'close') return { text: 'Time-Synced LRC', cls: 'badge-cyan' };
  if (d.synced && d.durationMatch === 'intro_delta') {
    const sign = (d.durationDeltaSec || 0) > 0 ? '+' : '';
    return { text: `Intro Δ ${sign}${d.durationDeltaSec}s — Click Auto-Sync`, cls: 'badge-amber' };
  }
  if (d.instrumental) return { text: 'Instrumental', cls: 'badge-indigo' };
  if (d.plainLyrics) return { text: 'Unsynced Lyrics', cls: 'badge-amber' };
  return null;
});

async function fetchLyrics() {
  const tr = currentTrack.value;
  if (!tr) {
    lyricsData.value = null;
    return;
  }
  loading.value = true;
  userScrollPaused.value = false;
  try {
    const artist = tr.artist || jukebox.album?.gameName || '';
    const album = tr.album || jukebox.album?.albumTitle || '';
    const dur = tr.durationSec || jukebox.durTimeSec || 0;
    const q = new URLSearchParams({
      artist,
      title: tr.title || '',
      album,
      duration: String(Math.round(dur)),
      filePath: tr.filePath || ''
    });
    const r = await api(`/api/wave4/music/lyrics?${q.toString()}`);
    lyricsData.value = r;
    if (typeof r?.offsetMs === 'number') localOffsetMs.value = r.offsetMs;
    syncDraftFromLyrics(r);
  } catch (err) {
    lyricsData.value = { ok: false, message: err?.message || 'Could not load lyrics.' };
  } finally {
    loading.value = false;
  }
}

function syncDraftFromLyrics(r) {
  if (r?.lines?.length) {
    customDraft.value = r.lines
      .map(l => {
        const m = Math.floor(l.timeSec / 60);
        const s = (l.timeSec % 60).toFixed(2).padStart(5, '0');
        return `[${String(m).padStart(2, '0')}:${s}] ${l.text}`;
      })
      .join('\n');
  } else {
    customDraft.value = r?.plainLyrics || '';
  }
}

watch(trackKey, (k) => {
  if (k) fetchLyrics();
  else lyricsData.value = null;
}, { immediate: true });

const stageCurTimeSec = computed(() =>
  isQobuzDriving.value ? qobuzPlayheadSec.value : (jukebox.curTimeSec || 0)
);

const stageDurTimeSec = computed(() =>
  isQobuzDriving.value ? (qobuzLiveTrack.value?.durationSec || 0) : (jukebox.durTimeSec || 0)
);

const effectivePlayheadSec = computed(() =>
  stageCurTimeSec.value - (localOffsetMs.value / 1000.0)
);

const isInOpeningIntro = computed(() => {
  const lines = lyricsData.value?.lines;
  if (!Array.isArray(lines) || !lines.length) return false;
  return lines[0].timeSec > 1.2 && effectivePlayheadSec.value + 0.12 < lines[0].timeSec;
});

const activeLineIndex = computed(() => {
  const lines = lyricsData.value?.lines;
  if (!Array.isArray(lines) || !lines.length) return -1;
  const effSec = effectivePlayheadSec.value;
  let idx = -1;
  for (let i = 0; i < lines.length; i++) {
    if (effSec + 0.08 >= lines[i].timeSec) idx = i;
    else break;
  }
  return idx;
});

const activeLineProgressPct = computed(() => {
  const lines = lyricsData.value?.lines;
  const idx = activeLineIndex.value;
  if (!Array.isArray(lines) || idx < 0 || idx >= lines.length) return 0;
  const start = lines[idx].timeSec;
  const end = idx + 1 < lines.length
    ? lines[idx + 1].timeSec
    : Math.max(start + 4.0, stageDurTimeSec.value || start + 4.0);
  const span = Math.max(0.4, end - start);
  return Math.max(0, Math.min(100, Math.round(((effectivePlayheadSec.value - start) / span) * 100)));
});

function scrollActiveLineToCenter(smooth = true) {
  const idx = activeLineIndex.value;
  if (idx < 0 || !listEl.value || rightTab.value !== 'lyrics') return;
  const container = listEl.value;
  const activeDom = container.querySelector(`[data-lyric-idx="${idx}"]`);
  if (!activeDom) return;
  const targetTop = activeDom.offsetTop - (container.clientHeight / 2) + (activeDom.clientHeight / 2);
  container.scrollTo({
    top: Math.max(0, targetTop),
    behavior: smooth ? 'smooth' : 'auto'
  });
}

function onUserManualScroll() {
  userScrollPaused.value = true;
  if (scrollResumeTimer) clearTimeout(scrollResumeTimer);
  scrollResumeTimer = setTimeout(() => {
    userScrollPaused.value = false;
    scrollActiveLineToCenter(true);
  }, 4500);
}

function resumeAutoScrollNow() {
  if (scrollResumeTimer) clearTimeout(scrollResumeTimer);
  userScrollPaused.value = false;
  scrollActiveLineToCenter(true);
}

watch(activeLineIndex, async (idx) => {
  if (idx < 0 || userScrollPaused.value) return;
  await nextTick();
  scrollActiveLineToCenter(true);
});

watch(rightTab, async (tab) => {
  if (tab === 'lyrics') {
    await nextTick();
    scrollActiveLineToCenter(false);
  }
});

async function seekToLine(line) {
  if (!line) return;
  const targetSec = Math.max(0, line.timeSec + (localOffsetMs.value / 1000.0));
  if (isQobuzDriving.value) {
    userScrollPaused.value = false;
    qobuzBusy.value = true;
    try {
      const r = await api('/api/qobuz/sync-playhead', { positionSec: targetSec });
      if (r?.ok) {
        qobuzPlayheadSec.value = typeof r.estimatedPositionSec === 'number' ? r.estimatedPositionSec : targetSec;
      }
    } finally {
      qobuzBusy.value = false;
    }
    return;
  }
  if (!jukebox.durTimeSec || jukebox.durTimeSec <= 0) return;
  const permille = Math.max(0, Math.min(1000, Math.round((targetSec / jukebox.durTimeSec) * 1000)));
  userScrollPaused.value = false;
  jukeboxSeekTo(permille);
}

async function adjustOffset(deltaMs) {
  localOffsetMs.value = Math.max(-30000, Math.min(30000, localOffsetMs.value + deltaMs));
  try {
    await api('/api/wave4/config', { globalLyricsOffsetMs: localOffsetMs.value });
  } catch {}
}

async function runAutoVocalSync() {
  const tr = currentTrack.value;
  if (!tr?.filePath || autoSyncBusy.value) return;
  autoSyncBusy.value = true;
  try {
    notify(`Scanning vocal onset envelope (260–3400 Hz) in '${displayTitle.value}'...`);
    const artist = tr.artist || jukebox.album?.gameName || '';
    const r = await api('/api/wave4/music/lyrics/auto-sync', {
      artist,
      title: tr.title || '',
      filePath: tr.filePath
    });
    notify(r?.message || 'Vocal onset sync finished.', !r?.ok);
    if (r?.ok) {
      localOffsetMs.value = 0;
      lyricsData.value = { ...(lyricsData.value || {}), ...r };
      syncDraftFromLyrics(lyricsData.value);
      await nextTick();
      scrollActiveLineToCenter(true);
    }
  } catch (err) {
    notify(err?.message || 'Vocal onset sync failed.', true);
  } finally {
    autoSyncBusy.value = false;
  }
}

async function runAiTranscribeLyrics() {
  const tr = currentTrack.value;
  if (!tr?.filePath || transcribeBusy.value) return;
  transcribeBusy.value = true;
  try {
    notify(`Transcribing time-synced .LRC lyrics from '${displayTitle.value}' via Whisper AI...`);
    const artist = tr.artist || jukebox.album?.gameName || '';
    const r = await api('/api/wave4/music/lyrics/transcribe', {
      artist,
      title: tr.title || '',
      filePath: tr.filePath
    });
    notify(r?.message || 'Whisper .LRC transcription finished.', !r?.ok);
    if (r?.ok) {
      localOffsetMs.value = 0;
      lyricsData.value = { ...(lyricsData.value || {}), ...r };
      syncDraftFromLyrics(lyricsData.value);
      rightTab.value = 'lyrics';
      await nextTick();
      scrollActiveLineToCenter(false);
    }
  } catch (err) {
    notify(err?.message || 'AI lyrics transcription failed.', true);
  } finally {
    transcribeBusy.value = false;
  }
}

async function saveCustom() {
  const tr = currentTrack.value;
  if (!tr || !customDraft.value.trim()) return;
  savingCustom.value = true;
  try {
    const artist = tr.artist || jukebox.album?.gameName || '';
    const r = await api('/api/wave4/music/lyrics/save', {
      artist,
      title: tr.title || '',
      lyrics: customDraft.value,
      filePath: tr.filePath || ''
    });
    notify(r?.message || 'Saved lyrics.', !r?.ok);
    if (r?.ok) {
      rightTab.value = 'lyrics';
      await fetchLyrics();
    }
  } finally {
    savingCustom.value = false;
  }
}

async function createInstrumentalTrack() {
  const tr = currentTrack.value;
  if (!tr?.filePath || stemBusy.value) return;
  stemBusy.value = true;
  try {
    const r = await api('/api/wave5/gpu-media/karaoke-instrumental', { path: tr.filePath });
    const outPath = r?.outputPath || r?.instrumentalPath || '';
    if (r?.ok && outPath) {
      tr.instrumentalPath = outPath;
      instrumentalByKey.value = {
        ...instrumentalByKey.value,
        [tr.filePath]: outPath,
        [trackKey.value]: outPath
      };
      if(!await switchCurrentTrackStem('instrumental', outPath))return;
      notify(r?.message || 'Instrumental karaoke stem ready — switched live to Instrumental!', false);
    } else {
      notify(r?.message || 'Could not create instrumental stem.', true);
    }
  } finally {
    stemBusy.value = false;
  }
}

async function selectVocalStemMode(mode) {
  const instPath = currentInstrumentalPath.value;
  if (mode === 'instrumental' && !instPath) {
    createInstrumentalTrack();
    return;
  }
  const ok = await switchCurrentTrackStem(mode, instPath);
  if (ok) {
    notify(mode === 'instrumental'
      ? 'Switched live to Instrumental stem (timestamp preserved).'
      : 'Switched live to Original Song Vocals (timestamp preserved).');
  }
}
</script>

<template>
  <div class="ytm-stage" :class="{ 'ytm-tv': props.tvMode, 'ytm-full': props.fullStage }">
    <!-- Blurred Ambient Album-Art Backdrop (YouTube Music Signature Atmosphere) -->
    <div
      v-if="coverArtUrl"
      class="ytm-ambient-bg"
      :style="{ backgroundImage: `url('${coverArtUrl}')` }"
    ></div>

    <div class="ytm-grid">
      <!-- LEFT COLUMN: ALBUM ARTWORK, SONG/INSTRUMENTAL PILL, TRACK META & TRANSPORT -->
      <div class="ytm-player-col">
        <!-- YouTube Music Top Mode Pill: Song (Vocals) vs Instrumental vs Follow Live Qobuz -->
        <div v-if="currentTrack || qobuzLiveTrack" class="ytm-mode-pill">
          <template v-if="localJukeboxTrack && !isQobuzDriving">
            <button
              class="ytm-mode-btn"
              :class="{ active: activeVocalMode === 'vocals' }"
              @click="selectVocalStemMode('vocals')"
            >
              <BreezeIcon name="music" :size="12" /> Song
            </button>
            <button
              v-if="localJukeboxTrack?.filePath || currentInstrumentalPath"
              class="ytm-mode-btn"
              :class="{ active: activeVocalMode === 'instrumental' }"
              :disabled="stemBusy"
              title="Switch seamlessly between full Song vocals and AI Instrumental stem"
              @click="selectVocalStemMode('instrumental')"
            >
              <BreezeIcon name="mic" :size="12" /> {{ stemBusy ? 'Mixing Stem…' : 'Instrumental' }}
            </button>
          </template>
          <button
            v-if="qobuzLiveTrack"
            class="ytm-mode-btn"
            :class="{ active: isQobuzDriving }"
            title="Follow live Qobuz Desktop Hi-Res playback &amp; scroll synchronized lyrics"
            @click="followLiveQobuz = !isQobuzDriving; if (followLiveQobuz) pollLiveQobuz()"
          >
            <BreezeIcon name="radio" :size="12" /> Follow Live Qobuz
          </button>
        </div>

        <div class="ytm-art-card" @click="isQobuzDriving ? sendQobuzTransport('playPause') : jukeboxTogglePlay()">
          <img v-if="coverArtUrl" :src="coverArtUrl" class="ytm-art-img" :alt="displayTitle" />
          <div v-else class="ytm-art-fallback">
            <BreezeIcon name="music" :size="props.tvMode ? 64 : 46" />
          </div>
          <div v-if="currentTrack" class="ytm-art-play-hint">
            <BreezeIcon :name="(isQobuzDriving ? currentTrack.isPlaying : jukebox.playing) ? 'pause' : 'play'" :size="22" />
          </div>
        </div>

        <div class="ytm-meta-block">
          <div class="ytm-song-title" :title="displayTitle">{{ displayTitle }}</div>
          <div class="ytm-song-artist" :title="displayArtist">
            {{ displayArtist }}<span v-if="displayAlbum && displayAlbum !== displayTitle"> • {{ displayAlbum }}</span>
          </div>
          <div v-if="currentTrack" class="ytm-badges">
            <span v-if="currentTrack.isQobuzLive" class="badge badge-gold" style="font-weight:800;letter-spacing:0.4px;">QOBUZ HI-RES LIVE</span>
            <span v-if="syncQualityBadge" class="badge" :class="syncQualityBadge.cls">{{ syncQualityBadge.text }}</span>
            <span v-if="localOffsetMs !== 0" class="badge badge-indigo">{{ localOffsetMs > 0 ? `+${localOffsetMs}` : localOffsetMs }} ms</span>
            <span v-if="currentTrack.format" class="badge badge-teal">{{ currentTrack.format }}</span>
          </div>
        </div>

        <!-- Inline Scrubber & Transport (Targeted Qobuz Live vs Local Jukebox) -->
        <div v-if="currentTrack && currentTrack.isQobuzLive" class="ytm-transport">
          <div class="ytm-scrubber-row" style="justify-content:space-between;">
            <span class="ytm-time">{{ fmtSec(stageCurTimeSec) }}</span>
            <div style="flex:1;height:4px;border-radius:4px;background:rgba(255,255,255,0.16);overflow:hidden;">
              <div
                :style="{
                  width: stageDurTimeSec > 0 ? `${Math.min(100, Math.round((stageCurTimeSec / stageDurTimeSec) * 100))}%` : '100%',
                  height: '100%',
                  background: 'linear-gradient(90deg, var(--cyan, #22d3ee), #ffffff)'
                }"
              ></div>
            </div>
            <span class="ytm-time">{{ stageDurTimeSec > 0 ? fmtSec(stageDurTimeSec) : 'LIVE' }}</span>
          </div>
          <div class="ytm-ctrl-btns">
            <button class="btn btn-sm btn-teal" :disabled="qobuzBusy" title="Nudge Qobuz lyrics playhead -1s" @click="nudgeQobuzPlayhead(-1)">-1s</button>
            <button class="btn btn-sm btn-cyan" :disabled="qobuzBusy" title="Qobuz Previous Track" @click="sendQobuzTransport('prev')">
              <BreezeIcon name="skip-back" :size="14" />
            </button>
            <button class="ytm-play-fab" :disabled="qobuzBusy" title="Qobuz Play / Pause" @click="sendQobuzTransport('playPause')">
              <BreezeIcon :name="currentTrack.isPlaying ? 'pause' : 'play'" :size="17" />
            </button>
            <button class="btn btn-sm btn-cyan" :disabled="qobuzBusy" title="Qobuz Next Track" @click="sendQobuzTransport('next')">
              <BreezeIcon name="skip-forward" :size="14" />
            </button>
            <button class="btn btn-sm btn-teal" :disabled="qobuzBusy" title="Nudge Qobuz lyrics playhead +1s" @click="nudgeQobuzPlayhead(1)">+1s</button>
          </div>
        </div>
        <div v-else-if="currentTrack" class="ytm-transport">
          <div class="ytm-scrubber-row">
            <span class="ytm-time">{{ fmtSec(jukebox.curTimeSec) }}</span>
            <input
              type="range"
              min="0"
              max="1000"
              :value="jukebox.seekPermille"
              class="ytm-slider"
              title="Seek song position"
              @input="jukeboxSeekTo($event.target.value)"
            />
            <span class="ytm-time">{{ fmtSec(jukebox.durTimeSec) }}</span>
          </div>
          <div class="ytm-ctrl-btns">
            <button
              class="btn btn-sm btn-purple"
              :class="jukebox.shuffle ? 'tab-active' : 'tab-idle'"
              title="Shuffle"
              @click="jukebox.shuffle = !jukebox.shuffle"
            ><BreezeIcon name="shuffle" :size="13" /></button>
            <button class="btn btn-sm btn-cyan" title="Previous" @click="jukeboxPrev">
              <BreezeIcon name="skip-back" :size="14" />
            </button>
            <button class="ytm-play-fab" :title="jukebox.playing ? 'Pause' : 'Play'" @click="jukeboxTogglePlay">
              <BreezeIcon :name="jukebox.playing ? 'pause' : 'play'" :size="17" />
            </button>
            <button class="btn btn-sm btn-cyan" title="Next" @click="jukeboxNext">
              <BreezeIcon name="skip-forward" :size="14" />
            </button>
            <button
              v-if="hasLocalAudioFile && lyricsData?.lines?.length"
              class="btn btn-sm btn-teal"
              :disabled="autoSyncBusy"
              title="Auto-align lyric timestamps to actual vocal onset in audio (fixes YouTube music-video intros!)"
              @click="runAutoVocalSync"
            >
              <BreezeIcon name="sparkles" :size="12" /> {{ autoSyncBusy ? 'Syncing…' : 'Auto-Sync' }}
            </button>
          </div>
        </div>
      </div>

      <!-- RIGHT COLUMN: YOUTUBE MUSIC TABS (LYRICS | UP NEXT | SYNC & EDIT) -->
      <div class="ytm-right-col">
        <div class="ytm-tabs-bar">
          <div class="ytm-tabs">
            <button
              class="ytm-tab"
              :class="{ active: rightTab === 'lyrics' }"
              @click="rightTab = 'lyrics'"
            >LYRICS</button>
            <button
              class="ytm-tab"
              :class="{ active: rightTab === 'upnext' }"
              @click="rightTab = 'upnext'"
            >UP NEXT ({{ queueTracks.length }})</button>
            <button
              class="ytm-tab"
              :class="{ active: rightTab === 'sync' }"
              @click="rightTab = 'sync'"
            >SYNC &amp; EDIT</button>
          </div>
          <div class="btn-row">
            <button
              v-if="currentTrack"
              class="btn btn-sm btn-cyan"
              :disabled="loading"
              title="Reload synced lyrics"
              @click="fetchLyrics"
            ><BreezeIcon name="refresh" :size="12" /></button>
            <button
              v-if="!props.tvMode && props.closable"
              class="btn btn-sm btn-rose"
              title="Close Lyrics View"
              @click="emit('close')"
            ><BreezeIcon name="x" :size="12" /></button>
          </div>
        </div>

        <!-- TAB 1: YOUTUBE MUSIC LIVE SYNCHRONIZED LYRICS -->
        <div v-if="rightTab === 'lyrics'" class="ytm-tab-body">
          <button
            v-if="userScrollPaused && lyricsData?.lines?.length"
            class="ytm-resume-scroll-pill"
            @click="resumeAutoScrollNow"
          >
            <BreezeIcon name="refresh" :size="11" /> Sync to Current Line
          </button>

          <div v-if="!currentTrack" class="ytm-empty-state">
            <BreezeIcon name="music" :size="30" />
            <div style="font-size:15px;font-weight:700;color:var(--text-main);margin-top:6px;">Nothing Playing Right Now</div>
            <div>Pick any song, downloaded track, or game OST in My Music to experience YouTube Music live synchronized lyrics.</div>
          </div>

          <div v-else-if="loading" class="ytm-empty-state">
            <div class="ytm-intro-dots active"><span></span><span></span><span></span></div>
            <div>Matching studio duration &amp; loading synchronized lyrics…</div>
          </div>

          <div
            v-else-if="lyricsData?.ok && lyricsData.lines?.length"
            ref="listEl"
            class="ytm-lyrics-scroll"
            @wheel.passive="onUserManualScroll"
            @touchmove.passive="onUserManualScroll"
          >
            <div class="ytm-scroll-spacer-top"></div>

            <!-- YouTube Music Animated Intro Dots while waiting for first vocal line -->
            <div
              v-if="lyricsData.lines[0].timeSec > 1.2"
              class="ytm-lyric-row ytm-dots-row"
              :class="{ active: isInOpeningIntro, past: !isInOpeningIntro && activeLineIndex >= 0 }"
              title="Jump to first vocal line"
              @click="seekToLine(lyricsData.lines[0])"
            >
              <div class="ytm-intro-dots" :class="{ active: isInOpeningIntro }">
                <span></span><span></span><span></span>
              </div>
            </div>

            <div
              v-for="(ln, idx) in lyricsData.lines"
              :key="`${idx}_${ln.timeSec}`"
              :data-lyric-idx="idx"
              class="ytm-lyric-row"
              :class="{
                active: idx === activeLineIndex,
                past: activeLineIndex >= 0 && idx < activeLineIndex,
                upcoming: idx > activeLineIndex
              }"
              title="Click to jump song playback to this line"
              @click="seekToLine(ln)"
            >
              <div class="ytm-lyric-text">{{ ln.text }}</div>
              <span class="ytm-lyric-hover-ts">{{ fmtSec(ln.timeSec) }}</span>
              <div v-if="idx === activeLineIndex" class="ytm-active-progress">
                <div class="ytm-active-progress-fill" :style="{ width: `${activeLineProgressPct}%` }"></div>
              </div>
            </div>

            <div class="ytm-lyric-source-footer">
              Source: {{ lyricsData.source === 'local_lrc_sidecar' ? 'Local .LRC Sidecar' : 'LRCLIB Synchronized Lyrics' }}
              <template v-if="hasLocalAudioFile">
                • <button class="ytm-inline-link" :disabled="autoSyncBusy" @click="runAutoVocalSync">Auto-Sync to Audio</button>
              </template>
            </div>
            <div class="ytm-scroll-spacer-bottom"></div>
          </div>

          <div v-else-if="lyricsData?.ok && lyricsData.instrumental" class="ytm-empty-state">
            <div class="ytm-intro-dots active"><span></span><span></span><span></span></div>
            <div style="font-size:16px;font-weight:800;color:var(--text-main);">Instrumental Track</div>
            <div>No vocal lyrics for this composition.</div>
          </div>

          <div v-else-if="lyricsData?.ok && lyricsData.plainLyrics" class="ytm-lyrics-scroll ytm-plain-scroll">
            <div class="ytm-unsynced-banner">
              <span>Unsynced lyrics loaded — timestamps not available on LRCLIB for this cut.</span>
              <button
                v-if="hasLocalAudioFile"
                class="btn btn-sm btn-emerald"
                :disabled="transcribeBusy"
                @click="runAiTranscribeLyrics"
              >
                <BreezeIcon name="sparkles" :size="11" /> {{ transcribeBusy ? 'Generating .LRC…' : 'AI Generate Synced .LRC' }}
              </button>
            </div>
            <div v-for="(pl, idx) in lyricsData.plainLyrics.split('\n')" :key="idx" class="ytm-plain-line">
              {{ pl || ' ' }}
            </div>
          </div>

          <div v-else class="ytm-empty-state">
            <BreezeIcon name="subtitles" :size="26" />
            <div style="font-size:14.5px;font-weight:700;color:var(--text-main);margin-top:4px;">
              {{ lyricsData?.message || 'No synchronized lyrics found online for this track yet.' }}
            </div>
            <div class="btn-row" style="justify-content:center;margin-top:10px;flex-wrap:wrap;">
              <button
                v-if="hasLocalAudioFile"
                class="btn btn-emerald"
                :disabled="transcribeBusy"
                title="Transcribe exact time-synced .LRC lyrics directly from the audio file via Cloud Turbo Whisper v3 or Local Whisper"
                @click="runAiTranscribeLyrics"
              >
                <BreezeIcon name="sparkles" :size="13" /> {{ transcribeBusy ? 'Transcribing Audio -> .LRC…' : 'Generate Synced .LRC from Audio (Whisper AI)' }}
              </button>
              <button class="btn btn-indigo" @click="rightTab = 'sync'">
                <BreezeIcon name="edit" :size="12" /> Paste / Edit .LRC
              </button>
            </div>
          </div>
        </div>

        <!-- TAB 2: UP NEXT QUEUE (YOUTUBE MUSIC RIGHT-PANE QUEUE) -->
        <div v-else-if="rightTab === 'upnext'" class="ytm-tab-body ytm-upnext-list">
          <div v-if="!queueTracks.length" class="ytm-empty-state">
            Queue is empty — play any album, playlist, or song to populate Up Next.
          </div>
          <div
            v-for="(qt, qIdx) in queueTracks"
            :key="`${qt.id || qIdx}_${qIdx}`"
            class="ytm-queue-row"
            :class="{ current: qIdx === jukebox.trackIndex }"
            @click="startTrackAtIndex(qIdx)"
          >
            <div class="ytm-queue-idx">
              <BreezeIcon v-if="qIdx === jukebox.trackIndex" :name="jukebox.playing ? 'volume-2' : 'pause'" :size="14" />
              <span v-else>{{ qIdx + 1 }}</span>
            </div>
            <div style="min-width:0;flex:1;">
              <div class="ytm-queue-title">{{ qt.title }}</div>
              <div class="ytm-queue-sub">{{ qt.artist || jukebox.album?.gameName || '' }}</div>
            </div>
            <span v-if="qt.durationSec > 0" class="ytm-time">{{ fmtSec(qt.durationSec) }}</span>
            <span v-if="qt.format" class="badge badge-teal" style="font-size:9.5px;">{{ qt.format }}</span>
          </div>
        </div>

        <!-- TAB 3: VOCAL-ONSET SYNC & OFFLINE .LRC EDITOR -->
        <div v-else class="ytm-tab-body ytm-sync-pane">
          <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;gap:8px;margin-bottom:10px;">
            <div class="btn-row" style="flex-wrap:wrap;">
              <span style="font-size:12px;font-weight:700;">Timing Offset:</span>
              <button class="btn btn-sm btn-teal" @click="adjustOffset(-500)">-500ms</button>
              <button class="btn btn-sm btn-teal" @click="adjustOffset(-150)">-150ms</button>
              <span class="badge badge-indigo" style="min-width:68px;text-align:center;">
                {{ localOffsetMs >= 0 ? `+${localOffsetMs}` : localOffsetMs }} ms
              </span>
              <button class="btn btn-sm btn-teal" @click="adjustOffset(150)">+150ms</button>
              <button class="btn btn-sm btn-teal" @click="adjustOffset(500)">+500ms</button>
              <button v-if="localOffsetMs !== 0" class="btn btn-sm btn-amber" @click="adjustOffset(-localOffsetMs)">Reset 0ms</button>
            </div>
            <div class="btn-row" style="flex-wrap:wrap;">
              <button
                v-if="hasLocalAudioFile"
                class="btn btn-sm btn-emerald"
                :disabled="autoSyncBusy"
                title="Detect vocal entry in audio file and align .LRC timestamps permanently"
                @click="runAutoVocalSync"
              >
                <BreezeIcon name="sparkles" :size="11" /> {{ autoSyncBusy ? 'Syncing Vocal Onset…' : 'Auto-Sync to Vocal Onset' }}
              </button>
              <button
                v-if="hasLocalAudioFile"
                class="btn btn-sm btn-purple"
                :disabled="transcribeBusy"
                title="Generate fresh [mm:ss.xx] synced .LRC lines directly from the song audio"
                @click="runAiTranscribeLyrics"
              >
                <BreezeIcon name="mic" :size="11" /> {{ transcribeBusy ? 'Transcribing…' : 'AI Transcribe Audio -> .LRC' }}
              </button>
            </div>
          </div>

          <textarea
            v-model="customDraft"
            class="input ytm-lrc-editor"
            rows="9"
            placeholder="Paste [00:12.40] time-synced .LRC lines or plain lyrics here — saves directly as a sidecar .lrc next to your song!"
          ></textarea>
          <div class="btn-row" style="margin-top:8px;justify-content:flex-end;">
            <button class="btn btn-sm btn-emerald" :disabled="savingCustom || !currentTrack" @click="saveCustom">
              <BreezeIcon name="save" :size="12" /> {{ savingCustom ? 'Saving .LRC…' : 'Save Offline .LRC Sidecar' }}
            </button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.ytm-stage {
  position: relative;
  overflow: hidden;
  border-radius: 16px;
  border: 1px solid var(--border-glow, var(--border));
  background: linear-gradient(145deg, rgba(12, 14, 24, 0.94), rgba(18, 20, 34, 0.96));
  padding: 16px 20px;
  margin-bottom: 12px;
  box-shadow: 0 16px 40px rgba(0, 0, 0, 0.42);
}
.ytm-stage.ytm-full {
  min-height: 540px;
  padding: 22px 26px;
}
.ytm-stage.ytm-tv {
  min-height: 64vh;
  padding: 26px 34px;
  border-radius: 22px;
}
.ytm-ambient-bg {
  position: absolute;
  inset: -40px;
  background-size: cover;
  background-position: center;
  filter: blur(56px) saturate(1.6) brightness(0.32);
  opacity: 0.55;
  pointer-events: none;
  z-index: 0;
}
.ytm-grid {
  position: relative;
  z-index: 1;
  display: grid;
  grid-template-columns: 290px minmax(0, 1fr);
  gap: 26px;
  align-items: stretch;
}
.ytm-full .ytm-grid {
  grid-template-columns: 330px minmax(0, 1fr);
  gap: 32px;
}
.ytm-tv .ytm-grid {
  grid-template-columns: 360px minmax(0, 1fr);
  gap: 38px;
}
@media (max-width: 860px) {
  .ytm-grid, .ytm-full .ytm-grid {
    grid-template-columns: 1fr;
  }
}

/* Left Column: YouTube Music Artwork + Transport */
.ytm-player-col {
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 12px;
}
.ytm-mode-pill {
  display: inline-flex;
  background: rgba(255, 255, 255, 0.08);
  border: 1px solid rgba(255, 255, 255, 0.14);
  border-radius: 999px;
  padding: 3px;
  gap: 3px;
}
.ytm-mode-btn {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  border: none;
  background: transparent;
  color: rgba(255, 255, 255, 0.68);
  font-size: 11.5px;
  font-weight: 700;
  padding: 5px 13px;
  border-radius: 999px;
  cursor: pointer;
  transition: all 0.18s ease;
}
.ytm-mode-btn.active {
  background: rgba(255, 255, 255, 0.18);
  color: #ffffff;
  box-shadow: 0 2px 10px rgba(0, 0, 0, 0.28);
}
.ytm-art-card {
  position: relative;
  width: 210px;
  height: 210px;
  border-radius: 14px;
  overflow: hidden;
  box-shadow: 0 18px 38px rgba(0, 0, 0, 0.52);
  border: 1px solid rgba(255, 255, 255, 0.12);
  cursor: pointer;
  background: rgba(255, 255, 255, 0.04);
}
.ytm-full .ytm-art-card {
  width: 268px;
  height: 268px;
}
.ytm-tv .ytm-art-card {
  width: 300px;
  height: 300px;
}
.ytm-art-img {
  width: 100%;
  height: 100%;
  object-fit: cover;
  display: block;
}
.ytm-art-fallback {
  width: 100%;
  height: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  color: var(--text-indigo);
  background: radial-gradient(circle at 30% 30%, rgba(124, 140, 255, 0.24), rgba(15, 18, 32, 0.92));
}
.ytm-art-play-hint {
  position: absolute;
  inset: 0;
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(0, 0, 0, 0.35);
  color: #fff;
  opacity: 0;
  transition: opacity 0.18s ease;
}
.ytm-art-card:hover .ytm-art-play-hint {
  opacity: 1;
}
.ytm-meta-block {
  width: 100%;
  text-align: center;
}
.ytm-song-title {
  font-size: 17px;
  font-weight: 800;
  color: #ffffff;
  line-height: 1.25;
  display: -webkit-box;
  -webkit-line-clamp: 2;
  -webkit-box-orient: vertical;
  overflow: hidden;
}
.ytm-song-artist {
  font-size: 12.5px;
  color: rgba(255, 255, 255, 0.72);
  margin-top: 3px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.ytm-badges {
  display: flex;
  justify-content: center;
  gap: 5px;
  flex-wrap: wrap;
  margin-top: 7px;
}
.ytm-transport {
  width: 100%;
  margin-top: 2px;
}
.ytm-scrubber-row {
  display: flex;
  align-items: center;
  gap: 8px;
}
.ytm-slider {
  flex: 1;
  accent-color: #ffffff;
  cursor: pointer;
}
.ytm-time {
  font-size: 11px;
  font-family: monospace;
  color: rgba(255, 255, 255, 0.65);
  min-width: 34px;
}
.ytm-ctrl-btns {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
  margin-top: 8px;
  flex-wrap: wrap;
}
.ytm-play-fab {
  width: 40px;
  height: 40px;
  border-radius: 50%;
  border: none;
  background: #ffffff;
  color: #0d101b;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  box-shadow: 0 6px 18px rgba(0, 0, 0, 0.38);
  transition: transform 0.14s ease;
}
.ytm-play-fab:hover {
  transform: scale(1.06);
}

/* Right Column: YouTube Music Tabs + Flowing Lyrics */
.ytm-right-col {
  display: flex;
  flex-direction: column;
  min-width: 0;
  min-height: 310px;
}
.ytm-full .ytm-right-col {
  min-height: 490px;
}
.ytm-tabs-bar {
  display: flex;
  justify-content: space-between;
  align-items: center;
  border-bottom: 1px solid rgba(255, 255, 255, 0.12);
  margin-bottom: 8px;
  gap: 10px;
}
.ytm-tabs {
  display: flex;
  gap: 20px;
}
.ytm-tab {
  background: transparent;
  border: none;
  border-bottom: 2px solid transparent;
  padding: 8px 2px 10px;
  font-size: 12.5px;
  font-weight: 800;
  letter-spacing: 0.8px;
  color: rgba(255, 255, 255, 0.55);
  cursor: pointer;
  transition: all 0.16s ease;
}
.ytm-tab:hover {
  color: rgba(255, 255, 255, 0.88);
}
.ytm-tab.active {
  color: #ffffff;
  border-bottom-color: #ffffff;
}

.ytm-tab-body {
  position: relative;
  flex: 1;
  display: flex;
  flex-direction: column;
  min-height: 0;
}
.ytm-resume-scroll-pill {
  position: absolute;
  top: 8px;
  right: 14px;
  z-index: 4;
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 6px 13px;
  border-radius: 999px;
  border: 1px solid rgba(255, 255, 255, 0.24);
  background: rgba(18, 22, 36, 0.92);
  color: #ffffff;
  font-size: 11.5px;
  font-weight: 700;
  cursor: pointer;
  box-shadow: 0 6px 18px rgba(0, 0, 0, 0.45);
}

.ytm-lyrics-scroll {
  height: 295px;
  overflow-y: auto;
  padding: 0 14px 0 6px;
  mask-image: linear-gradient(to bottom, transparent 0%, black 10%, black 88%, transparent 100%);
  -webkit-mask-image: linear-gradient(to bottom, transparent 0%, black 10%, black 88%, transparent 100%);
}
.ytm-full .ytm-lyrics-scroll {
  height: 455px;
}
.ytm-tv .ytm-lyrics-scroll {
  height: 56vh;
}
.ytm-scroll-spacer-top {
  height: 85px;
}
.ytm-scroll-spacer-bottom {
  height: 120px;
}

.ytm-lyric-row {
  position: relative;
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 14px;
  padding: 9px 14px;
  margin: 4px 0;
  border-radius: 12px;
  cursor: pointer;
  transition: opacity 0.24s ease, transform 0.24s cubic-bezier(0.22, 1, 0.36, 1), color 0.22s ease, background 0.18s ease;
  transform-origin: left center;
}
.ytm-lyric-text {
  font-size: 20px;
  font-weight: 800;
  line-height: 1.38;
  letter-spacing: -0.01em;
  color: rgba(255, 255, 255, 0.46);
  transition: color 0.22s ease, text-shadow 0.22s ease;
}
.ytm-full .ytm-lyric-text {
  font-size: 23px;
}
.ytm-tv .ytm-lyric-text {
  font-size: 31px;
}
.ytm-lyric-row.past .ytm-lyric-text {
  color: rgba(255, 255, 255, 0.30);
}
.ytm-lyric-row:hover {
  background: rgba(255, 255, 255, 0.06);
}
.ytm-lyric-row:hover .ytm-lyric-text {
  color: rgba(255, 255, 255, 0.90);
}
.ytm-lyric-row.active {
  transform: scale(1.02);
  background: rgba(255, 255, 255, 0.055);
}
.ytm-lyric-row.active .ytm-lyric-text {
  color: #ffffff;
  text-shadow: 0 0 24px rgba(255, 255, 255, 0.30);
}
.ytm-lyric-hover-ts {
  font-size: 11px;
  font-family: monospace;
  color: rgba(255, 255, 255, 0.55);
  opacity: 0;
  flex-shrink: 0;
  transition: opacity 0.16s ease;
}
.ytm-lyric-row:hover .ytm-lyric-hover-ts,
.ytm-lyric-row.active .ytm-lyric-hover-ts {
  opacity: 0.85;
}
.ytm-active-progress {
  position: absolute;
  left: 14px;
  right: 14px;
  bottom: 2px;
  height: 2px;
  border-radius: 2px;
  background: rgba(255, 255, 255, 0.12);
  overflow: hidden;
}
.ytm-active-progress-fill {
  height: 100%;
  background: linear-gradient(90deg, var(--cyan, #22d3ee), #ffffff);
  transition: width 0.09s linear;
}

/* Animated Musical Intro Dots (• • •) */
.ytm-intro-dots {
  display: inline-flex;
  align-items: center;
  gap: 7px;
  padding: 4px 2px;
}
.ytm-intro-dots span {
  width: 9px;
  height: 9px;
  border-radius: 50%;
  background: rgba(255, 255, 255, 0.35);
}
.ytm-intro-dots.active span {
  background: #ffffff;
  animation: ytmDotPulse 1.2s infinite ease-in-out;
}
.ytm-intro-dots.active span:nth-child(2) {
  animation-delay: 0.2s;
}
.ytm-intro-dots.active span:nth-child(3) {
  animation-delay: 0.4s;
}
@keyframes ytmDotPulse {
  0%, 80%, 100% { transform: scale(0.75); opacity: 0.45; }
  40% { transform: scale(1.2); opacity: 1; }
}

.ytm-lyric-source-footer {
  margin-top: 22px;
  padding: 8px 14px;
  font-size: 11.5px;
  color: rgba(255, 255, 255, 0.45);
}
.ytm-inline-link {
  background: none;
  border: none;
  color: var(--text-cyan);
  font-size: 11.5px;
  font-weight: 700;
  cursor: pointer;
  padding: 0;
  text-decoration: underline;
}

.ytm-plain-scroll {
  padding-top: 10px;
}
.ytm-unsynced-banner {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
  padding: 8px 12px;
  margin-bottom: 12px;
  border-radius: 10px;
  background: rgba(245, 158, 11, 0.14);
  border: 1px solid rgba(245, 158, 11, 0.38);
  font-size: 12px;
  color: #fde68a;
}
.ytm-plain-line {
  font-size: 17px;
  font-weight: 600;
  line-height: 1.65;
  color: rgba(255, 255, 255, 0.86);
  padding: 2px 8px;
}

.ytm-upnext-list {
  max-height: 310px;
  overflow-y: auto;
  gap: 4px;
  padding-right: 4px;
}
.ytm-full .ytm-upnext-list {
  max-height: 455px;
}
.ytm-queue-row {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 8px 10px;
  border-radius: 9px;
  cursor: pointer;
  transition: background 0.15s ease;
}
.ytm-queue-row:hover {
  background: rgba(255, 255, 255, 0.07);
}
.ytm-queue-row.current {
  background: rgba(255, 255, 255, 0.12);
}
.ytm-queue-idx {
  width: 24px;
  text-align: center;
  font-size: 12px;
  color: rgba(255, 255, 255, 0.6);
  display: flex;
  align-items: center;
  justify-content: center;
}
.ytm-queue-row.current .ytm-queue-idx {
  color: var(--text-emerald);
}
.ytm-queue-title {
  font-size: 13px;
  font-weight: 700;
  color: #ffffff;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.ytm-queue-sub {
  font-size: 11.5px;
  color: rgba(255, 255, 255, 0.58);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.ytm-sync-pane {
  padding-top: 6px;
}
.ytm-lrc-editor {
  width: 100%;
  font-family: monospace;
  font-size: 12px;
  background: rgba(0, 0, 0, 0.35);
}

.ytm-empty-state {
  flex: 1;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  text-align: center;
  gap: 6px;
  padding: 28px 16px;
  font-size: 13px;
  color: rgba(255, 255, 255, 0.68);
}
</style>
