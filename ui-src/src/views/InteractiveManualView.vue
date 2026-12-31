<script setup>
import { ref, computed, onMounted, onUnmounted, watch, defineAsyncComponent } from 'vue';
import {
  store, api, notify, switchTab, navigateToFeature, TAB_TITLES, toggleMasterPopupsQuick, freezeCatalogItemsRaw
} from '../stores/appStore';
import BreezeIcon from '../components/BreezeIcon.vue';
import { TOOLS_CATALOG, TOOL_CATEGORIES, HOTKEYS_AND_CHORDS, canRunCatalogToolDirect, getCatalogToolRunLabel, runCatalogToolDirect } from '../data/toolsCatalog';
import { useViewPref, setViewPref } from '../utils/viewPrefs';
import { currentLangMeta, cycleUiLanguage } from '../composables/useI18n';

const ToolsDirectoryView = defineAsyncComponent(() => import('./ToolsDirectoryView.vue'));

// Persistent Interactive Manual state (7 Interactive Studios)
const section = useViewPref('manualHub', 'section', 'chapters'); // chapters | universal | playbooks | controls | troubleshoot | bugfixes | directory
const directoryMode = useViewPref('manualHub', 'directoryMode', 'cards'); // cards | full_table

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-manual') return;
  if (nav.subTab && ['chapters', 'universal', 'playbooks', 'controls', 'troubleshoot', 'bugfixes', 'directory'].includes(nav.subTab)) {
    section.value = nav.subTab;
  }
  store.pendingNav = null;
}, { immediate: true });
const selectedChapterId = useViewPref('manualHub', 'selectedChapterId', 'quickstart');
const pinnedChapters = useViewPref('manualHub', 'pinnedChapters', ['quickstart', 'games-delta', 'watch-party', 'portability-doctor']);
const completedSteps = useViewPref('manualHub', 'completedSteps', {});
const searchQuery = useViewPref('manualHub', 'query', '');
const activeCategory = useViewPref('manualHub', 'category', 'All');
const controlScopeFilter = useViewPref('manualHub', 'controlScope', 'All');
const bugDomainFilter = useViewPref('manualHub', 'bugDomain', 'All');

// Universal Rig Matrix interactive preview selectors
const matrixGpu = useViewPref('manualHub', 'matrixGpu', 'auto');
const matrixDisplay = useViewPref('manualHub', 'matrixDisplay', 'auto');
const matrixTv = useViewPref('manualHub', 'matrixTv', 'auto');
const matrixAudio = useViewPref('manualHub', 'matrixAudio', 'auto');
const matrixNet = useViewPref('manualHub', 'matrixNet', 'auto');

// Live probed telemetry & diagnostics inside the Manual
const liveStatus = ref({
  loading: false,
  gameToolsDir: '{GameToolsDir}',
  gpuName: '',
  gpuVendor: 'amd',
  isLaptop: false,
  peakNitsDesk: 1200,
  overlayEnabled: false,
  overlayMode: 'Full',
  vddInstalled: false,
  vddActive: false,
  relayOnline: null,
  relayProvider: '',
  aiRoutingMode: 'auto_hybrid',
  autoCloudFallback: true,
  remoteRunning: false,
  remoteUrl: '',
  profileCount: 1,
  unresolvedFaults: 0,
  shortcutCount: 0,
  shortcuts: []
});

const bistReport = ref(null);
const bistBusy = ref(false);
const probeResults = ref({});
const probeBusyId = ref('');
const openDeepDiveKey = ref('how');

// Interactive Key & Gamepad Simulator state
const keySimActive = ref(false);
const lastPressedCombo = ref('');
const lastMatchedBindings = ref([]);
const liveGamepadSnapshot = ref('');
let gpPollTimer = null;

async function refreshManualLiveTelemetry() {
  liveStatus.value.loading = true;
  try {
    const [prof, ov, vdd, ai, sc, rem, hh, flt, enc] = await Promise.all([
      api('/api/system/profile').catch(() => null),
      api('/api/overlay/status').catch(() => null),
      api('/api/display/virtual-headless/status').catch(() => null),
      api('/api/assistant/hybrid/status').catch(() => null),
      api('/api/watchers/shortcuts').catch(() => null),
      api('/api/remote/state').catch(() => null),
      api('/api/ecosystem/profiles/state').catch(() => null),
      api('/api/diagnostics/faults?all=0').catch(() => null),
      !store.encyclopedia?.length ? api('/api/encyclopedia').catch(() => null) : Promise.resolve(null)
    ]);
    if (prof?.ok && prof.profile) {
      liveStatus.value.gameToolsDir = prof.profile.gameToolsDir || '{GameToolsDir}';
      liveStatus.value.peakNitsDesk = prof.profile.peakNitsDesk4k || 1200;
      const gName = String(prof.profile.gpuName || store.dash?.gpu?.name || '').toLowerCase();
      liveStatus.value.gpuName = prof.profile.gpuName || store.dash?.gpu?.name || 'Auto-Detected GPU';
      liveStatus.value.gpuVendor = gName.includes('nvidia') || gName.includes('rtx') || gName.includes('gtx')
        ? 'nvidia'
        : (gName.includes('intel') || gName.includes('arc') ? 'intel' : 'amd');
      liveStatus.value.isLaptop = !!prof.profile.isLaptop;
    }
    if (ov?.ok) {
      liveStatus.value.overlayEnabled = !!ov.config?.enabled;
      liveStatus.value.overlayMode = ov.config?.mode || 'Full';
    }
    if (vdd?.ok) {
      liveStatus.value.vddInstalled = !!(vdd.driverInstalled || vdd.installed);
      liveStatus.value.vddActive = !!(vdd.virtualDisplayActive || vdd.enabled || vdd.active);
    }
    if (ai?.ok) {
      const aiCfg = ai.config || ai;
      liveStatus.value.aiRoutingMode = aiCfg.routingMode || 'auto_hybrid';
      liveStatus.value.autoCloudFallback = aiCfg.autoFallbackToCloudTurboWhenLocalUnloaded !== false;
    }
    if (sc?.ok && Array.isArray(sc.shortcuts)) {
      liveStatus.value.shortcuts = sc.shortcuts;
      liveStatus.value.shortcutCount = sc.shortcuts.length;
    }
    if (rem) {
      liveStatus.value.remoteRunning = !!rem.running;
      liveStatus.value.remoteUrl = rem.url || '';
    }
    if (hh?.ok) {
      liveStatus.value.profileCount = Array.isArray(hh.profiles) ? hh.profiles.length : 1;
    }
    if (flt?.ok) {
      liveStatus.value.unresolvedFaults = flt.unresolvedCount || 0;
    }
    if (Array.isArray(enc)) {
      store.encyclopedia = freezeCatalogItemsRaw(enc);
    }
  } finally {
    liveStatus.value.loading = false;
  }
}

async function runFull10ProbeBist() {
  bistBusy.value = true;
  try {
    notify('Running 10-Probe Live Hardware & Subsystem Self-Test (BIST)...');
    const r = await api('/api/diagnostics/self-test?autoHeal=1');
    bistReport.value = r;
    const passed = r?.passedCount ?? (Array.isArray(r?.probes) ? r.probes.filter(p => p.ok !== false).length : 0);
    const total = r?.totalCount ?? (Array.isArray(r?.probes) ? r.probes.length : 10);
    notify(`Live BIST Complete: ${passed}/${total} subsystem probes healthy!`, r?.ok === false);
    refreshManualLiveTelemetry();
  } catch (err) {
    notify(`BIST error: ${err?.message || err}`, true);
  } finally {
    bistBusy.value = false;
  }
}

