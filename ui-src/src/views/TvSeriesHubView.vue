<script setup>
function showExperience(){window.dispatchEvent(new CustomEvent('ucc-experience',{detail:{kind:'tv',tab:0}}));}
import { ref, computed, watch, onUnmounted } from 'vue';
import { store, api } from '../stores/appStore';
import { useViewPref } from '../utils/viewPrefs';
import { createEmptyFacetState } from '../utils/facetEngine';
import TvSeriesPanel from '../components/TvSeriesPanel.vue';
import CloudDiscoveryView from './CloudDiscoveryView.vue';
import BreezeIcon from '../components/BreezeIcon.vue';

const subTab = useViewPref('tvhub', 'subTab', 'library'); // library | discover

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-tvseries') return;
  if (nav.subTab) subTab.value = nav.subTab;
  store.pendingNav = null;
}, { immediate: true });
const tvFacetState = useViewPref('tvseries', 'facetState', createEmptyFacetState('recent', 'desc'));

// Multilingual E5-Small / Trilingual Semantic Search Hook (280ms debounced)
const semTvHits = ref([]);
const semTvMode = ref('');
const semTvBusy = ref(false);
let semTvTimer = null;
let semTvSeq = 0;

const activeTvQuery = computed({
  get: () => tvFacetState.value?.query || '',
  set: (v) => {
    if (tvFacetState.value) tvFacetState.value.query = v;
  }
});

watch(() => tvFacetState.value?.query, (rawQ) => {
  if (semTvTimer) {
    clearTimeout(semTvTimer);
    semTvTimer = null;
  }
  const q = String(rawQ || '').trim();
  if (q.length < 3) {
    semTvHits.value = [];
    semTvBusy.value = false;
    return;
  }
  const seq = ++semTvSeq;
  semTvTimer = setTimeout(async () => {
    semTvBusy.value = true;
    try {
      const r = await api('/api/wave4/semantic/search', { query: q, domain: 'tv', topK: 40, limit: 40 });
      if (seq === semTvSeq && r?.ok) {
        semTvHits.value = r.hits || [];
        semTvMode.value = r.mode || '';
      }
    } catch {} finally {
      if (seq === semTvSeq) semTvBusy.value = false;
    }
  }, 280);
}, { immediate: true });

onUnmounted(() => {
  if (semTvTimer) clearTimeout(semTvTimer);
});

watch(() => store.openTvSeriesId, (val) => {
  if (val) subTab.value = 'library';
}, { immediate: true });
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">TV Series Library, Episode Tracker &amp; Discover</h1>
        <p class="section-desc">Track local &amp; added TV shows (not downloaded yet), resume episodes right where you left off, or browse TVMaze to add shows and find season packs.</p>
      </div>
      <div class="btn-row">
        <button class="btn btn-cyan" @click="showExperience">Experience</button>
        <button class="btn btn-indigo" :class="subTab === 'library' ? 'tab-active' : 'tab-idle'" @click="subTab = 'library'">
          <BreezeIcon name="tv" :size="13" /> Library (Local &amp; Added)
        </button>
        <button class="btn btn-cyan" :class="subTab === 'discover' ? 'tab-active' : 'tab-idle'" @click="subTab = 'discover'">
          <BreezeIcon name="compass" :size="13" /> Discover &amp; Acquire
        </button>
      </div>
    </div>

    <template v-if="subTab === 'library'">
      <div v-if="semTvHits.length" class="card accent-cyan" style="margin-bottom:12px;padding:10px 12px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;">
          <div style="font-size:12px;font-weight:700;color:var(--text-cyan);">
            Multilingual Semantic TV Matches ({{ semTvHits.length }}) for "{{ activeTvQuery }}"
          </div>
          <span class="badge badge-cyan">Semantic Match • {{ semTvMode === 'neural_e5_int8_hybrid' ? 'E5-Small INT8' : 'TR/DE/EN Concept Graph' }}</span>
        </div>
        <div style="display:flex;gap:7px;flex-wrap:wrap;">
          <button
            v-for="hit in semTvHits.slice(0, 14)"
            :key="hit.id"
            class="btn btn-sm btn-indigo"
            :title="`${hit.subtitle || ''}${hit.matchedConcepts?.length ? ' • Concepts: ' + hit.matchedConcepts.join(', ') : ''}`"
            @click="store.openTvSeriesId = hit.id"
          >
            {{ hit.title }}
            <span class="badge badge-cyan" style="margin-left:5px;font-size:9px;">Semantic Match {{ hit.scorePct }}%</span>
          </button>
        </div>
      </div>
      <TvSeriesPanel @open-discover="subTab = 'discover'" />
    </template>
    <CloudDiscoveryView v-else section="tv" :embedded="true" />
  </section>
</template>
