<script setup>
import { ref, computed, onMounted } from 'vue';
import { store, clearLogs, openAutoTuneModal, openCollectionPicker, notify } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';
import KaraokeLyricsPanel from './KaraokeLyricsPanel.vue';
import {
  jukebox, fmtSec, bindJukeboxDom, jukeboxTogglePlay, jukeboxStop, jukeboxNext, jukeboxPrev,
  jukeboxSeekTo, jukeboxSetVolume, jukeboxClose, currentJukeboxCover, playOstAlbum,
  startTrackAtIndex, playUniversalTrack
} from '../composables/useJukebox';

const audioRef = ref(null);
const canvasRef = ref(null);
const lyricsOpen = ref(false);

onMounted(() => {
  bindJukeboxDom(audioRef.value, canvasRef.value);
});

const currentTrack = computed(() => {
  if (!jukebox.album || !jukebox.album.tracks?.length) return null;
  return jukebox.album.tracks[jukebox.trackIndex] || null;
});

function keyRoot(k) {
  const s = String(k || '').trim();
  if (!s || s === 'Unknown') return '';
  return s.split(/\s+/)[0].toLowerCase();
}

const currentMeta = computed(() => {
  const tr = currentTrack.value;
  const al = jukebox.album;
  if (!tr && !al) return null;
  const locals = store.universalMusicLibrary?.tracks || [];
  const osts = store.musicOverview?.ostLibrary?.albums || [];
  const trId = String(tr?.itemId || tr?.id || '');
  const trTitle = String(tr?.title || '').toLowerCase();
  const trArtist = String(tr?.artist || al?.gameName || '').toLowerCase();
  const albId = String(tr?.albumId || (!al?.isVirtual ? al?.id : '') || '');
  const albTitle = String(tr?.album || al?.albumTitle || '').toLowerCase();

  const localHit = locals.find(lt =>
    (trId && String(lt.id) === trId) ||
    (trTitle && String(lt.title || '').toLowerCase() === trTitle && (!trArtist || String(lt.artist || '').toLowerCase() === trArtist))
  );
  if (localHit) {
    return {
      bpm: localHit.bpm || 0,
      musicalKey: localHit.musicalKey && localHit.musicalKey !== 'Unknown' ? localHit.musicalKey : '',
      energy: localHit.energy || 0,
      mood: Array.isArray(localHit.mood) ? localHit.mood : [],
      genre: localHit.genre || '',
      excludeId: String(localHit.id),
      excludeAlbumId: ''
    };
  }
  const ostHit = osts.find(a =>
    (albId && String(a.id) === albId) ||
    (albTitle && String(a.albumTitle || '').toLowerCase() === albTitle)
  );
  if (ostHit) {
    return {
      bpm: ostHit.bpm || 0,
      musicalKey: ostHit.musicalKey && ostHit.musicalKey !== 'Unknown' ? ostHit.musicalKey : '',
      energy: ostHit.energy || 0,
      mood: Array.isArray(ostHit.mood) ? ostHit.mood : [],
      genre: ostHit.genre || '',
      excludeId: '',
      excludeAlbumId: String(ostHit.id)
    };
  }
  return { bpm: 0, musicalKey: '', energy: 0, mood: [], genre: '', excludeId: trId, excludeAlbumId: albId };
});

