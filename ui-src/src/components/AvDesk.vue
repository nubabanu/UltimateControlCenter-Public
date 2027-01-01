<script setup>
import { ref, computed, onBeforeUnmount, watch } from 'vue';
import { store, api } from '../stores/appStore';
import { askConfirm } from '../composables/useConfirm';
import { translatePhrase as tr } from '../composables/useI18n';

const props = defineProps({kind:{type:String,required:true},hiddenTrigger:Boolean});
const handoff=ref(null);
const film = props.kind === 'film';
const open=ref(false), busy=ref(false), msg=ref(''), tab=ref(0), q=ref(''), selected=ref('');
const r=ref(null), p=ref(null), mode=ref(''), device=ref(''), comparing=ref([]), seconds=ref(4), threshold=ref(35);
const rows=computed(()=> (film?store.films:store.games.filter(g=>g.isInstalled && g.exe)).map(g=>({
  id:g.id, name:film?g.title:g.name, file:film?g.filePath:g.exe
})).filter(g=>g.id && g.file && g.id!==handoff.value?.id).concat(handoff.value?[handoff.value]:[]));
const found=computed(()=>rows.value.filter(g=>!q.value || g.name.toLowerCase().includes(q.value.toLowerCase())));
const current=computed(()=>rows.value.find(g=>g.id===selected.value));
const changed=computed(()=>p.value && JSON.stringify(p.value)!==JSON.stringify(r.value?.profile));
const modes=computed(()=>r.value?.screens||[]);
const sections=['Profile','Signal & evidence','Compare','Test queue','Playback checks'];
const cache='ucc.av.v1.'+props.kind;
function readQueue(){try{return JSON.parse(localStorage.getItem(cache)||'{}')||{};}catch{return {};}}
const log=ref(readQueue()), running=ref(false);
const proofKey=cache+'.playback';
const proof=ref((()=>{try{return JSON.parse(localStorage.getItem(proofKey)||'{}')||{};}catch{return {};}})());
const target=ref(''), memo=ref(''), limit=ref(0);
const checks=computed(()=>r.value?.matrix.filter(x=>!x.simulated).map(x=>({...x,key:x.proof}))||[]);
const test=computed(()=>checks.value.find(x=>x.key===target.value));
const marked=computed(()=>checks.value.filter(x=>proof.value[x.key]?.result==='Pass').length);
const record=async result=>{
  const task=test.value;
  if(!task)return;
  if(result==='clear')delete proof.value[task.key];
  else{
    const live=await send('inspect');
    const endpoint=live.outputs.find(o=>task.device===o.id);
    const matched=live.running && live.active.identity===task.identity && endpoint?.inUse && !endpoint.muted
      && live.matrix.some(x=>x.proof===task.proof && x.running && x.verified && !x.simulated);
    const fps=live.evidence?.telemetry?.liveFps;
    if(result==='Pass' && (!matched||(!film && limit.value>0 && !(fps>=limit.value)))){
      msg.value=tr('Display, audio, launch settings or performance were not confirmed. Record a note or retry.');
      return;
    }
    proof.value[task.key]={result,time:new Date().toLocaleString(),note:memo.value,matched,goal:limit.value,fps,
      drop:live.live?.['frame-drop-count'],display:live.active.label,profile:live.effective};
    r.value=live;
  }
  msg.value='';memo.value='';
  localStorage.setItem(proofKey,JSON.stringify(proof.value));
};
async function mark(result){
  if(busy.value||changed.value)return;
  busy.value=true;
  try{await record(result);}catch(e){msg.value=e.message;}finally{busy.value=false;}
}
let cancelled=false, generation=0;
const done=computed(()=>rows.value.filter(x=>log.value[x.id]?.file===x.file).length);
const complete=computed(()=>rows.value.filter(x=>log.value[x.id]?.file===x.file && log.value[x.id]?.good).length);
const plot=values=>values.map((n,i)=>[i*320/Math.max(1,values.length-1),68-64*n/Math.max(1,...values)].join(',')).join(' ');
const show=obj=>JSON.stringify(obj,null,2);
function persist(){try{localStorage.setItem(cache,JSON.stringify(log.value));}catch{msg.value=tr('Results are in memory only.');}}
async function send(action,overrides={}){
  const res=await api('/api/av/desk',{kind:props.kind,id:selected.value,mode:mode.value,device:device.value,action,
    revision:r.value?.revision||'', ...overrides});
  if(!res?.ok)throw new Error([res?.message||tr('Check failed'),res?.reason].filter(Boolean).join(' · '));
  return res;
}
async function run(action='inspect'){
  if(busy.value || !selected.value)return;
  busy.value=true;
  const turn=generation;
  msg.value='';
  try{
    if(['apply','restore','reset','unity-apply','unity-restore','unity-keep'].includes(action) && !await askConfirm({
      title:tr(action==='unity-keep'?'Keep current settings and archive the Unity backup?':action==='unity-apply'?'Apply Unity resolution?':action==='unity-restore'?'Restore Unity resolution?':action==='reset'?'Remove this override?':action==='apply'?'Apply the listed changes?':'Restore the latest game backup?'),
      message:current.value.name+' · '+(mode.value||tr('All displays'))+' · '+current.value.file,danger:true}))return;
    if(action==='capture'){
      for(let n=5;n>0;n--){
        msg.value=tr('Focus the selected player or game')+' · '+n;
        await new Promise(resolve=>setTimeout(resolve,1000));
        if(!open.value||turn!==generation)return;
      }
      msg.value=tr('Sampling');
      const cap=await send(action,{seconds:seconds.value,threshold:threshold.value});
      if(turn!==generation)return;
      comparing.value=[...comparing.value.slice(-1),{...cap,stamp:new Date().toLocaleTimeString(),profile:r.value?.effective}];
      msg.value='';
      return;
    }
    const next=await send(action,{profile:action==='save'?p.value:null,note:action.startsWith('unity-')?r.value?.evidence?.unity?.revision:r.value?.plan?.token});
    if(turn!==generation)return;
    r.value=next;
    p.value=JSON.parse(JSON.stringify(next.profile));
    msg.value=next.status || next.plan?.warning || next.plan?.result?.message || (action==='save'?tr('Profile saved'):action==='measure'&&!next.fit?tr('No usable German reference'): '');
    if(action==='preview'||action==='apply'||action==='restore')tab.value=1;
  }catch(e){msg.value=e.message;}
  finally{busy.value=false;}
}
async function select(id,m='',d=''){
  if(busy.value || !id)return;
  if(changed.value && !await askConfirm({title:tr('Discard unsaved edits?'),message:current.value?.name||''}))return;
  if(id!==selected.value){comparing.value=[];target.value='';memo.value='';}
  selected.value=id;mode.value=m;device.value=d;r.value=null;p.value=null;
  await run();
}
function experience(tab=0){
  if(!selected.value||changed.value||busy.value)return;
  open.value=false;
  window.dispatchEvent(new CustomEvent('ucc-experience',{detail:{kind:props.kind,id:selected.value,tab}}));
}
function openTitle(id,name,file){
  if(busy.value||open.value||!id)return;
  handoff.value={id,name,file};
  open.value=true;
  q.value='';
  select(id);
}
defineExpose({openTitle});
function launch(){
  open.value=true;
  if(rows.value.length && !busy.value)select(current.value?.id||rows.value[0].id);
}
watch(rows,x=>{if(open.value && !current.value && x.length && !busy.value)select(x[0].id);});
async function close(){
  if(changed.value && !await askConfirm({title:tr('Discard unsaved edits?'),message:current.value?.name||''}))return;
  generation++;cancelled=true;open.value=false;comparing.value=[];r.value=null;p.value=null;
}
onBeforeUnmount(()=>{generation++;cancelled=true;open.value=false;});
async function batch(list,again=false){
  if(running.value)return;
  cancelled=false;running.value=true;
  try{
    for(const x of list){
      if(cancelled)break;
      if(!again && log.value[x.id]?.file===x.file)continue;
      let state,good=false;
      try{
        const result=await send('sample',{id:x.id,mode:'',device:''});
        state=result.state;
        good=['sample-decoded','executable-present'].includes(state);
        if(result.sample?.width)state+=' · '+result.sample.width+'×'+result.sample.height+' · '+result.sample.transfer;
        if(result.gameEvidence?.some(m=>m.files.some(f=>f.state==='missing'))){state+=' · '+tr('Missing injection file');good=false;}
      }catch(e){state=e.message;}
      log.value[x.id]={state,good,file:x.file,time:new Date().toLocaleString()};
      persist();
    }
  }finally{running.value=false;}
}
const audio=computed(()=>r.value?.outputs?.filter(o=>o.inUse).map(o=>o.name).join(' • '));
const missing=computed(()=>r.value?.evidence?.injections?.flatMap(m=>m.files.filter(f=>f.state==='missing').map(f=>f.name))||[]);
const exceptions=computed(()=>r.value?.evidence?.injections?.flatMap(m=>m.files.filter(f=>f.disabled||f.replacement).map(f=>f.name+' → '+(f.replacement||tr('Disabled'))))||[]);
const unity=computed(()=>r.value?.evidence?.unity);
const frame=computed(()=>r.value?.evidence?.telemetry?.sparklineMs || []);
</script>

