<script setup>
import { ref, computed, watch, nextTick, onMounted, onUnmounted } from 'vue';
import { store, TOKEN, api, notify, switchTab, navigateToFeature, loadDashboard } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from '../components/BreezeIcon.vue';
import AiHybridVisionAndHfPanel from '../components/AiHybridVisionAndHfPanel.vue';
import PcPilotPanel from '../components/PcPilotPanel.vue';

const status = ref(null);
const toolsData = ref(null);
const messages = ref([]);
const draft = ref('');
const sending = ref(false);
const streamPhase = ref('');
const busyActionId = ref('');
const showModels = ref(false);
const modelsStudioTab = ref('local'); // 'local' | 'nonlocal'
const showTools = ref(false);
const showEngineStudio = ref(false);
const engineStudioSection = ref('all'); // 'all' | 'prompt' | 'sampling' | 'engine'
const showHybridStudio = ref(false);
const showPcPilot = ref(false);
const showBuiltinPromptPreview = ref(false);
const showCustomToolHeader = ref(false);
const promptDraft = ref('');
const promptDraftDirty = ref(false);
const toolInstructionsDraft = ref('');
const toolInstructionsDirty = ref(false);
const stopSequencesDraft = ref('');
const stopSequencesDirty = ref(false);
const newPresetName = ref('');
const promptPresetBusy = ref(false);
const promptPreviewBusy = ref(false);
const compiledPromptPreview = ref(null);
const toolSelectionBusy = ref(false);
const selectedToolCategory = ref('');

// Non-Local & Cloud Model Explorer state
const hybridMini = ref(null);
const nlProviderId = ref('ucc_cloud_turbo');
const nlBaseUrl = ref('https://ucc.zuhal.dev/api/room/auto/turbo');
const nlApiKey = ref('');
const nlModelId = ref('ucc-turbo-auto');
const nlModelFilter = ref('');
const savingNlProviderBusy = ref(false);
const remoteModelsBusy = ref(false);
const remoteModelsError = ref('');
const remoteFetchedModels = ref([]);
const dynamicNonLocalCache = ref([]);

const installingBackend = ref(false);
const hfInput = ref('');
const hfBusy = ref(false);
const hfError = ref('');
const hfResults = ref([]);
const chatScroll = ref(null);
const inputEl = ref(null);
let statusTimer = null;

// Multilingual Voice Copilot (Offline Whisper TR/DE/EN + Natural Neural/SAPI TTS)
const voiceStatus = ref(null);
const voiceLang = ref('auto');
const autoSendVoice = ref(true);
const autoSpeakReplies = ref(true);
const autoStopSilence = ref(true);
const micRecording = ref(false);
const micTranscribing = ref(false);
const micLevelPct = ref(0);
const micElapsedSec = ref(0);
const isSpeakingVoice = ref(false);
const speakingMsgId = ref('');
const installingWhisper = ref(false);
const whisperInstallPct = ref(0);
const whisperInstallPhase = ref('');
let micPollTimer = null;
let speakPollTimer = null;
let speakStartedAtMs = 0;

async function loadVoiceStatus() {
  try {
    const r = await api('/api/ecosystem/remote-voice/status');
    if (r?.ok) {
      voiceStatus.value = r;
      if (r.config) {
        voiceLang.value = r.config.voiceLanguage || 'auto';
        autoSendVoice.value = r.config.autoSendVoiceInAiChat !== false;
        autoSpeakReplies.value = r.config.autoSpeakAiChatReplies !== false;
        autoStopSilence.value = r.config.autoStopMicOnSilence !== false;
      }
      isSpeakingVoice.value = !!(r.isSpeaking ?? r.speaking);
      if (!isSpeakingVoice.value) speakingMsgId.value = '';
      installingWhisper.value = !!r.whisperInstalling;
      whisperInstallPct.value = Number(r.whisperInstallPct || 0);
      whisperInstallPhase.value = r.whisperInstallPhase || '';
    }
  } catch {}
}

async function saveVoicePrefs(patch) {
  if ('voiceLanguage' in patch) voiceLang.value = patch.voiceLanguage;
  if ('autoSendVoiceInAiChat' in patch) autoSendVoice.value = !!patch.autoSendVoiceInAiChat;
  if ('autoSpeakAiChatReplies' in patch) autoSpeakReplies.value = !!patch.autoSpeakAiChatReplies;
  if ('autoStopMicOnSilence' in patch) autoStopSilence.value = !!patch.autoStopMicOnSilence;
  try {
    const r = await api('/api/ecosystem/remote-voice/config', patch);
    if (r?.ok) voiceStatus.value = r;
  } catch {}
}

async function installOfflineWhisper(tier = 'base') {
  if (installingWhisper.value) return;
  installingWhisper.value = true;
  notify(`Installing Offline Multilingual Whisper Voice Engine (${tier === 'small' ? '~466 MB Small' : '~142 MB Base'} — TR / DE / EN + 96 languages)…`);
  try {
    const r = await api('/api/ecosystem/voice/install-whisper', { tier });
    notify(r?.message || 'Offline Whisper multilingual voice ready!', !r?.ok);
    await loadVoiceStatus();
  } catch (err) {
    notify(`Whisper install error: ${err?.message || err}`, true);
  } finally {
    installingWhisper.value = false;
  }
}

function stopMicPoll() {
  if (micPollTimer) {
    clearInterval(micPollTimer);
    micPollTimer = null;
  }
}

function clearMicTimer() {
  stopMicPoll();
}

function stopSpeakPoll() {
  if (speakPollTimer) {
    clearInterval(speakPollTimer);
    speakPollTimer = null;
  }
}

function startSpeakStatusPoll() {
  stopSpeakPoll();
  speakStartedAtMs = Date.now();
  speakPollTimer = setInterval(async () => {
    if (!isSpeakingVoice.value) {
      stopSpeakPoll();
      return;
    }
    const elapsed = Date.now() - speakStartedAtMs;
    if (elapsed > 60000) {
      isSpeakingVoice.value = false;
      speakingMsgId.value = '';
      stopSpeakPoll();
      return;
    }
    try {
      const ms = await api('/api/ecosystem/voice/mic-status');
      const activeSpeak = Boolean(ms?.speaking ?? ms?.isSpeaking);
      if (!activeSpeak && elapsed >= 700) {
        isSpeakingVoice.value = false;
        speakingMsgId.value = '';
        stopSpeakPoll();
      }
    } catch {}
  }, 360);
}

async function startVoiceMic() {
  if (micRecording.value || micTranscribing.value || sending.value) return;
  if (isSpeakingVoice.value) {
    await stopSpeakingAloud();
  }
  try {
    const r = await api('/api/ecosystem/voice/mic-start', { lang: voiceLang.value });
    if (!r?.ok) {
      notify(r?.message || 'Could not start microphone.', true);
      return;
    }
    micRecording.value = true;
    micLevelPct.value = 0;
    micElapsedSec.value = 0;
    stopMicPoll();
    micPollTimer = setInterval(pollVoiceMic, 220);
  } catch (err) {
    notify(`Microphone error: ${err?.message || err}`, true);
  }
}

async function pollVoiceMic() {
  if (!micRecording.value && !micTranscribing.value && !installingWhisper.value) {
    stopMicPoll();
    return;
  }
  try {
    const r = await api('/api/ecosystem/voice/mic-status');
    if (r) {
      installingWhisper.value = !!r.whisperInstalling;
      whisperInstallPct.value = Number(r.whisperInstallPct || 0);
      whisperInstallPhase.value = r.whisperInstallPhase || '';
      if (voiceStatus.value) {
        voiceStatus.value.whisperInstalling = !!r.whisperInstalling;
        voiceStatus.value.whisperInstallPct = whisperInstallPct.value;
        voiceStatus.value.whisperInstallPhase = whisperInstallPhase.value;
      }
    }
    // Keep polling while mic-stop is bootstrapping/transcribing Whisper so whisperInstallPct updates live!
    if (micTranscribing.value) return;
    if (!r?.recording) {
      stopMicPoll();
      micRecording.value = false;
      return;
    }
    micLevelPct.value = Number(r.levelPct || 0);
    micElapsedSec.value = Number(r.elapsedSec || 0);
    if (r.autoStopReady && autoStopSilence.value && !micTranscribing.value) {
      await stopAndSendVoiceMic();
    }
  } catch {}
}

async function cancelVoiceMic() {
  stopMicPoll();
  micRecording.value = false;
  micLevelPct.value = 0;
  try { await api('/api/ecosystem/voice/mic-cancel', {}); } catch {}
}

async function stopAndSendVoiceMic() {
  if (micTranscribing.value) return;
  micRecording.value = false;
  micTranscribing.value = true;
  if (!micPollTimer) {
    micPollTimer = setInterval(pollVoiceMic, 240);
  }
  try {
    const r = await api('/api/ecosystem/voice/mic-stop', { executeCommand: false });
    if (r?.ok && r.transcript) {
      if (autoSendVoice.value) {
        await sendPrompt(r.transcript, true);
      } else {
        draft.value = draft.value ? `${draft.value} ${r.transcript}`.trim() : r.transcript;
        await nextTick();
        inputEl.value?.focus();
        notify(`Recognized (${r.sttEngineUsed}): "${r.transcript}"`);
      }
    } else {
      notify(r?.message || 'No clear speech recognized — check mic mute switch.', true);
    }
  } catch (err) {
    notify(`Voice recognition error: ${err?.message || err}`, true);
  } finally {
    stopMicPoll();
    micTranscribing.value = false;
    loadVoiceStatus();
  }
}

async function speakMessageAloud(text, msgId = '') {
  if (!text) return;
  if (isSpeakingVoice.value && msgId && speakingMsgId.value === msgId) {
    await stopSpeakingAloud();
    return;
  }
  isSpeakingVoice.value = true;
  speakingMsgId.value = msgId || 'manual';
  startSpeakStatusPoll();
  try {
    const r = await api('/api/ecosystem/voice/speak', { text, lang: voiceLang.value });
    if (!r?.ok) {
      isSpeakingVoice.value = false;
      speakingMsgId.value = '';
      stopSpeakPoll();
    } else if (r.isSpeaking === false && !r.speaking) {
      setTimeout(async () => {
        try {
          const ms = await api('/api/ecosystem/voice/mic-status');
          if (!(ms?.speaking ?? ms?.isSpeaking)) {
            isSpeakingVoice.value = false;
            speakingMsgId.value = '';
            stopSpeakPoll();
          }
        } catch {
          isSpeakingVoice.value = false;
          speakingMsgId.value = '';
          stopSpeakPoll();
        }
      }, 250);
    }
  } catch {
    isSpeakingVoice.value = false;
    speakingMsgId.value = '';
    stopSpeakPoll();
  }
}

async function testSpeakQuick() {
  const sampleByLang = {
    tr: 'Merhaba! Yapay zeka sesli asistan hazır.',
    de: 'Hallo! Der KI-Sprachassistent ist bereit.',
    en: 'Hello! Voice Copilot is online and ready.'
  };
  const phrase = sampleByLang[voiceLang.value] || sampleByLang.en;
  await speakMessageAloud(phrase, 'test_voice');
}

async function stopSpeakingAloud() {
  stopSpeakPoll();
  isSpeakingVoice.value = false;
  speakingMsgId.value = '';
  try { await api('/api/ecosystem/voice/stop-speaking', {}); } catch {}
}

function consumePrefill() {
  if (store.assistantPrefill) {
    draft.value = store.assistantPrefill;
    store.assistantPrefill = '';
    nextTick(() => inputEl.value?.focus());
  }
}

watch(() => store.assistantPrefill, val => {
  if (val) consumePrefill();
});

const cfg = computed(() => status.value?.config || {
  selectedModel: '',
  customModelsDir: '',
  backendMode: 'local_llama',
  localBackendFlavor: 'auto',
  gpuDevice: 'auto',
  contextSize: 0,
  maxOutputTokens: 2048,
  maxHistoryMessages: 10,
  maxTurnChars: 2400,
  gpuLayers: -1,
  temperature: 0.3,
  topP: 0.95,
  topK: 40,
  minP: 0.05,
  repeatPenalty: 1.08,
  presencePenalty: 0,
  frequencyPenalty: 0,
  seed: -1,
  stopSequences: '',
  reasoningMode: 'auto',
  showThinkingProcess: false,
  customSystemPrompt: '',
  customToolInstructions: '',
  systemPromptMode: 'append',
  autoDeterministicGrounding: true,
  savedPromptPresets: [],
  includeToolsInPrompt: true,
  includeUncensoredModels: false,
  externalApiBaseUrl: 'http://127.0.0.1:11434/v1',
  externalApiKey: '',
  externalModelName: '',
  idleUnloadSec: 600,
  useWebResearch: true,
  useRigContext: true,
  confirmActions: true,
  allowWhileGaming: false,
  allowFullOsPowerShell: false,
  enableSpeculativeDraft: false,
  kvCacheTypeK: 'q8_0',
  kvCacheTypeV: 'q8_0',
  flashAttention: 'on',
  batchSize: 0,
  microBatchSize: 0,
  cpuThreads: 0,
  parallelSlots: 1,
  extraLlamaArgs: '',
  maxAgentSteps: 4
});

function resolveCfgKey(candidates, fallback) {
  const raw = status.value?.config;
  if (raw && typeof raw === 'object') {
    for (const k of candidates) {
      if (k in raw) return k;
    }
  }
  return fallback || candidates[0];
}

function readCfgField(candidates, defaultVal) {
  const c = cfg.value || {};
  for (const k of candidates) {
    if (c[k] !== undefined && c[k] !== null) return c[k];
  }
  return defaultVal;
}

function formatStopSequencesForInput(val) {
  if (Array.isArray(val)) return val.join(', ');
  return typeof val === 'string' ? val : '';
}

function serializeStopSequencesValue(rawText) {
  const parts = String(rawText || '')
    .split(/[\n,]+/)
    .map(s => s.trim())
    .filter(Boolean);
  if (Array.isArray(status.value?.config?.stopSequences)) {
    return parts;
  }
  return parts.join(', ');
}

const CONTEXT_PRESET_VALUES = [0, 2048, 4096, 8192, 12288, 16384, 24576, 32768, 65536, 131072, 262144];
const MAX_OUTPUT_PRESETS = [512, 1024, 2048, 4096, 8192, 16384];
const KV_CACHE_TYPES = ['q8_0', 'f16', 'q5_1', 'q5_0', 'q4_0', 'iq4_nl'];

const NON_LOCAL_PROVIDER_CATALOG = [
  { id: 'ucc_cloud_turbo', name: 'Zero-Key UCC Cloud Turbo Edge (ucc.zuhal.dev)', baseUrl: 'https://ucc.zuhal.dev/api/room/auto/turbo', defaultModel: 'ucc-turbo-auto', zeroKey: true, hint: 'Zero API key needed — instant Llama 3.3 70B, Mistral Large & DeepSeek-V3 edge routing.' },
  { id: 'gemini', name: 'Google Gemini API (AI Studio)', baseUrl: 'https://generativelanguage.googleapis.com/v1beta/openai', defaultModel: 'gemini-2.5-flash', zeroKey: false, hint: 'Free-tier AI Studio key supported; fast 1M-context reasoning & vision.' },
  { id: 'openrouter', name: 'OpenRouter (All Frontier & Free Models)', baseUrl: 'https://openrouter.ai/api/v1', defaultModel: 'google/gemini-2.5-flash', zeroKey: false, hint: 'Single API key reaches Claude, GPT, Gemini, DeepSeek, Qwen, Llama & :free models.' },
  { id: 'groq', name: 'Groq LPU (800+ tok/s)', baseUrl: 'https://api.groq.com/openai/v1', defaultModel: 'llama-3.3-70b-versatile', zeroKey: false, hint: 'Ultra-low latency LPU inference for Llama 3.3 70B, Llama 4 Scout & Qwen.' },
  { id: 'mistral', name: 'Mistral AI (La Plateforme)', baseUrl: 'https://api.mistral.ai/v1', defaultModel: 'mistral-large-latest', zeroKey: false, hint: 'Mistral Large, Mistral Small, Codestral & Pixtral.' },
  { id: 'cerebras', name: 'Cerebras Wafer-Scale (2,200+ tok/s)', baseUrl: 'https://api.cerebras.ai/v1', defaultModel: 'llama-3.3-70b', zeroKey: false, hint: 'Instant wafer-scale Llama & Qwen generation.' },
  { id: 'sambanova', name: 'SambaNova Cloud RDU', baseUrl: 'https://api.sambanova.ai/v1', defaultModel: 'DeepSeek-V3-0324', zeroKey: false, hint: 'High-speed RDU hosting for DeepSeek-V3, DeepSeek-R1 & Llama 3.3 70B.' },
  { id: 'cohere', name: 'Cohere Compatibility API', baseUrl: 'https://api.cohere.ai/compatibility/v1', defaultModel: 'command-a-03-2025', zeroKey: false, hint: 'Strong multilingual EN / TR / DE Command-A reasoning & tool use.' },
  { id: 'fireworks', name: 'Fireworks AI Inference', baseUrl: 'https://api.fireworks.ai/inference/v1', defaultModel: 'accounts/fireworks/models/llama-v3p3-70b-instruct', zeroKey: false, hint: 'Fast serverless open-weight DeepSeek, Qwen & Llama models.' },
  { id: 'openai', name: 'OpenAI API (GPT-4.1 / o3 / o4-mini)', baseUrl: 'https://api.openai.com/v1', defaultModel: 'gpt-4.1-mini', zeroKey: false, hint: 'Official OpenAI platform models.' },
  { id: 'anthropic', name: 'Anthropic Claude (OpenAI-Compat)', baseUrl: 'https://api.anthropic.com/v1', defaultModel: 'claude-sonnet-4-20250514', zeroKey: false, hint: 'Official Anthropic OpenAI-compatible chat completions & /v1/models.' },
  { id: 'deepseek', name: 'DeepSeek Official API', baseUrl: 'https://api.deepseek.com/v1', defaultModel: 'deepseek-chat', zeroKey: false, hint: 'Official DeepSeek-V3 (deepseek-chat) & DeepSeek-R1 (deepseek-reasoner).' },
  { id: 'xai', name: 'xAI Grok API', baseUrl: 'https://api.x.ai/v1', defaultModel: 'grok-3-mini', zeroKey: false, hint: 'xAI Grok-3 & Grok-3-Mini reasoning.' },
  { id: 'nebius', name: 'Nebius AI Token Factory', baseUrl: 'https://api.studio.nebius.com/v1', defaultModel: 'Qwen/Qwen2.5-72B-Instruct', zeroKey: false, hint: 'Hosted Qwen, Llama & DeepSeek models.' },
  { id: 'lemonade', name: 'AMD Lemonade Server (Local NPU / Hybrid Daemon)', baseUrl: 'http://127.0.0.1:8000/api/v1', defaultModel: 'auto', zeroKey: true, hint: 'Managed local AMD Lemonade Server (:8000 / :13305) with KV cache reuse.' },
  { id: 'custom_openai', name: 'Ollama / LM Studio / Custom OpenAI URL', baseUrl: 'http://127.0.0.1:11434/v1', defaultModel: 'qwen3:8b', zeroKey: true, hint: 'Connect to local Ollama (:11434/v1), LM Studio (:1234/v1), vLLM, or any LAN server.' }
];

