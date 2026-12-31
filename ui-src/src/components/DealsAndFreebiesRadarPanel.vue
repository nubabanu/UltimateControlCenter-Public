<script setup>
import { ref, computed, onMounted } from 'vue';
import { api, notify, openExternalUrl } from '../stores/appStore';
import BreezeIcon from './BreezeIcon.vue';

const cfgState = ref(null);
const radar = ref(null);
const loading = ref(false);
const showCfg = ref(false);
const dealQuery = ref('');
const hideOwnedInRadar = ref(false);

const radarFilterCount = computed(() =>
  (dealQuery.value.trim() ? 1 : 0) +
  (hideOwnedInRadar.value ? 1 : 0)
);

function clearAllRadarFilters() {
  dealQuery.value = '';
  hideOwnedInRadar.value = false;
}

const filteredFreebies = computed(() => {
  const list = radar.value?.freebies || [];
  const q = dealQuery.value.trim().toLowerCase();
  return list.filter(f => {
    if (hideOwnedInRadar.value && f.alreadyOwnedInHousehold) return false;
    if (q && !`${f.title || ''} ${f.store || ''} ${f.status || ''}`.toLowerCase().includes(q)) return false;
    return true;
  });
});

const filteredWishlistDeals = computed(() => {
  const list = radar.value?.wishlistDeals || [];
  const q = dealQuery.value.trim().toLowerCase();
  return list.filter(w => {
    if (hideOwnedInRadar.value && w.alreadyOwnedOnAnotherLauncher) return false;
    if (q && !`${w.title || ''} ${w.ownerProfile || ''} ${w.ownedNote || ''}`.toLowerCase().includes(q)) return false;
    return true;
  });
});

async function loadCfg() {
  try {
    const r = await api('/api/ecosystem/media-deals/config');
    if (r?.ok) cfgState.value = r;
  } catch {}
}

async function loadRadar(force = false) {
  if (loading.value) return;
  loading.value = true;
  try {
    const r = await api(`/api/ecosystem/deals/radar?force=${force ? '1' : '0'}`);
    if (r?.ok) radar.value = r;
  } finally { loading.value = false; }
}

async function saveCfg() {
  if (!cfgState.value?.config) return;
  const r = await api('/api/ecosystem/media-deals/config', cfgState.value.config);
  if (r?.ok) {
    cfgState.value = r;
    notify('Saved Freebies & Wishlist Deal Radar settings.');
    await loadRadar(true);
  }
}

onMounted(() => { loadCfg(); loadRadar(false); });
</script>

