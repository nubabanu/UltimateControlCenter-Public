<script setup>
import { ref, watch, nextTick, onMounted, defineAsyncComponent } from 'vue';
import PerformanceDriversPanel from '../components/PerformanceDriversPanel.vue';
import BreezeIcon from '../components/BreezeIcon.vue';
import { store, api, notify, switchTab } from '../stores/appStore';
import { useViewPref } from '../utils/viewPrefs';

const HardwareCompanions = defineAsyncComponent(() => import('../components/HardwareCompanions.vue'));
const firmwarePanel=ref(null), healthPanel=ref(null);
const pendingPanel=ref('');
function jumpFromHardware(name) {
  pendingPanel.value=name==='overlays'?'':name;
  section.value=name==='overlays'?'hardware':'live';
}
const LiveResources = defineAsyncComponent(() => import('../components/LiveResources.vue'));
const TuningHealthPanel = defineAsyncComponent(() => import('../components/TuningHealthPanel.vue'));
const FirmwareEvidence = defineAsyncComponent(() => import('../components/FirmwareEvidence.vue'));
const PerformanceBenchmarkLabPanel = defineAsyncComponent(() => import('../components/PerformanceBenchmarkLabPanel.vue'));
const UniversalAutoOptimizerPanel = defineAsyncComponent(() => import('../components/UniversalAutoOptimizerPanel.vue'));
const GamesBatchTweaksView = defineAsyncComponent(() => import('./GamesBatchTweaksView.vue'));
const SteamParityModal = defineAsyncComponent(() => import('../components/SteamParityModal.vue'));

// Preserve each user's last performance tab.
const section = useViewPref('perfHub', 'section', 'live');

// Keep the most recent request until its async component is mounted.
watch([pendingPanel, firmwarePanel, healthPanel, section], ([name, firmware, health, tab]) => {
  if (tab!=='live') { pendingPanel.value=''; return; }
  if (!name) return;
  const target=(name==='firmware'?firmware:health)?.$el;
  if (!target) return;
  pendingPanel.value='';
  if(name==='firmware')target.open=true;
  target.scrollIntoView({block:'start'});
}, { flush: 'post' });

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-perf') return;
  pendingPanel.value = '';
  if (['firmware','tuning'].includes(nav.subTab)) jumpFromHardware(nav.subTab);
  else if (nav.subTab && ['live', 'benchmarks', 'hardware', 'autoopt', 'batch', 'overlays'].includes(nav.subTab)) {
    section.value = nav.subTab;
  }
  store.pendingNav = null;
}, { immediate: true });
const osdEnabled = ref(false);
const osdMode = ref('Full');
const watchersEq = ref(null);
const watchersSaving = ref(false);
const rtssOverviewPill = ref(null);

async function syncOsdAndWatchers() {
  try {
    const [r, w, ov] = await Promise.all([
      api('/api/overlay/status').catch(() => null),
      api('/api/watchers/status').catch(() => null),
      api('/api/system-control/overview').catch(() => null)
    ]);
    if (r?.ok) {
      osdEnabled.value = !!r.config?.enabled;
      osdMode.value = r.config?.mode || 'Full';
    }
    if (w?.config?.eqCinema) {
      watchersEq.value = {
        rtssVrrPolicyMode: 'auto_vrr',
        rtssCustomGlobalFps: 230,
        rtssWhenDisabledMode: 'uncapped_safe',
        ...w.config.eqCinema
      };
    }
    if (ov?.calibrationPills?.rtssVrr) {
      rtssOverviewPill.value = ov.calibrationPills.rtssVrr;
    }
  } catch {}
}

async function saveRtssPolicyQuick(patch) {
  if (!watchersEq.value) return;
  Object.assign(watchersEq.value, patch);
  watchersSaving.value = true;
  try {
    const r = await api('/api/system-control/rtss-vrr/configure', {
      enabled: !!watchersEq.value.autoRtssDisplaySync,
      policyMode: watchersEq.value.rtssVrrPolicyMode || 'auto_vrr',
      customGlobalFps: Number(watchersEq.value.rtssCustomGlobalFps || 230),
      whenDisabledMode: watchersEq.value.rtssWhenDisabledMode || 'uncapped_safe'
    });
    if (r?.pill) rtssOverviewPill.value = r.pill;
    notify(r?.message || 'Updated RTSS VRR Frame-Pacing Policy live!', r?.ok === false);
  } catch (err) {
    notify(`Failed to update RTSS policy: ${err?.message || err}`, true);
  } finally {
    watchersSaving.value = false;
  }
}

