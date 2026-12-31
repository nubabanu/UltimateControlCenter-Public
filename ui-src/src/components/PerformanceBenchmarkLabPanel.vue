<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { api, notify, navigateToFeature } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';
import EChartBox from './EChartBox.vue';

const loading = ref(false);
const lab = ref(null);

// Per-game Before/After state
const selectedExe = ref('');
const beforeId = ref('');
const afterId = ref('');
const gameCompare = ref(null);
const compareBusy = ref(false);
const tagInput = ref('');

// 60s In-Game Benchmark capture controls
const capDuration = ref(60);
const capCountdown = ref(3);
const capLabel = ref('After Whole-PC Optimization');
const capBusy = ref(false);
let capPollTimer = null;

// 15s Whole-PC Desktop Micro-Benchmark controls
const microLabel = ref('After Whole-PC Optimization');
const microBusy = ref(false);
const microProgressLabel = ref('');
let microPollTimer = null;

// Regression 1-Click Revert
const revertBusy = ref(false);

async function loadOverview(preserveSelection = true) {
  loading.value = true;
  try {
    const r = await api('/api/benchmarks/overview');
    if (r?.ok) {
      lab.value = r;
      const games = r.games || [];
      if (games.length) {
        if (!preserveSelection || !selectedExe.value || !games.some(g => g.exeName === selectedExe.value)) {
          const multi = games.find(g => (g.sessions || []).length >= 2) || games[0];
          selectedExe.value = multi.exeName;
        }
        await refreshGameComparison(false);
      }
      if (r.captureState?.active) ensureCapturePolling();
    }
  } catch (err) {
    notify(`Failed to load Benchmark Lab: ${err?.message || err}`, true);
  } finally {
    loading.value = false;
  }
}

const currentGameRecord = computed(() => {
  const list = lab.value?.games || [];
  return list.find(g => g.exeName === selectedExe.value) || null;
});

const currentGameSessions = computed(() => currentGameRecord.value?.sessions || []);

async function onSelectGame() {
  beforeId.value = '';
  afterId.value = '';
  await refreshGameComparison(true);
}

async function refreshGameComparison(resetIds = false) {
  if (!selectedExe.value) return;
  const sessions = currentGameSessions.value;
  if (sessions.length && (resetIds || !beforeId.value || !afterId.value)) {
    const baseHit = sessions.find(s => String(s.label || '').toLowerCase().includes('baseline'));
    if (sessions.length >= 2) {
      beforeId.value = baseHit?.sessionId || sessions[sessions.length - 2].sessionId;
      afterId.value = sessions[sessions.length - 1].sessionId;
      if (beforeId.value === afterId.value) beforeId.value = sessions[0].sessionId;
    } else {
      beforeId.value = sessions[0].sessionId;
      afterId.value = sessions[0].sessionId;
    }
  }
  compareBusy.value = true;
  try {
    const r = await api('/api/benchmarks/compare-game', {
      exeName: selectedExe.value,
      beforeSessionId: beforeId.value || null,
      afterSessionId: afterId.value || null
    });
    if (r?.ok) gameCompare.value = r;
  } catch {} finally {
    compareBusy.value = false;
  }
}

async function tagSelectedSession(which, labelText) {
  const sid = which === 'before' ? beforeId.value : afterId.value;
  if (!selectedExe.value || !sid) return;
  const r = await api('/api/benchmarks/tag-session', {
    exeName: selectedExe.value,
    sessionId: sid,
    label: labelText
  });
  notify(r?.message || 'Updated session tag.', !r?.ok);
  await loadOverview(true);
}

async function startInGameBenchmark() {
  capBusy.value = true;
  try {
    const r = await api('/api/benchmarks/game-capture/start', {
      durationSec: Number(capDuration.value) || 60,
      countdownSec: Number(capCountdown.value) || 3,
      label: capLabel.value.trim() || '60s Benchmark'
    });
    notify(r?.message || 'Started benchmark.', !r?.ok);
    if (r?.state && lab.value) lab.value.captureState = r.state;
    if (r?.ok) ensureCapturePolling();
  } catch (err) {
    notify(`Benchmark start failed: ${err?.message || err}`, true);
  } finally {
    capBusy.value = false;
  }
}

async function stopInGameBenchmark() {
  const r = await api('/api/benchmarks/game-capture/stop', {});
  if (r?.state && lab.value) lab.value.captureState = r.state;
  stopCapturePolling();
  notify(r?.message || 'Benchmark stopped.');
}

function ensureCapturePolling() {
  if (capPollTimer) return;
  capPollTimer = setInterval(async () => {
    try {
      const r = await api('/api/benchmarks/game-capture/status');
      if (r?.ok && r.state) {
        if (lab.value) lab.value.captureState = r.state;
        if (!r.state.active) {
          stopCapturePolling();
          await loadOverview(true);
        }
      }
    } catch {}
  }, 1000);
}

function stopCapturePolling() {
  if (capPollTimer) {
    clearInterval(capPollTimer);
    capPollTimer = null;
  }
}

