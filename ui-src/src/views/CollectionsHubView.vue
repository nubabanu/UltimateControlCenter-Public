<script setup>
import { ref, computed, watch, onMounted, defineAsyncComponent } from 'vue';
import {
  store, api, notify, loadCollections, loadUniversalMusic, loadSavedLibrary, openCollectionPicker,
  getItemLabels, gameCoverUrl, filmPosterUrl, ostCoverUrl, universalCoverUrl, resolveApiMediaUrl, stripApiSessionToken, switchTab
} from '../stores/appStore';
import { playCustomMusicAlbum, playUniversalTrack, playOstAlbum, fmtSec } from '../composables/useJukebox';
import BreezeIcon from '../components/BreezeIcon.vue';
import { QUALITY_TIERS, estimateMbForTracks, formatSize } from '../utils/musicQuality';
import { useViewPref } from '../utils/viewPrefs';
import { askConfirm } from '../composables/useConfirm';

const SteamParityModal = defineAsyncComponent(() => import('../components/SteamParityModal.vue'));
const viewSection = useViewPref('collectionsHub', 'viewSection', 'manual'); // manual | smart

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-collections') return;
  if (nav.subTab && ['manual', 'smart'].includes(nav.subTab)) {
    viewSection.value = nav.subTab;
  }
  store.pendingNav = null;
}, { immediate: true });

const COLORS = [
  { id: 'indigo', label: 'Indigo', var: 'var(--indigo)' },
  { id: 'emerald', label: 'Emerald', var: 'var(--emerald)' },
  { id: 'gold', label: 'Gold', var: 'var(--gold)' },
  { id: 'pink', label: 'Pink', var: 'var(--pink)' },
  { id: 'purple', label: 'Violet', var: 'var(--violet)' },
  { id: 'teal', label: 'Teal', var: 'var(--teal)' },
  { id: 'copper', label: 'Copper', var: 'var(--copper)' },
  { id: 'lime', label: 'Lime', var: 'var(--lime)' },
  { id: 'cyan', label: 'Sky', var: 'var(--sky)' },
  { id: 'amber', label: 'Amber', var: 'var(--amber)' },
  { id: 'rose', label: 'Crimson', var: 'var(--crimson)' }
];

const domainFilter = useViewPref('collections', 'domainFilter', 'all'); // all | music | game | film | tv | mixed | labels
const activeLabelFilter = useViewPref('collections', 'activeLabelFilter', '');
const openCollectionId = ref(null);
const smartShelfKey = ref(''); // '' | offline_music | games_playing | films_progress | top_rated | coop_picks
const dlQuality = useViewPref('collections', 'dlQuality', 'flac');
const downloadingAll = ref(false);
const quickAddQuery = ref('');
const tvSeriesCache = ref([]);

onMounted(async () => {
  try {
    const r = await api('/api/tvseries/list?rescan=0');
    if (Array.isArray(r?.series)) tvSeriesCache.value = r.series;
    else if (Array.isArray(r?.items)) tvSeriesCache.value = r.items;
  } catch {}
});

// Create / Edit Modal
const formOpen = ref(false);
const editId = ref('');
const formName = ref('');
const formDomain = ref('music');
const formColor = ref('indigo');
const formDesc = ref('');
const savingForm = ref(false);

onMounted(async () => {
  await Promise.all([loadCollections(), loadUniversalMusic(false)]);
});

const allCollections = computed(() => store.collectionsData?.collections || []);
const allLabels = computed(() => store.collectionsData?.labels || []);
const itemLabelsMap = computed(() => store.collectionsData?.itemLabels || {});

const collectionsFilterCount = computed(() =>
  (domainFilter.value !== 'all' ? 1 : 0) +
  (activeLabelFilter.value ? 1 : 0) +
  (smartShelfKey.value ? 1 : 0)
);

function clearAllCollectionsFilters() {
  domainFilter.value = 'all';
  activeLabelFilter.value = '';
  smartShelfKey.value = '';
  openCollectionId.value = null;
}

const filteredCollections = computed(() => {
  if (domainFilter.value === 'all') return allCollections.value;
  if (domainFilter.value === 'labels') return [];
  return allCollections.value.filter(c => c.domain === domainFilter.value);
});

const activeCollection = computed(() => {
  if (!openCollectionId.value) return null;
  return allCollections.value.find(c => c.id === openCollectionId.value) || null;
});

const totalTaggedCount = computed(() => Object.keys(itemLabelsMap.value).length);
const musicAlbumCount = computed(() => allCollections.value.filter(c => c.domain === 'music').length);

const activeCollectionOnlineTracks = computed(() => {
  if (!activeCollection.value) return [];
  const local = store.universalMusicLibrary?.tracks || [];
  return (activeCollection.value.items || []).filter(it => {
    if (it.domain !== 'music' || it.source === 'ost') return false;
    const isLocal = local.some(lt => lt.id === it.itemId || (it.queryOrPath && lt.sourceUrl === it.queryOrPath));
    return !isLocal && it.source !== 'local';
  });
});

const activeCollectionOnlineCount = computed(() => activeCollectionOnlineTracks.value.length);
const missingEstMb = computed(() => estimateMbForTracks(activeCollectionOnlineTracks.value, dlQuality.value));

