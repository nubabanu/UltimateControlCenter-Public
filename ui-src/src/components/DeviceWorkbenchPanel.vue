<script setup>
import { ref, computed, watch, onMounted, onUnmounted } from 'vue';
import { store, api, notify, sysToggle, switchTab } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  device: { type: Object, required: true },
  focusControlsSeq: { type: Number, default: 0 }
});
const emit = defineEmits(['refresh', 'close', 'input-updated']);

const activeTab = ref('controls'); // controls | debug | troubleshoot | profile
const loading = ref(false);
const actionBusy = ref(false);
const diag = ref(null);
const actionOutput = ref(null); // { ok, text, extra }

// Inline Live Windows OS Mouse & Keyboard Input Tuning state
const inputBusy = ref(false);
const inputHasBackup = ref(false);
const vendorApps = ref([]);
const inputCfg = ref({
  mouseSpeed: 10,
  mouseAcceleration: false,
  swapMouseButtons: false,
  doubleClickMs: 500,
  wheelScrollLines: 3,
  mouseTrails: 0,
  hidePointerTyping: true,
  keyboardDelay: 1,
  keyboardSpeed: 31,
  cursorBlinkMs: 530,
  stickyKeysHotkey: false,
  filterKeysHotkey: false,
  toggleKeysHotkey: false
});

const isKeyboardDevice = computed(() => !!(diag.value?.peripheral?.isKeyboard || props.device?.subType === 'Keyboard'));
const isMouseDevice = computed(() => !!(diag.value?.peripheral?.isMouse || props.device?.subType === 'Mouse'));

watch(() => props.focusControlsSeq, () => {
  activeTab.value = 'controls';
});

async function loadInlineInputSettings() {
  if (!isKeyboardDevice.value && !isMouseDevice.value) return;
  try {
    const r = await api('/api/devices/input');
    if (r?.ok) {
      inputCfg.value = { ...inputCfg.value, ...r.settings };
      inputHasBackup.value = !!r.hasBackup;
      vendorApps.value = r.vendorApps || [];
    }
  } catch {}
}

async function applyInlineInputSettings() {
  inputBusy.value = true;
  try {
    const r = await api('/api/devices/input/apply', inputCfg.value);
    if (r?.ok) {
      inputCfg.value = { ...inputCfg.value, ...r.settings };
      inputHasBackup.value = !!r.hasBackup;
      emit('input-updated', r);
    }
    actionOutput.value = { ok: !!r?.ok, text: r?.message || 'Applied Windows input tuning.' };
    notify(r?.message || 'Failed to apply input settings.', !r?.ok);
    await inspectNow();
  } finally {
    inputBusy.value = false;
  }
}

async function applyInlineInputPreset(preset) {
  inputBusy.value = true;
  try {
    const r = await api('/api/devices/input/preset', { preset });
    if (r?.ok) {
      inputCfg.value = { ...inputCfg.value, ...r.settings };
      inputHasBackup.value = !!r.hasBackup;
      emit('input-updated', r);
    }
    actionOutput.value = { ok: !!r?.ok, text: r?.message || 'Applied input preset.' };
    notify(r?.message || 'Preset failed.', !r?.ok);
    await inspectNow();
  } finally {
    inputBusy.value = false;
  }
}

async function restoreInlineInputBackup() {
  inputBusy.value = true;
  try {
    const r = await api('/api/devices/input/restore', {});
    if (r?.ok) {
      inputCfg.value = { ...inputCfg.value, ...r.settings };
      emit('input-updated', r);
    }
    actionOutput.value = { ok: !!r?.ok, text: r?.message || 'Restored input backup.' };
    notify(r?.message || 'Restore failed.', !r?.ok);
    await inspectNow();
  } finally {
    inputBusy.value = false;
  }
}

async function openInlineInputCpl(target) {
  const r = await api('/api/devices/input/open-cpl', { target });
  notify(r?.message || target, !r?.ok);
}

async function launchInlineVendor(id) {
  const r = await api('/api/devices/input/launch-vendor', { id });
  notify(r?.message || id, !r?.ok);
}

// Profile editor draft
const editDraft = ref({
  id: '',
  nickname: '',
  role: '',
  notes: '',
  savedPeakNits: null,
  savedVolumePct: null,
  hidden: false
});

// Display mode selection
const selectedModeKey = ref('');

// Keyboard Media Remapper state
const kbForm = ref({
  enabled: true,
  wheelTargetMode: 'SyncedActiveOutputs',
  wheelTargetDeviceId: '',
  volumeStepPct: 2,
  muteAction: 'GlobalMuteAll',
  prevAction: 'AutoMediaSmart',
  playPauseAction: 'AutoMediaSmart',
  stopAction: 'AutoMediaSmart',
  nextAction: 'AutoMediaSmart'
});

const WHEEL_MODES = [
  { id: 'SyncedActiveOutputs', label: 'Synced Active Outputs (Main + Voice + Paired Headset/Speakers)' },
  { id: 'DefaultMainOnly', label: 'Main Output Only (Games / Films / Music)' },
  { id: 'VoiceCommsOnly', label: 'Voice Output Only (Discord / Calls)' },
  { id: 'SpecificDevice', label: 'Pin Exclusively to One Specific Audio Output...' },
  { id: 'AllPhysicalOutputs', label: 'All Connected Physical Outputs Together' }
];

const BUTTON_ACTIONS = [
  { id: 'AutoMediaSmart', label: 'Smart Everywhere (UCC Jukebox -> SmartCinema -> Browser/OS)' },
  { id: 'JukeboxOnly', label: 'UCC Music / OST Jukebox Only' },
  { id: 'CinemaOnly', label: 'SmartCinema (mpv / MPC-HC / VLC) Only' },
  { id: 'OsDefaultOnly', label: 'Windows Default SMTC Only' },
  { id: 'GlobalMuteAll', label: 'Volume Turn Off (Mute / Unmute All Physical Outputs)' },
  { id: 'MuteMainOnly', label: 'Mute / Unmute Main Output Only' },
  { id: 'MuteVoiceOnly', label: 'Mute / Unmute Voice Chat Output Only' },
  { id: 'MuteMicToggle', label: 'Toggle Microphone Mute' },
  { id: 'DeafenAudioAndMic', label: 'Deafen (Mute All Audio + Microphone Together)' },
  { id: 'CycleAudioPreset', label: 'Cycle Audio Output (Headset <-> Speakers <-> All)' },
  { id: 'SwitchDisplayDeskTv', label: 'Switch Display (Desk Monitor <-> TV)' },
  { id: 'ToggleOverlay', label: 'Toggle In-Game FPS & Telemetry Overlay' },
  { id: 'Disabled', label: 'Disabled (Ignore Button)' }
];

// Live Interactive Debuggers (Keyboard NKRO/Chatter, Mouse Polling Hz/Switch Bounce, Controller Drift/Axes)
const heldKeys = ref(new Set());
const peakNkro = ref(0);
const keyEvents = ref([]);
const chatterCount = ref(0);
const lastKeyUpByCode = new Map();

const mouseHz = ref(0);
const peakMouseHz = ref(0);
const mouseClicks = ref({ left: 0, right: 0, middle: 0, back: 0, forward: 0, wheelUp: 0, wheelDown: 0, bounceFaults: 0 });
let mouseMoveTimestamps = [];
const lastMouseDownByBtn = new Map();

const livePad = ref(null);
const liveSim = ref(null);
const kbBackendLog = ref([]);
let livePollTimer = null;

// Network & Drive live test outputs
const netPingResult = ref(null);
const driveBenchResult = ref(null);

const renderOutputs = computed(() => store.audioState?.renderDevices || []);

function syncDraftFromDevice() {
  const d = props.device;
  editDraft.value = {
    id: d.id,
    nickname: d.nickname || '',
    role: d.role || '',
    notes: d.notes || '',
    savedPeakNits: d.savedPeakNits ?? null,
    savedVolumePct: d.savedVolumePct ?? (d.volumePct ?? null),
    hidden: !!d.hidden
  };
}

async function inspectNow() {
  loading.value = true;
  try {
    const r = await api(`/api/devices/inspect?id=${encodeURIComponent(props.device.id)}`);
    if (r?.ok) {
      diag.value = r;
      if (r.display?.supportedModes?.length) {
        const cur = r.display.supportedModes.find(m => m.isCurrent) || r.display.supportedModes[0];
        selectedModeKey.value = `${cur.width}x${cur.height}@${cur.hz}`;
      }
      if (r.peripheral?.keyboardMedia?.config) {
        kbForm.value = { ...kbForm.value, ...r.peripheral.keyboardMedia.config };
        kbBackendLog.value = r.peripheral.keyboardMedia.recentEvents || [];
      }
    }
  } finally {
    loading.value = false;
  }
}