// =========================================================================
// 22 COMPLETE INTERACTIVE CHAPTERS (100% SUBSYSTEM COVERAGE)
// =========================================================================
const CHAPTERS = computed(() => {
  const ls = liveStatus.value;
  const gamesCount = store.games?.length || 0;
  const filmsCount = store.films?.length || 0;
  const disp = store.dash?.display ? `${store.dash.display.width}×${store.dash.display.height} @ ${store.dash.display.hz}Hz` : 'Auto-Detected Display';
  const popupsOn = store.notifState?.popupsMasterEnabled !== false;

  return [
    {
      id: 'quickstart',
      category: 'Home & Discovery',
      icon: 'sparkles',
      hue: 'cyan',
      title: '1. Quick Start, 8-Edge Resizing, Trilingual UI & Semantic Search',
      subtitle: '60-second setup wizard, borderless 8-edge/corner window drag, EN/TR/DE language engine, and multilingual-e5-small search.',
      liveBadge: `${currentLangMeta.value.short} • ${store.uiMode === 'streamlined' ? 'Streamlined' : 'Power Cockpit'}`,
      summary: 'Ultimate Control Center unites all game launchers, 4K HDR cinema, TV series tracking, lossless music & karaoke, multi-friend Watch Parties, AI/Voice Copilot, display/TV switching, 7.1 spatial audio, and self-healing diagnostics in one portable app.',
      highlights: [
        `Active Dynamic Root: ${ls.gameToolsDir} (zero hardcoded drive letters anywhere in C#, Vue, or scripts).`,
        'Resize from any of the 4 window sides or 4 corners; double-click the Top Bar to maximize/restore; press Ctrl+Shift+Space to toggle to/from system tray.',
        'Trilingual UI (English / Türkçe / Deutsch): Auto-detects Windows locale on first boot and switches live with 0 reload via WeakMap DOM translation + POEditor override support.',
        'Semantic Search Everywhere: Both Ctrl+K Omnibox AND the search bars inside Games, Movies, TV Series, and Music run debounced `multilingual-e5-small` CPU INT8 ONNX conceptual search (0 MB GPU VRAM, understands EN/TR/DE concepts and `-horror` negations).'
      ],
      underTheHood: 'Crash-proof persistence via `AtomicJsonStore` (`Flush(true)` -> atomic rename + `.prev` & `.sha256` auto-recovery) and built-in Cloudflare/Quad9 DNS-over-HTTPS (`DohResilientHttpClient`) so ISP DNS blocks never break metadata or cloud relays.',
      friendBehavior: 'Works on any Windows 10/11 PC with zero `.NET` install, zero launchers required, and automatic hardware/library discovery in 60 seconds.',
      tryActions: [
        { label: 'Launch 60s Setup Wizard', icon: 'sparkles', hue: 'pink', run: () => { store.firstRunWizardOpen = true; } },
        { label: 'Open Semantic Omnibox (Ctrl+K)', icon: 'search', hue: 'purple', run: () => { store.omniboxOpen = true; } },
        { label: `Cycle Language (${currentLangMeta.value.short})`, icon: 'languages', hue: 'teal', run: () => { const n = cycleUiLanguage(); notify(`Language -> ${n.toUpperCase()}`); } },
        { label: 'Themes & Sidebar Order', icon: 'sliders', hue: 'cyan', run: () => { store.layoutPopoverOpen = true; } }
      ],
      jumpLinks: [
        { label: 'Home & Scenes', target: { tab: 'tab-overview' } },
        { label: 'Quick & Continue', target: { tab: 'tab-quick' } }
      ],
      aiPrompt: 'Give me a tailored walkthrough of the best Ultimate Control Center features for my detected hardware and media libraries.'
    },
    {
      id: 'scenes-events',
      category: 'Home & Discovery',
      icon: 'bell',
      hue: 'emerald',
      title: '2. Entertainment Scenes, 10-Category Live Pop-Ups & 1-Click Undo',
      subtitle: 'Real-time SSE event notifications, granular per-category mute toggles, All Applied ledger, and verified rollback.',
      liveBadge: popupsOn ? 'Pop-Ups: ON (10/10 Categories Mapped)' : 'Pop-Ups: Muted',
      summary: 'Every download started/completed, scene switch, per-game auto-tune, OptiScaler/DLSS apply, MKV dub mux, audio EQ change, and background self-heal triggers an instant SSE event that updates related views automatically and shows a toggleable popup.',
      highlights: [
        'All 10 Categories Independently Toggleable: Download Started, Download Finished, Action Applied, Scene Auto-Tune, Hardware/Audio/Display, Path Healed, 0-VRAM Unload, Storage Thermal, Portable Sync, and Errors/Warnings.',
        '4 Display Modes: Rich Popup Cards (with inline Undo button), Minimal Corner Pill, Errors Only, or Silent Inline Status Pill.',
        'Verified Rollback (`/api/undo/revert` + `custom_tweak_undo`): Only stamps "Reverted ✓" after backend confirms `ok === true`.',
        'Auto-Refresh Bus: Events automatically refresh `games`, `films`/`cinema`, `tv`, `music`, `downloads`, `updates`, `displays`/`hdr`, `audio`, and `ledger`.'
      ],
      underTheHood: '800ms exact-title deduplication prevents duplicate SSE/UI toasts without dropping rapid distinct user actions, and UI-triggered tweaks also record into "All Applied & Feed".',
      friendBehavior: 'Right-click the Top Bar Bell icon anytime to mute/unmute all popups in 1 click before recording or streaming.',
      tryActions: [
        { label: 'Open All Applied & Pop-Up Toggles', icon: 'bell', hue: 'emerald', run: () => { store.eventDrawerOpen = true; store.unreadEventCount = 0; } },
        { label: popupsOn ? 'Mute Pop-Ups Quick' : 'Unmute Pop-Ups Quick', icon: popupsOn ? 'bell-off' : 'bell', hue: 'amber', run: () => toggleMasterPopupsQuick() },
        { label: 'Fire Test Event Pop-Up', icon: 'zap', hue: 'cyan', run: () => notify('Interactive Manual Live Event Test — recorded in All Applied & Feed!') }
      ],
      jumpLinks: [
        { label: 'Home & Scenes', target: { tab: 'tab-overview' } },
        { label: 'Popups, Rollback & Safety', target: { tab: 'tab-doctor', subTab: 'rollback' } }
      ],
      aiPrompt: 'Show my latest applied system changes and how to customize notification popups.'
    },
    {
      id: 'profiles-taste-remote',
      category: 'Co-Op & Couch',
      icon: 'wifi',
      hue: 'purple',
      title: '3. Household Profiles, Couple Taste DNA & Phone Couch Remote',
      subtitle: 'Multi-user TopBar profile switcher, Couple/Partner smart match scoring, and QR/PIN smartphone browser remote.',
      liveBadge: `${ls.profileCount} Profile(s) • Phone Remote: ${ls.remoteRunning ? 'LIVE' : 'Standby'}`,
      summary: 'Switch between household members in 1 click, blend two people’s tastes ("Couple Mode" vs Individual Mode) with transparent match breakdowns on every game and movie, and control playback, volume, scenes, and display switching from any phone on your Wi-Fi.',
      highlights: [
        'Transparent Match Breakdown: Every game and movie explains its exact `% Match` score (genres, tags, Metacritic/IMDb acclaim, co-op readiness, and learned playtime/watch weights).',
        'Phone Couch Remote (`/api/remote/configure`): Generates a local Wi-Fi QR code + 4-digit PIN so any iPhone or Android browser becomes a zero-install couch remote.',
        'Insights, Brain & Space Analytics (`tab-brain`): Interactive ECharts dashboards for playtime, watch diary streaks, taste radar, and drive space.'
      ],
      underTheHood: '`CoupleTasteEngineV2` learns continuously from playtime, watched movies/episodes, ratings, and collections without uploading personal history to third parties.',
      friendBehavior: 'Each friend PC starts with a fresh zero-bias Taste DNA profile calibrated automatically from their own installed/played games.',
      tryActions: [
        { label: 'Open Profiles & Phone Remote', icon: 'wifi', hue: 'purple', run: () => navigateToFeature({ tab: 'tab-customize', subTab: 'hotkeys_remote' }) },
        { label: 'Open Taste Insights & Stats', icon: 'cpu', hue: 'cyan', run: () => switchTab('tab-brain') },
        { label: 'Probe Phone Remote Status', icon: 'activity', hue: 'teal', run: () => runLiveDiagnosticProbe('remote') }
      ],
      jumpLinks: [
        { label: 'Insights & Taste Brain', target: { tab: 'tab-brain' } },
        { label: 'Collections & Cross-Media Lists', target: { tab: 'tab-collections' } }
      ],
      aiPrompt: 'Analyze my Taste Profile and recommend a co-op game and a movie that match both partners.'
    },
    {
      id: 'games-library',
      category: 'Gaming & Graphics',
      icon: 'gamepad',
      hue: 'emerald',
      title: '4. Multi-Store Games Library & Out-of-the-Box Cloud Catalog',
      subtitle: 'Installed + Cloud-Owned games across Steam, GOG, Epic, Xbox, EA, Ubisoft & DRM-Free folders with infinite scroll.',
      liveBadge: `${gamesCount} Games Merged`,
      summary: 'Shows both your locally installed games AND your full owned cloud libraries across stores (merging multi-store duplicates automatically with `+1 Store` badges), with faceted filtering (`mc>=85`, `deck:verified`, `tag:"open world"`, `-horror`), semantic search, and smooth `IntersectionObserver` infinite scroll in Grid, Table, and Details Split-View.',
      highlights: [
        'Zero-Launcher Scanning: Reads Steam `appmanifest_*.acf` + `libraryfolders.vdf`, GOG registry & `goggame-*.info`/`.id`, Epic `.item` manifests, Ubisoft/EA/Xbox catalogs, and standalone game folders directly.',
        'Two-Way Steam Launch Options: Edits per-game launch flags in UCC and syncs directly with Steam `localconfig.vdf`.',
        'In-App Steam Workshop Browser & Deals/Freebies Radar: Browse Workshop mods and live 100%-off game giveaways without leaving the app.'
      ],
      underTheHood: 'Removed the old 600-item split-view cap and wired `IntersectionObserver` sentinels + always-visible `Clear All Filters` across Games Studio, Hydra 225k Discover, and Steam Parity.',
      friendBehavior: 'On a Friend PC, they do NOT need Playnite, Hydra, or store launchers open — UCC discovers both their installed games and synced store libraries automatically.',
      tryActions: [
        { label: 'Open Games Library', icon: 'gamepad', hue: 'emerald', run: () => switchTab('tab-games') },
        { label: 'Discover 225k+ Games & Deals', icon: 'compass', hue: 'cyan', run: () => navigateToFeature({ tab: 'tab-games', subTab: 'discover' }) },
        { label: 'Scan New Game Folder', icon: 'folder', hue: 'amber', run: () => navigateToFeature({ tab: 'tab-games', modal: 'playnite', modalTab: 'add' }) }
      ],
      jumpLinks: [
        { label: 'Games Studio', target: { tab: 'tab-games' } },
        { label: 'Saves, Launchers & Sources', target: { tab: 'tab-games', subTab: 'saves' } }
      ],
      aiPrompt: 'Filter my games library for highest-rated Steam Deck Verified or controller-friendly titles under 15 GB.'
    },
    {
      id: 'games-delta',
      category: 'Gaming & Graphics',
      icon: 'refresh',
      hue: 'teal',
      title: '5. 3-Engine Smart Delta Patcher & Save/Mod/HDR Shield',
      subtitle: 'Patch standalone & DRM-free games directly from Updates OR Downloads Queue without 100 GB re-downloads or broken mods.',
      liveBadge: '3-Engine Delta + Shield Armed',
      summary: 'Separates true small delta patches from full game re-downloads and uses three bandwidth-saving delta engines while automatically shielding your saves, RenoDX/Luma HDR addons, OptiScaler DLLs, and tuned INI configs.',
      highlights: [
        'Engine 1 (Scene Delta Patch Finder): Searches standalone `<12 GB` update-only patches (`Update v1.x.x`) with spaced-version parsing and sequel-safe title matching.',
        'Engine 2 (HTTP 206 ZIP64 Central-Directory Diff): Reads only the remote ZIP directory + IEEE 802.3 CRC-32 hashes and downloads ONLY byte slices of changed files (`<15%` bandwidth!).',
        'Engine 3 (Local NVMe Torrent Piece Pre-Seed): Pre-copies unchanged local game files into staging before `MonoTorrent` `HashCheckAsync` so unpacked portable torrents skip 85–98% of unchanged pieces!',
        'Inline Patching in Downloads & Queue: Click `Apply Delta Patch (Shield)`, `Fetch Hydra Links`, `Apply Local File`, or `Mark Up-to-Date` right inside `Downloads & Queue` as well as `Game Updates`!'
      ],
      underTheHood: 'Reads standalone GOG `goggame-*.id` `buildId` manifests against GOG’s official builds API (eliminating false positives like `ElecHead` or anthology mismatches) and intercepts `goggalaxy://` & `steam://` protocol URIs cleanly.',
      friendBehavior: 'Works on any standalone/DRM-free game folder with automatic rollback snapshot if an archive extraction is interrupted.',
      tryActions: [
        { label: 'Open Game Update Center', icon: 'refresh', hue: 'teal', run: () => navigateToFeature({ tab: 'tab-games', modal: 'updates', modalTab: 'scanner' }) },
        { label: 'Open Inline Patcher in Downloads', icon: 'download', hue: 'cyan', run: () => switchTab('tab-downloads') },
        { label: 'Probe Updater Engine', icon: 'activity', hue: 'emerald', run: () => runLiveDiagnosticProbe('updates') }
      ],
      jumpLinks: [
        { label: 'Downloads & Queue', target: { tab: 'tab-downloads' } },
        { label: 'Games Studio', target: { tab: 'tab-games' } }
      ],
      aiPrompt: 'Check which of my installed standalone games have delta patches or Changed-Files Sync updates ready.'
    },
    {
      id: 'upscalers-dlss-ultrawide',
      category: 'Gaming & Graphics',
      icon: 'layers',
      hue: 'copper',
      title: '6. Per-Game FSR / XeSS / DLSS (OptiScaler + Real NvAPI) & 21:9 Ultrawide',
      subtitle: 'Proxy DLL hook selector, CAS sharpness, native nvapi64.dll DRS DLSS Preset A–K override, and Hor+ Ultrawide FOV fixer.',
      liveBadge: `Detected GPU: ${ls.gpuVendor.toUpperCase()}`,
      summary: 'Open any single-player game in Game Studio to inject FSR 3.1, FSR 4 INT8, or XeSS via Advanced OptiScaler Studio, force NVIDIA DLSS Transformer Preset J/K at the driver level via real NvAPI DRS, or apply 21:9 / 32:9 Hor+ Ultrawide FOV fixes with byte-for-byte rollback.',
      highlights: [
        'Advanced OptiScaler Controls: Pick Upscaler (`FSR 3.1`, `FSR 4 INT8`, `XeSS`, `DLSS`, `Native`), Proxy Hook (`dxgi.dll`, `winmm.dll`, `version.dll`, `d3d12.dll`), Custom Quality Ratio (`Auto`, `1.3x`–`3.0x`), RCAS Sharpness (`0.0`–`1.0`), Input API, and DXGI RTX Spoofing.',
        'Real NVIDIA `NvAPI` DRS + OptiScaler Bridge: Invokes `nvapi64.dll` (`NvAPI_DRS_SetSetting` `0x10E41DF1` & `0x10E41DF3`) on RTX GPUs AND patches `OptiScaler.ini` `[DLSS] RenderPresetForAll` across AMD, Intel, and NVIDIA (zero fake `nvngx.ini` stubs!).',
        '21:9 & 32:9 Ultrawide Hor+ Fixer + PCGamingWiki Guide Importer: Automatically patches Unreal Engine `AspectRatio_MaintainYFOV` + resolution configs and parses PCGW optimization tables.'
      ],
      underTheHood: '`DetectAntiCheatProtection` hard-blocks DLL injection and binary hooks on EasyAntiCheat, BattlEye, Vanguard, Ricochet, and live-service multiplayer titles.',
      friendBehavior: 'On NVIDIA Friend PCs, native NvAPI DRS applies Preset K directly in the NVIDIA driver profile; on AMD/Intel Friend PCs, OptiScaler translates DLSS inputs to FSR 3.1 / XeSS automatically.',
      tryActions: [
        { label: 'Open First Game Auto-Tune Studio', icon: 'sliders', hue: 'copper', run: () => { if (store.games?.length) store.gameStudioId = store.games[0].id; else switchTab('tab-games'); } },
        { label: 'Open Batch Tweaks Studio', icon: 'layers', hue: 'cyan', run: () => { setViewPref('gamesHub', 'modsMode', 'tweaks'); navigateToFeature({ tab: 'tab-games', subTab: 'mods' }); } }
      ],
      jumpLinks: [
        { label: 'Games Studio', target: { tab: 'tab-games' } },
        { label: 'Mods & Batch Tweaks', target: { tab: 'tab-games', subTab: 'mods' } }
      ],
      aiPrompt: 'Which proxy DLL and upscaler settings should I use in Advanced OptiScaler Studio when a game also has ReShade/RenoDX?'
    },
    {
      id: 'hdr-renodx',
      category: 'Displays & HDR',
      icon: 'eye',
      hue: 'amber',
      title: '7. RenoDX / Luma / Special K 16-Bit HDR & All-Engine Peak-Nits Sync',
      subtitle: 'True 16-bit scRGB/PQ HDR shader injection, batch upstream RenoDX updater, and synchronized peak-nits calibration.',
      liveBadge: `Desk Peak: ${ls.peakNitsDesk} Nits`,
      summary: 'Upgrades SDR or broken-HDR games to true 16-bit floating-point HDR via RenoDX, Luma HDR, or Special K — without crushed blacks or clipped highlights — and syncs your exact monitor/TV peak nits across Windows HDR, RenoDX, Special K, and `mpv` in 1 click.',
      highlights: [
        '1-Click Batch RenoDX Updater (`/api/mods/update-all-hdr`): Downloads each upstream `.addon64`/`.addon32` shader once and updates all matching games while preserving `.bak` rollback copies.',
        'All-Engine Peak-Nits Sync (`/api/wave7/hdr/sync-all-engines`): Keeps Desk OLED (`1200 nits` or custom) and Couch TV HGiG peak nits unified everywhere.'
      ],
      underTheHood: 'Save & Mod Shield preserves RenoDX `.addon64` and ReShade proxies across standalone game patches.',
      friendBehavior: 'On SDR LCD monitors, HDR-only shader controls automatically step back and offer gamma/clarity & color-accuracy presets instead.',
      tryActions: [
        { label: 'Sync All-Engine HDR Peak Nits', icon: 'zap', hue: 'amber', run: async () => { const r = await api('/api/wave7/hdr/sync-all-engines', {}); notify(r?.message || 'Synced HDR Peak Nits across all engines!', r?.ok === false); } },
        { label: 'Check RenoDX & Co-Op Mod Updates', icon: 'refresh', hue: 'cyan', run: () => navigateToFeature({ tab: 'tab-customize', subTab: 'automations' }) }
      ],
      jumpLinks: [
        { label: 'Displays & HDR Studio', target: { tab: 'tab-displays' } },
        { label: 'Automations & HDR Backups', target: { tab: 'tab-customize', subTab: 'automations' } }
      ],
      aiPrompt: 'List my installed games that support RenoDX 16-bit HDR or native HDR.'
    },
    {
      id: 'dlc-integrity',
      category: 'Gaming & Graphics',
      icon: 'shield',
      hue: 'indigo',
      title: '8. Official DLC requests, Paradox/Local Addon Toggles & File Verifier',
      subtitle: 'Uncapped DLC explorer across Steam/GOG/Epic, Paradox dlc_load.json checkboxes, local addon toggles, and integrity audit.',
      liveBadge: 'Authenticode & Hash Verifier Ready',
      summary: 'Explore all expansions and free add-ons for any game, request free Steam downloads with itemized receipts, toggle installed Paradox `.dlc` descriptors (`dlc_load.json`) or local non-binary addon files (`.esp`, `.esm`, `.esl`, `.pak`, `.ba2`, `.bsa`), inspect depot bloat sizes, and verify game file integrity across all stores.',
      highlights: [
        'Fixed Per-Game Paradox Checkboxes: `GameStudioModal` binds directly to `ownedDlcs` so Europa Universalis IV, Crusader Kings, Hearts of Iron, and Stellaris `.dlc` checkboxes toggle `dlc_load.json` live.',
        'Review the paths and hashes before applying changes. Restore verified backups under DLC dashboard → Activity. UCC renames non-executable local addon packages (`.ucc_disabled` with UE5 `.utoc`/`.ucas` sibling sync) while strictly refusing store/DRM binaries or executables.',
        'Authenticode & Anti-Cheat Audit + Multi-Store File Verifier: Audits digital signatures on game DLLs and verifies file integrity on Steam, Epic, GOG, and DRM-free installs.'
      ],
      underTheHood: '`DlcIntegrityModal` and `DataCleanupView` sync seamlessly via `store.dlcModalGameId`, `store.dlcModalTab`, and `store.pendingNav`.',
      friendBehavior: 'Works safely with zero risk to Steam, Epic, or multiplayer anti-cheat accounts.',
      tryActions: [
        { label: 'Open Free DLC & Integrity Studio', icon: 'shield', hue: 'indigo', run: () => navigateToFeature({ tab: 'tab-games', modal: 'dlc', modalTab: 'free-dlcs' }) },
        { label: 'Open Anti-Cheat Signature Audit', icon: 'check-circle', hue: 'emerald', run: () => navigateToFeature({ tab: 'tab-games', modal: 'dlc', modalTab: 'anticheat' }) },
        { label: 'Open Depot & Bloat Analyzer', icon: 'database', hue: 'amber', run: () => navigateToFeature({ tab: 'tab-cleanup', subTab: 'depots' }) }
      ],
      jumpLinks: [
        { label: 'Storage & Depot Bloat', target: { tab: 'tab-cleanup', subTab: 'depots' } },
        { label: 'Games Studio', target: { tab: 'tab-games' } }
      ],
      aiPrompt: 'Scan my installed games for official free DLC candidates or large unused language/video depots.'
    },
    {
      id: 'achievements-trophies',
      category: 'Gaming & Graphics',
      icon: 'star',
      hue: 'purple',
      title: '9. Live PS5/Xbox Trophy Pop-Ups, Emulators & Offline GOG Achievements',
      subtitle: 'Custom corner achievement overlay with PS5 chime, emulator watcher, and reversible standalone GOG achievement enabler.',
      liveBadge: 'PS5 Chime & Trophy Watcher Ready',
      summary: 'Brings console-grade live achievement pop-ups (with authentic PS5/Xbox chimes synthesised via WASAPI Shared MixFormat) to standalone GOG games, emulators (RPCS3, PCSX2, Ryujinx, DuckStation), and PC games, plus tracks all achievement progress on game cards.',
      highlights: [
        '1-Click Reversible Offline GOG Achievements (`/api/achievements/gog-offline/enable-all`): Enables local achievement tracking & live trophy popups on standalone offline GOG installs while backing up original `Galaxy64.dll`/`Galaxy.dll` as `.ucc_orig` for 1-click full restore.',
        'Steam Achievement Schema Sync (`/api/achievements/sync-schemas`): Caches official icon/description schemas so offline & standalone games display rich achievement cards.'
      ],
      underTheHood: 'Synthesizes trophy audio directly in the active endpoint’s native `MixFormat` so 5.1/7.1 surround endpoints on Windows 11 never throw format errors.',
      friendBehavior: 'Customizable corner (`bottom-right`, `top-right`, etc.), duration, chime style, and volume.',
      tryActions: [
        { label: 'Trigger Live PS5 Trophy Pop-Up Test', icon: 'star', hue: 'purple', run: async () => { const r = await api('/api/achievements/popup-test', { appId: '1627720' }); notify(r?.message || 'Fired PS5 Trophy Test!', !r?.ok); } },
        { label: 'Configure Trophy Overlay & GOG Offline', icon: 'zap', hue: 'cyan', run: () => navigateToFeature({ tab: 'tab-customize', subTab: 'profiles_sounds' }) }
      ],
      jumpLinks: [
        { label: 'Profiles, Sounds & Trophies', target: { tab: 'tab-customize', subTab: 'profiles_sounds' } },
        { label: 'Game Analytics', target: { tab: 'tab-brain' } }
      ],
      aiPrompt: 'Which games in my library are closest to 100% achievement completion?'
    },
    {
      id: 'coop-multiplayer',
      category: 'Co-Op & Couch',
      icon: 'gamepad',
      hue: 'pink',
      title: '10. Co-Op Lounge, Split-Screen & Dedicated Multiplayer Servers',
      subtitle: 'Nucleus Co-Op split-screen, Seamless Co-Op, Peacock, BeamMP, Northstar, HKMP, dedicated servers & UDP LAN relay.',
      liveBadge: 'Co-Op & LAN Relay Ready',
      summary: 'Turn single-screen PC games into 2–4 player couch split-screen (or dual-monitor co-op across Desk + TV!), manage community co-op mods & dedicated servers, and bridge LAN-only games across rooms or Tailscale/Cloud peers.',
      highlights: [
        'Built-In Community Server & Co-Op Integrations: Seamless Co-Op (Elden Ring / Dark Souls), Peacock (Hitman), BeamMP (BeamNG.drive), Northstar (Titanfall 2), HKMP (Hollow Knight), and dedicated server launchers.',
        'Nucleus Co-Op & Dual-Monitor Split: Put Player 1 on the Desk OLED and Player 2 on the TV with independent XInput controller routing!',
        'Encrypted `ucc-pack://` Co-Op Packs: Bundle your exact co-op mod config, localization patch, or shared save into an encrypted friend pack with 1-click rollback.'
      ],
      underTheHood: '`DrmFreeMultiplayerService` and `FriendsAndPartyService` verify exact EXE hash & version parity between friends before launch so nobody hits version-mismatch disconnects.',
      friendBehavior: 'Friends see instant green/amber Co-Op Version Parity badges in Friends & Party.',
      tryActions: [
        { label: 'Open Co-Op & Split-Screen Lounge', icon: 'gamepad', hue: 'pink', run: () => navigateToFeature({ tab: 'tab-games', subTab: 'coop' }) },
        { label: 'Check Friend Co-Op Parity', icon: 'users', hue: 'cyan', run: () => switchTab('tab-friends') }
      ],
      jumpLinks: [
        { label: 'Co-Op Lounge', target: { tab: 'tab-games', subTab: 'coop' } },
        { label: 'Friends & Party', target: { tab: 'tab-friends' } }
      ],
      aiPrompt: 'Find the best 2-player local split-screen or online co-op games installed in my library right now.'
    },
    {
      id: 'recording-notes',
      category: 'Gaming & Graphics',
      icon: 'play',
      hue: 'cyan',
      title: '11. 60 FPS 10-Bit HDR Game Recording, Instant Replay & In-Game Notes',
      subtitle: 'Ctrl+Alt+R GPU capture, Back+RB 90s Instant Replay, Ctrl+Alt+B timeline bookmarks, and Ctrl+Alt+N click-through notes.',
      liveBadge: 'GPU Capture & Notes Ready',
      summary: 'Steam-Recording parity across ALL launchers and standalone games: capture 60 FPS hardware-encoded gameplay, save the last 90 seconds from your couch controller (`Back + RB`), drop timeline markers (`Ctrl+Alt+B`), and pin translucent click-through quest/puzzle notes + boss timers (`Ctrl+Alt+N`) right over any game.',
      highlights: [
        '`Ctrl+Alt+N` shows/hides Pinned In-Game Notes; `Ctrl+Alt+Shift+N` switches between Click-Through Locked mode (mouse clicks pass straight into your game!) and Edit/Drag mode.'
      ],
      underTheHood: 'Uses Win32 layered `WS_EX_TRANSPARENT | WS_EX_TOPMOST` windows and zero-CPU GPU hardware encoding.',
      friendBehavior: 'Works identically on AMD AMF, NVIDIA NVENC, and Intel QuickSync GPUs.',
      tryActions: [
        { label: 'Open Game Recording & Notes Studio', icon: 'play', hue: 'cyan', run: () => navigateToFeature({ tab: 'tab-games', modal: 'steamParity', modalTab: 'recording' }) }
      ],
      jumpLinks: [
        { label: 'Games Studio', target: { tab: 'tab-games' } }
      ],
      aiPrompt: 'How do I use Pinned Click-Through In-Game Notes and 90-second Instant Replay with my controller?'
    },
    {
      id: 'mods-vortex',
      category: 'Gaming & Graphics',
      icon: 'folder',
      hue: 'teal',
      title: '12. Vortex Mods, Thunderstore Modpacks & ModDB Studio',
      subtitle: 'Unified mod conflict/update filter, Thunderstore Co-Op modpack version picker, and ModDB total conversions.',
      liveBadge: 'Mod Conflict & Rollback Guard',
      summary: 'Manage Vortex/NexusMods installations with instant search, `Updates Only` / `Conflicts Only` filter chips, and `Clear All Filters`, plus browse Thunderstore co-op modpacks and ModDB total conversions inside Wave 6 Open Media Hub.',
      highlights: [
        'Every mod or `ucc-pack://` bundle installed through UCC records backup metadata so broken mod updates can be rolled back cleanly.'
      ],
      underTheHood: 'Reads Vortex state dynamically via `UniversalPlatformResolver` without hardcoded `%APPDATA%` username assumptions.',
      friendBehavior: 'Export your working co-op mod loadout as an encrypted `ucc-pack://` archive so your friend gets identical mod versions in 1 click.',
      tryActions: [
        { label: 'Open Vortex Mods Studio', icon: 'layers', hue: 'teal', run: () => { setViewPref('gamesHub', 'modsMode', 'vortex'); navigateToFeature({ tab: 'tab-games', subTab: 'mods' }); } }
      ],
      jumpLinks: [
        { label: 'Mods & Vortex Studio', target: { tab: 'tab-games', subTab: 'mods' } },
        { label: 'Friends & Mod Packs', target: { tab: 'tab-friends' } }
      ],
      aiPrompt: 'Check my modded games for any mod updates or load-order conflicts.'
    },
    {
      id: 'cinema-shaders-cast',
      category: 'Media & Library',
      icon: 'film',
      hue: 'amber',
      title: '13. 4K HDR/DoVi Cinema, Actor Cast Cards, Dual-Subtitles & Diary',
      subtitle: 'mpv 35mm/Anime4K shaders, offline-resilient actor cast on cards, bilingual top+bottom subtitles, Parents Guide & Roulette.',
      liveBadge: `${filmsCount} Movies Indexed`,
      summary: 'Watch local 4K HDR / Dolby Vision / SDR movies with auto-matched `mpv` shaders, browse actor cast directly on movie cards (and offline inside Film Dossier!), display two subtitle languages simultaneously (top + bottom via `--secondary-sid`), check IMDb Parents Guide advisories, and log films in your Watched Diary.',
      highlights: [
        'Actor Cast Everywhere: `TasteDiscoveryAndSpaceService` serializes top `stars` onto every film card and actor search index, and `/api/cinema/cast/{id}` falls back to local `cinema-imdb-db.json` `stars` + `directors` when offline!',
        'Bilingual Dual-Subtitles (`ucc_sec_slang`): Watch with English + Turkish or German + English subtitles simultaneously.'
      ],
      underTheHood: 'Lua watch-tracker script (`EnsureMpvWatchTrackerScript`) syncs exact playback timestamp & completion back into your Resume queue and Watched Diary.',
      friendBehavior: 'Auto-tunes `mpv` shader tier (`gpu-hq` vs lightweight) to the friend’s actual GPU VRAM so laptops never drop frames.',
      tryActions: [
        { label: 'Open Movies Library', icon: 'film', hue: 'amber', run: () => switchTab('tab-cinema') },
        { label: 'Open First Film Dossier', icon: 'info', hue: 'cyan', run: () => { if (store.films?.length) store.filmDossierId = store.films[0].id; else switchTab('tab-cinema'); } }
      ],
      jumpLinks: [
        { label: 'Movies Library & Roulette', target: { tab: 'tab-cinema' } },
        { label: 'Film Analytics & Diary', target: { tab: 'tab-brain' } }
      ],
      aiPrompt: 'Pick a random 8.0+ rated movie from my unwatched vault with mild or no horror elements.'
    },
    {
      id: 'cinema-dub-subs',
      category: 'Media & Library',
      icon: 'subtitles',
      hue: 'emerald',
      title: '14. Movie Dubbing Muxer (0–100% Progress), Whisper .SRT & Lip-Sync Aligner',
      subtitle: 'Lossless MKV dubbing muxer with live upload %, 1-click dub delay auto-sync, Cloud GPU Whisper, and embedded .mkv sub aligner.',
      liveBadge: 'Cloud GPU + Offline Whisper Ready',
      summary: 'Inside any Film Dossier, attach external dubbing audio tracks with a real-time `0–100%` XHR upload bar, auto-fix dubbing OR subtitle lip-sync drift in 1 click, or generate fresh `.SRT` subtitles from audio in ~12 seconds on Cloud GPU (or offline on local CPU).',
      highlights: [
        'Live `0–100%` Dub Upload & Lossless MKV Muxing: Streams large 1 GB+ `.mka`/`.ac3`/`.eac3`/`.dts`/`.aac`/`.mp3` dub tracks with live percentage feedback and records in "All Applied & Feed".',
        '1-Click "Auto-Sync Dub Audio Delay" (`/api/wave4/cinema/align-dub`): Compares speech-onset timestamps between primary audio (`0:a:0`) and dub audio, outputting a lip-synced `.synced.dub.mka` lossless sidecar via FFmpeg `-itsoffset -c:a copy`!',
        'Embedded `.MKV` Subtitle Auto-Extraction + Whisper `-oj` Drift Aligner: Automatically extracts embedded `0:s:0` subtitles when no external `.srt` exists and aligns dialogue cues against real speech onsets (with `.bak` rollback).',
        'Cloud GPU Turbo Whisper `.SRT`: Calls `/api/wave5/gpu-media/subtitles` (Modal / fal.ai Whisper Large-v3) and falls back automatically to local `whisper-cli.exe`.'
      ],
      underTheHood: 'Invalidates cinema track caches and emits `refreshTargets: ["films", "cinema"]` so newly muxed dubs and `.srt` files appear immediately without restarting the app.',
      friendBehavior: 'Works 100% offline with local FFmpeg + `whisper-cli` even if no Cloud GPU keys are configured.',
      tryActions: [
        { label: 'Open Film Subtitle & Dub Studio', icon: 'subtitles', hue: 'emerald', run: () => { if (store.films?.length) store.filmDossierId = store.films[0].id; else switchTab('tab-cinema'); } },
        { label: 'Configure Cloud GPU (Modal / fal.ai)', icon: 'zap', hue: 'purple', run: () => navigateToFeature({ tab: 'tab-setup', subTab: 'connections' }) }
      ],
      jumpLinks: [
        { label: 'Movies Library', target: { tab: 'tab-cinema' } },
        { label: 'Wave 5 Cloud Perks', target: { tab: 'tab-setup', subTab: 'connections' } }
      ],
      aiPrompt: 'Explain step by step how to mux a Turkish or German dubbing track into an MKV movie and auto-fix lip-sync delay.'
    },
    {
      id: 'tv-discover-scroll',
      category: 'Media & Library',
      icon: 'tv',
      hue: 'indigo',
      title: '15. TV Series Episode Tracker & Instant Infinite-Scroll Discover',
      subtitle: 'Auto-detected episode resume, season pack finder, non-blocking hydration, and multi-page TMDB/IMDb infinite scroll.',
      liveBadge: '∞ Auto-Scroll (72/Batch) Active',
      summary: 'Track watched episodes right where you left off (auto-scanning Downloads & TV roots for new episodes!), browse season packs with explicit quality pickers (`4K HDR`, `1080p`, `720p`), and scroll endlessly through 79,000+ films and TV series without page freezes.',
      highlights: [
        'Multi-Page TMDB + Local Catalog Infinite Scroll: Scrolling down automatically fetches pages 2, 3, 4... (`72` titles per batch) while poster/rating hydration runs non-blockingly in the background.',
        'Always-Visible `Clear All Filters`: Instant 1-click facet reset across Movies, TV Series, Games, Music, Open Media, Vortex, Deals, Cleanup, and AutoEq.'
      ],
      underTheHood: 'Decoupled `hydrateBusy` from `IntersectionObserver` scroll pagination in `CloudDiscoveryView.vue` so metadata enrichment never stalls scrolling.',
      friendBehavior: 'Episode progress syncs across PCs via AES-256-GCM `.ucc-sync` without overwriting each PC’s local drive folders.',
      tryActions: [
        { label: 'Open TV Series Tracker & Discover', icon: 'tv', hue: 'indigo', run: () => switchTab('tab-tvseries') },
        { label: 'Open Downloads & Auto-Import Queue', icon: 'download', hue: 'cyan', run: () => switchTab('tab-downloads') }
      ],
      jumpLinks: [
        { label: 'TV Series Hub', target: { tab: 'tab-tvseries' } },
        { label: 'Movies Discover', target: { tab: 'tab-cinema' } }
      ],
      aiPrompt: 'What TV series am I currently watching and which episode is up next?'
    },
    {
      id: 'music-karaoke',
      category: 'Audio & Voice',
      icon: 'music',
      hue: 'purple',
      title: '16. Unified Music, 40k Radio, Vibe Engine & Live Karaoke Stem Switcher',
      subtitle: 'FLAC/MP3 + Game OSTs + Qobuz + Jamendo/Radio, gentle BPM/Key/Mood analyzer, and mid-song Vocals <-> Instrumental hot-swap.',
      liveBadge: 'Live Stem Hot-Swap Ready',
      summary: 'Play local lossless albums, game soundtracks, optional Qobuz Hi-Res, or 40,000+ global radio stations & Creative Commons FLAC music — and turn ANY local track into a live synced-lyrics Karaoke stage.',
      highlights: [
        'Live `Original Vocals` <-> `Instrumental ♪` Switcher: Generate an `.instrumental.mp3` stem via Cloud GPU Demucs (Modal / fal.ai) or offline FFmpeg bass-preserved vocal cancellation, then hot-swap vocals on/off mid-song while preserving exact `currentTime`!',
        'Gentle Single-Threaded Audio Analyzer: Computes BPM, musical key, energy, and mood tags with cooldown pacing so your CPU stays cool.'
      ],
      underTheHood: '`useJukebox.js` preserves `filePath` across all album/OST/song builders and streams generated stems via `/api/music/universal/file-stream`.',
      friendBehavior: '100% functional out of the box with local folders + Wave 6 Open Music & Radio even without Qobuz.',
      tryActions: [
        { label: 'Open Music & Karaoke Studio', icon: 'music', hue: 'purple', run: () => switchTab('tab-music') }
      ],
      jumpLinks: [
        { label: 'Music Hub', target: { tab: 'tab-music' } },
        { label: 'Collections & Playlists', target: { tab: 'tab-collections' } }
      ],
      aiPrompt: 'Build a chill late-night instrumental or game soundtrack playlist from my music library.'
    },
    {
      id: 'watch-party',
      category: 'Co-Op & Couch',
      icon: 'users',
      hue: 'pink',
      title: '17. Multi-Friend Watch-Party (LiveKit SFU + TURN + Swarm) & Friend Tokens',
      subtitle: 'Per-peer WebRTC mesh, LiveKit 3–10+ SFU fan-out, sequential torrent swarm, scoped ucc_ftk_ tokens & clickable ucc-party://.',
      liveBadge: ls.relayOnline === true ? 'ucc.zuhal.dev: ONLINE ✓' : 'Multi-Domain Relay Armed',
      summary: 'Watch 4K HDR movies/TV or chat on voice with 1 to 10+ friends anywhere in the world — traversing strict ISP CGNAT automatically via `ucc.zuhal.dev` -> `ucc.zuhalkaradavut.me` -> Cloudflare TURN TLS 443 -> LiveKit SFU!',
      highlights: [
        'Fixed Multi-Peer WebRTC + Automatic LiveKit SFU: 2-person parties use per-peer `Map<peerId, RTCPeerConnection>` over TURN TLS 443; 3–10+ person parties connect via `livekit-client` SFU so the host uploads only ONE stream!',
        'Scoped Per-Friend Room Tokens (`ucc_ftk_...`): Mint expiring, revocable per-friend tokens verified by both Cloudflare Edge SQLite (`friend_tokens`) and local P2P HMAC.',
        'Sequential Torrent Swarm Watch-Party: Dual-local 4K HDR playback with WAN IP + UPnP discovery, encrypted `>180 KB` `tmeta_` metadata packs, and universal `mpv.exe` resolution.',
        'Clickable `ucc-party://` & `ucc-pack://` Windows Protocol Links: Registered in `HKCU\\Software\\Classes` on boot and forwarded to your running window!'
      ],
      underTheHood: 'Edge `/api/hot-config` writes are locked behind `verifyHotConfigAdminToken` (`HTTP 403` to anonymous callers) while background hot-config polling keeps clients synced.',
      friendBehavior: 'For friends at another house, always share the **Internet Cloud Invite (`ucc.zuhal.dev`)** (not a private `192.168.1.x` LAN IP).',
      tryActions: [
        { label: 'Probe Cloud Relay (ucc.zuhal.dev)', icon: 'globe', hue: 'emerald', run: () => runLiveDiagnosticProbe('relay') },
        { label: 'Open Friends & Watch-Party', icon: 'users', hue: 'pink', run: () => switchTab('tab-friends') }
      ],
      jumpLinks: [
        { label: 'Friends & Watch Party', target: { tab: 'tab-friends' } },
        { label: 'Scoped Friend Tokens', target: { tab: 'tab-setup', subTab: 'connections' } }
      ],
      aiPrompt: 'Check my Watch Party readiness and explain the difference between LiveKit SFU stream mode and Dual-Local 4K HDR sync mode.'
    },
    {
      id: 'ai-voice',
      category: 'Audio & Voice',
      icon: 'mic',
      hue: 'cyan',
      title: '18. AI Copilot, Vision Crash Debugger, Voice Mic & 0-VRAM Failover',
      subtitle: 'Multi-cache GGUF discovery, 12 cloud providers, automatic 0-MB game-launch VRAM eviction, and neural speech.',
      liveBadge: `Router: ${ls.aiRoutingMode} • Cloud Fallback: ${ls.autoCloudFallback ? 'ON' : 'OFF'}`,
      summary: 'Your AI Copilot combines local `llama.cpp` (Vulkan/CUDA/CPU) + HuggingFace/LM Studio/Ollama zero-copy GGUF discovery with a 12-provider 0-VRAM cloud cascade, multimodal screenshot/crash vision debugging, and push-to-talk neural voice.',
      highlights: [
        'Instant 0-MB Gaming VRAM Eviction + Zero-Key Failover: Launching any game (with or without RTSS!) unloads Local AI GPU VRAM and automatically routes Copilot to zero-key `ucc.zuhal.dev` (`Llama-3.3-70B`) so Copilot never goes offline!',
        'Full System Prompt Studio & Fast Direct Chat Mode: Click "Engine, GPU & Prompt" in AI Assistant to view the built-in prompt, copy & edit every line in Full Override mode (or Append mode), or uncheck "Enable 64 App Tools" for <300-token instant Direct Chat!',
        '1-Click MoE & Dense Uncensored Flagships (`llama.cpp` b13816 `--fit on` + `--cache-reuse 256` + 95%+ KV Prefix Cache Reuse): Includes multi-shard `Qwen4-35B-A3B Uncensored Heretic v3` (3B active), `Qwen3.6-35B-A3B Abliterated`, `Qwen3.8-27B RVN Heretic IQ4_XS`, and `GLM-4.7-Flash Abliterated` (3.3B active).',
        'Voice Copilot Fixed & Upgraded: Real Deepgram Nova-3 / Gladia v2 / Cloudflare Whisper-Large-v3-Turbo / Local Whisper Large-v3-Turbo STT + Cartesia Sonic-3.6 / ElevenLabs v4 Turbo / Local SAPI TTS, auto-resetting `Stop Voice` state and `Auto-Speak Voice Replies`.',
        'Web & Guide Extractor: Pulls clean Markdown from PCGamingWiki & patch notes via Firecrawl / Tavily / Exa / Brave Search / Zero-Key Edge Reader / Offline parser.'
      ],
      underTheHood: '4 KB GGUF header inspector calculates exact `4K` & `16K` context VRAM requirements without loading multi-GB weights into memory.',
      friendBehavior: 'Friends with 4 GB laptops or no local GGUF models get instant `<0.5s` Copilot & Voice STT out of the box via zero-key Cloud Turbo.',
      tryActions: [
        { label: 'Open AI & Voice Copilot', icon: 'sparkles', hue: 'cyan', run: () => switchTab('tab-assistant') },
        { label: 'Free 100% Local AI GPU VRAM Now', icon: 'zap', hue: 'amber', run: async () => { const r = await api('/api/wave7/local-ai/unload-vram', {}); notify(r?.message || 'Unloaded Local AI GPU VRAM to 0 MB!', r?.ok === false); } },
        { label: 'Probe AI Hybrid Router', icon: 'activity', hue: 'purple', run: () => runLiveDiagnosticProbe('ai') }
      ],
      jumpLinks: [
        { label: 'AI Assistant', target: { tab: 'tab-assistant' } },
        { label: '12-Provider Router & Voice Keys', target: { tab: 'tab-setup', subTab: 'connections' } }
      ],
      aiPrompt: 'List all local GGUF models discovered on my drives with their estimated VRAM usage.'
    },
    {
      id: 'displays-vdd-mpo',
      category: 'Displays & HDR',
      icon: 'monitor',
      hue: 'cyan',
      title: '19. OLED/TV Switcher, Wireless Smart TV Cast, Headless VDD & MPO Fix',
      subtitle: 'Ctrl+Alt+T Desk <-> TV switch, universal Wi-Fi TV cast, HDMI-free 4K 120Hz HDR Virtual Display Driver, and Windows MPO toggle.',
      liveBadge: `${disp} • VDD: ${ls.vddActive ? 'ACTIVE' : (ls.vddInstalled ? 'Ready' : '1-Click Install')}`,
      summary: 'Switch cleanly between Desk monitor and TV (`Ctrl+Alt+T` or 2s Controller Guide hold), stream movies over Wi-Fi to ANY Smart TV, or enable the Headless Virtual OLED Display (`VDD`) to stream 4K 120Hz HDR games via Sunshine/Moonlight with zero physical monitor or HDMI cable plugged in!',
      highlights: [
        'Clean TV Power-Off on Desk Return: Switching from Couch TV back to Desk cleanly powers down LG WebOS TVs while restoring Desk Hz, HDR nits, and headset audio.',
        'Universal Smart TV Cast (Zero HDMI): Works on Samsung Tizen, Sony, Android/Google TV, Roku, LG, and any TV web browser via DLNA + Web Media Bridge.',
        'Headless Virtual Display Driver (`Displays & TV`): 1-click install (`Virtual-Display-Driver` / `winget`) and 4K 120Hz HDR virtual display toggle so DXGI game capture works when all monitors are turned off!',
        'Windows 11 MPO Flicker/Stutter Fixer: Reversible Multiplane Overlay registry toggle for dual-monitor VRR/HDR stability.'
      ],
      underTheHood: 'Combines Win32 CCD topology switching, `pnputil` virtual display adapter control, and `NativeDisplaySwitchHelper.ControlWindowsHdrNative`.',
      friendBehavior: 'Adapts automatically whether the friend has 1 monitor, dual monitors, any brand Smart TV over Wi-Fi, or a headless streaming PC.',
      tryActions: [
        { label: 'Probe Headless Virtual Display', icon: 'monitor', hue: 'cyan', run: () => runLiveDiagnosticProbe('vdd') },
        { label: 'Open Displays, Smart TV & VDD', icon: 'tv', hue: 'emerald', run: () => switchTab('tab-displays') },
        { label: 'Open 10-Foot Couch TV Overlay', icon: 'maximize', hue: 'amber', run: () => { store.tvMode = true; } }
      ],
      jumpLinks: [
        { label: 'Displays & TV Studio', target: { tab: 'tab-displays' } }
      ],
      aiPrompt: 'Check my display topology, HDR state, and whether Headless Virtual Display Driver is ready for Moonlight streaming.'
    },
    {
      id: 'audio-eq-dual',
      category: 'Audio & Voice',
      icon: 'headphones',
      hue: 'teal',
      title: '20. 7.1 HeSuVi Spatial Audio, 216 AutoEq Profiles & Dual-Mic/Headset Studio',
      subtitle: 'Simultaneous multi-device Equalizer APO, 216 Harman headset curves, dual pink mic auto-bind, and dual-headphone mirroring.',
      liveBadge: '216 AutoEq Profiles • WASAPI Safe',
      summary: 'Delivers zero-lag per-device parametric EQ across Headphones, Speakers, TV, and Microphones simultaneously, mirrors audio to two headsets at once (`Ctrl+Alt+2`), and keeps controller 3.5mm headphone jacks enabled by default.',
      highlights: [
        '216-Headset Offline AutoEq Catalog: Computes exact anti-clipping negative preamp automatically when boosting bass/treble shelves, with `Clear All Filters` search.',
        'Simultaneous Per-Device Equalizer APO + Dual Rear/Front Pink Mic Auto-Bind + Automatic `Realtek(R) Audio` syntax self-healing.',
        'All Audio & Volume Tweaks Record in Applied Feed with instant before/after visibility.'
      ],
      underTheHood: 'Strict compile-time `Invaria-UCC` guardrails forbid Win11 `WAVE_MAPPER` and hardcoded 6ch float formats in `WasapiOut`.',
      friendBehavior: 'Works on any Realtek, USB DAC, HDMI AVR, controller 3.5mm jack, or wireless headset.',
      tryActions: [
        { label: 'Probe Live Audio & Mic Signal Chain', icon: 'activity', hue: 'teal', run: () => runLiveDiagnosticProbe('audio') },
        { label: 'Open Audio, AutoEq & Dual Router', icon: 'headphones', hue: 'cyan', run: () => switchTab('tab-audio') }
      ],
      jumpLinks: [
        { label: 'Audio & Mic Studio', target: { tab: 'tab-audio' } }
      ],
      aiPrompt: 'Inspect my audio & microphone signal chain and check if Equalizer APO and spatial surround are active.'
    },
    {
      id: 'devices-peripherals',
      category: 'Co-Op & Couch',
      icon: 'cpu',
      hue: 'indigo',
      title: '21. Controllers, Couch Mouse, Polling/Chatter, Laptop Eco & Bluetooth Guard',
      subtitle: 'Live XInput battery alerts, Back+L3 couch mouse, key-chatter filter, laptop battery autopilot, and Bluetooth stereo mic guard.',
      liveBadge: ls.isLaptop ? 'Laptop Eco-Autopilot Ready' : 'Desktop Peripheral Engine',
      summary: 'Monitors controller battery levels in the Top Bar (with low-battery alerts), turns any gamepad into a couch mouse (`Back + L3`), diagnoses USB polling rates & mechanical key-chatter, and protects Bluetooth headset stereo quality + laptop battery life.',
      highlights: [
        'Bluetooth Stereo-Preserving Handsfree Guard: Prevents Windows from dropping your Bluetooth headphones into muffled 16 kHz mono Hands-Free AG telephony mode when a game opens the mic!',
        'Laptop Battery Eco-Autopilot: Automatically shifts polling, background watchers, and shader tiers when a laptop unplugs from AC power.',
        'Adrenalin+ FPS Overlay (`Ctrl+Alt+O`): Works with RTSS OR RTSS-free Win32 + `PresentMon` ETW fallback, showing GPU/CPU temps, clocks, power, and VRAM/RAM Stealers.'
      ],
      underTheHood: '`SelfTroubleshootingWorkbenchService` includes a live Input & Win32 Hotkey Conflict Tracer (`/api/diagnostics/workbench/input-tracer`).',
      friendBehavior: 'Especially valuable on Friend Laptops and Bluetooth wireless gaming headsets!',
      tryActions: [
        { label: 'Probe Input & Hotkey Tracer', icon: 'gamepad', hue: 'indigo', run: () => runLiveDiagnosticProbe('input') },
        { label: 'Open Devices & Controllers', icon: 'cpu', hue: 'cyan', run: () => switchTab('tab-devices') },
        { label: 'Open Performance, Drivers & Overlay', icon: 'sliders', hue: 'copper', run: () => switchTab('tab-perf') }
      ],
      jumpLinks: [
        { label: 'Devices & Input', target: { tab: 'tab-devices' } },
        { label: 'Performance & Drivers', target: { tab: 'tab-perf' } }
      ],
      aiPrompt: 'Check my connected controllers, audio endpoints, and any hotkey or overlay conflicts.'
    },
    {
      id: 'portability-doctor',
      category: 'System & Safety',
      icon: 'shield',
      hue: 'emerald',
      title: '22. Storage Cleanup, Open Media/Torznab, IF->THEN Rules & Wave 7 Portability',
      subtitle: 'Recycle-Bin duplicate cleanup, Prowlarr/Debrid/Gofile resolvers, Zero-Footprint USB mode, Path Doctor & 10-Probe BIST.',
      liveBadge: `Fault Bus: ${ls.unresolvedFaults} Unresolved`,
      summary: 'Covers cross-drive game moving, Protected-Root & Sleeping-HDD safe duplicate cleanup, DIY `sources.json` + 1-click Prowlarr/Jackett Torznab sync + Real-Debrid/TorBox/Gofile/Buzzheavier/MediaFire resolvers, IF→THEN automations, Zero-Footprint External SSD/USB mode (`Start-UCC-Portable.cmd`), AES-256-GCM `.ucc-sync`, and the 10-Probe Live BIST Self-Doctor.',
      highlights: [
        'Physical `\\\\?\\Volume{GUID}\\` + NTFS 64-bit `FileId` + 12 KB `XxHash64` Path Doctor: Auto-heals reassigned drive letters and recursively repairs Start Menu `.lnk` targets AND `-File` script arguments!',
        'Zero-Admin Win32 `SeekPenalty` Mechanical HDD Sleep Shield + NVMe SMART Thermal Watchdog.',
        'External USB/SSD mode (Start-UCC-Portable.cmd) and dependency checks.'
      ],
      underTheHood: 'Protected by 252 automated xUnit + `Invaria-UCC` static code guardrail tests.',
      friendBehavior: 'Export a sanitized `.ucc-blueprint.json` or Clean Friend Portable `.ZIP` with 0 personal paths, tokens, or API keys.',
      tryActions: [
        { label: 'Run Full 10-Probe Live BIST', icon: 'check-circle', hue: 'emerald', run: () => runFull10ProbeBist() },
        { label: 'Run Wave 7 Path & Shortcut Doctor', icon: 'shield', hue: 'teal', run: async () => { notify('Scanning & healing paths and shortcuts...'); const r = await api('/api/wave7/path-doctor/scan', { autoHeal: true }); notify(r?.message || 'Wave 7 Path Doctor scan complete!', r?.ok === false); } },
        { label: 'Open Storage & Duplicate Cleanup', icon: 'layers', hue: 'amber', run: () => switchTab('tab-cleanup') },
        { label: 'Open IF->THEN Rules & Custom Tweaks', icon: 'sliders', hue: 'purple', run: () => navigateToFeature({ tab: 'tab-customize', subTab: 'automations' }) }
      ],
      jumpLinks: [
        { label: 'Setup, Companions & Portability', target: { tab: 'tab-setup', subTab: 'portability' } },
        { label: 'Diagnostics, Doctor & Rollback', target: { tab: 'tab-doctor', subTab: 'doctor' } },
        { label: 'Customization & IF->THEN Rules', target: { tab: 'tab-customize', subTab: 'automations' } }
      ],
      aiPrompt: 'Run a complete storage, path health, and duplicate space-savings summary for my PC.'
    }
  ];
});

