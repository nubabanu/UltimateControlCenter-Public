<script setup>
import { ref, computed, nextTick, onMounted, onUnmounted } from 'vue';
import { store, api, notify, sysToggle, switchTab } from '../stores/appStore';
import BreezeIcon from '../components/BreezeIcon.vue';
import DeviceWorkbenchPanel from '../components/DeviceWorkbenchPanel.vue';
import UniversalPeripheralStudioPanel from '../components/UniversalPeripheralStudioPanel.vue';
import { useViewPref } from '../utils/viewPrefs';
import { askConfirm } from '../composables/useConfirm';

const inputPanelOpen = ref(false);
const studioPanelOpen = ref(false);
const studioInitialTab = ref('sim');
const studioCardEl = ref(null);
const topInputCardEl = ref(null);
const focusControlsSeq = ref(0);
const inputBusy = ref(false);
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
const inputHasBackup = ref(false);
const vendorApps = ref([]);

const loading = ref(false);
const includeHidden = ref(false);
const includeGhosts = ref(false);
const search = useViewPref('devices', 'search', '');
const statusFilter = useViewPref('devices', 'statusFilter', 'all'); // all | connected | past
const categoryFilter = useViewPref('devices', 'categoryFilter', 'all'); // all | display | audio | controller | bluetooth | peripheral | system
const summary = ref(null);
const activeScreens = ref([]);
const devices = ref([]);
const scannedAt = ref('');
const expandedId = ref(null);
const selectedDeviceIds = ref([]);
const bulkDevBusy = ref(false);
const webcamBtReport = ref(null);
const webcamBtBusy = ref(false);

async function probeWebcamBluetoothHealth() {
  webcamBtBusy.value = true;
  try {
    const r = await api('/api/devices/webcam-bluetooth');
    webcamBtReport.value = r;
    notify(r?.summary || r?.message || 'Probed Webcam & Bluetooth Radio Health!', r?.ok === false);
  } catch (err) {
    notify(`Webcam & Bluetooth check failed: ${err?.message || err}`, true);
  } finally {
    webcamBtBusy.value = false;
  }
}

async function clearMediaKeyLogFromDevices() {
  try {
    const r = await api('/api/audio/keyboard-media/clear-log', {});
    notify(r?.message || 'Cleared Keyboard Media Key Log!', r?.ok === false);
  } catch (err) {
    notify(`Could not clear media key log: ${err?.message || err}`, true);
  }
}

function toggleDeviceSelect(id) {
  const idx = selectedDeviceIds.value.indexOf(id);
  if (idx >= 0) selectedDeviceIds.value.splice(idx, 1);
  else selectedDeviceIds.value.push(id);
}

function selectAllVisibleDevices() {
  selectedDeviceIds.value = filteredDevices.value.map(d => d.id);
}

async function runBulkDeviceAction(action) {
  if ((action === 'forget_all_disconnected' || action === 'reset_all_custom_profiles') && !(await askConfirm(`Run '${action.replace(/_/g, ' ')}'?`, 'Confirm Bulk Device Action'))) return;
  bulkDevBusy.value = true;
  try {
    const r = await api('/api/devices/bulk', { action, ids: selectedDeviceIds.value });
    notify(r?.message || 'Bulk device action finished.', !r?.ok);
    selectedDeviceIds.value = [];
    await loadDevices(false);
  } finally { bulkDevBusy.value = false; }
}

function exportAllDevicesJson() {
  const blob = new Blob([JSON.stringify({ scannedAt: scannedAt.value, summary: summary.value, devices: devices.value }, null, 2)], { type: 'application/json' });
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = `ucc-devices-${new Date().toISOString().slice(0, 10)}.json`;
  a.click();
  URL.revokeObjectURL(a.href);
  notify(`Exported ${devices.value.length} device records as JSON!`);
}

