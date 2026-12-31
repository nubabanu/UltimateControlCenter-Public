<script setup>
import { ref, onMounted } from 'vue';
import {
  store, api, notify, updateNotifPolicy, loadNotifState,
  launchTool, switchTab, refreshLogs
} from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import WatchersControlCard from '../components/WatchersControlCard.vue';
import PcReadinessCard from '../components/PcReadinessCard.vue';
import CompanionSetupCard from '../components/CompanionSetupCard.vue';
import DownloadLocationsCard from '../components/DownloadLocationsCard.vue';
import Wave7PortabilityStudioPanel from '../components/Wave7PortabilityStudioPanel.vue';
import BreezeIcon from '../components/BreezeIcon.vue';

const props = defineProps({
  mode: { type: String, default: 'setup' }, // setup | automations | watchers_only | trophies | mod_updater | safety
  hidePortabilityPanel: { type: Boolean, default: false },
  hideHeader: { type: Boolean, default: false }
});

const rollbackModal = ref(null);
const remoteState = ref(null);
const remoteBusy = ref(false);
const pcProfileMeta = ref({ profilePath: '', isolatedMode: false });
const pcProfile = ref(null);
const profileBusy = ref(false);
const modUpdates = ref(null);
const modCheckBusy = ref(false);
const modApplyBusy = ref('');
const trophyState = ref(null);
const trophyCfg = ref({
  enabled: true,
  corner: 'bottom-right',
  durationSec: 5.5,
  soundStyle: 'ps5',
  volumePct: 70,
  watchEmulators: true,
  watchSteamNative: false
});

async function loadTrophyConfig() {
  try {
    const r = await api('/api/achievements/popup-config');
    if (r?.ok) {
      trophyState.value = r;
      if (r.config) trophyCfg.value = { ...trophyCfg.value, ...r.config };
    }
  } catch {}
}

async function saveTrophyConfig() {
  const r = await api('/api/achievements/popup-config', trophyCfg.value);
  if (r?.ok) {
    trophyState.value = r;
    notify('Saved Live Achievement Trophy Pop-Up settings!');
  }
}

async function testTrophyPopup() {
  const r = await api('/api/achievements/popup-test', { appId: '1627720' });
  notify(r.message, !r.ok);
  loadTrophyConfig();
}

const syncSchemasBusy = ref(false);
async function syncNonSteamSchemas() {
  syncSchemasBusy.value = true;
  try {
    notify('Resolving DRM-free titles & caching official Steam achievement schemas...');
    const r = await api('/api/achievements/sync-schemas', { maxLookups: 60 });
    notify(r.message, !r.ok);
  } finally {
    syncSchemasBusy.value = false;
  }
}

const gogBatchBusy = ref(false);
async function enableAllOfflineGogAchievements() {
  gogBatchBusy.value = true;
  try {
    notify('Scanning installed standalone GOG games & enabling reversible Offline GOG Achievements...');
    const r = await api('/api/achievements/gog-offline/enable-all', {});
    notify(r?.message || 'Completed Offline GOG Achievements scan.', !r?.ok);
    loadTrophyConfig();
  } catch (err) {
    notify(`Batch GOG Achievements error: ${err?.message || err}`, true);
  } finally {
    gogBatchBusy.value = false;
  }
}

async function disableAllOfflineGogAchievements() {
  if (!(await askConfirm('Restore ALL original GOG Galaxy64.dll / Galaxy.dll backups (.ucc_orig) across every GOG game?', 'Restore Original GOG Galaxy DLLs'))) return;
  gogBatchBusy.value = true;
  try {
    const r = await api('/api/achievements/gog-offline/disable-all', {});
    notify(r?.message || 'Restored original GOG Galaxy DLLs.', !r?.ok);
    loadTrophyConfig();
  } catch (err) {
    notify(`Batch GOG restore error: ${err?.message || err}`, true);
  } finally {
    gogBatchBusy.value = false;
  }
}

async function restoreHdrBackups(localPath = '') {
  if (!localPath && !(await askConfirm('Restore ALL backed-up RenoDX .addon64.bak / .addon32.bak files?', 'Restore RenoDX Backups'))) return;
  modApplyBusy.value = localPath || 'restore-all';
  try {
    const r = await api('/api/mods/restore-hdr-bak', localPath ? { localPath } : {});
    notify(r?.message || 'Restored RenoDX backup(s).', !r?.ok);
    if (r?.ok) checkModUpdates();
  } finally {
    modApplyBusy.value = '';
  }
}

async function loadRemoteState() {
  try { remoteState.value = await api('/api/remote/state'); } catch {}
}