async function saveWatcherPerfToggle(key, val) {
  if (!watchersEq.value) return;
  watchersEq.value[key] = val;
  watchersSaving.value = true;
  try {
    const r = await api('/api/watchers/config', { eqCinema: watchersEq.value });
    notify(r?.message || 'Updated Per-Game Performance Auto-Pilot!', r?.ok === false);
  } catch (err) {
    notify(`Failed to save Auto-Pilot toggle: ${err?.message || err}`, true);
  } finally {
    watchersSaving.value = false;
  }
}

async function toggleOsd() {
  const r = await api('/api/overlay/toggle', {});
  if (r?.ok) {
    osdEnabled.value = !!r.config?.enabled;
    osdMode.value = r.config?.mode || 'Full';
    window.dispatchEvent(new CustomEvent('ucc-overlay-changed', { detail: r }));
    notify(`Performance Overlay ${osdEnabled.value ? `ON (${osdMode.value})` : 'OFF'} — Ctrl+Alt+O`);
  }
}

async function openPerGameFpsAnalyzer() {
  section.value = 'hardware';
  await nextTick();
  for (let i = 0; i < 12; i++) {
    const el = document.getElementById('perf-per-game-fps-analyzer');
    if (el) {
      el.scrollIntoView({ behavior: 'smooth', block: 'start' });
      return;
    }
    await new Promise(r => setTimeout(r, 80));
  }
}

