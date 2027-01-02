<script setup>
import { ref, computed, onMounted } from 'vue';
import { store, loadFilms, switchTab } from '../stores/appStore';
import { setViewPref } from '../utils/viewPrefs';

const props = defineProps({ embedded: { type: Boolean, default: false } });
import EChartBox from '../components/EChartBox.vue';
import {
  describe, histogramWithKde, lorenzAndGini, shannonEntropy,
  pearsonR, spearmanRho, olsRegression, correlationMatrix,
  pca2D, kMeans, bayesianRating, fmtNum, CLUSTER_COLORS
} from '../utils/mlStats';

const scope = ref('all'); // all | active | 4khdr | archival | scored | nosub
const eraFilter = ref('all'); // all | pre1980 | 1980s | 2000s | 2015p
const corrMode = ref('spearman');
const kClusters = ref(4);
const genreFilter = ref('all');
const tableSort = ref('bayes'); // bayes | residual | upgrade | sizeGb | runtime | year

onMounted(() => {
  if (!store.films.length) loadFilms(false, false);
});

const allGenres = computed(() => {
  const m = {};
  for (const f of store.films) for (const g of (f.genres || [])) m[g] = (m[g] || 0) + 1;
  return Object.entries(m).sort((a, b) => b[1] - a[1]).slice(0, 20).map(([k]) => k);
});

const filtered = computed(() => {
  return store.films.filter(f => {
    const yr = parseInt(f.year || '0', 10) || 0;
    if (scope.value === 'active' && f.watchStatus !== 'finished' && f.watchStatus !== 'in_progress' && !f.isWatched) return false;
    if (scope.value === '4khdr' && !f.is4K && !f.isHdrOrDoVi) return false;
    if (scope.value === 'archival' && !f.isArchivalMaster) return false;
    if (scope.value === 'scored' && !(f.wifeScore > 0 || f.husbandScore > 0)) return false;
    if (scope.value === 'nosub' && f.hasExternalSub) return false;

    if (eraFilter.value === 'pre1980' && (!yr || yr >= 1980)) return false;
    if (eraFilter.value === '1980s' && (yr < 1980 || yr >= 2000)) return false;
    if (eraFilter.value === '2000s' && (yr < 2000 || yr >= 2015)) return false;
    if (eraFilter.value === '2015p' && yr < 2015) return false;

    if (genreFilter.value !== 'all' && !(f.genres || []).includes(genreFilter.value)) return false;
    return true;
  });
});

function openFilmById(id) {
  if (id) store.filmDossierId = id;
}

// --- CORE CINEMA METRICS ---
const metrics = computed(() => {
  const list = filtered.value;
  const imdbVals = list.filter(f => f.imdbRating > 0).map(f => f.imdbRating);
  const mcVals = list.filter(f => f.metacriticScore > 0).map(f => f.metacriticScore);
  const rtVals = list.filter(f => f.runtimeMin > 0).map(f => f.runtimeMin);
  const yrVals = list.filter(f => parseInt(f.year || '0', 10) > 1900).map(f => parseInt(f.year, 10));
  const gbHrVals = list.filter(f => f.runtimeMin > 20 && f.sizeGb > 0).map(f => f.sizeGb / (f.runtimeMin / 60));

  const dirCounts = {};
  const genreCounts = {};
  for (const f of list) {
    for (const d of (f.directors || [])) dirCounts[d] = (dirCounts[d] || 0) + 1;
    for (const g of (f.genres || [])) genreCounts[g] = (genreCounts[g] || 0) + 1;
  }

  const pairs = list.filter(f => f.imdbRating > 0 && f.metacriticScore > 0);
  const rIM = pearsonR(pairs.map(f => f.imdbRating), pairs.map(f => f.metacriticScore / 10));
  const rhoIM = spearmanRho(pairs.map(f => f.imdbRating), pairs.map(f => f.metacriticScore / 10));

  // Couple Agreement Stats (Wife vs Husband)
  const both = list.filter(f => f.wifeScore > 0 && f.husbandScore > 0);
  const diffs = both.map(f => f.wifeScore - f.husbandScore);
  const mae = both.length ? diffs.reduce((a, d) => a + Math.abs(d), 0) / both.length : 0;
  const rmse = both.length ? Math.sqrt(diffs.reduce((a, d) => a + d * d, 0) / both.length) : 0;
  const bias = both.length ? diffs.reduce((a, d) => a + d, 0) / both.length : 0;
  const rCouple = both.length >= 3 ? pearsonR(both.map(f => f.wifeScore), both.map(f => f.husbandScore)).r : 0;

  const totalMin = rtVals.reduce((a, b) => a + b, 0);
  return {
    n: list.length,
    totalGb: list.reduce((a, f) => a + (f.sizeGb || 0), 0),
    totalHours: totalMin / 60,
    totalDays: totalMin / 1440,
    imdbDesc: describe(imdbVals),
    mcDesc: describe(mcVals),
    rtDesc: describe(rtVals),
    yrDesc: describe(yrVals),
    gbHrDesc: describe(gbHrVals),
    dirEntropy: shannonEntropy(dirCounts),
    genreEntropy: shannonEntropy(genreCounts),
    dirLorenz: lorenzAndGini(Object.values(dirCounts)),
    rIM,
    rhoIM,
    hdrCount: list.filter(f => f.isHdrOrDoVi).length,
    k4Count: list.filter(f => f.is4K).length,
    archCount: list.filter(f => f.isArchivalMaster).length,
    subCount: list.filter(f => f.hasExternalSub).length,
    watchedCount: list.filter(f => f.isWatched || f.watchStatus === 'finished').length,
    inProgCount: list.filter(f => f.watchStatus === 'in_progress').length,
    couple: { n: both.length, mae, rmse, bias, r: rCouple, points: both }
  };
});

