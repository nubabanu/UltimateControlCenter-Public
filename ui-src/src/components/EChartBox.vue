<script setup>
import { ref, onMounted, onBeforeUnmount, watch } from 'vue';
import * as echarts from 'echarts/core';
import {
  BarChart,
  BoxplotChart,
  HeatmapChart,
  LineChart,
  PieChart,
  RadarChart,
  ScatterChart,
  TreemapChart
} from 'echarts/charts';
import {
  DatasetComponent,
  DataZoomComponent,
  GridComponent,
  LegendComponent,
  MarkLineComponent,
  MarkPointComponent,
  RadarComponent,
  TitleComponent,
  TooltipComponent,
  VisualMapComponent
} from 'echarts/components';
import { LabelLayout, UniversalTransition } from 'echarts/features';
import { CanvasRenderer } from 'echarts/renderers';

echarts.use([
  BarChart,
  BoxplotChart,
  HeatmapChart,
  LineChart,
  PieChart,
  RadarChart,
  ScatterChart,
  TreemapChart,
  DatasetComponent,
  DataZoomComponent,
  GridComponent,
  LegendComponent,
  MarkLineComponent,
  MarkPointComponent,
  RadarComponent,
  TitleComponent,
  TooltipComponent,
  VisualMapComponent,
  LabelLayout,
  UniversalTransition,
  CanvasRenderer
]);

const props = defineProps({
  option: { type: Object, required: true },
  height: { type: String, default: '310px' }
});

const emit = defineEmits(['pointClick']);
const el = ref(null);
let chart = null;
let ro = null;
let themeMo = null;

const LIGHT_COLOR_MAP = {
  '#171a1d': '#ffffff',
  '#1b1e20': '#f5f7f9',
  '#232629': '#eef1f4',
  '#31363b': '#d0d5da',
  '#3a4046': '#c5ccd2',
  '#4d555e': '#b8c0c8',
  '#eff0f1': '#232629',
  '#bdc3c7': '#4d565e',
  '#7f8c8d': '#636c74',
  'rgba(255,255,255,0.08)': 'rgba(35,38,41,0.10)',
  'rgba(255,255,255,0.06)': 'rgba(35,38,41,0.08)'
};

function adaptOptionForLightTheme(node) {
  if (typeof node === 'string') {
    const key = node.trim().toLowerCase();
    return LIGHT_COLOR_MAP[key] || node;
  }
  if (Array.isArray(node)) return node.map(adaptOptionForLightTheme);
  if (node && typeof node === 'object') {
    const out = {};
    for (const [k, v] of Object.entries(node)) {
      out[k] = typeof v === 'function' ? v : adaptOptionForLightTheme(v);
    }
    return out;
  }
  return node;
}

function render() {
  if (!el.value || !props.option) return;
  if (!chart) {
    chart = echarts.init(el.value, null, { renderer: 'canvas' });
    chart.on('click', params => emit('pointClick', params));
  }
  const isLight = document.documentElement.getAttribute('data-theme') === 'breeze-light';
  const textColor = getComputedStyle(document.documentElement).getPropertyValue('--text-muted').trim() || (isLight ? '#4d565e' : '#bdc3c7');
  const resolvedOpt = isLight ? adaptOptionForLightTheme(props.option) : props.option;
  chart.setOption({
    backgroundColor: 'transparent',
    textStyle: {
      fontFamily: '"Noto Sans", "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif',
      color: textColor
    },
    animationDuration: 420,
    animationEasing: 'cubicOut',
    ...resolvedOpt
  }, true);
}

onMounted(() => {
  render();
  if (typeof ResizeObserver !== 'undefined' && el.value) {
    ro = new ResizeObserver(() => chart?.resize());
    ro.observe(el.value);
  }
  if (typeof MutationObserver !== 'undefined') {
    themeMo = new MutationObserver(() => render());
    themeMo.observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
  }
});

watch(() => props.option, () => render(), { deep: false });

onBeforeUnmount(() => {
  ro?.disconnect();
  themeMo?.disconnect();
  chart?.dispose();
  chart = null;
});
</script>

<template>
  <div ref="el" :style="{ width: '100%', height }"></div>
</template>
