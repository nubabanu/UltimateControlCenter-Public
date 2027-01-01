<script setup>
import PlaybackSignal from './PlaybackSignal.vue';
import { ref, shallowRef, computed, watch, onMounted, onBeforeUnmount } from 'vue';
import { api } from '../stores/appStore';
import { translatePhrase as tr } from '../composables/useI18n';
import { startVisibilityAwarePoll, isUiHiddenOrMinimized } from '../utils/visibilityPoll';
import { finite,mib,gib,pct,sumKnown,gpuDevice,processRows,historyPath,compareRows,continuousPlayback } from '../utils/resourceAccounting';
const emit=defineEmits(['section']);
const metrics=[
  ['gpu','GPU engine','%',100,'#43dfc1'],['clock','Core clock','MHz',null,'#74b9ff'],
  ['hot','Hotspot','°C',110,'#ffb369'],['power','GPU power','W',null,'#f8cb65'],
  ['cpu','CPU','%',100,'#cd98fa'],['ram','RAM in use','GiB',null,'#77c3ff'],
  ['vram','Dedicated','MiB',null,'#43dfc1'],['fan','Fan','RPM',null,'#ffa0c2'],
  ['edge','GPU edge','°C',110,'#f0a94c'],['memTemp','VRAM temperature','°C',110,'#ff977f'],
  ['cpuTemp','CPU temperature','°C',110,'#d39dfd'],['fps','Game FPS','FPS',null,'#55e7b4'],
  ['frame','Frame time','ms',null,'#eeb749'],['commit','Commit','GiB',null,'#92c6fb'],
  ['shared','Shared GPU','MiB',null,'#89eace'],['memory','Memory clock','MHz',null,'#8dbcff']
];
const columns=[['ram','Private RAM'],['vram','Dedicated'],['shared','Shared GPU'],['gpu','GPU %'],['cpu','CPU %'],['working','Working set'],['commit','Commit']];
const preference='ucc.live-resources.v1';
let cached={};
try{cached=JSON.parse(localStorage.getItem(preference))||{};}catch{/* Use local defaults. */}
const choice=(key,values)=>values.includes(cached[key])?cached[key]:values[0];
const sensorList=computed(()=>[
  ['GPU load',native.value.gpuUtil,'%'],['Core',native.value.gpuClock,'MHz'],['Memory',native.value.gpuMemClockMhz,'MHz'],
  ['Voltage',native.value.gpuVoltageMv,'mV'],['Fan',native.value.gpuFanPct,'%'],['Edge',native.value.gpuTemp,'°C'],['Junction',native.value.gpuHotSpot,'°C'],
  ['VRAM',native.value.gpuMemTemp,'°C'],['PCIe generation',native.value.pcieGen,''],['Lanes',native.value.pcieLanes,''],
  ['CPU',board.value.cpuTemp,'°C'],['CPU PPT',board.value.cpuPpt,'W'],['CPU fan',board.value.cpuFan1,'RPM'],
  ['Pump',board.value.cpuPump,'RPM'],['CPU Vcore',board.value.cpuVcore,'V'],['12 V rail',board.value.rail12V,'V'],
  ['CPU VRM',board.value.cpuVrmTemp,'°C'],['RAM',board.value.ramTemp,'°C'],['PPT limit',board.value.pptLimitPct,'%'],
  ['Thermal limit',board.value.thermalLimitPct,'%'],['TDC limit',board.value.tdcLimitPct,'%'],['EDC limit',board.value.edcLimitPct,'%'],
  ['WHEA count',board.value.wheaErrors,''],['Average',tel.value.game?.avgFps,'FPS'],['1% low',tel.value.game?.low1Fps,'FPS'],
  ['0.1% low',tel.value.game?.low01Fps,'FPS'],['P99',tel.value.game?.p99Ms,'ms'],['Stutters',tel.value.game?.stutters,'']
]);
const defaultFields=metrics.slice(0,8).map(([k])=>k);
const supported=metrics.filter(([k])=>Array.isArray(cached.fields)&&cached.fields.includes(k)).map(([k])=>k);
const prefs=ref({ms:choice('ms',[2000,1000,3000,4000]),range:choice('range',[60,30,120,180]),
  pageSize:choice('pageSize',[10,20,50]),grouped:choice('grouped',[true,false]),fields:supported.length?supported:defaultFields,
  sort:choice('sort',columns.map(([k])=>k)),desc:choice('desc',[true,false]),ramWarning:choice('ramWarning',[85,75,90,95])});