// --- 1. AUTEUR CINEMA RADAR ---
const radarOption = computed(() => {
  const m = metrics.value;
  if (!m.n) return {};
  const vals = [
    Math.min(100, m.imdbDesc.mean * 10),
    Math.min(100, m.mcDesc.mean),
    Math.min(100, Math.max(0, (2026 - (m.yrDesc.median || 2000)) * 2.1)), // Vintage Depth
    Math.min(100, m.dirEntropy.evenness * 100), // Auteur Diversity
    Math.min(100, (m.rtDesc.mean / 150) * 100), // Runtime Epicness
    Math.min(100, (m.archCount / m.n) * 100), // 35mm / Archival %
    Math.min(100, (m.subCount / m.n) * 100), // External Sub %
    Math.min(100, (m.k4Count / m.n) * 100) // 4K UHD %
  ].map(v => +v.toFixed(1));
  return {
    tooltip: { backgroundColor: '#171a1d', borderColor: '#3f454c' },
    radar: {
      indicator: [
        { name: 'IMDb ×10', max: 100 }, { name: 'Metacritic', max: 100 },
        { name: 'Vintage Index', max: 100 }, { name: 'Auteur Evenness', max: 100 },
        { name: 'Runtime Depth', max: 100 }, { name: '35mm / Archival', max: 100 },
        { name: 'Sub Coverage', max: 100 }, { name: '4K Share', max: 100 }
      ],
      radius: '64%', center: ['50%', '50%'],
      splitArea: { areaStyle: { color: ['rgba(253,188,75,0.04)', 'rgba(27,30,32,0.3)'] } },
      axisLine: { lineStyle: { color: '#31363b' } },
      splitLine: { lineStyle: { color: '#31363b' } },
      axisName: { color: '#bdc3c7', fontSize: 11 }
    },
    series: [{
      type: 'radar',
      data: [{ value: vals, name: 'Vault DNA', lineStyle: { color: '#fdbc4b', width: 2.2 }, itemStyle: { color: '#fdbc4b' }, areaStyle: { color: 'rgba(253,188,75,0.2)' } }]
    }]
  };
});

// --- 2. DECADE TIMELINE (VOLUME + IMDb + MC) ---
const decadeOption = computed(() => {
  const m = {};
  for (const f of filtered.value) {
    const yr = parseInt(f.year || '0', 10);
    if (yr < 1920 || yr > 2026) continue;
    const dec = `${Math.floor(yr / 10) * 10}s`;
    if (!m[dec]) m[dec] = { cnt: 0, iSum: 0, iCnt: 0, mSum: 0, mCnt: 0 };
    m[dec].cnt++;
    if (f.imdbRating > 0) { m[dec].iSum += f.imdbRating * 10; m[dec].iCnt++; }
    if (f.metacriticScore > 0) { m[dec].mSum += f.metacriticScore; m[dec].mCnt++; }
  }
  const decs = Object.keys(m).sort();
  return {
    tooltip: { trigger: 'axis', backgroundColor: '#171a1d', borderColor: '#3f454c' },
    legend: { top: 0, textStyle: { color: '#9aa4ad', fontSize: 11 } },
    grid: { left: 42, right: 42, top: 30, bottom: 32 },
    xAxis: { type: 'category', data: decs },
    yAxis: [
      { type: 'value', name: 'Films', splitLine: { lineStyle: { color: '#232629' } } },
      { type: 'value', name: 'Score', min: 55, max: 100, splitLine: { show: false } }
    ],
    series: [
      { name: 'Count', type: 'bar', data: decs.map(d => m[d].cnt), itemStyle: { color: 'rgba(61,174,233,0.62)', borderRadius: [4, 4, 0, 0] } },
      { name: 'Mean IMDb×10', type: 'line', yAxisIndex: 1, smooth: true, data: decs.map(d => m[d].iCnt ? +(m[d].iSum / m[d].iCnt).toFixed(1) : null), lineStyle: { color: '#fdbc4b', width: 2 }, itemStyle: { color: '#fdbc4b' } },
      { name: 'Mean MC', type: 'line', yAxisIndex: 1, smooth: true, data: decs.map(d => m[d].mCnt ? +(m[d].mSum / m[d].mCnt).toFixed(1) : null), lineStyle: { color: '#27ae60', width: 2 }, itemStyle: { color: '#27ae60' } }
    ]
  };
});

// --- 3. IMDb vs METACRITIC SCATTER + OLS ---
const imdbMcReg = computed(() => {
  const pts = filtered.value.filter(f => f.imdbRating > 0 && f.metacriticScore > 0);
  const reg = olsRegression(pts.map(f => f.metacriticScore), pts.map(f => f.imdbRating * 10));
  return { pts, reg };
});

const imdbMcOption = computed(() => {
  const { pts, reg } = imdbMcReg.value;
  if (!pts.length) return {};
  const line = [[reg.minX, +(reg.intercept + reg.slope * reg.minX).toFixed(2)], [reg.maxX, +(reg.intercept + reg.slope * reg.maxX).toFixed(2)]];
  return {
    tooltip: {
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: p => {
        if (!p.data?.name) return `OLS Fit: R²=${reg.r2.toFixed(3)} • RSE=${reg.rse.toFixed(1)}`;
        const z = reg.rse > 0 ? p.data.res / reg.rse : 0;
        return `<b>${p.data.name}</b> (${p.data.yr})<br/>MC: ${p.data.value[0]} • IMDb: ${fmtNum(p.data.value[1] / 10, 1)}<br/>Residual: ${p.data.res >= 0 ? '+' : ''}${fmtNum(p.data.res, 1)} (z=${fmtNum(z, 2)})<br/><span style="color:#9aa4ad">${p.data.res > 0 ? 'Audience favorite vs critics' : 'Critics darling vs audience'}</span>`;
      }
    },
    grid: { left: 46, right: 20, top: 28, bottom: 42 },
    xAxis: { name: 'Metacritic Metascore', nameLocation: 'middle', nameGap: 25, min: Math.max(15, Math.floor(reg.minX - 4)), max: 100, splitLine: { lineStyle: { color: '#232629' } } },
    yAxis: { name: 'IMDb Rating × 10', min: 30, max: 96, splitLine: { lineStyle: { color: '#232629' } } },
    series: [
      {
        name: 'Films',
        type: 'scatter',
        symbolSize: d => Math.max(6, Math.min(18, 4 + Math.log10((d[2] || 1) + 1) * 2.2)),
        data: pts.map((f, i) => {
          const res = reg.residuals.get(i) || 0;
          const color = res > reg.rse ? '#27ae60' : (res < -reg.rse ? '#da4453' : '#3daee9');
          return { value: [f.metacriticScore, +(f.imdbRating * 10).toFixed(1), f.imdbVotes || 1000], filmId: f.id, name: f.title, yr: f.year, res, itemStyle: { color, opacity: 0.78 } };
        })
      },
      { name: 'OLS Fit', type: 'line', showSymbol: false, data: line, lineStyle: { color: '#fdbc4b', width: 2, type: 'dashed' } }
    ]
  };
});

