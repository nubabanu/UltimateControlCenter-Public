<script setup>
import { ref, computed, watch, onMounted, onUnmounted } from 'vue';
import {
  store, api, notify, quickAutoTuneAndLaunch, installOwnedGame, openExternalUrl, navigateToFeature
} from '../stores/appStore';
import BreezeIcon from '../components/BreezeIcon.vue';
import { askConfirm } from '../composables/useConfirm';
import CloudPartySyncPanel from '../components/CloudPartySyncPanel.vue';
import { useViewPref } from '../utils/viewPrefs';

const section = useViewPref('friendsHub', 'section', 'watch'); // watch | games | room
const dash = ref(null);
const includeRoomInvite = ref(false);
const includeExeAccess=ref(false);
const packExporting=ref(false);
const busy = ref(false);
let pollTimer = null;

// Room / Join state
const nicknameInput = ref('');
const joinInviteInput = ref('');
const friendPackInputRef = ref(null);
const quickFriendExeName = ref('');
const quickFriendExeBusy = ref(false);
const quickFriendExeResult = ref(null);
const tailscalePeersData = ref(null);
const tailscaleBusy = ref(false);
const tailscalePingBusy = ref('');
const taildropBusy = ref(false);

async function scanTailnetFriends() {
  if (tailscaleBusy.value) return;
  tailscaleBusy.value = true;
  try {
    const r = await api('/api/party/tailscale/peers');
    if (r) tailscalePeersData.value = r;
    notify(r?.message || 'Scanned Tailscale mesh peers.', !r?.ok);
  } finally {
    tailscaleBusy.value = false;
  }
}

async function pingTailnetPeer(p) {
  const target = p?.ipv4 || p?.hostName || '';
  if (!target || tailscalePingBusy.value) return;
  tailscalePingBusy.value = target;
  try {
    const r = await api('/api/party/tailscale/ping', { peer: target });
    if (r?.connectionMode && p) p.connectionMode = r.connectionMode;
    if (typeof r?.latencyMs === 'number' && p) p.latencyMs = r.latencyMs;
    notify(r?.message || `Pinged ${target}.`, !r?.ok);
  } finally {
    tailscalePingBusy.value = '';
  }
}

async function useTailnetPeerIp(p) {
  const ip = p?.ipv4 || p?.hostName || '';
  if (!ip) return;
  joinInviteInput.value = ip;
  try { await navigator.clipboard.writeText(ip); } catch {}
  notify(`Copied Tailscale peer IP ${ip} & filled room connection input.`);
}

async function receiveTaildropFiles() {
  if (taildropBusy.value) return;
  taildropBusy.value = true;
  try {
    const r = await api('/api/party/tailscale/taildrop-receive', {});
    notify(r?.message || 'Checked incoming Taildrop files.', !r?.ok);
  } finally {
    taildropBusy.value = false;
  }
}

// Watch Party state
const watchDomain = ref('film'); // film | tv | custom
const selectedFilmId = ref('');
const selectedTvId = ref('');
const tvEpisodes = ref([]);
const selectedTvEpisodePath = ref('');
const customVideoPath = ref('');
const myAudioTrackId = ref(0);
const mySubTrackId = ref(0);
const joinWatchMode = ref('stream'); // stream | local
const streamTranscode = ref(false);
const seekSliderSec = ref(0);
const isSeekingSlider = ref(false);

// Play Games Together state
const sharedLib = ref(null);
const compareBusy = ref(false);
const customRelayPortsCsv = ref('27015, 7777, 14242, 6112, 47624, 2302');
const sunshineState = ref(null);

// Wave 3 + Wave 5: Multi-Peer WebRTC Mesh (STUN/TURN TLS 443) + LiveKit Cloud SFU 60 FPS Stream & Party Voice Chat
const rtcActive = ref(false);
const rtcSharingScreen = ref(false);
const rtcMicMuted = ref(false);
const rtcTopologyActive = ref('standby'); // standby | livekit_sfu | p2p_mesh
const rtcStatusNote = ref('Standby — 1-click Zero-Tailscale WebRTC Voice & 60 FPS Movie/Game Stream');
const rtcRemoteStreamActive = ref(false);
const rtcRemoteVolume = ref(100);
const remoteRtcVideoEl = ref(null);
const remoteAudioContainerEl = ref(null);
let rtcPeerConns = new Map();
let rtcPendingIceByPeer = new Map();
let rtcPeerAudioEls = new Map();
let livekitRoom = null;
let livekitAttachedEls = [];
let rtcLocalMicStream = null;
let rtcLocalScreenStream = null;
let rtcIceConfigCache = null;
let rtcSignalPollTimer = null;
let rtcSelfPeerId = '';
let rtcGeneration = 0;
let dashboardGeneration = 0;
let roomGeneration=0;
const switchingRoom=ref(false);
const rtcConnecting=ref(false);
let rtcMounted = true;
function inMesh(generation) {
  return rtcMounted && generation === rtcGeneration && rtcActive.value && rtcTopologyActive.value === 'p2p_mesh' && !livekitRoom;
}

// Wave 3: Sequential Private MonoTorrent Piece Streamer & 1-Click Co-Op / Turkish Patch Packs (ucc-pack://)
const seqMagnetOrTorrent = ref('');
const seqStreamStatus = ref([]);
const seqActive = ref(false);
const seqPending=ref(false);
const packGameId = ref('');
const packKind = ref('coop_mod');
const packTitleInput = ref('');
const packShareUriOut = ref('');
const packInstallInput = ref('');
const installedPacks = ref([]);
const cloudSharedPacks = ref([]);
const peerVoiceStates = ref({});
const packBusy = ref(false);

const installedGamesForPacks = computed(() =>
  (store.games || []).filter(g => g.isInstalled !== false && !g.isHidden).sort((a, b) => (a.name || '').localeCompare(b.name || ''))
);

async function loadCloudSharedPacks() {
  try {
    const r = await api('/api/party/cloud-packs');
    if (r?.ok) {
      cloudSharedPacks.value = r.packs || r.items || [];
    }
  } catch {}
}

async function deleteCloudSharedPack(packId) {
  if (!packId) return;
  packBusy.value = true;
  try {
    const r = await api('/api/party/cloud-packs/delete', { packId });
    notify(r?.message || 'Removed pack from Cloud Room.', !r?.ok);
    await loadCloudSharedPacks();
  } finally {
    packBusy.value = false;
  }
}

async function installCloudSharedPack(pk) {
  const uri = String(pk?.shareUri || pk?.packUri || pk?.uri || pk?.packId || '').trim();
  if (!uri) return;
  packInstallInput.value = uri;
  await installFriendCoopPack();
}

function publishPartyVoiceState(active, muted = rtcMicMuted.value, topology = rtcTopologyActive.value) {
  api('/api/party/voice-state', {
    active: !!active,
    muted: !!muted,
    topology: topology || 'standby'
  }).catch(() => {});
}

function getPeerVoiceBadge(peer) {
  if (!peer) return null;
  const byId = peer.peerId ? peerVoiceStates.value[peer.peerId] : null;
  if (byId && byId.active) return byId;
  const nick = String(peer.nickname || '').trim().toLowerCase();
  if (nick) {
    for (const [k, v] of Object.entries(peerVoiceStates.value)) {
      if (v?.active && (k.toLowerCase() === nick || String(v.nickname || '').toLowerCase() === nick)) {
        return v;
      }
    }
  }
  return null;
}

async function syncPartyLobbyNow() {
  const r = await api('/api/party/lobby-sync', {});
  if (r?.dashboard) dash.value = r.dashboard;
  else await loadPartyDash();
  notify(r?.message || 'Synced live lobby & room state with connected peers!');
}

let streamGeneration=0;
async function loadTransfers(){
  const stamp=++streamGeneration;
  try {
    const ts=await api('/api/party/watch/torrent-status');
    if(stamp!==streamGeneration || !ts?.ok)return;
    seqStreamStatus.value=ts.sessions||[];
    seqActive.value=!!ts.running || seqStreamStatus.value.length>0;
  }catch{ /* Keep the last Stop button when a poll fails. */ }
}
async function loadInstalledCoopPacks() {
  const polling=loadTransfers();
  try {
    const r=await api('/api/party/packs');
    if(r?.ok)installedPacks.value=r.installedPacks||[];
  }catch{}
  await polling;
}
async function stopSequential() {
  ++streamGeneration;
  const r=await api('/api/party/watch/torrent-stop',{});
  if(r?.ok){seqActive.value=false;seqStreamStatus.value=[];}
  notify(r?.message || 'Check stream transfers.',!r?.ok);
  await loadTransfers();
}
async function startTransfer(action,data){
  if(seqPending.value||seqActive.value)return;
  seqPending.value=true;
  busy.value=true;
  const stamp=++streamGeneration;
  try {
    if (!['torrent-host', 'torrent-join'].includes(action)) throw new Error('Unsupported transfer request.');
    const r=action==='torrent-host'
      ? await api('/api/party/watch/torrent-host',data)
      : await api('/api/party/watch/torrent-join',data);
    if(stamp!==streamGeneration)return;
    seqActive.value=!!r?.ok;
    notify(r?.message || 'Check the stream status.',!r?.ok);
  } catch(e) {
    if(stamp===streamGeneration)seqActive.value=true;
    notify(e?.message||'Stream state unavailable. Use Stop transfers if needed.',true);
  } finally {
    seqPending.value=false;
    busy.value=false;
    await Promise.all([loadPartyDash(),loadTransfers()]);
  }
}
async function hostSequentialTorrentStream() {
  const epoch=roomGeneration;
  if(switchingRoom.value || !dash.value?.p2pServerEnabled || dash.value.localOnly || busy.value)return;
  let filePath=customVideoPath.value, title='';
  if(watchDomain.value==='film'){
    const f=localFilms.value.find(x=>x.id===selectedFilmId.value);
    filePath=f?.filePath;
    title=f?.title||'';
  } else if(watchDomain.value==='tv')filePath=selectedTvEpisodePath.value;
  if(!filePath){notify('Choose a local video.',true);return;}
  if(!(await askConfirm('Share '+filePath+' with room participants? This opens peer connections, shares connection details and may trigger Windows Firewall. Stop transfers disconnects peers.','Share this video?')))return;
  if(!rtcMounted || !dash.value?.p2pServerEnabled || epoch!==roomGeneration || switchingRoom.value)return;
  await startTransfer('torrent-host',{filePath,title,autoLaunchMpv:true});
}
async function joinSequentialTorrentStream() {
  const epoch=roomGeneration;
  if(switchingRoom.value || dash.value?.localOnly || busy.value)return;
  const magnetOrTorrent=seqMagnetOrTorrent.value.trim();
  if(!(await askConfirm('Joining receives and sends video pieces to peers, stores them locally and shares connection details. Windows may ask for network access.','Join a peer-to-peer stream?')))return;
  if(!rtcMounted || epoch!==roomGeneration || switchingRoom.value || seqMagnetOrTorrent.value.trim()!==magnetOrTorrent)return;
  await startTransfer('torrent-join',{magnetOrTorrent,autoLaunchMpv:true});
}

async function createAndShareCoopPack() {
  const g = installedGamesForPacks.value.find(x => x.id === packGameId.value) || installedGamesForPacks.value[0];
  if (!g) { notify('Select an installed game first.', true); return; }
  packBusy.value = true;
  try {
    const r = await api('/api/party/packs/create', {
      gameName: g.name,
      gameDir: g.dir || g.installDir || '',
      kind: packKind.value,
      title: packTitleInput.value.trim() || '',
      uploadToCloudRelay: true
    });
    notify(r?.message || 'Pack created.', !r?.ok);
    if (r?.ok && r.shareUri) {
      packShareUriOut.value = r.shareUri;
      try { await navigator.clipboard.writeText(r.shareUri); } catch {}
    }
    if (r?.ok) {
      await loadCloudSharedPacks();
    }
  } finally {
    packBusy.value = false;
  }
}

async function installFriendCoopPack() {
  if (!packInstallInput.value.trim()) { notify('Paste a ucc-pack:// link or .ucc-pack path first.', true); return; }
  packBusy.value = true;
  try {
    const r = await api('/api/party/packs/install', { packUriOrPath: packInstallInput.value.trim() });
    notify(r?.message || 'Pack installed!', !r?.ok);
    if (r?.ok) {
      packInstallInput.value = '';
      await loadInstalledCoopPacks();
    }
  } finally {
    packBusy.value = false;
  }
}

