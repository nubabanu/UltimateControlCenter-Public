<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import { api, notify } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const loading = ref(false);
const saving = ref(false);
const shortcuts = ref([]);
const statuses = ref([]);
const actionCatalog = ref([]);
const isHeadless = ref(false);

const editingId = ref(null); // string id when rebinding
const captureValue = ref('');
const probeResult = ref(null);
const listeningFor = ref(''); // 'rebind' | 'add' | ''

const addOpen = ref(false);
const addLabel = ref('');
const addHotkey = ref('');
const addActionType = ref('displaySwitch');
const addActionArg = ref('');
const addProbe = ref(null);
const resetArmed = ref(false);

const inspectorOpen = ref(true);
const inspecting = ref(false);
const inspectData = ref(null);
const watchersFullCfg = ref(null);
const savingChords = ref(false);

async function loadControllerChords() {
  try {
    const r = await api('/api/watchers/status');
    if (r?.config) {
      if (r.config.controller) {
        if (!r.config.controller.mouseChord) r.config.controller.mouseChord = 'Back+L3';
        if (r.config.controller.voiceChordEnabled === undefined) r.config.controller.voiceChordEnabled = true;
        if (!r.config.controller.voiceChordHoldMs) r.config.controller.voiceChordHoldMs = 350;
      }
      watchersFullCfg.value = r.config;
    }
  } catch {}
}

async function saveControllerChords() {
  if (!watchersFullCfg.value?.controller) return;
  savingChords.value = true;
  try {
    // Patch ONLY controller section so shortcuts, keyboard media, OLED & EQ settings are never overwritten
    const r = await api('/api/watchers/config', { controller: watchersFullCfg.value.controller });
    if (r?.config) watchersFullCfg.value = r.config;
    notify(r?.message || 'Saved Controller Chord bindings & hold timings!', r?.ok === false);
  } finally {
    savingChords.value = false;
  }
}

async function runInspect() {
  inspecting.value = true;
  try {
    const r = await api('/api/watchers/shortcuts/inspect');
    if (r?.ok) inspectData.value = r;
  } catch (err) {
    notify(`Could not inspect system shortcuts: ${err?.message || err}`, true);
  } finally {
    inspecting.value = false;
  }
}

async function applySuggestedHotkey(row, newCombo) {
  const next = shortcuts.value.map(sc => sc.id === row.id ? { ...sc, hotkey: newCombo, enabled: true } : sc);
  saving.value = true;
  try {
    const r = await api('/api/watchers/shortcuts', { shortcuts: next });
    if (r?.ok) {
      shortcuts.value = r.shortcuts || [];
      statuses.value = r.statuses || [];
      notify(`Rebound '${row.label}' to ${newCombo} live!`);
      await runInspect();
    } else {
      notify(r?.message || 'Rebind failed.', true);
    }
  } finally {
    saving.value = false;
  }
}

async function loadShortcuts() {
  loading.value = true;
  try {
    const r = await api('/api/watchers/shortcuts');
    if (r?.ok) {
      shortcuts.value = r.shortcuts || [];
      statuses.value = r.statuses || [];
      actionCatalog.value = r.actionCatalog || [];
      isHeadless.value = !!r.isHeadless;
    }
    await runInspect();
  } catch (err) {
    notify(`Could not load shortcuts: ${err?.message || err}`, true);
  } finally {
    loading.value = false;
  }
}

onMounted(() => {
  loadShortcuts();
  loadControllerChords();
  window.addEventListener('keydown', onGlobalCapture, true);
  window.addEventListener('ucc-shortcuts-updated', loadShortcuts);
});
onUnmounted(() => {
  window.removeEventListener('keydown', onGlobalCapture, true);
  window.removeEventListener('ucc-shortcuts-updated', loadShortcuts);
});

const mergedRows = computed(() => {
  const byId = new Map(statuses.value.map(s => [s.id, s]));
  return shortcuts.value.map(sc => {
    const st = byId.get(sc.id) || {};
    return {
      ...sc,
      registered: !!st.registered,
      errorCode: st.errorCode || 0,
      statusNote: st.statusNote || (sc.enabled ? 'Pending sync' : 'Disabled')
    };
  });
});

const registeredCount = computed(() => mergedRows.value.filter(r => r.enabled && r.registered).length);
const enabledCount = computed(() => mergedRows.value.filter(r => r.enabled).length);
const conflictCount = computed(() => mergedRows.value.filter(r => r.enabled && r.errorCode === 1409).length);

