<script setup>
import { ref, computed, onMounted } from 'vue';
import { store, api, notify, loadGames, switchTab, navigateToFeature } from '../stores/appStore';

const props = defineProps({ embedded: { type: Boolean, default: false } });
import EChartBox from '../components/EChartBox.vue';
import {
  describe, histogramWithKde, lorenzAndGini, shannonEntropy,
  pearsonR, spearmanRho, olsRegression, correlationMatrix,
  pca2D, kMeans, bayesianRating, fmtNum, CLUSTER_COLORS
} from '../utils/mlStats';

const scope = ref('all'); // all | installed | played | ach | coop
const corrMode = ref('spearman'); // pearson | spearman
const kClusters = ref(4);
const genreFilter = ref('all');
const tableSort = ref('hours'); // hours | efficiency | residual | bayes | achPct | mc
const tableLimit = ref(18);
const hydratingGaps = ref(false);

async function hydrateTelemetryGaps() {
  if (hydratingGaps.value) return;
  hydratingGaps.value = true;
  try {
    const r = await api('/api/metadata/hydrate-telemetry-gaps', { maxGames: 80 });
    await loadGames(true);
    notify(r?.message || 'Hydrated missing game metadata & Steam Community achievements!', false);
  } catch (e) {
    notify(e?.message || 'Telemetry hydration failed.', true);
  } finally {
    hydratingGaps.value = false;
  }
}

function formatAchCell(g) {
  if (!(g.achievementsTotal > 0)) return '–';
  const u = g.achievementsUnlocked || 0;
  const t = g.achievementsTotal;
  const rawPct = (100 * u) / t;
  const pctStr = u > 0 && rawPct < 1 ? rawPct.toFixed(1) : String(Math.round(rawPct));
  return `${pctStr}% (${u}/${t})`;
}

onMounted(() => {
  if (!store.games.length) loadGames(false);
});

const allGenres = computed(() => {
  const m = {};
  for (const g of store.games) {
    for (const gen of (g.genres || [])) m[gen] = (m[gen] || 0) + 1;
  }
  return Object.entries(m).sort((a, b) => b[1] - a[1]).slice(0, 22).map(([k]) => k);
});

const filtered = computed(() => {
  return store.games.filter(g => {
    if (scope.value === 'installed' && !g.isInstalled) return false;
    if (scope.value === 'played' && (g.playtimeHours || 0) <= 0) return false;
    if (scope.value === 'ach' && !(g.achievementsTotal > 0)) return false;
    if (scope.value === 'coop' && !g.isCoop) return false;
    if (genreFilter.value !== 'all' && !(g.genres || []).some(x => x === genreFilter.value)) return false;
    return true;
  });
});

function openGameById(id) {
  if (id) store.gameStudioId = id;
}

// --- CORE DESCRIPTIVE, CONCENTRATION & ENTROPY METRICS ---
const metrics = computed(() => {
  const list = filtered.value;
  const hours = list.map(g => g.playtimeHours || 0);
  const played = list.filter(g => (g.playtimeHours || 0) > 0);
  const playedHrs = played.map(g => g.playtimeHours);
  const installed = list.filter(g => g.isInstalled);
  const unplayedInstalledEst = installed
    .filter(g => (g.playtimeHours || 0) === 0 && (g.estHours || 0) > 0)
    .reduce((a, g) => a + g.estHours, 0);

  const mcVals = list.filter(g => g.metacriticScore > 0).map(g => g.metacriticScore);
  const stVals = list.filter(g => g.scorePct > 0).map(g => g.scorePct);
  const effVals = list.filter(g => g.playtimeHours > 0 && g.sizeGb >= 0.05).map(g => g.playtimeHours / g.sizeGb);

  const achTracked = list.filter(g => g.achievementsTotal > 0);
  const achUnlocked = achTracked.reduce((a, g) => a + (g.achievementsUnlocked || 0), 0);
  const achTotal = achTracked.reduce((a, g) => a + (g.achievementsTotal || 0), 0);
  const perfected = achTracked.filter(g => g.achievementsPct >= 100).length;

  const genreCounts = {};
  const genreHours = {};
  for (const g of list) {
    const gs = g.genres?.length ? g.genres : ['Untagged'];
    for (const gen of gs) {
      genreCounts[gen] = (genreCounts[gen] || 0) + 1;
      genreHours[gen] = (genreHours[gen] || 0) + (g.playtimeHours || 0);
    }
  }

  const mcSteamPairs = list.filter(g => g.metacriticScore > 0 && g.scorePct > 0);
  const rMS = pearsonR(mcSteamPairs.map(g => g.metacriticScore), mcSteamPairs.map(g => g.scorePct));
  const rhoMS = spearmanRho(mcSteamPairs.map(g => g.metacriticScore), mcSteamPairs.map(g => g.scorePct));

  const logHours = played.map(g => Math.log10(g.playtimeHours + 1));
  const logDesc = describe(logHours);

  return {
    n: list.length,
    totalHours: hours.reduce((a, b) => a + b, 0),
    playedCount: played.length,
    installedCount: installed.length,
    installedGb: installed.reduce((a, g) => a + (g.sizeGb || 0), 0),
    backlogDebtHrs: unplayedInstalledEst,
    hoursDesc: describe(playedHrs),
    logHoursDesc: logDesc,
    lorenz: lorenzAndGini(playedHrs),
    genreEntropyCount: shannonEntropy(genreCounts),
    genreEntropyHours: shannonEntropy(genreHours),
    mcDesc: describe(mcVals),
    stDesc: describe(stVals),
    effDesc: describe(effVals),
    achTrackedCount: achTracked.length,
    achUnlocked,
    achTotal,
    achOverallPct: achTotal ? (achUnlocked / achTotal) * 100 : 0,
    achAvgPct: achTracked.length ? achTracked.reduce((a, g) => a + (g.achievementsPct || 0), 0) / achTracked.length : 0,
    perfected,
    rMS,
    rhoMS
  };
});

