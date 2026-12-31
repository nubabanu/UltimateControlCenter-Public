<script setup>
import { ref, onMounted } from 'vue';
import { api, notify, loadUniversalMusic } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const loading = ref(false);
const saving = ref(false);
const syncingQbit = ref(false);
const data = ref(null);
const form = ref({
  musicDir: '',
  filmsDir: '',
  tvDir: '',
  gamesDir: '',
  downloadsDir: ''
});
const qbitPickTarget = ref('filmsDir');

const ROWS = [
  { key: 'musicDir', freeKey: 'musicFreeGb', label: 'Music Library', hint: 'Built-in downloader & Music Hub saves here (auto-scanned)', badge: 'badge-indigo', sub: 'Music' },
  { key: 'filmsDir', freeKey: 'filmsFreeGb', label: 'Films Folder', hint: 'Default yt-dlp / cinema folder (PrimaryFilmDir)', badge: 'badge-amber', sub: 'films' },
  { key: 'tvDir', freeKey: 'tvFreeGb', label: 'TV Series Folder', hint: 'Primary TV tracker root (SeriesRoots[0])', badge: 'badge-cyan', sub: 'Series' },
  { key: 'gamesDir', freeKey: 'gamesFreeGb', label: 'Games Vault', hint: 'Default 7-Zip extractor destination (PrimaryGameVault)', badge: 'badge-emerald', sub: 'Games' },
  { key: 'downloadsDir', freeKey: 'downloadsFreeGb', label: 'Direct Downloads', hint: 'HTTP/HTTPS downloads & archive scan base', badge: 'badge-teal', sub: 'Downloads' }
];

async function loadLocations() {
  loading.value = true;
  try {
    const r = await api('/api/setup/download-locations');
    if (r?.ok) {
      data.value = r;
      form.value = {
        musicDir: r.musicDir || '',
        filmsDir: r.filmsDir || '',
        tvDir: r.tvDir || '',
        gamesDir: r.gamesDir || '',
        downloadsDir: r.downloadsDir || ''
      };
    }
  } catch {}
  loading.value = false;
}

onMounted(loadLocations);

async function browseFor(row) {
  const r = await api('/api/setup/pick-folder', {
    title: `Choose ${row.label} Folder`,
    initialDir: form.value[row.key] || ''
  });
  if (r?.ok && r.path) {
    form.value[row.key] = r.path;
  } else if (!r?.cancelled && r?.message) {
    notify(r.message, true);
  }
}

function applyDrive(row, drvRoot) {
  const base = String(drvRoot || '').replace(/\\+$/, '\\');
  form.value[row.key] = `${base}${row.sub}`;
}

function applyDriveToAll(drvRoot) {
  const base = String(drvRoot || '').replace(/\\+$/, '\\');
  for (const row of ROWS) form.value[row.key] = `${base}${row.sub}`;
  notify(`Assigned all 5 folders to ${base} — click Save Locations to apply.`);
}

async function resetLocationDefault(domain = 'all') {
  if (domain === 'all' && !(await askConfirm('Reset ALL 5 download locations back to standard user profile defaults?', 'Reset Download Locations'))) return;
  saving.value = true;
  try {
    const r = await api('/api/setup/download-locations', { resetDefault: true, domain });
    notify(r?.message || 'Reset to defaults.', !r?.ok);
    if (r?.ok) await Promise.all([loadLocations(), loadUniversalMusic(true)]);
  } catch (err) {
    notify(err?.message || 'Reset failed.', true);
  } finally {
    saving.value = false;
  }
}

async function openFolder(path) {
  if (!path) return;
  const r = await api('/api/setup/open-dir', { dir: path });
  notify(r?.message || `Opened ${path}`, !r?.ok);
}

async function saveLocations() {
  saving.value = true;
  try {
    const r = await api('/api/setup/download-locations', { ...form.value });
    notify(r?.message || 'Saved.', !r?.ok);
    if (r?.ok) {
      await Promise.all([loadLocations(), loadUniversalMusic(true)]);
    }
  } catch (err) {
    notify(err?.message || 'Save failed.', true);
  } finally {
    saving.value = false;
  }
}

async function syncQbittorrent() {
  const savePath = form.value[qbitPickTarget.value] || '';
  if (!savePath) return;
  syncingQbit.value = true;
  try {
    const r = await api('/api/setup/qbittorrent-sync', { savePath });
    notify(r?.message || 'Done.', !r?.ok);
    if (r?.ok) await loadLocations();
  } catch (err) {
    notify(err?.message || 'qBittorrent sync failed.', true);
  } finally {
    syncingQbit.value = false;
  }
}
</script>

