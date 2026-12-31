<script setup>
import { ref, onMounted, onBeforeUnmount } from 'vue';
import BreezeIcon from './BreezeIcon.vue';
import { api, notify } from '../stores/appStore';
import { startVisibilityAwarePoll } from '../utils/visibilityPoll';
import { askConfirm } from '../composables/useConfirm';

const status = ref(null);
const forceRefresh = ref(false);
const maxItems = ref(0);
const tmdb = ref({ hasKey: false, maskedKey: '' });
const tmdbKeyInput = ref('');
const tmdbTestBusy = ref(false);
const tmdbTestResults = ref([]);
const tmdbTestType = ref('movie');
const tmdbMaxCert = ref('PG-13');
const sgdb = ref({ hasKey: false, maskedKey: '' });
const sgdbKeyInput = ref('');
const sgdbTestQuery = ref('Hades');
const sgdbTestBusy = ref(false);
const sgdbTestResult = ref(null);
const igdb = ref({ hasCredentials: false, maskedClientId: '' });
const igdbClientIdInput = ref('');
const igdbClientSecretInput = ref('');
let timer = null;

async function refresh() {
  try {
    const r = await api('/api/metadata/status');
    if (r?.ok) status.value = r;
  } catch {}
}

async function loadTmdb() {
  try {
    const r = await api('/api/metadata/tmdb-config');
    if (r?.ok) tmdb.value = { hasKey: r.hasKey, maskedKey: r.maskedKey };
  } catch {}
}

async function loadMetaConfig() {
  try {
    const r = await api('/api/metadata/config');
    if (r?.ok) {
      sgdb.value = { hasKey: !!r.hasSteamGridDbKey, maskedKey: r.maskedSteamGridDbKey || '' };
      igdb.value = {
        hasCredentials: !!r.hasIgdbCredentials,
        maskedClientId: r.maskedIgdbClientId || r.igdbClientId || ''
      };
    }
  } catch {}
}

async function saveIgdbCredentials() {
  const r = await api('/api/metadata/config', {
    igdbClientId: igdbClientIdInput.value.trim(),
    igdbClientSecret: igdbClientSecretInput.value.trim()
  });
  if (r?.ok) {
    igdb.value = {
      hasCredentials: !!r.hasIgdbCredentials,
      maskedClientId: r.maskedIgdbClientId || r.igdbClientId || ''
    };
    igdbClientIdInput.value = '';
    igdbClientSecretInput.value = '';
    notify(r.message || 'Saved IGDB Twitch OAuth credentials.');
  } else {
    notify(r?.message || 'Could not save IGDB credentials.', true);
  }
}

async function clearIgdbCredentials() {
  const r = await api('/api/metadata/config', { clearIgdbCredentials: true, igdbClientId: '', igdbClientSecret: '' });
  if (r?.ok) {
    igdb.value = { hasCredentials: false, maskedClientId: '' };
    notify(r.message || 'Cleared IGDB credentials.');
  }
}

async function saveSgdbKey() {
  const r = await api('/api/metadata/config', { steamGridDbApiKey: sgdbKeyInput.value.trim() });
  if (r?.ok) {
    sgdb.value = { hasKey: !!r.hasSteamGridDbKey, maskedKey: r.maskedSteamGridDbKey || '' };
    sgdbKeyInput.value = '';
    notify(r.message || 'Saved SteamGridDB API key.');
  }
}

async function clearSgdbKey() {
  const r = await api('/api/metadata/config', { clearSteamGridDbKey: true });
  if (r?.ok) {
    sgdb.value = { hasKey: false, maskedKey: '' };
    sgdbTestResult.value = null;
    notify(r.message || 'Cleared SteamGridDB API key.');
  }
}

async function runSgdbPreview() {
  sgdbTestBusy.value = true;
  try {
    const r = await api(`/api/metadata/steamgriddb-test?q=${encodeURIComponent(sgdbTestQuery.value.trim() || 'Hades')}`);
    if (r?.ok && !r?.needsKey) {
      sgdbTestResult.value = r;
      notify(`SteamGridDB resolved ${r.title}!`);
    } else {
      notify(r?.message || 'SteamGridDB test failed.', !r?.needsKey);
    }
  } finally {
    sgdbTestBusy.value = false;
  }
}

