<script setup>
import { ref, computed, onMounted } from 'vue';
import { store, api, switchTab, navigateToFeature, TAB_TITLES, freezeCatalogItemsRaw } from '../stores/appStore';
import { TOOLS_CATALOG, TOOL_CATEGORIES, HOTKEYS_AND_CHORDS, canRunCatalogToolDirect, getCatalogToolRunLabel, runCatalogToolDirect } from '../data/toolsCatalog';
import { useViewPref } from '../utils/viewPrefs';
import GlobalShortcutsPanel from '../components/GlobalShortcutsPanel.vue';
import BreezeIcon from '../components/BreezeIcon.vue';

const query = useViewPref('tools', 'query', '');
const activeCat = useViewPref('tools', 'activeCat', 'All');
const encSearch = ref('');

const toolsFilterCount = computed(() =>
  (query.value.trim() ? 1 : 0) +
  (activeCat.value !== 'All' ? 1 : 0) +
  (encSearch.value.trim() ? 1 : 0)
);

function clearAllToolsFilters() {
  query.value = '';
  activeCat.value = 'All';
  encSearch.value = '';
}

onMounted(async () => {
  if (!store.encyclopedia.length) {
    try {
      const r = await api('/api/encyclopedia');
      if (Array.isArray(r)) store.encyclopedia = freezeCatalogItemsRaw(r);
    } catch {}
  }
});

const filteredTools = computed(() => {
  const q = query.value.trim().toLowerCase();
  return TOOLS_CATALOG.filter(t => {
    if (activeCat.value !== 'All' && t.category !== activeCat.value) return false;
    if (!q) return true;
    const hay = `${t.title} ${t.category} ${t.location} ${t.whatItDoes} ${t.howToUse} ${t.keywords}`.toLowerCase();
    return q.split(/\s+/).every(tok => hay.includes(tok));
  });
});

const filteredEnc = computed(() => {
  const q = (encSearch.value.trim() || query.value.trim()).toLowerCase();
  return (store.encyclopedia || []).filter(e =>
    !q || `${e.category} ${e.title} ${e.whatItDoes} ${e.advantages} ${e.disadvantages}`.toLowerCase().includes(q)
  );
});

