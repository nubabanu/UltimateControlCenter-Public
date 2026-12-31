<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { store, api, notify, switchTab, navigateToFeature } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';
import { TOOLS_CATALOG } from '../data/toolsCatalog';
import { NAV_TAB_TIPS } from '../data/hoverInfoCatalog';
import { useViewPref } from '../utils/viewPrefs';
import { t, uiLang } from '../composables/useI18n';

const hiddenNavTabs = useViewPref('layout', 'hiddenNavTabs', []);
const customNavOrder = useViewPref('layout', 'customNavOrder', []);

// Live configurable Sidebar Shortcuts state (persisted across restarts)
const omniboxSearchKey = useViewPref('shortcuts', 'omniboxSearchKey', 'Ctrl+K');
const gamepadTabMode = useViewPref('shortcuts', 'gamepadTabMode', 'LB/RB');
const pinnedSidebarShortcutIds = useViewPref('shortcuts', 'sidebarPinnedIds', [
  'local_search',
  'toggle_app',
  'toggle_overlay',
  'toggle_rec',
  'local_gamepad',
  'toggle_tv'
]);

const globalShortcuts = ref([]);
const shortcutStatuses = ref([]);
const shortcutsPopoverOpen = ref(false);
const capturingId = ref(''); // shortcut id currently listening for key press
const savingShortcut = ref(false);

const SHORT_NAMES = {
  local_search: 'Search',
  local_gamepad: 'Gamepad',
  toggle_app: 'Tray',
  toggle_overlay: 'OSD',
  cycle_overlay: 'OSD Mode',
  toggle_rec: 'Rec',
  drop_marker: 'Replay',
  benchmark_60s: '60s Bench',
  toggle_tv: 'Display',
  dual_mode: '480Hz',
  voice_copilot: 'Voice AI',
  toggle_notes: 'Notes',
  lock_notes: 'Lock Note',
  hdr_shot: 'HDR Shot',
  oled_cross: 'Crosshair',
  oled_shadow: 'Shadow',
  audio_solo: 'Audio 1',
  audio_dual: 'Audio 2',
  audio_spk: 'Audio 3',
  audio_all: 'Audio 4'
};

const addedGamesCount = computed(() => (store.savedLibrary || []).filter(x => x.domain === 'game').length);
const gameTotalCount = computed(() => (store.games.length + addedGamesCount.value) || '--');
const ostCount = computed(() => store.musicOverview?.ostLibrary?.albumCount || 0);
const localAlbumCount = computed(() => store.universalMusicLibrary?.albums?.length || 0);
const musicBadge = computed(() => {
  const total = ostCount.value + localAlbumCount.value;
  return total > 0 ? total : '--';
});
const collectionsCount = computed(() => (store.collectionsData?.collections || []).length);
const filmCount = computed(() => store.films.length + (store.savedLibrary || []).filter(x => x.domain === 'film').length || '--');
const addedTvCount = computed(() => (store.savedLibrary || []).filter(x => x.domain === 'tv').length);
const tvBadge = computed(() => {
  const total = (store.tvSeries || []).length + addedTvCount.value;
  return total > 0 ? total : undefined;
});
const perfBadge = computed(() => {
  if (store.perfBadgeCount === null || store.perfBadgeCount === undefined) return undefined;
  return store.perfBadgeCount > 0 ? store.perfBadgeCount : undefined;
});
const doctorBadge = computed(() => {
  const n = Number(store.doctorFaultCount || 0);
  return n > 0 ? n : undefined;
});
const quickBadge = computed(() => {
  const m = store.quickHub?.counts?.thisMonth;
  if (!m) return undefined;
  const sum = (m.games || 0) + (m.films || 0) + (m.tv || 0) + (m.music || 0);
  return sum > 0 ? sum : undefined;
});

async function loadLiveShortcuts() {
  try {
    const r = await api('/api/watchers/shortcuts');
    if (r?.ok) {
      globalShortcuts.value = r.shortcuts || [];
      shortcutStatuses.value = r.statuses || [];
    }
  } catch {}
}

