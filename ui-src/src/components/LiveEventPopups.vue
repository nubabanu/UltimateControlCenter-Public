<script setup>
import { computed, ref } from 'vue';
import {
  store,
  dismissLivePopup,
  pausePopupTimer,
  executeLiveEventJump,
  executeLiveEventUndo,
  updateNotifPolicy
} from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const expandedIds = ref({});
const undoingIds = ref({});

const posClass = computed(() => {
  const p = store.notifState?.popupPosition || 'bottom-right';
  return `pos-${p}`;
});

function toggleExpand(id) {
  expandedIds.value[id] = !expandedIds.value[id];
}

function catMeta(cat, sev) {
  switch (cat) {
    case 'download_started':
      return { label: 'Download Started', icon: 'download', cls: 'ev-cyan' };
    case 'download_finished':
      return { label: 'Download Complete', icon: 'check-circle', cls: 'ev-emerald' };
    case 'scene_autotune':
      return { label: 'Scene / Auto-Tune', icon: 'zap', cls: 'ev-purple' };
    case 'hardware_audio_display':
      return { label: 'Hardware / Audio', icon: 'sliders', cls: 'ev-gold' };
    case 'path_healed':
      return { label: 'Path Auto-Healed', icon: 'shield', cls: 'ev-emerald' };
    case 'vram_unloaded':
      return { label: '0-VRAM Gaming Guard', icon: 'cpu', cls: 'ev-cyan' };
    case 'storage_thermal':
      return { label: 'Storage / Thermal', icon: 'database', cls: 'ev-gold' };
    case 'portable_sync':
      return { label: 'Portable / Sync', icon: 'link', cls: 'ev-purple' };
    case 'error_warning':
      return { label: sev === 'warn' ? 'Warning' : 'Error', icon: 'alert-triangle', cls: 'ev-rose' };
    default:
      return { label: 'Applied', icon: 'check-circle', cls: 'ev-teal' };
  }
}

function categoryKeyName(cat) {
  return {
    download_started: 'downloadStarted',
    download_finished: 'downloadFinished',
    action_applied: 'actionApplied',
    scene_autotune: 'sceneAutotune',
    hardware_audio_display: 'hardwareAudioDisplay',
    path_healed: 'pathHealed',
    vram_unloaded: 'vramAutoUnload',
    storage_thermal: 'storageThermalHealth',
    portable_sync: 'portableAndSync',
    error_warning: 'errorWarning'
  }[cat] || 'actionApplied';
}