// --- 1. DOTA 2 / OPENDOTA STYLE MULTI-AXIS RADAR ---
const radarOption = computed(() => {
  const list = filtered.value;
  if (!list.length) return {};
  const axes = [
    { name: 'Strategy', match: g => /strategy|grand|4x|tactics|turn-based|rts/i.test((g.genres || []).join(' ')) },
    { name: 'RPG & Story', match: g => /rpg|role-play|story|adventure|narrative/i.test((g.genres || []).join(' ')) },
    { name: 'Action/Soul', match: g => /action|souls|hack|fighting|shooter/i.test((g.genres || []).join(' ')) },
    { name: 'Puzzle/Logic', match: g => /puzzle|logic|programming|indie/i.test((g.genres || []).join(' ')) },
    { name: 'Co-Op', match: g => !!g.isCoop },
    { name: 'HDR/OLED Tech', match: g => g.hdrStatus && g.hdrStatus !== 'SDR' },
    { name: 'MC ≥85 Elite', match: g => (g.metacriticScore || 0) >= 85 },
    { name: 'Ach ≥50%', match: g => (g.achievementsTotal || 0) > 0 && (g.achievementsPct || 0) >= 50 }
  ];
  const nowSec = Date.now() / 1000;
  const recent = list.filter(g => g.lastPlayedTs > 0 && (nowSec - g.lastPlayedTs) <= 90 * 86400);
  const totH = Math.max(1, list.reduce((a, g) => a + (g.playtimeHours || 0), 0));
  const recH = Math.max(1, recent.reduce((a, g) => a + Math.max(1, g.playtimeHours || 1), 0));

  const pctCount = axes.map(ax => +(list.filter(ax.match).length / list.length * 100).toFixed(1));
  const pctHours = axes.map(ax => +(list.filter(ax.match).reduce((a, g) => a + (g.playtimeHours || 0), 0) / totH * 100).toFixed(1));
  const pctRecent = axes.map(ax => +(recent.length ? recent.filter(ax.match).reduce((a, g) => a + Math.max(1, g.playtimeHours || 1), 0) / recH * 100 : 0).toFixed(1));
  const maxVal = Math.max(30, ...pctCount, ...pctHours, ...pctRecent) * 1.08;

  return {
    tooltip: { trigger: 'item', backgroundColor: '#171a1d', borderColor: '#3f454c', textStyle: { color: '#eff0f1' } },
    legend: { bottom: 0, textStyle: { color: '#9aa4ad', fontSize: 11 } },
    radar: {
      indicator: axes.map(a => ({ name: a.name, max: Math.min(100, +maxVal.toFixed(0)) })),
      radius: '62%',
      center: ['50%', '46%'],
      splitArea: { areaStyle: { color: ['rgba(61,174,233,0.04)', 'rgba(27,30,32,0.3)'] } },
      axisLine: { lineStyle: { color: '#31363b' } },
      splitLine: { lineStyle: { color: '#31363b' } },
      axisName: { color: '#bdc3c7', fontSize: 11 }
    },
    series: [{
      type: 'radar',
      data: [
        { value: pctHours, name: 'Lifetime Hours %', lineStyle: { color: '#3daee9', width: 2 }, itemStyle: { color: '#3daee9' }, areaStyle: { color: 'rgba(61,174,233,0.18)' } },
        { value: pctCount, name: 'Library Count %', lineStyle: { color: '#9b59b6', width: 2 }, itemStyle: { color: '#9b59b6' }, areaStyle: { color: 'rgba(155,89,182,0.14)' } },
        { value: pctRecent, name: `Last 90d (n=${recent.length})`, lineStyle: { color: '#fdbc4b', width: 2, type: 'dashed' }, itemStyle: { color: '#fdbc4b' }, areaStyle: { color: 'rgba(253,188,75,0.10)' } }
      ]
    }]
  };
});

// --- 2. LORENZ CURVE & GINI ---
const lorenzOption = computed(() => {
  const lz = metrics.value.lorenz;
  return {
    tooltip: {
      trigger: 'axis',
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: params => {
        const pt = params.find(p => p.seriesName === 'Actual Playtime');
        if (!pt) return '';
        return `Bottom <b>${pt.data[0]}%</b> of played games<br/>hold <b>${pt.data[1]}%</b> of total hours<br/>Gini = <b>${lz.gini.toFixed(3)}</b>`;
      }
    },
    grid: { left: 48, right: 20, top: 28, bottom: 42 },
    xAxis: { name: 'Cum. % Games (sorted)', nameLocation: 'middle', nameGap: 25, type: 'value', min: 0, max: 100, splitLine: { lineStyle: { color: '#232629' } } },
    yAxis: { name: 'Cum. % Hours', type: 'value', min: 0, max: 100, splitLine: { lineStyle: { color: '#232629' } } },
    series: [
      { name: 'Equality Line', type: 'line', showSymbol: false, data: [[0, 0], [100, 100]], lineStyle: { color: '#7f8c8d', type: 'dashed', width: 1.5 } },
      { name: 'Actual Playtime', type: 'line', showSymbol: false, smooth: true, data: lz.points, lineStyle: { color: '#3daee9', width: 2.5 }, areaStyle: { color: 'rgba(61,174,233,0.16)' } }
    ]
  };
});

// --- 3. LOG-PLAYTIME HISTOGRAM + GAUSSIAN KDE ---
const histOption = computed(() => {
  const played = filtered.value.filter(g => (g.playtimeHours || 0) > 0).map(g => Math.log10(g.playtimeHours + 1));
  const h = histogramWithKde(played, 18);
  const lbls = h.labels.map(v => `${(Math.pow(10, v) - 1).toFixed(v < 1 ? 1 : 0)}h`);
  return {
    tooltip: { trigger: 'axis', backgroundColor: '#171a1d', borderColor: '#3f454c' },
    grid: { left: 45, right: 16, top: 28, bottom: 42 },
    xAxis: { type: 'category', data: lbls, axisLabel: { rotate: 28, fontSize: 10 }, name: 'Hours (log₁₀ bins)', nameLocation: 'middle', nameGap: 30 },
    yAxis: { type: 'value', name: 'Games', splitLine: { lineStyle: { color: '#232629' } } },
    series: [
      { name: 'Count', type: 'bar', data: h.counts, itemStyle: { color: 'rgba(39,174,96,0.65)', borderRadius: [4, 4, 0, 0] } },
      { name: 'Gaussian KDE', type: 'line', smooth: true, showSymbol: false, data: h.kde, lineStyle: { color: '#fdbc4b', width: 2.2 } }
    ]
  };
});

