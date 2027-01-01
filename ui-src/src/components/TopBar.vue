<script setup>
import ExperiencePanel from './ExperiencePanel.vue';
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { store, TAB_TITLES, api, notify, sysToggle, refreshAll, sendHostMsg, switchTab, navigateToFeature, executeCustomQuickButton, goBack, goForward, canGoBack, canGoForward, toggleMasterPopupsQuick } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';
import { useViewPref } from '../utils/viewPrefs';
import { startVisibilityAwarePoll } from '../utils/visibilityPoll';
import { uiLang, currentLangMeta, cycleUiLanguage, t } from '../composables/useI18n';

const activeTheme = useViewPref('app', 'theme', 'breeze-dark');
const autoHideHardwarePills = useViewPref('layout', 'autoHideHardwarePills', true);
const hiddenTopActions = useViewPref('layout', 'hiddenTopActions', []);
const omniboxSearchKey = useViewPref('shortcuts', 'omniboxSearchKey', 'Ctrl+K');
const crestOpen = ref(false);
const releaseVersion = ref('');
let releasePoll = null;
async function readReleaseNotice() {
  try {
    const data = await api('/api/ecosystem/updater/progress');
    const next = data?.lastCheck?.updateAvailable ? data.lastCheck.latestVersion : '';
    if (next && next !== releaseVersion.value) notify('UCC v' + next + ' is available in Update Center.');
    releaseVersion.value = next;
  } catch { /* Optional, retried when the window is visible. */ }
}
const appVersionLabel = computed(() => {
  const version = store.dash?.appVersion;
  return [version && 'v' + version].filter(Boolean).join(' · ');
});

function switchUiLangQuick() {
  const next = cycleUiLanguage();
  const names = { en: 'Language: English', tr: 'Dil: Türkçe', de: 'Sprache: Deutsch' };
  notify(names[next] || next);
}

function isTopChromeVisible(id) {
  const hidden = Array.isArray(hiddenTopActions.value) ? hiddenTopActions.value : [];
  return !hidden.includes(id);
}

function isTopActionVisible(id) {
  const hidden = Array.isArray(hiddenTopActions.value) ? hiddenTopActions.value : [];
  const legacyId = String(id || '').replace(/^top_/, '');
  return !hidden.includes(id) && !hidden.includes(legacyId);
}

const customTopButtons = computed(() => {
  const arr = store.customization?.state?.topBarButtons;
  if (!Array.isArray(arr) || !arr.length) return null;
  // Single source of truth: TopBar quick buttons are governed solely by user-customization.json `visible` (hiddenTopActions only controls chrome_* items!)
  return arr.filter(b => b.visible !== false);
});

function topBtnDynamicClass(btn) {
  if (btn.id === 'top_downloads' || btn.actionPayload === 'tab-downloads') {
    return store.activeDownloadsCount > 0 ? 'btn-emerald' : `btn-${btn.hue || 'indigo'}`;
  }
  if (btn.id === 'top_osd' || btn.actionType === 'overlay_toggle') {
    return overlayVisible.value ? 'btn-emerald' : `btn-${btn.hue || 'copper'}`;
  }
  return `btn-${btn.hue || 'cyan'}`;
}

function topBtnLabel(btn) {
  if ((btn.id === 'top_downloads' || btn.actionPayload === 'tab-downloads') && store.activeDownloadsCount > 0) {
    return `${btn.label} (${store.activeDownloadsCount})`;
  }
  return btn.label;
}
function applyTheme(t) {
  activeTheme.value = t;
  document.documentElement.dataset.theme = t;
}

let batTimer = null;
const overlayVisible = ref(false);
const overlayMode = ref('Full');
const unresolvedFaultCount = ref(0);
const criticalFaultCount = ref(0);
const householdState = ref(null);
const maintenanceBanner = ref('');
const dismissedMaintenanceText = ref('');

async function pollHotConfigBanner() {
  try {
    const hc = await api('/api/wave5/hot-config');
    const txt = String(hc?.effectiveFlags?.maintenanceBanner ?? hc?.maintenanceBanner ?? '').trim();
    maintenanceBanner.value = txt;
  } catch {}
}

