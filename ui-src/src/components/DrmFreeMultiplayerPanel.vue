<script setup>
import { ref, reactive, computed, onMounted, onUnmounted } from 'vue';
import { store, api, notify, openExternalUrl } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  defaultTab: { type: String, default: 'backends' } // backends | servers | quick-lobby
});

const activeSubTab = ref(props.defaultTab || 'backends');
const busy = ref(false);
const busyId = ref('');
const mp = ref(null);
const utProbeReport = ref(null);
const peacockPingStatus = ref(null);
let pollTimer = null;

async function pingPeacockLive() {
  try {
    const r = await api('/api/multiplayer/peacock/status');
    peacockPingStatus.value = r;
    if (r) {
      notify(r.message || `Peacock Status: ${r.running ? `LIVE on 127.0.0.1:${r.port || 3000} (PID ${r.pid || 'active'})` : 'Standby'}`, r.ok === false);
    }
  } catch (err) {
    notify(`Peacock ping failed: ${err?.message || err}`, true);
  }
}

// Peacock options form
const peacockOpts = reactive({
  elusivesAreShown: false,
  legacyElusivesEnableSaving: false,
  enableMasteryProgression: true,
  gameplayUnlockAllShortcuts: false,
  gameplayUnlockAllFreelancerMasteries: false,
  getDefaultSuits: true,
  leaderboards: true,
  overrideFrameworkChecks: false,
  liveSplit: false
});
const peacockOptsLoaded = ref(false);

// Shared Party Co-Op Password
const sharedPassword = ref('uccparty');

// Per-server custom port overrides
const serverPorts = reactive({});

// Add Custom Community Backend form
const showAddBackend = ref(false);
const customBackendForm = reactive({
  name: '',
  gameMatchPattern: '',
  category: 'Live-Event & Server Replacement',
  gitHubRepo: '',
  assetRegex: '\\.zip$',
  installSubfolder: '',
  websiteUrl: '',
  description: '',
  defaultPort: 27015
});

// Add Custom Dedicated Server / Direct-IP Profile form
const showAddServer = ref(false);
const customServerForm = reactive({
  gameName: '',
  displayLabel: '',
  serverExePath: '',
  serverArgs: '',
  defaultPort: 27015,
  protocol: 'udp',
  clientExePath: '',
  clientJoinArgsTemplate: '+connect {ip}:{port}',
  joinInstructions: ''
});

// Quick Announce Any DRM-Free Game Lobby
const quickLobby = reactive({
  gameId: '',
  customGameName: '',
  port: 27015,
  protocol: 'udp',
  password: '',
  joinArgsTemplate: ''
});

const installedGames = computed(() =>
  (store.games || [])
    .filter(g => g.isInstalled !== false)
    .slice()
    .sort((a, b) => String(a.name || '').localeCompare(String(b.name || '')))
);

function syncPeacockOptsFromState(opts) {
  if (!opts) return;
  const toBool = (v, defVal) => v === undefined ? defVal : String(v).toLowerCase() === 'true';
  peacockOpts.elusivesAreShown = toBool(opts.elusivesAreShown, false);
  peacockOpts.legacyElusivesEnableSaving = toBool(opts.legacyElusivesEnableSaving, false);
  peacockOpts.enableMasteryProgression = toBool(opts.enableMasteryProgression, true);
  peacockOpts.gameplayUnlockAllShortcuts = toBool(opts.gameplayUnlockAllShortcuts, false);
  peacockOpts.gameplayUnlockAllFreelancerMasteries = toBool(opts.gameplayUnlockAllFreelancerMasteries, false);
  peacockOpts.getDefaultSuits = toBool(opts.getDefaultSuits, true);
  peacockOpts.leaderboards = toBool(opts.leaderboards, true);
  peacockOpts.overrideFrameworkChecks = toBool(opts.overrideFrameworkChecks, false);
  peacockOpts.liveSplit = toBool(opts.liveSplit, false);
  peacockOptsLoaded.value = true;
}

async function loadMpDashboard(refreshUpstream = false) {
  if (refreshUpstream) busy.value = true;
  try {
    const r = await api(`/api/multiplayer/dashboard?refresh=${refreshUpstream ? '1' : '0'}`);
    if (r?.ok) {
      mp.value = r;
      if (r.sharedCoopPassword && !busy.value) sharedPassword.value = r.sharedCoopPassword;
      if (r.peacock?.options && (!peacockOptsLoaded.value || refreshUpstream)) {
        syncPeacockOptsFromState(r.peacock.options);
      }
      for (const s of (r.dedicatedServers || [])) {
        if (!serverPorts[s.id]) serverPorts[s.id] = s.defaultPort || 27015;
      }
    }
  } catch {} finally {
    if (refreshUpstream) busy.value = false;
  }
}

