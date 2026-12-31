<script setup>
import { ref, computed, onMounted } from 'vue';
import { store, api, notify } from '../stores/appStore';
import BreezeIcon from '../components/BreezeIcon.vue';

const nxmInput = ref('');
const archiveInput = ref('');
const lootModal = ref(null);
const installBusy = ref('');
const modSearch = ref('');
const onlyInstalledGames = ref(false);
const onlyWithActiveMods = ref(false);

const vortexFilterCount = computed(() =>
  (modSearch.value.trim() ? 1 : 0) +
  (onlyInstalledGames.value ? 1 : 0) +
  (onlyWithActiveMods.value ? 1 : 0)
);

function clearAllVortexFilters() {
  modSearch.value = '';
  onlyInstalledGames.value = false;
  onlyWithActiveMods.value = false;
}

const filteredVortexArchives = computed(() => {
  const list = store.vortexData?.downloadedArchives || [];
  const q = modSearch.value.trim().toLowerCase();
  if (!q) return list;
  return list.filter(a => `${a.gameDomain || ''} ${a.fileName || ''}`.toLowerCase().includes(q));
});

const filteredVortexGames = computed(() => {
  const games = store.vortexData?.games || [];
  const q = modSearch.value.trim().toLowerCase();
  return games
    .filter(g => {
      if (onlyInstalledGames.value && !g.isInstalledOnDisk) return false;
      if (onlyWithActiveMods.value && !(g.modCount > 0)) return false;
      if (!q) return true;
      const gameHit = `${g.friendlyName || ''} ${g.gameId || ''} ${g.profileName || ''}`.toLowerCase().includes(q);
      const modHit = (g.mods || []).some(m => `${m.name || ''} ${m.version || ''}`.toLowerCase().includes(q));
      return gameHit || modHit;
    })
    .map(g => {
      if (!q) return g;
      const gameHit = `${g.friendlyName || ''} ${g.gameId || ''}`.toLowerCase().includes(q);
      if (gameHit) return g;
      return {
        ...g,
        mods: (g.mods || []).filter(m => `${m.name || ''} ${m.version || ''}`.toLowerCase().includes(q))
      };
    });
});

async function installModCompanion(id, label) {
  if (installBusy.value) return;
  installBusy.value = id;
  try {
    const r = await api('/api/setup/install', { id });
    notify(r?.message || `Installing ${label}…`, !r?.ok);
    if (r?.ok && r?.started) {
      for (let i = 0; i < 90; i++) {
        await new Promise(res => setTimeout(res, 1500));
        const st = await api('/api/setup/status').catch(() => null);
        if (!(st?.job?.running ?? st?.running)) break;
      }
    }
    await loadVortex();
  } finally {
    installBusy.value = '';
  }
}

onMounted(() => {
  loadVortex();
});

async function loadVortex() {
  store.vortexData = await api('/api/vortex/overview');
}

async function vortexAct(action, extra = {}) {
  const r = await api('/api/vortex/action', { action, ...extra });
  notify(r.message, !r.ok);
}

function installNxm() {
  if (!nxmInput.value.trim()) return;
  vortexAct('installNxm', { nxmUrl: nxmInput.value.trim() });
}

