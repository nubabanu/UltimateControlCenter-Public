<script setup>
import { ref, watch, computed } from 'vue';
import { api, notify, loadCustomization, loadOccasions, loadDashboard } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  open: { type: Boolean, default: false },
  initialMode: { type: String, default: 'checkpoints' }, // checkpoints | diff
  initialDiffKind: { type: String, default: 'friendpack' }, // friendpack | blueprint | checkpoint
  initialPayloadText: { type: String, default: '' },
  initialCheckpointId: { type: String, default: '' }
});

const emit = defineEmits(['close', 'applied']);

const mode = ref('checkpoints');
const checkpoints = ref([]);
const loading = ref(false);
const busy = ref(false);
const newLabel = ref('');

const diffKind = ref('friendpack');
const diffInputText = ref('');
const diffCheckpointId = ref('');
const diffReport = ref(null);
const selectedSectionIds = ref([]);

watch(() => props.open, async (isOpen) => {
  if (!isOpen) return;
  mode.value = props.initialMode || 'checkpoints';
  diffKind.value = props.initialDiffKind || 'friendpack';
  diffInputText.value = props.initialPayloadText || '';
  diffCheckpointId.value = props.initialCheckpointId || '';
  diffReport.value = null;
  await loadCheckpointsList();
  if (mode.value === 'diff' && (diffInputText.value.trim() || diffCheckpointId.value)) {
    await runDiffPreview();
  }
}, { immediate: true });

async function loadCheckpointsList() {
  loading.value = true;
  try {
    const r = await api('/api/system-control/checkpoints');
    if (r?.ok) checkpoints.value = r.items || [];
  } catch (err) {
    notify(`Could not load checkpoints: ${err?.message || err}`, true);
  } finally {
    loading.value = false;
  }
}

async function createManualCheckpoint() {
  busy.value = true;
  try {
    const r = await api('/api/system-control/checkpoints/create', {
      label: newLabel.value.trim() || 'Manual Configuration Checkpoint'
    });
    if (r?.ok) {
      newLabel.value = '';
      notify(r.message || 'Created configuration checkpoint!');
      await loadCheckpointsList();
      emit('applied');
    } else {
      notify(r?.message || 'Failed to create checkpoint.', true);
    }
  } finally {
    busy.value = false;
  }
}

async function deleteCkpt(ckpt) {
  if (!(await askConfirm(`Delete configuration checkpoint '${ckpt.label}' (${ckpt.id})?`, 'Delete Checkpoint'))) return;
  busy.value = true;
  try {
    const r = await api('/api/system-control/checkpoints/delete', { id: ckpt.id });
    notify(r?.message || 'Deleted checkpoint.', !r?.ok);
    await loadCheckpointsList();
  } finally {
    busy.value = false;
  }
}

async function openCheckpointDiff(ckpt) {
  mode.value = 'diff';
  diffKind.value = 'checkpoint';
  diffCheckpointId.value = ckpt.id;
  await runDiffPreview();
}

async function quickRestoreFullCheckpoint(ckpt) {
  if (!(await askConfirm(`Restore all ${ckpt.fileCount} config file(s) from '${ckpt.label}'?\n\nAn automatic safety checkpoint of your current settings will be saved first.`, 'Restore Checkpoint'))) return;
  busy.value = true;
  try {
    const r = await api('/api/system-control/checkpoints/restore', { id: ckpt.id });
    notify(r?.message || 'Restored checkpoint!', !r?.ok);
    if (r?.ok) {
      await Promise.all([loadCustomization(), loadOccasions(), loadDashboard(true), loadCheckpointsList()]);
      emit('applied');
    }
  } finally {
    busy.value = false;
  }
}

function onLoadLocalJsonFile(ev) {
  const file = ev.target?.files?.[0];
  if (!file) return;
  const reader = new FileReader();
  reader.onload = async () => {
    diffInputText.value = String(reader.result || '');
    if (file.name.includes('blueprint')) diffKind.value = 'blueprint';
    else if (file.name.includes('friendpack')) diffKind.value = 'friendpack';
    await runDiffPreview();
  };
  reader.readAsText(file);
  ev.target.value = '';
}