const activeMaintenanceBanner = computed(() => {
  const txt = maintenanceBanner.value;
  if (!txt || txt === dismissedMaintenanceText.value) return '';
  return txt;
});

async function loadHouseholdPill() {
  try {
    const p = await api('/api/ecosystem/profiles/state');
    if (p?.ok) {
      householdState.value = p;
      store.householdProfiles = p;
    }
  } catch {}
}

async function cycleHouseholdProfile() {
  const list = householdState.value?.profiles || [];
  if (list.length < 2) {
    navigateToFeature({ tab: 'tab-customize', subTab: 'profiles_sounds' });
    return;
  }
  const idx = list.findIndex(x => x.id === householdState.value.activeProfileId);
  const next = list[(idx + 1) % list.length];
  const r = await api('/api/ecosystem/profiles/switch', { profileId: next.id });
  if (r?.state) {
    householdState.value = r.state;
    store.householdProfiles = r.state;
  }
  notify(r?.message || `Switched active profile to ${next.displayName}.`, !r?.ok);
}

function onProfileChanged(e) {
  if (e?.detail?.ok) {
    householdState.value = e.detail;
    store.householdProfiles = e.detail;
  }
  else loadHouseholdPill();
}

async function pollOverlayStatus() {
  try {
    const o = await api('/api/overlay/status');
    if (o?.ok) {
      overlayVisible.value = !!o.config?.enabled;
      overlayMode.value = o.config?.mode || 'Full';
    }
  } catch {}
}

async function pollFaultBus() {
  try {
    const f = await api('/api/diagnostics/faults?all=0');
    if (f?.ok) {
      unresolvedFaultCount.value = f.unresolvedCount || 0;
      criticalFaultCount.value = f.criticalCount || 0;
      store.doctorFaultCount = unresolvedFaultCount.value;
    }
  } catch {}
}

async function toggleOverlayQuick() {
  try {
    const r = await api('/api/overlay/toggle', {});
    if (r?.ok) {
      overlayVisible.value = !!r.config?.enabled;
      overlayMode.value = r.config?.mode || 'Full';
      window.dispatchEvent(new CustomEvent('ucc-overlay-changed', { detail: r }));
      notify(`Performance Overlay ${overlayVisible.value ? `ON (${overlayMode.value})` : 'OFF'} — Ctrl+Alt+O`);
    }
  } catch (err) {
    notify(`Overlay toggle failed: ${err?.message || err}`, true);
  }
}

function onOverlayChanged(e) {
  const d = e?.detail;
  if (d?.ok) {
    overlayVisible.value = !!d.config?.enabled;
    overlayMode.value = d.config?.mode || 'Full';
  } else {
    pollOverlayStatus();
  }
}

const notifiedLowBatterySlots = new Set();

async function pollControllersAndUndo() {
  try {
    const [b, u] = await Promise.all([api('/api/controllers/battery'), api('/api/undo/state'), pollOverlayStatus(), pollFaultBus(), pollHotConfigBanner()]);
    if (b?.ok) {
      store.controllerBatteries = b.controllers || [];
      const activeLowSlots = new Set();
      for (const c of store.controllerBatteries) {
        if (c.isLowBattery) {
          activeLowSlots.add(c.slot);
          if (!notifiedLowBatterySlots.has(c.slot)) {
            notifiedLowBatterySlots.add(c.slot);
            notify(`Low Battery on Controller ${c.slot} (${c.batteryLevel} ~${c.batteryPct}%)!`, true);
          }
        }
      }
      for (const s of Array.from(notifiedLowBatterySlots)) {
        if (!activeLowSlots.has(s)) notifiedLowBatterySlots.delete(s);
      }
    }
    if (u?.ok) store.undoState = u;
  } catch {}
}