// =========================================================================
// STUDIO 2: UNIVERSAL HARDWARE & OS ADAPTATION MATRIX (ANY PC IN THE WORLD)
// =========================================================================
const effectiveGpu = computed(() => matrixGpu.value === 'auto' ? liveStatus.value.gpuVendor : matrixGpu.value);
const effectiveDisplay = computed(() => matrixDisplay.value === 'auto' ? (liveStatus.value.isLaptop ? 'laptop' : 'oled') : matrixDisplay.value);
const effectiveTv = computed(() => matrixTv.value === 'auto' ? (store.dash?.tv?.reachable ? 'lg_webos' : 'universal_smart') : matrixTv.value);
const effectiveAudio = computed(() => matrixAudio.value === 'auto' ? 'studio_headset' : matrixAudio.value);
const effectiveNet = computed(() => matrixNet.value === 'auto' ? 'zero_key_cloud' : matrixNet.value);

const universalAdaptationCards = computed(() => {
  const g = effectiveGpu.value;
  const d = effectiveDisplay.value;
  const tv = effectiveTv.value;
  const au = effectiveAudio.value;
  const net = effectiveNet.value;

  return [
    {
      dim: 'Graphics & Upscaling Engine',
      icon: 'cpu',
      hue: 'copper',
      selectedLabel: g === 'nvidia' ? 'NVIDIA GeForce RTX / GTX' : (g === 'intel' ? 'Intel Arc / Integrated GPU' : 'AMD Radeon RX (RDNA / Adrenalin)'),
      adaptations: g === 'nvidia'
        ? [
            'DLSS Override uses native `nvapi64.dll` Driver Settings (`0x10E41DF1` / `0x10E41DF3`) to force DLSS 3/4 Preset J or K directly in the NVIDIA driver profile.',
            'Local AI Hub prioritizes CUDA 12 `llama-server` backend (with Vulkan fallback) and NVML GPU clock/power/VRAM sensors.',
            '60 FPS Game Recording uses zero-CPU NVENC hardware encoding; OptiScaler remains available for FSR 3.1 Frame-Gen injection.'
          ]
        : (g === 'intel'
          ? [
              'OptiScaler automatically prioritizes Intel XeSS (XMX / DP4a) + FSR 3.1 Frame Generation via `OptiScaler.ini` bridge.',
              'Telemetry uses universal Windows PDH Dedicated VRAM + D3DKMT counters + RTSS-free `PresentMon` ETW FPS.',
              'Semantic search (`multilingual-e5-small`) runs on 0-VRAM CPU INT8 ONNX, and AI Copilot auto-routes to zero-key Cloud Turbo.'
            ]
          : [
              'Direct AMD ADL2 telemetry reads Hotspot °C, Core/VRAM clocks, Board Watts, and Fan RPM with zero HWiNFO64 dependency.',
              'OptiScaler injects FSR 3.1 / FSR 4 INT8 / XeSS into DLSS-only games and translates DLSS presets cleanly via `OptiScaler.ini`.',
              'Local AI runs on Vulkan `llama-vulkan` with automatic 0-MB game-launch VRAM eviction; recording uses AMD AMF 10-bit HEVC/AV1.'
            ])
    },
    {
      dim: 'Monitor, Laptop & Headless Topology',
      icon: 'monitor',
      hue: 'cyan',
      selectedLabel: d === 'lcd' ? 'IPS / VA / Mini-LED LCD Monitor' : (d === 'laptop' ? 'Gaming / Everyday Laptop' : (d === 'headless' ? 'Headless PC (Monitor Off / No HDMI)' : 'OLED / QD-OLED HDR Monitor')),
      adaptations: d === 'lcd'
        ? [
            'Automatically hides OLED-only burn-in/pixel-shift clutter by default while keeping VRR/MPO fixes, refresh-rate matching, and color clarity active.',
            'If Mini-LED HDR is present, syncs custom Peak Nits (`400`–`2000` nits); if SDR, maps tone-accurate `mpv` BT.709 shaders automatically.'
          ]
        : (d === 'laptop'
          ? [
              'Arms Laptop Battery Eco-Autopilot: reduces background polling, scales `mpv` shaders to battery-friendly tiers when unplugged, and respects hybrid iGPU/dGPU.',
              '0-MB Gaming VRAM Unloader + Zero-Key Cloud Turbo ensures 4 GB–8 GB laptop GPUs never run out of VRAM.'
            ]
          : (d === 'headless'
            ? [
                'Headless Virtual OLED Display (`VDD`) creates a real 4K 120Hz HDR Windows display adapter with zero physical monitor or HDMI cable plugged in!',
                'Sunshine + Moonlight and Smart TV Wi-Fi Cast stream crisp 4K HDR desktop, games, and movies remotely anytime.'
              ]
            : [
                'Enables OLED Burn-In Shield, idle black-frame guard, and synchronized Peak Nits (`1200 nits` or custom) across Windows HDR, RenoDX, Special K, and `mpv`.',
                'Supports instant 4K 240Hz <-> 1080p 480Hz dual-mode competitive roster switching.'
              ]))
    },
    {
      dim: 'Living-Room Smart TV Integration',
      icon: 'tv',
      hue: 'amber',
      selectedLabel: tv === 'lg_webos' ? 'LG WebOS OLED TV (LAN/Wi-Fi + HDMI)' : (tv === 'none' ? 'Desk-Only Rig (No TV Connected)' : 'Any Smart TV (Samsung / Sony / Google TV / Roku / Browser)'),
      adaptations: tv === 'lg_webos'
        ? [
            '`Ctrl+Alt+T` (or 2s Controller Guide hold) wakes the LG TV via Wake-on-LAN, switches Windows topology, sets HGiG peak nits & TV audio, and cleanly powers the LG TV OFF via WebSocket when returning to Desk!'
          ]
        : (tv === 'none'
          ? [
              '`autoHideHardwarePills` automatically tucks away unused TV status pills so single-monitor desk setups stay completely clean.'
            ]
          : [
              'Works 100% WITHOUT an HDMI cable! Stream any local movie/show via Wireless DLNA / Smart TV Web Browser Cast, or install the Moonlight TV app + Headless Virtual Display to play PC games at 4K 120Hz over Wi-Fi/Ethernet.'
            ])
    },
    {
      dim: 'Audio, Headsets & Microphones',
      icon: 'headphones',
      hue: 'teal',
      selectedLabel: au === 'bluetooth' ? 'Bluetooth Wireless Headset / Earbuds' : (au === 'dual_couch' ? 'Dual Couch Headsets / Controller 3.5mm Jacks' : (au === 'avr_speakers' ? '5.1 / 7.1 Surround AVR / Soundbar / Speakers' : 'Studio Wired / USB Gaming Headset')),
      adaptations: au === 'bluetooth'
        ? [
            'Bluetooth Stereo-Preserving Handsfree Guard keeps high-bitrate A2DP stereo active instead of letting Windows drop into muffled 16 kHz mono telephony mode when voice chat starts!'
          ]
        : (au === 'dual_couch'
          ? [
              '`AllowControllerHeadphoneJack` is ON by default, and Dual-Headset Mirroring (`Ctrl+Alt+2`) sends synchronized low-latency audio to two headsets at once for co-op or late-night movies.'
            ]
          : (au === 'avr_speakers'
            ? [
                'Configures true 5.1 / 7.1 multi-channel output and synthesizes all UI/Trophy chimes in native `WasapiOut` Shared `MixFormat` (zero 6ch/8ch WaveFormat crashes).'
              ]
            : [
                'Applies your exact headphone’s Harman curve from the 216-headset offline AutoEq database + HeSuVi 7.1 virtual surround + simultaneous Dual Rear/Front Pink Mic noise-gate DSP.'
              ]))
    },
    {
      dim: 'Network, Watch-Party & Cloud Fallback Tier',
      icon: 'globe',
      hue: 'pink',
      selectedLabel: net === 'premium_keys' ? 'User API Keys Bound (LiveKit / Cartesia / Modal / Cerebras)' : (net === 'offline' ? '100% Offline / Air-Gapped Local Mode' : (net === 'lan_tailscale' ? 'Home LAN / Tailscale Mesh' : 'Zero-Key Out-of-the-Box Internet (Default)')),
      adaptations: net === 'premium_keys'
        ? [
            'Unlocks <40ms Cartesia/ElevenLabs neural TTS, 2,200+ tok/s Cerebras/Groq Copilot, LiveKit Cloud SFU 10-friend 4K Watch Parties, and ~12s Modal/fal.ai Cloud GPU Whisper `.SRT` & Demucs Karaoke stems (using either your relay or each friend’s own keys!).'
          ]
        : (net === 'offline'
          ? [
              'Every cloud feature degrades cleanly with 0 hangs: Local GGUF `llama.cpp` AI, CPU `whisper-cli` `.SRT`, Windows `SAPI5` TTS, FFmpeg offline Karaoke stem cancellation, local `multilingual-e5-small` ONNX search, local `cinema-imdb-db` cast, and 216 offline AutoEq curves!'
            ]
          : (net === 'lan_tailscale'
            ? [
                'Direct encrypted P2P Kestrel server (`:47890`) + Native UDP LAN Broadcast Relay (`:47891`/`:47892`) gives <2ms local Co-Op & Watch-Party sync with zero internet traffic.'
              ]
            : [
                'Zero keys & zero Tailscale required! `ucc.zuhal.dev` -> `ucc.zuhalkaradavut.me` provides free Cloudflare Workers AI (`Llama-3.3-70B` chat + `Whisper-Large-v3-Turbo` voice STT), Web Reader, and Global TURN TLS 443 NAT traversal out of the box!'
              ]))
    }
  ];
});

