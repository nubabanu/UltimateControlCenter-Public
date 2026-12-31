// Declarative facet, range, advisory & sort schemas for Movies, TV Series, Games & Music (Library + Full-Parity Discover)

const DECK_LABEL = { 3: 'Verified', 2: 'Playable', 1: 'Unsupported', 0: 'Unknown' };

function yearOf(v) {
  const m = String(v || '').match(/\b(18[89]\d|19\d\d|20\d\d)\b/);
  return m ? Number(m[1]) : 0;
}

function decadeOf(v) {
  const y = yearOf(v);
  return y >= 1880 ? `${Math.floor(y / 10) * 10}s` : '';
}

function parseTorrentSizeGb(raw) {
  const m = String(raw || '').match(/([\d.,]+)\s*(TB|GB|GiB|MB|MiB|KB)/i);
  if (!m) return 0;
  const val = parseFloat(m[1].replace(',', '.')) || 0;
  const u = m[2].toLowerCase();
  if (u.startsWith('t')) return val * 1024;
  if (u.startsWith('g')) return val;
  if (u.startsWith('m')) return val / 1024;
  return val / (1024 * 1024);
}

function bestFilmTorrentSizeGb(f) {
  if (Number(f?.sizeGb) > 0) return Number(f.sizeGb);
  let best = 0;
  for (const t of f?.torrents || []) {
    const gb = parseTorrentSizeGb(t?.size);
    if (gb > best) best = gb;
  }
  return Math.round(best * 100) / 100;
}

function audioFormatsOf(f) {
  const out = [];
  if (f.is4K) out.push('4K UHD');
  else out.push('1080p / HD');
  if (f.isHdrOrDoVi) out.push('HDR / DoVi');
  if (f.isArchivalMaster) out.push('35mm / Criterion');
  if (f.isAlternateCut) out.push('Alternate Cut');
  out.push(f.hasExternalSub ? 'Has .SRT' : 'Missing .SRT');
  return out;
}

function discoverFilmFormatsOf(f) {
  const out = new Set();
  if (f.has4K) out.add('4K UHD (2160p)');
  for (const t of f.torrents || []) {
    if (t.quality === '2160p') out.add('4K UHD (2160p)');
    else if (t.quality === '1080p') out.add('1080p BluRay / HD');
    else if (t.quality === '720p') out.add('720p Compact');
    if (t.bitDepth === '10') out.add('10-bit / HDR');
    if (/265|hevc/i.test(t.codec || '')) out.add('HEVC / x265');
    if (/5\.1|7\.1|atmos|ddp|truehd|dts/i.test(t.audio || '')) out.add('5.1 / 7.1 Surround');
    if (/bluray/i.test(t.type || '')) out.add('BluRay Source');
    else if (/web/i.test(t.type || '')) out.add('WEB-DL / WEBRip');
  }
  if (f.trailerUrl) out.add('Has 4K Trailer');
  return Array.from(out);
}

function gameFeatureFlagsOf(g) {
  const out = [];
  if (g._isAddedOnly) out.push('Added Only');
  else if (g.isInstalled !== false) out.push('Installed');
  else out.push('Cloud / Uninstalled');
  if (g.isFavorite) out.push('Favorite');
  if (g.hdrStatus && g.hdrStatus !== 'SDR') out.push(g.hdrStatus);
  else if (g.isInstalled !== false && g.hdrStatus === 'SDR') out.push('SDR');
  if (g.hasOptiScaler) out.push('OptiScaler');
  if (g.shelfBeatWeekend) out.push('Beat in a Weekend');
  if (g.shelfCrtArcade) out.push('CRT Arcade');
  if (g.shelfCouchCoop) out.push('Couch Co-Op');
  if (g.hasCloudCoopMod) out.push('Co-Op Mod');
  if ((g.achievementsTotal || 0) > 0) out.push('Has Achievements');
  if (g.ludusaviBackedUp) out.push('Ludusavi Backed');
  if (g.isEmulatorRom) out.push('Console ROM / Emulator');
  if (g.isCustomGame) out.push('Custom Added');
  if (g.isHidden) out.push('Hidden');
  if (g.hasOverride) out.push('Custom Edited');
  if (g.controllerSupport === 'full') out.push('Full Controller');
  else if (g.controllerSupport === 'partial') out.push('Partial Controller');
  if (g.deckStatus !== undefined && DECK_LABEL[g.deckStatus]) out.push(`Deck: ${DECK_LABEL[g.deckStatus]}`);
  return out;
}

function discoverGameFeaturesOf(g, isSavedFn) {
  const out = [];
  if (g.installedOnSteam) out.push('Installed on PC');
  else out.push('New / Unowned');
  if (isSavedFn && isSavedFn(g)) out.push('Saved / Wishlist');
  if (g.deckStatus !== undefined && g.deckStatus !== null && DECK_LABEL[g.deckStatus]) {
    out.push(`Deck: ${DECK_LABEL[g.deckStatus]}`);
  }
  if (g.protonTier) {
    const pt = String(g.protonTier).trim();
    if (pt) out.push(`Proton: ${pt.charAt(0).toUpperCase()}${pt.slice(1).toLowerCase()}`);
  }
  if (g.hasAchievements) out.push('Has Achievements');
  if (g.pcgwHdr && /true|native|yes/i.test(g.pcgwHdr)) out.push('PCGW: HDR');
  if (g.pcgwUltrawide && /true|native|yes/i.test(g.pcgwUltrawide)) out.push('PCGW: Ultrawide');
  if (g.pcgwApis && g.pcgwApis !== 'Unknown') {
    if (/vulkan/i.test(g.pcgwApis)) out.push('Vulkan');
    if (/direct3d\s*12/i.test(g.pcgwApis)) out.push('DX12');
    if (/direct3d\s*11/i.test(g.pcgwApis)) out.push('DX11');
  }
  const tagCatBlob = [...(g.tags || []), ...(g.steamCategories || [])].join(' ');
  if (/\b(co-op|coop|online co-op|local co-op|split screen)\b/i.test(tagCatBlob)) out.push('Co-Op Capable');
  if (/\b(controller|full controller)\b/i.test(tagCatBlob)) out.push('Controller Support');
  return out;
}

function gameAgeTokens(g) {
  const out = [];
  if (g.esrb) out.push(`ESRB ${g.esrb}`);
  if (g.pegi) out.push(`PEGI ${g.pegi}`);
  if (g.usk) out.push(`USK ${g.usk}`);
  return out;
}

function gameDescriptors(g) {
  const s = new Set();
  for (const x of [...(g.esrbDescriptors || []), ...(g.pegiDescriptors || []), ...(g.uskDescriptors || [])]) {
    const t = String(x || '').trim();
    if (t) s.add(t);
  }
  return Array.from(s);
}

function filmCertTokens(f) {
  const out = [];
  if (f.certificate) out.push(`US: ${f.certificate}`);
  if (f.fsk) out.push(`FSK ${f.fsk}`);
  if (f.bbfc) out.push(`BBFC ${f.bbfc}`);
  return out;
}

function criticGapOf(rating10, mc100) {
  return (rating10 > 0 && mc100 > 0) ? Math.round((rating10 * 10 - mc100) * 10) / 10 : null;
}

