<script setup>
import { ref, computed, onMounted, onUnmounted, nextTick, watch } from 'vue';
import { api, notify, openExternalUrl, switchTab, ensureSavedLibraryOnDownloadStart, pollDownloadsBadge } from '../stores/appStore';
import { playUniversalTrack } from '../composables/useJukebox';
import { QUALITY_TIERS } from '../utils/musicQuality';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  defaultTab: { type: String, default: 'archive' }, // archive | indie | radio | settings
  defaultArchiveDomain: { type: String, default: 'film' }, // film | game | music
  compact: { type: Boolean, default: false }
});

const tab = ref(props.defaultTab || 'archive');
const st = ref(null);
const cfgForm = ref(null);
const itchKeyInput = ref('');
const jamendoKeyInput = ref('');
const savingCfg = ref(false);

// 1. Internet Archive State
const iaDomain = ref(props.defaultArchiveDomain || 'film');
const iaQuery = ref('');
const iaSort = ref('downloads_desc'); // downloads_desc | year_asc | year_desc | title_asc | rating_desc | added_desc
const iaLoading = ref(false);
const iaSourceUsed = ref('');
const iaItems = ref([]);
const iaPage = ref(1);
const iaTotalCount = ref(0);
const iaHasMore = ref(false);
const iaQualityModal = ref(null); // { loading, item, qualities, selectedIdx, musicTranscodeTier }
const infiniteScroll = ref(true);
const rootAnchor = ref(null);
const scrollSentinel = ref(null);
let scrollObs = null;
let boundMainEl = null;
let lastScrollTs = 0;

const IA_CHIPS = {
  film: ['Night of the Living Dead', 'Charade', 'His Girl Friday', 'Film Noir', 'Metropolis', 'Vincent Price', 'Buster Keaton'],
  game: ['Wesnoth', 'DOOM', 'Quake', 'Strategy', 'Adventure', 'RPG', 'Puzzle'],
  music: ['Goldberg Variations', 'Beethoven', 'Classical FLAC', 'Jazz Live', 'Soundtrack', 'Choral', 'Folk']
};

// 2. Indie & Co-Op Mods State
const indieProvider = ref('itch_free'); // itch_free | thunderstore | moddb
const tsCommunity = ref('lethal-company');
const indieQuery = ref('');
const indieLoading = ref(false);
const indieSourceUsed = ref('');
const indieItems = ref([]);
const indieOffset = ref(0);
const indieHasMore = ref(false);
const selectedVersionByPkg = ref({});

// 3. Global FLAC/HD Radio & Open Lossless Music State
const audioMode = ref('radio'); // radio | open_music
const radioQuery = ref('');
const radioTag = ref('');
const radioCountry = ref('');
const radioQuality = ref('hd_192_plus'); // flac_lossless | hd_320 | hd_192_plus | compact_low_data | any
const radioLoading = ref(false);
const radioSourceUsed = ref('');
const radioItems = ref([]);
const radioOffset = ref(0);
const radioHasMore = ref(false);

const openMusicQuery = ref('classical');
const openMusicQuality = ref('flac');
const openMusicLoading = ref(false);
const openMusicItems = ref([]);
const openMusicPage = ref(1);
const openMusicHasMore = ref(false);

const archiveFilterCount = computed(() =>
  (iaQuery.value.trim() ? 1 : 0) +
  (iaSort.value !== 'downloads_desc' ? 1 : 0) +
  (iaDomain.value !== (props.defaultArchiveDomain || 'film') ? 1 : 0)
);
function clearArchiveFilters() {
  iaQuery.value = '';
  iaSort.value = 'downloads_desc';
  iaDomain.value = props.defaultArchiveDomain || 'film';
  searchArchive(false);
}

const indieFilterCount = computed(() =>
  (indieQuery.value.trim() ? 1 : 0) +
  (indieProvider.value !== 'itch_free' ? 1 : 0)
);
function clearIndieFilters() {
  indieQuery.value = '';
  indieProvider.value = 'itch_free';
  searchIndieOrMods(false);
}

const defaultRadioTier = computed(() => cfgForm.value?.defaultRadioQuality || 'hd_192_plus');
const radioFilterCount = computed(() =>
  (radioQuery.value.trim() ? 1 : 0) +
  (radioTag.value.trim() ? 1 : 0) +
  (radioCountry.value.trim() ? 1 : 0) +
  (radioQuality.value !== defaultRadioTier.value ? 1 : 0)
);
function clearRadioFilters() {
  radioQuery.value = '';
  radioTag.value = '';
  radioCountry.value = '';
  radioQuality.value = defaultRadioTier.value;
  searchRadio(false);
}

const defaultOpenAudioTier = computed(() => cfgForm.value?.defaultAudioQuality || 'flac');
const openMusicFilterCount = computed(() =>
  (openMusicQuery.value.trim() && openMusicQuery.value.trim() !== 'classical' ? 1 : 0) +
  (openMusicQuality.value !== defaultOpenAudioTier.value ? 1 : 0)
);
function clearOpenMusicFilters() {
  openMusicQuery.value = 'classical';
  openMusicQuality.value = defaultOpenAudioTier.value;
  searchOpenMusic(false);
}

const RADIO_CHIPS = [
  { label: 'Lossless FLAC Audiophile', tier: 'flac_lossless', tag: '', q: '' },
  { label: 'Jazz HD', tier: 'hd_192_plus', tag: 'jazz', q: '' },
  { label: 'Classical Symphony', tier: 'hd_192_plus', tag: 'classical', q: '' },
  { label: 'Ambient / Chill', tier: 'hd_192_plus', tag: 'ambient', q: '' },
  { label: 'Türkiye Stations', tier: 'any', tag: '', q: '', country: 'TR' },
  { label: 'Deutschland Stations', tier: 'any', tag: '', q: '', country: 'DE' }
];

