<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { store, api, notify, launchTool, switchTab } from '../stores/appStore';
import BreezeIcon from '../components/BreezeIcon.vue';

const activeSubTab = ref('studio'); // studio | mixer | apps | dsp
const showVirtual = ref(false);

const loopbackBusy = ref(false);
const testingDeviceId = ref('');
const lastTestResult = ref('');
const routerBusy = ref(false);
const inputBusy = ref(false);
const formatBusyId = ref('');
const statusBanner = ref(null); // { text, isError }

const appSessions = ref([]);
const policyApiAvailable = ref(true);

const roleMainOutId = ref('');
const roleCommsOutId = ref('');
const roleMainMicId = ref('');
const roleCommsMicId = ref('');

// Output Mirror Group builder state
const mirrorSourceId = ref('');
const mirrorPauseOnNucleus = ref(true);
const mirrorSyncVolume = ref(true);
// Map of deviceId -> { selected, gainPct, muted, delayMs }
const mirrorConfigs = ref({});

// Input / Mic Mix-and-Match routes builder state
const newRouteInputId = ref('');
const newRouteOutputId = ref('');
const draftInputRoutes = ref([]); // [{ id, inputDeviceId, inputNameHint, outputDeviceId, outputNameHint, gainPct, muted }]

// Nucleus split audio
const nucP1Id = ref('');
const nucP2Id = ref('');

// Rules & Saved Mix Scenes
const savedRules = ref([]);
const savedScenes = ref([]);
const newSceneName = ref('');

// Voice Ducking & Push-to-Mute
const voiceAuto = ref({
  duckingEnabled: false,
  duckPercent: 28,
  thresholdPct: 12,
  duckOnMicPeak: false,
  voiceProcesses: ['Discord', 'DiscordPTB', 'ts3client_win64', 'mumble', 'Zoom'],
  micChordEnabled: true,
  micChord: 'Back+R3'
});
const voiceAutoStatus = ref({ currentlyDucking: false, micMuted: false, lastChordEvent: '' });

// EQ / HeSuVi / Mic DSP
const dspTargetRenderName = ref('');
const autoEqTargetDevice = dspTargetRenderName;
const dspTargetCaptureName = ref('');
const loopbackMicId = ref('');
const loopbackOutId = ref('');
const micForm = ref({
  rnnoiseEnabled: false,
  highPassEnabled: true,
  highPassHz: 85,
  preampDb: 0,
  mudCutDb: -1.5,
  presenceDb: 2.0,
  hardwareBoostDb: 20
});
const eqForm = ref({ bassDb: 6.0, mudDb: -1.2, trebleDb: -2.2, airDb: 1.5 });
const hesuviForm = ref({ mode: 'SurroundOnly', hrir: 'atmos.wav', lfePct: 45 });

let pollTimer = null;
let appPollTick = 0;
let pollBusy = false;

const renderDevices = computed(() => store.audioState?.renderDevices || []);
const captureDevices = computed(() => store.audioState?.captureDevices || []);
const visibleRenderDevices = computed(() =>
  showVirtual.value ? renderDevices.value : renderDevices.value.filter(d => !d.isVirtual || d.isVirtualCable)
);
const visibleCaptureDevices = computed(() =>
  showVirtual.value ? captureDevices.value : captureDevices.value.filter(d => !d.isVirtual || d.isVirtualCable)
);

const mirrorCandidateOutputs = computed(() => {
  const srcId = mirrorSourceId.value || roleMainOutId.value;
  return visibleRenderDevices.value.filter(d => d.id !== srcId);
});

const activeTargetMap = computed(() => {
  const map = {};
  for (const t of store.audioState?.router?.targets || []) {
    map[t.deviceId] = t;
  }
  return map;
});

const activeInputRouteMap = computed(() => {
  const map = {};
  for (const r of store.audioState?.router?.inputRoutes || []) {
    map[r.id] = r;
  }
  return map;
});

const selectedMirrorCount = computed(() =>
  Object.entries(mirrorConfigs.value).filter(([id, cfg]) => cfg.selected && id !== (mirrorSourceId.value || roleMainOutId.value)).length
);

function setBanner(text, isError = false, opts = {}) {
  statusBanner.value = text ? { text, isError } : null;
  if (text) {
    notify(text, isError, {
      category: isError ? 'error_warning' : 'hardware_audio_display',
      source: 'Audio & Mic',
      recordInFeed: true,
      ...opts
    });
  }
}

function getMirrorCfg(id) {
  if (!mirrorConfigs.value[id]) {
    mirrorConfigs.value[id] = { selected:false,gainPct:100,muted:false,delayMs:0,downmixHeadroom:true,lfePct:35 };
  }
  return mirrorConfigs.value[id];
}

function renderLabel(d) {
  return d?.shortLabel || d?.name || 'Unknown Output';
}

function captureLabel(c) {
  return c?.shortLabel || c?.name || 'Unknown Input';
}

function deviceLabelById(id) {
  if (!id) return 'System Default';
  const r = renderDevices.value.find(x => x.id === id);
  if (r) return renderLabel(r);
  const c = captureDevices.value.find(x => x.id === id);
  if (c) return captureLabel(c);
  return id.length > 18 ? id.slice(0, 14) + '...' : id;
}

onMounted(() => {
  loadAudio(true);
  loadAppSessions();
  loadAudioAutomation();
  loadAutoEqCatalog();
  pollTimer = setInterval(() => {
    loadAudio(false);
    appPollTick++;
    if (appPollTick % 3 === 0 && activeSubTab.value === 'apps') loadAppSessions();
  }, 550);
});

onUnmounted(() => {
  if (pollTimer) clearInterval(pollTimer);
});

async function loadAudio(syncForms = true) {
  if (!syncForms && pollBusy) return;
  pollBusy = true;
  try {
    const s = await api('/api/audio/state');
    store.audioState = s;
    if (syncForms && s) {
      if (s.mic?.dsp) {
        micForm.value = {
          rnnoiseEnabled: !!s.mic.dsp.rnnoiseEnabled,
          highPassEnabled: !!s.mic.dsp.highPassEnabled,
          highPassHz: s.mic.dsp.highPassHz,
          preampDb: s.mic.dsp.preampDb,
          mudCutDb: s.mic.dsp.mudCutDb,
          presenceDb: s.mic.dsp.presenceDb,
          hardwareBoostDb: s.mic.hardwareBoostDb !== null && s.mic.hardwareBoostDb !== undefined
            ? Math.round(s.mic.hardwareBoostDb / 10) * 10 : 20
        };
      }
      if (s.eq) {
        eqForm.value = { bassDb: s.eq.bassGain, mudDb: s.eq.mudGain, trebleDb: s.eq.trebleGain, airDb: s.eq.airGain };
      }
      if (s.hesuvi) {
        hesuviForm.value.mode = s.hesuvi.mode;
        hesuviForm.value.hrir = s.hesuvi.activeHrir;
      }

      const rDevs = s.renderDevices || [];
      const cDevs = s.captureDevices || [];
      if (rDevs.length) {
        const defOut = rDevs.find(d => d.isDefault) || rDevs[0];
        const commsOut = rDevs.find(d => d.isDefaultComms) || defOut;
        roleMainOutId.value = defOut.id;
        roleCommsOutId.value = commsOut.id;
        if (!mirrorSourceId.value || !rDevs.some(d => d.id === mirrorSourceId.value)) {
          mirrorSourceId.value = s.router?.sourceDeviceId || defOut.id;
        }
        if (!dspTargetRenderName.value) dspTargetRenderName.value = defOut.name;
        if (!loopbackOutId.value) loopbackOutId.value = defOut.id;
        if (!newRouteOutputId.value) {
          const vCable = rDevs.find(d => d.isVirtualCable);
          newRouteOutputId.value = (vCable || defOut).id;
        }
        if (s.router && typeof s.router.syncVolumeWithSource === 'boolean') {
          mirrorSyncVolume.value = s.router.syncVolumeWithSource;
        }
        // Sync active mirror target settings into builder checkboxes
        for (const t of s.router?.targets || []) {
          mirrorConfigs.value[t.deviceId] = {
            selected: true,
            gainPct: t.gainPct ?? 100,
            muted: !!t.muted,
            delayMs: t.delayMs ?? 0, downmixHeadroom: t.downmixHeadroom!==false, lfePct: t.lfePct??35
          };
        }
      }
      if (cDevs.length) {
        const defMic = cDevs.find(c => c.isDefault) || cDevs[0];
        const commsMic = cDevs.find(c => c.isDefaultComms) || defMic;
        roleMainMicId.value = defMic.id;
        roleCommsMicId.value = commsMic.id;
        if (!dspTargetCaptureName.value) dspTargetCaptureName.value = commsMic.name;
        if (!loopbackMicId.value) loopbackMicId.value = commsMic.id;
        if (!newRouteInputId.value) newRouteInputId.value = defMic.id;
      }

      // Hydrate draft input routes if backend already has active routes
      if ((s.router?.inputRoutes?.length || 0) > 0 && draftInputRoutes.value.length === 0) {
        draftInputRoutes.value = s.router.inputRoutes.map(r => ({
          id: r.id,
          inputDeviceId: r.inputDeviceId,
          inputNameHint: r.inputName,
          outputDeviceId: r.outputDeviceId,
          outputNameHint: r.outputName,
          gainPct: r.gainPct ?? 100,
          muted: !!r.muted
        }));
      }

      if (s.nucleusAudio) {
        if (!nucP1Id.value && s.nucleusAudio.player1DeviceId && s.nucleusAudio.player1DeviceId !== 'Default')
          nucP1Id.value = s.nucleusAudio.player1DeviceId;
        if (!nucP2Id.value && s.nucleusAudio.player2DeviceId && s.nucleusAudio.player2DeviceId !== 'Default')
          nucP2Id.value = s.nucleusAudio.player2DeviceId;
      }
    }
  } catch {} finally {
    pollBusy = false;
  }
}

async function applyRole(deviceId, scope, label) {
  if (!deviceId) return;
  try {
    const r = await api('/api/audio/default-device', { id: deviceId, scope });
    setBanner(r.message || `Updated ${label}.`, !r.ok);
    loadAudio(true);
  } catch (err) {
    setBanner(`Failed updating ${label}: ${err?.message || err}`, true);
  }
}

async function applyOutputGroup() {
  const srcId = mirrorSourceId.value || roleMainOutId.value;
  if (!srcId) { setBanner('Select a source playback device first.', true); return; }
  const targets = Object.entries(mirrorConfigs.value)
    .filter(([id, cfg]) => cfg.selected && id !== srcId)
    .map(([id, cfg]) => {
      const dev = renderDevices.value.find(d => d.id === id);
      return {
        deviceId: id,
        deviceNameHint: dev?.name || '',
        gainPct: Number(cfg.gainPct ?? 100),
        muted: !!cfg.muted,
        delayMs: Number(cfg.delayMs ?? 0), downmixHeadroom: cfg.downmixHeadroom!==false, lfePct:Number(cfg.lfePct??35)
      };
    });

  routerBusy.value = true;
  try {
    const r = await api('/api/audio/router/output-group', {
      sourceDeviceId: srcId,
      targets,
      pauseOnNucleus: mirrorPauseOnNucleus.value,
      syncVolumeWithSource: mirrorSyncVolume.value
    });
    setBanner(r.message || (r.ok ? 'Output mirror group updated.' : 'Failed updating output group.'), !r.ok);
    loadAudio(true);
  } catch (err) {
    setBanner(`Failed updating output group: ${err?.message || err}`, true);
  } finally {
    routerBusy.value = false;
  }
}

async function toggleVolumeSync() {
  const r = await api('/api/audio/router/volume-sync', { enabled: mirrorSyncVolume.value });
  setBanner(r.message, !r.ok);
}

async function stopOutputGroup() {
  routerBusy.value = true;
  try {
    const r = await api('/api/audio/router/output-stop', {});
    setBanner(r.message, !r.ok);
    loadAudio(false);
  } catch (err) {
    setBanner(`Failed stopping output mirror: ${err?.message || err}`, true);
  } finally {
    routerBusy.value = false;
  }
}

async function liveTweakTarget(id) {
  const cfg = getMirrorCfg(id);
  if (!activeTargetMap.value[id]) return;
  await api('/api/audio/router/output-target', {
    deviceId: id,
    gainPct: Number(cfg.gainPct ?? 100),
    muted: !!cfg.muted,
    delayMs: Number(cfg.delayMs ?? 0)
  });
}

function toggleMirrorSelection(id) {
  const cfg = getMirrorCfg(id);
  cfg.selected = !cfg.selected;
}

async function setMatrix(mode) {
  routerBusy.value = true;
  try {
    const r = await api('/api/audio/matrix', { mode });
    setBanner(r.message, !r.ok);
    loadAudio(true);
  } catch (err) {
    setBanner(`Failed applying audio matrix preset: ${err?.message || err}`, true);
  } finally {
    routerBusy.value = false;
  }
}

// Input / Mic Mix-and-Match Router
function addInputRouteDraft() {
  if (!newRouteInputId.value || !newRouteOutputId.value) {
    setBanner('Pick both an input device and a destination output.', true);
    return;
  }
  const dup = draftInputRoutes.value.some(
    r => r.inputDeviceId === newRouteInputId.value && r.outputDeviceId === newRouteOutputId.value
  );
  if (dup) {
    setBanner('That Input -> Output route is already in your mix list.', true);
    return;
  }
  const inDev = captureDevices.value.find(c => c.id === newRouteInputId.value);
  const outDev = renderDevices.value.find(d => d.id === newRouteOutputId.value);
  draftInputRoutes.value.push({
    id: Math.random().toString(16).slice(2, 10),
    inputDeviceId: newRouteInputId.value,
    inputNameHint: inDev?.name || '',
    outputDeviceId: newRouteOutputId.value,
    outputNameHint: outDev?.name || '',
    gainPct: 100,
    muted: false
  });
}

async function removeInputRoute(idx) {
  const route = draftInputRoutes.value[idx];
  draftInputRoutes.value.splice(idx, 1);
  if (route && activeInputRouteMap.value[route.id]) {
    const r = await api('/api/audio/router/input-route-stop', { id: route.id });
    setBanner(r.message, !r.ok);
    loadAudio(false);
  }
}