export function buildFilmsLibrarySchema({ getCollections, getLabels }) {
  return {
    scope: 'films_lib',
    domainLabel: 'Films',
    hasAdvisories: true,
    enrichDomain: 'films',
    searchPlaceholder: 'Search title, director, cast, plot, keyword... or imdb>=8 nudity<=mild fsk<=16 year:1990..2010 -horror',
    dslHint: 'Examples: imdb>=8 mc>=85 nudity<=mild violence<=moderate cert:R fsk<=16 country:JP lang:Japanese tag:"neo noir" year:1990..2010 runtime:85..135 -horror',
    searchText: f => [
      f.title, f.year, f.plot, f.certificate, f.fsk, f.ratingReason, f.editionLabel,
      ...(f.directors || []), ...(f.stars || []), ...(f.genres || []),
      ...(f.keywords || []), ...(f.countries || []), ...(f.languages || []),
      ...(f.studios || []), f.notes, ...(getLabels ? (getLabels(f) || []) : [])
    ].join(' '),
    facets: [
      {
        key: 'status', label: 'Watch Status', hue: 'emerald', maxVisible: 10,
        order: ['Unstarted', 'In Progress', 'Finished', 'Watchlist', 'Added Only'],
        get: f => {
          const out = [];
          if (f._isAddedOnly) out.push('Added Only');
          if (f.watchStatus === 'finished' || f.isWatched) out.push('Finished');
          else if (f.watchStatus === 'in_progress') out.push('In Progress');
          else out.push('Unstarted');
          if (f.isWatchlist) out.push('Watchlist');
          return out;
        }
      },
      { key: 'certs', label: 'Age Ratings (US / DE FSK / UK)', hue: 'amber', maxVisible: 16, sort: 'label', get: filmCertTokens },
      { key: 'genres', label: 'Genres', hue: 'gold', maxVisible: 22, get: f => f.genres || [] },
      { key: 'keywords', label: 'IMDb Plot Keywords & Tropes', hue: 'indigo', searchable: true, maxVisible: 20, get: f => f.keywords || [] },
      { key: 'tech', label: 'Quality & Format', hue: 'sky', maxVisible: 10, get: audioFormatsOf },
      { key: 'decade', label: 'Decade', hue: 'copper', sort: 'label', maxVisible: 14, get: f => decadeOf(f.year) },
      { key: 'countries', label: 'Country', hue: 'teal', searchable: true, maxVisible: 14, get: f => f.countries || [] },
      { key: 'languages', label: 'Language', hue: 'teal', searchable: true, maxVisible: 14, get: f => f.languages || [] },
      { key: 'studios', label: 'Studios', hue: 'violet', searchable: true, maxVisible: 12, get: f => f.studios || [] },
      { key: 'collections', label: 'Collections', hue: 'pink', maxVisible: 12, get: f => (getCollections ? getCollections(f) : []) },
      { key: 'labels', label: 'Custom Labels', hue: 'lime', maxVisible: 12, get: f => (getLabels ? getLabels(f) : []) }
    ],
    ranges: [
      { key: 'year', label: 'Year', minHint: '1900', maxHint: '2026', ignoreZero: true, get: f => yearOf(f.year) },
      { key: 'imdbRating', label: 'IMDb', step: 0.1, minHint: '0', maxHint: '10', ignoreZero: true, get: f => f.imdbRating || 0 },
      { key: 'metacritic', label: 'Metacritic', minHint: '0', maxHint: '100', ignoreZero: true, get: f => f.metacriticScore || 0 },
      { key: 'votes', label: 'IMDb Votes', minHint: '1000', maxHint: '', ignoreZero: true, get: f => f.imdbVotes || 0 },
      { key: 'runtimeMin', label: 'Runtime (m)', minHint: '60', maxHint: '240', ignoreZero: true, get: f => f.runtimeMin || 0 },
      { key: 'sizeGb', label: 'Size (GB)', step: 0.5, minHint: '0', maxHint: '100', ignoreZero: true, get: f => f.sizeGb || 0 }
    ],
    sorts: [
      { key: 'match', label: 'Smart Match %', defaultDir: 'desc', get: f => f.matchPct || 0 },
      { key: 'couple', label: 'Couple Score', defaultDir: 'desc', get: f => f.coupleScore || 0, zeroLast: true },
      { key: 'bayesian', label: 'Bayesian IMDb (Weighted)', type: 'bayesian', defaultDir: 'desc', rating: f => f.imdbRating || 0, votes: f => f.imdbVotes || 0, minVotes: 25000 },
      { key: 'imdb', label: 'IMDb Rating', defaultDir: 'desc', get: f => f.imdbRating || 0, zeroLast: true },
      { key: 'metacritic', label: 'Metacritic Metascore', defaultDir: 'desc', get: f => f.metacriticScore || 0, zeroLast: true },
      { key: 'critic_gap', label: 'Audience − Critic Gap', defaultDir: 'desc', allowNegative: true, zeroLast: true, get: f => criticGapOf(f.imdbRating, f.metacriticScore) },
      { key: 'votes', label: 'Vote Count', defaultDir: 'desc', get: f => f.imdbVotes || 0, zeroLast: true },
      { key: 'wife', label: 'Wife Score', defaultDir: 'desc', get: f => f.wifeScore || 0, zeroLast: true },
      { key: 'husband', label: 'Husband Score', defaultDir: 'desc', get: f => f.husbandScore || 0, zeroLast: true },
      { key: 'recent', label: 'Last Watched', defaultDir: 'desc', get: f => f.lastWatchedTs || 0, zeroLast: true },
      { key: 'downloaded', label: 'Recently Downloaded', defaultDir: 'desc', get: f => f.downloadedTs || 0, zeroLast: true },
      { key: 'year', label: 'Release Year (Newest ↓)', defaultDir: 'desc', get: f => yearOf(f.year), zeroLast: true },
      { key: 'year_asc', label: 'Oldest First (Year ↑)', forceDir: 'asc', get: f => yearOf(f.year), zeroLast: true },
      { key: 'runtime', label: 'Runtime (min)', defaultDir: 'desc', get: f => f.runtimeMin || 0, zeroLast: true },
      { key: 'size', label: 'File Size (GB)', defaultDir: 'desc', get: f => f.sizeGb || 0, zeroLast: true },
      { key: 'title', label: 'Title (A–Z)', type: 'string', defaultDir: 'asc', get: f => f.title || '' },
      { key: 'random', label: 'Random Shuffle' }
    ]
  };
}

