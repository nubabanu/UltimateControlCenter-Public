// App-wide short hover info catalog for GlobalHoverTooltip.vue.
// Native `title=""` attributes always take precedence (and are upgraded to instant themed popovers).

export const NAV_TAB_TIPS = {
  'tab-overview': { title: 'Home & Scenes', desc: '1-click room, gaming, cinema & date-night presets with live rig status.', tag: 'Home' },
  'tab-quick': { title: 'Quick & Continue', desc: 'Resume games, films, TV & music from this month plus smart recommendations.', tag: 'Resume' },
  'tab-assistant': { title: 'AI Assistant', desc: 'Local llama.cpp Vulkan chatbot with live token streaming, UI jump pills & safe confirmed actions.', tag: 'AI' },
  'tab-friends': { title: 'Friends & Party', desc: 'Play Games Together (LAN Relay, Parity, Moonlight) & Watch Movies/TV Together (<40ms sync or P2P stream).', tag: 'Together' },
  'tab-brain': { title: 'Insights & Stats', desc: 'Playtime, watch diary, taste profile & disk space analytics across all libraries.', tag: 'Stats' },
  'tab-games': { title: 'Games Hub', desc: 'Launch, optimize, mod & track Steam, Hydra & local PC games with auto-recipes.', tag: 'Games' },
  'tab-cinema': { title: 'Movies Library', desc: '4K/HDR/DoVi movie player, shaders, subtitles, Downloads scan & Taste matching.', tag: 'Cinema' },
  'tab-tvseries': { title: 'TV Series Tracker', desc: 'Episode progress, auto-detected Downloads folders, watched ticks & launch recipes.', tag: 'TV' },
  'tab-music': { title: 'Music Hub', desc: 'Unified albums, songs, OSTs, downloads, BPM/key/mood tags & optional Qobuz.', tag: 'Music' },
  'tab-collections': { title: 'Collections & Lists', desc: 'Custom cross-media lists, playlists & curated watch/play queues.', tag: 'Lists' },
  'tab-downloads': { title: 'Downloads & Open Media', desc: 'Steam-style queue for Music, HTTP, qBittorrent, Game Updates & Open Archive Cinema / Lossless FLAC Radio.', tag: 'Queue' },
  'tab-perf': { title: 'Performance & Benchmarks', desc: 'Before/After PresentMon 2.6 A/B Game Benchmarks, 15s Whole-PC Micro-Bench, GPU OC, Auto-Optimizer, Batch High-FPS, HWiNFO & 60 FPS OSD.', tag: 'Perf / Bench' },
  'tab-drivers': { title: 'Drivers & System Updates', desc: 'Official Windows Update WHQL drivers, Microsoft Update Catalog .cab installer, Vendor Updaters, Device Manager diagnostics & WinGet upgrades.', tag: 'Drivers' },
  'tab-displays': { title: 'Displays & TV', desc: 'Desk OLED 4K 240 / 1080p 480 switch, LG TV HGiG, HDR nits & OLED protection.', tag: 'Display' },
  'tab-audio': { title: 'Audio & Mic', desc: 'Stereo / 5.1 / 7.1 formats, HeSuVi virtual surround, dual-headset router & mic EQ.', tag: 'Audio' },
  'tab-devices': { title: 'Devices & Input', desc: 'Controllers, batteries, mice, keyboards, polling rates & connected USB hardware.', tag: 'Input' },
  'tab-cleanup': { title: 'Storage & Cleanup', desc: 'Cross-drive game mover, Steam depot analyzer, duplicate media & safe orphan cache cleanup.', tag: 'Storage' },
  'tab-setup': { title: 'Setup, Connections & Portability', desc: '60s Setup Wizard, Companion Dependency Matrix, Vault Paths, Unified API Keys & Cloud Perks, Checkpoints, Diff Importer & Clean Friend .ZIP Builder.', tag: 'Setup' },
  'tab-customize': { title: 'Customization & Automations', desc: 'Themes, Custom CSS, Cockpit/Streamlined Mode, EN/TR/DE Language, Sidebar/TopBar Layout, Profiles, Sound Themes, Global Hotkeys, Gamepad Chords, Remote & IF->THEN Rules.', tag: 'Customize' },
  'tab-doctor': { title: 'Diagnostics, Doctor & Rollback', desc: '1-Click Master Heal & Verify, 6-Pillar Crash Doctor, 10-Probe BIST, Path & Shortcut Healer, Live RAM/Watcher Profiler, Undo Ledger, Pop-Up Policy & Self-Updater.', tag: 'Doctor' },
  'tab-system': { title: 'Setup, Connections & Portability', desc: '60s Setup Wizard, Companions, Connections, Portability & Friend Sharing.', tag: 'Setup' },
  'tab-manual': { title: 'Help, Tools & Interactive Manual (F1)', desc: '59-Tool Directory, Technical Pros/Cons Encyclopedia, 22 live chapters, Universal Rig Matrix, 12 playbooks, key/pad simulator & 20 diagnostic probes.', tag: 'Help / F1' }
};

