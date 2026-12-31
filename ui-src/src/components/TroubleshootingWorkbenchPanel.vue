<script setup>
import { ref, onMounted } from 'vue';
import { api, notify, switchTab } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const emit = defineEmits(['repaired']);

const mode = ref('wizards'); // wizards | signals | preflight | timeline | uiaudit
const busy = ref('');
const actionBanner = ref(null);

// 1. Symptom Wizards
const gameSearch = ref('');
const activeWizard = ref(null);
const SYMPTOMS = [
  { id: 'game_crash', label: "Game Won't Launch / Crashes / Low FPS", icon: 'gamepad', hue: 'btn-emerald', desc: 'PE DLLs, proxy bitness, 0-byte cfgs, SFX archives, dGPU pin, High-DPI, LAA, Unity jobs' },
  { id: 'no_sound', label: 'No Sound / Wrong Speaker / Silent Chimes', icon: 'volume-2', hue: 'btn-cyan', desc: 'Default output hijack, sample rate, EqAPO hook, #Include chain, live 15ms WASAPI' },
  { id: 'mic_dead', label: 'Mic Dead / Quiet / Robotic in Discord', icon: 'mic', hue: 'btn-pink', desc: 'Mic mute/gain, 48 kHz RNNoise check, APO Capture hook, Windows Mic Privacy' },
  { id: 'keyboard_hotkeys', label: 'Keyboard Wheel / Media Keys / Ctrl+Alt+T', icon: 'sliders', hue: 'btn-purple', desc: 'Win32 hotkey registration, conflict holders, media key router, OS mouse/kbd read-back' },
  { id: 'display_tv_hdr', label: 'Monitor / TV Switch / Refresh Rate / HDR', icon: 'monitor', hue: 'btn-teal', desc: 'Active displays, native max Hz verification, Desk/TV topology' },
  { id: 'black_screen', label: 'Screen Goes Black / Flickers / Display Drops', icon: 'monitor', hue: 'btn-rose', desc: 'Windows MPO VRR flicker fix, 10s DX12 TDR cushion, RDNA2 HAGS check, ULPS/PCIe link-drop shield & DWM leak check' },
  { id: 'pc_reboot_gpu', label: 'PC Shut Down / Froze / Whole-PC Crash', icon: 'cpu', hue: 'btn-rose', desc: 'Kernel-Power 41 / Event 6008, UE/DX12 GPUCrash, GPU TDR 4101, WHEA, DWM RAM leak & GPU OC Transient Guard' },
  { id: 'controller_wheel', label: 'Controller / Wheel Missing or Double-Input', icon: 'gamepad', hue: 'btn-indigo', desc: 'Live XInput/HID controller detection & USB Selective Suspend state' },
  { id: 'achievements_popups', label: 'Achievements / Pop-Ups / Chimes Missing', icon: 'star', hue: 'btn-gold', desc: 'FileSystemWatcher round-trip, WASAPI chime test, bundled GOG x64/x86 DLLs' },
  { id: 'updates_multiplayer', label: 'Updates / DRM-Free Patcher / Co-Op Failing', icon: 'globe', hue: 'btn-copper', desc: 'Universal Steam/GOG/Epic/DRM-Free version inventory & dedicated servers' },
  { id: 'app_slow_ai', label: 'App Slow / UI Glitch / Local AI Error', icon: 'sparkles', hue: 'btn-amber', desc: 'Local llama-server :18080 health, Live BIST probes & Runtime Fault Bus' }
];

// 2. Visual Signal Chains & Input/Hotkey Tracer
const audioChain = ref(null);
const inputTracer = ref(null);

// 3. Game Preflight & Conflict Scanner
const libPreflight = ref(null);
const conflicts = ref(null);

// 4. Black-Box Flight Recorder & Change Ledger
const timeline = ref(null);

// 5. In-App Live UI & Asset Self-Auditor (Runs directly inside WebView2 JS — 0 external tools!)
const uiAudit = ref(null);

onMounted(() => {
  loadSignals();
});

function statusBadge(st) {
  if (st === 'pass') return 'badge-emerald';
  if (st === 'warn') return 'badge-amber';
  if (st === 'fail') return 'badge-rose';
  return 'badge-cyan';
}

async function runWizard(symId) {
  busy.value = `wiz_${symId}`;
  try {
    const r = await api('/api/diagnostics/workbench/wizard', {
      symptomId: symId,
      targetGame: symId === 'game_crash' ? gameSearch.value.trim() : ''
    });
    activeWizard.value = r;
    notify(r?.summary || 'Troubleshooter finished.', !r?.ok);
  } catch (e) {
    notify(`Wizard failed: ${e?.message || e}`, true);
  } finally {
    busy.value = '';
  }
}