async function configRemote(enabled, regeneratePin = false) {
  remoteBusy.value = true;
  try {
    const r = await api('/api/remote/configure', { enabled, regeneratePin });
    remoteState.value = r;
    notify(r.running ? `Phone Couch Remote LIVE at ${r.url} (PIN: ${r.pin})` : (r.error || 'Phone Couch Remote disabled.'), !!r.error);
  } catch (err) {
    notify(err?.message || 'Remote configuration failed.', true);
  } finally {
    remoteBusy.value = false;
  }
}

async function checkModUpdates() {
  modCheckBusy.value = true;
  try {
    notify('Checking GitHub & RenoDX release servers for mod updates...');
    const r = await api('/api/mods/updates?refresh=1');
    if (r?.ok) {
      modUpdates.value = r;
      const avail = (r.coopMods || []).filter(x => x.hasUpdate).length + (r.hdrAddons || []).filter(x => x.hasUpdate).length;
      notify(`Mod Update Check complete: ${avail} update(s) available.`);
    }
  } catch (err) {
    notify(err?.message || 'Mod update check failed.', true);
  } finally {
    modCheckBusy.value = false;
  }
}

async function applyHdrUpdate(item) {
  modApplyBusy.value = item.id;
  try {
    const r = await api('/api/mods/update-apply', { localPath: item.localPath, sourceUrl: item.sourceUrl });
    notify(r.message, !r.ok);
    if (r.ok) checkModUpdates();
  } catch (err) {
    notify(err?.message || 'HDR shader update failed.', true);
  } finally {
    modApplyBusy.value = '';
  }
}

async function applyAllHdrUpdates() {
  modApplyBusy.value = 'all';
  try {
    notify('Downloading each unique upstream RenoDX shader once and updating all matching games (.bak protected)...');
    const r = await api('/api/mods/update-all-hdr', {});
    notify(r?.message || 'Batch HDR shader update completed.', !r?.ok);
    if (r?.ok) checkModUpdates();
  } catch (err) {
    notify(err?.message || 'Batch HDR shader update failed.', true);
  } finally {
    modApplyBusy.value = '';
  }
}

async function loadPcProfile() {
  try {
    const r = await api('/api/system/profile');
    if (r?.ok && r.profile) {
      pcProfileMeta.value = { profilePath: r.profilePath || '', isolatedMode: !!r.isolatedMode, readOnly: !!r.readOnly, profileState: r.profileState, warning: r.warning };
      pcProfile.value = { ...r.profile };
    }
  } catch {}
}

async function restoreProfile() {
  if (!(await askConfirm('Restore the last readable PC profile? UCC will preserve the damaged file alongside it.', 'Restore PC profile'))) return;
  profileBusy.value = true;
  try {
    const r = await api('/api/system/profile/restore-backup', {});
    notify(r?.message || 'Check the backup file.', !r?.ok);
    await loadPcProfile();
  } finally { profileBusy.value = false; }
}

async function savePcProfile() {
  if (!pcProfile.value) return;
  profileBusy.value = true;
  try {
    const r = await api('/api/system/profile', pcProfile.value);
    if (r?.ok) {
      if (r.profile) pcProfile.value = { ...r.profile };
      notify(r.message || 'Saved pc-profile.json!');
    } else {
      notify(r?.message || 'Failed to save pc-profile.json', true);
    }
  } finally {
    profileBusy.value = false;
  }
}

async function autodetectPcProfile() {
  profileBusy.value = true;
  try {
    const r = await api('/api/system/profile/autodetect', {});
    if (r?.ok && r.profile) {
      pcProfile.value = { ...r.profile };
      notify(r.message || 'Re-detected PC hardware & folders!');
    } else {
      notify(r?.message || 'Auto-detect failed', true);
    }
  } finally {
    profileBusy.value = false;
  }
}

async function loadAdmin() {
  try {
    store.adminState = await api('/api/system/admin-state');
  } catch {}
}

async function runRollback(path, whatIf) {
  if (!whatIf) {
    const leaf = String(path || '').split(/[\\/]/).pop() || path;
    if (!(await askConfirm(`Run REAL system rollback script '${leaf}'?\n\nThis will modify system/app settings. Tip: Use Dry-Run Preview (-WhatIf) first if you want to inspect changes safely.`, `Run Rollback Script (${leaf})`))) return;
  }
  store.consoleOpen = true;
  const r = await api('/api/system/rollback', { path, whatIf });
  rollbackModal.value = {
    title: whatIf ? 'Rollback Dry-Run Preview (-WhatIf — Nothing Changed)' : 'Rollback Output',
    output: r.message
  };
  refreshLogs();
}

onMounted(() => {
  loadNotifState();
  loadRemoteState();
  loadTrophyConfig();
  loadPcProfile();
  loadAdmin();
});
</script>

