<script setup>
import { ref, reactive, computed, onMounted, watch } from 'vue';
import { store, api, notify, loadCustomization, loadDashboard, loadOccasions, executeCustomQuickButton, navigateToFeature } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';
import { useViewPref } from '../utils/viewPrefs';
import { askConfirm } from '../composables/useConfirm';

const props = defineProps({
  forcedSection: { type: String, default: '' } // '' | profile | buttons | links | tweaks | rules_only | friend_sharing
});

const emit = defineEmits(['preview-friendpack-diff']);

const persistedSubTab = useViewPref('customStudio', 'subTab', 'profile'); // profile | buttons | links | tweaks | rules
const activeSection = computed(() => props.forcedSection || persistedSubTab.value);
const subTab = computed({
  get: () => activeSection.value,
  set: (v) => { persistedSubTab.value = v; }
});
const busy = ref(false);

const HUE_OPTIONS = [
  { id: 'cyan', label: 'Cyan (Navigation / Info)' },
  { id: 'emerald', label: 'Emerald (Play / Apply / Safe)' },
  { id: 'purple', label: 'Purple (AI / Automations)' },
  { id: 'gold', label: 'Gold (Cinema / HDR)' },
  { id: 'amber', label: 'Amber (Caution / Rollback / Undo)' },
  { id: 'rose', label: 'Rose (Destructive / Stop)' },
  { id: 'teal', label: 'Teal (Audio / Diagnostics)' },
  { id: 'indigo', label: 'Indigo (TV / Collections / Meta)' },
  { id: 'copper', label: 'Copper (GPU / Hardware / Perf)' },
  { id: 'pink', label: 'Pink (Friends / Co-Op / Couple)' },
  { id: 'lime', label: 'Lime (Mods / Custom Tweaks)' }
];

const ACTION_TYPES = [
  { id: 'tab', label: 'Open Main Page Tab', hint: 'tab-games, tab-cinema, tab-perf, tab-downloads…' },
  { id: 'subtab', label: 'Open Hub Sub-Tab', hint: 'tab-perf:overlays, tab-games:updates, tab-system:customize…' },
  { id: 'scene', label: 'Run Entertainment Scene', hint: 'Scene ID (e.g. couple_couch_coop, solo_4k240_hdr_max)' },
  { id: 'panic_desk', label: 'Desk Solo Recovery', hint: 'Restores Desk Display + Primary Headset + Tuned GPU' },
  { id: 'tv_console', label: 'Toggle 10-Foot Couch Console', hint: 'Opens/closes Fullscreen Controller Console' },
  { id: 'display_toggle', label: 'Switch Display Topology', hint: 'Toggle, Internal, External, Extend, or Clone' },
  { id: 'overlay_toggle', label: 'Toggle In-Game FPS/Telemetry OSD', hint: 'Toggles live Ctrl+Alt+O HUD' },
  { id: 'builtin_tool', label: 'Launch Built-In Utility', hint: 'capframex, ludusaviGui, hesuviGui, ds4WindowsGui, mpcPlayer…' },
  { id: 'url', label: 'Open Web URL / URI Protocol', hint: 'https://... or steam://...' },
  { id: 'exe', label: 'Launch Local App / Executable', hint: 'C:\\Path\\To\\App.exe' },
  { id: 'script', label: 'Run Custom PowerShell Command', hint: 'PowerShell one-liner' }
];

const TRIGGER_TYPES = [
  { id: 'any_3d_game_started', label: 'When Any 3D Game Starts', needsVal: false },
  { id: 'any_3d_game_exited', label: 'When All 3D Games Exit', needsVal: false },
  { id: 'process_started', label: 'When Specific Process (.exe) Starts', needsVal: true, placeholder: 'e.g. Cyberpunk2077.exe or mpv.exe' },
  { id: 'process_exited', label: 'When Specific Process (.exe) Exits', needsVal: true, placeholder: 'e.g. Cyberpunk2077.exe' },
  { id: 'on_battery_power', label: 'When Laptop Unplugged (On Battery)', needsVal: false },
  { id: 'on_ac_power', label: 'When Laptop Plugged Into AC Wall Power', needsVal: false },
  { id: 'time_of_day', label: 'At Scheduled Daily Time (HH:mm)', needsVal: true, placeholder: 'e.g. 22:30' },
  { id: 'idle_minutes', label: 'When PC Input Idle For ≥ N Minutes', needsVal: true, placeholder: 'e.g. 15' },
  { id: 'gpu_temp_above', label: 'When GPU Temperature ≥ N °C', needsVal: true, placeholder: 'e.g. 88' }
];

const RULE_ACTIONS = [
  { id: 'run_scene', label: 'Run Entertainment Scene', placeholder: 'e.g. late_night_quiet or solo_4k240_hdr_max' },
  { id: 'switch_display', label: 'Switch Display Topology', placeholder: 'Desk, TV, Extend, Clone, or Toggle' },
  { id: 'set_audio_matrix', label: 'Set Dual-Audio Routing Mode', placeholder: 'SoloHeadphone1, CoupleHeadphones, TvSpeakers, SplitDeskTv' },
  { id: 'set_eq_preset', label: 'Apply Equalizer APO Preset', placeholder: 'neutral, cinematic, natural (footsteps), racing, auto' },
  { id: 'set_gpu_profile', label: 'Apply GPU Power/Clock Profile', placeholder: 'Tuned, Quiet, or Stock' },
  { id: 'apply_tweak', label: 'Apply Custom Optimization ID', placeholder: 'Custom Tweak ID (e.g. twk_...)' },
  { id: 'undo_tweak', label: 'Undo / Rollback Custom Optimization ID', placeholder: 'Custom Tweak ID (e.g. twk_...)' },
  { id: 'launch_target', label: 'Launch App / Exe / URL', placeholder: 'Path or URL' },
  { id: 'close_process', label: 'Close Background Process Name', placeholder: 'e.g. qBittorrent' },
  { id: 'run_script', label: 'Execute PowerShell Script', placeholder: 'PowerShell command' },
  { id: 'notify', label: 'Show Inline Cockpit Status Banner', placeholder: 'Message text' }
];

const SERVICE_DEFS = [
  { key: 'windowsLoginAutoStart', title: 'Start at Windows sign-in', hint: 'Choose a window or the system tray.' },
  { key: 'p2pPartyServerEnabled', title: 'Friends & Party network sharing', hint: 'Opens the selected LAN port for this session. Choose startup in Friends & Party. Windows Firewall may ask for permission.' },
  { key: 'autoLaunchHwInfo', title: 'Auto-Launch HWiNFO64 Shared Memory on Telemetry Request', hint: 'Automatically starts HWiNFO64 if installed when full motherboard/rail sensors are needed.' },
  { key: 'oledBurnInShield', title: 'OLED 0-Nit Burn-In Idle Shield', hint: 'Dims static desktop pixels after idle timeout. Automatically OFF on LCD/IPS panels.' },
  { key: 'perGameAutoPilotEqHz', title: 'Per-Game Auto-Pilot (EQ, Display Hz & HDR Profiles)', hint: 'Applies per-game audio/refresh rules when a configured game process launches.' },
  { key: 'controllerCouchListener', title: 'XInput Controller Couch Chords & Navigation Listener', hint: 'Enables controller shortcuts (Couch Mouse Mode & Mic Mute chords) across desktop & 10-foot UI.' },
  { key: 'passiveGameSessionTracker', title: 'Passive Game Session & Playtime Ledger', hint: 'Logs game session duration & recent continue items with near-zero CPU overhead.' },
  { key: 'achievementTrophyWatcher', title: 'Live Achievement & Trophy Toast Watcher', hint: 'Watches Steam / Goldberg / local achievement folders for live unlock popups.' },
  { key: 'customAutomationRulesEngine', title: 'Custom IF → THEN Automation Rules Engine', hint: 'Evaluates your custom automation rules below every 3 seconds.' },
  { key: 'startupMetadataAutoEnrich', title: 'Startup Background Metadata & Artwork Enricher', hint: 'Fills missing posters/ratings gently on startup (capped batch size).' },
  { key: 'bootPinUccToIgpu', title: 'Pin UCC UI Process to Power-Saving GPU Adapter', hint: 'Requests Windows power-saving graphics for UCC. Windows and drivers decide the actual adapter.' },
  { key: 'bootAudioSanitizer', title: 'Repair audio settings at sign-in', hint: 'May change Windows audio and Equalizer APO settings at startup.' },
  { key: 'bootAutoHdrConflictGuard', title: 'Auto-HDR vs. Native HDRMod Conflict Guard', hint: 'Changes Windows Auto HDR preferences for games with native HDR mods at sign-in.' },
  { key: 'bootAutoPrewarmCaches', title: 'Auto-Prewarm View & Hardware Caches on Startup', hint: 'Pre-loads Devices, Audio, Updates & Multiplayer caches in background so tab switches open in <15ms. Toggle OFF on ultra-low-RAM laptops.' },
  { key: 'bootRealtekMultiStream', title: 'Owner Rig Realtek Dual-Output Jack Separation', hint: 'Separates front headphone & rear speaker streams on Realtek alc codecs (opt-in on friend PCs).' }
];

// Local editable clones synced from store.customization
const profileForm = reactive({
  householdMode: 'couple',
  primaryUserName: 'Player 1',
  partnerUserName: 'Partner',
  defaultUiLang: '',
  preferredAudioLang: 'en',
  preferredSubtitleLang: 'en',
  steamStoreCountry: 'us',
  deskDisplayMatch: '',
  couchTvDisplayMatch: '',
  oledFeaturesMode: 'auto'
});