const selectedAddMeta = computed(() =>
  actionCatalog.value.find(a => a.type === addActionType.value) || { needsArg: false, argPlaceholder: '', domain: 'sky', label: '' }
);

function actionBadgeClass(type) {
  const meta = actionCatalog.value.find(a => a.type === type);
  const d = meta?.domain || 'sky';
  if (d === 'teal') return 'badge-teal';
  if (d === 'gold') return 'badge-gold';
  if (d === 'copper') return 'badge-copper';
  if (d === 'emerald') return 'badge-emerald';
  return 'badge-cyan';
}

function actionLabel(sc) {
  const meta = actionCatalog.value.find(a => a.type === sc.actionType);
  const base = meta?.label || sc.actionType;
  return sc.actionArg ? `${base} (${sc.actionArg})` : base;
}

function eventToCombo(e) {
  const code = e.code || '';
  const key = e.key || '';
  if (['Control', 'Alt', 'Shift', 'Meta', 'OS'].includes(key)) return null;
  let k;
  if (/^Key([A-Z])$/.test(code)) k = code.slice(3);
  else if (/^Digit([0-9])$/.test(code)) k = code.slice(5);
  else if (/^F([1-9]|1[0-9]|2[0-4])$/.test(code)) k = code;
  else if (/^Numpad([0-9])$/.test(code)) k = code;
  else if (code === 'Space') k = 'Space';
  else if (code === 'Tab') k = 'Tab';
  else if (code === 'Enter') k = 'Enter';
  else if (code === 'Escape') k = 'Escape';
  else if (code === 'Backspace') k = 'Backspace';
  else if (['Insert', 'Delete', 'Home', 'End', 'PageUp', 'PageDown', 'Pause', 'Minus', 'Equal', 'BracketLeft', 'BracketRight', 'Semicolon', 'Quote', 'Comma', 'Period', 'Slash', 'Backslash', 'Backquote'].includes(code)) k = code;
  else if (code === 'ArrowUp') k = 'Up';
  else if (code === 'ArrowDown') k = 'Down';
  else if (code === 'ArrowLeft') k = 'Left';
  else if (code === 'ArrowRight') k = 'Right';
  else return null;

  const mods = [];
  if (e.ctrlKey) mods.push('Ctrl');
  if (e.altKey) mods.push('Alt');
  if (e.shiftKey) mods.push('Shift');
  if (e.metaKey) mods.push('Win');
  if (!mods.length && !/^F\d+$/.test(k)) return null;
  return [...mods, k].join('+');
}

async function runProbe(combo, ignoreId, targetRef) {
  targetRef.value = null;
  if (!combo) return;
  try {
    const r = await api('/api/watchers/shortcuts/probe', { hotkey: combo, ignoreId: ignoreId || '' });
    targetRef.value = r;
  } catch {}
}

async function onGlobalCapture(e) {
  if (!listeningFor.value) return;
  if (e.key === 'Escape' && !e.ctrlKey && !e.altKey && !e.shiftKey) {
    e.preventDefault();
    e.stopPropagation();
    listeningFor.value = '';
    return;
  }
  const combo = eventToCombo(e);
  e.preventDefault();
  e.stopPropagation();
  if (!combo) return;

  if (listeningFor.value === 'rebind' && editingId.value) {
    captureValue.value = combo;
    listeningFor.value = '';
    await runProbe(combo, editingId.value, probeResult);
  } else if (listeningFor.value === 'add') {
    addHotkey.value = combo;
    listeningFor.value = '';
    await runProbe(combo, '', addProbe);
  }
}

async function persistList(nextList, msg) {
  saving.value = true;
  try {
    const r = await api('/api/watchers/shortcuts', { shortcuts: nextList });
    if (r?.ok) {
      shortcuts.value = r.shortcuts || [];
      statuses.value = r.statuses || [];
      isHeadless.value = !!r.isHeadless;
      window.dispatchEvent(new CustomEvent('ucc-shortcuts-updated'));
      notify(msg || 'Shortcuts updated and reloaded live.');
      return true;
    }
    notify(r?.message || 'Failed to save shortcuts.', true);
    return false;
  } catch (err) {
    notify(`Save error: ${err?.message || err}`, true);
    return false;
  } finally {
    saving.value = false;
  }
}

