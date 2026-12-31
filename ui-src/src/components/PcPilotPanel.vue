<script setup>
import { ref, onMounted, onUnmounted } from 'vue';
import { TOKEN, api, notify } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const activeTab = ref('control'); // control | safety | provider | resume | queue
const loading = ref(false);
const saving = ref(false);
const status = ref(null);
const runs = ref([]);
const queueEnabled = ref(false);
const queueItems = ref([]);

const goalInput = ref('');
const selectedPlaybook = ref('desktop');
const choreGoal = ref('');
const chorePlaybook = ref('desktop');

const cfgDraft = ref({
  enabled: false,
  safetyPreset: 'Balanced',
  prePerceptionPrivacyShield: true,
  useLocalPiiPlaceholders: true,
  strictDraftBeforeSubmit: true,
  failClosedUnlabeledVisionClicks: true,
  failClosedFormEnterSubmit: true,
  allowAutoFileDelete: false,
  allowAutoRegistryWrite: false,
  allowAutoPowerShell: false,
  allowElevatedRunAsPowerShell: false,
  preferredProviderMode: 'auto',
  customGatewayUrl: '',
  customGatewayApiKey: '',
  customGatewayModel: '',
  allowCloudEdgeFallback: false,
  maxStepsPerMission: 20,
  cornerAbortEnabled: true,
  autoPauseWhileGaming: true
});

const resumeDraft = ref({
  fullName: '',
  email: '',
  phone: '',
  location: '',
  linkedInUrl: '',
  gitHubUrl: '',
  portfolioUrl: '',
  summaryText: '',
  rolePreferences: ''
});

const liveSteps = ref([]);
const providerDirty = ref(false);
const resumeDirty = ref(false);
let eventSource = null;

function syncConfigFromStatus(snap, forceConfig = false) {
  if (!snap?.config) return;
  if (forceConfig || !providerDirty.value) {
    cfgDraft.value = { ...cfgDraft.value, ...snap.config };
  } else {
    cfgDraft.value.enabled = snap.config.enabled;
    cfgDraft.value.safetyPreset = snap.config.safetyPreset;
  }
  queueEnabled.value = !!snap.choreQueueEnabled;
  if (snap.activeRun?.steps) {
    liveSteps.value = snap.activeRun.steps.slice(-25);
  }
}

async function loadAll(includeForms = false) {
  loading.value = true;
  try {
    const reqs = [
      api('/api/pilot/status'),
      api('/api/pilot/missions/history'),
      api('/api/pilot/queue')
    ];
    if (includeForms || !resumeDirty.value) {
      reqs.push(api('/api/pilot/resume-profile'));
    }
    const [st, hist, q, resProf] = await Promise.all(reqs);
    if (st?.ok) {
      status.value = st;
      syncConfigFromStatus(st, includeForms);
    }
    if (hist?.ok && Array.isArray(hist.runs)) runs.value = hist.runs;
    if (q?.ok) {
      queueEnabled.value = !!q.enabled;
      queueItems.value = Array.isArray(q.items) ? q.items : [];
    }
    if (resProf?.ok && resProf.profile && (includeForms || !resumeDirty.value)) {
      resumeDraft.value = { ...resumeDraft.value, ...resProf.profile };
    }
  } catch (err) {
    notify(`Failed to load PC Pilot status: ${err?.message || err}`, true);
  } finally {
    loading.value = false;
  }
}

function connectSse() {
  disconnectSse();
  try {
    const es = new EventSource(`/api/pilot/events?token=${encodeURIComponent(TOKEN)}`);
    es.onmessage = (ev) => {
      try {
        const msg = JSON.parse(ev.data);
        if (msg.type === 'snapshot' && msg.data?.ok) {
          status.value = msg.data;
          syncConfigFromStatus(msg.data);
        } else if (msg.type === 'step' && msg.data?.entry) {
          liveSteps.value = [...liveSteps.value.slice(-29), msg.data.entry];
        } else if (msg.type === 'approval_required' || msg.type === 'approval_resolved' || msg.type === 'mission_started' || msg.type === 'mission_finished' || msg.type === 'kill_switch' || msg.type === 'config_updated' || msg.type === 'queue_updated') {
          loadAll();
        }
      } catch {}
    };
    eventSource = es;
  } catch {}
}

function disconnectSse() {
  if (eventSource) {
    try { eventSource.close(); } catch {}
    eventSource = null;
  }
}

async function saveConfigPatch(patch, toastMsg = 'PC Pilot settings saved.') {
  saving.value = true;
  try {
    const r = await api('/api/pilot/config', patch);
    if (r?.ok && r.status) {
      status.value = r.status;
      syncConfigFromStatus(r.status);
      notify(toastMsg);
    } else {
      notify(r?.message || 'Could not update PC Pilot settings.', true);
    }
  } catch (err) {
    notify(`Save error: ${err?.message || err}`, true);
  } finally {
    saving.value = false;
  }
}