const endpointsForm = reactive({
  qbittorrentUrl: 'http://127.0.0.1:8080',
  qbittorrentUsername: '',
  qbittorrentPassword: '',
  mediaServerEnabled: true,
  mediaServerName: 'Jellyfin',
  mediaServerUrl: 'http://127.0.0.1:8096',
  subtitleProvider: 'opensubtitles',
  openSubtitlesApiKey: '',
  subdlApiKey: '',
  dnsOverHttpsMode: 'auto_fallback',
  gitHubToken: '',
  aiWebSearchProvider: 'duckduckgo',
  searxngBaseUrl: '',
  braveSearchApiKey: ''
});

const servicesForm = reactive({
  bootPinUccToIgpu: false,
  bootRealtekMultiStream: false,
  bootAudioSanitizer: false,
  bootAutoHdrConflictGuard: false,
  bootAutoPrewarmCaches: true,
  startupMetadataAutoEnrich: true,
  windowsLoginAutoStart: false,
  oledBurnInShield: false,
  perGameAutoPilotEqHz: true,
  controllerCouchListener: true,
  p2pPartyServerEnabled: false,
  autoLaunchHwInfo: false,
  passiveGameSessionTracker: true,
  achievementTrophyWatcher: true,
  customAutomationRulesEngine: true,
  couchMouseChord: 'Back+L3',
  couchMicMuteChord: 'Back+R3'
});

const topBarList = ref([]);
const utilityBeltList = ref([]);
const mediaIndexers = ref([]);
const trackersText = ref('');
const customLinks = ref([]);
const customCompanions = ref([]);
const customTweaks = ref([]);
const automationRules = ref([]);

const editingTweak = ref(null);
const tweakOutput = ref('');
const friendPackOpts = reactive({
  includeScenes: true,
  includeTweaks: true,
  includeLinksAndIndexers: true,
  includeAutomationRules: true,
  includePartyInvite: false
});
const exportedPackJson = ref('');
const importPackJson = ref('');
const portableBuildResult = ref(null);
const friendExeForm = reactive({
  friendName: '',
  preferredUiLang: '',
  includeFriendPack: true,
  mintScopedToken: false
});
const friendExeBusy = ref(false);
const friendExeResult = ref(null);
const prowlarrSync = reactive({ kind: 'prowlarr', url: 'http://127.0.0.1:9696', apiKey: '', busy: false });
const dohStatus = ref(null);
const dohBusy = ref(false);

async function loadDohStatus(runProbe = false) {
  dohBusy.value = true;
  try {
    const r = runProbe
      ? await api('/api/network/doh', { mode: endpointsForm.dnsOverHttpsMode || 'auto_fallback', probe: true })
      : await api('/api/network/doh');
    if (r) dohStatus.value = r;
    if (runProbe) notify(r?.message || `DNS-over-HTTPS probe: ${r?.activeProvider || r?.mode || 'OK'}`, r?.ok === false);
  } catch (err) {
    if (runProbe) notify(`DoH probe failed: ${err?.message || err}`, true);
  } finally {
    dohBusy.value = false;
  }
}

async function syncProwlarrOrJackett() {
  if (prowlarrSync.busy) return;
  prowlarrSync.busy = true;
  try {
    const r = await api('/api/wave6/indexers/sync-prowlarr-jackett', {
      kind: prowlarrSync.kind,
      url: prowlarrSync.url.trim(),
      apiKey: prowlarrSync.apiKey.trim()
    });
    if (r?.ok) {
      prowlarrSync.apiKey = '';
      await applyDashResponse(r, r.message || 'Synced Torznab indexers!');
    } else {
      notify(r?.message || 'Could not sync indexers.', true);
    }
  } finally {
    prowlarrSync.busy = false;
  }
}

function normHue(h, fb = 'cyan') {
  const v = String(h || '').trim().toLowerCase();
  if (!v) return fb;
  if (v === 'sky') return 'cyan';
  if (v === 'violet') return 'purple';
  if (v === 'crimson') return 'rose';
  return v;
}

function syncFromStore(dash) {
  const s = dash?.state;
  if (!s) return;
  if (s.profile) Object.assign(profileForm, s.profile);
  if (s.endpoints) Object.assign(endpointsForm, s.endpoints);
  if (s.services) Object.assign(servicesForm, s.services);
  topBarList.value = JSON.parse(JSON.stringify(s.topBarButtons || [])).map(b => ({ ...b, hue: normHue(b.hue, 'cyan') }));
  utilityBeltList.value = JSON.parse(JSON.stringify(s.utilityBeltButtons || [])).map(b => ({ ...b, hue: normHue(b.hue, 'cyan') }));
  mediaIndexers.value = JSON.parse(JSON.stringify(s.mediaIndexers || []));
  trackersText.value = (s.customTrackers || []).join('\n');
  customLinks.value = JSON.parse(JSON.stringify(s.customLinks || [])).map(l => ({ ...l, hue: normHue(l.hue, 'cyan') }));
  customCompanions.value = JSON.parse(JSON.stringify(s.customCompanions || []));
  customTweaks.value = JSON.parse(JSON.stringify(s.customTweaks || [])).map(t => ({ ...t, hue: normHue(t.hue, 'lime') }));
  automationRules.value = JSON.parse(JSON.stringify(s.automationRules || []));
}

onMounted(async () => {
  if (!store.customization) await loadCustomization();
  syncFromStore(store.customization);
  loadDohStatus(false);
});

watch(() => store.customization, (val) => {
  if (val) syncFromStore(val);
});

async function applyDashResponse(r, msgFallback = 'Saved!') {
  if (r?.dashboard) {
    store.customization = r.dashboard;
    syncFromStore(r.dashboard);
  } else {
    await loadCustomization();
  }
  notify(r?.message || msgFallback, !r?.ok);
  loadDashboard(true).catch(() => {});
}

async function saveProfileAndEndpoints() {
  busy.value = true;
  try {
    const r = await api('/api/customization/profile-endpoints', {
      profile: { ...profileForm },
      endpoints: { ...endpointsForm }
    });
    await applyDashResponse(r, 'Saved Profile & External Endpoints!');
  } finally {
    busy.value = false;
  }
}

function addQuickBtn(placement) {
  const item = {
    id: 'btn_' + Math.random().toString(36).slice(2, 9),
    label: placement === 'topbar' ? 'Custom' : 'New Quick Launcher',
    hue: 'cyan',
    icon: 'zap',
    visible: true,
    placement,
    actionType: 'tab',
    actionPayload: 'tab-games',
    tooltip: 'Custom quick action'
  };
  if (placement === 'topbar') topBarList.value.push(item);
  else utilityBeltList.value.push(item);
}

function moveItem(arr, idx, dir) {
  const next = idx + dir;
  if (next < 0 || next >= arr.length) return;
  const copy = [...arr];
  const [picked] = copy.splice(idx, 1);
  copy.splice(next, 0, picked);
  arr.splice(0, arr.length, ...copy);
}

async function saveButtons(resetScope = '') {
  busy.value = true;
  try {
    const payload = resetScope
      ? (resetScope === 'all' ? { resetDefaults: true } : { resetScope })
      : { topBarButtons: topBarList.value, utilityBeltButtons: utilityBeltList.value };
    const r = await api('/api/customization/buttons', payload);
    await applyDashResponse(r, 'Saved Quick Buttons & Utility Belt!');
  } finally {
    busy.value = false;
  }
}

function setAllButtonsVisibility(list, visible) {
  for (const b of list) b.visible = !!visible;
  notify(`${visible ? 'Showing' : 'Hiding'} all ${list.length} button(s) — click Save All Buttons to apply.`);
}

function setAllEnabledFlag(list, enabled) {
  for (const it of list) it.enabled = !!enabled;
}

async function runAllTweaks(mode) {
  const targets = mode === 'undo'
    ? customTweaks.value.filter(t => t.isApplied)
    : customTweaks.value.filter(t => t.enabled !== false);
  if (!targets.length) { notify(`No ${mode === 'undo' ? 'applied' : 'enabled'} custom optimizations found.`); return; }
  if (mode !== 'check' && !(await askConfirm(`Run '${mode.toUpperCase()}' across ${targets.length} custom optimization(s)?`, `Confirm Batch ${mode.toUpperCase()}`))) return;
  busy.value = true;
  const lines = [];
  try {
    for (const twk of targets) {
      const r = await api('/api/customization/tweaks/run', { id: twk.id, mode });
      lines.push(`[${twk.title}] ${r?.output || r?.message || 'Done'}`);
    }
    tweakOutput.value = lines.join('\n');
    await loadCustomization();
    notify(`Executed '${mode.toUpperCase()}' on ${targets.length} custom optimization(s)!`);
  } finally {
    busy.value = false;
  }
}

async function applyServicesPreset(preset) {
  const background = ['passiveGameSessionTracker','achievementTrophyWatcher','startupMetadataAutoEnrich',
    'controllerCouchListener','bootAutoPrewarmCaches'];
  const desired = key => preset === 'safe_all' || (preset === 'minimal' && key === 'passiveGameSessionTracker');
  const changed = SERVICE_DEFS.filter(sv => background.includes(sv.key) && servicesForm[sv.key] !== desired(sv.key));
  if (!changed.length) { notify('These background settings are already active.'); return; }
  const lines=changed.map(sv => (desired(sv.key)?'On · ':'Off · ')+sv.title).join('\n');
  if (!(await askConfirm(lines,'Apply background settings?'))) return;
  await saveServicesMatrix(Object.fromEntries(changed.map(sv=>[sv.key,desired(sv.key)])));
}

