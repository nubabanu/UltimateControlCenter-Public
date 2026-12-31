<script setup>
import { computed } from 'vue';
import { openExternalUrl } from '../stores/appStore';

const props = defineProps({
  score: { type: Number, default: 0 },
  url: { type: String, default: '' },
  reviews: { type: Number, default: 0 },
  labelPrefix: { type: String, default: 'MC' }
});

const tierClass = computed(() => {
  if (props.score >= 75) return 'mc-green';
  if (props.score >= 50) return 'mc-yellow';
  return 'mc-red';
});

function handleClick(ev) {
  if (!props.url) return;
  ev.stopPropagation();
  openExternalUrl(props.url);
}
</script>

<template>
  <span
    v-if="score > 0"
    class="mc-badge"
    :class="tierClass"
    :title="`Official Metacritic Metascore: ${score}/100${reviews ? ` (${reviews} critic reviews)` : ''} — Click to open Metacritic`"
    @click="handleClick"
  >
    {{ labelPrefix }} {{ score }}
  </span>
</template>
