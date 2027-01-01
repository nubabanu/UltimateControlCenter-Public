<script setup>
import { ref, computed, onMounted } from 'vue';
import { api } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import { translatePhrase as tr } from '../composables/useI18n';
const emit=defineEmits(['changed','health']);
const state=ref(null), busy=ref(false), error=ref(''), message=ref(''), target=ref('');
const memory=computed(()=>state.value?.memory);
const gpu=computed(()=>state.value?.tuning);
const sensors=computed(()=>state.value?.sensors);
const number=(n,unit='')=>Number.isFinite(n)?n+unit:'—';
const localTime=utc=>utc?new Date(utc).toLocaleString():'—';
const valid=computed(()=>Number.isInteger(target.value)&&target.value>0&&target.value<65535);
const events=computed(()=>[['Unexpected shutdowns',memory.value?.unexpectedShutdown],
  ['Display resets',memory.value?.displayReset],['WHEA events',memory.value?.whea]]);
const issue=computed(()=>memory.value?.belowReference||state.value?.blocked||(state.value?.requested==='Stock'&&gpu.value&&!gpu.value.isFactoryPowerAndClocks));
async function read(save=false,reset=false){
  if(busy.value)return;
  const kitId=memory.value?.kitId;
  const value=reset?null:target.value;
  if(save){
    if(!kitId||!memory.value?.canEditTarget||(!reset&&!valid.value))return;
    if(!await askConfirm({title:tr('Memory comparison target'),message:(reset?tr('Use the highest previously observed rate for this kit.'):tr('Set warning reference to')+' '+value+' MT/s.')+' '+tr('Only the local comparison changes. BIOS settings stay unchanged.')}))return;
    if(busy.value||kitId!==memory.value?.kitId)return;
  }
  busy.value=true;
  message.value='';error.value='';
  try{
    const reply=await api('/api/experience',save?{kind:'game',action:'memory-target',kitId,memoryTargetMt:value,confirmed:true}:{kind:'game',action:'tuning-health'});
    if(!reply?.ok||!reply.memory)throw Error(reply?.message||tr('PC readings unavailable.'));
    state.value=reply;
    target.value=reply.memory.targetMt??reply.memory.referenceMt??reply.memory.currentMt??'';
    message.value=reply.message||'';
    emit('health',reply);
    if(save)emit('changed');
  }catch(e){state.value=null;error.value=e.message;emit('health',null);}
  finally{busy.value=false;}
}
onMounted(()=>read());
</script>
<template>
  <section class="health" :class="{attention:issue}" :aria-busy="busy">
    <div class="topline">
      <strong>{{tr('PC health & tuning')}}</strong>
      <span v-if="state" class="time">{{localTime(state.sampledUtc)}}</span>
      <button class="btn btn-sm" :disabled="busy" @click="read()">{{tr(busy?'Reading…':'Check this PC')}}</button>
    </div>
    <p v-if="error" role="alert" class="warn">{{error}}</p>
    <p v-if="message" role="status">{{tr(message)}}</p>
    <template v-if="state">
      <p v-if="state.blocked" class="warn">{{tr(state.blocked)}}</p>
      <div class="readings">
        <article>
          <div class="heading">{{tr('GPU driver limits')}}</div>
          <b>{{gpu?.profile||tr('Driver readback unavailable')}}</b>
          <p>{{tr('UCC preference')}} · {{state.requested}} <span v-if="!gpu">{{tr('(unverified)')}}</span></p>
          <p v-if="state.requested==='Stock'&&gpu&&!gpu.isFactoryPowerAndClocks" class="warn">{{tr('The driver is using custom limits while UCC requests stock. Review the active vendor profile.')}}</p>
          <p v-if="gpu">{{tr('Fan curve')}} · {{gpu.fanCurve}} · {{tr('Zero RPM')}} {{tr(gpu.zeroRpm?'On':'Off')}}</p>
          <p v-else>{{tr('Use the vendor tool to check power, clocks and fan settings. UCC can still compare frame times.')}}</p>
          <details v-if="gpu"><summary>{{tr('Driver defaults')}}</summary>
            <p>{{gpu.defaults.minClockMHz}}–{{gpu.defaults.maxClockMHz}} MHz · {{gpu.defaults.voltageMv}} mV · VRAM {{gpu.defaults.vramMHz}} MHz · {{gpu.defaults.powerPercent}}%</p>
            <p>{{gpu.defaults.fanCurve}} · {{tr('Zero RPM')}} {{tr(gpu.defaults.zeroRpm?'On':'Off')}}</p>
          </details>
        </article>
        <article>
          <div class="heading">{{tr('Cooling snapshot')}}</div>
          <template v-if="sensors">
            <b>GPU {{number(sensors.gpuTemp,' °C')}} · {{tr('Hotspot')}} {{number(sensors.gpuHotSpot,' °C')}}</b>
            <p>VRAM {{number(sensors.gpuMemTemp,' °C')}} · {{number(sensors.gpuFanRpm,' RPM')}} · {{number(sensors.gpuFanPct,'%')}}</p>
            <p>{{tr('Load')}} {{number(sensors.gpuUtil,'%')}} · {{sensors.gpuPowerSource}} {{number(sensors.gpuPower,' W')}}</p>
            <p>{{tr('One RPM reading cannot verify individual fans.')}}</p>
          </template>
          <p v-else>{{tr('No recent sensor sample. Check the overlay provider and refresh.')}}</p>
        </article>
        <article>
          <div class="heading">{{tr('Memory')}} · {{memory.modules}} DIMM</div>
          <b :class="{warn:memory.belowReference}">{{number(memory.currentMt,' MT/s')}} · {{tr('Reference')}} {{number(memory.referenceMt,' MT/s')}}</b>
          <p>{{memory.kit}} · {{memory.board}}</p>
          <p>{{tr(memory.status)}}</p>
          <details><summary>{{tr('Set comparison target')}}</summary>
            <p>{{tr('Highest observed')}} {{number(memory.bestMt,' MT/s')}} · {{tr('This controls a warning only.')}}</p>
            <div v-if="memory.canEditTarget" class="topline">
              <label>MT/s <input type="number" v-model.number="target" min="1" max="65534" step="1" /></label>
              <button class="btn btn-sm" :disabled="!valid||busy" @click="read(true)">{{tr('Save reference')}}</button>
              <button class="btn btn-sm" :disabled="memory.targetMt==null||busy" @click="read(true,true)">{{tr('Use history')}}</button>
            </div>
            <p v-else>{{tr('Comparison settings are read-only for this session.')}}</p>
          </details>
        </article>
        <article>
          <div class="heading">{{tr('Windows events')}} · 24 h</div>
          <p v-for="[name,event] in events" :key="name" :class="{warn:event?.count>0}">{{tr(name)}} · {{event?.count??tr('Unknown')}} <span v-if="event?.latestUtc">· {{localTime(event.latestUtc)}}</span></p>
          <small>{{tr('Times show when Windows logged the events. A shutdown may be recorded on the next boot.')}} {{localTime(memory.checkedUtc)}}</small>
        </article>
      </div>
      <details>
        <summary>{{tr('How to compare settings on this PC')}}</summary>
        <p>{{tr('Start with a stable baseline. In Benchmark lab, record the same gameplay route twice as A and twice as B. Keep the display, scene and recording method fixed. Change one graphics setting or one vendor profile between groups.')}}</p>
        <p>{{tr('Compare average FPS, lows, long frames and peak temperatures. Only matching repeated runs with driver readback can identify a preferred GPU profile. A short run cannot establish long-term stability.')}}</p>
        <p>{{tr('Resolve cooling alerts first. Save your existing profile in the vendor tool before a change. Never copy clocks or voltages from another PC.')}}</p>
      </details>
    </template>
  </section>
</template>
<style scoped>
.health{padding:12px;border:1px solid var(--border,#384451);border-radius:8px;margin:10px 0;overflow-wrap:anywhere;line-height:1.45;font-size:12px}
.health.attention{border-color:var(--amber,#e6a552)}
.topline{display:flex;align-items:center;flex-wrap:wrap;gap:8px}.topline>strong{font-size:14px;margin-right:auto}
.readings{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,255px),1fr));gap:12px;margin:10px 0}
article{border-top:1px solid var(--border,#384451);min-width:0;padding:9px 0 0}.heading,summary{font-weight:600;color:var(--cyan,#69d4ec);margin-bottom:5px}
p{margin:5px 0}.warn{color:var(--amber,#e6a552)}.time,small{color:var(--text-muted,#b2b6c0)}
summary{cursor:pointer}details{margin-top:7px}input{width:7em;padding:4px;background:transparent;color:inherit;border:1px solid var(--border,#495561)}
</style>
