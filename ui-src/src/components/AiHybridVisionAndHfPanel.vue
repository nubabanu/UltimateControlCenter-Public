<script setup>
import { ref, onMounted } from 'vue';
import { api, notify } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const emit = defineEmits(['models-updated', 'select-model']);
const sub = ref('router'); // router | vision | hf

// Hybrid Router & AMD Lemonade state
const hybrid = ref(null);
const probeRes = ref(null);
const saving = ref(false);
const probing = ref(false);
const lemonadeBusy = ref(false);
const useInChatBusy = ref('');
const newProv = ref({ name: '', baseUrl: '', chatModel: '', visionModel: '', apiKey: '' });

// Vision Debugger state
const visionQuestion = ref('');
const visionBusy = ref(false);
const visionResult = ref(null);
const uploadedImageB64 = ref('');

// Hugging Face GGUF Store state
const hfQuery = ref('Qwen3 GGUF');
const hfSearching = ref(false);
const hfRepos = ref([]);
const hfOfflineFallback = ref(false);
const hfInspectingRepo = ref('');
const hfFiles = ref([]);
const hfAddBusy = ref('');

async function loadHybrid() {
  try {
    const r = await api('/api/assistant/hybrid/status');
    if (r?.ok) hybrid.value = r;
  } catch {}
}

async function startLemonadeDaemon() {
  if (lemonadeBusy.value) return;
  lemonadeBusy.value = true;
  try {
    const r = await api('/api/ai/lemonade/start', {});
    notify(r?.message || 'Started AMD Lemonade managed daemon.', !r?.ok);
    await loadHybrid();
  } finally {
    lemonadeBusy.value = false;
  }
}

async function unloadLemonadeVram() {
  if (lemonadeBusy.value) return;
  lemonadeBusy.value = true;
  try {
    const r = await api('/api/ai/lemonade/unload', {});
    notify(r?.message || 'Evicted AMD Lemonade model weights from VRAM.', !r?.ok);
    await loadHybrid();
  } finally {
    lemonadeBusy.value = false;
  }
}

async function stopLemonadeDaemon() {
  if (lemonadeBusy.value) return;
  lemonadeBusy.value = true;
  try {
    const r = await api('/api/ai/lemonade/stop', {});
    notify(r?.message || 'Stopped AMD Lemonade daemon.', !r?.ok);
    await loadHybrid();
  } finally {
    lemonadeBusy.value = false;
  }
}

async function useModelInChat(selector, label, providerRow = null) {
  if (!selector || useInChatBusy.value) return;
  useInChatBusy.value = selector;
  try {
    if (providerRow && hybrid.value?.config) {
      providerRow.enabled = true;
      hybrid.value.config.cloudRoutingEnabled = true;
      const hr = await api('/api/assistant/hybrid/config', hybrid.value.config);
      if (hr?.ok) hybrid.value = hr;
    } else if (selector.startsWith('lemonade:') && hybrid.value?.config && !hybrid.value.config.lemonadeEnabled) {
      hybrid.value.config.lemonadeEnabled = true;
      const hr = await api('/api/assistant/hybrid/config', hybrid.value.config);
      if (hr?.ok) hybrid.value = hr;
    }

    const st = await api('/api/assistant/status');
    const baseCfg = st?.config || {};
    const patch = {
      ...baseCfg,
      selectedModel: selector,
      ...(baseCfg.backendMode === 'external_openai' ? { backendMode: 'local_llama' } : {})
    };
    const r = await api('/api/assistant/config', patch);
    if (r?.ok) {
      notify(`Active chat model set: ${label || selector}`);
      emit('select-model', selector);
      emit('models-updated');
    } else {
      notify(r?.message || 'Could not switch active chat model.', true);
    }
  } catch (err) {
    notify(`Model switch error: ${err?.message || err}`, true);
  } finally {
    useInChatBusy.value = '';
  }
}

async function saveHybrid() {
  if (!hybrid.value?.config || saving.value) return;
  saving.value = true;
  try {
    const r = await api('/api/assistant/hybrid/config', hybrid.value.config);
    if (r?.ok) {
      hybrid.value = r;
      notify('Saved Hybrid AI Router & AMD Lemonade settings (automatic local fallback preserved).');
    } else notify(r?.message || 'Save failed.', true);
  } finally { saving.value = false; }
}