<template>
  <div class="card accent-emerald">
    <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:10px;">
      <div>
        <div style="font-weight:700;font-size:15px;">Free Games, Multi-Account Steam Wishlist &amp; Historical-Low Deal Radar</div>
        <div style="font-size:12px;opacity:.8;">
          Tracks weekly free Epic / Steam / GOG / PC giveaways + wishlists across all Household Steam profiles with Duplicate-Buy Guard &amp; automatic offline cache fallback.
        </div>
      </div>
      <div class="btn-row">
        <button class="btn btn-sm btn-emerald" :disabled="loading" @click="loadRadar(true)">{{ loading ? 'Refreshing…' : 'Refresh Live Feeds' }}</button>
        <button class="btn btn-sm btn-amber" @click="showCfg = !showCfg">{{ showCfg ? 'Hide Feed Toggles' : 'Feed Toggles, ITAD & Steam IDs' }}</button>
      </div>
    </div>

    <div v-if="showCfg && cfgState?.config" class="sub-box" style="margin-bottom:10px;font-size:12px;">
      <div style="display:flex;flex-wrap:wrap;gap:12px;margin-bottom:8px;">
        <label><input type="checkbox" v-model="cfgState.config.dealsRadarEnabled" /> Radar Enabled</label>
        <label><input type="checkbox" v-model="cfgState.config.enableEpicFreebies" /> Epic Weekly Freebies (Zero Key)</label>
        <label><input type="checkbox" v-model="cfgState.config.enableGamerPowerFreebies" /> GamerPower PC Freebies (Zero Key)</label>
        <label><input type="checkbox" v-model="cfgState.config.enableSteamWishlist" /> Multi-Account Steam Wishlists</label>
        <label><input type="checkbox" v-model="cfgState.config.enableCheapSharkDeals" /> CheapShark Lowest Prices</label>
        <label><input type="checkbox" v-model="cfgState.config.enableItadHistoricalLows" /> IsThereAnyDeal Historical Lows</label>
        <label><input type="checkbox" v-model="cfgState.config.autoCheckFreebiesEnabled" /> Auto-Check Freebies Background Watcher</label>
        <label><input type="checkbox" v-model="cfgState.config.notifyOnNewFreebies" /> Notify on New Freebies</label>
      </div>
      <div style="display:grid;grid-template-columns:1fr 1fr auto auto;gap:8px;align-items:center;">
        <input v-model="cfgState.config.customSteamIdsCsv" class="inp" placeholder="Extra SteamID64s OR Vanity Names/URLs (comma-separated)" />
        <input v-model="cfgState.config.itadApiKey" type="password" class="inp" :placeholder="cfgState.config.hasItadApiKey ? 'ITAD API Key saved (••••••••)' : 'Optional IsThereAnyDeal API Key'" />
        <label style="white-space:nowrap;">Every <input v-model.number="cfgState.config.autoCheckIntervalHours" type="number" min="1" max="72" class="inp" style="width:52px;" />h</label>
        <button class="btn btn-sm btn-emerald" @click="saveCfg">Save &amp; Refresh</button>
      </div>
    </div>

    <div v-if="radar?.fromOfflineCache" style="font-size:12px;color:#fbbf24;margin-bottom:8px;">
      Showing cached offline deals (live feeds unreachable right now).
    </div>

    <div style="display:flex;gap:8px;align-items:center;flex-wrap:wrap;margin-bottom:10px;">
      <input
        v-model="dealQuery"
        type="text"
        class="inp"
        style="flex:1;min-width:210px;"
        placeholder="Filter free giveaways &amp; household wishlist deals by game, store, or profile..."
      />
      <button class="chip" :class="{ active: hideOwnedInRadar }" @click="hideOwnedInRadar = !hideOwnedInRadar">
        Hide Already Owned
      </button>
      <button
        class="btn btn-sm btn-amber"
        :class="radarFilterCount > 0 ? 'tab-active' : 'tab-idle'"
        :disabled="radarFilterCount === 0"
        title="Clear freebies &amp; wishlist deal filters"
        @click="clearAllRadarFilters"
      >
        <BreezeIcon name="x" :size="11" /> Clear All Filters{{ radarFilterCount > 0 ? ` (${radarFilterCount})` : '' }}
      </button>
    </div>

    <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:12px;">
      <div class="sub-box">
        <div style="font-weight:700;font-size:13px;margin-bottom:8px;">
          Free Games &amp; Weekly Giveaways ({{ filteredFreebies.length }}<template v-if="radarFilterCount > 0"> / {{ radar?.freebies?.length || 0 }}</template>)
        </div>
        <div v-if="!filteredFreebies.length" style="font-size:12px;opacity:.75;">{{ loading ? 'Scanning Epic & PC freebies…' : (radarFilterCount > 0 ? 'No freebies match active filters.' : 'No active freebies loaded yet.') }}</div>
        <div style="display:flex;flex-direction:column;gap:7px;max-height:360px;overflow:auto;">
          <div v-for="f in filteredFreebies" :key="f.id" class="row-item">
            <div style="min-width:0;flex:1;">
              <div style="font-weight:700;font-size:12.5px;">{{ f.title }}</div>
              <div style="font-size:11px;opacity:.8;">
                <strong>{{ f.store }}</strong> • {{ f.status === 'free_now' ? 'FREE NOW' : 'Upcoming' }}
                <span v-if="f.alreadyOwnedInHousehold" style="color:#34d399;font-weight:700;"> • Already Owned!</span>
              </div>
            </div>
            <button class="btn btn-sm btn-emerald" @click="openExternalUrl(f.claimUrl)">Claim</button>
          </div>
        </div>
      </div>

      <div class="sub-box">
        <div style="font-weight:700;font-size:13px;margin-bottom:8px;">
          Household Steam Wishlist Deals &amp; Duplicate Guard ({{ filteredWishlistDeals.length }}<template v-if="radarFilterCount > 0"> / {{ radar?.wishlistDeals?.length || 0 }}</template>)
        </div>
        <div v-if="!filteredWishlistDeals.length" style="font-size:12px;opacity:.75;">
          {{ loading ? 'Scanning household wishlists…' : (radarFilterCount > 0 ? 'No wishlist deals match active filters.' : 'Set Steam wishlists to Public or add SteamID64s in Feed Toggles above.') }}
        </div>
        <div style="display:flex;flex-direction:column;gap:7px;max-height:360px;overflow:auto;">
          <div v-for="w in filteredWishlistDeals" :key="w.appId" class="row-item">
            <div style="min-width:0;flex:1;">
              <div style="font-weight:700;font-size:12.5px;">{{ w.title }}</div>
              <div style="font-size:11px;opacity:.82;">
                Wishlist: <strong>{{ w.ownerProfile }}</strong> •
                <strong>{{ w.currentPriceEur }}€</strong> <span v-if="w.discountPct > 0">(-{{ w.discountPct }}% off {{ w.normalPriceEur }}€)</span>
                <span v-if="w.historicalLowEur > 0"> • Low {{ w.historicalLowEur }}€</span> •
                Match {{ w.tasteMatchPct }}%
                <span v-if="w.alreadyOwnedOnAnotherLauncher" style="color:#fbbf24;font-weight:700;"> • {{ w.ownedNote }}</span>
              </div>
            </div>
            <button class="btn btn-sm btn-cyan" @click="openExternalUrl(w.storeUrl)">Deal</button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.sub-box { background: var(--surface-row); border: 1px solid var(--border-subtle); border-radius: 10px; padding: 10px; }
.row-item { display: flex; justify-content: space-between; align-items: center; gap: 8px; padding: 7px 9px; border-radius: 8px; background: var(--surface-card); border: 1px solid var(--border-subtle); }
.inp { background: var(--surface-card); color: var(--text-primary); border: 1px solid var(--border-subtle); border-radius: 8px; padding: 6px 8px; font-size: 12px; }
</style>