function queueSimilarVibe() {
  const m = currentMeta.value;
  if (!m) return;
  const cBpm = m.bpm || 0;
  const cKey = String(m.musicalKey || '').toLowerCase();
  const cRoot = keyRoot(m.musicalKey);
  const cMoods = new Set((m.mood || []).map(x => String(x).toLowerCase()));
  const cGenre = String(m.genre || '').toLowerCase();
  const cEnergy = m.energy || 0;

  const candidates = [];
  const locals = store.universalMusicLibrary?.tracks || [];
  const osts = store.musicOverview?.ostLibrary?.albums || [];

  const scoreItem = (x) => {
    let sc = 0;
    const xBpm = x.bpm || 0;
    if (cBpm > 0 && xBpm > 0) {
      const d = Math.abs(cBpm - xBpm);
      if (d <= 6) sc += 35;
      else if (d <= 12) sc += 25;
      else if (d <= 20) sc += 12;
      else if (d <= 30) sc += 4;
    }
    const xMoods = Array.isArray(x.mood) ? x.mood : [];
    for (const md of xMoods) {
      if (cMoods.has(String(md).toLowerCase())) sc += 20;
    }
    const xKey = x.musicalKey && x.musicalKey !== 'Unknown' ? String(x.musicalKey).toLowerCase() : '';
    if (cKey && xKey) {
      if (cKey === xKey) sc += 18;
      else if (cRoot && cRoot === keyRoot(x.musicalKey)) sc += 10;
    }
    if (cEnergy > 0 && x.energy > 0 && Math.abs(cEnergy - x.energy) <= 18) sc += 10;
    const xGenre = String(x.genre || '').toLowerCase();
    if (cGenre && xGenre && (xGenre === cGenre || xGenre.includes(cGenre) || cGenre.includes(xGenre))) sc += 12;
    return sc;
  };

  for (const lt of locals) {
    if (m.excludeId && String(lt.id) === m.excludeId) continue;
    const sc = scoreItem(lt);
    candidates.push({
      score: sc,
      hasMeta: (lt.bpm > 0 ? 1 : 0) + ((lt.mood || []).length ? 1 : 0),
      item: {
        id: lt.id,
        itemId: lt.id,
        filePath:lt.filePath || lt.path || '',
        title: lt.title,
        artist: lt.artist || lt.album || 'Local Track',
        album: lt.album || 'Local Library',
        format: lt.format || 'LOCAL',
        sizeMb: lt.sizeMb || 0,
        source: 'local',
        coverPath: lt.coverPath || '',
        durationSec: lt.durationSec || 0
      }
    });
  }

  for (const a of osts) {
    if (m.excludeAlbumId && String(a.id) === m.excludeAlbumId) continue;
    const sc = scoreItem(a);
    candidates.push({
      score: sc,
      hasMeta: (a.bpm > 0 ? 1 : 0) + ((a.mood || []).length ? 1 : 0),
      item: {
        id: `ost_${a.id}_0`,
        itemId: `${a.id}::0`,
        albumId: a.id,
        trackIndex: 0,
        title: a.albumTitle,
        artist: a.gameName,
        album: a.albumTitle,
        format: a.primaryFormat || 'OST',
        sizeMb: a.totalSizeMb || 0,
        source: 'ost'
      }
    });
  }

  candidates.sort((a, b) => (b.score - a.score) || (b.hasMeta - a.hasMeta));
  const matched = candidates.filter(x => x.score > 0).slice(0, 20);
  const picks = (matched.length ? matched : candidates.slice(0, 12)).map(x => x.item);
  if (!picks.length) {
    notify('No other local tracks or OST albums available to queue.', true);
    return;
  }
  const vibeTag = [
    cBpm > 0 ? `~${cBpm} BPM` : '',
    m.musicalKey || '',
    (m.mood || []).slice(0, 2).join('/')
  ].filter(Boolean).join(' • ') || 'Library Mix';
  playUniversalTrack(picks[0], picks, {
    id: 'similar-vibe',
    gameName: 'Similar Vibe',
    albumTitle: vibeTag,
    primaryFormat: 'MIX'
  });
  notify(matched.length
    ? `Queued ${picks.length} similar-vibe tracks (${vibeTag})!`
    : `Current track has no BPM/mood tags yet — queued ${picks.length} mix picks from your library.`);
}

function addCurrentTrackToAlbum() {
  const tr = currentTrack.value;
  if (!tr || !jukebox.album) return;
  const isVirtual = !!jukebox.album.isVirtual;
  const itemId = isVirtual ? (tr.itemId || tr.id) : `${jukebox.album.id}::${tr.index}`;
  openCollectionPicker('music', {
    itemId,
    experienceKey: tr.experienceKey || '',
    title: tr.title,
    subtitle: tr.artist || jukebox.album.gameName || '',
    coverUrl: currentJukeboxCover(),
    source: isVirtual ? (tr.source || 'online') : 'ost',
    queryOrPath: tr.queryOrUrl || `${tr.artist || jukebox.album.gameName || ''} - ${tr.title}`,
    trackIndex: isVirtual ? (tr.trackIndex ?? -1) : tr.index,
    durationSec: tr.durationSec || Math.round(jukebox.durTimeSec || 0)
  });
}

const logFilter = ref('all');
const logQuery = ref('');
const copiedState = ref(false);

function catClass(l) {
  if (l?.isError) return 'log-cat-err';
  const c = String(l?.category || '').toLowerCase();
  if (c === 'click' || c === 'toggle') return 'log-cat-click';
  if (c === 'nav') return 'log-cat-nav';
  if (c === 'discover' || c === 'hydra' || c === 'metadata') return 'log-cat-discover';
  if (c === 'notice' || c === 'autotune' || c === 'system') return 'log-cat-ok';
  return 'log-cat-api';
}