<template>
  <div class="card accent-teal" style="margin-bottom:16px;">
    <div class="card-title">
      <span>Download Locations &amp; Default Folders (Music, Films, TV, Games)</span>
      <div class="btn-row">
        <button class="btn btn-sm btn-amber" :disabled="saving" @click="resetLocationDefault('all')">Reset All Defaults</button>
        <button class="btn btn-sm btn-cyan" :disabled="loading" @click="loadLocations"><BreezeIcon name="refresh" :size="11" /> Refresh</button>
        <button class="btn btn-sm btn-emerald" :disabled="saving" @click="saveLocations">
          {{ saving ? 'Saving...' : 'Save Locations' }}
        </button>
      </div>
    </div>
    <div class="card-sub">
      Saved in <code>pc-profile.json</code>. Choose any drive or folder per domain (click <strong>Browse…</strong> for the native Windows folder picker, or click a drive pill).
    </div>

    <div v-if="(data?.drives || []).length" class="btn-row" style="gap:6px;margin-bottom:10px;flex-wrap:wrap;align-items:center;">
      <span style="font-size:11.3px;font-weight:700;color:var(--text-teal);">Move All 5 Folders to Drive:</span>
      <button
        v-for="d in data.drives"
        :key="'all-' + d.root"
        class="btn btn-sm btn-teal"
        @click="applyDriveToAll(d.root)"
      >All -> {{ d.root }} ({{ d.freeGb }} GB free)</button>
    </div>

    <div style="display:flex;flex-direction:column;gap:10px;">
      <div
        v-for="row in ROWS"
        :key="row.key"
        style="background:var(--surface-row);border:1px solid var(--border);border-radius:8px;padding:9px 10px;"
      >
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:6px;">
          <div style="display:flex;align-items:center;gap:8px;">
            <span class="badge" :class="row.badge">{{ row.label }}</span>
            <span style="font-size:11.5px;color:var(--text-muted);">{{ row.hint }}</span>
          </div>
          <span v-if="data && data[row.freeKey] > 0" class="badge badge-cyan">{{ data[row.freeKey] }} GB free</span>
        </div>

        <div class="btn-row" style="gap:6px;flex-wrap:wrap;">
          <input
            v-model="form[row.key]"
            type="text"
            class="input"
            style="flex:1;min-width:240px;padding:5px 9px;font-size:12px;"
            :placeholder="`Path for ${row.label}...`"
          />
          <button class="btn btn-sm btn-indigo" @click="browseFor(row)">Browse…</button>
          <button class="btn btn-sm btn-amber" :disabled="saving" @click="resetLocationDefault(row.key)" title="Reset this domain to default folder">Reset</button>
          <button class="btn btn-sm btn-cyan" @click="openFolder(form[row.key])" title="Open in Explorer">
            <BreezeIcon name="folder" :size="12" /> Open
          </button>
        </div>

        <div v-if="(data?.drives || []).length" class="btn-row" style="gap:4px;margin-top:6px;flex-wrap:wrap;">
          <span style="font-size:10.5px;color:var(--text-dim);">Quick drive:</span>
          <button
            v-for="d in data.drives"
            :key="d.root"
            class="btn btn-sm btn-cyan"
            style="padding:1px 7px;font-size:10.5px;"
            @click="applyDrive(row, d.root)"
          >{{ d.root }} ({{ d.freeGb }} GB free)</button>
        </div>
      </div>
    </div>

    <!-- Optional qBittorrent Default Save Path Sync -->
    <div
      v-if="data?.qbittorrent?.installed"
      style="margin-top:12px;padding-top:10px;border-top:1px solid var(--border);display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;"
    >
      <div style="font-size:12px;">
        <strong>qBittorrent Default Save Path:</strong>
        <code style="margin-left:6px;color:var(--text-cyan);">{{ data.qbittorrent.defaultSavePath || '(qBittorrent default — Downloads)' }}</code>
        <span v-if="data.qbittorrent.running" class="badge badge-amber" style="margin-left:6px;">Close qBittorrent to sync</span>
      </div>
      <div class="btn-row" style="gap:6px;">
        <select v-model="qbitPickTarget" class="select" style="padding:4px 8px;font-size:11.5px;">
          <option value="filmsDir">Use Films Folder</option>
          <option value="tvDir">Use TV Series Folder</option>
          <option value="gamesDir">Use Games Vault</option>
          <option value="downloadsDir">Use Direct Downloads</option>
        </select>
        <button class="btn btn-sm btn-teal" :disabled="syncingQbit || data.qbittorrent.running" @click="syncQbittorrent">
          {{ syncingQbit ? 'Syncing...' : 'Sync qBittorrent Path' }}
        </button>
      </div>
    </div>
  </div>
</template>
