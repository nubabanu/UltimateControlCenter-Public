<script setup>
import { ref, computed, watch, defineAsyncComponent, onMounted } from 'vue';
import {
  store, api, notify, loadBrainDashboard, loadGames, loadFilms,
  quickAutoTuneAndLaunch, installOwnedGame, switchTab, navigateToFeature
} from '../stores/appStore';
import { setViewPref, useViewPref } from '../utils/viewPrefs';
import MetacriticBadge from '../components/MetacriticBadge.vue';
import WatchedDiaryPanel from '../components/WatchedDiaryPanel.vue';
import BreezeIcon from '../components/BreezeIcon.vue';

const GameAnalyticsView = defineAsyncComponent(() => import('./GameAnalyticsView.vue'));
const FilmAnalyticsView = defineAsyncComponent(() => import('./FilmAnalyticsView.vue'));

const brainSubTab = useViewPref('brain', 'subTab', 'overview'); // overview | diary | games | films
if (brainSubTab.value === 'cleanup') brainSubTab.value = 'overview';

watch(() => store.pendingNav, (nav) => {
  if (!nav || nav.tab !== 'tab-brain') return;
  if (nav.subTab && nav.subTab !== 'cleanup') brainSubTab.value = nav.subTab;
  store.pendingNav = null;
}, { immediate: true });

const WEIGHT_META = [
  ['metacriticScoreWeight', 'Official Metacritic Metascore Weight (Games & Films)'],
  ['strategyAndTactics', 'Grand Strategy & Tactics Pillar'],
  ['groundedRpgAndOpenWorld', 'Story-Rich & Historical RPG Pillar'],
  ['cerebralPuzzleAndLogic', 'Cerebral Logic & Puzzle Pillar'],
  ['soulslikeAndPrecisionAction', 'Soulslike & Precision Action Pillar'],
  ['coupleCoopSynergy', '2-Player Co-Op Boost'],
  ['oledHdrAndHighRefresh', 'OLED HDR & High-Refresh Boost'],
  ['gameCriticScoreWeight', 'Steam Community Review Score Weight'],
  ['auteurAndCriterion35mm', 'Pre-2000 Auteur & Classic Cinema Pillar'],
  ['crimeThrillerAndMystery', 'Crime, Mystery & Thriller Cinema Pillar'],
  ['sciFiAndMindBending', 'Mind-Bending Sci-Fi Cinema Pillar'],
  ['coupleDateNightWarmth', 'Movie-Night Accessibility Boost'],
  ['filmImdbScoreWeight', 'Official IMDb Rating & Vote Confidence Weight'],
  ['uhd4kAndHdrMaster', '4K UHD & Dolby Vision Mastering Boost'],
  ['classicalChoralAndOrchestral', 'Classical & Choral Symphonies Pillar'],
  ['worldFolkAnatolianAndDach', 'Global & Folk/Indie Pillar'],
  ['epicGameAndFilmSoundtracks', 'Game & Film Soundtracks Pillar'],
  ['audiophileReferenceJazz', 'Audiophile Reference Jazz Pillar']
];

const totalTrackedHours = computed(() =>
  Math.round((store.games || []).reduce((acc, g) => acc + (g.playtimeHours || 0), 0))
);

const householdProf = computed(() => store.customization?.state?.profile || {
  householdMode: 'couple',
  primaryUserName: 'Player 1',
  partnerUserName: 'Partner'
});
const isSoloMode = computed(() => householdProf.value.householdMode === 'solo');
const p1Name = computed(() => householdProf.value.primaryUserName || 'Player 1');
const p2Name = computed(() => householdProf.value.partnerUserName || 'Partner');

const coupleStats = ref(null);

async function loadCoupleStats() {
  try {
    const r = await api('/api/couple/stats');
    if (r?.ok) coupleStats.value = r;
  } catch {}
}

onMounted(() => {
  loadBrainDashboard();
  loadCoupleStats();
});

