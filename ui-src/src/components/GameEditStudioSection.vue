<script setup>
import { ref, watch } from 'vue';
import { store, api, notify, loadGames, openExternalUrl } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  game: { type: Object, required: true }
});

const editorOpen = ref(false);
const saving = ref(false);
const trailerBusy = ref(false);
const trailerData = ref(null);
const showTrailer = ref(false);
const sessions = ref([]);

const form = ref(emptyOverride());
const newAct = ref({ name: '', kind: 'exe', path: '', arguments: '', workingDir: '' });

function emptyOverride() {
  return {
    customTitle: '',
    sortTitle: '',
    customSource: '',
    customDir: '',
    customExe: '',
    launchArgs: '',
    workingDir: '',
    hidden: false,
    manualPlaytimeHours: null,
    releaseYear: null,
    developer: '',
    publisher: '',
    series: '',
    esrb: '',
    pegi: '',
    usk: '',
    metacriticScore: null,
    estHours: null,
    summary: '',
    genres: '',
    tags: '',
    coverArt: '',
    heroArt: '',
    iconArt: '',
    logoArt: '',
    trailerUrl: '',
    preLaunchScript: '',
    postLaunchScript: '',
    postExitScript: '',
    autoCloseLauncher: 'default',
    additionalActions: []
  };
}

async function loadOverrideAndSessions(g) {
  if (!g) return;
  showTrailer.value = false;
  trailerData.value = null;
  try {
    const q = new URLSearchParams({
      id: g.id || '',
      playniteId: g.playniteId || '',
      steamAppId: String(g.steamAppId || '')
    });
    const [ovRes, sessRes] = await Promise.all([
      api(`/api/playnite-parity/override?${q.toString()}`),
      api(`/api/playnite-parity/sessions?gameId=${encodeURIComponent(g.id || '')}&limit=10`)
    ]);
    const r = ovRes?.record;
    form.value = {
      customTitle: r?.customTitle || g.name || '',
      sortTitle: r?.sortTitle || g.sortTitle || g.name || '',
      customSource: r?.customSource || g.source || 'PC',
      customDir: r?.customDir || g.dir || '',
      customExe: r?.customExe || g.exe || '',
      launchArgs: r?.launchArgs || g.launchArgs || '',
      workingDir: r?.workingDir || g.workingDir || g.dir || '',
      hidden: r?.hidden ?? !!g.isHidden,
      manualPlaytimeHours: r?.manualPlaytimeHours ?? null,
      releaseYear: r?.releaseYear || g.releaseYear || null,
      developer: r?.developer || g.developer || '',
      publisher: r?.publisher || g.publisher || '',
      series: r?.series || g.series || '',
      esrb: r?.esrb || g.esrb || '',
      pegi: r?.pegi || g.pegi || '',
      usk: r?.usk || g.usk || '',
      metacriticScore: r?.metacriticScore || g.metacriticScore || null,
      estHours: r?.estHours || g.estHours || null,
      summary: r?.summary || g.summary || '',
      genres: ((r?.genres && r.genres.length) ? r.genres : (g.genres || [])).join(', '),
      tags: ((r?.tags && r.tags.length) ? r.tags : (g.tags || [])).join(', '),
      coverArt: r?.coverArt || '',
      heroArt: r?.heroArt || '',
      iconArt: r?.iconArt || '',
      logoArt: r?.logoArt || '',
      trailerUrl: r?.trailerUrl || '',
      preLaunchScript: r?.preLaunchScript || '',
      postLaunchScript: r?.postLaunchScript || '',
      postExitScript: r?.postExitScript || '',
      autoCloseLauncher: r?.autoCloseLauncher || 'default',
      additionalActions: Array.isArray(r?.additionalActions) ? [...r.additionalActions] : []
    };
    sessions.value = sessRes?.sessions || [];
  } catch {}
}

watch(() => props.game?.id, () => loadOverrideAndSessions(props.game), { immediate: true });

async function toggleTrailer() {
  if (showTrailer.value) {
    showTrailer.value = false;
    return;
  }
  showTrailer.value = true;
  if (trailerData.value) return;
  trailerBusy.value = true;
  try {
    const q = new URLSearchParams({
      id: props.game.id || '',
      steamAppId: String(props.game.steamAppId || props.game.resolvedSteamAppId || ''),
      title: props.game.name || ''
    });
    trailerData.value = await api(`/api/playnite-parity/trailer?${q.toString()}`);
  } finally {
    trailerBusy.value = false;
  }
}