// --- 4. REAL 2D PCA + K-MEANS++ OF FILM VAULT ---
const pcaResult = computed(() => {
  const featNames = ['IMDb', 'Metacritic', 'log₁₀(Votes)', 'Year', 'Runtime', 'log₁₀(SizeGB)', '4K/HDR', 'Archival 35mm'];
  const items = filtered.value.filter(f => f.imdbRating > 0 && f.runtimeMin > 0);
  if (items.length < 10) return { items: [], pca: { varExp: [0, 0], totalVarExp: 0, loadings1: [], loadings2: [], coords: [] }, km: { labels: [], silhouette: 0 } };
  const mcMed = metrics.value.mcDesc.median || 72;
  const mat = items.map(f => [
    f.imdbRating,
    f.metacriticScore > 0 ? f.metacriticScore : mcMed,
    Math.log10((f.imdbVotes || 1000) + 1),
    parseInt(f.year || '2000', 10) || 2000,
    f.runtimeMin,
    Math.log10((f.sizeGb || 1) + 0.2),
    (f.is4K || f.isHdrOrDoVi) ? 1 : 0,
    f.isArchivalMaster ? 1 : 0
  ]);
  const pca = pca2D(mat, featNames);
  const km = kMeans(pca.Z, kClusters.value);
  return { items, pca, km };
});

const pcaOption = computed(() => {
  const { items, pca, km } = pcaResult.value;
  if (!items.length) return {};
  const series = Array.from({ length: kClusters.value }, (_, c) => ({
    name: `Cluster ${c + 1}`,
    type: 'scatter',
    symbolSize: d => Math.max(6, Math.min(20, 6 + Math.sqrt(d[2] || 0) * 1.4)),
    itemStyle: { color: CLUSTER_COLORS[c % CLUSTER_COLORS.length], opacity: 0.78 },
    data: []
  }));
  items.forEach((f, i) => {
    const c = km.labels[i] ?? 0;
    series[c].data.push({
      value: [+pca.coords[i][0].toFixed(3), +pca.coords[i][1].toFixed(3), f.sizeGb || 1],
      filmId: f.id, name: f.title, yr: f.year, imdb: f.imdbRating, mc: f.metacriticScore, rt: f.runtimeMin
    });
  });
  return {
    tooltip: {
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: p => `<b>${p.data.name}</b> (${p.data.yr})<br/>${p.seriesName} • IMDb ${p.data.imdb} • MC ${p.data.mc || '–'}<br/>${p.data.rt} min • ${fmtNum(p.data.value[2], 1)} GB`
    },
    legend: { top: 0, textStyle: { color: '#9aa4ad', fontSize: 11 } },
    grid: { left: 50, right: 20, top: 56, bottom: 42 },
    xAxis: { name: `PC1 (${fmtNum(pca.varExp[0], 1)}%)`, nameLocation: 'middle', nameGap: 24, splitLine: { lineStyle: { color: '#232629' } } },
    yAxis: { name: `PC2 (${fmtNum(pca.varExp[1], 1)}%)`, nameGap: 14, splitLine: { lineStyle: { color: '#232629' } } },
    series
  };
});

// --- 5. RUNTIME HISTOGRAM + GAUSSIAN KDE ---
const runtimeOption = computed(() => {
  const rts = filtered.value.filter(f => f.runtimeMin >= 40 && f.runtimeMin <= 300).map(f => f.runtimeMin);
  const h = histogramWithKde(rts, 18);
  return {
    tooltip: { trigger: 'axis', backgroundColor: '#171a1d', borderColor: '#3f454c' },
    grid: { left: 42, right: 16, top: 28, bottom: 38 },
    xAxis: { type: 'category', data: h.labels.map(v => `${Math.round(v)}m`), axisLabel: { rotate: 24, fontSize: 10 }, name: 'Runtime (min)', nameLocation: 'middle', nameGap: 27 },
    yAxis: { type: 'value', name: 'Films', splitLine: { lineStyle: { color: '#232629' } } },
    series: [
      { name: 'Films', type: 'bar', data: h.counts, itemStyle: { color: 'rgba(155,89,182,0.62)', borderRadius: [4, 4, 0, 0] } },
      { name: 'Gaussian KDE', type: 'line', smooth: true, showSymbol: false, data: h.kde, lineStyle: { color: '#3daee9', width: 2.2 } }
    ]
  };
});

// --- 6. CORRELATION MATRIX ---
const corrOption = computed(() => {
  const list = filtered.value;
  const cols = [
    { label: 'IMDb', values: list.map(f => f.imdbRating > 0 ? f.imdbRating : NaN) },
    { label: 'Metacritic', values: list.map(f => f.metacriticScore > 0 ? f.metacriticScore : NaN) },
    { label: 'log(Votes)', values: list.map(f => f.imdbVotes > 0 ? Math.log10(f.imdbVotes) : NaN) },
    { label: 'Year', values: list.map(f => parseInt(f.year || '0', 10) > 1900 ? parseInt(f.year, 10) : NaN) },
    { label: 'Runtime', values: list.map(f => f.runtimeMin > 0 ? f.runtimeMin : NaN) },
    { label: 'Size GB', values: list.map(f => f.sizeGb > 0 ? Math.log10(f.sizeGb + 0.1) : NaN) },
    { label: 'GB / hr', values: list.map(f => f.runtimeMin > 20 && f.sizeGb > 0 ? Math.log10(f.sizeGb / (f.runtimeMin / 60) + 0.05) : NaN) },
    { label: '4K/HDR', values: list.map(f => (f.is4K || f.isHdrOrDoVi) ? 1 : 0) }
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
    grid: { left: 72, right: 16, top: 14, bottom: 56 },
    xAxis: { type: 'category', data: cm.labels, axisLabel: { rotate: 28, fontSize: 10.5 } },
    yAxis: { type: 'category', data: cm.labels.slice().reverse(), axisLabel: { fontSize: 10.5 } },
    visualMap: { min: -1, max: 1, show: false, inRange: { color: ['#da4453', '#1b1e20', '#3daee9'] } },
    series: [{ type: 'heatmap', data: cm.data, label: { show: true, color: '#eff0f1', fontSize: 10, formatter: p => p.data[2].toFixed(2) }, itemStyle: { borderColor: '#141618', borderWidth: 1 } }]
  };
});