<template>
  <section class="view-pane">
    <!-- SUB-TAB 1: COMPANION & PATHS -->
    <template v-if="props.mode === 'setup'">
      <div v-if="!props.hideHeader" class="section-header">
        <div>
          <h1 class="section-title">Companion Setup, Paths &amp; Portable Machine Profile</h1>
          <p class="section-desc">
            1-click installer &amp; launcher for all 22 optional companion apps, canonical download folders across every media type, and your portable <code>pc-profile.json</code> vault &amp; network config.
          </p>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-amber" @click="switchTab('tab-cleanup')">Data Cleanup</button>
          <button class="btn btn-sm btn-cyan" @click="loadPcProfile"><BreezeIcon name="refresh" :size="11" /> Refresh</button>
        </div>
      </div>

      <PcReadinessCard />

      <CompanionSetupCard />

      <DownloadLocationsCard />

      <!-- PORTABLE MACHINE PROFILE (pc-profile.json — De-duplicated: Peak Nits linked to Displays & TV) -->
      <div v-if="pcProfile" class="card accent-cyan" style="margin-bottom:16px;">
        <div class="card-title">
          <span>Portable Machine Profile (<code>pc-profile.json</code>)</span>
          <div class="btn-row">
            <span class="badge badge-cyan">{{ pcProfile.machineName }}</span>
            <button class="btn btn-sm btn-cyan" :disabled="profileBusy || pcProfileMeta.readOnly" @click="autodetectPcProfile">
              {{ profileBusy ? '...' : 'Re-Auto-Detect' }}
            </button>
            <button class="btn btn-sm btn-emerald" :disabled="profileBusy || pcProfileMeta.readOnly" @click="savePcProfile">
              Save Profile
            </button>
          </div>
        </div>
        <div class="card-sub">
          <div v-if="pcProfileMeta.readOnly || pcProfileMeta.warning" role="alert" style="color:var(--amber);margin:8px 0">
            {{ pcProfileMeta.warning || (pcProfileMeta.profileState === 'backup' ? 'Using the last readable backup. The original profile is untouched.' : 'The PC profile is unreadable. Saving is paused to protect your original file.') }}
            <button v-if="pcProfileMeta.profileState === 'backup'" class="btn btn-sm" :disabled="profileBusy" @click="restoreProfile">Review restore</button>
          </div>
          Hardware vaults, Steam ID &amp; LG TV network discovery stored in <code>{{ pcProfileMeta.profilePath }}</code> so the app runs cleanly on any Windows PC without hardcoded paths.
        </div>
        <div class="grid-2" style="margin-bottom:0;">
          <div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Primary Game Vault</div>
                <div class="setting-hint">Used by Hydra extractor, mods &amp; vault checks</div>
              </div>
              <input type="text" class="input" style="width:260px;padding:5px 9px;" v-model="pcProfile.primaryGameVault" />
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Archive HDD Film Root</div>
                <div class="setting-hint">Optional cold storage (skipped on fast scans)</div>
              </div>
              <input type="text" class="input" style="width:260px;padding:5px 9px;" v-model="pcProfile.archiveFilmRoot" placeholder="Optional (archive path)" />
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Save Backup Vault Root</div>
                <div class="setting-hint">Supports portable tokens like <code>{GameToolsDir}\SaveBackups</code></div>
              </div>
              <input type="text" class="input" style="width:260px;padding:5px 9px;" v-model="pcProfile.saveBackupRoot" placeholder="{GameToolsDir}\SaveBackups" />
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">System State &amp; RTSS Folder</div>
                <div class="setting-hint">Consolidated state vault (default <code>{GameToolsDir}\SystemState</code>)</div>
              </div>
              <input type="text" class="input" style="width:260px;padding:5px 9px;" v-model="pcProfile.systemStateDir" placeholder="{GameToolsDir}\SystemState" />
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Steam Folder &amp; User ID</div>
                <div class="setting-hint">Auto-detected from registry &amp; loginusers.vdf</div>
              </div>
              <div style="display:flex;gap:6px;">
                <input type="text" class="input" style="width:170px;padding:5px 9px;" v-model="pcProfile.steamRoot" />
                <input type="text" class="input" style="width:94px;padding:5px 9px;" v-model="pcProfile.activeSteamUserId" placeholder="User ID" />
              </div>
            </div>
          </div>
          <div>
            <div class="setting-row">
              <div>
                <div class="setting-label">LG OLED TV IP &amp; MAC</div>
                <div class="setting-hint">Used for Wake-on-LAN &amp; DHCP IP recovery</div>
              </div>
              <div style="display:flex;gap:6px;">
                <input type="text" class="input" style="width:128px;padding:5px 8px;" v-model="pcProfile.lgTvIp" placeholder="LAN IP" />
                <input type="text" class="input" style="width:146px;padding:5px 8px;" v-model="pcProfile.lgTvMac" placeholder="AA:BB:CC:DD:EE:FF" />
              </div>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">3-Tier HDR Peak Nits</div>
                <div class="setting-hint">Current: {{ pcProfile.peakNitsDesk4k }} / {{ pcProfile.peakNitsDesk480 }} / {{ pcProfile.peakNitsTv }} nits</div>
              </div>
              <button class="btn btn-sm btn-gold" @click="switchTab('tab-displays')">Edit in Displays &amp; TV →</button>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Do Not Wake Archive HDD</div>
                <div class="setting-hint">Avoid spinning cold drives during fast scans</div>
              </div>
              <label class="switch"><input type="checkbox" v-model="pcProfile.disableArchiveHddWake" /><span class="slider-tog"></span></label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Auto-Add Completed Downloads to Libraries</div>
                <div class="setting-hint">Instantly indexes new Movies, TV Episodes, Music &amp; Games</div>
              </div>
              <label class="switch"><input type="checkbox" v-model="pcProfile.autoIngestDownloadsToLibrary" /><span class="slider-tog"></span></label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Auto-Rescan on Device / Driver Changes</div>
                <div class="setting-hint">Refreshes Drivers &amp; Devices on PnP hotplug &amp; driver updates</div>
              </div>
              <label class="switch"><input type="checkbox" v-model="pcProfile.autoRescanOnHardwareAndDriverEvents" /><span class="slider-tog"></span></label>
            </div>
          </div>
        </div>
      </div>

      <Wave7PortabilityStudioPanel v-if="!props.hidePortabilityPanel" @profile-changed="loadPcProfile" />
    </template>

    <!-- SUB-TAB 2: AUTOMATIONS, TROPHIES & MOD UPDATER -->
    <template v-else-if="['automations', 'watchers_only', 'trophies', 'mod_updater'].includes(props.mode)">
      <div v-if="!props.hideHeader && props.mode === 'automations'" class="section-header">
        <div>
          <h1 class="section-title">Native Automations, Trophy Overlay &amp; Mod Updater</h1>
          <p class="section-desc">
            Zero-overhead C# background automations (Windows login auto-start, 0-nit OLED burn-in shield, Auto Genre EQ, controller chords), live OLED achievement toasts, and RenoDX/Co-Op mod updater.
          </p>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" @click="loadTrophyConfig();"><BreezeIcon name="refresh" :size="11" /> Refresh</button>
        </div>
      </div>

      <WatchersControlCard v-if="props.mode === 'automations' || props.mode === 'watchers_only'" />

      <!-- LIVE ACHIEVEMENT TROPHY POP-UP OVERLAY -->
      <div v-if="props.mode === 'automations' || props.mode === 'trophies'" class="card accent-gold" style="margin-bottom:16px;">
        <div class="card-title">
          <span>Live Achievement Trophy Pop-Up Overlay (Borderless/Windowed Games + OLED TV)</span>
          <div class="btn-row">
            <span v-if="trophyState" class="badge badge-emerald">Watching {{ trophyState.watchedFolders?.length || 0 }} Folder(s) • {{ trophyState.baselineEmuApps || 0 }} Emu / {{ trophyState.baselineSteamApps || 0 }} Steam</span>
            <span v-if="trophyState?.lastError" class="badge badge-rose" :title="trophyState.lastError">Error</span>
            <button class="btn btn-sm btn-emerald" :disabled="gogBatchBusy" title="Auto-enables NemirtingasGalaxyEmu (with .ucc_orig backup &amp; PE export verification) on all compatible standalone GOG games so achievements save locally &amp; trigger live popups" @click="enableAllOfflineGogAchievements">{{ gogBatchBusy ? 'Enabling GOG…' : 'Enable Offline GOG Achievements (All)' }}</button>
            <button class="btn btn-sm btn-amber" :disabled="gogBatchBusy" title="Restores original Galaxy64.dll / Galaxy.dll from .ucc_orig across all standalone GOG games" @click="disableAllOfflineGogAchievements">Restore All Original GOG DLLs</button>
            <button class="btn btn-sm btn-cyan" :disabled="syncSchemasBusy" @click="syncNonSteamSchemas">{{ syncSchemasBusy ? 'Syncing...' : 'Sync Non-Steam Schemas' }}</button>
            <button class="btn btn-sm btn-cyan" @click="testTrophyPopup">Test Trophy Pop-Up Now</button>
          </div>
        </div>
        <div class="card-sub">
          Click-through, non-focus-stealing OLED trophy toast with real Steam icons, descriptions &amp; chime — dynamically auto-attaches to RUNE, CODEX, TENOKE, SKIDROW, EMPRESS, Goldberg, GSE, OnlineFix, SmartSteamEmu, Offline GOG (NemirtingasGalaxyEmu / GOG Galaxy DB), Offline Epic, direct saves (SOR4 / Lies of P / Celeste), and Steam games with zero restart required.
        </div>
        <div class="grid-2" style="margin-bottom:0;">
          <div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Enable Live Achievement Pop-Up Overlay</div>
                <div class="setting-hint">0% GPU overhead • Never steals game focus or triggers anti-cheat</div>
              </div>
              <label class="switch"><input type="checkbox" v-model="trophyCfg.enabled" @change="saveTrophyConfig" /><span class="slider-tog"></span></label>
            </div>
            <div class="setting-row">
              <div class="setting-label">Screen Corner</div>
              <select class="select" v-model="trophyCfg.corner" @change="saveTrophyConfig">
                <option value="bottom-right">↘ Bottom-Right (Recommended)</option>
                <option value="top-right">↗ Top-Right (PS5 Style)</option>
                <option value="bottom-left">↙ Bottom-Left</option>
                <option value="top-left">↖ Top-Left</option>
              </select>
            </div>
            <div class="setting-row">
              <div class="setting-label">Trophy Unlock Chime</div>
              <select class="select" v-model="trophyCfg.soundStyle" @change="saveTrophyConfig">
                <option value="ps5">PS5 Crystal Shimmer</option>
                <option value="xbox">Xbox Warm Chord</option>
                <option value="arcade">Classic Arcade Ding</option>
                <option value="platinum_chime">PlayStation Platinum Chime</option>
                <option value="souls_victory">Souls Victory Fanfare</option>
                <option value="zelda_chest">Retro Discovery Fanfare</option>
                <option value="synth_pulse">Neon Synth Pulse</option>
                <option value="gentle_bell">Gentle Couch Bell</option>
                <option value="silent">Silent (Visual Only)</option>
                <option v-if="trophyCfg.soundStyle && !['ps5','xbox','arcade','platinum_chime','souls_victory','zelda_chest','synth_pulse','gentle_bell','silent'].includes(trophyCfg.soundStyle)" :value="trophyCfg.soundStyle">
                  Custom Audio ({{ String(trophyCfg.soundStyle).split(/[\\/]/).pop() }})
                </option>
              </select>
            </div>
          </div>
          <div>
            <div class="slider-group">
              <div class="slider-head"><span>Display Duration</span><span>{{ trophyCfg.durationSec }}s</span></div>
              <input type="range" style="width:100%;" min="2.5" max="10" step="0.5" v-model.number="trophyCfg.durationSec" @change="saveTrophyConfig" />
            </div>
            <div class="slider-group">
              <div class="slider-head"><span>Chime Volume</span><span>{{ trophyCfg.volumePct }}%</span></div>
              <input type="range" style="width:100%;" min="0" max="100" step="5" v-model.number="trophyCfg.volumePct" @change="saveTrophyConfig" />
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Watch All Emulators, TENOKE, SKIDROW, EMPRESS, Offline GOG &amp; Epic</div>
                <div class="setting-hint">Auto-discovers newly created save folders every 15s &amp; on game launch (works immediately on fresh Friend PCs)</div>
              </div>
              <label class="switch"><input type="checkbox" v-model="trophyCfg.watchEmulators" @change="saveTrophyConfig" /><span class="slider-tog"></span></label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Watch Native Steam Games (UserGameStats)</div>
                <div class="setting-hint">Custom OLED toasts when Steam Overlay is OFF</div>
              </div>
              <label class="switch"><input type="checkbox" v-model="trophyCfg.watchSteamNative" @change="saveTrophyConfig" /><span class="slider-tog"></span></label>
            </div>
          </div>
        </div>
        <div v-if="trophyState?.recentUnlocks?.length" style="border-top:1px solid var(--border-subtle);margin-top:8px;padding-top:8px;display:flex;gap:6px;flex-wrap:wrap;">
          <span style="font-size:11px;color:var(--text-muted);align-self:center;">Recent Pop-Ups:</span>
          <span v-for="(u, i) in trophyState.recentUnlocks.slice(0, 5)" :key="i" class="badge badge-gold">
            {{ u.title }} ({{ u.source }} • {{ u.unlockedAt }})
          </span>
        </div>
      </div>

      <!-- IN-APP CO-OP & HDR MOD UPDATER (Deduplicated: Mobile Couch Remote lives in Hotkeys, Chords & Remote) -->
      <div v-if="props.mode === 'automations' || props.mode === 'mod_updater'" style="margin-bottom:16px;">
        <div class="card accent-lime">
          <div class="card-title">
            <span>In-App Co-Op &amp; HDR Mod Updater (Backup-Protected)</span>
            <div class="btn-row">
              <button
                v-if="(modUpdates?.hdrAddons || []).some(x => x.hasUpdate)"
                class="btn btn-sm btn-emerald"
                :disabled="modApplyBusy === 'all'"
                @click="applyAllHdrUpdates"
              >
                {{ modApplyBusy === 'all' ? 'Updating All...' : '1-Click Update All RenoDX Shaders (.bak)' }}
              </button>
              <button class="btn btn-sm btn-amber" :disabled="!!modApplyBusy" @click="restoreHdrBackups('')">
                Restore All .bak
              </button>
              <button class="btn btn-sm btn-lime" :disabled="modCheckBusy" @click="checkModUpdates">
                {{ modCheckBusy ? 'Checking...' : 'Check Updates Now' }}
              </button>
            </div>
          </div>
          <div class="card-sub">Checks GitHub releases for Single-Instance Co-Op mods + RenoDX snapshot addons (saves a <code>.bak</code> copy before updating).</div>
          <div v-if="!modUpdates" style="font-size:12px;color:var(--text-muted);padding:8px 0;">
            Click <strong>Check Updates Now</strong> to compare installed Co-Op &amp; RenoDX HDR builds against upstream releases.
          </div>
          <div v-else style="max-height:210px;overflow-y:auto;display:flex;flex-direction:column;gap:6px;padding-right:4px;">
            <div v-for="m in modUpdates.coopMods" :key="m.id" style="display:flex;justify-content:space-between;align-items:center;gap:8px;background:var(--surface-row);padding:6px 9px;border-radius:7px;font-size:11.5px;">
              <div><strong>{{ m.game }}</strong> — {{ m.modName }} ({{ m.currentVersion }} → {{ m.latestVersion }})</div>
              <span class="badge" :class="m.hasUpdate ? 'badge-gold' : 'badge-emerald'">{{ m.status }}</span>
            </div>
            <div v-for="h in modUpdates.hdrAddons" :key="h.id" style="display:flex;justify-content:space-between;align-items:center;gap:8px;background:var(--surface-row);padding:6px 9px;border-radius:7px;font-size:11.5px;">
              <div style="min-width:0;flex:1;"><strong>{{ h.game }}</strong> — {{ h.modName }} ({{ h.localSizeKb }} KB vs {{ h.remoteSizeKb }} KB)</div>
              <div class="btn-row">
                <button v-if="h.hasUpdate" class="btn btn-sm btn-cyan" style="padding:2px 8px;font-size:10.5px;" :disabled="modApplyBusy === h.id" @click="applyHdrUpdate(h)">
                  {{ modApplyBusy === h.id ? '...' : 'Update (.bak)' }}
                </button>
                <span v-else class="badge badge-emerald">{{ h.status }}</span>
                <button class="btn btn-sm btn-amber" style="padding:2px 8px;font-size:10.5px;" :disabled="!!modApplyBusy" @click="restoreHdrBackups(h.localPath)">Restore .bak</button>
              </div>
            </div>
          </div>
        </div>
      </div>
    </template>

    <!-- SUB-TAB 3: POPUPS, ROLLBACK & SAFETY -->
    <template v-else>
      <div class="section-header">
        <div>
          <h1 class="section-title">Zero-Distraction Popups, Rollback Vault &amp; Safety</h1>
          <p class="section-desc">
            Silence intrusive Windows, Game Bar, AMD &amp; mod banners while keeping 100% transparency and <code>-WhatIf</code> dry-run rollback checkpoints.
          </p>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" @click="launchTool('verifyAfterBios')">Verify After BIOS</button>
          <button class="btn btn-sm btn-cyan" @click="loadAdmin"><BreezeIcon name="refresh" :size="11" /> Refresh Checkpoints</button>
        </div>
      </div>

      <!-- ZERO-DISTRACTION NOTIFICATION & POPUP CONTROL DECK -->
      <div class="card accent-purple" style="margin-bottom:16px;">
        <div class="card-title">
          <span>Live Event Pop-Ups, Auto-Refresh &amp; Notification Control Deck (In-App + Tray + Windows 11)</span>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-cyan" @click="store.eventDrawerOpen = true; store.unreadEventCount = 0">
              Open All Applied &amp; Feed ({{ store.liveEvents.length }})
            </button>
            <button class="btn btn-sm btn-teal" @click="api('/api/events/test', { kind: 'applied' })">
              Test Pop-Up
            </button>
            <button class="btn btn-sm btn-rose" @click="updateNotifPolicy({ silenceEverythingNow: true })">
              Silence Every Popup System-Wide Now
            </button>
            <button class="btn btn-sm btn-emerald" @click="updateNotifPolicy({ restoreAllPopups: true })">
              Restore All Popups
            </button>
          </div>
        </div>
        <div class="card-sub">
          Rich event cards tell you immediately when downloads start/finish or when tweaks/settings are applied (with Before → After diffs, auto-refreshed libraries &amp; 1-click Undo) — and every single category or the master switch can be toggled OFF anytime:
        </div>
        <div class="grid-2" style="margin-bottom:10px;">
          <div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Master Live Event Pop-Ups</div>
                <div class="setting-hint">1-click toggle for all floating event pop-up cards (All Applied feed still records everything)</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="!!store.notifState.popupsMasterEnabled" @change="updateNotifPolicy({ popupsMasterEnabled: $event.target.checked })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">In-App Pop-Up Style</div>
                <div class="setting-hint">Rich Event Cards show Before → After, applied steps, Jump &amp; Undo</div>
              </div>
              <select class="select" :value="store.notifState.uiMode" @change="updateNotifPolicy({ uiMode: $event.target.value })">
                <option value="rich_popup">Rich Event Pop-Up Cards (Default)</option>
                <option value="minimal_toast">Compact 1.7s Pill</option>
                <option value="errors_only">Pop-Up on Errors Only</option>
                <option value="silent_inline">Silent Inline Top-Bar Only</option>
              </select>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Desktop Tray Toast When Minimized</div>
                <div class="setting-hint">Native Windows tray toast when UCC is minimized (never interrupts fullscreen games)</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.desktopToastWhenMinimized !== false" @change="updateNotifPolicy({ desktopToastWhenMinimized: $event.target.checked })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Auto-Refresh Related Libraries &amp; Counters</div>
                <div class="setting-hint">Automatically updates Movies, TV, Music, Games, Companions &amp; Queue when events finish</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.autoRefreshRelatedViews !== false" @change="updateNotifPolicy({ autoRefreshRelatedViews: $event.target.checked })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Event Sound Chimes</div>
                <div class="setting-hint">Subtle chime on finished downloads &amp; scenes (auto-muted during fullscreen games)</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.popupSoundEnabled !== false" @change="updateNotifPolicy({ popupSoundEnabled: $event.target.checked })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Pop-Up Corner &amp; Duration</div>
                <div class="setting-hint">Hovering any card pauses auto-dismiss</div>
              </div>
              <div class="btn-row">
                <select class="select" :value="store.notifState.popupPosition || 'bottom-right'" @change="updateNotifPolicy({ popupPosition: $event.target.value })">
                  <option value="bottom-right">Bottom Right</option>
                  <option value="top-right">Top Right</option>
                  <option value="bottom-left">Bottom Left</option>
                  <option value="top-left">Top Left</option>
                </select>
                <select class="select" :value="store.notifState.popupDurationSec || 6" @change="updateNotifPolicy({ popupDurationSec: Number($event.target.value) })">
                  <option :value="4">4s</option>
                  <option :value="6">6s</option>
                  <option :value="8">8s</option>
                  <option :value="12">12s</option>
                </select>
              </div>
            </div>
          </div>
          <div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Category: Download &amp; Install Started</div>
                <div class="setting-hint">Pop up when any download, torrent, music, patch or companion starts</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.categories?.downloadStarted !== false" @change="updateNotifPolicy({ categories: { downloadStarted: $event.target.checked } })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Category: Download &amp; Install Finished</div>
                <div class="setting-hint">Pop up when completed + Jump button to the new library item</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.categories?.downloadFinished !== false" @change="updateNotifPolicy({ categories: { downloadFinished: $event.target.checked } })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Category: Settings, Tweaks &amp; Fixes Applied</div>
                <div class="setting-hint">Shows Before → After diff &amp; 1-click Undo button</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.categories?.actionApplied !== false" @change="updateNotifPolicy({ categories: { actionApplied: $event.target.checked } })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Category: Auto-Tune &amp; Occasion Scenes</div>
                <div class="setting-hint">Shows applied GPU, HDR, Display &amp; Audio stack</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.categories?.sceneAutotune !== false" @change="updateNotifPolicy({ categories: { sceneAutotune: $event.target.checked } })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Category: Hardware, Audio &amp; Display Switches</div>
                <div class="setting-hint">GPU profile, audio default, mic &amp; display changes</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.categories?.hardwareAudioDisplay !== false" @change="updateNotifPolicy({ categories: { hardwareAudioDisplay: $event.target.checked } })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Category: Path Doctor &amp; Volume GUID Auto-Heals</div>
                <div class="setting-hint">Pop up when moved folders, drive letters or broken .lnk shortcuts heal</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.categories?.pathHealed !== false" @change="updateNotifPolicy({ categories: { pathHealed: $event.target.checked } })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Category: Local AI 0-VRAM Game-Launch Guard</div>
                <div class="setting-hint">Pop up when 100% of Local AI GPU VRAM is evicted for a 3D game</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.categories?.vramAutoUnload !== false" @change="updateNotifPolicy({ categories: { vramAutoUnload: $event.target.checked } })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Category: NVMe Thermal &amp; Storage Health</div>
                <div class="setting-hint">Pop up when an NVMe SSD crosses your thermal alert threshold</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.categories?.storageThermalHealth !== false" @change="updateNotifPolicy({ categories: { storageThermalHealth: $event.target.checked } })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Category: Portable SSD Mode, Blueprints &amp; Cross-PC Sync</div>
                <div class="setting-hint">Pop up on Portable Mode switches, Ludusavi syncs &amp; encrypted Cross-PC imports</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.categories?.portableAndSync !== false" @change="updateNotifPolicy({ categories: { portableAndSync: $event.target.checked } })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Category: Errors, Warnings &amp; Faults</div>
                <div class="setting-hint">Failed downloads, thermal spikes &amp; background faults</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="store.notifState.categories?.errorWarning !== false" @change="updateNotifPolicy({ categories: { errorWarning: $event.target.checked } })" />
                <span class="slider-tog"></span>
              </label>
            </div>
          </div>
        </div>
        <div class="grid-2" style="margin-bottom:0;padding-top:10px;border-top:1px solid var(--border);">
          <div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Silence Windows 11 System Toast Popups &amp; Chimes</div>
                <div class="setting-hint">Blocks corner Windows action-center popups mid-movie or mid-boss</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="!!store.notifState.windowsToastsSilenced" @change="updateNotifPolicy({ windowsToastsSilenced: $event.target.checked })" />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Silence Xbox Game Bar Startup Tips</div>
                <div class="setting-hint">Suppresses "Press Win+G" popup banners when games start</div>
              </div>
              <label class="switch">
                <input type="checkbox" :checked="!!store.notifState.gameBarSilenced" @change="updateNotifPolicy({ gameBarSilenced: $event.target.checked })" />
                <span class="slider-tog"></span>
              </label>
            </div>
          </div>
          <div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Silence AMD Adrenalin Corner Toasts</div>
                <div class="setting-hint">Suppresses Radeon Adrenalin startup overlay toasts independently</div>
              </div>
              <label class="switch">
                <input
                  type="checkbox"
                  :checked="!!store.notifState.amdToastsSilenced"
                  @change="updateNotifPolicy({ amdToastsSilenced: $event.target.checked })"
                />
                <span class="slider-tog"></span>
              </label>
            </div>
            <div class="setting-row">
              <div>
                <div class="setting-label">Silence PowerShell Script Balloon Popups</div>
                <div class="setting-hint">Suppresses <code>GameTools</code> script balloon popups independently</div>
              </div>
              <label class="switch">
                <input
                  type="checkbox"
                  :checked="!!store.notifState.scriptPopupsSilenced"
                  @change="updateNotifPolicy({ scriptPopupsSilenced: $event.target.checked })"
                />
                <span class="slider-tog"></span>
              </label>
            </div>
          </div>
        </div>
      </div>

      <!-- COMPLETE ROLLBACK & CHECKPOINT VAULT -->
      <div class="card accent-amber">
        <div class="card-title"><span>Complete Rollback &amp; Checkpoint Vault (Undo-*.ps1)</span></div>
        <div class="card-sub">Click <strong>-WhatIf</strong> to inspect dry-run changes safely without modifying anything, or <strong>Revert</strong> to roll back.</div>
        <div style="max-height:440px;overflow-y:auto;">
          <div v-for="rb in (store.adminState?.rollbacks || [])" :key="rb.fullPath" class="setting-row">
            <div>
              <div class="setting-label">{{ rb.name }} <span v-if="rb.needsAdmin" class="badge badge-gold">Admin</span></div>
              <div class="setting-hint">{{ rb.location }} • {{ rb.modified }}</div>
            </div>
            <div class="btn-row">
              <button v-if="rb.supportsWhatIf" class="btn btn-sm btn-cyan" @click="runRollback(rb.fullPath, true)">-WhatIf</button>
              <button class="btn btn-sm btn-amber" @click="runRollback(rb.fullPath, false)">Revert</button>
            </div>
          </div>
        </div>
      </div>
    </template>

    <!-- Rollback Output Modal -->
    <div v-if="rollbackModal" class="modal-backdrop" @click.self="rollbackModal = null">
      <div class="modal-box wide">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
          <h3 style="font-size:16px;font-weight:800;">{{ rollbackModal.title }}</h3>
          <button class="btn btn-sm btn-rose" @click="rollbackModal = null" title="Close"><BreezeIcon name="x" :size="12" /></button>
        </div>
        <pre style="white-space:pre-wrap;font-family:Consolas,monospace;font-size:12px;background:var(--bg-input);padding:12px;border-radius:8px;max-height:55vh;overflow-y:auto;">{{ rollbackModal.output }}</pre>
      </div>
    </div>
  </section>
</template>

<style scoped>
.qr-wrap :deep(svg) {
  width: 100%;
  height: 100%;
  display: block;
}
</style>
