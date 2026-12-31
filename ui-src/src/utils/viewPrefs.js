import { reactive, watch, toRef } from 'vue';
import { TOKEN } from '../stores/appStore';

const STORAGE_KEY = 'ucc_view_prefs_v1';

function loadLocal() {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    const parsed = raw ? JSON.parse(raw) : null;
    return parsed && typeof parsed === 'object' ? parsed : {};
  } catch {
    return {};
  }
}

const root = reactive(loadLocal());
let hydratedFromDisk = false;
let diskSaveTimer = null;

function applyThemeIfPresent() {
  const t = root?.app?.theme;
  if (typeof t === 'string' && t) {
    document.documentElement.dataset.theme = t;
  }
}

function scheduleDiskSave() {
  if (!hydratedFromDisk) return;
  if (diskSaveTimer) clearTimeout(diskSaveTimer);
  diskSaveTimer = setTimeout(() => {
    try {
      fetch('/api/system/ui-prefs', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-UCC-Token': TOKEN },
        body: JSON.stringify(root)
      }).catch(() => {});
    } catch {}
  }, 220);
}

watch(
  root,
  () => {
    try {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(root));
    } catch {}
    applyThemeIfPresent();
    scheduleDiskSave();
  },
  { deep: true }
);

export async function initDiskViewPrefs() {
  try {
    const resp = await fetch('/api/system/ui-prefs', { headers: { 'X-UCC-Token': TOKEN } });
    const data = await resp.json();
    const disk = data?.prefs;
    if (disk && typeof disk === 'object') {
      for (const [scope, vals] of Object.entries(disk)) {
        if (!vals || typeof vals !== 'object') continue;
        if (!root[scope] || typeof root[scope] !== 'object') root[scope] = {};
        for (const [k, v] of Object.entries(vals)) {
          root[scope][k] = v;
        }
      }
      applyThemeIfPresent();
    }
  } catch {}
  hydratedFromDisk = true;
}

export function useViewPref(scope, key, defaultValue) {
  if (!root[scope] || typeof root[scope] !== 'object') {
    root[scope] = {};
  }
  if (root[scope][key] === undefined) {
    root[scope][key] = defaultValue;
  }
  return toRef(root[scope], key);
}

export function setViewPref(scope, key, value) {
  if (!root[scope] || typeof root[scope] !== 'object') {
    root[scope] = {};
  }
  root[scope][key] = value;
}
