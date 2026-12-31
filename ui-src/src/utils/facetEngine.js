// Unified multi-facet search, tri-state include/exclude, boolean DSL, advisory severity & Bayesian sort engine
// Accelerated with ES2025 Set algebra (isDisjointFrom / isSubsetOf), Iterator helpers, Object.groupBy,
// ES2026 RegExp.escape, WeakMap per-item Set caching, single-pass facet counting & off-thread Web Worker.

export const ADVISORY_CATEGORIES = [
  { key: 'nudity', label: 'Sex & Nudity', short: 'Nudity' },
  { key: 'violence', label: 'Violence & Gore', short: 'Violence' },
  { key: 'profanity', label: 'Profanity', short: 'Profanity' },
  { key: 'alcohol', label: 'Alcohol / Drugs', short: 'Drugs' },
  { key: 'frightening', label: 'Frightening / Intense', short: 'Intense' }
];

export const ADVISORY_MODES = [
  { value: 'any', label: 'Any' },
  { value: 'none', label: 'None Only' },
  { value: 'mild', label: '≤ Mild' },
  { value: 'moderate', label: '≤ Moderate' },
  { value: 'has_any', label: 'Any Present' },
  { value: 'severe_only', label: 'Severe Only' }
];

const HAS_NATIVE_SET_ALGEBRA =
  typeof Set !== 'undefined'
  && typeof Set.prototype.isDisjointFrom === 'function'
  && typeof Set.prototype.isSubsetOf === 'function';

function setsAreDisjoint(setA, setB) {
  if (HAS_NATIVE_SET_ALGEBRA) return setA.isDisjointFrom(setB);
  const [smaller, larger] = setA.size <= setB.size ? [setA, setB] : [setB, setA];
  for (const v of smaller) {
    if (larger.has(v)) return false;
  }
  return true;
}

function setIsSubsetOf(subSet, superSet) {
  if (HAS_NATIVE_SET_ALGEBRA) return subSet.isSubsetOf(superSet);
  if (subSet.size > superSet.size) return false;
  for (const v of subSet) {
    if (!superSet.has(v)) return false;
  }
  return true;
}

