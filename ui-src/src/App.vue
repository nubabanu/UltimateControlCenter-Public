<script setup>
import { computed, defineAsyncComponent, onMounted, onUnmounted, ref, watch } from 'vue';
import { store, api, refreshAll, loadDashboard, pollDownloadsBadge, getAllNormalizedActiveDownloads, sendHostMsg, switchTab, startLiveEventStream, stopLiveEventStream } from './stores/appStore';
import { startGamepadEngine } from './composables/useGamepad';
import { handleGlobalJukeboxMediaKey, jukebox } from './composables/useJukebox';
import { initDiskViewPrefs, useViewPref } from './utils/viewPrefs';
import { startVisibilityAwarePoll } from './utils/visibilityPoll';
import { startDomI18nEngine } from './composables/useI18n';
import { confirmState, resolveConfirmModal } from './composables/useConfirm';

import TopBar from './components/TopBar.vue';
import SidebarNav from './components/SidebarNav.vue';
import JukeboxDock from './components/JukeboxDock.vue';
import GlobalHoverTooltip from './components/GlobalHoverTooltip.vue';
import LiveEventPopups from './components/LiveEventPopups.vue';
import ConfirmDialogModal from './components/ConfirmDialogModal.vue';
import CardContextMenu, { sharedCardMenu, hidePosterQuickMenu } from './components/CardContextMenu.vue';

const _loopbackChunkLoaders = [];
function lazyLoopbackComponent(loader) {
  _loopbackChunkLoaders.push(loader);
  return defineAsyncComponent(loader);
}

// Lazy-loaded heavy modals (mounted only on demand -> fast first paint + loopback pre-warmed!)
const AutoTuneModal = lazyLoopbackComponent(() => import('./components/AutoTuneModal.vue'));
const OmniboxModal = lazyLoopbackComponent(() => import('./components/OmniboxModal.vue'));
const GameStudioModal = lazyLoopbackComponent(() => import('./components/GameStudioModal.vue'));
const dossier = ref(null);
const FilmDossierModal = lazyLoopbackComponent(() => import('./components/FilmDossierModal.vue'));
const CollectionPickerModal = lazyLoopbackComponent(() => import('./components/CollectionPickerModal.vue'));
const PlayniteManagerModal = lazyLoopbackComponent(() => import('./components/PlayniteManagerModal.vue'));
const HydraManagerModal = lazyLoopbackComponent(() => import('./components/HydraManagerModal.vue'));
const DlcIntegrityModal = lazyLoopbackComponent(() => import('./components/DlcIntegrityModal.vue'));
const GameUpdateCenterModal = lazyLoopbackComponent(() => import('./components/GameUpdateCenterModal.vue'));
const SteamParityModal = lazyLoopbackComponent(() => import('./components/SteamParityModal.vue'));
const TvBigPictureOverlay = lazyLoopbackComponent(() => import('./components/TvBigPictureOverlay.vue'));
const ThemeAndLayoutPopover = lazyLoopbackComponent(() => import('./components/ThemeAndLayoutPopover.vue'));
const FirstRunWizardModal = lazyLoopbackComponent(() => import('./components/FirstRunWizardModal.vue'));
const AppliedEventsDrawer = lazyLoopbackComponent(() => import('./components/AppliedEventsDrawer.vue'));