export function buildFilmsDiscoverSchema({ getCollections, getLabels, isSaved, getMatchPct } = {}) {
  return {
    scope: 'films_discover',
    domainLabel: 'Discover Films',
    hasAdvisories: true,
    serverHandlesPlainTerms: true,
    enrichDomain: 'films',
    searchPlaceholder: 'Search any movie, director, actor, keyword... or imdb>=8 mc>=80 year:1950..2026 nudity<=mild fsk<=16 -horror',
    dslHint: 'Unified Server + Facet Search: plain words query the 79,500+ film catalog live; filters/sorts query the server AND refine loaded cards with IMDb Parents Guide, FSK/MPAA & keywords.',
    searchText: f => [
      f.title, f.year, f.plot, f.certificate, f.fsk, f.bbfc, f.ratingReason,
      ...(f.directors || []), ...(f.stars || []), ...(f.genres || []),
      ...(f.keywords || []), ...(f.countries || []), ...(f.languages || []),
      ...(f.studios || []), ...(getLabels ? (getLabels(f) || []) : [])
    ].join(' '),
    facets: [
      {
        key: 'owned', label: 'Vault & Saved Status', hue: 'emerald', maxVisible: 10,
        order: ['New / Unowned', 'Saved / Watchlist', 'Already Owned'],
        get: f => {
          const out = [f.alreadyOwned ? 'Already Owned' : 'New / Unowned'];
          if (isSaved && isSaved(f)) out.push('Saved / Watchlist');
          return out;
        }
      },
      { key: 'certs', label: 'Age Ratings (US / DE FSK / UK)', hue: 'amber', sort: 'label', maxVisible: 16, get: filmCertTokens },
      { key: 'genres', label: 'Genres', hue: 'gold', maxVisible: 22, get: f => f.genres || [] },
      { key: 'keywords', label: 'IMDb Plot Keywords & Tropes', hue: 'indigo', searchable: true, maxVisible: 20, get: f => f.keywords || [] },
      { key: 'quality', label: 'Quality & Format', hue: 'sky', maxVisible: 12, get: discoverFilmFormatsOf },
      { key: 'decade', label: 'Decade', hue: 'copper', sort: 'label', maxVisible: 14, get: f => decadeOf(f.year) },
      { key: 'countries', label: 'Country', hue: 'teal', searchable: true, maxVisible: 14, get: f => f.countries || [] },
      { key: 'languages', label: 'Language', hue: 'teal', searchable: true, maxVisible: 14, get: f => f.languages || [] },
      { key: 'studios', label: 'Studios', hue: 'violet', searchable: true, maxVisible: 12, get: f => f.studios || [] },
      { key: 'collections', label: 'Collections', hue: 'pink', maxVisible: 12, get: f => (getCollections ? getCollections(f) : []) },
      { key: 'labels', label: 'Custom Labels', hue: 'lime', maxVisible: 12, get: f => (getLabels ? getLabels(f) : []) }
    ],
    ranges: [
      { key: 'year', label: 'Year', minHint: '1900', maxHint: '2026', ignoreZero: true, get: f => yearOf(f.year) },
      { key: 'imdbRating', label: 'IMDb', step: 0.1, minHint: '0', maxHint: '10', ignoreZero: true, get: f => f.rating || 0 },
      { key: 'metacritic', label: 'Metacritic', minHint: '0', maxHint: '100', ignoreZero: true, get: f => f.metacriticScore || 0 },
      { key: 'votes', label: 'IMDb Votes', minHint: '1000', maxHint: '', ignoreZero: true, get: f => f.imdbVotes || f.votes || 0 },
      { key: 'runtimeMin', label: 'Runtime (m)', minHint: '60', maxHint: '240', ignoreZero: true, get: f => f.runtimeMin || 0 },
      { key: 'sizeGb', label: 'Size (GB)', step: 0.5, minHint: '0', maxHint: '80', ignoreZero: true, get: bestFilmTorrentSizeGb },
      { key: 'seeds', label: 'Min Seeds', minHint: '5', maxHint: '', ignoreZero: false, get: f => f.maxSeeds || Math.max(0, ...(f.torrents || []).map(t => t.seeds || 0)) }
    ],
    sorts: [
      { key: 'imdb', label: 'IMDb Rating', defaultDir: 'desc', get: f => f.rating || 0, zeroLast: true },
      { key: 'match', label: 'Smart Taste Match %', defaultDir: 'desc', get: f => (getMatchPct ? getMatchPct(f) : (f.matchPct || 0)) },
      { key: 'couple', label: 'Couple Match %', defaultDir: 'desc', get: f => f.coupleMatchPct || f.matchPct || 0, zeroLast: true },
      { key: 'wife', label: 'Partner / Wife Match %', defaultDir: 'desc', get: f => f.wifeMatchPct || f.matchPct || 0, zeroLast: true },
      { key: 'husband', label: 'Primary / Husband Match %', defaultDir: 'desc', get: f => f.husbandMatchPct || f.matchPct || 0, zeroLast: true },
      { key: 'bayesian', label: 'Bayesian IMDb (Weighted)', type: 'bayesian', defaultDir: 'desc', rating: f => f.rating || 0, votes: f => f.imdbVotes || f.votes || ((f.maxSeeds || 10) * 500), minVotes: 15000 },
      { key: 'metacritic', label: 'Metacritic Metascore', defaultDir: 'desc', get: f => f.metacriticScore || 0, zeroLast: true },
      { key: 'critic_gap', label: 'Audience − Critic Gap', defaultDir: 'desc', allowNegative: true, zeroLast: true, get: f => criticGapOf(f.rating, f.metacriticScore) },
      { key: 'download_count', label: 'Most Acclaimed / Popular', defaultDir: 'desc', isServerOrder: true, reverseDir: 'asc' },
      { key: 'votes', label: 'Vote Count', defaultDir: 'desc', get: f => f.imdbVotes || f.votes || 0, zeroLast: true },
      { key: 'seeds', label: 'Best Seeders', defaultDir: 'desc', get: f => f.maxSeeds || Math.max(0, ...(f.torrents || []).map(t => t.seeds || 0)) },
      { key: 'year', label: 'Release Year (Newest ↓)', defaultDir: 'desc', get: f => yearOf(f.year), zeroLast: true },
      { key: 'year_asc', label: 'Oldest First (Year ↑)', forceDir: 'asc', get: f => yearOf(f.year), zeroLast: true },
      { key: 'date_added', label: 'Recently Added to Catalog', defaultDir: 'desc', isServerOrder: true, reverseDir: 'asc' },
      { key: 'runtime', label: 'Runtime (min)', defaultDir: 'desc', get: f => f.runtimeMin || 0, zeroLast: true },
      { key: 'size', label: 'File Size (GB)', defaultDir: 'desc', get: bestFilmTorrentSizeGb, zeroLast: true },
      { key: 'title', label: 'Title (A–Z)', type: 'string', defaultDir: 'asc', get: f => f.title || '' },
      { key: 'random', label: 'Random Shuffle' }
    ]
  };
}