<template>
  <button v-if="!hiddenTrigger" class="btn btn-cyan av-open" :disabled="busy" @click="launch">{{tr('Picture & sound')}}</button>
  <Teleport to="body">
    <div v-if="open" class="av-shade" @keydown.esc.stop="close">
      <section role="dialog" aria-modal="true" class="av-window" :aria-label="tr('Picture & sound')">
        <header class="av-row">
          <button class="btn" :disabled="busy||changed||!selected" @click="experience()">Experience</button>
          <button v-if="props.kind==='game'" class="btn btn-cyan" :disabled="busy||changed||!selected" @click="experience(5)">Benchmark lab</button>
          <strong>{{tr('Picture & sound')}}</strong>
          <span v-if="r">{{r.active.label}} · HDR {{r.active.hdr??'?'}}</span>
          <span class="stretch">{{audio||tr('No verified audio session')}}</span>
          <button class="btn" :disabled="busy||changed" @click="run()">{{tr('Refresh')}}</button>
          <button class="btn" @click="close">{{tr('Close')}}</button>
        </header>
        <div class="av-body">
          <aside>
            <input v-model="q" type="search" :placeholder="tr('Search')+' · '+rows.length" :aria-label="tr('Search')">
            <div class="av-list">
              <button v-for="x in found" :key="x.id" :class="{chosen:x.id===selected}" :disabled="busy" :title="x.file" @click="select(x.id)">
                <span v-if="log[x.id]" :class="log[x.id].good?'good':'warn'">{{log[x.id].good?'•':'!'}}</span> {{x.name}}
              </button>
            </div>
          </aside>
          <main>
            <h2>{{current?.name||tr('No local titles')}}</h2>
            <small>{{current?.file}}</small>
            <nav class="av-row">
              <button v-for="(n,i) in sections" :key="n" class="btn" :class="{chosen:i===tab}" @click="tab=i">{{tr(n)}}</button>
            </nav>
            <p v-if="msg||busy" class="warn" role="status">{{msg||tr('Checking…')}}</p>
            <template v-if="r && p && tab<2">
              <div class="av-row">
                <label>{{tr('Scope')}}
                  <select :value="mode" :disabled="busy||changed" @change="select(selected,$event.target.value)">
                    <option value="global">{{tr('Library defaults')}}</option>
                    <option value="">{{tr('This title on all displays')}}</option>
                    <option v-for="x in modes" :key="x.identity" :value="x.identity">{{x.simulated?tr('Simulation')+' · ':''}}{{x.label}}</option>
                  </select>
                </label>
                <label v-if="modes.some(x=>x.identity===mode)">{{tr('Default device condition')}}
                  <select :value="device" :disabled="busy||changed" @change="select(selected,mode,$event.target.value)">
                    <option value="">{{tr('Any device')}}</option>
                    <option v-for="o in r.outputs" :key="o.id" :value="o.id">{{o.primary?'● ':''}}{{o.name}}</option>
                  </select>
                </label>
                <span>{{tr('Profile source')}} · {{r.source}}</span>
              </div>
              <p v-if="mode==='global'" class="warn">{{tr('Changes affect every title in this library without an override.')}}</p>
              <p v-if="r.selected?.simulated">{{tr('Offline preview. HDR will be checked when this display connects.')}}</p>
              <p v-if="missing.length" class="warn">{{tr('Missing injection file')}} · {{missing.join(', ')}}</p>
              <p v-if="exceptions.length">{{tr('Recorded mod files')}} · {{exceptions.join(', ')}} · {{tr('Disk evidence only')}}</p>
              <p v-if="r.media?.state==='empty-mkv-header'" class="warn">{{tr('Empty MKV header. Restore the original from a verified backup.')}}</p>
              <fieldset v-if="!tab" :disabled="busy">
                <template v-if="film">
                  <div class="signal" v-if="r.media">
                    <b>{{r.media.width}}×{{r.media.height}} · {{r.media.transfer}} · {{r.media.primaries}} · {{r.media.pixelFormat}}</b>
                    <span>→ {{r.options?.['target-prim']||'mpv'}} / {{r.options?.['target-trc']||'mpv'}} · {{r.options?.['target-peak']||'mpv'}}</span>
                  </div>
                  <h3>{{tr('Source colour')}} · {{r.signal?.evidence}}</h3>
                  <p v-if="r.signal && r.media.transfer==='unknown'" class="warn">{{tr('Untagged transfer. The suggested colour settings are estimates. Check faces and shadow detail before accepting.')}}</p>
                  <p>{{tr('Input')}} · {{r.signal?.matrix}} · {{r.signal?.primaries}} · {{r.signal?.curve}} · {{r.signal?.levels}}</p>
                  <div class="av-grid">
                    <label v-for="(opts,k) in {inputMatrix:['auto','player','bt.601','bt.709','bt.2020-ncl'],inputPrimaries:['auto','player','bt.601-525','bt.601-625','bt.709','bt.2020'],inputCurve:['auto','player','bt.1886','srgb','pq','hlg'],inputRange:['auto','limited','full']}" :key="k">
                      {{tr({inputMatrix:'Matrix',inputPrimaries:'Primaries',inputCurve:'Transfer',inputRange:'Signal range'}[k])}}
                      <select v-model="p[k]" :disabled="p.picture==='player'"><option v-for="v in opts" :key="v" :value="v">{{tr(v)}}</option></select>
                    </label>
                  </div>
                  <h3>{{tr('Picture')}} · mpv</h3>
                  <div class="av-grid">
                    <label v-for="(opts,k) in {picture:['auto','sdr','hdr','expand','player'],scaling:['auto','native','player'],banding:['auto','yes','no','player']}" :key="k">
                      {{tr({picture:'Output',scaling:'Scaling',banding:'Deband'}[k])}}
                      <select v-model="p[k]"><option v-for="v in opts" :key="v" :value="v">{{v==='expand'?tr('SDR → HDR on HDR displays'):tr(v)}}</option></select>
                    </label>
                    <label v-for="k in ['gamma','contrast','saturation']" :key="k">{{tr(k)}} · {{p[k]}}<input type="range" v-model.number="p[k]" :min="k==='gamma'?-30:-50" :max="k==='gamma'?30:50"></label>
                    <label>{{tr('Follow display changes')}}<input type="checkbox" v-model="p.follow"></label>
                  </div>
                  <h3>{{tr('Audio')}}</h3>
                  <div class="av-grid">
                    <label>{{tr('Output')}}<select v-model="p.route"><option value="">{{tr('System default')}}</option><option v-for="o in r.outputs" :key="o.id" :value="o.id">{{o.name}} · {{o.channels}} ch</option></select></label>
                    <label>{{tr('Channels')}}<select v-model="p.layout"><option v-for="v in ['auto-safe','auto','stereo','5.1','7.1']" :key="v">{{v}}</option></select></label>
                    <label>{{tr('Audio delay')}} · ms<input type="number" v-model.number="p.audioMs" min="-5000" max="5000"></label>
                  </div>
                  <h3>{{tr('German subtitle timing')}}</h3>
                  <p>{{tr('Auto requires a matching German SRT and consistent timing across the film. Positive delay shows subtitles later.')}}</p>
                  <div class="av-grid">
                    <label>{{tr('Timing')}}<select v-model="p.timing"><option v-for="v in ['auto','manual','off']" :key="v" :value="v">{{tr(v)}}</option></select></label>
                    <label>{{tr('Manual delay')}} · ms<input v-model.number="p.delayMs" :disabled="p.timing!=='manual'" type="number" min="-120000" max="120000"></label>
                    <label>{{tr('Speed multiplier')}}<input v-model.number="p.speed" type="number" step=".000001" min=".9" max="1.1" :disabled="p.timing!=='manual'"></label>
                  </div>
                  <p v-if="r.fit" :class="r.fit.reliable?'good':'warn'">{{r.fit.reason}} · {{r.fit.delayMs}} ms × {{r.fit.speed}} · {{r.fit.before}} → {{r.fit.after}} / {{r.fit.samples}} (±240 ms)</p>
                  <p v-if="!r.sidecar" class="warn">{{tr('No matching German SRT')}}</p>
                  <button class="btn" :disabled="busy||changed||!r.sidecar" @click="run('measure')">{{tr('Measure timing')}}</button>
                </template>
                <template v-else>
                  <div class="signal">{{r.evidence?.hdr}} · {{r.evidence?.engine}} · {{tr('Suggested cap')}} {{r.evidence?.session?.targetFps || '—'}} FPS</div>
                  <h3>{{tr('Automatic game session')}} · {{r.evidence?.session?.strategy}}</h3>
                  <p v-if="r.evidence?.session?.intent">{{tr(r.evidence.session.intent.style)}} · {{tr(r.evidence.session.intent.source)}} · {{tr(r.evidence.session.intent.priority)}} · {{tr(r.evidence.session.intent.output)}} · {{tr(r.evidence.session.intent.motion)}}</p>
                  <p v-if="r.evidence?.session?.intent && (['shooter','souls','precision'].includes(r.evidence.session.intent.style)||r.evidence.session.intent.goal==='high_fps')">
                    {{tr('In-game latency option to check')}} · {{r.evidence.latencyOption || tr('Check the rendering GPU and game settings')}}.
                    {{tr('Support and current setting unverified. Compare on and off in the same scene. A frame cap does not measure input latency.')}}
                  </p>
                  <p v-if="!r.evidence?.watcher?.enabled || !r.evidence?.watcher?.cpu" class="warn">{{tr('Session watcher or CPU boost is off. Check Automations.')}}</p>
                  <p>{{tr('Foreground only. Uses the active display and audio profile. Skips battery mode, protected sessions and exclusions.')}}</p>
                  <div class="signal">{{r.evidence?.session?.reason}} · {{r.evidence?.session?.priority}} · {{r.evidence?.session?.targetFps}} FPS · {{r.evidence?.session?.pacing}}</div>
                  <div class="av-grid">
                    <label>{{tr('Gameplay style')}}<select v-model="p.gameStyle"><option v-for="(label,v) in {auto:'Auto',shooter:'Shooter',souls:'Soulslike',story:'Story',precision:'Precision / puzzle',balanced:'Balanced'}" :key="v" :value="v">{{tr(label)}}</option></select></label>
                    <label>{{tr('Scheduling')}}<select v-model="p.session"><option v-for="v in ['auto','balanced','responsive','off']" :key="v" :value="v">{{tr(v)}}</option></select></label>
                    <label>{{tr('GPU preference')}}<select v-model="p.gpu"><option v-for="v in ['auto','keep','prefer']" :key="v" :value="v">{{tr(v)}}</option></select></label>
                    <label>{{tr('Limit existing RTSS profile')}}<input type="checkbox" v-model="p.paceSession" :disabled="p.session==='off'"></label>
                    <label>{{tr('Game display')}}<select v-model="p.unityDisplay"><option v-for="v in ['auto','keep','desktop','1080p','borderless']" :key="v" :value="v">{{tr(v)}}</option></select></label>
                  </div>
                  <p>{{tr('Balanced requests full CPU speed. Responsive also requests Above Normal priority. Existing limits are never raised. Auto GPU keeps explicit choices.')}}</p>
                  <p v-if="r.evidence?.launchDisplay">{{tr('Saved display request')}} · {{r.evidence.launchDisplay.engine}} · {{tr(r.evidence.launchDisplay.reason)}}
                    <code v-if="r.evidence.launchDisplay.ready">{{r.evidence.launchDisplay.arguments}}</code>
                  </p>
                  <details v-if="unity" open>
                    <summary>{{tr('Unity settings across launchers')}}</summary>
                    <p>HKCU · {{unity.location}} · {{tr(unity.backup?'Restore Unity resolution':'Apply Unity resolution')}}</p>
                    <table><tbody><tr v-for="v in unity.values" :key="v.name"><td>{{v.name}}</td><td>{{v.original}} → {{v.target}}</td></tr></tbody></table>
                    <div class="av-row">
                      <button class="btn" :disabled="changed||unity.backup||r.running||!unity.values.some(v=>v.original!==v.target)" @click="run('unity-apply')">{{tr('Apply Unity resolution')}}</button>
                      <button class="btn" :disabled="changed||!unity.backup||r.running" @click="run('unity-restore')">{{tr('Restore Unity resolution')}}</button>
                      <button class="btn" :disabled="changed||!unity.backup||r.running" @click="run('unity-keep')">{{tr('Keep current settings')}}</button>
                    </div>
                  </details>
                  <p v-if="r.evidence?.sessionReading">{{tr('Last session')}} · {{r.evidence.sessionReading.state}} · {{r.evidence.sessionReading.power}} · {{r.evidence.sessionReading.pace}}</p>
                  <h3>{{tr('Game file changes')}}</h3>
                  <p>{{tr('Save to activate session rules. Preview file edits separately.')}}</p>
                  <div class="av-grid">
                    <label>{{tr('Quality goal')}}<select v-model="p.quality"><option v-for="(label,v) in {optimal:'Auto',quality:'Maximum Fidelity',balanced:'Balanced',high_fps:'Maximum FPS'}" :key="v" :value="v">{{tr(label)}}</option></select></label>
                    <label>{{tr('FPS cap · 0 keeps current')}}<input v-model.number="p.targetFps" type="number" min="0" :max="r.selected.hz"></label>
                    <label>{{tr('UE render scale')}}<select v-model="p.upscale"><option value="inherit">{{tr('Keep existing')}}</option><option value="native">100%</option><option value="quality">67%</option><option value="balanced">58%</option><option value="performance">50%</option></select></label>
                    <label v-for="(v,k) in {graphics:'VRAM quality',syncHdr:'Sync HDR peak',zeroBlur:'Reduce blur',performance:'Engine settings',skipIntros:'Skip intros'}" :key="k">{{tr(v)}}<input type="checkbox" v-model="p[k]"></label>
                  </div>
                  <p>{{tr('Render scale changes supported Unreal settings only. Injector and hook controls remain in Game Studio.')}}</p>
                </template>
                <label>{{tr('HDR peak in nits · 0 follows display')}}<input type="number" v-model.number="p.peak" min="0" max="10000" :placeholder="String(r.selected.peak)"></label>
                <footer class="av-row">
                  <button class="btn btn-cyan" :disabled="busy||(!changed&&r.local)" @click="run('save')">{{tr('Save profile')}}</button>
                  <button class="btn" :disabled="busy||!r.local||changed" @click="run('undo')">{{tr('Undo')}}</button>
                  <button class="btn" :disabled="busy||!r.local||changed" @click="run('reset')">{{tr('Remove override')}}</button>
                  <button v-if="changed" class="btn" @click="p=JSON.parse(JSON.stringify(r.profile))">{{tr('Discard edits')}}</button>
                  <button class="btn" :disabled="busy||changed||(film&&!r.live)" @click="run(film?'live':'preview')">{{tr(film?'Apply to mpv':'Preview changes')}}</button>
                </footer>
                <p v-if="film">{{tr('Start the film in mpv. Shader changes take effect on reopen. Other players keep their own settings.')}}</p>
              </fieldset>
              <template v-else>
                <div v-if="!film" class="av-row">
                  <button class="btn" :disabled="busy||changed" @click="run('preview')">{{tr('Preview changes')}}</button>
                  <button class="btn btn-cyan" :disabled="busy||changed||!r.plan?.token||!r.plan?.preview?.changedCount||r.running" @click="run('apply')">{{tr('Apply with backup')}}</button>
                  <button class="btn" :disabled="busy||changed||r.running" @click="run('restore')">{{tr('Restore backup')}}</button>
                </div>
                <div v-if="frame.length">{{tr('Frame times')}} · ms<svg viewBox="0 0 320 72"><polyline :points="plot(frame)"/></svg></div>
                <details v-for="(obj,k) in {changes:r.plan,source:r.media,signal:r.signal,game:r.evidence,requested:r.options,effective:r.effective,observed:r.live,outputs:r.outputs,alignment:r.fit}" :key="k" :open="k==='changes'||k==='observed'" v-show="obj">
                  <summary>{{tr(k)}}</summary><pre>{{show(obj)}}</pre>
                </details>
                <p v-if="!r.running">{{tr('No matching process detected.')}}</p>
                <h3>{{tr('Display and device coverage')}}</h3>
                <p>{{tr('Rows show planned settings. A live session confirms routing only.')}}</p>
                <table><thead><tr><th>{{tr('Display')}}</th><th>{{tr('Device')}}</th><th>HDR</th><th>{{tr('Scope')}}</th><th>{{tr('Audio')}}</th></tr></thead>
                  <tbody><tr v-for="(x,i) in r.matrix" :key="i"><td>{{x.simulated?tr('Simulation')+' · ':''}}{{x.label}}</td><td>{{x.name}} · {{x.channels}} ch</td><td>{{x.peak??tr('auto')}}</td><td>{{x.scope}}</td><td>{{tr(x.running?x.muted?'Muted':'Active':'Unverified')}}</td></tr></tbody>
                </table>
              </template>
            </template>
            <template v-if="tab===2">
              <p>{{tr('Focus the running title within five seconds. Only its foreground window is sampled. The last two images stay in memory until you close this panel.')}}</p>
              <div class="av-row">
                <label>{{tr('Seconds')}}<input v-model.number="seconds" type="number" min="1" max="10"></label>
                <label>{{tr('Brightness jump threshold')}}<input v-model.number="threshold" type="number" min="5" max="220"></label>
                <button class="btn" :disabled="busy||!r" @click="run('capture')">{{tr('Capture sample')}}</button>
                <button class="btn" @click="comparing=[]">{{tr('Clear')}}</button>
              </div>
              <p>{{tr('A dark capture may mean protected video. Cuts can trigger alerts. This cannot exclude fast flicker or certify HDR.')}}</p>
              <div class="pair">
                <article v-for="(x,i) in comparing" :key="x.stamp">
                  <b>{{i?'B':'A'}} · {{x.stamp}}</b><img :src="'data:image/jpeg;base64,'+x.jpeg" :alt="tr('Window sample')">
                  <svg viewBox="0 0 320 72"><polyline :points="plot(x.values)"/></svg>
                  <span :class="{warn:x.dark||x.suspect}">{{tr(x.dark?'Dark or blocked':x.suspect?'Check brightness changes':'Brightness jumps')}} · {{x.jumps}}</span>
                  <details><summary>{{tr('Profile')}}</summary><pre>{{show(x.profile)}}</pre></details>
                </article>
              </div>
            </template>
            <template v-if="tab===4 && r">
              <h3>{{marked}} / {{checks.length}} · {{tr('Confirmed by you')}}</h3>
              <p>{{tr('Select a row, start the title on that display and listen on the chosen output. Check shadows, highlights, motion and dialogue. A pass requires your judgement and a matching live session.')}}</p>
              <p>{{tr('Only connected devices appear. Refresh after connecting a device.')}}</p>
              <div v-if="test" class="signal">
                <b>{{test.label}} · {{test.name}}</b>
                <input v-model="memo" maxlength="400" :placeholder="tr('Notes')">
                <label v-if="!film">{{tr('Minimum live FPS')}}<input type="number" min="0" max="1000" v-model.number="limit"></label>
                <div class="av-row">
                  <button v-for="act in ['Pass','Fail','Blocked','clear']" :key="act" class="btn" :disabled="busy||changed" @click="mark(act)">{{tr(act)}}</button>
                </div>
                <details v-if="proof[test.key]"><summary>{{tr('Last check')}}</summary><pre>{{show(proof[test.key])}}</pre></details>
              </div>
              <table><tbody><tr v-for="x in checks" :key="x.key">
                <td><button class="btn" :class="{chosen:x.key===target}" :disabled="busy" @click="target=x.key;memo=proof[x.key]?.note||'';limit=proof[x.key]?.goal||0">{{x.label}}</button></td>
                <td>{{x.name}}</td><td>{{tr(proof[x.key]?.result||'Pending')}}</td><td>{{proof[x.key]?.time}}</td>
              </tr></tbody></table>
            </template>
            <template v-if="tab===3">
              <h3>{{done}} / {{rows.length}} · {{complete}} {{tr('passed preflight')}}</h3>
              <p>{{tr(film?'Checks an opening sample without playback.':'Checks installed files without launching games.')}} {{tr('This does not certify playback, performance or sound.')}}</p>
              <div class="av-row">
                <button class="btn btn-cyan" :disabled="running||!current" @click="batch([current],true)">{{tr('Test title')}}</button>
                <button class="btn" :disabled="running" @click="batch(rows)">{{tr('Run remaining')}}</button>
                <button class="btn" :disabled="!running" @click="cancelled=true">{{tr('Pause')}}</button>
                <button class="btn" :disabled="running" @click="log={};persist()">{{tr('Clear results')}}</button>
              </div>
              <table><tbody><tr v-for="x in found" :key="x.id"><td>{{x.name}}</td><td :class="log[x.id]?.good?'good':'warn'">{{log[x.id]?.state||tr('Pending')}}</td><td>{{log[x.id]?.time}}</td></tr></tbody></table>
            </template>
          </main>
        </div>
      </section>
    </div>
  </Teleport>