onMounted(async () => {
  loadLiveShortcuts();
  window.addEventListener('keydown', onCaptureKeyDown, true);
  window.addEventListener('ucc-shortcuts-updated', loadLiveShortcuts);

  if (!store.launchersData) {
    setTimeout(async () => {
      try {
        const r = await api('/api/launchers/all');
        if (r?.ok) store.launchersData = r;
      } catch {}
    }, 3500);
  }
});

onUnmounted(() => {
  window.__uccCapturingShortcut = false;
  window.removeEventListener('keydown', onCaptureKeyDown, true);
  window.removeEventListener('ucc-shortcuts-updated', loadLiveShortcuts);
});

// Unified list combining in-app shortcuts (Search, Gamepad) + Win32 global hotkeys
const allShortcutEntries = computed(() => {
  const statusMap = new Map((shortcutStatuses.value || []).map(s => [s.id, s]));
  const list = [
    {
      id: 'local_search',
      shortLabel: 'Search',
      fullLabel: 'Omnibox Global Search',
      hotkey: omniboxSearchKey.value || 'Ctrl+K',
      enabled: (omniboxSearchKey.value || 'Ctrl+K') !== 'Off',
      kind: 'local_key',
      conflict: false
    },
    {
      id: 'local_gamepad',
      shortLabel: 'Gamepad',
      fullLabel: 'Controller Tab Switcher',
      hotkey: gamepadTabMode.value || 'LB/RB',
      enabled: (gamepadTabMode.value || 'LB/RB') !== 'Off',
      kind: 'gamepad_mode',
      conflict: false
    }
  ];

  const defaultsIfNotLoadedYet = [
    { id: 'toggle_app', label: 'Show / Hide Control Center', hotkey: 'Ctrl+Shift+Space', enabled: true },
    { id: 'toggle_overlay', label: 'Toggle Performance Overlay', hotkey: 'Ctrl+Alt+O', enabled: true },
    { id: 'toggle_rec', label: 'Start / Stop Game Recording', hotkey: 'Ctrl+Alt+R', enabled: true },
    { id: 'toggle_tv', label: 'Toggle Desk <-> TV Display', hotkey: 'Ctrl+Alt+T', enabled: true }
  ];

  const src = globalShortcuts.value.length ? globalShortcuts.value : defaultsIfNotLoadedYet;
  for (const sc of src) {
    const st = statusMap.get(sc.id) || {};
    list.push({
      id: sc.id,
      shortLabel: SHORT_NAMES[sc.id] || sc.label?.split(':')[0]?.slice(0, 11) || sc.id,
      fullLabel: sc.label || sc.id,
      hotkey: sc.hotkey || 'Unbound',
      enabled: sc.enabled !== false,
      kind: 'win32',
      conflict: !!(sc.enabled !== false && st.errorCode === 1409),
      raw: sc
    });
  }
  return list;
});

const pinnedShortcutEntries = computed(() => {
  const pinned = Array.isArray(pinnedSidebarShortcutIds.value) ? pinnedSidebarShortcutIds.value : [];
  const byId = new Map(allShortcutEntries.value.map(e => [e.id, e]));
  const out = [];
  for (const id of pinned) {
    if (byId.has(id)) out.push(byId.get(id));
  }
  return out;
});

function isPinnedInSidebar(id) {
  const arr = Array.isArray(pinnedSidebarShortcutIds.value) ? pinnedSidebarShortcutIds.value : [];
  return arr.includes(id);
}

function togglePinInSidebar(id) {
  const cur = Array.isArray(pinnedSidebarShortcutIds.value) ? [...pinnedSidebarShortcutIds.value] : [];
  const idx = cur.indexOf(id);
  if (idx >= 0) cur.splice(idx, 1);
  else cur.push(id);
  pinnedSidebarShortcutIds.value = cur;
}