export function buildTvLibrarySchema({ getCollections, getLabels } = {}) {
  return {
    scope: 'tv_lib',
    domainLabel: 'TV Series',
    hasAdvisories: true,
    enrichDomain: 'tv',
    searchPlaceholder: 'Search TV title, genre, keyword, network... or cert:TV-MA nudity<=mild rating>=8',
    dslHint: 'Examples: cert:TV-14 fsk<=16 nudity<=mild violence<=moderate country:GB lang:English studio:HBO -horror',
    searchText: s => [s.title, s.year, s.summary, s.network, s.certificate, s.fsk, s.notes, ...(s.genres || []), ...(s.keywords || []), ...(s.countries || []), ...(s.languages || []), ...(s.studios || []), ...(getLabels ? (getLabels(s) || []) : [])].join(' '),
    facets: [
      {
        key: 'status', label: 'Watch Status', hue: 'emerald',
        order: ['In Progress', 'Unstarted', 'Finished', 'Local Files', 'Added Only'],
        get: s => {
          const out = [];
          if (s.watchStatus === 'finished') out.push('Finished');
          else if (s.watchStatus === 'in_progress') out.push('In Progress');
          else out.push('Unstarted');
          out.push((s.localEpisodeCount || 0) > 0 ? 'Local Files' : 'Added Only');
          return out;
        }
      },
      { key: 'showStatus', label: 'Air Status', hue: 'sky', get: s => s.showStatus || '' },
      { key: 'certs', label: 'Age Ratings (US / DE FSK)', hue: 'amber', sort: 'label', get: filmCertTokens },
      { key: 'genres', label: 'Genres', hue: 'indigo', maxVisible: 20, get: s => s.genres || [] },
      { key: 'keywords', label: 'Plot Keywords & Tropes', hue: 'violet', searchable: true, maxVisible: 18, get: s => s.keywords || [] },
      { key: 'network', label: 'Network / Streamer', hue: 'teal', searchable: true, maxVisible: 16, get: s => s.network || '' },
      { key: 'decade', label: 'Decade', hue: 'copper', sort: 'label', maxVisible: 12, get: s => decadeOf(s.year) },
      { key: 'countries', label: 'Country', hue: 'teal', searchable: true, get: s => s.countries || [] },
      { key: 'languages', label: 'Language', hue: 'copper', searchable: true, get: s => s.languages || [] },
      { key: 'studios', label: 'Studios', hue: 'violet', searchable: true, maxVisible: 10, get: s => s.studios || [] },
      { key: 'collections', label: 'Collections', hue: 'pink', maxVisible: 12, get: s => (getCollections ? getCollections(s) : []) },
      { key: 'labels', label: 'Custom Labels', hue: 'lime', get: s => (getLabels ? getLabels(s) : []) }
    ],
    ranges: [
      { key: 'year', label: 'Year', minHint: '1950', maxHint: '2026', ignoreZero: true, get: s => yearOf(s.year) },
      { key: 'rating', label: 'Rating', step: 0.1, minHint: '0', maxHint: '10', ignoreZero: true, get: s => s.imdbRating || s.rating || 0 },
      { key: 'metacritic', label: 'Metacritic', minHint: '0', maxHint: '100', ignoreZero: true, get: s => s.metacriticScore || 0 },
      { key: 'votes', label: 'Votes', minHint: '500', maxHint: '', ignoreZero: true, get: s => s.imdbVotes || 0 },
      { key: 'runtimeMin', label: 'Ep Min', minHint: '20', maxHint: '90', ignoreZero: true, get: s => s.avgRuntimeMin || 0 }
    ],
    sorts: [
      { key: 'recent', label: 'Last Watched', defaultDir: 'desc', get: s => s.lastWatchedTs || 0, zeroLast: true },
      { key: 'downloaded', label: 'Recently Downloaded', defaultDir: 'desc', get: s => s.downloadedTs || 0, zeroLast: true },
      { key: 'couple', label: 'Couple Score', defaultDir: 'desc', get: s => s.coupleScore || 0, zeroLast: true },
      { key: 'rating', label: 'IMDb / TVMaze Rating', defaultDir: 'desc', get: s => s.imdbRating || s.rating || 0, zeroLast: true },
      { key: 'metacritic', label: 'Metacritic', defaultDir: 'desc', get: s => s.metacriticScore || 0, zeroLast: true },
      { key: 'year', label: 'Release Year (Newest ↓)', defaultDir: 'desc', get: s => yearOf(s.year), zeroLast: true },
      { key: 'year_asc', label: 'Oldest First (Year ↑)', forceDir: 'asc', get: s => yearOf(s.year), zeroLast: true },
      { key: 'runtime', label: 'Episode Length (min)', defaultDir: 'desc', get: s => s.avgRuntimeMin || 0, zeroLast: true },
      { key: 'eps', label: 'Episode Count', defaultDir: 'desc', get: s => s.totalEpisodes || 0, zeroLast: true },
      { key: 'title', label: 'Title (A–Z)', type: 'string', defaultDir: 'asc', get: s => s.title || '' },
      { key: 'random', label: 'Random Shuffle' }
    ]
  };
}

export function buildTvDiscoverSchema({ getCollections, getLabels, isSaved, getMatchPct } = {}) {
  return {
    scope: 'tv_discover',
    domainLabel: 'Discover TV',
    hasAdvisories: true,
    serverHandlesPlainTerms: true,
    enrichDomain: 'tv',
    searchPlaceholder: 'Search any TV series, network, genre, keyword... or rating>=8 year:1950..2026 network:HBO nudity<=mild -reality',
    dslHint: 'Unified Server + Facet Search: queries 15,000+ TVMaze series live with server-side sorting + IMDb TV Parents Guide, TV-MA/FSK ratings & keywords.',
    searchText: s => [
      s.title, s.year, s.summary, s.network, s.language, s.certificate, s.fsk,
      ...(s.genres || []), ...(s.keywords || []), ...(s.countries || []),
      ...(s.languages || []), ...(s.studios || []), ...(getLabels ? (getLabels(s) || []) : [])
    ].join(' '),
    facets: [
      {
        key: 'tracked', label: 'Library & Tracking', hue: 'emerald',
        order: ['New / Untracked', 'Tracked in Library', 'Saved / Watchlist'],
        get: s => {
          const out = [s.alreadyTracked ? 'Tracked in Library' : 'New / Untracked'];
          if (isSaved && isSaved(s)) out.push('Saved / Watchlist');
          return out;
        }
      },
      { key: 'showStatus', label: 'Air Status', hue: 'sky', get: s => s.showStatus || '' },
      { key: 'certs', label: 'Age Ratings (US TV / DE FSK)', hue: 'amber', sort: 'label', maxVisible: 16, get: filmCertTokens },
      { key: 'genres', label: 'Genres', hue: 'indigo', maxVisible: 22, get: s => s.genres || [] },
      { key: 'keywords', label: 'Plot Keywords & Tropes', hue: 'violet', searchable: true, maxVisible: 18, get: s => s.keywords || [] },
      { key: 'network', label: 'Network / Streamer', hue: 'teal', searchable: true, maxVisible: 18, get: s => s.network || '' },
      { key: 'decade', label: 'Decade', hue: 'copper', sort: 'label', maxVisible: 12, get: s => decadeOf(s.year) },
      { key: 'countries', label: 'Country', hue: 'teal', searchable: true, maxVisible: 14, get: s => s.countries || [] },
      { key: 'language', label: 'Language', hue: 'copper', searchable: true, maxVisible: 14, get: s => [...new Set([s.language, ...(s.languages || [])].filter(Boolean))] },
      { key: 'studios', label: 'Studios', hue: 'violet', searchable: true, maxVisible: 10, get: s => s.studios || [] },
      { key: 'collections', label: 'Collections', hue: 'pink', maxVisible: 12, get: s => (getCollections ? getCollections(s) : []) },
      { key: 'labels', label: 'Custom Labels', hue: 'lime', maxVisible: 12, get: s => (getLabels ? getLabels(s) : []) }
    ],
    ranges: [
      { key: 'year', label: 'Year', minHint: '1948', maxHint: '2026', ignoreZero: true, get: s => yearOf(s.year) },
      { key: 'rating', label: 'Rating', step: 0.1, minHint: '0', maxHint: '10', ignoreZero: true, get: s => s.imdbRating || s.rating || 0 },
      { key: 'metacritic', label: 'Metacritic', minHint: '0', maxHint: '100', ignoreZero: true, get: s => s.metacriticScore || 0 },
      { key: 'votes', label: 'Votes', minHint: '500', maxHint: '', ignoreZero: true, get: s => s.imdbVotes || ((s.weight || 0) * 100) },
      { key: 'runtimeMin', label: 'Ep Min', minHint: '20', maxHint: '90', ignoreZero: true, get: s => s.runtimeMin || 0 }
    ],
    sorts: [
      { key: 'rating', label: 'Rating (IMDb / TVMaze)', defaultDir: 'desc', get: s => s.imdbRating || s.rating || 0, zeroLast: true },
      { key: 'match', label: 'Smart Taste Match %', defaultDir: 'desc', get: s => (getMatchPct ? getMatchPct(s) : (s.matchPct || 0)), zeroLast: true },
      { key: 'couple', label: 'Couple Match %', defaultDir: 'desc', get: s => s.coupleMatchPct || s.matchPct || 0, zeroLast: true },
      { key: 'wife', label: 'Partner / Wife Match %', defaultDir: 'desc', get: s => s.wifeMatchPct || s.matchPct || 0, zeroLast: true },
      { key: 'husband', label: 'Primary / Husband Match %', defaultDir: 'desc', get: s => s.husbandMatchPct || s.matchPct || 0, zeroLast: true },
      { key: 'popularity', label: 'Popularity / Trending Weight', defaultDir: 'desc', get: s => s.weight || 0, zeroLast: true },
      { key: 'bayesian', label: 'Bayesian Weighted Rating', type: 'bayesian', defaultDir: 'desc', rating: s => s.imdbRating || s.rating || 0, votes: s => s.imdbVotes || ((s.weight || 10) * 200), minVotes: 4000 },
      { key: 'metacritic', label: 'Metacritic Metascore', defaultDir: 'desc', get: s => s.metacriticScore || 0, zeroLast: true },
      { key: 'year', label: 'Release Year (Newest ↓)', defaultDir: 'desc', get: s => yearOf(s.year), zeroLast: true },
      { key: 'year_asc', label: 'Oldest First (Year ↑)', forceDir: 'asc', get: s => yearOf(s.year), zeroLast: true },
      { key: 'runtime', label: 'Episode Length (min)', defaultDir: 'desc', get: s => s.runtimeMin || 0, zeroLast: true },
      { key: 'title', label: 'Title (A–Z)', type: 'string', defaultDir: 'asc', get: s => s.title || '' },
      { key: 'random', label: 'Random Shuffle' }
    ]
  };
}

