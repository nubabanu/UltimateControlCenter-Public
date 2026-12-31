<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { api, notify, switchTab, loadDashboard } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const deck = ref(null);
const loading = ref(false);
const busyKey = ref('');
const showStatePillars = ref(true);
const showProblems = ref(true);
const showTodos = ref(true);
const feedbackBanner = ref(null);
const uefiModal = ref(null);

const readinessBadgeClass = computed(() => {
  const s = deck.value?.readinessScore ?? 100;
  if (s >= 92 && (deck.value?.problemsCount || 0) === 0) return 'badge-emerald';
  if (s >= 72) return 'badge-amber';
  return 'badge-rose';
});

const deckAccentClass = computed(() => {
  if (!deck.value) return 'accent-cyan';
  if ((deck.value.problemsCount || 0) > 0) {
    const hasCrit = (deck.value.problemsToFix || []).some(p => p.severity === 'critical');
    return hasCrit ? 'accent-rose' : 'accent-amber';
  }
  if ((deck.value.optimizationsCount || 0) > 0) return 'accent-cyan';
  return 'accent-emerald';
});

function pillarStatusBadge(st) {
  if (st === 'optimal') return 'badge-emerald';
  if (st === 'critical') return 'badge-rose';
  return 'badge-amber';
}

function pillarBorderColor(st) {
  if (st === 'optimal') return 'var(--emerald)';
  if (st === 'critical') return 'var(--rose)';
  return 'var(--amber)';
}

function sevBadge(sev) {
  if (sev === 'critical') return 'badge-rose';
  if (sev === 'warn') return 'badge-amber';
  return 'badge-cyan';
}

function sevLabel(sev) {
  if (sev === 'critical') return 'Critical';
  if (sev === 'warn') return 'Warning';
  return 'Info';
}

async function dismissTodo(td) {
  const targetId = td?.dismissId || td?.id;
  if (!targetId || busyKey.value) return;
  busyKey.value = `ack_${targetId}`;
  try {
    const r = await api('/api/overview/command-deck/action', {
      action: 'acknowledge',
      fixSource: 'acknowledge_finding',
      id: targetId,
      title: td.title,
      domain: td.category
    });
    if (r?.deck?.ok) deck.value = r.deck;
    else await loadCommandDeck(true);
    notify(r?.message || 'Advisory snoozed.');
  } finally {
    busyKey.value = '';
  }
}

async function loadCommandDeck(force = false) {
  loading.value = true;
  try {
    const r = await api(`/api/overview/command-deck${force ? '?refresh=1' : ''}`);
    if (r?.ok) {
      deck.value = r;
    }
  } catch (e) {
    notify(`Could not load Home Command Deck: ${e?.message || e}`, true);
  } finally {
    loading.value = false;
  }
}

async function runDeckAction(action, fixSource = '', fixParams = {}, key = '') {
  if (!action || busyKey.value) return;
  if (fixSource === 'navigate') {
    switchTab(action);
    return;
  }
  if (fixSource === 'doctor_uefi' && fixParams?.confirmed !== 'true') {
    uefiModal.value = {
      boardLabel: fixParams?.boardLabel || 'Motherboard UEFI',
      preCheck: fixParams?.preCheck || 'UEFI Boot Ready • GPT Ready • GPU Driver SAM Ready',
      guide: fixParams?.guide || 'Advanced → PCI Configuration → Above 4G Decoding = Enabled & Re-Size BAR Support = Enabled → F10 Save & Exit'
    };
    return;
  }

  busyKey.value = key || action;
  try {
    const payload = {
      action,
      fixSource: fixSource === 'doctor_uefi' ? 'doctor' : fixSource,
      params: fixParams || {},
      ...(fixParams || {})
    };
    const r = await api('/api/overview/command-deck/action', payload);
    if (r?.deck?.ok) deck.value = r.deck;
    else await loadCommandDeck(true);

    feedbackBanner.value = { ok: r?.ok !== false, text: r?.message || 'Completed.' };
    notify(r?.message || 'Action completed.', r?.ok === false);
    if (fixSource === 'doctor_uefi' && r?.ok !== false) uefiModal.value = null;
    if (r?.navigateTab) switchTab(r.navigateTab);
    loadDashboard(true);
  } catch (e) {
    feedbackBanner.value = { ok: false, text: e?.message || String(e) };
    notify(`Action failed: ${e?.message || e}`, true);
  } finally {
    busyKey.value = '';
  }
}

