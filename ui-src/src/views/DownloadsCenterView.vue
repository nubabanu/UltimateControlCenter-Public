<script setup>
import { ref, reactive, computed, onMounted, onUnmounted, watch, defineAsyncComponent } from 'vue';
import { store, api, notify, switchTab, navigateToFeature, openHydraModal, openUpdatesModal, openExternalUrl } from '../stores/appStore';
import { useViewPref } from '../utils/viewPrefs';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from '../components/BreezeIcon.vue';

const Wave6OpenMediaHubPanel = defineAsyncComponent(() => import('../components/Wave6OpenMediaHubPanel.vue'));
const downloadsSection = useViewPref('downloadsHub', 'section', 'queue'); // queue | open_media

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-downloads') return;
  if (nav.subTab && ['queue', 'open_media'].includes(nav.subTab)) {
    downloadsSection.value = nav.subTab;
  }
  store.pendingNav = null;
}, { immediate: true });

const dlStatus = ref(store.downloadsStatus || null);
const musicJobs = ref([]);
const recentItems = ref([]);
const updatesInventory = ref(null);
const updatesDash = ref(null);
const updateChannelFilter = ref('all'); // all | DRM-Free | GOG | Epic | Steam
const scanUpdatesBusy = ref(false);
const coverageSearch = ref('');
const selectedCoverage = ref('all');
const coverageRows = computed(() => (updatesInventory.value?.games || []).map(g=>({
  ...g, coverage:g.coverage || (g.ignoreUpdates?'Skipped':g.channel==='Steam'?(g.hasUpdate?'Check launcher':'Manifest only'):
    !g.targetStamp?'Verify installation':g.hasUpdate?'Review offer':!g.upstream?'Unchecked':
    g.upstream.updateConfidence==='up-to-date'?'Matched at check':'Inconclusive')
})));
const coverageCounts = computed(()=>coverageRows.value.reduce((acc,g)=>{
  acc[g.coverage]=(acc[g.coverage]||0)+1;
  return acc;
},{}));
const filteredCoverage = computed(()=>coverageRows.value.filter(g=>
  (selectedCoverage.value==='all'||g.coverage===selectedCoverage.value) &&
  (g.name+' '+g.channel).toLowerCase().includes(coverageSearch.value.trim().toLowerCase())
));
const updateAllBusy = ref(false);
const batchPatchBusy = ref(false);
const patchingGameId = ref('');
const checkingGameId = ref('');
const domainFilter = ref('all'); // all | music | film | tv | game
const quickUrl = ref('');
const quickDir = ref('');
const busy = ref(false);
const pingGuardBusy = ref(false);
const sequentialBusyId = ref('');
const peakSpeed = ref(0);
const actionNotice = ref({ text: '', isErr: false });
let pollTimer = null;
let pollTick = 0;
let inventoryInFlight = false;
let recentInFlight = false;

function showNotice(text, isErr = false) {
  actionNotice.value = { text, isErr };
  notify(text, isErr);
}

function parseSpeedMb(s) {
  const txt = String(s || '');
  const m = txt.match(/([\d.]+)\s*(KiB|MiB|GiB|KB|MB|GB)\/s/i);
  if (!m) return 0;
  const v = parseFloat(m[1]) || 0;
  const u = m[2].toLowerCase();
  if (u.startsWith('g')) return v * 1024;
  if (u.startsWith('k')) return v / 1024;
  return v;
}

function fmtEta(sec) {
  if (!sec || sec <= 0) return '';
  const h = Math.floor(sec / 3600);
  const m = Math.floor((sec % 3600) / 60);
  const s = Math.floor(sec % 60);
  if (h > 0) return `${h}h ${m}m`;
  if (m > 0) return `${m}m ${s}s`;
  return `${s}s`;
}

let refreshPending = false;
async function refreshInventoryNonBlocking(force = false) {
  if (inventoryInFlight) {
    if (force) refreshPending = true;
    return;
  }
  inventoryInFlight = true;
  try {
    const uInv = await api(`/api/updates/inventory?channel=all${force ? '&refresh=1' : ''}`);
    if (uInv?.ok) updatesInventory.value = uInv;
  } catch {} finally {
    inventoryInFlight = false;
    if (refreshPending) {
      refreshPending = false;
      await refreshInventoryNonBlocking(true);
    }
  }
}

async function refreshRecentNonBlocking() {
  if (recentInFlight) return;
  recentInFlight = true;
  try {
    const r = await api(`/api/downloads/recent-all?domain=${encodeURIComponent(domainFilter.value)}`);
    if (r?.ok) recentItems.value = r.items || [];
  } catch {} finally {
    recentInFlight = false;
  }
}

async function pollAll(forceUpdates = false) {
  try {
    const fetchUpdatesNow = forceUpdates || !updatesInventory.value || (pollTick % 6 === 0);
    const fetchRecentNow = forceUpdates || !recentItems.value.length || (pollTick % 3 === 0);
    pollTick++;

    if (fetchUpdatesNow) refreshInventoryNonBlocking(false);
    if (fetchRecentNow) refreshRecentNonBlocking();

    const [dRes, mRes, uDashRes] = await Promise.allSettled([
      api('/api/downloads/status'),
      api('/api/music/universal/downloads'),
      api('/api/updates/dashboard')
    ]);
    const d = dRes.status === 'fulfilled' ? dRes.value : null;
    const m = mRes.status === 'fulfilled' ? mRes.value : null;
    const uDash = uDashRes.status === 'fulfilled' ? uDashRes.value : null;

    if (d?.ok) {
      dlStatus.value = d;
      store.downloadsStatus = d;
    }
    if (m?.ok) musicJobs.value = m.jobs || [];
    if (uDash?.ok) updatesDash.value = uDash;

    const curSpd = totalSpeedMbps.value;
    if (curSpd > peakSpeed.value) peakSpeed.value = curSpd;

    const actDirect = (d?.directDownloads || []).filter(x => String(x.state || '').toLowerCase() === 'downloading').length;
    const actHydra = (d?.hydraJobs || []).filter(j => !['Completed', 'Error', 'Cancelled', 'ReadyToInstallSetup'].includes(j.status || '')).length;
    const actMusic = Number(m?.activeCount || 0);
    const actSteam = (d?.steam?.activeDownloads || []).length;
    const actQbit = (d?.qbittorrent?.items || []).filter(t => (t.pct || 0) < 100 && !t.isPaused).length;
    const actPatch = (uDash?.activeUpgradeJobs || []).filter(j => !j.finishedAt && !j.isError && !j.linkedHydraJobId).length;
    store.activeDownloadsCount = actDirect + actHydra + actMusic + actSteam + actQbit + actPatch;
  } catch (e) {
    showNotice(`Refresh error: ${e.message || e}`, true);
  }
}

function onLiveRefreshDownloads() {
  pollAll(true);
}

onMounted(() => {
  pollAll();
  pollTimer = setInterval(pollAll, 2500);
  window.addEventListener('ucc-refresh-downloads', onLiveRefreshDownloads);
  window.addEventListener('ucc-refresh-updates', onLiveRefreshDownloads);
});

onUnmounted(() => {
  if (pollTimer) clearInterval(pollTimer);
  window.removeEventListener('ucc-refresh-downloads', onLiveRefreshDownloads);
  window.removeEventListener('ucc-refresh-updates', onLiveRefreshDownloads);
});

const qbit = computed(() => dlStatus.value?.qbittorrent || {});
const qbitItems = computed(() => qbit.value?.items || []);
const steamActive = computed(() => dlStatus.value?.steam?.activeDownloads || []);
const steamQueued = computed(() => dlStatus.value?.steam?.queuedUpdates || []);
const directItems = computed(() => dlStatus.value?.directDownloads || []);
const hydraJobs = computed(() => dlStatus.value?.hydraJobs || []);
const handlers = computed(() => dlStatus.value?.handlers || {});
const qbitFullyConfigured = computed(() => !!qbit.value?.connected);
const qbitStandbyReady = computed(() => !qbit.value?.connected && !!qbit.value?.iniWebUi);
const guard = computed(() => dlStatus.value?.pingGuard || {});
const pingGuardOn = computed(() => !!guard.value.autoGamePingGuardEnabled);
const pingGuardThrottling = computed(() => !!guard.value.throttlingNow);
const guardDown = ref(2048), guardUp = ref(256);
const guardDirty = ref(false);
const rateText = n => !Number.isSafeInteger(n) ? 'Unknown' : n===0 ? 'Unlimited' : (n/1024).toLocaleString() + ' KiB/s';
watch(guard, value => {
  if (guardDirty.value || !value) return;
  guardDown.value = (value.gameDownloadLimitBytes ?? 2097152) / 1024;
  guardUp.value = (value.gameUploadLimitBytes ?? 262144) / 1024;
}, { immediate: true });

async function saveGameLimits(patch) {
  if (pingGuardBusy.value) return;
  if (patch.keep && !await askConfirm('Keep the current qBittorrent limits and discard the saved restoration record?', 'Close recovery?')) return;
  if (!patch.restore && !patch.keep && patch.enabled !== false) {
    if (![guardDown.value, guardUp.value].every(v => Number.isSafeInteger(v) && v >= 0 && v <= 2097151)) {
      showNotice('Enter whole KiB/s between 0 and 2097151.', true);
      return;
    }
    patch.downloadLimitBytes = guardDown.value * 1024;
    patch.uploadLimitBytes = guardUp.value * 1024;
  }
  pingGuardBusy.value = true;
  try {
    const r = await api('/api/downloads/torrent/ping-guard', patch);
    showNotice(r?.message || 'Check the current game limits.', !r?.ok);
    if (r?.ok) guardDirty.value = false;
    await pollAll();
  } catch(e) { showNotice(e.message || 'Check qBittorrent before retrying.', true); }
  finally { pingGuardBusy.value = false; }
}

