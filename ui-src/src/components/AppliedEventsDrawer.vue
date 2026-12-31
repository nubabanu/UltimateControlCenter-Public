<script setup>
import { ref, computed } from 'vue';
import {
  store,
  api,
  notify,
  updateNotifPolicy,
  loadLiveEventHistory,
  executeLiveEventJump,
  executeLiveEventUndo,
  toggleMasterPopupsQuick
} from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const activeTab = ref('feed'); // feed | toggles
const filterCat = ref('all'); // all | action_applied | downloads | scene_autotune | hardware_audio_display | error_warning
const query = ref('');
const undoingIds = ref({});
const clearing = ref(false);

const CATEGORY_DEFS = [
  { key: 'downloadStarted', label: 'Download & Install Started', hint: 'Pop up immediately when any game, movie, TV, music, mod, companion, or AI download starts' },
  { key: 'downloadFinished', label: 'Download & Install Finished', hint: 'Pop up when done + auto-refresh Movies, TV, Music, Games & Downloads' },
  { key: 'actionApplied', label: 'Settings, Tweaks & Fixes Applied', hint: 'Shows exact Before -> After summary + 1-click Undo button' },
  { key: 'sceneAutotune', label: 'Auto-Tune & Occasion Scenes', hint: 'Shows GPU, Display, HDR, Audio & FPS Cap applied on launch' },
  { key: 'hardwareAudioDisplay', label: 'Hardware, Audio & Display Switches', hint: 'Shows GPU profile, audio endpoint, mic & monitor switches' },
  { key: 'pathHealed', label: 'Path Doctor & Volume GUID Auto-Heals', hint: 'Pop up when moved folders, drive letters, or broken .lnk shortcuts are healed automatically' },
  { key: 'vramAutoUnload', label: 'Local AI 0-VRAM Game-Launch Guard', hint: 'Pop up when Local AI GPU VRAM is evicted for a 3D game launch' },
  { key: 'storageThermalHealth', label: 'NVMe Thermal & Sleeping HDD Alerts', hint: 'Pop up when an NVMe SSD exceeds your thermal threshold (°C)' },
  { key: 'portableAndSync', label: 'Portable SSD Mode, Blueprints & Cross-PC Sync', hint: 'Pop up on Portable Mode switches, Ludusavi syncs, and encrypted Cross-PC imports' },
  { key: 'errorWarning', label: 'Errors, Warnings & Faults', hint: 'Failed downloads, thermal alerts & background Runtime Fault Bus errors' }
];

const filteredEvents = computed(() => {
  const list = store.liveEvents || [];
  const q = query.value.trim().toLowerCase();
  return list.filter(ev => {
    if (filterCat.value === 'downloads') {
      if (ev.category !== 'download_started' && ev.category !== 'download_finished') return false;
    } else if (filterCat.value === 'portability') {
      if (!['path_healed', 'vram_unloaded', 'storage_thermal', 'portable_sync'].includes(ev.category)) return false;
    } else if (filterCat.value !== 'all' && ev.category !== filterCat.value) {
      return false;
    }
    if (!q) return true;
    const blob = `${ev.title || ''} ${ev.summary || ''} ${ev.beforeValue || ''} ${ev.afterValue || ''} ${ev.source || ''} ${(ev.details || []).join(' ')}`.toLowerCase();
    return blob.includes(q);
  });
});

function closeDrawer() {
  store.eventDrawerOpen = false;
  store.unreadEventCount = 0;
}

function catBadge(cat) {
  switch (cat) {
    case 'download_started': return { text: 'DL Started', cls: 'badge-cyan' };
    case 'download_finished': return { text: 'DL Done', cls: 'badge-emerald' };
    case 'scene_autotune': return { text: 'Auto-Tune / Scene', cls: 'badge-purple' };
    case 'hardware_audio_display': return { text: 'HW / Audio', cls: 'badge-gold' };
    case 'path_healed': return { text: 'Path Healed', cls: 'badge-emerald' };
    case 'vram_unloaded': return { text: '0-VRAM Guard', cls: 'badge-cyan' };
    case 'storage_thermal': return { text: 'NVMe / Disk', cls: 'badge-gold' };
    case 'portable_sync': return { text: 'Portable / Sync', cls: 'badge-purple' };
    case 'error_warning': return { text: 'Error / Warn', cls: 'badge-rose' };
    default: return { text: 'Applied', cls: 'badge-teal' };
  }
}

async function clearFeed() {
  clearing.value = true;
  try {
    const r = await api('/api/events/clear', {});
    if (r?.ok) {
      store.liveEvents = [];
      store.unreadEventCount = 0;
      notify(r.message || 'Cleared event history.');
    }
  } finally {
    clearing.value = false;
  }
}