async function start(domain) {
  const r = await api('/api/metadata/enrich/start', {
    domain,
    forceRefresh: !!forceRefresh.value,
    maxItems: Number(maxItems.value) || 0
  });
  notify(r?.message || 'Started enrichment!', !r?.ok);
  await refresh();
}

async function clearDomainCache(domain) {
  const label = domain === 'all' ? 'ALL 4 metadata caches' : `${domain} metadata cache`;
  if (!(await askConfirm(`Clear ${label}? You can re-enrich fresh ratings & advisories anytime.`, 'Clear Metadata Cache'))) return;
  const r = await api('/api/metadata/cache/clear', { domain });
  if (r?.status) status.value = r.status;
  notify(r?.message || 'Cleared cache.', !r?.ok);
}

async function toggleDomainAutoEnrich(key, checked) {
  const r = await api('/api/metadata/config', { [key]: !!checked });
  if (r?.ok) {
    await refresh();
    notify(`Updated startup auto-enrich preference.`);
  }
}

async function stop() {
  const r = await api('/api/metadata/enrich/stop', {});
  notify(r?.message || 'Stopping...');
  await refresh();
}

async function toggleAutoEnrich(ev) {
  const checked = Boolean(ev?.target?.checked);
  const r = await api('/api/metadata/config', { autoEnrichOnStartup: checked });
  if (r?.ok) {
    if (status.value) status.value.autoEnrichOnStartup = r.autoEnrichOnStartup;
    notify(r.message);
  } else {
    notify(r?.message || 'Failed to update setting.', true);
  }
}

async function saveTmdbKey() {
  const r = await api('/api/metadata/tmdb-config', { apiKey: tmdbKeyInput.value.trim() });
  if (r?.ok) {
    tmdb.value = { hasKey: r.hasKey, maskedKey: r.maskedKey };
    tmdbKeyInput.value = '';
    notify(r.message);
  }
}

async function clearTmdbKey() {
  const r = await api('/api/metadata/tmdb-config', { clear: true });
  if (r?.ok) {
    tmdb.value = { hasKey: false, maskedKey: '' };
    tmdbTestResults.value = [];
    notify(r.message);
  }
}

async function runTmdbPreview() {
  tmdbTestBusy.value = true;
  try {
    const q = new URLSearchParams({
      type: tmdbTestType.value,
      sort_by: 'vote_average.desc',
      'vote_count.gte': '1000',
      certification_country: 'US',
      'certification.lte': tmdbMaxCert.value
    });
    const r = await api(`/api/metadata/tmdb-discover?${q.toString()}`);
    if (r?.ok && !r?.needsKey) {
      tmdbTestResults.value = (r.results || []).slice(0, 6);
      notify(`TMDB returned ${r.totalResults} matches!`);
    } else {
      notify(r?.message || 'TMDB Discover failed.', !r?.needsKey);
    }
  } finally {
    tmdbTestBusy.value = false;
  }
}

onMounted(() => {
  refresh();
  loadTmdb();
  loadMetaConfig();
  timer = startVisibilityAwarePoll(() => {
    if (status.value?.running) return refresh();
  }, 2500);
});

onBeforeUnmount(() => {
  timer?.stop();
  timer = null;
});
</script>