const search=ref(''),page=ref(0),pause=ref(false),error=ref(''),busy=ref(false),volatile=ref(false),device=ref('');
const snapshot=shallowRef(null),history=shallowRef([]),selected=ref(''),pin=shallowRef(null),hover=ref(null);
const mem=computed(()=>snapshot.value?.processes||{}),gpu=computed(()=>snapshot.value?.gpu||{});
const tel=computed(()=>snapshot.value?.telemetry||{}),native=computed(()=>tel.value.native||{}),board=computed(()=>tel.value.board||{});
const adapter=computed(()=>gpuDevice(snapshot.value,device.value));
const rows=computed(()=>processRows(snapshot.value,adapter.value?.device,prefs.value.grouped));
const engineRows=computed(()=>(gpu.value.engines||[]).filter(g=>g.device===adapter.value?.device).sort((a,b)=>b.busyPct-a.busyPct));
const privateMiB=computed(()=>sumKnown((mem.value.processes||[]).map(r=>mib(r.privateResidentBytes))));
const rest=computed(()=>{
  const used=mib(mem.value.inUseBytes),observed=privateMiB.value;
  return finite(used)&&finite(observed)&&used>=observed?used-observed:null;
});
const active=computed(()=>rows.value.find(r=>r.key===selected.value));
const filtered=computed(()=>{
  const q=search.value.trim().toLowerCase();
  return rows.value.filter(r=>!q||r.name.toLowerCase().includes(q)||r.pids.some(pid=>String(pid).includes(q)))
    .sort((a,b)=>compareRows(a,b,prefs.value.sort,prefs.value.desc));
});
const pages=computed(()=>Math.max(1,Math.ceil(filtered.value.length/prefs.value.pageSize)));
const visibleRows=computed(()=>filtered.value.slice(page.value*prefs.value.pageSize,(page.value+1)*prefs.value.pageSize));
const fmt=(n,d=1)=>finite(n)?n.toLocaleString(undefined,{maximumFractionDigits:d}):'—';
const ts=t=>t?new Date(t).toLocaleTimeString():'—';
const units=k=>['gpu','cpu'].includes(k)?'%':' MiB';
const delta=(a,b)=>finite(a)&&finite(b)?(a>b?'+':'')+fmt(a-b,2):'—';
const current=computed(()=>history.value.at(-1));
const highest=computed(()=>rows.value.filter(p=>finite(p.gpu)).sort((a,b)=>b.gpu-a.gpu)[0]);
const warnings=computed(()=>{
  const list=[];
  if(!adapter.value&&device.value)list.push('The selected adapter is unavailable. Switch to Auto or select another adapter.');
  if(native.value.gpuTemp>=90||native.value.gpuHotSpot>=95||native.value.gpuMemTemp>=94)list.push('Cooling alert. Pause the workload and check the fan readings and driver limits below before adding load.');
  if(pct(mem.value.inUseBytes,mem.value.totalBytes)>=prefs.value.ramWarning)list.push('High RAM use. Sort by Private RAM and inspect growth before closing an app.');
  if(pct(mem.value.commitBytes,mem.value.commitLimitBytes)>=90)list.push('Commit is near its limit. Save work and compare private commit by process.');
  if(/^dwm(\.exe)?$/i.test(highest.value?.name)&&highest.value.gpu>=20)list.push('Windows is composing the desktop. Pin a baseline, minimize animated windows or overlays one at a time, then compare GPU time. Keep Desktop Window Manager running.');
  return list;
});
const help=computed(()=>{
  const name=active.value?.name||'';
  if(/^(dwm|csrss|system|svchost|memory compression)(\.exe)?$/i.test(name))return 'Windows component. Leave it running. Compare with animated windows minimized and check whether memory pressure falls after normal applications exit.';
  if(/AMDRSSrcExt|RadeonSoftware|obs64|gamebar/i.test(name))return 'Check the capture utility for desktop recording, replay buffers and overlays. Compare one option at a time. Save any replay you need first.';
  if(/webview2|chrome|firefox|discord|msedge|chatgpt/i.test(name))return 'These processes may serve several windows. Expand by PID, then close one unused tab or view normally and measure the difference.';
  if(/rtss|afterburner|hwinfo|capframex|presentmon/i.test(name))return 'Check for duplicate monitoring or recording providers. Keep one frame source and compare with secondary overlays hidden.';
  if(/ultimatecontrolcenter/i.test(name))return 'Try a longer sample interval or minimize UCC. Collection from this panel pauses when hidden. Compare usage after reopening.';
  return 'Pin a baseline, save any open work, and close the application normally if you do not need it. Compare memory and frame times again. Allocated memory alone does not establish a problem.';
});
const charts=computed(()=>metrics.filter(([k])=>prefs.value.fields.includes(k)).map(([k,title,unit,limit,color])=>{
  const vals=history.value.map(x=>x[k]),numbers=vals.filter(finite);
  const ceiling=limit||(k==='vram'?adapter.value?.capacityMb:k==='ram'?gib(mem.value.totalBytes):k==='commit'?gib(mem.value.commitLimitBytes):null);
  const top=Math.max(ceiling||1,...numbers);
  return {k,title,unit,color,top,peak:numbers.length?Math.max(...numbers):null,
    path:historyPath(vals,top),value:vals[hover.value??(vals.length-1)]};
}));
let disposed=false,stop=null,revision=0;
function reset(){
  history.value=[];pin.value=null;hover.value=null;selected.value='';page.value=0;
}
function append(data){
  const next=gpuDevice(data,device.value);
  if(current.value?.device&&next?.device&&next.device!==current.value.device)reset();
  const ram=data.processes||{},t=data.telemetry||{},n=t.native||{};
  const selectedRow=active.value;
  const entry={time:data.checkedUtc,device:next?.device??current.value?.device,gpu:next?.busyPct,clock:n.gpuClock,hot:n.gpuHotSpot,
    power:n.gpuPower,cpu:ram.cpuPct,ram:gib(ram.inUseBytes),vram:next?.dedicatedMb,fan:n.gpuFanRpm,
    edge:n.gpuTemp,memTemp:n.gpuMemTemp,cpuTemp:t.board?.cpuTemp,fps:t.game?.liveFps,frame:t.game?.frameMs,
    commit:gib(ram.commitBytes),shared:next?.sharedMb,memory:n.gpuMemClockMhz,
    process:selectedRow?{key:selectedRow.key,ram:selectedRow.ram,vram:selectedRow.vram,gpu:selectedRow.gpu}:null};
  const items=history.value.slice(1-prefs.value.range);
  if(items.length&&Date.parse(entry.time)-Date.parse(items.at(-1).time)>prefs.value.ms*2.5)items.push({time:null});
  history.value=[...items,entry].slice(-prefs.value.range);
}
async function sample(manual=false){
  if(disposed||busy.value||isUiHiddenOrMinimized()||(!manual&&pause.value))return;
  busy.value=true;
  const id=revision;
  try{
    const reply=await api('/api/experience/live-resources');
    if(disposed||revision!==id||isUiHiddenOrMinimized())return;
    if(!reply?.ok||!reply.processes)throw Error(reply?.message||tr('Live counters unavailable.'));
    if(pin.value?.player&&!continuousPlayback(snapshot.value?.player,reply.player,prefs.value.ms)){
      pin.value={...pin.value,player:null,interrupted:true};
    }
    error.value='';snapshot.value=reply;append(reply);
    if(page.value>=pages.value)page.value=pages.value-1;
  }catch(e){if(!disposed&&id===revision)error.value=e.message;}
  finally{busy.value=false;}
}
function schedule(){
  stop?.();stop=null;
  if(!pause.value&&!disposed)stop=startVisibilityAwarePoll(()=>sample(),prefs.value.ms,{immediate:true,runOnResume:true});
}
function sort(k){
  if(k===prefs.value.sort)prefs.value.desc=!prefs.value.desc;
  else{prefs.value.sort=k;prefs.value.desc=true;}
  page.value=0;
}
function baseline(){pin.value={...current.value,player:snapshot.value?.player,rows:new Map(rows.value.map(p=>[p.key,p]))};}
function select(r){selected.value=selected.value===r.key?'':r.key;}
function point(e){
  const rect=e.currentTarget.getBoundingClientRect();
  if(rect.width>0&&history.value.length)hover.value=Math.round(Math.min(1,Math.max(0,(e.clientX-rect.left)/rect.width))*(history.value.length-1));
}
function processPath(key){
  const values=history.value.map(x=>x.process?.key===selected.value?x.process[key]:null);
  return historyPath(values,Math.max(1,...values.filter(finite)));
}
watch([pause,()=>prefs.value.ms],()=>{revision++;schedule();});
watch([device,()=>prefs.value.grouped],()=>{reset();if(snapshot.value)append(snapshot.value);});
watch([search,()=>prefs.value.pageSize],()=>{page.value=0;});
watch(()=>prefs.value.range,value=>{hover.value=null;history.value=history.value.slice(-value);});
watch(prefs,()=>{try{localStorage.setItem(preference,JSON.stringify(prefs.value));}catch{volatile.value=true;}},{deep:true});
onMounted(schedule);
onBeforeUnmount(()=>{disposed=true;revision++;stop?.();});
</script>

