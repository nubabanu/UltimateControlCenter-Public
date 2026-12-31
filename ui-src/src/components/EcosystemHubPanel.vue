<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { startVisibilityAwarePoll } from '../utils/visibilityPoll';
import { store, api, notify, sendHostMsg, openExternalUrl, switchTab } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';
import Wave5CloudPerksStudioPanel from './Wave5CloudPerksStudioPanel.vue';
import Wave6OpenMediaHubPanel from './Wave6OpenMediaHubPanel.vue';
import DevOpsFrameworkAndCloudStudioPanel from './DevOpsFrameworkAndCloudStudioPanel.vue';

const props = defineProps({
  forcedSection: { type: String, default: '' } // '' | profiles | remote | voice | sounds | updates | wave5 | wave6
});

const internalSub = ref('profiles');
const sub = computed({
  get: () => props.forcedSection || internalSub.value,
  set: (v) => { internalSub.value = v; }
});

// 1. Household Multi-Account Switcher
const profiles = ref(null);
const newProf = ref({ id: '', displayName: '', role: 'member', steamId64: '', steamAccountName: '', epicAccountLabel: '', controllerPreset: 'default', coupleTasteWeight: 1.0, includeInWishlistRadar: true, colorHue: 'cyan' });

// 2. Mobile Couch Remote PWA & Voice + Alerts
const rv = ref(null);
const voiceInput = ref('');
const voiceBusy = ref(false);
const lastVoiceRes = ref(null);
const listeningMic = ref(false);
const localMicBusy = ref(false);
const pttRecording = ref(false);
const pttTranscribing = ref(false);
const pttLevelPct = ref(0);
const pttElapsedSec = ref(0);
const installingWhisper = ref(false);
let pttTimer = null;

// 3. Freesound & Offline Sound-Theme Studio
const mediaCfg = ref(null);
const fsQuery = ref('achievement chime');
const fsResults = ref([]);
const fsSlot = ref('achievement');
const fsVol = ref(70);
const localSoundPath = ref('');

// 4. Opt-In Sentry Telemetry & In-App Self-Updater
const telemetry = ref(null);
const updater = ref(null);
const checkRes = ref(null);
const checkingUpd = ref(false);

const managedBuild = computed(() => /developer/i.test(updater.value?.edition || ''));
let checkGeneration = 0;
const sourceSnapshot = ref('');
const unsavedSource = computed(() => !!sourceSnapshot.value && JSON.stringify(updater.value?.config) !== sourceSnapshot.value);
async function loadAll() {
  const request = checkGeneration;
  try {
    const [p, r, m, t, u] = await Promise.all([
      api('/api/ecosystem/profiles/state'),
      api('/api/ecosystem/remote-voice/status'),
      api('/api/ecosystem/media-deals/config'),
      api('/api/ecosystem/telemetry/status'),
      api('/api/ecosystem/updater/status')
    ]);
    if (p?.ok) {
      profiles.value = p;
      store.householdProfiles = p;
    }
    if (r?.ok) rv.value = r;
    if (m?.ok) {
      mediaCfg.value = m;
      if (typeof m.config?.eventSoundVolumePct === 'number') fsVol.value = m.config.eventSoundVolumePct;
    }
    if (t?.ok) telemetry.value = t;
    if (u?.ok && request === checkGeneration && !unsavedSource.value) {
      updater.value = u;
      sourceSnapshot.value = JSON.stringify(u.config);
      checkRes.value = u.lastCheck;
      transfer.value = u.transfer;
    }
  } catch {}
}

const SOUND_SLOTS = [
  { id: 'achievement', label: 'Achievement Unlock' },
  { id: 'download_complete', label: 'Download Complete' },
  { id: 'friend_online', label: 'Friend Online' },
  { id: 'thermal_alert', label: 'Thermal Warning' },
  { id: 'scene_switch', label: 'Scene Switch' }
];

async function switchProfile(id, forceSteamSwitch = null) {
  const payload = { profileId: id };
  if (forceSteamSwitch !== null) payload.switchSteamAutoLogin = !!forceSteamSwitch;
  const r = await api('/api/ecosystem/profiles/switch', payload);
  if (r?.state) {
    profiles.value = r.state;
    store.householdProfiles = r.state;
  }
  window.dispatchEvent(new CustomEvent('ucc-profile-changed', { detail: r?.state }));
  notify(r?.message || 'Switched profile.', !r?.ok);
}

async function importAllDiscoveredAccounts() {
  const steam = profiles.value?.discoveredSteamAccounts || [];
  const existingSteamIds = new Set((profiles.value?.profiles || []).map(p => String(p.steamId64 || '')));
  let added = 0;
  for (const sa of steam) {
    if (!sa.steamId64 || existingSteamIds.has(String(sa.steamId64))) continue;
    const r = await api('/api/ecosystem/profiles/upsert', {
      displayName: sa.personaName || sa.accountName || `Steam ${sa.steamId64}`,
      role: 'member',
      steamId64: sa.steamId64,
      steamAccountName: sa.accountName || '',
      includeInWishlistRadar: true,
      coupleTasteWeight: 1.0
    });
    if (r?.ok) { profiles.value = r; store.householdProfiles = r; added++; }
  }
  notify(added > 0 ? `Imported ${added} discovered local Steam account(s)!` : 'All discovered local Steam accounts are already imported.');
}

async function toggleWishlistForAllProfiles(val) {
  for (const p of (profiles.value?.profiles || [])) {
    const r = await api('/api/ecosystem/profiles/upsert', { ...p, includeInWishlistRadar: !!val });
    if (r?.ok) profiles.value = r;
  }
  notify(`${val ? 'Enabled' : 'Disabled'} Wishlist Deal Radar across all profiles.`);
}
async function saveProfileSettings() {
  const r = await api('/api/ecosystem/profiles/settings', {
    enabled: profiles.value.enabled,
    switchSteamAutoLoginOnProfileChange: profiles.value.switchSteamAutoLoginOnProfileChange,
    showDuplicateOwnershipBadges: profiles.value.showDuplicateOwnershipBadges,
    showProfilePillInTopBar: profiles.value.showProfilePillInTopBar,
    autoApplyCoupleTasteWeight: profiles.value.autoApplyCoupleTasteWeight,
    autoApplyControllerPreset: profiles.value.autoApplyControllerPreset
  });
  if (r?.ok) {
    profiles.value = r;
    store.householdProfiles = r;
    window.dispatchEvent(new CustomEvent('ucc-profile-changed', { detail: r }));
    notify('Saved Household Profile settings.');
  }
}
function startEditProfile(p) {
  newProf.value = {
    id: p.id || '',
    displayName: p.displayName || '',
    role: p.role || 'member',
    steamId64: p.steamId64 || '',
    steamAccountName: p.steamAccountName || '',
    epicAccountLabel: p.epicAccountLabel || '',
    controllerPreset: p.controllerPreset || 'default',
    coupleTasteWeight: p.coupleTasteWeight ?? 1.0,
    includeInWishlistRadar: p.includeInWishlistRadar !== false,
    colorHue: p.colorHue || 'cyan'
  };
}
function resetProfileForm() {
  newProf.value = { id: '', displayName: '', role: 'member', steamId64: '', steamAccountName: '', epicAccountLabel: '', controllerPreset: 'default', coupleTasteWeight: 1.0, includeInWishlistRadar: true, colorHue: 'cyan' };
}
async function addProfile() {
  if (!newProf.value.displayName.trim()) return;
  const r = await api('/api/ecosystem/profiles/upsert', newProf.value);
  if (r?.ok) {
    profiles.value = r;
    window.dispatchEvent(new CustomEvent('ucc-profile-changed', { detail: r }));
    resetProfileForm();
    notify('Saved household profile.');
  }
}
async function deleteProfile(id) {
  if (!(await askConfirm('Remove this household profile?', 'Remove Household Profile'))) return;
  const r = await api('/api/ecosystem/profiles/delete', { id });
  if (r?.ok) {
    profiles.value = r;
    window.dispatchEvent(new CustomEvent('ucc-profile-changed', { detail: r }));
    notify('Profile removed.');
  }
  else notify(r?.message || 'Cannot delete.', true);
}

