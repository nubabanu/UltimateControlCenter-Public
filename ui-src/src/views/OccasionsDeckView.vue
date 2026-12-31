<script setup>
import { ref, computed } from 'vue';
import {
  store, api, notify, runOccasion, loadOccasions, loadDashboard,
  sysToggle, launchTool, switchTab, navigateToFeature, executeCustomQuickButton,
  runAskGameCheck, gameCoverUrl, filmPosterUrl, ostCoverUrl, setAmbientAura
} from '../stores/appStore';
import BreezeIcon from '../components/BreezeIcon.vue';
import HomeCommandDeckPanel from '../components/HomeCommandDeckPanel.vue';
import { TOOLS_CATALOG } from '../data/toolsCatalog';
import { setViewPref } from '../utils/viewPrefs';
import { askConfirm } from '../composables/useConfirm';

const editingOcc = ref(null);
const showHiddenScenes = ref(false);
const biosConfirmOpen = ref(false);
const colorHex = ref('#e07828'); // Dynamic Lighting <input type="color"> binding
const rgbBri = ref(15);

const HUE_LIST = ['cyan', 'emerald', 'purple', 'gold', 'amber', 'rose', 'teal', 'indigo', 'copper', 'pink', 'lime'];
const ICON_LIST = ['zap', 'heart', 'users', 'film', 'volume-2', 'music', 'monitor', 'crosshair', 'moon', 'gamepad', 'tv', 'sparkles', 'sliders'];
const STEP_TYPES = [
  { id: 'display_mode', label: 'Switch Display Mode', placeholder: 'Internal, External, Extend, Clone, 480Hz, 240Hz' },
  { id: 'audio_matrix', label: 'Set Dual-Audio Matrix', placeholder: 'Solo, CoupleHeadphones, TvSpeakers, SplitDeskTv' },
  { id: 'audio_device', label: 'Set Default Audio Endpoint', placeholder: 'Exact or partial speaker/headset name' },
  { id: 'eq_preset', label: 'Apply Equalizer APO Preset', placeholder: 'neutral, cinema, footsteps, music, night' },
  { id: 'gpu_profile', label: 'Apply GPU Power Profile', placeholder: 'Tuned, Quiet, or Stock' },
  { id: 'hdr_nits', label: 'Set HDR Peak Brightness (Nits)', placeholder: 'e.g. 1000 or 800' },
  { id: 'launch_target', label: 'Launch App / Game / URL', placeholder: 'Path, steam://rungameid/..., or https://...' },
  { id: 'close_process', label: 'Close Background Process', placeholder: 'e.g. qBittorrent' },
  { id: 'run_script', label: 'Execute PowerShell Command', placeholder: 'PowerShell one-liner' }
];

const isOwnerRig = computed(() => store.dash?.profile?.isOwnerRig !== false);
const oledUiActive = computed(() => store.customization ? store.customization.oledUiActive !== false : true);
const visibleOccasions = computed(() => (store.occasions || []).filter(o => showHiddenScenes.value || !o.hidden));
const hiddenSceneCount = computed(() => (store.occasions || []).filter(o => o.hidden).length);

const customUtilityButtons = computed(() => {
  const arr = store.customization?.state?.utilityBeltButtons;
  if (!Array.isArray(arr) || !arr.length) return null;
  return arr.filter(b => b.visible !== false);
});

const gpuProfileLabel = computed(() => {
  const p = store.dash?.gpu?.profile;
  if (!isOwnerRig.value) return p === 'Tuned' ? 'Tuned OC' : (p === 'Quiet' ? 'Quiet Mode' : 'Stock');
  return p === 'Tuned' ? '347W Max OC' : (p === 'Quiet' ? '260W Quiet' : 'Stock');
});

const gpuTel = computed(() => store.dash?.gpu?.telemetry);

const displaySummary = computed(() => {
  const d = store.dash?.display;
  if (!d) return { mode: 'Detecting…', nits: isOwnerRig.value ? '1200 nits' : 'HDR Auto', sub: isOwnerRig.value ? 'Dual-OLED Ready' : 'Display Ready', pct: 50 };
  const is480 = d.hz >= 360;
  const isTv = String(d.activeTarget || '').toLowerCase().includes('tv');
  const nits = isOwnerRig.value ? (isTv ? '800 nits' : (is480 ? '500 nits' : '1200 nits')) : (d.hdrOn ? 'HDR ON' : 'SDR');
  const pct = isTv ? 50 : (is480 ? 100 : 80);
  return { mode: `${d.width}×${d.height} @ ${d.hz}Hz`, nits, sub: `${d.activeTarget} • ${isOwnerRig.value ? 'HDR Peak ' + nits : nits}`, pct };
});