onMounted(syncOsdAndWatchers);
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Performance &amp; Benchmarks</h1>
        <p class="section-desc">
          Inspect live processes, memory and temperatures. Compare two runs of a game or review hardware and tuning settings.
        </p>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-teal" :class="section === 'live' ? 'tab-active' : 'tab-idle'" @click="section = 'live'">
          <BreezeIcon name="activity" :size="13" /> Live monitor
        </button>
        <button class="btn btn-sm btn-emerald" :class="section === 'benchmarks' ? 'tab-active' : 'tab-idle'" @click="section = 'benchmarks'">
          <BreezeIcon name="activity" :size="13" /> Before/After Benchmarks &amp; A/B Lab
        </button>
        <button class="btn btn-sm btn-copper" :class="section === 'hardware' ? 'tab-active' : 'tab-idle'" @click="section = 'hardware'">
          <BreezeIcon name="sliders" :size="13" /> Whole-PC, GPU OC, Sensors &amp; Bloat Radar
        </button>
        <button class="btn btn-sm btn-lime" :class="section === 'autoopt' ? 'tab-active' : 'tab-idle'" @click="section = 'autoopt'">
          <BreezeIcon name="zap" :size="13" /> Auto-Optimizer &amp; Per-Game Auto-Pilot
        </button>
        <button class="btn btn-sm btn-purple" :class="section === 'batch' ? 'tab-active' : 'tab-idle'" @click="section = 'batch'">
          <BreezeIcon name="layers" :size="13" /> Batch High-FPS, Upscalers &amp; HDR Shaders
        </button>
        <button class="btn btn-sm btn-teal" :class="section === 'overlays' ? 'tab-active' : 'tab-idle'" @click="section = 'overlays'">
          <BreezeIcon name="tv" :size="13" /> OSD, 60 FPS Recording &amp; Notes
        </button>
        <button class="btn btn-sm btn-cyan" @click="switchTab('tab-drivers')" title="Open dedicated Drivers, WHQL Catalog & WinGet Updates tab">
          Drivers &amp; Updates →
        </button>
      </div>
    </div>

    <!-- 1. BEFORE / AFTER BENCHMARKS & A/B PROOF LAB -->
    <div v-if="section === 'live'">
      <LiveResources @section="section=$event" />
      <HardwareCompanions in-monitor @jump="jumpFromHardware" />
      <TuningHealthPanel ref="healthPanel" />
      <FirmwareEvidence ref="firmwarePanel" />
    </div>
    <PerformanceBenchmarkLabPanel v-else-if="section === 'benchmarks'" />

    <!-- 2. PURE PERFORMANCE, GPU OC, BLOAT RADAR & HWINFO SENSORS (ZERO DRIVER CLUTTER) -->
    <PerformanceDriversPanel v-else-if="section === 'hardware'" view-mode="performance" />

    <!-- 3. UNIVERSAL AUTO-OPTIMIZER + PER-GAME AUTO-PILOT WATCHERS -->
    <div v-else-if="section === 'autoopt'" style="display:flex;flex-direction:column;gap:12px;">
      <div v-if="watchersEq" class="card accent-copper" style="padding:12px 15px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
          <div>
            <strong style="font-size:13.5px;color:var(--text-main);">Real-Time Per-Game Performance Auto-Pilot Locks (24/7 Maximum Performance Guardians)</strong>
            <div style="font-size:11.5px;color:var(--text-muted);">
              Controls live Win32 HighQoS + 1ms Game Timer boost, 24/7 GPU Tuned lock, Hardware-Adaptive Power Plan lock, 1080p 480Hz Esports auto-switch, and Display-Aware RTSS VRR Cap sync.
            </div>
          </div>
          <span class="badge badge-emerald">Active Live</span>
        </div>
        <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(235px,1fr));gap:8px;font-size:12px;">
          <label style="display:flex;align-items:center;gap:8px;padding:7px 10px;border-radius:7px;background:var(--surface-subtle);border:1px solid var(--border);cursor:pointer;">
            <input type="checkbox" :checked="!!watchersEq.boostActiveGameCpuAndTimer" :disabled="watchersSaving" @change="saveWatcherPerfToggle('boostActiveGameCpuAndTimer', $event.target.checked)" />
            <span><strong>Active Game HighQoS + 1ms Timer</strong> (Anti-EcoQoS &amp; AboveNormal CPU)</span>
          </label>
          <label style="display:flex;align-items:center;gap:8px;padding:7px 10px;border-radius:7px;background:var(--surface-subtle);border:1px solid var(--border);cursor:pointer;">
            <input type="checkbox" :checked="!!watchersEq.lockGpuTuned24x7" :disabled="watchersSaving" @change="saveWatcherPerfToggle('lockGpuTuned24x7', $event.target.checked)" />
            <span><strong>Lock GPU Max Tuned OC 24/7</strong> (Blocks Quiet Downclocks)</span>
          </label>
          <label style="display:flex;align-items:center;gap:8px;padding:7px 10px;border-radius:7px;background:var(--surface-subtle);border:1px solid var(--border);cursor:pointer;">
            <input type="checkbox" :checked="!!watchersEq.lockMaxPerformancePowerPlan" :disabled="watchersSaving" @change="saveWatcherPerfToggle('lockMaxPerformancePowerPlan', $event.target.checked)" />
            <span><strong>Lock Optimal Power Plan 24/7</strong> (Ultimate / X3D-Safe)</span>
          </label>
          <label style="display:flex;align-items:center;gap:8px;padding:7px 10px;border-radius:7px;background:var(--surface-subtle);border:1px solid var(--border);cursor:pointer;">
            <input type="checkbox" :checked="!!watchersEq.autoRtssDisplaySync" :disabled="watchersSaving" @change="saveRtssPolicyQuick({ autoRtssDisplaySync: $event.target.checked })" />
            <span><strong>Display-Aware RTSS VRR Cap Sync</strong> (Any Monitor Hz • PassiveWait=0)</span>
          </label>
          <label style="display:flex;align-items:center;gap:8px;padding:7px 10px;border-radius:7px;background:var(--surface-subtle);border:1px solid var(--border);cursor:pointer;">
            <input type="checkbox" :checked="!!watchersEq.autoEsports480Hz" :disabled="watchersSaving" @change="saveWatcherPerfToggle('autoEsports480Hz', $event.target.checked)" />
            <span><strong>Auto 1080p @ 480 Hz Esports Switch</strong></span>
          </label>
        </div>

        <div style="margin-top:9px;padding:8px 11px;border-radius:7px;background:var(--surface-subtle);border:1px solid var(--border);display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;font-size:11.8px;">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <strong>RTSS Global &amp; Per-Game FPS Cap Policy:</strong>
            <span v-if="rtssOverviewPill" class="badge" :class="rtssOverviewPill.healthy ? 'badge-emerald' : 'badge-amber'">
              {{ rtssOverviewPill.summary }}
            </span>
          </div>
          <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
            <template v-if="watchersEq.autoRtssDisplaySync">
              <select
                class="input"
                style="width:auto;min-width:210px;padding:4px 8px;font-size:11.5px;"
                :value="watchersEq.rtssVrrPolicyMode || 'auto_vrr'"
                :disabled="watchersSaving"
                @change="saveRtssPolicyQuick({ rtssVrrPolicyMode: $event.target.value })"
              >
                <option value="auto_vrr">Auto VRR (~96% of Monitor Hz — Recommended)</option>
                <option value="uncapped_safe">Uncapped (0 FPS • Keep 60/120 Physics Locks Safe)</option>
                <option value="uncapped_all">Full Uncap (0 FPS Everywhere)</option>
                <option value="custom_fps">Custom Global FPS Cap…</option>
              </select>
              <template v-if="watchersEq.rtssVrrPolicyMode === 'custom_fps'">
                <input
                  v-model.number="watchersEq.rtssCustomGlobalFps"
                  type="number"
                  min="30"
                  max="1000"
                  class="input"
                  style="width:76px;padding:4px 7px;font-size:11.5px;"
                />
                <button
                  class="btn btn-sm btn-emerald"
                  :disabled="watchersSaving"
                  @click="saveRtssPolicyQuick({ rtssVrrPolicyMode: 'custom_fps', rtssCustomGlobalFps: watchersEq.rtssCustomGlobalFps })"
                >
                  Apply FPS
                </button>
              </template>
            </template>
            <template v-else>
              <span style="color:var(--text-muted);">When Disabled:</span>
              <select
                class="input"
                style="width:auto;min-width:210px;padding:4px 8px;font-size:11.5px;"
                :value="watchersEq.rtssWhenDisabledMode || 'uncapped_safe'"
                :disabled="watchersSaving"
                @change="saveRtssPolicyQuick({ rtssWhenDisabledMode: $event.target.value })"
              >
                <option value="uncapped_safe">Uncap to 0 FPS (Keep 60/120 Physics Safe)</option>
                <option value="uncapped_all">Uncap Everything to 0 FPS</option>
                <option value="leave_as_is">Leave Manual RTSS Limits As-Is</option>
              </select>
            </template>
          </div>
        </div>
      </div>

      <UniversalAutoOptimizerPanel />
    </div>

    <!-- 4. UNIFIED BATCH HIGH-FPS 200+, ZERO-BLUR, UPSCALER DLLS & RENODX HDR SHADERS -->
    <GamesBatchTweaksView v-else-if="section === 'batch'" />

    <!-- 5. OVERLAYS, 60 FPS GPU RECORDING & IN-GAME NOTES -->
    <div v-else>
      <div class="card accent-emerald" style="margin-bottom:12px;padding:10px 14px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
        <div>
          <strong style="font-size:13px;color:var(--text-main);">Adrenalin+ Everywhere Performance OSD (Ctrl+Alt+O • Cycle Mode: Ctrl+Alt+Shift+O • 60s Bench: Ctrl+Alt+Shift+B)</strong>
          <div style="font-size:11.5px;color:var(--text-muted);">Live FPS, 1% / 0.1% Lows, Frame-Time Graph, GPU/HotSpot Temps, Wattage, VRAM &amp; Background Stealers on Desktop and every 3D game.</div>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm" :class="osdEnabled ? 'btn-emerald' : 'btn-cyan'" @click="toggleOsd">
            {{ osdEnabled ? `OSD Active (${osdMode}) — Turn OFF` : 'Turn ON Performance OSD' }}
          </button>
          <button class="btn btn-sm btn-emerald" @click="section = 'benchmarks'">Compare Before/After Runs</button>
          <button class="btn btn-sm btn-cyan" @click="openPerGameFpsAnalyzer">Per-Game FPS Leaderboard</button>
        </div>
      </div>
      <SteamParityModal :embedded="true" :allowed-tabs="['recording', 'notes']" default-tab="recording" />
    </div>
  </section>
</template>