async function updateOrInstallPeacock() {
  busy.value = true;
  busyId.value = 'peacock-update';
  try {
    notify('Downloading & updating official Peacock from GitHub (preserving userdata, contracts & options.ini)…');
    const r = await api('/api/multiplayer/peacock/update', {});
    notify(r?.message || 'Peacock update completed.', !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
    busyId.value = '';
  }
}

async function togglePeacockServer(start) {
  busy.value = true;
  busyId.value = 'peacock-srv';
  try {
    const r = await api(start ? '/api/multiplayer/peacock/start' : '/api/multiplayer/peacock/stop', {});
    notify(r?.message || (start ? 'Started Peacock Server.' : 'Stopped Peacock Server.'), !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
    busyId.value = '';
  }
}

async function launchHitmanPeacock(launchGame) {
  busy.value = true;
  busyId.value = 'peacock-launch';
  try {
    const r = await api('/api/multiplayer/peacock/launch', { launchGame });
    notify(r?.message || 'Launched Peacock.', !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
    busyId.value = '';
  }
}

async function savePeacockOptions() {
  busy.value = true;
  try {
    const r = await api('/api/multiplayer/peacock/options', { options: { ...peacockOpts } });
    notify(r?.message || 'Saved Peacock options.ini!', !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
  }
}

async function togglePeacockPlugin(pl) {
  const r = await api('/api/multiplayer/peacock/plugin-toggle', {
    fileName: pl.fileName,
    enabled: !pl.enabled
  });
  notify(r?.message || 'Updated Peacock plugin.', !r?.ok);
  await loadMpDashboard(false);
}

async function toggleAllPeacockPlugins(enabled) {
  busy.value = true;
  try {
    const r = await api('/api/multiplayer/peacock/plugins-all', { enabled });
    notify(r?.message || (enabled ? 'Enabled all Peacock plugins.' : 'Disabled all Peacock plugins.'), !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
  }
}

async function updateAllCommunityBackends() {
  busy.value = true;
  busyId.value = 'update-all-backends';
  try {
    notify('Updating all installed community multiplayer backends from GitHub…');
    const r = await api('/api/multiplayer/backends/update-all', {});
    notify(r?.message || 'Batch backend update complete.', !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
    busyId.value = '';
  }
}

async function stopAllRunningServers() {
  busy.value = true;
  busyId.value = 'stop-all-servers';
  try {
    const r = await api('/api/multiplayer/servers/stop-all', {});
    notify(r?.message || 'Stopped all running dedicated servers.', !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
    busyId.value = '';
  }
}

async function openLocalDir(dir) {
  if (!dir) return;
  await api('/api/setup/open-dir', { dir });
}

async function installCommunityBackend(b) {
  busy.value = true;
  busyId.value = b.id;
  try {
    notify(`Installing / updating ${b.name} from GitHub…`);
    const r = await api('/api/multiplayer/backends/install', { backendId: b.id });
    notify(r?.message || 'Backend updated.', !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
    busyId.value = '';
  }
}

async function patchUt2004Master(gameDir = '') {
  busy.value = true;
  busyId.value = 'ut2004-master';
  try {
    const r = await api('/api/multiplayer/master-revival/ut2004', { gameDir });
    utProbeReport.value = r;
    notify(r?.message || 'Patched UT2004 Master Servers!', !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
    busyId.value = '';
  }
}

async function syncCoopPassword() {
  busy.value = true;
  try {
    const r = await api('/api/multiplayer/coop-password/sync', { password: sharedPassword.value });
    notify(r?.message || 'Synced Co-Op password!', !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
  }
}

async function saveCustomBackend() {
  const r = await api('/api/multiplayer/backends/save-custom', { ...customBackendForm });
  notify(r?.message || 'Saved custom community backend.', !r?.ok);
  if (r?.ok) {
    showAddBackend.value = false;
    customBackendForm.name = '';
    customBackendForm.gameMatchPattern = '';
    customBackendForm.gitHubRepo = '';
    await loadMpDashboard(false);
  }
}

async function deleteCustomBackend(id) {
  const r = await api('/api/multiplayer/backends/delete-custom', { id });
  notify(r?.message || 'Removed custom backend.', !r?.ok);
  await loadMpDashboard(false);
}

async function startServer(srv) {
  busy.value = true;
  busyId.value = srv.id;
  try {
    const port = Number(serverPorts[srv.id] || srv.defaultPort || 27015);
    const r = await api('/api/multiplayer/servers/start', {
      profileId: srv.id,
      port,
      password: sharedPassword.value,
      announceToParty: true
    });
    notify(r?.message || `Started ${srv.gameName} server!`, !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
    busyId.value = '';
  }
}

async function stopServer(srv) {
  busy.value = true;
  busyId.value = srv.id;
  try {
    const r = await api('/api/multiplayer/servers/stop', { profileId: srv.id });
    notify(r?.message || `Stopped ${srv.gameName} server.`, !r?.ok);
    await loadMpDashboard(false);
  } finally {
    busy.value = false;
    busyId.value = '';
  }
}

async function saveCustomServer() {
  const r = await api('/api/multiplayer/servers/save-custom', { ...customServerForm });
  notify(r?.message || 'Saved custom server profile.', !r?.ok);
  if (r?.ok) {
    showAddServer.value = false;
    customServerForm.gameName = '';
    customServerForm.serverExePath = '';
    await loadMpDashboard(false);
  }
}

async function deleteCustomServer(id) {
  const r = await api('/api/multiplayer/servers/delete-custom', { id });
  notify(r?.message || 'Deleted custom server profile.', !r?.ok);
  await loadMpDashboard(false);
}

async function announceQuickLobby() {
  const g = installedGames.value.find(x => x.id === quickLobby.gameId);
  const name = g?.name || quickLobby.customGameName.trim();
  if (!name) {
    notify('Pick an installed game or enter a game title first.', true);
    return;
  }
  const r = await api('/api/multiplayer/lobby/announce', {
    gameId: g?.id || '',
    gameName: name,
    port: Number(quickLobby.port || 27015),
    protocol: quickLobby.protocol,
    password: quickLobby.password || sharedPassword.value,
    joinArgsTemplate: quickLobby.joinArgsTemplate
  });
  notify(r?.message || 'Announced lobby to Friends & Party Room!', !r?.ok);
  await loadMpDashboard(false);
}

async function clearLobby() {
  const r = await api('/api/multiplayer/lobby/clear', {});
  notify(r?.message || 'Closed active lobby.');
  await loadMpDashboard(false);
}

async function joinActiveLobby(dryRun = false) {
  const r = await api('/api/multiplayer/lobby/join', { dryRun });
  if (r?.targetEndpoint) {
    try { await navigator.clipboard.writeText(r.targetEndpoint); } catch {}
  }
  notify(r?.message || 'Joined lobby.', !r?.ok);
}

async function pickExeForServer(field) {
  const r = await api('/api/playnite-parity/pick-file', {
    title: 'Select Server or Game Executable (.exe)',
    filter: 'Executable Files (*.exe;*.bat;*.cmd)|*.exe;*.bat;*.cmd|All Files (*.*)|*.*'
  });
  if (r?.ok && r.path) customServerForm[field] = r.path;
}

onMounted(async () => {
  await loadMpDashboard(false);
  pollTimer = setInterval(() => {
    if (!busy.value) loadMpDashboard(false);
  }, 4000);
});

onUnmounted(() => {
  if (pollTimer) clearInterval(pollTimer);
});
</script>

<template>
  <div class="mp-hub">
    <!-- ACTIVE MULTIPLAYER LOBBY BANNER -->
    <div v-if="mp?.activeLobby?.active" class="card accent-emerald" style="margin-bottom:12px;">
      <div class="card-title" style="flex-wrap:wrap;gap:8px;">
        <span>
          LIVE MULTIPLAYER SERVER / LOBBY: <strong>{{ mp.activeLobby.gameName }}</strong>
          <span class="badge badge-emerald" style="margin-left:6px;">{{ mp.activeLobby.hostIp }}:{{ mp.activeLobby.port }} ({{ mp.activeLobby.protocol?.toUpperCase() }})</span>
          <span v-if="mp.activeLobby.dedicatedServerRunning" class="badge badge-cyan" style="margin-left:6px;">Dedicated Server Running</span>
        </span>
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" @click="joinActiveLobby(false)">
            <BreezeIcon name="play" :size="12" /> 1-Click Direct Join &amp; Copy IP
          </button>
          <button class="btn btn-sm btn-rose" @click="clearLobby">Close Lobby</button>
        </div>
      </div>
      <div style="font-size:11.5px;color:var(--text-muted);margin-top:4px;">
        Host: <strong>{{ mp.activeLobby.hostNickname }}</strong>
        <span v-if="mp.activeLobby.sessionPassword"> • Password: <code>{{ mp.activeLobby.sessionPassword }}</code></span>
        <span v-if="mp.activeLobby.joinInstructions"> • {{ mp.activeLobby.joinInstructions }}</span>
      </div>
    </div>

    <!-- SUB-NAVIGATION -->
    <div class="card accent-teal" style="margin-bottom:12px;padding:10px 14px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-gold" :class="activeSubTab === 'backends' ? 'tab-active' : 'tab-idle'" @click="activeSubTab = 'backends'">
            1. Hitman Peacock, Live Events &amp; Community Master Servers ({{ (mp?.communityBackends || []).length }})
          </button>
          <button class="btn btn-sm btn-emerald" :class="activeSubTab === 'servers' ? 'tab-active' : 'tab-idle'" @click="activeSubTab = 'servers'">
            2. Self-Hosted Dedicated Servers ({{ (mp?.dedicatedServers || []).length }})
          </button>
          <button class="btn btn-sm btn-pink" :class="activeSubTab === 'quick-lobby' ? 'tab-active' : 'tab-idle'" @click="activeSubTab = 'quick-lobby'">
            3. Direct-IP Lobby Broadcaster &amp; Co-Op Password Sync
          </button>
        </div>
        <button class="btn btn-sm btn-cyan" :disabled="busy" @click="loadMpDashboard(true)">
          {{ busy && !busyId ? 'Checking GitHub Releases…' : 'Check Latest Backend & Event Updates' }}
        </button>
      </div>
    </div>

    <!-- ======================================================================= -->
    <!-- TAB 1: HITMAN PEACOCK STUDIO + UNIVERSAL COMMUNITY BACKENDS             -->
    <!-- ======================================================================= -->
    <div v-if="activeSubTab === 'backends'">
      <!-- HITMAN PEACOCK LIVE-EVENT & SPECIAL-EVENTS STUDIO -->
      <div class="card accent-gold" style="margin-bottom:14px;">
        <div class="card-title" style="flex-wrap:wrap;gap:8px;">
          <span>
            HITMAN World of Assassination — The Peacock Project (Self-Hosted Live Events, Elusive Targets, Freelancer &amp; Ghost Mode)
          </span>
          <div class="btn-row" style="flex-wrap:wrap;">
            <span class="badge" :class="mp?.peacock?.running ? 'badge-emerald' : 'badge-indigo'">
              {{ mp?.peacock?.running ? `LIVE on 127.0.0.1:${mp.peacock.port} (PID ${mp.peacock.pid})` : 'Server Standby' }}
            </span>
            <span class="badge" :class="mp?.peacock?.updateAvailable ? 'badge-amber' : 'badge-emerald'">
              Installed: {{ mp?.peacock?.installedVersion || 'Checking…' }}
              <template v-if="mp?.peacock?.latestVersion"> • Latest: {{ mp.peacock.latestVersion }}</template>
            </span>
          </div>
        </div>

        <div class="card-sub" style="margin-bottom:10px;">
          Runs the complete HITMAN live-service backend locally on your PC: unlocks all past &amp; seasonal Elusive Targets, {{ mp?.peacock?.escalationGroups || 163 }}+ Escalation Groups, Freelancer safehouse progression, custom contracts, and server plugins. Updating preserves all <code>userdata\</code> profiles, <code>contractSessions\</code>, <code>plugins\</code> &amp; <code>options.ini</code>!
        </div>

        <div class="btn-row" style="flex-wrap:wrap;margin-bottom:12px;">
          <button
            v-if="!mp?.peacock?.running"
            class="btn btn-sm btn-emerald"
            :disabled="busy || !mp?.peacock?.peacockInstalled"
            @click="togglePeacockServer(true)"
          >
            Start Peacock Local Server
          </button>
          <button
            v-else
            class="btn btn-sm btn-rose"
            :disabled="busy"
            @click="togglePeacockServer(false)"
          >
            Stop Peacock Server
          </button>

          <button
            class="btn btn-sm btn-gold"
            :disabled="busy || !mp?.peacock?.peacockInstalled"
            @click="launchHitmanPeacock(true)"
          >
            Start Peacock + Patcher + Launch Hitman
          </button>
          <button
            class="btn btn-sm btn-cyan"
            :disabled="busy || !mp?.peacock?.peacockInstalled"
            @click="launchHitmanPeacock(false)"
          >
            Start Server + PeacockPatcher Only
          </button>

          <button
            class="btn btn-sm"
            :class="mp?.peacock?.updateAvailable ? 'btn-amber' : 'btn-teal'"
            :disabled="busy"
            @click="updateOrInstallPeacock"
          >
            {{ busyId === 'peacock-update'
              ? 'Updating Peacock Safely…'
              : (mp?.peacock?.updateAvailable
                ? `1-Click Update Peacock to ${mp?.peacock?.latestVersion || 'Latest'} (Keeps Saves & Unlocks)`
                : 'Re-Verify / Reinstall Latest Peacock') }}
          </button>

          <button
            v-if="mp?.peacock?.peacockDir"
            class="btn btn-sm btn-sky"
            @click="openLocalDir(mp.peacock.peacockDir)"
          >
            Open Peacock Folder
          </button>
          <button
            class="btn btn-sm btn-indigo"
            :disabled="busy"
            @click="pingPeacockLive"
            title="Live probe GET /api/multiplayer/peacock/status"
          >
            Ping Peacock Status
          </button>
          <span v-if="peacockPingStatus" class="badge" :class="peacockPingStatus.running ? 'badge-emerald' : 'badge-cyan'">
            Ping: {{ peacockPingStatus.running ? `LIVE :${peacockPingStatus.port || 3000}` : 'Standby' }}
          </span>
        </div>

        <!-- Peacock Special Events & Gameplay Options -->
        <div v-if="mp?.peacock?.peacockInstalled" class="card" style="background:var(--surface-row);padding:10px 12px;margin-bottom:10px;">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
            <strong style="font-size:12px;color:var(--text-gold);">
              Peacock Special Events, Elusive Targets &amp; Progression Controls (<code>options.ini</code> • {{ mp.peacock.userProfilesCount }} Profile(s), {{ mp.peacock.savedContractsCount }} Saved Session(s))
            </strong>
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="savePeacockOptions">
              Save Peacock Event Settings
            </button>
          </div>
          <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(275px,1fr));gap:6px;font-size:11.8px;">
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="peacockOpts.elusivesAreShown" />
              <span>Show Elusive Targets in Instinct (Practice Mode)</span>
            </label>
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="peacockOpts.legacyElusivesEnableSaving" />
              <span>Allow Mid-Mission Saving in Elusive Targets</span>
            </label>
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="peacockOpts.enableMasteryProgression" />
              <span>Authentic Mastery XP Progression (Uncheck = Unlock All Now)</span>
            </label>
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="peacockOpts.gameplayUnlockAllShortcuts" />
              <span>Unlock All Map Ladder &amp; Door Shortcuts</span>
            </label>
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="peacockOpts.gameplayUnlockAllFreelancerMasteries" />
              <span>Unlock All Freelancer Safehouse Masteries</span>
            </label>
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="peacockOpts.getDefaultSuits" />
              <span>Grant All Default Starting Suits</span>
            </label>
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="peacockOpts.overrideFrameworkChecks" />
              <span>Allow Simple Mod Framework &amp; Ghost Mode Mods</span>
            </label>
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="peacockOpts.leaderboards" />
              <span>Enable Peacock Community Leaderboards</span>
            </label>
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="peacockOpts.liveSplit" />
              <span>Enable LiveSplit Auto-Splitter Integration</span>
            </label>
          </div>
        </div>

        <!-- Peacock Plugins & Live Server Log -->
        <div v-if="mp?.peacock?.plugins?.length" style="margin-bottom:8px;">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
            <strong style="font-size:11.5px;color:var(--text-lime);">Installed Peacock Server Plugins ({{ mp.peacock.plugins.length }}):</strong>
            <div class="btn-row">
              <button class="btn btn-sm btn-emerald" :disabled="busy" @click="toggleAllPeacockPlugins(true)">Enable All Plugins</button>
              <button class="btn btn-sm btn-amber" :disabled="busy" @click="toggleAllPeacockPlugins(false)">Disable All Plugins</button>
            </div>
          </div>
          <div class="btn-row" style="margin-top:5px;flex-wrap:wrap;">
            <button
              v-for="pl in mp.peacock.plugins"
              :key="pl.fileName"
              class="btn btn-sm"
              :class="pl.enabled ? 'btn-lime' : 'btn-amber'"
              @click="togglePeacockPlugin(pl)"
            >
              {{ pl.fileName }} ({{ pl.enabled ? 'ON' : 'OFF' }})
            </button>
          </div>
        </div>

        <pre v-if="mp?.peacock?.recentLogs?.length" class="srv-console">{{ mp.peacock.recentLogs.join('\n') }}</pre>
      </div>

      <!-- ALL OTHER GAMES: COMMUNITY LIVE-EVENT BACKENDS, MULTIPLAYER MODS & MASTER SERVERS -->
      <div class="card accent-cyan">
        <div class="card-title" style="flex-wrap:wrap;gap:8px;">
          <span>Universal Community Multiplayer Backends, Live Events &amp; Master-Server Revivals (All Games)</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="updateAllCommunityBackends">
              {{ busyId === 'update-all-backends' ? 'Updating All…' : 'Update All Installed Backends' }}
            </button>
            <button class="btn btn-sm btn-lime" @click="showAddBackend = !showAddBackend">
              {{ showAddBackend ? 'Close Custom Form' : '+ Add Custom Game Backend' }}
            </button>
          </div>
        </div>

        <!-- Add Custom Backend Form -->
        <div v-if="showAddBackend" class="card accent-lime" style="margin:10px 0;">
          <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(220px,1fr));gap:8px;">
            <input class="input" v-model="customBackendForm.name" placeholder="Backend Name (e.g. Kyber Battlefront II)" />
            <input class="input" v-model="customBackendForm.gameMatchPattern" placeholder="Game Title Regex (e.g. battlefront\s*ii)" />
            <input class="input" v-model="customBackendForm.gitHubRepo" placeholder="GitHub Repo owner/repo (optional)" />
            <input class="input" v-model="customBackendForm.assetRegex" placeholder="Release Asset Regex (e.g. \.zip$)" />
            <input class="input" v-model="customBackendForm.installSubfolder" placeholder="Install Subfolder (optional)" />
            <input class="input" type="number" v-model.number="customBackendForm.defaultPort" placeholder="Default Port" />
          </div>
          <div class="btn-row" style="margin-top:8px;">
            <input class="input" v-model="customBackendForm.description" placeholder="Short description of events/multiplayer features..." style="flex:1;" />
            <button class="btn btn-sm btn-emerald" @click="saveCustomBackend">Save Custom Backend</button>
          </div>
        </div>

        <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(335px,1fr));gap:10px;margin-top:10px;">
          <div
            v-for="b in (mp?.communityBackends || [])"
            :key="b.id"
            style="background:var(--surface-row);border:1px solid var(--border);border-radius:9px;padding:10px 12px;display:flex;flex-direction:column;justify-content:space-between;gap:8px;"
          >
            <div>
              <div style="display:flex;justify-content:space-between;align-items:flex-start;gap:6px;">
                <strong style="font-size:13px;">{{ b.name }}</strong>
                <span class="badge" :class="b.gameInstalled ? (b.backendInstalled ? 'badge-emerald' : 'badge-amber') : 'badge-indigo'">
                  {{ b.gameInstalled ? (b.backendInstalled ? 'Active' : 'Ready to Setup') : 'Catalog' }}
                </span>
              </div>
              <div style="font-size:11px;color:var(--text-cyan);margin-top:3px;">
                {{ b.category }}
                <template v-if="b.matchedGameName"> • Matched: <strong>{{ b.matchedGameName }}</strong></template>
                <template v-if="b.latestTag"> • Latest GitHub: <strong>{{ b.latestTag }}</strong></template>
              </div>
              <div style="font-size:11.3px;color:var(--text-muted);margin-top:5px;line-height:1.4;">{{ b.description }}</div>
              <div v-if="b.gameInstalled" style="font-size:11px;color:var(--text-emerald);margin-top:4px;">
                Status: {{ b.installedNote }}
              </div>
            </div>

            <div class="btn-row" style="flex-wrap:wrap;">
              <button
                v-if="b.canAutoInstallFromGitHub"
                class="btn btn-sm btn-emerald"
                :disabled="busy"
                @click="installCommunityBackend(b)"
              >
                {{ busyId === b.id ? 'Installing…' : (b.backendInstalled ? `Update (${b.latestTag || 'GitHub'})` : `1-Click Install (${b.latestTag || 'GitHub'})`) }}
              </button>
              <button
                v-if="b.canPatchMasterServer"
                class="btn btn-sm btn-teal"
                :disabled="busy"
                @click="patchUt2004Master(b.matchedDir)"
              >
                1-Click Patch Master Servers &amp; LAN
              </button>
              <button
                v-if="b.canSyncCoopPassword"
                class="btn btn-sm btn-pink"
                :disabled="busy"
                @click="syncCoopPassword"
              >
                Sync Party Password
              </button>
              <button v-if="b.matchedDir" class="btn btn-sm btn-sky" @click="openLocalDir(b.matchedDir)">Folder</button>
              <button v-if="b.websiteUrl" class="btn btn-sm btn-indigo" @click="openExternalUrl(b.websiteUrl)">Docs</button>
              <button v-if="b.isCustom" class="btn btn-sm btn-rose" @click="deleteCustomBackend(b.id)">Remove</button>
            </div>
          </div>
        </div>

        <!-- UT2004 Master Server Live TCP Probe Results -->
        <div v-if="utProbeReport?.ok" class="card accent-teal" style="margin-top:12px;padding:10px 12px;">
          <strong style="font-size:12px;">UT2004 Community Master-Server Reachability Probe:</strong>
          <div class="btn-row" style="margin-top:6px;flex-wrap:wrap;">
            <span
              v-for="p in (utProbeReport.masterProbes || [])"
              :key="p.host"
              class="badge"
              :class="p.reachable ? 'badge-emerald' : 'badge-amber'"
            >
              {{ p.host }}:{{ p.port }} — {{ p.reachable ? `ONLINE (${p.latencyMs} ms)` : 'Unreachable' }}
            </span>
          </div>
        </div>
      </div>
    </div>

    <!-- ======================================================================= -->
    <!-- TAB 2: SELF-HOSTED DEDICATED SERVERS (AUTO-DETECTED + CUSTOM)           -->
    <!-- ======================================================================= -->
    <div v-else-if="activeSubTab === 'servers'">
      <div class="card accent-emerald">
        <div class="card-title" style="flex-wrap:wrap;gap:8px;">
          <span>Self-Hosted DRM-Free &amp; Local Dedicated Servers (Auto-Publishes Live Join Button to Friends &amp; Party!)</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-rose" :disabled="busy" @click="stopAllRunningServers">
              {{ busyId === 'stop-all-servers' ? 'Stopping All…' : 'Stop All Running Servers' }}
            </button>
            <button class="btn btn-sm btn-lime" @click="showAddServer = !showAddServer">
              {{ showAddServer ? 'Close Custom Server Form' : '+ Add Custom Game Server' }}
            </button>
          </div>
        </div>

        <div v-if="showAddServer" class="card accent-lime" style="margin:10px 0;">
          <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(230px,1fr));gap:8px;">
            <input class="input" v-model="customServerForm.gameName" placeholder="Game Name (e.g. Terraria / Valheim)" />
            <input class="input" v-model="customServerForm.displayLabel" placeholder="Server Label" />
            <div class="btn-row">
              <input class="input" v-model="customServerForm.serverExePath" placeholder="Server .exe path (blank = lobby only)" style="flex:1;" />
              <button class="btn btn-sm btn-sky" @click="pickExeForServer('serverExePath')">Pick</button>
            </div>
            <input class="input" v-model="customServerForm.serverArgs" placeholder="Server CLI Args (use {port}, {password})" />
            <input class="input" type="number" v-model.number="customServerForm.defaultPort" placeholder="Port (e.g. 7777)" />
            <div class="btn-row">
              <input class="input" v-model="customServerForm.clientExePath" placeholder="Client Game .exe path" style="flex:1;" />
              <button class="btn btn-sm btn-sky" @click="pickExeForServer('clientExePath')">Pick</button>
            </div>
            <input class="input" v-model="customServerForm.clientJoinArgsTemplate" placeholder="Client Direct-Join Args (e.g. +connect {ip}:{port})" />
            <input class="input" v-model="customServerForm.joinInstructions" placeholder="Friend Join Hint" />
          </div>
          <div class="btn-row" style="margin-top:8px;">
            <button class="btn btn-sm btn-emerald" @click="saveCustomServer">Save Dedicated Server Profile</button>
          </div>
        </div>

        <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(350px,1fr));gap:10px;margin-top:10px;">
          <div
            v-for="s in (mp?.dedicatedServers || [])"
            :key="s.id"
            style="background:var(--surface-row);border:1px solid var(--border);border-radius:9px;padding:10px 12px;display:flex;flex-direction:column;gap:7px;"
          >
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
              <strong style="font-size:13.5px;">{{ s.gameName }}</strong>
              <span class="badge" :class="s.running ? 'badge-emerald' : 'badge-cyan'">
                {{ s.running ? `HOSTING :${s.defaultPort} (PID ${s.pid})` : `${s.protocol?.toUpperCase()} :${s.defaultPort}` }}
              </span>
            </div>
            <div style="font-size:11.5px;color:var(--text-teal);">{{ s.displayLabel }}</div>
            <div style="font-size:11px;color:var(--text-muted);">{{ s.joinInstructions }}</div>

            <div class="btn-row" style="flex-wrap:wrap;margin-top:4px;">
              <input
                class="input"
                type="number"
                v-model.number="serverPorts[s.id]"
                style="width:86px;padding:3px 7px;font-size:11.5px;"
                :disabled="s.running"
                title="Server Port"
              />
              <button
                v-if="!s.running"
                class="btn btn-sm btn-emerald"
                :disabled="busy"
                @click="startServer(s)"
              >
                {{ busyId === s.id ? 'Starting Server…' : 'Host Server & Announce to Friends' }}
              </button>
              <button
                v-else
                class="btn btn-sm btn-rose"
                :disabled="busy"
                @click="stopServer(s)"
              >
                Stop Server
              </button>
              <button v-if="s.installDir" class="btn btn-sm btn-sky" @click="openLocalDir(s.installDir)">Folder</button>
              <button v-if="!s.isBuiltIn" class="btn btn-sm btn-rose" @click="deleteCustomServer(s.id)">Delete</button>
            </div>

            <pre v-if="s.recentLogs?.length" class="srv-console">{{ s.recentLogs.join('\n') }}</pre>
          </div>
        </div>
      </div>
    </div>

    <!-- ======================================================================= -->
    <!-- TAB 3: DIRECT-IP LOBBY BROADCASTER & CO-OP PASSWORD SYNC                -->
    <!-- ======================================================================= -->
    <div v-else>
      <div class="grid-2">
        <div class="card accent-pink">
          <div class="card-title"><span>Announce Any DRM-Free / LAN Game Lobby to Connected Friends</span></div>
          <div class="card-sub">
            Hosting a match inside any DRM-Free, GOG, RTS, or Co-Op game's in-game menu (e.g. <em>Emperor</em>, <em>Europa Universalis IV</em>, <em>Songs of Conquest</em>, <em>Serious Sam 2</em>, <em>DUSK</em>)? Broadcast your Tailscale/LAN IP, port &amp; Direct-Join button to everyone in your Party Room!
          </div>
          <div style="display:flex;flex-direction:column;gap:8px;margin-top:10px;">
            <select class="select" v-model="quickLobby.gameId">
              <option value="">Choose any installed game (or type custom title below)…</option>
              <option v-for="g in installedGames" :key="g.id" :value="g.id">{{ g.name }} ({{ g.source }})</option>
            </select>
            <div class="btn-row">
              <input class="input" v-model="quickLobby.customGameName" placeholder="Or custom game name…" style="flex:2;" />
              <input class="input" type="number" v-model.number="quickLobby.port" placeholder="Port" style="width:95px;" />
              <select class="select" v-model="quickLobby.protocol" style="width:88px;">
                <option value="udp">UDP</option>
                <option value="tcp">TCP</option>
              </select>
            </div>
            <div class="btn-row">
              <input class="input" v-model="quickLobby.joinArgsTemplate" placeholder="Optional CLI join flag (e.g. +connect {ip}:{port} or --mp-connect {ip}:{port})" style="flex:1;" />
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-emerald" @click="announceQuickLobby">
                Broadcast Live Lobby to Party Room
              </button>
              <button v-if="mp?.activeLobby?.active" class="btn btn-sm btn-rose" @click="clearLobby">
                Close Active Lobby
              </button>
            </div>
          </div>
        </div>

        <div class="card accent-violet">
          <div class="card-title"><span>Shared Party Co-Op Password Auto-Sync (Seamless Co-Op &amp; Private Servers)</span></div>
          <div class="card-sub">
            One click writes your shared room password directly into <code>SeamlessCoop\ersc_settings.ini</code> (<em>Elden Ring</em> / FromSoftware Seamless Co-Op) and applies it as your default private dedicated-server password so you and your friends never get mismatched passwords.
          </div>
          <div class="btn-row" style="margin-top:10px;">
            <input class="input" v-model="sharedPassword" placeholder="Shared Party Co-Op Password" style="flex:1;" />
            <button class="btn btn-sm btn-pink" :disabled="busy" @click="syncCoopPassword">
              Sync Password Now
            </button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.srv-console {
  margin-top: 6px;
  padding: 8px 10px;
  background: rgba(0, 0, 0, 0.38);
  border: 1px solid var(--border);
  border-radius: 6px;
  font-family: Consolas, monospace;
  font-size: 10.8px;
  line-height: 1.38;
  max-height: 145px;
  overflow-y: auto;
  white-space: pre-wrap;
  word-break: break-word;
  color: var(--text-main);
}
</style>