function startRebind(row) {
  editingId.value = row.id;
  captureValue.value = row.hotkey;
  probeResult.value = null;
  listeningFor.value = 'rebind';
}

function cancelRebind() {
  editingId.value = null;
  captureValue.value = '';
  probeResult.value = null;
  listeningFor.value = '';
}

async function commitRebind(row) {
  const nextHk = (captureValue.value || '').trim();
  if (!nextHk) return;
  if (probeResult.value && probeResult.value.available === false) {
    notify(probeResult.value.message || 'Resolve shortcut conflict first.', true);
    return;
  }
  const nextList = shortcuts.value.map(s => s.id === row.id ? { ...s, hotkey: nextHk, enabled: true } : s);
  const ok = await persistList(nextList, `Rebound '${row.label}' to ${nextHk}.`);
  if (ok) cancelRebind();
}

async function toggleEnabled(row) {
  const nextVal = !row.enabled;
  const nextList = shortcuts.value.map(s => s.id === row.id ? { ...s, enabled: nextVal } : s);
  await persistList(nextList, `${row.label}: ${nextVal ? 'Enabled' : 'Disabled'}.`);
}

async function deleteShortcut(row) {
  const nextList = shortcuts.value.filter(s => s.id !== row.id);
  await persistList(nextList, `Removed shortcut '${row.label}'.`);
}

async function setAllShortcutsEnabled(enabled) {
  const nextList = shortcuts.value.map(s => ({ ...s, enabled: !!enabled }));
  await persistList(nextList, `${enabled ? 'Enabled' : 'Disabled'} all ${nextList.length} global shortcuts.`);
}

async function reregisterAllShortcuts() {
  saving.value = true;
  try {
    const r = await api('/api/watchers/shortcuts/reregister', {});
    if (r?.ok) {
      shortcuts.value = r.shortcuts || [];
      statuses.value = r.statuses || [];
      notify('Re-registered all enabled global shortcuts with Win32!');
      await runInspect();
    }
  } finally { saving.value = false; }
}

async function autoResolveAllConflicts() {
  const sugg = inspectData.value?.suggestions || {};
  let changed = 0;
  const nextList = shortcuts.value.map(sc => {
    const row = mergedRows.value.find(m => m.id === sc.id);
    if (row && row.enabled && row.errorCode === 1409 && sugg[sc.id]?.length) {
      changed++;
      return { ...sc, hotkey: sugg[sc.id][0], enabled: true };
    }
    return sc;
  });
  if (!changed) { notify('No auto-resolvable 1409 conflicts found!'); return; }
  await persistList(nextList, `Auto-resolved ${changed} shortcut conflict(s)!`);
  await runInspect();
}

async function resetSingleShortcut(row) {
  saving.value = true;
  try {
    const r = await api('/api/watchers/shortcuts/reset-one', { id: row.id });
    if (r?.ok) {
      shortcuts.value = r.shortcuts || [];
      statuses.value = r.statuses || [];
      notify(`Restored default keybind for '${row.label}'.`);
    } else notify(r?.message || 'Cannot reset custom shortcut.', true);
  } finally { saving.value = false; }
}

async function triggerSingleShortcut(row) {
  const r = await api('/api/watchers/shortcuts/trigger', { id: row.id });
  notify(r?.message || `Triggered '${row.label}'.`, !r?.ok);
}

async function setAllControllerChords(enabled) {
  if (!watchersFullCfg.value?.controller) return;
  const c = watchersFullCfg.value.controller;
  c.enabled = !!enabled;
  c.tvToggleEnabled = !!enabled;
  c.mouseModeEnabled = !!enabled;
  c.replayChordEnabled = !!enabled;
  c.altF4ChordEnabled = !!enabled;
  c.voiceChordEnabled = !!enabled;
  await saveControllerChords();
}

async function resetControllerChords() {
  savingChords.value = true;
  try {
    const r = await api('/api/watchers/reset-section', { section: 'controller' });
    if (r?.config) watchersFullCfg.value = r.config;
    notify(r?.message || 'Reset controller chords to defaults.');
  } finally { savingChords.value = false; }
}

