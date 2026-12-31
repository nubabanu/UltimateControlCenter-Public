<script setup>
import { ref, computed, onMounted, watch, defineAsyncComponent } from 'vue';
import {
  store, api, notify, applyInjectedCustomCss, loadCustomization, loadDashboard
} from '../stores/appStore';
import { useViewPref } from '../utils/viewPrefs';
import { askConfirm } from '../composables/useConfirm';
import { uiLang, SUPPORTED_UI_LANGS, setUiLanguage } from '../composables/useI18n';
import BreezeIcon from '../components/BreezeIcon.vue';
import SystemSettingsOmnisearchBar from '../components/SystemSettingsOmnisearchBar.vue';
import ConfigDiffAndCheckpointsModal from '../components/ConfigDiffAndCheckpointsModal.vue';
import LiveConfigJsonInspectorDrawer from '../components/LiveConfigJsonInspectorDrawer.vue';

const CustomizationStudioView = defineAsyncComponent(() => import('../components/CustomizationStudioView.vue'));
const EcosystemHubPanel = defineAsyncComponent(() => import('../components/EcosystemHubPanel.vue'));
const GuidesSystemView = defineAsyncComponent(() => import('./GuidesSystemView.vue'));
const GlobalShortcutsPanel = defineAsyncComponent(() => import('../components/GlobalShortcutsPanel.vue'));

const section = useViewPref('customizeHub', 'section', 'appearance'); // appearance | profiles_sounds | hotkeys_remote | automations

// Shared synced preferences (100% live-synced with TopBar ThemeAndLayoutPopover & SidebarNav!)
const activeTheme = useViewPref('app', 'theme', 'breeze-dark');
const persistedUiMode = useViewPref('app', 'uiMode', 'cockpit');
const hiddenNavTabs = useViewPref('layout', 'hiddenNavTabs', []);
const customNavOrder = useViewPref('layout', 'customNavOrder', []);
const hiddenTopActions = useViewPref('layout', 'hiddenTopActions', []);
const autoHideHardwarePills = useViewPref('layout', 'autoHideHardwarePills', true);

const cssState = ref({ activePresetId: 'none', presets: [], customCss: '' });
const resettingSec = ref('');

const checkpointsModal = ref({ open: false, mode: 'checkpoints' });
const jsonInspector = ref({ open: false, configId: 'user-customization' });

const ALL_SIDEBAR_ITEMS = [
  { id: 'tab-overview', label: 'Home & Scenes' },
  { id: 'tab-quick', label: 'Quick & Continue' },
  { id: 'tab-assistant', label: 'AI Assistant' },
  { id: 'tab-friends', label: 'Friends & Party (Play / Watch Together)' },
  { id: 'tab-brain', label: 'Insights & Stats' },
  { id: 'tab-games', label: 'Games' },
  { id: 'tab-cinema', label: 'Movies' },
  { id: 'tab-tvseries', label: 'TV Series' },
  { id: 'tab-music', label: 'Music' },
  { id: 'tab-collections', label: 'Collections & Lists' },
  { id: 'tab-downloads', label: 'Downloads & Queue' },
  { id: 'tab-perf', label: 'Performance & Benchmarks' },
  { id: 'tab-drivers', label: 'Drivers & System Updates' },
  { id: 'tab-displays', label: 'Displays & TV' },
  { id: 'tab-audio', label: 'Audio & Mic' },
  { id: 'tab-devices', label: 'Devices & Input' },
  { id: 'tab-cleanup', label: 'Storage & Cleanup' },
  { id: 'tab-setup', label: 'Setup, Connections & Portability' },
  { id: 'tab-customize', label: 'Customization & Automations' },
  { id: 'tab-doctor', label: 'Diagnostics, Doctor & Rollback' },
  { id: 'tab-manual', label: 'Help & Manual (F1)' }
];

const TOPBAR_CHROME_ITEMS = [
  { id: 'chrome_nav', label: 'Back / Forward Arrows', hue: 'cyan' },
  { id: 'chrome_search', label: 'Omnibox Search (Ctrl+K)', hue: 'purple' },
  { id: 'chrome_status', label: 'Silent Inline Status Pill', hue: 'emerald' },
  { id: 'chrome_telemetry', label: 'Live Hardware Telemetry Pills', hue: 'copper' },
  { id: 'chrome_refresh', label: 'Live Sensor Refresh Button', hue: 'teal' }
];

