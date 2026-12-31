<script setup>
import { ref, computed, onMounted } from 'vue';
import {
  store, api, notify, gameCoverUrl, fallbackGameSvgUrl, setAmbientAura,
  openAutoTuneModal, quickAutoTuneAndLaunch, installOwnedGame, jumpToHydraDownload,
  launchTool, loadDashboard, loadGames
} from '../stores/appStore';
import MetacriticBadge from '../components/MetacriticBadge.vue';
import BreezeIcon from '../components/BreezeIcon.vue';
import { useViewPref } from '../utils/viewPrefs';

const search = useViewPref('coop', 'search', '');
const sortBy = useViewPref('coop', 'sortBy', 'match');
const filter = useViewPref('coop', 'filter', 'all');
const rouletteWinner = ref(null);
const sessionDisplay = useViewPref('coop', 'sessionDisplay', 'Desk32');
const sessionAudio = useViewPref('coop', 'sessionAudio', 'DualHeadphonesSplit');
const sessionBusy = ref(false);
const vaultData = ref(null);
const vaultBusy = ref(false);
const selectedRestore = ref({});
const coopTitle = computed(() => {
  const p = store.customization?.state?.profile;
  if (p?.householdMode === 'couple' && p.primaryUserName && p.partnerUserName) {
    return `${p.partnerUserName} & ${p.primaryUserName} Co-Op Lounge`;
  }
  return 'Co-Op & Split-Screen Lounge';
});

async function loadVault() {
  try {
    const r = await api('/api/vault/status');
    if (r?.ok) vaultData.value = r;
  } catch {}
}

async function backupVault(gameKey, all = false) {
  vaultBusy.value = true;
  try {
    const r = await api('/api/vault/backup', all ? { all: true } : { gameKey, label: 'manual' });
    notify(r.message, !r.ok);
    loadVault();
  } catch (err) {
    notify(err?.message || 'Vault backup failed.', true);
  } finally {
    vaultBusy.value = false;
  }
}

async function restoreVault(gameKey) {
  const backupId = selectedRestore.value[gameKey];
  if (!backupId) { notify('Choose a snapshot from the dropdown first.', true); return; }
  vaultBusy.value = true;
  try {
    const r = await api('/api/vault/restore', { gameKey, backupId });
    notify(r.message, !r.ok);
    loadVault();
  } catch (err) {
    notify(err?.message || 'Vault restore failed.', true);
  } finally {
    vaultBusy.value = false;
  }
}

function setSessionDisplay(mode) {
  sessionDisplay.value = mode;
}

function setSessionAudio(mode) {
  sessionAudio.value = mode;
}

async function runCustomSession(launchAction, game = null, modId = null) {
  sessionBusy.value = true;
  try {
    const label = game?.name || modId || '';
    notify(`Configuring ${sessionDisplay.value} + ${sessionAudio.value}${label ? ' -> ' + label : ''}...`);
    const r = await api('/api/coop/session', {
      displayMode: sessionDisplay.value,
      audioMode: sessionAudio.value,
      launchAction,
      gameId: game?.id || null,
      modId: modId || game?.coopModId || null
    });
    notify(r.message, !r.ok);
    store.coopStatus = await api('/api/coop/status');
    loadDashboard(false);
  } catch (err) {
    notify(err?.message || 'Co-op session action failed.', true);
  } finally {
    sessionBusy.value = false;
  }
}

async function toggleSingleMod(mod, nextEnabled) {
  sessionBusy.value = true;
  try {
    const r = await api('/api/coop/mod-toggle', { modId: mod.id, enabled: nextEnabled });
    notify(r.message, !r.ok);
    store.coopStatus = await api('/api/coop/status');
    loadGames(true);
  } catch (err) {
    notify(err?.message || 'Mod toggle failed.', true);
  } finally {
    sessionBusy.value = false;
  }
}

onMounted(async () => {
  store.coopStatus = await api('/api/coop/status');
  loadVault();
});

const coopFilterCount = computed(() =>
  (search.value.trim() ? 1 : 0) +
  (filter.value !== 'all' ? 1 : 0) +
  (sortBy.value !== 'match' ? 1 : 0)
);

function clearAllCoopFilters() {
  search.value = '';
  filter.value = 'all';
  sortBy.value = 'match';
}

