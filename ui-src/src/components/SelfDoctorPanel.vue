<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { api, notify, switchTab } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import { startVisibilityAwarePoll } from '../utils/visibilityPoll';
import BreezeIcon from './BreezeIcon.vue';
import TroubleshootingWorkbenchPanel from './TroubleshootingWorkbenchPanel.vue';

const loading = ref(false);
const bistLoading = ref(false);
const bistAutoHeal = ref(true);
const exportingBundle = ref(false);
const busyKey = ref('');
const report = ref(null);
const bistReport = ref(null);
const subTab = ref('findings'); // findings | workbench | bist | crashes | stability | audionet | apphealth
const lastRepairResult = ref(null);
const uefiConfirmModal = ref(null);
const showAcknowledged = ref(false);
let discordRecheckPoll = null;
let discordRecheckTicks = 0;

function stopDiscordAutoRecheck() {
  if (discordRecheckPoll) {
    discordRecheckPoll.stop();
    discordRecheckPoll = null;
  }
  discordRecheckTicks = 0;
}

function startDiscordVoiceAutoRecheck() {
  stopDiscordAutoRecheck();
  discordRecheckPoll = startVisibilityAwarePoll(async () => {
    discordRecheckTicks++;
    await loadReport(true);
    const stillHasDiscordWarn = (report.value?.findings || []).some(f => f.id === 'discord_bypass_eq_apo');
    if (!stillHasDiscordWarn) {
      stopDiscordAutoRecheck();
      notify('Discord Voice EQ Bypass turned OFF — Equalizer APO mic chain verified live!');
    } else if (discordRecheckTicks >= 12) {
      stopDiscordAutoRecheck();
    }
  }, 2500);
}

function onRefreshLedger() {
  loadReport(false);
}

onMounted(() => {
  loadReport(false);
  window.addEventListener('ucc-refresh-ledger', onRefreshLedger);
});

onUnmounted(() => {
  stopDiscordAutoRecheck();
  window.removeEventListener('ucc-refresh-ledger', onRefreshLedger);
});

async function loadReport(force = false) {
  loading.value = true;
  try {
    const r = await api(`/api/diagnostics/doctor${force ? '?refresh=1' : ''}`);
    if (r?.ok) {
      report.value = r;
      if (r.liveBist) bistReport.value = r.liveBist;
    }
    else notify(r?.message || 'Could not load Root-Cause Doctor report.', true);
  } catch (e) {
    notify(`Doctor scan failed: ${e?.message || e}`, true);
  } finally {
    loading.value = false;
  }
}

async function runLiveBist(includeApiSweep = true, probeId = '') {
  bistLoading.value = true;
  try {
    const q = new URLSearchParams({
      apiSweep: includeApiSweep ? '1' : '0',
      gdi: '1',
      autoHeal: bistAutoHeal.value ? '1' : '0'
    });
    if (probeId) q.set('probeId', probeId);
    const r = await api(`/api/diagnostics/self-test?${q.toString()}`);
    if (probeId && bistReport.value?.probes && r?.probes?.length) {
      const updated = r.probes[0];
      bistReport.value = {
        ...bistReport.value,
        probes: bistReport.value.probes.map(p => p.id === updated.id ? updated : p)
      };
    } else {
      bistReport.value = r;
    }
    subTab.value = 'bist';
    lastRepairResult.value = { ok: !!r?.ok, text: r?.summary || 'Live Self-Test completed.' };
    notify(r?.summary || 'Live Hardware & Subsystem Self-Test complete!', !r?.ok);
    await loadReport(true);
  } catch (e) {
    notify(`Live Self-Test failed: ${e?.message || e}`, true);
  } finally {
    bistLoading.value = false;
  }
}

async function resolveSingleFault(id) {
  const r = await api('/api/diagnostics/faults/resolve', { id });
  notify(r?.message || 'Marked fault resolved.', !r?.ok);
  await loadReport(true);
}

async function dismissSingleFault(id) {
  const r = await api('/api/diagnostics/faults/dismiss', { id });
  notify(r?.message || 'Dismissed fault.', !r?.ok);
  await loadReport(true);
}

async function copyFaultTrace(f) {
  try {
    await navigator.clipboard.writeText(JSON.stringify(f, null, 2));
    notify(`Copied fault trace for '${f.operation}' to clipboard.`);
  } catch {}
}

async function fixAllAutoRepairableFindings() {
  const fixable = (report.value?.findings || []).filter(f =>
    f.fixAction
    && f.fixAction !== 'reboot_to_uefi_bios'
    && f.fixAction !== 'open_discord_voice_settings'
    && f.fixAction !== 'gpu_safe_quiet'
    && f.fixAction !== 'uninstall_harmful_bloatware'
  );
  if (!fixable.length) { notify('No silent auto-repairable findings right now!'); return; }
  busyKey.value = 'fix_all_findings';
  let done = 0;
  try {
    for (const f of fixable) {
      const p = { ...(f.fixParams || {}), findingId: f.id };
      await api('/api/diagnostics/repair', { action: f.fixAction, params: p, ...p });
      done++;
    }
    notify(`Executed ${done} auto-repair action(s) across active findings!`);
    await loadReport(true);
  } finally { busyKey.value = ''; }
}

async function acknowledgeFinding(f, acknowledged = true) {
  busyKey.value = `ack_${f.id}`;
  try {
    const r = await api('/api/diagnostics/findings/acknowledge', {
      id: f.id,
      title: f.title,
      domain: f.domain,
      acknowledged
    });
    notify(r?.message || (acknowledged ? 'Finding acknowledged.' : 'Finding restored.'), !r?.ok);
    await loadReport(true);
  } finally {
    busyKey.value = '';
  }
}

async function dismissAllHistoricalCrashes() {
  busyKey.value = 'dismiss_all_crashes';
  try {
    const r = await api('/api/diagnostics/findings/acknowledge', { mode: 'dismiss_all_crashes' });
    notify(r?.message || 'Dismissed historical crashes.', !r?.ok);
    await loadReport(true);
  } finally {
    busyKey.value = '';
  }
}

async function clearAllAcknowledgedFindings() {
  busyKey.value = 'clear_all_ack';
  try {
    const r = await api('/api/diagnostics/findings/acknowledge', { mode: 'clear_all_acknowledged' });
    notify(r?.message || 'Restored acknowledged findings.', !r?.ok);
    showAcknowledged.value = false;
    await loadReport(true);
  } finally {
    busyKey.value = '';
  }
}

async function restoreAllQuarantinedDlls() {
  const list = report.value?.quarantinedDlls || [];
  if (!list.length) return;
  if (!(await askConfirm(`Restore ALL ${list.length} quarantined hook DLL(s) back to their game folders?`, 'Restore Quarantined Hook DLLs'))) return;
  busyKey.value = 'restore_all_dlls';
  let done = 0;
  try {
    for (const q of list) {
      const r = await api('/api/diagnostics/repair', { action: 'restore_quarantined_dll', params: { id: q.id }, id: q.id });
      if (r?.ok) done++;
    }
    notify(`Restored ${done}/${list.length} quarantined DLL(s)!`);
    await loadReport(true);
  } finally { busyKey.value = ''; }
}

