<script setup>
import { ref, computed, onMounted, onBeforeUnmount, watch } from 'vue';
import BreezeIcon from './BreezeIcon.vue';
import { api, notify } from '../stores/appStore';
import { startVisibilityAwarePoll } from '../utils/visibilityPoll';
import {
  ADVISORY_CATEGORIES,
  ADVISORY_MODES,
  cycleFacetValue,
  getFacetPillState,
  toggleFacetMode,
  countActiveFilters,
  computeFacetCounts,
  computeFacetCountsAsync
} from '../utils/facetEngine';

const props = defineProps({
  schema: { type: Object, required: true },
  items: { type: Array, default: () => [] },
  state: { type: Object, required: true },
  totalFiltered: { type: Number, default: 0 },
  hydrateBusy: { type: Boolean, default: false },
  showHydrate: { type: Boolean, default: false },
  showEnrich: { type: Boolean, default: false },
  externalActiveCount: { type: Number, default: 0 },
  defaultSort: { type: String, default: '' },
  defaultSortDir: { type: String, default: '' }
});

const emit = defineEmits(['reset', 'hydrate', 'enriched', 'changed']);

const drawerOpen = ref(false);
const showDslHelp = ref(false);
const groupSearch = ref({});
const expandedGroups = ref({});
const presets = ref([]);
const presetName = ref('');
const saveModalOpen = ref(false);

// Live background enrichment state
const enrichStatus = ref(null);
let enrichTimer = null;

const activeCount = computed(() => countActiveFilters(props.state));
const totalActiveCount = computed(() => activeCount.value + (Number(props.externalActiveCount) || 0));
const hasCustomSort = computed(() =>
  Boolean((props.defaultSort && props.state.sort && props.state.sort !== props.defaultSort) ||
          (props.defaultSortDir && props.state.sortDir && props.state.sortDir !== props.defaultSortDir))
);
const canClearAll = computed(() => totalActiveCount.value > 0 || hasCustomSort.value);
const workerFacetCounts = ref(null);

watch(
  () => [drawerOpen.value, props.items, props.schema, props.state?.query, JSON.stringify(props.state?.facets || {}), JSON.stringify(props.state?.ranges || {}), JSON.stringify(props.state?.advisories || {}), props.state?.hideUnknownAdvisory],
  async ([isOpen]) => {
    if (!isOpen || (props.items?.length || 0) < 1500) {
      workerFacetCounts.value = null;
      return;
    }
    workerFacetCounts.value = await computeFacetCountsAsync(props.items, props.schema, props.state);
  },
  { immediate: true }
);

const facetCounts = computed(() => {
  if (!drawerOpen.value) return {};
  if ((props.items?.length || 0) >= 1500) {
    return workerFacetCounts.value || computeFacetCounts(props.items, props.schema, props.state);
  }
  return computeFacetCounts(props.items, props.schema, props.state);
});

const activeChips = computed(() => {
  const chips = [];
  for (const fDef of props.schema.facets || []) {
    const grp = props.state.facets?.[fDef.key];
    if (!grp) continue;
    for (const v of grp.include || []) chips.push({ kind: 'inc', group: fDef.key, groupLabel: fDef.label, value: v });
    for (const v of grp.exclude || []) chips.push({ kind: 'exc', group: fDef.key, groupLabel: fDef.label, value: v });
  }
  for (const rDef of props.schema.ranges || []) {
    const rg = props.state.ranges?.[rDef.key];
    if (!rg) continue;
    const hasMin = rg.min !== null && rg.min !== '' && rg.min !== undefined;
    const hasMax = rg.max !== null && rg.max !== '' && rg.max !== undefined;
    if (hasMin || hasMax) {
      chips.push({
        kind: 'range',
        key: rDef.key,
        label: `${rDef.label}: ${hasMin ? rg.min : 'any'} – ${hasMax ? rg.max : 'any'}`
      });
    }
  }
  for (const cat of ADVISORY_CATEGORIES) {
    const m = props.state.advisories?.[cat.key];
    if (m && m !== 'any') {
      const mLabel = ADVISORY_MODES.find(x => x.value === m)?.label || m;
      chips.push({ kind: 'adv', key: cat.key, label: `${cat.short}: ${mLabel}` });
    }
  }
  return chips;
});

