<script setup>
import { onMounted, onUnmounted, ref, watch } from 'vue';
import { confirmState, resolveConfirmModal } from '../composables/useConfirm';
import BreezeIcon from './BreezeIcon.vue';

const box=ref(null);
let returnFocus;
watch(()=>confirmState.open,open=>{
  if(open){
    returnFocus=document.activeElement;
    const buttons=box.value?.querySelectorAll('[data-confirm-buttons] button');
    buttons?.[confirmState.danger?0:1]?.focus({preventScroll:true});
  } else if(returnFocus?.isConnected) returnFocus.focus({preventScroll:true});
},{flush:'post'});

function onKey(e) {
  if (!confirmState.open) return;
  if(e.key==='Tab' && box.value){
    const controls=[...box.value.querySelectorAll('button:enabled')];
    const index=controls.indexOf(document.activeElement);
    e.preventDefault();
    e.stopPropagation();
    controls[(index+(e.shiftKey?-1:1)+controls.length)%controls.length]?.focus();
  } else if (e.key === 'Escape') {
    e.preventDefault();
    e.stopPropagation();
    resolveConfirmModal(false);
  } else if (e.key === 'Enter' || e.key===' ') {
    e.stopPropagation();
    if(e.repeat || !box.value?.contains(e.target) || !e.target?.closest?.('button')) e.preventDefault();
  }
}

onMounted(() => window.addEventListener('keydown', onKey, true));
onUnmounted(() => window.removeEventListener('keydown', onKey, true));
</script>

<template>
  <div
    v-if="confirmState.open"
    class="modal-backdrop"
    style="z-index: 1350; backdrop-filter: blur(8px);"
    @click.self="resolveConfirmModal(false)"
  >
    <div
      class="modal-box"
      :class="confirmState.danger ? 'accent-rose' : 'accent-cyan'"
      style="max-width: 490px; border-width: 1px; background: color-mix(in srgb, var(--bg-card) 92%, transparent); box-shadow: 0 22px 60px rgba(0, 0, 0, 0.72);"
      ref="box"
      :aria-label="confirmState.title"
      aria-describedby="confirmation-body"
      role="alertdialog"
      aria-modal="true"
    >
      <div style="display:flex;align-items:center;gap:10px;margin-bottom:10px;">
        <span
          style="width:32px;height:32px;border-radius:8px;display:inline-flex;align-items:center;justify-content:center;flex-shrink:0;"
          :style="confirmState.danger
            ? 'background:var(--rose-dim);color:var(--text-rose);border:1px solid var(--rose);'
            : 'background:var(--accent-dim);color:var(--text-cyan);border:1px solid var(--accent);'"
        >
          <BreezeIcon :name="confirmState.danger ? 'alert-triangle' : 'check-circle'" :size="17" />
        </span>
        <h3 style="margin:0;font-size:15.5px;font-weight:800;color:var(--text-main);flex:1;">
          {{ confirmState.title }}
        </h3>
        <button class="btn btn-sm btn-rose" @click="resolveConfirmModal(false)" title="Close (Esc)">
          <BreezeIcon name="x" :size="13" />
        </button>
      </div>

      <p id="confirmation-body" style="font-size:13px;line-height:1.55;color:var(--text-muted);white-space:pre-wrap;overflow-wrap:anywhere;max-height:48vh;overflow:auto;margin:0 0 16px 0;">
        {{ confirmState.message }}
      </p>

      <div data-confirm-buttons class="btn-row" style="justify-content:flex-end;gap:8px;">
        <button class="btn btn-teal" @click="resolveConfirmModal(false)">
          {{ confirmState.cancelText }}
        </button>
        <button
          class="btn"
          :class="confirmState.danger ? 'btn-rose btn-solid' : 'btn-emerald btn-solid'"
          @click="resolveConfirmModal(true)"
        >
          <BreezeIcon :name="confirmState.danger ? 'trash' : 'check'" :size="13" />
          {{ confirmState.confirmText }}
        </button>
      </div>
    </div>
  </div>
</template>