const backTitle = computed(() => {
  if (!canGoBack()) return 'Back (Alt+Left)';
  const id = store.navHistory[store.navIndex - 1];
  return `Back to ${TAB_TITLES[id] || id} (Alt+Left)`;
});
const fwdTitle = computed(() => {
  if (!canGoForward()) return 'Forward (Alt+Right)';
  const id = store.navHistory[store.navIndex + 1];
  return `Forward to ${TAB_TITLES[id] || id} (Alt+Right)`;
});

function onGlobalKeyNav(e) {
  if (e.altKey && !e.ctrlKey && !e.shiftKey && e.key === 'ArrowLeft') {
    e.preventDefault();
    goBack();
  } else if (e.altKey && !e.ctrlKey && !e.shiftKey && e.key === 'ArrowRight') {
    e.preventDefault();
    goForward();
  }
}

function onGlobalMouseNav(e) {
  if (e.button === 3) { e.preventDefault(); goBack(); }
  else if (e.button === 4) { e.preventDefault(); goForward(); }
}

const commands=ref(null);
const canGoLeft=ref(false),canGoRight=ref(false);
let commandObserver;
function refreshCommands(){
  const row=commands.value;
  if(!row)return;
  canGoLeft.value=row.scrollLeft>1;
  canGoRight.value=row.scrollWidth-row.clientWidth-row.scrollLeft>1;
}
function moveCommands(dir){commands.value?.scrollBy({left:dir*Math.max(160,commands.value.clientWidth*0.8),behavior:'smooth'});}
function wheelCommands(e){
  const row=commands.value;
  if(!row || !e.deltaY || e.ctrlKey || row.scrollWidth<=row.clientWidth)return;
  row.scrollLeft+=e.deltaY*(e.deltaMode===1?18:1);
  e.preventDefault();
}
onMounted(() => {
  commandObserver=new ResizeObserver(refreshCommands);
  if(commands.value){
    commandObserver.observe(commands.value);
    for(const child of commands.value.children)commandObserver.observe(child);
    refreshCommands();
  }
  applyTheme(activeTheme.value || 'breeze-dark');
  pollControllersAndUndo();
  loadHouseholdPill();
  releasePoll = startVisibilityAwarePoll(readReleaseNotice, 20000);
  batTimer = startVisibilityAwarePoll(pollControllersAndUndo, 15000);
  window.addEventListener('keydown', onGlobalKeyNav);
  window.addEventListener('mouseup', onGlobalMouseNav);
  window.addEventListener('ucc-overlay-changed', onOverlayChanged);
  window.addEventListener('ucc-profile-changed', onProfileChanged);
});

onUnmounted(() => {
  commandObserver?.disconnect();
  releasePoll?.stop();
  batTimer?.stop();
  batTimer = null;
  window.removeEventListener('keydown', onGlobalKeyNav);
  window.removeEventListener('mouseup', onGlobalMouseNav);
  window.removeEventListener('ucc-overlay-changed', onOverlayChanged);
  window.removeEventListener('ucc-profile-changed', onProfileChanged);
});

const displayLabel = computed(() => {
  const d = store.dash?.display;
  return d?.width && d.height && d.hz ? `${d.width}×${d.height} @ ${d.hz}Hz` : 'Display…';
});

const gpuLabel = computed(() => {
  const g = store.dash?.gpu;
  if (!g) return 'GPU…';
  if(g.telemetry?.ok && g.telemetry.maxClockMHz) return 'Limit '+g.telemetry.maxClockMHz+' MHz';
  return g.profile && g.profile!=='Unconfirmed'?'Requested '+g.profile:'GPU';
});

const tvReachable = computed(() => !!store.dash?.tv?.reachable);
const showTvPill = computed(() => {
  if (!autoHideHardwarePills.value) return true;
  if (tvReachable.value) return true;
  return store.dash?.profile?.isOwnerRig !== false;
});
const showPadPill = computed(() => {
  if (!autoHideHardwarePills.value) return true;
  const hasPad = store.padCount > 0 || (store.controllerBatteries || []).length > 0;
  if (hasPad) return true;
  return store.dash?.profile?.isOwnerRig !== false && store.uiMode !== 'streamlined';
});