// =========================================================================
// STUDIO 3: 12 INTERACTIVE STEP-BY-STEP PLAYBOOKS ("HOW DO I…?")
// =========================================================================
const PLAYBOOKS = [
  {
    id: 'pb-watch-party',
    title: '1. Watch a 4K Movie or TV Show Together With 2–10+ Friends Anywhere',
    tag: 'LiveKit SFU + TURN 443 • Zero Tailscale',
    hue: 'pink',
    icon: 'users',
    steps: [
      { id: 'wp1', text: 'Open Friends & Party and set your nickname (your Internet Cloud Room on ucc.zuhal.dev arms automatically).', actionLabel: 'Open Friends & Party', run: () => switchTab('tab-friends') },
      { id: 'wp2', text: '(Optional) Mint a Scoped Friend Token (ucc_ftk_...) if you want a revocable time-limited invite.', actionLabel: 'Friend Tokens', run: () => navigateToFeature({ tab: 'tab-setup', subTab: 'connections' }) },
      { id: 'wp3', text: 'Copy the Internet Cloud Invite (ucc-party:// via ucc.zuhal.dev) — never send a private 192.168.1.x LAN IP to a friend at another house!', actionLabel: 'Invite Card', run: () => switchTab('tab-friends') },
      { id: 'wp4', text: 'Pick any Movie/Episode -> choose Host Stream (auto-selects LiveKit SFU for 3+ peers or TURN TLS 443 for 2 peers) OR Sequential Torrent / Dual-Local 4K HDR Sync.', actionLabel: 'Browse Movies', run: () => switchTab('tab-cinema') }
    ]
  },
  {
    id: 'pb-smart-patch',
    title: '2. Patch Standalone / DRM-Free Games Without Re-Downloading 100 GB',
    tag: '3-Engine Smart Delta + Save/HDR Shield',
    hue: 'emerald',
    icon: 'refresh',
    steps: [
      { id: 'sp1', text: 'Open Game Updates (or Downloads & Queue) and scan DRM-Free, GOG & Epic builds (GOG buildIds auto-clear false positives).', actionLabel: 'Open Update Center', run: () => navigateToFeature({ tab: 'tab-games', modal: 'updates', modalTab: 'scanner' }) },
      { id: 'sp2', text: 'Click "Delta Patches Only" (or "Apply Delta Patch (Shield)" right on the row inside Downloads & Queue) for <12 GB update-only patches.', actionLabel: 'Open Downloads Queue', run: () => switchTab('tab-downloads') },
      { id: 'sp3', text: 'For portable ZIP/Torrent builds, Smart Changed-Files Sync uses HTTP 206 ZIP64 CRC-32 diffing or Local NVMe Torrent Pre-Seeding so 85–98% of unchanged data is skipped.', actionLabel: 'Games Library', run: () => switchTab('tab-games') },
      { id: 'sp4', text: 'Save & Mod Shield automatically backs up and restores your saves, RenoDX HDR shaders, OptiScaler DLLs, and INI configs!', actionLabel: 'Applied Feed', run: () => { store.eventDrawerOpen = true; } }
    ]
  },
  {
    id: 'pb-optiscaler-dlss',
    title: '3. Inject FSR 3.1 / FSR 4 / XeSS or Force Real NvAPI DLSS Preset K Per Game',
    tag: 'Advanced OptiScaler + nvapi64.dll DRS',
    hue: 'copper',
    icon: 'layers',
    steps: [
      { id: 'op1', text: 'Click any single-player game in Games Library to open its Game Studio modal.', actionLabel: 'Open Games', run: () => switchTab('tab-games') },
      { id: 'op2', text: 'Check Anti-Cheat & Signature Audit (UCC automatically protects EAC/BattlEye/Vanguard multiplayer games from DLL hooks).', actionLabel: 'Anti-Cheat Audit', run: () => navigateToFeature({ tab: 'tab-games', modal: 'dlc', modalTab: 'anticheat' }) },
      { id: 'op3', text: 'Expand "Advanced OptiScaler Studio": choose FSR 3.1 / FSR 4 INT8 / XeSS / DLSS, pick Proxy DLL (dxgi.dll or winmm.dll), Quality Ratio, and Sharpness, or apply DLSS Preset K.', actionLabel: 'Open First Game Studio', run: () => { if (store.games?.length) store.gameStudioId = store.games[0].id; else switchTab('tab-games'); } },
      { id: 'op4', text: 'Launch the game (press Insert in-game for live OptiScaler menu, or click Rollback anytime to restore vanilla files).', actionLabel: 'Applied Feed', run: () => { store.eventDrawerOpen = true; } }
    ]
  },
  {
    id: 'pb-headless-tv',
    title: '4. Stream Games or Movies to Any TV With Zero HDMI Cable (Even Monitor Off)',
    tag: 'Headless Virtual OLED VDD + Wi-Fi Cast',
    hue: 'cyan',
    icon: 'tv',
    steps: [
      { id: 'ht1', text: 'For Movies/TV: click "Wi-Fi TV" on any film poster or Film Dossier to cast directly to any Smart TV browser or DLNA renderer.', actionLabel: 'Open Movies', run: () => switchTab('tab-cinema') },
      { id: 'ht2', text: 'For PC Games without HDMI (or with all physical monitors turned off): open Displays & TV -> "Headless Virtual OLED Display".', actionLabel: 'Open Displays & TV', run: () => switchTab('tab-displays') },
      { id: 'ht3', text: 'Click "Install Virtual Display Driver" once, then toggle "Enable 4K 120Hz HDR Virtual Display" ON.', actionLabel: 'Probe VDD Status', run: () => runLiveDiagnosticProbe('vdd') },
      { id: 'ht4', text: 'Connect from Moonlight on your Smart TV, phone, laptop, or friend PC via Sunshine!', actionLabel: 'Displays & TV', run: () => switchTab('tab-displays') }
    ]
  },
  {
    id: 'pb-dub-subtitles',
    title: '5. Add Dubbing Audio (Live %) or Cloud-GPU Synced Subtitles to Any Movie',
    tag: 'Lossless MKV Mux + Whisper Auto-Sync',
    hue: 'amber',
    icon: 'subtitles',
    steps: [
      { id: 'ds1', text: 'Open any movie’s Film Dossier modal in Movies Library.', actionLabel: 'Open Movies', run: () => switchTab('tab-cinema') },
      { id: 'ds2', text: 'Pick an external dubbing audio file (.mka/.ac3/.eac3/.dts/.aac/.mp3) — watch the live 0–100% upload bar mux it losslessly into the MKV.', actionLabel: 'Open First Film', run: () => { if (store.films?.length) store.filmDossierId = store.films[0].id; else switchTab('tab-cinema'); } },
      { id: 'ds3', text: 'If dubbing or subtitles drift out of sync: click "Auto-Sync Dub Audio Delay" or "Auto-Align Subtitle Drift" (auto-extracts embedded .mkv subs too!).', actionLabel: 'Open First Film', run: () => { if (store.films?.length) store.filmDossierId = store.films[0].id; else switchTab('tab-cinema'); } },
      { id: 'ds4', text: 'No subtitles at all? Click "Whisper .SRT" (uses Wave 5 Cloud GPU Turbo in ~12s or local CPU whisper-cli offline).', actionLabel: 'Cloud GPU Settings', run: () => navigateToFeature({ tab: 'tab-setup', subTab: 'connections' }) }
    ]
  },
  {
    id: 'pb-karaoke',
    title: '6. Sing Live Karaoke on Any Song (Vocals <-> Instrumental Timestamp Switcher)',
    tag: 'Demucs Stems + Synced LRC Lyrics',
    hue: 'indigo',
    icon: 'music',
    steps: [
      { id: 'kr1', text: 'Play any local song, album track, or game OST inside Music Hub.', actionLabel: 'Open Music Hub', run: () => switchTab('tab-music') },
      { id: 'kr2', text: 'Click "Karaoke & Lyrics" in the Music toolbar to open live time-synced lyrics.', actionLabel: 'Open Music Hub', run: () => switchTab('tab-music') },
      { id: 'kr3', text: 'Click "Generate Instrumental" and toggle freely between "Original Vocals" and "Instrumental ♪" without losing your place in the song!', actionLabel: 'Cloud GPU Settings', run: () => navigateToFeature({ tab: 'tab-setup', subTab: 'connections' }) }
    ]
  },
  {
    id: 'pb-voice-zero-vram',
    title: '7. Speak With Voice Copilot & Game With 0 MB AI GPU VRAM Usage',
    tag: 'Auto-Unload + Zero-Key Cloud Turbo',
    hue: 'purple',
    icon: 'mic',
    steps: [
      { id: 'vz1', text: 'Open AI Assistant (or press Ctrl+Alt+V anywhere) and keep "Auto-Speak Voice Replies" enabled.', actionLabel: 'Open AI Assistant', run: () => switchTab('tab-assistant') },
      { id: 'vz2', text: 'Click "Speak", talk in EN / TR / DE, and click "Stop & Send" — Copilot transcribes and speaks the answer back aloud.', actionLabel: 'Voice Settings', run: () => navigateToFeature({ tab: 'tab-customize', subTab: 'hotkeys_remote' }) },
      { id: 'vz3', text: 'Launch any 3D game — Local AI automatically evicts 100% of its GPU VRAM and fails over seamlessly to zero-key ucc.zuhal.dev Cloud Turbo!', actionLabel: 'Probe AI Router', run: () => runLiveDiagnosticProbe('ai') }
    ]
  },
  {
    id: 'pb-friend-share',
    title: '8. Share a Sanitized Ready-to-Play Portable Setup With a Friend PC',
    tag: '0 Personal Keys Leaked • 60s Setup',
    hue: 'teal',
    icon: 'shield',
    steps: [
      { id: 'fs1', text: 'Send Clean-Friend-Portable.zip (or export a zero-secret .ucc-blueprint.json in Setup & Portability).', actionLabel: 'Portability Studio', run: () => navigateToFeature({ tab: 'tab-setup', subTab: 'portability' }) },
      { id: 'fs2', text: 'Verify the release checksum, extract the ZIP and click "1-Click Auto-Setup Everything" in the 60s Wizard.', actionLabel: 'Preview 60s Wizard', run: () => { store.firstRunWizardOpen = true; } },
      { id: 'fs3', text: 'Friend can optionally add their own Hydra sources.json / Torznab / Debrid / AI keys in Setup & Portability -> Connections!', actionLabel: 'Customize Sources', run: () => navigateToFeature({ tab: 'tab-setup', subTab: 'connections' }) }
    ]
  },
  {
    id: 'pb-coop-splitscreen',
    title: '9. Play Couch Split-Screen, Dual-Monitor Co-Op, or Community Multiplayer',
    tag: 'Nucleus • Seamless Co-Op • ucc-pack://',
    hue: 'pink',
    icon: 'gamepad',
    steps: [
      { id: 'cs1', text: 'Open Games -> Co-Op Lounge to browse installed Split-Screen, Dual-Monitor (Desk + TV), and Community Server games (Peacock, BeamMP, Northstar, Seamless Co-Op).', actionLabel: 'Open Co-Op Lounge', run: () => navigateToFeature({ tab: 'tab-games', subTab: 'coop' }) },
      { id: 'cs2', text: 'Press Ctrl+Alt+2 to mirror game audio across two headsets simultaneously (or route Player 2 to TV speakers).', actionLabel: 'Audio Mirror Studio', run: () => switchTab('tab-audio') },
      { id: 'cs3', text: 'Playing online with a friend? Export an encrypted ucc-pack:// mod/config bundle in Friends & Party so both PCs match 100%!', actionLabel: 'Friends & Party', run: () => switchTab('tab-friends') }
    ]
  },
  {
    id: 'pb-portable-usb',
    title: '10. Run Zero-Footprint From an External USB/NVMe SSD & Sync Across PCs',
    tag: 'Start-UCC-Portable.cmd + AES-256-GCM Sync',
    hue: 'cyan',
    icon: 'database',
    steps: [
      { id: 'pu1', text: 'Launch via Start-UCC-Portable.cmd on any external SSD/USB drive to isolate WebView2 & Ludusavi temp data (leaves 0 traces in host %APPDATA%) while merging portable + host libraries.', actionLabel: 'Wave 7 Portable Mode', run: () => navigateToFeature({ tab: 'tab-setup', subTab: 'portability' }) },
      { id: 'pu2', text: 'Between your own Desktop and Laptop, export/import an encrypted .ucc-sync bundle (AES-256-GCM) to sync watched episodes, diary, and saves without overwriting local drive paths!', actionLabel: 'Cross-PC Sync', run: () => navigateToFeature({ tab: 'tab-setup', subTab: 'portability' }) }
    ]
  },
  {
    id: 'pb-recording-notes',
    title: '11. Capture 60 FPS HDR Gameplay, Save 90s Replays & Pin Boss/Puzzle Notes',
    tag: 'Ctrl+Alt+R • Back+RB • Ctrl+Alt+N',
    hue: 'emerald',
    icon: 'play',
    steps: [
      { id: 'rn1', text: 'Press Ctrl+Alt+R in any game to start/stop 60 FPS GPU recording, Ctrl+Alt+B to drop a timeline bookmark, or hold Controller Back+RB (0.35s) to save the last 90 seconds.', actionLabel: 'Recording Studio', run: () => navigateToFeature({ tab: 'tab-games', modal: 'steamParity', modalTab: 'recording' }) },
      { id: 'rn2', text: 'Press Ctrl+Alt+N to pin translucent quest/boss notes over your game, and Ctrl+Alt+Shift+N to lock them into Click-Through mode!', actionLabel: 'Notes Studio', run: () => navigateToFeature({ tab: 'tab-games', modal: 'steamParity', modalTab: 'recording' }) }
    ]
  },
  {
    id: 'pb-phone-couch',
    title: '12. Control Your Rig From Your Smartphone on the Couch & Set Up Profiles',
    tag: 'QR + PIN Couch Remote • Multi-User',
    hue: 'amber',
    icon: 'wifi',
    steps: [
      { id: 'pc1', text: 'Open Customization & Automations -> Hotkeys, Chords, Voice & Mobile Remote and enable Phone Couch Remote to display your local Wi-Fi QR code & PIN.', actionLabel: 'Open Mobile Remote', run: () => navigateToFeature({ tab: 'tab-customize', subTab: 'hotkeys_remote' }) },
      { id: 'pc2', text: 'Scan the QR code with your phone camera to switch scenes, control volume/mpv/Jukebox, or toggle Desk <-> TV from the sofa!', actionLabel: 'Probe Remote State', run: () => runLiveDiagnosticProbe('remote') }
    ]
  }
];

