<script setup>
import { ref, computed, watch, onMounted } from 'vue';
import { store, api, notify, applyInjectedCustomCss, loadCustomization, loadOccasions, navigateToFeature } from '../stores/appStore';
import { useViewPref } from '../utils/viewPrefs';
import BreezeIcon from './BreezeIcon.vue';
import { uiLang, SUPPORTED_UI_LANGS, setUiLanguage } from '../composables/useI18n';

const activeTheme = useViewPref('app', 'theme', 'breeze-dark');
const persistedUiMode = useViewPref('app', 'uiMode', 'cockpit'); // streamlined | cockpit
const hiddenNavTabs = useViewPref('layout', 'hiddenNavTabs', []);
const customNavOrder = useViewPref('layout', 'customNavOrder', []);
const hiddenTopActions = useViewPref('layout', 'hiddenTopActions', []);
const autoHideHardwarePills = useViewPref('layout', 'autoHideHardwarePills', true);

const subTab = ref('mode'); // mode | sidebar | css
const cssState = ref({ activePresetId: 'none', presets: [], customCss: '' });
const friendPackInputRef = ref(null);
const popoverFriendExeBusy = ref(false);

async function buildQuickFriendExeFromPopover() {
  if (popoverFriendExeBusy.value) return;
  popoverFriendExeBusy.value = true;
  notify('Building 1-File All-in-One Friend .EXE (zero personal history, pre-configured room & Friend Pack)...');
  try {
    const r = await api('/api/customization/portable-exe/build', {
      friendName: '',
      preferredUiLang: '',
      includeFriendPack: true,
      mintScopedToken: true
    });
    notify(r?.message || 'Built 1-File Friend .EXE!', !r?.ok);
  } catch (err) {
    notify(`Friend .EXE build failed: ${err?.message || err}`, true);
  } finally {
    popoverFriendExeBusy.value = false;
  }
}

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

const dynamicTopButtons = computed(() => store.customization?.state?.topBarButtons || []);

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

function syncThemeAndMode() {
  document.documentElement.dataset.theme = activeTheme.value || 'breeze-dark';
  store.uiMode = persistedUiMode.value || 'cockpit';
  document.documentElement.dataset.uimode = store.uiMode;
}

function setExperienceMode(m) {
  persistedUiMode.value = m;
  store.uiMode = m;
  document.documentElement.dataset.uimode = m;
  notify(m === 'streamlined'
    ? 'Switched to Streamlined Mode (clean everyday controls; advanced tools tucked neatly).'
    : 'Switched to Power-User Cockpit Mode (all advanced controls & diagnostics exposed).');
}

function setTheme(t) {
  activeTheme.value = t;
  document.documentElement.dataset.theme = t;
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

async function toggleQuickTopButton(tb) {
  const topCopy = JSON.parse(JSON.stringify(store.customization?.state?.topBarButtons || []));
  const hit = topCopy.find(x => x.id === tb.id);
  if (hit) {
    hit.visible = hit.visible === false;
    const r = await api('/api/customization/buttons', {
      topBarButtons: topCopy,
      utilityBeltButtons: store.customization?.state?.utilityBeltButtons || []
    });
    if (r?.dashboard) store.customization = r.dashboard;
    else await loadCustomization();
  }
}

async function resetLayoutDefaults() {
  hiddenNavTabs.value = [];
  customNavOrder.value = [];
  hiddenTopActions.value = [];
  autoHideHardwarePills.value = true;
  const r = await api('/api/customization/buttons', { resetDefaults: true });
  if (r?.dashboard) store.customization = r.dashboard;
  notify('Restored default Sidebar & TopBar layout.');
}

function openFullButtonStudio(targetSubTab = 'appearance') {
  store.layoutPopoverOpen = false;
  if (targetSubTab === 'portability') {
    navigateToFeature({ tab: 'tab-setup', subTab: 'portability' });
    return;
  }
  navigateToFeature({ tab: 'tab-customize', subTab: targetSubTab === 'buttons' ? 'appearance' : targetSubTab });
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
    notify('Saved & applied custom CSS!');
  }
}

