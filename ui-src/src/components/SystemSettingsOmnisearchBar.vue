<script setup>
import { ref, computed } from 'vue';
import { store, navigateToFeature } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  placeholder: {
    type: String,
    default: 'Omnisearch any setting, toggle, API key, hotkey, watcher, companion, or config file…'
  }
});

const emit = defineEmits(['open-checkpoints', 'open-json-inspector']);

const query = ref('');
const focused = ref(false);

const STATIC_SETTINGS_INDEX = [
  // Setup, Companions & Paths (tab-setup)
  { id: 'set_wizard', title: '60-Second Friend & Rig Setup Wizard', category: 'Setup & Companions', keywords: 'first run wizard welcome household folders hardware map', tab: 'tab-setup', subTab: 'companions', action: 'wizard' },
  { id: 'set_companions', title: 'Companion Dependency & Version Matrix (mpv, 7-Zip, FFmpeg, yt-dlp, Ludusavi, RTSS, Equalizer APO)', category: 'Setup & Companions', keywords: 'install winget binary version verify repair mpv ffmpeg ytdlp 7zip rtss whisper voicemeeter sunshine', tab: 'tab-setup', subTab: 'companions' },
  { id: 'set_vaults', title: 'Vault & Download Locations (Games, Movies, TV, Music, Save Backups)', category: 'Setup & Companions', keywords: 'folders paths drives directories library root game vault film series music', tab: 'tab-setup', subTab: 'companions' },
  { id: 'set_pcprofile', title: 'PC Hardware Profile & HDR Peak-Nits Targets (pc-profile.json)', category: 'Setup & Companions', keywords: 'peak nits 1200 800 oled desk tv display label autodetect machine', tab: 'tab-setup', subTab: 'companions' },
  { id: 'set_eq_hdr_pills', title: 'Equalizer APO & All-Engine HDR Peak-Nits Quick-Sync Status', category: 'Setup & Companions', keywords: 'calibration drift dual pink mics renodx mpv target-peak', tab: 'tab-setup', subTab: 'companions' },

  // Connections, API Keys & Cloud (tab-setup -> connections)
  { id: 'con_test_all', title: '1-Click Test All Connections Health Matrix (Latency ms Probe)', category: 'Connections & Keys', keywords: 'ping health check latency reachable qbittorrent jellyfin prowlarr tmdb relay cloud', tab: 'tab-setup', subTab: 'connections' },
  { id: 'con_qbit_jelly', title: 'qBittorrent WebUI & Jellyfin / Plex Local Server Endpoints', category: 'Connections & Keys', keywords: 'localhost 8080 8096 media server torrent client username password', tab: 'tab-setup', subTab: 'connections' },
  { id: 'con_indexers', title: 'Torznab, Prowlarr & Jackett Indexer Sync + BitTorrent Trackers', category: 'Connections & Keys', keywords: '9696 9117 rss yts eztv apibay indexers trackers', tab: 'tab-setup', subTab: 'connections' },
  { id: 'con_subtitles_doh', title: 'OpenSubtitles, SubDL, GitHub Token, Brave Search & DNS-over-HTTPS (DoH)', category: 'Connections & Keys', keywords: 'srt subtitles cuii cloudflare 1.1.1.1 quad9 searxng duckduckgo github rate limit', tab: 'tab-setup', subTab: 'connections' },
  { id: 'con_metadata', title: 'TMDB v3, SteamGridDB & IGDB Artwork / Metadata Providers', category: 'Connections & Keys', keywords: 'posters covers hero banners enrichment cache clear', tab: 'tab-setup', subTab: 'connections' },
  { id: 'con_wave5', title: 'Wave 5 Cloud Perks (7-Provider AI Cascade, Neural TTS/STT, LiveKit SFU, Modal/fal GPU, Unkey, ConfigCat)', category: 'Connections & Keys', keywords: 'cerebras groq openrouter gemini sambanova mistral deepgram cartesia elevenlabs gladia livekit modal fal unkey configcat 1password', tab: 'tab-setup', subTab: 'connections' },
  { id: 'con_wave6_dl', title: 'Open Archive Cinema, Lossless FLAC Radio & Indie Feeds Hub', category: 'Downloads & Media', keywords: 'archive.org public domain flac radio jamendo itch.io rss', tab: 'tab-downloads', subTab: 'open_media' },

  // Portability, Backups & Friend Sharing (tab-setup -> portability)
  { id: 'port_usb', title: 'Zero-Footprint Portable USB / External NVMe Mode & Dual-Library Merge', category: 'Portability & Sharing', keywords: 'portable mode usb ssd external drive volume guid', tab: 'tab-setup', subTab: 'portability' },
  { id: 'port_friendpack', title: 'Selective Friend Pack Exporter & Importer (.ucc-friendpack.json) + Diff Preview', category: 'Portability & Sharing', keywords: 'share scenes tweaks rules links friend pack diff preview import export', tab: 'tab-setup', subTab: 'portability' },
  { id: 'port_clean_zip', title: '1-Click Clean Friend Portable .ZIP Builder & Defender WDSI Bundle', category: 'Portability & Sharing', keywords: 'build zip dist package smartscreen sha256 release friend', tab: 'tab-setup', subTab: 'portability' },
  { id: 'port_blueprint', title: 'Sanitized Zero-Secret Rig Blueprint (.ucc-blueprint.json) & AES-256-GCM Cross-PC Sync', category: 'Portability & Sharing', keywords: 'encrypted sync passphrase saves ludusavi competitive 480hz roster', tab: 'tab-setup', subTab: 'portability' },
  { id: 'port_checkpoints', title: 'Automatic & 1-Click Configuration Checkpoints Vault', category: 'Portability & Sharing', keywords: 'snapshot backup restore config rollback diff checkpoint', tab: 'tab-setup', subTab: 'portability', action: 'checkpoints' },
  { id: 'port_json', title: 'Power-User Live Config JSON Inspector & Schema Validator', category: 'Portability & Sharing', keywords: 'raw json edit validate schema format config files', tab: 'tab-setup', subTab: 'portability', action: 'json' },

  // Customization & Automations (tab-customize)
  { id: 'cus_themes', title: 'Color Themes, Custom CSS Stylesheets & Cockpit / Streamlined UI Mode', category: 'Customization & Themes', keywords: 'breeze dark oled pitch black cyberpunk nord catppuccin css theme streamlined cockpit', tab: 'tab-customize', subTab: 'appearance' },
  { id: 'cus_lang_layout', title: 'UI Language (EN / TR / DE) & Sidebar / TopBar Visibility & Pin Order', category: 'Customization & Themes', keywords: 'english turkish german deutsch türkçe hide tabs reorder sidebar topbar chrome', tab: 'tab-customize', subTab: 'appearance' },
  { id: 'cus_buttons', title: 'TopBar Quick-Action Buttons & Home Utility Belt Launcher Editor', category: 'Customization & Themes', keywords: 'custom buttons quick launchers 11-hue colors home belt', tab: 'tab-customize', subTab: 'appearance' },
  { id: 'cus_profiles', title: 'Multi-Account Household Profiles, Steam Auto-Login & Couple Taste Weights', category: 'Profiles & Sounds', keywords: 'player 1 partner solo couple steam account switch controller preset', tab: 'tab-customize', subTab: 'profiles_sounds' },
  { id: 'cus_sounds', title: '8 Offline Sound Themes, Freesound CC0 Search & Achievement Trophy Pop-Ups', category: 'Profiles & Sounds', keywords: 'ps5 xbox steam chime sound volume offline gog achievements toast corner', tab: 'tab-customize', subTab: 'profiles_sounds' },
  { id: 'cus_hotkeys', title: 'Global Win32 Hotkeys, Sidebar Pinned Shortcuts & Conflict Studio', category: 'Hotkeys & Remote', keywords: 'ctrl+k ctrl+alt+o ctrl+alt+t ctrl+alt+r ctrl+shift+space keybinds shortcuts rebind', tab: 'tab-customize', subTab: 'hotkeys_remote' },
  { id: 'cus_chords', title: 'Couch Controller Chords, Keyboard Volume Wheel & Media Keys', category: 'Hotkeys & Remote', keywords: 'gamepad xbox dualsense back+l3 back+r3 mouse mode mute wheel', tab: 'tab-customize', subTab: 'hotkeys_remote' },
  { id: 'cus_remote_voice', title: 'Mobile Couch Remote PWA (QR / PIN), Hands-Free Voice Copilot & Away Alerts', category: 'Hotkeys & Remote', keywords: 'phone qr wifi lan tailscale whisper voice command discord webhook twilio alert', tab: 'tab-customize', subTab: 'hotkeys_remote' },
  { id: 'cus_services_rules', title: '15 Background Services Matrix & IF -> THEN Automation Rules Builder', category: 'Automations & Tweaks', keywords: 'startup autostart igpu oled burn-in shield autopilot p2p rules trigger action', tab: 'tab-customize', subTab: 'automations' },
  { id: 'cus_tweaks_mods', title: 'Custom Reversible PowerShell/Registry Tweaks & RenoDX/Co-Op Mod Updater', category: 'Automations & Tweaks', keywords: 'whatif undo script gamedvr registry hdr shader mod updates', tab: 'tab-customize', subTab: 'automations' },

  // Diagnostics, Doctor & Rollback (tab-doctor)
  { id: 'doc_master_heal', title: '1-Click Master Heal & Verify Entire System (5-Pillar Sweep)', category: 'Diagnostics & Doctor', keywords: 'heal all verify bist path doctor audio hdr config integrity check', tab: 'tab-doctor', subTab: 'doctor' },
  { id: 'doc_crash_bist', title: '6-Pillar Crash & Root-Cause Doctor, 10-Probe Live BIST & Troubleshooting Workbench', category: 'Diagnostics & Doctor', keywords: 'game crash event log whea bsod quarantined dlls symptom wizard preflight', tab: 'tab-doctor', subTab: 'doctor' },
  { id: 'doc_path_doctor', title: 'Wave 7 Path, Shortcut (.lnk) & NTFS FileId Auto-Healer', category: 'Diagnostics & Doctor', keywords: 'broken shortcuts moved folder drive letter remap ntfs hash', tab: 'tab-doctor', subTab: 'doctor' },
  { id: 'doc_telemetry', title: 'Live UCC Resource Monitor (RAM/CPU/WebView2/Latency) & 15-Watcher Profiler', category: 'Diagnostics & Doctor', keywords: 'memory usage threads handles highqos 1ms timer pause watcher boot time', tab: 'tab-doctor', subTab: 'telemetry' },
  { id: 'doc_rollback', title: 'Unified Undo & Rollback Ledger, 10 Pop-Up Category Toggles & Activity Logs', category: 'Diagnostics & Doctor', keywords: 'undo revert popups mute notifications silence logs history', tab: 'tab-doctor', subTab: 'rollback' },
  { id: 'doc_updater', title: 'In-App Silent Self-Updater & Opt-In Scrubbed Sentry / Honeybadger Telemetry', category: 'Diagnostics & Doctor', keywords: 'check for updates cloudflare portal github sha256 sentry crash reporting', tab: 'tab-doctor', subTab: 'updater' },

  // Storage & Manual
  { id: 'sys_cleanup', title: 'Storage Manager, Deep Bloat Radar & Safe Cache Cleanup', category: 'Storage & Help', keywords: 'disk space free gb shader cache temp duplicates drives', tab: 'tab-cleanup' },
  { id: 'sys_manual', title: 'Interactive Manual, 59-Tool Directory & Pros/Cons Encyclopedia (F1)', category: 'Storage & Help', keywords: 'help documentation guide playbooks tools catalog encyclopedia key simulator', tab: 'tab-manual', subTab: 'directory' }
];

