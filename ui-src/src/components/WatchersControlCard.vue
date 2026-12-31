<script setup>
import { ref, onMounted } from 'vue';
import { api, notify } from '../stores/appStore';

import { askConfirm } from '../composables/useConfirm';
async function recoverWatchers() {
  if(saving.value || !await askConfirm('Restore the recovered settings shown here? UCC will keep a copy of the damaged file. Windows startup stays unchanged.'))return;
  saving.value=true;
  try {
    const r=await api('/api/watchers/recover',{});
    notify(r.message,!r.ok);
    await loadStatus(true);
  }catch(e){notify(e.message,true);}finally{saving.value=false;}
}

const loading = ref(false);
const saving = ref(false);
const modeBusy = ref(false);
const sharing=ref(null);
const data = ref(null);
const cfg = ref(null);
const showLists = ref(false);
const msg = ref('');

const shootersText = ref('');
const racersText = ref('');
const moviesText = ref('');
const cinematicText = ref('');

function hydrateLists(c) {
  shootersText.value = (c?.eqCinema?.shooters || []).join(', ');
  racersText.value = (c?.eqCinema?.racers || []).join(', ');
  moviesText.value = (c?.eqCinema?.moviePlayers || []).join(', ');
  cinematicText.value = (c?.eqCinema?.cinematic || []).join(', ');
}

function splitList(txt) {
  return String(txt || '').split(',').map(s => s.trim()).filter(Boolean);
}

async function loadStatus(refresh = false) {
  loading.value = true;
  try {
    const r = await api(`/api/watchers/status${refresh ? '?refresh=1' : ''}`);
    if (r?.ok) {
      data.value = r;
      sharing.value=await api('/api/watchers/sharing').catch(()=>null);
      const cloned = JSON.parse(JSON.stringify(r.config));
      if (cloned?.controller) {
        if (!cloned.controller.mouseChord) cloned.controller.mouseChord = 'Back+L3';
        if (cloned.controller.voiceChordEnabled === undefined) cloned.controller.voiceChordEnabled = true;
        if (!cloned.controller.voiceChordHoldMs) cloned.controller.voiceChordHoldMs = 350;
      }
      cfg.value = cloned;
      hydrateLists(cfg.value);
    }
  } finally {
    loading.value = false;
  }
}

async function saveConfig() {
  if (!cfg.value) return;
  saving.value = true;
  try {
    cfg.value.eqCinema.shooters = splitList(shootersText.value);
    cfg.value.eqCinema.racers = splitList(racersText.value);
    cfg.value.eqCinema.moviePlayers = splitList(moviesText.value);
    cfg.value.eqCinema.cinematic = splitList(cinematicText.value);
    // Send only watcher sections (never overwrite keyboard shortcuts or keyboard media wheel config!)
    const r = await api('/api/watchers/config', {
      oled: cfg.value.oled,
      eqCinema: cfg.value.eqCinema,
      controller: cfg.value.controller
    });
    msg.value = r?.message || '';
    notify(r?.message || 'Watcher settings saved!', !r?.ok);
    if (r?.ok) await loadStatus(false);
  } finally {
    saving.value = false;
  }
}

async function switchMode(useNative) {
  modeBusy.value = true;
  try {
    const r = await api('/api/watchers/mode', { useNative });
    msg.value = r?.message || '';
    notify(r?.message || 'Mode updated', !r?.ok);
    await loadStatus(true);
  } finally {
    modeBusy.value = false;
  }
}

async function previewOled() {
  const r = await api('/api/watchers/oled-preview', {});
  msg.value = r?.message || '';
  notify(r?.message || 'Preview triggered', !r?.ok);
}

async function resetDefaults() {
  saving.value = true;
  try {
    const r = await api('/api/watchers/reset-defaults', {});
    msg.value = r?.message || '';
    notify(r?.message || 'Defaults restored', !r?.ok);
    await loadStatus(false);
  } finally {
    saving.value = false;
  }
}

