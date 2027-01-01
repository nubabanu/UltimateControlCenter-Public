<script setup>
import { ref, onBeforeUnmount } from 'vue';
import { api } from '../stores/appStore';
import { uiLang } from '../composables/useI18n';

const size = ref(256), passes = ref(4), report = ref(null), status = ref(''), busy = ref(false);
let controller;
const labels = {
  test: ['Quick RAM sample', 'Kurzer RAM-Test', 'Hızlı RAM kontrolü'],
  what: ['Writes and verifies a temporary buffer on one low-priority thread for up to 30 seconds. Close demanding apps first.',
    'Schreibt und prüft einen temporären Puffer bis zu 30 Sekunden mit niedriger Priorität. Zuerst aufwendige Programme schließen.',
    'En fazla 30 saniye boyunca düşük öncelikli tek iş parçacığında geçici bir arabelleğe yazar ve doğrular. Önce yoğun uygulamaları kapatın.'],
  limit: ['The same buffer is reused. Windows may page it. This cannot verify every DIMM, certify an overclock or change your firmware.',
    'Der Puffer wird erneut verwendet. Windows kann ihn auslagern. Dies prüft weder alle Module noch die Stabilität einer Übertaktung und ändert die Firmware nicht.',
    'Aynı arabellek yeniden kullanılır. Windows onu diske taşıyabilir. Bu işlem tüm modülleri veya hız aşırtmayı doğrulamaz ve BIOS ayarlarını değiştirmez.'],
  size: ['Sample size','Testgröße','Örnek boyutu'],
  count: ['Passes','Durchläufe','Tur sayısı'],
  run: ['Run sample','Test starten','Kontrolü başlat'],
  stop: ['Stop','Abbrechen','Durdur'],
  working: ['Checking the buffer…','Puffer wird geprüft…','Arabellek denetleniyor…'],
  'sample-clear': ['No mismatch in this sample','Keine Abweichung in dieser Stichprobe','Bu örnekte uyuşmazlık yok'],
  mismatch: ['Mismatch found. Save your work and check memory at stock settings with a full diagnostic.',
    'Abweichung erkannt. Arbeit sichern und den Speicher mit Standardeinstellungen vollständig prüfen.',
    'Uyuşmazlık bulundu. Çalışmanızı kaydedin ve belleği varsayılan ayarlarda tam olarak test edin.'],
  invalid: ['Invalid options','Ungültige Optionen','Geçersiz seçenekler'],
  unavailable: ['No result available','Kein Ergebnis verfügbar','Sonuç yok'],
  'low-memory': ['Insufficient free RAM or commit headroom','Zu wenig verfügbarer Speicher','Yetersiz boş bellek'],
  busy: ['A sample is already running','Ein Test läuft bereits','Başka bir kontrol çalışıyor'],
  cancelled: ['Stopped. No verdict.','Abgebrochen. Kein Ergebnis.','Durduruldu. Sonuç yok.'],
  timeout: ['Time limit reached. No verdict.','Zeitlimit erreicht. Kein Ergebnis.','Süre doldu. Sonuç yok.'],
  done: ['Completed passes','Abgeschlossene Durchläufe','Tamamlanmış turlar'],
  verified: ['Cumulative data checked','Insgesamt geprüft','Toplam denetlenen veri'],
  offset: ['Buffer offset','Pufferposition','Arabellek konumu'],
  patterns: ['Patterns in order','Muster der Reihe nach','Sırasıyla desenler'],
  address: ['word index','Wortindex','sözcük dizini'],
  inverse: ['inverted index','invertierter Index','ters dizin']
};
const t = key => labels[key]?.[uiLang.value === 'de' ? 1 : uiLang.value === 'tr' ? 2 : 0] || key;
async function run() {
  if (busy.value) return;
  busy.value = true;
  status.value = 'working';
  report.value = null;
  const abort = new AbortController();
  controller = abort;
  try {
    const data = await api('/api/experience/memory-sample',
      { miB: size.value, passes: passes.value, confirmed: true }, { signal: abort.signal });
    if (abort.signal.aborted) { status.value = 'cancelled'; return; }
    if (!data || !Object.hasOwn(labels, data.state) || data.miB !== size.value || data.passes !== passes.value ||
        !Number.isInteger(data.completed) || !Number.isSafeInteger(data.verifiedBytes) || !Number.isFinite(Date.parse(data.checkedUtc))) throw new Error();
    if (data.state === 'sample-clear' && (!data.ok || data.completed !== data.passes ||
        data.verifiedBytes !== data.miB * data.passes * 1048576)) throw new Error();
    report.value = data;
    status.value = data.state;
  } catch {
    status.value = abort.signal.aborted ? 'cancelled' : 'unavailable';
  } finally {
    busy.value = false;
    controller = null;
  }
}
function stop() { controller?.abort(); }
onBeforeUnmount(stop);
</script>
<template>
  <article class="sample">
    <strong>{{ t('test') }}</strong>
    <p>{{ t('what') }}</p>
    <div class="controls">
      <label>{{ t('size') }}
        <select v-model.number="size" :disabled="busy"><option v-for="n in [64,256,512,1024]" :key="n" :value="n">{{n}} MiB</option></select>
      </label>
      <label>{{ t('count') }}
        <select v-model.number="passes" :disabled="busy"><option v-for="n in [2,4,6]" :key="n" :value="n">{{n}}</option></select>
      </label>
      <button v-if="busy" type="button" class="btn btn-sm" @click="stop">{{ t('stop') }}</button>
      <button v-else type="button" class="btn btn-sm" @click="run">{{ t('run') }}</button>
    </div>
    <p>{{ t('patterns') }} · {{ ['0x00','0xFF',t('address'),t('inverse'),'0x55','0xAA'].slice(0,passes).join(' → ') }}</p>
    <div v-if="status" role="status" aria-live="polite" :class="{warn: status === 'mismatch'}" :data-state="status">
      <strong>{{ t(status) }}</strong>
      <div v-if="report">
        {{ new Date(report.checkedUtc).toLocaleString(uiLang) }} · {{report.miB}} MiB · {{ t('done') }} {{report.completed}}/{{report.passes}}
        · {{ t('verified') }} {{(report.verifiedBytes/1048576).toFixed(2)}} MiB · {{report.elapsedMs}} ms
        <span v-if="report.offsetBytes!=null"> · {{ t('count') }} {{report.failedPass}} · {{ t('offset') }} {{report.offsetBytes}} B</span>
      </div>
    </div>
    <small>{{ t('limit') }}</small>
  </article>
</template>
<style scoped>
.sample{font-size:12px;line-height:1.55;border:1px solid var(--border);border-radius:var(--radius-sm);padding:10px;margin:12px 0}
.controls,.controls label{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
select{background:var(--bg-card);border:1px solid var(--border);color:var(--text);padding:4px 8px;border-radius:4px}
small,p{color:var(--text-muted);font-size:12px;margin:5px 0}
.warn{color:var(--text-crimson)}
</style>