// --- 7. GENRE CO-OCCURRENCE MATRIX ---
const coocOption = computed(() => {
  const counts = {};
  for (const f of filtered.value) for (const g of (f.genres || [])) counts[g] = (counts[g] || 0) + 1;
  const topG = Object.entries(counts).sort((a, b) => b[1] - a[1]).slice(0, 10).map(([k]) => k);
  const k = topG.length;
  const mat = Array.from({ length: k }, () => new Array(k).fill(0));
  for (const f of filtered.value) {
    const gs = (f.genres || []).filter(g => topG.includes(g));
    for (let i = 0; i < gs.length; i++) {
      for (let j = 0; j < gs.length; j++) {
        mat[topG.indexOf(gs[i])][topG.indexOf(gs[j])]++;
      }
    }
  }
  const data = [];
  let maxV = 1;
  for (let i = 0; i < k; i++) for (let j = 0; j < k; j++) {
    data.push([j, k - 1 - i, mat[i][j]]);
    if (i !== j && mat[i][j] > maxV) maxV = mat[i][j];
  }
  return {
    tooltip: { backgroundColor: '#171a1d', borderColor: '#3f454c', formatter: p => `<b>${topG[k - 1 - p.data[1]]} × ${topG[p.data[0]]}</b>: ${p.data[2]} films` },
    grid: { left: 72, right: 12, top: 14, bottom: 56 },
    xAxis: { type: 'category', data: topG, axisLabel: { rotate: 28, fontSize: 10 } },
    yAxis: { type: 'category', data: topG.slice().reverse(), axisLabel: { fontSize: 10 } },
    visualMap: { min: 0, max: maxV, show: false, inRange: { color: ['#171a1d', '#5b2c6f', '#9b59b6', '#fdbc4b'] } },
    series: [{ type: 'heatmap', data, label: { show: true, fontSize: 9.5, color: '#eff0f1' }, itemStyle: { borderColor: '#141618', borderWidth: 1 } }]
  };
});

// --- 8. TOP DIRECTORS BAR CHART ---
const directorsOption = computed(() => {
  const m = {};
  for (const f of filtered.value) {
    for (const d of (f.directors || [])) {
      if (!m[d]) m[d] = { cnt: 0, iSum: 0, iCnt: 0 };
      m[d].cnt++;
      if (f.imdbRating > 0) { m[d].iSum += f.imdbRating; m[d].iCnt++; }
    }
  }
  const rows = Object.entries(m).sort((a, b) => b[1].cnt - a[1].cnt || (b[1].iSum / (b[1].iCnt || 1)) - (a[1].iSum / (a[1].iCnt || 1))).slice(0, 14).reverse();
  return {
    tooltip: {
      trigger: 'axis', axisPointer: { type: 'shadow' },
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: ps => {
        const [dir, d] = rows[ps[0].dataIndex];
        return `<b>${dir}</b><br/>Films: <b>${d.cnt}</b> • Mean IMDb: <b>${d.iCnt ? fmtNum(d.iSum / d.iCnt, 2) : '–'}</b>`;
      }
    },
    grid: { left: 128, right: 20, top: 14, bottom: 26 },
    xAxis: { type: 'value', minInterval: 1, splitLine: { lineStyle: { color: '#232629' } } },
    yAxis: { type: 'category', data: rows.map(([d]) => d), axisLabel: { fontSize: 10.5 } },
    series: [{ type: 'bar', data: rows.map(([, d]) => d.cnt), itemStyle: { color: '#fdbc4b', borderRadius: [0, 5, 5, 0] } }]
  };
});

// --- 9. GENRE IMDb BOXPLOT (MIN / Q1 / MEDIAN / Q3 / MAX) ---
const boxplotOption = computed(() => {
  const m = {};
  for (const f of filtered.value) {
    if (!f.imdbRating || f.imdbRating <= 0) continue;
    for (const g of (f.genres || [])) (m[g] ||= []).push(f.imdbRating);
  }
  const top = Object.entries(m).filter(([, v]) => v.length >= 12).sort((a, b) => b[1].length - a[1].length).slice(0, 10);
  const cats = top.map(([k]) => k);
  const boxes = top.map(([, vals]) => {
    const d = describe(vals);
    return [+d.min.toFixed(1), +d.p25.toFixed(2), +d.median.toFixed(2), +d.p75.toFixed(2), +d.max.toFixed(1)];
  });
  return {
    tooltip: {
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: p => `<b>${p.name}</b><br/>max ${p.data[5]} • Q3 ${p.data[4]}<br/>median <b>${p.data[3]}</b><br/>Q1 ${p.data[2]} • min ${p.data[1]}`
    },
    grid: { left: 42, right: 16, top: 20, bottom: 52 },
    xAxis: { type: 'category', data: cats, axisLabel: { rotate: 24, fontSize: 10.5 } },
    yAxis: { type: 'value', min: 4, max: 9.5, name: 'IMDb', splitLine: { lineStyle: { color: '#232629' } } },
    series: [{
      type: 'boxplot',
      data: boxes,
      itemStyle: { color: 'rgba(61,174,233,0.22)', borderColor: '#3daee9', borderWidth: 1.8 }
    }]
  };
});

// --- 10. DRIVE STORAGE TREEMAP & GB/HR QUALITY ---
const TIER_COLORS = {
  'HDR / DoVi': '#8e44ad',
  '4K SDR': '#1f8a4c',
  '35mm / Archival': '#b87300',
  'Standard': '#2980b9'
};
const TIER_LEGEND = Object.entries(TIER_COLORS).map(([label, color]) => ({ label, color }));

