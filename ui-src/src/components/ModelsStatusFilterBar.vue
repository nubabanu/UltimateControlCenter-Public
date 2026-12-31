<template>
  <div class="models-filter-bar" data-testid="models-filter-bar">
    <input
      data-testid="input-models-filter"
      class="filter-input"
      placeholder="Filter models or notes..."
      :value="props.search"
      @input="emit('update:search', $event.target.value)"
    />
    <label class="online-only-label" data-testid="chk-models-online-only">
      <input
        type="checkbox"
        :checked="props.onlineOnly"
        @change="emit('update:onlineOnly', $event.target.checked)"
      />
      Online only
    </label>
    <span
      data-testid="models-online-count"
      class="dev-pill"
      :class="onlineCount > 0 ? 'dev-pill-ok' : 'dev-pill-err'"
    >{{ onlineCount }}/{{ totalCount }} Online</span>
  </div>
</template>

<script setup>
import { computed } from 'vue';

const props = defineProps({
  models: {
    type: Object,
    default: () => ({}),
  },
  search: {
    type: String,
    default: '',
  },
  onlineOnly: {
    type: Boolean,
    default: false,
  },
});

const emit = defineEmits(['update:search', 'update:onlineOnly']);

const totalCount = computed(() => Object.keys(props.models || {}).length);
const onlineCount = computed(() =>
  Object.values(props.models || {}).filter((v) => Boolean(v?.online)).length
);
</script>

<style scoped>
.models-filter-bar {
  display: flex;
  align-items: center;
  gap: 8px;
  background: var(--bg-card, #232629);
  border: 1px solid var(--border, #31363b);
  padding: 5px 8px;
  border-radius: var(--radius-sm, 4px);
  color: var(--text-main, #eff0f1);
  grid-column: 1 / -1;
}
.filter-input {
  flex: 1;
  min-width: 120px;
  padding: 3px 7px;
  font-size: 11.5px;
  background: var(--bg-panel, #1b1e20);
  border: 1px solid var(--border, #31363b);
  border-radius: var(--radius-sm, 4px);
  color: var(--text-main, #eff0f1);
}
.filter-input::placeholder {
  color: var(--text-muted, #bdc3c7);
}
.online-only-label {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: 11.5px;
  color: var(--text-muted, #bdc3c7);
  cursor: pointer;
  white-space: nowrap;
}
.dev-pill {
  padding: 2px 7px;
  border-radius: var(--radius-sm, 4px);
  border: 1px solid var(--border, #31363b);
  background: var(--bg-panel, #1b1e20);
  font-size: 11px;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}
.dev-pill-ok {
  color: var(--text-emerald, #6ee7b7);
}
.dev-pill-err {
  color: var(--text-crimson, #fca5af);
}
</style>
