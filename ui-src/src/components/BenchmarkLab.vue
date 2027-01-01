<script setup>
import { ref, computed, watch, onMounted, onBeforeUnmount } from 'vue';
import TuningHealthPanel from './TuningHealthPanel.vue';
import { askConfirm } from '../composables/useConfirm';
import { translatePhrase as tr } from '../composables/useI18n';
const props=defineProps({query:Function, selected:String, report:Object, goals:Object, locked:Boolean, canPreview:Boolean});
const emit=defineEmits(['select','preview','tests','settings']);
const names={'no-data':'Unmeasured','needs-review':'Review sample',blocked:'Check hardware',baseline:'Baseline',incompatible:'Mismatched',
  inconclusive:'No winner',comparison:'Repeat test',suggestion:'Suggestion'};
const key='ucc.benchmark.v1';
const initial={refresh:60,order:'priority',filter:'all',show:10};
try{
  const prefs=JSON.parse(localStorage.getItem(key));
  if([0,30,60,120].includes(prefs?.refresh))initial.refresh=prefs.refresh;
  if(['priority','title','low','hot'].includes(prefs?.order))initial.order=prefs.order;
  if(Object.hasOwn(names,prefs?.filter))initial.filter=prefs.filter;
  if([5,10,25].includes(prefs?.show))initial.show=prefs.show;
}catch{ /* Local preferences may be disabled. */ }
const prefs=ref(initial), needle=ref(''), page=ref(0), queue=ref([]), review=ref(null), stamp=ref('');
const working=ref(false), error=ref(''), notice=ref(''), volatile=ref(false);
const learning=computed(()=>review.value?.learning), hw=computed(()=>review.value?.hardware);
const route=computed(()=>review.value?.route), diff=computed(()=>learning.value?.comparison);
const first=computed(()=>learning.value?.sessions[0]);
const measured=computed(()=>queue.value.filter(g=>g.status!=='no-data').length);
const alerts=computed(()=>queue.value.filter(g=>g.status==='blocked').length);
const priority=['blocked','suggestion','comparison','incompatible','needs-review','baseline','inconclusive','no-data'];
const rows=computed(()=>{
  const q=needle.value.trim().toLowerCase();
  const candidates=queue.value.filter(g=>(prefs.value.filter==='all'||g.status===prefs.value.filter)&&g.title.toLowerCase().includes(q));
  return candidates.sort((a,b)=>{
    const order=prefs.value.order;
    const d=order==='priority'?priority.indexOf(a.status)-priority.indexOf(b.status):
      order==='low'?(a.low1Fps||Infinity)-(b.low1Fps||Infinity):order==='hot'?(b.peakGpuHotSpot||0)-(a.peakGpuHotSpot||0):0;
    return d||a.title.localeCompare(b.title);
  });
});
const slice=computed(()=>rows.value.slice(page.value*prefs.value.show,(page.value+1)*prefs.value.show));
const change=(v,unit='')=>v==null?'—':(v>0?'+':'')+v+unit;
const fmt=v=>JSON.stringify(v,null,2);
const shown=v=>Number.isFinite(v)&&v>0?v:'—';
const state=s=>tr(names[s]||s);
let timer,disposed=false;
async function load(label=null,launch=false){
  if(working.value||disposed)return;
  working.value=true; error.value='';
  const id=props.selected;
  try{
    if(label)await props.query('benchmark-label',{id,...label,confirmed:true});
    if(launch){
      const res=await props.query('benchmark-start',{id,confirmed:true,revision:review.value.revision});
      notice.value=tr(res.message)+' · PID '+res.pid;
    }
    const detail=await props.query('benchmark-review',{id});
    if(disposed||id!==props.selected)return;
    review.value=detail;
    const data=await props.query('benchmark-dashboard',{id});
    if(disposed||id!==props.selected)return;
    queue.value=data.items;stamp.value=new Date(data.checkedUtc).toLocaleTimeString();
    if(page.value*prefs.value.show>=rows.value.length)page.value=0;
  }catch(e){error.value=e.message; review.value=null;queue.value=[];}
  finally{working.value=false;}
}
async function labelRun(run,label){
  if(['A','B'].includes(label)&&!await askConfirm({title:tr('Confirm gameplay')+' · '+label,
     message:tr('Use only the same gameplay route and camera for A and B. Exclude menus, loading screens and idle time. Confirm this sample?')}))return;
  await load({sessionId:run.id,label});
}
async function start(){
  if(!route.value?.automated||review.value.blocked||working.value||props.locked)return;
  const revision=review.value.revision;
  if(!await askConfirm({title:tr('Launch offline test')+' · '+props.report.title,
    message:[route.value.instructions,...route.value.restrictions,route.value.arguments.join(' ')].join('\n')}))return;
  if(!disposed&&review.value?.revision===revision&&!review.value.blocked)await load(null,true);
}
function schedule(){
  clearInterval(timer);
  if(prefs.value.refresh)timer=setInterval(()=>{if(!document.hidden&&!props.locked)load();},prefs.value.refresh*1000);
}
watch(prefs,()=>{try{localStorage.setItem(key,JSON.stringify(prefs.value));}catch{volatile.value=true;}schedule();page.value=0;},{deep:true});
watch(needle,()=>{page.value=0;});
onMounted(()=>{load();schedule();});
onBeforeUnmount(()=>{disposed=true;clearInterval(timer);});
</script>
<template>
  <div class="lab" :aria-busy="working">
    <div class="line"><strong>{{tr('Benchmark lab')}}</strong><span>{{stamp}}</span>
      <button class="btn" :disabled="working||locked" @click="load()">{{tr(working?'Checking…':'Refresh readings')}}</button>
      <label>{{tr('Refresh')}} <select v-model="prefs.refresh"><option v-for="n in [0,30,60,120]" :key="n" :value="n">{{n?n+' s':tr('Manual')}}</option></select></label>
    </div>
    <p v-if="volatile">{{tr('Preferences last only for this visit.')}}</p>
    <p v-if="error" role="alert" class="warn">{{error}}</p><p v-if="notice" role="status">{{notice}}</p>
    <template v-if="learning">
      <section class="summary" :class="{alert:learning.status==='blocked'}">
        <div class="line"><b>{{state(learning.status)}}</b><span>{{report.title}}</span><span>{{learning.sessions.length}} {{tr(learning.sessions.length===1?'session':'sessions')}}</span></div>
        <p>{{tr(learning.reason)}}</p><p><strong>{{tr('Next step')}}</strong> · {{tr(learning.nextCheck)}}</p>
        <div class="line">
          <button v-if="learning.suggestedGoal" class="btn btn-emerald" :disabled="!canPreview||working||locked" @click="emit('preview',learning.suggestedGoal)">{{tr('Preview')}} · {{tr(goals[learning.suggestedGoal])}}</button>
          <button class="btn" :disabled="locked" @click="emit('settings')">{{tr('Style and settings')}}</button>
          <button class="btn" :disabled="locked" @click="emit('tests')">{{tr('Timed capture')}}</button>
          <span>{{tr(review.autoRecord?'Auto record on':'Auto record off')}} · {{tr('Performance & Benchmarks')}} / {{tr('Overlay')}}</span>
        </div>
        <p v-if="learning.suggestedGoal&&!canPreview">{{tr('Choose title scope and resolve any unsaved changes or hardware alerts to preview.')}}</p>
        <small>{{tr('A preview recalculates a goal on this PC. Review the diff before saving. Actual in-game settings may differ.')}}</small>
      </section>
      <div v-if="first" class="tiles">
        <div v-for="[title,value] in [['Average FPS',shown(first.metrics.avgFps)],['1% low',shown(first.metrics.low1Fps)],['0.1% low',shown(first.metrics.low01Fps)],['P99 ms',shown(first.metrics.p99Ms)],['Stutters / min',first.metrics.stuttersPerMin??'—'],['Hotspot °C',shown(first.metrics.peakGpuHotSpot)]]" :key="title"><small>{{tr(title)}}</small><strong>{{value}}</strong></div>
      </div>
      <small v-if="first">{{tr('Latest sample')}} · {{first.date}} · {{first.outputMode||'—'}} · {{first.captureBackend||'—'}} · {{first.metrics.frames}} {{tr('frames')}} · {{first.metrics.coveragePct??'—'}}% {{tr('coverage')}}</small>
      <TuningHealthPanel @changed="load()" />
      <details>
        <summary>{{tr('This PC')}} · {{hw.gpu||tr('GPU unknown')}} · {{hw.ramGb??'—'}} GB</summary>
        <p>{{hw.cpu}} · {{hw.cores??'—'}} {{tr('cores')}} · {{hw.threads??'—'}} {{tr('threads')}} · {{tr(hw.onBattery==null?'Power source unknown':hw.onBattery?'On battery':'AC power')}}</p>
        <p v-for="d in hw.displays" :key="d.name">{{d.name}} · {{d.width}} × {{d.height}} · {{d.hz}} Hz · HDR {{d.hdr??'—'}}</p>
        <p v-for="a in hw.audio" :key="a.name">{{a.name}} · {{a.channels}} ch · {{a.hz}} Hz {{a.primary?' · '+tr('Default'):''}} {{a.muted?' · '+tr('Muted'):''}}</p>
        <p v-for="s in hw.storage" :key="s.drive">{{s.drive}} · {{s.type}} · {{s.freeGb??'—'}} / {{s.totalGb??'—'}} GB {{tr('free')}}</p>
        <p>{{hw.controllers.length}} {{tr('XInput controllers')}} · {{new Date(hw.sampledUtc).toLocaleString()}}</p>
        <p v-for="text in hw.notes" :key="text">{{text}}</p>
      </details>
      <section>
        <div class="line"><strong>{{tr(route.name)}}</strong><span>{{tr(route.kind)}}</span></div>
        <p>{{tr(route.instructions)}}</p>
        <small v-for="text in route.restrictions" :key="text">{{tr(text)}}</small>
        <template v-if="route.automated">
          <code>{{route.workingDirectory}} / {{report.leaf}} {{route.arguments.join(' ')}}</code>
          <p v-if="review.blocked" class="warn">{{tr(review.blocked)}}</p>
          <button class="btn" :disabled="working||locked||!!review.blocked" @click="start">{{tr('Run offline benchmark')}}</button>
        </template>
        <small v-if="route.source">{{route.source}}</small>
      </section>
      <section>
        <strong>{{tr('Compare the same route')}} · A / B</strong>
        <p>{{tr('Record at least 30 seconds and 1,000 frames per run at 95–102% coverage. Mark the original A, change one setting, then mark the repeat B. Repeat both for a suggestion.')}}</p>
        <p v-if="learning.preferredTuning"><strong>{{tr('Best repeated GPU result')}} · {{learning.preferredTuning.label}}</strong> · {{learning.preferredTuning.driverTuning}} · {{learning.preferredTuning.driverFanCurve}}</p>
        <p v-if="diff"><b>{{tr(diff.verdict)}}</b> · B − A</p>
        <div v-if="diff" class="line"><span>FPS {{change(diff.fpsChange)}}</span><span>1% {{change(diff.lowChange)}}</span><span>0.1% {{change(diff.low01Change)}}</span><span>P99 {{change(diff.p99ChangeMs,' ms')}}</span><span>{{tr('Stutters / min')}} {{change(diff.stuttersChange)}}</span></div>
        <small>{{tr(learning.rule)}} {{tr(learning.scope)}}</small>
        <details v-for="run in learning.sessions" :key="run.id">
          <summary>{{run.label||'·'}} · {{run.date}} · {{tr(goals[run.goal]||run.goal||'Unknown')}} · {{shown(run.metrics.avgFps)}} FPS · {{run.metrics.frames}} {{tr('frames')}}</summary>
          <p>{{tr(run.reason)}}</p>
          <div class="line"><button v-for="tag in ['A','B','ignore','clear']" :key="tag" :disabled="working||locked||(!run.eligible&&['A','B'].includes(tag))||!run.id" class="btn" :aria-pressed="run.label===tag" @click="labelRun(run,tag)">{{tr(tag)}}</button></div>
          <p>{{run.driverTuning||tr('Driver tuning unverified')}} · {{run.driverFanCurve}} · {{tr('UCC preference')}} {{run.uccGpuPreset||'—'}}</p>
          <p>GPU {{shown(run.metrics.peakGpuTemp)}} °C · {{tr('Hotspot')}} {{shown(run.metrics.peakGpuHotSpot)}} °C · VRAM {{shown(run.metrics.peakGpuMemTemp)}} °C · {{tr('GPU power')}} {{shown(run.metrics.avgGpuPower)}} W</p>
          <p>{{tr('Fan at peak GPU temperature')}} · {{run.metrics.fanRpmAtPeakEdge??'—'}} RPM · {{run.metrics.fanPctAtPeakEdge??'—'}}% · {{tr('Peak fan')}} {{run.metrics.peakFanRpm??'—'}} RPM</p>
          <p>{{run.outputMode}} · {{run.windowSize}} · {{run.captureBackend}} · {{run.metrics.sampleSeconds}} s · RTSS {{run.observedCap ? run.observedCap+' FPS' : tr('Unknown')}}</p>
          <div class="line"><span v-for="q in ['50','90','95','99','999']" :key="q">P{{q==='999'?'99.9':q}} {{shown(run.metrics['p'+q+'Ms'])}} ms</span></div>
          <p v-if="run.metrics.stutterEvents?.length">{{tr(run.metrics.eventScope)}}</p>
          <div class="line"><span v-for="(e,i) in run.metrics.stutterEvents" :key="i">{{e.atSeconds}} s · {{e.ms}} ms</span></div>
          <details><summary>{{tr('Raw session and matching keys')}}</summary><pre>{{fmt(run)}}</pre></details>
        </details>
      </section>
      <section>
        <div class="line"><strong>{{tr('Library coverage')}}</strong><span>{{measured}} / {{queue.length}} {{tr('recorded')}}</span><span :class="{warn:alerts}">{{alerts}} {{tr('hardware alerts')}}</span></div>
        <p>{{tr('One row per installation. Refresh reads saved results and never launches a game.')}}</p>
        <div class="line">
          <input v-model="needle" type="search" :aria-label="tr('Find a game')" :placeholder="tr('Find a game')">
          <select v-model="prefs.filter" :aria-label="tr('Sample status')"><option value="all">{{tr('All statuses')}}</option><option v-for="(v,k) in names" :key="k" :value="k">{{tr(v)}}</option></select>
          <select v-model="prefs.order" :aria-label="tr('Sort results')"><option value="priority">{{tr('Needs attention')}}</option><option value="low">{{tr('Lowest 1% lows')}}</option><option value="hot">{{tr('Hottest first')}}</option><option value="title">{{tr('Title')}}</option></select>
          <select v-model="prefs.show" :aria-label="tr('Rows per page')"><option v-for="n in [5,10,25]" :key="n" :value="n">{{n}}</option></select>
        </div>
        <button v-for="g in slice" :key="g.id" class="entry" :aria-pressed="selected===g.id" :disabled="working||locked" @click="emit('select',g.id)">
          <b>{{g.title}}</b><span :class="{warn:g.status==='blocked'}">{{state(g.status)}}</span>
          <span>{{shown(g.avgFps)}} FPS · 1% {{shown(g.low1Fps)}} · {{shown(g.peakGpuHotSpot)}} °C</span>
          <small>{{tr(g.reason)}}</small>
        </button>
        <div class="line"><button class="btn" :disabled="!page" @click="page--">{{tr('Previous')}}</button>
          <span>{{rows.length?page+1:0}} / {{Math.ceil(rows.length/prefs.show)}} · {{rows.length}} {{tr('games')}}</span>
          <button class="btn" :disabled="(page+1)*prefs.show>=rows.length" @click="page++">{{tr('Next')}}</button></div>
      </section>
      <details><summary>{{tr('All evidence and limits')}}</summary><pre>{{fmt(review)}}</pre></details>
    </template>
  </div>