async function rollbackCoopPack(packId) {
  packBusy.value = true;
  try {
    const r = await api('/api/party/packs/rollback', { packId });
    notify(r?.message || 'Rolled back pack!', !r?.ok);
    await loadInstalledCoopPacks();
  } finally {
    packBusy.value = false;
  }
}

async function ensureRtcIceConfig() {
  if (rtcIceConfigCache && rtcSelfPeerId) return rtcIceConfigCache;
  const r = await api('/api/party/webrtc/ice-config').catch(() => null);
  if (r?.selfPeerId) rtcSelfPeerId = r.selfPeerId;
  rtcIceConfigCache = r?.iceServers || [{ urls: ['stun:stun.cloudflare.com:3478'] }];
  return rtcIceConfigCache;
}

function getNormalizedVolume() {
  return Math.max(0, Math.min(1, rtcRemoteVolume.value / 100));
}

function attachPeerAudioStream(peerId, stream) {
  if (!remoteAudioContainerEl.value || !stream) return;
  let audioEl = rtcPeerAudioEls.get(peerId);
  if (!audioEl) {
    audioEl = document.createElement('audio');
    audioEl.autoplay = true;
    audioEl.playsInline = true;
    audioEl.dataset.peerId = peerId;
    remoteAudioContainerEl.value.appendChild(audioEl);
    rtcPeerAudioEls.set(peerId, audioEl);
  }
  if (audioEl.srcObject !== stream) {
    audioEl.srcObject = stream;
  }
  audioEl.volume = getNormalizedVolume();
  audioEl.play?.().catch(() => {});
}

function removePeerConn(peerId) {
  const pc = rtcPeerConns.get(peerId);
  if (pc) {
    rtcPeerConns.delete(peerId);
    try { pc.close(); } catch {}
  }
  rtcPendingIceByPeer.delete(peerId);
  const audioEl = rtcPeerAudioEls.get(peerId);
  if (audioEl) {
    try { audioEl.srcObject = null; audioEl.remove(); } catch {}
    rtcPeerAudioEls.delete(peerId);
  }
}

function syncLocalTracksontoPeerConn(pc) {
  const existingTracks = new Set(pc.getSenders().map(s => s.track).filter(Boolean));
  let added = false;
  if (rtcLocalMicStream) {
    for (const tr of rtcLocalMicStream.getTracks()) {
      if (!existingTracks.has(tr)) {
        pc.addTrack(tr, rtcLocalMicStream);
        added = true;
      }
    }
  }
  if (rtcLocalScreenStream) {
    for (const tr of rtcLocalScreenStream.getTracks()) {
      if (!existingTracks.has(tr)) {
        pc.addTrack(tr, rtcLocalScreenStream);
        added = true;
      }
    }
  }
  return added;
}

function getOrCreatePeerConn(remotePeerId) {
  if (!inMesh(rtcGeneration)) return null;
  const peerId = String(remotePeerId || '').trim();
  if (!peerId || (rtcSelfPeerId && peerId === rtcSelfPeerId)) return null;
  if (rtcPeerConns.has(peerId)) {
    const existingPc = rtcPeerConns.get(peerId);
    syncLocalTracksontoPeerConn(existingPc);
    return existingPc;
  }
  const pc = new RTCPeerConnection({ iceServers: rtcIceConfigCache || [{ urls: ['stun:stun.cloudflare.com:3478'] }] });
  syncLocalTracksontoPeerConn(pc);

  const generation=rtcGeneration;
  const current=()=>inMesh(generation) && rtcPeerConns.get(peerId)===pc;
  pc.onicecandidate = (ev) => {
    if(!current())return;
    if (ev.candidate) {
      api('/api/party/webrtc/signal', {
        signalType: 'ice',
        targetPeerId: peerId,
        sdpOrCandidate: ev.candidate.toJSON ? ev.candidate.toJSON() : ev.candidate
      }).catch(() => {});
    }
  };
  pc.ontrack = (ev) => {
    if(!current())return;
    const stream = ev.streams?.[0] || new MediaStream([ev.track]);
    const hasVideo = ev.track?.kind === 'video' || stream.getVideoTracks().length > 0;
    if (hasVideo) {
      rtcRemoteStreamActive.value = true;
      if (remoteRtcVideoEl.value) {
        remoteRtcVideoEl.value.srcObject = stream;
        remoteRtcVideoEl.value.volume = getNormalizedVolume();
        remoteRtcVideoEl.value.play?.().catch(() => {});
      }
    }
    if (ev.track?.kind === 'audio' && (!hasVideo || remoteRtcVideoEl.value?.srcObject !== stream)) {
      attachPeerAudioStream(peerId, stream);
    }
  };
  pc.onconnectionstatechange = () => {
    if(!current())return;
    if (pc.connectionState === 'closed' || pc.connectionState === 'failed') {
      removePeerConn(peerId);
    }
  };
  rtcPeerConns.set(peerId, pc);
  return pc;
}

async function flushQueuedIceCandidates(peerId, pc) {
  const queued = rtcPendingIceByPeer.get(peerId);
  if (!queued?.length || !pc?.remoteDescription?.type) return;
  rtcPendingIceByPeer.delete(peerId);
  for (const cand of queued) {
    try { await pc.addIceCandidate(new RTCIceCandidate(cand)); } catch {}
  }
}

async function sendOfferToPeer(remotePeerId) {
  const generation = rtcGeneration;
  if (!inMesh(generation)) return false;
  const peerId = String(remotePeerId || '').trim();
  if (!peerId || (rtcSelfPeerId && peerId === rtcSelfPeerId)) return false;
  const pc = getOrCreatePeerConn(peerId);
  if (!pc) return false;
  syncLocalTracksontoPeerConn(pc);
  const offer = await pc.createOffer({ offerToReceiveAudio: true, offerToReceiveVideo: true });
  if (!inMesh(generation)) return false;
  await pc.setLocalDescription(offer);
  if (!inMesh(generation)) return false;
  await api('/api/party/webrtc/signal', {
    signalType: 'offer',
    targetPeerId: peerId,
    mediaKind: rtcSharingScreen.value ? 'screen_60fps_and_voice' : 'voice_only',
    sdpOrCandidate: { type: offer.type, sdp: offer.sdp }
  });
  return true;
}

async function fetchActiveRemotePeerIds() {
  const ids = new Set();
  const selfIds = new Set([rtcSelfPeerId, dash.value?.machinePeerId].filter(Boolean));
  try {
    const cs = await api('/api/ecosystem/cloud-party/status').catch(() => null);
    if (cs?.peerId) {
      rtcSelfPeerId = cs.peerId;
      selfIds.add(cs.peerId);
    }
    for (const p of (cs?.peers || [])) {
      const pid = String(p.peerId || p.peer_id || '').trim();
      if (pid && !selfIds.has(pid)) ids.add(pid);
    }
  } catch {}
  for (const p of (dash.value?.connectedPeers || [])) {
    const pid = String(p.peerId || '').trim();
    if (pid && !selfIds.has(pid)) ids.add(pid);
  }
  return [...ids];
}

async function ensureMeshOffersForNewPeers() {
  if (!rtcActive.value || rtcTopologyActive.value !== 'p2p_mesh' || livekitRoom) return;
  const generation=rtcGeneration;
  const remotePeers = await fetchActiveRemotePeerIds();
  for (const remotePeerId of remotePeers) {
    if(!inMesh(generation))return;
    if (!rtcPeerConns.has(remotePeerId)) {
      try { await sendOfferToPeer(remotePeerId); } catch {}
    }
  }
}

async function pollWebRtcSignals() {
  const generation = rtcGeneration;
  try {
    const r = await api('/api/party/webrtc/signals');
    if (!rtcMounted || generation !== rtcGeneration) return;
    if (r?.selfPeerId) rtcSelfPeerId = r.selfPeerId;
    for (const sig of (r?.signals || [])) {
      const sigFromId = String(sig.fromPeerId || sig.peerId || '').trim();
      const isSelfSig = Boolean(sigFromId && rtcSelfPeerId && sigFromId === rtcSelfPeerId);

      if (sig.type === 'voice_state') {
        if (!isSelfSig) {
          const key = sigFromId || String(sig.fromNickname || sig.nickname || 'peer').trim();
          if (key) {
            peerVoiceStates.value = {
              ...peerVoiceStates.value,
              [key]: {
                active: sig.active !== false,
                muted: !!sig.muted,
                topology: sig.topology || 'p2p_mesh',
                nickname: sig.fromNickname || sig.nickname || ''
              }
            };
          }
        }
        continue;
      }

      if (sig.type === 'pack_shared') {
        await loadCloudSharedPacks();
        if (!isSelfSig) {
          notify(sig.message || `${sig.fromNickname || 'Friend'} shared a Co-Op Pack in your Cloud Room!`);
        }
        continue;
      }

      if (sig.type === 'lobby_sync') {
        await loadPartyDash();
        if (!isSelfSig && sig.message) notify(sig.message);
        continue;
      }

      if (sig.type !== 'webrtc_signal') continue;
      const fromId = sigFromId;
      if (!fromId || isSelfSig) continue;

      if (sig.signalType === 'sfu_room_ready') {
        rtcStatusNote.value = `${sig.fromNickname || 'Host'} started LiveKit SFU Watch Party — click Join Party Voice or Share 60 FPS Window to connect!`;
        continue;
      }
      if (!inMesh(generation)) continue;

      if (sig.signalType === 'stream_ended') {
        removePeerConn(fromId);
        if (rtcPeerConns.size === 0) rtcRemoteStreamActive.value = false;
        continue;
      }

      if (sig.signalType === 'stream_ready') {
        if (rtcActive.value && rtcTopologyActive.value === 'p2p_mesh' && !rtcPeerConns.has(fromId)) {
          await ensureRtcIceConfig();
          if (!inMesh(generation)) return;
          await sendOfferToPeer(fromId);
        }
        continue;
      }

      await ensureRtcIceConfig();
      if (!inMesh(generation)) return;
      if (sig.signalType === 'offer' && sig.sdpOrCandidate) {
        const pc = getOrCreatePeerConn(fromId);
        if (!pc) continue;
        if (pc.signalingState !== 'stable') {
          const polite = !rtcSelfPeerId || rtcSelfPeerId.localeCompare(fromId) < 0;
          if (!polite) continue;
          await pc.setLocalDescription({ type: 'rollback' }).catch(() => {});
        }
        await pc.setRemoteDescription(new RTCSessionDescription(sig.sdpOrCandidate));
        await flushQueuedIceCandidates(fromId, pc);
        const ans = await pc.createAnswer();
        if (!inMesh(generation)||rtcPeerConns.get(fromId)!==pc) return;
        await pc.setLocalDescription(ans);
        if (!inMesh(generation)) return;
        await api('/api/party/webrtc/signal', {
          signalType: 'answer',
          targetPeerId: fromId,
          sdpOrCandidate: { type: ans.type, sdp: ans.sdp }
        });
        if (!inMesh(generation)) return;
        rtcStatusNote.value = `Connected live P2P WebRTC with ${sig.fromNickname || 'Friend'} (${rtcPeerConns.size} peer${rtcPeerConns.size === 1 ? '' : 's'})!`;
      } else if (sig.signalType === 'answer' && sig.sdpOrCandidate) {
        const pc = rtcPeerConns.get(fromId);
        if (pc && pc.signalingState === 'have-local-offer') {
          await pc.setRemoteDescription(new RTCSessionDescription(sig.sdpOrCandidate));
          await flushQueuedIceCandidates(fromId, pc);
          if(!inMesh(generation)||rtcPeerConns.get(fromId)!==pc)return;
          rtcStatusNote.value = `WebRTC stream & voice live with ${sig.fromNickname || 'Friend'} (${rtcPeerConns.size} peer${rtcPeerConns.size === 1 ? '' : 's'})!`;
        }
      } else if (sig.signalType === 'ice' && sig.sdpOrCandidate) {
        const pc = rtcPeerConns.get(fromId);
        if (pc && pc.remoteDescription && pc.remoteDescription.type) {
          try { await pc.addIceCandidate(new RTCIceCandidate(sig.sdpOrCandidate)); } catch {}
        } else {
          const q = rtcPendingIceByPeer.get(fromId) || [];
          q.push(sig.sdpOrCandidate);
          rtcPendingIceByPeer.set(fromId, q);
        }
      }
    }
  } catch {}
}

