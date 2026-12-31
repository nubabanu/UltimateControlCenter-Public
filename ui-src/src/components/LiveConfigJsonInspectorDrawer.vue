<script setup>
import { ref, computed, watch } from 'vue';
import { api, notify, loadCustomization, loadDashboard } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  open: { type: Boolean, default: false },
  initialConfigId: { type: String, default: 'pc-profile' }
});

const emit = defineEmits(['close', 'saved']);

const configs = ref([]);
const filterText = ref('');
const jsonSearch = ref('');
const selectedId = ref('pc-profile');
const activeDoc = ref(null);
const editorText = ref('');
const redactPreview = ref(false);
const validation = ref({ valid: true, errors: [], warnings: [] });
const busy = ref(false);

const filteredConfigs = computed(() => {
  const q = filterText.value.trim().toLowerCase();
  if (!q) return configs.value;
  return configs.value.filter(c =>
    `${c.fileName} ${c.category} ${c.description}`.toLowerCase().includes(q)
  );
});

const jsonMatchCount = computed(() => {
  const q = jsonSearch.value.trim().toLowerCase();
  if (!q || !editorText.value) return 0;
  return editorText.value.toLowerCase().split(q).length - 1;
});

watch(() => props.open, async (isOpen) => {
  if (!isOpen) return;
  selectedId.value = props.initialConfigId || 'pc-profile';
  await loadConfigList();
  await selectConfig(selectedId.value);
}, { immediate: true });

async function loadConfigList() {
  try {
    const r = await api('/api/system-control/configs');
    if (r?.ok) configs.value = r.items || [];
  } catch {}
}

async function selectConfig(id) {
  selectedId.value = id;
  busy.value = true;
  try {
    const r = await api(`/api/system-control/configs/read?id=${encodeURIComponent(id)}&redact=${redactPreview.value ? '1' : '0'}`);
    if (r?.ok) {
      activeDoc.value = r;
      editorText.value = r.content || '{}';
      validation.value = r.validation || { valid: true, errors: [], warnings: [] };
    }
  } catch (err) {
    notify(`Failed to read config: ${err?.message || err}`, true);
  } finally {
    busy.value = false;
  }
}

async function runValidateAndFormat(applyPretty = false) {
  const r = await api('/api/system-control/configs/validate', {
    id: selectedId.value,
    content: editorText.value
  });
  if (r?.ok) {
    validation.value = r;
    if (applyPretty && r.valid && r.formatted) {
      editorText.value = r.formatted;
      notify('Validated & pretty-formatted JSON!');
    }
  }
}

async function copyJsonText() {
  try {
    await navigator.clipboard.writeText(editorText.value);
    notify(`Copied ${activeDoc.value?.fileName || selectedId.value} JSON to clipboard.`);
  } catch {}
}

async function saveEditedConfig() {
  if (redactPreview.value) {
    notify('Turn OFF Redact Secrets Mode before saving so masked [REDACTED] placeholders do not overwrite your keys.', true);
    return;
  }
  await runValidateAndFormat(false);
  if (!validation.value?.valid) {
    notify('Cannot save invalid JSON — check the validation error banner below.', true);
    return;
  }
  if (!(await askConfirm(`Atomically save changes to '${activeDoc.value?.fileName}'?\n\nA timestamped Checkpoint + .bak backup will be created automatically first.`, `Save ${activeDoc.value?.fileName}`))) return;

  busy.value = true;
  try {
    const r = await api('/api/system-control/configs/save', {
      id: selectedId.value,
      content: editorText.value
    });
    if (r?.ok) {
      if (r.formatted) editorText.value = r.formatted;
      notify(r.message || 'Saved configuration JSON!');
      await Promise.all([loadConfigList(), loadCustomization(), loadDashboard(true)]);
      emit('saved', r);
    } else {
      if (r?.validation) validation.value = r.validation;
      notify(r?.message || 'Save failed.', true);
    }
  } finally {
    busy.value = false;
  }
}
</script>