const allWizardsSummary = ref(null);
async function runAllTenWizards() {
  busy.value = 'wiz_all';
  const rows = [];
  let firstIssue = null;
  try {
    for (const s of SYMPTOMS) {
      const r = await api('/api/diagnostics/workbench/wizard', {
        symptomId: s.id,
        targetGame: s.id === 'game_crash' ? gameSearch.value.trim() : ''
      });
      if (r) {
        rows.push({ id: s.id, label: s.label, pass: r.passCount || 0, warn: r.warnCount || 0, fail: r.failCount || 0, summary: r.summary || '' });
        if (!firstIssue && ((r.failCount || 0) > 0 || (r.warnCount || 0) > 0)) firstIssue = r;
      }
    }
    allWizardsSummary.value = rows;
    if (firstIssue) activeWizard.value = firstIssue;
    const totalFails = rows.reduce((a, b) => a + b.fail, 0);
    const totalWarns = rows.reduce((a, b) => a + b.warn, 0);
    notify(`Ran all 11 Symptom Wizards: ${totalFails} fail(s), ${totalWarns} warning(s).`, totalFails > 0);
  } finally {
    busy.value = '';
  }
}

async function fixBatchWorkbenchItems(items, label) {
  const fixable = (items || []).filter(x => x.fixAction && (x.status === 'fail' || x.status === 'warn' || !x.status));
  if (!fixable.length) { notify(`No fixable issues in ${label}!`); return; }
  busy.value = 'batch_wb';
  let done = 0;
  try {
    for (const it of fixable) {
      await api('/api/diagnostics/workbench/action', { action: it.fixAction, params: it.fixParams || {}, ...(it.fixParams || {}) });
      done++;
    }
    actionBanner.value = { ok: true, text: `Applied ${done} safe fix(es) in ${label}!` };
    notify(actionBanner.value.text);
    if (mode.value === 'wizards' && activeWizard.value?.symptomId) await runWizard(activeWizard.value.symptomId);
    else if (mode.value === 'signals') await loadSignals();
    else if (mode.value === 'preflight') await loadPreflightAndConflicts();
    emit('repaired');
  } finally {
    busy.value = '';
  }
}

async function revertAllLedgerChanges() {
  const unreverted = (timeline.value?.changeLedger || []).filter(ch => !ch.reverted && ch.revertAction);
  if (!unreverted.length) { notify('No unreverted changes in the ledger.'); return; }
  if (!(await askConfirm({
    title: 'Revert All Ledger Changes',
    message: `Revert ALL ${unreverted.length} unreverted system change(s) in reverse chronological order?`,
    confirmLabel: 'Revert All Changes',
    hue: 'amber',
    icon: 'undo'
  }))) return;
  busy.value = 'revert_all_ledger';
  let done = 0;
  try {
    for (const ch of unreverted) {
      const r = await api('/api/diagnostics/workbench/action', { action: 'revert_ledger_entry', params: { id: ch.id }, id: ch.id });
      if (r?.ok) done++;
    }
    notify(`Reverted ${done}/${unreverted.length} change ledger entry(s)!`);
    await loadTimeline();
    emit('repaired');
  } finally {
    busy.value = '';
  }
}

async function loadSignals() {
  busy.value = 'signals';
  try {
    const [ac, it] = await Promise.all([
      api('/api/diagnostics/workbench/audio-chain'),
      api('/api/diagnostics/workbench/input-tracer')
    ]);
    if (ac?.ok) audioChain.value = ac;
    if (it?.ok) inputTracer.value = it;
  } catch (e) {
    notify(`Signal tracer failed: ${e?.message || e}`, true);
  } finally {
    busy.value = '';
  }
}

async function loadPreflightAndConflicts() {
  busy.value = 'preflight';
  try {
    const [pf, cf] = await Promise.all([
      api('/api/diagnostics/workbench/preflight/library'),
      api('/api/diagnostics/workbench/conflicts')
    ]);
    if (pf?.ok) libPreflight.value = pf;
    if (cf?.ok) conflicts.value = cf;
  } catch (e) {
    notify(`Preflight scan failed: ${e?.message || e}`, true);
  } finally {
    busy.value = '';
  }
}

async function loadTimeline() {
  busy.value = 'timeline';
  try {
    const r = await api('/api/diagnostics/workbench/timeline');
    if (r?.ok) timeline.value = r;
  } catch (e) {
    notify(`Timeline load failed: ${e?.message || e}`, true);
  } finally {
    busy.value = '';
  }
}

async function runWorkbenchFix(action, params = {}, key = '') {
  if (!action) return;
  busy.value = key || action;
  try {
    const r = await api('/api/diagnostics/workbench/action', { action, params, ...params });
    actionBanner.value = { ok: !!r?.ok, text: r?.message || action };
    notify(r?.message || action, !r?.ok);
    if (r?.navigateTab) switchTab(r.navigateTab);
    // Automatic Before -> After re-verification of whichever view is active!
    if (mode.value === 'wizards' && activeWizard.value?.symptomId) {
      await runWizard(activeWizard.value.symptomId);
    } else if (mode.value === 'signals') {
      await loadSignals();
    } else if (mode.value === 'preflight') {
      await loadPreflightAndConflicts();
    } else if (mode.value === 'timeline') {
      await loadTimeline();
    }
    emit('repaired');
  } catch (e) {
    actionBanner.value = { ok: false, text: e?.message || String(e) };
    notify(`Fix failed: ${e?.message || e}`, true);
  } finally {
    busy.value = '';
  }
}