async function connectLiveKitSfuSession(topo, withScreen60Fps) {
  const generation=rtcGeneration;
  if (livekitRoom) {
    const prior=livekitRoom;
    livekitRoom=null;
    try { await prior.disconnect(); } catch {}
  }
  const { Room, RoomEvent, Track } = await import('livekit-client');
  if(!rtcMounted || generation!==rtcGeneration)return;
  const room = new Room({ adaptiveStream: true, dynacast: true });
  livekitRoom=room;
  const current=()=>rtcMounted && generation===rtcGeneration && livekitRoom===room;
  function verifyRoom(){
    if(current()) return true;
    try{Promise.resolve(room.disconnect()).catch(()=>{});}catch{}
    return false;
  }

  room.on(RoomEvent.TrackSubscribed, (track) => {
    if(!current())return;
    if (track.kind === Track.Kind.Video || track.kind === 'video') {
      rtcRemoteStreamActive.value = true;
      if (remoteRtcVideoEl.value) {
        track.attach(remoteRtcVideoEl.value);
        remoteRtcVideoEl.value.volume = getNormalizedVolume();
        remoteRtcVideoEl.value.play?.().catch(() => {});
      }
    } else if (track.kind === Track.Kind.Audio || track.kind === 'audio') {
      const el = track.attach();
      el.autoplay = true;
      el.volume = getNormalizedVolume();
      if (remoteAudioContainerEl.value) remoteAudioContainerEl.value.appendChild(el);
      livekitAttachedEls.push(el);
      el.play?.().catch(() => {});
    }
  });

  room.on(RoomEvent.TrackUnsubscribed, (track) => {
    if(!current())return;
    const detached = track.detach();
    for (const el of detached) {
      if (el !== remoteRtcVideoEl.value) {
        try { el.remove(); } catch {}
        livekitAttachedEls = livekitAttachedEls.filter(x => x !== el);
      }
    }
    const stillHasVideo = [...room.remoteParticipants.values()].some(p =>
      [...p.videoTrackPublications.values()].some(pub => pub.isSubscribed && pub.track)
    );
    if (!stillHasVideo) rtcRemoteStreamActive.value = false;
  });

  room.on(RoomEvent.Disconnected, () => {
    if (!current())return;
    livekitRoom=null;
    stopWebRtcPartySession();
  });
  await room.connect(topo.livekitUrl, topo.token);
  if(!verifyRoom())return;

  if (rtcLocalMicStream) {
    for (const audioTrack of rtcLocalMicStream.getAudioTracks()) {
      audioTrack.enabled = !rtcMicMuted.value;
      await room.localParticipant.publishTrack(audioTrack, {
        name: 'party-mic',
        source: Track.Source.Microphone
      });
      if(!verifyRoom())return;
    }
  }

  if (withScreen60Fps && rtcLocalScreenStream) {
    const maxFps = Number(topo.maxFps || 60);
    const maxBitrate = Number(topo.maxBitrateKbps || 8000) * 1000;
    for (const videoTrack of rtcLocalScreenStream.getVideoTracks()) {
      await room.localParticipant.publishTrack(videoTrack, {
        name: 'party-screen-60fps',
        source: Track.Source.ScreenShare,
        simulcast: false,
        videoEncoding: { maxBitrate, maxFramerate: maxFps }
      });
      if(!verifyRoom())return;
    }
    for (const sysAudioTrack of rtcLocalScreenStream.getAudioTracks()) {
      await room.localParticipant.publishTrack(sysAudioTrack, {
        name: 'party-screen-audio',
        source: Track.Source.ScreenShareAudio
      });
      if(!verifyRoom())return;
    }
  }

  if(!verifyRoom())return;
  rtcActive.value = true;
  rtcTopologyActive.value = 'livekit_sfu';
  publishPartyVoiceState(true, rtcMicMuted.value, 'livekit_sfu');
  api('/api/party/webrtc/signal', {
    signalType: 'sfu_room_ready',
    targetPeerId: '',
    mediaKind: withScreen60Fps ? 'screen_60fps_and_voice' : 'voice_only',
    sdpOrCandidate: { roomName: topo.roomName || '' }
  }).catch(() => {});

  rtcStatusNote.value = withScreen60Fps
    ? `LiveKit Cloud SFU active (${maxFpsLabel(topo)} FPS 1-Upload Multi-Friend Stream + Spatial Voice)!`
    : `Connected to LiveKit Cloud SFU Party Voice (${topo.roomName || 'room'})!`;
  notify(rtcStatusNote.value);
}

function maxFpsLabel(topo) {
  return Number(topo?.maxFps || 60);
}

async function startWebRtcPartySession(withScreen60Fps = false) {
  if(!rtcMounted || !dash.value || dash.value.localOnly || rtcConnecting.value || switchingRoom.value)return;
  if(withScreen60Fps && !navigator.mediaDevices?.getDisplayMedia){notify('Screen sharing is unavailable.',true);return;}
  if(rtcActive.value || livekitRoom || rtcLocalMicStream || rtcLocalScreenStream)stopWebRtcPartySession();
  rtcConnecting.value=true;
  const generation=++rtcGeneration;
  const stopped=()=>!rtcMounted || generation!==rtcGeneration;
  try {
    await ensureRtcIceConfig();
    if (stopped()) return;
    if (!rtcLocalMicStream && navigator.mediaDevices?.getUserMedia) {
      const requestedMic = await navigator.mediaDevices.getUserMedia({
        audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true },
        video: false
      }).catch(() => null);
      if (stopped()) { requestedMic?.getTracks().forEach(t=>t.stop()); return; }
      rtcLocalMicStream = requestedMic;
    }
    if(!rtcLocalMicStream?.getAudioTracks().length)throw Error('Microphone unavailable. No voice session started.');
    if (rtcLocalMicStream) {
      rtcLocalMicStream.getAudioTracks().forEach(t => { t.enabled = !rtcMicMuted.value; });
    }
    if (withScreen60Fps && !navigator.mediaDevices?.getDisplayMedia)throw Error('Screen sharing is unavailable.');
    if (withScreen60Fps && navigator.mediaDevices?.getDisplayMedia) {
      if (rtcLocalScreenStream) {
        rtcLocalScreenStream.getTracks().forEach(t => t.stop());
      }
      const requestedScreen = await navigator.mediaDevices.getDisplayMedia({
        video: { frameRate: { ideal: 60, max: 60 }, width: { ideal: 1920 }, height: { ideal: 1080 } },
        audio: true
      });
      if (stopped()) { requestedScreen.getTracks().forEach(t=>t.stop()); return; }
      rtcLocalScreenStream = requestedScreen;
      rtcSharingScreen.value = true;
      if (!requestedScreen.getVideoTracks().length)throw Error('No screen selected.');
      requestedScreen.getVideoTracks()[0].addEventListener('ended', () => {
        if (stopped() || requestedScreen!==rtcLocalScreenStream)return;
        rtcLocalScreenStream=null;
        requestedScreen.getTracks().forEach(t=>t.stop());
        rtcSharingScreen.value = false;
      });
    }

    const remotePeerIds = await fetchActiveRemotePeerIds();
    if (stopped()) return;
    const expectedPeers = Math.max(2, remotePeerIds.length + 1);
    const myNick = dash.value?.nickname || nicknameInput.value || 'Host';
    const topo = await api('/api/wave5/watch-party/resolve-topology', {
      expectedPeers,
      nickname: myNick
    }).catch(() => null);

    const sfuAvailable = Boolean((topo?.sfuAvailable || topo?.sfuUsed) && topo?.livekitUrl && topo?.token);
    if (stopped()) return;
    if (sfuAvailable) {
      for (const pid of [...rtcPeerConns.keys()]) removePeerConn(pid);
      await connectLiveKitSfuSession(topo, withScreen60Fps);
      return;
    }

    // Fallback: Per-Peer P2P Mesh over Cloudflare TURN TLS 443 (keyed strictly by remotePeerId, NEVER '__room__')
    if (livekitRoom) {
      try { await livekitRoom.disconnect(); } catch {}
      livekitRoom = null;
    }
    if (stopped()) return;
    rtcActive.value = true;
    rtcTopologyActive.value = 'p2p_mesh';
    publishPartyVoiceState(true, rtcMicMuted.value, 'p2p_mesh');

    let offeredCount = 0;
    for (const remotePeerId of remotePeerIds) {
      if (stopped()) return;
      if (await sendOfferToPeer(remotePeerId)) offeredCount++;
    }

    if (stopped()) return;
    await api('/api/party/webrtc/signal', {
      signalType: 'stream_ready',
      targetPeerId: '',
      mediaKind: withScreen60Fps ? 'screen_60fps_and_voice' : 'voice_only',
      sdpOrCandidate: null
    }).catch(() => {});

    if (stopped()) return;
    if (!rtcSignalPollTimer) rtcSignalPollTimer = setInterval(pollWebRtcSignals, 950);
    rtcStatusNote.value = withScreen60Fps
      ? `Broadcasting 60 FPS WebRTC Video + Audio & Party Voice over Cloudflare TURN TLS 443 (${offeredCount} peer${offeredCount === 1 ? '' : 's'} dialed)!`
      : `Party Voice Chat active over P2P Mesh (${offeredCount} peer${offeredCount === 1 ? '' : 's'} dialed — auto-dials joining friends)!`;
    notify(rtcStatusNote.value);
  } catch (err) {
    if(!stopped()){
      stopWebRtcPartySession();
      notify(err?.message || 'Voice connection failed.', true);
    }
  } finally { if(!stopped())rtcConnecting.value=false; }
}

function toggleRtcMicMute() {
  rtcMicMuted.value = !rtcMicMuted.value;
  if (rtcLocalMicStream) {
    rtcLocalMicStream.getAudioTracks().forEach(t => { t.enabled = !rtcMicMuted.value; });
  }
  if (rtcActive.value) {
    publishPartyVoiceState(true, rtcMicMuted.value, rtcTopologyActive.value);
  }
}

function updateRtcRemoteVolume() {
  const vol = getNormalizedVolume();
  if (remoteRtcVideoEl.value) {
    remoteRtcVideoEl.value.volume = vol;
  }
  for (const el of rtcPeerAudioEls.values()) {
    el.volume = vol;
  }
  for (const el of livekitAttachedEls) {
    el.volume = vol;
  }
}

function stopWebRtcPartySession() {
  rtcGeneration++;
  rtcConnecting.value=false;
  const wasActive = rtcActive.value;
  const hadP2p = rtcPeerConns.size > 0;
  for (const pid of [...rtcPeerConns.keys()]) {
    removePeerConn(pid);
  }
  rtcPeerConns.clear();
  rtcPendingIceByPeer.clear();

  if (livekitRoom) {
    const rm = livekitRoom;
    livekitRoom = null;
    try { Promise.resolve(rm.disconnect()).catch(()=>{}); } catch {}
  }
  for (const el of livekitAttachedEls) {
    try { el.srcObject = null; el.remove(); } catch {}
  }
  livekitAttachedEls = [];

  if (hadP2p) {
    api('/api/party/webrtc/signal', {
      signalType: 'stream_ended',
      targetPeerId: '',
      sdpOrCandidate: null
    }).catch(() => {});
  }

  if (rtcLocalMicStream) { rtcLocalMicStream.getTracks().forEach(t => t.stop()); rtcLocalMicStream = null; }
  if (rtcLocalScreenStream) { rtcLocalScreenStream.getTracks().forEach(t => t.stop()); rtcLocalScreenStream = null; }
  if (remoteRtcVideoEl.value) {
    try { remoteRtcVideoEl.value.srcObject = null; } catch {}
  }
  rtcActive.value = false;
  rtcTopologyActive.value = 'standby';
  rtcSharingScreen.value = false;
  rtcRemoteStreamActive.value = false;
  rtcStatusNote.value = 'Disconnected WebRTC Voice & Screen-Share.';
  if (wasActive) {
    publishPartyVoiceState(false, rtcMicMuted.value, 'standby');
  }
}

const localFilms = computed(() =>
  (store.films || []).slice().sort((a, b) => (a.title || '').localeCompare(b.title || ''))
);

const tvList = ref([]);

async function loadTvList() {
  try {
    const r = await api('/api/tvseries/list?rescan=0');
    const arr = r?.series || r?.items || [];
    tvList.value = arr.filter(s => (s.localEpisodeCount || 0) > 0 || s.localFolder);
  } catch {}
}

async function loadTvEpisodesForSeries(sid) {
  if (!sid) {
    tvEpisodes.value = [];
    selectedTvEpisodePath.value = '';
    return;
  }
  try {
    const r = await api(`/api/party/tv-episodes?seriesId=${encodeURIComponent(sid)}`);
    if (r?.ok) {
      tvEpisodes.value = r.episodes || [];
      selectedTvEpisodePath.value = r.recommendedFilePath || (tvEpisodes.value[0]?.filePath || '');
    }
  } catch {}
}