async function fireTest(kind) {
  await api('/api/events/test', { kind });
}

async function runUndo(ev) {
  if (undoingIds.value[ev.id] || ev.undone) return;
  undoingIds.value[ev.id] = true;
  try {
    await executeLiveEventUndo(ev);
  } finally {
    undoingIds.value[ev.id] = false;
  }
}

function toggleCat(key, checked) {
  updateNotifPolicy({ categories: { [key]: !!checked } });
}
</script>

<template>
  <div v-if="store.eventDrawerOpen" class="modal-backdrop drawer-backdrop" @click.self="closeDrawer">
    <aside class="events-drawer" role="dialog" aria-label="Live Events, All Applied Changes and Popup Controls">
      <div class="drawer-head">
        <div>
          <div class="drawer-title">
            <BreezeIcon :name="store.notifState?.popupsMasterEnabled ? 'bell' : 'bell-off'" :size="16" />
            <span>Live Events &amp; All Applied Changes</span>
          </div>
          <div class="drawer-sub">
            Stream:
            <strong :style="store.eventStreamConnected ? 'color:var(--text-emerald)' : 'color:var(--text-amber)'">
              {{ store.eventStreamConnected ? 'Connected Live (SSE)' : 'Reconnecting…' }}
            </strong>
            • {{ store.liveEvents.length }} recorded
          </div>
        </div>
        <div class="btn-row">
          <button
            type="button"
            class="btn btn-sm"
            :class="store.notifState?.popupsMasterEnabled ? 'btn-emerald' : 'btn-rose'"
            @click="toggleMasterPopupsQuick"
            title="Master switch for all floating event pop-ups"
          >
            {{ store.notifState?.popupsMasterEnabled ? 'Pop-Ups ON' : 'Pop-Ups OFF' }}
          </button>
          <button type="button" class="btn btn-sm btn-rose" @click="closeDrawer" title="Close (Esc)">
            <BreezeIcon name="x" :size="13" />
          </button>
        </div>
      </div>

      <div class="drawer-tabs">
        <button class="btn btn-sm btn-cyan" :class="activeTab === 'feed' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'feed'">
          All Applied &amp; Feed ({{ store.liveEvents.length }})
        </button>
        <button class="btn btn-sm btn-purple" :class="activeTab === 'toggles' ? 'tab-active' : 'tab-idle'" @click="activeTab = 'toggles'">
          Pop-Up Toggles &amp; Test
        </button>
        <button v-if="activeTab === 'feed'" class="btn btn-sm btn-teal" style="margin-left:auto;" @click="loadLiveEventHistory()">
          <BreezeIcon name="refresh" :size="12" />
        </button>
        <button v-if="activeTab === 'feed' && store.liveEvents.length" class="btn btn-sm btn-rose" :disabled="clearing" @click="clearFeed">
          Clear
        </button>
      </div>

      <!-- TAB 1: ALL APPLIED & LIVE FEED -->
      <div v-if="activeTab === 'feed'" class="drawer-body">
        <div class="drawer-filters">
          <input v-model="query" class="input" placeholder="Search applied tweaks, downloads, games, audio…" style="flex:1;min-width:160px;" />
          <button
            type="button"
            class="btn btn-sm btn-amber"
            :class="(query.trim() || filterCat !== 'all') ? 'tab-active' : 'tab-idle'"
            :disabled="!query.trim() && filterCat === 'all'"
            title="Clear event search &amp; category filter"
            @click="query = ''; filterCat = 'all'"
          >
            <BreezeIcon name="x" :size="11" /> Clear All Filters
          </button>
        </div>
        <div class="btn-row" style="flex-wrap:wrap;margin-bottom:10px;">
          <button class="btn btn-sm" :class="filterCat === 'all' ? 'btn-cyan tab-active' : 'tab-idle'" @click="filterCat = 'all'">All</button>
          <button class="btn btn-sm" :class="filterCat === 'action_applied' ? 'btn-teal tab-active' : 'tab-idle'" @click="filterCat = 'action_applied'">Applied</button>
          <button class="btn btn-sm" :class="filterCat === 'downloads' ? 'btn-emerald tab-active' : 'tab-idle'" @click="filterCat = 'downloads'">Downloads</button>
          <button class="btn btn-sm" :class="filterCat === 'scene_autotune' ? 'btn-purple tab-active' : 'tab-idle'" @click="filterCat = 'scene_autotune'">Auto-Tune</button>
          <button class="btn btn-sm" :class="filterCat === 'hardware_audio_display' ? 'btn-gold tab-active' : 'tab-idle'" @click="filterCat = 'hardware_audio_display'">HW / Audio</button>
          <button class="btn btn-sm" :class="filterCat === 'portability' ? 'btn-cyan tab-active' : 'tab-idle'" @click="filterCat = 'portability'">Portability &amp; VRAM</button>
          <button class="btn btn-sm" :class="filterCat === 'error_warning' ? 'btn-rose tab-active' : 'tab-idle'" @click="filterCat = 'error_warning'">Errors</button>
        </div>

        <div v-if="!filteredEvents.length" class="empty-hint">
          No matching events yet. Start a download, change a setting, or click <strong>Pop-Up Toggles &amp; Test</strong> to try a live sample.
        </div>

        <div v-else class="event-list">
          <div v-for="ev in filteredEvents" :key="ev.id" class="ev-row">
            <div class="ev-row-top">
              <span class="badge" :class="catBadge(ev.category).cls">{{ catBadge(ev.category).text }}</span>
              <span class="ev-src">{{ ev.source }}</span>
              <span class="ev-ts">{{ ev.fullTimestamp || ev.timestamp }}</span>
            </div>
            <div class="ev-title">{{ ev.title }}</div>
            <div v-if="ev.summary" class="ev-sum">{{ ev.summary }}</div>
            <div v-if="ev.beforeValue || ev.afterValue" class="ev-diff">
              <span v-if="ev.beforeValue" class="ev-before">{{ ev.beforeValue }}</span>
              <span v-if="ev.beforeValue && ev.afterValue">→</span>
              <span v-if="ev.afterValue" class="ev-after">{{ ev.afterValue }}</span>
            </div>
            <ul v-if="ev.details?.length" class="ev-details">
              <li v-for="(d, i) in ev.details" :key="i">{{ d }}</li>
            </ul>
            <div class="ev-foot">
              <span v-if="ev.refreshTargets?.length" class="ev-refresh">Updated: {{ ev.refreshTargets.join(', ') }}</span>
              <div class="btn-row" style="margin-left:auto;">
                <button
                  v-if="ev.jumpTarget?.tab"
                  type="button"
                  class="btn btn-sm btn-cyan"
                  @click="executeLiveEventJump(ev); closeDrawer()"
                >
                  {{ ev.jumpTarget.label || 'Open' }}
                </button>
                <button
                  v-if="ev.undo?.kind && !ev.undone"
                  type="button"
                  class="btn btn-sm btn-amber"
                  :disabled="!!undoingIds[ev.id]"
                  @click="runUndo(ev)"
                >
                  <BreezeIcon name="undo" :size="11" />
                  {{ undoingIds[ev.id] ? 'Undoing…' : (ev.undo.label || 'Undo') }}
                </button>
                <span v-else-if="ev.undone" class="badge badge-emerald">Reverted ✓</span>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- TAB 2: GRANULAR POP-UP TOGGLES & LIVE TEST -->
      <div v-else class="drawer-body">
        <div class="setting-row">
          <div>
            <div class="setting-label">Master Pop-Ups Switch</div>
            <div class="setting-hint">Turn OFF anytime for silent TopBar ticker only (history still records everything)</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="!!store.notifState?.popupsMasterEnabled" @change="updateNotifPolicy({ popupsMasterEnabled: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>

        <div class="setting-row">
          <div>
            <div class="setting-label">Desktop Tray Toast When Minimized</div>
            <div class="setting-hint">Shows a native Windows tray toast when UCC is in tray (auto-blocked during fullscreen games)</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="store.notifState?.desktopToastWhenMinimized !== false" @change="updateNotifPolicy({ desktopToastWhenMinimized: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>

        <div class="setting-row">
          <div>
            <div class="setting-label">Auto-Refresh Related Libraries &amp; Views</div>
            <div class="setting-hint">Finished downloads &amp; applied changes automatically update Movies, TV, Music, Games &amp; Queue</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="store.notifState?.autoRefreshRelatedViews !== false" @change="updateNotifPolicy({ autoRefreshRelatedViews: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>

        <div class="setting-row">
          <div>
            <div class="setting-label">Event Sound Chimes</div>
            <div class="setting-hint">Subtle sound on finished downloads &amp; scenes (auto-silenced while gaming)</div>
          </div>
          <label class="switch">
            <input type="checkbox" :checked="store.notifState?.popupSoundEnabled !== false" @change="updateNotifPolicy({ popupSoundEnabled: $event.target.checked })" />
            <span class="slider-tog"></span>
          </label>
        </div>

        <div class="setting-row">
          <div>
            <div class="setting-label">Pop-Up Corner &amp; Duration</div>
            <div class="setting-hint">Hovering any pop-up pauses its auto-dismiss timer</div>
          </div>
          <div class="btn-row">
            <select class="select" :value="store.notifState?.popupPosition || 'bottom-right'" @change="updateNotifPolicy({ popupPosition: $event.target.value })">
              <option value="bottom-right">Bottom Right</option>
              <option value="top-right">Top Right</option>
              <option value="bottom-left">Bottom Left</option>
              <option value="top-left">Top Left</option>
            </select>
            <select class="select" :value="store.notifState?.popupDurationSec || 6" @change="updateNotifPolicy({ popupDurationSec: Number($event.target.value) })">
              <option :value="4">4s</option>
              <option :value="6">6s</option>
              <option :value="8">8s</option>
              <option :value="12">12s</option>
            </select>
          </div>
        </div>

        <div style="margin:12px 0 6px;font-size:11.5px;font-weight:700;color:var(--text-cyan);text-transform:uppercase;letter-spacing:.04em;">
          Individual Category Toggles
        </div>
        <div v-for="c in CATEGORY_DEFS" :key="c.key" class="setting-row">
          <div>
            <div class="setting-label">{{ c.label }}</div>
            <div class="setting-hint">{{ c.hint }}</div>
          </div>
          <label class="switch">
            <input
              type="checkbox"
              :checked="store.notifState?.categories?.[c.key] !== false"
              @change="toggleCat(c.key, $event.target.checked)"
            />
            <span class="slider-tog"></span>
          </label>
        </div>

        <div style="margin-top:14px;padding-top:12px;border-top:1px solid var(--border);">
          <div style="font-size:11.5px;font-weight:700;margin-bottom:8px;color:var(--text-secondary);">Live Test Pop-Ups</div>
          <div class="btn-row" style="flex-wrap:wrap;">
            <button type="button" class="btn btn-sm btn-cyan" @click="fireTest('download_started')">Test Download Started</button>
            <button type="button" class="btn btn-sm btn-emerald" @click="fireTest('download_finished')">Test Download Done</button>
            <button type="button" class="btn btn-sm btn-teal" @click="fireTest('applied')">Test Applied Diff</button>
          </div>
        </div>
      </div>
    </aside>
  </div>
