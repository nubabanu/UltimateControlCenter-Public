<script setup>
import { ref, reactive, computed, watch, onMounted } from 'vue';
import { store, api, notify, loadDashboard, loadCustomization, switchTab } from '../stores/appStore';
import { useViewPref } from '../utils/viewPrefs';
import { currentLang, SUPPORTED_LANGS, setAppLanguage } from '../composables/useI18n';
import BreezeIcon from './BreezeIcon.vue';

const wizardCompleted = useViewPref('onboarding', 'wizardCompletedV9', false);
const persistedUiMode = useViewPref('app', 'uiMode', 'cockpit');

const step = ref(1); // 1: Mode & Rig | 2: Folders | 3: 1-Click Companions | 4: Connect Friends
const readiness = ref(null);
const companions = ref(null);
const locations = ref({ gamesDir: '', filmsDir: '', tvDir: '', musicDir: '', downloadsDir: '' });
const profileSetup = reactive({
  householdMode: 'solo',
  primaryUserName: 'Player 1',
  partnerUserName: 'Partner',
  preferredAudioLang: 'en',
  preferredSubtitleLang: 'en',
  steamStoreCountry: 'us'
});
const joinInvite = ref('');
const busyId = ref('');
const autoOptBusy = ref(false);
const autoOptResult = ref('');
const oneClickBusy = ref(false);
const oneClickMsg = ref('');
const includeModsAndHdr = ref(false);
const includePcAutoOpt = ref(false);
const includeAi = ref(false);
const setupOutcomes = ref([]);
const friendPackRef = ref(null);

async function runFriendOneClickAll() {
  if (oneClickBusy.value) return;
  oneClickBusy.value = true;
  oneClickMsg.value = 'Checking the selected tools…';
  setupOutcomes.value = [];
  try {
    if(!await saveWizardProfile())throw Error('Profile could not be saved. No installation requested.');
    const r = await api('/api/setup/friend-one-click', {
      includeModsAndHdr: includeModsAndHdr.value,
      includePcAutoOptimize: includePcAutoOpt.value,
      includeAi: includeAi.value
    });
    if(!r?.ok)throw Error(r?.message || 'Setup could not start.');
    oneClickMsg.value = r.message;
    if(r.started) {
      let job;
      for(let i=0;i<160;i++) {
        await new Promise(res=>setTimeout(res,1500));
        const st=await api('/api/setup/status');
        job=st?.job;
        if(!job)throw Error('Status unavailable. Check progress in Companion Tools.');
        setupOutcomes.value=job.results||[];
        if(!job.running)break;
        oneClickMsg.value=job.completed+' / '+job.total+' · '+job.currentTool;
      }
      const done=setupOutcomes.value.filter(x=>x.ok).length;
      oneClickMsg.value=job.running?'Still working. Follow progress in Companion Tools.':
        done+' / '+job.total+' tools reported success. Review the results below.';
      if(includeAi.value)oneClickMsg.value+=' Check the separate model download in AI Assistant.';
    }
    await loadWizardData();
    loadDashboard(false);
  } catch (err) {
    oneClickMsg.value = `Setup note: ${err?.message || err}`;
    notify(oneClickMsg.value, true);
  } finally {
    oneClickBusy.value = false;
  }
}

const isOwnerRig = computed(() => store.dash?.profile?.isOwnerRig !== false);

async function loadWizardData() {
  try {
    const [r, c, loc] = await Promise.all([
      api('/api/setup/readiness'),
      api('/api/setup/companions'),
      api('/api/setup/download-locations')
    ]);
    if (r?.ok) readiness.value = r;
    if (c?.ok) companions.value = c;
    if (loc?.ok) {
      locations.value = {
        gamesDir: loc.gamesDir || '',
        filmsDir: loc.filmsDir || '',
        tvDir: loc.tvDir || loc.seriesDir || '',
        musicDir: loc.musicDir || '',
        downloadsDir: loc.downloadsDir || ''
      };
    }
    if (!store.customization) await loadCustomization();
    if (store.customization?.state?.profile) {
      Object.assign(profileSetup, store.customization.state.profile);
    }
  } catch {}
}