watch(selectedTvId, sid => {
  loadTvEpisodesForSeries(sid);
});

async function togglePartyServer(enabled, startWithUcc = false) {
  if(busy.value) return;
  busy.value = true;
  try {
    const r = await api('/api/party/server-toggle', { enabled, startWithUcc });
    ++dashboardGeneration;
    if(!r?.ok) throw Error(r?.message || 'Room Server unavailable.');
    if(r.p2pServerEnabled !== enabled || !!r.startWithUcc !== !!startWithUcc)
      throw Error('Sharing settings were not confirmed. Check the current room state.');
    dash.value = r;
    if(!enabled) {includeRoomInvite.value = false; stopWebRtcPartySession(); if(seqActive.value)await stopSequential();}
    notify(enabled ? (startWithUcc ? 'Room Server will also start with UCC.' : 'Room Server is on for this session only.') : 'Room Server stopped.');
  } catch(e) {
    notify(e?.message || 'Room Server unavailable.', true);
    await loadPartyDash();
  } finally {busy.value = false;}
}

async function loadPartyDash() {
  const request=++dashboardGeneration;
  try {
    const r = await api('/api/party/dashboard');
    if(!rtcMounted || request!==dashboardGeneration)return;
    if (r?.ok) {
      if(dash.value && roomIdentity(dash.value)!==roomIdentity(r)){
        await stopForRoomChange();
        if(!rtcMounted || request+1!==dashboardGeneration)return;
      }
      dash.value = r;
      if(!seqPending.value)void loadTransfers();
      if (!nicknameInput.value) nicknameInput.value = r.nickname || '';
      if (r.lanRelay?.ports?.length && !busy.value) {
        customRelayPortsCsv.value = r.lanRelay.ports.join(', ');
      }
      if (r.watchParty?.active && !isSeekingSlider.value) {
        seekSliderSec.value = Math.round(r.watchParty.basePositionSec || 0);
      }
      if (rtcActive.value && rtcTopologyActive.value === 'p2p_mesh') {
        ensureMeshOffersForNewPeers().catch(() => {});
      }
      consumeIncomingProtocolUri().catch(() => {});
    }
  } catch {}
}

async function loadSunshineStatus() {
  try {
    const r = await api('/api/steam-parity/remote-play');
    if (r?.ok) sunshineState.value = r;
  } catch {}
}

function consumePartyPrefill() {
  const pf = store.partyPrefill;
  if (!pf) return;
  store.partyPrefill = null;
  if (pf.kind === 'film') {
    section.value = 'watch';
    watchDomain.value = 'film';
    selectedFilmId.value = pf.id;
    customVideoPath.value = pf.filePath || '';
  } else if (pf.kind === 'tv') {
    section.value = 'watch';
    watchDomain.value = 'tv';
    selectedTvId.value = pf.id;
  } else if (pf.kind === 'game') {
    section.value = 'games';
  }
}

watch(() => store.partyPrefill, val => {
  if (val) consumePartyPrefill();
});

watch(
  () => store.pendingNav,
  nav => {
    if (!nav || nav.tab !== 'tab-friends') return;
    if (nav.subTab && ['watch', 'games'].includes(nav.subTab)) {
      section.value = nav.subTab;
    }
    store.pendingNav = null;
  },
  { immediate: true }
);

async function copyInvite(useDirectLan = false) {
  const uri = useDirectLan ? (dash.value?.directP2pInviteUri || dash.value?.inviteUri) : dash.value?.inviteUri;
  if (!uri) return;
  try {
    await navigator.clipboard.writeText(uri);
    const isCloud = String(uri).startsWith('ucc-cloud://');
    notify(isCloud
      ? 'Copied Zero-Tailscale Internet Invite (ucc-cloud://) — works anywhere in the world without Tailscale!'
      : 'Copied Direct LAN / Tailscale P2P Invite (ucc-party://) to clipboard!');
  } catch {}
}

function roomIdentity(value){
  return [value?.role,value?.roomKey,value?.joinedRemoteHost?.id,value?.joinedRemoteHost?.hostIp,value?.joinedRemoteHost?.roomKey].join('|');
}
async function stopForRoomChange(){
  ++roomGeneration;
  ++dashboardGeneration;
  includeRoomInvite.value=false;
  includeExeAccess.value=false;
  stopWebRtcPartySession();
  if(seqActive.value || seqPending.value) {
    await stopSequential();
    if(seqActive.value || seqPending.value){notify('Stop transfers before changing rooms.',true);return false;}
  }
  return true;
}
async function changeRoom(action){
  if(switchingRoom.value)return;
  switchingRoom.value=true;
  try {
    if(await stopForRoomChange())return await action();
  } finally {++dashboardGeneration; ++roomGeneration; switchingRoom.value=false;}
}
async function cloudJoined(pj){
  ++dashboardGeneration;
  if (pj?.dashboard)dash.value=pj.dashboard;
  else await loadPartyDash();
  await runCompareLibraries();
}
async function saveRoomSettings(rotateKey = false) {
  if(rotateKey)return changeRoom(()=>writeRoomSettings(true));
  return writeRoomSettings(false);
}
async function writeRoomSettings(rotateKey) {
  const r = await api('/api/party/settings', {
    nickname: nicknameInput.value,
    hostOnlyControl: !!dash.value?.hostOnlyControl,
    rotateRoomKey: rotateKey
  });
  if (r?.ok) {
    dash.value = r;
    notify(rotateKey ? 'Generated fresh Room Invite Key!' : 'Saved Party Room settings.');
  }
}

async function toggleHostLock() {
  const next = !dash.value?.hostOnlyControl;
  const r = await api('/api/party/settings', { hostOnlyControl: next });
  if (r?.ok) {
    dash.value = r;
    notify(next ? 'Host-Only Playback Lock ON (only you can pause/seek).' : 'Shared Playback Control ON (everyone can pause/seek).');
  }
}

async function joinFriendRoom(uriOverride = '') {
  const uri = (uriOverride || joinInviteInput.value).trim();
  if (!uri) { notify('Paste your friend\'s ucc-party:// invite link first.', true); return; }
  busy.value = true;
  try {
    const r = await changeRoom(()=>api('/api/party/join', { inviteUri: uri, setActiveRoom: true }));
    if(!r)return;
    ++dashboardGeneration;
    notify(r?.message || 'Connected.', !r?.ok);
    if (r?.ok) {
      joinInviteInput.value = '';
      dash.value = r.dashboard;
      await runCompareLibraries();
    }
  } finally {
    busy.value = false;
  }
}

async function leaveRemoteRoom() {
  const r = await changeRoom(()=>api('/api/party/leave', {}));
  if(!r)return;
  if (!r?.ok) {notify(r?.message || 'Could not leave room.', true);return;}
  ++dashboardGeneration;
  dash.value = r;
  notify('Returned to your own Host Room.');
}

async function removeFriend(id) {
  const r = await api('/api/party/friend/remove', { id });
  if (r?.ok) dash.value = r;
}

async function pickCustomVideoFile() {
  const r = await api('/api/playnite-parity/pick-file', {
    title: 'Select Local or DRM-Free Video File (.mkv, .mp4, .webm, .avi)',
    filter: 'Video Files (*.mkv;*.mp4;*.webm;*.avi;*.m4v)|*.mkv;*.mp4;*.webm;*.avi;*.m4v|All Files (*.*)|*.*'
  });
  if (r?.ok && r.path) {
    watchDomain.value = 'custom';
    customVideoPath.value = r.path;
  }
}

async function startHostingWatchParty() {
  busy.value = true;
  try {
    const itemId = watchDomain.value === 'film' ? selectedFilmId.value : (watchDomain.value === 'tv' ? selectedTvId.value : '');
    const filePath = watchDomain.value === 'custom'
      ? customVideoPath.value
      : (watchDomain.value === 'tv' ? selectedTvEpisodePath.value : '');
    const r = await api('/api/party/watch/host', {
      domain: watchDomain.value,
      itemId,
      filePath,
      autoLaunchMpv: true,
      audioTrackId: myAudioTrackId.value,
      subTrackId: mySubTrackId.value
    });
    notify(r?.message || 'Started Watch Party!', !r?.ok);
    await loadPartyDash();
  } finally {
    busy.value = false;
  }
}

async function advanceNextTvEpisode() {
  busy.value = true;
  try {
    const r = await api('/api/party/watch/next-episode', {});
    notify(r?.message || 'Advanced to next episode!', !r?.ok);
    await loadPartyDash();
  } finally {
    busy.value = false;
  }
}

async function joinFriendWatchPlayback() {
  busy.value = true;
  try {
    const r = await api('/api/party/watch/join', {
      mode: joinWatchMode.value,
      localFilePath: customVideoPath.value,
      transcode: streamTranscode.value,
      audioTrackId: myAudioTrackId.value,
      subTrackId: mySubTrackId.value
    });
    notify(r?.message || 'Joined Watch Party!', !r?.ok);
    await loadPartyDash();
  } finally {
    busy.value = false;
  }
}

async function sendWatchCmd(command, positionSec = undefined) {
  const r = await api('/api/party/watch/control', { command, positionSec });
  if (r?.dashboard) dash.value = r.dashboard;
  notify(r?.message || `Watch Party: ${command}`, !r?.ok);
}

async function applyMyPersonalTracks() {
  const r = await api('/api/party/watch/control', {
    command: 'set-tracks',
    audioTrackId: myAudioTrackId.value,
    subTrackId: mySubTrackId.value
  });
  notify(r?.message || 'Switched your personal audio/subtitle tracks.');
}

async function runCompareLibraries(friendId = '') {
  compareBusy.value = true;
  try {
    const q = friendId ? `?friendId=${encodeURIComponent(friendId)}` : '';
    const r = await api(`/api/party/compare-library${q}`);
    if (r?.ok) sharedLib.value = r;
    else notify(r?.message || 'Connect to a friend first to compare libraries.', true);
  } finally {
    compareBusy.value = false;
  }
}

async function toggleLanBroadcastRelay(nextState) {
  const ports = customRelayPortsCsv.value
    .split(',')
    .map(s => parseInt(s.trim(), 10))
    .filter(n => n > 1024 && n <= 65534);
  const r = await api('/api/party/lan-relay', { enabled: nextState, ports });
  if(!r?.ok || r.lanRelay?.enabled!==nextState) {
    notify(r?.message || 'The relay did not confirm the requested state.', true);
    await loadPartyDash();
    return;
  }
  ++dashboardGeneration;
  dash.value = r;
  notify(nextState
    ? 'Native UDP LAN Broadcast Relay ACTIVE — DRM-Free & LAN games can now discover lobbies over Tailscale!'
    : 'UDP LAN Broadcast Relay stopped.');
}

async function launchMatchedGame(row) {
  const g = (store.games || []).find(x => x.id === row.id);
  if (g) quickAutoTuneAndLaunch('game', g);
}

async function joinFriendGameLobby() {
  const r = await api('/api/multiplayer/lobby/join', { dryRun: false });
  if (r?.targetEndpoint) {
    try { await navigator.clipboard.writeText(r.targetEndpoint); } catch {}
  }
  notify(r?.message || 'Joining friend\'s multiplayer server!', !r?.ok);
}

async function copyLobbyEndpoint() {
  const gl = dash.value?.gameLobby;
  if (!gl?.active) return;
  const ep = `${gl.hostIp}:${gl.port}`;
  try {
    await navigator.clipboard.writeText(ep);
    notify(`Copied server endpoint ${ep} to clipboard!`);
  } catch {}
}

async function sunshineAct(action) {
  const r = await api('/api/steam-parity/remote-play/action', { action });
  notify(r?.message || 'Updated Sunshine host.', !r?.ok);
  await loadSunshineStatus();
}

async function exportFriendPack() {
  if(packExporting.value)return;
  packExporting.value=true;
  const includePartyInvite=includeRoomInvite.value && !!dash.value?.p2pServerEnabled;
  includeRoomInvite.value=false;
  try {
  const r = await api('/api/customization/friend-pack/export', {
    includeScenes: true,
    includeTweaks: true,
    includeLinksAndIndexers: true,
    includeAutomationRules: true,
    includePartyInvite
  });
  if (!r?.ok || !r.pack) {notify('Could not export Friend Pack.',true);return;}
  const blob = new Blob([JSON.stringify(r.pack, null, 2)], { type: 'application/json' });
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = `UCC-FriendPack-${r.pack.sharedBy || 'Host'}.ucc-friendpack.json`;
  a.click();
  URL.revokeObjectURL(a.href);
  notify(r.pack.partyInviteUri ? 'Friend Pack exported with room access. Share it privately.' : 'Friend Pack exported without a room invitation.');
  } finally {packExporting.value=false;}
}