const results = computed(() => {
  const q = query.value.trim().toLowerCase();
  if (!q) return [];
  const tokens = q.split(/\s+/).filter(Boolean);

  const dynamicEntries = [];
  const cust = store.customization?.state;
  if (cust) {
    for (const twk of (cust.customTweaks || [])) {
      dynamicEntries.push({
        id: `twk_${twk.id}`,
        title: `Custom Tweak: ${twk.title}`,
        category: 'Custom Tweaks',
        keywords: `${twk.category || ''} ${twk.description || ''}`,
        tab: 'tab-customize',
        subTab: 'automations'
      });
    }
    for (const rl of (cust.automationRules || [])) {
      dynamicEntries.push({
        id: `rul_${rl.id}`,
        title: `Automation Rule: ${rl.name}`,
        category: 'IF -> THEN Rules',
        keywords: `${rl.triggerType || ''} ${rl.actionType || ''} ${rl.actionValue || ''}`,
        tab: 'tab-customize',
        subTab: 'automations'
      });
    }
  }

  const all = [...STATIC_SETTINGS_INDEX, ...dynamicEntries];
  return all
    .filter(item => {
      const hay = `${item.title} ${item.category} ${item.keywords}`.toLowerCase();
      return tokens.every(tok => hay.includes(tok));
    })
    .slice(0, 14);
});

