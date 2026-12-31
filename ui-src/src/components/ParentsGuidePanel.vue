<script setup>
import { ref, computed } from 'vue';
import BreezeIcon from './BreezeIcon.vue';
import { api, notify } from '../stores/appStore';

const props = defineProps({
  domain: { type: String, required: true }, // film | tv
  itemId: { type: String, default: '' },
  imdbId: { type: String, default: '' },
  tvMazeId: { type: Number, default: 0 },
  certificate: { type: String, default: '' },
  fsk: { type: String, default: '' },
  bbfc: { type: String, default: '' },
  ratingReason: { type: String, default: '' },
  parentsGuide: { type: Object, default: () => ({}) },
  countries: { type: Array, default: () => [] },
  languages: { type: Array, default: () => [] },
  studios: { type: Array, default: () => [] },
  network: { type: String, default: '' },
  keywords: { type: Array, default: () => [] }
});

const emit = defineEmits(['updated']);

const refreshing = ref(false);
const openCat = ref('');
const notesLoading = ref(false);
const fetchedNotes = ref({});

async function toggleCategoryNotes(key) {
  if (openCat.value === key) {
    openCat.value = '';
    return;
  }
  openCat.value = key;
  const inline = props.parentsGuide?.[key]?.nonSpoilerNotes;
  if (Array.isArray(inline) && inline.length) return;
  if (fetchedNotes.value[key] || !props.imdbId) return;
  notesLoading.value = true;
  try {
    const r = await api(`/api/metadata/parents-guide-notes?imdbId=${encodeURIComponent(props.imdbId)}`);
    if (r?.ok && r.notes) fetchedNotes.value = r.notes;
    else if (r?.message) notify(r.message, true);
  } finally {
    notesLoading.value = false;
  }
}

function getNotesFor(key) {
  const inline = props.parentsGuide?.[key]?.nonSpoilerNotes;
  if (Array.isArray(inline) && inline.length) return inline;
  return fetchedNotes.value?.[key] || [];
}

const CATS = [
  { key: 'nudity', label: 'Sex & Nudity' },
  { key: 'violence', label: 'Violence & Gore' },
  { key: 'profanity', label: 'Profanity' },
  { key: 'alcohol', label: 'Alcohol / Drugs' },
  { key: 'frightening', label: 'Frightening & Intense' }
];

const hasPg = computed(() => props.parentsGuide && Object.keys(props.parentsGuide).length > 0);

function catData(key) {
  const e = props.parentsGuide?.[key] || props.parentsGuide?.[key.toUpperCase()] || null;
  if (!e || typeof e !== 'object') return { severity: 'Unknown', items: 0, votes: { none: 0, mild: 0, moderate: 0, severe: 0 }, totalVotes: 0 };
  const v = e.votes || {};
  const none = Number(v.none || 0);
  const mild = Number(v.mild || 0);
  const moderate = Number(v.moderate || 0);
  const severe = Number(v.severe || 0);
  return {
    severity: String(e.severity || 'Unknown'),
    items: Number(e.items || 0),
    votes: { none, mild, moderate, severe },
    totalVotes: none + mild + moderate + severe
  };
}

function pct(val, total) {
  if (!total) return 0;
  return Math.max(0, Math.round((val * 1000) / total) / 10);
}

function sevBadgeClass(sev) {
  const s = String(sev || '').toLowerCase();
  if (s === 'none' || s === 'mild') return 'badge-emerald';
  if (s === 'moderate') return 'badge-amber';
  if (s === 'severe') return 'badge-rose';
  return '';
}

function voteTooltip(d) {
  if (!d.totalVotes) return `${d.severity} • ${d.items} guide notes (no vote breakdown yet)`;
  return `Votes (${d.totalVotes.toLocaleString()}): None ${d.votes.none.toLocaleString()} • Mild ${d.votes.mild.toLocaleString()} • Moderate ${d.votes.moderate.toLocaleString()} • Severe ${d.votes.severe.toLocaleString()} • ${d.items} notes`;
}