export function buildGamesLibrarySchema({ getCollections, getLabels }) {
  return {
    scope: 'games_lib',
    domainLabel: 'Games',
    hasAdvisories: false,
    enrichDomain: 'games',
    searchPlaceholder: 'Search game, dev, genre, tag, summary... or mc>=85 score>=90 deck:verified tag:"open world" -horror',
    dslHint: 'Examples: esrb:M pegi<=16 usk<=16 score>=90 mc>=85 hours<=20 size<=40 deck:verified tag:"story rich" -tag:souls-like',
    searchText: g => [
      g.name, g.developer, g.publisher, g.summary, g.source, g.esrb, g.pegi, g.usk,
      g.pcgwEngine, g.pcgwApis,
      ...(g.genres || []), ...(g.tags || []), ...(g.steamCategories || []),
      ...gameDescriptors(g), ...(g.languages || []), g.userNote, ...(getLabels ? (getLabels(g) || []) : [])
    ].join(' '),
    facets: [
      { key: 'features', label: 'State, Display & Features', hue: 'emerald', maxVisible: 16, get: gameFeatureFlagsOf },
      {
        key: 'store', label: 'Store / Launcher', hue: 'indigo',
        get: g => {
          const s = (g.source || '').toLowerCase();
          if (g.source === 'Steam' || g.steamAppId) return 'Steam';
          if (s.includes('epic')) return 'Epic';
          if (s.includes('gog')) return 'GOG';
          if (s.includes('ubisoft')) return 'Ubisoft';
          return g.source || 'Other';
        }
      },
      {
        key: 'completion', label: 'Completion', hue: 'amber',
        order: ['unstarted', 'plan_to_play', 'in_progress', 'played', 'finished', 'mastered', 'on_hold', 'abandoned', 'shelved'],
        get: g => g.completionStatus || 'unstarted'
      },
      { key: 'age', label: 'Age Ratings (ESRB / PEGI / USK)', hue: 'copper', sort: 'label', maxVisible: 14, get: gameAgeTokens },
      { key: 'descriptors', label: 'Content Descriptors', hue: 'amber', searchable: true, maxVisible: 14, get: gameDescriptors },
      { key: 'genres', label: 'Genres', hue: 'sky', maxVisible: 20, get: g => g.genres || [] },
      { key: 'tags', label: 'Steam User Tags', hue: 'violet', searchable: true, maxVisible: 22, get: g => g.tags || [] },
      { key: 'cats', label: 'Steam Modes & Capabilities', hue: 'teal', searchable: true, maxVisible: 14, get: g => g.steamCategories || [] },
      { key: 'decade', label: 'Decade', hue: 'copper', sort: 'label', maxVisible: 10, get: g => decadeOf(g.releaseYear) },
      { key: 'pcgwEngine', label: 'PCGW Engine', hue: 'copper', searchable: true, maxVisible: 12, get: g => g.pcgwEngine && g.pcgwEngine !== 'Unknown' ? g.pcgwEngine : '' },
      { key: 'pcgwFeatures', label: 'PCGW Tech (HDR / UW / API)', hue: 'sky', maxVisible: 12, get: g => {
        const out = [];
        if (g.pcgwHdr && /true|native|yes/i.test(g.pcgwHdr)) out.push('PCGW: HDR');
        if (g.pcgwUltrawide && /true|native|yes/i.test(g.pcgwUltrawide)) out.push('PCGW: Ultrawide');
        if (g.pcgwApis && g.pcgwApis !== 'Unknown') {
          if (/vulkan/i.test(g.pcgwApis)) out.push('Vulkan');
          if (/direct3d\s*12/i.test(g.pcgwApis)) out.push('DX12');
          if (/direct3d\s*11/i.test(g.pcgwApis)) out.push('DX11');
        }
        return out;
      } },
      { key: 'langs', label: 'Languages', hue: 'teal', searchable: true, maxVisible: 10, get: g => g.languages || [] },
      { key: 'collections', label: 'Collections', hue: 'pink', maxVisible: 12, get: g => (getCollections ? getCollections(g) : []) },
      { key: 'labels', label: 'Custom Labels', hue: 'lime', maxVisible: 12, get: g => (getLabels ? getLabels(g) : []) }
    ],
    ranges: [
      { key: 'year', label: 'Year', minHint: '1988', maxHint: '2026', ignoreZero: true, get: g => g.releaseYear || 0 },
      { key: 'metacritic', label: 'Metacritic', minHint: '0', maxHint: '100', ignoreZero: true, get: g => g.metacriticScore || 0 },
      { key: 'scorePct', label: 'Steam %', minHint: '0', maxHint: '100', ignoreZero: true, get: g => g.scorePct || 0 },
      { key: 'votes', label: 'Reviews', minHint: '100', maxHint: '', ignoreZero: true, get: g => g.voteCount || g.steamRecs || 0 },
      { key: 'estHours', label: 'HLTB Hrs', minHint: '0', maxHint: '100', ignoreZero: true, get: g => g.estHours || 0 },
      { key: 'sizeGb', label: 'Size (GB)', minHint: '0', maxHint: '150', ignoreZero: true, get: g => g.sizeGb || 0 }
    ],
    sorts: [
      { key: 'match', label: 'Smart Match %', defaultDir: 'desc', get: g => g.matchPct || 0 },
      { key: 'bayesian', label: 'Bayesian Steam %', type: 'bayesian', defaultDir: 'desc', rating: g => g.scorePct || 0, votes: g => g.voteCount || 0, minVotes: 1500 },
      { key: 'installed_first', label: 'Installed First + Match %', defaultDir: 'desc', get: g => (g.isInstalled !== false ? 1000 : 0) + (g.matchPct || 0) },
      { key: 'metacritic', label: 'Metacritic Metascore', defaultDir: 'desc', get: g => g.metacriticScore || 0, zeroLast: true },
      { key: 'score', label: 'Steam Community %', defaultDir: 'desc', get: g => g.scorePct || 0, zeroLast: true },
      { key: 'votes', label: 'Review Count', defaultDir: 'desc', get: g => g.voteCount || g.steamRecs || 0, zeroLast: true },
      { key: 'recent', label: 'Recently Played', defaultDir: 'desc', get: g => g.lastPlayed ? Date.parse(g.lastPlayed) || 1 : 0, zeroLast: true },
      { key: 'downloaded', label: 'Recently Downloaded / Installed', defaultDir: 'desc', get: g => g.downloadedTs || 0, zeroLast: true },
      { key: 'played', label: 'Most Played (Hours)', defaultDir: 'desc', get: g => g.playtimeHours || 0, zeroLast: true },
      { key: 'estHours', label: 'HLTB Length (Hours)', defaultDir: 'desc', get: g => g.estHours || 0, zeroLast: true },
      { key: 'achievements', label: 'Achievements Unlocked', defaultDir: 'desc', get: g => g.achievementsUnlocked || 0, zeroLast: true },
      { key: 'year', label: 'Release Year (Newest ↓)', defaultDir: 'desc', get: g => g.releaseYear || 0, zeroLast: true },
      { key: 'year_asc', label: 'Oldest First (Year ↑)', forceDir: 'asc', get: g => g.releaseYear || 0, zeroLast: true },
      { key: 'size', label: 'Disk Size (GB)', defaultDir: 'desc', get: g => g.sizeGb || 0, zeroLast: true },
      { key: 'name', label: 'Title (A–Z)', type: 'string', defaultDir: 'asc', get: g => g.sortTitle || g.name || '' },
      { key: 'random', label: 'Random Shuffle' }
    ]
  };
}