async function exportFriendPack() {
  const r = await api('/api/customization/friend-pack/export', {
    includeScenes: true,
    includeTweaks: true,
    includeLinksAndIndexers: true,
    includeAutomationRules: true,
    includePartyInvite: true
  });
  if (!r?.ok || !r.pack) { notify('Could not export Friend Pack.', true); return; }
  const blob = new Blob([JSON.stringify(r.pack, null, 2)], { type: 'application/json' });
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = `UCC-FriendPack-${r.pack.sharedBy || 'Host'}.ucc-friendpack.json`;
  a.click();
  URL.revokeObjectURL(a.href);
  notify(`Exported unified v${store.dash?.appVersion || '10.17.2'} Friend Pack (Scenes, Tweaks, Links/Indexers, Rules & Room Invite — zero private paths or keys)!`);
}

async function importFriendPack(ev) {
  const f = ev.target.files?.[0];
  if (!f) return;
  try {
    const parsed = JSON.parse(await f.text());
    const r = await api('/api/customization/friend-pack/import', parsed);
    if (parsed.smartCollections || parsed.dynamicSmartCollections || parsed.hydraSources || parsed.hydraCatalogSources || parsed.inviteUri || parsed.hostInviteUri || parsed.partyInviteUri || parsed.lanRelayGamePorts) {
      await api('/api/party/friend-pack/import', parsed).catch(() => {});
    }
    await Promise.all([loadCustomization(), loadOccasions()]);
    notify(r?.message || 'Friend Pack imported!', !r?.ok);
  } catch {
    notify('Invalid Friend Pack JSON file.', true);
  }
  ev.target.value = '';
}

watch(() => store.layoutPopoverOpen, open => {
  if (open) {
    loadCssThemes();
    if (!store.customization) loadCustomization();
  }
});

onMounted(syncThemeAndMode);
</script>

