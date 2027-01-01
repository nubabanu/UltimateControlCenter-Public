<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { store, api, notify, loadDashboard, navigateToFeature } from '../stores/appStore';
import { setViewPref } from '../utils/viewPrefs';
import { startVisibilityAwarePoll } from '../utils/visibilityPoll';
import { askConfirm } from '../composables/useConfirm';
import { uiLang as ramLanguage } from '../composables/useI18n';
import BreezeIcon from './BreezeIcon.vue';
import TuningHealthPanel from './TuningHealthPanel.vue';
import FirmwareEvidence from './FirmwareEvidence.vue';
import { focusRecorderIfRequested } from '../utils/hardwareCompanions';
const tuningHealth=ref(null);

const props = defineProps({
  viewMode: { type: String, default: 'all' } // 'performance' | 'drivers' | 'all'
});

const loading = ref(true);
const refreshing = ref(false);
const busyAction = ref('');
const data = ref(null);

// Driver inventory view controls
const driverScope = ref('core'); // 'core' | 'thirdparty' | 'all' | 'problems'
const driverFilter = ref('All');
const driverSearch = ref('');

// Optimizer & HAGS
const adminCmdNotice = ref('');
const showOptAuditDrawer = ref(false);
const gameQuickFixBusy = ref('');

const optUserAudit = computed(() => data.value?.optimizationAudit?.userModePreset || null);
const optAdminAudit = computed(() => data.value?.optimizationAudit?.hardwareAdminUnlock || null);
const optVrrAudit = computed(() => data.value?.optimizationAudit?.vrrFramePacing || null);
const rgbHasActiveConflict = computed(() => {
  const rc = radarData.value?.rgbConflict;
  return !!rc && !rc.ignored && (rc.conflictCount || 0) >= 2;
});
const allReadinessPillarsGreen = computed(() => {
  return !!optUserAudit.value?.allActive
    && !!optAdminAudit.value?.allActive
    && !!optVrrAudit.value?.active
    && !rgbHasActiveConflict.value;
});

// Windows Update official WHQL driver updates
const wuChecking = ref(false);
const wuUpdates = ref(null);
const wuStatus = ref({ running: false, state: 'idle', message: '', logs: [], rebootRequired: false });
let wuTimer = null;

// Shared WinGet job tracker (OC tools, vendor updaters, WinGet upgrades)
const jobStatus = ref({ running: false, kind: 'idle', label: '', completed: 0, total: 0, succeeded: 0, failed: 0, summary: '', logs: [] });
const jobDismissed = ref(false);
let jobTimer = null;

// WinGet upgrades table
const wingetLoading = ref(false);
const wingetResult = ref(null);

// Microsoft Update Catalog WHQL direct .cab modal
const catalogModal = ref({ open: false, loading: false, deviceName: '', query: '', items: [], message: '' });

// v7.48 Native Telemetry Hub: HWiNFO64 Shared Memory & CapFrameX Captures Comparator
const hwinfo = ref(null);
const hwinfoAuto = ref(false);
const hwinfoShowAll = ref(false);
const hwinfoQuery = ref('');
const hwinfoCat = ref('all'); // all | temp | volt | power | current | fan | clock | limit
let hwinfoTimer = null;

// v7.77 Toggleable OLED Overlay & Per-Game Performance Analyzer
const ovStatus = ref(null);
const ovBusy = ref(false);
const ovStats = ref({ summary: { totalGames: 0, totalSessions: 0, smooth: 0, minor: 0, problematic: 0 }, games: [] });
const ovSort = ref('worst'); // worst | low1 | stutters | avg | recent
const ovImporting = ref(false);
let ovTimer = null;

const ovCfg = computed(() => ovStatus.value?.config || {
  enabled: false, mode: 'Full', corner: 'top-left', opacityPct: 88, scalePct: 100,
  rtssMirror: true, showSparkline: true, showSensors: true, autoRecordGames: true,
  enableAlerts: true, alertSound: false, autoLaunchHwInfo: true, pollMs: 500
});
const ovLive = computed(() => ovStatus.value?.live || {});
const hudSections = [
  ['showDesktop','Show on desktop'], ['showPacing','Frame pacing'], ['showCpu','CPU'],
  ['showGpu','GPU'], ['showMemory','RAM and VRAM'], ['showProcesses','Top memory users']
];
const hudColors = [['accentColor','Accent','#3DAEE9'],['textColor','Text','#EEF2F6'],
  ['panelColor','Panel','#070A10'],['warningColor','Warning','#FFB341']];
const hudNumbers = [
  ['marginPx','Edge gap (px)',0,160,18],['warningFps','Warn below (FPS)',1,1000,60],
  ['graphCeilingMs','Graph ceiling (ms)',5,250,50],['cpuWarningC','CPU alert (°C)',60,95,90],
  ['stutterCountWarning','Spike alert count',1,60,6]
];
const hudLayoutKey = computed(()=>ovLive.value.hudGameKey || '');
const hudMode = computed(()=>ovStatus.value?.effectiveMode || ovCfg.value.mode);
const hudRoute = computed(() => {
  const cfg = ovCfg.value, live = ovLive.value;
  if (!cfg.enabled || hudMode.value === 'Off' || (!live.isGameActive && cfg.showDesktop === false)) return 'HUD hidden';
  return cfg.rtssMirror && live.isGameActive && live.rtssMirrored ? 'RTSS text sent' : 'Native HUD';
});
function saveGameHud(mode) {
  const gameModes={...ovCfg.value.gameModes};
  if(!hudLayoutKey.value)return;
  if(mode)gameModes[hudLayoutKey.value]=mode;
  else delete gameModes[hudLayoutKey.value];
  return updateOverlayCfg({gameModes});
}
const hudFrame = n=>Number.isFinite(n) && n>0?n:'—';
const hudRecorded = computed(()=>ovLive.value.isGameActive && ovLive.value.sessionFrames>0);
const hudStatus = computed(()=>{
  const s=ovLive.value;
  if (!s.isGameActive && s.backgroundGame) return 'FPS paused while '+s.backgroundGame+' is in the background';
  return s.captureState || (s.isGameActive?'Waiting for frame data':'No foreground game');
});

const sortedOvGames = computed(() => {
  const list = [...(ovStats.value?.games || [])];
  if (ovSort.value === 'low1') list.sort((a, b) => (a.low1Fps || 0) - (b.low1Fps || 0));
  else if (ovSort.value === 'stutters') list.sort((a, b) => (b.stuttersPerMin || 0) - (a.stuttersPerMin || 0));
  else if (ovSort.value === 'avg') list.sort((a, b) => (b.avgFps || 0) - (a.avgFps || 0));
  else if (ovSort.value === 'recent') list.sort((a, b) => String(b.lastPlayed || '').localeCompare(String(a.lastPlayed || '')));
  else list.sort((a, b) => (a.consistencyScore ?? 100) - (b.consistencyScore ?? 100));
  return list;
});

// Ignore an older response even when its edit has already finished.
let overlayGeneration = 0;
async function loadOverlayStatus() {
  if (ovBusy.value) return;
  const generation = ++overlayGeneration;
  try {
    const r = await api('/api/overlay/status');
    if (r?.ok && !ovBusy.value && generation === overlayGeneration) ovStatus.value = r;
  } catch {}
}

async function loadGameStats() {
  try {
    const r = await api('/api/overlay/game-stats');
    if (r?.ok) ovStats.value = r;
  } catch {}
}

function broadcastOverlay(r) {
  window.dispatchEvent(new CustomEvent('ucc-overlay-changed', { detail: r }));
}

async function toggleOverlayMain(forceVisible = null, mode = null) {
  ++overlayGeneration;
  ovBusy.value = true;
  try {
    const body = {};
    if (forceVisible !== null) body.visible = forceVisible;
    if (mode !== null) body.mode = mode;
    const r = await api('/api/overlay/toggle', body);
    if (r?.ok) {
      ovStatus.value = r;
      broadcastOverlay(r);
      notify(`Performance Overlay ${r.config?.enabled ? `ON (${r.config?.mode})` : 'OFF'} — Ctrl+Alt+O`);
    }
  } catch (err) {
    notify(`Overlay toggle failed: ${err?.message || err}`, true);
  } finally {
    ovBusy.value = false;
  }
}

let overlaySave=Promise.resolve();
function updateOverlayCfg(patch) {
  overlaySave=overlaySave.then(()=>saveOverlayCfg(patch));
  return overlaySave;
}
async function saveOverlayCfg(patch) {
  ++overlayGeneration;
  ovBusy.value = true;
  try {
    if(!ovStatus.value?.config)throw new Error('Refresh overlay status before editing.');
    const next = { ...ovCfg.value, ...patch };
    const r = await api('/api/overlay/config', next);
    if (r?.ok) {
      ovStatus.value = r;
      broadcastOverlay(r);
    } else notify(r?.message || 'Overlay settings could not be updated.',true);
  } catch (err) {
    notify(`Overlay setting update failed: ${err?.message || err}`, true);
  } finally {
    ovBusy.value = false;
  }
}

async function importCapFrameXToAnalyzer() {
  ovImporting.value = true;
  try {
    const r = await api('/api/overlay/game-stats/import-capframex', {});
    notify(r?.message || 'CapFrameX import finished.', !r?.ok);
    await loadGameStats();
  } catch (err) {
    notify(`Import failed: ${err?.message || err}`, true);
  } finally {
    ovImporting.value = false;
  }
}

async function clearOvGameStats(exeName = null) {
  try {
    const r = await api('/api/overlay/game-stats/clear', exeName ? { exeName } : {});
    notify(r?.message || 'Cleared game stats.', !r?.ok);
    await loadGameStats();
  } catch (err) {
    notify(`Clear stats failed: ${err?.message || err}`, true);
  }
}

async function archivePreFixGameBaseline(g) {
  gameQuickFixBusy.value = `arch-${g.exeName}`;
  try {
    const r = await api('/api/overlay/game-stats/archive-baseline', { exeName: g.exeName });
    notify(r?.message || `Archived pre-fix baseline for ${g.gameName}.`, !r?.ok);
    await loadGameStats();
  } catch (err) {
    notify(`Archive baseline failed: ${err?.message || err}`, true);
  } finally {
    gameQuickFixBusy.value = '';
  }
}

async function reviewCapTemplate(exeName, caps, archive=false) {
  const scope=await api('/api/overlay/fixes/rtss-review',{exeName});
  if (!scope?.ok) throw Error(scope?.message || 'Could not verify the selected game.');
  const limits=[caps.cap240,caps.cap480,caps.cap120];
  if (!limits.every(n=>Number.isInteger(n) && n>=0 && n<=1000)) throw Error('Review the FPS limits in Game Studio.');
  const impact=archive?' UCC will also archive the previous baseline if these settings change.':'';
  if (!await askConfirm(scope.exe+'\n\nSave '+limits.join(' / ')+' FPS for 4K240 / FHD480 / TV120 in the UCC template? Running RTSS profiles are unchanged.'+impact,'Review FPS limits')) return null;
  return {id:scope.id,exe:scope.exe,rtssTableStamp:scope.rtssTableStamp,reviewed:true};
}

async function quickFixSingleGame(g) {
  gameQuickFixBusy.value = `fix-${g.exeName}`;
  try {
    const review=await reviewCapTemplate(g.exeName,{cap240:230,cap480:460,cap120:116},true);
    if (!review) return;
    const r = await api('/api/overlay/game-stats/quick-fix', {
      review,
      exeName: g.exeName,
      gameName: g.gameName,
      archiveBaseline: true
    });
    notify(r?.message || `Applied VRR cap & archived pre-fix baseline for ${g.gameName}.`, !r?.ok);
    await Promise.all([loadGameStats(), loadOverview(true)]);
  } catch (err) {
    notify(`Quick fix failed: ${err?.message || err}`, true);
  } finally {
    gameQuickFixBusy.value = '';
  }
}

async function resolveRgbConflictInline(strategy) {
  radarBusy.value = true;
  try {
    const r = await api('/api/perf/bloat-radar/resolve-rgb', { strategy });
    notify(r?.message || 'Updated RGB controller setup.', !r?.ok);
    await Promise.all([loadBloatRadar(), loadOverview(true)]);
  } catch (err) {
    notify(`RGB conflict action failed: ${err?.message || err}`, true);
  } finally {
    radarBusy.value = false;
  }
}

const presetScope = 'Changes may include the active power plan and device sleep settings, Game Mode, capture, startup delay, pointer acceleration and display refresh. Undo covers the saved power plan selection and three Game Bar/capture values only.';
async function optimizeAllPendingPillars() {
  if (!await askConfirm({title:'Review pending settings',message:presetScope+' This also requests administrator changes for kernel, storage and network settings and can stop competing RGB services. Review each section first if unsure.'})) return;
  busyAction.value = 'optimize-all-pending';
  try {
    const run = async (path, body) => {
      const result = await api(path, body);
      if (result?.ok !== true || result.partial || result.pending || result.dryRun)
        throw new Error(result?.message || 'Action was not confirmed. Check the audit before retrying.');
    };
    if (!optUserAudit.value?.allActive) {
      await run('/api/perf/optimize', { action: 'applyOptimalPreset' });
    }
    if (!optAdminAudit.value?.allActive) {
      await run('/api/perf/optimize', { action: 'applyWholePcHardwareAdmin' });
    }
    if (rgbHasActiveConflict.value) {
      const stacks = radarData.value?.rgbConflict?.activeStacks || [];
      const hasRazer = stacks.some(s => String(s).toLowerCase().includes('razer'));
      await run('/api/perf/bloat-radar/resolve-rgb', { strategy: hasRazer ? 'keep_razer' : 'keep_primary' });
    }
    notify('Requests accepted. Check the refreshed audit for active and pending settings.');
  } catch (err) {
    notify(`Auto-optimize error: ${err?.message || err}`, true);
  } finally {
    await Promise.allSettled([loadOverview(true), loadBloatRadar(), loadGameStats()]);
    busyAction.value = '';
  }
}

function ovTierBadge(tier) {
  if (tier === 'Problematic' || tier === 'Check hardware') return 'badge-rose';
  if (tier === 'Minor Dips') return 'badge-amber';
  if (tier === 'Smooth') return 'badge-emerald';
  return 'badge-cyan';
}

const CLOSABLE_STEALER_APPS = new Set([
  'chrome', 'msedge', 'brave', 'firefox', 'opera', 'vivaldi', 'zen',
  'discord', 'spotify', 'qobuz', 'obs64', 'twitchstudio', 'telegram', 'slack', 'teams', 'steamwebhelper'
]);

function parseStealerList(arr) {
  if (!Array.isArray(arr)) return [];
  return arr.map(raw => {
    const s = String(raw || '').trim();
    const m = s.match(/^(.+?)\s+(\d+(?:\.\d+)?[MG])$/i);
    const name = m ? m[1].trim() : s;
    const mem = m ? m[2] : '';
    const closable = CLOSABLE_STEALER_APPS.has(name.toLowerCase());
    const isRazer = /^razer/i.test(name);
    return { raw: s, name, mem, closable, isRazer };
  });
}

const parsedVramStealers = computed(() => parseStealerList(ovLive.value?.topVramStealers));
const parsedRamStealers = computed(() => parseStealerList(ovLive.value?.topRamStealers));

