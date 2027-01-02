<script setup>
import { ref, computed, watch, onUnmounted } from 'vue';
import { store, api, notify, runOccasion, quickAutoTuneAndLaunch, installOwnedGame, switchTab, navigateToFeature, jumpToHydraDownload, gameCoverUrl, filmPosterUrl, universalCoverUrl } from '../stores/appStore';
import { playOstAlbum, playUniversalTrack } from '../composables/useJukebox';
import { TOOLS_CATALOG, HOTKEYS_AND_CHORDS, canRunCatalogToolDirect, getCatalogToolRunLabel, runCatalogToolDirect } from '../data/toolsCatalog';
import MetacriticBadge from './MetacriticBadge.vue';
import BreezeIcon from './BreezeIcon.vue';

const query = ref('');
const loading = ref(false);
const result = ref(null);
const inputEl = ref(null);
const semState = ref(null);
const semModelBusy = ref(false);
const liveSemLoading = ref(false);
const liveSemData = ref(null);
let liveSemTimer = null;
let liveSemSeq = 0;

watch(query, (val) => {
  if (liveSemTimer) {
    clearTimeout(liveSemTimer);
    liveSemTimer = null;
  }
  const q = String(val || '').trim();
  if (q.length < 3) {
    liveSemData.value = null;
    liveSemLoading.value = false;
    return;
  }
  const seq = ++liveSemSeq;
  liveSemTimer = setTimeout(async () => {
    liveSemLoading.value = true;
    try {
      const r = await api('/api/wave4/semantic/search', { query: q, domain: 'all', topK: 40, limit: 40 });
      if (seq === liveSemSeq && r?.ok) {
        liveSemData.value = r;
      }
    } catch {} finally {
      if (seq === liveSemSeq) liveSemLoading.value = false;
    }
  }, 280);
});

onUnmounted(() => {
  if (liveSemTimer) clearTimeout(liveSemTimer);
});

function openSemanticHit(sh) {
  if (!sh) return;
  store.omniboxOpen = false;
  if (sh.domain === 'game' && sh.id) {
    switchTab('tab-games');
    store.gameStudioId = sh.id;
  } else if (sh.domain === 'film' && sh.id) {
    switchTab('tab-cinema');
    store.filmDossierId = sh.id;
  } else if (sh.domain === 'tv' && sh.id) {
    store.openTvSeriesId = sh.id;
    switchTab('tab-tvseries');
  } else {
    navigateToFeature(sh.targetTab || 'tab-overview');
  }
}

async function loadSemanticState() {
  try {
    semState.value = await api('/api/wave4/status');
  } catch {}
}

async function toggleSemanticFlag(field, val) {
  try {
    semState.value = await api('/api/wave4/config', { [field]: val });
  } catch {}
}

async function installNeuralOnnxModel() {
  semModelBusy.value = true;
  try {
    const r = await api('/api/wave4/semantic/download-model', {});
    if (r?.ok) semState.value = r;
  } finally {
    semModelBusy.value = false;
  }
}

async function unloadNeuralOnnxModel() {
  semModelBusy.value = true;
  try {
    const r = await api('/api/wave4/semantic/unload-model', {});
    notify(r?.message || 'Unloaded ONNX semantic model from RAM!', r?.ok === false);
    await loadSemanticState();
  } finally {
    semModelBusy.value = false;
  }
}

const matchingTools = computed(() => {
  const q = query.value.trim().toLowerCase();
  if (!q) return TOOLS_CATALOG.slice(0, 6);
  const toks = q.split(/\s+/);
  return TOOLS_CATALOG.filter(t => {
    const hay = `${t.title} ${t.category} ${t.location} ${t.whatItDoes} ${t.howToUse} ${t.keywords}`.toLowerCase();
    return toks.every(tok => hay.includes(tok));
  }).slice(0, 8);
});

const matchingHotkeys = computed(() => {
  const q = query.value.trim().toLowerCase();
  if (!q) return [];
  return HOTKEYS_AND_CHORDS.filter(h => `${h.input} ${h.scope} ${h.action}`.toLowerCase().includes(q)).slice(0, 4);
});