function runLiveUiSelfAudit() {
  const checkedAt = new Date().toTimeString().slice(0, 8);
  const hueRx = /\bbtn-(cyan|emerald|teal|purple|indigo|amber|gold|copper|rose|pink|violet|slate|primary|danger|secondary|ghost|subtle|link|icon|close)\b/;
  const btns = Array.from(document.querySelectorAll('button.btn, a.btn'));
  const bareBtns = btns.filter(el => {
    const st = getComputedStyle(el);
    if (st.display === 'none' || st.visibility === 'hidden') return false;
    return !hueRx.test(el.className);
  }).map(el => (el.textContent || '').trim().slice(0, 40) || el.title || 'unnamed');

  const svgs = Array.from(document.querySelectorAll('svg[data-icon]'));
  const blankIcons = svgs.filter(s => s.children.length === 0).map(s => s.getAttribute('data-icon'));

  const imgs = Array.from(document.querySelectorAll('img'));
  const brokenImgs = imgs.filter(i => i.complete && i.naturalWidth === 0 && i.getAttribute('src')).map(i => i.getAttribute('src'));

  const overflowPx = Math.max(0, Math.round(document.documentElement.scrollWidth - window.innerWidth));
  const perfEntries = (performance.getEntriesByType?.('resource') || []);
  const failedAssets = perfEntries
    .filter(e => (e.name.includes('/assets/') || e.name.endsWith('.js') || e.name.endsWith('.css')) && e.transferSize === 0 && e.decodedBodySize === 0 && e.responseStatus >= 400)
    .map(e => `${e.responseStatus} ${e.name.split('/').pop()}`);

  const checks = [
    {
      id: 'ui_btns', title: '1. Semantic 11-Hue Button Color Coding',
      status: bareBtns.length === 0 ? 'pass' : 'warn',
      detail: bareBtns.length === 0 ? `All ${btns.length} visible .btn controls carry semantic color classes.` : `${bareBtns.length} uncolored .btn found: ${bareBtns.slice(0, 4).join(', ')}`
    },
    {
      id: 'ui_icons', title: '2. Vector Icon Rendering (Zero Blank SVGs)',
      status: blankIcons.length === 0 ? 'pass' : 'fail',
      detail: blankIcons.length === 0 ? `All ${svgs.length} BreezeIcon SVGs rendered geometry cleanly.` : `Blank icons: ${blankIcons.join(', ')}`
    },
    {
      id: 'ui_imgs', title: '3. Loaded Images & Artwork Integrity',
      status: brokenImgs.length === 0 ? 'pass' : 'warn',
      detail: brokenImgs.length === 0 ? `${imgs.length} visible image(s) verified loaded.` : `${brokenImgs.length} broken image(s): ${brokenImgs.slice(0, 3).join(', ')}`
    },
    {
      id: 'ui_overflow', title: '4. Viewport Fit & Zero Horizontal Overflow',
      status: overflowPx <= 2 ? 'pass' : 'warn',
      detail: overflowPx <= 2 ? `Viewport ${window.innerWidth}×${window.innerHeight} fits cleanly (0 px overflow).` : `Horizontal overflow of ${overflowPx} px detected at ${window.innerWidth}×${window.innerHeight}.`
    },
    {
      id: 'ui_assets', title: '5. Bundled JS/CSS Asset Delivery (0 HTTP 404s)',
      status: failedAssets.length === 0 ? 'pass' : 'fail',
      detail: failedAssets.length === 0 ? `Inspected ${perfEntries.length} loaded resources — 0 failed assets.` : `Failed assets: ${failedAssets.join(', ')}`
    }
  ];

  const fails = checks.filter(c => c.status === 'fail').length;
  const warns = checks.filter(c => c.status === 'warn').length;
  uiAudit.value = {
    checkedAt,
    ok: fails === 0,
    summary: fails === 0 && warns === 0
      ? `All 5 live WebView2 UI & asset checks passed cleanly at ${window.innerWidth}×${window.innerHeight}!`
      : `${fails} error(s), ${warns} warning(s) found on current view.`,
    checks
  };
  notify(uiAudit.value.summary, fails > 0);
}

function selectMode(m) {
  mode.value = m;
  if (m === 'signals' && !audioChain.value) loadSignals();
  else if (m === 'preflight' && !libPreflight.value) loadPreflightAndConflicts();
  else if (m === 'timeline' && !timeline.value) loadTimeline();
  else if (m === 'uiaudit' && !uiAudit.value) runLiveUiSelfAudit();
}
</script>

