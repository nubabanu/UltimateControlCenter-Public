<script setup>
import { computed, watch, defineAsyncComponent } from 'vue';
import { store, switchTab, launchTool } from '../stores/appStore';
import BreezeIcon from '../components/BreezeIcon.vue';
import { useViewPref } from '../utils/viewPrefs';

const GamesStudioView = defineAsyncComponent(() => import('./GamesStudioView.vue'));
const CloudDiscoveryView = defineAsyncComponent(() => import('./CloudDiscoveryView.vue'));
const CoopLoungeView = defineAsyncComponent(() => import('./CoopLoungeView.vue'));
const DrmFreeMultiplayerPanel = defineAsyncComponent(() => import('../components/DrmFreeMultiplayerPanel.vue'));
const VortexModsView = defineAsyncComponent(() => import('./VortexModsView.vue'));
const GamesBatchTweaksView = defineAsyncComponent(() => import('./GamesBatchTweaksView.vue'));
const HydraSteamView = defineAsyncComponent(() => import('./HydraSteamView.vue'));
const GameUpdateCenterModal = defineAsyncComponent(() => import('../components/GameUpdateCenterModal.vue'));
const DlcIntegrityModal = defineAsyncComponent(() => import('../components/DlcIntegrityModal.vue'));
const PlayniteManagerModal = defineAsyncComponent(() => import('../components/PlayniteManagerModal.vue'));
const HydraManagerModal = defineAsyncComponent(() => import('../components/HydraManagerModal.vue'));
const SteamParityModal = defineAsyncComponent(() => import('../components/SteamParityModal.vue'));
const DealsAndFreebiesRadarPanel = defineAsyncComponent(() => import('../components/DealsAndFreebiesRadarPanel.vue'));

// 6 Clean Consolidated Games Sub-Tabs: library | discover | coop | updates | mods | saves
const VALID_GAMES_SECTIONS = ['library', 'discover', 'coop', 'updates', 'mods', 'saves'];
const section = useViewPref('gamesHub', 'section', 'library');
const discoverMode = useViewPref('gamesHub', 'discoverMode', 'catalog'); // catalog | radar | deals
const coopSubMode = useViewPref('gamesHub', 'coopSubMode', 'couch'); // couch | multiplayer
const modsMode = useViewPref('gamesHub', 'modsMode', 'workshop'); // workshop | vortex | tweaks
const savesMode = useViewPref('gamesHub', 'savesMode', 'saves'); // saves | emulators | sources | launchers

function applyGamesSubTab(raw) {
  const s = String(raw || '').trim().toLowerCase();
  if (!s) return;
  if (s === 'batch' || s === 'tweaks') {
    modsMode.value = 'tweaks';
    section.value = 'mods';
  } else if (s === 'vortex') {
    modsMode.value = 'vortex';
    section.value = 'mods';
  } else if (s === 'workshop') {
    modsMode.value = 'workshop';
    section.value = 'mods';
  } else if (s === 'launchers' || s === 'emulators' || s === 'sources') {
    savesMode.value = s;
    section.value = 'saves';
  } else if (s === 'radar' || s === 'deals' || s === 'catalog') {
    discoverMode.value = s;
    section.value = 'discover';
  } else if (s === 'multiplayer' || s === 'couch') {
    coopSubMode.value = s;
    section.value = 'coop';
  } else if (VALID_GAMES_SECTIONS.includes(s)) {
    section.value = s;
  } else {
    section.value = 'library';
  }
}

watch(section, (val) => {
  if (!VALID_GAMES_SECTIONS.includes(val)) {
    applyGamesSubTab(val);
    if (!VALID_GAMES_SECTIONS.includes(section.value)) section.value = 'library';
  }
}, { immediate: true });

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-games') return;
  if (nav.subTab) applyGamesSubTab(nav.subTab);
  if (nav.gameId && (section.value === 'updates' || nav.subTab === 'updates')) {
    if (store.updatesModal) store.updatesModal.prefillGameId = nav.gameId;
    store.dlcModalGameId = nav.gameId;
    if (store.dlcModal) store.dlcModal.prefillGameId = nav.gameId;
  }
  store.pendingNav = null;
}, { immediate: true });

const addedGamesCount = computed(() => (store.savedLibrary || []).filter(x => x.domain === 'game').length);
const totalGames = computed(() => (store.games.length + addedGamesCount.value) || '--');
const installedCount = computed(() => store.games.length ? store.games.filter(g => g.isInstalled !== false).length : '--');
const coopCount = computed(() => store.games.length ? store.games.filter(g => g.isCoop).length : '--');
const vortexCount = computed(() => store.vortexData?.enabledModsCount ?? '--');
const isStreamlined = computed(() => store.uiMode === 'streamlined');
const AvDesk = defineAsyncComponent(() => import('../components/AvDesk.vue'));
</script>