function ensureGroup(key) {
  if (!props.state.facets) props.state.facets = {};
  if (!props.state.facets[key]) props.state.facets[key] = { mode: 'or', include: [], exclude: [] };
  return props.state.facets[key];
}

function ensureRange(key) {
  if (!props.state.ranges) props.state.ranges = {};
  if (!props.state.ranges[key]) props.state.ranges[key] = { min: null, max: null };
  return props.state.ranges[key];
}

function visibleOptions(fDef) {
  const all = facetCounts.value[fDef.key] || [];
  const q = String(groupSearch.value[fDef.key] || '').trim().toLowerCase();
  const filtered = q ? all.filter(x => x.value.toLowerCase().includes(q)) : all;
  const max = fDef.maxVisible || 16;
  if (expandedGroups.value[fDef.key] || q) return filtered;
  // Always keep selected values visible
  const picked = filtered.filter(x => getFacetPillState(props.state, fDef.key, x.value) !== 0);
  const rest = filtered.filter(x => getFacetPillState(props.state, fDef.key, x.value) === 0).slice(0, Math.max(0, max - picked.length));
  return [...picked, ...rest];
}

function hiddenOptionCount(fDef) {
  const all = facetCounts.value[fDef.key] || [];
  const q = String(groupSearch.value[fDef.key] || '').trim().toLowerCase();
  if (q || expandedGroups.value[fDef.key]) return 0;
  return Math.max(0, all.length - visibleOptions(fDef).length);
}

function onCycle(fDef, val) {
  cycleFacetValue(props.state, fDef.key, val);
  emit('changed');
}

function onToggleMode(key) {
  toggleFacetMode(props.state, key);
  emit('changed');
}

function removeChip(chip) {
  if (chip.kind === 'inc' || chip.kind === 'exc') {
    const grp = ensureGroup(chip.group);
    const list = chip.kind === 'inc' ? grp.include : grp.exclude;
    const idx = list.indexOf(chip.value);
    if (idx !== -1) list.splice(idx, 1);
  } else if (chip.kind === 'range') {
    props.state.ranges[chip.key] = { min: null, max: null };
  } else if (chip.kind === 'adv') {
    props.state.advisories[chip.key] = 'any';
  }
  emit('changed');
}

function setAdvisory(catKey, mode) {
  if (!props.state.advisories) props.state.advisories = {};
  props.state.advisories[catKey] = mode;
  emit('changed');
}

function resetAll() {
  props.state.query = '';
  props.state.facets = {};
  props.state.ranges = {};
  props.state.advisories = {};
  props.state.hideUnknownAdvisory = false;
  if (props.defaultSort) props.state.sort = props.defaultSort;
  if (props.defaultSortDir) props.state.sortDir = props.defaultSortDir;
  groupSearch.value = {};
  emit('reset');
  emit('changed');
}

const currentSortDef = computed(() =>
  (props.schema.sorts || []).find(s => s.key === props.state.sort) || null
);

const effectiveSortDir = computed(() =>
  currentSortDef.value?.forceDir || props.state.sortDir || currentSortDef.value?.defaultDir || 'desc'
);

const sortDirLabel = computed(() => {
  const k = String(props.state.sort || '');
  const asc = effectiveSortDir.value === 'asc';
  const def = currentSortDef.value;
  if (def?.type === 'string' || ['title', 'name', 'artist', 'album', 'game'].includes(k)) {
    return asc ? 'A–Z' : 'Z–A';
  }
  if (k === 'year' || k === 'year_asc') {
    return asc ? 'Oldest' : 'Newest';
  }
  if (['recent', 'downloaded', 'date_added'].includes(k)) {
    return asc ? 'Oldest' : 'Latest';
  }
  if (['runtime', 'estHours', 'duration', 'tracks', 'eps'].includes(k)) {
    return asc ? 'Shortest' : 'Longest';
  }
  if (k === 'size') {
    return asc ? 'Smallest' : 'Largest';
  }
  return asc ? 'Lowest' : 'Highest';
});

