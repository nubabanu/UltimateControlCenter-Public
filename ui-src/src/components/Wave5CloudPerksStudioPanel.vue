<script setup>
import { ref, onMounted, onUnmounted } from 'vue';
import { api, notify } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';

const st = ref(null);
const form = ref(null);
const secrets = ref({
  cartesiaApiKey: '',
  elevenLabsApiKey: '',
  deepgramApiKey: '',
  groqApiKey: '',
  gladiaApiKey: '',
  firecrawlApiKey: '',
  tavilyApiKey: '',
  exaApiKey: '',
  braveApiKey: '',
  anchorBrowserApiKey: '',
  llamaCloudApiKey: '',
  liveKitApiKey: '',
  liveKitApiSecret: '',
  modalAuthToken: '',
  falApiKey: '',
  unkeyRootKey: '',
  configCatSdkKey: '',
  poEditorApiToken: '',
  resendApiKey: ''
});

const savingBusy = ref(false);
const ttsBusy = ref(false);
const extractBusy = ref(false);
const extractUrlOrQuery = ref('');
const extractGameName = ref('');
const extractImportOpt = ref(false);
const extractResult = ref(null);
const pdfPathInput = ref('');
const pdfBusy = ref(false);
const alertEmailBusy = ref(false);

const topoBusy = ref(false);
const topoPeers = ref(4);
const topoResult = ref(null);

const tokenBusy = ref(false);
const friendLabelInput = ref('');
const friendTtlHours = ref(72);
const newlyMintedToken = ref('');
const cloudTokens = ref([]);
const cloudTokensSynced = ref(false);

const gpuMediaBusy = ref(false);
const gpuMediaPath = ref('');
const gpuMediaLang = ref('auto');
const gpuMediaResult = ref(null);

const hotBusy = ref(false);
const showAdminPublish = ref(false);
const adminPublishToken = ref('');
const adminPublishRoomScoped = ref(false);
const adminPublishFlagsJson = ref('{"maintenanceBanner": ""}');
const adminPublishBusy = ref(false);
const overrideKey = ref('');
const overrideVal = ref('');
const localeBusy = ref(false);
const localeAudit = ref(null);
const opBusy = ref(false);
const opSyncBusy = ref(false);
const opScrubAfterSync = ref(false);
const opLastMessage = ref('');

function hydrateForm(payload) {
  st.value = payload;
  if (payload?.config) {
    form.value = JSON.parse(JSON.stringify(payload.config));
    form.value.localFlagOverrides = form.value.localFlagOverrides || {};
  }
}

async function loadStatus() {
  try {
    const r = await api('/api/wave5/status');
    if (r?.ok) hydrateForm(r);
  } catch {}
}

async function saveWave5() {
  if (!form.value || savingBusy.value) return;
  savingBusy.value = true;
  try {
    const payload = { ...form.value };
    for (const [k, v] of Object.entries(secrets.value)) {
      if (v && v.trim()) payload[k] = v.trim();
    }
    const r = await api('/api/wave5/config', payload);
    if (r?.ok) {
      hydrateForm(r);
      for (const k of Object.keys(secrets.value)) secrets.value[k] = '';
      notify('Saved Wave 5 Cloud Perks & Offline Fallback configuration.');
    } else {
      notify(r?.message || 'Could not save settings.', true);
    }
  } finally {
    savingBusy.value = false;
  }
}

async function resetWave5Defaults() {
  if (!(await askConfirm('Reset Wave 5 Cloud Perks & Fallback toggles to factory defaults? (Issued friend tokens stay preserved.)', 'Reset Wave 5 Defaults'))) return;
  savingBusy.value = true;
  try {
    const r = await api('/api/wave5/reset', {});
    if (r?.ok) {
      hydrateForm(r);
      notify('Reset Wave 5 Cloud Perks to factory defaults.');
    }
  } finally {
    savingBusy.value = false;
  }
}

async function testNeuralVoice() {
  if (ttsBusy.value) return;
  ttsBusy.value = true;
  try {
    const r = await api('/api/wave5/tts/speak-test', {
      text: 'Wave 5 streaming neural voice is active with automatic offline fallback.',
      lang: 'en'
    });
    notify(r?.message || 'Tested voice cascade.', !r?.ok);
    await loadStatus();
  } finally {
    ttsBusy.value = false;
  }
}

async function runGuideExtract() {
  if (extractBusy.value) return;
  extractBusy.value = true;
  try {
    const r = await api('/api/wave5/extract/guide', {
      urlOrQuery: extractUrlOrQuery.value,
      gameName: extractGameName.value,
      importToOptimizer: extractImportOpt.value
    });
    extractResult.value = r;
    notify(r?.ok ? `Extracted clean Markdown via ${r.provider}!` : (r?.message || 'Extraction failed.'), !r?.ok);
    await loadStatus();
  } finally {
    extractBusy.value = false;
  }
}