async function toggleMasterEnabled() {
  const next = !cfgDraft.value.enabled;
  await saveConfigPatch(
    { enabled: next },
    next
      ? 'PC Pilot enabled — Ctrl+Alt+Space HUD & Ctrl+Alt+Esc Kill-Switch registered.'
      : 'PC Pilot disabled — global hotkeys unregistered.'
  );
}

async function selectSafetyPreset(preset) {
  if (preset === 'FullControl') {
    const ok = await askConfirm({
      title: 'Enable FullControl Autonomy Preset?',
      message: 'FullControl auto-approves form clicks, Recycle Bin deletions, HKCU registry edits, and guarded PowerShell without pausing at Tier 2. The non-overridable safety floor (Ctrl+Alt+Esc Kill-Switch, CAPTCHA human pause, anti-cheat window refusal, anti-brick guard, and Portable ZIP exclusion) always remains active.',
      danger: true
    });
    if (!ok) return;
  }
  await saveConfigPatch({ safetyPreset: preset }, `Safety preset set to ${preset}.`);
}

async function toggleRule(key) {
  const nextVal = !cfgDraft.value[key];
  if ((key === 'allowElevatedRunAsPowerShell' || key === 'allowAutoPowerShell') && nextVal) {
    const ok = await askConfirm({
      title: 'Enable PowerShell Automation Rule?',
      message: 'Allowing automated PowerShell commands still enforces the hardened Admin Safety Floor and native Windows UAC prompts when elevated.',
      danger: true
    });
    if (!ok) return;
  }
  await saveConfigPatch({ [key]: nextVal }, 'Safety rule updated (Custom preset).');
}

async function applyLocalPreset(mode) {
  if (mode === 'litellm') {
    cfgDraft.value.preferredProviderMode = 'custom_gateway';
    cfgDraft.value.customGatewayUrl = 'http://127.0.0.1:4000/v1';
    cfgDraft.value.customGatewayModel = 'ucc-fast';
    providerDirty.value = true;
    notify('Filled Local LiteLLM Gateway (:4000 / ucc-fast). Enter your gateway key (if required) and click Save.');
  } else if (mode === 'qwen4') {
    cfgDraft.value.preferredProviderMode = 'custom_gateway';
    cfgDraft.value.customGatewayUrl = 'http://127.0.0.1:8081/v1';
    cfgDraft.value.customGatewayModel = 'Qwen4-35B-A3B-Heretic-v3-Local';
    providerDirty.value = true;
    notify('Filled Local Qwen4-35B Heretic-v3 (:8081). Click Save to persist (works 100% offline with zero key).');
  }
}

async function saveProviderSettings() {
  await saveConfigPatch({
    preferredProviderMode: cfgDraft.value.preferredProviderMode,
    customGatewayUrl: cfgDraft.value.customGatewayUrl,
    customGatewayApiKey: cfgDraft.value.customGatewayApiKey,
    customGatewayModel: cfgDraft.value.customGatewayModel,
    allowCloudEdgeFallback: cfgDraft.value.allowCloudEdgeFallback,
    maxStepsPerMission: Number(cfgDraft.value.maxStepsPerMission || 20),
    cornerAbortEnabled: cfgDraft.value.cornerAbortEnabled,
    autoPauseWhileGaming: cfgDraft.value.autoPauseWhileGaming
  }, 'Provider and execution settings saved.');
  providerDirty.value = false;
}

async function clearGatewayKey() {
  await saveConfigPatch({ clearCustomGatewayApiKey: true }, 'Custom gateway API key cleared.');
  providerDirty.value = false;
}

async function saveResumeProfile() {
  saving.value = true;
  try {
    const r = await api('/api/pilot/resume-profile', resumeDraft.value);
    if (r?.ok && r.profile) {
      resumeDraft.value = { ...resumeDraft.value, ...r.profile };
      resumeDirty.value = false;
      notify('Local-only resume profile saved (excluded from Portable ZIP exports).');
    }
  } catch (err) {
    notify(`Resume save error: ${err?.message || err}`, true);
  } finally {
    saving.value = false;
  }
}

async function startMission() {
  const goal = goalInput.value.trim();
  if (!goal) {
    notify('Enter a goal for PC Pilot first.', true);
    return;
  }
  liveSteps.value = [];
  const r = await api('/api/pilot/missions/start', {
    goal,
    playbook: selectedPlaybook.value,
    source: 'ui'
  });
  notify(r?.message || 'Mission dispatched.', !r?.ok);
  if (r?.ok) goalInput.value = '';
}