<template>
  <div class="live-panel">
    <div class="lm-head">
      <div>
        <div class="lm-eyebrow"><i :class="{stale:pause||error||!current}"></i>{{ tr(pause?'Paused':error?'Last reading':current?'Live':'Connecting') }} · {{ ts(current?.time) }}</div>
        <h2>{{ tr('Performance monitor') }}</h2>
      </div>
      <div class="lm-tools">
        <label>{{ tr('Sample every') }}
          <select v-model.number="prefs.ms"><option v-for="n in [1000,2000,3000,4000]" :key="n" :value="n">{{n/1000}} s</option></select>
        </label>
        <button class="btn btn-sm" @click="pause=!pause">{{tr(pause?'Resume':'Pause')}}</button>
        <button class="btn btn-sm" :disabled="busy" @click="sample(true)">{{tr('Sample now')}}</button>
        <button class="btn btn-sm btn-emerald" :disabled="!current" @click="baseline">{{tr(pin?'Replace baseline':'Pin baseline')}}</button>
        <button v-if="pin" class="btn btn-sm" @click="pin=null">{{tr('Unpin')}}</button>
      </div>
    </div>
    <p v-if="error" class="lm-warn" role="alert">{{error}}</p>
    <p v-if="mem.message" class="lm-warn">{{mem.message}}</p>
    <p v-for="warning in warnings" :key="warning" class="lm-warn">{{tr(warning)}}</p>
    <details class="lm-config">
      <summary>{{tr('Configure charts and alerts')}} · {{prefs.fields.length}} / {{metrics.length}} · {{history.length}} / {{prefs.range}} {{tr('samples')}}</summary>
      <div class="lm-options">
        <label v-for="[k,title] of metrics" :key="k">
          <input v-model="prefs.fields" type="checkbox" :value="k" :disabled="prefs.fields.length===1&&prefs.fields.includes(k)" /> {{tr(title)}}
        </label>
      </div>
      <div class="lm-tools">
        <label>{{tr('History')}} <select v-model.number="prefs.range"><option v-for="n in [30,60,120,180]" :key="n" :value="n">{{n}} {{tr('samples')}}</option></select></label>
        <label>{{tr('RAM alert')}} <select v-model.number="prefs.ramWarning"><option v-for="p in [75,85,90,95]" :key="p" :value="p">{{p}}%</option></select></label>
        <button class="btn btn-sm" @click="prefs.fields=defaultFields.slice()">{{tr('Default charts')}}</button>
        <button class="btn btn-sm" @click="reset">{{tr('Clear history')}}</button>
      </div>
      <p>{{tr('Settings stay on this PC. Samples and the baseline stay in this view until you close it or change adapter or grouping. Collection pauses while minimized. A gap means there was no recent sample.')}}</p>
      <p v-if="volatile" class="lm-warn">{{tr('Settings could not be saved.')}}</p>
    </details>
    <div class="lm-tools lm-context">
      <label>{{tr('Windows adapter')}}
        <select v-model="device">
          <option value="">{{tr('Auto · most dedicated memory in use')}}</option>
          <option v-for="a in gpu.adapters" :key="a.device" :value="a.device">{{a.name||a.device}} · {{fmt(a.dedicatedMb,0)}} MiB</option>
        </select>
      </label>
      <span :title="adapter?.device">{{adapter?.name||adapter?.device||'—'}} · {{adapter?.engine||tr(gpu.ratesReady?'No engine reading':'Waiting for two samples')}}</span>
      <span v-if="tel.primaryGpuName">{{tr('Hardware sensors')}} · {{tel.primaryGpuName}} · {{tel.telemetryBackend}} {{tel.gpuPowerSource||''}}</span>
      <span v-if="pin" class="lm-mark">{{tr('Comparing with')}} {{ts(pin.time)}}</span>
      <span v-if="hover!==null">{{tr('Cursor')}} {{ts(history[hover]?.time)}}</span>
    </div>
    <PlaybackSignal v-if="snapshot?.player" :player="snapshot.player" :reference="pin?.player" />
    <p v-if="snapshot?.player&&pin?.interrupted">{{tr('Playback changed, paused or lost coverage. Pin a new baseline during continuous playback to compare frame drops.')}}</p>
    <div class="lm-charts">
      <article v-for="c in charts" :key="c.k" :style="{'--plot':c.color}" class="lm-chart">
        <div class="lm-pair"><span>{{tr(c.title)}}</span><small v-if="pin">Δ {{delta(c.value,pin[c.k])}} {{c.unit}}</small></div>
        <strong>{{fmt(c.value, c.unit==='GiB'||c.unit==='ms'?2:1)}} <small>{{c.unit}}</small></strong>
        <svg viewBox="0 0 100 35" preserveAspectRatio="none" @pointermove="point" @pointerleave="hover=null" role="img" :aria-label="tr(c.title)+' '+fmt(c.value)+' '+c.unit">
          <path d="M0 2H100M0 17.5H100M0 33H100" class="lm-grid" vector-effect="non-scaling-stroke" />
          <path :d="c.path" vector-effect="non-scaling-stroke" />
          <path v-if="hover!==null" :d="'M'+(history.length<=1?100:100*hover/(history.length-1))+' 0v35'" class="lm-cursor" vector-effect="non-scaling-stroke" />
        </svg>
        <div class="lm-pair"><small>{{tr('Peak')}} {{fmt(c.peak)}}</small><small v-if="finite(c.peak)">0 – {{fmt(c.top)}} {{c.unit}}</small><small v-else>{{tr('No data')}}</small></div>
      </article>
    </div>
    <div class="lm-memory">
      <section>
        <div class="lm-pair"><h3>{{tr('Physical RAM')}}</h3><span>{{fmt(gib(mem.inUseBytes),2)}} / {{fmt(gib(mem.totalBytes),2)}} GiB</span></div>
        <div class="lm-bar" aria-hidden="true">
          <i :style="{width:(pct(privateMiB,mib(mem.totalBytes))||0)+'%'}"></i>
          <i :style="{width:(pct(rest,mib(mem.totalBytes))||0)+'%'}"></i>
        </div>
        <div class="lm-pair"><span>{{tr('Private in processes')}}</span><b>{{fmt(privateMiB,0)}} MiB</b></div>
        <div class="lm-pair"><span>{{tr('Other in use, estimated')}}</span><b>{{fmt(rest,0)}} MiB</b></div>
        <div class="lm-pair"><span>{{tr('Available')}}</span><b>{{fmt(mib(mem.availableBytes),0)}} MiB</b></div>
        <details>
          <summary>{{tr('Cache, pools and commit')}}</summary>
          <p>{{tr('Other includes shared pages, Windows, drivers and unreadable processes. Standby memory can be reused. Cache, working sets and pools overlap. Commit includes virtual memory. These figures do not add up to physical RAM.')}}</p>
          <div v-for="[key,caption] of [['standbyBytes','Standby'],['freeBytes','Free and zeroed'],['modifiedBytes','Modified'],['cacheBytes','System cache'],['pagedPoolBytes','Paged pool'],['nonPagedPoolBytes','Nonpaged pool'],['commitBytes','Commit'],['commitLimitBytes','Commit limit']]" :key="key" class="lm-pair"><span>{{tr(caption)}}</span><b>{{fmt(mib(mem[key]),0)}} MiB</b></div>
        </details>
      </section>
      <section>
        <div class="lm-pair"><h3>{{tr('Graphics memory')}}</h3><span>{{fmt(adapter?.busyPct)}}% {{tr('busy')}}</span></div>
        <div class="lm-pair"><span>{{tr('Adapter dedicated')}}</span><b>{{fmt(adapter?.dedicatedMb)}}<template v-if="finite(adapter?.capacityMb)"> / {{fmt(adapter.capacityMb,0)}}</template> MiB</b></div>
        <div class="lm-pair"><span>{{tr('Shared system memory')}}</span><b>{{fmt(adapter?.sharedMb)}} MiB</b></div>
        <p>{{tr('One GPU allocation can appear in several processes. Use the adapter total above. GPU % is the busiest engine, independent of clock speed.')}}</p>
        <details>
          <summary>{{tr('GPU engines')}} · {{engineRows.length}}</summary>
          <p>{{adapter?.device||'—'}}</p>
          <div v-for="e in engineRows" :key="e.index+'-'+e.engine" class="lm-pair"><span>{{e.index}} · {{e.engine}}</span><b>{{fmt(e.busyPct)}}%</b></div>
        </details>
      </section>
    </div>
    <section class="lm-process">
      <div class="lm-head">
        <h3>{{tr('Processes')}} <small>{{filtered.length}} / {{rows.length}}</small></h3>
        <div class="lm-tools">
          <input v-model="search" type="search" :placeholder="tr('Find a process or PID')" :aria-label="tr('Find a process or PID')" />
          <label><input v-model="prefs.grouped" type="checkbox" /> {{tr('Group by name')}}</label>
          <label>{{tr('Rows')}} <select v-model.number="prefs.pageSize"><option v-for="n in [10,20,50]" :key="n" :value="n">{{n}}</option></select></label>
        </div>
      </div>
      <p>{{tr('Select a process for guidance. Memory is in MiB. Private RAM excludes shared pages. Groups show the busiest member for GPU %, and totals of reported values for the other columns. A dash means unavailable.')}}</p>
      <div v-if="selected" class="lm-selected">
        <div class="lm-pair"><b>{{active?.name||tr('Process no longer observed')}}</b><button class="btn btn-sm" @click="selected=''">{{tr('Close details')}}</button></div>
        <template v-if="active">
          <p>PID {{active.pids.join(', ')}} · {{active.engine||'—'}} <span v-if="!prefs.grouped"> · {{tr('Started')}} {{ts(active.startedUtc)}}</span></p>
          <div class="lm-traces">
            <div v-for="[key,title] in columns.filter(([k])=>['ram','vram','gpu'].includes(k))" :key="key">
              <small>{{tr(title)}} · {{fmt(active[key])}}{{units(key)}} <span v-if="pin">Δ {{delta(active[key],pin.rows.get(active.key)?.[key])}}</span></small>
              <svg viewBox="0 0 100 35" preserveAspectRatio="none" aria-hidden="true"><path :d="processPath(key)" vector-effect="non-scaling-stroke" /></svg>
            </div>
          </div>
          <p>{{tr('Traces start on selection.')}} {{tr(help)}}</p>
        </template>
      </div>
      <div class="lm-scroll">
        <table>
          <thead><tr><th>{{tr('Process')}}</th>
            <th v-for="[k,title] of columns" :key="k" :aria-sort="prefs.sort===k?(prefs.desc?'descending':'ascending'):'none'">
              <button @click="sort(k)">{{tr(title)}} {{prefs.sort===k?(prefs.desc?'↓':'↑'):''}}</button>
            </th>
          </tr></thead>
          <tbody><tr v-for="r of visibleRows" :key="r.key" :class="{pinned:selected===r.key}" @click="select(r)">
            <td><button :aria-pressed="selected===r.key" @click.stop="select(r)">{{r.name}} <small>{{prefs.grouped?(r.pids.length>1?'×'+r.pids.length:''):'#'+r.pids[0]}}</small></button></td>
            <td v-for="[k] of columns" :key="k">{{fmt(r[k])}}<small v-if="pin&&finite(r[k])&&finite(pin.rows.get(r.key)?.[k])"> Δ {{delta(r[k],pin.rows.get(r.key)[k])}}</small></td>
          </tr></tbody>
        </table>
      </div>
      <div class="lm-pair">
        <span>{{mem.logicalCores||'—'}} {{tr('logical CPUs')}} · {{tr('CPU interval')}} {{fmt(mem.sampleMs,0)}} ms</span>
        <div class="lm-tools"><button class="btn btn-sm" :disabled="!page" @click="page--">{{tr('Previous')}}</button>{{page+1}} / {{pages}}<button class="btn btn-sm" :disabled="page+1>=pages" @click="page++">{{tr('Next')}}</button></div>
      </div>
    </section>
    <details class="lm-config">
      <summary>{{tr('Sensor readings and sources')}} · {{tel.telemetryBackend||'—'}} · {{tel.gpuVendor||'—'}}</summary>
      <p>{{tr('Board readings show when UCC last read shared memory. The upstream sensor update time is unknown. Windows counters follow the adapter selector. Hardware sensors below and their charts always use the GPU monitored by UCC. One fan channel cannot establish the health of every fan.')}}</p>
      <p>{{tr('Power source')}} {{tel.gpuPowerSource||'—'}} · HWiNFO {{tr(tel.hwInfoSource==='registry_vsb_gadget'?'Registry only · age unknown':tel.hwInfoSm2Expired?'Shared memory unavailable':tel.board?'Shared memory read':'Unavailable')}} · {{tr('Frame source')}} {{tel.game?.frameSource||'—'}}</p>
      <div class="lm-readings"><div v-for="[caption,value,unit] of sensorList" :key="caption" class="lm-pair"><span>{{tr(caption)}}</span><b>{{fmt(value,2)}} {{unit}}</b></div></div>
    </details>
    <div class="lm-head">
      <span>{{tr('For a performance comparison, use the same scene and settings on both runs.')}}</span>
      <div class="lm-tools">
        <button class="btn btn-sm" @click="emit('section','benchmarks')">{{tr('Compare game runs')}}</button>
        <button class="btn btn-sm" @click="emit('section','hardware')">{{tr('Hardware controls')}}</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.live-panel{--lm-border:color-mix(in srgb,currentColor 14%,transparent);--lm-card:color-mix(in srgb,currentColor 3%,transparent);--lm-ink:var(--text-main,#e5ebf5);--lm-sub:color-mix(in srgb,currentColor 74%,transparent);--lm-accent:#64dabc;display:grid;grid-template-columns:minmax(0,1fr);gap:12px;margin:12px 0 16px;padding:16px;color:var(--lm-ink);font-size:13px;font-variant-numeric:tabular-nums;background:var(--bg-card,#10141b);border:1px solid var(--lm-border);border-radius:11px;line-height:1.55;container-type:inline-size}
.lm-head,.lm-tools,.lm-pair,.lm-options{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
.lm-head,.lm-pair{justify-content:space-between}
.lm-head h2,.live-panel h3{margin:0;line-height:1.3;font-weight:650;letter-spacing:-.02em}
.lm-head h2{font-size:21px}.live-panel h3{font-size:15px}
.lm-eyebrow{font-size:11px;font-weight:600;letter-spacing:.08em;text-transform:uppercase;color:var(--lm-accent)}
.lm-eyebrow i{display:inline-block;width:7px;height:7px;margin-right:5px;border-radius:50%;background:var(--lm-accent)}
.lm-eyebrow i.stale{background:#ffbf69}
.live-panel label{display:inline-flex;align-items:center;flex-wrap:wrap;gap:6px;max-width:100%}
.live-panel input[type=search],.live-panel select{width:auto;max-width:100%;border-radius:5px;border:1px solid var(--lm-border);background:var(--bg-input,#171d26);color:inherit;font:inherit;min-height:30px;padding:3px 8px}
.live-panel input[type=checkbox]{accent-color:var(--lm-accent)}
.live-panel :focus-visible{outline:2px solid #6abcf2;outline-offset:2px}
.live-panel p{margin:5px 0;color:var(--lm-sub)}
.live-panel small{font-size:11px;color:var(--lm-sub);font-weight:450}
.live-panel .lm-warn{background:#e8a34212;border-left:3px solid #ffbd71;color:#ffca88;padding:9px 12px;margin:0}
.live-panel summary{cursor:pointer;line-height:23px;font-weight:550}
.lm-options{margin:8px 0;gap:8px 18px}.lm-config{padding:8px 12px;background:var(--lm-card);border-radius:6px}
.lm-context,.lm-process p{font-size:12px}.lm-mark{color:var(--lm-accent);margin-left:auto}
.lm-charts,.lm-readings{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:10px}
.lm-chart,.lm-memory section,.lm-process,.lm-selected{min-width:0;padding:12px 14px;border:1px solid var(--lm-border);border-radius:8px;background:var(--lm-card)}
.lm-chart{padding:10px 12px;background:linear-gradient(180deg,color-mix(in srgb,var(--plot) 6%,transparent),transparent)}
.lm-chart strong{font-size:clamp(20px,2.4cqw,26px);font-weight:600;letter-spacing:-.04em;color:var(--plot)}.lm-chart strong small{letter-spacing:0}
.live-panel svg{display:block;width:100%;height:62px;overflow:visible;cursor:crosshair;margin:3px 0}
.live-panel path{fill:none;stroke:var(--plot,var(--lm-accent));stroke-width:1.75;stroke-linecap:round;stroke-linejoin:round}
.live-panel path.lm-grid{stroke:var(--lm-border);stroke-width:1;stroke-dasharray:3 3}
.live-panel path.lm-cursor{stroke:currentColor;stroke-width:1}
.lm-memory,.lm-traces{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:10px}
.lm-memory details{margin-top:5px;font-size:12px}
.lm-memory h3{margin-bottom:4px}.lm-memory p{font-size:12px;max-width:80ch}
.lm-bar{display:flex;overflow:hidden;height:6px;background:var(--lm-border);border-radius:9px;margin:7px 0 10px}
.lm-bar i:first-child{background:#75c5fb}.lm-bar i+i{background:#8c87bf}
.lm-process{background:transparent}
.lm-scroll{overflow:auto;max-height:440px;margin:10px 0}
.lm-scroll table{border-collapse:collapse;min-width:100%;font-size:12px;white-space:nowrap;line-height:1.5}
.lm-scroll th,.lm-scroll td{text-align:right;border-bottom:1px solid var(--lm-border);padding:6px 9px}
.lm-scroll th{position:sticky;top:0;background:var(--bg-card,#141922);z-index:1}
.lm-scroll th:first-child,.lm-scroll td:first-child{text-align:left}
.lm-scroll button{border:0;background:none;color:inherit;font:inherit;cursor:pointer;padding:1px 0}
.lm-scroll th[aria-sort=descending],.lm-scroll th[aria-sort=ascending],.lm-scroll td small{color:var(--lm-accent)}
.lm-scroll tr{cursor:pointer}.lm-scroll tr:hover,.lm-scroll tr.pinned,.lm-selected{background:#64dabc10}
.lm-selected{overflow-wrap:anywhere;border-color:#64dabc45}.lm-traces{grid-template-columns:repeat(3,minmax(0,1fr))}.lm-traces svg{height:36px;cursor:default}
.lm-readings{gap:4px 20px;font-size:12px}
@container(max-width:850px){.lm-charts,.lm-readings{grid-template-columns:repeat(2,minmax(0,1fr))}.lm-mark{margin-left:0}}
@container(max-width:610px){.lm-memory,.lm-traces{grid-template-columns:1fr}}
@container(max-width:410px){.lm-charts,.lm-readings{grid-template-columns:1fr}}
</style>
