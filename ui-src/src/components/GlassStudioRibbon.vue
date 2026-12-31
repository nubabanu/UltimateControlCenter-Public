<script setup>
import { useViewPref } from '../utils/viewPrefs';
import { t } from '../composables/useI18n';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({
  ribbonId: { type: String, required: true },
  title: { type: String, required: true },
  icon: { type: String, default: 'sliders' },
  hue: { type: String, default: 'teal' },
  pills: { type: Array, default: () => [] },
  defaultOpen: { type: Boolean, default: false }
});

const isOpen = useViewPref('studioRibbons', props.ribbonId, props.defaultOpen);
</script>

<template>
  <div class="glass-studio-ribbon" :class="[`accent-${hue}`, { open: isOpen }]">
    <div class="glass-ribbon-bar" @click="isOpen = !isOpen">
      <div class="glass-ribbon-left">
        <span class="glass-ribbon-icon">
          <BreezeIcon :name="icon" :size="14" />
        </span>
        <strong class="glass-ribbon-title">{{ title }}</strong>
        <div v-if="pills && pills.length" class="glass-ribbon-pills">
          <span v-for="(p, idx) in pills" :key="idx" class="badge" :class="p.cls || 'badge-cyan'">
            {{ p.text || p }}
          </span>
        </div>
      </div>

      <div class="btn-row" @click.stop>
        <slot name="actions" />
        <button
          type="button"
          class="btn btn-sm"
          :class="`btn-${hue}`"
          :title="isOpen ? t('ribbon.collapse') : t('ribbon.expand')"
          @click="isOpen = !isOpen"
        >
          <BreezeIcon :name="isOpen ? 'chevron-up' : 'chevron-down'" :size="13" />
          <span>{{ isOpen ? t('ribbon.collapse') : t('ribbon.expand') }}</span>
        </button>
      </div>
    </div>

    <div v-show="isOpen" class="glass-ribbon-body">
      <slot />
    </div>
  </div>
</template>

<style scoped>
.glass-studio-ribbon {
  background: color-mix(in srgb, var(--bg-card) 86%, transparent);
  backdrop-filter: blur(10px);
  border: 1px solid color-mix(in srgb, var(--card-hue, var(--accent)) 36%, var(--border));
  border-left: 3px solid var(--card-hue, var(--accent));
  border-radius: var(--radius);
  margin-bottom: 12px;
  transition: border-color 0.16s ease, box-shadow 0.16s ease;
}
.glass-studio-ribbon:hover {
  border-color: var(--card-hue, var(--accent));
}
.glass-ribbon-bar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 7px 12px;
  cursor: pointer;
  flex-wrap: wrap;
}
.glass-ribbon-left {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  min-width: 0;
}
.glass-ribbon-icon {
  color: var(--card-hue, var(--accent));
  display: inline-flex;
  align-items: center;
}
.glass-ribbon-title {
  font-size: 12.5px;
  font-weight: 700;
  color: var(--text-main);
}
.glass-ribbon-pills {
  display: flex;
  align-items: center;
  gap: 5px;
  flex-wrap: wrap;
}
.glass-ribbon-body {
  padding: 10px 12px 12px;
  border-top: 1px solid var(--border-subtle);
}
</style>