async function loadWave6Status() {
  try {
    const r = await api('/api/wave6/status');
    if (r?.ok) {
      st.value = r;
      cfgForm.value = JSON.parse(JSON.stringify(r.config));
      if (r.config?.defaultRadioQuality) radioQuality.value = r.config.defaultRadioQuality;
      if (r.config?.defaultAudioQuality) openMusicQuality.value = r.config.defaultAudioQuality;
      if (r.config?.defaultThunderstoreCommunity) tsCommunity.value = r.config.defaultThunderstoreCommunity;
    }
  } catch {}
}

async function saveWave6Config() {
  if (!cfgForm.value || savingCfg.value) return;
  savingCfg.value = true;
  try {
    const payload = { ...cfgForm.value };
    if (itchKeyInput.value.trim()) payload.itchIoApiKey = itchKeyInput.value.trim();
    if (jamendoKeyInput.value.trim()) payload.jamendoClientId = jamendoKeyInput.value.trim();
    const r = await api('/api/wave6/config', payload);
    if (r?.ok) {
      st.value = r;
      cfgForm.value = JSON.parse(JSON.stringify(r.config));
      itchKeyInput.value = '';
      jamendoKeyInput.value = '';
      notify('Saved Open Media providers, personal keys & default quality preferences.');
    }
  } finally {
    savingCfg.value = false;
  }
}

async function resetWave6Config() {
  if (!(await askConfirm('Reset Open Media provider toggles and default quality tiers to factory defaults?', 'Reset Open Media Defaults'))) return;
  const r = await api('/api/wave6/reset', {});
  if (r?.ok) {
    st.value = r;
    cfgForm.value = JSON.parse(JSON.stringify(r.config));
    notify('Reset Open Media settings to defaults.');
  }
}

function dedupeBy(existing, incoming, keyFn) {
  const out = [];
  const seen = new Set();
  for (const x of [...existing, ...incoming]) {
    const k = String(keyFn(x) || '');
    if (k && seen.has(k)) continue;
    if (k) seen.add(k);
    out.push(x);
  }
  return out;
}

async function searchArchive(append = false) {
  if (iaLoading.value) return;
  const nextPage = append === true ? iaPage.value + 1 : 1;
  const [sortField, sortOrd] = String(iaSort.value || 'downloads_desc').split('_');
  iaLoading.value = true;
  try {
    const r = await api('/api/wave6/archive/search', {
      query: iaQuery.value.trim(),
      domain: iaDomain.value,
      limit: 36,
      page: nextPage,
      sort: sortField || 'downloads',
      order: sortOrd || 'desc'
    });
    const inc = r?.items || [];
    iaItems.value = append === true ? dedupeBy(iaItems.value, inc, x => x.identifier) : inc;
    iaPage.value = nextPage;
    iaTotalCount.value = r?.totalCount || iaItems.value.length;
    iaHasMore.value = !!r?.hasMore && inc.length > 0;
    iaSourceUsed.value = r?.sourceUsed || '';
    if (r?.disabled) notify(r.message, true);
  } finally {
    iaLoading.value = false;
  }
}

async function openArchiveQualityPicker(item) {
  iaQualityModal.value = {
    loading: true,
    item,
    qualities: [],
    selectedIdx: 0,
    musicTranscodeTier: '' // '' = keep native file format, or QUALITY_TIERS id
  };
  try {
    const r = await api('/api/wave6/archive/qualities', {
      identifier: item.identifier,
      domain: item.domain || iaDomain.value
    });
    const list = r?.qualities || [];
    const recIdx = Math.max(0, list.findIndex(q => q.recommended));
    iaQualityModal.value = {
      loading: false,
      item,
      qualities: list,
      selectedIdx: recIdx,
      musicTranscodeTier: ''
    };
  } catch (e) {
    iaQualityModal.value.loading = false;
    notify(e?.message || 'Could not inspect quality tiers.', true);
  }
}

async function downloadSelectedArchiveQuality(qOpt) {
  if (!iaQualityModal.value || !qOpt?.downloadUrl) return;
  const item = iaQualityModal.value.item;
  const chosenAudioTier = (item.domain === 'music' && iaQualityModal.value.musicTranscodeTier)
    ? iaQualityModal.value.musicTranscodeTier
    : '';
  const r = await api('/api/wave6/download', {
    domain: item.domain || iaDomain.value,
    title: item.title,
    artist: item.creator || '',
    url: qOpt.downloadUrl,
    fileName: qOpt.fileName || '',
    quality: chosenAudioTier
  });
  notify(r?.message || `Queued ${item.title} (${qOpt.resolutionOrBitrate || qOpt.format})!`, !r?.ok);
  if (r?.ok) {
    ensureSavedLibraryOnDownloadStart(item.domain || iaDomain.value, {
      id: item.identifier || item.title,
      title: item.title,
      artist: item.creator || '',
      year: item.year || '',
      coverUrl: item.thumbUrl || '',
      source: 'Internet Archive'
    });
    iaQualityModal.value = null;
    switchTab('tab-downloads');
  }
}

