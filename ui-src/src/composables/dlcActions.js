import { reactive, ref } from 'vue';
import { api, notify } from '../stores/appStore';
import { askConfirm } from './useConfirm';

function read(key, fallback) {
  try { return JSON.parse(localStorage.getItem('ucc.dlc.' + key)) || fallback; }
  catch { return fallback; }
}
export function persist(key, value) {
  try { localStorage.setItem('ucc.dlc.' + key, JSON.stringify(value)); }
  catch { notify('Unable to save DLC preferences on this device.', true); }
}
export const settings = reactive({
  confirm: true, batch: 5, details: true, autoCheck: false, delay: 45, take: 100,
  destination: 'Ask Steam', ...read('options', {})
});
// Fail closed during a settings write, including when a second panel mounts mid-request.
export const policy = reactive({ saving: false, error: false });
let revision = 0;
export async function syncPolicy(value) {
  if (policy.saving) return;
  const writing = value !== undefined;
  const current = ++revision;
  policy.error = false;
  if (writing) {
    policy.saving = true;
    settings.destination = 'Store only';
    persist('options', settings);
  }
  try {
    const r = await api('/api/dlc-integrity/policy', writing ? { storeOnly: value === 'Store only' } : undefined);
    if (current !== revision) return;
    if (!r?.ok || typeof r.storeOnly !== 'boolean') throw new Error('DLC preference unavailable.');
    settings.destination = r.storeOnly ? 'Store only' : 'Ask Steam';
    persist('options', settings);
  } catch (e) {
    if (current !== revision) return;
    policy.error = true;
    settings.destination = 'Store only';
    persist('options', settings);
    throw e;
  } finally { if (writing) policy.saving = false; }
}
export const updated = ref(0);
export const notes = reactive(read('notes', {}));
export const manualEvents = ref(read('events', []));
export function remember(text) {
  manualEvents.value.unshift({ at: new Date().toISOString(), detail: text });
  persist('events', manualEvents.value);
}
export function note(key, field, value, label) {
  notes[key] = { ...notes[key], [field]: value, at: new Date().toISOString() };
  persist('notes', notes);
  remember(label + ' · ' + field + ' → ' + value + ' (your report)');
}
const pending = new Set();
export async function inspectReceipt(parent, id, gameDir = '') {
  if (!parent || !id) return;
  try {
    const r = await api('/api/dlc-integrity/verify', { parent: String(parent), id: String(id), gameDir });
    notify(r?.message || 'No evidence available.', !r?.ok, { title: 'Manifest evidence' });
  } finally { updated.value++; }
}
export async function requestDlc(item) {
  const id = String(item.dlcAppId || item.appId || '');
  const store = item.store || 'Steam';
  if (store === 'Steam' && settings.destination === 'Store only') { notify('Store only is enabled.', true); return; }
  const parent = String(item.parentSteamAppId || '');
  const gameDir = String(item.gameDir || '');
  const label = item.name || item.dlcName || id;
  const target = store === 'Steam' ? 'steam://install/' + id : item.storeUrl;
  if (!target || pending.has(target)) return;
  pending.add(target);
  try {
    if ((settings.confirm || item.reportedOwned) && !await askConfirm({
      title: 'Review ' + store + ' request', confirmText: 'Send request',
      message: [label, target, 'Your launcher checks the license and controls the download. UCC cannot undo a launcher install or approve a purchase.'].join('\n')
    })) return;
    const r = await api('/api/dlc-integrity/claim-free-dlc', {
      dlcAppId: id, store, parent, gameDir, reportedOwned: !!item.reportedOwned, storeUrl: item.storeUrl || ''
    });
    notify(r?.message || 'No response. Check activity before retrying.', !r?.ok, { title: 'Launcher request' });
    if (r?.ok && settings.autoCheck && parent && gameDir && store === 'Steam') {
      const ms = Math.max(10, Math.min(600, Number(settings.delay) || 45)) * 1000;
      setTimeout(() => inspectReceipt(parent, id, gameDir).catch(() => notify('Recheck failed.', true)), ms);
    }
  } finally { pending.delete(target); updated.value++; }
}
export async function requestBatch(input) {
  const ids = [...new Map(input.map(item => {
    const row = { id: String(item.dlcAppId || ''), parent: String(item.parentSteamAppId || ''), gameDir: String(item.gameDir || '') };
    return [JSON.stringify(row), row];
  })).values()];
  if (ids.some(r => !r.id || !r.parent || !r.gameDir)) { notify('Select installed Steam games before reviewing requests.', true); return; }
  const limit = Math.max(1, Math.min(20, Math.trunc(Number(settings.batch) || 5)));
  if (settings.destination === 'Store only') { notify('Store only is enabled.', true); return; }
  if (!ids.length || pending.has('batch')) return;
  pending.add('batch');
  try {
    for (let i = 0; i < ids.length; i += limit) {
      if (settings.destination === 'Store only') break;
      const group = ids.slice(i, i + limit);
      if (!await askConfirm({
        title: 'Steam requests ' + (i + 1) + '–' + (i + group.length) + ' of ' + ids.length,
        message: group.map(r => 'steam://install/' + r.id + ' · ' + r.gameDir).join('\n') + '\nSteam decides eligibility. Cancel to stop sending further requests.',
        confirmText: 'Send this batch'
      })) break;
      const r = await api('/api/dlc-integrity/claim-free-dlc-batch', { requests: group });
      if (settings.autoCheck) {
        const ms = Math.max(10, Math.min(600, Number(settings.delay) || 45)) * 1000;
        for (const row of r?.results || []) {
          if (row.state === 'Requested' && row.gameDir)
            setTimeout(() => inspectReceipt(row.parent, row.id, row.gameDir).catch(() => notify('Recheck failed.', true)), ms);
        }
      }
      notify(r?.message || 'No response. Check activity before retrying.', !r?.ok, { title: 'Launcher request' });
      updated.value++;
      if (!r?.ok) break;
    }
  } finally { pending.delete('batch'); }
}
export async function reviewFiles(body, undo = false) {
  const run = payload => undo ? api('/api/dlc-integrity/undo', payload) : api('/api/dlc-integrity/toggle-local-dlc', payload);
  const plan = await run({ ...body, preview: true });
  if (!plan?.ok || !plan.token) { notify(plan?.message || 'No approved file plan.', true); return false; }
  const lines = plan.files.map(f => f.from + ' → ' + f.to + ' (' + f.bytes + ' bytes)\nSHA-256 ' + f.sha256);
  if (!await askConfirm({
    title: undo ? 'Review file restore' : 'Review local pack changes',
    message: [plan.root, ...lines, 'Backup folder ' + plan.backupRoot, 'Close the game first. Only change optional files you recognize.'].join('\n'),
    confirmText: undo ? 'Restore files' : 'Back up and apply'
  })) return false;
  try {
    const r = await run({ ...body, token: plan.token });
    notify(r?.message || 'No response. Check the files before retrying.', !r?.ok, { title: 'Launcher request' });
    return !!r?.ok;
  } finally { updated.value++; }
}