function startOrStopLivePoller() {
  if (livePollTimer) {
    clearInterval(livePollTimer);
    livePollTimer = null;
  }
  if (activeTab.value !== 'debug') return;

  if (props.device.category === 'controller') {
    const tick = async () => {
      try {
        const [rPad, rSim] = await Promise.all([
          api('/api/devices/controller-live'),
          api('/api/devices/sim-live')
        ]);
        if (rPad?.ok) livePad.value = rPad;
        if (rSim?.ok) liveSim.value = rSim;
      } catch {}
    };
    tick();
    livePollTimer = setInterval(tick, 180);
  } else if (diag.value?.peripheral?.isKeyboard) {
    const tickKb = async () => {
      try {
        const r = await api('/api/audio/keyboard-media');
        if (r) kbBackendLog.value = r.recentEvents || [];
      } catch {}
    };
    tickKb();
    livePollTimer = setInterval(tickKb, 450);
  }
}

watch(() => props.device.id, () => {
  syncDraftFromDevice();
  actionOutput.value = null;
  netPingResult.value = null;
  driveBenchResult.value = null;
  loadInlineInputSettings();
  inspectNow();
});

let isUnmounted = false;

watch(activeTab, () => {
  if (!isUnmounted) startOrStopLivePoller();
});

onMounted(async () => {
  syncDraftFromDevice();
  loadInlineInputSettings();
  if (!store.audioState) {
    try { store.audioState = await api('/api/audio/state'); } catch {}
  }
  await inspectNow();
  if (isUnmounted) return;
  if (isKeyboardDevice.value || isMouseDevice.value) loadInlineInputSettings();
  startOrStopLivePoller();
});

onUnmounted(() => {
  isUnmounted = true;
  if (livePollTimer) {
    clearInterval(livePollTimer);
    livePollTimer = null;
  }
});

async function runAction(action, extra = {}) {
  actionBusy.value = true;
  try {
    const r = await api('/api/devices/action', { id: props.device.id, action, ...extra });
    actionOutput.value = { ok: !!r?.ok, text: r?.message || action };
    if (action === 'net_ping_diag' && r?.ok) netPingResult.value = r;
    if (action === 'drive_benchmark_read' && r?.ok) driveBenchResult.value = r;
    notify(r?.message || action, !r?.ok);
    await inspectNow();
    emit('refresh');
  } finally {
    actionBusy.value = false;
  }
}

async function saveKeyboardMapping() {
  actionBusy.value = true;
  try {
    const r = await api('/api/audio/keyboard-media/config', kbForm.value);
    if (r?.status && store.audioState) store.audioState.keyboardMedia = r.status;
    actionOutput.value = { ok: !!r?.ok, text: r?.message || 'Saved keyboard mapping.' };
    notify(r?.message || 'Saved keyboard mapping.', !r?.ok);
    await inspectNow();
  } finally {
    actionBusy.value = false;
  }
}

async function testMediaButton(act) {
  const r = await api('/api/audio/keyboard-media/test', { action: act });
  if (r?.status) {
    kbBackendLog.value = r.status.recentEvents || [];
    if (store.audioState) store.audioState.keyboardMedia = r.status;
  }
  const tgt = r?.status?.telemetry?.lastTarget || act;
  actionOutput.value = { ok: !!r?.ok, text: `${act} -> ${tgt}` };
}

async function applySelectedDisplayMode() {
  if (!selectedModeKey.value || !diag.value?.display) return;
  const [wh, hzStr] = selectedModeKey.value.split('@');
  const [wStr, hStr] = wh.split('x');
  await runAction('display_set_mode', {
    displayName: diag.value.display.displayName,
    width: Number(wStr),
    height: Number(hStr),
    hz: Number(hzStr)
  });
}

async function runQuickDdc(feature, value) {
  actionBusy.value = true;
  try {
    let targetIdx = 0;
    try {
      const ddc = await api('/api/devices/ddc');
      const mons = ddc?.monitors || [];
      const dispName = String(diag.value?.display?.displayName || '').toLowerCase();
      const devName = String(props.device?.name || '').toLowerCase();
      const found = mons.find(m =>
        (dispName && String(m.deviceName || '').toLowerCase() === dispName) ||
        (devName && String(m.description || '').toLowerCase().includes(devName))
      );
      if (found && typeof found.index === 'number') targetIdx = found.index;
    } catch {}
    const r = await api('/api/devices/ddc/set', { monitorIndex: targetIdx, feature, value: String(value) });
    actionOutput.value = { ok: !!r?.ok, text: r?.message || 'DDC/CI updated.' };
    notify(r?.message || 'DDC/CI updated.', !r?.ok);
  } finally {
    actionBusy.value = false;
  }
}

async function runQuickSimAction(endpoint, payload) {
  actionBusy.value = true;
  try {
    const r = await api(endpoint, payload);
    actionOutput.value = { ok: !!r?.ok, text: r?.message || 'Done.' };
    notify(r?.message || 'Done.', !r?.ok);
  } finally {
    actionBusy.value = false;
  }
}

async function saveProfilePrefs() {
  const payload = {
    ...editDraft.value,
    savedPeakNits: editDraft.value.savedPeakNits === '' || editDraft.value.savedPeakNits == null ? null : Number(editDraft.value.savedPeakNits),
    savedVolumePct: editDraft.value.savedVolumePct === '' || editDraft.value.savedVolumePct == null ? null : Number(editDraft.value.savedVolumePct)
  };
  const r = await api('/api/devices/prefs', payload);
  notify(r?.message || 'Saved device profile.', !r?.ok);
  if (r?.ok) emit('refresh');
}

async function checkWebcamBluetoothHealth() {
  actionBusy.value = true;
  try {
    const r = await api('/api/devices/webcam-bluetooth');
    const summary = r?.message || r?.summary || `Webcams: ${(r?.webcams || []).length} • Bluetooth Radios/Devices: ${(r?.bluetooth || r?.bluetoothDevices || []).length}`;
    actionOutput.value = { ok: r?.ok !== false, text: summary };
    notify(summary, r?.ok === false);
  } catch (err) {
    notify(`Webcam & Bluetooth check failed: ${err?.message || err}`, true);
  } finally {
    actionBusy.value = false;
  }
}

async function clearMediaKeyLog() {
  actionBusy.value = true;
  try {
    const r = await api('/api/audio/keyboard-media/clear-log', {});
    kbBackendLog.value = [];
    if (store.audioState?.keyboardMedia) store.audioState.keyboardMedia.recentEvents = [];
    actionOutput.value = { ok: r?.ok !== false, text: r?.message || 'Cleared media key event log.' };
    notify(r?.message || 'Cleared media key event log.', r?.ok === false);
  } finally {
    actionBusy.value = false;
  }
}

async function forgetThisDevice() {
  const r = await api('/api/devices/forget', { id: props.device.id });
  notify(r?.message || 'Removed device.', !r?.ok);
  if (r?.ok) {
    emit('close');
    emit('refresh');
  }
}

async function copyFullReport() {
  try {
    await navigator.clipboard.writeText(JSON.stringify(diag.value || props.device, null, 2));
    notify('Copied full hardware & PnP diagnostic JSON report to clipboard!');
  } catch {
    notify('Clipboard copy unavailable.', true);
  }
}

// --- Interactive Keyboard NKRO & Chatter Tester ---
function onKeyTestDown(e) {
  e.preventDefault();
  const now = performance.now();
  const code = e.code || e.key;
  if (!e.repeat) {
    const nextSet = new Set(heldKeys.value);
    nextSet.add(code);
    heldKeys.value = nextSet;
    if (nextSet.size > peakNkro.value) peakNkro.value = nextSet.size;

    const prevUp = lastKeyUpByCode.get(code) || 0;
    const deltaMs = prevUp > 0 ? Math.round(now - prevUp) : -1;
    const isChatter = deltaMs >= 0 && deltaMs < 24;
    if (isChatter) chatterCount.value++;

    keyEvents.value.unshift({
      time: new Date().toLocaleTimeString(),
      code,
      key: e.key,
      vk: e.keyCode,
      deltaMs,
      isChatter
    });
    if (keyEvents.value.length > 16) keyEvents.value.pop();
  }
}

function onKeyTestUp(e) {
  e.preventDefault();
  const code = e.code || e.key;
  const nextSet = new Set(heldKeys.value);
  nextSet.delete(code);
  heldKeys.value = nextSet;
  lastKeyUpByCode.set(code, performance.now());
}