async function runPdfManualOcr() {
  if (!pdfPathInput.value.trim() || pdfBusy.value) return;
  pdfBusy.value = true;
  try {
    const r = await api('/api/wave5/extract/pdf', {
      pdfPath: pdfPathInput.value.trim(),
      gameName: extractGameName.value,
      importToOptimizer: extractImportOpt.value
    });
    extractResult.value = r;
    notify(r?.ok ? `Parsed PDF Manual via ${r.provider}!` : (r?.message || 'PDF extraction failed.'), !r?.ok);
    await loadStatus();
  } finally {
    pdfBusy.value = false;
  }
}

async function sendTestAlertEmail() {
  if (alertEmailBusy.value) return;
  alertEmailBusy.value = true;
  try {
    const r = await api('/api/wave5/alerts/email-test', {});
    notify(r?.message || 'Sent test alert.', !r?.ok);
  } finally {
    alertEmailBusy.value = false;
  }
}

async function testWatchTopology() {
  if (topoBusy.value) return;
  topoBusy.value = true;
  try {
    const r = await api('/api/wave5/watch-party/resolve-topology', {
      expectedPeers: topoPeers.value,
      nickname: 'Host'
    });
    topoResult.value = r;
    notify(r?.message || 'Resolved optimal Watch-Party topology.', !r?.ok);
  } finally {
    topoBusy.value = false;
  }
}

async function mintFriendToken() {
  if (tokenBusy.value) return;
  tokenBusy.value = true;
  try {
    const r = await api('/api/wave5/auth/friend-token/create', {
      friendLabel: friendLabelInput.value || 'Friend',
      ttlHours: friendTtlHours.value
    });
    if (r?.ok) {
      newlyMintedToken.value = r.friendToken || '';
      friendLabelInput.value = '';
      notify(`Minted scoped token via ${r.provider}!`);
      await loadStatus();
    } else {
      notify(r?.message || 'Could not mint friend token.', true);
    }
  } finally {
    tokenBusy.value = false;
  }
}

async function revokeFriendToken(tokenId) {
  if (!tokenId || tokenBusy.value) return;
  tokenBusy.value = true;
  try {
    const r = await api('/api/wave5/auth/friend-token/revoke', { tokenId });
    notify(r?.message || 'Revoked friend token.', !r?.ok);
    await loadStatus();
  } finally {
    tokenBusy.value = false;
  }
}

async function syncCloudTokenList() {
  if (tokenBusy.value) return;
  tokenBusy.value = true;
  try {
    const r = await api('/api/wave5/auth/friend-tokens/cloud');
    if (r?.ok) {
      cloudTokens.value = r.tokens || r.items || [];
      cloudTokensSynced.value = true;
      notify(r.message || `Synced ${cloudTokens.value.length} cloud friend token(s) from Edge SQLite!`);
    } else {
      notify(r?.message || 'Could not sync cloud friend tokens.', true);
    }
  } catch (err) {
    notify(`Cloud token sync failed: ${err?.message || err}`, true);
  } finally {
    tokenBusy.value = false;
  }
}

async function runGpuSubtitleJob() {
  if (!gpuMediaPath.value.trim() || gpuMediaBusy.value) return;
  gpuMediaBusy.value = true;
  try {
    const r = await api('/api/wave5/gpu-media/subtitles', {
      path: gpuMediaPath.value.trim(),
      lang: gpuMediaLang.value
    });
    gpuMediaResult.value = r;
    notify(r?.message || 'Subtitle job finished.', !r?.ok);
    await loadStatus();
  } finally {
    gpuMediaBusy.value = false;
  }
}

async function runKaraokeStemJob() {
  if (!gpuMediaPath.value.trim() || gpuMediaBusy.value) return;
  gpuMediaBusy.value = true;
  try {
    const r = await api('/api/wave5/gpu-media/karaoke-instrumental', {
      path: gpuMediaPath.value.trim()
    });
    gpuMediaResult.value = r;
    notify(r?.message || 'Karaoke instrumental finished.', !r?.ok);
    await loadStatus();
  } finally {
    gpuMediaBusy.value = false;
  }
}

async function refreshHotConfigNow() {
  if (hotBusy.value) return;
  hotBusy.value = true;
  try {
    const r = await api('/api/wave5/hot-config/refresh', {});
    notify(r?.message || `Synced hot-config from ${r?.source || 'cache'}.`, !r?.ok);
    await loadStatus();
  } finally {
    hotBusy.value = false;
  }
}

async function publishAdminHotConfig() {
  if (adminPublishBusy.value) return;
  let parsedFlags;
  try {
    parsedFlags = adminPublishFlagsJson.value.trim()
      ? JSON.parse(adminPublishFlagsJson.value)
      : { ...(form.value?.localFlagOverrides || {}) };
  } catch (err) {
    notify(`Invalid JSON for hot-config flags: ${err?.message || err}`, true);
    return;
  }
  adminPublishBusy.value = true;
  try {
    const r = await api('/api/wave5/hot-config/publish', {
      adminToken: adminPublishToken.value.trim(),
      flags: parsedFlags,
      roomScoped: !!adminPublishRoomScoped.value
    });
    notify(r?.message || (r?.ok ? 'Published Admin Hot-Config to Edge!' : 'Hot-config publish failed.'), !r?.ok);
    if (r?.ok) await loadStatus();
  } catch (err) {
    notify(`Hot-config publish error: ${err?.message || err}`, true);
  } finally {
    adminPublishBusy.value = false;
  }
}

