<script setup>
import { ref, computed, onMounted } from 'vue';
import { api, notify, navigateToFeature } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';

const emit = defineEmits(['backups']);
const local = ref(null);
const dependencies = ref(null);
const services = ref(null);
const snapshots = ref([]);
const pending = ref('');
const errors = ref([]);
const tools = computed(() => dependencies.value?.items || []);
const broken = computed(() => tools.value.filter(t => t.installed && (!t.binaryVerified || !t.configured)));
const optional = computed(() => tools.value.filter(t => !t.installed));
const offline = computed(() => (services.value?.items || []).filter(t => t.configured && t.status !== 'healthy'));
const faults = computed(() => [...(local.value?.invalid || []), ...(local.value?.missing || [])]);

async function run(action, fn) {
  if (pending.value) return;
  pending.value = action;
  try { await fn(); }
  catch (error) { notify(error?.message || 'Check failed. Try again.', true); }
  finally { pending.value = ''; }
}
async function scan() {
  errors.value = [];
  const checks = [
    ['Local files', '/api/maintenance/health', local, undefined],
    ['Dependencies', '/api/maintenance/dependencies', dependencies, undefined],
    ['Settings backups', '/api/system-control/checkpoints', snapshots, undefined],
    ['Connections', '/api/system-control/connections/test-all', services, {}]
  ];
  await Promise.all(checks.map(async ([name, path, target, payload]) => {
    try {
      const result = await api(path, payload);
      if (!result || result.ok === false) throw new Error(name);
      target.value = name === 'Settings backups' ? result.items : result;
    } catch { target.value = name === 'Settings backups' ? [] : null; errors.value.push(name); }
  }));
}
function safeStart() {
  run('safe', async () => {
    const enabled = !local.value.safeNext;
    if (enabled && !(await askConfirm('Open Safe Mode on the next launch? Exit UCC completely from the tray, then reopen it.'))) return;
    const r = await api('/api/maintenance/safe-start', { enabled });
    if (!r?.ok) throw new Error(r?.message);
    local.value.safeNext = r.safeNext;
    notify(enabled ? 'Safe Mode scheduled for the next launch.' : 'Normal startup restored.');
  });
}
function backup() {
  run('backup', async () => {
    const r = await api('/api/system-control/checkpoints/create', { label: 'Manual settings backup' });
    if (!r?.ok) throw new Error(r?.message);
    notify(r.message);
    snapshots.value = (await api('/api/system-control/checkpoints')).items || [];
  });
}
onMounted(() => run('scan', scan));
</script>

<template>
  <section class="health" data-testid="system-health" :aria-busy="!!pending">
    <header>
      <div>
        <h2>System Health</h2>
        <small v-if="local">{{ local.version }} · {{ new Date(local.checkedAt).toLocaleTimeString() }}</small>
      </div>
      <button class="btn btn-cyan" :disabled="!!pending" @click="run('scan', scan)">{{ pending === 'scan' ? 'Checking…' : 'Run checks' }}</button>
    </header>
    <p v-if="errors.length" role="alert">Checks unavailable · {{ errors.join(', ') }}</p>
    <div class="grid">
      <article class="card" :class="{ warn: faults.length }">
        <h3>Configuration</h3>
        <strong>{{ local ? (faults.length ? faults.length + ' files need attention' : 'Files look healthy') : '—' }}</strong>
        <ul v-if="faults.length"><li v-for="name in faults" :key="name">{{ name }}</li></ul>
        <p>Checks the app files and saved settings for missing assets or invalid JSON.</p>
      </article>
      <article class="card" :class="{ warn: broken.length }">
        <h3>Dependencies</h3>
        <strong>{{ dependencies ? dependencies.installedCount + ' / ' + dependencies.totalCount + ' installed' : '—' }}</strong>
        <ul v-if="broken.length"><li v-for="t in broken" :key="t.id">{{ t.name }} · {{ !t.binaryVerified ? 'Check binary' : 'Setup incomplete' }}</li></ul>
        <details v-if="optional.length"><summary>{{ optional.length }} optional tools missing</summary><p>{{ optional.map(t => t.name).join(' · ') }}</p></details>
        <button class="btn btn-sm btn-cyan" @click="navigateToFeature({ tab: 'tab-setup' })">Open setup</button>
      </article>
      <article class="card" :class="{ warn: offline.length }">
        <h3>Connected services</h3>
        <strong>{{ services ? services.healthyCount + ' / ' + services.configuredCount + ' online' : '—' }}</strong>
        <ul v-if="offline.length"><li v-for="t in offline" :key="t.id">{{ t.name }} · {{ t.status }}</li></ul>
        <p>Only configured services count toward this total.</p>
      </article>
    </div>
    <div class="grid recovery">
      <article class="card">
        <h3>Backup and restore</h3>
        <p>UCC keeps manual backups and up to 30 automatic snapshots. It saves one before major display, GPU, input and update changes. Restoring settings does not undo Windows or driver changes.</p>
        <p v-if="snapshots.length">{{ snapshots[0].label }} · {{ new Date(snapshots[0].createdAtIso).toLocaleString() }}</p>
        <footer>
          <button class="btn btn-sm btn-emerald" :disabled="!!pending" @click="backup">Back up now</button>
          <button class="btn btn-sm btn-cyan" @click="emit('backups')">Browse and restore ({{ snapshots.length }})</button>
        </footer>
      </article>
      <article class="card">
        <h3>Safe Mode</h3>
        <p>Start the recovery window without plug-ins, background watchers or network connections. If UCC cannot open, run <code>UltimateControlCenter.exe --safe-mode</code>.</p>
        <button class="btn btn-sm btn-amber" :disabled="!!pending || !local" @click="safeStart">{{ local?.safeNext ? 'Cancel Safe Mode' : 'Use Safe Mode next launch' }}</button>
      </article>
    </div>
  </section>
</template>

<style scoped>
.health { display:grid; gap:14px; padding:4px 0 16px; }
header, footer { display:flex; align-items:center; gap:8px; flex-wrap:wrap; }
header { justify-content:space-between; }
h2,h3,p { margin:0; }
h2 { font-size:21px; }
h3 { font-weight:600; font-size:14px; }
.grid { display:grid; grid-template-columns:repeat(auto-fit,minmax(min(224px,100%),1fr)); gap:12px; }
.recovery { grid-template-columns:repeat(auto-fit,minmax(min(320px,100%),1fr)); }
article.card { margin:0; display:flex; flex-direction:column; gap:12px; align-items:flex-start; min-width:0; overflow-wrap:anywhere; }
p,small,details,li { font-size:12px; line-height:1.55; color:var(--text-muted,inherit); }
strong { font-size:18px; color:var(--emerald); font-variant-numeric:tabular-nums; }
.warn strong, [role=alert] { color:var(--amber); }
ul { padding-left:16px; margin:0; max-height:120px; overflow:auto; }
button,summary { cursor:pointer; }
footer { margin-top:auto; }
</style>