async function commitAdd() {
  const lbl = addLabel.value.trim() || selectedAddMeta.value.label || 'Custom Shortcut';
  const hk = addHotkey.value.trim();
  if (!hk) {
    notify('Press or type a key combination first.', true);
    return;
  }
  if (addProbe.value && addProbe.value.available === false) {
    notify(addProbe.value.message || 'Choose a non-conflicting key combination.', true);
    return;
  }
  const id = `custom_${Date.now().toString(36)}`;
  const nextList = [
    ...shortcuts.value,
    {
      id,
      label: lbl,
      hotkey: hk,
      actionType: addActionType.value,
      actionArg: addActionArg.value.trim(),
      enabled: true
    }
  ];
  const ok = await persistList(nextList, `Added shortcut '${lbl}' (${hk}).`);
  if (ok) {
    addOpen.value = false;
    addLabel.value = '';
    addHotkey.value = '';
    addActionArg.value = '';
    addProbe.value = null;
    listeningFor.value = '';
  }
}

async function resetDefaults() {
  if (!resetArmed.value) {
    resetArmed.value = true;
    setTimeout(() => { resetArmed.value = false; }, 4500);
    return;
  }
  resetArmed.value = false;
  saving.value = true;
  try {
    const r = await api('/api/watchers/shortcuts/reset', {});
    if (r?.ok) {
      shortcuts.value = r.shortcuts || [];
      statuses.value = r.statuses || [];
      notify('Restored all 10 default global shortcuts.');
    }
  } finally {
    saving.value = false;
  }
}
</script>

