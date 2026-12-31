// Complete registry of every tool, setting, automation, hotkey, and controller chord in Ultimate Control Center.
// Powers both the "All Tools & Guide" tab and instant filtering + 1-click direct execution inside Ctrl+K Search & Manual.
import { store, api, notify, sysToggle, loadDashboard, openSteamParityModal, openDlcModal, openUpdatesModal } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';

const DIRECT_CATALOG_RUNNERS = {
  'adrenalin-overlay': {
    label: 'Toggle OSD',
    run: async () => {
      const r = await api('/api/overlay/toggle', {});
      if (r?.ok) {
        window.dispatchEvent(new CustomEvent('ucc-overlay-changed', { detail: r }));
        notify(`Performance Overlay ${r.config?.enabled ? `ON (${r.config?.mode || 'Full'})` : 'OFF'} — Ctrl+Alt+O`);
      } else notify(r?.message || 'Overlay toggle failed.', true);
    }
  },
  'universal-cleanup': { label: 'Scan Now', mcp: 'scan_cleanup', modalTitle: 'Universal Data Cleanup Scan' },
  'auto-diagnostics': { label: 'Run Check', mcp: 'diagnose_crashes_and_app_health', modalTitle: '6-Pillar Auto-Diagnostics & Crash Doctor' },
  'crash-root-cause-doctor': { label: 'Run BIST', mcp: 'run_live_bist_self_test', modalTitle: '10-Probe Live Hardware & App BIST' },
  'companion-setup': { label: 'Check PC', mcp: 'check_pc_readiness', modalTitle: 'PC & Companion Binary Readiness Report' },
  'drm-free-game-updater': { label: 'Scan Updates', mcp: 'check_game_updates', args: { scope: 'drmfree-and-gog' }, modalTitle: 'Upstream Game Updates Scan' },
  'steam-workshop-verifier': { label: 'Verify All', mcp: 'inspect_game_preflight', modalTitle: 'Full-Library Game Preflight & Integrity Scan' },
  'rollback-vault': { label: 'Inspect Ledger', mcp: 'get_flight_recorder_and_undo_ledger', modalTitle: 'Flight Recorder & Undo Change Ledger' },
  'perf-drivers-oc': { label: 'Health Check', mcp: 'get_system_health', modalTitle: 'Live GPU, VRAM, Driver & Shader Health' },
  'downloads-tracker': { label: 'Check Queue', mcp: 'get_downloads_status', modalTitle: 'Unified Downloads & Queue Status' },
  'quick-entertainment-continue': { label: 'Show Picks', mcp: 'get_taste_and_continue', modalTitle: 'Quick Continue & Ranked Picks' },
  'dynamic-smart-collections': { label: 'List Rules', mcp: 'list_scenes_and_collections', modalTitle: 'Active Scenes & Smart Collections' },
  'all-devices-history': { label: 'Scan Devices', mcp: 'get_shortcuts_and_devices', modalTitle: 'Connected Devices & Active Shortcuts' },
  'best-settings': { label: 'Optimize All', mcp: 'run_universal_auto_optimizer', args: { scope: 'games' }, confirm: 'Run Universal Installed Games Auto-Optimizer across closed games (with automatic Undo backups)?', modalTitle: 'Universal Installed Games Auto-Optimizer' },
  'gpu-profiles': { label: 'Apply Tuned OC', mcp: 'set_gpu_profile', args: { mode: 'Tuned' } },
  'audio-matrix': { label: 'Solo Headset', mcp: 'set_audio_mode', args: { mode: 'SoloHeadphone1' } },
  'display-switch': { label: 'Switch Display', run: async () => { await sysToggle('switchDisplay', { mode: 'Toggle' }); } },
  'tv-big-picture': { label: 'Launch TV Mode', run: async () => { store.tvMode = !store.tvMode; } },
  'themes': { label: 'Switch Theme', run: async () => { store.layoutPopoverOpen = true; } },
  'dual-mode-layout-wizard': { label: 'Run Wizard', run: async () => { store.firstRunWizardOpen = true; } },
  'gpu-game-recording': { label: 'Open Recorder', run: async () => { openSteamParityModal('recording'); } },
  'pinned-ingame-notes-timer': { label: 'Open Notes', run: async () => { openSteamParityModal('notes'); } },
  'free-dlc-anticheat': { label: 'Claim Free DLC', run: async () => { openDlcModal('free-dlcs'); } },
  'vrr-caps': {
    label: 'Sync VRR Cap',
    run: async () => {
      const r = await api('/api/system-control/rtss-vrr/sync', {});
      notify(r?.message || 'Synced RTSS Display-Aware VRR caps!', !r?.ok);
      loadDashboard(true);
    }
  }
};

export function canRunCatalogToolDirect(tool) {
  return !!(tool && DIRECT_CATALOG_RUNNERS[tool.id]);
}

export function getCatalogToolRunLabel(tool) {
  return (tool && DIRECT_CATALOG_RUNNERS[tool.id]?.label) || 'Run';
}

export async function runCatalogToolDirect(tool) {
  const spec = tool && DIRECT_CATALOG_RUNNERS[tool.id];
  if (!spec) return;
  if (spec.confirm) {
    const ok = await askConfirm(spec.confirm, tool.title || 'Execute Tool');
    if (!ok) return;
  }
  if (typeof spec.run === 'function') {
    await spec.run();
    return;
  }
  if (spec.mcp) {
    notify(`Running ${tool.title}...`);
    const r = await api('/api/assistant/tools/execute', { tool: spec.mcp, args: spec.args || {} });
    const msg = String(r?.message || (r?.ok ? 'Completed.' : 'Failed.'));
    notify(msg.split('\n')[0], !r?.ok);
    if (spec.modalTitle && msg.length > 0) {
      store.infoModal = { open: true, title: spec.modalTitle, message: msg, isPre: true };
    }
    if (r?.ok) loadDashboard(false);
  }
}

export const TOOL_CATEGORIES = [
  'All',
  'Home & Discovery',
  'Gaming & Graphics',
  'Displays & HDR',
  'Audio & Voice',
  'Media & Library',
  'Co-Op & Couch',
  'System & Safety'
];