const driveOption = computed(() => {
  const drives = {};
  for (const f of filtered.value) {
    const dr = f.driveBadge || 'Other';
    const tier = f.isHdrOrDoVi ? 'HDR / DoVi' : (f.is4K ? '4K SDR' : (f.isArchivalMaster ? '35mm / Archival' : 'Standard'));
    drives[dr] ||= {};
    drives[dr][tier] = (drives[dr][tier] || 0) + (f.sizeGb || 0);
  }
  const tree = Object.entries(drives)
    .sort((a, b) => Object.values(b[1]).reduce((s, x) => s + x, 0) - Object.values(a[1]).reduce((s, x) => s + x, 0))
    .map(([name, tiers]) => {
      const shortDr = name.split(' ')[0];
      return {
        name,
        children: Object.entries(tiers)
          .filter(([, gb]) => gb > 0)
          .map(([t, gb]) => ({
            name: `${name} • ${t}`,
            shortLabel: `${shortDr} • ${t}\n${fmtNum(gb, 0)} GB`,
            tier: t,
            value: +gb.toFixed(1),
            itemStyle: { color: TIER_COLORS[t] || '#2980b9' }
          }))
      };
    });
  return {
    tooltip: {
      backgroundColor: '#171a1d',
      borderColor: '#3f454c',
      formatter: p => {
        if (!p.data?.tier) return `<b>${p.name}</b><br/>${fmtNum(p.value || 0, 1)} GB`;
        return `<b>${p.name}</b><br/>${fmtNum(p.value, 1)} GB`;
      }
    },
    series: [{
      type: 'treemap',
      left: 0,
      right: 0,
      top: 0,
      bottom: 0,
      width: '100%',
      height: '100%',
      data: tree,
      roam: false,
      nodeClick: false,
      breadcrumb: { show: false },
      upperLabel: { show: false },
      label: {
        show: true,
        fontSize: 10,
        lineHeight: 13,
        color: '#eff0f1',
        overflow: 'truncate',
        formatter: p => p.data?.shortLabel || `${p.name}`
      },
      itemStyle: { borderColor: '#171a1d', borderWidth: 2, gapWidth: 1 },
      levels: [
        { itemStyle: { borderWidth: 0, gapWidth: 3 } },
        { itemStyle: { borderColor: '#171a1d', borderWidth: 1.5, gapWidth: 1 } }
      ]
    }]
  };
});

// --- 11. GB/HR QUALITY DENSITY HISTOGRAM ---
const bitrateOption = computed(() => {
  const vals = filtered.value.filter(f => f.runtimeMin > 20 && f.sizeGb > 0).map(f => Math.min(35, f.sizeGb / (f.runtimeMin / 60)));
  const h = histogramWithKde(vals, 16, 0, 35);
  return {
    tooltip: { trigger: 'axis', backgroundColor: '#171a1d', borderColor: '#3f454c' },
    grid: { left: 42, right: 16, top: 24, bottom: 38 },
    xAxis: { type: 'category', data: h.labels.map(v => `${v.toFixed(1)}`), name: 'GB / hour (capped 35)', nameLocation: 'middle', nameGap: 26, axisLabel: { fontSize: 10, rotate: 24 } },
    yAxis: { type: 'value', name: 'Films', splitLine: { lineStyle: { color: '#232629' } } },
    series: [
      { name: 'Films', type: 'bar', data: h.counts, itemStyle: { color: 'rgba(39,174,96,0.65)', borderRadius: [4, 4, 0, 0] } },
      { name: 'KDE', type: 'line', smooth: true, showSymbol: false, data: h.kde, lineStyle: { color: '#fdbc4b', width: 2 } }
    ]
  };
});

// --- 12. WIFE vs HUSBAND BLAND-ALTMAN AGREEMENT PLOT ---
const blandAltmanOption = computed(() => {
  const c = metrics.value.couple;
  if (!c.n) return {};
  const sd = Math.max(0.01, Math.sqrt(Math.max(0, c.rmse * c.rmse - c.bias * c.bias)));
  const hi = +(c.bias + 1.96 * sd).toFixed(2);
  const lo = +(c.bias - 1.96 * sd).toFixed(2);
  return {
    tooltip: {
      backgroundColor: '#171a1d', borderColor: '#3f454c',
      formatter: p => p.data?.name ? `<b>${p.data.name}</b><br/>Avg: ${p.data.value[0]} • Wife−Husb: ${p.data.value[1] >= 0 ? '+' : ''}${p.data.value[1]}` : p.seriesName
    },
    grid: { left: 46, right: 20, top: 26, bottom: 40 },
    xAxis: { name: 'Mean (Wife+Husb)/2', nameLocation: 'middle', nameGap: 24, min: 1, max: 10, splitLine: { lineStyle: { color: '#232629' } } },
    yAxis: { name: 'Wife − Husband', min: -5, max: 5, splitLine: { lineStyle: { color: '#232629' } } },
    series: [
      {
        type: 'scatter', symbolSize: 10, itemStyle: { color: '#f06aa9' },
        data: c.points.map(f => ({ value: [+((f.wifeScore + f.husbandScore) / 2).toFixed(2), +(f.wifeScore - f.husbandScore).toFixed(2)], name: f.title, filmId: f.id }))
      },
      { name: `Bias (${c.bias.toFixed(2)})`, type: 'line', showSymbol: false, data: [[1, c.bias], [10, c.bias]], lineStyle: { color: '#3daee9', width: 2 } },
      { name: `+1.96 SD (${hi})`, type: 'line', showSymbol: false, data: [[1, hi], [10, hi]], lineStyle: { color: '#fdbc4b', type: 'dashed', width: 1.4 } },
      { name: `−1.96 SD (${lo})`, type: 'line', showSymbol: false, data: [[1, lo], [10, lo]], lineStyle: { color: '#fdbc4b', type: 'dashed', width: 1.4 } }
    ]
  };
});

// --- TOP LEAD ACTORS ---
const topActors = computed(() => {
  const m = {};
  for (const f of filtered.value) for (const a of (f.stars || [])) m[a] = (m[a] || 0) + 1;
  return Object.entries(m).sort((a, b) => b[1] - a[1]).slice(0, 12);
});