// --- 4. REAL 2D PCA + K-MEANS++ CLUSTERS ---
const pcaResult = computed(() => {
  const featNames = ['log₁₀(Hours+1)', 'Metacritic', 'Steam %', 'log₁₀(Votes+1)', 'Ach %', 'log₁₀(SizeGB+0.1)', 'ReleaseYear', 'Co-Op'];
  const items = filtered.value.filter(g => (g.playtimeHours || 0) > 0 || (g.metacriticScore || 0) > 0 || (g.scorePct || 0) > 0);
  if (items.length < 10) return { items: [], pca: { varExp: [0, 0], totalVarExp: 0, loadings1: [], loadings2: [], coords: [] }, km: { labels: [], silhouette: 0 } };
  const mcMed = metrics.value.mcDesc.median || 75;
  const stMed = metrics.value.stDesc.median || 80;
  const yrMed = 2018;
  const mat = items.map(g => [
    Math.log10((g.playtimeHours || 0) + 1),
    g.metacriticScore > 0 ? g.metacriticScore : mcMed,
    g.scorePct > 0 ? g.scorePct : stMed,
    Math.log10((g.voteCount || 0) + 1),
    g.achievementsTotal > 0 ? (g.achievementsPct || 0) : 0,
    Math.log10((g.sizeGb || 0) + 0.1),
    g.releaseYear > 1970 ? g.releaseYear : yrMed,
    g.isCoop ? 1 : 0
  ]);
  const pca = pca2D(mat, featNames);
  const km = kMeans(pca.Z, kClusters.value);
  return { items, pca, km };
});

const pcaOption = computed(() => {
  const { items, pca, km } = pcaResult.value;
  if (!items.length) return {};
  const seriesMap = Array.from({ length: kClusters.value }, (_, c) => ({
    name: `Cluster ${c + 1}`,
    type: 'scatter',
    symbolSize: d => Math.max(6, Math.min(24, 6 + Math.sqrt(d[2] || 0) * 1.1)),
    itemStyle: { color: CLUSTER_COLORS[c % CLUSTER_COLORS.length], opacity: 0.78 },
    data: []
  }));
  items.forEach((g, i) => {
    const c = km.labels[i] ?? 0;
    seriesMap[c].data.push({
      value: [+pca.coords[i][0].toFixed(3), +pca.coords[i][1].toFixed(3), g.playtimeHours || 0],
      gameId: g.id,
      name: g.name,
      mc: g.metacriticScore || 0,
      st: g.scorePct || 0,
      ach: g.achievementsPct || 0
    });
  });
  return {
    tooltip: {
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: p => `<b>${p.data.name}</b><br/>${p.seriesName} • ${fmtNum(p.data.value[2], 1)} hrs<br/>MC: ${p.data.mc || '–'} • Steam: ${p.data.st || '–'}% • Ach: ${p.data.ach || 0}%<br/>PC1=${p.data.value[0]} PC2=${p.data.value[1]}`
    },
    legend: { top: 0, textStyle: { color: '#9aa4ad', fontSize: 11 } },
    grid: { left: 50, right: 20, top: 56, bottom: 42 },
    xAxis: { name: `PC1 (${fmtNum(pca.varExp[0], 1)}%)`, nameLocation: 'middle', nameGap: 24, splitLine: { lineStyle: { color: '#232629' } } },
    yAxis: { name: `PC2 (${fmtNum(pca.varExp[1], 1)}%)`, nameGap: 14, splitLine: { lineStyle: { color: '#232629' } } },
    series: seriesMap
  };
});

// --- 5. METACRITIC vs STEAM REVIEW SCATTER + OLS REGRESSION ---
const mcSteamReg = computed(() => {
  const pts = filtered.value.filter(g => g.metacriticScore > 0 && g.scorePct > 0);
  const reg = olsRegression(pts.map(g => g.metacriticScore), pts.map(g => g.scorePct));
  return { pts, reg };
});

const mcSteamOption = computed(() => {
  const { pts, reg } = mcSteamReg.value;
  if (!pts.length) return {};
  const line = [[reg.minX, +(reg.intercept + reg.slope * reg.minX).toFixed(2)], [reg.maxX, +(reg.intercept + reg.slope * reg.maxX).toFixed(2)]];
  return {
    tooltip: {
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: p => {
        if (!p.data?.name) return `OLS: y = ${reg.slope.toFixed(2)}x + ${reg.intercept.toFixed(1)} (R²=${reg.r2.toFixed(3)})`;
        const z = reg.rse > 0 ? p.data.res / reg.rse : 0;
        return `<b>${p.data.name}</b><br/>MC: ${p.data.value[0]} • Steam: ${p.data.value[1]}%<br/>Residual: ${p.data.res >= 0 ? '+' : ''}${p.data.res.toFixed(1)} (z=${z.toFixed(2)})`;
      }
    },
    grid: { left: 46, right: 20, top: 28, bottom: 42 },
    xAxis: { name: 'Metacritic Metascore', nameLocation: 'middle', nameGap: 25, min: Math.max(20, Math.floor(reg.minX - 4)), max: 100, splitLine: { lineStyle: { color: '#232629' } } },
    yAxis: { name: 'Steam Review %', min: 20, max: 100, splitLine: { lineStyle: { color: '#232629' } } },
    series: [
      {
        name: 'Games',
        type: 'scatter',
        symbolSize: d => Math.max(6, Math.min(20, 6 + Math.log10((d[2] || 0) + 1) * 3.8)),
        data: pts.map((g, i) => {
          const res = reg.residuals.get(i) || 0;
          const color = res > reg.rse ? '#27ae60' : (res < -reg.rse ? '#da4453' : '#3daee9');
          return { value: [g.metacriticScore, g.scorePct, g.playtimeHours || 0], name: g.name, gameId: g.id, res, itemStyle: { color, opacity: 0.78 } };
        })
      },
      { name: 'OLS Fit', type: 'line', showSymbol: false, data: line, lineStyle: { color: '#fdbc4b', width: 2, type: 'dashed' } }
    ]
  };
});

