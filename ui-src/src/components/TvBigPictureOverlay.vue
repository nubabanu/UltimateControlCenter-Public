<script setup>
import { ref, computed, watch, onMounted, onUnmounted } from 'vue';
import {
  store, api, notify, gameCoverUrl, filmPosterUrl, fallbackGameSvgUrl,
  quickAutoTuneAndLaunch, installOwnedGame, openWatchOrPlayTogether, switchTab, refreshAll
} from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';
import KaraokeLyricsPanel from './KaraokeLyricsPanel.vue';
import { jukebox, jukeboxTogglePlay, jukeboxPrev, jukeboxNext, playRandomOstTrack } from '../composables/useJukebox';

const TV_DOMAINS = ['continue', 'games', 'movies', 'tv', 'karaoke', 'scenes', 'party'];
const domain = ref('continue'); // continue | games | movies | tv | scenes | party
const shelf = ref('installed'); // installed | all | recent | coop | fav | roms
const query = ref('');
const storeFilter = ref('all');
const genreFilter = ref('all');
const showVKeyboard = ref(false);
const page = ref(1);
const PAGE_SIZE = 30;

const continueItems = ref([]);
const tvSeriesList = ref([]);

const VK_KEYS = [
  'A','B','C','D','E','F','G','H','I','J','K','L','M',
  'N','O','P','Q','R','S','T','U','V','W','X','Y','Z',
  '0','1','2','3','4','5','6','7','8','9'
];

async function loadCouchMedia() {
  try {
    const [qh, tv] = await Promise.all([
      api('/api/quick-hub').catch(() => null),
      api('/api/tvseries/list?rescan=0').catch(() => null)
    ]);
    if (qh?.continueItems) continueItems.value = qh.continueItems.slice(0, 24);
    if (tv?.series) tvSeriesList.value = tv.series;
    else if (Array.isArray(tv?.items)) tvSeriesList.value = tv.items;
  } catch {}
}

function onTvShelfStep(e) {
  if (!store.tvMode) return;
  const delta = Number(e?.detail || 1);
  const idx = Math.max(0, TV_DOMAINS.indexOf(domain.value));
  domain.value = TV_DOMAINS[(idx + delta + TV_DOMAINS.length) % TV_DOMAINS.length];
}

onMounted(() => {
  loadCouchMedia();
  window.addEventListener('ucc-tv-shelf-step', onTvShelfStep);
});

onUnmounted(() => {
  window.removeEventListener('ucc-tv-shelf-step', onTvShelfStep);
});

watch(() => store.tvMode, (open) => {
  if (open) loadCouchMedia();
});

watch([domain, shelf, query, storeFilter, genreFilter], () => {
  page.value = 1;
});

const coopLabel = computed(() => {
  const p = store.customization?.state?.profile;
  if (p?.householdMode === 'solo') return 'Co-Op & Multiplayer';
  if (p?.primaryUserName && p?.partnerUserName) return `${p.partnerUserName} & ${p.primaryUserName} Co-Op`;
  return '2-Player Co-Op';
});

const visiblePool = computed(() => (store.games || []).filter(g => !g.isHidden));

const topGenres = computed(() => {
  const counts = {};
  for (const g of visiblePool.value) {
    for (const gn of (g.genres || [])) counts[gn] = (counts[gn] || 0) + 1;
  }
  return Object.entries(counts).sort((a, b) => b[1] - a[1]).slice(0, 10).map(([k]) => k);
});