const BUILTIN_ZERO_KEY_NON_LOCAL = [
  { selector: 'cloud:ucc_cloud_turbo:ucc-turbo-auto', label: 'UCC Cloud Turbo • Auto Best (Zero-Key Edge • 0 MB VRAM)', providerId: 'ucc_cloud_turbo', zeroKey: true },
  { selector: 'cloud:ucc_cloud_turbo:groq/llama-3.3-70b-versatile', label: 'UCC Edge • Groq Llama 3.3 70B Versatile (Zero-Key)', providerId: 'ucc_cloud_turbo', zeroKey: true },
  { selector: 'cloud:ucc_cloud_turbo:mistral/mistral-large-latest', label: 'UCC Edge • Mistral Large Latest (Zero-Key)', providerId: 'ucc_cloud_turbo', zeroKey: true },
  { selector: 'cloud:ucc_cloud_turbo:sambanova/DeepSeek-V3-0324', label: 'UCC Edge • SambaNova DeepSeek-V3-0324 (Zero-Key)', providerId: 'ucc_cloud_turbo', zeroKey: true },
  { selector: 'lemonade:auto', label: 'AMD Lemonade Server • Auto Loaded Model', providerId: 'lemonade', zeroKey: true }
];

const FALLBACK_BUILTIN_PROMPT_PRESETS = [
  { id: 'default_concierge', name: 'Default UCC Concierge', systemPromptMode: 'append', customSystemPrompt: '', autoDeterministicGrounding: true },
  { id: 'concise_direct', name: 'Ultra-Concise Direct', systemPromptMode: 'append', customSystemPrompt: 'Keep every answer crisp, direct, and under 4 bullet points unless explicitly asked for deep detail.', autoDeterministicGrounding: true },
  { id: 'pc_architect', name: 'Deep Systems & PC Doctor', systemPromptMode: 'append', customSystemPrompt: 'Prioritize root-cause Windows/GPU/VRAM/audio/frametime diagnostics, cite exact telemetry values, and explain reversible fixes.', autoDeterministicGrounding: true },
  { id: 'coding_json', name: 'Pure Coding & Technical LLM', systemPromptMode: 'raw_exact', customSystemPrompt: 'You are an expert senior software engineer and systems architect. Answer with clean, production-grade code and concise technical reasoning.', autoDeterministicGrounding: false },
  { id: 'creative_uncensored', name: 'Pure Roleplay / Creative Writer', systemPromptMode: 'raw_exact', customSystemPrompt: 'You are an imaginative, articulate creative writing partner. Stay immersed in the requested tone and narrative without unnecessary disclaimers.', autoDeterministicGrounding: false }
];

function isNonLocalSelector(sel) {
  const s = String(sel || '').trim().toLowerCase();
  return s.startsWith('cloud:') || s.startsWith('lemonade:') || s.startsWith('external:');
}

const isNonLocalActive = computed(() =>
  isNonLocalSelector(cfg.value?.selectedModel) || cfg.value?.backendMode === 'external_openai'
);

function formatNonLocalSelectorLabel(selector) {
  const s = String(selector || '').trim();
  if (!s) return 'Auto Best Local / Hybrid';
  const lower = s.toLowerCase();
  if (lower.startsWith('lemonade:')) {
    const mod = s.slice('lemonade:'.length) || 'auto';
    return `AMD Lemonade • ${mod}`;
  }
  if (lower.startsWith('external:')) {
    const mod = s.slice('external:'.length) || cfg.value?.externalModelName || 'Custom API';
    return `External OpenAI API • ${mod}`;
  }
  if (lower.startsWith('cloud:')) {
    const rest = s.slice('cloud:'.length);
    const colonIdx = rest.indexOf(':');
    if (colonIdx > 0) {
      const pid = rest.slice(0, colonIdx);
      const mod = rest.slice(colonIdx + 1);
      const pMeta = NON_LOCAL_PROVIDER_CATALOG.find(p => p.id.toLowerCase() === pid.toLowerCase());
      const shortProv = pMeta ? pMeta.name.split(' (')[0] : pid;
      return `${shortProv} • ${mod}`;
    }
    return `Cloud • ${rest}`;
  }
  return s;
}

const allNonLocalModelOptions = computed(() => {
  const map = new Map();
  const pushOpt = (selector, label, meta = {}) => {
    const sel = String(selector || '').trim();
    if (!sel) return;
    if (!map.has(sel)) {
      map.set(sel, {
        selector: sel,
        label: label || formatNonLocalSelectorLabel(sel),
        ...meta
      });
    }
  };

  for (const m of (status.value?.nonLocalModels || [])) {
    const sel = m.selector || m.value || m.id;
    const lbl = m.label || m.displayName || m.name || formatNonLocalSelectorLabel(sel);
    pushOpt(sel, lbl, m);
  }

  for (const b of BUILTIN_ZERO_KEY_NON_LOCAL) {
    pushOpt(b.selector, b.label, b);
  }

  for (const p of (hybridMini.value?.config?.cloudProviders || [])) {
    if (p.id && p.chatModel && (p.enabled || p.hasKey || p.zeroKeyReady || /127\.0\.0\.1|localhost/i.test(p.baseUrl || ''))) {
      const sel = `cloud:${p.id}:${p.chatModel}`;
      const shortName = String(p.name || p.id).split(' (')[0];
      pushOpt(sel, `${shortName} • ${p.chatModel}${p.zeroKeyReady ? ' (Zero-Key)' : ''}`, { providerId: p.id, hasKey: p.hasKey });
    }
  }

  if (cfg.value?.externalModelName) {
    pushOpt(`external:${cfg.value.externalModelName}`, `External API • ${cfg.value.externalModelName}`);
  }

  for (const dm of dynamicNonLocalCache.value) {
    pushOpt(dm.selector, dm.label, dm);
  }

  if (isNonLocalSelector(cfg.value?.selectedModel)) {
    pushOpt(cfg.value.selectedModel, formatNonLocalSelectorLabel(cfg.value.selectedModel));
  }

  return Array.from(map.values());
});

const autoLocalModelHint = computed(() => {
  if (status.value?.autoBestLocalModel) return status.value.autoBestLocalModel;
  if (!isNonLocalActive.value && status.value?.selectedModel && !isNonLocalSelector(status.value.selectedModel)) {
    return status.value.selectedModel;
  }
  const firstLocal = status.value?.installedModels?.[0]?.fileName;
  return firstLocal || 'Detecting…';
});

const activeNonLocalModelLabel = computed(() => {
  const sel = cfg.value?.selectedModel || '';
  if (isNonLocalSelector(sel)) {
    const found = allNonLocalModelOptions.value.find(o => o.selector === sel);
    return found?.label || formatNonLocalSelectorLabel(sel);
  }
  if (cfg.value?.backendMode === 'external_openai') {
    return `External API • ${cfg.value.externalModelName || cfg.value.externalApiBaseUrl || 'OpenAI-Compatible'}`;
  }
  return '';
});

const totalToolCount = computed(() =>
  toolsData.value?.count || toolsData.value?.tools?.length || status.value?.toolCount || 64
);

const activeEnabledToolCount = computed(() => {
  if (cfg.value?.includeToolsInPrompt === false) return 0;
  if (typeof status.value?.enabledToolCount === 'number') return status.value.enabledToolCount;
  if (typeof toolsData.value?.enabledCount === 'number') return toolsData.value.enabledCount;
  if (Array.isArray(toolsData.value?.tools)) {
    return toolsData.value.tools.filter(t => t.enabled !== false).length;
  }
  return totalToolCount.value;
});

const currentMaxAgentSteps = computed(() =>
  Number(cfg.value?.maxAgentSteps ?? toolsData.value?.maxAgentSteps ?? status.value?.maxAgentSteps ?? 4)
);

const builtInPromptPresetsList = computed(() => {
  const list = status.value?.builtInPromptPresets;
  return Array.isArray(list) && list.length ? list : FALLBACK_BUILTIN_PROMPT_PRESETS;
});

const savedPromptPresetsList = computed(() => {
  const list = cfg.value?.savedPromptPresets || status.value?.savedPromptPresets || [];
  return Array.isArray(list) ? list : [];
});

const availableNlProviders = computed(() => {
  const map = new Map();
  for (const p of NON_LOCAL_PROVIDER_CATALOG) {
    map.set(p.id, { ...p });
  }
  for (const hp of (hybridMini.value?.config?.cloudProviders || [])) {
    if (!hp?.id) continue;
    const existing = map.get(hp.id) || {
      id: hp.id,
      name: hp.name || hp.id,
      baseUrl: hp.baseUrl || '',
      defaultModel: hp.chatModel || 'auto',
      zeroKey: !!hp.zeroKeyReady,
      hint: hp.notes || 'Configured OpenAI-compatible provider.'
    };
    map.set(hp.id, {
      ...existing,
      savedBaseUrl: hp.baseUrl || existing.baseUrl,
      savedModel: hp.chatModel || existing.defaultModel,
      hasKey: !!hp.hasKey,
      enabled: !!hp.enabled
    });
  }
  return Array.from(map.values());
});

const currentNlProviderMeta = computed(() =>
  availableNlProviders.value.find(p => p.id === nlProviderId.value) || NON_LOCAL_PROVIDER_CATALOG[0]
);

const filteredRemoteFetchedModels = computed(() => {
  const q = nlModelFilter.value.trim().toLowerCase();
  if (!q) return remoteFetchedModels.value;
  return remoteFetchedModels.value.filter(m =>
    `${m.id} ${m.label || ''} ${m.description || ''}`.toLowerCase().includes(q)
  );
});

function buildNonLocalSelector(providerId, modelId) {
  const pid = String(providerId || 'ucc_cloud_turbo').trim();
  const mid = String(modelId || 'auto').trim() || 'auto';
  if (pid === 'lemonade') return `lemonade:${mid}`;
  if (pid === 'external') return `external:${mid}`;
  return `cloud:${pid}:${mid}`;
}

async function loadHybridMiniStatus() {
  try {
    const r = await api('/api/assistant/hybrid/status');
    if (r?.ok) {
      hybridMini.value = r;
      syncNlInputsFromProvider(nlProviderId.value, false);
    }
  } catch {}
}

function syncNlInputsFromProvider(providerId, clearFetched = true) {
  nlProviderId.value = providerId;
  const meta = availableNlProviders.value.find(p => p.id === providerId) || NON_LOCAL_PROVIDER_CATALOG[0];
  if (providerId === 'lemonade' && hybridMini.value?.config) {
    nlBaseUrl.value = hybridMini.value.config.lemonadeBaseUrl || meta.baseUrl;
    nlModelId.value = hybridMini.value.config.lemonadeModel || 'auto';
  } else {
    nlBaseUrl.value = meta.savedBaseUrl || meta.baseUrl || '';
    nlModelId.value = meta.savedModel || meta.defaultModel || '';
  }
  nlApiKey.value = '';
  remoteModelsError.value = '';
  if (clearFetched) {
    remoteFetchedModels.value = [];
    nlModelFilter.value = '';
  }
}

async function saveNonLocalProviderInline(silent = false) {
  if (savingNlProviderBusy.value) return false;
  savingNlProviderBusy.value = true;
  try {
    const pid = nlProviderId.value;
    const meta = currentNlProviderMeta.value;
    const cleanUrl = nlBaseUrl.value.trim();
    const cleanModel = nlModelId.value.trim() || meta.defaultModel || 'auto';
    const cleanKey = nlApiKey.value.trim();

    if (pid === 'lemonade') {
      const hr = await api('/api/assistant/hybrid/config', {
        lemonadeEnabled: true,
        ...(cleanUrl ? { lemonadeBaseUrl: cleanUrl } : {}),
        lemonadeModel: cleanModel === 'auto' ? '' : cleanModel
      });
      if (hr?.ok) hybridMini.value = hr;
    } else {
      const provPatch = {
        id: pid,
        name: meta.name || pid,
        enabled: true,
        ...(cleanUrl ? { baseUrl: cleanUrl } : {}),
        chatModel: cleanModel,
        ...(cleanKey ? { apiKey: cleanKey } : {})
      };
      const hr = await api('/api/assistant/hybrid/config', {
        cloudRoutingEnabled: true,
        cloudProviders: [provPatch]
      });
      if (hr?.ok) hybridMini.value = hr;

      if (pid === 'custom_openai') {
        await updateCfg({
          externalApiBaseUrl: cleanUrl || cfg.value.externalApiBaseUrl,
          externalModelName: cleanModel,
          ...(cleanKey ? { externalApiKey: cleanKey } : {})
        });
      }
    }
    nlApiKey.value = '';
    await loadStatus();
    if (!silent) {
      notify(`Saved ${meta.name.split(' (')[0]} endpoint & credentials.`);
    }
    return true;
  } catch (err) {
    notify(`Could not save provider settings: ${err?.message || err}`, true);
    return false;
  } finally {
    savingNlProviderBusy.value = false;
  }
}

async function fetchRemoteProviderModels() {
  if (remoteModelsBusy.value) return;
  remoteModelsBusy.value = true;
  remoteModelsError.value = '';
  try {
    if (nlApiKey.value.trim()) {
      await saveNonLocalProviderInline(true);
    }
    const payload = {
      providerId: nlProviderId.value,
      provider: nlProviderId.value,
      baseUrl: nlBaseUrl.value.trim(),
      ...(nlApiKey.value.trim() ? { apiKey: nlApiKey.value.trim() } : {})
    };
    const r = await api('/api/assistant/models/list-remote', payload);
    if (r?.ok) {
      const rawItems = r.models || r.items || r.data || [];
      const parsed = rawItems.map(item => {
        if (typeof item === 'string') {
          const sel = buildNonLocalSelector(nlProviderId.value, item);
          return { id: item, label: `${currentNlProviderMeta.value.name.split(' (')[0]} • ${item}`, selector: sel, contextLength: 0, description: '' };
        }
        const mid = item.id || item.modelId || item.model || item.name || '';
        const sel = item.selector || buildNonLocalSelector(nlProviderId.value, mid);
        const ctx = Number(item.contextLength || item.context_length || item.maxContextTokens || 0);
        return {
          id: mid,
          label: item.label || item.displayName || `${currentNlProviderMeta.value.name.split(' (')[0]} • ${mid}`,
          selector: sel,
          contextLength: ctx,
          description: item.description || item.ownedBy || ''
        };
      }).filter(m => m.id);
      remoteFetchedModels.value = parsed;
      const merged = [...dynamicNonLocalCache.value];
      for (const pm of parsed.slice(0, 60)) {
        if (!merged.some(x => x.selector === pm.selector)) merged.push(pm);
      }
      dynamicNonLocalCache.value = merged;
      if (parsed.length && !nlModelId.value.trim()) {
        nlModelId.value = parsed[0].id;
      }
      notify(r.message || `Fetched ${parsed.length} model(s) from ${currentNlProviderMeta.value.name.split(' (')[0]}.`);
    } else {
      remoteModelsError.value = r?.message || 'Could not fetch remote /models list.';
      notify(remoteModelsError.value, true);
    }
  } catch (err) {
    remoteModelsError.value = String(err?.message || err);
    notify(`Remote /models lookup failed: ${remoteModelsError.value}`, true);
  } finally {
    remoteModelsBusy.value = false;
  }
}

async function activateNonLocalSelection(modelIdOverride = '', selectorOverride = '') {
  const targetModel = String(modelIdOverride || nlModelId.value || currentNlProviderMeta.value.defaultModel || 'auto').trim();
  nlModelId.value = targetModel;
  await saveNonLocalProviderInline(true);
  const selector = selectorOverride || buildNonLocalSelector(nlProviderId.value, targetModel);
  const lbl = formatNonLocalSelectorLabel(selector);
  if (!dynamicNonLocalCache.value.some(x => x.selector === selector)) {
    dynamicNonLocalCache.value = [...dynamicNonLocalCache.value, { selector, label: lbl, id: targetModel }];
  }
  await selectUnifiedModel(selector);
}

async function selectUnifiedModel(val) {
  const clean = String(val ?? '').trim();
  const patch = { selectedModel: clean };
  if (cfg.value?.backendMode === 'external_openai' && !clean.toLowerCase().startsWith('external:')) {
    patch.backendMode = 'local_llama';
  }
  await updateCfg(patch);
}

async function pickModelsFolder() {
  try {
    const r = await api('/api/playnite-parity/pick-folder', {
      title: 'Choose AI GGUF Models Folder (Any Drive)',
      initialDir: cfg.value.customModelsDir || status.value?.modelsDir || ''
    });
    if (r?.ok && r.path) {
      await updateCfg({ customModelsDir: r.path });
      notify(`AI models folder updated: ${r.path}`);
    }
  } catch (err) {
    notify(`Folder picker error: ${err?.message || err}`, true);
  }
}

async function installLlamaBackend(flavor = 'auto') {
  if (installingBackend.value) return;
  installingBackend.value = true;
  notify(`Downloading & extracting official llama.cpp (${flavor.toUpperCase()}) engine...`);
  try {
    const r = await api('/api/assistant/backend/install', { flavor });
    notify(r?.message || 'Installed llama.cpp backend.', !r?.ok);
    await loadStatus();
  } catch (err) {
    notify(`Engine install error: ${err?.message || err}`, true);
  } finally {
    installingBackend.value = false;
  }
}

const quickPrompts = [
  'How can I update my DRM-free games and where is it in the app?',
  'What should I play today?',
  'How do I watch a movie together with my friend?',
  'Do I have duplicate files or wasted disk space?',
  'Check my system health, GPU temps and VRAM holders',
  'Turn on the Full performance overlay'
];