async function triggerKillSwitch() {
  const r = await api('/api/pilot/missions/kill', { reason: 'ui_kill_button' });
  notify(r?.message || 'Kill-Switch activated.', !r?.ok);
}

async function respondApproval(approved) {
  const approvalId = status.value?.pendingApproval?.approvalId;
  if (!approvalId) return;
  const endpoint = approved ? '/api/pilot/missions/approve' : '/api/pilot/missions/deny';
  const r = await api(endpoint, { approvalId });
  notify(r?.message || (approved ? 'Approved.' : 'Denied.'), !r?.ok);
}

async function addChore() {
  const goal = choreGoal.value.trim();
  if (!goal) return;
  const r = await api('/api/pilot/queue/add', { goal, playbook: chorePlaybook.value });
  if (r?.ok) {
    queueItems.value = r.items || [];
    choreGoal.value = '';
    notify('Background chore added.');
  }
}

async function removeChore(id) {
  const r = await api('/api/pilot/queue/remove', { id });
  if (r?.ok) queueItems.value = r.items || [];
}

async function toggleChoreQueue() {
  const next = !queueEnabled.value;
  const r = await api('/api/pilot/queue/toggle', { enabled: next });
  if (r?.ok) {
    queueEnabled.value = !!r.enabled;
    notify(queueEnabled.value ? 'Background Chore Queue enabled (auto-pauses while gaming).' : 'Background Chore Queue paused.');
  }
}

async function installZeroUacAdminTask() {
  const ok = await askConfirm({
    title: 'Install Zero-UAC Admin Launcher Task?',
    message: 'Registers an official Windows Scheduled Task (UCC_Elevated_Launcher, RunLevel=Highest) on THIS PC using one Windows UAC confirmation. Security note: only install this on your personal trusted PC — any process able to modify files in this portable folder could invoke the elevated task. Portable Friend ZIPs always remain Standard User (asInvoker).',
    danger: true
  });
  if (!ok) return;
  saving.value = true;
  try {
    const r = await api('/api/pilot/admin/install-task', {});
    if (r?.status) status.value = r.status;
    notify(r?.message || 'Admin launcher task updated.', !r?.ok);
  } finally {
    saving.value = false;
  }
}

async function removeZeroUacAdminTask() {
  saving.value = true;
  try {
    const r = await api('/api/pilot/admin/remove-task', {});
    if (r?.status) status.value = r.status;
    notify(r?.message || 'Admin launcher task removed.', !r?.ok);
  } finally {
    saving.value = false;
  }
}

async function relaunchElevated() {
  const ok = await askConfirm({
    title: 'Relaunch Ultimate Control Center as Administrator?',
    message: 'Restarts UCC with full Windows Administrator privileges so PC Pilot can drive elevated installers/windows and run admin PowerShell with zero extra UAC prompts.',
    danger: false
  });
  if (!ok) return;
  saving.value = true;
  try {
    const r = await api('/api/pilot/admin/relaunch-elevated', {});
    notify(r?.message || 'Relaunch requested.', !r?.ok);
  } finally {
    saving.value = false;
  }
}

onMounted(() => {
  loadAll(true);
  connectSse();
});

onUnmounted(() => {
  disconnectSse();
});
</script>