export const HOTKEYS_AND_CHORDS = [
  { input: 'F1', scope: 'In-App', action: 'Open Interactive Manual, Step-by-Step Playbooks & Live Diagnostic Probes from anywhere' },
  { input: 'Ctrl + K', scope: 'In-App', action: 'Open universal search for all tools, games, films, music, and guides' },
  { input: 'Ctrl + Alt + O', scope: 'Global', action: 'Toggle Adrenalin+ Everywhere Performance Overlay (FPS, 1% Low, GPU/VRAM, Temps & Stealers)' },
  { input: 'Ctrl + Alt + Shift + O', scope: 'Global', action: 'Cycle Performance Overlay layout mode (Full -> Compact -> Minimal)' },
  { input: 'Ctrl + Alt + R', scope: 'Global', action: 'Start or Stop 60 FPS GPU Game Recording from any game or desktop' },
  { input: 'Ctrl + Alt + B', scope: 'Global', action: 'Drop an instant Timeline Bookmark on the active Game Recording' },
  { input: 'Ctrl + Alt + N', scope: 'Global', action: 'Show or Hide Pinned Click-Through In-Game Notes & Countdown Timer' },
  { input: 'Ctrl + Alt + Shift + N', scope: 'Global', action: 'Toggle Pinned In-Game Notes between Click-Through Locked and Drag/Edit Mode' },
  { input: 'Ctrl + Shift + Space', scope: 'Global', action: 'Show or hide Ultimate Control Center window from anywhere' },
  { input: 'Ctrl + Alt + T', scope: 'Global', action: 'Toggle between Desk Display and TV Display (syncs audio + HDR nits + RTSS)' },
  { input: 'Ctrl + Alt + 1 / 2 / 3 / 4', scope: 'Global', action: 'Audio Matrix: Solo Headset / Dual Headphones / Speakers / All Outputs' },
  { input: 'Guide / PS Button (hold 2s)', scope: 'Controller', action: 'Switch Desk Display <-> TV Display (rumbles at 2s; release to trigger)' },
  { input: 'Back + RB (hold 0.35s)', scope: 'Controller', action: 'Save last 90 seconds of 10-bit HDR Instant Replay (Ctrl+Shift+S)' },
  { input: 'Back + L3 (hold 0.4s)', scope: 'Controller', action: 'Toggle Couch Mouse Mode (Right Stick cursor, A click, X right-click, D-Pad scroll)' },
  { input: 'Back + R3', scope: 'Controller', action: 'Toggle Couch Microphone Push-to-Mute (customizable in Master Services Matrix)' },
  { input: 'Back + Start + LB + RB (1.5s)', scope: 'Controller', action: 'Send polite Alt+F4 to close a stuck game or launcher from the couch' }
];