</template>

<style scoped>
fieldset{margin:0;padding:0;min-width:0;border:0}
.av-shade{position:fixed;inset:0;display:grid;place-items:center;z-index:1290;background:#03070bc9}
.av-window{display:flex;flex-direction:column;width:min(1240px,96vw);height:min(920px,94vh);background:var(--bg-card,#10171d);border:1px solid var(--border);border-radius:14px;overflow:hidden;color:var(--text-main);font-size:13px;line-height:1.55;box-shadow:0 12px 64px #0008}
.av-row{display:flex;align-items:center;gap:10px;flex-wrap:wrap;margin:12px 0}
header.av-row{padding:14px 20px;margin:0;border-bottom:1px solid var(--border)}
strong,h2{font-size:18px;margin:0}.stretch{flex:1}
.av-body{display:grid;grid-template-columns:24% 1fr;min-height:0;flex:1}
aside,main{padding:16px;min-width:0;min-height:0;overflow:auto;overflow-wrap:anywhere}
aside{display:flex;flex-direction:column;gap:10px;border-right:1px solid var(--border)}
.av-list{overflow:auto}.av-list button{display:block;width:100%;text-align:left;padding:7px 10px;background:none;border:0;border-radius:6px;color:inherit;cursor:pointer;overflow-wrap:anywhere}
.av-list button:hover,.chosen{background:color-mix(in srgb,var(--accent,#29d9ee) 16%,transparent)!important;color:var(--accent,#29d9ee)!important}
p,small,header span{color:var(--text-muted)}.warn{color:var(--text-amber,#f7bc56)}.good{color:var(--text-emerald,#53dbb4)}
.av-grid,.pair{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(204px,100%),1fr));gap:10px;margin:10px 0}
.pair{grid-template-columns:repeat(2,minmax(0,1fr))}
label{display:flex;flex-direction:column;gap:4px;max-width:100%;min-width:0}
input,select{background:var(--bg-card);border:1px solid var(--border);color:inherit;border-radius:5px;padding:7px;min-width:0;max-width:100%}
input[type=checkbox]{align-self:flex-start;width:18px;height:18px;accent-color:var(--accent)}
.signal,details{padding:10px 12px;background:#8295ad0d;border:1px solid var(--border);border-radius:6px;margin:8px 0}
.signal{display:flex;justify-content:space-between;flex-wrap:wrap;gap:8px}
h3{margin:16px 0 6px;font-size:14px}summary{cursor:pointer;text-transform:capitalize}
pre{white-space:pre-wrap;overflow-wrap:anywhere;font-size:12px}table{width:100%;border-collapse:collapse;font-size:12px}td,th{padding:6px;text-align:left;border-bottom:1px solid var(--border)}
svg,img{width:100%;display:block}svg{max-height:120px;fill:none;stroke:var(--accent,#3ac4de);stroke-width:1.8}
footer{padding:10px 0;border-top:1px solid var(--border)}
@media(max-width:740px){.av-body{grid-template-columns:1fr;grid-template-rows:134px 1fr}aside,main{padding:8px}.pair{grid-template-columns:1fr}.av-window{font-size:12px}header strong{font-size:14px}}
</style>