// Cross-domain items resolved for a chosen label
const itemsForActiveLabel = computed(() => {
  const lbl = activeLabelFilter.value;
  if (!lbl) return [];
  const target = lbl.toLowerCase();
  const out = [];
  for (const [key, labels] of Object.entries(itemLabelsMap.value)) {
    if (!(labels || []).some(x => x.toLowerCase() === target)) continue;
    const colon = key.indexOf(':');
    if (colon <= 0) continue;
    const domain = key.slice(0, colon);
    const id = key.slice(colon + 1);
    if (domain === 'game') {
      const g = store.games.find(x => String(x.id) === id);
      out.push({ domain, itemId: id, title: g?.name || id, subtitle: g?.source || 'Game', coverUrl: g ? gameCoverUrl(g) : '' });
    } else if (domain === 'film') {
      const f = store.films.find(x => String(x.id) === id);
      out.push({ domain, itemId: id, title: f?.title || id, subtitle: f ? `${f.year || ''} Film` : 'Film', coverUrl: f ? filmPosterUrl(f) : '' });
    } else if (domain === 'music') {
      const lt = (store.universalMusicLibrary?.tracks || []).find(x => x.id === id);
      if (lt) {
        out.push({ domain, itemId: id, experienceKey: lt.experienceKey || '', source: 'local', title: lt.title, subtitle: `${lt.artist || lt.album} (${lt.format})`, coverUrl: lt.coverPath ? universalCoverUrl(lt.id) : '' });
      } else {
        const [albId, trIdx] = id.split('::');
        const alb = (store.musicOverview?.ostLibrary?.albums || []).find(x => x.id === albId);
        out.push({ domain, itemId: id, source: 'ost', albumId: albId, trackIndex: trIdx ? Number(trIdx) : 0, title: alb?.albumTitle || id, subtitle: alb?.gameName || 'Soundtrack', coverUrl: alb ? ostCoverUrl(alb.id) : '' });
      }
    } else if (domain === 'tv') {
      const s = tvSeriesCache.value.find(x => String(x.id) === id);
      out.push({ domain, itemId: id, title: s?.title || id, subtitle: s ? `${s.year || ''} TV Series` : 'TV Series', coverUrl: resolveApiMediaUrl(s?.posterUrl || '') });
    } else {
      out.push({ domain, itemId: id, title: id, subtitle: domain.toUpperCase(), coverUrl: '' });
    }
  }
  return out;
});

// Smart Dynamic Shelves (auto-computed like Steam Dynamic Collections + Spotify Smart Mixes)
const smartShelves = computed(() => {
  const localTracks = store.universalMusicLibrary?.tracks || [];
  const gamesPlaying = store.games.filter(g => ['playing', 'in_progress'].includes(g.completionStatus || g.userStatus));
  const filmsProgress = store.films.filter(f => f.resumeAt && f.watchStatus !== 'finished' && !f.isWatched);
  const topGames = store.games.filter(g => (g.metacriticScore || 0) >= 85);
  const topFilms = store.films.filter(f => (f.imdbRating || 0) >= 8.5 || (f.metacriticScore || 0) >= 85);
  const coopGames = store.games.filter(g => g.isCoop);
  return [
    { key: 'offline_music', title: 'Offline Music Library', color: 'teal', count: localTracks.length, desc: 'Every downloaded track ready offline' },
    { key: 'films_progress', title: 'Films In Progress', color: 'gold', count: filmsProgress.length, desc: 'Resume right where you left off' },
    { key: 'games_playing', title: 'Games In Progress', color: 'emerald', count: gamesPlaying.length, desc: 'Active campaigns & rotation' },
    { key: 'top_rated', title: 'High-Rated 85+ Gems', color: 'violet', count: topGames.length + topFilms.length, desc: 'Acclaimed games & films (85+ / 8.5★)' },
    { key: 'coop_picks', title: 'Co-Op & Couple Picks', color: 'pink', count: coopGames.length, desc: 'Split-screen & local co-op library' }
  ];
});

const activeShelfItems = computed(() => {
  const k = smartShelfKey.value;
  if (k === 'offline_music') {
    return (store.universalMusicLibrary?.tracks || []).map(t => ({
      domain: 'music', itemId: t.id, experienceKey: t.experienceKey || '', source: 'local', title: t.title, subtitle: `${t.artist || t.album} • ${t.format}`,
      coverUrl: t.coverPath ? universalCoverUrl(t.id) : '', raw: t
    }));
  }
  if (k === 'games_playing') {
    return store.games.filter(g => ['playing', 'in_progress'].includes(g.completionStatus || g.userStatus)).map(g => ({
      domain: 'game', itemId: g.id, title: g.name, subtitle: `${g.source || 'PC'} • ${g.playtimeHours || 0}h`, coverUrl: gameCoverUrl(g), raw: g
    }));
  }
  if (k === 'films_progress') {
    return store.films.filter(f => f.resumeAt && f.watchStatus !== 'finished' && !f.isWatched).map(f => ({
      domain: 'film', itemId: f.id, title: f.title, subtitle: `${f.year || ''} • Resume at ${f.resumeAt}`, coverUrl: filmPosterUrl(f), raw: f
    }));
  }
  if (k === 'top_rated') {
    const gs = store.games.filter(g => (g.metacriticScore || 0) >= 85).slice(0, 30).map(g => ({
      domain: 'game', itemId: g.id, title: g.name, subtitle: `MC ${g.metacriticScore} • ${g.source || 'Game'}`, coverUrl: gameCoverUrl(g), raw: g
    }));
    const fs = store.films.filter(f => (f.imdbRating || 0) >= 8.5 || (f.metacriticScore || 0) >= 85).slice(0, 30).map(f => ({
      domain: 'film', itemId: f.id, title: f.title, subtitle: `IMDb ${f.imdbRating || '-'} • MC ${f.metacriticScore || '-'}`, coverUrl: filmPosterUrl(f), raw: f
    }));
    return [...fs, ...gs];
  }
  if (k === 'coop_picks') {
    return store.games.filter(g => g.isCoop).slice(0, 48).map(g => ({
      domain: 'game', itemId: g.id, title: g.name, subtitle: g.source || 'Co-Op', coverUrl: gameCoverUrl(g), raw: g
    }));
  }
  return [];
});