function pickResult(item) {
  query.value = '';
  focused.value = false;
  if (item.action === 'wizard') {
    store.firstRunWizardOpen = true;
    return;
  }
  if (item.action === 'checkpoints') {
    emit('open-checkpoints');
    return;
  }
  if (item.action === 'json') {
    emit('open-json-inspector');
    return;
  }
  navigateToFeature({ tab: item.tab, subTab: item.subTab });
}
</script>

<template>
  <div class="sys-omni-bar">
    <div class="sys-omni-input-wrap">
      <BreezeIcon name="search" :size="14" style="color:var(--accent);flex-shrink:0;" />
      <input
        v-model="query"
        type="text"
        class="sys-omni-input"
        :placeholder="props.placeholder"
        @focus="focused = true"
        @keydown.escape="query = ''; focused = false"
        @keydown.enter="results.length && pickResult(results[0])"
      />
      <button v-if="query" type="button" class="btn btn-sm btn-amber" style="padding:2px 7px;" @click="query = ''">
        <BreezeIcon name="x" :size="11" /> Clear
      </button>

      <div v-if="query.trim() && (focused || results.length)" class="sys-omni-dropdown">
        <div v-if="!results.length" class="sys-omni-empty">
          No matching System settings found for "{{ query }}" — try keywords like <code>prowlarr</code>, <code>nits</code>, <code>theme</code>, <code>hotkey</code>, <code>checkpoint</code>, or <code>bist</code>.
        </div>
        <button
          v-for="item in results"
          :key="item.id"
          type="button"
          class="sys-omni-row"
          @click="pickResult(item)"
        >
          <div style="min-width:0;flex:1;text-align:left;">
            <div style="font-weight:600;font-size:12.4px;color:var(--text-main);">{{ item.title }}</div>
            <div style="font-size:11px;color:var(--text-muted);">{{ item.category }}</div>
          </div>
          <span class="badge badge-cyan" style="display:inline-flex;align-items:center;gap:4px;flex-shrink:0;">
            Jump <BreezeIcon name="arrow-right" :size="11" />
          </span>
        </button>
      </div>
    </div>

    <div class="btn-row" style="flex-shrink:0;flex-wrap:wrap;">
      <button
        type="button"
        class="btn btn-sm btn-teal"
        title="Automatic &amp; 1-Click Configuration Checkpoints + Visual Before -> After Diff Restore"
        @click="emit('open-checkpoints')"
      >
        <BreezeIcon name="bookmark" :size="13" /> Checkpoints &amp; Diff
      </button>
      <button
        type="button"
        class="btn btn-sm btn-indigo"
        title="Power-User Live Config JSON Inspector &amp; Schema Validator"
        @click="emit('open-json-inspector')"
      >
        <BreezeIcon name="edit" :size="13" /> JSON Config Inspector
      </button>
      <button
        type="button"
        class="btn btn-sm btn-pink"
        title="Launch the 60-Second Friend &amp; Rig Setup Wizard"
        @click="store.firstRunWizardOpen = true"
      >
        <BreezeIcon name="sparkles" :size="13" /> 60s Setup Wizard
      </button>
    </div>
  </div>