async function refreshAdvisories() {
  if (!props.imdbId && !props.tvMazeId) {
    notify('No IMDb or TVMaze ID available for this title.', true);
    return;
  }
  refreshing.value = true;
  try {
    const r = await api('/api/metadata/enrich/single', {
      domain: props.domain,
      id: props.itemId,
      imdbId: props.imdbId,
      tvMazeId: props.tvMazeId || 0
    });
    if (r?.ok && r.data) {
      notify('Refreshed IMDb age ratings, Parents Guide & keywords!');
      emit('updated', r.data);
    } else {
      notify(r?.message || 'Could not fetch advisories for this title.', true);
    }
  } finally {
    refreshing.value = false;
  }
}
</script>

<template>
  <div class="pg-shell">
    <div class="pg-head">
      <div class="pg-certs">
        <strong class="pg-title">Ratings &amp; Parents Guide</strong>
        <span v-if="certificate" class="badge badge-amber" :title="ratingReason || 'US Certification'">US: {{ certificate }}</span>
        <span v-if="fsk" class="badge badge-copper" title="German FSK Age Rating">FSK {{ fsk }}</span>
        <span v-if="bbfc" class="badge badge-sky" title="UK BBFC Age Rating">BBFC {{ bbfc }}</span>
        <span v-if="!certificate && !fsk && !bbfc" class="badge badge-amber">Unrated / Not Enriched</span>
      </div>
      <button
        v-if="imdbId || tvMazeId"
        class="btn btn-sm btn-emerald"
        :disabled="refreshing"
        @click="refreshAdvisories"
        title="Fetch latest IMDb certificates, Parents Guide votes, keywords, origin & languages"
      >
        <BreezeIcon name="refresh" :size="11" />
        <span>{{ refreshing ? 'Refreshing...' : (hasPg ? 'Refresh Advisories' : 'Load Parents Guide') }}</span>
      </button>
    </div>

    <div v-if="ratingReason" class="pg-reason">{{ ratingReason }}</div>

    <div v-if="hasPg" class="pg-grid">
      <button
        v-for="cat in CATS"
        :key="cat.key"
        type="button"
        class="pg-card"
        :class="{ 'is-open': openCat === cat.key }"
        :title="voteTooltip(catData(cat.key)) + ' — click for non-spoiler notes'"
        @click="toggleCategoryNotes(cat.key)"
      >
        <div class="pg-cat-label">{{ cat.label }}</div>
        <div class="pg-cat-row">
          <span class="badge" :class="sevBadgeClass(catData(cat.key).severity)" style="font-size:10px;">
            {{ catData(cat.key).severity }}
          </span>
          <span class="pg-notes">{{ catData(cat.key).items }} notes</span>
        </div>
        <div v-if="catData(cat.key).totalVotes > 0" class="pg-bar" aria-label="Severity vote confidence">
          <span class="pg-seg is-none" :style="{ width: pct(catData(cat.key).votes.none, catData(cat.key).totalVotes) + '%' }"></span>
          <span class="pg-seg is-mild" :style="{ width: pct(catData(cat.key).votes.mild, catData(cat.key).totalVotes) + '%' }"></span>
          <span class="pg-seg is-mod" :style="{ width: pct(catData(cat.key).votes.moderate, catData(cat.key).totalVotes) + '%' }"></span>
          <span class="pg-seg is-sev" :style="{ width: pct(catData(cat.key).votes.severe, catData(cat.key).totalVotes) + '%' }"></span>
        </div>
        <div v-if="catData(cat.key).totalVotes > 0" class="pg-votes-tiny">
          <span>N {{ catData(cat.key).votes.none }}</span>
          <span>M {{ catData(cat.key).votes.mild }}</span>
          <span>Md {{ catData(cat.key).votes.moderate }}</span>
          <span>S {{ catData(cat.key).votes.severe }}</span>
        </div>
      </button>
    </div>

    <div v-if="openCat" class="pg-notes-box">
      <div class="pg-notes-head">
        <strong>{{ (CATS.find(c => c.key === openCat) || {}).label }} — Non-Spoiler Notes</strong>
        <button class="btn btn-sm btn-rose" style="padding:1px 6px;font-size:10px;" @click="openCat = ''">Close</button>
      </div>
      <div v-if="notesLoading" style="font-size:11.5px;color:var(--text-dim);">Loading non-spoiler notes from IMDb...</div>
      <ul v-else-if="getNotesFor(openCat).length" class="pg-notes-list">
        <li v-for="(n, idx) in getNotesFor(openCat)" :key="idx">{{ n }}</li>
      </ul>
      <div v-else style="font-size:11.5px;color:var(--text-dim);">No non-spoiler descriptions published for this category.</div>
    </div>

    <div v-if="(countries || []).length || (languages || []).length || (studios || []).length || network" class="pg-meta">
      <span v-if="(countries || []).length"><strong>Origin:</strong> {{ countries.join(', ') }}</span>
      <span v-if="(languages || []).length"><strong>Languages:</strong> {{ languages.slice(0, 5).join(', ') }}</span>
      <span v-if="network"><strong>Network:</strong> {{ network }}</span>
      <span v-if="(studios || []).length"><strong>Studios:</strong> {{ studios.slice(0, 3).join(', ') }}</span>
    </div>

    <div v-if="(keywords || []).length" class="pg-kws">
      <span v-for="kw in keywords.slice(0, 14)" :key="kw" class="badge badge-cyan" style="font-size:10px;">{{ kw }}</span>
    </div>
  </div>
