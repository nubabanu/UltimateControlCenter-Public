// Pure white-box statistical & unsupervised ML engine (zero black boxes, deterministic seeding)

export function validNums(arr) {
  return arr.filter(v => typeof v === 'number' && Number.isFinite(v));
}

function kahanSum(values) {
  let sumVal = 0;
  let c = 0;
  for (const raw of values) {
    const x = Number(raw);
    if (!Number.isFinite(x)) continue;
    const t = sumVal + x;
    if (Math.abs(sumVal) >= Math.abs(x)) {
      c += (sumVal - t) + x;
    } else {
      c += (x - t) + sumVal;
    }
    sumVal = t;
  }
  const res = sumVal + c;
  return Object.is(res, -0) ? 0 : res;
}

export function preciseSum(values) {
  if (!values) return 0;
  if (typeof Math.sumPrecise === 'function') {
    try {
      const res = Math.sumPrecise(values);
      if (Number.isFinite(res)) return Object.is(res, -0) ? 0 : res;
    } catch {
      // Fallback to compensated summation if input contained non-number elements
    }
  }
  return kahanSum(values);
}

export function sum(arr) {
  return preciseSum(arr);
}

export function mean(arr) {
  const v = validNums(arr);
  return v.length ? preciseSum(v) / v.length : 0;
}

export function quantile(sorted, q) {
  if (!sorted.length) return 0;
  const pos = (sorted.length - 1) * q;
  const base = Math.floor(pos);
  const rest = pos - base;
  return sorted[base + 1] !== undefined
    ? sorted[base] + rest * (sorted[base + 1] - sorted[base])
    : sorted[base];
}

export function describe(raw) {
  const v = validNums(raw).slice().sort((a, b) => a - b);
  const n = v.length;
  if (!n) {
    return { n: 0, mean: 0, std: 0, min: 0, p5: 0, p25: 0, median: 0, p75: 0, p95: 0, max: 0, iqr: 0, skew: 0, kurt: 0, sum: 0 };
  }
  const total = preciseSum(v);
  const m = total / n;
  const d2Arr = new Array(n);
  const d3Arr = new Array(n);
  const d4Arr = new Array(n);
  for (let i = 0; i < n; i++) {
    const d = v[i] - m;
    const d2 = d * d;
    d2Arr[i] = d2;
    d3Arr[i] = d2 * d;
    d4Arr[i] = d2 * d2;
  }
  const m2 = preciseSum(d2Arr);
  const m3 = preciseSum(d3Arr);
  const m4 = preciseSum(d4Arr);
  const variance = m2 / n;
  const sd = Math.sqrt(variance);
  const skew = sd > 1e-12 ? (m3 / n) / (sd * sd * sd) : 0;
  const kurt = sd > 1e-12 ? (m4 / n) / (variance * variance) - 3 : 0; // excess kurtosis
  const p25 = quantile(v, 0.25);
  const p75 = quantile(v, 0.75);
  return {
    n,
    sum: total,
    mean: m,
    std: sd,
    min: v[0],
    p5: quantile(v, 0.05),
    p25,
    median: quantile(v, 0.5),
    p75,
    p95: quantile(v, 0.95),
    max: v[n - 1],
    iqr: p75 - p25,
    skew,
    kurt
  };
}

export function histogramWithKde(raw, bins = 18, minOverride = null, maxOverride = null) {
  const v = validNums(raw);
  if (!v.length) return { labels: [], edges: [], counts: [], kde: [], stats: describe([]) };
  const s = describe(v);
  const lo = minOverride !== null ? minOverride : s.min;
  const hi = maxOverride !== null ? maxOverride : (s.max > lo ? s.max : lo + 1);
  const width = (hi - lo) / bins;
  const counts = new Array(bins).fill(0);
  const edges = [];
  const labels = [];
  for (let i = 0; i < bins; i++) {
    const a = lo + i * width;
    const b = a + width;
    edges.push([a, b]);
    labels.push((a + b) / 2);
  }
  for (let i = 0; i < v.length; i++) {
    let idx = Math.floor((v[i] - lo) / width);
    if (idx >= bins) idx = bins - 1;
    if (idx < 0) idx = 0;
    counts[idx]++;
  }
  // Gaussian KDE with Silverman's rule of thumb scaled to expected histogram bin counts
  const sigma = s.iqr > 0 ? Math.min(s.std || s.iqr / 1.34, s.iqr / 1.34) : (s.std || width);
  const bw = Math.max(width * 0.65, 0.9 * sigma * Math.pow(v.length, -0.2));
  const invNorm = (v.length * width) / (v.length * bw * Math.sqrt(2 * Math.PI));
  const kernels = new Array(v.length);
  const kde = labels.map(x => {
    for (let i = 0; i < v.length; i++) {
      const z = (x - v[i]) / bw;
      kernels[i] = Math.exp(-0.5 * z * z);
    }
    const k = preciseSum(kernels);
    return +(k * invNorm).toFixed(2);
  });
  return { labels, edges, counts, kde, stats: s, bw };
}