async function runDesktopMicroBenchmark() {
  microBusy.value = true;
  microProgressLabel.value = 'Measuring CPU Single-Core, Multi-Core, 1ms Timer Jitter, DDR Bandwidth & NVMe IOPS…';
  microPollTimer = setInterval(async () => {
    try {
      const r = await api('/api/benchmarks/overview');
      if (r?.microStatus?.busy) {
        microProgressLabel.value = `${r.microStatus.phase} (${r.microStatus.progressPct}%)…`;
      }
    } catch {}
  }, 1100);
  try {
    const r = await api('/api/benchmarks/micro/run', {
      label: microLabel.value.trim() || ''
    });
    notify(r?.message || 'Micro-Benchmark finished!', !r?.ok);
    await loadOverview(true);
  } catch (err) {
    notify(`Micro-Benchmark failed: ${err?.message || err}`, true);
  } finally {
    if (microPollTimer) { clearInterval(microPollTimer); microPollTimer = null; }
    microBusy.value = false;
    microProgressLabel.value = '';
  }
}

async function setMicroBaseline(id) {
  const r = await api('/api/benchmarks/micro/tag', { id, label: 'Baseline' });
  if (r?.ok) {
    notify('Pinned selected Whole-PC Micro-Benchmark run as Baseline!');
    await loadOverview(true);
  }
}

async function revertRegressionNow() {
  if (!lab.value?.regressionAlert) return;
  revertBusy.value = true;
  try {
    const r = await api('/api/benchmarks/revert-tweak', {
      ledgerId: lab.value.regressionAlert.suspectLedgerId || ''
    });
    notify(r?.message || 'Reverted latest tweak!', !r?.ok);
    await loadOverview(true);
  } catch (err) {
    notify(`Revert failed: ${err?.message || err}`, true);
  } finally {
    revertBusy.value = false;
  }
}

async function dismissRegression() {
  await api('/api/benchmarks/dismiss-regression', {});
  if (lab.value) lab.value.regressionAlert = null;
}

function fmtDelta(val, suffix = '%', lowerIsBetter = false) {
  const n = Number(val || 0);
  const sign = n > 0 ? '+' : '';
  const good = lowerIsBetter ? n < -0.5 : n > 0.5;
  const bad = lowerIsBetter ? n > 1.5 : n < -1.5;
  return {
    text: `${sign}${n}${suffix}`,
    cls: good ? 'delta-good' : (bad ? 'delta-bad' : 'delta-neutral')
  };
}

function verdictBadgeClass(tier) {
  if (tier === 'emerald' || tier === 'lime') return 'badge-emerald';
  if (tier === 'rose') return 'badge-rose';
  if (tier === 'amber') return 'badge-amber';
  return 'badge-cyan';
}

// --- ECHARTS 1: FRAME-TIME & GPUBUSY TIMELINE ---
const frameTimelineChartOption = computed(() => {
  const cmp = gameCompare.value?.comparison;
  if (!cmp) return null;
  const bArr = cmp.before?.frameTimelineMs || [];
  const aArr = cmp.after?.frameTimelineMs || [];
  const gbArr = cmp.after?.gpuBusyTimelineMs || [];
  const len = Math.max(bArr.length, aArr.length);
  if (len < 3) return null;
  const xs = Array.from({ length: len }, (_, i) => `${Math.round(((i + 1) / len) * 100)}%`);
  const series = [];
  if (bArr.length) {
    series.push({
      name: `Before FrameTime (${cmp.before?.label || cmp.before?.date})`,
      type: 'line',
      smooth: 0.2,
      showSymbol: false,
      data: bArr,
      lineStyle: { color: '#fdbc4b', width: 1.8, type: 'dashed' },
      itemStyle: { color: '#fdbc4b' }
    });
  }
  if (aArr.length) {
    series.push({
      name: `After FrameTime (${cmp.after?.label || cmp.after?.date})`,
      type: 'line',
      smooth: 0.2,
      showSymbol: false,
      data: aArr,
      lineStyle: { color: '#2ecc71', width: 2.2 },
      itemStyle: { color: '#2ecc71' },
      areaStyle: { color: 'rgba(46,204,113,0.10)' }
    });
  }
  if (gbArr.length) {
    series.push({
      name: 'After GPUBusy (PresentMon 2.6)',
      type: 'line',
      smooth: 0.2,
      showSymbol: false,
      data: gbArr,
      lineStyle: { color: '#3daee9', width: 1.8 },
      itemStyle: { color: '#3daee9' }
    });
  }
  return {
    tooltip: { trigger: 'axis', backgroundColor: '#171a1d', borderColor: '#3a4046', textStyle: { color: '#eff0f1' } },
    legend: { bottom: 0, textStyle: { color: '#9aa4ad', fontSize: 11 } },
    grid: { top: 18, left: 46, right: 18, bottom: 38 },
    xAxis: { type: 'category', data: xs, axisLabel: { color: '#8d98a5', fontSize: 10.5 } },
    yAxis: { type: 'value', name: 'ms (Lower = Smoother)', nameTextStyle: { fontSize: 10.5 }, splitLine: { lineStyle: { color: 'rgba(255,255,255,0.06)' } } },
    series
  };
});

