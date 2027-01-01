<script setup>
import { computed, ref } from 'vue';
import { api } from '../stores/appStore';
import MemorySample from './MemorySample.vue';
import { uiLang } from '../composables/useI18n';

const state = ref(null), busy = ref(false), failed = ref(false);
const text = {
  title: ['Firmware & memory checks', 'Firmware und Speicher prüfen', 'Ürün yazılımı ve bellek kontrolleri'],
  open: ['Open to read this PC', 'Öffnen, um diesen PC auszulesen', 'Bu bilgisayarı okumak için açın'],
  refresh: ['Refresh readings', 'Werte aktualisieren', 'Verileri yenile'],
  reading: ['Reading Windows records…', 'Windows-Daten werden gelesen…', 'Windows kayıtları okunuyor…'],
  error: ['Could not read this PC. Try again.', 'PC-Daten konnten nicht gelesen werden. Erneut versuchen.', 'Veriler okunamadı. Yeniden deneyin.'],
  local: ['Opening this panel reads Windows records. A RAM sample starts only when you request it.', 'Beim Öffnen werden Windows-Daten gelesen. Der RAM-Test startet nur auf Wunsch.', 'Panel açıldığında Windows kayıtları okunur. RAM kontrolü yalnızca talebinizle başlar.'],
  unknown: ['Unknown', 'Unbekannt', 'Bilinmiyor'],
  unavailable: ['Source unavailable', 'Quelle nicht verfügbar', 'Kaynağa erişilemiyor'],
  empty: ['No records returned', 'Keine Einträge gefunden', 'Kayıt bulunamadı'],
  test: ['Last Windows Memory Diagnostic', 'Letzte Windows-Speicherdiagnose', 'Son Windows Bellek Tanılama sonucu'],
  'not-found': ['No retained result found', 'Kein gespeichertes Ergebnis gefunden', 'Kayıtlı sonuç bulunamadı'],
  'errors-reported': ['Hardware errors reported', 'Hardwarefehler gemeldet', 'Donanım hataları bildirildi'],
  'no-errors-reported': ['No errors reported in that run', 'In diesem Lauf wurden keine Fehler gemeldet', 'Bu testte hata bildirilmedi'],
  cancelled: ['Test cancelled', 'Test abgebrochen', 'Test iptal edildi'],
  incomplete: ['Test incomplete', 'Test unvollständig', 'Test tamamlanmadı'],
  testLimit: ['A past result may cover different modules or settings. Current stability remains unverified.',
    'Das Ergebnis kann von anderen Modulen oder Einstellungen stammen. Die aktuelle Stabilität ist ungeprüft.',
    'Geçmiş sonuç farklı modüllere veya ayarlara ait olabilir. Güncel kararlılık doğrulanmadı.'],
  board: ['Mainboard', 'Mainboard', 'Anakart'],
  revision: ['Revision', 'Revision', 'Revizyon'],
  date: ['Release date', 'Veröffentlichung', 'Yayın tarihi'],
  cores: ['Cores', 'Kerne', 'Çekirdek'],
  threads: ['Logical processors', 'Logische Prozessoren', 'Mantıksal işlemciler'],
  graphics: ['Display adapters', 'Grafikadapter', 'Görüntü bağdaştırıcıları'],
  driver: ['Driver', 'Treiber', 'Sürücü'],
  code: ['Device status code', 'Gerätestatuscode', 'Aygıt durum kodu'],
  modules: ['Memory modules', 'Speichermodule', 'Bellek modülleri'],
  configured: ['Configured', 'Konfiguriert', 'Yapılandırılan'],
  limits: ['Firmware reports configuration values. These are not live voltage or bandwidth measurements.',
    'Die Firmware meldet Konfigurationswerte. Spannung und Bandbreite wurden nicht live gemessen.',
    'Değerler ürün yazılımının bildirdiği yapılandırmadır. Canlı voltaj veya bant genişliği ölçülmedi.'],
  hidden: ['Firmware options Windows could not verify', 'Von Windows nicht bestätigte Firmware-Optionen', 'Windows’un doğrulayamadığı ayarlar'],
  fans: ['Firmware fan curves', 'Lüfterkurven der Firmware', 'Ürün yazılımı fan eğrileri'],
  boost: ['CPU boost policy / PBO', 'CPU-Boost / PBO', 'CPU hız artırma ilkesi / PBO'],
  steps: ['What to check next', 'Nächste Prüfschritte', 'Sonraki kontroller'],
  support: ['Pause load tests. Save the event number and date for hardware support. This event does not identify a specific module.',
    'Lasttests pausieren. Ereignisnummer und Datum für den Support sichern. Das Ereignis benennt kein bestimmtes Modul.',
    'Yük testlerini duraklatın. Donanım desteği için olay numarası ve tarihi kaydedin. Olay belirli bir modülü tanımlamaz.'],
  repeat: ['If instability persists, plan a Windows Memory Diagnostic after saving your work. It requires a restart.',
    'Bei weiterer Instabilität die Arbeit sichern und eine Windows-Speicherdiagnose einplanen. Sie erfordert einen Neustart.',
    'Kararsızlık sürerse çalışmanızı kaydedip Windows Bellek Tanılama testi planlayın. Yeniden başlatma gerekir.'],
  compare: ['Match the exact board model and revision to the manufacturer’s support page. Compare the installed BIOS with the release notes.',
    'Modell und Revision mit der Herstellerseite abgleichen. Installiertes BIOS mit den Versionshinweisen vergleichen.',
    'Anakart modelini ve revizyonunu üreticinin destek sayfasıyla eşleştirin. Kurulu BIOS sürümünü sürüm notlarıyla karşılaştırın.'],
  settings: ['Check each occupied slot against the board manual. Record the selected memory profile and CPU options in firmware, where available.',
    'Belegte Steckplätze mit dem Handbuch abgleichen. Speicherprofil und CPU-Optionen in der Firmware ablesen, sofern vorhanden.',
    'Dolu yuvaları anakart kılavuzuyla karşılaştırın. Varsa seçili bellek profilini ve CPU seçeneklerini ürün yazılımından not alın.'],
  display: ['For flicker or freezes, identify which adapter drives the display. Compare its driver version and the incident time with Windows display events.',
    'Bei Flackern oder Hängern den angeschlossenen Grafikadapter ermitteln. Treiberversion und Zeitpunkt mit Windows-Anzeigeereignissen abgleichen.',
    'Titreme veya donma varsa ekranı hangi bağdaştırıcının sürdüğünü belirleyin. Sürücü sürümünü ve olay saatini Windows görüntü olaylarıyla karşılaştırın.']
};
const locale = computed(() => ({ de: 1, tr: 2 })[uiLang.value] ?? 0);
const t = key => (text[key] || text.unknown)[locale.value];
const formatTime = date => date && Number.isFinite(Date.parse(date)) ? new Date(date).toLocaleString(uiLang.value) : t('unknown');
const num = (n, unit = '') => Number.isFinite(n) ? n + unit : '—';
const join = (...parts) => parts.filter(Boolean).join(' · ') || t('unknown');
const result = computed(() => state.value?.memoryTest);
const hasErrors = computed(() => result.value?.state === 'errors-reported');
const inventory = computed(() => {
  const s = state.value;
  if (!s) return [];
  return [
    [t('board'), s.boards, m => [join(m.maker, m.model), t('revision') + ' ' + (m.revision || '—')]],
    ['BIOS / UEFI', s.bios, b => [join(b.maker, b.version), t('date') + ' ' + (b.releaseDate || '—')]],
    ['CPU', s.processors, c => [c.name || t('unknown'), join(t('cores') + ' ' + num(c.cores), t('threads') + ' ' + num(c.threads))]],
    [t('graphics'), s.adapters, g => [g.name || t('unknown'), join(t('driver') + ' ' + (g.driver || '—'), g.driverDate,
      t('code') + ' ' + num(g.deviceCode))]],
    [t('modules'), s.memory, m => [join(m.slot, m.maker, m.part), join(num(m.capacityGiB, ' GiB'), m.type,
      t('configured') + ' ' + num(m.configuredMt, ' MT/s'), num(m.configuredMv, ' mV'))]]
  ].map(([label, source, describe]) => ({
    label, source: source.source, state: source.state, rows: source.items.map(describe)
  }));
});
async function read() {
  if (busy.value) return;
  busy.value = true;
  failed.value = false;
  try {
    const reply = await api('/api/experience', { kind: 'game', action: 'firmware-evidence' });
    const data = reply?.evidence;
    if (!reply?.ok || !data?.memoryTest || ![data.boards, data.bios, data.processors, data.adapters, data.memory]
      .every(source => Array.isArray(source?.items))) throw new Error();
    state.value = data;
  } catch {
    state.value = null;
    failed.value = true;
  } finally { busy.value = false; }
}
function onToggle(event) {
  if (event.currentTarget.open && !state.value && !failed.value) read();
}
</script>