// Mobile Remote + Voice + Alerts
async function saveRvConfig(rotatePin = false, saveRemote = false) {
  if (!rv.value?.config) return;
  const { remoteEnabled, remotePin, requirePin, telemetryRefreshMs, ...preferences } = rv.value.config;
  const payload = rotatePin ? { rotatePin } : saveRemote ? { saveRemote, remoteEnabled, remotePin, requirePin, telemetryRefreshMs } : preferences;
  const r = await api('/api/ecosystem/remote-voice/config', payload);
  if (r?.ok) {
    rv.value = r;
    notify(rotatePin ? 'Rotated Mobile Remote PIN!' : saveRemote && remoteEnabled && !r.lanListenerRunning ?
      'Remote saved. Start sharing in Friends & Party when you want to connect.' : 'Settings saved.');
  } else notify(r?.message || 'Settings could not be saved.', true);
}
async function runVoiceCommand() {
  if (!voiceInput.value.trim() || voiceBusy.value) return;
  voiceBusy.value = true;
  try {
    const r = await api('/api/ecosystem/voice/command', { transcript: voiceInput.value });
    lastVoiceRes.value = r;
    notify(r?.replyText || 'Voice command finished.', !r?.ok);
    voiceInput.value = '';
    const st = await api('/api/ecosystem/remote-voice/status');
    if (st?.ok) rv.value = st;
  } finally { voiceBusy.value = false; }
}
async function listenLocalOfflineMic() {
  if (localMicBusy.value) return;
  localMicBusy.value = true;
  notify(`Recording ${rv.value?.config?.localMicCaptureSeconds || 5}s from your Windows microphone...`);
  try {
    const r = await api('/api/ecosystem/voice/listen', { durationSec: rv.value?.config?.localMicCaptureSeconds || 5 });
    lastVoiceRes.value = r;
    notify(r?.message || r?.replyText || 'Local voice capture finished.', !r?.ok);
    const st = await api('/api/ecosystem/remote-voice/status');
    if (st?.ok) rv.value = st;
  } finally { localMicBusy.value = false; }
}
async function startBrowserMic() {
  const SR = window.SpeechRecognition || window.webkitSpeechRecognition;
  if (!SR) { notify('Web Speech API not available in this WebView — use Interactive Speak (Offline Whisper) or your phone remote mic!', true); return; }
  const rec = new SR();
  const langCode = rv.value?.config?.voiceLanguage || 'auto';
  rec.lang = langCode === 'tr' ? 'tr-TR' : (langCode === 'de' ? 'de-DE' : 'en-US');
  listeningMic.value = true;
  rec.onresult = (e) => {
    listeningMic.value = false;
    voiceInput.value = e.results[0][0].transcript;
    runVoiceCommand();
  };
  rec.onerror = () => { listeningMic.value = false; notify('Voice listen cancelled.'); };
  rec.onend = () => { listeningMic.value = false; };
  rec.start();
}

function clearPttTimer() {
  if (pttTimer) {
    clearInterval(pttTimer);
    pttTimer = null;
  }
}

async function installWhisperEngine(tier = 'base') {
  if (installingWhisper.value) return;
  installingWhisper.value = true;
  notify(`Installing Offline Multilingual Whisper (${tier.toUpperCase()}) for Turkish / German / English…`);
  try {
    const r = await api('/api/ecosystem/voice/install-whisper', { tier });
    notify(r?.message || 'Offline Whisper engine ready.', !r?.ok);
    const st = await api('/api/ecosystem/remote-voice/status');
    if (st?.ok) rv.value = st;
  } finally {
    installingWhisper.value = false;
  }
}

async function startInteractiveSpeak() {
  if (pttRecording.value || pttTranscribing.value) return;
  const r = await api('/api/ecosystem/voice/mic-start', { lang: rv.value?.config?.voiceLanguage || 'auto' });
  if (!r?.ok) {
    notify(r?.message || 'Cannot open microphone.', true);
    return;
  }
  pttRecording.value = true;
  pttLevelPct.value = 0;
  pttElapsedSec.value = 0;
  clearPttTimer();
  pttTimer = setInterval(async () => {
    if (!pttRecording.value || pttTranscribing.value) return;
    try {
      const st = await api('/api/ecosystem/voice/mic-status');
      if (!st?.recording) {
        clearPttTimer();
        pttRecording.value = false;
        return;
      }
      pttLevelPct.value = Number(st.levelPct || 0);
      pttElapsedSec.value = Number(st.elapsedSec || 0);
      if (st.autoStopReady && rv.value?.config?.autoStopMicOnSilence !== false) {
        await stopInteractiveSpeakAndRun();
      }
    } catch {}
  }, 220);
}

async function stopInteractiveSpeakAndRun() {
  if (pttTranscribing.value) return;
  clearPttTimer();
  pttRecording.value = false;
  pttTranscribing.value = true;
  try {
    const r = await api('/api/ecosystem/voice/mic-stop', { executeCommand: true });
    lastVoiceRes.value = r;
    notify(r?.replyText || r?.message || 'Voice command completed.', !r?.ok);
    const st = await api('/api/ecosystem/remote-voice/status');
    if (st?.ok) rv.value = st;
  } finally {
    pttTranscribing.value = false;
  }
}

async function stopTtsVoice() {
  await api('/api/ecosystem/voice/stop-speaking', {});
  const st = await api('/api/ecosystem/remote-voice/status');
  if (st?.ok) rv.value = st;
}

onUnmounted(clearPttTimer);
async function sendTestAlert(channel = 'all') {
  const r = await api('/api/ecosystem/alerts/test', {
    category: 'test',
    channel,
    title: `UCC Away Alert Test (${channel.toUpperCase()})`,
    message: 'Your rig alert pipeline + local offline fallback is healthy!'
  });
  notify(r?.message || 'Alert sent.', !r?.ok);
  const st = await api('/api/ecosystem/remote-voice/status');
  if (st?.ok) rv.value = st;
}