// --- ECHARTS 2: PERCENTILE STUTTER TAIL CURVE (AVG -> P50 -> P95 -> P99 -> P99.9 ms) ---
const percentileChartOption = computed(() => {
  const cmp = gameCompare.value?.comparison;
  if (!cmp?.before || !cmp?.after) return null;
  const b = cmp.before;
  const a = cmp.after;
  const cats = ['Avg ms', 'P50 Median', 'P95 Tail', 'P99 (1% Low)', 'P99.9 (0.1% Low)'];
  const bData = [b.avgFrameMs || 0, b.p50Ms || b.avgFrameMs || 0, b.p95Ms || b.p99Ms || 0, b.p99Ms || 0, b.p999Ms || b.p99Ms || 0];
  const aData = [a.avgFrameMs || 0, a.p50Ms || a.avgFrameMs || 0, a.p95Ms || a.p99Ms || 0, a.p99Ms || 0, a.p999Ms || a.p99Ms || 0];
  return {
    tooltip: { trigger: 'axis', backgroundColor: '#171a1d', borderColor: '#3a4046', textStyle: { color: '#eff0f1' } },
    legend: { bottom: 0, textStyle: { color: '#9aa4ad', fontSize: 11 } },
    grid: { top: 18, left: 46, right: 18, bottom: 38 },
    xAxis: { type: 'category', data: cats, axisLabel: { color: '#8d98a5', fontSize: 10.5 } },
    yAxis: { type: 'value', name: 'Frame Time (ms)', nameTextStyle: { fontSize: 10.5 }, splitLine: { lineStyle: { color: 'rgba(255,255,255,0.06)' } } },
    series: [
      { name: 'Before (Baseline)', type: 'bar', data: bData, itemStyle: { color: '#f39c12', borderRadius: [4, 4, 0, 0] } },
      { name: 'After (Optimized)', type: 'bar', data: aData, itemStyle: { color: '#2ecc71', borderRadius: [4, 4, 0, 0] } }
    ]
  };
});

// --- ECHARTS 3: PER-GAME SESSION EVOLUTION (AVG FPS + 1% LOW ACROSS RUNS) ---
const evolutionChartOption = computed(() => {
  const sessions = currentGameSessions.value;
  if (!sessions || sessions.length < 2) return null;
  const xs = sessions.map((s, idx) => s.label ? `#${idx + 1} ${s.label}` : `#${idx + 1} ${(s.date || '').slice(5)}`);
  return {
    tooltip: { trigger: 'axis', backgroundColor: '#171a1d', borderColor: '#3a4046', textStyle: { color: '#eff0f1' } },
    legend: { bottom: 0, textStyle: { color: '#9aa4ad', fontSize: 11 } },
    grid: { top: 18, left: 46, right: 18, bottom: 38 },
    xAxis: { type: 'category', data: xs, axisLabel: { color: '#8d98a5', fontSize: 10.5 } },
    yAxis: { type: 'value', name: 'FPS (Higher = Faster)', nameTextStyle: { fontSize: 10.5 }, splitLine: { lineStyle: { color: 'rgba(255,255,255,0.06)' } } },
    series: [
      { name: 'Average FPS', type: 'line', smooth: 0.2, data: sessions.map(s => s.avgFps), lineStyle: { color: '#3daee9', width: 2.3 }, itemStyle: { color: '#3daee9' } },
      { name: '1% Low FPS (Smoothness)', type: 'line', smooth: 0.2, data: sessions.map(s => s.low1Fps), lineStyle: { color: '#2ecc71', width: 2.3 }, itemStyle: { color: '#2ecc71' } },
      { name: '0.1% Low FPS', type: 'line', smooth: 0.2, data: sessions.map(s => s.low01Fps), lineStyle: { color: '#9b59b6', width: 1.6, type: 'dashed' }, itemStyle: { color: '#9b59b6' } }
    ]
  };
});

onMounted(() => loadOverview(false));
onUnmounted(() => {
  stopCapturePolling();
  if (microPollTimer) clearInterval(microPollTimer);
});
</script>