</template>

<style scoped>
.sys-omni-bar {
  display: flex;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
  padding: 8px 11px;
  margin-bottom: 12px;
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  border-radius: 10px;
}
.sys-omni-input-wrap {
  position: relative;
  display: flex;
  align-items: center;
  gap: 8px;
  flex: 1;
  min-width: 260px;
}
.sys-omni-input {
  flex: 1;
  background: transparent;
  border: none;
  outline: none;
  color: var(--text-main);
  font-size: 12.6px;
  padding: 3px 0;
}
.sys-omni-dropdown {
  position: absolute;
  top: calc(100% + 8px);
  left: 0;
  right: 0;
  z-index: 1200;
  max-height: 360px;
  overflow-y: auto;
  background: var(--bg-panel, #131722);
  border: 1px solid var(--accent);
  border-radius: 10px;
  box-shadow: 0 14px 36px rgba(0, 0, 0, 0.55);
  padding: 6px;
}
.sys-omni-row {
  width: 100%;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 8px 10px;
  background: transparent;
  border: none;
  border-bottom: 1px solid var(--border-subtle);
  border-radius: 7px;
  cursor: pointer;
  color: inherit;
}
.sys-omni-row:hover {
  background: var(--surface-row);
}
.sys-omni-empty {
  padding: 12px;
  font-size: 12px;
  color: var(--text-muted);
}
</style>