const matchingCollections = computed(() => {
  const q = query.value.trim().toLowerCase();
  if (!q) return [];
  return (store.collectionsData?.collections || []).filter(c => `${c.name} ${c.domain} ${c.description || ''}`.toLowerCase().includes(q)).slice(0, 6);
});

const matchingLabels = computed(() => {
  const q = query.value.trim().toLowerCase();
  if (!q) return [];
  return (store.collectionsData?.labels || []).filter(l => l.toLowerCase().includes(q)).slice(0, 8);
});

const matchingSavedItems = computed(() => {
  const q = query.value.trim().toLowerCase();
  if (!q) return [];
  return (store.savedLibrary || []).filter(it => `${it.title} ${it.subtitle || ''} ${it.domain}`.toLowerCase().includes(q)).slice(0, 8);
});

const matchingOfflineTracks = computed(() => {
  const q = query.value.trim().toLowerCase();
  if (!q) return [];
  return (store.universalMusicLibrary?.tracks || []).filter(t => `${t.title} ${t.artist || ''} ${t.album || ''}`.toLowerCase().includes(q)).slice(0, 8);
});

watch(() => store.omniboxOpen, open => {
  if (open) {
    loadSemanticState();
    if (store.omniboxPrefill) {
      query.value = store.omniboxPrefill;
      store.omniboxPrefill = '';
      runQuery();
    }
    setTimeout(() => inputEl.value?.focus(), 50);
  }
});

function quickPick(txt) {
  query.value = txt;
  runQuery();
}

async function runQuery() {
  const q = query.value.trim();
  if (!q) return;
  loading.value = true;
  try {
    result.value = await api('/api/omnibox/ask', { prompt: q });
  } catch (err) {
    result.value = { ok: false, message: err?.message || 'Query failed.' };
  } finally {
    loading.value = false;
  }
}

function openTool(target) {
  store.omniboxOpen = false;
  navigateToFeature(target);
}

function launchOmniGame(g) {
  store.omniboxOpen = false;
  if (g.isInstalled === false) installOwnedGame(g);
  else quickAutoTuneAndLaunch('game', g);
}

function launchOmniFilm(f) {
  store.omniboxOpen = false;
  quickAutoTuneAndLaunch('film', f);
}
</script>