// Quick-add search inside an open collection across all local libraries
const quickAddMatches = computed(() => {
  const q = quickAddQuery.value.trim().toLowerCase();
  if (!q || !activeCollection.value) return [];
  const dom = activeCollection.value.domain;
  const out = [];
  if (dom === 'music' || dom === 'mixed') {
    for (const t of (store.universalMusicLibrary?.tracks || [])) {
      if (`${t.title} ${t.artist} ${t.album}`.toLowerCase().includes(q)) {
        out.push({ domain: 'music', itemId: t.id, experienceKey: t.experienceKey || '', source: 'local', title: t.title, subtitle: `${t.artist || t.album} (${t.format})`, coverUrl: t.coverPath ? universalCoverUrl(t.id) : '', durationSec: t.durationSec || 0 });
      }
      if (out.length >= 16) break;
    }
    for (const a of (store.musicOverview?.ostLibrary?.albums || [])) {
      if (`${a.gameName} ${a.albumTitle}`.toLowerCase().includes(q)) {
        out.push({ domain: 'music', itemId: a.id, source: 'ost', title: a.albumTitle, subtitle: `${a.gameName} (${a.primaryFormat})`, coverUrl: ostCoverUrl(a.id) });
      }
      if (out.length >= 20) break;
    }
  }
  if (dom === 'game' || dom === 'mixed') {
    for (const g of store.games) {
      if ((g.name || '').toLowerCase().includes(q)) {
        out.push({ domain: 'game', itemId: g.id, source: 'game', title: g.name, subtitle: g.source || 'PC Game', coverUrl: gameCoverUrl(g) });
      }
      if (out.length >= 26) break;
    }
  }
  if (dom === 'film' || dom === 'mixed') {
    for (const f of store.films) {
      if ((f.title || '').toLowerCase().includes(q)) {
        out.push({ domain: 'film', itemId: f.id, source: 'film', title: f.title, subtitle: `${f.year || ''} Film`, coverUrl: stripApiSessionToken(filmPosterUrl(f)) });
      }
      if (out.length >= 32) break;
    }
  }
  if (dom === 'tv' || dom === 'mixed') {
    for (const s of tvSeriesCache.value) {
      if ((s.title || '').toLowerCase().includes(q)) {
        out.push({ domain: 'tv', itemId: String(s.id), source: 'tv', title: s.title, subtitle: `${s.year || ''} TV Series`, coverUrl: stripApiSessionToken(s.posterUrl || '') });
      }
      if (out.length >= 38) break;
    }
  }
  return out.slice(0, 14);
});

function openCreateModal(domainPreset = 'music') {
  editId.value = '';
  formName.value = '';
  formDomain.value = domainPreset;
  formColor.value = domainPreset === 'game' ? 'emerald' : domainPreset === 'film' ? 'gold' : 'indigo';
  formDesc.value = '';
  formOpen.value = true;
}

function openEditModal(col) {
  editId.value = col.id;
  formName.value = col.name;
  formDomain.value = col.domain || 'mixed';
  formColor.value = col.color || 'indigo';
  formDesc.value = col.description || '';
  formOpen.value = true;
}

async function saveForm() {
  if (!formName.value.trim()) return;
  savingForm.value = true;
  try {
    const r = await api('/api/collections/save', {
      id: editId.value,
      name: formName.value.trim(),
      domain: formDomain.value,
      color: formColor.value,
      description: formDesc.value.trim()
    });
    notify(r.message, !r.ok);
    if (r.ok) {
      formOpen.value = false;
      await loadCollections();
      if (r.collection?.id && !editId.value) openCollectionId.value = r.collection.id;
    }
  } finally {
    savingForm.value = false;
  }
}

const pendingConfirm = ref(null); // { title, message, confirmLabel, onConfirm }

function deleteCol(col) {
  pendingConfirm.value = {
    title: `Delete Collection "${col.name}"?`,
    message: 'Your downloaded songs, games, films, and TV series stay untouched on disk — only the collection grouping is removed.',
    confirmLabel: 'Delete Collection',
    onConfirm: async () => {
      const r = await api('/api/collections/delete', { id: col.id });
      notify(r.message, !r.ok);
      if (openCollectionId.value === col.id) openCollectionId.value = null;
      await loadCollections();
    }
  };
}

async function mutateItem(colId, item, action) {
  const r = await api('/api/collections/item', {
    collectionId: colId,
    action,
    domain: item.domain,
    itemId: item.itemId,
    experienceKey: item.experienceKey || '',
    title: item.title,
    subtitle: item.subtitle,
    coverUrl: item.coverUrl || '',
    source: item.source || item.domain,
    queryOrPath: item.queryOrPath || '',
    trackIndex: item.trackIndex ?? -1,
    durationSec: item.durationSec ?? 0
  });
  notify(r.message, !r.ok);
  await loadCollections();
}

function deleteGlobalLabel(lbl) {
  pendingConfirm.value = {
    title: `Remove Label "${lbl}"?`,
    message: 'This strips the label from every item across your library without deleting any media files.',
    confirmLabel: 'Remove Label',
    onConfirm: async () => {
      const r = await api('/api/collections/label', { action: 'delete_global', label: lbl });
      notify(r.message, !r.ok);
      if (activeLabelFilter.value === lbl) activeLabelFilter.value = '';
      await loadCollections();
    }
  };
}

async function downloadAllMissingTracks(col) {
  if (!col) return;
  const local = store.universalMusicLibrary?.tracks || [];
  const missing = (col.items || []).filter(it => {
    if (it.domain !== 'music' || it.source === 'ost' || it.source === 'local') return false;
    return !local.some(lt => lt.id === it.itemId || (it.queryOrPath && lt.sourceUrl === it.queryOrPath));
  });
  if (!missing.length) {
    notify('All music tracks in this album are already offline!');
    return;
  }
  downloadingAll.value = true;
  let started = 0;
  try {
    for (const it of missing) {
      const r = await api('/api/music/universal/download', {
        queryOrUrl: it.queryOrPath || `${it.subtitle || ''} - ${it.title}`.trim(),
        title: it.title,
        artist: it.subtitle || '',
        album: col.name,
        coverUrl: it.coverUrl || '',
        quality: dlQuality.value,
        isAlbum: false,
        targetCollectionId: col.id
      });
      if (r?.ok) started++;
      else if (r?.missingTool) {
        notify(r.message, true);
        return;
      }
    }
    notify(`Queued ${started} track(s) from '${col.name}' for offline download — view progress in Music & Downloads!`);
  } catch (err) {
    notify(err?.message || 'Batch download failed.', true);
  } finally {
    downloadingAll.value = false;
  }
}

