<script setup>
import PerformanceDriversPanel from '../components/PerformanceDriversPanel.vue';
import BreezeIcon from '../components/BreezeIcon.vue';
import { switchTab } from '../stores/appStore';
</script>

<template>
  <section class="view-pane">
    <div class="section-header">
      <div>
        <h1 class="section-title">Drivers, Firmware, BIOS Readiness &amp; Package Updates</h1>
        <p class="section-desc">
          Dedicated hardware driver &amp; software update center — official Windows Update WHQL drivers, Microsoft Update Catalog signed <code>.cab</code> patching, Day-1 GPU/Chipset/NVMe vendor updaters, Device Manager problem diagnostics, and WinGet package upgrades (cleanly separated from Performance &amp; Benchmarks).
        </p>
      </div>
      <div class="btn-row">
        <button class="btn btn-sm btn-copper" @click="switchTab('tab-perf')">
          <BreezeIcon name="zap" :size="13" /> Open Performance &amp; Benchmarks Lab →
        </button>
      </div>
    </div>

    <PerformanceDriversPanel view-mode="drivers" />
  </section>
</template>