export function buildGamesDiscoverSchema({ getCollections, getLabels, isSaved, getMatchPct } = {}) {
  return {
    scope: 'games_discover',
    domainLabel: 'Discover Games',
    hasAdvisories: false,
    serverHandlesPlainTerms: true,
    enrichDomain: 'games',
    searchPlaceholder: 'Search 227,000+ games, devs, tags... or mc>=85 score>=90 esrb:M deck:verified year:1995..2026 tag:"souls-like" -multiplayer',
    dslHint: 'Unified Server + Facet Search: queries all 227,000+ Hydra & Steam titles with server-side Genre, Tag, Developer, Deck, Release Year, Review Score & Alphabetical sorting.',
    searchText: g => [
      g.title, g.shop, g.developer, g.publisher, g.esrb, g.pegi, g.usk, g.pcgwEngine, g.pcgwApis, g.protonTier,
      ...(g.genres || []), ...(g.tags || []), ...(g.steamCategories || []),
      ...gameDescriptors(g), ...(g.languages || []), ...(getLabels ? (getLabels(g) || []) : [])
    ].join(' '),
    facets: [
      { key: 'features', label: 'State, Deck, Proton & Tech', hue: 'emerald', maxVisible: 18, get: g => discoverGameFeaturesOf(g, isSaved) },
      {
        key: 'store', label: 'Store / Catalog', hue: 'indigo',
        get: g => {
          const shops = Array.isArray(g.availableShops) && g.availableShops.length ? g.availableShops : [g.shop || 'steam'];
          return shops.map(s => String(s || 'steam').toUpperCase());
        }
      },
      { key: 'age', label: 'Age Ratings (ESRB / PEGI / USK)', hue: 'copper', sort: 'label', maxVisible: 14, get: gameAgeTokens },
      { key: 'descriptors', label: 'Content Descriptors', hue: 'amber', searchable: true, maxVisible: 14, get: gameDescriptors },
      { key: 'genres', label: 'Genres', hue: 'sky', maxVisible: 20, get: g => g.genres || [] },
      { key: 'tags', label: 'Steam User Tags', hue: 'violet', searchable: true, maxVisible: 22, get: g => g.tags || [] },
      { key: 'cats', label: 'Steam Modes & Capabilities', hue: 'teal', searchable: true, maxVisible: 14, get: g => g.steamCategories || [] },
      { key: 'developers', label: 'Developer / Publisher', hue: 'sky', searchable: true, maxVisible: 14, get: g => [g.developer, g.publisher].filter(Boolean) },
      { key: 'decade', label: 'Decade', hue: 'copper', sort: 'label', maxVisible: 10, get: g => decadeOf(g.releaseYear) },
      { key: 'pcgwEngine', label: 'PCGW Engine', hue: 'copper', searchable: true, maxVisible: 12, get: g => g.pcgwEngine && g.pcgwEngine !== 'Unknown' ? g.pcgwEngine : '' },
      { key: 'langs', label: 'Languages', hue: 'teal', searchable: true, maxVisible: 10, get: g => g.languages || [] },
      { key: 'collections', label: 'Collections', hue: 'pink', maxVisible: 12, get: g => (getCollections ? getCollections(g) : []) },
      { key: 'labels', label: 'Custom Labels', hue: 'lime', maxVisible: 12, get: g => (getLabels ? getLabels(g) : []) }
    ],
    ranges: [
      { key: 'year', label: 'Year', minHint: '1988', maxHint: '2026', ignoreZero: true, get: g => g.releaseYear || 0 },
      { key: 'metacritic', label: 'Metacritic', minHint: '0', maxHint: '100', ignoreZero: true, get: g => g.metacriticScore || 0 },
      { key: 'scorePct', label: 'Steam %', minHint: '0', maxHint: '100', ignoreZero: true, get: g => g.scorePct || 0 },
      { key: 'votes', label: 'Reviews', minHint: '100', maxHint: '', ignoreZero: true, get: g => g.voteCount || 0 },
      { key: 'estHours', label: 'HLTB Hrs', minHint: '0', maxHint: '100', ignoreZero: true, get: g => g.estHours || 0 },
      { key: 'sizeGb', label: 'Size (GB)', minHint: '0', maxHint: '150', ignoreZero: true, get: g => g.sizeGb || 0 }
    ],
    sorts: [
      { key: 'popularity', label: 'Popularity / Trending (227k)', defaultDir: 'desc', isServerOrder: true, reverseDir: 'asc' },
      { key: 'match', label: 'Smart Taste Match %', defaultDir: 'desc', get: g => (getMatchPct ? getMatchPct(g) : (g.matchPct || 0)), zeroLast: true },
      { key: 'bayesian', label: 'Bayesian Steam %', type: 'bayesian', defaultDir: 'desc', rating: g => g.scorePct || 0, votes: g => g.voteCount || 0, minVotes: 1500 },
      { key: 'score', label: 'Steam Review Score %', defaultDir: 'desc', get: g => g.scorePct || 0, zeroLast: true },
      { key: 'hydraScore', label: 'Hydra Community Score', defaultDir: 'desc', isServerOrder: true, reverseDir: 'asc' },
      { key: 'metacritic', label: 'Metacritic Metascore', defaultDir: 'desc', get: g => g.metacriticScore || 0, zeroLast: true },
      { key: 'votes', label: 'Review Count', defaultDir: 'desc', get: g => g.voteCount || 0, zeroLast: true },
      { key: 'year', label: 'Release Year (Newest ↓)', defaultDir: 'desc', get: g => g.releaseYear || 0, zeroLast: true },
      { key: 'year_asc', label: 'Oldest First (Year ↑)', forceDir: 'asc', get: g => g.releaseYear || 0, zeroLast: true },
      { key: 'estHours', label: 'HLTB Length (Hours)', defaultDir: 'desc', get: g => g.estHours || 0, zeroLast: true },
      { key: 'size', label: 'Est. Size (GB)', defaultDir: 'desc', get: g => g.sizeGb || 0, zeroLast: true },
      { key: 'title', label: 'Title (A–Z)', type: 'string', defaultDir: 'asc', get: g => g.title || '' },
      { key: 'random', label: 'Random Shuffle' }
    ]
  };
}

