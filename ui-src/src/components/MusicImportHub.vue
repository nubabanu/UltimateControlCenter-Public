<script setup>
import { ref, computed, onMounted } from 'vue';
import { api, notify, loadCollections, loadUniversalMusic } from '../stores/appStore';
import { formatSize, estimateMbForTracks, formatTotalTime } from '../utils/musicQuality';
import MusicQualitySizePicker from './MusicQualitySizePicker.vue';
import BreezeIcon from './BreezeIcon.vue';
import { useViewPref } from '../utils/viewPrefs';

const emit = defineEmits(['imported']);

const sourceTab = useViewPref('musicImport', 'sourceTab', 'url'); // url | local | file
const urlInput = ref('');
const urlBusy = ref(false);

// File / Paste state
const pasteText = ref('');
const fileName = ref('');
const customGroupName = ref('');
const fileBusy = ref(false);
const fileInputRef = ref(null);

// Local apps & watched folders state
const localInfo = ref({
  qobuzAvailable: false,
  qobuzPlaylists: [],
  localPlaylists: [],
  extraLibraryDirs: [],
  libraryDir: '',
  freeSpaceGb: 0,
  defaultMusicDir: '',
  downloadsDir: ''
});
const selectedQobuzIds = ref([]);
const newFolderPath = ref('');
const folderBusy = ref(false);

// Unified Preview & Checklist
const preview = ref(null); // { sourceName, groups: [{ groupName, color, coverUrl, expanded, tracks: [{ ... , selected }] }], warnings }
const chosenQuality = useViewPref('musicImport', 'chosenQuality', 'mp3_320');
const committing = ref(false);
const freeSpaceGb = computed(() => preview.value?.freeSpaceGb || localInfo.value?.freeSpaceGb || 0);

async function loadLocalSources() {
  try {
    const r = await api('/api/music/import/local-sources');
    if (r?.ok) localInfo.value = r;
  } catch {}
}

onMounted(loadLocalSources);

function hydratePreview(r) {
  if (!r?.ok) {
    notify(r?.message || 'Could not parse source.', true);
    return;
  }
  const groups = (r.groups || []).map((g, gi) => ({
    ...g,
    _key: `${gi}_${g.groupName}`,
    expanded: gi === 0 || (r.groups?.length || 0) <= 2,
    tracks: (g.tracks || []).map(t => ({ ...t, selected: true }))
  }));
  preview.value = {
    sourceName: r.sourceName,
    warnings: r.warnings || [],
    freeSpaceGb: r.freeSpaceGb || 0,
    groups
  };
  notify(`Loaded ${r.totalTracks} track(s) across ${groups.length} group(s) from ${r.sourceName}!`);
}

async function fetchUrlPreview() {
  const u = urlInput.value.trim();
  if (!u) return;
  urlBusy.value = true;
  preview.value = null;
  try {
    const r = await api('/api/music/import/url', { url: u });
    hydratePreview(r);
  } catch (err) {
    notify(err?.message || 'URL preview failed.', true);
  } finally {
    urlBusy.value = false;
  }
}

async function onPickFile(ev) {
  const f = ev.target.files?.[0];
  if (!f) return;
  fileName.value = f.name;
  pasteText.value = await f.text();
  if (!customGroupName.value) {
    customGroupName.value = f.name.replace(/\.[^.]+$/, '');
  }
  await parseFileOrPaste();
}

async function onDropFile(ev) {
  const f = ev.dataTransfer?.files?.[0];
  if (!f) return;
  fileName.value = f.name;
  pasteText.value = await f.text();
  if (!customGroupName.value) {
    customGroupName.value = f.name.replace(/\.[^.]+$/, '');
  }
  await parseFileOrPaste();
}

async function parseFileOrPaste() {
  if (!pasteText.value.trim()) return;
  fileBusy.value = true;
  try {
    const r = await api('/api/music/import/file', {
      fileName: fileName.value || 'pasted.txt',
      content: pasteText.value,
      groupName: customGroupName.value.trim()
    });
    hydratePreview(r);
  } catch (err) {
    notify(err?.message || 'Import parse failed.', true);
  } finally {
    fileBusy.value = false;
  }
}

