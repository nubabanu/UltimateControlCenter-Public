import { createApp } from 'vue';
import './styles/theme.css';
import App from './App.vue';
import BreezeIcon from './components/BreezeIcon.vue';
import { store, api, TAB_TITLES, logActivity, redactLogText } from './stores/appStore';

const INTERACTIVE_SELECTOR = [
  'button',
  '[role="button"]',
  '[role="tab"]',
  'a[href]',
  '.nav-item',
  '.subtab-btn',
  '.occasion-card',
  '.chip',
  '.facet-pill',
  '.pill-btn',
  '.toggle-row',
  '.card-action',
  'summary',
  'input[type="checkbox"]',
  'input[type="radio"]'
].join(',');

function normalizeLabel(raw) {
  const s = redactLogText(String(raw || '').replace(/\s+/g, ' ').trim());
  return s.length > 64 ? s.slice(0, 64) + '…' : s;
}

function getClickContext(el) {
  const modal = el.closest?.('.modal-backdrop, .modal-box');
  if (modal) {
    const h = modal.querySelector('h2, h3');
    if (h && h.textContent) return normalizeLabel(h.textContent).slice(0, 36);
  }
  return TAB_TITLES[store.activeTab] || 'App';
}

function getElementLabel(el) {
  const custom = el.getAttribute('data-log-label');
  if (custom) return normalizeLabel(custom);

  const aria = el.getAttribute('aria-label');
  if (aria) return normalizeLabel(aria);

  if (el.tagName === 'INPUT') {
    const lbl = el.closest('label') || (el.id ? document.querySelector(`label[for="${CSS.escape(el.id)}"]`) : null);
    if (lbl && lbl.textContent) return normalizeLabel(lbl.textContent);
    const title = el.getAttribute('title');
    if (title) return normalizeLabel(title);
    return normalizeLabel(el.name || el.id || el.type);
  }

  const txt = normalizeLabel(el.textContent);
  if (txt) return txt;

  const title = el.getAttribute('title');
  if (title) return normalizeLabel(title);

  return normalizeLabel(el.id || el.tagName.toLowerCase());
}

document.addEventListener('click', (evt) => {
  try {
    const target = evt.target;
    if (!target || typeof target.closest !== 'function') return;
    if (target.closest('[data-no-click-log]')) return;

    const el = target.closest(INTERACTIVE_SELECTOR);
    if (!el) return;
    if (el.disabled || el.getAttribute('aria-disabled') === 'true') return;

    const ctx = getClickContext(el);
    const label = getElementLabel(el);
    if (!label) return;

    if (el.tagName === 'INPUT' && (el.type === 'checkbox' || el.type === 'radio')) {
      const state = el.checked ? 'ON' : 'OFF';
      logActivity('Toggle', `[${ctx}] ${label} -> ${state}`);
      return;
    }

    const titleAttr = el.getAttribute('title');
    const detail = titleAttr && normalizeLabel(titleAttr) !== label ? normalizeLabel(titleAttr) : '';
    logActivity('Click', `[${ctx}] ${label}`, detail);
  } catch {}
}, true);

// Global Frontend Error & Promise Rejection Boundary -> reports to Activity Log + Self-Doctor (/api/diagnostics/ui-error)
let _reportingUiErr = false;
const _recentUiErrKeys = new Map();

function reportUiRuntimeError(source, err, extraInfo = '') {
  if (_reportingUiErr) return;
  try {
    const msg = redactLogText(String(err?.message || err || 'Unknown frontend error').trim()).slice(0, 220);
    if (!msg || msg.includes('ResizeObserver loop')) return;
    const dedupeKey = `${source}:${msg}`;
    const now = Date.now();
    if (now - (_recentUiErrKeys.get(dedupeKey) || 0) < 5000) return;
    _recentUiErrKeys.set(dedupeKey, now);

    const stack = redactLogText(String(err?.stack || extraInfo || '').trim()).slice(0, 420);
    const tab = TAB_TITLES[store.activeTab] || store.activeTab || 'App';
    logActivity('UI Error', `[${source} • ${tab}] ${msg}`, stack, true);

    _reportingUiErr = true;
    api('/api/diagnostics/ui-error', { source, tab, message: msg, stack })
      .catch(() => {})
      .finally(() => { _reportingUiErr = false; });
  } catch {
    _reportingUiErr = false;
  }
}

window.addEventListener('error', (e) => {
  reportUiRuntimeError('window.onerror', e.error || e.message, `${e.filename || ''}:${e.lineno || 0}`);
});

window.addEventListener('unhandledrejection', (e) => {
  reportUiRuntimeError('unhandledrejection', e.reason);
});

const app = createApp(App);
app.component('BreezeIcon', BreezeIcon);
app.config.errorHandler = (err, _instance, info) => {
  reportUiRuntimeError('Vue', err, info || '');
};
app.mount('#app');
// The second callback follows a rendered frame. Background tabs can legitimately report it later.
if (window.chrome?.webview?.postMessage) {
  requestAnimationFrame(() => requestAnimationFrame(() => window.chrome.webview.postMessage('UCC_FIRST_FRAME')));
}