const filteredLogs = computed(() => {
  const mode = logFilter.value;
  const q = logQuery.value.trim().toLowerCase();
  return (store.logs || []).filter(l => {
    const c = String(l.category || '').toLowerCase();
    if (mode === 'clicks' && c !== 'click' && c !== 'toggle' && c !== 'nav') return false;
    if (mode === 'errors' && !l.isError) return false;
    if (mode === 'api' && (c === 'click' || c === 'toggle' || c === 'nav' || c === 'notice')) return false;
    if (q) {
      const blob = `${l.time} ${l.category} ${l.title} ${l.detail || ''}`.toLowerCase();
      if (!blob.includes(q)) return false;
    }
    return true;
  });
});

const errorCount = computed(() => (store.logs || []).filter(l => l.isError).length);

async function copyLogs() {
  const text = filteredLogs.value
    .map(l => `[${l.time}] [${l.category}] ${l.title}${l.detail ? '\n  ' + l.detail : ''}`)
    .join('\n');
  try {
    await navigator.clipboard.writeText(text || '(No activity log entries)');
    copiedState.value = true;
    setTimeout(() => { copiedState.value = false; }, 1400);
  } catch {
    notify('Could not access clipboard for Activity Log copy.', true);
  }
}

const latestLog = computed(() => store.logs.length ? store.logs[0] : null);
</script>