function onSortChanged() {
  const def = currentSortDef.value;
  if (def?.forceDir) {
    props.state.sortDir = def.forceDir;
  } else if (def?.defaultDir) {
    props.state.sortDir = def.defaultDir;
  } else if (def?.type === 'string') {
    props.state.sortDir = 'asc';
  } else {
    props.state.sortDir = 'desc';
  }
  emit('changed', { kind: 'sort' });
}

function toggleSortDir() {
  if (props.state.sort === 'year_asc') {
    const hasYear = (props.schema.sorts || []).some(s => s.key === 'year');
    if (hasYear) props.state.sort = 'year';
    props.state.sortDir = 'desc';
  } else {
    props.state.sortDir = effectiveSortDir.value === 'asc' ? 'desc' : 'asc';
  }
  emit('changed', { kind: 'sort' });
}

function triggerShuffle() {
  props.state.sort = 'random';
  props.state.shuffleSeed = Math.floor(Math.random() * 1000000) + 1;
  emit('changed');
}

// Presets ("Smart Collections")
async function loadPresets() {
  try {
    const r = await api(`/api/metadata/presets?scope=${encodeURIComponent(props.schema.scope)}`);
    if (r?.ok) presets.value = r.presets || [];
  } catch {}
}

async function savePreset() {
  const nm = presetName.value.trim();
  if (!nm) return;
  const r = await api('/api/metadata/presets', {
    action: 'save',
    name: nm,
    scope: props.schema.scope,
    state: JSON.parse(JSON.stringify(props.state))
  });
  if (r?.ok) {
    presets.value = r.presets || [];
    presetName.value = '';
    saveModalOpen.value = false;
    notify(r.message || 'Preset saved!');
  } else {
    notify(r?.message || 'Failed to save preset.', true);
  }
}

function applyPreset(p) {
  if (!p?.state) return;
  props.state.query = p.state.query || '';
  props.state.facets = JSON.parse(JSON.stringify(p.state.facets || {}));
  props.state.ranges = JSON.parse(JSON.stringify(p.state.ranges || {}));
  props.state.advisories = JSON.parse(JSON.stringify(p.state.advisories || {}));
  props.state.hideUnknownAdvisory = Boolean(p.state.hideUnknownAdvisory);
  if (p.state.sort) props.state.sort = p.state.sort;
  if (p.state.sortDir) props.state.sortDir = p.state.sortDir;
  notify(`Applied preset: ${p.name}`);
  emit('changed');
}

async function deletePreset(id) {
  const r = await api('/api/metadata/presets', { action: 'delete', id });
  if (r?.ok) {
    presets.value = (r.presets || []).filter(x => x.scope === props.schema.scope);
    notify('Preset removed.');
  }
}

// Background enrichment status polling
async function refreshEnrichStatus() {
  if (!props.showEnrich) return;
  try {
    const r = await api('/api/metadata/status');
    if (r?.ok) {
      const prevRunning = enrichStatus.value?.running;
      enrichStatus.value = r;
      if (prevRunning && !r.running) emit('enriched');
    }
  } catch {}
}

const enrichBadgeText = computed(() => {
  const st = enrichStatus.value;
  if (!st) return 'Enrich Ratings & Tags';
  if (st.running) return `${st.currentDomain}: ${st.done}/${st.goal || '?'}`;
  const dom = props.schema.enrichDomain;
  const info = st.domains?.[dom];
  if (!info) return 'Enrich Ratings & Tags';
  if (dom === 'films') return `PG/Certs ${info.withParentsGuide}/${info.total}`;
  if (dom === 'games') return `Age/Tags ${info.withAgeRating}/${info.total}`;
  if (dom === 'tv') return `TV PG ${info.enriched}/${Math.max(info.total, info.cachedEntries)}`;
  return `Audio ${info.enriched} cached`;
});

async function startEnrich() {
  const dom = props.schema.enrichDomain || 'all';
  const r = await api('/api/metadata/enrich/start', { domain: dom });
  if (r?.ok) {
    notify(r.message || `Started ${dom} enrichment!`);
    await refreshEnrichStatus();
    if (!enrichTimer) {
      enrichTimer = startVisibilityAwarePoll(() => {
        if (enrichStatus.value?.running) return refreshEnrichStatus();
      }, 2500);
    }
  } else {
    notify(r?.message || 'Could not start enrichment.', true);
  }
}