// --- 6. PLAYTIME EFFICIENCY FRONTIER: log10(Hours) vs log10(Size GB) ---
const effOption = computed(() => {
  const pts = filtered.value.filter(g => g.playtimeHours > 0 && g.sizeGb >= 0.05);
  return {
    tooltip: {
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: p => `<b>${p.data.name}</b><br/>${fmtNum(p.data.hrs, 1)} hrs / ${fmtNum(p.data.gb, 2)} GB = <b>${fmtNum(p.data.hrs / p.data.gb, 1)} h/GB</b><br/>MC: ${p.data.mc || '–'} • ${p.data.hdr}`
    },
    grid: { left: 48, right: 20, top: 28, bottom: 42 },
    xAxis: { name: 'Size GB (log₁₀)', nameLocation: 'middle', nameGap: 25, splitLine: { lineStyle: { color: '#232629' } }, axisLabel: { formatter: v => `${Math.pow(10, v).toFixed(v < 0 ? 1 : 0)}` } },
    yAxis: { name: 'Hours (log₁₀)', splitLine: { lineStyle: { color: '#232629' } }, axisLabel: { formatter: v => `${Math.pow(10, v).toFixed(0)}h` } },
    series: [{
      type: 'scatter',
      symbolSize: d => Math.max(6, Math.min(18, (d[2] || 65) / 5.5)),
      data: pts.map(g => ({
        value: [+Math.log10(g.sizeGb).toFixed(3), +Math.log10(g.playtimeHours).toFixed(3), g.metacriticScore || 70],
        gameId: g.id, name: g.name, hrs: g.playtimeHours, gb: g.sizeGb, mc: g.metacriticScore, hdr: g.hdrStatus || 'SDR',
        itemStyle: { color: g.hdrStatus && g.hdrStatus !== 'SDR' ? '#fdbc4b' : (g.playtimeHours / g.sizeGb >= 5 ? '#27ae60' : '#3daee9'), opacity: 0.78 }
      }))
    }]
  };
});

// --- 7. FEATURE CORRELATION MATRIX (PEARSON r / SPEARMAN ρ) ---
const corrOption = computed(() => {
  const list = filtered.value;
  const cols = [
    { label: 'Hours', values: list.map(g => g.playtimeHours > 0 ? Math.log10(g.playtimeHours + 1) : NaN) },
    { label: 'Metacritic', values: list.map(g => g.metacriticScore > 0 ? g.metacriticScore : NaN) },
    { label: 'Steam %', values: list.map(g => g.scorePct > 0 ? g.scorePct : NaN) },
    { label: 'log(Votes)', values: list.map(g => g.voteCount > 0 ? Math.log10(g.voteCount) : NaN) },
    { label: 'Ach %', values: list.map(g => g.achievementsTotal > 0 ? g.achievementsPct : NaN) },
    { label: 'Size GB', values: list.map(g => g.sizeGb > 0 ? Math.log10(g.sizeGb + 0.1) : NaN) },
    { label: 'Year', values: list.map(g => g.releaseYear > 1970 ? g.releaseYear : NaN) },
    { label: 'Est Hrs', values: list.map(g => g.estHours > 0 ? Math.log10(g.estHours + 1) : NaN) }
  ];
  const cm = correlationMatrix(cols, corrMode.value);
  return {
    tooltip: {
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: p => {
        const i = cols.length - 1 - p.data[1], j = p.data[0];
        return `<b>${cm.labels[i]} × ${cm.labels[j]}</b><br/>${corrMode.value === 'spearman' ? 'Spearman ρ' : 'Pearson r'} = <b>${p.data[2].toFixed(2)}</b> (n=${cm.sampleSizes[i][j]})`;
      }
    },
    grid: { left: 72, right: 16, top: 16, bottom: 58 },
    xAxis: { type: 'category', data: cm.labels, axisLabel: { rotate: 28, fontSize: 10.5 } },
    yAxis: { type: 'category', data: cm.labels.slice().reverse(), axisLabel: { fontSize: 10.5 } },
    visualMap: { min: -1, max: 1, show: false, inRange: { color: ['#da4453', '#1b1e20', '#3daee9'] } },
    series: [{
      type: 'heatmap',
      data: cm.data,
      label: { show: true, color: '#eff0f1', fontSize: 10, formatter: p => p.data[2].toFixed(2) },
      itemStyle: { borderColor: '#141618', borderWidth: 1 }
    }]
  };
});

// --- 8. GENRE INTELLIGENCE BAR CHART ---
const genreOption = computed(() => {
  const m = {};
  for (const g of filtered.value) {
    for (const gen of (g.genres || ['Untagged'])) {
      if (!m[gen]) m[gen] = { hrs: 0, cnt: 0, mcSum: 0, mcCnt: 0 };
      m[gen].hrs += g.playtimeHours || 0;
      m[gen].cnt++;
      if (g.metacriticScore > 0) { m[gen].mcSum += g.metacriticScore; m[gen].mcCnt++; }
    }
  }
  const rows = Object.entries(m).sort((a, b) => b[1].hrs - a[1].hrs).slice(0, 14).reverse();
  return {
    tooltip: {
      trigger: 'axis', axisPointer: { type: 'shadow' },
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: ps => {
        const i = ps[0].dataIndex;
        const [gen, d] = rows[i];
        return `<b>${gen}</b><br/>Hours: <b>${fmtNum(d.hrs, 1)}h</b> • Games: ${d.cnt}<br/>Mean MC: ${d.mcCnt ? fmtNum(d.mcSum / d.mcCnt, 1) : '–'}`;
      }
    },
    grid: { left: 108, right: 24, top: 18, bottom: 30 },
    xAxis: { type: 'value', splitLine: { lineStyle: { color: '#232629' } }, name: 'Hours', nameLocation: 'end' },
    yAxis: { type: 'category', data: rows.map(([g]) => g), axisLabel: { fontSize: 11 } },
    series: [{
      name: 'Playtime Hours',
      type: 'bar',
      data: rows.map(([, d]) => +d.hrs.toFixed(1)),
      itemStyle: { color: '#3daee9', borderRadius: [0, 5, 5, 0] }
    }]
  };
});

