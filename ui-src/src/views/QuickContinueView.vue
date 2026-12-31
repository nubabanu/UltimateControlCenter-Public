<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import {
  store, api, notify, switchTab, loadFilms, loadGames,
  gameCoverUrl, fallbackGameSvgUrl, filmPosterUrl, ostCoverUrl, universalCoverUrl,
  quickAutoTuneAndLaunch, openAutoTuneModal
} from '../stores/appStore';
import { playOstAlbum, playUniversalTrack } from '../composables/useJukebox';
import { useViewPref } from '../utils/viewPrefs';
import BreezeIcon from '../components/BreezeIcon.vue';

const loading = ref(false);
const errorMsg = ref('');
const brokenArt = ref({});

const scope = useViewPref('quickHub', 'scope', 'month'); // month | last30 | progress
const domainFilter = useViewPref('quickHub', 'domain', 'all'); // all | game | film | tv | music
const hideFinished = useViewPref('quickHub', 'hideFinished', false);
const selectedMonth = useViewPref('quickHub', 'selectedMonth', '');
const busyKey = ref('');
const deleteModal = ref(null); // { item, filmMode: 'fileOnly', busy: false }
const hiddenDrawerOpen = ref(false);
const playOffset = ref(0);
const watchOffset = ref(0);
const listenOffset = ref(0);

const hub = computed(() => store.quickHub);

async function loadHub(silent = false) {
  if (!silent) loading.value = true;
  errorMsg.value = '';
  try {
    const r = await api('/api/quick-hub');
    if (r?.ok) {
      store.quickHub = r;
    } else {
      errorMsg.value = r?.message || 'Could not load Quick Entertainment & Continue.';
    }
  } catch (err) {
    errorMsg.value = err?.message || 'Request failed.';
  } finally {
    loading.value = false;
  }
}

function onModalEsc(e) {
  if (e.key === 'Escape' && deleteModal.value && !deleteModal.value.busy) {
    deleteModal.value = null;
  }
}

onMounted(() => {
  loadHub(!!store.quickHub);
  window.addEventListener('keydown', onModalEsc);
});

onUnmounted(() => {
  window.removeEventListener('keydown', onModalEsc);
});

const monthOptions = computed(() => hub.value?.availableMonths || []);
const activeMonthKey = computed(() => {
  const cur = hub.value?.currentMonthKey || '';
  if (!selectedMonth.value) return cur;
  if (monthOptions.value.length && !monthOptions.value.some(m => m.key === selectedMonth.value)) return cur;
  return selectedMonth.value;
});
const activeMonthIdx = computed(() => monthOptions.value.findIndex(m => m.key === activeMonthKey.value));
const canPrevMonth = computed(() => activeMonthIdx.value >= 0 && activeMonthIdx.value < monthOptions.value.length - 1);
const canNextMonth = computed(() => activeMonthIdx.value > 0);
function stepPrevMonth() {
  if (!canPrevMonth.value) return;
  scope.value = 'month';
  selectedMonth.value = monthOptions.value[activeMonthIdx.value + 1].key;
}
function stepNextMonth() {
  if (!canNextMonth.value) return;
  scope.value = 'month';
  selectedMonth.value = monthOptions.value[activeMonthIdx.value - 1].key;
}
function inActiveScope(it) {
  if (scope.value === 'last30') return !!it.inLast30;
  if (scope.value === 'progress') return !!it.isInProgress;
  const cur = hub.value?.currentMonthKey || '';
  if (!activeMonthKey.value || activeMonthKey.value === cur) return !!it.inThisMonth;
  return it.yearMonth === activeMonthKey.value;
}

const activeCounts = computed(() => {
  const all = hub.value?.continueItems || [];
  let g = 0, f = 0, t = 0, m = 0, fin = 0;
  for (const it of all) {
    if (!inActiveScope(it)) continue;
    if (it.domain === 'game') g++;
    else if (it.domain === 'film') f++;
    else if (it.domain === 'tv') t++;
    else if (it.domain === 'music') m++;
    if (it.isFinished) fin++;
  }
  return { games: g, films: f, tv: t, music: m, finished: fin, total: g + f + t + m };
});

const finishedInActiveScope = computed(() =>
  (hub.value?.continueItems || []).filter(it =>
    inActiveScope(it) &&
    (domainFilter.value === 'all' || it.domain === domainFilter.value) &&
    !!it.isFinished
  )
);

const totalHiddenCount = computed(() => (hub.value?.hiddenCount || 0) + (hub.value?.dismissedRecCount || 0));

const quickHubFilterCount = computed(() =>
  (domainFilter.value !== 'all' ? 1 : 0) +
  (hideFinished.value ? 1 : 0) +
  (scope.value !== 'month' ? 1 : 0) +
  (selectedMonth.value && selectedMonth.value !== (hub.value?.currentMonthKey || '') ? 1 : 0)
);

function clearAllQuickHubFilters() {
  domainFilter.value = 'all';
  hideFinished.value = false;
  scope.value = 'month';
  selectedMonth.value = hub.value?.currentMonthKey || '';
}

const scopedContinue = computed(() => {
  const all = hub.value?.continueItems || [];
  return all.filter(it => {
    if (!inActiveScope(it)) return false;
    if (domainFilter.value !== 'all' && it.domain !== domainFilter.value) return false;
    if (hideFinished.value && it.isFinished) return false;
    return true;
  });
});

async function toggleFinished(it) {
  const key = `${it.domain}:${it.id}`;
  if (busyKey.value === key) return;
  busyKey.value = key;
  try {
    const nextVal = !it.isFinished;
    const r = await api('/api/quick-hub/finish', { domain: it.domain, id: it.id, finished: nextVal });
    notify(r?.message || (nextVal ? 'Marked as Finished.' : 'Marked In Progress.'), !r?.ok);
    if (r?.ok) {
      await loadHub(true);
      if (it.domain === 'film') loadFilms(false, false);
      else if (it.domain === 'game') loadGames(false);
    }
  } catch (err) {
    notify(`Status update failed: ${err?.message || err}`, true);
  } finally {
    busyKey.value = '';
  }
}

function openDeleteModal(it) {
  deleteModal.value = { item: it, filmMode: 'fileOnly', busy: false };
}