const filteredCoop = computed(() => {
  const q = search.value.trim().toLowerCase();
  const list = store.games.filter(g => {
    if (!g.isCoop) return false;
    const inst = g.isInstalled !== false;
    if (filter.value === 'installed' && !inst) return false;
    if (filter.value === 'cloud' && inst) return false;
    if (filter.value === 'fav' && !g.isFavorite) return false;
    if (filter.value === 'single_mod' && !g.hasSingleInstanceCoopMod) return false;
    if (!['all', 'installed', 'cloud', 'fav', 'single_mod'].includes(filter.value) && g.coopTier !== filter.value) return false;
    if (q) {
      const blob = `${g.name} ${g.source || ''} ${(g.genres || []).join(' ')} ${g.coopVibe || ''} ${g.coopMode || ''}`.toLowerCase();
      if (!blob.includes(q)) return false;
    }
    return true;
  });

  list.sort((a, b) => {
    if (sortBy.value === 'recent') {
      const at = a.lastPlayedTs || (a.lastPlayed ? Date.parse(a.lastPlayed) / 1000 : 0);
      const bt = b.lastPlayedTs || (b.lastPlayed ? Date.parse(b.lastPlayed) / 1000 : 0);
      if (bt !== at) return bt - at;
      return (b.playtimeHours || 0) - (a.playtimeHours || 0);
    }
    if (sortBy.value === 'achievements') return (b.achievementsUnlocked || 0) - (a.achievementsUnlocked || 0);
    if (sortBy.value === 'metacritic') return (b.metacriticScore || 0) - (a.metacriticScore || 0);
    if (sortBy.value === 'score') return (b.scorePct || 0) - (a.scorePct || 0);
    if (sortBy.value === 'played') return (b.playtimeHours || 0) - (a.playtimeHours || 0);
    if (sortBy.value === 'year' || sortBy.value === 'year_asc') {
      const ya = Number(a.releaseYear || 0);
      const yb = Number(b.releaseYear || 0);
      if (ya <= 0 && yb > 0) return 1;
      if (yb <= 0 && ya > 0) return -1;
      return sortBy.value === 'year_asc' ? (ya - yb) : (yb - ya);
    }
    if (sortBy.value === 'name') return a.name.localeCompare(b.name);
    if (sortBy.value === 'name_desc') return b.name.localeCompare(a.name);
    return (b.matchPct || 0) - (a.matchPct || 0);
  });
  return list;
});

async function coopPreset(preset) {
  notify(`Activating Co-Op Preset: ${preset}...`);
  const r = await api('/api/coop/preset', { preset });
  notify(r.message, !r.ok);
  store.coopStatus = await api('/api/coop/status');
  loadDashboard(false);
}

async function toggleFav(g, ev) {
  ev?.stopPropagation();
  const r = await api('/api/games/action', { action: 'toggleFavorite', id: g.id, name: g.name });
  g.isFavorite = !!r.isFavorite;
  notify(r.message, !r.ok);
}