const orderedSidebarRows = computed(() => {
  const order = Array.isArray(customNavOrder.value) && customNavOrder.value.length
    ? customNavOrder.value
    : ALL_SIDEBAR_ITEMS.map(x => x.id);
  const byId = new Map(ALL_SIDEBAR_ITEMS.map(x => [x.id, x]));
  const list = [];
  for (const id of order) {
    if (byId.has(id)) {
      list.push(byId.get(id));
      byId.delete(id);
    }
  }
  for (const rem of byId.values()) list.push(rem);
  return list;
});

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-customize') return;
  if (nav.subTab && ['appearance', 'profiles_sounds', 'hotkeys_remote', 'automations'].includes(nav.subTab)) {
    section.value = nav.subTab;
  }
  store.pendingNav = null;
}, { immediate: true });

function setTheme(t) {
  activeTheme.value = t;
  document.documentElement.dataset.theme = t;
}

function setExperienceMode(m) {
  persistedUiMode.value = m;
  store.uiMode = m;
  document.documentElement.dataset.uimode = m;
  notify(m === 'streamlined'
    ? 'Switched to Streamlined Mode (clean everyday controls; advanced tools tucked neatly).'
    : 'Switched to Power-User Cockpit Mode (all advanced controls & diagnostics exposed).');
}

function toggleSidebarTab(id) {
  if (['tab-overview', 'tab-setup', 'tab-customize', 'tab-manual'].includes(id)) return;
  const cur = Array.isArray(hiddenNavTabs.value) ? [...hiddenNavTabs.value] : [];
  const idx = cur.indexOf(id);
  if (idx >= 0) cur.splice(idx, 1);
  else cur.push(id);
  hiddenNavTabs.value = cur;
}

function moveSidebarTab(id, dir) {
  const list = orderedSidebarRows.value.map(x => x.id);
  const idx = list.indexOf(id);
  const target = idx + dir;
  if (idx < 0 || target < 0 || target >= list.length) return;
  [list[idx], list[target]] = [list[target], list[idx]];
  customNavOrder.value = list;
}

function toggleChromeItem(id) {
  const cur = Array.isArray(hiddenTopActions.value) ? [...hiddenTopActions.value] : [];
  const idx = cur.indexOf(id);
  if (idx >= 0) cur.splice(idx, 1);
  else cur.push(id);
  hiddenTopActions.value = cur;
}

async function loadCssThemes() {
  try {
    const r = await api('/api/hydra-parity/themes');
    if (r?.ok) cssState.value = r;
  } catch {}
}

async function applyCssPreset(presetId) {
  const r = await api('/api/hydra-parity/themes/save', {
    activePresetId: presetId,
    customCss: cssState.value.customCss || ''
  });
  if (r?.ok) {
    cssState.value = r;
    applyInjectedCustomCss(r.effectiveCss || '');
    notify(`Applied CSS theme preset '${presetId}'.`);
  }
}

async function saveCustomCss() {
  const r = await api('/api/hydra-parity/themes/save', {
    activePresetId: cssState.value.activePresetId,
    customCss: cssState.value.customCss || ''
  });
  if (r?.ok) {
    cssState.value = r;
    applyInjectedCustomCss(r.effectiveCss || '');
    notify('Saved & applied custom CSS stylesheet!');
  }
}

async function resetLayoutAndAppearanceOnly() {
  if (!(await askConfirm('Reset Themes, Custom CSS, Sidebar tab ordering & TopBar buttons to clean Cockpit defaults?\n\nAn automatic Checkpoint will be saved first.', 'Reset Appearance & Layout'))) return;
  resettingSec.value = 'appearance_layout';
  try {
    setTheme('breeze-dark');
    setExperienceMode('cockpit');
    hiddenNavTabs.value = [];
    customNavOrder.value = [];
    hiddenTopActions.value = [];
    autoHideHardwarePills.value = true;
    await api('/api/system-control/reset-section', { sectionId: 'appearance_layout' });
    await api('/api/system-control/reset-section', { sectionId: 'topbar_utility_buttons' });
    applyInjectedCustomCss('');
    await Promise.all([loadCssThemes(), loadCustomization()]);
    notify('Restored Appearance, Sidebar Layout & Quick Buttons to optimal defaults!');
  } finally {
    resettingSec.value = '';
  }
}

async function resetSectionOnly(secId, label) {
  if (!(await askConfirm(`Reset ONLY '${label}' back to hardware-optimal defaults?\n\nAn automatic Checkpoint will be saved first.`, `Reset ${label}`))) return;
  resettingSec.value = secId;
  try {
    const r = await api('/api/system-control/reset-section', { sectionId: secId });
    notify(r?.message || `Reset ${label}!`, !r?.ok);
    window.dispatchEvent(new CustomEvent('ucc-shortcuts-updated'));
    await Promise.all([loadCustomization(), loadDashboard(true)]);
  } finally {
    resettingSec.value = '';
  }
}