async function applyInputRoutes() {
  inputBusy.value = true;
  try {
    const r = await api('/api/audio/router/input-routes', { routes: draftInputRoutes.value });
    setBanner(r.message, !r.ok);
    loadAudio(false);
  } catch (err) {
    setBanner(`Failed updating input routes: ${err?.message || err}`, true);
  } finally {
    inputBusy.value = false;
  }
}

async function stopAllInputRoutes() {
  inputBusy.value = true;
  try {
    const r = await api('/api/audio/router/input-stop', {});
    setBanner(r.message, !r.ok);
    loadAudio(false);
  } catch (err) {
    setBanner(`Failed stopping input routes: ${err?.message || err}`, true);
  } finally {
    inputBusy.value = false;
  }
}

async function liveTweakInputRoute(route) {
  if (!activeInputRouteMap.value[route.id]) return;
  await api('/api/audio/router/input-route-update', {
    id: route.id,
    gainPct: Number(route.gainPct ?? 100),
    muted: !!route.muted
  });
}

async function quickMonitorMicToMain(cap) {
  const outId = roleMainOutId.value || renderDevices.value[0]?.id;
  if (!outId) { setBanner('No output device available to monitor to.', true); return; }
  const existing = draftInputRoutes.value.find(r => r.inputDeviceId === cap.id && r.outputDeviceId === outId);
  if (existing && activeInputRouteMap.value[existing.id]) {
    await api('/api/audio/router/input-route-stop', { id: existing.id });
    draftInputRoutes.value = draftInputRoutes.value.filter(r => r.id !== existing.id);
    setBanner(`Stopped monitoring ${captureLabel(cap)}.`);
  } else {
    if (!existing) {
      const outDev = renderDevices.value.find(d => d.id === outId);
      draftInputRoutes.value.push({
        id: Math.random().toString(16).slice(2, 10),
        inputDeviceId: cap.id,
        inputNameHint: cap.name,
        outputDeviceId: outId,
        outputNameHint: outDev?.name || '',
        gainPct: 100,
        muted: false
      });
    }
    await applyInputRoutes();
  }
  loadAudio(false);
}

// Saved Unified Mix Scenes
async function saveCurrentAsScene() {
  const name = newSceneName.value.trim();
  if (!name || !roleMainOutId.value) {
    setBanner('Enter a scene name first.', true);
    return;
  }
  const srcId = mirrorSourceId.value || roleMainOutId.value;
  const outputTargets = Object.entries(mirrorConfigs.value)
    .filter(([id, cfg]) => cfg.selected && id !== srcId)
    .map(([id, cfg]) => {
      const dev = renderDevices.value.find(d => d.id === id);
      return {
        deviceId: id,
        deviceNameHint: dev?.name || '',
        gainPct: Number(cfg.gainPct ?? 100),
        muted: !!cfg.muted,
        delayMs: Number(cfg.delayMs ?? 0), downmixHeadroom: cfg.downmixHeadroom!==false, lfePct:Number(cfg.lfePct??35)
      };
    });

  const r = await api('/api/audio/scenes/save', {
    name,
    icon: '',
    sourceDeviceId: srcId,
    primaryDeviceId: roleMainOutId.value,
    mirrorDeviceIds: outputTargets.map(t => t.deviceId),
    outputTargets,
    inputRoutes: draftInputRoutes.value,
    commsDeviceId: roleCommsOutId.value || roleMainOutId.value,
    micDeviceId: roleMainMicId.value || '',
    commsMicDeviceId: roleCommsMicId.value || roleMainMicId.value || '',
    pauseOnNucleus: mirrorPauseOnNucleus.value
  });
  setBanner(r.message, !r.ok);
  if (r?.scenes) savedScenes.value = r.scenes;
  newSceneName.value = '';
}

async function applyAudioScene(id) {
  routerBusy.value = true;
  try {
    const r = await api('/api/audio/scenes/apply', { id });
    setBanner(r.message, !r.ok);
    const sc = savedScenes.value.find(s => s.id === id);
    if (sc) {
      draftInputRoutes.value = (sc.inputRoutes || []).map(x => ({ ...x }));
      mirrorConfigs.value = {};
      for (const t of sc.outputTargets || []) {
        mirrorConfigs.value[t.deviceId] = {
          selected: true,
          gainPct: t.gainPct ?? 100,
          muted: !!t.muted,
          delayMs: t.delayMs ?? 0, downmixHeadroom: t.downmixHeadroom!==false, lfePct: t.lfePct??35
        };
      }
    }
    loadAudio(true);
  } catch (err) {
    setBanner(`Failed applying audio scene: ${err?.message || err}`, true);
  } finally {
    routerBusy.value = false;
  }
}

async function deleteAudioScene(id) {
  const r = await api('/api/audio/scenes/delete', { id });
  setBanner(r.message, !r.ok);
  if (r?.scenes) savedScenes.value = r.scenes;
}

// Device Volume / Format / Test Chime
async function setDevVol(id, volumePct, mute, isCapture = false) {
  const r = await api('/api/audio/volume', { id, volumePct, mute, isCapture });
  const lbl = deviceLabelById(id);
  const summary = mute !== null && mute !== undefined
    ? `${mute ? 'Muted' : 'Unmuted'} ${isCapture ? 'microphone' : 'output'} '${lbl}'`
    : `Set ${isCapture ? 'microphone' : 'output'} '${lbl}' volume to ${volumePct}%`;
  setBanner(r?.message || summary, r?.ok === false);
  loadAudio(false);
}

async function setDeviceFormat(deviceId, channels, bits) {
  formatBusyId.value = deviceId;
  try {
    const r = await api('/api/audio/format', { deviceId, channels, bits, rate: 48000 });
    setBanner(r.message, !r.ok);
    loadAudio(false);
  } catch (err) {
    setBanner(err?.message || 'Format change failed.', true);
  } finally {
    formatBusyId.value = '';
  }
}

async function testSpeakerDevice(id, label = 'Output') {
  testingDeviceId.value = id;
  try {
    notify(`Playing stereo L-R-Chord chime on ${label}...`);
    const r = await api('/api/audio/test-device', { id });
    lastTestResult.value = r.message || '';
    setBanner(r.message, !r.ok || r.signalDetected === false);
    loadAudio(false);
  } catch (err) {
    setBanner(err?.message || 'Speaker test failed.', true);
  } finally {
    testingDeviceId.value = '';
  }
}

// Per-App Routing
async function loadAppSessions() {
  try {
    const r = await api('/api/audio/apps');
    if (r?.ok) {
      appSessions.value = r.apps || [];
      policyApiAvailable.value = r.policyApiAvailable !== false;
    }
  } catch {}
}

async function routeApp(pid, deviceId, flow) {
  const r = await api('/api/audio/app-route', { pid, deviceId, flow });
  setBanner(r.message, !r.ok);
  setTimeout(() => loadAppSessions(), 300);
}

async function setAppVol(pid, volumePct, mute) {
  const app = appSessions.value.find(a => a.pid === pid);
  const r = await api('/api/audio/app-volume', { pid, volumePct, mute });
  const appName = app?.name || `PID ${pid}`;
  const summary = mute !== null && mute !== undefined
    ? `${mute ? 'Muted' : 'Unmuted'} app '${appName}'`
    : `Set '${appName}' audio volume to ${volumePct}%`;
  setBanner(r?.message || summary, r?.ok === false);
  loadAppSessions();
}

async function resetAllAppRoutes() {
  const r = await api('/api/audio/app-reset', {});
  setBanner(r.message, !r.ok);
  setTimeout(() => loadAppSessions(), 350);
}

async function saveNucleusAudio() {
  if (!nucP1Id.value || !nucP2Id.value) {
    setBanner('Choose both Player 1 and Player 2 audio outputs.', true);
    return;
  }
  const r = await api('/api/audio/nucleus-routing', {
    player1DeviceId: nucP1Id.value,
    player2DeviceId: nucP2Id.value
  });
  setBanner(r.message, !r.ok);
  loadAudio(true);
}

async function loadAudioAutomation() {
  try {
    const [rr, sc, va] = await Promise.all([
      api('/api/audio/rules'),
      api('/api/audio/scenes'),
      api('/api/audio/voice-automation')
    ]);
    if (rr?.ok) savedRules.value = rr.rules || [];
    if (sc?.ok) savedScenes.value = sc.scenes || [];
    if (va?.ok && va.config) {
      voiceAuto.value = va.config;
      voiceAutoStatus.value = { currentlyDucking: va.currentlyDucking, micMuted: va.micMuted, lastChordEvent: va.lastChordEvent };
    }
  } catch {}
}

async function saveAutoRuleFromApp(a) {
  const rId = a.persistedRenderId || a.currentRenderId || '';
  const cId = a.persistedCaptureId || '';
  const r = await api('/api/audio/rules/save', { exeName: a.name, renderDeviceId: rId, captureDeviceId: cId, enabled: true });
  setBanner(r.message, !r.ok);
  if (r?.rules) savedRules.value = r.rules;
}

async function deleteAutoRule(exeName) {
  const r = await api('/api/audio/rules/delete', { exeName });
  setBanner(r.message, !r.ok);
  if (r?.rules) savedRules.value = r.rules;
}

async function applyRulesNow() {
  const r = await api('/api/audio/rules/apply-now', {});
  setBanner(r.message, !r.ok);
  loadAppSessions();
}

// DSP / EQ / HeSuVi / Voice Ducking
async function saveVoiceAutomation() {
  const r = await api('/api/audio/voice-automation', voiceAuto.value);
  if (r?.ok) {
    voiceAutoStatus.value = { currentlyDucking: r.currentlyDucking, micMuted: r.micMuted, lastChordEvent: r.lastChordEvent };
    setBanner('Saved Voice Ducking and Push-to-Mute chord settings.');
  }
}

async function toggleMicNow() {
  const r = await api('/api/audio/mic-toggle', {});
  setBanner(r.message, !r.ok);
  loadAudioAutomation();
  loadAudio(false);
}

async function saveMic() {
  const r = await api('/api/audio/mic-dsp', {
    ...micForm.value,
    targetDeviceName: dspTargetCaptureName.value || ''
  });
  setBanner(r.message, !r.ok);
}

async function runMicTest() {
  loopbackBusy.value = true;
  try {
    const r = await api('/api/audio/mic-test', {
      captureDeviceId: loopbackMicId.value || null,
      playbackDeviceId: loopbackOutId.value || null
    });
    setBanner(r.message, !r.ok);
  } catch (err) {
    setBanner(`Mic loopback test failed: ${err?.message || err}`, true);
  } finally {
    loopbackBusy.value = false;
  }
}

const discordFixBusy = ref(false);
async function fixDiscordAudioSubsystem() {
  discordFixBusy.value = true;
  try {
    const r = await api('/api/audio/discord/fix-subsystem', { relaunch: true });
    setBanner(r?.message || 'Updated Discord audio subsystem.', !r?.ok);
    await loadAudio(true);
  } catch (err) {
    setBanner(`Failed updating Discord audio subsystem: ${err?.message || err}`, true);
  } finally {
    discordFixBusy.value = false;
  }
}

async function openDiscordVoiceSettings() {
  const r = await api('/api/audio/discord/open-voice-settings', {});
  setBanner(r?.message || 'Opened Discord Voice & Video settings.', !r?.ok);
}

const realtekJackBusy = ref(false);
const sceneEqBusy = ref(false);
const vmEngineBusy = ref(false);

const voicemeeterDetected = computed(() =>
  Boolean(
    store.audioState?.virtualCableDetected ||
    store.audioState?.voicemeeterInstalled ||
    store.audioState?.voicemeeterRunning ||
    (store.audioState?.idleVoicemeeterCount || 0) > 0 ||
    (store.audioState?.parkedVirtualCount || 0) > 0 ||
    renderDevices.value.some(d => /voicemeeter/i.test(d.name || ''))
  )
);

async function applySceneEqPreset(presetId) {
  if (!presetId || sceneEqBusy.value) return;
  sceneEqBusy.value = true;
  try {
    const r = await api('/api/audio/eqapo/scene-preset', {
      presetId,
      targetDeviceName: dspTargetRenderName.value || ''
    });
    setBanner(r?.message || `Applied Scene EQ preset: ${presetId}`, !r?.ok);
    await loadAudio(true);
  } catch (err) {
    setBanner(`Failed applying Scene EQ preset: ${err?.message || err}`, true);
  } finally {
    sceneEqBusy.value = false;
  }
}

async function restartVoicemeeterEngine() {
  if (vmEngineBusy.value) return;
  vmEngineBusy.value = true;
  try {
    const r = await api('/api/audio/voicemeeter/restart-engine', {});
    setBanner(r?.message || 'Restarted Voicemeeter audio engine.', !r?.ok);
    await loadAudio(false);
  } catch (err) {
    setBanner(`Failed restarting Voicemeeter audio engine: ${err?.message || err}`, true);
  } finally {
    vmEngineBusy.value = false;
  }
}
async function openRealtekAudioConsole() {
  const r = await api('/api/audio/open-realtek-console', {});
  setBanner(r?.message || 'Opened Realtek Audio Console.', !r?.ok);
}

async function switchMicToRearPink() {
  realtekJackBusy.value = true;
  try {
    const r = await api('/api/audio/switch-mic-rear-pink', {});
    setBanner(r?.message || 'Switched default mic to Rear Pink.', !r?.ok);
    await loadAudio(true);
  } catch (err) {
    setBanner(`Failed switching default mic: ${err?.message || err}`, true);
  } finally {
    realtekJackBusy.value = false;
  }
}

async function applyEq(preset) {
  const body = preset === 'custom'
    ? { preset: 'custom', ...eqForm.value, targetDeviceName: dspTargetRenderName.value || '' }
    : { preset, targetDeviceName: dspTargetRenderName.value || '' };
  const r = await api('/api/audio/eq', body);
  setBanner(r.message, !r.ok);
  loadAudio(true);
}