const filteredGames = computed(() => {
  let list = visiblePool.value;
  if (shelf.value === 'installed') list = list.filter(g => g.isInstalled !== false);
  else if (shelf.value === 'recent') list = list.filter(g => g.isInstalled !== false && (g.lastPlayedTs > 0 || g.lastPlayed));
  else if (shelf.value === 'coop') list = list.filter(g => g.hasSingleInstanceCoopMod || g.isCoop);
  else if (shelf.value === 'fav') list = list.filter(g => g.isFavorite);
  else if (shelf.value === 'roms') list = list.filter(g => g.isEmulatorRom);

  if (storeFilter.value !== 'all') {
    const sf = storeFilter.value;
    list = list.filter(g => {
      const s = (g.source || '').toLowerCase();
      if (sf === 'steam') return g.source === 'Steam' || !!g.steamAppId;
      return s.includes(sf);
    });
  }
  if (genreFilter.value !== 'all') {
    list = list.filter(g => (g.genres || []).includes(genreFilter.value));
  }
  const q = query.value.trim().toLowerCase();
  if (q) {
    list = list.filter(g => (g._searchBlob || `${g.name} ${g.source} ${(g.genres || []).join(' ')}`.toLowerCase()).includes(q));
  }
  const arr = [...list];
  if (shelf.value === 'recent') arr.sort((a, b) => (b.lastPlayedTs || 0) - (a.lastPlayedTs || 0));
  else arr.sort((a, b) => (b.isInstalled !== false ? 1 : 0) - (a.isInstalled !== false ? 1 : 0) || (b.matchPct || 0) - (a.matchPct || 0));
  return arr;
});

const filteredFilms = computed(() => {
  const q = query.value.trim().toLowerCase();
  let list = store.films || [];
  if (q) list = list.filter(f => `${f.title} ${f.year} ${(f.genres || []).join(' ')}`.toLowerCase().includes(q));
  return [...list].sort((a, b) => (b.imdbRating || 0) - (a.imdbRating || 0));
});

const filteredTv = computed(() => {
  const q = query.value.trim().toLowerCase();
  let list = tvSeriesList.value || [];
  if (q) list = list.filter(s => `${s.title} ${s.year || ''} ${(s.genres || []).join(' ')}`.toLowerCase().includes(q));
  return list;
});

const totalPages = computed(() => {
  const len = domain.value === 'movies' ? filteredFilms.value.length : filteredGames.value.length;
  return Math.max(1, Math.ceil(len / PAGE_SIZE));
});

const pagedGames = computed(() => {
  const start = (page.value - 1) * PAGE_SIZE;
  return filteredGames.value.slice(start, start + PAGE_SIZE);
});

const pagedFilms = computed(() => {
  const start = (page.value - 1) * PAGE_SIZE;
  return filteredFilms.value.slice(start, start + PAGE_SIZE);
});

function occIcon(occ) {
  const valid = ['zap', 'heart', 'users', 'film', 'volume-2', 'music', 'monitor', 'crosshair', 'moon', 'gamepad', 'tv', 'sparkles', 'sliders'];
  if (occ?.icon && valid.includes(occ.icon)) return occ.icon;
  const map = {
    couple_couch_coop: 'heart',
    dual_oled_split_coop: 'users',
    couple_cinema_headphones: 'film',
    couple_cinema_room: 'volume-2',
    couple_hires_music: 'music',
    solo_4k240_hdr_max: 'monitor',
    esports_480hz: 'crosshair',
    late_night_quiet: 'moon'
  };
  return map[occ?.id] || 'zap';
}

function pressVk(ch) {
  if (ch === 'SPACE') query.value += ' ';
  else if (ch === 'BACK') query.value = query.value.slice(0, -1);
  else if (ch === 'CLEAR') query.value = '';
  else query.value += ch;
}

function surpriseCouchPick() {
  if (domain.value === 'movies' && filteredFilms.value.length) {
    const pick = filteredFilms.value[Math.floor(Math.random() * filteredFilms.value.length)];
    store.tvMode = false;
    store.filmDossierId = pick.id;
    return;
  }
  const pool = filteredGames.value.filter(g => g.isInstalled !== false);
  const src = pool.length ? pool : filteredGames.value;
  if (!src.length) return;
  const pick = src[Math.floor(Math.random() * src.length)];
  store.tvMode = false;
  store.gameStudioId = pick.id;
}

async function playFilmCouch(f) {
  notify(`Launching ${f.title} in SmartCinema...`);
  const r = await api('/api/cinema/play', { path: f.filePath, filePath: f.filePath, player: 'SmartCinema' });
  notify(r?.message || `Started ${f.title}`, !r?.ok);
}

async function launchContinueItem(it) {
  if (it.domain === 'game') {
    const g = (store.games || []).find(x => x.id === it.id || x.name === it.title);
    if (g) return quickAutoTuneAndLaunch('game', g);
  }
  if (it.domain === 'film') {
    const f = (store.films || []).find(x => x.id === it.id || x.title === it.title);
    if (f) return playFilmCouch(f);
  }
  store.tvMode = false;
  switchTab(it.domain === 'tv' ? 'tab-tvseries' : (it.domain === 'music' ? 'tab-music' : 'tab-quick'));
}