function eventToCombo(e) {
  const code = e.code || '';
  const key = e.key || '';
  if (['Control', 'Alt', 'Shift', 'Meta', 'OS'].includes(key)) return null;
  let k;
  if (/^Key([A-Z])$/.test(code)) k = code.slice(3);
  else if (/^Digit([0-9])$/.test(code)) k = code.slice(5);
  else if (/^F([1-9]|1[0-9]|2[0-4])$/.test(code)) k = code;
  else if (/^Numpad([0-9])$/.test(code)) k = code;
  else if (code === 'Space') k = 'Space';
  else if (code === 'Tab') k = 'Tab';
  else if (code === 'Enter') k = 'Enter';
  else if (code === 'Backspace') k = 'Backspace';
  else if (['Insert', 'Delete', 'Home', 'End', 'PageUp', 'PageDown', 'Pause', 'Minus', 'Equal', 'BracketLeft', 'BracketRight', 'Semicolon', 'Quote', 'Comma', 'Period', 'Slash', 'Backslash', 'Backquote'].includes(code)) k = code;
  else if (code === 'ArrowUp') k = 'Up';
  else if (code === 'ArrowDown') k = 'Down';
  else if (code === 'ArrowLeft') k = 'Left';
  else if (code === 'ArrowRight') k = 'Right';
  else return null;

  const mods = [];
  if (e.ctrlKey) mods.push('Ctrl');
  if (e.altKey) mods.push('Alt');
  if (e.shiftKey) mods.push('Shift');
  if (e.metaKey) mods.push('Win');
  if (!mods.length && !/^F\d+$/.test(k)) return null;
  return [...mods, k].join('+');
}

function beginRebindOrCycle(entry) {
  if (entry.kind === 'gamepad_mode') {
    const modes = ['LB/RB', 'LT/RT', 'Off'];
    const cur = modes.indexOf(gamepadTabMode.value || 'LB/RB');
    const next = modes[(cur + 1) % modes.length];
    gamepadTabMode.value = next;
    notify(`Gamepad Tab Switcher -> ${next}`);
    return;
  }
  if (capturingId.value === entry.id) {
    stopCapture();
    return;
  }
  capturingId.value = entry.id;
  window.__uccCapturingShortcut = true;
}

function stopCapture() {
  capturingId.value = '';
  window.__uccCapturingShortcut = false;
}

async function onCaptureKeyDown(e) {
  if (!capturingId.value) return;
  e.preventDefault();
  e.stopPropagation();

  if (e.key === 'Escape' && !e.ctrlKey && !e.altKey && !e.shiftKey) {
    stopCapture();
    return;
  }

  const combo = eventToCombo(e);
  if (!combo) return;

  const targetId = capturingId.value;
  stopCapture();

  if (targetId === 'local_search') {
    omniboxSearchKey.value = combo;
    notify(`Rebound Search shortcut to ${combo}!`);
    return;
  }

  // Probe Win32 conflict first, then persist live!
  savingShortcut.value = true;
  try {
    const probe = await api('/api/watchers/shortcuts/probe', { hotkey: combo, ignoreId: targetId });
    if (probe && probe.available === false) {
      notify(probe.message || `${combo} is already in use by another app or shortcut.`, true);
      return;
    }
    const nextList = globalShortcuts.value.map(sc =>
      sc.id === targetId ? { ...sc, hotkey: combo, enabled: true } : sc
    );
    const r = await api('/api/watchers/shortcuts', { shortcuts: nextList });
    if (r?.ok) {
      globalShortcuts.value = r.shortcuts || [];
      shortcutStatuses.value = r.statuses || [];
      window.dispatchEvent(new CustomEvent('ucc-shortcuts-updated'));
      const label = SHORT_NAMES[targetId] || targetId;
      notify(`Rebound ${label} to ${combo} live!`);
    } else {
      notify(r?.message || 'Failed to update shortcut.', true);
    }
  } catch (err) {
    notify(`Shortcut save error: ${err?.message || err}`, true);
  } finally {
    savingShortcut.value = false;
  }
}

async function toggleEntryEnabled(entry) {
  if (entry.kind === 'local_key') {
    omniboxSearchKey.value = entry.enabled ? 'Off' : 'Ctrl+K';
    return;
  }
  if (entry.kind === 'gamepad_mode') {
    gamepadTabMode.value = entry.enabled ? 'Off' : 'LB/RB';
    return;
  }
  savingShortcut.value = true;
  try {
    const nextList = globalShortcuts.value.map(sc =>
      sc.id === entry.id ? { ...sc, enabled: !entry.enabled } : sc
    );
    const r = await api('/api/watchers/shortcuts', { shortcuts: nextList });
    if (r?.ok) {
      globalShortcuts.value = r.shortcuts || [];
      shortcutStatuses.value = r.statuses || [];
      window.dispatchEvent(new CustomEvent('ucc-shortcuts-updated'));
    }
  } finally {
    savingShortcut.value = false;
  }
}