async function muteThisCategory(ev) {
  const key = categoryKeyName(ev.category);
  dismissLivePopup(ev.id);
  await updateNotifPolicy({ categories: { [key]: false } });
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

function openDrawer() {
  store.eventDrawerOpen = true;
  store.unreadEventCount = 0;
}
</script>

<template>
  <div v-if="store.activePopups.length" class="live-popup-stack" :class="posClass" role="region" aria-label="Live event notifications">
    <TransitionGroup name="popup-card">
      <div
        v-for="ev in store.activePopups"
        :key="ev.id"
        class="live-popup-card"
        :class="catMeta(ev.category, ev.severity).cls"
        @mouseenter="pausePopupTimer(ev.id, true)"
        @mouseleave="pausePopupTimer(ev.id, false)"
      >
        <div class="lp-head">
          <span class="lp-badge">
            <BreezeIcon :name="catMeta(ev.category, ev.severity).icon" :size="12" />
            <span>{{ catMeta(ev.category, ev.severity).label }}</span>
          </span>
          <span class="lp-time">{{ ev.timestamp }}</span>
          <button
            type="button"
            class="lp-icon-btn"
            :title="`Mute '${catMeta(ev.category, ev.severity).label}' pop-ups (re-enable anytime in Bell drawer)`"
            @click.stop="muteThisCategory(ev)"
          >
            <BreezeIcon name="bell-off" :size="12" />
          </button>
          <button type="button" class="lp-icon-btn" title="Dismiss" @click.stop="dismissLivePopup(ev.id)">
            <BreezeIcon name="x" :size="12" />
          </button>
        </div>

        <div class="lp-title">{{ ev.title }}</div>
        <div v-if="ev.summary" class="lp-summary">{{ ev.summary }}</div>

        <div v-if="ev.beforeValue || ev.afterValue" class="lp-diff">
          <span v-if="ev.beforeValue" class="lp-before">{{ ev.beforeValue }}</span>
          <span v-if="ev.beforeValue && ev.afterValue" class="lp-arrow">→</span>
          <span v-if="ev.afterValue" class="lp-after">{{ ev.afterValue }}</span>
        </div>

        <div v-if="ev.details?.length" class="lp-details-wrap">
          <button type="button" class="lp-expand-btn" @click.stop="toggleExpand(ev.id)">
            <BreezeIcon :name="expandedIds[ev.id] ? 'chevron-up' : 'chevron-down'" :size="11" />
            <span>{{ expandedIds[ev.id] ? 'Hide details' : `What changed (${ev.details.length})` }}</span>
          </button>
          <ul v-if="expandedIds[ev.id]" class="lp-details-list">
            <li v-for="(d, i) in ev.details" :key="i">{{ d }}</li>
          </ul>
        </div>

        <div v-if="ev.refreshTargets?.length" class="lp-refreshed">
          Auto-updated: {{ ev.refreshTargets.join(', ') }}
        </div>

        <div class="lp-actions">
          <button
            v-if="ev.jumpTarget?.tab"
            type="button"
            class="btn btn-sm btn-cyan"
            @click.stop="executeLiveEventJump(ev); dismissLivePopup(ev.id)"
          >
            {{ ev.jumpTarget.label || 'Open' }}
          </button>
          <button
            v-if="ev.undo?.kind && !ev.undone"
            type="button"
            class="btn btn-sm btn-amber"
            :disabled="!!undoingIds[ev.id]"
            @click.stop="runUndo(ev)"
          >
            <BreezeIcon name="undo" :size="11" />
            {{ undoingIds[ev.id] ? 'Undoing…' : (ev.undo.label || 'Undo') }}
          </button>
          <span v-else-if="ev.undone" class="badge badge-emerald" style="font-size:10px;">Reverted ✓</span>
          <button type="button" class="lp-link-btn" @click.stop="openDrawer">All Applied</button>
        </div>
      </div>
    </TransitionGroup>
  </div>
</template>

<style scoped>
.live-popup-stack {
  position: fixed;
  z-index: 1450;
  display: flex;
  flex-direction: column;
  gap: 8px;
  width: 356px;
  max-width: calc(100vw - 28px);
  pointer-events: none;
}
.live-popup-stack.pos-bottom-right { right: 16px; bottom: 18px; }
.live-popup-stack.pos-top-right { right: 16px; top: 64px; }
.live-popup-stack.pos-bottom-left { left: 224px; bottom: 18px; }
.live-popup-stack.pos-top-left { left: 224px; top: 64px; }

.live-popup-card {
  pointer-events: auto;
  background: var(--bg-card);
  border: 1px solid var(--border);
  border-left: 4px solid var(--cyan);
  border-radius: 11px;
  padding: 10px 12px;
  box-shadow: 0 12px 32px rgba(0, 0, 0, 0.42);
  backdrop-filter: blur(12px);
  color: var(--text-primary);
  display: flex;
  flex-direction: column;
  gap: 5px;
}
.live-popup-card.ev-cyan { border-left-color: var(--cyan); }
.live-popup-card.ev-emerald { border-left-color: var(--emerald); }
.live-popup-card.ev-teal { border-left-color: var(--teal); }
.live-popup-card.ev-purple { border-left-color: var(--purple); }
.live-popup-card.ev-gold { border-left-color: var(--gold); }
.live-popup-card.ev-rose { border-left-color: var(--rose); }

.lp-head {
  display: flex;
  align-items: center;
  gap: 6px;
  font-size: 11px;
}
.lp-badge {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-weight: 700;
  letter-spacing: 0.02em;
  color: var(--text-cyan);
}
.ev-emerald .lp-badge { color: var(--text-emerald); }
.ev-teal .lp-badge { color: var(--text-teal); }
.ev-purple .lp-badge { color: var(--text-purple); }
.ev-gold .lp-badge { color: var(--text-gold); }
.ev-rose .lp-badge { color: var(--text-rose); }

.lp-time {
  margin-left: auto;
  font-size: 10.5px;
  color: var(--text-muted);
  font-variant-numeric: tabular-nums;
}
.lp-icon-btn {
  background: transparent;
  border: 1px solid transparent;
  color: var(--text-muted);
  border-radius: 5px;
  padding: 2px 4px;
  cursor: pointer;
  display: inline-flex;
  align-items: center;
}
.lp-icon-btn:hover {
  color: var(--text-primary);
  background: var(--surface-hover);
  border-color: var(--border);
}
.lp-title {
  font-size: 12.8px;
  font-weight: 700;
  line-height: 1.3;
  color: var(--text-primary);
}
.lp-summary {
  font-size: 11.5px;
  line-height: 1.38;
  color: var(--text-secondary);
}
.lp-diff {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 5px;
  font-size: 11px;
  padding: 4px 7px;
  border-radius: 6px;
  background: var(--surface-subtle);
  border: 1px solid var(--border);
}
.lp-before { color: var(--text-muted); text-decoration: line-through; }
.lp-arrow { color: var(--text-cyan); font-weight: 700; }
.lp-after { color: var(--text-emerald); font-weight: 700; }

.lp-expand-btn {
  background: none;
  border: none;
  padding: 0;
  color: var(--text-cyan);
  font-size: 11px;
  font-weight: 600;
  display: inline-flex;
  align-items: center;
  gap: 4px;
  cursor: pointer;
}
.lp-details-list {
  margin: 4px 0 0;
  padding-left: 16px;
  font-size: 11px;
  color: var(--text-secondary);
  display: flex;
  flex-direction: column;
  gap: 2px;
}
.lp-refreshed {
  font-size: 10px;
  color: var(--text-muted);
}
.lp-actions {
  display: flex;
  align-items: center;
  gap: 6px;
  margin-top: 2px;
  flex-wrap: wrap;
}
.lp-link-btn {
  margin-left: auto;
  background: none;
  border: none;
  color: var(--text-muted);
  font-size: 11px;
  font-weight: 600;
  cursor: pointer;
  padding: 2px 4px;
}
.lp-link-btn:hover { color: var(--text-cyan); text-decoration: underline; }

.popup-card-enter-active,
.popup-card-leave-active {
  transition: all 0.2s ease;
}
.popup-card-enter-from {
  opacity: 0;
  transform: translateY(12px) scale(0.97);
}
.popup-card-leave-to {
  opacity: 0;
  transform: translateX(24px) scale(0.96);
}
</style>