async function searchIndieOrMods(append = false) {
  if (indieLoading.value) return;
  const nextOffset = append === true ? indieOffset.value + 36 : 0;
  indieLoading.value = true;
  try {
    const r = await api('/api/wave6/indie-mods/search', {
      provider: indieProvider.value,
      community: indieProvider.value === 'thunderstore' ? tsCommunity.value : indieQuery.value.trim(),
      query: indieQuery.value.trim(),
      limit: 36,
      offset: nextOffset
    });
    const inc = r?.items || [];
    indieItems.value = append === true ? dedupeBy(indieItems.value, inc, x => x.id) : inc;
    indieOffset.value = nextOffset;
    indieHasMore.value = !!r?.hasMore && inc.length > 0;
    indieSourceUsed.value = r?.sourceUsed || '';
    const map = { ...selectedVersionByPkg.value };
    for (const it of inc) {
      if (it.qualities?.length && map[it.id] === undefined) map[it.id] = 0;
    }
    selectedVersionByPkg.value = map;
    if (r?.disabled) notify(r.message, true);
  } finally {
    indieLoading.value = false;
  }
}

async function downloadModVersion(pkg) {
  const idx = selectedVersionByPkg.value[pkg.id] || 0;
  const ver = pkg.qualities?.[idx];
  if (!ver?.downloadUrl) {
    if (pkg.pageUrl) openExternalUrl(pkg.pageUrl);
    return;
  }
  const r = await api('/api/wave6/download', {
    domain: 'mod',
    title: `${pkg.title} v${ver.version}`,
    url: ver.downloadUrl,
    fileName: ver.fileName
  });
  notify(r?.message || `Downloading ${pkg.title} (${ver.label})!`, !r?.ok);
  if (r?.ok) switchTab('tab-downloads');
}

async function searchRadio(append = false) {
  if (radioLoading.value) return;
  const nextOffset = append === true ? radioOffset.value + 36 : 0;
  radioLoading.value = true;
  try {
    const r = await api('/api/wave6/radio/search', {
      query: radioQuery.value.trim(),
      tag: radioTag.value.trim(),
      country: radioCountry.value.trim(),
      qualityTier: radioQuality.value,
      limit: 36,
      offset: nextOffset
    });
    const inc = r?.items || [];
    radioItems.value = append === true ? dedupeBy(radioItems.value, inc, x => x.id) : inc;
    radioOffset.value = nextOffset;
    radioHasMore.value = !!r?.hasMore && inc.length > 0;
    radioSourceUsed.value = r?.sourceUsed || '';
    if (r?.disabled) notify(r.message, true);
  } finally {
    radioLoading.value = false;
  }
}

function playRadioStationInJukebox(stItem) {
  if (!stItem?.streamUrl) return;
  playUniversalTrack({
    id: `radio_${stItem.id}`,
    title: stItem.name,
    artist: `${stItem.qualityBadge}${stItem.country ? ' • ' + stItem.country : ''} Live Radio`,
    album: 'Global Live Radio',
    coverUrl: stItem.favicon || '',
    directStreamUrl: stItem.streamUrl,
    sourceUrl: stItem.streamUrl
  });
  notify(`Streaming live: ${stItem.name} (${stItem.qualityBadge})`);
}

async function searchOpenMusic(append = false) {
  if (openMusicLoading.value) return;
  const nextPage = append === true ? openMusicPage.value + 1 : 1;
  openMusicLoading.value = true;
  try {
    const r = await api('/api/wave6/open-music/search', {
      query: openMusicQuery.value.trim(),
      qualityTier: openMusicQuality.value,
      limit: 36,
      page: nextPage
    });
    const inc = r?.items || [];
    openMusicItems.value = append === true ? dedupeBy(openMusicItems.value, inc, x => x.identifier) : inc;
    openMusicPage.value = nextPage;
    openMusicHasMore.value = !!r?.hasMore && inc.length > 0;
  } finally {
    openMusicLoading.value = false;
  }
}

async function downloadOpenMusicDirect(tr) {
  if (tr.downloadUrl || tr.streamUrl) {
    const r = await api('/api/wave6/download', {
      domain: 'music',
      title: tr.title,
      artist: tr.creator || '',
      url: tr.downloadUrl || tr.streamUrl,
      quality: openMusicQuality.value
    });
    notify(r?.message || `Queued ${tr.title} (${openMusicQuality.value.toUpperCase()})!`, !r?.ok);
    if (r?.ok) pollDownloadsBadge().catch(() => {});
  } else if (tr.identifier) {
    await openArchiveQualityPicker(tr);
  }
}

watch(() => props.defaultTab, (v) => {
  if (v) tab.value = v;
});

function loadNextOpenMediaPage() {
  if (!infiniteScroll.value) return;
  if (tab.value === 'archive' && iaHasMore.value && !iaLoading.value) searchArchive(true);
  else if (tab.value === 'indie' && indieHasMore.value && !indieLoading.value) searchIndieOrMods(true);
  else if (tab.value === 'radio') {
    if (audioMode.value === 'radio' && radioHasMore.value && !radioLoading.value) searchRadio(true);
    else if (audioMode.value === 'open_music' && openMusicHasMore.value && !openMusicLoading.value) searchOpenMusic(true);
  }
}

function onOpenMediaScroll() {
  if (!infiniteScroll.value) return;
  const now = Date.now();
  if (now - lastScrollTs < 150) return;
  const el = rootAnchor.value?.closest('.main-content');
  if (!el) return;
  if ((el.scrollHeight - (el.scrollTop + el.clientHeight)) <= 1000) {
    lastScrollTs = now;
    loadNextOpenMediaPage();
  }
}

