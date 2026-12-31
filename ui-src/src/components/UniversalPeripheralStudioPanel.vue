<script setup>
import { ref, watch, onMounted, onUnmounted } from 'vue';
import { api, notify, switchTab } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  initialTab: { type: String, default: 'sim' } // sim | ddc | rgb | cam_bt
});
const emit = defineEmits(['close']);

const activeTab = ref(props.initialTab || 'sim');
const loading = ref(false);
const busy = ref(false);
const livePolling = ref(false);
let pollTimer = null;

const studio = ref(null);
const simLive = ref(null);
const ds4Status = ref(null);
const ds4Busy = ref(false);
const openRgbBusy = ref(false);
const ffbStrength = ref(25);
const feedback = ref(null); // { ok, text }

// DDC/CI editable sliders per monitor index
const ddcDrafts = ref({}); // { [index]: { brightness, contrast, input } }

// RGB controls
const rgbHex = ref('#38BDF8');
const rgbBrightness = ref(45);
const rgbMode = ref('Static');
const rgbTargetDeviceIndex = ref(-1); // -1 = All Devices, >=0 = individual OpenRGB device index

async function applyAllDdc(feature, value) {
  busy.value = true;
  try {
    const r = await api('/api/devices/ddc/set-all', { feature, value: String(value) });
    feedback.value = { ok: !!r?.ok, text: r?.message || 'Synced all monitors.' };
    notify(r?.message || 'Synced all monitors.', !r?.ok);
    if (r?.ok) await loadStudio();
  } finally { busy.value = false; }
}

const RGB_SWATCHES = [
  { label: 'Cyber Cyan', hex: '#38BDF8', cls: 'btn-cyan' },
  { label: 'OLED Amber', hex: '#E07828', cls: 'btn-amber' },
  { label: 'Emerald', hex: '#10B981', cls: 'btn-emerald' },
  { label: 'Crimson', hex: '#F43F5E', cls: 'btn-rose' },
  { label: 'Pure White', hex: '#FFFFFF', cls: 'btn-teal' }
];

const DDC_INPUTS = [
  { id: 'dp1', label: 'DisplayPort 1' },
  { id: 'dp2', label: 'DisplayPort 2' },
  { id: 'hdmi1', label: 'HDMI 1' },
  { id: 'hdmi2', label: 'HDMI 2' },
  { id: 'usbc', label: 'USB-C' }
];

watch(() => props.initialTab, (val) => {
  if (val) activeTab.value = val;
});

watch(activeTab, () => {
  updatePollingState();
});

onMounted(async () => {
  await loadStudio();
  if (activeTab.value === 'sim') {
    livePolling.value = true;
    updatePollingState();
  }
});

onUnmounted(() => {
  if (pollTimer) clearInterval(pollTimer);
});

async function loadStudio() {
  loading.value = true;
  try {
    const [r, ds4] = await Promise.all([
      api('/api/devices/peripherals/studio'),
      api('/api/devices/ds4windows/status').catch(() => null)
    ]);
    if (r?.ok) {
      studio.value = r;
      simLive.value = r.simRig || null;
      syncDdcDrafts(r.ddcMonitors?.monitors || []);
      if (r.rgb?.windowsDynamicLighting) {
        rgbHex.value = r.rgb.windowsDynamicLighting.hexColor || '#38BDF8';
        rgbBrightness.value = r.rgb.windowsDynamicLighting.brightness ?? 45;
      }
    }
    if (ds4?.ok) {
      ds4Status.value = ds4;
    }
  } finally {
    loading.value = false;
  }
}

async function startOpenRgbSdk() {
  if (openRgbBusy.value) return;
  openRgbBusy.value = true;
  try {
    const r = await api('/api/devices/openrgb/start-sdk', {});
    feedback.value = { ok: !!r?.ok, text: r?.message || 'Started OpenRGB :6742 SDK server.' };
    notify(r?.message || 'Started OpenRGB :6742 SDK server.', !r?.ok);
    await loadStudio();
  } finally {
    openRgbBusy.value = false;
  }
}

async function setOpenRgbDarkRoom(enabled) {
  if (openRgbBusy.value) return;
  openRgbBusy.value = true;
  try {
    const r = await api('/api/devices/openrgb/dark-room', { enabled });
    const fallbackMsg = enabled ? '0-Lux Cinema Dark-Room blackout active.' : 'Restored RGB lighting from Dark-Room snapshot.';
    feedback.value = { ok: !!r?.ok, text: r?.message || fallbackMsg };
    notify(r?.message || fallbackMsg, !r?.ok);
    await loadStudio();
  } finally {
    openRgbBusy.value = false;
  }
}

async function toggleDs4AutoSuspend() {
  if (ds4Busy.value) return;
  ds4Busy.value = true;
  try {
    const cur = !!ds4Status.value?.nativeDualSenseAutoSuspend?.enabled;
    const r = await api('/api/devices/ds4windows/action', {
      action: 'set_auto_suspend',
      autoSuspendForNativeDualSense: !cur
    });
    feedback.value = { ok: !!r?.ok, text: r?.message || 'Updated DS4Windows Native DualSense Auto-Pause.' };
    notify(r?.message || 'Updated DS4Windows Native DualSense Auto-Pause.', !r?.ok);
    if (r?.status) ds4Status.value = r.status;
    else {
      const fresh = await api('/api/devices/ds4windows/status').catch(() => null);
      if (fresh?.ok) ds4Status.value = fresh;
    }
  } finally {
    ds4Busy.value = false;
  }
}