function escapeHtml(s) {
  return String(s || '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

function formatAiText(raw) {
  return escapeHtml(raw)
    .replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>')
    .replace(/`([^`\n]+)`/g, '<code class="ai-inline-code">$1</code>')
    .replace(/^\s*[-*]\s+/gm, '• ');
}

async function scrollToBottom() {
  await nextTick();
  if (chatScroll.value) chatScroll.value.scrollTop = chatScroll.value.scrollHeight;
}

async function loadStatus() {
  try {
    const r = await api('/api/assistant/status');
    if (r?.ok) {
      status.value = r;
      if (!promptDraftDirty.value) {
        promptDraft.value = r.config?.customSystemPrompt || '';
      }
      if (!toolInstructionsDirty.value) {
        toolInstructionsDraft.value = r.config?.customToolInstructions || '';
      }
      if (!stopSequencesDirty.value) {
        stopSequencesDraft.value = formatStopSequencesForInput(r.config?.stopSequences);
      }
    }
  } catch {}
}

function loadBuiltinPromptIntoEditor() {
  const base = status.value?.defaultBaseSystemPrompt || '';
  if (!base) return;
  promptDraft.value = base;
  promptDraftDirty.value = true;
  updateCfg({ systemPromptMode: 'override', customSystemPrompt: base });
  notify('Loaded built-in core prompt into editor in Override mode — edit any lines and click Save System Prompt!');
}

async function savePromptDraft() {
  promptDraftDirty.value = false;
  toolInstructionsDirty.value = false;
  await updateCfg({
    customSystemPrompt: promptDraft.value,
    customToolInstructions: toolInstructionsDraft.value
  });
  notify('Saved Core System Prompt & Tool Header live!');
}

async function resetPromptToDefault() {
  promptDraft.value = '';
  promptDraftDirty.value = false;
  toolInstructionsDraft.value = '';
  toolInstructionsDirty.value = false;
  compiledPromptPreview.value = null;
  await updateCfg({
    customSystemPrompt: '',
    customToolInstructions: '',
    systemPromptMode: 'append',
    autoDeterministicGrounding: true
  });
  notify('Restored default built-in Core System Prompt.');
}

async function applyPromptPreset(preset) {
  if (!preset) return;
  const pText = preset.customSystemPrompt ?? preset.prompt ?? preset.systemPrompt ?? '';
  const pMode = preset.systemPromptMode ?? preset.mode ?? (pText ? 'override' : 'append');
  promptDraft.value = pText;
  promptDraftDirty.value = false;
  const patch = {
    customSystemPrompt: pText,
    systemPromptMode: pMode
  };
  if (preset.customToolInstructions !== undefined) {
    toolInstructionsDraft.value = preset.customToolInstructions || '';
    toolInstructionsDirty.value = false;
    patch.customToolInstructions = toolInstructionsDraft.value;
  }
  if (typeof preset.autoDeterministicGrounding === 'boolean') {
    patch.autoDeterministicGrounding = preset.autoDeterministicGrounding;
  }
  if (typeof preset.includeToolsInPrompt === 'boolean') {
    patch.includeToolsInPrompt = preset.includeToolsInPrompt;
  }
  if (typeof preset.temperature === 'number') {
    patch.temperature = preset.temperature;
  }
  await updateCfg(patch);
  notify(`Applied prompt preset: ${preset.name || preset.label || preset.id}`);
}

async function saveCustomPromptPreset() {
  const name = newPresetName.value.trim();
  if (!name) {
    notify('Enter a Preset Name first.', true);
    return;
  }
  if (promptPresetBusy.value) return;
  promptPresetBusy.value = true;
  try {
    const r = await api('/api/assistant/prompt-presets/save', {
      name,
      prompt: promptDraft.value,
      customSystemPrompt: promptDraft.value,
      mode: cfg.value.systemPromptMode || 'override',
      systemPromptMode: cfg.value.systemPromptMode || 'override',
      customToolInstructions: toolInstructionsDraft.value,
      autoDeterministicGrounding: cfg.value.autoDeterministicGrounding !== false
    });
    if (r?.ok) {
      newPresetName.value = '';
      promptDraftDirty.value = false;
      toolInstructionsDirty.value = false;
      if (r.status?.ok) status.value = r.status;
      else if (r.config) status.value = r;
      else await loadStatus();
      notify(r.message || `Saved prompt preset "${name}".`);
    } else {
      notify(r?.message || 'Could not save prompt preset.', true);
    }
  } catch (err) {
    notify(`Save preset error: ${err?.message || err}`, true);
  } finally {
    promptPresetBusy.value = false;
  }
}

async function deleteCustomPromptPreset(preset) {
  const targetId = preset?.id || preset?.name || '';
  const targetName = preset?.name || preset?.id || 'Custom Preset';
  if (!targetId || promptPresetBusy.value) return;
  if (!(await askConfirm(`Delete saved prompt preset "${targetName}"?`, 'Delete Prompt Preset'))) return;
  promptPresetBusy.value = true;
  try {
    const r = await api('/api/assistant/prompt-presets/delete', { id: targetId, name: preset?.name || targetId });
    if (r?.ok) {
      if (r.status?.ok) status.value = r.status;
      else if (r.config) status.value = r;
      else await loadStatus();
      notify(r.message || `Deleted preset "${targetName}".`);
    } else {
      notify(r?.message || 'Could not delete preset.', true);
    }
  } catch (err) {
    notify(`Delete preset error: ${err?.message || err}`, true);
  } finally {
    promptPresetBusy.value = false;
  }
}

async function fetchCompiledPromptPreview() {
  if (promptPreviewBusy.value) return;
  promptPreviewBusy.value = true;
  try {
    if (promptDraftDirty.value || toolInstructionsDirty.value) {
      promptDraftDirty.value = false;
      toolInstructionsDirty.value = false;
      await updateCfg({
        customSystemPrompt: promptDraft.value,
        customToolInstructions: toolInstructionsDraft.value
      });
    }
    const r = await api('/api/assistant/prompt-preview');
    if (r?.ok !== false && r) {
      const text = r.compiledPrompt ?? r.systemPrompt ?? r.prompt ?? '';
      const charCount = Number(r.charCount ?? text.length);
      const estimatedTokens = Number(r.estimatedTokens ?? Math.ceil(charCount / 4));
      compiledPromptPreview.value = {
        text,
        charCount,
        estimatedTokens,
        enabledToolCount: r.enabledToolCount ?? activeEnabledToolCount.value,
        mode: r.systemPromptMode ?? cfg.value.systemPromptMode ?? 'append'
      };
    } else {
      notify(r?.message || 'Could not build prompt preview.', true);
    }
  } catch (err) {
    notify(`Prompt preview error: ${err?.message || err}`, true);
  } finally {
    promptPreviewBusy.value = false;
  }
}

async function applySamplingPreset(kind) {
  if (kind === 'precise') {
    await updateCfg({ temperature: 0.2, topP: 0.9, topK: 30, minP: 0.05, repeatPenalty: 1.08, presencePenalty: 0, frequencyPenalty: 0 });
    notify('Applied Precise & Factual sampling preset (Temp 0.20).');
  } else if (kind === 'balanced') {
    await updateCfg({ temperature: 0.3, topP: 0.95, topK: 40, minP: 0.05, repeatPenalty: 1.08, presencePenalty: 0, frequencyPenalty: 0 });
    notify('Applied Balanced Default sampling preset (Temp 0.30).');
  } else if (kind === 'coding') {
    await updateCfg({ temperature: 0.1, topP: 0.85, topK: 20, minP: 0.06, repeatPenalty: 1.05, presencePenalty: 0, frequencyPenalty: 0 });
    notify('Applied Coding & JSON sampling preset (Temp 0.10).');
  } else if (kind === 'creative') {
    await updateCfg({ temperature: 0.85, topP: 0.98, topK: 60, minP: 0.03, repeatPenalty: 1.12, presencePenalty: 0.15, frequencyPenalty: 0.1 });
    notify('Applied Creative Writing sampling preset (Temp 0.85).');
  } else if (kind === 'reset_all') {
    stopSequencesDraft.value = '';
    stopSequencesDirty.value = false;
    await updateCfg({
      contextSize: 0,
      maxOutputTokens: 2048,
      maxHistoryMessages: 10,
      maxTurnChars: 2400,
      temperature: 0.3,
      topP: 0.95,
      topK: 40,
      minP: 0.05,
      repeatPenalty: 1.08,
      presencePenalty: 0,
      frequencyPenalty: 0,
      seed: -1,
      stopSequences: serializeStopSequencesValue(''),
      reasoningMode: 'auto',
      showThinkingProcess: false
    });
    notify('Reset all context, memory, sampling & reasoning parameters to defaults.');
  }
}

async function saveStopSequences() {
  stopSequencesDirty.value = false;
  await updateCfg({ stopSequences: serializeStopSequencesValue(stopSequencesDraft.value) });
}

async function updateAliasCfg(candidates, value) {
  const key = resolveCfgKey(candidates);
  await updateCfg({ [key]: value });
}

async function loadTools() {
  try {
    const r = await api('/api/assistant/tools');
    if (r?.ok) toolsData.value = r;
  } catch {}
}

async function loadHistory() {
  try {
    const r = await api('/api/assistant/history');
    if (r?.ok) {
      messages.value = r.messages || [];
      await scrollToBottom();
    }
  } catch {}
}

async function updateCfg(patch) {
  try {
    const r = await api('/api/assistant/config', { ...cfg.value, ...patch });
    if (r?.ok) {
      status.value = r;
      if ('selectedModel' in patch) {
        const chosen = patch.selectedModel;
        const label = isNonLocalSelector(chosen)
          ? formatNonLocalSelectorLabel(chosen)
          : (r.selectedModel || chosen || 'Auto Best Local / Hybrid');
        notify(`Active model set: ${label}`);
      }
    }
  } catch (err) {
    notify(`Config error: ${err?.message || err}`, true);
  }
}

async function applyToolSelection(payload, toastNote = '') {
  if (toolSelectionBusy.value) return;
  toolSelectionBusy.value = true;
  try {
    const r = await api('/api/assistant/tools/selection', payload);
    if (r?.ok) {
      if (Array.isArray(r.tools)) toolsData.value = r;
      else if (r.manifest?.tools) toolsData.value = r.manifest;
      else await loadTools();

      if (r.status?.ok) status.value = r.status;
      else await loadStatus();

      if (toastNote || r.message) notify(toastNote || r.message);
    } else {
      notify(r?.message || 'Could not update tool selection.', true);
    }
  } catch (err) {
    notify(`Tool selection error: ${err?.message || err}`, true);
  } finally {
    toolSelectionBusy.value = false;
  }
}

async function toggleSingleTool(toolName, enabled) {
  await applyToolSelection({ toggleTool: toolName, enabled: !!enabled });
}

async function toggleToolCategory(categoryName, enabled) {
  await applyToolSelection(
    { toggleCategory: categoryName, enabled: !!enabled },
    `${enabled ? 'Enabled' : 'Disabled'} all "${categoryName}" tools for LLM.`
  );
}

async function updateMaxAgentSteps(rawVal) {
  const clamped = Math.max(1, Math.min(16, Math.round(Number(rawVal) || 4)));
  await applyToolSelection({ maxAgentSteps: clamped }, `Max agent reasoning steps set to ${clamped}.`);
}

async function downloadModel(m) {
  try {
    const r = await api('/api/assistant/models/download', { modelId: m.id });
    notify(r?.message || 'Started download.', !r?.ok);
    if (r?.status?.ok) status.value = r.status;
    else await loadStatus();
  } catch (err) {
    notify(`Download failed: ${err?.message || err}`, true);
  }
}

async function pauseModelDl() {
  try {
    const r = await api('/api/assistant/models/pause', {});
    notify(r?.message || 'Paused.', !r?.ok);
    await loadStatus();
  } catch {}
}

async function deleteModel(fileName) {
  if (!(await askConfirm(`Permanently delete local AI model '${fileName}' from disk?\n\nYou will need to re-download this multi-GB file to use it again.`, 'Delete Local AI Model'))) return;
  try {
    const r = await api('/api/assistant/models/delete', { fileName });
    notify(r?.message || 'Deleted.', !r?.ok);
    await loadStatus();
  } catch (err) {
    notify(`Delete failed: ${err?.message || err}`, true);
  }
}

const partialModels = computed(() => (status.value?.recommendedModels || []).filter(m => m.partial && !m.isDownloading));

async function deleteAllPartialModels() {
  const targets = partialModels.value;
  if (!targets.length) return;
  if (!(await askConfirm(`Delete ${targets.length} incomplete/partial local model file(s) from disk to reclaim space?`, 'Delete Partial Model Files'))) return;
  let removed = 0;
  for (const m of targets) {
    try {
      const r = await api('/api/assistant/models/delete', { fileName: m.fileName });
      if (r?.ok) removed++;
    } catch {}
  }
  notify(`Deleted ${removed} of ${targets.length} partial model file(s).`, removed === 0);
  await loadStatus();
}

async function inspectHf() {
  const q = hfInput.value.trim();
  if (!q || hfBusy.value) return;
  hfBusy.value = true; hfError.value = ''; hfResults.value = [];
  try {
    const r = await api('/api/assistant/models/hf-inspect', { input: q });
    if (r?.ok) {
      hfResults.value = r.files || [];
      notify(r.message || `Found ${hfResults.value.length} file(s).`);
    } else {
      hfError.value = r?.message || 'Lookup failed.';
      notify(hfError.value, true);
    }
  } catch (err) {
    hfError.value = String(err?.message || err);
    notify(`Hugging Face lookup failed: ${hfError.value}`, true);
  } finally {
    hfBusy.value = false;
  }
}

async function addCustomHf(file, startDownload = false) {
  try {
    const r = await api('/api/assistant/models/custom/add', {
      name: file.name,
      downloadUrl: file.downloadUrl,
      repoUrl: file.repoUrl,
      sizeBytes: file.sizeBytes || 0,
      startDownload
    });
    notify(r?.message || 'Added custom model.', !r?.ok);
    if (r?.ok) {
      hfResults.value = [];
      hfInput.value = '';
      if (r.status?.ok) status.value = r.status;
      else await loadStatus();
    }
  } catch (err) {
    notify(`Add failed: ${err?.message || err}`, true);
  }
}

async function removeCustomModel(modelId) {
  try {
    const r = await api('/api/assistant/models/custom/remove', { modelId });
    notify(r?.message || 'Removed.', !r?.ok);
    if (r?.status?.ok) status.value = r.status;
    else await loadStatus();
  } catch (err) {
    notify(`Remove failed: ${err?.message || err}`, true);
  }
}

async function stopAiServer() {
  try {
    const r = await api('/api/assistant/stop', {});
    notify(r?.message || 'Unloaded AI model.', !r?.ok);
    await loadStatus();
  } catch (err) {
    notify(`Stop error: ${err?.message || err}`, true);
  }
}

async function clearChat() {
  if (!(await askConfirm('Clear all AI Copilot chat history?', 'Clear AI Chat History'))) return;
  try {
    const r = await api('/api/assistant/history/clear', {});
    if (r?.ok) { messages.value = []; notify('Chat history cleared.'); }
  } catch {}
}

async function sendPrompt(textOverride = null, fromVoice = false) {
  const txt = String(textOverride ?? draft.value).trim();
  if (!txt || sending.value) return;
  draft.value = '';
  sending.value = true;
  streamPhase.value = 'Matching UI features & library context…';

  const nowTs = new Date().toTimeString().slice(0, 5);
  messages.value.push({ id: `tmp-u-${Date.now()}`, role: 'user', content: txt, timestamp: nowTs });
  const liveMsg = {
    id: `tmp-a-${Date.now()}`,
    role: 'assistant',
    content: '',
    timestamp: nowTs,
    model: status.value?.selectedModel || '',
    tokPerSec: 0,
    totalMs: 0,
    sources: [],
    openTarget: null,
    isStreaming: true
  };
  messages.value.push(liveMsg);
  const liveIdx = messages.value.length - 1;
  await scrollToBottom();

  try {
    const resp = await fetch('/api/assistant/chat-stream', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-UCC-Token': TOKEN },
      body: JSON.stringify({
        message: txt,
        useWebResearch: cfg.value.useWebResearch,
        useRigContext: cfg.value.useRigContext
      })
    });

    if (!resp.ok || !resp.body) {
      throw new Error(`HTTP ${resp.status}`);
    }

    const reader = resp.body.getReader();
    const decoder = new TextDecoder();
    let buf = '';
    let finalPayload = null;

    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buf += decoder.decode(value, { stream: true });
      const parts = buf.split('\n\n');
      buf = parts.pop() || '';

      for (const block of parts) {
        const line = block.split('\n').find(l => l.startsWith('data:'));
        if (!line) continue;
        try {
          const evt = JSON.parse(line.slice(5).trim());
          if (evt.type === 'phase' && evt.data?.phase) {
            streamPhase.value = evt.data.phase;
          } else if (evt.type === 'open_target' && evt.data) {
            messages.value[liveIdx].openTarget = evt.data;
            await scrollToBottom();
          } else if (evt.type === 'reset_partial') {
            messages.value[liveIdx].content = '';
          } else if (evt.type === 'partial' && evt.data) {
            messages.value[liveIdx].content = evt.data.content || '';
            if (evt.data.tokPerSec > 0) messages.value[liveIdx].tokPerSec = evt.data.tokPerSec;
            await scrollToBottom();
          } else if (evt.type === 'done') {
            finalPayload = evt.data;
          }
        } catch {}
      }
    }

    if (finalPayload?.ok && finalPayload.message) {
      const replyContent = finalPayload.message?.content || messages.value[liveIdx]?.content || '';
      const replyId = finalPayload.message?.id || '';
      await loadHistory();
      await loadStatus();
      if (fromVoice && autoSpeakReplies.value && replyContent) {
        speakMessageAloud(replyContent, replyId);
      }
      if (finalPayload.navigateTab && finalPayload.navigateTab !== 'tab-assistant') {
        notify(`Switched view -> ${finalPayload.navigateTab}`);
        switchTab(finalPayload.navigateTab);
      }
      if (finalPayload.message?.action?.executed) {
        loadDashboard(true);
        window.dispatchEvent(new CustomEvent('ucc-overlay-changed'));
      }
    } else if (finalPayload) {
      const errMsg = finalPayload.message || 'Assistant failed to respond.';
      notify(errMsg, true);
      messages.value[liveIdx].content = errMsg;
      messages.value[liveIdx].isStreaming = false;
    } else if (messages.value[liveIdx]) {
      // Stream ended early without a 'done' event: finalize message cleanly so UI never stays stuck streaming!
      if (!messages.value[liveIdx].content) messages.value[liveIdx].content = 'Stream ended before completion. Try sending again.';
      messages.value[liveIdx].isStreaming = false;
    }
  } catch (err) {
    const errTxt = `Assistant error: ${err?.message || err}`;
    notify(errTxt, true);
    if (messages.value[liveIdx]) {
      messages.value[liveIdx].content = errTxt;
      messages.value[liveIdx].isStreaming = false;
    }
  } finally {
    if (messages.value[liveIdx]) messages.value[liveIdx].isStreaming = false;
    sending.value = false;
    streamPhase.value = '';
    await scrollToBottom();
  }
}

async function handleAction(msg, cancel = false) {
  busyActionId.value = msg.id;
  try {
    const r = await api('/api/assistant/execute-action', { messageId: msg.id, cancel });
    notify(r?.message || 'Done.', !r?.ok);
    await loadHistory();
    if (!cancel && r?.ok) {
      loadDashboard(true);
      window.dispatchEvent(new CustomEvent('ucc-overlay-changed'));
      if (r.navigateTab && r.navigateTab !== 'tab-assistant') switchTab(r.navigateTab);
    }
  } catch (err) {
    notify(`Action failed: ${err?.message || err}`, true);
  } finally {
    busyActionId.value = '';
  }
}

async function copyMsg(text) {
  try { await navigator.clipboard.writeText(text || ''); notify('Copied message.'); } catch {}
}

function formatArgValue(v) {
  if (v === null || v === undefined) return '';
  if (typeof v === 'object') return JSON.stringify(v);
  return String(v);
}

function formatArgEntries(argsObj) {
  if (!argsObj || typeof argsObj !== 'object') return [];
  return Object.entries(argsObj)
    .filter(([, v]) => v !== null && v !== undefined && String(v).trim() !== '')
    .map(([k, v]) => ({ key: k, value: formatArgValue(v) }));
}

const testingBackend = ref(false);
const backendTestResult = ref(null);
const toolSearchQuery = ref('');
const runningDirectTool = ref('');
const directToolResult = ref(null);
const selectedToolForArgs = ref(null);
const toolQuickArgValue = ref('');
const toolQuickSecondaryArgs = ref({});

const TOOL_PRIMARY_ARG = {
  launch_media: { key: 'title', label: 'Game / Movie / Song Title', extra: { domain: 'game' } },
  install_game: { key: 'title', label: 'Owned Game Title' },
  search_library: { key: 'query', label: 'Search Query' },
  web_search: { key: 'query', label: 'Web Search Query' },
  read_webpage: { key: 'url', label: 'https:// URL' },
  update_media_state: { key: 'title', label: 'Media Title', extra: { domain: 'film', status: 'finished' } },
  activate_scene: { key: 'scene', label: 'Scene Name or ID (e.g. Desk)' },
  close_background_app: { key: 'processName', label: 'Process Name (e.g. chrome)' },
  launch_tool: { key: 'id', label: 'Tool ID (e.g. hwinfo)' },
  diagnose_game: { key: 'gameName', label: 'Game or Exe Name' },
  set_rtss_cap: { key: 'exeName', label: 'Game .exe (e.g. game.exe)' },
  read_config_or_log_file: { key: 'path', label: 'Config or Log File Path' },
  control_hardware_device: {
    key: 'deviceQuery',
    label: 'Device Name or Query',
    fields: [{ key: 'action', label: 'Action (e.g. pnp_restart, audio_test_chime, controller_rumble)', defaultValue: 'pnp_restart' }]
  },
  edit_game_or_app_config: {
    key: 'path',
    label: 'INI / Config File Path',
    extra: { mode: 'set_ini_key' },
    fields: [
      { key: 'key', label: 'Config Key', required: true },
      { key: 'value', label: 'New Value', required: true }
    ]
  },
  manage_os_service_or_process: { key: 'name', label: 'Service or Process Name' },
  run_os_powershell: { key: 'command', label: 'Guarded PowerShell Command' },
  discover_online_games: { key: 'query', label: 'Genre or Game Query' },
  inspect_device_deep: { key: 'query', label: 'Device Name' },
  control_downloads: {
    key: 'action',
    label: 'Action (pauseAll | resumeAll | launchQbit | queueDirect)',
    defaultValue: 'pauseAll',
    fields: [{ key: 'url', label: 'Optional https:// URL (for queueDirect)' }]
  },
  tune_mouse_and_keyboard: {
    key: 'preset',
    label: 'Preset (esports | windows_default | restore_backup)',
    defaultValue: 'esports'
  },
  control_app_and_display_fine: {
    key: 'action',
    label: 'Action (set_app_volume | set_app_mute | set_dual_mode | set_power_plan)',
    fields: [
      { key: 'target', label: 'Target App / Display / Plan' },
      { key: 'value', label: 'Value (e.g. 50, true, 480Hz, HighPerformance)' }
    ]
  },
  start_watch_party: {
    key: 'title',
    label: 'Movie or TV Series Title',
    extra: { domain: 'film' }
  },
  revert_last_fix: { key: 'exeName', label: 'Game Executable (e.g. game.exe)' },
  control_monitor_ddc: {
    key: 'value',
    label: 'Target Value (e.g. 75, dp1, hdmi1)',
    extra: { monitorIndex: 0 },
    fields: [{ key: 'feature', label: 'Feature (brightness | contrast | input | power)', defaultValue: 'brightness' }]
  },
  manage_dedicated_server: {
    key: 'game',
    label: 'Server Game (e.g. Factorio, Barotrauma, BeamMP)',
    fields: [{ key: 'action', label: 'Action (start | stop)', defaultValue: 'start' }]
  },
  manage_peacock_server: {
    key: 'action',
    label: 'Action (start | stop | update | launch_hitman)',
    defaultValue: 'start'
  },
  open_tab: {
    key: 'tabId',
    label: 'Tab ID (e.g. tab-games, tab-cinema, tab-perf, tab-doctor)',
    defaultValue: 'tab-games'
  }
};

const computedToolCategories = computed(() => {
  const rawCats = toolsData.value?.categories;
  if (Array.isArray(rawCats) && rawCats.length && typeof rawCats[0] === 'object') {
    return rawCats.map(c => {
      const catName = c.category || c.name || 'General';
      const total = Number(c.count ?? c.total ?? 0);
      const en = Number(c.enabledCount ?? total);
      return {
        category: catName,
        count: total,
        enabledCount: en,
        allEnabled: c.allEnabled !== undefined ? !!c.allEnabled : (total > 0 && en >= total)
      };
    });
  }
  const byCat = new Map();
  for (const t of (toolsData.value?.tools || [])) {
    const cat = t.category || 'General';
    const entry = byCat.get(cat) || { category: cat, count: 0, enabledCount: 0, allEnabled: true };
    entry.count++;
    if (t.enabled !== false) entry.enabledCount++;
    byCat.set(cat, entry);
  }
  return Array.from(byCat.values()).map(e => ({
    ...e,
    allEnabled: e.count > 0 && e.enabledCount >= e.count
  }));
});

const filteredMcpTools = computed(() => {
  let list = toolsData.value?.tools || [];
  if (selectedToolCategory.value) {
    list = list.filter(t => (t.category || 'General') === selectedToolCategory.value);
  }
  const q = toolSearchQuery.value.trim().toLowerCase();
  if (!q) return list;
  return list.filter(t => `${t.name} ${t.category || ''} ${t.description || ''}`.toLowerCase().includes(q));
});

async function runMcpToolNow(t, providedArgs = null) {
  if (!t || runningDirectTool.value) return;
  const reqSpec = TOOL_PRIMARY_ARG[t.name];
  if (reqSpec && !providedArgs) {
    selectedToolForArgs.value = t;
    toolQuickArgValue.value = reqSpec.defaultValue || '';
    const sec = {};
    for (const f of (reqSpec.fields || [])) {
      sec[f.key] = f.defaultValue || '';
    }
    toolQuickSecondaryArgs.value = sec;
    return;
  }
  if (t.name==='set_rtss_cap') {
    try {
      const scope=await api('/api/overlay/fixes/rtss-review',{exeName:providedArgs?.exeName});
      if(!scope?.ok) throw Error(scope?.message||'Cannot identify this installation.');
      const limits=[providedArgs?.cap240??90,providedArgs?.cap480??180,providedArgs?.cap120??90].map(Number);
      if(!limits.every(n=>Number.isInteger(n) && n>=0 && n<=1000))throw Error('Choose whole numbers from 0 to 1000 FPS.');
      if(!await askConfirm(scope.exe+'\n\nSave '+limits.join(' / ')+' FPS for 4K240 / FHD480 / TV120 in the UCC template? Running profiles will not change.','Review FPS limits')) return;
      providedArgs={...providedArgs,cap240:limits[0],cap480:limits[1],cap120:limits[2],
        id:scope.id,exe:scope.exe,rtssTableStamp:scope.rtssTableStamp,reviewed:true};
    } catch (e) {notify(e?.message||String(e),true);return;}
  } else if (t.mutating && cfg.value.confirmActions) {
    const okConfirm = await askConfirm(
      `Execute tool '${t.name}' directly now?\n\n${t.description || ''}`,
      `Run Tool: ${t.name}`
    );
    if (!okConfirm) return;
  }
  runningDirectTool.value = t.name;
  try {
    const r = await api('/api/assistant/tools/execute', { tool: t.name, args: providedArgs || {} });
    directToolResult.value = {
      tool: t.name,
      ok: !!r?.ok,
      message: r?.message || (r?.ok ? 'Executed.' : 'Tool failed.')
    };
    const firstLine = String(r?.message || 'Done.').split('\n')[0];
    notify(`${t.name}: ${firstLine}`, !r?.ok);
    if (r?.navigateTab) navigateToFeature(r.navigateTab);
    if (r?.ok && t.mutating) {
      loadDashboard(true);
      window.dispatchEvent(new CustomEvent('ucc-overlay-changed'));
    }
  } catch (err) {
    directToolResult.value = { tool: t.name, ok: false, message: String(err?.message || err) };
    notify(`Tool error (${t.name}): ${err?.message || err}`, true);
  } finally {
    runningDirectTool.value = '';
  }
}

async function submitToolWithArg() {
  const t = selectedToolForArgs.value;
  if (!t) return;
  const spec = TOOL_PRIMARY_ARG[t.name];
  const val = toolQuickArgValue.value.trim();
  if (spec && !val) {
    notify(`Enter ${spec.label} first.`, true);
    return;
  }
  const args = spec ? { ...(spec.extra || {}), [spec.key]: val } : {};
  for (const f of (spec?.fields || [])) {
    const fv = String(toolQuickSecondaryArgs.value[f.key] ?? '').trim();
    if (f.required && !fv) {
      notify(`Enter ${f.label} first.`, true);
      return;
    }
    if (fv !== '') args[f.key] = fv;
  }
  selectedToolForArgs.value = null;
  await runMcpToolNow(t, args);
}

function askAiWithTool(t) {
  draft.value = `Run ${t.name}: `;
  nextTick(() => inputEl.value?.focus());
}

const streamingBackendLabel = computed(() => {
  if (isNonLocalActive.value) return activeNonLocalModelLabel.value || 'Cloud / Non-Local AI';
  const dev = cfg.value?.gpuDevice || 'auto';
  if (dev && dev !== 'auto') return dev;
  const flav = (cfg.value?.localBackendFlavor || 'auto').toUpperCase();
  if (flav !== 'AUTO') return flav;
  const gpu = String(status.value?.gpuName || '').toLowerCase();
  if (gpu.includes('nvidia') || gpu.includes('rtx') || gpu.includes('gtx')) return 'CUDA / GPU';
  if (gpu.includes('amd') || gpu.includes('radeon') || gpu.includes('intel')) return 'Vulkan GPU';
  return 'Local Engine';
});

async function runTestBackend() {
  testingBackend.value = true;
  try {
    const r = await api('/api/assistant/test-backend');
    backendTestResult.value = r;
    notify(r?.ok ? `AI Backend ready (${r.durationMs} ms)` : 'AI Backend check found setup step(s) — see details.', !r?.ok);
  } catch (e) {
    notify(`Backend test failed: ${e?.message || e}`, true);
  } finally {
    testingBackend.value = false;
  }
}

function openExternal(url) { if (url) window.open(url, '_blank', 'noopener'); }

function fitBadgeClass(fit) {
  if (fit === 'Best Fit') return 'badge-emerald';
  if (fit === 'Fits Easily') return 'badge-cyan';
  return 'badge-amber';
}

function onLiveEventRefresh(e) {
  const targets = e?.detail?.refreshTargets;
  if (Array.isArray(targets) && targets.includes('ai')) {
    loadStatus();
    loadHistory();
    loadVoiceStatus();
  }
}

function onDirectRefreshAi() {
  loadStatus();
  loadHistory();
  loadVoiceStatus();
}

onMounted(async () => {
  consumePrefill();
  window.addEventListener('ucc-live-event', onLiveEventRefresh);
  window.addEventListener('ucc-refresh-ai', onDirectRefreshAi);
  await Promise.all([loadStatus(), loadHistory(), loadTools(), loadVoiceStatus(), loadHybridMiniStatus()]);
  statusTimer = setInterval(() => {
    loadStatus();
    if (isSpeakingVoice.value || installingWhisper.value) loadVoiceStatus();
  }, 2000);
});

onUnmounted(() => {
  if (statusTimer) clearInterval(statusTimer);
  stopMicPoll();
  stopSpeakPoll();
  window.removeEventListener('ucc-live-event', onLiveEventRefresh);
  window.removeEventListener('ucc-refresh-ai', onDirectRefreshAi);
});
</script>

<template>
  <div class="ai-hub view-pane" :class="{ 'has-open-studio': showTools || showModels || showEngineStudio || showHybridStudio || showPcPilot }">
    <div class="section-header" style="margin-bottom:10px;">
      <div>
        <h1 class="section-title" style="display:flex;align-items:center;gap:8px;">
          <BreezeIcon name="sparkles" :size="20" style="color:var(--violet);" />
          AI Copilot — Recommend, Research &amp; Act Safely
        </h1>
        <p class="section-desc">
          Multi-backend AI concierge (AMD Lemonade v2026.52.0 + Local <code>llama.cpp</code> CUDA 12 / Vulkan / CPU AVX2 + Opt-In Hybrid Cloud Router &amp; Screenshot Vision Debugger with automatic local failover) with real library/taste knowledge, {{ toolsData?.count || status?.toolCount || 64 }} MCP-compatible tools, HF GGUF PSU/VRAM fit scoring, and strict confirmation before any change.
        </p>
      </div>
    </div>

    <!-- Control & Model Strip -->
    <div class="card accent-purple" style="margin-bottom:11px;padding:10px 13px;">
      <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:9px;margin-bottom:8px;">
        <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
          <span
            v-if="isNonLocalActive"
            class="badge badge-cyan"
            :title="`Active Cloud / Non-Local Model: ${activeNonLocalModelLabel}`"
          >
            CLOUD / NON-LOCAL • 0 MB VRAM
          </span>
          <span v-else class="badge" :class="status?.running ? 'badge-purple' : 'badge-emerald'">
            {{ status?.running ? `Loaded: ${status.loadedModel}${status.cpuMoeFallback ? ' (MoE Hybrid)' : ''}` : '0 MB VRAM Idle' }}
          </span>
          <span v-if="isNonLocalActive && status?.running" class="badge badge-purple" title="A local GGUF model is also warm in VRAM — click Free VRAM (Stop) to unload it">
            Local Warm: {{ status.loadedModel }}
          </span>
          <span class="badge" :class="cfg.confirmActions ? 'badge-emerald' : 'badge-amber'">
            {{ cfg.confirmActions ? 'Safe Gate: Ask First' : 'Auto-Run Unlocked!' }} • Tools: {{ activeEnabledToolCount }} / {{ totalToolCount }} Active
          </span>
          <span class="badge" :class="cfg.allowFullOsPowerShell ? 'badge-amber' : 'badge-teal'" :title="cfg.allowFullOsPowerShell ? 'Full-OS Power-User Mode ON: AI can propose guarded PowerShell diagnostics/repairs (still always requires Accept & Run).' : 'Safe Guided Mode: Full OS/Device read-only debug + structured UCC/Device/Service/Config repairs; PowerShell shell tool locked OFF.'">
            {{ cfg.allowFullOsPowerShell ? 'OS Power Mode: ON' : 'Safe Guided Mode' }}
          </span>
          <span v-if="status?.gpuName" class="badge badge-cyan">{{ status.gpuName }} ({{ status.gpuVramGb }} GB)</span>
          <span v-if="!status?.gpuIdle && !isNonLocalActive" class="badge" :class="cfg.allowWhileGaming ? 'badge-amber' : 'badge-rose'" :title="cfg.allowWhileGaming ? 'Override ON: local AI shares GPU VRAM with your active game (best with Qwen3-8B / lightweight games).' : 'Auto-paused to keep 100% GPU VRAM free for your active game. Turn on Allow AI During Games to override, or select any Cloud / Non-Local 0-VRAM model.'">
            {{ cfg.allowWhileGaming ? 'Game Active — Override ON' : 'Game Active — AI Paused' }}
          </span>

          <select
            class="select"
            style="padding:4px 8px;font-size:11.6px;max-width:340px;"
            :value="cfg.selectedModel || ''"
            title="Choose any Local GGUF model or 0-VRAM Non-Local / Cloud / Edge / Lemonade / External model"
            @change="selectUnifiedModel($event.target.value)"
          >
            <optgroup label="Local GGUF Models (llama.cpp)">
              <option value="">Auto Best Local / Hybrid ({{ autoLocalModelHint }})</option>
              <option v-for="m in (status?.installedModels || [])" :key="m.fileName" :value="m.fileName">
                {{ m.fileName }} ({{ m.sizeGb }} GB)
              </option>
            </optgroup>
            <optgroup label="Non-Local &amp; Cloud Models (0 MB Local VRAM)">
              <option v-for="nm in allNonLocalModelOptions" :key="nm.selector" :value="nm.selector">
                {{ nm.label }}
              </option>
            </optgroup>
          </select>

          <select class="select" style="padding:4px 8px;font-size:11.4px;" :value="cfg.idleUnloadSec" @change="updateCfg({ idleUnloadSec: Number($event.target.value) })" title="How long the local AI model stays warm in VRAM on Desktop (always unloads immediately when a 3D game starts!)">
            <option :value="0">Unload: Immediately</option>
            <option :value="120">Unload: After 2 min</option>
            <option :value="300">Unload: After 5 min</option>
            <option :value="600">Unload: After 10 min (Default)</option>
            <option :value="1800">Unload: After 30 min</option>
            <option :value="3600">Unload: After 1 hour</option>
            <option :value="-1">Unload: Manual Only</option>
          </select>
        </div>

        <div class="btn-row">
          <button v-if="status && !status.llamaInstalled && !isNonLocalActive" class="btn btn-sm btn-emerald" :disabled="installingBackend" @click="installLlamaBackend('auto')">
            {{ installingBackend ? 'Installing Engine…' : '1-Click Install AI Engine' }}
          </button>
          <button v-if="voiceStatus && !voiceStatus.whisperInstalled" class="btn btn-sm btn-emerald" :disabled="installingWhisper" @click="installOfflineWhisper('base')" title="Downloads official offline multilingual Whisper (TR / DE / EN + 96 languages, ~142 MB) — works 100% offline on any PC!">
            <BreezeIcon name="mic" :size="12" /> {{ installingWhisper ? `Voice Engine ${whisperInstallPct || voiceStatus.whisperInstallPct || 0}%…` : '1-Click Offline Voice (TR/DE/EN)' }}
          </button>
          <button v-if="isSpeakingVoice" class="btn btn-sm btn-rose" @click="stopSpeakingAloud" title="Immediately stop AI voice playback">
            <BreezeIcon name="volume-x" :size="12" /> Stop Voice
          </button>
          <button v-else class="btn btn-sm btn-teal" @click="testSpeakQuick" title="Test Neural / Offline TTS voice output in the selected language">
            <BreezeIcon name="volume-2" :size="12" /> Test Voice
          </button>
          <button class="btn btn-sm btn-purple" @click="showModels = !showModels; if (showModels) loadHybridMiniStatus()">
            {{ showModels ? 'Hide Models' : '1-Click Models' }}
          </button>
          <button class="btn btn-sm btn-indigo" @click="showEngineStudio = !showEngineStudio" title="Edit Core System Prompt, Persona Presets, Context Length, Temperature, Top-P/Top-K/Min-P, Penalties, Thinking/Reasoning &amp; Local llama.cpp Engine Params">
            <BreezeIcon name="sliders" :size="12" /> {{ showEngineStudio ? 'Hide Prompt & Params' : 'Core Prompt & LLM Params' }}
          </button>
          <button class="btn btn-sm btn-cyan" @click="showHybridStudio = !showHybridStudio" title="AMD Lemonade Server (v2026.52.0), Hybrid Local+Cloud Failover Router, Screenshot Vision Debugger &amp; Hugging Face GGUF Store">
            {{ showHybridStudio ? 'Hide Hybrid & Vision' : 'Lemonade, Hybrid & Vision' }}
          </button>
          <button class="btn btn-sm btn-violet" @click="showPcPilot = !showPcPilot" title="Portable Hybrid Full-PC Control (Windows UIA, Set-of-Mark Vision, Safety Presets, Quick HUD &amp; Voice Jarvis)">
            <BreezeIcon name="cpu" :size="12" /> {{ showPcPilot ? 'Hide PC Pilot & Jarvis' : 'PC Pilot & Jarvis' }}
          </button>
          <button class="btn btn-sm btn-teal" :disabled="testingBackend" @click="runTestBackend" title="Fast (<1s) deterministic health check for llama-server, GPU/VRAM fit, PSU Guard &amp; API connectivity">
            <BreezeIcon name="activity" :size="12" /> {{ testingBackend ? 'Testing…' : 'Test Backend' }}
          </button>
          <button class="btn btn-sm btn-cyan" @click="showTools = !showTools; if (showTools && !toolsData) loadTools()">
            Tools &amp; MCP ({{ activeEnabledToolCount }}/{{ totalToolCount }})
          </button>
          <button v-if="status?.running" class="btn btn-sm btn-rose" @click="stopAiServer">
            Free VRAM (Stop)
          </button>
          <button v-if="messages.length" class="btn btn-sm btn-amber" @click="clearChat">Clear Chat</button>
        </div>
      </div>

      <div style="display:flex;align-items:center;gap:16px;flex-wrap:wrap;font-size:11.5px;color:var(--text-main);">
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
          <input type="checkbox" :checked="cfg.useWebResearch" @change="updateCfg({ useWebResearch: $event.target.checked })" />
          Web &amp; PCGW Research
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
          <input type="checkbox" :checked="cfg.useRigContext" @change="updateCfg({ useRigContext: $event.target.checked })" />
          Full Library &amp; Rig Context
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;" title="Includes enabled UCC tool schemas (<action> JSON) so Copilot can search libraries &amp; propose 1-click actions. Uncheck for ultra-fast (<300-token) pure Direct Chat!">
          <input type="checkbox" :checked="cfg.includeToolsInPrompt !== false" @change="updateCfg({ includeToolsInPrompt: $event.target.checked })" />
          Tools: {{ activeEnabledToolCount }} / {{ totalToolCount }} Active
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
          <input type="checkbox" :checked="cfg.confirmActions" @change="updateCfg({ confirmActions: $event.target.checked })" />
          Ask Before Acting (Safe)
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;" title="Runs local AI alongside an active game instead of auto-pausing. Safe with Qwen3-8B (~4.7 GB) and lightweight games on 16 GB GPUs; may lower FPS in heavy 3D games.">
          <input type="checkbox" :checked="cfg.allowWhileGaming" @change="updateCfg({ allowWhileGaming: $event.target.checked })" />
          Allow AI During Games (Override)
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;" title="Opt-in Full-OS Power-User Mode: unlocks guarded Windows PowerShell repair commands (ALWAYS shows exact command preview &amp; requires Accept &amp; Run; hard-blocks destructive disk/system/credential commands).">
          <input type="checkbox" :checked="cfg.allowFullOsPowerShell" @change="updateCfg({ allowFullOsPowerShell: $event.target.checked })" />
          Full-OS Power-User Mode (Guarded Shell)
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;" title="Automatically sends recognized speech into AI Copilot (uncheck if you prefer editing the transcribed text before hitting Send).">
          <input type="checkbox" :checked="autoSendVoice" @change="saveVoicePrefs({ autoSendVoiceInAiChat: $event.target.checked })" />
          Auto-Send Voice
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;" title="Reads AI Copilot replies aloud in Turkish, German, or English when you speak a question (with automatic offline Windows voice fallback).">
          <input type="checkbox" :checked="autoSpeakReplies" @change="saveVoicePrefs({ autoSpeakAiChatReplies: $event.target.checked })" />
          Auto-Speak Voice Replies
        </label>
      </div>

      <!-- Fast Deterministic AI Backend Self-Test Result Strip -->
      <div v-if="backendTestResult" style="margin-top:8px;padding:8px 10px;border-radius:7px;background:var(--surface-row);border:1px solid var(--border-subtle);font-size:11.5px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:5px;flex-wrap:wrap;">
          <div>
            <span class="badge" :class="backendTestResult.ok ? 'badge-emerald' : 'badge-amber'" style="margin-right:6px;">
              {{ backendTestResult.ok ? 'AI BACKEND READY' : 'ACTION NEEDED' }}
            </span>
            <strong>{{ backendTestResult.gpu }}</strong> • {{ backendTestResult.durationMs }} ms
          </div>
          <button class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="backendTestResult = null"><BreezeIcon name="x" :size="11" /></button>
        </div>
        <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(250px,1fr));gap:5px;">
          <div v-for="c in (backendTestResult.checks || [])" :key="c.id" style="padding:4px 7px;border-radius:5px;background:var(--bg-panel);">
            <span class="badge" :class="c.status === 'pass' ? 'badge-emerald' : (c.status === 'fail' ? 'badge-rose' : 'badge-amber')" style="margin-right:5px;">{{ c.status.toUpperCase() }}</span>
            <strong>{{ c.title }}:</strong> <span style="color:var(--text-muted);">{{ c.detail }}</span>
          </div>
        </div>
      </div>
    </div>

    <!-- Hybrid Local + Cloud Router, AMD Lemonade & Vision Studio (Opens Downward Below Strip!) -->
    <div v-if="showHybridStudio" style="flex-shrink:0;">
      <AiHybridVisionAndHfPanel @models-updated="loadStatus(); loadHybridMiniStatus()" @select-model="loadStatus" />
    </div>

    <!-- Portable Hybrid Full-PC Control (PC Pilot & Jarvis) -->
    <div v-if="showPcPilot" style="flex-shrink:0;">
      <PcPilotPanel />
    </div>

    <!-- Core Prompt, Persona Presets, Context/Sampling/Reasoning & Local llama.cpp Engine Studio -->
    <div v-if="showEngineStudio" class="card accent-indigo" style="margin-bottom:11px;padding:11px 13px;">
      <div class="card-title" style="margin-bottom:9px;flex-wrap:wrap;gap:8px;">
        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          <BreezeIcon name="sliders" :size="15" style="color:var(--indigo);" />
          <span>Core Prompt, Persona Presets, Context &amp; LLM Parameters Studio</span>
          <span class="badge" :class="isNonLocalActive ? 'badge-cyan' : 'badge-indigo'">
            {{ isNonLocalActive ? `Active: ${activeNonLocalModelLabel}` : `Local llama.cpp (${status?.llamaInstalled ? 'Installed' : 'Not Installed'})` }}
          </span>
        </div>
        <div class="btn-row" style="gap:4px;">
          <button type="button" class="btn btn-sm" :class="engineStudioSection === 'all' ? 'btn-indigo' : ''" @click="engineStudioSection = 'all'">All 3 Sections</button>
          <button type="button" class="btn btn-sm" :class="engineStudioSection === 'prompt' ? 'btn-purple' : ''" @click="engineStudioSection = 'prompt'">A. Core Prompt &amp; Presets</button>
          <button type="button" class="btn btn-sm" :class="engineStudioSection === 'sampling' ? 'btn-cyan' : ''" @click="engineStudioSection = 'sampling'">B. Context, Temp &amp; Reasoning</button>
          <button type="button" class="btn btn-sm" :class="engineStudioSection === 'engine' ? 'btn-teal' : ''" @click="engineStudioSection = 'engine'">C. Local Engine &amp; KV Cache</button>
        </div>
      </div>

      <!-- SECTION A: Core System Prompt, Persona Presets & Live Compiled Prompt Inspector -->
      <div v-if="engineStudioSection === 'all' || engineStudioSection === 'prompt'" class="ai-studio-subcard" style="margin-bottom:10px;">
        <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <strong style="font-size:12px;color:var(--text-main);">A. Core System Prompt, Persona Presets &amp; Live Compiled Prompt Inspector</strong>
            <select
              class="select"
              style="padding:3px 8px;font-size:11.3px;"
              :value="cfg.systemPromptMode || 'append'"
              @change="updateCfg({ systemPromptMode: $event.target.value })"
            >
              <option value="append">1. Append Custom Instructions to Built-In Prompt</option>
              <option value="override">2. Override Built-In Core Prompt (Keep Enabled Tools)</option>
              <option value="raw_exact">3. 100% Raw Pure System Prompt (Zero Hidden Rig/Library Pre-Grounding)</option>
            </select>
          </div>
          <div style="display:flex;align-items:center;gap:14px;flex-wrap:wrap;font-size:11.3px;color:var(--text-main);">
            <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;" title="Injects verified deterministic turn facts (exact library counts, matched media, live hardware facts) before the LLM answers so smaller local models never hallucinate">
              <input type="checkbox" :checked="cfg.autoDeterministicGrounding !== false" @change="updateCfg({ autoDeterministicGrounding: $event.target.checked })" />
              Auto Pre-Ground Turn Facts
            </label>
            <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;" title="Includes your library &amp; PC hardware digest in context">
              <input type="checkbox" :checked="!!cfg.useRigContext" @change="updateCfg({ useRigContext: $event.target.checked })" />
              Full Library &amp; Rig Digest
            </label>
          </div>
        </div>

        <!-- 1-Click Built-In & Custom Saved Prompt Presets Bar -->
        <div class="ai-preset-strip">
          <div style="display:flex;align-items:center;gap:5px;flex-wrap:wrap;flex:1;">
            <span style="font-size:10.8px;font-weight:700;color:var(--text-muted);margin-right:2px;">Presets:</span>
            <button
              v-for="bp in builtInPromptPresetsList"
              :key="`bi-${bp.id || bp.name}`"
              type="button"
              class="chip"
              style="font-size:10.8px;padding:2px 8px;"
              :title="bp.description || bp.customSystemPrompt || bp.prompt || 'Built-in persona preset'"
              @click="applyPromptPreset(bp)"
            >
              {{ bp.name || bp.label || bp.id }}
            </button>
            <span
              v-for="sp in savedPromptPresetsList"
              :key="`sv-${sp.id || sp.name}`"
              class="ai-saved-preset-pill"
            >
              <button
                type="button"
                class="ai-saved-preset-btn"
                :title="`Load saved preset: ${sp.name}`"
                @click="applyPromptPreset(sp)"
              >
                <BreezeIcon name="bookmark" :size="10" /> {{ sp.name }}
              </button>
              <button
                type="button"
                class="ai-saved-preset-del"
                :disabled="promptPresetBusy"
                :title="`Delete preset ${sp.name}`"
                @click="deleteCustomPromptPreset(sp)"
              >
                <BreezeIcon name="x" :size="10" />
              </button>
            </span>
          </div>
          <div style="display:flex;align-items:center;gap:5px;flex-wrap:wrap;">
            <input
              v-model="newPresetName"
              class="input"
              style="width:185px;padding:3px 8px;font-size:11.2px;"
              placeholder="New Preset Name…"
              @keydown.enter.prevent="saveCustomPromptPreset"
            />
            <button type="button" class="btn btn-sm btn-purple" :disabled="promptPresetBusy || !newPresetName.trim()" @click="saveCustomPromptPreset">
              <BreezeIcon name="bookmark" :size="11" /> {{ promptPresetBusy ? 'Saving…' : 'Save as Preset' }}
            </button>
          </div>
        </div>

        <textarea
          v-model="promptDraft"
          class="input"
          rows="6"
          style="width:100%;font-size:11.8px;line-height:1.45;margin-top:7px;"
          :placeholder="cfg.systemPromptMode === 'raw_exact'
            ? '100% Raw Pure System Prompt — zero hidden library/rig pre-grounding will be added (click Save System Prompt to apply)…'
            : (cfg.systemPromptMode === 'override'
              ? 'Full replacement Core System Prompt (enabled tools remain available — click Save System Prompt to apply)…'
              : 'Custom instructions appended to the built-in Core System Prompt (or switch Mode above to Override / Raw Pure)…')"
          @input="promptDraftDirty = true"
        ></textarea>

        <!-- Collapsible Custom Tool-Calling Header Override -->
        <div style="margin-top:6px;">
          <button
            type="button"
            class="btn btn-sm"
            style="font-size:10.9px;padding:2px 8px;"
            @click="showCustomToolHeader = !showCustomToolHeader"
          >
            <BreezeIcon :name="showCustomToolHeader ? 'chevron-up' : 'chevron-down'" :size="11" />
            Custom Tool-Calling Header Override
            <span v-if="toolInstructionsDraft.trim()" class="badge badge-amber" style="margin-left:4px;font-size:9.5px;">Active</span>
          </button>
          <div v-if="showCustomToolHeader" style="margin-top:5px;">
            <textarea
              v-model="toolInstructionsDraft"
              class="input"
              rows="3"
              style="width:100%;font-size:11.3px;font-family:Consolas,monospace;"
              placeholder="Optional custom tool-calling instructions header (leave blank to use the built-in <action> JSON schema header)…"
              @input="toolInstructionsDirty = true"
            ></textarea>
          </div>
        </div>

        <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;margin-top:8px;">
          <div style="font-size:10.9px;color:var(--text-muted);">
            Editor: <strong>{{ promptDraft.length.toLocaleString() }}</strong> chars (~{{ Math.ceil(promptDraft.length / 4).toLocaleString() }} est. tokens)
            <span v-if="promptDraftDirty || toolInstructionsDirty" class="badge badge-amber" style="margin-left:6px;">Unsaved Edits</span>
          </div>
          <div class="btn-row">
            <button type="button" class="btn btn-sm btn-cyan" @click="showBuiltinPromptPreview = !showBuiltinPromptPreview">
              {{ showBuiltinPromptPreview ? 'Hide Built-In Base' : 'View Built-In Base' }}
            </button>
            <button type="button" class="btn btn-sm btn-purple" @click="loadBuiltinPromptIntoEditor" title="Copy the built-in core prompt into the editor above in Override mode so you can customize every line">
              <BreezeIcon name="copy" :size="11" /> Copy Built-In Core Prompt to Edit
            </button>
            <button type="button" class="btn btn-sm btn-indigo" :disabled="promptPreviewBusy" @click="fetchCompiledPromptPreview" title="Compile and inspect the exact final system prompt (including active tools &amp; token count) sent to the LLM">
              <BreezeIcon name="eye" :size="11" /> {{ promptPreviewBusy ? 'Compiling…' : 'Preview Exact Compiled Prompt (~Tokens)' }}
            </button>
            <button type="button" class="btn btn-sm btn-emerald" @click="savePromptDraft">
              <BreezeIcon name="save" :size="11" /> Save System Prompt
            </button>
            <button
              v-if="cfg.customSystemPrompt || cfg.customToolInstructions || cfg.systemPromptMode !== 'append' || promptDraft"
              type="button"
              class="btn btn-sm btn-amber"
              @click="resetPromptToDefault"
            >
              <BreezeIcon name="undo" :size="11" /> Reset Default
            </button>
          </div>
        </div>

        <pre
          v-if="showBuiltinPromptPreview"
          style="margin:7px 0 0;padding:8px 10px;border-radius:7px;background:var(--bg-panel);border:1px solid var(--border-subtle);font-size:11px;line-height:1.45;color:var(--text-muted);white-space:pre-wrap;max-height:170px;overflow-y:auto;"
        >{{ status?.defaultBaseSystemPrompt || 'Loading built-in prompt…' }}</pre>

        <div v-if="compiledPromptPreview" style="margin-top:8px;padding:8px 10px;border-radius:7px;background:var(--bg-panel);border:1px solid var(--indigo);">
          <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;margin-bottom:6px;font-size:11.2px;">
            <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
              <span class="badge badge-indigo">EXACT COMPILED SYSTEM PROMPT</span>
              <span class="badge badge-cyan">~{{ compiledPromptPreview.estimatedTokens.toLocaleString() }} Tokens</span>
              <span class="badge badge-purple">{{ compiledPromptPreview.charCount.toLocaleString() }} Chars</span>
              <span class="badge badge-emerald">{{ compiledPromptPreview.enabledToolCount }} Tools Injected</span>
              <span class="badge badge-teal">Mode: {{ compiledPromptPreview.mode }}</span>
            </div>
            <div class="btn-row">
              <button type="button" class="btn btn-sm btn-purple" @click="copyMsg(compiledPromptPreview.text)">
                <BreezeIcon name="copy" :size="11" /> Copy
              </button>
              <button type="button" class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="compiledPromptPreview = null">
                <BreezeIcon name="x" :size="11" />
              </button>
            </div>
          </div>
          <pre style="margin:0;white-space:pre-wrap;word-break:break-word;font-family:Consolas,monospace;font-size:10.9px;line-height:1.42;color:var(--text-main);max-height:360px;overflow-y:auto;">{{ compiledPromptPreview.text }}</pre>
        </div>
      </div>

      <!-- SECTION B: Context Length, Sampling, Penalties & Thinking / Reasoning Parameters -->
      <div v-if="engineStudioSection === 'all' || engineStudioSection === 'sampling'" class="ai-studio-subcard" style="margin-bottom:10px;">
        <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
          <strong style="font-size:12px;color:var(--text-main);">B. Context Length, Sampling, Penalties &amp; Thinking / Reasoning Parameters</strong>
          <div style="display:flex;align-items:center;gap:5px;flex-wrap:wrap;">
            <button type="button" class="chip" style="font-size:10.7px;padding:2px 8px;" @click="applySamplingPreset('precise')">Precise &amp; Factual (Temp 0.2)</button>
            <button type="button" class="chip" style="font-size:10.7px;padding:2px 8px;" @click="applySamplingPreset('balanced')">Balanced Default (Temp 0.3)</button>
            <button type="button" class="chip" style="font-size:10.7px;padding:2px 8px;" @click="applySamplingPreset('coding')">Coding &amp; JSON (Temp 0.1)</button>
            <button type="button" class="chip" style="font-size:10.7px;padding:2px 8px;" @click="applySamplingPreset('creative')">Creative Writing (Temp 0.85)</button>
            <button type="button" class="btn btn-sm btn-amber" style="font-size:10.7px;padding:2px 8px;" @click="applySamplingPreset('reset_all')">
              <BreezeIcon name="undo" :size="10" /> Reset All Params to Default
            </button>
          </div>
        </div>

        <div class="ai-param-grid-4" style="margin-bottom:8px;">
          <!-- Context Length: Quick Preset Dropdown + Direct Exact Numeric Input -->
          <div class="ai-param-field">
            <span>Context Length (<code>n_ctx</code> • 0 = Auto)</span>
            <div style="display:flex;gap:5px;">
              <select
                class="select"
                style="flex:1;min-width:0;"
                :value="CONTEXT_PRESET_VALUES.includes(Number(cfg.contextSize || 0)) ? Number(cfg.contextSize || 0) : -1"
                @change="Number($event.target.value) >= 0 && updateCfg({ contextSize: Number($event.target.value) })"
              >
                <option :value="0">Auto (VRAM Balanced)</option>
                <option :value="2048">2,048</option>
                <option :value="4096">4,096</option>
                <option :value="8192">8,192</option>
                <option :value="12288">12,288</option>
                <option :value="16384">16,384</option>
                <option :value="24576">24,576</option>
                <option :value="32768">32,768</option>
                <option :value="65536">65,536 (64K)</option>
                <option :value="131072">131,072 (128K)</option>
                <option :value="262144">262,144 (256K)</option>
                <option v-if="!CONTEXT_PRESET_VALUES.includes(Number(cfg.contextSize || 0))" :value="-1">
                  Custom ({{ Number(cfg.contextSize).toLocaleString() }})
                </option>
              </select>
              <input
                class="input"
                type="number"
                min="0"
                max="1048576"
                step="256"
                style="width:94px;"
                :value="cfg.contextSize ?? 0"
                title="Type 0 for Auto or any exact context length (512..1048576)"
                @change="updateCfg({ contextSize: Math.max(0, Math.min(1048576, Math.round(Number($event.target.value) || 0))) })"
              />
            </div>
          </div>

          <!-- Max Output Tokens: Preset Dropdown + Numeric Input -->
          <div class="ai-param-field">
            <span>Max Output Tokens (<code>max_tokens</code>)</span>
            <div style="display:flex;gap:5px;">
              <select
                class="select"
                style="width:105px;"
                :value="MAX_OUTPUT_PRESETS.includes(Number(cfg.maxOutputTokens ?? 2048)) ? Number(cfg.maxOutputTokens ?? 2048) : -1"
                @change="Number($event.target.value) > 0 && updateCfg({ maxOutputTokens: Number($event.target.value) })"
              >
                <option v-for="mp in MAX_OUTPUT_PRESETS" :key="mp" :value="mp">{{ mp.toLocaleString() }}{{ mp === 2048 ? ' (Def)' : '' }}</option>
                <option v-if="!MAX_OUTPUT_PRESETS.includes(Number(cfg.maxOutputTokens ?? 2048))" :value="-1">Custom</option>
              </select>
              <input
                class="input"
                type="number"
                min="64"
                max="65536"
                step="128"
                style="flex:1;min-width:74px;"
                :value="cfg.maxOutputTokens ?? 2048"
                @change="updateCfg({ maxOutputTokens: Math.max(64, Math.min(65536, Math.round(Number($event.target.value) || 2048))) })"
              />
            </div>
          </div>

          <!-- Chat Memory Turns + Max Chars/Turn -->
          <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;">
            <label class="ai-param-field">
              <span>Memory Turns (0=Stateless)</span>
              <input
                class="input"
                type="number"
                min="0"
                max="50"
                step="1"
                :value="cfg.maxHistoryMessages ?? 10"
                title="0 = Stateless single-turn, 1..50 = prior chat messages included (default 10)"
                @change="updateCfg({ maxHistoryMessages: Math.max(0, Math.min(50, Math.round(Number($event.target.value) ?? 10))) })"
              />
            </label>
            <label class="ai-param-field">
              <span>Max Chars / Turn</span>
              <input
                class="input"
                type="number"
                min="400"
                max="32000"
                step="200"
                :value="cfg.maxTurnChars ?? 2400"
                title="Maximum characters kept per historical message turn (400..32000, default 2400)"
                @change="updateCfg({ maxTurnChars: Math.max(400, Math.min(32000, Math.round(Number($event.target.value) || 2400))) })"
              />
            </label>
          </div>

          <!-- Temperature Slider + Numeric Input -->
          <div class="ai-param-field">
            <span>Temperature ({{ Number(cfg.temperature ?? 0.3).toFixed(2) }} • 0 = Greedy)</span>
            <div style="display:flex;align-items:center;gap:6px;">
              <input
                type="range"
                min="0"
                max="2"
                step="0.05"
                style="flex:1;accent-color:var(--indigo);"
                :value="cfg.temperature ?? 0.3"
                @change="updateCfg({ temperature: Number($event.target.value) })"
              />
              <input
                class="input"
                type="number"
                min="0"
                max="2"
                step="0.05"
                style="width:70px;"
                :value="cfg.temperature ?? 0.3"
                @change="updateCfg({ temperature: Math.max(0, Math.min(2, Number($event.target.value) || 0)) })"
              />
            </div>
          </div>
        </div>

        <div class="ai-param-grid-6" style="margin-bottom:8px;">
          <label class="ai-param-field">
            <span>Top-P (0.05–1.00)</span>
            <input
              class="input"
              type="number"
              min="0.05"
              max="1"
              step="0.01"
              :value="cfg.topP ?? 0.95"
              @change="updateCfg({ topP: Math.max(0.05, Math.min(1, Number($event.target.value) || 0.95)) })"
            />
          </label>
          <label class="ai-param-field">
            <span>Top-K (0–200)</span>
            <input
              class="input"
              type="number"
              min="0"
              max="200"
              step="1"
              :value="cfg.topK ?? 40"
              @change="updateCfg({ topK: Math.max(0, Math.min(200, Math.round(Number($event.target.value) ?? 40))) })"
            />
          </label>
          <label class="ai-param-field">
            <span>Min-P (0.00–1.00)</span>
            <input
              class="input"
              type="number"
              min="0"
              max="1"
              step="0.01"
              :value="cfg.minP ?? 0.05"
              @change="updateCfg({ minP: Math.max(0, Math.min(1, Number($event.target.value) ?? 0.05)) })"
            />
          </label>
          <label class="ai-param-field">
            <span>Repeat Penalty (1–2)</span>
            <input
              class="input"
              type="number"
              min="1"
              max="2"
              step="0.01"
              :value="cfg.repeatPenalty ?? 1.08"
              @change="updateCfg({ repeatPenalty: Math.max(1, Math.min(2, Number($event.target.value) || 1.08)) })"
            />
          </label>
          <label class="ai-param-field">
            <span>Presence Penalty (-2..2)</span>
            <input
              class="input"
              type="number"
              min="-2"
              max="2"
              step="0.05"
              :value="cfg.presencePenalty ?? 0"
              @change="updateCfg({ presencePenalty: Math.max(-2, Math.min(2, Number($event.target.value) || 0)) })"
            />
          </label>
          <label class="ai-param-field">
            <span>Frequency Penalty (-2..2)</span>
            <input
              class="input"
              type="number"
              min="-2"
              max="2"
              step="0.05"
              :value="cfg.frequencyPenalty ?? 0"
              @change="updateCfg({ frequencyPenalty: Math.max(-2, Math.min(2, Number($event.target.value) || 0)) })"
            />
          </label>
        </div>

        <div class="ai-param-grid-4">
          <div class="ai-param-field">
            <span>Seed (-1 = Random)</span>
            <div style="display:flex;gap:5px;">
              <input
                class="input"
                type="number"
                min="-1"
                step="1"
                style="flex:1;"
                :value="cfg.seed ?? -1"
                @change="updateCfg({ seed: Math.round(Number($event.target.value) ?? -1) })"
              />
              <button v-if="(cfg.seed ?? -1) !== -1" type="button" class="btn btn-sm btn-cyan" title="Reset to Random Seed (-1)" @click="updateCfg({ seed: -1 })">-1</button>
            </div>
          </div>

          <label class="ai-param-field">
            <span>Stop Sequences (Comma-Separated)</span>
            <input
              v-model="stopSequencesDraft"
              class="input"
              placeholder="e.g. <|im_end|>, </turn>"
              @input="stopSequencesDirty = true"
              @change="saveStopSequences"
            />
          </label>

          <label class="ai-param-field">
            <span>Reasoning / Chain-of-Thought</span>
            <select
              class="select"
              :value="cfg.reasoningMode || 'auto'"
              @change="updateCfg({ reasoningMode: $event.target.value })"
            >
              <option value="off">Off (Fast Direct Reply)</option>
              <option value="auto">Auto (Model Default)</option>
              <option value="on">On (Deep Thinking / enable_thinking)</option>
            </select>
          </label>

          <div class="ai-param-field" style="justify-content:flex-end;">
            <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;font-size:11.4px;color:var(--text-main);padding:6px 2px;">
              <input
                type="checkbox"
                :checked="!!cfg.showThinkingProcess"
                @change="updateCfg({ showThinkingProcess: $event.target.checked })"
              />
              <span>Show Model Thinking Process</span>
            </label>
          </div>
        </div>
      </div>

      <!-- SECTION C: Local llama.cpp Low-Level Engine & KV Cache Controls -->
      <div v-if="engineStudioSection === 'all' || engineStudioSection === 'engine'" class="ai-studio-subcard">
        <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
          <strong style="font-size:12px;color:var(--text-main);">C. Local <code>llama.cpp</code> Low-Level Engine, KV Cache &amp; Models Folder Controls</strong>
          <div class="btn-row" style="gap:4px;">
            <span style="font-size:10.9px;color:var(--text-muted);margin-right:3px;">1-Click Engine Binary:</span>
            <button class="btn btn-sm btn-emerald" :disabled="installingBackend" @click="installLlamaBackend('auto')">Auto</button>
            <button class="btn btn-sm btn-emerald" :disabled="installingBackend" @click="installLlamaBackend('cuda')">CUDA 12</button>
            <button class="btn btn-sm btn-cyan" :disabled="installingBackend" @click="installLlamaBackend('vulkan')">Vulkan</button>
            <button class="btn btn-sm btn-purple" :disabled="installingBackend" @click="installLlamaBackend('cpu')">CPU AVX2</button>
          </div>
        </div>

        <div class="ai-param-grid-4" style="margin-bottom:8px;">
          <label class="ai-param-field">
            <span>GPU Device (Hybrid Laptop Safe)</span>
            <select class="select" :value="cfg.gpuDevice || 'auto'" @change="updateCfg({ gpuDevice: $event.target.value })">
              <option value="auto">Auto Smart Discrete GPU (Skips &lt;2 GB iGPU)</option>
              <option value="Vulkan0">Vulkan0 (Adapter 0)</option>
              <option value="Vulkan1">Vulkan1 (Adapter 1 — Hybrid Laptop dGPU)</option>
              <option value="CUDA0">CUDA0 (NVIDIA Primary GPU)</option>
              <option value="cpu">CPU + System RAM Only (0 VRAM)</option>
            </select>
          </label>
          <label class="ai-param-field">
            <span>GPU Layers (<code>-ngl</code> • -1 = All)</span>
            <input
              class="input"
              type="number"
              min="-1"
              max="200"
              :value="cfg.gpuLayers ?? -1"
              title="-1 = offload all layers to GPU, 0 = CPU only, 1..200 = hybrid VRAM + RAM"
              @change="updateCfg({ gpuLayers: Number($event.target.value) })"
            />
          </label>
          <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;">
            <label class="ai-param-field">
              <span>KV Cache K Type</span>
              <select
                class="select"
                :value="readCfgField(['kvCacheTypeK', 'cacheTypeK', 'kvCacheKType'], 'q8_0')"
                @change="updateAliasCfg(['kvCacheTypeK', 'cacheTypeK', 'kvCacheKType'], $event.target.value)"
              >
                <option v-for="kt in KV_CACHE_TYPES" :key="`k-${kt}`" :value="kt">{{ kt }}</option>
              </select>
            </label>
            <label class="ai-param-field">
              <span>KV Cache V Type</span>
              <select
                class="select"
                :value="readCfgField(['kvCacheTypeV', 'cacheTypeV', 'kvCacheVType'], 'q8_0')"
                @change="updateAliasCfg(['kvCacheTypeV', 'cacheTypeV', 'kvCacheVType'], $event.target.value)"
              >
                <option v-for="vt in KV_CACHE_TYPES" :key="`v-${vt}`" :value="vt">{{ vt }}</option>
              </select>
            </label>
          </div>
          <label class="ai-param-field">
            <span>Flash Attention (<code>-fa</code>)</span>
            <select
              class="select"
              :value="readCfgField(['flashAttention', 'flashAttn'], 'on')"
              @change="updateAliasCfg(['flashAttention', 'flashAttn'], $event.target.value)"
            >
              <option value="on">on (Fastest + Lowest VRAM)</option>
              <option value="auto">auto</option>
              <option value="off">off</option>
            </select>
          </label>
        </div>

        <div class="ai-param-grid-6" style="margin-bottom:8px;">
          <label class="ai-param-field">
            <span>Batch Size (<code>-b</code> • 0=Auto)</span>
            <input
              class="input"
              type="number"
              min="0"
              max="8192"
              step="64"
              :value="readCfgField(['batchSize', 'llamaBatchSize'], 0)"
              @change="updateAliasCfg(['batchSize', 'llamaBatchSize'], Math.max(0, Math.round(Number($event.target.value) || 0)))"
            />
          </label>
          <label class="ai-param-field">
            <span>Micro-Batch (<code>-ub</code> • 0=Auto)</span>
            <input
              class="input"
              type="number"
              min="0"
              max="4096"
              step="32"
              :value="readCfgField(['microBatchSize', 'ubatchSize', 'uBatchSize'], 0)"
              @change="updateAliasCfg(['microBatchSize', 'ubatchSize', 'uBatchSize'], Math.max(0, Math.round(Number($event.target.value) || 0)))"
            />
          </label>
          <label class="ai-param-field">
            <span>CPU Threads (<code>-t</code> • 0=Auto)</span>
            <input
              class="input"
              type="number"
              min="0"
              max="128"
              step="1"
              :value="readCfgField(['cpuThreads', 'threads'], 0)"
              @change="updateAliasCfg(['cpuThreads', 'threads'], Math.max(0, Math.round(Number($event.target.value) || 0)))"
            />
          </label>
          <label class="ai-param-field">
            <span>Parallel Slots (<code>-np</code>)</span>
            <input
              class="input"
              type="number"
              min="1"
              max="16"
              step="1"
              :value="readCfgField(['parallelSlots', 'nParallel'], 1)"
              @change="updateAliasCfg(['parallelSlots', 'nParallel'], Math.max(1, Math.min(16, Math.round(Number($event.target.value) || 1))))"
            />
          </label>
          <label class="ai-param-field">
            <span>Backend Mode</span>
            <select class="select" :value="cfg.backendMode || 'local_llama'" @change="updateCfg({ backendMode: $event.target.value })">
              <option value="local_llama">Local llama.cpp + Unified Picker</option>
              <option value="external_openai">Legacy External OpenAI URL Only</option>
            </select>
          </label>
          <div class="ai-param-field" style="justify-content:flex-end;">
            <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;font-size:11.3px;color:var(--text-main);padding:6px 2px;" title="Uses an installed small draft GGUF (-md <draft> --draft-max 8) for faster speculative decoding when compatible">
              <input type="checkbox" :checked="!!cfg.enableSpeculativeDraft" @change="updateCfg({ enableSpeculativeDraft: $event.target.checked })" />
              <span>Speculative Draft Model</span>
            </label>
          </div>
        </div>

        <div v-if="cfg.backendMode === 'external_openai'" class="grid-3" style="margin-bottom:8px;">
          <label class="ai-param-field">
            <span>External OpenAI-Compatible Base URL</span>
            <input class="input" :value="cfg.externalApiBaseUrl" placeholder="http://127.0.0.1:11434/v1" @change="updateCfg({ externalApiBaseUrl: $event.target.value })" />
          </label>
          <label class="ai-param-field">
            <span>External Model Name</span>
            <input class="input" :value="cfg.externalModelName" placeholder="e.g. qwen3:8b or gemma3:12b" @change="updateCfg({ externalModelName: $event.target.value })" />
          </label>
          <label class="ai-param-field">
            <span>External API Key (Optional)</span>
            <input class="input" type="password" :value="cfg.externalApiKey" placeholder="Optional Bearer Token" @change="updateCfg({ externalApiKey: $event.target.value })" />
          </label>
        </div>

        <div class="grid-2" style="gap:8px;">
          <div class="ai-param-field">
            <span>GGUF Models Storage Directory (Any SSD / Drive)</span>
            <div style="display:flex;gap:6px;">
              <input class="input" style="flex:1;" :value="cfg.customModelsDir || status?.modelsDir || ''" placeholder="Default LocalAI\models folder" @change="updateCfg({ customModelsDir: $event.target.value })" />
              <button class="btn btn-sm btn-cyan" @click="pickModelsFolder"><BreezeIcon name="folder" :size="11" /> Browse…</button>
            </div>
          </div>
          <label class="ai-param-field">
            <span>Extra <code>llama-server</code> CLI Flags (<code>extraLlamaArgs</code>)</span>
            <input
              class="input"
              :value="cfg.extraLlamaArgs || ''"
              placeholder="Optional extra flags (e.g. --no-mmap --prio 2 --rope-scale 1.0)"
              @change="updateCfg({ extraLlamaArgs: $event.target.value })"
            />
          </label>
        </div>
      </div>
    </div>

    <!-- 1-Click Local + Non-Local & Cloud Models Studio -->
    <div v-if="showModels" class="card accent-purple" style="margin-bottom:11px;padding:11px 13px;">
      <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;margin-bottom:9px;padding-bottom:8px;border-bottom:1px solid var(--border-subtle);">
        <div class="btn-row" style="gap:6px;">
          <button
            type="button"
            class="btn btn-sm"
            :class="modelsStudioTab === 'local' ? 'btn-purple' : ''"
            @click="modelsStudioTab = 'local'"
          >
            <BreezeIcon name="cpu" :size="12" /> Local GGUF Models (7-Tier Auto-Fit)
          </button>
          <button
            type="button"
            class="btn btn-sm"
            :class="modelsStudioTab === 'nonlocal' ? 'btn-cyan' : ''"
            @click="modelsStudioTab = 'nonlocal'; loadHybridMiniStatus()"
          >
            <BreezeIcon name="globe" :size="12" /> Non-Local &amp; Cloud Models (Zero-Key Edge, OpenRouter, Gemini, Groq, OpenAI, Claude, DeepSeek, Ollama)
          </button>
        </div>
        <div v-if="modelsStudioTab === 'local'" style="display:flex;align-items:center;gap:10px;flex-wrap:wrap;">
          <label style="font-size:11.2px;font-weight:500;color:var(--text-muted);display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
            <input type="checkbox" :checked="!!cfg.includeUncensoredModels" @change="updateCfg({ includeUncensoredModels: $event.target.checked })" />
            Include Uncensored Community Models
          </label>
          <button v-if="partialModels.length" class="btn btn-sm btn-rose" @click="deleteAllPartialModels" title="Delete all incomplete/partial model downloads to reclaim disk space">Delete Partial ({{ partialModels.length }})</button>
          <span class="badge badge-purple" style="cursor:pointer;" title="Click to change models storage folder" @click="showEngineStudio = true; engineStudioSection = 'engine'">Saves to: {{ status?.modelsDir || 'LocalAI\\models' }}</span>
        </div>
        <div v-else style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
          <span class="badge badge-cyan">0 MB Local GPU VRAM • Safe While Gaming</span>
          <button v-if="isNonLocalActive" type="button" class="btn btn-sm btn-amber" @click="selectUnifiedModel('')">
            Switch Back to Auto Best Local
          </button>
        </div>
      </div>

      <!-- TAB A: Local GGUF Models (7-Tier Auto-Fit) -->
      <template v-if="modelsStudioTab === 'local'">
        <div style="font-size:11.6px;font-weight:700;color:var(--text-main);margin-bottom:7px;">
          7-Tier Local GGUF Catalog — Auto-Matched for {{ status?.gpuName || 'Your GPU' }} ({{ status?.gpuVramGb || '?' }} GB VRAM)
        </div>

        <div v-if="status?.download?.state === 'downloading'" class="perf-hint-strip" style="margin-bottom:8px;display:flex;align-items:center;justify-content:space-between;gap:10px;background:var(--surface-subtle);border:1px solid var(--cyan);border-radius:var(--radius);padding:7px 10px;">
          <div style="font-size:11.5px;color:var(--text-main);">
            <strong>Downloading {{ status.download.fileName }}:</strong> {{ status.download.message }}
          </div>
          <button class="btn btn-sm btn-amber" @click="pauseModelDl">Pause</button>
        </div>

        <!-- Add Custom Hugging Face Model -->
        <div class="ai-hf-box">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <strong style="font-size:11.6px;color:var(--text-main);">Add Custom Hugging Face Model</strong>
            <span class="badge badge-cyan" style="font-size:9.8px;">huggingface.co only</span>
            <span style="font-size:10.8px;color:var(--text-muted);">Paste <code>owner/repo</code> or any <code>.gguf</code> link</span>
          </div>
          <div style="display:flex;gap:7px;margin-top:6px;">
            <input
              v-model="hfInput"
              class="input"
              style="flex:1;padding:5px 9px;font-size:11.6px;"
              placeholder="e.g. unsloth/Qwen3-4B-GGUF or https://huggingface.co/.../model.gguf"
              @keydown.enter.prevent="inspectHf"
            />
            <button class="btn btn-sm btn-cyan" :disabled="hfBusy || !hfInput.trim()" @click="inspectHf">
              {{ hfBusy ? 'Checking…' : 'Find .gguf Files' }}
            </button>
          </div>
          <div v-if="hfError" style="font-size:11px;color:var(--rose);margin-top:5px;">{{ hfError }}</div>
          <div v-if="hfResults.length" class="ai-hf-list">
            <div v-for="f in hfResults" :key="f.downloadUrl" class="ai-hf-row">
              <div style="min-width:0;flex:1;">
                <code style="font-size:11px;color:var(--text-main);word-break:break-all;">{{ f.fileName }}</code>
                <span v-if="f.isMultiShardPrimary" class="badge badge-cyan" style="margin-left:5px;font-size:9.5px;">Multi-Shard (Auto-Downloads All Parts)</span>
                <span v-else-if="f.isSplit" class="badge badge-rose" style="margin-left:5px;font-size:9.5px;">Secondary Shard</span>
                <span v-if="f.isMmproj" class="badge badge-amber" style="margin-left:5px;font-size:9.5px;">Vision Adapter</span>
              </div>
              <span v-if="f.vramGb > 0" style="font-size:10.8px;color:var(--text-muted);white-space:nowrap;">{{ f.vramGb }} GiB</span>
              <span class="badge" :class="fitBadgeClass(f.fit)" style="white-space:nowrap;flex-shrink:0;">{{ f.fit }}</span>
              <div class="btn-row" style="flex-shrink:0;">
                <button class="btn btn-sm btn-emerald" :disabled="f.isSplit || f.isMmproj" @click="addCustomHf(f, true)">Add &amp; Download</button>
                <button class="btn btn-sm btn-purple" :disabled="f.isSplit || f.isMmproj" @click="addCustomHf(f, false)">Add Only</button>
              </div>
            </div>
          </div>
        </div>

        <div class="ai-model-grid">
          <div v-for="rm in (status?.recommendedModels || [])" :key="rm.id" class="ai-model-card">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
              <strong style="font-size:12px;color:var(--text-main);word-break:break-word;">{{ rm.name }}</strong>
              <div style="display:flex;align-items:center;gap:4px;flex-shrink:0;">
                <span v-if="rm.isCustom" class="badge badge-cyan">Custom</span>
                <span class="badge" :class="rm.installed ? 'badge-emerald' : fitBadgeClass(rm.fit)">
                  {{ rm.installed ? 'Installed' : rm.fit }}
                </span>
              </div>
            </div>
            <div style="font-size:10.8px;color:var(--text-violet);font-weight:700;">{{ rm.tier }} • ~{{ rm.vramGb }} GiB • {{ rm.speed }}</div>
            <div style="font-size:11px;color:var(--text-muted);line-height:1.35;">{{ rm.why }}</div>
            <div v-if="rm.partial || rm.isDownloading" style="height:5px;border-radius:4px;background:var(--surface-row);overflow:hidden;margin-top:2px;">
              <div style="height:100%;background:var(--cyan);" :style="{ width: `${rm.isDownloading ? status.download.pct : rm.partialPct}%` }"></div>
            </div>
            <div class="btn-row" style="margin-top:auto;padding-top:5px;">
              <button v-if="rm.installed" class="btn btn-sm btn-emerald" @click="selectUnifiedModel(rm.fileName)">Use Model</button>
              <button v-else-if="rm.isDownloading" class="btn btn-sm btn-amber" @click="pauseModelDl">Pause</button>
              <button v-else-if="rm.partial" class="btn btn-sm btn-emerald" @click="downloadModel(rm)">Resume ({{ rm.partialPct }}%)</button>
              <button v-else class="btn btn-sm btn-emerald" @click="downloadModel(rm)">Download ({{ rm.vramGb }} GB)</button>
              <button v-if="rm.installed || rm.partial" class="btn btn-sm btn-rose" @click="deleteModel(rm.fileName)">Delete</button>
              <button v-if="rm.isCustom" class="btn btn-sm btn-rose" @click="removeCustomModel(rm.id)">Remove</button>
              <button class="btn btn-sm btn-cyan" @click="openExternal(rm.url)">HuggingFace</button>
            </div>
          </div>
        </div>
      </template>

      <!-- TAB B: Non-Local & Cloud Models Studio -->
      <template v-else>
        <!-- Instant 1-Click Ready Non-Local Models -->
        <div style="margin-bottom:9px;">
          <div style="font-size:11.3px;font-weight:700;color:var(--text-main);margin-bottom:5px;">
            Instant 1-Click Non-Local &amp; Zero-Key Edge Models (Active: <code>{{ isNonLocalActive ? cfg.selectedModel : 'Local Mode' }}</code>)
          </div>
          <div style="display:flex;flex-wrap:wrap;gap:6px;">
            <button
              v-for="nm in allNonLocalModelOptions.slice(0, 16)"
              :key="`quick-${nm.selector}`"
              type="button"
              class="btn btn-sm"
              :class="cfg.selectedModel === nm.selector ? 'btn-emerald' : 'btn-cyan'"
              @click="selectUnifiedModel(nm.selector)"
            >
              <BreezeIcon v-if="cfg.selectedModel === nm.selector" name="check" :size="11" />
              {{ nm.label }}
            </button>
          </div>
        </div>

        <!-- Any Provider Configurator + Live /models Explorer + Custom Model ID -->
        <div class="ai-hf-box" style="margin-bottom:0;">
          <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:6px;margin-bottom:7px;">
            <div>
              <strong style="font-size:11.8px;color:var(--text-main);">Connect Any Cloud / External Provider &amp; Browse Live <code>/models</code></strong>
              <div style="font-size:10.9px;color:var(--text-muted);">{{ currentNlProviderMeta.hint }}</div>
            </div>
            <span v-if="currentNlProviderMeta.zeroKey" class="badge badge-emerald">Zero API Key Required</span>
            <span v-else-if="currentNlProviderMeta.hasKey" class="badge badge-teal">API Key Saved Locally</span>
          </div>

          <div class="ai-param-grid-4" style="margin-bottom:8px;">
            <label class="ai-param-field">
              <span>1. Provider</span>
              <select
                class="select"
                :value="nlProviderId"
                @change="syncNlInputsFromProvider($event.target.value, true)"
              >
                <option v-for="p in availableNlProviders" :key="p.id" :value="p.id">
                  {{ p.name }}{{ p.hasKey && !p.zeroKey ? ' (Key Saved)' : '' }}
                </option>
              </select>
            </label>

            <label class="ai-param-field">
              <span>2. Base URL (OpenAI-Compatible)</span>
              <input
                v-model="nlBaseUrl"
                class="input"
                placeholder="https://api.example.com/v1"
              />
            </label>

            <label class="ai-param-field">
              <span>3. API Key (Stored Locally Only)</span>
              <input
                v-model="nlApiKey"
                type="password"
                class="input"
                :placeholder="currentNlProviderMeta.zeroKey ? 'Zero API Key Required!' : (currentNlProviderMeta.hasKey ? '•••••••• (Saved — paste to replace)' : 'Paste API Key…')"
              />
            </label>

            <label class="ai-param-field">
              <span>4. Model ID (Type Any or Pick Below)</span>
              <input
                v-model="nlModelId"
                class="input"
                placeholder="e.g. gemini-2.5-pro, gpt-4.1, deepseek-reasoner, qwen3:14b"
                @keydown.enter.prevent="activateNonLocalSelection()"
              />
            </label>
          </div>

          <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px;">
            <div class="btn-row">
              <button
                type="button"
                class="btn btn-sm btn-teal"
                :disabled="savingNlProviderBusy"
                @click="saveNonLocalProviderInline(false)"
              >
                <BreezeIcon name="save" :size="11" /> {{ savingNlProviderBusy ? 'Saving…' : 'Save Key & Base URL' }}
              </button>
              <button
                type="button"
                class="btn btn-sm btn-cyan"
                :disabled="remoteModelsBusy"
                @click="fetchRemoteProviderModels"
              >
                <BreezeIcon name="refresh" :size="11" /> {{ remoteModelsBusy ? 'Fetching /models…' : 'Fetch Available Models (/models)' }}
              </button>
              <button
                type="button"
                class="btn btn-sm btn-emerald"
                :disabled="savingNlProviderBusy || !nlModelId.trim()"
                @click="activateNonLocalSelection()"
              >
                <BreezeIcon name="sparkles" :size="11" /> Use This Non-Local Model ({{ buildNonLocalSelector(nlProviderId, nlModelId) }})
              </button>
            </div>
            <input
              v-if="remoteFetchedModels.length"
              v-model="nlModelFilter"
              class="input"
              style="width:240px;padding:4px 8px;font-size:11.3px;"
              :placeholder="`Filter ${remoteFetchedModels.length} fetched models…`"
            />
          </div>

          <div v-if="remoteModelsError" style="font-size:11.1px;color:var(--rose);margin-top:6px;">{{ remoteModelsError }}</div>

          <div v-if="remoteFetchedModels.length" class="ai-hf-list" style="max-height:210px;margin-top:8px;">
            <div v-for="rm in filteredRemoteFetchedModels" :key="rm.selector" class="ai-hf-row" style="justify-content:space-between;">
              <div style="min-width:0;flex:1;">
                <code style="font-size:11.2px;color:var(--text-main);font-weight:700;">{{ rm.id }}</code>
                <span v-if="rm.contextLength > 0" class="badge badge-indigo" style="margin-left:6px;font-size:9.6px;">{{ Math.round(rm.contextLength / 1024) }}K ctx</span>
                <span v-if="rm.description" style="margin-left:7px;font-size:10.7px;color:var(--text-muted);">{{ rm.description }}</span>
              </div>
              <div class="btn-row" style="flex-shrink:0;">
                <button
                  type="button"
                  class="btn btn-sm"
                  :class="cfg.selectedModel === rm.selector ? 'btn-purple' : 'btn-emerald'"
                  @click="activateNonLocalSelection(rm.id, rm.selector)"
                >
                  <BreezeIcon v-if="cfg.selectedModel === rm.selector" name="check" :size="10" />
                  {{ cfg.selectedModel === rm.selector ? 'Active in Chat' : 'Use This Non-Local Model' }}
                </button>
              </div>
            </div>
          </div>
        </div>
      </template>
    </div>

    <!-- MCP-Compatible Tools, Granular Per-Tool / Per-Category Selection & Direct Execution Matrix -->
    <div v-if="showTools" class="card accent-purple" style="margin-bottom:11px;padding:11px 13px;flex-shrink:0;">
      <div class="card-title" style="margin-bottom:8px;flex-wrap:wrap;gap:8px;">
        <span>
          MCP-Compatible Safe Tool Registry (Tools: {{ activeEnabledToolCount }} / {{ totalToolCount }} Active • Showing {{ filteredMcpTools.length }} • {{ toolsData?.readOnlyCount || 0 }} Read-Only • {{ toolsData?.mutatingCount || 0 }} Confirm-Guarded)
        </span>
        <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
          <label style="display:inline-flex;align-items:center;gap:5px;font-size:11.2px;font-weight:600;color:var(--text-main);" title="Maximum multi-step read-only tool reasoning hops the LLM may run per turn (1..16)">
            <span>Max Agent Steps:</span>
            <input
              class="input"
              type="number"
              min="1"
              max="16"
              step="1"
              style="width:58px;padding:3px 6px;font-size:11.3px;"
              :value="currentMaxAgentSteps"
              :disabled="toolSelectionBusy"
              @change="updateMaxAgentSteps($event.target.value)"
            />
          </label>
          <input
            v-model="toolSearchQuery"
            class="input"
            placeholder="Filter tools (e.g. health, cleanup, overlay, bist, updates)…"
            style="width:235px;padding:4px 8px;font-size:11.3px;"
          />
          <button v-if="toolSearchQuery || selectedToolCategory" class="btn btn-sm btn-amber" @click="toolSearchQuery = ''; selectedToolCategory = ''">Clear Filter</button>
        </div>
      </div>

      <!-- 1-Click Toolset Presets Bar -->
      <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:8px;">
        <span style="font-size:10.9px;font-weight:700;color:var(--text-muted);">1-Click Toolset Presets:</span>
        <button type="button" class="btn btn-sm btn-emerald" :disabled="toolSelectionBusy" @click="applyToolSelection({ preset: 'all' }, 'Enabled all tools for LLM.')">Enable All Tools</button>
        <button type="button" class="btn btn-sm btn-teal" :disabled="toolSelectionBusy" @click="applyToolSelection({ preset: 'readonly' }, 'Applied Read-Only Safe Research toolset.')">Read-Only Safe Research</button>
        <button type="button" class="btn btn-sm btn-cyan" :disabled="toolSelectionBusy" @click="applyToolSelection({ preset: 'web' }, 'Applied Web Search Only toolset.')">Web Search Only</button>
        <button type="button" class="btn btn-sm btn-purple" :disabled="toolSelectionBusy" @click="applyToolSelection({ preset: 'media' }, 'Applied Media & Library Only toolset.')">Media &amp; Library Only</button>
        <button type="button" class="btn btn-sm btn-indigo" :disabled="toolSelectionBusy" @click="applyToolSelection({ preset: 'doctor' }, 'Applied PC Doctor & Hardware Only toolset.')">PC Doctor &amp; Hardware Only</button>
        <button type="button" class="btn btn-sm btn-amber" :disabled="toolSelectionBusy" @click="applyToolSelection({ preset: 'none' }, 'Disabled all LLM tools (0 Tools — Fast Pure Chat).')">Disable All (0 Tools — Fast Pure Chat)</button>
      </div>

      <!-- Category Filter & Category ON/OFF Toggle Chips -->
      <div v-if="computedToolCategories.length" style="display:flex;align-items:center;gap:5px;flex-wrap:wrap;margin-bottom:9px;">
        <button
          type="button"
          class="chip"
          style="font-size:10.6px;padding:2px 8px;"
          :style="!selectedToolCategory ? 'border-color:var(--cyan);color:var(--cyan);font-weight:700;' : ''"
          @click="selectedToolCategory = ''"
        >
          All Categories ({{ toolsData?.tools?.length || 0 }})
        </button>
        <div
          v-for="cat in computedToolCategories"
          :key="cat.category"
          class="ai-cat-chip"
          :class="{ 'is-active-filter': selectedToolCategory === cat.category }"
          :title="`Click name to filter ${cat.category} • Toggle checkbox to turn all ${cat.count} ${cat.category} tools ON/OFF for the LLM`"
        >
          <input
            type="checkbox"
            :checked="cat.allEnabled"
            :disabled="toolSelectionBusy"
            style="cursor:pointer;margin:0;"
            @change="toggleToolCategory(cat.category, $event.target.checked)"
          />
          <button
            type="button"
            class="ai-cat-chip-btn"
            @click="selectedToolCategory = selectedToolCategory === cat.category ? '' : cat.category"
          >
            {{ cat.category }} ({{ cat.enabledCount }}/{{ cat.count }})
          </button>
        </div>
      </div>

      <div v-if="selectedToolForArgs" style="margin-bottom:9px;padding:8px 10px;border-radius:7px;background:var(--surface-row);border:1px solid var(--cyan);display:flex;align-items:center;gap:8px;flex-wrap:wrap;font-size:11.5px;">
        <strong>Run <code>{{ selectedToolForArgs.name }}</code>:</strong>
        <input
          v-model="toolQuickArgValue"
          class="input"
          style="flex:1;min-width:180px;padding:4px 8px;font-size:11.5px;"
          :placeholder="TOOL_PRIMARY_ARG[selectedToolForArgs.name]?.label || 'Parameter'"
          @keydown.enter.prevent="submitToolWithArg"
        />
        <input
          v-for="f in (TOOL_PRIMARY_ARG[selectedToolForArgs.name]?.fields || [])"
          :key="f.key"
          v-model="toolQuickSecondaryArgs[f.key]"
          class="input"
          style="flex:1;min-width:150px;padding:4px 8px;font-size:11.5px;"
          :placeholder="f.label"
          @keydown.enter.prevent="submitToolWithArg"
        />
        <button class="btn btn-sm btn-emerald" @click="submitToolWithArg"><BreezeIcon name="play" :size="11" /> Execute Now</button>
        <button class="btn btn-sm btn-purple" @click="askAiWithTool(selectedToolForArgs); selectedToolForArgs = null">Ask in Chat</button>
        <button class="btn btn-sm btn-rose" @click="selectedToolForArgs = null"><BreezeIcon name="x" :size="11" /></button>
      </div>

      <div v-if="directToolResult" style="margin-bottom:9px;padding:8px 10px;border-radius:7px;background:var(--bg-panel);border:1px solid var(--border);font-size:11.4px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:4px;">
          <div>
            <span class="badge" :class="directToolResult.ok ? 'badge-emerald' : 'badge-rose'" style="margin-right:6px;">{{ directToolResult.ok ? 'EXECUTED' : 'ERROR' }}</span>
            <code>{{ directToolResult.tool }}</code>
          </div>
          <button class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="directToolResult = null"><BreezeIcon name="x" :size="11" /></button>
        </div>
        <pre style="margin:0;white-space:pre-wrap;word-break:break-word;font-family:Consolas,monospace;font-size:11px;color:var(--text-main);max-height:180px;overflow-y:auto;">{{ directToolResult.message }}</pre>
      </div>

      <div v-if="toolsData?.tools?.length" class="ai-tool-grid">
        <div
          v-for="t in filteredMcpTools"
          :key="t.name"
          class="ai-tool-chip"
          :class="{ 'is-disabled-for-llm': t.enabled === false || cfg.includeToolsInPrompt === false }"
        >
          <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
            <code style="font-size:10.8px;color:var(--text-main);font-weight:700;">{{ t.name }}</code>
            <span class="badge" :class="t.mutating ? 'badge-amber' : 'badge-emerald'" style="font-size:9.5px;">{{ t.mutating ? 'CONFIRM' : 'READ' }}</span>
          </div>
          <div style="font-size:10.5px;color:var(--text-muted);line-height:1.3;flex:1;">{{ t.description }}</div>
          <div style="display:flex;align-items:center;justify-content:space-between;gap:6px;margin-top:4px;flex-wrap:wrap;">
            <label style="display:inline-flex;align-items:center;gap:4px;font-size:10.2px;color:var(--text-muted);cursor:pointer;" title="Allow the LLM to call/propose this tool during chat">
              <input
                type="checkbox"
                :checked="t.enabled !== false"
                :disabled="toolSelectionBusy"
                @change="toggleSingleTool(t.name, $event.target.checked)"
              />
              <span>Enabled for LLM</span>
            </label>
            <div class="btn-row" style="gap:4px;">
              <button
                type="button"
                class="btn btn-sm"
                :class="t.mutating ? 'btn-amber' : 'btn-emerald'"
                style="padding:1px 7px;font-size:10.3px;"
                :disabled="runningDirectTool === t.name"
                @click="runMcpToolNow(t)"
              >
                <BreezeIcon name="play" :size="10" /> {{ runningDirectTool === t.name ? 'Running…' : 'Run' }}
              </button>
              <button
                type="button"
                class="btn btn-sm btn-purple"
                style="padding:1px 7px;font-size:10.3px;"
                @click="askAiWithTool(t)"
              >Ask AI</button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- Chat Area -->
    <div class="card accent-purple ai-chat-card">
      <div ref="chatScroll" class="ai-chat-scroll">
        <div v-if="!messages.length" class="ai-empty">
          <div style="font-size:14.5px;font-weight:700;color:var(--text-main);margin-bottom:4px;">
            Ask anything across Games, Movies, TV, Music, Downloads &amp; PC Tuning
          </div>
          <div style="font-size:11.8px;color:var(--text-muted);margin-bottom:12px;">
            Active brain: <strong>{{ isNonLocalActive ? activeNonLocalModelLabel : (status?.selectedModel || 'No complete model yet — click 1-Click Models') }}</strong> • Tools: {{ activeEnabledToolCount }} / {{ totalToolCount }} Active • Every system change waits for your click.
          </div>
          <div class="ai-chips">
            <button v-for="qp in quickPrompts" :key="qp" class="chip" @click="sendPrompt(qp)">{{ qp }}</button>
          </div>
        </div>

        <div v-for="msg in messages" :key="msg.id" class="ai-msg-row" :class="msg.role">
          <div class="ai-bubble" :class="msg.role">
            <div class="ai-meta">
              <strong>{{ msg.role === 'user' ? 'You' : 'AI Copilot' }}</strong>
              <span>{{ msg.timestamp }}</span>
              <span v-if="msg.model" class="badge badge-purple">{{ msg.model }}</span>
              <span v-if="msg.tokPerSec > 0" class="badge badge-emerald">{{ msg.tokPerSec }} tok/s</span>
              <span v-if="msg.totalMs > 0" style="opacity:0.75;">{{ (msg.totalMs / 1000).toFixed(1) }}s</span>
              <button
                v-if="msg.role === 'assistant' && msg.content && !msg.isStreaming"
                class="ai-speak-btn"
                :class="isSpeakingVoice && speakingMsgId === msg.id ? 'is-speaking' : ''"
                @click="speakMessageAloud(msg.content, msg.id)"
                :title="isSpeakingVoice && speakingMsgId === msg.id ? 'Stop reading aloud' : 'Read reply aloud (TR / DE / EN)'"
              >
                {{ isSpeakingVoice && speakingMsgId === msg.id ? 'Stop' : 'Speak' }}
              </button>
              <button class="ai-copy-btn btn-purple" :style="msg.role === 'assistant' && msg.content && !msg.isStreaming ? 'margin-left:0;' : ''" @click="copyMsg(msg.content)" title="Copy message">Copy</button>
            </div>
            <details v-if="(msg.thinking || msg.reasoningContent) && cfg.showThinkingProcess" class="ai-thinking-box">
              <summary>Model Thinking Process</summary>
              <pre>{{ msg.thinking || msg.reasoningContent }}</pre>
            </details>
            <div v-if="msg.content" class="ai-text" v-html="formatAiText(msg.content)"></div>
            <div v-else-if="msg.isStreaming" style="font-size:11.8px;color:var(--text-violet);padding:2px 0;">
              {{ streamPhase || `Streaming live on ${streamingBackendLabel}…` }}
            </div>

            <!-- 1-Click Instant UI Deep-Link Jump Pill (appears in <30ms on 'where is X / how do I...' questions!) -->
            <div v-if="msg.openTarget?.label" style="margin-top:8px;">
              <button class="btn btn-sm btn-teal" @click="navigateToFeature(msg.openTarget)">
                <BreezeIcon name="compass" :size="13" /> {{ msg.openTarget.label }}
              </button>
            </div>

            <div v-if="msg.sources?.length" class="ai-sources">
              <template v-for="(s, si) in msg.sources" :key="si">
                <button v-if="s.url" class="chip" style="font-size:10.5px;padding:2px 7px;" @click="openExternal(s.url)">
                  {{ s.kind === 'pcgw' ? 'PCGW: ' : 'Web: ' }}{{ s.title.slice(0, 44) }}
                </button>
                <span v-else class="badge badge-cyan" style="font-size:10px;">{{ s.title }}</span>
              </template>
            </div>

            <div v-if="msg.action && !msg.action.mutating" class="ai-tool-pill-row">
              <span class="badge" :class="msg.action.resultOk === false ? 'badge-rose' : 'badge-cyan'">
                Checked: {{ msg.action.label || msg.action.tool }}
              </span>
              <span v-if="msg.action.resultMessage && msg.action.resultMessage.length <= 120" class="ai-tool-inline-note">
                {{ msg.action.resultMessage }}
              </span>
            </div>

            <div v-else-if="msg.action" class="ai-action-card" :class="{ 'is-pending': !msg.action.executed && !msg.action.cancelled }">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
                <div style="min-width:0;flex:1;">
                  <strong style="font-size:11.8px;color:var(--text-main);">Action: {{ msg.action.label }}</strong>
                  <div style="font-size:10.9px;color:var(--text-muted);">{{ msg.action.summary || msg.action.tool }}</div>
                </div>
                <span v-if="msg.action.executed" class="badge" :class="msg.action.resultOk ? 'badge-emerald' : 'badge-rose'">
                  {{ msg.action.resultOk ? 'Done' : 'Failed' }}
                </span>
                <span v-else-if="msg.action.cancelled" class="badge badge-amber">Declined</span>
                <div v-else class="btn-row">
                  <button class="btn btn-sm btn-emerald" :disabled="busyActionId === msg.id" @click="handleAction(msg, false)">
                    {{ busyActionId === msg.id ? 'Running…' : 'Accept & Run' }}
                  </button>
                  <button class="btn btn-sm btn-purple" :disabled="busyActionId === msg.id" @click="handleAction(msg, true)">Decline</button>
                </div>
              </div>
              <div v-if="formatArgEntries(msg.action.args).length" class="ai-args-row">
                <span v-for="arg in formatArgEntries(msg.action.args)" :key="arg.key" class="ai-arg-pill">
                  <span class="ai-arg-k">{{ arg.key }}:</span> {{ arg.value }}
                </span>
              </div>
              <div v-if="msg.action.resultMessage" class="ai-action-result" :class="msg.action.resultOk === false ? 'is-err' : 'is-ok'">
                {{ msg.action.resultMessage }}
              </div>
            </div>
          </div>
        </div>

        <div v-if="sending && streamPhase" class="ai-msg-row assistant">
          <div class="ai-bubble assistant" style="opacity:0.88;padding:6px 11px;">
            <span style="font-size:11.4px;color:var(--text-violet);">{{ streamPhase }}</span>
          </div>
        </div>
      </div>

      <div class="ai-composer">
        <div class="ai-voice-dock">
          <select
            class="select ai-lang-select"
            :value="voiceLang"
            :disabled="micRecording || micTranscribing"
            title="Voice speech &amp; reply language (Auto detects Turkish, German, English &amp; 96 languages via Whisper)"
            @change="saveVoicePrefs({ voiceLanguage: $event.target.value })"
          >
            <option value="auto">Auto (TR/DE/EN)</option>
            <option value="tr">TR Türkçe</option>
            <option value="de">DE Deutsch</option>
            <option value="en">EN English</option>
          </select>

          <template v-if="!micRecording">
            <button
              class="btn ai-mic-btn"
              :class="micTranscribing ? 'btn-amber' : 'btn-emerald'"
              :disabled="micTranscribing || sending"
              title="Speak to AI Copilot in Turkish, German, or English (auto-stops after 1.7s silence • Global: Ctrl+Alt+V • Controller: LB+RB+Back)"
              @click="startVoiceMic"
            >
              <BreezeIcon name="mic" :size="15" />
              <span>{{ micTranscribing ? (installingWhisper ? `Whisper ${whisperInstallPct}%…` : 'Transcribing…') : 'Speak' }}</span>
            </button>
          </template>
          <template v-else>
            <div class="ai-mic-live-box">
              <button class="btn btn-rose ai-mic-stop-btn" @click="stopAndSendVoiceMic" title="Stop recording and send now">
                <BreezeIcon name="square" :size="13" />
                <span>{{ autoSendVoice ? `Send (${micElapsedSec.toFixed(0)}s)` : `Done (${micElapsedSec.toFixed(0)}s)` }}</span>
              </button>
              <button class="btn btn-sm btn-amber" style="padding:4px 7px;" title="Cancel voice recording" @click="cancelVoiceMic">
                <BreezeIcon name="x" :size="12" />
              </button>
              <div class="ai-mic-meter" :title="`Live Mic Level: ${micLevelPct}%`">
                <div class="ai-mic-meter-fill" :style="{ width: `${Math.max(4, micLevelPct)}%` }"></div>
              </div>
            </div>
          </template>
        </div>

        <textarea
          ref="inputEl"
          v-model="draft"
          class="input ai-input"
          rows="2"
          :placeholder="micRecording ? 'Listening to your microphone… Speak in Turkish, German, or English (pauses auto-send after 1.7s silence)!' : 'Ask by voice (Speak / Ctrl+Alt+V / LB+RB+Back) or type anything across Games, Films, Music & PC Tuning…'"
          @keydown.enter.exact.prevent="sendPrompt()"
        ></textarea>
        <button v-if="isSpeakingVoice" class="btn btn-rose" @click="stopSpeakingAloud" style="align-self:stretch;min-width:86px;" title="Stop spoken reply">
          Stop Voice
        </button>
        <button class="btn btn-purple" :disabled="sending || !draft.trim()" @click="sendPrompt()" style="align-self:stretch;min-width:96px;">
          {{ sending ? 'Working…' : 'Send' }}
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.ai-hub { display: flex; flex-direction: column; height: calc(100vh - 135px); min-height: 520px; }
.ai-hub > .card { flex-shrink: 0; }
.ai-hub > .ai-chat-card { flex-shrink: 1; }
.ai-hub.has-open-studio { height: auto; min-height: calc(100vh - 135px); }
.ai-hub.has-open-studio .ai-chat-card { min-height: 430px; max-height: 66vh; }
.ai-model-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(238px, 1fr)); gap: 8px; }
.ai-hf-box { background: var(--surface-subtle); border: 1px solid var(--border); border-radius: var(--radius); padding: 8px 10px; margin-bottom: 9px; }
.ai-hf-list { display: flex; flex-direction: column; gap: 5px; margin-top: 7px; max-height: 180px; overflow-y: auto; }
.ai-hf-row { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; padding: 5px 8px; border-radius: var(--radius-sm); background: var(--bg-input); border: 1px solid var(--border-subtle); }
.ai-model-card { background: var(--bg-input); border: 1px solid var(--border); border-radius: var(--radius); padding: 9px 10px; display: flex; flex-direction: column; gap: 5px; }
.ai-model-card .badge { white-space: nowrap; flex-shrink: 0; }
.ai-model-card strong { min-width: 0; }
.ai-tool-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(228px, 1fr)); gap: 6px; }
.ai-tool-chip { background: var(--bg-input); border: 1px solid var(--border); border-radius: var(--radius-sm); padding: 6px 8px; display: flex; flex-direction: column; gap: 3px; transition: opacity 0.14s ease; }
.ai-tool-chip.is-disabled-for-llm { opacity: 0.58; }
.ai-studio-subcard { background: var(--surface-subtle); border: 1px solid var(--border); border-radius: var(--radius); padding: 9px 11px; }
.ai-preset-strip { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 7px; padding: 6px 8px; border-radius: var(--radius-sm); background: var(--surface-row); border: 1px solid var(--border-subtle); }
.ai-saved-preset-pill { display: inline-flex; align-items: center; border-radius: 999px; border: 1px solid var(--violet); background: var(--violet-dim, var(--surface-subtle)); overflow: hidden; }
.ai-saved-preset-btn { display: inline-flex; align-items: center; gap: 4px; background: transparent; border: none; color: var(--text-main); font-size: 10.8px; padding: 2px 7px; cursor: pointer; }
.ai-saved-preset-btn:hover { color: var(--cyan); }
.ai-saved-preset-del { display: inline-flex; align-items: center; background: transparent; border: none; border-left: 1px solid var(--border-subtle); color: var(--rose); padding: 2px 5px; cursor: pointer; }
.ai-param-grid-4 { display: grid; grid-template-columns: repeat(auto-fit, minmax(210px, 1fr)); gap: 8px; }
.ai-param-grid-6 { display: grid; grid-template-columns: repeat(auto-fit, minmax(145px, 1fr)); gap: 7px; }
.ai-param-field { font-size: 11.2px; color: var(--text-muted); display: flex; flex-direction: column; gap: 4px; min-width: 0; }
.ai-cat-chip { display: inline-flex; align-items: center; gap: 5px; padding: 2px 8px; border-radius: 999px; background: var(--bg-input); border: 1px solid var(--border); font-size: 10.6px; }
.ai-cat-chip.is-active-filter { border-color: var(--cyan); background: var(--cyan-dim, var(--surface-subtle)); }
.ai-cat-chip-btn { background: transparent; border: none; color: var(--text-main); font-size: 10.6px; padding: 0; cursor: pointer; }
.ai-cat-chip.is-active-filter .ai-cat-chip-btn { color: var(--cyan); font-weight: 700; }
.ai-thinking-box { margin-bottom: 6px; padding: 5px 8px; border-radius: var(--radius-sm); background: var(--surface-row); border: 1px dashed var(--border); font-size: 11px; color: var(--text-muted); }
.ai-thinking-box summary { cursor: pointer; font-weight: 600; color: var(--text-violet); }
.ai-thinking-box pre { margin: 5px 0 0; white-space: pre-wrap; word-break: break-word; font-family: Consolas, monospace; font-size: 10.7px; max-height: 180px; overflow-y: auto; }
.ai-chat-card { flex: 1; min-height: 280px; display: flex; flex-direction: column; padding: 12px; overflow: hidden; }
.ai-chat-scroll { flex: 1; overflow-y: auto; display: flex; flex-direction: column; gap: 10px; padding-right: 4px; }
.ai-empty { margin: auto; text-align: center; max-width: 700px; padding: 20px; }
.ai-chips { display: flex; flex-wrap: wrap; justify-content: center; gap: 7px; }
.ai-msg-row { display: flex; }
.ai-msg-row.user { justify-content: flex-end; }
.ai-msg-row.assistant { justify-content: flex-start; }
.ai-bubble { max-width: 82%; padding: 9px 12px; border-radius: var(--radius); border: 1px solid var(--border); background: var(--bg-input); }
.ai-bubble.user { border-color: var(--violet); background: var(--violet-dim, var(--surface-subtle)); }
.ai-bubble.assistant { border-left: 3px solid var(--violet); }
.ai-meta { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; font-size: 10.6px; color: var(--text-muted); margin-bottom: 5px; }
.ai-copy-btn { margin-left: auto; border: 1px solid var(--border); background: var(--surface-subtle); color: var(--text-muted); font-size: 10px; border-radius: var(--radius-sm); padding: 1px 6px; cursor: pointer; }
.ai-speak-btn { margin-left: auto; border: 1px solid var(--border); background: var(--surface-subtle); color: var(--cyan); font-size: 10px; border-radius: var(--radius-sm); padding: 1px 7px; cursor: pointer; font-weight: 600; }
.ai-speak-btn.is-speaking { border-color: var(--rose); color: var(--rose); }
.ai-voice-dock { display: flex; flex-direction: column; gap: 5px; min-width: 138px; justify-content: space-between; }
.ai-lang-select { padding: 4px 7px; font-size: 11.2px; }
.ai-mic-btn { display: inline-flex; align-items: center; justify-content: center; gap: 6px; flex: 1; font-weight: 700; }
.ai-mic-live-box { display: flex; flex-wrap: wrap; align-items: center; gap: 4px; flex: 1; }
.ai-mic-stop-btn { display: inline-flex; align-items: center; justify-content: center; gap: 5px; flex: 1; padding: 5px 8px; font-size: 11.4px; }
.ai-mic-meter { width: 100%; height: 6px; border-radius: 4px; background: var(--surface-row); overflow: hidden; border: 1px solid var(--border-subtle); }
.ai-mic-meter-fill { height: 100%; background: linear-gradient(90deg, var(--emerald), var(--cyan)); transition: width 0.14s ease-out; }
.ai-text { font-size: 12.2px; color: var(--text-main); line-height: 1.5; white-space: pre-wrap; word-break: break-word; }
.ai-inline-code { font-family: Consolas, monospace; font-size: 11.2px; padding: 1px 4px; border-radius: var(--radius-sm); background: var(--surface-row); border: 1px solid var(--border-subtle); }
.ai-sources { display: flex; flex-wrap: wrap; gap: 5px; margin-top: 7px; }
.ai-tool-pill-row { display: flex; align-items: center; flex-wrap: wrap; gap: 6px; margin-top: 7px; }
.ai-tool-inline-note { font-size: 10.6px; color: var(--text-muted); }
.ai-action-card { margin-top: 8px; padding: 8px 10px; border-radius: var(--radius); background: var(--surface-subtle); border: 1px solid var(--border); }
.ai-action-card.is-pending { border-color: var(--emerald); }
.ai-args-row { display: flex; flex-wrap: wrap; gap: 5px; margin-top: 6px; }
.ai-arg-pill { font-size: 10.6px; padding: 2px 7px; border-radius: var(--radius-sm); background: var(--surface-row); border: 1px solid var(--border-subtle); color: var(--text-main); }
.ai-arg-k { color: var(--text-muted); font-weight: 600; }
.ai-action-result { font-size: 11px; margin-top: 5px; }
.ai-action-result.is-ok { color: var(--text-emerald); }
.ai-action-result.is-err { color: var(--rose); }
.ai-composer { display: flex; gap: 8px; margin-top: 10px; padding-top: 10px; border-top: 1px solid var(--border); }
.ai-input { flex: 1; resize: none; padding: 8px 10px; font-size: 12.4px; font-family: inherit; }
</style>