async function buildQuickFriendExe() {
  if (quickFriendExeBusy.value) return;
  quickFriendExeBusy.value = true;
  const targetName = quickFriendExeName.value.trim();
  const access=includeExeAccess.value;
  includeExeAccess.value=false;
  notify(access?'Preparing Friend build with scoped room access.':'Preparing Friend build without room access.');
  try {
    const r = await api('/api/customization/portable-exe/build', {
      friendName: targetName,
      preferredUiLang: '',
      includeFriendPack: true,
      mintScopedToken: access
    });
    if (r?.ok) {
      quickFriendExeResult.value = r;
    }
    notify(r?.message || 'Built 1-File Friend .EXE!', !r?.ok);
  } catch (err) {
    notify(`Could not build Friend .EXE: ${err?.message || err}`, true);
  } finally {
    quickFriendExeBusy.value = false;
  }
}

async function importFriendPack(ev) {
  const f = ev.target.files?.[0];
  if (!f) return;
  try {
    const parsed = JSON.parse(await f.text());
    const r = await api('/api/customization/friend-pack/import', parsed);
    if (parsed.dynamicSmartCollections || parsed.hydraCatalogSources || parsed.smartCollections || parsed.hydraSources || parsed.inviteUri) {
      const rp = await api('/api/party/friend-pack/import', parsed).catch(() => null);
      if (rp?.dashboard) dash.value = rp.dashboard;
    }
    await loadPartyDash();
    notify(r?.message || 'Imported Friend Pack!', !r?.ok);
  } catch {
    notify('Invalid Friend Pack file.', true);
  }
  ev.target.value = '';
}

function fmtTime(sec) {
  const s = Math.max(0, Math.floor(Number(sec || 0)));
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  const rem = s % 60;
  const pad = n => String(n).padStart(2, '0');
  return h > 0 ? `${pad(h)}:${pad(m)}:${pad(rem)}` : `${pad(m)}:${pad(rem)}`;
}

let consumingPendingUri = false;

async function consumeIncomingProtocolUri() {
  if (consumingPendingUri) return;
  consumingPendingUri = true;
  let rawUri = '';
  try {
    if (typeof window !== 'undefined' && window.__uccPendingUri) {
      rawUri = String(window.__uccPendingUri).trim();
      window.__uccPendingUri = '';
    }
    if (!rawUri && store.pendingUri) {
      rawUri = String(store.pendingUri).trim();
      store.pendingUri = '';
    }
    if (!rawUri && typeof window !== 'undefined' && window.location?.search) {
      const qs = new URLSearchParams(window.location.search);
      rawUri = (qs.get('uri') || qs.get('partyUri') || qs.get('invite') || qs.get('pack') || '').trim();
    }
    if (!rawUri) {
      const pending = await api('/api/party/pending-uri').catch(() => null);
      rawUri = String(pending?.uri || pending?.pendingUri || pending?.inviteUri || '').trim();
    }

    if (!rawUri) return;
    const lower = rawUri.toLowerCase();
    if (lower.startsWith('ucc-pack://')) {
      section.value = 'games';
      if(packInstallInput.value!==rawUri){
        packInstallInput.value = rawUri;
        notify('Pack link received. Check the source and choose Install only if you trust it.');
      }
    } else if (lower.startsWith('ucc-party://') || lower.startsWith('ucc-cloud://')) {
      if(joinInviteInput.value!==rawUri){
        joinInviteInput.value = rawUri;
        notify('Room link received. Review the invitation and choose Join.');
      }
    }
  } catch {} finally {
    consumingPendingUri = false;
  }
}

function handleRefreshParty() {
  loadPartyDash();
  loadInstalledCoopPacks();
  loadCloudSharedPacks();
}

onMounted(async () => {
  if (typeof window !== 'undefined') {
    window.addEventListener('ucc-refresh-party', handleRefreshParty);
  }
  if (!selectedFilmId.value && localFilms.value.length) selectedFilmId.value = localFilms.value[0].id;
  if (!packGameId.value && installedGamesForPacks.value.length) packGameId.value = installedGamesForPacks.value[0].id;
  consumePartyPrefill();
  await Promise.all([loadPartyDash(), loadTvList(), loadSunshineStatus(), loadInstalledCoopPacks(), loadCloudSharedPacks()]);
  if (!selectedTvId.value && tvList.value.length) selectedTvId.value = tvList.value[0].id;
  await consumeIncomingProtocolUri();
  if (!rtcMounted) return;
  pollTimer = setInterval(loadPartyDash, 2500);
  rtcSignalPollTimer = setInterval(pollWebRtcSignals, 1400);
});