export const TOOLS_CATALOG = [
  // AI, CLEANUP, CUSTOMIZATION & OVERLAY FLAGSHIPS
  {
    id: 'interactive-manual',
    category: 'Home & Discovery',
    title: 'Interactive Manual, Step-by-Step Playbooks & Live Key/Diagnostic Studio (F1)',
    tab: 'tab-manual',
    location: 'Interactive Manual (Sidebar or press F1)',
    whatItDoes: 'Dedicated 7-studio interactive manual with 22 live-connected chapters, Universal Hardware/OS/TV/Audio Adaptation Simulator, 12 checkable How-Do-I playbooks, live keyboard/gamepad chord tester, 20 diagnostic probes + 10-Probe BIST, and 16 Bug-Fix & Guardrail ledgers.',
    howToUse: 'Click Interactive Manual in the left Sidebar (or Top Bar) or press F1 from any page.',
    keywords: 'manual guide help documentation tutorial playbook walkthrough how to troubleshoot simulator f1'
  },
  {
    id: 'ai-copilot',
    category: 'System & Safety',
    title: 'AI Copilot & Multi-Backend LLM Hub (40+ Tools, CUDA/Vulkan/CPU & Safe Gate)',
    tab: 'tab-assistant',
    location: 'AI Assistant (Sidebar)',
    whatItDoes: 'Local llama.cpp (CUDA 12 / Vulkan / CPU) or External OpenAI/Ollama concierge grounded on your games, movies, TV, music, duplicates, and hardware telemetry — with live SSE streaming, 1-click UI jump pills, and strict Accept & Run confirmation.',
    howToUse: 'Open AI Assistant, pick your Models Folder, 1-click install CUDA/Vulkan engine or GGUF model, and ask anything.',
    keywords: 'ai copilot assistant chatbot llm local llama cuda vulkan ollama qwen gemma huggingface gguf recommend launch mcp safe gate'
  },
  {
    id: 'customization-studio',
    category: 'System & Safety',
    title: 'Customization, Links, Custom Tweaks & IF -> THEN Automation Studio',
    tab: 'tab-system',
    subTab: 'customize',
    location: 'System, Setup & Help > Customize, Links, Tweaks & Rules',
    whatItDoes: 'Rename & remap buttons/scenes, add/remove Movie & TV indexers, trackers, dossier links & companion apps, create custom OS/Registry optimizations with 1-click Undo, toggle every background service ON/OFF, build IF -> THEN automations, and export a verified Clean Friend Portable .ZIP.',
    howToUse: 'Open System, Setup & Help -> Customize, Links, Tweaks & Rules.',
    keywords: 'customize buttons rename links indexers torznab prowlarr tweaks custom optimizations automation rules if then background services friend pack portable zip'
  },
  {
    id: 'hf-custom-models',
    category: 'System & Safety',
    title: 'Custom Hugging Face GGUF Model Importer & Resumable Downloader',
    tab: 'tab-assistant',
    location: 'AI Assistant > 1-Click Local Models > + Custom Hugging Face Model',
    whatItDoes: 'Fetches .gguf quantizations and exact VRAM fit directly from any Hugging Face repo (owner/repo) or file URL and downloads them with pause/resume.',
    howToUse: 'Click + Custom Hugging Face Model in AI Assistant, paste owner/repo or a .gguf URL, click Fetch GGUF Files, then Add & Download.',
    keywords: 'huggingface custom model gguf download import vram unsloth bartowski'
  },
  {
    id: 'universal-cleanup',
    category: 'System & Safety',
    title: 'Data Cleanup — Duplicates, Unused Space & System Temp Hub',
    tab: 'tab-cleanup',
    location: 'Data Cleanup (Sidebar under System)',
    whatItDoes: 'Finds duplicate Movies, TV episodes, Music/OSTs (FLAC vs MP3), installed-twice Games, Downloads leftovers, partial AI models, 3-Gate dormant games, and Windows %TEMP% / Recycle Bins in one unified hub.',
    howToUse: 'Open Data Cleanup in the sidebar (or jump from Ctrl+K), filter by domain, keep the green best-quality copy, and send extras to Recycle Bin.',
    keywords: 'duplicates duplicate cleanup clean up free space wasted unused disk recycle bin temp films music games ost'
  },
  {
    id: 'adrenalin-overlay',
    category: 'Gaming & Graphics',
    title: 'Adrenalin+ Everywhere Performance Overlay & Stealer Detector (Ctrl+Alt+O)',
    tab: 'tab-perf',
    location: 'Performance & Drivers > In-Game Overlay & Per-Game Performance Analyzer (or Top Bar OSD)',
    whatItDoes: 'Click-through OLED HUD working on Desktop and in every game with direct AMD ADL2 GPU clocks/temps/power, PDH dedicated VRAM, RTSS 1%/0.1% Lows, and live VRAM/RAM background stealers — zero HWiNFO64 needed.',
    howToUse: 'Press Ctrl+Alt+O anywhere (Ctrl+Alt+Shift+O cycles Full / Compact / Minimal), or click OSD in the top bar.',
    keywords: 'overlay osd fps 1% low frametime adrenalin vram gpu temp hotspot power stealer ctrl alt o rtss'
  },
  {
    id: 'auto-diagnostics',
    category: 'Gaming & Graphics',
    title: 'Per-Game Auto-Diagnostics, PCGamingWiki & Before/After Fix Verifier',
    tab: 'tab-perf',
    location: 'Performance & Drivers > In-Game Overlay > Run Auto-Diagnostics',
    whatItDoes: 'Identifies thermal/CPU/GPU bottlenecks, VRAM stealers, OS power-plan drift, and PCGamingWiki INI tweaks with 1-click Undoable fixes and automatic next-session verification.',
    howToUse: 'Click Run Auto-Diagnostics (or Auto-Diagnose & Fix on any recorded game row) inside Performance & Drivers.',
    keywords: 'diagnose diagnostics stutter dips fix pcgamingwiki ini undo before after verify'
  },

  // GAMING & GRAPHICS
  {
    id: 'best-settings',
    category: 'Gaming & Graphics',
    title: 'Unified Best Settings Pipeline (Optimal / Quality / Balanced / High-FPS 200+)',
    tab: 'tab-games',
    location: 'Games > Library & Discover > Click any Game > Game Studio Modal',
    whatItDoes: 'Applies graphics preset, UE engine CVars, zero-blur pack, raw mouse, Exclusive Fullscreen/VSync OFF, skip intros, and active-monitor HDR peak nits in one atomic pass with one Undo snapshot.',
    howToUse: 'Open any game modal, pick one of the 4 preset pills (Optimal uses curated DF/HUB data when available), click Preview Best Settings, then Apply Best Settings (1 Backup).',
    keywords: 'tune optimize graphics preset optimal quality balanced high fps 200 lies of p wukong ue4 ue5 backup undo'
  },
  {
    id: 'curated-db',
    category: 'Gaming & Graphics',
    title: 'Curated Optimized Settings Database + Auto Engine Baseline (1,460/1,460 Games)',
    tab: 'tab-games',
    location: 'Games > Library & Discover > Game Studio Modal > Settings Breakdown Table',
    whatItDoes: 'Shows hand-researched Digital Foundry / Hardware Unboxed / BenchmarKing settings for 30 heavy games, and generates an automatic engine baseline for every other game in the library.',
    howToUse: 'Open any game modal to see the exact per-setting FPS-gain vs visual-loss table plus Copy Checklist for menu-locked games (RE4, KCD2, Elden Ring, etc.).',
    keywords: 'digital foundry hardware unboxed benchmarking optimized database checklist copy'
  },
  {
    id: 'pcgw-api',
    category: 'Gaming & Graphics',
    title: 'Live PCGamingWiki Specs & Config Finder',
    tab: 'tab-games',
    location: 'Games > Library & Discover > Game Studio Modal > Pull PCGW Specs',
    whatItDoes: 'Queries the official PCGamingWiki API live to show game engine, Direct3D/Vulkan API, HDR/Ultrawide/High-FPS/FOV support, and expanded Windows config folder paths.',
    howToUse: 'Click Pull PCGW Specs inside any game modal. External search buttons beside it open r/OptimizedGaming, PC Optimized Settings, and YouTube guides.',
    keywords: 'pcgamingwiki pcgw api config path hdr fov ultrawide reddit optimizedgaming'
  },
  {
    id: 'guide-importer',
    category: 'Gaming & Graphics',
    title: 'Paste-Guide Importer (Custom Per-Game Settings)',
    tab: 'tab-games',
    location: 'Games > Library & Discover > Game Studio Modal > Import Guide',
    whatItDoes: 'Parses copied Setting: Value lines or Markdown tables from Reddit/YouTube into per-item-optimal-overrides.json and auto-maps Unreal scalability keys for 1-click apply.',
    howToUse: 'Click Import Guide, paste the guide text, click Parse & Save to Game. It overrides the baseline immediately and can be removed with Remove Custom.',
    keywords: 'import paste custom guide markdown table reddit override'
  },
  {
    id: 'upscaler-picker',
    category: 'Gaming & Graphics',
    title: 'OptiScaler Live Upscaler Switcher (Zero Frame Gen)',
    tab: 'tab-games',
    location: 'Games > Library & Discover > Game Studio Modal > Upscaler Picker',
    whatItDoes: 'Recommends Native, FSR 3.1, XeSS (DP4a), FSR 4 INT8, or DLSS matched to your GPU and measured FPS, reads real OptiScaler.ini values, and switches live with Frame Generation locked OFF.',
    howToUse: 'Open any supported game modal and click an upscaler button. Undo Upscaler restores the previous OptiScaler.ini.',
    keywords: 'optiscaler fsr 3 4 xess dlss native upscaler frame gen off'
  },
  {
    id: 'batch-high-fps',
    category: 'Gaming & Graphics',
    title: 'Batch High-FPS 200+ Sweep (All UE Games)',
    tab: 'tab-batch-tweaks',
    location: 'Games > Batch Tweaks & DLLs > Batch High-FPS 200+',
    whatItDoes: 'Keeps Ultra Textures/Anisotropy on 12 GB+ VRAM, drops Atmosphere, Reflections, AO, Shadows, and Effects to Medium, and sets VolumetricFog.GridPixelSize=16 & CSM.MaxCascades=3 across all closed UE games.',
    howToUse: 'Click Preview High-FPS All first to inspect counts, then Apply High-FPS 200+ All. Reversible via Undo High-FPS All.',
    keywords: 'batch sweep all games high fps 200 medium fog csm undo'
  },
  {
    id: 'global-zero-blur',
    category: 'Gaming & Graphics',
    title: 'Portable Global Zero-Blur Sweep',
    tab: 'tab-batch-tweaks',
    location: 'Games > Batch Tweaks & DLLs > Portable Global Zero-Blur Sweep',
    whatItDoes: 'Disables Motion Blur, Depth of Field, Chromatic Aberration, Film Grain, and Lens Flare across closed UE/Source/Unity configs with MD5-unique backups.',
    howToUse: 'Click Preview Zero-Blur, then Apply Zero-Blur Everywhere. Undo Zero-Blur restores exact original files.',
    keywords: 'motion blur depth of field chromatic aberration film grain kill sweep undo'
  },
  {
    id: 'dll-scanner',
    category: 'Gaming & Graphics',
    title: 'Upscaler DLL Scanner & Portable OptiScaler Stager',
    tab: 'tab-batch-tweaks',
    location: 'Games > Batch Tweaks & DLLs > Upscaler DLL Scanner',
    whatItDoes: 'Scans installed game folders for outdated DLSS/FSR/XeSS/OptiScaler/DXVK DLLs, downloads official OptiScaler releases safely into staging, and stages Spatial CAS presets.',
    howToUse: 'Click Scan Game DLLs to inspect versions, Check OptiScaler Release or Download & Stage OptiScaler to pull the official release with Frame Gen locked OFF.',
    keywords: 'dll scanner updater dlss fsr xess optiscaler stage cas github'
  },
  {
    id: 'capframex-advanced',
    category: 'Gaming & Graphics',
    title: 'Manual Engine Overrides (Creation / RE / REDengine) & CapFrameX Compare',
    tab: 'tab-games',
    location: 'Games > Library & Discover > Game Studio Modal > Advanced (collapsed)',
    whatItDoes: 'Applies Creation Engine, RE Engine, and REDengine specific performance tweaks and compares two CapFrameX captures (Avg, 1% low, 0.1% low, stutter %) to flag regressions.',
    howToUse: 'Expand the Advanced drawer at the bottom of the tuning section in any game modal.',
    keywords: 'creation skyrim fallout starfield re engine redengine cyberpunk witcher capframex 1% low benchmark'
  },
  {
    id: 'vrr-caps',
    category: 'Gaming & Graphics',
    title: 'Per-Display VRR RTSS FPS Caps (230 / 460 / 116)',
    tab: 'tab-games',
    location: 'Games > Library & Discover > Game Studio Modal > Per-Display VRR RTSS Caps',
    whatItDoes: 'Keeps games slightly below monitor max refresh (230 on 240Hz, 460 on 480Hz, 116 on 120Hz TV) to stay inside FreeSync VRR range with low input latency.',
    howToUse: 'Caps sync automatically on display switch, or edit per-game values inside Game Studio Modal.',
    keywords: 'rtss fps cap vrr freesync 230 460 116 latency'
  },
  {
    id: 'gpu-profiles',
    category: 'Gaming & Graphics',
    title: 'GPU Silicon Profiles (Tuned OC / Quiet / Stock)',
    tab: 'tab-overview',
    location: 'Home & Scenes > GPU Silicon Deck (also Desk button in top bar)',
    whatItDoes: 'Switches GPU clock/voltage/power limit between Tuned Max OC, Quiet Efficiency, and Stock defaults (AMD ADL2 Radeon GPUs).',
    howToUse: 'Click your desired profile card on Home & Scenes (or Performance & Drivers), or click Desk in the top bar to restore Desk Solo + Tuned OC.',
    keywords: 'gpu overclock undervolt 6950 xt 347w 260w quiet stock'
  },

  // DISPLAYS & HDR
  {
    id: 'display-switch',
    category: 'Displays & HDR',
    title: 'Desk Display / High-Refresh Esports / TV Display Switcher',
    tab: 'tab-displays',
    location: 'Displays & TV (or Top Bar Display / Ctrl+Alt+T / Game Studio Launch)',
    whatItDoes: 'Switches active display mode cleanly, waits for full DisplayPort handshake at target Hz, syncs RTSS FPS caps, switches audio device, and syncs HDR peak nits.',
    howToUse: 'Click Display in the top bar, press Ctrl+Alt+T, hold Guide/PS for 2s, or choose a target display button inside any game modal.',
    keywords: 'display monitor tv 32 48 lg c1 xg32ucwmg 240hz 480hz 120hz switch'
  },
  {
    id: 'hdr-peak-nits',
    category: 'Displays & HDR',
    title: '3-Tier HDR Peak-Nits Auto-Sync (Desk / Esports / TV)',
    tab: 'tab-displays',
    location: 'Displays & TV (also runs automatically before every game Play click)',
    whatItDoes: 'Sets HDRDisplayOutputNits to match your active screen profile only on games with HDR already enabled. Fixes games like Lies of P resetting to 1000 on exit.',
    howToUse: 'Runs automatically on Play/Launch and display switches, or toggle Sync HDR Nits inside Best Settings.',
    keywords: 'hdr peak nits 1200 500 800 true black 400 lies of p'
  },
  {
    id: 'oled-shield',
    category: 'Displays & HDR',
    title: 'Native OLED 0-Nit Burn-In Shield',
    tab: 'tab-automations',
    location: 'System, Setup & Help > Automations, Trophies & Remote > OLED Shield',
    whatItDoes: 'Runs natively inside the app (0 extra PowerShell processes). Blanks idle OLED screens to pure 0-nit black after configurable silence + zero KBM/controller input + no video display lock.',
    howToUse: 'Adjust Desktop Idle, Fullscreen Idle, Silence Buffer, Video Lock, and Ctrl+Alt+T toggle live, then click Save & Apply Live. Preview 0-Nit Curtain tests it for 2.5s.',
    keywords: 'oled burn in shield blank curtain idle timeout video lock native watcher'
  },
  {
    id: 'hdr-injection',
    category: 'Displays & HDR',
    title: 'Offline 16-Bit HDR Injection (RenoDX / Special K / Luma)',
    tab: 'tab-games',
    location: 'Games > Library & Discover > Game Studio Modal > Offline 16-Bit HDR Injection',
    whatItDoes: 'Upgrades SDR/broken-HDR games to clean 16-bit scRGB HDR using RenoDX, Luma, or Special K addons.',
    howToUse: 'Open a game modal to inspect installed HDR mod status or run updates in System, Setup & Help > Mod Updater.',
    keywords: 'hdr renodx special k luma scrgb 16 bit injection'
  },
  {
    id: 'themes',
    category: 'Displays & HDR',
    title: '4-Theme UI Switcher (Breeze Dark / Linear / OLED 0-Nit / Breeze Light)',
    tab: 'tab-overview',
    location: 'Top Header Bar > Theme dropdown (right side)',
    whatItDoes: 'Switches the entire Control Center live between KDE Plasma 6 Breeze Dark, Linear Obsidian, true #000000 OLED 0-Nit Black, and Breeze Light. Saved automatically.',
    howToUse: 'Pick a theme from the top-right dropdown next to Desk.',
    keywords: 'theme dark light linear oled black breeze kde ui appearance'
  },

  // AUDIO & VOICE
  {
    id: 'audio-matrix',
    category: 'Audio & Voice',
    title: '4-Mode Audio Matrix (Solo HP / Dual HP / Speakers / All)',
    tab: 'tab-audio',
    location: 'Audio & Mic (also Tray menu & Ctrl+Alt+1..4)',
    whatItDoes: 'Routes PC audio cleanly to Solo Headset, Dual Headphones (same audio for couple co-op/movies), Desk Speakers, or All Outputs simultaneously.',
    howToUse: 'Use the matrix buttons on Audio & Mic, or press Ctrl+Alt+1, 2, 3, or 4 globally.',
    keywords: 'audio speakers headphones dual couple matrix routing realtek multistream ctrl alt'
  },
  {
    id: 'auto-eq',
    category: 'Audio & Voice',
    title: 'Native Auto Genre EQ, Cinema Lighting & 480 Hz Auto-Switch',
    tab: 'tab-automations',
    location: 'System, Setup & Help > Automations, Trophies & Remote > Auto EQ / Cinema / 480Hz',
    whatItDoes: 'Automatically swaps Equalizer APO profiles (natural/racing/cinematic/neutral), dims room lighting & switches LG TV to Filmmaker Mode during movies, and switches esports shooters to 1080p 480Hz.',
    howToUse: 'Toggle each automation independently, adjust poll interval, or expand Edit Process Lists to customize Shooters, Racers, Movie Players, and Cinematic games.',
    keywords: 'eq equalizer apo natural racing cinematic cinema lighting filmmaker 480hz esports watcher'
  },
  {
    id: 'parametric-eq',
    category: 'Audio & Voice',
    title: 'Custom Parametric Headphone EQ Sliders',
    tab: 'tab-audio',
    location: 'Audio & Mic > Headphone EQ',
    whatItDoes: 'Tunes Bass, Mud Cut, Treble, and Air bands directly in Equalizer APO with automatic headroom preamp calculation.',
    howToUse: 'Pick a preset or drag sliders to apply custom EQ; toggle Auto back on anytime.',
    keywords: 'parametric eq bass treble mmx 330 pro equalizer'
  },

  // MEDIA & LIBRARY
  {
    id: 'cinema-theater',
    category: 'Media & Library',
    title: 'IMDb + Metacritic Film Theater, German Subtitles & Ratings',
    tab: 'tab-cinema',
    location: 'Movies',
    whatItDoes: 'Browses all local films with unobstructed posters, IMDb/Metacritic scores, cast/role photos, director info, auto subtitle lookup (German default), watched status, Wife & Husband scores, notes, and safe delete.',
    howToUse: 'Click any film card to open its dossier for notes, scores, cast, subtitles, and 4K upscaled playback on the 48" LG TV with room speakers.',
    keywords: 'film movie cinema theater subtitles german imdb metacritic cast actors notes wife husband watched delete 4k upscale'
  },
  {
    id: 'tv-series',
    category: 'Media & Library',
    title: 'TV Series Tracker (Last Watched / Unfinished / Seasons)',
    tab: 'tab-tvseries',
    location: 'TV Series',
    whatItDoes: 'Tracks series progress including Last Watched and Started / Not Finished states plus season download helpers.',
    howToUse: 'Open TV Series in the sidebar to browse episodes, ratings, and Downloads auto-scanned seasons.',
    keywords: 'tv series tracker episode season last watched unfinished download'
  },
  {
    id: 'music-qobuz',
    category: 'Media & Library',
    title: 'Qobuz Hi-Res & 150 OST Library + Persistent Jukebox Dock',
    tab: 'tab-music',
    location: 'Music (plus bottom Jukebox Dock)',
    whatItDoes: 'Streams lossless FLAC game soundtracks and controls Qobuz playback from a persistent bottom player with live spectrum visualizer.',
    howToUse: 'Browse albums in Music or ask Ctrl+K for a mood/soundtrack.',
    keywords: 'music qobuz ost soundtrack flac lossless jukebox player'
  },
  {
    id: 'downloads-tracker',
    category: 'Media & Library',
    title: 'Unified Steam-Style Downloads & Queue Manager',
    tab: 'tab-downloads',
    location: 'Downloads & Queue (Sidebar or TopBar Downloads button)',
    whatItDoes: 'Steam-style unified queue for Music, Films, TV Series, Games, Steam updates, No-Seed qBittorrent torrents, and Direct HTTP/HTTPS downloads with persistent history and 1-click Move to Library.',
    howToUse: 'Click Downloads & Queue in the sidebar or the Downloads button in the top bar.',
    keywords: 'downloads queue progress http https magnet handler status qbittorrent steam music preview copy link'
  },
  {
    id: 'analytics-ml',
    category: 'Media & Library',
    title: 'Deep ML Analytics Dashboards (Games & Films)',
    tab: 'tab-brain',
    location: 'Insights & Stats > Game Analytics (ML) / Film Analytics (ML)',
    whatItDoes: 'Provides rich interactive statistical breakdowns, correlations, distributions, genres, eras, and rating insights for both libraries.',
    howToUse: 'Open Insights & Stats in the sidebar and switch between Taste & DNA, Watched Diary, Game Analytics (ML), and Film Analytics (ML).',
    keywords: 'statistics analytics charts ml machine learning games films steam spotify'
  },
  {
    id: 'vortex-hydra',
    category: 'Media & Library',
    title: 'All Game Launchers (12 Apps) / Vortex / Hydra & Discover',
    tab: 'tab-hydra',
    location: 'Games > Launchers • Games > Mods (Vortex) • Discover & Acquire',
    whatItDoes: 'Auto-detects and launches all installed game launchers (Steam, Hydra Neo, Playnite, GOG Galaxy, Epic Games, Heroic, EA App, Ubisoft Connect, Battle.net, Amazon Games, Rockstar Games Launcher, Xbox / Game Pass) with live running status and installed counts, plus Vortex mods, Hydra 24-source downloads, Steam live downloads, and cloud discovery.',
    howToUse: 'Open the matching tab under Library in the sidebar.',
    keywords: 'launcher steam hydra playnite gog epic heroic ea ubisoft battlenet amazon rockstar xbox vortex nexus mods discover install download'
  },

  // CO-OP & COUCH
  {
    id: 'coop-lounge',
    category: 'Co-Op & Couch',
    title: 'Co-Op Lounge, Nucleus Split-Screen & Couple Journal',
    tab: 'tab-coop',
    location: 'Games > Co-Op (plus Game Studio Modal > Couple Journal)',
    whatItDoes: 'Filters all co-op games by tier/mode, launches Desk / TV / Dual-Screen Nucleus split-screen sessions with split headphones, and saves "where we left off" notes, boss checklists, and shared ratings.',
    howToUse: 'Pick a co-op preset or click any game to launch split-screen or update the journal.',
    keywords: 'coop wife husband split screen nucleus journal date night dual oled'
  },
  {
    id: 'controller-listener',
    category: 'Co-Op & Couch',
    title: 'Native Controller Couch Listener (TV Toggle / Replay / Couch Mouse / Alt+F4)',
    tab: 'tab-customize',
    subTab: 'hotkeys_remote',
    location: 'Customization & Automations > Hotkeys, Chords, Voice & Mobile Remote',
    whatItDoes: 'Supports Xbox, GameSir, DualSense, DS4, and Switch Pro pads natively with configurable hold durations for every chord plus DS4Windows auto-start.',
    howToUse: 'Toggle individual chords or adjust hold durations live, then click Save & Apply Live.',
    keywords: 'controller gamepad couch mouse replay alt f4 ds4windows dualsense xbox gamesir chord hold'
  },
  {
    id: 'tv-big-picture',
    category: 'Co-Op & Couch',
    title: '10-Foot TV Big-Picture Overlay',
    tab: 'tab-overview',
    location: 'Top Bar > TV button',
    whatItDoes: 'Opens a controller-friendly 10-foot interface designed for reading comfortably on your living-room TV from the couch.',
    howToUse: 'Click TV in the top bar (Escape or B closes it).',
    keywords: 'tv mode big picture couch 10 foot overlay'
  },

  // SYSTEM & SAFETY
  {
    id: 'all-devices-history',
    category: 'System & Safety',
    title: 'All Connected & Past Devices Hub (Monitors, Audio, Controllers, BT, USB)',
    tab: 'tab-devices',
    location: 'Devices & Input',
    whatItDoes: 'Lists every monitor, TV, audio endpoint, microphone, controller, wheel, Bluetooth pairing, keyboard, mouse, GPU, drive, and adapter currently connected or ever seen by Windows, with live display switching, audio controls, and saved per-device settings.',
    howToUse: 'Filter by status (Connected / Past) or category, switch Desk/TV/Extend/Clone at the top, or expand Settings on any device to assign nicknames, roles, peak nits, volume prefs, notes, or forget old entries.',
    keywords: 'devices history monitors tv connected past disconnected unplugged bluetooth usb hid controllers wheels keyboard mouse gpu drives network'
  },
  {
    id: 'autostart-tray',
    category: 'System & Safety',
    title: 'Silent Minimized-to-Tray Auto-Start & Legacy Task Fallback',
    tab: 'tab-customize',
    subTab: 'automations',
    location: 'Customization & Automations > 15 Watchers, IF -> THEN Rules & Custom Tweaks',
    whatItDoes: 'Starts Ultimate Control Center hidden in the tray on Windows login so native OLED Shield, Auto EQ, Ctrl+Alt+T, and controller chords work immediately. Includes 1-click fallback to the 3 legacy PowerShell tasks.',
    howToUse: 'Click Start with Windows (Tray) to toggle login startup, or Restore Legacy PS1 Tasks to switch back to standalone scheduled tasks.',
    keywords: 'autostart boot login tray minimized legacy powershell scheduled task disable'
  },
  {
    id: 'rollback-vault',
    category: 'System & Safety',
    title: 'Complete Rollback & Checkpoint Vault (Undo-*.ps1 with -WhatIf)',
    tab: 'tab-doctor',
    subTab: 'rollback',
    location: 'Diagnostics & Rollback > Undo Ledger, Pop-Up Policy & Logs',
    whatItDoes: 'Lists every system/game rollback script with dry-run -WhatIf preview and safe revert.',
    howToUse: 'Click -WhatIf first to preview exact changes, then Revert only when satisfied.',
    keywords: 'rollback undo checkpoint restore backup whatif script'
  },
  {
    id: 'achievements',
    category: 'System & Safety',
    title: 'Live Achievement Trophy Pop-Up Overlay (With Sound)',
    tab: 'tab-customize',
    subTab: 'profiles_sounds',
    location: 'Customization & Automations > Household Profiles, Sounds & Trophies',
    whatItDoes: 'Watches emulator/offline game achievement folders (RUNE, CODEX, Goldberg, GSE, OnlineFix) and displays click-through OLED trophy popups with real Steam icons and chime sound.',
    howToUse: 'Pick corner, duration, chime sound, and volume, or click Test Trophy Pop-Up Now.',
    keywords: 'achievement trophy popup notification sound chime steam rune goldberg codex'
  },
  {
    id: 'perf-drivers-oc',
    category: 'System & Safety',
    title: 'Performance, Drivers, Frame-Pacing & Safe OC Center',
    tab: 'tab-drivers',
    location: 'Performance & Drivers',
    whatItDoes: 'Unified hardware command center: live ADL2 GPU/VRAM/Stealer telemetry, HAGS/Game Mode/GameDVR/Power Plan/ReBAR/Shader Cache controls, ALL signed PnP drivers, official Windows Update WHQL & Microsoft Update Catalog .cab installs, OC tools & WinGet upgrades, Startup Apps, and CPU/NVMe/2.5GbE diagnostics.',
    howToUse: 'Open Performance & Drivers in the sidebar. Apply Optimal Safe Preset saves perf-optimizer-backup.json for 1-click Undo; Clear Shader Cache skips locked files cleanly.',
    keywords: 'driver update audit winget overclock oc undervolt expo xmp ram whea stability shader cache power plan hags game mode gamedvr rebar sam frame pacing afterburner hwinfo occt'
  },
  {
    id: 'companion-setup',
    category: 'System & Safety',
    title: 'Companion Setup Hub & Binary Dependency Matrix',
    tab: 'tab-setup',
    subTab: 'companions',
    location: 'Setup & Portability > Companions, Vault Paths & Rig Profile',
    whatItDoes: 'Scans 22 companion tools across WinGet, Registry, PATH, and portable folders. Installs 18 via direct winget.exe with live logs (including Special K, Hydra & qBittorrent), auto-extracts DS4Windows & Nucleus Co-Op from GitHub, downloads & launches Equalizer APO / HeSuVi setups, auto-refreshes pc-profile.json (zero restart), and provides Open buttons.',
    howToUse: 'Click Install All Missing for 1-click sequential setup, or Install / Open per tool.',
    keywords: 'setup install winget companion portable friend pc 7zip ffmpeg ytdlp rtss capframex ludusavi vortex kodi jellyfin openrgb qobuz mpv vlc'
  },
  {
    id: 'pc-profile',
    category: 'System & Safety',
    title: 'Portable Machine Profile (pc-profile.json)',
    tab: 'tab-setup',
    subTab: 'companions',
    location: 'Setup & Portability > Companions, Vault Paths & Rig Profile',
    whatItDoes: 'Auto-detects drives, vaults, audio devices, and displays on any PC so you can share the app cleanly with friends without hardcoded personal paths.',
    howToUse: 'Edit paths in the Machine Profile card and save if moving libraries or sending the app to another PC.',
    keywords: 'portable profile friend pc paths drives share migration'
  },
  {
    id: 'notif-silencer',
    category: 'System & Safety',
    title: 'Zero-Distraction Notification & Popup Silencer',
    tab: 'tab-doctor',
    subTab: 'rollback',
    location: 'Diagnostics & Rollback > Undo Ledger, Pop-Up Policy & Logs',
    whatItDoes: 'Replaces blocking popups with the quiet inline top-bar ticker and silences Windows/Xbox Game Bar/overlay tips.',
    howToUse: 'Click the inline status pill in the top bar or open System, Setup & Help > Popups, Rollback & Safety.',
    keywords: 'notification popup silence quiet distraction windows game bar'
  },
  {
    id: 'quick-entertainment-continue',
    category: 'Home & Discovery',
    title: 'Quick Entertainment & Continue',
    tab: 'tab-quick',
    location: 'Home > Quick & Continue',
    whatItDoes: 'Shows all games, movies, TV series, and music played this month (with Last 30 Days and All In-Progress toggles) for instant resume, plus Play / Watch / Listen recommendations ranked from your real ratings, play/watch history, and taste weights.',
    howToUse: 'Open Quick & Continue under Home, pick This Month / Last 30 Days / All In-Progress, filter by domain, and click Continue or Play Now / Watch Tonight / Listen Next.',
    keywords: 'quick continue resume this month recent history recommendations play watch listen'
  },
  {
    id: 'couch-remote',
    category: 'System & Safety',
    title: 'Phone / Tablet Wi-Fi Couch Remote (PIN-Protected)',
    tab: 'tab-customize',
    subTab: 'hotkeys_remote',
    location: 'Customization & Automations > Hotkeys, Chords, Voice & Mobile Remote',
    whatItDoes: 'Opt-in local Wi-Fi remote for controlling volume, audio scenes, mic mute, LG TV power, playback, and Desk/Undo from a phone.',
    howToUse: 'Off by default (loopback only). Toggle ON to generate a 6-digit PIN and QR code.',
    keywords: 'phone tablet remote wifi pin qr code mobile'
  },
  // CONSOLIDATED v9.0 HUBS, DRM-FREE UPDATER, STEAM PARITY & PLAY/WATCH-TOGETHER SYNERGY
  {
    id: 'drm-free-game-updater',
    category: 'Gaming & Graphics',
    title: 'Universal Game & DRM-Free Update Center (Safe Save + HDR Shield)',
    tab: 'tab-games',
    subTab: 'updates',
    location: 'Games > Updates & DLC',
    whatItDoes: 'Fingerprints installed DRM-Free, GOG, Epic (Legendary), and Steam game builds, checks upstream patches across GOG Content-System, Hydra 24-Source Feeds, Steam Patchnotes, and GitHub Releases, and patches DRM-Free folders in-place while protecting saves and RenoDX HDR shaders.',
    howToUse: 'Open Games > Updates & DLC, click Scan Upstream Updates or 1-Click Update All Launchers & HDR Mods.',
    keywords: 'update games uptade drm free drm-free gog patch patcher version scanner legendary rollback'
  },
  {
    id: 'free-dlc-anticheat',
    category: 'Gaming & Graphics',
    title: 'Official Free DLC Claimer, Anti-Cheat Signature Audit & Paradox Studio',
    tab: 'tab-games',
    subTab: 'updates',
    location: 'Games > Updates & DLC',
    whatItDoes: 'Finds unclaimed official Free DLCs on Steam, verifies WinVerifyTrust Authenticode DLL signatures before launching EAC/BattlEye games, and manages Paradox Interactive mod playsets.',
    howToUse: 'Open Games > Updates & DLC and scroll to Official Free DLCs, Anti-Cheat & Paradox.',
    keywords: 'free dlc claim dlc cream anticheat winverifytrust signature paradox playset'
  },
  {
    id: 'watch-together-party',
    category: 'Co-Op & Couch',
    title: 'Watch Movies & TV Series Together (Zero-Download Stream + Dual-Local 4K HDR mpv Sync)',
    tab: 'tab-friends',
    subTab: 'watch',
    location: 'Friends & Party > Watch Movies & TV Together (or Watch Together on any Movie/TV card)',
    whatItDoes: 'Synchronizes any local or DRM-free MKV/MP4 movie or TV episode across friends over encrypted Tailscale/LAN: friends can stream directly with zero download OR sync local 4K HDR copies (<40ms mpv IPC lock) with independent Audio & Subtitle track selection per viewer.',
    howToUse: 'Click Watch Together on any Movie or TV Series (or open Friends & Party), share your ucc-party:// code, and pick your personal audio/subtitle tracks.',
    keywords: 'watch together watch party movie film tv series syncplay stream friend drm free subtitles audio track'
  },
  {
    id: 'play-together-lan-relay',
    category: 'Co-Op & Couch',
    title: 'Play Games Together — Shared Library Parity, Native UDP LAN Relay & 120 FPS Couch Stream',
    tab: 'tab-friends',
    subTab: 'games',
    location: 'Friends & Party > Play Games Together (or Play Together on any Game card)',
    whatItDoes: 'Compares your games with connected friends to highlight shared Co-Op games and exact Version/SHA-256 parity, relays DRM-Free/LAN UDP broadcast discovery over Tailscale (no Hamachi/Radmin needed), or hosts 1-copy split-screen at 120 FPS via Sunshine/Moonlight.',
    howToUse: 'Open Friends & Party, connect via ucc-party:// code, toggle Native UDP LAN Broadcast Relay ON for LAN/DRM-free games, or click Compare Shared Library.',
    keywords: 'play together friends multiplayer lan relay virtual lan tailscale drm free coop version mismatch sunshine moonlight'
  },
  {
    id: 'gpu-game-recording',
    category: 'Gaming & Graphics',
    title: 'Native 60 FPS GPU Game Recording, Event Timeline & Lossless MP4 Clip Trimmer',
    tab: 'tab-perf',
    subTab: 'overlays',
    location: 'Performance & Drivers > Overlays & Capture (or TopBar Overlays & Rec • Ctrl+Alt+R)',
    whatItDoes: 'Records gameplay at 30/60 FPS via hardware GPU encoders (AMD AMF, NVIDIA NVENC, Intel QSV) with desktop audio, auto-marks Achievements & Stutter Spikes + manual bookmarks (Ctrl+Alt+B), and exports lossless MP4 clips in <0.5s.',
    howToUse: 'Press Ctrl+Alt+R anywhere to start/stop recording, Ctrl+Alt+B to bookmark, and trim clips inside Overlays & Capture.',
    keywords: 'record game recording clip trim mp4 replay bookmark timeline ctrl alt r'
  },
  {
    id: 'pinned-ingame-notes-timer',
    category: 'Gaming & Graphics',
    title: 'Pinned Click-Through In-Game Notes, Checklists & Boss Countdown Timer',
    tab: 'tab-perf',
    subTab: 'overlays',
    location: 'Performance & Drivers > Overlays & Capture (Ctrl+Alt+N • Ctrl+Alt+Shift+N)',
    whatItDoes: 'Pins translucent borderless click-through checklists, guides, and a countdown timer directly over any fullscreen borderless game.',
    howToUse: 'Create or pin a note/timer in Overlays & Capture (or Game Dossier > Controller, Notes & Move), press Ctrl+Alt+N to show/hide, Ctrl+Alt+Shift+N to unlock drag.',
    keywords: 'ingame notes pinned note checklist timer boss countdown translucent overlay ctrl alt n'
  },
  {
    id: 'storage-drive-mover',
    category: 'System & Safety',
    title: 'Multi-Drive Storage Manager, 1-Click Cross-Drive Game Mover & Depot Analyzer',
    tab: 'tab-cleanup',
    subTab: 'storage',
    location: 'Storage & Data Cleanup > Multi-Drive Manager & Game Mover',
    whatItDoes: 'Visualizes disk usage across all fixed drives and moves any Steam or DRM-Free game across drives with 1:1 byte verification, automatic Steam libraryfolders.vdf registration, and depot bloat analysis.',
    howToUse: 'Open Storage & Data Cleanup, pick a game and target drive, run Dry-Run Check, then Move Game Across Drives.',
    keywords: 'storage manager move game across drives disk space relocate steam libraryfolders depot'
  },
  {
    id: 'dynamic-smart-collections',
    category: 'Media & Library',
    title: 'Live Auto-Updating Dynamic Smart Collections',
    tab: 'tab-collections',
    subTab: 'smart',
    location: 'Collections & Lists > Dynamic Smart Collections',
    whatItDoes: 'Automatically groups games live by rules (Installed, Co-Op, Unplayed Backlog, OLED HDR, Rating, Max Hours, Genre, Store) with zero manual maintenance.',
    howToUse: 'Open Collections & Lists > Dynamic Smart Collections to browse 6 built-in smart rules or save your own custom rule.',
    keywords: 'dynamic smart collection auto rule backlog filter installed coop hdr'
  },
  {
    id: 'steam-workshop-verifier',
    category: 'Gaming & Graphics',
    title: 'In-App Steam Workshop Browser/Downloader, Universal File Verifier & Launch Options',
    tab: 'tab-games',
    subTab: 'mods',
    location: 'Games > Mods & Workshop (and Game Dossier > Mods, Workshop, DLC & Verify)',
    whatItDoes: 'Searches live Steam Workshop mods (1-click Steam Subscribe or headless SteamCMD download for GOG/DRM-free games), verifies PE binary headers & SHA-256 integrity on any game folder, and syncs Launch Options two-way with Steam localconfig.vdf.',
    howToUse: 'Open Games > Mods & Workshop or open any game > Tab 3 (Mods, Workshop, DLC & Verify).',
    keywords: 'steam workshop mods steamcmd verify integrity game files sha256 launch options localconfig'
  },
  {
    id: 'steam-input-radial',
    category: 'Gaming & Graphics',
    title: 'Per-Game Controller Remapper ("Steam Input") & 8-Slot On-Screen Radial Menu',
    tab: 'tab-games',
    subTab: 'library',
    location: 'Game Dossier > Tab 4 (Controller, Notes & Move) • Hardware Diagnostics in Devices & Input',
    whatItDoes: 'Maps Xbox/DualSense sticks, triggers, and buttons to keyboard scan codes & mouse cursor at 120 Hz per game .exe, with deadzones, rapid-fire Turbo, and an LB+RB 8-slot on-screen Radial Menu.',
    howToUse: 'Open Games > Library, click any game to open its Game Dossier, and select Tab 4 (Controller, Notes & Move) to configure per-game Steam Input & Radial Menu slots (or use Devices & Input for global HID/controller diagnostics).',
    keywords: 'steam input controller remap keyboard mouse deadzone turbo radial menu gamepad'
  },
  {
    id: 'emulators-saves-center',
    category: 'Gaming & Graphics',
    title: 'Unified Saves & Backups Center + 21 Console Emulators & ROM Scanner',
    tab: 'tab-games',
    subTab: 'saves',
    location: 'Games > Saves & Emulators',
    whatItDoes: 'Unifies Co-Op Save Vault, Ludusavi Backup, Auto Post-Exit Save Timeline, and Full Library .ZIP Backup alongside 21 Console Emulators (RetroArch, PCSX2, RPCS3, Dolphin, Ryujinx, Cemu), ROM folder scanning, and Add Custom Game/UWP.',
    howToUse: 'Open Games > Saves & Emulators.',
    keywords: 'saves backup restore ludusavi vault timeline emulators roms retroarch pcsx2 rpcs3 ryujinx add game uwp'
  },
  {
    id: 'deals-a2s-replay',
    category: 'Gaming & Graphics',
    title: 'Live Cross-Store Deals, Historical-Low Watchlist, Valve A2S Server Browser & Steam Replay',
    tab: 'tab-games',
    subTab: 'discover',
    location: 'Games > Discover & Deals',
    whatItDoes: 'Shows live CheapShark & Steam Specials with library ownership tags, tracks target prices against all-time historical lows, queries multiplayer servers via raw UDP A2S, and builds your multi-store Gaming Replay wrap-up.',
    howToUse: 'Open Games > Discover & Deals.',
    keywords: 'deals sale cheapshark watchlist historical low server browser valve a2s ping steam replay wrap up'
  },
  {
    id: 'dual-mode-layout-wizard',
    category: 'System & Safety',
    title: 'Streamlined vs. Cockpit Mode, Custom Sidebar/TopBar, First-Run Wizard & Friend Pack',
    tab: 'tab-customize',
    subTab: 'appearance',
    location: 'Customization & Automations > Themes, Layout & Buttons (and Setup & Portability)',
    whatItDoes: 'Switches in 1 click between Streamlined Mode and Power-User Cockpit Mode, customizes Sidebar tab order/visibility, runs the 60-second First-Run Friend Setup Wizard, and exports sanitized Friend Packs.',
    howToUse: 'Click Layout & Themes in the TopBar anytime.',
    keywords: 'streamlined mode cockpit simple layout hide reorder sidebar themes first run wizard friend pack onboarding'
  },
  {
    id: 'crash-root-cause-doctor',
    category: 'System & Safety',
    title: '5-Pillar Master Heal, Crash & Root-Cause Self-Doctor + Live Resource Profiler',
    tab: 'tab-doctor',
    subTab: 'doctor',
    location: 'Diagnostics & Rollback > Crash Doctor, 10-Probe BIST & Path Healer',
    whatItDoes: 'Decodes Windows WER game crashes (faulting .exe/.dll/exception code), WHEA/TDR 4101 GPU resets, silent Windows 11 CompositeFX / Equalizer APO unhooks, DNS/network faults, and 1-click verified repairs.',
    howToUse: 'Open System, Setup & Help > Crash & Root-Cause Doctor.',
    keywords: 'crash doctor troubleshoot bsod tdr whea audio fix diagnosis repair'
  }
];