async function confirmHideFromList() {
  const dm = deleteModal.value;
  if (!dm || dm.busy) return;
  dm.busy = true;
  try {
    const r = await api('/api/quick-hub/hide', { domain: dm.item.domain, id: dm.item.id, hide: true });
    notify(r?.message || 'Cleared from Quick & Continue.', !r?.ok);
    if (r?.ok) {
      deleteModal.value = null;
      await loadHub(true);
    }
  } catch (err) {
    notify(`Remove failed: ${err?.message || err}`, true);
  } finally {
    if (deleteModal.value) deleteModal.value.busy = false;
  }
}

async function confirmDeleteFile() {
  const dm = deleteModal.value;
  if (!dm || dm.busy) return;
  const it = dm.item;
  dm.busy = true;
  try {
    let r = null;
    if (it.domain === 'film') {
      r = await api('/api/cinema/delete', { id: it.id, path: it.filePath, mode: dm.filmMode || 'fileOnly' });
      if (r?.ok) await loadFilms(true, false);
    } else if (it.domain === 'game') {
      if (it.steamAppId) {
        r = await api('/api/intelligence/cleanup', { kind: 'steamUninstall', dir: it.installDir, steamAppId: String(it.steamAppId), backupFirst: true });
      } else if (it.installDir) {
        r = await api('/api/intelligence/cleanup', { kind: 'recycleGameFolder', dir: it.installDir });
      }
      if (r?.ok) await loadGames(false);
    } else if (it.domain === 'tv') {
      r = await api('/api/tvseries/delete-tracker', { id: it.id });
    } else if (it.domain === 'music' && it.source === 'local' && it.trackId) {
      r = await api('/api/music/universal/delete-track', { id: it.trackId });
      if (r?.ok) await api('/api/quick-hub/hide', { domain: 'music', id: it.id, hide: true });
    }
    notify(r?.message || 'Delete action completed.', !r?.ok);
    if (r?.ok) {
      deleteModal.value = null;
      await loadHub(true);
    }
  } catch (err) {
    notify(`Delete failed: ${err?.message || err}`, true);
  } finally {
    if (deleteModal.value) deleteModal.value.busy = false;
  }
}

async function restoreAllHidden() {
  try {
    const r = await api('/api/quick-hub/hide', { restoreAll: true });
    notify(r?.message || 'Restored hidden items.', !r?.ok);
    if (r?.ok) {
      hiddenDrawerOpen.value = false;
      await loadHub(true);
    }
  } catch (err) {
    notify(`Restore failed: ${err?.message || err}`, true);
  }
}

async function restoreSingleHiddenKey(key) {
  const idx = String(key || '').indexOf(':');
  if (idx <= 0) return;
  const domain = key.slice(0, idx);
  const id = key.slice(idx + 1);
  const r = await api('/api/quick-hub/hide', { domain, id, hide: false });
  notify(r?.message || `Restored ${id}!`, !r?.ok);
  if (r?.ok) await loadHub(true);
}

async function restoreSingleDismissedRec(key) {
  const idx = String(key || '').indexOf(':');
  if (idx <= 0) return;
  const domain = key.slice(0, idx);
  const id = key.slice(idx + 1);
  const r = await api('/api/quick-hub/dismiss-rec', { domain, id, restore: true });
  notify(r?.message || `Restored recommendation ${id}!`, !r?.ok);
  if (r?.ok) await loadHub(true);
}

async function restoreAllDismissedRecs() {
  const r = await api('/api/quick-hub/dismiss-rec', { restoreAll: true });
  notify(r?.message || 'Restored skipped recommendations.', !r?.ok);
  if (r?.ok) await loadHub(true);
}

async function clearAllFinished() {
  const items = finishedInActiveScope.value.map(it => ({ domain: it.domain, id: it.id }));
  if (!items.length) return;
  try {
    const r = await api('/api/quick-hub/hide', { items });
    notify(r?.message || `Cleared ${items.length} finished item(s).`, !r?.ok);
    if (r?.ok) await loadHub(true);
  } catch (err) {
    notify(`Clear failed: ${err?.message || err}`, true);
  }
}

function sliceWindow(list, offset, take) {
  if (!Array.isArray(list) || !list.length) return [];
  if (list.length <= take) return list;
  const start = offset % list.length;
  const out = [];
  for (let i = 0; i < take; i++) out.push(list[(start + i) % list.length]);
  return out;
}

function shuffleLane(lane) {
  const pools = hub.value?.recPools;
  if (lane === 'play') {
    const n = pools?.play?.length || 0;
    if (n > 6) playOffset.value = (playOffset.value + 6) % n;
  } else if (lane === 'watch') {
    const n = pools?.watchFilms?.length || 0;
    if (n > 4) watchOffset.value = (watchOffset.value + 4) % n;
  } else if (lane === 'listen') {
    const n = pools?.listen?.length || 0;
    if (n > 6) listenOffset.value = (listenOffset.value + 6) % n;
  }
}

async function skipRecommendation(r) {
  if (!r) return;
  try {
    const res = await api('/api/quick-hub/dismiss-rec', {
      domain: r.domain,
      id: r.id,
      title: r.title,
      genres: r.genres || []
    });
    notify(res?.message || `Skipped ${r.title}.`, !res?.ok);
    if (res?.ok) await loadHub(true);
  } catch (err) {
    notify(`Skip failed: ${err?.message || err}`, true);
  }
}

function fileDeleteTitle(it) {
  if (it.domain === 'film') return 'Move Movie to Recycle Bin';
  if (it.domain === 'game') return it.steamAppId ? 'Snapshot Saves & Uninstall via Steam' : 'Snapshot Saves & Recycle Game Folder';
  if (it.domain === 'tv') return 'Remove Show from TV Tracker';
  return 'Delete Local Audio File';
}

const recs = computed(() => {
  const pools = hub.value?.recPools;
  if (!pools) return hub.value?.recommendations || { play: [], watch: [], listen: [] };
  const films = sliceWindow(pools.watchFilms || [], watchOffset.value, 4);
  const tvs = sliceWindow(pools.watchTv || [], 0, 2);
  return {
    play: sliceWindow(pools.play || [], playOffset.value, 6),
    watch: films.concat(tvs),
    listen: sliceWindow(pools.listen || [], listenOffset.value, 6)
  };
});
const signals = computed(() => hub.value?.dataSignals || {});