<template>
  <div class="card accent-cyan" style="margin-bottom:14px;">
    <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
      <div>
        <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
          <BreezeIcon name="sliders" :size="15" style="color:var(--sky);" />
          <strong style="font-size:14.5px;color:var(--text-main);">Global Shortcuts Manager (Live Native Win32)</strong>
          <span class="badge" :class="conflictCount > 0 ? 'badge-rose' : (registeredCount === enabledCount ? 'badge-emerald' : 'badge-amber')">
            {{ isHeadless ? `${enabledCount} Configured` : `${registeredCount} / ${enabledCount} Registered` }}
          </span>
          <span v-if="conflictCount > 0" class="badge badge-rose">{{ conflictCount }} Conflict(s)</span>
        </div>
        <div style="font-size:11.6px;color:var(--text-muted);margin-top:3px;">
          Rebind, disable, delete, or add custom global shortcuts — saves to <code>watchers-config.json</code> and reloads live with zero restart or rebuild.
        </div>
      </div>
      <div class="btn-row" style="flex-wrap:wrap;">
        <button class="btn btn-sm btn-emerald" :disabled="saving" @click="addOpen = !addOpen; listeningFor = addOpen ? 'add' : ''; addProbe = null;">
          <BreezeIcon name="plus" :size="12" /> Add Shortcut
        </button>
        <button class="btn btn-sm btn-teal" :disabled="saving" @click="setAllShortcutsEnabled(true)">Enable All</button>
        <button class="btn btn-sm btn-indigo" :disabled="saving" @click="setAllShortcutsEnabled(false)">Disable All</button>
        <button class="btn btn-sm btn-purple" :disabled="saving" @click="reregisterAllShortcuts">Re-Register All</button>
        <button v-if="conflictCount > 0" class="btn btn-sm btn-lime" :disabled="saving" @click="autoResolveAllConflicts">Auto-Resolve {{ conflictCount }} Conflict(s)</button>
        <button class="btn btn-sm btn-cyan" :disabled="loading || saving" @click="loadShortcuts">
          <BreezeIcon name="refresh" :size="12" /> Refresh
        </button>
        <button class="btn btn-sm btn-amber" :class="resetArmed ? 'tab-active' : 'tab-idle'" :disabled="saving" @click="resetDefaults">
          <BreezeIcon name="undo" :size="12" /> {{ resetArmed ? 'Click Again to Reset' : 'Reset Defaults' }}
        </button>
      </div>
    </div>

    <!-- Inline Add Shortcut Form -->
    <div v-if="addOpen" class="card accent-emerald" style="padding:11px 13px;margin-bottom:10px;">
      <div style="font-size:12px;font-weight:700;color:var(--text-emerald);margin-bottom:8px;">Add Custom Global Shortcut</div>
      <div style="display:grid;grid-template-columns:repeat(auto-fit, minmax(190px, 1fr));gap:8px;align-items:end;">
        <label style="font-size:11.2px;color:var(--text-muted);display:flex;flex-direction:column;gap:4px;">
          Label
          <input v-model="addLabel" type="text" class="input" placeholder="e.g. Toggle Mic Mute" />
        </label>
        <label style="font-size:11.2px;color:var(--text-muted);display:flex;flex-direction:column;gap:4px;">
          Action
          <select v-model="addActionType" class="select">
            <option v-for="a in actionCatalog" :key="a.type" :value="a.type">{{ a.label }}</option>
          </select>
        </label>
        <label v-if="selectedAddMeta.needsArg" style="font-size:11.2px;color:var(--text-muted);display:flex;flex-direction:column;gap:4px;">
          Argument / Path
          <input v-model="addActionArg" type="text" class="input" :placeholder="selectedAddMeta.argPlaceholder" />
        </label>
        <div style="display:flex;flex-direction:column;gap:4px;">
          <span style="font-size:11.2px;color:var(--text-muted);">Key Combination</span>
          <div style="display:flex;gap:5px;align-items:center;">
            <button
              type="button"
              class="btn btn-sm"
              :class="listeningFor === 'add' ? 'btn-amber' : 'btn-cyan'"
              style="flex:1;justify-content:center;white-space:nowrap;"
              @click="listeningFor = listeningFor === 'add' ? '' : 'add'"
            >
              {{ listeningFor === 'add' ? 'Press keys… (Esc cancel)' : (addHotkey || 'Click to Record Keys') }}
            </button>
          </div>
        </div>
      </div>
      <div style="display:flex;justify-content:space-between;align-items:center;margin-top:9px;gap:8px;flex-wrap:wrap;">
        <div style="font-size:11.2px;">
          <span v-if="addProbe" class="badge" :class="addProbe.available ? 'badge-emerald' : 'badge-rose'">{{ addProbe.message }}</span>
          <span v-else style="color:var(--text-muted);">Use Ctrl, Alt, Shift, or Win + a key (or F1–F24).</span>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-rose" @click="addOpen = false; listeningFor = '';">Cancel</button>
          <button class="btn btn-sm btn-emerald" :disabled="saving || !addHotkey || (addProbe && !addProbe.available)" @click="commitAdd">
            <BreezeIcon name="check" :size="12" /> Add &amp; Register
          </button>
        </div>
      </div>
    </div>

    <!-- Live Shortcuts Table -->
    <div style="overflow-x:auto;">
      <table class="data-table">
        <thead>
          <tr>
            <th style="width:52px;">On</th>
            <th style="min-width:190px;">Shortcut</th>
            <th style="min-width:195px;">Action</th>
            <th style="min-width:165px;">Key Combo</th>
            <th style="min-width:160px;">Status</th>
            <th style="min-width:155px;">Edit</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in mergedRows" :key="row.id">
            <td>
              <input type="checkbox" :checked="row.enabled" :disabled="saving" @change="toggleEnabled(row)" />
            </td>
            <td style="font-weight:600;color:var(--text-main);">{{ row.label }}</td>
            <td style="white-space:normal;">
              <span class="badge" :class="actionBadgeClass(row.actionType)">{{ actionLabel(row) }}</span>
            </td>
            <td>
              <template v-if="editingId === row.id">
                <div style="display:flex;flex-direction:column;gap:4px;">
                  <button
                    type="button"
                    class="btn btn-sm"
                    :class="listeningFor === 'rebind' ? 'btn-amber' : 'btn-cyan'"
                    @click="listeningFor = listeningFor === 'rebind' ? '' : 'rebind'"
                  >
                    {{ listeningFor === 'rebind' ? 'Press new keys…' : (captureValue || 'Record') }}
                  </button>
                  <span v-if="probeResult" class="badge" :class="probeResult.available ? 'badge-emerald' : 'badge-rose'" style="font-size:10px;">
                    {{ probeResult.message }}
                  </span>
                </div>
              </template>
              <code v-else class="gsp-keycap">{{ row.hotkey }}</code>
            </td>
            <td>
              <div style="display:flex;flex-direction:column;gap:4px;align-items:flex-start;">
                <span
                  class="badge"
                  :class="!row.enabled ? '' : (row.registered ? 'badge-emerald' : (row.errorCode === 1409 ? 'badge-rose' : (isHeadless ? 'badge-cyan' : 'badge-amber')))"
                >
                  {{ row.statusNote }}
                </span>
                <div v-if="row.enabled && row.errorCode === 1409 && inspectData?.suggestions?.[row.id]?.length" style="display:flex;gap:4px;flex-wrap:wrap;">
                  <button
                    v-for="sg in inspectData.suggestions[row.id].slice(0, 2)"
                    :key="sg"
                    class="btn btn-sm btn-emerald"
                    style="padding:1px 6px;font-size:10px;"
                    :disabled="saving"
                    @click="applySuggestedHotkey(row, sg)"
                  >
                    Use {{ sg }}
                  </button>
                </div>
              </div>
            </td>
            <td>
              <div class="btn-row" style="gap:4px;">
                <template v-if="editingId === row.id">
                  <button class="btn btn-sm btn-emerald" :disabled="saving || !captureValue || (probeResult && !probeResult.available)" @click="commitRebind(row)">Save</button>
                  <button class="btn btn-sm btn-amber" @click="cancelRebind">Cancel</button>
                </template>
                <template v-else>
                  <button class="btn btn-sm btn-emerald" :disabled="saving" title="Test / Trigger this shortcut action now" @click="triggerSingleShortcut(row)">Test</button>
                  <button class="btn btn-sm btn-cyan" :disabled="saving" @click="startRebind(row)">Rebind</button>
                  <button v-if="!row.id?.startsWith('custom_')" class="btn btn-sm btn-amber" :disabled="saving" title="Reset this shortcut to default keybind" @click="resetSingleShortcut(row)">↺</button>
                  <button class="btn btn-sm btn-rose" :disabled="saving" title="Remove shortcut" @click="deleteShortcut(row)">
                    <BreezeIcon name="trash" :size="11" />
                  </button>
                </template>
              </div>
            </td>
          </tr>
        </tbody>
      </table>
      <div v-if="!mergedRows.length && !loading" style="padding:14px;text-align:center;color:var(--text-muted);font-size:12px;">
        No global shortcuts configured — click <strong>Add Shortcut</strong> or <strong>Reset Defaults</strong>.
      </div>
    </div>

    <!-- System Shortcuts & Conflict Inspector (v7.58) -->
    <div style="margin-top:14px;border-top:1px solid var(--border);padding-top:12px;">
      <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
        <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
          <BreezeIcon name="search" :size="14" style="color:var(--teal);" />
          <strong style="font-size:13px;color:var(--text-main);">System Shortcuts &amp; Conflict Inspector</strong>
          <span v-if="inspectData" class="badge badge-teal">{{ inspectData.scannedAt }}</span>
          <span v-if="inspectData?.runningApps?.length" class="badge badge-indigo">{{ inspectData.runningApps.length }} hotkey apps running</span>
          <span v-if="inspectData?.discoveredConfigs?.length" class="badge badge-teal">{{ inspectData.discoveredConfigs.length }} config shortcuts found</span>
        </div>
        <div class="btn-row">
          <button class="btn btn-sm btn-teal" :disabled="inspecting" @click="runInspect">
            <BreezeIcon name="refresh" :size="11" /> {{ inspecting ? 'Scanning...' : 'Scan System' }}
          </button>
          <button class="btn btn-sm btn-cyan" @click="inspectorOpen = !inspectorOpen">{{ inspectorOpen ? 'Hide' : 'Show' }}</button>
        </div>
      </div>

      <template v-if="inspectorOpen && inspectData">
        <div style="font-size:11.2px;color:var(--text-dim);margin-bottom:10px;">
          {{ inspectData.windowsLimitationNote }}
        </div>

        <!-- 1. Live Hotkey Probe Map -->
        <div style="margin-bottom:11px;">
          <div style="font-size:11px;font-weight:700;text-transform:uppercase;letter-spacing:0.04em;color:var(--text-sky);margin-bottom:6px;">
            Live Global Hotkey Probe Map (Win32 RegisterHotKey)
          </div>
          <div style="display:flex;flex-wrap:wrap;gap:5px;">
            <span
              v-for="p in inspectData.probeMap"
              :key="p.hotkey"
              class="gsp-probe-pill"
              :class="'is-' + p.status"
              :title="p.status === 'ucc' ? `Owned by UCC: ${p.owner}` : (p.status === 'occupied' ? `Occupied by another Windows app (err=${p.errorCode})` : 'Available to bind!')"
            >
              <strong>{{ p.hotkey }}</strong>
              <span style="opacity:0.8;">{{ p.status === 'ucc' ? 'UCC' : (p.status === 'occupied' ? '1409' : 'Free') }}</span>
            </span>
          </div>
        </div>

        <div style="display:grid;grid-template-columns:repeat(auto-fit, minmax(290px, 1fr));gap:10px;">
          <!-- 2. Detected Local App Shortcuts -->
          <div class="gsp-subbox">
            <div style="font-size:11px;font-weight:700;text-transform:uppercase;letter-spacing:0.04em;color:var(--text-teal);margin-bottom:6px;">
              Detected Local Config &amp; .lnk Shortcuts ({{ (inspectData.discoveredConfigs || []).length }})
            </div>
            <div v-if="(inspectData.discoveredConfigs || []).length" style="display:flex;flex-direction:column;gap:4px;max-height:170px;overflow-y:auto;">
              <div v-for="(c, idx) in inspectData.discoveredConfigs" :key="idx" style="display:flex;justify-content:space-between;gap:8px;font-size:11.5px;border-bottom:1px solid var(--border-subtle);padding:3px 0;">
                <span style="color:var(--text-main);"><strong>{{ c.app }}</strong>: {{ c.action }}</span>
                <code class="gsp-keycap" style="font-size:10.5px;">{{ c.hotkey }}</code>
              </div>
            </div>
            <div v-else style="font-size:11.5px;color:var(--text-muted);">
              No configured hotkeys found in Desktop/Start Menu <code>.lnk</code> files, <code>Everything.ini</code>, PowerToys, ShareX, or AutoHotkey.
            </div>
          </div>

          <!-- 3. Running Shortcut-Capable Background Apps -->
          <div class="gsp-subbox">
            <div style="font-size:11px;font-weight:700;text-transform:uppercase;letter-spacing:0.04em;color:var(--text-indigo);margin-bottom:6px;">
              Running Hotkey-Capable Apps ({{ (inspectData.runningApps || []).length }})
            </div>
            <div v-if="(inspectData.runningApps || []).length" style="display:flex;flex-direction:column;gap:4px;max-height:170px;overflow-y:auto;">
              <div v-for="a in inspectData.runningApps" :key="a.app" style="display:flex;justify-content:space-between;gap:8px;font-size:11.5px;border-bottom:1px solid var(--border-subtle);padding:3px 0;">
                <span style="color:var(--text-main);"><strong>{{ a.app }}</strong> <span v-if="a.count > 1" style="color:var(--text-dim);">({{ a.count }})</span></span>
                <span style="color:var(--text-muted);font-size:10.8px;">{{ a.tip }}</span>
              </div>
            </div>
            <div v-else style="font-size:11.5px;color:var(--text-muted);">
              No known shortcut-holding background apps detected right now.
            </div>
          </div>
        </div>
      </template>
    </div>

    <!-- CONTROLLER CHORD CUSTOMIZER (UNIFIED WITH KEYBOARD SHORTCUTS) -->
    <div v-if="watchersFullCfg?.controller" class="card accent-pink" style="margin-top:12px;">
      <div class="card-title" style="flex-wrap:wrap;gap:8px;">
        <span>Global Controller Chords &amp; Hold-Timing Customizer (XInput / DualSense)</span>
        <div class="btn-row" style="flex-wrap:wrap;">
          <button class="btn btn-sm btn-teal" :disabled="savingChords" @click="setAllControllerChords(true)">Enable All Chords</button>
          <button class="btn btn-sm btn-indigo" :disabled="savingChords" @click="setAllControllerChords(false)">Disable All</button>
          <button class="btn btn-sm btn-amber" :disabled="savingChords" @click="resetControllerChords">Reset Chords</button>
          <label style="font-size:11.5px;display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
            <input type="checkbox" v-model="watchersFullCfg.controller.enabled" />
            Controller Chord Engine Enabled
          </label>
          <button class="btn btn-sm btn-emerald" :disabled="savingChords" @click="saveControllerChords">
            {{ savingChords ? 'Saving…' : 'Save Controller Chords' }}
          </button>
        </div>
      </div>
      <div class="grid-2" style="gap:10px;margin-top:8px;">
        <div class="gsp-subbox">
          <label style="display:flex;justify-content:space-between;align-items:center;font-size:12px;font-weight:700;">
            <span>Guide / PS Button → Toggle Desk ↔ TV Display</span>
            <input type="checkbox" v-model="watchersFullCfg.controller.tvToggleEnabled" />
          </label>
          <div style="font-size:11px;color:var(--text-muted);margin-top:4px;display:flex;align-items:center;gap:8px;">
            <span>Hold Duration (sec):</span>
            <input type="number" step="0.25" min="0.5" max="5" class="input" v-model.number="watchersFullCfg.controller.tvToggleHoldSeconds" style="width:72px;padding:3px 6px;" />
          </div>
        </div>
        <div class="gsp-subbox">
          <label style="display:flex;justify-content:space-between;align-items:center;font-size:12px;font-weight:700;">
            <span>{{ watchersFullCfg.controller.mouseChord || 'Back+L3' }} → Toggle Couch Mouse Mode</span>
            <input type="checkbox" v-model="watchersFullCfg.controller.mouseModeEnabled" />
          </label>
          <div style="font-size:11px;color:var(--text-muted);margin-top:4px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <span>Chord:</span>
            <select class="select" v-model="watchersFullCfg.controller.mouseChord" style="width:108px;padding:2px 6px;font-size:11px;">
              <option value="Back+L3">Back+L3</option>
              <option value="Start+L3">Start+L3</option>
              <option value="Back+R3">Back+R3</option>
              <option value="Start+R3">Start+R3</option>
              <option value="Disabled">Disabled</option>
            </select>
            <span>Hold (ms):</span>
            <input type="number" step="50" min="150" max="2000" class="input" v-model.number="watchersFullCfg.controller.mouseHoldMs" style="width:72px;padding:3px 6px;" />
          </div>
        </div>
        <div class="gsp-subbox">
          <label style="display:flex;justify-content:space-between;align-items:center;font-size:12px;font-weight:700;">
            <span>LB + RB + Back → AI Voice Copilot Mic</span>
            <input type="checkbox" v-model="watchersFullCfg.controller.voiceChordEnabled" />
          </label>
          <div style="font-size:11px;color:var(--text-muted);margin-top:4px;display:flex;align-items:center;gap:8px;">
            <span>Hold (ms):</span>
            <input type="number" step="50" min="150" max="2000" class="input" v-model.number="watchersFullCfg.controller.voiceChordHoldMs" style="width:76px;padding:3px 6px;" />
          </div>
        </div>
        <div class="gsp-subbox">
          <label style="display:flex;justify-content:space-between;align-items:center;font-size:12px;font-weight:700;">
            <span>Back + RB → Save Instant Replay / Bookmark</span>
            <input type="checkbox" v-model="watchersFullCfg.controller.replayChordEnabled" />
          </label>
          <div style="font-size:11px;color:var(--text-muted);margin-top:4px;display:flex;align-items:center;gap:8px;">
            <span>Hold (ms):</span>
            <input type="number" step="50" min="150" max="2000" class="input" v-model.number="watchersFullCfg.controller.replayHoldMs" style="width:76px;padding:3px 6px;" />
          </div>
        </div>
        <div class="gsp-subbox">
          <label style="display:flex;justify-content:space-between;align-items:center;font-size:12px;font-weight:700;">
            <span>Back + Start + LB + RB → Polite Close (Alt+F4)</span>
            <input type="checkbox" v-model="watchersFullCfg.controller.altF4ChordEnabled" />
          </label>
          <div style="font-size:11px;color:var(--text-muted);margin-top:4px;display:flex;align-items:center;gap:8px;">
            <span>Hold Duration (sec):</span>
            <input type="number" step="0.25" min="0.5" max="5" class="input" v-model.number="watchersFullCfg.controller.altF4HoldSeconds" style="width:72px;padding:3px 6px;" />
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.gsp-keycap {
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
  border-radius: 6px;
  padding: 2px 8px;
  font-size: 11.5px;
  font-weight: 700;
  color: var(--text-main);
  white-space: nowrap;
}
.gsp-probe-pill {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  padding: 2px 8px;
  border-radius: 999px;
  font-size: 11px;
  border: 1px solid var(--border);
  background: var(--bg-card);
  color: var(--text-muted);
}
.gsp-probe-pill.is-free { border-color: var(--emerald); background: var(--emerald-dim); color: var(--text-emerald); }
.gsp-probe-pill.is-ucc { border-color: var(--sky); background: var(--sky-dim); color: var(--text-sky); }
.gsp-probe-pill.is-occupied { border-color: var(--crimson); background: var(--crimson-dim); color: var(--text-crimson); }
.gsp-subbox {
  background: var(--surface-row);
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-sm);
  padding: 8px 10px;
}
</style>