import OccasionsDeckView from './views/OccasionsDeckView.vue';
const QuickContinueView = lazyLoopbackComponent(() => import('./views/QuickContinueView.vue'));
const AiAssistantView = lazyLoopbackComponent(() => import('./views/AiAssistantView.vue'));
const FriendsPartyView = lazyLoopbackComponent(() => import('./views/FriendsPartyView.vue'));
const BrainStatsSpaceView = lazyLoopbackComponent(() => import('./views/BrainStatsSpaceView.vue'));
const GamesHubView = lazyLoopbackComponent(() => import('./views/GamesHubView.vue'));
const CollectionsHubView = lazyLoopbackComponent(() => import('./views/CollectionsHubView.vue'));
const DownloadsCenterView = lazyLoopbackComponent(() => import('./views/DownloadsCenterView.vue'));
const DataCleanupView = lazyLoopbackComponent(() => import('./views/DataCleanupView.vue'));
const MusicQobuzView = lazyLoopbackComponent(() => import('./views/MusicQobuzView.vue'));
const CinemaTheaterView = lazyLoopbackComponent(() => import('./views/CinemaTheaterView.vue'));
const TvSeriesHubView = lazyLoopbackComponent(() => import('./views/TvSeriesHubView.vue'));
const PerformanceDriversView = lazyLoopbackComponent(() => import('./views/PerformanceDriversView.vue'));
const DriversSystemUpdatesView = lazyLoopbackComponent(() => import('./views/DriversSystemUpdatesView.vue'));
const AudioMicView = lazyLoopbackComponent(() => import('./views/AudioMicView.vue'));
const AllDevicesView = lazyLoopbackComponent(() => import('./views/AllDevicesView.vue'));
const DisplaysTvView = lazyLoopbackComponent(() => import('./views/DisplaysTvView.vue'));
const SetupConnectionsPortabilityView = lazyLoopbackComponent(() => import('./views/SetupConnectionsPortabilityView.vue'));
const CustomizationAutomationsView = lazyLoopbackComponent(() => import('./views/CustomizationAutomationsView.vue'));
const DiagnosticsDoctorHubView = lazyLoopbackComponent(() => import('./views/DiagnosticsDoctorHubView.vue'));
const InteractiveManualView = lazyLoopbackComponent(() => import('./views/InteractiveManualView.vue'));

// Sub-views inside GamesHub so switching Games sub-tabs also never waits on HTTP/1.1 sockets
[
  () => import('./views/GamesStudioView.vue'),
  () => import('./views/CloudDiscoveryView.vue'),
  () => import('./views/CoopLoungeView.vue'),
  () => import('./components/DrmFreeMultiplayerPanel.vue'),
  () => import('./views/VortexModsView.vue'),
  () => import('./views/GamesBatchTweaksView.vue'),
  () => import('./views/HydraSteamView.vue'),
  () => import('./components/DealsAndFreebiesRadarPanel.vue')
].forEach(fn => _loopbackChunkLoaders.push(fn));

const VIEW_MAP = {
  'tab-overview': OccasionsDeckView,
  'tab-quick': QuickContinueView,
  'tab-assistant': AiAssistantView,
  'tab-friends': FriendsPartyView,
  'tab-brain': BrainStatsSpaceView,
  'tab-games': GamesHubView,
  'tab-cinema': CinemaTheaterView,
  'tab-tvseries': TvSeriesHubView,
  'tab-music': MusicQobuzView,
  'tab-collections': CollectionsHubView,
  'tab-downloads': DownloadsCenterView,
  'tab-perf': PerformanceDriversView,
  'tab-drivers': DriversSystemUpdatesView,
  'tab-displays': DisplaysTvView,
  'tab-audio': AudioMicView,
  'tab-devices': AllDevicesView,
  'tab-cleanup': DataCleanupView,
  'tab-setup': SetupConnectionsPortabilityView,
  'tab-customize': CustomizationAutomationsView,
  'tab-doctor': DiagnosticsDoctorHubView,
  'tab-system': SetupConnectionsPortabilityView,
  'tab-manual': InteractiveManualView
};

const activeViewComponent = computed(() => VIEW_MAP[store.activeTab] || OccasionsDeckView);

const auraStyle = computed(() => ({
  backgroundImage: store.ambientAuraUrl ? `url("${store.ambientAuraUrl.replace(/"/g, '')}")` : 'none'
}));

let dashTimer = null;
let dlTimer = null;
let fastDlTimer = null;