const TAB_LABELS = {
  ...TAB_TITLES,
  'tab-coop': 'Games → Co-Op',
  'tab-vortex': 'Games → Mods (Vortex)',
  'tab-batch-tweaks': 'Games → Batch Tweaks',
  'tab-hydra': 'Games → Launchers',
  'tab-automations': 'System → Automations',
  'tab-safety': 'System → Safety',
  'tab-tools': 'System → Tools & Guides',
  'tab-metadata': 'System → Metadata'
};
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">All Tools, Pros/Cons Encyclopedia &amp; Global Hotkeys</h1>
        <div class="section-desc">
          Unified reference for all {{ TOOLS_CATALOG.length }} built-in tools, Pros/Cons technical encyclopedia, 11-color semantic legend, and editable global shortcuts (also searchable anytime via <code>Ctrl+K</code>).
        </div>
      </div>
      <div class="badge badge-cyan">{{ filteredTools.length }} / {{ TOOLS_CATALOG.length }} tools shown</div>
    </div>

    <!-- Live Editable Global Shortcuts Manager -->
    <GlobalShortcutsPanel />

    <!-- Search + Category Chips -->
    <div class="toolbar">
      <input
        v-model="query"
        class="input"
        type="text"
        placeholder="Search any tool, hotkey, or Pros/Cons guide (e.g., hdr nits, 480hz, blur, overlay, cleanup, eq, controller)…"
      />
      <button
        class="btn btn-sm btn-amber"
        :class="toolsFilterCount > 0 ? 'tab-active' : 'tab-idle'"
        :disabled="toolsFilterCount === 0"
        title="Clear tool search, category chip &amp; encyclopedia filter"
        @click="clearAllToolsFilters"
      >
        <BreezeIcon name="x" :size="11" /> Clear All Filters{{ toolsFilterCount > 0 ? ` (${toolsFilterCount})` : '' }}
      </button>
      <div class="btn-row">
        <button
          v-for="cat in TOOL_CATEGORIES"
          :key="cat"
          class="chip"
          :class="{ active: activeCat === cat }"
          @click="activeCat = cat"
        >{{ cat }}</button>
      </div>
    </div>

    <!-- Complete Tools Table -->
    <div class="card accent-cyan" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Built-In Tools Directory</span>
        <span class="badge badge-emerald">Click "Open" to jump straight to that tool</span>
      </div>
      <div style="overflow-x:auto;">
        <table class="data-table">
          <thead>
            <tr>
              <th style="min-width:210px;">Tool</th>
              <th style="min-width:190px;">Where to Find It</th>
              <th style="min-width:270px;">What It Does</th>
              <th style="min-width:260px;">How to Use It</th>
              <th>Action</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="t in filteredTools" :key="t.id">
              <td style="white-space:normal;">
                <div style="font-weight:600;color:var(--text-main);">{{ t.title }}</div>
                <span class="badge badge-indigo" style="margin-top:3px;">{{ t.category }}</span>
              </td>
              <td style="white-space:normal;color:var(--accent);font-size:11.6px;">{{ t.location }}</td>
              <td style="white-space:normal;color:var(--text-muted);font-size:11.8px;line-height:1.4;">{{ t.whatItDoes }}</td>
              <td style="white-space:normal;color:var(--text-dim);font-size:11.5px;line-height:1.4;">{{ t.howToUse }}</td>
              <td>
                <div class="btn-row" style="gap:4px;">
                  <button
                    v-if="canRunCatalogToolDirect(t)"
                    class="btn btn-sm btn-emerald"
                    @click="runCatalogToolDirect(t)"
                  >
                    <BreezeIcon name="play" :size="11" /> {{ getCatalogToolRunLabel(t) }}
                  </button>
                  <button class="btn btn-sm btn-cyan" @click="navigateToFeature(t)">
                    Open {{ TAB_LABELS[t.tab] || 'Settings' }}
                  </button>
                </div>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-if="!filteredTools.length" style="padding:18px;text-align:center;color:var(--text-dim);">
        No tools match "{{ query }}". Try clearing the search or picking "All".
      </div>
    </div>

    <!-- Searchable Pros/Cons Settings Encyclopedia (Unified Here!) -->
    <div class="card accent-cyan" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Hardware, Audio, HDR &amp; Kernel Settings Encyclopedia (What It Does • Pros • Cons)</span>
        <input type="text" class="input" v-model="encSearch" placeholder="Filter encyclopedia (HDR, 480Hz, HeSuVi, MPO, 347W, 35mm)..." style="width:280px;padding:5px 10px;" />
      </div>
      <div class="grid-2" style="margin-top:12px;margin-bottom:0;max-height:390px;overflow-y:auto;padding-right:4px;">
        <div v-for="e in filteredEnc" :key="e.id || e.title" class="explain-box" style="margin-top:0;">
          <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:5px;gap:8px;">
            <strong style="color:var(--text-main);font-size:13px;"><span class="badge badge-cyan" style="margin-right:6px;">{{ e.category }}</span>{{ e.title }}</strong>
            <button class="btn btn-sm btn-cyan" style="padding:2px 8px;" @click="switchTab(e.targetTab)">Open →</button>
          </div>
          <div style="margin-bottom:4px;"><strong>Mechanism:</strong> {{ e.whatItDoes }}</div>
          <div style="margin-bottom:3px;"><strong class="pro">Advantages:</strong> {{ e.advantages }}</div>
          <div style="margin-bottom:3px;"><strong class="con">Trade-Offs:</strong> {{ e.disadvantages }}</div>
          <div><strong class="rec">Recommended:</strong> {{ e.recommendedForYou }}</div>
        </div>
      </div>
    </div>

    <!-- Hotkeys & Controller Chords Reference -->
    <div class="card accent-cyan" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Keyboard Hotkeys &amp; Controller Chords</span>
        <span class="badge badge-emerald">Active globally while Control Center runs in tray</span>
      </div>
      <div style="overflow-x:auto;">
        <table class="data-table">
          <thead>
            <tr>
              <th>Shortcut / Chord</th>
              <th>Scope</th>
              <th>What It Does</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="hk in HOTKEYS_AND_CHORDS" :key="hk.input">
              <td><code>{{ hk.input }}</code></td>
              <td><span class="badge badge-cyan">{{ hk.scope }}</span></td>
              <td style="white-space:normal;">{{ hk.action }}</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Dual-Axis 11-Color Design System Reference -->
    <div class="card accent-cyan">
      <div class="card-title">
        <span>Dual-Axis 11-Color Design System (State × Domain)</span>
        <span class="badge badge-cyan">Oklab AA-Tuned</span>
      </div>
      <div style="font-size:11px;font-weight:700;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.5px;margin-bottom:5px;">Axis A — State, Safety &amp; Core Control (overrides Domain)</div>
      <div class="color-legend-grid" style="margin-bottom:10px;">
        <div class="color-legend-item emerald"><div style="font-weight:700;color:var(--text-emerald);font-size:12px;">Emerald — Live &amp; Commit</div><div style="font-size:11px;color:var(--text-muted);">ON/Running, Play, Start, Save, Apply, Install, MC 75+.</div></div>
        <div class="color-legend-item amber"><div style="font-weight:700;color:var(--text-amber);font-size:12px;">Amber (Dashed) — Undo &amp; Caution</div><div style="font-size:11px;color:var(--text-muted);">Undo/Restore/Revert, Backups, optional warnings, Mid 50–74.</div></div>
        <div class="color-legend-item rose"><div style="font-weight:700;color:var(--text-crimson);font-size:12px;">Crimson — Stop, Delete &amp; Error</div><div style="font-size:11px;color:var(--text-muted);">Stop, Mute, Delete, Uninstall, Quit, Errors, Cons, Alerts.</div></div>
        <div class="color-legend-item"><div style="font-weight:700;color:var(--text-sky);font-size:12px;">Sky Blue — System &amp; Displays</div><div style="font-size:11px;color:var(--text-muted);">OS controls, Displays, Devices, Gamepads, Solo, Info.</div></div>
      </div>
      <div style="font-size:11px;font-weight:700;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.5px;margin-bottom:5px;">Axis B — Permanent Domain Identity</div>
      <div class="color-legend-grid">
        <div class="color-legend-item copper"><div style="font-weight:700;color:var(--text-copper);font-size:12px;">Copper — Hardware &amp; Perf</div><div style="font-size:11px;color:var(--text-muted);">GPU OC, CapFrameX, Benchmarks, CrewChief, HDD load.</div></div>
        <div class="color-legend-item gold"><div style="font-weight:700;color:var(--text-gold);font-size:12px;">Gold — Cinema &amp; 4K HDR</div><div style="font-size:11px;color:var(--text-muted);">Film Theater, HDR/DoVi, IMDb, MPC-HC, Kodi.</div></div>
        <div class="color-legend-item lime"><div style="font-weight:700;color:var(--text-lime);font-size:12px;">Lime — Mods &amp; Patches</div><div style="font-size:11px;color:var(--text-muted);">Vortex, RenoDX, FSR 4, DXVK, Co-Op Mods, Zero-Blur.</div></div>
        <div class="color-legend-item teal"><div style="font-weight:700;color:var(--text-teal);font-size:12px;">Teal — Audio, Voice &amp; Mic</div><div style="font-size:11px;color:var(--text-muted);">Output Mirror, Mic Mix, Realtek, HeSuVi, EqAPO, RNNoise.</div></div>
        <div class="color-legend-item indigo"><div style="font-weight:700;color:var(--text-indigo);font-size:12px;">Indigo — Music, Cloud &amp; Discovery</div><div style="font-size:11px;color:var(--text-muted);">Qobuz/OSTs, Discover, TV Series, Hydra, Downloads.</div></div>
        <div class="color-legend-item purple"><div style="font-weight:700;color:var(--text-violet);font-size:12px;">Violet — AI, ML &amp; Taste Brain</div><div style="font-size:11px;color:var(--text-muted);">Brain/Stats, ML Labs, Ask AI, Llama.cpp, Match %.</div></div>
        <div class="color-legend-item pink"><div style="font-weight:700;color:var(--text-pink);font-size:12px;">Pink — Couple, Co-Op &amp; Love</div><div style="font-size:11px;color:var(--text-muted);">Co-Op Lounge, Split-Screen, Roulette, Love/Hearts.</div></div>
      </div>
    </div>
  </section>
</template>