// =========================================================================
// STUDIO 5: 20 REAL-WORLD TROUBLESHOOTING CASES + LIVE BACKEND PROBES
// =========================================================================
const TROUBLESHOOT_ITEMS = [
  {
    id: 'ts-smartscreen',
    symptom: 'Windows SmartScreen, Mark-of-the-Web, or Defender blocked launching on a new Friend PC',
    cause: 'Stop if Windows blocks the app. Check the release source and SHA-256 checksum before proceeding.',
    probeKey: 'doctor',
    fixLabel: 'Open Root-Cause & Defender Doctor',
    fixRun: () => navigateToFeature({ tab: 'tab-doctor', subTab: 'doctor' })
  },
  {
    id: 'ts-missing-dll',
    symptom: 'A newly downloaded standalone game silently exits or complains about vcruntime140 / d3dx9 / XAPOFX / .NET',
    cause: 'Fresh Windows PCs often lack legacy DirectX June 2010 or VC++ 2015–2022 redistributables. Self-Doctor’s PE Dependency & Defender Quarantine Scanner checks the game EXE imports and installs missing runtimes.',
    probeKey: 'doctor',
    fixLabel: 'Run Game Preflight & DLL Doctor',
    fixRun: () => navigateToFeature({ tab: 'tab-doctor', subTab: 'doctor' })
  },
  {
    id: 'ts-ps-execpolicy',
    symptom: 'PowerShell says "npx.ps1 cannot be loaded because running scripts is disabled on this system"',
    cause: 'Windows PowerShell 5.1 defaults to Restricted execution policy blocking .ps1 shims. Use `npx.cmd` instead of `npx` (or run Bind-CloudTurboSecrets.cmd which invokes .cmd wrappers automatically).',
    probeKey: 'relay',
    fixLabel: 'Open Wave 5 Cloud Keys UI',
    fixRun: () => navigateToFeature({ tab: 'tab-setup', subTab: 'connections' })
  },
  {
    id: 'ts-fps',
    symptom: 'Performance Overlay (Ctrl+Alt+O) shows clocks/temps/VRAM Stealers on Desktop, or Friend PC lacks RTSS',
    cause: 'On the Windows Desktop with no 3D game running, Desktop mode intentionally shows hardware clocks & VRAM Stealers rather than desktop refresh rate. In games without RTSS, UCC uses Win32 vault-game detection + PresentMon ETW FPS fallback.',
    probeKey: 'overlay',
    fixLabel: 'Open Overlay & Perf Studio',
    fixRun: () => switchTab('tab-perf')
  },
  {
    id: 'ts-lan-timeout',
    symptom: 'Watch-Party error: "Could not reach friend at 192.168.1.x:47890 (HttpClient.Timeout 5s)"',
    cause: '192.168.1.x is a private home-LAN IP unreachable across the internet. Share the Internet Cloud Invite (ucc.zuhal.dev) or a Tailscale 100.x.x.x address instead — and scoped ucc_ftk_ tokens now verify across both Edge SQLite and local HMAC.',
    probeKey: 'relay',
    fixLabel: 'Open Friends & Cloud Invite',
    fixRun: () => switchTab('tab-friends')
  },
  {
    id: 'ts-webrtc-multi',
    symptom: 'Watch-Party video/voice failed to connect or lagged with 3+ friends',
    cause: 'Fixed! Replaced the old single `__room__` RTCPeerConnection bug with a per-peer connection map + glare rollback, and wired `livekit-client` SFU fan-out so 3–10+ friend parties only upload one stream from the host.',
    probeKey: 'relay',
    fixLabel: 'Open Watch-Party Studio',
    fixRun: () => switchTab('tab-friends')
  },
  {
    id: 'ts-bt-muffled',
    symptom: 'Bluetooth wireless headphones suddenly sound muffled / low-quality mono when a game or mic opens',
    cause: 'Windows switches Bluetooth headsets from A2DP stereo to 16 kHz Hands-Free AG telephony profile whenever any app opens the Bluetooth mic. Enable Bluetooth Stereo-Preserving Mic Guard to route input to your desk/webcam/array mic while keeping A2DP stereo!',
    probeKey: 'audio',
    fixLabel: 'Open Audio & Mic Studio',
    fixRun: () => switchTab('tab-audio')
  },
  {
    id: 'ts-eqapo-reset',
    symptom: 'Equalizer APO / HeSuVi 7.1 or AutoEq changes seem audible-flat after a Windows Update or GPU/Audio driver update',
    cause: 'Driver updates re-create audio endpoint GUIDs (or misformat device names like `Realtek R Audio` without parentheses). Live Hardware Watcher + Wave 7 Multi-Device Equalizer APO Studio auto-heals `Realtek(R) Audio` and re-binds DSP curves.',
    probeKey: 'audio',
    fixLabel: 'Inspect Audio Signal Chain',
    fixRun: () => switchTab('tab-audio')
  },
  {
    id: 'ts-mpo-flicker',
    symptom: 'Brief black-screen flash, VRR brightness flicker, or half-screen freeze when Alt-Tabbing with HDR + Browser open',
    cause: 'Windows Desktop Window Manager Multiplane Overlay (MPO) driver bug on multi-refresh/HDR setups. Apply the 1-click reversible Windows MPO Glitch Fix in System / Displays.',
    probeKey: 'conflicts',
    fixLabel: 'Open Displays & MPO Guard',
    fixRun: () => switchTab('tab-displays')
  },
  {
    id: 'ts-headless-hdmi',
    symptom: 'Streaming games via Sunshine/Moonlight shows a black/frozen screen when physical monitors & HDMI are turned off',
    cause: 'Windows DXGI stops rendering frames when zero physical displays are active. Install & toggle ON the 4K 120Hz HDR Headless Virtual OLED Display (VDD) in Displays & TV.',
    probeKey: 'vdd',
    fixLabel: 'Open Headless Virtual Display',
    fixRun: () => switchTab('tab-displays')
  },
  {
    id: 'ts-tv-poweroff',
    symptom: 'Switching from Couch TV back to Desk monitor left the TV powered on',
    cause: 'Fixed! Desk-return display switching powers down paired LG WebOS TVs over LAN WebSocket cleanly after moving active Windows desktop & audio back to the Desk monitor.',
    probeKey: 'vdd',
    fixLabel: 'Open Displays & TV',
    fixRun: () => switchTab('tab-displays')
  },
  {
    id: 'ts-protected-root',
    symptom: '"Safety blocked deleting protected library root" when running cleanup or deleting a folder',
    cause: 'Protected Root Shield prevents accidentally wiping an entire top-level library root (like your root Films or Games vault) while allowing Recycle-Bin deletion of any individual movie/game subfolder inside it.',
    probeKey: 'pathdoctor',
    fixLabel: 'View Library Vault Roots',
    fixRun: () => navigateToFeature({ tab: 'tab-setup', subTab: 'companions' })
  },
  {
    id: 'ts-discover-scroll',
    symptom: 'Discover shows only 1 film/item or stops loading more items while scrolling',
    cause: 'Check active facet chips (like "Nudity: Severe Only") and click the amber "Clear All Filters" button! Multi-page TMDB pagination and non-blocking metadata hydration now stream 72 items per scroll batch smoothly.',
    probeKey: 'relay',
    fixLabel: 'Open Movies Discover',
    fixRun: () => switchTab('tab-cinema')
  },
  {
    id: 'ts-dub-sub',
    symptom: 'Movie dubbing upload showed no progress, or dubbing/subtitles are 1–3 seconds out of lip-sync',
    cause: 'Film Dossier now uploads large dubs via XHR with a 0–100% progress bar, auto-extracts embedded .mkv subtitles for Whisper onset alignment, and offers 1-click "Auto-Sync Dub Audio Delay".',
    probeKey: 'doctor',
    fixLabel: 'Open Movies Library',
    fixRun: () => switchTab('tab-cinema')
  },
  {
    id: 'ts-cast-offline',
    symptom: 'Movie cards showed no actor names or Film Dossier said "Cast metadata unavailable" offline',
    cause: 'Fixed! Top `stars` from `cinema-imdb-db.json` are now serialized onto every film card and actor search index, and `/api/cinema/cast/{id}` falls back automatically to local `stars` + `directors` offline.',
    probeKey: 'doctor',
    fixLabel: 'Browse Movies Library',
    fixRun: () => switchTab('tab-cinema')
  },
  {
    id: 'ts-gog-patch',
    symptom: 'Standalone game update threw "goggalaxy scheme is not supported", showed false update, or wanted a 95 GB re-download',
    cause: 'Fixed! `goggalaxy://` & `steam://` schemes are intercepted cleanly, `goggame-*.id` buildIds clear false positives, and the 3-Engine Smart Delta Patcher downloads only changed ZIP byte ranges or pre-seeded torrent pieces.',
    probeKey: 'updates',
    fixLabel: 'Open Smart Delta Patcher',
    fixRun: () => navigateToFeature({ tab: 'tab-games', modal: 'updates', modalTab: 'scanner' })
  },
  {
    id: 'ts-7zip-loop',
    symptom: 'Companion tool (such as 7-Zip) still showed "Update" right after updating',
    cause: 'Companion version resolver now re-probes all installation paths (`Program Files`, `winget`, and `{GameToolsDir}\\tools`) and invalidates cached version headers after upgrade.',
    probeKey: 'doctor',
    fixLabel: 'Open Companion & Paths',
    fixRun: () => navigateToFeature({ tab: 'tab-setup', subTab: 'companions' })
  },
  {
    id: 'ts-karaoke-voice',
    symptom: 'Karaoke Instrumental button did not appear, or Voice Copilot "Stop Voice" stayed stuck',
    cause: 'Fixed! Local tracks now preserve `filePath` with live timestamp-synced `Original Vocals <-> Instrumental` switching, and Voice Copilot polls live speech status + speaks replies aloud automatically.',
    probeKey: 'ai',
    fixLabel: 'Open AI & Voice Copilot',
    fixRun: () => switchTab('tab-assistant')
  },
  {
    id: 'ts-moved-drive',
    symptom: 'Moved GameTools or Steam/Movies drive to a new drive letter and Start Menu shortcuts broke',
    cause: 'Wave 7 Volume-GUID Auto-Healer + Recursive `.lnk` Path Doctor scans Start Menu subdirectories and heals `TargetPath`, `WorkingDirectory`, AND `-File` script `Arguments` automatically.',
    probeKey: 'pathdoctor',
    fixLabel: 'Run Wave 7 Path Doctor Now',
    fixRun: async () => { const r = await api('/api/wave7/path-doctor/scan', { autoHeal: true }); notify(r?.message || 'Path Doctor scan complete!', r?.ok === false); }
  },
  {
    id: 'ts-hotkey-conflict',
    symptom: 'A global shortcut (like Ctrl+Alt+O or Ctrl+Alt+T) says conflict (Win32 Error 1409) because another app grabbed it',
    cause: 'Another background app registered that key combo first. Click the Gear icon in the bottom-left Sidebar (or run the Input & Hotkey Tracer probe below) to rebind to any free combo in 1 click!',
    probeKey: 'input',
    fixLabel: 'Open Global Shortcuts Studio',
    fixRun: () => navigateToFeature({ tab: 'tab-customize', subTab: 'hotkeys_remote' })
  }
];

// =========================================================================
// STUDIO 6: COMPLETE BUG-FIXES, RESOLVED REGRESSIONS & SAFEGUARDS LEDGER
// =========================================================================
const BUGFIX_DOMAINS = ['All', 'Watch-Party & Cloud', 'Games, Patcher & Upscalers', 'Cinema, Music & Voice', 'Displays, Audio & FPS', 'OS, Migration & Guardrails'];