async function saveAllOverrides(resetAll = false) {
  saving.value = true;
  try {
    const r = await api('/api/playnite-parity/override/save', resetAll
      ? { gameId: props.game.id, resetAll: true }
      : { gameId: props.game.id, ...form.value });
    notify(r?.message || 'Saved game edits!', !r?.ok);
    if (r?.ok) {
      store.artCacheRev++;
      await loadGames(true);
      await loadOverrideAndSessions(props.game);
    }
  } finally {
    saving.value = false;
  }
}

async function quickToggleHidden() {
  form.value.hidden = !form.value.hidden;
  const r = await api('/api/playnite-parity/override/save', {
    gameId: props.game.id,
    hidden: form.value.hidden
  });
  notify(form.value.hidden ? `Hidden '${props.game.name}' from main library grid.` : `Unhid '${props.game.name}'!`);
  if (r?.ok) await loadGames(true);
}

function addActionRow() {
  if (!newAct.value.name.trim() || !newAct.value.path.trim()) {
    notify('Enter an action label and target path/URL.', true);
    return;
  }
  form.value.additionalActions.push({
    id: 'act_' + Date.now(),
    ...newAct.value
  });
  newAct.value = { name: '', kind: 'exe', path: '', arguments: '', workingDir: '' };
}

function removeActionRow(id) {
  form.value.additionalActions = form.value.additionalActions.filter(a => a.id !== id);
}

async function runCustomAction(act) {
  const r = await api('/api/playnite-parity/custom-action/run', {
    gameId: props.game.id,
    actionId: act.id
  });
  notify(r?.message || `Ran ${act.name}`, !r?.ok);
}

async function browseField(title, filter, assignFn) {
  const r = await api('/api/playnite-parity/pick-file', { title, filter });
  if (r?.ok && r.path) assignFn(r.path);
}

async function browseFolder(title, initial, assignFn) {
  const r = await api('/api/setup/pick-folder', { title, initialDir: initial || '' });
  if (r?.ok && r.path) assignFn(r.path);
}

function uploadArtworkFile(kind, ev) {
  const file = ev?.target?.files?.[0];
  if (!file) return;
  const reader = new FileReader();
  reader.onload = async () => {
    const r = await api('/api/playnite-parity/artwork/upload', {
      gameId: props.game.id,
      kind,
      dataUrl: String(reader.result || '')
    });
    notify(r?.message || `Uploaded ${kind} artwork!`, !r?.ok);
    if (r?.ok) {
      store.artCacheRev++;
      await loadGames(true);
      await loadOverrideAndSessions(props.game);
    }
  };
  reader.readAsDataURL(file);
}
</script>