export function escapeRegExpSafe(str) {
  const s = String(str ?? '');
  return typeof RegExp.escape === 'function'
    ? RegExp.escape(s)
    : s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

export function groupFacetItemsBy(items, keyFn) {
  const list = Array.isArray(items) ? items : Array.from(items || []);
  if (typeof Object.groupBy === 'function') {
    return Object.groupBy(list, keyFn);
  }
  const grouped = Object.create(null);
  for (let i = 0; i < list.length; i++) {
    const item = list[i];
    const key = String(keyFn(item, i));
    if (!grouped[key]) grouped[key] = [];
    grouped[key].push(item);
  }
  return grouped;
}

export function severityRank(raw) {
  const s = String(raw || '').trim().toLowerCase();
  if (s === 'none') return 0;
  if (s === 'mild') return 1;
  if (s === 'moderate') return 2;
  if (s === 'severe') return 3;
  return -1;
}

export function getAdvisorySeverity(item, catKey) {
  const pg = item?.parentsGuide;
  if (!pg || typeof pg !== 'object') return '';
  const entry = pg[catKey] || pg[catKey.toUpperCase()] || pg[catKey.toLowerCase()];
  if (!entry) return '';
  if (typeof entry === 'string') return entry;
  return String(entry.severity || '').trim();
}

export function getAdvisoryMeta(item, catKey) {
  const pg = item?.parentsGuide;
  if (!pg || typeof pg !== 'object') return null;
  const entry = pg[catKey] || pg[catKey.toUpperCase()] || pg[catKey.toLowerCase()];
  if (!entry || typeof entry !== 'object') return null;
  return {
    severity: String(entry.severity || 'Unknown'),
    items: Number(entry.items || 0),
    votes: entry.votes || null
  };
}

export function createEmptyFacetState(defaultSort = 'default', defaultDir = 'desc') {
  return {
    query: '',
    facets: {},      // { [groupKey]: { mode: 'or'|'and', include: string[], exclude: string[] } }
    ranges: {},      // { [rangeKey]: { min: number|null, max: number|null } }
    advisories: {},  // { nudity: 'any', violence: 'any', ... }
    hideUnknownAdvisory: false,
    sort: defaultSort,
    sortDir: defaultDir,
    shuffleSeed: 0
  };
}

export function normalizeFacetState(raw, defaultSort = 'default', defaultDir = 'desc') {
  const base = createEmptyFacetState(defaultSort, defaultDir);
  if (!raw || typeof raw !== 'object') return base;
  return {
    query: typeof raw.query === 'string' ? raw.query : '',
    facets: raw.facets && typeof raw.facets === 'object' ? raw.facets : {},
    ranges: raw.ranges && typeof raw.ranges === 'object' ? raw.ranges : {},
    advisories: raw.advisories && typeof raw.advisories === 'object' ? raw.advisories : {},
    hideUnknownAdvisory: Boolean(raw.hideUnknownAdvisory),
    sort: typeof raw.sort === 'string' && raw.sort ? raw.sort : defaultSort,
    sortDir: raw.sortDir === 'asc' ? 'asc' : 'desc',
    shuffleSeed: Number(raw.shuffleSeed || 0)
  };
}

export function cycleFacetValue(state, groupKey, value) {
  if (!state.facets) state.facets = {};
  if (!state.facets[groupKey]) state.facets[groupKey] = { mode: 'or', include: [], exclude: [] };
  const grp = state.facets[groupKey];
  const val = String(value);
  const valLow = val.toLowerCase();
  const incIdx = grp.include.findIndex(x => x.toLowerCase() === valLow);
  const excIdx = grp.exclude.findIndex(x => x.toLowerCase() === valLow);
  if (incIdx === -1 && excIdx === -1) {
    grp.include.push(val);
  } else if (incIdx !== -1) {
    grp.include.splice(incIdx, 1);
    grp.exclude.push(val);
  } else {
    grp.exclude.splice(excIdx, 1);
  }
}

export function getFacetPillState(state, groupKey, value) {
  const grp = state?.facets?.[groupKey];
  if (!grp) return 0;
  const v = String(value).toLowerCase();
  if ((grp.include || []).some(x => x.toLowerCase() === v)) return 1;
  if ((grp.exclude || []).some(x => x.toLowerCase() === v)) return -1;
  return 0;
}

export function toggleFacetMode(state, groupKey) {
  if (!state.facets) state.facets = {};
  if (!state.facets[groupKey]) state.facets[groupKey] = { mode: 'or', include: [], exclude: [] };
  state.facets[groupKey].mode = state.facets[groupKey].mode === 'and' ? 'or' : 'and';
}

export function countActiveFilters(state) {
  let n = 0;
  if (String(state?.query || '').trim()) n++;
  if (state?.hideUnknownAdvisory) n++;
  for (const grp of Object.values(state?.facets || {})) {
    n += (grp?.include?.length || 0) + (grp?.exclude?.length || 0);
  }
  for (const rg of Object.values(state?.ranges || {})) {
    if (rg && (rg.min !== null && rg.min !== '' && rg.min !== undefined)) n++;
    if (rg && (rg.max !== null && rg.max !== '' && rg.max !== undefined)) n++;
  }
  for (const v of Object.values(state?.advisories || {})) {
    if (v && v !== 'any') n++;
  }
  return n;
}

// Parse inline power-user DSL:
// Supports quoted phrases, -exclude terms, field:val, field>=num, field<=num, field:min..max, -field:val
export function parseSearchDsl(rawQuery) {
  const terms = [];
  const excludeTerms = [];
  const ops = [];
  const str = String(rawQuery || '').trim();
  if (!str) return { terms, excludeTerms, ops };

  const tokenRe = /(-?[a-z_]+(?::|>=|<=|>|<)(?:"[^"]+"|\S+))|(-?"[^"]+")|(\S+)/gi;
  let m;
  while ((m = tokenRe.exec(str)) !== null) {
    const tok = m[0];
    if (m[1]) {
      const neg = tok.startsWith('-');
      const body = neg ? tok.slice(1) : tok;
      const opMatch = body.match(/^([a-z_]+)(:|>=|<=|>|<)(.+)$/i);
      if (opMatch) {
        const field = opMatch[1].toLowerCase();
        const op = opMatch[2];
        const val = opMatch[3].replace(/^"|"$/g, '').trim();
        if (op === ':' && val.includes('..')) {
          const [lo, hi] = val.split('..');
          ops.push({ field, op: 'range', min: parseDslNum(lo), max: parseDslNum(hi), neg, raw: tok });
        } else {
          ops.push({ field, op, val, num: parseDslNum(val), neg, raw: tok });
        }
        continue;
      }
    }
    if (tok.startsWith('-') && tok.length > 1) {
      excludeTerms.push(tok.slice(1).replace(/^"|"$/g, '').toLowerCase());
    } else {
      terms.push(tok.replace(/^"|"$/g, '').toLowerCase());
    }
  }
  return { terms, excludeTerms, ops };
}

function parseDslNum(s) {
  const cleaned = String(s || '').replace(/s$/i, '');
  const n = Number(cleaned);
  return Number.isFinite(n) ? n : null;
}

function compareNum(actual, op, target, min, max) {
  const a = Number(actual);
  if (!Number.isFinite(a)) return false;
  if (op === 'range') {
    if (min !== null && a < min) return false;
    if (max !== null && a > max) return false;
    return true;
  }
  if (target === null) return true;
  if (op === '>=') return a >= target;
  if (op === '<=') return a <= target;
  if (op === '>') return a > target;
  if (op === '<') return a < target;
  return a === target;
}

function matchesAdvisoryMode(rank, mode, hideUnknown) {
  if (!mode || mode === 'any') return true;
  if (mode === 'has_any') return rank >= 1;
  if (mode === 'severe_only') return rank === 3;
  if (rank < 0) return !hideUnknown;
  if (mode === 'none') return rank === 0;
  if (mode === 'mild') return rank <= 1;
  if (mode === 'moderate') return rank <= 2;
  return true;
}

function resolveRangeDefValue(item, rDef) {
  if (typeof rDef.get === 'function') return rDef.get(item);
  if (item && item.__ranges && Object.prototype.hasOwnProperty.call(item.__ranges, rDef.key)) {
    return item.__ranges[rDef.key];
  }
  return item?.[rDef.key];
}

function findRangeGetter(schema, ...keys) {
  const ranges = schema?.ranges;
  if (!ranges) return null;
  if (Array.isArray(ranges)) {
    for (const k of keys) {
      const hit = ranges.find(r => r && r.key === k);
      if (hit) {
        if (typeof hit.get === 'function') return hit.get;
        return (it) => resolveRangeDefValue(it, hit);
      }
    }
    return null;
  }
  for (const k of keys) {
    const hit = ranges[k];
    if (hit) {
      if (typeof hit.get === 'function') return hit.get;
      return (it) => resolveRangeDefValue(it, { key: k });
    }
  }
  return null;
}

function getItemFacetValues(item, facetDef) {
  if (item && item.__facets && Object.prototype.hasOwnProperty.call(item.__facets, facetDef.key)) {
    const pre = item.__facets[facetDef.key];
    return Array.isArray(pre) ? pre : [];
  }
  const raw = typeof facetDef.get === 'function' ? facetDef.get(item) : item?.[facetDef.key];
  if (raw === null || raw === undefined || raw === '') return [];
  if (Array.isArray(raw)) {
    const out = [];
    for (let i = 0; i < raw.length; i++) {
      const s = String(raw[i] || '').trim();
      if (s) out.push(s);
    }
    return out;
  }
  const single = String(raw).trim();
  return single ? [single] : [];
}

// Per-item WeakMap cache: item -> Map<cacheKey, { rawValues: string[], lowerSet: Set<string> }>
const _itemFacetCache = new WeakMap();
const _itemSearchTextCache = new WeakMap();
const EXTERNAL_REACTIVE_FACET_KEYS = new Set(['collections', 'labels', 'owned', 'tracked']);
const MUTABLE_FLAG_FACET_KEYS = new Set(['status', 'features', 'completion']);

function buildFacetEntry(rawValues) {
  const lowerSet = new Set();
  for (let i = 0; i < rawValues.length; i++) {
    lowerSet.add(rawValues[i].toLowerCase());
  }
  return { rawValues, lowerSet };
}

function itemMutableFlagsStamp(item) {
  return `${item.isFavorite ? 1 : 0}|${item.isHidden ? 1 : 0}|${item.isWatched ? 1 : 0}|${item.isWatchlist ? 1 : 0}|${item.watchStatus || ''}|${item.completionStatus || ''}|${item.hasOptiScaler ? 1 : 0}|${item.ludusaviBackedUp ? 1 : 0}|${item.hasOverride ? 1 : 0}|${item.alreadyTracked ? 1 : 0}|${item.alreadyOwned ? 1 : 0}`;
}

function getCachedItemFacetEntry(item, schema, fDef) {
  if (!item || typeof item !== 'object') {
    return buildFacetEntry(getItemFacetValues(item, fDef));
  }
  const key = fDef.key;
  // Facets backed by external store.collectionsData / store.savedLibrary closures stay uncached so Vue computed tracks them
  if (!item.__facets && (EXTERNAL_REACTIVE_FACET_KEYS.has(key) || (schema?.serverHandlesPlainTerms && (key === 'features' || key === 'status')))) {
    return buildFacetEntry(getItemFacetValues(item, fDef));
  }
  let perItemMap = _itemFacetCache.get(item);
  if (!perItemMap) {
    perItemMap = new Map();
    _itemFacetCache.set(item, perItemMap);
  }
  const scopePrefix = schema?.scope || 'default';
  const cacheKey = (!item.__facets && MUTABLE_FLAG_FACET_KEYS.has(key))
    ? `${scopePrefix}:${key}:${itemMutableFlagsStamp(item)}`
    : `${scopePrefix}:${key}`;
  let entry = perItemMap.get(cacheKey);
  if (!entry) {
    entry = buildFacetEntry(getItemFacetValues(item, fDef));
    perItemMap.set(cacheKey, entry);
  }
  return entry;
}

function getCachedItemSearchText(item, schema) {
  if (typeof item?.__searchText === 'string') return item.__searchText;
  if (typeof schema?.searchText !== 'function') {
    return String(item?._searchBlob ?? item?.title ?? item?.name ?? '').toLowerCase();
  }
  if (!item || typeof item !== 'object') {
    return String(schema.searchText(item) || '').toLowerCase();
  }
  // If schema has getLabels closure, only cache when labels aren't mutated or key by scope
  const scopeKey = schema?.scope || 'default';
  let map = _itemSearchTextCache.get(item);
  if (!map) {
    map = new Map();
    _itemSearchTextCache.set(item, map);
  }
  const notesStamp = `${item.notes || ''}|${item.userNote || ''}`;
  const fullKey = `${scopeKey}:${notesStamp}`;
  let text = map.get(fullKey);
  if (text === undefined) {
    text = String(schema.searchText(item) || '').toLowerCase();
    map.set(fullKey, text);
  }
  return text;
}

// Pre-computes parsed DSL, lowercase include/exclude Sets, active ranges & active advisories once per query/filter cycle.
export function prepareFacetState(schema, state) {
  const safeState = state || {};
  if (safeState._preparedForSchema === schema && safeState._parsedDsl && safeState._preparedFacetGroups) {
    return safeState;
  }
  const parsedDsl = safeState._parsedDsl || parseSearchDsl(safeState.query);
  const facetGroupsByKey = Object.create(null);
  const activeFacetGroups = [];
  for (const fDef of schema?.facets || []) {
    const grp = safeState.facets?.[fDef.key];
    if (!grp) continue;
    const incArr = grp.include || [];
    const excArr = grp.exclude || [];
    if (!incArr.length && !excArr.length) continue;
    const incSet = new Set();
    const excSet = new Set();
    for (let i = 0; i < incArr.length; i++) incSet.add(String(incArr[i]).toLowerCase());
    for (let i = 0; i < excArr.length; i++) excSet.add(String(excArr[i]).toLowerCase());
    const entry = {
      key: fDef.key,
      fDef,
      mode: grp.mode || 'or',
      incSet,
      excSet,
      hasInc: incSet.size > 0,
      hasExc: excSet.size > 0
    };
    facetGroupsByKey[fDef.key] = entry;
    activeFacetGroups.push(entry);
  }

  const activeRanges = [];
  for (const rDef of schema?.ranges || []) {
    const rg = safeState.ranges?.[rDef.key];
    if (!rg) continue;
    const hasMin = rg.min !== null && rg.min !== '' && rg.min !== undefined;
    const hasMax = rg.max !== null && rg.max !== '' && rg.max !== undefined;
    if (!hasMin && !hasMax) continue;
    activeRanges.push({
      rDef,
      hasMin,
      hasMax,
      minNum: hasMin ? Number(rg.min) : 0,
      maxNum: hasMax ? Number(rg.max) : 0
    });
  }

  const activeAdvisories = [];
  if (schema?.hasAdvisories) {
    for (const cat of ADVISORY_CATEGORIES) {
      const mode = safeState.advisories?.[cat.key] || 'any';
      if (mode !== 'any') activeAdvisories.push({ key: cat.key, mode });
    }
  }

  return {
    ...safeState,
    _preparedForSchema: schema,
    _parsedDsl: parsedDsl,
    _preparedFacetGroups: facetGroupsByKey,
    _activeFacetGroups: activeFacetGroups,
    _activeRanges: activeRanges,
    _activeAdvisories: activeAdvisories
  };
}

export function extractPlainQueryForServer(rawQuery) {
  const dsl = parseSearchDsl(rawQuery);
  return dsl.terms.join(' ').trim();
}

export function extractDslPredicatesForServer(rawQuery) {
  const dsl = parseSearchDsl(rawQuery);
  return { terms: dsl.terms, excludeTerms: dsl.excludeTerms, ops: dsl.ops };
}

function matchesSingleFacetGroup(item, schema, preparedGrp) {
  const itemSet = getCachedItemFacetEntry(item, schema, preparedGrp.fDef).lowerSet;
  if (preparedGrp.hasExc && !setsAreDisjoint(itemSet, preparedGrp.excSet)) {
    return false;
  }
  if (preparedGrp.hasInc) {
    const matched = preparedGrp.mode === 'and'
      ? setIsSubsetOf(preparedGrp.incSet, itemSet)
      : !setsAreDisjoint(itemSet, preparedGrp.incSet);
    if (!matched) return false;
  }
  return true;
}

function matchesBaseNonFacetPredicates(item, schema, prepared) {
  const dsl = prepared._parsedDsl;

  // 1. Free-text + exclude terms + structured DSL ops
  if (dsl.terms.length || dsl.excludeTerms.length || dsl.ops.length) {
    const hay = getCachedItemSearchText(item, schema);
    if (!schema.serverHandlesPlainTerms) {
      for (let i = 0; i < dsl.terms.length; i++) {
        if (!hay.includes(dsl.terms[i])) return false;
      }
    }
    for (let i = 0; i < dsl.excludeTerms.length; i++) {
      if (hay.includes(dsl.excludeTerms[i])) return false;
    }

    // 2. Structured DSL ops
    for (const o of dsl.ops) {
      const f = o.field;
      const vLow = String(o.val || '').toLowerCase();
      let ok = true;

      if (['nudity', 'violence', 'profanity', 'alcohol', 'drugs', 'fright', 'frightening'].includes(f)) {
        const key = f === 'drugs' ? 'alcohol' : (f === 'fright' ? 'frightening' : f);
        const r = severityRank(getAdvisorySeverity(item, key));
        const target = severityRank(vLow);
        if (r < 0) ok = !prepared.hideUnknownAdvisory;
        else if (target >= 0) {
          if (o.op === '<=') ok = r <= target;
          else if (o.op === '>=') ok = r >= target;
          else if (o.op === '<') ok = r < target;
          else if (o.op === '>') ok = r > target;
          else ok = r === target;
        }
      } else if (f === 'decade' && vLow.match(/^\d{4}s?$/)) {
        const start = parseInt(vLow.slice(0, 4), 10);
        const yrFn = findRangeGetter(schema, 'year');
        const yr = yrFn ? Number(yrFn(item)) : Number(item.year || item.releaseYear || 0);
        ok = yr >= start && yr <= start + 9;
      } else if (f === 'year' && findRangeGetter(schema, 'year')) {
        const fn = findRangeGetter(schema, 'year');
        ok = compareNum(fn(item), o.op, o.num, o.min, o.max);
      } else if (['imdb', 'rating'].includes(f) && findRangeGetter(schema, 'imdbRating', 'rating')) {
        const fn = findRangeGetter(schema, 'imdbRating', 'rating');
        ok = compareNum(fn(item), o.op, o.num, o.min, o.max);
      } else if (['mc', 'metacritic'].includes(f) && findRangeGetter(schema, 'metacritic')) {
        const fn = findRangeGetter(schema, 'metacritic');
        ok = compareNum(fn(item), o.op, o.num, o.min, o.max);
      } else if (['votes', 'reviews'].includes(f) && findRangeGetter(schema, 'votes')) {
        const fn = findRangeGetter(schema, 'votes');
        ok = compareNum(fn(item), o.op, o.num, o.min, o.max);
      } else if (['score', 'reviewpct'].includes(f) && findRangeGetter(schema, 'scorePct')) {
        const fn = findRangeGetter(schema, 'scorePct');
        ok = compareNum(fn(item), o.op, o.num, o.min, o.max);
      } else if (['runtime', 'dur', 'duration', 'min'].includes(f) && findRangeGetter(schema, 'runtimeMin', 'durationSec')) {
        const fn = findRangeGetter(schema, 'runtimeMin', 'durationSec');
        ok = compareNum(fn(item), o.op, o.num, o.min, o.max);
      } else if (['hours', 'hltb', 'length'].includes(f) && findRangeGetter(schema, 'estHours')) {
        const fn = findRangeGetter(schema, 'estHours');
        ok = compareNum(fn(item), o.op, o.num, o.min, o.max);
      } else if (['size', 'gb', 'mb'].includes(f) && findRangeGetter(schema, 'sizeGb', 'sizeMb')) {
        const fn = findRangeGetter(schema, 'sizeGb', 'sizeMb');
        ok = compareNum(fn(item), o.op, o.num, o.min, o.max);
      } else if (['fsk', 'pegi', 'usk'].includes(f)) {
        const digits = String(item[f] ?? '').replace(/\D+/g, '');
        const rawAge = digits.length > 0 ? Number(digits) : NaN;
        ok = Number.isFinite(rawAge) && rawAge >= 0 && compareNum(rawAge, o.op, o.num, o.min, o.max);
      } else if (['cert', 'esrb', 'rating_age'].includes(f)) {
        const vals = [item.certificate, item.fsk ? `FSK ${item.fsk}` : '', item.esrb, item.pegi ? `PEGI ${item.pegi}` : '', item.usk ? `USK ${item.usk}` : '']
          .map(x => String(x || '').toLowerCase()).filter(Boolean);
        ok = vals.some(x => x === vLow || x.includes(vLow));
      } else if (['tag', 'kw', 'keyword'].includes(f)) {
        const tags = [...(item.tags || []), ...(item.keywords || [])].map(x => String(x || '').toLowerCase());
        ok = tags.some(x => x.includes(vLow));
      } else if (f === 'genre') {
        const gs = [...(item.genres || []), item.genre || ''].map(x => String(x || '').toLowerCase());
        ok = gs.some(x => x.includes(vLow));
      } else if (['country', 'origin'].includes(f)) {
        ok = (item.countries || []).some(x => String(x || '').toLowerCase().includes(vLow));
      } else if (['lang', 'language'].includes(f)) {
        ok = [...(item.languages || []), item.language || ''].some(x => String(x || '').toLowerCase().includes(vLow));
      } else if (['studio', 'dev', 'publisher', 'network'].includes(f)) {
        const vals = [...(item.studios || []), item.developer || '', item.publisher || '', item.network || ''].map(x => String(x || '').toLowerCase());
        ok = vals.some(x => x.includes(vLow));
      } else if (['dir', 'director', 'cast', 'actor', 'artist'].includes(f)) {
        const vals = [...(item.directors || []), ...(item.stars || []), item.artist || ''].map(x => String(x || '').toLowerCase());
        ok = vals.some(x => x.includes(vLow));
      } else if (f === 'deck') {
        const map = { 3: 'verified', 2: 'playable', 1: 'unsupported', 0: 'unknown' };
        ok = (map[item.deckStatus] || '').includes(vLow);
      } else if (f === 'explicit') {
        const e = String(item.explicit || '').toLowerCase();
        ok = vLow === 'no' || vLow === 'clean' ? (e === 'clean' || e === 'cleaned') : e === 'explicit';
      } else if (f === 'lossless') {
        const fmt = String(item.format || item.primaryFormat || item.codec || '').toUpperCase();
        const isL = Boolean(item.isLossless) || ['FLAC', 'WAV', 'ALAC', 'AIFF'].includes(fmt);
        ok = vLow === 'no' || vLow === 'false' ? !isL : isL;
      } else if (['bpm', 'tempo'].includes(f)) {
        ok = compareNum(Number(item.bpm || 0), o.op, o.num, o.min, o.max);
      } else if (f === 'energy') {
        ok = compareNum(Number(item.energy || 0), o.op, o.num, o.min, o.max);
      } else if (f === 'mood') {
        ok = (item.mood || []).some(x => String(x || '').toLowerCase().includes(vLow));
      } else if (['key', 'musicalkey'].includes(f)) {
        ok = String(item.musicalKey || '').toLowerCase().includes(vLow);
      } else {
        ok = hay.includes(vLow);
      }

      if (o.neg ? ok : !ok) return false;
    }
  }

  // 4. Numeric range sliders/inputs
  for (let i = 0; i < prepared._activeRanges.length; i++) {
    const ar = prepared._activeRanges[i];
    const val = Number(resolveRangeDefValue(item, ar.rDef));
    if (!Number.isFinite(val) || (ar.rDef.ignoreZero && val <= 0)) return false;
    if (ar.hasMin && val < ar.minNum) return false;
    if (ar.hasMax && val > ar.maxNum) return false;
  }

  // 5. IMDb Parents Guide severity filters
  for (let i = 0; i < prepared._activeAdvisories.length; i++) {
    const adv = prepared._activeAdvisories[i];
    const rank = severityRank(getAdvisorySeverity(item, adv.key));
    if (!matchesAdvisoryMode(rank, adv.mode, prepared.hideUnknownAdvisory)) return false;
  }

  return true;
}

export function matchesItemFilters(item, schema, state, skipFacetKey = null) {
  const prepared = prepareFacetState(schema, state);
  if (!matchesBaseNonFacetPredicates(item, schema, prepared)) return false;

  for (let i = 0; i < prepared._activeFacetGroups.length; i++) {
    const pg = prepared._activeFacetGroups[i];
    if (skipFacetKey && pg.key === skipFacetKey) continue;
    if (!matchesSingleFacetGroup(item, schema, pg)) return false;
  }
  return true;
}

export function applyFacetFilters(items, schema, state) {
  if (!items) return [];
  const prepared = prepareFacetState(schema, state);
  return (Array.isArray(items) ? items : Array.from(items)).filter(it => matchesItemFilters(it, schema, prepared, null));
}

export function filterTopFacetItemsLazy(items, schema, state, limit = 120) {
  const maxItems = Math.max(0, Number(limit) || 0);
  if (!items || maxItems === 0) return [];
  const prepared = prepareFacetState(schema, state);
  if (typeof Iterator !== 'undefined' && typeof Iterator.from === 'function') {
    const iter = Iterator.from(items);
    if (typeof iter.filter === 'function' && typeof iter.take === 'function' && typeof iter.toArray === 'function') {
      return iter
        .filter(it => matchesItemFilters(it, schema, prepared, null))
        .take(maxItems)
        .toArray();
    }
  }
  const out = [];
  for (const it of items) {
    if (matchesItemFilters(it, schema, prepared, null)) {
      out.push(it);
      if (out.length >= maxItems) break;
    }
  }
  return out;
}

function accumulateFacetValuesIntoMap(countsMap, item, schema, fDef) {
  const rawVals = getCachedItemFacetEntry(item, schema, fDef).rawValues;
  if (!rawVals.length) return;
  if (rawVals.length === 1) {
    const v = rawVals[0];
    const key = v.toLowerCase();
    const cur = countsMap.get(key);
    if (cur) cur.count++;
    else countsMap.set(key, { value: v, count: 1 });
    return;
  }
  const seen = new Set();
  for (let i = 0; i < rawVals.length; i++) {
    const v = rawVals[i];
    const key = v.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    const cur = countsMap.get(key);
    if (cur) cur.count++;
    else countsMap.set(key, { value: v, count: 1 });
  }
}

// Single-pass facet counter across all facet groups simultaneously:
// Each item is tested once against base predicates and active facet groups;
// - 0 failed facet groups -> contributes to ALL facet count maps
// - 1 failed facet group K -> contributes ONLY to facet K's count map (self-excluded count)
// - >=2 failed facet groups -> contributes to NO facet count maps
export function computeFacetCounts(items, schema, state) {
  const facets = schema?.facets || [];
  if (!facets.length) return {};
  const prepared = prepareFacetState(schema, state);
  const countMaps = new Map();
  const facetDefsByKey = new Map();
  for (let i = 0; i < facets.length; i++) {
    const fDef = facets[i];
    countMaps.set(fDef.key, new Map());
    facetDefsByKey.set(fDef.key, fDef);
  }

  const activeGroups = prepared._activeFacetGroups;
  const list = items || [];

  for (const it of list) {
    if (!matchesBaseNonFacetPredicates(it, schema, prepared)) continue;

    let failedCount = 0;
    let singleFailedKey = null;
    for (let g = 0; g < activeGroups.length; g++) {
      const ag = activeGroups[g];
      if (!matchesSingleFacetGroup(it, schema, ag)) {
        failedCount++;
        singleFailedKey = ag.key;
        if (failedCount > 1) break;
      }
    }

    if (failedCount === 0) {
      for (let f = 0; f < facets.length; f++) {
        const fDef = facets[f];
        accumulateFacetValuesIntoMap(countMaps.get(fDef.key), it, schema, fDef);
      }
    } else if (failedCount === 1 && singleFailedKey !== null) {
      const targetDef = facetDefsByKey.get(singleFailedKey);
      const targetMap = countMaps.get(singleFailedKey);
      if (targetDef && targetMap) {
        accumulateFacetValuesIntoMap(targetMap, it, schema, targetDef);
      }
    }
  }

  const result = {};
  for (let f = 0; f < facets.length; f++) {
    const fDef = facets[f];
    const counts = countMaps.get(fDef.key);
    // Keep already-selected values visible even at count 0
    const grp = state?.facets?.[fDef.key];
    for (const sel of [...(grp?.include || []), ...(grp?.exclude || [])]) {
      const key = String(sel).toLowerCase();
      if (!counts.has(key)) counts.set(key, { value: String(sel), count: 0 });
    }
    const arr = Array.from(counts.values());
    if (fDef.sort === 'label') {
      arr.sort((a, b) => a.value.localeCompare(b.value));
    } else if (fDef.order) {
      const orderLower = fDef.order.map(x => String(x).toLowerCase());
      const idx = v => {
        const i = orderLower.indexOf(v.toLowerCase());
        return i === -1 ? 999 : i;
      };
      arr.sort((a, b) => idx(a.value) - idx(b.value) || b.count - a.count);
    } else {
      arr.sort((a, b) => b.count - a.count || a.value.localeCompare(b.value));
    }
    result[fDef.key] = arr;
  }
  return result;
}

// --- Off-Thread Lazy-Singleton Web Worker Dispatch for Catalogs >= 1,500 Items ---
const FACET_WORKER_THRESHOLD = 1500;
let _facetWorker = null;
let _facetWorkerDisabled = false;
let _workerReqSeq = 0;
let _activeWorkerJob = null; // { id, scope, resolvers, fallbackArgs }
let _queuedWorkerJob = null; // latest-wins coalesced waiting job while worker is busy
const _latestSeqByScope = new Map();
const _latestCountsByScope = new Map();

function clonePlainFacetState(state) {
  const facets = {};
  for (const [k, grp] of Object.entries(state?.facets || {})) {
    if (!grp || typeof grp !== 'object') continue;
    facets[k] = {
      mode: grp.mode === 'and' ? 'and' : 'or',
      include: Array.isArray(grp.include) ? grp.include.map(String) : [],
      exclude: Array.isArray(grp.exclude) ? grp.exclude.map(String) : []
    };
  }
  const ranges = {};
  for (const [k, rg] of Object.entries(state?.ranges || {})) {
    if (!rg || typeof rg !== 'object') continue;
    ranges[k] = {
      min: rg.min !== null && rg.min !== '' && rg.min !== undefined ? Number(rg.min) : null,
      max: rg.max !== null && rg.max !== '' && rg.max !== undefined ? Number(rg.max) : null
    };
  }
  const advisories = {};
  for (const [k, v] of Object.entries(state?.advisories || {})) {
    advisories[k] = String(v || 'any');
  }
  return {
    query: typeof state?.query === 'string' ? state.query : '',
    facets,
    ranges,
    advisories,
    hideUnknownAdvisory: Boolean(state?.hideUnknownAdvisory),
    sort: typeof state?.sort === 'string' ? state.sort : 'default',
    sortDir: state?.sortDir === 'asc' ? 'asc' : 'desc',
    shuffleSeed: Number(state?.shuffleSeed || 0)
  };
}

function buildWorkerWirePayload(items, schema, plainState) {
  const facets = schema?.facets || [];
  const ranges = schema?.ranges || [];
  const dsl = parseSearchDsl(plainState.query);
  const needSearch = dsl.terms.length > 0 || dsl.excludeTerms.length > 0 || dsl.ops.length > 0;
  const needDslOps = dsl.ops.length > 0;
  const hasActiveAdv = Boolean(schema?.hasAdvisories) && ADVISORY_CATEGORIES.some(c => (plainState.advisories?.[c.key] || 'any') !== 'any');
  const needAdvisories = hasActiveAdv || (needDslOps && dsl.ops.some(o => ['nudity', 'violence', 'profanity', 'alcohol', 'drugs', 'fright', 'frightening'].includes(o.field)));

  const wireSchema = {
    scope: String(schema?.scope || 'default'),
    hasAdvisories: Boolean(schema?.hasAdvisories),
    serverHandlesPlainTerms: Boolean(schema?.serverHandlesPlainTerms),
    facets: facets.map(f => ({
      key: f.key,
      sort: f.sort || null,
      order: Array.isArray(f.order) ? f.order.map(String) : null
    })),
    ranges: ranges.map(r => ({
      key: r.key,
      ignoreZero: Boolean(r.ignoreZero)
    }))
  };

  const wireItems = new Array(items.length);
  for (let i = 0; i < items.length; i++) {
    const it = items[i];
    const fObj = Object.create(null);
    for (let f = 0; f < facets.length; f++) {
      const fDef = facets[f];
      fObj[fDef.key] = getCachedItemFacetEntry(it, schema, fDef).rawValues;
    }
    const rObj = Object.create(null);
    for (let r = 0; r < ranges.length; r++) {
      const rDef = ranges[r];
      rObj[rDef.key] = Number(resolveRangeDefValue(it, rDef));
    }
    const row = { __facets: fObj, __ranges: rObj };
    if (needSearch) {
      row.__searchText = getCachedItemSearchText(it, schema);
    }
    if (needAdvisories && it?.parentsGuide) {
      row.parentsGuide = {
        nudity: getAdvisorySeverity(it, 'nudity'),
        violence: getAdvisorySeverity(it, 'violence'),
        profanity: getAdvisorySeverity(it, 'profanity'),
        alcohol: getAdvisorySeverity(it, 'alcohol'),
        frightening: getAdvisorySeverity(it, 'frightening')
      };
    }
    if (needDslOps && it && typeof it === 'object') {
      row.year = it.year;
      row.releaseYear = it.releaseYear;
      row.fsk = it.fsk;
      row.pegi = it.pegi;
      row.usk = it.usk;
      row.certificate = it.certificate;
      row.esrb = it.esrb;
      if (Array.isArray(it.tags)) row.tags = [...it.tags];
      if (Array.isArray(it.keywords)) row.keywords = [...it.keywords];
      if (Array.isArray(it.genres)) row.genres = [...it.genres];
      row.genre = it.genre;
      if (Array.isArray(it.countries)) row.countries = [...it.countries];
      if (Array.isArray(it.languages)) row.languages = [...it.languages];
      row.language = it.language;
      if (Array.isArray(it.studios)) row.studios = [...it.studios];
      row.developer = it.developer;
      row.publisher = it.publisher;
      row.network = it.network;
      if (Array.isArray(it.directors)) row.directors = [...it.directors];
      if (Array.isArray(it.stars)) row.stars = [...it.stars];
      row.artist = it.artist;
      row.deckStatus = it.deckStatus;
      row.explicit = it.explicit;
      row.format = it.format;
      row.primaryFormat = it.primaryFormat;
      row.codec = it.codec;
      row.isLossless = Boolean(it.isLossless);
      row.bpm = it.bpm;
      row.energy = it.energy;
      if (Array.isArray(it.mood)) row.mood = [...it.mood];
      row.musicalKey = it.musicalKey;
    }
    wireItems[i] = row;
  }

  return { wireItems, wireSchema };
}

function flushNextWorkerJob() {
  if (_activeWorkerJob || !_queuedWorkerJob) return;
  const worker = getFacetWorker();
  const job = _queuedWorkerJob;
  _queuedWorkerJob = null;
  if (!worker) {
    const [items, schema, state] = job.fallbackArgs;
    const counts = computeFacetCounts(items, schema, state);
    _latestCountsByScope.set(job.scope, counts);
    for (const res of job.resolvers) res(counts);
    return;
  }
  try {
    const plainState = clonePlainFacetState(job.fallbackArgs[2]);
    const { wireItems, wireSchema } = buildWorkerWirePayload(job.fallbackArgs[0], job.fallbackArgs[1], plainState);
    _activeWorkerJob = job;
    worker.postMessage({
      id: job.id,
      items: wireItems,
      schema: wireSchema,
      state: plainState
    });
  } catch {
    const [items, schema, state] = job.fallbackArgs;
    const counts = computeFacetCounts(items, schema, state);
    _latestCountsByScope.set(job.scope, counts);
    for (const res of job.resolvers) res(counts);
    flushNextWorkerJob();
  }
}

function handleFacetWorkerMessage(event) {
  const msg = event?.data;
  const finished = _activeWorkerJob;
  if (!finished || !msg || msg.id !== finished.id) return;
  _activeWorkerJob = null;

  let counts;
  const latestSeq = _latestSeqByScope.get(finished.scope) || 0;
  if (msg.ok && msg.counts) {
    if (finished.id >= latestSeq) {
      counts = msg.counts;
      _latestCountsByScope.set(finished.scope, counts);
    } else {
      counts = _latestCountsByScope.get(finished.scope) || msg.counts;
    }
  } else {
    const [items, schema, state] = finished.fallbackArgs;
    counts = computeFacetCounts(items, schema, state);
    if (finished.id >= latestSeq) {
      _latestCountsByScope.set(finished.scope, counts);
    }
  }
  for (const res of finished.resolvers) res(counts);
  flushNextWorkerJob();
}

function handleFacetWorkerError() {
  _facetWorkerDisabled = true;
  try { _facetWorker?.terminate(); } catch {}
  _facetWorker = null;
  const jobs = [_activeWorkerJob, _queuedWorkerJob].filter(Boolean);
  _activeWorkerJob = null;
  _queuedWorkerJob = null;
  for (const job of jobs) {
    const [items, schema, state] = job.fallbackArgs;
    const counts = computeFacetCounts(items, schema, state);
    _latestCountsByScope.set(job.scope, counts);
    for (const res of job.resolvers) res(counts);
  }
}

function getFacetWorker() {
  if (_facetWorkerDisabled || typeof Worker === 'undefined' || typeof window === 'undefined') return null;
  if (_facetWorker) return _facetWorker;
  try {
    _facetWorker = new Worker(new URL('./facet.worker.js', import.meta.url), { type: 'module' });
    _facetWorker.addEventListener('message', handleFacetWorkerMessage);
    _facetWorker.addEventListener('error', handleFacetWorkerError);
    return _facetWorker;
  } catch {
    _facetWorkerDisabled = true;
    _facetWorker = null;
    return null;
  }
}

export async function computeFacetCountsAsync(items, schema, state) {
  const list = Array.isArray(items) ? items : Array.from(items || []);
  const scope = String(schema?.scope || 'default');
  const reqId = ++_workerReqSeq;
  _latestSeqByScope.set(scope, reqId);

  if (list.length < FACET_WORKER_THRESHOLD || typeof Worker === 'undefined' || typeof window === 'undefined' || _facetWorkerDisabled) {
    const counts = computeFacetCounts(list, schema, state);
    _latestCountsByScope.set(scope, counts);
    return counts;
  }

  const worker = getFacetWorker();
  if (!worker) {
    const counts = computeFacetCounts(list, schema, state);
    _latestCountsByScope.set(scope, counts);
    return counts;
  }

  return new Promise((resolve) => {
    // Latest-request-wins coalescing: supersede any queued job for the same scope before it hits postMessage
    if (_queuedWorkerJob && _queuedWorkerJob.scope === scope) {
      _queuedWorkerJob.id = reqId;
      _queuedWorkerJob.fallbackArgs = [list, schema, state];
      _queuedWorkerJob.resolvers.push(resolve);
    } else if (_queuedWorkerJob) {
      // Flush different-scope queued job synchronously so single slot holds latest request
      const prev = _queuedWorkerJob;
      const [pItems, pSchema, pState] = prev.fallbackArgs;
      const pCounts = computeFacetCounts(pItems, pSchema, pState);
      _latestCountsByScope.set(prev.scope, pCounts);
      for (const r of prev.resolvers) r(pCounts);
      _queuedWorkerJob = { id: reqId, scope, resolvers: [resolve], fallbackArgs: [list, schema, state] };
    } else {
      _queuedWorkerJob = { id: reqId, scope, resolvers: [resolve], fallbackArgs: [list, schema, state] };
    }
    flushNextWorkerJob();
  });
}

function seededHash(str, seed) {
  let h = 2166136261 ^ seed;
  for (let i = 0; i < str.length; i++) {
    h ^= str.charCodeAt(i);
    h = Math.imul(h, 16777619);
  }
  return h >>> 0;
}

function toSortedSafe(arr, compareFn) {
  return typeof arr.toSorted === 'function' ? arr.toSorted(compareFn) : [...arr].sort(compareFn);
}

export function sortFacetItems(items, schema, state) {
  const list = Array.isArray(items) ? items : Array.from(items || []);
  const sortKey = state.sort || 'default';

  if (sortKey === 'random') {
    const seed = Number(state.shuffleSeed || 1);
    return toSortedSafe(list, (a, b) =>
      seededHash(String(a.id || a.objectId || a.title || a.name), seed)
      - seededHash(String(b.id || b.objectId || b.title || b.name), seed)
    );
  }

  const def = (schema.sorts || []).find(s => s.key === sortKey);
  if (!def) return [...list];

  const effectiveSortDir = def.forceDir || state.sortDir || def.defaultDir || 'desc';
  const dir = effectiveSortDir === 'asc' ? 1 : -1;

  if (def.isServerOrder) {
    if (def.reverseDir && effectiveSortDir === def.reverseDir) {
      return typeof list.toReversed === 'function' ? list.toReversed() : [...list].reverse();
    }
    return [...list];
  }

  if (def.type === 'bayesian') {
    const vals = list.map(def.rating).filter(x => Number(x) > 0);
    const mean = vals.length ? vals.reduce((s, x) => s + Number(x), 0) / vals.length : 6.5;
    const m = def.minVotes || 10000;
    const bayes = it => {
      const r = Number(def.rating(it) || 0);
      const v = Number(def.votes(it) || 0);
      if (r <= 0 || v <= 0) return 0;
      return (v / (v + m)) * r + (m / (v + m)) * mean;
    };
    return toSortedSafe(list, (a, b) => {
      const ba = bayes(a);
      const bb = bayes(b);
      if (ba <= 0 && bb > 0) return 1;
      if (bb <= 0 && ba > 0) return -1;
      return (ba - bb) * dir;
    });
  }

  if (def.type === 'string') {
    return toSortedSafe(list, (a, b) => {
      const sa = String(def.get(a) || '').trim();
      const sb = String(def.get(b) || '').trim();
      if (!sa && sb) return 1;
      if (!sb && sa) return -1;
      return sa.localeCompare(sb, undefined, { numeric: true, sensitivity: 'base' }) * dir;
    });
  }

  return toSortedSafe(list, (a, b) => {
    const rawA = def.get(a);
    const rawB = def.get(b);
    const va = Number(rawA);
    const vb = Number(rawB);
    const missA = !Number.isFinite(va) || (def.zeroLast && (def.allowNegative ? rawA === null || rawA === undefined : va <= 0));
    const missB = !Number.isFinite(vb) || (def.zeroLast && (def.allowNegative ? rawB === null || rawB === undefined : vb <= 0));
    if (missA && !missB) return 1;
    if (missB && !missA) return -1;
    if (missA && missB) return 0;
    return (va - vb) * dir;
  });
}