onUnmounted(() => {
  rtcMounted = false;
  if (typeof window !== 'undefined') {
    window.removeEventListener('ucc-refresh-party', handleRefreshParty);
  }
  if (pollTimer) clearInterval(pollTimer);
  if (rtcSignalPollTimer) clearInterval(rtcSignalPollTimer);
  stopWebRtcPartySession();
});
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Friends &amp; Together Hub — Watch Movies/TV &amp; Play Any Game Together</h1>
        <p class="section-desc">
          Encrypted P2P over Tailscale &amp; LAN (zero accounts, zero cloud servers): synchronized DRM-Free Movie/TV Watch Parties (Zero-Download Stream or Dual-Local 4K HDR <code>mpv</code> Sync), Shared Co-Op Library Version Matcher, Native UDP LAN Broadcast Relay, and 120 FPS Split-Screen Streaming.
        </p>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;justify-content:flex-end;">
        <span v-if="dash?.hostingRequested&&!dash?.p2pServerEnabled" role="alert">Sharing unavailable. Check the port or start the desktop app.</span>
        <button class="btn btn-sm" :disabled="busy || dash?.localOnly" :class="dash?.p2pServerEnabled ? 'btn-emerald' : 'btn-amber'" @click="togglePartyServer(!dash?.p2pServerEnabled)" title="Allows incoming room connections for this session. Windows Firewall may ask when you share.">
          {{ dash?.p2pServerEnabled ? `Room Server: ON (:${dash?.p2pPort || 47890})` : `Enable Room Server (:${dash?.p2pPort || 47890})` }}
        </button>
        <button class="btn btn-sm btn-pink" :disabled="!dash?.inviteUri" @click="copyInvite(false)">
          <BreezeIcon name="copy" :size="12" /> Copy My Invite Link
        </button>
        <label v-if="dash?.p2pServerEnabled" title="Start this network listener on future launches. Turn the server off to clear it.">
          <input type="checkbox" :checked="dash.startWithUcc" :disabled="busy" @change="togglePartyServer(true, $event.target.checked)" /> Start Room Server with UCC
        </label>
        <label v-if="dash?.p2pServerEnabled" title="An invite gives the recipient access to your room. Share only with people you trust.">
          <input type="checkbox" v-model="includeRoomInvite" /> Include room invitation in export
        </label>
        <button v-if="rtcActive || rtcConnecting || rtcRemoteStreamActive" class="btn btn-sm btn-rose" @click="stopWebRtcPartySession">{{rtcConnecting?'Cancel voice':'Hang Up'}}</button>
        <template v-if="seqActive || seqPending">
          <span v-for="session in seqStreamStatus" :key="session.sessionId">{{session.title}} · ↑ {{session.uploadRateKbps}} KB/s · ↓ {{session.downloadRateKbps}} KB/s</span>
          <button class="btn btn-sm btn-amber" @click="stopSequential">{{seqPending?'Cancel stream':'Stop transfers'}}</button>
        </template>
        <button class="btn btn-sm btn-pink" :disabled="packExporting" @click="exportFriendPack">Export Friend Pack</button>
        <input ref="friendPackInputRef" type="file" accept=".json" style="display:none;" @change="importFriendPack" />
        <button class="btn btn-sm btn-pink" @click="friendPackInputRef?.click()">Import Friend Pack</button>
        <label title="Anyone with this file may use the invitation until it is revoked.">
          <input type="checkbox" v-model="includeExeAccess" :disabled="quickFriendExeBusy" /> Invite this friend to my cloud room
        </label>
        <input
          class="input"
          v-model="quickFriendExeName"
          placeholder="Friend name"
          maxlength="36"
          style="width:158px;padding:3px 8px;font-size:11.5px;"
          @keydown.enter="buildQuickFriendExe"
        />
        <button
          class="btn btn-sm btn-emerald"
          :disabled="quickFriendExeBusy"
          title="Build a Friend .EXE with your Friend Pack. Cloud access is optional."
          @click="buildQuickFriendExe"
        >
          <BreezeIcon name="sparkles" :size="12" /> {{ quickFriendExeBusy ? 'Building .EXE…' : 'Build 1-File Friend .EXE' }}
        </button>
      </div>
    </div>

    <div v-if="quickFriendExeResult?.ok" class="card accent-emerald" style="margin-bottom:12px;padding:9px 13px;">
      <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;font-size:12px;">
        <div>
          <strong><BreezeIcon name="check" :size="12" style="display:inline;vertical-align:-2px;" /> Ready to Send 1-File Friend .EXE:</strong>
          <code style="margin-left:6px;">{{ quickFriendExeResult.exePath }}</code>
          <span class="badge badge-emerald" style="margin-left:6px;">{{ quickFriendExeResult.sizeMb }} MB</span>
          <span v-if="quickFriendExeResult.scopedTokenMinted" class="badge badge-cyan" style="margin-left:5px;">Scoped Token ({{ quickFriendExeResult.tokenId }})</span>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-cyan" @click="api('/api/customization/portable-zip/reveal', {})">
            <BreezeIcon name="folder" :size="12" /> Open dist\ Folder
          </button>
        </div>
      </div>
    </div>

    <!-- ZERO-TAILSCALE CLOUD PARTY RELAY & E2E ENCRYPTED SYNC -->
    <CloudPartySyncPanel :change-room="changeRoom" @joined="cloudJoined" />

    <!-- TOP ROOM CONNECTION & PRESENCE BAR -->
    <div class="grid-2" style="margin-bottom:14px;">
      <!-- My Host Room Card -->
      <div class="card accent-pink">
        <div class="card-title" style="flex-wrap:wrap;gap:6px;">
          <span>Your P2P Party Room ({{ dash?.role === 'guest' ? `Guest in ${dash.joinedRemoteHost?.nickname}'s Room` : (dash?.p2pServerEnabled ? 'Hosting Ready' : 'Standby — Click Enable Room Server') }})</span>
          <div class="btn-row">
            <span class="badge" :class="dash?.network?.tailscaleConnected ? 'badge-emerald' : 'badge-amber'">
              {{ dash?.network?.tailscaleConnected ? `Tailscale: ${dash.network.tailscaleIp}` : `LAN Only: ${dash?.network?.lanIp || '127.0.0.1'}` }}
            </span>
            <span class="badge badge-pink">Port :{{ dash?.p2pPort || 47890 }}</span>
          </div>
        </div>

        <div style="display:flex;gap:12px;align-items:center;margin-top:8px;flex-wrap:wrap;">
          <div v-if="dash?.qrSvg" class="qr-wrap" v-html="dash.qrSvg"></div>
          <div style="flex:1;min-width:210px;">
            <div class="btn-row" style="margin-bottom:6px;">
              <input class="input" v-model="nicknameInput" placeholder="Your Nickname" style="width:145px;padding:4px 8px;font-size:12px;" />
              <button class="btn btn-sm btn-emerald" @click="saveRoomSettings(false)">Save Name</button>
              <button class="btn btn-sm btn-pink" @click="saveRoomSettings(true)" title="Invalidate old invite link and generate a new cryptographic Room Key">Rotate Key</button>
            </div>
            <div style="display:flex;gap:6px;align-items:center;flex-wrap:wrap;">
              <input class="input" readonly :value="dash?.inviteUri || 'Enable Room Server to share an invite'" style="flex:1;min-width:140px;font-family:Consolas,monospace;font-size:11px;padding:4px 8px;" />
              <button class="btn btn-sm btn-cyan"  :disabled="!dash?.inviteUri" @click="copyInvite(false)">Copy Internet Link</button>
              <button v-if="dash?.directP2pInviteUri && dash?.directP2pInviteUri !== dash?.inviteUri" class="btn btn-sm btn-indigo" title="Copy offline local Wi-Fi / Tailscale direct P2P link" @click="copyInvite(true)">Copy LAN Link</button>
              <button class="btn btn-sm btn-teal" title="Add Windows Defender Firewall Private-network TCP &amp; UDP allow rules so friends can reach your Watch Party / Co-Op room" @click="api('/api/diagnostics/repair', { action: 'allow_party_firewall' }).then(r => notify(r?.message || 'Firewall updated.', !r?.ok))">Allow Firewall</button>
            </div>
            <div v-if="!dash?.network?.tailscaleConnected" style="margin-top:6px;font-size:11px;color:var(--text-emerald);display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;">
              <span>Zero-Tailscale Cloud Relay active for Watch Parties &amp; Presence! (Optional: install Tailscale only if you need raw UDP LAN game tunneling.)</span>
              <button class="btn btn-sm btn-emerald" @click="api('/api/setup/install', { id: 'tailscale' }).then(r => notify(r?.message || 'Installing Tailscale…', !r?.ok))">Optional: Install Tailscale</button>
            </div>
          </div>
        </div>
      </div>

      <!-- Join Friend & Connected Peers Card -->
      <div class="card accent-cyan">
        <div class="card-title">
          <span>Connect to Friend's Room &amp; Live Presence ({{ (dash?.connectedPeers || []).length }} Live)</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-teal" @click="syncPartyLobbyNow" title="Broadcast live room &amp; game lobby sync to connected peers">Sync Lobby</button>
            <button v-if="dash?.role === 'guest'" class="btn btn-sm btn-amber" @click="leaveRemoteRoom">Leave Guest Mode</button>
          </div>
        </div>
        <div class="btn-row" style="margin-top:8px;margin-bottom:10px;">
          <input
            class="input"
            v-model="joinInviteInput"
            placeholder="Paste friend's ucc-cloud:// or ucc-party:// invite link..."
            style="flex:1;font-size:12px;"
            @keydown.enter="joinFriendRoom()"
          />
          <button class="btn btn-cyan" :disabled="busy" @click="joinFriendRoom()">Connect</button>
        </div>

        <!-- Connected Live Peers -->
        <div v-if="dash?.connectedPeers?.length" style="display:flex;flex-direction:column;gap:5px;margin-bottom:8px;">
          <div v-for="p in dash.connectedPeers" :key="p.peerId" style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;padding:5px 9px;background:var(--emerald-dim);border:1px solid var(--emerald);border-radius:7px;font-size:12px;">
            <span><strong>{{ p.nickname }}</strong> ({{ p.ipAddress }}) — {{ p.currentActivity }}</span>
            <div class="btn-row" style="gap:5px;">
              <span
                v-if="getPeerVoiceBadge(p)"
                class="badge"
                :class="getPeerVoiceBadge(p).muted ? 'badge-amber' : 'badge-cyan'"
              >
                {{ getPeerVoiceBadge(p).muted ? 'Voice: Muted' : 'Voice: Live' }}
              </span>
              <span class="badge badge-emerald">{{ p.isBuffering ? 'Buffering…' : 'Live Synced' }}</span>
            </div>
          </div>
        </div>

        <!-- Saved Friends Quick Reconnect -->
        <div v-if="dash?.savedFriends?.length" style="display:flex;flex-wrap:wrap;gap:6px;">
          <div v-for="f in dash.savedFriends" :key="f.id" class="chip" style="display:inline-flex;align-items:center;gap:6px;">
            <span style="cursor:pointer;" @click="joinFriendRoom(f.inviteUri)"><strong>{{ f.nickname }}</strong> ({{ f.hostIp }})</span>
            <button class="btn btn-sm btn-pink" style="padding:0 5px;font-size:10px;" @click="runCompareLibraries(f.id)" title="Compare shared games">Compare</button>
            <button class="btn btn-sm btn-rose" style="padding:0 5px;font-size:10px;" @click="removeFriend(f.id)" title="Remove Saved Friend"><BreezeIcon name="x" :size="12" /></button>
          </div>
        </div>

        <!-- Auto-Discovered Nearby LAN PCs -->
        <div v-if="dash?.nearbyLanFriends?.length" style="margin-top:8px;font-size:11.5px;color:var(--text-teal);">
          <strong>Nearby LAN PCs Detected:</strong>
          <span v-for="nb in dash.nearbyLanFriends" :key="nb.ip" class="badge badge-teal" style="margin-left:6px;">
            {{ nb.nickname }} ({{ nb.ip }}:{{ nb.port }} • {{ nb.activity }})
          </span>
        </div>

        <!-- Tailscale Live Mesh Peers & 1-Click Taildrop -->
        <div style="margin-top:10px;padding-top:9px;border-top:1px solid var(--border-subtle);">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:6px;">
            <strong style="font-size:12px;color:var(--text-cyan);">
              <BreezeIcon name="wifi" :size="12" style="display:inline;vertical-align:-2px;margin-right:4px;" />
              Tailscale Live Mesh Peers &amp; Taildrop
            </strong>
            <div class="btn-row" style="gap:5px;flex-wrap:wrap;">
              <button class="btn btn-sm btn-cyan" :disabled="tailscaleBusy" @click="scanTailnetFriends">
                <BreezeIcon name="refresh" :size="11" /> {{ tailscaleBusy ? 'Scanning…' : 'Scan Tailnet Friends' }}
              </button>
              <button class="btn btn-sm btn-emerald" :disabled="taildropBusy" @click="receiveTaildropFiles">
                <BreezeIcon name="download" :size="11" /> {{ taildropBusy ? 'Receiving…' : 'Receive Taildrop Files' }}
              </button>
            </div>
          </div>

          <div v-if="tailscalePeersData?.peers?.length" style="display:flex;flex-direction:column;gap:5px;max-height:175px;overflow-y:auto;">
            <div
              v-for="p in tailscalePeersData.peers"
              :key="p.ipv4 || p.hostName"
              style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;padding:5px 8px;border-radius:7px;background:var(--surface-row);border:1px solid var(--border-subtle);font-size:11.5px;"
            >
              <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
                <span
                  :style="{
                    width: '8px',
                    height: '8px',
                    borderRadius: '50%',
                    display: 'inline-block',
                    background: p.online ? '#10b981' : '#64748b'
                  }"
                  :title="p.online ? 'Online' : 'Offline'"
                ></span>
                <strong>{{ p.hostName }}</strong>
                <code v-if="p.ipv4" style="font-size:11px;color:var(--text-cyan);">{{ p.ipv4 }}</code>
                <span class="badge" :class="p.connectionMode === 'direct_p2p' ? 'badge-emerald' : 'badge-indigo'">
                  {{ p.connectionMode === 'direct_p2p' ? 'Direct P2P' : 'DERP Relay' }}
                </span>
                <span v-if="p.latencyMs > 0" class="badge badge-teal">{{ p.latencyMs }} ms</span>
              </div>
              <div class="btn-row" style="gap:4px;">
                <button
                  class="btn btn-sm btn-teal"
                  :disabled="tailscalePingBusy === (p.ipv4 || p.hostName)"
                  @click="pingTailnetPeer(p)"
                >
                  {{ tailscalePingBusy === (p.ipv4 || p.hostName) ? 'Pinging…' : 'Ping' }}
                </button>
                <button class="btn btn-sm btn-indigo" @click="useTailnetPeerIp(p)">
                  <BreezeIcon name="copy" :size="11" /> Use IP
                </button>
              </div>
            </div>
          </div>
          <div v-else-if="tailscalePeersData" style="font-size:11.3px;color:var(--text-muted);">
            {{ tailscalePeersData.message || 'No Tailscale mesh peers discovered yet.' }}
          </div>
        </div>
      </div>
    </div>

    <!-- LIVE ACTIVE MULTIPLAYER GAME SERVER / LOBBY BANNER (VISIBLE ACROSS ROOM!) -->
    <div v-if="dash?.gameLobby?.active" class="card accent-emerald" style="margin-bottom:14px;">
      <div class="card-title" style="flex-wrap:wrap;gap:8px;">
        <span>
          LIVE MULTIPLAYER GAME SERVER: <strong>{{ dash.gameLobby.gameName }}</strong>
          <span class="badge badge-emerald" style="margin-left:6px;">{{ dash.gameLobby.hostIp }}:{{ dash.gameLobby.port }} ({{ (dash.gameLobby.protocol || 'udp').toUpperCase() }})</span>
          <span v-if="dash.gameLobby.dedicatedServerRunning" class="badge badge-cyan" style="margin-left:6px;">Dedicated Server Online</span>
        </span>
        <div class="btn-row">
          <button class="btn btn-sm btn-emerald" @click="joinFriendGameLobby">
            <BreezeIcon name="play" :size="12" /> 1-Click Direct Join Server
          </button>
          <button class="btn btn-sm btn-cyan" @click="copyLobbyEndpoint">
            Copy {{ dash.gameLobby.hostIp }}:{{ dash.gameLobby.port }}
          </button>
        </div>
      </div>
      <div style="font-size:11.5px;color:var(--text-muted);margin-top:4px;">
        Hosted by <strong>{{ dash.gameLobby.hostNickname || 'Host' }}</strong> • {{ dash.gameLobby.backendName }}
        <span v-if="dash.gameLobby.sessionPassword"> • Password: <code>{{ dash.gameLobby.sessionPassword }}</code></span>
        <span v-if="dash.gameLobby.joinInstructions"> • {{ dash.gameLobby.joinInstructions }}</span>
      </div>
    </div>

    <!-- SUB-NAVIGATION: WATCH TOGETHER VS PLAY GAMES TOGETHER -->
    <div class="btn-row" style="margin-bottom:14px;">
      <button class="btn btn-pink" :class="section === 'watch' ? 'tab-active' : 'tab-idle'" @click="section = 'watch'">
        <BreezeIcon name="film" :size="14" /> 1. Watch Movies &amp; TV Series Together (DRM-Free &amp; Local Sync)
      </button>
      <button class="btn btn-emerald" :class="section === 'games' ? 'tab-active' : 'tab-idle'" @click="section = 'games'">
        <BreezeIcon name="gamepad" :size="14" /> 2. Play Games Together (Dedicated Servers, Peacock Events, LAN Relay &amp; 120 FPS Stream)
      </button>
    </div>

    <!-- =================================================================== -->
    <!-- SECTION 1: WATCH MOVIES & TV SERIES TOGETHER                        -->
    <!-- =================================================================== -->
    <div v-if="section === 'watch'">
      <!-- Active Watch Party Transport & Personal Audio/Subtitle Picker -->
      <div v-if="dash?.watchParty?.active" class="card accent-pink" style="margin-bottom:14px;">
        <div class="card-title" style="flex-wrap:wrap;gap:8px;">
          <span>
            LIVE WATCH PARTY: {{ dash.watchParty.title }}
            <span v-if="dash.watchParty.episodeCode" class="badge badge-indigo" style="margin-left:6px;">{{ dash.watchParty.episodeCode }}</span>
          </span>
          <div class="btn-row">
            <span v-if="dash.watchParty.waitingForBufferPeer" class="badge badge-amber">
              Waiting for {{ dash.watchParty.waitingForBufferPeer }} to buffer…
            </span>
            <span v-else class="badge" :class="dash.watchParty.isPlaying ? 'badge-emerald' : 'badge-amber'">
              {{ dash.watchParty.isPlaying ? 'Playing in Lockstep' : 'Paused' }} • {{ fmtTime(dash.watchParty.basePositionSec) }} / {{ fmtTime(dash.watchParty.durationSec) }}
            </span>
            <button class="btn btn-sm" :class="dash.hostOnlyControl ? 'btn-amber' : 'btn-cyan'" @click="toggleHostLock">
              {{ dash.hostOnlyControl ? 'Host-Only Lock: ON' : 'Shared Play/Pause/Seek: ON' }}
            </button>
            <button v-if="dash.role === 'host' && dash.watchParty.domain === 'tv'" class="btn btn-sm btn-indigo" :disabled="busy" @click="advanceNextTvEpisode" title="Advance host &amp; connected friends seamlessly to the next episode">
              Next Episode
            </button>
            <button v-if="dash.role === 'host'" class="btn btn-sm btn-rose" @click="sendWatchCmd('stop')">End Watch Party</button>
          </div>
        </div>

        <!-- Shared Play / Pause / Seek Transport -->
        <div class="btn-row" style="margin:10px 0;align-items:center;">
          <button class="btn btn-emerald" @click="sendWatchCmd(dash.watchParty.isPlaying ? 'pause' : 'play')">
            {{ dash.watchParty.isPlaying ? 'Pause Everyone' : 'Play / Resume Everyone' }}
          </button>
          <button class="btn btn-sm btn-pink" @click="sendWatchCmd('seek', Math.max(0, (dash.watchParty.basePositionSec || 0) - 15))">-15s</button>
          <input
            type="range"
            min="0"
            :max="Math.max(100, Math.round(dash.watchParty.durationSec || 7200))"
            v-model.number="seekSliderSec"
            style="flex:1;"
            @pointerdown="isSeekingSlider = true"
            @pointerup="isSeekingSlider = false"
            @pointercancel="isSeekingSlider = false"
            @change="isSeekingSlider = false; sendWatchCmd('seek', seekSliderSec)"
          />
          <button class="btn btn-sm btn-pink" @click="sendWatchCmd('seek', (dash.watchParty.basePositionSec || 0) + 30)">+30s</button>
          <span style="font-family:Consolas,monospace;font-size:12px;min-width:66px;">{{ fmtTime(seekSliderSec) }}</span>
        </div>

        <!-- Independent Per-Viewer Audio & Subtitle Choice -->
        <div class="card" style="background:var(--surface-row);padding:10px 12px;">
          <div style="font-weight:700;font-size:12px;margin-bottom:6px;color:var(--text-teal);">
            Your Personal Audio &amp; Subtitle Tracks (Independent Per Viewer — Never Changes Your Friend's Language!)
          </div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <label style="font-size:12px;display:flex;align-items:center;gap:6px;">
              <span>My Audio:</span>
              <select class="select" v-model.number="myAudioTrackId" style="min-width:210px;">
                <option :value="0">Default Audio Track</option>
                <option v-for="a in (dash.watchParty.audioTracks || [])" :key="a.mpvTrackId" :value="a.mpvTrackId">
                  {{ a.title }} ({{ a.language }} • {{ a.codec }} {{ a.channels }})
                </option>
              </select>
            </label>
            <label style="font-size:12px;display:flex;align-items:center;gap:6px;">
              <span>My Subtitles:</span>
              <select class="select" v-model.number="mySubTrackId" style="min-width:210px;">
                <option :value="0">Default Subtitles</option>
                <option :value="-1">Subtitles OFF</option>
                <option v-for="s in (dash.watchParty.subtitleTracks || [])" :key="s.mpvTrackId" :value="s.mpvTrackId">
                  {{ s.title }} ({{ s.language }} • {{ s.codec }})
                </option>
              </select>
            </label>
            <button class="btn btn-sm btn-teal" @click="applyMyPersonalTracks">Switch Live in My mpv</button>
          </div>
        </div>
      </div>

      <div class="grid-2">
        <!-- HOST A WATCH PARTY -->
        <div class="card accent-gold">
          <div class="card-title"><span>Host a Movie or TV Watch Party (Works With All DRM-Free &amp; Local Files)</span></div>
          <div class="btn-row" style="margin:8px 0;">
            <button class="chip" :class="{ active: watchDomain === 'film' }" @click="watchDomain = 'film'">Movies ({{ localFilms.length }})</button>
            <button class="chip" :class="{ active: watchDomain === 'tv' }" @click="watchDomain = 'tv'">TV Series ({{ tvList.length }})</button>
            <button class="chip" :class="{ active: watchDomain === 'custom' }" @click="watchDomain = 'custom'">Any Local .MKV / .MP4 File</button>
          </div>

          <div v-if="watchDomain === 'film'" style="margin-bottom:10px;">
            <select class="select" v-model="selectedFilmId" style="width:100%;">
              <option v-for="f in localFilms" :key="f.id" :value="f.id">
                {{ f.title }} ({{ f.year || 'Film' }} • {{ f.is4K ? '4K' : 'HD' }}{{ f.isHdrOrDoVi ? ' HDR' : '' }})
              </option>
            </select>
          </div>
          <div v-else-if="watchDomain === 'tv'" style="margin-bottom:10px;display:flex;flex-direction:column;gap:6px;">
            <select class="select" v-model="selectedTvId" style="width:100%;">
              <option v-for="s in tvList" :key="s.id" :value="s.id">
                {{ s.title }} ({{ s.localEpisodeCount }} local episodes{{ s.nextLocalEpisode ? ` • Next: ${s.nextLocalEpisode}` : '' }})
              </option>
            </select>
            <select v-if="tvEpisodes.length" class="select" v-model="selectedTvEpisodePath" style="width:100%;">
              <option v-for="ep in tvEpisodes" :key="ep.filePath" :value="ep.filePath">
                {{ ep.label }}{{ ep.isRecommended ? ' [Recommended Next]' : (ep.isLastWatched ? ' [Last Watched]' : '') }}
              </option>
            </select>
          </div>
          <div v-else class="btn-row" style="margin-bottom:10px;">
            <input class="input" v-model="customVideoPath" placeholder="Select or paste local video (.mkv / .mp4) path..." style="flex:1;" />
            <button class="btn btn-sm btn-pink" @click="pickCustomVideoFile">Browse…</button>
          </div>

          <div class="btn-row" style="gap:8px;flex-wrap:wrap;">
            <button v-if="!dash?.p2pServerEnabled" class="btn btn-amber" :disabled="busy || dash?.localOnly" @click="togglePartyServer(true)">Enable Room Server for this session</button>
            <button v-else class="btn btn-gold" :disabled="busy" @click="startHostingWatchParty">
              <BreezeIcon name="play" :size="13" /> Start Hosting Watch Party &amp; Open My mpv
            </button>
            <button v-if="dash?.p2pServerEnabled" class="btn btn-teal" :disabled="busy || seqActive" @click="hostSequentialTorrentStream" title="Shares the selected video with room participants. No automatic port forwarding.">
              <BreezeIcon name="wifi" :size="13" /> Host Private Sequential Torrent Stream
            </button>
          </div>
          <div style="font-size:11.5px;color:var(--text-muted);margin-top:8px;">
            Probes all embedded &amp; <code>.srt</code> audio/subtitle tracks via FFprobe and binds <code>mpv</code> JSON-IPC (<code>&lt;40ms</code> sync).
          </div>
        </div>

        <!-- JOIN A FRIEND'S WATCH PARTY -->
        <div class="card accent-indigo">
          <div class="card-title"><span>Join Friend's Active Watch Party (3 CGNAT-Proof Modes)</span></div>
          <div class="btn-row" style="margin:8px 0;flex-wrap:wrap;">
            <button class="chip" :class="{ active: joinWatchMode === 'stream' }" @click="joinWatchMode = 'stream'">
              Mode A: Direct Host HTTP Stream
            </button>
            <button class="chip" :class="{ active: joinWatchMode === 'local' }" @click="joinWatchMode = 'local'">
              Mode B: Dual-Local 4K HDR mpv Sync
            </button>
            <button class="chip indigo" :class="{ active: joinWatchMode === 'torrent' }" @click="joinWatchMode = 'torrent'">
              Mode C: Sequential Private Torrent &rarr; mpv (&lt;40ms Sync)
            </button>
          </div>

          <div v-if="joinWatchMode === 'stream'" style="margin-bottom:10px;font-size:12px;">
            <label style="display:flex;align-items:center;gap:6px;cursor:pointer;">
              <input type="checkbox" v-model="streamTranscode" />
              <span>Bandwidth-Saver GPU Live Transcode (1080p AMF/NVENC/QSV H.264 AAC with Offset-Locked Seek Sync — leave unchecked for original 4K/HDR quality)</span>
            </label>
          </div>
          <div v-else-if="joinWatchMode === 'torrent'" class="btn-row" style="margin-bottom:10px;">
            <input class="input" v-model="seqMagnetOrTorrent" placeholder="Leave blank to auto-pull room's Private Torrent from ucc.zuhal.dev, or paste magnet/.torrent..." style="flex:1;font-size:12px;" />
          </div>
          <div v-else class="btn-row" style="margin-bottom:10px;">
            <input class="input" v-model="customVideoPath" placeholder="Auto-matches your local movie/episode by title, or pick file..." style="flex:1;font-size:12px;" />
            <button class="btn btn-sm btn-pink" @click="pickCustomVideoFile">Pick Local Copy</button>
          </div>

          <button v-if="joinWatchMode === 'torrent'" class="btn btn-cyan" :disabled="busy || seqActive || dash?.localOnly" @click="joinSequentialTorrentStream">
            <BreezeIcon name="play" :size="13" /> Join Sequential Private Torrent &amp; Open Synced mpv
          </button>
          <button v-else class="btn btn-emerald" :disabled="busy || dash?.role !== 'guest'" @click="joinFriendWatchPlayback">
            <BreezeIcon name="play" :size="13" /> Launch Synced mpv Player With Friend
          </button>
          <div v-if="joinWatchMode !== 'torrent' && dash?.role !== 'guest'" style="font-size:11.5px;color:var(--text-amber);margin-top:8px;">
            Connect to your friend's <code>ucc-cloud://</code> or <code>ucc-party://</code> invite link above (or pick Mode C Sequential Private Torrent) to join as Guest.
          </div>
        </div>
      </div>

      <!-- WAVE 3: ZERO-TAILSCALE WEBRTC 60 FPS LIVE STREAM & PARTY VOICE CHAT (STUN + TURN TLS 443) -->
      <div class="card accent-cyan" style="margin-top:14px;">
        <div class="card-title" style="flex-wrap:wrap;gap:8px;">
          <span>Zero-Tailscale WebRTC 60 FPS Live Stream, Game Screen-Share &amp; Party Voice Chat (CGNAT STUN + TURN TLS 443)</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-emerald" :disabled="!dash || dash.localOnly || rtcConnecting || switchingRoom" @click="startWebRtcPartySession(false)">
              <BreezeIcon name="mic" :size="12" /> {{ rtcActive ? 'Reconnect Voice' : 'Join Party Voice' }}
            </button>
            <button class="btn btn-sm btn-purple" :disabled="!dash || dash.localOnly || rtcConnecting || switchingRoom" @click="startWebRtcPartySession(true)">
              <BreezeIcon name="tv" :size="12" /> Share 60 FPS Movie / Game Window
            </button>
            <button v-if="rtcActive" class="btn btn-sm" :class="rtcMicMuted ? 'btn-amber' : 'btn-cyan'" @click="toggleRtcMicMute">
              <BreezeIcon :name="rtcMicMuted ? 'mic-off' : 'mic'" :size="12" /> {{ rtcMicMuted ? 'Unmute Mic' : 'Mute Mic' }}
            </button>
            <button v-if="rtcActive || rtcRemoteStreamActive" class="btn btn-sm btn-rose" @click="stopWebRtcPartySession">
              <BreezeIcon name="x" :size="12" /> Hang Up
            </button>
          </div>
        </div>
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:10px;font-size:11.8px;color:var(--text-muted);">
          <span>{{ rtcStatusNote }}</span>
          <label style="display:inline-flex;align-items:center;gap:6px;">
            <span>Friend Volume ({{ rtcRemoteVolume }}%):</span>
            <input type="range" min="0" max="100" v-model.number="rtcRemoteVolume" @input="updateRtcRemoteVolume" style="width:110px;" />
          </label>
        </div>
        <div ref="remoteAudioContainerEl" style="display:none;"></div>
        <video
          ref="remoteRtcVideoEl"
          v-show="rtcRemoteStreamActive"
          autoplay
          playsinline
          controls
          style="width:100%;max-height:460px;margin-top:10px;border-radius:10px;background:#000;border:1px solid var(--border);"
        ></video>
      </div>
    </div>

    <!-- =================================================================== -->
    <!-- SECTION 2: PLAY GAMES TOGETHER (DRM-FREE LAN + PARITY + SUNSHINE)   -->
    <!-- =================================================================== -->
    <div v-else>
      <div class="grid-2" style="margin-bottom:14px;">
        <!-- Bridge 1: Native UDP LAN Broadcast Relay for DRM-Free & LAN Games -->
        <div class="card accent-teal">
          <div class="card-title">
            <span>1. Native UDP LAN Broadcast Relay (DRM-Free &amp; LAN Co-Op Over Internet)</span>
            <span class="badge" :class="dash?.lanRelay?.enabled ? 'badge-emerald' : 'badge-amber'">
              {{ dash?.lanRelay?.enabled ? `ACTIVE (TX ${dash.lanRelay.txPackets} / RX ${dash.lanRelay.rxPackets})` : 'Standby' }}
            </span>
          </div>
          <div class="card-sub">
            Tunnels game LAN discovery broadcast packets (<code>UDP 255.255.255.255</code>) directly across your Tailscale peer mesh so DRM-Free &amp; classic LAN co-op games show your friend's lobby inside the game's standard <em>Local Network / LAN</em> menu — zero Hamachi or Radmin needed!
          </div>
          <div class="btn-row" style="margin-top:8px;">
            <input class="input" v-model="customRelayPortsCsv" placeholder="Game UDP ports CSV (e.g. 27015, 7777, 14242, 6112)" style="flex:1;font-size:11.8px;" />
            <button
              class="btn btn-sm"
              :class="dash?.lanRelay?.enabled ? 'btn-rose' : 'btn-emerald'"
              @click="toggleLanBroadcastRelay(!dash?.lanRelay?.enabled)"
            >
              {{ dash?.lanRelay?.enabled ? 'Stop LAN Relay' : 'Enable UDP LAN Relay' }}
            </button>
          </div>
          <div style="font-size:11px;color:var(--text-muted);margin-top:6px;">Status: {{ dash?.lanRelay?.statusNote }}</div>
        </div>

        <!-- Bridge 2: 1-Copy Couch-Over-Internet (Sunshine 120 FPS + Split-Screen) -->
        <div class="card accent-purple">
          <div class="card-title">
            <span>2. 1-Copy Couch-Over-Internet (Split-Screen &amp; Local Co-Op at 120 FPS)</span>
            <span class="badge" :class="sunshineState?.sunshineRunning ? 'badge-emerald' : 'badge-indigo'">
              {{ sunshineState?.sunshineRunning ? 'Sunshine Host Running' : 'On-Demand' }}
            </span>
          </div>
          <div class="card-sub">
            Only 1 PC needs the game (even DRM-Free split-screen or emulator games!). Host streams ultra-low-latency 120 FPS video via Sunshine while your friend connects with Moonlight — their controller plugs straight in as Player 2 XInput!
          </div>
          <div class="btn-row" style="margin-top:8px;flex-wrap:wrap;">
            <button v-if="!sunshineState?.sunshineInstalled" class="btn btn-sm btn-emerald" @click="sunshineAct('install-sunshine')">Install Sunshine Host</button>
            <button v-else-if="!sunshineState?.sunshineRunning" class="btn btn-sm btn-emerald" @click="sunshineAct('start-sunshine')">Start Sunshine 120 FPS Host</button>
            <button v-else class="btn btn-sm btn-rose" @click="sunshineAct('stop-sunshine')">Stop Sunshine</button>
            <button v-if="sunshineState?.sunshinePinUrl" class="btn btn-sm btn-cyan" @click="openExternalUrl(sunshineState.sunshinePinUrl)">Pair Friend's Moonlight PIN</button>
            <button class="btn btn-sm btn-pink" @click="navigateToFeature({ tab: 'tab-games', subTab: 'coop' })">Single-Instance &amp; Nucleus Split-Screen</button>
            <button class="btn btn-sm btn-indigo" @click="store.steamParityModal = { open: true, tab: 'replay', prefillGameId: '' }">Valve A2S Server Browser</button>
          </div>
        </div>
      </div>

      <!-- Bridge 3: Shared Library Matcher & Pre-Launch Game Version / SHA-256 Parity Checker -->
      <div class="card accent-emerald">
        <div class="card-title" style="flex-wrap:wrap;gap:8px;">
          <span>3. Shared Library &amp; Pre-Launch Version Parity Matcher (Prevents 'Version Mismatch'!)</span>
          <button class="btn btn-sm btn-emerald" :disabled="compareBusy" @click="runCompareLibraries()">
            {{ compareBusy ? 'Comparing Libraries…' : 'Compare Libraries & Check Version Parity' }}
          </button>
        </div>

        <div v-if="!sharedLib" style="font-size:12px;color:var(--text-muted);padding:10px 0;">
          Connect to a friend's room above and click <strong>Compare Libraries &amp; Check Version Parity</strong> to see every game you both have installed, verify matching game builds/hashes before launching, and 1-click launch together.
        </div>

        <template v-else>
          <div class="btn-row" style="margin:8px 0 12px 0;flex-wrap:wrap;">
            <span class="badge badge-emerald">Both Installed: {{ sharedLib.bothInstalledCount }}</span>
            <span class="badge badge-indigo">Both Own (1 Needs Install): {{ sharedLib.bothOwnedCount }}</span>
            <span class="badge badge-pink">Your 1-Copy Couch-Streamable Co-Op Games: {{ sharedLib.couchStreamCount }}</span>
          </div>

          <div v-if="sharedLib.bothInstalled?.length" style="display:flex;flex-direction:column;gap:6px;max-height:380px;overflow-y:auto;">
            <div
              v-for="g in sharedLib.bothInstalled"
              :key="g.id"
              style="display:flex;justify-content:space-between;align-items:center;gap:10px;padding:8px 11px;background:var(--surface-row);border:1px solid var(--border-subtle);border-radius:8px;flex-wrap:wrap;"
            >
              <div>
                <strong>{{ g.name }}</strong>
                <span v-if="g.isCoop" class="badge badge-pink" style="margin-left:6px;">Co-Op</span>
                <span class="badge" :class="g.parityOk ? 'badge-emerald' : 'badge-amber'" style="margin-left:6px;">
                  {{ g.parityLabel }}
                </span>
                <div style="font-size:11px;color:var(--text-muted);margin-top:2px;">
                  You: {{ g.mySource }} ({{ g.myVersion }}) • {{ sharedLib.friendNickname }}: {{ g.friendSource }} ({{ g.friendVersion }})
                </div>
              </div>
              <div class="btn-row">
                <button v-if="!g.parityOk" class="btn btn-sm btn-amber" @click="navigateToFeature({ tab: 'tab-games', subTab: 'updates' })">
                  Fix Version in Updates
                </button>
                <button v-if="g.steamAppId" class="btn btn-sm btn-indigo" @click="openExternalUrl(`steam://rungameid/${g.steamAppId}`)">
                  Steam Launch
                </button>
                <button class="btn btn-sm btn-emerald" @click="launchMatchedGame(g)">
                  Auto-Tune &amp; Launch
                </button>
              </div>
            </div>
          </div>
        </template>
      </div>
      <!-- Bridge 4: Canonical 1-Click Link to DRM-Free Dedicated Servers & Peacock Live Events Hub (Consolidated into Games -> Co-Op) -->
      <div class="card accent-teal" style="margin-top:14px;">
        <div class="card-title" style="flex-wrap:wrap;gap:8px;">
          <span>4. DRM-Free Dedicated Servers, Hitman Peacock &amp; Community Master Servers</span>
          <button class="btn btn-sm btn-teal" @click="navigateToFeature({ tab: 'tab-games', subTab: 'coop' })">
            Open DRM-Free Multiplayer &amp; Peacock Hub →
          </button>
        </div>
        <div class="card-sub">
          Host &amp; manage dedicated LAN/Tailscale game servers, HITMAN Peacock live events, BeamMP, Seamless Co-Op, and retro master servers in one canonical panel inside <strong>Games → Co-Op &amp; Multiplayer</strong>.
        </div>
      </div>

      <!-- Bridge 5: Wave 3 1-Click Encrypted Co-Op Mod / Turkish Patch / Save Pack Sharing (ucc-pack://) -->
      <div class="card accent-pink" style="margin-top:14px;">
        <div class="card-title" style="flex-wrap:wrap;gap:8px;">
          <span>5. 1-Click E2E Encrypted Co-Op Mod, Türkçe Yama &amp; Save Pack Sharing (<code>ucc-pack://</code> • Auto-Backup &amp; Rollback)</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-cyan" :disabled="packBusy" @click="loadCloudSharedPacks">
              <BreezeIcon name="refresh" :size="11" /> Refresh Cloud Packs ({{ cloudSharedPacks.length }})
            </button>
            <span class="badge badge-emerald">AES-256-GCM + SHA-256 Verified</span>
          </div>
        </div>
        <div class="grid-2" style="gap:12px;margin-top:8px;">
          <div style="background:var(--surface-row);padding:10px;border-radius:9px;border:1px solid var(--border-subtle);">
            <div style="font-weight:700;font-size:12px;margin-bottom:6px;">Bundle &amp; Share From Installed Game</div>
            <div style="display:grid;grid-template-columns:1fr 170px;gap:6px;margin-bottom:6px;">
              <select class="select" v-model="packGameId">
                <option v-for="g in installedGamesForPacks" :key="g.id" :value="g.id">{{ g.name }}</option>
              </select>
              <select class="select" v-model="packKind">
                <option value="coop_mod">Co-Op Mod Pack</option>
                <option value="turkish_patch">Türkçe Yama / Lang</option>
                <option value="save_bundle">Co-Op Save Bundle</option>
                <option value="config_preset">HDR / Config Preset</option>
              </select>
            </div>
            <div class="btn-row">
              <input class="input" v-model="packTitleInput" placeholder="Optional label (e.g. Elden Ring Seamless Co-Op + TR)..." style="flex:1;font-size:11.8px;" />
              <button class="btn btn-sm btn-pink" :disabled="packBusy" @click="createAndShareCoopPack">
                <BreezeIcon name="layers" :size="12" /> Build &amp; Copy Link
              </button>
            </div>
            <input v-if="packShareUriOut" class="input" readonly :value="packShareUriOut" style="width:100%;margin-top:6px;font-family:Consolas,monospace;font-size:11px;" />
          </div>

          <div style="background:var(--surface-row);padding:10px;border-radius:9px;border:1px solid var(--border-subtle);">
            <div style="font-weight:700;font-size:12px;margin-bottom:6px;">Install Friend's <code>ucc-pack://</code> (Automatic Backup Armed)</div>
            <div class="btn-row" style="margin-bottom:8px;">
              <input class="input" v-model="packInstallInput" placeholder="Paste friend's ucc-pack://ucc.zuhal.dev/... link or .ucc-pack file..." style="flex:1;font-size:11.8px;" @keydown.enter="installFriendCoopPack" />
              <button class="btn btn-sm btn-emerald" :disabled="packBusy" @click="installFriendCoopPack">
                <BreezeIcon name="download" :size="12" /> Verify &amp; Install
              </button>
            </div>
            <div v-if="installedPacks.filter(p => !p.rolledBack).length" style="display:flex;flex-direction:column;gap:5px;max-height:140px;overflow-y:auto;">
              <div v-for="pk in installedPacks.filter(p => !p.rolledBack)" :key="pk.packId" style="display:flex;justify-content:space-between;align-items:center;font-size:11.5px;padding:4px 7px;background:var(--bg-card);border-radius:6px;">
                <span><strong>{{ pk.title }}</strong> ({{ pk.fileCount }} files &rarr; {{ pk.gameName }})</span>
                <button class="btn btn-sm btn-amber" :disabled="packBusy" @click="rollbackCoopPack(pk.packId)">
                  <BreezeIcon name="undo" :size="11" /> 1-Click Rollback
                </button>
              </div>
            </div>
            <div v-if="cloudSharedPacks.length" style="margin-top:8px;border-top:1px solid var(--border-subtle);padding-top:7px;">
              <div style="font-weight:700;font-size:11.5px;color:var(--text-cyan);margin-bottom:5px;">
                Cloud Room Shared Packs ({{ cloudSharedPacks.length }})
              </div>
              <div style="display:flex;flex-direction:column;gap:5px;max-height:150px;overflow-y:auto;">
                <div
                  v-for="cp in cloudSharedPacks"
                  :key="cp.packId || cp.id"
                  style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;font-size:11.5px;padding:5px 8px;background:var(--bg-card);border-radius:6px;"
                >
                  <span>
                    <strong>{{ cp.title || cp.gameName || cp.packId }}</strong>
                    <span v-if="cp.gameName && cp.title && cp.title !== cp.gameName" style="color:var(--text-muted);"> ({{ cp.gameName }})</span>
                    <span v-if="cp.sharedBy || cp.author" style="color:var(--text-muted);"> • by {{ cp.sharedBy || cp.author }}</span>
                  </span>
                  <div class="btn-row" style="gap:4px;">
                    <button
                      v-if="cp.shareUri || cp.packUri || cp.uri || cp.packId"
                      class="btn btn-sm btn-emerald"
                      :disabled="packBusy"
                      @click="installCloudSharedPack(cp)"
                    >
                      <BreezeIcon name="download" :size="11" /> Install
                    </button>
                    <button
                      class="btn btn-sm btn-rose"
                      :disabled="packBusy"
                      @click="deleteCloudSharedPack(cp.packId || cp.id)"
                      title="Delete shared pack from Cloud Room"
                    >
                      <BreezeIcon name="trash" :size="11" /> Delete
                    </button>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.qr-wrap {
  width: 76px;
  height: 76px;
  background: white;
  padding: 4px;
  border-radius: 8px;
  flex-shrink: 0;
  overflow: hidden;
}
.qr-wrap :deep(svg) {
  width: 100%;
  height: 100%;
  display: block;
}
</style>