function setAllAlertTriggers(val) {
  if (!rv.value?.config) return;
  rv.value.config.alertOnDownloadComplete = !!val;
  rv.value.config.alertOnGameUpdateComplete = !!val;
  rv.value.config.alertOnThermalSpike = !!val;
  rv.value.config.alertOnWatchPartyInvite = !!val;
  saveRvConfig(false);
}

// Sound-Theme Studio
async function previewOrApplySound(style, apply = false, slotOverride = '') {
  const slot = slotOverride || fsSlot.value;
  const r = await api('/api/ecosystem/sounds/preview', { style, eventSlot: slot, volumePct: fsVol.value, apply });
  notify(r?.message || 'Played sound.');
  if (apply) {
    const m = await api('/api/ecosystem/media-deals/config');
    if (m?.ok) {
      mediaCfg.value = m;
      if (typeof m.config?.eventSoundVolumePct === 'number') fsVol.value = m.config.eventSoundVolumePct;
    }
  }
}

async function applySoundBulk(action, style = '') {
  const r = await api('/api/ecosystem/sounds/bulk', { action, style });
  if (r?.config) mediaCfg.value = r.config;
  notify(r?.message || 'Updated event sounds.', !r?.ok);
}

async function deleteCustomSound(fileName) {
  if (!(await askConfirm(`Delete custom sound file '${fileName}'?`, 'Delete Custom Sound'))) return;
  const r = await api('/api/ecosystem/sounds/delete-custom', { fileName });
  if (r?.config) mediaCfg.value = r.config;
  notify(r?.message || 'Deleted custom sound.', !r?.ok);
}
async function searchFreesound() {
  const r = await api('/api/ecosystem/sounds/search', { query: fsQuery.value });
  if (r?.ok) {
    fsResults.value = r.results || [];
    notify(r.message);
  }
}
async function saveFreesoundCfg() {
  if (mediaCfg.value?.config) mediaCfg.value.config.eventSoundVolumePct = Math.max(0, Math.min(100, Number(fsVol.value) || 0));
  const r = await api('/api/ecosystem/media-deals/config', mediaCfg.value.config);
  if (r?.ok) {
    mediaCfg.value = r;
    if (typeof r.config?.eventSoundVolumePct === 'number') fsVol.value = r.config.eventSoundVolumePct;
    notify('Saved Sound-Theme Studio settings.');
  }
}
async function downloadFreesound(item) {
  const r = await api('/api/ecosystem/sounds/download', { previewUrl: item.previewUrl, name: item.name, eventSlot: fsSlot.value });
  notify(r?.message || 'Downloaded sound.', !r?.ok);
  const m = await api('/api/ecosystem/media-deals/config');
  if (m?.ok) mediaCfg.value = m;
}
async function assignLocalSound() {
  if (!localSoundPath.value.trim()) { notify('Enter a full path to a local .wav or .mp3 file.', true); return; }
  const r = await api('/api/ecosystem/sounds/assign-local', { filePath: localSoundPath.value.trim(), eventSlot: fsSlot.value });
  notify(r?.message || 'Assigned local sound.', !r?.ok);
  if (r?.ok) {
    localSoundPath.value = '';
    const m = await api('/api/ecosystem/media-deals/config');
    if (m?.ok) {
      mediaCfg.value = m;
      if (typeof m.config?.eventSoundVolumePct === 'number') fsVol.value = m.config.eventSoundVolumePct;
    }
  }
}

// Sentry & Self-Updater
async function saveTelemetry() {
  const r = await api('/api/ecosystem/telemetry/config', telemetry.value.config);
  if (r?.ok) { telemetry.value = r; notify('Saved Telemetry settings.'); }
}
async function clearTelemetryLog() {
  if (!(await askConfirm('Clear local offline telemetry trace log?', 'Clear Telemetry Trace Log'))) return;
  const r = await api('/api/ecosystem/telemetry/clear', {});
  notify(r?.message || 'Cleared traces.');
  const t = await api('/api/ecosystem/telemetry/status');
  if (t?.ok) telemetry.value = t;
}
async function testTelemetry() {
  const r = await api('/api/ecosystem/telemetry/test', {});
  notify(r?.message || 'Telemetry ping complete.', !r?.ok);
  const t = await api('/api/ecosystem/telemetry/status');
  if (t?.ok) telemetry.value = t;
}
async function saveUpdater() {
  if (managedBuild.value || transferring.value || actionBusy.value) return;
  const request = ++checkGeneration;
  checkingUpd.value = false;
  checkRes.value = null;
  transfer.value = null;
  const r = await api('/api/ecosystem/updater/config', updater.value.config);
  if (request !== checkGeneration) return;
  if (r?.ok) {
    updater.value = r;
    sourceSnapshot.value = JSON.stringify(r.config);
    notify('Settings saved. Check the selected source again.');
  } else notify(r?.message || 'Could not save settings.', true);
}
async function checkUpdates() {
  if (managedBuild.value || checkingUpd.value || unsavedSource.value) return;
  const request = ++checkGeneration;
  checkingUpd.value = true;
  checkRes.value = null;
  try {
    const r = await api('/api/ecosystem/updater/check', {});
    if (request !== checkGeneration || unsavedSource.value) return;
    checkRes.value = r;
    notify(r?.message || 'Update check complete.', !r?.ok);
  } finally {
    if (request === checkGeneration) { checkGeneration++; checkingUpd.value = false; }
  }
}
const transfer = ref(null);
const actionBusy = ref(false);
const transferred = computed(() => transfer.value?.received ? (transfer.value.received / 1048576).toFixed(1) + ' MB' : '');
const transferring = computed(() => ['preparing', 'downloading', 'verifying', 'extracting', 'restarting'].includes(transfer.value?.phase));
let updateTimer;
async function readTransfer() {
  if (sub.value !== 'updates' || managedBuild.value || unsavedSource.value) return;
  try {
    const generation = checkGeneration;
    const data = await api('/api/ecosystem/updater/progress');
    if (generation !== checkGeneration) return;
    if (data?.ok) {
      transfer.value = data.transfer;
      if (!checkingUpd.value && data.lastCheck) checkRes.value = data.lastCheck;
    }
  } catch { /* UCC may be restarting. */ }
}
async function updateAction(mode) {
  if (managedBuild.value || unsavedSource.value || actionBusy.value || transferring.value) return;
  const observed = checkGeneration;
  const offer = Object.freeze({ ...checkRes.value });
  const rollback = mode === 'rollback';
  if (mode !== 'stage' && !(await askConfirm(rollback
    ? 'Restore the previous build and restart UCC now? Save your work first.'
    : 'Install v' + offer.latestVersion + ' from ' + offer.sourceUsed + ' and restart UCC? Save your work first.\nSHA-256 ' + (offer.expectedSha256 || 'not supplied, download and review first')))) return;
  if (!rollback && (!offer.offerId || offer.offerId !== checkRes.value?.offerId)) {
    notify('Release changed. Review the current offer and try again.', true);
    return;
  }
  if (observed !== checkGeneration || unsavedSource.value || (!rollback && (!offer?.updateAvailable || !offer.directDownloadAvailable))) return;
  actionBusy.value = true;
  try {
    const result = rollback ? await api('/api/ecosystem/updater/rollback', {}) : await api('/api/ecosystem/updater/apply', {
      offerId: offer.offerId,
      zipPath: offer.localZipPath || '',
      downloadUrl: offer.downloadUrl || '',
      expectedSha256: offer.expectedSha256 || '',
      dryRunOnly: mode === 'stage'
    });
    notify(result?.message || 'Update action finished.', !result?.ok);
    if (result?.ok && result.restarting) sendHostMsg('QUIT_APP');
    else await readTransfer();
  } catch (error) { notify(error.message || 'Update failed.', true); }
  finally { actionBusy.value = false; }
}
onMounted(() => { updateTimer = startVisibilityAwarePoll(readTransfer, 1200); });
onUnmounted(() => updateTimer?.stop());