</template>
<style scoped>
.lab{display:grid;gap:12px;min-width:0;grid-template-columns:minmax(0,1fr);line-height:1.55;font-size:13px;overflow-wrap:anywhere}
.lab section,.lab details{padding:12px;border:1px solid #8798ae47;border-radius:8px}
.lab section details{margin-top:8px}
.lab .summary{border-left:3px solid #31c9ba;background:#32adad0d}
.lab .alert{border-left-color:#f5ae45;background:#ed92240c}
.lab .line,.lab .tiles{display:flex;flex-wrap:wrap;align-items:center;gap:8px}
.lab .line strong,.lab .line b{font-size:15px;margin-right:auto}
.lab .line span{padding:2px 6px;border-radius:4px;background:#8798ae16}
.lab small,.lab code{display:block;opacity:.85}
.lab p{margin:7px 0}
.lab summary{cursor:pointer;font-weight:600}
.lab .tiles div{flex:1 1 82px;padding:10px;border-radius:6px;background:#8798ae14}
.lab .tiles strong{font-size:19px;font-variant-numeric:tabular-nums}
.lab .entry{width:100%;display:flex;flex-wrap:wrap;gap:4px 12px;color:inherit;font:inherit;text-align:left;background:transparent;padding:10px 6px;border:0;border-bottom:1px solid #8798ae44;cursor:pointer}
.lab .entry b{margin-right:auto}.lab .entry small{flex:0 0 100%}
.lab .entry:hover,.lab .entry[aria-pressed=true]{background:#31c9ba1c}
.lab button:disabled{opacity:.55;cursor:default}
.lab .warn{color:var(--warning,#ffb851)}
.lab select,.lab input{max-width:100%;width:auto;padding:6px;border:1px solid #8798ae55;border-radius:5px;background:var(--panel,#161d26);color:var(--text,#edf4fa)}
.lab pre{white-space:pre-wrap;max-height:300px;overflow:auto}
</style>