async function toggleSequentialTorrent(row) {
  if (!row?.id || sequentialBusyId.value) return;
  sequentialBusyId.value = String(row.id);
  try {
    const r = await api('/api/downloads/torrent/sequential', { hash: row.id });
    const fallback = r?.playableNow
      ? `Sequential Cinema Mode ON (${r.progressPct ?? row.pct}% buffered) — ready to watch while downloading!`
      : 'Updated Watch-While-Downloading Sequential Mode.';
    showNotice(r?.message || fallback, !r?.ok);
    await pollAll();
  } finally {
    sequentialBusyId.value = '';
  }
}

// Non-Steam Media Queue Rows (Hydra Segmented/MonoTorrent/Debrid/Legendary, Music, Direct HTTP, qBittorrent)
const mediaRows = computed(() => {
  const rows = [];

  for (const upg of (updatesDash.value?.activeUpgradeJobs || [])) {
    if (upg.linkedHydraJobId && upg.phase === 'Downloading') continue; // tracked live by hydraJobs while downloading
    const st = upg.isError || upg.phase === 'Error' ? 'failed'
      : (upg.phase === 'Completed' ? 'completed' : 'downloading');
    rows.push({
      uid: `upg_${upg.id}`,
      id: upg.id,
      engine: 'patcher',
      domain: 'game',
      domainLabel: 'PATCH',
      title: `${upg.gameName} -> ${upg.targetVersion}`,
      sub: `${upg.sourceLabel || 'In-Place Shield Patcher'} • Phase: ${upg.phase}${upg.detail ? ` • ${upg.detail}` : ''}`,
      state: st,
      pct: Math.round(upg.progressPct || (st === 'completed' ? 100 : 50)),
      speedMbps: 0,
      speedText: '',
      etaText: '',
      error: upg.isError ? (upg.detail || 'Patch error') : '',
      path: upg.installDir || '',
      priority: 15
    });
  }

  for (const h of hydraJobs.value) {
    const rawSt = String(h.status || '').toLowerCase();
    const normSt = (rawSt === 'downloading' || rawSt === 'metadata' || rawSt === 'extracting') ? 'downloading'
      : ((rawSt === 'paused' || rawSt === 'passwordrequired') ? 'paused'
      : (rawSt === 'queued' ? 'queued'
      : (rawSt === 'error' ? 'failed'
      : (rawSt === 'cancelled' ? 'cancelled' : 'completed'))));
    const dlMb = Math.round((h.downloadedBytes || 0) / (1024 * 1024));
    const totMb = Math.round((h.totalBytes || 0) / (1024 * 1024));
    const extra = h.kind === 'monotorrent'
      ? `Seeds: ${h.seeds || 0} • Peers: ${h.peers || 0}`
      : (h.segments > 1 ? `${h.segments}x Segmented HTTP` : h.sourceLabel);
    const rawTitle = String(h.gameTitle || h.fileName || '');
    const rawPath = String(h.targetPath || h.saveDir || '');
    const isTv = /\bS\d{1,2}(?:E\d{1,3})?\b|\bSeason\s*\d{1,2}\b|\bComplete\s+Series\b/i.test(rawTitle) || /[\\/]series([\\/]|$)/i.test(rawPath);
    const isFilm = !isTv && (/\b(2160p|1080p|720p|4K|BluRay|BDRip|WEB-DL|WEBRip|YTS)\b/i.test(rawTitle) || /[\\/](films|movies)([\\/]|$)/i.test(rawPath));
    const inferredDom = isTv ? 'tv' : (isFilm ? 'film' : 'game');
    const domLabel = inferredDom === 'tv'
      ? (h.kind === 'monotorrent' ? 'TV • TORRENT' : 'TV')
      : (inferredDom === 'film'
        ? (h.kind === 'monotorrent' ? 'FILM • TORRENT' : 'FILM')
        : (h.kind === 'monotorrent' ? 'TORRENT' : (h.kind === 'legendary' ? 'EPIC' : 'HYDRA')));
    rows.push({
      uid: `hy_${h.id}`,
      id: h.id,
      engine: 'hydra',
      kind: h.kind || '',
      isMagnet: !!h.isMagnet || h.kind === 'monotorrent',
      domain: inferredDom,
      domainLabel: domLabel,
      title: rawTitle,
      sub: `${h.sourceLabel} • ${dlMb}${totMb > 0 ? ` / ${totMb}` : ''} MB • ${extra} • ${h.status}`,
      state: normSt,
      pct: Math.round(h.progressPct || 0),
      speedMbps: h.speedMbps || 0,
      speedText: h.speedMbps > 0 ? `${h.speedMbps} MB/s` : '',
      etaText: fmtEta(h.etaSeconds),
      error: h.error || '',
      passwordRequired: !!h.passwordRequired || rawSt === 'passwordrequired',
      defenderQuarantinedFiles: h.defenderQuarantinedFiles || [],
      path: h.targetPath || h.saveDir || '',
      detectedExePath: h.detectedExePath || '',
      priority: 10
    });
  }

  for (const j of musicJobs.value) {
    rows.push({
      uid: `mus_${j.id}`,
      id: j.id,
      engine: 'music',
      domain: 'music',
      domainLabel: 'MUSIC',
      title: j.title,
      sub: `${j.qualityLabel || 'Audio'} • ${j.completedTracks || 0}/${j.totalTracks || 1} track(s)${j.currentTrack ? ` • ${j.currentTrack}` : ''}`,
      state: j.state,
      pct: Math.round(j.pct || 0),
      speedMbps: parseSpeedMb(j.speed),
      speedText: j.speed || '',
      etaText: '',
      error: j.error || '',
      path: j.saveDir || '',
      priority: j.priority || 0
    });
  }

  for (const d of directItems.value) {
    rows.push({
      uid: `dir_${d.id}`,
      id: d.id,
      engine: 'direct',
      domain: 'direct',
      domainLabel: 'HTTP',
      title: d.fileName,
      sub: `${d.downloadedMb || 0}${d.totalMb > 0 ? ` / ${d.totalMb}` : ''} MB • ${d.startedAt || ''}`,
      state: d.state,
      pct: d.pct || 0,
      speedMbps: d.speedMbps || 0,
      speedText: d.speedMbps > 0 ? `${d.speedMbps} MB/s` : '',
      etaText: '',
      error: d.error || '',
      path: d.savePath || '',
      priority: d.priority || 0
    });
  }

  for (const t of qbitItems.value) {
    const lower = `${t.name} ${t.savePath}`.toLowerCase();
    const dom = lower.includes('series') || /s\d{1,2}e\d{1,2}/i.test(t.name) ? 'tv' : (lower.includes('spiele') || lower.includes('games') ? 'game' : 'film');
    const st = t.pct >= 100 ? 'completed' : (t.isPaused ? 'paused' : (t.speedMbps > 0 ? 'downloading' : 'queued'));
    rows.push({
      uid: `qb_${t.hash || t.name}`,
      id: t.hash,
      engine: 'qbit',
      domain: dom,
      domainLabel: dom === 'tv' ? 'TV' : (dom === 'game' ? 'GAME' : 'FILM'),
      title: t.name,
      sub: `${t.sizeGb} GB • Seeds: ${t.seeds || 0} • ${t.state}`,
      state: st,
      pct: t.pct || 0,
      speedMbps: t.speedMbps || 0,
      speedText: t.speedMbps > 0 ? `${t.speedMbps} MB/s` : '',
      etaText: fmtEta(t.etaSec),
      error: '',
      path: t.savePath || '',
      priority: 0
    });
  }

  const df = domainFilter.value;
  return rows.filter(r => df === 'all' || r.domain === df || (df === 'film' && r.domain === 'direct'));
});

const activeRows = computed(() => mediaRows.value.filter(r => r.state === 'downloading' || r.state === 'converting'));
const queuedRows = computed(() => mediaRows.value.filter(r => r.state === 'queued' || r.state === 'paused').sort((a, b) => (b.priority || 0) - (a.priority || 0)));
const finishedRows = computed(() => mediaRows.value.filter(r => r.state === 'completed' || r.state === 'failed' || r.state === 'cancelled'));
const totalSpeedMbps = computed(() => Math.round(activeRows.value.reduce((s, r) => s + (r.speedMbps || 0), 0) * 100) / 100);
watch(totalSpeedMbps, (spd) => {
  if (spd > peakSpeed.value) peakSpeed.value = spd;
}, { immediate: true });
const visibleSteamUpdates = computed(() => (domainFilter.value === 'all' || domainFilter.value === 'game') ? [...steamActive.value, ...steamQueued.value] : []);

