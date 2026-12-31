<script setup>
import { ref, onMounted } from 'vue';
import { api, notify } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';

const activeTab = ref('modes');
const loading = ref(false);
const busy = ref(false);

const monitors = ref([]);
const nightLight = ref({ active: false, scheduleEnabled: false, startHour: 21, startMin: 0, endHour: 7, endMin: 0, strengthPct: 32 });
const gpuColor = ref({ supported: false, monitorName: '', brightness: 0, contrast: 100, saturation: 100, hue: 0, colorTemp: 6500 });
const oledCare = ref({ supported: false, registers: {} });
const powerAndVrr = ref({ vrrEnabled: null, sleepMinutes: 0, currentWallpaper: '', isOledBlackWallpaper: false, canRestoreWallpaper: false });

async function refresh(includeDdc = true) {
  loading.value = true;
  try {
    const r = await api(`/api/display/full/status?ddc=${includeDdc ? '1' : '0'}`);
    if (r?.ok) {
      monitors.value = (r.monitors || []).map(m => ({
        ...m,
        draftMode: `${m.width}x${m.height}@${m.hz}`,
        draftOrient: m.orientation || 0,
        draftDpi: m.dpiPercent || 100,
        draftSdrNits: m.sdrWhiteNits || 200,
        draftSdrIcc: m.sdrIccProfile || '',
        draftHdrIcc: m.hdrIccProfile || ''
      }));
      if (r.nightLight) nightLight.value = { ...r.nightLight };
      if (r.gpuColor) gpuColor.value = { ...gpuColor.value, ...r.gpuColor };
      if (r.oledCare) oledCare.value = { ...r.oledCare };
      if (r.powerAndVrr) powerAndVrr.value = { ...r.powerAndVrr };
    }
  } finally {
    loading.value = false;
  }
}

async function applyMode(m) {
  const [wh, hzStr] = String(m.draftMode || '').split('@');
  const [wStr, hStr] = String(wh || '').split('x');
  busy.value = true;
  try {
    const r = await api('/api/display/full/mode', {
      gdiName: m.gdiName,
      width: Number(wStr),
      height: Number(hStr),
      hz: Number(hzStr),
      orientation: Number(m.draftOrient)
    });
    notify(r?.message || 'Updated monitor mode.', !r?.ok);
    if (r?.ok) await refresh(false);
  } finally {
    busy.value = false;
  }
}

async function applyDpi(m) {
  busy.value = true;
  try {
    const r = await api('/api/display/full/dpi', { gdiName: m.gdiName, scalePercent: Number(m.draftDpi) });
    notify(r?.message || 'Updated DPI scaling.', !r?.ok);
    if (r?.ok) await refresh(false);
  } finally {
    busy.value = false;
  }
}

async function applySdrWhite(m) {
  busy.value = true;
  try {
    const r = await api('/api/display/full/sdr-white', { gdiName: m.gdiName, nits: Number(m.draftSdrNits) });
    notify(r?.message || 'Check Windows SDR white level.', !r?.ok);
    await refresh(false);
  } finally {
    busy.value = false;
  }
}

async function applyAcm(m, enabled) {
  busy.value = true;
  try {
    const r = await api('/api/display/full/acm', { gdiName: m.gdiName, enabled });
    notify(r?.message || 'Updated Windows ACM.', !r?.ok);
    await refresh(false);
  } finally {
    busy.value = false;
  }
}