watch(() => store.activeDownloadsCount > 0 || getAllNormalizedActiveDownloads().length > 0, (hasActive) => {
  if (hasActive && !fastDlTimer) {
    fastDlTimer = startVisibilityAwarePoll(pollDownloadsBadge, 1800);
  } else if (!hasActive && fastDlTimer) {
    fastDlTimer.stop();
    fastDlTimer = null;
  }
});

const isWindowMaximized = ref(false);
const omniboxSearchKey = useViewPref('shortcuts', 'omniboxSearchKey', 'Ctrl+K');

function matchesComboEvent(e, comboStr) {
  const target = String(comboStr || 'Ctrl+K').trim();
  if (!target || target === 'Off') return false;
  const parts = target.split('+').map(p => p.trim().toLowerCase()).filter(Boolean);
  const wantCtrl = parts.includes('ctrl') || parts.includes('control');
  const wantAlt = parts.includes('alt');
  const wantShift = parts.includes('shift');
  const wantWin = parts.includes('win') || parts.includes('meta');
  if (!!(e.ctrlKey || (!wantWin && e.metaKey)) !== wantCtrl) return false;
  if (!!e.altKey !== wantAlt) return false;
  if (!!e.shiftKey !== wantShift) return false;
  const mainKey = parts.find(p => !['ctrl', 'control', 'alt', 'shift', 'win', 'meta'].includes(p));
  if (!mainKey) return false;
  const code = String(e.code || '').toLowerCase();
  const key = String(e.key || '').toLowerCase();
  if (mainKey === 'space') return code === 'space' || key === ' ';
  if (code === `key${mainKey}` || code === `digit${mainKey}`) return true;
  return key === mainKey || code === mainKey;
}

function startWindowResize(edge) {
  if (isWindowMaximized.value || store.tvMode) return;
  sendHostMsg(`RESIZE_WINDOW:${edge}`);
}

function onHostWindowState(ev) {
  isWindowMaximized.value = !!ev?.detail?.maximized;
}

function onKeyDown(e) {
  // Pause global App shortcuts while user is actively capturing a new keybind in Sidebar or Shortcuts Studio
  if (window.__uccCapturingShortcut) return;
  if (confirmState.open) {
    if (e.key === 'Escape') { e.preventDefault(); resolveConfirmModal(false); }
    return;
  }
  if (e.key === 'F1') {
    e.preventDefault();
    switchTab('tab-manual');
    return;
  }
  if (e.key === 'MediaPlayPause' && (jukebox.active || store.activeTab === 'tab-music')) {
    e.preventDefault();
    handleGlobalJukeboxMediaKey('playPause');
    return;
  }
  if (e.key === 'MediaStop' && jukebox.active) {
    e.preventDefault();
    handleGlobalJukeboxMediaKey('stop');
    return;
  }
  if (e.key === 'MediaTrackNext' && jukebox.active) {
    e.preventDefault();
    handleGlobalJukeboxMediaKey('next');
    return;
  }
  if (e.key === 'MediaTrackPrevious' && jukebox.active) {
    e.preventDefault();
    handleGlobalJukeboxMediaKey('prev');
    return;
  }
  if (matchesComboEvent(e, omniboxSearchKey.value)) {
    e.preventDefault();
    store.omniboxOpen = !store.omniboxOpen;
  } else if (e.key === 'Escape') {
    if (sharedCardMenu.open) { hidePosterQuickMenu(); return; }
    if (store.tvMode) { store.tvMode = false; return; }
    const visibleBackdrops = [...document.querySelectorAll('.modal-backdrop')].filter(el => {
      const st = getComputedStyle(el);
      if (st.display === 'none' || st.visibility === 'hidden') return false;
      const r = el.getBoundingClientRect();
      return r.width > 10 && r.height > 10;
    });
    if (visibleBackdrops.length) {
      visibleBackdrops.sort((a, b) => (parseInt(getComputedStyle(a).zIndex, 10) || 0) - (parseInt(getComputedStyle(b).zIndex, 10) || 0));
      visibleBackdrops[visibleBackdrops.length - 1].click();
      return;
    }
    if (store.eventDrawerOpen) { store.eventDrawerOpen = false; store.unreadEventCount = 0; }
    else if (store.firstRunWizardOpen) store.firstRunWizardOpen = false;
    else if (store.layoutPopoverOpen) store.layoutPopoverOpen = false;
    else if (store.steamParityModal?.open) store.steamParityModal.open = false;
    else if (store.updatesModal?.open) store.updatesModal.open = false;
    else if (store.dlcModal?.open) store.dlcModal.open = false;
    else if (store.hydraModal?.open) store.hydraModal.open = false;
    else if (store.playniteModal?.open) store.playniteModal.open = false;
    else if (store.collectionModal.open) store.collectionModal.open = false;
    else if (store.autoTuneModal.open) store.autoTuneModal.open = false;
    else if (store.omniboxOpen) store.omniboxOpen = false;
    else if (store.gameStudioId) store.gameStudioId = null;
    else if (store.filmDossierId) dossier.value?.requestClose();
  }
}