async function runDiffPreview() {
  busy.value = true;
  diffReport.value = null;
  try {
    const payload = { kind: diffKind.value };
    if (diffKind.value === 'checkpoint') payload.checkpointId = diffCheckpointId.value;
    else if (diffKind.value === 'blueprint') payload.blueprintJson = diffInputText.value;
    else payload.packJson = diffInputText.value;

    const r = await api('/api/system-control/diff/preview', payload);
    if (r?.ok) {
      diffReport.value = r;
      selectedSectionIds.value = (r.sections || [])
        .filter(s => s.recommended || s.changeType !== 'unchanged')
        .map(s => s.sectionId);
      if (!selectedSectionIds.value.length && (r.sections || []).length) {
        selectedSectionIds.value = r.sections.map(s => s.sectionId);
      }
    } else {
      notify(r?.message || 'Could not compute diff preview.', true);
    }
  } catch (err) {
    notify(`Diff preview error: ${err?.message || err}`, true);
  } finally {
    busy.value = false;
  }
}

function toggleSectionSelection(id) {
  const idx = selectedSectionIds.value.indexOf(id);
  if (idx >= 0) selectedSectionIds.value.splice(idx, 1);
  else selectedSectionIds.value.push(id);
}

const canApplyDiff = computed(() =>
  diffReport.value?.ok && selectedSectionIds.value.length > 0 && !busy.value
);

async function applySelectedDiffSections() {
  if (!canApplyDiff.value) return;
  busy.value = true;
  try {
    const payload = {
      kind: diffKind.value,
      selectedSections: selectedSectionIds.value
    };
    if (diffKind.value === 'checkpoint') payload.checkpointId = diffCheckpointId.value;
    else if (diffKind.value === 'blueprint') payload.blueprintJson = diffInputText.value;
    else payload.packJson = diffInputText.value;

    const r = await api('/api/system-control/diff/apply', payload);
    notify(r?.message || 'Applied selected configuration sections!', !r?.ok);
    if (r?.ok) {
      await Promise.all([loadCustomization(), loadOccasions(), loadDashboard(true), loadCheckpointsList()]);
      emit('applied', r);
      mode.value = 'checkpoints';
    }
  } finally {
    busy.value = false;
  }
}
</script>

