<script setup>
import { ref, onMounted } from 'vue';
import { api, notify, openExternalUrl } from '../stores/appStore';

const cfgState = ref(null);
const spotifyInput = ref('');
const spotifyBusy = ref(false);
const spotifyResult = ref(null);
const bridgeQuality = ref('flac');
const selectedTrackIdxs = ref([]);

function toggleBridgeTrack(i) {
  const pos = selectedTrackIdxs.value.indexOf(i);
  if (pos >= 0) selectedTrackIdxs.value.splice(pos, 1);
  else selectedTrackIdxs.value.push(i);
}

function selectAllBridgeTracks() {
  selectedTrackIdxs.value = (spotifyResult.value?.tracks || []).map((_, i) => i);
}

async function queueSingleBridgeTrack(t) {
  const q = `${t.artist || ''} ${t.title || ''}`.trim();
  if (!q) return;
  const r = await api('/api/ecosystem/media/spotify-queue-missing', {
    playlistName: spotifyResult.value?.playlistName || 'Imported Playlist',
    queries: [q],
    quality: bridgeQuality.value
  });
  notify(r?.message || `Queued '${q}' (${bridgeQuality.value.toUpperCase()})!`, !r?.ok);
}

async function saveSingleBridgeTrack(t) {
  if (!t?.localPath) return;
  const r = await api('/api/ecosystem/media/spotify-save-playlist', {
    playlistName: spotifyResult.value?.playlistName || 'Imported Playlist',
    localPaths: [t.localPath]
  });
  notify(r?.message || `Saved '${t.title}' to playlist.`, !r?.ok);
}

const titleQuery = ref('');
const resolveKind = ref('ost');
const resolveBusy = ref(false);
const resolveResult = ref(null);

async function loadCfg() {
  try {
    const r = await api('/api/ecosystem/media-deals/config');
    if (r?.ok) cfgState.value = r;
  } catch {}
}

async function saveCfg() {
  if (!cfgState.value?.config) return;
  const r = await api('/api/ecosystem/media-deals/config', cfgState.value.config);
  if (r?.ok) {
    cfgState.value = r;
    notify('Saved YouTube Premium / Auto-OST / Spotify Bridge settings.');
  }
}

async function runSpotifyBridge() {
  if (!spotifyInput.value.trim() || spotifyBusy.value) return;
  spotifyBusy.value = true;
  try {
    const r = await api('/api/ecosystem/media/spotify-bridge', { input: spotifyInput.value });
    spotifyResult.value = r;
    notify(r?.message || 'Matched playlist.', !r?.ok);
  } finally { spotifyBusy.value = false; }
}

async function saveMatchedPlaylist() {
  const tracks = spotifyResult.value?.tracks || [];
  const pool = selectedTrackIdxs.value.length
    ? tracks.filter((_, i) => selectedTrackIdxs.value.includes(i))
    : tracks;
  const paths = pool.filter(t => t.matchedLocally && t.localPath).map(t => t.localPath);
  if (!paths.length) { notify('No matched local tracks to save.', true); return; }
  const r = await api('/api/ecosystem/media/spotify-save-playlist', {
    playlistName: spotifyResult.value?.playlistName || 'Imported Playlist',
    localPaths: paths
  });
  notify(r?.message || 'Saved playlist.', !r?.ok);
}

async function queueMissingTracks() {
  const tracks = spotifyResult.value?.tracks || [];
  const pool = selectedTrackIdxs.value.length
    ? tracks.filter((_, i) => selectedTrackIdxs.value.includes(i))
    : tracks;
  const queries = pool
    .filter(t => !t.matchedLocally)
    .map(t => `${t.artist || ''} ${t.title || ''}`.trim())
    .filter(Boolean);
  if (!queries.length) { notify('All tracks already exist locally!', false); return; }
  const r = await api('/api/ecosystem/media/spotify-queue-missing', {
    playlistName: spotifyResult.value?.playlistName || 'Imported Playlist',
    queries,
    quality: bridgeQuality.value
  });
  notify(r?.message || 'Queued missing tracks.', !r?.ok);
}