async function addFolder(pathOverride = '') {
  const dir = (pathOverride || newFolderPath.value).trim();
  if (!dir) return;
  folderBusy.value = true;
  try {
    const r = await api('/api/music/universal/dirs/add', { dir });
    notify(r.message, !r.ok);
    if (r.ok) {
      newFolderPath.value = '';
      await Promise.all([loadLocalSources(), loadUniversalMusic(true)]);
    }
  } catch (err) {
    notify(err?.message || 'Could not add folder.', true);
  } finally {
    folderBusy.value = false;
  }
}

async function removeFolder(dir) {
  const r = await api('/api/music/universal/dirs/remove', { dir });
  notify(r.message, !r.ok);
  await Promise.all([loadLocalSources(), loadUniversalMusic(true)]);
}

function toggleQobuzPl(id) {
  const idx = selectedQobuzIds.value.indexOf(id);
  if (idx >= 0) selectedQobuzIds.value.splice(idx, 1);
  else selectedQobuzIds.value.push(id);
}

async function previewQobuz(all = false) {
  const ids = all ? [] : [...selectedQobuzIds.value];
  if (!all && !ids.length) {
    notify('Check at least 1 Qobuz playlist or click Preview All.');
    return;
  }
  const r = await api('/api/music/import/qobuz-preview', { playlistIds: ids });
  hydratePreview(r);
}

async function previewLocalPlFile(fp) {
  const r = await api('/api/music/import/local-playlist', { filePath: fp });
  hydratePreview(r);
}

// Selection helpers
const allCheckedTracks = computed(() => {
  if (!preview.value) return [];
  const out = [];
  for (const g of preview.value.groups) {
    for (const t of g.tracks) if (t.selected) out.push(t);
  }
  return out;
});

const checkedToDownloadTracks = computed(() => allCheckedTracks.value.filter(t => !t.isLocal));
const estDownloadMb = computed(() => estimateMbForTracks(checkedToDownloadTracks.value, chosenQuality.value));

function isGroupAllSelected(g) {
  return g.tracks.length > 0 && g.tracks.every(t => t.selected);
}

function toggleGroupSelection(g) {
  const next = !isGroupAllSelected(g);
  for (const t of g.tracks) t.selected = next;
}

function selectAllPreview(val) {
  if (!preview.value) return;
  for (const g of preview.value.groups) {
    for (const t of g.tracks) t.selected = val;
  }
}

async function commitImport(mode) {
  if (!preview.value) return;
  const groups = preview.value.groups
    .map(g => ({
      groupName: g.groupName,
      color: g.color || 'indigo',
      coverUrl: g.coverUrl || '',
      tracks: g.tracks.filter(t => t.selected).map(({ selected, ...rest }) => rest)
    }))
    .filter(g => g.tracks.length > 0);

  if (!groups.length) {
    notify('Check at least one song to import.', true);
    return;
  }

  committing.value = true;
  const r = await api('/api/music/import/commit', {
    mode,
    quality: chosenQuality.value,
    groups
  });
  committing.value = false;
  notify(r?.message || 'Import complete.', !r?.ok);
  if (r?.ok) {
    await Promise.all([loadCollections(), loadUniversalMusic(true)]);
    emit('imported', { mode, count: r.downloadJobsQueued || 0 });
    preview.value = null;
  }
}
</script>