<template>
  <div class="meta-wrap">
    <div class="card accent-emerald">
      <div class="card-title">
        <span>Metadata, Parents Guide &amp; Ratings Enrichment (100% Keyless)</span>
        <div class="btn-row">
          <button v-if="status?.running" class="btn btn-sm btn-rose" @click="stop">
            <BreezeIcon name="square" :size="11" /> Stop Enrichment
          </button>
          <button v-else class="btn btn-sm btn-emerald" @click="start('all')">
            <BreezeIcon name="database" :size="13" /> Enrich All 4 Domains
          </button>
          <button class="btn btn-sm btn-rose" :disabled="status?.running" @click="clearDomainCache('all')">Clear All Caches</button>
          <button class="btn btn-sm btn-cyan" @click="refresh" title="Refresh Live Data"><BreezeIcon name="refresh" :size="12" /></button>
        </div>
      </div>
      <div class="card-sub">
        Politely enriches your local caches with IMDb 5-category Parents Guide + US/FSK ratings + plot keywords (Films &amp; TV), Steam ESRB/PEGI/USK + descriptors + Deck + SteamSpy tags + PCGamingWiki Engine/HDR/Ultrawide (Games), and local ffprobe + Deezer/iTunes explicit/genre/year (Music). Zero idle HDD spin-up; atomic disk writes.
      </div>
      <div v-if="status" style="display:flex;flex-wrap:wrap;gap:12px;align-items:center;font-size:12px;margin:6px 0 4px;">
        <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;">
          <input type="checkbox" :checked="status.autoEnrichOnStartup !== false" @change="toggleAutoEnrich" />
          <span>Auto-enrich on startup</span>
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
          <input type="checkbox" :checked="status.autoEnrichDomains?.films !== false" @change="toggleDomainAutoEnrich('autoEnrichFilms', $event.target.checked)" />
          <span>Films</span>
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
          <input type="checkbox" :checked="status.autoEnrichDomains?.games !== false" @change="toggleDomainAutoEnrich('autoEnrichGames', $event.target.checked)" />
          <span>Games</span>
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
          <input type="checkbox" :checked="status.autoEnrichDomains?.tv !== false" @change="toggleDomainAutoEnrich('autoEnrichTv', $event.target.checked)" />
          <span>TV</span>
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
          <input type="checkbox" :checked="status.autoEnrichDomains?.music !== false" @change="toggleDomainAutoEnrich('autoEnrichMusic', $event.target.checked)" />
          <span>Music</span>
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
          <input type="checkbox" v-model="forceRefresh" />
          <span>Force Re-Fetch Cached</span>
        </label>
        <label style="display:inline-flex;align-items:center;gap:5px;">
          <span>Cap (0=All):</span>
          <input type="number" min="0" max="5000" v-model.number="maxItems" class="input" style="width:72px;padding:2px 6px;font-size:11.5px;" />
        </label>
      </div>

      <div v-if="status?.running" class="meta-progress">
        <div style="display:flex;justify-content:space-between;font-size:12px;margin-bottom:4px;">
          <strong style="color:var(--text-emerald);">{{ status.currentDomain.toUpperCase() }}: {{ status.currentItem }}</strong>
          <span>{{ status.done }} / {{ status.goal || '?' }} ({{ status.errors }} skipped)</span>
        </div>
        <div class="meta-bar">
          <div class="meta-fill" :style="{ width: status.goal > 0 ? Math.min(100, (status.done * 100) / status.goal) + '%' : '15%' }"></div>
        </div>
      </div>
      <div v-else-if="status?.lastMessage" style="font-size:12px;color:var(--text-muted);margin:8px 0;">
        {{ status.lastMessage }}
      </div>

      <div v-if="status?.domains" class="meta-grid">
        <div class="meta-tile">
          <div class="meta-tile-head">
            <strong style="color:var(--text-gold);">Films (IMDb GraphQL)</strong>
            <div class="btn-row" style="gap:4px;">
              <button class="btn btn-sm btn-cyan" :disabled="status.running" @click="start('films')">Enrich</button>
              <button class="btn btn-sm btn-amber" :disabled="status.running" @click="clearDomainCache('films')">Clear</button>
            </div>
          </div>
          <div class="meta-stat">{{ status.domains.films.withParentsGuide }} / {{ status.domains.films.total }} with Parents Guide</div>
          <div class="meta-sub">{{ status.domains.films.withCert }} certs cached • {{ status.domains.films.missing }} remaining</div>
        </div>
        <div class="meta-tile">
          <div class="meta-tile-head">
            <strong style="color:var(--text-emerald);">Games (Steam + PCGW)</strong>
            <div class="btn-row" style="gap:4px;">
              <button class="btn btn-sm btn-cyan" :disabled="status.running" @click="start('games')">Enrich</button>
              <button class="btn btn-sm btn-amber" :disabled="status.running" @click="clearDomainCache('games')">Clear</button>
            </div>
          </div>
          <div class="meta-stat">{{ status.domains.games.withAgeRating }} / {{ status.domains.games.total }} with Age Ratings</div>
          <div class="meta-sub">{{ status.domains.games.withTags }} tagged • {{ status.domains.games.withDeck }} Deck checked</div>
        </div>
        <div class="meta-tile">
          <div class="meta-tile-head">
            <strong style="color:var(--text-indigo);">TV Series (TVMaze + IMDb)</strong>
            <div class="btn-row" style="gap:4px;">
              <button class="btn btn-sm btn-cyan" :disabled="status.running" @click="start('tv')">Enrich</button>
              <button class="btn btn-sm btn-amber" :disabled="status.running" @click="clearDomainCache('tv')">Clear</button>
            </div>
          </div>
          <div class="meta-stat">{{ status.domains.tv.enriched }} enriched ({{ status.domains.tv.total }} tracked)</div>
          <div class="meta-sub">{{ status.domains.tv.cachedEntries }} cached shows in tv-imdb-db</div>
        </div>
        <div class="meta-tile">
          <div class="meta-tile-head">
            <strong style="color:var(--text-teal);">Music (ffprobe + Deezer)</strong>
            <div class="btn-row" style="gap:4px;">
              <button class="btn btn-sm btn-cyan" :disabled="status.running" @click="start('music')">Enrich</button>
              <button class="btn btn-sm btn-amber" :disabled="status.running" @click="clearDomainCache('music')">Clear</button>
            </div>
          </div>
          <div class="meta-stat">{{ status.domains.music.enriched }} tracks/albums enriched</div>
          <div class="meta-sub">{{ status.domains.music.cachedEntries }} cached entries in music-meta-db</div>
        </div>
      </div>
    </div>

    <div class="card accent-sky">
      <div class="card-title">
        <span>Optional TMDB v3 API Key (Server-Side Discover Filtering)</span>
        <span class="badge" :class="tmdb.hasKey ? 'badge-emerald' : ''">{{ tmdb.hasKey ? `Configured (${tmdb.maskedKey})` : 'Not Set — Keyless Mode Active' }}</span>
      </div>
      <div class="card-sub">
        Completely optional — everything works 100% keyless without this. Adding your own free TMDB v3 key (stored locally in <code>tmdb-config.json</code>, never included in git or portable zips) unlocks server-side Movie &amp; TV Discover queries filtered by certification, vote count, keywords, runtime, country, and language.
      </div>
      <div class="btn-row" style="margin-top:8px;flex-wrap:wrap;">
        <input type="password" class="input" v-model="tmdbKeyInput" placeholder="Paste optional TMDB v3 API key..." style="flex:1;min-width:240px;" @keydown.enter="saveTmdbKey" />
        <button class="btn btn-sm btn-emerald" :disabled="!tmdbKeyInput.trim()" @click="saveTmdbKey">Save Key</button>
        <button v-if="tmdb.hasKey" class="btn btn-sm btn-rose" @click="clearTmdbKey">Clear Key</button>
      </div>
      <div v-if="tmdb.hasKey" style="margin-top:10px;display:flex;gap:6px;flex-wrap:wrap;align-items:center;">
        <select class="select" v-model="tmdbTestType">
          <option value="movie">Movies</option>
          <option value="tv">TV Series</option>
        </select>
        <select class="select" v-model="tmdbMaxCert">
          <option value="G">Max: G</option>
          <option value="PG">Max: PG</option>
          <option value="PG-13">Max: PG-13</option>
          <option value="R">Max: R</option>
        </select>
        <button class="btn btn-sm btn-sky" :disabled="tmdbTestBusy" @click="runTmdbPreview">
          {{ tmdbTestBusy ? 'Querying...' : 'Test Server-Side TMDB Discover' }}
        </button>
      </div>
      <div v-if="tmdbTestResults.length" style="display:flex;gap:8px;flex-wrap:wrap;margin-top:10px;">
        <span v-for="it in tmdbTestResults" :key="it.tmdbId" class="badge badge-indigo">
          {{ it.title }} ({{ it.year }}) ★ {{ it.rating.toFixed(1) }}
        </span>
      </div>
    </div>

    <div class="card accent-indigo">
      <div class="card-title">
        <span>Optional SteamGridDB API Key (Non-Steam 600×900 Covers &amp; Hero Banners)</span>
        <span class="badge" :class="sgdb.hasKey ? 'badge-emerald' : ''">{{ sgdb.hasKey ? `Configured (${sgdb.maskedKey})` : 'Not Set — Steam CDN & GOG Fallback Active' }}</span>
      </div>
      <div class="card-sub">
        Completely optional — adds crisp 600×900 vertical box art and wide hero banners from <code>steamgriddb.com</code> for DRM-Free, GOG, Epic, and custom games (stored locally in <code>metadata-config.json</code>, never included in git or portable zips).
      </div>
      <div class="btn-row" style="margin-top:8px;flex-wrap:wrap;">
        <input type="password" class="input" v-model="sgdbKeyInput" placeholder="Paste optional SteamGridDB v2 API key..." style="flex:1;min-width:240px;" @keydown.enter="saveSgdbKey" />
        <button class="btn btn-sm btn-emerald" :disabled="!sgdbKeyInput.trim()" @click="saveSgdbKey">Save Key</button>
        <button v-if="sgdb.hasKey" class="btn btn-sm btn-rose" @click="clearSgdbKey">Clear Key</button>
      </div>
      <div v-if="sgdb.hasKey" style="margin-top:10px;display:flex;gap:6px;flex-wrap:wrap;align-items:center;">
        <input type="text" class="input" v-model="sgdbTestQuery" placeholder="Game title (e.g. Hades)..." style="max-width:220px;" @keydown.enter="runSgdbPreview" />
        <button class="btn btn-sm btn-indigo" :disabled="sgdbTestBusy" @click="runSgdbPreview">
          {{ sgdbTestBusy ? 'Querying...' : 'Test SteamGridDB Artwork' }}
        </button>
        <span v-if="sgdbTestResult" class="badge badge-emerald">
          ✓ {{ sgdbTestResult.title }} (ID #{{ sgdbTestResult.sgdbGameId }}) • Grid: {{ sgdbTestResult.gridUrl ? 'Ready' : '—' }} • Hero: {{ sgdbTestResult.heroUrl ? 'Ready' : '—' }}
        </span>
      </div>
    </div>

    <div class="card accent-purple">
      <div class="card-title">
        <span>Optional IGDB / Twitch Developer Credentials (Deep Game Metadata &amp; Themes)</span>
        <span class="badge" :class="igdb.hasCredentials ? 'badge-emerald' : ''">
          {{ igdb.hasCredentials ? `Configured${igdb.maskedClientId ? ` (${igdb.maskedClientId})` : ''}` : 'Not Set — Steam & PCGW Fallback Active' }}
        </span>
      </div>
      <div class="card-sub">
        Completely optional — add a Twitch Developer <strong>IGDB Client ID</strong> &amp; <strong>Client Secret</strong> to unlock IGDB release dates, franchises, and cover/metadata enrichment for non-Steam &amp; retro games (stored locally only in <code>metadata-config.json</code>).
      </div>
      <div class="btn-row" style="margin-top:8px;flex-wrap:wrap;">
        <input type="text" class="input" v-model="igdbClientIdInput" placeholder="IGDB / Twitch Client ID..." style="flex:1;min-width:200px;" />
        <input type="password" class="input" v-model="igdbClientSecretInput" placeholder="IGDB / Twitch Client Secret..." style="flex:1;min-width:200px;" @keydown.enter="saveIgdbCredentials" />
        <button class="btn btn-sm btn-emerald" :disabled="!igdbClientIdInput.trim() || !igdbClientSecretInput.trim()" @click="saveIgdbCredentials">Save IGDB</button>
        <button v-if="igdb.hasCredentials" class="btn btn-sm btn-rose" @click="clearIgdbCredentials">Clear IGDB</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.meta-wrap { padding: 14px 22px; display: flex; flex-direction: column; gap: 12px; }
.meta-progress { margin: 10px 0; }
.meta-bar { height: 7px; border-radius: 999px; background: var(--bg-input); overflow: hidden; border: 1px solid var(--border); }
.meta-fill { height: 100%; background: var(--emerald); transition: width 0.25s ease; }
.meta-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 10px; margin-top: 10px; }
.meta-tile { background: var(--surface-row); border: 1px solid var(--border); border-radius: var(--radius-sm); padding: 9px 11px; }
.meta-tile-head { display: flex; justify-content: space-between; align-items: center; gap: 6px; margin-bottom: 5px; }
.meta-stat { font-size: 13px; font-weight: 700; color: var(--text-main); }
.meta-sub { font-size: 11px; color: var(--text-dim); margin-top: 2px; }
</style>
