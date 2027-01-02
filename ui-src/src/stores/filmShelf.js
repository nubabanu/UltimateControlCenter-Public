import { computed } from 'vue';
import { store, getUnmatchedActiveDownloadsForDomain } from './appStore';
import { savedOnlyFilms } from '../utils/filmShelf';

export const addedOnlyFilms = computed(() => savedOnlyFilms(store.films, store.savedLibrary));

export const filmFacetPool = computed(() => {
  const normalizedAdded = addedOnlyFilms.value.map(af => ({
    id: `added_${af.id}`,
    _savedId: af.id,
    _isAddedOnly: true,
    posterUrl: af.coverUrl || '',
    imdbId: af.imdbId || (/^tt\d+$/i.test(af.id) ? af.id : ''),
    title: af.title,
    year: af.year || '',
    imdbRating: af.rating || 0,
    metacriticScore: af.metacriticScore || 0,
    genres: af.genres || [],
    hasExternalSub: false,
    _searchBlob: `${af.title || ''} ${af.year || ''} ${(af.genres || []).join(' ')}`.toLowerCase()
  }));
  const liveDlFilms = getUnmatchedActiveDownloadsForDomain('film', [...normalizedAdded, ...store.films]).map(dl => ({
    id: `dl_${dl.uid}`,
    _isAddedOnly: true,
    _isDownloadingOnly: true,
    _activeDl: dl,
    posterUrl: dl.coverUrl || '',
    title: dl.cleanTitle,
    year: dl.year || '',
    imdbRating: dl.rating || 0,
    metacriticScore: dl.metacriticScore || 0,
    genres: dl.genres || [],
    hasExternalSub: false,
    _searchBlob: `${dl.cleanTitle || ''} ${dl.rawTitle || ''} ${dl.year || ''} ${(dl.genres || []).join(' ')}`.toLowerCase()
  }));
  return [...liveDlFilms, ...normalizedAdded, ...store.films];
});
