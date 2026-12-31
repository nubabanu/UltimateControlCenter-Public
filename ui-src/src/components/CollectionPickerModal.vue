<script setup>
import { ref, computed, watch } from 'vue';
import {
  store, api, notify, loadCollections, getItemLabels
} from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const COLORS = [
  { id: 'indigo', label: 'Indigo', var: 'var(--indigo)' },
  { id: 'emerald', label: 'Emerald', var: 'var(--emerald)' },
  { id: 'gold', label: 'Gold', var: 'var(--gold)' },
  { id: 'pink', label: 'Pink', var: 'var(--pink)' },
  { id: 'purple', label: 'Violet', var: 'var(--violet)' },
  { id: 'teal', label: 'Teal', var: 'var(--teal)' },
  { id: 'copper', label: 'Copper', var: 'var(--copper)' },
  { id: 'lime', label: 'Lime', var: 'var(--lime)' },
  { id: 'cyan', label: 'Sky', var: 'var(--sky)' },
  { id: 'amber', label: 'Amber', var: 'var(--amber)' },
  { id: 'rose', label: 'Crimson', var: 'var(--crimson)' }
];

const newColName = ref('');
const newColColor = ref('indigo');
const newColDesc = ref('');
const newLabel = ref('');
const busy = ref(false);

const item = computed(() => store.collectionModal.item);
const domain = computed(() => store.collectionModal.domain || 'music');

const relevantCollections = computed(() => {
  const all = store.collectionsData?.collections || [];
  return all.filter(c => c.domain === domain.value || c.domain === 'mixed');
});

const otherCollections = computed(() => {
  const all = store.collectionsData?.collections || [];
  return all.filter(c => c.domain !== domain.value && c.domain !== 'mixed');
});

const currentLabels = computed(() => {
  if (!item.value) return [];
  return getItemLabels(domain.value, item.value.itemId);
});

const allLabels = computed(() => store.collectionsData?.labels || []);

watch(() => store.collectionModal.open, async (open) => {
  if (open) {
    newColName.value = '';
    newColDesc.value = '';
    newLabel.value = '';
    newColColor.value = domain.value === 'music' ? 'indigo'
      : domain.value === 'game' ? 'emerald'
      : domain.value === 'film' ? 'gold'
      : domain.value === 'tv' ? 'indigo'
      : 'pink';
    if (!store.collectionsData?.collections?.length && !store.collectionsData?.labels?.length) {
      await loadCollections();
    }
  }
});

function isInCollection(col) {
  const selected = item.value;
  if (!selected) return false;
  return (col.items || []).some(x => x.domain === domain.value && (
    selected.experienceKey && x.experienceKey
      ? x.experienceKey === selected.experienceKey
      : x.itemId === String(selected.itemId)
  ));
}

function itemRequest(selected) {
  return {
    domain: domain.value,
    itemId: String(selected.itemId),
    experienceKey: selected.experienceKey || '',
    title: selected.title || '',
    subtitle: selected.subtitle || '',
    coverUrl: selected.coverUrl || '',
    source: selected.source || domain.value,
    queryOrPath: selected.queryOrPath || '',
    trackIndex: selected.trackIndex ?? -1,
    durationSec: selected.durationSec ?? 0
  };
}

async function toggleCollection(col) {
  if (!item.value || busy.value) return;
  busy.value = true;
  try {
    const r = await api('/api/collections/item', {
      ...itemRequest(item.value),
      collectionId: col.id,
      action: isInCollection(col) ? 'remove' : 'add'
    });
    notify(r.message, !r.ok);
    await loadCollections();
  } catch (err) {
    notify(err?.message || 'Collection update failed.', true);
  } finally {
    busy.value = false;
  }
}

async function createAndAddCollection() {
  const name = newColName.value.trim();
  const selected = item.value;
  if (!name || !selected || busy.value) return;
  const entry = itemRequest(selected);
  busy.value = true;
  try {
    const cr = await api('/api/collections/save', {
      name,
      domain: entry.domain,
      color: newColColor.value,
      description: newColDesc.value.trim(),
      coverUrl: entry.coverUrl
    });
    if (!cr?.ok || !cr.collection?.id) {
      notify(cr?.message || 'Could not create collection.', true);
      return;
    }
    const added = await api('/api/collections/item', {
      ...entry, collectionId: cr.collection.id, action: 'add'
    }).catch(err => ({ ok: false, message: err?.message }));
    if (added?.ok) notify(`Created '${name}' and added '${entry.title}'.`);
    else notify(`Created '${name}', but could not add '${entry.title}'. ${added?.message || 'Try adding it again.'}`, true);
    if (item.value === selected && newColName.value.trim() === name) {
      newColName.value = '';
      newColDesc.value = '';
    }
    await loadCollections();
  } catch (err) {
    notify(err?.message || 'Could not create collection.', true);
  } finally {
    busy.value = false;
  }
}

async function toggleLabel(lbl) {
  if (!item.value) return;
  const has = currentLabels.value.some(x => x.toLowerCase() === lbl.toLowerCase());
  const r = await api('/api/collections/label', {
    domain: domain.value,
    itemId: String(item.value.itemId),
    label: lbl,
    action: has ? 'remove' : 'add'
  });
  if (r?.ok) {
    notify(r.message);
    await loadCollections();
  }
}

async function addCustomLabel() {
  const lbl = newLabel.value.trim();
  if (!lbl || !item.value) return;
  const r = await api('/api/collections/label', {
    domain: domain.value,
    itemId: String(item.value.itemId),
    label: lbl,
    action: 'add'
  });
  if (r?.ok) {
    newLabel.value = '';
    notify(r.message);
    await loadCollections();
  }
}
</script>

