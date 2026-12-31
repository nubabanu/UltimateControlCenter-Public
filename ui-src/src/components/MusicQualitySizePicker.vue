<script setup>
import { ref, computed } from 'vue';
import {
  QUALITY_TIERS, getTier, totalDurationSec, hasEstimatedDurations,
  estimateMbForSeconds, formatSize, bestQualityForBudgetMb, formatTotalTime
} from '../utils/musicQuality';

const props = defineProps({
  modelValue: { type: String, default: 'mp3_320' },
  tracks: { type: Array, default: () => [] },
  freeSpaceGb: { type: Number, default: 0 }
});
const emit = defineEmits(['update:modelValue']);

const budgetMb = ref(0); // 0 = no limit
const customBudgetInput = ref('');

const durSec = computed(() => totalDurationSec(props.tracks));
const isEst = computed(() => hasEstimatedDurations(props.tracks));
const activeTier = computed(() => getTier(props.modelValue));
const activeMb = computed(() => estimateMbForSeconds(durSec.value, props.modelValue));
const recommendedTier = computed(() => budgetMb.value > 0 ? bestQualityForBudgetMb(durSec.value, budgetMb.value) : null);
const exceedsBudget = computed(() => budgetMb.value > 0 && activeMb.value > budgetMb.value);
const exceedsDisk = computed(() => props.freeSpaceGb > 0 && (activeMb.value / 1024) > props.freeSpaceGb);

function applyBudgetPreset(mb) {
  budgetMb.value = mb;
  customBudgetInput.value = mb > 0 ? String(mb) : '';
  if (mb > 0 && props.tracks.length > 0) {
    const best = bestQualityForBudgetMb(durSec.value, mb);
    if (best) emit('update:modelValue', best.id);
  }
}

function applyCustomBudget() {
  const n = Number(customBudgetInput.value);
  if (!isFinite(n) || n <= 0) {
    budgetMb.value = 0;
    return;
  }
  budgetMb.value = Math.round(n);
  if (props.tracks.length > 0) {
    const best = bestQualityForBudgetMb(durSec.value, budgetMb.value);
    if (best) emit('update:modelValue', best.id);
  }
}

function tierMb(tierId) {
  return estimateMbForSeconds(durSec.value, tierId);
}
</script>

<template>
  <div class="card accent-teal" style="padding:10px 12px;margin:0;">
    <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
      <div>
        <strong style="font-size:12.5px;color:var(--text-main);">Quality &amp; Data Size Estimator</strong>
        <span v-if="tracks.length" style="font-size:11.5px;color:var(--text-muted);margin-left:8px;">
          {{ tracks.length }} track(s) • {{ formatTotalTime(durSec) }}{{ isEst ? ' (~est.)' : '' }}
        </span>
      </div>
      <div class="btn-row" style="gap:6px;">
        <span
          class="badge"
          :class="exceedsDisk || exceedsBudget ? 'badge-amber' : 'badge-emerald'"
          style="font-size:11.5px;"
        >
          {{ activeTier.short }} • ~{{ formatSize(activeMb) }}
        </span>
        <span v-if="freeSpaceGb > 0" class="badge badge-sky" style="font-size:11px;">
          {{ freeSpaceGb }} GB free
        </span>
      </div>
    </div>

    <!-- Budget Target Row -->
    <div class="btn-row" style="margin-bottom:8px;flex-wrap:wrap;gap:5px;">
      <span style="font-size:11px;color:var(--text-muted);margin-right:2px;">Max Size Budget:</span>
      <button
        v-for="[mb, lbl] in [[0,'Any'],[100,'100 MB'],[250,'250 MB'],[500,'500 MB'],[1024,'1 GB'],[2048,'2 GB'],[5120,'5 GB']]"
        :key="mb"
        class="chip teal"
        :class="{ active: budgetMb === mb }"
        style="padding:2px 8px;font-size:10.5px;"
        @click="applyBudgetPreset(mb)"
      >{{ lbl }}</button>
      <input
        v-model="customBudgetInput"
        class="input"
        type="number"
        min="10"
        placeholder="Custom MB"
        style="width:90px;padding:2px 6px;font-size:11px;"
        @change="applyCustomBudget"
        @keydown.enter="applyCustomBudget"
      />
    </div>

    <!-- 8 Quality Cards with Live Size -->
    <div style="display:grid;grid-template-columns:repeat(auto-fill, minmax(148px, 1fr));gap:6px;">
      <button
        v-for="t in QUALITY_TIERS"
        :key="t.id"
        @click="emit('update:modelValue', t.id)"
        :title="t.note"
        style="text-align:left;padding:6px 8px;border-radius:7px;cursor:pointer;background:var(--surface-row);border:1px solid var(--border);transition:border-color 0.15s;"
        :style="{
          borderColor: modelValue === t.id ? 'var(--emerald)' : (recommendedTier?.id === t.id ? 'var(--teal)' : (budgetMb > 0 && tierMb(t.id) > budgetMb ? 'var(--border)' : 'var(--border)')),
          opacity: (budgetMb > 0 && tracks.length && tierMb(t.id) > budgetMb) ? 0.52 : 1
        }"
      >
        <div style="display:flex;justify-content:space-between;align-items:center;gap:4px;">
          <strong style="font-size:11.5px;color:var(--text-main);">{{ t.short }}</strong>
          <span class="badge" :class="modelValue === t.id ? 'badge-emerald' : ''" style="font-size:9.5px;">
            {{ tracks.length ? `~${formatSize(tierMb(t.id))}` : `~${t.avgSongMb} MB/s` }}
          </span>
        </div>
        <div style="font-size:10px;color:var(--text-dim);margin-top:2px;">
          {{ t.kbps }} kbps • {{ t.mbPerMin }} MB/m
        </div>
      </button>
    </div>

    <!-- Honest Status / Warnings -->
    <div v-if="exceedsBudget && !recommendedTier && tracks.length" style="font-size:11px;color:var(--text-amber);margin-top:6px;">
      Even Opus 96 kbps (~{{ formatSize(tierMb('opus_96')) }}) exceeds your {{ formatSize(budgetMb) }} budget — uncheck some tracks or raise the budget.
    </div>
    <div v-else-if="exceedsBudget && recommendedTier" style="font-size:11px;color:var(--text-amber);margin-top:6px;">
      {{ activeTier.short }} (~{{ formatSize(activeMb) }}) exceeds your {{ formatSize(budgetMb) }} budget — best fit is <strong>{{ recommendedTier.short }}</strong> (~{{ formatSize(tierMb(recommendedTier.id)) }}).
    </div>
    <div v-else-if="exceedsDisk" style="font-size:11px;color:var(--text-crimson);margin-top:6px;">
      Warning: estimated size (~{{ formatSize(activeMb) }}) exceeds free disk space ({{ freeSpaceGb }} GB)!
    </div>
    <div v-if="activeTier.losslessContainer" style="font-size:10.5px;color:var(--text-dim);margin-top:5px;">
      Honest note: lossless web/local sources stay lossless; transcoding a lossy web stream (e.g. YouTube) to {{ activeTier.short }} wraps source audio in a lossless container without inventing extra source detail.
    </div>
  </div>
</template>