function setLocalOverride() {
  if (!form.value || !overrideKey.value.trim()) return;
  form.value.localFlagOverrides = {
    ...(form.value.localFlagOverrides || {}),
    [overrideKey.value.trim()]: overrideVal.value
  };
  overrideKey.value = '';
  overrideVal.value = '';
}

function removeLocalOverride(k) {
  if (!form.value?.localFlagOverrides) return;
  const copy = { ...form.value.localFlagOverrides };
  delete copy[k];
  form.value.localFlagOverrides = copy;
}

async function runLocaleParityAudit() {
  if (localeBusy.value) return;
  localeBusy.value = true;
  try {
    const r = await api('/api/wave5/locales/audit', {});
    localeAudit.value = r;
    notify(r?.hundredPercentParity ? `100% EN/TR/DE parity verified (${r.totalKeys} keys)!` : 'Locale parity audit completed.');
  } finally {
    localeBusy.value = false;
  }
}

async function hydrateFrom1Password() {
  if (opBusy.value) return;
  opBusy.value = true;
  try {
    const r = await api('/api/wave5/1password/hydrate', {});
    opLastMessage.value = r?.message || '';
    notify(r?.message || '1Password check finished.', !r?.ok && !r?.usedLocalFallback);
    await loadStatus();
  } finally {
    opBusy.value = false;
  }
}

async function syncLocalKeysTo1Password() {
  if (opSyncBusy.value) return;
  if (opScrubAfterSync.value) {
    const confirmed = await askConfirm(
      'Push all non-empty local keys into your 1Password vault (op://UCC), verify every item with op read, and then scrub their plaintext copies from local JSON files?',
      'Sync & Scrub Plaintext Keys'
    );
    if (!confirmed) return;
  }
  opSyncBusy.value = true;
  try {
    const r = await api('/api/wave5/1password/sync-to-vault', {
      scrubPlaintextFromDisk: opScrubAfterSync.value
    });
    opLastMessage.value = r?.message || '';
    notify(r?.message || '1Password vault sync finished.', !r?.ok);
    await loadStatus();
  } finally {
    opSyncBusy.value = false;
  }
}

async function open1PasswordDesktop() {
  const r = await api('/api/wave5/1password/open-desktop', {});
  opLastMessage.value = r?.message || '';
  notify(r?.message || 'Opened 1Password Desktop.', !r?.ok);
}

onMounted(() => {
  loadStatus();
  window.addEventListener('ucc-refresh-wave5', loadStatus);
});

onUnmounted(() => {
  window.removeEventListener('ucc-refresh-wave5', loadStatus);
});
</script>