async function dismissProblem(p) {
  if (!p?.id || busyKey.value) return;
  busyKey.value = `ack_${p.id}`;
  try {
    const r = await api('/api/overview/command-deck/action', {
      action: 'acknowledge',
      fixSource: 'acknowledge_finding',
      id: p.id,
      title: p.title,
      domain: p.category
    });
    if (r?.deck?.ok) deck.value = r.deck;
    else await loadCommandDeck(true);
    notify(r?.message || 'Finding acknowledged.');
  } finally {
    busyKey.value = '';
  }
}

async function copyUefiGuide() {
  if (!uefiModal.value) return;
  const txt = [
    `${uefiModal.value.boardLabel} — Enable Full Resizable BAR / Smart Access Memory:`,
    uefiModal.value.preCheck,
    uefiModal.value.guide
  ].filter(Boolean).join('\n');
  try {
    await navigator.clipboard.writeText(txt);
    notify('Copied UEFI BIOS steps to clipboard!');
  } catch {
    notify('Clipboard unavailable.', true);
  }
}

function onRefreshLedger() {
  loadCommandDeck(true);
}

onMounted(() => {
  loadCommandDeck(false);
  window.addEventListener('ucc-refresh-ledger', onRefreshLedger);
});

onUnmounted(() => {
  window.removeEventListener('ucc-refresh-ledger', onRefreshLedger);
});
</script>