<template>
  <div class="hub-shell">
    <div class="hub-subnav" role="tablist" aria-label="Consolidated Games Hub">
        <AvDesk kind="game" />
      <button class="btn btn-sm btn-emerald" :class="section === 'library' ? 'tab-active' : 'tab-idle'" @click="section = 'library'">
        <BreezeIcon name="gamepad" :size="13" /> Library
        <span class="hub-pill">{{ totalGames }}</span>
      </button>
      <button class="btn btn-sm btn-indigo" :class="section === 'discover' ? 'tab-active' : 'tab-idle'" @click="section = 'discover'">
        <BreezeIcon name="compass" :size="13" /> Discover &amp; Deals
      </button>
      <button class="btn btn-sm btn-pink" :class="section === 'coop' ? 'tab-active' : 'tab-idle'" @click="section = 'coop'" title="Local Couch &amp; Split-Screen Lounge + DRM-Free Multiplayer, Hitman Peacock Live Events, Dedicated Servers &amp; Community Master Servers">
        <BreezeIcon name="users" :size="13" /> Co-Op, Multiplayer &amp; Live Events
        <span class="hub-pill">{{ coopCount }}</span>
      </button>
      <button class="btn btn-sm btn-teal" :class="section === 'updates' ? 'tab-active' : 'tab-idle'" @click="section = 'updates'" title="Universal DRM-Free, GOG, Epic &amp; Steam Game Updater + Official DLC requests, Anti-Cheat Audit &amp; Paradox Studio">
        <BreezeIcon name="refresh" :size="13" /> Updates &amp; DLC
        <span class="hub-pill">{{ installedCount }}</span>
      </button>
      <button class="btn btn-sm btn-lime" :class="section === 'mods' ? 'tab-active' : 'tab-idle'" @click="section = 'mods'" title="Steam Workshop Browser/Downloader, Universal File Verifier, Vortex Mods &amp; Batch Engine/Upscaler Tweaks">
        <BreezeIcon name="layers" :size="13" /> Mods &amp; Workshop
        <span v-if="vortexCount !== '--'" class="hub-pill">{{ vortexCount }}</span>
      </button>
      <button class="btn btn-sm btn-amber" :class="section === 'saves' ? 'tab-active' : 'tab-idle'" @click="section = 'saves'" title="Unified Saves &amp; Backups (Ludusavi, Save Timeline, Library .ZIP), 21 Console Emulators/ROMs, Add Custom Game &amp; Hydra Sources">
        <BreezeIcon name="database" :size="13" /> Saves, Emulators &amp; Sources
      </button>
      <button v-if="!isStreamlined" class="btn btn-sm btn-pink" style="margin-left:auto;" @click="switchTab('tab-friends')" title="Play DRM-Free, LAN, Co-Op or Split-Screen Games Together With Friends">
        <BreezeIcon name="users" :size="13" /> Play With Friends
      </button>
    </div>

    <!-- 1. LIBRARY -->
    <GamesStudioView v-if="section === 'library'" />

    <!-- 2. DISCOVER, DEALS, FREEBIES, WISHLISTS, A2S SERVERS & STEAM REPLAY -->
    <section v-else-if="section === 'discover'" class="view-pane">
      <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
        <button class="btn btn-sm btn-indigo" :class="discoverMode === 'catalog' ? 'tab-active' : 'tab-idle'" @click="discoverMode = 'catalog'">
          225k+ Game Discovery &amp; Acquisition
        </button>
        <button class="btn btn-sm btn-emerald" :class="discoverMode === 'radar' ? 'tab-active' : 'tab-idle'" @click="discoverMode = 'radar'">
          Free Games, Multi-Account Wishlists &amp; Deal Radar
        </button>
        <button class="btn btn-sm btn-teal" :class="discoverMode === 'deals' ? 'tab-active' : 'tab-idle'" @click="discoverMode = 'deals'">
          Live Specials, Valve A2S Servers &amp; Gaming Replay
        </button>
      </div>
      <CloudDiscoveryView v-if="discoverMode === 'catalog'" section="games" :embedded="true" />
      <DealsAndFreebiesRadarPanel v-else-if="discoverMode === 'radar'" />
      <SteamParityModal v-else :embedded="true" :allowed-tabs="['replay', 'remote']" default-tab="replay" />
    </section>

    <!-- 3. LOCAL CO-OP, SPLIT-SCREEN & DRM-FREE MULTIPLAYER / PEACOCK LIVE EVENTS -->
    <div v-else-if="section === 'coop'">
      <div style="padding:4px 0 10px 0;">
        <div class="card accent-pink" style="margin-bottom:0;padding:9px 14px;display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-pink" :class="coopSubMode === 'couch' ? 'tab-active' : 'tab-idle'" @click="coopSubMode = 'couch'">
              1. Couch, Split-Screen &amp; 1-Process Co-Op Lounge ({{ coopCount }})
            </button>
            <button class="btn btn-sm btn-emerald" :class="coopSubMode === 'multiplayer' ? 'tab-active' : 'tab-idle'" @click="coopSubMode = 'multiplayer'">
              2. DRM-Free Multiplayer, Peacock Live Events &amp; Dedicated Servers
            </button>
          </div>
          <button class="btn btn-sm btn-cyan" @click="switchTab('tab-friends')">Open Friends &amp; Party Room</button>
        </div>
      </div>
      <CoopLoungeView v-if="coopSubMode === 'couch'" />
      <section v-else class="view-pane">
        <DrmFreeMultiplayerPanel default-tab="backends" />
      </section>
    </div>

    <!-- 4. CONSOLIDATED UPDATES (DRM-FREE / GOG / EPIC / STEAM) & OFFICIAL DLC / ANTI-CHEAT -->
    <section v-else-if="section === 'updates'" class="view-pane">
      <GameUpdateCenterModal :embedded="true" default-tab="scanner" />
      <DlcIntegrityModal :embedded="true" :allowed-tabs="['game-explorer', 'free-dlcs', 'anticheat', 'depots', 'paradox']" default-tab="game-explorer" />
    </section>

    <!-- 5. CONSOLIDATED MODS, STEAM WORKSHOP, FILE VERIFIER & BATCH TWEAKS -->
    <section v-else-if="section === 'mods'" class="view-pane">
      <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
        <button class="btn btn-sm btn-lime" :class="modsMode === 'workshop' ? 'tab-active' : 'tab-idle'" @click="modsMode = 'workshop'">
          Steam Workshop, File Integrity Verifier &amp; Launch Options
        </button>
        <button class="btn btn-sm btn-copper" :class="modsMode === 'tweaks' ? 'tab-active' : 'tab-idle'" @click="modsMode = 'tweaks'">
          Batch High-FPS 200+, Zero-Blur &amp; Upscaler DLLs
        </button>
        <button class="btn btn-sm btn-lime" :class="modsMode === 'vortex' ? 'tab-active' : 'tab-idle'" @click="modsMode = 'vortex'">
          Vortex Mod Manager ({{ vortexCount }})
        </button>
        <button class="btn btn-sm btn-emerald" style="margin-left:auto;" @click="switchTab('tab-perf')" title="Open unified Performance &amp; Before/After Benchmarks Lab">
          <BreezeIcon name="zap" :size="13" /> Performance &amp; Benchmarks Lab →
        </button>
      </div>
      <SteamParityModal v-if="modsMode === 'workshop'" :embedded="true" :allowed-tabs="['workshop']" default-tab="workshop" />
      <GamesBatchTweaksView v-else-if="modsMode === 'tweaks'" />
      <VortexModsView v-else />
    </section>

    <!-- 6. CONSOLIDATED SAVES & BACKUPS, 21 EMULATORS, ADD CUSTOM GAME & HYDRA SOURCES -->
    <section v-else-if="section === 'saves'" class="view-pane">
      <div class="card accent-amber" style="margin-bottom:12px;padding:10px 14px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-amber" :class="savesMode === 'saves' ? 'tab-active' : 'tab-idle'" @click="savesMode = 'saves'">
            1. Unified Saves &amp; Library Backups
          </button>
          <button class="btn btn-sm btn-purple" :class="savesMode === 'emulators' ? 'tab-active' : 'tab-idle'" @click="savesMode = 'emulators'">
            2. 21 Emulators, ROMs &amp; Add Custom Game
          </button>
          <button class="btn btn-sm btn-cyan" :class="savesMode === 'sources' ? 'tab-active' : 'tab-idle'" @click="savesMode = 'sources'">
            3. Hydra JSON Sources, Debrid &amp; CommonRedist
          </button>
          <button class="btn btn-sm btn-indigo" :class="savesMode === 'launchers' ? 'tab-active' : 'tab-idle'" @click="savesMode = 'launchers'">
            4. Store Launchers
          </button>
        </div>
        <button class="btn btn-sm btn-emerald" @click="launchTool('backupSavesNow')" title="Run full Ludusavi PC save backup across all installed games">
          1-Click Ludusavi Save Sweep
        </button>
      </div>

      <template v-if="savesMode === 'saves'">
        <HydraManagerModal :embedded="true" :allowed-tabs="['saves', 'souvenirs']" default-tab="saves" />
        <div style="margin-top:14px;">
          <PlayniteManagerModal :embedded="true" :allowed-tabs="['backup', 'sessions']" default-tab="backup" />
        </div>
      </template>
      <PlayniteManagerModal v-else-if="savesMode === 'emulators'" :embedded="true" :allowed-tabs="['emulators', 'add', 'scripts', 'cloud']" default-tab="emulators" />
      <HydraManagerModal v-else-if="savesMode === 'sources'" :embedded="true" :allowed-tabs="['sources', 'debrid', 'redist', 'legendary']" default-tab="sources" />
      <HydraSteamView v-else />
    </section>

    <!-- Fallback so GamesHubView can NEVER render blank -->
    <GamesStudioView v-else />
  </div>
</template>

<style scoped>
.hub-shell {
  display: flex;
  flex-direction: column;
}
.hub-subnav {
  display: flex;
  flex-wrap: wrap;
  gap: 7px;
  padding: 0 0 10px 0;
  align-items: center;
}
.hub-pill {
  font-size: 10.5px;
  opacity: 0.85;
  padding: 0 5px;
  border-radius: 999px;
  background: var(--surface-row);
}
</style>