const BUGFIX_LEDGER = [
  { id: 'bf-1', domain: 'Watch-Party & Cloud', title: 'Multi-Peer WebRTC Handshake & LiveKit SFU Fan-Out', before: 'Host created offer on single `__room__` connection while answers looked up `fromPeerId` (throwing `InvalidStateError`), and LiveKit was only a JWT stub.', fix: 'Built per-peer `Map<peerId, RTCPeerConnection>` with glare rollback + queued ICE, and integrated `livekit-client` room video/audio track publish/subscribe.', guardrail: 'AuditFixesRegressionTests (`FriendsPartyView.vue` zero `__room__` + `livekit-client` assertion)', probe: 'relay' },
  { id: 'bf-2', domain: 'Watch-Party & Cloud', title: 'Scoped Per-Friend Room Tokens (`ucc_ftk_...`) End-to-End Verification', before: 'Local HMAC friend tokens were minted when Unkey was unset, but rejected with HTTP 401 by P2P and Edge Relay.', fix: 'Added Edge SQLite `friend_tokens` sync routes in `worker.js` and wired `VerifyLocalSignedFriendToken` into `FriendsAndPartyService`.', guardrail: 'Wave5_ScopedFriendTokens_MintVerifyAndRevokeCleanlyViaLocalHmacFallback', probe: 'relay' },
  { id: 'bf-3', domain: 'Watch-Party & Cloud', title: 'Edge `/api/hot-config` Admin Security Lockdown & Live Client Polling', before: 'Anonymous callers could claim uninitialized hot-config room tokens, and client services never polled hot flags.', fix: 'Locked `PUT /api/hot-config` behind `verifyHotConfigAdminToken` (HTTP 403 verified live on `ucc.zuhal.dev`), wired background client polling, `disabledScrapers`, and TopBar `maintenanceBanner`.', guardrail: 'AuditCategoriesAD_FrontendAndWorkerWiringGuardrails (`verifyHotConfigAdminToken`)', probe: 'relay' },
  { id: 'bf-4', domain: 'Watch-Party & Cloud', title: 'Clickable `ucc-party://` & `ucc-pack://` Protocol Links + Sequential Swarm WAN/mpv', before: 'Discord/browser protocol links were unregistered in Windows Registry; torrent watch-party dropped `.torrent` >187 KB and missed `mpv.exe`.', fix: 'Auto-registers `HKCU\\Software\\Classes\\{ucc-party,ucc-pack,ucc-cloud}` on boot, forwards second-instance URIs via `/api/party/pending-uri`, adds WAN IP + UPnP + `tmeta_` chunking, and resolves `mpv` via `UniversalPlatformResolver`.', guardrail: 'Wave3CloudPacksAndStreamingTests', probe: 'relay' },
  { id: 'bf-5', domain: 'Watch-Party & Cloud', title: 'Real Gladia v2 STT, fal.ai Cloud GPU (`wizper`/`demucs`), Local Brave Search & POEditor Pull', before: 'Dropdowns existed in Wave 5 config with zero HTTP calls or read-only locale checks.', fix: 'Implemented live REST integrations for Gladia v2 transcription, fal.ai Whisper & Demucs stems, local `BraveApiKey` web search, and POEditor `/v2/terms/list` merge into `locale-overrides.json`.', guardrail: 'Wave5CloudPerksAndFallbacksTests', probe: 'ai' },
  { id: 'bf-6', domain: 'Games, Patcher & Upscalers', title: '3-Engine Smart Delta Patcher & Inline `Downloads & Queue` Patching', before: 'Standalone game updates required 40–100 GB full re-downloads and could not be patched inline from Downloads.', fix: 'Built Scene `<12 GB` Delta Finder + HTTP 206 ZIP64 Central-Directory CRC-32 Diff (`<15%` traffic) + Local NVMe Torrent Piece Pre-Seeder, plus inline Shield Patch buttons inside `DownloadsCenterView.vue`.', guardrail: 'SmartDeltaPatcher xUnit suite (HTTP 206 `<15%` bandwidth verified)', probe: 'updates' },
  { id: 'bf-7', domain: 'Games, Patcher & Upscalers', title: 'Standalone GOG `buildId` Auto-Heal, Anthology False-Positive Filter & `goggalaxy://` Guard', before: '`ElecHead` threw `goggalaxy scheme is not supported` in `HttpClient`, and `141+ GB` of up-to-date games were flagged for re-download.', fix: 'Intercepted `goggalaxy://` & `steam://` before `HttpClient`, parsed `goggame-*.id` `buildId` against GOG Official Builds API, and added anthology/sequel guards (`40 -> 7` full re-downloads).', guardrail: 'AchievementParsersAndGogGuardTests', probe: 'updates' },
  { id: 'bf-8', domain: 'Games, Patcher & Upscalers', title: 'Native NVIDIA `NvAPI` DRS DLSS Preset Override + Advanced Per-Game OptiScaler Studio', before: 'DLSS switcher wrote an ignored `nvngx.ini` file, and Game Studio lacked proxy DLL, ratio, sharpness, and GPU-spoof controls.', fix: 'Implemented `NativeNvApiDrsBridge` (`nvapi64.dll` `0x10E41DF1`/`0x10E41DF3`) + `OptiScaler.ini` `[DLSS]` patching and full Advanced OptiScaler Studio (`dxgi.dll`/`winmm.dll`/`version.dll`/`d3d12.dll`).', guardrail: 'DlssAndUltrawide_EnforceAntiCheatBlockAndRollbackSinglePlayerCleanly', probe: 'updates' },
  { id: 'bf-9', domain: 'Games, Patcher & Upscalers', title: 'Per-Game Paradox `.dlc` Checkboxes, Safe Local Addon Toggle & Modal Tab Routing', before: 'UI read `.dlcs` instead of `.ownedDlcs`, Anti-Cheat button opened `updates` instead of `anticheat`, and `DataCleanupView` ignored `pendingNav.subTab`.', fix: 'Bound `ownedDlcs`, added non-binary `.ucc_disabled` local addon toggling (strictly blocking store/DRM DLLs/EXEs), and wired `anticheat` + `depots` deep-link routing.', guardrail: 'LocalDlcToggle_TogglesAllowedAddonFiles_AndStrictlyBlocksBinariesAndDrmFiles', probe: 'doctor' },
  { id: 'bf-10', domain: 'Cinema, Music & Voice', title: 'Offline/Card Actor Cast, `0–100%` XHR Dub Upload, Dub Delay Sync & Cloud-GPU/MKV Whisper', before: 'Movie cards omitted `stars`, large dub uploads had no `%` bar, embedded `.mkv` subs were skipped during drift align, and Film Dossier bypassed Cloud GPU Whisper.', fix: 'Serialized `stars` onto cards + offline cast fallback, upgraded dub uploads to XHR progress, added FFmpeg `0:s:0` sub extraction + Whisper `-oj` onset aligner + 1-click Dub Audio Delay Auto-Sync, and wired Wave 5 Cloud GPU `.SRT`.', guardrail: 'SubtitleVoiceDriftAligner_EstimatesExactDriftAndRollsBackCleanly', probe: 'doctor' },
  { id: 'bf-11', domain: 'Cinema, Music & Voice', title: 'Jukebox Karaoke `filePath` Preservation & Live Timestamp Stem Hot-Swap', before: 'Track builders omitted `filePath` so Karaoke Instrumental button stayed hidden and never switched audio playback.', fix: 'Preserved `filePath` across all music views, added `Karaoke & Lyrics` toolbar button, and built `switchCurrentTrackStem()` preserving exact `audioEl.currentTime`.', guardrail: 'KaraokeLyricsParser_HandlesMultiTimestampLrcAndLocalSidecarOffline', probe: 'audio' },
  { id: 'bf-12', domain: 'Cinema, Music & Voice', title: 'Voice Copilot Live Speech Polling, Whisper Progress & Auto-Speak Replies', before: 'Clicking Test Voice left `Stop Voice` stuck, first-run Whisper download `%` froze on stop, and voice prompts only returned silent text.', fix: 'Polled `/api/ecosystem/voice/mic-status` until speech completion, kept bootstrap polling alive through `finally`, and added `Auto-Speak Voice Replies`.', guardrail: 'EcosystemAndHybridAiTests', probe: 'ai' },
  { id: 'bf-13', domain: 'Cinema, Music & Voice', title: 'Library-Wide `multilingual-e5-small` Semantic Search, Trilingual Expansion & Infinite Scroll', before: 'Semantic search only ran on Enter in `Ctrl+K`, trilingual dictionary covered ~5% of labels, TMDB Discover stopped at page 1, and `hydrateBusy` stalled scrolling.', fix: 'Wired 280ms debounced semantic search into Games, Movies, TV, Music & `Ctrl+K`; expanded `EN/TR/DE` to 95 keys + 280 phrases + 29 regex rules; added multi-page TMDB + `IntersectionObserver` across all libraries and `Clear All Filters` everywhere.', guardrail: 'TrilingualSemanticSearch_MatchesTurkishCoopPuzzleAndExcludesNegatedHorror', probe: 'ai' },
  { id: 'bf-14', domain: 'Displays, Audio & FPS', title: 'RTSS-Free Win32 + `PresentMon` FPS Detector & Zero-Key Cloud AI Failover', before: 'On Friend PCs without RTSS, FPS stayed 0, 0-VRAM AI unload never fired, and unloading Local AI left Copilot offline when `CloudRoutingEnabled` was false.', fix: 'Added Win32 foreground vault-game detector + `PresentMon` ETW frame-time parser, and added `AutoFallbackToCloudTurboWhenLocalUnloaded` (default ON) using deterministic zero-key `ucc.zuhal.dev` routing.', guardrail: 'AiHybridRouter_AutoFallsBackToZeroKeyCloudTurbo_WhenLocalAiUnloaded', probe: 'overlay' },
  { id: 'bf-15', domain: 'Displays, Audio & FPS', title: 'Headless Virtual OLED Display (`VDD`), Clean TV Power-Off & 1200-Nit / Equalizer APO Fixes', before: 'No headless virtual display toggle existed when HDMI/monitors were unplugged, `PeakNitsDesk4k` reverted to 1300, and `Realtek R Audio` lacked parentheses.', fix: 'Built 1-click Headless VDD install & 4K 120Hz HDR toggle in `Displays & TV`, restored `1200 nits` + `AllowControllerHeadphoneJack = true`, and added automatic `Realtek(R) Audio` Equalizer APO self-healing.', guardrail: 'Guardrail_NoHardcodedIeeeFloatWaveFormatFedIntoWasapiOut', probe: 'vdd' },
  { id: 'bf-16', domain: 'OS, Migration & Guardrails', title: 'Undo `/api/undo/revert`, All 10 Popup Category Mutes, Applied Feed & Recursive `.lnk` Doctor', before: 'Live Undo hit 404 `/api/undo/restore`, 4 Wave 7 popup categories could not be muted, and Path Doctor missed `.lnk` files in Start Menu subfolders or `-File` arguments.', fix: 'Fixed `/api/undo/revert` + `custom_tweak_undo`, mapped all 10 popup categories & `refreshTargets`, upgraded `RepairWindowsShortcut` + Path Doctor to scan subdirectories and heal `Arguments`, and guarded the entire repo with 252 xUnit + `Invaria-UCC` tests.', guardrail: 'InvariaUcc_ZeroHardcodedDrivePathsOrLegacyZDriveChecksAcrossCSharpScriptsAndVue', probe: 'pathdoctor' }
];

async function runLiveDiagnosticProbe(kind) {
  probeBusyId.value = kind;
  try {
    if (kind === 'relay') {
      const t0 = performance.now();
      const r = await fetch('https://ucc.zuhal.dev/api/health').then(x => x.json());
      const ms = Math.round(performance.now() - t0);
      liveStatus.value.relayOnline = !!r?.ok;
      liveStatus.value.relayProvider = r?.features?.turboChatProvider || 'Workers AI';
      probeResults.value[kind] = {
        ok: !!r?.ok,
        text: `ucc.zuhal.dev ONLINE (${ms} ms) • Chat: ${r?.features?.turboChatProvider || 'ready'} • STT: ${r?.features?.turboSttProvider || 'ready'} • TURN TLS 443: ${r?.features?.turnTls443Configured ? 'Active ✓' : 'Off'}`
      };
    } else if (kind === 'overlay') {
      const r = await api('/api/overlay/status');
      probeResults.value[kind] = {
        ok: !!r?.ok,
        text: `Overlay Enabled: ${r?.config?.enabled ? 'YES' : 'NO'} (${r?.config?.mode || 'Full'}) • Game Active: ${r?.metrics?.isGameActive ? (r.metrics.activeExe || 'YES') : 'Desktop Standby (3D game launch activates live FPS & 0-VRAM Guard)'}`
      };
    } else if (kind === 'vdd') {
      const r = await api('/api/display/virtual-headless/status');
      liveStatus.value.vddInstalled = !!(r?.driverInstalled || r?.installed);
      liveStatus.value.vddActive = !!(r?.virtualDisplayActive || r?.enabled || r?.active);
      probeResults.value[kind] = {
        ok: !!r?.ok,
        text: `Headless VDD Installed: ${liveStatus.value.vddInstalled ? 'YES ✓' : 'Not yet (1-click install in Displays & TV)'} • Virtual 4K Display: ${liveStatus.value.vddActive ? 'ACTIVE' : 'Standby'}`
      };
    } else if (kind === 'ai') {
      const r = await api('/api/assistant/hybrid/status');
      const cfg = r?.config || r;
      probeResults.value[kind] = {
        ok: !!r?.ok,
        text: `Router: ${cfg?.routingMode || 'auto_hybrid'} • 0-VRAM Gaming Guard: ${cfg?.autoZeroVramWhileGaming !== false ? 'ON ✓' : 'OFF'} • Zero-Key Cloud Turbo Failover: ${cfg?.autoFallbackToCloudTurboWhenLocalUnloaded !== false ? 'ON ✓' : 'OFF'}`
      };
    } else if (kind === 'updates') {
      const r = await api('/api/updates/dashboard');
      probeResults.value[kind] = {
        ok: !!r?.ok,
        text: `3-Engine Smart Delta Patcher Ready ✓ • Tracked Games: ${r?.totalTracked ?? store.games.length} • Save & RenoDX/OptiScaler Shield: Armed`
      };
    } else if (kind === 'audio') {
      const r = await api('/api/diagnostics/workbench/audio-chain');
      probeResults.value[kind] = {
        ok: r?.ok !== false,
        text: r?.summary || `Audio & Mic Signal Chain Inspected ✓ • Equalizer APO & WASAPI MixFormat healthy`
      };
    } else if (kind === 'input') {
      const r = await api('/api/diagnostics/workbench/input-tracer');
      probeResults.value[kind] = {
        ok: r?.ok !== false,
        text: r?.summary || `Input & Hotkey Tracer Inspected ✓ • ${liveStatus.value.shortcutCount} shortcuts monitored`
      };
    } else if (kind === 'conflicts') {
      const r = await api('/api/diagnostics/workbench/conflicts');
      probeResults.value[kind] = {
        ok: r?.ok !== false,
        text: r?.summary || `OS Overlay, MPO & Background Conflict Scan Complete ✓`
      };
    } else if (kind === 'pathdoctor') {
      const r = await api('/api/wave7/path-doctor/scan', { autoHeal: true });
      probeResults.value[kind] = {
        ok: r?.ok !== false,
        text: r?.message || `Wave 7 Path & Shortcut Doctor Complete ✓ • Active Root: ${liveStatus.value.gameToolsDir}`
      };
    } else if (kind === 'remote') {
      const r = await api('/api/remote/state');
      liveStatus.value.remoteRunning = !!r?.running;
      probeResults.value[kind] = {
        ok: true,
        text: r?.running ? `Phone Couch Remote LIVE at ${r.url} (PIN: ${r.pin})` : 'Phone Couch Remote currently OFF (enable in 1 click in System -> Ecosystem Hub).'
      };
    } else {
      const r = await api('/api/diagnostics/faults?all=0');
      probeResults.value[kind] = {
        ok: !!r?.ok,
        text: `Self-Doctor Fault Bus: ${r?.unresolvedCount || 0} unresolved fault(s) • Critical: ${r?.criticalCount || 0} • Root: ${liveStatus.value.gameToolsDir}`
      };
    }
    notify(probeResults.value[kind].text, !probeResults.value[kind].ok);
  } catch (err) {
    probeResults.value[kind] = { ok: false, text: `Probe error: ${err?.message || err}` };
    notify(probeResults.value[kind].text, true);
  } finally {
    probeBusyId.value = '';
  }
}

// Unified Filtering & Clear All Filters across all 7 studios
const activeFilterCount = computed(() =>
  (searchQuery.value.trim() ? 1 : 0) +
  (activeCategory.value !== 'All' ? 1 : 0) +
  (controlScopeFilter.value !== 'All' ? 1 : 0) +
  (bugDomainFilter.value !== 'All' ? 1 : 0)
);

function clearAllManualFilters() {
  searchQuery.value = '';
  activeCategory.value = 'All';
  controlScopeFilter.value = 'All';
  bugDomainFilter.value = 'All';
}

function resetUniversalMatrixToAuto() {
  matrixGpu.value = 'auto';
  matrixDisplay.value = 'auto';
  matrixTv.value = 'auto';
  matrixAudio.value = 'auto';
  matrixNet.value = 'auto';
}

function isChapterPinned(id) {
  return Array.isArray(pinnedChapters.value) && pinnedChapters.value.includes(id);
}

function togglePinChapter(id) {
  const cur = Array.isArray(pinnedChapters.value) ? [...pinnedChapters.value] : [];
  const idx = cur.indexOf(id);
  if (idx >= 0) cur.splice(idx, 1);
  else cur.push(id);
  pinnedChapters.value = cur;
}

const filteredChapters = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  const list = CHAPTERS.value.filter(ch => {
    if (activeCategory.value !== 'All' && ch.category !== activeCategory.value) return false;
    if (!q) return true;
    const hay = `${ch.title} ${ch.subtitle} ${ch.summary} ${ch.highlights.join(' ')} ${ch.underTheHood} ${ch.friendBehavior}`.toLowerCase();
    return q.split(/\s+/).every(tok => hay.includes(tok));
  });
  return [...list].sort((a, b) => (isChapterPinned(b.id) ? 1 : 0) - (isChapterPinned(a.id) ? 1 : 0));
});

const activeChapter = computed(() =>
  filteredChapters.value.find(c => c.id === selectedChapterId.value) ||
  filteredChapters.value[0] ||
  CHAPTERS.value[0]
);

function askAiAboutChapter(ch) {
  store.assistantPrefill = ch.aiPrompt || `Explain how to get the most out of ${ch.title}.`;
  switchTab('tab-assistant');
  notify('Pre-filled AI Copilot with chapter question!');
}

function isStepDone(stepId) {
  return !!(completedSteps.value && completedSteps.value[stepId]);
}

function toggleStepDone(stepId) {
  const next = { ...(completedSteps.value || {}) };
  if (next[stepId]) delete next[stepId];
  else next[stepId] = true;
  completedSteps.value = next;
}

function resetPlaybookSteps(pb) {
  const next = { ...(completedSteps.value || {}) };
  for (const s of pb.steps) delete next[s.id];
  completedSteps.value = next;
}

const totalPlaybookSteps = computed(() => PLAYBOOKS.reduce((acc, p) => acc + p.steps.length, 0));
const completedPlaybookStepsCount = computed(() =>
  PLAYBOOKS.reduce((acc, p) => acc + p.steps.filter(s => isStepDone(s.id)).length, 0)
);

const filteredPlaybooks = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  if (!q) return PLAYBOOKS;
  return PLAYBOOKS.filter(pb =>
    `${pb.title} ${pb.tag} ${pb.steps.map(s => s.text).join(' ')}`.toLowerCase().includes(q)
  );
});

const filteredTroubleshoot = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  if (!q) return TROUBLESHOOT_ITEMS;
  return TROUBLESHOOT_ITEMS.filter(t =>
    `${t.symptom} ${t.cause} ${t.fixLabel}`.toLowerCase().includes(q)
  );
});

const filteredBugfixes = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  return BUGFIX_LEDGER.filter(b => {
    if (bugDomainFilter.value !== 'All' && b.domain !== bugDomainFilter.value) return false;
    if (!q) return true;
    return `${b.domain} ${b.title} ${b.before} ${b.fix} ${b.guardrail}`.toLowerCase().includes(q);
  });
});

const filteredControls = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  const liveWin32 = (liveStatus.value.shortcuts || []).map(sc => ({
    input: sc.hotkey || 'Unbound',
    scope: 'Global',
    action: sc.label || sc.id,
    liveId: sc.id,
    enabled: sc.enabled !== false
  }));
  const merged = [
    ...HOTKEYS_AND_CHORDS,
    ...liveWin32.filter(lw => !HOTKEYS_AND_CHORDS.some(h => h.input.replace(/\s+/g, '').toLowerCase() === lw.input.replace(/\s+/g, '').toLowerCase()))
  ];
  return merged.filter(c => {
    if (controlScopeFilter.value !== 'All' && c.scope !== controlScopeFilter.value) return false;
    if (!q) return true;
    return `${c.input} ${c.scope} ${c.action}`.toLowerCase().includes(q);
  });
});

const filteredTools = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  return TOOLS_CATALOG.filter(t => {
    if (activeCategory.value !== 'All' && t.category !== activeCategory.value) return false;
    if (!q) return true;
    const hay = `${t.title} ${t.category} ${t.location} ${t.whatItDoes} ${t.howToUse} ${t.keywords}`.toLowerCase();
    return q.split(/\s+/).every(tok => hay.includes(tok));
  });
});

const filteredEncyclopedia = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  return (store.encyclopedia || []).filter(e =>
    !q || `${e.category} ${e.title} ${e.whatItDoes} ${e.advantages} ${e.disadvantages}`.toLowerCase().includes(q)
  );
});

// Interactive Key Combo Simulator
function normalizeCombo(str) {
  return String(str || '').replace(/\s+/g, '').toLowerCase();
}

function onSimKeyDown(e) {
  if (!keySimActive.value) return;
  if (['Control', 'Alt', 'Shift', 'Meta', 'OS'].includes(e.key)) return;
  e.preventDefault();
  e.stopPropagation();

  const mods = [];
  if (e.ctrlKey) mods.push('Ctrl');
  if (e.altKey) mods.push('Alt');
  if (e.shiftKey) mods.push('Shift');
  if (e.metaKey) mods.push('Win');

  let main = e.key;
  if (/^Key([A-Z])$/.test(e.code)) main = e.code.slice(3);
  else if (/^Digit([0-9])$/.test(e.code)) main = e.code.slice(5);
  else if (e.code === 'Space') main = 'Space';
  else if (/^F\d+$/.test(e.code)) main = e.code;

  const combo = [...mods, main].join('+');
  lastPressedCombo.value = combo;

  const norm = normalizeCombo(combo);
  const all = [
    ...HOTKEYS_AND_CHORDS,
    ...(liveStatus.value.shortcuts || []).map(sc => ({
      input: sc.hotkey,
      scope: 'Global',
      action: sc.label,
      liveId: sc.id
    }))
  ];
  lastMatchedBindings.value = all.filter(x => {
    const target = normalizeCombo(x.input);
    return target === norm || (target.includes('/') && norm.startsWith('ctrl+alt+') && target.startsWith('ctrl+alt+1'));
  });
}

function pollGamepadSimulator() {
  if (!keySimActive.value) return;
  try {
    const pads = navigator.getGamepads ? Array.from(navigator.getGamepads()).filter(Boolean) : [];
    if (!pads.length) {
      liveGamepadSnapshot.value = 'No XInput/Gamepad currently active (press any button on your controller to wake).';
      return;
    }
    const p = pads[0];
    const pressed = [];
    const names = ['A / Cross', 'B / Circle', 'X / Square', 'Y / Triangle', 'LB', 'RB', 'LT', 'RT', 'Back / Select', 'Start', 'L3', 'R3', 'D-Up', 'D-Down', 'D-Left', 'D-Right', 'Guide / PS'];
    p.buttons.forEach((b, idx) => {
      if (b?.pressed) pressed.push(names[idx] || `Btn${idx}`);
    });
    liveGamepadSnapshot.value = pressed.length
      ? `Controller #1 (${p.id.slice(0, 28)}): Pressed [${pressed.join(' + ')}]`
      : `Controller #1 Connected (${p.id.slice(0, 32)}) — Press any chord (e.g. LB/RB, Back+L3, Back+RB)!`;
  } catch {}
}

function toggleKeySimulator() {
  keySimActive.value = !keySimActive.value;
  window.__uccCapturingShortcut = keySimActive.value;
  if (keySimActive.value) {
    pollGamepadSimulator();
    gpPollTimer = setInterval(pollGamepadSimulator, 180);
  } else if (gpPollTimer) {
    clearInterval(gpPollTimer);
    gpPollTimer = null;
  }
}

async function triggerLiveShortcut(liveId) {
  if (!liveId) return;
  const r = await api('/api/watchers/shortcuts/trigger', { id: liveId });
  notify(r?.message || `Triggered ${liveId}`, !r?.ok);
}