function resetKeyTest() {
  heldKeys.value = new Set();
  peakNkro.value = 0;
  keyEvents.value = [];
  chatterCount.value = 0;
  lastKeyUpByCode.clear();
}

// --- Interactive Mouse Polling Hz & Double-Click Switch Bounce Tester ---
function onMouseArenaMove(e) {
  const now = performance.now();
  const evts = typeof e.getCoalescedEvents === 'function' ? e.getCoalescedEvents() : [e];
  const count = Math.max(1, evts.length);
  for (let i = 0; i < count; i++) mouseMoveTimestamps.push(now);
  const cutoff = now - 500;
  while (mouseMoveTimestamps.length && mouseMoveTimestamps[0] < cutoff) mouseMoveTimestamps.shift();
  if (mouseMoveTimestamps.length >= 6) {
    const spanSec = (now - mouseMoveTimestamps[0]) / 1000;
    if (spanSec >= 0.08) {
      const hz = Math.round((mouseMoveTimestamps.length - 1) / spanSec);
      mouseHz.value = hz;
      if (hz > peakMouseHz.value) peakMouseHz.value = hz;
    }
  }
}

function onMouseArenaDown(e) {
  e.preventDefault();
  const now = performance.now();
  const prev = lastMouseDownByBtn.get(e.button) || 0;
  if (prev > 0 && (now - prev) < 62) {
    mouseClicks.value.bounceFaults++;
  }
  lastMouseDownByBtn.set(e.button, now);
  if (e.button === 0) mouseClicks.value.left++;
  else if (e.button === 1) mouseClicks.value.middle++;
  else if (e.button === 2) mouseClicks.value.right++;
  else if (e.button === 3) mouseClicks.value.back++;
  else if (e.button === 4) mouseClicks.value.forward++;
}

function onMouseArenaWheel(e) {
  e.preventDefault();
  if (e.deltaY < 0) mouseClicks.value.wheelUp++;
  else if (e.deltaY > 0) mouseClicks.value.wheelDown++;
}

function resetMouseTest() {
  mouseHz.value = 0;
  peakMouseHz.value = 0;
  mouseMoveTimestamps = [];
  lastMouseDownByBtn.clear();
  mouseClicks.value = { left: 0, right: 0, middle: 0, back: 0, forward: 0, wheelUp: 0, wheelDown: 0, bounceFaults: 0 };
}
</script>