const scopeTitle = computed(() => {
  if (scope.value === 'last30') return 'Last 30 Days';
  if (scope.value === 'progress') return 'All In-Progress';
  const hit = monthOptions.value.find(m => m.key === activeMonthKey.value);
  return hit?.label || hub.value?.monthLabel || 'This Month';
});

function domainMeta(d) {
  if (d === 'game') return { label: 'Game', badge: 'badge-emerald', accent: 'accent-emerald', icon: 'gamepad', verb: 'Play', color: 'var(--text-emerald)' };
  if (d === 'film') return { label: 'Movie', badge: 'badge-gold', accent: 'accent-gold', icon: 'film', verb: 'Watch', color: 'var(--text-gold)' };
  if (d === 'tv') return { label: 'TV Series', badge: 'badge-indigo', accent: 'accent-indigo', icon: 'tv', verb: 'Watch', color: 'var(--text-indigo)' };
  return { label: 'Music', badge: 'badge-indigo', accent: 'accent-indigo', icon: 'music', verb: 'Listen', color: 'var(--text-indigo)' };
}

function artKey(it, prefix = 'c') {
  return `${prefix}:${it.domain}:${it.id}`;
}

function itemArtUrl(it, prefix = 'c') {
  const k = artKey(it, prefix);
  if (brokenArt.value[k]) {
    if (it.domain === 'game') return fallbackGameSvgUrl(it.title, it.source || 'GAME');
    return '';
  }
  if (it.domain === 'game') return gameCoverUrl({ ...it, name: it.title }, 'cover');
  if (it.domain === 'film') return filmPosterUrl(it);
  if (it.domain === 'tv') return it.posterUrl || '';
  if (it.domain === 'music') {
    if (it.coverUrl) return it.coverUrl;
    if (it.source === 'ost' && it.albumId && it.hasCover !== false) return ostCoverUrl(it.albumId);
    if (it.source === 'local' && (it.coverTrackId || it.trackId) && it.hasCover !== false) return universalCoverUrl(it.coverTrackId || it.trackId);
  }
  return '';
}

function onArtError(it, prefix = 'c') {
  brokenArt.value[artKey(it, prefix)] = true;
}

function primaryBtnLabel(it) {
  if (it.domain === 'game') return 'Continue';
  if (it.domain === 'film') return it.resumeAt && !it.isFinished ? 'Resume' : 'Continue';
  if (it.domain === 'tv') return it.resumeEpisode && it.resumeAt ? `Resume ${it.resumeEpisode}` : (it.nextLocalEpisode ? `Play ${it.nextLocalEpisode}` : 'Open Show');
  return 'Play Again';
}

async function launchContinue(it) {
  if (it.domain === 'game') {
    await quickAutoTuneAndLaunch('game', { id: it.id, name: it.title });
    return;
  }
  if (it.domain === 'film') {
    await quickAutoTuneAndLaunch('film', { id: it.id, title: it.title });
    return;
  }
  if (it.domain === 'tv') {
    if (it.localEpisodeCount > 0 && (it.nextLocalEpisode || it.resumeEpisode)) {
      await quickAutoTuneAndLaunch('tv', {
        id: it.id,
        title: it.title,
        year: it.year,
        genres: it.genres || [],
        episodeCode: it.resumeEpisode || it.nextLocalEpisode
      });
    } else {
      switchTab('tab-tvseries');
      notify(`Opened TV Series for ${it.title}.`);
    }
    return;
  }
  if (it.domain === 'music') {
    await playMusicItem(it);
  }
}

async function playMusicItem(it) {
  try {
    if (it.source === 'ost' && (it.albumId || it.id)) {
      if(await playOstAlbum(it.albumId || it.id, it.trackIndex || 0, it.experienceKey || '', it.albumId ? it.title : ''))
        notify('Playing ' + it.title);
      return;
    }
    if (it.source === 'local') {
      const allLocal = store.universalMusicLibrary?.tracks || [];
      const match = allLocal.find(t => it.experienceKey ? it.experienceKey===t.experienceKey : t.id===(it.trackId||it.id));
      const chosen = match || {
        id: it.experienceKey || it.trackId || it.id,
        itemId: it.experienceKey || it.trackId || it.id,
        experienceKey: it.experienceKey || '',
        title: it.title,
        artist: it.artist || '',
        album: it.album || 'Offline Library',
        format: it.format || 'LOCAL',
        source: 'local'
      };
      const album = match?.editionKey ? allLocal.filter(t=>t.editionKey===match.editionKey) : [chosen];
      if(await playUniversalTrack(chosen, album, {
        id: chosen.editionKey || chosen.id,
        gameName: it.artist || 'Offline Library',
        albumTitle: it.album || it.title,
        primaryFormat: it.format || 'LOCAL'
      })) notify('Playing ' + it.title);
      return;
    }
    playUniversalTrack({
      id: it.id,
      title: it.title,
      artist: it.artist || '',
      album: it.album || 'Online Stream',
      source: 'online',
      queryOrUrl: it.queryOrUrl || `${it.artist || ''} - ${it.title || ''}`.trim()
    });
  } catch (err) {
    notify(`Playback error: ${err?.message || err}`, true);
  }
}

function openDetails(it) {
  if (it.domain === 'game') store.gameStudioId = it.id;
  else if (it.domain === 'film') store.filmDossierId = it.id;
  else if (it.domain === 'tv') {
    store.openTvSeriesId = it.id;
    switchTab('tab-tvseries');
  } else if (it.domain === 'music') switchTab('tab-music');
}

function openTune(it) {
  if (it.domain === 'game') openAutoTuneModal('game', { id: it.id, name: it.title });
  else if (it.domain === 'film') openAutoTuneModal('film', { id: it.id, title: it.title });
  else if (it.domain === 'tv') openAutoTuneModal('tv', { id: it.id, title: it.title, year: it.year, genres: it.genres || [] });
  else openAutoTuneModal('music', { id: it.albumId || it.id, albumTitle: it.album || it.title, gameName: it.artist || '', primaryFormat: it.format || '' });
}

async function launchRec(it) {
  if (it.domain === 'game') await quickAutoTuneAndLaunch('game', { id: it.id, name: it.title });
  else if (it.domain === 'film') await quickAutoTuneAndLaunch('film', { id: it.id, title: it.title });
  else if (it.domain === 'tv') {
    if (it.localEpisodeCount > 0 && it.nextLocalEpisode) {
      await quickAutoTuneAndLaunch('tv', { id: it.id, title: it.title, year: it.year, genres: it.genres || [], episodeCode: it.nextLocalEpisode });
    } else {
      store.openTvSeriesId = it.id;
      switchTab('tab-tvseries');
      notify(`Opened TV Series dossier for ${it.title}.`);
    }
  } else {
    await playMusicItem(it);
  }
}

