<script setup>
import { ref, watch, computed, onMounted } from 'vue';
import { api, notify } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import { requestDlc, reviewFiles, inspectReceipt, settings, updated, notes, manualEvents, note, remember, persist, syncPolicy, policy } from '../composables/dlcActions';
const props = defineProps({ game: Object, data: Object });
const emit = defineEmits(['refresh']);
const section = ref('Catalog');
const filter = ref('');
const scope = ref('All');
const panel = ref('Steam');
const custom = ref('');
const activity = ref({});
const busy = ref(false);
const limit = ref(40);
const query = computed(() => encodeURIComponent(props.game?.name || ''));
const routes = computed(() => ({
  Steam: [props.data?.steam?.allDlcStoreUrl || 'https://store.steampowered.com/search/?term=' + query.value, 'Request downloads below. Check Library → Properties → DLC in Steam.'],
  GOG: ['https://www.gog.com/account', 'Open your library, choose a game and expand offline backup installers for DLC downloads. In Galaxy use Manage installation → Configure → DLC.'],
  Epic: ['https://store.epicgames.com/en-US/browse?q=' + query.value, 'In Epic Games Launcher open Library → … → Manage Add-ons. Local evidence comes from Epic and Legendary manifests.'],
  EA: ['https://www.ea.com/games', 'EA app → Library → select your game → Manage add-ons. Look for Download on owned content.'],
  Ubisoft: ['https://store.ubisoft.com/', 'Select the game in Ubisoft Connect. Review its owned add-ons and installation options.'],
  Xbox: ['https://www.xbox.com/en-US/search?q=' + query.value, 'Use Manage in the Xbox app or Library in Microsoft Store for account downloads.'],
  'Battle.net': ['https://shop.battle.net/', 'Use the game installation options in Battle.net.'],
  Rockstar: ['https://store.rockstargames.com/', 'Review the account library in Rockstar Games Launcher.'],
  'Other store': [custom.value.trim(), 'Open a publisher’s HTTPS library or download page. No login links, keys, or signed URLs.']
}));
const products = computed(() => {
  const d = props.data;
  if (!d) return [];
  return [
    ...(d.steam?.items || []).map(x => ({ ...x, store: 'Steam', key: 'Steam/' + x.appId, parentSteamAppId: d.steamAppId, gameDir: props.game?.dir || '', hint: x.depotDetected ? 'Depot match · unverified' : 'No depot match' })),
    ...(d.gog?.items || []).map(x => ({ ...x, store: 'GOG', key: 'GOG/' + x.id, hint: x.installed ? 'Local manifest' : 'No manifest match' })),
    ...(d.epic?.catalogAddons || []).map(x => ({ ...x, store: 'Epic', key: 'Epic/' + x.appName, name: x.name || x.appName, hint: x.installed ? 'Local manifest' : 'Catalog only' }))
  ];
});
const shown = computed(() => products.value.filter(p =>
  (!filter.value || [p.name,p.store,p.key].join(' ').toLowerCase().includes(filter.value.toLowerCase())) &&
  (scope.value === 'All' || (scope.value === 'Free' && p.isFree) || (scope.value === 'Reported owned' && notes[p.key]?.ownership === 'Owned') || scope.value === p.store)
));
const restoresOnly = ref(false);
onMounted(() => run(() => syncPolicy()));
const events = computed(() => restoresOnly.value ? activity.value.reversible || [] : [...(activity.value.deliveries || []), ...(activity.value.changes || []), ...manualEvents.value]
  .sort((a,b) => Date.parse(b.at) - Date.parse(a.at)).slice(0, Math.min(2000, Math.max(1, Number(settings.take) || 100))));