function installArchive() {
  const p = archiveInput.value.trim().replace(/^"|"$/g, '');
  if (!p) return;
  vortexAct('installArchive', { archivePath: p });
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Vortex Mod Manager &amp; NexusMods Integrated Studio</h1>
        <p class="section-desc">
          <template v-if="store.vortexData?.installed">
            Inspect all Vortex-managed games, {{ store.vortexData?.enabledModsCount || 0 }} active staged mod(s), LOOT plugin load orders, paste NXM links, or 1-click auto-deploy mod archives!
          </template>
          <template v-else>
            1-Click NexusMods, Vortex Mod Manager, RenoDX / ReShade 16-bit HDR &amp; Co-Op mod studio — install Vortex in 1 click below or open any game's dossier for OptiScaler &amp; Co-Op mods.
          </template>
        </p>
      </div>
      <div class="btn-row">
        <button v-if="store.vortexData?.installed" class="btn btn-lime" @click="vortexAct('launchVortex')">Open Vortex Desktop</button>
        <button v-else class="btn btn-emerald" :disabled="!!installBusy" @click="installModCompanion('vortex', 'Vortex Mod Manager')">
          {{ installBusy === 'vortex' ? 'Installing Vortex…' : '1-Click Install Vortex Mod Manager' }}
        </button>
        <button class="btn btn-teal" :disabled="!!installBusy" @click="installModCompanion('renodx_kit', 'RenoDX + ReShade HDR Kit')">
          {{ installBusy === 'renodx_kit' ? 'Installing HDR Kit…' : '1-Click Install RenoDX HDR Kit' }}
        </button>
        <button class="btn btn-cyan" @click="loadVortex"><BreezeIcon name="refresh" :size="11" /> Refresh Mods</button>
      </div>
    </div>

    <div v-if="store.vortexData && !store.vortexData.installed" class="card accent-emerald" style="margin-bottom:14px;">
      <div class="card-title">
        <span>Vortex Mod Manager Is Not Installed Yet — 1-Click Setup Ready</span>
        <span class="badge badge-amber">Optional • Free</span>
      </div>
      <div class="card-sub">
        Install official Vortex Mod Manager (NexusMods) in 1 click to auto-install <code>nxm://</code> mod links, stage mods safely outside game folders, and manage Skyrim/Fallout/Cyberpunk/KCD2 load orders automatically. (OptiScaler upscaling, RenoDX HDR &amp; Seamless Co-Op mods also work directly inside every Game Dossier without Vortex!)
      </div>
      <div class="btn-row">
        <button class="btn btn-emerald" :disabled="!!installBusy" @click="installModCompanion('vortex', 'Vortex Mod Manager')">
          {{ installBusy === 'vortex' ? 'Installing Vortex…' : '1-Click Install Vortex Mod Manager' }}
        </button>
        <button class="btn btn-cyan" @click="vortexAct('openUrl', { url: 'https://www.nexusmods.com/' })">Browse NexusMods</button>
      </div>
    </div>

    <div class="grid-2">
      <div class="card accent-lime">
        <div class="card-title">
          <span>1-Click NexusMods NXM &amp; Local Mod Archive Auto-Installer</span>
          <span class="badge badge-emerald">Auto-Deploy ON</span>
        </div>
        <div class="card-sub">
          <template v-if="store.vortexData">
            Vortex v{{ store.vortexData.vortexVersion }} • Nexus Account: {{ store.vortexData.nexusUser }} • {{ store.vortexData.enabledModsCount }}/{{ store.vortexData.totalModsCount }} Staged Mods Active
          </template>
          <template v-else>Loading Vortex staging vaults...</template>
        </div>
        <div class="btn-row" style="margin-bottom:10px;">
          <input type="text" class="input" v-model="nxmInput" placeholder="Paste nxm://skyrimse/mods/... link to download, install, enable & deploy..." style="flex:1;" />
          <button class="btn btn-emerald" @click="installNxm">Auto-Install NXM</button>
        </div>
        <div class="btn-row">
          <input type="text" class="input" v-model="archiveInput" placeholder="Or paste full path to any .zip / .7z / .rar mod file..." style="flex:1;" />
          <button class="btn btn-emerald" @click="installArchive">Deploy Archive</button>
        </div>
      </div>

      <div class="card accent-cyan">
        <div class="card-title"><span>Downloaded Vortex Mod Archives ({{ filteredVortexArchives.length }})</span></div>
        <div style="max-height:145px;overflow-y:auto;">
          <div v-for="(a, i) in filteredVortexArchives" :key="i" class="setting-row" style="padding:5px 0;">
            <div style="min-width:0;flex:1;">
              <div style="font-size:12px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="a.fullPath">[{{ a.gameDomain }}] {{ a.fileName }}</div>
              <div style="font-size:10.5px;color:var(--text-muted);">{{ a.sizeMb }} MB • {{ a.modified }}</div>
            </div>
            <button class="btn btn-sm btn-emerald" @click="vortexAct('installArchive', { archivePath: a.fullPath })">Deploy</button>
          </div>
        </div>
      </div>
    </div>

    <!-- Search & Filter Bar for Managed Games & Staged Mods -->
    <div class="card accent-teal" style="margin-bottom:14px;padding:10px 12px;">
      <div class="btn-row" style="flex-wrap:wrap;gap:8px;align-items:center;">
        <input
          v-model="modSearch"
          type="text"
          class="input"
          style="flex:1;min-width:220px;"
          placeholder="Filter managed games, staged mods, or downloaded mod archives..."
        />
        <button class="chip" :class="{ active: onlyInstalledGames }" @click="onlyInstalledGames = !onlyInstalledGames">
          Installed on Disk
        </button>
        <button class="chip lime" :class="{ active: onlyWithActiveMods }" @click="onlyWithActiveMods = !onlyWithActiveMods">
          Has Staged Mods
        </button>
        <button
          class="btn btn-sm btn-amber"
          :class="vortexFilterCount > 0 ? 'tab-active' : 'tab-idle'"
          :disabled="vortexFilterCount === 0"
          title="Clear Vortex game &amp; mod filters"
          @click="clearAllVortexFilters"
        >
          <BreezeIcon name="x" :size="11" /> Clear All Filters{{ vortexFilterCount > 0 ? ` (${vortexFilterCount})` : '' }}
        </button>
      </div>
    </div>

    <div
      v-for="g in filteredVortexGames"
      :key="g.gameId"
      class="card accent-lime"
      style="margin-bottom:14px;"
      :style="{ borderLeft: g.modCount > 0 ? '3px solid var(--lime)' : '1px solid var(--border)' }"
    >
      <div class="card-title">
        <span>
          {{ g.friendlyName }}
          <span class="badge" :class="{ 'badge-lime': g.modCount > 0 }" style="margin-left:6px;">{{ g.enabledCount }}/{{ g.modCount }} Mods Active</span>
          <span class="badge" :class="g.isInstalledOnDisk ? 'badge-emerald' : ''" style="margin-left:5px;">{{ g.isInstalledOnDisk ? 'Installed' : 'Uninstalled' }}</span>
        </span>
        <div class="btn-row">
          <button v-if="g.pluginsOrder?.length" class="btn btn-sm btn-lime" @click="lootModal = g">LOOT Plugins ({{ g.pluginsOrder.length }})</button>
          <button class="btn btn-sm btn-lime" @click="vortexAct('openUrl', { url: g.nexusHubUrl })">Browse NexusMods</button>
          <button v-if="g.stagingExists" class="btn btn-sm btn-lime" @click="vortexAct('openFolder', { path: g.stagingDir })">Staging</button>
          <button class="btn btn-sm btn-cyan" @click="vortexAct('launchVortex', { gameId: g.gameId })">Manage in Vortex</button>
        </div>
      </div>
      <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;">
        Game Dir: {{ g.gamePath || '(Not on disk)' }} • Staging Vault: {{ g.stagingDir }} • Profile: {{ g.profileName }}
      </div>
      <div v-if="g.modCount > 0" class="grid-3" style="margin-bottom:0;">
        <div
          v-for="m in g.mods"
          :key="m.id"
          style="background:var(--bg-input);border:1px solid var(--border);border-radius:8px;padding:8px 10px;display:flex;justify-content:space-between;align-items:center;gap:8px;"
        >
          <div style="min-width:0;">
            <div style="font-weight:700;font-size:12.3px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" :title="m.name">{{ m.name }}</div>
            <div style="font-size:11px;color:var(--text-muted);">v{{ m.version || '1.0' }} <span style="color:var(--emerald);">• Enabled</span></div>
          </div>
          <button class="btn btn-sm btn-lime" @click="vortexAct('openUrl', { url: m.nexusUrl })" title="Open Mod on NexusMods">Nexus</button>
        </div>
      </div>
    </div>

    <!-- LOOT Load Order Modal -->
    <div v-if="lootModal" class="modal-backdrop" @click.self="lootModal = null">
      <div class="modal-box">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
          <h3 style="font-size:16px;font-weight:800;">Active LOOT Plugin Load Order — {{ lootModal.friendlyName }}</h3>
          <button class="btn btn-sm btn-rose" @click="lootModal = null" title="Close"><BreezeIcon name="x" :size="12" /></button>
        </div>
        <div style="max-height:56vh;overflow-y:auto;font-family:Consolas,monospace;font-size:12.5px;background:var(--bg-input);padding:12px;border-radius:8px;">
          <div v-for="(p, idx) in lootModal.pluginsOrder" :key="idx" style="padding:3px 0;border-bottom:1px solid rgba(255,255,255,0.04);">
            <span style="color:var(--text-dim);margin-right:10px;">#{{ idx + 1 }}</span>{{ p }}
          </div>
        </div>
      </div>
    </div>
  </section>
</template>