async function probeAll() {
  if (probing.value) return;
  probing.value = true;
  try {
    const r = await api('/api/assistant/hybrid/probe');
    if (r?.ok) {
      probeRes.value = r;
      notify(`Probed AMD Lemonade (${r.lemonade?.alive ? 'ONLINE' : 'Standby'}) & ${r.cloudProviders?.length || 0} cloud route(s).`);
    }
  } finally { probing.value = false; }
}

async function probeOne(providerId) {
  if (probing.value) return;
  probing.value = true;
  try {
    const r = await api('/api/assistant/hybrid/probe-one', { providerId });
    if (r?.ok) {
      notify(`${r.name || r.id}: [${r.status}] ${r.detail}`, r.status === 'fail');
    } else notify(r?.message || 'Probe failed.', true);
  } finally { probing.value = false; }
}

async function resetCooldowns(providerId = '') {
  const r = await api('/api/assistant/hybrid/reset-cooldowns', providerId ? { providerId } : {});
  if (r?.ok) {
    if (r.state) hybrid.value = r.state;
    notify(r.message);
  }
}

async function resetHybridDefaults() {
  if (!(await askConfirm('Reset Hybrid AI Router & AMD Lemonade configuration back to defaults?', 'Reset Hybrid AI Router'))) return;
  const r = await api('/api/assistant/hybrid/reset-defaults', {});
  if (r?.ok) {
    if (r.state) hybrid.value = r.state;
    notify(r.message);
  }
}

function moveProviderPriority(idx, dir) {
  const arr = hybrid.value?.config?.cloudProviders;
  if (!Array.isArray(arr)) return;
  const next = idx + dir;
  if (next < 0 || next >= arr.length) return;
  const tmp = arr[idx];
  arr[idx] = arr[next];
  arr[next] = tmp;
  arr.forEach((p, i) => { p.priority = i + 1; });
}

function enableAllKeyedProviders() {
  const arr = hybrid.value?.config?.cloudProviders || [];
  let n = 0;
  for (const p of arr) {
    const local = /127\.0\.0\.1|localhost/i.test(p.baseUrl || '');
    if (p.hasKey || (p.apiKey && p.apiKey.trim()) || local) { p.enabled = true; n++; }
  }
  if (hybrid.value?.config) hybrid.value.config.cloudRoutingEnabled = n > 0;
  notify(`Enabled ${n} keyed/local provider(s) — click Save Hybrid Router Config to persist.`);
}

function disableAllCloudProviders() {
  const arr = hybrid.value?.config?.cloudProviders || [];
  for (const p of arr) p.enabled = false;
  if (hybrid.value?.config) hybrid.value.config.cloudRoutingEnabled = false;
  notify('Disabled all cloud AI providers (100% local mode) — click Save Hybrid Router Config to persist.');
}

async function addCustomProvider() {
  if (!newProv.value.name.trim() || !newProv.value.baseUrl.trim()) {
    notify('Enter a provider name and https:// or http:// Base URL.', true);
    return;
  }
  const r = await api('/api/assistant/hybrid/provider/add', newProv.value);
  if (r?.ok) {
    hybrid.value = r.config ? r : (r.state || hybrid.value);
    newProv.value = { name: '', baseUrl: '', chatModel: '', visionModel: '', apiKey: '' };
    notify(r.message || 'Added custom OpenAI-compatible provider!');
  } else notify(r?.message || 'Could not add provider.', true);
}

async function removeProvider(id) {
  if (!(await askConfirm('Remove this custom cloud AI provider?', 'Remove Cloud AI Provider'))) return;
  const r = await api('/api/assistant/hybrid/provider/remove', { id });
  if (r?.ok) {
    hybrid.value = r.config ? r : (r.state || hybrid.value);
    notify(r.message || 'Removed provider.');
  } else notify(r?.message || 'Could not remove provider.', true);
}

async function runVisionDiagnose(captureMode = 'screen') {
  if (visionBusy.value) return;
  visionBusy.value = true;
  try {
    const payload = {
      captureMode,
      question: visionQuestion.value,
      imageBase64: captureMode === 'upload' ? uploadedImageB64.value : ''
    };
    const r = await api('/api/assistant/vision-diagnose', payload);
    if (r?.ok) {
      visionResult.value = r;
      notify(`Vision diagnosis complete via ${r.provider} (${r.durationMs} ms).`);
    } else notify(r?.message || 'Vision diagnosis failed.', true);
  } finally { visionBusy.value = false; }
}