<template>
  <div v-if="store.omniboxOpen" class="modal-backdrop" @click.self="store.omniboxOpen = false">
    <div class="modal-box wide">
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
        <h2 style="font-size:16px;font-weight:700;">Universal Finder — Tools, Hotkeys, Games, Films, Music &amp; Settings</h2>
        <button class="btn btn-sm btn-rose" @click="store.omniboxOpen = false" title="Close"><BreezeIcon name="x" :size="14" /></button>
      </div>

      <div class="btn-row" style="margin-bottom:10px;">
        <input
          ref="inputEl"
          v-model="query"
          type="text"
          class="input"
          placeholder="Type a tool (e.g. 'hdr nits', 'blur', '480hz', 'eq', 'subtitles', 'controller') or press Enter to search media…"
          style="flex:1;font-size:13.2px;padding:8px 11px;"
          @keydown.enter="runQuery"
        />
        <button class="btn btn-cyan" @click="runQuery">Search Media &amp; AI</button>
        <button class="btn btn-purple" @click="store.assistantPrefill = query.trim() || 'Help me find what to play or configure'; store.omniboxOpen = false; switchTab('tab-assistant')">Ask AI Copilot →</button>
        <button class="btn btn-cyan" @click="openTool('tab-tools')">All Tools Directory</button>
      </div>

      <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
        <button class="chip" @click="openTool('tab-assistant')">AI Copilot</button>
        <button class="chip" @click="openTool('tab-cleanup')">Duplicates &amp; Cleanup</button>
        <button class="chip" @click="query = 'overlay stealer'">Overlay (Ctrl+Alt+O)</button>
        <button class="chip" @click="openTool('tab-downloads')">Downloads Queue</button>
        <button class="chip" @click="query = 'hdr nits'">HDR Peak Nits</button>
        <button class="chip" @click="quickPick('cozy 2-player co-op puzzle with HDR')">Co-Op Puzzle + HDR</button>
        <button class="chip" @click="quickPick('korku olmayan eşli bulmaca oyunu')">TR: Eşli Bulmaca (-Korku)</button>
        <button class="chip" @click="quickPick('ruckeln schwarzer bildschirm hdr')">DE: Ruckeln / HDR Fix</button>
        <button class="chip" @click="quickPick('90s thriller mystery movie under 2 hours')">90s Thriller &lt;2h</button>
      </div>

      <!-- Wave 4: Zero-VRAM CPU INT8 Multilingual Semantic Search Bar (EN / TR / DE) -->
      <div v-if="semState?.semantic" style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;padding:6px 10px;margin-bottom:10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);font-size:11.5px;">
        <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
          <span class="badge" :class="semState.semantic.onnxInstalled ? 'badge-emerald' : 'badge-cyan'">
            {{ semState.semantic.onnxInstalled ? ((semState.semantic.modelName || '').includes('BGE-M3') ? 'Neural BGE-M3 INT8 (0 MB VRAM)' : 'Neural E5-Small INT8 (0 MB VRAM)') : 'Trilingual BM25 Concept Graph (0 MB)' }}
          </span>
          <span style="color:var(--text-muted);">EN / TR / DE Conceptual Search</span>
        </div>
        <div class="btn-row" style="flex-wrap:wrap;">
          <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
            <input type="checkbox" :checked="semState.config?.crossLingualConceptExpansion !== false" @change="toggleSemanticFlag('crossLingualConceptExpansion', $event.target.checked)" />
            <span>TR/DE/EN Synonym Graph</span>
          </label>
          <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;" title="Automatically download quantized BAAI BGE-M3 / multilingual ONNX model when PC is idle">
            <input type="checkbox" :checked="!!semState.config?.autoDownloadOnnxOnIdle" @change="toggleSemanticFlag('autoDownloadOnnxOnIdle', $event.target.checked)" />
            <span>Auto-Download ONNX on Idle</span>
          </label>
          <button
            v-if="!semState.semantic.onnxInstalled"
            class="btn btn-sm btn-indigo"
            :disabled="semModelBusy || semState.semantic.downloading"
            title="Optional: Download quantized CPU INT8 ONNX semantic model (0 MB GPU VRAM)"
            @click="installNeuralOnnxModel"
          >
            {{ (semModelBusy || semState.semantic.downloading) ? `Downloading ONNX (${semState.semantic.downloadPct || 0}%)...` : '+ Optional Neural BGE-M3 / E5 INT8 (0 VRAM)' }}
          </button>
          <template v-else>
            <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
              <input type="checkbox" :checked="semState.config?.useNeuralOnnxWhenInstalled !== false" @change="toggleSemanticFlag('useNeuralOnnxWhenInstalled', $event.target.checked)" />
              <span>Use Neural ONNX</span>
            </label>
            <button
              class="btn btn-sm btn-amber"
              :disabled="semModelBusy"
              title="Unload semantic ONNX session from CPU RAM"
              @click="unloadNeuralOnnxModel"
            >
              Unload ONNX (Free RAM)
            </button>
          </template>
        </div>
      </div>

      <div style="max-height:58vh;overflow-y:auto;padding-right:4px;">
        <!-- Instant Tools & Locations Match (always live while typing!) -->
        <div v-if="matchingTools.length" style="margin-bottom:12px;">
          <div style="font-weight:700;font-size:12px;color:var(--accent);text-transform:uppercase;letter-spacing:0.05em;margin-bottom:5px;">
            {{ query.trim() ? `Matching Tools (${matchingTools.length})` : 'Quick-Jump Popular Tools' }}
          </div>
          <div v-for="t in matchingTools" :key="t.id" class="setting-row" style="padding:6px 4px;">
            <div>
              <div style="font-weight:600;color:var(--text-main);font-size:12.6px;">
                {{ t.title }} <span class="badge badge-indigo" style="margin-left:5px;">{{ t.category }}</span>
              </div>
              <div class="setting-hint"><strong style="color:var(--accent);">Where:</strong> {{ t.location }}</div>
              <div class="setting-hint">{{ t.whatItDoes }}</div>
            </div>
            <div class="btn-row" style="gap:4px;">
              <button
                v-if="canRunCatalogToolDirect(t)"
                class="btn btn-sm btn-emerald"
                @click="store.omniboxOpen = false; runCatalogToolDirect(t)"
              >
                <BreezeIcon name="play" :size="11" /> {{ getCatalogToolRunLabel(t) }}
              </button>
              <button class="btn btn-sm btn-cyan" @click="openTool(t)">Open</button>
            </div>
          </div>
        </div>

        <div v-if="matchingHotkeys.length" style="margin-bottom:12px;">
          <div style="font-weight:700;font-size:12px;color:var(--emerald);text-transform:uppercase;letter-spacing:0.05em;margin-bottom:5px;">
            Matching Shortcuts &amp; Chords
          </div>
          <div v-for="hk in matchingHotkeys" :key="hk.input" class="setting-row" style="padding:5px 4px;">
            <div><code>{{ hk.input }}</code> <span class="badge badge-cyan" style="margin-left:6px;">{{ hk.scope }}</span> — {{ hk.action }}</div>
          </div>
        </div>

        <div v-if="matchingCollections.length || matchingLabels.length" style="margin-bottom:12px;">
          <div style="font-weight:700;font-size:12px;color:var(--indigo);text-transform:uppercase;letter-spacing:0.05em;margin-bottom:5px;">
            Collections, Custom Albums &amp; Labels
          </div>
          <div v-for="c in matchingCollections" :key="c.id" class="setting-row" style="padding:5px 4px;">
            <div><strong>{{ c.name }}</strong> <span class="badge badge-indigo" style="margin-left:6px;">{{ c.domain }} • {{ (c.items || []).length }}</span></div>
            <button class="btn btn-sm btn-indigo" @click="openTool('tab-collections')">Open</button>
          </div>
          <div v-if="matchingLabels.length" class="btn-row" style="margin-top:5px;flex-wrap:wrap;">
            <button v-for="lbl in matchingLabels" :key="lbl" class="chip teal" @click="openTool('tab-collections')">Label: {{ lbl }}</button>
          </div>
        </div>

        <div v-if="matchingSavedItems.length" style="margin-bottom:12px;">
          <div style="font-weight:700;font-size:12px;color:var(--teal);text-transform:uppercase;letter-spacing:0.05em;margin-bottom:5px;">
            Added to Library (Not Downloaded Yet)
          </div>
          <div v-for="it in matchingSavedItems" :key="`${it.domain}:${it.id}`" class="setting-row" style="padding:5px 4px;">
            <div><strong>{{ it.title }}</strong> <span class="badge badge-indigo" style="margin-left:6px;">{{ it.domain }}</span> <span v-if="it.subtitle" style="font-size:11px;color:var(--text-muted);">{{ it.subtitle }}</span></div>
            <button class="btn btn-sm btn-emerald" @click="store.omniboxOpen = false; it.domain === 'game' ? jumpToHydraDownload(it.title) : it.domain === 'music' ? switchTab('tab-music') : it.domain === 'tv' ? switchTab('tab-tvseries') : switchTab('tab-cinema')">Open</button>
          </div>
        </div>

        <div v-if="matchingOfflineTracks.length" style="margin-bottom:12px;">
          <div style="font-weight:700;font-size:12px;color:var(--emerald);text-transform:uppercase;letter-spacing:0.05em;margin-bottom:5px;">
            Offline Downloaded Music ({{ matchingOfflineTracks.length }})
          </div>
          <div v-for="t in matchingOfflineTracks" :key="t.id" class="setting-row" style="padding:5px 4px;">
            <div><strong>{{ t.title }}</strong> <span style="font-size:11px;color:var(--text-muted);">{{ t.artist || t.album }} • {{ t.format }}</span></div>
            <button class="btn btn-sm btn-emerald" @click="store.omniboxOpen = false; playUniversalTrack(t, matchingOfflineTracks)">Play</button>
          </div>
        </div>

        <!-- Live-Typing Multilingual E5-Small / Concept Semantic Matches (280ms debounced) -->
        <div v-if="!loading && !result?.semanticSearch?.hits?.length && liveSemData?.hits?.length" style="margin-bottom:12px;">
          <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;flex-wrap:wrap;gap:6px;">
            <div style="font-weight:700;font-size:12px;color:var(--text-cyan);text-transform:uppercase;letter-spacing:0.05em;">
              Live Semantic Matches ({{ liveSemData.hits.length }} • {{ liveSemData.elapsedMs }} ms)
            </div>
            <span class="badge badge-cyan">Semantic Match • {{ liveSemData.mode === 'neural_bge_m3_int8_hybrid' ? 'BGE-M3 INT8' : (liveSemData.mode === 'neural_e5_int8_hybrid' ? 'E5-Small INT8' : 'TR/DE/EN Concept Graph') }}</span>
          </div>
          <div v-for="sh in liveSemData.hits.slice(0, 12)" :key="`live_${sh.domain}_${sh.id}`" class="setting-row" style="padding:5px 4px;">
            <div>
              <span class="badge badge-indigo" style="margin-right:5px;">{{ sh.domain.toUpperCase() }}</span>
              <strong>{{ sh.title }}</strong>
              <span class="badge badge-cyan" style="margin-left:6px;font-size:9.5px;">Semantic Match {{ sh.scorePct }}%</span>
              <div class="setting-hint">
                {{ sh.subtitle }}
                <span v-if="sh.matchedConcepts?.length"> • Concepts: {{ sh.matchedConcepts.join(', ') }}</span>
              </div>
            </div>
            <button class="btn btn-sm btn-cyan" @click="openSemanticHit(sh)">Open</button>
          </div>
        </div>
        <div v-else-if="!loading && liveSemLoading" style="font-size:11.5px;color:var(--text-cyan);margin-bottom:10px;">
          Running multilingual conceptual search…
        </div>

        <div v-if="loading" style="padding:12px;color:var(--accent);">
          Searching '{{ query }}' across {{ store.games.length || 1460 }} games, {{ store.films.length || 630 }} films, OSTs, and settings…
        </div>

        <template v-else-if="result && result.ok">
          <div v-if="result.aiConciergeNote" class="explain-box" style="margin-bottom:12px;">
            <strong class="rec">Local AI Note:</strong> {{ result.aiConciergeNote }}
          </div>

          <div v-if="result.semanticSearch?.hits?.length" style="margin-bottom:12px;">
            <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;">
              <div style="font-weight:700;color:var(--text-cyan);">
                Multilingual Semantic Matches ({{ result.semanticSearch.hits.length }} • {{ result.semanticSearch.elapsedMs }} ms)
              </div>
              <span class="badge badge-indigo">{{ result.semanticSearch.mode === 'neural_bge_m3_int8_hybrid' ? 'BGE-M3 INT8 + BM25' : (result.semanticSearch.mode === 'neural_e5_int8_hybrid' ? 'E5-Small INT8 + BM25' : 'TR/DE/EN Concept BM25') }}</span>
            </div>
            <div v-for="sh in result.semanticSearch.hits.slice(0, 8)" :key="`${sh.domain}_${sh.id}`" class="setting-row" style="padding:5px 4px;">
              <div>
                <span class="badge badge-cyan" style="margin-right:6px;">{{ sh.domain.toUpperCase() }}</span>
                <strong>{{ sh.title }}</strong>
                <span class="score-pill score-match" style="margin-left:6px;">{{ sh.scorePct }}%</span>
                <div class="setting-hint">
                  {{ sh.subtitle }}
                  <span v-if="sh.matchedConcepts?.length"> • Concepts: {{ sh.matchedConcepts.join(', ') }}</span>
                </div>
              </div>
              <button class="btn btn-sm btn-cyan" @click="openTool(sh.targetTab || 'tab-overview')">Open</button>
            </div>
          </div>

          <div v-if="result.occasions?.length" style="margin-bottom:12px;">
            <div style="font-weight:700;color:var(--text-copper);margin-bottom:6px;">Matching Occasions</div>
            <div class="btn-row">
              <button v-for="o in result.occasions" :key="o.id" class="btn btn-copper" @click="store.omniboxOpen = false; runOccasion(o.id)">
                {{ o.title }}
              </button>
            </div>
          </div>

          <div v-if="result.games?.length" style="margin-bottom:12px;">
            <div style="font-weight:700;color:var(--accent);margin-bottom:6px;">Matching Games ({{ result.games.length }})</div>
            <div v-for="g in result.games" :key="g.id" class="setting-row" style="padding:6px 4px;">
              <div>
                <strong>{{ g.name }}</strong>
                <span class="score-pill score-match" style="margin-left:6px;">{{ g.matchPct }}% Match</span>
                <MetacriticBadge v-if="g.metacriticScore" :score="g.metacriticScore" :url="g.metacriticUrl" style="margin-left:5px;" />
                <span v-if="g.isInstalled === false" class="badge badge-indigo" style="margin-left:5px;">Cloud: {{ g.source }}</span>
                <span v-else class="badge badge-emerald" style="margin-left:5px;">Installed: {{ g.source || 'SSD' }}</span>
                <div class="setting-hint">{{ g.why }} • {{ (g.genres || []).join(', ') }}</div>
              </div>
              <div class="btn-row">
                <button v-if="g.isInstalled !== false" class="btn btn-sm btn-emerald" @click="launchOmniGame(g)">Auto-Tune &amp; Play</button>
                <button v-else class="btn btn-sm btn-emerald" @click="launchOmniGame(g)">Install ({{ g.source }})</button>
                <button class="btn btn-sm btn-rose" @click="store.omniboxOpen = false; store.gameStudioId = g.id">Open Studio</button>
              </div>
            </div>
          </div>

          <div v-if="result.films?.length" style="margin-bottom:12px;">
            <div style="font-weight:700;color:var(--gold);margin-bottom:6px;">Matching Films ({{ result.films.length }})</div>
            <div v-for="f in result.films" :key="f.id" class="setting-row" style="padding:6px 4px;">
              <div>
                <strong data-no-i18n>{{ f.title }}</strong> <span v-if="f.year">({{ f.year }})</span>
                <span v-if="f.imdbRating > 0" class="score-pill score-imdb" style="margin-left:6px;">IMDb {{ f.imdbRating.toFixed(1) }}</span>
                <div class="setting-hint">{{ f.why }} • {{ (f.genres || []).join(', ') }}</div>
              </div>
              <div class="btn-row">
                <button class="btn btn-sm btn-gold" @click="launchOmniFilm(f)">Play</button>
                <button class="btn btn-sm btn-rose" @click="store.omniboxOpen = false; store.filmDossierId = f.id">Dossier</button>
              </div>
            </div>
          </div>

          <div v-if="result.music?.length" style="margin-bottom:12px;">
            <div style="font-weight:700;color:var(--purple);margin-bottom:6px;">Matching Soundtracks ({{ result.music.length }})</div>
            <div v-for="m in result.music" :key="m.id" class="setting-row" style="padding:6px 4px;">
              <div><strong>{{ m.gameName }}</strong> — {{ m.title }} <span class="badge badge-indigo">{{ m.format }}</span></div>
              <button class="btn btn-sm btn-indigo" @click="store.omniboxOpen = false; playOstAlbum(m.id, 0)">Stream</button>
            </div>
          </div>

          <div v-if="result.settings?.length">
            <div style="font-weight:700;color:var(--emerald);margin-bottom:6px;">Matching PC Settings &amp; Guides</div>
            <div v-for="s in result.settings" :key="s.id" class="explain-box" style="margin-bottom:8px;">
              <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:4px;">
                <strong style="color:var(--text-main);">[{{ s.category }}] {{ s.title }}</strong>
                <button class="btn btn-sm btn-cyan" @click="openTool(s.targetTab)">Open Control</button>
              </div>
              <div>{{ s.whatItDoes }}</div>
              <div><strong class="pro">Pros:</strong> {{ s.advantages }}</div>
              <div><strong class="con">Cons:</strong> {{ s.disadvantages }}</div>
            </div>
          </div>
        </template>
      </div>
    </div>
  </div>
</template>