const gpuPowerPct = computed(() => {
  const p = store.dash?.gpu?.profile;
  if (p === 'Tuned') return 92;
  if (p === 'Quiet') return 62;
  return 78;
});

function pickGameArt(pattern) {
  const games = store.games || [];
  const rx = new RegExp(pattern, 'i');
  const g = games.find(x => x.isInstalled !== false && rx.test(x.name || '')) || games.find(x => rx.test(x.name || ''));
  return g ? gameCoverUrl(g) : '';
}

function occIcon(occ) {
  if (occ?.icon && ICON_LIST.includes(occ.icon)) return occ.icon;
  const id = typeof occ === 'string' ? occ : occ?.id;
  const map = {
    couple_couch_coop: 'heart',
    dual_oled_split_coop: 'users',
    couple_cinema_headphones: 'film',
    couple_cinema_room: 'volume-2',
    couple_hires_music: 'music',
    solo_4k240_hdr_max: 'monitor',
    esports_480hz: 'crosshair',
    late_night_quiet: 'moon'
  };
  return map[id] || 'zap';
}

function occArtwork(id) {
  const films = store.films || [];
  const osts = store.musicOverview?.ostLibrary?.albums || [];
  const coopGames = (store.games || []).filter(g => g.isCoop && g.isInstalled !== false);
  switch (id) {
    case 'couple_couch_coop':
      return coopGames[0] ? gameCoverUrl(coopGames[0]) : pickGameArt('split|it takes|hollow');
    case 'dual_oled_split_coop':
      return coopGames[1] ? gameCoverUrl(coopGames[1]) : pickGameArt('portal|left 4 dead|dark souls');
    case 'couple_cinema_headphones':
      return films[0] ? filmPosterUrl(films[0]) : '';
    case 'couple_cinema_room':
      return films[2] ? filmPosterUrl(films[2]) : (films[1] ? filmPosterUrl(films[1]) : '');
    case 'couple_hires_music':
      return osts[0]?.id ? ostCoverUrl(osts[0].id) : '';
    case 'solo_4k240_hdr_max':
      return pickGameArt('black myth|wukong|lies of p|elden ring|cyberpunk');
    case 'esports_480hz':
      return pickGameArt('doom eternal|ultrakill|counter-strike|dusk|severed');
    case 'late_night_quiet':
      return pickGameArt('hollow knight|celeste|baba|factorio|tropico|hades');
    default:
      return coopGames[2] ? gameCoverUrl(coopGames[2]) : '';
  }
}

async function setGpuProfile(mode) {
  notify(`Applying ${store.dash?.gpu?.name || 'GPU'} '${mode}' silicon profile...`);
  const r = await api('/api/gpu/profile', { mode });
  notify(r.message, !r.ok);
  loadDashboard(true);
}

async function approveCurrentGpuDriver() {
  const g = store.dash?.gpu?.driverGuard;
  const ok = await askConfirm(
    `Stamp your saved GPU tuning profile(s) from driver ${g?.savedDriverVersion || 'old'} to live AMD driver ${g?.liveDriverVersion || 'current'}? Only approve this after verifying stability on the current driver.`,
    'Approve Current Driver'
  );
  if (!ok) return;
  const r = await api('/api/gpu/driver-guard/approve', {});
  notify(r?.message || 'Approved current AMD driver.', !r?.ok);
  loadDashboard(true);
}

function toggleGameMode() {
  const on = !!store.dash?.flags?.gameModeActive;
  sysToggle('gameMode', { enable: !on });
}

function openOccCustomizer(occ) {
  editingOcc.value = JSON.parse(JSON.stringify(occ));
}

function openCreateNewScene() {
  editingOcc.value = {
    id: 'scene_' + Math.random().toString(36).slice(2, 9),
    icon: 'sparkles',
    title: 'My Custom Scene',
    badge: 'CUSTOM',
    accent: 'emerald',
    description: 'Custom 1-click display, audio, GPU & launcher preset.',
    targetTab: 'tab-overview',
    hidden: false,
    steps: [
      { id: 'step_' + Date.now(), label: 'Apply Tuned GPU Profile', enabled: true, stepType: 'gpu_profile', paramValue: 'Tuned' }
    ]
  };
}