async function toggleAllRules(enabled) {
  for (const rl of automationRules.value) {
    rl.enabled = !!enabled;
    await api('/api/customization/rules/save', rl);
  }
  await loadCustomization();
  notify(`${enabled ? 'Enabled' : 'Paused'} all ${automationRules.value.length} automation rule(s)!`);
}

async function testAllEnabledRules() {
  const active = automationRules.value.filter(r => r.enabled);
  if (!active.length) { notify('No enabled automation rules to test.'); return; }
  for (const rl of active) {
    await api('/api/customization/rules/save', rl);
    await api('/api/customization/rules/test', { id: rl.id });
  }
  notify(`Tested ${active.length} enabled automation rule(s)!`);
  await loadCustomization();
}

function addDossierLink() {
  customLinks.value.push({
    id: 'lnk_' + Math.random().toString(36).slice(2, 9),
    label: 'ProtonDB',
    hue: 'cyan',
    scope: 'game',
    urlTemplate: 'https://www.protondb.com/search?q={q}',
    enabled: true
  });
}

function addMediaIndexer() {
  mediaIndexers.value.push({
    id: 'idx_' + Math.random().toString(36).slice(2, 9),
    name: 'Prowlarr / Torznab Feed',
    domain: 'both',
    kind: 'torznab',
    url: 'http://127.0.0.1:9696/1/api',
    apiKey: '',
    enabled: true,
    builtIn: false
  });
}

function addCustomCompanion() {
  customCompanions.value.push({
    id: 'cmp_' + Math.random().toString(36).slice(2, 9),
    name: 'Sunshine Game Stream',
    category: 'CUSTOM',
    description: 'Low-latency Moonlight/Sunshine host',
    wingetId: 'LizardByte.Sunshine',
    downloadUrl: 'https://app.lizardbyte.dev/Sunshine/',
    exePath: '',
    enabled: true
  });
}

async function saveAllLinksAndIndexers() {
  busy.value = true;
  try {
    await api('/api/customization/profile-endpoints', { endpoints: { ...endpointsForm } });
    const trackers = trackersText.value.split(/\r?\n/).map(s => s.trim()).filter(Boolean);
    const r = await api('/api/customization/links-indexers', {
      mediaIndexers: mediaIndexers.value,
      customTrackers: trackers,
      customLinks: customLinks.value,
      customCompanions: customCompanions.value
    });
    await applyDashResponse(r, 'Saved Links, Indexers, Trackers & Companions!');
  } finally {
    busy.value = false;
  }
}

function openNewTweak(template = '') {
  if (template === 'fso') {
    editingTweak.value = {
      id: '',
      title: 'Global Windows GameDVR & Background Capture Off',
      category: 'OS & Latency',
      hue: 'lime',
      description: 'Disables legacy Windows GameDVR background frame hook while keeping Game Mode active.',
      requiresAdmin: false,
      enabled: true,
      checkScript: '$v = (Get-ItemProperty -Path "HKCU:\\System\\GameConfigStore" -Name GameDVR_Enabled -ErrorAction SilentlyContinue).GameDVR_Enabled; Write-Output "Current GameDVR_Enabled = $v (Target: 0)"',
      applyScript: 'Set-ItemProperty -Path "HKCU:\\System\\GameConfigStore" -Name GameDVR_Enabled -Value 0 -Type DWord; Set-ItemProperty -Path "HKCU:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\GameDVR" -Name AppCaptureEnabled -Value 0 -Type DWord; Write-Output "Disabled Windows GameDVR background hook."',
      undoScript: 'Set-ItemProperty -Path "HKCU:\\System\\GameConfigStore" -Name GameDVR_Enabled -Value 1 -Type DWord; Write-Output "Restored default Windows GameDVR state."'
    };
    return;
  }
  editingTweak.value = {
    id: '',
    title: '',
    category: 'Custom OS / Game Fix',
    hue: 'lime',
    description: '',
    requiresAdmin: false,
    enabled: true,
    checkScript: 'Write-Output "Preview check: ready to apply"',
    applyScript: '',
    undoScript: ''
  };
}

async function saveTweakForm() {
  if (!editingTweak.value?.title?.trim()) {
    notify('Please enter an optimization title.', true);
    return;
  }
  busy.value = true;
  try {
    const r = await api('/api/customization/tweaks/save', editingTweak.value);
    editingTweak.value = null;
    await applyDashResponse(r, 'Saved custom optimization!');
  } finally {
    busy.value = false;
  }
}

async function runTweakMode(twk, mode) {
  busy.value = true;
  try {
    const r = await api('/api/customization/tweaks/run', { id: twk.id, mode });
    tweakOutput.value = `[${twk.title} • ${mode.toUpperCase()}] ${r?.output || r?.message || ''}`;
    await applyDashResponse(r, r?.output || `Ran ${mode}`);
  } finally {
    busy.value = false;
  }
}

async function deleteTweak(twk) {
  const r = await api('/api/customization/tweaks/delete', { id: twk.id });
  await applyDashResponse(r, 'Deleted custom optimization.');
}

async function resetUnownedPowerPreference() {
  const prompt = 'Windows has a power-saving graphics preference for this UCC installation. It may have been set by you or by an earlier release. Clear just that entry and let Windows select the GPU on the next launch? You can choose Power saving again in Windows Graphics settings.';
  if (!(await askConfirm(prompt, 'Clear this UCC graphics preference?'))) return;
  await saveServicesMatrix({ resetUnownedPowerPreference: true });
}

async function saveServiceField(key, value) {
  const r = await api('/api/customization/services-matrix', { [key]: value });
  await applyDashResponse(r, 'Updated Background Service setting live!');
}

async function saveServicesMatrix(changes) {
  busy.value = true;
  try {
    const r = await api('/api/customization/services-matrix', changes);
    await applyDashResponse(r, 'Saved Background Services & Boot Matrix!');
  } finally {
    busy.value = false;
  }
}

function addAutomationRule() {
  automationRules.value.push({
    id: 'rul_' + Math.random().toString(36).slice(2, 9),
    name: 'Quiet GPU After 23:00',
    enabled: true,
    triggerType: 'time_of_day',
    triggerValue: '23:00',
    actionType: 'set_gpu_profile',
    actionValue: 'Quiet',
    cooldownSec: 60,
    lastTriggeredIso: ''
  });
}

async function saveRule(rule) {
  const r = await api('/api/customization/rules/save', rule);
  await applyDashResponse(r, `Saved rule '${rule.name}'!`);
}

async function testRule(rule) {
  await api('/api/customization/rules/save', rule);
  const r = await api('/api/customization/rules/test', { id: rule.id });
  notify(r?.message || 'Rule tested.', !r?.ok);
  await loadCustomization();
}

async function deleteRule(rule) {
  const r = await api('/api/customization/rules/delete', { id: rule.id });
  await applyDashResponse(r, 'Deleted automation rule.');
}

async function exportSelectivePack() {
  const r = await api('/api/customization/friend-pack/export', { ...friendPackOpts });
  if (r?.ok) {
    exportedPackJson.value = JSON.stringify(r.pack, null, 2);
    try { await navigator.clipboard.writeText(exportedPackJson.value); } catch {}
    notify('Exported clean Selective Friend Pack JSON (copied to clipboard — zero private paths or API keys)!');
  } else {
    notify(r?.message || 'Export failed', true);
  }
}

async function importSelectivePack() {
  if (!importPackJson.value.trim()) {
    notify('Paste a Friend Pack JSON first.', true);
    return;
  }
  try {
    const parsed = JSON.parse(importPackJson.value);
    const r = await api('/api/customization/friend-pack/import', parsed);
    await loadOccasions();
    await applyDashResponse(r, 'Imported Friend Pack!');
    importPackJson.value = '';
  } catch (err) {
    notify(`Invalid Friend Pack JSON: ${err?.message || err}`, true);
  }
}