<template>
  <div class="card accent-indigo" style="margin-bottom:14px;">
    <div class="card-title">
      <span>Universal Music Importer — Any Website, App, Folder, or Playlist File</span>
      <span class="badge badge-indigo">Playlist • Album • Song • Bulk</span>
    </div>
    <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:9px;">
      Import from <strong>Deezer, Spotify (public), Apple Music, YouTube / YT Music, SoundCloud, Bandcamp, Mixcloud, Qobuz, local folders (no copying), CSV/Exportify, M3U/M3U8, PLS, XSPF, JSON, or pasted text</strong> — pick exact songs, quality, and data budget before downloading.
    </div>

    <div class="btn-row" style="margin-bottom:10px;flex-wrap:wrap;">
      <button class="chip indigo" :class="{ active: sourceTab === 'url' }" @click="sourceTab = 'url'">
        <BreezeIcon name="globe" :size="12" /> From Website / URL
      </button>
      <button class="chip indigo" :class="{ active: sourceTab === 'local' }" @click="sourceTab = 'local'; loadLocalSources()">
        <BreezeIcon name="folder" :size="12" /> Local Apps &amp; Folders
      </button>
      <button class="chip indigo" :class="{ active: sourceTab === 'file' }" @click="sourceTab = 'file'">
        <BreezeIcon name="list" :size="12" /> From File / Paste (CSV, M3U, TXT)
      </button>
    </div>

    <!-- TAB 1: WEBSITE / PUBLIC URL -->
    <div v-if="sourceTab === 'url'">
      <div class="btn-row" style="margin-bottom:6px;">
        <input
          v-model="urlInput"
          class="input"
          style="flex:1;"
          placeholder="Paste Spotify, Deezer, Apple Music, YouTube, YT Music, SoundCloud, Bandcamp, or Mixcloud URL..."
          @keydown.enter="fetchUrlPreview"
        />
        <button class="btn btn-indigo" :disabled="urlBusy || !urlInput.trim()" @click="fetchUrlPreview">
          <BreezeIcon name="search" :size="13" /> {{ urlBusy ? 'Reading...' : 'Load Preview' }}
        </button>
      </div>
      <div style="font-size:10.5px;color:var(--text-dim);">
        Supports public playlists, albums, and tracks across 1,000+ sites (no DRM bypass — Spotify/Apple public embeds import tracklists and match public audio streams for download).
      </div>
    </div>

    <!-- TAB 2: LOCAL APPS & WATCHED FOLDERS -->
    <div v-else-if="sourceTab === 'local'" style="display:flex;flex-direction:column;gap:10px;">
      <!-- Watched Folders (Zero Copy!) -->
      <div style="background:var(--surface-row);border:1px solid var(--border);border-radius:8px;padding:9px 11px;">
        <div style="font-size:12px;font-weight:700;margin-bottom:6px;">Watched Local Music Folders (Indexed In Place — Zero Copying)</div>
        <div class="btn-row" style="margin-bottom:7px;flex-wrap:wrap;">
          <input v-model="newFolderPath" class="input" style="flex:1;" placeholder="Paste folder path (e.g. D:\Music or E:\FLAC)..." @keydown.enter="addFolder('')" />
          <button class="btn btn-sm btn-emerald" :disabled="folderBusy || !newFolderPath.trim()" @click="addFolder('')">+ Add Folder</button>
          <button v-if="localInfo.defaultMusicDir" class="btn btn-sm btn-indigo" @click="addFolder(localInfo.defaultMusicDir)">+ My Music</button>
          <button v-if="localInfo.downloadsDir" class="btn btn-sm btn-indigo" @click="addFolder(localInfo.downloadsDir)">+ Downloads</button>
        </div>
        <div style="display:flex;flex-direction:column;gap:4px;font-size:11.5px;">
          <div style="color:var(--text-muted);">Default downloads folder: <code>{{ localInfo.libraryDir }}</code></div>
          <div v-for="d in localInfo.extraLibraryDirs" :key="d" style="display:flex;justify-content:space-between;align-items:center;gap:8px;">
            <code>{{ d }}</code>
            <button class="btn btn-sm btn-rose" style="padding:1px 7px;font-size:10px;" @click="removeFolder(d)">Remove</button>
          </div>
        </div>
      </div>

      <!-- Qobuz Synced Playlists (only shown if qobuz.db exists) -->
      <div v-if="localInfo.qobuzAvailable && localInfo.qobuzPlaylists?.length" style="background:var(--surface-row);border:1px solid var(--border);border-radius:8px;padding:9px 11px;">
        <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:6px;margin-bottom:7px;">
          <strong style="font-size:12px;">Import Qobuz Synced Playlists (Qobuz-Free Forever)</strong>
          <div class="btn-row">
            <button class="btn btn-sm btn-indigo" @click="previewQobuz(false)">Preview Selected ({{ selectedQobuzIds.length }})</button>
            <button class="btn btn-sm btn-emerald" @click="previewQobuz(true)">Preview All {{ localInfo.qobuzPlaylists.length }} Playlists</button>
          </div>
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:5px;max-height:140px;overflow-y:auto;">
          <button
            v-for="pl in localInfo.qobuzPlaylists"
            :key="pl.id"
            class="chip indigo"
            :class="{ active: selectedQobuzIds.includes(pl.id) }"
            style="font-size:11px;padding:3px 9px;"
            @click="toggleQobuzPl(pl.id)"
          >
            {{ selectedQobuzIds.includes(pl.id) ? '✓ ' : '' }}{{ pl.name }} ({{ pl.tracksCount }})
          </button>
        </div>
      </div>

      <!-- Local Playlist Files (.m3u / .m3u8 / .pls / .xspf) -->
      <div v-if="localInfo.localPlaylists?.length" style="background:var(--surface-row);border:1px solid var(--border);border-radius:8px;padding:9px 11px;">
        <div style="font-size:12px;font-weight:700;margin-bottom:6px;">Detected Playlist Files ({{ localInfo.localPlaylists.length }})</div>
        <div style="display:flex;flex-direction:column;gap:4px;max-height:140px;overflow-y:auto;">
          <div v-for="lp in localInfo.localPlaylists" :key="lp.filePath" style="display:flex;justify-content:space-between;align-items:center;gap:8px;font-size:11.5px;">
            <span style="min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">
              <span class="badge badge-teal" style="margin-right:5px;font-size:9.5px;">{{ lp.format }}</span>
              <strong>{{ lp.name }}</strong>
              <span style="color:var(--text-dim);margin-left:5px;">{{ lp.dir }}</span>
            </span>
            <button class="btn btn-sm btn-indigo" @click="previewLocalPlFile(lp.filePath)">Load</button>
          </div>
        </div>
      </div>
    </div>

    <!-- TAB 3: FILE DROP / PASTE -->
    <div v-else>
      <div
        @dragover.prevent
        @drop.prevent="onDropFile"
        style="border:1px dashed var(--indigo);border-radius:8px;padding:10px;margin-bottom:8px;background:var(--surface-row);"
      >
        <div class="btn-row" style="justify-content:space-between;flex-wrap:wrap;margin-bottom:6px;">
          <span style="font-size:11.5px;color:var(--text-muted);">
            Drop or choose <code>.csv</code> (Exportify / TuneMyMusic / Soundiiz), <code>.m3u</code>, <code>.m3u8</code>, <code>.pls</code>, <code>.xspf</code>, <code>.json</code>, or <code>.txt</code>
          </span>
          <div>
            <input ref="fileInputRef" type="file" accept=".csv,.tsv,.m3u,.m3u8,.pls,.xspf,.json,.txt" style="display:none;" @change="onPickFile" />
            <button class="btn btn-sm btn-indigo" @click="fileInputRef?.click()">Choose File</button>
          </div>
        </div>
        <textarea
          v-model="pasteText"
          class="input"
          rows="4"
          style="width:100%;font-family:Consolas,monospace;font-size:11.5px;"
          placeholder="Or paste tracks directly, e.g.&#10;Daft Punk - Instant Crush&#10;Pink Floyd - Time&#10;Hans Zimmer - Cornfield Chase"
        ></textarea>
      </div>
      <div class="btn-row">
        <input v-model="customGroupName" class="input" style="width:240px;" placeholder="Custom album / playlist name..." />
        <button class="btn btn-indigo" :disabled="fileBusy || !pasteText.trim()" @click="parseFileOrPaste">
          {{ fileBusy ? 'Parsing...' : 'Parse & Preview Tracks' }}
        </button>
      </div>
    </div>

    <!-- UNIFIED PREVIEW CHECKLIST + QUALITY & DATA SIZE PICKER -->
    <div v-if="preview" style="margin-top:14px;border-top:1px solid var(--border);padding-top:12px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
        <div>
          <strong style="font-size:13.5px;">Preview: {{ preview.sourceName }}</strong>
          <span class="badge badge-indigo" style="margin-left:6px;">{{ allCheckedTracks.length }} selected</span>
          <span v-if="checkedToDownloadTracks.length !== allCheckedTracks.length" class="badge badge-teal" style="margin-left:4px;">
            {{ allCheckedTracks.length - checkedToDownloadTracks.length }} already local
          </span>
        </div>
        <div class="btn-row" style="gap:5px;">
          <button class="btn btn-sm btn-indigo" @click="selectAllPreview(true)">Select All</button>
          <button class="btn btn-sm btn-amber" @click="selectAllPreview(false)">Clear</button>
          <button class="btn btn-sm btn-rose" @click="preview = null">Dismiss</button>
        </div>
      </div>

      <div v-for="(w, wi) in preview.warnings" :key="wi" style="font-size:11px;color:var(--text-amber);margin-bottom:6px;">
        • {{ w }}
      </div>

      <!-- Playlist / Album / Song Checklist -->
      <div style="max-height:260px;overflow-y:auto;display:flex;flex-direction:column;gap:7px;margin-bottom:10px;">
        <div v-for="g in preview.groups" :key="g._key" style="background:var(--surface-row);border:1px solid var(--border);border-radius:8px;padding:7px 9px;">
          <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;">
            <label style="display:flex;align-items:center;gap:7px;cursor:pointer;min-width:0;flex:1;">
              <input type="checkbox" :checked="isGroupAllSelected(g)" @change="toggleGroupSelection(g)" />
              <img v-if="g.coverUrl" :src="g.coverUrl" style="width:28px;height:28px;border-radius:5px;object-fit:cover;" />
              <strong style="font-size:12.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">{{ g.groupName }}</strong>
              <span class="badge badge-indigo" style="font-size:10px;">{{ g.tracks.filter(x => x.selected).length }}/{{ g.tracks.length }}</span>
            </label>
            <button class="btn btn-sm btn-indigo" style="padding:2px 8px;font-size:10.5px;" @click="g.expanded = !g.expanded">
              {{ g.expanded ? 'Hide Songs' : 'Show Songs' }}
            </button>
          </div>
          <div v-if="g.expanded" style="margin-top:6px;padding-left:22px;display:flex;flex-direction:column;gap:3px;max-height:170px;overflow-y:auto;">
            <label
              v-for="t in g.tracks"
              :key="t.id"
              style="display:flex;align-items:center;justify-content:space-between;gap:8px;font-size:11.5px;cursor:pointer;padding:2px 4px;border-radius:4px;"
            >
              <span style="display:flex;align-items:center;gap:7px;min-width:0;flex:1;">
                <input type="checkbox" v-model="t.selected" />
                <span style="white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                  <strong>{{ t.title }}</strong><span v-if="t.artist" style="color:var(--text-muted);"> — {{ t.artist }}</span>
                </span>
              </span>
              <span style="display:flex;align-items:center;gap:5px;flex-shrink:0;">
                <span v-if="t.isLocal" class="badge badge-teal" style="font-size:9.5px;">LOCAL</span>
                <span v-if="t.durationSec > 0" style="font-size:10.5px;color:var(--text-dim);">{{ formatTotalTime(t.durationSec) }}</span>
              </span>
            </label>
          </div>
        </div>
      </div>

      <!-- Quality & Data Size Estimator -->
      <MusicQualitySizePicker
        v-model="chosenQuality"
        :tracks="checkedToDownloadTracks"
        :free-space-gb="freeSpaceGb"
      />

      <!-- Final Actions -->
      <div class="btn-row" style="justify-content:flex-end;margin-top:10px;flex-wrap:wrap;">
        <button class="btn btn-indigo" :disabled="committing || !allCheckedTracks.length" @click="commitImport('import_only')">
          Import {{ allCheckedTracks.length }} Track(s) Only (Online — 0 MB)
        </button>
        <button class="btn btn-emerald" :disabled="committing || !allCheckedTracks.length" @click="commitImport('import_and_download')">
          <BreezeIcon name="download" :size="13" />
          {{ committing ? 'Importing...' : `Import + Download Offline (${checkedToDownloadTracks.length > 0 ? '~' + formatSize(estDownloadMb) : '0 MB'})` }}
        </button>
      </div>
    </div>
  </div>
</template>