function addParameterizedStep() {
  if (!editingOcc.value) return;
  editingOcc.value.steps = editingOcc.value.steps || [];
  editingOcc.value.steps.push({
    id: 'step_' + Math.random().toString(36).slice(2, 8),
    label: 'Custom Scene Step',
    enabled: true,
    stepType: 'launch_target',
    paramValue: ''
  });
}

function moveStep(idx, dir) {
  const arr = editingOcc.value?.steps;
  if (!arr) return;
  const next = idx + dir;
  if (next < 0 || next >= arr.length) return;
  const [picked] = arr.splice(idx, 1);
  arr.splice(next, 0, picked);
}

async function duplicateEditingScene() {
  if (!editingOcc.value) return;
  const copy = JSON.parse(JSON.stringify(editingOcc.value));
  copy.id = 'scene_' + Math.random().toString(36).slice(2, 9);
  copy.title = `${copy.title} (Copy)`;
  store.occasions.push(copy);
  const r = await api('/api/occasions/save', store.occasions);
  notify(r.message, !r.ok);
  editingOcc.value = null;
  await loadOccasions();
}

async function deleteEditingScene() {
  if (!editingOcc.value) return;
  store.occasions = (store.occasions || []).filter(o => o.id !== editingOcc.value.id);
  const r = await api('/api/occasions/save', store.occasions);
  notify('Deleted scene.', !r.ok);
  editingOcc.value = null;
  await loadOccasions();
}

async function resetDefaultScenes() {
  if (!(await askConfirm('Reset ALL scenes back to factory defaults?', 'Reset All Scenes'))) return;
  const r = await api('/api/occasions/reset', {});
  notify(r.message, !r.ok);
  editingOcc.value = null;
  await loadOccasions();
}

async function resetThisDefaultScene() {
  if (!editingOcc.value) return;
  const r = await api('/api/occasions/reset-one', { id: editingOcc.value.id });
  notify(r?.message || 'Reset scene.', !r?.ok);
  if (r?.ok) {
    editingOcc.value = null;
    await loadOccasions();
  }
}

async function unhideAllScenes() {
  const r = await api('/api/occasions/unhide-all', {});
  notify(r?.message || 'Unhid all scenes.', !r?.ok);
  await loadOccasions();
}

async function testSingleStep(step) {
  if (!editingOcc.value || !step?.id) return;
  notify(`Testing step: ${step.label}...`);
  const r = await api('/api/occasions/run-step', { id: editingOcc.value.id, stepId: step.id });
  notify(r?.message || 'Step executed.', !r?.ok);
}

function toggleAllEditingSteps(enable) {
  if (!editingOcc.value?.steps) return;
  editingOcc.value.steps.forEach(s => { s.enabled = enable; });
}

async function saveOccSteps(runAfter = false) {
  if (!editingOcc.value) return;
  const idx = store.occasions.findIndex(o => o.id === editingOcc.value.id);
  if (idx >= 0) store.occasions[idx] = editingOcc.value;
  else store.occasions.push(editingOcc.value);
  const r = await api('/api/occasions/save', store.occasions);
  notify(r.message, !r.ok);
  const id = editingOcc.value.id;
  editingOcc.value = null;
  await loadOccasions();
  if (runAfter) runOccasion(id);
}

function jumpToCustomizeButtons() {
  navigateToFeature({ tab: 'tab-customize', subTab: 'appearance' });
}

