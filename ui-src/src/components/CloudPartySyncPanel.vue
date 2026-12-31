<script setup>
import { ref, onMounted } from 'vue';
import { store, api, notify, openExternalUrl } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';

const state = ref(null);
const probeRes = ref(null);
const joinCode = ref('');
const passphrase = ref('');
const backupToken = ref('');
const turnCred = ref('');
const busy = ref(false);

async function loadStatus() {
  try {
    const r = await api('/api/ecosystem/cloud-party/status');
    if (r?.ok) state.value = r;
  } catch {}
}

async function saveCfg() {
  if (!state.value?.config) return;
  busy.value = true;
  try {
    const payload = { ...state.value.config };
    if (passphrase.value.trim()) payload.encryptionPassphrase = passphrase.value.trim();
    if (backupToken.value.trim()) payload.backupKvRelayToken = backupToken.value.trim();
    if (turnCred.value.trim()) payload.customTurnCredential = turnCred.value.trim();
    const r = await api('/api/ecosystem/cloud-party/config', payload);
    if (r?.ok) {
      state.value = r;
      passphrase.value = '';
      backupToken.value = '';
      turnCred.value = '';
      notify('Saved Multi-Domain Cloud Party (ucc.zuhal.dev), Cloud Turbo Proxy & Encrypted Sync config.');
    }
  } finally { busy.value = false; }
}

async function probeRelay() {
  busy.value = true;
  try {
    const r = await api('/api/ecosystem/cloud-party/probe');
    probeRes.value = r;
    notify(r?.message || 'Relay probe finished.', !r?.ok);
  } finally { busy.value = false; }
}

async function probeBackupKv() {
  busy.value = true;
  try {
    const r = await api('/api/ecosystem/cloud-party/probe-backup-kv', {});
    probeRes.value = r;
    notify(r?.message || 'Backup KV probe finished.', !r?.ok);
  } finally { busy.value = false; }
}

const emit = defineEmits(['joined']);
const props=defineProps({changeRoom:Function});
function changing(action){return props.changeRoom?props.changeRoom(action):action();}

function connectRoom(){return changing(connectRoomNow);}
async function connectRoomNow() {
  busy.value = true;
  try {
    const rawCode = joinCode.value.trim();
    const activeNick = store.householdProfiles?.activeProfile?.displayName
      || store.customization?.state?.profile?.primaryUserName
      || '';
    if (rawCode && /ucc-(?:party|cloud):\/\//i.test(rawCode)) {
      const pj = await api('/api/party/join', { inviteUri: rawCode, setActiveRoom: true });
      notify(pj?.message || 'Connected to Party Room.', !pj?.ok);
      await loadStatus();
      if (pj?.ok) {
        joinCode.value = '';
        emit('joined', pj);
      }
      return;
    }
    const r = await api('/api/ecosystem/cloud-party/connect', { shareCode: rawCode, nickname: activeNick });
    if (r?.status) state.value = r.status;
    notify(r?.message || 'Connected to Cloud Party.', !r?.ok && !r?.fallback);
    if (r?.ok) joinCode.value = '';
  } finally { busy.value = false; }
}

function disconnectRoom(){return changing(disconnectRoomNow);}
async function disconnectRoomNow() {
  const r = await api('/api/ecosystem/cloud-party/disconnect', {});
  if (r?.status) state.value = r.status;
  notify(r?.message || 'Disconnected.');
}

async function copyShareCode() {
  if (!state.value?.shareCode) return;
  try {
    await navigator.clipboard.writeText(state.value.shareCode);
    notify('Copied Zero-Tailscale ucc-cloud:// Room Invite Code — send to your friend!');
  } catch {}
}

const SYNC_SLOTS = [
  { id: 'couple_taste', label: 'Couple Taste Profile' },
  { id: 'coop_journals', label: 'Co-Op Journals & Bosses' },
  { id: 'media_diary', label: 'Watched Media Diary' },
  { id: 'user_customizations', label: 'Customizations & Rules' },
  { id: 'ludusavi_meta', label: 'Ludusavi Save Index' }
];