<template>
  <details class="fw" @toggle="onToggle">
    <summary>{{ t('title') }} <span v-if="!state && !busy && !failed">· {{ t('open') }}</span></summary>
    <div class="top">
      <small>{{ t('local') }}</small>
      <button type="button" class="btn btn-sm" :disabled="busy" @click="read">{{ t(busy ? 'reading' : 'refresh') }}</button>
    </div>
    <p v-if="failed" role="alert" class="warn">{{ t('error') }}</p>
    <div role="status" aria-live="polite">
      <span v-if="busy">{{ t('reading') }}</span>
      <span v-else-if="state">{{ formatTime(state.sampledUtc) }} · {{ t(result.state) }}</span>
    </div>
    <section v-if="state" :aria-busy="busy">
      <article class="result" :class="{ warning: hasErrors }">
        <h4>{{ t('test') }}</h4>
        <p><strong :class="{ warn: hasErrors }">{{ t(result.state) }}</strong>
          <span v-if="result.eventId"> · {{ formatTime(result.loggedUtc) }} · ID {{ result.eventId }}</span>
        </p>
        <small>System / Microsoft-Windows-MemoryDiagnostics-Results</small>
        <p>{{ t('testLimit') }}</p>
      </article>
      <MemorySample />
      <div class="inventory">
        <article v-for="group in inventory" :key="group.source">
          <h4>{{ group.label }}</h4>
          <p v-for="([name, detail], i) in group.rows" :key="i"><strong>{{ name }}</strong><br>{{ detail }}</p>
          <p v-if="!group.rows.length">{{ t(group.state) }}</p>
          <small>{{ group.source }}</small>
        </article>
      </div>
      <p>{{ t('limits') }}</p>
      <h4>{{ t('hidden') }}</h4>
      <p>XMP / EXPO · {{ t(state.memoryProfile) }} &nbsp; | &nbsp; {{ t('boost') }} · {{ t(state.cpuBoostPolicy) }}</p>
      <p>Curve Optimizer · {{ t(state.curveOptimizer) }} &nbsp; | &nbsp; {{ t('fans') }} · {{ t(state.firmwareFanPolicy) }}</p>
      <h4>{{ t('steps') }}</h4>
      <ol>
        <li :class="{ warn: hasErrors }">{{ t(hasErrors ? 'support' : 'repeat') }}</li>
        <li>{{ t('compare') }}</li>
        <li>{{ t('settings') }}</li>
        <li>{{ t('display') }}</li>
      </ol>
    </section>
  </details>
</template>

<style scoped>
.fw { margin: 10px 0; padding: 12px; border: 1px solid var(--border); border-radius: var(--radius); font-size: 12px; line-height: 1.5; color: var(--text-main); overflow-wrap: anywhere; }
summary { cursor: pointer; font-weight: 650; font-size: 14px; }
summary:focus-visible { outline: 2px solid var(--accent); outline-offset: 3px; }
.top { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 8px; margin: 8px 0; }
small,summary span,[role="status"] { font-weight: 400; font-size: 12px; color: var(--text-muted); }
h4 { font-size: 13px; margin: 12px 0 3px; color: var(--text-sky); }
p,li { margin: 4px 0; }
article { min-width: 0; border-top: 1px solid var(--border); }
.inventory { display: grid; grid-template-columns: repeat(auto-fit,minmax(min(100%,245px),1fr)); gap: 10px; }
.result { margin: 8px 0; border-left: 3px solid var(--sky); padding: 6px 10px; background: var(--bg-card); border-radius: var(--radius-sm); }
.result h4 { margin: 0; }
.result.warning { border-left-color: var(--crimson); }
.warn { color: var(--text-crimson); }
ol { padding-left: 22px; margin: 4px 0; }
</style>