const padSummary = computed(() => {
  const bats = store.controllerBatteries || [];
  if (bats.length) {
    return bats.map(c => `P${c.slot}:${c.batteryLevel === 'Wired' ? 'USB' : c.batteryPct + '%'}`).join(' ');
  }
  return store.padCount > 0 ? `Pad (${store.padCount})` : 'Pad';
});

const hasLowBattery = computed(() => (store.controllerBatteries || []).some(c => c.isLowBattery));

async function undoLastSwitch() {
  notify('Reverting last Display / Audio / GPU switch...');
  const r = await api('/api/undo/revert', {});
  notify(r.message, !r.ok);
  refreshAll();
  pollControllersAndUndo();
}

async function panicDeskSolo() {
  const desk = store.dash?.profile?.deskDisplayLabel || 'Desk Display';
  notify(`Returning to ${desk} + Solo Primary Headset...`);
  const r = await api('/api/undo/desk-solo', {});
  notify(r.message, !r.ok);
  refreshAll();
  pollControllersAndUndo();
}
function onTopbarPointerDown(e) {
  if (e.button !== 0) return;
  if (e.target.closest('button, select, input, a, .tele-pill, .inline-status-pill, .omnibox-trigger')) return;
  if (e.detail === 2) {
    sendHostMsg('TOGGLE_MAXIMIZE');
    return;
  }
  sendHostMsg('DRAG_WINDOW');
}
</script>