async function pushSync(slot = 'coop_bundle') {
  busy.value = true;
  try {
    const r = await api('/api/ecosystem/cloud-party/sync/push', { slot });
    notify(r?.message || `Pushed encrypted slot '${slot}'.`, !r?.ok);
    await loadStatus();
  } finally { busy.value = false; }
}

async function pullSync(slot = 'coop_bundle', previewOnly = false) {
  busy.value = true;
  try {
    const r = await api('/api/ecosystem/cloud-party/sync/pull', { slot, previewOnly });
    notify(r?.message || `Pulled encrypted slot '${slot}'.`, !r?.ok);
    await loadStatus();
  } finally { busy.value = false; }
}

async function restoreSyncBak(slot = 'all') {
  if (slot === 'all' && !(await askConfirm('Restore ALL pre-sync .ucc_sync_bak backup files locally?', 'Restore Pre-Sync Backups'))) return;
  busy.value = true;
  try {
    const r = await api('/api/ecosystem/cloud-party/sync/restore-bak', { slot });
    notify(r?.message || 'Restored sync backups.', !r?.ok);
    await loadStatus();
  } finally { busy.value = false; }
}

onMounted(loadStatus);
</script>

<template>
  <div v-if="state?.config" class="card accent-cyan" style="margin-bottom:14px;">
    <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:10px;">
      <div>
        <div style="font-weight:700;font-size:15px;">Multi-Domain Zero-Tailscale Cloud Relay (<code>ucc.zuhal.dev</code> &rarr; <code>ucc.zuhalkaradavut.me</code>) &amp; Cloud Turbo Proxy</div>
        <div style="font-size:12px;opacity:.8;">
          Primary <code>ucc.zuhal.dev</code> + Secondary <code>ucc.zuhalkaradavut.me</code> + Optional Upstash/Turso Backup Relay &rarr; automatic 100% Local LAN / Tailscale P2P &amp; Folder Sync fallback whenever offline or toggled OFF.
        </div>
      </div>
      <div class="btn-row">
        <span class="badge-pill" :style="{ borderColor: state.connected ? '#10b981' : '#38bdf8' }">
          {{ state.connected ? 'LIVE WS (<50ms)' : state.activeTransport }}
        </span>
        <button class="btn btn-sm btn-indigo" @click="openExternalUrl(state.portalUrl)">Open Friend Portal</button>
      </div>
    </div>

    <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(250px,1fr));gap:10px;margin-bottom:10px;">
      <div class="sub-box">
        <label class="field-lbl">Party Transport &amp; Automation Toggles</label>
        <select v-model="state.config.transportMode" class="inp" style="margin-bottom:6px;">
          <option value="auto">Auto (Cloudflare Zero-VPN &rarr; LAN/Tailscale P2P)</option>
          <option value="cloudflare">Cloudflare Relay Only</option>
          <option value="custom_relay">Custom Self-Hosted Relay URL</option>
          <option value="lan_tailscale_only">100% Local LAN / Tailscale Only (Zero Cloud)</option>
          <option value="offline">Offline Solo Mode</option>
        </select>
        <label style="font-size:12px;display:block;margin-bottom:4px;"><input type="checkbox" v-model="state.config.cloudRelayEnabled" /> Enable Zero-Tailscale Cloud Relay</label>
        <label style="font-size:12px;display:block;margin-bottom:4px;"><input type="checkbox" v-model="state.config.watchPartyCloudSyncEnabled" /> Auto-Sync mpv Watch Party Play/Pause/Seek</label>
        <label style="font-size:12px;display:block;margin-bottom:4px;"><input type="checkbox" v-model="state.config.autoConnectOnBoot" /> Auto-Connect Cloud Party on App Startup</label>
        <label style="font-size:12px;display:block;margin-bottom:4px;"><input type="checkbox" v-model="state.config.autoBroadcastPresence" /> Auto-Broadcast Live Game/FPS Presence</label>
        <label style="font-size:12px;display:block;margin-bottom:6px;"><input type="checkbox" v-model="state.config.autoPushEncryptedSyncOnExit" /> Auto-Push Encrypted Sync Bundle on Exit</label>
        <input v-if="state.config.transportMode === 'custom_relay'" v-model="state.config.customRelayBaseUrl" class="inp" style="margin-bottom:6px;" placeholder="https://your-own-relay.workers.dev" />
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:5px;margin-top:4px;">
          <label style="font-size:11px;">
            Turbo Voice STT
            <select v-model="state.config.cloudTurboVoiceMode" class="inp" style="margin-top:2px;padding:4px 6px;font-size:11.2px;">
              <option value="auto_turbo">Auto (Turbo &lt;200ms &rarr; Local Whisper)</option>
              <option value="local_only">100% Local Whisper Only</option>
            </select>
          </label>
          <label style="font-size:11px;">
            Turbo Web Search
            <select v-model="state.config.cloudTurboSearchMode" class="inp" style="margin-top:2px;padding:4px 6px;font-size:11.2px;">
              <option value="auto_turbo">Auto (Turbo Serper/Brave &rarr; Local DDG)</option>
              <option value="local_only">100% Local DuckDuckGo Only</option>
            </select>
          </label>
        </div>
      </div>

      <div class="sub-box">
        <label class="field-lbl">Room Code &amp; Live Presence ({{ state.peers?.length || 0 }} online)</label>
        <div class="btn-row" style="margin-bottom:6px;">
          <button class="btn btn-sm btn-emerald" :disabled="busy" @click="connectRoom">{{ state.connected ? 'Reconnect Room' : 'Connect Live WS' }}</button>
          <button v-if="state.connected" class="btn btn-sm btn-rose" @click="disconnectRoom">Disconnect</button>
          <button class="btn btn-sm btn-cyan" @click="copyShareCode">Copy Invite Code</button>
          <button class="btn btn-sm btn-amber" :disabled="busy" @click="probeRelay">Probe Latency</button>
        </div>
        <div style="display:flex;gap:6px;">
          <input v-model="joinCode" class="inp" placeholder="Paste friend's ucc-cloud:// or ucc-party:// invite link to join..." @keydown.enter="connectRoom" />
          <button class="btn btn-sm btn-pink" :disabled="busy || !joinCode.trim()" @click="connectRoom">Join</button>
        </div>
        <div v-if="probeRes" style="font-size:11.5px;margin-top:6px;opacity:.85;">{{ probeRes.message }}</div>
        <div style="margin-top:8px;padding-top:7px;border-top:1px solid var(--border-subtle);">
          <div style="font-size:11px;font-weight:700;margin-bottom:4px;">Optional CGNAT TURN (TLS 443) &amp; Backup KV Relay</div>
          <input v-model="state.config.customTurnUrl" class="inp" style="margin-bottom:4px;padding:4px 7px;font-size:11.2px;" placeholder="Optional TURN TLS 443 (turns:turn.livekit.cloud:443?transport=tcp)" />
          <div v-if="state.config.customTurnUrl" style="display:grid;grid-template-columns:1fr 1fr;gap:4px;margin-bottom:4px;">
            <input v-model="state.config.customTurnUsername" class="inp" style="padding:4px 7px;font-size:11.2px;" placeholder="TURN Username" />
            <input v-model="turnCred" type="password" class="inp" style="padding:4px 7px;font-size:11.2px;" :placeholder="state.config.hasCustomTurnCredential ? 'TURN Secret saved' : 'TURN Credential'" />
          </div>
          <div style="display:grid;grid-template-columns:125px 1fr auto;gap:4px;align-items:center;">
            <select v-model="state.config.backupKvRelayType" class="inp" style="padding:4px 6px;font-size:11.2px;">
              <option value="none">No Backup KV</option>
              <option value="upstash_redis">Upstash Redis</option>
              <option value="turso_http">Turso SQLite</option>
            </select>
            <input v-if="state.config.backupKvRelayType !== 'none'" v-model="state.config.backupKvRelayUrl" class="inp" style="padding:4px 7px;font-size:11.2px;" placeholder="https://...upstash.io or https://...turso.io" />
            <button v-if="state.config.backupKvRelayType !== 'none'" class="btn btn-sm btn-teal" :disabled="busy" @click="probeBackupKv" title="Test SET/GET round-trip on Upstash Redis or Turso">Test KV</button>
          </div>
          <input v-if="state.config.backupKvRelayType !== 'none'" v-model="backupToken" type="password" class="inp" style="margin-top:4px;padding:4px 7px;font-size:11.2px;" :placeholder="state.config.hasBackupKvToken ? 'Backup Token saved (leave blank to keep)' : 'Upstash / Turso Bearer Token'" />
        </div>
      </div>

      <div class="sub-box">
        <label class="field-lbl">AES-256-GCM E2E Encrypted Save, Journal &amp; Taste Sync</label>
        <select v-model="state.config.syncBackend" class="inp" style="margin-bottom:6px;">
          <option value="auto">Auto (Cloudflare E2E &rarr; Upstash/Turso Backup KV &rarr; Local/Drive Folder)</option>
          <option value="cloudflare">Cloudflare E2E Encrypted Slot Only</option>
          <option value="backup_kv">Backup KV Relay Only (Upstash Redis / Turso SQLite)</option>
          <option value="local_folder">Local / Google Drive / Syncthing Folder Only</option>
          <option value="disabled">Disabled</option>
        </select>
        <input v-model="state.config.localSyncFolder" class="inp" placeholder="Optional Local / Google Drive Sync Folder fallback..." style="margin-bottom:6px;" />
        <input v-model="passphrase" type="password" class="inp" :placeholder="state.config.hasCustomPassphrase ? 'Custom E2E passphrase saved (leave blank to keep)' : 'Optional E2E passphrase (defaults to Room Token)'" style="margin-bottom:6px;" />
        <div style="display:flex;flex-wrap:wrap;gap:8px;font-size:11.3px;margin-bottom:6px;">
          <label><input type="checkbox" v-model="state.config.syncJournalAndRatings" /> Journals &amp; Taste</label>
          <label><input type="checkbox" v-model="state.config.syncCustomizations" /> Customizations</label>
          <label><input type="checkbox" v-model="state.config.syncLudusaviIndex" /> Ludusavi Index</label>
        </div>
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-emerald" :disabled="busy" @click="pushSync('coop_bundle')">Push All</button>
          <button class="btn btn-sm btn-purple" :disabled="busy" @click="pullSync('coop_bundle', false)">Pull All</button>
          <button class="btn btn-sm btn-amber" :disabled="busy" @click="restoreSyncBak('all')">Restore All .bak</button>
          <button class="btn btn-sm btn-cyan" :disabled="busy" @click="saveCfg">Save Settings</button>
        </div>
      </div>
    </div>

    <!-- PER-SLOT INDIVIDUAL E2E SYNC MATRIX -->
    <div class="sub-box" style="font-size:11.5px;">
      <div style="font-weight:700;margin-bottom:6px;">Individual Encrypted Sync Slots (Push / Preview / Pull / Undo Backup Per File)</div>
      <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(275px,1fr));gap:6px;">
        <div v-for="sl in SYNC_SLOTS" :key="sl.id" style="display:flex;justify-content:space-between;align-items:center;gap:6px;padding:5px 8px;background:var(--surface-card);border:1px solid var(--border-subtle);border-radius:7px;">
          <strong>{{ sl.label }}</strong>
          <div class="btn-row" style="gap:3px;">
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="pushSync(sl.id)">Push</button>
            <button class="btn btn-sm btn-cyan" :disabled="busy" @click="pullSync(sl.id, true)">Preview</button>
            <button class="btn btn-sm btn-purple" :disabled="busy" @click="pullSync(sl.id, false)">Pull</button>
            <button class="btn btn-sm btn-amber" :disabled="busy" @click="restoreSyncBak(sl.id)">Undo</button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.sub-box { background: var(--surface-row); border: 1px solid var(--border-subtle); border-radius: 10px; padding: 10px; }
.field-lbl { display: block; font-size: 11.5px; font-weight: 700; margin-bottom: 5px; }
.inp { width: 100%; background: var(--surface-card); color: var(--text-primary); border: 1px solid var(--border-subtle); border-radius: 8px; padding: 6px 8px; font-size: 12px; }
.badge-pill { font-size: 11px; font-weight: 700; padding: 3px 9px; border-radius: 999px; border: 1px solid var(--border-subtle); background: var(--surface-row); }
</style>