// --- 9. ACHIEVEMENT MASTERY: HOURS vs ACH % ---
const achOption = computed(() => {
  const pts = filtered.value.filter(g => g.achievementsTotal > 0 && g.playtimeHours > 0);
  return {
    tooltip: {
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: p => `<b>${p.data.name}</b><br/>${fmtNum(p.data.value[0], 1)} hrs • <b>${p.data.value[1]}%</b> (${p.data.u}/${p.data.t})`
    },
    grid: { left: 46, right: 20, top: 24, bottom: 42 },
    xAxis: { name: 'Playtime Hours (capped 250h)', nameLocation: 'middle', nameGap: 25, max: 250, splitLine: { lineStyle: { color: '#232629' } } },
    yAxis: { name: 'Achievements %', min: 0, max: 100, splitLine: { lineStyle: { color: '#232629' } } },
    series: [{
      type: 'scatter',
      symbolSize: 8,
      data: pts.map(g => ({
        value: [+Math.min(250, g.playtimeHours).toFixed(1), g.achievementsPct || 0],
        gameId: g.id, name: g.name, u: g.achievementsUnlocked, t: g.achievementsTotal,
        itemStyle: { color: g.achievementsPct >= 100 ? '#fdbc4b' : (g.achievementsPct >= 50 ? '#27ae60' : '#9b59b6'), opacity: 0.78 }
      }))
    }]
  };
});

// --- 10. TEMPORAL RHYTHM HEATMAP (DAY-OF-WEEK x HOUR-OF-DAY FROM lastPlayedTs) ---
const rhythmOption = computed(() => {
  const days = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
  const grid = Array.from({ length: 7 }, () => new Array(24).fill(0));
  let totalTs = 0;
  for (const g of filtered.value) {
    if (!g.lastPlayedTs || g.lastPlayedTs <= 0) continue;
    const d = new Date(g.lastPlayedTs * 1000);
    grid[d.getDay()][d.getHours()]++;
    totalTs++;
  }
  const data = [];
  let maxV = 1;
  for (let day = 0; day < 7; day++) {
    for (let hr = 0; hr < 24; hr++) {
      data.push([hr, 6 - day, grid[day][hr]]);
      if (grid[day][hr] > maxV) maxV = grid[day][hr];
    }
  }
  return {
    tooltip: {
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: p => `<b>${days[6 - p.data[1]]} @ ${String(p.data[0]).padStart(2, '0')}:00</b><br/>Last-played sessions: <b>${p.data[2]}</b> (total n=${totalTs})`
    },
    grid: { left: 46, right: 16, top: 18, bottom: 32 },
    xAxis: { type: 'category', data: Array.from({ length: 24 }, (_, i) => `${i}`), axisLabel: { fontSize: 10 } },
    yAxis: { type: 'category', data: days.slice().reverse(), axisLabel: { fontSize: 10.5 } },
    visualMap: { min: 0, max: maxV, show: false, inRange: { color: ['#171a1d', '#2c4257', '#3daee9', '#fdbc4b'] } },
    series: [{ type: 'heatmap', data, itemStyle: { borderColor: '#141618', borderWidth: 1 } }]
  };
});

// --- 11. RELEASE YEAR TIMELINE (VOLUME + MEAN MC) ---
const eraOption = computed(() => {
  const m = {};
  for (const g of filtered.value) {
    if (!g.releaseYear || g.releaseYear < 1990) continue;
    const y = Math.min(2026, g.releaseYear);
    if (!m[y]) m[y] = { cnt: 0, mcSum: 0, mcCnt: 0 };
    m[y].cnt++;
    if (g.metacriticScore > 0) { m[y].mcSum += g.metacriticScore; m[y].mcCnt++; }
  }
  const years = Object.keys(m).sort();
  return {
    tooltip: { trigger: 'axis', backgroundColor: '#171a1d', borderColor: '#3f454c' },
    legend: { top: 0, textStyle: { color: '#9aa4ad', fontSize: 11 } },
    grid: { left: 44, right: 44, top: 30, bottom: 34 },
    xAxis: { type: 'category', data: years, axisLabel: { fontSize: 10, rotate: 28 } },
    yAxis: [
      { type: 'value', name: 'Games', splitLine: { lineStyle: { color: '#232629' } } },
      { type: 'value', name: 'Mean MC', min: 55, max: 100, splitLine: { show: false } }
    ],
    series: [
      { name: 'Library Count', type: 'bar', data: years.map(y => m[y].cnt), itemStyle: { color: 'rgba(155,89,182,0.62)', borderRadius: [3, 3, 0, 0] } },
      { name: 'Mean Metacritic', type: 'line', yAxisIndex: 1, smooth: true, data: years.map(y => m[y].mcCnt ? +(m[y].mcSum / m[y].mcCnt).toFixed(1) : null), lineStyle: { color: '#fdbc4b', width: 2 }, itemStyle: { color: '#fdbc4b' } }
    ]
  };
});

// --- 12. SOURCE / HDR / ENGINE DISTRIBUTION ---
const techOption = computed(() => {
  const counts = {};
  for (const g of filtered.value) {
    const key = g.hdrStatus && g.hdrStatus !== 'SDR' ? (g.hasRenoOrLuma ? 'RenoDX/Luma HDR' : 'Native HDR') : 'SDR';
    counts[key] = (counts[key] || 0) + 1;
  }
  const srcCounts = {};
  for (const g of filtered.value) srcCounts[g.source || 'Other'] = (srcCounts[g.source || 'Other'] || 0) + 1;
  return {
    tooltip: { trigger: 'item', backgroundColor: '#171a1d', borderColor: '#3f454c' },
    series: [
      { name: 'HDR Stack', type: 'pie', radius: ['0%', '42%'], label: { show: false }, data: Object.entries(counts).map(([name, value]) => ({ name, value })), color: ['#3daee9', '#fdbc4b', '#3f454c'] },
      { name: 'Store/Source', type: 'pie', radius: ['52%', '72%'], label: { color: '#bdc3c7', fontSize: 10.5 }, data: Object.entries(srcCounts).sort((a, b) => b[1] - a[1]).slice(0, 7).map(([name, value]) => ({ name, value })) }
    ]
  };
});