async function resetSingleEntry(entry) {
  if (entry.kind === 'local_key') {
    omniboxSearchKey.value = 'Ctrl+K';
    notify('Restored Search shortcut to Ctrl+K.');
    return;
  }
  if (entry.kind === 'gamepad_mode') {
    gamepadTabMode.value = 'LB/RB';
    notify('Restored Gamepad Tab Switcher to LB/RB.');
    return;
  }
  savingShortcut.value = true;
  try {
    const r = await api('/api/watchers/shortcuts/reset-one', { id: entry.id });
    if (r?.ok) {
      globalShortcuts.value = r.shortcuts || [];
      shortcutStatuses.value = r.statuses || [];
      window.dispatchEvent(new CustomEvent('ucc-shortcuts-updated'));
      notify(`Restored default shortcut for ${entry.shortLabel}.`);
    }
  } finally {
    savingShortcut.value = false;
  }
}

async function triggerEntryNow(entry) {
  if (entry.kind === 'local_key') {
    shortcutsPopoverOpen.value = false;
    store.omniboxOpen = true;
    return;
  }
  if (entry.kind === 'gamepad_mode') return;
  const r = await api('/api/watchers/shortcuts/trigger', { id: entry.id });
  notify(r?.message || `Triggered ${entry.shortLabel}.`, !r?.ok);
}

async function resetAllShortcutsToDefaults() {
  savingShortcut.value = true;
  try {
    omniboxSearchKey.value = 'Ctrl+K';
    gamepadTabMode.value = 'LB/RB';
    pinnedSidebarShortcutIds.value = [
      'local_search',
      'toggle_app',
      'toggle_overlay',
      'toggle_rec',
      'local_gamepad',
      'toggle_tv'
    ];
    const r = await api('/api/watchers/shortcuts/reset', {});
    if (r?.ok) {
      globalShortcuts.value = r.shortcuts || [];
      shortcutStatuses.value = r.statuses || [];
      window.dispatchEvent(new CustomEvent('ucc-shortcuts-updated'));
      notify('Restored all default shortcuts & sidebar pins!');
    }
  } finally {
    savingShortcut.value = false;
  }
}

function openFullHotkeyStudio() {
  shortcutsPopoverOpen.value = false;
  navigateToFeature({ tab: 'tab-customize', subTab: 'hotkeys_remote' });
}