<template>
  <div v-if="store.collectionModal.open && item" class="modal-backdrop" @click.self="store.collectionModal.open = false" style="z-index:1150;">
    <div class="modal-box" style="max-width:600px;">
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;gap:10px;">
        <div style="min-width:0;">
          <h3 style="font-size:15.5px;font-weight:800;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
            Add to Album / Collection &amp; Labels
          </h3>
          <div style="font-size:11.5px;color:var(--text-muted);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
            <span class="badge badge-indigo" style="margin-right:5px;text-transform:uppercase;">{{ domain }}</span>
            {{ item.title }} <span v-if="item.subtitle">• {{ item.subtitle }}</span>
          </div>
        </div>
        <button class="btn btn-sm btn-rose" @click="store.collectionModal.open = false" title="Close"><BreezeIcon name="x" :size="14" /></button>
      </div>

      <!-- Existing Collections -->
      <div style="margin-bottom:12px;">
        <div style="font-size:11px;font-weight:700;color:var(--text-muted);text-transform:uppercase;letter-spacing:0.5px;margin-bottom:6px;">
          Collections &amp; Custom Albums (click to toggle)
        </div>
        <div v-if="relevantCollections.length || otherCollections.length" style="display:flex;flex-direction:column;gap:5px;max-height:190px;overflow-y:auto;">
          <button
            v-for="c in [...relevantCollections, ...otherCollections]"
            :key="c.id"
            class="setting-row"
            style="width:100%;text-align:left;background:var(--surface-row);border:1px solid var(--border);border-radius:6px;padding:7px 10px;cursor:pointer;"
            :style="isInCollection(c) ? `border-color:var(--${c.color || 'indigo'});background:var(--surface-subtle);` : ''"
            :disabled="busy"
            @click="toggleCollection(c)"
          >
            <div style="display:flex;align-items:center;gap:8px;min-width:0;">
              <span :style="{ width:'10px', height:'10px', borderRadius:'50%', background:`var(--${c.color || 'indigo'})`, flexShrink:0 }"></span>
              <strong style="font-size:12.5px;color:var(--text-main);">{{ c.name }}</strong>
              <span class="badge badge-indigo" style="font-size:10px;">{{ c.domain }} • {{ (c.items || []).length }}</span>
            </div>
            <span class="badge" :class="isInCollection(c) ? 'badge-emerald' : ''">
              {{ isInCollection(c) ? '✓ Added' : '+ Add' }}
            </span>
          </button>
        </div>
        <div v-else style="font-size:12px;color:var(--text-dim);padding:6px 0;">
          No custom albums/collections yet — create your first one below!
        </div>
      </div>

      <!-- Create New Album / Collection Inline -->
      <div class="card accent-indigo" style="padding:10px 12px;margin-bottom:12px;">
        <div style="font-size:11.5px;font-weight:700;margin-bottom:6px;">
          Create New {{ domain === 'music' ? 'Custom Album / Playlist' : 'Collection' }}
        </div>
        <div class="btn-row" style="margin-bottom:7px;">
          <input v-model="newColName" class="input" style="flex:1;" :placeholder="domain === 'music' ? 'e.g. Late Night Chill, Workout, Roadtrip...' : 'e.g. Masterpieces, Weekend Queue, Wife Picks...'" @keydown.enter="createAndAddCollection" />
          <button class="btn btn-sm btn-emerald" :disabled="busy || !newColName.trim()" @click="createAndAddCollection">
            <BreezeIcon name="plus" :size="12" /> Create &amp; Add
          </button>
        </div>
        <input v-model="newColDesc" class="input" style="width:100%;margin-bottom:7px;font-size:11.5px;" placeholder="Optional description..." />
        <div style="display:flex;gap:5px;flex-wrap:wrap;align-items:center;">
          <span style="font-size:11px;color:var(--text-muted);margin-right:3px;">Color:</span>
          <button
            v-for="sw in COLORS"
            :key="sw.id"
            :title="sw.label"
            @click="newColColor = sw.id"
            :style="{
              width:'18px', height:'18px', borderRadius:'50%', cursor:'pointer',
              background: sw.var,
              border: newColColor === sw.id ? '2px solid var(--text-main)' : '1px solid var(--border)',
              boxShadow: newColColor === sw.id ? `0 0 0 2px ${sw.var}` : 'none'
            }"
          ></button>
        </div>
      </div>

      <!-- Custom Labels / Tags -->
      <div class="card accent-teal" style="padding:10px 12px;">
        <div style="font-size:11.5px;font-weight:700;margin-bottom:6px;display:flex;align-items:center;gap:5px;">
          <BreezeIcon name="tag" :size="13" /> Custom Labels / Tags
        </div>
        <div class="btn-row" style="margin-bottom:8px;">
          <input v-model="newLabel" class="input" style="flex:1;" placeholder="Add label (e.g. Wife Approved, Boss Rush, 35mm, Acoustic)..." @keydown.enter="addCustomLabel" />
          <button class="btn btn-sm btn-teal" :disabled="!newLabel.trim()" @click="addCustomLabel">+ Label</button>
        </div>
        <div v-if="allLabels.length" style="display:flex;flex-wrap:wrap;gap:5px;">
          <button
            v-for="lbl in allLabels"
            :key="lbl"
            class="chip teal"
            :class="{ active: currentLabels.some(x => x.toLowerCase() === lbl.toLowerCase()) }"
            @click="toggleLabel(lbl)"
          >
            {{ currentLabels.some(x => x.toLowerCase() === lbl.toLowerCase()) ? '✓ ' : '' }}{{ lbl }}
          </button>
        </div>
        <div v-else style="font-size:11.5px;color:var(--text-dim);">No labels yet — type any label above and press Enter.</div>
      </div>
    </div>
  </div>
</template>