// --- LEADERBOARD / OUTLIERS TABLE ---
const leaderboard = computed(() => {
  const { pts, reg } = mcSteamReg.value;
  const resMap = new Map();
  pts.forEach((g, i) => resMap.set(g.id, reg.residuals.get(i) || 0));

  const steamVoted = filtered.value.filter(g => g.scorePct > 0 && g.voteCount > 0);
  const meanSt = steamVoted.length
    ? steamVoted.reduce((a, g) => a + g.scorePct, 0) / steamVoted.length
    : (metrics.value.stDesc.mean || 78);

  const rows = filtered.value.map(g => {
    const eff = g.playtimeHours > 0 && g.sizeGb >= 0.05 ? g.playtimeHours / g.sizeGb : 0;
    const res = resMap.get(g.id) ?? null;
    const bayes = bayesianRating(g.scorePct || 0, g.voteCount || 0, meanSt, 1500);
    return { g, eff, res, bayes };
  });

  rows.sort((a, b) => {
    if (tableSort.value === 'efficiency') return b.eff - a.eff;
    if (tableSort.value === 'residual') return Math.abs(b.res ?? 0) - Math.abs(a.res ?? 0);
    if (tableSort.value === 'bayes') return b.bayes - a.bayes;
    if (tableSort.value === 'achPct') return (b.g.achievementsPct || 0) - (a.g.achievementsPct || 0);
    if (tableSort.value === 'mc') return (b.g.metacriticScore || 0) - (a.g.metacriticScore || 0);
    return (b.g.playtimeHours || 0) - (a.g.playtimeHours || 0);
  });
  return tableLimit.value > 0 ? rows.slice(0, tableLimit.value) : rows;
});
</script>