function onImageFilePicked(evt) {
  const file = evt?.target?.files?.[0];
  if (!file) return;
  const reader = new FileReader();
  reader.onload = () => {
    uploadedImageB64.value = String(reader.result || '');
    runVisionDiagnose('upload');
  };
  reader.readAsDataURL(file);
}

async function searchHf() {
  if (hfSearching.value) return;
  hfSearching.value = true;
  try {
    const r = await api('/api/assistant/models/hf-search', { query: hfQuery.value });
    if (r?.ok) {
      hfRepos.value = r.repos || [];
      hfOfflineFallback.value = !!r.offlineFallback;
      notify(r.message || `Found ${hfRepos.value.length} GGUF repos.`);
    } else notify(r?.message || 'Search failed.', true);
  } finally { hfSearching.value = false; }
}

async function inspectRepo(repoId) {
  hfInspectingRepo.value = repoId;
  hfFiles.value = [];
  try {
    const r = await api('/api/assistant/models/hf-inspect', { input: repoId });
    if (r?.ok) {
      hfFiles.value = r.files || [];
      notify(r.message || `Loaded ${hfFiles.value.length} GGUF file(s).`);
    } else notify(r?.message || 'Inspect failed.', true);
  } finally { hfInspectingRepo.value = ''; }
}

async function addAndDownloadGguf(f) {
  hfAddBusy.value = f.fileName;
  try {
    const r = await api('/api/assistant/models/custom/add', {
      downloadUrl: f.downloadUrl,
      repoUrl: f.repoUrl,
      name: f.name,
      sizeBytes: f.sizeBytes,
      startDownload: true
    });
    notify(r?.message || 'Queued GGUF download.', !r?.ok);
    emit('models-updated');
  } finally { hfAddBusy.value = ''; }
}

onMounted(() => { loadHybrid(); });
</script>