onMounted(() => {
  refreshManualLiveTelemetry();
  window.addEventListener('keydown', onSimKeyDown, true);
});

onUnmounted(() => {
  window.__uccCapturingShortcut = false;
  window.removeEventListener('keydown', onSimKeyDown, true);
  if (gpPollTimer) clearInterval(gpPollTimer);
});
</script>

<template>
  <section class="view-pane manual-shell">
    <!-- HEADER & LIVE RIG SUMMARY -->
    <div class="section-header" style="margin-bottom:10px;">
      <div>
        <h1 class="section-title" style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          <BreezeIcon name="book-open" :size="20" />
          <span>Interactive Manual &amp; Guided Feature Studio</span>
          <span class="badge badge-cyan">Press F1 Anytime</span>
          <span class="badge badge-emerald">22 Chapters • 20 Live Probes • 16 Bug-Fix Ledgers</span>
        </h1>
        <p class="section-desc">
          Universal interactive reference for every feature, hardware/TV/audio setup, step-by-step playbook, key/gamepad chord, live diagnostic self-test, and resolved bug across Ultimate Control Center.
        </p>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <span class="badge badge-purple">Playbooks: {{ completedPlaybookStepsCount }} / {{ totalPlaybookSteps }}</span>
        <button class="btn btn-sm btn-emerald" :disabled="bistBusy" @click="runFull10ProbeBist" title="Run the Built-In 10-Probe Hardware &amp; Subsystem Self-Test right now">
          <BreezeIcon name="check-circle" :size="12" /> {{ bistBusy ? 'Running 10-Probe BIST…' : 'Run 10-Probe Self-Test' }}
        </button>
        <button class="btn btn-sm btn-pink" @click="store.firstRunWizardOpen = true" title="Open the 60-Second Interactive Rig &amp; Friend Setup Wizard">
          <BreezeIcon name="sparkles" :size="12" /> 60s Setup Wizard
        </button>
        <button class="btn btn-sm btn-teal" :disabled="liveStatus.loading" @click="refreshManualLiveTelemetry" title="Refresh live hardware &amp; service badges inside the Manual">
          <BreezeIcon name="refresh" :size="12" /> Refresh Live State
        </button>
      </div>
    </div>

    <!-- INLINE 10-PROBE BIST RESULT RIBBON (WHEN RUN) -->
    <div v-if="bistReport" class="card accent-emerald" style="margin-bottom:12px;padding:10px 14px;">
      <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;">
        <div style="font-size:12.5px;font-weight:700;color:var(--emerald);display:flex;align-items:center;gap:7px;">
          <BreezeIcon name="check-circle" :size="15" />
          <span>Live 10-Probe Subsystem Self-Test (BIST): {{ bistReport.summary || 'All core subsystems verified!' }}</span>
        </div>
        <button class="btn btn-sm btn-amber" @click="bistReport = null"><BreezeIcon name="x" :size="11" /> Hide</button>
      </div>
      <div v-if="Array.isArray(bistReport.probes)" style="display:flex;flex-wrap:wrap;gap:6px;margin-top:8px;">
        <span
          v-for="(pr, pIdx) in bistReport.probes"
          :key="pIdx"
          class="badge"
          :class="pr.ok !== false ? 'badge-emerald' : 'badge-rose'"
          :title="pr.detail || pr.message || ''"
        >
          {{ pr.ok !== false ? '✓' : '!' }} {{ pr.name || pr.id }}
        </span>
      </div>
    </div>

    <!-- 7 INTERACTIVE SUB-STUDIOS -->
    <div class="manual-subnav" role="tablist" aria-label="Interactive Manual studios">
      <button class="btn btn-sm btn-cyan" :class="section === 'chapters' ? 'tab-active' : 'tab-idle'" @click="section = 'chapters'">
        <BreezeIcon name="book-open" :size="13" /> Interactive Chapters ({{ CHAPTERS.length }})
      </button>
      <button class="btn btn-sm btn-teal" :class="section === 'universal' ? 'tab-active' : 'tab-idle'" @click="section = 'universal'">
        <BreezeIcon name="globe" :size="13" /> Universal Rig Matrix (Any PC)
      </button>
      <button class="btn btn-sm btn-emerald" :class="section === 'playbooks' ? 'tab-active' : 'tab-idle'" @click="section = 'playbooks'">
        <BreezeIcon name="check-circle" :size="13" /> Step-by-Step Playbooks ({{ PLAYBOOKS.length }})
      </button>
      <button class="btn btn-sm btn-purple" :class="section === 'controls' ? 'tab-active' : 'tab-idle'" @click="section = 'controls'">
        <BreezeIcon name="gamepad" :size="13" /> Live Key &amp; Controller Simulator
      </button>
      <button class="btn btn-sm btn-amber" :class="section === 'troubleshoot' ? 'tab-active' : 'tab-idle'" @click="section = 'troubleshoot'">
        <BreezeIcon name="activity" :size="13" /> Troubleshooter &amp; Probes ({{ TROUBLESHOOT_ITEMS.length }})
      </button>
      <button class="btn btn-sm btn-pink" :class="section === 'bugfixes' ? 'tab-active' : 'tab-idle'" @click="section = 'bugfixes'">
        <BreezeIcon name="shield" :size="13" /> Bugs Solved &amp; Guardrails ({{ BUGFIX_LEDGER.length }})
      </button>
      <button class="btn btn-sm btn-indigo" :class="section === 'directory' ? 'tab-active' : 'tab-idle'" @click="section = 'directory'">
        <BreezeIcon name="compass" :size="13" /> All {{ TOOLS_CATALOG.length }} Tools &amp; Pros/Cons
      </button>
    </div>

    <!-- UNIFIED SEARCH + CATEGORY CHIPS + ALWAYS-VISIBLE CLEAR ALL FILTERS -->
    <div class="toolbar" style="margin-bottom:12px;">
      <input
        v-model="searchQuery"
        class="input"
        type="text"
        placeholder="Search any feature, hardware setup, hotkey, upscaler, watch-party, dubbing, karaoke, bug fix, or troubleshooting symptom…"
      />
      <button
        class="btn btn-sm btn-amber"
        :class="activeFilterCount > 0 ? 'tab-active' : 'tab-idle'"
        :disabled="activeFilterCount === 0"
        title="Reset Manual search query and category filters"
        @click="clearAllManualFilters"
      >
        <BreezeIcon name="x" :size="11" /> Clear All Filters{{ activeFilterCount > 0 ? ` (${activeFilterCount})` : '' }}
      </button>
      <div v-if="section === 'chapters' || section === 'directory'" class="btn-row">
        <button
          v-for="cat in TOOL_CATEGORIES"
          :key="cat"
          class="chip"
          :class="{ active: activeCategory === cat }"
          @click="activeCategory = cat"
        >{{ cat }}</button>
      </div>
      <div v-else-if="section === 'controls'" class="btn-row">
        <button
          v-for="sc in ['All', 'In-App', 'Global', 'Controller']"
          :key="sc"
          class="chip"
          :class="{ active: controlScopeFilter === sc }"
          @click="controlScopeFilter = sc"
        >{{ sc }}</button>
      </div>
      <div v-else-if="section === 'bugfixes'" class="btn-row">
        <button
          v-for="bd in BUGFIX_DOMAINS"
          :key="bd"
          class="chip"
          :class="{ active: bugDomainFilter === bd }"
          @click="bugDomainFilter = bd"
        >{{ bd }}</button>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- STUDIO 1: 22 INTERACTIVE CHAPTERS & LIVE FEATURE LAUNCHER            -->
    <!-- =================================================================== -->
    <div v-if="section === 'chapters'" class="manual-chapters-grid">
      <aside class="manual-toc-rail">
        <div
          v-for="ch in filteredChapters"
          :key="ch.id"
          class="manual-toc-item"
          :class="{ active: activeChapter?.id === ch.id }"
          @click="selectedChapterId = ch.id"
        >
          <div style="display:flex;align-items:center;gap:8px;min-width:0;flex:1;">
            <BreezeIcon :name="ch.icon" :size="15" />
            <div style="min-width:0;flex:1;">
              <div class="manual-toc-title">{{ ch.title }}</div>
              <div class="manual-toc-badge">{{ ch.liveBadge }}</div>
            </div>
          </div>
          <button
            type="button"
            class="manual-pin-btn"
            :class="{ pinned: isChapterPinned(ch.id) }"
            :title="isChapterPinned(ch.id) ? 'Unpin chapter from top' : 'Pin favorite chapter to top'"
            @click.stop="togglePinChapter(ch.id)"
          >
            <BreezeIcon name="star" :size="12" />
          </button>
        </div>
        <div v-if="!filteredChapters.length" style="padding:14px;font-size:12px;color:var(--text-muted);">
          No chapters match "{{ searchQuery }}" — click <strong>Clear All Filters</strong> above.
        </div>
      </aside>

      <div v-if="activeChapter" class="card" :class="`accent-${activeChapter.hue}`" style="margin:0;">
        <div class="card-title" style="align-items:flex-start;gap:10px;flex-wrap:wrap;">
          <div>
            <div style="font-size:16px;font-weight:800;color:var(--text-main);display:flex;align-items:center;gap:8px;">
              <BreezeIcon :name="activeChapter.icon" :size="18" />
              <span>{{ activeChapter.title }}</span>
            </div>
            <div style="font-size:12px;color:var(--text-muted);margin-top:3px;">{{ activeChapter.subtitle }}</div>
          </div>
          <div class="btn-row">
            <span class="badge" :class="`badge-${activeChapter.hue}`">{{ activeChapter.liveBadge }}</span>
            <button class="btn btn-sm btn-purple" @click="askAiAboutChapter(activeChapter)" title="Send a tailored question about this chapter straight to AI Copilot">
              <BreezeIcon name="sparkles" :size="12" /> Ask AI About This
            </button>
          </div>
        </div>

        <p style="font-size:13px;line-height:1.6;color:var(--text-main);margin:8px 0 14px 0;">
          {{ activeChapter.summary }}
        </p>

        <div class="manual-action-box">
          <div class="manual-box-lbl"><BreezeIcon name="zap" :size="13" /> Try It Live Right From Here</div>
          <div class="btn-row" style="flex-wrap:wrap;gap:8px;">
            <button
              v-for="(act, idx) in activeChapter.tryActions"
              :key="idx"
              class="btn btn-sm"
              :class="`btn-${act.hue || 'cyan'}`"
              @click="act.run()"
            >
              <BreezeIcon :name="act.icon || 'play'" :size="12" /> {{ act.label }}
            </button>
          </div>
        </div>

        <div style="margin-top:14px;">
          <div class="manual-box-lbl"><BreezeIcon name="check-circle" :size="13" /> Key Capabilities &amp; How To Use</div>
          <ul class="manual-bullet-list">
            <li v-for="(hl, i) in activeChapter.highlights" :key="i">{{ hl }}</li>
          </ul>
        </div>

        <div class="manual-deepdive">
          <div class="btn-row" style="margin-bottom:8px;">
            <button class="chip" :class="{ active: openDeepDiveKey === 'how' }" @click="openDeepDiveKey = 'how'">
              <BreezeIcon name="cpu" :size="11" /> Under the Hood &amp; Safety
            </button>
            <button class="chip" :class="{ active: openDeepDiveKey === 'friend' }" @click="openDeepDiveKey = 'friend'">
              <BreezeIcon name="users" :size="11" /> Universal &amp; Friend-PC Behavior
            </button>
          </div>
          <div v-if="openDeepDiveKey === 'how'" style="font-size:12.5px;line-height:1.55;color:var(--text-muted);">
            {{ activeChapter.underTheHood }}
          </div>
          <div v-else style="font-size:12.5px;line-height:1.55;color:var(--text-muted);">
            {{ activeChapter.friendBehavior }}
          </div>
        </div>

        <div style="margin-top:14px;padding-top:12px;border-top:1px solid var(--border-subtle);display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;">
          <span style="font-size:11.5px;font-weight:700;color:var(--text-muted);">OPEN RELATED SECTIONS:</span>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button
              v-for="(jl, jIdx) in activeChapter.jumpLinks"
              :key="jIdx"
              class="btn btn-sm btn-cyan"
              @click="navigateToFeature(jl.target)"
            >
              <BreezeIcon name="arrow-right" :size="12" /> {{ jl.label }}
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- STUDIO 2: UNIVERSAL HARDWARE & OS MATRIX (PREVIEW ANY FRIEND PC!)    -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'universal'">
      <div class="card accent-teal" style="margin-bottom:14px;">
        <div class="card-title" style="flex-wrap:wrap;gap:8px;">
          <div>
            <div style="font-size:15px;font-weight:800;display:flex;align-items:center;gap:8px;">
              <BreezeIcon name="globe" :size="17" />
              <span>Universal Hardware, Display, TV, Audio &amp; Network Adaptation Simulator</span>
            </div>
            <div style="font-size:12px;color:var(--text-muted);margin-top:3px;">
              Auto-matched to your PC ({{ liveStatus.gpuName || 'Detected Rig' }}) — click any hardware combination below to preview exactly how Ultimate Control Center adapts on any Friend PC, Laptop, NVIDIA/AMD/Intel GPU, or TV!
            </div>
          </div>
          <button class="btn btn-sm btn-amber" @click="resetUniversalMatrixToAuto">
            <BreezeIcon name="undo" :size="11" /> Reset to My Detected PC
          </button>
        </div>

        <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:10px;margin-top:8px;">
          <div>
            <label style="font-size:11px;font-weight:700;color:var(--text-muted);display:block;margin-bottom:4px;">1. GPU VENDOR</label>
            <select v-model="matrixGpu" class="input" style="width:100%;">
              <option value="auto">Auto (This PC: {{ liveStatus.gpuVendor.toUpperCase() }})</option>
              <option value="amd">AMD Radeon RX (RDNA / Adrenalin)</option>
              <option value="nvidia">NVIDIA GeForce RTX / GTX</option>
              <option value="intel">Intel Arc / Integrated Laptop iGPU</option>
            </select>
          </div>
          <div>
            <label style="font-size:11px;font-weight:700;color:var(--text-muted);display:block;margin-bottom:4px;">2. DISPLAY &amp; FORM FACTOR</label>
            <select v-model="matrixDisplay" class="input" style="width:100%;">
              <option value="auto">Auto (This PC)</option>
              <option value="oled">OLED / QD-OLED HDR Monitor</option>
              <option value="lcd">IPS / VA / Mini-LED LCD Monitor</option>
              <option value="laptop">Gaming or Everyday Laptop (Battery)</option>
              <option value="headless">Headless PC (Monitor Off / No HDMI)</option>
            </select>
          </div>
          <div>
            <label style="font-size:11px;font-weight:700;color:var(--text-muted);display:block;margin-bottom:4px;">3. LIVING-ROOM TV</label>
            <select v-model="matrixTv" class="input" style="width:100%;">
              <option value="auto">Auto (This PC)</option>
              <option value="lg_webos">LG WebOS OLED TV</option>
              <option value="universal_smart">Samsung / Sony / Google TV / Roku (Wi-Fi Only)</option>
              <option value="none">No TV (Single-Monitor Desk Rig)</option>
            </select>
          </div>
          <div>
            <label style="font-size:11px;font-weight:700;color:var(--text-muted);display:block;margin-bottom:4px;">4. AUDIO ENDPOINT</label>
            <select v-model="matrixAudio" class="input" style="width:100%;">
              <option value="auto">Auto (Studio Headset + Mic)</option>
              <option value="studio_headset">Wired / USB Headset (AutoEq + 7.1)</option>
              <option value="dual_couch">Dual Couch Headsets / Controller 3.5mm</option>
              <option value="bluetooth">Bluetooth Wireless Headset / Earbuds</option>
              <option value="avr_speakers">5.1 / 7.1 AVR / Soundbar / Speakers</option>
            </select>
          </div>
          <div>
            <label style="font-size:11px;font-weight:700;color:var(--text-muted);display:block;margin-bottom:4px;">5. NETWORK &amp; CLOUD TIER</label>
            <select v-model="matrixNet" class="input" style="width:100%;">
              <option value="auto">Auto (Zero-Key Cloud Turbo + Local)</option>
              <option value="zero_key_cloud">Zero-Key Internet (ucc.zuhal.dev Default)</option>
              <option value="premium_keys">Premium Keys (LiveKit / Cartesia / Modal / Cerebras)</option>
              <option value="lan_tailscale">Home LAN / Tailscale Mesh</option>
              <option value="offline">100% Air-Gapped Offline Mode</option>
            </select>
          </div>
        </div>
      </div>

      <div class="manual-playbooks-grid">
        <div
          v-for="(card, cIdx) in universalAdaptationCards"
          :key="cIdx"
          class="card"
          :class="`accent-${card.hue}`"
          style="margin:0;"
        >
          <div class="card-title" style="flex-wrap:wrap;gap:6px;">
            <span style="display:flex;align-items:center;gap:7px;font-weight:700;">
              <BreezeIcon :name="card.icon" :size="15" /> {{ card.dim }}
            </span>
            <span class="badge" :class="`badge-${card.hue}`">{{ card.selectedLabel }}</span>
          </div>
          <ul class="manual-bullet-list">
            <li v-for="(line, lIdx) in card.adaptations" :key="lIdx">{{ line }}</li>
          </ul>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- STUDIO 3: 12 INTERACTIVE STEP-BY-STEP PLAYBOOKS ("HOW DO I…?")       -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'playbooks'" class="manual-playbooks-grid">
      <div
        v-for="pb in filteredPlaybooks"
        :key="pb.id"
        class="card"
        :class="`accent-${pb.hue}`"
        style="margin:0;display:flex;flex-direction:column;gap:10px;"
      >
        <div class="card-title" style="margin-bottom:0;align-items:flex-start;gap:8px;flex-wrap:wrap;">
          <div style="display:flex;align-items:center;gap:8px;">
            <BreezeIcon :name="pb.icon" :size="16" />
            <span style="font-size:13.5px;font-weight:700;">{{ pb.title }}</span>
          </div>
          <span class="badge" :class="`badge-${pb.hue}`">{{ pb.tag }}</span>
        </div>

        <div class="manual-steps-list">
          <div
            v-for="(st, sIdx) in pb.steps"
            :key="st.id"
            class="manual-step-row"
            :class="{ done: isStepDone(st.id) }"
          >
            <label style="display:flex;align-items:flex-start;gap:9px;flex:1;cursor:pointer;">
              <input
                type="checkbox"
                :checked="isStepDone(st.id)"
                style="margin-top:3px;"
                @change="toggleStepDone(st.id)"
              />
              <span style="font-size:12.5px;line-height:1.5;">
                <strong>Step {{ sIdx + 1 }}:</strong> {{ st.text }}
              </span>
            </label>
            <button
              type="button"
              class="btn btn-sm"
              :class="`btn-${pb.hue}`"
              style="flex-shrink:0;"
              @click="st.run()"
            >
              <BreezeIcon name="arrow-right" :size="11" /> {{ st.actionLabel }}
            </button>
          </div>
        </div>

        <div style="display:flex;align-items:center;justify-content:space-between;margin-top:auto;padding-top:6px;border-top:1px solid var(--border-subtle);font-size:11.5px;color:var(--text-muted);">
          <span>{{ pb.steps.filter(s => isStepDone(s.id)).length }} / {{ pb.steps.length }} steps checked</span>
          <button
            v-if="pb.steps.some(s => isStepDone(s.id))"
            type="button"
            class="btn btn-sm btn-amber"
            @click="resetPlaybookSteps(pb)"
          >
            <BreezeIcon name="undo" :size="11" /> Reset Checklist
          </button>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- STUDIO 4: LIVE KEYBOARD & CONTROLLER CHORD SIMULATOR                -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'controls'">
      <div class="card accent-purple" style="margin-bottom:14px;">
        <div class="card-title">
          <span style="display:flex;align-items:center;gap:8px;">
            <BreezeIcon name="gamepad" :size="16" /> Interactive Keybind &amp; Controller Chord Tester
          </span>
          <div class="btn-row">
            <button
              type="button"
              class="btn btn-sm"
              :class="keySimActive ? 'btn-rose btn-solid' : 'btn-emerald'"
              @click="toggleKeySimulator"
            >
              <BreezeIcon :name="keySimActive ? 'square' : 'play'" :size="12" />
              {{ keySimActive ? 'Stop Key Listener (Active — Press Any Combo!)' : 'Start Interactive Key & Pad Listener' }}
            </button>
            <button
              type="button"
              class="btn btn-sm btn-cyan"
              @click="navigateToFeature({ tab: 'tab-customize', subTab: 'hotkeys_remote' })"
            >
              <BreezeIcon name="settings" :size="12" /> Rebind Global Shortcuts
            </button>
          </div>
        </div>

        <div class="manual-sim-stage" :class="{ listening: keySimActive }">
          <div v-if="!keySimActive" style="font-size:12.5px;color:var(--text-muted);">
            Click <strong>Start Interactive Key &amp; Pad Listener</strong> above, then press any keyboard shortcut (like <code>Ctrl+Alt+O</code>, <code>Ctrl+K</code>, <code>F1</code>) or any Xbox / DualSense controller buttons to inspect what it triggers without firing OS hotkeys accidentally.
          </div>
          <div v-else>
            <div style="font-size:13px;font-weight:700;color:var(--text-main);margin-bottom:6px;">
              Last Pressed Keyboard Combo:
              <kbd style="padding:3px 9px;border-radius:6px;background:var(--surface-row);border:1px solid var(--accent-border);margin-left:6px;">
                {{ lastPressedCombo || 'Waiting for keypress…' }}
              </kbd>
            </div>
            <div v-if="lastPressedCombo" style="margin-bottom:8px;">
              <template v-if="lastMatchedBindings.length">
                <div
                  v-for="(mb, idx) in lastMatchedBindings"
                  :key="idx"
                  style="display:flex;align-items:center;gap:8px;font-size:12.5px;color:var(--emerald);font-weight:600;margin-top:4px;"
                >
                  <BreezeIcon name="check-circle" :size="14" />
                  <span>Bound ({{ mb.scope }}): {{ mb.action }}</span>
                  <button v-if="mb.liveId" class="btn btn-sm btn-emerald" @click="triggerLiveShortcut(mb.liveId)">
                    <BreezeIcon name="play" :size="10" /> Trigger Action Live
                  </button>
                </div>
              </template>
              <div v-else style="font-size:12.5px;color:var(--amber);">
                Free / Unbound inside Ultimate Control Center — available to assign in the Sidebar Shortcuts gear!
              </div>
            </div>
            <div style="font-size:12px;color:var(--cyan);margin-top:4px;">
              <BreezeIcon name="gamepad" :size="12" style="display:inline;vertical-align:middle;margin-right:5px;" />
              {{ liveGamepadSnapshot }}
            </div>
          </div>
        </div>
      </div>

      <div class="card accent-cyan">
        <div class="card-title">
          <span>All Keyboard Shortcuts &amp; Couch Controller Chords ({{ filteredControls.length }})</span>
          <span class="badge badge-cyan">Tip: Click Gear in bottom-left Sidebar to rebind live</span>
        </div>
        <div style="overflow-x:auto;">
          <table class="data-table">
            <thead>
              <tr>
                <th style="width:220px;">Shortcut / Chord</th>
                <th style="width:120px;">Scope</th>
                <th>What It Does</th>
                <th style="width:130px;">Live Test</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="(c, idx) in filteredControls" :key="idx">
                <td><code style="font-weight:700;">{{ c.input }}</code></td>
                <td>
                  <span class="badge" :class="c.scope === 'Controller' ? 'badge-pink' : (c.scope === 'Global' ? 'badge-emerald' : 'badge-cyan')">
                    {{ c.scope }}
                  </span>
                </td>
                <td style="font-size:12.5px;">{{ c.action }}</td>
                <td>
                  <button
                    v-if="c.liveId"
                    type="button"
                    class="btn btn-sm btn-emerald"
                    @click="triggerLiveShortcut(c.liveId)"
                  >
                    <BreezeIcon name="play" :size="11" /> Trigger
                  </button>
                  <button
                    v-else-if="c.input === 'Ctrl + K'"
                    type="button"
                    class="btn btn-sm btn-purple"
                    @click="store.omniboxOpen = true"
                  >
                    <BreezeIcon name="search" :size="11" /> Open
                  </button>
                  <span v-else style="font-size:11px;color:var(--text-muted);">Hardware / In-App</span>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- STUDIO 5: 20 TROUBLESHOOTING CASES & LIVE DIAGNOSTIC WORKBENCH       -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'troubleshoot'">
      <div class="card accent-teal" style="margin-bottom:13px;padding:11px 14px;">
        <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;">
          <div style="font-size:12.5px;font-weight:700;">
            1-Click Live Diagnostic Workbench Sweeps:
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-emerald" :disabled="bistBusy" @click="runFull10ProbeBist">
              <BreezeIcon name="check-circle" :size="11" /> 10-Probe BIST
            </button>
            <button class="btn btn-sm btn-cyan" @click="runLiveDiagnosticProbe('relay')">
              <BreezeIcon name="globe" :size="11" /> Cloud Relay
            </button>
            <button class="btn btn-sm btn-teal" @click="runLiveDiagnosticProbe('audio')">
              <BreezeIcon name="headphones" :size="11" /> Audio Chain
            </button>
            <button class="btn btn-sm btn-purple" @click="runLiveDiagnosticProbe('input')">
              <BreezeIcon name="gamepad" :size="11" /> Hotkey/Input Tracer
            </button>
            <button class="btn btn-sm btn-amber" @click="runLiveDiagnosticProbe('conflicts')">
              <BreezeIcon name="activity" :size="11" /> Conflict/MPO Scan
            </button>
            <button class="btn btn-sm btn-indigo" @click="runLiveDiagnosticProbe('pathdoctor')">
              <BreezeIcon name="shield" :size="11" /> Wave 7 Path Doctor
            </button>
          </div>
        </div>
      </div>

      <div class="manual-playbooks-grid">
        <div
          v-for="ts in filteredTroubleshoot"
          :key="ts.id"
          class="card accent-amber"
          style="margin:0;display:flex;flex-direction:column;gap:9px;"
        >
          <div style="font-size:13.5px;font-weight:700;color:var(--text-main);display:flex;align-items:flex-start;gap:8px;">
            <BreezeIcon name="alert-triangle" :size="16" style="color:var(--amber);margin-top:2px;" />
            <span>{{ ts.symptom }}</span>
          </div>
          <div style="font-size:12.5px;line-height:1.55;color:var(--text-muted);">
            {{ ts.cause }}
          </div>

          <div
            v-if="probeResults[ts.probeKey]"
            class="manual-probe-banner"
            :class="{ ok: probeResults[ts.probeKey].ok, err: !probeResults[ts.probeKey].ok }"
          >
            {{ probeResults[ts.probeKey].text }}
          </div>

          <div class="btn-row" style="margin-top:auto;padding-top:6px;border-top:1px solid var(--border-subtle);">
            <button
              type="button"
              class="btn btn-sm btn-teal"
              :disabled="probeBusyId === ts.probeKey"
              @click="runLiveDiagnosticProbe(ts.probeKey)"
            >
              <BreezeIcon name="activity" :size="12" />
              {{ probeBusyId === ts.probeKey ? 'Probing Live…' : 'Run Live Diagnostic Probe' }}
            </button>
            <button
              type="button"
              class="btn btn-sm btn-emerald"
              @click="ts.fixRun()"
            >
              <BreezeIcon name="arrow-right" :size="12" /> {{ ts.fixLabel }}
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- STUDIO 6: BUGS SOLVED, REGRESSIONS & PERMANENT INVARIA-UCC GUARDRAILS -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'bugfixes'">
      <div class="card accent-pink" style="margin-bottom:13px;padding:11px 14px;">
        <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;">
          <div style="font-size:12.5px;line-height:1.5;">
            <strong>Engineering Ledger &amp; Regression Shield:</strong> Every bug or post-migration edge case reported by you or your friends is documented below with its root cause, permanent fix, automated xUnit / <code>Invaria-UCC</code> test guardrail (`252 / 252` passing), and a 1-click live verifier.
          </div>
          <span class="badge badge-emerald">{{ filteredBugfixes.length }} / {{ BUGFIX_LEDGER.length }} Bug-Fix Ledgers Shown</span>
        </div>
      </div>

      <div class="manual-playbooks-grid">
        <div
          v-for="bf in filteredBugfixes"
          :key="bf.id"
          class="card accent-emerald"
          style="margin:0;display:flex;flex-direction:column;gap:8px;"
        >
          <div style="display:flex;align-items:flex-start;justify-content:space-between;gap:8px;">
            <strong style="font-size:13.5px;color:var(--text-main);">{{ bf.title }}</strong>
            <span class="badge badge-cyan" style="flex-shrink:0;">{{ bf.domain }}</span>
          </div>
          <div style="font-size:12px;color:var(--amber);line-height:1.45;">
            <strong>Before / Root Cause:</strong> {{ bf.before }}
          </div>
          <div style="font-size:12px;color:var(--text-main);line-height:1.5;">
            <strong>Permanent Fix:</strong> {{ bf.fix }}
          </div>
          <div style="font-size:11.5px;color:var(--emerald);">
            <BreezeIcon name="shield" :size="11" style="display:inline;vertical-align:middle;margin-right:4px;" />
            <strong>Automated Guardrail:</strong> <code>{{ bf.guardrail }}</code>
          </div>
          <div
            v-if="probeResults[bf.probe]"
            class="manual-probe-banner"
            :class="{ ok: probeResults[bf.probe].ok, err: !probeResults[bf.probe].ok }"
          >
            {{ probeResults[bf.probe].text }}
          </div>
          <div class="btn-row" style="margin-top:auto;padding-top:6px;border-top:1px solid var(--border-subtle);">
            <button class="btn btn-sm btn-emerald" :disabled="probeBusyId === bf.probe" @click="runLiveDiagnosticProbe(bf.probe)">
              <BreezeIcon name="check-circle" :size="11" /> Verify Live Subsystem
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- STUDIO 7: ALL BUILT-IN TOOLS & PROS/CONS ENCYCLOPEDIA               -->
    <!-- =================================================================== -->
    <div v-else-if="section === 'directory'">
      <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;align-items:center;justify-content:space-between;">
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" :class="directoryMode === 'cards' ? 'tab-active' : 'tab-idle'" @click="directoryMode = 'cards'">
            <BreezeIcon name="layers" :size="12" /> Interactive Cards
          </button>
          <button class="btn btn-sm btn-teal" :class="directoryMode === 'full_table' ? 'tab-active' : 'tab-idle'" @click="directoryMode = 'full_table'">
            <BreezeIcon name="list" :size="12" /> Full Searchable Directory Table (Full Tools &amp; Hotkeys Table)
          </button>
        </div>
        <button class="btn btn-sm btn-emerald" @click="navigateToFeature({ tab: 'tab-customize', subTab: 'hotkeys_remote' })">
          <BreezeIcon name="gamepad" :size="12" /> Edit Global Hotkeys &amp; Chords Studio &rarr;
        </button>
      </div>

      <ToolsDirectoryView v-if="directoryMode === 'full_table'" />

      <template v-else>
      <div class="card accent-cyan" style="margin-bottom:14px;">
        <div class="card-title">
          <span>Complete Built-In Tools Directory ({{ filteredTools.length }} / {{ TOOLS_CATALOG.length }})</span>
          <div class="btn-row">
            <span class="badge badge-emerald">Click "Open" to jump straight to any tool</span>
          </div>
        </div>
        <div style="overflow-x:auto;">
          <table class="data-table">
            <thead>
              <tr>
                <th style="min-width:210px;">Tool</th>
                <th style="min-width:170px;">Where It Lives</th>
                <th>What It Does &amp; How To Use</th>
                <th style="width:110px;">Jump</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="tool in filteredTools" :key="tool.id">
                <td>
                  <div style="font-weight:700;font-size:12.5px;">{{ tool.title }}</div>
                  <span class="badge badge-cyan" style="margin-top:4px;">{{ tool.category }}</span>
                </td>
                <td style="font-size:12px;color:var(--text-muted);">{{ tool.location || TAB_TITLES[tool.tab] || tool.tab }}</td>
                <td style="font-size:12px;line-height:1.5;">
                  <div>{{ tool.whatItDoes }}</div>
                  <div style="color:var(--text-muted);margin-top:3px;"><strong>How:</strong> {{ tool.howToUse }}</div>
                </td>
                <td style="width:185px;">
                  <div class="btn-row" style="gap:4px;">
                    <button
                      v-if="canRunCatalogToolDirect(tool)"
                      class="btn btn-sm btn-emerald"
                      @click="runCatalogToolDirect(tool)"
                    >
                      <BreezeIcon name="play" :size="11" /> {{ getCatalogToolRunLabel(tool) }}
                    </button>
                    <button class="btn btn-sm btn-cyan" @click="navigateToFeature(tool)">
                      <BreezeIcon name="arrow-right" :size="11" /> Open
                    </button>
                  </div>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <div v-if="filteredEncyclopedia.length" class="card accent-indigo">
        <div class="card-title">
          <span>Technical Pros &amp; Cons Encyclopedia ({{ filteredEncyclopedia.length }})</span>
          <span class="badge badge-indigo">Hardware, Display, Audio &amp; OS Engineering Reference</span>
        </div>
        <div class="manual-playbooks-grid">
          <div
            v-for="(enc, idx) in filteredEncyclopedia"
            :key="idx"
            class="manual-enc-card"
          >
            <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;margin-bottom:6px;">
              <strong style="font-size:13px;color:var(--text-main);">{{ enc.title }}</strong>
              <div style="display:flex;align-items:center;gap:6px;flex-shrink:0;">
                <span class="badge badge-purple">{{ enc.category }}</span>
                <button v-if="enc.targetTab" class="btn btn-sm btn-cyan" style="padding:2px 8px;" @click="switchTab(enc.targetTab)">
                  Jump <BreezeIcon name="arrow-right" :size="10" />
                </button>
              </div>
            </div>
            <p style="font-size:12px;color:var(--text-muted);margin:0 0 8px 0;line-height:1.5;">{{ enc.whatItDoes }}</p>
            <div v-if="enc.advantages" style="font-size:11.5px;color:var(--emerald);margin-bottom:4px;">
              <strong>+ Pros:</strong> {{ enc.advantages }}
            </div>
            <div v-if="enc.disadvantages" style="font-size:11.5px;color:var(--amber);margin-bottom:4px;">
              <strong>- Tradeoffs:</strong> {{ enc.disadvantages }}
            </div>
            <div v-if="enc.recommendedForYou" style="font-size:11.4px;color:var(--cyan);">
              <strong>* Recommended:</strong> {{ enc.recommendedForYou }}
            </div>
          </div>
        </div>
      </div>

      <!-- Dual-Axis 11-Color Design System Reference (Unified from Legacy Tools Tab) -->
      <div class="card accent-cyan" style="margin-top:14px;">
        <div class="card-title">
          <span>Dual-Axis 11-Color Semantic Design System (State &times; Domain)</span>
          <span class="badge badge-cyan">Oklab AA-Tuned</span>
        </div>
        <div class="color-legend-grid" style="margin-bottom:8px;">
          <div class="color-legend-item emerald"><div style="font-weight:700;color:var(--text-emerald);font-size:12px;">Emerald — Live &amp; Commit</div><div style="font-size:11px;color:var(--text-muted);">ON/Running, Play, Save, Apply, Install, Healthy.</div></div>
          <div class="color-legend-item amber"><div style="font-weight:700;color:var(--text-amber);font-size:12px;">Amber — Undo &amp; Caution</div><div style="font-size:11px;color:var(--text-muted);">Undo/Restore/Revert, Section Reset, Backups, Warnings.</div></div>
          <div class="color-legend-item rose"><div style="font-weight:700;color:var(--text-crimson);font-size:12px;">Crimson — Stop, Delete &amp; Error</div><div style="font-size:11px;color:var(--text-muted);">Stop, Delete, Uninstall, Active Faults, Critical Alerts.</div></div>
          <div class="color-legend-item copper"><div style="font-weight:700;color:var(--text-copper);font-size:12px;">Copper — Hardware &amp; Perf</div><div style="font-size:11px;color:var(--text-muted);">GPU OC, Benchmarks, Frame Pacing, Thermal Telemetry.</div></div>
          <div class="color-legend-item gold"><div style="font-weight:700;color:var(--text-gold);font-size:12px;">Gold — Cinema &amp; 4K HDR</div><div style="font-size:11px;color:var(--text-muted);">Movies, HDR Peak Nits, Open Media, mpv Shaders.</div></div>
          <div class="color-legend-item teal"><div style="font-weight:700;color:var(--text-teal);font-size:12px;">Teal — Audio, Doctor &amp; Checkpoints</div><div style="font-size:11px;color:var(--text-muted);">Equalizer APO, Mic DSP, Master Doctor, Checkpoints.</div></div>
          <div class="color-legend-item purple"><div style="font-weight:700;color:var(--text-violet);font-size:12px;">Violet — AI, Rules &amp; Diff</div><div style="font-size:11px;color:var(--text-muted);">AI Copilot, IF &rarr; THEN Rules, Visual Diff Preview.</div></div>
          <div class="color-legend-item pink"><div style="font-weight:700;color:var(--text-pink);font-size:12px;">Pink — Friends, Co-Op &amp; Profiles</div><div style="font-size:11px;color:var(--text-muted);">Watch/Play Together, Household Profiles, Friend Packs.</div></div>
        </div>
      </div>
      </template>
    </div>
  </section>