function onPointerUpBlurRange(e) {
  const el = e?.target;
  if (el && el.tagName === 'INPUT' && el.type === 'range') {
    setTimeout(() => { try { el.blur(); } catch {} }, 0);
  }
}

function onOpenTvModeEvent() {
  store.tvMode = true;
}

const persistedUiMode = useViewPref('app', 'uiMode', 'cockpit');
const wizardCompleted = useViewPref('onboarding', 'wizardCompletedV9', false);

watch(persistedUiMode, (mode) => {
  const m = mode || 'cockpit';
  store.uiMode = m;
  document.documentElement.dataset.uimode = m;
});

onMounted(() => {
  window.addEventListener('keydown', onKeyDown);
  window.addEventListener('pointerup', onPointerUpBlurRange, true);
  window.addEventListener('ucc-open-tv-mode', onOpenTvModeEvent);
  window.addEventListener('ucc-window-state', onHostWindowState);
  initDiskViewPrefs();
  store.uiMode = persistedUiMode.value || 'cockpit';
  document.documentElement.dataset.uimode = store.uiMode;
  startDomI18nEngine();
  // Start fast /api/dashboard immediately (1 socket) while pre-warming local 127.0.0.1 view chunks on the remaining 5 sockets
  loadDashboard(false);
  Promise.allSettled(_loopbackChunkLoaders.map(fn => fn())).finally(() => {
    refreshAll();
    pollDownloadsBadge();
    startLiveEventStream();
  });
  setTimeout(() => { api('/api/autotune/experience-matrix?domain=game').catch(() => {}); }, 1800);
  dashTimer = startVisibilityAwarePoll(() => loadDashboard(false), 12000);
  dlTimer = startVisibilityAwarePoll(pollDownloadsBadge, 8000);
  startGamepadEngine();
});

onUnmounted(() => {
  stopLiveEventStream();
  window.removeEventListener('keydown', onKeyDown);
  window.removeEventListener('pointerup', onPointerUpBlurRange, true);
  window.removeEventListener('ucc-open-tv-mode', onOpenTvModeEvent);
  window.removeEventListener('ucc-window-state', onHostWindowState);
  dashTimer?.stop();
  dlTimer?.stop();
  fastDlTimer?.stop();
  dashTimer = null;
  dlTimer = null;
  fastDlTimer = null;
});
</script>

