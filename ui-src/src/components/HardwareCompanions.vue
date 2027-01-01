<script setup>
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import { api, navigateToFeature, notify, openExternalUrl } from '../stores/appStore';
import { uiLang } from '../composables/useI18n';
import { cpuZSummary,evidenceLabel,hardwareText,resultRecord,selectedBinary,distinctSapphire,matchingSensors,requestRecorderFocus } from '../utils/hardwareCompanions';

const props=defineProps({inMonitor:Boolean});
const emit=defineEmits(['jump']);
const t=k=>hardwareText[k]?.[({de:1,tr:2})[uiLang.value]??0]||k;
const when=v=>new Date(v).toLocaleString(uiLang.value);
const snapshot=ref(null),busy=ref(false),failed=ref(false),other=ref(false),launching=ref('');
const selected=ref({}),fileSummary=ref(null),fileError=ref(false),fallback=ref(null);
const board=ref(''),fans=ref(['unknown','unknown','unknown']),test=ref('memory'),minutes=ref(10),outcome=ref('uncertain');
const records=ref({}),undo=ref({}),boards=computed(()=>distinctSapphire(snapshot.value?.boards||[]));
const readings=computed(()=>matchingSensors(snapshot.value,board.value));
const model=kind=>kind==='trixx'?board.value:'local';
const key=kind=>'ucc.hardware-note.v1.'+kind+'.'+model(kind);
const active=computed(()=>snapshot.value?.tools.filter(v=>v.compatibility!=='other'||other.value)||[]);
const validFiles=row=>row.files.filter(f=>f.trusted);
const binary=row=>selectedBinary(row,selected.value);
const metric=(n,u)=>Number.isFinite(n)?n+' '+u:'—';
const goal=id=>id==='presentmon'?'overlays':!props.inMonitor?'live':['occt','cpuz'].includes(id)?'firmware':'tuning';
let abort=null;
function jump(id) {
  const target=goal(id);
  if(target==='overlays')requestRecorderFocus();
  if(props.inMonitor)emit('jump',target);
  else navigateToFeature({tab:'tab-perf',subTab:target==='overlays'?'hardware':target});
}
function fromDisk(kind) {
  let data=null;
  try {data=resultRecord(JSON.parse(localStorage.getItem(key(kind))||'null'),kind,model(kind));} catch {}
  records.value[kind]=data;
  delete undo.value[kind];
  if(kind==='trixx')fans.value=data?.fans?.slice()||['unknown','unknown','unknown'];
  else {
    test.value=data?.test||'memory';
    minutes.value=data?.minutes||10;
    outcome.value=data?.result||'uncertain';
  }
}
watch(board,()=>fromDisk('trixx'));
function make(kind) {
  return resultRecord({at:Date.now(),kind,model:model(kind),fans:fans.value,
    test:test.value,minutes:minutes.value,result:outcome.value},kind,model(kind));
}
function change(kind,value,restore=false) {
  try {
    if(value)localStorage.setItem(key(kind),JSON.stringify(value));
    else localStorage.removeItem(key(kind));
    const previous=records.value[kind]||null;
    fromDisk(kind);
    if(!restore)undo.value[kind]=previous;
  }catch{notify(t('storage'),true);}
}
async function scan(){
  if(busy.value||launching.value)return;
  failed.value=false;
  busy.value=true;
  const controller=new AbortController();abort=controller;
  try{
    const opts={signal:controller.signal};
    const [data,overlay]=await Promise.all([
      api('/api/setup/hardware',undefined,opts),api('/api/overlay/status',undefined,opts).catch(()=>null)
    ]);
    if(!data?.ok||!Array.isArray(data.tools)||!Array.isArray(data.boards))throw new Error();
    snapshot.value=data;
    fallback.value=overlay?.config?.presentMonFallback??null;
    if(!boards.value.some(b=>b.model===board.value))board.value=boards.value.length===1?boards.value[0].model:'';
    fromDisk('occt');
    for(const i of data.tools)if(selected.value[i.id]&&!binary(i))delete selected.value[i.id];
  }catch{if(!controller.signal.aborted){failed.value=true;snapshot.value=null;}}
  finally{busy.value=false;abort=null;}
}
onBeforeUnmount(()=>abort?.abort());
async function openTool(item) {
  const file=binary(item);
  if(!file?.trusted||!file.key||busy.value||launching.value||item.consoleOnly||item.compatibility==='other')return;
  launching.value=item.id;
  try {
    const reply=await api('/api/setup/hardware/open',{id:item.id,key:file.key,confirmed:true});
    notify(reply?.message||t('retry'),!reply?.ok);
    if(reply?.state==='refresh'){delete selected.value[item.id];snapshot.value=null;}
  } catch {notify(t('retry'),true);}
  finally {launching.value='';await scan();}
}
let readId=0;
async function parseFile(event){
  const n=++readId, file=event.target.files?.[0];
  event.target.value='';
  fileSummary.value=null;fileError.value=false;
  if(!file)return;
  try {
    if(file.size>4194304||!file.name.toLowerCase().endsWith('.txt'))throw new Error();
    const value=cpuZSummary(await file.text());
    if(!value)throw new Error();
    if(readId===n)fileSummary.value={...value,time:file.lastModified};
  }catch{if(readId===n)fileError.value=true;}
}
function expand(e){if(e.currentTarget.open)scan();}
</script>