export function buildMusicLocalSchema() {
  return {
    scope: 'music_local',
    domainLabel: 'Local Music',
    hasAdvisories: false,
    enrichDomain: 'music',
    searchPlaceholder: 'Search track, artist, album, genre, mood... or bpm>=120 mood:energetic key:"A minor" lossless:yes',
    dslHint: 'Examples: lossless:yes explicit:no bpm>=120 mood:energetic key:"A minor" energy>=60 genre:soundtrack year:2000..2026 -live',
    searchText: t => [t.title, t.artist, t.album, t.format, t.codec, t.quality, t.genre, t.explicit, t.musicalKey, ...(t.mood || [])].join(' '),
    facets: [
      {
        key: 'lossless', label: 'Audio Tier', hue: 'emerald',
        get: t => ['FLAC', 'WAV', 'ALAC', 'AIFF'].includes(String(t.codec || t.format || '').toUpperCase()) ? 'Lossless' : 'Lossy'
      },
      { key: 'format', label: 'Codec / Format', hue: 'indigo', get: t => String(t.codec || t.format || '').toUpperCase() },
      { key: 'mood', label: 'Mood (Audio Analyzer)', hue: 'pink', maxVisible: 12, get: t => t.mood || [] },
      { key: 'musicalKey', label: 'Musical Key', hue: 'gold', searchable: true, maxVisible: 14, sort: 'label', get: t => t.musicalKey || '' },
      { key: 'explicit', label: 'Content Advisory', hue: 'amber', get: t => t.explicit ? (t.explicit === 'explicit' ? 'Explicit' : 'Clean') : '' },
      { key: 'genre', label: 'Genre', hue: 'violet', searchable: true, maxVisible: 14, get: t => t.genre || '' },
      { key: 'decade', label: 'Decade', hue: 'copper', sort: 'label', maxVisible: 10, get: t => decadeOf(t.releaseYear) },
      { key: 'album', label: 'Album', hue: 'sky', searchable: true, maxVisible: 14, get: t => t.album || '' },
      { key: 'sampleRate', label: 'Sample Rate', hue: 'teal', sort: 'label', get: t => t.sampleRate ? `${(t.sampleRate / 1000).toFixed(1).replace(/\.0$/, '')} kHz` : '' },
      { key: 'bitDepth', label: 'Bit Depth', hue: 'copper', sort: 'label', get: t => t.bitDepth ? `${t.bitDepth}-bit` : '' }
    ],
    ranges: [
      { key: 'bpm', label: 'BPM', minHint: '60', maxHint: '200', ignoreZero: true, get: t => t.bpm || 0 },
      { key: 'energy', label: 'Energy', minHint: '0', maxHint: '100', ignoreZero: true, get: t => t.energy || 0 },
      { key: 'year', label: 'Year', minHint: '1950', maxHint: '2026', ignoreZero: true, get: t => t.releaseYear || 0 },
      { key: 'durationSec', label: 'Sec', minHint: '60', maxHint: '600', ignoreZero: true, get: t => t.durationSec || 0 },
      { key: 'sizeMb', label: 'Size (MB)', step: 1, minHint: '0', maxHint: '200', ignoreZero: true, get: t => t.sizeMb || 0 }
    ],
    sorts: [
      { key: 'title', label: 'Title (A–Z)', type: 'string', defaultDir: 'asc', get: t => t.title || '' },
      { key: 'downloaded', label: 'Recently Downloaded', defaultDir: 'desc', get: t => t.downloadedTs || 0, zeroLast: true },
      { key: 'artist', label: 'Artist (A–Z)', type: 'string', defaultDir: 'asc', get: t => t.artist || '' },
      { key: 'album', label: 'Album (A–Z)', type: 'string', defaultDir: 'asc', get: t => t.album || '' },
      { key: 'year', label: 'Release Year (Newest ↓)', defaultDir: 'desc', get: t => t.releaseYear || 0, zeroLast: true },
      { key: 'year_asc', label: 'Oldest First (Year ↑)', forceDir: 'asc', get: t => t.releaseYear || 0, zeroLast: true },
      { key: 'bpm', label: 'BPM (Tempo)', defaultDir: 'desc', get: t => t.bpm || 0, zeroLast: true },
      { key: 'energy', label: 'Energy', defaultDir: 'desc', get: t => t.energy || 0, zeroLast: true },
      { key: 'rank', label: 'Popularity Rank', defaultDir: 'desc', get: t => t.rank || 0, zeroLast: true },
      { key: 'duration', label: 'Duration', defaultDir: 'desc', get: t => t.durationSec || 0, zeroLast: true },
      { key: 'size', label: 'File Size (MB)', defaultDir: 'desc', get: t => t.sizeMb || 0, zeroLast: true },
      { key: 'bitrate', label: 'Bitrate / Sample Rate', defaultDir: 'desc', get: t => (t.sampleRate || 0) * 10 + (t.bitrateKbps || 0), zeroLast: true },
      { key: 'random', label: 'Random Shuffle' }
    ]
  };
}