function openItem(it) {
  if (it.domain === 'game') {
    store.gameStudioId = it.itemId;
  } else if (it.domain === 'film') {
    store.filmDossierId = it.itemId;
  } else if (it.domain === 'tv') {
    store.openTvSeriesId = it.itemId;
    switchTab('tab-tvseries');
  } else if (it.domain === 'music') {
    const tracks = (activeCollection.value?.items || []).filter(x => x.domain === 'music');
    let index = tracks.indexOf(it);
    if (index < 0) index = tracks.findIndex(x => it.experienceKey ? x.experienceKey === it.experienceKey : x.itemId === it.itemId);
    if (index >= 0) {
      playCustomMusicAlbum(activeCollection.value, index);
    } else if (it.source === 'ost') {
      const albId = it.albumId || String(it.itemId).split('::')[0];
      const trIdx = it.trackIndex >= 0 ? it.trackIndex : Number(String(it.itemId).split('::')[1] || 0);
      playOstAlbum(albId, trIdx, it.experienceKey || '');
    } else {
      playUniversalTrack(it);
    }
  }
}

function domainBadgeClass(d) {
  if (d === 'game') return 'badge-emerald';
  if (d === 'film') return 'badge-gold';
  if (d === 'tv' || d === 'music') return 'badge-indigo';
  return 'badge-pink';
}

function colMosaics(col) {
  return (col.items || []).map(i => resolveApiMediaUrl(i.coverUrl)).filter(Boolean).slice(0, 4);
}

const backupInputRef = ref(null);
const importMergeMode = ref(true);

async function downloadSingleOnlineTrack(col, it) {
  const r = await api('/api/music/universal/download', {
    queryOrUrl: it.queryOrPath || `${it.subtitle || ''} - ${it.title}`.trim(),
    title: it.title,
    artist: it.subtitle || '',
    album: col.name,
    coverUrl: it.coverUrl || '',
    quality: dlQuality.value,
    isAlbum: false,
    targetCollectionId: col.id
  });
  notify(r?.message || `Queued '${it.title}' for offline download!`, !r?.ok);
}

async function sortActiveCollection(sortBy) {
  if (!activeCollection.value) return;
  const r = await api('/api/collections/item', { collectionId: activeCollection.value.id, action: 'sort', sortBy });
  notify(r?.message || 'Sorted collection.', !r?.ok);
  if (r?.ok) await loadCollections();
}

async function clearActiveCollection() {
  if (!activeCollection.value) return;
  if (!(await askConfirm(`Clear ALL ${(activeCollection.value.items || []).length} items from '${activeCollection.value.name}'? (Media files remain untouched.)`, 'Clear Collection Items'))) return;
  const r = await api('/api/collections/item', { collectionId: activeCollection.value.id, action: 'clear' });
  notify(r?.message || 'Cleared collection.', !r?.ok);
  if (r?.ok) await loadCollections();
}

function exportSingleCollection(col, asM3u = false) {
  if (!col) return;
  let content;
  let mime = 'application/json';
  let ext = 'json';
  if (asM3u) {
    mime = 'audio/x-mpegurl';
    ext = 'm3u8';
    const lines = ['#EXTM3U', `#PLAYLIST:${col.name}`];
    for (const it of (col.items || [])) {
      lines.push(`#EXTINF:${it.durationSec || -1},${it.subtitle ? `${it.subtitle} - ` : ''}${it.title}`);
      lines.push(it.queryOrPath || it.itemId);
    }
    content = lines.join('\n');
  } else {
    content = JSON.stringify({ schema: 'ucc-single-collection-v1', exportedAt: new Date().toISOString(), collection: col }, null, 2);
  }
  const blob = new Blob([content], { type: mime });
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = `${(col.name || 'collection').replace(/[^a-z0-9_-]+/gi, '_')}.${ext}`;
  a.click();
  URL.revokeObjectURL(a.href);
  notify(`Exported '${col.name}' as .${ext}!`);
}

async function saveSmartShelfAsCollection() {
  const sh = smartShelves.value.find(x => x.key === smartShelfKey.value);
  if (!sh || !activeShelfItems.value.length) return;
  const created = await api('/api/collections/save', {
    name: `${sh.title} (${new Date().toISOString().slice(0, 10)})`,
    domain: sh.key === 'offline_music' ? 'music' : (sh.key === 'games_playing' || sh.key === 'coop_picks' ? 'game' : (sh.key === 'films_progress' ? 'film' : 'mixed')),
    color: sh.color || 'indigo',
    description: sh.desc
  });
  if (!created?.ok || !created.collection?.id) { notify('Failed to create collection.', true); return; }
  for (const it of activeShelfItems.value.slice(0, 80)) {
    await api('/api/collections/item', {
      collectionId: created.collection.id, action: 'add', domain: it.domain, itemId: it.itemId,
      experienceKey: it.experienceKey || '',
      title: it.title, subtitle: it.subtitle || '', coverUrl: it.coverUrl || '', source: it.source || it.domain
    });
  }
  await loadCollections();
  openCollectionId.value = created.collection.id;
  smartShelfKey.value = '';
  notify(`Saved smart shelf '${sh.title}' as a custom collection!`);
}