onMounted(async () => {
  await loadWave6Status();
  if (tab.value === 'archive') searchArchive(false);
  else if (tab.value === 'indie') searchIndieOrMods(false);
  else if (tab.value === 'radio') searchRadio(false);

  await nextTick();
  const rootEl = rootAnchor.value?.closest('.main-content') || null;
  if (rootEl) {
    boundMainEl = rootEl;
    rootEl.addEventListener('scroll', onOpenMediaScroll, { passive: true });
  }
  if (typeof IntersectionObserver !== 'undefined') {
    scrollObs = new IntersectionObserver(
      entries => { if (entries.some(e => e.isIntersecting)) loadNextOpenMediaPage(); },
      { root: rootEl, rootMargin: '1000px 0px', threshold: 0.01 }
    );
    if (scrollSentinel.value) scrollObs.observe(scrollSentinel.value);
  }
});

onUnmounted(() => {
  if (scrollObs) scrollObs.disconnect();
  if (boundMainEl) boundMainEl.removeEventListener('scroll', onOpenMediaScroll);
});

watch(tab, (t) => {
  if (t === 'archive' && !iaItems.value.length) searchArchive(false);
  else if (t === 'indie' && !indieItems.value.length) searchIndieOrMods(false);
  else if (t === 'radio' && !radioItems.value.length) searchRadio(false);
});
</script>