// --- LEADERBOARD / DIVERGENCE / UPGRADE CANDIDATES ---
const leaderboard = computed(() => {
  const { pts, reg } = imdbMcReg.value;
  const resMap = new Map();
  pts.forEach((f, i) => resMap.set(f.id, reg.residuals.get(i) || 0));
  const meanI = metrics.value.imdbDesc.mean || 7.2;

  const rows = filtered.value.map(f => {
    const bayes = bayesianRating(f.imdbRating || 0, f.imdbVotes || 0, meanI, 50000);
    const gbHr = f.runtimeMin > 20 && f.sizeGb > 0 ? f.sizeGb / (f.runtimeMin / 60) : 0;
    const upgradeScore = (f.imdbRating || 0) >= 7.8 && !f.is4K && !f.isHdrOrDoVi && gbHr > 0 && gbHr < 2.2 ? (f.imdbRating * 10) / Math.max(0.4, gbHr) : 0;
    return { f, bayes, gbHr, res: resMap.get(f.id) ?? null, upgradeScore };
  });

  rows.sort((a, b) => {
    if (tableSort.value === 'residual') return Math.abs(b.res ?? 0) - Math.abs(a.res ?? 0);
    if (tableSort.value === 'upgrade') return b.upgradeScore - a.upgradeScore;
    if (tableSort.value === 'sizeGb') return (b.f.sizeGb || 0) - (a.f.sizeGb || 0);
    if (tableSort.value === 'runtime') return (b.f.runtimeMin || 0) - (a.f.runtimeMin || 0);
    if (tableSort.value === 'year') return (parseInt(a.f.year || '9999', 10) || 9999) - (parseInt(b.f.year || '9999', 10) || 9999);
    return b.bayes - a.bayes;
  });
  return rows.slice(0, 18);
});
</script>