async function exportUserBackup() {
  const r = await api('/api/system/export-user-data');
  if (!r?.ok) { notify('Export failed.', true); return; }
  const blob = new Blob([JSON.stringify(r, null, 2)], { type: 'application/json' });
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = `ucc-backup-${new Date().toISOString().slice(0, 10)}.json`;
  a.click();
  URL.revokeObjectURL(a.href);
  notify('Exported collections, labels, saved library & UI prefs backup!');
}
async function importUserBackupFile(ev) {
  const f = ev.target.files?.[0];
  if (!f) return;
  try {
    const parsed = JSON.parse(await f.text());
    const payload = parsed.collection
      ? { collectionsStore: { collections: [parsed.collection] }, merge: true }
      : { ...parsed, merge: !!importMergeMode.value };
    const r = await api('/api/system/import-user-data', payload);
    notify(r?.message || 'Backup restored.', !r?.ok);
    if (r?.ok) await Promise.all([loadCollections(), loadSavedLibrary(), loadUniversalMusic(true)]);
  } catch {
    notify('Invalid backup JSON file.', true);
  }
  ev.target.value = '';
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Collections, Dynamic Smart Rules, Custom Albums &amp; Labels</h1>
        <p class="section-desc">Manual cross-media playlists/albums/labels AND live auto-updating Dynamic Smart Collections unified in one place.</p>
      </div>
      <div class="btn-row">
        <button class="btn btn-sm btn-indigo" :class="viewSection === 'manual' ? 'tab-active' : 'tab-idle'" @click="viewSection = 'manual'">
          <BreezeIcon name="folder" :size="13" /> Manual Collections, Albums &amp; Labels
        </button>
        <button class="btn btn-sm btn-indigo" :class="viewSection === 'smart' ? 'tab-active' : 'tab-idle'" @click="viewSection = 'smart'" title="Live auto-updating rule-based Dynamic Smart Collections across all games">
          <BreezeIcon name="sparkles" :size="13" /> Dynamic Smart Collections
        </button>
        <button v-if="viewSection === 'manual'" class="btn btn-sm btn-emerald" @click="openCreateModal(domainFilter === 'all' || domainFilter === 'labels' ? 'music' : domainFilter)">
          <BreezeIcon name="plus" :size="13" /> New Album / Collection
        </button>
        <button class="btn btn-sm btn-emerald" @click="exportUserBackup" title="Export Collections, Labels, Saved Library &amp; UI Prefs JSON">Export Backup</button>
        <label style="display:inline-flex;align-items:center;gap:4px;font-size:11px;color:var(--text-muted);cursor:pointer;" title="Merge keeps existing collections &amp; adds imported items; uncheck to replace all">
          <input type="checkbox" v-model="importMergeMode" /> Merge
        </label>
        <input ref="backupInputRef" type="file" accept=".json" style="display:none;" @change="importUserBackupFile" />
        <button class="btn btn-sm btn-indigo" @click="backupInputRef?.click()" title="Import full backup OR a single exported collection JSON">Import JSON</button>
      </div>
    </div>

    <SteamParityModal v-if="viewSection === 'smart'" :embedded="true" :allowed-tabs="['collections']" default-tab="collections" />

    <template v-else>
    <!-- Summary KPIs -->
    <div class="grid-4" style="margin-bottom:14px;">
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--text-indigo);">{{ allCollections.length }}</div>
        <div class="stat-lbl">Total Collections</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--text-emerald);">{{ musicAlbumCount }}</div>
        <div class="stat-lbl">Custom Music Albums</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--text-teal);">{{ allLabels.length }}</div>
        <div class="stat-lbl">Custom Labels</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--text-gold);">{{ totalTaggedCount }}</div>
        <div class="stat-lbl">Labeled Items</div>
      </div>
    </div>

    <!-- Smart Dynamic Shelves -->
    <div class="card accent-pink" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Smart Dynamic Shelves (Auto-Computed Across Your Libraries)</span>
        <div v-if="smartShelfKey" class="btn-row">
          <button v-if="activeShelfItems.length" class="btn btn-sm btn-emerald" @click="saveSmartShelfAsCollection">Save as Collection</button>
          <button class="btn btn-sm btn-cyan" @click="smartShelfKey = ''">Close Shelf</button>
        </div>
      </div>
      <div style="display:grid;grid-template-columns:repeat(auto-fit, minmax(175px, 1fr));gap:8px;">
        <button
          v-for="sh in smartShelves"
          :key="sh.key"
          class="card"
          :class="`accent-${sh.color} btn-${sh.color} btn-solid`"
          style="padding:10px;text-align:left;cursor:pointer;background:var(--surface-row);margin:0;height:auto;white-space:normal;display:block;"
          :style="smartShelfKey === sh.key ? `border-color:var(--${sh.color});` : ''"
          :title="`Open ${sh.title} smart shelf`"
          @click="smartShelfKey = smartShelfKey === sh.key ? '' : sh.key; openCollectionId = null"
        >
          <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:3px;">
            <strong style="font-size:12.5px;color:var(--text-main);">{{ sh.title }}</strong>
            <span class="badge" :class="`badge-${sh.color}`">{{ sh.count }}</span>
          </div>
          <div style="font-size:11px;color:var(--text-muted);">{{ sh.desc }}</div>
        </button>
      </div>
      <div v-if="smartShelfKey" style="margin-top:12px;max-height:300px;overflow-y:auto;">
        <div v-if="!activeShelfItems.length" style="font-size:12px;color:var(--text-dim);padding:8px;">No items in this shelf yet.</div>
        <div v-for="it in activeShelfItems" :key="`${it.domain}:${it.experienceKey || it.itemId}`" class="setting-row" style="padding:6px 4px;">
          <div style="display:flex;align-items:center;gap:10px;min-width:0;flex:1;">
            <img v-if="it.coverUrl" :src="it.coverUrl" style="width:36px;height:36px;border-radius:6px;object-fit:cover;" />
            <div style="min-width:0;">
              <div style="font-weight:700;font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ it.title }}</div>
              <div style="font-size:11px;color:var(--text-muted);">{{ it.subtitle }}</div>
            </div>
          </div>
          <div class="btn-row">
            <span class="badge" :class="domainBadgeClass(it.domain)">{{ it.domain }}</span>
            <button class="btn btn-sm btn-teal" @click="openCollectionPicker(it.domain, it)" title="Add to Collection or Labels"><BreezeIcon name="tag" :size="12" /></button>
            <button class="btn btn-sm btn-emerald" @click="openItem(it)">{{ it.domain === 'music' ? 'Play' : 'Open' }}</button>
          </div>
        </div>
      </div>
    </div>

    <!-- Filter Bar -->
    <div class="toolbar">
      <button
        v-for="[v, l] in [['all', `All (${allCollections.length})`], ['music', 'Music Albums'], ['game', 'Games'], ['film', 'Films'], ['tv', 'TV Series'], ['mixed', 'Mixed'], ['labels', `Labels (${allLabels.length})`]]"
        :key="v"
        class="chip"
        :class="[v === 'labels' ? 'teal' : 'indigo', { active: domainFilter === v }]"
        @click="domainFilter = v; openCollectionId = null"
      >
        {{ l }}
      </button>
      <button
        class="btn btn-sm btn-amber"
        :class="collectionsFilterCount > 0 ? 'tab-active' : 'tab-idle'"
        :disabled="collectionsFilterCount === 0"
        title="Reset collection domain, active label &amp; smart shelf filters"
        @click="clearAllCollectionsFilters"
      >
        <BreezeIcon name="x" :size="11" /> Clear All Filters{{ collectionsFilterCount > 0 ? ` (${collectionsFilterCount})` : '' }}
      </button>
    </div>

    <!-- Global Label Browser Mode -->
    <div v-if="domainFilter === 'labels'" class="card accent-teal">
      <div class="card-title"><span>All Custom Labels Across Music, Games, Films &amp; TV</span></div>
      <div v-if="!allLabels.length" style="font-size:12.5px;color:var(--text-dim);">
        No labels created yet — click the <strong>+ Col</strong> / tag button on any song, game, film, or TV show to label it!
      </div>
      <div v-else>
        <div style="display:flex;flex-wrap:wrap;gap:6px;margin-bottom:14px;">
          <div v-for="lbl in allLabels" :key="lbl" style="display:inline-flex;align-items:center;gap:2px;">
            <button class="chip teal" :class="{ active: activeLabelFilter === lbl }" @click="activeLabelFilter = lbl">
              <BreezeIcon name="tag" :size="11" /> {{ lbl }}
            </button>
            <button class="btn btn-sm btn-rose" style="padding:2px 5px;font-size:10px;" title="Delete label globally" @click="deleteGlobalLabel(lbl)"><BreezeIcon name="x" :size="12" /></button>
          </div>
        </div>
        <div v-if="activeLabelFilter">
          <div style="font-size:12px;font-weight:700;color:var(--text-teal);margin-bottom:6px;">
            Items labeled "{{ activeLabelFilter }}" ({{ itemsForActiveLabel.length }})
          </div>
          <div v-for="it in itemsForActiveLabel" :key="`${it.domain}:${it.experienceKey || it.itemId}`" class="setting-row" style="padding:6px 4px;">
            <div style="display:flex;align-items:center;gap:10px;min-width:0;flex:1;">
              <img v-if="it.coverUrl" :src="it.coverUrl" style="width:36px;height:36px;border-radius:6px;object-fit:cover;" />
              <div style="min-width:0;">
                <div style="font-weight:700;font-size:12.5px;">{{ it.title }}</div>
                <div style="font-size:11px;color:var(--text-muted);">{{ it.subtitle }}</div>
              </div>
            </div>
            <div class="btn-row">
              <span class="badge" :class="domainBadgeClass(it.domain)">{{ it.domain }}</span>
              <button class="btn btn-sm btn-teal" @click="openCollectionPicker(it.domain, it)">Edit</button>
              <button class="btn btn-sm btn-emerald" @click="openItem(it)">{{ it.domain === 'music' ? 'Play' : 'Open' }}</button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- Opened Collection / Album Detail View -->
    <div v-else-if="activeCollection" class="card" :style="{ borderLeft: `4px solid var(--${activeCollection.color || 'indigo'})` }" style="margin-bottom:16px;">
      <div style="display:flex;justify-content:space-between;align-items:flex-start;flex-wrap:wrap;gap:10px;margin-bottom:12px;">
        <div>
          <div class="btn-row" style="margin-bottom:4px;">
            <button class="btn btn-sm btn-indigo" @click="openCollectionId = null"><BreezeIcon name="arrow-left" :size="12" /> Back</button>
            <span class="badge" :class="domainBadgeClass(activeCollection.domain)">{{ activeCollection.domain }}</span>
            <span class="badge badge-indigo">{{ (activeCollection.items || []).length }} item(s)</span>
          </div>
          <h2 style="font-size:18px;font-weight:800;margin:2px 0;">{{ activeCollection.name }}</h2>
          <p v-if="activeCollection.description" style="font-size:12px;color:var(--text-muted);">{{ activeCollection.description }}</p>
        </div>
        <div class="btn-row" style="flex-wrap:wrap;">
          <button v-if="(activeCollection.items || []).some(i => i.domain === 'music')" class="btn btn-sm btn-emerald" @click="playCustomMusicAlbum(activeCollection, 0)">
            <BreezeIcon name="play" :size="12" /> Play Album
          </button>
          <template v-if="activeCollectionOnlineCount > 0">
            <select v-model="dlQuality" class="select" style="padding:3px 6px;font-size:11.2px;">
              <option v-for="q in QUALITY_TIERS" :key="q.id" :value="q.id">
                {{ q.short }} (~{{ formatSize(estimateMbForTracks(activeCollectionOnlineTracks, q.id)) }})
              </option>
            </select>
            <button class="btn btn-sm btn-indigo" :disabled="downloadingAll" @click="downloadAllMissingTracks(activeCollection)">
              <BreezeIcon name="download" :size="12" /> Download {{ activeCollectionOnlineCount }} Missing (~{{ formatSize(missingEstMb) }})
            </button>
          </template>
          <button class="btn btn-sm btn-cyan" @click="sortActiveCollection('title')">Sort A–Z</button>
          <button class="btn btn-sm btn-teal" @click="exportSingleCollection(activeCollection, false)">Export JSON</button>
          <button v-if="(activeCollection.items || []).some(i => i.domain === 'music')" class="btn btn-sm btn-purple" @click="exportSingleCollection(activeCollection, true)">Export M3U</button>
          <button class="btn btn-sm btn-amber" @click="clearActiveCollection">Clear Items</button>
          <button class="btn btn-sm btn-indigo" @click="openEditModal(activeCollection)">Edit</button>
          <button class="btn btn-sm btn-rose" @click="deleteCol(activeCollection)" title="Remove Item"><BreezeIcon name="trash" :size="12" /></button>
        </div>
      </div>

      <!-- Quick Add Search Inside Collection -->
      <div style="margin-bottom:12px;">
        <input v-model="quickAddQuery" class="input" style="width:100%;" placeholder="Quick-add from your local music, OSTs, games, or films..." />
        <div v-if="quickAddMatches.length" style="margin-top:6px;background:var(--surface-row);border:1px solid var(--border);border-radius:8px;padding:6px;max-height:190px;overflow-y:auto;">
          <div v-for="m in quickAddMatches" :key="`${m.domain}:${m.experienceKey || m.itemId}`" class="setting-row" style="padding:4px 6px;">
            <div style="min-width:0;flex:1;">
              <span class="badge" :class="domainBadgeClass(m.domain)" style="margin-right:6px;font-size:9.5px;">{{ m.domain }}</span>
              <strong style="font-size:12px;">{{ m.title }}</strong>
              <span style="font-size:11px;color:var(--text-muted);margin-left:5px;">{{ m.subtitle }}</span>
            </div>
            <button class="btn btn-sm btn-emerald" @click="mutateItem(activeCollection.id, m, 'add')">+ Add</button>
          </div>
        </div>
      </div>

      <!-- Collection Items -->
      <div v-if="!(activeCollection.items || []).length" style="font-size:12.5px;color:var(--text-dim);padding:16px;text-align:center;">
        This collection is empty — type above to add local items, or click <strong>+ Album / Col</strong> on any song, game, film, or TV show!
      </div>
      <div v-else style="display:flex;flex-direction:column;gap:5px;">
        <div
          v-for="(it, idx) in activeCollection.items"
          :key="`${it.domain}:${it.experienceKey || it.itemId}`"
          class="setting-row"
          style="padding:7px 8px;background:var(--surface-row);border-radius:7px;"
        >
          <div style="display:flex;align-items:center;gap:10px;min-width:0;flex:1;">
            <span style="width:22px;font-size:11px;color:var(--text-dim);text-align:right;">{{ idx + 1 }}.</span>
            <img v-if="it.coverUrl" :src="resolveApiMediaUrl(it.coverUrl)" style="width:38px;height:38px;border-radius:6px;object-fit:cover;" />
            <div v-else style="width:38px;height:38px;border-radius:6px;background:var(--bg-input);display:flex;align-items:center;justify-content:center;color:var(--text-dim);">
              <BreezeIcon :name="it.domain === 'music' ? 'music' : it.domain === 'game' ? 'gamepad' : it.domain === 'tv' ? 'tv' : 'film'" :size="15" />
            </div>
            <div style="min-width:0;flex:1;">
              <div style="font-weight:700;font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ it.title }}</div>
              <div style="font-size:11px;color:var(--text-muted);display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
                <span>{{ it.subtitle }}</span>
                <span v-if="it.durationSec > 0">• {{ fmtSec(it.durationSec) }}</span>
                <span v-for="lbl in getItemLabels(it.domain, it.itemId)" :key="lbl" class="badge badge-teal" style="font-size:9.5px;">{{ lbl }}</span>
              </div>
            </div>
          </div>
          <div class="btn-row" style="gap:4px;">
            <span class="badge" :class="it.source === 'local' ? 'badge-teal' : it.source === 'online' ? 'badge-indigo' : domainBadgeClass(it.domain)" style="font-size:10px;">
              {{ it.source === 'local' ? 'OFFLINE' : it.source === 'online' ? 'ONLINE' : it.domain }}
            </span>
            <button v-if="it.domain === 'music' && it.source === 'online'" class="btn btn-sm btn-purple" title="Download this single track offline" @click="downloadSingleOnlineTrack(activeCollection, it)"><BreezeIcon name="download" :size="12" /></button>
            <button class="btn btn-sm btn-emerald" @click="openItem(it)">{{ it.domain === 'music' ? 'Play' : 'Open' }}</button>
            <button class="btn btn-sm btn-teal" title="Labels & Collections" @click="openCollectionPicker(it.domain, it)"><BreezeIcon name="tag" :size="12" /></button>
            <button class="btn btn-sm btn-indigo" :disabled="idx === 0" title="Move Up" @click="mutateItem(activeCollection.id, it, 'up')"><BreezeIcon name="arrow-up" :size="12" /></button>
            <button class="btn btn-sm btn-indigo" :disabled="idx === activeCollection.items.length - 1" title="Move Down" @click="mutateItem(activeCollection.id, it, 'down')"><BreezeIcon name="arrow-down" :size="12" /></button>
            <button class="btn btn-sm btn-rose" title="Remove from collection" @click="mutateItem(activeCollection.id, it, 'remove')"><BreezeIcon name="x" :size="12" /></button>
          </div>
        </div>
      </div>
    </div>

    <!-- Collections Grid -->
    <div v-else>
      <div v-if="!filteredCollections.length" class="card" style="text-align:center;padding:34px;">
        <div style="font-size:15px;font-weight:700;margin-bottom:6px;">No collections here yet</div>
        <p style="font-size:12.5px;color:var(--text-muted);margin-bottom:14px;">Create custom music albums, game rotations, film marathons, or mixed themed collections across everything you own or stream.</p>
        <button class="btn btn-emerald" @click="openCreateModal(domainFilter === 'all' ? 'music' : domainFilter)">
          <BreezeIcon name="plus" :size="13" /> Create Your First Collection
        </button>
      </div>
      <div v-else class="poster-grid" style="grid-template-columns:repeat(auto-fill, minmax(220px, 1fr));">
        <div
          v-for="col in filteredCollections"
          :key="col.id"
          class="poster-card"
          :style="{ borderTop: `3px solid var(--${col.color || 'indigo'})` }"
        >
          <div class="poster-wrap square" style="cursor:pointer;" @click="openCollectionId = col.id; quickAddQuery = ''">
            <div v-if="colMosaics(col).length >= 4" class="mosaic-grid">
              <img v-for="(u, i) in colMosaics(col)" :key="i" :src="u" loading="lazy" alt="" />
            </div>
            <img v-else-if="col.coverUrl" class="poster-img" :src="resolveApiMediaUrl(col.coverUrl)" loading="lazy" alt="" />
            <div v-else style="width:100%;height:100%;display:flex;align-items:center;justify-content:center;background:var(--bg-input);color:var(--text-indigo);">
              <BreezeIcon :name="col.domain === 'music' ? 'music' : col.domain === 'game' ? 'gamepad' : col.domain === 'film' ? 'film' : col.domain === 'tv' ? 'tv' : 'folder'" :size="36" />
            </div>
            <div class="poster-overlay-top">
              <span class="badge" :class="domainBadgeClass(col.domain)">{{ col.domain }}</span>
            </div>
            <div class="poster-gradient-bottom">
              <span class="badge badge-indigo">{{ (col.items || []).length }} item(s)</span>
            </div>
          </div>
          <div class="poster-body">
            <div>
              <div class="poster-title">{{ col.name }}</div>
              <div class="poster-sub">{{ col.description || 'Custom collection' }}</div>
            </div>
            <div class="btn-row">
              <button v-if="(col.items || []).some(x => x.domain === 'music')" class="btn btn-sm btn-emerald" @click="playCustomMusicAlbum(col, 0)"><BreezeIcon name="play" :size="12" /> Play</button>
              <button class="btn btn-sm btn-indigo" style="flex:1;" @click="openCollectionId = col.id; quickAddQuery = ''">Open</button>
              <button class="btn btn-sm btn-rose" title="Delete collection" @click="deleteCol(col)"><BreezeIcon name="trash" :size="12" /></button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- Create / Edit Collection Modal -->
    <div v-if="formOpen" class="modal-backdrop" @click.self="formOpen = false">
      <div class="modal-box" style="max-width:480px;">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
          <h3 style="font-size:16px;font-weight:800;">{{ editId ? 'Edit Collection' : 'New Custom Album / Collection' }}</h3>
          <button class="btn btn-sm btn-rose" @click="formOpen = false" title="Close"><BreezeIcon name="x" :size="14" /></button>
        </div>
        <div style="display:flex;flex-direction:column;gap:10px;">
          <div>
            <label style="font-size:11.5px;color:var(--text-muted);display:block;margin-bottom:3px;">Name</label>
            <input v-model="formName" class="input" style="width:100%;" placeholder="e.g. Late Night Synth, Weekend Co-Op, Noir Films..." @keydown.enter="saveForm" />
          </div>
          <div>
            <label style="font-size:11.5px;color:var(--text-muted);display:block;margin-bottom:3px;">Domain</label>
            <select v-model="formDomain" class="select" style="width:100%;">
              <option value="music">Music Album / Playlist</option>
              <option value="game">Games Collection</option>
              <option value="film">Films Collection</option>
              <option value="tv">TV Series Collection</option>
              <option value="mixed">Mixed (All Entertainment)</option>
            </select>
          </div>
          <div>
            <label style="font-size:11.5px;color:var(--text-muted);display:block;margin-bottom:3px;">Description</label>
            <textarea v-model="formDesc" class="input" rows="2" style="width:100%;" placeholder="Optional notes..."></textarea>
          </div>
          <div>
            <label style="font-size:11.5px;color:var(--text-muted);display:block;margin-bottom:5px;">Accent Color (11-Hue System)</label>
            <div style="display:flex;gap:6px;flex-wrap:wrap;">
              <button
                v-for="sw in COLORS"
                :key="sw.id"
                :title="sw.label"
                @click="formColor = sw.id"
                :style="{
                  width:'22px', height:'22px', borderRadius:'50%', cursor:'pointer', background:sw.var,
                  border: formColor === sw.id ? '2px solid var(--text-main)' : '1px solid var(--border)'
                }"
              ></button>
            </div>
          </div>
          <div class="btn-row" style="justify-content:flex-end;margin-top:4px;">
            <button class="btn btn-sm btn-rose" @click="formOpen = false">Cancel</button>
            <button class="btn btn-sm btn-emerald" :disabled="savingForm || !formName.trim()" @click="saveForm">
              {{ savingForm ? 'Saving...' : (editId ? 'Save Changes' : 'Create') }}
            </button>
          </div>
        </div>
      </div>
    </div>

    <div v-if="pendingConfirm" class="modal-backdrop" @click.self="pendingConfirm = null" style="z-index:1200;">
      <div class="modal-box" style="max-width:440px;">
        <h3 style="font-size:15px;font-weight:800;margin-bottom:8px;">{{ pendingConfirm.title }}</h3>
        <p style="font-size:12.5px;color:var(--text-muted);line-height:1.5;margin-bottom:14px;">{{ pendingConfirm.message }}</p>
        <div class="btn-row" style="justify-content:flex-end;">
          <button class="btn btn-sm btn-amber" @click="pendingConfirm = null">Cancel</button>
          <button class="btn btn-sm btn-rose" @click="const fn = pendingConfirm.onConfirm; pendingConfirm = null; fn();">
            {{ pendingConfirm.confirmLabel }}
          </button>
        </div>
      </div>
    </div>
    </template>
  </section>
</template>
