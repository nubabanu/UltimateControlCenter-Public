<script setup>
import { ref, computed, onMounted } from 'vue';
import { store, api, notify, loadFilms, switchTab, filmPosterUrl, resolveApiMediaUrl } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const loading = ref(false);
const relearning = ref(false);
const savingId = ref('');
const showSignals = ref(true);
const filterMode = ref('all'); // all | finished | in_progress | film | tv | rated | notes | auto
const sortMode = ref('recent'); // recent | couple | wife | husband | title
const searchQ = ref('');
const data = ref(null);
const brokenPosters = ref({});

async function loadDiary() {
  loading.value = true;
  try {
    const r = await api('/api/diary/unified');
    if (r?.ok) data.value = r;
  } finally {
    loading.value = false;
  }
}

async function relearnNow() {
  relearning.value = true;
  try {
    const r = await api('/api/intelligence/recompute-taste', {});
    notify(r?.message || 'Relearned taste signals.', !r?.ok);
    await loadDiary();
    await loadFilms(false, false);
  } finally {
    relearning.value = false;
  }
}

async function saveRow(it) {
  savingId.value = `${it.domain}:${it.id}`;
  try {
    let r;
    if (it.domain === 'film') {
      r = await api('/api/cinema/review', {
        id: it.id,
        watchStatus: it.watchStatus,
        wifeScore: Number(it.wifeScore) || 0,
        husbandScore: Number(it.husbandScore) || 0,
        notes: it.notes || ''
      });
    } else {
      r = await api('/api/tvseries/save', {
        id: it.id,
        title: it.title,
        watchStatus: it.watchStatus,
        wifeScore: Number(it.wifeScore) || 0,
        husbandScore: Number(it.husbandScore) || 0,
        notes: it.notes || ''
      });
    }
    notify(r?.ok ? `Saved '${it.title}' & updated Taste Engine v2!` : (r?.message || 'Save failed.'), !r?.ok);
    if (r?.ok) {
      await loadDiary();
      if (it.domain === 'film') await loadFilms(false, false);
    }
  } finally {
    savingId.value = '';
  }
}

async function setRowStatus(it, status) {
  it.watchStatus = status;
  await saveRow(it);
}

function openItem(it) {
  if (it.domain === 'film') {
    store.filmDossierId = it.id;
  } else {
    store.openTvSeriesId = it.id;
    switchTab('tab-tvseries');
  }
}

onMounted(loadDiary);

const summary = computed(() => data.value?.summary || {});
const signals = computed(() => data.value?.learnedSignals || {});

const diaryFilterCount = computed(() =>
  (filterMode.value !== 'all' ? 1 : 0) +
  (searchQ.value.trim() ? 1 : 0) +
  (sortMode.value !== 'recent' ? 1 : 0)
);

function clearAllDiaryFilters() {
  filterMode.value = 'all';
  searchQ.value = '';
  sortMode.value = 'recent';
}

const filteredItems = computed(() => {
  const list = (data.value?.items || []).filter(it => {
    if (filterMode.value === 'finished' && it.watchStatus !== 'finished') return false;
    if (filterMode.value === 'in_progress' && it.watchStatus !== 'in_progress') return false;
    if (filterMode.value === 'film' && it.domain !== 'film') return false;
    if (filterMode.value === 'tv' && it.domain !== 'tv') return false;
    if (filterMode.value === 'rated' && !(it.wifeScore > 0 || it.husbandScore > 0)) return false;
    if (filterMode.value === 'notes' && !String(it.notes || '').trim()) return false;
    if (filterMode.value === 'auto' && !it.autoDetected) return false;
    const q = searchQ.value.trim().toLowerCase();
    if (q) {
      const blob = `${it.title} ${it.year} ${it.notes || ''} ${(it.genres || []).join(' ')} ${(it.directors || []).join(' ')} ${(it.countries || []).join(' ')}`.toLowerCase();
      if (!blob.includes(q)) return false;
    }
    return true;
  });
  return [...list].sort((a, b) => {
    if (sortMode.value === 'couple') return (b.coupleScore || 0) - (a.coupleScore || 0) || (b.lastWatchedTs || 0) - (a.lastWatchedTs || 0);
    if (sortMode.value === 'wife') return (b.wifeScore || 0) - (a.wifeScore || 0);
    if (sortMode.value === 'husband') return (b.husbandScore || 0) - (a.husbandScore || 0);
    if (sortMode.value === 'title') return String(a.title || '').localeCompare(String(b.title || ''));
    return (b.lastWatchedTs || 0) - (a.lastWatchedTs || 0);
  });
});