<template>
  <div style="display:flex;flex-direction:column;gap:12px;">
    <!-- Zero-LLM Workbench Sub-Bar -->
    <div class="card accent-cyan" style="padding:10px 12px;">
      <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
        <div>
          <strong style="font-size:13.5px;color:var(--text-main);">Zero-LLM Self-Service Debug, Troubleshoot &amp; Fix Workbench</strong>
          <div style="font-size:11.6px;color:var(--text-muted);">
            Pinpoint exact hardware/OS/game root causes, fix in 1 click, and auto-verify Before → After — 100% locally without any AI or internet.
          </div>
        </div>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-emerald" :class="mode === 'wizards' ? 'btn-solid' : ''" @click="selectMode('wizards')">
          <BreezeIcon name="zap" :size="12" /> Fix My Problem (11 Wizards)
        </button>
        <button class="btn btn-sm btn-cyan" :class="mode === 'signals' ? 'btn-solid' : ''" @click="selectMode('signals')">
          <BreezeIcon name="activity" :size="12" /> Audio/Mic Chain &amp; Input Tracer
        </button>
        <button class="btn btn-sm btn-teal" :class="mode === 'preflight' ? 'btn-solid' : ''" @click="selectMode('preflight')">
          <BreezeIcon name="gamepad" :size="12" /> Game Preflight &amp; Conflict Scanner
        </button>
        <button class="btn btn-sm btn-purple" :class="mode === 'timeline' ? 'btn-solid' : ''" @click="selectMode('timeline')">
          <BreezeIcon name="undo" :size="12" /> Flight Recorder &amp; Undo Ledger
        </button>
        <button class="btn btn-sm btn-amber" :class="mode === 'uiaudit' ? 'btn-solid' : ''" @click="selectMode('uiaudit')">
          <BreezeIcon name="eye" :size="12" /> Live UI &amp; Asset Auditor
        </button>
      </div>
    </div>

    <div
      v-if="actionBanner"
      class="explain-box"
      :style="{ borderColor: actionBanner.ok ? 'var(--emerald)' : 'var(--rose)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '8px' }"
    >
      <span :style="{ color: actionBanner.ok ? 'var(--text-emerald)' : 'var(--text-rose)' }">{{ actionBanner.text }}</span>
      <button class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="actionBanner = null"><BreezeIcon name="x" :size="11" /></button>
    </div>

    <!-- ================================================================ -->
    <!-- 1. SYMPTOM-FIRST GUIDED TROUBLESHOOTER ("FIX MY PROBLEM")        -->
    <!-- ================================================================ -->
    <div v-if="mode === 'wizards'" style="display:flex;flex-direction:column;gap:10px;">
      <div class="card accent-emerald">
        <div class="card-title">
          <span>What's Going Wrong? Pick a Symptom — Runs Live Probes &amp; Pinpoints Exact Fix</span>
          <button class="btn btn-sm btn-emerald" :disabled="!!busy" @click="runAllTenWizards">
            <BreezeIcon name="activity" :size="12" /> {{ busy === 'wiz_all' ? 'Running All 11 Wizards…' : 'Run All 11 Symptom Wizards' }}
          </button>
        </div>
        <div v-if="allWizardsSummary" style="margin-bottom:10px;display:flex;gap:5px;flex-wrap:wrap;">
          <button
            v-for="w in allWizardsSummary"
            :key="w.id"
            class="btn btn-sm"
            :class="w.fail > 0 ? 'btn-rose' : (w.warn > 0 ? 'btn-amber' : 'btn-emerald')"
            @click="runWizard(w.id)"
          >{{ w.label.split(' / ')[0] }} ({{ w.fail > 0 ? `${w.fail}F` : (w.warn > 0 ? `${w.warn}W` : 'OK') }})</button>
        </div>
        <div style="display:flex;gap:8px;align-items:center;margin-bottom:10px;flex-wrap:wrap;">
          <input
            v-model="gameSearch"
            type="text"
            class="input"
            placeholder="Optional: Type a specific game name (e.g. Skyrim, GTA IV, Streets of Rage 4) before clicking 'Game Won't Launch'…"
            style="flex:1;min-width:260px;"
          />
        </div>
        <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(280px,1fr));gap:10px;">
          <button
            v-for="s in SYMPTOMS"
            :key="s.id"
            class="btn btn-card btn-solid"
            :class="s.hue"
            style="height:auto !important;min-height:76px;white-space:normal !important;align-items:flex-start;justify-content:flex-start;"
            :disabled="!!busy"
            @click="runWizard(s.id)"
          >
            <div style="display:flex;align-items:flex-start;gap:7px;font-weight:700;font-size:12.4px;line-height:1.34;width:100%;white-space:normal;">
              <BreezeIcon :name="s.icon" :size="14" style="flex-shrink:0;margin-top:2px;" />
              <span style="min-width:0;overflow-wrap:break-word;white-space:normal;">{{ busy === `wiz_${s.id}` ? 'Running Live Probes…' : s.label }}</span>
            </div>
            <div style="font-size:11.2px;opacity:0.88;font-weight:400;line-height:1.42;width:100%;overflow-wrap:break-word;white-space:normal;margin-top:3px;">{{ s.desc }}</div>
          </button>
        </div>
      </div>

      <div v-if="activeWizard" class="card" :class="activeWizard.failCount > 0 ? 'accent-rose' : (activeWizard.warnCount > 0 ? 'accent-amber' : 'accent-emerald')">
        <div class="card-title">
          <span>{{ activeWizard.title }}</span>
          <div class="btn-row">
            <span class="badge" :class="activeWizard.failCount > 0 ? 'badge-rose' : (activeWizard.warnCount > 0 ? 'badge-amber' : 'badge-emerald')">
              {{ activeWizard.passCount }} Pass • {{ activeWizard.warnCount }} Warn • {{ activeWizard.failCount }} Fail ({{ activeWizard.durationMs }} ms)
            </span>
            <button v-if="(activeWizard.steps || []).some(s => s.fixAction && (s.status === 'fail' || s.status === 'warn'))" class="btn btn-sm btn-emerald" :disabled="!!busy" @click="fixBatchWorkbenchItems(activeWizard.steps, activeWizard.title)">
              <BreezeIcon name="zap" :size="12" /> Fix All Safe Issues
            </button>
            <button class="btn btn-sm btn-cyan" :disabled="!!busy" @click="runWizard(activeWizard.symptomId)">
              <BreezeIcon name="refresh" :size="12" /> Re-Test Now
            </button>
          </div>
        </div>
        <div style="font-size:12px;color:var(--text-main);margin-bottom:8px;"><strong>{{ activeWizard.summary }}</strong></div>
        <div style="display:flex;flex-direction:column;gap:6px;">
          <div
            v-for="st in (activeWizard.steps || [])"
            :key="st.id"
            style="padding:8px 10px;border-radius:7px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;"
          >
            <div style="flex:1;min-width:240px;">
              <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                <span class="badge" :class="statusBadge(st.status)">{{ String(st.status || '').toUpperCase() }}</span>
                <strong style="font-size:12.4px;">{{ st.title }}</strong>
              </div>
              <div style="font-size:11.6px;color:var(--text-muted);margin-top:3px;">{{ st.detail }}</div>
              <div v-if="st.rootCause" style="font-size:11.6px;color:var(--text-rose);margin-top:2px;"><strong>Cause:</strong> {{ st.rootCause }}</div>
            </div>
            <button
              v-if="st.fixAction"
              class="btn btn-sm btn-emerald"
              :disabled="!!busy"
              @click="runWorkbenchFix(st.fixAction, st.fixParams || {}, st.id)"
            >
              <BreezeIcon name="zap" :size="12" /> {{ st.fixLabel || '1-Click Fix & Re-Test' }}
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- 2. VISUAL AUDIO/MIC SIGNAL CHAIN & LIVE INPUT/HOTKEY TRACER      -->
    <!-- ================================================================ -->
    <div v-else-if="mode === 'signals'" style="display:flex;flex-direction:column;gap:10px;">
      <div style="display:flex;justify-content:flex-end;">
        <button class="btn btn-sm btn-cyan" :disabled="busy === 'signals'" @click="loadSignals">
          <BreezeIcon name="refresh" :size="12" /> {{ busy === 'signals' ? 'Refreshing Live Chains…' : 'Refresh Live Audio, Mic & Input Signals' }}
        </button>
      </div>

      <div v-if="audioChain" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(360px,1fr));gap:10px;">
        <div class="card accent-cyan">
          <div class="card-title">
            <span>Speaker / Headset Output Chain</span>
            <div class="btn-row">
              <span class="badge badge-cyan">Peak {{ audioChain.outputPeakPct }}%</span>
              <button v-if="(audioChain.outputHops || []).some(h => h.fixAction)" class="btn btn-sm btn-emerald" :disabled="!!busy" @click="fixBatchWorkbenchItems(audioChain.outputHops, 'Output Chain')">Fix All Output Hops</button>
            </div>
          </div>
          <div style="font-size:11.6px;color:var(--text-dim);margin-bottom:8px;">Active: <strong>{{ audioChain.defaultOutput }}</strong></div>
          <div style="display:flex;flex-direction:column;gap:6px;">
            <div v-for="h in audioChain.outputHops" :key="h.id" style="padding:7px 9px;border-radius:7px;background:var(--surface-row);border:1px solid var(--border-subtle);">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
                <div style="display:flex;align-items:center;gap:6px;">
                  <span class="badge" :class="statusBadge(h.status)">{{ h.status.toUpperCase() }}</span>
                  <strong style="font-size:12px;">{{ h.title }}</strong>
                </div>
                <button v-if="h.fixAction" class="btn btn-sm btn-emerald" :disabled="!!busy" @click="runWorkbenchFix(h.fixAction, h.fixParams || {}, h.id)">
                  {{ h.fixLabel || 'Fix Hop' }}
                </button>
              </div>
              <div style="font-size:11.5px;color:var(--text-muted);margin-top:3px;">{{ h.detail }}</div>
              <div v-if="h.rootCause" style="font-size:11.4px;color:var(--text-amber);margin-top:2px;">{{ h.rootCause }}</div>
            </div>
          </div>
        </div>

        <div class="card accent-pink">
          <div class="card-title">
            <span>Microphone &amp; Discord Capture Chain</span>
            <div class="btn-row">
              <span class="badge badge-pink">Peak {{ audioChain.micPeakPct }}%</span>
              <button v-if="(audioChain.micHops || []).some(h => h.fixAction)" class="btn btn-sm btn-emerald" :disabled="!!busy" @click="fixBatchWorkbenchItems(audioChain.micHops, 'Mic Chain')">Fix All Mic Hops</button>
            </div>
          </div>
          <div style="font-size:11.6px;color:var(--text-dim);margin-bottom:8px;">Active: <strong>{{ audioChain.defaultMic }}</strong></div>
          <div style="display:flex;flex-direction:column;gap:6px;">
            <div v-for="h in audioChain.micHops" :key="h.id" style="padding:7px 9px;border-radius:7px;background:var(--surface-row);border:1px solid var(--border-subtle);">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
                <div style="display:flex;align-items:center;gap:6px;">
                  <span class="badge" :class="statusBadge(h.status)">{{ h.status.toUpperCase() }}</span>
                  <strong style="font-size:12px;">{{ h.title }}</strong>
                </div>
                <button v-if="h.fixAction" class="btn btn-sm btn-emerald" :disabled="!!busy" @click="runWorkbenchFix(h.fixAction, h.fixParams || {}, h.id)">
                  {{ h.fixLabel || 'Fix Hop' }}
                </button>
              </div>
              <div style="font-size:11.5px;color:var(--text-muted);margin-top:3px;">{{ h.detail }}</div>
              <div v-if="h.rootCause" style="font-size:11.4px;color:var(--text-rose);margin-top:2px;">{{ h.rootCause }}</div>
            </div>
          </div>
        </div>
      </div>

      <div v-if="inputTracer" class="card accent-purple">
        <div class="card-title">
          <span>Live Global Hotkeys, Keyboard Media Hook &amp; OS Input Read-Back Proof</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-emerald" :disabled="!!busy" @click="runWorkbenchFix('reregister_hotkeys', {}, 're_hk')">Re-Register All Hotkeys</button>
            <button class="btn btn-sm btn-cyan" :disabled="!!busy" @click="runWorkbenchFix('heal_keyboard_media', {}, 'heal_kb')">Heal Keyboard Media</button>
          </div>
        </div>
        <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(240px,1fr));gap:6px;margin-bottom:10px;">
          <div v-for="s in (inputTracer.shortcuts || [])" :key="s.id" style="padding:6px 9px;border-radius:6px;background:var(--surface-row);border:1px solid var(--border-subtle);font-size:11.5px;">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
              <strong>{{ s.hotkey }}</strong>
              <span class="badge" :class="!s.enabled ? 'badge-cyan' : (s.registered ? 'badge-emerald' : 'badge-rose')">
                {{ !s.enabled ? 'OFF' : (s.registered ? 'LIVE' : `ERR ${s.errorCode}`) }}
              </span>
            </div>
            <div style="color:var(--text-muted);margin-top:2px;">{{ s.label }}</div>
          </div>
        </div>

        <div v-if="inputTracer.possibleHotkeyHolders?.length" style="font-size:11.6px;color:var(--text-dim);margin-bottom:10px;">
          <strong>Running apps that also register global hotkeys:</strong>
          {{ inputTracer.possibleHotkeyHolders.map(p => `${p.name} (PID ${p.pid})`).join(' • ') }}
        </div>

        <div style="display:flex;flex-direction:column;gap:6px;">
          <div v-for="o in (inputTracer.osInputReadBack || [])" :key="o.id" style="padding:6px 9px;border-radius:6px;background:var(--surface-row);display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;font-size:11.6px;">
            <div>
              <span class="badge" :class="statusBadge(o.status)" style="margin-right:6px;">{{ o.status.toUpperCase() }}</span>
              <strong>{{ o.title }}:</strong> {{ o.detail }}
            </div>
            <button v-if="o.fixAction" class="btn btn-sm btn-emerald" :disabled="!!busy" @click="runWorkbenchFix(o.fixAction, {}, o.id)">
              {{ o.fixLabel }}
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- 3. FULL-LIBRARY GAME PREFLIGHT & CONFLICT / BLOAT SCANNER        -->
    <!-- ================================================================ -->
    <div v-else-if="mode === 'preflight'" style="display:flex;flex-direction:column;gap:10px;">
      <div class="card accent-teal">
        <div class="card-title">
          <span>Full-Library Pre-Launch Game Preflight Scanner (PE DLLs, Stubs, Archives, dGPU, DPI, LAA, Unity, Dumps)</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-teal" :disabled="busy === 'preflight'" @click="loadPreflightAndConflicts">
              <BreezeIcon name="refresh" :size="12" /> {{ busy === 'preflight' ? 'Scanning All Installed Games…' : 'Scan Entire Library Now' }}
            </button>
            <button v-if="(libPreflight?.brokenCount || 0) + (libPreflight?.warningCount || 0) > 0" class="btn btn-sm btn-emerald" :disabled="!!busy" @click="runWorkbenchFix('run_universal_auto_opt', {}, 'fix_all_pf')">
              <BreezeIcon name="zap" :size="12" /> 1-Click Auto-Fix All Flagged Games
            </button>
          </div>
        </div>
        <div v-if="libPreflight" style="font-size:12px;">
          <div style="margin-bottom:8px;">
            <span class="badge badge-emerald" style="margin-right:6px;">{{ libPreflight.cleanCount }} Optimal</span>
            <span class="badge badge-amber" style="margin-right:6px;">{{ libPreflight.warningCount }} Warnings</span>
            <span class="badge" :class="libPreflight.brokenCount > 0 ? 'badge-rose' : 'badge-emerald'" style="margin-right:8px;">{{ libPreflight.brokenCount }} Broken</span>
            <span style="color:var(--text-muted);">{{ libPreflight.summary }} ({{ libPreflight.durationMs }} ms)</span>
          </div>
          <div v-if="libPreflight.flaggedGames?.length" style="display:flex;flex-direction:column;gap:6px;max-height:360px;overflow-y:auto;">
            <div v-for="g in libPreflight.flaggedGames" :key="g.exe || g.name" style="padding:8px 10px;border-radius:7px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;justify-content:space-between;align-items:flex-start;gap:10px;flex-wrap:wrap;">
              <div style="flex:1;min-width:250px;">
                <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                  <span class="badge" :class="g.failCount > 0 ? 'badge-rose' : 'badge-amber'">Score {{ g.healthScore }}/100</span>
                  <strong>{{ g.name }}</strong>
                  <span style="font-size:11px;color:var(--text-dim);">{{ g.source }} • {{ g.arch }}</span>
                </div>
                <div v-for="c in g.checks.filter(x => x.status === 'fail' || x.status === 'warn')" :key="c.id" style="font-size:11.4px;margin-top:2px;" :style="{ color: c.status === 'fail' ? 'var(--text-rose)' : 'var(--text-amber)' }">
                  • <strong>{{ c.title }}:</strong> {{ c.detail }}
                </div>
              </div>
              <button
                class="btn btn-sm btn-emerald"
                :disabled="!!busy"
                @click="runWorkbenchFix('preflight_fix_game', { gameName: g.name, dir: g.dir, exe: g.exe, source: g.source }, `pf_${g.name}`)"
              >
                <BreezeIcon name="zap" :size="12" /> 1-Click Fix &amp; Re-Verify
              </button>
            </div>
          </div>
          <div v-else style="color:var(--text-emerald);font-weight:600;">
            Zero broken or unoptimized games across your entire library!
          </div>
        </div>
      </div>

      <div class="card accent-amber">
        <div class="card-title">
          <span>Deterministic Background Bloat &amp; Conflict Scanner</span>
          <div class="btn-row">
            <span class="badge" :class="(conflicts?.conflictCount || 0) > 0 ? 'badge-amber' : 'badge-emerald'">
              {{ conflicts?.conflictCount || 0 }} Active Conflict(s)
            </span>
            <button v-if="(conflicts?.issues || []).some(i => i.fixAction)" class="btn btn-sm btn-emerald" :disabled="!!busy" @click="fixBatchWorkbenchItems(conflicts.issues, 'Conflicts')">Resolve All Conflicts</button>
          </div>
        </div>
        <div v-if="!conflicts?.issues?.length" style="font-size:12px;color:var(--text-emerald);">
          0 background launcher RAM hogs (&gt;220 MB), 0 virtual audio hijacks, 0 idle GPU OC traps, and 0 display anomalies.
        </div>
        <div v-else style="display:flex;flex-direction:column;gap:6px;">
          <div v-for="it in conflicts.issues" :key="it.id" style="padding:8px 10px;border-radius:7px;background:var(--surface-row);display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
            <div style="flex:1;min-width:240px;">
              <span class="badge" :class="statusBadge(it.status)" style="margin-right:6px;">{{ it.status.toUpperCase() }}</span>
              <strong style="font-size:12.2px;">{{ it.title }}</strong>
              <div style="font-size:11.5px;color:var(--text-muted);margin-top:2px;">{{ it.detail }}</div>
            </div>
            <button v-if="it.fixAction" class="btn btn-sm btn-emerald" :disabled="!!busy" @click="runWorkbenchFix(it.fixAction, it.fixParams || {}, it.id)">
              {{ it.fixLabel || 'Resolve' }}
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- 4. BLACK-BOX FLIGHT RECORDER & UNIFIED "UNDO ANYTHING" LEDGER    -->
    <!-- ================================================================ -->
    <div v-else-if="mode === 'timeline'" style="display:flex;flex-direction:column;gap:10px;">
      <div style="display:flex;justify-content:flex-end;">
        <button class="btn btn-sm btn-cyan" :disabled="busy === 'timeline'" @click="loadTimeline">
          <BreezeIcon name="refresh" :size="12" /> Refresh Flight Recorder &amp; Change Ledger
        </button>
      </div>

      <div v-if="timeline?.crashCorrelations?.length" class="card accent-rose">
        <div class="card-title"><span>Automatic Crash-to-Timeline Correlations (90s Black-Box Replay Before Crash)</span></div>
        <div v-for="(c, idx) in timeline.crashCorrelations" :key="idx" style="padding:8px 10px;border-radius:7px;background:var(--surface-row);margin-bottom:6px;font-size:11.8px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
            <strong>[{{ c.eventTime }}] {{ c.eventSummary }}</strong>
            <button v-if="c.suggestedFixAction" class="btn btn-sm btn-emerald" :disabled="!!busy" @click="runWorkbenchFix(c.suggestedFixAction, {}, `cor_${idx}`)">
              {{ c.suggestedFixLabel || 'Apply Suggested Fix' }}
            </button>
          </div>
          <div style="color:var(--text-amber);margin-top:3px;">{{ c.verdict }}</div>
          <div v-for="pe in (c.precedingEvents || [])" :key="pe.id" style="font-size:11.2px;color:var(--text-muted);margin-top:2px;padding-left:10px;">
            ↳ [{{ pe.localTime }} • {{ pe.category }}] {{ pe.action }}: {{ pe.detail }}
          </div>
        </div>
      </div>

      <div class="card accent-purple">
        <div class="card-title">
          <span>Unified Change &amp; Rollback Ledger ("What Changed &amp; Undo Anything")</span>
          <div class="btn-row">
            <span class="badge badge-purple">{{ timeline?.changeLedger?.length || 0 }} Recorded Changes</span>
            <button v-if="(timeline?.changeLedger || []).some(ch => !ch.reverted && ch.revertAction)" class="btn btn-sm btn-amber" :disabled="!!busy" @click="revertAllLedgerChanges">
              <BreezeIcon name="undo" :size="12" /> Revert All Unreverted
            </button>
          </div>
        </div>
        <div v-if="!timeline?.changeLedger?.length" style="font-size:12px;color:var(--text-muted);">
          No system mutations recorded yet this session. Every GPU profile change, APO repair, OS input tweak, and game preflight fix is logged here with Before → After values.
        </div>
        <div v-else style="display:flex;flex-direction:column;gap:5px;max-height:260px;overflow-y:auto;">
          <div v-for="ch in timeline.changeLedger" :key="ch.id" style="padding:7px 9px;border-radius:6px;background:var(--surface-row);display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;font-size:11.6px;">
            <div>
              <span class="badge" :class="ch.reverted ? 'badge-emerald' : 'badge-purple'" style="margin-right:6px;">{{ ch.reverted ? 'REVERTED' : ch.feature }}</span>
              <strong>{{ ch.target }}</strong>
              <span style="color:var(--text-dim);"> ({{ ch.timestamp }})</span>
              <div style="color:var(--text-muted);margin-top:2px;">{{ ch.beforeValue }} → <strong style="color:var(--text-cyan);">{{ ch.afterValue }}</strong></div>
            </div>
            <button v-if="!ch.reverted && ch.revertAction" class="btn btn-sm btn-amber" :disabled="!!busy" @click="runWorkbenchFix('revert_ledger_entry', { id: ch.id }, `rev_${ch.id}`)">
              <BreezeIcon name="undo" :size="12" /> 1-Click Revert
            </button>
          </div>
        </div>
      </div>

      <div class="card accent-cyan">
        <div class="card-title">
          <span>Rolling 7-Day Black-Box Flight Recorder</span>
          <span class="badge badge-cyan">{{ timeline?.flightEvents?.length || 0 }} Events</span>
        </div>
        <div style="display:flex;flex-direction:column;gap:4px;max-height:220px;overflow-y:auto;font-size:11.5px;">
          <div v-for="ev in (timeline?.flightEvents || [])" :key="ev.id" style="padding:5px 8px;border-radius:5px;background:var(--surface-row);display:flex;gap:8px;flex-wrap:wrap;">
            <span style="color:var(--text-dim);font-family:monospace;">{{ ev.localTime }}</span>
            <span class="badge" :class="ev.riskTag === 'high-power' ? 'badge-rose' : 'badge-cyan'">{{ ev.category }}</span>
            <strong>{{ ev.action }}</strong>
            <span style="color:var(--text-muted);">{{ ev.detail }}</span>
          </div>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- 5. IN-APP LIVE UI & ASSET SELF-AUDITOR (RUNS INSIDE WEBVIEW2)    -->
    <!-- ================================================================ -->
    <div v-else-if="mode === 'uiaudit'" class="card accent-amber">
      <div class="card-title">
        <span>In-App Live WebView2 UI, Button Hue, SVG Icon &amp; Asset Self-Auditor</span>
        <button class="btn btn-sm btn-amber btn-solid" @click="runLiveUiSelfAudit">
          <BreezeIcon name="eye" :size="12" /> Run Live UI Audit Now
        </button>
      </div>
      <div style="font-size:12px;color:var(--text-muted);margin-bottom:8px;">
        Inspects the live rendered DOM right inside this window (no browser scripts or AI required) for uncolored buttons, blank SVG icons, broken artwork, horizontal overflow, and HTTP 404 JS/CSS bundles.
      </div>
      <div v-if="uiAudit" style="display:flex;flex-direction:column;gap:6px;">
        <strong :style="{ color: uiAudit.ok ? 'var(--text-emerald)' : 'var(--text-rose)', fontSize: '12.5px' }">
          {{ uiAudit.summary }} ({{ uiAudit.checkedAt }})
        </strong>
        <div v-for="c in uiAudit.checks" :key="c.id" style="padding:7px 9px;border-radius:6px;background:var(--surface-row);font-size:11.6px;">
          <span class="badge" :class="statusBadge(c.status)" style="margin-right:6px;">{{ c.status.toUpperCase() }}</span>
          <strong>{{ c.title }}:</strong> {{ c.detail }}
        </div>
      </div>
    </div>
  </div>
</template>