async function runResolve() {
  if (!titleQuery.value.trim() || resolveBusy.value) return;
  resolveBusy.value = true;
  try {
    const r = await api('/api/ecosystem/media/resolve', { title: titleQuery.value, kind: resolveKind.value });
    resolveResult.value = r;
    notify(r?.message || 'Resolved media.', !r?.ok);
  } finally { resolveBusy.value = false; }
}

onMounted(loadCfg);
</script>

<template>
  <div class="card accent-purple" style="margin-bottom:14px;">
    <div style="font-weight:700;font-size:15px;margin-bottom:4px;">Spotify &harr; Local FLAC / Qobuz Bridge &amp; YouTube Premium 4K Trailer / Auto-OST</div>
    <div style="font-size:12px;opacity:.8;margin-bottom:10px;">
      Zero Spotify API key needed! Matches local lossless FLAC/MP3 first, with 1-click Qobuz &amp; YouTube Music fallbacks if subscriptions change.
    </div>

    <div v-if="cfgState?.config" class="sub-box" style="margin-bottom:10px;display:flex;flex-wrap:wrap;gap:12px;align-items:center;font-size:12px;">
      <label><input type="checkbox" v-model="cfgState.config.spotifyBridgeEnabled" /> Spotify Bridge</label>
      <label><input type="checkbox" v-model="cfgState.config.ytTrailerBridgeEnabled" /> 4K YouTube Trailer Bridge</label>
      <label>YT Premium Cookies:
        <select v-model="cfgState.config.ytCookiesBrowser" class="inp" style="width:auto;">
          <option value="none">None (Anonymous / No Sub)</option>
          <option value="chrome">Chrome (Signed-in Premium)</option>
          <option value="edge">Edge</option>
          <option value="firefox">Firefox</option>
        </select>
      </label>
      <label>Auto-OST Fallback:
        <select v-model="cfgState.config.preferredOstStreamingFallback" class="inp" style="width:auto;">
          <option value="youtube_music">Local &rarr; YouTube Music &rarr; Qobuz</option>
          <option value="qobuz">Local &rarr; Qobuz &rarr; YouTube Music</option>
          <option value="local_only">100% Local FLAC/MP3 Only</option>
        </select>
      </label>
      <button class="btn btn-sm btn-emerald" @click="saveCfg">Save Preferences</button>
    </div>

    <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(300px,1fr));gap:12px;">
      <div class="sub-box">
        <div style="font-weight:700;font-size:12.5px;margin-bottom:6px;">Spotify Playlist / Tracklist &rarr; Local FLAC + Qobuz Matcher</div>
        <textarea v-model="spotifyInput" rows="3" class="inp" style="width:100%;margin-bottom:6px;" placeholder="Paste public https://open.spotify.com/playlist/... OR offline lines like:&#10;Daft Punk - Derezzed&#10;Mick Gordon - BFG Division"></textarea>
        <div class="btn-row" style="flex-wrap:wrap;gap:6px;">
          <button class="btn btn-sm btn-emerald" :disabled="spotifyBusy" @click="runSpotifyBridge">
            {{ spotifyBusy ? 'Matching Tracks…' : 'Match Against Local FLAC & Qobuz' }}
          </button>
          <select v-model="bridgeQuality" class="inp" style="width:auto;" title="Download format for missing tracks">
            <option value="flac">FLAC Lossless</option>
            <option value="mp3_320">MP3 320k</option>
            <option value="opus_160">Opus 160k</option>
            <option value="m4a_256">AAC 256k</option>
          </select>
          <button v-if="spotifyResult?.matchedLocallyCount > 0" class="btn btn-sm btn-cyan" @click="saveMatchedPlaylist">
            {{ selectedTrackIdxs.length ? 'Save Selected Local' : 'Save All Matched as Playlist' }}
          </button>
          <button v-if="spotifyResult?.missingCount > 0" class="btn btn-sm btn-purple" @click="queueMissingTracks">
            {{ selectedTrackIdxs.length ? `Queue Selected (${bridgeQuality.toUpperCase()})` : `Queue All Missing (${spotifyResult.missingCount})` }}
          </button>
        </div>
        <div v-if="spotifyResult?.ok" style="margin-top:8px;max-height:240px;overflow:auto;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;font-size:12px;margin-bottom:6px;">
            <span><strong>{{ spotifyResult.playlistName }}</strong> — Matched <strong>{{ spotifyResult.matchedLocallyCount }}/{{ spotifyResult.totalTracks }}</strong> locally!</span>
            <div class="btn-row">
              <button class="btn btn-sm btn-cyan" @click="selectAllBridgeTracks">Select All</button>
              <button v-if="selectedTrackIdxs.length" class="btn btn-sm btn-amber" @click="selectedTrackIdxs = []">Clear ({{ selectedTrackIdxs.length }})</button>
            </div>
          </div>
          <div v-for="(t, i) in spotifyResult.tracks || []" :key="i" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:4px 0;border-bottom:1px solid var(--border-subtle);font-size:11.5px;">
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;min-width:0;flex:1;">
              <input type="checkbox" :checked="selectedTrackIdxs.includes(i)" @change="toggleBridgeTrack(i)" />
              <span>{{ t.matchedLocally ? '✓' : '○' }} <strong>{{ t.artist ? `${t.artist} — ` : '' }}{{ t.title }}</strong> <em v-if="t.matchedLocally">({{ t.localFormat }})</em></span>
            </label>
            <span class="btn-row" style="gap:4px;">
              <button v-if="t.matchedLocally" class="btn btn-sm btn-teal" @click="saveSingleBridgeTrack(t)">Save</button>
              <template v-else>
                <button class="btn btn-sm btn-purple" @click="queueSingleBridgeTrack(t)">Download</button>
                <button class="btn btn-sm btn-cyan" @click="openExternalUrl(t.qobuzSearchUrl)">Qobuz</button>
                <button class="btn btn-sm btn-pink" @click="openExternalUrl(t.youTubeMusicSearchUrl)">YT Music</button>
              </template>
            </span>
          </div>
        </div>
      </div>

      <div class="sub-box">
        <div style="font-weight:700;font-size:12.5px;margin-bottom:6px;">Game Auto-OST &amp; Ad-Free 4K Trailer Resolver</div>
        <div style="display:flex;gap:6px;margin-bottom:8px;">
          <input v-model="titleQuery" class="inp" style="flex:1;" placeholder="Game title (e.g. Lies of P, Hollow Knight)…" @keyup.enter="runResolve" />
          <select v-model="resolveKind" class="inp" style="width:auto;">
            <option value="ost">Auto-OST</option>
            <option value="trailer">4K Trailer</option>
          </select>
          <button class="btn btn-sm btn-purple" :disabled="resolveBusy" @click="runResolve">{{ resolveBusy ? '…' : 'Resolve' }}</button>
        </div>
        <div v-if="resolveResult?.ok" style="font-size:12px;">
          <div style="margin-bottom:6px;">{{ resolveResult.message }}</div>
          <div v-if="resolveResult.kind === 'ost'" class="btn-row">
            <button v-if="resolveResult.youTubeMusicUrl" class="btn btn-sm btn-pink" @click="openExternalUrl(resolveResult.youTubeMusicUrl)">Open YouTube Music OST</button>
            <button v-if="resolveResult.qobuzUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(resolveResult.qobuzUrl)">Open Qobuz Hi-Res OST</button>
          </div>
          <div v-else-if="resolveResult.watchUrl" class="btn-row">
            <button class="btn btn-sm btn-emerald" @click="openExternalUrl(resolveResult.watchUrl)">Open 4K Trailer ({{ resolveResult.method }})</button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.sub-box { background: var(--surface-row); border: 1px solid var(--border-subtle); border-radius: 10px; padding: 10px; }
.inp { background: var(--surface-card); color: var(--text-primary); border: 1px solid var(--border-subtle); border-radius: 8px; padding: 6px 8px; font-size: 12px; }
</style>