<template>
  <Teleport to="body">
    <div v-if="props.open" class="modal-backdrop" style="z-index:2600;" @click.self="emit('close')">
      <div class="card accent-teal" style="width:min(1040px,95vw);max-height:88vh;display:flex;flex-direction:column;overflow:hidden;margin:0;">
        <div class="card-title" style="flex-shrink:0;">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="bookmark" :size="16" />
            <span>Configuration Checkpoints &amp; Visual Before &rarr; After Diff Vault</span>
            <span class="badge badge-teal">{{ checkpoints.length }} Checkpoints</span>
          </div>
          <div class="btn-row">
            <button class="btn btn-sm btn-teal" :class="mode === 'checkpoints' ? 'tab-active' : 'tab-idle'" @click="mode = 'checkpoints'">
              <BreezeIcon name="bookmark" :size="12" /> Saved Checkpoints ({{ checkpoints.length }})
            </button>
            <button class="btn btn-sm btn-purple" :class="mode === 'diff' ? 'tab-active' : 'tab-idle'" @click="mode = 'diff'">
              <BreezeIcon name="eye" :size="12" /> Visual Diff Import / Restore
            </button>
            <button class="btn btn-sm btn-rose" @click="emit('close')">
              <BreezeIcon name="x" :size="12" /> Close
            </button>
          </div>
        </div>

        <div style="overflow-y:auto;padding-right:4px;flex:1;">
          <!-- TAB 1: CHECKPOINTS VAULT -->
          <template v-if="mode === 'checkpoints'">
            <div class="explain-box" style="margin-bottom:12px;">
              <strong>Automatic Safety Net:</strong> UCC automatically snapshots all active JSON configuration files before any Friend Pack import, Rig Blueprint import, JSON Inspector edit, or Section Reset — and you can create manual checkpoints below anytime in &lt;25 ms.
            </div>

            <div style="display:flex;gap:8px;flex-wrap:wrap;margin-bottom:14px;">
              <input
                v-model="newLabel"
                class="input"
                style="flex:1;min-width:240px;"
                placeholder="Checkpoint label (e.g. Before Testing Esports Tweaks or Clean Couch Setup)…"
                @keyup.enter="createManualCheckpoint"
              />
              <button class="btn btn-emerald" :disabled="busy" @click="createManualCheckpoint">
                <BreezeIcon name="save" :size="13" /> Create 1-Click Checkpoint Now
              </button>
              <button class="btn btn-cyan" :disabled="loading" @click="loadCheckpointsList">
                <BreezeIcon name="refresh" :size="13" /> Refresh
              </button>
            </div>

            <div v-if="!checkpoints.length" style="padding:18px;text-align:center;color:var(--text-muted);font-size:12.5px;">
              No configuration checkpoints saved yet — click <strong>Create 1-Click Checkpoint Now</strong> above to snapshot all active settings.
            </div>

            <div v-else style="display:flex;flex-direction:column;gap:8px;">
              <div
                v-for="ck in checkpoints"
                :key="ck.id"
                style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;padding:10px 12px;background:var(--surface-subtle);border:1px solid var(--border);border-radius:9px;"
              >
                <div style="min-width:220px;flex:1;">
                  <div style="display:flex;align-items:center;gap:7px;flex-wrap:wrap;">
                    <strong style="font-size:13px;color:var(--text-main);">{{ ck.label }}</strong>
                    <span class="badge badge-cyan">{{ ck.reason }}</span>
                    <span class="badge badge-indigo">v{{ ck.appVersion }}</span>
                    <span class="badge badge-emerald">{{ ck.fileCount }} configs • {{ ck.sizeKb }} KB</span>
                  </div>
                  <div style="font-size:11.2px;color:var(--text-muted);margin-top:3px;">
                    ID: <code>{{ ck.id }}</code> • Saved: {{ ck.createdAtIso ? new Date(ck.createdAtIso).toLocaleString() : '' }}
                  </div>
                </div>
                <div class="btn-row">
                  <button class="btn btn-sm btn-purple" :disabled="busy" @click="openCheckpointDiff(ck)">
                    <BreezeIcon name="eye" :size="12" /> Diff &amp; Selective Restore
                  </button>
                  <button class="btn btn-sm btn-emerald" :disabled="busy" @click="quickRestoreFullCheckpoint(ck)">
                    <BreezeIcon name="undo" :size="12" /> 1-Click Full Restore
                  </button>
                  <button class="btn btn-sm btn-rose" :disabled="busy" @click="deleteCkpt(ck)">
                    <BreezeIcon name="trash" :size="12" />
                  </button>
                </div>
              </div>
            </div>
          </template>

          <!-- TAB 2: VISUAL BEFORE -> AFTER DIFF PREVIEW -->
          <template v-else>
            <div style="display:flex;gap:8px;flex-wrap:wrap;align-items:center;margin-bottom:10px;">
              <select v-model="diffKind" class="select" style="max-width:240px;" @change="diffReport = null">
                <option value="friendpack">Friend Pack (.ucc-friendpack.json)</option>
                <option value="blueprint">Rig Blueprint (.ucc-blueprint.json)</option>
                <option value="checkpoint">Saved Configuration Checkpoint</option>
              </select>

              <template v-if="diffKind === 'checkpoint'">
                <select v-model="diffCheckpointId" class="select" style="flex:1;min-width:240px;">
                  <option value="">Select a saved checkpoint…</option>
                  <option v-for="ck in checkpoints" :key="ck.id" :value="ck.id">
                    {{ ck.label }} ({{ ck.id }} • {{ ck.fileCount }} configs)
                  </option>
                </select>
              </template>
              <template v-else>
                <label class="btn btn-sm btn-cyan" style="cursor:pointer;">
                  <BreezeIcon name="folder" :size="12" /> Load .JSON File
                  <input type="file" accept=".json" style="display:none;" @change="onLoadLocalJsonFile" />
                </label>
              </template>

              <button class="btn btn-sm btn-purple" :disabled="busy" @click="runDiffPreview">
                <BreezeIcon name="search" :size="12" /> {{ busy ? 'Computing Diff…' : 'Compute Before -> After Diff' }}
              </button>
            </div>

            <textarea
              v-if="diffKind !== 'checkpoint'"
              v-model="diffInputText"
              class="input"
              rows="4"
              style="font-family:monospace;font-size:11.3px;margin-bottom:10px;"
              :placeholder="diffKind === 'blueprint' ? 'Paste .ucc-blueprint.json content here or click Load .JSON File…' : 'Paste .ucc-friendpack.json content here or click Load .JSON File…'"
            ></textarea>

            <div v-if="diffReport?.ok" style="display:flex;flex-direction:column;gap:10px;">
              <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;padding:9px 12px;background:var(--surface-row);border:1px solid var(--border);border-radius:8px;">
                <div>
                  <strong>{{ diffReport.sourceTitle }}</strong>
                  <span style="font-size:12px;color:var(--text-muted);margin-left:8px;">
                    {{ diffReport.changedSectionsCount }} of {{ diffReport.totalSectionsCount }} section(s) have changes • {{ selectedSectionIds.length }} selected
                  </span>
                </div>
                <div class="btn-row">
                  <button class="btn btn-sm btn-cyan" @click="selectedSectionIds = (diffReport.sections || []).map(s => s.sectionId)">Select All</button>
                  <button class="btn btn-sm btn-amber" @click="selectedSectionIds = []">Select None</button>
                  <button class="btn btn-sm btn-emerald" :disabled="!canApplyDiff" @click="applySelectedDiffSections">
                    <BreezeIcon name="check" :size="12" /> Apply Selected ({{ selectedSectionIds.length }}) + Auto-Checkpoint
                  </button>
                </div>
              </div>

              <div
                v-for="sec in diffReport.sections"
                :key="sec.sectionId"
                style="padding:10px 12px;background:var(--surface-subtle);border:1px solid var(--border);border-radius:9px;"
              >
                <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px;">
                  <label style="display:flex;align-items:center;gap:8px;cursor:pointer;font-weight:600;font-size:12.8px;">
                    <input
                      type="checkbox"
                      :checked="selectedSectionIds.includes(sec.sectionId)"
                      @change="toggleSectionSelection(sec.sectionId)"
                    />
                    <span>{{ sec.title }}</span>
                  </label>
                  <div style="display:flex;gap:6px;align-items:center;">
                    <span
                      class="badge"
                      :class="sec.changeType === 'unchanged' ? 'badge-cyan' : (sec.changeType === 'added' ? 'badge-emerald' : 'badge-amber')"
                    >
                      {{ sec.changeType.toUpperCase() }} ({{ sec.changedKeysCount }} change{{ sec.changedKeysCount === 1 ? '' : 's' }})
                    </span>
                  </div>
                </div>
                <div style="font-size:11.4px;color:var(--text-muted);margin-bottom:6px;">{{ sec.description }}</div>

                <div v-if="(sec.fieldDiffs || []).length" style="max-height:150px;overflow-y:auto;margin-bottom:6px;border:1px solid var(--border-subtle);border-radius:7px;padding:6px 8px;background:var(--surface-card);font-family:monospace;font-size:11px;">
                  <div v-for="(fd, idx) in sec.fieldDiffs" :key="idx" style="padding:2px 0;border-bottom:1px dashed var(--border-subtle);">
                    <strong style="color:var(--accent);">{{ fd.path }}</strong>:
                    <span style="color:#f87171;">{{ fd.before }}</span>
                    <span> &rarr; </span>
                    <span style="color:#34d399;">{{ fd.after }}</span>
                  </div>
                </div>
              </div>
            </div>
          </template>
        </div>
      </div>
    </div>
  </Teleport>
</template>
