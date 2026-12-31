// Off-thread Vite module Web Worker for single-pass ES2025 Set-algebra facet counting on large catalogs (>= 1,500 items).
import { computeFacetCounts } from './facetEngine.js';

self.addEventListener('message', (event) => {
  const msg = event?.data;
  if (!msg || typeof msg !== 'object') return;
  const { id, items, schema, state } = msg;
  try {
    const counts = computeFacetCounts(items || [], schema || {}, state || {});
    self.postMessage({ id, ok: true, counts });
  } catch (err) {
    self.postMessage({
      id,
      ok: false,
      error: err?.message || String(err)
    });
  }
});