async function runOcc(id) {
  notify('Activating Entertainment Scene...');
  const r = await api('/api/occasions/run', { id });
  notify(r.message, !r.ok);
  refreshAll();
}

async function toggleMic() {
  const r = await api('/api/audio/mic-toggle', {});
  notify(r.message, !r.ok);
}

async function tvPower(cmd) {
  const r = await api('/api/tv/command', { command: cmd });
  notify(r.message, !r.ok);
}

async function backToDesk() {
  const r = await api('/api/undo/desk-solo', {});
  notify(r.message, !r.ok);
  store.tvMode = false;
  refreshAll();
}

function launchCoopMod(g) {
  if (g.hasSingleInstanceCoopMod) {
    api('/api/coop/session', { displayMode: 'KeepCurrent', audioMode: 'KeepCurrent', launchAction: 'launchCoopSingle', gameId: g.id, modId: g.coopModId })
      .then(r => notify(r.message, !r.ok));
  } else {
    quickAutoTuneAndLaunch('game', g);
  }
}
</script>

<template>
  <div v-if="store.tvMode" class="tv-overlay">
    <div class="tv-header">
      <div>
        <div style="font-size:24px;font-weight:900;letter-spacing:0.6px;color:var(--text-gold);">
          10-FOOT COUCH CONSOLE ({{ (store.dash?.profile?.tvDisplayLabel || store.dash?.profile?.deskDisplayLabel || 'FULLSCREEN').toUpperCase() }})
        </div>
        <div style="font-size:13px;color:var(--text-muted);">
          D-Pad / Left Stick to Navigate • LB/RB Switch Shelves • A Select / Launch • B Exit • Games ({{ visiblePool.length }}) • Movies ({{ store.films.length }}) • TV ({{ tvSeriesList.length }})
        </div>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-purple" style="font-size:13.5px;padding:8px 14px;" @click="showVKeyboard = !showVKeyboard">
          {{ showVKeyboard ? 'Hide Keyboard' : 'Gamepad Search' }}
        </button>
        <button class="btn btn-indigo" style="font-size:13.5px;padding:8px 14px;" @click="surpriseCouchPick">Surprise Pick</button>
        <button class="btn btn-teal" style="font-size:13.5px;padding:8px 14px;" @click="toggleMic">Mic Mute</button>
        <button v-if="store.customization?.oledUiActive !== false" class="btn btn-gold" style="font-size:13.5px;padding:8px 14px;" @click="tvPower('screenOff')">Blank TV</button>
        <button class="btn btn-cyan" style="font-size:13.5px;padding:8px 14px;" @click="backToDesk">Desk Solo</button>
        <button class="btn btn-rose" style="font-size:13.5px;padding:8px 14px;" @click="store.tvMode = false">Exit Console</button>
      </div>
    </div>

    <!-- Top Multi-Media Domain Switcher -->
    <div class="btn-row" style="margin-bottom:14px;flex-wrap:wrap;">
      <button class="btn btn-cyan" style="font-size:15px;padding:9px 18px;" :class="domain === 'continue' ? 'tab-active' : 'tab-idle'" @click="domain = 'continue'">
        <BreezeIcon name="zap" :size="16" /> Continue ({{ continueItems.length }})
      </button>
      <button class="btn btn-emerald" style="font-size:15px;padding:9px 18px;" :class="domain === 'games' ? 'tab-active' : 'tab-idle'" @click="domain = 'games'">
        <BreezeIcon name="gamepad" :size="16" /> Games ({{ visiblePool.length }})
      </button>
      <button class="btn btn-gold" style="font-size:15px;padding:9px 18px;" :class="domain === 'movies' ? 'tab-active' : 'tab-idle'" @click="domain = 'movies'">
        <BreezeIcon name="film" :size="16" /> Movies ({{ store.films.length }})
      </button>
      <button class="btn btn-indigo" style="font-size:15px;padding:9px 18px;" :class="domain === 'tv' ? 'tab-active' : 'tab-idle'" @click="domain = 'tv'">
        <BreezeIcon name="tv" :size="16" /> TV Series ({{ tvSeriesList.length }})
      </button>
      <button class="btn btn-purple" style="font-size:15px;padding:9px 18px;" :class="domain === 'karaoke' ? 'tab-active' : 'tab-idle'" @click="domain = 'karaoke'">
        <BreezeIcon name="music" :size="16" /> Karaoke &amp; Jukebox
      </button>
      <button class="btn btn-copper" style="font-size:15px;padding:9px 18px;" :class="domain === 'scenes' ? 'tab-active' : 'tab-idle'" @click="domain = 'scenes'">
        <BreezeIcon name="sparkles" :size="16" /> Scenes ({{ (store.occasions || []).filter(o => !o.hidden).length }})
      </button>
      <button class="btn btn-pink" style="font-size:15px;padding:9px 18px;" :class="domain === 'party' ? 'tab-active' : 'tab-idle'" @click="domain = 'party'">
        <BreezeIcon name="users" :size="16" /> Watch &amp; Play Together
      </button>
    </div>

    <!-- Search Input + On-Screen Controller Virtual Keyboard -->
    <div v-if="(showVKeyboard || query) && ['games', 'movies', 'tv'].includes(domain)" class="card accent-purple" style="margin-bottom:14px;padding:12px 16px;">
      <div class="btn-row" style="margin-bottom:10px;">
        <input
          class="input"
          v-model="query"
          placeholder="Search games, movies, TV series, or genres..."
          style="flex:1;font-size:16px;padding:9px 14px;"
        />
        <button v-if="query" class="btn btn-amber" style="font-size:14px;padding:9px 16px;" @click="pressVk('CLEAR')">Clear</button>
      </div>
      <div v-if="showVKeyboard" style="display:flex;flex-wrap:wrap;gap:6px;">
        <button
          v-for="k in VK_KEYS"
          :key="k"
          class="btn btn-cyan"
          style="min-width:44px;font-size:15px;font-weight:800;padding:8px 10px;"
          @click="pressVk(k)"
        >{{ k }}</button>
        <button class="btn btn-cyan" style="font-size:14px;padding:8px 18px;" @click="pressVk('SPACE')">SPACE</button>
        <button class="btn btn-amber" style="font-size:14px;padding:8px 16px;" @click="pressVk('BACK')">⌫ BACK</button>
        <button class="btn btn-rose" style="font-size:14px;padding:8px 16px;" @click="pressVk('CLEAR')">CLEAR</button>
      </div>
    </div>

    <!-- 1. CONTINUE HUB -->
    <div v-if="domain === 'continue'" class="tv-grid">
      <div v-for="it in continueItems" :key="`${it.domain}_${it.id}_${it.title}`" class="tv-card">
        <div class="tv-card-body">
          <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;">
            <span class="badge" :class="it.domain === 'game' ? 'badge-emerald' : (it.domain === 'film' ? 'badge-gold' : 'badge-indigo')">{{ (it.domain || 'media').toUpperCase() }}</span>
            <span style="font-size:11.5px;color:var(--text-muted);">{{ it.lastLabel || '' }}</span>
          </div>
          <div class="tv-title" :title="it.title">{{ it.title }}</div>
          <div class="tv-meta">{{ it.subtitle || it.statusLabel || 'Ready to resume' }}</div>
          <div class="btn-row" style="margin-top:12px;">
            <button class="btn btn-emerald" style="flex:1;font-size:14px;padding:10px;" @click="launchContinueItem(it)">Resume Now</button>
          </div>
        </div>
      </div>
      <div v-if="!continueItems.length" class="card accent-cyan" style="grid-column:1 / -1;padding:24px;text-align:center;">
        No in-progress items yet — pick any Game, Movie, or TV Show from the tabs above to start!
      </div>
    </div>

    <!-- 2. GAMES -->
    <template v-else-if="domain === 'games'">
      <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
        <button class="chip emerald" style="font-size:14px;padding:8px 15px;" :class="{ active: shelf === 'installed' }" @click="shelf = 'installed'">
          Installed ({{ visiblePool.filter(g => g.isInstalled !== false).length }})
        </button>
        <button class="chip" style="font-size:14px;padding:8px 15px;" :class="{ active: shelf === 'all' }" @click="shelf = 'all'">
          All Library ({{ visiblePool.length }})
        </button>
        <button class="chip" style="font-size:14px;padding:8px 15px;" :class="{ active: shelf === 'recent' }" @click="shelf = 'recent'">
          Recently Played
        </button>
        <button class="chip pink" style="font-size:14px;padding:8px 15px;" :class="{ active: shelf === 'coop' }" @click="shelf = 'coop'">
          {{ coopLabel }} ({{ visiblePool.filter(g => g.isCoop || g.hasSingleInstanceCoopMod).length }})
        </button>
        <button class="chip gold" style="font-size:14px;padding:8px 15px;" :class="{ active: shelf === 'fav' }" @click="shelf = 'fav'">
          ★ Favorites ({{ visiblePool.filter(g => g.isFavorite).length }})
        </button>
        <button v-if="visiblePool.some(g => g.isEmulatorRom)" class="chip indigo" style="font-size:14px;padding:8px 15px;" :class="{ active: shelf === 'roms' }" @click="shelf = 'roms'">
          Console ROMs ({{ visiblePool.filter(g => g.isEmulatorRom).length }})
        </button>
      </div>

      <div class="btn-row" style="margin-bottom:14px;flex-wrap:wrap;justify-content:space-between;">
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="chip" :class="{ active: storeFilter === 'all' }" @click="storeFilter = 'all'">All Stores</button>
          <button class="chip" :class="{ active: storeFilter === 'steam' }" @click="storeFilter = 'steam'">Steam</button>
          <button class="chip" :class="{ active: storeFilter === 'epic' }" @click="storeFilter = 'epic'">Epic</button>
          <button class="chip" :class="{ active: storeFilter === 'gog' }" @click="storeFilter = 'gog'">GOG</button>
          <button class="chip" :class="{ active: storeFilter === 'ubisoft' }" @click="storeFilter = 'ubisoft'">Ubisoft</button>
          <span style="color:var(--border);margin:0 4px;">|</span>
          <button class="chip" :class="{ active: genreFilter === 'all' }" @click="genreFilter = 'all'">All Genres</button>
          <button v-for="gn in topGenres" :key="gn" class="chip" :class="{ active: genreFilter === gn }" @click="genreFilter = gn">{{ gn }}</button>
        </div>
        <div class="btn-row">
          <span style="font-size:13.5px;color:var(--text-muted);">{{ filteredGames.length }} games • Page {{ page }} / {{ totalPages }}</span>
          <button class="btn btn-sm btn-cyan" :disabled="page <= 1" @click="page--">◀ Prev</button>
          <button class="btn btn-sm btn-cyan" :disabled="page >= totalPages" @click="page++">Next ▶</button>
        </div>
      </div>

      <div class="tv-grid">
        <div v-for="g in pagedGames" :key="g.id" class="tv-card">
          <img :src="gameCoverUrl(g)" @error="$event.target.src = fallbackGameSvgUrl(g.name, g.source)" class="tv-poster" loading="lazy" />
          <div class="tv-card-body">
            <div class="tv-title" :title="g.name">{{ g.name }}</div>
            <div class="tv-meta">
              <span class="badge" :class="g.isInstalled !== false ? 'badge-emerald' : 'badge-indigo'">{{ g.source }}</span>
              <span v-if="g.metacriticScore > 0" class="badge badge-gold">MC {{ g.metacriticScore }}</span>
              <span v-if="g.playtimeHours > 0">{{ g.playtimeHours }}h</span>
            </div>
            <div class="btn-row" style="margin-top:10px;">
              <button v-if="g.isInstalled !== false" class="btn btn-emerald" style="flex:1;font-size:14px;padding:10px;" @click="quickAutoTuneAndLaunch('game', g)">Play</button>
              <button v-else class="btn btn-cyan" style="flex:1;font-size:14px;padding:10px;" @click="installOwnedGame(g)">Install</button>
              <button v-if="g.isInstalled !== false && g.hasSingleInstanceCoopMod" class="btn btn-pink" style="font-size:14px;padding:10px;" @click="launchCoopMod(g)">Co-Op</button>
              <button class="btn btn-indigo" style="font-size:14px;padding:10px;" @click="store.tvMode = false; store.gameStudioId = g.id">Dossier</button>
            </div>
          </div>
        </div>
      </div>
    </template>

    <!-- 3. MOVIES -->
    <template v-else-if="domain === 'movies'">
      <div class="btn-row" style="justify-content:space-between;margin-bottom:12px;">
        <span style="font-size:14px;color:var(--text-gold);font-weight:700;">{{ filteredFilms.length }} Movies Ready for SmartCinema 4K HDR</span>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" :disabled="page <= 1" @click="page--">◀ Prev</button>
          <span style="font-size:13px;color:var(--text-muted);">Page {{ page }} / {{ totalPages }}</span>
          <button class="btn btn-sm btn-cyan" :disabled="page >= totalPages" @click="page++">Next ▶</button>
        </div>
      </div>
      <div class="tv-grid">
        <div v-for="f in pagedFilms" :key="f.id" class="tv-card">
          <img :src="filmPosterUrl(f)" class="tv-poster" loading="lazy" />
          <div class="tv-card-body">
            <div class="tv-title" data-no-i18n :title="f.title">{{ f.title }}</div>
            <div class="tv-meta">
              <span>{{ f.year || 'Film' }}</span>
              <span v-if="f.imdbRating > 0" class="badge badge-gold">IMDb {{ f.imdbRating }}</span>
              <span v-if="f.is4K" class="badge badge-cyan">4K</span>
            </div>
            <div class="btn-row" style="margin-top:10px;">
              <button class="btn btn-gold" style="flex:1;font-size:14px;padding:10px;" @click="playFilmCouch(f)">Watch</button>
              <button class="btn btn-pink" style="font-size:13px;padding:10px;" @click="store.tvMode = false; openWatchOrPlayTogether('film', f)">Together</button>
              <button class="btn btn-indigo" style="font-size:13px;padding:10px;" @click="store.tvMode = false; store.filmDossierId = f.id">Info</button>
            </div>
          </div>
        </div>
      </div>
    </template>

    <!-- 4. TV SERIES -->
    <div v-else-if="domain === 'tv'" class="tv-grid">
      <div v-for="s in filteredTv" :key="s.id" class="tv-card">
        <img v-if="s.posterUrl" :src="s.posterUrl" class="tv-poster" loading="lazy" />
        <div class="tv-card-body">
          <div class="tv-title" :title="s.title">{{ s.title }}</div>
          <div class="tv-meta">
            <span v-if="s.rating > 0" class="badge badge-indigo">★ {{ s.rating }}</span>
            <span v-if="s.lastWatchedEp" class="badge badge-emerald">Last: {{ s.lastWatchedEp }}</span>
          </div>
          <div class="btn-row" style="margin-top:10px;">
            <button class="btn btn-indigo" style="flex:1;font-size:14px;padding:10px;" @click="store.tvMode = false; switchTab('tab-tvseries')">Open Episodes</button>
            <button class="btn btn-pink" style="font-size:13px;padding:10px;" @click="store.tvMode = false; openWatchOrPlayTogether('tv', s)">Together</button>
          </div>
        </div>
      </div>
      <div v-if="!filteredTv.length" class="card accent-indigo" style="grid-column:1 / -1;padding:24px;text-align:center;">
        <div style="margin-bottom:10px;">No tracked TV Series yet.</div>
        <button class="btn btn-indigo" @click="store.tvMode = false; switchTab('tab-tvseries')">Find &amp; Add TV Shows →</button>
      </div>
    </div>

    <!-- 4B. 10-FOOT COUCH KARAOKE & JUKEBOX -->
    <div v-else-if="domain === 'karaoke'">
      <div class="btn-row" style="margin-bottom:14px;justify-content:space-between;flex-wrap:wrap;">
        <div class="btn-row">
          <button class="btn btn-cyan" style="font-size:15px;padding:10px 18px;" @click="jukeboxPrev"><BreezeIcon name="skip-back" :size="16" /> Prev</button>
          <button class="btn btn-emerald" style="font-size:15px;padding:10px 22px;" @click="jukeboxTogglePlay"><BreezeIcon :name="jukebox.playing ? 'pause' : 'play'" :size="16" /> {{ jukebox.playing ? 'Pause' : 'Play' }}</button>
          <button class="btn btn-cyan" style="font-size:15px;padding:10px 18px;" @click="jukeboxNext"><BreezeIcon name="skip-forward" :size="16" /> Next</button>
          <button class="btn btn-purple" style="font-size:15px;padding:10px 18px;" @click="playRandomOstTrack"><BreezeIcon name="sparkles" :size="16" /> Surprise Track</button>
        </div>
        <button class="btn btn-indigo" style="font-size:14px;padding:10px 18px;" @click="store.tvMode = false; switchTab('tab-music')">Open Full Music Library →</button>
      </div>
      <KaraokeLyricsPanel :tv-mode="true" />
    </div>

    <!-- 5. SCENES -->
    <div v-else-if="domain === 'scenes'" class="tv-occ-grid">
      <button v-for="o in (store.occasions || []).filter(x => !x.hidden)" :key="o.id" class="tv-occ-card" @click="runOcc(o.id)">
        <div style="display:flex;align-items:center;justify-content:space-between;margin-bottom:10px;">
          <span class="hero-icon-chip" style="width:42px;height:42px;display:inline-flex;align-items:center;justify-content:center;border-radius:10px;background:var(--surface-subtle);">
            <BreezeIcon :name="occIcon(o)" :size="24" />
          </span>
          <span class="badge" :class="`badge-${o.accent || 'cyan'}`">{{ o.badge }}</span>
        </div>
        <div style="font-size:19px;font-weight:800;color:var(--text-main);margin-bottom:6px;">{{ o.title }}</div>
        <div style="font-size:13px;color:var(--text-muted);line-height:1.45;">{{ o.description }}</div>
      </button>
    </div>

    <!-- 6. WATCH & PLAY TOGETHER -->
    <div v-else-if="domain === 'party'" class="card accent-pink" style="padding:26px;text-align:center;">
      <h2 style="font-size:21px;font-weight:800;margin-bottom:8px;">Encrypted P2P Watch &amp; Play Together Lobby</h2>
      <p style="color:var(--text-muted);max-width:640px;margin:0 auto 16px;font-size:14px;">
        Sync local DRM-free movies &amp; TV episodes frame-accurately in mpv, compare installed games, share verified patches, or launch Co-Op sessions with friends over LAN or Tailscale.
      </p>
      <div class="btn-row" style="justify-content:center;">
        <button class="btn btn-pink" style="font-size:15px;padding:11px 22px;" @click="store.tvMode = false; switchTab('tab-friends')">Open Friends &amp; Party Lobby →</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.tv-overlay {
  position: fixed;
  inset: 0;
  z-index: 950;
  background: radial-gradient(circle at top, color-mix(in srgb, var(--purple) 14%, var(--bg-panel)) 0%, var(--bg-oled) 72%);
  padding: 26px 34px;
  overflow-y: auto;
}
.tv-header {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 16px;
  flex-wrap: wrap;
  margin-bottom: 18px;
  padding-bottom: 14px;
  border-bottom: 1px solid var(--border);
}
.tv-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(232px, 1fr));
  gap: 18px;
}
.tv-card {
  background: var(--bg-card);
  border: 1px solid var(--border);
  border-radius: 16px;
  overflow: hidden;
  display: flex;
  flex-direction: column;
}
.tv-poster {
  width: 100%;
  aspect-ratio: 3 / 4;
  object-fit: cover;
}
.tv-card-body {
  padding: 13px;
}
.tv-title {
  font-size: 15.5px;
  font-weight: 800;
  color: var(--text-main);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.tv-meta {
  display: flex;
  gap: 7px;
  flex-wrap: wrap;
  align-items: center;
  font-size: 12px;
  color: var(--text-muted);
  margin-top: 5px;
}
.tv-occ-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(320px, 1fr));
  gap: 18px;
}
.tv-occ-card {
  text-align: left;
  background: var(--bg-card);
  border: 1px solid color-mix(in srgb, var(--purple) 45%, var(--border));
  border-radius: 18px;
  padding: 22px;
  cursor: pointer;
  transition: transform 0.14s ease, border-color 0.14s ease;
}
.tv-occ-card:hover {
  transform: translateY(-2px);
  border-color: var(--purple);
}
</style>