<template>
  <details class="hc" @toggle="expand">
    <summary>{{t('title')}} <span>· TriXX · AMD · CPU-Z · OCCT · PresentMon</span></summary>
    <div class="hc-line">
      <small>{{t('optional')}}</small>
      <button class="btn btn-sm" type="button" :disabled="busy||!!launching" @click="scan">{{t(busy?'read':'refresh')}}</button>
    </div>
    <p v-if="failed" role="alert">{{t('retry')}}</p>
    <template v-if="snapshot">
      <div class="hc-line">
        <small>{{t('observed')}} · {{when(snapshot.checkedUtc)}} · {{snapshot.boards.map(b=>b.name).join(' · ')||t('unknown')}}</small>
        <label v-if="snapshot.tools.some(x=>x.compatibility==='other')"><input v-model="other" type="checkbox"> {{t('options')}}</label>
      </div>
      <div class="hc-grid">
        <section v-for="item in active" :key="item.id" :data-hardware="item.id">
          <div class="hc-line">
            <strong>{{item.name}}</strong>
            <span class="hc-tag" :class="{warn:['unverified','process'].includes(evidenceLabel(item))}">{{t(evidenceLabel(item))}}</span>
          </div>
          <small v-if="item.compatibility!=='general'">{{t(item.compatibility)}}</small>
          <p>{{t(item.id)}}</p>
          <template v-if="item.id==='trixx'">
            <div v-if="readings?.primaryGpuName" class="hc-metrics">
              {{readings.primaryGpuName}} · {{metric(readings.gpuFanRpm,'RPM')}} · {{metric(readings.gpuFanPct,'%')}}
              · GPU {{metric(readings.gpuEdgeTemp,'°C')}} · Hotspot {{metric(readings.gpuHotSpotTemp,'°C')}}
            </div>
            <p v-if="!boards.length">{{t('restricted')}}</p>
            <label v-if="boards.length>1">{{t('model')}}
              <select v-model="board"><option value="">{{t('unknown')}}</option>
                <option v-for="(b,i) in boards" :key="i" :value="b.model">{{b.name}} · {{b.model}}</option>
              </select>
            </label>
          </template>
          <template v-else-if="item.id==='adrenalin'&&item.compatibility==='radeon'">
            <div class="hc-metrics">{{snapshot.limits||t('unknown')}}<br v-if="snapshot.curve">{{snapshot.curve||''}}</div>
          </template>
          <template v-else-if="item.id==='presentmon'">
            <div class="hc-metrics">{{t('fallback')}} · {{t(fallback===true?'on':fallback===false?'off':'unknown')}} · {{metric(snapshot.fps,'FPS')}}</div>
          </template>
          <template v-else-if="item.id==='cpuz'">
            <label class="picker">{{t('report')}}<input type="file" accept=".txt,text/plain" @change="parseFile"></label>
            <p v-if="fileError" role="alert" class="warn">{{t('badFile')}}</p>
            <div v-if="fileSummary" class="hc-metrics cpu-report" role="status">
              <small>{{t('history')}} · {{when(fileSummary.time)}}</small><br>
              {{fileSummary.type}} · {{fileSummary.clock}} MHz × 2 ≈ {{fileSummary.rate}} MT/s
              <span v-if="fileSummary.cas!=null"> · CL {{fileSummary.cas}}</span><br>
              {{t('spd')}} · {{fileSummary.profiles.join(' · ')||'—'}}
            </div>
          </template>
          <template v-if="item.id==='occt'||(item.id==='trixx'&&board)">
            <div v-if="records[item.id]" class="hc-metrics manual" role="status">
              <strong>{{t('saved')}} · {{when(records[item.id].at)}}</strong>
              <p v-if="item.id==='trixx'">{{records.trixx.model}} · {{records.trixx.fans.map((f,i)=>t('fan')+' '+(i+1)+' · '+t(f)).join(' / ')}}</p>
              <p v-else>{{t(records.occt.test)}} · {{records.occt.minutes}} min · {{t(records.occt.result)}}</p>
              <p v-if="records.trixx?.fans.includes('fail')&&item.id==='trixx'" class="warn">{{t('failedFan')}}</p>
              <small>{{t('manual')}}</small>
            </div>
            <details class="hc-box">
              <summary>{{t('manualTitle')}}</summary>
              <p>{{t('manual')}}</p>
              <div v-if="item.id==='trixx'" class="hc-line">
                <label v-for="i in 3" :key="i">{{t('fan')}} {{i}}
                  <select v-model="fans[i-1]"><option v-for="state in ['unknown','pass','fail','uncertain']" :key="state" :value="state">{{t(state)}}</option></select>
                </label>
              </div>
              <div v-else class="hc-line">
                <label>{{t('test')}} <select v-model="test"><option v-for="part in ['memory','cpu','gpu','vram','combined']" :key="part" :value="part">{{t(part)}}</option></select></label>
                <label>{{t('minutes')}} <input type="number" v-model.number="minutes" min="1" max="1440"></label>
                <label>{{t('outcome')}} <select v-model="outcome"><option v-for="state in ['pass','fail','uncertain']" :key="state" :value="state">{{t(state)}}</option></select></label>
              </div>
              <div class="hc-line">
                <button class="btn btn-sm" type="button" :disabled="!make(item.id)" @click="change(item.id,make(item.id))">{{t('save')}}</button>
                <button v-if="records[item.id]" class="btn btn-sm" type="button" @click="change(item.id,null)">{{t('clear')}}</button>
                <button v-if="item.id in undo" class="btn btn-sm" type="button" @click="change(item.id,undo[item.id],true)">{{t('undo')}}</button>
              </div>
              <small>{{t('limit')}}</small>
            </details>
          </template>
          <details class="hc-box files">
            <summary>{{t('evidence')}} · {{validFiles(item).length}} / {{item.files.length}}</summary>
            <p v-if="!item.files.length">{{t('missing')}} · {{item.publisher}}</p>
            <article v-for="f in item.files" :key="f.file">
              <strong>{{t(f.trusted?'verified':'unverified')}} · {{f.publisher||'—'}}</strong>
              <div>{{t('file')}} · {{f.version||'—'}} · {{f.bytes?Math.round(f.bytes/1024)+' KiB':'—'}}</div>
              <code>{{f.file}}</code>
              <small v-if="f.sha256">SHA-256 · {{f.sha256}}</small>
            </article>
          </details>
          <template v-if="!item.consoleOnly&&item.compatibility!=='other'&&validFiles(item).length">
            <label v-if="validFiles(item).length>1">{{t('choose')}}
              <select v-model="selected[item.id]">
                <option :value="undefined" disabled>—</option>
                <option v-for="(f,i) in validFiles(item)" :key="f.key" :value="f.key">{{i+1}} · {{f.file}}</option>
              </select>
            </label>
            <code v-if="binary(item)">{{binary(item).file}}</code>
          </template>
          <div class="hc-actions">
            <button type="button" v-if="!item.consoleOnly&&item.compatibility!=='other'&&validFiles(item).length" class="btn btn-sm btn-cyan"
              :disabled="!binary(item)||!!launching||busy" @click="openTool(item)">{{t('open')}}</button>
            <button type="button" class="btn btn-sm" @click="jump(item.id)">{{t(goal(item.id))}}</button>
            <button type="button" class="btn btn-sm" @click="openExternalUrl(item.url)">{{t('vendor')}}</button>
          </div>
        </section>
      </div>
      <small>{{t('verify')}}</small>
    </template>
  </details>