async function saveWeights(resetLearned = false) {
  if (!store.brainData?.weights) return;
  const payload = { ...store.brainData.weights };
  if (resetLearned) payload.learnedGenreBoosts = {};
  const r = await api('/api/intelligence/weights', payload);
  notify(r.message, !r.ok);
  await loadGames(true);
  await loadFilms(false, false);
  await loadBrainDashboard();
}
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Insights, Taste DNA &amp; Deep ML Analytics</h1>
        <p class="section-desc">
          Zero black boxes: inspect your {{ (store.brainData?.summary?.lifetimeSteamHours ?? totalTrackedHours).toLocaleString() }}+ hr gaming/cinema/music profile, Couple Watched Diary, configurable White-Box recommendation weights, and Game &amp; Film ML dashboards.
        </p>
      </div>
      <div class="btn-row">
        <button class="btn btn-purple" :class="brainSubTab === 'overview' ? 'tab-active' : 'tab-idle'" @click="brainSubTab = 'overview'">Taste &amp; DNA</button>
        <button class="btn btn-pink" :class="brainSubTab === 'diary' ? 'tab-active' : 'tab-idle'" @click="brainSubTab = 'diary'">Watched Diary (Films + TV)</button>
        <button class="btn btn-cyan" :class="brainSubTab === 'games' ? 'tab-active' : 'tab-idle'" @click="brainSubTab = 'games'">Game Analytics (ML)</button>
        <button class="btn btn-gold" :class="brainSubTab === 'films' ? 'tab-active' : 'tab-idle'" @click="brainSubTab = 'films'">Film Analytics (ML)</button>
        <button class="btn btn-amber" @click="switchTab('tab-cleanup')">Data Cleanup →</button>
        <button class="btn btn-emerald" @click="navigateToFeature({ tab: 'tab-games', subTab: 'discover' })">Discover</button>
        <button v-if="brainSubTab === 'overview'" class="btn btn-purple" @click="loadBrainDashboard"><BreezeIcon name="refresh" :size="11" /> Refresh</button>
      </div>
    </div>

    <WatchedDiaryPanel v-if="brainSubTab === 'diary'" />
    <GameAnalyticsView v-else-if="brainSubTab === 'games'" :embedded="true" />
    <FilmAnalyticsView v-else-if="brainSubTab === 'films'" :embedded="true" />
    <template v-else-if="store.brainData">
      <!-- Top Stats Tiles (Single Source of Truth: no conflicting partial cleanup numbers!) -->
      <div class="grid-4">
        <div class="stat-tile">
          <div class="stat-num" style="color:var(--cyan);">{{ store.brainData.summary.lifetimeSteamHours.toLocaleString() }} hrs</div>
          <div class="stat-lbl">
            {{ store.brainData.summary.totalOwnedGamesCount || store.games.length }} Owned Games • {{ store.brainData.summary.installedGamesCount }} Installed ({{ store.brainData.summary.installedGamesGb }} GB)
          </div>
        </div>
        <div class="stat-tile">
          <div class="stat-num" style="color:var(--gold);">{{ store.brainData.summary.totalFilmsCount }} Films</div>
          <div class="stat-lbl">{{ store.brainData.summary.totalFilmsGb }} GB Vault • {{ store.brainData.summary.watchedFilmsCount }} Marked Watched ✓</div>
        </div>
        <div class="stat-tile">
          <div class="stat-num" style="color:var(--emerald);">{{ store.brainData.summary.finishedGamesCount }} Finished</div>
          <div class="stat-lbl">{{ store.brainData.summary.inProgressGamesCount }} Games In Progress • Tracked in Quick &amp; Continue</div>
        </div>
        <div class="stat-tile">
          <div class="stat-num" style="color:var(--indigo);">{{ store.musicOverview?.ostLibrary?.albumCount ?? 0 }} OSTs</div>
          <div class="stat-lbl">{{ store.universalMusicLibrary?.tracks?.length || 0 }} Offline Songs • {{ coupleStats?.ratedCount || 0 }} Diary Ratings</div>
        </div>
      </div>

      <!-- ADAPTIVE HOUSEHOLD FILM & TV DIARY STATS (SOLO OR PARTNER SCORES + AUTO-RESUMES) -->
      <div v-if="coupleStats" class="card accent-pink" style="margin-bottom:16px;">
        <div class="card-title">
          <span>{{ isSoloMode ? `${p1Name}'s Film & TV Diary Stats (+ Auto-Resumes)` : `Shared Film & TV Diary Stats (${p2Name} vs. ${p1Name} Scores + Auto-Resumes)` }}</span>
          <div class="btn-row">
            <button class="btn btn-sm btn-pink" @click="brainSubTab = 'diary'">Open Full Watched Diary</button>
            <button class="btn btn-sm btn-pink" @click="loadCoupleStats" title="Refresh Live Data"><BreezeIcon name="refresh" :size="12" /></button>
          </div>
        </div>
        <div class="grid-4" style="margin-bottom:10px;">
          <div class="stat-tile">
            <div class="stat-num" style="color:var(--emerald);">{{ coupleStats.filmsFinished }} / {{ coupleStats.filmsInProgress }}</div>
            <div class="stat-lbl">Films Finished / In Progress</div>
          </div>
          <div class="stat-tile">
            <div class="stat-num" style="color:var(--cyan);">{{ coupleStats.tvFinished }} / {{ coupleStats.tvInProgress }}</div>
            <div class="stat-lbl">TV Finished / In Progress ({{ coupleStats.tvEpisodesWatched }} eps)</div>
          </div>
          <div class="stat-tile">
            <div class="stat-num" style="color:var(--pink);">{{ isSoloMode ? (coupleStats.husbandAvg || coupleStats.wifeAvg || '—') : `${coupleStats.wifeAvg || '—'} vs ${coupleStats.husbandAvg || '—'}` }}</div>
            <div class="stat-lbl">{{ isSoloMode ? `${p1Name} Avg Score (${coupleStats.ratedCount} rated)` : `${p2Name} Avg vs ${p1Name} Avg (${coupleStats.ratedCount} rated)` }}</div>
          </div>
          <div class="stat-tile">
            <div class="stat-num" style="color:var(--gold);">{{ !isSoloMode && coupleStats.agreementPct ? coupleStats.agreementPct + '%' : `${coupleStats.mpcAutoResumes} paused` }}</div>
            <div class="stat-lbl">{{ !isSoloMode && coupleStats.agreementPct ? `Taste Agreement • ${coupleStats.mpcAutoResumes} Resumes` : 'Saved Media Resume Timestamps' }}</div>
          </div>
        </div>
        <div v-if="coupleStats.topCouplePicks?.length" style="display:flex;gap:8px;flex-wrap:wrap;">
          <span v-for="(tp, idx) in coupleStats.topCouplePicks" :key="idx" class="badge badge-pink" :title="tp.notes || ''">
            {{ tp.kind === 'TV' ? '[TV]' : '[Film]' }} {{ tp.title }} — <strong>{{ tp.coupleScore }}/10</strong><template v-if="!isSoloMode"> ({{ p2Name[0] || 'P2' }} {{ tp.wifeScore || '-' }} / {{ p1Name[0] || 'P1' }} {{ tp.husbandScore || '-' }})</template>
          </span>
        </div>
      </div>

      <div class="grid-2">
        <div class="card accent-cyan">
          <div class="card-title"><span>Your Measured Gaming, Cinema &amp; Music DNA</span></div>
          <div style="margin-bottom:12px;">
            <div v-for="(p, i) in (store.brainData.dna.pillars || [])" :key="i" style="padding:7px 0;border-bottom:1px solid var(--border-subtle);">
              <div style="font-weight:700;font-size:13px;"><span class="badge badge-cyan" style="margin-right:6px;">{{ p.domain }}</span>{{ p.title }}</div>
              <div style="font-size:11.5px;color:var(--text-muted);margin-top:2px;">{{ p.detail }}</div>
            </div>
          </div>
          <div style="font-size:12px;color:var(--text-muted);">
            <strong style="color: var(--text-main);">Cinema Era Distribution:</strong>
            <span v-for="d in (store.brainData.dna.filmDecades || [])" :key="d.decade" class="badge badge-gold" style="margin:2px;">
              {{ d.decade }}: {{ d.count }}
            </span>
          </div>
        </div>

        <div class="card accent-purple">
          <div class="card-title">
            <span>Configurable White-Box Recommendation Weights (Metacritic + IMDb + DNA)</span>
            <button class="btn btn-sm btn-emerald" @click="saveWeights(false)">Save Weights Live</button>
          </div>
          <div class="card-sub">Adjust how strongly each pillar influences Smart Match % across all libraries and Cloud Discovery:</div>
          <div style="max-height:295px;overflow-y:auto;padding-right:6px;">
            <div v-for="[key, label] in WEIGHT_META" :key="key" class="slider-group">
              <div class="slider-head">
                <span>{{ label }}</span>
                <span>{{ store.brainData.weights[key] ?? 85 }}%</span>
              </div>
              <input type="range" style="width:100%;" min="0" max="100" step="2" v-model.number="store.brainData.weights[key]" />
            </div>
          </div>
          <div style="margin-top:10px;font-size:11.5px;color:var(--text-muted);">
            <template v-if="Object.keys(store.brainData.weights.learnedGenreBoosts || {}).length">
              <strong style="color:var(--text-purple);">Learned From Your Like/Dislike Ratings:</strong>
              <span v-for="(val, k) in store.brainData.weights.learnedGenreBoosts" :key="k" class="badge badge-purple" style="margin:2px;">
                {{ k }}: {{ val > 0 ? '+' : '' }}{{ val }}
              </span>
              <button class="btn btn-sm btn-amber" style="padding:2px 7px;margin-left:6px;" @click="saveWeights(true)">Reset Learned</button>
            </template>
            <template v-else>
              Rate any game or film with Love, Like, or Dislike — learned genre boosts appear here transparently!
            </template>
          </div>
        </div>
      </div>

      <!-- Highest-Match Unplayed Gems + Clean Bridge Links to Quick & Continue & Data Cleanup -->
      <div class="grid-2">
        <div class="card accent-gold">
          <div class="card-title"><span>Highest-Match Unplayed Gems In Your Owned Library</span></div>
          <div class="card-sub">Ranked transparently by Metacritic + Community Acclaim + Taste DNA:</div>
          <div style="max-height:310px;overflow-y:auto;">
            <div v-for="g in (store.brainData.topUnplayedGems || [])" :key="g.id" class="setting-row" style="padding:7px 2px;">
              <div>
                <strong>{{ g.name }}</strong>
                <span class="score-pill score-match" style="margin-left:5px;">{{ g.matchPct }}%</span>
                <MetacriticBadge v-if="g.metacriticScore" :score="g.metacriticScore" :url="g.metacriticUrl" style="margin-left:5px;" />
                <span v-if="g.isInstalled === false" class="badge badge-purple" style="margin-left:4px;">{{ g.source }}</span>
                <span v-if="g.scorePct > 0" class="score-pill score-steam" style="margin-left:4px;">{{ g.scorePct }}%</span>
                <div class="setting-hint">{{ (g.matchReasons || []).slice(0, 2).join(' • ') }}</div>
              </div>
              <button v-if="g.isInstalled !== false" class="btn btn-sm btn-emerald" @click="quickAutoTuneAndLaunch('game', g)">Start</button>
              <button v-else class="btn btn-sm btn-emerald" @click="installOwnedGame(g)">Install</button>
            </div>
          </div>
        </div>

        <div style="display:flex;flex-direction:column;gap:14px;">
          <div class="card accent-emerald" style="margin-bottom:0;">
            <div class="card-title">
              <span>In-Progress Entertainment &amp; Next Up</span>
              <span class="badge badge-emerald">Single Source of Truth</span>
            </div>
            <div class="card-sub">
              All active &amp; recently played <strong>Games</strong>, <strong>Movies</strong>, <strong>TV Series</strong>, and <strong>Music</strong> live together in <strong>Quick &amp; Continue</strong> (This Month / Last 30 Days / All In-Progress).
            </div>
            <button class="btn btn-emerald" @click="switchTab('tab-quick')">Open Quick &amp; Continue →</button>
          </div>

          <div class="card accent-amber" style="margin-bottom:0;">
            <div class="card-title">
              <span>Duplicates, Unused Space &amp; System Temp</span>
              <span class="badge badge-amber">100% Recycle Bin Safe</span>
            </div>
            <div class="card-sub">
              Manage duplicate Movies, TV episodes, Music/OSTs, installed-twice Games, Downloads leftovers, 3-Gate dormant games, and <code>%TEMP%</code> / Recycle Bins in one dedicated hub.
            </div>
            <button class="btn btn-amber" @click="switchTab('tab-cleanup')">Open Data Cleanup →</button>
          </div>
        </div>
      </div>
    </template>
  </section>
</template>