async function switchDs4Profile(p) {
  if (!p || ds4Busy.value) return;
  ds4Busy.value = true;
  try {
    const r = await api('/api/devices/ds4windows/action', {
      action: 'switch_profile',
      slot: 0,
      profileName: p
    });
    feedback.value = { ok: !!r?.ok, text: r?.message || `Switched DS4Windows Slot #1 to '${p}'.` };
    notify(r?.message || `Switched DS4Windows Slot #1 to '${p}'.`, !r?.ok);
    if (r?.status) ds4Status.value = r.status;
    else {
      const fresh = await api('/api/devices/ds4windows/status').catch(() => null);
      if (fresh?.ok) ds4Status.value = fresh;
    }
  } finally {
    ds4Busy.value = false;
  }
}

function syncDdcDrafts(monitors) {
  const next = {};
  for (const m of monitors) {
    next[m.index] = {
      brightness: m.brightness ?? 50,
      contrast: m.contrast ?? 50
    };
  }
  ddcDrafts.value = next;
}

async function pollSimOnce() {
  try {
    const r = await api('/api/devices/sim-live');
    if (r?.ok) simLive.value = r;
  } catch {}
}

function updatePollingState() {
  if (pollTimer) {
    clearInterval(pollTimer);
    pollTimer = null;
  }
  if (livePolling.value && activeTab.value === 'sim') {
    pollSimOnce();
    pollTimer = setInterval(pollSimOnce, 300);
  }
}

function toggleLivePolling() {
  livePolling.value = !livePolling.value;
  updatePollingState();
}