<template>
  <section :class="props.embedded ? '' : 'view-pane'">
    <div class="section-header" :style="props.embedded ? 'margin-bottom:10px;' : ''">
      <div v-if="!props.embedded">
        <h1 class="section-title">Cinema Telemetry &amp; ML Analytics Lab</h1>
        <p class="section-desc">
          Publication-grade film statistics computed live from your real IMDb, Metacritic, director/cast, runtime, storage &amp; diary rating data — zero synthetic numbers.
        </p>
      </div>
      <div v-else style="font-size:12.5px;font-weight:700;color:var(--text-gold);">
        Cinema Telemetry &amp; Unsupervised ML Lab (Auteur Radar, PCA, Boxplots &amp; Bland-Altman)
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <select class="select" v-model="scope">
          <option value="all">Scope: All Vault ({{ store.films.length }})</option>
          <option value="active">Watched / In Progress</option>
          <option value="4khdr">4K / HDR / DoVi</option>
          <option value="archival">Archival / 35mm</option>
          <option value="scored">Couple Scored</option>
          <option value="nosub">Missing External Sub</option>
        </select>
        <select class="select" v-model="eraFilter">
          <option value="all">All Eras</option>
          <option value="pre1980">Pre-1980</option>
          <option value="1980s">1980–1999</option>
          <option value="2000s">2000–2014</option>
          <option value="2015p">2015+</option>
        </select>
        <select class="select" v-model="genreFilter">
          <option value="all">All Genres</option>
          <option v-for="gn in allGenres" :key="gn" :value="gn">{{ gn }}</option>
        </select>
        <select class="select" v-model.number="kClusters">
          <option :value="3">K-Means: k=3</option>
          <option :value="4">K-Means: k=4</option>
          <option :value="5">K-Means: k=5</option>
        </select>
        <button class="btn btn-sm btn-cyan" @click="corrMode = corrMode === 'spearman' ? 'pearson' : 'spearman'">
          Corr: {{ corrMode === 'spearman' ? 'Spearman ρ' : 'Pearson r' }}
        </button>
      </div>
    </div>

    <div v-if="!store.films.length" class="card accent-gold" style="margin-bottom:14px;">
      <div class="card-title"><span>No Local Films Found Yet for Analytics</span></div>
      <div class="card-sub">Point <code>PrimaryFilmDir</code> to your movie folder inside <strong>System, Setup &amp; Help → Companion &amp; Paths</strong>, or browse <strong>Discover &amp; Acquire → Films</strong>.</div>
      <div class="btn-row">
        <button class="btn btn-sm btn-gold" @click="loadFilms(true, false)">Rescan Films</button>
        <button class="btn btn-sm btn-gold" @click="switchTab('tab-system')">Open Machine Profile</button>
        <button class="btn btn-sm btn-cyan" @click="setViewPref('cinema', 'subTab', 'discover'); switchTab('tab-cinema')">Discover Films</button>
      </div>
    </div>
    <div v-else-if="filtered.length < 10" class="card accent-purple" style="margin-bottom:14px;">
      <div style="font-size:12.5px;color:var(--text-gold);">Only {{ filtered.length }} film(s) match the current filter — PCA, K-Means++, and OLS regression require at least 10 items.</div>
    </div>

    <!-- 8 KPI SUMMARY TILES -->
    <div class="grid-4" style="margin-bottom:14px;">
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--gold);">{{ metrics.n }} Films</div>
        <div class="stat-lbl">{{ fmtNum(metrics.totalGb / 1024, 2) }} TB • {{ fmtNum(metrics.totalHours, 0) }} hrs ({{ fmtNum(metrics.totalDays, 1) }} days)</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--cyan);">IMDb {{ fmtNum(metrics.imdbDesc.mean, 2) }}</div>
        <div class="stat-lbl">Med {{ fmtNum(metrics.imdbDesc.median, 1) }} (IQR {{ fmtNum(metrics.imdbDesc.iqr, 1) }}) • MC μ={{ fmtNum(metrics.mcDesc.mean, 1) }}</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--emerald);">ρ = {{ fmtNum(metrics.rhoIM.rho, 2) }}</div>
        <div class="stat-lbl">IMDb vs MC • r={{ fmtNum(metrics.rIM.r, 2) }} • R²={{ fmtNum(imdbMcReg.reg.r2, 2) }} (n={{ metrics.rhoIM.n }})</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--purple);">H = {{ fmtNum(metrics.dirEntropy.bits, 2) }} b</div>
        <div class="stat-lbl">Auteur Entropy • {{ metrics.dirEntropy.categories }} directors • Gini={{ fmtNum(metrics.dirLorenz.gini, 3) }}</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--cyan);">{{ fmtNum(metrics.rtDesc.median, 0) }} min</div>
        <div class="stat-lbl">Median Runtime • IQR {{ fmtNum(metrics.rtDesc.iqr, 0) }}m • p95={{ fmtNum(metrics.rtDesc.p95, 0) }}m</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--gold);">{{ fmtNum(metrics.gbHrDesc.median, 2) }} GB/h</div>
        <div class="stat-lbl">Median Quality Density • {{ metrics.k4Count }} 4K • {{ metrics.hdrCount }} HDR/DoVi</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" style="color:var(--emerald);">{{ metrics.watchedCount }} / {{ metrics.inProgCount }}</div>
        <div class="stat-lbl">Finished / In Progress • {{ metrics.n ? fmtNum(metrics.subCount / metrics.n * 100, 1) : 0 }}% Subbed</div>
      </div>
      <div class="stat-tile">
        <div class="stat-num" :style="{ color: metrics.couple.n ? 'var(--pink)' : 'var(--text-dim)' }">{{ metrics.couple.n ? `MAE ${fmtNum(metrics.couple.mae, 2)}` : 'n=0 yet' }}</div>
        <div class="stat-lbl">Wife vs Husb Agreement (n={{ metrics.couple.n }}){{ metrics.couple.n >= 3 ? ` • r=${fmtNum(metrics.couple.r, 2)}` : ' • Rate films!' }}</div>
      </div>
    </div>

    <!-- ROW 1: RADAR + DECADE TIMELINE + RUNTIME KDE -->
    <div class="grid-3" style="margin-bottom:14px;">
      <div class="card accent-gold">
        <div class="card-title"><span>Auteur Cinema DNA Radar</span><span class="badge-pill">Vault Profile</span></div>
        <EChartBox :option="radarOption" height="295px" />
      </div>
      <div class="card accent-cyan">
        <div class="card-title"><span>Decade Volume &amp; Scores</span><span class="badge-pill">IMDb×10 vs MC</span></div>
        <EChartBox :option="decadeOption" height="295px" />
      </div>
      <div class="card accent-purple">
        <div class="card-title"><span>Runtime Dist + Gaussian KDE</span><span class="badge-pill">skew={{ fmtNum(metrics.rtDesc.skew, 2) }}</span></div>
        <EChartBox :option="runtimeOption" height="295px" />
      </div>
    </div>

    <!-- ROW 2: PCA + K-MEANS & LOADINGS -->
    <div class="grid-2" style="grid-template-columns:2fr 1fr;gap:14px;margin-bottom:14px;">
      <div class="card accent-purple">
        <div class="card-title">
          <span>2D PCA Film Latent Space + K-Means++ (k={{ kClusters }})</span>
          <span class="badge-pill">Explained Var: {{ fmtNum(pcaResult.pca.totalVarExp, 1) }}% • Silhouette={{ fmtNum(pcaResult.km.silhouette, 3) }}</span>
        </div>
        <EChartBox :option="pcaOption" height="330px" @pointClick="p => openFilmById(p.data?.filmId)" />
      </div>
      <div class="card accent-purple">
        <div class="card-title"><span>PCA Feature Loadings</span><span class="badge-pill">Click dot → Dossier</span></div>
        <div style="font-size:11.5px;color:var(--text-muted);margin-bottom:8px;">PC1 ({{ fmtNum(pcaResult.pca.varExp[0], 1) }}% var):</div>
        <div v-for="ld in pcaResult.pca.loadings1.slice(0, 5)" :key="'fp1'+ld.name" class="ld-row">
          <span>{{ ld.name }}</span>
          <div class="ld-bar"><div :style="{ width: Math.min(100, Math.abs(ld.val) * 140) + '%', background: ld.val >= 0 ? 'var(--cyan)' : 'var(--rose)' }"></div></div>
          <code>{{ ld.val >= 0 ? '+' : '' }}{{ fmtNum(ld.val, 2) }}</code>
        </div>
        <div style="font-size:11.5px;color:var(--text-muted);margin:12px 0 8px;">PC2 ({{ fmtNum(pcaResult.pca.varExp[1], 1) }}% var):</div>
        <div v-for="ld in pcaResult.pca.loadings2.slice(0, 5)" :key="'fp2'+ld.name" class="ld-row">
          <span>{{ ld.name }}</span>
          <div class="ld-bar"><div :style="{ width: Math.min(100, Math.abs(ld.val) * 140) + '%', background: ld.val >= 0 ? 'var(--gold)' : 'var(--purple)' }"></div></div>
          <code>{{ ld.val >= 0 ? '+' : '' }}{{ fmtNum(ld.val, 2) }}</code>
        </div>
      </div>
    </div>

    <!-- ROW 3: IMDb vs MC OLS + CORRELATION + CO-OCCURRENCE -->
    <div class="grid-3" style="margin-bottom:14px;">
      <div class="card accent-emerald">
        <div class="card-title"><span>IMDb vs Metacritic + OLS</span><span class="badge-pill">R²={{ fmtNum(imdbMcReg.reg.r2, 3) }}</span></div>
        <EChartBox :option="imdbMcOption" height="315px" @pointClick="p => openFilmById(p.data?.filmId)" />
      </div>
      <div class="card accent-purple">
        <div class="card-title"><span>Feature Correlation Matrix</span><span class="badge-pill">{{ corrMode === 'spearman' ? 'Spearman ρ' : 'Pearson r' }}</span></div>
        <EChartBox :option="corrOption" height="315px" />
      </div>
      <div class="card accent-purple">
        <div class="card-title"><span>Genre Co-Occurrence Matrix</span><span class="badge-pill">Top 10</span></div>
        <EChartBox :option="coocOption" height="315px" />
      </div>
    </div>

    <!-- ROW 4: DIRECTORS + GENRE BOXPLOT + BLAND-ALTMAN -->
    <div class="grid-3" style="margin-bottom:14px;">
      <div class="card accent-gold">
        <div class="card-title"><span>Top Auteur Directors</span><span class="badge-pill">Gini={{ fmtNum(metrics.dirLorenz.gini, 3) }}</span></div>
        <EChartBox :option="directorsOption" height="315px" />
      </div>
      <div class="card accent-cyan">
        <div class="card-title"><span>IMDb Score Boxplot by Genre</span><span class="badge-pill">Min/Q1/Med/Q3/Max</span></div>
        <EChartBox :option="boxplotOption" height="315px" />
      </div>
      <div class="card accent-pink">
        <div class="card-title"><span>Couple Bland-Altman Plot</span><span class="badge-pill">n={{ metrics.couple.n }}</span></div>
        <EChartBox v-if="metrics.couple.n > 0" :option="blandAltmanOption" height="315px" @pointClick="p => openFilmById(p.data?.filmId)" />
        <div v-else style="height:315px;display:flex;align-items:center;justify-content:center;text-align:center;color:var(--text-muted);font-size:12.5px;padding:24px;">
          Score films with both Wife &amp; Husband ratings inside any Film Dossier to unlock live Bland-Altman agreement limits (±1.96 SD), bias, MAE, RMSE, and Pearson r.
        </div>
      </div>
    </div>

    <!-- ROW 5: STORAGE TREEMAP + GB/HR DENSITY + TOP ACTORS -->
    <div class="grid-3" style="margin-bottom:14px;">
      <div class="card accent-purple">
        <div class="card-title"><span>Vault Storage Treemap</span><span class="badge-pill">{{ fmtNum(metrics.totalGb / 1024, 2) }} TB</span></div>
        <div class="tier-legend">
          <span v-for="tl in TIER_LEGEND" :key="tl.label" class="tier-legend-item">
            <span class="tier-swatch" :style="{ background: tl.color }"></span>{{ tl.label }}
          </span>
        </div>
        <EChartBox :option="driveOption" height="252px" />
      </div>
      <div class="card accent-emerald">
        <div class="card-title"><span>Bitrate Proxy (GB/hr) + KDE</span><span class="badge-pill">p95={{ fmtNum(metrics.gbHrDesc.p95, 1) }} GB/h</span></div>
        <EChartBox :option="bitrateOption" height="270px" />
      </div>
      <div class="card accent-purple">
        <div class="card-title"><span>Most-Featured Actors</span><span class="badge-pill">IMDb Cast</span></div>
        <div style="display:flex;flex-wrap:wrap;gap:6px;padding-top:6px;">
          <span v-for="[actor, cnt] in topActors" :key="actor" class="actor-chip">
            {{ actor }} <strong>×{{ cnt }}</strong>
          </span>
        </div>
      </div>
    </div>

    <!-- LEADERBOARD / DIVERGENCE / 4K UPGRADE CANDIDATES -->
    <div class="card accent-purple">
      <div class="card-title">
        <span>Bayesian Gems, Divergence Outliers &amp; 4K Upgrade Candidates</span>
        <select class="select" v-model="tableSort">
          <option value="bayes">Sort: Bayesian Weighted IMDb</option>
          <option value="residual">Sort: |Audience vs Critic Residual|</option>
          <option value="upgrade">Sort: Best 4K/Remux Upgrade Candidates</option>
          <option value="sizeGb">Sort: Largest Files (GB)</option>
          <option value="runtime">Sort: Longest Runtime</option>
          <option value="year">Sort: Oldest Archival Year</option>
        </select>
      </div>
      <div style="overflow-x:auto;">
        <table class="data-table">
          <thead>
            <tr>
              <th>#</th><th>Film</th><th>Year</th><th>Director</th><th>IMDb</th><th>MC</th><th>Bayes</th><th>Residual</th><th>Runtime</th><th>Size</th><th>GB/hr</th><th>Format</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="(r, idx) in leaderboard" :key="r.f.id" style="cursor:pointer;" @click="openFilmById(r.f.id)">
              <td>{{ idx + 1 }}</td>
              <td><strong data-no-i18n>{{ r.f.title }}</strong></td>
              <td>{{ r.f.year || '–' }}</td>
              <td style="color:var(--text-muted);font-size:11.5px;">{{ (r.f.directors || []).slice(0, 1).join('') || '–' }}</td>
              <td style="color:var(--gold);font-weight:700;">{{ r.f.imdbRating || '–' }}</td>
              <td>{{ r.f.metacriticScore || '–' }}</td>
              <td style="color:var(--cyan);">{{ r.bayes > 0 ? fmtNum(r.bayes, 2) : '–' }}</td>
              <td :style="{ color: r.res === null ? 'var(--text-dim)' : (r.res >= 0 ? 'var(--emerald)' : 'var(--rose)') }">
                {{ r.res === null ? '–' : ((r.res >= 0 ? '+' : '') + fmtNum(r.res, 1)) }}
              </td>
              <td>{{ r.f.runtimeMin ? r.f.runtimeMin + 'm' : '–' }}</td>
              <td>{{ fmtNum(r.f.sizeGb || 0, 1) }}G</td>
              <td>{{ r.gbHr > 0 ? fmtNum(r.gbHr, 2) : '–' }}</td>
              <td style="font-size:11px;">
                {{ r.f.isHdrOrDoVi ? 'HDR/DoVi' : (r.f.is4K ? '4K SDR' : (r.f.isArchivalMaster ? '35mm' : 'SDR')) }}
              </td>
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
.ld-bar { height: 7px; background: var(--bg-input); border-radius: 4px; overflow: hidden; }
.ld-bar > div { height: 100%; border-radius: 4px; }
.actor-chip {
  font-size: 12px;
  padding: 5px 10px;
  border-radius: 99px;
  background: rgba(255,255,255,0.04);
  border: 1px solid var(--border);
  color: var(--text-main);
}
.actor-chip strong { color: var(--gold); margin-left: 3px; }
.tier-legend {
  display: flex;
  flex-wrap: wrap;
  gap: 8px 12px;
  font-size: 11px;
  color: var(--text-muted);
  margin: 0 0 8px 0;
}
.tier-legend-item {
  display: inline-flex;
  align-items: center;
  gap: 5px;
}
.tier-swatch {
  width: 9px;
  height: 9px;
  border-radius: 2px;
  flex-shrink: 0;
}
</style>