// Wave 4: 216-Headset Offline AutoEq Harman 2018 Parametric EQ Studio
const autoEqCatalog = ref(null);
const autoEqSearch = ref('');
const selectedAutoEqId = ref('beyerdynamic-mmx-330-pro');
const autoEqBassDelta = ref(0);
const autoEqTrebleDelta = ref(0);
const autoEqKeepHesuvi = ref(true);
const autoEqBusy = ref(false);

const autoEqFilterCount = computed(() =>
  (autoEqSearch.value.trim() ? 1 : 0) +
  (autoEqBassDelta.value !== 0 ? 1 : 0) +
  (autoEqTrebleDelta.value !== 0 ? 1 : 0)
);

function clearAutoEqFilters() {
  autoEqSearch.value = '';
  autoEqBassDelta.value = 0;
  autoEqTrebleDelta.value = 0;
}

const filteredAutoEqProfiles = computed(() => {
  const list = autoEqCatalog.value?.profiles || [];
  const q = autoEqSearch.value.trim().toLowerCase();
  if (!q) return list;
  const toks = q.split(/\s+/);
  return list.filter(p => {
    const blob = `${p.brand} ${p.model} ${p.formFactor}`.toLowerCase();
    return toks.every(t => blob.includes(t));
  });
});

async function loadAutoEqCatalog() {
  try {
    const r = await api('/api/wave4/hardware/autoeq').catch(() => null);
    if (r?.ok) {
      autoEqCatalog.value = r;
      autoEqBassDelta.value = r.bassDeltaDb ?? 0;
      autoEqTrebleDelta.value = r.trebleDeltaDb ?? 0;
      autoEqKeepHesuvi.value = r.keepHeSuVi !== false;
      if (r.autoEqTargetDeviceName) autoEqTargetDevice.value = r.autoEqTargetDeviceName;
      if (r.activeProfileId) selectedAutoEqId.value = r.activeProfileId;
      else if (r.detectedProfileIds?.length) selectedAutoEqId.value = r.detectedProfileIds[0];
    }
  } catch {}
}

async function applyAutoEqSelected() {
  if (!selectedAutoEqId.value || autoEqBusy.value) return;
  autoEqBusy.value = true;
  try {
    const r = await api('/api/wave4/hardware/autoeq/apply', {
      profileId: selectedAutoEqId.value,
      bassDeltaDb: autoEqBassDelta.value,
      trebleDeltaDb: autoEqTrebleDelta.value,
      targetDeviceName: dspTargetRenderName.value || '',
      keepHeSuVi: autoEqKeepHesuvi.value
    });
    setBanner(r?.message || 'Applied AutoEq Harman curve.', !r?.ok);
    await Promise.all([loadAutoEqCatalog(), loadAudio(true)]);
  } finally {
    autoEqBusy.value = false;
  }
}

async function rollbackAutoEqCurve() {
  if (autoEqBusy.value) return;
  autoEqBusy.value = true;
  try {
    const r = await api('/api/wave4/hardware/autoeq/rollback', {});
    setBanner(r?.message || 'Restored previous EQ curve.', !r?.ok);
    await Promise.all([loadAutoEqCatalog(), loadAudio(true)]);
  } finally {
    autoEqBusy.value = false;
  }
}

async function applyHesuvi() {
  const r = await api('/api/audio/hesuvi', {
    ...hesuviForm.value,
    targetDeviceName: dspTargetRenderName.value || ''
  });
  setBanner(r.message, !r.ok);
}

async function openRealtek() {
  let r = await api('/api/audio/open-realtek-console', {}).catch(() => null);
  if (!r || r.ok === false) {
    const fb = await api('/api/audio/realtek-console', {}).catch(() => null);
    if (fb) r = fb;
  }
  if (r) setBanner(r.message, !r.ok);
}

const openApoConfigurator = async () => {
  const r = await api('/api/audio/apo-configurator', {});
  setBanner(r.message, !r.ok);
};

async function healEqualizerApoNow() {
  const r = await api('/api/audio/heal-apo', {});
  setBanner(r?.message || 'Checked Equalizer APO hooks & 48 kHz formats.', !r?.ok);
  await loadAudio(true);
}

async function parkIdleVirtualNow() {
  const r = await api('/api/audio/park-virtual', {});
  setBanner(r?.message || 'Parked idle Voicemeeter endpoints.', !r?.ok);
  await loadAudio(true);
}

async function restoreParkedVirtualNow() {
  const r = await api('/api/audio/restore-virtual', {});
  setBanner(r?.message || 'Restored parked virtual endpoints.', !r?.ok);
  await loadAudio(true);
}

// Keyboard Volume Wheel & 4 Media Keys Everywhere (v7.98 -> v7.99 Remappable)
const kbMediaBusy = ref(false);
const kbCustomizeOpen = ref(false);
const kbMedia = computed(() => store.audioState?.keyboardMedia || null);

const KB_WHEEL_MODES = [
  { id: 'SyncedActiveOutputs', label: 'Synced Active Outputs (Main + Voice + Paired Headset/Speakers)' },
  { id: 'DefaultMainOnly', label: 'Main Output Only (Games / Media)' },
  { id: 'VoiceCommsOnly', label: 'Voice Output Only (Discord / Calls)' },
  { id: 'SpecificDevice', label: 'Pin Wheel Exclusively to One Specific Audio Output...' },
  { id: 'AllPhysicalOutputs', label: 'All Connected Physical Outputs Together' }
];

const KB_BUTTON_ACTIONS = [
  { id: 'AutoMediaSmart', label: 'Smart Everywhere (Jukebox -> SmartCinema -> Browser/OS)' },
  { id: 'JukeboxOnly', label: 'UCC Music / OST Jukebox Only' },
  { id: 'CinemaOnly', label: 'SmartCinema (mpv / MPC-HC / VLC) Only' },
  { id: 'OsDefaultOnly', label: 'Windows Default SMTC Only' },
  { id: 'GlobalMuteAll', label: 'Volume Turn Off (Mute All Physical Outputs)' },
  { id: 'MuteMainOnly', label: 'Mute Main Output Only' },
  { id: 'MuteVoiceOnly', label: 'Mute Voice Output Only' },
  { id: 'MuteMicToggle', label: 'Toggle Microphone Mute' },
  { id: 'DeafenAudioAndMic', label: 'Deafen (Mute All Audio + Mic Together)' },
  { id: 'CycleAudioPreset', label: 'Cycle Audio Output (Headset <-> Speakers <-> All)' },
  { id: 'SwitchDisplayDeskTv', label: 'Switch Display (Desk <-> TV)' },
  { id: 'ToggleOverlay', label: 'Toggle Performance Overlay' },
  { id: 'Disabled', label: 'Disabled' }
];

async function updateKbMediaPatch(patch) {
  kbMediaBusy.value = true;
  try {
    const cur = kbMedia.value?.config || {};
    const r = await api('/api/audio/keyboard-media/config', { ...cur, ...patch });
    if (r?.status && store.audioState) store.audioState.keyboardMedia = r.status;
    setBanner(r?.message || 'Updated keyboard media & volume wheel mapping.', !r?.ok);
  } finally {
    kbMediaBusy.value = false;
  }
}

async function toggleKbMediaSetting(field, val) {
  if (field === 'syncVolumeWheelAcrossActiveOutputs') {
    mirrorSyncVolume.value = !!val;
    await updateKbMediaPatch({ syncVolumeWheelAcrossActiveOutputs: val, wheelTargetMode: val ? 'SyncedActiveOutputs' : 'DefaultMainOnly' });
    try { await api('/api/audio/router/volume-sync', { enabled: !!val }); } catch {}
  } else if (field === 'globalMuteAllOutputs') {
    await updateKbMediaPatch({ globalMuteAllOutputs: val, muteAction: val ? 'GlobalMuteAll' : 'MuteMainOnly' });
  } else {
    await updateKbMediaPatch({ [field]: val });
  }
}

async function testKbMediaKey(action) {
  const r = await api('/api/audio/keyboard-media/test', { action });
  if (r?.status && store.audioState) store.audioState.keyboardMedia = r.status;
  const tgt = r?.status?.telemetry?.lastTarget || action;
  setBanner(`Keyboard ${action} -> ${tgt}`, !r?.ok);
}

async function alignKbVolumes() {
  kbMediaBusy.value = true;
  try {
    const r = await api('/api/audio/keyboard-media/align-volumes', {});
    await loadAudio(false);
    setBanner(r?.message || 'Aligned output volumes.', !r?.ok);
  } finally {
    kbMediaBusy.value = false;
  }
}

async function clearKbMediaLog() {
  kbMediaBusy.value = true;
  try {
    const r = await api('/api/audio/keyboard-media/clear-log', {});
    if (r?.status && store.audioState) store.audioState.keyboardMedia = r.status;
    await loadAudio(false);
    setBanner(r?.message || 'Cleared keyboard media key telemetry log.', r?.ok === false);
  } finally {
    kbMediaBusy.value = false;
  }
}