async function offloadBgVram(elevateRazer = false) {
  busyAction.value = elevateRazer ? 'vram-razer' : 'vram-igpu';
  try {
    const r = await api('/api/perf/vram-offload', { elevateRazer });
    notify(r?.message || 'Offloaded background helpers to iGPU.', !r?.ok);
    await Promise.all([loadOverview(true), loadOverlayStatus()]);
    if (r?.promptedUac) {
      setTimeout(() => { loadOverview(true); loadOverlayStatus(); }, 4000);
    }
  } catch (err) {
    notify(`iGPU VRAM offload failed: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

async function undoBgVramOffload() {
  busyAction.value = 'vram-undo';
  try {
    const r = await api('/api/perf/vram-offload/undo', {});
    notify(r?.message || 'Restored app GPU preferences to Windows Default.', !r?.ok);
    await Promise.all([loadOverview(true), loadOverlayStatus()]);
  } catch (err) {
    notify(`Undo failed: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

async function closeStealerApp(procName) {
  busyAction.value = `close-${procName}`;
  try {
    const r = await api('/api/overlay/fixes/apply', {
      exeName: '',
      gameName: 'Live Resource Guard',
      fixId: `close_bg_${procName.toLowerCase()}`,
      title: `Close ${procName}`,
      actionType: 'closeBackgroundApp',
      params: { processName: procName }
    });
    notify(r?.message || `Sent polite close to ${procName}.`, !r?.ok);
    setTimeout(loadOverlayStatus, 900);
  } catch (err) {
    notify(`Close request failed: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

// v7.78 Auto-Diagnostics, PCGamingWiki Fix Finder, Undoable Apply & Before/After Verification
const diagModal = ref({ open: false, loading: false, busyId: '', exeName: '', gameName: '', data: null, error: '', aiLoading: false, aiSummary: null, aiError: '' });

async function openAutoDiagnose(exeName = '', gameName = '') {
  diagModal.value = { open: true, loading: true, busyId: '', exeName: exeName || '', gameName: gameName || 'System-Wide Check', data: null, error: '', aiLoading: false, aiSummary: null, aiError: '' };
  try {
    const qs = `?exe=${encodeURIComponent(exeName || '')}&name=${encodeURIComponent(gameName || '')}&pcgw=1`;
    const r = await api(`/api/overlay/diagnose${qs}`);
    if (r?.ok) diagModal.value.data = r;
    else diagModal.value.error = r?.message || 'Diagnostics failed.';
  } catch (err) {
    diagModal.value.error = String(err?.message || err);
  } finally {
    diagModal.value.loading = false;
  }
}

async function applyAutoFix(fix) {
  diagModal.value.busyId = fix.id;
  try {
    const modal=diagModal.value;
    const params={...(fix.params||{})};
    const review=fix.actionType==='setRtssCap'?await reviewCapTemplate(modal.exeName,params):null;
    if (modal!==diagModal.value || (fix.actionType==='setRtssCap' && !review)) return;
    const r = await api('/api/overlay/fixes/apply', {
      review,
      exeName: diagModal.value.exeName,
      gameName: diagModal.value.gameName,
      fixId: fix.id,
      title: fix.title,
      actionType: fix.actionType,
      params
    });
    notify(r?.message || 'Fix processed.', !r?.ok);
    await Promise.all([loadDashboard(true), loadOverview(true), loadGameStats()]);
    await openAutoDiagnose(diagModal.value.exeName, diagModal.value.gameName);
  } catch (err) {
    notify(`Fix error: ${err?.message || err}`, true);
  } finally {
    diagModal.value.busyId = '';
  }
}

async function revertAutoFix(entry) {
  diagModal.value.busyId = entry.id;
  try {
    if (entry.actionType==='setRtssCap' && !await askConfirm('Restore the prior saved cap template for '+entry.exeName+'? The action will stop if the installation or template changed.','Review FPS limit restore')) return;
    const r = await api('/api/overlay/fixes/revert', { recordId: entry.id });
    notify(r?.message || 'Fix reverted.', !r?.ok);
    await Promise.all([loadDashboard(true), loadOverview(true)]);
    await openAutoDiagnose(diagModal.value.exeName, diagModal.value.gameName);
  } catch (err) {
    notify(`Revert error: ${err?.message || err}`, true);
  } finally {
    diagModal.value.busyId = '';
  }
}

async function verifyAutoFixesNow() {
  if (!diagModal.value.exeName) return;
  diagModal.value.busyId = 'verify';
  try {
    const r = await api('/api/overlay/fixes/verify', { exeName: diagModal.value.exeName });
    notify(r?.message || 'Verification complete.', !r?.ok);
    if (diagModal.value.data && r?.history) diagModal.value.data.history = r.history;
  } catch (err) {
    notify(`Verify failed: ${err?.message || err}`, true);
  } finally {
    diagModal.value.busyId = '';
  }
}

async function runLocalAiFixSummary() {
  diagModal.value.aiLoading = true;
  diagModal.value.aiError = '';
  diagModal.value.aiSummary = null;
  try {
    const r = await api('/api/overlay/diagnose/ai-summary', {
      exeName: diagModal.value.exeName,
      gameName: diagModal.value.gameName
    });
    if (r?.ok) {
      diagModal.value.aiSummary = r;
      notify(`Local AI summary ready (${r.model}, ${r.tokPerSec} tok/s — VRAM freed).`);
    } else {
      diagModal.value.aiError = r?.message || 'Local AI summary failed.';
      notify(diagModal.value.aiError, true);
    }
  } catch (err) {
    diagModal.value.aiError = String(err?.message || err);
    notify(`Local AI error: ${diagModal.value.aiError}`, true);
  } finally {
    diagModal.value.aiLoading = false;
  }
}

function diagCauseBadge(sev) {
  if (sev === 'critical') return 'badge-rose';
  if (sev === 'warn') return 'badge-amber';
  if (sev === 'ok') return 'badge-emerald';
  return 'badge-cyan';
}

function fixSafetyBadge(safety) {
  if (safety === 'Safe') return 'badge-emerald';
  if (safety === 'Undoable') return 'badge-cyan';
  if (safety?.startsWith('Blocked')) return 'badge-rose';
  return 'badge-amber';
}

function fixHistoryBadge(st) {
  if (st === 'improved') return 'badge-emerald';
  if (st === 'regressed') return 'badge-rose';
  if (st === 'pending_verify' || st === 'partial') return 'badge-amber';
  if (st === 'reverted') return 'badge-cyan';
  return 'badge-cyan';
}

function fixHistoryLabel(st) {
  if (st === 'improved') return 'IMPROVED';
  if (st === 'regressed') return 'REGRESSED';
  if (st === 'pending_verify') return 'PENDING VERIFY';
  if (st === 'partial') return 'PARTIAL';
  if (st === 'reverted') return 'REVERTED';
  if (st === 'neutral') return 'NEUTRAL';
  return 'APPLIED';
}

const hwTip = ref({ visible: false, title: '', desc: '', range: '', status: '', statusClass: 'badge-cyan', meta: '', x: 0, y: 0 });

function positionHwTip(evt) {
  const w = 310;
  const h = 148;
  const pad = 14;
  let x = (evt?.clientX ?? 200) + pad;
  let y = (evt?.clientY ?? 200) + pad;
  if (x + w > window.innerWidth - 10) x = Math.max(10, (evt?.clientX ?? 200) - w - pad);
  if (y + h > window.innerHeight - 10) y = Math.max(10, (evt?.clientY ?? 200) - h - pad);
  hwTip.value.x = x;
  hwTip.value.y = y;
}

function showHwTip(evt, info) {
  if (!info) return;
  hwTip.value = {
    visible: true,
    title: info.title || '',
    desc: info.desc || '',
    range: info.range || '',
    status: info.status || '',
    statusClass: info.statusClass || 'badge-cyan',
    meta: info.meta || '',
    x: 0,
    y: 0
  };
  positionHwTip(evt);
}

function moveHwTip(evt) {
  if (hwTip.value.visible) positionHwTip(evt);
}

function hideHwTip() {
  hwTip.value.visible = false;
}

const HW_HIGHLIGHT_GUIDES = {
  'CPU Temp (Tctl/Tdie)': {
    desc: 'Main Ryzen/CPU die temperature used for boost & fan control.',
    range: 'Idle 35–55 °C • Game 60–80 °C • Throttle 85–95 °C',
    eval: v => v >= 95 ? ['Hot', 'badge-rose'] : v >= 82 ? ['Warm', 'badge-amber'] : ['Healthy', 'badge-emerald']
  },
  'CPU VRM Temp': {
    desc: 'Motherboard power-stage temperature feeding the CPU socket.',
    range: 'Good < 70 °C • Warm 70–85 °C • High > 90 °C',
    eval: v => v >= 90 ? ['Hot', 'badge-rose'] : v >= 75 ? ['Warm', 'badge-amber'] : ['Cool', 'badge-emerald']
  },
  'CPU PPT': {
    desc: 'Total CPU socket power draw (cores + SoC + I/O die).',
    range: 'Varies by CPU TDP (65W–253W typical under full load)',
    eval: v => v > 260 ? ['Very High', 'badge-amber'] : ['Normal', 'badge-emerald']
  },
  'CPU TDC': {
    desc: 'Sustained thermally limited CPU current draw.',
    range: 'Varies by CPU socket & motherboard VRM limit',
    eval: v => v > 220 ? ['High', 'badge-amber'] : ['Normal', 'badge-emerald']
  },
  'CPU EDC': {
    desc: 'Short-burst peak electrical current draw on the CPU socket.',
    range: 'Varies by CPU socket & PBO boost limit',
    eval: v => v > 280 ? ['High', 'badge-amber'] : ['Normal', 'badge-emerald']
  },
  'CPU Vcore (SVI3)': {
    desc: 'Live CPU core voltage reported directly by AMD SVI3 telemetry.',
    range: 'Normal ~0.90–1.45 V (higher at light bursts, lower all-core)',
    eval: v => v > 1.50 ? ['High', 'badge-rose'] : v < 0.70 ? ['Very Low', 'badge-amber'] : ['Normal', 'badge-emerald']
  },
  'CPU Fan 1 / Cooler': {
    desc: 'Primary CPU cooler or radiator fan speed.',
    range: 'Active ~600–2200 RPM (0 RPM = fan stopped/unplugged)',
    eval: v => v === 0 ? ['Stopped', 'badge-rose'] : ['Spinning', 'badge-emerald']
  },
  'CPU Fan 2 / Pump': {
    desc: 'Secondary CPU fan or AIO liquid-cooler pump speed.',
    range: 'AIO pump typically 2000–3200 RPM',
    eval: v => v === 0 ? ['Stopped', 'badge-rose'] : v < 1200 ? ['Low RPM', 'badge-amber'] : ['Active', 'badge-emerald']
  },
  '+12V Rail': {
    desc: 'Main PSU 12V rail powering CPU, GPU, fans, and drives.',
    range: 'ATX spec: 11.40–12.60 V (±5%)',
    eval: v => (v < 11.4 || v > 12.6) ? ['Out of Spec', 'badge-rose'] : (v < 11.7 || v > 12.4) ? ['Drift', 'badge-amber'] : ['In Spec', 'badge-emerald']
  },
  '+5V Rail': {
    desc: 'PSU 5V rail for SSDs, USB ports, DDR5 PMIC, and logic.',
    range: 'ATX spec: 4.75–5.25 V (±5%)',
    eval: v => (v < 4.75 || v > 5.25) ? ['Out of Spec', 'badge-rose'] : ['In Spec', 'badge-emerald']
  },
  '+3.3V Rail': {
    desc: 'PSU 3.3V rail for motherboard chipset, PCIe logic & M.2.',
    range: 'ATX spec: 3.14–3.47 V (±5%)',
    eval: v => (v < 3.14 || v > 3.47) ? ['Out of Spec', 'badge-rose'] : ['In Spec', 'badge-emerald']
  },
  'GPU Edge Temp': {
    desc: 'Outer die temperature reported by the graphics card.',
    range: 'Good < 75 °C • Normal load < 85 °C',
    eval: v => v >= 90 ? ['Hot', 'badge-rose'] : v >= 80 ? ['Warm', 'badge-amber'] : ['Cool', 'badge-emerald']
  },
  'GPU Hot Spot': {
    desc: 'Hottest internal silicon sensor on the GPU die.',
    range: 'Good < 90 °C • Warm 90–100 °C • High > 105 °C',
    eval: v => v >= 105 ? ['Hot', 'badge-rose'] : v >= 92 ? ['Warm', 'badge-amber'] : ['Healthy', 'badge-emerald']
  },
  'GPU Mem Junction': {
    desc: 'Peak GDDR6 video memory chip temperature.',
    range: 'Good < 85 °C • Safe < 95 °C • High > 105 °C',
    eval: v => v >= 102 ? ['Hot', 'badge-rose'] : v >= 88 ? ['Warm', 'badge-amber'] : ['Cool', 'badge-emerald']
  },
  'GPU Power (TGP)': {
    desc: 'Total GPU board power draw (ASIC + VRAM + VRMs).',
    range: 'Idle ~25–55 W • Load ~260 W (Quiet) / ~347 W (+20% OC)',
    eval: () => ['Live', 'badge-cyan']
  },
  'GPU Clock': {
    desc: 'Live GPU core frequency (boosts automatically under 3D load).',
    range: 'Idle ~20–200 MHz • Gaming ~2450–2650 MHz',
    eval: () => ['Live', 'badge-cyan']
  },
  'DDR5 DIMM Temp': {
    desc: 'DDR5 memory stick SPD Hub temperature.',
    range: 'Good < 45 °C • Fine < 55 °C • High > 60 °C',
    eval: v => v >= 60 ? ['Hot', 'badge-rose'] : v >= 50 ? ['Warm', 'badge-amber'] : ['Cool', 'badge-emerald']
  },
  'WHEA Errors': {
    desc: 'Windows Hardware Error Architecture faults (CPU/CO/RAM/PCIe).',
    range: 'Must stay at 0 — any > 0 means unstable OC or undervolt',
    eval: v => v > 0 ? ['Unstable!', 'badge-rose'] : ['Clean', 'badge-emerald']
  }
};

function hwHighlightInfo(h) {
  const g = HW_HIGHLIGHT_GUIDES[h.title] || {
    desc: 'Live sensor reading from HWiNFO64 Shared Memory.',
    range: `Min ${h.min} • Max ${h.max} ${h.unit || ''}`,
    eval: () => ['Live', 'badge-cyan']
  };
  const [status, statusClass] = g.eval(Number(h.value || 0));
  const avgTxt = h.avg != null ? ` • Avg ${h.avg}` : '';
  return {
    title: h.title,
    desc: g.desc,
    range: g.range,
    status,
    statusClass,
    meta: `${h.group ? `${h.group} • ` : ''}${h.label || h.title}${avgTxt}`
  };
}

function hwHighlightDotClass(h) {
  const sc = hwHighlightInfo(h).statusClass;
  if (sc === 'badge-rose') return 'hw-dot-rose';
  if (sc === 'badge-amber') return 'hw-dot-amber';
  if (sc === 'badge-cyan') return 'hw-dot-cyan';
  return 'hw-dot-emerald';
}

function hwRowInfo(r) {
  const u = String(r.unit || '').trim();
  const ul = u.toLowerCase();
  const lbl = String(r.label || '').toLowerCase();
  const grp = String(r.group || '').toLowerCase();
  let desc = 'Live reading from HWiNFO64 Shared Memory (SM2).';
  let range = `Min ${r.min} • Max ${r.max}${u ? ` ${u}` : ''}`;
  let status = 'Live';
  let statusClass = 'badge-cyan';

  if (lbl.includes('whea') || lbl.includes('gesamtfehler') || lbl.includes('total errors')) {
    desc = 'Hardware error counter — signals unstable CPU/CO, RAM, or PCIe if > 0.';
    range = 'Target: 0 errors';
    [status, statusClass] = Number(r.value) > 0 ? ['Errors!', 'badge-rose'] : ['Clean', 'badge-emerald'];
  } else if (lbl.includes('drossel') || lbl.includes('throttle') || lbl.includes('prochot') || lbl.includes('htc')) {
    desc = 'Thermal, power, or current throttling flag (0 = no throttling).';
    range = 'Target: 0 (No)';
    [status, statusClass] = Number(r.value) > 0 ? ['Active', 'badge-amber'] : ['Off', 'badge-emerald'];
  } else if (ul.includes('°c')) {
    if (lbl.includes('hot spot') || lbl.includes('hotspot')) { desc = 'Hottest silicon spot temperature.'; range = 'Good < 90 °C • High > 105 °C'; }
    else if (lbl.includes('sperrschicht') || lbl.includes('junction')) { desc = 'Peak memory/VRAM junction temperature.'; range = 'Good < 85 °C • Safe < 95 °C'; }
    else if (lbl.includes('vrm') || lbl.includes('stage') || lbl.includes('mos')) { desc = 'Power-delivery VRM temperature.'; range = 'Good < 70 °C • High > 90 °C'; }
    else if (grp.includes('s.m.a.r.t') || grp.includes('drive')) { desc = 'SSD/HDD drive temperature.'; range = 'Good < 55 °C • Warm > 65 °C'; }
    else if (grp.includes('ddr5') || grp.includes('dimm')) { desc = 'Memory stick SPD Hub temperature.'; range = 'Good < 45 °C • High > 60 °C'; }
    else { desc = 'Component thermal sensor reading.'; range = 'Idle 25–55 °C • Load < 85 °C'; }
    [status, statusClass] = r.value >= 95 ? ['Hot', 'badge-rose'] : r.value >= 80 ? ['Warm', 'badge-amber'] : ['OK', 'badge-emerald'];
  } else if (ul === 'v') {
    if (lbl.includes('+12v') || lbl.includes('vr vin')) { desc = 'Main 12V ATX power rail voltage.'; range = 'ATX spec: 11.40–12.60 V'; }
    else if (lbl.includes('+5v') || lbl.includes('vin spannung')) { desc = '5V rail powering drives, USB & DIMM PMIC.'; range = 'ATX spec: 4.75–5.25 V'; }
    else if (lbl.includes('3,3v') || lbl.includes('3.3v') || lbl.includes('3vcc')) { desc = '3.3V motherboard & PCIe logic rail.'; range = 'ATX spec: 3.14–3.47 V'; }
    else if (lbl.includes('vbat')) { desc = 'CMOS motherboard coin-cell battery voltage.'; range = 'Healthy: 2.9–3.3 V'; }
    else { desc = 'Silicon/controller rail voltage.'; range = 'Check stability under load'; }
  } else if (ul.includes('rpm')) {
    desc = (lbl.includes('pump') || lbl.includes('cpu2')) ? 'Cooler fan or AIO pump rotational speed.' : 'Cooling fan speed (0 RPM on GPU = quiet idle Zero-RPM).';
    range = grp.includes('dgpu') ? '0 RPM idle • ramps up under load' : 'Typically 600–3200 RPM';
  } else if (ul === 'w') {
    desc = 'Live electrical power consumption.';
    range = 'Lower idle = less heat & noise';
  } else if (ul === 'a') {
    desc = 'Live electrical current draw.';
    range = 'Compared against TDC/EDC caps';
  } else if (ul.includes('mhz')) {
    desc = lbl.includes('fclk') ? 'AMD Infinity Fabric clock (2000 MHz target on AM5).'
      : lbl.includes('uclk') ? 'Memory controller clock (match MCLK = 1:1).'
      : lbl.includes('speichertakt') ? 'Actual DDR5 clock (×2 = MT/s speed).'
      : 'Operating frequency (dynamically scales with load).';
    range = 'Higher under load = faster throughput';
  } else if (ul.includes('%')) {
    desc = (lbl.includes('limit') || lbl.includes('grenzwert')) ? 'Percentage of BIOS/driver ceiling currently used.' : 'Utilization or remaining headroom percentage.';
    range = '100% on a limit = capped there';
    [status, statusClass] = r.value >= 95 ? ['Near Cap', 'badge-amber'] : ['OK', 'badge-emerald'];
  }

  return {
    title: r.label,
    desc,
    range,
    status,
    statusClass,
    meta: `${r.group}${r.orig && r.orig !== r.label ? ` • ${r.orig}` : ''} • Avg ${r.avg}${u ? ` ${u}` : ''}`
  };
}

const HW_CAT_TIPS = {
  all: { title: 'All Sensors', desc: 'Show every sensor reading reported by HWiNFO64 SM2.', range: 'CPU, GPU, VRM, RAM, rails, fans & drives' },
  temp: { title: 'Temperatures (°C)', desc: 'Filter thermal sensors across CPU, GPU, VRM, RAM, chipset & SSDs.', range: 'Watch Tctl/Tdie, Hot Spot & Mem Junction' },
  volt: { title: 'Voltages (V)', desc: 'Filter ATX rails (+12V/+5V/+3.3V), Vcore, SoC & DDR5 voltages.', range: 'Check ±5% ATX rail stability' },
  power: { title: 'Power (W)', desc: 'Filter package, core, SoC, GPU TGP & DIMM wattage readings.', range: 'Compare PPT vs 142 W cap' },
  current: { title: 'Current (A)', desc: 'Filter TDC, EDC, GPU core & VRM current readings.', range: 'Compare vs 110 A / 170 A caps' },
  fan: { title: 'Fans & Pump (RPM)', desc: 'Filter radiator/case fans, GPU fans & AIO pump speed.', range: '0 RPM on GPU idle is normal (Zero-RPM)' },
  clock: { title: 'Clocks (MHz)', desc: 'Filter CPU boost, effective clocks, FCLK, UCLK, DDR5 & GPU clocks.', range: 'Modern desktop CPUs boost ~5.0–5.8 GHz' },
  limit: { title: 'Limits & Throttling (%)', desc: 'Filter PPT/TDC/EDC/thermal limit % and throttle flags.', range: '100% = hitting that cap; flags should stay 0' }
};

const hwinfoFiltered = computed(() => {
  const list = hwinfo.value?.readings || [];
  const q = hwinfoQuery.value.trim().toLowerCase();
  const cat = hwinfoCat.value;
  return list.filter(r => {
    const u = String(r.unit || '').toLowerCase();
    const l = String(r.label || '').toLowerCase();
    if (cat === 'temp' && !u.includes('°c')) return false;
    else if (cat === 'volt' && u !== 'v') return false;
    else if (cat === 'power' && u !== 'w') return false;
    else if (cat === 'current' && u !== 'a') return false;
    else if (cat === 'fan' && !u.includes('rpm')) return false;
    else if (cat === 'clock' && !u.includes('mhz')) return false;
    else if (cat === 'limit' && !u.includes('%') && !l.includes('limit') && !l.includes('grenzwert') && !l.includes('drossel') && !l.includes('throttle')) return false;
    if (!q) return true;
    return `${r.group || ''} ${r.label || ''} ${r.unit || ''}`.toLowerCase().includes(q);
  });
});

const cfxData = ref(null);
const cfxLoading = ref(false);
const cfxBaseFile = ref('');
const cfxCompFile = ref('');

async function loadHwInfoSensors() {
  try {
    const r = await api('/api/perf/hwinfo-sensors');
    if (r?.ok !== false) hwinfo.value = r;
  } catch {}
}

function toggleHwInfoAuto() {
  hwinfoAuto.value = !hwinfoAuto.value;
  hwinfoTimer?.stop();
  hwinfoTimer = null;
  if (hwinfoAuto.value) {
    loadHwInfoSensors();
    hwinfoTimer = startVisibilityAwarePoll(loadHwInfoSensors, 2500);
  }
}

async function loadCapFrameX() {
  cfxLoading.value = true;
  try {
    const r = await api('/api/perf/capframex-captures');
    if (r?.ok) {
      cfxData.value = r;
      const list = r.captures || [];
      if (list.length >= 2 && (!cfxBaseFile.value || !cfxCompFile.value)) {
        cfxCompFile.value = list[0].fileName;
        cfxBaseFile.value = list[1].fileName;
      } else if (list.length === 1 && !cfxBaseFile.value) {
        cfxBaseFile.value = list[0].fileName;
      }
    }
  } finally {
    cfxLoading.value = false;
  }
}

const cfxCompare = computed(() => {
  const list = cfxData.value?.captures || [];
  const base = list.find(x => x.fileName === cfxBaseFile.value);
  const comp = list.find(x => x.fileName === cfxCompFile.value);
  if (!base || !comp || base.fileName === comp.fileName) return null;
  const pct = (a, b) => (a > 0 ? Math.round(((b - a) / a) * 1000) / 10 : 0);
  const avgPct = pct(base.avgFps, comp.avgFps);
  const p1Pct = pct(base.low1Fps, comp.low1Fps);
  const p01Pct = pct(base.low01Fps, comp.low01Fps);
  return {
    base,
    comp,
    avgDelta: +(comp.avgFps - base.avgFps).toFixed(1),
    avgPct,
    p1Pct,
    p01Pct,
    verdict: avgPct >= 3 || p1Pct >= 5 ? 'IMPROVED' : (avgPct <= -3 || p1Pct <= -5 ? 'REGRESSED' : 'NEUTRAL')
  };
});

async function openCatalogSearch(driver) {
  const q = driver.hwQuery || driver.name || '';
  catalogModal.value = { open: true, loading: true, deviceName: driver.name || q, query: q, items: [], message: '' };
  await runCatalogSearch(q);
}

async function runCatalogSearch(q) {
  const cleanQ = String(q || '').trim();
  if (cleanQ.length < 3) {
    catalogModal.value.loading = false;
    catalogModal.value.message = 'Enter at least 3 characters.';
    return;
  }
  catalogModal.value.loading = true;
  catalogModal.value.items = [];
  catalogModal.value.message = '';
  try {
    const r = await api(`/api/perf/catalog-search?q=${encodeURIComponent(cleanQ)}`);
    catalogModal.value.items = r?.items || [];
    catalogModal.value.message = r?.message || '';
  } catch (err) {
    catalogModal.value.message = `Catalog search failed: ${err?.message || err}`;
  } finally {
    catalogModal.value.loading = false;
  }
}

async function installCatalogDriver(item) {
  busyAction.value = `cat-${item.updateId}`;
  try {
    const r = await api('/api/perf/catalog-install', { updateId: item.updateId, title: item.title });
    notify(r?.message || 'Catalog install started.', !r?.ok);
    if (r?.ok) {
      catalogModal.value.open = false;
      await pollWuStatus();
      startWuPolling();
    } else {
      await pollWuStatus();
    }
  } catch (err) {
    notify(`Catalog install error: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

async function openOptionalUpdates() {
  const r = await api('/api/perf/open-optional-updates', {});
  notify(r?.message || 'Opened Windows Optional Updates.', !r?.ok);
}

// Batch Microsoft Update Catalog scan across all Core Hardware drivers
const catalogScanLoading = ref(false);
const catalogScanResult = ref(null);
const catalogScanShowAll = ref(false);
const quickPatchBusyKey = ref('');
const autoPatchAllBusy = ref(false);
const verifiedDriverMap = ref({}); // key -> { latest: true, ver: '' } | { updateVer: '', updateId: '', title: '' }

function driverRowKey(d) {
  return `${d.hwQuery || d.name}|${d.version || ''}`;
}

function catalogRowMatchForDriver(d) {
  const key = driverRowKey(d);
  if (verifiedDriverMap.value[key]) return verifiedDriverMap.value[key];
  const list = catalogScanResult.value?.results || [];
  if (!list.length) return null;
  const hit = list.find(r => (d.hwQuery && r.hwQuery === d.hwQuery) || r.deviceName === d.name);
  if (!hit) return null;
  if (hit.newerAvailable) {
    return { updateVer: hit.latestVersion, updateId: hit.latestUpdateId, title: hit.latestTitle, date: hit.latestDate };
  }
  return { latest: true, ver: hit.latestVersion || d.version };
}

async function quickPatchSingleDriver(d) {
  const rKey = driverRowKey(d);
  quickPatchBusyKey.value = rKey;
  try {
    const match = catalogRowMatchForDriver(d);
    if (match?.updateId) {
      await installCatalogDriver({ updateId: match.updateId, title: match.title || `${d.name} (${match.updateVer})` });
      return;
    }
    const r = await api('/api/perf/driver-quick-patch', {
      name: d.name,
      category: d.category,
      hwQuery: d.hwQuery || '',
      version: d.version || '',
      date: d.date || '',
      wingetId: d.wingetId || '',
      driverKind: d.driverKind || 'hardware'
    });
    notify(r?.message || `Checked ${d.name}.`, !r?.ok);
    if (r?.alreadyLatest) {
      verifiedDriverMap.value = { ...verifiedDriverMap.value, [rKey]: { latest: true, ver: r.catalogVersion || d.version } };
    } else if (r?.mode === 'installing-cab' && r?.ok) {
      await pollWuStatus();
      startWuPolling();
    } else if (r?.mode === 'winget' && r?.ok) {
      await pollJobStatus();
      startJobPolling();
    }
  } catch (err) {
    notify(`Quick Patch error: ${err?.message || err}`, true);
  } finally {
    quickPatchBusyKey.value = '';
  }
}

async function scanAllDriversFromInventory() {
  catalogScanLoading.value = true;
  try {
    const [catRes, wgRes] = await Promise.all([
      api('/api/perf/catalog-scan-core'),
      api('/api/perf/winget-upgrades')
    ]);
    if (catRes?.ok) catalogScanResult.value = catRes;
    if (wgRes?.ok) wingetResult.value = wgRes;
    const catUpd = catRes?.updatesCount || 0;
    const wgUpd = wgRes?.count || 0;
    notify(`Driver & Package Scan complete: ${catUpd} newer WHQL driver(s) + ${wgUpd} WinGet package upgrade(s) found.`);
  } catch (err) {
    notify(`Scan failed: ${err?.message || err}`, true);
  } finally {
    catalogScanLoading.value = false;
  }
}

async function autoPatchAllDrivers() {
  autoPatchAllBusy.value = true;
  try {
    notify('Scanning Windows Update, Microsoft WHQL Catalog & WinGet and auto-patching all strictly newer drivers...');
    const r = await api('/api/perf/driver-auto-patch-all', {});
    if (r?.catalogScan?.ok) catalogScanResult.value = r.catalogScan;
    notify(r?.message || 'Auto-Patch All finished.', !r?.ok);
    if (r?.ok && (r.patchedCabAndWuCount || 0) > 0) {
      await pollWuStatus();
      startWuPolling();
    }
    if (r?.ok && (r.wingetUpgradesStarted || 0) > 0) {
      await pollJobStatus();
      startJobPolling();
    }
  } catch (err) {
    notify(`Auto-Patch All failed: ${err?.message || err}`, true);
  } finally {
    autoPatchAllBusy.value = false;
  }
}

async function scanCoreDriversInCatalog() {
  catalogScanLoading.value = true;
  catalogScanResult.value = null;
  try {
    const r = await api('/api/perf/catalog-scan-core');
    catalogScanResult.value = r;
    notify(r?.message || 'Core driver Catalog scan finished.', !r?.ok);
  } catch (err) {
    catalogScanResult.value = { ok: false, results: [], message: String(err?.message || err) };
    notify('Catalog batch scan failed.', true);
  } finally {
    catalogScanLoading.value = false;
  }
}

const displayedCatalogScanRows = computed(() => {
  const list = catalogScanResult.value?.results || [];
  return catalogScanShowAll.value ? list : list.filter(r => r.newerAvailable);
});

async function toggleStartupItem(item, enable) {
  busyAction.value = `startup-${item.scope}-${item.name}`;
  try {
    const r = await api('/api/perf/startup-toggle', { scope: item.scope, name: item.name, enable });
    notify(r?.message || 'Startup item updated.', !r?.ok);
    await loadOverview(true);
  } catch (err) {
    notify(`Startup toggle error: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

let overviewGeneration=0;
async function loadOverview(force = false) {
  const generation=++overviewGeneration;
  if (force) refreshing.value = true;
  else loading.value = true;
  try {
    const r = await api(`/api/perf/overview${force ? '?refresh=1' : ''}`);
    if(generation!==overviewGeneration)return;
    if (r?.ok) {
      data.value = r;
      store.perfBadgeCount = (r.drivers?.problemCount || 0) + (r.drivers?.outdatedCount || 0);
    } else {
      notify(r?.message || 'Failed to scan drivers and performance state.', true);
    }
  } catch (err) {
    if(generation===overviewGeneration)notify(`Perf & Drivers scan error: ${err?.message || err}`, true);
  } finally {
    if(generation===overviewGeneration){
      loading.value = false;
      refreshing.value = false;
    }
  }
}

async function runOpt(action, payload = {}, label = '') {
  if (action === 'applyOptimalPreset' && !await askConfirm({title:'Review PC settings',message:presetScope})) return;
  if (action === 'undoOptimizer' && !await askConfirm({title:'Review restore',message:'Restore the saved power plan selection and Game Bar/capture values. Other changes, including monitor refresh, pointer and advanced power settings, will stay in place.'})) return;
  busyAction.value = action;
  adminCmdNotice.value = '';
  try {
    const r = await api('/api/perf/optimize', { action, ...payload });
    if (r?.needsAdmin && r?.command) {
      adminCmdNotice.value = r.command;
    }
    notify(r?.message || (label ? `${label} updated.` : 'Done.'), !r?.ok);
    await loadOverview(true);
  } catch (err) {
    notify(`Action failed: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

async function setGpuProfile(mode) {
  if(busyAction.value)return;
  if(mode!=='Stock'){
    busyAction.value = 'gpu-'+mode;
    try {
      const current=await api('/api/experience',{kind:'game',action:'tuning-health'});
      if(!current?.ok || current.blocked){
        notify(current?.blocked || current?.message || 'PC readings unavailable.',true);
        return;
      }
      tuningHealth.value=current;
    } catch (err) {
      notify(err?.message || 'PC readings unavailable.',true);
      return;
    } finally {busyAction.value='';}
  }
  if(!await askConfirm({title:'GPU preference · '+mode,message:'Current driver limits · '+(tuningHealth.value?.tuning?.profile||'unverified')+'\nReview the saved preset and save any custom settings in your GPU utility before applying. This can change clocks, cooling and power. Continue?'}))return;
  busyAction.value = `gpu-${mode}`;
  try {
    const r = await api('/api/gpu/profile', { mode });
    notify(r?.message || (r?.ok?'GPU preference recorded. Check this PC to verify driver limits.':'GPU change failed.'), !r?.ok);
    await Promise.all([loadDashboard(true), loadOverview(true), loadOverlayStatus()]);
  } finally {
    busyAction.value = '';
  }
}

async function approveCurrentGpuDriver() {
  const g = store.dash?.gpu?.driverGuard;
  const ok = await askConfirm(
    `Stamp your saved GPU tuning profile(s) from driver ${g?.savedDriverVersion || 'old'} to live AMD driver ${g?.liveDriverVersion || 'current'}? Only approve this after verifying stability on the current driver.`,
    'Approve Current Driver'
  );
  if (!ok) return;
  busyAction.value = 'gpu-approve-driver';
  try {
    const r = await api('/api/gpu/driver-guard/approve', {});
    notify(r?.message || 'Approved current AMD driver.', !r?.ok);
    await Promise.all([loadDashboard(true), loadOverview(true), loadOverlayStatus()]);
  } finally {
    busyAction.value = '';
  }
}

async function launchTool(tool) {
  const r = await api('/api/perf/launch-tool', { id: tool.id });
  notify(r?.message || `Launched ${tool.name}.`, !r?.ok);
}

const sysDiagBusy = ref('');
const sysDiagResult = ref(null);

async function runSysDiag(id, extra = {}) {
  sysDiagBusy.value = id;
  notify(`Running ${id}...`);
  try {
    const r = await api('/api/system/diagnostic', { id, ...extra });
    sysDiagResult.value = {
      id,
      ok: !!r?.ok,
      text: r?.message || `${id} completed.`,
      at: new Date().toLocaleTimeString()
    };
    notify(r?.message ? String(r.message).split('\n')[0] : `${id} completed.`, !r?.ok);
  } finally {
    sysDiagBusy.value = '';
  }
}

async function runQuickPerfProbe(id, label, endpoint) {
  sysDiagBusy.value = id;
  try {
    const r = await api(endpoint);
    const summary = r?.message || r?.summary || r?.verdict || (r?.items ? `${r.items.length} fix record(s) loaded.` : (r?.history ? `${r.history.length} fix record(s) loaded.` : `${label} ready.`));
    const detail = JSON.stringify(r, null, 2);
    sysDiagResult.value = {
      id: label,
      ok: r?.ok !== false,
      text: `${summary}\n${detail}`,
      at: new Date().toLocaleTimeString()
    };
    notify(String(summary).split('\n')[0], r?.ok === false);
  } catch (err) {
    notify(`${label} error: ${err?.message || err}`, true);
  } finally {
    sysDiagBusy.value = '';
  }
}

// --- Windows Update WHQL Driver Scanner & Elevated Installer ---
async function checkDriverUpdates(force = true) {
  wuChecking.value = true;
  try {
    const r = await api(`/api/perf/driver-updates${force ? '?refresh=1' : ''}`);
    wuUpdates.value = r;
    notify(r?.message || 'Driver update check complete.', !r?.ok);
  } catch (err) {
    wuUpdates.value = { ok: false, count: 0, items: [], message: String(err?.message || err) };
    notify('Driver update check failed.', true);
  } finally {
    wuChecking.value = false;
  }
}

async function pollWuStatus() {
  try {
    const r = await api('/api/perf/driver-install-status');
    if (r?.ok !== false && r?.state) {
      const wasRunning = wuStatus.value?.running;
      wuStatus.value = r;
      if (wasRunning && !r.running) {
        if (wuTimer) { wuTimer.stop(); wuTimer = null; }
        notify(r.message || 'Driver install finished.', r.state === 'error');
        await loadOverview(true);
      }
    }
  } catch {}
}

function startWuPolling() {
  wuTimer?.stop();
  wuTimer = startVisibilityAwarePoll(pollWuStatus, 2000);
}

async function installDriverUpdates(updateId = null, installAll = false) {
  busyAction.value = installAll ? 'wu-all' : `wu-${updateId}`;
  try {
    const r = await api('/api/perf/install-driver-updates', { updateId, installAll });
    notify(r?.message || 'Driver install started.', !r?.ok);
    await pollWuStatus();
    if (r?.ok) startWuPolling();
  } catch (err) {
    notify(`Driver install error: ${err?.message || err}`, true);
  } finally {
    busyAction.value = '';
  }
}

// --- Shared WinGet Job Tracker (OC Tools, Vendor Updaters, WinGet Upgrades) ---
async function pollJobStatus() {
  try {
    const r = await api('/api/perf/job-status');
    if (r?.ok) {
      const wasRunning = jobStatus.value?.running;
      jobStatus.value = r;
      if (r.running) jobDismissed.value = false;
      if (wasRunning && !r.running) {
        if (jobTimer) { jobTimer.stop(); jobTimer = null; }
        notify(r.summary || 'Job completed.', r.failed > 0 && r.succeeded === 0);
        await loadOverview(true);
        if (r.kind?.startsWith('winget-upgrade')) {
          checkWinget();
        }
      }
    }
  } catch {}
}

function startJobPolling() {
  jobDismissed.value = false;
  jobTimer?.stop();
  jobTimer = startVisibilityAwarePoll(pollJobStatus, 1400);
}

async function installOcTool(tool) {
  const r = await api('/api/perf/install-oc-tool', { id: tool.id, installAll: false });
  notify(r?.message || `Installing ${tool.name}…`, !r?.ok);
  if (r?.ok) {
    await pollJobStatus();
    startJobPolling();
  }
}

async function installAllMissingOcTools() {
  const r = await api('/api/perf/install-oc-tool', { installAll: true });
  notify(r?.message || 'Installing missing OC tools…', !r?.ok);
  if (r?.ok) {
    await pollJobStatus();
    startJobPolling();
  }
}

async function checkWinget() {
  wingetLoading.value = true;
  wingetResult.value = null;
  try {
    const r = await api('/api/perf/winget-upgrades');
    wingetResult.value = r;
    if (!r?.ok) notify(r?.message || 'WinGet check failed.', true);
    else notify(`WinGet scan complete: ${r.count} package upgrade(s) found.`);
  } catch (err) {
    wingetResult.value = { ok: false, count: 0, packages: [], message: String(err?.message || err) };
  } finally {
    wingetLoading.value = false;
  }
}

async function upgradeWingetPkg(id = null, upgradeAll = false) {
  const r = await api('/api/perf/upgrade-winget', { id, upgradeAll });
  notify(r?.message || 'WinGet upgrade started…', !r?.ok);
  if (r?.ok) {
    await pollJobStatus();
    startJobPolling();
  }
}

async function copyText(text, label = 'Copied to clipboard.') {
  try {
    await navigator.clipboard.writeText(text);
    notify(label);
  } catch {
    notify('Could not copy to clipboard.', true);
  }
}

function openExternal(url) {
  if (!url) return;
  window.open(url, '_blank', 'noopener');
}

const missingWingetOcCount = computed(() =>
  (data.value?.ocTools || []).filter(t => !t.installed && t.wingetId && !['occt','cpuz'].includes(t.id)).length
);

const availableCategories = computed(() => {
  const src = scopedDrivers.value;
  const set = new Set(src.map(d => String(d.category || 'OTHER').toUpperCase()));
  const ordered = (data.value?.drivers?.categories || []).filter(c => set.has(c));
  return ['All', ...ordered];
});

const scopedDrivers = computed(() => {
  const items = data.value?.drivers?.items || [];
  if (driverScope.value === 'core') return items.filter(d => d.isCore);
  if (driverScope.value === 'thirdparty') return items.filter(d => d.isThirdParty);
  return items;
});

const filteredDrivers = computed(() => {
  if (driverScope.value === 'problems') return [];
  const q = driverSearch.value.trim().toLowerCase();
  return scopedDrivers.value.filter(d => {
    if (driverFilter.value !== 'All' && String(d.category || '').toLowerCase() !== driverFilter.value.toLowerCase()) return false;
    if (!q) return true;
    return `${d.name} ${d.manufacturer} ${d.category} ${d.version} ${d.deviceId || ''}`.toLowerCase().includes(q);
  });
});

const filteredProblems = computed(() => {
  const items = data.value?.drivers?.problemDevices || [];
  const q = driverSearch.value.trim().toLowerCase();
  if (!q) return items;
  return items.filter(d => `${d.name} ${d.category} ${d.manufacturer} ${d.deviceId} ${d.errorLabel} ${d.errorCode}`.toLowerCase().includes(q));
});

const activePlanKey = computed(() => {
  const g = (data.value?.os?.powerPlanGuid || '').toLowerCase();
  const n = (data.value?.os?.powerPlanName || '').toLowerCase();
  if (g === 'e9a42b02-d5df-448d-aa00-03f14749eb61' || n.includes('ultimat')) return 'ultimate';
  if (g === '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c' || n.includes('high') || n.includes('höchst') || n.includes('hoechst')) return 'high';
  return 'balanced';
});

const ramSpeedSummary = computed(() => {
  const ram = data.value?.ram || {};
  const lang = ramLanguage.value;
  const text = lang === 'de'
    ? { unknown: 'Unbekannt', missing: 'Kein Vergleich verfügbar', target: 'Lokales Ziel', prior: 'Bisheriges Maximum', below: 'Darunter', meets: 'Erreicht' }
    : lang === 'tr'
      ? { unknown: 'Bilinmiyor', missing: 'Karşılaştırma yok', target: 'Yerel hedef', prior: 'Önceki en yüksek değer', below: 'Altında', meets: 'Ulaşıldı' }
      : { unknown: 'Unknown', missing: 'No comparison available', target: 'Local target', prior: 'Prior maximum', below: 'Below', meets: 'Met' };
  const valid = value => Number.isInteger(value) && value > 0 && value < 65535;
  const cfg = valid(ram.currentMt) ? `${ram.currentMt} MT/s` : '—';
  const sub = valid(ram.referenceMt)
    ? `${valid(ram.targetMt) ? text.target : text.prior} ${ram.referenceMt} MT/s`
    : text.missing;
  if (!valid(ram.currentMt) || !valid(ram.referenceMt) || typeof ram.belowReference !== 'boolean')
    return { cfg, sub, badge: text.unknown, tone: 'badge-cyan', color: 'var(--sky)' };
  return ram.belowReference
    ? { cfg, sub, badge: text.below, tone: 'badge-amber', color: 'var(--amber)' }
    : { cfg, sub, badge: text.meets, tone: 'badge-emerald', color: 'var(--emerald)' };
});

function setDriverScope(scope) {
  driverScope.value = scope;
  driverFilter.value = 'All';
}

function statusBadgeClass(status) {
  if (status === 'outdated' || status === 'warn' || status === 'error') return 'badge-rose';
  if (status === 'aging' || status === 'check' || status === 'cancelled') return 'badge-amber';
  if (status === 'ok' || status === 'current' || status === 'suite-current' || status === 'done') return 'badge-emerald';
  if (status === 'app-managed') return 'badge-teal';
  if (status === 'inbox') return 'badge-cyan';
  return 'badge-cyan';
}

function statusLabel(status) {
  if (status === 'outdated') return 'Outdated';
  if (status === 'aging') return 'Aging';
  if (status === 'current') return 'Current';
  if (status === 'suite-current') return 'Suite Current';
  if (status === 'app-managed') return 'App-Managed';
  if (status === 'inbox') return 'Windows Inbox';
  if (status === 'check') return 'Check BIOS';
  if (status === 'warn') return 'Review';
  if (status === 'ok') return 'Healthy';
  return 'Info';
}

// v10.17 Live Gaming Stutter & Bloat Radar (VRAM, RAM/Compression, RGB Pollers, Stacked VPNs, Duplicate Audio AI, Startup & Services)
const radarData = ref(null);
const radarLoading = ref(false);
const radarBusy = ref(false);
const radarSubTab = ref('findings'); // findings | vram | ram | backups
const radarShowIgnored = ref(false);
const radarSelectedIds = ref([]);

const radarVisibleFindings = computed(() => {
  const list = radarData.value?.findings || [];
  return radarShowIgnored.value ? list : list.filter(f => !f.ignored);
});

const radarScoreClass = computed(() => {
  const s = radarData.value?.stutterScore ?? 100;
  if (s >= 85) return 'badge-emerald';
  if (s >= 65) return 'badge-cyan';
  if (s >= 45) return 'badge-amber';
  return 'badge-rose';
});

async function loadBloatRadar() {
  radarLoading.value = true;
  try {
    const r = await api('/api/perf/bloat-radar');
    if (r?.ok) {
      radarData.value = r;
      radarSelectedIds.value = (r.findings || [])
        .filter(f => !f.ignored && f.canAutoApply && !f.needsAdmin && f.actionKind !== 'closeProcess')
        .map(f => f.id);
    }
  } catch {} finally {
    radarLoading.value = false;
  }
}

function toggleRadarSelect(id) {
  const i = radarSelectedIds.value.indexOf(id);
  if (i >= 0) radarSelectedIds.value.splice(i, 1);
  else radarSelectedIds.value.push(id);
}

function selectRadarFindings(kind) {
  const list = radarVisibleFindings.value.filter(f => f.canAutoApply);
  if (kind === 'safe_user') {
    radarSelectedIds.value = list.filter(f => !f.needsAdmin && f.actionKind !== 'closeProcess').map(f => f.id);
  } else if (kind === 'all') {
    radarSelectedIds.value = list.filter(f => f.actionKind !== 'closeProcess').map(f => f.id);
  } else {
    radarSelectedIds.value = [];
  }
}

async function applyRadarSingle(f) {
  if (radarBusy.value) return;
  if (f.actionKind === 'closeProcess' && !(await askConfirm(`Send a polite close request to ${f.actionTarget}? (Make sure unsaved work is saved.)`, `Close ${f.actionTarget}`))) return;
  if (f.needsAdmin && !(await askConfirm(`Set service '${f.actionTarget}' to Manual and stop it via Windows UAC? You can restore it in 1 click anytime.`, `Stop Service ${f.actionTarget}`))) return;
  radarBusy.value = true;
  try {
    const r = await api('/api/perf/bloat-radar/apply', { actionIds: [f.id] });
    notify(r?.message || 'Radar fix applied.', !r?.ok);
    await Promise.all([loadBloatRadar(), loadOverview(true)]);
  } finally {
    radarBusy.value = false;
  }
}

async function applyRadarBulk(mode = 'selected') {
  if (radarBusy.value) return;
  const body = mode === 'safe_user' ? { mode: 'apply_safe_user' } : { actionIds: radarSelectedIds.value };
  if (mode === 'selected') {
    if (!radarSelectedIds.value.length) return;
    const hasAdmin = (radarData.value?.findings || []).some(f => radarSelectedIds.value.includes(f.id) && f.needsAdmin);
    const msg = hasAdmin
      ? `Apply ${radarSelectedIds.value.length} selected Stutter Radar fix(es)? Selected Windows services will switch to Manual via a single UAC prompt (100% reversible).`
      : `Apply ${radarSelectedIds.value.length} selected zero-UAC Stutter Radar fix(es) (100% reversible)?`;
    if (!(await askConfirm({ title: 'Apply Stutter Radar Fixes', message: msg, confirmText: 'Apply Selected Fixes', danger: false }))) return;
  }
  radarBusy.value = true;
  try {
    const r = await api('/api/perf/bloat-radar/apply', body);
    notify(r?.message || 'Stutter Radar fixes applied.', !r?.ok);
    await Promise.all([loadBloatRadar(), loadOverview(true)]);
  } finally {
    radarBusy.value = false;
  }
}

async function radarProcessAction(mode, proc) {
  if (radarBusy.value) return;
  if (mode === 'close_process' && !(await askConfirm(`Send polite close to ${proc.name}? (Unsaved tabs/docs may prompt to save.)`, `Close ${proc.name}`))) return;
  radarBusy.value = true;
  try {
    const r = await api('/api/perf/bloat-radar/apply', { mode, processName: proc.name, exePath: proc.exePath || '' });
    notify(r?.message || 'Process action sent.', !r?.ok);
    setTimeout(() => { loadBloatRadar(); loadOverview(false); }, 700);
  } finally {
    radarBusy.value = false;
  }
}

async function undoRadar(entryId = null) {
  if (radarBusy.value) return;
  radarBusy.value = true;
  try {
    const r = await api('/api/perf/bloat-radar/undo', entryId ? { entryId } : {});
    notify(r?.message || 'Restored Stutter Radar backup.', !r?.ok);
    await Promise.all([loadBloatRadar(), loadOverview(true)]);
  } finally {
    radarBusy.value = false;
  }
}

async function toggleRadarIgnore(id, ignored) {
  try {
    const r = await api('/api/perf/bloat-radar/ignore', { id, ignored });
    notify(r?.message || 'Updated Radar ignore list.', !r?.ok);
    await loadBloatRadar();
  } catch {}
}

onMounted(async () => {
  await loadOverview(false);
  await Promise.all([pollWuStatus(), pollJobStatus(), loadHwInfoSensors(), loadCapFrameX(), loadOverlayStatus(), loadGameStats(), loadBloatRadar()]);
  if (wuStatus.value?.running) startWuPolling();
  if (jobStatus.value?.running) startJobPolling();
  ovTimer = startVisibilityAwarePoll(loadOverlayStatus, 2500);
  window.addEventListener('ucc-overlay-changed', onExternalOverlaySync);
  window.addEventListener('ucc-refresh-perf', onLiveRefreshPerf);
});

function onExternalOverlaySync(e) {
  if (e?.detail?.ok) { ++overlayGeneration; ovStatus.value = e.detail; }
}

function onLiveRefreshPerf() {
  loadOverview(false);
  loadBloatRadar();
}

onUnmounted(() => {
  wuTimer?.stop();
  jobTimer?.stop();
  hwinfoTimer?.stop();
  ovTimer?.stop();
  wuTimer = null;
  jobTimer = null;
  hwinfoTimer = null;
  ovTimer = null;
  window.removeEventListener('ucc-overlay-changed', onExternalOverlaySync);
  window.removeEventListener('ucc-refresh-perf', onLiveRefreshPerf);
});
</script>

<template>
  <div class="perf-panel">
    <FirmwareEvidence v-if="props.viewMode!=='performance'" />
    <!-- Loading State -->
    <div v-if="loading && !data" class="card accent-copper" style="padding:26px;text-align:center;">
      <div class="card-title" style="justify-content:center;">Scanning ALL Drivers, Problem Devices, RAM, WHEA Events &amp; Shader Caches…</div>
      <div class="card-sub" style="margin-bottom:0;">Running read-only Windows CIM, Event Log, Registry &amp; tool detection probes.</div>
    </div>

    <template v-else-if="data">
      <!-- Top Bar Status & Rescan -->
      <div class="card accent-copper" style="margin-bottom:13px;padding:12px 15px;">
        <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap;">
          <div>
            <div style="font-size:14px;font-weight:700;color:var(--text-main);">
              Performance, ALL Drivers &amp; Safe OC Center
              <span class="badge" :class="data.isElevated ? 'badge-emerald' : 'badge-amber'" style="margin-left:8px;">
                {{ data.isElevated ? 'Elevated Admin' : 'Standard User (UAC prompt for installs)' }}
              </span>
            </div>
            <div style="font-size:11.8px;color:var(--text-muted);margin-top:2px;">
              CPU: {{ data.cpu?.name || 'Detected CPU' }} ({{ data.cpu?.cores }}C/{{ data.cpu?.threads }}T) •
              GPU: {{ data.gpu?.name || 'Primary GPU' }} •
              Last Scan: {{ data.scannedAt }}
              <span v-if="data.gpu?.pcie?.currentGen > 0" class="badge" :class="data.gpu.pcie.healthy ? 'badge-emerald' : 'badge-amber'" style="margin-left:6px;">
                {{ data.gpu.pcie.label }}
              </span>
            </div>
          </div>
          <div class="btn-row">
            <button v-if="data.hasBackup" class="btn btn-sm btn-amber" :disabled="!!busyAction" @click="runOpt('undoOptimizer', {}, 'Undo')">
              <BreezeIcon name="undo" :size="13" /> Undo Last Change
            </button>
            <button class="btn btn-sm btn-lime" @click="navigateToFeature({ tab: 'tab-customize', subTab: 'automations' })">
              <BreezeIcon name="edit" :size="13" /> Custom Optimizations Studio
            </button>
            <button class="btn btn-sm btn-copper" :disabled="refreshing" @click="loadOverview(true)">
              <BreezeIcon name="refresh" :size="13" /> {{ refreshing ? 'Scanning…' : 'Rescan Hardware' }}
            </button>
          </div>
        </div>

        <!-- Unified 1-Glance Rig Optimization Readiness Bar (Instant Clarity for Owner & New Friends) -->
        <div v-if="optUserAudit && props.viewMode !== 'drivers'" style="margin-top:10px;padding-top:10px;border-top:1px solid var(--border-subtle);display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;">
          <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;font-size:11.3px;">
            <strong style="color:var(--text-main);margin-right:2px;">Rig Readiness:</strong>
            <button
              class="btn btn-sm"
              :class="optUserAudit.allActive ? 'btn-emerald' : 'btn-amber'"
              style="padding:2px 8px;font-size:11px;"
              :disabled="!!busyAction"
              :title="optUserAudit.allActive ? 'All 6 User-Mode gaming optimizations verified active — click to inspect checklist' : 'Click to apply missing User-Mode optimizations'"
              @click="optUserAudit.allActive ? (showOptAuditDrawer = !showOptAuditDrawer) : runOpt('applyOptimalPreset', {}, 'Whole-PC User-Mode Preset')"
            >
              <BreezeIcon :name="optUserAudit.allActive ? 'check' : 'zap'" :size="11" />
              User-Mode {{ optUserAudit.activeCount }}/{{ optUserAudit.totalCount }}
            </button>
            <button
              v-if="optAdminAudit"
              class="btn btn-sm"
              :class="optAdminAudit.allActive ? 'btn-emerald' : 'btn-copper'"
              style="padding:2px 8px;font-size:11px;"
              :disabled="!!busyAction"
              :title="optAdminAudit.allActive ? 'All 8 Kernel, MMCSS, NIC, USB D0 & NVMe unlocks verified active — click to inspect checklist' : 'Click to apply missing UAC Kernel/NIC/NVMe unlocks'"
              @click="optAdminAudit.allActive ? (showOptAuditDrawer = !showOptAuditDrawer) : runOpt('applyWholePcHardwareAdmin', {}, 'Kernel, NIC & NVMe Unlock')"
            >
              <BreezeIcon :name="optAdminAudit.allActive ? 'check' : 'zap'" :size="11" />
              Kernel/NIC/NVMe {{ optAdminAudit.activeCount }}/{{ optAdminAudit.totalCount }}
            </button>
            <span
              v-if="optVrrAudit"
              class="badge"
              :class="optVrrAudit.active ? 'badge-emerald' : 'badge-amber'"
              :title="optVrrAudit.summary"
            >
              {{ optVrrAudit.active ? `✓ VRR Pacing (${optVrrAudit.recommendedCap} FPS)` : 'VRR Uncapped' }}
            </span>
            <span
              v-if="radarData"
              class="badge"
              :class="rgbHasActiveConflict ? 'badge-amber' : 'badge-emerald'"
            >
              {{ rgbHasActiveConflict ? `RGB Conflict (${radarData.rgbConflict.conflictCount})` : '✓ RGB / HID Bus Clean' }}
            </span>
          </div>
          <div class="btn-row" style="gap:6px;">
            <span v-if="allReadinessPillarsGreen" class="badge badge-emerald" style="padding:3px 9px;">
              ✓ 100% Optimal for Your Hardware
            </span>
            <button
              v-else
              class="btn btn-sm btn-emerald"
              :disabled="!!busyAction || radarBusy"
              @click="optimizeAllPendingPillars"
            >
              <BreezeIcon name="zap" :size="12" /> Optimize All Pending
            </button>
            <button class="btn btn-sm btn-cyan" style="padding:2px 8px;font-size:11px;" @click="showOptAuditDrawer = !showOptAuditDrawer">
              {{ showOptAuditDrawer ? 'Hide 14/14 Live Audit' : 'Inspect 14/14 Live Audit' }}
            </button>
          </div>
        </div>
      </div>

      <!-- Cross-Vendor Hardware Readiness Alerts (60Hz Trap, Mouse Accel, Laptop Battery, Arc ReBAR, RTX HAGS, RAM) -->
      <div v-if="data.crossVendorChecks?.alerts?.length" class="card accent-amber" style="margin-bottom:13px;">
        <div class="card-title">
          <span>Hardware-Specific Optimization Alerts ({{ data.crossVendorChecks.alerts.length }} Actionable Check{{ data.crossVendorChecks.alerts.length === 1 ? '' : 's' }})</span>
          <span class="badge badge-amber">Cross-Vendor Auto-Audit</span>
        </div>
        <div class="perf-checklist">
          <div v-for="al in data.crossVendorChecks.alerts" :key="al.id" class="perf-check-row" style="display:flex;justify-content:space-between;align-items:center;gap:12px;flex-wrap:wrap;">
            <div style="flex:1;min-width:240px;">
              <div style="display:flex;align-items:center;gap:6px;">
                <span class="badge" :class="al.severity === 'error' ? 'badge-rose' : 'badge-amber'">{{ al.severity === 'error' ? 'Critical' : 'Actionable' }}</span>
                <strong style="font-size:12.2px;color:var(--text-main);">{{ al.title }}</strong>
              </div>
              <div style="font-size:11.2px;color:var(--text-muted);margin-top:2px;">{{ al.detail }}</div>
            </div>
            <button
              v-if="al.fixAction"
              class="btn btn-sm btn-emerald"
              :disabled="!!busyAction"
              @click="runOpt(al.fixAction, al.fixAction === 'setHags' ? { enable: true } : {}, al.fixLabel)"
            >{{ al.fixLabel || '1-Click Fix' }}</button>
          </div>
        </div>
      </div>

      <!-- Health KPI Strip -->
      <div class="grid-4" style="margin-bottom:13px;">
        <div class="hw-strip-tile" style="border-left:3px solid var(--sky);">
          <div class="hw-strip-head">
            <span>All Signed Drivers</span>
            <span class="badge" :class="(data.drivers?.problemCount || 0) > 0 ? 'badge-amber' : 'badge-emerald'">
              {{ (data.drivers?.problemCount || 0) > 0 ? `${data.drivers.problemCount} Flagged` : 'All OK' }}
            </span>
          </div>
          <div class="hw-strip-val">{{ data.drivers?.total || 0 }} Total</div>
          <div class="hw-strip-sub">
            {{ data.drivers?.coreCount || 0 }} core • {{ data.drivers?.thirdPartyCount || 0 }} 3rd-party • {{ data.drivers?.outdatedCount || 0 }} old core<template v-if="(data.drivers?.disabledCount || 0) > 0"> • {{ data.drivers.disabledCount }} disabled (Code 22)</template>
          </div>
        </div>

        <div class="hw-strip-tile" :style="{ borderLeft: '3px solid ' + ramSpeedSummary.color }">
          <div class="hw-strip-head">
            <span>RAM</span>
            <span class="badge" :class="ramSpeedSummary.tone">
              {{ ramSpeedSummary.badge }}
            </span>
          </div>
          <div class="hw-strip-val">{{ data.ram?.totalGb || '—' }} GB @ {{ ramSpeedSummary.cfg }}</div>
          <div class="hw-strip-sub">{{ ramSpeedSummary.sub }}</div>
        </div>

        <div class="hw-strip-tile" :style="{ borderLeft: data.stability?.healthy ? '3px solid var(--emerald)' : '3px solid var(--crimson)' }">
          <div class="hw-strip-head">
            <span>WHEA Stability (14d)</span>
            <span class="badge" :class="data.stability?.healthy ? 'badge-emerald' : 'badge-rose'">
              {{ data.stability?.healthy ? 'Stable' : 'Errors Found' }}
            </span>
          </div>
          <div class="hw-strip-val">{{ data.stability?.wheaCount14d || 0 }} Hardware Events</div>
          <div class="hw-strip-sub">
            {{ data.stability?.healthy ? '0 WHEA-Logger errors logged' : 'Dial back CO / undervolt / RAM OC' }}
          </div>
        </div>

        <div class="hw-strip-tile" style="border-left:3px solid var(--copper);">
          <div class="hw-strip-head">
            <span>GPU Shader Caches</span>
            <span class="badge badge-copper">{{ data.shaderCache?.fileCount || 0 }} files</span>
          </div>
          <div class="hw-strip-val">{{ data.shaderCache?.totalMb || 0 }} MB</div>
          <div class="hw-strip-sub">D3DSCache, AMD, NVIDIA &amp; Intel folders</div>
        </div>
      </div>

      <!-- v10.17 Live Gaming Stutter & Bloat Radar (VRAM, RAM, RGB Pollers, Stacked VPNs, Duplicate Audio AI & Services) -->
      <div v-if="props.viewMode !== 'drivers'" class="card accent-rose" style="margin-bottom:13px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:8px;">
          <div>
            <div class="card-title" style="margin-bottom:2px;">
              <span>Live Gaming Stutter &amp; Bloat Radar</span>
              <span v-if="radarData" class="badge" :class="radarScoreClass" style="margin-left:6px;">
                Score {{ radarData.stutterScore }}/100 • {{ radarData.tier }}
              </span>
              <span v-if="radarData?.rgbConflict?.conflictCount >= 2" class="badge badge-rose" style="margin-left:5px;">
                {{ radarData.rgbConflict.conflictCount }} Competing RGB Controllers
              </span>
              <span v-if="radarData?.vpnSummary?.activeCount >= 2" class="badge badge-amber" style="margin-left:5px;">
                {{ radarData.vpnSummary.activeCount }} Stacked VPNs
              </span>
            </div>
            <div style="font-size:11.4px;color:var(--text-muted);">
              Real-time DXGI+PDH dedicated VRAM hogs, RAM &amp; Memory Compression pressure, competing RGB/LampArray pollers, duplicate audio AI, and background services — 100% reversible individual &amp; bulk controls.
            </div>
          </div>
          <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
            <button v-if="radarData?.backups?.length" class="btn btn-sm btn-amber" :disabled="radarBusy" @click="undoRadar(null)">
              <BreezeIcon name="undo" :size="12" /> Undo All Radar ({{ radarData.backups.length }})
            </button>
            <button class="btn btn-sm btn-cyan" :disabled="radarLoading || radarBusy" @click="loadBloatRadar">
              <BreezeIcon name="refresh" :size="12" /> {{ radarLoading ? 'Scanning…' : 'Rescan Bloat Radar' }}
            </button>
          </div>
        </div>

        <div v-if="radarLoading && !radarData" style="font-size:12px;color:var(--text-muted);padding:12px 0;">
          Probing live Dedicated VRAM, System RAM Compression, RGB/LampArray stacks, VPN services &amp; startup entries…
        </div>
        <template v-else-if="radarData">
          <!-- Live Telemetry Summary Row -->
          <div class="grid-4" style="margin-bottom:10px;">
            <div class="hw-strip-tile" :style="{ borderLeft: radarData.vram.usedPct >= 35 ? '3px solid var(--rose)' : (radarData.vram.usedPct >= 20 ? '3px solid var(--amber)' : '3px solid var(--emerald)') }">
              <div class="hw-strip-head">
                <span>Live dGPU VRAM</span>
                <span class="badge" :class="radarData.vram.usedPct==null ? '' : radarData.vram.usedPct >= 35 ? 'badge-rose' : (radarData.vram.usedPct >= 20 ? 'badge-amber' : 'badge-emerald')">
                  {{ radarData.vram.usedPct==null ? '—' : radarData.vram.usedPct+'%' }} • 3D {{ radarData.vram.gpu3dPct == null ? '—' : radarData.vram.gpu3dPct+'%' }}
                </span>
              </div>
              <div class="hw-strip-val">{{ radarData.vram.usedGb ?? '—' }} / {{ radarData.vram.totalGb || '—' }} GB</div>
              <div class="hw-strip-sub">{{ radarData.vram.freeGb ?? '—' }} GB free on {{ radarData.vram.gpuName }}</div>
            </div>

            <div class="hw-strip-tile" :style="{ borderLeft: radarData.ram.usedPct >= 85 ? '3px solid var(--rose)' : (radarData.ram.usedPct >= 75 ? '3px solid var(--amber)' : '3px solid var(--emerald)') }">
              <div class="hw-strip-head">
                <span>Live System RAM</span>
                <span class="badge" :class="radarData.ram.usedPct >= 85 ? 'badge-rose' : (radarData.ram.usedPct >= 75 ? 'badge-amber' : 'badge-emerald')">
                  {{ radarData.ram.usedPct == null ? '—' : radarData.ram.usedPct+'% Used' }}
                </span>
              </div>
              <div class="hw-strip-val">{{ radarData.ram.usedGb ?? '—' }} / {{ radarData.ram.totalGb || '—' }} GB</div>
              <div class="hw-strip-sub">{{ radarData.ram.freeGb ?? '—' }} GB free · Compression {{ radarData.ram.memCompressionMb ?? '—' }} MB</div>
            </div>

            <div class="hw-strip-tile" :style="{ borderLeft: !rgbHasActiveConflict ? '3px solid var(--emerald)' : (radarData.rgbConflict.conflictCount >= 3 ? '3px solid var(--rose)' : '3px solid var(--amber)') }">
              <div class="hw-strip-head">
                <span>RGB / HID Pollers</span>
                <span class="badge" :class="!rgbHasActiveConflict ? 'badge-emerald' : (radarData.rgbConflict.conflictCount >= 3 ? 'badge-rose' : 'badge-amber')">
                  {{ radarData.rgbConflict.ignored ? 'Split OK' : `${radarData.rgbConflict.conflictCount} Active` }}
                </span>
              </div>
              <div class="hw-strip-val">{{ !rgbHasActiveConflict ? 'Clean' : 'Conflict!' }}</div>
              <div class="hw-strip-sub" :title="radarData.rgbConflict.summary">
                {{ radarData.rgbConflict.activeStacks?.length ? radarData.rgbConflict.activeStacks.join(' + ') : 'No RGB conflicts' }}
              </div>
              <div v-if="rgbHasActiveConflict" class="btn-row" style="gap:4px;margin-top:6px;flex-wrap:wrap;">
                <button
                  v-if="(radarData.rgbConflict.activeStacks || []).some(s => s.toLowerCase().includes('razer'))"
                  class="btn btn-sm btn-emerald"
                  style="padding:1px 6px;font-size:10px;"
                  :disabled="radarBusy"
                  title="Keep Razer Synapse (mouse DPI &amp; volume wheel intact), stop OpenRGB/SignalRGB and disable their auto-start (reversible)"
                  @click="resolveRgbConflictInline('keep_razer')"
                >Keep Razer</button>
                <button
                  v-if="(radarData.rgbConflict.activeStacks || []).some(s => s.toLowerCase().includes('openrgb'))"
                  class="btn btn-sm btn-cyan"
                  style="padding:1px 6px;font-size:10px;"
                  :disabled="radarBusy"
                  title="Keep OpenRGB as primary lighting daemon (preserves Razer mouse DPI &amp; volume wheel without lighting conflict)"
                  @click="resolveRgbConflictInline('keep_openrgb')"
                >Keep OpenRGB</button>
                <button
                  v-if="!(radarData.rgbConflict.activeStacks || []).some(s => s.toLowerCase().includes('razer'))"
                  class="btn btn-sm btn-emerald"
                  style="padding:1px 6px;font-size:10px;"
                  :disabled="radarBusy"
                  title="Stop extra RGB pollers and disable Windows Dynamic Lighting"
                  @click="resolveRgbConflictInline('keep_primary')"
                >Keep 1 Primary</button>
                <button
                  class="btn btn-sm btn-indigo"
                  style="padding:1px 6px;font-size:10px;"
                  :disabled="radarBusy"
                  title="Use both intentionally for separate devices (clears warning &amp; score penalty)"
                  @click="resolveRgbConflictInline('ignore')"
                >Ignore Split</button>
              </div>
              <div v-else-if="radarData.rgbConflict.ignored" style="margin-top:5px;">
                <button class="btn btn-sm btn-cyan" style="padding:1px 6px;font-size:10px;" :disabled="radarBusy" @click="resolveRgbConflictInline('unignore')">
                  Re-Check Conflict
                </button>
              </div>
            </div>

            <div class="hw-strip-tile" style="border-left:3px solid var(--cyan);">
              <div class="hw-strip-head">
                <span>OS Stutter Flags</span>
                <button
                  class="btn btn-sm"
                  :class="radarData.osFlags.maxPowerPlan ? 'btn-emerald' : 'btn-amber'"
                  style="padding:1px 6px;font-size:10.2px;"
                  :disabled="!!busyAction"
                  title="Select the Ultimate power plan when available, otherwise High performance"
                  @click="runOpt('setPowerPlan', {mode:'ultimate'}, 'Power plan')"
                >
                  {{ radarData.osFlags.maxPowerPlan ? '✓ Max Power' : '⚡ Set Max Power' }}
                </button>
              </div>
              <div style="display:flex;flex-wrap:wrap;gap:4px;margin-top:5px;">
                <button
                  class="btn btn-sm"
                  :class="radarData.osFlags.mpoDisabled ? 'btn-emerald' : 'btn-amber'"
                  style="padding:1px 6px;font-size:10px;"
                  :disabled="!!busyAction"
                  title="Click to toggle Windows DWM Multi-Plane Overlay (MPO)"
                  @click="runOpt('setMpo', { disable: !radarData.osFlags.mpoDisabled }, 'DWM MPO Toggle')"
                >MPO {{ radarData.osFlags.mpoDisabled ? 'OFF ✓' : 'ON (Fix)' }}</button>
                <button
                  class="btn btn-sm"
                  :class="radarData.osFlags.gameDvrOff ? 'btn-emerald' : 'btn-amber'"
                  style="padding:1px 6px;font-size:10px;"
                  :disabled="!!busyAction"
                  title="Click to toggle background Xbox GameDVR capture"
                  @click="runOpt('setGameDvr', { disable: !radarData.osFlags.gameDvrOff }, 'GameDVR')"
                >GameDVR {{ radarData.osFlags.gameDvrOff ? 'OFF ✓' : 'ON (Disable)' }}</button>
                <span class="badge" :class="!radarData.osFlags.vbsHvciActive ? 'badge-emerald' : 'badge-amber'">VBS {{ radarData.osFlags.vbsHvciActive ? 'ON' : 'OFF' }}</span>
              </div>
            </div>
          </div>

          <!-- Radar Sub-Tabs -->
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
            <div class="chip-row">
              <button class="chip" :class="{ active: radarSubTab === 'findings' }" @click="radarSubTab = 'findings'">
                Actionable Bloat ({{ radarVisibleFindings.length }})
              </button>
              <button class="chip" :class="{ active: radarSubTab === 'vram' }" @click="radarSubTab = 'vram'">
                Live VRAM Hogs ({{ radarData.vram.topProcesses?.length || 0 }})
              </button>
              <button class="chip" :class="{ active: radarSubTab === 'ram' }" @click="radarSubTab = 'ram'">
                Live RAM Hogs ({{ radarData.ram.topProcesses?.length || 0 }})
              </button>
              <button class="chip" :class="{ active: radarSubTab === 'backups' }" @click="radarSubTab = 'backups'">
                Undo Ledger ({{ radarData.backups?.length || 0 }})
              </button>
            </div>
            <div v-if="radarSubTab === 'findings'" class="btn-row" style="gap:6px;flex-wrap:wrap;">
              <label style="display:inline-flex;align-items:center;gap:5px;font-size:11.2px;color:var(--text-muted);cursor:pointer;">
                <input type="checkbox" v-model="radarShowIgnored" />
                Show Ignored ({{ radarData.ignoredIds?.length || 0 }})
              </label>
              <button class="btn btn-sm btn-cyan" :disabled="radarBusy" @click="selectRadarFindings('safe_user')">Select Safe (0-UAC)</button>
              <button class="btn btn-sm btn-teal" :disabled="radarBusy" @click="selectRadarFindings('all')">Select All Fixable</button>
              <button class="btn btn-sm btn-amber" :disabled="radarBusy" @click="selectRadarFindings('none')">Clear Sel</button>
              <button v-if="radarSelectedIds.length" class="btn btn-sm btn-emerald" :disabled="radarBusy" @click="applyRadarBulk('selected')">
                {{ radarBusy ? 'Applying…' : `Apply Selected (${radarSelectedIds.length})` }}
              </button>
            </div>
          </div>

          <!-- Sub-tab 1: Actionable Stutter & Bloat Findings -->
          <div v-if="radarSubTab === 'findings'" class="perf-checklist">
            <div v-for="f in radarVisibleFindings" :key="f.id" class="perf-check-row" style="display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;" :style="{ opacity: f.ignored ? 0.58 : 1 }">
              <div style="display:flex;align-items:flex-start;gap:8px;flex:1;min-width:260px;">
                <input v-if="f.canAutoApply && !f.ignored && f.actionKind !== 'closeProcess'" type="checkbox" :checked="radarSelectedIds.includes(f.id)" @change="toggleRadarSelect(f.id)" style="margin-top:3px;cursor:pointer;" />
                <div style="min-width:0;flex:1;">
                  <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                    <span class="badge" :class="f.severity === 'critical' ? 'badge-rose' : (f.severity === 'warn' ? 'badge-amber' : 'badge-cyan')">
                      {{ f.category.toUpperCase() }}
                    </span>
                    <strong style="font-size:12.1px;color:var(--text-main);">{{ f.title }}</strong>
                    <span v-if="f.needsAdmin" class="badge badge-copper">UAC</span>
                    <span v-if="f.ignored" class="badge badge-cyan">Ignored</span>
                  </div>
                  <div style="font-size:11.1px;color:var(--text-muted);margin-top:2px;">{{ f.detail }}</div>
                  <div style="font-size:10.7px;color:var(--text-emerald);margin-top:2px;">Benefit: {{ f.impact }}</div>
                </div>
              </div>
              <div class="btn-row" style="gap:5px;flex-wrap:nowrap;">
                <button
                  v-if="f.canAutoApply && !f.ignored"
                  class="btn btn-sm"
                  :class="f.actionKind === 'closeProcess' ? 'btn-amber' : 'btn-emerald'"
                  :disabled="radarBusy"
                  @click="applyRadarSingle(f)"
                >
                  {{ f.actionKind === 'setServiceManual' ? 'Set Manual (UAC)' : (f.actionKind === 'toggleDynamicLighting' ? 'Disable Dynamic Lighting' : (f.actionKind === 'disableStartup' ? 'Disable Startup' : (f.actionKind === 'offloadBgVram' ? 'Offload to iGPU' : 'Polite Close'))) }}
                </button>
                <button
                  class="btn btn-sm btn-indigo"
                  :disabled="radarBusy"
                  @click="toggleRadarIgnore(f.id, !f.ignored)"
                >
                  {{ f.ignored ? 'Unignore' : 'Ignore' }}
                </button>
              </div>
            </div>
            <div v-if="!radarVisibleFindings.length" class="perf-hint-strip">
              No matching background-process issues in this scan. Use Live monitor to check performance under load.
            </div>
          </div>

          <!-- Sub-tab 2: Live dGPU Dedicated VRAM Hogs -->
          <div v-else-if="radarSubTab === 'vram'" class="perf-table-wrap">
            <table class="perf-table">
              <thead>
                <tr>
                  <th>Process</th>
                  <th>Category</th>
                  <th>dGPU VRAM</th>
                  <th>3D GPU %</th>
                  <th>RAM</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="p in (radarData.vram.topProcesses || [])" :key="p.name">
                  <td style="font-weight:600;color:var(--text-main);">
                    {{ p.name }} <span v-if="p.processCount > 1" style="font-size:10.5px;color:var(--text-muted);">({{ p.processCount }} procs)</span>
                  </td>
                  <td><span class="badge badge-cyan">{{ p.category }}</span></td>
                  <td><span class="badge" :class="p.vramMb >= 1000 ? 'badge-rose' : (p.vramMb >= 300 ? 'badge-amber' : 'badge-emerald')">{{ p.vramMb }} MB</span></td>
                  <td style="color:var(--text-muted);">{{ p.gpu3dPct }}%</td>
                  <td style="color:var(--text-muted);">{{ p.ramMb }} MB</td>
                  <td>
                    <div class="btn-row" style="gap:5px;flex-wrap:nowrap;">
                      <button v-if="p.canOffloadIgpu && !p.isOffloadedToIgpu" class="btn btn-sm btn-emerald" :disabled="radarBusy" @click="radarProcessAction('offload_igpu', p)">Pin to iGPU</button>
                      <span v-else-if="p.isOffloadedToIgpu" class="badge badge-emerald">On iGPU</span>
                      <button v-if="p.canPoliteClose" class="btn btn-sm btn-amber" :disabled="radarBusy" @click="radarProcessAction('close_process', p)">Polite Close</button>
                    </div>
                  </td>
                </tr>
                <tr v-if="!(radarData.vram.topProcesses?.length)">
                  <td colspan="6" style="text-align:center;color:var(--text-emerald);padding:14px;">No processes holding significant dedicated dGPU VRAM right now.</td>
                </tr>
              </tbody>
            </table>
          </div>

          <!-- Sub-tab 3: Live System RAM Hogs -->
          <div v-else-if="radarSubTab === 'ram'" class="perf-table-wrap">
            <table class="perf-table">
              <thead>
                <tr>
                  <th>Process</th>
                  <th>Category</th>
                  <th>RAM Used</th>
                  <th>Procs</th>
                  <th>CPU-s</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="p in (radarData.ram.topProcesses || [])" :key="p.name">
                  <td style="font-weight:600;color:var(--text-main);">{{ p.name }}</td>
                  <td><span class="badge badge-cyan">{{ p.category }}</span></td>
                  <td><span class="badge" :class="p.ramGb >= 4 ? 'badge-rose' : (p.ramGb >= 1.5 ? 'badge-amber' : 'badge-emerald')">{{ p.ramGb >= 1 ? `${p.ramGb} GB` : `${p.ramMb} MB` }}</span></td>
                  <td style="color:var(--text-muted);">{{ p.processCount }}</td>
                  <td style="color:var(--text-muted);">{{ p.cpuSec }}s</td>
                  <td>
                    <div class="btn-row" style="gap:5px;flex-wrap:nowrap;">
                      <button v-if="p.canOffloadIgpu && !p.isOffloadedToIgpu" class="btn btn-sm btn-emerald" :disabled="radarBusy" @click="radarProcessAction('offload_igpu', p)">Pin to iGPU</button>
                      <button v-if="p.canPoliteClose" class="btn btn-sm btn-amber" :disabled="radarBusy" @click="radarProcessAction('close_process', p)">Polite Close</button>
                    </div>
                  </td>
                </tr>
              </tbody>
            </table>
          </div>

          <!-- Sub-tab 4: Reversible Undo Ledger -->
          <div v-else class="perf-table-wrap">
            <table v-if="radarData.backups?.length" class="perf-table">
              <thead>
                <tr>
                  <th>Item Changed</th>
                  <th>Kind</th>
                  <th>Original State</th>
                  <th>Applied At</th>
                  <th>Restore</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="b in radarData.backups" :key="b.id">
                  <td style="font-weight:600;color:var(--text-main);">{{ b.label }}</td>
                  <td><span class="badge badge-cyan">{{ b.kind }}</span></td>
                  <td><code style="font-size:11px;color:var(--text-emerald);">{{ b.originalValue }}</code></td>
                  <td style="color:var(--text-muted);white-space:nowrap;">{{ b.appliedAt }}</td>
                  <td>
                    <button class="btn btn-sm btn-amber" :disabled="radarBusy" @click="undoRadar(b.id)">Restore Original</button>
                  </td>
                </tr>
              </tbody>
            </table>
            <div v-else style="padding:14px;text-align:center;font-size:12px;color:var(--text-muted);">
              No Stutter Radar changes have been applied yet. Every startup, Dynamic Lighting, or service change is backed up here for 1-click individual or bulk restore.
            </div>
          </div>
        </template>
      </div>

      <!-- NEW: Automatic Driver Updates (Official Windows Update WHQL) + Vendor Auto-Updaters -->
      <div v-if="props.viewMode !== 'performance'" class="card accent-emerald" style="margin-bottom:13px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:8px;">
          <div>
            <div class="card-title" style="margin-bottom:2px;">
              <span>Automatic Driver Updates (Official Windows Update WHQL)</span>
              <span v-if="wuUpdates" class="badge" :class="wuUpdates.count > 0 ? 'badge-amber' : 'badge-emerald'" style="margin-left:6px;">
                {{ wuUpdates.ok ? `${wuUpdates.count} Available` : 'Check Failed' }}
              </span>
            </div>
            <div style="font-size:11.5px;color:var(--text-muted);">
              Downloads &amp; installs official signed WHQL driver updates matching your exact hardware IDs (uses a standard Windows UAC prompt).
            </div>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-cyan" :disabled="wuChecking || wuStatus.running" @click="checkDriverUpdates(true)">
              <BreezeIcon name="refresh" :size="13" /> {{ wuChecking ? 'Searching WU…' : 'Check Driver Updates' }}
            </button>
            <button class="btn btn-sm btn-copper" :disabled="catalogScanLoading || wuStatus.running" @click="scanCoreDriversInCatalog">
              <BreezeIcon name="search" :size="13" /> {{ catalogScanLoading ? 'Scanning Catalog…' : 'Scan Core Drivers in Catalog' }}
            </button>
            <button
              class="btn btn-sm btn-emerald"
              :disabled="!wuUpdates?.items?.length || wuStatus.running || !!busyAction"
              @click="installDriverUpdates(null, true)"
            >
              <BreezeIcon name="download" :size="13" /> Download &amp; Install All{{ wuUpdates?.items?.length ? ` (${wuUpdates.items.length})` : '' }}
            </button>
            <button class="btn btn-sm btn-cyan" @click="openOptionalUpdates" title="Open Windows Optional Driver Updates page">
              Optional Updates
            </button>
          </div>
        </div>

        <!-- Elevated WU Driver Install Progress -->
        <div v-if="wuStatus && wuStatus.state !== 'idle'" class="perf-job-box" style="margin-bottom:10px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:4px;">
            <strong style="font-size:12px;color:var(--text-main);">
              Windows Update Driver Installer:
              <span class="badge" :class="statusBadgeClass(wuStatus.state)" style="margin-left:4px;">{{ wuStatus.state }}</span>
              <span v-if="wuStatus.rebootRequired" class="badge badge-amber" style="margin-left:4px;">Reboot Required</span>
            </strong>
            <span style="font-size:11px;color:var(--text-muted);">{{ wuStatus.updatedAt }}</span>
          </div>
          <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:4px;">{{ wuStatus.message }}</div>
          <div v-if="wuStatus.logs?.length" class="perf-winget-pre">{{ wuStatus.logs.join('\n') }}</div>
        </div>

        <!-- Pending WU Driver Updates Table -->
        <div v-if="wuUpdates?.items?.length" class="perf-table-wrap" style="margin-bottom:10px;">
          <table class="perf-table">
            <thead>
              <tr>
                <th>Driver Update</th>
                <th>Class</th>
                <th>Vendor</th>
                <th>Date</th>
                <th>Size</th>
                <th>Action</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="u in wuUpdates.items" :key="u.updateId">
                <td style="font-weight:600;color:var(--text-main);">{{ u.title }}</td>
                <td><span class="badge badge-cyan">{{ u.driverClass || 'Driver' }}</span></td>
                <td style="color:var(--text-muted);">{{ u.driverManufacturer || '—' }}</td>
                <td style="color:var(--text-muted);white-space:nowrap;">{{ u.driverVerDate || '—' }}</td>
                <td style="color:var(--text-muted);white-space:nowrap;">{{ u.sizeMb }} MB</td>
                <td>
                  <button
                    class="btn btn-sm btn-emerald"
                    :disabled="wuStatus.running || !!busyAction"
                    @click="installDriverUpdates(u.updateId, false)"
                  >
                    Download &amp; Install
                  </button>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
        <div v-else-if="wuUpdates" class="perf-hint-strip" style="margin-bottom:10px;">
          {{ wuUpdates.message }}
          <template v-if="wuUpdates.checkedAt"> (Checked at {{ wuUpdates.checkedAt }})</template>
        </div>

        <!-- Batch Microsoft Update Catalog Results -->
        <div v-if="catalogScanResult" class="perf-winget-box" style="margin-bottom:10px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;">
            <strong style="font-size:12px;color:var(--text-main);">
              Catalog WHQL Core Scan:
              <span class="badge" :class="catalogScanResult.updatesCount > 0 ? 'badge-amber' : 'badge-emerald'" style="margin-left:4px;">
                {{ catalogScanResult.ok ? `${catalogScanResult.updatesCount} Newer / ${catalogScanResult.scannedCount} Checked` : 'Error' }}
              </span>
            </strong>
            <div class="btn-row">
              <button class="btn btn-sm btn-cyan" @click="catalogScanShowAll = !catalogScanShowAll">
                {{ catalogScanShowAll ? 'Show Newer Only' : 'Show All Checked' }}
              </button>
              <button class="btn btn-sm btn-rose" @click="catalogScanResult = null">Dismiss</button>
            </div>
          </div>
          <div v-if="!catalogScanResult.ok" style="font-size:11.5px;color:var(--text-rose);">{{ catalogScanResult.message }}</div>
          <div v-else-if="displayedCatalogScanRows.length" class="perf-table-wrap" style="max-height:260px;overflow-y:auto;">
            <table class="perf-table">
              <thead>
                <tr>
                  <th>Device</th>
                  <th>Installed</th>
                  <th>Catalog Latest</th>
                  <th>Date / Size</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="(r, idx) in displayedCatalogScanRows" :key="`${r.hwQuery}-${idx}`">
                  <td>
                    <div style="font-weight:600;color:var(--text-main);font-size:12px;">{{ r.deviceName }}</div>
                    <div style="font-size:10.5px;color:var(--text-muted);">{{ r.hwQuery }}</div>
                  </td>
                  <td><code style="font-size:11px;color:var(--text-muted);">{{ r.currentVersion }}</code></td>
                  <td>
                    <span v-if="r.found" class="badge" :class="r.newerAvailable ? 'badge-amber' : 'badge-emerald'">
                      {{ r.latestVersion || 'Available' }}
                    </span>
                    <span v-else class="badge badge-cyan">No Match</span>
                  </td>
                  <td style="color:var(--text-muted);white-space:nowrap;">{{ r.found ? `${r.latestDate} • ${r.latestSize}` : '—' }}</td>
                  <td>
                    <button
                      v-if="r.found && r.latestUpdateId"
                      class="btn btn-sm"
                      :class="r.newerAvailable ? 'btn-emerald' : 'btn-cyan'"
                      :disabled="wuStatus.running || !!busyAction"
                      @click="installCatalogDriver({ updateId: r.latestUpdateId, title: r.latestTitle })"
                    >
                      {{ r.newerAvailable ? 'Download & Install' : 'Reinstall .cab' }}
                    </button>
                  </td>
                </tr>
              </tbody>
            </table>
          </div>
          <div v-else style="font-size:11.5px;color:var(--text-emerald);">
            {{ catalogScanResult.message }} Click <strong>Show All Checked</strong> to inspect every core driver matched.
          </div>
        </div>

        <!-- Day-1 Vendor Auto-Updaters -->
        <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
          <div class="perf-subsection-title">Vendor Auto-Updaters (Day-1 GPU, Chipset, NVMe &amp; Peripheral Firmware)</div>
          <button class="btn btn-sm btn-emerald" :disabled="jobStatus.running" @click="api('/api/perf/install-oc-tool', { installAll: true, scope: 'vendor' }).then(r => { notify(r?.message, !r?.ok); pollJobStatus(); })">Install All Missing Vendor Updaters</button>
        </div>
        <div class="perf-tool-grid">
          <div v-for="v in (data.vendorUpdaters || [])" :key="v.id" class="perf-tool-card">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
              <strong style="font-size:12px;color:var(--text-main);">{{ v.name }}</strong>
              <span class="badge" :class="v.installed ? 'badge-emerald' : 'badge-amber'">{{ v.installed ? 'Detected' : 'Optional' }}</span>
            </div>
            <div style="font-size:11px;color:var(--text-muted);min-height:26px;">{{ v.role }}</div>
            <div class="btn-row">
              <button v-if="v.installed" class="btn btn-sm btn-emerald" @click="launchTool(v)">Launch</button>
              <button v-else-if="v.wingetId" class="btn btn-sm btn-emerald" :disabled="jobStatus.running" @click="installOcTool(v)">
                {{ v.source === 'msstore' ? 'Install (Store)' : 'Install' }}
              </button>
              <button class="btn btn-sm btn-cyan" @click="openExternal(v.url)">Official Site</button>
            </div>
          </div>
        </div>
      </div>

      <!-- Shared Live WinGet Job Output Console -->
      <div v-if="(jobStatus.running || (jobStatus.logs?.length && !jobDismissed))" class="card accent-cyan" style="margin-bottom:13px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:6px;">
          <strong style="font-size:12.5px;color:var(--text-main);">
            {{ jobStatus.label || 'WinGet Job' }}
            <span class="badge" :class="jobStatus.running ? 'badge-cyan' : (jobStatus.failed > 0 && jobStatus.succeeded === 0 ? 'badge-rose' : 'badge-emerald')" style="margin-left:6px;">
              {{ jobStatus.running ? `Running ${jobStatus.completed}/${jobStatus.total}` : 'Finished' }}
            </span>
          </strong>
          <button v-if="!jobStatus.running" class="btn btn-sm btn-rose" @click="jobDismissed = true">Dismiss</button>
        </div>
        <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:6px;">
          {{ jobStatus.running ? `Current: ${jobStatus.currentItem}` : jobStatus.summary }}
        </div>
        <div class="perf-winget-pre">{{ (jobStatus.logs || []).join('\n') }}</div>
      </div>

      <template v-if="props.viewMode !== 'drivers'">
      <!-- Row 1: Safe OS Optimizer + Guided Safe OC Deck -->
      <div class="grid-2" style="margin-bottom:13px;">
        <!-- Safe 1-Click OS Performance Optimizer -->
        <div class="card accent-emerald">
          <div class="card-title">
            <span>Safe 1-Click OS Performance Optimizer</span>
            <span class="badge" :class="data.hasBackup ? 'badge-amber' : 'badge-emerald'">
              {{ data.hasBackup ? 'Backup Saved' : 'Reversible' }}
            </span>
          </div>
          <div class="card-sub">
            Tunes Windows power, scheduling, capture overhead, and stale GPU shader caches without dangerous registry hacks or anti-cheat risks.
          </div>

          <div v-if="data.rigBlueprint" style="margin-bottom:10px;padding:9px 11px;border-radius:7px;background:var(--surface-subtle);border:1px solid var(--border);font-size:11.5px;display:flex;flex-direction:column;gap:4px;">
            <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
              <strong style="color:var(--text-main);">Tailored Blueprint: {{ data.rigBlueprint.cpuName }} + {{ data.rigBlueprint.gpuName }} ({{ data.rigBlueprint.totalRamGb }} GB)</strong>
              <span class="badge" :class="data.rigBlueprint.isDualCcdAsymmetricX3D ? 'badge-amber' : 'badge-emerald'">
                {{ data.rigBlueprint.isDualCcdAsymmetricX3D ? 'Dual-CCD 3D V-Cache Safe' : 'CPPC2 / SpeedShift Max' }}
              </span>
            </div>
            <div style="color:var(--text-muted);">{{ data.rigBlueprint.cpuStrategySummary }} • {{ data.rigBlueprint.gpuStrategySummary }}</div>
          </div>

          <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;">
            <button
              class="btn"
              :class="optUserAudit?.allActive ? 'btn-teal' : 'btn-emerald'"
              :disabled="!!busyAction"
              :title="optUserAudit?.allActive ? 'All 6 User-Mode gaming optimizations are already active! Click anytime to re-enforce.' : 'Applies hardware-adaptive Power Plan, Zero-Sleep PCIe/USB, 1:1 Raw Mouse, Max Refresh Hz, Game Mode ON &amp; GameDVR OFF'"
              @click="runOpt('applyOptimalPreset', {}, 'Hardware-Adaptive Whole-PC Preset')"
            >
              <BreezeIcon :name="optUserAudit?.allActive ? 'check-circle' : 'zap'" :size="14" />
              {{ optUserAudit?.allActive
                ? `Whole PC Optimized (${optUserAudit.activeCount}/${optUserAudit.totalCount} Active)`
                : (optUserAudit ? `Optimize Whole PC (${optUserAudit.activeCount}/${optUserAudit.totalCount} Active — Fix ${optUserAudit.pendingCount})` : 'Optimize Whole PC (User-Mode)') }}
            </button>
            <button
              class="btn"
              :class="optAdminAudit?.allActive ? 'btn-teal' : 'btn-copper'"
              :disabled="!!busyAction"
              :title="optAdminAudit?.allActive ? 'All 8 UAC Kernel, MMCSS=10, NIC Zero-Jitter, USB D0, GPU ULPS/HAGS &amp; Fastest-NVMe Pagefile unlocks are active! Click anytime to re-verify.' : 'Applies UAC-only Kernel MMCSS=10, Win32PrioritySeparation=38, USB/NIC Zero-Sleep, GPU ULPS/HAGS &amp; RAM-scaled Fastest-NVMe Pagefile'"
              @click="runOpt('applyWholePcHardwareAdmin', {}, 'Hardware-Adaptive Kernel/NIC/NVMe Unlock')"
            >
              <BreezeIcon :name="optAdminAudit?.allActive ? 'check-circle' : 'zap'" :size="14" />
              {{ optAdminAudit?.allActive
                ? `Kernel, NIC & NVMe Unlocked (${optAdminAudit.activeCount}/${optAdminAudit.totalCount} Active)`
                : (optAdminAudit ? `Unlock Kernel, NIC & NVMe (UAC • ${optAdminAudit.activeCount}/${optAdminAudit.totalCount})` : 'Unlock Kernel, NIC & NVMe for My Hardware (UAC)') }}
            </button>
            <button
              v-if="optUserAudit || optAdminAudit"
              class="btn btn-cyan"
              type="button"
              @click="showOptAuditDrawer = !showOptAuditDrawer"
              title="Show every exact Windows registry, kernel, NIC, USB, and NVMe setting controlled by these two buttons and its live value on your PC"
            >
              <BreezeIcon :name="showOptAuditDrawer ? 'chevron-up' : 'chevron-down'" :size="14" />
              {{ showOptAuditDrawer ? 'Hide Checklist' : 'What Was Done?' }}
            </button>
            <button v-if="data.hasBackup" class="btn btn-amber" :disabled="!!busyAction" @click="runOpt('undoOptimizer', {}, 'Undo')">
              <BreezeIcon name="undo" :size="14" /> Restore Backup
            </button>
            <button class="btn btn-amber" :disabled="!!busyAction" @click="runOpt('clearShaderCache', {}, 'Shader Cache Clean')">
              <BreezeIcon name="trash" :size="14" /> Clear All Shader Caches ({{ data.shaderCache?.totalMb || 0 }} MB)
            </button>
          </div>

          <!-- Expandable Live 14-Check Verification Drawer (Answers "Did we do them, what do they do, and are they active?") -->
          <div v-if="showOptAuditDrawer && (optUserAudit || optAdminAudit)" style="margin-bottom:12px;padding:10px 12px;border-radius:8px;background:var(--surface-row);border:1px solid var(--cyan);display:grid;grid-template-columns:repeat(auto-fit,minmax(270px,1fr));gap:10px;font-size:11.3px;">
            <div v-if="optUserAudit">
              <div style="font-weight:700;color:var(--text-emerald);margin-bottom:6px;">
                User-Mode Whole-PC Preset ({{ optUserAudit.activeCount }}/{{ optUserAudit.totalCount }} Active)
              </div>
              <div v-for="chk in optUserAudit.checks" :key="chk.id" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:3px 0;border-bottom:1px solid var(--border-subtle);">
                <span style="color:var(--text-main);">
                  <strong :style="{ color: chk.active ? 'var(--text-emerald)' : 'var(--text-amber)' }">{{ chk.active ? '✓' : '○' }}</strong>
                  {{ chk.label }}
                </span>
                <code style="font-size:10.4px;" :style="{ color: chk.active ? 'var(--text-cyan)' : 'var(--text-amber)' }">{{ chk.current }}</code>
              </div>
            </div>
            <div v-if="optAdminAudit">
              <div style="font-weight:700;color:var(--text-cyan);margin-bottom:6px;">
                UAC Kernel, NIC, USB &amp; NVMe Unlock ({{ optAdminAudit.activeCount }}/{{ optAdminAudit.totalCount }} Active)
              </div>
              <div v-for="chk in optAdminAudit.checks" :key="chk.id" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:3px 0;border-bottom:1px solid var(--border-subtle);">
                <span style="color:var(--text-main);">
                  <strong :style="{ color: chk.active ? 'var(--text-emerald)' : 'var(--text-amber)' }">{{ chk.active ? '✓' : '○' }}</strong>
                  {{ chk.label }}
                </span>
                <code style="font-size:10.4px;" :style="{ color: chk.active ? 'var(--text-cyan)' : 'var(--text-amber)' }">{{ chk.current }}</code>
              </div>
            </div>
          </div>
          <div v-if="(data.shaderCache?.breakdown || []).length" style="display:flex;flex-wrap:wrap;gap:5px;margin-bottom:10px;">
            <button
              v-for="sc in data.shaderCache.breakdown"
              :key="sc.name || sc.path"
              class="btn btn-sm btn-copper"
              :disabled="!!busyAction"
              :title="`Clear only ${sc.name} shader cache (${sc.sizeMb} MB)`"
              @click="runOpt('clearShaderCache', { cacheName: sc.name }, `Clear ${sc.name}`)"
            >
              Clear {{ sc.name }} ({{ sc.sizeMb }} MB)
            </button>
          </div>

          <div class="setting-row">
            <div>
              <div class="setting-label">1:1 Esports Raw Mouse Aim (Disable 'Enhance Pointer Precision')</div>
              <div class="setting-hint">{{ data.crossVendorChecks?.mouseAccelerationOn ? 'Windows Mouse Acceleration is currently ON (distorts 1:1 aim)' : 'True 1:1 linear pointer response active (MouseSpeed = 0)' }}</div>
            </div>
            <label class="switch">
              <input type="checkbox" :checked="!data.crossVendorChecks?.mouseAccelerationOn" :disabled="!!busyAction" @change="runOpt('setRawMouseInput', { disableAcceleration: $event.target.checked }, '1:1 Raw Mouse Aim')" />
              <span class="slider-tog"></span>
            </label>
          </div>

          <div class="setting-row">
            <div>
              <div class="setting-label">Windows DWM Multi-Plane Overlay (MPO) Flicker &amp; Stutter Fix</div>
              <div class="setting-hint">
                {{ data.crossVendorChecks?.mpoMethod || (data.crossVendorChecks?.mpoDisabled ? 'MPO Disabled (OS-Build-Matched)' : 'Standard DWM MPO Active') }}
                <template v-if="data.crossVendorChecks?.vbsHvciActive"> • VBS/HVCI Memory Integrity: ON</template>
              </div>
            </div>
            <label class="switch">
              <input type="checkbox" :checked="!!data.crossVendorChecks?.mpoDisabled" :disabled="!!busyAction" @change="runOpt('setMpo', { disable: $event.target.checked }, 'DWM MPO Toggle')" />
              <span class="slider-tog"></span>
            </label>
          </div>

          <div class="setting-row">
            <div>
              <div class="setting-label">Windows Power Plan</div>
              <div class="setting-hint">Active: {{ data.os?.powerPlanName || 'Unknown' }}</div>
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-cyan" :class="activePlanKey === 'balanced' ? 'tab-active' : 'tab-idle'" :disabled="!!busyAction" @click="runOpt('setPowerPlan', { mode: 'balanced' }, 'Balanced Plan')">Balanced</button>
              <button class="btn btn-sm btn-emerald" :class="activePlanKey === 'high' ? 'tab-active' : 'tab-idle'" :disabled="!!busyAction" @click="runOpt('setPowerPlan', { mode: 'high' }, 'High Performance')">High</button>
              <button class="btn btn-sm btn-copper" :class="activePlanKey === 'ultimate' ? 'tab-active' : 'tab-idle'" :disabled="!!busyAction" @click="runOpt('setPowerPlan', { mode: 'ultimate' }, 'Ultimate Performance')">Ultimate</button>
            </div>
          </div>

          <div class="setting-row">
            <div>
              <div class="setting-label">Windows Game Mode</div>
              <div class="setting-hint">Prioritizes game CPU threads and suspends background update restarts</div>
            </div>
            <label class="switch">
              <input type="checkbox" :checked="!!data.os?.gameModeOn" :disabled="!!busyAction" @change="runOpt('setGameMode', { enable: $event.target.checked }, 'Game Mode')" />
              <span class="slider-tog"></span>
            </label>
          </div>

          <div class="setting-row">
            <div>
              <div class="setting-label">Disable Background GameDVR Capture</div>
              <div class="setting-hint">Turns off silent Xbox Game Bar background encoding to save GPU overhead</div>
            </div>
            <label class="switch">
              <input type="checkbox" :checked="!!data.os?.gameDvrOff" :disabled="!!busyAction" @change="runOpt('setGameDvr', { disable: $event.target.checked }, 'GameDVR')" />
              <span class="slider-tog"></span>
            </label>
          </div>

          <div class="setting-row">
            <div>
              <div class="setting-label">Hardware-Accelerated GPU Scheduling (HAGS)</div>
              <div class="setting-hint">Current: {{ data.os?.hagsLabel }} • Requires Admin + reboot to change</div>
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-emerald" :class="data.os?.hagsValue === 2 ? 'tab-active' : 'tab-idle'" :disabled="!!busyAction" @click="runOpt('setHags', { enable: true }, 'HAGS ON')">Enable</button>
              <button class="btn btn-sm btn-amber" :class="data.os?.hagsValue === 1 ? 'tab-active' : 'tab-idle'" :disabled="!!busyAction" @click="runOpt('setHags', { enable: false }, 'HAGS OFF')">Disable</button>
            </div>
          </div>

          <div class="setting-row">
            <div>
              <div class="setting-label">Hybrid iGPU Background VRAM Offload</div>
              <div class="setting-hint">
                {{ data.vramOffload?.pinnedCount || 0 }}/{{ data.vramOffload?.candidateCount || 0 }} background helper(s) pinned to CPU iGPU • Keeps mouse/keyboard DPI intact
              </div>
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-emerald" :disabled="!!busyAction" @click="offloadBgVram(false)">Offload to iGPU</button>
              <button v-if="data.vramOffload?.razerDirectMlWorkerRunning" class="btn btn-sm btn-amber" :disabled="!!busyAction" @click="offloadBgVram(true)" title="Reclaim ~2.2 GB from RazerExperienceService DirectML worker (Windows UAC)">Free Razer VRAM</button>
              <button v-if="data.vramOffload?.hasBackup" class="btn btn-sm btn-amber" :disabled="!!busyAction" @click="undoBgVramOffload">Undo</button>
            </div>
          </div>

          <div class="setting-row">
            <div>
              <div class="setting-label">Gaming USB Input Zero-Sleep (D0) &amp; Silent HWiNFO64 SM2 Task</div>
              <div class="setting-hint">
                {{ (data.usbInputHygiene?.sleepEnabledCount || 0) === 0 ? 'All gaming Mice/Keyboards/Controllers locked to D0 zero-sleep' : `${data.usbInputHygiene.sleepEnabledCount} gaming USB interface(s) have Windows HID micro-sleep enabled` }}
                • HWiNFO64 UAC-Free Task: {{ data.usbInputHygiene?.hwInfoSilentTaskReady ? 'Ready' : 'Not registered' }}
              </div>
            </div>
            <div class="btn-row">
              <button
                class="btn btn-sm"
                :class="(data.usbInputHygiene?.sleepEnabledCount || 0) > 0 || !data.usbInputHygiene?.hwInfoSilentTaskReady ? 'btn-emerald' : 'btn-cyan'"
                :disabled="!!busyAction"
                @click="runOpt('fixUsbAndHwInfoAdmin', {}, 'USB Zero-Sleep & HWiNFO64 Task')"
                title="Locks Razer/Logitech/Xbox USB HID interfaces to D0 zero-sleep + configures silent UAC-free HWiNFO64 Shared Memory startup (1-time UAC)"
              >
                {{ (data.usbInputHygiene?.sleepEnabledCount || 0) > 0 || !data.usbInputHygiene?.hwInfoSilentTaskReady ? 'Apply Zero-Sleep & HWiNFO Task (UAC)' : 'Re-Verify (Active)' }}
              </button>
              <button v-if="data.usbInputHygiene?.hasBackup" class="btn btn-sm btn-amber" :disabled="!!busyAction" @click="runOpt('undoUsbInputSleep', {}, 'Undo USB Sleep')">Undo USB</button>
            </div>
          </div>

          <div v-if="adminCmdNotice" class="perf-admin-box">
            <div style="font-size:11.5px;color:var(--text-amber);font-weight:700;margin-bottom:4px;">Run as Administrator (then reboot):</div>
            <div style="display:flex;gap:8px;align-items:center;flex-wrap:wrap;">
              <code class="perf-cmd">{{ adminCmdNotice }}</code>
              <button class="btn btn-sm btn-cyan" @click="copyText(adminCmdNotice, 'Admin HAGS command copied.')">
                <BreezeIcon name="copy" :size="12" /> Copy Command
              </button>
            </div>
          </div>
        </div>

        <!-- Guided Safe OC & Stability Deck -->
        <div class="card accent-copper">
          <div class="card-title">
            <span>Guided Safe OC &amp; Stability Deck</span>
            <div class="btn-row">
              <span v-if="data.gpu?.rebar?.barMb > 0" class="badge" :class="data.gpu.rebar.active ? 'badge-emerald' : 'badge-amber'" :title="data.gpu.rebar.detail">
                {{ data.gpu.rebar.active ? `SAM/ReBAR: ${Math.round(data.gpu.rebar.barMb / 1024)} GB` : `SAM/ReBAR OFF (${data.gpu.rebar.barMb} MB BAR)` }}
              </span>
              <button
                v-if="data.gpu?.rebar?.barMb > 0 && !data.gpu.rebar.active"
                class="btn btn-sm btn-amber"
                title="Open guided UEFI BIOS checklist &amp; 1-click Reboot to UEFI Setup to unlock full 16 GB Resizable BAR / Smart Access Memory"
                @click="navigateToFeature({ tab: 'tab-doctor', subTab: 'doctor' })"
              >
                Enable SAM/ReBAR (UEFI)
              </button>
              <span class="badge" :class="data.gpu?.isAmd ? 'badge-copper' : 'badge-cyan'">
                {{ 'UCC preference · '+(data.gpu?.profile||'Unknown') }}
              </span>
            </div>
          </div>
          <div class="card-sub">
            {{ data.gpu?.isAmd
              ? 'Compare the saved preference with actual driver readings. Other adapters may support preferences only.'
              : 'Use MSI Afterburner or your vendor tuner for GPU OC/undervolt; CPU/RAM OC stays guided via BIOS & WHEA checks.' }}
          </div>

          <TuningHealthPanel @changed="loadOverview(true)" @health="tuningHealth=$event" />
          <div v-if="data.gpu?.isAmd" class="btn-row" style="margin-bottom:12px;">
            <button class="btn btn-sm btn-copper" :disabled="!!busyAction" @click="setGpuProfile('Tuned')">
              Tuned preference
            </button>
            <button class="btn btn-sm btn-emerald" :disabled="!!busyAction" @click="setGpuProfile('Quiet')">
              Quiet preference
            </button>
            <button class="btn btn-sm btn-amber" :disabled="!!busyAction" @click="setGpuProfile('Stock')">AMD Stock</button>
          </div>
          <div v-if="data.gpu?.isAmd && store.dash?.gpu?.driverGuard?.driverMismatch" style="margin-bottom:12px;padding:8px 10px;border-radius:8px;border:1px solid rgba(245,158,11,0.45);background:rgba(245,158,11,0.1);font-size:11.4px;">
            <div style="font-weight:600;margin-bottom:4px;">⚠ GPU Driver Changed — Auto-OC Paused</div>
            <div style="color:var(--text-muted);margin-bottom:6px;">
              Saved profile: <code>{{ store.dash.gpu.driverGuard.savedDriverVersion }}</code> • Live driver: <code>{{ store.dash.gpu.driverGuard.liveDriverVersion }}</code>
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-amber" :disabled="!!busyAction" @click="setGpuProfile('Stock')">Stay on Stock</button>
              <button class="btn btn-sm btn-cyan" :disabled="!!busyAction" @click="approveCurrentGpuDriver">Approve Current Driver</button>
            </div>
          </div>

          <div class="perf-subsection-title">BIOS &amp; Stability Checklist</div>
          <div class="perf-checklist">
            <div v-for="item in (data.biosChecklist || [])" :key="item.id" class="perf-check-row">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;">
                <strong style="font-size:12px;color:var(--text-main);">{{ item.label }}</strong>
                <span class="badge" :class="statusBadgeClass(item.status)">{{ statusLabel(item.status) }}</span>
              </div>
              <div style="font-size:11.2px;color:var(--text-muted);margin-top:2px;">{{ item.detail }}</div>
            </div>
          </div>

          <div v-if="data.stability?.events?.length" style="margin-top:10px;">
            <div class="perf-subsection-title" style="color:var(--text-rose);">Recent WHEA-Logger Events (Last 14 Days)</div>
            <div class="perf-whea-list">
              <div v-for="(ev, idx) in data.stability.events.slice(0, 6)" :key="idx" class="perf-whea-row">
                <div style="font-size:11px;color:var(--text-rose);font-weight:700;">{{ ev.time }} • Event ID {{ ev.id }}</div>
                <div style="font-size:11px;color:var(--text-muted);">{{ ev.message }}</div>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- NVIDIA GeForce RTX Health & Power Envelope Deck -->
      <div v-if="data.nvidia?.isNvidia" class="card accent-emerald" style="margin-bottom:13px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:8px;">
          <div>
            <div class="card-title" style="margin-bottom:2px;">
              <span>NVIDIA GeForce RTX Health &amp; Power Envelope</span>
              <span class="badge badge-emerald" style="margin-left:6px;">Driver {{ data.nvidia.driverVersion || 'Detected' }} • {{ data.nvidia.pState || 'Active' }}</span>
            </div>
            <div style="font-size:11.5px;color:var(--text-muted);">
              Live <code>nvidia-smi</code> telemetry: {{ data.nvidia.powerDrawW }}W draw / {{ data.nvidia.powerLimitW }}W limit (Default {{ data.nvidia.defaultLimitW }}W • Max {{ data.nvidia.maxLimitW }}W).
            </div>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-copper" :disabled="!!busyAction" @click="setGpuProfile('Tuned')">Tuned Max Power</button>
            <button class="btn btn-sm btn-emerald" :disabled="!!busyAction" @click="setGpuProfile('Quiet')">Quiet (-15% PL)</button>
            <button class="btn btn-sm btn-amber" :disabled="!!busyAction" @click="setGpuProfile('Stock')">NVIDIA Stock</button>
          </div>
        </div>
        <div class="perf-tool-grid" style="grid-template-columns:repeat(auto-fill, minmax(230px, 1fr));">
          <div v-for="nc in (data.nvidia.checklist || [])" :key="nc.label" class="perf-check-row">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
              <strong style="font-size:11.8px;color:var(--text-main);">{{ nc.label }}</strong>
              <span class="badge badge-emerald">{{ nc.recommended }}</span>
            </div>
            <div style="font-size:10.9px;color:var(--text-muted);margin-top:2px;">{{ nc.note }}</div>
          </div>
        </div>
      </div>

      <!-- Global AMD Adrenalin Baseline Health Check (Read-Only Driver Registry + GUI Checklist) -->
      <div v-if="data.adrenalin?.isAmd" class="card accent-copper" style="margin-bottom:13px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:8px;">
          <div>
            <div class="card-title" style="margin-bottom:2px;">
              <span>AMD Adrenalin Global Baseline Health Check</span>
              <span class="badge" :class="(data.adrenalin.warnCount || 0) > 0 ? 'badge-amber' : 'badge-emerald'" style="margin-left:6px;">
                {{ (data.adrenalin.warnCount || 0) > 0 ? `${data.adrenalin.warnCount} Review` : 'No flagged settings' }}
              </span>
            </div>
            <div style="font-size:11.5px;color:var(--text-muted);">
              Read-only inspection of <code>{{ data.adrenalin.adapter || 'AMD Radeon' }}</code> kernel &amp; UMD registry flags (HKLM Class\{{ data.adrenalin.regKey || '0000' }}). Never modifies <code>gmdb.blb</code>.
            </div>
          </div>
          <button class="btn btn-sm btn-emerald" @click="launchTool({ id: 'adrenalin', name: 'AMD Adrenalin' })">Open AMD Adrenalin</button>
        </div>

        <div class="perf-table-wrap" style="margin-bottom:10px;">
          <table class="perf-table">
            <thead>
              <tr>
                <th>Driver Setting</th>
                <th>Live Value</th>
                <th>Best Baseline</th>
                <th>Status</th>
                <th>Why</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="item in (data.adrenalin.items || [])" :key="item.id">
                <td style="font-weight:600;color:var(--text-main);white-space:nowrap;">{{ item.label }}</td>
                <td><code style="font-size:11px;color:var(--text-main);">{{ item.current }}</code></td>
                <td style="color:var(--text-muted);white-space:nowrap;">{{ item.recommended }}</td>
                <td>
                  <span class="badge" :class="item.status === 'ok' ? 'badge-emerald' : 'badge-amber'">
                    {{ item.status === 'ok' ? 'Optimal' : 'Review' }}
                  </span>
                </td>
                <td style="color:var(--text-muted);font-size:11.2px;">{{ item.note }}</td>
              </tr>
            </tbody>
          </table>
        </div>

        <div class="perf-subsection-title">Verify Inside AMD Adrenalin GUI (Stored in gmdb.blb — Not Exposed to Registry)</div>
        <div class="perf-tool-grid" style="grid-template-columns:repeat(auto-fill, minmax(230px, 1fr));">
          <div v-for="gc in (data.adrenalin.guiChecklist || [])" :key="gc.label" class="perf-check-row">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
              <strong style="font-size:11.8px;color:var(--text-main);">{{ gc.label }}</strong>
              <span class="badge badge-cyan">{{ gc.recommended }}</span>
            </div>
            <div style="font-size:10.9px;color:var(--text-muted);margin-top:2px;">{{ gc.note }}</div>
          </div>
        </div>
      </div>

      <!-- v7.77 Flagship: Toggleable OLED Overlay & Per-Game Performance Analyzer -->
      <div class="card accent-cyan" style="margin-bottom:13px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:10px;">
          <div>
            <div class="card-title" style="margin-bottom:2px;">
              <span>In-Game Overlay &amp; Per-Game Performance Analyzer</span>
              <span v-if="ovLive.adlConnected" class="badge badge-emerald" style="margin-left:6px;" title="Direct AMD ADL2 Overdrive 8 + Windows PDH VRAM sensors streaming live without HWiNFO64">
                ADL2 Silicon Live
              </span>
              <span class="badge" :class="ovLive.rtssConnected ? 'badge-emerald' : 'badge-amber'" style="margin-left:5px;">
                {{ ovLive.rtssConnected ? 'RTSS connected' : 'RTSS unavailable' }}
              </span>
              <span class="badge" :class="ovLive.hwInfoConnected ? 'badge-emerald' : 'badge-cyan'" style="margin-left:5px;" title="Optional: Open HWiNFO64 Shared Memory only when you also want CPU Tctl/Tdie &amp; +12V rail readings">
                {{ ovLive.hwInfoConnected ? 'HWiNFO64 Live' : 'SM2 Optional' }}
              </span>
              <span class="badge badge-cyan" style="margin-left:5px;">
                {{ ovStats.summary?.totalGames || 0 }} {{ (ovStats.summary?.totalGames || 0) === 1 ? 'Game' : 'Games' }}
              </span>
            </div>
            <div style="font-size:11.4px;color:var(--text-muted);">
              Toggle the click-through HUD with <code>Ctrl+Alt+O</code>. Cycle the global layout with <code>Ctrl+Alt+Shift+O</code>. Frame measurements pause when the game loses focus.
            </div>
          </div>
          <div class="btn-row">
            <button
              class="btn btn-sm"
              :class="ovCfg.enabled ? 'btn-emerald' : 'btn-cyan'"
              :disabled="ovBusy"
              @click="toggleOverlayMain()"
            >
              <BreezeIcon :name="ovCfg.enabled ? 'check' : 'eye'" :size="13" />
              {{ ovCfg.enabled ? 'Overlay ON (Ctrl+Alt+O)' : 'Overlay OFF (Ctrl+Alt+O)' }}
            </button>
            <button
              v-if="!ovLive.hwInfoConnected"
              class="btn btn-sm btn-copper"
              @click="launchTool({ id: 'hwinfo', name: 'HWiNFO64' })"
              title="Optional: Launch HWiNFO64 if you also want CPU Tctl/Tdie &amp; +12V motherboard rail sensors"
            >
              <BreezeIcon name="cpu" :size="13" /> Optional HWiNFO64
            </button>
            <button class="btn btn-sm btn-copper" @click="openAutoDiagnose('', 'System-Wide Check')">
              <BreezeIcon name="zap" :size="13" /> Run Auto-Diagnostics
            </button>
            <button class="btn btn-sm btn-cyan" :disabled="ovImporting" @click="importCapFrameXToAnalyzer">
              <BreezeIcon name="download" :size="13" /> {{ ovImporting ? 'Importing…' : 'Import CapFrameX' }}
            </button>
            <button class="btn btn-sm btn-cyan" @click="loadOverlayStatus(); loadGameStats();">
              <BreezeIcon name="refresh" :size="13" /> Refresh Stats
            </button>
            <button
              v-if="sortedOvGames.length"
              class="btn btn-sm btn-amber"
              @click="clearOvGameStats()"
            >
              Clear Stats
            </button>
          </div>
        </div>

        <!-- Overlay Layout & Mirror Controls -->
        <div class="perf-check-row" style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:10px;margin-bottom:10px;">
          <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
            <span style="font-size:11.2px;font-weight:700;color:var(--text-muted);">Mode:</span>
            <button
              v-for="m in ['Full', 'Compact', 'Minimal']"
              :key="m"
              class="btn btn-sm btn-emerald"
              :class="ovCfg.mode === m ? 'tab-active' : 'tab-idle'"
              :disabled="ovBusy"
              @click="updateOverlayCfg({ mode: m })"
            >{{ m }}</button>

            <span style="font-size:11.2px;font-weight:700;color:var(--text-muted);margin-left:8px;">Corner:</span>
            <select class="select" style="padding:3px 6px;font-size:11.2px;" :value="ovCfg.corner" @change="updateOverlayCfg({ corner: $event.target.value })">
              <option value="top-left">Top-Left</option>
              <option value="top-right">Top-Right</option>
              <option value="bottom-left">Bottom-Left</option>
              <option value="bottom-right">Bottom-Right</option>
            </select>

            <label style="display:inline-flex;align-items:center;gap:5px;font-size:11.2px;color:var(--text-muted);margin-left:8px;">
              Opacity {{ ovCfg.opacityPct }}%
              <input type="range" min="40" max="98" :value="ovCfg.opacityPct" style="width:70px;" @change="updateOverlayCfg({ opacityPct: Number($event.target.value) })" />
            </label>

            <label style="display:inline-flex;align-items:center;gap:5px;font-size:11.2px;color:var(--text-muted);margin-left:6px;">
              Scale {{ ovCfg.scalePct }}%
              <input type="range" min="80" max="150" step="5" :value="ovCfg.scalePct" style="width:66px;" @change="updateOverlayCfg({ scalePct: Number($event.target.value) })" />
            </label>

            <label style="display:inline-flex;align-items:center;gap:5px;font-size:11.2px;color:var(--text-muted);margin-left:6px;" title="OSD &amp; telemetry poll interval (250–2000 ms)">
              Poll {{ ovCfg.pollMs || 500 }}ms
              <input type="range" min="250" max="2000" step="50" :value="ovCfg.pollMs || 500" style="width:70px;" @change="updateOverlayCfg({ pollMs: Number($event.target.value) })" />
            </label>
          </div>

          <div style="display:flex;align-items:center;gap:12px;flex-wrap:wrap;font-size:11.3px;color:var(--text-main);">
            <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
              <input type="checkbox" :checked="ovCfg.rtssMirror" @change="updateOverlayCfg({ rtssMirror: $event.target.checked })" />
              Use RTSS in supported games
            </label>
            <label v-if="ovCfg.rtssMirror" title="With this off, UCC hides the desktop HUD while writing the active game’s RTSS overlay. Disable RTSS above if its own OSD is hidden.">
              <input type="checkbox" :checked="!!ovCfg.showBothOverlays" @change="updateOverlayCfg({showBothOverlays:$event.target.checked})" />
              Show both overlays
            </label>
            <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
              <input type="checkbox" :checked="ovCfg.showSparkline" @change="updateOverlayCfg({ showSparkline: $event.target.checked })" />
              Frame-Time Graph
            </label>
            <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
              <input type="checkbox" :checked="ovCfg.showSensors" @change="updateOverlayCfg({ showSensors: $event.target.checked })" />
              HW Sensor Strip
            </label>
            <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
              <input type="checkbox" :checked="ovCfg.autoRecordGames" @change="updateOverlayCfg({ autoRecordGames: $event.target.checked })" />
              Auto-Record Games
            </label>
            <label><input id="ucc-pm-fallback" :ref="focusRecorderIfRequested" type="checkbox" :checked="ovCfg.presentMonFallback !== false" @change="updateOverlayCfg({presentMonFallback:$event.target.checked})"> PresentMon fallback</label>
            <label title="Controls the overlay warning and the latest game assessment. Leaves the driver and fan settings unchanged.">GPU hotspot warning (70–98 °C) <input class="select" type="number" min="70" max="98" :value="ovCfg.hotspotWarningC ?? 98" @change="updateOverlayCfg({hotspotWarningC:Math.round(Number($event.target.value)||98)})"></label>
            <label>Stutter floor (ms) <input class="select" type="number" min="8" max="250" :value="ovCfg.stutterFloorMs ?? 22" @change="updateOverlayCfg({stutterFloorMs:Number($event.target.value)})"></label>
            <label>Frame time multiplier <input class="select" type="number" min="1.1" max="10" step=".1" :value="ovCfg.stutterMultiplier ?? 2.2" @change="updateOverlayCfg({stutterMultiplier:Number($event.target.value)})"></label>
            <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
              <input type="checkbox" :checked="ovCfg.enableAlerts !== false" @change="updateOverlayCfg({ enableAlerts: $event.target.checked })" />
              Alerts (HUD)
            </label>
            <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
              <input type="checkbox" :checked="!!ovCfg.alertSound" @change="updateOverlayCfg({ alertSound: $event.target.checked })" />
              Alert Beep
            </label>
            <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;" title="Automatically starts HWiNFO64 when you turn the overlay ON (if not already running). Free HWiNFO64 may require re-checking Shared Memory [12h limit] after 12 hours.">
              <input type="checkbox" :checked="ovCfg.autoLaunchHwInfo !== false" @change="updateOverlayCfg({ autoLaunchHwInfo: $event.target.checked })" />
              Auto-Open HWiNFO64
            </label>
          </div>
        </div>

        <div v-if="ovStatus?.settingsSaved===false" class="perf-admin-box" role="alert">Settings changed in memory. Saving failed. Check folder access before restarting.</div>
        <details class="hud-editor">
          <summary>HUD appearance and game layouts · {{ hudMode }} · {{ Object.keys(ovCfg.gameModes || {}).length }} game overrides</summary>
          <fieldset :disabled="ovBusy || !ovStatus?.config">
            <legend>Layout and visibility</legend>
            <div class="hud-fields">
              <label v-for="[key,label] in hudSections" :key="key">
                <input type="checkbox" :checked="ovCfg[key]!==false" @change="updateOverlayCfg({[key]:$event.target.checked})"> {{label}}
              </label>
            </div>
            <div class="hud-fields">
              <label v-if="hudLayoutKey">
                {{ ovLive.isGameActive?'Foreground game':'Last foreground game' }} · {{ovLive.hudGameName}}
                <select class="select" :value="ovCfg.gameModes?.[hudLayoutKey] || ''" @change="saveGameHud($event.target.value)">
                  <option value="">Use global layout</option>
                  <option v-for="mode in ['Full','Compact','Minimal','Off']" :key="mode">{{mode}}</option>
                </select>
              </label>
              <span v-else>Play a game, then return here to choose its layout.</span>
            </div>
            <p>Game layouts follow the executable path. Off hides the HUD for that game and leaves recording unchanged. The global overlay switch takes priority.</p>
            <p>Full includes the graph and top processes. Compact keeps the main metrics. Minimal omits session averages and memory. Hardware rows require the sensor strip.</p>
          </fieldset>
          <fieldset :disabled="ovBusy || !ovStatus?.config">
            <legend>Colours and warning thresholds</legend>
            <div class="hud-fields">
              <label v-for="[key,label,fallback] in hudColors" :key="key">
                <input type="color" :value="ovCfg[key] || fallback" @change="updateOverlayCfg({[key]:$event.target.value})"> {{label}}
              </label>
              <button class="btn btn-sm" @click="updateOverlayCfg(Object.fromEntries(hudColors.map(([key,,value])=>[key,value])))">Reset colours</button>
            </div>
            <div class="hud-fields">
              <label v-for="[key,label,min,max,fallback] in hudNumbers" :key="key">
                {{label}} <input type="number" class="select" :min="min" :max="max" :value="ovCfg[key] ?? fallback"
                  @change="updateOverlayCfg({[key]:Math.max(min,Math.min(max,Math.round(Number($event.target.value || fallback))))})">
              </label>
            </div>
            <p>FPS below the chosen value changes colour. The spike alert counts recent frames above both the time floor and the average times the multiplier. Thermal alerts do not change fan or driver settings.</p>
            <p>The native HUD follows the foreground game’s monitor. RTSS controls the position, size and background of mirrored text. A written RTSS slot cannot confirm visibility in game.</p>
            <div class="hud-sample" :style="{background:ovCfg.panelColor || '#070A10',color:ovCfg.textColor || '#EEF2F6',borderColor:ovCfg.accentColor || '#3DAEE9'}">
              <strong :style="{color:ovCfg.accentColor || '#3DAEE9'}">Colour preview</strong>
              <span>{{hudStatus}}</span>
              <span :style="{color:ovCfg.warningColor || '#FFB341'}">Warning</span>
            </div>
          </fieldset>
        </details>
        <div v-if="ovLive.activeAlert" class="perf-admin-box" style="margin-top:0;margin-bottom:10px;" :style="ovLive.activeAlertLevel === 'critical' ? 'border-color:var(--crimson);background:var(--crimson-dim);' : ''">
          <strong style="font-size:11.6px;" :style="{ color: ovLive.activeAlertLevel === 'critical' ? 'var(--text-rose)' : 'var(--text-amber)' }">
            Live Alert: {{ ovLive.activeAlert }}
          </strong>
        </div>

        <!-- Live Overlay Readout Strip (Native ADL2 + PDH VRAM + Win32 CPU/RAM + RTSS) -->
        <div class="ov-live-grid" style="margin-bottom:10px;">
          <div class="hw-strip-tile">
            <div class="hw-strip-head"><span>Active App</span><span class="badge" :class="ovLive.isGameActive ? 'badge-emerald' : 'badge-cyan'">{{ ovLive.activeApi || (ovLive.isGameActive ? '3D' : 'Desktop') }}</span></div>
            <div class="hw-strip-val" style="font-size:13.5px;overflow-wrap:anywhere;">{{ ovLive.isGameActive ? ovLive.activeApp : (ovLive.backgroundGame || 'Desktop') }}</div>
            <div class="hw-strip-sub">{{hudStatus}}</div>
            <div class="hw-strip-sub">{{ hudRoute }} · {{ovLive.displayLabel || 'Display'}}</div>
          </div>
          <div class="hw-strip-tile">
            <div class="hw-strip-head">
              <span>{{ ovLive.isGameActive ? 'Live FPS' : 'CPU &amp; GPU Load' }}</span>
              <span>{{ ovLive.isGameActive ? `${ovLive.sessionFrames || 0}f` : 'WHEA '+(ovLive.wheaErrors ?? '—') }}</span>
            </div>
            <div v-if="ovLive.isGameActive" class="hw-strip-val" :style="{color:ovLive.liveFps>0 && ovLive.liveFps<(ovCfg.warningFps ?? 60)?'var(--text-amber)':'var(--text-emerald)'}">{{ hudFrame(ovLive.liveFps) }}</div>
            <div v-else class="hw-strip-val" style="font-size:14px;color:var(--text-emerald);">
              CPU {{ ovLive.sysCpuPct?.toFixed(0) ?? '—' }}% • GPU {{ ovLive.gpuUtil != null ? `${ovLive.gpuUtil.toFixed(0)}%` : '—' }}
            </div>
            <div class="hw-strip-sub">
              <template v-if="hudRecorded">AVG {{ hudFrame(ovLive.avgFps) }} • Max {{ hudFrame(ovLive.maxFps) }}</template>
              <template v-else>{{ovLive.isGameActive ? 'No recorded frames' : ovLive.rtssConnected ? 'RTSS connected' : 'RTSS offline'}}</template>
            </div>
          </div>
          <div class="hw-strip-tile">
            <div class="hw-strip-head">
              <span>{{ ovLive.isGameActive ? '1% / 0.1% Low' : 'System RAM' }}</span>
              <span>{{ ovLive.isGameActive ? 'Min '+hudFrame(ovLive.minFps) : `${(ovLive.sysRamPct ?? 0).toFixed(0)}%` }}</span>
            </div>
            <div v-if="ovLive.isGameActive" class="hw-strip-val" :style="{ color: (ovLive.avgFps > 0 && ovLive.low1Fps < ovLive.avgFps * 0.65) ? 'var(--text-amber)' : 'var(--text-main)' }">
              {{ hudFrame(ovLive.low1Fps) }} / {{ hudFrame(ovLive.low01Fps) }}
            </div>
            <div v-else class="hw-strip-val" style="font-size:13.8px;">
              {{ ovLive.sysRamUsedGb?.toFixed(1) ?? '—' }} / {{ (ovLive.sysRamTotalGb || data.ram?.totalGb)?.toFixed(1) ?? '—' }} GB
            </div>
            <div class="hw-strip-sub">
              <template v-if="ovLive.isGameActive">Frame {{ hudFrame(ovLive.frameMs) }} ms • P99 {{ hudFrame(ovLive.p99Ms) }} ms</template>
              <template v-else>1% / 0.1% Lows activate in 3D</template>
            </div>
          </div>
          <div class="hw-strip-tile">
            <div class="hw-strip-head"><span>Stutters</span><span v-if="hudRecorded" class="badge">{{ ovLive.stuttersPerMin }}/min</span></div>
            <div class="hw-strip-val">{{ hudRecorded ? ovLive.stutters : '—' }}</div>
            <div class="hw-strip-sub">{{hudRecorded ? 'Captured over '+ovLive.measuredSeconds+' s' : 'No recorded frames'}}</div>
          </div>
          <div class="hw-strip-tile">
            <div class="hw-strip-head">
              <span>{{ ovLive.adlConnected ? 'GPU edge' : 'GPU temperature' }} / Hotspot</span>
              <span title="AMD ASIC reports GPU chip power. Total board and wall power use different measurements.">{{ ovLive.gpuPowerSource || '' }} {{ ovLive.gpuPower != null ? `${ovLive.gpuPower.toFixed(0)} W` : '—' }}</span>
            </div>
            <div class="hw-strip-val" style="font-size:13.5px;">
              {{ ovLive.gpuTemp != null ? `${ovLive.gpuTemp.toFixed(0)}°C` : '—' }} /
              <span :style="{ color: (ovLive.gpuHotSpot || 0) >= (ovCfg.hotspotWarningC ?? 98) ? 'var(--text-rose)' : 'var(--text-main)' }">
                {{ ovLive.gpuHotSpot != null ? `${ovLive.gpuHotSpot.toFixed(0)}°C` : '—' }}
              </span>
              <template v-if="ovLive.gpuMemTemp != null"> • Mem {{ ovLive.gpuMemTemp.toFixed(0) }}°</template>
            </div>
            <div class="hw-strip-sub">
              Core {{ ovLive.gpuClock != null ? `${ovLive.gpuClock.toFixed(0)} MHz` : '—' }}
              <template v-if="ovLive.gpuFanRpm != null"> • Fan {{ ovLive.gpuFanRpm.toFixed(0) }} RPM</template>
              <template v-else-if="ovLive.cpuTemp != null"> • CPU {{ ovLive.cpuTemp.toFixed(0) }}°C</template>
            </div>
          </div>
          <div class="hw-strip-tile">
            <div class="hw-strip-head">
              <span>Dedicated VRAM</span>
              <span>{{ ovLive.pcieGen && ovLive.pcieLanes ? 'PCIe '+ovLive.pcieGen+'×'+ovLive.pcieLanes : '—' }}</span>
            </div>
            <div class="hw-strip-val" style="font-size:13.8px;" :style="{ color: ovLive.vramTotalGb > 0 && (ovLive.vramUsedGb / ovLive.vramTotalGb) > 0.88 ? 'var(--text-amber)' : 'var(--text-cyan)' }">
              {{ ovLive.vramTotalGb>0 ? ovLive.vramUsedGb?.toFixed(2)+' / '+ovLive.vramTotalGb.toFixed(1)+' GB' : '—' }}
            </div>
            <div class="hw-strip-sub">
              VRAM {{ ovLive.gpuMemClockMhz != null ? `${ovLive.gpuMemClockMhz.toFixed(0)} MHz` : '—' }} • Shared {{ ovLive.vramSharedMb?.toFixed(0) ?? '—' }} MB
            </div>
          </div>
        </div>

        <!-- Live Background VRAM & RAM Resource Guard Strip -->
        <div v-if="parsedVramStealers.length || parsedRamStealers.length || ovLive.hasHybridIgpu" class="perf-check-row" style="margin-bottom:12px;display:flex;flex-wrap:wrap;gap:10px;align-items:center;justify-content:space-between;">
          <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;font-size:11.3px;">
            <strong style="color:var(--text-cyan);">Top VRAM Holders:</strong>
            <span v-if="!parsedVramStealers.length" style="color:var(--text-muted);">None &gt; 25 MB on dGPU</span>
            <span v-for="st in parsedVramStealers" :key="'v-'+st.raw" class="badge badge-cyan" style="display:inline-flex;align-items:center;gap:5px;">
              <span>{{ st.name }} <strong>{{ st.mem }}</strong></span>
              <button
                v-if="st.isRazer"
                class="btn btn-sm btn-amber"
                style="padding:0 5px;font-size:10px;line-height:1.35;"
                :disabled="!!busyAction"
                title="Reclaim ~2.2 GB from RazerExperienceService DirectML background worker (mouse/keyboard DPI stays active)"
                @click="offloadBgVram(true)"
              >Free VRAM</button>
              <button
                v-else-if="st.closable"
                class="btn btn-sm btn-amber"
                style="padding:0 5px;font-size:10px;line-height:1.35;"
                :disabled="!!busyAction"
                title="Politely close window to free GPU VRAM before gaming"
                @click="closeStealerApp(st.name)"
              >Close</button>
            </span>
            <span
              v-if="ovLive.hasHybridIgpu"
              class="badge badge-teal"
              :title="`Secondary integrated GPU (${ovLive.igpuName || 'iGPU'}) carrying offloaded background helpers so 100% of dGPU VRAM stays ready for 4K games & 26B local AI`"
            >
              iGPU: {{ Math.round(ovLive.igpuUsedMb || 0) }} MB ({{ ovLive.igpuOffloadedCount || data.vramOffload?.pinnedCount || 0 }} pinned)
            </span>
            <button
              v-if="ovLive.hasHybridIgpu || (data.vramOffload?.candidateCount || 0) > 0"
              class="btn btn-sm btn-emerald"
              style="padding:1px 7px;font-size:10.5px;"
              :disabled="!!busyAction"
              title="Pin Razer Synapse, Discord, Spotify, Qobuz &amp; launcher helpers to your CPU iGPU (reversible with 1-click Undo)"
              @click="offloadBgVram(false)"
            >Offload Helpers to iGPU</button>
            <button
              v-if="data.vramOffload?.hasBackup"
              class="btn btn-sm btn-amber"
              style="padding:1px 7px;font-size:10.5px;"
              :disabled="!!busyAction"
              title="Restore all background helper GPU preferences back to Windows Default"
              @click="undoBgVramOffload"
            >Undo All Offload</button>
            <span v-if="(data.vramOffload?.apps || []).length" style="display:inline-flex;gap:4px;flex-wrap:wrap;align-items:center;">
              <button
                v-for="va in (data.vramOffload.apps || []).slice(0, 8)"
                :key="va.exePath || va.label"
                class="btn btn-sm"
                :class="va.offloadedToIgpu ? 'btn-teal' : 'btn-cyan'"
                style="padding:1px 6px;font-size:10px;"
                :disabled="!!busyAction"
                :title="va.offloadedToIgpu ? `Click to unpin ${va.label} from iGPU individually` : `Click to pin ${va.label} to iGPU individually`"
                @click="api('/api/perf/vram-offload', { exePath: va.exePath, pinToIgpu: !va.offloadedToIgpu }).then(r => { notify(r?.message, !r?.ok); if (r?.status) data.vramOffload = r.status; })"
              >
                {{ va.offloadedToIgpu ? '✓' : '+' }} {{ va.label }}
              </button>
            </span>
          </div>
          <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;font-size:11.3px;">
            <strong style="color:var(--text-emerald);">Top RAM Holders:</strong>
            <span v-for="st in parsedRamStealers" :key="'r-'+st.raw" class="badge badge-emerald" style="display:inline-flex;align-items:center;gap:5px;">
              <span>{{ st.name }} <strong>{{ st.mem }}</strong></span>
              <button
                v-if="st.closable"
                class="btn btn-sm btn-amber"
                style="padding:0 5px;font-size:10px;line-height:1.35;"
                :disabled="!!busyAction"
                title="Politely close window to free RAM and stop background CPU jitter"
                @click="closeStealerApp(st.name)"
              >Close</button>
            </span>
          </div>
        </div>

        <!-- Per-Game Leaderboard & Stutter Diagnostics -->
        <p v-if="ovLive?.captureState">Recorder · {{ovLive.captureState}} · {{ovLive.sessionFrames || 0}} frames · {{ovLive.measuredSeconds || 0}} s captured</p>
        <details style="margin-bottom:10px">
          <summary>How to read these measurements</summary>
          <p>New sessions include all valid frame intervals, including loads. A stutter exceeds both the time floor and the average frame time multiplied by your setting. Changes start with the next session. Save requires at least 15 seconds, 90 frames and two seconds of frame data.</p>
          <p>The table averages retained sessions. Expand a title below for individual results. Earlier captures may cover only the end of a session. A configured cap can differ from the measured rate.</p>
        </details>
        <div id="perf-per-game-fps-analyzer" style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;scroll-margin-top:16px;">
          <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
            <span class="perf-subsection-title" style="margin:0;">Per-Game Statistics &amp; Stutter Diagnostics</span>
            <span class="badge badge-emerald">Smooth {{ ovStats.summary?.smooth || 0 }}</span>
            <span class="badge badge-amber">Minor Dips {{ ovStats.summary?.minor || 0 }}</span>
            <span class="badge badge-rose">Problematic {{ ovStats.summary?.problematic || 0 }}</span>
          </div>
          <select class="select" style="padding:3px 7px;font-size:11.2px;" v-model="ovSort">
            <option value="worst">Sort: Worst Score First</option>
            <option value="low1">Sort: Lowest 1% Low</option>
            <option value="stutters">Sort: Most Stutters/min</option>
            <option value="avg">Sort: Highest AVG FPS</option>
            <option value="recent">Sort: Most Recent</option>
          </select>
        </div>

        <div v-if="sortedOvGames.length" class="perf-table-wrap" style="max-height:360px;overflow-y:auto;">
          <table class="perf-table">
            <thead>
              <tr>
                <th>Game</th>
                <th>AVG</th>
                <th>1% Low</th>
                <th>0.1% Low</th>
                <th>ms / P99</th>
                <th>Stutters/m</th>
                <th>Peaks (CPU/HS/Mem)</th>
                <th>Score &amp; Tier</th>
                <th>Diagnostics &amp; Actions</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="g in sortedOvGames" :key="g.exeName">
                <td>
                  <div style="font-weight:700;color:var(--text-main);font-size:12px;display:flex;align-items:center;gap:5px;flex-wrap:wrap;">
                    <span>{{ g.gameName }}</span>
                    <details v-if="g.recentSessions?.length" @click.stop style="white-space:normal;min-width:145px">
                      <summary>Recent captures</summary>
                      <div v-for="run in g.recentSessions" :key="run.sessionId || run.date" style="padding:6px 0">
                        <b>{{run.date}} · {{run.captureBackend || run.source}}</b><br>
                        {{run.avgFps}} FPS · 1% {{run.low1Fps}} · 0.1% {{run.low01Fps}}<br>
                        {{run.avgFrameMs}} ms · P99 {{run.p99Ms}} ms · {{run.stutters}} stutters<br>
                        {{run.frames}} frames · {{run.sampleSeconds || '—'}} / {{run.durationSec}} s<br>
                        {{run.outputMode || 'Display unknown'}} · {{run.scheduling || '—'}}<br>
                        {{run.frameScope || 'Imported or earlier capture'}}
                      </div>
                    </details>
                    <span v-if="g.hasRtssVrrCap" class="badge badge-emerald" style="font-size:9.8px;padding:1px 5px;" :title="`Configured RTSS cap ${g.rtssCapSummary}`">
                      RTSS · {{ g.rtssCapSummary }}
                    </span>
                  </div>
                  <div style="font-size:10.5px;color:var(--text-muted);">
                    {{ g.exeName }} • {{ g.api || '3D' }} • {{ g.awaitingPostFixRun ? 'Baseline Archived (Play to Verify)' : `${g.totalSessions} run(s)` }}
                  </div>
                </td>
                <td style="font-weight:700;color:var(--text-main);white-space:nowrap;">{{ g.awaitingPostFixRun ? '—' : g.avgFps }}</td>
                <td style="font-weight:600;white-space:nowrap;" :style="{ color: !g.awaitingPostFixRun && g.avgFps > 0 && g.low1Fps < g.avgFps * 0.65 ? 'var(--text-amber)' : 'var(--text-emerald)' }">{{ g.awaitingPostFixRun ? '—' : g.low1Fps }}</td>
                <td style="color:var(--text-muted);white-space:nowrap;">{{ g.awaitingPostFixRun ? '—' : g.low01Fps }}</td>
                <td style="color:var(--text-muted);white-space:nowrap;">{{ g.awaitingPostFixRun ? '—' : `${g.avgFrameMs} / ${g.p99Ms}` }}</td>
                <td style="white-space:nowrap;" :style="{ color: g.stuttersPerMin >= 4 ? 'var(--text-rose)' : 'var(--text-main)' }">{{ g.awaitingPostFixRun ? '—' : g.stuttersPerMin }}</td>
                <td style="color:var(--text-muted);white-space:nowrap;font-size:11px;">
                  {{ g.peakCpuTemp > 0 ? `${g.peakCpuTemp}°` : '—' }} /
                  {{ g.peakGpuHotSpot > 0 ? `${g.peakGpuHotSpot}°` : '—' }} /
                  {{ g.peakGpuMemTemp > 0 ? `${g.peakGpuMemTemp}°` : '—' }}
                </td>
                <td style="white-space:nowrap;">
                  <div style="font-weight:700;font-size:12px;color:var(--text-main);">
                    {{ g.awaitingPostFixRun ? 'Ready ✓' : `${g.consistencyScore}/100` }}
                  </div>
                  <span class="badge" :class="ovTierBadge(g.tier)">{{ g.tier }}</span>
                  <div v-if="g.archivedBaselineScore != null" style="font-size:10px;color:var(--text-cyan);margin-top:3px;">
                    Before: {{ g.archivedBaselineScore }}/100
                    <strong v-if="g.scoreDeltaVsBaseline != null" :style="{ color: g.scoreDeltaVsBaseline >= 0 ? 'var(--text-emerald)' : 'var(--text-rose)' }">
                      ({{ g.scoreDeltaVsBaseline >= 0 ? '+' : '' }}{{ g.scoreDeltaVsBaseline }})
                    </strong>
                  </div>
                </td>
                <td style="min-width:265px;">
                  <div style="display:flex;align-items:center;gap:5px;flex-wrap:wrap;margin-bottom:3px;">
                    <span v-if="g.bottleneck" class="badge" :class="g.bottleneck.includes('Thermal') ? 'badge-rose' : (g.bottleneck.includes('CPU') || g.bottleneck.includes('Dips') ? 'badge-amber' : 'badge-cyan')">{{ g.bottleneck }}</span>
                    <span v-if="g.fixAppliedAfterLastRun" class="badge badge-teal" title="Fixes were applied after these older runs were recorded">
                      Fixes Applied After Old Runs
                    </span>
                  </div>
                  <div v-for="(iss, ii) in (g.issues || [])" :key="'i'+ii" style="font-size:10.9px;color:var(--text-rose);line-height:1.3;">• {{ iss }}</div>
                  <div v-for="(rec, ri) in (g.recommendations || [])" :key="'r'+ri" style="font-size:10.8px;line-height:1.3;" :style="{ color: String(rec).startsWith('✓') ? 'var(--text-emerald)' : 'var(--text-muted)' }">→ {{ rec }}</div>
                  <div class="btn-row" style="margin-top:5px;flex-wrap:wrap;gap:5px;">
                    <button
                      v-if="!g.hasRtssVrrCap && !g.awaitingPostFixRun"
                      class="btn btn-sm btn-emerald"
                      :disabled="!!gameQuickFixBusy"
                      title="Review the 230 / 460 / 116 FPS template and archive the previous baseline if saved"
                      @click="quickFixSingleGame(g)"
                    >
                      <BreezeIcon name="zap" :size="11" /> {{ gameQuickFixBusy === `fix-${g.exeName}` ? 'Fixing…' : 'Review FPS limits' }}
                    </button>
                    <button
                      v-else-if="!g.awaitingPostFixRun && (g.fixAppliedAfterLastRun || g.consistencyScore < 80)"
                      class="btn btn-sm btn-teal"
                      :disabled="!!gameQuickFixBusy"
                      title="Archives these older pre-fix sessions into Before/After history so your next match scores cleanly without old uncapped runs dragging it down"
                      @click="archivePreFixGameBaseline(g)"
                    >
                      {{ gameQuickFixBusy === `arch-${g.exeName}` ? 'Archiving…' : 'Reset Pre-Fix Score' }}
                    </button>
                    <button class="btn btn-sm btn-copper" @click="openAutoDiagnose(g.exeName, g.gameName)">Auto-Diagnose &amp; Fix</button>
                    <button
                      v-if="data.gpu?.isAmd && g.peakGpuHotSpot >= 96"
                      class="btn btn-sm btn-amber"
                      :disabled="!!busyAction"
                      title="Shown only because GPU Hot Spot exceeded 96°C during this game"
                      @click="setGpuProfile('Quiet')"
                    >Thermal Quiet</button>
                    <button class="btn btn-sm btn-rose" @click="clearOvGameStats(g.exeName)">Remove</button>
                  </div>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
        <div v-else class="perf-hint-strip" style="color:var(--text-muted);">
          No games recorded yet. Play any game with <strong>Auto-Record Games</strong> ON (uses live RTSS + HWiNFO64 sensors), or click <strong>Import CapFrameX</strong> to import existing captures right away.
        </div>
      </div>

      <!-- Row 2: OC & Monitoring Tools Grid with In-App Install & Install All Missing -->
      <div class="grid-2" style="margin-bottom:13px;">
        <!-- Live HWiNFO64 Shared-Memory Sensors Bridge -->
        <div class="card accent-cyan cockpit-only">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
            <div>
              <div class="card-title" style="margin-bottom:2px;">
                <span>Live HWiNFO64 Sensors Bridge</span>
                <span
                  class="badge hw-tip-target"
                  :class="hwinfo?.available ? 'badge-emerald' : 'badge-amber'"
                  style="margin-left:6px;cursor:help;"
                  @mouseenter="showHwTip($event, hwinfo?.available
                    ? { title: 'HWiNFO64 SM2 Connected', desc: `Streaming ${hwinfo.totalSensors} live sensors across ${hwinfo.sensorGroups || 0} hardware groups from read-only shared memory.`, range: 'HWiNFO64 Free stays active 12h per session', status: 'Live', statusClass: 'badge-emerald' }
                    : { title: 'HWiNFO64 SM2 Off', desc: 'Shared memory mapping Global\\HWiNFO_SENS_SM2 is not open yet.', range: 'Open HWiNFO64 (Sensors-only) & enable Shared Memory Support', status: 'Offline', statusClass: 'badge-amber' })"
                  @mousemove="moveHwTip($event)"
                  @mouseleave="hideHwTip"
                >
                  {{ hwinfo?.available ? `Live (${hwinfo.totalSensors})` : 'SM2 Off' }}
                </span>
              </div>
              <div style="font-size:11.2px;color:var(--text-muted);">
                Reads <code>Global\HWiNFO_SENS_SM2</code> directly — hover any tile, limit, or sensor row for details.
              </div>
            </div>
            <div class="btn-row">
              <button
                class="btn btn-sm"
                data-custom-tip="true"
                :class="hwinfoAuto ? 'btn-emerald' : 'btn-cyan'"
                @click="toggleHwInfoAuto"
                @mouseenter="showHwTip($event, { title: 'Auto-Poll (2.5s)', desc: 'Continuously refreshes all live HWiNFO64 sensors every 2.5 seconds.', range: 'Negligible CPU load (read-only memory read)', status: hwinfoAuto ? 'ON' : 'OFF', statusClass: hwinfoAuto ? 'badge-emerald' : 'badge-cyan' })"
                @mousemove="moveHwTip($event)"
                @mouseleave="hideHwTip"
              >
                {{ hwinfoAuto ? 'Auto 2.5s ON' : 'Auto-Poll' }}
              </button>
              <button
                class="btn btn-sm btn-copper"
                data-custom-tip="true"
                @click="loadHwInfoSensors"
                @mouseenter="showHwTip($event, { title: 'Read Now', desc: 'Pulls a fresh snapshot of all sensors from HWiNFO64 Shared Memory right now.', range: 'Also recalculates implied CPU PBO limits', status: 'Action', statusClass: 'badge-cyan' })"
                @mousemove="moveHwTip($event)"
                @mouseleave="hideHwTip"
              >Read Now</button>
            </div>
          </div>

          <div v-if="hwinfo?.available && hwinfo.impliedLimits" class="perf-check-row" style="margin-bottom:8px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;">
            <div style="font-size:11.2px;color:var(--text-main);">
              <strong>Implied CPU Limits:</strong>
              <span
                v-if="hwinfo.impliedLimits.pptW != null"
                data-custom-tip="true"
                style="margin-left:6px;cursor:help;"
                @mouseenter="showHwTip($event, { title: 'Implied PPT Limit', desc: 'Package Power Tracking cap derived from live average CPU PPT ÷ % limit.', range: `${data.cpu?.name || 'CPU'} stock baseline: ~142 W (>180 W = unlocked PBO)`, status: hwinfo.impliedLimits.pptW > 180 ? 'Unlocked' : 'Stock', statusClass: hwinfo.impliedLimits.pptW > 180 ? 'badge-amber' : 'badge-emerald' })"
                @mousemove="moveHwTip($event)"
                @mouseleave="hideHwTip"
              >PPT <strong>{{ hwinfo.impliedLimits.pptW }} W</strong></span>
              <span
                v-if="hwinfo.impliedLimits.tdcA != null"
                data-custom-tip="true"
                style="margin-left:8px;cursor:help;"
                @mouseenter="showHwTip($event, { title: 'Implied TDC Limit', desc: 'Thermal Design Current (sustained amps) derived from live average CPU TDC ÷ % limit.', range: `${data.cpu?.name || 'CPU'} stock baseline: ~110 A`, status: hwinfo.impliedLimits.tdcA > 130 ? 'Unlocked' : 'Stock', statusClass: hwinfo.impliedLimits.tdcA > 130 ? 'badge-amber' : 'badge-emerald' })"
                @mousemove="moveHwTip($event)"
                @mouseleave="hideHwTip"
              >TDC <strong>{{ hwinfo.impliedLimits.tdcA }} A</strong></span>
              <span
                v-if="hwinfo.impliedLimits.edcA != null"
                data-custom-tip="true"
                style="margin-left:8px;cursor:help;"
                @mouseenter="showHwTip($event, { title: 'Implied EDC Limit', desc: 'Electrical Design Current (short peak amps) derived from live average CPU EDC ÷ % limit.', range: `${data.cpu?.name || 'CPU'} stock baseline: ~170 A`, status: hwinfo.impliedLimits.edcA > 195 ? 'Unlocked' : 'Stock', statusClass: hwinfo.impliedLimits.edcA > 195 ? 'badge-amber' : 'badge-emerald' })"
                @mousemove="moveHwTip($event)"
                @mouseleave="hideHwTip"
              >EDC <strong>{{ hwinfo.impliedLimits.edcA }} A</strong></span>
            </div>
            <span
              class="badge"
              data-custom-tip="true"
              :class="hwinfo.impliedLimits.unlockedPbo ? 'badge-amber' : 'badge-emerald'"
              style="cursor:help;"
              @mouseenter="showHwTip($event, hwinfo.impliedLimits.unlockedPbo
                ? { title: 'Unlocked / Motherboard PBO', desc: 'BIOS is allowing PPT above 180 W (e.g. Motherboard limits). Can amplify power & heat spikes.', range: 'Set BIOS PBO Limits to Manual 142 / 110 / 170 for safe spec', status: 'Warning', statusClass: 'badge-amber' }
                : { title: 'Stock / Safe Limits', desc: 'CPU socket power ceiling is within safe stock range — keeps full boost without extreme power spikes.', range: `Ideal baseline for ${data.cpu?.name || 'CPU'} stability`, status: 'Safe', statusClass: 'badge-emerald' })"
              @mousemove="moveHwTip($event)"
              @mouseleave="hideHwTip"
            >
              {{ hwinfo.impliedLimits.unlockedPbo ? 'Unlocked / Motherboard PBO' : 'Stock / Safe Limits' }}
            </span>
          </div>

          <div v-if="hwinfo?.available && hwinfo.highlights?.length" class="perf-tool-grid" style="grid-template-columns:repeat(auto-fill, minmax(150px, 1fr));">
            <div
              v-for="h in hwinfo.highlights"
              :key="h.title"
              class="perf-check-row hw-tip-target"
              @mouseenter="showHwTip($event, hwHighlightInfo(h))"
              @mousemove="moveHwTip($event)"
              @mouseleave="hideHwTip"
            >
              <div style="display:flex;justify-content:space-between;align-items:center;gap:4px;">
                <div style="font-size:10.3px;color:var(--text-muted);text-transform:uppercase;">{{ h.title }}</div>
                <span class="hw-status-dot" :class="hwHighlightDotClass(h)"></span>
              </div>
              <div style="font-size:15px;font-weight:800;color:var(--text-main);margin:2px 0;">
                {{ h.value }} <span style="font-size:10.8px;font-weight:500;color:var(--text-muted);">{{ h.unit }}</span>
              </div>
              <div style="font-size:10.2px;color:var(--text-muted);">Min {{ h.min }} • Max {{ h.max }}</div>
            </div>
          </div>

          <div v-if="hwinfo?.available && hwinfo.readings?.length" style="margin-top:8px;">
            <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;gap:6px;">
              <button
                class="btn btn-sm btn-indigo"
                data-custom-tip="true"
                @click="hwinfoShowAll = !hwinfoShowAll"
                @mouseenter="showHwTip($event, { title: 'All Sensors Explorer', desc: 'Expand or collapse the searchable table containing every sensor reading exported by HWiNFO64.', range: `${hwinfo.totalSensors} sensors across ${hwinfo.sensorGroups || 0} groups`, status: hwinfoShowAll ? 'Open' : 'Collapsed', statusClass: 'badge-indigo' })"
                @mousemove="moveHwTip($event)"
                @mouseleave="hideHwTip"
              >
                {{ hwinfoShowAll ? 'Hide All Sensors' : `Browse All Sensors (${hwinfo.totalSensors})` }}
              </button>
              <span v-if="hwinfo.sampledAt" style="font-size:10.5px;color:var(--text-muted);">
                Sampled {{ hwinfo.sampledAt }} • {{ hwinfo.sensorGroups || 0 }} groups
              </span>
            </div>
            <div v-if="hwinfoShowAll" style="margin-top:8px;padding:8px;border:1px solid var(--border);border-radius:8px;background:var(--surface-row);">
              <div class="btn-row" style="flex-wrap:wrap;gap:5px;margin-bottom:6px;">
                <input
                  v-model="hwinfoQuery"
                  type="text"
                  class="input"
                  data-custom-tip="true"
                  placeholder="Filter sensor, group, or unit..."
                  style="flex:1;min-width:170px;padding:4px 8px;font-size:11.5px;"
                  @mouseenter="showHwTip($event, { title: 'Search Sensors', desc: 'Matches sensor group, localized label, or unit (e.g. tctl, vrm, +12v, nvme, rpm).', range: 'Case-insensitive live filter', status: 'Filter', statusClass: 'badge-cyan' })"
                  @mousemove="moveHwTip($event)"
                  @mouseleave="hideHwTip"
                />
                <button
                  v-for="c in [['all','All'],['temp','Temps'],['volt','Volts'],['power','Power'],['current','Current'],['fan','Fans'],['clock','Clocks'],['limit','Limits']]"
                  :key="c[0]"
                  class="btn btn-sm btn-cyan"
                  data-custom-tip="true"
                  :class="hwinfoCat === c[0] ? 'tab-active' : 'tab-idle'"
                  style="padding:2px 7px;font-size:10.5px;"
                  @click="hwinfoCat = c[0]"
                  @mouseenter="showHwTip($event, { ...HW_CAT_TIPS[c[0]], status: hwinfoCat === c[0] ? 'Active' : 'Filter', statusClass: hwinfoCat === c[0] ? 'badge-cyan' : 'badge-indigo' })"
                  @mousemove="moveHwTip($event)"
                  @mouseleave="hideHwTip"
                >{{ c[1] }}</button>
              </div>
              <div style="font-size:10.5px;color:var(--text-muted);margin-bottom:4px;">Showing {{ hwinfoFiltered.length }} of {{ hwinfo.readings.length }}</div>
              <div style="max-height:320px;overflow-y:auto;">
                <table style="width:100%;border-collapse:collapse;font-size:11px;">
                  <thead>
                    <tr style="text-align:left;color:var(--text-muted);border-bottom:1px solid var(--border);">
                      <th style="padding:3px 5px;">Group</th>
                      <th style="padding:3px 5px;">Sensor</th>
                      <th style="padding:3px 5px;text-align:right;">Value</th>
                      <th style="padding:3px 5px;text-align:right;">Min</th>
                      <th style="padding:3px 5px;text-align:right;">Max</th>
                      <th style="padding:3px 5px;text-align:right;">Avg</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr
                      v-for="(r, idx) in hwinfoFiltered"
                      :key="`${idx}_${r.label}`"
                      class="hw-table-row"
                      style="border-bottom:1px solid var(--border);"
                      @mouseenter="showHwTip($event, hwRowInfo(r))"
                      @mousemove="moveHwTip($event)"
                      @mouseleave="hideHwTip"
                    >
                      <td style="padding:3px 5px;color:var(--text-dim);max-width:165px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ r.group }}</td>
                      <td style="padding:3px 5px;color:var(--text-main);">{{ r.label }}</td>
                      <td style="padding:3px 5px;text-align:right;font-weight:700;color:var(--text-cyan);white-space:nowrap;">{{ r.value }} {{ r.unit }}</td>
                      <td style="padding:3px 5px;text-align:right;color:var(--text-muted);white-space:nowrap;">{{ r.min }}</td>
                      <td style="padding:3px 5px;text-align:right;color:var(--text-muted);white-space:nowrap;">{{ r.max }}</td>
                      <td style="padding:3px 5px;text-align:right;color:var(--text-muted);white-space:nowrap;">{{ r.avg }}</td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </div>
          </div>
          <div v-else-if="!hwinfo?.available" class="perf-check-row">
            <div style="font-size:11.6px;color:var(--text-main);font-weight:600;margin-bottom:3px;">HWiNFO64 Shared Memory Not Active</div>
            <div style="font-size:11.2px;color:var(--text-muted);margin-bottom:6px;">
              {{ hwinfo?.message || 'Enable Shared Memory Support inside HWiNFO64 (Sensors-only) → Settings → Main Settings (Haupteinstellungen) (free for 12-hour sessions) to stream all CPU, VRM, RAM, GPU, rail & fan sensors live here.' }}
            </div>
            <button class="btn btn-sm btn-emerald" @click="launchTool({ id: 'hwinfo', name: 'HWiNFO64' })">Launch HWiNFO64</button>
          </div>
        </div>

        <Teleport to="body">
          <div
            v-if="hwTip.visible"
            class="hw-tooltip"
            :style="{ left: `${hwTip.x}px`, top: `${hwTip.y}px` }"
          >
            <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:4px;">
              <strong style="font-size:11.8px;color:var(--text-main);">{{ hwTip.title }}</strong>
              <span v-if="hwTip.status" class="badge" :class="hwTip.statusClass" style="font-size:9.5px;padding:1px 6px;">{{ hwTip.status }}</span>
            </div>
            <div style="font-size:11px;color:var(--text-main);line-height:1.35;">{{ hwTip.desc }}</div>
            <div v-if="hwTip.range" style="font-size:10.3px;color:var(--text-cyan);margin-top:4px;">{{ hwTip.range }}</div>
            <div v-if="hwTip.meta" style="font-size:9.8px;color:var(--text-dim);margin-top:4px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ hwTip.meta }}</div>
          </div>
        </Teleport>

        <!-- Native CapFrameX Captures Hub & Side-by-Side Comparator -->
        <div class="card accent-copper">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
            <div>
              <div class="card-title" style="margin-bottom:2px;">
                <span>CapFrameX Benchmarks &amp; Comparator</span>
                <span class="badge badge-copper" style="margin-left:6px;">{{ cfxData?.count || 0 }} Capture(s)</span>
              </div>
              <div style="font-size:11.2px;color:var(--text-muted);">
                Auto-reads <code>Documents\CapFrameX\Captures\*.json</code> — press <code>F11</code> in any game to add runs.
              </div>
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-emerald" @click="launchTool({ id: 'capframex', name: 'CapFrameX' })">Launch</button>
              <button class="btn btn-sm btn-cyan" :disabled="cfxLoading" @click="loadCapFrameX">Refresh</button>
            </div>
          </div>

          <template v-if="cfxData?.captures?.length">
            <div v-if="cfxData.captures.length >= 2" class="btn-row" style="margin-bottom:8px;">
              <select v-model="cfxBaseFile" class="select" style="flex:1;min-width:150px;font-size:11px;padding:4px 6px;">
                <option v-for="c in cfxData.captures" :key="'b-' + c.fileName" :value="c.fileName">
                  Base: {{ c.processName }} ({{ c.avgFps }} FPS • {{ c.createdAt }})
                </option>
              </select>
              <select v-model="cfxCompFile" class="select" style="flex:1;min-width:150px;font-size:11px;padding:4px 6px;">
                <option v-for="c in cfxData.captures" :key="'c-' + c.fileName" :value="c.fileName">
                  Compare: {{ c.processName }} ({{ c.avgFps }} FPS • {{ c.createdAt }})
                </option>
              </select>
            </div>

            <div v-if="cfxCompare" class="perf-check-row" style="margin-bottom:8px;">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
                <strong style="font-size:12px;color:var(--text-main);">
                  Avg: {{ cfxCompare.base.avgFps }} → {{ cfxCompare.comp.avgFps }} FPS
                  <span :style="{ color: cfxCompare.avgPct >= 0 ? 'var(--text-emerald)' : 'var(--text-rose)', marginLeft: '5px' }">
                    ({{ cfxCompare.avgPct >= 0 ? '+' : '' }}{{ cfxCompare.avgPct }}%)
                  </span>
                </strong>
                <span class="badge" :class="cfxCompare.verdict === 'IMPROVED' ? 'badge-emerald' : (cfxCompare.verdict === 'REGRESSED' ? 'badge-rose' : 'badge-cyan')">
                  {{ cfxCompare.verdict }}
                </span>
              </div>
              <div style="font-size:11px;color:var(--text-muted);margin-top:2px;">
                1% Low: {{ cfxCompare.base.low1Fps }} → {{ cfxCompare.comp.low1Fps }} ({{ cfxCompare.p1Pct >= 0 ? '+' : '' }}{{ cfxCompare.p1Pct }}%) •
                0.1% Low: {{ cfxCompare.base.low01Fps }} → {{ cfxCompare.comp.low01Fps }} ({{ cfxCompare.p01Pct >= 0 ? '+' : '' }}{{ cfxCompare.p01Pct }}%)
              </div>
            </div>

            <div class="perf-table-wrap" style="max-height:175px;overflow-y:auto;">
              <table class="perf-table">
                <thead>
                  <tr>
                    <th>Game</th>
                    <th>Avg</th>
                    <th>1% / 0.1%</th>
                    <th>Stutter</th>
                    <th>Date</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="c in cfxData.captures" :key="c.fileName">
                    <td style="font-weight:600;color:var(--text-main);">{{ c.processName }}</td>
                    <td style="color:var(--text-emerald);font-weight:700;">{{ c.avgFps }}</td>
                    <td style="color:var(--text-muted);white-space:nowrap;">{{ c.low1Fps }} / {{ c.low01Fps }}</td>
                    <td style="color:var(--text-muted);">{{ c.stutterPct }}%</td>
                    <td style="color:var(--text-muted);white-space:nowrap;">{{ c.createdAt }}</td>
                  </tr>
                </tbody>
              </table>
            </div>
          </template>
          <div v-else class="perf-check-row" style="font-size:11.2px;color:var(--text-muted);">
            {{ cfxData?.message || 'No CapFrameX JSON captures found yet.' }}
          </div>
        </div>
      </div>

      <div class="card accent-copper" style="margin-bottom:13px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:10px;">
          <div class="card-title" style="margin-bottom:0;">
            <span>Overclocking, Undervolt &amp; Stability Utilities</span>
            <span class="badge badge-cyan" style="margin-left:6px;">
              {{ (data.ocTools || []).filter(t => t.installed).length }}/{{ (data.ocTools || []).length }} Installed
            </span>
          </div>
          <button
            v-if="missingWingetOcCount > 0"
            class="btn btn-sm btn-emerald"
            :disabled="jobStatus.running"
            @click="installAllMissingOcTools"
          >
            <BreezeIcon name="download" :size="13" /> Install All Missing ({{ missingWingetOcCount }})
          </button>
        </div>
        <div class="perf-tool-grid">
          <div v-for="tool in (data.ocTools || [])" :key="tool.id" class="perf-tool-card">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
              <strong style="font-size:12.5px;color:var(--text-main);">{{ tool.name }}</strong>
              <span class="badge" :class="tool.installed ? 'badge-emerald' : 'badge-amber'">
                {{ tool.installed ? 'Detected' : 'Not Found' }}
              </span>
            </div>
            <div style="font-size:11.2px;color:var(--text-muted);min-height:28px;">{{ tool.role }}</div>
            <div class="btn-row" style="margin-top:4px;">
              <button v-if="tool.installed" class="btn btn-sm btn-emerald" @click="launchTool(tool)">Launch</button>
              <button v-else-if="tool.wingetId" class="btn btn-sm btn-emerald" :disabled="jobStatus.running" @click="installOcTool(tool)">Install</button>
              <button class="btn btn-sm btn-cyan" @click="openExternal(tool.url)">Official Site</button>
            </div>
          </div>
        </div>
      </div>

      <!-- Unified Hardware, Storage, LAN & Kernel Diagnostics (Single Source of Truth) -->
      <div class="card accent-cyan cockpit-only" style="margin-bottom:13px;">
        <div class="card-title" style="margin-bottom:4px;">
          <span>Hardware, NVMe, 2.5GbE LAN &amp; Kernel Diagnostics</span>
          <span class="badge badge-cyan">1-Click Benchmarks &amp; Parity Checks</span>
        </div>
        <div class="card-sub">
          On-demand latency, storage health, network jitter, DDR5 sub-timings, and Windows kernel/MPO checks (outputs stream to the Activity Console).
        </div>
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" :disabled="!!sysDiagBusy" @click="runSysDiag('cpuRamBenchmark')">
            {{ sysDiagBusy === 'cpuRamBenchmark' ? 'Benchmarking Cache & DDR5...' : 'CPU L3 & DDR5 Latency' }}
          </button>
          <button class="btn btn-sm btn-cyan" :disabled="!!sysDiagBusy" @click="runSysDiag('nvmeHealth')">
            {{ sysDiagBusy === 'nvmeHealth' ? 'Reading SMART...' : 'NVMe SMART Health' }}
          </button>
          <button class="btn btn-sm btn-cyan" :disabled="!!sysDiagBusy" @click="runSysDiag('lanJitterTest')">
            {{ sysDiagBusy === 'lanJitterTest' ? 'Probing LAN & WAN Jitter...' : '2.5GbE LAN Jitter' }}
          </button>
          <button class="btn btn-sm btn-teal" :disabled="!!sysDiagBusy" @click="runQuickPerfProbe('adrenalinHealth', 'Adrenalin Health', '/api/perf/adrenalin-health')">
            {{ sysDiagBusy === 'adrenalinHealth' ? 'Checking Adrenalin...' : 'Adrenalin Health' }}
          </button>
          <button class="btn btn-sm btn-indigo" :disabled="!!sysDiagBusy" @click="runQuickPerfProbe('overlayFixHistory', 'Overlay Fix History', '/api/overlay/fixes/history')">
            {{ sysDiagBusy === 'overlayFixHistory' ? 'Loading Fix History...' : 'Overlay Fix History' }}
          </button>
          <button class="btn btn-sm btn-emerald" :disabled="!!sysDiagBusy" @click="runQuickPerfProbe('framePacing', 'Frame-Pacing Audit', '/api/limitless/frame-pacing')">
            {{ sysDiagBusy === 'framePacing' ? 'Auditing Frame Pacing...' : 'Frame-Pacing Audit' }}
          </button>
          <button class="btn btn-sm btn-cyan" @click="runSysDiag('launchHwTool', { tool: 'zentimings' })">ZenTimings</button>
          <button class="btn btn-sm btn-gold" @click="runSysDiag('applyLinuxParityAdmin')">Linux Parity &amp; MPO Fix (Admin)</button>
          <button class="btn btn-sm btn-gold" @click="runSysDiag('applyNetAndJellyfinAdmin')">Jellyfin Firewall + 2.5GbE (Admin)</button>
          <button class="btn btn-sm btn-cyan" @click="runSysDiag('toggleBareMetalBoot')">Bare-Metal Hypervisor Toggle</button>
        </div>
        <div
          v-if="sysDiagResult"
          style="margin-top:10px;padding:10px 12px;background:var(--surface-row);border:1px solid var(--border);border-radius:var(--radius-sm);"
        >
          <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:4px;">
            <strong :style="{ fontSize: '12px', color: sysDiagResult.ok ? 'var(--text-emerald)' : 'var(--text-rose)' }">
              Diagnostic Output ({{ sysDiagResult.id }} • {{ sysDiagResult.at }})
            </strong>
            <button class="btn btn-sm btn-rose" style="padding:1px 7px;" @click="sysDiagResult = null">Dismiss</button>
          </div>
          <pre style="margin:0;white-space:pre-wrap;word-break:break-word;font-size:11.5px;line-height:1.5;color:var(--text-main);font-family:Consolas,monospace;">{{ sysDiagResult.text }}</pre>
        </div>
      </div>
      </template>

      <!-- Row 3: ALL Drivers Inventory (Uncapped) + Actionable WinGet Upgrades -->
      <div v-if="props.viewMode !== 'performance'" class="card accent-cyan" style="margin-bottom:13px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:10px;">
          <div>
            <div class="card-title" style="margin-bottom:2px;">Complete Driver Inventory &amp; Software Upgrades</div>
            <div style="font-size:11.5px;color:var(--text-muted);">
              Uncapped scan of every signed PnP driver plus Device Manager error flags and actionable WinGet package upgrades.
            </div>
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <input v-model="driverSearch" type="text" class="input" placeholder="Filter driver, vendor, ID…" style="width:195px;padding:5px 9px;font-size:12px;" />
            <button
              class="btn btn-sm btn-cyan"
              :disabled="catalogScanLoading || autoPatchAllBusy"
              @click="scanAllDriversFromInventory"
              title="Checks all Core Hardware drivers against Microsoft Update Catalog WHQL versions + WinGet app-managed driver packages"
            >
              <BreezeIcon name="search" :size="13" /> {{ catalogScanLoading ? 'Scanning Drivers…' : 'Scan All Drivers' }}
            </button>
            <button
              class="btn btn-sm btn-emerald"
              :disabled="autoPatchAllBusy || wuStatus.running"
              @click="autoPatchAllDrivers"
              title="1-Click Auto-Patch All: installs all strictly newer WHQL Catalog .cab drivers + pending Windows Update drivers (single UAC prompt) + matching WinGet driver apps"
            >
              <BreezeIcon name="zap" :size="13" /> {{ autoPatchAllBusy ? 'Auto-Patching…' : '1-Click Auto-Patch All' }}
            </button>
            <button class="btn btn-sm btn-teal" :disabled="wingetLoading" @click="checkWinget">
              <BreezeIcon name="download" :size="13" /> {{ wingetLoading ? 'Checking WinGet…' : 'WinGet Apps' }}
            </button>
          </div>
        </div>

        <!-- Scope Pills -->
        <div class="chip-row" style="margin-bottom:8px;">
          <button class="chip" :class="{ active: driverScope === 'core' }" @click="setDriverScope('core')">
            Core Hardware ({{ data.drivers?.coreCount || 0 }})
          </button>
          <button class="chip" :class="{ active: driverScope === 'thirdparty' }" @click="setDriverScope('thirdparty')">
            Third-Party ({{ data.drivers?.thirdPartyCount || 0 }})
          </button>
          <button class="chip" :class="{ active: driverScope === 'all' }" @click="setDriverScope('all')">
            All Signed ({{ data.drivers?.total || 0 }})
          </button>
          <button class="chip" :class="{ active: driverScope === 'problems' }" @click="setDriverScope('problems')">
            Problem Devices ({{ data.drivers?.problemCount || 0 }})
          </button>
        </div>

        <!-- Dynamic Category Chips -->
        <div v-if="driverScope !== 'problems'" class="chip-row" style="margin-bottom:10px;">
          <button
            v-for="cat in availableCategories"
            :key="cat"
            class="chip"
            :class="{ active: driverFilter === cat }"
            @click="driverFilter = cat"
          >
            {{ cat }}
          </button>
        </div>

        <!-- Actionable WinGet Upgrades Box -->
        <div v-if="wingetResult" class="perf-winget-box" style="margin-bottom:10px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;">
            <strong style="font-size:12px;color:var(--text-main);">
              WinGet Package Upgrades ({{ wingetResult.ok ? `${wingetResult.count} available` : 'Error' }})
            </strong>
            <div class="btn-row">
              <button
                v-if="wingetResult.ok && wingetResult.packages?.length"
                class="btn btn-sm btn-emerald"
                :disabled="jobStatus.running"
                @click="upgradeWingetPkg(null, true)"
              >
                <BreezeIcon name="download" :size="12" /> Upgrade All ({{ wingetResult.packages.length }})
              </button>
              <button class="btn btn-sm btn-rose" @click="wingetResult = null">Dismiss</button>
            </div>
          </div>
          <div v-if="!wingetResult.ok" style="font-size:11.5px;color:var(--text-rose);">{{ wingetResult.message }}</div>
          <div v-else-if="wingetResult.packages?.length" class="perf-table-wrap" style="max-height:260px;overflow-y:auto;">
            <table class="perf-table">
              <thead>
                <tr>
                  <th>Package</th>
                  <th>ID</th>
                  <th>Installed</th>
                  <th>Available</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="pkg in wingetResult.packages" :key="pkg.id">
                  <td style="font-weight:600;color:var(--text-main);">{{ pkg.name }}</td>
                  <td><code style="font-size:11px;color:var(--text-muted);">{{ pkg.id }}</code></td>
                  <td style="color:var(--text-muted);">{{ pkg.version }}</td>
                  <td style="color:var(--text-emerald);font-weight:600;">{{ pkg.available }}</td>
                  <td>
                    <button class="btn btn-sm btn-emerald" :disabled="jobStatus.running" @click="upgradeWingetPkg(pkg.id, false)">Upgrade</button>
                  </td>
                </tr>
              </tbody>
            </table>
          </div>
          <div v-else style="font-size:11.5px;color:var(--text-emerald);">No pending WinGet package upgrades reported.</div>
        </div>

        <!-- Problem Devices Table -->
        <div v-if="driverScope === 'problems'" class="perf-table-wrap">
          <table class="perf-table">
            <thead>
              <tr>
                <th>Class</th>
                <th>Device</th>
                <th>Error Code</th>
                <th>Hardware / Device ID</th>
                <th>Link</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="(d, idx) in filteredProblems" :key="`${d.deviceId}-${idx}`">
                <td><span class="badge badge-amber">{{ d.category }}</span></td>
                <td style="font-weight:600;color:var(--text-main);">{{ d.name }}</td>
                <td><span class="badge" :class="d.errorCode === 22 ? 'badge-amber' : 'badge-rose'">Code {{ d.errorCode }} • {{ d.errorLabel }}</span></td>
                <td><code style="font-size:10.5px;color:var(--text-muted);word-break:break-all;">{{ d.deviceId }}</code></td>
                <td>
                  <div class="btn-row" style="gap:5px;flex-wrap:nowrap;">
                    <button class="btn btn-sm btn-emerald" @click="openCatalogSearch(d)" title="Search official Microsoft Update Catalog signed .cab (no browser)">Catalog WHQL</button>
                    <button class="btn btn-sm btn-cyan" @click="openExternal(d.officialUrl)">Web</button>
                  </div>
                </td>
              </tr>
              <tr v-if="!filteredProblems.length">
                <td colspan="5" style="text-align:center;color:var(--text-emerald);padding:16px;">No Device Manager errors reported.</td>
              </tr>
            </tbody>
          </table>
        </div>

        <!-- Signed Drivers Table -->
        <div v-else class="perf-table-wrap" style="max-height:520px;overflow-y:auto;">
          <table class="perf-table">
            <thead>
              <tr>
                <th>Class</th>
                <th>Device</th>
                <th>Vendor</th>
                <th>Version</th>
                <th>Date</th>
                <th>Status</th>
                <th>Link</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="(d, idx) in filteredDrivers" :key="`${d.category}-${d.name}-${d.version}-${idx}`">
                <td><span class="badge badge-cyan">{{ d.category }}</span></td>
                <td style="font-weight:600;color:var(--text-main);">{{ d.name }}</td>
                <td style="color:var(--text-muted);">{{ d.manufacturer }}</td>
                <td><code style="font-size:11px;color:var(--text-main);">{{ d.version }}</code></td>
                <td style="color:var(--text-muted);white-space:nowrap;">{{ d.date || '—' }}</td>
                <td>
                  <span
                    v-if="catalogRowMatchForDriver(d)?.updateVer"
                    class="badge badge-amber"
                    :title="`Newer Microsoft WHQL Catalog version ${catalogRowMatchForDriver(d).updateVer} (${catalogRowMatchForDriver(d).date || ''}) ready to install`"
                  >
                    Update → {{ catalogRowMatchForDriver(d).updateVer }}
                  </span>
                  <span
                    v-else-if="catalogRowMatchForDriver(d)?.latest"
                    class="badge badge-emerald"
                    :title="`Verified against Microsoft WHQL Catalog (${catalogRowMatchForDriver(d).ver}) — already on latest build`"
                  >
                    Verified Latest
                  </span>
                  <span
                    v-else
                    class="badge"
                    :class="statusBadgeClass(d.status)"
                    :title="d.suiteNote || ''"
                  >
                    {{ statusLabel(d.status) }}<template v-if="d.ageDays >= 0 && d.status !== 'inbox' && d.status !== 'app-managed' && d.status !== 'suite-current'"> • {{ d.ageDays }}d</template>
                  </span>
                </td>
                <td>
                  <div class="btn-row" style="gap:5px;flex-wrap:nowrap;">
                    <button
                      v-if="!catalogRowMatchForDriver(d)?.latest && (d.wingetId || d.driverKind !== 'virtual-app')"
                      class="btn btn-sm"
                      :class="catalogRowMatchForDriver(d)?.updateVer ? 'btn-amber btn-solid' : (d.wingetId ? 'btn-teal' : 'btn-emerald')"
                      :disabled="quickPatchBusyKey === driverRowKey(d) || wuStatus.running"
                      :title="d.wingetId ? `1-Click check & upgrade ${d.wingetId} via WinGet` : '1-Click check Microsoft WHQL Catalog by exact Hardware ID and auto-install if strictly newer'"
                      @click="quickPatchSingleDriver(d)"
                    >
                      {{ quickPatchBusyKey === driverRowKey(d) ? 'Checking…' : (catalogRowMatchForDriver(d)?.updateVer ? 'Install Update' : (d.wingetId ? 'Quick Update' : 'Quick Patch')) }}
                    </button>
                    <button class="btn btn-sm btn-cyan" @click="openCatalogSearch(d)" title="Browse all official Microsoft Update Catalog signed .cab versions">Catalog WHQL</button>
                    <button class="btn btn-sm btn-indigo" @click="openExternal(d.officialUrl)" title="Open official vendor driver support page">Web</button>
                  </div>
                </td>
              </tr>
              <tr v-if="!filteredDrivers.length">
                <td colspan="7" style="text-align:center;color:var(--text-muted);padding:16px;">No matching drivers for this filter.</td>
              </tr>
            </tbody>
          </table>
        </div>
        <div v-if="driverScope !== 'problems'" style="font-size:11px;color:var(--text-muted);margin-top:6px;">
          Showing {{ filteredDrivers.length }} of {{ scopedDrivers.length }} drivers in this view ({{ data.drivers?.total || 0 }} total signed PnP drivers on this PC).
        </div>
      </div>

      <!-- Row 4: Startup Apps Audit (Reversible Task Manager StartupApproved Toggle) -->
      <div v-if="props.viewMode !== 'drivers'" class="card accent-amber">
        <div class="card-title">
          <span>Startup Apps Control (Windows StartupApproved\Run)</span>
          <div class="btn-row" style="gap:5px;">
            <span class="badge badge-cyan">{{ (data.startupItems || []).length }} Entries</span>
            <button class="btn btn-sm btn-amber" @click="api('/api/perf/startup-bulk', { mode: 'disable_non_essential' }).then(r => { notify(r?.message, !r?.ok); loadOverview(true); })">Disable Non-Essential</button>
            <button class="btn btn-sm btn-emerald" @click="api('/api/perf/startup-bulk', { mode: 'enable_all' }).then(r => { notify(r?.message, !r?.ok); loadOverview(true); })">Enable All User</button>
          </div>
        </div>
        <div v-if="data.startupItems?.length" class="perf-table-wrap">
          <table class="perf-table">
            <thead>
              <tr>
                <th>Scope</th>
                <th>Name</th>
                <th>Status</th>
                <th>Command</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="(item, idx) in data.startupItems" :key="`${item.scope}-${item.name}-${idx}`">
                <td><span class="badge" :class="item.scope === 'User' ? 'badge-cyan' : 'badge-amber'">{{ item.scope }}</span></td>
                <td style="font-weight:600;color:var(--text-main);white-space:nowrap;">{{ item.name }}</td>
                <td style="white-space:nowrap;">
                  <label class="switch" :title="item.scope === 'Machine' && !data.isElevated ? 'Machine-wide HKLM item — requires Admin or Task Manager' : 'Toggle startup entry (reversible in Task Manager)'">
                    <input
                      type="checkbox"
                      :checked="item.enabled !== false"
                      :disabled="!!busyAction || (item.scope === 'Machine' && !data.isElevated)"
                      @change="toggleStartupItem(item, $event.target.checked)"
                    />
                    <span class="slider-tog"></span>
                  </label>
                  <span class="badge" :class="item.enabled !== false ? 'badge-emerald' : 'badge-amber'" style="margin-left:8px;">
                    {{ item.enabled !== false ? 'Enabled' : 'Disabled' }}
                  </span>
                </td>
                <td><code style="font-size:11px;color:var(--text-muted);word-break:break-all;">{{ item.command }}</code></td>
              </tr>
            </tbody>
          </table>
        </div>
        <div v-else style="font-size:12px;color:var(--text-muted);">No startup entries found in HKCU/HKLM Run keys.</div>
      </div>

      <!-- Microsoft Update Catalog WHQL Direct .cab Modal -->
      <div v-if="catalogModal.open" class="modal-backdrop" @click.self="catalogModal.open = false" style="z-index:1200;">
        <div class="modal-box wide" style="max-width:940px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:10px;">
            <div>
              <strong style="color:var(--text-main);font-size:15px;">Microsoft Update Catalog — Official Signed WHQL (.cab)</strong>
              <div style="font-size:11.5px;color:var(--text-muted);">
                Device: {{ catalogModal.deviceName }} • Downloads directly from <code>download.windowsupdate.com</code>, checks Authenticode signature, then installs via <code>pnputil.exe</code> (UAC).
              </div>
            </div>
            <button class="btn btn-sm btn-rose" @click="catalogModal.open = false" title="Close"><BreezeIcon name="x" :size="14" /></button>
          </div>

          <div class="btn-row" style="margin-bottom:10px;">
            <input
              v-model="catalogModal.query"
              type="text"
              class="input"
              placeholder="Hardware ID (e.g. PCI\VEN_10EC&DEV_8125) or driver name"
              style="flex:1;min-width:260px;padding:6px 10px;font-size:12px;"
              @keyup.enter="runCatalogSearch(catalogModal.query)"
            />
            <button class="btn btn-sm btn-cyan" :disabled="catalogModal.loading" @click="runCatalogSearch(catalogModal.query)">
              <BreezeIcon name="search" :size="13" /> {{ catalogModal.loading ? 'Searching…' : 'Search Catalog' }}
            </button>
          </div>

          <div v-if="catalogModal.loading" style="padding:20px;text-align:center;color:var(--text-muted);font-size:12.5px;">
            Querying Microsoft Update Catalog for official WHQL packages…
          </div>
          <div v-else-if="catalogModal.items.length" class="perf-table-wrap" style="max-height:420px;overflow-y:auto;">
            <table class="perf-table">
              <thead>
                <tr>
                  <th>Title</th>
                  <th>Version</th>
                  <th>Date</th>
                  <th>Size</th>
                  <th>Install</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="item in catalogModal.items" :key="item.updateId">
                  <td>
                    <div style="font-weight:600;color:var(--text-main);font-size:12px;">{{ item.title }}</div>
                    <div style="font-size:10.5px;color:var(--text-muted);margin-top:2px;">{{ item.products }}</div>
                  </td>
                  <td><code style="font-size:11px;color:var(--text-main);white-space:nowrap;">{{ item.version || '—' }}</code></td>
                  <td style="color:var(--text-muted);white-space:nowrap;">{{ item.date || '—' }}</td>
                  <td style="color:var(--text-muted);white-space:nowrap;">{{ item.size || '—' }}</td>
                  <td>
                    <button
                      class="btn btn-sm btn-emerald"
                      :disabled="wuStatus.running || !!busyAction"
                      @click="installCatalogDriver(item)"
                    >
                      Download &amp; Install
                    </button>
                  </td>
                </tr>
              </tbody>
            </table>
          </div>
          <div v-else style="padding:18px;text-align:center;color:var(--text-muted);font-size:12px;">
            {{ catalogModal.message || 'No matching packages returned. Try searching with a shorter device name.' }}
          </div>
        </div>
      </div>

      <!-- v7.78 Auto-Diagnostics, PCGamingWiki & Fix Finder Modal -->
      <div v-if="diagModal.open" class="modal-backdrop" @click.self="diagModal.open = false" style="z-index:1250;">
        <div class="modal-box wide" style="max-width:980px;max-height:88vh;overflow-y:auto;">
          <div style="display:flex;justify-content:space-between;align-items:flex-start;gap:10px;margin-bottom:10px;">
            <div>
              <strong style="font-size:15px;color:var(--text-main);">
                Auto-Diagnostics &amp; Fix Finder — {{ diagModal.gameName }}
                <span v-if="diagModal.data?.bottleneck" class="badge badge-cyan" style="margin-left:6px;">{{ diagModal.data.bottleneck }}</span>
                <span v-if="diagModal.data?.antiCheat" class="badge badge-rose" style="margin-left:5px;">Anti-Cheat Safe Guard</span>
              </strong>
              <div style="font-size:11.4px;color:var(--text-muted);margin-top:2px;">
                Correlates RTSS frame pacing, HWiNFO64 SM2 thermals/limits, Adrenalin, WHEA, background RAM hogs &amp; official PCGamingWiki data.
              </div>
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-purple" :disabled="diagModal.loading || diagModal.aiLoading" @click="runLocalAiFixSummary">
                <BreezeIcon name="sparkles" :size="13" /> {{ diagModal.aiLoading ? 'Summarizing (Qwen3)…' : 'AI Fix Summary' }}
              </button>
              <button class="btn btn-sm btn-cyan" :disabled="diagModal.loading" @click="openAutoDiagnose(diagModal.exeName, diagModal.gameName)">
                <BreezeIcon name="refresh" :size="13" /> Rescan
              </button>
              <button class="btn btn-sm btn-rose" @click="diagModal.open = false" title="Close"><BreezeIcon name="x" :size="14" /></button>
            </div>
          </div>

          <div v-if="diagModal.loading" style="padding:28px;text-align:center;color:var(--text-muted);font-size:12.5px;">
            Analyzing telemetry, system health, background apps &amp; querying PCGamingWiki…
          </div>
          <div v-else-if="diagModal.error" style="padding:18px;color:var(--text-rose);font-size:12.5px;">
            {{ diagModal.error }}
          </div>
          <template v-else-if="diagModal.data">
            <!-- v7.80 On-Demand Local AI Summary (llama.cpp Vulkan0, 0 MB idle VRAM) -->
            <div v-if="diagModal.aiLoading || diagModal.aiSummary || diagModal.aiError" class="perf-check-row" style="margin-bottom:12px;border-left:3px solid var(--violet);">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:5px;">
                <strong style="font-size:12.2px;color:var(--text-violet);">
                  Local AI Fix Summary (llama.cpp Vulkan0)
                  <span v-if="diagModal.aiSummary" class="badge badge-emerald" style="margin-left:6px;">
                    {{ diagModal.aiSummary.model }} • {{ diagModal.aiSummary.tokPerSec }} tok/s
                  </span>
                  <span v-if="diagModal.aiSummary?.vramFreed" class="badge badge-cyan" style="margin-left:4px;">0 MB VRAM Freed</span>
                </strong>
                <span v-if="diagModal.aiSummary" style="font-size:10.5px;color:var(--text-muted);">{{ diagModal.aiSummary.totalMs }} ms total</span>
              </div>
              <div v-if="diagModal.aiLoading" style="font-size:11.6px;color:var(--text-muted);">
                Loading Qwen3-8B on Vulkan0 (:18080, idle GPU only)… exits cleanly right after responding.
              </div>
              <div v-else-if="diagModal.aiError" style="font-size:11.5px;color:var(--text-rose);">{{ diagModal.aiError }}</div>
              <div v-else-if="diagModal.aiSummary" style="font-size:11.7px;color:var(--text-main);white-space:pre-wrap;line-height:1.48;">{{ diagModal.aiSummary.summary }}</div>
            </div>

            <!-- Root-Cause Fingerprints -->
            <div class="perf-subsection-title">Detected Root Causes &amp; System Health</div>
            <div class="perf-checklist" style="margin-bottom:12px;">
              <div v-for="c in (diagModal.data.causes || [])" :key="c.code" class="perf-check-row" style="display:flex;justify-content:space-between;align-items:flex-start;gap:10px;">
                <div>
                  <div style="font-size:12px;font-weight:700;color:var(--text-main);">{{ c.title }}</div>
                  <div style="font-size:11.2px;color:var(--text-muted);margin-top:2px;">{{ c.evidence }}</div>
                </div>
                <span class="badge" :class="diagCauseBadge(c.severity)" style="white-space:nowrap;">{{ c.category }}</span>
              </div>
            </div>

            <!-- Background Culprits Strip -->
            <div v-if="diagModal.data.backgroundCulprits?.length" class="perf-check-row" style="margin-bottom:12px;">
              <div class="perf-subsection-title" style="margin-top:0;">Live Background Apps (RAM Usage)</div>
              <div style="display:flex;flex-wrap:wrap;gap:6px;">
                <span v-for="bg in diagModal.data.backgroundCulprits" :key="bg.name" class="badge" :class="bg.canClose && bg.mb >= 250 ? 'badge-amber' : 'badge-cyan'">
                  {{ bg.name }} • {{ bg.mb }} MB
                </span>
              </div>
            </div>

            <!-- Official PCGamingWiki Results -->
            <div v-if="diagModal.data.pcgw?.ok" class="perf-check-row" style="margin-bottom:12px;">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:5px;">
                <strong style="font-size:12.2px;color:var(--text-main);">PCGamingWiki: {{ diagModal.data.pcgw.title }}</strong>
                <button class="btn btn-sm btn-cyan" @click="openExternal(diagModal.data.pcgw.url)">Open Wiki Page</button>
              </div>
              <div style="display:flex;flex-wrap:wrap;gap:6px;margin-bottom:6px;font-size:11px;">
                <span class="badge badge-cyan">Engine: {{ diagModal.data.pcgw.engine }}</span>
                <span class="badge badge-cyan">API: {{ diagModal.data.pcgw.apis }}</span>
                <span class="badge" :class="(diagModal.data.pcgw.hdr?.includes('Supported') || diagModal.data.pcgw.hdr?.includes('True')) ? 'badge-emerald' : 'badge-amber'">HDR: {{ diagModal.data.pcgw.hdr }}</span>
                <span class="badge badge-cyan">High FPS: {{ diagModal.data.pcgw.highFps }}</span>
              </div>
              <div v-if="diagModal.data.pcgw.configPaths?.length" style="font-size:11px;color:var(--text-muted);margin-bottom:4px;">
                <strong>Config Paths:</strong>
                <div v-for="(cp, ci) in diagModal.data.pcgw.configPaths" :key="ci" style="font-family:Consolas,monospace;font-size:10.6px;margin-top:2px;">{{ cp }}</div>
              </div>
              <div v-if="diagModal.data.pcgw.sections?.length" style="display:flex;flex-wrap:wrap;gap:5px;margin-top:5px;">
                <span v-for="sec in diagModal.data.pcgw.sections" :key="sec" class="badge badge-cyan">{{ sec }}</span>
              </div>
            </div>

            <!-- Ranked Auto & Manual Fix Plan -->
            <div class="perf-subsection-title">Ranked Fix Plan (Undoable Auto-Fixes First)</div>
            <div class="perf-checklist" style="margin-bottom:12px;">
              <div v-for="f in (diagModal.data.fixes || [])" :key="f.id" class="perf-check-row" style="display:flex;justify-content:space-between;align-items:center;gap:12px;flex-wrap:wrap;">
                <div style="flex:1;min-width:260px;">
                  <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                    <strong style="font-size:12.2px;color:var(--text-main);">{{ f.title }}</strong>
                    <span class="badge" :class="f.impact === 'High' ? 'badge-emerald' : (f.impact === 'Medium' ? 'badge-cyan' : 'badge-amber')">{{ f.impact }} Impact</span>
                    <span class="badge" :class="fixSafetyBadge(f.safety)">{{ f.safety }}</span>
                  </div>
                  <div style="font-size:11.1px;color:var(--text-muted);margin-top:2px;">{{ f.why }}</div>
                  <div style="font-size:10.7px;color:var(--text-emerald);margin-top:2px;">Expected: {{ f.expectedGain }}</div>
                </div>
                <div>
                  <button
                    v-if="f.autoApplicable"
                    class="btn btn-sm btn-emerald"
                    :disabled="!!diagModal.busyId"
                    @click="applyAutoFix(f)"
                  >
                    {{ diagModal.busyId === f.id ? 'Applying…' : (f.actionType === 'closeBackgroundApp' ? 'Close App' : (f.safety === 'Undoable' ? 'Apply Fix (Undoable)' : 'Apply Safe Fix')) }}
                  </button>
                  <span v-else class="badge badge-amber">{{ f.safety }}</span>
                </div>
              </div>
            </div>

            <!-- Before / After Verification & Revert Ledger -->
            <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:6px;">
              <span class="perf-subsection-title" style="margin:0;">Applied Fixes &amp; Before/After Verification</span>
              <button v-if="diagModal.exeName && diagModal.data.history?.length" class="btn btn-sm btn-cyan" :disabled="diagModal.busyId === 'verify'" @click="verifyAutoFixesNow">
                Verify Now
              </button>
            </div>
            <div v-if="diagModal.data.history?.length" class="perf-table-wrap">
              <table class="perf-table">
                <thead>
                  <tr>
                    <th>Fix Applied</th>
                    <th>Status</th>
                    <th>Before / After</th>
                    <th>Action</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="h in diagModal.data.history" :key="h.id">
                    <td>
                      <div style="font-weight:600;color:var(--text-main);font-size:11.8px;">{{ h.fixTitle }}</div>
                      <div style="font-size:10.5px;color:var(--text-muted);">{{ h.appliedAt }}</div>
                    </td>
                    <td><span class="badge" :class="fixHistoryBadge(h.status)">{{ fixHistoryLabel(h.status) }}</span></td>
                    <td style="font-size:11px;color:var(--text-muted);">{{ h.verdictNote }}</td>
                    <td>
                      <button
                        v-if="h.undoable !== false && h.status !== 'reverted' && ['setGpuProfile', 'setRtssCap', 'applyOptimalOsPreset', 'applyIniTweak', 'offloadBgVram'].includes(h.actionType)"
                        class="btn btn-sm btn-amber"
                        :disabled="diagModal.busyId === h.id"
                        @click="revertAutoFix(h)"
                      >Undo / Revert</button>
                    </td>
                  </tr>
                </tbody>
              </table>
            </div>
            <div v-else class="perf-hint-strip" style="color:var(--text-muted);">
              No auto-fixes applied yet for this target. Apply any fix above — your baseline is saved automatically so the next run proves whether it helped.
            </div>
          </template>
        </div>
      </div>
    </template>
  </div>
</template>

<style scoped>
.hud-editor { margin: 0 0 12px; border: 1px solid var(--border); border-radius: 6px; padding: 10px 12px; font-size: 12px; }
.hud-editor summary { cursor: pointer; color: var(--text-cyan); font-weight: 650; }
.hud-editor fieldset { border: 0; padding: 4px 0; margin: 12px 0 0; min-width: 0; }
.hud-editor legend { font-weight: 650; }
.hud-fields,.hud-sample { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 18px; padding: 6px 0; }
.hud-fields label { display: inline-flex; gap: 6px; align-items: center; flex-wrap: wrap; }
.hud-fields input[type=number] { width: 76px; }
.hud-fields input[type=color] { background: none; border: 0; width: 34px; cursor: pointer; }
.hud-editor p { color: var(--text-muted); margin: 6px 0; line-height: 1.5; }
.hud-sample { border: 1px solid; padding: 10px; border-radius: 5px; }
.perf-panel {
  display: flex;
  flex-direction: column;
}
.perf-subsection-title {
  font-size: 11px;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.55px;
  color: var(--text-muted);
  margin: 4px 0 6px;
}
.perf-checklist,
.perf-whea-list {
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.perf-check-row {
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 8px 10px;
}
.perf-whea-row {
  background: var(--crimson-dim);
  border: 1px solid var(--border);
  border-left: 3px solid var(--crimson);
  border-radius: var(--radius);
  padding: 7px 10px;
}
.perf-admin-box {
  margin-top: 10px;
  padding: 9px 11px;
  background: var(--amber-dim);
  border: 1px solid var(--amber);
  border-radius: var(--radius);
}
.perf-job-box {
  padding: 9px 11px;
  background: var(--bg-input);
  border: 1px solid var(--border);
  border-left: 3px solid var(--emerald);
  border-radius: var(--radius);
}
.perf-hint-strip {
  font-size: 11.5px;
  color: var(--text-emerald);
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 7px 10px;
}
.perf-cmd {
  font-size: 11px;
  color: var(--text-main);
  background: var(--bg-input);
  border: 1px solid var(--border);
  border-radius: var(--radius-sm);
  padding: 4px 7px;
  word-break: break-all;
  flex: 1;
}
.perf-tool-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
  gap: 9px;
}
.perf-tool-card {
  background: var(--bg-input);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 10px 11px;
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.perf-table-wrap {
  overflow-x: auto;
  border: 1px solid var(--border);
  border-radius: var(--radius);
}
.perf-table {
  width: 100%;
  border-collapse: collapse;
  font-size: 12px;
}
.perf-table th {
  position: sticky;
  top: 0;
  text-align: left;
  padding: 8px 10px;
  background: var(--bg-header);
  color: var(--text-muted);
  font-size: 11px;
  text-transform: uppercase;
  letter-spacing: 0.45px;
  border-bottom: 1px solid var(--border);
  z-index: 1;
}
.perf-table td {
  padding: 7px 10px;
  border-bottom: 1px solid var(--border-subtle);
  vertical-align: middle;
}
.perf-table tbody tr:hover {
  background: var(--surface-subtle);
}
.perf-winget-box {
  background: var(--bg-input);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 9px 11px;
}
.perf-winget-pre {
  font-family: Consolas, 'Cascadia Mono', monospace;
  font-size: 11px;
  color: var(--text-main);
  white-space: pre-wrap;
  max-height: 180px;
  overflow-y: auto;
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-sm);
  padding: 7px 9px;
}
.ov-live-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(150px, 1fr));
  gap: 8px;
}
.hw-tip-target {
  cursor: help;
  transition: border-color 0.15s ease, background 0.15s ease;
}
.hw-tip-target:hover {
  border-color: var(--cyan);
}
.hw-table-row {
  cursor: help;
}
.hw-table-row:hover {
  background: var(--surface-subtle);
}
.hw-status-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  flex-shrink: 0;
}
.hw-dot-emerald { background: var(--emerald); }
.hw-dot-amber { background: var(--amber); }
.hw-dot-rose { background: var(--rose); }
.hw-dot-cyan { background: var(--cyan); }
.hw-tooltip {
  position: fixed;
  z-index: 9999;
  pointer-events: none;
  width: 310px;
  max-width: calc(100vw - 20px);
  padding: 9px 11px;
  border-radius: var(--radius);
  background: var(--bg-header);
  border: 1px solid var(--cyan);
  box-shadow: 0 12px 30px var(--shadow-lg, rgba(0, 0, 0, 0.55));
}
</style>