<template>
  <section :class="props.embedded ? '' : 'view-pane'">
    <div class="section-header" :style="props.embedded ? 'margin-bottom:10px;' : ''">
      <div v-if="!props.embedded">
        <h1 class="section-title">Game Telemetry &amp; ML Analytics Lab</h1>
        <p class="section-desc">
          White-box statistical &amp; unsupervised ML diagnostics computed live from your real library &amp; achievement datasets — zero synthetic numbers.
        </p>
      </div>
      <div v-else style="font-size:12.5px;font-weight:700;color:var(--text-cyan);">
        Game Telemetry &amp; Unsupervised ML Lab (PCA, K-Means++, Lorenz &amp; OLS Residuals)
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <select class="select" v-model="scope">
          <option value="all">Scope: All Library ({{ store.games.length }})</option>
          <option value="installed">Installed Only</option>
          <option value="played">Played (&gt;0h)</option>
          <option value="ach">Achievements Tracked</option>
          <option value="coop">Co-Op Only</option>
        </select>
        <select class="select" v-model="genreFilter">
          <option value="all">All Genres</option>
          <option v-for="gn in allGenres" :key="gn" :value="gn">{{ gn }}</option>
        </select>
        <select class="select" v-model.number="kClusters" title="K-Means++ cluster count">
          <option :value="3">K-Means: k=3</option>
          <option :value="4">K-Means: k=4</option>
          <option :value="5">K-Means: k=5</option>
        </select>
        <button class="btn btn-sm btn-cyan" @click="corrMode = corrMode === 'spearman' ? 'pearson' : 'spearman'">
          Corr: {{ corrMode === 'spearman' ? 'Spearman ρ' : 'Pearson r' }}
        </button>
      </div>
    </div>

    <div v-if="!store.games.length" class="card accent-cyan" style="margin-bottom:14px;">
      <div class="card-title"><span>No Games Found Yet for Analytics</span></div>
      <div class="card-sub">This PC doesn't have scanned Steam/Playnite/local games yet. Open <strong>System, Setup &amp; Help → Companion &amp; Paths</strong> to point to your game folders, or click Rescan.</div>
      <div class="btn-row">
        <button class="btn btn-sm btn-cyan" @click="loadGames(true)">Rescan Games</button>
        <button class="btn btn-sm btn-purple" @click="switchTab('tab-system')">Open Machine Profile</button>
        <button class="btn btn-sm btn-emerald" @click="navigateToFeature({ tab: 'tab-games', subTab: 'discover' })">Discover Games</button>
      </div>
    </div>
    <div v-else-if="filtered.length < 10" class="card accent-purple" style="margin-bottom:14px;">
      <div style="font-size:12.5px;color:var(--text-gold);">Only {{ filtered.length }} game(s) match the current filter — PCA, K-Means++, and OLS regression require at least 10 items.</div>
    </div>

    <!-- 12 KPI SUMMARY TILES -->
    <div class="grid-4" style="margin-bottom:14px;">
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--cyan);">{{ metrics.totalHours.toLocaleString(undefined, { maximumFractionDigits: 0 }) }} h</div>
        <div class="stat-lbl">Total Hours • n={{ metrics.n }} ({{ metrics.playedCount }} played, {{ metrics.n ? fmtNum(metrics.playedCount / metrics.n * 100, 1) : 0 }}%)</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--gold);">G = {{ fmtNum(metrics.lorenz.gini, 3) }}</div>
        <div class="stat-lbl">Playtime Gini • Top 10% = {{ fmtNum(metrics.lorenz.topShares.p10, 1) }}% hrs • HHI={{ fmtNum(metrics.lorenz.hhi, 3) }}</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--emerald);">{{ fmtNum(metrics.hoursDesc.median, 1) }} h</div>
        <div class="stat-lbl">Median (IQR {{ fmtNum(metrics.hoursDesc.iqr, 1) }}h) • μ={{ fmtNum(metrics.hoursDesc.mean, 1) }}h • skew={{ fmtNum(metrics.hoursDesc.skew, 2) }}</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--purple);">H = {{ fmtNum(metrics.genreEntropyHours.bits, 2) }} b</div>
        <div class="stat-lbl">Genre Entropy (hrs) • Evenness={{ fmtNum(metrics.genreEntropyHours.evenness, 2) }} • {{ metrics.genreEntropyHours.categories }} genres</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--cyan);">{{ fmtNum(metrics.achOverallPct, 1) }}%</div>
        <div class="stat-lbl">Ach Unlocked ({{ metrics.achUnlocked }}/{{ metrics.achTotal }}) • {{ metrics.perfected }} Perfected 100%</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--amber);">ρ = {{ fmtNum(metrics.rhoMS.rho, 2) }}</div>
        <div class="stat-lbl">MC vs Steam • r={{ fmtNum(metrics.rMS.r, 2) }} • R²={{ fmtNum(mcSteamReg.reg.r2, 2) }} (n={{ metrics.rhoMS.n }})</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--emerald);">{{ fmtNum(metrics.effDesc.median, 2) }} h/GB</div>
        <div class="stat-lbl">Median Storage Value • p95={{ fmtNum(metrics.effDesc.p95, 1) }} h/GB • {{ fmtNum(metrics.installedGb, 0) }} GB Installed</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--gold);">{{ metrics.backlogDebtHrs.toLocaleString(undefined, { maximumFractionDigits: 0 }) }} h</div>
        <div class="stat-lbl">Installed Unplayed Backlog Debt • MC μ={{ fmtNum(metrics.mcDesc.mean, 1) }} (n={{ metrics.mcDesc.n }})</div>
      </div>
    </div>

    <!-- ROW 1: RADAR + LORENZ + LOG-HISTOGRAM -->
    <div class="grid-3" style="margin-bottom:14px;">
      <div class="card accent-cyan">
        <div class="card-title"><span>8-Axis Player DNA Radar</span><span class="badge-pill">Hours vs Count vs 90d</span></div>
        <EChartBox :option="radarOption" height="295px" />
      </div>
      <div class="card accent-gold">
        <div class="card-title"><span>Lorenz Curve &amp; Gini</span><span class="badge-pill">Top 1%={{ fmtNum(metrics.lorenz.topShares.p1, 1) }}%</span></div>
        <EChartBox :option="lorenzOption" height="295px" />
      </div>
      <div class="card accent-emerald">
        <div class="card-title"><span>Playtime Dist + KDE</span><span class="badge-pill">log₁₀(h+1) • κ={{ fmtNum(metrics.logHoursDesc.kurt, 2) }}</span></div>
        <EChartBox :option="histOption" height="295px" />
      </div>
    </div>

    <!-- ROW 2: PCA + K-MEANS & LOADINGS -->
    <div class="grid-2" style="grid-template-columns:2fr 1fr;gap:14px;margin-bottom:14px;">
      <div class="card accent-purple">
        <div class="card-title">
          <span>2D PCA Latent Space + K-Means++ (k={{ kClusters }})</span>
          <span class="badge-pill">Explained Var: {{ fmtNum(pcaResult.pca.totalVarExp, 1) }}% • Silhouette={{ fmtNum(pcaResult.km.silhouette, 3) }}</span>
        </div>
        <EChartBox :option="pcaOption" height="330px" @pointClick="p => openGameById(p.data?.gameId)" />
      </div>
      <div class="card accent-purple">
        <div class="card-title"><span>PCA Eigenvector Loadings</span><span class="badge-pill">Click dot → Studio</span></div>
        <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;">PC1 ({{ fmtNum(pcaResult.pca.varExp[0], 1) }}% var) top contributors:</div>
        <div v-for="ld in pcaResult.pca.loadings1.slice(0, 5)" :key="'p1'+ld.name" class="ld-row">
          <span>{{ ld.name }}</span>
          <div class="ld-bar"><div :style="{ width: Math.min(100, Math.abs(ld.val) * 140) + '%', background: ld.val >= 0 ? 'var(--cyan)' : 'var(--rose)' }"></div></div>
          <code>{{ ld.val >= 0 ? '+' : '' }}{{ fmtNum(ld.val, 2) }}</code>
        </div>
        <div style="font-size:11.5px;color:var(--text-muted);margin:12px 0 8px;">PC2 ({{ fmtNum(pcaResult.pca.varExp[1], 1) }}% var) top contributors:</div>
        <div v-for="ld in pcaResult.pca.loadings2.slice(0, 5)" :key="'p2'+ld.name" class="ld-row">
          <span>{{ ld.name }}</span>
          <div class="ld-bar"><div :style="{ width: Math.min(100, Math.abs(ld.val) * 140) + '%', background: ld.val >= 0 ? 'var(--gold)' : 'var(--purple)' }"></div></div>
          <code>{{ ld.val >= 0 ? '+' : '' }}{{ fmtNum(ld.val, 2) }}</code>
        </div>
      </div>
    </div>

    <!-- ROW 3: OLS SCATTER + EFFICIENCY FRONTIER -->
    <div class="grid-2" style="gap:14px;margin-bottom:14px;">
      <div class="card accent-cyan">
        <div class="card-title">
          <span>Metacritic vs Steam Review % + OLS Fit</span>
          <span class="badge-pill">R²={{ fmtNum(mcSteamReg.reg.r2, 3) }} • RSE={{ fmtNum(mcSteamReg.reg.rse, 1) }}</span>
        </div>
        <EChartBox :option="mcSteamOption" height="310px" @pointClick="p => openGameById(p.data?.gameId)" />
      </div>
      <div class="card accent-emerald">
        <div class="card-title">
          <span>Storage Efficiency Frontier (Hours vs Size GB)</span>
          <span class="badge-pill">Gold = HDR • Green ≥5 h/GB</span>
        </div>
        <EChartBox :option="effOption" height="310px" @pointClick="p => openGameById(p.data?.gameId)" />
      </div>
    </div>

    <!-- ROW 4: CORRELATION MATRIX + GENRE HOURS + ACHIEVEMENTS -->
    <div class="grid-3" style="margin-bottom:14px;">
      <div class="card accent-purple">
        <div class="card-title"><span>Feature Correlation Matrix</span><span class="badge-pill">{{ corrMode === 'spearman' ? 'Spearman ρ' : 'Pearson r' }}</span></div>
        <EChartBox :option="corrOption" height="315px" />
      </div>
      <div class="card accent-purple">
        <div class="card-title"><span>Top Genres by Playtime</span><span class="badge-pill">Click filters chart</span></div>
        <EChartBox :option="genreOption" height="315px" @pointClick="p => { if (p.name) genreFilter = genreFilter === p.name ? 'all' : p.name; }" />
      </div>
      <div class="card accent-purple">
        <div class="card-title"><span>Achievement Mastery Curve</span><span class="badge-pill">Gold = 100%</span></div>
        <EChartBox :option="achOption" height="315px" @pointClick="p => openGameById(p.data?.gameId)" />
      </div>
    </div>

    <!-- ROW 5: TEMPORAL RHYTHM + ERA TIMELINE + TECH/SOURCE -->
    <div class="grid-3" style="margin-bottom:14px;">
      <div class="card accent-gold">
        <div class="card-title"><span>Last-Played Rhythm (Day × Hour)</span><span class="badge-pill">Local TZ</span></div>
        <EChartBox :option="rhythmOption" height="270px" />
      </div>
      <div class="card accent-purple">
        <div class="card-title"><span>Release Era &amp; Mean Metacritic</span><span class="badge-pill">1990–2026</span></div>
        <EChartBox :option="eraOption" height="270px" />
      </div>
      <div class="card accent-purple">
        <div class="card-title"><span>HDR Stack &amp; Store Sources</span><span class="badge-pill">Inner=HDR • Outer=Store</span></div>
        <EChartBox :option="techOption" height="270px" />
      </div>
    </div>

    <!-- LEADERBOARD & REGRESSION OUTLIERS TABLE -->
    <div class="card accent-purple">
      <div class="card-title">
        <span>Deep Telemetry Leaderboard &amp; OLS Residual Outliers</span>
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-emerald" :disabled="hydratingGaps" @click="hydrateTelemetryGaps" title="Fetch missing store sizes, Metacritic scores, geo-blocked metadata &amp; Steam Community achievements">
            {{ hydratingGaps ? 'Hydrating…' : 'Hydrate Missing Telemetry' }}
          </button>
          <select class="select" v-model.number="tableLimit">
            <option :value="18">Rows: Top 18</option>
            <option :value="50">Rows: Top 50</option>
            <option :value="100">Rows: Top 100</option>
            <option :value="0">Rows: All ({{ filtered.length }})</option>
          </select>
          <select class="select" v-model="tableSort">
            <option value="hours">Sort: Lifetime Hours</option>
            <option value="efficiency">Sort: Hours / GB Value</option>
            <option value="residual">Sort: |MC vs Steam Residual|</option>
            <option value="bayes">Sort: Bayesian Weighted Steam%</option>
            <option value="achPct">Sort: Achievement %</option>
            <option value="mc">Sort: Metacritic</option>
          </select>
        </div>
      </div>
      <div style="overflow-x:auto;">
        <table class="data-table">
          <thead>
            <tr>
              <th>#</th><th>Game</th><th>Genre</th><th>Hours</th><th>Size</th><th>h/GB</th><th>MC</th><th>Steam %</th><th>Bayes%</th><th>Residual</th><th>Ach %</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="(r, idx) in leaderboard" :key="r.g.id" style="cursor:pointer;" @click="openGameById(r.g.id)">
              <td>{{ idx + 1 }}</td>
              <td><strong>{{ r.g.name }}</strong></td>
              <td style="color:var(--text-muted);font-size:11.5px;">{{ (r.g.genres || []).slice(0, 2).join(', ') || '–' }}</td>
              <td style="color:var(--cyan);font-weight:700;">{{ fmtNum(r.g.playtimeHours || 0, 1) }}</td>
              <td :title="r.g.sizeIsEstimate ? 'Official store storage requirement (currently uninstalled)' : (r.g.sizeSource === 'disk_sibling' ? 'Measured disk size from local installed edition' : 'Measured size on disk')">
                {{ r.g.sizeGb > 0 ? (r.g.sizeIsEstimate ? '~' : '') + fmtNum(r.g.sizeGb, 1) + 'G' : '–' }}
              </td>
              <td style="color:var(--emerald);">{{ r.eff > 0 ? fmtNum(r.eff, 2) : '–' }}</td>
              <td :title="r.g.metacriticProvisional ? 'Provisional mean of official Metacritic PC critic reviews (<4 reviews)' : 'Official Metacritic Metascore'">
                {{ r.g.metacriticScore ? (r.g.metacriticScore + (r.g.metacriticProvisional ? '*' : '')) : '–' }}
              </td>
              <td :title="r.g.scorePct && !(r.g.voteCount > 0) ? 'Non-Steam community score (0 Steam review votes; excluded from Steam Bayesian shrinkage)' : (r.g.voteCount > 0 ? `${r.g.voteCount.toLocaleString()} Steam user reviews` : '')">
                {{ r.g.scorePct ? (r.g.scorePct + '%' + (r.g.voteCount > 0 ? '' : '*')) : '–' }}
              </td>
              <td style="color:var(--gold);">{{ r.bayes > 0 ? fmtNum(r.bayes, 1) + '%' : '–' }}</td>
              <td :style="{ color: r.res === null ? 'var(--text-dim)' : (r.res >= 0 ? 'var(--emerald)' : 'var(--rose)') }">
                {{ r.res === null ? '–' : ((r.res >= 0 ? '+' : '') + fmtNum(r.res, 1)) }}
              </td>
              <td :title="r.g.achievementsSource ? `Source: ${r.g.achievementsSource}` : ''">{{ formatAchCell(r.g) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  </section>
</template>

<style scoped>
.badge-pill {
  font-size: 11px;
  font-weight: 600;
  color: var(--text-purple);
  background: var(--purple-dim);
  border: 1px solid color-mix(in srgb, var(--purple) 38%, transparent);
  border-radius: 99px;
  padding: 2px 9px;
}
.ld-row {
  display: grid;
  grid-template-columns: 110px 1fr 48px;
  align-items: center;
  gap: 8px;
  font-size: 11.5px;
  margin-bottom: 6px;
}
.ld-bar {
  height: 7px;
  background: var(--bg-input);
  border-radius: 4px;
  overflow: hidden;
}
.ld-bar > div { height: 100%; border-radius: 4px; }
</style>