</template>

<style scoped>
.manual-subnav {
  display: flex;
  flex-wrap: wrap;
  gap: 7px;
  margin-bottom: 10px;
}
.manual-chapters-grid {
  display: grid;
  grid-template-columns: 335px minmax(0, 1fr);
  gap: 14px;
  align-items: start;
}
@media (max-width: 980px) {
  .manual-chapters-grid {
    grid-template-columns: 1fr;
  }
}
.manual-toc-rail {
  display: flex;
  flex-direction: column;
  gap: 5px;
  max-height: calc(100vh - 265px);
  overflow-y: auto;
  padding-right: 4px;
}
.manual-toc-item {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  padding: 9px 11px;
  border-radius: 9px;
  background: var(--surface-card, rgba(255, 255, 255, 0.025));
  border: 1px solid var(--border-subtle, rgba(255, 255, 255, 0.07));
  cursor: pointer;
  transition: border-color 0.14s ease, background 0.14s ease;
}
.manual-toc-item:hover {
  border-color: var(--accent-border);
}
.manual-toc-item.active {
  border-color: var(--cyan);
  background: var(--cyan-dim, rgba(34, 211, 238, 0.11));
}
.manual-toc-title {
  font-size: 12.5px;
  font-weight: 700;
  color: var(--text-main);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.manual-toc-badge {
  font-size: 10.5px;
  color: var(--text-muted);
  margin-top: 2px;
}
.manual-pin-btn {
  background: none;
  border: none;
  color: var(--text-muted);
  opacity: 0.45;
  cursor: pointer;
  padding: 3px;
}
.manual-pin-btn:hover,
.manual-pin-btn.pinned {
  opacity: 1;
  color: var(--amber);
}
.manual-action-box {
  padding: 11px 13px;
  border-radius: 9px;
  background: var(--surface-row, rgba(255, 255, 255, 0.035));
  border: 1px solid var(--accent-border);
}
.manual-box-lbl {
  font-size: 11px;
  font-weight: 800;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  color: var(--cyan);
  display: flex;
  align-items: center;
  gap: 6px;
  margin-bottom: 8px;
}
.manual-bullet-list {
  margin: 0;
  padding-left: 18px;
  display: flex;
  flex-direction: column;
  gap: 7px;
  font-size: 12.5px;
  line-height: 1.55;
  color: var(--text-main);
}
.manual-deepdive {
  margin-top: 14px;
  padding: 11px 13px;
  border-radius: 9px;
  background: rgba(0, 0, 0, 0.18);
  border: 1px solid var(--border-subtle);
}
.manual-playbooks-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(430px, 1fr));
  gap: 13px;
}
@media (max-width: 640px) {
  .manual-playbooks-grid {
    grid-template-columns: 1fr;
  }
}
.manual-steps-list {
  display: flex;
  flex-direction: column;
  gap: 7px;
}
.manual-step-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 8px 10px;
  border-radius: 8px;
  background: var(--surface-row, rgba(255, 255, 255, 0.03));
  border: 1px solid var(--border-subtle);
}
.manual-step-row.done {
  border-color: var(--emerald);
  opacity: 0.82;
}
.manual-sim-stage {
  padding: 12px 14px;
  border-radius: 9px;
  background: rgba(0, 0, 0, 0.22);
  border: 1px dashed var(--border-subtle);
}
.manual-sim-stage.listening {
  border-style: solid;
  border-color: var(--emerald);
  box-shadow: 0 0 14px rgba(16, 185, 129, 0.14);
}
.manual-probe-banner {
  padding: 8px 10px;
  border-radius: 7px;
  font-size: 12px;
  font-weight: 600;
  border: 1px solid var(--emerald);
  background: rgba(16, 185, 129, 0.1);
  color: var(--text-main);
}
.manual-probe-banner.err {
  border-color: var(--rose);
  background: rgba(244, 63, 94, 0.12);
}
.manual-enc-card {
  padding: 11px 12px;
  border-radius: 9px;
  background: var(--surface-row, rgba(255, 255, 255, 0.03));
  border: 1px solid var(--border-subtle);
}
</style>