async function stopEnrich() {
  const r = await api('/api/metadata/enrich/stop', {});
  notify(r?.message || 'Stopping enrichment...');
  await refreshEnrichStatus();
}

watch(() => props.schema.scope, loadPresets);

onMounted(() => {
  loadPresets();
  if (props.showEnrich) {
    refreshEnrichStatus();
    enrichTimer = startVisibilityAwarePoll(() => {
      if (enrichStatus.value?.running) return refreshEnrichStatus();
    }, 3000);
  }
});

onBeforeUnmount(() => {
  enrichTimer?.stop();
  enrichTimer = null;
});
</script>

<template>
  <div class="ufb-shell">
    <!-- Top Compact Search + Sort + Drawer Toggle Bar -->
    <div class="ufb-topbar">
      <div class="ufb-search-wrap">
        <BreezeIcon name="search" :size="14" class="ufb-search-ico" />
        <input
          type="text"
          class="input ufb-search-input"
          v-model="state.query"
          :placeholder="schema.searchPlaceholder || 'Search...'"
          @input="emit('changed')"
        />
        <button v-if="state.query" class="ufb-icon-btn btn-cyan" title="Clear search" @click="state.query = ''; emit('changed')">
          <BreezeIcon name="x" :size="12" />
        </button>
        <button class="ufb-icon-btn cyan" :class="{ active: showDslHelp }" title="Search syntax & examples" @click="showDslHelp = !showDslHelp">
          <BreezeIcon name="info" :size="13" />
        </button>
      </div>

      <div class="ufb-controls">
        <select class="select ufb-sort-sel" v-model="state.sort" @change="onSortChanged" title="Sort results">
          <option v-for="s in schema.sorts || []" :key="s.key" :value="s.key">Sort: {{ s.label }}</option>
        </select>
        <button
          v-if="state.sort !== 'random'"
          class="btn btn-sm btn-cyan"
          :title="effectiveSortDir === 'asc' ? `Sorted ${sortDirLabel} First (click to reverse)` : `Sorted ${sortDirLabel} First (click to reverse)`"
          @click="toggleSortDir"
        >
          <BreezeIcon :name="effectiveSortDir === 'asc' ? 'arrow-up' : 'arrow-down'" :size="13" />
          <span style="margin-left:3px;font-size:11px;font-weight:700;">{{ sortDirLabel }}</span>
        </button>
        <button class="btn btn-sm btn-violet" title="Random shuffle from filtered items" @click="triggerShuffle">
          <BreezeIcon name="shuffle" :size="13" />
        </button>

        <button class="btn btn-sm btn-indigo" :class="drawerOpen || activeCount > 0 ? 'tab-active' : 'tab-idle'" @click="drawerOpen = !drawerOpen">
          <BreezeIcon name="sliders" :size="13" />
          <span>Filters</span>
          <span v-if="activeCount > 0" class="ufb-count-pill">{{ activeCount }}</span>
        </button>

        <button
          type="button"
          class="btn btn-sm btn-amber"
          :class="canClearAll ? 'tab-active' : 'tab-idle'"
          :disabled="!canClearAll"
          title="Clear all active search queries, dropdowns, chips, and facet filters on this page"
          @click="resetAll"
        >
          <BreezeIcon name="x" :size="12" />
          <span>Clear All Filters</span>
          <span v-if="totalActiveCount > 0" class="ufb-count-pill">{{ totalActiveCount }}</span>
        </button>

        <button v-if="showHydrate" class="btn btn-sm btn-teal" :disabled="hydrateBusy" @click="emit('hydrate')" title="Pull live IMDb Parents Guide / Age Ratings / Steam Tags / Explicit flags for visible cards">
          <BreezeIcon name="sparkles" :size="13" />
          <span>{{ hydrateBusy ? 'Hydrating...' : 'Hydrate Page' }}</span>
        </button>

        <template v-if="showEnrich">
          <button
            v-if="enrichStatus?.running"
            class="btn btn-sm btn-rose"
            @click="stopEnrich"
            :title="enrichStatus.currentItem || 'Stop background enrichment'"
          >
            <BreezeIcon name="square" :size="11" />
            <span>Stop ({{ enrichStatus.done }}/{{ enrichStatus.goal || '?' }})</span>
          </button>
          <button
            v-else
            class="btn btn-sm btn-emerald"
            @click="startEnrich"
            title="Keyless background enrichment for age ratings, Parents Guide, keywords, Steam tags, Deck status & audio tags"
          >
            <BreezeIcon name="database" :size="13" />
            <span>{{ enrichBadgeText }}</span>
          </button>
        </template>
      </div>
    </div>

    <!-- Inline DSL Help Strip -->
    <div v-if="showDslHelp" class="ufb-dsl-help">
      <strong>Power Search Syntax:</strong>
      <span>{{ schema.dslHint }}</span>
      <span class="ufb-dsl-legend">
        Tri-state pills: click once for <strong class="ufb-t-inc">+ Include</strong>, twice for <strong class="ufb-t-exc">− Exclude</strong>, thrice to clear.
      </span>
    </div>

    <!-- Active Filter Chips + Saved Smart Presets Strip -->
    <div v-if="activeChips.length || totalActiveCount > 0 || presets.length || drawerOpen" class="ufb-active-strip">
      <div class="ufb-active-left">
        <span class="ufb-result-num"><strong>{{ totalFiltered }}</strong> of {{ items.length }}</span>
        <button
          v-for="chip in activeChips"
          :key="chip.kind + (chip.group || chip.key) + (chip.value || '')"
          class="ufb-active-chip"
          :class="'is-' + chip.kind"
          @click="removeChip(chip)"
          title="Click to remove filter"
        >
          <span v-if="chip.kind === 'inc'">+ {{ chip.value }}</span>
          <span v-else-if="chip.kind === 'exc'">− {{ chip.value }}</span>
          <span v-else>{{ chip.label }}</span>
          <BreezeIcon name="x" :size="10" />
        </button>
        <button v-if="canClearAll" class="btn btn-sm btn-amber" style="padding:2px 8px;font-size:11px;" @click="resetAll">
          Clear All Filters
        </button>
      </div>

      <div class="ufb-presets-right">
        <button
          v-for="p in presets"
          :key="p.id"
          class="ufb-preset-pill indigo"
          @click="applyPreset(p)"
          :title="'Apply saved preset: ' + p.name"
        >
          <BreezeIcon name="bookmark" :size="10" />
          <span>{{ p.name }}</span>
          <span class="ufb-preset-x" @click.stop="deletePreset(p.id)" title="Remove preset"><BreezeIcon name="x" :size="10" /></span>
        </button>
        <button class="btn btn-sm btn-cyan" style="padding:2px 8px;font-size:11px;" @click="saveModalOpen = true" title="Save current filter + sort combination">
          <BreezeIcon name="plus" :size="11" /> Save Preset
        </button>
      </div>
    </div>

    <!-- Collapsible Multi-Facet Drawer -->
    <div v-if="drawerOpen" class="ufb-drawer">
      <!-- 1. IMDb Parents Guide 5-Category Matrix (Movies & TV) -->
      <div v-if="schema.hasAdvisories" class="ufb-section ufb-adv-section">
        <div class="ufb-section-head">
          <span class="ufb-section-title" style="color:var(--text-amber);">Content Advisories (IMDb Parents Guide)</span>
          <label class="ufb-check-inline">
            <input type="checkbox" v-model="state.hideUnknownAdvisory" @change="emit('changed')" />
            <span>Hide titles without advisory data</span>
          </label>
        </div>
        <div class="ufb-adv-grid">
          <div v-for="cat in ADVISORY_CATEGORIES" :key="cat.key" class="ufb-adv-card">
            <div class="ufb-adv-label">{{ cat.label }}</div>
            <div class="ufb-adv-btns">
              <button
                v-for="m in ADVISORY_MODES"
                :key="m.value"
                class="ufb-adv-btn"
                :class="{
                  active: (state.advisories?.[cat.key] || 'any') === m.value,
                  'is-safe': m.value === 'none' || m.value === 'mild',
                  'is-warn': m.value === 'moderate',
                  'is-sev': m.value === 'severe_only'
                }"
                @click="setAdvisory(cat.key, m.value)"
              >
                {{ m.label }}
              </button>
            </div>
          </div>
        </div>
      </div>

      <!-- 2. Numeric Ranges -->
      <div v-if="(schema.ranges || []).length" class="ufb-section">
        <div class="ufb-section-head">
          <span class="ufb-section-title" style="color:var(--text-sky);">Numeric Ranges</span>
        </div>
        <div class="ufb-ranges-grid">
          <div v-for="rDef in schema.ranges" :key="rDef.key" class="ufb-range-box">
            <span class="ufb-range-label">{{ rDef.label }}</span>
            <div class="ufb-range-inputs">
              <input
                type="number"
                class="input ufb-num"
                :step="rDef.step || 1"
                :placeholder="rDef.minHint || 'Min'"
                v-model="ensureRange(rDef.key).min"
                @input="emit('changed')"
              />
              <span class="ufb-dash">–</span>
              <input
                type="number"
                class="input ufb-num"
                :step="rDef.step || 1"
                :placeholder="rDef.maxHint || 'Max'"
                v-model="ensureRange(rDef.key).max"
                @input="emit('changed')"
              />
            </div>
          </div>
        </div>
      </div>

      <!-- 3. Tri-State Facet Groups -->
      <div class="ufb-facets-grid">
        <template v-for="fDef in schema.facets || []" :key="fDef.key">
          <div v-if="(facetCounts[fDef.key] || []).length" class="ufb-facet-group">
            <div class="ufb-group-head">
              <span class="ufb-group-title" :style="{ color: `var(--text-${fDef.hue || 'sky'})` }">{{ fDef.label }}</span>
              <div class="ufb-group-actions">
                <button
                  v-if="(state.facets?.[fDef.key]?.include?.length || 0) >= 2"
                  class="ufb-mode-btn btn-cyan"
                  :title="(state.facets?.[fDef.key]?.mode || 'or') === 'and' ? 'Must match ALL included tags (click for ANY)' : 'Matches ANY included tag (click for ALL)'"
                  @click="onToggleMode(fDef.key)"
                >
                  {{ (state.facets?.[fDef.key]?.mode || 'or').toUpperCase() }}
                </button>
                <input
                  v-if="fDef.searchable || (facetCounts[fDef.key] || []).length > 14"
                  type="text"
                  class="input ufb-mini-search"
                  v-model="groupSearch[fDef.key]"
                  :placeholder="'Filter...'"
                />
              </div>
            </div>
            <div class="ufb-pills">
              <button
                v-for="opt in visibleOptions(fDef)"
                :key="opt.value"
                class="ufb-pill"
                :class="{
                  'is-inc': getFacetPillState(state, fDef.key, opt.value) === 1,
                  'is-exc': getFacetPillState(state, fDef.key, opt.value) === -1,
                  'is-zero': opt.count === 0 && getFacetPillState(state, fDef.key, opt.value) === 0
                }"
                @click="onCycle(fDef, opt.value)"
                :title="getFacetPillState(state, fDef.key, opt.value) === 0 ? 'Click to + Include' : (getFacetPillState(state, fDef.key, opt.value) === 1 ? 'Click to − Exclude' : 'Click to clear')"
              >
                <span v-if="getFacetPillState(state, fDef.key, opt.value) === 1" class="ufb-sign">+</span>
                <span v-else-if="getFacetPillState(state, fDef.key, opt.value) === -1" class="ufb-sign">−</span>
                <span class="ufb-val">{{ opt.value }}</span>
                <span class="ufb-cnt">{{ opt.count }}</span>
              </button>
              <button
                v-if="hiddenOptionCount(fDef) > 0"
                class="ufb-pill ufb-more-pill"
                @click="expandedGroups[fDef.key] = true"
              >
                +{{ hiddenOptionCount(fDef) }} more
              </button>
              <button
                v-else-if="expandedGroups[fDef.key] && (facetCounts[fDef.key] || []).length > (fDef.maxVisible || 16)"
                class="ufb-pill ufb-more-pill"
                @click="expandedGroups[fDef.key] = false"
              >
                Show less
              </button>
            </div>
          </div>
        </template>
      </div>
    </div>

    <!-- Save Preset Modal (Zero native prompt!) -->
    <div v-if="saveModalOpen" class="modal-backdrop" @click.self="saveModalOpen = false" style="z-index:1100;">
      <div class="modal-box" style="max-width:420px;">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
          <strong>Save Smart Filter Preset</strong>
          <button class="btn btn-sm btn-rose" @click="saveModalOpen = false" title="Close"><BreezeIcon name="x" :size="13" /></button>
        </div>
        <p style="font-size:12px;color:var(--text-muted);margin:0 0 10px;">
          Saves all active include/exclude tags, advisory limits, ranges, search query &amp; sort order for {{ schema.domainLabel }}.
        </p>
        <input
          type="text"
          class="input"
          style="width:100%;margin-bottom:12px;"
          v-model="presetName"
          placeholder="e.g. Cozy 4K Date Night, Short Steam Gems..."
          @keydown.enter="savePreset"
        />
        <div class="btn-row" style="justify-content:flex-end;">
          <button class="btn btn-sm btn-rose" @click="saveModalOpen = false">Cancel</button>
          <button class="btn btn-sm btn-emerald" @click="savePreset" :disabled="!presetName.trim()">Save Preset</button>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.ufb-shell {
  background: var(--bg-panel);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 10px 12px;
  margin-bottom: 12px;
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.ufb-topbar {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
}
.ufb-search-wrap {
  flex: 1 1 320px;
  position: relative;
  display: flex;
  align-items: center;
  min-width: 240px;
}
.ufb-search-ico {
  position: absolute;
  left: 10px;
  color: var(--text-dim);
  pointer-events: none;
}
.ufb-search-input {
  width: 100%;
  padding-left: 30px;
  padding-right: 54px;
  font-size: 12.5px;
}
.ufb-icon-btn {
  position: absolute;
  right: 8px;
  background: transparent;
  border: none;
  color: var(--text-dim);
  cursor: pointer;
  padding: 3px;
  display: inline-flex;
  align-items: center;
  border-radius: 4px;
}
.ufb-icon-btn:first-of-type { right: 28px; }
.ufb-icon-btn:last-of-type { right: 6px; }
.ufb-icon-btn:hover, .ufb-icon-btn.active { color: var(--text-sky); background: var(--sky-dim); }

.ufb-controls {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  align-items: center;
}
.ufb-sort-sel { font-size: 12px; padding: 5px 8px; }
.ufb-count-pill {
  background: var(--indigo);
  color: var(--bg-oled);
  border-radius: 999px;
  font-size: 10px;
  font-weight: 700;
  padding: 0 5px;
  margin-left: 2px;
}
.ufb-dsl-help {
  font-size: 11.5px;
  color: var(--text-muted);
  background: var(--surface-row);
  border: 1px solid var(--border);
  border-radius: var(--radius-sm);
  padding: 6px 10px;
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
}
.ufb-dsl-legend { margin-left: auto; color: var(--text-dim); }
.ufb-t-inc { color: var(--text-emerald); }
.ufb-t-exc { color: var(--text-crimson); }

.ufb-active-strip {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  align-items: center;
  justify-content: space-between;
  padding-top: 2px;
}
.ufb-active-left, .ufb-presets-right {
  display: flex;
  flex-wrap: wrap;
  gap: 5px;
  align-items: center;
}
.ufb-result-num { font-size: 11.5px; color: var(--text-muted); margin-right: 4px; }
.ufb-active-chip {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  border-radius: 999px;
  padding: 2px 8px;
  font-size: 11px;
  cursor: pointer;
  border: 1px solid var(--border);
  background: var(--surface-subtle);
  color: var(--text-main);
}
.ufb-active-chip.is-inc { border-color: var(--emerald); background: var(--emerald-dim); color: var(--text-emerald); }
.ufb-active-chip.is-exc { border-color: var(--crimson); background: var(--crimson-dim); color: var(--text-crimson); }
.ufb-active-chip.is-adv { border-color: var(--amber); background: var(--amber-dim); color: var(--text-amber); }
.ufb-active-chip.is-range { border-color: var(--sky); background: var(--sky-dim); color: var(--text-sky); }

.ufb-preset-pill {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  border-radius: 999px;
  padding: 2px 8px;
  font-size: 11px;
  cursor: pointer;
  border: 1px solid var(--border-glow);
  background: var(--bg-card);
  color: var(--text-indigo);
}
.ufb-preset-pill:hover { border-color: var(--indigo); background: var(--indigo-dim); }
.ufb-preset-x { opacity: 0.7; margin-left: 2px; font-weight: 700; }
.ufb-preset-x:hover { color: var(--text-crimson); opacity: 1; }

.ufb-drawer {
  border-top: 1px solid var(--border);
  padding-top: 10px;
  display: flex;
  flex-direction: column;
  gap: 12px;
}
.ufb-section {
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-sm);
  padding: 8px 10px;
}
.ufb-section-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  margin-bottom: 8px;
}
.ufb-section-title { font-size: 11px; font-weight: 700; text-transform: uppercase; letter-spacing: 0.04em; }
.ufb-check-inline { display: inline-flex; align-items: center; gap: 5px; font-size: 11.5px; color: var(--text-muted); cursor: pointer; }