</template>

<style scoped>
.drawer-backdrop {
  justify-content: flex-end;
  align-items: stretch;
  padding: 0;
  z-index: 1380;
}
.events-drawer {
  width: 470px;
  max-width: 96vw;
  height: 100vh;
  background: var(--bg-card);
  border-left: 1px solid var(--accent-border);
  box-shadow: -12px 0 40px rgba(0, 0, 0, 0.5);
  display: flex;
  flex-direction: column;
  overflow: hidden;
}
.drawer-head {
  padding: 14px 16px;
  border-bottom: 1px solid var(--border);
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
}
.drawer-title {
  display: flex;
  align-items: center;
  gap: 7px;
  font-size: 14.5px;
  font-weight: 800;
  color: var(--text-primary);
}
.drawer-sub {
  font-size: 11px;
  color: var(--text-muted);
  margin-top: 2px;
}
.drawer-tabs {
  padding: 10px 16px;
  border-bottom: 1px solid var(--border);
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
}
.drawer-body {
  flex: 1;
  overflow-y: auto;
  padding: 12px 16px 24px;
}
.drawer-filters {
  display: flex;
  gap: 8px;
  margin-bottom: 8px;
}
.empty-hint {
  padding: 24px 12px;
  text-align: center;
  font-size: 12px;
  color: var(--text-muted);
}
.event-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.ev-row {
  background: var(--surface-subtle);
  border: 1px solid var(--border);
  border-radius: 9px;
  padding: 9px 11px;
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.ev-row-top {
  display: flex;
  align-items: center;
  gap: 6px;
  font-size: 10.5px;
}
.ev-src { color: var(--text-muted); font-weight: 600; }
.ev-ts { margin-left: auto; color: var(--text-muted); font-variant-numeric: tabular-nums; }
.ev-title { font-size: 12.5px; font-weight: 700; color: var(--text-primary); }
.ev-sum { font-size: 11.5px; color: var(--text-secondary); line-height: 1.35; }
.ev-diff {
  display: flex;
  flex-wrap: wrap;
  gap: 5px;
  font-size: 11px;
  padding: 3px 6px;
  border-radius: 6px;
  background: var(--bg-deep);
  border: 1px solid var(--border);
}
.ev-before { color: var(--text-muted); text-decoration: line-through; }
.ev-after { color: var(--text-emerald); font-weight: 700; }
.ev-details {
  margin: 2px 0 0;
  padding-left: 16px;
  font-size: 11px;
  color: var(--text-secondary);
}
.ev-foot {
  display: flex;
  align-items: center;
  gap: 6px;
  margin-top: 3px;
  flex-wrap: wrap;
}
.ev-refresh { font-size: 10px; color: var(--text-muted); }
</style>