<template>
  <div style="grid-column: 1 / -1;">
    <audio ref="audioRef" preload="metadata" crossorigin="anonymous"></audio>

    <KaraokeLyricsPanel v-if="jukebox.active && lyricsOpen" @close="lyricsOpen = false" />

    <div v-show="jukebox.active" class="jukebox-bar">
      <div class="jukebox-meta">
        <img v-if="currentJukeboxCover()" class="jukebox-cover" :src="currentJukeboxCover()" alt="Cover" />
        <div v-else class="jukebox-cover" style="display:flex;align-items:center;justify-content:center;background:var(--bg-input);color:var(--text-indigo);">
          <BreezeIcon name="music" :size="18" />
        </div>
        <div style="min-width:0;">
          <div class="jukebox-track">{{ currentTrack ? `${jukebox.trackIndex + 1}. ${currentTrack.title}` : 'Soundtrack' }}</div>
          <div class="jukebox-album"><span v-if="jukebox.preparing">Loading · </span><span v-if="jukebox.alternative" :title="jukebox.alternative">Local MP3 · </span>{{ currentTrack?.artist || (jukebox.album ? jukebox.album.gameName : '') }} — {{ jukebox.album ? jukebox.album.albumTitle : '' }}</div>
          <div v-if="currentMeta && (currentMeta.bpm > 0 || currentMeta.musicalKey || currentMeta.mood.length)" style="display:flex;gap:3px;flex-wrap:wrap;margin-top:2px;">
            <span v-if="currentMeta.bpm > 0" class="badge badge-amber" style="font-size:8.5px;padding:0 5px;">{{ currentMeta.bpm }} BPM</span>
            <span v-if="currentMeta.musicalKey" class="badge badge-gold" style="font-size:8.5px;padding:0 5px;">{{ currentMeta.musicalKey }}</span>
            <span v-if="currentMeta.energy > 0" class="badge badge-cyan" style="font-size:8.5px;padding:0 5px;">E{{ currentMeta.energy }}</span>
            <span v-for="md in currentMeta.mood.slice(0, 2)" :key="md" class="badge badge-pink" style="font-size:8.5px;padding:0 5px;">{{ md }}</span>
          </div>
        </div>
      </div>

      <canvas ref="canvasRef" v-show="!jukebox.direct" class="jb-spectrum-canvas" width="116" height="30" title="Web Audio spectrum"></canvas>
      <div v-if="jukebox.direct || jukebox.error" style="min-width:94px;max-width:210px;font-size:11px;line-height:1.35;overflow-wrap:anywhere" :title="jukebox.error || jukebox.route" role="status">
        <span v-if="jukebox.error" class="text-amber">{{jukebox.error}}</span>
        <span v-else>{{jukebox.route}}</span>
      </div>

      <div class="jukebox-controls">
        <div class="btn-row">
          <select class="select" v-model="jukebox.repeat" title="Repeat playback" aria-label="Repeat playback" style="width:auto;padding:3px;font-size:11px">
            <option value="off">Repeat off</option><option value="one">Repeat track</option><option value="all">Repeat queue</option>
          </select>
          <button class="btn btn-sm btn-purple" :class="jukebox.shuffle ? 'tab-active' : 'tab-idle'" @click="jukebox.shuffle = !jukebox.shuffle" title="Toggle Shuffle Playback"><BreezeIcon name="shuffle" :size="13" /></button>
          <button class="btn btn-sm btn-cyan" @click="jukeboxPrev" title="Previous Track (Keyboard Media Previous works everywhere)"><BreezeIcon name="skip-back" :size="13" /></button>
          <button class="btn btn-sm btn-emerald" style="min-width:82px;" @click="jukeboxTogglePlay" title="Play / Pause (Keyboard Play/Pause works everywhere)"><BreezeIcon :name="jukebox.playing ? 'pause' : 'play'" :size="13" /> {{ jukebox.playing ? 'Pause' : 'Play' }}</button>
          <button class="btn btn-sm btn-amber" @click="jukeboxStop" title="Stop &amp; Reset to 0:00 (Keyboard Stop works everywhere)"><BreezeIcon name="square" :size="12" /></button>
          <button class="btn btn-sm btn-cyan" @click="jukeboxNext" title="Next Track (Keyboard Media Next works everywhere)"><BreezeIcon name="skip-forward" :size="13" /></button>
          <button class="btn btn-sm btn-indigo" @click="jukebox.inspectedAlbum = jukebox.album; jukebox.queueModalOpen = true" title="Inspect Track Queue"><BreezeIcon name="list" :size="13" /> Queue</button>
          <button class="btn btn-sm btn-gold" :class="lyricsOpen ? 'tab-active' : 'tab-idle'" @click="lyricsOpen = !lyricsOpen" title="Toggle YouTube Music-Style Live Synchronized Lyrics &amp; Up Next Stage (Click any line to seek!)"><BreezeIcon name="subtitles" :size="12" /> Lyrics</button>
          <button v-if="currentTrack" class="btn btn-sm btn-indigo" @click="addCurrentTrackToAlbum" title="Add track to Custom Album / Labels"><BreezeIcon name="plus" :size="12" /> Album</button>
          <button v-if="currentTrack" class="btn btn-sm btn-pink" @click="queueSimilarVibe" title="Queue Similar Vibe tracks (BPM ±12, Key, Mood & Genre)"><BreezeIcon name="sparkles" :size="12" /> Vibe</button>
          <button v-if="jukebox.album" class="btn btn-sm btn-teal" @click="openAutoTuneModal('music', jukebox.album)" title="Configure Audiophile Output &amp; EQ Chain"><BreezeIcon name="sliders" :size="13" /> Chain</button>
        </div>
        <div class="jukebox-timeline">
          <span>{{ fmtSec(jukebox.curTimeSec) }}</span>
          <input type="range" min="0" max="1000" :value="jukebox.seekPermille" title="Seek Track Position" @input="jukeboxSeekTo($event.target.value)" />
          <span>{{ fmtSec(jukebox.durTimeSec) }}</span>
        </div>
      </div>

      <div class="btn-row">
        <span
          v-if="currentTrack"
          class="badge"
          :class="currentTrack.source === 'online' ? 'badge-indigo' : currentTrack.source === 'local' ? 'badge-teal' : 'badge-purple'"
        >
          {{ currentTrack.format }}{{ currentTrack.sizeMb ? ` • ${currentTrack.sizeMb} MB` : '' }}
        </span>
        <input type="range" min="0" max="100" :value="jukebox.volumePct" style="width:76px;" title="Jukebox Volume" @input="jukeboxSetVolume(Number($event.target.value))" />
        <button class="btn btn-sm btn-rose" @click="jukeboxClose" title="Close Jukebox Dock"><BreezeIcon name="x" :size="13" /></button>
      </div>
    </div>

    <!-- Collapsible Activity Console Drawer -->
    <footer class="console-drawer">
      <div class="console-bar" data-no-click-log title="Toggle Live Activity &amp; API Diagnostics Console" @click="store.consoleOpen = !store.consoleOpen">
        <div class="console-summary">
          <strong>Activity Log</strong>
          <span class="console-count">{{ store.logs.length }}</span>
          <span v-if="errorCount" class="console-count err">{{ errorCount }} err</span>
          <span v-if="latestLog" class="console-latest" :class="{ err: latestLog.isError }">
            <span class="log-cat" :class="catClass(latestLog)">{{ latestLog.category }}</span>
            [{{ latestLog.time }}] {{ latestLog.title }}
          </span>
          <span v-else class="console-latest muted">Ready — Every click, navigation, and action logs here</span>
        </div>
        <div class="btn-row" data-no-click-log>
          <button class="btn btn-sm btn-cyan" data-no-click-log title="Copy filtered Activity Log entries to clipboard" @click.stop="copyLogs"><BreezeIcon name="copy" :size="11" /> {{ copiedState ? 'Copied' : 'Copy' }}</button>
          <button class="btn btn-sm btn-amber" data-no-click-log title="Clear in-memory Activity Log list" @click.stop="clearLogs">Clear</button>
          <span style="display:inline-flex;align-items:center;color:var(--text-cyan);"><BreezeIcon :name="store.consoleOpen ? 'chevron-down' : 'chevron-up'" :size="13" /></span>
        </div>
      </div>
      <div v-if="store.consoleOpen" class="console-body">
        <div class="console-filter-row" data-no-click-log>
          <button class="btn btn-sm btn-cyan" :class="logFilter === 'all' ? 'tab-active' : 'tab-idle'" data-no-click-log title="Show all logged events" @click="logFilter = 'all'">All ({{ store.logs.length }})</button>
          <button class="btn btn-sm btn-indigo" :class="logFilter === 'clicks' ? 'tab-active' : 'tab-idle'" data-no-click-log title="Show UI clicks and tab navigations" @click="logFilter = 'clicks'">Clicks &amp; Nav</button>
          <button class="btn btn-sm btn-teal" :class="logFilter === 'api' ? 'tab-active' : 'tab-idle'" data-no-click-log title="Show C# backend API requests and timings" @click="logFilter = 'api'">API &amp; Backend</button>
          <button class="btn btn-sm btn-rose" :class="logFilter === 'errors' ? 'tab-active' : 'tab-idle'" data-no-click-log title="Show only failed calls or warnings" @click="logFilter = 'errors'">Errors ({{ errorCount }})</button>
          <input v-model="logQuery" type="text" class="console-search" placeholder="Filter logs..." />
        </div>
        <div v-if="!filteredLogs.length" class="log-empty">No matching activity entries yet.</div>
        <div v-for="(l, idx) in filteredLogs" :key="idx" class="log-line" :class="{ err: l.isError }">
          <span class="log-cat" :class="catClass(l)">{{ l.category }}</span>
          <strong>[{{ l.time }}] {{ l.title }}</strong><span v-if="l.detail" class="log-detail">{{ '\n' + l.detail }}</span>
        </div>
      </div>
    </footer>

    <!-- OST Track Queue Modal -->
    <div v-if="jukebox.queueModalOpen && jukebox.inspectedAlbum" class="modal-backdrop" @click.self="jukebox.queueModalOpen = false">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
          <h2 style="font-size:16.5px;font-weight:800;">
            {{ jukebox.inspectedAlbum.gameName }} — {{ jukebox.inspectedAlbum.albumTitle }} ({{ jukebox.inspectedAlbum.tracks?.length || 0 }} {{ jukebox.inspectedAlbum.primaryFormat }} Tracks)
          </h2>
          <button class="btn btn-sm btn-rose" @click="jukebox.queueModalOpen = false" title="Close Queue Modal"><BreezeIcon name="x" :size="13" /></button>
        </div>
        <div class="btn-row" style="margin-bottom:12px;">
          <button class="btn btn-sm btn-emerald" @click="jukebox.inspectedAlbum.isVirtual ? startTrackAtIndex(0) : playOstAlbum(jukebox.inspectedAlbum.id, 0); jukebox.queueModalOpen = false">Play Entire Album</button>
          <button class="btn btn-sm btn-teal" @click="jukebox.queueModalOpen = false; openAutoTuneModal('music', jukebox.inspectedAlbum)">Review audio settings</button>
        </div>
        <div style="max-height:55vh;overflow-y:auto;">
          <div v-for="t in jukebox.inspectedAlbum.tracks" :key="t.index" class="setting-row" style="padding:6px 4px;">
            <div>
              <span style="color:var(--text-dim);margin-right:8px;">{{ t.index + 1 }}.</span>
              <strong>{{ t.title }}</strong>
              <span style="font-size:11px;color:var(--text-muted);margin-left:6px;">{{ t.artist ? t.artist + ' • ' : '' }}{{ t.format }}{{ t.sizeMb ? ` • ${t.sizeMb} MB` : '' }}</span>
            </div>
            <button class="btn btn-sm btn-emerald" @click="jukebox.inspectedAlbum.isVirtual ? startTrackAtIndex(t.index) : playOstAlbum(jukebox.inspectedAlbum.id, t.index)">Play</button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>