.ufb-adv-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
  gap: 8px;
}
.ufb-adv-card {
  background: var(--bg-card);
  border: 1px solid var(--border);
  border-radius: var(--radius-sm);
  padding: 6px 8px;
}
.ufb-adv-label { font-size: 11.5px; font-weight: 600; color: var(--text-main); margin-bottom: 5px; }
.ufb-adv-btns { display: flex; flex-wrap: wrap; gap: 3px; }
.ufb-adv-btn {
  font-size: 10.5px;
  padding: 2px 6px;
  border-radius: 3px;
  border: 1px solid var(--border);
  background: var(--bg-input);
  color: var(--text-muted);
  cursor: pointer;
}
.ufb-adv-btn.active { background: var(--sky-dim); border-color: var(--sky); color: var(--text-sky); font-weight: 600; }
.ufb-adv-btn.active.is-safe { background: var(--emerald-dim); border-color: var(--emerald); color: var(--text-emerald); }
.ufb-adv-btn.active.is-warn { background: var(--amber-dim); border-color: var(--amber); color: var(--text-amber); }
.ufb-adv-btn.active.is-sev { background: var(--crimson-dim); border-color: var(--crimson); color: var(--text-crimson); }

.ufb-ranges-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(175px, 1fr));
  gap: 8px;
}
.ufb-range-box { display: flex; flex-direction: column; gap: 3px; }
.ufb-range-label { font-size: 11px; color: var(--text-muted); }
.ufb-range-inputs { display: flex; align-items: center; gap: 4px; }
.ufb-num { width: 100%; padding: 3px 6px; font-size: 11.5px; min-width: 0; }
.ufb-dash { color: var(--text-dim); font-size: 11px; }

