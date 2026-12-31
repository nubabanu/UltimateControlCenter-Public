<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { store, api, notify, sysToggle, loadDashboard, launchTool, switchTab, navigateToFeature } from '../stores/appStore';
import BreezeIcon from '../components/BreezeIcon.vue';
import UniversalWirelessTvPanel from '../components/UniversalWirelessTvPanel.vue';
import FullScreenControlSuitePanel from '../components/FullScreenControlSuitePanel.vue';

const showVendorOledPanels = ref(false);
const showOledHardwareDeck = computed(() => {
  if (showVendorOledPanels.value) return true;
  if (store.customization) return store.customization.oledUiActive !== false;
  return store.dash?.profile?.isOwnerRig !== false;
});

const activeScreens = ref([]);
const ddcMonitors = ref([]);
const ddcBusy = ref(false);
const ddcStatus = ref('DDC/CI Ready');
const ddc = ref({
  OledUniformBrightness: 1,
  OledOuterDimming: 0,
  OledGlobalDimming: 0,
  OledScreenDimming: 0,
  PowerIndicator: 0,
  ProximityDistance: 0,
  Crosshair: 0,
  ShadowBoost: 0
});
const colorTemp = ref({
  savedKelvin: 6500,
  liveKelvin: null,
  draftKelvin: 6500,
  adlSupported: false,
  monitorName: '',
  busy: false
});
const tvBri = ref(100);
const tvVol = ref(25);
const lgExtBusy = ref(false);
const showOverlays = ref(false);

async function runLgSubnetScan() {
  notify('Scanning LAN subnet for LG WebOS OLED TV...');
  store.consoleOpen = true;
  const r = await api('/api/system/diagnostic', { id: 'lgTvDiscovery' });
  notify(r.message, !r.ok);
  loadDashboard(false);
}
const hdrAudit = ref(null);
const nitsCfg = ref({ autoSyncOnDisplaySwitch: true, desk32PeakNits: 1200, desk480PeakNits: 500, tv48PeakNits: 800, autoHdrGuardOnBoot: true });
const hdrBusy = ref(false);

const vddStatus = ref(null);
const vddBusy = ref(false);
const vddPresetKey = ref('3840x2160@120');
const vddHdr = ref(true);

async function loadVddStatus() {
  try {
    const r = await api('/api/display/virtual-headless/status');
    if (r?.ok) {
      vddStatus.value = r;
      if (r.preferredWidth && r.preferredHeight && r.preferredRefreshHz) {
        const key = `${r.preferredWidth}x${r.preferredHeight}@${r.preferredRefreshHz}`;
        if ((r.presets || []).some(p => p.id === key)) vddPresetKey.value = key;
      }
      if (typeof r.preferredHdr === 'boolean') vddHdr.value = r.preferredHdr;
    }
  } catch {}
}

async function installHeadlessVdd() {
  vddBusy.value = true;
  try {
    notify('Downloading & launching official Headless Virtual Display Driver...');
    const r = await api('/api/display/virtual-headless/install', {});
    notify(r?.message || 'Virtual Display Driver installer triggered.', !r?.ok);
    if (r?.status) vddStatus.value = r.status;
    else await loadVddStatus();
  } catch (err) {
    notify(err?.message || 'Virtual Display Driver install failed.', true);
  } finally {
    vddBusy.value = false;
  }
}

async function toggleHeadlessVdd(enabled) {
  vddBusy.value = true;
  try {
    const [resPart, hzPart] = String(vddPresetKey.value || '3840x2160@120').split('@');
    const [wStr, hStr] = (resPart || '3840x2160').split('x');
    const payload = {
      enabled,
      width: Number(wStr) || 3840,
      height: Number(hStr) || 2160,
      refreshHz: Number(hzPart) || 120,
      hdr: !!vddHdr.value
    };
    const r = await api('/api/display/virtual-headless/toggle', payload);
    notify(r?.message || (enabled ? 'Enabled Virtual Display.' : 'Disabled Virtual Display.'), !r?.ok);
    if (r?.status) vddStatus.value = r.status;
    else await loadVddStatus();
    setTimeout(loadConnectedScreens, 700);
  } catch (err) {
    notify(err?.message || 'Could not toggle Virtual Display.', true);
  } finally {
    vddBusy.value = false;
  }
}

async function runSunshineQuickAction(action) {
  try {
    const r = await api('/api/steam-parity/remote-play/action', { action });
    notify(r?.message || 'Sunshine action triggered.', !r?.ok);
    setTimeout(loadVddStatus, 900);
  } catch {
    if (vddStatus.value?.sunshine?.pinUrl) {
      window.open(vddStatus.value.sunshine.pinUrl, '_blank', 'noopener');
    }
  }
}

async function loadHdrAudit() {
  try {
    const a = await api('/api/hdr/audit');
    hdrAudit.value = a;
    if (a?.nitsConfig) nitsCfg.value = { ...nitsCfg.value, ...a.nitsConfig };
  } catch {}
}

async function fixAutoHdrConflicts(exePath = '', restore = false) {
  hdrBusy.value = true;
  try {
    const qs = new URLSearchParams();
    if (exePath) qs.set('exePath', exePath);
    if (restore) qs.set('restore', '1');
    const url = '/api/hdr/fix-autohdr' + (qs.toString() ? `?${qs.toString()}` : '');
    const r = await api(url, {});
    notify(r.message, !r.ok);
    loadHdrAudit();
  } catch (err) {
    notify(err?.message || 'AutoHDR fix failed.', true);
  } finally {
    hdrBusy.value = false;
  }
}

async function setAllUniversalDdc(feature, value) {
  ddcBusy.value = true;
  try {
    const r = await api('/api/devices/ddc/set-all', { feature, value: String(value) });
    notify(r?.message || 'Synced DDC/CI across all monitors.', !r?.ok);
    if (r?.ok) await loadConnectedScreens();
  } finally {
    ddcBusy.value = false;
  }
}