<template>
  <Teleport to="body">
    <div v-if="props.open" class="modal-backdrop" style="z-index:2650;" @click.self="emit('close')">
      <div class="card accent-indigo" style="width:min(1160px,96vw);height:min(88vh,860px);display:flex;flex-direction:column;overflow:hidden;margin:0;">
        <div class="card-title" style="flex-shrink:0;">
          <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
            <BreezeIcon name="edit" :size="16" />
            <span>Power-User Live Config JSON Inspector &amp; Schema Validator</span>
            <span class="badge" :class="validation.valid ? 'badge-emerald' : 'badge-rose'">
              {{ validation.valid ? 'Schema & Syntax Valid ✓' : 'Invalid JSON Syntax' }}
            </span>
          </div>
          <div class="btn-row">
            <label style="font-size:11.8px;display:inline-flex;align-items:center;gap:5px;cursor:pointer;">
              <input type="checkbox" v-model="redactPreview" @change="selectConfig(selectedId)" />
              Redact Secrets View
            </label>
            <button class="btn btn-sm btn-cyan" :disabled="busy" @click="runValidateAndFormat(true)">
              <BreezeIcon name="check-circle" :size="12" /> Validate &amp; Format
            </button>
            <button class="btn btn-sm btn-teal" @click="copyJsonText">
              <BreezeIcon name="copy" :size="12" /> Copy JSON
            </button>
            <button class="btn btn-sm btn-emerald" :disabled="busy || redactPreview" @click="saveEditedConfig">
              <BreezeIcon name="save" :size="12" /> Atomic Save (+Auto-Checkpoint)
            </button>
            <button class="btn btn-sm btn-rose" @click="emit('close')">
              <BreezeIcon name="x" :size="12" /> Close
            </button>
          </div>
        </div>

        <div style="display:grid;grid-template-columns:280px 1fr;gap:12px;flex:1;min-height:0;">
          <!-- Left Sidebar: Whitelisted Config Files -->
          <div style="display:flex;flex-direction:column;gap:7px;min-height:0;border-right:1px solid var(--border);padding-right:10px;">
            <input
              v-model="filterText"
              class="input"
              placeholder="Filter 21 config files…"
            />
            <div style="overflow-y:auto;flex:1;display:flex;flex-direction:column;gap:5px;">
              <button
                v-for="cfg in filteredConfigs"
                :key="cfg.id"
                type="button"
                class="cfg-nav-item"
                :class="{ active: selectedId === cfg.id }"
                @click="selectConfig(cfg.id)"
              >
                <div style="display:flex;justify-content:space-between;align-items:center;gap:4px;">
                  <strong style="font-size:12px;">{{ cfg.fileName }}</strong>
                  <span class="badge" :class="cfg.exists ? 'badge-emerald' : 'badge-cyan'" style="font-size:10px;">
                    {{ cfg.exists ? `${cfg.sizeKb} KB` : 'Default' }}
                  </span>
                </div>
                <div style="font-size:10.8px;color:var(--text-muted);margin-top:2px;">{{ cfg.category }}</div>
              </button>
            </div>
          </div>

          <!-- Right Pane: Schema Metadata + Live JSON Editor -->
          <div style="display:flex;flex-direction:column;gap:8px;min-height:0;">
            <div v-if="activeDoc" style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;padding:7px 10px;background:var(--surface-subtle);border:1px solid var(--border);border-radius:8px;">
              <div>
                <strong style="font-size:13px;">{{ activeDoc.fileName }}</strong>
                <span style="font-size:11.5px;color:var(--text-muted);margin-left:8px;">{{ activeDoc.description }}</span>
              </div>
              <div style="display:flex;align-items:center;gap:6px;">
                <input
                  v-model="jsonSearch"
                  class="input"
                  style="width:185px;padding:3px 8px;font-size:11.5px;"
                  placeholder="Find text in JSON…"
                />
                <span v-if="jsonSearch" class="badge badge-cyan">{{ jsonMatchCount }} match{{ jsonMatchCount === 1 ? '' : 'es' }}</span>
              </div>
            </div>

            <div v-if="(validation.errors || []).length" style="padding:8px 10px;border-radius:8px;background:rgba(244,63,94,0.14);border:1px solid #f43f5e;font-size:12px;color:#fda4af;">
              <div v-for="(err, idx) in validation.errors" :key="idx"><strong>Error:</strong> {{ err }}</div>
            </div>
            <div v-if="(validation.warnings || []).length" style="padding:7px 10px;border-radius:8px;background:rgba(245,158,11,0.14);border:1px solid #f59e0b;font-size:11.8px;color:#fcd34d;">
              <div v-for="(w, idx) in validation.warnings" :key="idx"><strong>Schema Hint:</strong> {{ w }}</div>
            </div>

            <textarea
              v-model="editorText"
              class="input"
              style="flex:1;min-height:0;resize:none;font-family:Consolas,monospace;font-size:12px;line-height:1.45;"
              spellcheck="false"
              @blur="runValidateAndFormat(false)"
            ></textarea>
          </div>
        </div>
      </div>
    </div>
  </Teleport>
</template>

<style scoped>
.cfg-nav-item {
  text-align: left;
  padding: 8px 9px;
  border-radius: 8px;
  background: var(--surface-subtle);
  border: 1px solid var(--border-subtle);
  color: var(--text-main);
  cursor: pointer;
}
.cfg-nav-item:hover {
  border-color: var(--accent);
}
.cfg-nav-item.active {
  background: var(--surface-row);
  border-color: var(--accent);
}
</style>