async function healKbDriver() {
  kbMediaBusy.value = true;
  try {
    const r = await api('/api/audio/keyboard-media/heal', {});
    await loadAudio(false);
    setBanner(r?.message || 'Verified keyboard driver.', !r?.ok);
  } finally {
    kbMediaBusy.value = false;
  }
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header" style="align-items:flex-start;gap:14px;">
      <div style="flex:1;min-width:280px;">
        <h1 class="section-title">Audio, Voice &amp; Mic Routing Studio</h1>
        <p class="section-desc">Native in-process WASAPI engine for grouping, mirroring, and mixing any combination of outputs and inputs with independent roles, gain, lip-sync delay, per-app routing, and scoped Equalizer APO DSP.</p>
      </div>
      <div class="btn-row" style="flex-shrink:0;white-space:nowrap;">
        <button class="btn btn-sm btn-teal" @click="toggleMicNow">
          <BreezeIcon :name="store.audioState?.mic?.muted ? 'mic-off' : 'mic'" :size="14" />
          {{ store.audioState?.mic?.muted ? 'Unmute Mic' : 'Mute Mic' }}
        </button>
        <button v-if="store.audioState?.realtekDriverAvailable" class="btn btn-sm btn-teal" @click="openRealtek">Realtek Console</button>
        <button v-if="store.audioState?.hasHeSuVi" class="btn btn-sm btn-teal" @click="launchTool('hesuviGui')">HeSuVi GUI</button>
        <button class="btn btn-sm btn-teal" @click="loadAudio(true); loadAppSessions()">
          <BreezeIcon name="refresh" :size="14" /> Refresh
        </button>
      </div>
    </div>

    <!-- Live Honest Subsystem Status Strip -->
    <div class="btn-row" style="margin-bottom:10px;gap:5px;flex-wrap:wrap;align-items:center;">
      <span class="badge" :class="store.audioState?.router?.active ? 'badge-emerald' : 'badge-teal'">
        Output: {{ store.audioState?.router?.active ? `Active (${store.audioState.router.targets?.length || 0})` : 'Solo' }}
      </span>
      <span class="badge" :class="store.audioState?.router?.inputRoutesActive ? 'badge-emerald' : 'badge-teal'">
        Input Mix: {{ store.audioState?.router?.inputRoutesActive ? `${store.audioState.router.inputRoutes?.length || 0} live` : 'Off' }}
      </span>
      <span
        class="badge"
        :class="!store.audioState?.hasEqApo ? 'badge-rose' : (store.audioState?.eqApoHookedRender === false ? 'badge-amber' : 'badge-emerald')"
        title="Verifies real Windows FxProperties APO hook on active headphone/speaker output &amp; microphone"
      >
        Equalizer APO: {{ !store.audioState?.hasEqApo ? 'Missing' : (store.audioState?.eqApoHookedRender === false ? 'Unhooked (Click Heal)' : (store.audioState?.eqApoWiredEq || store.audioState?.eqApoWiredMic ? 'Hooked & Scoped' : 'Hooked')) }}
      </span>
      <button
        v-if="store.audioState?.hasEqApo && store.audioState?.eqApoHookedRender === false"
        class="btn btn-sm btn-emerald"
        style="padding:2px 8px;font-size:11px;"
        @click="healEqualizerApoNow"
        title="Clean empty Win11 CompositeFX overrides &amp; re-bind Equalizer APO SFX/EFX hook cleanly without altering your microphone sample rate"
      >
        Heal APO Hook
      </button>
      <span class="badge" :class="store.audioState?.hasRnnoise ? 'badge-emerald' : 'badge-amber'">
        RNNoise: {{ store.audioState?.hasRnnoise ? 'Ready' : 'Missing' }}
      </span>
      <span class="badge" :class="store.audioState?.hasHeSuVi ? 'badge-emerald' : 'badge-amber'">
        HeSuVi: {{ store.audioState?.hasHeSuVi ? `${store.audioState.hrirCount} HRIRs` : 'Missing' }}
      </span>
      <span v-if="store.audioState?.realtekDriverAvailable" class="badge" :class="store.audioState?.realtekMultiStream ? 'badge-emerald' : 'badge-amber'">
        Realtek: {{ store.audioState?.realtekMultiStream ? 'MultiStream Split' : 'Merged' }}
      </span>
      <span class="badge" :class="store.audioState?.virtualCableDetected ? 'badge-emerald' : (store.audioState?.parkedVirtualCount > 0 ? 'badge-teal' : 'badge-amber')">
        Virtual Cable: {{ store.audioState?.virtualCableDetected ? 'Ready' : (store.audioState?.parkedVirtualCount > 0 ? `${store.audioState.parkedVirtualCount} Parked` : 'None') }}
      </span>
      <button
        v-if="store.audioState?.idleVoicemeeterCount > 0"
        class="btn btn-sm btn-amber"
        style="padding:2px 8px;font-size:11px;"
        @click="parkIdleVirtualNow"
        title="Hide unused Voicemeeter virtual endpoints while Voicemeeter is closed so games never mis-select Voicemeeter Out B1 as your mic (1-click reversible)"
      >
        Park {{ store.audioState.idleVoicemeeterCount }} Idle Voicemeeter
      </button>
      <button
        v-if="store.audioState?.parkedVirtualCount > 0"
        class="btn btn-sm btn-cyan"
        style="padding:2px 8px;font-size:11px;"
        @click="restoreParkedVirtualNow"
        title="Instantly unhide all parked Voicemeeter virtual audio endpoints"
      >
        Restore {{ store.audioState.parkedVirtualCount }} Virtual
      </button>
      <button
        v-if="voicemeeterDetected"
        class="btn btn-sm btn-purple"
        style="padding:2px 8px;font-size:11px;"
        :disabled="vmEngineBusy"
        title="Trigger VBVMR_SetParameterFloat('Command.Restart', 1) via Voicemeeter C-API to clear buffer crackle/robotic audio instantly"
        @click="restartVoicemeeterEngine"
      >
        <BreezeIcon name="refresh" :size="11" /> {{ vmEngineBusy ? 'Restarting Engine…' : 'Restart Voicemeeter Audio Engine (Fix Crackle)' }}
      </button>
      <button v-if="!store.audioState?.hasEqApo || !store.audioState?.virtualCableDetected" class="btn btn-sm btn-cyan" style="padding:2px 8px;font-size:11px;" @click="switchTab('tab-system')">
        Companion Setup
      </button>
    </div>

    <!-- Inline Action Result Banner -->
    <div
      v-if="statusBanner"
      class="explain-box"
      :style="{ marginTop: 0, marginBottom: '12px', borderColor: statusBanner.isError ? 'var(--rose)' : 'var(--emerald)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '10px' }"
    >
      <span :style="{ color: statusBanner.isError ? 'var(--text-rose)' : 'var(--text-emerald)' }">{{ statusBanner.text }}</span>
      <button class="btn btn-sm btn-rose" style="padding:2px 8px;" @click="statusBanner = null" title="Close">
        <BreezeIcon name="x" :size="12" />
      </button>
    </div>

    <!-- Sub-Navigation Tabs -->
    <div class="btn-row" style="margin-bottom:14px;border-bottom:1px solid var(--border-subtle);padding-bottom:10px;gap:6px;flex-wrap:wrap;">
      <button class="chip" :class="{ active: activeSubTab === 'studio' }" @click="activeSubTab = 'studio'">
        <BreezeIcon name="layers" :size="14" /> Group &amp; Mix Studio
      </button>
      <button class="chip" :class="{ active: activeSubTab === 'mixer' }" @click="activeSubTab = 'mixer'">
        <BreezeIcon name="sliders" :size="14" /> All Devices Mixer ({{ visibleRenderDevices.length }} Out / {{ visibleCaptureDevices.length }} In)
      </button>
      <button class="chip" :class="{ active: activeSubTab === 'apps' }" @click="activeSubTab = 'apps'; loadAppSessions()">
        <BreezeIcon name="users" :size="14" /> Per-App &amp; Nucleus Split
      </button>
      <button class="chip" :class="{ active: activeSubTab === 'dsp' }" @click="activeSubTab = 'dsp'">
        <BreezeIcon name="headphones" :size="14" /> EQ, 3D Surround &amp; Mic DSP
      </button>
      <label style="margin-left:auto;display:inline-flex;align-items:center;gap:6px;font-size:12px;color:var(--text-muted);cursor:pointer;">
        <input type="checkbox" v-model="showVirtual" />
        Show Virtual Devices (Steam / VR)
      </label>
    </div>

    <!-- ================================================================ -->
    <!-- SUB-TAB 1: GROUP & MIX STUDIO                                    -->
    <!-- ================================================================ -->
    <template v-if="activeSubTab === 'studio'">
      <!-- Global Keyboard Volume Wheel & 4 Media Keys Everywhere (v7.98) -->
      <div v-if="kbMedia" class="card accent-teal" style="margin-bottom:14px;">
        <div class="card-title" style="flex-wrap:wrap;gap:8px;">
          <span>Keyboard Volume Wheel &amp; 4 Media Keys Everywhere</span>
          <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
            <span class="badge badge-emerald">{{ kbMedia.wheelMode }}</span>
            <span class="badge" :class="kbMedia.rawInputActive ? 'badge-cyan' : 'badge-amber'">
              {{ kbMedia.rawInputActive ? 'Global HID Sink Active' : 'OS Standard Mode' }}
            </span>
            <span v-if="kbMedia.hasRazerKeyboard" class="badge" :class="kbMedia.razerSynapseHealthy ? 'badge-emerald' : 'badge-rose'">
              Synapse 4: {{ kbMedia.razerSynapseHealthy ? 'Active' : 'Stopped' }}
            </span>
          </div>
        </div>
        <div class="card-sub" style="margin-bottom:10px;">
          Detected: <strong>{{ (kbMedia.keyboards || []).join(' + ') }}</strong> — Your keyboard wheel controls <strong>Audio Volume only (never page scroll)</strong>, and <strong>Previous, Play/Stop, Next &amp; Volume Turn Off (Mute)</strong> work everywhere across Music Jukebox (even in tray), SmartCinema (mpv / MPC-HC), YouTube/Browsers, and fullscreen games.
        </div>

        <!-- Live Hardware Key & Synced Outputs Telemetry Strip -->
        <div style="display:flex;flex-wrap:wrap;gap:6px;align-items:center;padding:8px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);margin-bottom:10px;">
          <span class="badge badge-teal" title="Live Windows Default + Synced Volume Wheel Events">
            Wheel Vol: {{ kbMedia.defaultVolumePct }}% ({{ kbMedia.telemetry?.wheelEvents || 0 }})
          </span>
          <span class="badge" :class="kbMedia.allPhysicalMuted || kbMedia.defaultMuted ? 'badge-rose' : 'badge-emerald'" title="Volume Turn Off (Mute) button status across physical outputs">
            Volume Off / Mute: {{ kbMedia.allPhysicalMuted || kbMedia.defaultMuted ? 'MUTED' : 'Live' }} ({{ kbMedia.telemetry?.muteEvents || 0 }})
          </span>
          <span class="badge badge-cyan" title="Previous Track key presses">
            Prev: {{ kbMedia.telemetry?.prevEvents || 0 }}
          </span>
          <span class="badge badge-cyan" title="Play / Pause / Stop key presses">
            Play / Stop: {{ kbMedia.telemetry?.playStopEvents || 0 }}
          </span>
          <span class="badge badge-cyan" title="Next Track key presses">
            Next: {{ kbMedia.telemetry?.nextEvents || 0 }}
          </span>
          <span v-if="kbMedia.telemetry?.lastKey" style="margin-left:auto;font-size:11.5px;color:var(--text-muted);">
            Last: <strong style="color:var(--text-main);">{{ kbMedia.telemetry.lastKey }}</strong> &rarr; {{ kbMedia.telemetry.lastTarget }}
            <span v-if="kbMedia.telemetry.lastTime">({{ kbMedia.telemetry.lastTime }})</span>
          </span>
        </div>

        <div class="grid-2" style="margin-bottom:10px;gap:10px;">
          <label v-if="kbMedia.hasRazerKeyboard" class="setting-row">
            <div>
              <div class="setting-label">Start Razer AppEngine with UCC</div>
              <div class="setting-hint">Only starts a missing helper. Keeps your Windows GPU and lighting choices.</div>
            </div>
            <input type="checkbox" :checked="!!kbMedia.config?.startKeyboardHelper" :disabled="kbMediaBusy" @change="updateKbMediaPatch({ startKeyboardHelper: $event.target.checked })" />
          </label>
          <label class="setting-row" style="padding:5px 0;cursor:pointer;">
            <div>
              <div class="setting-label">Sync Volume Wheel Across Active Outputs</div>
              <div class="setting-hint">Synced: {{ (kbMedia.syncedOutputs || []).join(' • ') || 'Main Default Output' }}</div>
            </div>
            <input
              type="checkbox"
              :checked="kbMedia.config?.syncVolumeWheelAcrossActiveOutputs !== false"
              :disabled="kbMediaBusy"
              @change="toggleKbMediaSetting('syncVolumeWheelAcrossActiveOutputs', $event.target.checked)"
            />
          </label>
          <label class="setting-row" style="padding:5px 0;cursor:pointer;">
            <div>
              <div class="setting-label">Volume Turn Off Mutes All Physical Outputs</div>
              <div class="setting-hint">Pressing Mute silences headsets &amp; speakers together cleanly</div>
            </div>
            <input
              type="checkbox"
              :checked="kbMedia.config?.globalMuteAllOutputs !== false"
              :disabled="kbMediaBusy"
              @change="toggleKbMediaSetting('globalMuteAllOutputs', $event.target.checked)"
            />
          </label>
          <label class="setting-row" style="padding:5px 0;cursor:pointer;">
            <div>
              <div class="setting-label">Route Prev / Play-Stop / Next Everywhere</div>
              <div class="setting-hint">Controls UCC Jukebox in tray, SmartCinema mpv/MPC-HC &amp; OS SMTC</div>
            </div>
            <input
              type="checkbox"
              :checked="kbMedia.config?.routeMediaKeysEverywhere !== false"
              :disabled="kbMediaBusy"
              @change="toggleKbMediaSetting('routeMediaKeysEverywhere', $event.target.checked)"
            />
          </label>
          <div class="setting-row" style="padding:5px 0;">
            <div>
              <div class="setting-label">1-Click Test &amp; Sync Utilities</div>
              <div class="setting-hint">Verify all 4 media functions + align Rear/Front jack volumes</div>
            </div>
            <div class="btn-row" style="gap:4px;flex-wrap:wrap;">
              <button class="btn btn-sm btn-teal" title="Test Previous Track" @click="testKbMediaKey('MediaPrev')">Prev</button>
              <button class="btn btn-sm btn-emerald" title="Test Play / Pause" @click="testKbMediaKey('MediaPlayPause')">Play/Pause</button>
              <button class="btn btn-sm btn-teal" title="Test Stop" @click="testKbMediaKey('MediaStop')">Stop</button>
              <button class="btn btn-sm btn-teal" title="Test Next Track" @click="testKbMediaKey('MediaNext')">Next</button>
              <button class="btn btn-sm btn-rose" :class="(kbMedia.defaultMuted) ? 'tab-active' : 'tab-idle'" title="Test Volume Turn Off (Global Mute Toggle)" @click="testKbMediaKey('VolumeMute')">
                {{ kbMedia.defaultMuted ? 'Unmute All' : 'Mute All' }}
              </button>
              <button class="btn btn-sm btn-teal" :disabled="kbMediaBusy" title="Align Rear Headset &amp; Front Speaker volumes to current Main Volume" @click="alignKbVolumes">
                Align Volumes
              </button>
              <button class="btn btn-sm btn-amber" :disabled="kbMediaBusy" title="Clear recent keyboard media key &amp; wheel telemetry log" @click="clearKbMediaLog">
                Clear Key Log
              </button>
              <button class="btn btn-sm btn-cyan" @click="kbCustomizeOpen = !kbCustomizeOpen">
                <BreezeIcon name="settings" :size="12" /> {{ kbCustomizeOpen ? 'Hide Remapper' : 'Customize Wheel & Keys' }}
              </button>
              <button v-if="kbMedia.hasRazerKeyboard && !kbMedia.razerSynapseHealthy" class="btn btn-sm btn-amber" :disabled="kbMediaBusy" @click="healKbDriver">
                Heal Wheel Driver
              </button>
            </div>
          </div>
        </div>

        <!-- Expandable Per-Control Customizer (Works on ANY Keyboard & ANY PC!) -->
        <div v-if="kbCustomizeOpen" style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
            <strong style="font-size:12.3px;color:var(--text-main);">Remap Volume Wheel Target &amp; All 4 Keyboard Media Buttons (Universal USB/Bluetooth HID)</strong>
            <button class="btn btn-sm btn-teal" @click="switchTab('tab-devices')">Open Full Hardware Hub &amp; Live Input Debugger</button>
          </div>
          <div class="grid-2" style="gap:8px;">
            <label style="font-size:11.5px;color:var(--text-muted);">
              Volume Wheel Target
              <select class="select" :value="kbMedia.config?.wheelTargetMode || 'SyncedActiveOutputs'" style="width:100%;margin-top:3px;" @change="updateKbMediaPatch({ wheelTargetMode: $event.target.value })">
                <option v-for="wm in KB_WHEEL_MODES" :key="wm.id" :value="wm.id">{{ wm.label }}</option>
              </select>
            </label>
            <label v-if="kbMedia.config?.wheelTargetMode === 'SpecificDevice'" style="font-size:11.5px;color:var(--text-muted);">
              Pinned Target Audio Device
              <select class="select" :value="kbMedia.config?.wheelTargetDeviceId || ''" style="width:100%;margin-top:3px;" @change="updateKbMediaPatch({ wheelTargetDeviceId: $event.target.value })">
                <option value="">Select output device...</option>
                <option v-for="d in renderDevices" :key="d.id" :value="d.id">{{ renderLabel(d) }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Volume Turn Off / Mute Button Action
              <select class="select" :value="kbMedia.config?.muteAction || 'GlobalMuteAll'" style="width:100%;margin-top:3px;" @change="updateKbMediaPatch({ muteAction: $event.target.value })">
                <option v-for="ba in KB_BUTTON_ACTIONS" :key="ba.id" :value="ba.id">{{ ba.label }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Previous Button Action
              <select class="select" :value="kbMedia.config?.prevAction || 'AutoMediaSmart'" style="width:100%;margin-top:3px;" @change="updateKbMediaPatch({ prevAction: $event.target.value })">
                <option v-for="ba in KB_BUTTON_ACTIONS" :key="ba.id" :value="ba.id">{{ ba.label }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Play / Pause Button Action
              <select class="select" :value="kbMedia.config?.playPauseAction || 'AutoMediaSmart'" style="width:100%;margin-top:3px;" @change="updateKbMediaPatch({ playPauseAction: $event.target.value })">
                <option v-for="ba in KB_BUTTON_ACTIONS" :key="ba.id" :value="ba.id">{{ ba.label }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Stop Button Action
              <select class="select" :value="kbMedia.config?.stopAction || 'AutoMediaSmart'" style="width:100%;margin-top:3px;" @change="updateKbMediaPatch({ stopAction: $event.target.value })">
                <option v-for="ba in KB_BUTTON_ACTIONS" :key="ba.id" :value="ba.id">{{ ba.label }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Next Button Action
              <select class="select" :value="kbMedia.config?.nextAction || 'AutoMediaSmart'" style="width:100%;margin-top:3px;" @change="updateKbMediaPatch({ nextAction: $event.target.value })">
                <option v-for="ba in KB_BUTTON_ACTIONS" :key="ba.id" :value="ba.id">{{ ba.label }}</option>
              </select>
            </label>
          </div>
        </div>
      </div>

      <!-- Compact Active Windows Defaults Strip (single source of truth lives in All Devices Mixer) -->
      <div class="card accent-cyan" style="margin-bottom:14px;padding:10px 14px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;font-size:12px;">
            <strong style="color:var(--text-cyan);">Active Defaults:</strong>
            <span class="badge badge-emerald">Main Out: {{ renderLabel(renderDevices.find(d => d.id === roleMainOutId) || { name: 'None' }) }}</span>
            <span class="badge badge-purple">Voice Out: {{ renderLabel(renderDevices.find(d => d.id === roleCommsOutId) || { name: 'None' }) }}</span>
            <span class="badge badge-teal">Main Mic: {{ captureLabel(captureDevices.find(c => c.id === roleMainMicId) || { name: 'None' }) }}</span>
            <span v-if="roleCommsMicId && roleCommsMicId !== roleMainMicId" class="badge badge-indigo">Voice Mic: {{ captureLabel(captureDevices.find(c => c.id === roleCommsMicId) || { name: 'None' }) }}</span>
          </div>
          <button class="btn btn-sm btn-cyan" @click="activeSubTab = 'mixer'">
            Change Roles, Volumes &amp; Formats in Mixer &rarr;
          </button>
        </div>
      </div>

      <div class="grid-2" style="margin-bottom:14px;align-items:start;">
        <!-- OUTPUT MIRROR GROUP BUILDER -->
        <div class="card accent-emerald">
          <div class="card-title">
            <span>Output Mirror Group (1 Source -&gt; Any Outputs)</span>
            <span class="badge" :class="store.audioState?.router?.active ? 'badge-emerald' : 'badge-cyan'">
              {{ store.audioState?.router?.active ? `Streaming (${store.audioState.router.uptimeSec || 0}s)` : 'Off' }}
            </span>
          </div>
          <div class="card-sub">{{ store.audioState?.router?.summary || 'Select a source output and check any combination of speakers, headsets, or TVs to play together in sync.' }}</div>

          <div class="setting-row" style="padding:6px 0;">
            <div>
              <div class="setting-label">Loopback Source Output</div>
              <div class="setting-hint">Audio playing on this device is mirrored to all checked targets</div>
            </div>
            <select class="select" v-model="mirrorSourceId" style="max-width:260px;">
              <option v-for="d in visibleRenderDevices" :key="d.id" :value="d.id">{{ renderLabel(d) }}</option>
            </select>
          </div>

          <div style="margin:10px 0;display:flex;flex-direction:column;gap:8px;">
            <div v-if="!mirrorCandidateOutputs.length" class="explain-box" style="margin:0;">
              No second output device is active right now. Connect headphones, speakers, USB DAC, or wake a TV — or toggle <strong>Show Virtual Devices</strong> above.
            </div>
            <div
              v-for="d in mirrorCandidateOutputs"
              :key="d.id"
              :style="{
                background: 'var(--surface-row)',
                border: getMirrorCfg(d.id).selected ? '1px solid var(--emerald)' : '1px solid var(--border-subtle)',
                borderRadius: '8px',
                padding: '9px 10px'
              }"
            >
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
                <label style="display:flex;align-items:center;gap:8px;cursor:pointer;flex:1;min-width:170px;">
                  <input type="checkbox" :checked="getMirrorCfg(d.id).selected" @change="toggleMirrorSelection(d.id)" />
                  <span style="font-size:12.5px;font-weight:700;color:var(--text-main);">{{ renderLabel(d) }}</span>
                  <span v-if="d.isVirtualCable" class="badge badge-purple">Virtual Cable</span>
                </label>
                <div class="btn-row" style="gap:5px;">
                  <span v-if="activeTargetMap[d.id]" class="badge badge-emerald">
                    {{ activeTargetMap[d.id].syncMode }} • {{ activeTargetMap[d.id].bufferedMs }}ms · {{ activeTargetMap[d.id].signalPath }}
                  </span>
                  <span style="font-size:11px;color:var(--text-muted);">{{ d.channels }}ch {{ d.sampleRate }}Hz</span>
                  <button class="btn btn-sm btn-rose" :class="(getMirrorCfg(d.id).muted) ? 'tab-active' : 'tab-idle'" @click="getMirrorCfg(d.id).muted = !getMirrorCfg(d.id).muted; liveTweakTarget(d.id)">
                    {{ getMirrorCfg(d.id).muted ? 'Muted' : 'Mute' }}
                  </button>
                </div>
              </div>

              <div v-if="getMirrorCfg(d.id).selected" style="display:grid;grid-template-columns:1fr 1fr;gap:10px;margin-top:8px;">
                <div>
                  <div class="slider-head" style="font-size:11px;"><span>Mirror Gain</span><span>{{ getMirrorCfg(d.id).gainPct }}%</span></div>
                  <input type="range" min="0" max="200" step="5" style="width:100%;" v-model.number="getMirrorCfg(d.id).gainPct" @input="liveTweakTarget(d.id)" />
                </div>
                <div>
                  <div class="slider-head" style="font-size:11px;"><span>Lip-Sync Delay</span><span>{{ getMirrorCfg(d.id).delayMs }} ms</span></div>
                  <input type="range" min="0" max="250" step="5" style="width:100%;" v-model.number="getMirrorCfg(d.id).delayMs" @input="liveTweakTarget(d.id)" />
                </div>
              </div>

              <div v-if="getMirrorCfg(d.id).selected" class="setting-hint">
                <label><input type="checkbox" v-model="getMirrorCfg(d.id).downmixHeadroom" /> Reserve headroom when folding channels</label>
                <label> · LFE without a subwoofer channel <input type="range" min="0" max="100" step="5" v-model.number="getMirrorCfg(d.id).lfePct" /> {{getMirrorCfg(d.id).lfePct}}%</label>
                <p>Apply the output group to rebuild the mix. Gain above 100% or disabling headroom can clip loud passages.</p>
              </div>
              <div v-if="activeTargetMap[d.id]" class="bar-track" style="height:4px;margin-top:6px;">
                <div class="bar-fill emerald" :style="{ width: Math.min(100, activeTargetMap[d.id].peakPct || 0) + '%' }"></div>
              </div>
            </div>
          </div>

          <div class="setting-row" style="padding:6px 0;">
            <div>
              <div class="setting-label">Sync Mirrored Output Volumes With Source</div>
              <div class="setting-hint">Changing main volume scales mirrored speakers/headsets proportionally in real time</div>
            </div>
            <label class="switch"><input type="checkbox" v-model="mirrorSyncVolume" @change="toggleVolumeSync" /><span class="slider-tog"></span></label>
          </div>

          <div class="setting-row" style="padding:6px 0;">
            <div>
              <div class="setting-label">Auto-Pause Mirroring When Nucleus Co-Op Launches</div>
              <div class="setting-hint">Prevents shared audio bleed during split-screen co-op (volume wheel sync follows your Keyboard Volume Wheel toggle above)</div>
            </div>
            <label class="switch"><input type="checkbox" v-model="mirrorPauseOnNucleus" /><span class="slider-tog"></span></label>
          </div>

          <div class="btn-row" style="margin-top:8px;">
            <button class="btn btn-emerald" :disabled="routerBusy" @click="applyOutputGroup">
              <BreezeIcon name="play" :size="14" />
              {{ routerBusy ? 'Applying...' : (selectedMirrorCount ? `Start / Update Group (${selectedMirrorCount} Target)` : 'Apply Solo (No Mirrors)') }}
            </button>
            <button class="btn btn-rose" :disabled="routerBusy || !store.audioState?.router?.active" @click="stopOutputGroup">
              Stop Mirroring
            </button>
          </div>

          <div v-if="store.audioState?.router?.errors?.length" class="explain-box" style="border-color:var(--rose);margin-top:10px;">
            <strong class="con">Target Notes:</strong> {{ store.audioState.router.errors.join(' | ') }}
          </div>
        </div>

        <!-- INPUT & MIC MIX-AND-MATCH ROUTER -->
        <div class="card accent-teal">
          <div class="card-title">
            <span>Input &amp; Mic Mix Router (Any Inputs -&gt; Any Outputs)</span>
            <span class="badge" :class="store.audioState?.router?.inputRoutesActive ? 'badge-emerald' : 'badge-teal'">
              {{ store.audioState?.router?.inputRoutesActive ? `${store.audioState.router.inputRoutes.length} Active` : 'Off' }}
            </span>
          </div>
          <div class="card-sub">
            Route one or more microphones/line-ins simultaneously to headphones, speakers, or a virtual cable with live gain and mute.
          </div>

          <div class="explain-box" :style="{ marginTop: 0, marginBottom: '10px', borderColor: store.audioState?.virtualCableDetected ? 'var(--emerald)' : 'var(--amber)' }">
            <template v-if="store.audioState?.virtualCableDetected">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
                <span><strong class="pro">Virtual Cable Detected:</strong> Select a virtual cable input/output below to mix multiple mics into a single stream for Discord, Zoom, or OBS.</span>
                <button v-if="voicemeeterDetected" class="btn btn-sm btn-purple" :disabled="vmEngineBusy" @click="restartVoicemeeterEngine">
                  <BreezeIcon name="refresh" :size="11" /> {{ vmEngineBusy ? 'Restarting…' : 'Restart Voicemeeter Audio Engine (Fix Crackle)' }}
                </button>
              </div>
            </template>
            <template v-else>
              <strong style="color:var(--text-amber);">Windows OS Note:</strong> Live mic monitoring to headphones/speakers works natively here with zero extra apps. Because Windows has no built-in virtual microphone driver, combining multiple mics into one mic for Discord/OBS needs a free virtual cable (install <strong>VB-Audio Voicemeeter</strong> in Companion Setup).
              <button class="btn btn-sm btn-emerald" style="margin-left:8px;padding:2px 8px;" @click="switchTab('tab-system')">Install Voicemeeter</button>
            </template>
          </div>

          <div style="display:grid;grid-template-columns:1fr 1fr auto;gap:6px;align-items:end;margin-bottom:10px;">
            <div>
              <div style="font-size:10.5px;color:var(--text-muted);margin-bottom:3px;">Input / Mic Source</div>
              <select class="select" v-model="newRouteInputId" style="font-size:12px;width:100%;">
                <option value="">Pick Input / Mic...</option>
                <option v-for="c in visibleCaptureDevices" :key="c.id" :value="c.id">{{ captureLabel(c) }}</option>
              </select>
            </div>
            <div>
              <div style="font-size:10.5px;color:var(--text-muted);margin-bottom:3px;">Destination Output</div>
              <select class="select" v-model="newRouteOutputId" style="font-size:12px;width:100%;">
                <option value="">Pick Destination Output...</option>
                <option v-for="d in visibleRenderDevices" :key="d.id" :value="d.id">{{ renderLabel(d) }}</option>
              </select>
            </div>
            <button class="btn btn-sm btn-teal" style="height:31px;" @click="addInputRouteDraft">+ Add Route</button>
          </div>

          <div v-if="!draftInputRoutes.length" style="font-size:12px;color:var(--text-muted);padding:8px 0;">
            No input routes queued yet. Pick a mic + output above and click <strong>+ Add Route</strong> (warning: avoid routing a mic to open speakers near it to prevent feedback!).
          </div>

          <div v-else style="display:flex;flex-direction:column;gap:8px;margin-bottom:10px;">
            <div v-for="(r, idx) in draftInputRoutes" :key="r.id" style="background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:8px;padding:8px 10px;">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
                <div style="font-size:12px;font-weight:700;color:var(--text-main);">
                  {{ r.inputNameHint || deviceLabelById(r.inputDeviceId) }}
                  <span style="color:var(--text-cyan);margin:0 4px;">-&gt;</span>
                  {{ r.outputNameHint || deviceLabelById(r.outputDeviceId) }}
                </div>
                <div class="btn-row" style="gap:4px;">
                  <span class="badge" :class="activeInputRouteMap[r.id] ? 'badge-emerald' : 'badge-gold'">
                    {{ activeInputRouteMap[r.id] ? activeInputRouteMap[r.id].status : 'Draft' }}
                  </span>
                  <button class="btn btn-sm btn-rose" :class="(r.muted) ? 'tab-active' : 'tab-idle'" @click="r.muted = !r.muted; liveTweakInputRoute(r)">
                    {{ r.muted ? 'Muted' : 'Mute' }}
                  </button>
                  <button class="btn btn-sm btn-rose" style="padding:2px 7px;" @click="removeInputRoute(idx)" title="Remove Input Route">
                    <BreezeIcon name="trash" :size="12" />
                  </button>
                </div>
              </div>
              <div style="margin-top:6px;">
                <div class="slider-head" style="font-size:11px;"><span>Route Gain</span><span>{{ r.gainPct }}%</span></div>
                <input type="range" min="0" max="200" step="5" style="width:100%;" v-model.number="r.gainPct" @input="liveTweakInputRoute(r)" />
              </div>
              <div v-if="activeInputRouteMap[r.id]" class="bar-track" style="height:4px;margin-top:5px;">
                <div class="bar-fill cyan" :style="{ width: Math.min(100, activeInputRouteMap[r.id].peakPct || 0) + '%' }"></div>
              </div>
            </div>
          </div>

          <div class="btn-row">
            <button class="btn btn-teal" :disabled="inputBusy" @click="applyInputRoutes">
              <BreezeIcon name="play" :size="14" /> {{ inputBusy ? 'Starting...' : 'Start / Update Input Mix' }}
            </button>
            <button class="btn btn-rose" :disabled="inputBusy || !store.audioState?.router?.inputRoutesActive" @click="stopAllInputRoutes">
              Stop Input Mix
            </button>
          </div>
          <div v-if="store.audioState?.router?.inputErrors?.length" class="explain-box" style="border-color:var(--rose);margin-top:10px;">
            <strong class="con">Input Route Notes:</strong> {{ store.audioState.router.inputErrors.join(' | ') }}
          </div>
        </div>
      </div>

      <!-- Quick Presets + Saved Unified Scenes -->
      <div class="card accent-gold">
        <div class="card-title">
          <span>Quick Matrix Presets &amp; Saved Mix-and-Match Scenes</span>
        </div>
        <div class="grid-4" style="margin-bottom:12px;">
          <button class="btn btn-cyan" :disabled="routerBusy" @click="setMatrix('SoloHeadphone1')">Solo Primary (Ctrl+Alt+1)</button>
          <button class="btn btn-emerald" :disabled="routerBusy" @click="setMatrix('DualHeadphonesSame')">2 Outputs Same (Ctrl+Alt+2)</button>
          <button class="btn btn-gold" :disabled="routerBusy" @click="setMatrix('SoloSpeakers')">Speakers Only (Ctrl+Alt+3)</button>
          <button class="btn btn-emerald" :disabled="routerBusy" @click="setMatrix('AllTogether')">All Physical Together (Ctrl+Alt+4)</button>
          <button class="btn btn-pink" :disabled="routerBusy" @click="setMatrix('DualHeadphonesSplit')">2 Outputs Split (Nucleus)</button>
          <button class="btn btn-gold" :disabled="routerBusy" @click="setMatrix('SpeakersPlusHeadphones')">Speakers + Headset</button>
          <button class="btn btn-purple" :disabled="routerBusy" @click="setMatrix('TvPlusSpeakers')">TV + Speakers</button>
          <button class="btn btn-purple" :disabled="routerBusy" @click="setMatrix('NucleusDeskAndTv')">Nucleus: P1 Desk / P2 TV</button>
        </div>

        <div style="border-top:1px solid var(--border-subtle);padding-top:10px;">
          <div style="font-size:12px;font-weight:700;color:var(--text-cyan);margin-bottom:6px;">
            Saved Custom Scenes ({{ savedScenes.length }} — Saves All 4 Roles + Output Group Gains/Delays + Input Routes)
          </div>
          <div v-if="savedScenes.length" class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;">
            <div v-for="sc in savedScenes" :key="sc.id" style="display:inline-flex;align-items:center;gap:3px;">
              <button class="btn btn-sm btn-cyan" @click="applyAudioScene(sc.id)">
                {{ sc.name }}
                <span v-if="(sc.outputTargets?.length || sc.mirrorDeviceIds?.length || 0) > 0" style="opacity:0.8;margin-left:4px;">
                  (+{{ sc.outputTargets?.length || sc.mirrorDeviceIds?.length }})
                </span>
              </button>
              <button class="btn btn-sm btn-rose" style="padding:2px 6px;" title="Delete scene" @click="deleteAudioScene(sc.id)">
                <BreezeIcon name="x" :size="11" />
              </button>
            </div>
          </div>
          <div class="btn-row">
            <input type="text" class="input" v-model="newSceneName" placeholder="Name this complete output + input mix scene (e.g., Movie Night TV + Speakers)..." style="flex:1;padding:6px 10px;font-size:12.5px;" />
            <button class="btn btn-emerald" @click="saveCurrentAsScene">
              <BreezeIcon name="save" :size="14" /> Save Current Mix Scene
            </button>
          </div>
        </div>
      </div>
    </template>

    <!-- ================================================================ -->
    <!-- SUB-TAB 2: ALL DEVICES LIVE MIXER (OUTPUTS + INPUTS)             -->
    <!-- ================================================================ -->
    <template v-else-if="activeSubTab === 'mixer'">
      <div v-if="lastTestResult" class="explain-box" style="margin-top:0;margin-bottom:12px;border-color:var(--emerald);">
        <strong class="pro">Last Speaker Test:</strong> {{ lastTestResult }}
      </div>

      <div class="card" style="margin-bottom:14px;">
        <div class="card-title">
          <span>All Active Output Devices ({{ visibleRenderDevices.length }})</span>
          <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-rose" @click="api('/api/audio/bulk', { action: 'mute_all_outputs' }).then(r => { notify(r?.message, !r?.ok); loadAudio(true); })">Mute All</button>
            <button class="btn btn-sm btn-emerald" @click="api('/api/audio/bulk', { action: 'unmute_all_outputs' }).then(r => { notify(r?.message, !r?.ok); loadAudio(true); })">Unmute All</button>
            <button class="btn btn-sm btn-cyan" @click="api('/api/audio/bulk', { action: 'reset_all_volumes', volumePct: 100 }).then(r => { notify(r?.message, !r?.ok); loadAudio(true); })">All 100%</button>
            <button class="btn btn-sm btn-teal" @click="api('/api/audio/bulk', { action: 'sync_best_format' }).then(r => { notify(r?.message, !r?.ok); loadAudio(true); })">Sync 24b Format</button>
            <button class="btn btn-sm btn-amber" @click="api('/api/audio/bulk', { action: 'reset_all_dsp' }).then(r => { notify(r?.message, !r?.ok); loadAudio(true); })">Reset DSP</button>
          </div>
        </div>
        <div v-for="d in visibleRenderDevices" :key="d.id" class="setting-row" style="flex-wrap:wrap;gap:10px;">
          <div style="flex:1;min-width:220px;">
            <div class="setting-label">
              {{ renderLabel(d) }}
              <span v-if="d.isDefault" class="badge badge-emerald">Main</span>
              <span v-if="d.isDefaultComms" class="badge badge-purple">Voice</span>
              <span v-if="d.isVirtualCable" class="badge badge-cyan">Virtual Cable</span>
              <span v-if="d.isVirtual && !d.isVirtualCable" class="badge badge-gold">Virtual</span>
              <span v-if="d.peakPct > 0.4" class="badge badge-cyan">Peak {{ d.peakPct }}%</span>
            </div>
            <div class="setting-hint">{{ d.name }} • {{ d.channels }}ch {{ d.sampleRate }} Hz</div>
            <div class="bar-track" style="height:4px;margin-top:4px;">
              <div class="bar-fill emerald" :style="{ width: Math.min(100, d.peakPct || 0) + '%' }"></div>
            </div>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
            <button class="btn btn-sm btn-emerald" :class="(d.isDefault) ? 'tab-active' : 'tab-idle'" @click="applyRole(d.id, 'multimedia', 'Main Output')">Main</button>
            <button class="btn btn-sm btn-purple" :class="(d.isDefaultComms) ? 'tab-active' : 'tab-idle'" @click="applyRole(d.id, 'communications', 'Voice Output')">Voice</button>
            <button class="btn btn-sm btn-teal" :disabled="formatBusyId === d.id" title="Set 2.0 Stereo 24-bit 48kHz on this exact device" @click="setDeviceFormat(d.id, 2, 24)">2.0 24b</button>
            <button class="btn btn-sm btn-teal" :disabled="formatBusyId === d.id" title="Try 7.1 Surround 24-bit 48kHz on this exact device" @click="setDeviceFormat(d.id, 8, 24)">7.1 24b</button>
            <button class="btn btn-sm btn-teal" :disabled="formatBusyId === d.id" title="Set 16-bit 48kHz compat on this exact device" @click="setDeviceFormat(d.id, d.channels, 16)">16b</button>
            <button class="btn btn-sm btn-cyan" :disabled="!!testingDeviceId" @click="testSpeakerDevice(d.id, renderLabel(d))">
              {{ testingDeviceId === d.id ? 'Chime...' : 'Test' }}
            </button>
            <input type="range" min="0" max="100" :value="d.volumePct" style="width:76px;" @change="setDevVol(d.id, Number($event.target.value), null)" />
            <span style="width:34px;font-size:11.5px;">{{ d.volumePct }}%</span>
            <button v-if="d.isVirtual && !d.isDefault" class="btn btn-sm btn-amber" title="Park this individual virtual endpoint" @click="api(`/api/audio/park-virtual?deviceId=${encodeURIComponent(d.id)}`, {}).then(r => { notify(r?.message, !r?.ok); loadAudio(true); })">Park</button>
            <button class="btn btn-sm btn-rose" :class="(d.muted) ? 'tab-active' : 'tab-idle'" @click="setDevVol(d.id, null, !d.muted)">{{ d.muted ? 'Muted' : 'Mute' }}</button>
          </div>
        </div>
      </div>

      <div class="card accent-teal">
        <div class="card-title">
          <span>All Active Input / Microphone Devices ({{ visibleCaptureDevices.length }})</span>
          <div class="btn-row" style="gap:5px;">
            <button class="btn btn-sm btn-rose" @click="api('/api/audio/bulk', { action: 'mute_all_mics' }).then(r => { notify(r?.message, !r?.ok); loadAudio(true); })">Mute All Mics</button>
            <button class="btn btn-sm btn-emerald" @click="api('/api/audio/bulk', { action: 'unmute_all_mics' }).then(r => { notify(r?.message, !r?.ok); loadAudio(true); })">Unmute All Mics</button>
          </div>
        </div>
        <div v-if="!visibleCaptureDevices.length" style="font-size:12px;color:var(--text-muted);">No active capture devices detected.</div>
        <div v-for="c in visibleCaptureDevices" :key="c.id" class="setting-row" style="flex-wrap:wrap;gap:10px;">
          <div style="flex:1;min-width:220px;">
            <div class="setting-label">
              {{ captureLabel(c) }}
              <span v-if="c.isDefault" class="badge badge-emerald">Main Mic</span>
              <span v-if="c.isDefaultComms" class="badge badge-purple">Voice Mic</span>
              <span v-if="c.isVirtualCable" class="badge badge-cyan">Virtual Cable</span>
              <span v-if="c.peakPct > 0.4" class="badge badge-cyan">Peak {{ c.peakPct }}%</span>
            </div>
            <div class="setting-hint">{{ c.name }}</div>
            <div class="bar-track" style="height:4px;margin-top:4px;">
              <div class="bar-fill cyan" :style="{ width: Math.min(100, c.peakPct || 0) + '%' }"></div>
            </div>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
            <button class="btn btn-sm btn-emerald" :class="(c.isDefault) ? 'tab-active' : 'tab-idle'" @click="applyRole(c.id, 'multimedia', 'Main Mic')">Main</button>
            <button class="btn btn-sm btn-purple" :class="(c.isDefaultComms) ? 'tab-active' : 'tab-idle'" @click="applyRole(c.id, 'communications', 'Voice Mic')">Voice</button>
            <button class="btn btn-sm btn-cyan" title="Pipe this mic directly to your Main Output for live monitoring" @click="quickMonitorMicToMain(c)">
              Monitor
            </button>
            <input type="range" min="0" max="100" :value="c.volumePct" style="width:76px;" @change="setDevVol(c.id, Number($event.target.value), null, true)" />
            <span style="width:34px;font-size:11.5px;">{{ c.volumePct }}%</span>
            <button class="btn btn-sm btn-rose" :class="(c.muted) ? 'tab-active' : 'tab-idle'" @click="setDevVol(c.id, null, !c.muted, true)">{{ c.muted ? 'Muted' : 'Mute' }}</button>
          </div>
        </div>
      </div>
    </template>

    <!-- ================================================================ -->
    <!-- SUB-TAB 3: PER-APP ROUTING, AUTO-RULES & NUCLEUS SPLIT           -->
    <!-- ================================================================ -->
    <template v-else-if="activeSubTab === 'apps'">
      <div class="card accent-teal" style="margin-bottom:14px;">
        <div class="card-title">
          <span>Per-App Sound &amp; Voice Router</span>
          <div class="btn-row">
            <span class="badge" :class="policyApiAvailable ? 'badge-emerald' : 'badge-rose'">
              {{ policyApiAvailable ? 'Windows AudioPolicyConfig Ready' : 'Per-App API Unavailable' }}
            </span>
            <button class="btn btn-sm btn-teal" @click="loadAppSessions">Refresh Apps</button>
            <button class="btn btn-sm btn-amber" @click="api('/api/audio/bulk', { action: 'mute_all_apps' }).then(r => { notify(r?.message, !r?.ok); loadAppSessions(); })">Mute All Apps</button>
            <button class="btn btn-sm btn-emerald" @click="api('/api/audio/bulk', { action: 'unmute_all_apps' }).then(r => { notify(r?.message, !r?.ok); loadAppSessions(); })">Unmute All</button>
            <button class="btn btn-sm btn-cyan" @click="api('/api/audio/bulk', { action: 'reset_all_app_volumes' }).then(r => { notify(r?.message, !r?.ok); loadAppSessions(); })">All 100%</button>
            <button class="btn btn-sm btn-rose" @click="resetAllAppRoutes">Reset All Routes</button>
          </div>
        </div>
        <div class="card-sub">Route Discord, browser, music player, or any running game independently to any Output and Mic — live without restarting the app.</div>

        <div v-if="!appSessions.length" style="font-size:12px;color:var(--text-muted);padding:10px 0;">
          No active app audio streams right now — open a game, Discord, browser, or music player and click <strong>Refresh Apps</strong>.
        </div>
        <div v-else style="display:flex;flex-direction:column;gap:8px;">
          <div v-for="a in appSessions" :key="a.pid" style="background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:8px;padding:9px 11px;">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:5px;flex-wrap:wrap;">
              <div style="min-width:0;flex:1;">
                <strong style="font-size:12.5px;color:var(--text-main);">{{ a.name }}</strong>
                <span v-if="a.windowTitle" style="font-size:11px;color:var(--text-muted);margin-left:6px;">{{ a.windowTitle.slice(0, 44) }}</span>
              </div>
              <div class="btn-row" style="gap:5px;">
                <input type="range" min="0" max="100" :value="a.volumePct" style="width:76px;" @change="setAppVol(a.pid, Number($event.target.value), null)" />
                <span style="font-size:11px;width:30px;">{{ a.volumePct }}%</span>
                <button class="btn btn-sm btn-rose" :class="(a.muted) ? 'tab-active' : 'tab-idle'" @click="setAppVol(a.pid, null, !a.muted)">{{ a.muted ? 'Muted' : 'Mute' }}</button>
                <button class="btn btn-sm btn-emerald" @click="saveAutoRuleFromApp(a)">Save Auto-Rule</button>
              </div>
            </div>
            <div class="bar-track" style="height:3px;margin-bottom:6px;">
              <div class="bar-fill cyan" :style="{ width: Math.min(100, a.peakPct || 0) + '%' }"></div>
            </div>
            <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;">
              <select class="select" style="padding:4px 8px;font-size:11.5px;" :value="a.persistedRenderId || a.currentRenderId" @change="routeApp(a.pid, $event.target.value, 'render')">
                <option value="default">Output: System Default</option>
                <option v-for="d in renderDevices" :key="d.id" :value="d.id">{{ renderLabel(d) }}</option>
              </select>
              <select class="select" style="padding:4px 8px;font-size:11.5px;" :value="a.persistedCaptureId || 'default'" @change="routeApp(a.pid, $event.target.value, 'capture')">
                <option value="default">Mic: System Default</option>
                <option v-for="c in captureDevices" :key="c.id" :value="c.id">{{ captureLabel(c) }}</option>
              </select>
            </div>
          </div>
        </div>

        <div style="border-top:1px solid var(--border-subtle);margin-top:12px;padding-top:10px;">
          <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;">
            <span style="font-size:12px;font-weight:700;color:var(--text-emerald);">Persistent Auto-Route Rules ({{ savedRules.length }})</span>
            <button v-if="savedRules.length" class="btn btn-sm btn-emerald" @click="applyRulesNow">Apply Rules Now</button>
          </div>
          <div v-if="!savedRules.length" style="font-size:11.5px;color:var(--text-muted);">
            Click <strong>Save Auto-Rule</strong> on any running app above to remember its Output &amp; Mic automatically whenever it launches.
          </div>
          <div v-else style="display:flex;flex-wrap:wrap;gap:6px;">
            <span v-for="r in savedRules" :key="r.exeName" class="badge badge-emerald" style="display:inline-flex;align-items:center;gap:5px;padding:4px 8px;">
              <strong>{{ r.exeName }}</strong> -&gt; {{ deviceLabelById(r.renderDeviceId) }}
              <span v-if="r.captureDeviceId"> / {{ deviceLabelById(r.captureDeviceId) }}</span>
              <button style="background:none;border:none;color:var(--text-rose);cursor:pointer;font-weight:700;" @click="deleteAutoRule(r.exeName)" title="Remove Item">x</button>
            </span>
          </div>
        </div>
      </div>

      <div class="card accent-pink">
        <div class="card-title"><span>Nucleus Co-Op 2-Player Split Audio</span></div>
        <div class="card-sub">Assign Player 1 and Player 2 to separate outputs for local split-screen co-op.</div>
        <div style="display:grid;grid-template-columns:1fr 1fr auto;gap:8px;align-items:center;">
          <select class="select" v-model="nucP1Id">
            <option value="">Player 1 Output...</option>
            <option v-for="d in renderDevices.filter(x => !x.isVirtual)" :key="d.id" :value="d.id">P1: {{ renderLabel(d) }}</option>
          </select>
          <select class="select" v-model="nucP2Id">
            <option value="">Player 2 Output...</option>
            <option v-for="d in renderDevices.filter(x => !x.isVirtual)" :key="d.id" :value="d.id">P2: {{ renderLabel(d) }}</option>
          </select>
          <button class="btn btn-emerald" @click="saveNucleusAudio">Save Split</button>
        </div>
      </div>
    </template>

    <!-- ================================================================ -->
    <!-- SUB-TAB 4: EQ, HESUVI 3D SURROUND, MIC DSP & VOICE DUCKING       -->
    <!-- ================================================================ -->
    <template v-else-if="activeSubTab === 'dsp'">
      <div v-if="!store.audioState?.hasEqApo" class="explain-box" style="margin-top:0;margin-bottom:12px;border-color:var(--rose);display:flex;justify-content:space-between;align-items:center;gap:10px;">
        <span><strong class="con">Equalizer APO is not installed.</strong> EQ presets, HeSuVi 3D surround, and RNNoise mic DSP require Equalizer APO.</span>
        <button class="btn btn-sm btn-cyan" @click="switchTab('tab-system')">Open Companion Setup</button>
      </div>

      <!-- WAVE 4: OFFLINE AUTOEQ HARMAN 2018 PARAMETRIC EQ LIBRARY (216 HEADSETS) -->
      <div class="card accent-indigo" style="margin-bottom:14px;">
        <div class="card-title">
          <span><BreezeIcon name="headphones" :size="15" style="display:inline;vertical-align:-2px;margin-right:6px;" />AutoEq Harman 2018 Parametric EQ Library ({{ autoEqCatalog?.totalCatalogCount || 216 }} Headsets Offline)</span>
          <div class="btn-row">
            <span v-if="autoEqCatalog?.activeProfileId" class="badge badge-emerald">Active: {{ autoEqCatalog.activeProfileId }}</span>
            <span v-if="autoEqCatalog?.detectedProfileIds?.length" class="badge badge-cyan">★ Detected Headset Match</span>
          </div>
        </div>
        <div style="font-size:11.8px;color:var(--text-muted);margin-bottom:10px;">
          Measured Harman 2018 5-band parametric calibration for <strong>beyerdynamic MMX 330 PRO</strong>, <strong>DT 990 PRO</strong>, <strong>Razer BlackShark V2</strong>, <strong>HyperX Cloud Alpha / II / III</strong>, <strong>Arctis Nova Pro</strong>, <strong>G PRO X</strong>, <strong>HD 560S / 650</strong>, <strong>Audeze Maxwell</strong> &amp; 200+ more — with automatic anti-clipping preamp &amp; 1-click backup rollback.
        </div>
        <div style="display:grid;grid-template-columns:minmax(180px, 1fr) auto minmax(240px, 2fr);gap:8px;margin-bottom:10px;align-items:center;">
          <input
            v-model="autoEqSearch"
            type="text"
            class="input"
            placeholder="Filter headsets (e.g. MMX 330, BlackShark, Cloud Alpha, HD 650)..."
          />
          <button
            class="btn btn-sm btn-amber"
            :class="autoEqFilterCount > 0 ? 'tab-active' : 'tab-idle'"
            :disabled="autoEqFilterCount === 0"
            title="Clear AutoEq headset search &amp; personal bass/treble offsets"
            @click="clearAutoEqFilters"
          >
            <BreezeIcon name="x" :size="11" /> Clear All Filters{{ autoEqFilterCount > 0 ? ` (${autoEqFilterCount})` : '' }}
          </button>
          <select v-model="selectedAutoEqId" class="select">
            <option v-for="hp in filteredAutoEqProfiles" :key="hp.id" :value="hp.id">
              {{ hp.detectedOnThisPc ? '★ ' : '' }}{{ hp.brand }} — {{ hp.model }} ({{ hp.formFactor }} • Preamp {{ hp.preamp }} dB)
            </option>
          </select>
        </div>
        <div class="grid-2" style="margin-bottom:10px;grid-template-columns:1fr 1fr;">
          <div class="slider-group">
            <div class="slider-head"><span>Personal Sub-Bass Preference</span><span>{{ autoEqBassDelta >= 0 ? `+${autoEqBassDelta}` : autoEqBassDelta }} dB</span></div>
            <input v-model.number="autoEqBassDelta" type="range" min="-6" max="6" step="0.5" style="width:100%;" />
          </div>
          <div class="slider-group">
            <div class="slider-head"><span>Personal Air / Treble Preference</span><span>{{ autoEqTrebleDelta >= 0 ? `+${autoEqTrebleDelta}` : autoEqTrebleDelta }} dB</span></div>
            <input v-model.number="autoEqTrebleDelta" type="range" min="-6" max="6" step="0.5" style="width:100%;" />
          </div>
        </div>
        <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;">
          <label style="display:inline-flex;align-items:center;gap:6px;font-size:12px;cursor:pointer;">
            <input v-model="autoEqKeepHesuvi" type="checkbox" />
            <span>Keep HeSuVi 7.1 Binaural Surround chain attached when installed</span>
          </label>
          <div class="btn-row">
            <button class="btn btn-emerald" :disabled="autoEqBusy || !selectedAutoEqId" @click="applyAutoEqSelected">
              {{ autoEqBusy ? 'Applying...' : 'Apply Harman Parametric EQ' }}
            </button>
            <button v-if="autoEqCatalog?.hasRollbackBackup" class="btn btn-amber" :disabled="autoEqBusy" @click="rollbackAutoEqCurve">
              Rollback Previous EQ
            </button>
          </div>
        </div>
      </div>

      <div class="grid-2" style="margin-bottom:14px;">
        <div class="card">
          <div class="card-title">
            <span>Output Parametric EQ</span>
            <span class="badge badge-cyan">{{ store.audioState?.eq?.activeProfile || 'neutral' }}</span>
          </div>
          <div class="setting-row" style="padding:4px 0 10px 0;">
            <div class="setting-label" style="font-size:12px;">Target Output (Device-Scoped in config.txt)</div>
            <select class="select" v-model="dspTargetRenderName" style="max-width:250px;font-size:11.5px;">
              <option v-for="d in renderDevices" :key="d.id" :value="d.name">{{ renderLabel(d) }}</option>
            </select>
          </div>
          <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;">
            <span style="font-size:11.3px;font-weight:700;color:var(--text-cyan);margin-right:2px;">1-Click Scene EQ:</span>
            <button class="btn btn-sm btn-emerald" :disabled="sceneEqBusy" @click="applySceneEqPreset('competitive_footsteps')">
              <BreezeIcon name="crosshair" :size="11" /> Footsteps
            </button>
            <button class="btn btn-sm btn-gold" :disabled="sceneEqBusy" @click="applySceneEqPreset('cinema_harman')">
              <BreezeIcon name="film" :size="11" /> Cinema Harman
            </button>
            <button class="btn btn-sm btn-cyan" :disabled="sceneEqBusy" @click="applySceneEqPreset('hires_flat')">
              <BreezeIcon name="music" :size="11" /> Hi-Res Flat
            </button>
            <button class="btn btn-sm btn-purple" :disabled="sceneEqBusy" @click="applySceneEqPreset('night_dynamic')">
              <BreezeIcon name="moon" :size="11" /> Late-Night
            </button>
          </div>
          <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-emerald" @click="applyEq('auto')">Auto-Genre</button>
            <button class="btn btn-sm btn-teal" @click="applyEq('neutral')">Neutral</button>
            <button class="btn btn-sm btn-gold" @click="applyEq('cinematic')">Cinematic Bass</button>
            <button class="btn btn-sm btn-teal" @click="applyEq('natural')">FPS Footsteps</button>
            <button class="btn btn-sm btn-teal" @click="applyEq('racing')">Sim-Racing</button>
          </div>
          <div class="slider-group">
            <div class="slider-head"><span>95 Hz Sub-Bass Shelf</span><span>{{ eqForm.bassDb }} dB</span></div>
            <input type="range" style="width:100%;" min="-6" max="12" step="0.5" v-model.number="eqForm.bassDb" />
          </div>
          <div class="slider-group">
            <div class="slider-head"><span>210 Hz Lower-Mid Cut</span><span>{{ eqForm.mudDb }} dB</span></div>
            <input type="range" style="width:100%;" min="-8" max="6" step="0.5" v-model.number="eqForm.mudDb" />
          </div>
          <div class="slider-group">
            <div class="slider-head"><span>8.2 kHz Treble Tame</span><span>{{ eqForm.trebleDb }} dB</span></div>
            <input type="range" style="width:100%;" min="-8" max="6" step="0.5" v-model.number="eqForm.trebleDb" />
          </div>
          <div class="slider-group">
            <div class="slider-head"><span>11.5 kHz Air Shelf</span><span>{{ eqForm.airDb }} dB</span></div>
            <input type="range" style="width:100%;" min="-6" max="8" step="0.5" v-model.number="eqForm.airDb" />
          </div>
          <div class="btn-row">
            <button class="btn btn-emerald" @click="applyEq('custom')">Apply Custom 4-Band EQ</button>
            <button class="btn btn-sm btn-teal" @click="openApoConfigurator">APO Device Selector</button>
          </div>
        </div>

        <div class="card">
          <div class="card-title">
            <span>HeSuVi Binaural 7.1 Surround ({{ store.audioState?.hrirCount || 0 }} HRIRs)</span>
            <span class="badge" :class="store.audioState?.hasHeSuVi ? 'badge-emerald' : 'badge-gold'">
              {{ store.audioState?.hasHeSuVi ? 'Ready' : 'Not Installed' }}
            </span>
          </div>
          <div class="explain-box" style="margin-top:0;margin-bottom:10px;">
            <strong class="pro">SurroundOnly:</strong> Convolves 5.1/7.1 games &amp; films into binaural 3D while keeping 2.0 music untouched. Use <strong>Full 3D</strong> if your analog output stays locked at 2.0 by Realtek MultiStream.
          </div>
          <div class="setting-row">
            <div class="setting-label">Surround Mode</div>
            <select class="select" v-model="hesuviForm.mode">
              <option value="SurroundOnly">SurroundOnly (5.1/7.1 -&gt; 3D; 2.0 Bit-Pure)</option>
              <option value="Full3D">Full 3D (Upmix 2.0 Stereo)</option>
              <option value="Off">Off (ITU Downmix)</option>
            </select>
          </div>
          <div class="setting-row">
            <div class="setting-label">Acoustic HRIR Room</div>
            <select class="select" v-model="hesuviForm.hrir" style="min-width:190px;">
              <option v-for="w in (store.audioState?.hesuvi?.availableHrirs?.length ? store.audioState.hesuvi.availableHrirs : ['atmos.wav','gsx-.wav'])" :key="w" :value="w">{{ w }}</option>
            </select>
          </div>
          <div class="slider-group" style="margin-top:10px;">
            <div class="slider-head"><span>.1 LFE Subwoofer Level</span><span>{{ hesuviForm.lfePct }}%</span></div>
            <input type="range" style="width:100%;" min="0" max="90" step="5" v-model.number="hesuviForm.lfePct" />
          </div>
          <button class="btn btn-emerald" @click="applyHesuvi">Apply 3D Surround Room</button>
        </div>
      </div>

      <div class="grid-2" style="margin-bottom:14px;">
        <div class="card accent-teal">
          <div class="card-title">
            <span>Studio Microphone DSP &amp; 4s Loopback Test</span>
            <span class="badge" :class="store.audioState?.hasRnnoise ? 'badge-emerald' : 'badge-gold'">
              {{ store.audioState?.hasRnnoise ? 'RNNoise Ready' : 'VST Missing' }}
            </span>
          </div>
          <div class="setting-row" style="padding:4px 0 8px 0;">
            <div class="setting-label" style="font-size:12px;">Target Mic (Device-Scoped in config.txt)</div>
            <select class="select" v-model="dspTargetCaptureName" style="max-width:240px;font-size:11.5px;">
              <option v-for="c in captureDevices" :key="c.id" :value="c.name">{{ captureLabel(c) }}</option>
            </select>
          </div>
          <div class="slider-group">
            <div class="slider-head"><span>Live Default Mic Level</span><span>{{ store.audioState?.mic?.dbfs ?? -90 }} dBFS</span></div>
            <div class="bar-track">
              <div class="bar-fill emerald" :style="{ width: Math.max(2, Math.min(100, (((store.audioState?.mic?.dbfs ?? -90) + 65) / 65) * 100)) + '%' }"></div>
            </div>
          </div>
          <div class="setting-row">
            <div>
              <div class="setting-label">RNNoise Neural AI Noise Suppression (Opt-In)</div>
              <div class="setting-hint">Leave OFF when Discord Krisp / game voice suppression is active to avoid double-gating (use +20 dB boost &amp; 48 kHz if enabled)</div>
            </div>
            <label class="switch"><input type="checkbox" v-model="micForm.rnnoiseEnabled" @change="saveMic" /><span class="slider-tog"></span></label>
          </div>
          <div class="setting-row">
            <div class="setting-label">High-Pass Rumble Cut ({{ micForm.highPassHz }} Hz)</div>
            <div class="btn-row">
              <input type="range" min="30" max="160" step="5" v-model.number="micForm.highPassHz" @change="saveMic" />
              <label class="switch"><input type="checkbox" v-model="micForm.highPassEnabled" @change="saveMic" /><span class="slider-tog"></span></label>
            </div>
          </div>
          <div class="grid-2" style="margin-top:8px;margin-bottom:10px;grid-template-columns:1fr 1fr;">
            <div class="slider-group">
              <div class="slider-head"><span>Digital Preamp</span><span>{{ micForm.preampDb }} dB</span></div>
              <input type="range" style="width:100%;" min="-12" max="12" step="0.5" v-model.number="micForm.preampDb" @change="saveMic" />
            </div>
            <div class="slider-group">
              <div class="slider-head"><span>Analog Boost</span><span>+{{ micForm.hardwareBoostDb }} dB</span></div>
              <select class="select" v-model.number="micForm.hardwareBoostDb" style="width:100%;padding:4px 8px;" @change="saveMic">
                <option :value="0">+0 dB</option>
                <option :value="10">+10 dB</option>
                <option :value="20">+20 dB</option>
                <option :value="30">+30 dB</option>
              </select>
            </div>
            <div class="slider-group">
              <div class="slider-head"><span>240 Hz Mud Cut</span><span>{{ micForm.mudCutDb }} dB</span></div>
              <input type="range" style="width:100%;" min="-8" max="4" step="0.5" v-model.number="micForm.mudCutDb" @change="saveMic" />
            </div>
            <div class="slider-group">
              <div class="slider-head"><span>4.5 kHz Vocal Presence</span><span>{{ micForm.presenceDb }} dB</span></div>
              <input type="range" style="width:100%;" min="-4" max="8" step="0.5" v-model.number="micForm.presenceDb" @change="saveMic" />
            </div>
          </div>

          <div style="border-top:1px solid var(--border-subtle);padding-top:10px;">
            <div style="font-size:11.5px;font-weight:700;color:var(--text-purple);margin-bottom:6px;">4-Second Mic Loopback Test (Pick Any Mic &amp; Output)</div>
            <div style="display:grid;grid-template-columns:1fr 1fr auto;gap:6px;align-items:center;">
              <select class="select" v-model="loopbackMicId" style="font-size:11.5px;">
                <option v-for="c in captureDevices" :key="c.id" :value="c.id">{{ captureLabel(c) }}</option>
              </select>
              <select class="select" v-model="loopbackOutId" style="font-size:11.5px;">
                <option v-for="d in renderDevices" :key="d.id" :value="d.id">{{ renderLabel(d) }}</option>
              </select>
              <button class="btn btn-sm btn-cyan" :disabled="loopbackBusy" @click="runMicTest">
                {{ loopbackBusy ? 'Recording...' : 'Record & Play' }}
              </button>
            </div>
          </div>

          <div v-if="store.audioState?.discordVoice?.installed" style="border-top:1px solid var(--border-subtle);padding-top:10px;margin-top:10px;">
            <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;margin-bottom:6px;">
              <div style="font-size:11.5px;font-weight:700;color:var(--text-indigo);">{{ store.audioState.discordVoice.clientName }} Voice &amp; APO Health</div>
              <span class="badge" :class="store.audioState.discordVoice.status === 'pass' ? 'badge-emerald' : (store.audioState.discordVoice.status === 'fail' ? 'badge-crimson' : 'badge-amber')">
                {{ store.audioState.discordVoice.status === 'pass' ? 'Healthy' : `${store.audioState.discordVoice.issues?.length || 1} Catch(es)` }}
              </span>
            </div>
            <div style="font-size:11px;color:var(--text-muted);margin-bottom:6px;">
              Subsystem: <strong style="color:var(--text-main);">{{ store.audioState.discordVoice.mediaEngine?.automaticAudioSubsystem ? `Automatic (${store.audioState.discordVoice.audioSubsystem})` : store.audioState.discordVoice.audioSubsystem }}</strong>
              <template v-if="store.audioState.discordVoice.mediaEngine?.parsed">
                • Input: <strong style="color:var(--text-main);">{{ store.audioState.discordVoice.mediaEngine.inputDeviceId }}</strong> ({{ store.audioState.discordVoice.mediaEngine.inputVolume }}%)
                • Profile: <strong style="color:var(--text-main);">{{ store.audioState.discordVoice.mediaEngine.activeInputProfile || 'Default' }}</strong>
                • Bypass APO: <strong :style="{ color: store.audioState.discordVoice.mediaEngine.bypassSystemInputProcessing ? 'var(--text-amber)' : 'var(--text-emerald)' }">{{ store.audioState.discordVoice.mediaEngine.bypassSystemInputProcessing ? 'ON' : 'OFF' }}</strong>
              </template>
            </div>
            <div v-for="iss in (store.audioState.discordVoice.issues || [])" :key="iss.id" style="font-size:11px;padding:6px 8px;border-radius:6px;margin-bottom:6px;background:var(--amber-dim);border:1px solid var(--amber-border);color:var(--text-main);">
              <strong>{{ iss.title }}:</strong> {{ iss.detail }}
            </div>
            <div class="btn-row">
              <button
                v-if="store.audioState.discordVoice.audioSubsystem !== 'standard' && !store.audioState.discordVoice.mediaEngine?.automaticAudioSubsystem"
                class="btn btn-sm btn-emerald"
                :disabled="discordFixBusy"
                @click="fixDiscordAudioSubsystem"
                title="Safely backs up Discord settings.json, sets audioSubsystem to standard, and relaunches Discord"
              >{{ discordFixBusy ? 'Fixing...' : '1-Click Set Standard Subsystem' }}</button>
              <button
                class="btn btn-sm btn-indigo"
                @click="openDiscordVoiceSettings"
                title="Jumps straight to Discord Voice & Video settings (discord://-/settings/voice)"
              >Open Discord Voice &amp; Mic Test</button>
            </div>
          </div>

          <div v-if="store.audioState?.realtekJackHealth?.hasRealtekAnalog" class="cockpit-only" style="border-top:1px solid var(--border-subtle);padding-top:10px;margin-top:10px;">
            <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;margin-bottom:6px;">
              <div style="font-size:11.5px;font-weight:700;color:var(--text-cyan);">Realtek Physical Jack Map &amp; Hijack Guard</div>
              <span class="badge" :class="store.audioState.realtekJackHealth.status === 'pass' ? 'badge-emerald' : (store.audioState.realtekJackHealth.status === 'fail' ? 'badge-crimson' : 'badge-amber')">
                {{ store.audioState.realtekJackHealth.status === 'pass' ? 'Jacks Healthy' : (store.audioState.realtekJackHealth.status === 'fail' ? 'Pink Mic Hijacked!' : 'Check Mic Jack') }}
              </span>
            </div>
            <div style="font-size:11px;color:var(--text-muted);margin-bottom:6px;">
              {{ store.audioState.realtekJackHealth.summary }}
            </div>
            <div style="display:flex;flex-wrap:wrap;gap:5px;margin-bottom:6px;">
              <span
                v-for="(jk, jIdx) in (store.audioState.realtekJackHealth.jacks || []).filter(x => x.isConnected && !(x.flow === 'Render' && x.channelMapping === 0))"
                :key="jIdx"
                style="display:inline-flex;align-items:center;gap:5px;font-size:10.5px;padding:3px 7px;border-radius:999px;background:var(--bg-elevated);border:1px solid var(--border-subtle);color:var(--text-main);"
                :title="`${jk.endpointName} (${jk.flow}, ChMap 0x${(jk.channelMapping || 0).toString(16)})`"
              >
                <span :style="{ width:'8px', height:'8px', borderRadius:'50%', display:'inline-block', background: jk.colorHex || '#888', border:'1px solid rgba(255,255,255,0.35)' }"></span>
                <strong>{{ jk.geoLocation }} {{ jk.colorName }}</strong>
                <span style="color:var(--text-muted);">• {{ jk.channelRole }}</span>
                <span v-if="jk.isDefault" style="color:var(--text-emerald);font-weight:700;">★</span>
              </span>
            </div>
            <div v-for="iss in (store.audioState.realtekJackHealth.issues || [])" :key="iss.id" style="font-size:11px;padding:6px 8px;border-radius:6px;margin-bottom:6px;" :style="iss.severity === 'fail' ? 'background:var(--crimson-dim);border:1px solid var(--crimson-border);color:var(--text-main);' : 'background:var(--amber-dim);border:1px solid var(--amber-border);color:var(--text-main);'">
              <strong>{{ iss.title }}:</strong> {{ iss.detail }}
            </div>
            <div class="btn-row">
              <button
                v-if="store.audioState.realtekJackHealth.suggestedMicId"
                class="btn btn-sm btn-emerald"
                :disabled="realtekJackBusy"
                @click="switchMicToRearPink"
                title="Sets Windows Default + Communications microphone to Rear Pink and unmutes it"
              >{{ realtekJackBusy ? 'Switching...' : '1-Click Switch Default Mic to Rear Pink' }}</button>
              <button
                class="btn btn-sm btn-cyan"
                @click="openRealtekAudioConsole"
                title="Opens Realtek Audio Console to configure 2.0/5.1 Speaker mode and jack retasking"
              >Open Realtek Audio Console</button>
            </div>
          </div>
        </div>

        <div class="card accent-gold">
          <div class="card-title">
            <span>Smart Voice Ducking &amp; Controller Mute Chord</span>
            <span v-if="voiceAutoStatus.currentlyDucking" class="badge badge-cyan">Ducking Active</span>
          </div>
          <div class="setting-row">
            <div>
              <div class="setting-label">Auto Voice Ducking</div>
              <div class="setting-hint">Lowers games/films by {{ voiceAuto.duckPercent }}% while Discord/Voice peaks</div>
            </div>
            <label class="switch"><input type="checkbox" v-model="voiceAuto.duckingEnabled" @change="saveVoiceAutomation" /><span class="slider-tog"></span></label>
          </div>
          <div class="grid-2" style="margin-bottom:8px;grid-template-columns:1fr 1fr;">
            <div class="slider-group">
              <div class="slider-head"><span>Duck Reduction</span><span>-{{ voiceAuto.duckPercent }}%</span></div>
              <input type="range" style="width:100%;" min="10" max="70" step="5" v-model.number="voiceAuto.duckPercent" @change="saveVoiceAutomation" />
            </div>
            <div class="slider-group">
              <div class="slider-head"><span>Trigger Threshold</span><span>{{ voiceAuto.thresholdPct }}%</span></div>
              <input type="range" style="width:100%;" min="5" max="50" step="1" v-model.number="voiceAuto.thresholdPct" @change="saveVoiceAutomation" />
            </div>
          </div>
          <div class="setting-row">
            <div class="setting-label">Also Duck When I Talk Into Mic</div>
            <label class="switch"><input type="checkbox" v-model="voiceAuto.duckOnMicPeak" @change="saveVoiceAutomation" /><span class="slider-tog"></span></label>
          </div>
          <div class="setting-row">
            <div>
              <div class="setting-label">Controller Push-to-Mute Mic Chord</div>
              <div class="setting-hint">Toggles both Main and Voice microphones</div>
            </div>
            <label class="switch"><input type="checkbox" v-model="voiceAuto.micChordEnabled" @change="saveVoiceAutomation" /><span class="slider-tog"></span></label>
          </div>
          <div class="setting-row">
            <div class="setting-label">Chord Binding</div>
            <select class="select" v-model="voiceAuto.micChord" @change="saveVoiceAutomation">
              <option value="Back+R3">Back / View + Right Stick Click (Default)</option>
              <option value="Start+R3">Start / Menu + Right Stick Click</option>
              <option value="LB+RB+L3">LB + RB + Left Stick Click</option>
              <option v-if="voiceAuto.micChord === 'Back+L3'" value="Back+L3">Back / View + Left Stick Click (Collides w/ Mouse Mode)</option>
            </select>
          </div>
          <div v-if="voiceAutoStatus.lastChordEvent" style="font-size:11.5px;color:var(--text-purple);margin-top:6px;">
            Last event: {{ voiceAutoStatus.lastChordEvent }}
          </div>
        </div>
      </div>
    </template>
  </section>
</template>