async function cleanAllOverlaysNow() {
  await overlayUpdate('specialKBanner', { silence: true });
  await overlayUpdate('specialKOsd', { enable: false });
  await overlayUpdate('optiScalerWatermarks', { enable: false });
  await overlayUpdate('renoDxFps', { enable: false });
  notify('Cleaned & hid all in-game overlays & startup banners!');
}

async function saveNitsConfig() {
  const r = await api('/api/hdr/nits-config', nitsCfg.value);
  notify(r.message, !r.ok);
  loadHdrAudit();
}

async function syncNitsNow(targetDisplay) {
  hdrBusy.value = true;
  try {
    const r = await api('/api/hdr/sync-nits', { targetDisplay });
    notify(r.message, !r.ok);
    loadHdrAudit();
  } catch (err) {
    notify(err?.message || 'HDR nits sync failed.', true);
  } finally {
    hdrBusy.value = false;
  }
}

async function loadConnectedScreens() {
  try {
    const r = await api('/api/devices/all');
    if (r?.ok) activeScreens.value = r.activeScreens || [];
  } catch {}
  try {
    const d = await api('/api/devices/ddc');
    if (d?.ok) ddcMonitors.value = (d.monitors || []).map(m => ({ ...m, draftBri: m.brightness ?? 50, draftCon: m.contrast ?? 50 }));
  } catch {}
}

async function setUniversalDdc(mon, feature, value) {
  ddcBusy.value = true;
  try {
    const r = await api('/api/devices/ddc/set', { monitorIndex: mon.index, feature, value: String(value) });
    notify(r?.message || 'Monitor DDC/CI updated.', !r?.ok);
    if (r?.ok) await loadConnectedScreens();
  } finally {
    ddcBusy.value = false;
  }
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
  loadDashboard(false);
  setTimeout(loadConnectedScreens, 850);
}

async function saveTvSwitchPrefs(patch = {}) {
  const r = await api('/api/system/toggle', { feature: 'tvSwitchPrefs', ...patch });
  notify(r.message, !r.ok);
  loadDashboard(false);
}

function onRefreshDisplaysEvent() {
  setTimeout(() => {
    loadConnectedScreens();
    loadVddStatus();
  }, 500);
}

async function loadColorTemp() {
  try {
    const r = await api('/api/display/color-temp');
    if (r?.ok) {
      colorTemp.value.savedKelvin = r.savedKelvin || 6500;
      colorTemp.value.liveKelvin = r.liveKelvin ?? null;
      colorTemp.value.draftKelvin = r.liveKelvin || r.savedKelvin || 6500;
      colorTemp.value.adlSupported = !!r.adlSupported;
      colorTemp.value.monitorName = r.monitorName || '';
    }
  } catch {}
}

async function applyColorTemp(kelvin) {
  colorTemp.value.busy = true;
  try {
    const k = Math.max(4000, Math.min(10000, Math.round(Number(kelvin) / 100) * 100));
    const r = await api('/api/display/color-temp', { kelvin: k });
    notify(r?.message || `Display white point set to ${k}K.`, !r?.ok);
    if (r?.ok) {
      colorTemp.value.savedKelvin = r.savedKelvin ?? k;
      colorTemp.value.liveKelvin = r.liveKelvin ?? k;
      colorTemp.value.draftKelvin = r.liveKelvin ?? k;
      colorTemp.value.adlSupported = !!r.adlSupported;
    }
  } finally {
    colorTemp.value.busy = false;
  }
}

onMounted(async () => {
  window.addEventListener('ucc-refresh-displays', onRefreshDisplaysEvent);
  store.overlaysState = await api('/api/overlays');
  loadHdrAudit();
  loadConnectedScreens();
  loadColorTemp();
  loadVddStatus();
});

onUnmounted(() => {
  window.removeEventListener('ucc-refresh-displays', onRefreshDisplaysEvent);
});

async function readAsusRegisters() {
  ddcStatus.value = 'Reading I2C...';
  const r = await api('/api/oled/registers');
  ddcStatus.value = 'Live Synced';
  Object.keys(ddc.value).forEach(k => {
    if (r[k] !== null && r[k] !== undefined) ddc.value[k] = r[k];
  });
  notify('Read live desk monitor hardware I2C registers');
}

async function setOledReg(property, value) {
  ddc.value[property] = value;
  const r = await api('/api/oled/register', { property, value });
  notify(r.message, !r.ok);
}

async function saveTvBoot(patch = {}) {
  const tv = store.dash?.tv || {};
  const r = await api('/api/tv/settings', {
    syncWithDisplayTopology: patch.syncWithDisplayTopology ?? !!tv.deviceEnabled,
    autoTurnOnWithPc: patch.autoTurnOnWithPc ?? !!tv.wakeOnEveryPcBoot,
    safeHdmiPowerOff: patch.safeHdmiPowerOff ?? !!tv.safeHdmiPowerOff,
    autoPowerOffOnDeskSwitch: patch.autoPowerOffOnDeskSwitch ?? (store.dash?.profile?.autoPowerOffTvOnDeskSwitch !== false),
    autoCloseTvConsoleOnDeskSwitch: patch.autoCloseTvConsoleOnDeskSwitch ?? (store.dash?.profile?.autoCloseTvConsoleOnDeskSwitch !== false),
    blankWhenIdle: patch.blankWhenIdle ?? !!tv.blankWhenIdle,
    blankIdleMin: patch.blankIdleMin ?? (tv.blankIdleMin ?? 10)
  });
  notify(r.message, !r.ok);
  loadDashboard(false);
}

async function tvCmd(command, arg = null) {
  const r = await api('/api/tv/command', { command, arg: arg !== null ? String(arg) : null });
  notify(r.message, !r.ok);
}

async function lgTvExtended(action, value) {
  if (lgExtBusy.value) return;
  lgExtBusy.value = true;
  try {
    const r = await api('/api/tv/lgtv/extended', { action, value: String(value) });
    notify(r?.message || `Applied LG TV ${action} (${value}).`, !r?.ok);
  } finally {
    lgExtBusy.value = false;
  }
}