watch(settings, () => persist('options', settings));
watch([filter, scope, () => props.data], () => { limit.value = 40; });
watch(() => props.game, g => {
  const source = String(g?.source || '').toLowerCase();
  panel.value = Object.keys(routes.value).find(x => source.includes(x.toLowerCase())) || 'Steam';
}, { immediate: true });
async function reload() {
  try { activity.value = await api('/api/dlc-integrity/activity?take=' + Math.max(1, Math.min(2000, Math.trunc(Number(settings.take) || 100)))); }
  catch { notify('DLC activity could not be loaded.', true); }
}
watch([updated, section], () => { if (section.value === 'Activity') reload(); });
async function run(action) {
  if (busy.value) return;
  busy.value = true;
  try { await action(); } catch (e) { notify(e?.message || 'DLC action failed.', true); }
  finally { busy.value = false; }
}
async function visit(target, label, external = false) {
  let url;
  try { url = new URL(target); } catch { notify('Enter a valid HTTPS address.', true); return; }
  if (url.protocol !== 'https:' || url.username || url.password || url.port || url.hash ||
    (external ? url.search : !['store.steampowered.com','www.gog.com','gog.com','store.epicgames.com','www.ea.com','store.ubisoft.com','www.xbox.com','shop.battle.net','store.rockstargames.com'].includes(url.hostname))) {
    notify('Use an HTTPS store page without credentials or private links.', true); return;
  }
  if ((external || settings.confirm) && !await askConfirm({ title: 'Review store destination', message: url.href, confirmText: 'Open page' })) return;
  try {
    const r = await api('/api/games/action', { action: 'openUrl', url: url.href });
    if (r?.ok === false) throw new Error(r.message || 'Store page could not be opened.');
    remember(label + ' · page requested on ' + url.hostname + ' · no installation verified');
  } catch (e) { remember(label + ' · page request failed'); throw e; }
}
function mark(p, field, value) { note(p.key, field, value, p.store + ' · ' + p.name); }
async function undo(row) {
  if (await reviewFiles({ id: row.id }, true)) emit('refresh');
}
</script>
<template>
  <div class="card dlc-dash">
    <div class="btn-row flow">
      <strong>DLC dashboard</strong>
      <button v-for="name in ['Catalog','Launchers','Activity','Settings']" :key="name" class="btn btn-sm" :class="section === name ? 'btn-teal' : ''" :aria-pressed="section === name" @click="section = name">{{ name }}</button>
    </div>
    <p v-if="policy.saving" role="status">Saving request preference… Steam requests paused.</p>
    <p v-else-if="policy.error" role="alert">Could not verify the saved preference. Dashboard requests paused. <button class="btn btn-sm" @click="run(() => syncPolicy())">Reload preference</button></p>
    <template v-if="section === 'Catalog'">
      <p v-if="data?.ok && !data.verifiedFolder" role="status" style="color:var(--text-amber)">Catalog lookup only. No Steam manifest matched this game folder. Confirm the game and edition in your launcher.</p>
      <p v-if="data?.summary?.steamCoverage">Steam · {{ data.summary.steamCoverage }} · {{ data.summary.metadataCount }}/{{ data.summary.totalSteamDlcs }} details · {{ data.summary.cachedCount }} cached. GOG · {{ data.summary.gogCoverage }}. Cross-store results may belong to another edition.</p>
      <details v-if="data?.localEvidence?.length" style="margin-bottom:8px">
        <summary>{{ data.localEvidence.length }} Steam depot numbers match cached add-on names</summary>
        <div v-for="match in data.localEvidence" :key="match.id">{{ match.name }} · {{ match.id }}</div>
      </details>
      <p>Ownership is unknown until checked in your store. Your reports are local notes. Depot numbers and files are separate evidence.</p>
      <div v-if="products.length" class="btn-row flow">
        <input v-model="filter" class="input" placeholder="Find an add-on or ID" aria-label="Filter add-ons" />
        <select v-model="scope" class="select" aria-label="Catalog filter"><option v-for="f in ['All','Free','Reported owned','Steam','GOG','Epic']" :key="f">{{ f }}</option></select>
        <span>{{ shown.length }} of {{ products.length }}</span>
      </div>
      <div v-if="products.length" class="ledger">
        <article v-for="p in shown.slice(0,limit)" :key="p.key" class="entry">
          <div class="description">
            <strong>{{ p.name }}</strong>
            <p>{{ p.store }} · {{ p.isFree ? 'Free' : p.price || 'Check price' }} · {{ p.hint }}</p>
            <small v-if="settings.details">{{ p.key }} · {{ notes[p.key]?.at ? 'Reported ' + new Date(notes[p.key].at).toLocaleString() : 'No account verification' }}</small>
          </div>
          <div class="btn-row flow">
            <label>Ownership
              <select class="select" :value="notes[p.key]?.ownership || 'Unknown'" @change="mark(p,'ownership',$event.target.value)">
                <option>Unknown</option><option>Owned</option><option>Not owned</option>
              </select>
            </label>
            <label>My install check
              <select class="select" :value="notes[p.key]?.installation || 'Unverified'" @change="mark(p,'installation',$event.target.value)">
                <option>Unverified</option><option>Installed</option><option>Missing</option>
              </select>
            </label>
            <button v-if="p.store === 'Steam' && data?.verifiedFolder" class="btn btn-sm" :disabled="busy" @click="run(() => inspectReceipt(p.parentSteamAppId,p.appId,p.gameDir))">Check manifest</button>
            <button v-if="p.store === 'Steam' && data?.verifiedFolder && settings.destination !== 'Store only' && (p.isFree || notes[p.key]?.ownership === 'Owned')" class="btn btn-sm btn-emerald" :disabled="busy" @click="run(() => requestDlc({ ...p, reportedOwned: !p.isFree }))">Request download</button>
            <button class="btn btn-sm btn-indigo" :disabled="busy" @click="run(() => visit(p.store === 'GOG' && notes[p.key]?.ownership === 'Owned' ? routes.GOG[0] : p.storeUrl || routes[p.store][0],p.name))">{{ p.store === 'GOG' && notes[p.key]?.ownership === 'Owned' ? 'Library downloads' : 'Store' }}</button>
          </div>
        </article>
        <button v-if="shown.length > limit" class="btn btn-sm" @click="limit += 40">Show more</button>
      </div>
      <p v-else>{{ data ? 'No catalog results. Check the local evidence below or choose Launchers.' : 'Select a game above to inspect its catalog, or open Launchers for another store.' }}</p>
    </template>
    <template v-else-if="section === 'Launchers'">
      <div class="btn-row flow"><button v-for="(_,name) in routes" :key="name" class="btn btn-sm" :class="panel === name ? 'btn-teal' : ''" @click="panel = name">{{ name }}</button></div>
      <p>{{ routes[panel][1] }}</p>
      <input v-if="panel === 'Other store'" v-model="custom" class="input" placeholder="https://publisher.example/library" aria-label="Other store URL" />
      <div class="btn-row flow"><button class="btn btn-sm btn-indigo" :disabled="busy || !routes[panel][0]" @click="run(() => visit(routes[panel][0], panel, panel === 'Other store'))">Open {{ panel }} page</button>
        <span>{{ panel === 'Steam' ? 'Catalog requests available in Steam' : 'Manual download through the store' }}</span>
      </div>
      <small v-if="settings.details && panel !== 'Other store'">{{ routes[panel][0] }}</small>
    </template>
    <template v-else-if="section === 'Settings'">
      <div class="btn-row flow">
        <label><input v-model="settings.confirm" type="checkbox" /> Confirm single free requests and store pages</label>
        <label><input v-model="settings.details" type="checkbox" /> Technical details</label>
        <label><input v-model="settings.autoCheck" type="checkbox" /> Recheck single Steam requests with known base game</label>
        <label>Recheck after (seconds)<input v-model.number="settings.delay" class="input" type="number" min="10" max="600" /></label>
        <label>Requests per approval<input v-model.number="settings.batch" class="input" type="number" min="1" max="20" /></label>
        <label>Recent rows<input v-model.number="settings.take" class="input" type="number" min="1" max="2000" /></label>
        <label>Steam requests (all panels and AI)<select :value="settings.destination" class="select" :disabled="busy || policy.saving" @change="run(() => syncPolicy($event.target.value))"><option>Ask Steam</option><option>Store only</option></select></label>
      </div>
      <p v-if="!policy.saving && !policy.error" role="status">Saved on this device · {{ settings.destination }}</p>
      <p>Rechecks run once while UCC stays open. Batches, user-reported licenses and local file changes always require review. Verified backups are mandatory for file changes. Store purchases and downloads stay under launcher control.</p>
    </template>
    <template v-else>
      <div class="btn-row flow"><button class="btn btn-sm" @click="reload">Refresh activity</button><label><input v-model="restoresOnly" type="checkbox" /> All restorable changes</label><small v-if="settings.details">{{ activity.directory }}</small></div>
      <p v-if="!events.length">No recorded requests or changes yet.</p>
      <div v-else class="ledger">
        <article v-for="(row,i) in events" :key="i" class="entry">
          <div class="description">
            <strong>{{ row.title || row.name || row.store || 'Local note' }} {{ row.state || '' }}</strong>
            <p>{{ new Date(row.at).toLocaleString() }} · {{ row.detail }}</p>
            <small v-if="settings.details">{{ row.target || row.root }} {{ row.id }} {{ row.gameDir || '' }}</small>
            <div v-if="row.files && settings.details" class="files"><div v-for="f in row.files" :key="f.from">{{ f.from }} → {{ f.to }} · {{ f.bytes }} bytes · SHA-256 {{ f.sha256 }}</div></div>
          </div>
          <button v-if="row.files && ['Applied','Interrupted'].includes(row.state)" class="btn btn-sm btn-amber" :disabled="busy" @click="run(() => undo(row))">Review restore</button>
          <button v-if="row.parent && row.gameDir" class="btn btn-sm" :disabled="busy" @click="run(() => inspectReceipt(row.parent,row.id,row.gameDir))">Check again</button>
        </article>
      </div>
    </template>
  </div>
</template>
<style scoped>
.dlc-dash{display:grid;grid-template-columns:minmax(0,1fr);gap:10px;margin-bottom:12px;border-top:2px solid var(--text-emerald);font-size:12px}
.dlc-dash .flow,.entry{display:flex;flex-wrap:wrap;align-items:center;gap:8px}
.dlc-dash .flow>strong{margin-right:auto;font-size:14px}
.ledger{max-height:420px;overflow:auto}
.entry{padding:10px 4px;border-top:1px solid var(--border)}
.description{flex:1 1 220px;min-width:0;overflow-wrap:anywhere}
.dlc-dash p,.dlc-dash small{color:var(--text-muted);margin:3px 0;overflow-wrap:anywhere}
.dlc-dash label{display:grid;gap:4px;font-size:11px}
.dlc-dash label:has([type=checkbox]){display:flex;align-items:center}
.dlc-dash :is(input[type=number],select){width:auto;max-width:180px}
.files{font:11px/1.6 monospace;overflow-wrap:anywhere}
</style>