async function repairAllFailedProbes() {
  const list = (bistReport.value?.probes || []).filter(p => p.fixAction && (p.status === 'fail' || p.status === 'warn'));
  if (!list.length) { notify('All probes are healthy!'); return; }
  busyKey.value = 'repair_all_probes';
  let done = 0;
  try {
    for (const p of list) {
      await api('/api/diagnostics/repair', { action: p.fixAction, params: {} });
      done++;
    }
    notify(`Repaired ${done} flagged BIST probe(s) — re-verifying...`);
    await runLiveBist(true);
  } finally { busyKey.value = ''; }
}

async function repairAllActiveFaults() {
  const list = (report.value?.runtimeFaultBus?.faults || []).filter(f => !f.resolved && f.autoFixAction);
  if (!list.length) { notify('No auto-repairable unresolved faults!'); return; }
  busyKey.value = 'repair_all_faults';
  const seen = new Set();
  let done = 0;
  try {
    for (const f of list) {
      if (!seen.has(f.autoFixAction)) {
        seen.add(f.autoFixAction);
        await api('/api/diagnostics/repair', { action: f.autoFixAction, params: {} });
      }
      await api('/api/diagnostics/faults/resolve', { id: f.id, note: `Auto-repaired via ${f.autoFixAction}` });
      done++;
    }
    notify(`Auto-repaired & resolved ${done} active runtime fault(s)!`);
    await loadReport(true);
  } finally { busyKey.value = ''; }
}

async function clearFaultBus(onlyResolved = false) {
  busyKey.value = 'clear_faults';
  try {
    const r = await api('/api/diagnostics/faults/clear', { onlyResolved });
    notify(r?.message || 'Cleared Runtime Fault Bus.', !r?.ok);
    await loadReport(true);
  } catch (e) {
    notify(`Clear faults failed: ${e?.message || e}`, true);
  } finally {
    busyKey.value = '';
  }
}

