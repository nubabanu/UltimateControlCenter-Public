<script>
import { reactive } from 'vue';
import { uiLang, translatePhrase } from '../composables/useI18n';

export const sharedCardMenu = reactive({
  open: false,
  x: 0,
  y: 0,
  title: '',
  rawTitle: '',
  subtitle: '',
  rawSubtitle: '',
  actions: []
});

export function showPosterQuickMenu(evt, { title, subtitle = '', actions = [] }) {
  if (evt?.preventDefault) evt.preventDefault();
  const filtered = actions.filter(Boolean);
  const vw = window.innerWidth || 1280;
  const vh = window.innerHeight || 720;
  const menuW = 252;
  const menuH = Math.min(380, 58 + filtered.length * 34);
  const lang = uiLang.value || 'en';
  sharedCardMenu.x = Math.max(8, Math.min((evt?.clientX || 200), vw - menuW - 12));
  sharedCardMenu.y = Math.max(8, Math.min((evt?.clientY || 200), vh - menuH - 12));
  sharedCardMenu.rawTitle = title || '';
  sharedCardMenu.rawSubtitle = subtitle || '';
  sharedCardMenu.title = translatePhrase(title || '', lang);
  sharedCardMenu.subtitle = subtitle ? translatePhrase(subtitle, lang) : '';
  sharedCardMenu.actions = filtered.map((act) => ({
    ...act,
    rawLabel: act.label || '',
    label: translatePhrase(act.label || '', lang)
  }));
  sharedCardMenu.open = sharedCardMenu.actions.length > 0;
}

export function hidePosterQuickMenu() {
  sharedCardMenu.open = false;
}
</script>

<script setup>
import { onMounted, onUnmounted } from 'vue';
import BreezeIcon from './BreezeIcon.vue';

function onKey(e) {
  if (sharedCardMenu.open && e.key === 'Escape') {
    e.preventDefault();
    hidePosterQuickMenu();
  }
}

onMounted(() => window.addEventListener('keydown', onKey));
onUnmounted(() => window.removeEventListener('keydown', onKey));
</script>

<template>
  <div
    v-if="sharedCardMenu.open"
    class="card-ctx-overlay"
    data-no-i18n
    @click="hidePosterQuickMenu"
    @contextmenu.prevent="hidePosterQuickMenu"
  >
    <div
      class="card-ctx-box"
      :style="{ left: `${sharedCardMenu.x}px`, top: `${sharedCardMenu.y}px` }"
      @click.stop
    >
      <div class="card-ctx-head">
        <div class="card-ctx-title">{{ translatePhrase(sharedCardMenu.rawTitle || sharedCardMenu.title, uiLang) }}</div>
        <div v-if="sharedCardMenu.rawSubtitle || sharedCardMenu.subtitle" class="card-ctx-sub">
          {{ translatePhrase(sharedCardMenu.rawSubtitle || sharedCardMenu.subtitle, uiLang) }}
        </div>
      </div>
      <div class="card-ctx-list">
        <button
          v-for="(act, idx) in sharedCardMenu.actions"
          :key="idx"
          type="button"
          class="btn btn-sm card-ctx-item"
          :class="`btn-${act.hue || 'cyan'}`"
          @click="hidePosterQuickMenu(); act.run && act.run()"
        >
          <BreezeIcon v-if="act.icon" :name="act.icon" :size="13" />
          <span>{{ translatePhrase(act.rawLabel || act.label, uiLang) }}</span>
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.card-ctx-overlay {
  position: fixed;
  inset: 0;
  z-index: 1280;
}
.card-ctx-box {
  position: fixed;
  width: 246px;
  background: color-mix(in srgb, var(--bg-card) 95%, transparent);
  backdrop-filter: blur(14px);
  border: 1px solid var(--accent-border);
  border-radius: 9px;
  padding: 8px;
  box-shadow: 0 16px 44px rgba(0, 0, 0, 0.72);
}
.card-ctx-head {
  padding: 4px 6px 7px;
  border-bottom: 1px solid var(--border-subtle);
  margin-bottom: 6px;
}
.card-ctx-title {
  font-size: 12.3px;
  font-weight: 800;
  color: var(--text-main);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.card-ctx-sub {
  font-size: 10.6px;
  color: var(--text-dim);
  margin-top: 1px;
}
.card-ctx-list {
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.card-ctx-item {
  width: 100%;
  justify-content: flex-start;
  gap: 8px;
  padding: 5px 9px;
}
</style>