function shortDate(lbl) {
  if (!lbl) return '';
  return lbl.length >= 16 ? lbl.slice(5, 16) : lbl;
}
</script>

<template>
  <section class="view-pane">
    <!-- Hero Header -->
    <div class="card accent-emerald" style="margin-bottom:14px;padding:14px 16px;">
      <div style="display:flex;justify-content:space-between;align-items:flex-start;flex-wrap:wrap;gap:12px;">
        <div>
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="play" :size="18" style="color:var(--emerald);" />
            <h1 style="font-size:19px;font-weight:800;margin:0;color:var(--text-main);">Quick Entertainment &amp; Continue</h1>
            <span class="badge badge-emerald">{{ scopeTitle }}</span>
          </div>
          <div style="font-size:12px;color:var(--text-muted);margin-top:4px;">
            Everything you played, watched, or listened to — jump right back in, plus quick Play / Watch / Listen picks from your real past data.
          </div>
        </div>
        <div class="btn-row" style="align-items:center;">
          <div v-if="monthOptions.length > 1" style="display:inline-flex;align-items:center;gap:3px;">
            <button class="btn btn-sm btn-cyan" style="padding:4px 6px;" :disabled="!canPrevMonth" title="Previous month" @click="stepPrevMonth">
              <BreezeIcon name="arrow-left" :size="12" />
            </button>
            <select
              class="select"
              :value="activeMonthKey"
              style="padding:3px 7px;font-size:11.5px;"
              title="Browse monthly entertainment history (up to 12 months)"
              @change="scope = 'month'; selectedMonth = $event.target.value"
            >
              <option v-for="m in monthOptions" :key="m.key" :value="m.key">{{ m.label }} ({{ m.count }})</option>
            </select>
            <button class="btn btn-sm btn-cyan" style="padding:4px 6px;" :disabled="!canNextMonth" title="Next month" @click="stepNextMonth">
              <BreezeIcon name="arrow-right" :size="12" />
            </button>
          </div>
          <button class="chip" :class="{ active: scope === 'month' }" @click="scope = 'month'; selectedMonth = hub?.currentMonthKey || ''">
            This Month ({{ hub ? ((hub.counts?.thisMonth?.games||0)+(hub.counts?.thisMonth?.films||0)+(hub.counts?.thisMonth?.tv||0)+(hub.counts?.thisMonth?.music||0)) : '…' }})
          </button>
          <button class="chip" :class="{ active: scope === 'last30' }" @click="scope = 'last30'">
            Last 30 Days ({{ hub ? ((hub.counts?.last30?.games||0)+(hub.counts?.last30?.films||0)+(hub.counts?.last30?.tv||0)+(hub.counts?.last30?.music||0)) : '…' }})
          </button>
          <button class="chip" :class="{ active: scope === 'progress' }" @click="scope = 'progress'">
            All In-Progress ({{ hub ? ((hub.counts?.inProgress?.games||0)+(hub.counts?.inProgress?.films||0)+(hub.counts?.inProgress?.tv||0)+(hub.counts?.inProgress?.music||0)) : '…' }})
          </button>
          <button class="btn btn-sm btn-cyan" :disabled="loading" @click="loadHub(false)">
            <BreezeIcon name="refresh" :size="12" /> {{ loading ? 'Loading...' : 'Refresh' }}
          </button>
        </div>
      </div>

      <!-- Compact Activity Counters + Data Signal Line -->
      <div class="qh-kpi-row">
        <button class="qh-kpi emerald" :class="{ active: domainFilter === 'game' }" title="Filter Quick &amp; Continue by PC Games" @click="domainFilter = domainFilter === 'game' ? 'all' : 'game'">
          <span class="qh-kpi-val" style="color:var(--text-emerald);">{{ activeCounts.games }}</span>
          <span class="qh-kpi-lbl"><BreezeIcon name="gamepad" :size="12" /> Games</span>
        </button>
        <button class="qh-kpi gold" :class="{ active: domainFilter === 'film' }" title="Filter Quick &amp; Continue by Movies" @click="domainFilter = domainFilter === 'film' ? 'all' : 'film'">
          <span class="qh-kpi-val" style="color:var(--text-gold);">{{ activeCounts.films }}</span>
          <span class="qh-kpi-lbl"><BreezeIcon name="film" :size="12" /> Movies</span>
        </button>
        <button class="qh-kpi indigo" :class="{ active: domainFilter === 'tv' }" title="Filter Quick &amp; Continue by TV Series" @click="domainFilter = domainFilter === 'tv' ? 'all' : 'tv'">
          <span class="qh-kpi-val" style="color:var(--text-indigo);">{{ activeCounts.tv }}</span>
          <span class="qh-kpi-lbl"><BreezeIcon name="tv" :size="12" /> TV Series</span>
        </button>
        <button class="qh-kpi indigo" :class="{ active: domainFilter === 'music' }" title="Filter Quick &amp; Continue by Music &amp; OSTs" @click="domainFilter = domainFilter === 'music' ? 'all' : 'music'">
          <span class="qh-kpi-val" style="color:var(--text-indigo);">{{ activeCounts.music }}</span>
          <span class="qh-kpi-lbl"><BreezeIcon name="music" :size="12" /> Music</span>
        </button>
      </div>

      <div v-if="hub" style="display:flex;gap:6px;flex-wrap:wrap;align-items:center;margin-top:10px;font-size:11px;color:var(--text-muted);">
        <span class="badge badge-violet">Past-Data Signals</span>
        <span>{{ signals.recentGameCount || 0 }} recent games</span>
        <span>·</span>
        <span>{{ signals.recentFilmCount || 0 }} movies</span>
        <span>·</span>
        <span>{{ signals.recentTvCount || 0 }} TV shows</span>
        <span>·</span>
        <span>{{ signals.recentMusicCount || 0 }} tracks</span>
        <template v-if="signals.avgSessionLabel">
          <span>·</span><span>{{ signals.avgSessionLabel }}</span>
        </template>
        <template v-if="signals.topGenres?.length">
          <span v-for="gn in signals.topGenres.slice(0, 4)" :key="gn" class="badge badge-cyan">{{ gn }}</span>
        </template>
      </div>
    </div>

    <div v-if="errorMsg" class="card accent-crimson" style="margin-bottom:14px;color:var(--text-crimson);font-size:12.5px;">
      {{ errorMsg }}
    </div>

    <!-- Continue Where You Left Off -->
    <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:10px;">
      <h2 style="font-size:14.5px;font-weight:800;margin:0;color:var(--text-main);">
        Continue Where You Left Off
        <span style="font-size:11.5px;font-weight:600;color:var(--text-muted);margin-left:6px;">{{ scopedContinue.length }} item(s)</span>
      </h2>
      <div class="btn-row" style="align-items:center;">
        <button
          v-for="[val, lbl] in [['all','All'],['game','Games'],['film','Movies'],['tv','TV'],['music','Music']]"
          :key="val"
          class="chip"
          :class="{ active: domainFilter === val }"
          @click="domainFilter = val"
        >{{ lbl }}</button>
        <button
          class="chip"
          :class="{ active: hideFinished }"
          style="display:inline-flex;align-items:center;gap:4px;white-space:nowrap;"
          :title="hideFinished ? 'Finished items are hidden — click to show them' : 'Hide finished items from this view'"
          @click="hideFinished = !hideFinished"
        >
          <BreezeIcon name="check" :size="11" /><span>Hide Finished{{ activeCounts.finished > 0 ? ` (${activeCounts.finished})` : '' }}</span>
        </button>
        <button
          class="btn btn-sm btn-amber"
          :class="quickHubFilterCount > 0 ? 'tab-active' : 'tab-idle'"
          :disabled="quickHubFilterCount === 0"
          title="Reset Quick &amp; Continue domain, Hide Finished &amp; time-window filters"
          @click="clearAllQuickHubFilters"
        >
          <BreezeIcon name="x" :size="11" /> Clear All Filters{{ quickHubFilterCount > 0 ? ` (${quickHubFilterCount})` : '' }}
        </button>
        <button
          v-if="finishedInActiveScope.length > 0"
          class="btn btn-sm btn-rose"
          style="display:inline-flex;align-items:center;gap:4px;white-space:nowrap;"
          title="Clear all finished cards from Quick &amp; Continue (keeps files/games untouched; undoable via Restore Hidden)"
          @click="clearAllFinished"
        >
          <BreezeIcon name="trash" :size="11" /> Clear All Finished ({{ finishedInActiveScope.length }})
        </button>
        <button
          v-if="totalHiddenCount > 0"
          class="btn btn-sm btn-amber"
          title="Inspect &amp; restore individual hidden items/skipped picks, or restore all"
          @click="hiddenDrawerOpen = !hiddenDrawerOpen"
        >
          <BreezeIcon name="undo" :size="11" /> Hidden &amp; Skipped ({{ totalHiddenCount }})
        </button>
      </div>
    </div>

    <!-- INDIVIDUAL HIDDEN / SKIPPED RESTORE PANEL -->
    <div v-if="hiddenDrawerOpen && totalHiddenCount > 0" class="card accent-amber" style="margin-bottom:14px;padding:10px 12px;">
      <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
        <strong style="font-size:12.5px;color:var(--text-amber);">Hidden Continue Cards &amp; Skipped Recommendations ({{ totalHiddenCount }})</strong>
        <div class="btn-row">
          <button v-if="(hub?.dismissedRecKeys || []).length" class="btn btn-sm btn-cyan" @click="restoreAllDismissedRecs">Restore All Skipped Recs</button>
          <button class="btn btn-sm btn-emerald" @click="restoreAllHidden">Restore Everything</button>
          <button class="btn btn-sm btn-rose" @click="hiddenDrawerOpen = false">Close</button>
        </div>
      </div>
      <div v-if="(hub?.hiddenKeys || []).length" style="margin-bottom:8px;">
        <div style="font-size:11px;color:var(--text-muted);margin-bottom:4px;">Hidden from Continue ({{ hub.hiddenKeys.length }}):</div>
        <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
          <button v-for="hk in hub.hiddenKeys" :key="'hk-' + hk" class="btn btn-sm btn-amber" @click="restoreSingleHiddenKey(hk)">↺ {{ hk }}</button>
        </div>
      </div>
      <div v-if="(hub?.dismissedRecKeys || []).length">
        <div style="font-size:11px;color:var(--text-muted);margin-bottom:4px;">Skipped Recommendations ({{ hub.dismissedRecKeys.length }} — restoring also clears dislike weight):</div>
        <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
          <button v-for="dk in hub.dismissedRecKeys" :key="'dk-' + dk" class="btn btn-sm btn-purple" @click="restoreSingleDismissedRec(dk)">↺ {{ dk }}</button>
        </div>
      </div>
    </div>

    <div v-if="loading && !hub" class="card" style="padding:26px;text-align:center;color:var(--text-muted);margin-bottom:18px;">
      Scanning recent activity across Games, Movies, TV Series &amp; Music…
    </div>

    <div v-else-if="!scopedContinue.length" class="card" style="padding:24px;text-align:center;color:var(--text-muted);margin-bottom:18px;">
      <div style="font-size:13px;font-weight:700;color:var(--text-main);margin-bottom:4px;">
        No {{ domainFilter === 'all' ? 'activity' : domainFilter }} recorded in {{ scopeTitle }} yet.
      </div>
      <div style="font-size:11.8px;margin-bottom:10px;">
        Music tracks start logging automatically when played in the Jukebox; movies, TV, and games sync from live play &amp; watch history.
      </div>
      <div class="btn-row" style="justify-content:center;">
        <button v-if="scope !== 'last30'" class="btn btn-sm btn-cyan" @click="scope = 'last30'">View Last 30 Days</button>
        <button v-if="scope !== 'progress'" class="btn btn-sm btn-cyan" @click="scope = 'progress'">View All In-Progress</button>
        <button v-if="domainFilter !== 'all'" class="btn btn-sm btn-cyan" @click="domainFilter = 'all'">Show All Domains</button>
      </div>
    </div>

    <div v-else class="qh-continue-grid" style="margin-bottom:20px;">
      <div v-for="it in scopedContinue" :key="`${it.domain}:${it.id}`" class="qh-card" :class="[domainMeta(it.domain).accent, { 'qh-card-finished': it.isFinished }]">
        <div class="qh-art-wrap" @click="openDetails(it)" style="cursor:pointer;">
          <img
            v-if="itemArtUrl(it, 'c')"
            :src="itemArtUrl(it, 'c')"
            :alt="it.title"
            loading="lazy"
            class="qh-art-img"
            referrerpolicy="no-referrer"
            @error="onArtError(it, 'c')"
          />
          <div v-else class="qh-art-fallback">
            <BreezeIcon :name="domainMeta(it.domain).icon" :size="24" />
          </div>
        </div>
        <div class="qh-card-body">
          <div style="display:flex;align-items:center;gap:5px;flex-wrap:wrap;margin-bottom:3px;">
            <span class="badge" :class="domainMeta(it.domain).badge" style="font-size:10px;">{{ domainMeta(it.domain).label }}</span>
            <span v-if="it.resumeLabel" class="badge" :class="it.isFinished ? 'badge-emerald' : 'badge-amber'" style="font-size:10px;">
              <BreezeIcon v-if="it.isFinished" name="check" :size="10" style="margin-right:2px;vertical-align:-1px;" />{{ it.resumeLabel }}
            </span>
            <span v-if="it.is4K" class="badge badge-gold" style="font-size:10px;">4K</span>
          </div>
          <div class="qh-title" :title="it.title" @click="openDetails(it)">{{ it.title }}</div>
          <div class="qh-sub">
            {{ it.subtitle }}<template v-if="it.lastLabel"> · {{ shortDate(it.lastLabel) }}</template>
          </div>
          <div class="btn-row" style="gap:4px;margin-top:auto;padding-top:7px;">
            <button class="btn btn-sm btn-emerald" style="flex:1;min-width:0;white-space:nowrap;" :title="it.resumeAt ? `Resume at ${it.resumeAt}` : primaryBtnLabel(it)" @click="launchContinue(it)">
              <BreezeIcon name="play" :size="11" /> {{ primaryBtnLabel(it) }}
            </button>
            <button
              class="btn btn-sm btn-emerald"
              :class="(it.isFinished) ? 'tab-active' : 'tab-idle'"
              :disabled="busyKey === `${it.domain}:${it.id}`"
              :title="it.isFinished ? 'Finished — click to mark In Progress' : 'Mark as Finished'"
              @click="toggleFinished(it)"
            >
              <BreezeIcon name="check" :size="11" />
            </button>
            <button class="btn btn-sm btn-cyan" title="Auto-Optimal Setup" @click="openTune(it)">
              <BreezeIcon name="sliders" :size="11" />
            </button>
            <button class="btn btn-sm btn-cyan" title="Open Details" @click="openDetails(it)">
              <BreezeIcon name="info" :size="11" />
            </button>
            <button class="btn btn-sm btn-rose" title="Clear from list or delete file" @click="openDeleteModal(it)">
              <BreezeIcon name="trash" :size="11" />
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- Quick Recommendations: Play / Watch / Listen -->
    <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;gap:8px;flex-wrap:wrap;">
      <h2 style="font-size:14.5px;font-weight:800;margin:0;color:var(--text-main);">
        Quick Recommendations
        <span style="font-size:11.5px;font-weight:600;color:var(--text-muted);margin-left:6px;">Ranked by your ratings, history &amp; genre weights</span>
      </h2>
      <button class="btn btn-sm btn-purple" @click="switchTab('tab-brain')">
        <BreezeIcon name="cpu" :size="12" /> Tune Taste Weights
      </button>
    </div>

    <div class="qh-rec-lanes">
      <!-- PLAY LANE -->
      <section class="card accent-emerald qh-lane">
        <div class="qh-lane-head">
          <div style="display:flex;align-items:center;gap:6px;">
            <BreezeIcon name="gamepad" :size="15" style="color:var(--emerald);" />
            <strong style="color:var(--text-emerald);font-size:13.5px;">Play Now</strong>
          </div>
          <div style="display:flex;align-items:center;gap:5px;">
            <button v-if="(hub?.recPools?.play?.length || 0) > 6" class="btn btn-sm btn-cyan" style="padding:2px 6px;" title="Shuffle next game picks" @click="shuffleLane('play')">
              <BreezeIcon name="shuffle" :size="11" />
            </button>
            <span class="badge badge-emerald">{{ recs.play?.length || 0 }}</span>
          </div>
        </div>
        <div v-if="!recs.play?.length" class="qh-empty-lane">No installed game recommendations found yet.</div>
        <div v-else class="qh-rec-list">
          <div v-for="r in recs.play" :key="r.id" class="qh-rec-row">
            <img
              :src="itemArtUrl(r, 'rp')"
              :alt="r.title"
              class="qh-rec-thumb"
              loading="lazy"
              @error="onArtError(r, 'rp')"
              @click="openDetails(r)"
            />
            <div class="qh-rec-info">
              <div class="qh-rec-title" :title="r.title" @click="openDetails(r)">{{ r.title }}</div>
              <div class="qh-rec-meta">
                <span class="badge badge-emerald" style="font-size:9.5px;">{{ r.tag }}</span>
                <span v-if="r.matchPct > 0" class="badge badge-violet" style="font-size:9.5px;">{{ r.matchPct }}%</span>
                <span v-if="r.isCoop" class="badge badge-pink" style="font-size:9.5px;">Co-Op</span>
              </div>
              <div class="qh-rec-why" :title="r.why">{{ r.why }}</div>
            </div>
            <div style="display:flex;gap:4px;flex-shrink:0;">
              <button class="btn btn-sm btn-emerald" title="Play" @click="launchRec(r)">
                <BreezeIcon name="play" :size="11" />
              </button>
              <button class="btn btn-sm btn-purple" title="Not interested (skip &amp; train taste weights)" @click="skipRecommendation(r)">
                <BreezeIcon name="x" :size="11" />
              </button>
            </div>
          </div>
        </div>
      </section>

      <!-- WATCH LANE -->
      <section class="card accent-gold qh-lane">
        <div class="qh-lane-head">
          <div style="display:flex;align-items:center;gap:6px;">
            <BreezeIcon name="film" :size="15" style="color:var(--gold);" />
            <strong style="color:var(--text-gold);font-size:13.5px;">Watch Tonight</strong>
          </div>
          <div style="display:flex;align-items:center;gap:5px;">
            <button v-if="(hub?.recPools?.watchFilms?.length || 0) > 4" class="btn btn-sm btn-cyan" style="padding:2px 6px;" title="Shuffle next movie picks" @click="shuffleLane('watch')">
              <BreezeIcon name="shuffle" :size="11" />
            </button>
            <span class="badge badge-gold">{{ recs.watch?.length || 0 }}</span>
          </div>
        </div>
        <div v-if="!recs.watch?.length" class="qh-empty-lane">No movies or TV series available to recommend yet.</div>
        <div v-else class="qh-rec-list">
          <div v-for="r in recs.watch" :key="`${r.domain}:${r.id}`" class="qh-rec-row">
            <img
              v-if="itemArtUrl(r, 'rw')"
              :src="itemArtUrl(r, 'rw')"
              :alt="r.title"
              class="qh-rec-thumb"
              loading="lazy"
              referrerpolicy="no-referrer"
              @error="onArtError(r, 'rw')"
              @click="openDetails(r)"
            />
            <div v-else class="qh-rec-thumb qh-rec-thumb-fb">
              <BreezeIcon :name="r.domain === 'tv' ? 'tv' : 'film'" :size="16" />
            </div>
            <div class="qh-rec-info">
              <div class="qh-rec-title" :title="r.title" @click="openDetails(r)">{{ r.title }}</div>
              <div class="qh-rec-meta">
                <span class="badge" :class="r.domain === 'tv' ? 'badge-indigo' : 'badge-gold'" style="font-size:9.5px;">{{ r.tag }}</span>
                <span v-if="r.matchPct > 0" class="badge badge-violet" style="font-size:9.5px;">{{ r.matchPct }}%</span>
                <span v-else-if="r.rating > 0" class="badge badge-gold" style="font-size:9.5px;">{{ r.rating }}</span>
              </div>
              <div class="qh-rec-why" :title="r.why">{{ r.why }}</div>
            </div>
            <div style="display:flex;gap:4px;flex-shrink:0;">
              <button class="btn btn-sm btn-gold" :title="r.domain === 'tv' ? 'Play / Open Show' : 'Watch'" @click="launchRec(r)">
                <BreezeIcon name="play" :size="11" />
              </button>
              <button class="btn btn-sm btn-purple" title="Not interested (skip &amp; train taste weights)" @click="skipRecommendation(r)">
                <BreezeIcon name="x" :size="11" />
              </button>
            </div>
          </div>
        </div>
      </section>

      <!-- LISTEN LANE -->
      <section class="card accent-indigo qh-lane">
        <div class="qh-lane-head">
          <div style="display:flex;align-items:center;gap:6px;">
            <BreezeIcon name="music" :size="15" style="color:var(--indigo);" />
            <strong style="color:var(--text-indigo);font-size:13.5px;">Listen Next</strong>
          </div>
          <div style="display:flex;align-items:center;gap:5px;">
            <button v-if="(hub?.recPools?.listen?.length || 0) > 6" class="btn btn-sm btn-cyan" style="padding:2px 6px;" title="Shuffle next music picks" @click="shuffleLane('listen')">
              <BreezeIcon name="shuffle" :size="11" />
            </button>
            <span class="badge badge-indigo">{{ recs.listen?.length || 0 }}</span>
          </div>
        </div>
        <div v-if="!recs.listen?.length" class="qh-empty-lane">Add local music or OST albums in Music to get tailored picks.</div>
        <div v-else class="qh-rec-list">
          <div v-for="r in recs.listen" :key="`${r.source}:${r.id}`" class="qh-rec-row">
            <img
              v-if="itemArtUrl(r, 'rl')"
              :src="itemArtUrl(r, 'rl')"
              :alt="r.title"
              class="qh-rec-thumb square"
              loading="lazy"
              @error="onArtError(r, 'rl')"
              @click="openDetails(r)"
            />
            <div v-else class="qh-rec-thumb square qh-rec-thumb-fb">
              <BreezeIcon name="music" :size="16" />
            </div>
            <div class="qh-rec-info">
              <div class="qh-rec-title" :title="r.title" @click="playMusicItem(r)">{{ r.title }}</div>
              <div class="qh-rec-meta">
                <span class="badge badge-indigo" style="font-size:9.5px;">{{ r.tag }}</span>
                <span v-if="r.format" class="badge badge-teal" style="font-size:9.5px;">{{ r.format }}</span>
              </div>
              <div class="qh-rec-why" :title="r.why">{{ r.why }}</div>
            </div>
            <div style="display:flex;gap:4px;flex-shrink:0;">
              <button class="btn btn-sm btn-indigo" title="Listen Now" @click="launchRec(r)">
                <BreezeIcon name="play" :size="11" />
              </button>
              <button class="btn btn-sm btn-cyan" title="Not interested (skip from recommendations)" @click="skipRecommendation(r)">
                <BreezeIcon name="x" :size="11" />
              </button>
            </div>
          </div>
        </div>
      </section>
    </div>

    <!-- Safe In-App Remove / Delete Confirmation Modal -->
    <div v-if="deleteModal" class="modal-backdrop" @click.self="!deleteModal.busy && (deleteModal = null)">
      <div class="modal-box" style="max-width:500px;">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;gap:8px;">
          <div style="display:flex;align-items:center;gap:7px;">
            <BreezeIcon name="trash" :size="16" style="color:var(--crimson);" />
            <strong style="font-size:15px;color:var(--text-main);">Remove or Delete Item</strong>
          </div>
          <button class="btn btn-sm btn-rose" :disabled="deleteModal.busy" @click="deleteModal = null" title="Close">
            <BreezeIcon name="x" :size="14" />
          </button>
        </div>

        <div class="card" style="padding:10px 12px;margin-bottom:12px;">
          <div style="display:flex;gap:6px;align-items:center;flex-wrap:wrap;margin-bottom:4px;">
            <span class="badge" :class="domainMeta(deleteModal.item.domain).badge">{{ domainMeta(deleteModal.item.domain).label }}</span>
            <span v-if="deleteModal.item.isFinished" class="badge badge-emerald">Finished</span>
            <span v-if="deleteModal.item.sizeGb > 0" class="badge badge-gold">{{ deleteModal.item.sizeGb }} GB</span>
          </div>
          <div style="font-size:14px;font-weight:800;color:var(--text-main);">{{ deleteModal.item.title }}</div>
          <div v-if="deleteModal.item.filePath || deleteModal.item.installDir" style="font-size:11px;color:var(--text-muted);margin-top:4px;word-break:break-all;">
            <code>{{ deleteModal.item.filePath || deleteModal.item.installDir }}</code>
          </div>
        </div>

        <div class="card accent-amber" style="padding:10px 12px;margin-bottom:10px;">
          <div style="font-size:12.5px;font-weight:700;color:var(--text-amber);margin-bottom:3px;">Option 1 — Clear from Quick &amp; Continue (Safest)</div>
          <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;">
            Hides this card from Quick &amp; Continue without touching any installed game or media file. You can undo anytime via <strong>Restore Hidden</strong> (music removes that play log entry).
          </div>
          <button class="btn btn-sm btn-amber" :disabled="deleteModal.busy" @click="confirmHideFromList">
            Clear from Quick &amp; Continue
          </button>
        </div>

        <div v-if="deleteModal.item.canDeleteFile" class="card accent-crimson" style="padding:10px 12px;margin-bottom:12px;">
          <div style="font-size:12.5px;font-weight:700;color:var(--text-crimson);margin-bottom:3px;">Option 2 — {{ fileDeleteTitle(deleteModal.item) }}</div>
          <div v-if="deleteModal.item.domain === 'film'" style="margin-bottom:8px;">
            <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:6px;">
              Sends directly to the Windows Recycle Bin (recoverable) with library-root protection.
            </div>
            <div class="btn-row">
              <button class="chip" :class="{ active: deleteModal.filmMode === 'fileOnly' }" @click="deleteModal.filmMode = 'fileOnly'">Video File Only</button>
              <button class="chip" :class="{ active: deleteModal.filmMode === 'folder' }" @click="deleteModal.filmMode = 'folder'">Entire Movie Folder</button>
            </div>
          </div>
          <div v-else-if="deleteModal.item.domain === 'game'" style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;">
            Runs a Ludusavi save backup first, then {{ deleteModal.item.steamAppId ? 'opens Steam Uninstall confirmation.' : 'moves the game folder safely to the Windows Recycle Bin.' }}
          </div>
          <div v-else-if="deleteModal.item.domain === 'tv'" style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;">
            Removes this show from the TV tracker (episode files stay untouched on disk).
          </div>
          <div v-else style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;">
            Deletes the local audio file from your library and clears it from play history.
          </div>
          <button class="btn btn-sm btn-rose" :disabled="deleteModal.busy" @click="confirmDeleteFile">
            <BreezeIcon name="trash" :size="11" /> {{ deleteModal.busy ? 'Working...' : fileDeleteTitle(deleteModal.item) }}
          </button>
        </div>

        <div style="display:flex;justify-content:flex-end;">
          <button class="btn btn-sm btn-rose" :disabled="deleteModal.busy" @click="deleteModal = null">Cancel</button>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.qh-kpi-row {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 8px;
  margin-top: 12px;
}
.qh-kpi {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 2px;
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
  border-radius: 9px;
  padding: 8px 12px;
  cursor: pointer;
  color: var(--text-main);
  transition: border-color 0.14s ease, background 0.14s ease;
}
.qh-kpi:hover,
.qh-kpi.active {
  border-color: var(--emerald);
  background: var(--emerald-dim);
}
.qh-kpi-val {
  font-size: 20px;
  font-weight: 800;
  line-height: 1.1;
}
.qh-kpi-lbl {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: 11px;
  color: var(--text-muted);
}
.qh-continue-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(310px, 1fr));
  gap: 10px;
}
.qh-card {
  display: flex;
  gap: 11px;
  background: var(--bg-card);
  border: 1px solid var(--border-subtle);
  border-radius: 11px;
  padding: 10px;
  min-width: 0;
}
.qh-card-finished {
  border-color: color-mix(in srgb, var(--emerald) 45%, var(--border-subtle));
}
.qh-art-wrap {
  width: 68px;
  height: 96px;
  border-radius: 7px;
  overflow: hidden;
  flex-shrink: 0;
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
}
.qh-art-img {
  width: 100%;
  height: 100%;
  object-fit: cover;
  display: block;
}
.qh-art-fallback {
  width: 100%;
  height: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  color: var(--text-muted);
}
.qh-card-body {
  display: flex;
  flex-direction: column;
  flex: 1;
  min-width: 0;
}
.qh-title {
  font-size: 13px;
  font-weight: 800;
  color: var(--text-main);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  cursor: pointer;
}
.qh-title:hover {
  color: var(--text-sky);
}
.qh-sub {
  font-size: 11px;
  color: var(--text-muted);
  margin-top: 2px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.qh-rec-lanes {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 12px;
}
.qh-lane {
  padding: 12px;
  min-width: 0;
}
.qh-lane-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  margin-bottom: 10px;
}
.qh-empty-lane {
  font-size: 11.8px;
  color: var(--text-muted);
  padding: 14px 4px;
  text-align: center;
}
.qh-rec-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.qh-rec-row {
  display: flex;
  align-items: center;
  gap: 9px;
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
  border-radius: 8px;
  padding: 6px 8px;
  min-width: 0;
}
.qh-rec-thumb {
  width: 38px;
  height: 52px;
  border-radius: 5px;
  object-fit: cover;
  flex-shrink: 0;
  cursor: pointer;
  background: var(--bg-card);
  border: 1px solid var(--border-subtle);
}
.qh-rec-thumb.square {
  width: 44px;
  height: 44px;
}
.qh-rec-thumb-fb {
  display: flex;
  align-items: center;
  justify-content: center;
  color: var(--text-muted);
}
.qh-rec-info {
  flex: 1;
  min-width: 0;
}
.qh-rec-title {
  font-size: 12px;
  font-weight: 700;
  color: var(--text-main);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  cursor: pointer;
}
.qh-rec-meta {
  display: flex;
  gap: 4px;
  flex-wrap: wrap;
  margin-top: 2px;
}
.qh-rec-why {
  font-size: 10.5px;
  color: var(--text-muted);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  margin-top: 2px;
}
@media (max-width: 1120px) {
  .qh-rec-lanes {
    grid-template-columns: 1fr;
  }
}
@media (max-width: 720px) {
  .qh-kpi-row {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
</style>