const CATEGORY_TABS = [
  { id: 'all', label: 'All' },
  { id: 'display', label: 'Monitors & TVs' },
  { id: 'audio', label: 'Audio & Mics' },
  { id: 'controller', label: 'Controllers & Wheels' },
  { id: 'bluetooth', label: 'Bluetooth' },
  { id: 'peripheral', label: 'Keyboards, Mice & USB' },
  { id: 'system', label: 'GPU / Drives / Net' }
];

function onLiveRefreshDevices() {
  if (!loading.value) loadDevices(false);
}

onMounted(() => {
  window.addEventListener('ucc-refresh-devices', onLiveRefreshDevices);
  loadDevices(false);
  loadInputSettings();
});

onUnmounted(() => {
  window.removeEventListener('ucc-refresh-devices', onLiveRefreshDevices);
});

async function loadInputSettings() {
  try {
    const r = await api('/api/devices/input');
    if (r?.ok) {
      inputCfg.value = { ...inputCfg.value, ...r.settings };
      inputHasBackup.value = !!r.hasBackup;
      vendorApps.value = r.vendorApps || [];
    }
  } catch {}
}

async function applyInputSettings() {
  inputBusy.value = true;
  try {
    const r = await api('/api/devices/input/apply', inputCfg.value);
    if (r?.ok) {
      inputCfg.value = { ...inputCfg.value, ...r.settings };
      inputHasBackup.value = !!r.hasBackup;
    }
    notify(r?.message || 'Failed to apply input settings.', !r?.ok);
  } catch (err) {
    notify(err?.message || 'Failed to apply input settings.', true);
  } finally {
    inputBusy.value = false;
  }
}

async function applyInputPreset(preset) {
  inputBusy.value = true;
  try {
    const r = await api('/api/devices/input/preset', { preset });
    if (r?.ok) {
      inputCfg.value = { ...inputCfg.value, ...r.settings };
      inputHasBackup.value = !!r.hasBackup;
    }
    notify(r?.message || 'Preset failed.', !r?.ok);
  } catch (err) {
    notify(err?.message || 'Preset failed.', true);
  } finally {
    inputBusy.value = false;
  }
}

async function restoreInputBackup() {
  inputBusy.value = true;
  try {
    const r = await api('/api/devices/input/restore', {});
    if (r?.ok) inputCfg.value = { ...inputCfg.value, ...r.settings };
    notify(r?.message || 'Restore failed.', !r?.ok);
  } catch (err) {
    notify(err?.message || 'Restore failed.', true);
  } finally {
    inputBusy.value = false;
  }
}

async function launchVendor(id) {
  const r = await api('/api/devices/input/launch-vendor', { id });
  notify(r.message, !r.ok);
}

async function openInputCpl(target) {
  const r = await api('/api/devices/input/open-cpl', { target });
  notify(r.message, !r.ok);
}

async function loadDevices(rescan = false) {
  loading.value = true;
  try {
    const r = await api(`/api/devices/all?rescan=${rescan ? '1' : '0'}&includeHidden=${includeHidden.value ? '1' : '0'}&includeGhosts=${includeGhosts.value ? '1' : '0'}`);
    if (r?.ok) {
      summary.value = r.summary;
      activeScreens.value = r.activeScreens || [];
      devices.value = r.devices || [];
      scannedAt.value = r.scannedAt || '';
    } else {
      notify(r?.message || 'Could not scan devices.', true);
    }
  } finally {
    loading.value = false;
  }
}

const devicesFilterCount = computed(() =>
  (search.value.trim() ? 1 : 0) +
  (statusFilter.value !== 'all' ? 1 : 0) +
  (categoryFilter.value !== 'all' ? 1 : 0) +
  (includeHidden.value ? 1 : 0) +
  (includeGhosts.value ? 1 : 0)
);

async function clearAllDeviceFilters() {
  const needsReload = includeHidden.value || includeGhosts.value;
  search.value = '';
  statusFilter.value = 'all';
  categoryFilter.value = 'all';
  includeHidden.value = false;
  includeGhosts.value = false;
  if (needsReload) await loadDevices(false);
}