const baseNavGroups = computed(() => {
  void uiLang.value;
  return [
    {
      title: t('nav.group.home', 'Home'),
      items: [
        { id: 'tab-overview', icon: 'zap', label: t('nav.tab-overview', 'Home & Scenes'), color: 'var(--copper)' },
        { id: 'tab-quick', icon: 'play', label: t('nav.tab-quick', 'Quick & Continue'), badge: quickBadge.value, color: 'var(--emerald)' },
        { id: 'tab-assistant', icon: 'sparkles', label: t('nav.tab-assistant', 'AI Assistant'), color: 'var(--violet)' },
        { id: 'tab-friends', icon: 'users', label: t('nav.tab-friends', 'Friends & Party'), color: 'var(--pink)' },
        { id: 'tab-brain', icon: 'cpu', label: t('nav.tab-brain', 'Insights & Stats'), color: 'var(--violet)' }
      ]
    },
    {
      title: t('nav.group.entertainment', 'Entertainment'),
      items: [
        { id: 'tab-games', icon: 'gamepad', label: t('nav.tab-games', 'Games'), badge: gameTotalCount.value, color: 'var(--emerald)' },
        { id: 'tab-cinema', icon: 'film', label: t('nav.tab-cinema', 'Movies'), badge: filmCount.value, color: 'var(--gold)' },
        { id: 'tab-tvseries', icon: 'tv', label: t('nav.tab-tvseries', 'TV Series'), badge: tvBadge.value, color: 'var(--indigo)' },
        { id: 'tab-music', icon: 'music', label: t('nav.tab-music', 'Music'), badge: musicBadge.value, color: 'var(--indigo)' },
        { id: 'tab-collections', icon: 'folder', label: t('nav.tab-collections', 'Collections & Lists'), badge: collectionsCount.value, color: 'var(--indigo)' },
        { id: 'tab-downloads', icon: 'download', label: t('nav.tab-downloads', 'Downloads & Queue'), badge: store.activeDownloadsCount > 0 ? store.activeDownloadsCount : undefined, color: 'var(--cyan)' }
      ]
    },
    {
      title: t('nav.group.hardware', 'Hardware'),
      items: [
        { id: 'tab-perf', icon: 'zap', label: t('nav.tab-perf', 'Performance & Benchmarks'), color: 'var(--copper)' },
        { id: 'tab-drivers', icon: 'sliders', label: t('nav.tab-drivers', 'Drivers & System Updates'), badge: perfBadge.value, color: 'var(--cyan)' },
        { id: 'tab-displays', icon: 'monitor', label: t('nav.tab-displays', 'Displays & TV'), color: 'var(--sky)' },
        { id: 'tab-audio', icon: 'headphones', label: t('nav.tab-audio', 'Audio & Mic'), color: 'var(--teal)' },
        { id: 'tab-devices', icon: 'cpu', label: t('nav.tab-devices', 'Devices & Input'), color: 'var(--sky)' }
      ]
    },
    {
      title: t('nav.group.system', 'System'),
      items: [
        { id: 'tab-cleanup', icon: 'layers', label: t('nav.tab-cleanup', 'Storage & Cleanup'), color: 'var(--amber)' },
        { id: 'tab-setup', icon: 'download', label: t('nav.tab-setup', 'Setup & Portability'), color: 'var(--emerald)' },
        { id: 'tab-customize', icon: 'sliders', label: t('nav.tab-customize', 'Customization & Automations'), color: 'var(--violet)' },
        { id: 'tab-doctor', icon: 'activity', label: t('nav.tab-doctor', 'Diagnostics & Rollback'), badge: doctorBadge.value, color: 'var(--teal)' },
        { id: 'tab-manual', icon: 'book-open', label: t('nav.tab-manual', 'Help & Manual'), badge: 'F1', color: 'var(--cyan)' },
      ]
    }
  ];
});

const navGroups = computed(() => {
  const hidden = new Set(Array.isArray(hiddenNavTabs.value) ? hiddenNavTabs.value : []);
  hidden.delete('tab-overview');
  hidden.delete('tab-setup');
  hidden.delete('tab-customize');
  hidden.delete('tab-manual');
  const order = Array.isArray(customNavOrder.value) ? customNavOrder.value : [];
  if (order.length > 0) {
    const flat = baseNavGroups.value.flatMap(g => g.items);
    const byId = new Map(flat.map(i => [i.id, i]));
    const sorted = [];
    for (const id of order) {
      if (byId.has(id)) {
        const it = byId.get(id);
        if (!hidden.has(id) || store.activeTab === id) sorted.push(it);
        byId.delete(id);
      }
    }
    for (const rem of byId.values()) {
      if (!hidden.has(rem.id) || store.activeTab === rem.id) sorted.push(rem);
    }
    return [{ title: 'Custom Pin Order', items: sorted }];
  }
  return baseNavGroups.value
    .map(g => ({
      title: g.title,
      items: g.items.filter(i => !hidden.has(i.id) || store.activeTab === i.id)
    }))
    .filter(g => g.items.length > 0);
});
</script>