<template>
  <div class="card accent-indigo" style="margin-bottom:12px;">
    <div class="card-title" style="flex-wrap:wrap;gap:8px;">
      <span>Game Dossier Studio — Video Trailer, Custom Actions, Full Metadata/Artwork Editor &amp; Scripts</span>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-purple" @click="toggleTrailer">
          <BreezeIcon name="film" :size="12" /> {{ showTrailer ? 'Hide Video Trailer' : 'Watch HD Trailer' }}
        </button>
        <button
          v-for="act in (game.additionalActions || [])"
          :key="act.id"
          class="btn btn-sm btn-emerald"
          :title="`${act.kind.toUpperCase()}: ${act.path}`"
          @click="runCustomAction(act)"
        >
          <BreezeIcon name="play" :size="11" /> {{ act.name }}
        </button>
        <button class="btn btn-sm btn-amber" :class="game.isHidden ? 'tab-active' : 'tab-idle'" @click="quickToggleHidden">
          {{ game.isHidden ? 'Unhide Game' : 'Hide from Grid' }}
        </button>
        <button class="btn btn-sm btn-cyan" @click="editorOpen = !editorOpen">
          <BreezeIcon name="settings" :size="12" /> {{ editorOpen ? 'Close Edit Game' : 'Edit Metadata, Paths, Art & Scripts' }}
        </button>
      </div>
    </div>

    <div v-if="game.summary && !editorOpen" style="font-size:12px;color:var(--text-muted);line-height:1.55;margin-top:4px;">
      {{ game.summary }}
    </div>

    <!-- INLINE HD VIDEO TRAILER / MICROTRAILER PLAYER (EXTRAMETADATA PARITY) -->
    <div v-if="showTrailer" style="margin-top:10px;padding:10px;background:var(--bg-panel);border:1px solid var(--border);border-radius:10px;">
      <div v-if="trailerBusy" style="font-size:12px;color:var(--text-cyan);">Loading official HD video trailer stream...</div>
      <template v-else-if="trailerData">
        <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:8px;flex-wrap:wrap;gap:6px;">
          <div style="font-size:12px;font-weight:700;">
            {{ trailerData.trailerName || `${game.name} — Official Trailer` }}
            <span class="badge badge-purple" style="margin-left:6px;">{{ trailerData.source }}</span>
          </div>
          <button v-if="trailerData.youtubeSearchUrl" class="btn btn-sm btn-gold" @click="openExternalUrl(trailerData.youtubeSearchUrl)">
            Open on YouTube
          </button>
        </div>
        <video
          v-if="trailerData.ok && trailerData.isDirectVideo && trailerData.videoUrl"
          :src="trailerData.videoUrl"
          :poster="trailerData.thumbnailUrl || ''"
          controls
          autoplay
          style="width:100%;max-height:360px;border-radius:8px;background:var(--bg-oled);display:block;"
        ></video>
        <div v-else style="font-size:12px;color:var(--text-muted);">
          {{ trailerData.message || 'Direct video stream unavailable.' }}
          <button v-if="trailerData.youtubeSearchUrl" class="btn btn-sm btn-purple" style="margin-left:8px;" @click="openExternalUrl(trailerData.youtubeSearchUrl)">
            Watch Trailer on YouTube
          </button>
        </div>
      </template>
    </div>

    <!-- FULL PLAYNITE "EDIT GAME" METADATA, PATHS, CUSTOM ARTWORK, MULTI-ACTIONS & SCRIPTS DRAWER -->
    <div v-if="editorOpen" style="margin-top:12px;padding-top:12px;border-top:1px solid var(--border-subtle);display:flex;flex-direction:column;gap:12px;">
      <!-- 1. Metadata & Ratings -->
      <div class="grid-2" style="gap:10px;">
        <div>
          <label style="font-size:11px;color:var(--text-muted);">Display Title</label>
          <input class="input" v-model="form.customTitle" style="width:100%;" />
        </div>
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;">
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Sort Title</label>
            <input class="input" v-model="form.sortTitle" style="width:100%;" />
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Store / Source</label>
            <input class="input" v-model="form.customSource" style="width:100%;" />
          </div>
        </div>
        <div style="display:grid;grid-template-columns:1fr 1fr 1fr;gap:8px;">
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Developer</label>
            <input class="input" v-model="form.developer" style="width:100%;" />
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Publisher</label>
            <input class="input" v-model="form.publisher" style="width:100%;" />
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Series</label>
            <input class="input" v-model="form.series" placeholder="e.g. Souls" style="width:100%;" />
          </div>
        </div>
        <div style="display:grid;grid-template-columns:repeat(4,1fr);gap:6px;">
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Year</label>
            <input type="number" class="input" v-model.number="form.releaseYear" style="width:100%;" />
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Metacritic</label>
            <input type="number" class="input" v-model.number="form.metacriticScore" style="width:100%;" />
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">HLTB Hrs</label>
            <input type="number" step="0.5" class="input" v-model.number="form.estHours" style="width:100%;" />
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Playtime Hrs</label>
            <input type="number" step="0.1" class="input" v-model.number="form.manualPlaytimeHours" :placeholder="String(game.playtimeHours || 0)" style="width:100%;" />
          </div>
        </div>
        <div>
          <label style="font-size:11px;color:var(--text-muted);">Genres (comma-separated)</label>
          <input class="input" v-model="form.genres" style="width:100%;" />
        </div>
        <div>
          <label style="font-size:11px;color:var(--text-muted);">Tags (comma-separated)</label>
          <input class="input" v-model="form.tags" style="width:100%;" />
        </div>
      </div>

      <div>
        <label style="font-size:11px;color:var(--text-muted);">Description / Summary</label>
        <textarea class="input" rows="2" v-model="form.summary" style="width:100%;font-size:12px;"></textarea>
      </div>

      <!-- 2. Installation Paths, CLI Launch Arguments & Auto-Close Override -->
      <div style="padding:10px;background:var(--bg-panel);border:1px solid var(--border);border-radius:8px;">
        <div style="font-size:12px;font-weight:700;margin-bottom:8px;color:var(--text-cyan);">Installation Paths, CLI Launch Arguments &amp; Store Client Policy</div>
        <div class="grid-2" style="gap:8px;">
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Executable Path (.exe / .bat)</label>
            <div class="btn-row">
              <input class="input" v-model="form.customExe" style="flex:1;" />
              <button class="btn btn-sm btn-cyan" @click="browseField('Select Game Executable', 'Executables (*.exe;*.bat;*.cmd)|*.exe;*.bat;*.cmd|All (*.*)|*.*', p => form.customExe = p)">Browse…</button>
            </div>
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Install Directory</label>
            <div class="btn-row">
              <input class="input" v-model="form.customDir" style="flex:1;" />
              <button class="btn btn-sm btn-cyan" @click="browseFolder('Select Game Folder', form.customDir, p => form.customDir = p)">Folder…</button>
            </div>
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Custom CLI Launch Arguments</label>
            <input class="input" v-model="form.launchArgs" placeholder="-novid -dx12 -skipintro" style="width:100%;font-family:Consolas,monospace;" />
          </div>
          <div style="display:grid;grid-template-columns:1fr 165px;gap:8px;">
            <div>
              <label style="font-size:11px;color:var(--text-muted);">Working Directory</label>
              <input class="input" v-model="form.workingDir" style="width:100%;" />
            </div>
            <div>
              <label style="font-size:11px;color:var(--text-muted);">Auto-Close Store Client</label>
              <select class="select" v-model="form.autoCloseLauncher" style="width:100%;">
                <option value="default">Use Global Policy</option>
                <option value="always">Always Close on Exit</option>
                <option value="never">Keep Open</option>
              </select>
            </div>
          </div>
        </div>
      </div>

      <!-- 3. Custom Artwork & Media (Cover, Hero Banner, Logo, Trailer URL) -->
      <div style="padding:10px;background:var(--bg-panel);border:1px solid var(--border);border-radius:8px;">
        <div style="font-size:12px;font-weight:700;margin-bottom:8px;color:var(--text-gold);">Custom Artwork &amp; Trailer Override (Upload Local Image or Paste URL)</div>
        <div class="grid-2" style="gap:8px;">
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Cover Poster (2:3)</label>
            <div class="btn-row">
              <input class="input" v-model="form.coverArt" placeholder="https://... or local file" style="flex:1;" />
              <label class="btn btn-sm btn-gold" style="cursor:pointer;">
                Upload<input type="file" accept="image/*" style="display:none;" @change="uploadArtworkFile('cover', $event)" />
              </label>
            </div>
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Hero / Background Wallpaper (16:9)</label>
            <div class="btn-row">
              <input class="input" v-model="form.heroArt" placeholder="https://... or local file" style="flex:1;" />
              <label class="btn btn-sm btn-gold" style="cursor:pointer;">
                Upload<input type="file" accept="image/*" style="display:none;" @change="uploadArtworkFile('hero', $event)" />
              </label>
            </div>
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Transparent Logo (.png)</label>
            <div class="btn-row">
              <input class="input" v-model="form.logoArt" placeholder="https://... or local file" style="flex:1;" />
              <label class="btn btn-sm btn-gold" style="cursor:pointer;">
                Upload<input type="file" accept="image/*" style="display:none;" @change="uploadArtworkFile('logo', $event)" />
              </label>
            </div>
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Custom Video Trailer URL (.mp4 / .webm)</label>
            <input class="input" v-model="form.trailerUrl" placeholder="Leave blank for automatic Steam HD trailer" style="width:100%;" />
          </div>
        </div>
      </div>

      <!-- 4. Multiple Auxiliary Game Actions (Config Tool, Mod Manager, Save Folder, Manual) -->
      <div style="padding:10px;background:var(--bg-panel);border:1px solid var(--border);border-radius:8px;">
        <div style="font-size:12px;font-weight:700;margin-bottom:6px;color:var(--text-emerald);">Additional Play &amp; Tool Actions (Config Tool, Mod Manager, Save Folder, Manual)</div>
        <div style="display:grid;grid-template-columns:1fr 110px 1.4fr 1fr auto;gap:6px;margin-bottom:8px;">
          <input class="input" v-model="newAct.name" placeholder="Action Name (e.g. Config Tool)" />
          <select class="select" v-model="newAct.kind">
            <option value="exe">Executable</option>
            <option value="folder">Open Folder</option>
            <option value="url">Web URL</option>
            <option value="script">PS1 Script</option>
          </select>
          <input class="input" v-model="newAct.path" placeholder="Path or URL" />
          <input class="input" v-model="newAct.arguments" placeholder="Args (optional)" />
          <button class="btn btn-sm btn-emerald" @click="addActionRow">+ Add</button>
        </div>
        <div v-if="form.additionalActions.length" style="display:flex;flex-direction:column;gap:4px;">
          <div v-for="a in form.additionalActions" :key="a.id" style="display:flex;justify-content:space-between;align-items:center;padding:4px 8px;background:var(--surface-row);border-radius:6px;font-size:11.5px;">
            <span><strong>{{ a.name }}</strong> ({{ a.kind }}) — <code>{{ a.path }} {{ a.arguments }}</code></span>
            <button class="btn btn-sm btn-rose" style="padding:1px 6px;" @click="removeActionRow(a.id)" title="Remove Custom Action"><BreezeIcon name="x" :size="12" /></button>
          </div>
        </div>
      </div>

      <!-- 5. Per-Game Pre / Post / Exit PowerShell Scripts -->
      <details style="padding:8px 10px;background:var(--bg-panel);border:1px solid var(--border);border-radius:8px;">
        <summary style="font-size:12px;font-weight:700;cursor:pointer;color:var(--text-purple);">
          ▸ Per-Game Before Launch / After Launch / After Exit Scripts
        </summary>
        <div style="display:grid;gap:7px;margin-top:8px;">
          <div>
            <label style="font-size:11px;color:var(--text-muted);">Before Launch PowerShell Script</label>
            <textarea class="input" rows="2" v-model="form.preLaunchScript" style="width:100%;font-family:Consolas,monospace;font-size:11.5px;"></textarea>
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">After Game Process Starts Script</label>
            <textarea class="input" rows="2" v-model="form.postLaunchScript" style="width:100%;font-family:Consolas,monospace;font-size:11.5px;"></textarea>
          </div>
          <div>
            <label style="font-size:11px;color:var(--text-muted);">After Game Exits Script</label>
            <textarea class="input" rows="2" v-model="form.postExitScript" style="width:100%;font-family:Consolas,monospace;font-size:11.5px;"></textarea>
          </div>
        </div>
      </details>

      <!-- 6. Per-Game Session History -->
      <div v-if="sessions.length" style="font-size:11.5px;color:var(--text-muted);">
        <strong style="color:var(--text-main);">Recorded Play Sessions ({{ sessions.length }} recent):</strong>
        {{ sessions.slice(0, 4).map(s => `${s.startIso} (${Math.max(1, Math.round(s.durationSec / 60))}m${s.avgFps > 0 ? ', ' + s.avgFps + ' FPS' : ''})`).join(' • ') }}
      </div>

      <div class="btn-row" style="justify-content:space-between;">
        <div class="btn-row">
          <button class="btn btn-emerald" :disabled="saving" @click="saveAllOverrides(false)">
            {{ saving ? 'Saving...' : 'Save All Game Edits & Scripts' }}
          </button>
          <button class="btn btn-emerald" @click="editorOpen = false">Done</button>
        </div>
        <button v-if="game.hasOverride" class="btn btn-sm btn-amber" :disabled="saving" @click="saveAllOverrides(true)">
          ↺ Reset Game Overrides to Auto
        </button>
      </div>
    </div>
  </div>
</template>