function formatSig(s, field = 'coupleDelta') {
  const v = Number(s[field] || 0);
  const sign = v >= 0 ? '+' : '';
  const extra = s.avgScore > 0 ? `${s.avgScore}/10, n=${s.count}` : `n=${s.count}`;
  return `${s.category}: ${s.value} (${sign}${v.toFixed(1)} • ${extra})`;
}
</script>

<template>
  <div>
    <!-- Top Summary KPIs -->
    <div class="grid-4" style="margin-bottom:14px;">
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--emerald);">{{ summary.filmsFinished || 0 }} / {{ summary.filmsInProgress || 0 }}</div>
        <div class="stat-lbl">Films Finished / In Progress</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--cyan);">{{ summary.tvFinished || 0 }} / {{ summary.tvInProgress || 0 }}</div>
        <div class="stat-lbl">TV Finished / In Progress</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--pink);">{{ summary.wifeAvg || '—' }} vs {{ summary.husbandAvg || '—' }}</div>
        <div class="stat-lbl">Wife vs Husband Avg ({{ summary.agreementPct ? summary.agreementPct + '% agree' : (summary.ratedCount || 0) + ' rated' }})</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--gold);">{{ signals.totalSignals || 0 }} Signals</div>
        <div class="stat-lbl">{{ summary.autoCompletedCount || 0 }} Auto-Finished • {{ summary.notesCount || 0 }} With Notes</div>
      </div>
    </div>

    <!-- Learned Taste Signals (Couple Taste Engine v2) -->
    <div class="card accent-purple" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Learned From Your Diary — Couple Taste Engine v2 ({{ signals.trainedFilmsCount || 0 }} films + {{ signals.trainedTvCount || 0 }} TV + {{ signals.trainedGamesCount || 0 }} games + {{ signals.trainedMusicCount || 0 }} music)</span>
        <div class="btn-row">
          <span v-if="signals.updatedAt" style="font-size:11px;color:var(--text-dim);">Updated {{ signals.updatedAt }}</span>
          <button class="btn btn-sm btn-emerald" :disabled="relearning" @click="relearnNow">
            {{ relearning ? 'Syncing...' : '↻ Sync & Relearn Now' }}
          </button>
          <button class="btn btn-sm btn-cyan" @click="showSignals = !showSignals">{{ showSignals ? 'Hide' : 'Show' }}</button>
        </div>
      </div>
      <div v-if="showSignals" style="display:flex;flex-direction:column;gap:8px;font-size:12px;">
        <div style="color:var(--text-muted);">
          Uses Empirical Bayes shrinkage over <strong>genres, directors, cast, keywords, countries, languages, studios, decades &amp; runtime</strong>, weighted by recency (18-mo half-life), <strong>Couple-Night Synergy</strong> (penalizes W/H disagreement), and <strong>EN/DE note sentiment</strong> ({{ signals.noteSentimentPos || 0 }} positive / {{ signals.noteSentimentNeg || 0 }} negative notes).
        </div>
        <div v-if="(signals.coupleLoves || []).length" style="display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
          <strong style="color:var(--text-emerald);min-width:118px;">Couple Loves:</strong>
          <span v-for="(s, i) in signals.coupleLoves" :key="'c'+i" class="badge badge-emerald">{{ formatSig(s, 'coupleDelta') }}</span>
        </div>
        <div v-if="(signals.wifeLoves || []).length" style="display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
          <strong style="color:var(--text-pink);min-width:118px;">Wife Top Signals:</strong>
          <span v-for="(s, i) in signals.wifeLoves" :key="'w'+i" class="badge badge-pink">{{ formatSig(s, 'wifeDelta') }}</span>
        </div>
        <div v-if="(signals.husbandLoves || []).length" style="display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
          <strong style="color:var(--text-cyan);min-width:118px;">Husband Signals:</strong>
          <span v-for="(s, i) in signals.husbandLoves" :key="'h'+i" class="badge badge-cyan">{{ formatSig(s, 'husbandDelta') }}</span>
        </div>
        <div v-if="(signals.avoidSignals || []).length" style="display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
          <strong style="color:var(--text-rose);min-width:118px;">Avoid / Low:</strong>
          <span v-for="(s, i) in signals.avoidSignals" :key="'a'+i" class="badge badge-rose">{{ formatSig(s, 'coupleDelta') }}</span>
        </div>
        <div v-if="(signals.noteCues || []).length" style="display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
          <strong style="color:var(--text-amber);min-width:118px;">Note Insights:</strong>
          <span v-for="(s, i) in signals.noteCues" :key="'n'+i" class="badge badge-amber">{{ formatSig(s, 'coupleDelta') }}</span>
        </div>
        <div v-if="(signals.gameLoves || []).length" style="display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
          <strong style="color:var(--text-indigo);min-width:118px;">Game Affinities:</strong>
          <span v-for="(s, i) in signals.gameLoves" :key="'g'+i" class="badge badge-indigo">{{ formatSig(s, 'coupleDelta') }}</span>
        </div>
        <div v-if="(signals.musicLoves || []).length" style="display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
          <strong style="color:var(--text-teal);min-width:118px;">Music Affinities:</strong>
          <span v-for="(s, i) in signals.musicLoves" :key="'m'+i" class="badge badge-teal">{{ formatSig(s, 'coupleDelta') }}</span>
        </div>
        <div v-if="!(signals.totalSignals > 0)" style="color:var(--text-dim);">
          Rate a few films or TV shows (Wife / Husband 1–10), write notes, or finish watching titles — the engine updates automatically on every save and auto-completion.
        </div>
      </div>
    </div>

    <!-- Filter & Search Bar -->
    <div class="card accent-gold" style="margin-bottom:12px;padding:10px 12px;">
      <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
        <div class="btn-row" style="flex-wrap:wrap;">
          <button v-for="[k, lbl] in [['all',`All (${(data?.items || []).length})`],['finished','Finished'],['in_progress','Started / Not Finished'],['film','Films'],['tv','TV Series'],['rated','Rated'],['notes','With Notes'],['auto','Auto-Finished']]" :key="k" class="chip" :class="{ active: filterMode === k }" @click="filterMode = k">{{ lbl }}</button>
        </div>
        <div class="btn-row" style="flex-wrap:wrap;">
          <span v-if="store.customization?.state?.profile?.householdMode !== 'solo'" style="display:inline-flex;align-items:center;gap:3px;">
            <button v-for="[mk, ml] in [['couple','Both'],['wife', store.customization?.state?.profile?.partnerUserName || 'Partner'],['husband', store.customization?.state?.profile?.primaryUserName || 'Primary']]" :key="mk" class="btn btn-sm" :class="[mk === 'wife' ? 'btn-pink' : mk === 'husband' ? 'btn-cyan' : 'btn-emerald', store.tasteMode === mk ? 'tab-active' : 'tab-idle']" :title="`Filter and rank diary for ${ml}`" @click="store.tasteMode = mk; sortMode = mk">{{ ml }}</button>
          </span>
          <input v-model="searchQ" type="text" class="input" placeholder="Search title, note, director..." style="width:190px;padding:4px 8px;font-size:12px;" />
          <select v-model="sortMode" class="select" style="padding:4px 8px;font-size:12px;">
            <option value="recent">Sort: Last Watched</option>
            <option value="couple">Sort: Couple Score</option>
            <option value="wife">Sort: Wife Score</option>
            <option value="husband">Sort: Husband Score</option>
            <option value="title">Sort: Title</option>
          </select>
          <button
            class="btn btn-sm btn-amber"
            :class="diaryFilterCount > 0 ? 'tab-active' : 'tab-idle'"
            :disabled="diaryFilterCount === 0"
            title="Reset diary filter chips, search &amp; sort"
            @click="clearAllDiaryFilters"
          >
            <BreezeIcon name="x" :size="11" /> Clear All Filters{{ diaryFilterCount > 0 ? ` (${diaryFilterCount})` : '' }}
          </button>
        </div>
      </div>
    </div>

    <!-- Unified Watched & Diary Entries -->
    <div v-if="loading && !data" class="card" style="padding:20px;color:var(--text-muted);">Syncing mpv/MPC-HC history and loading unified diary...</div>
    <div v-else-if="!filteredItems.length" class="card" style="padding:24px;text-align:center;color:var(--text-muted);">
      No matching entries in your Watched &amp; Diary library yet. Start watching a film or TV show (or score/note one) and it appears here automatically.
    </div>
    <div v-else style="display:flex;flex-direction:column;gap:8px;">
      <div v-for="it in filteredItems" :key="`${it.domain}:${it.id}`" class="card" style="padding:10px 12px;display:flex;gap:12px;align-items:flex-start;flex-wrap:wrap;">
        <img v-if="it.posterUrl && !brokenPosters[`${it.domain}:${it.id}`]" :src="it.domain === 'film' ? filmPosterUrl(it) : resolveApiMediaUrl(it.posterUrl)" referrerpolicy="no-referrer" @error="brokenPosters[`${it.domain}:${it.id}`] = true" style="width:46px;height:68px;object-fit:cover;border-radius:6px;cursor:pointer;flex-shrink:0;" @click="openItem(it)" />
        <div v-else @click="openItem(it)" style="width:46px;height:68px;border-radius:6px;cursor:pointer;flex-shrink:0;display:flex;align-items:center;justify-content:center;background:var(--bg-input);border:1px solid var(--border-subtle);color:var(--text-dim);font-size:10px;font-weight:700;">{{ it.domain === 'tv' ? 'TV' : 'FILM' }}</div>
        <div style="flex:1;min-width:250px;">
          <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:4px;">
            <span class="badge" :class="it.domain === 'tv' ? 'badge-indigo' : 'badge-gold'">{{ it.domain === 'tv' ? 'TV' : 'FILM' }}</span>
            <strong style="font-size:13.5px;color:var(--text-main);cursor:pointer;" @click="openItem(it)">{{ it.title }} {{ it.year ? `(${it.year})` : '' }}</strong>
            <span class="badge" :class="it.watchStatus === 'finished' ? 'badge-emerald' : (it.watchStatus === 'in_progress' ? 'badge-cyan' : 'badge-amber')">
              {{ it.watchStatus === 'finished' ? 'Finished' : (it.watchStatus === 'in_progress' ? 'Started' : 'Not Started') }}
            </span>
            <span v-if="it.autoDetected" class="badge badge-teal" title="Automatically marked Finished from playback completion (>=88% or EOF)">Auto</span>
            <span v-if="it.coupleScore > 0" class="badge badge-pink">Couple {{ it.coupleScore }}/10</span>
            <span v-if="it.noteSentiment === 'positive'" class="badge badge-emerald">Note +</span>
            <span v-else-if="it.noteSentiment === 'negative'" class="badge badge-rose">Note −</span>
            <span v-if="it.lastWatched" style="font-size:10.5px;color:var(--text-dim);">{{ it.lastWatched }}</span>
          </div>
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;font-size:11px;color:var(--text-muted);margin-bottom:6px;">
            <span v-if="it.domain === 'tv' && it.totalEpisodes > 0">{{ it.watchedEpisodes }} / {{ it.totalEpisodes }} eps ({{ it.progressPct }}%)</span>
            <span v-else-if="it.progressPct > 0">{{ it.progressPct }}% watched{{ it.resumeAt ? ` • at ${it.resumeAt}` : '' }}</span>
            <span v-if="(it.genres || []).length">{{ it.genres.slice(0, 3).join(', ') }}</span>
            <span v-if="(it.learnedReasons || []).length" style="color:var(--text-teal);">{{ it.learnedReasons.slice(0, 2).join(' • ') }}</span>
          </div>
          <div v-if="it.progressPct > 0 && it.progressPct < 100" style="height:4px;background:var(--bg-input);border-radius:999px;overflow:hidden;margin-bottom:6px;max-width:260px;">
            <div :style="{ width: Math.min(100, it.progressPct) + '%', height: '100%', background: 'var(--cyan)' }"></div>
          </div>
          <input type="text" class="input" v-model="it.notes" placeholder="Couple notes (used automatically for Taste Engine sentiment & themes)..." style="width:100%;padding:4px 8px;font-size:12px;" />
        </div>
        <div style="display:flex;flex-direction:column;gap:6px;align-items:flex-end;">
          <div class="btn-row" style="gap:6px;">
            <label style="font-size:11.5px;">W <input type="number" min="0" max="10" class="input" v-model.number="it.wifeScore" style="width:46px;padding:3px 5px;" /></label>
            <label style="font-size:11.5px;">H <input type="number" min="0" max="10" class="input" v-model.number="it.husbandScore" style="width:46px;padding:3px 5px;" /></label>
            <button class="btn btn-sm btn-emerald" :disabled="savingId === `${it.domain}:${it.id}`" @click="saveRow(it)">
              {{ savingId === `${it.domain}:${it.id}` ? 'Saving...' : 'Save' }}
            </button>
          </div>
          <div class="btn-row" style="gap:4px;">
            <button class="btn btn-sm btn-emerald" :class="(it.watchStatus === 'finished') ? 'tab-active' : 'tab-idle'" @click="setRowStatus(it, 'finished')">Finished</button>
            <button class="btn btn-sm btn-cyan" :class="(it.watchStatus === 'in_progress') ? 'tab-active' : 'tab-idle'" @click="setRowStatus(it, 'in_progress')">Started</button>
            <button class="btn btn-sm btn-amber" @click="setRowStatus(it, 'unstarted')" title="Reset watch status (Rewatch)">Reset</button>
            <button class="btn btn-sm btn-indigo" @click="openItem(it)"><BreezeIcon name="info" :size="12" /> Open</button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>