.ufb-facets-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(300px, 1fr));
  gap: 10px;
}
.ufb-facet-group {
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-sm);
  padding: 8px 10px;
}
.ufb-group-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 6px;
  margin-bottom: 6px;
  flex-wrap: wrap;
}
.ufb-group-title { font-size: 11px; font-weight: 700; text-transform: uppercase; letter-spacing: 0.04em; }
.ufb-group-actions { display: flex; align-items: center; gap: 4px; }
.ufb-mode-btn {
  font-size: 10px;
  font-weight: 700;
  padding: 1px 6px;
  border-radius: 3px;
  border: 1px solid var(--indigo);
  background: var(--indigo-dim);
  color: var(--text-indigo);
  cursor: pointer;
}
.ufb-mini-search { font-size: 11px; padding: 2px 6px; width: 120px; }

.ufb-pills { display: flex; flex-wrap: wrap; gap: 4px; }
.ufb-pill {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 2px 7px;
  border-radius: 999px;
  border: 1px solid var(--border);
  background: var(--bg-card);
  color: var(--text-muted);
  font-size: 11px;
  cursor: pointer;
  transition: border-color 0.12s, background 0.12s;
}
.ufb-pill:hover { border-color: var(--border-glow); color: var(--text-main); }
.ufb-pill.is-inc { border-color: var(--emerald); background: var(--emerald-dim); color: var(--text-emerald); font-weight: 600; }
.ufb-pill.is-exc { border-color: var(--crimson); background: var(--crimson-dim); color: var(--text-crimson); text-decoration: line-through; }
.ufb-pill.is-zero { opacity: 0.42; }
.ufb-sign { font-weight: 800; }
.ufb-cnt { font-size: 10px; opacity: 0.72; }
.ufb-more-pill { border-style: dashed; color: var(--text-sky); }
</style>