<template>
  <div class="card accent-cyan" style="margin-bottom:12px;">
    <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:10px;">
      <div>
        <div style="font-weight:700;font-size:14px;">Hybrid Local + Cloud AI Router, AMD Lemonade &amp; Vision Studio</div>
        <div style="font-size:12px;opacity:.78;">
          100% toggleable — if cloud credits end or a server goes down, automatic circuit-breaker failover drops cleanly to local AMD Lemonade &rarr; llama.cpp.
        </div>
      </div>
      <div class="btn-row">
        <button class="btn btn-sm btn-cyan" :class="sub === 'router' ? 'tab-active' : 'tab-idle'" @click="sub = 'router'">
          <BreezeIcon name="cpu" :size="12" /> Lemonade &amp; Hybrid Router
        </button>
        <button class="btn btn-sm btn-purple" :class="sub === 'vision' ? 'tab-active' : 'tab-idle'" @click="sub = 'vision'">
          <BreezeIcon name="eye" :size="12" /> Screenshot Vision Debugger
        </button>
        <button class="btn btn-sm btn-emerald" :class="sub === 'hf' ? 'tab-active' : 'tab-idle'" @click="sub = 'hf'; if (!hfRepos.length) searchHf()">
          <BreezeIcon name="download" :size="12" /> HF GGUF Store &amp; PSU Scorer
        </button>
      </div>
    </div>

    <!-- 1. AMD LEMONADE + HYBRID CLOUD/LOCAL ROUTER -->
    <div v-if="sub === 'router' && hybrid?.config">
      <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(230px,1fr));gap:10px;margin-bottom:10px;">
        <div class="sub-box">
          <label class="field-lbl">Routing Strategy</label>
          <select v-model="hybrid.config.routingMode" class="inp">
            <option value="auto_hybrid">Auto Hybrid (Lemonade &rarr; llama.cpp &rarr; Cloud)</option>
            <option value="lemonade_first">AMD Lemonade First (+ Local Fallback)</option>
            <option value="cloud_first">Cloud First (+ Local Offline Fallback)</option>
            <option value="local_llama_only">Local llama.cpp Only (100% Offline)</option>
            <option value="lemonade_only">AMD Lemonade Only</option>
            <option value="cloud_only">Cloud Providers Only</option>
          </select>
          <div style="display:flex;flex-direction:column;gap:5px;margin-top:8px;font-size:12px;">
            <label><input type="checkbox" v-model="hybrid.config.autoFallbackToLocal" /> Auto-Fallback to Local if Cloud/Credits Fail</label>
            <label><input type="checkbox" v-model="hybrid.config.cloudRoutingEnabled" /> Enable 12-Provider Cloud &amp; Zero-Key Edge Cascade (Cerebras/Groq/Mistral/SambaNova/Cohere/UCC Edge)</label>
            <label><input type="checkbox" v-model="hybrid.config.autoZeroVramWhileGaming" /> Auto Zero-VRAM While Gaming (Prefer Cloud/Edge First In-Game, Fallback Local)</label>
            <label><input type="checkbox" v-model="hybrid.config.autoFallbackToCloudTurboWhenLocalUnloaded" /> Auto-Fallback to Zero-Key Cloud Turbo When Local AI Unloaded</label>
            <div style="display:flex;gap:8px;align-items:center;margin-top:2px;">
              <span>Cooldown:</span>
              <input v-model.number="hybrid.config.circuitBreakerCooldownSec" type="number" min="30" max="3600" class="inp" style="width:74px;padding:3px 6px;" />
              <span>sec</span>
            </div>
          </div>
        </div>

        <div class="sub-box">
          <div style="display:flex;justify-content:space-between;align-items:center;">
            <span class="field-lbl">Dense-LLM PSU Transient Guard (Configurable)</span>
            <label style="font-size:11.5px;"><input type="checkbox" v-model="hybrid.config.autoPsuGuardEnabled" /> Auto Guard</label>
          </div>
          <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:6px;font-size:11.5px;">
            <label>Dense ≥ GB:
              <input v-model.number="hybrid.config.autoPsuGuardThresholdGb" type="number" step="0.5" min="2" max="48" class="inp" />
            </label>
            <label>Step GPU To:
              <select v-model="hybrid.config.autoPsuGuardTargetProfile" class="inp">
                <option value="Quiet">Quiet Efficiency</option>
                <option value="Stock">Reference Stock</option>
                <option value="None">Don't Change GPU</option>
              </select>
            </label>
          </div>
          <label style="font-size:11.5px;display:block;"><input type="checkbox" v-model="hybrid.config.autoPsuGuardMicroBatchThrottle" /> Smooth Micro-Batch (-b 256 -ub 64)</label>
          <input v-model="hybrid.config.huggingFaceToken" type="password" class="inp" style="margin-top:6px;" :placeholder="hybrid.config.hasHuggingFaceToken ? 'HF Token saved (••••••••)' : 'Optional Hugging Face Token (gated repos)'" />
        </div>

        <div class="sub-box">
          <div style="display:flex;justify-content:space-between;align-items:center;">
            <span class="field-lbl">AMD Lemonade Server (v2026.52.0+)</span>
            <label style="font-size:11.5px;"><input type="checkbox" v-model="hybrid.config.lemonadeEnabled" /> Enabled</label>
          </div>
          <input v-model="hybrid.config.lemonadeBaseUrl" class="inp" placeholder="http://127.0.0.1:8000/api/v1" style="margin-bottom:6px;" />
          <input v-model="hybrid.config.lemonadeModel" class="inp" placeholder="Model ID (blank = auto-detect loaded)" />
          <div style="display:flex;gap:10px;margin-top:6px;font-size:11.5px;align-items:center;">
            <label><input type="checkbox" v-model="hybrid.config.lemonadeReuseKvCache" /> 98.7% KV Cache Reuse</label>
            <span>Slots: <input v-model.number="hybrid.config.lemonadeParallelSlots" type="number" min="1" max="16" class="inp" style="width:52px;padding:2px 6px;" /></span>
          </div>
          <div class="btn-row" style="gap:5px;margin-top:7px;flex-wrap:wrap;">
            <button
              class="btn btn-sm btn-purple"
              :disabled="!!useInChatBusy"
              title="Set AMD Lemonade Server as the active AI Copilot chat model"
              @click="useModelInChat(hybrid.config.lemonadeModel?.trim() ? `lemonade:${hybrid.config.lemonadeModel.trim()}` : 'lemonade:auto', `AMD Lemonade (${hybrid.config.lemonadeModel?.trim() || 'auto'})`)"
            >
              <BreezeIcon name="sparkles" :size="11" /> {{ useInChatBusy.startsWith('lemonade:') ? 'Setting…' : 'Use in Chat' }}
            </button>
            <button class="btn btn-sm btn-emerald" :disabled="lemonadeBusy" @click="startLemonadeDaemon">
              <BreezeIcon name="play" :size="11" /> Start Daemon
            </button>
            <button class="btn btn-sm btn-amber" :disabled="lemonadeBusy" @click="unloadLemonadeVram">
              <BreezeIcon name="zap" :size="11" /> Free VRAM
            </button>
            <button class="btn btn-sm btn-rose" :disabled="lemonadeBusy" @click="stopLemonadeDaemon">
              <BreezeIcon name="square" :size="11" /> Stop
            </button>
          </div>
        </div>

        <div class="sub-box">
          <label class="field-lbl">Per-Task Routing</label>
          <div style="display:grid;grid-template-columns:80px 1fr;gap:5px;align-items:center;font-size:12px;">
            <span>Chat:</span>
            <select v-model="hybrid.config.taskRoutes.chat" class="inp">
              <option value="auto">Auto</option><option value="lemonade">Lemonade</option><option value="local_llama">llama.cpp</option><option value="cloud">Cloud</option>
            </select>
            <span>Diagnostics:</span>
            <select v-model="hybrid.config.taskRoutes.diagnostics" class="inp">
              <option value="auto">Auto</option><option value="lemonade">Lemonade</option><option value="local_llama">llama.cpp</option><option value="cloud">Cloud</option>
            </select>
            <span>Vision:</span>
            <select v-model="hybrid.config.taskRoutes.vision" class="inp">
              <option value="cloud_then_local">Cloud &rarr; Local &rarr; Offline Forensics</option>
              <option value="local_then_cloud">Local &rarr; Cloud &rarr; Offline Forensics</option>
              <option value="offline_heuristic">100% Offline Pixel/HDR Forensics</option>
            </select>
          </div>
        </div>
      </div>

      <div class="sub-box" style="margin-bottom:10px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;">
          <span style="font-weight:700;font-size:12px;">Cloud &amp; External OpenAI-Compatible Providers (Keys Stored Locally Only, Never Shared in Friend ZIP)</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-emerald" @click="enableAllKeyedProviders">Enable All Keyed</button>
            <button class="btn btn-sm btn-amber" @click="disableAllCloudProviders">Disable All Cloud</button>
            <button class="btn btn-sm btn-cyan" :disabled="probing" @click="probeOne('lemonade')">Probe Lemonade Only</button>
          </div>
        </div>
        <div style="display:flex;flex-direction:column;gap:6px;">
          <div v-for="(p, idx) in hybrid.config.cloudProviders" :key="p.id" style="display:grid;grid-template-columns:150px 1fr 125px 125px 130px auto;gap:6px;align-items:center;font-size:11.5px;">
            <div style="display:flex;flex-direction:column;gap:2px;">
              <label style="font-weight:600;"><input type="checkbox" v-model="p.enabled" /> {{ p.name.split(' (')[0] }}</label>
              <label style="font-size:10.5px;opacity:.8;"><input type="checkbox" v-model="p.supportsVision" /> Vision</label>
              <span v-if="hybrid.cooldowns?.[p.id]" class="badge badge-rose" style="font-size:9.5px;">CD {{ hybrid.cooldowns[p.id].remainingSec }}s</span>
            </div>
            <input v-model="p.baseUrl" class="inp" placeholder="Base URL (/v1)" />
            <input v-model="p.chatModel" class="inp" placeholder="Chat Model" />
            <input v-model="p.visionModel" class="inp" placeholder="Vision Model" />
            <input v-model="p.apiKey" type="password" class="inp" :placeholder="p.hasKey ? '•••••••• (saved)' : 'API Key (optional)'" />
            <div class="btn-row" style="gap:3px;">
              <button
                class="btn btn-sm btn-emerald"
                :disabled="!!useInChatBusy"
                :title="`Save/enable ${p.name.split(' (')[0]} and set cloud:${p.id}:${p.chatModel || 'auto'} as the active chat model`"
                @click="useModelInChat(`cloud:${p.id}:${(p.chatModel || 'auto').trim() || 'auto'}`, `${p.name.split(' (')[0]} (${(p.chatModel || 'auto').trim() || 'auto'})`, p)"
              >
                {{ useInChatBusy === `cloud:${p.id}:${(p.chatModel || 'auto').trim() || 'auto'}` ? 'Setting…' : 'Use in Chat' }}
              </button>
              <button class="btn btn-sm btn-cyan" :disabled="probing" @click="probeOne(p.id)" title="Probe only this provider">Probe</button>
              <button v-if="hybrid.cooldowns?.[p.id]" class="btn btn-sm btn-amber" @click="resetCooldowns(p.id)" title="Reset cooldown for this provider">↺ CD</button>
              <button class="btn btn-sm btn-indigo" :disabled="idx === 0" @click="moveProviderPriority(idx, -1)" title="Higher Priority">↑</button>
              <button class="btn btn-sm btn-indigo" :disabled="idx === hybrid.config.cloudProviders.length - 1" @click="moveProviderPriority(idx, 1)" title="Lower Priority">↓</button>
              <button v-if="p.id?.startsWith('custom_')" class="btn btn-sm btn-rose" @click="removeProvider(p.id)" title="Delete custom provider">✕</button>
            </div>
          </div>
        </div>
        <div style="margin-top:8px;padding-top:8px;border-top:1px solid var(--border-subtle);display:grid;grid-template-columns:145px 1fr 130px 130px 135px auto;gap:6px;align-items:center;">
          <input v-model="newProv.name" class="inp" placeholder="+ Custom Name" />
          <input v-model="newProv.baseUrl" class="inp" placeholder="https://api.example.com/v1 or http://127.0.0.1:11434/v1" />
          <input v-model="newProv.chatModel" class="inp" placeholder="Chat Model ID" />
          <input v-model="newProv.visionModel" class="inp" placeholder="Vision Model (opt)" />
          <input v-model="newProv.apiKey" type="password" class="inp" placeholder="API Key (opt)" />
          <button class="btn btn-sm btn-cyan" @click="addCustomProvider">+ Add</button>
        </div>
      </div>

      <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;">
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" :disabled="saving" @click="saveHybrid">{{ saving ? 'Saving…' : 'Save Hybrid Router Config' }}</button>
          <button class="btn btn-sm btn-cyan" :disabled="probing" @click="probeAll">{{ probing ? 'Probing…' : 'Probe All Backends' }}</button>
          <button class="btn btn-sm btn-amber" @click="resetCooldowns('')">Reset All Cooldowns</button>
          <button class="btn btn-sm btn-rose" @click="resetHybridDefaults">Reset Defaults</button>
        </div>
        <div style="font-size:11.5px;opacity:.82;">
          Last Active: <strong>{{ hybrid.lastActiveProvider }}</strong>
          <span v-if="hybrid.lastFailoverNote"> • {{ hybrid.lastFailoverNote }}</span>
        </div>
      </div>

      <div v-if="probeRes" class="sub-box" style="margin-top:8px;font-size:12px;">
        <div><strong>AMD Lemonade:</strong> {{ probeRes.lemonade?.detail }}</div>
        <div v-for="c in probeRes.cloudProviders || []" :key="c.id" style="margin-top:3px;">
          <strong>{{ c.name }}:</strong> [{{ c.status }}] {{ c.detail }}
        </div>
      </div>
    </div>

    <!-- 2. SCREENSHOT VISION DEBUGGER -->
    <div v-else-if="sub === 'vision'">
      <div style="display:flex;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
        <input v-model="visionQuestion" class="inp" style="flex:1;min-width:220px;" placeholder="Optional question (e.g. Why is HDR washed out? Decode this crash dialog!)" />
        <button class="btn btn-sm btn-purple" :disabled="visionBusy" @click="runVisionDiagnose('screen')">{{ visionBusy ? 'Analyzing…' : 'Capture Full Screen' }}</button>
        <button class="btn btn-sm btn-cyan" :disabled="visionBusy" @click="runVisionDiagnose('active_window')">Capture Active Window</button>
        <label class="btn btn-sm btn-indigo" style="cursor:pointer;">
          Upload Screenshot
          <input type="file" accept="image/*" style="display:none;" @change="onImageFilePicked" />
        </label>
      </div>
      <div v-if="visionResult" style="display:grid;grid-template-columns:220px 1fr;gap:12px;margin-top:8px;">
        <div>
          <img :src="visionResult.previewDataUri" alt="Captured screenshot" style="width:100%;border-radius:10px;border:1px solid var(--border-subtle);" />
          <div style="font-size:11px;opacity:.8;margin-top:6px;">
            Provider: <strong>{{ visionResult.provider }}</strong><br />
            Frame: {{ visionResult.forensics?.width }}×{{ visionResult.forensics?.height }}<br />
            Clipped HDR: {{ visionResult.forensics?.clippedHighlightsPct }}% • Blacks: {{ visionResult.forensics?.crushedBlacksPct }}%
          </div>
        </div>
        <div class="sub-box" style="white-space:pre-wrap;font-size:12.5px;line-height:1.5;max-height:280px;overflow:auto;">{{ visionResult.diagnosis }}</div>
      </div>
    </div>

    <!-- 3. HUGGING FACE GGUF MODEL STORE & GPU/PSU FIT SCORER -->
    <div v-else-if="sub === 'hf'">
      <div style="display:flex;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
        <input v-model="hfQuery" class="inp" style="flex:1;min-width:200px;" placeholder="Search Hugging Face GGUF (e.g. Qwen3, Gemma-4, MXFP4, Llama-3.3)…" @keyup.enter="searchHf" />
        <button class="btn btn-sm btn-emerald" :disabled="hfSearching" @click="searchHf">{{ hfSearching ? 'Searching…' : 'Search HF GGUF' }}</button>
      </div>
      <div v-if="hfOfflineFallback" style="font-size:11.5px;color:#fbbf24;margin-bottom:6px;">Offline Curated GGUF Fallback Active (Hugging Face Hub unreachable).</div>
      <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(260px,1fr));gap:8px;max-height:220px;overflow:auto;margin-bottom:8px;">
        <div v-for="r in hfRepos" :key="r.repoId" class="sub-box" style="display:flex;justify-content:space-between;align-items:center;gap:8px;">
          <div style="min-width:0;">
            <div style="font-weight:700;font-size:12px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">{{ r.repoId }}</div>
            <div style="font-size:11px;opacity:.75;">{{ r.recommendedTag }} • {{ r.downloads?.toLocaleString?.() || 0 }} dl</div>
          </div>
          <button class="btn btn-sm btn-cyan" :disabled="hfInspectingRepo === r.repoId" @click="inspectRepo(r.repoId)">
            {{ hfInspectingRepo === r.repoId ? '…' : 'Score Files' }}
          </button>
        </div>
      </div>
      <div v-if="hfFiles.length" class="sub-box" style="max-height:240px;overflow:auto;">
        <div style="font-weight:700;font-size:12px;margin-bottom:6px;">Scored GGUF Quants (VRAM Fit + Dense-LLM PSU Transient Safety)</div>
        <div v-for="f in hfFiles" :key="f.fileName" style="display:flex;justify-content:space-between;align-items:center;gap:8px;padding:6px 0;border-bottom:1px solid var(--border-subtle);font-size:12px;">
          <div>
            <div style="font-weight:600;">{{ f.fileName }}</div>
            <div style="font-size:11px;opacity:.82;">
              {{ f.vramGb }} GB (Est. {{ f.estimatedVramGb || f.minGpuVramGb }} GB VRAM) •
              <strong>{{ f.quant || 'GGUF' }}</strong> • {{ f.architecture || 'Dense' }} •
              <strong>{{ f.fit }}</strong> • <em>{{ f.psuSafetyBadge || 'PSU Checked' }}</em>
            </div>
          </div>
          <button class="btn btn-sm btn-emerald" :disabled="f.isSplit || hfAddBusy === f.fileName" @click="addAndDownloadGguf(f)">
            {{ f.isSplit ? 'Split Shard' : (hfAddBusy === f.fileName ? 'Adding…' : '1-Click Download') }}
          </button>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.sub-box { background: var(--surface-row); border: 1px solid var(--border-subtle); border-radius: 10px; padding: 10px; }
.field-lbl { display: block; font-size: 11.5px; font-weight: 700; margin-bottom: 5px; opacity: .9; }
.inp { width: 100%; background: var(--surface-card); color: var(--text-primary); border: 1px solid var(--border-subtle); border-radius: 8px; padding: 6px 8px; font-size: 12px; }
</style>