<template>
  <header class="topbar" @pointerdown="onTopbarPointerDown">
    <div class="brand">
      <button
        type="button"
        class="btn btn-sm btn-cyan"
        @click="crestOpen = true"
        title="View full 3D SCIENTIA-FINITA emblem"
        style="padding:0;border:1px solid var(--accent-border);border-radius:7px;overflow:hidden;background:var(--bg-deep);width:32px;height:32px;min-height:32px;cursor:pointer;flex-shrink:0;box-shadow:0 0 10px var(--cyan-dim);display:flex;align-items:center;justify-content:center;"
      >
        <img src="/logo-icon.png" alt="Logo" style="width:32px;height:32px;object-fit:cover;display:block;" />
      </button>
      <div>
        <div class="brand-title">Ultimate Control Center</div>
        <div class="brand-sub">{{ appVersionLabel }} • {{ store.uiMode === 'streamlined' ? t('brand.streamlined') : t('brand.cockpit') }}</div>
      </div>
    </div>

    <div v-if="isTopChromeVisible('chrome_nav')" style="display:flex;align-items:center;gap:3px;flex-shrink:0;" aria-label="Page navigation">
      <button class="btn btn-sm btn-cyan topbar-win-btn" :disabled="!canGoBack()" :title="backTitle" @click="goBack">
        <BreezeIcon name="arrow-left" :size="13" />
      </button>
      <button class="btn btn-sm btn-cyan topbar-win-btn" :disabled="!canGoForward()" :title="fwdTitle" @click="goForward">
        <BreezeIcon name="arrow-right" :size="13" />
      </button>
    </div>

    <button v-if="isTopChromeVisible('chrome_search')" class="btn btn-sm btn-purple omnibox-trigger" @click="store.omniboxOpen = true" :title="`Omnibox Command & Universal Library Search (${omniboxSearchKey})`">
      <BreezeIcon name="search" :size="13" />
      <span>{{ t('top.search') }}</span>
      <span class="omnibox-kbd">{{ omniboxSearchKey }}</span>
    </button>

    <!-- Optional Remote Hot-Config Maintenance Banner (/api/wave5/hot-config) -->
    <div
      v-if="activeMaintenanceBanner"
      class="tele-pill tele-gold"
      style="display:inline-flex;align-items:center;gap:6px;max-width:340px;border-color:var(--amber);background:var(--amber-dim);color:var(--text-amber);"
      :title="activeMaintenanceBanner"
    >
      <BreezeIcon name="activity" :size="12" />
      <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-weight:700;">{{ activeMaintenanceBanner }}</span>
      <button
        type="button"
        style="background:none;border:none;color:var(--text-amber);cursor:pointer;padding:0 2px;font-weight:800;line-height:1;"
        title="Dismiss maintenance notice"
        @click.stop="dismissedMaintenanceText = activeMaintenanceBanner"
      >×</button>
    </div>

    <!-- Non-Blocking Inline Status Pill (click opens Live Events & All Applied drawer) -->
    <div
      v-if="isTopChromeVisible('chrome_status')"
      class="inline-status-pill"
      :class="{ err: store.inlineStatus.isError }"
      title="Live Status — Click to open All Applied Changes, Live Feed &amp; Pop-Up Toggles"
      @click="store.eventDrawerOpen = true; store.unreadEventCount = 0"
    >
      <span class="tele-dot" :class="{ rose: store.inlineStatus.isError }"></span>
      <span class="inline-status-text">{{ store.inlineStatus.text }}</span>
    </div>

    <div v-if="isTopChromeVisible('chrome_telemetry')" class="telemetry-strip">
      <div class="tele-pill tele-cyan" title="Active Display — Click to open Displays & TV settings" style="cursor:pointer;" @click="switchTab('tab-displays')"><span class="tele-dot"></span><span>{{ displayLabel }}</span></div>
      <div class="tele-pill tele-copper" title="Reported driver limit or saved profile request · Performance & Drivers" style="cursor:pointer;" @click="switchTab('tab-perf')"><span class="tele-dot"></span><span>{{ gpuLabel }}</span></div>
      <div v-if="showTvPill" class="tele-pill tele-gold" title="Smart TV Network Power Status — Click to open Displays & TV" style="cursor:pointer;" @click="switchTab('tab-displays')">
        <span class="tele-dot" :class="{ off: !tvReachable }"></span>
        <span>TV: {{ tvReachable ? 'On' : 'Standby' }}</span>
      </div>
      <div
        v-if="showPadPill"
        class="tele-pill tele-pink"
        :style="hasLowBattery ? 'border-color:var(--rose);color:var(--text-rose);' : ''"
        title="Live Dual-Controller XInput Battery + Co-Op Hub (Back+L3 toggles Couch Mouse Mode!)"
        @click="navigateToFeature({ tab: 'tab-games', subTab: 'coop' })"
        style="cursor:pointer;"
      >
        <span class="tele-dot" :class="{ off: store.padCount === 0 && !store.controllerBatteries.length, rose: hasLowBattery }"></span>
        <span>{{ padSummary }}</span>
      </div>
      <div
        v-if="householdState?.enabled && householdState?.showProfilePillInTopBar && householdState?.activeProfile"
        class="tele-pill tele-purple"
        style="cursor:pointer;"
        title="Active Household Profile — Click to cycle profiles (toggleable in System -> Ecosystem Hub)"
        @click="cycleHouseholdProfile"
      >
        <span class="tele-dot"></span>
        <span>{{ householdState.activeProfile.displayName }}</span>
      </div>
    </div>

    <button v-if="canGoLeft" type="button" class="btn btn-sm" aria-label="Previous toolbar actions" @click="moveCommands(-1)">‹</button>
    <div ref="commands" class="topbar-actions" @wheel="wheelCommands" @scroll.passive="refreshCommands">
      <ExperiencePanel />
      <button v-if="releaseVersion" class="btn btn-sm btn-emerald" title="Update Center" @click="navigateToFeature({ tab: 'tab-doctor', subTab: 'updater' })">
        <BreezeIcon name="download" :size="13" /> v{{ releaseVersion }}
      </button>
      <button
        type="button"
        class="btn btn-sm"
        :class="store.notifState?.popupsMasterEnabled ? (store.unreadEventCount > 0 ? 'btn-emerald' : 'btn-cyan') : 'btn-amber'"
        @click="store.eventDrawerOpen = !store.eventDrawerOpen; store.unreadEventCount = 0"
        @contextmenu.prevent="toggleMasterPopupsQuick"
        :title="store.notifState?.popupsMasterEnabled
          ? 'Live Event Pop-Ups ON — Click for All Applied &amp; Toggles (Right-click to Mute Pop-Ups)'
          : 'Live Event Pop-Ups MUTED — Click for All Applied &amp; Toggles (Right-click to Enable Pop-Ups)'"
      >
        <BreezeIcon :name="store.notifState?.popupsMasterEnabled ? 'bell' : 'bell-off'" :size="12" />
        <span v-if="store.unreadEventCount > 0">{{ store.unreadEventCount > 99 ? '99+' : store.unreadEventCount }}</span>
      </button>
      <button
        v-if="unresolvedFaultCount > 0"
        class="btn btn-sm"
        :class="criticalFaultCount > 0 ? 'btn-rose btn-solid' : 'btn-amber btn-solid'"
        @click="navigateToFeature({ tab: 'tab-doctor', subTab: 'doctor' })"
        :title="`Runtime Fault Bus captured ${unresolvedFaultCount} background exception(s) — click to inspect & 1-click Auto-Repair in Diagnostics & Doctor`"
      >
        <BreezeIcon name="activity" :size="12" /> {{ unresolvedFaultCount }} Fault{{ unresolvedFaultCount > 1 ? 's' : '' }}
      </button>
      <button
        v-if="store.undoState?.hasSnapshot"
        class="btn btn-sm btn-amber"
        @click="undoLastSwitch"
        :title="`Undo: ${store.undoState.snapshot?.triggerLabel} (${store.undoState.snapshot?.capturedAt})`"
      >{{ t('top.undo') }}</button>
      <button
        type="button"
        class="btn btn-sm btn-cyan"
        @click="switchTab('tab-manual')"
        title="Open Interactive Manual, Step-by-Step Playbooks &amp; Live Diagnostic Probes (F1)"
      >
        <BreezeIcon name="book-open" :size="12" /> <span class="topbar-btn-lbl">{{ t('top.manual', 'Manual') }}</span>
      </button>
      <button
        type="button"
        class="btn btn-sm btn-teal"
        @click="switchUiLangQuick"
        :title="t('top.langTitle')"
      >
        <BreezeIcon name="languages" :size="12" /> {{ currentLangMeta.short }}
      </button>
      <button
        class="btn btn-sm btn-purple"
        @click="store.layoutPopoverOpen = !store.layoutPopoverOpen"
        title="Experience Mode (Streamlined / Cockpit), Language, UI Theme, Sidebar Pin/Order &amp; Friend Pack"
      >
        <BreezeIcon name="sliders" :size="12" /> <span class="topbar-btn-lbl">{{ t('top.layout') }}</span>
      </button>
      <template v-if="customTopButtons">
        <button
          v-for="tb in customTopButtons"
          :key="tb.id"
          class="btn btn-sm"
          :class="topBtnDynamicClass(tb)"
          :title="tb.tooltip || tb.label"
          @click="executeCustomQuickButton(tb, { panicDeskSolo, toggleOverlayQuick })"
        >
          <BreezeIcon v-if="tb.icon" :name="tb.icon" :size="12" />
          <BreezeIcon v-else-if="tb.id === 'top_downloads' || tb.actionPayload === 'tab-downloads'" name="download" :size="12" />
          {{ topBtnLabel(tb) }}
        </button>
      </template>
      <template v-else>
        <button
          v-if="isTopActionVisible('downloads')"
          class="btn btn-sm"
          :class="store.activeDownloadsCount > 0 ? 'btn-emerald' : 'btn-indigo'"
          @click="switchTab('tab-downloads')"
          title="Steam-Style Downloads & Queue Manager (Music, Films, TV, Games, Steam & qBittorrent)"
        >
          <BreezeIcon name="download" :size="12" /> <span class="topbar-btn-lbl">Downloads</span>{{ store.activeDownloadsCount > 0 ? ` (${store.activeDownloadsCount})` : '' }}
        </button>
        <button
          v-if="isTopActionVisible('osd')"
          class="btn btn-sm"
          :class="overlayVisible ? 'btn-emerald' : 'btn-copper'"
          @click="toggleOverlayQuick"
          :title="`Performance Overlay — Toggle ${overlayMode} FPS, 1% Low, Frame-Time Graph & Temps (Ctrl+Alt+O)`"
        >OSD</button>
        <button
          v-if="isTopActionVisible('capture')"
          class="btn btn-sm btn-teal"
          @click="navigateToFeature({ tab: 'tab-perf', subTab: 'overlays' })"
          title="Unified Overlays &amp; Capture — GPU Game Recording (Ctrl+Alt+R), Clip Replay (Ctrl+Alt+B) &amp; Pinned In-Game Notes/Timer (Ctrl+Alt+N)"
        >Rec &amp; Notes</button>
        <button v-if="isTopActionVisible('desk')" class="btn btn-sm btn-cyan" @click="panicDeskSolo" :title="`1-Click Back to Desk Solo (${store.dash?.profile?.deskDisplayLabel || 'Desk Display'} + Solo Headset, GPU settings preserved)`">Desk</button>
        <button v-if="isTopActionVisible('tv')" class="btn btn-sm btn-gold" @click="store.tvMode = !store.tvMode" :title="`Launch 10-Foot Controller Big-Picture Mode for ${store.dash?.profile?.tvDisplayLabel || 'TV Display'}`">TV</button>
        <button v-if="isTopActionVisible('display')" class="btn btn-sm btn-cyan" @click="sysToggle('switchDisplay', { mode: 'Toggle' })" :title="`Switch ${store.dash?.profile?.deskDisplayLabel || 'Desk Display'} <-> ${store.dash?.profile?.tvDisplayLabel || 'TV Display'} (Ctrl+Alt+T)`">Display</button>
      </template>
    </div>

    <button v-if="canGoRight" type="button" class="btn btn-sm" aria-label="More toolbar actions" @click="moveCommands(1)">›</button>
    <div class="topbar-win-controls">
      <button v-if="isTopChromeVisible('chrome_refresh')" class="btn btn-sm btn-teal topbar-win-btn" @click="refreshAll" title="Refresh All Live Sensors &amp; Libraries"><BreezeIcon name="refresh" :size="13" /></button>
      <button class="btn btn-sm btn-purple topbar-win-btn" @click="sendHostMsg('MINIMIZE_TRAY')" title="Hide Quietly to System Tray (Ctrl+Shift+Space)"><BreezeIcon name="chevron-down" :size="13" /></button>
      <button class="btn btn-sm btn-amber btn-solid topbar-win-btn" @click="sendHostMsg('MINIMIZE_WINDOW')" @contextmenu.prevent="sendHostMsg('MINIMIZE_TRAY')" title="Minimize to Taskbar (Right-click to Hide to System Tray)"><BreezeIcon name="minus" :size="13" /></button>
      <button class="btn btn-sm btn-cyan topbar-win-btn" @click="sendHostMsg('TOGGLE_MAXIMIZE')" title="Maximize / Restore Window"><BreezeIcon name="maximize" :size="13" /></button>
      <button class="btn btn-sm btn-rose topbar-win-btn" @click="sendHostMsg('QUIT_APP')" title="Close Application"><BreezeIcon name="x" :size="13" /></button>
    </div>

    <!-- Full 3D Emblem Crest Lightbox -->
    <div v-if="crestOpen" class="modal-backdrop" @click.self="crestOpen = false" style="z-index:1200;">
      <div class="modal-box" style="max-width:520px;text-align:center;background:var(--bg-card);border:1px solid var(--accent-border);">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
          <strong style="color:var(--text-main);font-size:14px;">{{ store.dash?.profile?.isOwnerRig === true ? 'SCIENTIA-FINITA — ' : '' }}Ultimate Control Center {{ appVersionLabel }}</strong>
          <button class="btn btn-sm btn-rose" @click="crestOpen = false" title="Close Emblem Preview"><BreezeIcon name="x" :size="14" /></button>
        </div>
        <img src="/logo-full.png" alt="SCIENTIA-FINITA 3D Crest" style="width:100%;max-width:460px;height:auto;border-radius:10px;display:block;margin:0 auto;box-shadow:0 12px 36px rgba(0,0,0,0.6);" />
      </div>
    </div>
  </header>
</template>