export function lorenzAndGini(raw) {
  const v = validNums(raw).filter(x => x > 0).sort((a, b) => a - b);
  const n = v.length;
  if (!n) return { gini: 0, points: [[0, 0], [100, 100]], topShares: { p1: 0, p5: 0, p10: 0, p20: 0 }, hhi: 0 };
  const total = preciseSum(v);
  if (total <= 0) return { gini: 0, points: [[0, 0], [100, 100]], topShares: { p1: 0, p5: 0, p10: 0, p20: 0 }, hhi: 0 };
  let cum = 0;
  const areaTerms = new Array(n);
  const hhiTerms = new Array(n);
  const pts = [[0, 0]];
  const step = Math.max(1, Math.floor(n / 80));
  for (let i = 0; i < n; i++) {
    const share = v[i] / total;
    hhiTerms[i] = share * share;
    const prevCum = cum;
    cum += v[i];
    areaTerms[i] = ((prevCum + cum) / (2 * total)) * (1 / n);
    if ((i + 1) % step === 0 || i === n - 1) {
      pts.push([+(((i + 1) / n) * 100).toFixed(2), +((cum / total) * 100).toFixed(2)]);
    }
  }
  const area = preciseSum(areaTerms);
  const hhi = preciseSum(hhiTerms);
  const gini = Math.max(0, Math.min(1, 1 - 2 * area));
  const topShare = pct => {
    const k = Math.max(1, Math.ceil(n * pct));
    return (preciseSum(v.slice(n - k)) / total) * 100;
  };
  return {
    gini,
    hhi,
    n,
    total,
    points: pts,
    topShares: { p1: topShare(0.01), p5: topShare(0.05), p10: topShare(0.10), p20: topShare(0.20) }
  };
}

export function shannonEntropy(countMap) {
  const vals = Object.values(countMap).filter(x => x > 0);
  const k = vals.length;
  const total = preciseSum(vals);
  if (!total || k <= 1) return { bits: 0, maxBits: 0, evenness: 0, categories: k };
  const terms = new Array(k);
  for (let i = 0; i < k; i++) {
    const p = vals[i] / total;
    terms[i] = -p * Math.log2(p);
  }
  const h = preciseSum(terms);
  const maxBits = Math.log2(k);
  return { bits: h, maxBits, evenness: maxBits > 0 ? h / maxBits : 0, categories: k };
}

export function ranks(arr) {
  const indexed = arr.map((v, i) => ({ v, i })).sort((a, b) => a.v - b.v);
  const out = new Array(arr.length);
  let i = 0;
  while (i < indexed.length) {
    let j = i;
    while (j + 1 < indexed.length && indexed[j + 1].v === indexed[i].v) j++;
    const avgRank = (i + j) / 2 + 1;
    for (let k = i; k <= j; k++) out[indexed[k].i] = avgRank;
    i = j + 1;
  }
  return out;
}