// Exact / prefix button & control hints (lowercased keys)
const ACTION_RULES = [
  // Core actions
  [/^play(\s+all|\s+random.*)?$/i, 'Starts playback using the optimal display, audio & EQ recipe for this item.', 'Play'],
  [/^watch(\s+now)?$/i, 'Opens video playback with matched HDR/shader/subtitle & audio settings.', 'Play'],
  [/^resume(\s+all)?$/i, 'Continues paused download(s) or playback right where it left off.', 'Resume'],
  [/^pause(\s+all)?$/i, 'Pauses active download(s) or playback without losing progress.', 'Pause'],
  [/^stop(\s+analyze)?$/i, 'Stops the active task cleanly right away.', 'Stop'],
  [/^cancel$/i, 'Cancels the current action or closes this dialog without saving.', 'Cancel'],
  [/^retry(\s+incomplete)?$/i, 'Re-queues failed or incomplete files for another attempt.', 'Retry'],
  [/^(remove|delete)(\s+.*)?$/i, 'Removes this entry (files go to Recycle Bin when deleting local media).', 'Delete'],
  [/^clear(\s+(history|completed|all|finished))?$/i, 'Clears finished/log entries from the list without deleting downloaded files.', 'Clear'],
  [/^(refresh|↻\s*refresh|rescan|↻\s*rescan)$/i, 'Re-scans live state and updates counts, statuses, and disk files.', 'Refresh'],
  [/^(save|save\s+locations|save\s+settings|save\s+preset)$/i, 'Saves these changes persistently to your local config file.', 'Save'],
  [/^apply(\s+.*)?$/i, 'Applies the selected configuration right away.', 'Apply'],
  [/^(undo|restore|reset)(\s+.*)?$/i, 'Reverts back to the previous snapshot or safe default state.', 'Undo'],
  [/^close$|^×$/i, 'Closes this panel or modal.', 'Close'],
  [/^ok$|^done$/i, 'Confirms and closes this dialog.', 'Confirm'],
  [/^copy(\s+.*)?$/i, 'Copies this text, log, or command straight to your clipboard.', 'Copy'],

  // Downloads & Queue / Steam / qBit
  [/^open\s+steam\s+(queue|downloads)$/i, 'Opens Steam directly on its Downloads manager page.', 'Steam'],
  [/^update\s+in\s+steam$/i, 'Opens Steam Downloads so you can trigger this pending game update.', 'Steam'],
  [/^details$/i, 'Opens this item’s detail page or info modal.', 'Info'],
  [/^verify$/i, 'Triggers Steam integrity verification for this game’s local files.', 'Verify'],
  [/^locations$/i, 'Opens Download Locations to set default drives/folders per media type.', 'Paths'],
  [/^browse[….]*$/i, 'Opens the native Windows folder picker to choose a destination path.', 'Folder'],
  [/^queue\s+link$/i, 'Adds the pasted direct http:// or https:// URL into the download queue.', 'Queue'],
  [/^restart\s+qbittorrent.*$/i, 'Saves v5.3 [WebUI] + No-Seed config and restarts qBittorrent on 127.0.0.1:8080.', 'Setup'],
  [/^enable\s+webui.*$/i, 'Configures qBittorrent localhost WebUI (port 8080) and No-Seed Auto-Remove.', 'Setup'],
  [/^sync\s+qbittorrent.*$/i, 'Writes the selected folder as qBittorrent’s Default Save Path.', 'Sync'],
  [/^open\s+section$/i, 'Jumps straight to this item’s library section.', 'Jump'],
  [/^open\s+(folder|in\s+explorer)$/i, 'Opens this file or folder directly in Windows Explorer.', 'Folder'],
  [/^move(\s+to\s+library)?$/i, 'Moves this completed download cleanly into your main library folder.', 'Move'],

  // Music / Films / TV / Games
  [/^auto[\s-]?tune|^customize$/i, 'Opens per-item display, Hz, GPU, audio format & EQ optimization settings.', 'Tune'],
  [/^analyze\s+gently$/i, 'Single-threaded, cooled-down audio scan for BPM, key, energy & mood tags.', 'Safe Scan'],
  [/^enrich(\s+.*)?$/i, 'Fetches missing metadata, ratings, genres, posters, or audio specs.', 'Meta'],
  [/^vibe$/i, 'Builds a matching queue using this track’s BPM, key, energy & mood.', 'Smart'],
  [/^filters?$/i, 'Opens extensive faceted filters (ratings, genres, codecs, moods, nudity, etc.).', 'Filter'],
  [/^(watched|finished)(\s+.*)?$/i, 'Marks this item as finished so tracking & taste recommendations update.', 'Done'],
  [/^(love|like|favorite|fav)$/i, 'Saves positive feedback to personalize future recommendations.', 'Taste'],
  [/^(skip|dislike|hide)$/i, 'Records negative feedback or hides this item without deleting files.', 'Hide'],
  [/^(all|all\s+media|all\s+sources|all\s+albums)$/i, 'Shows items from every source/category without filtering.', 'Filter'],
  [/^music$/i, 'Filters or switches to the Music category.', 'Filter'],
  [/^(films?|movies?)$/i, 'Filters or switches to the Movies category.', 'Filter'],
  [/^(tv|tv\s+series)$/i, 'Filters or switches to the TV Series category.', 'Filter'],
  [/^games?$/i, 'Filters or switches to the Games category.', 'Filter'],

  // Hardware / Perf / Drivers / Installers
  [/^install\s+all\s+missing/i, 'Downloads and installs every missing utility listed here via WinGet.', 'Install'],
  [/^install(\s+.*)?$/i, 'Installs this tool or update (Windows may ask for UAC confirmation).', 'Install'],
  [/^upgrade(\s+.*)?$/i, 'Updates this package or driver to the latest available version.', 'Update'],
  [/^launch(\s+.*)?$/i, 'Launches this utility directly from its installed path.', 'Launch'],
  [/^official\s+site$/i, 'Opens the vendor’s official page in your browser.', 'Web'],
  [/^enable(\s+.*)?$/i, 'Turns this feature or startup item on.', 'On'],
  [/^disable(\s+.*)?$/i, 'Turns this feature or startup item off.', 'Off'],
  [/^check(\s+for\s+updates)?$/i, 'Checks live sources for newer drivers or app versions.', 'Check'],

  // Audio / Display / Co-Op
  [/^solo\b/i, 'Routes audio exclusively to this single output device.', 'Audio'],
  [/^mirror\b|^all\s+outputs/i, 'Mirrors audio simultaneously to multiple outputs with independent delay/gain.', 'Audio'],
  [/^mute\b/i, 'Mutes or unmutes this audio output or microphone channel.', 'Audio'],
  [/^(stereo|2\.0)\b/i, 'Switches device mix format to 2.0 Stereo (ideal for music & HeSuVi).', 'Format'],
  [/^5\.1\b/i, 'Requests 5.1 surround mix format if supported by the driver.', 'Format'],
  [/^7\.1\b/i, 'Requests 7.1 surround mix format (falls back cleanly to 5.1 / 2.0 if rejected).', 'Format'],
  [/^(desk|4k\s*240)/i, 'Targets the desk OLED monitor (4K 240 Hz / 1080p 480 Hz dual-mode).', 'Display'],
  [/^1080p\s*480|480\s*hz/i, 'Switches desk OLED to ultra-low-latency 1080p 480 Hz mode.', 'Display'],
  [/^hdr|hgig/i, 'Controls HDR peak luminance, tone-mapping, or OLED-safe subtitle calibration.', 'HDR'],
  [/^quiet$/i, 'Applies Quiet Efficiency GPU profile (~260 W, quieter fan curve, Zero-RPM).', 'GPU'],
  [/^(tuned|max\s+oc|overclock)$/i, 'Applies Validated Max OC GPU profile (2650/2450 MHz, 1165 mV, +20% / 347 W).', 'GPU'],
  [/^stock$/i, 'Resets GPU clocks, voltage & power limit back to AMD factory defaults.', 'GPU'],
  [/^open\s+qobuz$/i, 'Launches the optional Qobuz desktop app.', 'Music'],

  // Tab-specific controls across all 14 views (Home, Quick, Insights, Games, Movies, TV, Music, Collections, Downloads, Perf, Displays, Audio, Devices, System)
  [/^performance\s*&\s*drivers/i, 'Opens live HWiNFO64 sensors, GPU OC profiles, CapFrameX & drivers.', 'Jump'],
  [/^describe\s+what\s+you\s+want/i, 'Opens the Omnibox (Ctrl+K) to jump anywhere or run any command by text.', 'Search'],
  [/^4k\s*hdr.*shot/i, 'Captures a tone-mapped 4K HDR→SDR screenshot of the active display.', 'Capture'],
  [/^game\s+mode\s+(on|off)/i, 'Toggles or restores Windows Game Mode & low-latency background preset.', 'Mode'],
  [/^this\s+month/i, 'Shows entertainment started, played, watched, or listened to this month.', 'Filter'],
  [/^last\s+30\s+days/i, 'Shows entertainment activity from the rolling last 30 days.', 'Filter'],
  [/^all\s+in-progress/i, 'Shows every unfinished game, film, TV show & music item to resume.', 'Filter'],
  [/^\d+\s+(games?|films?|movies?|tv|shows?|music|tracks?|albums?)/i, 'Filters this list down to just that media type.', 'Filter'],
  [/^taste\s*&\s*space/i, 'Shows taste profile affinities, recommendations & disk space breakdown.', 'Tab'],
  [/^game\s+analytics/i, 'ML taste scores, playtime trends & genre affinities for your PC games.', 'Tab'],
  [/^film\s+analytics/i, 'ML taste scores, watch stats & genre/director affinities for films.', 'Tab'],
  [/^discover$/i, 'Searches online catalogs to discover and add new titles.', 'Tab'],
  [/^discover\s*&\s*acquire/i, 'Searches catalogs with full IMDb/Steam-style filters & opens download options.', 'Tab'],
  [/^library\s*\(/i, 'Switches to your local & added library view.', 'Tab'],
  [/^films?\s*\+\s*tv\s+diary/i, 'Opens your watched history, notes, scores & ML taste affinities.', 'Diary'],
  [/^roulette|spin\s+couple\s+game/i, 'Picks a fun matching title randomly using your filters & taste data.', 'Random'],
  [/^.*split-screen/i, 'Configures dual-player split-screen layout with OLED & audio routing.', 'Co-Op'],
  [/^sync\s+gamepads/i, 'Re-detects connected Xbox/PlayStation controllers & battery levels.', 'Input'],
  [/^open\s+nucleus\s+co-op/i, 'Launches Nucleus Co-Op for multi-instance local split-screen gaming.', 'Co-Op'],
  [/^\+\s*find\s*&\s*add\s+shows/i, 'Jumps to TV Series Discover to track a new show.', 'Add'],
  [/^my\s+music/i, 'Opens your unified offline, OST & downloaded music library.', 'Tab'],
  [/^search\s*&\s*acquire/i, 'Searches tracks/albums online and downloads directly in chosen quality.', 'Tab'],
  [/^import$/i, 'Imports music playlists/URLs from web apps, files, or streaming links.', 'Tab'],
  [/^new\s+album\s*\/\s*collection/i, 'Creates a custom cross-media collection or playlist.', 'Create'],
  [/^music\s+hub$/i, 'Jumps straight to the Music Hub.', 'Jump'],
  [/^no-seed\s+auto-remove/i, 'Automatically removes completed torrents (keeping files) so nothing seeds.', 'qBit'],
  [/^rescan\s+hardware$/i, 'Re-queries CPU, GPU, RAM, PCIe link, drivers & startup items.', 'Scan'],
  [/^check\s+driver\s+updates$/i, 'Queries Windows Update for newer WHQL driver packages.', 'Drivers'],
  [/^scan\s+core\s+drivers/i, 'Checks Microsoft Update Catalog for core chipset, GPU, audio & LAN drivers.', 'Catalog'],
  [/^download\s*&\s*install\s+all/i, 'Starts downloading and installing all listed driver updates (UAC required).', 'Install'],
  [/^read\s+live\s+asus\s+registers/i, 'Reads live DDC/CI settings directly from the ASUS OLED monitor.', 'DDC/CI'],
  [/^toggle\s+windows\s+hdr$/i, 'Turns Windows HDR output on or off for the active display.', 'HDR'],
  [/^in-game\s+overlays\s*&\s*osds/i, 'Opens overlay & OSD controls (RTSS, Special K, ReShade, Capture).', 'HUD'],
  [/^all\s+connected\s*&\s*past\s+devices/i, 'Jumps to Devices & Input for USB, controller, mouse & keyboard tools.', 'Jump'],
  [/^realtek\s+console$/i, 'Opens the Realtek Audio Console for jack & MultiStream settings.', 'Audio'],
  [/^hesuvi\s+gui$/i, 'Opens HeSuVi to pick virtual 7.1 surround HRTF profiles.', 'Surround'],
  [/^group\s*&\s*mix\s+studio$/i, 'Configure multi-device mirroring groups with per-output gain & delay.', 'Router'],
  [/^all\s+devices\s+mixer/i, 'Shows individual volume, mute & channel format controls per audio device.', 'Mixer'],
  [/^mouse\s*&\s*keyboard\s+tuning$/i, 'Opens DPI, polling rate & low-latency peripheral tuning controls.', 'Input'],
  [/^rescan\s+windows$/i, 'Refreshes connected PnP, USB, HID & XInput devices from Windows.', 'Scan'],
  [/^device\s+manager$/i, 'Opens Windows Device Manager to inspect drivers & hardware IDs.', 'System'],
  [/^game\s+controllers$/i, 'Opens classic Windows joy.cpl controller test & calibration panel.', 'Input'],
  [/^verify\s+after\s+bios$/i, 'Re-checks EXPO/XMP RAM speed, ReBAR/SAM & CPU limits after BIOS changes.', 'Check'],
  [/^open$/i, 'Opens this file, folder, or linked utility.', 'Open'],
  [/^cli\s+folder$/i, 'Opens the folder containing this command-line tool in Explorer.', 'Folder'],
  [/^install\s+all/i, 'Installs all listed missing companion apps or updates.', 'Install'],
  [/^open\s+windows/i, 'Opens the matching Windows Settings page.', 'System'],
  [/^restart\s+audio/i, 'Restarts Windows Audio service to recover stuck outputs.', 'Audio'],
  [/^turn\s+(on|off)/i, 'Switches this hardware or system state immediately.', 'Power'],
  [/^wake\b|^power\s+off/i, 'Controls network power state for the LG OLED TV.', 'TV'],
  [/^347w\s*max\s*oc/i, 'Applies Validated Max OC (2650/2450 MHz, 1165 mV, VRAM 2248 MHz, +20% / 347 W).', 'GPU'],
  [/^260w\s*quiet/i, 'Applies Quiet Efficiency (2500/2300 MHz, 1110 mV, power -8%, quiet fan + Zero-RPM).', 'GPU'],
  [/^amd\s+stock$/i, 'Resets GPU clocks, voltage & power limit back to AMD factory defaults.', 'GPU'],
  [/^steps$/i, 'Shows the exact automated steps this scene runs before launching it.', 'Steps'],
  [/^silent\s*&\s*guides$/i, 'Opens System, Setup & Help to configure notifications, tools & guides.', 'Setup'],
  [/^osd$/i, 'Toggles the ultra-fast OLED Performance Overlay everywhere (Ctrl+Alt+O).', 'Overlay'],
  [/^overlay\s+(on|off)/i, 'Shows or hides the click-through everywhere OLED telemetry overlay (Ctrl+Alt+O).', 'Overlay'],
  [/^full$/i, 'Full OLED overlay mode: hero FPS, AVG/1%/0.1%, P99/spikes, sparkline & HWiNFO64 strip.', 'Mode'],
  [/^compact$/i, 'Compact single-bar overlay mode: FPS, AVG/1%/0.1%, frame-time & key temps.', 'Mode'],
  [/^minimal$/i, 'Minimal corner FPS pill mode: live FPS, 1% Low & frame time only.', 'Mode'],
  [/^import\s+capframex$/i, 'Imports saved CapFrameX JSON captures into the Per-Game Performance Analyzer.', 'Import'],
  [/^gpu\s+tuned$/i, 'Switches GPU immediately to Validated Max OC (347 W) for higher framerates.', 'GPU'],
  [/^gpu\s+quiet$/i, 'Switches GPU to Quiet Efficiency (~260 W) to lower Hot Spot temps & fan noise.', 'GPU'],
  [/^rtss\s+fullscreen\s+mirror$/i, 'Also writes metrics into an RTSS OSD slot for exclusive fullscreen DX11/DX12/Vulkan games.', 'RTSS'],
  [/^(auto-)?diagnose(\s*&\s*fix)?$|^run\s+auto-diagnostics$/i, 'Scans bottleneck, thermals, background apps, WHEA, Adrenalin & PCGamingWiki to build a ranked Undoable fix plan.', 'Auto-Fix'],
  [/^apply(\s+safe)?\s+fix(\s*\(undoable\))?$/i, 'Applies this fix safely, saves previous state + baseline FPS when undoable, and tracks before/after proof.', 'Apply'],
  [/^verify\s+now$/i, 'Compares the latest recorded run against the saved baseline to score IMPROVED, NEUTRAL, or REGRESSED.', 'Verify'],
  [/^close\s+app$/i, 'Sends a polite window-close request (never force-kills) to free RAM and reduce background jitter.', 'Safe'],
  [/^launch\s+hwinfo64$/i, 'Opens HWiNFO64 so you can enable Sensors-only Shared Memory for live CPU/GPU/rail temps & limits.', 'Sensors'],
  [/^alerts\s*\(hud\)$/i, 'Shows quiet real-time overlay warnings if WHEA > 0, Hot Spot >= 98°C, CPU >= 90°C, or stutter storm hits.', 'Alert'],
  [/^alert\s+beep$/i, 'Plays an optional soft system beep alongside live HUD warnings (30s cooldown).', 'Audio'],
  [/^ai\s+fix\s+summary$/i, 'Spawns llama.cpp Vulkan (Qwen3-8B) temporarily on :18080 when no game is running, summarizes fixes, then frees 100% VRAM.', 'Local AI'],
  [/^send$/i, 'Sends your message to the local llama.cpp Vulkan AI model (auto-starts on :18080 when idle).', 'Chat'],
  [/^confirm\s*&\s*run$/i, 'Executes this safe whitelisted app action right now.', 'Run'],
  [/^free\s+vram.*$/i, 'Stops llama-server on :18080 immediately to free 100% of RX 6950 XT VRAM.', 'VRAM'],
  [/^(best|hide)\s+16\s+gb\s+models$/i, 'Compares top Dec 2026 local GGUF upgrades (Gemma 4 26B A4B, Qwen3.8-27B, Qwen3-14B, Qwen4-35B) with HuggingFace links.', 'Models'],
  [/^open\s+huggingface$/i, 'Opens the official HuggingFace GGUF repository in your browser.', 'Web'],
  [/^tools\s*&\s*mcp.*$/i, 'Shows all 22 MCP-compatible whitelisted tools (11 read-only + 11 permission-gated).', 'MCP'],
  [/^install\s+llama\.cpp$/i, 'Opens System → Companion Setup Hub to install llama.cpp Vulkan in 1 click.', 'Setup'],
  [/^use\s+model$/i, 'Selects this downloaded model as your active AI Assistant brain.', 'Model'],
  [/^download\s*\(/i, 'Downloads this GGUF model with auto-resume straight into your local models folder.', 'Download'],
  [/^resume\s*\(/i, 'Resumes the paused GGUF model download right where it stopped.', 'Resume'],
  [/^pause$/i, 'Pauses the active download without losing progress on disk.', 'Pause'],
  [/^\+?\s*new\s+scene|^edit\s+scene/i, 'Opens Visual Scene Studio to customize title, 11-Hue color, icon, visibility, and automated display/audio/GPU steps.', 'Scenes'],
  [/^customize,\s*links,\s*tweaks/i, 'Opens Customization Studio: household profile, TopBar/Home buttons, links, indexers, reversible tweaks, 14 services & clean Friend ZIP.', 'Studio'],
  [/^check\s*\(-whatif\)/i, 'Runs the read-only Check (-WhatIf) script to preview current state without modifying your system.', 'Safe Preview'],
  [/^1-click\s+undo/i, 'Executes the paired rollback script to restore the original system setting cleanly.', 'Undo'],
  [/^build\s+clean\s+friend\s+portable/i, 'Packages a verified self-contained portable .ZIP with zero personal history, paths, cookies, or API keys.', 'Release'],
  [/^(export|import).*friend\s+pack/i, 'Shares or imports sanitized scenes, custom optimizations, dossier links, indexers & party invite (zero private paths or keys).', 'Share'],
  [/^(engine,\s*gpu\s*&\s*prompt|hide\s+engine)/i, 'Configures local llama.cpp vs OpenAI API backend, discrete GPU device, models drive, n_ctx, temperature & system persona.', 'AI Engine'],
  [/^(1-click\s+models|hide\s+models)/i, 'Shows the 7-tier VRAM-matched local GGUF catalog (1.7B iGPU mode up to 32B) with 1-click download, switch, and delete.', 'Models'],
  [/^updates\s*&\s*dlc/i, 'Scans installed DRM-Free, GOG, Epic & Steam games for upstream patches, free official DLCs, and anti-cheat health.', 'Updates'],
  [/^10-foot\s+mode|^tv$/i, 'Opens the 6-domain 10-Foot Couch Console (Continue, Games, Movies, TV Series, Scenes, Watch & Play Together) with gamepad navigation.', 'Couch UI'],
  [/^layout\s*&\s*themes/i, 'Switches Streamlined vs Cockpit mode, Breeze/Linear/OLED/Light themes, TopBar pills, Sidebar order & custom CSS.', 'Layout'],
  [/^(start\s+hosting\s+watch\s+party|together|play\s+with\s+friends)/i, 'Synchronizes Movie/TV mpv playback (<40ms) or connects LAN Relay / Co-Op library matching with friends.', 'Together']
];

const BADGE_RULES = [
  [/^live\b/i, 'Active and receiving real-time data right now.', 'Status'],
  [/^ready$/i, 'Installed and ready to launch.', 'Status'],
  [/^not\s+found$/i, 'Not detected on this PC yet — install or locate it to enable.', 'Missing'],
  [/^needs\s+1-time\s+setup/i, 'One-time configuration required before live tracking works.', 'Setup'],
  [/^new$/i, 'Downloaded or added within the last 7 days.', 'Recent'],
  [/^ok$|^clean$|^healthy$|^in\s+spec$/i, 'Within normal recommended operating range.', 'OK'],
  [/^warn|^outdated|^drift|^warm/i, 'Worth reviewing — slightly outside recommended target.', 'Caution'],
  [/^regressed/i, 'Average FPS dropped compared with the selected baseline capture.', 'Bench'],
  [/^improved/i, 'Average FPS improved compared with the selected baseline capture.', 'Bench'],
  [/^flac$|^wav$|^lossless/i, 'Lossless uncompressed or bit-exact compressed audio.', 'Audio'],
  [/^mp3$|^aac$|^opus$/i, 'Lossy compressed audio (smaller disk footprint).', 'Audio'],
  [/^hdr|^dovi|^dolby/i, 'High Dynamic Range video metadata detected.', 'HDR'],
  [/^4k$|^2160p/i, 'Ultra HD 3840×2160 resolution.', 'Video'],
  [/^steam$/i, 'Managed by the local Steam client.', 'Source'],
  [/^music$/i, 'Music library track, album, or download job.', 'Domain'],
  [/^film$|^movie$/i, 'Movie file, stream, or catalog entry.', 'Domain'],
  [/^tv$/i, 'TV series episode, season, or tracked show.', 'Domain'],
  [/^game$/i, 'PC game entry or launcher item.', 'Domain'],
  [/^http$/i, 'Direct HTTP/HTTPS download job managed by Ultimate Control Center.', 'Source'],
  [/^queued$|^paused$/i, 'Waiting in queue or paused — safe to resume anytime.', 'Queue'],
  [/^downloading$/i, 'Actively transferring right now.', 'Queue'],
  [/^completed$/i, 'Finished downloading and saved to disk.', 'Done'],
  [/^failed$|^error/i, 'Stopped due to an error — hover row or click Retry to inspect.', 'Error'],
  [/^incomplete$/i, 'Missing or partial leftover file detected inside the album folder.', 'Check'],
  [/^update\s+available$/i, 'Pending Steam game update with remaining bytes to download.', 'Steam'],
  [/^347w\s*max\s*oc$/i, 'Validated RX 6950 XT Max OC active (+20% power, 2650/2450 MHz, 1165 mV).', 'GPU'],
  [/^\d+\s*nits$/i, 'Calibrated HDR peak luminance target for this display.', 'HDR'],
  [/^native\s*c#\s*active$/i, 'Local ASP.NET + WebView2 native engine running cleanly.', 'Engine'],
  [/^standby\s*\(0\s*gb/i, 'Local AI server stopped — 100% of 16 GB VRAM free for gaming.', 'AI'],
  [/^smooth\b/i, 'Consistency score 80–100: tight frame pacing, low stutters & healthy thermals.', 'Tier'],
  [/^minor\s+dips\b/i, 'Consistency score 60–79: occasional 1% Low dips or elevated temps — worth tuning.', 'Tier'],
  [/^problematic\b/i, 'Consistency score <60: heavy frame drops, frequent stutters, hot peaks, or WHEA faults.', 'Alert'],
  [/^pending\s*verify$/i, 'Fix applied — play another session (or import a new CapFrameX run) to automatically verify before/after gains.', 'Verify'],
  [/^improved\b/i, 'Latest run outperformed the saved baseline after applying this fix.', 'Win'],
  [/^reverted$/i, 'Previous setting was safely restored.', 'Undo'],
  [/^anti-cheat\s+safe/i, 'Online anti-cheat detected — DLL injectors (DXVK / OptiScaler / Special K) are blocked.', 'Safety'],
  [/^(gpu-bound|cpu\s*\/\s*engine-bound|thermal-limited|power-limited)/i, 'Detected primary hardware or engine bottleneck from telemetry.', 'Cause']
];

const CARD_TITLE_RULES = [
  [/downloads\s*&\s*queue/i, 'Unified live queue for Music, HTTP, qBittorrent, Steam updates & recent media.'],
  [/recently\s+downloaded/i, 'Newest items detected across Movies, TV Series, Games & Music libraries.'],
  [/steam\s+updates\s+available/i, 'Real pending Steam updates (shared-depot HL2 & 0-byte flags filtered out).'],
  [/completed\s*&\s*failed/i, 'Persistent job history stored locally (download-history.json).'],
  [/in-game\s+overlay\s*&\s*per-game/i, 'Fast click-through OLED overlay (Ctrl+Alt+O), RTSS exclusive fullscreen mirror & per-game 1%/0.1% Low stutter analyzer.'],
  [/capframex/i, 'Reads Documents\\CapFrameX\\Captures\\*.json to compare AVG, 1% & 0.1% lows.'],
  [/overclocking,\s*undervolt/i, 'One-click launcher & installer for GPU/CPU tuning, monitoring & stability tools.'],
  [/adrenalin/i, 'Checks AMD driver registry settings against OLED/VRR low-latency recommendations.'],
  [/driver\s+updates/i, 'Scans Windows Update & device health for newer or problematic drivers.'],
  [/bios\s+checklist/i, 'Verifies EXPO/XMP RAM speed, ReBAR/SAM, and safe CPU/GPU tuning status.'],
  [/download\s+locations/i, 'Default folders for Music, Films, TV, Games & Direct Downloads in pc-profile.json.'],
  [/companion\s+setup/i, 'Installs and launches helper apps like FFmpeg, mpv, qBittorrent & utilities.'],
  [/metadata\s*&\s*keys/i, 'Configures API keys and enriches posters, ratings, codecs & BPM/key/mood tags.'],
  [/global\s+shortcuts|hotkeys/i, 'View, add, edit, or test system-wide keyboard shortcuts and conflicts.'],
  [/audio\s+matrix|routing/i, 'Switches solo headsets, desk speakers, or multi-device mirrored outputs.'],
  [/equalizer|hesuvi/i, 'Equalizer APO parametric curves and virtual 7.1 surround processing.'],
  [/display|oled\s+guard/i, 'Display mode switching, calibrated HDR nits & burn-in protection tools.'],
  [/couple\s+lounge|co-op/i, 'Split-screen, dual-headset & shared couch presets for two players.'],
  [/taste|diary|affinities/i, 'Learns from your finished items, scores & notes to refine recommendations.']
];

export function parseTitleText(raw) {
  const s = String(raw || '').trim().replace(/\s+/g, ' ');
  if (!s) return null;
  let tag = '';
  let body = s;
  const kbd = s.match(/\((Ctrl\+[A-Za-z0-9+]+|Alt\+[A-Za-z0-9+]+|F\d{1,2}|Esc|Enter|Back\+L3)\)\s*$/i);
  if (kbd) {
    tag = kbd[1];
    body = s.slice(0, kbd.index).trim();
  }
  const sep = body.match(/^([^—–:|]{2,42})\s+[—–:]\s+(.+)$/);
  if (sep) {
    return { title: sep[1].trim(), desc: sep[2].trim(), tag };
  }
  return { title: body.length > 52 ? `${body.slice(0, 49)}…` : '', desc: body, tag };
}

export function resolveElementTip(el) {
  if (!el || el.nodeType !== 1) return null;

  // 1. Respect dedicated custom tooltip handlers (e.g. Live HWiNFO64 popover)
  if (el.closest('[data-custom-tip], .hw-tip-target, .hw-table-row')) return null;

  // 2. Nearest explicit native title or stashed title or data-tip or aria-label
  const titled = el.closest('[data-tip], [title], [data-ucc-orig-title], [aria-label]');
  if (titled && !titled.closest('[data-custom-tip], .hw-tip-target, .hw-table-row')) {
    const rawTip = (titled.getAttribute('data-tip') || titled.getAttribute('title') || titled.getAttribute('data-ucc-orig-title') || titled.getAttribute('aria-label') || '').trim();
    if (rawTip && rawTip.length >= 2) {
      return { anchor: titled, info: parseTitleText(rawTip), isNativeTitle: titled.hasAttribute('title') || titled.hasAttribute('data-ucc-orig-title') };
    }
  }

  // 3. Sidebar nav tabs (exact match by label)
  const navBtn = el.closest('.nav-btn');
  if (navBtn) {
    const lbl = (navBtn.textContent || '').replace(/\d+/g, '').trim().toLowerCase();
    for (const info of Object.values(NAV_TAB_TIPS)) {
      if (lbl.startsWith(info.title.toLowerCase()) || info.title.toLowerCase().startsWith(lbl.split('\n')[0].trim())) {
        return { anchor: navBtn, info, isNativeTitle: false };
      }
    }
  }

  // 4. Interactive buttons / chips / links / selects (including icon-only SVG buttons!)
  const btn = el.closest('button, a, .chip, select');
  if (btn) {
    const rawTxt = (btn.tagName === 'SELECT' ? (btn.selectedOptions?.[0]?.textContent || '') : (btn.innerText || btn.textContent || '')).replace(/\s+/g, ' ').trim();
    if (!rawTxt) {
      const iconName = btn.querySelector('svg[data-icon]')?.getAttribute('data-icon') || '';
      const ICON_TIPS = {
        'refresh': ['Refresh', 'Re-scans live sensors, statuses, and library data.', 'Refresh'],
        'minus': ['Minimize to Tray', 'Hides window quietly to the Windows System Tray (Ctrl+Shift+Space).', 'Window'],
        'maximize': ['Maximize / Restore', 'Toggles window between maximized fullscreen and desktop window.', 'Window'],
        'x': ['Close', 'Closes or dismisses this panel, modal, or entry.', 'Close'],
        'arrow-left': ['Back', 'Returns to the previous page in navigation history (Alt+Left).', 'Nav'],
        'arrow-right': ['Forward', 'Moves forward in navigation history (Alt+Right).', 'Nav'],
        'arrow-up': ['Move Up', 'Moves this item one position higher in order.', 'Order'],
        'arrow-down': ['Move Down', 'Moves this item one position lower in order.', 'Order'],
        'trash': ['Delete', 'Removes this item safely.', 'Delete'],
        'folder': ['Open Folder', 'Opens this directory directly in Windows Explorer.', 'Folder'],
        'settings': ['Configure & Dossier', 'Opens full per-item optimization, mod, audio & metadata settings.', 'Studio'],
        'sliders': ['Tune & Customize', 'Opens hardware, audio, or layout tuning controls.', 'Tune'],
        'star': ['Favorite', 'Toggles Favorite status for quick filtering and taste ranking.', 'Taste'],
        'tag': ['Collections & Labels', 'Adds or edits custom collections and cross-media tags.', 'Lists'],
        'users': ['Watch & Play Together', 'Opens Friends & Party sync for this title.', 'Together'],
        'bell': ['Test Audio Chime', 'Plays a short stereo verification chime on this output.', 'Audio'],
        'copy': ['Copy', 'Copies text or diagnostics straight to your clipboard.', 'Copy'],
        'info': ['Details & Info', 'Opens detailed dossier and technical inspection.', 'Info']
      };
      if (ICON_TIPS[iconName]) {
        const [t, d, g] = ICON_TIPS[iconName];
        return { anchor: btn, info: { title: t, desc: d, tag: g }, isNativeTitle: false };
      }
    }
    if (rawTxt && rawTxt.length <= 120) {
      for (const [rx, desc, tag] of ACTION_RULES) {
        if (rx.test(rawTxt)) return { anchor: btn, info: { title: rawTxt.length > 44 ? `${rawTxt.slice(0, 41)}…` : rawTxt, desc, tag }, isNativeTitle: false };
      }
      if (btn.tagName === 'SELECT') {
        return { anchor: btn, info: { title: 'Selection', desc: `Current choice: ${rawTxt}. Click to change.`, tag: 'Option' }, isNativeTitle: false };
      }
      // Rich card-style buttons containing a title + description text
      const parts = (btn.innerText || '').split('\n').map(s => s.trim()).filter(Boolean);
      if (parts.length >= 2) {
        return { anchor: btn, info: { title: parts[0].slice(0, 44), desc: parts.slice(1).join(' • ').slice(0, 140), tag: 'Open' }, isNativeTitle: false };
      }
      // Smart contextual fallback using nearest section/card title
      const ctxEl = btn.closest('.card')?.querySelector('.card-title') || document.querySelector('main .section-title, main h1');
      const ctx = (ctxEl?.innerText || '').replace(/\s+/g, ' ').trim().slice(0, 38);
      return { anchor: btn, info: { title: rawTxt.slice(0, 44), desc: ctx ? `Control in ${ctx}. Click to run or toggle.` : 'Click to run, open, or toggle this control.', tag: btn.classList.contains('chip') ? 'Filter' : 'Action' }, isNativeTitle: false };
    }
  }

  // 5. Status badges & pills
  const badge = el.closest('.badge, .tele-pill');
  if (badge) {
    const txt = (badge.innerText || badge.textContent || '').replace(/\s+/g, ' ').trim();
    if (txt && txt.length <= 42) {
      for (const [rx, desc, tag] of BADGE_RULES) {
        if (rx.test(txt)) return { anchor: badge, info: { title: txt, desc, tag }, isNativeTitle: false };
      }
    }
  }

  // 6. Card titles, Stat Tiles & Hardware Synergy Strips
  const statTile = el.closest('.stat-tile, .hw-strip-tile');
  if (statTile && !el.closest('button, input, select, a')) {
    const lines = (statTile.innerText || '').split('\n').map(s => s.trim()).filter(Boolean);
    if (lines.length >= 2) {
      return { anchor: statTile, info: { title: lines[0].slice(0, 44), desc: lines.slice(1).join(' • ').slice(0, 150), tag: 'Metric' }, isNativeTitle: false };
    }
  }

  const ct = el.closest('.card-title, .stat-card, .kpi-card');
  if (ct && !el.closest('button, input, select, a, table')) {
    const txt = (ct.innerText || ct.textContent || '').replace(/\s+/g, ' ').trim();
    for (const [rx, desc] of CARD_TITLE_RULES) {
      if (rx.test(txt)) {
        const short = txt.length > 44 ? `${txt.slice(0, 41)}…` : txt;
        return { anchor: ct, info: { title: short, desc, tag: 'Info' }, isNativeTitle: false };
      }
    }
  }

  // 7. Toggle switches (.switch / .slider-tog inside .setting-row) & Checkbox / range inputs
  const sw = el.closest('label.switch');
  if (sw) {
    const cb = sw.querySelector('input[type="checkbox"]');
    const row = sw.closest('.setting-row');
    const titleTxt = (row?.querySelector('.setting-label')?.innerText || '').replace(/\s+/g, ' ').trim() || 'Toggle Setting';
    const hintTxt = (row?.querySelector('.setting-hint')?.innerText || '').replace(/\s+/g, ' ').trim();
    const stateStr = cb ? (cb.checked ? 'Currently ON — click to turn OFF.' : 'Currently OFF — click to turn ON.') : 'Click to toggle.';
    return {
      anchor: sw,
      info: { title: titleTxt.slice(0, 46), desc: hintTxt ? `${hintTxt} (${stateStr})` : stateStr, tag: cb?.checked ? 'ON' : 'OFF' },
      isNativeTitle: false
    };
  }

  const inp = el.closest('input[type="checkbox"], input[type="radio"], input[type="range"]');
  if (inp) {
    const row = inp.closest('.setting-row, .slider-group');
    const lblText = (inp.closest('label')?.innerText || row?.querySelector('.setting-label, .slider-head')?.innerText || '').replace(/\s+/g, ' ').trim();
    if (lblText) {
      return { anchor: inp, info: { title: lblText.slice(0, 44), desc: inp.type === 'range' ? 'Drag to adjust value.' : 'Click to toggle this option.', tag: inp.type === 'range' ? 'Slider' : 'Toggle' }, isNativeTitle: false };
    }
  }

  return null;
}