async function overlayUpdate(target, extra = {}) {
  const r = await api('/api/overlays/update', { target, ...extra });
  notify(r.message, !r.ok);
  store.overlaysState = await api('/api/overlays');
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">{{ store.dash?.profile?.isOwnerRig === true ? 'Dual-OLED Hardware, 48" LG TV & Overlays Command Deck' : 'Displays, TV Control & Overlays Command Deck' }}</h1>
        <p class="section-desc">Direct WebSocket/WoL control over your {{ store.dash?.profile?.tvName || 'OLED TV' }}, I2C DDC/CI scalar control over your {{ store.dash?.profile?.deskDisplayLabel || 'Desk Monitor' }}, and unified in-game OSD toggles.</p>
      </div>
      <div class="btn-row">
        <button v-if="store.dash?.profile?.isOwnerRig === true" class="btn btn-cyan cockpit-only" @click="readAsusRegisters">Read Live I2C Registers</button>
        <button v-if="!showOledHardwareDeck" class="btn btn-gold" @click="showVendorOledPanels = true">Show OLED &amp; Smart TV Deck</button>
        <button class="btn btn-gold" @click="sysToggle('windowsHdr', { state: 'Toggle' })">Toggle Windows HDR</button>
        <button class="btn btn-copper" @click="showOverlays = !showOverlays">{{ showOverlays ? 'Hide Overlays Deck' : 'In-Game Overlays & OSDs' }}</button>
      </div>
    </div>

    <div v-if="store.dash?.profile?.isOwnerRig === false && activeScreens.length < 2" class="card accent-cyan" style="margin-bottom:12px;padding:9px 13px;font-size:11.6px;">
      <strong>Single-Display / No-HDMI Mode Detected:</strong> You can stream Movies, TV Series, Music &amp; 4K 120Hz Games wirelessly over Wi-Fi using the <strong>Universal Smart TV &amp; Zero-HDMI Hub</strong> below — or plug in a 2nd monitor/HDMI TV (or connect via <strong>Wireless Monitor / Miracast</strong>) to unlock <code>Ctrl+Alt+T</code> topology switching.
    </div>

    <!-- Universal Multi-Brand Smart TV Wi-Fi Power & Zero-HDMI Streaming Hub (Works on Every Friend PC & Every TV Brand!) -->
    <UniversalWirelessTvPanel />

    <!-- Headless Virtual OLED Display (Stream Without HDMI / Monitor Off) -->
    <div class="card accent-emerald cockpit-only" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Headless Virtual OLED Display (Stream Without HDMI / Monitor Off)</span>
        <div class="btn-row">
          <span
            class="badge"
            :class="vddStatus?.activeOnDesktop ? 'badge-emerald' : (vddStatus?.driverInstalled ? 'badge-cyan' : 'badge-amber')"
          >
            {{ vddStatus?.statusLabel || 'Checking VDD Driver...' }}
          </span>
          <span
            v-if="vddStatus?.sunshine"
            class="badge"
            :class="vddStatus.sunshine.paired ? 'badge-emerald' : (vddStatus.sunshine.running ? 'badge-cyan' : 'badge-amber')"
          >
            Sunshine: {{
              !vddStatus.sunshine.installed
                ? 'Not Installed'
                : vddStatus.sunshine.paired
                  ? `Paired (${vddStatus.sunshine.pairedCount} Client${vddStatus.sunshine.pairedCount === 1 ? '' : 's'})`
                  : (vddStatus.sunshine.running ? 'Running • Ready to Pair' : 'Installed (Stopped)')
            }}
          </span>
        </div>
      </div>
      <div class="card-sub">
        Creates a real Windows DirectX / IddCx <strong>Virtual 4K 120Hz HDR OLED</strong> monitor so you and your friends can stream games at full 120 FPS HDR via <strong>Moonlight + Sunshine</strong> even with <strong>zero HDMI cable plugged in</strong> or your physical desk monitor powered completely OFF.
        <span v-if="vddStatus?.adapterName" style="color:var(--text-cyan);">
          • Adapter: <strong>{{ vddStatus.adapterName }}</strong>{{ vddStatus.driverVersion ? ` (v${vddStatus.driverVersion})` : '' }}
        </span>
      </div>

      <div style="display:flex;flex-wrap:wrap;gap:10px;align-items:center;justify-content:space-between;padding:8px 10px;border-radius:8px;background:var(--surface-row);margin-bottom:10px;">
        <div style="display:flex;flex-wrap:wrap;gap:10px;align-items:center;">
          <label style="font-size:11.6px;color:var(--text-main);display:inline-flex;align-items:center;gap:6px;">
            <strong>Target Mode:</strong>
            <select class="select" v-model="vddPresetKey" style="padding:4px 8px;font-size:11.5px;">
              <option
                v-for="p in (vddStatus?.presets || [
                  { id: '3840x2160@120', label: '4K 120Hz HDR OLED (3840×2160 @ 120Hz)' },
                  { id: '2560x1440@120', label: '1440p 120Hz HDR (2560×1440 @ 120Hz)' },
                  { id: '1920x1080@120', label: '1080p 120Hz Handheld (1920×1080 @ 120Hz)' },
                  { id: '3840x2160@60', label: '4K 60Hz HDR TV (3840×2160 @ 60Hz)' }
                ])"
                :key="p.id"
                :value="p.id"
              >{{ p.label }}</option>
            </select>
          </label>
          <label style="display:inline-flex;align-items:center;gap:6px;font-size:11.6px;color:var(--text-main);cursor:pointer;">
            <input type="checkbox" v-model="vddHdr" />
            <span><strong>HDR10 Output</strong></span>
          </label>
        </div>

        <div style="font-size:11.4px;color:var(--text-muted);" v-if="vddStatus?.sunshine">
          Moonlight Host: <strong style="color:var(--text-main);">{{ vddStatus.sunshine.lanIp || '127.0.0.1' }}</strong>
          <span v-if="vddStatus.sunshine.tailscaleIp"> • Tailscale: <strong style="color:var(--text-cyan);">{{ vddStatus.sunshine.tailscaleIp }}</strong></span>
        </div>
      </div>

      <div class="btn-row" style="flex-wrap:wrap;">
        <button
          v-if="!vddStatus?.driverInstalled"
          class="btn btn-sm btn-gold"
          :disabled="vddBusy"
          @click="installHeadlessVdd"
        >
          {{ vddBusy ? 'Installing VDD...' : '1-Click Install Virtual Display Driver' }}
        </button>
        <button
          class="btn btn-sm btn-emerald"
          :disabled="vddBusy || !vddStatus?.driverInstalled"
          @click="toggleHeadlessVdd(true)"
        >
          {{ vddStatus?.activeOnDesktop ? 'Apply Mode on Virtual Display' : 'Enable Virtual 4K 120Hz HDR Display' }}
        </button>
        <button
          class="btn btn-sm btn-amber"
          :disabled="vddBusy || !vddStatus?.driverInstalled || (!vddStatus?.driverEnabled && !vddStatus?.activeOnDesktop)"
          @click="toggleHeadlessVdd(false)"
        >
          Disable Virtual Display
        </button>
        <button
          v-if="vddStatus?.sunshine?.installed && !vddStatus?.sunshine?.running"
          class="btn btn-sm btn-teal"
          @click="runSunshineQuickAction('start-sunshine')"
        >
          Start Sunshine Host
        </button>
        <button
          v-if="vddStatus?.sunshine?.installed"
          class="btn btn-sm btn-cyan"
          @click="runSunshineQuickAction('open-sunshine-pin')"
        >
          Sunshine PIN Pairing (:47990)
        </button>
        <button
          v-else
          class="btn btn-sm btn-cyan"
          @click="navigateToFeature({ tab: 'tab-system', subTab: 'setup' })"
        >
          Install Sunshine in Companion Hub →
        </button>
        <button class="btn btn-sm btn-cyan" :disabled="vddBusy" @click="loadVddStatus">
          <BreezeIcon name="refresh" :size="11" /> Refresh VDD
        </button>
      </div>
    </div>

    <!-- Live Connected Monitors & 1-Click Switcher -->
    <div class="card accent-cyan" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Connected Monitors &amp; Display Topology Switcher</span>
        <div class="btn-row">
          <span class="badge badge-cyan">{{ activeScreens.length }} active screen(s)</span>
          <button class="btn btn-sm btn-cyan" @click="switchTab('tab-devices')">All Connected &amp; Past Devices →</button>
        </div>
      </div>
      <div v-if="activeScreens.length" style="display:flex;flex-wrap:wrap;gap:6px;margin-bottom:9px;align-items:center;">
        <div v-for="sc in activeScreens" :key="sc.deviceName" style="display:inline-flex;align-items:center;gap:5px;">
          <span class="badge" :class="sc.isPrimary ? 'badge-emerald' : 'badge-cyan'" style="padding:4px 9px;font-size:11.4px;">
            {{ sc.isPrimary ? 'PRIMARY' : 'EXTENDED' }} • {{ sc.width }}×{{ sc.height }} @ {{ sc.hz }}Hz ({{ sc.deviceName }})
          </span>
          <button class="btn btn-sm btn-gold" style="padding:2px 7px;font-size:10.5px;" :title="`Toggle Windows HDR individually on ${sc.deviceName}`" @click="sysToggle('windowsHdr', { state: 'Toggle', display: sc.deviceName })">HDR</button>
        </div>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-cyan" title="Desk Only — Switches Windows display output to the Desk monitor (and powers off paired LG TV if Auto Power-Off is ON)" @click="switchTopology('internal')">Desk Only</button>
        <button class="btn btn-sm btn-teal" title="Desk Only (Keep TV On) — Switches Windows output to Desk without powering off the TV (great when someone is watching Netflix on the TV)" @click="switchTopology('internal', { powerOffTv: false })">Desk Only (Keep TV On)</button>
        <button class="btn btn-sm btn-cyan" title="TV Only — Wakes &amp; switches Windows display output strictly to the 48&quot; LG OLED TV" @click="switchTopology('external')">TV Only</button>
        <button class="btn btn-sm btn-cyan" title="Extend Both — Extends Windows desktop across both Desk OLED and LG TV" @click="switchTopology('extend')">Extend Both</button>
        <button class="btn btn-sm btn-cyan" title="Duplicate / Clone — Mirrors the same image onto both displays simultaneously" @click="switchTopology('clone')">Duplicate / Clone</button>
        <button class="btn btn-sm btn-cyan" title="Smart Toggle — Flips cleanly between Desk OLED and LG TV with audio, HDR &amp; TV Power-Off sync (Ctrl+Alt+T)" @click="sysToggle('switchDisplay', { mode: 'Toggle' })">Smart Toggle (Ctrl+Alt+T)</button>
        <button class="btn btn-sm btn-cyan" title="Refresh — Re-scans active Windows displays, resolutions &amp; refresh rates" @click="loadConnectedScreens"><BreezeIcon name="refresh" :size="11" /> Refresh</button>
      </div>
      <div style="margin-top:9px;padding-top:8px;border-top:1px solid var(--border-subtle);display:flex;flex-wrap:wrap;gap:14px;align-items:center;">
        <label style="display:inline-flex;align-items:center;gap:7px;font-size:11.6px;color:var(--text-main);cursor:pointer;">
          <input type="checkbox" :checked="store.dash?.profile?.autoPowerOffTvOnDeskSwitch !== false" @change="saveTvSwitchPrefs({ autoPowerOffTvOnDeskSwitch: $event.target.checked })" />
          <span><strong>Auto Power-Off TV When Switching Back to Desk</strong> (Ctrl+Alt+T / Desk / Desk Only)</span>
        </label>
        <label style="display:inline-flex;align-items:center;gap:7px;font-size:11.6px;color:var(--text-main);cursor:pointer;">
          <input type="checkbox" :checked="store.dash?.profile?.autoCloseTvConsoleOnDeskSwitch !== false" @change="saveTvSwitchPrefs({ autoCloseTvConsoleOnDeskSwitch: $event.target.checked })" />
          <span><strong>Auto-Close 10-Foot TV Console Overlay on Desk Switch</strong></span>
        </label>
      </div>

      <!-- Universal Native Win32 DDC/CI Hardware Brightness, Contrast & Input Control (Any Monitor Brand!) -->
      <div v-if="ddcMonitors.length" style="margin-top:11px;padding-top:10px;border-top:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:8px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
          <div style="font-size:12px;font-weight:700;color:var(--text-teal);">Universal Hardware DDC/CI Control (Individual + All Monitors)</div>
          <div v-if="ddcMonitors.length > 0" class="btn-row" style="gap:5px;">
            <button class="btn btn-sm btn-teal" :disabled="ddcBusy" @click="setAllUniversalDdc('brightness', 25)">All 25% Night</button>
            <button class="btn btn-sm btn-emerald" :disabled="ddcBusy" @click="setAllUniversalDdc('brightness', 60)">All 60% Desk</button>
            <button class="btn btn-sm btn-cyan" :disabled="ddcBusy" @click="setAllUniversalDdc('brightness', 100)">All 100% Max</button>
            <button class="btn btn-sm btn-amber" :disabled="ddcBusy" @click="setAllUniversalDdc('power', 'standby')">Standby All</button>
          </div>
        </div>
        <div
          v-for="m in ddcMonitors"
          :key="m.index"
          style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;padding:7px 10px;border-radius:7px;background:var(--surface-row);"
        >
          <div style="font-size:11.8px;">
            <strong style="color:var(--text-main);">{{ m.description }}</strong>
            <span class="badge" :class="m.ddcSupported ? 'badge-emerald' : 'badge-amber'" style="margin-left:6px;">
              {{ m.ddcSupported ? `DDC/CI Live • ${m.inputLabel}` : 'DDC/CI Off / TV HDMI' }}
            </span>
          </div>
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <label style="display:inline-flex;align-items:center;gap:5px;font-size:11.3px;color:var(--text-muted);">
              Bri {{ m.draftBri }}%
              <input type="range" min="0" max="100" v-model.number="m.draftBri" style="width:90px;" />
            </label>
            <button class="btn btn-sm btn-emerald" :disabled="ddcBusy" @click="setUniversalDdc(m, 'brightness', m.draftBri)">Set Bri</button>
            <label style="display:inline-flex;align-items:center;gap:5px;font-size:11.3px;color:var(--text-muted);">
              Con {{ m.draftCon }}%
              <input type="range" min="0" max="100" v-model.number="m.draftCon" style="width:76px;" />
            </label>
            <button class="btn btn-sm btn-teal" :disabled="ddcBusy" @click="setUniversalDdc(m, 'contrast', m.draftCon)">Set Con</button>
            <button class="btn btn-sm btn-cyan" :disabled="ddcBusy" @click="setUniversalDdc(m, 'input', 'dp1')">DP 1</button>
            <button class="btn btn-sm btn-cyan" :disabled="ddcBusy" @click="setUniversalDdc(m, 'input', 'hdmi1')">HDMI 1</button>
            <button class="btn btn-sm btn-cyan" :disabled="ddcBusy" @click="setUniversalDdc(m, 'input', 'hdmi2')">HDMI 2</button>
          </div>
        </div>

        <!-- Desk Display White Point (Color Temperature) — AMD ADL2 + DDC/CI Fallback (Works Even With Windows HDR ON!) -->
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;padding:7px 10px;border-radius:7px;background:var(--surface-row);">
          <div style="font-size:11.8px;">
            <strong style="color:var(--text-main);">Display White Point (Color Temperature)</strong>
            <span class="badge" :class="colorTemp.adlSupported ? 'badge-cyan' : 'badge-amber'" style="margin-left:6px;">
              {{ colorTemp.liveKelvin ? `${colorTemp.liveKelvin}K Live` : `${colorTemp.savedKelvin}K Saved` }}
              {{ colorTemp.adlSupported ? '• AMD ADL2' : '• DDC/CI' }}
            </span>
            <div style="font-size:10.8px;color:var(--text-muted);margin-top:2px;">
              6500K (D65) is warm studio cinema reference • 7500K removes yellow tint for crisp whites (TV stays untouched)
            </div>
          </div>
          <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-amber" :disabled="colorTemp.busy" @click="applyColorTemp(5000)">5000K Warm</button>
            <button class="btn btn-sm btn-teal" :disabled="colorTemp.busy" @click="applyColorTemp(6500)">6500K Studio (D65)</button>
            <button class="btn btn-sm btn-cyan" :disabled="colorTemp.busy" @click="applyColorTemp(7500)">7500K Crisp Cool</button>
            <button class="btn btn-sm btn-purple" :disabled="colorTemp.busy" @click="applyColorTemp(8200)">8200K Cool</button>
            <label style="display:inline-flex;align-items:center;gap:5px;font-size:11.3px;color:var(--text-muted);">
              {{ colorTemp.draftKelvin }}K
              <input type="range" min="4000" max="10000" step="100" v-model.number="colorTemp.draftKelvin" style="width:92px;" />
            </label>
            <button class="btn btn-sm btn-emerald" :disabled="colorTemp.busy" @click="applyColorTemp(colorTemp.draftKelvin)">Apply</button>
          </div>
        </div>
      </div>
    </div>

    <!-- HDR CONFLICT AUTO-GUARD, VULKAN RESHADE LAYER & DISPLAY-AWARE PEAK-NITS SYNC -->
    <div v-if="hdrAudit" class="grid-2" style="margin-bottom:16px;">
      <div class="card accent-emerald">
        <div class="card-title">
          <span>HDR Conflict Auto-Guard &amp; Global Vulkan ReShade Layer</span>
          <span class="badge" :class="hdrAudit.conflictCount === 0 ? 'badge-emerald' : 'badge-rose'">
            {{ hdrAudit.conflictCount === 0 ? '✓ 0 Auto HDR Conflicts' : `${hdrAudit.conflictCount} Conflict(s)` }}
          </span>
        </div>
        <div class="card-sub">
          Tracking <strong>{{ hdrAudit.installedHdrGames }}</strong> RenoDX/Luma 16-bit HDR installs •
          Global Vulkan ReShade Layer (DOOM Eternal &amp; Cemu BOTW):
          <strong :style="hdrAudit.vulkanLayerEnabled ? 'color:var(--text-emerald);' : 'color:var(--text-gold);'">{{ hdrAudit.vulkanLayerEnabled ? 'ACTIVE ✓' : 'Not Registered' }}</strong>
        </div>
        <div v-if="hdrAudit.conflicts?.length" style="display:flex;flex-direction:column;gap:4px;margin-bottom:8px;">
          <div v-for="c in hdrAudit.conflicts" :key="c.exePath || c.game" style="display:flex;justify-content:space-between;align-items:center;gap:6px;font-size:11.5px;color:var(--text-rose);padding:4px 7px;background:var(--surface-row);border-radius:6px;">
            <span>Conflict: <strong>{{ c.game }}</strong></span>
            <button class="btn btn-sm btn-emerald" style="padding:2px 7px;font-size:10.5px;" :disabled="hdrBusy" @click="fixAutoHdrConflicts(c.exePath, false)">Fix This Game</button>
          </div>
        </div>
        <div class="setting-row" style="margin-bottom:8px;">
          <div>
            <div class="setting-label">Automatic Boot Guard Against Auto-HDR Double Tone-Mapping</div>
            <div class="setting-hint">Disables Windows Auto-HDR per-exe only on games that already have native 16-bit RenoDX / Luma HDR mods</div>
          </div>
          <label class="switch">
            <input type="checkbox" v-model="nitsCfg.autoHdrGuardOnBoot" @change="saveNitsConfig" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="btn-row">
          <button class="btn btn-emerald" :disabled="hdrBusy" @click="fixAutoHdrConflicts('', false)">Fix All Conflicts</button>
          <button class="btn btn-sm btn-amber" :disabled="hdrBusy" @click="fixAutoHdrConflicts('', true)">Restore Auto-HDR All</button>
          <button class="btn btn-cyan" @click="loadHdrAudit"><BreezeIcon name="refresh" :size="12" /> Re-Audit</button>
        </div>
      </div>

      <div class="card accent-gold">
        <div class="card-title">
          <span>Display-Aware HDR Peak-Nits Auto-Sync ({{ store.dash?.profile?.deskDisplayLabel || 'Desk OLED' }} ↔ {{ store.dash?.profile?.tvDisplayLabel || 'TV' }})</span>
          <label class="switch" title="Auto-sync peak nits whenever switching between 32&quot; Desk and 48&quot; LG TV"><input type="checkbox" v-model="nitsCfg.autoSyncOnDisplaySwitch" @change="saveNitsConfig" /><span class="slider-tog"></span></label>
        </div>
        <div class="card-sub">
          Updates Lies of P &amp; UE <code>HDRDisplayOutputNits</code>, RenoDX (<code>ToneMapPeakNits</code> / <code>toneMapPeakNits</code> in <code>[renodx-preset1]</code>), Luma (<code>ScenePeakWhite</code> in <code>[Luma]</code>), MPC-VR <code>HdrDisplayNits</code>, and mpv Neural 4K <code>target-peak</code> automatically while skipping running games.
          <span v-if="nitsCfg.lastSyncedTarget" style="color:var(--text-cyan);"> Last: {{ nitsCfg.lastSyncedTarget }} ({{ nitsCfg.lastSyncedFileCount }} targets)</span>
        </div>
        <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;">
          <label style="font-size:12px;">4K 240Hz: <input type="number" class="input" v-model.number="nitsCfg.desk32PeakNits" style="width:72px;padding:4px 6px;" @change="saveNitsConfig" /></label>
          <label style="font-size:12px;">1080p 480Hz: <input type="number" class="input" v-model.number="nitsCfg.desk480PeakNits" style="width:72px;padding:4px 6px;" @change="saveNitsConfig" /></label>
          <label style="font-size:12px;">{{ store.dash?.profile?.tvDisplayLabel || 'TV' }}: <input type="number" class="input" v-model.number="nitsCfg.tv48PeakNits" style="width:72px;padding:4px 6px;" @change="saveNitsConfig" /></label>
        </div>
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" :disabled="hdrBusy" @click="syncNitsNow('Desk')">4K 240Hz ({{ nitsCfg.desk32PeakNits }})</button>
          <button class="btn btn-sm btn-copper" :disabled="hdrBusy" @click="syncNitsNow('FHD480')">480Hz ({{ nitsCfg.desk480PeakNits }})</button>
          <button class="btn btn-sm btn-gold" :disabled="hdrBusy" @click="syncNitsNow('TV')">{{ store.dash?.profile?.tvDisplayLabel || 'TV' }} ({{ nitsCfg.tv48PeakNits }})</button>
        </div>
      </div>
    </div>

    <!-- Collapsible Unified In-Game Overlays Deck -->
    <div v-if="showOverlays && store.overlaysState" class="card accent-lime" style="margin-bottom:16px;">
      <div class="card-title">
        <span>Unified In-Game &amp; Cinema Overlays Deck</span>
        <div class="btn-row">
          <button class="btn btn-sm btn-purple" @click="cleanAllOverlaysNow">1-Click Clean All HUDs</button>
          <button class="btn btn-sm btn-emerald" @click="overlayUpdate('fixHotkeyCollisions')">Fix Hotkey Collisions</button>
          <button class="btn btn-sm btn-copper" @click="launchTool('capframex')">CapFrameX</button>
        </div>
      </div>
      <div class="grid-2" style="margin-bottom:0;">
        <div>
          <div class="setting-row"><div><div class="setting-label">Silence Special K 20s Startup Banner (All 22 Games)</div></div><label class="switch"><input type="checkbox" :checked="!!store.overlaysState.specialK?.bannerSilenced" @change="overlayUpdate('specialKBanner', { silence: $event.target.checked })" /><span class="slider-tog"></span></label></div>
          <div class="setting-row"><div><div class="setting-label">Special K Global Telemetry OSD</div></div><label class="switch"><input type="checkbox" :checked="!!store.overlaysState.specialK?.showOsd" @change="overlayUpdate('specialKOsd', { enable: $event.target.checked })" /><span class="slider-tog"></span></label></div>
          <div class="setting-row"><div><div class="setting-label">OptiScaler Top-Left "FSR4" Watermark</div></div><label class="switch"><input type="checkbox" :checked="(store.overlaysState.optiScaler?.watermarksActiveCount || 0) > 0" @change="overlayUpdate('optiScalerWatermarks', { enable: $event.target.checked })" /><span class="slider-tog"></span></label></div>
        </div>
        <div>
          <div class="setting-row"><div><div class="setting-label">RenoDX / ReShade Top-Right FPS</div></div><div class="btn-row"><button class="btn btn-sm btn-amber" @click="overlayUpdate('renoDxFps', { enable: false })">Hide All</button><button class="btn btn-sm btn-cyan" @click="overlayUpdate('renoDxFps', { enable: true })">Show FPS</button></div></div>
          <div class="setting-row"><div><div class="setting-label">AMD Adrenalin Metrics Overlay</div></div><label class="switch"><input type="checkbox" :checked="!!store.overlaysState.amd?.metricsOverlay" @change="overlayUpdate('amdMetrics', { enable: $event.target.checked })" /><span class="slider-tog"></span></label></div>
          <div class="setting-row"><div><div class="setting-label">ShaderBeam 480Hz CRT Startup Banner</div></div><label class="switch"><input type="checkbox" :checked="!!store.overlaysState.shaderBeam?.showStartupBanner" @change="overlayUpdate('shaderBeamBanner', { enable: $event.target.checked })" /><span class="slider-tog"></span></label></div>
        </div>
      </div>
    </div>

    <div v-if="showOledHardwareDeck" class="grid-2">
      <!-- Smart TV / Couch OLED -->
      <div class="card accent-gold">
        <div class="card-title">
          <span>{{ store.dash?.profile?.tvName || 'OLED TV' }}</span>
          <span class="badge" :class="store.dash?.tv?.reachable ? 'badge-emerald' : 'badge-amber'">
            {{ store.dash?.tv?.reachable ? 'LAN Online' : 'Standby (Wake via WoL)' }}
          </span>
        </div>
        <div class="card-sub">
          {{ store.dash?.tv ? `${store.dash.tv.name} • IP ${store.dash.tv.ip} • MAC ${store.dash.tv.mac} • LGTVsvc: ${store.dash.tv.serviceStatus}` : 'HDMI 2.1 4K 120Hz VRR' }}
        </div>
        <div v-if="store.dash?.tv?.paired && !store.dash?.tv?.reachable" style="margin-bottom:8px;padding:7px 9px;border-radius:7px;background:var(--surface-row);border:1px solid rgba(251,191,36,0.35);font-size:11.3px;color:var(--text-amber);">
          <strong>Wi-Fi / Standby Status:</strong> {{ store.dash.tv.name }} ({{ store.dash.tv.ip || 'LAN' }}) is currently in deep standby or offline from Wi-Fi. Windows HDMI switching cuts video signal immediately, while automatic WebOS TV Power-Off &amp; Wake-on-Wi-Fi require the TV's Wi-Fi to be connected to your router.
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Auto Power-Off TV When Switching Back to Desk (Ctrl+Alt+T)</div>
            <div class="setting-hint">Recommended ON • Works via UCC directly without waking the TV on PC boot</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="store.dash?.profile?.autoPowerOffTvOnDeskSwitch !== false" @change="saveTvBoot({ autoPowerOffOnDeskSwitch: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">LGTV Companion Background Boot/Sleep Sync (LGTVsvc Auto-Power)</div>
            <div class="setting-hint">Recommended OFF • Keep OFF so PC boot never wakes your TV automatically (Ctrl+Alt+T still wakes &amp; turns it off on demand)</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="!!store.dash?.tv?.deviceEnabled" @change="saveTvBoot({ syncWithDisplayTopology: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Also Wake TV on Every PC Boot (Even When Booting on Desk)</div>
            <div class="setting-hint">Keep OFF if you only want the TV turning on when you switch to TV (Ctrl+Alt+T)</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="!!store.dash?.tv?.wakeOnEveryPcBoot" @change="saveTvBoot({ autoTurnOnWithPc: $event.target.checked, syncWithDisplayTopology: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Safe HDMI Power-Off Guard (Protect Netflix / Other Inputs)</div>
            <div class="setting-hint">Never shuts off TV if someone is watching Netflix, YouTube, or another HDMI input</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="!!store.dash?.tv?.safeHdmiPowerOff" @change="saveTvBoot({ safeHdmiPowerOff: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Auto-Blank LG OLED Screen When Idle (Keep Audio On)</div>
            <div class="setting-hint">Turns off OLED panel pixels after idle minutes while keeping WebOS &amp; audio active</div>
          </div>
          <div style="display:flex;align-items:center;gap:8px;">
            <input
              type="number"
              min="1"
              max="180"
              class="input"
              style="width:68px;padding:3px 7px;font-size:11.8px;"
              :value="store.dash?.tv?.blankIdleMin ?? 10"
              title="Idle minutes before blanking LG TV screen"
              @change="saveTvBoot({ blankIdleMin: Math.max(1, Number($event.target.value) || 10) })"
            />
            <span style="font-size:11px;color:var(--text-muted);">min</span>
            <label class="switch">
              <input type="checkbox" :checked="!!store.dash?.tv?.blankWhenIdle" @change="saveTvBoot({ blankWhenIdle: $event.target.checked })" />
              <span class="slider-tog"></span>
            </label>
          </div>
        </div>
        <div class="btn-row" style="margin:12px 0 10px;">
          <button class="btn btn-emerald" @click="tvCmd('wake')">Power ON</button>
          <button class="btn btn-rose" @click="tvCmd('powerOff')">Power OFF</button>
          <button class="btn btn-gold" @click="tvCmd('screenOff')">Blank Screen (Audio On)</button>
          <button class="btn btn-amber" @click="tvCmd('screenOn')">Unblank</button>
          <button class="btn btn-cyan" @click="runLgSubnetScan">LG Subnet Scan</button>
        </div>
        <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" @click="tvCmd('pictureMode', 'hdrGame')">Game Optimizer (4.5ms)</button>
          <button class="btn btn-sm btn-gold" @click="tvCmd('pictureMode', 'hdrFilmMaker')">Filmmaker Mode (24p)</button>
          <button class="btn btn-sm btn-gold" @click="tvCmd('hdrDynamicTonemapping', 'HGIG')">HGiG Accurate</button>
          <button class="btn btn-sm btn-gold" @click="tvCmd('hdrDynamicTonemapping', 'on')">DTM Bright</button>
          <button class="btn btn-sm btn-copper" @click="tvCmd('freesyncinfo')">VRR FPS Popup</button>
        </div>
        <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;gap:5px;">
          <button v-for="n in [1, 2, 3, 4]" :key="n" class="btn btn-sm btn-indigo" :disabled="lgExtBusy" @click="lgTvExtended('set_hdmi', String(n))">
            HDMI {{ n }}
          </button>
          <button class="btn btn-sm btn-emerald" :disabled="lgExtBusy" @click="lgTvExtended('freesync_vrr', 'on')">
            FreeSync VRR ON
          </button>
          <button class="btn btn-sm btn-teal" :disabled="lgExtBusy" @click="lgTvExtended('hdmi_pc_mode', 'on')">
            PC 4:4:4 ON
          </button>
        </div>
        <div class="grid-2" style="margin-bottom:0;grid-template-columns:1fr 1fr;">
          <div class="slider-group">
            <div class="slider-head"><span>LG OLED Pixel Brightness</span><span>{{ tvBri }}</span></div>
            <input type="range" style="width:100%;" min="0" max="100" v-model.number="tvBri" @change="tvCmd('backlight', tvBri)" />
          </div>
          <div class="slider-group">
            <div class="slider-head"><span>LG TV Speaker Volume</span><span>{{ tvVol }}</span></div>
            <input type="range" style="width:100%;" min="0" max="100" v-model.number="tvVol" @change="tvCmd('volume', tvVol)" />
          </div>
        </div>
      </div>

      <!-- Primary Desk Monitor -->
      <div class="card accent-cyan">
        <div class="card-title">
          <span>{{ store.dash?.profile?.deskDisplayLabel || 'Desk OLED Monitor' }}</span>
          <span class="badge badge-cyan">{{ ddcStatus }}</span>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Dual-Mode Refresh Scalar (FrameRateBoost)</div>
            <div class="setting-hint">4K 240Hz = 8.3 MP crispness • 1080p 480Hz = 2.08 ms esports/CRT clarity</div>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-cyan" @click="sysToggle('monitorDualMode', { mode: '4K' })">4K 240Hz</button>
            <button class="btn btn-sm btn-copper" @click="sysToggle('monitorDualMode', { mode: '480' })">1080p 480Hz</button>
          </div>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">OLED Uniform Brightness (Anti-ABL Steady Desktop)</div>
            <div class="setting-hint">Uniform brightness reduces changes in large white areas and can limit peaks. Check the selected picture mode and use your measured calibration.</div>
          </div>
          <label class="switch"><input type="checkbox" :checked="ddc.OledUniformBrightness === 1" @change="setOledReg('OledUniformBrightness', $event.target.checked ? 1 : 0)" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">OLED Outer Edge Dimming (Vignette)</div>
            <div class="setting-hint">Recommended OFF — ON darkens outer screen borders in movies &amp; games</div>
          </div>
          <label class="switch"><input type="checkbox" :checked="ddc.OledOuterDimming === 1" @change="setOledReg('OledOuterDimming', $event.target.checked ? 1 : 0)" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">OLED Global Dimming</div>
            <div class="setting-hint">Recommended OFF during HDR gaming &amp; movies — ON dims overall panel whites</div>
          </div>
          <label class="switch"><input type="checkbox" :checked="ddc.OledGlobalDimming === 1" @change="setOledReg('OledGlobalDimming', $event.target.checked ? 1 : 0)" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">OLED Screen Dimming</div>
            <div class="setting-hint">Recommended OFF when active curtain shield is enabled — prevents dull/warm desktop whites</div>
          </div>
          <label class="switch"><input type="checkbox" :checked="ddc.OledScreenDimming === 1" @change="setOledReg('OledScreenDimming', $event.target.checked ? 1 : 0)" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div><div class="setting-label">Front Bezel Glowing ROG Power LED</div></div>
          <label class="switch"><input type="checkbox" :checked="ddc.PowerIndicator === 1" @change="setOledReg('PowerIndicator', $event.target.checked ? 1 : 0)" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div class="setting-label">Hardware Neo Proximity Sensor</div>
          <select class="select" :value="ddc.ProximityDistance" @change="setOledReg('ProximityDistance', Number($event.target.value))">
            <option :value="0">OFF (Cinema-Safe Software Curtain Only)</option>
            <option :value="3">Short Range (60 cm)</option>
            <option :value="2">Medium Range (90 cm)</option>
            <option :value="1">Wide Range (120 cm)</option>
          </select>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Native 0-Nit OLED Burn-In Shield</div>
            <div class="setting-hint">Cinema &amp; audio safe C# curtain configured in Automations</div>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-cyan" @click="sysToggle('oledIdleGuard', { action: 'TestNow' })">Preview 2.5s</button>
            <button class="btn btn-sm btn-cyan" @click="navigateToFeature({ tab: 'tab-customize', subTab: 'hotkeys_remote' })">Configure Shield →</button>
          </div>
        </div>
      </div>
    </div>
    <div v-else class="card accent-cyan">
      <div class="card-title">
        <span>LCD / Non-OLED Display Profile Active</span>
        <button class="btn btn-sm btn-gold" @click="showVendorOledPanels = true">Show LG WebOS &amp; OLED Hardware Controls</button>
      </div>
      <div class="card-sub" style="margin-bottom:0;">
        OLED Burn-In Shield and vendor OLED VCP subpixel controls are automatically hidden on LCD panels so everything stays safe and clean out of the box. You can inspect or override this anytime in <strong>System → Customize → Household &amp; Displays</strong>.
      </div>
    </div>
    <FullScreenControlSuitePanel />
  </section>
</template>