async function runFfbTest() {
  busy.value = true;
  try {
    const r = await api('/api/devices/sim/ffb-test', { strengthPct: ffbStrength.value });
    feedback.value = { ok: !!r?.ok, text: r?.message || 'FFB probe finished.' };
    notify(r?.message || 'FFB probe finished.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function launchSimTool(id) {
  const r = await api('/api/devices/sim/launch-tool', { id });
  feedback.value = { ok: !!r?.ok, text: r?.message || id };
  notify(r?.message || id, !r?.ok);
}

async function runHidHide(action, targetPath = '') {
  busy.value = true;
  try {
    const r = await api('/api/devices/hidhide/action', { action, targetPath });
    feedback.value = { ok: !!r?.ok, text: r?.message || action };
    notify(r?.message || action, !r?.ok);
    await loadStudio();
  } finally {
    busy.value = false;
  }
}

async function applyDdc(monitorIndex, feature, value) {
  busy.value = true;
  try {
    const r = await api('/api/devices/ddc/set', { monitorIndex, feature, value: String(value) });
    feedback.value = { ok: !!r?.ok, text: r?.message || 'DDC/CI updated.' };
    notify(r?.message || 'DDC/CI updated.', !r?.ok);
    if (r?.ok) {
      const fresh = await api('/api/devices/ddc');
      if (fresh?.ok && studio.value) {
        studio.value.ddcMonitors = fresh;
        syncDdcDrafts(fresh.monitors || []);
      }
    }
  } finally {
    busy.value = false;
  }
}

async function applyRgb(action, overrides = {}) {
  busy.value = true;
  try {
    const payload = {
      action,
      hexColor: overrides.hexColor ?? rgbHex.value,
      brightness: overrides.brightness ?? rgbBrightness.value,
      mode: overrides.mode ?? rgbMode.value,
      profileName: overrides.profileName ?? '',
      deviceIndex: overrides.deviceIndex ?? rgbTargetDeviceIndex.value
    };
    if (overrides.hexColor) rgbHex.value = overrides.hexColor;
    const r = await api('/api/devices/rgb/apply', payload);
    feedback.value = { ok: !!r?.ok, text: r?.message || 'RGB updated.' };
    notify(r?.message || 'RGB updated.', !r?.ok);
    if (r?.ok) {
      const fresh = await api('/api/devices/rgb');
      if (fresh?.ok && studio.value) studio.value.rgb = fresh;
    }
  } finally {
    busy.value = false;
  }
}

async function toggleLayoutGuard(disableAltShift) {
  busy.value = true;
  try {
    const r = await api('/api/devices/keyboard-layout/guard', { disableAltShiftHijack: disableAltShift });
    feedback.value = { ok: !!r?.ok, text: r?.message || 'Updated keyboard layout guard.' };
    notify(r?.message || 'Updated keyboard layout guard.', !r?.ok);
    if (r?.ok) {
      const fresh = await api('/api/devices/keyboard-layout');
      if (fresh?.ok && studio.value) studio.value.keyboardLayoutGuard = fresh;
    }
  } finally {
    busy.value = false;
  }
}

async function openWinSettings(target) {
  const r = await api('/api/devices/open-settings', { target });
  notify(r?.message || target, !r?.ok);
}

function steeringBarLeft(val) {
  const clamped = Math.max(-100, Math.min(100, Number(val || 0)));
  return clamped < 0 ? `${50 + clamped / 2}%` : '50%';
}

function steeringBarWidth(val) {
  const clamped = Math.max(-100, Math.min(100, Number(val || 0)));
  return `${Math.abs(clamped) / 2}%`;
}
</script>

<template>
  <div class="card accent-purple" style="margin-bottom:14px;">
    <div class="card-title" style="margin-bottom:8px;">
      <span>
        <BreezeIcon name="sliders" :size="14" />
        Universal Peripherals, Sim-Rig, HidHide, DDC/CI &amp; RGB Studio
      </span>
      <div class="btn-row" style="gap:6px;">
        <button class="btn btn-sm btn-cyan" :disabled="loading" @click="loadStudio">
          <BreezeIcon name="refresh" :size="12" /> {{ loading ? 'Probing...' : 'Refresh All' }}
        </button>
        <button class="btn btn-sm btn-rose" @click="emit('close')">
          <BreezeIcon name="x" :size="12" /> Close
        </button>
      </div>
    </div>

    <div class="card-sub" style="margin-bottom:10px;">
      Direct 1-click controls for humans (and mirrored for AI Copilot) across racing wheels, pedals, shifters, DualSense/Switch/Xbox controllers, HidHide cloaking, any-brand DDC/CI monitors, OpenRGB + Dynamic Lighting, keyboard layout guard, webcam locks &amp; Bluetooth batteries.
    </div>

    <!-- Sub-Studio Tabs -->
    <div class="btn-row" style="gap:6px;margin-bottom:12px;flex-wrap:wrap;">
      <button class="chip" :class="{ active: activeTab === 'sim' }" @click="activeTab = 'sim'">
        <BreezeIcon name="gamepad" :size="13" /> Sim-Rig, Wheels, Pedals, Shifters &amp; HidHide
        <span v-if="simLive?.count > 0" class="badge badge-emerald" style="margin-left:5px;padding:0 5px;">{{ simLive.count }}</span>
      </button>
      <button class="chip" :class="{ active: activeTab === 'ddc' }" @click="activeTab = 'ddc'">
        <BreezeIcon name="monitor" :size="13" /> Universal Monitor DDC/CI
        <span v-if="studio?.ddcMonitors?.count > 0" class="badge badge-cyan" style="margin-left:5px;padding:0 5px;">{{ studio.ddcMonitors.count }}</span>
      </button>
      <button class="chip" :class="{ active: activeTab === 'rgb' }" @click="activeTab = 'rgb'">
        <BreezeIcon name="sparkles" :size="13" /> Cross-Brand RGB &amp; Keyboard Guard
      </button>
      <button class="chip" :class="{ active: activeTab === 'cam_bt' }" @click="activeTab = 'cam_bt'">
        <BreezeIcon name="eye" :size="13" /> Webcam Locks &amp; Bluetooth Batteries
        <span v-if="studio?.webcamAndBluetooth?.webcam?.isCameraLockedNow" class="badge badge-rose" style="margin-left:5px;padding:0 5px;">CAM IN USE</span>
      </button>
    </div>

    <!-- Action Feedback Banner -->
    <div
      v-if="feedback"
      class="explain-box"
      :style="{ margin: '0 0 10px 0', borderColor: feedback.ok ? 'var(--emerald)' : 'var(--rose)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '8px' }"
    >
      <span :style="{ color: feedback.ok ? 'var(--text-emerald)' : 'var(--text-rose)', fontSize: '12px' }">{{ feedback.text }}</span>
      <button class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="feedback = null"><BreezeIcon name="x" :size="11" /></button>
    </div>

    <!-- ================================================================ -->
    <!-- TAB 1: SIM-RIG (WHEELS, PEDALS, SHIFTERS), DINPUT & HIDHIDE      -->
    <!-- ================================================================ -->
    <div v-if="activeTab === 'sim'" style="display:flex;flex-direction:column;gap:12px;">
      <!-- Live 16-Slot Multi-Axis Monitor -->
      <div style="padding:11px 13px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
          <div>
            <strong style="font-size:12.8px;color:var(--text-cyan);">Live 16-Slot Wheel, Pedals, Shifter, HOTAS &amp; DirectInput Monitor</strong>
            <div style="font-size:11.3px;color:var(--text-muted);">
              Preferred Windows Controller: <strong>{{ simLive?.preferredDirectInput || 'Windows Automatic' }}</strong>
            </div>
          </div>
          <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
            <button class="btn btn-sm" :class="livePolling ? 'btn-emerald' : 'btn-cyan'" @click="toggleLivePolling">
              <BreezeIcon :name="livePolling ? 'pause' : 'play'" :size="12" /> {{ livePolling ? 'Live Polling (300ms ON)' : 'Start Live Axis Monitor' }}
            </button>
            <button class="btn btn-sm btn-teal" @click="pollSimOnce"><BreezeIcon name="refresh" :size="12" /> Poll Once</button>
          </div>
        </div>

        <div v-if="simLive?.devices?.length" style="display:flex;flex-direction:column;gap:8px;">
          <div
            v-for="dev in simLive.devices"
            :key="dev.slot"
            style="padding:9px 11px;border-radius:7px;background:var(--surface-card);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:6px;"
          >
            <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
              <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                <strong style="font-size:12.6px;color:var(--text-main);">Slot #{{ dev.slot + 1 }} — {{ dev.name }}</strong>
                <span class="badge badge-cyan">{{ dev.deviceClass }}</span>
                <span v-if="dev.vidPid" class="badge badge-teal">{{ dev.vidPid }}</span>
                <span v-if="dev.activeGear" class="badge badge-emerald" style="font-weight:800;">{{ dev.activeGear }}</span>
              </div>
              <span style="font-size:11px;color:var(--text-dim);">{{ dev.numAxes }} axes • {{ dev.numButtons }} buttons • POV: {{ dev.pov }}</span>
            </div>

            <!-- Centered Steering / X Axis Bar -->
            <div style="display:grid;grid-template-columns:130px 1fr 64px;align-items:center;gap:8px;font-size:11.3px;">
              <span style="color:var(--text-muted);">Steering / X-Axis</span>
              <div style="position:relative;height:10px;border-radius:5px;background:var(--surface-row);border:1px solid var(--border-subtle);overflow:hidden;">
                <div style="position:absolute;left:50%;top:0;bottom:0;width:1px;background:var(--text-dim);"></div>
                <div :style="{ position: 'absolute', top: 0, bottom: 0, left: steeringBarLeft(dev.steeringOrXPct), width: steeringBarWidth(dev.steeringOrXPct), background: 'var(--cyan)' }"></div>
              </div>
              <span style="text-align:right;font-variant-numeric:tabular-nums;">{{ dev.steeringOrXPct }}%</span>
            </div>

            <!-- Pedals / Extra Axes -->
            <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(160px,1fr));gap:6px;font-size:11.2px;">
              <div v-for="ax in [
                { lbl: 'Y (Gas / StickY)', pct: dev.yPedalPct, clr: 'var(--emerald)' },
                { lbl: 'Z (Brake / Z)', pct: dev.zAxisPct, clr: 'var(--rose)' },
                { lbl: 'R (Clutch / Rz)', pct: dev.rAxisPct, clr: 'var(--amber)' },
                { lbl: 'U (Slider 1)', pct: dev.uAxisPct, clr: 'var(--purple)' }
              ]" :key="ax.lbl">
                <div style="display:flex;justify-content:space-between;color:var(--text-muted);margin-bottom:2px;">
                  <span>{{ ax.lbl }}</span><span>{{ ax.pct }}%</span>
                </div>
                <div style="height:6px;border-radius:4px;background:var(--surface-row);overflow:hidden;">
                  <div :style="{ width: `${Math.max(0, Math.min(100, ax.pct))}%`, height: '100%', background: ax.clr }"></div>
                </div>
              </div>
            </div>

            <div style="font-size:11.2px;color:var(--text-muted);">
              Active Buttons / Gears:
              <strong style="color:var(--text-emerald);">{{ dev.pressedButtons?.length ? dev.pressedButtons.map(b => `Btn ${b}`).join(', ') : 'None (Neutral)' }}</strong>
            </div>
            <div v-if="dev.warning" style="font-size:11.2px;color:var(--text-amber);">{{ dev.warning }}</div>
          </div>
        </div>
        <div v-else style="font-size:11.8px;color:var(--text-muted);">
          No racing wheel, pedal set, shifter, HOTAS, or DirectInput controller is powered on right now. Plug in your wheel/pedals/shifter or press Home on your DualSense/Xbox pad and live axes &amp; gear positions appear here immediately.
        </div>
      </div>

      <!-- DirectInput8 FFB Safe Torque Probe + Vendor Sim Control Panels -->
      <div class="grid-2" style="gap:10px;">
        <div style="padding:11px 13px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
          <strong style="font-size:12.6px;color:var(--text-emerald);">Force Feedback (FFB) Driver Probe &amp; Wheel Control Panels</strong>
          <div style="font-size:11.3px;color:var(--text-muted);">
            Verifies DirectInput8 FFB driver availability safely out-of-process (capped 15%–50% for direct-drive safety) and launches native Thrustmaster / MOZA / Fanatec / Logitech panels.
          </div>
          <div class="slider-group" style="margin:0;">
            <div class="slider-head"><span>Safe FFB Test Cap (Direct-Drive Protected)</span><span>{{ ffbStrength }}%</span></div>
            <input type="range" min="15" max="50" step="5" style="width:100%;" v-model.number="ffbStrength" />
          </div>
          <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="runFfbTest">
              <BreezeIcon name="zap" :size="12" /> Verify DirectInput8 FFB Wheel
            </button>
            <button class="btn btn-sm btn-cyan" @click="launchSimTool('joy_cpl')">Windows joy.cpl</button>
            <button
              v-for="t in (simLive?.simVendorTools || [])"
              :key="t.id"
              class="btn btn-sm btn-gold"
              :title="t.description"
              @click="launchSimTool(t.id)"
            >
              {{ t.name }}
            </button>
          </div>
          <div v-if="simLive?.simGameConfigs?.length" style="border-top:1px solid var(--border-subtle);padding-top:7px;">
            <div style="font-size:11.2px;font-weight:700;color:var(--text-main);margin-bottom:4px;">Detected Sim-Racing FFB &amp; Wheel Configs:</div>
            <div v-for="cfg in simLive.simGameConfigs" :key="cfg.sim" style="font-size:11px;color:var(--text-muted);margin-bottom:2px;">
              <strong style="color:var(--text-cyan);">{{ cfg.sim }}:</strong> <code>{{ cfg.path }}</code>
            </div>
          </div>
        </div>

        <!-- Real HidHide Controller & Sim-Rig Cloaking Studio -->
        <div style="padding:11px 13px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
            <strong style="font-size:12.6px;color:var(--text-gold);">HidHide Cloaking — Stop Double-Input &amp; Spinning Cameras</strong>
            <span class="badge" :class="studio?.hidHide?.installed ? 'badge-emerald' : 'badge-amber'">
              {{ studio?.hidHide?.installed ? 'HidHide Installed ✓' : 'Not Installed' }}
            </span>
          </div>
          <div style="font-size:11.3px;color:var(--text-muted);">
            <strong>Sim Racing Mode</strong> hides gamepads so racing sims lock cleanly onto your wheel, pedals &amp; shifter.
            <strong>Standard Gaming Mode</strong> hides wheels/pedals/shifters so Souls/action games never spin the camera while your sim rig stays plugged in!
          </div>

          <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
            <template v-if="studio?.hidHide?.installed">
              <button class="btn btn-sm btn-emerald" :disabled="busy" @click="runHidHide('preset_sim_racing')">
                Sim Racing Mode (Hide Pads)
              </button>
              <button class="btn btn-sm btn-cyan" :disabled="busy" @click="runHidHide('preset_standard_gaming')">
                Standard Gaming Mode (Hide Wheel/Pedals)
              </button>
              <button class="btn btn-sm btn-amber" :disabled="busy" @click="runHidHide('preset_unhide_all')">
                <BreezeIcon name="undo" :size="12" /> Unhide All (Reset Cloak)
              </button>
              <button v-if="studio?.hidHide?.hasGui" class="btn btn-sm btn-gold" @click="runHidHide('open_gui')">
                Open HidHide GUI
              </button>
            </template>
            <template v-else>
              <button class="btn btn-sm btn-emerald" :disabled="busy" @click="runHidHide('install_hidhide')">
                <BreezeIcon name="download" :size="12" /> Install Nefarius HidHide (WinGet)
              </button>
            </template>
          </div>

          <div v-if="studio?.hidHide?.gamingDevices?.length" style="max-height:170px;overflow-y:auto;display:flex;flex-direction:column;gap:4px;border-top:1px solid var(--border-subtle);padding-top:6px;">
            <div
              v-for="gd in studio.hidHide.gamingDevices"
              :key="gd.id"
              style="display:flex;justify-content:space-between;align-items:center;gap:6px;font-size:11.2px;"
            >
              <div style="min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">
                <span class="badge" :class="gd.isSimGear ? 'badge-gold' : 'badge-cyan'" style="margin-right:5px;">{{ gd.isSimGear ? 'SIM' : 'PAD' }}</span>
                <span v-if="gd.isHidden" class="badge badge-rose" style="margin-right:5px;">HIDDEN</span>
                <strong style="color:var(--text-main);">{{ gd.name }}</strong>
              </div>
              <div v-if="studio?.hidHide?.installed && gd.pnpInstanceId" class="btn-row" style="gap:4px;flex-shrink:0;">
                <button class="btn btn-sm btn-amber" style="padding:1px 6px;font-size:10.5px;" :disabled="busy" @click="runHidHide('hide_device', gd.pnpInstanceId)">Hide</button>
                <button class="btn btn-sm btn-emerald" style="padding:1px 6px;font-size:10.5px;" :disabled="busy" @click="runHidHide('unhide_device', gd.pnpInstanceId)">Unhide</button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- DS4Windows & DualSense Adaptive-Trigger Guard -->
      <div style="padding:11px 13px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
          <strong style="font-size:12.6px;color:var(--text-purple);">DS4Windows &amp; DualSense Adaptive-Trigger Guard</strong>
          <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
            <span class="badge" :class="ds4Status?.running ? 'badge-emerald' : (ds4Status?.installed ? 'badge-cyan' : 'badge-amber')">
              {{ ds4Status?.running ? 'DS4Windows Running' : (ds4Status?.installed ? 'DS4Windows Installed (Standby)' : 'DS4Windows Not Installed') }}
            </span>
            <span class="badge" :class="ds4Status?.gyroUdpServer?.socketListeningNow ? 'badge-emerald' : 'badge-teal'">
              Gyro UDP :{{ ds4Status?.gyroUdpServer?.port || 26760 }} {{ ds4Status?.gyroUdpServer?.socketListeningNow ? 'LIVE' : 'Idle' }}
            </span>
            <span v-if="ds4Status?.nativeDualSenseAutoSuspend?.suspendedNow" class="badge badge-gold">
              Paused for {{ ds4Status.nativeDualSenseAutoSuspend.activeGame || 'Native DualSense Game' }}
            </span>
          </div>
        </div>
        <div style="font-size:11.3px;color:var(--text-muted);">
          Automatically suspends DS4Windows XInput emulation when a native Sony DualSense title launches so full Haptic Feedback &amp; Adaptive Triggers work without double-input, then resumes cleanly on exit.
        </div>
        <div class="btn-row" style="gap:6px;flex-wrap:wrap;align-items:center;">
          <button
            class="btn btn-sm"
            :class="ds4Status?.nativeDualSenseAutoSuspend?.enabled ? 'btn-emerald' : 'btn-amber'"
            :disabled="ds4Busy"
            @click="toggleDs4AutoSuspend"
          >
            <BreezeIcon name="shield" :size="12" />
            Auto-Pause DS4Windows on Native Sony DualSense Games: {{ ds4Status?.nativeDualSenseAutoSuspend?.enabled ? 'ON' : 'OFF' }}
          </button>
          <template v-if="ds4Status?.availableProfiles?.length">
            <span style="font-size:11px;color:var(--text-dim);margin-left:4px;">Slot #1 Profile:</span>
            <button
              v-for="p in ds4Status.availableProfiles"
              :key="p"
              class="btn btn-sm"
              :class="ds4Status?.slotProfiles?.[0]?.activeProfile === p ? 'btn-purple' : 'btn-cyan'"
              :disabled="ds4Busy"
              @click="switchDs4Profile(p)"
            >
              {{ p }}
            </button>
          </template>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- TAB 2: UNIVERSAL MONITOR DDC/CI (ANY BRAND, ZERO VENDOR APP!)    -->
    <!-- ================================================================ -->
    <div v-else-if="activeTab === 'ddc'" style="display:flex;flex-direction:column;gap:10px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <div style="font-size:11.6px;color:var(--text-muted);flex:1;">
          Native Windows <code>dxva2.dll</code> DDC/CI control — individual per monitor OR synced across all connected monitors.
        </div>
        <div v-if="studio?.ddcMonitors?.monitors?.length" class="btn-row" style="gap:5px;">
          <button class="btn btn-sm btn-teal" :disabled="busy" @click="applyAllDdc('brightness', 25)">All 25% Night</button>
          <button class="btn btn-sm btn-emerald" :disabled="busy" @click="applyAllDdc('brightness', 60)">All 60% Desk</button>
          <button class="btn btn-sm btn-cyan" :disabled="busy" @click="applyAllDdc('brightness', 100)">All 100% Max</button>
          <button class="btn btn-sm btn-amber" :disabled="busy" @click="applyAllDdc('power', 'standby')">Standby All</button>
        </div>
      </div>

      <div v-if="studio?.ddcMonitors?.monitors?.length" style="display:flex;flex-direction:column;gap:9px;">
        <div
          v-for="mon in studio.ddcMonitors.monitors"
          :key="mon.index"
          style="padding:11px 13px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;"
        >
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
            <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
              <strong style="font-size:13px;color:var(--text-main);">Monitor #{{ mon.index + 1 }}: {{ mon.description }}</strong>
              <span class="badge" :class="mon.isPrimary ? 'badge-emerald' : 'badge-cyan'">{{ mon.isPrimary ? 'PRIMARY' : 'EXTENDED' }} • {{ mon.deviceName }}</span>
              <span class="badge" :class="mon.ddcSupported ? 'badge-emerald' : 'badge-amber'">
                {{ mon.ddcSupported ? `DDC/CI Live • ${mon.inputLabel}` : 'DDC/CI Off or TV HDMI' }}
              </span>
            </div>
            <div class="btn-row" style="gap:5px;">
              <button class="btn btn-sm btn-amber" :disabled="busy" @click="applyDdc(mon.index, 'power', 'standby')">Standby</button>
              <button class="btn btn-sm btn-cyan" @click="switchTab('tab-displays')">Displays &amp; HDR Studio →</button>
            </div>
          </div>

          <div class="grid-2" style="gap:10px;" v-if="ddcDrafts[mon.index]">
            <div>
              <div class="slider-group" style="margin-bottom:6px;">
                <div class="slider-head">
                  <span>Hardware Brightness</span>
                  <span>{{ ddcDrafts[mon.index].brightness }}%</span>
                </div>
                <input type="range" min="0" max="100" style="width:100%;" v-model.number="ddcDrafts[mon.index].brightness" />
              </div>
              <div class="btn-row" style="gap:4px;flex-wrap:wrap;">
                <button class="btn btn-sm btn-emerald" :disabled="busy" @click="applyDdc(mon.index, 'brightness', ddcDrafts[mon.index].brightness)">Apply Brightness</button>
                <button class="btn btn-sm btn-teal" :disabled="busy" @click="ddcDrafts[mon.index].brightness = 25; applyDdc(mon.index, 'brightness', 25)">25% Night</button>
                <button class="btn btn-sm btn-teal" :disabled="busy" @click="ddcDrafts[mon.index].brightness = 60; applyDdc(mon.index, 'brightness', 60)">60% Desk</button>
                <button class="btn btn-sm btn-teal" :disabled="busy" @click="ddcDrafts[mon.index].brightness = 100; applyDdc(mon.index, 'brightness', 100)">100% Max</button>
              </div>
            </div>

            <div>
              <div class="slider-group" style="margin-bottom:6px;">
                <div class="slider-head">
                  <span>Hardware Contrast</span>
                  <span>{{ ddcDrafts[mon.index].contrast }}%</span>
                </div>
                <input type="range" min="0" max="100" style="width:100%;" v-model.number="ddcDrafts[mon.index].contrast" />
              </div>
              <div class="btn-row" style="gap:4px;flex-wrap:wrap;">
                <button class="btn btn-sm btn-emerald" :disabled="busy" @click="applyDdc(mon.index, 'contrast', ddcDrafts[mon.index].contrast)">Apply Contrast</button>
                <span style="font-size:11px;color:var(--text-dim);margin-left:4px;">Input:</span>
                <button v-for="inp in DDC_INPUTS" :key="inp.id" class="btn btn-sm btn-cyan" :disabled="busy" @click="applyDdc(mon.index, 'input', inp.id)">
                  {{ inp.label }}
                </button>
              </div>
            </div>
          </div>
        </div>
      </div>
      <div v-else style="font-size:12px;color:var(--text-muted);">
        No physical DDC/CI monitors enumerated. Make sure a monitor is active and click <strong>Refresh All</strong>.
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- TAB 3: CROSS-BRAND RGB (OpenRGB + DYNAMIC LIGHTING) & KB GUARD   -->
    <!-- ================================================================ -->
    <div v-else-if="activeTab === 'rgb'" class="grid-2" style="gap:10px;">
      <div style="padding:11px 13px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
          <strong style="font-size:12.6px;color:var(--text-purple);">Cross-Brand RGB (OpenRGB + Windows Dynamic Lighting)</strong>
          <span class="badge" :class="studio?.rgb?.openRgbInstalled ? 'badge-emerald' : 'badge-cyan'">
            {{ studio?.rgb?.openRgbInstalled ? 'OpenRGB Connected ✓' : 'Windows Lighting Active' }}
          </span>
        </div>

        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          <label style="display:inline-flex;align-items:center;gap:6px;font-size:11.6px;color:var(--text-muted);">
            Color:
            <input type="color" v-model="rgbHex" style="width:36px;height:28px;border:none;background:transparent;cursor:pointer;" />
            <code>{{ rgbHex }}</code>
          </label>
          <select class="select" v-model="rgbMode" style="min-width:120px;">
            <option value="Static">Static</option>
            <option value="Direct">Direct</option>
            <option value="Breathing">Breathing</option>
            <option value="Rainbow">Rainbow</option>
          </select>
          <select class="select" v-model.number="rgbTargetDeviceIndex" style="min-width:130px;" title="Target all RGB devices or one individual OpenRGB device">
            <option :value="-1">Target: All RGB Devices</option>
            <option v-for="(dn, idx) in (studio?.rgb?.detectedRgbDevices || [])" :key="dn" :value="idx">Device #{{ idx }}: {{ dn.slice(0, 22) }}</option>
          </select>
          <button class="btn btn-sm btn-emerald" :disabled="busy" @click="applyRgb('set_color', { deviceIndex: rgbTargetDeviceIndex })">Apply RGB</button>
          <button class="btn btn-sm btn-rose" :disabled="busy" @click="applyRgb('lights_out', { deviceIndex: rgbTargetDeviceIndex })">
            <BreezeIcon name="moon" :size="12" /> Lights Out
          </button>
          <button class="btn btn-sm btn-amber" :disabled="busy" @click="applyRgb('restore_default')">Restore Default</button>
        </div>

        <div class="slider-group" style="margin:0;">
          <div class="slider-head"><span>Dynamic Lighting Brightness</span><span>{{ rgbBrightness }}%</span></div>
          <input type="range" min="0" max="100" style="width:100%;" v-model.number="rgbBrightness" />
        </div>

        <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
          <button v-for="sw in RGB_SWATCHES" :key="sw.hex" class="btn btn-sm" :class="sw.cls" :disabled="busy" @click="applyRgb('set_color', { hexColor: sw.hex })">
            {{ sw.label }}
          </button>
          <button v-if="studio?.rgb?.openRgbInstalled" class="btn btn-sm btn-gold" @click="applyRgb('launch_openrgb')">Open OpenRGB GUI</button>
        </div>

        <div style="border-top:1px solid var(--border-subtle);padding-top:7px;display:flex;flex-direction:column;gap:5px;">
          <div style="font-size:11.2px;font-weight:700;color:var(--text-cyan);">OpenRGB Loopback TCP :6742 Binary SDK &amp; Cinema 0-Lux Dark-Room:</div>
          <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-cyan" :disabled="openRgbBusy || busy" @click="startOpenRgbSdk">
              <BreezeIcon name="zap" :size="12" /> Start :6742 SDK (&lt;5 ms)
            </button>
            <button class="btn btn-sm btn-purple" :disabled="openRgbBusy || busy" @click="setOpenRgbDarkRoom(true)">
              <BreezeIcon name="moon" :size="12" /> 0-Lux Dark-Room ON
            </button>
            <button class="btn btn-sm btn-emerald" :disabled="openRgbBusy || busy" @click="setOpenRgbDarkRoom(false)">
              <BreezeIcon name="sparkles" :size="12" /> Restore Lights
            </button>
          </div>
        </div>

        <div v-if="studio?.rgb?.openRgbProfiles?.length" style="border-top:1px solid var(--border-subtle);padding-top:6px;">
          <div style="font-size:11.2px;font-weight:700;color:var(--text-main);margin-bottom:4px;">Saved OpenRGB Profiles (.orp):</div>
          <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
            <button v-for="p in studio.rgb.openRgbProfiles" :key="p" class="btn btn-sm btn-purple" :disabled="busy" @click="applyRgb('load_profile', { profileName: p })">
              {{ p }}
            </button>
          </div>
        </div>

        <div v-if="studio?.rgb?.detectedRgbDevices?.length" style="font-size:11px;color:var(--text-dim);">
          RGB Hardware Seen: {{ studio.rgb.detectedRgbDevices.join(' • ') }}
        </div>
      </div>

      <!-- Keyboard Layout Guard (Anti Alt+Shift Mid-Game Flip) -->
      <div style="padding:11px 13px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
          <strong style="font-size:12.6px;color:var(--text-cyan);">Keyboard Layout Guard (Anti Alt+Shift Flip)</strong>
          <span class="badge" :class="studio?.keyboardLayoutGuard?.altShiftToggleDisabled ? 'badge-emerald' : 'badge-amber'">
            {{ studio?.keyboardLayoutGuard?.altShiftToggleDisabled ? 'Protected ✓' : 'Alt+Shift Active' }}
          </span>
        </div>
        <div style="font-size:11.4px;color:var(--text-muted);">
          Stops Windows from accidentally flipping QWERTZ ↔ QWERTY mid-game when you press <code>Alt+Shift</code> or <code>Ctrl+Shift</code> (instant, reversible HKCU change).
        </div>
        <div v-if="studio?.keyboardLayoutGuard?.layouts?.length" style="display:flex;gap:5px;flex-wrap:wrap;">
          <span v-for="l in studio.keyboardLayoutGuard.layouts" :key="l.order" class="badge badge-teal">
            #{{ l.order }}: {{ l.label }}
          </span>
        </div>
        <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
          <button
            class="btn btn-sm"
            :class="studio?.keyboardLayoutGuard?.altShiftToggleDisabled ? 'btn-amber' : 'btn-emerald'"
            :disabled="busy"
            @click="toggleLayoutGuard(!studio?.keyboardLayoutGuard?.altShiftToggleDisabled)"
          >
            {{ studio?.keyboardLayoutGuard?.altShiftToggleDisabled ? 'Restore Windows Alt+Shift Shortcut' : 'Disable Accidental Alt+Shift / Ctrl+Shift Flip' }}
          </button>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- TAB 4: WEBCAM PRIVACY LOCK DETECTOR & BLUETOOTH BATTERIES        -->
    <!-- ================================================================ -->
    <div v-else-if="activeTab === 'cam_bt'" class="grid-2" style="gap:10px;">
      <div style="padding:11px 13px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
          <strong style="font-size:12.6px;color:var(--text-cyan);">Live Webcam In-Use Lock Detector</strong>
          <span class="badge" :class="studio?.webcamAndBluetooth?.webcam?.isCameraLockedNow ? 'badge-rose' : 'badge-emerald'">
            {{ studio?.webcamAndBluetooth?.webcam?.isCameraLockedNow ? 'CAMERA IN USE' : 'Camera Free ✓' }}
          </span>
        </div>
        <div style="font-size:11.3px;color:var(--text-muted);">
          Windows Global Camera Privacy: <strong>{{ studio?.webcamAndBluetooth?.webcam?.globalPrivacyPolicy || 'Allow' }}</strong>
        </div>

        <div v-if="studio?.webcamAndBluetooth?.webcam?.activeHolders?.length" style="padding:7px 9px;border-radius:6px;border:1px solid var(--rose);font-size:11.5px;color:var(--text-rose);">
          <strong>Currently Locking Webcam:</strong>
          <div v-for="h in studio.webcamAndBluetooth.webcam.activeHolders" :key="h.fullId">
            • <strong>{{ h.app }}</strong> (since {{ h.lastUsed }})
          </div>
        </div>
        <div v-else style="font-size:11.5px;color:var(--text-emerald);">
          No app is currently holding your webcam open.
        </div>

        <div v-if="studio?.webcamAndBluetooth?.webcam?.recentApps?.length" style="border-top:1px solid var(--border-subtle);padding-top:6px;">
          <div style="font-size:11.2px;font-weight:700;color:var(--text-main);margin-bottom:4px;">Recent Apps That Accessed Webcam:</div>
          <div v-for="a in studio.webcamAndBluetooth.webcam.recentApps" :key="a.fullId + a.lastUsed" style="font-size:11px;color:var(--text-muted);">
            • <strong>{{ a.app }}</strong> — {{ a.lastUsed }} <span v-if="a.activeNow" class="badge badge-rose">ACTIVE</span>
          </div>
        </div>
      </div>

      <div style="padding:11px 13px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
          <strong style="font-size:12.6px;color:var(--text-teal);">Paired Bluetooth Devices &amp; Live Battery %</strong>
          <button class="btn btn-sm btn-cyan" @click="openWinSettings('bluetooth')">Windows Bluetooth Settings</button>
        </div>

        <div v-if="studio?.webcamAndBluetooth?.bluetooth?.devices?.length" style="display:flex;flex-direction:column;gap:5px;">
          <div
            v-for="bt in studio.webcamAndBluetooth.bluetooth.devices"
            :key="bt.id"
            style="display:flex;justify-content:space-between;align-items:center;gap:8px;padding:6px 8px;border-radius:6px;background:var(--surface-card);font-size:11.6px;"
          >
            <div>
              <strong style="color:var(--text-main);">{{ bt.name }}</strong>
              <span style="font-size:11px;color:var(--text-dim);margin-left:6px;">{{ bt.subType }}</span>
            </div>
            <div class="btn-row" style="gap:5px;">
              <span class="badge" :class="bt.connected ? 'badge-emerald' : 'badge-gold'">{{ bt.connected ? 'Connected' : 'Paired' }}</span>
              <span v-if="bt.batteryPct !== null && bt.batteryPct !== undefined" class="badge" :class="bt.batteryPct <= 20 ? 'badge-rose' : 'badge-cyan'">
                Battery {{ bt.batteryPct }}%
              </span>
            </div>
          </div>
        </div>
        <div v-else style="font-size:11.5px;color:var(--text-muted);">
          No paired Bluetooth controllers, headsets, mice, or keyboards detected right now. Pair a Bluetooth device in Windows Settings and its live battery level will appear here automatically.
        </div>
      </div>
    </div>
  </div>
</template>