onMounted(loadAll);
</script>

<template>
  <section class="view-pane">
    <div v-if="!props.forcedSection" class="section-header">
      <div>
        <h1 class="section-title">Ecosystem Hub: Profiles, Mobile Remote, Voice, Sounds, Telemetry &amp; Self-Updater</h1>
        <p class="section-desc">Every feature is individually toggleable, configurable, and backed by a 100% local offline alternative if cloud credits or subscriptions end.</p>
      </div>
    </div>

    <div v-if="!props.forcedSection" class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
      <button class="btn btn-sm btn-cyan" :class="sub === 'profiles' ? 'tab-active' : 'tab-idle'" @click="sub = 'profiles'">1. Multi-Account Switcher</button>
      <button class="btn btn-sm btn-emerald" :class="sub === 'remote' ? 'tab-active' : 'tab-idle'" @click="sub = 'remote'">2. Mobile Remote PWA (Phone)</button>
      <button class="btn btn-sm btn-purple" :class="sub === 'voice' ? 'tab-active' : 'tab-idle'" @click="sub = 'voice'">3. Voice Copilot &amp; Away Alerts</button>
      <button class="btn btn-sm btn-pink" :class="sub === 'sounds' ? 'tab-active' : 'tab-idle'" @click="sub = 'sounds'">4. Freesound &amp; Sound Themes</button>
      <button class="btn btn-sm btn-amber" :class="sub === 'updates' ? 'tab-active' : 'tab-idle'" @click="sub = 'updates'">5. Sentry Telemetry &amp; Auto-Updater</button>
      <button class="btn btn-sm btn-teal" :class="sub === 'wave5' ? 'tab-active' : 'tab-idle'" @click="sub = 'wave5'">6. Cloud Perks, SFU, GPU &amp; Fallbacks</button>
      <button class="btn btn-sm btn-gold" :class="sub === 'wave6' ? 'tab-active' : 'tab-idle'" @click="sub = 'wave6'">7. Open Archive, FLAC Radio &amp; Indie</button>
    </div>

    <!-- 1. HOUSEHOLD MULTI-ACCOUNT SWITCHER -->
    <div v-if="sub === 'profiles' && profiles" class="card accent-cyan">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:10px;">
        <div style="font-weight:700;">Active Profile: {{ profiles.activeProfile?.displayName || 'Default' }} ({{ profiles.ownershipSummary?.steamOwned || 0 }} Steam • {{ profiles.ownershipSummary?.epicOwned || 0 }} Epic • {{ profiles.ownershipSummary?.gogOwned || 0 }} GOG • {{ profiles.ownershipSummary?.drmFreeOwned || 0 }} DRM-Free)</div>
        <div style="display:flex;gap:10px;font-size:12px;align-items:center;flex-wrap:wrap;">
          <button v-if="(profiles.discoveredSteamAccounts || []).length" class="btn btn-sm btn-emerald" @click="importAllDiscoveredAccounts">Import All Discovered Steam Accounts</button>
          <button class="btn btn-sm btn-cyan" @click="toggleWishlistForAllProfiles(true)">Wishlist All ON</button>
          <button class="btn btn-sm btn-amber" @click="toggleWishlistForAllProfiles(false)">Wishlist All OFF</button>
          <label><input type="checkbox" v-model="profiles.showProfilePillInTopBar" @change="saveProfileSettings" /> Show Quick-Switch Pill in Top Bar</label>
          <label><input type="checkbox" v-model="profiles.switchSteamAutoLoginOnProfileChange" @change="saveProfileSettings" /> Switch Steam AutoLoginUser</label>
          <label><input type="checkbox" v-model="profiles.autoApplyCoupleTasteWeight" @change="saveProfileSettings" /> Auto-Apply Taste Weight</label>
          <label><input type="checkbox" v-model="profiles.autoApplyControllerPreset" @change="saveProfileSettings" /> Auto-Apply Controller Preset</label>
          <label><input type="checkbox" v-model="profiles.showDuplicateOwnershipBadges" @change="saveProfileSettings" /> Duplicate-Buy Badges</label>
        </div>
      </div>

      <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(230px,1fr));gap:10px;margin-bottom:12px;">
        <div v-for="p in profiles.profiles" :key="p.id" class="sub-box" :style="{ borderColor: p.id === profiles.activeProfileId ? '#38bdf8' : '' }">
          <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:4px;">
            <strong>{{ p.displayName }}</strong>
            <span style="font-size:11px;opacity:.75;">{{ p.role }}</span>
          </div>
          <div style="font-size:11.5px;opacity:.82;margin-bottom:8px;">
            <div v-if="p.steamAccountName">Steam: {{ p.steamAccountName }} ({{ p.steamId64 }})</div>
            <div v-if="p.epicAccountLabel">Epic: {{ p.epicAccountLabel }}</div>
            <div>Taste Weight: {{ p.coupleTasteWeight }} • Controller: {{ p.controllerPreset || 'default' }} • Wishlist: {{ p.includeInWishlistRadar ? 'ON' : 'OFF' }}</div>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-emerald" @click="switchProfile(p.id)">{{ p.id === profiles.activeProfileId ? 'Active ✓' : 'Switch Active' }}</button>
            <button v-if="p.steamAccountName" class="btn btn-sm btn-teal" @click="switchProfile(p.id, true)" title="Switch active profile AND update Steam AutoLoginUser">Switch + Steam</button>
            <button class="btn btn-sm btn-cyan" @click="startEditProfile(p)">Edit</button>
            <button class="btn btn-sm btn-rose" @click="deleteProfile(p.id)">Remove</button>
          </div>
        </div>
      </div>

      <div class="sub-box">
        <div style="font-weight:700;font-size:12px;margin-bottom:6px;">{{ newProf.id ? `Editing Profile: ${newProf.displayName}` : 'Add Household / Friend Profile (Zero Hardcoded Names — Portable Everywhere)' }}</div>
        <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(145px,1fr));gap:6px;margin-bottom:6px;">
          <input v-model="newProf.displayName" class="inp" placeholder="Display Name (e.g. Partner)" />
          <select v-model="newProf.role" class="inp">
            <option value="primary">Primary</option><option value="partner">Partner</option><option value="coop">Couch Co-Op</option><option value="member">Member</option><option value="guest">Guest</option>
          </select>
          <input v-model="newProf.steamAccountName" class="inp" placeholder="Steam Account Name" />
          <input v-model="newProf.steamId64" class="inp" placeholder="SteamID64 (17 digits)" />
          <input v-model="newProf.epicAccountLabel" class="inp" placeholder="Epic Label (optional)" />
          <input v-model.number="newProf.coupleTasteWeight" type="number" step="0.1" min="0" max="2" class="inp" placeholder="Taste Weight (1.0)" />
        </div>
        <div class="btn-row" style="align-items:center;">
          <label style="font-size:12px;"><input type="checkbox" v-model="newProf.includeInWishlistRadar" /> Include in Wishlist Deal Radar</label>
          <button class="btn btn-sm btn-cyan" @click="addProfile">{{ newProf.id ? 'Save Profile Changes' : 'Add Profile' }}</button>
          <button v-if="newProf.id" class="btn btn-sm btn-amber" @click="resetProfileForm">Cancel Edit</button>
        </div>
      </div>
    </div>

    <!-- 2. MOBILE COUCH REMOTE PWA -->
    <div v-else-if="sub === 'remote' && rv" class="card accent-emerald">
      <div style="display:grid;grid-template-columns:220px 1fr;gap:16px;align-items:start;">
        <div class="sub-box" style="text-align:center;">
          <div v-if="rv.qrSvg" v-html="rv.qrSvg" style="background:#fff;padding:10px;border-radius:10px;display:inline-block;"></div>
          <div style="font-size:11.5px;margin-top:8px;opacity:.85;">Scan on your phone (ROG Phone 6 / Android / iOS) &rarr; Add to Home Screen!</div>
        </div>
        <div>
          <div style="font-weight:700;font-size:15px;margin-bottom:6px;">Mobile Couch Remote &amp; Live Second-Screen Telemetry Deck (100% Local LAN PWA)</div>
          <div style="font-size:12.5px;opacity:.85;margin-bottom:10px;">
            Works over your home Wi-Fi or Tailscale with zero cloud services! Control LG OLED TV, Desk/TV displays, GPU profile, mic mute, instant replay clips, voice commands &amp; live GPU/FPS gauges from your phone.
          </div>
          <div class="sub-box" style="font-size:12px;margin-bottom:10px;">
            <div><strong>LAN Wi-Fi URL:</strong> <code>{{ rv.lanRemoteUrl || 'Offline'  }}</code></div>
            <div v-if="!rv.lanListenerRunning" style="margin:8px 0">Network sharing is off. Starting it can trigger a Windows Firewall prompt.
              <button class="btn btn-sm" @click="switchTab('tab-friends')">Friends &amp; Party</button>
            </div>
            <div v-if="rv.tailscaleRemoteUrl"><strong>Tailscale URL:</strong> <code>{{ rv.tailscaleRemoteUrl }}</code></div>
            <div><strong>Local Preview:</strong> <code>{{ rv.localPreviewUrl }}</code></div>
            <div style="margin-top:6px;"><strong>PIN:</strong> <code>{{ rv.config.remotePin }}</code></div>
          </div>
          <div class="btn-row">
            <label style="font-size:12px;"><input type="checkbox" v-model="rv.config.remoteEnabled" /> Remote Enabled</label>
            <label style="font-size:12px;"><input type="checkbox" v-model="rv.config.requirePin" /> Require PIN</label>
            <button class="btn btn-sm btn-emerald" @click="saveRvConfig(false,true)">Save Remote Settings</button>
            <button class="btn btn-sm btn-amber" @click="saveRvConfig(true)">Rotate PIN</button>
            <button v-if="rv.localPreviewUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(rv.localPreviewUrl)">Preview Remote PWA</button>
          </div>
        </div>
      </div>
    </div>

    <!-- 3. HANDS-FREE VOICE COPILOT & AWAY ALERTS -->
    <div v-else-if="sub === 'voice' && rv" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:12px;">
      <div class="card accent-purple">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;">
          <div style="font-weight:700;font-size:14px;">Hands-Free Couch Voice Copilot (Multilingual Whisper TR/DE/EN + Neural/SAPI TTS)</div>
          <span class="badge" :class="rv.whisperInstalled ? 'badge-emerald' : 'badge-amber'">
            {{ rv.whisperInstalled ? `Offline Whisper Ready (${rv.whisperModelName})` : 'Whisper Not Installed Yet' }}
          </span>
        </div>
        <div style="font-size:11.4px;opacity:.82;margin-bottom:8px;">
          Global Hotkey: <code>{{ rv.config.voiceHotkey || 'Ctrl+Alt+V' }}</code> • Couch Controller Chord: <code>{{ rv.config.wakeChordHint || 'LB + RB + Back' }}</code> • Understands Turkish, German &amp; English rig commands + open AI Copilot questions!
        </div>

        <div v-if="!rv.whisperInstalled" class="sub-box" style="margin-bottom:8px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;font-size:11.6px;">
          <span>Enable 100% offline Turkish / German / English speech recognition on this PC:</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-emerald" :disabled="installingWhisper" @click="installWhisperEngine('large-v3-turbo')">
              {{ installingWhisper ? 'Installing Whisper…' : '1-Click Install Whisper Large-v3-Turbo (~547 MB)' }}
            </button>
            <button class="btn btn-sm btn-cyan" :disabled="installingWhisper" @click="installWhisperEngine('small')">
              Whisper Small (~466 MB)
            </button>
          </div>
        </div>

        <div style="display:flex;gap:6px;margin-bottom:8px;flex-wrap:wrap;align-items:center;">
          <input v-model="voiceInput" class="inp" style="flex:1;min-width:160px;" placeholder="Say or type in TR/DE/EN: 'FPS göster', 'TV aç', 'Anzeige umschalten', 'What should I play?'…" @keyup.enter="runVoiceCommand" />
          <button v-if="!pttRecording" class="btn btn-sm btn-emerald" :disabled="pttTranscribing" @click="startInteractiveSpeak">
            {{ pttTranscribing ? 'Transcribing…' : 'Speak Now' }}
          </button>
          <button v-else class="btn btn-sm btn-rose" @click="stopInteractiveSpeakAndRun">
            Stop &amp; Run ({{ pttElapsedSec.toFixed(0) }}s • {{ pttLevelPct }}%)
          </button>
          <button class="btn btn-sm btn-cyan" :disabled="localMicBusy" @click="listenLocalOfflineMic">{{ localMicBusy ? 'Recording…' : `Timed Mic (${rv.config.localMicCaptureSeconds}s)` }}</button>
          <button class="btn btn-sm btn-pink" @click="startBrowserMic">{{ listeningMic ? 'Listening…' : 'Web Mic' }}</button>
          <button class="btn btn-sm btn-purple" :disabled="voiceBusy" @click="runVoiceCommand">Run</button>
          <button v-if="rv.isSpeaking" class="btn btn-sm btn-rose" @click="stopTtsVoice">Stop Voice</button>
        </div>
        <div v-if="lastVoiceRes" class="sub-box" style="font-size:12px;margin-bottom:8px;">
          <div v-if="lastVoiceRes.transcript" style="font-size:11px;opacity:.78;margin-bottom:2px;">Heard: "{{ lastVoiceRes.transcript }}"</div>
          <strong>[{{ lastVoiceRes.route || lastVoiceRes.sttEngineUsed || 'voice' }}]</strong> {{ lastVoiceRes.replyText || lastVoiceRes.message }}
        </div>
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:8px;font-size:11.5px;">
          <label>Voice &amp; Reply Language:
            <select v-model="rv.config.voiceLanguage" class="inp">
              <option value="auto">Auto-Detect (TR / DE / EN + 96 langs)</option>
              <option value="tr">Türkçe (Turkish)</option>
              <option value="de">Deutsch (German)</option>
              <option value="en">English</option>
            </select>
          </label>
          <label>STT Engine:
            <select v-model="rv.config.sttMode" class="inp">
              <option value="auto">Auto (whisper.cpp &rarr; Windows Speech)</option>
              <option value="whisper_cpp">Local whisper.cpp Only (Best for TR/DE/EN)</option>
              <option value="windows_speech">Windows Built-In Speech Only</option>
              <option value="browser_web_speech">Browser / Phone Web Speech</option>
            </select>
          </label>
          <label>TTS Voice Mode:
            <select v-model="rv.config.ttsMode" class="inp">
              <option value="neural_auto">Natural Multilingual Neural (Auto Offline Fallback)</option>
              <option value="windows_sapi">100% Offline Windows SAPI Voice Only</option>
              <option value="toast_only">Visual Toast Only</option>
              <option value="silent">Silent</option>
            </select>
          </label>
          <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;">
            <label>Timed Mic (s): <input v-model.number="rv.config.localMicCaptureSeconds" type="number" min="2" max="12" class="inp" /></label>
            <label>TTS Vol %: <input v-model.number="rv.config.ttsVolumePct" type="number" min="0" max="100" class="inp" /></label>
          </div>
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:10px;font-size:12px;margin-bottom:8px;">
          <label><input type="checkbox" v-model="rv.config.voiceEnabled" /> Voice Enabled</label>
          <label><input type="checkbox" v-model="rv.config.autoStopMicOnSilence" /> Auto-Stop on Silence</label>
          <label><input type="checkbox" v-model="rv.config.autoSendVoiceInAiChat" /> Auto-Send in AI Chat</label>
          <label><input type="checkbox" v-model="rv.config.autoSpeakAiChatReplies" /> Speak AI Voice Replies</label>
          <label><input type="checkbox" v-model="rv.config.speakReplies" /> Speak Command Replies</label>
          <label><input type="checkbox" v-model="rv.config.routeUnknownToAiCopilot" /> Route Open Questions to AI Copilot</label>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" @click="saveRvConfig(false)">Save Voice Settings</button>
          <button v-if="rv.whisperInstalled && !String(rv.whisperModelName || '').includes('small')" class="btn btn-sm btn-cyan" :disabled="installingWhisper" @click="installWhisperEngine('small')">Upgrade to Whisper Small</button>
        </div>
      </div>

      <div class="card accent-amber">
        <div style="font-weight:700;font-size:14px;margin-bottom:6px;">Away-From-PC Rig Alerts (Live Event Triggers + Cooldown Guard)</div>
        <div style="display:flex;flex-wrap:wrap;gap:10px;font-size:12px;margin-bottom:6px;">
          <label><input type="checkbox" v-model="rv.config.alertsEnabled" /> Alerts Enabled</label>
          <label><input type="checkbox" v-model="rv.config.localToastFallback" /> Local Offline Toast Fallback</label>
          <label><input type="checkbox" v-model="rv.config.discordWebhookEnabled" /> Discord Webhook (Free)</label>
          <label><input type="checkbox" v-model="rv.config.twilioEnabled" /> Twilio SMS (Optional)</label>
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:10px;font-size:11.5px;margin-bottom:8px;opacity:.92;">
          <label><input type="checkbox" v-model="rv.config.alertOnDownloadComplete" /> On Download Complete</label>
          <label><input type="checkbox" v-model="rv.config.alertOnGameUpdateComplete" /> On Game Update Done</label>
          <label><input type="checkbox" v-model="rv.config.alertOnThermalSpike" /> On Thermal Spike</label>
          <label><input type="checkbox" v-model="rv.config.alertOnWatchPartyInvite" /> On Watch Party / Friend</label>
        </div>
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:6px;font-size:11.5px;">
          <label>Thermal Threshold (°C): <input v-model.number="rv.config.thermalThresholdC" type="number" min="65" max="110" class="inp" /></label>
          <label>Anti-Spam Cooldown (s): <input v-model.number="rv.config.alertCooldownSec" type="number" min="15" max="3600" class="inp" /></label>
        </div>
        <input v-model="rv.config.discordWebhookUrl" type="password" class="inp" style="margin-bottom:6px;" :placeholder="rv.config.hasDiscordWebhook ? 'Discord Webhook saved (••••••••)' : 'Discord Webhook URL (https://discord.com/api/webhooks/...)'" />
        <div v-if="rv.config.twilioEnabled" style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:6px;">
          <input v-model="rv.config.twilioAccountSid" class="inp" placeholder="Twilio Account SID" />
          <input v-model="rv.config.twilioAuthToken" type="password" class="inp" :placeholder="rv.config.hasTwilioToken ? 'Token saved (••••••••)' : 'Twilio Auth Token'" />
          <input v-model="rv.config.twilioFromNumber" class="inp" placeholder="From (+1...)" />
          <input v-model="rv.config.twilioToNumber" class="inp" placeholder="To (+49...)" />
        </div>
        <div class="btn-row" style="flex-wrap:wrap;gap:6px;">
          <button class="btn btn-sm btn-emerald" @click="saveRvConfig(false)">Save Alert Channels</button>
          <button class="btn btn-sm btn-cyan" @click="setAllAlertTriggers(true)">Enable All Triggers</button>
          <button class="btn btn-sm btn-indigo" @click="setAllAlertTriggers(false)">Mute All Triggers</button>
          <button class="btn btn-sm btn-teal" @click="sendTestAlert('toast')">Test Toast</button>
          <button class="btn btn-sm btn-purple" @click="sendTestAlert('discord')">Test Discord</button>
          <button class="btn btn-sm btn-pink" @click="sendTestAlert('twilio')">Test Twilio</button>
          <button class="btn btn-sm btn-amber" @click="sendTestAlert('all')">Test All Channels</button>
        </div>
      </div>
    </div>

    <!-- 4. FREESOUND & 8 OFFLINE SOUND-THEME STUDIO -->
    <div v-else-if="sub === 'sounds' && mediaCfg" class="card accent-pink">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:10px;">
        <div>
          <div style="font-weight:700;font-size:14px;">Freesound.org CC0 &amp; 8 Built-In Offline Sound-Theme Studio</div>
          <div style="font-size:12px;opacity:.8;">All 8 multi-harmonic themes work 100% offline via WASAPI Shared — live-wired to Achievements, Downloads, Friend Online, Thermals &amp; Scene Switches!</div>
        </div>
        <div style="display:flex;gap:8px;align-items:center;font-size:12px;flex-wrap:wrap;">
          <label><input type="checkbox" v-model="mediaCfg.config.autoPlayEventSounds" @change="saveFreesoundCfg" /> Auto-Play Event Sounds</label>
          <span>Event:</span>
          <select v-model="fsSlot" class="inp" style="width:auto;">
            <option value="achievement">Achievement Unlock</option>
            <option value="download_complete">Download Complete</option>
            <option value="friend_online">Friend Online</option>
            <option value="thermal_alert">Thermal Warning</option>
            <option value="scene_switch">Scene Switch</option>
          </select>
          <span>Vol: <input v-model.number="fsVol" type="number" min="0" max="100" class="inp" style="width:58px;" @change="saveFreesoundCfg" />%</span>
        </div>
      </div>

      <div class="sub-box" style="margin-bottom:10px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
          <strong style="font-size:12px;">5-Event Sound Matrix (Configure Each Event Individually OR Bulk Apply/Mute/Reset)</strong>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-amber" @click="applySoundBulk('mute_all')">Mute All 5 Events</button>
            <button class="btn btn-sm btn-cyan" @click="applySoundBulk('reset_all')">Reset All 5 Defaults</button>
          </div>
        </div>
        <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(265px,1fr));gap:6px;">
          <div v-for="sl in SOUND_SLOTS" :key="sl.id" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:6px 8px;background:var(--surface-card);border:1px solid var(--border-subtle);border-radius:7px;font-size:11.5px;">
            <div style="min-width:0;flex:1;">
              <strong>{{ sl.label }}</strong>
              <div style="font-size:10.5px;opacity:.78;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">
                {{ (mediaCfg.config.eventSoundOverrides?.[sl.id] || mediaCfg.config.activeSoundTheme || 'ps5').split(/[\\/]/).pop() }}
              </div>
            </div>
            <div class="btn-row" style="gap:3px;">
              <button class="btn btn-sm btn-cyan" @click="previewOrApplySound(mediaCfg.config.eventSoundOverrides?.[sl.id] || 'ps5', false, sl.id)">Play</button>
              <button class="btn btn-sm btn-amber" @click="previewOrApplySound('silent', true, sl.id)">Mute</button>
              <button class="btn btn-sm btn-teal" @click="fsSlot = sl.id">Select</button>
            </div>
          </div>
        </div>
      </div>

      <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(210px,1fr));gap:8px;margin-bottom:12px;">
        <div v-for="t in mediaCfg.offlineSoundThemes" :key="t.id" class="sub-box">
          <div style="font-weight:700;font-size:12.5px;">{{ t.name }}</div>
          <div style="font-size:11px;opacity:.75;margin-bottom:8px;">{{ t.mood }}</div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-cyan" @click="previewOrApplySound(t.id, false)">Preview</button>
            <button class="btn btn-sm btn-emerald" @click="previewOrApplySound(t.id, true)">Apply to {{ fsSlot }}</button>
            <button class="btn btn-sm btn-purple" @click="applySoundBulk('apply_all', t.id)">Apply All 5</button>
          </div>
        </div>
      </div>

      <div v-if="(mediaCfg.downloadedCustomSounds || []).length" class="sub-box" style="margin-bottom:10px;">
        <div style="font-weight:700;font-size:12px;margin-bottom:6px;">Saved Custom Sound Files ({{ mediaCfg.downloadedCustomSounds.length }})</div>
        <div style="display:flex;flex-direction:column;gap:5px;">
          <div v-for="cs in mediaCfg.downloadedCustomSounds" :key="cs.fileName" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:4px 8px;background:var(--surface-card);border-radius:6px;font-size:11.5px;">
            <span><strong>{{ cs.fileName }}</strong> ({{ cs.sizeKb }} KB)</span>
            <div class="btn-row" style="gap:4px;">
              <button class="btn btn-sm btn-cyan" @click="previewOrApplySound(cs.fullPath, false)">Preview</button>
              <button class="btn btn-sm btn-emerald" @click="previewOrApplySound(cs.fullPath, true)">Assign to {{ fsSlot }}</button>
              <button class="btn btn-sm btn-purple" @click="applySoundBulk('apply_all', cs.fullPath)">All 5</button>
              <button class="btn btn-sm btn-rose" @click="deleteCustomSound(cs.fileName)">Delete</button>
            </div>
          </div>
        </div>
      </div>

      <div class="sub-box" style="margin-bottom:10px;">
        <div style="font-weight:700;font-size:12px;margin-bottom:6px;">Assign Any Local .WAV / .MP3 File (100% Offline, Copied Safely Into Sound Themes)</div>
        <div style="display:flex;gap:8px;">
          <input v-model="localSoundPath" class="inp" style="flex:1;" placeholder="Full path to local .wav or .mp3 (e.g. C:\Sounds\platinum.wav)" />
          <button class="btn btn-sm btn-emerald" @click="assignLocalSound">Assign to {{ fsSlot }}</button>
        </div>
      </div>

      <div class="sub-box">
        <div style="display:flex;gap:8px;flex-wrap:wrap;align-items:center;margin-bottom:8px;font-size:12px;">
          <label><input type="checkbox" v-model="mediaCfg.config.freesoundEnabled" /> Enable Freesound.org Live CC0 Search</label>
          <input v-model="mediaCfg.config.freesoundApiKey" type="password" class="inp" style="width:220px;" :placeholder="mediaCfg.config.hasFreesoundApiKey ? 'API Key saved (••••••••)' : 'Free Freesound API Key'" />
          <button class="btn btn-sm btn-emerald" @click="saveFreesoundCfg">Save Settings</button>
        </div>
        <div style="display:flex;gap:8px;">
          <input v-model="fsQuery" class="inp" style="flex:1;" placeholder="Search CC0 sounds (e.g. trophy chime, level up, retro coin)…" @keyup.enter="searchFreesound" />
          <button class="btn btn-sm btn-pink" @click="searchFreesound">Search Freesound / Offline</button>
        </div>
        <div v-if="fsResults.length" style="margin-top:8px;max-height:200px;overflow:auto;">
          <div v-for="r in fsResults" :key="r.id" style="display:flex;justify-content:space-between;align-items:center;padding:5px 0;border-bottom:1px solid var(--border-subtle);font-size:12px;">
            <span><strong>{{ r.name }}</strong> ({{ r.durationSec }}s • {{ r.author }})</span>
            <button v-if="r.previewUrl" class="btn btn-sm btn-emerald" @click="downloadFreesound(r)">Download &amp; Apply</button>
            <button v-else class="btn btn-sm btn-cyan" @click="previewOrApplySound(r.id, true)">Apply Built-In</button>
          </div>
        </div>
      </div>
    </div>

    <!-- 5. OPT-IN SENTRY TELEMETRY & IN-APP SILENT SELF-UPDATER -->
    <div v-else-if="sub === 'updates' && telemetry && updater" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:12px;">
      <div class="card accent-amber">
        <div style="font-weight:700;font-size:14px;margin-bottom:6px;">Opt-In Sentry Crash &amp; AI-Span Telemetry (OFF by Default)</div>
        <div style="font-size:12px;opacity:.8;margin-bottom:8px;">{{ telemetry.stats?.lastSentryStatus }}</div>
        <div style="display:flex;flex-wrap:wrap;gap:10px;font-size:12px;margin-bottom:8px;">
          <label><input type="checkbox" v-model="telemetry.config.enabled" /> Send Scrubbed Crashes/Spans to Sentry</label>
          <label><input type="checkbox" v-model="telemetry.config.scrubPii" /> PII &amp; Key Scrubber (Recommended)</label>
          <label><input type="checkbox" v-model="telemetry.config.localTraceLogEnabled" /> Local Offline Trace Log</label>
        </div>
        <input v-model="telemetry.config.dsn" class="inp" style="margin-bottom:6px;" placeholder="Sentry DSN (https://<key>@oXXXX.ingest.sentry.io/<projectId>)" />
        <div style="margin-bottom:8px;padding-top:6px;border-top:1px solid var(--border-subtle);font-size:12px;">
          <label style="display:block;margin-bottom:5px;"><input type="checkbox" v-model="telemetry.config.honeybadgerEnabled" /> Opt-In Honeybadger Check-In &amp; Fault Health Monitor</label>
          <div v-if="telemetry.config.honeybadgerEnabled" style="display:grid;grid-template-columns:1fr 1fr;gap:6px;">
            <input v-model="telemetry.config.honeybadgerCheckInUrl" class="inp" placeholder="https://api.honeybadger.io/v1/check_in/..." />
            <input v-model="telemetry.config.honeybadgerApiKey" type="password" class="inp" :placeholder="telemetry.config.hasHoneybadgerKey ? 'Honeybadger Key saved' : 'Honeybadger API Key (optional)'" />
          </div>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" @click="saveTelemetry">Save Telemetry</button>
          <button class="btn btn-sm btn-cyan" @click="testTelemetry">Send Test Ping</button>
          <button class="btn btn-sm btn-rose" @click="clearTelemetryLog">Clear Local Log</button>
        </div>
      </div>

      <div v-if="managedBuild" class="card accent-teal">
        <strong>{{ updater.edition }} · v{{ updater.currentVersion }}</strong>
        <p>Use the build and promotion tools supplied with this edition. The Standard updater is disabled for this installation.</p>
      </div>
      <div v-else class="card accent-teal">
        <div style="font-weight:700;font-size:14px;margin-bottom:6px;">Update Center · v{{ updater.currentVersion }}</div>
        <div style="font-size:12px;opacity:.8;margin-bottom:8px;">
          {{ updater.edition }} · {{ updater.config.sourceMode === 'github_releases' ? 'GitHub Releases' : updater.config.sourceMode === 'local_folder' ? 'Local folder' : 'Friend portal' }}
          <p v-if="unsavedSource">Save settings and check this source before installing.</p>
          <p>Downloads are staged separately. Installation and rollback require confirmation.</p>
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:10px;font-size:12px;margin-bottom:8px;">
          <label><input type="checkbox" v-model="updater.config.enabled" /> Updater Enabled</label>
          <label><input type="checkbox" v-model="updater.config.autoCheckOnStartup" /> Auto-Check Quietly on Boot</label>
          <label><input type="checkbox" v-model="updater.config.autoFallbackSources" /> Auto-Fallback Sources</label>
          <label><input type="checkbox" v-model="updater.config.verifySha256" /> Require published SHA-256 for web downloads</label>
        </div>
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:8px;">
          <select v-model="updater.config.sourceMode" class="inp">
            <option value="cloudflare_portal">Cloudflare Friend Portal</option>
            <option value="github_releases">GitHub Releases</option>
            <option value="local_folder">100% Offline Local / LAN Folder</option>
          </select>
          <select v-model="updater.config.mode" class="inp">
            <option value="notify">Notify Only</option>
            <option value="manual">Manual Check Only</option>
            <option value="auto">Download automatically, ask before installing</option>
          </select>
        </div>
        <input v-model="updater.config.portalReleaseUrl" class="inp" style="margin-bottom:6px;" placeholder="Portal Release JSON URL" />
        <input v-model="updater.config.localDropFolder" class="inp" style="margin-bottom:8px;" placeholder="Offline Local/LAN Drop Folder (optional)" />
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" :disabled="transferring || actionBusy" @click="saveUpdater">Save Updater</button>
          <button class="btn btn-sm btn-cyan" :disabled="checkingUpd || unsavedSource || transferring || actionBusy" @click="checkUpdates">{{ checkingUpd ? 'Checking…' : 'Check for Updates' }}</button>
          <template v-if="!unsavedSource && checkRes?.updateAvailable && checkRes.directDownloadAvailable">
            <button class="btn btn-sm btn-cyan" :disabled="checkingUpd || actionBusy || transferring" @click="updateAction('stage')">Download and check</button>
            <button class="btn btn-sm btn-emerald" :disabled="checkingUpd || actionBusy || transferring" @click="updateAction('install')">Install and restart</button>
          </template>
          <button v-if="updater.hasRollbackBackup" class="btn btn-sm btn-rose" :disabled="actionBusy || transferring" @click="updateAction('rollback')">Roll back</button>
        </div>
        <div v-if="transfer && transfer.phase !== 'idle'" class="sub-box" role="status" style="margin-top:10px">
          <strong>{{ transfer.phase }} {{ transferred }}</strong>
          <progress v-if="transferring" style="width:100%" :max="transfer.total || 1" :value="transfer.total ? transfer.received : undefined" aria-label="Download progress"></progress>
          <div v-if="transfer.message">{{ transfer.message }}</div>
        </div>
        <details v-if="checkRes?.releaseNotes" style="margin-top:10px" :open="checkRes.updateAvailable">
          <summary>Release notes · v{{ checkRes.latestVersion }}</summary>
          <p style="white-space:pre-wrap;overflow-wrap:anywhere;max-height:210px;overflow:auto">{{ checkRes.releaseNotes }}</p>
        </details>
        <div v-if="checkRes" class="sub-box" style="margin-top:8px;font-size:12px;">
          <strong>{{ checkRes.sourceUsed }}</strong>: {{ checkRes.message }}
          <div v-if="checkRes.expectedSha256" style="overflow-wrap:anywhere">SHA-256 {{ checkRes.expectedSha256 }}</div>
        </div>
        <div v-if="updater.lastRestart" class="sub-box">Last restart · {{ updater.lastRestart.timestampUtc }} · {{ updater.lastRestart.status }} · {{ updater.lastRestart.reason }}</div>
      </div>

      <DevOpsFrameworkAndCloudStudioPanel @check-app-updates="checkUpdates" />
    </div>

    <!-- 6. WAVE 5 CLOUD PERKS, LIVEKIT SFU, CLOUD GPU & CONFIGURABLE FALLBACKS -->
    <Wave5CloudPerksStudioPanel v-else-if="sub === 'wave5'" />

    <!-- 7. WAVE 6 OPEN ARCHIVE, LOSSLESS FLAC RADIO & DRM-FREE INDIE HUB -->
    <Wave6OpenMediaHubPanel v-else-if="sub === 'wave6'" />
  </section>
</template>

<style scoped>
.sub-box { background: var(--surface-row); border: 1px solid var(--border-subtle); border-radius: 10px; padding: 10px; }
.inp { width: 100%; background: var(--surface-card); color: var(--text-primary); border: 1px solid var(--border-subtle); border-radius: 8px; padding: 6px 8px; font-size: 12px; }
</style>