export function pearsonR(xs, ys) {
  const px = [];
  const py = [];
  for (let i = 0; i < xs.length; i++) {
    if (Number.isFinite(xs[i]) && Number.isFinite(ys[i])) {
      px.push(xs[i]);
      py.push(ys[i]);
    }
  }
  const n = px.length;
  if (n < 3) return { r: 0, n };
  const mx = preciseSum(px) / n;
  const my = preciseSum(py) / n;
  const numTerms = new Array(n);
  const dx2Terms = new Array(n);
  const dy2Terms = new Array(n);
  for (let i = 0; i < n; i++) {
    const dx = px[i] - mx;
    const dy = py[i] - my;
    numTerms[i] = dx * dy;
    dx2Terms[i] = dx * dx;
    dy2Terms[i] = dy * dy;
  }
  const num = preciseSum(numTerms);
  const dx2 = preciseSum(dx2Terms);
  const dy2 = preciseSum(dy2Terms);
  const denom = Math.sqrt(dx2 * dy2);
  return { r: denom > 1e-12 ? num / denom : 0, n };
}

export function spearmanRho(xs, ys) {
  const px = [], py = [];
  for (let i = 0; i < xs.length; i++) {
    if (Number.isFinite(xs[i]) && Number.isFinite(ys[i])) { px.push(xs[i]); py.push(ys[i]); }
  }
  if (px.length < 3) return { rho: 0, n: px.length };
  const rx = ranks(px);
  const ry = ranks(py);
  const { r, n } = pearsonR(rx, ry);
  return { rho: r, n };
}

export function olsRegression(xs, ys) {
  const pts = [];
  for (let i = 0; i < xs.length; i++) {
    if (Number.isFinite(xs[i]) && Number.isFinite(ys[i])) pts.push({ x: xs[i], y: ys[i], idx: i });
  }
  const n = pts.length;
  if (n < 3) return { slope: 0, intercept: 0, r: 0, r2: 0, rse: 0, n, residuals: new Map(), minX: 0, maxX: 0 };
  const mx = preciseSum(pts.map(p => p.x)) / n;
  const my = preciseSum(pts.map(p => p.y)) / n;
  const sxyTerms = new Array(n);
  const sxxTerms = new Array(n);
  const syyTerms = new Array(n);
  for (let i = 0; i < n; i++) {
    const dx = pts[i].x - mx;
    const dy = pts[i].y - my;
    sxyTerms[i] = dx * dy;
    sxxTerms[i] = dx * dx;
    syyTerms[i] = dy * dy;
  }
  const sxy = preciseSum(sxyTerms);
  const sxx = preciseSum(sxxTerms);
  const syy = preciseSum(syyTerms);
  const slope = sxx > 1e-12 ? sxy / sxx : 0;
  const intercept = my - slope * mx;
  const sseTerms = new Array(n);
  const residuals = new Map();
  let minX = pts[0].x, maxX = pts[0].x;
  for (let i = 0; i < n; i++) {
    const p = pts[i];
    const pred = intercept + slope * p.x;
    const res = p.y - pred;
    sseTerms[i] = res * res;
    if (p.x < minX) minX = p.x;
    if (p.x > maxX) maxX = p.x;
    residuals.set(p.idx, res);
  }
  const sse = preciseSum(sseTerms);
  const rse = n > 2 ? Math.sqrt(sse / (n - 2)) : 0;
  const r2 = syy > 1e-12 ? Math.max(0, 1 - sse / syy) : 0;
  const r = Math.sqrt(r2) * (slope >= 0 ? 1 : -1);
  return { slope, intercept, r, r2, rse, n, residuals, minX, maxX };
}

export function correlationMatrix(columns, mode = 'pearson') {
  const k = columns.length;
  const data = [];
  const sampleSizes = [];
  for (let i = 0; i < k; i++) {
    const rowN = [];
    for (let j = 0; j < k; j++) {
      if (i === j) {
        data.push([j, k - 1 - i, 1]);
        rowN.push(validNums(columns[i].values).length);
      } else {
        const res = mode === 'spearman'
          ? spearmanRho(columns[i].values, columns[j].values)
          : pearsonR(columns[i].values, columns[j].values);
        const val = mode === 'spearman' ? res.rho : res.r;
        data.push([j, k - 1 - i, +val.toFixed(2)]);
        rowN.push(res.n);
      }
    }
    sampleSizes.push(rowN);
  }
  return { labels: columns.map(c => c.label), data, sampleSizes };
}