</template>
<style scoped>
.hc{min-width:0;background:var(--bg-card);border:1px solid var(--border);border-radius:var(--radius-sm);padding:12px;margin:12px 0;font-size:12px;line-height:1.55;overflow-wrap:anywhere}
.hc summary{cursor:pointer;font-weight:600;line-height:1.55}
.hc>summary{font-size:14px;color:var(--text-sky)}
.hc small,.hc summary span{color:var(--text-muted);font-size:12px;font-weight:400}
.hc p{margin:4px 0}
.hc-line,.hc-actions{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin:7px 0}
.hc-line{justify-content:space-between}
.hc-grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,360px),1fr));gap:10px;margin:10px 0}
.hc-grid section{min-width:0;background:var(--bg-hover);padding:10px 12px;border:1px solid var(--border);border-radius:var(--radius-sm);display:flex;flex-direction:column;align-items:stretch}
.hc-grid section>.hc-line:first-child{margin:0 0 3px}
.hc-grid section>.hc-line:first-child strong{font-size:14px}
.hc-actions{margin-top:auto;padding-top:10px;margin-bottom:0}
.hc-tag,.hc-metrics{font-variant-numeric:tabular-nums;color:var(--text-cyan)}
.hc-metrics{border-left:2px solid var(--border);margin:7px 0;padding-left:9px}
.hc .warn{color:var(--text-amber)}
.hc-box{margin:7px 0;border-top:1px solid var(--border);padding-top:6px}
.hc code,.hc article small{display:block;white-space:normal;overflow-wrap:anywhere;user-select:text;font-size:11.5px}
.hc article{margin:8px 0;padding:7px;background:var(--bg-card)}
.hc select,.hc input{background:var(--bg-card);color:inherit;max-width:100%;min-width:0;padding:4px 6px;border:1px solid var(--border);border-radius:4px}
.hc input[type=number]{width:70px}
.picker input{display:block;width:100%;margin:4px 0}
</style>