// Unified All-Channel Game Updates (Steam + DRM-Free Standalone + GOG + Epic/Legendary + Hydra 24-Source + GitHub)
const dismissedOffers = ref([]);
const allUnifiedGameUpdates = computed(() => {
  const byKey = new Map();
  const liveSteamMap = new Map();
  for (const s of [...steamActive.value, ...steamQueued.value]) {
    if (s.appId) liveSteamMap.set(String(s.appId), s);
  }

  for (const g of (updatesInventory.value?.games || [])) {
    const stmLive = g.steamVerified && g.steamAppId ? liveSteamMap.get(String(g.steamAppId)) : null;
    if (!g.hasUpdate && !stmLive) continue;
    const cands = g.upstream?.candidates || [];
    // Strictly select ONLY candidates verified newer than the locally installed version (excluding unmanaged GOG client links unless no archive exists)!
    const newerCands = cands.filter(c => c.isNewerThanLocal && (c.links || []).length > 0);
    const actionableCands = newerCands.filter(c => String(c.kind || '').toLowerCase() !== 'gog-client-unmanaged');
    const isCandDelta = c => {
      const k = String(c?.kind || '').toLowerCase();
      if (['gog-client-unmanaged','gog-official','steam-official','legendary-epic'].includes(k)) return false;
      if (typeof c?.deltaDeclared === 'boolean') return c.deltaDeclared;
      if (c?.isPatchOnly || ['hydra-patch'].includes(k)) return true;
      return /\b(update\s+only|patch\s+only|hotfix\s+only|fix\s+only|crack\s*fix|delta\s+patch)\b/i.test(String(c?.releaseTitle || ''));
    };
    const isCandSmartDelta = c => {
      if (!c || isCandDelta(c)) return false;
      if (c.supportsSmartDelta) return true;
      const title = String(c.releaseTitle || '');
      const forcesSolid = /\.(rar|7z)\b/i.test(title);
      const links = c.links || [];
      if (!forcesSolid && links.some(l => !l.isMagnet && (l.isDirectInApp || l.debridCached || /(pixeldrain\.com|gofile\.io|buzzheavier\.com|bzzhr\.|bhvr\.cc|mediafire\.com|\.zip(\?|$|#))/i.test(String(l.uri || ''))) && !/\.(rar|7z|exe|iso)(\?|$|#)/i.test(String(l.uri || '')))) {
        return true;
      }
      if (links.some(l => l.isMagnet) && /\b(portable|pre-?instalado|pre-?installed|steam-?rip|папка\s+игры)\b/i.test(title) && !/\b(fitgirl|dodi|repack|elamigos)\b/i.test(title)) {
        return true;
      }
      return false;
    };
    const deltaCand = actionableCands.find(isCandDelta) || null;
    const smartCand = !deltaCand ? (actionableCands.find(isCandSmartDelta) || null) : null;
    const bestCand = deltaCand || smartCand || actionableCands[0] || null;
    const bestLink = bestCand
      ? ((bestCand.links || []).find(l => !l.isMagnet && (l.debridCached || l.isDirectInApp)) || bestCand.links[0] || null)
      : null;

    const deliveryType = stmLive || g.channel === 'Steam'
      ? 'launcher'
      : (g.updateDeliveryType || (deltaCand ? 'delta_patch' : (bestCand ? 'full_redownload' : 'patch_announced')));
    const isDeltaPatch = deliveryType === 'delta_patch';
    const hasSmartDelta = !isDeltaPatch && (!!g.hasSmartDelta || !!smartCand);
    const smartDeltaMode = g.smartDeltaMode || bestCand?.smartDeltaMode || (smartCand ? (bestLink?.isMagnet ? 'torrent-seed' : 'zip-range') : '');
    const isFullRedownload = deliveryType === 'full_redownload' && !hasSmartDelta;

    const pendingMb = stmLive ? (stmLive.totalMb || Math.round((stmLive.totalGb || 0) * 1024 * 10) / 10) : (g.steamPendingMb || 0);
    const pct = stmLive ? (stmLive.pct || 0) : (g.steamPct || 0);
    const statusLabel = stmLive
      ? (stmLive.statusLabel || 'Delta Patch')
      : (isDeltaPatch ? 'Delta Patch' : (isFullRedownload ? 'Full Re-Download' : 'Patch Announced'));

    const key = g.channel === 'Steam' && g.steamVerified && g.steamAppId ? `steam:${g.steamAppId}` : `game:${g.id}`;
    if (stmLive && g.steamAppId) liveSteamMap.delete(String(g.steamAppId));

    if (dismissedOffers.value.includes(JSON.stringify([g.id, g.targetStamp, g.upstream?.latestSource || g.channel, g.upstream?.latestVersion]))) continue;
    byKey.set(key, {
      key,
      id: g.id,
      targetStamp: g.targetStamp,
      name: g.name,
      channel: g.channel || 'DRM-Free',
      steamAppId: g.steamAppId || '',
      installDir: g.installDir || '',
      localVersion: g.localVersion || 'Installed',
      latestVersion: g.upstream?.latestVersion || (stmLive ? 'Check Steam' : 'Verify build'),
      latestSource: g.upstream?.latestSource || (g.channel === 'Steam' ? 'Steam Client Manifest' : g.channel),
      summaryNote: g.upstream?.summaryNote || '',
      officialPatchUrl: g.upstream?.officialPatchUrl || '',
      protectedBadges: g.protectedBadges || [],
      deliveryType,
      isDeltaPatch,
      hasSmartDelta,
      smartDeltaMode,
      isFullRedownload,
      statusLabel,
      pendingMb,
      pct,
      bestCandidate: bestCand,
      bestLink
    });
  }

  // Include any live Steam manifest update not yet in inventory snapshot
  for (const [appId, s] of liveSteamMap.entries()) {
    byKey.set(`steam:${appId}`, {
      key: `steam:${appId}`,
      id: `steam_${appId}`,
      name: s.name,
      channel: 'Steam',
      steamAppId: String(appId),
      installDir: '',
      localVersion: 'Installed',
      latestVersion: 'Check Steam',
      latestSource: 'Steam Client Manifest',
      summaryNote: '',
      officialPatchUrl: '',
      protectedBadges: [],
      deliveryType: 'launcher',
      isDeltaPatch: false,
      isFullRedownload: false,
      statusLabel: s.statusLabel || 'Delta Patch',
      pendingMb: s.totalMb || Math.round((s.totalGb || 0) * 1024 * 10) / 10,
      pct: s.pct || 0,
      bestCandidate: null,
      bestLink: null
    });
  }

  const delivRank = u => (u.isDeltaPatch ? 0 : (u.hasSmartDelta ? 1 : (u.isFullRedownload ? 2 : 3)));
  const rank = ch => (ch === 'DRM-Free' ? 0 : ch === 'GOG' ? 1 : ch === 'Epic' ? 2 : 3);
  return Array.from(byKey.values()).sort((a, b) => delivRank(a) - delivRank(b) || rank(a.channel) - rank(b.channel) || a.name.localeCompare(b.name));
});

const deltaPatchUpdatesCount = computed(() => allUnifiedGameUpdates.value.filter(u => u.isDeltaPatch).length);
const smartDeltaUpdatesCount = computed(() => allUnifiedGameUpdates.value.filter(u => u.hasSmartDelta).length);
const fullRedownloadUpdatesCount = computed(() => allUnifiedGameUpdates.value.filter(u => u.isFullRedownload).length);
const announcedUpdatesCount = computed(() => allUnifiedGameUpdates.value.filter(u => u.deliveryType === 'patch_announced').length);

const visibleGameUpdates = computed(() => {
  if (domainFilter.value !== 'all' && domainFilter.value !== 'game') return [];
  if (updateChannelFilter.value === 'all') return allUnifiedGameUpdates.value;
  if (updateChannelFilter.value === 'delta_patch') return allUnifiedGameUpdates.value.filter(u => u.isDeltaPatch);
  if (updateChannelFilter.value === 'smart_delta') return allUnifiedGameUpdates.value.filter(u => u.hasSmartDelta);
  if (updateChannelFilter.value === 'full_redownload') return allUnifiedGameUpdates.value.filter(u => u.isFullRedownload);
  if (updateChannelFilter.value === 'patch_announced') return allUnifiedGameUpdates.value.filter(u => u.deliveryType === 'patch_announced');
  return allUnifiedGameUpdates.value.filter(u => u.channel === updateChannelFilter.value);
});

function countUpdatesByChannel(ch) {
  return allUnifiedGameUpdates.value.filter(u => u.channel === ch).length;
}

const unscannedNonSteamCount = computed(() => Number(updatesInventory.value?.counts?.unscannedNonSteam || 0));
function channelBadgeClass(ch) {
  if (ch === 'DRM-Free') return 'badge-amber';
  if (ch === 'GOG') return 'badge-purple';
  if (ch === 'Epic') return 'badge-indigo';
  if (ch === 'Steam') return 'badge-emerald';
  return 'badge-teal';
}

async function scanNonSteamUpdatesFromQueue(remaining = false) {
  scanUpdatesBusy.value = true;
  try {
    showNotice('Scanning all DRM-Free Standalone, GOG & Epic installed games against GOG Public Builds, Hydra 24-Source Feeds, Steam Patchnotes & GitHub Releases...');
    const r = await api('/api/updates/scan', { scope: remaining ? 'unchecked' : 'supported', maxGames: 500 });
    if (r?.inventory?.ok) updatesInventory.value = r.inventory;
    showNotice(r?.message || 'Completed upstream update scan across DRM-Free, GOG & Epic games!', !r?.ok);
    await pollAll(true);
  } finally {
    scanUpdatesBusy.value = false;
  }
}

async function runUpdateAllFromQueue() {
  updateAllBusy.value = true;
  try {
    showNotice('Running Unified Update Pass (Steam + Headless Epic Legendary + RenoDX HDR Shaders + DRM-Free & GOG Upstream Scanner)...');
    const r = await api('/api/updates/update-all', { wakeStoreClients: false });
    showNotice(r?.message || 'Unified multi-launcher & DRM-Free update check complete!', !r?.ok);
    await pollAll(true);
  } finally {
    updateAllBusy.value = false;
  }
}

function runBatchAutoPatchFromQueue() {
  openUpdatesModal('scanner');
}

async function openAutoDropFolderFromQueue() {
  const r = await api('/api/updates/open-drop-folder', {});
  showNotice(r?.message || 'Opened Auto-Patch Drop Folder.', !r?.ok);
}

async function refreshSingleGameFromQueue(u) {
  if (!u?.id) return;
  checkingGameId.value = u.id;
  try {
    showNotice(`Checking GOG + Hydra 24-Source + Steam + GitHub feeds for ${u.name}...`);
    const r = await api('/api/updates/check-game', { gameId: u.id, includeHydra: true });
    const freshInv = await api('/api/updates/inventory?channel=all&refresh=1');
    if (freshInv?.ok) updatesInventory.value = freshInv;
    showNotice(r?.result?.summaryNote || `Refreshed upstream sources for ${u.name}.`, !r?.ok);
    await pollAll(true);
  } finally {
    checkingGameId.value = '';
  }
}

async function applyLocalPatchFromQueue(u) {
  if (!u?.id) return;
  const pick = await api('/api/playnite-parity/pick-file', {
    title: `Select Patch Archive or Setup for ${u.name} (.zip, .7z, .rar, .exe)`,
    filter: 'Patch Archives & Installers (*.zip;*.7z;*.rar;*.exe)|*.zip;*.7z;*.rar;*.exe|All Files (*.*)|*.*'
  });
  if (!pick?.ok || !pick.path) return;
  patchingGameId.value = u.id;
  try {
    showNotice(`Preparing preview for ${u.name}…`);
    const r = await api('/api/updates/apply-local', {
      gameId: u.id,
      targetStamp: u.targetStamp,
      path: pick.path,
      targetVersion: null
    });
    showNotice(r?.message || 'Check the package.', !r?.ok);
    if (r?.upgradeJob) openUpdatesModal('jobs', u.id);
    const freshInv = await api('/api/updates/inventory?channel=all&refresh=1');
    if (freshInv?.ok) updatesInventory.value = freshInv;
    await pollAll(true);
  } finally {
    patchingGameId.value = '';
  }
}

function markUpToDateFromQueue(u) {
  if (!u?.id || !u.targetStamp || !u.latestVersion || !/\d/.test(u.latestVersion)) return;
  const key = JSON.stringify([u.id, u.targetStamp, u.latestSource, u.latestVersion]);
  dismissedOffers.value = [...dismissedOffers.value.filter(x => x !== key), key].slice(-256);
  showNotice('This offer is hidden for this session. Installed version unchanged.');
}

async function applyOneClickInPlacePatch(u) {
  if (!u?.bestCandidate || !u?.bestLink?.uri) {
    openUpdatesModal('patcher', u.id);
    return;
  }
  if (!(await askConfirm({ title: 'Review update source',
    message: `${u.name}\n${u.installDir}\n${u.bestCandidate.releaseTitle || u.bestCandidate.sourceName} · ${u.bestCandidate.fileSize || 'Size unknown'}\n\nStore clients control installations. File packages may include a full download and require review in Update Jobs.`,
    confirmText: 'Request update' }))) return;
  patchingGameId.value = u.id;
  try {
    const r = await api('/api/updates/apply-remote', {
      gameId: u.id,
      targetStamp: u.targetStamp,
      uri: u.bestLink.uri,
      targetVersion: u.bestCandidate.detectedVersion || '',
      sourceLabel: `${u.bestCandidate.sourceName} (${u.bestLink.label})`
    });
    if (r?.ok) {
      showNotice(r.message || `Request sent for ${u.name}!`);
      await pollAll(true);
    } else if ((r?.requiresBrowserFallback || r?.download?.requiresBrowserFallback) && /^https?:\/\//i.test(u.bestLink.uri)) {
      showNotice(`${r.message || 'Hoster requires browser session.'} Opening link — then apply the downloaded archive in Patcher!`, true);
      openExternalUrl(u.bestLink.uri);
      openUpdatesModal('patcher', u.id);
    } else {
      showNotice(r?.message || 'Opening Patcher Studio to pick alternate source...', true);
      openUpdatesModal('patcher', u.id);
    }
  } finally {
    patchingGameId.value = '';
  }
}

function badgeForDomain(d) {
  if (d === 'music') return 'badge-indigo';
  if (d === 'film') return 'badge-gold';
  if (d === 'tv') return 'badge-indigo';
  if (d === 'game') return 'badge-emerald';
  return 'badge-teal';
}

function badgeForState(s) {
  if (s === 'completed') return 'badge-emerald';
  if (s === 'downloading' || s === 'converting') return 'badge-cyan';
  if (s === 'paused') return 'badge-amber';
  if (s === 'failed' || s === 'cancelled') return 'badge-rose';
  return 'badge-indigo';
}

async function rowAction(row, action) {
  let r = null;
  if (row.engine === 'music') {
    if (action === 'pause') r = await api('/api/music/universal/pause', { id: row.id });
    else if (action === 'resume' || action === 'retry') r = await api('/api/music/universal/resume', { id: row.id });
    else if (action === 'cancel') r = await api('/api/music/universal/cancel', { id: row.id });
    else if (action === 'remove') r = await api('/api/music/universal/remove', { id: row.id });
    else if (action === 'top' || action === 'up' || action === 'down') r = await api('/api/music/universal/priority', { id: row.id, dir: action });
  } else if (row.engine === 'direct') {
    if (action === 'pause') r = await api('/api/downloads/pause', { id: row.id });
    else if (action === 'resume' || action === 'retry') r = await api('/api/downloads/resume', { id: row.id });
    else if (action === 'cancel') r = await api('/api/downloads/cancel', { id: row.id });
    else if (action === 'remove') r = await api('/api/downloads/remove', { id: row.id });
    else if (action === 'top' || action === 'up' || action === 'down') r = await api('/api/downloads/priority', { id: row.id, dir: action });
    else if (action === 'open') r = await api('/api/downloads/open', { id: row.id, folder: false });
  } else if (row.engine === 'hydra') {
    if (action === 'handoff-qbit') r = await api('/api/downloads/handoff-to-qbit', { id: row.id });
    else if (action === 'pause') r = await api('/api/hydra-parity/jobs/control', { id: row.id, action: 'pause' });
    else if (action === 'resume' || action === 'retry') r = await api('/api/hydra-parity/jobs/control', { id: row.id, action: 'resume' });
    else if (action === 'cancel') r = await api('/api/hydra-parity/jobs/control', { id: row.id, action: 'cancel' });
    else if (action === 'remove') r = await api('/api/hydra-parity/jobs/control', { id: row.id, action: 'remove' });
  } else if (row.engine === 'qbit') {
    if (action === 'pause') r = await api('/api/downloads/qbittorrent/control', { action: 'pause', hash: row.id });
    else if (action === 'resume') r = await api('/api/downloads/qbittorrent/control', { action: 'resume', hash: row.id });
    else if (action === 'recheck') r = await api('/api/downloads/qbittorrent/control', { action: 'recheck', hash: row.id });
    else if (action === 'remove' || action === 'cancel') r = await api('/api/downloads/qbittorrent/control', { action: 'delete', hash: row.id });
  } else if (row.engine === 'patcher') {
    showNotice('In-place Game Updater jobs run atomically with Save/Mod Shield and cannot be paused mid-merge; wait for completion or use 1-Click Rollback in Updates & DLC.', false);
    return;
  }
  if (r) showNotice(r.message || 'Done.', !r.ok);
  await pollAll();
}

const selectedUids = ref([]);
const archivePasswords = reactive({});

async function submitArchivePassword(row) {
  const pwd = (archivePasswords[row.id] || '').trim();
  if (!pwd) { showNotice('Enter the archive password first.', true); return; }
  busy.value = true;
  try {
    const r = await api('/api/hydra-parity/jobs/password', { id: row.id, password: pwd });
    showNotice(r?.message || 'Unlocked archive!', !r?.ok);
    if (r?.ok) delete archivePasswords[row.id];
    await pollAll();
  } finally {
    busy.value = false;
  }
}
function toggleDlSelect(uid) {
  const i = selectedUids.value.indexOf(uid);
  if (i >= 0) selectedUids.value.splice(i, 1);
  else selectedUids.value.push(uid);
}
function selectAllActiveQueued() {
  selectedUids.value = [...activeRows.value, ...queuedRows.value].map(r => r.uid);
}
async function batchSelectedAction(action) {
  const pool = [...activeRows.value, ...queuedRows.value, ...finishedRows.value].filter(r => selectedUids.value.includes(r.uid));
  if (!pool.length) { showNotice('Select at least 1 download row first.', true); return; }
  busy.value = true;
  let count = 0;
  try {
    for (const r of pool) {
      await rowAction(r, action);
      count++;
    }
  } finally {
    busy.value = false;
  }
  selectedUids.value = [];
  showNotice(`Applied '${action}' to ${count} selected item(s).`);
}

async function steamAction(cmd, appId = '') {
  const r = await api('/api/hydra/action', { action: 'steamUri', cmd, appId });
  showNotice(r?.message || 'Triggered Steam.', !r?.ok);
}

async function pauseAll() {
  const pausable = [...activeRows.value, ...queuedRows.value.filter(r => r.state !== 'paused')];
  if (!pausable.length && !qbit.value?.connected) {
    showNotice('No active or queued Music, Direct HTTP, Hydra, or qBittorrent downloads to pause. (Steam updates are paused inside Steam.)', false);
    return;
  }
  busy.value = true;
  let count = 0;
  try {
    for (const r of pausable) {
      if (r.engine === 'music') { await api('/api/music/universal/pause', { id: r.id }); count++; }
      else if (r.engine === 'direct') { await api('/api/downloads/pause', { id: r.id }); count++; }
      else if (r.engine === 'hydra') { await api('/api/hydra-parity/jobs/control', { id: r.id, action: 'pause' }); count++; }
    }
    if (qbit.value?.connected) {
      await api('/api/downloads/qbittorrent/control', { action: 'pauseAll', hash: 'all' });
      count++;
    }
  } finally {
    busy.value = false;
  }
  showNotice(`Paused ${count} active/queued download(s).`);
  await pollAll();
}

async function cancelAllActiveQueued() {
  const targets = [...activeRows.value, ...queuedRows.value].filter(r => r.engine !== 'patcher');
  if (!targets.length) { showNotice('No active or queued downloads to cancel.'); return; }
  if (!(await askConfirm(`Cancel all ${targets.length} active/queued download(s)?`, 'Cancel Active Downloads'))) return;
  busy.value = true;
  let count = 0;
  try {
    for (const r of targets) {
      if (r.engine === 'music') { await api('/api/music/universal/cancel', { id: r.id }); count++; }
      else if (r.engine === 'direct') { await api('/api/downloads/cancel', { id: r.id }); count++; }
      else if (r.engine === 'hydra') { await api('/api/hydra-parity/jobs/control', { id: r.id, action: 'cancel' }); count++; }
      else if (r.engine === 'qbit') { await api('/api/downloads/qbittorrent/control', { action: 'delete', hash: r.id }); count++; }
    }
  } finally {
    busy.value = false;
  }
  showNotice(`Cancelled ${count} active/queued download(s).`);
  await pollAll();
}

async function retryAllFailed() {
  const failed = finishedRows.value.filter(r => (r.state === 'failed' || r.state === 'cancelled') && (r.engine === 'music' || r.engine === 'direct' || r.engine === 'hydra'));
  if (!failed.length) { showNotice('No failed/cancelled downloads to retry.'); return; }
  busy.value = true;
  let count = 0;
  try {
    for (const r of failed) {
      if (r.engine === 'music') { await api('/api/music/universal/resume', { id: r.id }); count++; }
      else if (r.engine === 'direct') { await api('/api/downloads/resume', { id: r.id }); count++; }
      else if (r.engine === 'hydra') { await api('/api/hydra-parity/jobs/control', { id: r.id, action: 'resume' }); count++; }
    }
  } finally {
    busy.value = false;
  }
  showNotice(`Retried ${count} failed/cancelled download(s).`);
  await pollAll();
}

async function resumeAll() {
  const paused = queuedRows.value.filter(r => r.state === 'paused');
  if (!paused.length && !qbit.value?.connected) {
    showNotice('No paused Music, Direct HTTP, Hydra, or qBittorrent downloads to resume.', false);
    return;
  }
  busy.value = true;
  let count = 0;
  try {
    for (const r of paused) {
      if (r.engine === 'music') { await api('/api/music/universal/resume', { id: r.id }); count++; }
      else if (r.engine === 'direct') { await api('/api/downloads/resume', { id: r.id }); count++; }
      else if (r.engine === 'hydra') { await api('/api/hydra-parity/jobs/control', { id: r.id, action: 'resume' }); count++; }
    }
    if (qbit.value?.connected) {
      await api('/api/downloads/qbittorrent/control', { action: 'resumeAll', hash: 'all' });
      count++;
    }
  } finally {
    busy.value = false;
  }
  showNotice(`Resumed ${count} paused download group(s).`);
  await pollAll();
}

async function clearCompleted() {
  const finishedHydra = finishedRows.value.filter(r => r.engine === 'hydra');
  const [a, b] = await Promise.all([
    api('/api/downloads/clear', {}),
    api('/api/music/universal/clear-finished', {}),
    ...finishedHydra.map(h => api('/api/hydra-parity/jobs/control', { id: h.id, action: 'remove' }).catch(() => null))
  ]);
  const n = (a?.removed || 0) + (b?.removed || 0) + finishedHydra.length;
  showNotice(n > 0 ? `Cleared ${n} completed/failed record(s).` : 'No completed/failed records to clear.');
  await pollAll();
}

async function restartAndEnableQbit() {
  if(!(await askConfirm('This closes qBittorrent, enables its WebUI on 127.0.0.1 and reopens it. Existing login and share limits stay unchanged. A backup is kept beside the settings file.', 'Restart qBittorrent?'))) return;
  busy.value = true;
  try {
    const r = await api('/api/downloads/qbittorrent/restart-and-enable', {});
    showNotice(r?.message || 'Done.', !r?.ok);
  } finally {
    busy.value = false;
  }
  setTimeout(pollAll, 1500);
}

async function enableQbitWebUiOneClick() {
  if(!(await askConfirm('This saves the WebUI address as 127.0.0.1 in qBittorrent.ini and enables request protection. It keeps existing login and share limits. A backup is kept beside the settings file.', 'Enable local qBittorrent WebUI?'))) return;
  busy.value = true;
  try {
    const r = await api('/api/downloads/qbittorrent/enable-webui', {});
    showNotice(r?.message || 'Enabled qBittorrent WebUI on 127.0.0.1:8080!', !r?.ok);
  } finally {
    busy.value = false;
  }
  setTimeout(pollAll, 1200);
}

async function launchQbit() {
  busy.value = true;
  try {
    const r = await api('/api/downloads/qbittorrent/launch', {});
    showNotice(r?.message || 'Launched qBittorrent.', !r?.ok);
  } finally {
    busy.value = false;
  }
  setTimeout(pollAll, 1500);
}

async function toggleQbitNoSeed() {
  const next = !qbit.value?.noSeedAutoRemove;
  if(!(await askConfirm(next
    ? 'All torrents in qBittorrent will use global ratio and time limits of zero unless individually overridden. Completed entries may be removed from its queue. Files stay on disk.'
    : 'This disables the global ratio and time limits in qBittorrent. Seeding may continue until you stop it.',
    'Change qBittorrent share limits for all downloads?'))) return;
  const r = await api('/api/downloads/qbittorrent/no-seed', { autoRemove: next, globalChangeReviewed:true });
  showNotice(r?.message || 'Done.', !r?.ok);
  await pollAll();
}

async function openFolder(path) {
  if (!path) return;
  const r = await api('/api/setup/open-dir', { dir: path });
  showNotice(r?.message || `Opened ${path}`, !r?.ok);
}

async function browseQuickDir() {
  const r = await api('/api/playnite-parity/pick-folder', { title: 'Choose Download Folder', initialDir: quickDir.value || dlStatus.value?.downloadsDir || '' });
  if (r?.ok && r.path) quickDir.value = r.path;
}

async function queueDirectLink() {
  const lines = quickUrl.value
    .split(/[\r\n]+/)
    .map(s => s.trim())
    .filter(s => /^(https?:\/\/|magnet:\?)/i.test(s));
  if (!lines.length) {
    showNotice('Paste one or more http://, https://, or magnet:? links (1 per line) first.', true);
    return;
  }
  busy.value = true;
  let okCount = 0;
  let lastMsg = '';
  try {
    for (const u of lines) {
      const r = await api('/api/downloads/direct', { url: u, targetDir: quickDir.value.trim() });
      if (r?.ok) okCount++;
      lastMsg = r?.message || lastMsg;
    }
  } finally {
    busy.value = false;
  }
  showNotice(lines.length > 1 ? `Queued ${okCount}/${lines.length} link(s)!` : (lastMsg || 'Queued download.'), okCount === 0);
  if (okCount > 0) { quickUrl.value = ''; await pollAll(); }
}

async function changeDomainFilter(df) {
  domainFilter.value = df;
  refreshRecentNonBlocking();
  await pollAll();
}

const downloadsFilterCount = computed(() =>
  (domainFilter.value !== 'all' ? 1 : 0) + (updateChannelFilter.value !== 'all' ? 1 : 0)
);

async function clearAllDownloadsFilters() {
  const changedDomain = domainFilter.value !== 'all';
  domainFilter.value = 'all';
  updateChannelFilter.value = 'all';
  if (changedDomain) await pollAll();
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Downloads &amp; Queue Manager</h1>
        <p class="section-desc">Live queue for Music, Direct HTTP &amp; qBittorrent torrents, all Game Updates (DRM-Free, GOG, Epic, Hydra &amp; Steam), and recently downloaded media.</p>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-emerald" @click="openUpdatesModal('scanner')">Game Updates &amp; DRM-Free Patcher</button>
        <button class="btn btn-sm btn-cyan" @click="openHydraModal('debrid')">Hydra / Debrid / Torrent Picker</button>
        <button class="btn btn-sm btn-amber" :disabled="busy" @click="pauseAll">Pause All</button>
        <button class="btn btn-sm btn-emerald" :disabled="busy" @click="resumeAll">Resume All</button>
        <button class="btn btn-sm btn-rose" :disabled="busy" @click="cancelAllActiveQueued">Cancel All</button>
        <button v-if="finishedRows.some(r => r.state === 'failed' || r.state === 'cancelled')" class="btn btn-sm btn-purple" :disabled="busy" @click="retryAllFailed">Retry All Failed</button>
        <button class="btn btn-sm btn-cyan" @click="clearCompleted">Clear History</button>
        <button class="btn btn-sm btn-indigo" @click="steamAction('downloads')">Open Steam Queue</button>
        <button class="btn btn-sm btn-teal" @click="navigateToFeature({ tab: 'tab-setup', subTab: 'companions' })">Locations</button>
        <button class="btn btn-sm btn-cyan" @click="pollAll"><BreezeIcon name="refresh" :size="11" /> Refresh</button>
      </div>
    </div>

    <!-- DOWNLOADS & OPEN MEDIA DISCOVERY SUB-TABS -->
    <div style="display:flex;gap:8px;flex-wrap:wrap;margin-bottom:12px;">
      <button class="btn btn-sm btn-cyan" :class="downloadsSection === 'queue' ? 'tab-active' : 'tab-idle'" @click="downloadsSection = 'queue'">
        <BreezeIcon name="download" :size="13" /> Active Queue, Game Updates &amp; Recent Media
      </button>
      <button class="btn btn-sm btn-gold" :class="downloadsSection === 'open_media' ? 'tab-active' : 'tab-idle'" @click="downloadsSection = 'open_media'">
        <BreezeIcon name="globe" :size="13" /> Open Archive Cinema, Lossless FLAC Radio &amp; Indie Feeds
      </button>
    </div>

    <Wave6OpenMediaHubPanel v-if="downloadsSection === 'open_media'" />

    <template v-else>

    <!-- Visible Action Feedback Banner -->
    <div
      v-if="actionNotice.text"
      class="card accent-indigo"
      :style="{
        marginBottom: '12px',
        padding: '8px 12px',
        fontSize: '12px',
        border: actionNotice.isErr ? '1px solid var(--crimson)' : '1px solid var(--emerald)',
        color: actionNotice.isErr ? 'var(--text-crimson)' : 'var(--text-emerald)'
      }"
      style="display:flex;justify-content:space-between;align-items:center;gap:8px;"
    >
      <span>{{ actionNotice.text }}</span>
      <button class="btn btn-sm btn-rose" style="padding:1px 7px;" @click="actionNotice.text = ''" title="Close"><BreezeIcon name="x" :size="12" /></button>
    </div>

    <!-- Telemetry Strip -->
    <div class="grid-4" style="margin-bottom:14px;">
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--cyan);">{{ totalSpeedMbps }} MB/s</div>
        <div class="stat-lbl">Current Speed (Peak {{ peakSpeed }} MB/s)</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--emerald);">{{ activeRows.length }}</div>
        <div class="stat-lbl">Media Downloading Now</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--amber);">{{ queuedRows.length }} / {{ updatesInventory ? allUnifiedGameUpdates.length : '…' }}</div>
        <div class="stat-lbl">Queued Media / All Game Updates</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--indigo);">{{ recentItems.length }}</div>
        <div class="stat-lbl">Recently Downloaded Items</div>
      </div>
    </div>

    <!-- Client Status + Direct Link Queue -->
    <div class="card accent-indigo" style="margin-bottom:14px;padding:10px 12px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:10px;">
        <div class="btn-row" style="flex-wrap:wrap;gap:6px;">
          <span class="badge badge-indigo">Music yt-dlp: Ready</span>
          <span class="badge badge-teal">Direct HTTP: Ready</span>
          <span class="badge" :class="!dlStatus ? 'badge-cyan' : (handlers.steam ? 'badge-emerald' : 'badge-amber')">
            Steam: {{ !dlStatus ? 'Checking…' : (dlStatus?.steam?.steamRunning ? 'Running' : (handlers.steam ? 'Ready' : 'Optional')) }}
          </span>
          <span class="badge" :class="(qbitFullyConfigured || qbitStandbyReady) ? 'badge-emerald' : 'badge-amber'">
            qBittorrent: {{ qbitFullyConfigured ? `Connected (${qbitItems.length})` : (qbitStandbyReady ? 'WebUI configured · offline' : 'Offline') }}
          </span>
          <span class="badge" :class="handlers.hydra ? 'badge-emerald' : ''">Hydra: {{ handlers.hydra ? 'Ready' : 'Optional' }}</span>
        </div>
        <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
          <button
            class="btn btn-sm"
            :class="pingGuardOn ? 'btn-emerald' : 'btn-amber'"
            :disabled="pingGuardBusy"
            title="Opt in to temporary local qBittorrent limits. Stricter rates are kept."
            @click="saveGameLimits({ enabled: !pingGuardOn })"
          >
            <BreezeIcon name="shield" :size="11" />
            Game-Ping Torrent Guard: {{ pingGuardOn ? (pingGuardThrottling ? 'THROTTLING' : 'ON') : 'OFF' }}
          </button>
          <details style="min-width:195px;max-width:500px;font-size:12px;" :open="!!guard.review">
            <summary style="cursor:pointer;padding:6px;color:var(--text);">{{ guard.pending ? 'Review game limits' : 'Set limits · KiB/s' }}</summary>
            <div style="padding:8px;display:grid;gap:8px;">
              <span>Only local qBittorrent. Lower limits stay in place. Zero leaves a direction unchanged. After the game, only values still matching UCC’s temporary settings are restored.</span>
              <div class="btn-row" style="gap:8px;flex-wrap:wrap;">
                <label>Down <input type="number" min="0" max="2097151" step="1" class="input" style="width:92px" v-model.number="guardDown" @input="guardDirty=true" :disabled="guard.pending || pingGuardBusy" /></label>
                <label>Up <input type="number" min="0" max="2097151" step="1" class="input" style="width:92px" v-model.number="guardUp" @input="guardDirty=true" :disabled="guard.pending || pingGuardBusy" /></label>
                <button class="btn btn-sm" @click="saveGameLimits({})" :disabled="guard.pending || pingGuardBusy || !guardDirty">Save rates</button>
              </div>
              <span v-if="guard.note">{{ guard.note }}</span>
              <template v-if="guard.pending">
                <strong>{{ guard.alternate ? 'Alternative speed mode' : 'Standard speed mode' }}</strong>
                <span>Original ↓ {{ rateText(guard.restoredDownloadLimitBytes) }} ↑ {{ rateText(guard.restoredUploadLimitBytes) }}</span>
                <span>Requested ↓ {{ rateText(guard.applied?.download) }} ↑ {{ rateText(guard.applied?.upload) }}</span>
                <div class="btn-row">
                  <button class="btn btn-sm" :disabled="pingGuardBusy" @click="saveGameLimits({restore:true})">Restore unchanged limits</button>
                  <button class="btn btn-sm" :disabled="pingGuardBusy" @click="saveGameLimits({keep:true})">Keep current</button>
                </div>
              </template>
            </div>
          </details>
          <button v-if="handlers.qbittorrentInstalled && !qbit.connected" class="btn btn-sm btn-emerald" :disabled="busy" @click="enableQbitWebUiOneClick" title="Review local WebUI settings. Existing share limits stay unchanged.">
            Enable local WebUI…
          </button>
          <button v-if="handlers.qbittorrentInstalled && qbitStandbyReady" class="btn btn-sm btn-teal" :disabled="busy" @click="launchQbit" title="Launch qBittorrent without configuring it">
            Launch qBittorrent
          </button>
          <button v-else-if="handlers.qbittorrentInstalled && !qbit.connected" class="btn btn-sm btn-amber" :disabled="busy" @click="restartAndEnableQbit">
            Restart &amp; Enable WebUI…
          </button>
          <button v-else-if="handlers.qbittorrentInstalled" class="btn btn-sm" :class="qbit.noSeedAutoRemove ? 'btn-emerald' : 'btn-amber'" @click="toggleQbitNoSeed">
            {{ qbit.noSeedAutoRemove ? 'Disable global share limits…' : 'Review no-seed limits…' }}
          </button>
        </div>
      </div>

      <div class="btn-row" style="flex-wrap:wrap;gap:6px;margin-bottom:8px;align-items:flex-start;">
        <textarea v-model="quickUrl" rows="2" class="input" style="flex:2;min-width:240px;padding:5px 9px;font-size:12px;resize:vertical;" placeholder="Paste 1 or multiple http(s):// or magnet:? links (1 per line for batch queue)..." @keydown.ctrl.enter="queueDirectLink"></textarea>
        <input v-model="quickDir" type="text" class="input" style="flex:1;min-width:170px;padding:5px 9px;font-size:12px;" :placeholder="`Save to: ${dlStatus?.downloadsDir || 'Downloads'}`" />
        <button class="btn btn-sm btn-indigo" @click="browseQuickDir">Browse…</button>
        <button class="btn btn-sm btn-emerald" :disabled="busy" @click="queueDirectLink">Queue Link(s)</button>
      </div>

      <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
        <button v-for="[k, l] in [['all','All Media'],['music','Music'],['film','Films'],['tv','TV Series'],['game','Games']]" :key="k" class="chip" :class="{ active: domainFilter === k }" @click="changeDomainFilter(k)">{{ l }}</button>
        <button
          class="btn btn-sm btn-amber"
          :class="downloadsFilterCount > 0 ? 'tab-active' : 'tab-idle'"
          :disabled="downloadsFilterCount === 0"
          title="Reset media domain &amp; update channel filters"
          @click="clearAllDownloadsFilters"
        >
          <BreezeIcon name="x" :size="11" /> Clear All Filters{{ downloadsFilterCount > 0 ? ` (${downloadsFilterCount})` : '' }}
        </button>
      </div>
    </div>

    <!-- ACTIVE & QUEUED MEDIA DOWNLOADS -->
    <div v-if="activeRows.length || queuedRows.length" class="card accent-emerald" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Active &amp; Queued Media ({{ activeRows.length + queuedRows.length }})</span>
        <div class="btn-row" style="flex-wrap:wrap;gap:5px;">
          <button class="btn btn-sm btn-cyan" @click="selectAllActiveQueued">Select All</button>
          <template v-if="selectedUids.length">
            <span class="badge badge-amber">{{ selectedUids.length }} Selected</span>
            <button class="btn btn-sm btn-amber" :disabled="busy" @click="batchSelectedAction('pause')">Pause Sel</button>
            <button class="btn btn-sm btn-emerald" :disabled="busy" @click="batchSelectedAction('resume')">Resume Sel</button>
            <button class="btn btn-sm btn-rose" :disabled="busy" @click="batchSelectedAction('cancel')">Cancel Sel</button>
            <button class="btn btn-sm btn-indigo" @click="selectedUids = []">Clear Sel</button>
          </template>
        </div>
      </div>
      <div style="display:flex;flex-direction:column;gap:8px;">
        <div v-for="r in [...activeRows, ...queuedRows]" :key="r.uid" style="background:var(--surface-row);border:1px solid var(--border);border-radius:8px;padding:9px 11px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:5px;">
            <div style="min-width:0;flex:1;display:flex;align-items:flex-start;gap:8px;">
              <input type="checkbox" :checked="selectedUids.includes(r.uid)" @change="toggleDlSelect(r.uid)" style="margin-top:3px;" />
              <div style="min-width:0;flex:1;">
                <span class="badge" :class="badgeForDomain(r.domain)" style="margin-right:6px;">{{ r.domainLabel }}</span>
                <span class="badge" :class="badgeForState(r.state)" style="margin-right:6px;">{{ r.state }}</span>
                <strong style="font-size:13px;">{{ r.title }}</strong>
                <div style="font-size:11px;color:var(--text-muted);margin-top:2px;">{{ r.sub }}<template v-if="r.speedText"> • {{ r.speedText }}</template><template v-if="r.etaText"> • ETA {{ r.etaText }}</template></div>
                <div v-if="r.passwordRequired" class="btn-row" style="margin-top:6px;gap:6px;align-items:center;">
                  <span class="badge badge-amber">Password Protected Archive</span>
                  <input v-model="archivePasswords[r.id]" type="text" class="input" style="max-width:210px;padding:3px 8px;font-size:11.5px;" placeholder="Enter .rar / .7z password..." @keydown.enter="submitArchivePassword(r)" />
                  <button class="btn btn-sm btn-emerald" :disabled="busy" @click="submitArchivePassword(r)">Unlock &amp; Install</button>
                </div>
                <div v-if="r.defenderQuarantinedFiles?.length" style="margin-top:5px;font-size:11px;color:var(--text-amber);">
                  Windows Defender quarantined: <code>{{ r.defenderQuarantinedFiles.join(', ') }}</code> — check Windows Security Protection History if the game fails to launch.
                </div>
              </div>
            </div>
            <div class="btn-row" style="gap:4px;">
              <span class="badge badge-cyan">{{ r.pct }}%</span>
              <button
                v-if="(r.engine === 'qbit' || (r.engine === 'hydra' && r.isMagnet)) && (r.domain === 'film' || r.domain === 'tv')"
                class="btn btn-sm btn-gold"
                :disabled="sequentialBusyId === String(r.id)"
                title="Toggle Sequential Cinema Mode + First/Last Piece Priority for Watch-While-Downloading playback"
                @click="toggleSequentialTorrent(r)"
              >
                <BreezeIcon name="film" :size="11" /> {{ sequentialBusyId === String(r.id) ? 'Syncing…' : 'Watch Sequential' }}
              </button>
              <button v-if="r.engine === 'hydra' && r.isMagnet && handlers.qbittorrentInstalled" class="btn btn-sm btn-teal" @click="rowAction(r, 'handoff-qbit')" title="Hand off this magnet torrent directly to qBittorrent (full UPnP/µTP/PeX swarm)">Move to qBit</button>
              <button v-if="r.engine === 'music' || r.engine === 'direct'" class="btn btn-sm btn-cyan" @click="rowAction(r, 'top')" title="Move to Top">Top</button>
              <button v-if="r.engine === 'music' || r.engine === 'direct'" class="btn btn-sm btn-indigo" @click="rowAction(r, 'up')" title="Priority Up">↑</button>
              <button v-if="r.engine === 'music' || r.engine === 'direct'" class="btn btn-sm btn-indigo" @click="rowAction(r, 'down')" title="Priority Down">↓</button>
              <button v-if="r.engine === 'qbit'" class="btn btn-sm btn-teal" @click="rowAction(r, 'recheck')" title="Force qBittorrent Hash Recheck">Recheck</button>
              <button v-if="r.state === 'downloading' || r.state === 'converting' || r.state === 'queued'" class="btn btn-sm btn-amber" @click="rowAction(r, 'pause')">Pause</button>
              <button v-if="r.state === 'paused'" class="btn btn-sm btn-emerald" @click="rowAction(r, 'resume')">Resume</button>
              <button class="btn btn-sm btn-rose" @click="rowAction(r, 'cancel')">Cancel</button>
              <button v-if="r.path" class="btn btn-sm btn-cyan" @click="openFolder(r.path)" title="Open Folder in Explorer"><BreezeIcon name="folder" :size="11" /></button>
            </div>
          </div>
          <div style="height:6px;background:var(--bg-input);border-radius:4px;overflow:hidden;">
            <div :style="{ width: `${Math.max(2, r.pct || 0)}%`, height: '100%', background: r.state === 'paused' ? 'var(--amber)' : 'var(--emerald)', transition: 'width 0.25s ease' }"></div>
          </div>
        </div>
      </div>
    </div>

    <!-- UNIFIED ALL-CHANNEL GAME UPDATES (DRM-FREE, GOG, EPIC, HYDRA, GITHUB & STEAM!) -->
    <div v-if="domainFilter === 'all' || domainFilter === 'game'" class="card accent-amber" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Game update offers &amp; launcher checks ({{ allUnifiedGameUpdates.length }})</span>
        <div class="btn-row" style="flex-wrap:wrap;gap:6px;">
          <button v-if="unscannedNonSteamCount" class="btn btn-sm btn-amber" :disabled="scanUpdatesBusy || updateAllBusy" @click="scanNonSteamUpdatesFromQueue(true)">
            Check remaining ({{ unscannedNonSteamCount }})
          </button>
          <button
            class="btn btn-sm btn-amber"
            :disabled="scanUpdatesBusy || updateAllBusy"
            @click="scanNonSteamUpdatesFromQueue(false)"
            title="Checks all installed DRM-Free Standalone folders, GOG builds &amp; Epic games against GOG Content-System, Hydra 24-Source Feeds, Steam Patchnotes &amp; GitHub Releases"
          >
            <BreezeIcon name="refresh" :size="11" />
            {{ scanUpdatesBusy ? 'Checking versions…' : 'Check all DRM-free, GOG & Epic' }}
          </button>
          <button
            class="btn btn-sm btn-teal"
            :disabled="updateAllBusy || scanUpdatesBusy"
            @click="runUpdateAllFromQueue"
            title="Check launcher manifests, upstream versions and HDR mod availability. No automatic installation."
          >
            <BreezeIcon name="refresh" :size="11" />
            {{ updateAllBusy ? 'Scanning All...' : 'Scan All & HDR Mods' }}
          </button>
          <button
            class="btn btn-sm btn-emerald"
            :disabled="batchPatchBusy"
            @click="runBatchAutoPatchFromQueue"
            title="Review exact packages and sizes. Store-managed downloads need a separate launcher action."
          >
            <BreezeIcon name="zap" :size="11" />
            {{ batchPatchBusy ? 'Checking…' : `Review patch packages (${deltaPatchUpdatesCount})` }}
          </button>
          <button class="btn btn-sm btn-cyan" @click="openAutoDropFolderFromQueue" title="Open Downloads\UCC-AutoPatches drop folder — any .zip/.7z/.rar patch placed here auto-matches & patches its game!">
            Auto-Patch Drop Folder
          </button>
          <button class="btn btn-sm" v-if="dismissedOffers.length" @click="dismissedOffers = []">Show hidden ({{ dismissedOffers.length }})</button>
          <button class="btn btn-sm btn-purple" @click="openUpdatesModal('scanner')" title="Open full 4-tab Universal Game &amp; DRM-Free Update Center (Automation Toggles, Version Inventory, Local Archive Patcher &amp; 1-Click Rollback)">
            Patcher &amp; Rollback Studio
          </button>
          <button v-if="visibleSteamUpdates.length" class="btn btn-sm btn-indigo" @click="steamAction('downloads')">Open Steam Downloads</button>
        </div>
      </div>
      <div class="card-sub">
        <template v-if="updatesInventory">
          {{ coverageRows.length }} installed records · {{ coverageCounts.Unchecked || 0 }} unchecked · {{ coverageCounts.Inconclusive || 0 }} inconclusive ·
          {{ coverageCounts['Matched at check'] || 0 }} version matches · {{ coverageCounts['Manifest only'] || 0 }} Steam manifest only
          <p>Offers may be announcements or replacement builds. A quiet launcher queue does not prove that the latest build is installed. Updates can replace mods and settings. Review the source, edition, save backup and rollback options before installing.</p>
          <details>
            <summary>Review every installed record ({{ filteredCoverage.length }})</summary>
            <div class="btn-row" style="flex-wrap:wrap;margin:8px 0">
              <input v-model="coverageSearch" class="input" type="search" placeholder="Find game or store" aria-label="Find game or store">
              <select v-model="selectedCoverage" class="select" aria-label="Filter by version evidence">
                <option value="all">All checks</option>
                <option v-for="(n,k) in coverageCounts" :key="k" :value="k">{{ k }} ({{ n }})</option>
              </select>
              <button class="btn btn-sm btn-teal" @click="refreshInventoryNonBlocking(true)">Refresh local records</button>
            </div>
            <div style="max-height:320px;overflow:auto">
              <div v-for="row in filteredCoverage" :key="row.id" class="setting-row" style="flex-wrap:wrap;gap:8px">
                <strong>{{ row.name }}</strong> · {{ row.channel }} · {{ row.localVersion || 'Version unknown' }}
                <span class="badge">{{ row.coverage }}</span>
                <span v-if="row.channel==='Steam' && row.steamEvidence?.differentTarget">Target build {{ row.steamEvidence.targetBuildId }}</span>
                <span v-if="row.upstream?.checkedAtIso">{{ row.upstream.checkedAtIso }} · {{ row.upstream.latestSource }} · {{ row.upstream.summaryNote }}</span>
                <button v-if="row.targetStamp && !row.ignoreUpdates && ['Epic','GOG','DRM-Free'].includes(row.channel)" class="btn btn-sm btn-teal" :disabled="!!checkingGameId || scanUpdatesBusy || updateAllBusy" @click="refreshSingleGameFromQueue(row)">Check version</button>
              </div>
            </div>
          </details>
        </template>
        <span v-else>Loading installed versions…</span>
      </div>

      <div class="btn-row" style="flex-wrap:wrap;gap:5px;margin-bottom:10px;">
        <button class="chip" :class="{ active: updateChannelFilter === 'all' }" @click="updateChannelFilter = 'all'">
          All Updates ({{ allUnifiedGameUpdates.length }})
        </button>
        <button class="chip emerald" :class="{ active: updateChannelFilter === 'delta_patch' }" @click="updateChannelFilter = 'delta_patch'" title="Packages labeled as patches. Review before applying.">
          Delta Patches ({{ deltaPatchUpdatesCount }})
        </button>
        <button class="chip teal" :class="{ active: updateChannelFilter === 'smart_delta' }" @click="updateChannelFilter = 'smart_delta'" title="HTTP Range .ZIP Central-Directory Diff &amp; BitTorrent Local-File Piece-Hash Sync — skips a portion of unchanged files and downloads ONLY changed files!">
          Smart Changed-Files Sync ({{ smartDeltaUpdatesCount }})
        </button>
        <button class="chip amber" :class="{ active: updateChannelFilter === 'full_redownload' }" @click="updateChannelFilter = 'full_redownload'" title="Solid .rar / .7z / Repack archives where per-file HTTP byte-range diffing isn't possible (click Find Delta Patch to check Scene RUNE/TENOKE patches!)">
          Solid / Repack Full Builds ({{ fullRedownloadUpdatesCount }})
        </button>
        <button class="chip cyan" :class="{ active: updateChannelFilter === 'patch_announced' }" @click="updateChannelFilter = 'patch_announced'">
          Patch Announced ({{ announcedUpdatesCount }})
        </button>
        <button class="chip amber" :class="{ active: updateChannelFilter === 'DRM-Free' }" @click="updateChannelFilter = 'DRM-Free'">
          DRM-Free ({{ countUpdatesByChannel('DRM-Free') }})
        </button>
        <button class="chip" :class="{ active: updateChannelFilter === 'GOG' }" @click="updateChannelFilter = 'GOG'">
          GOG ({{ countUpdatesByChannel('GOG') }})
        </button>
        <button class="chip indigo" :class="{ active: updateChannelFilter === 'Epic' }" @click="updateChannelFilter = 'Epic'">
          Epic ({{ countUpdatesByChannel('Epic') }})
        </button>
        <button class="chip emerald" :class="{ active: updateChannelFilter === 'Steam' }" @click="updateChannelFilter = 'Steam'">
          Steam ({{ countUpdatesByChannel('Steam') }})
        </button>
        <button
          v-if="updateChannelFilter !== 'all'"
          class="btn btn-sm btn-amber"
          title="Reset game update filter back to All Updates"
          @click="updateChannelFilter = 'all'"
        >
          <BreezeIcon name="x" :size="11" /> Clear All Filters
        </button>
      </div>

      <div v-if="!visibleGameUpdates.length" style="font-size:12px;color:var(--text-muted);padding:8px 4px;">
        No visible offers in this filter. Check the coverage above.
        <template v-if="unscannedNonSteamCount > 0">
          <strong>{{ unscannedNonSteamCount }}</strong> DRM-Free / GOG / Epic installed games haven't been checked against upstream yet — click <strong>Check remaining</strong> above to check all of them.
        </template>
      </div>

      <div v-else style="display:flex;flex-direction:column;gap:6px;">
        <div v-for="u in visibleGameUpdates" :key="u.key" class="setting-row" style="padding:8px 10px;background:var(--surface-row);border:1px solid var(--border);border-radius:8px;gap:10px;flex-wrap:wrap;">
          <div style="min-width:220px;flex:1;">
            <div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;">
              <span class="badge" :class="channelBadgeClass(u.channel)">{{ u.channel.toUpperCase() }}</span>
              <span class="badge" :class="u.isDeltaPatch ? 'badge-emerald' : (u.hasSmartDelta ? 'badge-teal' : (u.isFullRedownload ? 'badge-amber' : 'badge-cyan'))">
                {{ u.deliveryType === 'launcher' ? 'CHECK LAUNCHER' : u.isDeltaPatch ? 'PATCH LABEL' : (u.hasSmartDelta ? (u.smartDeltaMode === 'torrent-seed' ? 'SMART PIECE-DELTA' : 'SMART ZIP-DELTA') : (u.isFullRedownload ? `SOLID FULL BUILD${u.bestCandidate?.fileSize ? ` (${u.bestCandidate.fileSize})` : ''}` : 'PATCH ANNOUNCED')) }}
              </span>
              <strong style="font-size:12.8px;">{{ u.name }}</strong>
              <span v-for="b in u.protectedBadges" :key="b" class="badge badge-purple" style="font-size:10px;" title="Backed up &amp; auto-restored during in-place patching">
                Shield: {{ b }}
              </span>
            </div>
            <div style="font-size:11px;color:var(--text-muted);margin-top:3px;">
              <template v-if="u.channel === 'Steam' && u.pendingMb > 0">
                AppID {{ u.steamAppId }} • {{ u.pendingMb }} MB pending • {{ u.pct || 0 }}%
                <template v-if="u.latestVersion && u.latestVersion !== 'Check Steam'"> • Upstream {{ u.latestVersion }}</template>
              </template>
              <template v-else>
                Installed: <strong>{{ u.localVersion }}</strong> → Reported: <strong style="color:var(--text-emerald);">{{ u.latestVersion }}</strong>
                <template v-if="u.latestSource"> • Source: {{ u.latestSource }}</template>
                <template v-if="u.bestCandidate?.fileSize"> ({{ u.bestCandidate.fileSize }})</template>
              </template>
            </div>
            <div v-if="u.summaryNote && u.channel !== 'Steam'" style="font-size:10.8px;color:var(--text-dim);margin-top:2px;">
              {{ u.summaryNote }}
            </div>
          </div>

          <div class="btn-row" style="gap:4px;flex-wrap:wrap;">
            <template v-if="u.channel === 'Steam'">
              <button class="btn btn-sm btn-emerald" @click="steamAction('downloads', u.steamAppId)" title="Open Steam Library → Downloads and check the queue. Refresh here after installation.">Check Steam Downloads</button>
              <button v-if="u.steamAppId" class="btn btn-sm btn-indigo" @click="steamAction('details', u.steamAppId)">Details</button>
              <button v-if="u.steamAppId" class="btn btn-sm btn-teal" @click="steamAction('validate', u.steamAppId)">Verify</button>
            </template>
            <template v-else>
              <button
                v-if="u.bestLink?.uri"
                class="btn btn-sm"
                :class="u.isDeltaPatch ? 'btn-emerald' : (u.hasSmartDelta ? 'btn-teal' : 'btn-amber')"
                :disabled="patchingGameId === u.id"
                @click="applyOneClickInPlacePatch(u)"
                title="Review this source and destination"
              >
                {{ patchingGameId === u.id ? 'Requesting…' : 'Review source' }}
              </button>
              <button
                v-if="!u.bestLink?.uri || (!u.isDeltaPatch && !u.hasSmartDelta)"
                class="btn btn-sm btn-emerald"
                :disabled="checkingGameId === u.id"
                @click="refreshSingleGameFromQueue(u)"
                title="Search Scene Delta Patch Index (RUNE / TENOKE / CODEX / ElAmigos < 12 GB) + Hydra 24-Source DRM-Free feeds right here!"
              >
                {{ checkingGameId === u.id ? 'Searching...' : (u.bestLink?.uri ? 'Find Delta Patch' : 'Fetch Hydra Links') }}
              </button>
              <button
                class="btn btn-sm btn-lime"
                :disabled="patchingGameId === u.id"
                @click="applyLocalPatchFromQueue(u)"
                title="Pick a downloaded .zip / .7z / .rar / .exe patch file and apply it in-place right here with Save + HDR Mod Shield"
              >
                Apply Local File
              </button>
              <button
                class="btn btn-sm btn-teal"
                @click="openUpdatesModal('patcher', u.id)"
                title="Inspect all upstream sources, GOG/Hydra/GitHub candidates, or use 1-Click Rollback"
              >
                All Sources
              </button>
              <button
                v-if="u.channel !== 'Steam' && u.targetStamp && /[0-9]/.test(u.latestVersion)"
                class="btn btn-sm btn-purple"
                :disabled="checkingGameId === u.id"
                @click="markUpToDateFromQueue(u)"
                title="Hide this exact offer until the app restarts. Installed version stays unchanged."
              >
                Hide this offer
              </button>
              <button
                v-if="u.officialPatchUrl"
                class="btn btn-sm btn-indigo"
                @click="openExternalUrl(u.officialPatchUrl)"
                title="Read official patch notes"
              >
                Patch Notes
              </button>
              <button
                v-if="u.installDir"
                class="btn btn-sm btn-cyan"
                @click="openFolder(u.installDir)"
                title="Open Game Folder in Explorer"
              >
                <BreezeIcon name="folder" :size="11" />
              </button>
            </template>
          </div>
        </div>
      </div>
    </div>

    <!-- RECENTLY DOWNLOADED ACROSS ALL LIBRARIES (ALWAYS VISIBLE NEAR TOP!) -->
    <div class="card accent-teal" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Recently Downloaded Across All Libraries ({{ recentItems.length }})</span>
        <span style="font-size:11px;color:var(--text-dim);">Films • TV Series • Games • Music</span>
      </div>
      <div v-if="!recentItems.length" style="font-size:12px;color:var(--text-dim);padding:8px 0;">
        No downloaded items found for this filter yet.
      </div>
      <div v-else style="display:flex;flex-direction:column;gap:5px;max-height:380px;overflow-y:auto;">
        <div v-for="it in recentItems" :key="it.id" class="setting-row" style="padding:6px 4px;">
          <div style="display:flex;align-items:center;gap:8px;min-width:0;flex:1;">
            <span class="badge" :class="badgeForDomain(it.domain)" style="min-width:52px;justify-content:center;">{{ it.domain.toUpperCase() }}</span>
            <div style="min-width:0;flex:1;">
              <div style="font-weight:700;font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ it.title }}</div>
              <div style="font-size:11px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ it.subtitle }} • {{ it.downloadedAt }}</div>
            </div>
          </div>
          <div class="btn-row" style="gap:4px;">
            <button class="btn btn-sm btn-indigo" @click="switchTab(it.tab)">Open Section</button>
            <button v-if="it.path" class="btn btn-sm btn-cyan" @click="openFolder(it.path)" title="Open Folder"><BreezeIcon name="folder" :size="11" /></button>
          </div>
        </div>
      </div>
    </div>

    <!-- COMPLETED / FAILED JOB HISTORY -->
    <div v-if="finishedRows.length" class="card accent-indigo" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Completed &amp; Failed Job History ({{ finishedRows.length }})</span>
        <button class="btn btn-sm btn-cyan" @click="clearCompleted">Clear History</button>
      </div>
      <div style="display:flex;flex-direction:column;gap:6px;max-height:240px;overflow-y:auto;">
        <div v-for="r in finishedRows" :key="r.uid" class="setting-row" style="padding:6px 8px;">
          <div style="min-width:0;flex:1;">
            <div style="display:flex;align-items:center;gap:6px;">
              <span class="badge" :class="badgeForDomain(r.domain)">{{ r.domainLabel }}</span>
              <span class="badge" :class="badgeForState(r.state)">{{ r.state }}</span>
              <strong style="font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ r.title }}</strong>
            </div>
            <div style="font-size:11px;" :style="{ color: r.error ? 'var(--text-crimson)' : 'var(--text-muted)' }">{{ r.error || r.sub }}</div>
          </div>
          <div class="btn-row" style="gap:4px;">
            <button v-if="r.state === 'completed' && r.engine === 'direct'" class="btn btn-sm btn-emerald" @click="rowAction(r, 'open')">Open</button>
            <button v-if="(r.state === 'failed' || r.state === 'cancelled') && (r.engine === 'music' || r.engine === 'direct')" class="btn btn-sm btn-amber" @click="rowAction(r, 'retry')">Retry</button>
            <button v-if="r.path" class="btn btn-sm btn-cyan" @click="openFolder(r.path)" title="Open Folder"><BreezeIcon name="folder" :size="11" /></button>
            <button v-if="r.engine !== 'patcher'" class="btn btn-sm btn-rose" @click="rowAction(r, 'remove')" title="Remove"><BreezeIcon name="trash" :size="11" /></button>
          </div>
        </div>
      </div>
    </div>
    </template>
  </section>
</template>