export function buildMusicOstSchema() {
  return {
    scope: 'music_ost',
    domainLabel: 'Albums',
    hasAdvisories: false,
    enrichDomain: 'music',
    searchPlaceholder: 'Search album, artist, game, mood, key... or bpm>=115 mood:epic year:1995..2026 lossless:yes',
    dslHint: 'Filter downloaded & OST albums by Lossless/MP3, format, BPM, musical key, mood, energy, track count, size, year, genre, or explicit advisory.',
    searchText: a => [a.albumTitle || a.title, a.gameName || a.artist, a.primaryFormat || a.format, a.genre, a.explicit, a.musicalKey, ...(a.mood || [])].join(' '),
    facets: [
      { key: 'tier', label: 'Audio Tier', hue: 'emerald', get: a => a.isLossless ? 'Lossless FLAC / WAV' : (a.kind === 'playlist' ? 'Custom Playlist' : 'MP3 / Lossy') },
      { key: 'format', label: 'Format', hue: 'indigo', get: a => String(a.primaryFormat || a.format || '').toUpperCase() },
      { key: 'mood', label: 'Mood (Audio Analyzer)', hue: 'pink', maxVisible: 12, get: a => a.mood || [] },
      { key: 'musicalKey', label: 'Musical Key', hue: 'gold', searchable: true, maxVisible: 14, sort: 'label', get: a => a.musicalKey || '' },
      { key: 'explicit', label: 'Content Advisory', hue: 'amber', get: a => a.explicit ? (a.explicit === 'explicit' ? 'Explicit' : 'Clean') : '' },
      { key: 'genre', label: 'Genre', hue: 'violet', searchable: true, maxVisible: 14, get: a => a.genre || '' },
      { key: 'decade', label: 'Decade', hue: 'copper', sort: 'label', maxVisible: 10, get: a => decadeOf(a.releaseYear) },
      { key: 'game', label: 'Artist / Game / Series', hue: 'sky', searchable: true, maxVisible: 16, get: a => a.gameName || a.artist || '' }
    ],
    ranges: [
      { key: 'bpm', label: 'BPM', minHint: '60', maxHint: '200', ignoreZero: true, get: a => a.bpm || 0 },
      { key: 'energy', label: 'Energy', minHint: '0', maxHint: '100', ignoreZero: true, get: a => a.energy || 0 },
      { key: 'tracks', label: 'Tracks', minHint: '1', maxHint: '100', ignoreZero: true, get: a => a.trackCount || 0 },
      { key: 'sizeMb', label: 'Size (MB)', minHint: '0', maxHint: '2000', ignoreZero: true, get: a => a.totalSizeMb || 0 },
      { key: 'year', label: 'Year', minHint: '1960', maxHint: '2026', ignoreZero: true, get: a => a.releaseYear || 0 }
    ],
    sorts: [
      { key: 'lossless', label: 'Lossless First', defaultDir: 'desc', get: a => (a.isLossless ? 100000 : 0) + (a.totalSizeMb || 0) },
      { key: 'downloaded', label: 'Recently Downloaded', defaultDir: 'desc', get: a => a.downloadedTs || 0, zeroLast: true },
      { key: 'year', label: 'Release Year (Newest ↓)', defaultDir: 'desc', get: a => a.releaseYear || 0, zeroLast: true },
      { key: 'year_asc', label: 'Oldest First (Year ↑)', forceDir: 'asc', get: a => a.releaseYear || 0, zeroLast: true },
      { key: 'title', label: 'Album Title (A–Z)', type: 'string', defaultDir: 'asc', get: a => a.albumTitle || a.title || '' },
      { key: 'game', label: 'Artist / Game (A–Z)', type: 'string', defaultDir: 'asc', get: a => a.gameName || a.artist || '' },
      { key: 'bpm', label: 'BPM (Tempo)', defaultDir: 'desc', get: a => a.bpm || 0, zeroLast: true },
      { key: 'energy', label: 'Energy', defaultDir: 'desc', get: a => a.energy || 0, zeroLast: true },
      { key: 'tracks', label: 'Track Count', defaultDir: 'desc', get: a => a.trackCount || 0, zeroLast: true },
      { key: 'size', label: 'Album Size (MB)', defaultDir: 'desc', get: a => a.totalSizeMb || 0, zeroLast: true },
      { key: 'random', label: 'Random Shuffle' }
    ]
  };
}

export function buildMusicDiscoverSchema({ getCollections, getLabels, isSaved, isDownloaded, getMatchPct } = {}) {
  return {
    scope: 'music_discover',
    domainLabel: 'Discover Music',
    hasAdvisories: false,
    serverHandlesPlainTerms: true,
    enrichDomain: 'music',
    searchPlaceholder: 'Search any artist, composer, album, game OST, genre... or explicit:no genre:soundtrack year:1970..2026 tracks>=8',
    dslHint: 'Unified Server + Facet Search: queries Deezer + iTunes albums in parallel with exact release years, genres, explicit advisories, track counts & lossless size estimates.',
    searchText: a => [
      a.title, a.artist, a.recordType, a.genre, a.explicit, a.source, a.releaseYear,
      a.musicalKey, ...(a.mood || []), ...(getLabels ? (getLabels(a) || []) : [])
    ].join(' '),
    facets: [
      {
        key: 'status', label: 'Library Status', hue: 'emerald',
        order: ['New / Unowned', 'Saved in Library', 'Downloaded Offline'],
        get: a => {
          const out = [];
          const dl = isDownloaded && isDownloaded(a);
          const sv = isSaved && isSaved(a);
          if (dl) out.push('Downloaded Offline');
          else out.push('New / Unowned');
          if (sv) out.push('Saved in Library');
          return out;
        }
      },
      {
        key: 'recordType', label: 'Release Type', hue: 'indigo',
        get: a => {
          const rt = String(a.recordType || 'album').toLowerCase();
          if (rt === 'ep') return 'EP';
          if (rt === 'single') return 'Single';
          if (rt === 'compile' || rt === 'compilation') return 'Compilation';
          return 'Album / LP';
        }
      },
      { key: 'explicit', label: 'Content Advisory', hue: 'amber', get: a => a.explicit ? (a.explicit === 'explicit' ? 'Explicit' : 'Clean') : '' },
      { key: 'genre', label: 'Genre', hue: 'violet', searchable: true, maxVisible: 18, get: a => a.genre || '' },
      { key: 'decade', label: 'Decade', hue: 'copper', sort: 'label', maxVisible: 12, get: a => decadeOf(a.releaseYear) },
      { key: 'artist', label: 'Artist / Composer', hue: 'sky', searchable: true, maxVisible: 16, get: a => a.artist || '' },
      { key: 'source', label: 'Catalog Source', hue: 'teal', get: a => a.source || '' },
      { key: 'mood', label: 'Mood', hue: 'pink', maxVisible: 10, get: a => a.mood || [] },
      { key: 'collections', label: 'Playlists / Collections', hue: 'pink', maxVisible: 12, get: a => (getCollections ? getCollections(a) : []) },
      { key: 'labels', label: 'Custom Labels', hue: 'lime', maxVisible: 12, get: a => (getLabels ? getLabels(a) : []) }
    ],
    ranges: [
      { key: 'year', label: 'Year', minHint: '1955', maxHint: '2026', ignoreZero: true, get: a => a.releaseYear || 0 },
      { key: 'tracks', label: 'Tracks', minHint: '1', maxHint: '80', ignoreZero: true, get: a => a.trackCount || 0 },
      { key: 'sizeMb', label: 'Est. FLAC (MB)', minHint: '20', maxHint: '1500', ignoreZero: true, get: a => Math.round((a.trackCount || 10) * 26) },
      { key: 'bpm', label: 'BPM', minHint: '60', maxHint: '200', ignoreZero: true, get: a => a.bpm || 0 }
    ],
    sorts: [
      { key: 'popularity', label: 'Popularity / Catalog Rank', defaultDir: 'desc', isServerOrder: true, reverseDir: 'asc' },
      { key: 'match', label: 'Smart Taste Match %', defaultDir: 'desc', get: a => (getMatchPct ? getMatchPct(a) : (a.matchPct || 0)), zeroLast: true },
      { key: 'year', label: 'Release Year (Newest ↓)', defaultDir: 'desc', get: a => a.releaseYear || 0, zeroLast: true },
      { key: 'year_asc', label: 'Oldest First (Year ↑)', forceDir: 'asc', get: a => a.releaseYear || 0, zeroLast: true },
      { key: 'title', label: 'Album Title (A–Z)', type: 'string', defaultDir: 'asc', get: a => a.title || '' },
      { key: 'artist', label: 'Artist / Composer (A–Z)', type: 'string', defaultDir: 'asc', get: a => a.artist || '' },
      { key: 'tracks', label: 'Track Count', defaultDir: 'desc', get: a => a.trackCount || 0, zeroLast: true },
      { key: 'size', label: 'Est. FLAC Size (MB)', defaultDir: 'desc', get: a => Math.round((a.trackCount || 10) * 26), zeroLast: true },
      { key: 'random', label: 'Random Shuffle' }
    ]
  };
}
