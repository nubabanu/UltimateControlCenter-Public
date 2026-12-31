<script setup>
import { ref, computed, onMounted } from 'vue';
import { store, api, notify, launchTool, castMediaToSmartTv } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const tvState = ref(null);
const remotePlay = ref(null);
const busy = ref(false);
const showManualAdd = ref(false);
const showQr = ref(false);
const rememberServer = ref(false);
const quickCastFilmId = ref('');

const manualForm = ref({
  manualBrand: 'samsung_tizen',
  manualName: '',
  manualIp: '',
  manualMac: '',
  sonyPsk: ''
});
const sonyPskDraft = ref('');
const pinDraft = ref('2480');

const activeDevice = computed(() => {
  const list = tvState.value?.devices || [];
  return list.find(d => d.id === tvState.value?.activeTvId) || list[0] || null;
});

async function loadState() {
  try {
    const [st, rp] = await Promise.all([
      api('/api/smart-tv/state').catch(() => null),
      api('/api/steam-parity/remote-play').catch(() => null)
    ]);
    if (st?.ok) {
      tvState.value = st;
      pinDraft.value = st.browserPortalPin || '2480';
    }
    if (rp?.ok) remotePlay.value = rp;
  } catch {}
}

onMounted(loadState);

async function scanWifiTvs() {
  busy.value = true;
  try {
    notify('Scanning Wi-Fi / LAN for LG, Samsung, Roku, Sony Bravia & DLNA Smart TVs...');
    const r = await api('/api/smart-tv/discover', {});
    if (r?.state) tvState.value = r.state;
    notify(r?.message || 'Scan complete.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function savePrefs(patch) {
  const r = await api('/api/smart-tv/save', patch);
  if (r?.state) tvState.value = r.state;
  notify(r?.message || 'Saved.', !r?.ok);
}

async function addManualTv() {
  if (!manualForm.value.manualIp.trim()) {
    notify('Enter your Smart TV Wi-Fi IP address (e.g. 192.168.1.50).', true);
    return;
  }
  busy.value = true;
  try {
    const r = await api('/api/smart-tv/save', manualForm.value);
    if (r?.state) tvState.value = r.state;
    notify(r?.message || 'Added Smart TV!', !r?.ok);
    showManualAdd.value = false;
  } finally {
    busy.value = false;
  }
}

async function pairActiveTv() {
  if (!activeDevice.value) return;
  busy.value = true;
  try {
    notify(`Requesting Wi-Fi pairing on ${activeDevice.value.name} — press Accept / Allow on your TV remote if prompted...`);
    const r = await api('/api/smart-tv/pair', { tvId: activeDevice.value.id });
    if (r?.state) tvState.value = r.state;
    notify(r?.message || 'Pairing finished.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function sendTvCtrl(command, arg = null) {
  const r = await api('/api/smart-tv/control', {
    command,
    arg,
    tvId: activeDevice.value?.id || null
  });
  if (r?.state) tvState.value = r.state;
  notify(r?.message || `Sent ${command}`, !r?.ok);
}

async function toggleWirelessServer(enabled) {
  busy.value = true;
  try {
    const r = await api('/api/smart-tv/server', { enabled, startWithApp: enabled && rememberServer.value });
    if (r?.state) tvState.value = r.state;
    notify(r?.message || 'Updated Wireless TV Server.', !r?.ok);
  } finally {
    busy.value = false;
  }
}

async function openPortalOnTv() {
  if (!tvState.value?.wirelessServerRunning) {
    await toggleWirelessServer(true);
    if (!tvState.value?.wirelessServerRunning) return;
  }
  const url = tvState.value?.portalLaunchUrl || tvState.value?.portalUrl;
  if (activeDevice.value && ['lg_webos', 'samsung_tizen'].includes(activeDevice.value.brand)) {
    await sendTvCtrl('openUrl', url);
  } else {
    showQr.value = true;
    notify(`Wireless Cinema is live at ${url} — open this address in your Smart TV Web Browser!`);
  }
}

async function castQuickFilm() {
  const f = (store.films || []).find(x => x.id === quickCastFilmId.value);
  if (!f?.filePath) {
    notify('Pick a downloaded movie from the dropdown first (or click Wi-Fi Cast on any movie/episode card).', true);
    return;
  }
  busy.value = true;
  try {
    const r = await castMediaToSmartTv(f.filePath, f.title, 'video');
    if (r?.state) tvState.value = r.state;
  } finally {
    busy.value = false;
  }
}

async function openMiracast() {
  const r = await api('/api/smart-tv/miracast', {});
  notify(r?.message || 'Opened Windows Wireless Display.', !r?.ok);
}

async function sunshineAct(action) {
  busy.value = true;
  try {
    const r = await api('/api/steam-parity/remote-play/action', { action });
    if (r?.status) remotePlay.value = r.status;
    notify(r?.message || 'Updated Sunshine Game Stream.', !r?.ok);
  } finally {
    busy.value = false;
  }
}
</script>

<template>
  <div class="card accent-gold" style="margin-bottom:15px;">
    <div class="card-title">
      <span>Universal Multi-Brand Smart TV &amp; Zero-HDMI Wireless Streaming Hub (All TV Brands)</span>
      <div class="btn-row">
        <span class="badge" :class="tvState?.wirelessServerRunning ? 'badge-emerald' : 'badge-cyan'">
          {{ tvState?.wirelessServerRunning ? `Wi-Fi Cinema Live (${tvState.portalUrl})` : 'Zero-HDMI Ready' }}
        </span>
        <button class="btn btn-sm btn-emerald" :disabled="busy" @click="scanWifiTvs">
          <BreezeIcon name="refresh" :size="11" /> {{ busy ? 'Scanning Wi-Fi...' : 'Scan Wi-Fi for Smart TVs' }}
        </button>
        <button class="btn btn-sm btn-cyan" @click="showManualAdd = !showManualAdd">
          {{ showManualAdd ? 'Hide Manual Add' : '+ Add TV by IP' }}
        </button>
      </div>
    </div>
    <div class="card-sub">
      Works with <strong>or without an HDMI cable</strong> on any PC &amp; any Smart TV: auto-discovers <strong>LG webOS, Samsung Tizen, Roku TV (TCL / Hisense), Sony Bravia, Android / Google TV &amp; UPnP/DLNA TVs</strong> for Wi-Fi Power ON/OFF, 1-click Wireless Movie/Episode/Music Casting, Smart TV Browser Cinema, Miracast Wireless Monitor, and 4K 120Hz Sunshine/Moonlight Game Streaming.
    </div>

    <!-- Manual Add TV Row (for VLAN / Multicast-Isolated Routers) -->
    <div v-if="showManualAdd" style="margin-bottom:12px;padding:10px 12px;border-radius:8px;background:var(--surface-row);display:flex;flex-wrap:wrap;gap:8px;align-items:center;">
      <select class="select" v-model="manualForm.manualBrand" style="padding:5px 8px;font-size:12px;">
        <option value="lg_webos">LG webOS Smart TV</option>
        <option value="samsung_tizen">Samsung Tizen Smart TV</option>
        <option value="roku_ecp">Roku TV (TCL / Hisense / Roku)</option>
        <option value="sony_bravia">Sony Bravia Smart TV</option>
        <option value="dlna_renderer">Generic UPnP / DLNA Smart TV</option>
      </select>
      <input class="input" v-model="manualForm.manualIp" placeholder="TV IP (e.g. 192.168.1.55)" style="width:175px;padding:5px 8px;font-size:12px;" />
      <input class="input" v-model="manualForm.manualName" placeholder="TV Name (optional)" style="width:165px;padding:5px 8px;font-size:12px;" />
      <input class="input" v-model="manualForm.manualMac" placeholder="MAC for WoL (optional)" style="width:170px;padding:5px 8px;font-size:12px;" />
      <input v-if="manualForm.manualBrand === 'sony_bravia'" class="input" v-model="manualForm.sonyPsk" placeholder="Sony PSK (e.g. 0000)" style="width:135px;padding:5px 8px;font-size:12px;" />
      <button class="btn btn-sm btn-emerald" :disabled="busy" @click="addManualTv">Save &amp; Select TV</button>
    </div>

    <div class="grid-2" style="margin-bottom:0;">
      <!-- LEFT: Multi-Brand Wi-Fi Power, Pairing & Auto-Off on Desk Switch -->
      <div style="background:var(--surface-row);border-radius:10px;padding:11px 13px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:8px;flex-wrap:wrap;">
          <strong style="font-size:12.6px;color:var(--text-gold);">1. Smart TV Wi-Fi Power &amp; Remote (Any Brand)</strong>
          <span v-if="activeDevice" class="badge" :class="activeDevice.paired ? 'badge-emerald' : 'badge-amber'">
            {{ activeDevice.paired ? `${activeDevice.brandLabel} • Ready` : `${activeDevice.brandLabel} • Click Pair` }}
          </span>
        </div>

        <div style="display:flex;gap:7px;flex-wrap:wrap;align-items:center;margin-bottom:9px;">
          <select
            v-if="tvState?.devices?.length"
            class="select"
            :value="activeDevice?.id"
            style="flex:1;min-width:200px;padding:5px 8px;font-size:12px;"
            @change="savePrefs({ activeTvId: $event.target.value })"
          >
            <option v-for="d in tvState.devices" :key="d.id" :value="d.id">
              {{ d.name }} ({{ d.ip || 'LAN' }} • {{ d.brandLabel }})
            </option>
          </select>
          <div v-else style="font-size:11.6px;color:var(--text-muted);flex:1;">
            No Smart TV discovered yet — turn your TV ON and click <strong>Scan Wi-Fi for Smart TVs</strong>.
          </div>
          <button v-if="activeDevice" class="btn btn-sm btn-gold" :disabled="busy" @click="pairActiveTv">
            {{ activeDevice.paired ? 'Re-Pair TV' : 'Pair TV (1-Click)' }}
          </button>
        </div>

        <div v-if="activeDevice?.brand === 'sony_bravia'" class="btn-row" style="margin-bottom:8px;">
          <input class="input" v-model="sonyPskDraft" placeholder="Sony Bravia Pre-Shared Key (e.g. 0000)" style="flex:1;padding:4px 8px;font-size:11.6px;" />
          <button class="btn btn-sm btn-cyan" @click="savePrefs({ sonyPsk: sonyPskDraft })">Save Sony PSK</button>
        </div>

        <div class="btn-row" style="margin-bottom:9px;flex-wrap:wrap;">
          <button class="btn btn-sm btn-emerald" :disabled="!activeDevice" @click="sendTvCtrl('wake')">Power ON (WoL)</button>
          <button class="btn btn-sm btn-rose" :disabled="!activeDevice" @click="sendTvCtrl('powerOff')">Power OFF</button>
          <button class="btn btn-sm btn-amber" :disabled="!activeDevice" @click="sendTvCtrl('mute')">Mute</button>
          <button class="btn btn-sm btn-cyan" :disabled="!activeDevice" @click="sendTvCtrl('volumeDown')">Vol −</button>
          <button class="btn btn-sm btn-cyan" :disabled="!activeDevice" @click="sendTvCtrl('volumeUp')">Vol +</button>
          <button class="btn btn-sm btn-teal" :disabled="!activeDevice" @click="sendTvCtrl('pause')">Pause</button>
          <button class="btn btn-sm btn-emerald" :disabled="!activeDevice" @click="sendTvCtrl('play')">Play</button>
          <button v-if="tvState?.activeCastTitle" class="btn btn-sm btn-rose" @click="sendTvCtrl('stop')">Stop Cast</button>
        </div>

        <div style="display:flex;flex-direction:column;gap:5px;font-size:11.5px;">
          <label style="display:flex;align-items:center;gap:7px;cursor:pointer;">
            <input type="checkbox" :checked="tvState?.autoPowerOffOnDeskSwitch !== false" @change="savePrefs({ autoPowerOffOnDeskSwitch: $event.target.checked })" />
            <span>Auto Power-Off this Smart TV when switching back to Desk (<code>Ctrl+Alt+T</code>)</span>
          </label>
          <label style="display:flex;align-items:center;gap:7px;cursor:pointer;">
            <input type="checkbox" :checked="tvState?.autoWakeOnTvSwitch !== false" @change="savePrefs({ autoWakeOnTvSwitch: $event.target.checked })" />
            <span>Auto-Wake this Smart TV over Wi-Fi/LAN when switching to TV</span>
          </label>
          <label style="display:flex;align-items:center;gap:7px;cursor:pointer;">
            <input type="checkbox" :checked="tvState?.stopCastOnDeskSwitch !== false" @change="savePrefs({ stopCastOnDeskSwitch: $event.target.checked })" />
            <span>Stop active wireless movie/episode cast when returning to Desk</span>
          </label>
        </div>
      </div>

      <!-- RIGHT: All 4 Zero-HDMI Wireless Streaming Modes -->
      <div style="background:var(--surface-row);border-radius:10px;padding:11px 13px;display:flex;flex-direction:column;gap:8px;">
        <strong style="font-size:12.6px;color:var(--text-cyan);">2. Stream to Any Smart TV Without an HDMI Cable (4 Modes)</strong>

        <!-- Mode A: 1-Click Direct Wi-Fi DLNA Push -->
        <div style="display:flex;gap:6px;flex-wrap:wrap;align-items:center;">
          <select class="select" v-model="quickCastFilmId" style="flex:1;min-width:180px;padding:4px 8px;font-size:11.6px;">
            <option value="">Quick Wi-Fi Cast a Downloaded Movie ({{ (store.films || []).length }})...</option>
            <option v-for="f in (store.films || []).slice(0, 120)" :key="f.id" :value="f.id">{{ f.title }} ({{ f.year || 'HD' }})</option>
          </select>
          <button class="btn btn-sm btn-emerald" :disabled="busy || !quickCastFilmId" @click="castQuickFilm">
            Cast to TV Now (Zero Apps)
          </button>
        </div>

        <!-- Mode B: Smart TV Browser Cinema Portal -->
        <label v-if="!tvState?.wirelessServerRunning"><input type="checkbox" v-model="rememberServer"> Start TV sharing with UCC after I start the server</label>
        <small v-else>{{tvState?.wirelessServerEnabled ? 'Starts with UCC. Stop to disable.' : 'Sharing for this session only.'}}</small>
        <div style="display:flex;gap:6px;flex-wrap:wrap;align-items:center;">
          <button
            class="btn btn-sm"
            :class="tvState?.wirelessServerRunning ? 'btn-amber' : 'btn-emerald'"
            :disabled="busy"
            @click="toggleWirelessServer(!tvState?.wirelessServerRunning)"
          >
            {{ tvState?.wirelessServerRunning ? 'Stop Wi-Fi Cinema Server' : 'Start Wi-Fi Cinema Server' }}
          </button>
          <button class="btn btn-sm btn-gold" :disabled="busy" @click="openPortalOnTv">
            Open Cinema on TV Browser
          </button>
          <button class="btn btn-sm btn-cyan" @click="showQr = !showQr">
            {{ showQr ? 'Hide QR / URL' : 'Show TV URL & QR' }}
          </button>
        </div>

        <div v-if="showQr && tvState" style="display:flex;gap:10px;align-items:center;padding:7px 9px;border-radius:8px;background:var(--bg-card);border:1px solid var(--border-subtle);flex-wrap:wrap;">
          <div v-if="tvState.portalQrSvg" v-html="tvState.portalQrSvg" style="width:78px;height:78px;background:#fff;padding:3px;border-radius:6px;flex-shrink:0;"></div>
          <div style="font-size:11.4px;flex:1;min-width:170px;">
            <div><strong>TV / Tablet / Phone Browser URL:</strong> <code>{{ tvState.portalLaunchUrl }}</code></div>
            <div style="margin-top:4px;display:flex;gap:8px;flex-wrap:wrap;align-items:center;">
              <label style="display:inline-flex;align-items:center;gap:4px;cursor:pointer;">
                <input type="checkbox" :checked="!!tvState.requirePinForBrowserPortal" @change="savePrefs({ requirePinForBrowserPortal: $event.target.checked, browserPortalPin: pinDraft })" />
                <span>Require PIN:</span>
              </label>
              <input class="input" v-model="pinDraft" style="width:62px;padding:2px 6px;font-size:11px;" @change="savePrefs({ browserPortalPin: pinDraft })" />
              <label style="display:inline-flex;align-items:center;gap:4px;cursor:pointer;">
                <input type="checkbox" :checked="tvState.autoTranscodeInBrowser !== false" @change="savePrefs({ autoTranscodeInBrowser: $event.target.checked })" />
                <span>Auto-AAC Browser Audio</span>
              </label>
            </div>
          </div>
        </div>

        <!-- Mode C & D: Miracast Wireless Monitor + Sunshine 4K 120Hz Wireless Gaming + Jellyfin -->
        <div class="btn-row" style="flex-wrap:wrap;padding-top:4px;border-top:1px solid var(--border-subtle);">
          <button class="btn btn-sm btn-cyan" title="Connect your Smart TV as a wireless Windows monitor via Miracast (Win+K) — zero HDMI cable!" @click="openMiracast">
            Wireless Monitor (Miracast)
          </button>
          <button
            v-if="!remotePlay?.sunshineInstalled"
            class="btn btn-sm btn-purple"
            :disabled="busy"
            title="Install Sunshine 4K 120Hz HDR Game Stream Host (pair with free Moonlight / Steam Link app on TV)"
            @click="sunshineAct('install-sunshine')"
          >
            Install Sunshine Game Host
          </button>
          <button
            v-else
            class="btn btn-sm"
            :class="remotePlay?.sunshineRunning ? 'btn-emerald' : 'btn-purple'"
            :disabled="busy"
            @click="sunshineAct(remotePlay?.sunshineRunning ? 'open-sunshine-pin' : 'start-sunshine')"
          >
            {{ remotePlay?.sunshineRunning ? 'Pair Moonlight TV (PIN)' : 'Start 4K 120Hz Game Stream (Sunshine)' }}
          </button>
          <button class="btn btn-sm btn-teal" title="Start or open local Jellyfin Home Cinema Server (port 8096)" @click="launchTool(store.dash?.flags?.jellyfinRunning ? 'openJellyfinWeb' : 'startJellyfin')">
            {{ store.dash?.flags?.jellyfinRunning ? 'Open Jellyfin (8096)' : 'Start Jellyfin Server' }}
          </button>
        </div>
      </div>
    </div>
  </div>
</template>