async function mediaAct(action) {
  const r = await api('/api/cinema/media', { action });
  notify(r.message, !r.ok);
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Home &amp; Scenes</h1>
        <p class="section-desc">Live hardware &amp; peripherals readiness, 1-click error/crash fixes &amp; peak performance checklist, editable entertainment scenes, GPU profiles, and Local AI Copilot.</p>
      </div>
      <div class="btn-row">
        <button class="btn btn-lime" @click="openCreateNewScene">+ New Scene</button>
        <button v-if="hiddenSceneCount > 0" class="btn btn-sm btn-cyan" @click="showHiddenScenes = !showHiddenScenes">
          {{ showHiddenScenes ? 'Hide Hidden' : `Show Hidden (${hiddenSceneCount})` }}
        </button>
        <button v-if="hiddenSceneCount > 0" class="btn btn-sm btn-emerald" @click="unhideAllScenes">Unhide All</button>
        <button class="btn btn-copper" @click="switchTab('tab-perf')">Performance &amp; Drivers</button>
        <button class="btn btn-purple" @click="store.omniboxOpen = true">Describe What You Want (Ctrl+K)</button>
        <button class="btn btn-cyan" @click="sysToggle('hdrScreenshot')">4K HDR→SDR Shot (Ctrl+Alt+P)</button>
        <button class="btn btn-emerald" @click="toggleGameMode">
          {{ store.dash?.flags?.gameModeActive ? 'Game Mode ON (Restore)' : 'Engage Game Mode' }}
        </button>
      </div>
    </div>

    <HomeCommandDeckPanel />

    <!-- Live Hardware Synergy Strip (Visual Gauges!) -->
    <div class="grid-3" style="margin-bottom:13px;">
      <div class="hw-strip-tile" style="border-left:3px solid var(--sky);cursor:pointer;" @click="switchTab('tab-displays')">
        <div class="hw-strip-head">
          <span>Active Display &amp; HDR</span>
          <span class="badge badge-gold">{{ displaySummary.nits }}</span>
        </div>
        <div class="hw-strip-val">{{ displaySummary.mode }}</div>
        <div class="bar-track"><div class="bar-fill" :style="{ width: displaySummary.pct + '%' }"></div></div>
        <div class="hw-strip-sub">{{ displaySummary.sub }}</div>
      </div>

      <div class="hw-strip-tile" style="border-left:3px solid var(--copper);">
        <div class="hw-strip-head">
          <span>GPU Silicon Profile</span>
          <span class="badge badge-copper">{{ gpuProfileLabel }}</span>
        </div>
        <div class="hw-strip-val">{{ gpuTel?.ok ? `${gpuTel.maxClockMHz} MHz @ ${gpuTel.voltageMv} mV` : store.dash?.gpu?.name || 'Primary GPU' }}</div>
        <div class="bar-track"><div class="bar-fill copper" :style="{ width: gpuPowerPct + '%' }"></div></div>
        <div class="hw-strip-sub">{{ gpuTel?.ok ? `VRAM ${gpuTel.vramMHz} MHz • Power ${gpuTel.powerPercent >= 0 ? '+' : ''}${gpuTel.powerPercent}% • Zero-RPM ${gpuTel.zeroRpm ? 'ON' : 'OFF'}` : 'Ready for High-Refresh Gaming' }}</div>
      </div>

      <div class="hw-strip-tile" style="border-left:3px solid var(--emerald);cursor:pointer;" @click="navigateToFeature({ tab: 'tab-manual', subTab: 'directory' })">
        <div class="hw-strip-head">
          <span>Library &amp; Native Engine</span>
          <span class="badge badge-emerald">Native C# Active</span>
        </div>
        <div class="hw-strip-val">{{ store.games.length }} Games • {{ store.films.length }} Films</div>
        <div class="bar-track"><div class="bar-fill emerald" style="width:100%;"></div></div>
        <div class="hw-strip-sub">{{ store.musicOverview?.ostLibrary?.albumCount ?? 0 }} OST Albums • {{ TOOLS_CATALOG.length }} Built-In Tools (Click for Guide)</div>
      </div>
    </div>

    <!-- Artwork-Backed Entertainment Scenes -->
    <div class="grid-4">
      <div
        v-for="o in visibleOccasions"
        :key="o.id"
        class="hero-btn-card"
        :class="o.accent"
        :style="o.hidden ? 'opacity:0.62;' : ''"
        @mouseenter="occArtwork(o.id) && setAmbientAura(occArtwork(o.id))"
        @click="runOccasion(o.id)"
      >
        <div v-if="occArtwork(o.id)" class="hero-art-bg" :style="{ backgroundImage: `url(&quot;${occArtwork(o.id)}&quot;)` }"></div>
        <div class="hero-art-scrim"></div>
        <div class="hero-card-top">
          <div class="hero-card-title-row">
            <span class="hero-icon-chip"><BreezeIcon :name="occIcon(o)" :size="14" /></span>
            <span>{{ o.title }}</span>
          </div>
          <span class="badge" :class="`badge-${o.accent || 'cyan'}`">{{ o.hidden ? 'HIDDEN' : o.badge }}</span>
        </div>
        <div class="hero-card-desc">{{ o.description }}</div>
        <div style="display:flex;justify-content:space-between;align-items:center;margin-top:4px;font-size:11px;color:var(--text-muted);">
          <span>{{ (o.steps || []).filter(s => s.enabled).length }}/{{ (o.steps || []).length }} automated steps</span>
          <button class="btn btn-sm btn-cyan" style="padding:2px 8px;font-size:10.5px;" @click.stop="openOccCustomizer(o)">
            <BreezeIcon name="edit" :size="11" /> Edit Scene
          </button>
        </div>
      </div>
    </div>

    <div class="grid-2">
      <!-- GPU Silicon Deck + Local AI Copilot -->
      <div class="card accent-copper">
        <div class="card-title">
          <span>{{ store.dash?.gpu?.name || 'Primary GPU' }} Silicon Deck</span>
          <span class="badge badge-copper">{{ gpuProfileLabel }}</span>
        </div>
        <div class="card-sub">
          <template v-if="gpuTel && gpuTel.ok">
            Core: {{ gpuTel.minClockMHz }}–{{ gpuTel.maxClockMHz }} MHz @ {{ gpuTel.voltageMv }} mV • VRAM: {{ gpuTel.vramMHz }} MHz • Power: {{ gpuTel.powerPercent >= 0 ? '+' : '' }}{{ gpuTel.powerPercent }}% • Zero-RPM: {{ gpuTel.zeroRpm ? 'ON' : 'OFF' }}
          </template>
          <template v-else>Live vendor GPU profile control (AMD ADL2 Overdrive8 &amp; NVIDIA nvidia-smi power envelopes).</template>
        </div>
        <div class="btn-row" style="margin-bottom:10px;">
          <button class="btn btn-copper" @click="setGpuProfile('Tuned')">{{ isOwnerRig ? '347W Max OC (2650 MHz / 1165 mV)' : 'Tuned Performance' }}</button>
          <button class="btn btn-emerald" @click="setGpuProfile('Quiet')">{{ isOwnerRig ? '260W Quiet (2500 MHz / 1110 mV)' : 'Quiet Efficiency (-15% PL)' }}</button>
          <button class="btn btn-amber" @click="setGpuProfile('Stock')">{{ store.dash?.profile?.isAmdGpu === false ? 'Vendor Stock' : 'AMD Stock' }}</button>
        </div>
        <div v-if="store.dash?.gpu?.driverGuard?.driverMismatch" class="callout warn" style="margin-bottom:10px;padding:8px 10px;border-radius:8px;border:1px solid rgba(245,158,11,0.45);background:rgba(245,158,11,0.1);font-size:11.6px;">
          <div style="font-weight:600;margin-bottom:4px;">⚠ GPU Driver Changed — Auto-OC Paused</div>
          <div style="color:var(--text-muted);margin-bottom:6px;">
            Saved profile: <code>{{ store.dash.gpu.driverGuard.savedDriverVersion }}</code> • Live driver: <code>{{ store.dash.gpu.driverGuard.liveDriverVersion }}</code>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-amber" @click="setGpuProfile('Stock')">Stay on Stock</button>
            <button class="btn btn-sm btn-cyan" @click="approveCurrentGpuDriver">Approve Current Driver</button>
          </div>
        </div>
        <div v-if="gpuTel?.fanCurve" style="font-size:12px;color:var(--text-muted);">Validated Quiet Fan Curve: {{ gpuTel.fanCurve }}</div>
        <div class="explain-box">
          <strong class="pro">Pros:</strong> Tuned boosts higher &amp; cooler under load; Quiet reduces heat/fan noise while preserving ~95%+ frame pacing.
          <strong class="con">Safety:</strong> Every profile is non-destructive and reversible with 1 click to Stock.
        </div>

        <div style="border-top:1px solid var(--border);padding-top:12px;margin-top:12px;">
          <div class="card-title" style="margin-bottom:6px;">
            <span>AI Copilot — Local CUDA / Vulkan / OpenAI Concierge (:18080)</span>
            <span class="badge badge-purple">0 MB Idle VRAM • {{ store.aiToolCount || 40 }} Tools</span>
          </div>
          <div style="font-size:11.6px;color:var(--text-muted);margin-bottom:8px;">
            Unified AI brain grounded on your real games, movies, OSTs, duplicates &amp; live hardware telemetry — every change waits for your <strong>Accept &amp; Run</strong> click.
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-purple" @click="switchTab('tab-assistant')">Open AI Copilot</button>
            <button class="btn btn-sm btn-cyan" @click="store.assistantPrefill = 'What should I play today?'; switchTab('tab-assistant')">What Should I Play?</button>
            <button class="btn btn-sm btn-amber" @click="store.assistantPrefill = 'Do I have duplicate files or wasted disk space?'; switchTab('tab-assistant')">Check Duplicates &amp; Space</button>
          </div>
        </div>
      </div>

      <!-- Live Gaming & Display Pipeline Switches -->
      <div class="card accent-emerald">
        <div class="card-title">
          <span>Live Gaming{{ oledUiActive ? ' & OLED' : '' }} Pipeline Switches</span>
          <button class="btn btn-sm btn-purple" @click="navigateToFeature({ tab: 'tab-customize', subTab: 'automations' })">Automations &amp; Watchers</button>
        </div>
        <div v-if="oledUiActive" class="setting-row">
          <div>
            <div class="setting-label">Automatic 1080p @ 480Hz Dual-Mode Esports Switching</div>
            <div class="setting-hint">Halves motion persistence (2.08 ms) in CS2/ULTRAKILL/DUSK on dual-mode 4K/480Hz panels</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="!!store.dash?.flags?.esportsAuto480" @change="sysToggle('esportsAuto480', { enable: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div v-if="oledUiActive" class="setting-row">
          <div>
            <div class="setting-label">WOLED RGWB Fringe-Free Text Clarity</div>
            <div class="setting-hint">Eliminates green/magenta ClearType color fringing on WOLED • Grayscale antialiasing</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="!!store.dash?.flags?.woledTextClarity" @change="sysToggle('woledTextClarity', { enable: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">High-Hz CRT Beam Motion Clarity (ShaderBeam)</div>
            <div class="setting-hint">Rolling-phosphor motion clarity for 60 FPS pixel/arcade games on 240Hz+ monitors</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="!!store.dash?.flags?.shaderBeamRunning" @change="sysToggle('crtClarity', { enable: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Accidental Windows-Key Game Blocker</div>
            <div class="setting-hint">Prevents fatal Start-Menu popups mid-boss/clutch (100% anti-cheat safe)</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="!!store.dash?.flags?.winKeyBlocked" @change="sysToggle('winKeyBlock', { enable: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>
        <div class="setting-row">
          <div>
            <div class="setting-label">Dark-Room 2700K Ember Keyboard Bias Lighting</div>
            <div class="setting-hint">Syncs Windows Dynamic Lighting keyboards to eye-safe ambient color</div>
          </div>
          <div class="btn-row">
            <input type="color" v-model="colorHex" style="width:30px;height:26px;border:none;background:none;cursor:pointer;" />
            <input type="number" class="input" v-model.number="rgbBri" min="0" max="100" style="width:62px;padding:4px 7px;" />
            <button class="btn btn-sm btn-emerald" @click="sysToggle('dynamicLighting', { mode: 'Custom', hexColor: colorHex, brightness: rgbBri })">Apply</button>
            <button class="btn btn-sm btn-amber" @click="sysToggle('dynamicLighting', { mode: 'Desktop' })">Restore</button>
          </div>
        </div>
        <div v-if="!oledUiActive" style="font-size:11.5px;color:var(--text-muted);margin-top:8px;">
          OLED-only switches hidden for LCD display. <button class="btn btn-sm btn-cyan" style="padding:1px 7px;" @click="navigateToFeature({ tab: 'tab-customize', subTab: 'profiles_sounds' })">Configure OLED Mode</button>
        </div>
      </div>
    </div>

    <!-- Customizable Built-In Utility Belt -->
    <div class="card accent-cyan cockpit-only" style="margin-bottom:16px;">
      <div class="card-title">
        <span>Complete Built-In Utility Belt (Quick Launchers)</span>
        <button class="btn btn-sm btn-lime" @click="jumpToCustomizeButtons">
          <BreezeIcon name="edit" :size="12" /> Customize Buttons
        </button>
      </div>
      <div v-if="customUtilityButtons" class="btn-row">
        <button
          v-for="ub in customUtilityButtons"
          :key="ub.id"
          class="btn btn-sm"
          :class="ub.hue ? `btn-${ub.hue}` : 'btn-cyan'"
          :title="ub.tooltip || ub.label"
          @click="executeCustomQuickButton(ub, { openBiosConfirm: () => (biosConfirmOpen = true) })"
        >
          <BreezeIcon v-if="ub.icon" :name="ub.icon" :size="12" />
          {{ ub.label }}
        </button>
      </div>
      <div v-else class="btn-row">
        <button class="btn btn-sm btn-purple" @click="runAskGameCheck('')">Ask AI Copilot</button>
        <button class="btn btn-sm btn-cyan" @click="launchTool('matchGamesToDisplay')">Match Games &amp; RTSS to Display</button>
        <button class="btn btn-sm btn-copper" @click="launchTool('crewChief')">CrewChief V4 Sim Spotter</button>
        <button class="btn btn-sm btn-cyan" @click="launchTool('ds4WindowsGui')">DS4Windows 1000Hz GUI</button>
        <button class="btn btn-sm btn-teal" @click="launchTool('hesuviGui')">HeSuVi 7.1 GUI</button>
        <button class="btn btn-sm btn-gold" @click="launchTool('mpcPlayer')">MPC-HC64 HDR Player</button>
        <button class="btn btn-sm btn-gold" @click="mediaAct('launchKodi')">Kodi Cinema</button>
        <button class="btn btn-sm btn-cyan" @click="launchTool('setSmartCinemaDefault')">Set Smart Cinema Default App</button>
        <button class="btn btn-sm btn-copper" @click="launchTool('capframex')">CapFrameX Profiler</button>
        <button class="btn btn-sm btn-amber" @click="launchTool('ludusaviGui')">Ludusavi Time Machine</button>
        <button class="btn btn-sm btn-emerald" @click="launchTool('verifyAfterBios')">Verify Hardware After BIOS</button>
        <button class="btn btn-sm btn-rose" @click="biosConfirmOpen = true">Reboot to UEFI BIOS</button>
      </div>
    </div>

    <!-- Dynamic N-Drive Storage Array -->
    <div class="card accent-copper cockpit-only">
      <div class="card-title">
        <span>{{ (store.dash?.drives || []).length || 1 }}-Drive Storage Array &amp; Headroom</span>
        <span class="badge" :class="store.dash?.flags?.mpoDisabled ? 'badge-emerald' : 'badge-cyan'">
          {{ store.dash?.flags?.mpoDisabled ? 'Windows MPO Glitch Fix: ACTIVE' : 'MPO Standard' }}
        </span>
      </div>
      <div class="grid-4" style="margin-top:10px;margin-bottom:0;">
        <div
          v-for="drv in (store.dash?.drives || [])"
          :key="drv.letter"
          style="background:var(--bg-input);border:1px solid var(--border);padding:10px 12px;border-radius:9px;"
        >
          <div style="display:flex;justify-content:space-between;font-weight:700;font-size:13px;margin-bottom:5px;">
            <span>{{ drv.letter }} ({{ drv.label || 'Local Disk' }})</span>
            <span class="badge" :class="drv.isMechanical ? 'badge-copper' : 'badge-cyan'">{{ drv.isMechanical ? 'HDD' : 'SSD / NVMe' }}</span>
          </div>
          <div class="bar-track" style="margin-bottom:6px;">
            <div class="bar-fill" :class="{ warn: drv.usedPct > 89 }" :style="{ width: drv.usedPct + '%' }"></div>
          </div>
          <div style="font-size:11.5px;color:var(--text-muted);display:flex;justify-content:space-between;">
            <span style="font-weight:700;color:var(--text-main);">{{ drv.freeGb }} GB Free</span>
            <span>{{ drv.usedPct }}% of {{ drv.totalGb }} GB</span>
          </div>
        </div>
      </div>
    </div>

    <!-- Full Visual Scene Studio Modal -->
    <div v-if="editingOcc" class="modal-backdrop" @click.self="editingOcc = null">
      <div class="modal-box" style="max-width:740px;">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
          <h3 style="font-size:16px;font-weight:800;">Visual Scene Studio — {{ editingOcc.title }}</h3>
          <button class="btn btn-sm btn-rose" @click="editingOcc = null" title="Close"><BreezeIcon name="x" :size="12" /></button>
        </div>

        <div class="grid-3" style="margin-bottom:9px;">
          <label style="font-size:11.5px;color:var(--text-muted);display:flex;flex-direction:column;gap:4px;">
            <span>Scene Title</span>
            <input class="input" v-model="editingOcc.title" />
          </label>
          <label style="font-size:11.5px;color:var(--text-muted);display:flex;flex-direction:column;gap:4px;">
            <span>Badge Label</span>
            <input class="input" v-model="editingOcc.badge" placeholder="CO-OP / 240HZ / CUSTOM" />
          </label>
          <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;">
            <label style="font-size:11.5px;color:var(--text-muted);display:flex;flex-direction:column;gap:4px;">
              <span>11-Hue Color</span>
              <select class="select" v-model="editingOcc.accent">
                <option v-for="h in HUE_LIST" :key="h" :value="h">{{ h }}</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);display:flex;flex-direction:column;gap:4px;">
              <span>Icon</span>
              <select class="select" v-model="editingOcc.icon">
                <option v-for="ic in ICON_LIST" :key="ic" :value="ic">{{ ic }}</option>
              </select>
            </label>
          </div>
        </div>

        <div style="display:flex;gap:10px;align-items:center;margin-bottom:10px;">
          <input class="input" style="flex:1;" v-model="editingOcc.description" placeholder="Scene description shown on Home card..." />
          <label style="font-size:12px;white-space:nowrap;display:flex;align-items:center;gap:6px;">
            <input type="checkbox" v-model="editingOcc.hidden" /> Hide Card
          </label>
        </div>

        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;flex-wrap:wrap;gap:6px;">
          <strong style="font-size:12.5px;">Automated Pipeline Steps ({{ (editingOcc.steps || []).length }})</strong>
          <div class="btn-row" style="gap:5px;">
            <button class="btn btn-sm btn-emerald" @click="toggleAllEditingSteps(true)">Enable All</button>
            <button class="btn btn-sm btn-amber" @click="toggleAllEditingSteps(false)">Disable All</button>
            <button class="btn btn-sm btn-lime" @click="addParameterizedStep">+ Add Parameterized Step</button>
          </div>
        </div>

        <div style="max-height:290px;overflow-y:auto;margin-bottom:14px;display:flex;flex-direction:column;gap:6px;">
          <div
            v-for="(st, idx) in editingOcc.steps"
            :key="st.id || idx"
            style="display:flex;align-items:center;gap:6px;padding:7px 9px;background:var(--surface-subtle);border:1px solid var(--border);border-radius:8px;flex-wrap:wrap;"
          >
            <input type="checkbox" v-model="st.enabled" />
            <input class="input" style="flex:1;min-width:160px;" v-model="st.label" placeholder="Step label" />
            <select class="select" style="max-width:185px;" v-model="st.stepType">
              <option value="">Built-In Step ({{ st.id }})</option>
              <option v-for="tp in STEP_TYPES" :key="tp.id" :value="tp.id">{{ tp.label }}</option>
            </select>
            <input
              v-if="st.stepType"
              class="input"
              style="max-width:185px;"
              v-model="st.paramValue"
              :placeholder="STEP_TYPES.find(x => x.id === st.stepType)?.placeholder || 'Value'"
            />
            <button class="btn btn-sm btn-emerald" @click="testSingleStep(st)" title="Run / Test this single step now">Test</button>
            <button class="btn btn-sm btn-cyan" @click="moveStep(idx, -1)" title="Move Up"><BreezeIcon name="arrow-up" :size="12" /></button>
            <button class="btn btn-sm btn-cyan" @click="moveStep(idx, 1)" title="Move Down"><BreezeIcon name="arrow-down" :size="12" /></button>
            <button class="btn btn-sm btn-rose" @click="editingOcc.steps.splice(idx, 1)" title="Remove Item"><BreezeIcon name="x" :size="12" /></button>
          </div>
        </div>

        <div class="btn-row" style="justify-content:space-between;">
          <div class="btn-row">
            <button class="btn btn-emerald" @click="saveOccSteps(false)">Save Scene</button>
            <button class="btn btn-cyan" @click="saveOccSteps(true)">Save &amp; Run Now</button>
            <button class="btn btn-sm btn-cyan" @click="duplicateEditingScene">Duplicate</button>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-teal" @click="resetThisDefaultScene">Reset This Scene</button>
            <button class="btn btn-sm btn-amber" @click="resetDefaultScenes">Reset All Defaults</button>
            <button class="btn btn-sm btn-rose" @click="deleteEditingScene">Delete Scene</button>
          </div>
        </div>
      </div>
    </div>

    <!-- UEFI BIOS Reboot Modal -->
    <div v-if="biosConfirmOpen" class="modal-backdrop" @click.self="biosConfirmOpen = false">
      <div class="modal-box">
        <h3 style="font-size:16px;font-weight:800;margin-bottom:10px;">Reboot Directly Into {{ store.customization?.motherboardVendor ? store.customization.motherboardVendor + ' ' : '' }}UEFI BIOS?</h3>
        <p style="color:var(--text-muted);line-height:1.55;margin-bottom:16px;">
          Runs <code>shutdown.exe /r /fw /t 4</code> to restart Windows straight into your motherboard UEFI BIOS setup screen. Save open work first!
        </p>
        <div class="btn-row">
          <button class="btn btn-rose" @click="biosConfirmOpen = false; launchTool('rebootUefiBios')">Yes, Reboot to UEFI BIOS Now</button>
          <button class="btn btn-rose" @click="biosConfirmOpen = false">Cancel</button>
        </div>
      </div>
    </div>
  </section>
</template>