<template>
  <div style="display:flex;flex-direction:column;gap:13px;">
    <!-- 0. REGRESSION DETECTED -> 1-CLICK REVERT BANNER -->
    <div v-if="lab?.regressionAlert" class="card accent-rose" style="padding:12px 15px;border:1px solid rgba(231,76,60,0.55);">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;">
        <div>
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <span class="badge badge-rose">Regression Detected</span>
            <strong style="font-size:13.5px;color:var(--text-main);">{{ lab.regressionAlert.gameName }} ({{ lab.regressionAlert.detectedAt }})</strong>
          </div>
          <div style="font-size:12px;color:var(--text-main);margin-top:4px;">{{ lab.regressionAlert.summary }}</div>
          <div style="font-size:11.5px;color:var(--text-muted);margin-top:2px;">
            Suspect Change: <strong>{{ lab.regressionAlert.suspectTitle }}</strong>
          </div>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-rose" :disabled="revertBusy" @click="revertRegressionNow">
            <BreezeIcon name="undo" :size="13" /> {{ revertBusy ? 'Reverting…' : '1-Click Revert Tweak' }}
          </button>
          <button class="btn btn-sm btn-cyan" @click="dismissRegression">Keep Current &amp; Dismiss</button>
        </div>
      </div>
    </div>

    <!-- 1. IN-GAME 60s CONTROLLED A/B BENCHMARK RECORDER (PRESENTMON 2.6 ETW + HOTKEY) -->
    <div class="card accent-copper" style="padding:13px 15px;">
      <div style="display:flex;justify-content:space-between;align-items:flex-start;flex-wrap:wrap;gap:10px;">
        <div>
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <strong style="font-size:14.5px;color:var(--text-main);">Controlled In-Game A/B Benchmark Recorder (PresentMon 2.6 ETW + Live Sensors)</strong>
            <span class="badge badge-copper">Hotkey: {{ lab?.benchmarkHotkey || 'Ctrl+Alt+Shift+B' }}</span>
            <span class="badge" :class="lab?.presentMonReady ? 'badge-emerald' : 'badge-amber'">
              {{ lab?.presentMonReady ? 'PresentMon 2.6 GPUBusy Ready' : 'Overlay Frame Sampler Ready' }}
            </span>
          </div>
          <div style="font-size:11.5px;color:var(--text-muted);margin-top:4px;">
            Stand in the same in-game spot, press <code>Ctrl+Alt+Shift+B</code> (or click Start below) to record a clean 30–90s run with exact <code>FrameTime</code>, <code>GPUBusy</code>, <code>CPUWait</code>, <code>1% / 0.1% Lows</code>, <code>FPS/Watt</code>, and auto-stamped Rig/Mod config. Every normal play session is also auto-recorded with a 15s loading-screen warmup filter!
          </div>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" :disabled="loading" @click="loadOverview(true)">
            <BreezeIcon name="refresh" :size="13" /> Sync Sessions &amp; CapFrameX
          </button>
        </div>
      </div>

      <div style="display:flex;flex-wrap:wrap;gap:8px;align-items:center;margin-top:10px;">
        <input v-model="capLabel" class="input" style="width:230px;padding:5px 9px;font-size:12px;" placeholder="Run tag (e.g. Baseline / After Tune)" />
        <button class="btn btn-sm btn-amber" @click="capLabel = 'Baseline (Before)'">Tag: Baseline</button>
        <button class="btn btn-sm btn-emerald" @click="capLabel = 'After Whole-PC Optimization'">Tag: After Optimization</button>
        <select v-model.number="capDuration" class="input" style="width:110px;padding:5px 8px;font-size:12px;">
          <option :value="30">30s Capture</option>
          <option :value="60">60s Capture</option>
          <option :value="90">90s Capture</option>
        </select>
        <select v-model.number="capCountdown" class="input" style="width:125px;padding:5px 8px;font-size:12px;">
          <option :value="0">0s Countdown</option>
          <option :value="3">3s Countdown</option>
          <option :value="5">5s Countdown</option>
        </select>
        <button
          v-if="!lab?.captureState?.active"
          class="btn btn-sm btn-emerald"
          :disabled="capBusy"
          @click="startInGameBenchmark"
        >
          <BreezeIcon name="play" :size="13" /> Start In-Game Benchmark
        </button>
        <button v-else class="btn btn-sm btn-rose" @click="stopInGameBenchmark">
          Stop Capture ({{ lab.captureState.remainingSec }}s left)
        </button>
      </div>

      <div v-if="lab?.captureState?.message || lab?.captureState?.lastMessage" style="margin-top:8px;padding:7px 10px;border-radius:7px;background:var(--surface-subtle);border:1px solid var(--border);font-size:11.5px;color:var(--text-main);">
        <span class="badge" :class="lab.captureState.active ? 'badge-emerald' : 'badge-cyan'" style="margin-right:6px;">
          {{ lab.captureState.phase || 'idle' }}
        </span>
        {{ lab.captureState.lastMessage }}
      </div>
    </div>

    <!-- 2. PER-GAME BEFORE VS AFTER SCIENTIFIC COMPARATOR & ECHARTS -->
    <div class="card accent-emerald" style="padding:14px 16px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;margin-bottom:10px;">
        <div>
          <strong style="font-size:14.5px;color:var(--text-main);">Before vs. After Game Session Proof Comparator</strong>
          <div style="font-size:11.5px;color:var(--text-muted);">
            Apples-to-Apples VRR-cap awareness, ±2.5% run-to-run variance filter, 15s loading-spike filter, and background RAM/VRAM stealer diff.
          </div>
        </div>
        <div v-if="(lab?.games || []).length" style="display:flex;gap:8px;flex-wrap:wrap;align-items:center;">
          <select v-model="selectedExe" class="input" style="min-width:210px;padding:5px 9px;font-size:12.5px;font-weight:700;" @change="onSelectGame">
            <option v-for="g in lab.games" :key="g.exeName" :value="g.exeName">
              {{ g.gameName }} ({{ (g.sessions || []).length }} run{{ (g.sessions || []).length === 1 ? '' : 's' }} • Avg {{ g.avgFps }} FPS)
            </option>
          </select>
        </div>
      </div>

      <div v-if="!(lab?.games || []).length" style="padding:18px;text-align:center;color:var(--text-muted);font-size:12.5px;background:var(--surface-subtle);border-radius:8px;">
        No recorded 3D game sessions yet. Launch any game (or press <code>Ctrl+Alt+Shift+B</code> inside a game) and UCC will automatically stamp and compare your Before &amp; After runs here!
      </div>

      <template v-else-if="gameCompare?.comparison">
        <!-- Session A & Session B Pickers -->
        <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(270px,1fr));gap:10px;margin-bottom:12px;">
          <div style="padding:9px 11px;border-radius:8px;background:var(--surface-subtle);border:1px solid var(--border);">
            <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:5px;">
              <strong style="font-size:11.5px;color:var(--amber);">RUN A — BEFORE (BASELINE)</strong>
              <button class="btn btn-sm btn-amber" style="padding:2px 7px;font-size:10.5px;" @click="tagSelectedSession('before', 'Baseline')">Pin as Baseline</button>
            </div>
            <select v-model="beforeId" class="input" style="width:100%;padding:5px 8px;font-size:12px;" @change="refreshGameComparison(false)">
              <option v-for="(s, idx) in currentGameSessions" :key="s.sessionId || idx" :value="s.sessionId">
                #{{ idx + 1 }} • {{ s.date }} {{ s.label ? `[${s.label}]` : '' }} — Avg {{ s.avgFps }} / 1% {{ s.low1Fps }} FPS ({{ s.gpuProfile || s.source }})
              </option>
            </select>
            <div style="font-size:10.5px;color:var(--text-muted);margin-top:5px;">
              Config: {{ [gameCompare.comparison.before.gpuProfile, gameCompare.comparison.before.powerPlan, gameCompare.comparison.before.resolution, gameCompare.comparison.before.upscalerAndMods].filter(Boolean).join(' • ') || 'Auto-captured session' }}
            </div>
          </div>

          <div style="padding:9px 11px;border-radius:8px;background:var(--surface-subtle);border:1px solid var(--border);">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:5px;">
              <strong style="font-size:11.5px;color:var(--emerald);">RUN B — AFTER (OPTIMIZED)</strong>
              <div style="display:flex;align-items:center;gap:5px;flex-wrap:wrap;">
                <input
                  v-model="tagInput"
                  type="text"
                  class="input"
                  style="width:130px;padding:2px 7px;font-size:11px;"
                  placeholder="Custom tag..."
                  @keydown.enter.prevent="tagInput.trim() && (tagSelectedSession('after', tagInput.trim()), tagInput = '')"
                />
                <button
                  class="btn btn-sm btn-cyan"
                  style="padding:2px 7px;font-size:10.5px;"
                  :disabled="!tagInput.trim()"
                  @click="tagSelectedSession('after', tagInput.trim()); tagInput = ''"
                >Tag Custom</button>
                <button class="btn btn-sm btn-emerald" style="padding:2px 7px;font-size:10.5px;" @click="tagSelectedSession('after', 'After Optimization')">Tag Optimized</button>
              </div>
            </div>
            <select v-model="afterId" class="input" style="width:100%;padding:5px 8px;font-size:12px;" @change="refreshGameComparison(false)">
              <option v-for="(s, idx) in currentGameSessions" :key="s.sessionId || idx" :value="s.sessionId">
                #{{ idx + 1 }} • {{ s.date }} {{ s.label ? `[${s.label}]` : '' }} — Avg {{ s.avgFps }} / 1% {{ s.low1Fps }} FPS ({{ s.gpuProfile || s.source }})
              </option>
            </select>
            <div style="font-size:10.5px;color:var(--text-muted);margin-top:5px;">
              Config: {{ [gameCompare.comparison.after.gpuProfile, gameCompare.comparison.after.powerPlan, gameCompare.comparison.after.resolution, gameCompare.comparison.after.upscalerAndMods].filter(Boolean).join(' • ') || 'Auto-captured session' }}
            </div>
          </div>
        </div>

        <!-- VERDICT BANNER + CONFIG DIFFS + APPLES-TO-APPLES GUARDRAILS -->
        <div style="padding:11px 13px;border-radius:8px;background:var(--surface-row);border:1px solid var(--accent-border);margin-bottom:12px;">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <span class="badge" :class="verdictBadgeClass(gameCompare.comparison.verdictTier)" style="font-size:12px;padding:3px 9px;">
              {{ gameCompare.comparison.verdictBadge }}
            </span>
            <span style="font-size:12.5px;color:var(--text-main);font-weight:600;">{{ gameCompare.comparison.verdictSummary }}</span>
          </div>
          <div v-if="(gameCompare.comparison.configDiffs || []).length" style="display:flex;gap:6px;flex-wrap:wrap;margin-top:7px;">
            <span v-for="(cd, i) in gameCompare.comparison.configDiffs" :key="i" class="badge badge-purple">{{ cd }}</span>
          </div>
          <div v-if="(gameCompare.comparison.warnings || []).length" style="margin-top:7px;display:flex;flex-direction:column;gap:3px;">
            <div v-for="(w, i) in gameCompare.comparison.warnings" :key="i" style="font-size:11px;color:var(--amber);">
              ⚠ {{ w }}
            </div>
          </div>
        </div>

        <!-- 8 DELTA KPI CARDS -->
        <div class="bench-kpi-grid">
          <div class="bench-kpi">
            <div class="bench-kpi-lbl">Average FPS</div>
            <div class="bench-kpi-val">{{ gameCompare.comparison.before.avgFps }} → <strong>{{ gameCompare.comparison.after.avgFps }}</strong></div>
            <div :class="fmtDelta(gameCompare.comparison.deltas.avgFpsPct).cls">{{ fmtDelta(gameCompare.comparison.deltas.avgFpsPct).text }}</div>
          </div>
          <div class="bench-kpi">
            <div class="bench-kpi-lbl">1% Low FPS (Smoothness)</div>
            <div class="bench-kpi-val">{{ gameCompare.comparison.before.low1Fps }} → <strong>{{ gameCompare.comparison.after.low1Fps }}</strong></div>
            <div :class="fmtDelta(gameCompare.comparison.deltas.low1FpsPct).cls">{{ fmtDelta(gameCompare.comparison.deltas.low1FpsPct).text }}</div>
          </div>
          <div class="bench-kpi">
            <div class="bench-kpi-lbl">0.1% Low FPS (Micro-Hitch)</div>
            <div class="bench-kpi-val">{{ gameCompare.comparison.before.low01Fps }} → <strong>{{ gameCompare.comparison.after.low01Fps }}</strong></div>
            <div :class="fmtDelta(gameCompare.comparison.deltas.low01FpsPct).cls">{{ fmtDelta(gameCompare.comparison.deltas.low01FpsPct).text }}</div>
          </div>
          <div class="bench-kpi">
            <div class="bench-kpi-lbl">P99 Frame-Time (Lower = Better)</div>
            <div class="bench-kpi-val">{{ gameCompare.comparison.before.p99Ms }} → <strong>{{ gameCompare.comparison.after.p99Ms }} ms</strong></div>
            <div :class="fmtDelta(gameCompare.comparison.deltas.p99MsPct, '%', true).cls">{{ fmtDelta(gameCompare.comparison.deltas.p99MsPct, '%', true).text }}</div>
          </div>
          <div class="bench-kpi">
            <div class="bench-kpi-lbl">Stutters / Min</div>
            <div class="bench-kpi-val">{{ gameCompare.comparison.before.stuttersPerMin }} → <strong>{{ gameCompare.comparison.after.stuttersPerMin }}</strong></div>
            <div :class="fmtDelta(gameCompare.comparison.deltas.stutterDelta, '/m', true).cls">{{ fmtDelta(gameCompare.comparison.deltas.stutterDelta, '/m', true).text }}</div>
          </div>
          <div class="bench-kpi">
            <div class="bench-kpi-lbl">GPUBusy / CPUWait (PresentMon)</div>
            <div class="bench-kpi-val">
              <template v-if="gameCompare.comparison.after.avgGpuBusyMs > 0">
                {{ gameCompare.comparison.after.avgGpuBusyMs }}ms GPU / <strong>{{ gameCompare.comparison.after.avgCpuWaitMs }}ms Wait</strong>
              </template>
              <template v-else>{{ gameCompare.comparison.after.bottleneck || 'Balanced' }}</template>
            </div>
            <div :class="fmtDelta(gameCompare.comparison.deltas.cpuWaitDeltaMs, ' ms CPUWait', true).cls">
              {{ gameCompare.comparison.after.avgGpuBusyMs > 0 ? fmtDelta(gameCompare.comparison.deltas.cpuWaitDeltaMs, ' ms Wait', true).text : 'Press Ctrl+Alt+Shift+B' }}
            </div>
          </div>
          <div class="bench-kpi">
            <div class="bench-kpi-lbl">GPU Power &amp; Efficiency</div>
            <div class="bench-kpi-val">{{ gameCompare.comparison.before.avgGpuPower || '—' }}W → <strong>{{ gameCompare.comparison.after.avgGpuPower || '—' }}W</strong></div>
            <div :class="fmtDelta(gameCompare.comparison.deltas.fpsPerWattPct, '% FPS/W').cls">
              {{ gameCompare.comparison.deltas.fpsPerWattPct ? fmtDelta(gameCompare.comparison.deltas.fpsPerWattPct, '% FPS/W').text : 'Power Tracked' }}
            </div>
          </div>
          <div class="bench-kpi">
            <div class="bench-kpi-lbl">Peak GPU HotSpot</div>
            <div class="bench-kpi-val">{{ gameCompare.comparison.before.peakGpuHotSpot || '—' }}° → <strong>{{ gameCompare.comparison.after.peakGpuHotSpot || '—' }}°C</strong></div>
            <div :class="fmtDelta(gameCompare.comparison.deltas.hotSpotDeltaC, ' °C', true).cls">
              {{ gameCompare.comparison.deltas.hotSpotDeltaC ? fmtDelta(gameCompare.comparison.deltas.hotSpotDeltaC, ' °C', true).text : 'Thermal Healthy' }}
            </div>
          </div>
        </div>

        <!-- ECHARTS ROW: FRAME-TIME TIMELINE + PERCENTILE CURVE -->
        <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(340px,1fr));gap:12px;margin-top:12px;">
          <div v-if="frameTimelineChartOption" style="padding:10px;border-radius:8px;background:var(--surface-subtle);border:1px solid var(--border);">
            <strong style="font-size:12px;color:var(--text-main);">Frame-Time &amp; GPUBusy Delivery Timeline (ms)</strong>
            <EChartBox :option="frameTimelineChartOption" height="225px" />
          </div>
          <div v-if="percentileChartOption" style="padding:10px;border-radius:8px;background:var(--surface-subtle);border:1px solid var(--border);">
            <strong style="font-size:12px;color:var(--text-main);">Frame-Time Percentile Tail (Avg → P99.9 Micro-Stutter Tail)</strong>
            <EChartBox :option="percentileChartOption" height="225px" />
          </div>
        </div>

        <!-- PER-GAME EVOLUTION CHART & TWEAK TIMELINE -->
        <div v-if="evolutionChartOption || (gameCompare.timeline || []).length" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(340px,1fr));gap:12px;margin-top:12px;">
          <div v-if="evolutionChartOption" style="padding:10px;border-radius:8px;background:var(--surface-subtle);border:1px solid var(--border);">
            <strong style="font-size:12px;color:var(--text-main);">FPS &amp; 1% Low Evolution Across All Recorded Sessions</strong>
            <EChartBox :option="evolutionChartOption" height="220px" />
          </div>
          <div style="padding:10px 12px;border-radius:8px;background:var(--surface-subtle);border:1px solid var(--border);max-height:260px;overflow-y:auto;">
            <strong style="font-size:12px;color:var(--text-main);display:block;margin-bottom:6px;">Chronological Optimization &amp; Session Ledger</strong>
            <div v-for="(item, idx) in (gameCompare.timeline || [])" :key="idx" style="padding:5px 0;border-bottom:1px solid var(--border);font-size:11.3px;">
              <div style="display:flex;justify-content:space-between;gap:8px;">
                <span>
                  <span class="badge" :class="item.kind === 'tweak' ? 'badge-purple' : 'badge-emerald'" style="margin-right:5px;">
                    {{ item.kind === 'tweak' ? 'TWEAK' : 'RUN' }}
                  </span>
                  <strong style="color:var(--text-main);">{{ item.title }}</strong>
                </span>
                <span style="color:var(--text-muted);font-size:10.5px;">{{ item.timestamp }}</span>
              </div>
              <div style="color:var(--text-muted);margin-top:2px;">{{ item.detail }}</div>
            </div>
          </div>
        </div>
      </template>
    </div>

    <!-- 3. 15-SECOND WHOLE-PC DESKTOP MICRO-BENCHMARK (INSTANT OS / CPU / 1MS TIMER / DDR / NVME / AI PROOF) -->
    <div class="card accent-cyan" style="padding:14px 16px;">
      <div style="display:flex;justify-content:space-between;align-items:flex-start;flex-wrap:wrap;gap:10px;">
        <div>
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <strong style="font-size:14.5px;color:var(--text-main);">15-Second Whole-PC Desktop Micro-Benchmark (No Game Launch Needed)</strong>
            <span class="badge badge-cyan">CPU 1T/nT • 1ms Timer Jitter • DDR Bandwidth • NVMe 4K IOPS • Local AI</span>
          </div>
          <div style="font-size:11.5px;color:var(--text-muted);margin-top:3px;">
            Instantly verifies single-core CPPC2/SpeedShift boost, HighQoS multi-core throughput, Windows 1ms timer wake precision (µs), RAM bandwidth, NVMe read/write + parallel 4K IOPS, and active Local AI decode speed.
          </div>
        </div>
        <div style="display:flex;gap:7px;align-items:center;flex-wrap:wrap;">
          <input v-model="microLabel" class="input" style="width:205px;padding:5px 9px;font-size:12px;" placeholder="Run label (e.g. After Tune)" />
          <button class="btn btn-sm btn-emerald" :disabled="microBusy" @click="runDesktopMicroBenchmark">
            <BreezeIcon name="zap" :size="13" />
            {{ microBusy ? 'Running 15s Benchmark…' : 'Run 15s Whole-PC Micro-Benchmark' }}
          </button>
        </div>
      </div>

      <div v-if="microBusy && microProgressLabel" style="margin-top:9px;padding:8px 11px;border-radius:7px;background:var(--surface-subtle);border:1px solid var(--accent-border);font-size:12px;color:var(--cyan);">
        ⚡ {{ microProgressLabel }}
      </div>

      <!-- Micro-Benchmark Baseline vs Latest Delta Strip -->
      <div v-if="lab?.microComparison" class="bench-kpi-grid" style="margin-top:11px;">
        <div class="bench-kpi">
          <div class="bench-kpi-lbl">Composite Rig Score</div>
          <div class="bench-kpi-val">{{ lab.microComparison.before.compositeScore }} → <strong>{{ lab.microComparison.after.compositeScore }}</strong></div>
          <div :class="fmtDelta(lab.microComparison.deltas.compositePct).cls">{{ fmtDelta(lab.microComparison.deltas.compositePct).text }}</div>
        </div>
        <div class="bench-kpi">
          <div class="bench-kpi-lbl">CPU Single-Core Boost</div>
          <div class="bench-kpi-val">{{ lab.microComparison.before.singleCoreGops }} → <strong>{{ lab.microComparison.after.singleCoreGops }} GOPS</strong></div>
          <div :class="fmtDelta(lab.microComparison.deltas.singleCorePct).cls">{{ fmtDelta(lab.microComparison.deltas.singleCorePct).text }}</div>
        </div>
        <div class="bench-kpi">
          <div class="bench-kpi-lbl">CPU Multi-Core Parallel</div>
          <div class="bench-kpi-val">{{ lab.microComparison.before.multiCoreGops }} → <strong>{{ lab.microComparison.after.multiCoreGops }} GOPS</strong></div>
          <div :class="fmtDelta(lab.microComparison.deltas.multiCorePct).cls">{{ fmtDelta(lab.microComparison.deltas.multiCorePct).text }}</div>
        </div>
        <div class="bench-kpi">
          <div class="bench-kpi-lbl">1ms Timer Jitter (Lower = Tighter)</div>
          <div class="bench-kpi-val">{{ lab.microComparison.before.avgTimerJitterUs }} → <strong>{{ lab.microComparison.after.avgTimerJitterUs }} µs</strong></div>
          <div :class="fmtDelta(lab.microComparison.deltas.timerJitterDropPct, '%', true).cls">{{ fmtDelta(lab.microComparison.deltas.timerJitterDropPct, '%', true).text }}</div>
        </div>
        <div class="bench-kpi">
          <div class="bench-kpi-lbl">DDR Memory Bandwidth</div>
          <div class="bench-kpi-val">{{ lab.microComparison.before.ramBandwidthGBps }} → <strong>{{ lab.microComparison.after.ramBandwidthGBps }} GB/s</strong></div>
          <div :class="fmtDelta(lab.microComparison.deltas.ramBandwidthPct).cls">{{ fmtDelta(lab.microComparison.deltas.ramBandwidthPct).text }}</div>
        </div>
        <div class="bench-kpi">
          <div class="bench-kpi-lbl">NVMe Seq Read &amp; 4K IOPS</div>
          <div class="bench-kpi-val">{{ lab.microComparison.after.nvmeSeqReadMBps }} MB/s • <strong>{{ lab.microComparison.after.nvmeParallel4kIops }} IOPS</strong></div>
          <div :class="fmtDelta(lab.microComparison.deltas.nvmeIopsPct).cls">{{ fmtDelta(lab.microComparison.deltas.nvmeIopsPct, '% IOPS').text }}</div>
        </div>
      </div>

      <!-- Micro-Benchmark Run History Table -->
      <div v-if="(lab?.microRuns || []).length" style="margin-top:11px;overflow-x:auto;">
        <table class="perf-table" style="width:100%;font-size:11.5px;">
          <thead>
            <tr>
              <th>Date</th>
              <th>Tag</th>
              <th>Score</th>
              <th>1T / nT GOPS</th>
              <th>Timer Jitter</th>
              <th>RAM GB/s (Lat)</th>
              <th>NVMe Read/Write (4K IOPS)</th>
              <th>Power &amp; GPU</th>
              <th>Action</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="r in lab.microRuns" :key="r.id">
              <td style="white-space:nowrap;color:var(--text-muted);">{{ r.timestamp }}</td>
              <td>
                <span class="badge" :class="String(r.label).toLowerCase().includes('baseline') ? 'badge-amber' : 'badge-emerald'">
                  {{ r.label || 'Run' }}
                </span>
              </td>
              <td style="font-weight:800;color:var(--text-main);">{{ r.compositeScore }}</td>
              <td>{{ r.singleCoreGops }} / <strong>{{ r.multiCoreGops }}</strong> ({{ r.multiCoreScalingRatio }}×)</td>
              <td>{{ r.avgTimerJitterUs }} µs (P99 {{ r.p99TimerJitterUs }} µs)</td>
              <td>{{ r.ramBandwidthGBps }} GB/s ({{ r.ramLatencyNs }} ns)</td>
              <td>{{ r.nvmeSeqReadMBps }} / {{ r.nvmeSeqWriteMBps }} MB/s ({{ r.nvmeParallel4kIops }} IOPS)</td>
              <td style="color:var(--text-muted);">{{ r.powerPlan }} • {{ r.gpuProfile }}</td>
              <td>
                <button
                  v-if="!String(r.label).toLowerCase().includes('baseline')"
                  class="btn btn-sm btn-amber"
                  style="padding:2px 7px;font-size:10.5px;"
                  @click="setMicroBaseline(r.id)"
                >
                  Set Baseline
                </button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  </div>
</template>

<style scoped>
.bench-kpi-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(175px, 1fr));
  gap: 8px;
}
.bench-kpi {
  padding: 9px 11px;
  border-radius: 8px;
  background: var(--surface-subtle);
  border: 1px solid var(--border);
}
.bench-kpi-lbl {
  font-size: 10.8px;
  color: var(--text-muted);
}
.bench-kpi-val {
  font-size: 13.5px;
  color: var(--text-main);
  margin: 3px 0;
}
.delta-good {
  font-size: 11.5px;
  font-weight: 800;
  color: #2ecc71;
}
.delta-bad {
  font-size: 11.5px;
  font-weight: 800;
  color: #e74c3c;
}
.delta-neutral {
  font-size: 11.5px;
  font-weight: 600;
  color: var(--text-muted);
}
</style>
