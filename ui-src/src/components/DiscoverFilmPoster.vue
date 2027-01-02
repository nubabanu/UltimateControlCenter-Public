<script setup>
import { ref, watch } from 'vue';
import { api } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const props = defineProps({ film: { type: Object, required: true } });
const src = ref('');
const placeholder = ref(null);
const attempted = ref(false);

watch([
  () => props.film.imdbId, () => props.film.title, () => props.film.year, () => props.film.posterUrl
], () => {
  src.value = props.film.posterUrl?.trim() || '';
  attempted.value = false;
}, { immediate: true });

// Only look up missing or failed artwork near the viewport. A late reply for
// a previous search must never replace a different film's poster.
watch([placeholder, () => props.film.imdbId, () => props.film.title, () => props.film.year],
  ([element, imdbId, title, year], _, onCleanup) => {
    if (!element || attempted.value) return;
    const controller = new AbortController();
    const observer = new IntersectionObserver(async entries => {
      if (controller.signal.aborted || !entries.some(entry => entry.isIntersecting)) return;
      observer.disconnect();
      attempted.value = true;
      try {
        const result = await api('/api/discover/film-poster', {
          imdbId: String(imdbId || ''), title, year: Number(year) || 0
        }, { signal: controller.signal });
        if (!controller.signal.aborted && result?.posterUrl) src.value = result.posterUrl;
      } catch { /* Leave the title visible when offline. */ }
    }, { rootMargin: '240px' });
    observer.observe(element);
    onCleanup(() => { observer.disconnect(); controller.abort(); });
  }, { flush: 'post' });
</script>

<template>
  <img v-if="src" :key="src" class="poster-img" loading="lazy" :src="src" :alt="film.title" @error="src = ''" />
  <div v-else ref="placeholder" class="poster-img film-poster-placeholder" data-no-i18n>
    <BreezeIcon name="film" :size="30" />
    <span>{{ film.title }}</span>
    <small v-if="film.year">{{ film.year }}</small>
  </div>
</template>

<style scoped>
.film-poster-placeholder {
  display:flex; flex-direction:column; align-items:center; justify-content:center;
  gap:8px; padding:16px; text-align:center; font-weight:700; overflow-wrap:anywhere;
  background:linear-gradient(145deg,var(--bg-input),var(--bg-oled)); color:var(--text-main);
}
.film-poster-placeholder small { color:var(--text-muted); }
</style>