<template>
  <aside class="sidebar">
    <nav class="nav-list">
      <template v-for="grp in navGroups" :key="grp.title">
        <div class="nav-group-lbl">{{ grp.title }}</div>
        <button
          v-for="item in grp.items"
          :key="item.id"
          class="nav-btn"
          :class="{ active: store.activeTab === item.id }"
          :style="{ '--nav-clr': item.color }"
          :title="NAV_TAB_TIPS[item.id] ? `${NAV_TAB_TIPS[item.id].title} — ${NAV_TAB_TIPS[item.id].desc}` : item.label"
          @click="switchTab(item.id)"
        >
          <span class="nav-icon"><BreezeIcon :name="item.icon" :size="15" /></span>
          <span>{{ item.label }}</span>
          <span v-if="item.badge !== undefined" class="nav-badge">{{ item.badge }}</span>
        </button>
      </template>
    </nav>

    <!-- CLEAN SHORTCUTS-ONLY FOOTER (Click any shortcut to rebind in-place, or click Gear to configure all!) -->
    <div class="sidebar-footer">
      <div class="sb-sc-head">
        <span class="sb-sc-title">{{ t('nav.shortcuts', 'Shortcuts') }}</span>
        <button
          type="button"
          class="sb-sc-gear"
          :class="{ active: shortcutsPopoverOpen }"
          title="Configure shortcuts &amp; choose which ones show here"
          @click="shortcutsPopoverOpen = !shortcutsPopoverOpen"
        >
          <BreezeIcon name="settings" :size="12" />
        </button>
      </div>

      <div class="sb-sc-grid">
        <button
          v-for="entry in pinnedShortcutEntries"
          :key="entry.id"
          type="button"
          class="sb-sc-pill"
          :class="{
            capturing: capturingId === entry.id,
            disabled: !entry.enabled,
            conflict: entry.conflict
          }"
          :title="entry.kind === 'gamepad_mode'
            ? `${entry.fullLabel} (${entry.hotkey}) — Click to cycle LB/RB, LT/RT, or Off`
            : `${entry.fullLabel} (${entry.hotkey}) — Click to press a new keybind (Esc to cancel)`"
          @click="beginRebindOrCycle(entry)"
        >
          <span class="sb-sc-lbl">{{ entry.shortLabel }}:</span>
          <kbd class="sb-sc-kbd">
            {{ capturingId === entry.id ? 'Press keys…' : (entry.enabled ? entry.hotkey : 'Off') }}
          </kbd>
        </button>
      </div>
    </div>

    <!-- QUICK SHORTCUTS CONFIGURATOR POPOVER -->
    <Teleport to="body">
      <div v-if="shortcutsPopoverOpen" class="modal-backdrop sb-sc-backdrop" @click.self="shortcutsPopoverOpen = false; stopCapture()">
        <div class="sb-sc-popover" role="dialog" aria-label="Quick Shortcuts Configurator">
          <div class="sb-sc-pop-head">
            <div>
              <div style="font-size:13px;font-weight:700;color:var(--text-main);">Shortcuts Quick Configurator</div>
              <div style="font-size:11px;color:var(--text-muted);">Click any keybind to rebind live • Check pin box to show in sidebar</div>
            </div>
            <div class="btn-row">
              <button type="button" class="btn btn-sm btn-amber" :disabled="savingShortcut" title="Restore all default shortcuts" @click="resetAllShortcutsToDefaults">
                <BreezeIcon name="undo" :size="11" /> Reset All
              </button>
              <button type="button" class="btn btn-sm btn-cyan" @click="openFullHotkeyStudio">
                Full Studio
              </button>
              <button type="button" class="btn btn-sm btn-rose" @click="shortcutsPopoverOpen = false; stopCapture()">
                <BreezeIcon name="x" :size="12" />
              </button>
            </div>
          </div>

          <div class="sb-sc-pop-list">
            <div v-for="entry in allShortcutEntries" :key="entry.id" class="sb-sc-pop-row">
              <input
                type="checkbox"
                :checked="isPinnedInSidebar(entry.id)"
                title="Show this shortcut in the bottom-left sidebar"
                @change="togglePinInSidebar(entry.id)"
              />
              <div style="flex:1;min-width:0;">
                <div style="font-size:12px;font-weight:600;color:var(--text-main);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                  {{ entry.shortLabel }}
                  <span style="font-weight:400;color:var(--text-muted);font-size:11px;">— {{ entry.fullLabel }}</span>
                </div>
              </div>

              <button
                type="button"
                class="btn btn-sm"
                :class="capturingId === entry.id ? 'btn-amber' : (entry.conflict ? 'btn-rose' : 'btn-cyan')"
                style="min-width:118px;justify-content:center;font-family:monospace;font-size:11px;"
                :disabled="savingShortcut"
                @click="beginRebindOrCycle(entry)"
              >
                {{ capturingId === entry.id ? 'Press keys… (Esc)' : (entry.enabled ? entry.hotkey : 'Disabled') }}
              </button>

              <label class="switch" title="Enable or disable this shortcut" style="transform:scale(0.85);">
                <input type="checkbox" :checked="entry.enabled" :disabled="savingShortcut" @change="toggleEntryEnabled(entry)" />
                <span class="slider-tog"></span>
              </label>

              <button
                v-if="entry.kind !== 'gamepad_mode'"
                type="button"
                class="btn btn-sm btn-emerald"
                style="padding:3px 6px;"
                title="Test / Trigger action now"
                @click="triggerEntryNow(entry)"
              >
                <BreezeIcon name="play" :size="10" />
              </button>
              <button
                type="button"
                class="btn btn-sm btn-teal"
                style="padding:3px 6px;"
                title="Restore default keybind"
                :disabled="savingShortcut"
                @click="resetSingleEntry(entry)"
              >
                <BreezeIcon name="undo" :size="10" />
              </button>
            </div>
          </div>
        </div>
      </div>
    </Teleport>
  </aside>