async function resetWatcherSection(section) {
  saving.value = true;
  try {
    const r = await api('/api/watchers/reset-section', { section });
    msg.value = r?.message || '';
    notify(r?.message || `Reset ${section} defaults.`, !r?.ok);
    await loadStatus(false);
  } finally {
    saving.value = false;
  }
}

async function setAllWatchersEnabled(val) {
  if (!cfg.value) return;
  cfg.value.oled.enabled = !!val;
  cfg.value.eqCinema.enabled = !!val;
  cfg.value.controller.enabled = !!val;
  await saveConfig();
}

async function toggleAutoStart(enable,tray=data.value?.config?.startInTray||false) {
  if(modeBusy.value || loading.value || typeof data.value?.autoStartEnabled!=='boolean')return;
  modeBusy.value = true;
  try {
    const r = await api('/api/watchers/autostart', { enable,tray });
    await loadStatus(false);
    const verified=r?.ok && data.value?.autoStartEnabled===enable && (!enable || data.value?.loginTray===tray);
    msg.value = verified ? (r.message||'Startup verified in Windows.') : (r?.ok?'Windows startup change not confirmed.':(r?.message||'Startup change failed.'));
    notify(msg.value, !verified);
  } catch(e) {
    msg.value=e?.message||'Startup change not confirmed.';
    notify(msg.value,true);
  } finally {
    modeBusy.value = false;
  }
}

onMounted(() => loadStatus(false));
</script>

