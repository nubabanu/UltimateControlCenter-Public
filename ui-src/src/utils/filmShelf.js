function filmId(film) {
  const id = String(film.imdbId || film.id || '').trim().toLowerCase();
  return /^tt\d{6,10}$/.test(id) && !/^tt0+$/.test(id) ? id : '';
}

function titleYear(film) {
  const year = String(film.year || '').trim();
  if (!/^\d{4}$/.test(year)) return '';
  const words = String(film.title || '').normalize('NFKC').toLowerCase().trim().split(/\s+/);
  // Collapse spaced initials only. Ordinary word boundaries distinguish different films.
  const title = words.every(w => /^\p{L}\.?$/u.test(w)) ? words.join('').replaceAll('.', '') : words.join(' ');
  return title ? title + '|' + year : '';
}

// Keep every local cut. Only suppress a saved placeholder when the library represents it.
export function savedOnlyFilms(local, library) {
  const ids = new Set();
  const byTitle = new Map();
  for (const film of local) {
    const id = filmId(film);
    const key = titleYear(film);
    if (id) ids.add(id);
    if (key) {
      if (!byTitle.has(key)) byTitle.set(key, new Set());
      byTitle.get(key).add(id);
    }
  }
  const saved = (library || []).filter(f => f.domain === 'film');
  const savedIds = new Map();
  for (const film of saved) {
    const key = titleYear(film);
    if (!savedIds.has(key)) savedIds.set(key, new Set());
    savedIds.get(key).add(filmId(film));
  }
  return saved.filter(film => {
    const id = filmId(film);
    if (id && ids.has(id)) return false;
    const key = titleYear(film);
    const matches = byTitle.get(key);
    if (!matches || matches.size !== 1 || savedIds.get(key).size !== 1) return true;
    return !!id && !matches.has('');
  });
}