</template>

<style scoped>
.sb-sc-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 5px;
  padding: 0 2px;
}
.sb-sc-title {
  font-size: 9.5px;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.08em;
  color: var(--text-dim);
}
.sb-sc-gear {
  background: transparent;
  border: 1px solid transparent;
  color: var(--text-dim);
  border-radius: 4px;
  padding: 2px 4px;
  cursor: pointer;
  display: inline-flex;
  align-items: center;
  transition: color 0.12s, background 0.12s, border-color 0.12s;
}
.sb-sc-gear:hover,
.sb-sc-gear.active {
  color: var(--text-main);
  background: var(--bg-card);
  border-color: var(--border);
}
.sb-sc-grid {
  display: flex;
  flex-direction: column;
  gap: 2px;
}
.sb-sc-pill {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 4px;
  width: 100%;
  padding: 2.5px 5px;
  background: rgba(255, 255, 255, 0.02);
  border: 1px solid transparent;
  border-radius: 4px;
  color: var(--text-muted);
  font-size: 10.5px;
  cursor: pointer;
  text-align: left;
  transition: background 0.12s, border-color 0.12s, color 0.12s;
}
.sb-sc-pill:hover {
  background: var(--bg-card);
  border-color: var(--border);
  color: var(--text-main);
}
.sb-sc-pill.capturing {
  background: rgba(243, 156, 18, 0.18);
  border-color: var(--amber);
  color: var(--text-main);
}
.sb-sc-pill.disabled {
  opacity: 0.52;
}
.sb-sc-pill.conflict {
  border-color: var(--crimson);
}
.sb-sc-lbl {
  font-weight: 600;
  color: var(--text-main);
  white-space: nowrap;
}
.sb-sc-kbd {
  font-family: ui-monospace, SFMono-Regular, Consolas, monospace;
  font-size: 9.8px;
  color: var(--accent);
  background: rgba(255, 255, 255, 0.05);
  padding: 1px 4px;
  border-radius: 3px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.sb-sc-pill.capturing .sb-sc-kbd {
  color: var(--amber);
}
.sb-sc-backdrop {
  background: rgba(0, 0, 0, 0.45);
  z-index: 9500;
}
.sb-sc-popover {
  position: fixed;
  left: 16px;
  bottom: 16px;
  width: min(560px, calc(100vw - 32px));
  max-height: min(540px, calc(100vh - 72px));
  background: var(--bg-card);
  border: 1px solid var(--border);
  border-radius: 12px;
  box-shadow: 0 18px 48px rgba(0, 0, 0, 0.65);
  display: flex;
  flex-direction: column;
  overflow: hidden;
}
.sb-sc-pop-head {
  padding: 11px 14px;
  border-bottom: 1px solid var(--border);
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  flex-wrap: wrap;
}
.sb-sc-pop-list {
  padding: 8px 12px 12px;
  overflow-y: auto;
  display: flex;
  flex-direction: column;
  gap: 5px;
}
.sb-sc-pop-row {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 5px 8px;
  background: rgba(255, 255, 255, 0.025);
  border: 1px solid rgba(255, 255, 255, 0.05);
  border-radius: 7px;
}
</style>