<template>
  <div class="card accent-cyan pilot-panel">
    <div class="pilot-header">
      <div class="pilot-title-group">
        <BreezeIcon name="cpu" :size="18" style="color:var(--cyan);" />
        <div>
          <div class="pilot-title">PC Pilot &amp; Jarvis — Portable Hybrid Full-PC Control</div>
          <div class="pilot-sub">
            100% Pure In-App C# (.NET 11) • Layer 1 Tools → Layer 2 Windows UIA → Layer 3 Set-of-Mark Vision
          </div>
        </div>
      </div>

      <div class="pilot-header-actions">
        <span class="pill" :class="cfgDraft.enabled ? 'pill-green' : 'pill-muted'">
          {{ cfgDraft.enabled ? 'Pilot Active' : 'Pilot Disabled (Opt-In)' }}
        </span>
        <span class="pill" :class="status?.isElevated ? 'pill-green' : 'pill-muted'">
          {{ status?.isElevated ? 'Admin Active (Zero UAC)' : 'Standard User' }}
        </span>
        <span v-if="status?.fullscreenGameActive" class="pill pill-amber">Fullscreen Game Active</span>
        <button class="btn btn-sm" :class="cfgDraft.enabled ? 'btn-amber' : 'btn-teal'" :disabled="saving" @click="toggleMasterEnabled">
          <BreezeIcon :name="cfgDraft.enabled ? 'pause' : 'play'" :size="12" />
          {{ cfgDraft.enabled ? 'Disable PC Pilot' : 'Enable PC Pilot' }}
        </button>
        <button class="btn btn-sm btn-crimson" @click="triggerKillSwitch" title="Immediate &lt;50ms abort + release all modifier keys">
          <BreezeIcon name="square" :size="12" /> KILL (Ctrl+Alt+Esc)
        </button>
      </div>
    </div>

    <div class="pilot-hotkeys-bar">
      <span><strong>HUD:</strong> Ctrl+Alt+Space ({{ status?.hotkeys?.hudRegistered ? 'Registered' : 'Unregistered' }})</span>
      <span><strong>Kill-Switch:</strong> Ctrl+Alt+Esc ({{ status?.hotkeys?.killSwitchRegistered ? 'Registered' : 'Unregistered' }})</span>
      <span><strong>Smart Voice Jarvis:</strong> Ctrl+Alt+V (Wave 5 Deepgram + Local Fallback)</span>
      <span><strong>Safety Preset:</strong> {{ cfgDraft.safetyPreset }}</span>
    </div>
    <div v-if="status?.hotkeys?.conflictWarning" class="pilot-approval-card" style="margin-bottom:8px;">
      <div class="approval-title">
        <BreezeIcon name="alert-triangle" :size="14" />
        {{ status.hotkeys.conflictWarning }}
      </div>
    </div>

    <div class="pilot-subtabs">
      <button class="btn btn-sm" :class="activeTab === 'control' ? 'btn-cyan' : 'btn-ghost'" @click="activeTab = 'control'">
        <BreezeIcon name="play" :size="12" /> Mission Control
      </button>
      <button class="btn btn-sm" :class="activeTab === 'safety' ? 'btn-cyan' : 'btn-ghost'" @click="activeTab = 'safety'">
        <BreezeIcon name="shield" :size="12" /> Safety Presets &amp; Rules
      </button>
      <button class="btn btn-sm" :class="activeTab === 'provider' ? 'btn-cyan' : 'btn-ghost'" @click="activeTab = 'provider'">
        <BreezeIcon name="globe" :size="12" /> LLM &amp; Vision Provider
      </button>
      <button class="btn btn-sm" :class="activeTab === 'resume' ? 'btn-cyan' : 'btn-ghost'" @click="activeTab = 'resume'">
        <BreezeIcon name="info" :size="12" /> Local Resume Profile
      </button>
      <button class="btn btn-sm" :class="activeTab === 'queue' ? 'btn-cyan' : 'btn-ghost'" @click="activeTab = 'queue'">
        <BreezeIcon name="list" :size="12" /> Chore Queue ({{ queueItems.length }})
      </button>
    </div>

    <!-- Embedded Tier-2 Visual Approval Card (always surfaced across subtabs) -->
    <div v-if="status?.pendingApproval" class="pilot-approval-card">
      <div class="approval-left">
        <img v-if="status.pendingApproval.cropPreviewDataUri" :src="status.pendingApproval.cropPreviewDataUri" alt="Target preview" class="approval-crop" />
        <div>
          <div class="approval-title">
            <BreezeIcon name="alert-triangle" :size="14" />
            Approval Required — Step {{ status.pendingApproval.stepNumber }} ({{ status.pendingApproval.actionKind }})
          </div>
          <div class="approval-target">Target: {{ status.pendingApproval.targetSummary }}</div>
          <div class="approval-reason">{{ status.pendingApproval.reason }}</div>
        </div>
      </div>
      <div class="approval-actions">
        <button class="btn btn-sm btn-teal" @click="respondApproval(true)">
          <BreezeIcon name="check" :size="12" /> Approve Step
        </button>
        <button class="btn btn-sm btn-crimson" @click="respondApproval(false)">
          <BreezeIcon name="x" :size="12" /> Deny
        </button>
      </div>
    </div>

    <!-- TAB 1: MISSION CONTROL -->
    <div v-if="activeTab === 'control'" class="pilot-section">
      <div class="playbook-row">
        <button v-for="pb in [
          { id: 'desktop', label: 'Desktop' },
          { id: 'job_draft', label: 'Job Draft' },
          { id: 'find_mod', label: 'Find Mod' },
          { id: 'visual_qa', label: 'Visual QA' }
        ]" :key="pb.id" class="btn btn-sm" :class="selectedPlaybook === pb.id ? 'btn-indigo' : 'btn-ghost'" @click="selectedPlaybook = pb.id">
          {{ pb.label }}
        </button>
      </div>

      <div class="goal-row">
        <input
          v-model="goalInput"
          class="input-dark"
          type="text"
          placeholder="Describe any Windows task, mod setup, job draft, or visual QA audit..."
          @keyup.enter="startMission"
        />
        <button class="btn btn-sm btn-teal" :disabled="!cfgDraft.enabled" @click="startMission">
          <BreezeIcon name="play" :size="12" /> Start Mission
        </button>
      </div>

      <div v-if="status?.activeRun" class="active-run-box">
        <div><strong>Active Mission:</strong> {{ status.activeRun.goal }}</div>
        <div class="muted">Status: {{ status.activeRun.status }} • Step {{ status.activeRun.stepsExecuted }} • {{ status.activeRun.providerUsed || 'planning…' }}</div>
      </div>

      <div v-if="liveSteps.length > 0" class="timeline-box">
        <div class="timeline-title">Live Step Timeline</div>
        <div v-for="(s, idx) in liveSteps" :key="idx" class="timeline-row">
          <span class="step-badge">#{{ s.step }}</span>
          <span class="layer-badge">{{ s.layer }}</span>
          <span class="kind-badge">{{ s.actionKind }}</span>
          <span class="step-detail">{{ s.summary || s.detail }}</span>
        </div>
      </div>

      <div v-if="runs.length > 0" class="history-box">
        <div class="timeline-title">Recent Missions</div>
        <div v-for="r in runs.slice(0, 6)" :key="r.runId" class="history-row">
          <span class="pill" :class="r.status === 'completed' ? 'pill-green' : (r.status === 'killed' ? 'pill-crimson' : 'pill-muted')">{{ r.status }}</span>
          <span class="history-goal">{{ r.goal }}</span>
          <span class="muted">{{ r.stepsExecuted }} steps • {{ r.statusMessage }}</span>
        </div>
      </div>
    </div>

    <!-- TAB 2: SAFETY PRESETS & PER-RULE TOGGLES -->
    <div v-if="activeTab === 'safety'" class="pilot-section">
      <div class="preset-row">
        <button v-for="p in ['Strict', 'Balanced', 'FullControl', 'Custom']" :key="p"
          class="btn btn-sm"
          :class="cfgDraft.safetyPreset === p ? (p === 'FullControl' ? 'btn-amber' : 'btn-cyan') : 'btn-ghost'"
          :disabled="saving"
          @click="selectSafetyPreset(p)">
          {{ p }}
        </button>
      </div>

      <div class="floor-banner">
        <BreezeIcon name="shield" :size="14" />
        <span>
          <strong>Non-Overridable Safety Floor (Always Active):</strong>
          Ctrl+Alt+Esc &lt;50ms Kill-Switch + Modifier Release • CAPTCHA Human Pause • Anti-Cheat Window Refusal • Anti-Brick PowerShell Guard • Portable ZIP Privacy Exclusion.
        </span>
      </div>

      <div class="admin-mode-box">
        <div>
          <div style="font-weight:700;font-size:12.5px;">Full Admin Rights (Optional — Zero UAC Pings on This PC)</div>
          <div class="muted">
            When running as Administrator, PC Pilot inherits full Admin rights for elevated installers, system tools, and PowerShell with zero UAC popups. Portable Friend ZIPs always remain Standard User (asInvoker).
          </div>
        </div>
        <div class="pilot-header-actions">
          <button v-if="!status?.isElevated" class="btn btn-sm btn-teal" :disabled="saving" @click="relaunchElevated">
            <BreezeIcon name="zap" :size="12" /> Relaunch as Administrator
          </button>
          <button v-if="!status?.zeroUacAdminTaskInstalled" class="btn btn-sm btn-indigo" :disabled="saving" @click="installZeroUacAdminTask">
            <BreezeIcon name="shield" :size="12" /> Install Zero-UAC Admin Task
          </button>
          <button v-else class="btn btn-sm btn-ghost" :disabled="saving" @click="removeZeroUacAdminTask">
            <BreezeIcon name="trash" :size="12" /> Remove Zero-UAC Admin Task
          </button>
        </div>
      </div>

      <div class="rules-grid">
        <label class="rule-toggle">
          <input type="checkbox" :checked="cfgDraft.prePerceptionPrivacyShield" @change="toggleRule('prePerceptionPrivacyShield')" />
          <span><strong>Pre-Perception Privacy Shield</strong> — Pause locally before sending password/login/2FA/banking screens to cloud LLMs.</span>
        </label>
        <label class="rule-toggle">
          <input type="checkbox" :checked="cfgDraft.useLocalPiiPlaceholders" @change="toggleRule('useLocalPiiPlaceholders')" />
          <span><strong>Local PII Placeholders</strong> — Substitute &#123;&#123;RESUME_*&#125;&#125; tokens locally right before typing.</span>
        </label>
        <label class="rule-toggle">
          <input type="checkbox" :checked="cfgDraft.strictDraftBeforeSubmit" @change="toggleRule('strictDraftBeforeSubmit')" />
          <span><strong>Strict Draft-Before-Submit</strong> — Pause at Tier 2 before Submit/Apply/Send/Pay/Buy/Delete buttons (EN/TR/DE).</span>
        </label>
        <label class="rule-toggle">
          <input type="checkbox" :checked="cfgDraft.failClosedUnlabeledVisionClicks" @change="toggleRule('failClosedUnlabeledVisionClicks')" />
          <span><strong>Confirm Unlabeled Vision Clicks</strong> — Require confirmation on Vision-only clicks inside browsers, mail, and chat.</span>
        </label>
        <label class="rule-toggle">
          <input type="checkbox" :checked="cfgDraft.failClosedFormEnterSubmit" @change="toggleRule('failClosedFormEnterSubmit')" />
          <span><strong>Confirm Form Enter / Ctrl+Enter</strong> — Pause before sending Enter inside browser forms or messaging apps.</span>
        </label>
        <label class="rule-toggle">
          <input type="checkbox" :checked="cfgDraft.allowAutoFileDelete" @change="toggleRule('allowAutoFileDelete')" />
          <span><strong>Auto Recycle Bin Delete</strong> — Allow recoverable Recycle Bin deletion without Tier-2 confirmation.</span>
        </label>
        <label class="rule-toggle">
          <input type="checkbox" :checked="cfgDraft.allowAutoRegistryWrite" @change="toggleRule('allowAutoRegistryWrite')" />
          <span><strong>Auto HKCU Registry Write</strong> — Allow HKCU-only registry edits (previous value saved in Change Ledger).</span>
        </label>
        <label class="rule-toggle">
          <input type="checkbox" :checked="cfgDraft.allowAutoPowerShell" @change="toggleRule('allowAutoPowerShell')" />
          <span><strong>Auto Guarded PowerShell</strong> — Allow non-elevated PowerShell validated by ValidatePowerShellCommandSafety.</span>
        </label>
        <label class="rule-toggle">
          <input type="checkbox" :checked="cfgDraft.allowElevatedRunAsPowerShell" @change="toggleRule('allowElevatedRunAsPowerShell')" />
          <span><strong>Allow Elevated UAC PowerShell</strong> — Permit native Windows UAC runas elevation (Windows UAC still prompts).</span>
        </label>
      </div>
    </div>

    <!-- TAB 3: FLEXIBLE PER-PC PROVIDER -->
    <div v-if="activeTab === 'provider'" class="pilot-section" @input="providerDirty = true" @change="providerDirty = true">
      <div class="preset-row">
        <span class="muted">1-Click Presets:</span>
        <button class="btn btn-sm btn-cyan" type="button" @click="applyLocalPreset('litellm')">Use Local LiteLLM (:4000)</button>
        <button class="btn btn-sm btn-indigo" type="button" @click="applyLocalPreset('qwen4')">Use Local Qwen4 Heretic (:8081)</button>
      </div>
      <div class="form-grid">
        <label>
          <span>Provider Mode</span>
          <select v-model="cfgDraft.preferredProviderMode" class="input-dark">
            <option value="auto">Auto (Zero-Key UCC Cloud Turbo / Per-PC Gemini &amp; Groq / Local llama.cpp)</option>
            <option value="custom_gateway">Custom OpenAI Gateway (LiteLLM :4000 or Home LAN/Tailscale)</option>
          </select>
        </label>
        <label>
          <span>Max Steps Per Mission</span>
          <input v-model.number="cfgDraft.maxStepsPerMission" type="number" min="1" max="60" class="input-dark" />
        </label>
        <label v-if="cfgDraft.preferredProviderMode === 'custom_gateway'">
          <span>Custom Gateway Base URL</span>
          <input v-model="cfgDraft.customGatewayUrl" type="text" class="input-dark" placeholder="http://127.0.0.1:4000/v1" />
        </label>
        <label v-if="cfgDraft.preferredProviderMode === 'custom_gateway'">
          <span>Custom Gateway Model</span>
          <input v-model="cfgDraft.customGatewayModel" type="text" class="input-dark" placeholder="ucc-fast or Qwen4-35B-A3B-Heretic-v3-Local" />
        </label>
        <label v-if="cfgDraft.preferredProviderMode === 'custom_gateway'">
          <span>Custom Gateway API Key (Masked locally, never in Portable ZIPs)</span>
          <div style="display:flex;gap:6px;">
            <input v-model="cfgDraft.customGatewayApiKey" type="password" class="input-dark" placeholder="Leave blank to keep existing key" />
            <button v-if="status?.hasCustomGatewayApiKey" class="btn btn-sm btn-ghost" @click="clearGatewayKey">Clear Key</button>
          </div>
        </label>
      </div>

      <div class="rules-grid" style="margin-top:8px;">
        <label class="rule-toggle">
          <input v-model="cfgDraft.allowCloudEdgeFallback" type="checkbox" />
          <span><strong>Allow Cloud Edge Fallback</strong> — Off by default so unreachable custom gateways fail closed instead of sending screenshots to cloud.</span>
        </label>
        <label class="rule-toggle">
          <input v-model="cfgDraft.cornerAbortEnabled" type="checkbox" />
          <span><strong>Top-Left Corner Kill-Switch</strong> — Slam mouse to top-left (0..4, 0..4) to abort any active mission.</span>
        </label>
        <label class="rule-toggle">
          <input v-model="cfgDraft.autoPauseWhileGaming" type="checkbox" />
          <span><strong>Auto-Pause During Fullscreen 3D Games</strong> — Pause background chores and voice actuation while gaming (manual HUD still works when Alt-Tabbed).</span>
        </label>
      </div>

      <div style="margin-top:10px;">
        <button class="btn btn-sm btn-teal" :disabled="saving" @click="saveProviderSettings">
          <BreezeIcon name="check" :size="12" /> Save Provider &amp; Execution Settings
        </button>
      </div>
    </div>

    <!-- TAB 4: LOCAL-ONLY RESUME PROFILE -->
    <div v-if="activeTab === 'resume'" class="pilot-section" @input="resumeDirty = true" @change="resumeDirty = true">
      <div class="floor-banner">
        <BreezeIcon name="shield" :size="14" />
        <span><strong>Local-Only Privacy Guarantee:</strong> Stored strictly on this PC in pc-pilot-resume-profile.json and automatically excluded from all Portable Friend ZIP exports.</span>
      </div>
      <div class="form-grid">
        <label><span>Full Name (&#123;&#123;RESUME_NAME&#125;&#125;)</span><input v-model="resumeDraft.fullName" class="input-dark" type="text" /></label>
        <label><span>Email (&#123;&#123;RESUME_EMAIL&#125;&#125;)</span><input v-model="resumeDraft.email" class="input-dark" type="email" /></label>
        <label><span>Phone (&#123;&#123;RESUME_PHONE&#125;&#125;)</span><input v-model="resumeDraft.phone" class="input-dark" type="text" /></label>
        <label><span>Location (&#123;&#123;RESUME_LOCATION&#125;&#125;)</span><input v-model="resumeDraft.location" class="input-dark" type="text" /></label>
        <label><span>LinkedIn URL (&#123;&#123;RESUME_LINKEDIN&#125;&#125;)</span><input v-model="resumeDraft.linkedInUrl" class="input-dark" type="text" /></label>
        <label><span>GitHub URL (&#123;&#123;RESUME_GITHUB&#125;&#125;)</span><input v-model="resumeDraft.gitHubUrl" class="input-dark" type="text" /></label>
        <label><span>Portfolio URL (&#123;&#123;RESUME_PORTFOLIO&#125;&#125;)</span><input v-model="resumeDraft.portfolioUrl" class="input-dark" type="text" /></label>
        <label><span>Role Preferences</span><input v-model="resumeDraft.rolePreferences" class="input-dark" type="text" /></label>
      </div>
      <div style="margin-top:10px;">
        <button class="btn btn-sm btn-teal" :disabled="saving" @click="saveResumeProfile">
          <BreezeIcon name="check" :size="12" /> Save Local Resume Profile
        </button>
      </div>
    </div>

    <!-- TAB 5: BACKGROUND CHORE QUEUE -->
    <div v-if="activeTab === 'queue'" class="pilot-section">
      <div class="queue-header">
        <button class="btn btn-sm" :class="queueEnabled ? 'btn-amber' : 'btn-teal'" @click="toggleChoreQueue">
          <BreezeIcon :name="queueEnabled ? 'pause' : 'play'" :size="12" />
          {{ queueEnabled ? 'Pause Chore Queue' : 'Enable Chore Queue' }}
        </button>
        <span class="muted">Runs queued chores when idle and automatically pauses during fullscreen games.</span>
      </div>
      <div class="goal-row" style="margin-top:8px;">
        <input v-model="choreGoal" class="input-dark" type="text" placeholder="Add background chore (e.g. Run visual QA audit on UCC tabs)..." @keyup.enter="addChore" />
        <select v-model="chorePlaybook" class="input-dark" style="max-width:140px;">
          <option value="desktop">Desktop</option>
          <option value="job_draft">Job Draft</option>
          <option value="find_mod">Find Mod</option>
          <option value="visual_qa">Visual QA</option>
        </select>
        <button class="btn btn-sm btn-cyan" @click="addChore">Add Chore</button>
      </div>
      <div v-if="queueItems.length > 0" class="history-box">
        <div v-for="item in queueItems" :key="item.id" class="history-row">
          <span class="pill pill-muted">{{ item.status }}</span>
          <span class="history-goal">[{{ item.playbook }}] {{ item.goal }}</span>
          <button class="btn btn-sm btn-ghost" @click="removeChore(item.id)">
            <BreezeIcon name="trash" :size="12" />
          </button>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.pilot-panel { margin-bottom: 12px; padding: 12px 14px; }
.pilot-header { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px; }
.pilot-title-group { display: flex; align-items: center; gap: 10px; }
.pilot-title { font-weight: 700; font-size: 14px; }
.pilot-sub { font-size: 11.5px; opacity: 0.78; }
.pilot-header-actions { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.pilot-hotkeys-bar { display: flex; flex-wrap: wrap; gap: 14px; font-size: 11.5px; opacity: 0.85; margin: 8px 0; padding: 6px 10px; background: rgba(255,255,255,0.03); border-radius: 6px; }
.pilot-subtabs { display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: 10px; }
.pilot-section { display: flex; flex-direction: column; gap: 8px; }
.playbook-row, .preset-row, .queue-header { display: flex; align-items: center; flex-wrap: wrap; gap: 6px; }
.goal-row { display: flex; gap: 8px; align-items: center; }
.input-dark { flex: 1; background: rgba(15, 20, 30, 0.85); border: 1px solid rgba(255,255,255,0.14); border-radius: 6px; padding: 6px 10px; color: inherit; font-size: 12.5px; }
.pilot-approval-card { display: flex; justify-content: space-between; align-items: center; gap: 12px; padding: 10px 12px; margin-bottom: 10px; border-radius: 8px; background: rgba(185, 110, 20, 0.16); border: 1px solid rgba(255, 185, 70, 0.45); flex-wrap: wrap; }
.approval-left { display: flex; gap: 10px; align-items: center; }
.approval-crop { width: 88px; height: 88px; object-fit: contain; border-radius: 6px; border: 1px solid rgba(255,255,255,0.2); background: #000; }
.approval-title { font-weight: 700; font-size: 13px; display: flex; align-items: center; gap: 6px; color: #ffd67a; }
.approval-target { font-size: 12px; margin-top: 2px; }
.approval-reason { font-size: 11.5px; opacity: 0.85; }
.approval-actions { display: flex; gap: 6px; }
.floor-banner { display: flex; align-items: center; gap: 8px; padding: 8px 10px; border-radius: 6px; background: rgba(45, 175, 160, 0.12); border: 1px solid rgba(45, 175, 160, 0.35); font-size: 12px; }
.admin-mode-box { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px; padding: 9px 11px; border-radius: 6px; background: rgba(95, 115, 225, 0.12); border: 1px solid rgba(115, 140, 245, 0.35); }
.rules-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(290px, 1fr)); gap: 8px; }
.rule-toggle { display: flex; align-items: flex-start; gap: 8px; font-size: 12px; padding: 7px 9px; border-radius: 6px; background: rgba(255,255,255,0.03); cursor: pointer; }
.form-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(240px, 1fr)); gap: 8px; }
.form-grid label { display: flex; flex-direction: column; gap: 4px; font-size: 12px; }
.active-run-box, .timeline-box, .history-box { padding: 8px 10px; border-radius: 6px; background: rgba(255,255,255,0.03); font-size: 12px; }
.timeline-title { font-weight: 700; margin-bottom: 6px; font-size: 12px; }
.timeline-row, .history-row { display: flex; align-items: center; gap: 8px; padding: 4px 0; border-bottom: 1px solid rgba(255,255,255,0.05); }
.history-goal { flex: 1; font-weight: 500; }
.step-badge, .layer-badge, .kind-badge { padding: 1px 6px; border-radius: 4px; font-size: 11px; background: rgba(255,255,255,0.08); }
.step-detail { flex: 1; opacity: 0.9; }
.pill { padding: 2px 8px; border-radius: 999px; font-size: 11px; font-weight: 600; }
.pill-green { background: rgba(34, 175, 110, 0.22); color: #7ef2ba; }
.pill-amber { background: rgba(220, 145, 30, 0.25); color: #ffd479; }
.pill-crimson { background: rgba(205, 50, 60, 0.25); color: #ff9a9e; }
.pill-muted { background: rgba(255,255,255,0.1); opacity: 0.8; }
.muted { opacity: 0.72; font-size: 11.5px; }
</style>