async function saveWizardProfile() {
  try {
    const cur = store.customization?.state?.profile || {};
    const r = await api('/api/customization/profile-endpoints', { profile: { ...cur, ...profileSetup } });
    if (!r?.ok) { notify(r?.message || 'Could not save profile preferences.', true);return false; }
    await loadCustomization();
    return true;
  } catch (err) {
    notify(`Could not save profile: ${err?.message || err}`, true);
  }
}

function chooseMode(m) {
  persistedUiMode.value = m;
  store.uiMode = m;
  document.documentElement.dataset.uimode = m;
}

async function browseDir(field, label) {
  const r = await api('/api/playnite-parity/pick-folder', { title: `Choose ${label}`, initialDir: locations.value[field] || '' });
  if (r?.ok && r.path) {
    locations.value[field] = r.path;
  }
}

async function saveFolders() {
  const r = await api('/api/setup/download-locations', locations.value);
  notify(r?.message || 'Saved media & game folders!', !r?.ok);
  loadDashboard(false);
}

const keyCompanions = computed(() => {
  const items = companions.value?.items || [];
  const wanted = ['mpv', 'ffmpeg', '7zip', 'ytdlp', 'llama', 'rtss', 'tailscale', 'ludusavi'];
  return items.filter(i => wanted.some(w => String(i.id || '').toLowerCase().includes(w))).slice(0, 8);
});

const tailscaleItem = computed(() => (companions.value?.items || []).find(i => i.id === 'tailscale') || null);

async function installEssentialPack() {
  busyId.value = '__pack__';
  try {
    const r = await api('/api/setup/install-pack', { packId: 'essentials' });
    notify(r?.message || 'Installing Essential Friend Pack…', !r?.ok);
    if (r?.ok && r?.started) {
      for (let i = 0; i < 160; i++) {
        await new Promise(res => setTimeout(res, 1500));
        const st = await api('/api/setup/status').catch(() => null);
        const stillRunning = !!(st?.job?.running ?? st?.running);
        if (!stillRunning) break;
      }
    }
    await loadWizardData();
  } finally {
    busyId.value = '';
  }
}

async function autoConfigureInstalled() {
  busyId.value = '__autoconfig__';
  try {
    const r = await api('/api/setup/auto-configure-all', {});
    notify(r?.message || 'Auto-configured all installed tools!', !r?.ok);
    await loadWizardData();
  } finally {
    busyId.value = '';
  }
}

async function installCompanion(item) {
  busyId.value = item.id;
  try {
    const r = await api('/api/setup/install', { id: item.id });
    notify(r?.message || `Installing ${item.name}…`, !r?.ok);
    if (r?.ok && r?.started) {
      for (let i = 0; i < 90; i++) {
        await new Promise(res => setTimeout(res, 1500));
        const st = await api('/api/setup/status').catch(() => null);
        const stillRunning = !!(st?.job?.running ?? st?.running);
        if (!stillRunning) break;
      }
    }
    await loadWizardData();
  } finally {
    busyId.value = '';
  }
}

async function runWizardFullPcOptimize() {
  autoOptBusy.value = true;
  try {
    const r = await api('/api/auto-optimizer/run-all', {
      includeOsAndPower: true,
      includeDevices: true,
      includeAllGames: true,
      unpackDormantSfx: true
    });
    autoOptResult.value = r?.message || 'Optimized PC, displays, audio & all installed games!';
    notify(autoOptResult.value, !r?.ok);
    loadDashboard(false);
  } catch (err) {
    notify(`Auto-Optimize failed: ${err?.message || err}`, true);
  } finally {
    autoOptBusy.value = false;
  }
}

async function importFriendPack(ev) {
  const f = ev.target.files?.[0];
  if (!f) return;
  try {
    const parsed = JSON.parse(await f.text());
    const [rCust, rParty] = await Promise.all([
      api('/api/customization/friend-pack/import', parsed).catch(() => null),
      api('/api/party/friend-pack/import', parsed).catch(() => null)
    ]);
    await loadCustomization();
    notify(rCust?.message || rParty?.message || 'Imported Friend Pack!', !(rCust?.ok || rParty?.ok));
  } catch {
    notify('Invalid Friend Pack JSON.', true);
  }
  ev.target.value = '';
}