onMounted(() => {
  loadCssThemes();
  if (!store.customization) loadCustomization();
});
</script>

<template>
  <section class="view-pane">
    <SystemSettingsOmnisearchBar
      placeholder="Search Themes, Custom CSS, Language, Sidebar Order, Profiles, Sound Themes, Global Hotkeys, Gamepad Chords, Remote, or Rules…"
      @open-checkpoints="checkpointsModal = { open: true, mode: 'checkpoints' }"
      @open-json-inspector="jsonInspector = { open: true, configId: section === 'hotkeys_remote' ? 'watchers-config' : (section === 'profiles_sounds' ? 'household-profiles' : 'user-customization') }"
    />

    <!-- SINGLE-LEVEL UNIFIED SUB-TABS -->
    <div class="hub-subnav" role="tablist" aria-label="Customization and Automations sections">
      <button class="btn btn-sm btn-cyan" :class="section === 'appearance' ? 'tab-active' : 'tab-idle'" @click="section = 'appearance'">
        <BreezeIcon name="sliders" :size="13" /> 1. Themes, Layout &amp; Buttons
      </button>
      <button class="btn btn-sm btn-pink" :class="section === 'profiles_sounds' ? 'tab-active' : 'tab-idle'" @click="section = 'profiles_sounds'">
        <BreezeIcon name="users" :size="13" /> 2. Household Profiles, Sounds &amp; Trophies
      </button>
      <button class="btn btn-sm btn-emerald" :class="section === 'hotkeys_remote' ? 'tab-active' : 'tab-idle'" @click="section = 'hotkeys_remote'">
        <BreezeIcon name="gamepad" :size="13" /> 3. Hotkeys, Chords, Voice &amp; Mobile Remote
      </button>
      <button class="btn btn-sm btn-purple" :class="section === 'automations' ? 'tab-active' : 'tab-idle'" @click="section = 'automations'">
        <BreezeIcon name="zap" :size="13" /> 4. 15 Watchers, IF &rarr; THEN Rules &amp; Custom Tweaks
      </button>
      <button
        class="btn btn-sm btn-teal"
        style="margin-left:auto;"
        title="Also openable anytime from the TopBar Layout button"
        @click="store.layoutPopoverOpen = true"
      >
        <BreezeIcon name="maximize" :size="12" /> Quick Layout Popover
      </button>
    </div>

    <!-- =================================================================== -->
    <!-- 1. THEMES, CUSTOM CSS, LANGUAGE, SIDEBAR/TOPBAR LAYOUT & BUTTONS     -->
    <!-- =================================================================== -->
    <div v-if="section === 'appearance'">
      <div class="grid-2" style="margin-bottom:14px;">
        <div class="card accent-purple">
          <div class="card-title">
            <span>Color Theme, Experience Mode &amp; UI Language</span>
            <button
              class="btn btn-sm btn-amber"
              :disabled="resettingSec === 'appearance_layout'"
              @click="resetLayoutAndAppearanceOnly"
            >
              <BreezeIcon name="undo" :size="12" /> Reset Appearance &amp; Layout Only
            </button>
          </div>
          <div class="card-sub">
            100% live-synced with the TopBar Layout popover and language pill — changes apply instantly without reloading.
          </div>

          <div style="font-size:11.6px;font-weight:700;margin-bottom:6px;">UI Palette &amp; OLED Contrast Theme:</div>
          <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-cyan" :class="activeTheme === 'breeze-dark' ? 'tab-active' : 'tab-idle'" @click="setTheme('breeze-dark')">Breeze Dark (Default)</button>
            <button class="btn btn-sm btn-indigo" :class="activeTheme === 'linear' ? 'tab-active' : 'tab-idle'" @click="setTheme('linear')">Linear Obsidian</button>
            <button class="btn btn-sm btn-emerald" :class="activeTheme === 'oled-black' ? 'tab-active' : 'tab-idle'" @click="setTheme('oled-black')">0-Nit OLED Black</button>
            <button class="btn btn-sm btn-amber" :class="activeTheme === 'breeze-light' ? 'tab-active' : 'tab-idle'" @click="setTheme('breeze-light')">Breeze Light</button>
          </div>

          <div v-if="cssState.presets?.length" style="margin-bottom:12px;">
            <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:5px;">Accent Skin Overlay:</div>
            <div class="btn-row" style="flex-wrap:wrap;">
              <button
                v-for="p in cssState.presets"
                :key="p.id"
                class="chip purple"
                :class="{ active: cssState.activePresetId === p.id }"
                @click="applyCssPreset(p.id)"
              >{{ p.name }}</button>
            </div>
          </div>

          <div style="font-size:11.6px;font-weight:700;margin-bottom:6px;">Experience Density Mode:</div>
          <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-copper" :class="store.uiMode !== 'streamlined' ? 'tab-active' : 'tab-idle'" @click="setExperienceMode('cockpit')">
              Power-User Cockpit Mode
            </button>
            <button class="btn btn-sm btn-emerald" :class="store.uiMode === 'streamlined' ? 'tab-active' : 'tab-idle'" @click="setExperienceMode('streamlined')">
              Streamlined Couch / Everyday Mode
            </button>
          </div>

          <div style="font-size:11.6px;font-weight:700;margin-bottom:6px;">
            <BreezeIcon name="languages" :size="13" style="display:inline;vertical-align:-2px;margin-right:4px;" />
            Interface Language (EN / TR / DE):
          </div>
          <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
            <button
              v-for="lg in SUPPORTED_UI_LANGS"
              :key="lg.code"
              type="button"
              class="btn btn-sm btn-teal"
              :class="uiLang === lg.code ? 'tab-active' : 'tab-idle'"
              @click="setUiLanguage(lg.code)"
            >
              <strong>{{ lg.short }}</strong> — {{ lg.nativeLabel }}
            </button>
          </div>

          <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:5px;">
            <span style="font-size:11.6px;font-weight:700;">Live Custom CSS Stylesheet Override:</span>
            <button class="btn btn-sm btn-emerald" @click="saveCustomCss">
              <BreezeIcon name="save" :size="11" /> Apply Custom CSS
            </button>
          </div>
          <textarea
            v-model="cssState.customCss"
            class="input"
            rows="4"
            placeholder="/* Optional custom CSS variables or styling */"
            style="width:100%;font-family:Consolas,monospace;font-size:11.4px;"
          ></textarea>
        </div>

        <div class="card accent-indigo">
          <div class="card-title">
            <span>Sidebar Tab Pin Order &amp; TopBar Chrome Visibility</span>
            <span class="badge badge-indigo">{{ orderedSidebarRows.length }} Tabs</span>
          </div>
          <div class="card-sub">
            Show, hide, or reorder Sidebar tabs and TopBar hardware/chrome controls. Core Setup, Customization, Home &amp; Manual tabs stay pinned so you can never lock yourself out.
          </div>

          <label class="setting-row" style="cursor:pointer;padding:6px 0;">
            <span style="font-size:12px;">Auto-hide irrelevant TopBar hardware pills (e.g. hide TV on single-display PCs &amp; Pad when 0 gamepads connected)</span>
            <input type="checkbox" v-model="autoHideHardwarePills" />
          </label>

          <div class="btn-row" style="margin:6px 0 10px 0;flex-wrap:wrap;">
            <button
              v-for="ch in TOPBAR_CHROME_ITEMS"
              :key="ch.id"
              type="button"
              class="btn btn-sm"
              :class="[`btn-${ch.hue}`, !(hiddenTopActions || []).includes(ch.id) ? 'tab-active' : 'tab-idle']"
              @click="toggleChromeItem(ch.id)"
            >
              <BreezeIcon :name="!(hiddenTopActions || []).includes(ch.id) ? 'check' : 'eye'" :size="11" />
              {{ ch.label }}
            </button>
          </div>

          <div style="max-height:265px;overflow-y:auto;display:flex;flex-direction:column;gap:4px;padding-right:4px;">
            <div
              v-for="(row, idx) in orderedSidebarRows"
              :key="row.id"
              style="display:flex;justify-content:space-between;align-items:center;padding:5px 9px;background:var(--surface-row);border-radius:7px;"
            >
              <label style="display:flex;align-items:center;gap:8px;cursor:pointer;font-size:12.2px;font-weight:600;">
                <input
                  type="checkbox"
                  :disabled="['tab-overview', 'tab-setup', 'tab-customize', 'tab-manual'].includes(row.id)"
                  :checked="!(hiddenNavTabs || []).includes(row.id)"
                  @change="toggleSidebarTab(row.id)"
                />
                <span :style="(hiddenNavTabs || []).includes(row.id) ? 'opacity:0.45;text-decoration:line-through;' : ''">{{ row.label }}</span>
              </label>
              <div class="btn-row">
                <button class="btn btn-sm btn-cyan" :disabled="idx === 0" @click="moveSidebarTab(row.id, -1)"><BreezeIcon name="arrow-up" :size="11" /></button>
                <button class="btn btn-sm btn-cyan" :disabled="idx === orderedSidebarRows.length - 1" @click="moveSidebarTab(row.id, 1)"><BreezeIcon name="arrow-down" :size="11" /></button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- TOPBAR QUICK-ACTION BUTTONS & HOME UTILITY BELT STUDIO -->
      <CustomizationStudioView forced-section="buttons" />
    </div>

    <!-- =================================================================== -->
    <!-- 2. HOUSEHOLD PROFILES, SOUND THEMES & ACHIEVEMENT TROPHY POP-UPS    -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'profiles_sounds'">
      <CustomizationStudioView forced-section="profile" />

      <div style="margin-top:14px;">
        <EcosystemHubPanel forced-section="profiles" />
      </div>

      <div style="margin-top:14px;">
        <EcosystemHubPanel forced-section="sounds" />
      </div>

      <div style="margin-top:14px;">
        <GuidesSystemView mode="trophies" :hide-header="true" />
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- 3. HOTKEYS, GAMEPAD CHORDS, VOICE COPILOT & DEDUPLICATED REMOTE     -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'hotkeys_remote'">
      <div class="card accent-cyan" style="margin-bottom:14px;">
        <div class="card-title">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="zap" :size="15" />
            <span>Unified Input, Global Hotkeys, Gamepad Chords &amp; Mobile Couch Remote</span>
          </div>
          <div class="btn-row">
            <button
              class="btn btn-sm btn-amber"
              :disabled="resettingSec === 'hotkeys_chords'"
              @click="resetSectionOnly('hotkeys_chords', 'Global Hotkeys, Gamepad Chords & Media Wheel')"
            >
              <BreezeIcon name="undo" :size="12" /> Reset Hotkeys &amp; Chords Only
            </button>
          </div>
        </div>
        <div class="card-sub">
          All Win32 global keyboard shortcuts (synced live with the Sidebar footer pills), XInput/DualSense couch chords, keyboard volume wheel targets, hands-free multilingual Voice Copilot, Away-from-PC alerts, and the single unified Phone Couch Remote PWA.
        </div>
      </div>

      <GlobalShortcutsPanel />

      <div style="margin-top:14px;">
        <GuidesSystemView mode="watchers_only" :hide-header="true" />
      </div>

      <div style="margin-top:14px;">
        <EcosystemHubPanel forced-section="remote" />
      </div>

      <div style="margin-top:14px;">
        <EcosystemHubPanel forced-section="voice" />
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- 4. 15 BACKGROUND SERVICES, IF -> THEN RULES, TWEAKS & MOD UPDATER   -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'automations'">
      <div class="card accent-purple" style="margin-bottom:14px;">
        <div class="card-title">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="activity" :size="15" />
            <span>Unified Background Services, IF &rarr; THEN Rules, Reversible Tweaks &amp; Mod Updater</span>
          </div>
          <div class="btn-row">
            <button
              class="btn btn-sm btn-amber"
              :disabled="resettingSec === 'background_services'"
              @click="resetSectionOnly('background_services', '15 Background Services Matrix')"
            >
              <BreezeIcon name="undo" :size="12" /> Reset Background Services Only
            </button>
            <button
              class="btn btn-sm btn-amber"
              :disabled="resettingSec === 'watchers_automation'"
              @click="resetSectionOnly('watchers_automation', 'OLED, Genre Auto-EQ & Active Game Watchers')"
            >
              <BreezeIcon name="undo" :size="12" /> Reset Watchers Only
            </button>
          </div>
        </div>
        <div class="card-sub">
          Control every background watcher, build custom IF &rarr; THEN hardware/scene rules, author reversible PowerShell/Registry tweaks with <code>-WhatIf</code> dry-run &amp; 1-click Undo, and update RenoDX HDR / Co-Op mods safely.
        </div>
      </div>

      <CustomizationStudioView forced-section="rules_only" />

      <div style="margin-top:14px;">
        <CustomizationStudioView forced-section="tweaks" />
      </div>

      <div style="margin-top:14px;">
        <GuidesSystemView mode="mod_updater" :hide-header="true" />
      </div>
    </div>

    <ConfigDiffAndCheckpointsModal
      :open="checkpointsModal.open"
      :initial-mode="checkpointsModal.mode"
      @close="checkpointsModal.open = false"
    />

    <LiveConfigJsonInspectorDrawer
      :open="jsonInspector.open"
      :initial-config-id="jsonInspector.configId"
      @close="jsonInspector.open = false"
    />
  </section>
</template>

<style scoped>
.hub-subnav {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  padding: 0 0 12px 0;
  align-items: center;
}
</style>