<template>
  <div style="margin-top:10px;padding-top:10px;border-top:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:10px;">
    <!-- Workbench Navigation Bar -->
    <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
      <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
        <button class="chip" :class="{ active: activeTab === 'controls' }" @click="activeTab = 'controls'">
          <BreezeIcon name="sliders" :size="13" /> Real Controls &amp; Tuning
        </button>
        <button class="chip" :class="{ active: activeTab === 'debug' }" @click="activeTab = 'debug'">
          <BreezeIcon name="cpu" :size="13" /> Live Hardware Debugger
        </button>
        <button class="chip" :class="{ active: activeTab === 'troubleshoot' }" @click="activeTab = 'troubleshoot'">
          <BreezeIcon name="zap" :size="13" /> Troubleshoot &amp; PnP Driver
          <span v-if="diag?.findings?.some(f => f.severity !== 'ok')" class="badge badge-amber" style="margin-left:4px;padding:0 5px;">
            {{ diag.findings.filter(f => f.severity !== 'ok').length }}
          </span>
        </button>
        <button class="chip" :class="{ active: activeTab === 'profile' }" @click="activeTab = 'profile'">
          <BreezeIcon name="tag" :size="13" /> Nickname, Role &amp; Notes
        </button>
      </div>
      <div class="btn-row" style="gap:5px;">
        <button class="btn btn-sm btn-cyan" :disabled="loading" @click="inspectNow" title="Re-probe live Windows PnP, driver, power &amp; telemetry">
          <BreezeIcon name="refresh" :size="12" /> {{ loading ? 'Probing...' : 'Re-Probe' }}
        </button>
        <button class="btn btn-sm btn-cyan" @click="copyFullReport" title="Copy complete JSON diagnostic report">
          <BreezeIcon name="copy" :size="12" /> Copy Report
        </button>
      </div>
    </div>

    <!-- Action Feedback Strip -->
    <div
      v-if="actionOutput"
      class="explain-box"
      :style="{ margin: 0, borderColor: actionOutput.ok ? 'var(--emerald)' : 'var(--rose)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '8px' }"
    >
      <span :style="{ color: actionOutput.ok ? 'var(--text-emerald)' : 'var(--text-rose)' }">{{ actionOutput.text }}</span>
      <button class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="actionOutput = null" title="Close"><BreezeIcon name="x" :size="11" /></button>
    </div>

    <!-- ================================================================ -->
    <!-- TAB 1: REAL HARDWARE CONTROLS & TUNING                           -->
    <!-- ================================================================ -->
    <template v-if="activeTab === 'controls'">
      <!-- 1A. KEYBOARD FULL CONTROL, LIVE OS KEYBOARD TUNING & WHEEL / 4 MEDIA BUTTONS REMAPPER -->
      <div v-if="isKeyboardDevice" style="display:flex;flex-direction:column;gap:10px;">
        <!-- Inline Live Windows OS Keyboard Tuning -->
        <div style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:8px;">
            <div>
              <strong style="font-size:12.8px;color:var(--text-purple);">Live Windows OS Keyboard Tuning (Instant, Reversible)</strong>
              <span style="font-size:11px;color:var(--text-dim);margin-left:8px;">Applies live via SystemParametersInfo across Windows</span>
            </div>
            <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
              <button class="btn btn-sm btn-emerald" :disabled="inputBusy" @click="applyInlineInputPreset('esports')">Esports Fastest Preset</button>
              <button class="btn btn-sm btn-amber" :disabled="inputBusy" @click="applyInlineInputPreset('windows_default')">Windows Defaults</button>
              <button v-if="inputHasBackup" class="btn btn-sm btn-amber" :disabled="inputBusy" @click="restoreInlineInputBackup"><BreezeIcon name="undo" :size="12" /> Restore Backup</button>
              <button class="btn btn-sm btn-emerald" :disabled="inputBusy" @click="applyInlineInputSettings"><BreezeIcon name="save" :size="12" /> Apply Live</button>
            </div>
          </div>

          <div class="grid-2" style="gap:10px;">
            <div>
              <div class="slider-group">
                <div class="slider-head"><span>Repeat Delay (0 = Shortest 250 ms)</span><span>{{ inputCfg.keyboardDelay }} / 3</span></div>
                <input type="range" min="0" max="3" style="width:100%;" v-model.number="inputCfg.keyboardDelay" />
              </div>
              <div class="slider-group">
                <div class="slider-head"><span>Repeat Rate (31 = Fastest ~30 chars/s)</span><span>{{ inputCfg.keyboardSpeed }} / 31</span></div>
                <input type="range" min="0" max="31" style="width:100%;" v-model.number="inputCfg.keyboardSpeed" />
              </div>
              <div class="slider-group">
                <div class="slider-head"><span>Cursor Blink Rate</span><span>{{ inputCfg.cursorBlinkMs }} ms</span></div>
                <input type="range" min="200" max="1200" step="20" style="width:100%;" v-model.number="inputCfg.cursorBlinkMs" />
              </div>
            </div>
            <div>
              <div class="setting-row">
                <div><div class="setting-label">5× Shift Sticky Keys Popup Hotkey</div><div class="setting-hint">Keep OFF so Shift spam never minimizes games</div></div>
                <label class="switch"><input type="checkbox" v-model="inputCfg.stickyKeysHotkey" /><span class="slider-tog"></span></label>
              </div>
              <div class="setting-row">
                <div class="setting-label">8s Right-Shift Filter Keys Popup</div>
                <label class="switch"><input type="checkbox" v-model="inputCfg.filterKeysHotkey" /><span class="slider-tog"></span></label>
              </div>
              <div class="setting-row">
                <div class="setting-label">5s NumLock Toggle Keys Beep</div>
                <label class="switch"><input type="checkbox" v-model="inputCfg.toggleKeysHotkey" /><span class="slider-tog"></span></label>
              </div>
              <div class="setting-row">
                <div><div class="setting-label">Accidental Windows-Key Game Blocker</div><div class="setting-hint">Anti-cheat safe live blocker</div></div>
                <label class="switch">
                  <input type="checkbox" :checked="!!store.dash?.flags?.winKeyBlocked" @change="sysToggle('winKeyBlock', { enable: $event.target.checked })" />
                  <span class="slider-tog"></span>
                </label>
              </div>
            </div>
          </div>
        </div>

        <div style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:8px;">
            <strong style="font-size:12.8px;color:var(--text-main);">Universal Keyboard Volume Wheel &amp; 4 Media Keys Customizer (Any Keyboard / Any PC)</strong>
            <div class="btn-row" style="gap:5px;">
              <span class="badge badge-emerald">USB/Bluetooth HID Consumer 0x0C + VK Standard</span>
              <button class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="saveKeyboardMapping">
                <BreezeIcon name="save" :size="12" /> Save Mapping Live
              </button>
            </div>
          </div>

          <div class="grid-2" style="gap:8px;margin-bottom:8px;">
            <label style="font-size:11.5px;color:var(--text-muted);">
              Volume Wheel Controls (Never Page Scroll)
              <select class="select" v-model="kbForm.wheelTargetMode" style="width:100%;margin-top:3px;">
                <option v-for="wm in WHEEL_MODES" :key="wm.id" :value="wm.id">{{ wm.label }}</option>
              </select>
            </label>
            <label v-if="kbForm.wheelTargetMode === 'SpecificDevice'" style="font-size:11.5px;color:var(--text-muted);">
              Pinned Target Audio Output
              <select class="select" v-model="kbForm.wheelTargetDeviceId" style="width:100%;margin-top:3px;">
                <option value="">Select output device...</option>
                <option v-for="rd in renderOutputs" :key="rd.id" :value="rd.id">{{ rd.shortLabel || rd.name }}</option>
              </select>
            </label>
            <label v-else style="font-size:11.5px;color:var(--text-muted);">
              Volume Step Per Wheel Notch ({{ kbForm.volumeStepPct }}%)
              <input type="range" min="1" max="10" v-model.number="kbForm.volumeStepPct" style="width:100%;margin-top:7px;" />
            </label>
          </div>

          <div class="grid-2" style="gap:8px;">
            <label style="font-size:11.5px;color:var(--text-muted);">
              Button 1 — Volume Turn Off / Mute (or Wheel Click)
              <select class="select" v-model="kbForm.muteAction" style="width:100%;margin-top:3px;">
                <option v-for="ba in BUTTON_ACTIONS" :key="ba.id" :value="ba.id">{{ ba.label }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Button 2 — Previous Track
              <select class="select" v-model="kbForm.prevAction" style="width:100%;margin-top:3px;">
                <option v-for="ba in BUTTON_ACTIONS" :key="ba.id" :value="ba.id">{{ ba.label }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Button 3 — Play / Pause
              <select class="select" v-model="kbForm.playPauseAction" style="width:100%;margin-top:3px;">
                <option v-for="ba in BUTTON_ACTIONS" :key="ba.id" :value="ba.id">{{ ba.label }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Button 4 — Stop (or Dedicated Stop Key)
              <select class="select" v-model="kbForm.stopAction" style="width:100%;margin-top:3px;">
                <option v-for="ba in BUTTON_ACTIONS" :key="ba.id" :value="ba.id">{{ ba.label }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Button 5 — Next Track
              <select class="select" v-model="kbForm.nextAction" style="width:100%;margin-top:3px;">
                <option v-for="ba in BUTTON_ACTIONS" :key="ba.id" :value="ba.id">{{ ba.label }}</option>
              </select>
            </label>
            <div style="display:flex;align-items:flex-end;gap:5px;flex-wrap:wrap;padding-bottom:2px;">
              <button class="btn btn-sm btn-teal" @click="testMediaButton('MediaPrev')">Test Prev</button>
              <button class="btn btn-sm btn-emerald" @click="testMediaButton('MediaPlayPause')">Test Play/Pause</button>
              <button class="btn btn-sm btn-teal" @click="testMediaButton('MediaStop')">Test Stop</button>
              <button class="btn btn-sm btn-teal" @click="testMediaButton('MediaNext')">Test Next</button>
              <button class="btn btn-sm btn-teal" @click="testMediaButton('VolumeMute')">Test Mute</button>
            </div>
          </div>
        </div>

        <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" @click="activeTab = 'debug'">Open Live NKRO &amp; Switch Chatter Debugger</button>
          <button class="btn btn-sm btn-cyan" :disabled="actionBusy" @click="runAction('keyboard_heal_driver')">Verify / Heal Vendor Wheel Driver</button>
          <button class="btn btn-sm btn-cyan" @click="openInlineInputCpl('keyboard_cpl')">Classic Keyboard CPL</button>
          <button v-for="v in vendorApps" :key="v.id" class="btn btn-sm btn-gold" :title="v.description" @click="launchInlineVendor(v.id)">{{ v.name }}</button>
          <button v-if="diag?.usbSleepAllowed" class="btn btn-sm btn-amber" :disabled="actionBusy" @click="runAction('disable_usb_sleep')">Disable USB Power-Saving Sleep</button>
          <button class="btn btn-sm btn-cyan" @click="runAction('open_device_properties')">Windows Hardware Properties</button>
        </div>
      </div>

      <!-- 1B. MOUSE FULL LIVE OS INPUT TUNING & CONTROLS -->
      <div v-else-if="isMouseDevice" style="display:flex;flex-direction:column;gap:8px;">
        <div style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:8px;">
            <div>
              <strong style="font-size:12.8px;color:var(--text-cyan);">Live Windows OS Mouse Tuning (Instant, Reversible)</strong>
              <span style="font-size:11px;color:var(--text-dim);margin-left:8px;">Pointer Speed 10/20 + Accel OFF = True 1:1 Raw Sensor Output</span>
            </div>
            <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
              <button class="btn btn-sm btn-emerald" :disabled="inputBusy" @click="applyInlineInputPreset('esports')">1:1 Raw Esports Preset</button>
              <button class="btn btn-sm btn-amber" :disabled="inputBusy" @click="applyInlineInputPreset('windows_default')">Windows Defaults</button>
              <button v-if="inputHasBackup" class="btn btn-sm btn-amber" :disabled="inputBusy" @click="restoreInlineInputBackup"><BreezeIcon name="undo" :size="12" /> Restore Backup</button>
              <button class="btn btn-sm btn-emerald" :disabled="inputBusy" @click="applyInlineInputSettings"><BreezeIcon name="save" :size="12" /> Apply Live</button>
            </div>
          </div>

          <div class="grid-2" style="gap:10px;">
            <div>
              <div class="slider-group">
                <div class="slider-head"><span>Pointer Speed (10 = True 1:1)</span><span>{{ inputCfg.mouseSpeed }} / 20</span></div>
                <input type="range" min="1" max="20" style="width:100%;" v-model.number="inputCfg.mouseSpeed" />
              </div>
              <div class="slider-group">
                <div class="slider-head"><span>Double-Click Window</span><span>{{ inputCfg.doubleClickMs }} ms</span></div>
                <input type="range" min="200" max="900" step="25" style="width:100%;" v-model.number="inputCfg.doubleClickMs" />
              </div>
              <div class="slider-group">
                <div class="slider-head"><span>Wheel Scroll Lines / Notch</span><span>{{ inputCfg.wheelScrollLines }}</span></div>
                <input type="range" min="1" max="20" style="width:100%;" v-model.number="inputCfg.wheelScrollLines" />
              </div>
              <div class="slider-group">
                <div class="slider-head"><span>Pointer Trails (0 = Off)</span><span>{{ inputCfg.mouseTrails }}</span></div>
                <input type="range" min="0" max="10" style="width:100%;" v-model.number="inputCfg.mouseTrails" />
              </div>
            </div>
            <div>
              <div class="setting-row">
                <div><div class="setting-label">Enhance Pointer Precision (Mouse Accel)</div><div class="setting-hint">Recommended OFF for raw FPS muscle memory</div></div>
                <label class="switch"><input type="checkbox" v-model="inputCfg.mouseAcceleration" /><span class="slider-tog"></span></label>
              </div>
              <div class="setting-row">
                <div class="setting-label">Swap Primary / Secondary Buttons</div>
                <label class="switch"><input type="checkbox" v-model="inputCfg.swapMouseButtons" /><span class="slider-tog"></span></label>
              </div>
              <div class="setting-row">
                <div class="setting-label">Hide Pointer While Typing</div>
                <label class="switch"><input type="checkbox" v-model="inputCfg.hidePointerTyping" /><span class="slider-tog"></span></label>
              </div>
            </div>
          </div>
        </div>

        <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" @click="activeTab = 'debug'">Open Live Polling Hz &amp; Double-Click Bounce Tester</button>
          <button class="btn btn-sm btn-cyan" @click="openInlineInputCpl('mouse_cpl')">Classic Mouse (main.cpl)</button>
          <button v-for="v in vendorApps" :key="v.id" class="btn btn-sm btn-gold" :title="v.description" @click="launchInlineVendor(v.id)">{{ v.name }} (DPI / Hz)</button>
          <button v-if="diag?.usbSleepAllowed" class="btn btn-sm btn-amber" :disabled="actionBusy" @click="runAction('disable_usb_sleep')">Disable USB Sleep</button>
          <button class="btn btn-sm btn-cyan" @click="runAction('open_device_properties')">Windows Hardware Properties</button>
        </div>
      </div>

      <!-- 1C. MONITOR & TV CONTROLS -->
      <div v-else-if="device.category === 'display'" style="display:flex;flex-direction:column;gap:8px;">
        <div style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-wrap:wrap;gap:10px;align-items:center;justify-content:space-between;">
          <div v-if="diag?.display?.supportedModes?.length" style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <span style="font-size:12px;font-weight:700;color:var(--text-main);">Live Resolution &amp; Refresh Rate:</span>
            <select class="select" v-model="selectedModeKey" style="min-width:220px;">
              <option v-for="m in diag.display.supportedModes" :key="`${m.width}x${m.height}@${m.hz}`" :value="`${m.width}x${m.height}@${m.hz}`">
                {{ m.label }}{{ m.isCurrent ? ' (Active)' : '' }}
              </option>
            </select>
            <button class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="applySelectedDisplayMode">Apply Mode Live</button>
          </div>
          <div v-else style="font-size:12px;color:var(--text-muted);">
            Display is currently in standby / inactive topology — wake or switch topology below to activate output.
          </div>

          <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
            <template v-if="diag?.display?.isLgTv">
              <button class="btn btn-sm btn-gold" :disabled="actionBusy" @click="runAction('tv_command', { command: 'wake' })">Wake LG TV (WoL)</button>
              <button class="btn btn-sm btn-gold" :disabled="actionBusy" @click="runAction('tv_command', { command: 'screenOff' })">TV Screen Off (0-Nit)</button>
              <button class="btn btn-sm btn-rose" :disabled="actionBusy" @click="runAction('tv_command', { command: 'powerOff' })">Power Off TV</button>
            </template>
            <template v-else>
              <button class="btn btn-sm btn-teal" :disabled="actionBusy" @click="runQuickDdc('brightness', 30)">DDC 30%</button>
              <button class="btn btn-sm btn-teal" :disabled="actionBusy" @click="runQuickDdc('brightness', 70)">DDC 70%</button>
              <button class="btn btn-sm btn-teal" :disabled="actionBusy" @click="runQuickDdc('brightness', 100)">DDC 100%</button>
              <button class="btn btn-sm btn-cyan" :disabled="actionBusy" @click="runQuickDdc('input', 'dp1')">DP 1</button>
              <button class="btn btn-sm btn-cyan" :disabled="actionBusy" @click="runQuickDdc('input', 'hdmi1')">HDMI 1</button>
            </template>
            <button class="btn btn-sm btn-cyan" @click="switchTab('tab-displays')">Open Full OLED, HDR &amp; DDC/CI Studio</button>
          </div>
        </div>
      </div>

      <!-- 1D. AUDIO OUTPUT & MICROPHONE CONTROLS -->
      <div v-else-if="device.category === 'audio'" style="display:flex;flex-direction:column;gap:8px;">
        <div style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
            <div>
              <strong style="font-size:12.5px;color:var(--text-main);">CoreAudio Endpoint Role, Format &amp; Keyboard Wheel Binding</strong>
              <div style="font-size:11.5px;color:var(--text-muted);">
                State: <strong>{{ diag?.audio?.state || device.stateLabel }}</strong> •
                Active Format: <strong>{{ diag?.audio?.formatLabel || device.details }}</strong> •
                Live Peak Meter: <strong>{{ diag?.audio?.peakPct ?? 0 }}%</strong>
              </div>
            </div>
            <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
              <button class="btn btn-sm btn-cyan" :disabled="!device.isConnectedNow || actionBusy" @click="runAction('audio_set_role', { scope: 'multimedia' })">Set Main Default</button>
              <button class="btn btn-sm btn-purple" :disabled="!device.isConnectedNow || actionBusy" @click="runAction('audio_set_role', { scope: 'communications' })">Set Voice Default</button>
              <button class="btn btn-sm btn-emerald" :disabled="!device.isConnectedNow || actionBusy" @click="runAction('audio_set_role', { scope: 'all' })">Set All Roles</button>
              <button
                v-if="!device.isCapture"
                class="btn btn-sm btn-teal"
                :class="(diag?.audio?.wheelPinnedHere) ? 'tab-active' : 'tab-idle'"
                :disabled="!device.isConnectedNow || actionBusy"
                @click="runAction('audio_pin_wheel', { pin: !diag?.audio?.wheelPinnedHere })"
              >
                {{ diag?.audio?.wheelPinnedHere ? 'Wheel Pinned Here (Click to Unpin)' : 'Pin Keyboard Wheel Here' }}
              </button>
            </div>
          </div>

          <div v-if="device.isConnectedNow" style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
            <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
              <span style="font-size:11.5px;color:var(--text-muted);">Bit-Depth / Rate:</span>
              <button class="btn btn-sm btn-teal" :disabled="actionBusy" @click="runAction('audio_set_format', { channels: 2, bits: 24, rate: 48000 })">2.0 24-bit 48kHz</button>
              <button class="btn btn-sm btn-teal" :disabled="actionBusy" @click="runAction('audio_set_format', { channels: 2, bits: 24, rate: 96000 })">2.0 24-bit 96kHz</button>
              <button class="btn btn-sm btn-teal" :disabled="actionBusy" @click="runAction('audio_set_format', { channels: 2, bits: 24, rate: 192000 })">2.0 24-bit 192kHz</button>
              <button v-if="!device.isCapture" class="btn btn-sm btn-teal" :disabled="actionBusy" @click="runAction('audio_set_format', { channels: 8, bits: 24, rate: 48000 })">7.1 Surround 48kHz</button>
            </div>
            <div class="btn-row" style="gap:5px;">
              <button v-if="!device.isCapture" class="btn btn-sm btn-teal" :disabled="actionBusy" @click="runAction('audio_test_chime')">
                <BreezeIcon name="bell" :size="12" /> Stereo Test Chime
              </button>
              <button class="btn btn-sm btn-amber" :disabled="actionBusy" @click="runAction('audio_fix_silent')">
                1-Click Fix Silent / Muted Audio
              </button>
              <button class="btn btn-sm btn-teal" @click="switchTab('tab-audio')">Audio &amp; EQ Studio</button>
            </div>
          </div>

          <div v-if="diag?.audio?.appSessions?.length" style="font-size:11.5px;color:var(--text-muted);border-top:1px solid var(--border-subtle);padding-top:6px;">
            <strong>Active App Sessions on This Output:</strong>
            <span v-for="s in diag.audio.appSessions" :key="s.pid" class="badge" :class="s.muted ? 'badge-rose' : 'badge-teal'" style="margin-left:5px;">
              {{ s.name }} ({{ s.muted ? 'MUTED' : `${s.volumePct}%` }} • Peak {{ s.peakPct }}%)
            </span>
          </div>
        </div>
      </div>

      <!-- 1E. CONTROLLER, RACING WHEEL, PEDALS & SHIFTER CONTROLS -->
      <div v-else-if="device.category === 'controller'" style="display:flex;flex-direction:column;gap:8px;">
        <div style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
            <div>
              <strong style="font-size:12.5px;color:var(--text-main);">Gamepad, Racing Wheel, Pedals, Shifter &amp; HidHide Controls</strong>
              <div style="font-size:11.5px;color:var(--text-muted);">
                XInput Pads Online: <strong>{{ diag?.controller?.liveXInput?.count ?? 0 }}</strong> •
                DS4Windows: <strong>{{ diag?.controller?.ds4WindowsRunning ? 'Running' : 'Off' }}</strong> •
                HidHide Installed: <strong>{{ diag?.controller?.hidHideInstalled ? 'Yes' : 'No' }}</strong>
              </div>
            </div>
            <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
              <button class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="runAction('controller_rumble', { slot: 0, motor: 'both' })">Test XInput Rumble</button>
              <button class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="runQuickSimAction('/api/devices/sim/ffb-test', { strengthPct: 25 })">Verify DirectInput8 Wheel FFB</button>
              <button class="btn btn-sm btn-cyan" @click="activeTab = 'debug'">Live Wheel / Pedal / Shifter / Stick Debugger</button>
              <button class="btn btn-sm btn-teal" @click="runAction('controller_calibrate')">Windows Calibrate (joy.cpl)</button>
            </div>
          </div>

          <div class="btn-row" style="gap:5px;flex-wrap:wrap;border-top:1px solid var(--border-subtle);padding-top:7px;">
            <span style="font-size:11.2px;color:var(--text-dim);">HidHide &amp; Sim Tools:</span>
            <button v-if="diag?.controller?.hidHideInstalled && device.pnpInstanceId" class="btn btn-sm btn-rose" :disabled="actionBusy" @click="runQuickSimAction('/api/devices/hidhide/action', { action: 'hide_device', targetPath: device.pnpInstanceId })">Hide This Device</button>
            <button v-if="diag?.controller?.hidHideInstalled && device.pnpInstanceId" class="btn btn-sm btn-teal" :disabled="actionBusy" @click="runQuickSimAction('/api/devices/hidhide/action', { action: 'unhide_device', targetPath: device.pnpInstanceId })">Unhide This Device</button>
            <button v-if="diag?.controller?.hidHideInstalled" class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="runQuickSimAction('/api/devices/hidhide/action', { action: 'preset_sim_racing' })">Sim Racing Mode (Hide Pads)</button>
            <button v-if="diag?.controller?.hidHideInstalled" class="btn btn-sm btn-cyan" :disabled="actionBusy" @click="runQuickSimAction('/api/devices/hidhide/action', { action: 'preset_standard_gaming' })">Standard Gaming (Hide Wheel/Pedals)</button>
            <button v-if="diag?.controller?.hidHideInstalled" class="btn btn-sm btn-amber" :disabled="actionBusy" @click="runQuickSimAction('/api/devices/hidhide/action', { action: 'preset_unhide_all' })">Unhide All</button>
            <button class="btn btn-sm btn-gold" :disabled="actionBusy" @click="runQuickSimAction('/api/devices/sim/launch-tool', { id: 'thrustmaster_cpl' })">Thrustmaster Panel</button>
            <button class="btn btn-sm btn-gold" :disabled="actionBusy" @click="runQuickSimAction('/api/devices/sim/launch-tool', { id: 'hidhide_gui' })">HidHide GUI</button>
          </div>
        </div>
      </div>

      <!-- 1F. GPU CONTROLS -->
      <div v-else-if="device.subType === 'GPU'" style="display:flex;flex-direction:column;gap:8px;">
        <div style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
          <div>
            <strong style="font-size:12.5px;color:var(--text-main);">Live GPU Silicon Telemetry &amp; Profile Control</strong>
            <div style="font-size:11.5px;color:var(--text-muted);">
              Driver: <strong>{{ diag?.pnp?.driverVersion || device.driverVersion || 'Active' }}</strong> •
              TDR Resets (14d): <strong>{{ diag?.gpu?.tdrEventsLast14d ?? 0 }}</strong>
              <template v-if="diag?.gpu?.liveGpu">
                • Clock: <strong>{{ diag.gpu.liveGpu.coreClockMhz || '—' }} MHz</strong> •
                Temp: <strong>{{ diag.gpu.liveGpu.tempC || '—' }} °C</strong> (HotSpot {{ diag.gpu.liveGpu.hotSpotC || '—' }} °C) •
                VRAM: <strong>{{ diag.gpu.liveGpu.vramUsedGb || '—' }} / {{ diag.gpu.liveGpu.vramTotalGb || '—' }} GB</strong>
              </template>
            </div>
          </div>
          <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
            <template v-if="diag?.gpu?.isDiscrete">
              <button class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="runAction('gpu_set_profile', { mode: 'Tuned' })">Max Tuned Profile</button>
              <button class="btn btn-sm btn-copper" :disabled="actionBusy" @click="runAction('gpu_set_profile', { mode: 'Quiet' })">Quiet Efficiency</button>
              <button class="btn btn-sm btn-copper" :disabled="actionBusy" @click="runAction('gpu_set_profile', { mode: 'Stock' })">Stock</button>
            </template>
            <button class="btn btn-sm btn-amber" :disabled="actionBusy" @click="runAction('gpu_clear_shader_cache')">Clear Shader Cache</button>
            <button class="btn btn-sm btn-cyan" @click="switchTab('tab-perf')">Performance &amp; Drivers Hub</button>
          </div>
        </div>
      </div>

      <!-- 1G. STORAGE DRIVE CONTROLS -->
      <div v-else-if="device.subType === 'Storage Drive'" style="display:flex;flex-direction:column;gap:8px;">
        <div style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
            <strong style="font-size:12.5px;color:var(--text-main);">Mounted Volumes, Zero-Wear Read Benchmark &amp; SSD ReTrim</strong>
            <span v-if="driveBenchResult" class="badge badge-emerald">Read Speed: {{ driveBenchResult.readMbPerSec }} MB/s</span>
          </div>
          <div v-for="v in (diag?.drive?.volumes || [])" :key="v.root" style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;font-size:12px;">
            <span>
              <strong>{{ v.root }}</strong> {{ v.label ? `(${v.label})` : '' }} • {{ v.format }} •
              <strong>{{ v.freeGb }} GB free</strong> of {{ v.totalGb }} GB ({{ v.usedPct }}% used)
            </span>
            <div class="btn-row" style="gap:5px;">
              <button class="btn btn-sm btn-cyan" @click="runAction('drive_open_explorer', { driveRoot: v.root })">Open Explorer</button>
              <button class="btn btn-sm btn-cyan" :disabled="actionBusy" @click="runAction('drive_benchmark_read', { driveRoot: v.root })">Benchmark Read MB/s</button>
              <button class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="runAction('drive_trim', { driveRoot: v.root })">Run SSD TRIM</button>
            </div>
          </div>
        </div>
      </div>

      <!-- 1H. NETWORK & WI-FI ADAPTER CONTROLS -->
      <div v-else-if="device.subType?.includes('Network') || device.subType?.includes('Wi-Fi')" style="display:flex;flex-direction:column;gap:8px;">
        <div style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
            <div style="font-size:11.8px;color:var(--text-muted);">
              <strong style="color:var(--text-main);">{{ diag?.network?.interfaceName || device.name }}</strong> •
              Status: <strong>{{ diag?.network?.status || device.stateLabel }}</strong> •
              Link: <strong>{{ diag?.network?.speedMbps ? `${diag.network.speedMbps} Mbps` : '—' }}</strong> •
              IPv4: <strong>{{ (diag?.network?.ipv4 || []).join(', ') || 'None' }}</strong> •
              Gateway: <strong>{{ (diag?.network?.gateways || []).join(', ') || '—' }}</strong> •
              DNS: <strong>{{ (diag?.network?.dns || []).slice(0, 2).join(', ') || '—' }}</strong>
            </div>
            <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
              <button class="btn btn-sm btn-cyan" :disabled="actionBusy" @click="runAction('net_ping_diag')">Run Ping, Jitter &amp; DNS Test</button>
              <button class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="runAction('net_flush_dns')">Flush DNS Cache</button>
              <button
                v-if="diag?.network?.interfaceName"
                class="btn btn-sm"
                :class="diag.network.status === 'Up' ? 'btn-amber' : 'btn-emerald'"
                :disabled="actionBusy"
                @click="runAction('net_toggle_adapter', { interfaceName: diag.network.interfaceName, enable: diag.network.status !== 'Up' })"
              >
                {{ diag.network.status === 'Up' ? 'Disable Adapter' : 'Enable Adapter' }}
              </button>
            </div>
          </div>

          <div v-if="netPingResult?.pings" style="display:flex;gap:6px;flex-wrap:wrap;">
            <span v-for="p in netPingResult.pings" :key="p.host" class="badge" :class="p.reachable ? 'badge-emerald' : 'badge-rose'">
              {{ p.target }}: {{ p.reachable ? `${p.avgMs} ms (Jitter ${p.jitterMs} ms, Loss ${p.lossPct}%)` : 'Unreachable' }}
            </span>
            <span class="badge" :class="netPingResult.dnsOk ? 'badge-cyan' : 'badge-rose'">
              DNS Lookup: {{ netPingResult.dnsOk ? `${netPingResult.dnsMs} ms` : 'FAILED' }}
            </span>
          </div>
        </div>
      </div>

      <!-- 1I. GENERIC USB / BLUETOOTH / OTHER DEVICE CONTROLS -->
      <div v-else style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <div style="font-size:12px;color:var(--text-muted);">
          Direct Windows PnP lifecycle, USB selective-suspend dropout protection, and driver controls are ready for <strong>{{ device.name }}</strong>.
        </div>
        <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" :disabled="actionBusy" @click="runAction('pnp_scan')">Scan for Hardware Changes</button>
          <button v-if="diag?.pnp?.canRestartOrToggle" class="btn btn-sm btn-amber" :disabled="actionBusy" @click="runAction('pnp_restart')">Soft-Restart Device</button>
          <button v-if="diag?.usbSleepAllowed" class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="runAction('disable_usb_sleep')">Disable USB Sleep</button>
          <button class="btn btn-sm btn-cyan" @click="runAction('open_device_properties')">Windows Properties</button>
        </div>
      </div>
    </template>

    <!-- ================================================================ -->
    <!-- TAB 2: LIVE HARDWARE DEBUGGER (INTERACTIVE REAL-TIME TESTERS)    -->
    <!-- ================================================================ -->
    <template v-else-if="activeTab === 'debug'">
      <!-- KEYBOARD LIVE NKRO, SWITCH CHATTER & MEDIA WHEEL SNIFFER -->
      <div v-if="diag?.peripheral?.isKeyboard" style="display:flex;flex-direction:column;gap:8px;">
        <div
          tabindex="0"
          @keydown="onKeyTestDown"
          @keyup="onKeyTestUp"
          style="padding:12px;border-radius:8px;background:var(--surface-row);border:1px dashed var(--cyan);outline:none;cursor:pointer;"
        >
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:6px;">
            <strong style="font-size:12.5px;color:var(--text-cyan);">Click Here &amp; Press Any Keys, Spin Volume Wheel, or Press Media Buttons</strong>
            <div class="btn-row" style="gap:5px;">
              <span class="badge badge-cyan">Held Now: {{ heldKeys.size }}</span>
              <span class="badge badge-emerald">Peak Rollover (NKRO): {{ peakNkro }}</span>
              <span class="badge" :class="chatterCount > 0 ? 'badge-rose' : 'badge-teal'">Switch Chatter Faults (&lt;24ms): {{ chatterCount }}</span>
              <button class="btn btn-sm btn-amber" @click.stop="resetKeyTest">Reset</button>
            </div>
          </div>
          <div v-if="keyEvents.length" style="display:flex;gap:5px;flex-wrap:wrap;">
            <span v-for="(ev, idx) in keyEvents" :key="idx" class="badge" :class="ev.isChatter ? 'badge-rose' : 'badge-cyan'">
              {{ ev.code }} (VK {{ ev.vk }}){{ ev.deltaMs >= 0 ? ` • ${ev.deltaMs}ms` : '' }}{{ ev.isChatter ? ' CHATTER!' : '' }}
            </span>
          </div>
          <div v-else style="font-size:11.5px;color:var(--text-muted);">Waiting for key presses inside this test box...</div>
        </div>

        <div style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:5px;">
            <div style="font-size:12px;font-weight:700;color:var(--text-main);">Live Global HID / Media Key &amp; Volume Wheel Sniffer (Works Unfocused Everywhere)</div>
            <button class="btn btn-sm btn-amber" :disabled="actionBusy" @click="clearMediaKeyLog">Clear Media Key Log</button>
          </div>
          <div v-if="kbBackendLog.length" style="display:flex;flex-direction:column;gap:3px;max-height:140px;overflow-y:auto;font-size:11.3px;">
            <div v-for="( item, i ) in kbBackendLog" :key="i" style="display:flex;gap:8px;color:var(--text-muted);">
              <code>[{{ item.time }}]</code>
              <strong style="color:var(--text-cyan);">{{ item.key }}</strong>
              <span>({{ item.source }})</span>
              <span>&rarr; {{ item.mappedAction }} &rarr;</span>
              <strong style="color:var(--text-emerald);">{{ item.target }}</strong>
            </div>
          </div>
          <div v-else style="font-size:11.5px;color:var(--text-muted);">Roll your keyboard volume wheel or press Previous / Play-Stop / Next / Mute to see live kernel HID packets here.</div>
        </div>
      </div>

      <!-- MOUSE LIVE POLLING HZ & MICROSWITCH BOUNCE TESTER -->
      <div v-else-if="diag?.peripheral?.isMouse" style="display:flex;flex-direction:column;gap:8px;">
        <div
          @pointermove="onMouseArenaMove"
          @mousedown="onMouseArenaDown"
          @wheel="onMouseArenaWheel"
          @contextmenu.prevent
          style="padding:14px;border-radius:8px;background:var(--surface-row);border:1px dashed var(--cyan);user-select:none;cursor:crosshair;"
        >
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:8px;">
            <strong style="font-size:12.5px;color:var(--text-cyan);">Move Mouse Fast in Circles &amp; Click / Scroll Inside This Arena</strong>
            <div class="btn-row" style="gap:5px;">
              <span class="badge badge-cyan">Live Rate: {{ mouseHz }} Hz</span>
              <span class="badge badge-emerald">Peak Rate: {{ peakMouseHz }} Hz</span>
              <span class="badge" :class="mouseClicks.bounceFaults > 0 ? 'badge-rose' : 'badge-teal'">
                Double-Click Bounce Faults (&lt;62ms): {{ mouseClicks.bounceFaults }}
              </span>
              <button class="btn btn-sm btn-amber" @click.stop="resetMouseTest">Reset</button>
            </div>
          </div>
          <div style="display:flex;gap:6px;flex-wrap:wrap;font-size:11.5px;">
            <span class="badge badge-teal">Left: {{ mouseClicks.left }}</span>
            <span class="badge badge-teal">Right: {{ mouseClicks.right }}</span>
            <span class="badge badge-teal">Middle: {{ mouseClicks.middle }}</span>
            <span class="badge badge-teal">Side Back: {{ mouseClicks.back }}</span>
            <span class="badge badge-teal">Side Fwd: {{ mouseClicks.forward }}</span>
            <span class="badge badge-teal">Scroll Up: {{ mouseClicks.wheelUp }}</span>
            <span class="badge badge-teal">Scroll Down: {{ mouseClicks.wheelDown }}</span>
          </div>
        </div>
      </div>

      <!-- CONTROLLER, WHEEL, PEDALS & SHIFTER LIVE DEBUGGER (XINPUT + 16-SLOT WINMM/DIRECTINPUT) -->
      <div v-else-if="device.category === 'controller'" style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:10px;">
        <div v-if="liveSim?.devices?.length" style="display:flex;flex-direction:column;gap:7px;">
          <strong style="font-size:12px;color:var(--text-cyan);">DirectInput / WinMM Live Axes &amp; Gears (Wheels, Pedals, Shifters, DualSense, Switch Pro)</strong>
          <div v-for="sd in liveSim.devices" :key="sd.slot" style="padding:7px 9px;border-radius:6px;background:var(--surface-card);display:flex;flex-direction:column;gap:4px;">
            <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:5px;">
              <strong style="font-size:12.2px;color:var(--text-main);">Slot #{{ sd.slot + 1 }}: {{ sd.name }} <span class="badge badge-cyan">{{ sd.deviceClass }}</span></strong>
              <span v-if="sd.activeGear" class="badge badge-emerald">{{ sd.activeGear }}</span>
            </div>
            <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
              <span class="badge badge-cyan">Steer/X: {{ sd.steeringOrXPct }}%</span>
              <span class="badge badge-emerald">Gas/Y: {{ sd.yPedalPct }}%</span>
              <span class="badge badge-rose">Brake/Z: {{ sd.zAxisPct }}%</span>
              <span class="badge badge-amber">Clutch/R: {{ sd.rAxisPct }}%</span>
              <span class="badge badge-teal">POV: {{ sd.pov }}</span>
              <span class="badge badge-purple">Buttons: {{ sd.pressedButtons?.length ? sd.pressedButtons.join(', ') : 'Neutral' }}</span>
            </div>
            <div v-if="sd.warning" style="font-size:11.2px;color:var(--text-amber);">{{ sd.warning }}</div>
          </div>
        </div>

        <div v-if="livePad?.controllers?.length" style="display:flex;flex-direction:column;gap:8px;border-top:1px solid var(--border-subtle);padding-top:7px;">
          <div v-for="pad in livePad.controllers" :key="pad.slot" style="display:flex;flex-direction:column;gap:5px;">
            <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
              <strong style="font-size:12.5px;color:var(--text-emerald);">XInput Slot #{{ pad.slot + 1 }} (Packet {{ pad.packet }})</strong>
              <div class="btn-row" style="gap:5px;">
                <span class="badge badge-cyan">Left Stick: {{ pad.lxPct }}%, {{ pad.lyPct }}% (Offset {{ pad.leftMagnitudePct }}%)</span>
                <span class="badge badge-cyan">Right Stick: {{ pad.rxPct }}%, {{ pad.ryPct }}% (Offset {{ pad.rightMagnitudePct }}%)</span>
                <span class="badge badge-teal">LT: {{ pad.ltPct }}% • RT: {{ pad.rtPct }}%</span>
              </div>
            </div>
            <div v-if="pad.driftWarning" style="font-size:11.5px;color:var(--text-amber);">{{ pad.driftWarning }}</div>
            <div style="font-size:11.5px;color:var(--text-muted);">
              Pressed Buttons ({{ pad.buttonsMask }}):
              <strong style="color:var(--text-main);">{{ pad.pressedButtons.length ? pad.pressedButtons.join(' + ') : 'None (Resting)' }}</strong>
            </div>
          </div>
        </div>
        <div v-if="!livePad?.controllers?.length && !liveSim?.devices?.length" style="font-size:12px;color:var(--text-muted);">
          No active XInput or DirectInput wheel/pedal/shifter packets right now — power on your wheel or controller to see live steering, pedal, gear &amp; stick telemetry here.
        </div>
      </div>

      <!-- RAW JSON TELEMETRY INSPECTOR FOR ALL OTHER HARDWARE -->
      <div v-else style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);max-height:220px;overflow:auto;">
        <pre style="margin:0;font-size:11px;color:var(--text-muted);white-space:pre-wrap;">{{ JSON.stringify(diag?.pnp || device, null, 2) }}</pre>
      </div>
    </template>

    <!-- ================================================================ -->
    <!-- TAB 3: TROUBLESHOOT, PNP DRIVER STACK & EVENT LOG HISTORY        -->
    <!-- ================================================================ -->
    <template v-else-if="activeTab === 'troubleshoot'">
      <!-- Automated Health Findings -->
      <div style="display:flex;flex-direction:column;gap:6px;">
        <div
          v-for="(f, idx) in (diag?.findings || [])"
          :key="idx"
          style="padding:9px 12px;border-radius:8px;background:var(--surface-row);display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;"
          :style="{
            borderLeft: f.severity === 'error' ? '3px solid var(--rose)' : f.severity === 'warn' ? '3px solid var(--amber)' : '3px solid var(--emerald)'
          }"
        >
          <div>
            <strong style="font-size:12.3px;color:var(--text-main);">{{ f.title }}</strong>
            <div style="font-size:11.3px;color:var(--text-muted);">{{ f.detail }}</div>
          </div>
          <button v-if="f.fixAction" class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="runAction(f.fixAction)">
            {{ f.fixLabel || '1-Click Fix' }}
          </button>
        </div>
      </div>

      <!-- Windows PnP Configuration Manager Details & Lifecycle Actions -->
      <div v-if="diag?.pnp" style="padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
          <strong style="font-size:12.3px;color:var(--text-main);">Windows PnP &amp; Kernel Driver Inspector</strong>
          <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-cyan" :disabled="actionBusy" @click="runAction('pnp_scan')">Scan Hardware Bus</button>
            <button v-if="diag.pnp.canRestartOrToggle" class="btn btn-sm btn-amber" :disabled="actionBusy" @click="runAction('pnp_restart')">Soft-Restart Device</button>
            <button v-if="diag.pnp.canRestartOrToggle" class="btn btn-sm btn-emerald" :disabled="actionBusy" @click="runAction('pnp_enable')">Enable Device</button>
            <button v-if="diag.pnp.canRestartOrToggle" class="btn btn-sm btn-rose" :disabled="actionBusy" @click="runAction('pnp_disable')">Disable Device</button>
            <button v-if="diag.hasUsbPowerKey" class="btn btn-sm btn-cyan" :disabled="actionBusy" @click="runAction(diag.usbSleepAllowed ? 'disable_usb_sleep' : 'enable_usb_sleep')">
              {{ diag.usbSleepAllowed ? 'Disable USB Sleep' : 'Restore USB Sleep' }}
            </button>
            <button class="btn btn-sm btn-teal" :disabled="actionBusy" @click="checkWebcamBluetoothHealth">Webcam &amp; Bluetooth Health</button>
            <button class="btn btn-sm btn-cyan" @click="runAction('open_device_properties')">Device Properties</button>
          </div>
        </div>

        <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(230px,1fr));gap:6px;font-size:11.3px;color:var(--text-muted);">
          <div>Status: <strong style="color:var(--text-main);">{{ diag.pnp.problemText }}</strong></div>
          <div v-if="diag.pnp.busReportedName">Bus Hardware Name: <strong style="color:var(--text-main);">{{ diag.pnp.busReportedName }}</strong></div>
          <div v-if="diag.pnp.driverProvider || diag.pnp.driverVersion">Driver: <strong style="color:var(--text-main);">{{ diag.pnp.driverProvider }} {{ diag.pnp.driverVersion }}</strong> {{ diag.pnp.driverDate ? `(${diag.pnp.driverDate})` : '' }}</div>
          <div v-if="diag.pnp.service || diag.pnp.driverInf">Kernel Service / INF: <code>{{ diag.pnp.service || '—' }}</code> ({{ diag.pnp.driverInf || 'inbox' }})</div>
          <div v-if="diag.pnp.location">Bus Location: <code>{{ diag.pnp.location }}</code></div>
          <div v-if="diag.pnp.instanceId" style="grid-column: 1 / -1;">PnP Instance ID: <code>{{ diag.pnp.instanceId }}</code></div>
        </div>

        <div v-if="diag.recentEvents?.length" style="border-top:1px solid var(--border-subtle);padding-top:6px;">
          <div style="font-size:11.5px;font-weight:700;color:var(--text-main);margin-bottom:4px;">Recent Windows Kernel-PnP Event History</div>
          <div v-for="(ev, i) in diag.recentEvents" :key="i" style="font-size:11px;color:var(--text-muted);margin-bottom:2px;">
            <code>[{{ ev.time }}]</code> <span class="badge badge-teal" style="padding:0 5px;">Event {{ ev.eventId }}</span> {{ ev.summary }}
          </div>
        </div>
      </div>
    </template>

    <!-- ================================================================ -->
    <!-- TAB 4: PROFILE, NICKNAME, ROLE & HISTORY MANAGEMENT              -->
    <!-- ================================================================ -->
    <template v-else-if="activeTab === 'profile'">
      <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:8px;">
        <label style="font-size:11.5px;color:var(--text-muted);">
          Custom Nickname
          <input type="text" class="input" v-model="editDraft.nickname" style="width:100%;margin-top:3px;" placeholder="e.g. Living Room TV, Wife Headset" />
        </label>
        <label style="font-size:11.5px;color:var(--text-muted);">
          Assigned Role
          <input type="text" class="input" v-model="editDraft.role" style="width:100%;margin-top:3px;" placeholder="e.g. P1 Headset, Main Desk OLED" />
        </label>
        <label v-if="device.category === 'display'" style="font-size:11.5px;color:var(--text-muted);">
          Saved HDR Peak Brightness (Nits)
          <input type="number" min="200" max="4000" step="50" class="input" v-model.number="editDraft.savedPeakNits" style="width:100%;margin-top:3px;" placeholder="e.g. 800 or 1000" />
        </label>
        <label v-if="device.category === 'audio'" style="font-size:11.5px;color:var(--text-muted);">
          Saved Default Volume (%)
          <input type="number" min="0" max="100" step="1" class="input" v-model.number="editDraft.savedVolumePct" style="width:100%;margin-top:3px;" placeholder="e.g. 65" />
        </label>
      </div>
      <label style="font-size:11.5px;color:var(--text-muted);">
        Notes
        <input type="text" class="input" v-model="editDraft.notes" style="width:100%;margin-top:3px;" placeholder="Calibration notes, port used, EQ profile, battery type..." />
      </label>
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;font-size:11px;color:var(--text-dim);">
        <span>Hardware ID: <code>{{ device.hardwareId }}</code> • First seen: {{ device.firstSeen || '—' }} • Seen {{ device.timesSeen || 1 }}&times;</span>
        <div class="btn-row">
          <label style="display:inline-flex;align-items:center;gap:4px;font-size:11.5px;color:var(--text-muted);cursor:pointer;">
            <input type="checkbox" v-model="editDraft.hidden" /> Hide from list
          </label>
          <button class="btn btn-sm btn-teal" :disabled="actionBusy" @click="checkWebcamBluetoothHealth">Webcam &amp; Bluetooth Health</button>
          <button class="btn btn-sm btn-amber" :disabled="actionBusy" @click="clearMediaKeyLog">Clear Media Key Log</button>
          <button v-if="!device.isConnectedNow" class="btn btn-sm btn-rose" @click="forgetThisDevice"><BreezeIcon name="trash" :size="12" /> Forget</button>
          <button class="btn btn-sm btn-emerald" @click="saveProfilePrefs"><BreezeIcon name="save" :size="12" /> Save Profile</button>
        </div>
      </div>
    </template>
  </div>
</template>