async function buildCleanFriendZip() {
  busy.value = true;
  notify('Packaging clean portable Friend .ZIP (zero personal data, logs, or API keys)...');
  try {
    const r = await api('/api/customization/portable-zip/build', {});
    portableBuildResult.value = r;
    notify(r?.message || 'Clean portable Friend .ZIP ready!', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function buildAllInOneFriendExe() {
  if (friendExeBusy.value || busy.value) return;
  friendExeBusy.value = true;
  busy.value = true;
  const targetName = friendExeForm.friendName.trim();
  notify(targetName
    ? `Building 1-File All-in-One Friend .EXE for ${targetName} (zero personal history, pre-configured room & pack)...`
    : 'Building 1-File All-in-One Friend .EXE (zero personal history, pre-configured room & pack)...');
  try {
    const r = await api('/api/customization/portable-exe/build', {
      friendName: targetName,
      preferredUiLang: friendExeForm.preferredUiLang,
      includeFriendPack: !!friendExeForm.includeFriendPack,
      mintScopedToken: !!friendExeForm.mintScopedToken
    });
    friendExeResult.value = r;
    notify(r?.message || '1-File All-in-One Friend .EXE ready!', !r?.ok);
  } catch (err) {
    notify(`Friend .EXE build failed: ${err?.message || err}`, true);
  } finally {
    friendExeBusy.value = false;
    busy.value = false;
  }
}

const oledStatusText = computed(() => {
  const det = store.customization?.detectedOledPanel;
  const act = store.customization?.oledUiActive;
  return `Hardware Auto-Detect: ${det ? 'OLED Panel Detected' : 'LCD / Non-OLED Panel'} • Effective UI: ${act ? 'OLED Controls Visible' : 'OLED-Only Controls Hidden'}`;
});
</script>

<template>
  <section class="view-pane">
    <div v-if="!props.forcedSection" class="section-header">
      <div>
        <h1 class="section-title">Customization, Links, Tweaks &amp; Automation Studio</h1>
        <p class="section-desc">
          Configure household names, regional defaults, TopBar &amp; Home buttons, custom dossier links, Torznab/media indexers, Reversible PowerShell optimizations, all 14 background services, IF → THEN rules, and 1-click clean Friend <code>.ZIP</code> builds.
        </p>
      </div>
      <div class="btn-row">
        <button class="btn btn-sm btn-pink" :class="subTab === 'profile' ? 'tab-active' : 'tab-idle'" title="Household names, regional languages, and OLED/display roles" @click="subTab = 'profile'">
          <BreezeIcon name="users" :size="13" /> Household, Locale &amp; Displays
        </button>
        <button class="btn btn-sm btn-cyan" :class="subTab === 'buttons' ? 'tab-active' : 'tab-idle'" title="Customize TopBar buttons and Home Utility Belt launchers" @click="subTab = 'buttons'">
          <BreezeIcon name="sliders" :size="13" /> TopBar &amp; Home Buttons
        </button>
        <button class="btn btn-sm btn-indigo" :class="subTab === 'links' ? 'tab-active' : 'tab-idle'" title="Configure dossier links, Torznab/YTS/EZTV indexers, qBittorrent, Jellyfin, and companions" @click="subTab = 'links'">
          <BreezeIcon name="link" :size="13" /> Links, Indexers &amp; Endpoints
        </button>
        <button class="btn btn-sm btn-lime" :class="subTab === 'tweaks' ? 'tab-active' : 'tab-idle'" title="Author and run reversible PowerShell/Registry optimizations with -WhatIf and 1-Click Undo" @click="subTab = 'tweaks'">
          <BreezeIcon name="zap" :size="13" /> Custom Optimizations ({{ customTweaks.length }})
        </button>
        <button class="btn btn-sm btn-purple" :class="subTab === 'rules' ? 'tab-active' : 'tab-idle'" title="Control all 14 background services, IF -> THEN rules, Friend Packs, and Clean Portable ZIP builds" @click="subTab = 'rules'">
          <BreezeIcon name="activity" :size="13" /> 14 Services, Rules &amp; Friend ZIP
        </button>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- 1. HOUSEHOLD, LOCALE & DISPLAY ROLES                                -->
    <!-- =================================================================== -->
    <div v-if="subTab === 'profile'" class="grid-2">
      <div class="card accent-pink">
        <div class="card-title">
          <span>Household Mode &amp; Player Naming</span>
          <span class="badge badge-pink">{{ profileForm.householdMode === 'solo' ? 'Solo Rig' : 'Partner / 2-Player' }}</span>
        </div>
        <div class="card-sub">Adapts Movie/TV diaries, Co-Op Lounge, Taste match pills, and 10-Foot Console labels across the entire app.</div>

        <div class="field-grid">
          <label class="field-lbl">
            <span>Household Experience Mode</span>
            <select class="select" v-model="profileForm.householdMode">
              <option value="solo">Solo Rig (Single Player / Personal Diary)</option>
              <option value="couple">Partner / 2-Player Co-Op &amp; Shared Cinema</option>
            </select>
          </label>
          <label class="field-lbl">
            <span>Primary Player / Host Name</span>
            <input class="input" v-model="profileForm.primaryUserName" placeholder="e.g. Alex or Husband" />
          </label>
          <label v-if="profileForm.householdMode === 'couple'" class="field-lbl">
            <span>Partner / Player 2 Name</span>
            <input class="input" v-model="profileForm.partnerUserName" placeholder="e.g. Sam, Wife, or P2" />
          </label>
        </div>

        <div class="card-title" style="margin-top:14px;">
          <span>Regional Language &amp; Store Currency Defaults</span>
          <span class="badge badge-cyan">{{ profileForm.steamStoreCountry.toUpperCase() }}</span>
        </div>
        <div class="field-grid">
          <label class="field-lbl">
            <span>Preferred Audio Track Language</span>
            <select class="select" v-model="profileForm.preferredAudioLang">
              <option value="en">English (EN)</option>
              <option value="de">Deutsch / German (DE)</option>
              <option value="tr">Türkçe / Turkish (TR)</option>
              <option value="fr">Français (FR)</option>
              <option value="es">Español (ES)</option>
              <option value="it">Italiano (IT)</option>
              <option value="ja">Japanese (JA)</option>
              <option value="ko">Korean (KO)</option>
            </select>
          </label>
          <label class="field-lbl">
            <span>Preferred Subtitle Language</span>
            <select class="select" v-model="profileForm.preferredSubtitleLang">
              <option value="en">English (EN)</option>
              <option value="de">Deutsch / German (DE)</option>
              <option value="tr">Türkçe / Turkish (TR)</option>
              <option value="fr">Français (FR)</option>
              <option value="es">Español (ES)</option>
              <option value="it">Italiano (IT)</option>
              <option value="ja">Japanese (JA)</option>
            </select>
          </label>
          <label class="field-lbl">
            <span>Steam Store Deals Region (?cc=)</span>
            <select class="select" v-model="profileForm.steamStoreCountry">
              <option value="de">Germany / Euro (DE • €)</option>
              <option value="us">United States (US • $)</option>
              <option value="gb">United Kingdom (GB • £)</option>
              <option value="tr">Türkiye / MENA (TR)</option>
              <option value="fr">France / Euro (FR • €)</option>
              <option value="pl">Poland (PL • zł)</option>
              <option value="ca">Canada (CA • C$)</option>
              <option value="au">Australia (AU • A$)</option>
              <option value="jp">Japan (JP • ¥)</option>
            </select>
          </label>
        </div>

        <div class="btn-row" style="margin-top:14px;">
          <button class="btn btn-emerald" :disabled="busy" @click="saveProfileAndEndpoints">Save Profile &amp; Regional Defaults</button>
        </div>
      </div>

      <div class="card accent-gold">
        <div class="card-title">
          <span>Display Role Mapping &amp; Adaptive OLED Hardware Mode</span>
          <span class="badge" :class="store.customization?.oledUiActive ? 'badge-gold' : 'badge-cyan'">
            {{ store.customization?.oledUiActive ? 'OLED Mode' : 'LCD / Standard' }}
          </span>
        </div>
        <div class="card-sub">{{ oledStatusText }}</div>

        <div class="field-grid">
          <label class="field-lbl">
            <span>OLED-Specific Controls &amp; Burn-In Shield Visibility</span>
            <select class="select" v-model="profileForm.oledFeaturesMode">
              <option value="auto">Auto-Detect EDID / Panel Name (Recommended)</option>
              <option value="enabled">Always Show OLED &amp; Vendor VCP Controls</option>
              <option value="disabled">Hide OLED-Only Controls (LCD / IPS / Mini-LED PC)</option>
            </select>
          </label>
          <label class="field-lbl">
            <span>Desk Primary Monitor Name Filter (Optional)</span>
            <input class="input" v-model="profileForm.deskDisplayMatch" placeholder="Auto-detected primary display (or e.g. XG32 / Odyssey)" />
          </label>
          <label class="field-lbl">
            <span>Couch / Secondary TV Name Filter (Optional)</span>
            <input class="input" v-model="profileForm.couchTvDisplayMatch" placeholder="Auto-detected secondary TV (or e.g. LG TV / Bravia)" />
          </label>
        </div>

        <div class="explain-box" style="margin-top:12px;">
          <strong class="rec">Friend PC Portability:</strong> On any friend's LCD or laptop PC, <code>Auto-Detect</code> automatically keeps OLED Burn-In Shield OFF and hides ASUS/LG-specific OLED hardware panels unless they plug in an OLED display or switch this dropdown to <code>Always Show</code>.
        </div>

        <div class="btn-row" style="margin-top:14px;">
          <button class="btn btn-emerald" :disabled="busy" @click="saveProfileAndEndpoints">Save Display &amp; OLED Preferences</button>
          <button class="btn btn-cyan" @click="navigateToFeature({ tab: 'tab-overview' })">Edit Entertainment Scenes on Home →</button>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- 2. TOPBAR & HOME UTILITY BELT BUTTON STUDIO                         -->
    <!-- =================================================================== -->
    <div v-else-if="subTab === 'buttons'">
      <div class="card accent-cyan" style="margin-bottom:14px;">
        <div class="card-title">
          <span>TopBar Quick-Action Buttons Studio</span>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-cyan" @click="addQuickBtn('topbar')">+ Add TopBar Button</button>
            <button class="btn btn-sm btn-teal" @click="setAllButtonsVisibility(topBarList, true)">Show All</button>
            <button class="btn btn-sm btn-indigo" @click="setAllButtonsVisibility(topBarList, false)">Hide All</button>
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="saveButtons('')">Save All Buttons</button>
            <button class="btn btn-sm btn-amber" :disabled="busy" @click="saveButtons('topbar')">Reset TopBar</button>
            <button class="btn btn-sm btn-rose" :disabled="busy" @click="saveButtons('all')">Reset Both</button>
          </div>
        </div>
        <div class="card-sub">Rename, recolor (11-Hue), reorder, hide, or add your own TopBar quick actions (launch any tab, scene, URL, <code>.exe</code>, or PowerShell script).</div>

        <div class="studio-list">
          <div v-for="(b, idx) in topBarList" :key="b.id" class="studio-row">
            <label class="switch" title="Show or hide button">
              <input type="checkbox" v-model="b.visible" />
              <span class="slider-tog"></span>
            </label>
            <input class="input" style="max-width:130px;" v-model="b.label" placeholder="Label" />
            <input class="input" style="max-width:95px;" v-model="b.icon" placeholder="Icon (e.g. zap)" title="BreezeIcon name (e.g. zap, download, tv, gamepad)" />
            <select class="select" style="max-width:145px;" v-model="b.hue">
              <option v-for="h in HUE_OPTIONS" :key="h.id" :value="h.id">{{ h.label }}</option>
            </select>
            <select class="select" style="max-width:180px;" v-model="b.actionType">
              <option v-for="a in ACTION_TYPES" :key="a.id" :value="a.id">{{ a.label }}</option>
            </select>
            <input class="input" style="flex:1;min-width:135px;" v-model="b.actionPayload" placeholder="Target tab / scene / URL / path" />
            <input class="input" style="max-width:155px;" v-model="b.tooltip" placeholder="Hover tooltip" />
            <div class="btn-row">
              <button class="btn btn-sm btn-cyan" title="Move TopBar Button Left / Up" @click="moveItem(topBarList, idx, -1)"><BreezeIcon name="arrow-up" :size="12" /></button>
              <button class="btn btn-sm btn-cyan" title="Move TopBar Button Right / Down" @click="moveItem(topBarList, idx, 1)"><BreezeIcon name="arrow-down" :size="12" /></button>
              <button class="btn btn-sm" :class="`btn-${b.hue || 'cyan'}`" title="Test this TopBar button action right now" @click="executeCustomQuickButton(b)">Test</button>
              <button class="btn btn-sm btn-rose" title="Remove this TopBar button" @click="topBarList.splice(idx, 1)">Remove</button>
            </div>
          </div>
        </div>
      </div>

      <div class="card accent-emerald">
        <div class="card-title">
          <span>Home Utility Belt Quick Launchers Studio</span>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-emerald" @click="addQuickBtn('utility')">+ Add Utility Belt Button</button>
            <button class="btn btn-sm btn-teal" @click="setAllButtonsVisibility(utilityBeltList, true)">Show All</button>
            <button class="btn btn-sm btn-indigo" @click="setAllButtonsVisibility(utilityBeltList, false)">Hide All</button>
            <button class="btn btn-sm btn-amber" :disabled="busy" @click="saveButtons('utility')">Reset Utility Belt</button>
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="saveButtons('')">Save All Buttons</button>
          </div>
        </div>
        <div class="card-sub">Every button on the Home &amp; Scenes "Built-In Utility Belt" card is 100% customizable — add your favorite launchers, tools, websites, or scripts.</div>

        <div class="studio-list">
          <div v-for="(b, idx) in utilityBeltList" :key="b.id" class="studio-row">
            <label class="switch" title="Show or hide button">
              <input type="checkbox" v-model="b.visible" />
              <span class="slider-tog"></span>
            </label>
            <input class="input" style="max-width:165px;" v-model="b.label" placeholder="Button Label" />
            <input class="input" style="max-width:95px;" v-model="b.icon" placeholder="Icon (e.g. zap)" title="BreezeIcon name" />
            <select class="select" style="max-width:145px;" v-model="b.hue">
              <option v-for="h in HUE_OPTIONS" :key="h.id" :value="h.id">{{ h.label }}</option>
            </select>
            <select class="select" style="max-width:180px;" v-model="b.actionType">
              <option v-for="a in ACTION_TYPES" :key="a.id" :value="a.id">{{ a.label }}</option>
            </select>
            <input class="input" style="flex:1;min-width:135px;" v-model="b.actionPayload" placeholder="Tool key / tab / URL / exe / script" />
            <input class="input" style="max-width:155px;" v-model="b.tooltip" placeholder="Hover tooltip" />
            <div class="btn-row">
              <button class="btn btn-sm btn-cyan" title="Move Utility Belt Button Up" @click="moveItem(utilityBeltList, idx, -1)"><BreezeIcon name="arrow-up" :size="12" /></button>
              <button class="btn btn-sm btn-cyan" title="Move Utility Belt Button Down" @click="moveItem(utilityBeltList, idx, 1)"><BreezeIcon name="arrow-down" :size="12" /></button>
              <button class="btn btn-sm" :class="`btn-${b.hue || 'cyan'}`" title="Test this Utility Belt launcher right now" @click="executeCustomQuickButton(b)">Test</button>
              <button class="btn btn-sm btn-rose" title="Remove this Utility Belt button" @click="utilityBeltList.splice(idx, 1)">Remove</button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- 3. UNIVERSAL LINKS, INDEXERS & EXTERNAL SERVICES                    -->
    <!-- =================================================================== -->
    <div v-else-if="subTab === 'links'">
      <div class="grid-2">
        <div class="card accent-cyan">
          <div class="card-title">
            <span>External Service Endpoints &amp; AI Web Search Engine</span>
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="saveAllLinksAndIndexers">Save All</button>
          </div>
          <div class="field-grid">
            <label class="field-lbl">
              <span>qBittorrent WebUI URL</span>
              <input class="input" v-model="endpointsForm.qbittorrentUrl" placeholder="http://127.0.0.1:8080" />
            </label>
            <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;">
              <label class="field-lbl">
                <span>qBittorrent Username (Optional)</span>
                <input class="input" v-model="endpointsForm.qbittorrentUsername" placeholder="admin" />
              </label>
              <label class="field-lbl">
                <span>qBittorrent Password (Optional)</span>
                <input class="input" type="password" v-model="endpointsForm.qbittorrentPassword" placeholder="Optional" />
              </label>
            </div>
            <div style="display:grid;grid-template-columns:130px 1fr;gap:8px;">
              <label class="field-lbl">
                <span>Media Server Name</span>
                <input class="input" v-model="endpointsForm.mediaServerName" placeholder="Jellyfin / Plex" />
              </label>
              <label class="field-lbl">
                <span>Media Server Web URL</span>
                <input class="input" v-model="endpointsForm.mediaServerUrl" placeholder="http://127.0.0.1:8096" />
              </label>
            </div>
            <label class="setting-row" style="padding:6px 0;">
              <span class="setting-label">Show Media Server Launch Button in Movies &amp; TV</span>
              <input type="checkbox" v-model="endpointsForm.mediaServerEnabled" />
            </label>
            <label class="field-lbl">
              <span>AI Copilot Live Web Search Engine</span>
              <select class="select" v-model="endpointsForm.aiWebSearchProvider">
                <option value="duckduckgo">DuckDuckGo + Wikipedia Fallback (Zero Key)</option>
                <option value="searxng">Self-Hosted / Public SearXNG JSON Instance</option>
                <option value="brave">Brave Search API (High-Precision JSON)</option>
                <option value="wikipedia">Wikipedia Technical Encyclopedia Only</option>
              </select>
            </label>
            <label v-if="endpointsForm.aiWebSearchProvider === 'searxng'" class="field-lbl">
              <span>SearXNG Instance Base URL</span>
              <input class="input" v-model="endpointsForm.searxngBaseUrl" placeholder="https://searx.example.org" />
            </label>
            <label v-if="endpointsForm.aiWebSearchProvider === 'brave'" class="field-lbl">
              <span>Brave Search API Token</span>
              <input class="input" type="password" v-model="endpointsForm.braveSearchApiKey" placeholder="BSA..." />
            </label>
            <label class="field-lbl">
              <span>Primary Subtitle Search Provider</span>
              <select class="select" v-model="endpointsForm.subtitleProvider">
                <option value="opensubtitles">OpenSubtitles v1 First (+ SubDL &amp; Podnapisi Fallback)</option>
                <option value="subdl">SubDL REST First (+ OpenSubtitles &amp; Podnapisi Fallback)</option>
              </select>
            </label>
            <label class="field-lbl">
              <span>OpenSubtitles v1 API Key (Optional — Zero-Key + Podnapisi Fallback Active)</span>
              <input class="input" type="password" v-model="endpointsForm.openSubtitlesApiKey" placeholder="Optional OpenSubtitles v1 API key" />
            </label>
            <label class="field-lbl">
              <span>SubDL REST API Key (Optional — Direct .SRT ZIP Extraction)</span>
              <input class="input" type="password" v-model="endpointsForm.subdlApiKey" placeholder="Optional SubDL API key (api.subdl.com)" />
            </label>
            <label class="field-lbl">
              <span style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
                <span>ISP / CUII DNS-over-HTTPS (DoH) Resolver Mode</span>
                <span style="display:inline-flex;align-items:center;gap:5px;">
                  <span v-if="dohStatus" class="badge" :class="dohStatus.ok !== false ? 'badge-emerald' : 'badge-amber'">
                    DoH: {{ dohStatus.activeProvider || dohStatus.provider || dohStatus.mode || endpointsForm.dnsOverHttpsMode }}
                    <template v-if="dohStatus.latencyMs > 0"> ({{ dohStatus.latencyMs }}ms)</template>
                  </span>
                  <button type="button" class="btn btn-sm btn-cyan" style="padding:1px 7px;font-size:10.5px;" :disabled="dohBusy" @click="loadDohStatus(true)">
                    {{ dohBusy ? 'Probing…' : 'Probe DoH' }}
                  </button>
                </span>
              </span>
              <select class="select" v-model="endpointsForm.dnsOverHttpsMode">
                <option value="auto_fallback">Auto-Fallback to Cloudflare 1.1.1.1 + Quad9 9.9.9.9 (Recommended)</option>
                <option value="always_doh">Always Use Encrypted DoH (1.1.1.1 / 9.9.9.9)</option>
                <option value="system_dns_only">System OS DNS Only (Disable DoH)</option>
              </select>
            </label>
            <label class="field-lbl">
              <span>GitHub Personal Token (Optional — Raises Limit from ETag/60 to 5,000 req/hr)</span>
              <input class="input" type="password" v-model="endpointsForm.gitHubToken" placeholder="Optional github_pat_... or ghp_..." />
            </label>
          </div>
          <div class="btn-row" style="margin-top:12px;">
            <button class="btn btn-sm btn-lime" @click="navigateToFeature({ tab: 'tab-games', subTab: 'saves' })">Manage Hydra JSON Game Feeds →</button>
            <button class="btn btn-sm btn-indigo" @click="navigateToFeature({ tab: 'tab-setup', subTab: 'connections' })">Manage SteamGridDB / TMDB / IGDB Keys →</button>
          </div>
        </div>

        <div class="card accent-indigo">
          <div class="card-title">
            <span>Per-Dossier Custom Action Links (Games, Movies &amp; TV)</span>
            <div class="btn-row">
              <button class="btn btn-sm btn-emerald" @click="setAllEnabledFlag(customLinks, true)">Enable All</button>
              <button class="btn btn-sm btn-amber" @click="setAllEnabledFlag(customLinks, false)">Disable All</button>
              <button class="btn btn-sm btn-indigo" @click="addDossierLink">+ Add Link</button>
            </div>
          </div>
          <div class="card-sub">
            Rendered directly inside Game, Movie &amp; TV dossiers. Placeholders: <code>{q}</code> (URL-encoded title), <code>{title}</code>, <code>{steamAppId}</code>, <code>{imdbId}</code>, <code>{year}</code>.
          </div>
          <div class="studio-list">
            <div v-for="(lnk, idx) in customLinks" :key="lnk.id" class="studio-row">
              <input type="checkbox" v-model="lnk.enabled" title="Enable link" />
              <select class="select" style="max-width:98px;" v-model="lnk.scope">
                <option value="game">Game</option>
                <option value="film">Movie</option>
                <option value="tv">TV Show</option>
                <option value="music">Music</option>
                <option value="global">All</option>
              </select>
              <input class="input" style="max-width:125px;" v-model="lnk.label" placeholder="Label" />
              <select class="select" style="max-width:110px;" v-model="lnk.hue">
                <option v-for="h in HUE_OPTIONS" :key="h.id" :value="h.id">{{ h.id }}</option>
              </select>
              <input class="input" style="flex:1;min-width:150px;" v-model="lnk.urlTemplate" placeholder="https://...?q={q}" />
              <button class="btn btn-sm btn-rose" title="Delete custom dossier link" @click="customLinks.splice(idx, 1)"><BreezeIcon name="x" :size="12" /></button>
            </div>
          </div>
          <div class="btn-row" style="margin-top:12px;">
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="saveAllLinksAndIndexers">Save Custom Dossier Links</button>
          </div>
        </div>
      </div>

      <div class="grid-2" style="margin-top:14px;">
        <div class="card accent-gold">
          <div class="card-title">
            <span>Movie &amp; TV Discovery Indexers (YTS / EZTV / Torznab / Prowlarr)</span>
            <div class="btn-row">
              <button class="btn btn-sm btn-emerald" @click="setAllEnabledFlag(mediaIndexers, true)">Enable All</button>
              <button class="btn btn-sm btn-amber" @click="setAllEnabledFlag(mediaIndexers, false)">Disable All</button>
              <button class="btn btn-sm btn-gold" @click="addMediaIndexer">+ Add Torznab / RSS</button>
            </div>
          </div>
          <div class="card-sub">Toggle built-in public APIs ON/OFF, add custom Torznab/RSS feeds, or 1-click import every enabled indexer from Prowlarr or Jackett.</div>
          <div style="margin-bottom:10px;padding:8px 10px;border-radius:8px;background:var(--surface-row);border:1px solid var(--border-subtle);display:flex;gap:6px;flex-wrap:wrap;align-items:center;">
            <select class="select" style="max-width:115px;" v-model="prowlarrSync.kind" @change="prowlarrSync.url = prowlarrSync.kind === 'jackett' ? 'http://127.0.0.1:9117' : 'http://127.0.0.1:9696'">
              <option value="prowlarr">Prowlarr</option>
              <option value="jackett">Jackett</option>
            </select>
            <input class="input" style="max-width:185px;" v-model="prowlarrSync.url" placeholder="http://127.0.0.1:9696" />
            <input class="input" style="flex:1;min-width:130px;" type="password" v-model="prowlarrSync.apiKey" :placeholder="`${prowlarrSync.kind === 'jackett' ? 'Jackett' : 'Prowlarr'} API Key`" />
            <button class="btn btn-sm btn-gold" :disabled="prowlarrSync.busy" @click="syncProwlarrOrJackett">
              {{ prowlarrSync.busy ? 'Syncing…' : '1-Click Sync All Enabled Indexers' }}
            </button>
          </div>
          <div class="studio-list">
            <div v-for="(ix, idx) in mediaIndexers" :key="ix.id" class="studio-row">
              <input type="checkbox" v-model="ix.enabled" title="Enable indexer" />
              <input class="input" style="max-width:135px;" v-model="ix.name" placeholder="Indexer Name" />
              <select class="select" style="max-width:86px;" v-model="ix.domain">
                <option value="film">Films</option>
                <option value="tv">TV</option>
                <option value="both">Both</option>
              </select>
              <select class="select" style="max-width:105px;" v-model="ix.kind">
                <option value="torznab">Torznab</option>
                <option value="yts_api">YTS API</option>
                <option value="apibay">APIBay</option>
                <option value="eztv">EZTV</option>
                <option value="custom_rss">Custom RSS</option>
              </select>
              <input class="input" style="flex:1;min-width:130px;" v-model="ix.url" placeholder="https://.../api" />
              <input v-if="ix.kind === 'torznab'" class="input" style="max-width:100px;" type="password" v-model="ix.apiKey" placeholder="API Key" />
              <button class="btn btn-sm btn-rose" title="Delete media indexer" @click="mediaIndexers.splice(idx, 1)"><BreezeIcon name="x" :size="12" /></button>
            </div>
          </div>

          <label class="field-lbl" style="margin-top:12px;">
            <span>Custom BitTorrent Announce Trackers (One URL per line)</span>
            <textarea class="input" rows="3" v-model="trackersText" style="font-family:monospace;font-size:11.5px;"></textarea>
          </label>
          <div class="btn-row" style="margin-top:10px;">
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="saveAllLinksAndIndexers">Save Indexers &amp; Trackers</button>
          </div>
        </div>

        <div class="card accent-teal">
          <div class="card-title">
            <span>Custom Companion Apps (WinGet / Direct URL / Local Exe)</span>
            <button class="btn btn-sm btn-teal" @click="addCustomCompanion">+ Add Companion</button>
          </div>
          <div class="card-sub">Extend the Companion Installer Hub with your team's favorite tools (e.g. Sunshine, Moonlight, Obs Studio, Parsec, Discord).</div>
          <div class="studio-list">
            <div v-for="(cmp, idx) in customCompanions" :key="cmp.id" class="studio-row">
              <input type="checkbox" v-model="cmp.enabled" />
              <input class="input" style="max-width:135px;" v-model="cmp.name" placeholder="App Name" />
              <input class="input" style="max-width:130px;" v-model="cmp.wingetId" placeholder="WinGet ID" />
              <input class="input" style="flex:1;min-width:130px;" v-model="cmp.downloadUrl" placeholder="Website / Download URL" />
              <input class="input" style="max-width:165px;" v-model="cmp.exePath" placeholder="Local .exe path (optional)" />
              <input class="input" style="flex:1;min-width:130px;" v-model="cmp.description" placeholder="Role / description" />
              <button class="btn btn-sm btn-rose" title="Delete custom companion app" @click="customCompanions.splice(idx, 1)"><BreezeIcon name="x" :size="12" /></button>
            </div>
            <div v-if="!customCompanions.length" style="font-size:12px;color:var(--text-muted);padding:8px 0;">
              No custom companions added yet — click <strong>+ Add Companion</strong> to add your own 1-click installable tools.
            </div>
          </div>
          <div class="btn-row" style="margin-top:10px;">
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="saveAllLinksAndIndexers">Save Custom Companions</button>
          </div>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- 4. CUSTOM OPTIMIZATIONS & REVERSIBLE TWEAK STUDIO                   -->
    <!-- =================================================================== -->
    <div v-else-if="subTab === 'tweaks'">
      <div class="card accent-lime" style="margin-bottom:14px;">
        <div class="card-title">
          <span>Custom Optimizations &amp; Reversible Script Studio</span>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-cyan" :disabled="busy" @click="runAllTweaks('check')">Check All (-WhatIf)</button>
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="runAllTweaks('apply')">Apply All Enabled</button>
            <button class="btn btn-sm btn-amber" :disabled="busy" @click="runAllTweaks('undo')">Undo All Applied</button>
            <button class="btn btn-sm btn-lime" @click="openNewTweak('')">+ New Custom Optimization</button>
            <button class="btn btn-sm btn-cyan" @click="openNewTweak('fso')">+ Template: Disable GameDVR Hook</button>
            <button class="btn btn-sm btn-copper" @click="navigateToFeature({ tab: 'tab-perf' })">Built-In Hardware Optimizations →</button>
          </div>
        </div>
        <div class="card-sub">
          Every optimization has an isolated <strong>Check (-WhatIf)</strong> preview, an explicit <strong>Apply</strong> action, and a mandatory <strong>1-Click Undo (Rollback)</strong> script. Nothing runs automatically without your click.
        </div>

        <div v-if="tweakOutput" class="explain-box" style="margin-bottom:12px;font-family:monospace;font-size:11.5px;">
          {{ tweakOutput }}
        </div>

        <!-- Inline Editor when creating/editing a tweak -->
        <div v-if="editingTweak" style="background:var(--surface-subtle);border:1px solid var(--border);border-radius:10px;padding:14px;margin-bottom:14px;">
          <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
            <strong style="font-size:13.5px;">{{ editingTweak.id ? 'Edit Custom Optimization' : 'Create Custom Optimization' }}</strong>
            <button class="btn btn-sm btn-amber" title="Cancel editing without saving" @click="editingTweak = null">Cancel</button>
          </div>
          <div class="grid-3" style="margin-bottom:10px;">
            <label class="field-lbl">
              <span>Title</span>
              <input class="input" v-model="editingTweak.title" placeholder="e.g. Ultimate Power Plan & Timer Resolution" />
            </label>
            <label class="field-lbl">
              <span>Category</span>
              <input class="input" v-model="editingTweak.category" placeholder="OS & Latency / Network / Registry" />
            </label>
            <label class="field-lbl">
              <span>Accent Hue</span>
              <select class="select" v-model="editingTweak.hue">
                <option v-for="h in HUE_OPTIONS" :key="h.id" :value="h.id">{{ h.label }}</option>
              </select>
            </label>
          </div>
          <label class="field-lbl" style="margin-bottom:8px;">
            <span>Plain-English Explanation (What it changes &amp; why)</span>
            <input class="input" v-model="editingTweak.description" placeholder="Explain benefits and any trade-offs..." />
          </label>
          <label class="setting-row" style="margin-bottom:6px;">
            <span class="setting-label">Include in "Apply All Enabled" Batch Runs</span>
            <input type="checkbox" v-model="editingTweak.enabled" />
          </label>
          <label class="setting-row" style="margin-bottom:8px;">
            <span class="setting-label">Requires Windows Administrator Elevation (Prompts UAC on Apply / Undo)</span>
            <input type="checkbox" v-model="editingTweak.requiresAdmin" />
          </label>
          <div class="grid-3">
            <label class="field-lbl">
              <span>1. Check / -WhatIf Script (Read-Only)</span>
              <textarea class="input" rows="4" v-model="editingTweak.checkScript" style="font-family:monospace;font-size:11.5px;"></textarea>
            </label>
            <label class="field-lbl">
              <span>2. Apply Optimization Script</span>
              <textarea class="input" rows="4" v-model="editingTweak.applyScript" style="font-family:monospace;font-size:11.5px;"></textarea>
            </label>
            <label class="field-lbl">
              <span>3. 1-Click Undo / Rollback Script</span>
              <textarea class="input" rows="4" v-model="editingTweak.undoScript" style="font-family:monospace;font-size:11.5px;"></textarea>
            </label>
          </div>
          <div class="btn-row" style="margin-top:10px;">
            <button class="btn btn-emerald" :disabled="busy" @click="saveTweakForm">Save Optimization</button>
          </div>
        </div>

        <div class="grid-2">
          <div v-for="twk in customTweaks" :key="twk.id" class="card" :class="`accent-${twk.hue || 'lime'}`" style="margin-bottom:0;">
            <div class="card-title">
              <label style="display:inline-flex;align-items:center;gap:7px;cursor:pointer;">
                <input type="checkbox" v-model="twk.enabled" @change="api('/api/customization/tweaks/save', twk).then(r => { if (r?.dashboard) store.customization = r.dashboard; })" title="Enable for batch Apply All Enabled" />
                <span>{{ twk.title }}</span>
              </label>
              <div style="display:flex;gap:6px;align-items:center;">
                <span class="badge" :class="twk.isApplied ? 'badge-emerald' : 'badge-cyan'">{{ twk.isApplied ? 'Applied' : 'Ready' }}</span>
                <span v-if="twk.requiresAdmin" class="badge badge-amber">Admin UAC</span>
              </div>
            </div>
            <div class="card-sub">{{ twk.description || twk.category }}</div>
            <div style="font-size:11px;color:var(--text-muted);margin-bottom:10px;">
              ID: <code>{{ twk.id }}</code> • Status: {{ twk.lastStatus || 'Not run yet' }}
            </div>
            <div class="btn-row">
              <button class="btn btn-sm btn-cyan" :disabled="busy" title="Run read-only Check (-WhatIf) script without modifying anything" @click="runTweakMode(twk, 'check')">Check (-WhatIf)</button>
              <button class="btn btn-sm btn-emerald" :disabled="busy" title="Execute Apply optimization script" @click="runTweakMode(twk, 'apply')">Apply</button>
              <button class="btn btn-sm btn-amber" :disabled="busy" title="Execute 1-Click Undo rollback script" @click="runTweakMode(twk, 'undo')">1-Click Undo</button>
              <button class="btn btn-sm btn-indigo" title="Edit scripts and metadata for this optimization" @click="editingTweak = JSON.parse(JSON.stringify(twk))">Edit</button>
              <button class="btn btn-sm btn-rose" title="Delete custom optimization entry" @click="deleteTweak(twk)">Delete</button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- 5. 14-SERVICE MATRIX, IF -> THEN RULES & FRIEND PORTABLE ZIP        -->
    <!-- =================================================================== -->
    <div v-else-if="subTab === 'rules' || subTab === 'rules_only' || subTab === 'friend_sharing'">
      <template v-if="subTab !== 'friend_sharing'">
      <div class="card accent-teal" style="margin-bottom:14px;">
        <div class="card-title">
          <span>Master 14-Service Background &amp; Boot Control Matrix</span>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-emerald" @click="applyServicesPreset('safe_all')">Enable background tools</button>
            <button class="btn btn-sm btn-cyan" @click="applyServicesPreset('minimal')">Low memory</button>
            <button class="btn btn-sm btn-amber" @click="applyServicesPreset('off_optional')">Pause background tools</button>
          </div>
        </div>
        <div class="card-sub">
          Each switch saves immediately. Background presets show the changes first and preserve sign-in, network sharing, hardware preferences and custom rules.
        </div>

        <div class="grid-2" style="margin-bottom:10px;">
          <div v-for="sv in SERVICE_DEFS" :key="sv.key" class="setting-row" style="padding:8px 10px;background:var(--surface-subtle);border-radius:8px;border:1px solid var(--border);">
            <div style="padding-right:10px;">
              <div class="setting-label">{{ sv.title }}</div>
              <div class="setting-hint">{{ sv.hint }}</div>
              <div v-if="sv.key === 'bootPinUccToIgpu' && !servicesForm[sv.key] && store.customization?.unownedPowerPreference" class="setting-hint">
                Windows still requests power saving for UCC. The source of that preference is unknown.
                <button class="btn btn-sm" type="button" :disabled="busy" @click="resetUnownedPowerPreference">Review and clear…</button>
              </div>
            </div>
            <label class="switch">
              <input type="checkbox" v-model="servicesForm[sv.key]" @change="saveServiceField(sv.key, servicesForm[sv.key])" />
              <span class="slider-tog"></span>
            </label>
          </div>
        </div>

        <div class="grid-2">
          <label class="field-lbl">
            <span>Controller Couch Mouse Mode Chord (No Collision!)</span>
            <select class="select" v-model="servicesForm.couchMouseChord" @change="saveServiceField('couchMouseChord', servicesForm.couchMouseChord)">
              <option value="Back+L3">View/Select + Left Stick Click (Back+L3 — Default)</option>
              <option value="Start+L3">Menu/Start + Left Stick Click (Start+L3)</option>
              <option value="Disabled">Disabled</option>
            </select>
          </label>
          <label class="field-lbl">
            <span>Controller Quick Mic-Mute Chord</span>
            <select class="select" v-model="servicesForm.couchMicMuteChord" @change="saveServiceField('couchMicMuteChord', servicesForm.couchMicMuteChord)">
              <option value="Back+R3">View/Select + Right Stick Click (Back+R3 — Default)</option>
              <option value="Start+R3">Menu/Start + Right Stick Click (Start+R3)</option>
              <option value="LB+RB+L3">LB + RB + Left Stick Click (LB+RB+L3)</option>
              <option value="Disabled">Disabled</option>
            </select>
          </label>
        </div>
      </div>

      <div class="card accent-purple" style="margin-bottom:14px;">
        <div class="card-title">
          <span>Custom IF Trigger → THEN Action Automation Builder</span>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button class="btn btn-sm btn-emerald" @click="toggleAllRules(true)">Enable All</button>
            <button class="btn btn-sm btn-amber" @click="toggleAllRules(false)">Pause All</button>
            <button class="btn btn-sm btn-cyan" @click="testAllEnabledRules">Test All Enabled</button>
            <button class="btn btn-sm btn-purple" @click="addAutomationRule">+ New Automation Rule</button>
          </div>
        </div>
        <div class="card-sub">Automate scenes, GPU power profiles, display modes, audio routing, or custom optimizations whenever games launch, battery state changes, or late night arrives.</div>

        <div class="studio-list">
          <div v-for="(rl, idx) in automationRules" :key="rl.id" class="studio-row" style="flex-wrap:wrap;">
            <label class="switch" title="Enable rule">
              <input type="checkbox" v-model="rl.enabled" @change="saveRule(rl)" />
              <span class="slider-tog"></span>
            </label>
            <input class="input" style="max-width:165px;" v-model="rl.name" placeholder="Rule Name" />
            <span class="badge badge-purple">IF</span>
            <select class="select" style="max-width:210px;" v-model="rl.triggerType">
              <option v-for="t in TRIGGER_TYPES" :key="t.id" :value="t.id">{{ t.label }}</option>
            </select>
            <input
              v-if="TRIGGER_TYPES.find(t => t.id === rl.triggerType)?.needsVal"
              class="input"
              style="max-width:130px;"
              v-model="rl.triggerValue"
              :placeholder="TRIGGER_TYPES.find(t => t.id === rl.triggerType)?.placeholder || 'Value'"
            />
            <span class="badge badge-emerald">THEN</span>
            <select class="select" style="max-width:190px;" v-model="rl.actionType">
              <option v-for="a in RULE_ACTIONS" :key="a.id" :value="a.id">{{ a.label }}</option>
            </select>
            <input
              class="input"
              style="flex:1;min-width:140px;"
              v-model="rl.actionValue"
              :placeholder="RULE_ACTIONS.find(a => a.id === rl.actionType)?.placeholder || 'Parameter'"
            />
            <div class="btn-row">
              <button class="btn btn-sm btn-emerald" @click="saveRule(rl)">Save</button>
              <button class="btn btn-sm btn-cyan" @click="testRule(rl)">Test Now</button>
              <button class="btn btn-sm btn-rose" @click="automationRules.splice(idx, 1); deleteRule(rl)">Delete</button>
            </div>
          </div>
        </div>
      </div>
      </template>

      <div v-if="subTab !== 'rules_only'" class="grid-2">
        <div class="card accent-pink">
          <div class="card-title">
            <span>Selective Friend Pack Exporter &amp; Importer (.JSON)</span>
            <span class="badge badge-pink">Zero Private Paths / Keys</span>
          </div>
          <div class="card-sub">Choose exactly which customizations to share with friends so they get your best scenes, tweaks, and links without any personal history or credentials.</div>
          <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px;margin-bottom:10px;font-size:12.2px;">
            <label><input type="checkbox" v-model="friendPackOpts.includeScenes" /> Entertainment Scenes</label>
            <label><input type="checkbox" v-model="friendPackOpts.includeTweaks" /> Custom Optimizations</label>
            <label><input type="checkbox" v-model="friendPackOpts.includeLinksAndIndexers" /> Dossier Links &amp; Indexers</label>
            <label><input type="checkbox" v-model="friendPackOpts.includeAutomationRules" /> IF → THEN Automation Rules</label>
            <label style="grid-column:span 2;"><input type="checkbox" v-model="friendPackOpts.includePartyInvite" /> Include My P2P Friends &amp; Party Invite Code</label>
          </div>
          <div class="btn-row" style="margin-bottom:8px;">
            <button class="btn btn-sm btn-pink" @click="exportSelectivePack">Export &amp; Copy Selective Pack</button>
          </div>
          <textarea v-if="exportedPackJson" class="input" rows="4" readonly :value="exportedPackJson" style="font-family:monospace;font-size:11px;margin-bottom:8px;"></textarea>
          <label class="field-lbl">
            <span>Import Friend Pack JSON</span>
            <textarea class="input" rows="3" v-model="importPackJson" placeholder="Paste Friend Pack JSON here..." style="font-family:monospace;font-size:11px;"></textarea>
          </label>
          <div class="btn-row" style="margin-top:8px;flex-wrap:wrap;">
            <button class="btn btn-sm btn-purple" :disabled="!importPackJson.trim()" @click="emit('preview-friendpack-diff', importPackJson)">
              <BreezeIcon name="eye" :size="12" /> Preview Before -> After Diff &amp; Choose Sections
            </button>
            <button class="btn btn-sm btn-cyan" @click="importSelectivePack">Quick Import All</button>
          </div>
        </div>

        <div class="card accent-emerald">
          <div class="card-title">
            <span>1-Click All-in-One Friend <code>.EXE</code> &amp; Portable <code>.ZIP</code> Builder</span>
            <span class="badge badge-emerald">Single-File Ready</span>
          </div>
          <div class="card-sub">
            Compiles a zero-dependency native Windows x64 GUI self-extracting <code>.EXE</code> (No separate <code>.NET</code> or <code>Python</code> needed) with <strong>zero</strong> personal history or API keys — optionally pre-configured with a revocable Cloud Room token &amp; sanitized Friend Pack so your friend double-clicks once and joins your Watch Party &amp; Co-Op room automatically on first boot.
          </div>

          <div class="grid-2" style="gap:8px;margin-top:10px;">
            <label class="field-lbl">
              <span>Friend Name (optional — e.g. Player)</span>
              <input
                class="input"
                v-model="friendExeForm.friendName"
                placeholder="e.g. Player (mints token &amp; personalizes installer)"
                maxlength="36"
              />
            </label>
            <label class="field-lbl">
              <span>Installer &amp; Default App Language</span>
              <select class="select" v-model="friendExeForm.preferredUiLang">
                <option value="">Auto (Friend's Windows Language)</option>
                <option value="tr">Türkçe (TR)</option>
                <option value="de">Deutsch (DE)</option>
                <option value="en">English (EN)</option>
              </select>
            </label>
          </div>

          <div style="display:flex;flex-direction:column;gap:6px;margin-top:9px;font-size:12.2px;">
            <label style="display:flex;align-items:center;gap:7px;cursor:pointer;">
              <input type="checkbox" v-model="friendExeForm.includeFriendPack" />
              <span>Embed Sanitized Friend Pack (Catalogs, Collections, Scenes &amp; Tweaks)</span>
            </label>
            <label style="display:flex;align-items:center;gap:7px;cursor:pointer;">
              <input type="checkbox" v-model="friendExeForm.mintScopedToken" />
              <span>Mint Revocable Scoped Cloud Room Token &amp; Auto-Connect on Boot</span>
            </label>
          </div>

          <div class="btn-row" style="margin-top:11px;margin-bottom:10px;flex-wrap:wrap;">
            <button class="btn btn-emerald" :disabled="busy || friendExeBusy" @click="buildAllInOneFriendExe">
              <BreezeIcon name="sparkles" :size="13" />
              {{ friendExeBusy ? 'Building 1-File Friend .EXE…' : 'Build All-in-One 1-File Friend .EXE' }}
            </button>
            <button class="btn btn-cyan" :disabled="busy" @click="buildCleanFriendZip">
              <BreezeIcon name="download" :size="13" /> Build Clean Portable .ZIP
            </button>
            <button class="btn btn-teal" :disabled="busy" @click="api('/api/customization/wdsi-bundle', {}).then(r => notify(r?.message || 'Generated WDSI Pre-Clearance Manifest!', !r?.ok))" title="Generates SHA-256 WDSI Developer Pre-Clearance Manifest in dist\">
              <BreezeIcon name="shield" :size="13" /> Generate Defender WDSI Pre-Clearance Bundle
            </button>
            <button class="btn btn-indigo" @click="api('/api/customization/portable-zip/reveal', {})">
              <BreezeIcon name="folder" :size="13" /> Open dist\ Folder
            </button>
          </div>

          <div v-if="friendExeResult?.ok" class="explain-box" style="margin-bottom:8px;">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:4px;">
              <strong class="pro"><BreezeIcon name="check" :size="12" style="display:inline;vertical-align:-2px;" /> Built 1-File Friend .EXE:</strong>
              <div style="display:flex;gap:5px;flex-wrap:wrap;">
                <span class="badge" :class="friendExeResult.scopedTokenMinted ? 'badge-emerald' : 'badge-amber'">
                  {{ friendExeResult.scopedTokenMinted ? `Scoped Token Minted (${friendExeResult.tokenId})` : 'No Scoped Token' }}
                </span>
                <span v-if="friendExeResult.friendPackEmbedded" class="badge badge-pink">Friend Pack Embedded</span>
              </div>
            </div>
            <div style="font-size:11.8px;word-break:break-all;">
              <code>{{ friendExeResult.exePath }}</code> ({{ friendExeResult.sizeMb }} MB • {{ friendExeResult.filesPackaged }} files)
            </div>
            <div v-if="friendExeResult.sha256" style="font-size:11px;color:var(--text-muted);margin-top:3px;word-break:break-all;">
              SHA-256: <code>{{ friendExeResult.sha256 }}</code>
            </div>
          </div>

          <div v-if="portableBuildResult?.ok" class="explain-box">
            <strong class="pro">Verified Clean .ZIP Build:</strong> <code>{{ portableBuildResult.zipPath }}</code> ({{ portableBuildResult.sizeMb }} MB • {{ portableBuildResult.filesPackaged }} binary/runtime files, 0 personal config files).
          </div>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.field-grid {
  display: flex;
  flex-direction: column;
  gap: 9px;
}
.field-lbl {
  display: flex;
  flex-direction: column;
  gap: 4px;
  font-size: 11.8px;
  color: var(--text-muted);
}
.studio-list {
  display: flex;
  flex-direction: column;
  gap: 7px;
}
.studio-row {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 7px;
  padding: 7px 9px;
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  border-radius: 8px;
}
</style>