// Exact 2D PCA via standardized covariance matrix + power iteration with Hotelling deflation
export function pca2D(rawMatrix, featureNames) {
  const n = rawMatrix.length;
  if (n < 5 || !featureNames.length) {
    return { coords: [], varExp: [0, 0], totalVarExp: 0, loadings1: [], loadings2: [] };
  }
  const d = featureNames.length;
  const means = new Array(d).fill(0);
  const stds = new Array(d).fill(0);
  const colBuf = new Array(n);
  for (let j = 0; j < d; j++) {
    for (let i = 0; i < n; i++) colBuf[i] = rawMatrix[i][j];
    means[j] = preciseSum(colBuf) / n;
    for (let i = 0; i < n; i++) {
      const df = rawMatrix[i][j] - means[j];
      colBuf[i] = df * df;
    }
    stds[j] = Math.sqrt(preciseSum(colBuf) / n) || 1;
  }

  const Z = rawMatrix.map(row => row.map((val, j) => (val - means[j]) / stds[j]));

  // Covariance matrix (d x d) via preciseSum
  const cov = Array.from({ length: d }, () => new Array(d).fill(0));
  const denom = Math.max(1, n - 1);
  const prodBuf = new Array(n);
  for (let a = 0; a < d; a++) {
    for (let b = a; b < d; b++) {
      for (let i = 0; i < n; i++) prodBuf[i] = Z[i][a] * Z[i][b];
      const cVal = preciseSum(prodBuf) / denom;
      cov[a][b] = cVal;
      cov[b][a] = cVal;
    }
  }
  const diagVals = new Array(d);
  for (let a = 0; a < d; a++) diagVals[a] = cov[a][a];
  const trace = preciseSum(diagVals);

  const powerEigen = mat => {
    let v = Array.from({ length: d }, (_, i) => Math.sin(i * 1.7 + 0.5) + 1.2);
    const dotBuf = new Array(d);
    const norm = arr => {
      for (let i = 0; i < d; i++) dotBuf[i] = arr[i] * arr[i];
      return Math.sqrt(preciseSum(dotBuf)) || 1;
    };
    let nv = norm(v);
    v = v.map(x => x / nv);
    let eig = 0;
    for (let it = 0; it < 60; it++) {
      const w = new Array(d).fill(0);
      for (let a = 0; a < d; a++) {
        for (let b = 0; b < d; b++) dotBuf[b] = mat[a][b] * v[b];
        w[a] = preciseSum(dotBuf);
      }
      for (let i = 0; i < d; i++) dotBuf[i] = w[i] * v[i];
      eig = preciseSum(dotBuf);
      const nw = norm(w);
      if (nw < 1e-12) break;
      v = w.map(x => x / nw);
    }
    return { val: Math.max(0, eig), vec: v };
  };

  const pc1 = powerEigen(cov);
  const cov2 = cov.map((row, a) => row.map((val, b) => val - pc1.val * pc1.vec[a] * pc1.vec[b]));
  const pc2 = powerEigen(cov2);

  // Orient sign deterministically so largest magnitude loading is positive
  const fixSign = vec => {
    let maxI = 0;
    for (let i = 1; i < vec.length; i++) if (Math.abs(vec[i]) > Math.abs(vec[maxI])) maxI = i;
    return vec[maxI] < 0 ? vec.map(x => -x) : vec;
  };
  const v1 = fixSign(pc1.vec);
  const v2 = fixSign(pc2.vec);

  const projX = new Array(d);
  const projY = new Array(d);
  const coords = Z.map(row => {
    for (let j = 0; j < d; j++) {
      projX[j] = row[j] * v1[j];
      projY[j] = row[j] * v2[j];
    }
    return [preciseSum(projX), preciseSum(projY)];
  });

  const var1 = trace > 0 ? (pc1.val / trace) * 100 : 0;
  const var2 = trace > 0 ? (pc2.val / trace) * 100 : 0;

  return {
    coords,
    Z,
    varExp: [var1, var2],
    totalVarExp: var1 + var2,
    loadings1: featureNames.map((name, i) => ({ name, val: v1[i] })).sort((a, b) => Math.abs(b.val) - Math.abs(a.val)),
    loadings2: featureNames.map((name, i) => ({ name, val: v2[i] })).sort((a, b) => Math.abs(b.val) - Math.abs(a.val))
  };
}