async function connectFriendInvite() {
  if (!joinInvite.value.trim()) return;
  const r = await api('/api/party/join', { inviteUri: joinInvite.value.trim(), setActiveRoom: true });
  notify(r?.message || 'Connected to friend!', !r?.ok);
  if (r?.ok) joinInvite.value = '';
}

function finishWizard(goFriends = false) {
  wizardCompleted.value = true;
  store.firstRunWizardOpen = false;
  if (goFriends) switchTab('tab-friends');
}

watch(() => store.firstRunWizardOpen, open => {
  if (open) {
    step.value = 1;
    loadWizardData();
  }
});

// Auto-launch wizard ONLY on a brand-new friend PC (never auto-pop on the already-configured owner rig!)
watch(() => store.dash?.profile, prof => {
  if (prof && prof.isOwnerRig === false && !wizardCompleted.value) {
    chooseMode('cockpit');
    store.firstRunWizardOpen = true;
  }
}, { immediate: true });

onMounted(() => {
  if (store.firstRunWizardOpen) loadWizardData();
});
</script>

<template>
  <div v-if="store.firstRunWizardOpen" class="modal-backdrop" style="z-index:1260;" @click.self="finishWizard(false)">
    <div class="modal-box" style="max-width:760px;width:94vw;max-height:89vh;overflow-y:auto;">
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
        <div>
          <h2 style="margin:0;font-size:17px;font-weight:800;">60-Second PC &amp; Friend Setup Wizard</h2>
          <div style="font-size:11.5px;color:var(--text-muted);">
            Auto-detected: <strong>{{ readiness?.gpuName || store.dash?.gpu?.name || 'GPU' }}</strong> • <strong>{{ store.dash?.display ? `${store.dash.display.width}×${store.dash.display.height} @ ${store.dash.display.hz}Hz` : 'Primary Display' }}</strong>
          </div>
        </div>
        <button class="btn btn-sm btn-amber" @click="finishWizard(false)"><BreezeIcon name="x" :size="14" /> Skip</button>
      </div>

      <!-- 4 Step Pills -->
      <div class="btn-row" style="margin-bottom:14px;padding-bottom:8px;border-bottom:1px solid var(--border);flex-wrap:wrap;">
        <button class="chip" :class="{ active: step === 1 }" @click="step = 1">1. Experience Mode</button>
        <button class="chip" :class="{ active: step === 2 }" @click="step = 2">2. Game &amp; Media Folders</button>
        <button class="chip" :class="{ active: step === 3 }" @click="step = 3">3. 1-Click Companions</button>
        <button class="chip" :class="{ active: step === 4 }" @click="step = 4">4. Play &amp; Watch With Friends</button>
      </div>

      <!-- STEP 1: MODE & 1-CLICK ALL-IN-ONE FRIEND SETUP -->
      <div v-if="step === 1">
        <div class="card accent-cyan" style="margin-bottom:10px;padding:10px 13px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
          <div style="display:flex;align-items:center;gap:7px;">
            <BreezeIcon name="languages" :size="15" />
            <strong style="font-size:12.8px;">Interface Language / Arayüz Dili / Sprache:</strong>
          </div>
          <div class="btn-row" style="gap:6px;">
            <button
              v-for="l in SUPPORTED_LANGS"
              :key="l.code"
              type="button"
              class="btn btn-sm btn-cyan"
              :class="currentLang === l.code ? 'tab-active' : 'tab-idle'"
              @click="setAppLanguage(l.code); profileSetup.preferredAudioLang = l.code; profileSetup.preferredSubtitleLang = l.code"
            >{{ l.short }} — {{ l.nativeLabel || l.label }}</button>
          </div>
        </div>
        <div class="card accent-emerald" style="margin-bottom:12px;padding:12px 14px;">
          <div style="display:flex;justify-content:space-between;align-items:flex-start;gap:10px;flex-wrap:wrap;margin-bottom:8px;">
            <div style="flex:1;min-width:260px;">
              <div style="font-size:14.2px;font-weight:800;color:var(--text-main);">
                Set up this PC
                <span class="badge badge-emerald" style="margin-left:6px;">Auto-Matched to Your Hardware</span>
              </div>
              <div style="font-size:11.6px;color:var(--text-muted);margin-top:3px;">
                Create media folders and install missing tools. Includes mpv, FFmpeg, yt-dlp, 7-Zip and RTSS. UCC configures newly installed players and monitors. Existing tools keep their settings.
              </div>
            </div>
            <button class="btn btn-emerald" :disabled="oneClickBusy || !!busyId" @click="runFriendOneClickAll">
              <BreezeIcon name="zap" :size="14" /> {{ oneClickBusy ? 'Setting Up Your PC…' : 'Install selected tools' }}
            </button>
          </div>
          <div style="display:flex;flex-wrap:wrap;gap:14px;font-size:11.5px;color:var(--text-muted);">
            <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="includeModsAndHdr" />
              Include Mods &amp; Native HDR Kit (Vortex + RenoDX)
            </label>
            <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="includePcAutoOpt" />
              Apply previously approved Windows and device settings. Review game edits separately.
            </label>
          </div>
          <label><input type="checkbox" v-model="includeAi" /> Add llama.cpp and download a local AI model (may use several GB)</label>
          <div v-for="item in setupOutcomes" :key="item.id">{{item.name}} · {{item.ok?'Installed':'Check required'}} · {{item.message}}</div>
          <div v-if="oneClickMsg" style="margin-top:8px;font-size:11.6px;color:var(--text-main);font-weight:600;">
            {{ oneClickMsg }}
          </div>
        </div>

        <div class="grid-2" style="gap:10px;margin-bottom:14px;">
          <div class="card" style="cursor:pointer;" :class="store.uiMode !== 'streamlined' ? 'accent-copper' : ''" @click="chooseMode('cockpit')">
            <div style="font-weight:800;font-size:14px;display:flex;justify-content:space-between;">
              <span>Power-User Cockpit Mode (Default Everywhere)</span>
              <span v-if="store.uiMode !== 'streamlined'" class="badge badge-copper">Selected</span>
            </div>
            <p style="font-size:12px;color:var(--text-muted);margin-top:6px;">
              Every studio, hardware telemetry panel, per-engine tweak, and audio/video control unlocked — with collapsible Glass Studio Ribbons keeping posters above the fold.
            </p>
          </div>
          <div class="card" style="cursor:pointer;" :class="store.uiMode === 'streamlined' ? 'accent-emerald' : ''" @click="chooseMode('streamlined')">
            <div style="font-weight:800;font-size:14px;display:flex;justify-content:space-between;">
              <span>Streamlined Mode (Optional Minimal View)</span>
              <span v-if="store.uiMode === 'streamlined'" class="badge badge-emerald">Selected</span>
            </div>
            <p style="font-size:12px;color:var(--text-muted);margin-top:6px;">
              Optional minimal layout hiding advanced folder scan boxes while keeping 1-click Play, Watch Together, Auto-Tune, and AI Copilot.
            </p>
          </div>
        </div>
        <div class="card accent-pink" style="margin-bottom:12px;padding:11px 13px;">
          <div class="card-title"><span>Household Players &amp; Regional Defaults (Auto-Detected From Windows)</span></div>
          <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(160px,1fr));gap:8px;">
            <label style="font-size:11.5px;color:var(--text-muted);">
              Household Mode
              <select class="select" v-model="profileSetup.householdMode" style="width:100%;margin-top:3px;">
                <option value="solo">Solo Player</option>
                <option value="couple">Partner / 2-Player Co-Op</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Your Name
              <input class="input" v-model="profileSetup.primaryUserName" style="width:100%;margin-top:3px;" />
            </label>
            <label v-if="profileSetup.householdMode === 'couple'" style="font-size:11.5px;color:var(--text-muted);">
              Partner / P2 Name
              <input class="input" v-model="profileSetup.partnerUserName" style="width:100%;margin-top:3px;" />
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Audio / Subtitle Language
              <select class="select" v-model="profileSetup.preferredAudioLang" style="width:100%;margin-top:3px;" @change="profileSetup.preferredSubtitleLang = profileSetup.preferredAudioLang">
                <option value="en">English (EN)</option>
                <option value="de">Deutsch (DE)</option>
                <option value="tr">Türkçe (TR)</option>
                <option value="fr">Français (FR)</option>
                <option value="es">Español (ES)</option>
              </select>
            </label>
            <label style="font-size:11.5px;color:var(--text-muted);">
              Store Deals Country
              <select class="select" v-model="profileSetup.steamStoreCountry" style="width:100%;margin-top:3px;">
                <option value="us">US ($)</option>
                <option value="de">DE / EU (€)</option>
                <option value="gb">UK (£)</option>
                <option value="tr">TR</option>
                <option value="ca">CA (C$)</option>
              </select>
            </label>
          </div>
        </div>
        <div style="display:flex;justify-content:flex-end;">
          <button class="btn btn-emerald" @click="saveWizardProfile(); step = 2">Next: Choose Folders →</button>
        </div>
      </div>

      <!-- STEP 2: FOLDERS -->
      <div v-else-if="step === 2">
        <div class="card accent-cyan" style="margin-bottom:12px;">
          <div class="card-title"><span>Where Are Your Games, Movies, TV Series &amp; Music Stored?</span></div>
          <div style="display:flex;flex-direction:column;gap:8px;margin-top:8px;">
            <div v-for="[key, lbl] in [['gamesDir','Games Folder'],['filmsDir','Movies Folder'],['tvDir','TV Series Folder'],['musicDir','Music Folder'],['downloadsDir','Downloads Folder']]" :key="key" style="display:flex;gap:8px;align-items:center;">
              <span style="width:125px;font-size:12px;font-weight:600;">{{ lbl }}:</span>
              <input class="input" v-model="locations[key]" style="flex:1;font-size:12px;" />
              <button class="btn btn-sm btn-cyan" @click="browseDir(key, lbl)">Browse…</button>
            </div>
          </div>
        </div>
        <div style="display:flex;justify-content:space-between;">
          <button class="btn btn-cyan" @click="step = 1">← Back</button>
          <div class="btn-row">
            <button class="btn btn-cyan" @click="saveFolders">Save Folders</button>
            <button class="btn btn-emerald" @click="saveFolders(); step = 3">Next: 1-Click Tools →</button>
          </div>
        </div>
      </div>

      <!-- STEP 3: 1-CLICK COMPANIONS & AUTO-OPTIMIZER -->
      <div v-else-if="step === 3">
        <div class="card accent-lime" style="margin-bottom:10px;padding:11px 13px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
            <div>
              <strong style="font-size:13.5px;color:var(--text-main);">1-Click Optimize Entire PC, Displays, Audio &amp; Installed Games</strong>
              <div style="font-size:11.5px;color:var(--text-muted);margin-top:2px;">
                Upgrades monitors to Max Hz, pins your headset &amp; mic against HDMI/controller hijacks, sets 1:1 Raw Input + High Performance power, pins all games to dGPU, and heals missing DLLs (100% Undoable).
              </div>
            </div>
            <button class="btn btn-sm btn-lime" :disabled="autoOptBusy" @click="runWizardFullPcOptimize">
              <BreezeIcon name="zap" :size="13" />
              {{ autoOptBusy ? 'Optimizing Everything…' : 'Auto-Optimize My PC & Games' }}
            </button>
          </div>
          <div v-if="autoOptResult" style="margin-top:8px;font-size:11.5px;color:var(--emerald);font-weight:600;">
            {{ autoOptResult }}
          </div>
        </div>

        <div class="card accent-emerald" style="margin-bottom:12px;">
          <div class="card-title" style="flex-wrap:wrap;gap:6px;">
            <span>Essential Free Companions ({{ readiness?.readyCount || 0 }}/{{ readiness?.totalCount || 10 }} Subsystems Ready)</span>
            <div class="btn-row" style="gap:5px;">
              <button class="btn btn-sm btn-emerald" :disabled="!!busyId" @click="installEssentialPack">
                <BreezeIcon name="download" :size="12" /> {{ busyId === '__pack__' ? 'Installing Pack…' : '1-Click Install Essential Pack (6 + Auto-Config)' }}
              </button>
              <button class="btn btn-sm btn-teal" :disabled="!!busyId" @click="autoConfigureInstalled">
                <BreezeIcon name="zap" :size="12" /> {{ busyId === '__autoconfig__' ? 'Configuring…' : 'Auto-Configure All' }}
              </button>
            </div>
          </div>
          <div class="card-sub">
            Installs &amp; automatically connects <code>mpv</code> (4K HDR neural shaders), <code>FFmpeg</code> (60 FPS Game Recording), <code>yt-dlp</code>, <code>7-Zip</code>, <code>RTSS</code> (in-game FPS), and <code>llama.cpp Vulkan</code> (offline AI Copilot).
          </div>
          <div style="display:flex;flex-direction:column;gap:6px;margin-top:10px;">
            <div v-for="c in keyCompanions" :key="c.id" style="display:flex;justify-content:space-between;align-items:center;padding:7px 10px;background:var(--surface-row);border-radius:7px;">
              <div>
                <strong style="font-size:12.5px;">{{ c.name }}</strong>
                <div style="font-size:11px;color:var(--text-muted);">{{ c.description || c.purpose || c.statusNote }}</div>
              </div>
              <span v-if="c.installed && c.configured !== false" class="badge badge-emerald">{{ c.configStatus || 'Installed ✓' }}</span>
              <button v-else-if="c.installed && c.configAction" class="btn btn-sm btn-amber" :disabled="busyId === c.id" @click="api('/api/setup/configure', { id: c.configAction }).then(() => loadWizardData())">
                1-Click Configure
              </button>
              <button v-else class="btn btn-sm btn-emerald" :disabled="!!busyId" @click="installCompanion(c)">
                {{ busyId === c.id ? 'Installing…' : '1-Click Install' }}
              </button>
            </div>
          </div>
        </div>
        <div style="display:flex;justify-content:space-between;">
          <button class="btn btn-cyan" @click="step = 2">← Back</button>
          <button class="btn btn-emerald" @click="step = 4">Next: Connect With Friends →</button>
        </div>
      </div>

      <!-- STEP 4: FRIENDS & FRIEND PACK -->
      <div v-else>
        <div class="card accent-cyan" style="margin-bottom:10px;padding:10px 13px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
            <div>
              <strong style="font-size:13px;">Internet Watch Parties &amp; DRM-Free Co-Op Mesh (Tailscale)</strong>
              <div style="font-size:11.2px;color:var(--text-muted);margin-top:2px;">
                Free encrypted P2P mesh — lets you stream 4K movies &amp; play LAN/DRM-free games together over the internet with zero router port forwarding.
              </div>
            </div>
            <span v-if="tailscaleItem?.installed && tailscaleItem?.configured" class="badge badge-emerald">Tailscale Connected ✓</span>
            <button v-else-if="tailscaleItem?.installed" class="btn btn-sm btn-amber" @click="api('/api/setup/launch', { id: 'tailscale' })">
              Open Tailscale to Sign In
            </button>
            <button v-else-if="tailscaleItem" class="btn btn-sm btn-emerald" :disabled="!!busyId" @click="installCompanion(tailscaleItem)">
              {{ busyId === 'tailscale' ? 'Installing…' : '1-Click Install Tailscale' }}
            </button>
          </div>
        </div>
        <div class="card accent-pink" style="margin-bottom:12px;">
          <div class="card-title"><span>Import a Friend Pack or Join a Friend's Party Room</span></div>
          <div class="card-sub">
            If your friend sent you a <code>.ucc-friendpack.json</code> or a <code>ucc-party://</code> invite link, load it here to automatically sync catalog sources, smart collections, and connect for Watch Parties &amp; Co-Op gaming!
          </div>
          <div class="btn-row" style="margin-top:10px;">
            <input ref="friendPackRef" type="file" accept=".json" style="display:none;" @change="importFriendPack" />
            <button class="btn btn-teal" @click="friendPackRef?.click()">Import .ucc-friendpack.json</button>
          </div>
          <div class="btn-row" style="margin-top:10px;">
            <input class="input" v-model="joinInvite" placeholder="Optional: Paste friend's ucc-party:// invite link..." style="flex:1;" />
            <button class="btn btn-cyan" @click="connectFriendInvite">Connect</button>
          </div>
        </div>
        <div style="display:flex;justify-content:space-between;">
          <button class="btn btn-cyan" @click="step = 3">← Back</button>
          <div class="btn-row">
            <button class="btn btn-pink" @click="finishWizard(true)">Finish &amp; Open Friends Hub</button>
            <button class="btn btn-emerald" @click="finishWizard(false)">Finish Setup ✓</button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>