<template>
  <div v-if="store.layoutPopoverOpen" class="modal-backdrop" style="z-index:1220;" @click.self="store.layoutPopoverOpen = false">
    <div class="modal-box" style="max-width:780px;width:94vw;max-height:88vh;overflow-y:auto;">
      <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:12px;">
        <div>
          <h3 style="margin:0;font-size:16px;font-weight:800;">Experience Mode, Themes &amp; Custom Layout</h3>
          <div style="font-size:11.5px;color:var(--text-muted);">Personalize UI simplicity, themes, sidebar order, TopBar pills &amp; shareable Friend Packs.</div>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" title="Open 60-Second Guided Setup Wizard" @click="store.layoutPopoverOpen = false; store.firstRunWizardOpen = true">
            Setup Wizard
          </button>
          <button class="btn btn-sm btn-cyan" title="Open Full Customization, Links, Tweaks &amp; Button Studio" @click="openFullButtonStudio">
            Full Studio →
          </button>
          <button class="btn btn-sm btn-rose" title="Close Layout &amp; Themes Modal" @click="store.layoutPopoverOpen = false"><BreezeIcon name="x" :size="14" /></button>
        </div>
      </div>

      <div class="btn-row" style="margin-bottom:12px;padding-bottom:8px;border-bottom:1px solid var(--border);flex-wrap:wrap;">
        <button class="btn btn-sm btn-cyan" :class="subTab === 'mode' ? 'tab-active' : 'tab-idle'" title="Switch between Streamlined and Cockpit mode or change UI theme" @click="subTab = 'mode'">1. Experience Mode &amp; Themes</button>
        <button class="btn btn-sm btn-purple" :class="subTab === 'sidebar' ? 'tab-active' : 'tab-idle'" title="Show, hide, or reorder TopBar controls and Sidebar tabs" @click="subTab = 'sidebar'">2. Customize Sidebar &amp; TopBar</button>
        <button class="btn btn-sm btn-indigo" :class="subTab === 'css' ? 'tab-active' : 'tab-idle'" title="Export/import Friend Packs or apply live custom CSS overrides" @click="subTab = 'css'">3. Custom CSS &amp; Friend Pack</button>
      </div>

      <!-- TAB 1: DUAL EXPERIENCE MODE & BUILT-IN THEMES -->
      <div v-if="subTab === 'mode'">
        <div class="card accent-teal" style="margin-bottom:12px;">
          <div class="card-title"><span><BreezeIcon name="languages" :size="14" /> App Language / Uygulama Dili / App-Sprache</span></div>
          <div class="card-sub">Switch the entire Ultimate Control Center interface live (also accessible in 1 click from the TopBar EN/TR/DE pill).</div>
          <div class="btn-row" style="margin-top:8px;flex-wrap:wrap;">
            <button
              v-for="lg in SUPPORTED_UI_LANGS"
              :key="lg.code"
              type="button"
              class="btn btn-teal"
              :class="uiLang === lg.code ? 'tab-active' : 'tab-idle'"
              @click="setUiLanguage(lg.code)"
            >
              <strong>{{ lg.short }}</strong> — {{ lg.nativeLabel }}
            </button>
          </div>
        </div>

        <div class="card accent-cyan" style="margin-bottom:12px;">
          <div class="card-title"><span>UI Experience Mode (1-Click Switch Anytime)</span></div>
          <div class="grid-2" style="gap:10px;margin-top:8px;">
            <div
              class="card"
              style="cursor:pointer;padding:11px 13px;"
              :class="store.uiMode === 'streamlined' ? 'accent-emerald' : 'accent-cyan'"
              @click="setExperienceMode('streamlined')"
            >
              <div style="font-weight:800;font-size:13.5px;display:flex;justify-content:space-between;">
                <span>Streamlined Mode</span>
                <span v-if="store.uiMode === 'streamlined'" class="badge badge-emerald">Active</span>
                <span v-else class="badge badge-cyan">Select</span>
              </div>
              <div style="font-size:11.5px;color:var(--text-muted);margin-top:4px;">
                Clean, zero-clutter everyday UI ideal for friends &amp; couch sessions. Tucks engineering knobs cleanly while keeping 1-click Play, Watch Together &amp; Auto-Tune front and center.
              </div>
            </div>

            <div
              class="card"
              style="cursor:pointer;padding:11px 13px;"
              :class="store.uiMode !== 'streamlined' ? 'accent-copper' : 'accent-cyan'"
              @click="setExperienceMode('cockpit')"
            >
              <div style="font-weight:800;font-size:13.5px;display:flex;justify-content:space-between;">
                <span>Power-User Cockpit Mode</span>
                <span v-if="store.uiMode !== 'streamlined'" class="badge badge-copper">Active</span>
                <span v-else class="badge badge-cyan">Select</span>
              </div>
              <div style="font-size:11.5px;color:var(--text-muted);margin-top:4px;">
                Exposes all hardware telemetry, driver diagnostics, folder scanners, custom overrides, and low-level tuning controls immediately.
              </div>
            </div>
          </div>
        </div>

        <div class="card accent-purple">
          <div class="card-title"><span>Color Palette &amp; Contrast Theme</span></div>
          <div class="btn-row" style="margin-top:8px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-cyan" :class="activeTheme === 'breeze-dark' ? 'tab-active' : 'tab-idle'" title="Default KDE Plasma 6 Breeze Dark theme" @click="setTheme('breeze-dark')">Breeze Dark</button>
            <button class="btn btn-sm btn-indigo" :class="activeTheme === 'linear' ? 'tab-active' : 'tab-idle'" title="Deep Linear Obsidian high-contrast dark theme" @click="setTheme('linear')">Linear Obsidian</button>
            <button class="btn btn-sm btn-emerald" :class="activeTheme === 'oled-black' ? 'tab-active' : 'tab-idle'" title="True 0-nit pure black OLED living-room theme" @click="setTheme('oled-black')">0-Nit OLED Black</button>
            <button class="btn btn-sm btn-amber" :class="activeTheme === 'breeze-light' ? 'tab-active' : 'tab-idle'" title="Daylight-readable KDE Breeze Light theme" @click="setTheme('breeze-light')">Breeze Light</button>
          </div>
          <div v-if="cssState.presets?.length" style="margin-top:10px;">
            <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:6px;">Optional Accent Skin Overlay:</div>
            <div class="btn-row" style="flex-wrap:wrap;">
              <button
                v-for="p in cssState.presets"
                :key="p.id"
                class="chip purple"
                :class="{ active: cssState.activePresetId === p.id }"
                :title="`Apply '${p.name}' CSS accent overlay`"
                @click="applyCssPreset(p.id)"
              >{{ p.name }}</button>
            </div>
          </div>
        </div>
      </div>

      <!-- TAB 2: CUSTOMIZE SIDEBAR TABS & TOPBAR PILLS -->
      <div v-else-if="subTab === 'sidebar'">
        <div class="card accent-emerald" style="margin-bottom:12px;">
          <div class="card-title">
            <span>Smart TopBar Chrome &amp; Quick-Action Buttons</span>
            <div class="btn-row">
              <button class="btn btn-sm btn-cyan" title="Rename, recolor, reorder, or add custom TopBar buttons" @click="openFullButtonStudio('buttons')">Rename / Add Buttons →</button>
              <button class="btn btn-sm btn-amber" title="Restore all default TopBar &amp; Sidebar items" @click="resetLayoutDefaults">Reset Defaults</button>
            </div>
          </div>
          <label class="setting-row" style="cursor:pointer;padding:6px 0;">
            <span>Auto-hide irrelevant TopBar hardware pills (e.g. hide <code>TV: Standby</code> on single-monitor PCs &amp; <code>Pad</code> when 0 gamepads connected)</span>
            <input type="checkbox" v-model="autoHideHardwarePills" />
          </label>
          <div style="font-size:11.2px;color:var(--text-muted);margin-top:6px;">TopBar Chrome Sections (Click to Toggle Visibility):</div>
          <div class="btn-row" style="margin-top:5px;flex-wrap:wrap;">
            <button
              v-for="ch in TOPBAR_CHROME_ITEMS"
              :key="ch.id"
              type="button"
              class="btn btn-sm"
              :class="[`btn-${ch.hue}`, !(hiddenTopActions || []).includes(ch.id) ? 'tab-active' : 'tab-idle']"
              :title="`Toggle ${ch.label} in the TopBar`"
              @click="toggleChromeItem(ch.id)"
            >
              <BreezeIcon :name="!(hiddenTopActions || []).includes(ch.id) ? 'check' : 'eye'" :size="11" />
              {{ ch.label }}
            </button>
          </div>
          <div v-if="dynamicTopButtons.length" style="font-size:11.2px;color:var(--text-muted);margin-top:9px;">TopBar Quick-Action Buttons (Synced Live with Button Studio):</div>
          <div v-if="dynamicTopButtons.length" class="btn-row" style="margin-top:5px;flex-wrap:wrap;">
            <button
              v-for="tb in dynamicTopButtons"
              :key="tb.id"
              type="button"
              class="btn btn-sm"
              :class="[`btn-${tb.hue || 'cyan'}`, tb.visible !== false ? 'tab-active' : 'tab-idle']"
              :title="`Show or hide '${tb.label}' in the TopBar`"
              @click="toggleQuickTopButton(tb)"
            >
              <BreezeIcon :name="tb.visible !== false ? 'check' : 'eye'" :size="11" />
              {{ tb.label }}
            </button>
          </div>
        </div>

        <div class="card accent-indigo">
          <div class="card-title"><span>Pin, Hide &amp; Reorder Sidebar Navigation Tabs</span></div>
          <div style="max-height:300px;overflow-y:auto;display:flex;flex-direction:column;gap:5px;margin-top:8px;">
            <div
              v-for="(row, idx) in orderedSidebarRows"
              :key="row.id"
              style="display:flex;justify-content:space-between;align-items:center;padding:6px 10px;background:var(--surface-row);border-radius:7px;"
            >
              <label style="display:flex;align-items:center;gap:8px;cursor:pointer;font-size:12.5px;font-weight:600;">
                <input
                  type="checkbox"
                  :disabled="['tab-overview', 'tab-setup', 'tab-customize', 'tab-manual'].includes(row.id)"
                  :checked="!(hiddenNavTabs || []).includes(row.id)"
                  @change="toggleSidebarTab(row.id)"
                />
                <span :style="(hiddenNavTabs || []).includes(row.id) ? 'opacity:0.45;text-decoration:line-through;' : ''">{{ row.label }}</span>
              </label>
              <div class="btn-row">
                <button class="btn btn-sm btn-cyan" :disabled="idx === 0" title="Move Sidebar Tab Up" @click="moveSidebarTab(row.id, -1)"><BreezeIcon name="arrow-up" :size="12" /></button>
                <button class="btn btn-sm btn-cyan" :disabled="idx === orderedSidebarRows.length - 1" title="Move Sidebar Tab Down" @click="moveSidebarTab(row.id, 1)"><BreezeIcon name="arrow-down" :size="12" /></button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- TAB 3: CUSTOM CSS & SHAREABLE FRIEND PACK -->
      <div v-else>
        <div class="card accent-teal" style="margin-bottom:12px;">
          <div class="card-title">
            <span>Unified Shareable Friend Pack &amp; 1-File Friend <code>.EXE</code></span>
            <button class="btn btn-sm btn-purple" title="Personalize Friend Name, language, scoped room token, or build a Clean Friend .EXE / .ZIP" @click="openFullButtonStudio('portability')">Friend .EXE &amp; .ZIP Studio →</button>
          </div>
          <div class="card-sub">
            Bundles your Scenes, Reversible Custom Optimizations, Dossier Links, Media Indexers, Automation Rules &amp; revocable Cloud Room Invite — with <strong>zero private local paths, zero API keys, and zero personal history</strong>.
          </div>
          <div class="btn-row" style="margin-top:8px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-emerald" :disabled="popoverFriendExeBusy" title="Compile a single self-extracting Friend .EXE with revocable room token &amp; Friend Pack" @click="buildQuickFriendExeFromPopover">
              <BreezeIcon name="sparkles" :size="12" /> {{ popoverFriendExeBusy ? 'Building .EXE…' : 'Build 1-File Friend .EXE' }}
            </button>
            <button class="btn btn-sm btn-teal" title="Download sanitized .ucc-friendpack.json file" @click="exportFriendPack">Export My Friend Pack</button>
            <input ref="friendPackInputRef" type="file" accept=".json" style="display:none;" @change="importFriendPack" />
            <button class="btn btn-sm btn-cyan" title="Import a friend's .ucc-friendpack.json file safely" @click="friendPackInputRef?.click()">Import Friend Pack</button>
          </div>
        </div>

        <div class="card accent-purple">
          <div class="card-title">
            <span>Live Custom CSS Override</span>
            <button class="btn btn-sm btn-emerald" title="Save and apply custom CSS stylesheet immediately" @click="saveCustomCss">Apply Custom CSS</button>
          </div>
          <textarea v-model="cssState.customCss" class="input" rows="6" placeholder="/* Optional custom CSS variables or styling */" style="width:100%;margin-top:8px;font-family:Consolas,monospace;font-size:11.5px;"></textarea>
        </div>
      </div>
    </div>
  </div>
</template>