<template>
  <div class="app-layout">
    <TopBar />
    <SidebarNav />

    <main class="main-content">
      <div class="ambient-aura" :style="auraStyle"></div>
      <component :is="activeViewComponent" />
    </main>

    <JukeboxDock />

    <!-- Lazy-Mounted Global Modals (zero startup cost until opened!) -->
    <AutoTuneModal v-if="store.autoTuneModal?.open" />
    <OmniboxModal v-if="store.omniboxOpen" />
    <GameStudioModal v-if="store.gameStudioId" />
    <FilmDossierModal v-if="store.filmDossierId" :key="store.filmDossierId" ref="dossier" />
    <CollectionPickerModal v-if="store.collectionModal?.open" />
    <PlayniteManagerModal v-if="store.playniteModal?.open" />
    <HydraManagerModal v-if="store.hydraModal?.open" />
    <DlcIntegrityModal v-if="store.dlcModal?.open" />
    <GameUpdateCenterModal v-if="store.updatesModal?.open" />
    <SteamParityModal v-if="store.steamParityModal?.open" />
    <ThemeAndLayoutPopover v-if="store.layoutPopoverOpen" />
    <FirstRunWizardModal v-if="store.firstRunWizardOpen || !wizardCompleted" />
    <TvBigPictureOverlay v-if="store.tvMode" />
    <AppliedEventsDrawer v-if="store.eventDrawerOpen" />

    <ConfirmDialogModal />
    <CardContextMenu />
    <GlobalHoverTooltip />
    <LiveEventPopups />

    <!-- Universal Tool Execution Output Modal -->
    <div v-if="store.infoModal?.open" class="modal-backdrop" @click.self="store.infoModal.open = false" style="z-index:1300;">
      <div class="modal-box wide" style="max-width:680px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:10px;">
          <strong style="font-size:14.5px;color:var(--text-main);">{{ store.infoModal.title || 'Tool Output' }}</strong>
          <button class="btn btn-sm btn-rose" @click="store.infoModal.open = false" title="Close"><BreezeIcon name="x" :size="13" /></button>
        </div>
        <pre v-if="store.infoModal.isPre" style="margin:0;padding:10px 12px;border-radius:8px;background:var(--bg-panel);border:1px solid var(--border);font-family:Consolas,monospace;font-size:11.6px;line-height:1.5;color:var(--text-main);white-space:pre-wrap;word-break:break-word;max-height:58vh;overflow-y:auto;">{{ store.infoModal.message }}</pre>
        <div v-else style="font-size:12.6px;line-height:1.55;color:var(--text-main);white-space:pre-wrap;">{{ store.infoModal.message }}</div>
      </div>
    </div>

    <!-- Native 8-Direction Window Edge & Corner Resize Grips (Pull from any side or corner!) -->
    <template v-if="!isWindowMaximized && !store.tvMode">
      <div class="win-resize-edge win-rs-l" @mousedown.left.prevent="startWindowResize('LEFT')"></div>
      <div class="win-resize-edge win-rs-r" @mousedown.left.prevent="startWindowResize('RIGHT')"></div>
      <div class="win-resize-edge win-rs-t" @mousedown.left.prevent="startWindowResize('TOP')"></div>
      <div class="win-resize-edge win-rs-b" @mousedown.left.prevent="startWindowResize('BOTTOM')"></div>
      <div class="win-resize-corner win-rs-tl" @mousedown.left.prevent="startWindowResize('TOPLEFT')"></div>
      <div class="win-resize-corner win-rs-tr" @mousedown.left.prevent="startWindowResize('TOPRIGHT')"></div>
      <div class="win-resize-corner win-rs-bl" @mousedown.left.prevent="startWindowResize('BOTTOMLEFT')"></div>
      <div class="win-resize-corner win-rs-br" title="Drag edge or corner to resize window" @mousedown.left.prevent="startWindowResize('BOTTOMRIGHT')"></div>
    </template>

    <!-- Optional Compact Pill Container (minimal_toast / errors_only mode) -->
    <div v-if="store.toasts.length" class="toast-container">
      <div v-for="t in store.toasts" :key="t.id" class="toast" :class="{ err: t.isErr }">
        {{ t.text }}
      </div>
    </div>
  </div>
</template>