<template>
  <div class="card accent-teal">
    <div ref="rootAnchor"></div>
    <div class="card-title" style="flex-wrap:wrap;gap:8px;">
      <div>
        <span>Open Media, Lossless FLAC Radio &amp; DRM-Free Indie Hub (Quality-Selectable)</span>
        <span class="badge badge-emerald" style="margin-left:8px;">100% Legal &amp; Zero-Key Ready</span>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-gold" :class="tab === 'archive' ? 'tab-active' : 'tab-idle'" @click="tab = 'archive'">
          <BreezeIcon name="film" :size="12" /> 1. Internet Archive (Movies / Games / FLAC)
        </button>
        <button class="btn btn-sm btn-emerald" :class="tab === 'indie' ? 'tab-active' : 'tab-idle'" @click="tab = 'indie'">
          <BreezeIcon name="gamepad" :size="12" /> 2. itch.io Indie &amp; Co-Op Mods
        </button>
        <button class="btn btn-sm btn-purple" :class="tab === 'radio' ? 'tab-active' : 'tab-idle'" @click="tab = 'radio'">
          <BreezeIcon name="music" :size="12" /> 3. Live FLAC Radio &amp; Open Audio
        </button>
        <button class="btn btn-sm btn-cyan" :class="tab === 'settings' ? 'tab-active' : 'tab-idle'" @click="tab = 'settings'">
          <BreezeIcon name="sliders" :size="12" /> 4. Provider Toggles &amp; Quality Defaults
        </button>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- TAB 1: INTERNET ARCHIVE (QUALITY-SELECTABLE FILMS, GAMES & FLAC)    -->
    <!-- =================================================================== -->
    <div v-if="tab === 'archive'">
      <div class="card-sub">
        Browse public-domain classic films, freeware/classic DOS &amp; PC games, and 24-bit/16-bit lossless FLAC live concerts &amp; classical recordings — click <strong>Choose Quality &amp; Download</strong> on any title to pick the exact resolution, format, or bitrate before downloading.
      </div>
      <div class="toolbar" style="margin-top:8px;">
        <select class="select" v-model="iaDomain" @change="iaQuery = ''; searchArchive()">
          <option value="film">Public-Domain Movies &amp; Classics</option>
          <option value="game">Classic &amp; Freeware PC/DOS Games</option>
          <option value="music">Lossless FLAC Concerts &amp; Classical</option>
        </select>
        <input
          class="input"
          v-model="iaQuery"
          :placeholder="`Search Internet Archive ${iaDomain === 'film' ? 'classic films' : (iaDomain === 'game' ? 'freeware & classic games' : 'FLAC albums & concerts')}...`"
          @keydown.enter="searchArchive(false)"
        />
        <select class="select" v-model="iaSort" @change="searchArchive(false)" title="Sort Internet Archive catalog">
          <option value="downloads_desc">Sort: Most Popular (Downloads ↓)</option>
          <option value="year_asc">Sort: Oldest First (Year ↑)</option>
          <option value="year_desc">Sort: Release Year (Newest ↓)</option>
          <option value="rating_desc">Sort: Highest Rated</option>
          <option value="title_asc">Sort: Title (A–Z)</option>
          <option value="added_desc">Sort: Recently Added</option>
        </select>
        <button class="btn btn-gold" :disabled="iaLoading" @click="searchArchive(false)">
          <BreezeIcon name="search" :size="13" /> {{ iaLoading ? 'Searching…' : 'Search Archive' }}
        </button>
        <button
          class="btn btn-amber"
          :class="archiveFilterCount > 0 ? 'tab-active' : 'tab-idle'"
          :disabled="archiveFilterCount === 0"
          title="Clear Internet Archive search &amp; domain filters"
          @click="clearArchiveFilters"
        >
          <BreezeIcon name="x" :size="12" /> Clear All Filters{{ archiveFilterCount > 0 ? ` (${archiveFilterCount})` : '' }}
        </button>
        <span v-if="iaSourceUsed" class="badge badge-cyan">{{ iaSourceUsed }}</span>
      </div>

      <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;">
        <button
          v-for="ch in (IA_CHIPS[iaDomain] || [])"
          :key="ch"
          class="chip"
          :class="{ active: iaQuery === ch }"
          @click="iaQuery = ch; searchArchive()"
        >
          {{ ch }}
        </button>
        <button v-if="iaQuery" class="chip amber" @click="iaQuery = ''; searchArchive()">Clear</button>
      </div>

      <div v-if="iaLoading && !iaItems.length" style="padding:14px;color:var(--text-gold);">Querying Internet Archive catalog…</div>
      <div v-else-if="iaItems.length" class="poster-grid" style="grid-template-columns:repeat(auto-fill,minmax(215px,1fr));">
        <div v-for="it in iaItems" :key="it.identifier" class="poster-card">
          <div class="poster-wrap" style="aspect-ratio:16/10;cursor:pointer;" @click="openArchiveQualityPicker(it)">
            <img :src="it.coverUrl" class="poster-img" loading="lazy" :alt="it.title" @error="$event.target.style.display='none'" />
            <div class="poster-overlay-top">
              <span v-if="it.hasLosslessFlac" class="badge badge-emerald">FLAC Lossless</span>
              <span v-else-if="it.hasHdVideo" class="badge badge-gold">HD / Multi-Quality</span>
              <span v-if="it.year" class="badge badge-indigo">{{ it.year }}</span>
            </div>
            <div class="poster-gradient-bottom">
              <span class="badge badge-cyan">{{ it.totalSizeLabel }}</span>
              <span v-if="it.downloads" class="badge badge-purple">{{ Number(it.downloads).toLocaleString() }} DLs</span>
            </div>
          </div>
          <div class="poster-body">
            <div>
              <div class="poster-title" :title="it.title">{{ it.title }}</div>
              <div class="poster-sub">{{ it.creator || 'Public Archive' }}</div>
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-emerald" style="flex:1;" @click="openArchiveQualityPicker(it)">
                <BreezeIcon name="download" :size="11" /> Choose Quality
              </button>
              <button class="btn btn-sm btn-cyan" title="Open on archive.org" @click="openExternalUrl(it.detailsUrl)">
                <BreezeIcon name="globe" :size="11" />
              </button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- TAB 2: ITCH.IO FREE DRM-FREE INDIE + THUNDERSTORE CO-OP MODS        -->
    <!-- =================================================================== -->
    <div v-else-if="tab === 'indie'">
      <div class="card-sub">
        Discover free DRM-free Windows indie games on <strong>itch.io</strong> (plus your owned builds if you add your personal itch.io API key), <strong>Thunderstore</strong> Co-Op modpacks with per-version selection, and <strong>ModDB</strong> total conversions.
      </div>
      <div class="toolbar" style="margin-top:8px;">
        <select class="select" v-model="indieProvider" @change="searchIndieOrMods">
          <option value="itch_free">itch.io — Free DRM-Free Windows Games</option>
          <option value="thunderstore">Thunderstore — Co-Op &amp; BepInEx Modpacks</option>
          <option value="moddb">ModDB — Total Conversions &amp; Releases</option>
        </select>
        <select v-if="indieProvider === 'thunderstore'" class="select" v-model="tsCommunity" @change="searchIndieOrMods">
          <option v-for="c in (st?.communities || [])" :key="c.slug" :value="c.slug">{{ c.label }}</option>
        </select>
        <input
          class="input"
          v-model="indieQuery"
          :placeholder="indieProvider === 'itch_free' ? 'Filter or enter itch.io tag (co-op, roguelike, puzzle, horror)...' : 'Filter mods by title, author, or feature...'"
          @keydown.enter="searchIndieOrMods"
        />
        <button class="btn btn-emerald" :disabled="indieLoading" @click="searchIndieOrMods(false)">
          <BreezeIcon name="search" :size="13" /> {{ indieLoading ? 'Loading…' : 'Browse' }}
        </button>
        <button
          class="btn btn-amber"
          :class="indieFilterCount > 0 ? 'tab-active' : 'tab-idle'"
          :disabled="indieFilterCount === 0"
          title="Clear Indie &amp; Mod search filters"
          @click="clearIndieFilters"
        >
          <BreezeIcon name="x" :size="12" /> Clear All Filters{{ indieFilterCount > 0 ? ` (${indieFilterCount})` : '' }}
        </button>
      </div>

      <div v-if="indieItems.length" style="display:grid;grid-template-columns:repeat(auto-fill,minmax(275px,1fr));gap:10px;margin-top:10px;">
        <div v-for="pkg in indieItems" :key="pkg.id" class="sub-card">
          <div style="display:flex;gap:10px;align-items:flex-start;">
            <img v-if="pkg.coverUrl" :src="pkg.coverUrl" style="width:58px;height:58px;border-radius:8px;object-fit:cover;flex-shrink:0;" />
            <div style="min-width:0;flex:1;">
              <div style="display:flex;justify-content:space-between;gap:6px;align-items:center;">
                <strong style="font-size:13px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="pkg.title">{{ pkg.title }}</strong>
                <span class="badge" :class="pkg.isOwnedAccountItem ? 'badge-gold' : 'badge-emerald'">{{ pkg.provider }}</span>
              </div>
              <div style="font-size:11px;color:var(--text-dim);margin:2px 0 4px;">by {{ pkg.author }}</div>
              <div style="font-size:11.5px;color:var(--text-muted);line-height:1.4;">{{ pkg.summary }}</div>
            </div>
          </div>

          <!-- Version / Edition Quality Selector for Thunderstore Packages -->
          <div v-if="pkg.qualities?.length" style="margin-top:8px;display:flex;gap:6px;align-items:center;">
            <select class="select" style="flex:1;font-size:11.5px;padding:4px 6px;" v-model="selectedVersionByPkg[pkg.id]">
              <option v-for="(vq, vi) in pkg.qualities" :key="vi" :value="vi">{{ vq.label }}</option>
            </select>
            <button class="btn btn-sm btn-emerald" @click="downloadModVersion(pkg)">
              <BreezeIcon name="download" :size="11" /> Download
            </button>
            <button v-if="pkg.pageUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(pkg.pageUrl)" title="Open mod page">
              <BreezeIcon name="globe" :size="11" />
            </button>
          </div>
          <div v-else class="btn-row" style="margin-top:8px;">
            <button class="btn btn-sm btn-emerald" style="flex:1;" @click="openExternalUrl(pkg.pageUrl)">
              <BreezeIcon name="globe" :size="11" /> Open Official DRM-Free Page
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- TAB 3: GLOBAL LOSSLESS FLAC RADIO & JAMENDO / OPEN LOSSLESS MUSIC   -->
    <!-- =================================================================== -->
    <div v-else-if="tab === 'radio'">
      <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;">
        <button class="btn btn-sm btn-purple" :class="audioMode === 'radio' ? 'tab-active' : 'tab-idle'" @click="audioMode = 'radio'; if (!radioItems.length) searchRadio()">
          40,000+ Live Radio Stations (FLAC / 320k / HD)
        </button>
        <button class="btn btn-sm btn-emerald" :class="audioMode === 'open_music' ? 'tab-active' : 'tab-idle'" @click="audioMode = 'open_music'; if (!openMusicItems.length) searchOpenMusic()">
          Open Lossless FLAC &amp; Jamendo CC Downloads
        </button>
      </div>

      <template v-if="audioMode === 'radio'">
        <div class="toolbar">
          <select class="select" v-model="radioQuality" @change="searchRadio" title="Filter radio streams by audio quality">
            <option value="flac_lossless">★ Lossless FLAC Streams Only (~900–1411 kbps)</option>
            <option value="hd_320">Ultra HD (256–320+ kbps)</option>
            <option value="hd_192_plus">High Quality (192+ kbps)</option>
            <option value="compact_low_data">Low-Data / Mobile (≤128 kbps)</option>
            <option value="any">All Bitrates &amp; Codecs</option>
          </select>
          <input class="input" v-model="radioQuery" placeholder="Station name (Radio Paradise, SomaFM, FIP, TRT, Jazz)..." @keydown.enter="searchRadio" />
          <input class="input" style="max-width:130px;" v-model="radioTag" placeholder="Genre tag (jazz, flac)" @keydown.enter="searchRadio" />
          <input class="input" style="max-width:86px;" v-model="radioCountry" placeholder="ISO (TR/DE)" @keydown.enter="searchRadio" />
          <button class="btn btn-purple" :disabled="radioLoading" @click="searchRadio(false)">
            <BreezeIcon name="search" :size="13" /> {{ radioLoading ? 'Tuning…' : 'Find Stations' }}
          </button>
          <button
            class="btn btn-amber"
            :class="radioFilterCount > 0 ? 'tab-active' : 'tab-idle'"
            :disabled="radioFilterCount === 0"
            title="Clear live radio station, genre, country &amp; bitrate filters"
            @click="clearRadioFilters"
          >
            <BreezeIcon name="x" :size="12" /> Clear All Filters{{ radioFilterCount > 0 ? ` (${radioFilterCount})` : '' }}
          </button>
        </div>

        <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;">
          <button
            v-for="rc in RADIO_CHIPS"
            :key="rc.label"
            class="chip"
            @click="radioQuality = rc.tier; radioTag = rc.tag; radioQuery = rc.q; radioCountry = rc.country || ''; searchRadio()"
          >
            {{ rc.label }}
          </button>
        </div>

        <div v-if="radioItems.length" style="display:grid;grid-template-columns:repeat(auto-fill,minmax(265px,1fr));gap:8px;">
          <div v-for="rs in radioItems" :key="rs.id" class="sub-card" style="display:flex;justify-content:space-between;align-items:center;gap:8px;">
            <div style="min-width:0;flex:1;">
              <div style="font-weight:700;font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="rs.name">{{ rs.name }}</div>
              <div style="display:flex;gap:5px;flex-wrap:wrap;margin-top:3px;">
                <span class="badge" :class="rs.isLossless ? 'badge-emerald' : 'badge-purple'">{{ rs.qualityBadge }}</span>
                <span v-if="rs.country" class="badge badge-cyan">{{ rs.country }}</span>
              </div>
            </div>
            <div class="btn-row" style="flex-shrink:0;">
              <button class="btn btn-sm btn-emerald" @click="playRadioStationInJukebox(rs)" title="Stream immediately in UCC Jukebox">
                <BreezeIcon name="play" :size="11" /> Live
              </button>
              <button v-if="rs.homepage" class="btn btn-sm btn-cyan" @click="openExternalUrl(rs.homepage)" title="Station website">
                <BreezeIcon name="globe" :size="11" />
              </button>
            </div>
          </div>
        </div>
      </template>

      <template v-else>
        <div class="toolbar">
          <select class="select" v-model="openMusicQuality" title="Choose exact download audio format & bitrate" @change="searchOpenMusic(false)">
            <option v-for="qt in QUALITY_TIERS" :key="qt.id" :value="qt.id">{{ qt.label }} (~{{ qt.avgSongMb }} MB/song)</option>
          </select>
          <input class="input" v-model="openMusicQuery" placeholder="Search lossless classical, live concerts, jazz, ambient, folk..." @keydown.enter="searchOpenMusic" />
          <button class="btn btn-emerald" :disabled="openMusicLoading" @click="searchOpenMusic(false)">
            <BreezeIcon name="search" :size="13" /> {{ openMusicLoading ? 'Searching…' : 'Search Lossless Audio' }}
          </button>
          <button
            class="btn btn-amber"
            :class="openMusicFilterCount > 0 ? 'tab-active' : 'tab-idle'"
            :disabled="openMusicFilterCount === 0"
            title="Clear open lossless audio search &amp; format filters"
            @click="clearOpenMusicFilters"
          >
            <BreezeIcon name="x" :size="12" /> Clear All Filters{{ openMusicFilterCount > 0 ? ` (${openMusicFilterCount})` : '' }}
          </button>
        </div>

        <div v-if="openMusicItems.length" style="display:grid;grid-template-columns:repeat(auto-fill,minmax(275px,1fr));gap:9px;margin-top:8px;">
          <div v-for="tr in openMusicItems" :key="tr.identifier" class="sub-card" style="display:flex;justify-content:space-between;align-items:center;gap:8px;">
            <div style="min-width:0;flex:1;">
              <div style="font-weight:700;font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="tr.title">{{ tr.title }}</div>
              <div style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ tr.creator || 'Open Lossless Artist' }}</div>
            </div>
            <div class="btn-row" style="flex-shrink:0;">
              <button v-if="tr.streamUrl" class="btn btn-sm btn-purple" @click="playUniversalTrack({ id: tr.identifier, title: tr.title, artist: tr.creator, directStreamUrl: tr.streamUrl, sourceUrl: tr.streamUrl })">
                <BreezeIcon name="play" :size="11" />
              </button>
              <button class="btn btn-sm btn-emerald" @click="downloadOpenMusicDirect(tr)">
                <BreezeIcon name="download" :size="11" /> {{ tr.identifier?.startsWith('jamendo_') ? openMusicQuality.toUpperCase() : 'Qualities' }}
              </button>
            </div>
          </div>
        </div>
      </template>
    </div>

    <!-- =================================================================== -->
    <!-- TAB 4: PROVIDER TOGGLES, PERSONAL KEYS & DEFAULT QUALITY PREFS      -->
    <!-- =================================================================== -->
    <div v-else-if="tab === 'settings' && cfgForm">
      <div class="grid-2" style="gap:12px;">
        <div class="sub-card">
          <strong style="font-size:13px;">Individual Provider Toggles &amp; Personal Account Keys</strong>
          <div style="display:flex;flex-direction:column;gap:7px;margin-top:8px;font-size:12px;">
            <label><input type="checkbox" v-model="cfgForm.internetArchiveEnabled" /> Enable Internet Archive (Public-Domain Movies, Classic Games &amp; FLAC)</label>
            <label><input type="checkbox" v-model="cfgForm.itchIoEnabled" /> Enable itch.io DRM-Free Windows Indie Feed</label>
            <label><input type="checkbox" v-model="cfgForm.thunderstoreEnabled" /> Enable Thunderstore Co-Op &amp; BepInEx Modpacks</label>
            <label><input type="checkbox" v-model="cfgForm.modDbEnabled" /> Enable ModDB Total-Conversion Feed</label>
            <label><input type="checkbox" v-model="cfgForm.radioBrowserEnabled" /> Enable Global Live Radio (4-Mirror Auto-Failover + Offline Audiophile Presets)</label>
            <label><input type="checkbox" v-model="cfgForm.jamendoEnabled" /> Enable Jamendo CC Music (Auto-Falls Back to Archive Lossless Without Key)</label>
          </div>
          <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;margin-top:10px;">
            <label class="field-lbl">
              <span>Optional Personal itch.io API Key ({{ cfgForm.hasItchIoApiKey ? cfgForm.itchIoApiKeyMask : 'Not set — free feed active' }})</span>
              <input class="input" type="password" v-model="itchKeyInput" placeholder="Paste itch.io key to unlock owned builds" />
            </label>
            <label class="field-lbl">
              <span>Optional Personal Jamendo Client ID ({{ cfgForm.hasJamendoClientId ? cfgForm.jamendoClientIdMask : 'Not set — Archive FLAC active' }})</span>
              <input class="input" type="password" v-model="jamendoKeyInput" placeholder="Optional Jamendo v3 Client ID" />
            </label>
          </div>
        </div>

        <div class="sub-card">
          <strong style="font-size:13px;">Default Preferred Download Qualities (Always Overridable Per Item)</strong>
          <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;margin-top:8px;">
            <label class="field-lbl">
              <span>Default Movie / Video Quality</span>
              <select class="select" v-model="cfgForm.defaultVideoQuality">
                <option value="master_4k_remux">Original Master / 4K / MKV Remux</option>
                <option value="1080p_balanced">1080p Full HD (Balanced)</option>
                <option value="720p_compact">720p H.264 (Fast &amp; Compact)</option>
                <option value="smallest_sd">Smallest SD / Low-Storage</option>
              </select>
            </label>
            <label class="field-lbl">
              <span>Default Music Download Format</span>
              <select class="select" v-model="cfgForm.defaultAudioQuality">
                <option v-for="qt in QUALITY_TIERS" :key="qt.id" :value="qt.id">{{ qt.label }}</option>
              </select>
            </label>
            <label class="field-lbl">
              <span>Default Live Radio Stream Quality</span>
              <select class="select" v-model="cfgForm.defaultRadioQuality">
                <option value="flac_lossless">Lossless FLAC Only</option>
                <option value="hd_320">Ultra HD (256–320+ kbps)</option>
                <option value="hd_192_plus">High Quality (192+ kbps)</option>
                <option value="compact_low_data">Low-Data (≤128 kbps)</option>
                <option value="any">Any Bitrate</option>
              </select>
            </label>
            <label class="field-lbl">
              <span>Default Game Package Edition</span>
              <select class="select" v-model="cfgForm.defaultGameEdition">
                <option value="full">Full Disc / Complete Edition</option>
                <option value="compact">Compact / Portable ZIP</option>
              </select>
            </label>
          </div>
          <div class="btn-row" style="margin-top:12px;">
            <button class="btn btn-sm btn-emerald" :disabled="savingCfg" @click="saveWave6Config">Save Open Media Preferences</button>
            <button class="btn btn-sm btn-amber" :disabled="savingCfg" @click="resetWave6Config">Reset Defaults</button>
          </div>
        </div>
      </div>
    </div>

    <div v-if="tab !== 'settings'" style="margin-top:12px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
      <span style="font-size:12px;color:var(--text-muted);">
        <template v-if="tab === 'archive'">Loaded <strong>{{ iaItems.length }}</strong><template v-if="iaTotalCount"> of {{ iaTotalCount.toLocaleString() }}</template> archive items</template>
        <template v-else-if="tab === 'indie'">Loaded <strong>{{ indieItems.length }}</strong> packages</template>
        <template v-else-if="audioMode === 'radio'">Loaded <strong>{{ radioItems.length }}</strong> live stations</template>
        <template v-else>Loaded <strong>{{ openMusicItems.length }}</strong> lossless releases</template>
      </span>
      <div class="btn-row">
        <button class="chip teal" :class="{ active: infiniteScroll }" @click="infiniteScroll = !infiniteScroll">
          {{ infiniteScroll ? '∞ Auto-Scroll: ON' : '∞ Auto-Scroll: OFF' }}
        </button>
        <button
          v-if="(tab === 'archive' && iaHasMore) || (tab === 'indie' && indieHasMore) || (tab === 'radio' && ((audioMode === 'radio' && radioHasMore) || (audioMode === 'open_music' && openMusicHasMore)))"
          class="btn btn-sm btn-cyan"
          :disabled="iaLoading || indieLoading || radioLoading || openMusicLoading"
          @click="loadNextOpenMediaPage"
        >
          {{ (iaLoading || indieLoading || radioLoading || openMusicLoading) ? 'Loading More…' : 'Load More' }}
        </button>
      </div>
    </div>
    <div ref="scrollSentinel" style="width:100%;height:4px;pointer-events:none;"></div>

    <!-- =================================================================== -->
    <!-- PER-ITEM QUALITY SELECTOR MODAL (INTERNET ARCHIVE)                  -->
    <!-- =================================================================== -->
    <div v-if="iaQualityModal" class="modal-backdrop" @click.self="iaQualityModal = null" style="z-index:1300;">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
          <h3 style="font-size:16px;font-weight:800;">
            Choose Download Quality — {{ iaQualityModal.item.title }}
          </h3>
          <button class="btn btn-sm btn-rose" @click="iaQualityModal = null"><BreezeIcon name="x" :size="13" /></button>
        </div>

        <div v-if="(iaQualityModal.item.domain || iaDomain) === 'music'" class="sub-card" style="margin-bottom:10px;display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
          <span style="font-size:12px;"><strong>Optional Format Conversion:</strong> Keep original archive master file or auto-convert via FFmpeg to your exact preferred tier:</span>
          <select class="select" style="max-width:250px;" v-model="iaQualityModal.musicTranscodeTier">
            <option value="">Keep Original Master File As-Is</option>
            <option v-for="qt in QUALITY_TIERS" :key="qt.id" :value="qt.id">Auto-Convert → {{ qt.label }}</option>
          </select>
        </div>

        <div v-if="iaQualityModal.loading" style="padding:16px;color:var(--text-cyan);">Inspecting all available resolutions, codecs, bitrates &amp; file sizes…</div>
        <div v-else-if="iaQualityModal.qualities.length" style="max-height:52vh;overflow-y:auto;display:flex;flex-direction:column;gap:7px;">
          <div
            v-for="(qOpt, qi) in iaQualityModal.qualities"
            :key="qi"
            class="sub-card"
            style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;"
          >
            <div style="min-width:0;flex:1;">
              <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                <span v-if="qOpt.recommended" class="badge badge-emerald">★ Matches Your Preferred Quality</span>
                <span class="badge" :class="qOpt.isLossless ? 'badge-gold' : 'badge-cyan'">{{ qOpt.format }}</span>
                <strong style="font-size:12.5px;">{{ qOpt.resolutionOrBitrate }}</strong>
                <span class="badge badge-indigo">{{ qOpt.sizeLabel }}</span>
              </div>
              <div style="font-size:11px;color:var(--text-muted);margin-top:3px;word-break:break-all;">{{ qOpt.fileName }}</div>
            </div>
            <div class="btn-row" style="flex-shrink:0;">
              <button
                v-if="(iaQualityModal.item.domain || iaDomain) === 'music' && !qOpt.isTorrent && !qOpt.fileName.toLowerCase().endsWith('.zip')"
                class="btn btn-sm btn-purple"
                @click="playUniversalTrack({ id: qOpt.fileName, title: qOpt.fileName, artist: iaQualityModal.item.creator || iaQualityModal.item.title, directStreamUrl: qOpt.downloadUrl, sourceUrl: qOpt.downloadUrl })"
              >
                <BreezeIcon name="play" :size="11" /> Preview
              </button>
              <button class="btn btn-sm btn-emerald" @click="downloadSelectedArchiveQuality(qOpt)">
                <BreezeIcon name="download" :size="11" /> Download ({{ qOpt.sizeLabel }})
              </button>
            </div>
          </div>
        </div>
        <div v-else style="padding:12px;color:var(--text-muted);font-size:12.5px;">
          No direct media files listed in metadata — open <a href="#" @click.prevent="openExternalUrl(iaQualityModal.item.detailsUrl)">archive.org page</a>.
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.sub-card {
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
  border-radius: 10px;
  padding: 10px 12px;
}
</style>