function spinRoulette() {
  const pool = filteredCoop.value;
  if (!pool.length) { notify('No matching Co-Op games in current filter.', true); return; }
  rouletteWinner.value = pool[Math.floor(Math.random() * pool.length)];
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">{{ coopTitle }}</h1>
        <p class="section-desc">Cover-art poster wall of all {{ store.games.filter(g => g.isCoop).length }} owned 2-player games ({{ store.games.filter(g => g.isCoop && g.isInstalled !== false).length }} Installed + {{ store.games.filter(g => g.isCoop && g.isInstalled === false).length }} Cloud Ready) with Metacritic MC, Auto-Optimal Settings &amp; multi-display split setups.</p>
      </div>
      <div class="btn-row">
        <button class="btn btn-pink" @click="spinRoulette">Spin Co-Op Roulette!</button>
        <button class="btn btn-emerald" @click="coopPreset('SingleMonitorNucleusSplit')">{{ store.dash?.profile?.deskDisplayLabel || 'Desk Display' }} Split-Screen</button>
        <button class="btn btn-cyan" @click="coopPreset('SyncPadsNow')">Sync Gamepads</button>
        <button class="btn btn-pink" @click="coopPreset('LaunchNucleus')">Open Nucleus Co-Op</button>
      </div>
    </div>

    <!-- Universal Co-Op Session Builder -->
    <div class="card accent-pink" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Universal Co-Op Screen &amp; Audio Builder (Works for ALL Games — Native Co-Op &amp; Split-Screen)</span>
        <span class="badge badge-pink">
          {{ sessionDisplay === 'Desk32' ? (store.dash?.profile?.deskDisplayLabel || 'Desk Display') : (sessionDisplay === 'Tv48' ? (store.dash?.profile?.tvDisplayLabel || 'TV Display') : 'Both Displays Extended') }}
        </span>
      </div>
      <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(260px,1fr));gap:12px;margin:10px 0 12px 0;">
        <div>
          <div style="font-size:11.5px;font-weight:700;color:var(--text-muted);margin-bottom:6px;">1. WHERE TO PLAY (DISPLAY)</div>
          <div class="btn-row">
            <button class="chip" :class="{ active: sessionDisplay === 'Desk32' }" @click="setSessionDisplay('Desk32')">{{ store.dash?.profile?.deskDisplayLabel || 'Desk Display' }}</button>
            <button class="chip gold" :class="{ active: sessionDisplay === 'Tv48' }" @click="setSessionDisplay('Tv48')">{{ store.dash?.profile?.tvDisplayLabel || 'TV Display' }}</button>
            <button class="chip pink" :class="{ active: sessionDisplay === 'BothExtend' }" @click="setSessionDisplay('BothExtend')">Both Displays</button>
          </div>
        </div>
        <div>
          <div style="font-size:11.5px;font-weight:700;color:var(--text-muted);margin-bottom:6px;">2. WHO HEARS WHAT (AUDIO)</div>
          <div class="btn-row">
            <button class="chip pink" :class="{ active: sessionAudio === 'DualHeadphonesSplit' }" @click="setSessionAudio('DualHeadphonesSplit')">2 Headsets Split</button>
            <button class="chip" :class="{ active: sessionAudio === 'DualHeadphonesSame' }" @click="setSessionAudio('DualHeadphonesSame')">2 Headsets Same</button>
            <button class="chip" :class="{ active: sessionAudio === 'NucleusDeskAndTv' }" @click="setSessionAudio('NucleusDeskAndTv')">P1 Headset / P2 TV</button>
            <button class="chip gold" :class="{ active: sessionAudio === 'SoloSpeakers' }" @click="setSessionAudio('SoloSpeakers')">Desk Speakers</button>
            <button class="chip gold" :class="{ active: sessionAudio === 'TvPlusSpeakers' }" @click="setSessionAudio('TvPlusSpeakers')">TV + Speakers</button>
            <button class="chip" :class="{ active: sessionAudio === 'AllTogether' }" @click="setSessionAudio('AllTogether')">All Outputs</button>
            <button class="chip" :class="{ active: sessionAudio === 'KeepCurrent' }" @click="setSessionAudio('KeepCurrent')">Keep Current</button>
          </div>
        </div>
      </div>
      <div class="btn-row">
        <button class="btn btn-pink" :disabled="sessionBusy" @click="runCustomSession('launchNucleus')">
          Launch Nucleus Split-Screen With Above Setup
        </button>
        <button class="btn btn-emerald" :disabled="sessionBusy" @click="runCustomSession('applyOnly')">
          Apply Display &amp; Audio Only
        </button>
        <button class="btn btn-gold" :disabled="sessionBusy" @click="runCustomSession('applyOnly'); store.tvMode = true">
          Apply &amp; Open 10-Foot Couch Console
        </button>
      </div>
      <div style="font-size:11.5px;color:var(--text-muted);margin-top:8px;">
        Pick any Screen (<strong>{{ store.dash?.profile?.deskDisplayLabel || 'Desk' }}</strong>, <strong>{{ store.dash?.profile?.tvDisplayLabel || 'TV' }}</strong>, or <strong>Both</strong>) + Audio above, then click <strong>Co-Op</strong>, <strong>Solo</strong>, or <strong>Split</strong> on any game below!
      </div>
    </div>

    <!-- Single-Instance Co-Op Mods Command Deck: Instant Pure Solo <-> 1-Process Co-Op Switch for ALL Modded Games -->
    <div v-if="store.coopStatus?.singleInstanceMods?.length" class="card accent-lime" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Installed Single-Instance Co-Op Mods — Instant Pure Solo ↔ 1-Process Co-Op Switch (Zero Nucleus Overhead!)</span>
        <span class="badge badge-emerald">{{ store.coopStatus.singleInstanceMods.length }} Games Ready</span>
      </div>
      <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(320px,1fr));gap:10px;margin-top:10px;">
        <div v-for="m in store.coopStatus.singleInstanceMods" :key="m.id" style="background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:10px;padding:10px 12px;display:flex;flex-direction:column;gap:6px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;">
            <strong style="font-size:13.5px;color: var(--text-main);">{{ m.gameName }}</strong>
            <span class="badge" :class="m.enabled ? 'badge-emerald' : 'badge-gold'">
              {{ m.canToggle ? (m.enabled ? 'Co-Op Mod ON' : 'Pure Solo Mode') : 'Dual-Exe Ready' }}
            </span>
          </div>
          <div style="font-size:11.5px;color:var(--text-cyan);">{{ m.modName }}</div>
          <div style="font-size:11px;color:var(--text-muted);line-height:1.4;">{{ m.howToJoin }}</div>
          <div class="btn-row" style="margin-top:4px;">
            <button class="btn btn-sm btn-emerald" :disabled="sessionBusy" :title="m.coopDesc" @click="runCustomSession('launchCoopSingle', null, m.id)">
              Co-Op (1-Proc)
            </button>
            <button class="btn btn-sm btn-cyan" :disabled="sessionBusy" :title="m.soloDesc" @click="runCustomSession('launchSolo', null, m.id)">
              Pure Solo
            </button>
            <button v-if="m.nucleusHandler" class="btn btn-sm btn-pink" :disabled="sessionBusy" :title="m.requiresCloseSteamForNucleus ? 'Auto-closes Steam & launches Nucleus 2-Screen/Split-Screen!' : 'Launch Nucleus 2-Screen / Split-Screen!'" @click="runCustomSession('launchNucleus', null, m.id)">
              2-Screen Split
            </button>
            <button v-if="m.canToggle" class="btn btn-sm btn-lime" :disabled="sessionBusy" @click="toggleSingleMod(m, !m.enabled)">
              {{ m.enabled ? 'Turn OFF' : 'Turn ON' }}
            </button>
          </div>
        </div>
      </div>
    </div>

    <div class="grid-4">
      <button class="hero-btn-card pink btn-emerald" @click="coopPreset('CouchTvSharedHeadphones')">
        <div class="hero-card-top"><span>Couch TV + 2 Headphones</span><span class="badge badge-pink">Quiet Night</span></div>
        <div class="hero-card-desc">Wakes {{ store.dash?.profile?.tvDisplayLabel || 'TV Display' }} + 10-Foot Console UI + Both Headphones hear the SAME game in ~20ms sync!</div>
      </button>
      <button class="hero-btn-card gold btn-emerald" @click="coopPreset('CouchTvRoomSurround')">
        <div class="hero-card-top"><span>Couch TV + Desk Speakers</span><span class="badge badge-gold">Room Cinema</span></div>
        <div class="hero-card-desc">Wakes {{ store.dash?.profile?.tvDisplayLabel || 'TV Display' }} + plays game audio across BOTH the TV &amp; Desk Speakers together!</div>
      </button>
      <button class="hero-btn-card cyan btn-pink" @click="coopPreset('DualOledNucleusSplit')">
        <div class="hero-card-top"><span>Dual-Screen Co-Op</span><span class="badge badge-cyan">Split Audio!</span></div>
        <div class="hero-card-desc">Extended Dual-Screen (Desk + TV) + Nucleus Co-Op where P1 hears Primary Headset &amp; P2 hears Secondary Headset!</div>
      </button>
      <button class="hero-btn-card emerald btn-pink" @click="coopPreset('DeskTwoHeadphones')">
        <div class="hero-card-top"><span>Desk + 2 Headphones</span><span class="badge badge-emerald">Fast Start</span></div>
        <div class="hero-card-desc">Play together on your primary desk display with both headsets synchronized and pads auto-configured.</div>
      </button>
    </div>

    <div v-if="store.coopStatus" class="grid-2">
      <div class="card accent-pink">
        <div class="card-title">
          <span>Connected Controllers &amp; Input Guards</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-emerald" @click="coopPreset('ToggleDs4AutoWake')">
              DS4 Auto-Wake: {{ store.coopStatus.ds4AutoWakePaused ? 'PAUSED' : 'ON' }}
            </button>
            <button v-if="store.coopStatus.lumaflyInstalled" class="btn btn-sm btn-purple" @click="coopPreset('LaunchLumafly')">Lumafly (HKMP)</button>
            <button v-if="store.coopStatus.olympusInstalled" class="btn btn-sm btn-cyan" @click="coopPreset('LaunchOlympus')">Olympus (Celeste)</button>
            <button class="btn btn-sm btn-pink" @click="launchTool('ds4WindowsGui')">DS4Windows</button>
          </div>
        </div>
        <div class="card-sub">
          <template v-if="store.coopStatus.connectedDevices?.length">
            <span v-for="p in store.coopStatus.connectedDevices" :key="p" class="badge badge-emerald" style="margin:2px 4px 2px 0;">{{ p }}</span>
          </template>
          <template v-else>No active wireless gamepads detected right now — turn on your controllers and click Sync Gamepads.</template>
          <div v-if="store.controllerBatteries?.length" style="margin-top:6px;display:flex;gap:6px;flex-wrap:wrap;">
            <span
              v-for="b in store.controllerBatteries"
              :key="b.slot"
              class="badge"
              :class="b.isLowBattery ? 'badge-rose' : 'badge-cyan'"
            >
              Slot {{ b.slot }}: {{ b.batteryType }} ({{ b.batteryLevel === 'Wired' ? 'Wired 100%' : `${b.batteryLevel} ~${b.batteryPct}%` }})
            </span>
          </div>
        </div>
        <div style="font-size:12px;color:var(--text-muted);">
          Installed Dual-OLED Nucleus Handlers ({{ store.coopStatus.nucleusHandlers?.length || 0 }}): {{ (store.coopStatus.nucleusHandlers || []).join(', ') }}
        </div>
      </div>

      <div class="card accent-pink">
        <div class="card-title"><span>Wireless Couch Controller Shortcuts (In-App + Global)</span></div>
        <div style="font-size:12.2px;line-height:1.7;color:var(--text-muted);">
          <div><strong style="color:var(--text-cyan);">In-App Gamepad UI</strong> → D-Pad/Stick Move • A Select • B Back • LB/RB Tabs • Select Omnibox!</div>
          <div><strong style="color:var(--text-emerald);">{{ store.customization?.state?.services?.couchMicMuteChord || 'Back + R3' }}</strong> → Instant Couch Mic Mute/Unmute Toggle (Audio Confirmation Beep)</div>
          <div v-for="(c, idx) in (store.coopStatus.shortcutsGuide || [])" :key="idx">
            <strong style="color:var(--text-pink);">{{ c.chord }}</strong> → {{ c.action }}
          </div>
        </div>
      </div>
    </div>

    <!-- CO-OP SAVE VAULT (Pre-Launch Auto-Backups for DSR .co2, Hollow Knight, Silksong, Celeste, Hades II, Dead Cells) -->
    <div v-if="vaultData" class="card accent-amber" style="margin-bottom:15px;">
      <div class="card-title">
        <span>Co-Op Save Vault — Pre-Launch Versioned Backups (Solo &amp; Co-Op Safety Net)</span>
        <div class="btn-row">
          <button class="btn btn-sm btn-amber" :disabled="vaultBusy" @click="backupVault('', true)">Backup All Co-Op Saves Now</button>
          <button class="btn btn-sm btn-pink" @click="loadVault" title="Refresh Live Data"><BreezeIcon name="refresh" :size="12" /></button>
        </div>
      </div>
      <div class="card-sub">Automatically snapshots saves before launching single-instance co-op mods so a test run or mod update can never touch your solo or wife playthroughs.</div>
      <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(310px,1fr));gap:8px;">
        <div v-for="t in vaultData.targets" :key="t.key" style="background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:9px;padding:8px 10px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;margin-bottom:4px;">
            <strong style="font-size:12.5px;color: var(--text-main);">{{ t.name }}</strong>
            <span class="badge" :class="t.backupCount > 0 ? 'badge-emerald' : 'badge-gold'">{{ t.backupCount }} snaps</span>
          </div>
          <div style="font-size:11px;color:var(--text-muted);margin-bottom:6px;">{{ t.notes }}</div>
          <div class="btn-row" style="gap:5px;">
            <button class="btn btn-sm btn-cyan" :disabled="!t.saveExists || vaultBusy" @click="backupVault(t.key)">Snapshot</button>
            <select v-if="t.backups?.length" class="select" v-model="selectedRestore[t.key]" style="flex:1;padding:3px 6px;font-size:11px;">
              <option value="">Restore snapshot...</option>
              <option v-for="bk in t.backups" :key="bk.id" :value="bk.id">{{ bk.createdAt }} ({{ bk.sizeKb }} KB)</option>
            </select>
            <button v-if="t.backups?.length" class="btn btn-sm btn-amber" :disabled="vaultBusy" @click="restoreVault(t.key)">Undo</button>
          </div>
        </div>
      </div>
    </div>

    <div class="toolbar">
      <input type="text" class="input" v-model="search" placeholder="Search Co-Op games by title, genre, or vibe (ibb & obb, Tango, Lovers, Escape, Puzzle)..." />
      <select class="select" v-model="sortBy">
        <option value="match">Sort: Best Couple Match</option>
        <option value="recent">Sort: Recently Played</option>
        <option value="achievements">Sort: Achievements Unlocked</option>
        <option value="metacritic">Sort: Metacritic Score</option>
        <option value="score">Sort: Steam Community %</option>
        <option value="played">Sort: Most Played (Hours)</option>
        <option value="year">Sort: Release Year (Newest ↓)</option>
        <option value="year_asc">Sort: Oldest First (Year ↑)</option>
        <option value="name">Sort: Title (A–Z)</option>
        <option value="name_desc">Sort: Title (Z–A)</option>
      </select>
      <button v-for="[val, lbl] in [['all','All Owned Co-Op'],['single_mod','1-Proc Mod'],['installed','Installed'],['cloud','Cloud Co-Op'],['Couple Favorite','Couple Favorites'],['Dual-OLED Star','Dual-OLED'],['Action & Fun','Action'],['Party & Laughs','Party'],['fav','★ Favorites']]" :key="val" class="chip pink" :class="{ active: filter === val }" @click="filter = val">
        {{ lbl }}
      </button>
      <button
        class="btn btn-sm btn-amber"
        :class="coopFilterCount > 0 ? 'tab-active' : 'tab-idle'"
        :disabled="coopFilterCount === 0"
        title="Reset Co-Op search, sort &amp; category filter"
        @click="clearAllCoopFilters"
      >
        <BreezeIcon name="x" :size="11" /> Clear All Filters{{ coopFilterCount > 0 ? ` (${coopFilterCount})` : '' }}
      </button>
    </div>

    <div class="poster-grid">
      <div v-for="g in filteredCoop" :key="g.id" class="poster-card" @mouseenter="setAmbientAura(gameCoverUrl(g))">
        <div class="poster-wrap" style="cursor:pointer;" @click="store.gameStudioId = g.id">
          <img class="poster-img" loading="lazy" :src="gameCoverUrl(g)" :alt="g.name" @error="$event.target.src = fallbackGameSvgUrl(g.name, g.source)" />
          <div class="poster-overlay-top">
            <div style="display:flex;gap:4px;flex-wrap:wrap;">
              <MetacriticBadge :score="g.metacriticScore" :url="g.metacriticUrl" />
              <span class="badge" :class="g.coopTier === 'Couple Favorite' ? 'badge-pink' : (g.coopTier === 'Dual-OLED Star' ? 'badge-cyan' : 'badge-lime')">
                {{ g.coopTier === 'Couple Favorite' ? 'Couple' : (g.coopTier === 'Dual-OLED Star' ? '2-Screen' : 'Co-Op') }}
              </span>
            </div>
            <button class="poster-icon-btn" :class="{ 'active-fav': g.isFavorite }" @click="toggleFav(g, $event)" title="Toggle Favorite">★</button>
          </div>
          <div class="poster-gradient-bottom">
            <span class="score-pill score-match" :title="(g.matchReasons || []).join(' • ')">{{ g.matchPct || 85 }}%</span>
            <span v-if="g.isInstalled === false" class="badge badge-indigo">{{ g.source }}</span>
            <span v-if="g.scorePct > 0" class="score-pill score-steam">{{ g.scorePct }}%</span>
            <span v-if="g.hdrStatus !== 'SDR'" class="badge badge-gold">{{ g.hdrStatus }}</span>
          </div>
        </div>
        <div class="poster-body">
          <div>
            <div class="poster-title" :title="g.name">{{ g.name }}</div>
            <div class="poster-sub">{{ g.coopVibe || (g.genres || []).slice(0, 3).join(' • ') || g.coopMode }}</div>
          </div>
          <div v-if="g.isInstalled !== false" class="btn-row">
            <template v-if="g.hasSingleInstanceCoopMod">
              <button class="btn btn-sm btn-emerald" style="flex:1;" :title="g.coopModCoopDesc || 'Launch 1-Process Local Co-Op!'" @click="runCustomSession('launchCoopSingle', g)">Co-Op</button>
              <button class="btn btn-sm btn-cyan" :title="g.coopModSoloDesc || 'Launch 100% Pure Vanilla Solo!'" @click="runCustomSession('launchSolo', g)">Solo</button>
            </template>
            <button v-else class="btn btn-sm btn-emerald" style="flex:1;" title="Launch on your selected Display & Audio above!" @click="runCustomSession('launchGame', g)"><BreezeIcon name="play" :size="12" /> Play</button>
            <button v-if="g.nucleusHandler" class="btn btn-sm btn-pink" title="Open Nucleus Split-Screen on your selected Display & Audio!" @click="runCustomSession('launchNucleus', g)"><BreezeIcon name="users" :size="12" /> Split</button>
            <button class="btn btn-sm btn-pink" title="Customize Auto-Optimal Settings" @click="openAutoTuneModal('game', g)"><BreezeIcon name="sliders" :size="13" /></button>
            <button class="btn btn-sm btn-lime" title="Mod & HDR Studio" @click="store.gameStudioId = g.id"><BreezeIcon name="settings" :size="13" /></button>
          </div>
          <div v-else class="btn-row">
            <button class="btn btn-sm btn-emerald" style="flex:1;" @click="installOwnedGame(g)"><BreezeIcon name="download" :size="12" /> Install</button>
            <button class="btn btn-sm btn-cyan" title="Fast Download via Hydra" @click="jumpToHydraDownload(g.name)"><BreezeIcon name="download" :size="12" /> Hydra</button>
            <button class="btn btn-sm btn-indigo" title="Details" @click="store.gameStudioId = g.id"><BreezeIcon name="info" :size="13" /></button>
          </div>
        </div>
      </div>
    </div>

    <!-- Roulette Winner Modal -->
    <div v-if="rouletteWinner" class="modal-backdrop" @click.self="rouletteWinner = null">
      <div class="modal-box">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;">
          <h3 style="font-size:17px;font-weight:800;">Tonight's Couple Game Pick: {{ rouletteWinner.name }}!</h3>
          <button class="btn btn-sm btn-rose" @click="rouletteWinner = null" title="Close"><BreezeIcon name="x" :size="12" /></button>
        </div>
        <div style="display:flex;gap:18px;align-items:flex-start;flex-wrap:wrap;">
          <img :src="gameCoverUrl(rouletteWinner)" style="width:155px;aspect-ratio:2/3;object-fit:cover;border-radius:12px;border:2px solid var(--pink);" />
          <div style="flex:1;min-width:230px;">
            <div class="btn-row" style="margin-bottom:10px;">
              <span class="score-pill score-match">{{ rouletteWinner.matchPct }}% Match</span>
              <MetacriticBadge :score="rouletteWinner.metacriticScore" :url="rouletteWinner.metacriticUrl" />
              <span v-if="rouletteWinner.scorePct > 0" class="score-pill score-steam">{{ rouletteWinner.scorePct }}%</span>
              <span class="badge badge-gold">{{ rouletteWinner.hdrStatus }}</span>
            </div>
            <p style="font-size:13px;color:var(--text-muted);margin-bottom:10px;">{{ rouletteWinner.coopVibe || (rouletteWinner.genres || []).join(' • ') }}</p>
            <div class="explain-box" style="margin-bottom:14px;">{{ (rouletteWinner.matchReasons || []).join(' • ') }}</div>
            <div class="btn-row">
              <button v-if="rouletteWinner.isInstalled !== false" class="btn btn-emerald" @click="quickAutoTuneAndLaunch('game', rouletteWinner); rouletteWinner = null">Auto-Tune &amp; Play Together</button>
              <button v-else class="btn btn-purple" @click="installOwnedGame(rouletteWinner); rouletteWinner = null">1-Click Install ({{ rouletteWinner.source }})</button>
              <button class="btn btn-pink" @click="spinRoulette">Spin Again</button>
            </div>
          </div>
        </div>
      </div>
    </div>
  </section>
</template>