// Deterministic K-Means++ on standardized feature vectors with mean silhouette score
export function kMeans(Z, k = 4, maxIter = 30) {
  const n = Z.length;
  if (!n || k < 2 || n <= k) return { labels: new Array(n).fill(0), silhouette: 0, centroids: [] };
  const d = Z[0].length;
  const sqDist = (a, b) => {
    let s = 0;
    for (let j = 0; j < d; j++) { const df = a[j] - b[j]; s += df * df; }
    return s;
  };

  // Deterministic farthest-point seeding (deterministic k-means++ variant)
  const centroids = [Z[0].slice()];
  while (centroids.length < k) {
    let bestIdx = 0, bestD = -1;
    for (let i = 0; i < n; i++) {
      let minD = Infinity;
      for (const c of centroids) {
        const dist = sqDist(Z[i], c);
        if (dist < minD) minD = dist;
      }
      if (minD > bestD) { bestD = minD; bestIdx = i; }
    }
    centroids.push(Z[bestIdx].slice());
  }

  const labels = new Array(n).fill(0);
  for (let iter = 0; iter < maxIter; iter++) {
    let changed = 0;
    for (let i = 0; i < n; i++) {
      let best = 0, minD = Infinity;
      for (let c = 0; c < k; c++) {
        const dist = sqDist(Z[i], centroids[c]);
        if (dist < minD) { minD = dist; best = c; }
      }
      if (labels[i] !== best) { labels[i] = best; changed++; }
    }
    if (!changed && iter > 0) break;
    const counts = new Array(k).fill(0);
    const sums = Array.from({ length: k }, () => new Array(d).fill(0));
    for (let i = 0; i < n; i++) {
      const c = labels[i];
      counts[c]++;
      for (let j = 0; j < d; j++) sums[c][j] += Z[i][j];
    }
    for (let c = 0; c < k; c++) {
      if (counts[c] > 0) {
        for (let j = 0; j < d; j++) centroids[c][j] = sums[c][j] / counts[c];
      }
    }
  }

  // Approximate mean silhouette score (sampled up to 220 points for instant 0ms UI)
  const step = Math.max(1, Math.floor(n / 220));
  const silTerms = [];
  for (let i = 0; i < n; i += step) {
    const ci = labels[i];
    const intra = [];
    const interSums = new Array(k).fill(0);
    const interCnts = new Array(k).fill(0);
    for (let j = 0; j < n; j++) {
      if (i === j) continue;
      const dist = Math.sqrt(sqDist(Z[i], Z[j]));
      if (labels[j] === ci) intra.push(dist);
      else { interSums[labels[j]] += dist; interCnts[labels[j]]++; }
    }
    if (!intra.length) continue;
    const a = preciseSum(intra) / intra.length;
    let b = Infinity;
    for (let c = 0; c < k; c++) {
      if (c !== ci && interCnts[c] > 0) {
        b = Math.min(b, interSums[c] / interCnts[c]);
      }
    }
    if (!Number.isFinite(b)) continue;
    silTerms.push((b - a) / Math.max(a, b, 1e-9));
  }
  return { labels, centroids, silhouette: silTerms.length ? preciseSum(silTerms) / silTerms.length : 0 };
}

// IMDb-style Bayesian Weighted Rating: WR = (v/(v+m))*R + (m/(v+m))*C
// Requires a real positive vote sample (v > 0); 0-vote non-Steam scores must not shrink 100% to globalMean.
export function bayesianRating(rating, votes, globalMean, priorM) {
  if (!Number.isFinite(rating) || rating <= 0) return 0;
  if (!Number.isFinite(votes) || votes <= 0) return 0;
  const v = votes;
  return (v / (v + priorM)) * rating + (priorM / (v + priorM)) * globalMean;
}

export function fmtNum(x, digits = 2) {
  return Number.isFinite(x) ? x.toFixed(digits) : '0';
}

// Semantic KDE Breeze 5-color cluster palette (Cyan, Emerald, Gold, Purple, Rose + Soft Cyan for k=6)
export const CLUSTER_COLORS = ['#3daee9', '#2ec474', '#f0a832', '#b678eb', '#f06270', '#22c2bc', '#ee8444', '#f06aa9'];