</template>

<style scoped>
.pg-shell {
  background: var(--surface-row);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 9px 11px;
  margin-bottom: 10px;
  display: flex;
  flex-direction: column;
  gap: 7px;
}
.pg-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  flex-wrap: wrap;
  gap: 6px;
}
.pg-certs { display: flex; align-items: center; flex-wrap: wrap; gap: 5px; }
.pg-title { font-size: 11.5px; text-transform: uppercase; letter-spacing: 0.04em; color: var(--text-amber); margin-right: 3px; }
.pg-reason { font-size: 11.5px; color: var(--text-muted); font-style: italic; }
.pg-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(145px, 1fr));
  gap: 6px;
}
.pg-card {
  background: var(--bg-card);
  border: 1px solid var(--border);
  border-radius: var(--radius-sm);
  padding: 6px 8px;
  display: flex;
  flex-direction: column;
  gap: 4px;
  text-align: left;
  cursor: pointer;
  width: 100%;
  transition: border-color 0.12s;
}
.pg-card:hover, .pg-card.is-open { border-color: var(--amber); }
.pg-notes-box {
  background: var(--bg-card);
  border: 1px solid var(--border-glow);
  border-radius: var(--radius-sm);
  padding: 8px 10px;
}
.pg-notes-head { display: flex; justify-content: space-between; align-items: center; margin-bottom: 5px; font-size: 11.5px; color: var(--text-amber); }
.pg-notes-list { margin: 0; padding-left: 16px; display: flex; flex-direction: column; gap: 4px; font-size: 11.5px; color: var(--text-muted); line-height: 1.45; }
.pg-cat-label { font-size: 10px; color: var(--text-dim); text-transform: uppercase; letter-spacing: 0.03em; }
.pg-cat-row { display: flex; justify-content: space-between; align-items: center; gap: 4px; }
.pg-notes { font-size: 10px; color: var(--text-dim); }
.pg-bar {
  display: flex;
  height: 5px;
  border-radius: 999px;
  overflow: hidden;
  background: var(--bg-input);
}
.pg-seg.is-none { background: var(--emerald); }
.pg-seg.is-mild { background: var(--sky); }
.pg-seg.is-mod { background: var(--amber); }
.pg-seg.is-sev { background: var(--crimson); }
.pg-votes-tiny {
  display: flex;
  justify-content: space-between;
  font-size: 9.5px;
  color: var(--text-dim);
}
.pg-meta {
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
  font-size: 11.5px;
  color: var(--text-muted);
}
.pg-kws { display: flex; flex-wrap: wrap; gap: 4px; }
</style>