const filteredDevices = computed(() => {
  const q = search.value.trim().toLowerCase();
  return devices.value.filter(d => {
    if (statusFilter.value === 'connected' && !d.isConnectedNow) return false;
    if (statusFilter.value === 'past' && d.isConnectedNow) return false;
    if (categoryFilter.value !== 'all' && d.category !== categoryFilter.value) return false;
    if (!q) return true;
    const hay = `${d.nickname || ''} ${d.name || ''} ${d.manufacturer || ''} ${d.subType || ''} ${d.connection || ''} ${d.role || ''} ${d.notes || ''} ${d.hardwareId || ''}`.toLowerCase();
    return hay.includes(q);
  });
});

function categoryIcon(cat) {
  switch (cat) {
    case 'display': return 'monitor';
    case 'audio': return 'headphones';
    case 'controller': return 'gamepad';
    case 'bluetooth': return 'radio';
    case 'system': return 'cpu';
    default: return 'sliders';
  }
}

function toggleExpand(d) {
  expandedId.value = expandedId.value === d.id ? null : d.id;
}

function isMouseOrKeyboard(d) {
  return d?.subType === 'Mouse' || d?.subType === 'Keyboard';
}

function toggleTopInputPanel() {
  inputPanelOpen.value = !inputPanelOpen.value;
  if (inputPanelOpen.value) {
    nextTick(() => {
      topInputCardEl.value?.scrollIntoView?.({ behavior: 'smooth', block: 'nearest' });
    });
  }
}

function openPeripheralStudio(tabId) {
  if (studioPanelOpen.value && studioInitialTab.value === tabId) {
    studioPanelOpen.value = false;
    return;
  }
  studioInitialTab.value = tabId;
  studioPanelOpen.value = true;
  nextTick(() => {
    studioCardEl.value?.scrollIntoView?.({ behavior: 'smooth', block: 'nearest' });
  });
}

function openInlineInputTuning(d, ev) {
  expandedId.value = d.id;
  focusControlsSeq.value++;
  const cardEl = ev?.currentTarget?.closest?.('.card');
  nextTick(() => {
    cardEl?.scrollIntoView?.({ behavior: 'smooth', block: 'nearest' });
  });
}

function onInlineInputUpdated(r) {
  if (r?.settings) inputCfg.value = { ...inputCfg.value, ...r.settings };
  if (typeof r?.hasBackup === 'boolean') inputHasBackup.value = r.hasBackup;
}

async function switchTopology(mode, extra = {}) {
  const r = await api('/api/devices/display-mode', { mode, ...extra });
  if (r?.ok && String(r.mode || '').toLowerCase() === 'desk') {
    if (store.tvMode && store.dash?.profile?.autoCloseTvConsoleOnDeskSwitch !== false) {
      store.tvMode = false;
    }
    store.layoutPopoverOpen = false;
  }
  notify(r.message, !r.ok);
  setTimeout(() => loadDevices(true), 850);
}

async function openWinSettings(target) {
  const r = await api('/api/devices/open-settings', { target });
  notify(r.message, !r.ok);
}

async function setAudioVol(d, volumePct, mute = null) {
  if (!d.endpointId) return;
  const r = await api('/api/audio/volume', {
    id: d.endpointId,
    volumePct,
    mute,
    isCapture: !!d.isCapture
  });
  if (!r?.ok) notify(r?.message || 'Volume update failed', true);
  else {
    if (volumePct !== null) d.volumePct = volumePct;
    if (mute !== null) d.muted = mute;
  }
}

async function setDefaultAudio(d, scope) {
  if (!d.endpointId) return;
  const r = await api('/api/audio/default-device', { id: d.endpointId, scope });
  notify(r.message, !r.ok);
  if (r.ok) await loadDevices(true);
}