async function applyIcc(m, isHdr, profile) {
  busy.value = true;
  try {
    const r = await api('/api/display/full/icc', { icmSubKey: m.icmSubKey, isHdr, profile });
    notify(r?.message || 'Updated ICC profile.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function applyNightLight(patch = {}) {
  busy.value = true;
  try {
    const payload = {
      active: patch.active ?? nightLight.value.active,
      scheduleEnabled: patch.scheduleEnabled ?? nightLight.value.scheduleEnabled,
      startHour: Number(patch.startHour ?? nightLight.value.startHour),
      startMin: Number(patch.startMin ?? nightLight.value.startMin),
      endHour: Number(patch.endHour ?? nightLight.value.endHour),
      endMin: Number(patch.endMin ?? nightLight.value.endMin),
      strengthPct: Number(patch.strengthPct ?? nightLight.value.strengthPct)
    };
    const r = await api('/api/display/full/night-light', payload);
    notify(r?.message || 'Updated Windows Night Light.', !r?.ok);
    if (r?.nightLight) nightLight.value = { ...r.nightLight };
  } finally {
    busy.value = false;
  }
}

async function applyGpuColor(reset = false) {
  busy.value = true;
  try {
    const payload = reset
      ? { reset: true }
      : {
          brightness: Number(gpuColor.value.brightness),
          contrast: Number(gpuColor.value.contrast),
          saturation: Number(gpuColor.value.saturation),
          hue: Number(gpuColor.value.hue),
          colorTemp: Number(gpuColor.value.colorTemp)
        };
    const r = await api('/api/display/full/gpu-color', payload);
    notify(r?.message || 'Updated GPU display color.', !r?.ok);
    if (r?.gpuColor) gpuColor.value = { ...gpuColor.value, ...r.gpuColor };
  } finally {
    busy.value = false;
  }
}

async function setOledCare(property, value) {
  busy.value = true;
  try {
    const r = await api('/api/display/full/oled-care', { property, value: String(value) });
    notify(r?.message || `Updated ${property}.`, !r?.ok);
    if (r?.ok) oledCare.value.registers[property] = property === 'Gamma' ? String(value) : Number(value);
  } finally {
    busy.value = false;
  }
}

async function triggerPixelClean() {
  if (!(await askConfirm('Run OLED Pixel Cleaning now? Your monitor will briefly turn off for several minutes.', 'OLED Pixel Cleaning'))) return;
  await setOledCare('OledPixelClean', 1);
}

async function setVrr(enabled) {
  busy.value = true;
  try {
    const r = await api('/api/display/full/vrr', { enabled });
    notify(r?.message || 'Updated Global VRR.', !r?.ok);
    await refresh(false);
  } finally {
    busy.value = false;
  }
}

async function setSleepTimeout(minutes) {
  busy.value = true;
  try {
    const r = await api('/api/display/full/sleep-timeout', { minutes: Number(minutes) });
    notify(r?.message || 'Updated screen timeout.', !r?.ok);
    if (r?.ok) powerAndVrr.value.sleepMinutes = Number(minutes);
  } finally {
    busy.value = false;
  }
}

async function toggleBlackWallpaper(pureBlack) {
  busy.value = true;
  try {
    const r = await api('/api/display/full/wallpaper-black', { pureBlack });
    notify(r?.message || 'Updated wallpaper.', !r?.ok);
    if (r?.ok) await refresh(false);
  } finally {
    busy.value = false;
  }
}

onMounted(() => refresh(true));
</script>

<template>
  <div class="card accent-cyan" style="margin-top:16px;">
    <div class="card-title">
      <span>Complete Screen Control Studio (All Monitors)</span>
      <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
        <button class="btn btn-sm" :class="activeTab === 'modes' ? 'btn-cyan' : ''" @click="activeTab = 'modes'">Modes, Scale &amp; HDR</button>
        <button class="btn btn-sm" :class="activeTab === 'color' ? 'btn-purple' : ''" @click="activeTab = 'color'">GPU Color &amp; ICC</button>
        <button class="btn btn-sm" :class="activeTab === 'night' ? 'btn-amber' : ''" @click="activeTab = 'night'">Night Light, VRR &amp; Power</button>
        <button class="btn btn-sm" :class="activeTab === 'oled' ? 'btn-teal' : ''" @click="activeTab = 'oled'">OLED Care &amp; Picture</button>
        <button class="btn btn-sm" :disabled="loading" @click="refresh(true)">{{ loading ? '...' : 'Refresh' }}</button>
      </div>
    </div>

    <!-- 1. Modes, DPI Scaling, Rotation, SDR White Level & ACM -->
    <div v-if="activeTab === 'modes'" style="display:flex;flex-direction:column;gap:10px;">
      <div v-for="m in monitors" :key="m.gdiName" style="padding:10px;border-radius:8px;background:var(--surface-row);display:flex;flex-direction:column;gap:8px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
          <div>
            <strong>{{ m.friendlyName }}</strong>
            <span class="badge badge-cyan" style="margin-left:6px;">{{ m.gdiName }} • {{ m.width }}×{{ m.height }} @ {{ m.hz }} Hz</span>
            <span class="badge" :class="m.hdrEnabled ? 'badge-emerald' : 'badge-amber'" style="margin-left:6px;">{{ m.hdrEnabled==null ? 'Color mode unknown' : m.hdrEnabled ? 'HDR active' : m.wideActive ? 'Wide color active' : 'SDR' }}</span>
          </div>
          <label v-if="m.acmSupported" style="display:inline-flex;align-items:center;gap:6px;font-size:11.5px;cursor:pointer;">
            <span>Windows wide color preference</span>
            <input type="checkbox" :checked="m.acmEnabled" :disabled="busy" @change="applyAcm(m, $event.target.checked)" />
          </label>
        </div>

        <div style="display:flex;flex-wrap:wrap;gap:10px;align-items:center;">
          <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:5px;">
            Resolution &amp; Hz
            <select class="select" v-model="m.draftMode" style="min-width:170px;">
              <option v-for="md in m.modes" :key="`${md.width}x${md.height}@${md.hz}`" :value="`${md.width}x${md.height}@${md.hz}`">{{ md.label }}</option>
            </select>
          </label>
          <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:5px;">
            Orientation
            <select class="select" v-model.number="m.draftOrient">
              <option :value="0">0° Landscape</option>
              <option :value="1">90° Portrait</option>
              <option :value="2">180° Flipped</option>
              <option :value="3">270° Portrait Flipped</option>
            </select>
          </label>
          <button class="btn btn-sm btn-cyan" :disabled="busy" @click="applyMode(m)">Apply Mode</button>

          <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:5px;">
            Scale
            <select class="select" v-model.number="m.draftDpi">
              <option v-for="sc in m.dpiOptions" :key="sc" :value="sc">{{ sc }}%</option>
            </select>
          </label>
          <button class="btn btn-sm btn-teal" :disabled="busy" @click="applyDpi(m)">Apply Scale</button>
        </div>

        <div v-if="m.hdrPreference!=null && m.hdrEnabled!==m.hdrPreference" class="setting-hint">The Windows HDR preference differs from the active mode. Refresh after changing displays.</div>
        <div v-if="m.hdrEnabled" style="display:flex;flex-wrap:wrap;gap:10px;align-items:center;">
          <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:8px;flex:1;min-width:260px;">
            <span>SDR content white · Windows {{ m.sdrWhiteNits == null ? 'unavailable' : m.sdrWhiteNits + ' nits' }} · target <strong>{{ m.draftSdrNits }} nits</strong></span>
            <input type="range" min="80" max="480" step="20" v-model.number="m.draftSdrNits" style="flex:1;max-width:220px;" />
          </label>
          <button class="btn btn-sm btn-emerald" :disabled="busy" @click="applySdrWhite(m)">Apply SDR Nits</button>
        </div>
      </div>
    </div>

    <!-- 2. Full GPU Color Controls (AMD ADL2) & Per-Monitor ICC Profiles -->
    <div v-else-if="activeTab === 'color'" style="display:flex;flex-direction:column;gap:12px;">
      <div style="padding:10px;border-radius:8px;background:var(--surface-row);">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:8px;">
          <strong>GPU Hardware Display Color Controls ({{ gpuColor.supported ? gpuColor.monitorName : 'Unavailable' }})</strong>
          <div class="btn-row">
            <button class="btn btn-sm btn-amber" :disabled="busy || !gpuColor.supported" @click="applyGpuColor(true)">Reset Defaults</button>
            <button class="btn btn-sm btn-emerald" :disabled="busy || !gpuColor.supported" @click="applyGpuColor(false)">Apply GPU Color</button>
          </div>
        </div>
        <div v-if="gpuColor.supported" class="grid-2" style="gap:10px;margin-bottom:0;">
          <label style="font-size:11.8px;">Brightness ({{ gpuColor.brightness }})<input type="range" min="-100" max="100" v-model.number="gpuColor.brightness" style="width:100%;" /></label>
          <label style="font-size:11.8px;">Contrast ({{ gpuColor.contrast }}%)<input type="range" min="0" max="200" v-model.number="gpuColor.contrast" style="width:100%;" /></label>
          <label style="font-size:11.8px;">Saturation / Vibrance ({{ gpuColor.saturation }}%)<input type="range" min="0" max="200" v-model.number="gpuColor.saturation" style="width:100%;" /></label>
          <label style="font-size:11.8px;">Hue ({{ gpuColor.hue }}°)<input type="range" min="-30" max="30" v-model.number="gpuColor.hue" style="width:100%;" /></label>
          <label style="font-size:11.8px;grid-column:1 / -1;">White Point ({{ gpuColor.colorTemp }}K)<input type="range" min="4000" max="10000" step="100" v-model.number="gpuColor.colorTemp" style="width:100%;" /></label>
        </div>
        <div v-else class="setting-hint">AMD ADL2 GPU color sliders are active on AMD Radeon GPUs; on NVIDIA/Intel use Display White Point DDC/CI presets above.</div>
      </div>

      <div v-for="m in monitors" :key="`icc-${m.gdiName}`" style="padding:10px;border-radius:8px;background:var(--surface-row);display:flex;flex-direction:column;gap:8px;">
        <strong>{{ m.friendlyName }} — Windows ICC Color Profiles</strong>
        <div style="display:flex;flex-wrap:wrap;gap:10px;align-items:center;">
          <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:5px;">
            SDR ICC
            <select class="select" v-model="m.draftSdrIcc" style="max-width:260px;">
              <option value="">System Default</option>
              <option v-for="p in m.availableIccProfiles" :key="`s-${p}`" :value="p">{{ p }}</option>
            </select>
          </label>
          <button class="btn btn-sm btn-teal" :disabled="busy || !m.icmSubKey" @click="applyIcc(m, false, m.draftSdrIcc)">Set SDR ICC</button>

          <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:5px;">
            HDR ICC
            <select class="select" v-model="m.draftHdrIcc" style="max-width:260px;">
              <option value="">System Default</option>
              <option v-for="p in m.availableIccProfiles" :key="`h-${p}`" :value="p">{{ p }}</option>
            </select>
          </label>
          <button class="btn btn-sm btn-cyan" :disabled="busy || !m.icmSubKey" @click="applyIcc(m, true, m.draftHdrIcc)">Set HDR ICC</button>
        </div>
      </div>
    </div>

    <!-- 3. Night Light, Global VRR, Screen Sleep Timeout & Pure Black OLED Wallpaper -->
    <div v-else-if="activeTab === 'night'" style="display:flex;flex-direction:column;gap:10px;">
      <div style="padding:10px;border-radius:8px;background:var(--surface-row);display:flex;flex-direction:column;gap:8px;">
        <div class="setting-row">
          <div>
            <div class="setting-label">Windows Night Light (Blue-Light Filter)</div>
            <div class="setting-hint">Directly toggles Windows 11 Night Light state, warmth strength, and evening schedule</div>
          </div>
          <label class="switch"><input type="checkbox" :checked="nightLight.active" :disabled="busy" @change="applyNightLight({ active: $event.target.checked })" /><span class="slider-tog"></span></label>
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:10px;align-items:center;">
          <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:6px;">
            <input type="checkbox" v-model="nightLight.scheduleEnabled" />
            <span>Schedule</span>
          </label>
          <label style="font-size:11.5px;">From <input type="number" class="input" min="0" max="23" v-model.number="nightLight.startHour" style="width:56px;padding:3px 6px;" /> h</label>
          <label style="font-size:11.5px;">To <input type="number" class="input" min="0" max="23" v-model.number="nightLight.endHour" style="width:56px;padding:3px 6px;" /> h</label>
          <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:6px;">
            Warmth {{ nightLight.strengthPct }}%
            <input type="range" min="0" max="100" v-model.number="nightLight.strengthPct" style="width:120px;" />
          </label>
          <button class="btn btn-sm btn-amber" :disabled="busy" @click="applyNightLight()">Save Night Light</button>
        </div>
      </div>

      <div style="padding:10px;border-radius:8px;background:var(--surface-row);display:flex;flex-direction:column;gap:8px;">
        <div class="setting-row">
          <div>
            <div class="setting-label">Windows VRR preference · {{ powerAndVrr.vrrEnabled == null ? 'Unconfirmed' : powerAndVrr.vrrEnabled ? 'On' : 'Off' }}</div>
            <div class="setting-hint">Applies to supported games. Use the monitor or TV menu to confirm active VRR. Compare fixed refresh if dark scenes flicker.</div>
          </div>
          <label class="switch"><input type="checkbox" :checked="powerAndVrr.vrrEnabled" :disabled="busy" @change="setVrr($event.target.checked)" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Screen Auto-Off Timeout (AC Power)</div>
            <div class="setting-hint">0 = Never turn off (recommended when using UCC's 0-nit OLED Burn-In Shield)</div>
          </div>
          <div class="btn-row">
            <select class="select" :value="powerAndVrr.sleepMinutes" @change="setSleepTimeout($event.target.value)">
              <option :value="0">Never</option>
              <option :value="5">5 min</option>
              <option :value="10">10 min</option>
              <option :value="15">15 min</option>
              <option :value="30">30 min</option>
              <option :value="60">60 min</option>
            </select>
          </div>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Pure #000000 OLED Black Desktop Wallpaper</div>
            <div class="setting-hint">{{ powerAndVrr.isOledBlackWallpaper ? 'Pure OLED Black active (0 nits, zero static wear)' : 'Custom image wallpaper active' }}</div>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-teal" :disabled="busy" @click="toggleBlackWallpaper(true)">Set Pure Black</button>
            <button class="btn btn-sm btn-cyan" :disabled="busy || !powerAndVrr.canRestoreWallpaper" @click="toggleBlackWallpaper(false)">Restore Wallpaper</button>
          </div>
        </div>
      </div>
    </div>

    <!-- 4. Extended ASUS OLED Care & Picture Registers -->
    <div v-else style="display:flex;flex-direction:column;gap:8px;">
      <div v-if="!oledCare.supported" class="setting-hint">ASUS dwc.exe DDC/CI utility not detected on this PC — extended OLED Care registers are shown automatically on supported monitors.</div>
      <template v-else>
        <div class="grid-2" style="gap:10px;margin-bottom:0;">
          <div style="padding:10px;border-radius:8px;background:var(--surface-row);display:flex;flex-direction:column;gap:6px;">
            <strong>OLED Panel Care &amp; Protection</strong>
            <div class="setting-row"><span>Logo Brightness Detection</span><label class="switch"><input type="checkbox" :checked="oledCare.registers.OledLogoDetection === 1" @change="setOledCare('OledLogoDetection', $event.target.checked ? 1 : 0)" /><span class="slider-tog"></span></label></div>
            <div class="setting-row"><span>Taskbar Brightness Detection</span><label class="switch"><input type="checkbox" :checked="oledCare.registers.OledTaskbarDetection === 1" @change="setOledCare('OledTaskbarDetection', $event.target.checked ? 1 : 0)" /><span class="slider-tog"></span></label></div>
            <div class="setting-row"><span>Boundary Detection</span><label class="switch"><input type="checkbox" :checked="oledCare.registers.OledBoundaryDetection === 1" @change="setOledCare('OledBoundaryDetection', $event.target.checked ? 1 : 0)" /><span class="slider-tog"></span></label></div>
            <div class="setting-row">
              <span>Screen Move (Pixel Shift)</span>
              <select class="select" :value="oledCare.registers.OledScreenMove ?? 0" @change="setOledCare('OledScreenMove', $event.target.value)">
                <option :value="0">OFF</option>
                <option :value="1">Light</option>
                <option :value="2">Moderate</option>
                <option :value="3">Strong</option>
              </select>
            </div>
            <div class="setting-row">
              <span>Pixel Cleaning Reminder (hrs)</span>
              <select class="select" :value="oledCare.registers.OledWarningTimer ?? 8" @change="setOledCare('OledWarningTimer', $event.target.value)">
                <option :value="0">OFF</option>
                <option :value="2">2 hrs</option>
                <option :value="4">4 hrs</option>
                <option :value="8">8 hrs</option>
              </select>
            </div>
            <div class="btn-row" style="margin-top:4px;">
              <button class="btn btn-sm btn-rose" :disabled="busy" @click="triggerPixelClean">Run OLED Pixel Clean Now</button>
            </div>
          </div>

          <div style="padding:10px;border-radius:8px;background:var(--surface-row);display:flex;flex-direction:column;gap:6px;">
            <strong>Picture Preset &amp; Gaming Scalar</strong>
            <div class="setting-row">
              <span>GameVisual Preset</span>
              <select class="select" :value="oledCare.registers.GameVisual ?? 5" @change="setOledCare('GameVisual', $event.target.value)">
                <option :value="1">Cinema</option>
                <option :value="2">Scenery</option>
                <option :value="3">sRGB</option>
                <option :value="4">User</option>
                <option :value="5">Racing</option>
                <option :value="6">RTS / RPG</option>
                <option :value="7">FPS</option>
                <option :value="8">MOBA</option>
                <option :value="9">Night Vision</option>
                <option :value="10">sRGB Calibration</option>
              </select>
            </div>
            <div class="setting-row">
              <span>Gamma</span>
              <select class="select" :value="oledCare.registers.Gamma ?? '2.2'" @change="setOledCare('Gamma', $event.target.value)">
                <option value="1.8">1.8</option>
                <option value="2.0">2.0</option>
                <option value="2.2">2.2</option>
                <option value="2.4">2.4</option>
                <option value="2.6">2.6</option>
              </select>
            </div>
            <div class="setting-row">
              <span>Input Range</span>
              <select class="select" :value="oledCare.registers.InputRange ?? 0" @change="setOledCare('InputRange', $event.target.value)">
                <option :value="0">Auto</option>
                <option :value="1">Full (0–255)</option>
                <option :value="2">Limited (16–235)</option>
              </select>
            </div>
            <div class="setting-row">
              <span>Shadow Boost</span>
              <select class="select" :value="oledCare.registers.ShadowBoost ?? 0" @change="setOledCare('ShadowBoost', $event.target.value)">
                <option :value="0">OFF</option>
                <option :value="1">Level 1</option>
                <option :value="2">Level 2</option>
                <option :value="3">Level 3</option>
              </select>
            </div>
            <div class="setting-row">
              <span>Sharpness ({{ oledCare.registers.Sharpness ?? 50 }})</span>
              <div style="display:inline-flex;gap:6px;align-items:center;">
                <input type="range" min="0" max="100" step="10" v-model.number="oledCare.registers.Sharpness" style="width:100px;" />
                <button class="btn btn-sm btn-teal" :disabled="busy" @click="setOledCare('Sharpness', oledCare.registers.Sharpness ?? 50)">Set</button>
              </div>
            </div>
            <div class="setting-row">
              <span>Crosshair</span>
              <select class="select" :value="oledCare.registers.Crosshair ?? 0" @change="setOledCare('Crosshair', $event.target.value)">
                <option :value="0">OFF</option>
                <option :value="1">Green</option>
                <option :value="11">Blue</option>
              </select>
            </div>
          </div>
        </div>
      </template>
    </div>
  </div>
</template>