<template>
  <div class="card hcd-shell" :class="deckAccentClass" style="margin-bottom:14px;">
    <!-- Top Hero Readiness & 1-Click Command Header -->
    <div class="hcd-header">
      <div style="display:flex;align-items:center;gap:9px;flex-wrap:wrap;min-width:0;">
        <BreezeIcon name="activity" :size="16" style="color:var(--emerald);" />
        <strong style="font-size:13.8px;color:var(--text-main);">Rig, Hardware &amp; Peripherals Command Deck</strong>
        <span v-if="deck" class="badge" :class="readinessBadgeClass" style="font-size:11.8px;padding:3px 9px;">
          Readiness {{ deck.readinessScore }} / 100
        </span>
        <span
          v-if="deck && deck.missingPoints > 0 && deck.scoreBreakdown"
          class="badge"
          :class="deck.problemsCount > 0 ? 'badge-rose' : 'badge-amber'"
          title="Exact Readiness point deductions from 100/100"
        >
          {{ deck.scoreBreakdown }}
        </span>
        <span v-if="deck" class="badge badge-teal">
          {{ deck.readyPillarsCount }}/{{ deck.totalPillarsCount }} Pillars Optimal
        </span>
        <span v-if="deck && deck.problemsCount > 0" class="badge badge-rose">
          {{ deck.problemsCount }} Problem(s) to Fix
        </span>
        <span v-if="deck && deck.optimizationsCount > 0" class="badge badge-amber">
          {{ deck.optimizationsCount }} Optimization(s) Ready
        </span>
      </div>

      <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
        <button
          v-if="deck && deck.safeOneClickCount > 0"
          class="btn btn-sm btn-emerald btn-solid"
          :disabled="!!busyKey || loading"
          @click="runDeckAction('make_rig_ready_safe', 'batch', {}, 'batch_safe')"
        >
          <BreezeIcon name="zap" :size="12" />
          {{ busyKey === 'batch_safe' ? 'Fixing & Optimizing…' : `1-Click Fix & Optimize All Safe Items (${deck.safeOneClickCount})` }}
        </button>
        <button
          v-if="deck && deck.uacPendingCount > 0"
          class="btn btn-sm btn-amber btn-solid"
          :disabled="!!busyKey || loading"
          @click="runDeckAction('unlock_all_uac_hardware', 'unlock_all_uac_hardware', {}, 'batch_uac')"
        >
          <BreezeIcon name="zap" :size="12" />
          {{ busyKey === 'batch_uac' ? 'Applying Hardware Shield…' : '1-Click Hardware, USB & Black-Screen Shield (UAC)' }}
        </button>
        <button class="btn btn-sm btn-teal" @click="showStatePillars = !showStatePillars">
          {{ showStatePillars ? '▾ Hide Live State' : '▸ Show Live State' }}
        </button>
        <button class="btn btn-sm btn-cyan" :disabled="loading || !!busyKey" @click="loadCommandDeck(true)">
          <BreezeIcon name="refresh" :size="12" /> {{ loading ? 'Scanning…' : 'Re-Scan Rig' }}
        </button>
        <button class="btn btn-sm btn-purple" @click="switchTab('tab-doctor')">
          Full Doctor &amp; Undo →
        </button>
      </div>
    </div>

    <div v-if="deck" class="hcd-subline">
      <span>{{ deck.headline }}</span>
      <span style="color:var(--text-dim);font-size:11px;">Checked {{ deck.scannedAt }} ({{ deck.scanDurationMs }} ms)</span>
    </div>
    <div v-else style="font-size:12px;color:var(--text-muted);padding:4px 0;">
      Auditing CPU, GPU, Display, HDR, Headset, Microphone, Mouse/Keyboard, Controllers, USB &amp; Crash Logs…
    </div>

    <!-- Action Feedback Strip -->
    <div
      v-if="feedbackBanner"
      class="explain-box"
      :style="{ marginTop: '8px', marginBottom: '4px', borderColor: feedbackBanner.ok ? 'var(--emerald)' : 'var(--rose)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '8px' }"
    >
      <span :style="{ color: feedbackBanner.ok ? 'var(--text-emerald)' : 'var(--text-rose)' }">{{ feedbackBanner.text }}</span>
      <button class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="feedbackBanner = null"><BreezeIcon name="x" :size="11" /></button>
    </div>

    <template v-if="deck">
      <!-- ============================================================== -->
      <!-- 1. LIVE HARDWARE & PERIPHERALS CURRENT STATE (6 PILLAR CARDS)  -->
      <!-- ============================================================== -->
      <div v-if="showStatePillars && deck.statePillars?.length" class="hcd-pillars-grid">
        <div
          v-for="p in deck.statePillars"
          :key="p.id"
          class="hcd-pillar-card"
          :style="{ borderLeft: `3px solid ${pillarBorderColor(p.status)}` }"
          @click="p.targetTab && switchTab(p.targetTab)"
          :title="`Click to open ${p.title}`"
        >
          <div class="hcd-pillar-top">
            <div style="display:flex;align-items:center;gap:6px;min-width:0;">
              <BreezeIcon :name="p.icon || 'zap'" :size="13" style="color:var(--text-cyan);" />
              <strong style="font-size:12px;color:var(--text-main);">{{ p.title }}</strong>
            </div>
            <span class="badge" :class="pillarStatusBadge(p.status)" style="font-size:10px;padding:1px 6px;">{{ p.badge }}</span>
          </div>
          <div class="hcd-pillar-val">{{ p.primaryValue }}</div>
          <div class="hcd-pillar-subs">
            <div v-for="(line, li) in (p.subDetails || [])" :key="li" class="hcd-pillar-subline">• {{ line }}</div>
          </div>
        </div>
      </div>

      <!-- ============================================================== -->
      <!-- 2. PROBLEMS, CRASHES & ERRORS TO FIX NOW                       -->
      <!-- ============================================================== -->
      <div v-if="deck.problemsToFix?.length" class="hcd-section">
        <div class="hcd-sec-bar">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <span class="badge badge-rose">Problems, Crashes &amp; Conflicts to Fix ({{ deck.problemsToFix.length }})</span>
            <span style="font-size:11.4px;color:var(--text-muted);">
              Detected crashes, whole-PC reboots, black-screen risks, memory leaks &amp; peripheral conflicts — fix directly below.
            </span>
          </div>
          <button class="btn btn-sm btn-rose" @click="showProblems = !showProblems">
            {{ showProblems ? '▾ Collapse' : '▸ Expand' }}
          </button>
        </div>

        <div v-if="showProblems" class="hcd-items-list">
          <div
            v-for="prob in deck.problemsToFix"
            :key="prob.id"
            class="hcd-item"
            :style="{ borderLeft: `3px solid ${prob.severity === 'critical' ? 'var(--rose)' : 'var(--amber)'}` }"
          >
            <div class="hcd-item-row">
              <div style="flex:1;min-width:250px;">
                <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:3px;">
                  <span class="badge" :class="sevBadge(prob.severity)">{{ sevLabel(prob.severity) }}</span>
                  <span v-if="prob.pointImpact > 0" class="badge badge-emerald">{{ prob.pointBadge || `+${prob.pointImpact} pts` }}</span>
                  <span class="badge badge-teal">{{ prob.category }}</span>
                  <strong style="font-size:12.5px;color:var(--text-main);">{{ prob.title }}</strong>
                </div>
                <div v-if="prob.whatHappened" style="font-size:11.5px;color:var(--text-muted);margin-bottom:2px;">
                  <strong>What happened:</strong> {{ prob.whatHappened }}
                </div>
                <div v-if="prob.rootCause" style="font-size:11.5px;color:var(--text-cyan);">
                  <strong>Exact Root Cause:</strong> {{ prob.rootCause }}
                </div>
              </div>

              <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
                <button
                  v-if="prob.fixAction"
                  class="btn btn-sm btn-emerald"
                  :disabled="!!busyKey"
                  @click="runDeckAction(prob.fixAction, prob.fixSource, { findingId: prob.id, ...(prob.fixParams || {}) }, prob.id)"
                >
                  <BreezeIcon name="zap" :size="12" />
                  {{ busyKey === prob.id ? 'Fixing…' : (prob.fixLabel || '1-Click Fix') }}
                </button>
                <button
                  v-if="prob.secondaryAction"
                  class="btn btn-sm btn-teal"
                  :disabled="!!busyKey"
                  @click="runDeckAction(prob.secondaryAction, prob.fixSource, { findingId: prob.id, ...(prob.fixParams || {}) }, `${prob.id}_alt`)"
                >
                  {{ busyKey === `${prob.id}_alt` ? 'Applying…' : prob.secondaryLabel }}
                </button>
                <button
                  v-if="prob.canDismiss"
                  class="btn btn-sm btn-cyan"
                  :disabled="!!busyKey"
                  @click="dismissProblem(prob)"
                  title="Acknowledge or dismiss (reversible anytime in Diagnostics & Rollback)"
                >
                  {{ prob.dismissLabel || 'Acknowledge' }}
                </button>
                <button
                  v-if="prob.targetTab"
                  class="btn btn-sm btn-purple"
                  @click="switchTab(prob.targetTab)"
                >
                  Details →
                </button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- ============================================================== -->
      <!-- 3. THINGS TO DO FOR OPTIMAL PERFORMANCE & OPTIMAL EXPERIENCE   -->
      <!-- ============================================================== -->
      <div v-if="deck.thingsToDo?.length" class="hcd-section">
        <div class="hcd-sec-bar">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <span class="badge badge-amber">Things to Do for Optimal Performance &amp; Experience ({{ deck.thingsToDo.length }})</span>
            <span style="font-size:11.4px;color:var(--text-muted);">
              Hardware, OS, Display Hz, 1:1 Esports Mouse/Keyboard, USB Peripherals, Audio &amp; Essential Kit optimizations tailored to this PC.
            </span>
          </div>
          <button class="btn btn-sm btn-cyan" @click="showTodos = !showTodos">
            {{ showTodos ? '▾ Collapse' : '▸ Expand' }}
          </button>
        </div>

        <div v-if="showTodos" class="hcd-items-list">
          <div
            v-for="td in deck.thingsToDo"
            :key="td.id"
            class="hcd-item"
            style="border-left:3px solid var(--cyan);"
          >
            <div class="hcd-item-row">
              <div style="flex:1;min-width:250px;">
                <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:3px;">
                  <span class="badge" :class="td.requiresUac ? 'badge-amber' : 'badge-cyan'">{{ td.badge }}</span>
                  <span v-if="td.pointImpact > 0" class="badge badge-emerald">{{ td.pointBadge || `+${td.pointImpact} pts` }}</span>
                  <span class="badge badge-teal">{{ td.category }}</span>
                  <strong style="font-size:12.4px;color:var(--text-main);">{{ td.title }}</strong>
                </div>
                <div style="font-size:11.4px;color:var(--text-muted);margin-bottom:2px;">
                  <strong>Current:</strong> {{ td.currentState }}
                  <span style="margin:0 5px;color:var(--text-emerald);">→</span>
                  <strong style="color:var(--text-emerald);">Optimal:</strong> {{ td.optimalTarget }}
                </div>
                <div style="font-size:11.3px;color:var(--text-dim);">
                  {{ td.benefit }}
                </div>
              </div>

              <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
                <button
                  v-if="td.fixAction"
                  class="btn btn-sm"
                  :class="td.requiresUac ? 'btn-amber' : 'btn-emerald'"
                  :disabled="!!busyKey"
                  @click="runDeckAction(td.fixAction, td.fixSource, td.fixParams || {}, td.id)"
                >
                  <BreezeIcon name="zap" :size="12" />
                  {{ busyKey === td.id ? 'Applying…' : td.fixLabel }}
                </button>
                <button
                  v-if="td.canDismiss"
                  class="btn btn-sm btn-teal"
                  :disabled="!!busyKey"
                  @click="dismissTodo(td)"
                  title="Snooze this optional hardware/BIOS advisory (reversible anytime in Diagnostics & Rollback)"
                >
                  {{ td.dismissLabel || 'Snooze' }}
                </button>
                <button
                  v-if="td.targetTab && td.fixSource !== 'navigate'"
                  class="btn btn-sm btn-cyan"
                  @click="switchTab(td.targetTab)"
                >
                  Open Studio →
                </button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- ============================================================== -->
      <!-- 4. ALL-CLEAR CELEBRATION BANNER WHEN 0 PROBLEMS & 0 TODOS      -->
      <!-- ============================================================== -->
      <div v-if="!deck.problemsToFix?.length && !deck.thingsToDo?.length" class="hcd-all-clear">
        <span class="badge badge-emerald">100% Ready to Go</span>
        <span>All Hardware, Peripherals, Display Hz/HDR, 1:1 Mouse/Keyboard, Audio/Mic, Black-Screen Shield &amp; OS Settings are optimal — zero errors or pending tasks!</span>
      </div>
    </template>

    <!-- Guided 2-Step UEFI BIOS Resizable BAR Modal -->
    <div v-if="uefiModal" class="modal-backdrop" @click.self="uefiModal = null" style="z-index:1220;">
      <div class="modal-box card accent-amber" style="max-width:560px;width:94vw;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:10px;">
          <strong style="font-size:14.2px;color:var(--text-main);">
            Enable Full Resizable BAR / Smart Access Memory — {{ uefiModal.boardLabel }}
          </strong>
          <button class="btn btn-sm btn-rose" @click="uefiModal = null"><BreezeIcon name="x" :size="13" /></button>
        </div>
        <div class="card accent-emerald" style="padding:8px 11px;margin-bottom:10px;font-size:11.8px;">
          <strong style="color:var(--text-emerald);">Windows Prerequisites Ready:</strong>
          <div style="color:var(--text-muted);margin-top:2px;">{{ uefiModal.preCheck }}</div>
        </div>
        <div style="background:var(--surface-row);border:1px solid var(--border);border-radius:8px;padding:10px 12px;font-size:12px;white-space:pre-line;margin-bottom:12px;">
          {{ uefiModal.guide }}
        </div>
        <div class="btn-row" style="justify-content:flex-end;gap:8px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" @click="copyUefiGuide">
            <BreezeIcon name="copy" :size="12" /> Copy Steps (For Phone)
          </button>
          <button class="btn btn-sm btn-rose" @click="uefiModal = null">Cancel</button>
          <button
            class="btn btn-sm btn-amber btn-solid"
            :disabled="busyKey === 'uefi_go'"
            @click="runDeckAction('reboot_to_uefi_bios', 'doctor_uefi', { confirmed: 'true' }, 'uefi_go')"
          >
            <BreezeIcon name="zap" :size="12" /> Confirm &amp; Reboot Straight Into UEFI BIOS (6s)
          </button>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.hcd-shell {
  padding: 12px 14px;
}
.hcd-header {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
}
.hcd-subline {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  font-size: 11.8px;
  color: var(--text-muted);
  margin-top: 5px;
}
.hcd-pillars-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(265px, 1fr));
  gap: 8px;
  margin-top: 10px;
}
.hcd-pillar-card {
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 8px 10px;
  cursor: pointer;
  transition: border-color 0.14s ease, transform 0.14s ease;
}
.hcd-pillar-card:hover {
  border-color: var(--cyan);
}
.hcd-pillar-top {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 6px;
  margin-bottom: 4px;
}
.hcd-pillar-val {
  font-size: 12px;
  font-weight: 700;
  color: var(--text-main);
  margin-bottom: 4px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.hcd-pillar-subs {
  display: flex;
  flex-direction: column;
  gap: 2px;
}
.hcd-pillar-subline {
  font-size: 11px;
  color: var(--text-muted);
  line-height: 1.35;
}
.hcd-section {
  margin-top: 11px;
  padding-top: 10px;
  border-top: 1px solid var(--border-subtle);
}
.hcd-sec-bar {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  margin-bottom: 8px;
}
.hcd-items-list {
  display: flex;
  flex-direction: column;
  gap: 7px;
}
.hcd-item {
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 8px 11px;
}
.hcd-item-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
}
.hcd-all-clear {
  margin-top: 10px;
  padding: 8px 11px;
  border-radius: var(--radius);
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  display: flex;
  align-items: center;
  gap: 9px;
  flex-wrap: wrap;
  font-size: 11.8px;
  color: var(--text-main);
}
</style>
