<script setup>
import { computed } from 'vue';
import { switchTab, formatDownloadingBadge } from '../stores/appStore';

const props = defineProps({
  download: { type: Object, default: null },
  compact: { type: Boolean, default: false },
  clickable: { type: Boolean, default: true }
});

const clampedPct = computed(() => {
  const n = Number(props.download?.pct ?? 0);
  if (!Number.isFinite(n)) return 0;
  return Math.max(0, Math.min(100, Math.round(n)));
});

const isPaused = computed(() => String(props.download?.state || '').toLowerCase() === 'paused');
const isStarting = computed(() => !isPaused.value && clampedPct.value <= 0);

// Progressive veil alpha: darkened (0.64) when starting at 0%, lifting smoothly to 0.30 at 99% while
// the clockwise conic-gradient sweep uncovers 100% full-brightness vivid artwork slice-by-slice.
const veilAlpha = computed(() => {
  const ratio = clampedPct.value / 100;
  return (0.64 - 0.32 * ratio).toFixed(3);
});

const ambientAlpha = computed(() => {
  const ratio = clampedPct.value / 100;
  return (0.18 * (1 - ratio)).toFixed(3);
});

const overlayStyle = computed(() => ({
  '--ucc-dl-pct': clampedPct.value,
  '--ucc-dl-veil': veilAlpha.value,
  '--ucc-dl-ambient': ambientAlpha.value
}));

const RING_RADIUS = 20;
const RING_CIRCUMFERENCE = 2 * Math.PI * RING_RADIUS;

const ringDashOffset = computed(() => {
  const pct = isStarting.value ? 22 : Math.max(4, clampedPct.value);
  return RING_CIRCUMFERENCE * (1 - pct / 100);
});

const statusText = computed(() => formatDownloadingBadge(props.download));
const subMetaText = computed(() => {
  const d = props.download;
  if (!d) return '';
  if (d.speedText) return d.speedText;
  if (d.trackProgress) return d.trackProgress;
  if (d.engine) return d.engine;
  return '';
});

function handleOverlayClick(ev) {
  if (!props.clickable) return;
  ev?.stopPropagation();
  switchTab('tab-downloads');
}
</script>

<template>
  <div
    v-if="download"
    class="ios-dl-overlay"
    :class="{
      'is-compact': compact,
      'is-paused': isPaused,
      'is-starting': isStarting,
      'is-clickable': clickable
    }"
    :style="overlayStyle"
    :title="`${statusText}${subMetaText ? ' • ' + subMetaText : ''} — Click to open Downloads & Queue`"
    @click="handleOverlayClick"
  >
    <!-- Authentic iOS Clockwise Conic Sweep: Darkened remaining area, vivid lit-up downloaded slice -->
    <div class="ios-dl-sweep"></div>

    <!-- Frosted iOS Center Circular Progress Dial -->
    <div class="ios-dl-center">
      <div class="ios-dl-dial">
        <svg class="ios-dl-svg" viewBox="0 0 48 48" aria-hidden="true">
          <circle
            class="ios-dl-track"
            cx="24"
            cy="24"
            :r="RING_RADIUS"
            fill="none"
            stroke-width="3.4"
          />
          <circle
            class="ios-dl-arc"
            :class="{ 'spin-indeterminate': isStarting }"
            cx="24"
            cy="24"
            :r="RING_RADIUS"
            fill="none"
            stroke-width="3.4"
            stroke-linecap="round"
            :stroke-dasharray="RING_CIRCUMFERENCE"
            :stroke-dashoffset="ringDashOffset"
          />
        </svg>
        <span v-if="isPaused" class="ios-dl-pct-txt ios-dl-pause-bars" aria-label="Paused">❚❚</span>
        <span v-else-if="!compact" class="ios-dl-pct-txt">{{ clampedPct }}%</span>
      </div>

      <div v-if="!compact" class="ios-dl-pill">
        <span class="ios-dl-pill-main">{{ statusText }}</span>
        <span v-if="subMetaText" class="ios-dl-pill-sub">{{ subMetaText }}</span>
      </div>
    </div>
  </div>
</template>

<style>
@property --ucc-dl-pct {
  syntax: '<number>';
  inherits: true;
  initial-value: 0;
}
</style>

<style scoped>
.ios-dl-overlay {
  --ucc-dl-pct: 0;
  --ucc-dl-veil: 0.64;
  --ucc-dl-ambient: 0.18;
  position: absolute;
  inset: 0;
  z-index: 1;
  display: flex;
  align-items: center;
  justify-content: center;
  pointer-events: none;
  overflow: hidden;
  transition: --ucc-dl-pct 0.55s cubic-bezier(0.22, 1, 0.36, 1);
}