async function exportFriendDebugBundle() {
  exportingBundle.value = true;
  try {
    const bundle = await api('/api/diagnostics/debug-bundle');
    const json = JSON.stringify(bundle || {}, null, 2);
    const blob = new Blob([json], { type: 'application/json' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `UCC-Debug-Bundle-Sanitized-${new Date().toISOString().slice(0, 10)}.json`;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1500);
    notify('Exported sanitized Friend Debug Bundle (.json — usernames, PC names & tokens stripped)!');
  } catch (e) {
    notify(`Export debug bundle failed: ${e?.message || e}`, true);
  } finally {
    exportingBundle.value = false;
  }
}

function bistBadge(status) {
  if (status === 'pass') return 'badge-emerald';
  if (status === 'auto-healed') return 'badge-cyan';
  if (status === 'warn') return 'badge-amber';
  return 'badge-rose';
}

async function runRepair(action, params = {}, key = '') {
  if (!action) return;
  if (action === 'reboot_to_uefi_bios' && params?.confirmed !== 'true') {
    uefiConfirmModal.value = {
      boardLabel: params?.boardLabel || 'Motherboard UEFI',
      preCheck: params?.preCheck || 'Windows Pre-Check: UEFI Boot Ready • GPT Ready • GPU Driver SAM Ready',
      guide: params?.guide || 'Advanced -> PCI Configuration -> Above 4G Decoding = Enabled & Re-Size BAR Support = Enabled -> F10 Save & Exit'
    };
    return;
  }
  busyKey.value = key || action;
  try {
    const merged = { ...(params || {}), ...(key ? { findingId: key } : {}) };
    const r = await api('/api/diagnostics/repair', { action, params: merged, ...merged });
    lastRepairResult.value = { ok: !!r?.ok, text: r?.message || action };
    notify(r?.message || action, !r?.ok);
    if (r?.navigateTab) switchTab(r.navigateTab);
    if (action === 'reboot_to_uefi_bios' && r?.ok) uefiConfirmModal.value = null;
    if (action === 'open_discord_voice_settings' && r?.ok) startDiscordVoiceAutoRecheck();
    await loadReport(true);
  } catch (e) {
    lastRepairResult.value = { ok: false, text: e?.message || String(e) };
    notify(`Repair failed: ${e?.message || e}`, true);
  } finally {
    busyKey.value = '';
  }
}

async function copyUefiSteps() {
  if (!uefiConfirmModal.value) return;
  const board = uefiConfirmModal.value.boardLabel || 'UEFI BIOS';
  const guide = uefiConfirmModal.value.guide || 'In UEFI BIOS (Advanced Mode -> PCI / Chipset Configuration), set "Above 4G Decoding" = Enabled and "Re-Size BAR Support" = Enabled (keep Boot -> CSM = Disabled), then press F10 to Save & Exit.';
  const txt = [
    `${board} — Enable Full Resizable BAR / Smart Access Memory:`,
    uefiConfirmModal.value.preCheck,
    guide
  ].filter(Boolean).join('\n');
  try {
    await navigator.clipboard.writeText(txt);
    notify('Copied UEFI BIOS steps to clipboard (handy to paste to your phone before rebooting)!');
  } catch {
    notify('Clipboard unavailable.', true);
  }
}

async function copyDoctorJson() {
  try {
    await navigator.clipboard.writeText(JSON.stringify(report.value || {}, null, 2));
    notify('Copied full 5-Pillar Root-Cause Doctor JSON report to clipboard!');
  } catch {
    notify('Clipboard unavailable.', true);
  }
}

const scoreBadgeClass = computed(() => {
  const s = report.value?.healthScore ?? 100;
  if (s >= 90) return 'badge-emerald';
  if (s >= 70) return 'badge-amber';
  return 'badge-rose';
});

function sevBadge(sev) {
  if (sev === 'critical') return 'badge-rose';
  if (sev === 'warn') return 'badge-amber';
  if (sev === 'ok') return 'badge-emerald';
  return 'badge-cyan';
}

function sevLabel(sev) {
  if (sev === 'critical') return 'Critical';
  if (sev === 'warn') return 'Warning';
  if (sev === 'ok') return 'OK';
  return 'Info';
}

function healthImpactLabel(sev) {
  if (sev === 'critical') return '-22 Health pts';
  if (sev === 'warn') return '-8 Health pts';
  return '0 Health pts (Optional Boost — -3 Readiness pts on Home)';
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">6-Pillar Crash, Live Self-Test (BIST) &amp; Self-Repair Doctor</h1>
        <p class="section-desc">
          Actively probes live WASAPI audio, WinForms GDI overlays, achievement watchers, global hotkeys, bundled emulators &amp; API contracts — plus decodes Windows crashes, BSOD/TDR/WHEA, Equalizer APO &amp; background runtime faults with 1-click Auto-Repair.
        </p>
      </div>
      <div class="btn-row">
        <button class="btn btn-emerald btn-solid" @click="subTab = 'workbench'">
          <BreezeIcon name="sliders" :size="13" /> Fix My Problem (Zero-LLM)
        </button>
        <button class="btn btn-teal btn-solid" :disabled="bistLoading || !!busyKey" @click="runLiveBist(true)">
          <BreezeIcon name="activity" :size="13" /> {{ bistLoading ? 'Probing Live Hardware…' : 'Run Live Self-Test (BIST)' }}
        </button>
        <button class="btn btn-emerald" :disabled="!!busyKey" @click="runRepair('self_heal_app_caches', {}, 'self_heal')">
          <BreezeIcon name="zap" :size="13" /> {{ busyKey === 'self_heal' ? 'Self-Healing…' : '1-Click Self-Heal App & Caches' }}
        </button>
        <button class="btn btn-cyan" :disabled="loading" @click="loadReport(true)">
          <BreezeIcon name="refresh" :size="13" /> {{ loading ? 'Scanning…' : 'Re-Scan All 6 Pillars' }}
        </button>
        <button class="btn btn-purple" :disabled="exportingBundle" @click="exportFriendDebugBundle" title="Downloads a privacy-sanitized JSON debug bundle (usernames, PC names &amp; tokens stripped) to diagnose issues on any PC">
          <BreezeIcon name="download" :size="13" /> {{ exportingBundle ? 'Building Bundle…' : 'Export Friend Debug Bundle' }}
        </button>
        <button class="btn btn-cyan" @click="copyDoctorJson">
          <BreezeIcon name="copy" :size="13" /> Copy Full Report
        </button>
      </div>
    </div>

    <!-- Health Summary Hero Strip -->
    <div v-if="report" class="card" :class="report.criticalCount > 0 ? 'accent-rose' : (report.warningCount > 0 ? 'accent-amber' : 'accent-emerald')" style="margin-bottom:14px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;margin-bottom:10px;">
        <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap;">
          <span class="badge" :class="scoreBadgeClass" style="font-size:13px;padding:4px 10px;">Health {{ report.healthScore }} / 100</span>
          <strong style="font-size:13.5px;color:var(--text-main);">{{ report.verdict }}</strong>
        </div>
        <span style="font-size:11.2px;color:var(--text-dim);">
          Scanned {{ report.scannedAt }} in {{ report.scanDurationMs }} ms
        </span>
      </div>

      <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(175px,1fr));gap:8px;">
        <div class="stat-tile" style="padding:8px 10px;cursor:pointer;" @click="subTab = 'crashes'" :title="report.filteredDevOrOldBuildCrashCount ? `${report.filteredDevOrOldBuildCrashCount} dev/CLI or older-build crash(es) auto-excluded from health penalty` : 'Active game/app crashes'">
          <div class="stat-num" style="font-size:18px;" :style="(report.activeCrashCount || 0) > 0 ? 'color:var(--text-amber);' : 'color:var(--text-emerald);'">
            {{ report.activeCrashCount ?? (report.gameCrashes?.length || 0) }}
          </div>
          <div class="stat-lbl">
            Active Game Crashes
            <span v-if="report.filteredDevOrOldBuildCrashCount" style="color:var(--text-dim);">({{ report.filteredDevOrOldBuildCrashCount }} Dev/Old Ignored)</span>
          </div>
        </div>
        <div class="stat-tile" style="padding:8px 10px;cursor:pointer;" @click="subTab = 'stability'">
          <div class="stat-num" style="font-size:18px;" :style="(report.systemStability?.kp41Last24h + report.systemStability?.tdrLast24h + report.systemStability?.wheaLast24h) > 0 ? 'color:var(--text-rose);' : 'color:var(--text-emerald);'">
            {{ (report.systemStability?.kp41Last24h || 0) + (report.systemStability?.tdrLast24h || 0) + (report.systemStability?.wheaLast24h || 0) }}
          </div>
          <div class="stat-lbl">Reboots / TDR / WHEA (Last 24h)</div>
        </div>
        <div class="stat-tile" style="padding:8px 10px;cursor:pointer;" @click="subTab = 'audionet'">
          <div class="stat-num" style="font-size:18px;" :style="report.audioDoctor?.defaultIsVirtualHijack ? 'color:var(--text-amber);' : 'color:var(--text-emerald);'">
            {{ report.audioDoctor?.defaultIsVirtualHijack ? 'Hijacked' : (report.audioDoctor?.renderApoHooked ? 'APO Live' : (report.audioDoctor?.isHdmiDirectOutput ? 'TV Direct' : 'Direct')) }}
          </div>
          <div class="stat-lbl">Audio &amp; Equalizer APO</div>
        </div>
        <div class="stat-tile" style="padding:8px 10px;cursor:pointer;" @click="subTab = 'audionet'">
          <div class="stat-num" style="font-size:18px;" :style="report.networkDoctor?.hasActiveNic ? 'color:var(--text-emerald);' : 'color:var(--text-rose);'">
            {{ report.networkDoctor?.hasActiveNic ? 'Online' : 'Offline' }}
          </div>
          <div class="stat-lbl">Gateway &amp; RTSS ({{ report.networkDoctor?.rtssRunning ? 'RTSS On' : 'RTSS Off' }})</div>
        </div>
        <div class="stat-tile" style="padding:8px 10px;cursor:pointer;" @click="subTab = 'bist'">
          <div class="stat-num" style="font-size:18px;" :style="(report.runtimeFaultBus?.unresolvedCount || 0) > 0 || (bistReport?.failedCount || 0) > 0 ? 'color:var(--text-rose);' : 'color:var(--text-emerald);'">
            {{ bistReport ? `${(bistReport.passedCount || 0) + (bistReport.autoHealedCount || 0)}/${bistReport.totalProbes}` : 'Ready' }} • {{ report.runtimeFaultBus?.unresolvedCount || 0 }} Fault
          </div>
          <div class="stat-lbl">Live BIST &amp; Fault Bus</div>
        </div>
        <div class="stat-tile" style="padding:8px 10px;cursor:pointer;" @click="subTab = 'apphealth'">
          <div class="stat-num" style="font-size:18px;" :style="(report.appSelfHealth?.frontendErrorCount + report.appSelfHealth?.corruptedConfigFiles?.length) > 0 ? 'color:var(--text-amber);' : 'color:var(--text-emerald);'">
            {{ report.appSelfHealth?.validConfigFiles || 0 }} OK / {{ report.appSelfHealth?.frontendErrorCount || 0 }} Err
          </div>
          <div class="stat-lbl">App Configs &amp; UI Errors</div>
        </div>
      </div>
    </div>

    <!-- Repair Feedback Strip -->
    <div
      v-if="lastRepairResult"
      class="explain-box"
      :style="{ marginBottom: '12px', borderColor: lastRepairResult.ok ? 'var(--emerald)' : 'var(--rose)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '8px' }"
    >
      <span :style="{ color: lastRepairResult.ok ? 'var(--text-emerald)' : 'var(--text-rose)' }">{{ lastRepairResult.text }}</span>
      <button class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="lastRepairResult = null" title="Close"><BreezeIcon name="x" :size="11" /></button>
    </div>

    <!-- Pillar Sub-Navigation -->
    <div class="btn-row" style="margin-bottom:12px;">
      <button class="chip" :class="{ active: subTab === 'findings' }" @click="subTab = 'findings'">
        Active Findings &amp; 1-Click Repairs ({{ report?.findings?.length || 0 }})
      </button>
      <button class="chip" :class="{ active: subTab === 'workbench' }" @click="subTab = 'workbench'">
        Fix My Problem — Zero-LLM Workbench (11 Wizards • Audio/Input • Preflight • Undo)
      </button>
      <button class="chip" :class="{ active: subTab === 'bist' }" @click="subTab = 'bist'">
        Live Self-Test (BIST) &amp; Fault Bus ({{ (bistReport?.totalProbes || 0) }} Probes • {{ report?.runtimeFaultBus?.unresolvedCount || 0 }} Faults)
      </button>
      <button class="chip" :class="{ active: subTab === 'crashes' }" @click="subTab = 'crashes'">
        Game &amp; App Crash Decoder ({{ report?.gameCrashes?.length || 0 }})
      </button>
      <button class="chip" :class="{ active: subTab === 'stability' }" @click="subTab = 'stability'">
        PC Stability, BSOD, TDR &amp; Storage ({{ report?.systemStability?.events?.length || 0 }})
      </button>
      <button class="chip" :class="{ active: subTab === 'audionet' }" @click="subTab = 'audionet'">
        Audio / Equalizer APO &amp; Network
      </button>
      <button class="chip" :class="{ active: subTab === 'apphealth' }" @click="subTab = 'apphealth'">
        Internal App Profiler &amp; UI Error Catcher
      </button>
    </div>

    <!-- ================================================================ -->
    <!-- PILLAR VIEW 1: ACTIVE FINDINGS & QUARANTINED HOOK DLL VAULT      -->
    <!-- ================================================================ -->
    <div v-if="subTab === 'findings'" style="display:flex;flex-direction:column;gap:10px;">
      <div v-if="(report?.findings?.length || 0) > 0 || (report?.acknowledgedFindings?.length || 0) > 0" class="card accent-emerald" style="padding:9px 12px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
        <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap;font-size:12px;">
          <span v-if="(report?.findings || []).some(f => f.fixAction && f.fixAction !== 'reboot_to_uefi_bios' && f.fixAction !== 'open_discord_voice_settings')">
            <strong>{{ report.findings.filter(f => f.fixAction && f.fixAction !== 'reboot_to_uefi_bios' && f.fixAction !== 'open_discord_voice_settings').length }}</strong> silent 1-click auto-repair(s) ready.
          </span>
          <span v-else style="color:var(--text-muted);">
            Review active findings below — apply 1-click repairs or acknowledge intentional settings.
          </span>
          <label v-if="(report?.acknowledgedFindings?.length || 0) > 0" style="display:inline-flex;align-items:center;gap:5px;font-size:11.5px;color:var(--text-cyan);cursor:pointer;">
            <input type="checkbox" v-model="showAcknowledged" />
            Show Acknowledged ({{ report.acknowledgedFindings.length }})
          </label>
        </div>
        <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
          <button
            v-if="(report?.findings || []).some(f => f.id?.startsWith('crash_'))"
            class="btn btn-sm btn-cyan"
            :disabled="!!busyKey"
            @click="dismissAllHistoricalCrashes"
          >
            Dismiss Historical Crashes
          </button>
          <button
            v-if="(report?.acknowledgedCount || 0) > 0"
            class="btn btn-sm btn-amber"
            :disabled="!!busyKey"
            @click="clearAllAcknowledgedFindings"
          >
            Restore Acknowledged ({{ report.acknowledgedCount }})
          </button>
          <button
            v-if="(report?.findings || []).some(f => f.fixAction && f.fixAction !== 'reboot_to_uefi_bios' && f.fixAction !== 'open_discord_voice_settings' && f.fixAction !== 'gpu_safe_quiet' && f.fixAction !== 'uninstall_harmful_bloatware')"
            class="btn btn-sm btn-emerald"
            :disabled="!!busyKey"
            @click="fixAllAutoRepairableFindings"
          >
            <BreezeIcon name="zap" :size="12" /> Fix All Auto-Repairable Findings
          </button>
        </div>
      </div>
      <div v-if="!report?.findings?.length" class="card accent-emerald" style="padding:16px;">
        <strong style="color:var(--text-emerald);font-size:13.5px;">Zero Active Faults Across All 6 Diagnostic Pillars</strong>
        <div style="font-size:12px;color:var(--text-muted);margin-top:4px;">
          No active unresolved game crashes, 0 Kernel-Power 41 / GPU TDR 4101 / WHEA hardware faults in the last 24h, physical audio endpoint active, IPv4 gateway healthy, all JSON configs verified, 0 UI errors, and 0 background runtime faults.
        </div>
      </div>

      <div v-for="f in (report?.findings || [])" :key="f.id" class="card accent-teal" style="padding:12px 14px;">
        <div style="display:flex;justify-content:space-between;align-items:flex-start;gap:10px;flex-wrap:wrap;">
          <div style="flex:1;min-width:260px;">
            <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:4px;">
              <span class="badge" :class="sevBadge(f.severity)">{{ sevLabel(f.severity) }}</span>
              <span class="badge" :class="sevBadge(f.severity)">{{ healthImpactLabel(f.severity) }}</span>
              <span class="badge badge-teal">{{ f.domain }}</span>
              <strong style="font-size:13px;color:var(--text-main);">{{ f.title }}</strong>
              <span v-if="f.timestamp" style="font-size:11px;color:var(--text-dim);">{{ f.timestamp }}</span>
            </div>
            <div style="font-size:12px;color:var(--text-muted);margin-bottom:3px;">
              <strong>What happened:</strong> {{ f.whatHappened }}
            </div>
            <div style="font-size:12px;color:var(--text-cyan);">
              <strong>Exact Root Cause:</strong> {{ f.exactCause }}
            </div>
          </div>
          <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
            <button
              v-if="f.fixAction"
              class="btn btn-sm btn-emerald"
              :disabled="!!busyKey"
              @click="runRepair(f.fixAction, f.fixParams || {}, f.id)"
            >
              <BreezeIcon name="zap" :size="12" /> {{ busyKey === f.id ? 'Applying…' : (f.fixLabel || '1-Click Fix') }}
            </button>
            <button
              v-if="f.canDismiss !== false"
              class="btn btn-sm btn-cyan"
              :disabled="!!busyKey"
              @click="acknowledgeFinding(f, true)"
              title="Acknowledge or dismiss so historical logs or intentional settings don't penalize your live Health Score (reversible anytime)"
            >
              {{ f.dismissLabel || 'Acknowledge' }}
            </button>
          </div>
        </div>
      </div>

      <template v-if="showAcknowledged && report?.acknowledgedFindings?.length">
        <div
          v-for="af in report.acknowledgedFindings"
          :key="'ack-' + af.id"
          class="card"
          style="padding:10px 14px;opacity:0.7;border-left:3px solid var(--cyan);"
        >
          <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
            <div>
              <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                <span class="badge badge-cyan">ACKNOWLEDGED</span>
                <span class="badge badge-teal">{{ af.domain }}</span>
                <strong style="font-size:12.4px;color:var(--text-main);">{{ af.title }}</strong>
              </div>
              <div style="font-size:11.4px;color:var(--text-muted);margin-top:2px;">{{ af.exactCause }}</div>
            </div>
            <button class="btn btn-sm btn-amber" :disabled="!!busyKey" @click="acknowledgeFinding(af, false)">
              Restore to Active
            </button>
          </div>
        </div>
      </template>

      <!-- Quarantined Mod / Hook DLLs Undo Vault -->
      <div v-if="report?.quarantinedDlls?.length" class="card accent-amber" style="padding:12px 14px;">
        <div class="card-title">
          <span>Quarantined Game Mod / Overlay Hook DLLs (1-Click Undoable)</span>
          <div class="btn-row">
            <span class="badge badge-amber">{{ report.quarantinedDlls.length }}</span>
            <button class="btn btn-sm btn-amber" :disabled="!!busyKey" @click="restoreAllQuarantinedDlls">Restore All Quarantined DLLs</button>
          </div>
        </div>
        <div style="display:flex;flex-direction:column;gap:6px;">
          <div v-for="q in report.quarantinedDlls" :key="q.id" style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;padding:6px 10px;border-radius:6px;background:var(--surface-row);">
            <div style="font-size:11.8px;">
              <strong>{{ q.gameExe || 'Game' }}</strong> — <code>{{ q.originalPath }}</code>
              <span style="color:var(--text-dim);margin-left:6px;">({{ q.quarantinedAt }})</span>
            </div>
            <button class="btn btn-sm btn-amber" :disabled="!!busyKey" @click="runRepair('restore_quarantined_dll', { id: q.id }, q.id)">
              <BreezeIcon name="undo" :size="12" /> Restore DLL
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- PILLAR VIEW 2: GAME & APP CRASH ROOT-CAUSE DECODER (14 DAYS)     -->
    <!-- ================================================================ -->
    <div v-else-if="subTab === 'crashes'" style="display:flex;flex-direction:column;gap:8px;">
      <div class="card accent-teal" style="padding:11px 14px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <span style="font-size:12px;color:var(--text-muted);">
          Decodes Windows <code>Application Error (1000)</code>, <code>Application Hang (1002)</code> &amp; Unreal Engine 4/5 <code>CrashContext.runtime-xml</code> <code>GPUCrash</code> reports (German/Turkish/English Windows).
        </span>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" :disabled="!!busyKey" @click="runRepair('install_vcredist', {}, 'vc_manual')">Repair VC++ 2015–2022 (x64/x86)</button>
          <button class="btn btn-sm btn-cyan" :disabled="!!busyKey" @click="runRepair('install_directx', {}, 'dx_manual')">Repair DirectX Runtime</button>
          <button class="btn btn-sm btn-lime" :disabled="!!busyKey" @click="runRepair('clear_shader_cache', {}, 'sc_manual')">Clear GPU Shader Cache</button>
        </div>
      </div>

      <div v-if="!report?.gameCrashes?.length" class="card accent-teal" style="padding:16px;color:var(--text-emerald);">
        No application or game crashes recorded in Windows Event Log over the last 14 days.
      </div>

      <div v-for="(c, idx) in (report?.gameCrashes || [])" :key="c.id || idx" class="card accent-teal" style="padding:11px 14px;" :style="{ opacity: (c.supersededByNewerBuild || c.acknowledged || c.targetKind === 'dev_cli') ? 0.72 : 1 }">
        <div style="display:flex;justify-content:space-between;align-items:flex-start;gap:10px;flex-wrap:wrap;">
          <div style="flex:1;min-width:260px;">
            <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:4px;">
              <span class="badge" :class="c.supersededByNewerBuild ? 'badge-emerald' : (c.targetKind === 'dev_cli' ? 'badge-cyan' : (c.hoursAgo <= 24 ? 'badge-rose' : 'badge-gold'))">
                {{ c.supersededByNewerBuild ? 'Resolved in Update' : c.kind }}
              </span>
              <span class="badge badge-teal">{{ c.domain || 'Game Crash' }}</span>
              <strong style="font-size:13px;color:var(--text-main);">{{ c.exeName }}</strong>
              <span class="badge badge-purple">Fault Module: {{ c.faultModule }}</span>
              <span class="badge badge-cyan">{{ c.exceptionCode }}</span>
              <span v-if="c.acknowledged" class="badge badge-emerald">Dismissed</span>
              <span v-else-if="c.targetKind === 'dev_cli' || c.supersededByNewerBuild" class="badge badge-emerald">0 Health Penalty</span>
              <span style="font-size:11px;color:var(--text-dim);">{{ c.time }} ({{ c.hoursAgo }}h ago)</span>
            </div>
            <div style="font-size:12px;color:var(--text-cyan);margin-bottom:2px;">
              <strong>Root Cause:</strong> {{ c.rootCause }}
            </div>
            <div v-if="c.exePath" style="font-size:11px;color:var(--text-dim);word-break:break-all;">
              Exe: {{ c.exePath }}<template v-if="c.faultModulePath"> • Module: {{ c.faultModulePath }}</template>
            </div>
          </div>
          <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
            <button
              v-if="c.fixAction"
              class="btn btn-sm btn-emerald"
              :disabled="!!busyKey"
              @click="runRepair(c.fixAction, c.fixParams || {}, c.id || `cr_${idx}`)"
            >
              {{ c.fixLabel || '1-Click Fix' }}
            </button>
            <button
              v-if="c.id && !c.supersededByNewerBuild && c.targetKind !== 'dev_cli'"
              class="btn btn-sm"
              :class="c.acknowledged ? 'btn-amber' : 'btn-cyan'"
              :disabled="!!busyKey"
              @click="acknowledgeFinding({ id: c.id, title: `${c.exeName} ${c.kind}`, domain: c.domain || 'Game Crash' }, !c.acknowledged)"
            >
              {{ c.acknowledged ? 'Restore' : 'Dismiss' }}
            </button>
          </div>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- PILLAR VIEW 3: PC STABILITY, BSOD, GPU TDR 4101, WHEA & STORAGE  -->
    <!-- ================================================================ -->
    <div v-else-if="subTab === 'stability'" style="display:flex;flex-direction:column;gap:8px;">
      <div v-if="report?.systemStability?.minidumps?.length" class="card accent-rose" style="padding:11px 14px;">
        <div class="card-title">
          <span>Windows BSOD Minidump Files (<code>C:\Windows\Minidump</code>)</span>
          <span class="badge badge-rose">{{ report.systemStability.minidumps.length }}</span>
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:6px;">
          <span v-for="md in report.systemStability.minidumps" :key="md.fileName" class="badge badge-teal">
            {{ md.fileName }} • {{ md.createdAt }} ({{ md.sizeKb }} KB)
          </span>
        </div>
      </div>

      <div v-if="!report?.systemStability?.events?.length" class="card accent-teal" style="padding:16px;color:var(--text-emerald);">
        Zero Kernel-Power 41, BugCheck BSOD, Display TDR 4101, WHEA, or Disk/NVMe timeout events in the last 14 days!
      </div>

      <div v-for="(ev, idx) in (report?.systemStability?.events || [])" :key="idx" class="card accent-teal" style="padding:11px 14px;">
        <div style="display:flex;justify-content:space-between;align-items:flex-start;gap:10px;flex-wrap:wrap;">
          <div style="flex:1;min-width:260px;">
            <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:3px;">
              <span class="badge" :class="sevBadge(ev.severity)">{{ ev.provider }} ({{ ev.eventId }})</span>
              <strong style="font-size:12.8px;color:var(--text-main);">{{ ev.summary }}</strong>
              <span style="font-size:11px;color:var(--text-dim);">{{ ev.time }} ({{ ev.hoursAgo }}h ago)</span>
            </div>
            <div style="font-size:12px;color:var(--text-muted);">{{ ev.rootCause }}</div>
          </div>
          <button v-if="ev.fixAction" class="btn btn-sm btn-emerald" :disabled="!!busyKey" @click="runRepair(ev.fixAction, {}, `st_${idx}`)">
            {{ ev.fixLabel }}
          </button>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- PILLAR VIEW 4: AUDIO / EQUALIZER APO HOOKS & NETWORK DOCTOR      -->
    <!-- ================================================================ -->
    <div v-else-if="subTab === 'audionet'" class="grid-2">
      <div class="card accent-cyan">
        <div class="card-title">
          <span>Audio Default &amp; Equalizer APO Endpoint Hook Doctor</span>
          <span class="badge" :class="report?.audioDoctor?.defaultIsVirtualHijack ? 'badge-amber' : 'badge-emerald'">
            {{ report?.audioDoctor?.defaultIsVirtualHijack ? 'Hijack Warning' : 'Healthy' }}
          </span>
        </div>
        <div style="font-size:12px;display:flex;flex-direction:column;gap:6px;margin-bottom:10px;">
          <div><strong>Default Output:</strong> {{ report?.audioDoctor?.defaultRenderName || 'None' }}</div>
          <div><strong>Default Mic:</strong> {{ report?.audioDoctor?.defaultCaptureName || 'None' }}</div>
          <div>
            <strong>Equalizer APO Installed:</strong> {{ report?.audioDoctor?.eqApoInstalled ? 'Yes' : 'No' }}
            <template v-if="report?.audioDoctor?.eqApoInstalled">
              • Output Hook: <strong :style="{ color: report.audioDoctor.renderApoHooked ? 'var(--text-emerald)' : 'var(--text-amber)' }">{{ report.audioDoctor.renderApoHooked ? 'Active (FxProperties EACD2258)' : 'Not Hooked on this Output' }}</strong>
              • Mic Hook: <strong :style="{ color: report.audioDoctor.captureApoHooked ? 'var(--text-emerald)' : 'var(--text-amber)' }">{{ report.audioDoctor.captureApoHooked ? 'Active' : 'Not Hooked' }}</strong>
            </template>
          </div>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" :disabled="!!busyKey" @click="runRepair('fix_audio_default_hijack', {}, 'aud_def')">Restore Physical Headset Default</button>
          <button v-if="report?.audioDoctor?.eqApoInstalled" class="btn btn-sm btn-cyan" @click="runRepair('open_eq_apo_configurator', {}, 'apo_cfg')">Open Equalizer APO Configurator</button>
        </div>
      </div>

      <div class="card accent-emerald">
        <div class="card-title">
          <span>Network Gateway, DNS &amp; Telemetry Subsystem Doctor</span>
          <span class="badge" :class="report?.networkDoctor?.hasActiveNic ? 'badge-emerald' : 'badge-rose'">
            {{ report?.networkDoctor?.hasActiveNic ? 'IPv4 Connected' : 'Offline' }}
          </span>
        </div>
        <div style="font-size:12px;display:flex;flex-direction:column;gap:6px;margin-bottom:10px;">
          <div><strong>Active Adapter:</strong> {{ report?.networkDoctor?.activeNicName || 'None' }}</div>
          <div><strong>Default Gateway:</strong> {{ report?.networkDoctor?.gatewayIp || '—' }}</div>
          <div><strong>GPU Silicon Telemetry:</strong> {{ report?.networkDoctor?.telemetryBackend }} • <strong>RTSS Hook:</strong> {{ report?.networkDoctor?.rtssRunning ? 'Running' : 'Stopped' }}</div>
          <div><strong>qBittorrent v5.3+ WebUI + No-Seed INI:</strong> {{ report?.networkDoctor?.qbitConfigured ? 'Configured & Ready' : 'Not Configured' }}</div>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" :disabled="!!busyKey" @click="runRepair('flush_dns_and_sockets', {}, 'dns_fl')">Flush DNS Resolver Cache</button>
          <button v-if="!report?.networkDoctor?.rtssRunning" class="btn btn-sm btn-emerald" @click="runRepair('start_rtss', {}, 'st_rtss')">Start RTSS</button>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- ZERO-LLM SELF-SERVICE TROUBLESHOOTING WORKBENCH                  -->
    <!-- ================================================================ -->
    <TroubleshootingWorkbenchPanel v-else-if="subTab === 'workbench'" @repaired="loadReport(true)" />

    <!-- ================================================================ -->
    <!-- PILLAR VIEW 6: LIVE HARDWARE & SUBSYSTEM BIST + FAULT BUS        -->
    <!-- ================================================================ -->
    <div v-else-if="subTab === 'bist'" style="display:flex;flex-direction:column;gap:10px;">
      <div class="card accent-teal">
        <div class="card-title">
          <span>Live Hardware &amp; Subsystem Built-In Self-Test (BIST)</span>
          <div class="btn-row" style="flex-wrap:wrap;">
            <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:5px;cursor:pointer;" title="When unchecked, BIST runs strictly read-only without auto-healing">
              <input type="checkbox" v-model="bistAutoHeal" /> Auto-Heal
            </label>
            <button class="btn btn-sm btn-teal" :disabled="bistLoading" @click="runLiveBist(true)">
              <BreezeIcon name="activity" :size="12" /> {{ bistLoading ? 'Running All 10 Probes…' : 'Run All 10 Live Probes + API Sweep' }}
            </button>
            <button class="btn btn-sm btn-cyan" :disabled="bistLoading" @click="runLiveBist(false)">
              <BreezeIcon name="zap" :size="12" /> Fast Hardware Probe Only
            </button>
            <button v-if="(bistReport?.probes || []).some(p => p.fixAction && (p.status === 'fail' || p.status === 'warn'))" class="btn btn-sm btn-emerald" :disabled="!!busyKey" @click="repairAllFailedProbes">
              Auto-Repair All Flagged Probes
            </button>
          </div>
        </div>
        <div style="font-size:12px;color:var(--text-muted);margin-bottom:10px;">
          Actively exercises real Windows subsystems in zero-side-effect dry-run mode (15 ms silent WASAPI MixFormat stream, hidden offscreen GDI check, FileSystemWatcher round-trip, Win32 global hotkeys, PE emulator bitness, JSON integrity, and 17 live API contracts). Also runs automatically after startup and after waking from Sleep!
        </div>

        <div v-if="bistReport" style="display:flex;flex-direction:column;gap:6px;">
          <div style="font-size:12px;margin-bottom:4px;display:flex;justify-content:space-between;flex-wrap:wrap;gap:6px;">
            <strong :style="{ color: bistReport.ok ? 'var(--text-emerald)' : 'var(--text-rose)' }">{{ bistReport.summary }}</strong>
            <span style="color:var(--text-dim);">Ran {{ bistReport.timestamp }} ({{ bistReport.totalDurationMs }} ms)</span>
          </div>
          <div
            v-for="p in (bistReport.probes || [])"
            :key="p.id"
            style="padding:8px 10px;border-radius:7px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;"
          >
            <div style="flex:1;min-width:240px;">
              <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                <span class="badge" :class="bistBadge(p.status)">{{ String(p.status || '').toUpperCase() }}</span>
                <span class="badge badge-cyan">{{ p.category }}</span>
                <strong style="font-size:12.4px;color:var(--text-main);">{{ p.name }}</strong>
                <span style="font-size:11px;color:var(--text-dim);">{{ p.durationMs }} ms</span>
              </div>
              <div v-if="p.detail" style="font-size:11.6px;color:var(--text-muted);margin-top:3px;">{{ p.detail }}</div>
              <div v-if="p.error" style="font-size:11.6px;color:var(--text-rose);margin-top:2px;"><strong>Error:</strong> {{ p.error }}</div>
            </div>
            <div class="btn-row" style="gap:4px;">
              <button class="btn btn-sm btn-cyan" :disabled="bistLoading" @click="runLiveBist(p.id === 'internal_api_contract_sweep', p.id)" title="Re-run only this single BIST probe">Run Probe</button>
              <button
                v-if="p.fixAction && (p.status === 'fail' || p.status === 'warn')"
                class="btn btn-sm btn-emerald"
                :disabled="!!busyKey"
                @click="runRepair(p.fixAction, {}, p.id)"
              >
                <BreezeIcon name="zap" :size="12" /> {{ p.fixLabel || 'Auto-Repair' }}
              </button>
            </div>
          </div>
        </div>
        <div v-else style="font-size:12px;color:var(--text-dim);padding:6px 0;">
          Click <strong>Run All 10 Live Probes + API Sweep</strong> to test every hardware &amp; software subsystem live right now (or wait 12s after startup for the automatic silent check).
        </div>
      </div>

      <!-- Runtime Fault Bus (Zero Silent Exceptions) -->
      <div class="card" :class="(report?.runtimeFaultBus?.unresolvedCount || 0) > 0 ? 'accent-rose' : 'accent-emerald'">
        <div class="card-title">
          <span>Runtime Fault Bus &amp; Background Exception Trap</span>
          <div class="btn-row">
            <span class="badge" :class="report?.runtimeFaultBus?.trapsInstalled ? 'badge-emerald' : 'badge-amber'">
              Global Traps {{ report?.runtimeFaultBus?.trapsInstalled ? 'Armed' : 'Standby' }}
            </span>
            <span class="badge badge-cyan">
              {{ report?.runtimeFaultBus?.unresolvedCount || 0 }} Active • {{ report?.runtimeFaultBus?.totalAutoHealed || 0 }} Auto-Healed
            </span>
            <button
              v-if="(report?.runtimeFaultBus?.faults || []).some(f => !f.resolved && f.autoFixAction)"
              class="btn btn-sm btn-emerald"
              :disabled="!!busyKey"
              @click="repairAllActiveFaults"
            >Auto-Repair All Active Faults</button>
            <button
              v-if="(report?.runtimeFaultBus?.faults || []).some(f => f.resolved)"
              class="btn btn-sm btn-cyan"
              :disabled="!!busyKey"
              @click="clearFaultBus(true)"
            >Clear Resolved Only</button>
            <button
              v-if="(report?.runtimeFaultBus?.faults?.length || 0) > 0"
              class="btn btn-sm btn-amber"
              :disabled="!!busyKey"
              @click="clearFaultBus(false)"
            >Clear All Faults</button>
          </div>
        </div>

        <div v-if="!(report?.runtimeFaultBus?.faults?.length)" style="font-size:12px;color:var(--text-emerald);">
          Zero background C#, audio, WinForms STA, or unobserved Task exceptions captured this session.
        </div>
        <div v-else style="display:flex;flex-direction:column;gap:6px;">
          <div
            v-for="f in report.runtimeFaultBus.faults"
            :key="f.id"
            style="padding:7px 10px;border-radius:7px;background:var(--surface-row);border:1px solid var(--border-subtle);font-size:11.6px;"
          >
            <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
              <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                <span class="badge" :class="f.resolved ? 'badge-emerald' : sevBadge(f.severity)">{{ f.resolved ? 'RESOLVED' : f.severity.toUpperCase() }}</span>
                <span class="badge badge-purple">{{ f.subsystem }}</span>
                <strong>{{ f.operation }}</strong>
                <span style="color:var(--text-dim);">({{ f.exceptionType }} • {{ f.count }}× • {{ f.timestamp }})</span>
              </div>
              <div class="btn-row" style="gap:4px;">
                <button v-if="!f.resolved && f.autoFixAction" class="btn btn-sm btn-emerald" :disabled="!!busyKey" @click="runRepair(f.autoFixAction, {}, f.id)">1-Click Repair</button>
                <button v-if="!f.resolved" class="btn btn-sm btn-teal" :disabled="!!busyKey" @click="resolveSingleFault(f.id)">Resolve</button>
                <button class="btn btn-sm btn-cyan" @click="copyFaultTrace(f)">Copy</button>
                <button class="btn btn-sm btn-rose" :disabled="!!busyKey" @click="dismissSingleFault(f.id)">Dismiss</button>
              </div>
            </div>
            <div style="margin-top:3px;color:var(--text-main);">{{ f.message }}</div>
            <div v-if="f.hint" style="margin-top:2px;color:var(--text-cyan);">{{ f.hint }}</div>
            <div v-if="f.resolvedNote" style="margin-top:2px;color:var(--text-emerald);">✓ {{ f.resolvedNote }}</div>
          </div>
        </div>

        <div v-if="report?.runtimeFaultBus?.autoHeals?.length" style="margin-top:10px;border-top:1px solid var(--border-subtle);padding-top:8px;">
          <div style="font-size:11.8px;font-weight:700;color:var(--text-cyan);margin-bottom:5px;">Automatic Watchdog Self-Heals ({{ report.runtimeFaultBus.autoHeals.length }})</div>
          <div v-for="h in report.runtimeFaultBus.autoHeals.slice(0, 8)" :key="h.id" style="font-size:11.4px;color:var(--text-muted);margin-bottom:3px;">
            <span class="badge badge-cyan" style="margin-right:5px;">{{ h.subsystem }}</span>
            <strong>[{{ h.timestamp }}]</strong> {{ h.message }}
          </div>
        </div>
      </div>
    </div>

    <!-- ================================================================ -->
    <!-- PILLAR VIEW 5: INTERNAL APP PROFILER, CONFIGS & UI ERROR CATCHER -->
    <!-- ================================================================ -->
    <div v-else-if="subTab === 'apphealth'" style="display:flex;flex-direction:column;gap:10px;">
      <div class="card accent-purple">
        <div class="card-title">
          <span>Internal App Self-Profiler &amp; JSON Config Integrity</span>
          <span class="badge badge-cyan">
            Uptime {{ report?.appSelfHealth?.uptimeMin }} min • RAM {{ report?.appSelfHealth?.workingSetMb }} MB • {{ report?.appSelfHealth?.totalApiCalls }} API calls ({{ report?.appSelfHealth?.totalApiErrors }} err)
          </span>
        </div>
        <div style="font-size:12px;color:var(--text-muted);margin-bottom:8px;">
          Verified <strong>{{ report?.appSelfHealth?.validConfigFiles || 0 }}</strong> JSON config/state files in <code>ControlCenter\</code>
          (Corrupted: <strong>{{ report?.appSelfHealth?.corruptedConfigFiles?.length || 0 }}</strong>) •
          Captured Vue/JS Runtime Errors: <strong>{{ report?.appSelfHealth?.frontendErrorCount || 0 }}</strong>.
        </div>

        <div v-if="report?.appSelfHealth?.topRoutesByLatency?.length" style="overflow-x:auto;">
          <table style="width:100%;border-collapse:collapse;font-size:11.8px;">
            <thead>
              <tr style="text-align:left;color:var(--text-dim);border-bottom:1px solid var(--border-subtle);">
                <th style="padding:5px 8px;">API Route</th>
                <th style="padding:5px 8px;">Calls</th>
                <th style="padding:5px 8px;">Avg Latency</th>
                <th style="padding:5px 8px;">Max Latency</th>
                <th style="padding:5px 8px;">Errors</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="r in report.appSelfHealth.topRoutesByLatency" :key="r.route" style="border-bottom:1px solid var(--border-subtle);">
                <td style="padding:5px 8px;font-family:monospace;">{{ r.route }}</td>
                <td style="padding:5px 8px;">{{ r.calls }}</td>
                <td style="padding:5px 8px;" :style="{ color: r.avgMs > 450 ? 'var(--text-amber)' : 'var(--text-emerald)' }">{{ r.avgMs }} ms</td>
                <td style="padding:5px 8px;">{{ r.maxMs }} ms</td>
                <td style="padding:5px 8px;" :style="{ color: r.errors > 0 ? 'var(--text-rose)' : 'var(--text-dim)' }">{{ r.errors }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <div v-if="report?.appSelfHealth?.frontendErrors?.length" class="card accent-rose">
        <div class="card-title"><span>Captured Frontend Vue / JS Runtime Errors</span></div>
        <div v-for="(ue, idx) in report.appSelfHealth.frontendErrors" :key="idx" style="padding:6px 10px;border-radius:6px;background:var(--surface-row);margin-bottom:6px;font-size:11.5px;">
          <div><strong>[{{ ue.time }} • {{ ue.source }} • {{ ue.tab }}]</strong> {{ ue.message }}</div>
          <div v-if="ue.stack" style="font-family:monospace;color:var(--text-dim);margin-top:2px;white-space:pre-wrap;">{{ ue.stack }}</div>
        </div>
      </div>

      <div v-if="report?.appSelfHealth?.recentSlowOrFailedApis?.length" class="card accent-amber">
        <div class="card-title"><span>Recent Slow (&gt;450 ms) or Failed HTTP Calls</span></div>
        <div v-for="(sa, idx) in report.appSelfHealth.recentSlowOrFailedApis" :key="idx" style="padding:5px 10px;border-radius:6px;background:var(--surface-row);margin-bottom:5px;font-size:11.5px;display:flex;justify-content:space-between;gap:8px;flex-wrap:wrap;">
          <span><strong>[{{ sa.time }}]</strong> <code>{{ sa.route }}</code> → HTTP {{ sa.status }} ({{ sa.elapsedMs }} ms)</span>
          <span style="color:var(--text-amber);">{{ sa.kind }} {{ sa.detail }}</span>
        </div>
      </div>
    </div>

    <!-- Safe 2-Step UEFI BIOS Reboot & Resizable BAR / SAM Guided Modal -->
    <div v-if="uefiConfirmModal" class="modal-backdrop" @click.self="uefiConfirmModal = null" style="z-index:1220;">
      <div class="modal-box card accent-amber" style="max-width:580px;width:94vw;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:10px;">
          <strong style="font-size:14.5px;color:var(--text-main);">
            Enable Full Resizable BAR / Smart Access Memory — {{ uefiConfirmModal.boardLabel }}
          </strong>
          <button class="btn btn-sm btn-rose" @click="uefiConfirmModal = null" title="Cancel"><BreezeIcon name="x" :size="13" /></button>
        </div>

        <div class="card accent-emerald" style="padding:9px 12px;margin-bottom:10px;font-size:12px;">
          <strong style="color:var(--text-emerald);">Windows Prerequisites Verified Ready:</strong>
          <div style="color:var(--text-muted);margin-top:2px;">{{ uefiConfirmModal.preCheck }}</div>
        </div>

        <div style="font-size:12.2px;color:var(--text-main);line-height:1.55;margin-bottom:12px;">
          <div style="color:var(--text-muted);margin-bottom:6px;">
            Motherboard PCIe BAR size is hardware-locked in UEFI Setup during boot. Clicking <strong>Confirm &amp; Reboot to UEFI BIOS</strong> runs <code>shutdown /r /fw /t 6</code> so your PC boots straight into the BIOS screen automatically (no need to mash <code>Del</code> or <code>F2</code>):
          </div>
          <div v-if="uefiConfirmModal.guide" style="background:var(--surface-row);border:1px solid var(--border);border-radius:8px;padding:10px 12px;white-space:pre-line;">
            {{ uefiConfirmModal.guide }}
          </div>
          <div v-else style="background:var(--surface-row);border:1px solid var(--border);border-radius:8px;padding:10px 12px;">
            <div><strong>1.</strong> Switch UEFI to <strong>Advanced Mode</strong> (<code>F6</code> on ASRock / <code>F7</code> on ASUS &amp; MSI / <code>F2</code> on Gigabyte).</div>
            <div><strong>2.</strong> Open <strong>Advanced → PCI / Subsystem Configuration</strong>.</div>
            <div><strong>3.</strong> Set <strong>Above 4G Decoding = Enabled</strong> and <strong>Re-Size BAR Support = Enabled</strong> (keep <code>Boot → CSM = Disabled</code>).</div>
            <div><strong>4.</strong> Press <code>F10</code> (<strong>Save Changes &amp; Exit</strong>) — Windows will boot with full VRAM BAR unlocked!</div>
          </div>
        </div>

        <div class="btn-row" style="justify-content:flex-end;gap:8px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" @click="copyUefiSteps">
            <BreezeIcon name="copy" :size="12" /> Copy Steps (For Phone)
          </button>
          <button class="btn btn-sm btn-rose" @click="uefiConfirmModal = null">Cancel</button>
          <button
            class="btn btn-sm btn-amber btn-solid"
            :disabled="busyKey === 'uefi_confirm'"
            @click="runRepair('reboot_to_uefi_bios', { confirmed: 'true' }, 'uefi_confirm')"
          >
            <BreezeIcon name="zap" :size="12" /> {{ busyKey === 'uefi_confirm' ? 'Scheduling Reboot…' : 'Confirm & Reboot Straight Into UEFI BIOS (6s)' }}
          </button>
        </div>
      </div>
    </div>
  </section>
</template>