<template>
  <div class="card accent-cyan" style="margin-bottom:16px;">
    <div class="card-title">
      <span>Native Automations &amp; Watchers (All 3 Merged In-App)</span>
      <div class="btn-row">
        <span class="badge" :class="data?.useNative ? 'badge-emerald' : 'badge-gold'">
          {{ data?.useNative ? 'NATIVE C# MODE' : 'LEGACY PS1 TASKS' }}
        </span>
        <span v-if="data?.runtime?.oledRunning" class="badge badge-cyan">OLED Shield ON</span>
        <span v-if="data?.runtime?.hotkeyRegistered" class="badge badge-emerald">Ctrl+Alt+T</span>
        <span v-if="data?.runtime?.eqRunning" class="badge badge-purple">EQ: {{ data?.runtime?.eqCurrentProfile || 'idle' }}</span>
        <span v-if="data?.runtime?.indexedLibraryExes > 0" class="badge badge-teal" title="Universal Per-Game Auto-Pilot watches Steam, Epic, GOG &amp; Desktop launches across your entire installed library">
          Auto-Pilot: {{ data?.runtime?.autoPilotGame ? data.runtime.autoPilotGame : `${data.runtime.indexedLibraryExes} Exes` }}
        </span>
        <span v-if="data?.runtime?.controllerRunning" class="badge badge-gold">Pads: {{ data?.runtime?.connectedXInputCount || 0 }}X / {{ data?.runtime?.sonyNintendoCount || 0 }}S</span>
      </div>
    </div>

    <div class="card-sub">
      Runs natively inside <code>UltimateControlCenter.exe</code> — <strong>0 extra PowerShell daemons</strong>, instant live settings, and 1-click reversible fallback to the 3 legacy Scheduled Tasks.
      <span v-if="data?.legacyTasks?.length" style="margin-left:6px;color:var(--text-muted);">
        Tasks:
        <span v-for="t in data.legacyTasks" :key="t.name" style="margin-right:6px;">
          <code>{{ t.name.replace('GameTools-', '') }}={{ t.state }}</code>
        </span>
      </span>
    </div>

    <div class="btn-row" style="margin-bottom:12px;flex-wrap:wrap;">
      <button class="btn btn-sm btn-emerald" :disabled="saving || !cfg" @click="saveConfig">{{ saving ? 'Saving...' : 'Save & Apply Live' }}</button>
      <button class="btn btn-sm btn-teal" :disabled="saving || !cfg" @click="setAllWatchersEnabled(true)">Enable All 3</button>
      <button class="btn btn-sm btn-indigo" :disabled="saving || !cfg" @click="setAllWatchersEnabled(false)">Pause All 3</button>
      <button class="btn btn-sm btn-cyan" :disabled="loading" @click="loadStatus(true)">Refresh</button>
      <button class="btn btn-sm btn-cyan" @click="previewOled">Preview 0-Nit Curtain</button>
      <button class="btn btn-sm btn-cyan" :disabled="modeBusy || data?.useNative" @click="switchMode(true)">Switch to Native (Disable 3 PS1 Tasks)</button>
      <button class="btn btn-sm btn-amber" :disabled="modeBusy || !data?.useNative" @click="switchMode(false)">Restore Legacy PS1 Tasks</button>
      <button class="btn btn-sm" :class="data?.autoStartEnabled ? 'btn-emerald' : 'btn-purple'" :disabled="modeBusy || loading || !!data?.loginNotice||!!data?.watcherRecovery||typeof data?.autoStartEnabled!=='boolean'" @click="toggleAutoStart(!data?.autoStartEnabled)" title="Choose a window or the system tray.">
        {{ data?.autoStartEnabled ? 'Start with Windows · ON' : 'Start with Windows · OFF' }}
      </button>
      <button class="btn btn-sm" :disabled="modeBusy||!!data?.loginNotice||!!data?.watcherRecovery||!data?.autoStartEnabled" @click="toggleAutoStart(true,!data?.loginTray)">
        {{data?.loginTray?'Open window at sign-in':'Start in tray instead'}}
      </button>
      <small v-if="data?.loginNotice" role="status">{{data.loginNotice}}</small>
      <small v-if="data?.watcherRecovery" role="alert">{{data.watcherRecovery}} <button class="btn btn-sm" :disabled="saving" @click="recoverWatchers">Recover settings</button></small>
      <small v-if="data?.autoStartEnabled">{{data?.loginMethod}} · {{data?.loginTray?'Tray':'Window'}}</small>
      <button class="btn btn-sm btn-rose" :disabled="saving" @click="resetDefaults">Reset Defaults</button>
    </div>

    <div v-if="msg" style="margin-bottom:10px;font-size:12px;color:var(--text-emerald);">{{ msg }}</div>

    <details style="margin:10px 0 16px">
      <summary style="cursor:pointer">Network sharing · {{sharing?.localOnly?'local session':sharing?.services?sharing.services.filter(x=>x.running).length+' active':'status unavailable'}}</summary>
      <p>Enable incoming connections only for features you use. Windows may ask for permission when you start sharing. Refresh to check the current status.</p>
      <div v-for="item in sharing?.services||[]" :key="item.name" class="setting-row">
        <strong>{{item.name}}</strong>
        <span>{{item.running?'Active · TCP '+item.port:'Off'}}{{item.discoveryRequested?' · LAN discovery requested':''}}</span>
        <span>{{item.atStart?'Start with UCC':'Off at startup'}}</span>
      </div>
    </details>
    <div v-if="cfg" class="grid-3" style="gap:12px;">
      <!-- 1. OLED Burn-In Shield -->
      <div style="background:var(--bg-panel);border:1px solid var(--border);border-radius:var(--radius);padding:12px;">
        <div class="setting-row" style="padding-top:0;">
          <div>
            <div class="setting-label">OLED 0-Nit Burn-In Shield</div>
            <div class="setting-hint">Idle {{ data?.runtime?.idleSeconds ?? 0 }}s • Audio {{ data?.runtime?.audioPeak ?? 0 }} • VideoLock {{ data?.runtime?.videoLockActive ? 'ON' : 'off' }}</div>
          </div>
          <div style="display:flex;align-items:center;gap:6px;">
            <button class="btn btn-sm btn-amber" style="padding:1px 6px;font-size:10px;" :disabled="saving" @click="resetWatcherSection('oled')" title="Reset OLED Shield settings only">↺</button>
            <label class="switch"><input type="checkbox" v-model="cfg.oled.enabled" /><span class="slider-tog"></span></label>
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-label">Desktop Idle (sec)</div>
          <input type="number" class="input" v-model.number="cfg.oled.desktopIdleSeconds" min="30" max="3600" style="width:76px;padding:4px 7px;" />
        </div>
        <div class="setting-row">
          <div class="setting-label">Fullscreen Idle (sec)</div>
          <input type="number" class="input" v-model.number="cfg.oled.fullscreenIdleSeconds" min="60" max="7200" style="width:76px;padding:4px 7px;" />
        </div>
        <div class="setting-row">
          <div class="setting-label">Silence Buffer (sec)</div>
          <input type="number" class="input" v-model.number="cfg.oled.audioSilenceBufferSeconds" min="0" max="1800" style="width:76px;padding:4px 7px;" />
        </div>
        <div class="setting-row">
          <div class="setting-label">Poll Interval (ms)</div>
          <input type="number" class="input" v-model.number="cfg.oled.pollIntervalMs" min="1000" max="15000" step="500" style="width:76px;padding:4px 7px;" />
        </div>
        <div class="setting-row">
          <div class="setting-label">Respect Video Lock (ES_DISPLAY)</div>
          <label class="switch"><input type="checkbox" v-model="cfg.oled.respectVideoDisplayLock" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row" style="border-bottom:none;">
          <div class="setting-label">Global Hotkey Ctrl+Alt+T</div>
          <label class="switch"><input type="checkbox" v-model="cfg.oled.ctrlAltTToggleEnabled" /><span class="slider-tog"></span></label>
        </div>
      </div>

      <!-- 2. Per-Game Auto-Pilot, Auto EQ, Cinema & 480 Hz -->
      <div style="background:var(--bg-panel);border:1px solid var(--border);border-radius:var(--radius);padding:12px;">
        <div class="setting-row" style="padding-top:0;">
          <div>
            <div class="setting-label">Per-Game Auto-Pilot, EQ &amp; 480 Hz</div>
            <div class="setting-hint">EQ: {{ data?.runtime?.eqCurrentProfile || '—' }} • GPU Boost: {{ data?.runtime?.autoGpuBoostActive ? 'TUNED' : 'idle' }} • 480Hz: {{ data?.runtime?.esports480Active ? 'ON' : 'off' }}</div>
          </div>
          <div style="display:flex;align-items:center;gap:6px;">
            <button class="btn btn-sm btn-amber" style="padding:1px 6px;font-size:10px;" :disabled="saving" @click="resetWatcherSection('eqCinema')" title="Reset Per-Game Auto-Pilot & EQ settings only">↺</button>
            <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.enabled" /><span class="slider-tog"></span></label>
          </div>
        </div>
        <p>Session boosts work without a permanent Windows power or GPU lock. Review these automation choices after upgrading from v10.</p>
        <label><input type="checkbox" v-model="cfg.eqCinema.boostActiveGameCpuAndTimer"> Reversible per-game session optimization</label>
        <label><input type="checkbox" v-model="cfg.eqCinema.autoControllerMapping"> Allow automatic DS4Windows and HidHide switching</label>
        <div class="setting-row">
          <div class="setting-label" title="Matches all 1,450+ library games + active 3D executables automatically">Auto Genre EQ (All Library Games)</div>
          <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.autoGenreEq" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div class="setting-label" title="Even when launching via Steam/Desktop: boosts Quiet -> Tuned OC for 3D games and restores 0-RPM Quiet on exit">Auto GPU Boost (Quiet ↔ Tuned OC)</div>
          <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.autoGpuProfilePerGame" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div class="setting-label" title="Elevates Windows Balanced -> Max Performance in-game and restores Balanced on Desktop (ignored when 24/7 Lock is ON)">Auto High-Perf Power Plan In-Game</div>
          <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.autoPowerPlanPerGame" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div class="setting-label" title="Keeps Windows permanently locked to Ultimate or High Performance 24/7 and immediately blocks Windows/Razer/third-party apps from dropping back to Balanced">Lock Max-Perf Power Plan (24/7)</div>
          <div style="display:flex;align-items:center;gap:6px;">
            <select v-if="cfg.eqCinema.lockMaxPerformancePowerPlan" class="select" v-model="cfg.eqCinema.lockedPowerPlanTarget" style="padding:2px 6px;font-size:11px;width:118px;">
              <option value="ultimate">Ultimate Perf</option>
              <option value="high">High Perf</option>
            </select>
            <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.lockMaxPerformancePowerPlan" /><span class="slider-tog"></span></label>
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-label" title="Keeps GPU on full Max OC Tuned clocks 24/7 across Desktop, 2D games, Movies &amp; Music (never drops to Quiet; Dense-LLM PSU surge guard still protects against >600W spikes)">Lock GPU Max OC Tuned (24/7)</div>
          <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.lockGpuTuned24x7" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div class="setting-label" title="Temporarily uses 16-bit 48 kHz on a supported current output for Red Dead Redemption. Restores its previous format after exit unless you changed it.">Auto Per-Game Audio Compatibility</div>
          <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.autoAudioCompatPerGame" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div class="setting-label" title="Automatically aligns RTSS VRR frame caps whenever your active display refresh rate changes">Auto RTSS Display VRR Cap Sync</div>
          <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.autoRtssDisplaySync" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div class="setting-label">Dark-Room Cinema Keyboard Bias Lighting</div>
          <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.cinemaDarkLighting" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div class="setting-label">Auto LG WebOS TV Filmmaker Mode on Cinema Play</div>
          <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.lgTvFilmmakerMode" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div class="setting-label">Auto 1080p 480 Hz Esports</div>
          <label class="switch"><input type="checkbox" v-model="cfg.eqCinema.autoEsports480Hz" /><span class="slider-tog"></span></label>
        </div>
        <div class="setting-row">
          <div class="setting-label">Poll Interval (sec)</div>
          <input type="number" class="input" v-model.number="cfg.eqCinema.pollIntervalSeconds" min="1" max="15" style="width:76px;padding:4px 7px;" />
        </div>
        <div class="setting-row" style="border-bottom:none;">
          <button class="btn btn-sm btn-cyan" @click="showLists = !showLists">{{ showLists ? '▾ Hide Process Lists' : '▸ Edit EQ / Movie Process Lists' }}</button>
        </div>
      </div>

      <!-- 3. Controller Couch Listener -->
      <div style="background:var(--bg-panel);border:1px solid var(--border);border-radius:var(--radius);padding:12px;">
        <div class="setting-row" style="padding-top:0;">
          <div>
            <div class="setting-label">Controller Couch Listener</div>
            <div class="setting-hint">Mouse: {{ data?.runtime?.mouseModeActive ? 'ACTIVE' : 'off' }} • {{ data?.runtime?.lastChordAction || 'ready' }}</div>
          </div>
          <div style="display:flex;align-items:center;gap:6px;">
            <button class="btn btn-sm btn-amber" style="padding:1px 6px;font-size:10px;" :disabled="saving" @click="resetWatcherSection('controller')" title="Reset Controller Couch Listener settings only">↺</button>
            <label class="switch"><input type="checkbox" v-model="cfg.controller.enabled" /><span class="slider-tog"></span></label>
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-label">TV↔Desk Hold (Guide/PS) &amp; Sec</div>
          <div class="btn-row" style="align-items:center;">
            <input type="number" class="input" v-model.number="cfg.controller.tvToggleHoldSeconds" min="0.8" max="4" step="0.1" style="width:62px;padding:3px 6px;" />
            <label class="switch"><input type="checkbox" v-model="cfg.controller.tvToggleEnabled" /><span class="slider-tog"></span></label>
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-label">90s Replay (Back+RB) &amp; ms</div>
          <div class="btn-row" style="align-items:center;">
            <input type="number" class="input" v-model.number="cfg.controller.replayHoldMs" min="150" max="1500" step="50" style="width:62px;padding:3px 6px;" />
            <label class="switch"><input type="checkbox" v-model="cfg.controller.replayChordEnabled" /><span class="slider-tog"></span></label>
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-label">Couch Mouse Chord &amp; ms</div>
          <div class="btn-row" style="align-items:center;">
            <select class="select" v-model="cfg.controller.mouseChord" style="width:94px;padding:2px 5px;font-size:11px;">
              <option value="Back+L3">Back+L3</option>
              <option value="Start+L3">Start+L3</option>
              <option value="Back+R3">Back+R3</option>
              <option value="Start+R3">Start+R3</option>
              <option value="Disabled">Disabled</option>
            </select>
            <input type="number" class="input" v-model.number="cfg.controller.mouseHoldMs" min="150" max="1500" step="50" style="width:58px;padding:3px 5px;" />
            <label class="switch"><input type="checkbox" v-model="cfg.controller.mouseModeEnabled" /><span class="slider-tog"></span></label>
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-label">Voice Copilot (LB+RB+Back) &amp; ms</div>
          <div class="btn-row" style="align-items:center;">
            <input type="number" class="input" v-model.number="cfg.controller.voiceChordHoldMs" min="150" max="2000" step="50" style="width:62px;padding:3px 6px;" />
            <label class="switch"><input type="checkbox" v-model="cfg.controller.voiceChordEnabled" /><span class="slider-tog"></span></label>
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-label">Mouse Idle Exit (sec)</div>
          <input type="number" class="input" v-model.number="cfg.controller.mouseIdleExitSeconds" min="30" max="900" style="width:76px;padding:4px 7px;" />
        </div>
        <div class="setting-row">
          <div class="setting-label">Alt+F4 Chord &amp; Sec</div>
          <div class="btn-row" style="align-items:center;">
            <input type="number" class="input" v-model.number="cfg.controller.altF4HoldSeconds" min="0.8" max="4" step="0.1" style="width:62px;padding:3px 6px;" />
            <label class="switch"><input type="checkbox" v-model="cfg.controller.altF4ChordEnabled" /><span class="slider-tog"></span></label>
          </div>
        </div>
        <div class="setting-row" style="border-bottom:none;">
          <div class="setting-label">Start DS4Windows once per controller connection · poll interval (ms)</div>
          <div class="btn-row" style="align-items:center;">
            <input type="number" class="input" v-model.number="cfg.controller.pollIntervalMs" min="100" max="1000" step="50" style="width:62px;padding:3px 6px;" />
            <label class="switch"><input type="checkbox" v-model="cfg.controller.autoStartDs4Windows" /><span class="slider-tog"></span></label>
          </div>
        </div>
      </div>
    </div>

    <div v-if="showLists && cfg" style="margin-top:12px;display:grid;gap:8px;">
      <label style="font-size:11.5px;color:var(--text-muted);">Shooters (natural EQ) — comma-separated process names:
        <textarea class="input" v-model="shootersText" rows="2" style="width:100%;margin-top:3px;"></textarea>
      </label>
      <label style="font-size:11.5px;color:var(--text-muted);">Racers (racing EQ):
        <textarea class="input" v-model="racersText" rows="2" style="width:100%;margin-top:3px;"></textarea>
      </label>
      <label style="font-size:11.5px;color:var(--text-muted);">Movie Players (cinematic EQ + dark room + TV Filmmaker):
        <textarea class="input" v-model="moviesText" rows="2" style="width:100%;margin-top:3px;"></textarea>
      </label>
      <label style="font-size:11.5px;color:var(--text-muted);">Cinematic / Soulslike Games (cinematic EQ):
        <textarea class="input" v-model="cinematicText" rows="2" style="width:100%;margin-top:3px;"></textarea>
      </label>
    </div>
  </div>
</template>