.ios-dl-sweep {
  position: absolute;
  inset: -2%;
  background:
    linear-gradient(rgba(6, 10, 18, var(--ucc-dl-ambient)), rgba(6, 10, 18, var(--ucc-dl-ambient))),
    conic-gradient(
      from 0deg at 50% 50%,
      rgba(6, 10, 18, 0.02) 0deg calc(var(--ucc-dl-pct) * 3.6deg),
      rgba(6, 10, 18, var(--ucc-dl-veil)) calc(var(--ucc-dl-pct) * 3.6deg) 360deg
    );
  transition: opacity 0.3s ease;
}

.ios-dl-overlay.is-paused .ios-dl-sweep {
  background: conic-gradient(
    from 0deg at 50% 50%,
    rgba(12, 10, 6, 0.14) 0deg calc(var(--ucc-dl-pct) * 3.6deg),
    rgba(10, 12, 18, 0.68) calc(var(--ucc-dl-pct) * 3.6deg) 360deg
  );
}

.ios-dl-center {
  position: relative;
  z-index: 2;
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 6px;
  pointer-events: auto;
}

.ios-dl-overlay.is-clickable .ios-dl-center {
  cursor: pointer;
}

.ios-dl-dial {
  width: 56px;
  height: 56px;
  border-radius: 50%;
  background: rgba(10, 15, 25, 0.76);
  backdrop-filter: blur(8px);
  -webkit-backdrop-filter: blur(8px);
  border: 1px solid rgba(255, 255, 255, 0.22);
  box-shadow: 0 6px 20px rgba(0, 0, 0, 0.55), inset 0 0 12px rgba(56, 189, 248, 0.14);
  display: flex;
  align-items: center;
  justify-content: center;
  position: relative;
  transition: transform 0.16s ease, border-color 0.16s ease;
}

.ios-dl-overlay.is-clickable .ios-dl-center:hover .ios-dl-dial {
  transform: scale(1.06);
  border-color: rgba(52, 211, 153, 0.75);
}

.ios-dl-svg {
  width: 48px;
  height: 48px;
  transform: rotate(-90deg);
}

.ios-dl-track {
  stroke: rgba(255, 255, 255, 0.16);
}

.ios-dl-arc {
  stroke: #34d399;
  filter: drop-shadow(0 0 4px rgba(52, 211, 153, 0.55));
  transition: stroke-dashoffset 0.5s cubic-bezier(0.22, 1, 0.36, 1), stroke 0.2s ease;
}

.ios-dl-overlay.is-paused .ios-dl-arc {
  stroke: #f59e0b;
  filter: drop-shadow(0 0 4px rgba(245, 158, 11, 0.45));
}

.ios-dl-arc.spin-indeterminate {
  stroke: #38bdf8;
  transform-origin: 24px 24px;
  animation: ucc-ios-ring-spin 1.25s linear infinite;
}

@keyframes ucc-ios-ring-spin {
  0% { transform: rotate(0deg); }
  100% { transform: rotate(360deg); }
}

.ios-dl-pct-txt {
  position: absolute;
  font-size: 11.5px;
  font-weight: 800;
  letter-spacing: -0.02em;
  color: #f8fafc;
  text-shadow: 0 1px 4px rgba(0, 0, 0, 0.75);
}

.ios-dl-pause-bars {
  font-size: 10px;
  letter-spacing: 1px;
  color: #fcd34d;
}

.ios-dl-pill {
  display: flex;
  flex-direction: column;
  align-items: center;
  padding: 3px 9px;
  border-radius: 999px;
  background: rgba(8, 13, 22, 0.84);
  backdrop-filter: blur(6px);
  -webkit-backdrop-filter: blur(6px);
  border: 1px solid rgba(52, 211, 153, 0.45);
  box-shadow: 0 3px 10px rgba(0, 0, 0, 0.48);
  max-width: 168px;
}

.ios-dl-overlay.is-paused .ios-dl-pill {
  border-color: rgba(245, 158, 11, 0.55);
}

.ios-dl-pill-main {
  font-size: 10.5px;
  font-weight: 800;
  color: #ecfdf5;
  white-space: nowrap;
  line-height: 1.25;
}

.ios-dl-overlay.is-paused .ios-dl-pill-main {
  color: #fef3c7;
}

.ios-dl-pill-sub {
  font-size: 9.2px;
  font-weight: 700;
  color: #7dd3fc;
  white-space: nowrap;
  line-height: 1.15;
}

/* Compact mode for 36x36 / 44x44 song & sidebar thumbnails */
.ios-dl-overlay.is-compact .ios-dl-dial {
  width: 24px;
  height: 24px;
  background: rgba(10, 15, 25, 0.82);
  box-shadow: 0 2px 6px rgba(0, 0, 0, 0.55);
}

.ios-dl-overlay.is-compact .ios-dl-svg {
  width: 20px;
  height: 20px;
}

.ios-dl-overlay.is-compact .ios-dl-pause-bars {
  font-size: 7.5px;
}
</style>