async function testAudio(d) {
  if (!d.endpointId) return;
  const r = await api('/api/audio/test-device', { id: d.endpointId });
  notify(r.message, !r.ok);
}

function catCount(id) {
  const s = summary.value;
  if (!s) return 0;
  if (id === 'all') return s.total;
  if (id === 'display') return s.displays;
  if (id === 'audio') return s.audio;
  if (id === 'controller') return s.controllers;
  if (id === 'bluetooth') return s.bluetooth;
  if (id === 'peripheral') return s.peripherals;
  if (id === 'system') return s.system;
  return 0;
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">All Connected &amp; Past Devices — Complete Hardware Hub</h1>
        <p class="section-desc">Every monitor, TV, audio output, mic, controller, wheel, Bluetooth pairing, keyboard, mouse, GPU, drive, and adapter Windows has seen — live &amp; historical.</p>
      </div>
      <div class="btn-row">
        <button class="btn btn-gold" @click="openPeripheralStudio('sim')">
          <BreezeIcon name="gamepad" :size="13" /> Sim-Rig, Wheels &amp; HidHide
        </button>
        <button class="btn btn-teal" @click="openPeripheralStudio('ddc')">
          <BreezeIcon name="monitor" :size="13" /> DDC/CI &amp; RGB
        </button>
        <button class="btn btn-purple" @click="toggleTopInputPanel">
          <BreezeIcon name="sliders" :size="13" /> {{ inputPanelOpen ? 'Hide' : 'Mouse & Keyboard' }} Tuning
        </button>
        <button class="btn btn-sm btn-teal" :disabled="webcamBtBusy" @click="probeWebcamBluetoothHealth">
          <BreezeIcon name="radio" :size="13" /> {{ webcamBtBusy ? 'Checking…' : 'Webcam & Bluetooth Health' }}
        </button>
        <button class="btn btn-sm btn-amber" @click="clearMediaKeyLogFromDevices">
          Clear Media Key Log
        </button>
        <button class="btn btn-cyan" :disabled="loading" @click="loadDevices(true)">
          <BreezeIcon name="refresh" :size="13" /> {{ loading ? 'Scanning...' : 'Rescan Windows' }}
        </button>
        <button class="btn btn-cyan" @click="openWinSettings('devmgmt')">Device Manager</button>
        <button class="btn btn-cyan" @click="openWinSettings('joy')">Game Controllers</button>
      </div>
    </div>

    <!-- Universal Peripherals, Sim-Rig (Wheels/Pedals/Shifters), HidHide, DDC/CI, RGB & Webcam/BT Studio -->
    <div v-if="webcamBtReport" class="card accent-teal" style="margin-bottom:12px;padding:10px 14px;">
      <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;font-size:12px;">
          <strong>Webcam &amp; Bluetooth Health:</strong>
          <span class="badge" :class="webcamBtReport.ok !== false ? 'badge-emerald' : 'badge-amber'">
            {{ webcamBtReport.summary || webcamBtReport.message || 'Inspected' }}
          </span>
          <span v-if="webcamBtReport.bluetoothAdapter" class="badge badge-cyan">BT: {{ webcamBtReport.bluetoothAdapter }}</span>
          <span v-if="webcamBtReport.webcams?.length != null" class="badge badge-indigo">Webcams: {{ webcamBtReport.webcams.length }}</span>
        </div>
        <button class="btn btn-sm btn-rose" @click="webcamBtReport = null"><BreezeIcon name="x" :size="12" /></button>
      </div>
    </div>

    <div v-if="studioPanelOpen" ref="studioCardEl">
      <UniversalPeripheralStudioPanel :initial-tab="studioInitialTab" @close="studioPanelOpen = false" />
    </div>

    <!-- Live Windows Mouse & Keyboard Tuning Panel (100% Real, Reversible) -->
    <div v-if="inputPanelOpen" ref="topInputCardEl" class="card accent-cyan" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Mouse &amp; Keyboard Live Windows Tuning (Instant, Reversible)</span>
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" :disabled="inputBusy" @click="applyInputPreset('esports')">Esports 1:1 Preset</button>
          <button class="btn btn-sm btn-amber" :disabled="inputBusy" @click="applyInputPreset('windows_default')">Windows Defaults</button>
          <button v-if="inputHasBackup" class="btn btn-sm btn-amber" :disabled="inputBusy" @click="restoreInputBackup"><BreezeIcon name="undo" :size="12" /> Restore Backup</button>
          <button class="btn btn-sm btn-emerald" :disabled="inputBusy" @click="applyInputSettings"><BreezeIcon name="save" :size="12" /> Apply Live</button>
        </div>
      </div>

      <div class="grid-2" style="margin-bottom:10px;">
        <div>
          <div style="font-size:12px;font-weight:700;color:var(--text-cyan);margin-bottom:6px;">Mouse Settings</div>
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

        <div>
          <div style="font-size:12px;font-weight:700;color:var(--text-purple);margin-bottom:6px;">Keyboard Settings</div>
          <div class="slider-group">
            <div class="slider-head"><span>Repeat Delay (0 = Shortest 250ms)</span><span>{{ inputCfg.keyboardDelay }} / 3</span></div>
            <input type="range" min="0" max="3" style="width:100%;" v-model.number="inputCfg.keyboardDelay" />
          </div>
          <div class="slider-group">
            <div class="slider-head"><span>Repeat Rate (31 = Fastest)</span><span>{{ inputCfg.keyboardSpeed }} / 31</span></div>
            <input type="range" min="0" max="31" style="width:100%;" v-model.number="inputCfg.keyboardSpeed" />
          </div>
          <div class="slider-group">
            <div class="slider-head"><span>Cursor Blink Rate</span><span>{{ inputCfg.cursorBlinkMs }} ms</span></div>
            <input type="range" min="200" max="1200" step="20" style="width:100%;" v-model.number="inputCfg.cursorBlinkMs" />
          </div>
          <div class="setting-row">
            <div><div class="setting-label">5× Shift Sticky Keys Popup Hotkey</div><div class="setting-hint">Recommended OFF to prevent accidental popups mid-game</div></div>
            <label class="switch"><input type="checkbox" v-model="inputCfg.stickyKeysHotkey" /><span class="slider-tog"></span></label>
          </div>
          <div class="setting-row">
            <div><div class="setting-label">8s Right-Shift Filter Keys Popup</div></div>
            <label class="switch"><input type="checkbox" v-model="inputCfg.filterKeysHotkey" /><span class="slider-tog"></span></label>
          </div>
          <div class="setting-row">
            <div><div class="setting-label">5s NumLock Toggle Keys Beep</div></div>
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

      <div style="border-top:1px solid var(--border-subtle);padding-top:9px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" @click="openInputCpl('mouse_cpl')">Classic Mouse (main.cpl)</button>
          <button class="btn btn-sm btn-cyan" @click="openInputCpl('keyboard_cpl')">Classic Keyboard</button>
          <button class="btn btn-sm btn-cyan" @click="openInputCpl('win_mouse')">Windows Mouse</button>
          <button class="btn btn-sm btn-cyan" @click="openInputCpl('win_keyboard')">Windows Keyboard</button>
          <button class="btn btn-sm btn-cyan" @click="openInputCpl('win_lighting')">Dynamic Lighting</button>
        </div>
        <div v-if="vendorApps.length" class="btn-row">
          <span style="font-size:11px;color:var(--text-dim);">DPI / Polling / RGB:</span>
          <button v-for="v in vendorApps" :key="v.id" class="btn btn-sm btn-gold" :title="v.description" @click="launchVendor(v.id)">
            {{ v.name }}
          </button>
        </div>
        <span v-else style="font-size:11px;color:var(--text-dim);">Hardware DPI/polling/macros require vendor app (Synapse, G HUB, Wootility, OpenRGB) — none detected.</span>
      </div>
    </div>

    <!-- Live Summary & 1-Click Display Topology Switcher -->
    <div class="grid-2" style="margin-bottom:14px;">
      <div class="card accent-cyan">
        <div class="card-title">
          <span>Active Display Topology</span>
          <span class="badge badge-cyan">{{ activeScreens.length }} active screen(s)</span>
        </div>
        <div v-if="activeScreens.length" style="display:flex;flex-wrap:wrap;gap:6px;margin-bottom:10px;">
          <div v-for="sc in activeScreens" :key="sc.deviceName" class="badge" :class="sc.isPrimary ? 'badge-emerald' : 'badge-cyan'" style="padding:4px 8px;font-size:11.5px;">
            {{ sc.isPrimary ? 'PRIMARY' : 'EXTENDED' }} • {{ sc.width }}×{{ sc.height }} @ {{ sc.hz }}Hz ({{ sc.deviceName }})
          </div>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" @click="sysToggle('switchDisplay', { mode: 'Toggle' })"><BreezeIcon name="monitor" :size="12" /> Smart Toggle (Ctrl+Alt+T)</button>
          <button class="btn btn-sm btn-gold" @click="switchTab('tab-displays')">Open Displays, Topology &amp; TV Controls →</button>
        </div>
      </div>

      <div class="card accent-emerald">
        <div class="card-title">
          <span>Device History Summary</span>
          <span v-if="scannedAt" class="badge badge-teal">Scanned {{ scannedAt }}</span>
        </div>
        <div v-if="summary" style="display:grid;grid-template-columns:repeat(3,1fr);gap:8px;margin-top:4px;">
          <div class="stat-tile" style="padding:8px 10px;">
            <div class="stat-num" style="font-size:19px;">{{ summary.connectedNow }}</div>
            <div class="stat-lbl">Connected Now</div>
          </div>
          <div class="stat-tile" style="padding:8px 10px;">
            <div class="stat-num" style="font-size:19px;">{{ summary.pastOrDisconnected }}</div>
            <div class="stat-lbl">Past / Disconnected</div>
          </div>
          <div class="stat-tile" style="padding:8px 10px;">
            <div class="stat-num" style="font-size:19px;">{{ summary.total }}</div>
            <div class="stat-lbl">Total Remembered</div>
          </div>
        </div>
        <div class="btn-row" style="margin-top:9px;">
          <button class="btn btn-sm btn-cyan" @click="openWinSettings('display')">Windows Display</button>
          <button class="btn btn-sm btn-cyan" @click="openWinSettings('sound')">Windows Sound</button>
          <button class="btn btn-sm btn-cyan" @click="openWinSettings('bluetooth')">Windows Bluetooth</button>
        </div>
      </div>
    </div>

    <!-- Filters -->
    <div class="toolbar">
      <input type="text" class="input" v-model="search" placeholder="Search any device by name, nickname, manufacturer, role, notes, or VID/PID..." />
      <button class="chip" :class="{ active: statusFilter === 'all' }" @click="statusFilter = 'all'">All ({{ summary?.total || 0 }})</button>
      <button class="chip emerald" :class="{ active: statusFilter === 'connected' }" @click="statusFilter = 'connected'">Connected ({{ summary?.connectedNow || 0 }})</button>
      <button class="chip gold" :class="{ active: statusFilter === 'past' }" @click="statusFilter = 'past'">Past / Unplugged ({{ summary?.pastOrDisconnected || 0 }})</button>
      <button class="chip" :class="{ active: includeHidden }" @click="includeHidden = !includeHidden; loadDevices(false)">
        {{ includeHidden ? 'Showing Hidden' : 'Show Hidden' }}
      </button>
      <button v-if="summary?.rawGhostsHidden > 0" class="chip" :class="{ active: includeGhosts }" @click="includeGhosts = !includeGhosts; loadDevices(false)" title="Toggle Windows internal AUX jacks, duplicate HDMI IDs, and virtual QoS/WFP network miniports">
        {{ includeGhosts ? `Showing Ghosts (${summary.rawGhostsHidden})` : `Raw Ghosts (${summary.rawGhostsHidden})` }}
      </button>
      <button
        class="btn btn-sm btn-amber"
        :class="devicesFilterCount > 0 ? 'tab-active' : 'tab-idle'"
        :disabled="devicesFilterCount === 0"
        title="Reset device search, status, category, hidden &amp; ghost filters"
        @click="clearAllDeviceFilters"
      >
        <BreezeIcon name="x" :size="11" /> Clear All Filters{{ devicesFilterCount > 0 ? ` (${devicesFilterCount})` : '' }}
      </button>
    </div>

    <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;">
      <button v-for="c in CATEGORY_TABS" :key="c.id" class="chip" :class="{ active: categoryFilter === c.id }" @click="categoryFilter = c.id">
        {{ c.label }} ({{ catCount(c.id) }})
      </button>
    </div>

    <!-- Bulk Two-Way Operations Bar (mirrors every per-device action!) -->
    <div class="card accent-indigo" style="padding:8px 12px;margin-bottom:12px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
      <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
        <span style="font-size:11.5px;font-weight:700;">Bulk Devices ({{ selectedDeviceIds.length }} selected):</span>
        <button class="btn btn-sm btn-cyan" @click="selectAllVisibleDevices">Select Visible ({{ filteredDevices.length }})</button>
        <button v-if="selectedDeviceIds.length" class="btn btn-sm btn-amber" @click="selectedDeviceIds = []">Clear</button>
        <button v-if="selectedDeviceIds.length" class="btn btn-sm btn-amber" :disabled="bulkDevBusy" @click="runBulkDeviceAction('hide_selected')">Hide Selected</button>
        <button v-if="selectedDeviceIds.length" class="btn btn-sm btn-emerald" :disabled="bulkDevBusy" @click="runBulkDeviceAction('unhide_selected')">Unhide Selected</button>
        <button v-if="selectedDeviceIds.length" class="btn btn-sm btn-rose" :disabled="bulkDevBusy" @click="runBulkDeviceAction('forget_selected')">Forget Selected</button>
      </div>
      <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
        <button class="btn btn-sm btn-emerald" :disabled="bulkDevBusy" @click="runBulkDeviceAction('unhide_all')">Unhide All</button>
        <button class="btn btn-sm btn-rose" :disabled="bulkDevBusy" @click="runBulkDeviceAction('forget_all_disconnected')">Forget All Past</button>
        <button class="btn btn-sm btn-amber" :disabled="bulkDevBusy" @click="runBulkDeviceAction('reset_all_custom_profiles')">Reset Custom Labels</button>
        <button class="btn btn-sm btn-purple" @click="exportAllDevicesJson">Export All JSON</button>
      </div>
    </div>

    <!-- Device Cards List -->
    <div style="display:flex;flex-direction:column;gap:8px;">
      <div
        v-for="d in filteredDevices"
        :key="d.id"
        class="card"
        :class="d.category === 'display' ? 'accent-gold' : d.category === 'audio' ? 'accent-teal' : d.category === 'controller' ? 'accent-pink' : d.category === 'input' ? 'accent-indigo' : 'accent-copper'"
        style="padding:11px 14px;"
        :style="d.isConnectedNow ? 'border-left:3px solid var(--emerald);' : 'border-left:3px solid var(--border-glow);opacity:0.9;'"
      >
        <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap;">
          <div style="display:flex;align-items:center;gap:10px;min-width:0;flex:1;">
            <input type="checkbox" :checked="selectedDeviceIds.includes(d.id)" @change="toggleDeviceSelect(d.id)" style="cursor:pointer;" title="Select for bulk action" />
            <span class="hero-icon-chip" style="width:30px;height:30px;">
              <BreezeIcon :name="categoryIcon(d.category) === 'radio' ? 'globe' : categoryIcon(d.category)" :size="15" />
            </span>
            <div style="min-width:0;">
              <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                <strong style="font-size:13.2px;color:var(--text-main);">{{ d.nickname || d.name }}</strong>
                <span v-if="d.nickname" style="font-size:11px;color:var(--text-dim);">({{ d.name }})</span>
                <span class="badge" :class="d.isConnectedNow ? 'badge-emerald' : 'badge-gold'">{{ d.stateLabel }}</span>
                <span class="badge badge-teal">{{ d.subType }}</span>
                <span v-if="d.isDefault" class="badge badge-cyan">Default</span>
                <span v-if="d.isDefaultComms" class="badge badge-purple">Comms</span>
                <span v-if="d.isPrimary" class="badge badge-emerald">Primary</span>
                <span v-if="d.role" class="badge badge-cyan">{{ d.role }}</span>
              </div>
              <div style="font-size:11.2px;color:var(--text-muted);margin-top:2px;">
                {{ d.connection }}<template v-if="d.manufacturer"> • {{ d.manufacturer }}</template><template v-if="d.details"> • {{ d.details }}</template> • Last seen: {{ d.lastSeen || '—' }}
              </div>
            </div>
          </div>

          <div class="btn-row">
            <!-- Quick live audio controls right on active audio devices -->
            <template v-if="d.category === 'audio' && d.isConnectedNow && d.volumePct !== null">
              <input type="range" min="0" max="100" :value="d.volumePct" style="width:86px;" @change="setAudioVol(d, Number($event.target.value), null)" />
              <span style="font-size:11px;min-width:30px;text-align:right;font-variant-numeric:tabular-nums;">{{ d.volumePct }}%</span>
              <button class="btn btn-sm btn-rose" :class="(d.muted) ? 'tab-active' : 'tab-idle'" @click="setAudioVol(d, null, !d.muted)" :title="d.muted ? 'Unmute Audio Output' : 'Mute Audio Output'">
                <BreezeIcon :name="d.muted ? 'volume-x' : 'volume-2'" :size="12" />
              </button>
              <button class="btn btn-sm btn-teal" title="Set as Default Device" @click="setDefaultAudio(d, 'all')">Default</button>
              <button v-if="!d.isCapture" class="btn btn-sm btn-teal" title="Play Stereo Test Chime" @click="testAudio(d)"><BreezeIcon name="bell" :size="12" /></button>
            </template>

            <button
              v-if="isMouseOrKeyboard(d) && d.isConnectedNow"
              class="btn btn-sm btn-purple"
              title="Open inline Windows OS Mouse / Keyboard Tuning right inside this device card"
              @click="openInlineInputTuning(d, $event)"
            >
              <BreezeIcon name="sliders" :size="12" /> OS Input Tuning
            </button>
            <button class="btn btn-sm" :class="expandedId === d.id ? 'btn-cyan' : 'btn-teal'" @click="toggleExpand(d)">
              <BreezeIcon name="settings" :size="12" /> {{ expandedId === d.id ? 'Close Workbench' : 'Control & Debug' }}
            </button>
          </div>
        </div>

        <!-- Full Per-Device Control, Live Hardware Debugger & PnP Troubleshooter Workbench -->
        <DeviceWorkbenchPanel
          v-if="expandedId === d.id"
          :device="d"
          :focus-controls-seq="focusControlsSeq"
          @input-updated="onInlineInputUpdated"
          @refresh="loadDevices(true)"
          @close="expandedId = null"
        />
      </div>

      <div v-if="!filteredDevices.length" class="card" style="padding:18px;color:var(--text-muted);">
        No devices match your current search or filter. Click <strong>Rescan Windows</strong> to refresh the ledger.
      </div>
    </div>
  </section>
</template>