<template>
  <div v-if="form && st" style="display:flex;flex-direction:column;gap:12px;">
    <div class="card accent-cyan">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
        <div>
          <strong style="font-size:14px;">Wave 5 Cloud Perks, Multi-Friend SFU, Cloud GPU &amp; Zero-Rebuild Hot-Config</strong>
          <div style="font-size:11.5px;opacity:.82;margin-top:2px;">
            Every cloud perk is optional, individually configurable, and falls back automatically to a 100% local/offline engine (Local FFmpeg: <strong>{{ st.telemetry?.localFfmpegReady ? 'Ready ✓' : 'Missing' }}</strong> • Local Whisper: <strong>{{ st.telemetry?.localWhisperReady ? 'Ready ✓' : 'Auto-Install' }}</strong> • 1Password Desktop: <strong>{{ st.telemetry?.opDesktopInstalled ? 'Installed ✓' : 'Optional' }}</strong> • op CLI: <strong>{{ st.telemetry?.opCliDetected ? `Detected ✓ (${st.telemetry?.opHydratedCount || 0} in-RAM)` : 'Local Store' }}</strong>).
          </div>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" :disabled="savingBusy" @click="saveWave5">{{ savingBusy ? 'Saving…' : 'Save All Wave 5 Settings' }}</button>
          <button class="btn btn-sm btn-amber" :disabled="savingBusy" @click="resetWave5Defaults">Reset Defaults</button>
        </div>
      </div>
    </div>

    <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(340px,1fr));gap:12px;">
      <!-- 1. STREAMING NEURAL TTS & CLOUD STT CASCADE -->
      <div class="card accent-purple">
        <div style="font-weight:700;font-size:13.5px;margin-bottom:6px;">1. Streaming Neural Voice TTS &amp; Cloud STT Cascade</div>
        <div style="font-size:11.5px;opacity:.8;margin-bottom:8px;">
          Cascade: Cartesia Sonic-3.6 (&lt;90 ms) &rarr; ElevenLabs v4 Turbo &rarr; Deepgram Aura-2 &rarr; UCC Edge &rarr; Offline Windows SAPI5.
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:10px;font-size:12px;margin-bottom:8px;">
          <label><input type="checkbox" v-model="form.neuralTtsEnabled" /> Enable Cloud Neural TTS</label>
          <label><input type="checkbox" v-model="form.alwaysFallbackToOfflineTts" /> Always Fallback to Offline TTS</label>
          <label><input type="checkbox" v-model="form.cloudSttEnabled" /> Enable Cloud STT</label>
          <label><input type="checkbox" v-model="form.alwaysFallbackToLocalWhisper" /> Always Fallback to Local Whisper</label>
        </div>
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:8px;">
          <select v-model="form.neuralTtsMode" class="inp">
            <option value="auto_cascade">TTS: Auto Cascade (Recommended)</option>
            <option value="cartesia">Cartesia Sonic-2 First</option>
            <option value="elevenlabs">ElevenLabs Flash v2.5 First</option>
            <option value="deepgram">Deepgram Aura-2 First</option>
            <option value="cloud_turbo_edge">UCC Edge Relay Only</option>
            <option value="local_only">100% Local / Offline TTS Only</option>
          </select>
          <select v-model="form.cloudSttMode" class="inp">
            <option value="auto_cascade">STT: Auto Cascade (Recommended)</option>
            <option value="deepgram">Deepgram Nova-3 First</option>
            <option value="gladia">Gladia Solaria v2 First</option>
            <option value="groq_whisper">Groq Whisper-v3-Turbo First</option>
            <option value="cloud_turbo_edge">UCC Zero-Key Edge Whisper</option>
            <option value="local_only">100% Offline Local Whisper Only</option>
          </select>
        </div>
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:8px;font-size:11.5px;">
          <input v-model="secrets.cartesiaApiKey" type="password" class="inp" :placeholder="form.hasCartesiaKey ? 'Cartesia Key saved (••••••••)' : 'Cartesia API Key (optional)'" />
          <input v-model="form.cartesiaVoiceId" class="inp" placeholder="Cartesia Voice ID" />
          <input v-model="secrets.elevenLabsApiKey" type="password" class="inp" :placeholder="form.hasElevenLabsKey ? 'ElevenLabs Key saved (••••••••)' : 'ElevenLabs API Key (optional)'" />
          <input v-model="form.elevenLabsVoiceId" class="inp" placeholder="ElevenLabs Voice ID" />
          <input v-model="secrets.deepgramApiKey" type="password" class="inp" :placeholder="form.hasDeepgramKey ? 'Deepgram Key saved (••••••••)' : 'Deepgram API Key (optional)'" />
          <input v-model="secrets.groqApiKey" type="password" class="inp" :placeholder="form.hasGroqKey ? 'Groq Key saved (••••••••)' : 'Groq Audio Key (optional)'" />
          <input v-model="secrets.gladiaApiKey" type="password" class="inp" style="grid-column:span 2;" :placeholder="form.hasGladiaKey ? 'Gladia Solaria v2 Key saved (••••••••)' : 'Gladia Solaria v2 API Key (optional)'" />
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" @click="saveWave5">Save Voice</button>
          <button class="btn btn-sm btn-cyan" :disabled="ttsBusy" @click="testNeuralVoice">{{ ttsBusy ? 'Speaking…' : 'Test Neural / Fallback Voice' }}</button>
          <span style="font-size:11px;opacity:.75;">Last TTS: {{ st.telemetry?.lastTtsProviderUsed }}</span>
        </div>
      </div>

      <!-- 2. BOT-PROOF WEB, PCGAMINGWIKI, PATCH-NOTES & PDF MANUAL OCR EXTRACTOR -->
      <div class="card accent-emerald">
        <div style="font-weight:700;font-size:13.5px;margin-bottom:6px;">2. Clean Web, PCGamingWiki, Patch-Notes &amp; PDF Manual OCR</div>
        <div style="font-size:11.5px;opacity:.8;margin-bottom:8px;">
          Web: Firecrawl &rarr; Tavily &rarr; Exa &rarr; Anchor Headless &rarr; UCC Zero-Key Edge &rarr; Local Parser. PDF: LlamaParse OCR &rarr; Edge &rarr; Offline PDF Parser.
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:10px;font-size:12px;margin-bottom:8px;">
          <label><input type="checkbox" v-model="form.webExtractEnabled" /> Cloud Web Extract</label>
          <label><input type="checkbox" v-model="form.alwaysFallbackToLocalExtractor" /> Local Web Fallback</label>
          <label><input type="checkbox" v-model="form.llamaParseEnabled" /> LlamaParse PDF OCR</label>
          <label><input type="checkbox" v-model="form.alwaysFallbackToLocalPdfExtractor" /> Offline PDF Fallback</label>
        </div>
        <select v-model="form.webExtractMode" class="inp" style="margin-bottom:6px;">
          <option value="auto_cascade">Auto Cascade (Firecrawl &rarr; Tavily &rarr; Exa &rarr; Brave &rarr; Anchor &rarr; Edge &rarr; Local)</option>
          <option value="firecrawl">Firecrawl Primary (+ Local Fallback)</option>
          <option value="tavily">Tavily Primary (+ Local Fallback)</option>
          <option value="exa">Exa Neural Primary (+ Local Fallback)</option>
          <option value="brave">Brave Search API First</option>
          <option value="anchor">Anchor Browser Headless Primary (+ Local Fallback)</option>
          <option value="cloud_turbo_edge">UCC Zero-Key Edge Reader (+ Local Fallback)</option>
          <option value="local_only">100% Local PCGW API / Offline HTML &amp; PDF Parser Only</option>
        </select>
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:8px;">
          <input v-model="secrets.firecrawlApiKey" type="password" class="inp" :placeholder="form.hasFirecrawlKey ? 'Firecrawl Key saved (••••••••)' : 'Firecrawl Key (optional)'" />
          <input v-model="secrets.tavilyApiKey" type="password" class="inp" :placeholder="form.hasTavilyKey ? 'Tavily Key saved (••••••••)' : 'Tavily Key (optional)'" />
          <input v-model="secrets.exaApiKey" type="password" class="inp" :placeholder="form.hasExaKey ? 'Exa Key saved (••••••••)' : 'Exa Key (optional)'" />
          <input v-model="secrets.braveApiKey" type="password" class="inp" :placeholder="form.hasBraveKey ? 'Brave Key saved (••••••••)' : 'Brave Search Key (optional)'" />
          <input v-model="secrets.anchorBrowserApiKey" type="password" class="inp" :placeholder="form.hasAnchorBrowserKey ? 'Anchor Key saved (••••••••)' : 'Anchor Browser Key (optional)'" />
          <input v-model="secrets.llamaCloudApiKey" type="password" class="inp" :placeholder="form.hasLlamaCloudKey ? 'LlamaParse Key saved (••••••••)' : 'LlamaParse PDF Key (optional)'" />
        </div>
        <div style="display:grid;grid-template-columns:1.4fr 1fr;gap:6px;margin-bottom:6px;">
          <input v-model="extractUrlOrQuery" class="inp" placeholder="Paste guide/patch URL or query (e.g. Elden Ring PCGW)..." />
          <input v-model="extractGameName" class="inp" placeholder="Game name (optional)" />
        </div>
        <div style="display:grid;grid-template-columns:1.5fr auto;gap:6px;margin-bottom:6px;">
          <input v-model="pdfPathInput" class="inp" placeholder="Local PDF manual / chart path (C:\...\manual.pdf)..." />
          <button class="btn btn-sm btn-emerald" :disabled="pdfBusy || !pdfPathInput.trim()" @click="runPdfManualOcr">{{ pdfBusy ? 'Parsing PDF…' : 'Parse PDF Manual' }}</button>
        </div>
        <div class="btn-row" style="align-items:center;">
          <label style="font-size:11.5px;"><input type="checkbox" v-model="extractImportOpt" /> Auto-Import Settings to Game Optimizer</label>
          <button class="btn btn-sm btn-cyan" :disabled="extractBusy" @click="runGuideExtract">{{ extractBusy ? 'Extracting…' : 'Extract Clean Markdown' }}</button>
        </div>
        <div v-if="extractResult?.ok" class="sub-box" style="margin-top:8px;max-height:110px;overflow:auto;font-size:11px;white-space:pre-wrap;">
          <strong>[{{ extractResult.provider }}]</strong> {{ extractResult.markdown?.slice(0, 600) }}
        </div>
      </div>

      <!-- 3. MULTI-FRIEND WATCH-PARTY SFU (LIVEKIT) & UNKEY SCOPED TOKENS -->
      <div class="card accent-pink">
        <div style="font-weight:700;font-size:13.5px;margin-bottom:6px;">3. Multi-Friend Watch Party SFU (LiveKit) &amp; Unkey Room Auth</div>
        <div style="font-size:11.5px;opacity:.8;margin-bottom:8px;">
          Auto-switches from 1-on-1 P2P/Cloudflare TURN to LiveKit SFU (1 upload &rarr; N friends) or Sequential Private Swarm when {{ form.sfuAutoPeerThreshold }}+ friends join.
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:10px;font-size:12px;margin-bottom:8px;">
          <label><input type="checkbox" v-model="form.liveKitSfuEnabled" /> Enable LiveKit SFU</label>
          <label><input type="checkbox" v-model="form.useEdgeMintedLiveKitTokens" /> Edge-Minted Tokens</label>
          <label><input type="checkbox" v-model="form.alwaysFallbackToP2pAndLan" /> Fallback to TURN / Swarm / LAN</label>
        </div>
        <div style="display:grid;grid-template-columns:1.5fr 0.8fr;gap:6px;margin-bottom:6px;">
          <select v-model="form.watchPartyTopologyMode" class="inp">
            <option value="auto_smart">Auto Smart (P2P &lt; {{ form.sfuAutoPeerThreshold }}p, SFU/Swarm &ge; {{ form.sfuAutoPeerThreshold }}p)</option>
            <option value="always_livekit_sfu">Prefer LiveKit SFU Always (+ TURN Fallback)</option>
            <option value="p2p_turn_only">Cloudflare TURN TLS 443 P2P Only</option>
            <option value="monotorrent_only">Private Sequential MonoTorrent Swarm Only</option>
            <option value="lan_offline_only">100% Offline Local LAN / Tailscale (:47890)</option>
          </select>
          <input v-model.number="form.sfuAutoPeerThreshold" type="number" min="2" max="12" class="inp" title="Auto SFU peer threshold" />
        </div>
        <div style="display:grid;grid-template-columns:1fr 1fr 1fr;gap:6px;margin-bottom:8px;">
          <input v-model="form.liveKitUrl" class="inp" placeholder="wss://<project>.livekit.cloud" />
          <input v-model="secrets.liveKitApiKey" type="password" class="inp" :placeholder="form.hasLiveKitCredentials ? 'LK Key saved' : 'LiveKit Key (opt)'" />
          <input v-model="secrets.liveKitApiSecret" type="password" class="inp" :placeholder="form.hasLiveKitCredentials ? 'LK Secret saved' : 'LiveKit Secret (opt)'" />
        </div>
        <div class="btn-row" style="margin-bottom:8px;">
          <input v-model.number="topoPeers" type="number" min="2" max="16" class="inp" style="width:70px;" />
          <button class="btn btn-sm btn-cyan" :disabled="topoBusy" @click="testWatchTopology">{{ topoBusy ? 'Testing…' : 'Simulate Party Topology' }}</button>
        </div>
        <div v-if="topoResult" style="font-size:11px;color:var(--text-cyan);margin-bottom:8px;">{{ topoResult.message }}</div>

        <div style="padding-top:8px;border-top:1px solid var(--border-subtle);font-size:12px;">
          <strong>Scoped Per-Friend Room Tokens (Unkey Cloud &rarr; Offline HMAC-SHA256 Fallback)</strong>
          <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin:6px 0;">
            <input v-model="secrets.unkeyRootKey" type="password" class="inp" :placeholder="form.hasUnkeyRootKey ? 'Unkey Root saved' : 'Unkey Root Key (optional)'" />
            <input v-model="form.unkeyApiId" class="inp" placeholder="Unkey API ID (optional)" />
          </div>
          <div style="display:flex;gap:6px;margin-bottom:6px;flex-wrap:wrap;">
            <input v-model="friendLabelInput" class="inp" style="flex:1;min-width:130px;" placeholder="Friend name (e.g. Guest)" />
            <input v-model.number="friendTtlHours" type="number" min="1" max="720" class="inp" style="width:78px;" title="Expiry hours" />
            <button class="btn btn-sm btn-emerald" :disabled="tokenBusy" @click="mintFriendToken">Mint Token</button>
            <button class="btn btn-sm btn-cyan" :disabled="tokenBusy" @click="syncCloudTokenList">Sync Cloud Token List</button>
          </div>
          <div v-if="newlyMintedToken" class="sub-box" style="font-size:11px;word-break:break-all;margin-bottom:6px;">
            <strong>Copy Once for Friend:</strong> <code>{{ newlyMintedToken }}</code>
          </div>
          <div v-if="cloudTokensSynced" class="sub-box" style="font-size:11px;margin-bottom:6px;">
            <strong>Edge Cloud Tokens ({{ cloudTokens.length }}):</strong>
            <span v-if="!cloudTokens.length" style="opacity:.75;margin-left:4px;">None active on Edge SQLite.</span>
            <div v-for="ct in cloudTokens.slice(0, 6)" :key="ct.tokenId || ct.id || ct.maskedPreview" style="display:flex;justify-content:space-between;align-items:center;padding:2px 0;">
              <span><strong>{{ ct.friendLabel || ct.label || 'Friend' }}</strong> ({{ ct.maskedPreview || ct.tokenId || 'Edge' }})</span>
              <span class="badge" :class="ct.revoked ? 'badge-rose' : 'badge-emerald'">{{ ct.revoked ? 'Revoked' : 'Active' }}</span>
            </div>
          </div>
          <div v-for="tk in (form.issuedFriendTokens || []).slice(0, 4)" :key="tk.tokenId" style="display:flex;justify-content:space-between;align-items:center;font-size:11px;padding:3px 0;">
            <span><strong>{{ tk.friendLabel }}</strong> ({{ tk.provider }} • {{ tk.maskedPreview }})</span>
            <button v-if="!tk.revoked" class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="revokeFriendToken(tk.tokenId)">Revoke</button>
            <span v-else style="opacity:.6;">Revoked</span>
          </div>
        </div>
      </div>

      <!-- 4. SERVERLESS CLOUD GPU MEDIA OFFLOADER (MODAL / GROQ / FAL -> OFFLINE WHISPER & FFMPEG) -->
      <div class="card accent-amber">
        <div style="font-weight:700;font-size:13.5px;margin-bottom:6px;">4. Serverless Cloud GPU Media Turbo (Modal / Groq &rarr; Local CPU)</div>
        <div style="font-size:11.5px;opacity:.8;margin-bottom:8px;">
          Offloads heavy movie <code>.SRT</code> transcription &amp; karaoke stem separation to Cloud GPUs when configured, falling back automatically to 100% offline <code>whisper-cli.exe</code> &amp; local <code>FFmpeg</code>!
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:10px;font-size:12px;margin-bottom:8px;">
          <label><input type="checkbox" v-model="form.cloudGpuEnabled" /> Enable Cloud GPU Offload</label>
          <label><input type="checkbox" v-model="form.alwaysFallbackToLocalMediaTools" /> Always Fallback to Offline Whisper / FFmpeg</label>
        </div>
        <select v-model="form.cloudGpuMode" class="inp" style="margin-bottom:6px;">
          <option value="auto_cloud_then_local">Auto: Modal / fal.ai / Groq / Zero-Key Edge &rarr; Offline Local Whisper / FFmpeg</option>
          <option value="cloud_turbo_edge">UCC Zero-Key Edge Whisper-v3-Turbo (+ Local Fallback)</option>
          <option value="modal">Modal Serverless GPU First (+ Local Fallback)</option>
          <option value="fal">fal.ai Serverless GPU (Wizper / Demucs)</option>
          <option value="groq_audio">Groq LPU Whisper-v3-Turbo First (+ Local Fallback)</option>
          <option value="local_cpu_only">100% Offline Local CPU / FFmpeg Only</option>
        </select>
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:6px;">
          <input v-model="secrets.modalAuthToken" type="password" class="inp" :placeholder="form.hasModalAuthToken ? 'Modal Token saved (••••••••)' : 'Modal Auth Token (optional)'" />
          <input v-model="secrets.falApiKey" type="password" class="inp" :placeholder="form.hasFalKey ? 'fal.ai Key saved (••••••••)' : 'fal.ai API Key (optional)'" />
        </div>
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:8px;">
          <input v-model="form.modalSrtWebhookUrl" class="inp" placeholder="Modal Whisper .SRT Webhook URL (optional)" />
          <input v-model="form.modalDemucsWebhookUrl" class="inp" placeholder="Modal Demucs Stem Webhook URL (optional)" />
        </div>
        <input v-model="gpuMediaPath" class="inp" style="margin-bottom:6px;" placeholder="Local movie (.mkv/.mp4) or song (.flac/.mp3) path to process..." />
        <div class="btn-row">
          <select v-model="gpuMediaLang" class="inp" style="width:92px;">
            <option value="auto">Auto</option><option value="en">EN</option><option value="tr">TR</option><option value="de">DE</option>
          </select>
          <button class="btn btn-sm btn-cyan" :disabled="gpuMediaBusy" @click="runGpuSubtitleJob">{{ gpuMediaBusy ? 'Running…' : 'Generate .SRT' }}</button>
          <button class="btn btn-sm btn-pink" :disabled="gpuMediaBusy" @click="runKaraokeStemJob">{{ gpuMediaBusy ? 'Running…' : 'Create Karaoke Instrumental' }}</button>
        </div>
        <div v-if="gpuMediaResult" style="margin-top:6px;font-size:11.5px;color:var(--text-emerald);">{{ gpuMediaResult.message }}</div>
      </div>

      <!-- 5. CONFIGCAT / EDGE ZERO-REBUILD HOT-CONFIG, RESEND ALERTS, POEDITOR & 1PASSWORD CLI -->
      <div class="card accent-teal">
        <div style="font-weight:700;font-size:13.5px;margin-bottom:6px;">5. Remote Hot-Config (ConfigCat / Edge), Resend Alerts &amp; 1Password CLI</div>
        <div style="font-size:11.5px;opacity:.8;margin-bottom:8px;">
          Priority: Your Local Manual Overrides (Highest) &rarr; ConfigCat CDN &rarr; <code>ucc.zuhal.dev/api/hot-config</code> &rarr; Atomic Disk Cache &rarr; Safe Defaults.
        </div>
        <div style="display:grid;grid-template-columns:1.2fr 1fr;gap:6px;margin-bottom:6px;">
          <select v-model="form.hotConfigMode" class="inp">
            <option value="auto_cascade">Auto Cascade (Local Override &rarr; ConfigCat &rarr; Edge)</option>
            <option value="configcat">ConfigCat CDN Primary</option>
            <option value="ucc_edge">UCC Edge Relay Primary</option>
            <option value="local_only">Local Manual Overrides Only</option>
            <option value="disabled">Disabled (Compiled Defaults)</option>
          </select>
          <input v-model="secrets.configCatSdkKey" type="password" class="inp" :placeholder="form.hasConfigCatSdkKey ? 'ConfigCat SDK Key saved' : 'ConfigCat SDK Key (opt)'" />
        </div>
        <div style="display:flex;gap:6px;margin-bottom:6px;">
          <input v-model="overrideKey" class="inp" placeholder="Local override flag (e.g. disabledScrapers)" />
          <input v-model="overrideVal" class="inp" placeholder="Value" />
          <button class="btn btn-sm btn-emerald" @click="setLocalOverride">+ Override</button>
        </div>
        <div v-if="Object.keys(form.localFlagOverrides || {}).length" style="margin-bottom:6px;font-size:11px;">
          <span v-for="(val, key) in form.localFlagOverrides" :key="key" class="badge badge-cyan" style="margin-right:5px;">
            {{ key }}={{ val }} <a href="#" style="color:inherit;margin-left:4px;" @click.prevent="removeLocalOverride(key)">×</a>
          </span>
        </div>
        <div style="display:grid;grid-template-columns:auto 1fr auto;gap:8px;align-items:center;font-size:11.8px;margin-bottom:6px;">
          <label><input type="checkbox" v-model="form.onePasswordCliEnabled" /> Enable 1Password CLI Vault</label>
          <input v-model="form.onePasswordVaultPrefix" class="inp" placeholder="op://UCC" />
          <label style="font-size:11px;opacity:.88;" title="After verifying op read matches 100%, blank out plaintext copies in local .json files"><input type="checkbox" v-model="opScrubAfterSync" /> Scrub disk after sync</label>
        </div>
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:6px;">
          <input v-model="secrets.poEditorApiToken" type="password" class="inp" :placeholder="form.hasPoEditorToken ? 'POEditor Token saved (••••••••)' : 'POEditor API Token (optional)'" />
          <input v-model="form.poEditorProjectId" class="inp" placeholder="POEditor Project ID (optional)" />
        </div>
        <div style="display:grid;grid-template-columns:auto 1fr 1fr;gap:6px;align-items:center;font-size:11.8px;margin-bottom:8px;">
          <label><input type="checkbox" v-model="form.resendAlertsEnabled" /> Resend Alerts</label>
          <input v-model="form.resendAlertToEmail" class="inp" placeholder="Alert To Email (optional)" />
          <input v-model="secrets.resendApiKey" type="password" class="inp" :placeholder="form.hasResendKey ? 'Resend Key saved' : 'Resend Key (opt, Edge ready)'" />
        </div>
        <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-cyan" :disabled="hotBusy" @click="refreshHotConfigNow">{{ hotBusy ? 'Syncing…' : 'Sync Hot-Config Now' }}</button>
          <button class="btn btn-sm btn-indigo" @click="showAdminPublish = !showAdminPublish">{{ showAdminPublish ? '▾ Hide Admin Publish' : '▸ Publish Admin Hot-Config' }}</button>
          <button class="btn btn-sm btn-purple" :disabled="localeBusy" @click="runLocaleParityAudit">{{ localeBusy ? 'Auditing…' : 'Audit EN/TR/DE Locales' }}</button>
          <button class="btn btn-sm btn-emerald" :disabled="opSyncBusy" @click="syncLocalKeysTo1Password">{{ opSyncBusy ? 'Pushing to op…' : `Push Local Keys → ${form.onePasswordVaultPrefix || 'op://UCC'}` }}</button>
          <button class="btn btn-sm btn-amber" :disabled="opBusy" @click="hydrateFrom1Password">{{ opBusy ? 'Checking op…' : 'Hydrate via 1Password CLI' }}</button>
          <button class="btn btn-sm" @click="open1PasswordDesktop">Open 1Password App</button>
          <button class="btn btn-sm btn-emerald" :disabled="alertEmailBusy" @click="sendTestAlertEmail">{{ alertEmailBusy ? 'Sending…' : 'Test Alert Email' }}</button>
        </div>
        <div v-if="showAdminPublish" class="sub-box" style="margin-bottom:8px;display:flex;flex-direction:column;gap:6px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;font-size:11.5px;">
            <strong>Publish Admin Hot-Config to Edge (<code>POST /api/wave5/hot-config/publish</code>)</strong>
            <label style="cursor:pointer;"><input type="checkbox" v-model="adminPublishRoomScoped" /> Room-Scoped Only</label>
          </div>
          <input v-model="adminPublishToken" type="password" class="inp" placeholder="Admin Hot-Config Bearer Token" />
          <textarea v-model="adminPublishFlagsJson" rows="2" class="inp" style="font-family:Consolas,monospace;font-size:11px;" placeholder='{"maintenanceBanner": "", "disabledScrapers": []}'></textarea>
          <div class="btn-row">
            <button class="btn btn-sm btn-emerald" :disabled="adminPublishBusy || !adminPublishToken.trim()" @click="publishAdminHotConfig">
              {{ adminPublishBusy ? 'Publishing…' : 'Publish Hot-Config Now' }}
            </button>
          </div>
        </div>
        <div v-if="opLastMessage" style="font-size:11px;color:var(--text-cyan);margin-bottom:6px;">{{ opLastMessage }}</div>
        <div v-if="localeAudit" style="font-size:11px;color:var(--text-emerald);">
          Locales (EN {{ localeAudit.counts?.en }} / TR {{ localeAudit.counts?.tr }} / DE {{ localeAudit.counts?.de }}) — Parity: <strong>{{ localeAudit.hundredPercentParity ? '100% Complete ✓' : 'Check Missing Keys' }}</strong>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.sub-box { background: var(--surface-row); border: 1px solid var(--border-subtle); border-radius: 10px; padding: 8px 10px; }
.inp { width: 100%; background: var(--surface-card); color: var(--text-primary); border: 1px solid var(--border-subtle); border-radius: 8px; padding: 6px 8px; font-size: 12px; }
</style>
