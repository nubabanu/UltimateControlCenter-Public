<script setup>
import { ref, computed, onMounted, onBeforeUnmount, nextTick } from 'vue';
import { api, TOKEN, openDlcModal, openUpdatesModal, quickAutoTuneAndLaunch, switchTab } from '../stores/appStore';
import BenchmarkLab from './BenchmarkLab.vue';
import AvDesk from './AvDesk.vue';
import { jukebox, jukeboxStop, playExperienceTrack, refreshMusicOwner } from '../composables/useJukebox';
import { askConfirm } from '../composables/useConfirm';
import { translatePhrase as tr } from '../composables/useI18n';

const kinds={game:'Games',film:'Movies',tv:'TV Series',music:'Music'};
const panels=['Settings','Performance tests','Devices','Companion Tools','Evidence'];
const visible=ref(false), kind=ref('game'), tab=ref(0), titleId=ref(''), scope=ref('title'), goal=ref('auto');
const rows=ref([]), search=ref(''), filter=ref('all'), report=ref(null), draft=ref(null), msg=ref(''), busy=ref(false);
const tools=ref([]), controllers=ref([]), update=ref(null), arm=ref(null), portable=ref('');
const runningTrack=computed(()=>jukebox.direct?.key||'');
const fileChecks=ref(null), deepCheck=ref(false), pageSize=ref(250), checkingFiles=ref(false);
const fileFlags=computed(()=>rows.value.filter(v=>v.reading&&v.reading.state!=='sampled').length);
const reading=computed(()=>rows.value.find(y=>y.id===titleId.value)?.reading);
const diagnostics=ref(null), addons=ref(null), issuesOnly=ref(false);
const installer=computed(()=>tools.value.find(t=>t.diagnostic));
const light=ref(null), threshold=ref(35);
const desk=ref(null), compact=ref(false), trial=ref(false), elapsed=ref(0), sessionLabel=ref('');
let interval;
function expand(){
  compact.value=false;
  nextTick(()=>document.querySelector('.ex-window header button')?.focus());
}
function openDesk(){
  if(!report.value||busy.value||changes.value.length)return;
  visible.value=false;
  desk.value?.openTitle(titleId.value,report.value.title,report.value.leaf);
}
async function goSetup(){
  if(busy.value || !await discard())return;
  visible.value=false;
  switchTab('tab-system');
}
const styleLabels={auto:'Auto',shooter:'Shooter',souls:'Soulslike',story:'Story',precision:'Precision / puzzle',balanced:'Balanced'};
const gameGoals={auto:'Auto',detail:'Maximum Fidelity',latency:'Maximum FPS',balanced:'Balanced',quiet:'Session off'};
const qualityLabels={optimal:'Auto',quality:'Maximum Fidelity',high_fps:'Maximum FPS',balanced:'Balanced'};
const labels={gameStyle:'Gameplay style',presentation:'Presentation',session:'Session policy',gpu:'GPU preference',quality:'Graphics quality',upscale:'Render scale',unityDisplay:'Game display',conserveBattery:'Conserve battery',paceSession:'Pace with RTSS',zeroBlur:'Disable motion blur',graphics:'VRAM tuning',syncHdr:'Sync HDR peak',performance:'Engine tuning',skipIntros:'Skip intros',inputRange:'Signal range',inputMatrix:'Matrix',inputCurve:'Transfer',inputPrimaries:'Primaries',peak:'Peak nits · 0 = auto',delayMs:'Subtitle delay (ms)',speed:'Subtitle speed',picture:'Picture',banding:'Deband',captions:'Subtitles',timing:'German timing',scaling:'Scaling',gamma:'Gamma',saturation:'Saturation',contrast:'Contrast'};
const field=k=>tr(labels[k]||k);
const limits=ref({seconds:15,wait:60,minFps:60,maxDrops:0,maxSyncMs:80,label:'A'});
const game=computed(()=>kind.value==='game'), video=computed(()=>['film','tv'].includes(kind.value));
const found=computed(()=>rows.value.filter(x=>(filter.value==='all'||(filter.value==='files'?x.reading&&x.reading.state!=='sampled':filter.value==='pending'?!x.last:x.passed===false)) &&
  (x.title+' '+x.leaf).toLowerCase().includes(search.value.trim().toLowerCase())));
const goals=computed(()=>game.value?['auto','balanced','latency','detail','quiet']:video.value?['auto','clean','voice','night']:['auto','voice','night']);
const changes=computed(()=>draft.value?Object.keys(draft.value).filter(k=>draft.value[k]!==report.value.profile[k]):[]);
const comparable=x=>x.env===report.value.env&&x.stamp===report.value.stamp&&x.endpoint===report.value.endpoint;
const matched=computed(()=>report.value?.history.filter(comparable)||[]);
const pair=computed(()=>['A','B'].map(label=>matched.value.find(x=>x.label===label)));
const comparisonError=computed(()=>{
  const [a,b]=pair.value;
  if(!a||!b)return '';
  if(!a.profileConfirmed||!b.profileConfirmed)return tr('One run measured performance only. Verify both profiles to compare them.');
  if(a.source!==b.source || a.output!==b.output || a.requestSeconds!==b.requestSeconds ||
     a.limitFps!==b.limitFps || a.limitDrops!==b.limitDrops || a.limitSyncMs!==b.limitSyncMs ||
     Math.abs(a.seconds-b.seconds)>Math.max(1.5,a.requestSeconds*.08))return tr('Repeat both runs with the same duration, limits and measurement source.');
  if(game.value && (!a.treatment||!b.treatment||a.treatment===b.treatment))
    return tr('No difference in verified CPU scheduling or RTSS profile. This is a repeatability check.');
  if(!game.value && a.plan===b.plan)return tr('Both runs used the same profile. This is a repeatability check.');
  return '';
});
const fmt=x=>JSON.stringify(x,null,2);
const url='/api/experience';
async function query(action,extra={}) {
  const x=await api(url,{kind:kind.value,id:titleId.value,scope:scope.value,goal:goal.value,action,...extra});
  if(!x.ok)throw Error([x.message,x.reason].filter(Boolean).join(' · ')||'Check the source and try again.');
  return x;
}
async function run(fn){
  if(busy.value)return;
  busy.value=true;msg.value='';
  try{await fn();}catch(e){msg.value=e.name==='AbortError'?tr('Stopped'):tr(e.message);}
  finally{busy.value=false;}
}
async function discard(){
  return !changes.value.length || await askConfirm({title:tr('Unsaved changes'),message:tr('Discard this preview?')});
}
async function inspect(action='inspect',args={}){
  const x=await query(action,args);
  if(light.value&&(light.value.env!==x.env||light.value.stamp!==x.stamp||light.value.revision!==x.revision))light.value=null;
  report.value=x;draft.value={...x.profile};
  if (kind.value==='music' && x.musicSession?.sessionId!==jukebox.direct?.sessionId)await refreshMusicOwner();
}
async function openLibrary(k,id='',t=0,file=''){
  if(compact.value){expand();return;}
  if(busy.value || !await discard())return;
  visible.value=true; kind.value=k;tab.value=t; search.value='';filter.value='all';goal.value='auto';scope.value='title';
  fileChecks.value=null;pageSize.value=250;diagnostics.value=null;addons.value=null;light.value=null;rows.value=[];report.value=null;draft.value=null;tools.value=[];update.value=null;portable.value='';
  await nextTick();document.getElementById('experience-search')?.focus();
  await run(async()=>{
    const result=await query('catalog',file?{matchFile:file}:{});
    rows.value=result.items;
    const requested=result.selected||id;
    titleId.value=rows.value.find(x=>x.id===requested||x.aliases?.includes(requested))?.id||((file||id)?'':rows.value[0]?.id)||'';
    if((file||id) && !titleId.value)msg.value=tr('The selected item is unavailable. Choose a matching local file.');
    if(titleId.value)await inspect();
    if(t===3)tools.value=(await query('tools')).tools;
  });
}
function launch(e){openLibrary(e.detail.kind,e.detail.id,e.detail.tab,e.detail.file);}
onMounted(()=>window.addEventListener('ucc-experience',launch));
onBeforeUnmount(()=>{window.removeEventListener('ucc-experience',launch);arm.value?.abort();clearInterval(interval);});
async function close(){
  if(trial.value){compact.value=true;return;}
  if(arm.value)arm.value.abort();
  if((busy.value&&!arm.value) || !await discard())return;
  visible.value=false;report.value=null;draft.value=null;
}
async function select(id,s=scope.value){
  if(busy.value || !await discard())return;
  addons.value=null;light.value=null;titleId.value=id;scope.value=s;report.value=null;draft.value=null;update.value=null;portable.value='';
  await run(()=>inspect());
}
function panel(n){
  tab.value=n;
  if(n===3 && !tools.value.length)run(async()=>{tools.value=(await query('tools')).tools;});
  if(n===2)run(async()=>{controllers.value=(await api('/api/controllers/battery')).controllers||[];});
}
function suggest(value){
  run(async()=>{
    const x=await query('inspect',{goal:value});
    if(x.revision!==report.value.revision)throw Error('Settings changed. Refresh first.');
    goal.value=value;
    draft.value=game.value ? {...x.recommendation,
      gameStyle:draft.value?.gameStyle ?? x.recommendation.gameStyle,
      unityDisplay:draft.value?.unityDisplay ?? x.recommendation.unityDisplay,
    } : {...x.recommendation};
  });
}
function pace(){
  if(!report.value?.gameInfo?.frameLimit?.eligible)return;
  draft.value={...draft.value,paceSession:true};
  tab.value=0;
}
function save(action){
  run(async()=>{
    const label=scope.value==='library'?tr(kinds[kind.value]):report.value.title;
    if(!await askConfirm({title:tr(action)+' · '+label,message:tr('Changes apply on the next launch of this title. More specific profiles take priority.')+' '+tr(scope.value)}))return;
    await inspect(action,{revision:report.value.revision,profile:draft.value});
    const row=rows.value.find(y=>y.id===titleId.value);
    const latest=matched.value.find(y=>y.profileConfirmed && y.plan===report.value.activePlan);
    if(row){row.last=latest?.when;row.passed=latest?.passed;}
    if(scope.value==='library')applyChecks((await query('catalog')).items);
    msg.value=tr('Saved and read back.');
  });
}
function portableGoal(){
  portable.value=fmt({version:1,kind:kind.value,goal:goal.value});
}
function importGoal(){
  try{
    const x=JSON.parse(portable.value);
    if(x.version!==1 || x.kind!==kind.value || !goals.value.includes(x.goal))throw Error();
    suggest(x.goal);
  }catch{msg.value=tr('Invalid goal for this library.');}
}
function reviewIncident(){
  run(async()=>{
    const notice=report.value?.incident;
    const revision=notice?.id||notice?.repairRevision;
    const damaged=!!notice?.repairRevision;
    const prompt=damaged
      ? tr('Move this damaged record into a separate recovery file and clear the launch hold. No game will be started.')
      : tr('Keep the history and clear the launch hold for this title. No game will be started.');
    if(!revision || !await askConfirm({title:tr(damaged?'Quarantine damaged incident?':'Allow future launches?'),message:notice.observation+' '+prompt}))return;
    if(report.value?.incident!==notice)return;
    await inspect('review-incident',{revision});
    msg.value=tr(damaged?'Incident quarantined. No game was started.':'Incident reviewed. No game was started.');
  });
}
async function launchCurrent(measuring=false){
  if(kind.value==='music'){
    if(runningTrack.value && runningTrack.value!==titleId.value)throw Error('Stop the previous track before launching another.');
    if(!runningTrack.value) {
      await playExperienceTrack(titleId.value,report.value.revision,scope.value);
      await inspect();
    }
    return;
  }
  const res=await quickAutoTuneAndLaunch(kind.value,{id:titleId.value,experienceKey:report.value.key,stamp:report.value.stamp,measureWithMpv:measuring&&video.value});
  if(!res?.ok)throw Error(res?.message||'Launch was not confirmed.');
}
function launchOnly(){
  run(async()=>{
    await launchCurrent();
    msg.value=tr('Launch requested. Refresh to check the running settings.');
  });
}
function align(){
  run(async()=>{
    await inspect('align',{revision:report.value.revision});
    msg.value=tr(report.value.timing?.reliable?'Measured timing is available on the next launch.':'No reliable automatic adjustment. Use manual timing or review the subtitle file.');
  });
}
function capture(test=false,start=false){
  run(async()=>{
    const data={action:test?'flicker':'capture',kind:kind.value,id:titleId.value,scope:scope.value,...limits.value};
    if(test){light.value=null;data.seconds=Math.min(10,data.seconds);data.threshold=threshold.value;}
    if(!Number.isInteger(data.seconds)||data.seconds<5||data.seconds>120||!Number.isInteger(data.wait)||data.wait<0||data.wait>600)
      throw Error('Check the duration and wait limits.');
    if(start&&data.wait===0)throw Error('Set a wait time to launch and measure.');
    if(start){
      const before=report.value;
      await launchCurrent(true);
      await inspect();
      if(before.key!==report.value.key||before.stamp!==report.value.stamp)
        throw Error('Playback source changed. Check the current title before recording.');
    }
    data.revision=report.value.revision;
    arm.value=new AbortController();
    trial.value=true;elapsed.value=0;
    sessionLabel.value=test?tr('Flicker check'):tr('Run')+' '+data.label;
    const begun=Date.now();
    interval=setInterval(()=>{elapsed.value=Math.floor((Date.now()-begun)/1000);},1000);
    try{
      const response=await fetch(url,{method:'POST',signal:arm.value.signal,headers:{'X-UCC-Token':TOKEN,'Content-Type':'application/json'},body:JSON.stringify(data)});
      const x=await response.json();
      if(!x.ok)throw Error(x.message||'Measurement failed.');
      if(test){
        await inspect();
        if(x.env!==report.value.env || x.revision!==report.value.revision || x.stamp!==report.value.stamp)
          throw Error('Output or settings changed. Refresh and repeat with the game in focus.');
        light.value={...x,id:titleId.value};
        msg.value=tr(x.dark?'Inconclusive · black or protected frames':x.suspect?'Repeated brightness reversals detected':'No repeated large reversals in this sample');
        return;
      }
      const row=rows.value.find(v=>v.id===titleId.value);
      if(row&&x.result.profileConfirmed){row.last=x.result.when;row.passed=x.result.passed;}
      await inspect();
      msg.value=tr(x.result.passed?'Pass':'Failed')+' · '+tr(x.result.profileConfirmed?'Measurement saved.':'Performance only. Settings unconfirmed.');
    }finally{clearInterval(interval);arm.value=null;trial.value=false;}
  });
}
async function play(){
  if(runningTrack.value){
    const same=runningTrack.value===titleId.value;
    if (arm.value && same) arm.value.abort();
    if(await jukeboxStop() && same && !changes.value.length && !busy.value)await run(()=>inspect());
  } else await run(()=>launchCurrent());
}
function command(path,data,confirmText){
  run(async()=>{
    if(!await askConfirm({title:tr('Review action'),message:confirmText}))return;
    const x=await api(path,data);
    msg.value=x.message||tr(x.ok?'Done':'Action failed');
    if(tab.value===3)tools.value=(await query('tools')).tools;
    if(tab.value===2)await inspect();
  });
}
async function maintenance(dlc){
  const id=titleId.value;
  await close();
  if(!visible.value){
    if(dlc)openDlcModal('game-explorer',id);
    else openUpdatesModal('scanner',id);
  }
}
function applyChecks(items){
  const checks=new Map(fileChecks.value?.checks.map(x=>[x.id,x.reading]));
  rows.value=items.map(x=>({...x,reading:checks.get(x.id)}));
}
function checkFiles(){
  run(async()=>{
    checkingFiles.value=true;
    arm.value=new AbortController();
    try{
      const data={kind:kind.value,action:'check-files',scope:deepCheck.value?'library':'title'};
      const response=await fetch(url,{method:'POST',signal:arm.value.signal,headers:{'X-UCC-Token':TOKEN,'Content-Type':'application/json'},body:JSON.stringify(data)});
      const x=await response.json();
      if(!x.ok)throw Error(x.message||'Inspection stopped');
      fileChecks.value=x;
      applyChecks(rows.value);
      msg.value=x.checks.length+' '+tr('sources sampled')+' · '+fileFlags.value+' '+tr('to review');
    }finally{arm.value=null;checkingFiles.value=false;}
  });
}
function scan(){
  run(async()=>{
    arm.value=new AbortController();
    try{
      const response=await fetch(url,{method:'POST',signal:arm.value.signal,headers:{'X-UCC-Token':TOKEN,'Content-Type':'application/json'},body:JSON.stringify({kind:'game',action:'integration-scan'})});
      const x=await response.json();
      if(!x.ok)throw Error(x.message||'Inspection stopped');
      diagnostics.value=x;
      issuesOnly.value=false;
    }finally{arm.value=null;}
  });
}
function store(){run(async()=>{addons.value=await query('addons');});}
function check(){run(async()=>{update.value=(await query('update')).check;});}
const peak=computed(()=>report.value?.screen.hdr===true?tr('HDR'):report.value?.screen.hdr===false?'SDR':tr('Unknown'));
</script>

<template>
  <button class="btn btn-sm btn-cyan" data-exp-open @click="openLibrary(kind)">{{tr('Experience')}}</button>
  <AvDesk v-if="game||kind==='film'" :key="kind" ref="desk" :kind="kind" hidden-trigger/>
  <Teleport to="body">
    <div v-if="visible&&compact" class="ex-dock row" role="status" aria-live="polite">
      <div><strong>{{sessionLabel}} · {{report?.title}}</strong>
        <small>{{trial?tr('Waiting for live counters or measuring…')+' '+elapsed+' s':msg}}</small>
      </div>
      <button v-if="runningTrack" class="btn btn-sm" @click="play">{{tr('Stop music')}}</button>
      <button v-if="arm" class="btn btn-sm" @click="arm.abort()">{{tr('Stop')}}</button>
      <button class="btn btn-cyan btn-sm" @click="expand">{{tr('Show details')}}</button>
    </div>
    <div v-if="visible&&!compact" class="ex-shade" @keydown.esc.stop="close">
      <section role="dialog" aria-modal="true" :aria-label="tr('Experience')" class="ex-window">
        <header class="row">
          <strong>{{tr('Experience')}}</strong>
          <button v-for="(label,k) in kinds" :key="k" class="btn" :aria-pressed="kind===k" :disabled="busy" @click="openLibrary(k)">{{tr(label)}}</button>
          <span class="space"></span>
          <button v-if="runningTrack" class="btn" :title="jukebox.direct?.title" @click="play">{{tr('Stop music')}}</button>
          <button class="btn" :disabled="busy" @click="openLibrary(kind,titleId,tab)">{{tr('Refresh')}}</button>
          <button class="btn" :disabled="busy&&!arm" @click="close">{{tr(trial?'Return to library':'Close')}}</button>
        </header>
        <div class="ex-columns">
          <aside>
            <input id="experience-search" v-model="search" type="search" :placeholder="tr('Search titles or files')" :aria-label="tr('Search')">
            <div class="row">
              <select v-model="filter" :aria-label="tr('Test queue')">
                <option value="all">{{tr('All titles')}}</option><option value="pending">{{tr('No result')}}</option><option value="fail">{{tr('Failed')}}</option>
                <option v-if="fileChecks" value="files">{{tr('Check files')}} · {{fileFlags}}</option>
              </select>
              <small>{{found.length}} / {{rows.length}}</small>
            </div>
            <div v-if="!game" class="ex-check">
              <button class="btn" :disabled="busy" @click="checkFiles">{{tr('Check media files')}}</button>
              <label><input v-model="deepCheck" type="checkbox" :disabled="busy">{{tr('Sample up to 13 regions per file')}}</label>
              <small v-if="fileChecks">{{fileChecks.checks.length}} {{tr('sources sampled')}} · {{fileFlags}} {{tr('to review')}}</small>
            </div>
            <div class="ex-list">
              <button v-for="x in found.slice(0,pageSize)" :key="x.id" :disabled="busy" :aria-pressed="titleId===x.id" @click="select(x.id)">
                <span>{{x.title}} {{x.aliases?.length>1?' · ×'+x.aliases.length:''}}</span><small>{{x.last?(x.passed?'✓':'×'):'○'}} {{x.leaf}}</small>
                <small v-if="x.reading&&x.reading.state!=='sampled'" class="warn">{{tr(x.reading.state)}}</small>
              </button>
              <button v-if="found.length>pageSize" class="btn" @click="pageSize+=250">{{tr('Show more')}}</button>
              <p v-if="!found.length&&!busy">{{tr('No local titles')}}</p>
            </div>
          </aside>
          <div class="ex-right">
            <div v-if="msg||busy" class="ex-msg row" role="status">
              {{checkingFiles?tr('Inspecting media files…'):arm?tr(tab===3?'Inspecting game folders…':'Waiting for live counters or measuring…'):busy?tr('Checking…'):msg}}
              <span v-if="trial">{{elapsed}} s</span>
              <button v-if="arm" class="btn" @click="arm.abort()">{{tr('Stop')}}</button>
            </div>
            <article v-if="!report&&!busy&&!rows.length">
              <h3>{{tr('No local titles')}}</h3>
              <p>{{tr('Add a local title to configure playback or collect measurements.')}}</p>
              <button class="btn" @click="panel(3)">{{tr('Companion Tools')}}</button>
              <p v-for="t in tools" :key="t.id">{{t.name}} · {{tr(t.running?'Running':t.installed?'Located':'Missing')}}</p>
            </article>
            <template v-if="report">
              <div class="ex-summary">
                <h2>{{report.title}}</h2>
                <div v-if="reading" :class="reading.state==='sampled'?'':'warn'">{{tr(reading.state)}} · {{reading.empty}} / {{reading.checked}} {{tr('sampled regions contain only zeros. This check cannot prove the whole file plays.')}}</div>
                <div v-if="report.needsRestart" class="warn">{{tr(video?'Player differs from the saved profile. Refresh or replay before measuring.':'Stop and replay this track to measure the current profile.')}}
                  <span v-if="video"> {{report.playbackIssues.join(' · ')}}</span>
                </div>
                <div v-if="report.alternative" class="warn">{{tr('Original header empty. Playing the matching local MP3 leaves the original unchanged.')}} {{report.alternative}}</div>
                <div v-else-if="report.emptyHeader" class="warn">{{tr('The file starts with empty data. Check download progress or restore a verified copy.')}}</div>
                <div v-if="report.storage.profiles!=='ready'||report.storage.history!=='ready'" class="warn">{{tr('Local storage')}} · {{tr('Profiles')}} {{report.storage.profiles}} · {{tr('History')}} {{report.storage.history}}</div>
                <div v-if="report.fault" class="warn">{{tr('Graphics check failed. Verify the driver in Windows Device Manager.')}} {{tr(report.displayHealth)}} · {{report.drivers.filter(d=>d.code!==0&&d.code!==22).map(d=>d.name+' · '+d.code).join(', ')}}</div>
                <small>{{report.hardware.gpuName}} · {{report.screen.label}} · {{peak}}</small>
                <small>{{report.routed?.name||tr('No output')}} · {{report.routed?.channels}} ch · {{report.routed?.hz}} Hz
                  <b v-if="report.routed?.muted" class="warn">{{tr('Muted')}}</b>
                </small>
              </div>
              <nav class="row"><button v-for="(name,i) in (game?[...panels,'Benchmark lab']:panels)"  :key="i" :disabled="busy" class="btn" :aria-pressed="tab===i" @click="panel(i)">{{tr(name)}}</button></nav>
              <div :key="tab" class="ex-scroll">
                <template v-if="tab===0">
                  <div class="row">
                    <button v-for="(text,s) in {library:'Library defaults',title:'This title',output:'This title + display + default output'}" :key="s" :disabled="busy" class="btn" :aria-pressed="scope===s" @click="select(titleId,s)">{{tr(text)}}</button>
                  </div>
                  <article>
                    <div v-if="report.incident" role="alert" class="warn">
                      <strong>{{tr('Launch paused for review')}}</strong>
                      <p>{{report.incident.observation}}</p>
                      <button class="btn" :disabled="busy||report.fault||!(report.incident.id||report.incident.repairRevision)" @click="reviewIncident">{{tr(report.incident.repairRevision?'Review & quarantine':'Review & allow future launches')}}</button>
                    </div>
                    <h3>{{tr('Effective settings')}} · {{tr(report.effectiveSource)}}</h3>
                    <p v-if="game">{{tr(styleLabels[report.session?.intent?.style] || (report.competitive?'Competitive':'Balanced'))}} · {{report.gameInfo.engine||report.gameInfo.api}} · {{report.session.strategy}} · {{report.session.reason}} · {{report.session.targetFps?report.session.targetFps+' FPS '+tr('target'):tr('Engine timing')}} · {{tr('Frame cap')}} {{report.session.pacing}}</p>
                    <p v-if="game && report.gameInfo.frameLimit">
                      RTSS · {{tr(report.gameInfo.frameLimit.why)}} · {{tr('Profile limit')}} {{report.gameInfo.frameLimit.current ?? '—'}} FPS
                      <span v-if="report.gameInfo.frameLimit.eligible"> → {{report.gameInfo.frameLimit.activeTarget}} FPS · {{tr('preview only')}}</span>
                    </p>
                    <p v-if="video">{{report.media.width}} × {{report.media.height}} · {{report.media.transfer}} → {{report.mpv['target-trc']||tr('Player')}} · {{report.signal.evidence}} · {{report.media.state}}</p>
                    <p v-if="kind==='music'">{{report.track?.codec_name}} · {{report.track?.sample_rate}} Hz · {{report.track?.channels}} ch → {{report.effective.layout}} · {{report.effective.dynamics}}</p>
                    <p v-if="kind==='music'&&report.track?.sample_rate && Number(report.track.sample_rate)!==report.routed?.hz" class="warn">{{tr('Sample rates differ. Windows may resample this track.')}}</p>
                    <p v-if="report.effective.route && report.effective.route!==report.routed?.id" class="warn">{{tr('Selected output is offline.')}}</p>
                    <p v-if="kind==='music'">{{tr('Jukebox applies dynamics. Play here also applies the route, layout and delay.')}}</p>
                    <p v-if="game && report.gameInfo.watcher?.diagnostics?.lastGameCheck">
                      {{tr('Last foreground check')}} · {{report.gameInfo.watcher.diagnostics.lastGameCheck.title}} · {{tr(report.gameInfo.watcher.diagnostics.lastGameCheck.reason)}} · {{report.gameInfo.watcher.diagnostics.lastGameCheck.actualPriority||'—'}}
                    </p>
                    <p v-if="game">{{tr('Automatic CPU scheduling')}} · {{tr(report.gameInfo.watcher?.cpu && report.gameInfo.watcher?.enabled ? 'Enabled for eligible foreground games' : 'Off or unavailable')}}</p>
                    <p v-if="game && report.launchDisplay">
                      {{tr('Saved display request')}} · {{report.launchDisplay.engine}} · {{tr(report.launchDisplay.reason)}}
                      <code v-if="report.launchDisplay.ready">{{report.launchDisplay.arguments}}</code>
                    </p>
                    <p v-if="game">{{tr('UCC rechecks protection and launch options before starting. Confirm internal resolution and scaling in the game.')}}</p>
                    <div class="ex-intent" v-if="game && report.lastRun?.run">
                      <strong>{{tr('Last captured session')}} · {{report.lastRun.run.date}} · {{tr(report.lastRun.assessment)}}</strong>
                      <span>{{report.lastRun.run.avgFps}} FPS · 1% {{report.lastRun.run.low1Fps}} · 0.1% {{report.lastRun.run.low01Fps}} · {{report.lastRun.run.avgFrameMs}} ms · P99 {{report.lastRun.run.p99Ms}} ms</span>
                      <span>{{report.lastRun.run.stutters}} {{tr('stutters')}} &gt; {{report.lastRun.run.stutterThresholdMs}} ms · {{report.lastRun.run.captureBackend}} · {{report.lastRun.run.sampleSeconds}} / {{report.lastRun.run.durationSec}} s</span>
                      <span>{{tr('Display')}} {{report.lastRun.run.outputMode||'—'}} · {{tr('Window')}} {{report.lastRun.run.windowSize||'—'}} · {{tr('Priority')}} {{report.lastRun.run.scheduling||'—'}}</span>
                      <span :style="report.lastRun.run.peakGpuHotSpot>=report.lastRun.hotspotWarningC ? { color:'var(--text-amber)' } : {}">
                        {{tr('Peak GPU')}} {{report.lastRun.run.peakGpuTemp>0 ? report.lastRun.run.peakGpuTemp+' °C' : '—'}}
                        · {{tr('Hotspot')}} {{report.lastRun.run.peakGpuHotSpot>0 ? report.lastRun.run.peakGpuHotSpot+' °C' : '—'}}
                        · {{tr('Warning at')}} {{report.lastRun.hotspotWarningC}} °C
                      </span>
                      <span v-if="report.lastRun.pacingScore!=null">{{tr('Pacing')}} {{report.lastRun.pacingScore}}/100 · {{tr('1% low divided by average FPS')}}</span>
                      <span v-if="report.lastRun.fpsChange!=null">{{tr('Change since previous capture on this output')}} · Δ {{report.lastRun.fpsChange}} FPS · Δ 1% {{report.lastRun.lowChange}} FPS</span>
                      <small>{{tr(report.lastRun.nextCheck)}}</small>
                    </div>
                    <p v-else-if="game">{{tr('No session tied to this exact installation yet. Record a foreground run in Performance & Benchmarks.')}}</p>
                    <div class="row">
                      <button v-if="game||video" class="btn btn-cyan" :disabled="busy||!!changes.length||!!report.incident" @click="launchOnly">{{tr(game?'Launch game':'Play here')}}</button>
                      <button v-if="game||kind==='film'" class="btn" :disabled="busy||!!changes.length" @click="openDesk">{{tr(game?'Preview permanent edits':'Picture & sound')}}</button>
                      <button class="btn" :disabled="busy" @click="panel(1)">{{tr('Measure performance')}}</button>
                    </div>
                    <p v-if="report.battery">{{tr('On battery')}}</p>
                    <details><summary>{{tr('Show active profile')}}</summary><pre>{{fmt(report.effective)}}</pre></details>
                  </article>
                  <article v-if="video&&report.sidecar">
                    <h3>{{tr('German timing')}} · {{report.sidecar}}</h3>
                    <template v-if="report.timing">
                      <b>{{tr(report.timing.reliable?'Measured suggestion':'Review needed')}} · {{report.timing.delayMs>0?'+':''}}{{report.timing.delayMs}} ms · {{report.timing.speed}}×</b>
                      <p>{{tr('Matched reference cues')}} · {{report.timing.before}} → {{report.timing.after}} / {{report.timing.samples}} · {{tr('Nearest alternative')}} {{report.timing.rival}}</p>
                      <p>{{tr('Early, middle and late matches')}} · {{report.timing.thirds.join(' / ')}} · {{tr(report.timing.reason)}}</p>
                      <p v-if="report.timing.laterReferences>4" class="warn">{{report.timing.laterReferences}} {{tr('later reference cues. Check the ending for missing dialogue.')}}</p>
                    </template>
                    <p>{{tr('Timing applies only to the matching German track. Check the beginning, middle and end. The subtitle file stays unchanged.')}}</p>
                    <button class="btn" :disabled="busy||!!changes.length" @click="align">{{tr('Measure subtitle timing')}}</button>
                  </article>
                  <article v-if="game&&report.gameInfo.origins?.length">
                    <strong>{{report.gameInfo.origins.length}} {{tr('records share one executable and profile.')}}</strong>
                    <p v-if="report.gameInfo.conflict" class="warn">{{tr('Sources disagree. Auto preserves legacy timing and only prioritizes speed when all records agree.')}}</p>
                    <details><summary>{{tr('Source records')}}</summary><pre>{{fmt(report.gameInfo.origins)}}</pre></details>
                  </article>
                  <h3>{{tr('Preview a goal')}} · {{tr('Choose to recalculate')}}</h3>
                  <div class="row">
                    <button v-for="g in goals" :key="g" :disabled="busy" class="btn" :aria-pressed="goal===g" @click="suggest(g)">{{tr(game ? gameGoals[g] : g)}}</button>
                  </div>
                  <p v-if="game">{{tr('Auto favors response for shooters, consistent timing for Soulslikes and detail for story games. An explicit quality goal replaces the automatic choice.')}} {{tr('Texture budget')}} · {{report.hardware.textureBudget}}</p>
                  <p v-else>{{tr('Auto preserves source dynamics. Voice lifts the speech band. Night reduces peaks.')}} {{video?tr('Clean adds debanding.'):''}}</p>
                  <div v-if="game && report.session?.intent" class="ex-intent">
                    <strong>{{tr('Active plan')}} · {{tr(styleLabels[report.session.intent.style])}}</strong>
                    <span>{{tr(report.session.intent.source)}} · {{tr(report.session.intent.priority)}}</span>
                    <span>{{tr(report.session.intent.output)}} · {{tr(report.session.intent.motion)}}<b v-if="report.session.intent.timingLimit"> · {{report.session.intent.timingLimit}} FPS</b></span>
                    <small>{{tr('A target is a plan. Compare measured FPS and frame times in Performance tests.')}}</small>
                  </div>
                  <p v-if="game && goal==='detail' && draft.quality==='balanced'">{{tr('Fidelity preview uses Balanced on integrated graphics or below 6 GB of VRAM. You can override Quality below and compare frame times.')}}</p>
                  <div v-if="game" class="ex-fields">
                    <label>{{field('gameStyle')}}<select v-model="draft.gameStyle"><option v-for="(label,v) in styleLabels" :key="v" :value="v">{{tr(label)}}</option></select></label>
                    <label v-for="(options,key) in {session:['auto','balanced','responsive','off'],gpu:['auto','keep','prefer'],quality:['optimal','quality','balanced','high_fps'],upscale:['inherit','native','quality','balanced','performance'],unityDisplay:['auto','keep','desktop','1080p','borderless']}" :key="key">{{field(key)}}<select v-model="draft[key]"><option v-for="v in options" :key="v" :value="v">{{tr(key==='quality'?qualityLabels[v]:v)}}</option></select></label>
                    <label>{{tr('FPS target')}} · 0 = {{tr('auto')}} ({{report.gameInfo?.frameLimit?.suggested || tr('Engine timing')}})<input v-model.number="draft.targetFps" type="number" min="0" max="1000"></label>
                    <label v-for="k in ['conserveBattery','paceSession','zeroBlur','graphics','syncHdr','performance','skipIntros']" :key="k"><input v-model="draft[k]" type="checkbox">{{field(k)}}</label>
                  </div>
                  <div v-else class="ex-fields">
                    <template v-if="video">
                      <label v-for="(options,key) in {presentation:['auto','flip','legacy','software'],picture:['auto','sdr','hdr','expand','player'],scaling:['auto','native','player'],banding:['auto','yes','no','player'],captions:['inherit','de','en','tr','off'],timing:['auto','manual','off'],inputRange:['auto','limited','full'],inputMatrix:['auto','player','bt.601','bt.709','bt.2020-ncl'],inputCurve:['auto','player','srgb','bt.1886','pq','hlg'],inputPrimaries:['auto','player','bt.601-525','bt.601-625','bt.709','bt.2020']}" :key="key">{{field(key)}}<select v-model="draft[key]"><option v-for="v in options" :key="v" :value="v">{{v==='expand'?tr('SDR → HDR on HDR displays'):tr(v)}}</option></select></label>
                      <label v-for="k in ['peak','contrast','saturation','gamma','delayMs','speed']" :key="k">{{field(k)}}<input v-model.number="draft[k]" type="number" :step="k==='speed'?0.001:1"></label>
                      <label><input v-model="draft.follow" type="checkbox">{{tr('Follow display changes')}}</label>
                    </template>
                    <p v-if="({ '5.1':6,'7.1':8 }[draft.layout]||0)>(report.outputs.find(o=>draft.route?o.id===draft.route:o.primary)?.channels??0)" class="warn">{{tr('More channels selected than Windows reports. Check speaker routing or use auto-safe.')}}</p>
                    <p v-if="video">{{tr('Restart playback after changing presentation or audio filters. Legacy presentation uses SDR. Software uses CPU decoding and Windows WARP, with SDR output and no custom shaders. It can drop frames at high resolutions.')}}</p>
                    <label v-if="kind==='music'"><input v-model="draft.localMp3Fallback" type="checkbox">{{tr('Use a matching local MP3 if a WAV or FLAC header is empty')}}</label>
                    <label v-if="kind==='music'">{{tr('Local player')}}<select v-model="draft.musicEngine">
                      <option value="auto">{{tr('Automatic · prefer mpv')}}</option><option value="direct">mpv · WASAPI</option>
                      <option value="browser">{{tr('Web Audio · default output')}}</option>
                    </select></label>
                    <p v-if="kind==='music'">{{tr('The library uses this player. Play here and audio tests use mpv. Output selection, channel layout, delay and disconnect protection require mpv.')}}</p>
                    <p v-if="kind==='music' && draft.musicEngine==='browser' && (draft.route || draft.layout!=='auto-safe' || draft.audioMs || draft.pauseOnDisconnect || !draft.downmixHeadroom)" class="warn">{{tr('Choose Automatic or mpv to save these output settings.')}}</p>
                    <label v-if="kind==='music'"><input v-model="draft.legacyMusicChain" type="checkbox">{{tr('Allow legacy jukebox system tuning')}}</label>
                    <label><input v-model="draft.pauseOnDisconnect" type="checkbox">{{tr('Pause if the selected device disconnects')}}</label>
                    <label><input v-model="draft.downmixHeadroom" type="checkbox">{{tr('Reserve headroom when mpv folds surround to stereo')}}</label>
                    <label>{{tr('Dynamics')}}<select v-model="draft.dynamics"><option v-for="v in ['original','voice','night']" :key="v" :value="v">{{tr(v)}}</option></select></label>
                    <label>{{tr('Channels')}}<select v-model="draft.layout"><option v-for="v in ['auto-safe','auto','stereo','5.1','7.1']" :key="v">{{v}}</option></select></label>
                    <label>{{tr('Audio delay (ms)')}}<input v-model.number="draft.audioMs" type="number" min="-5000" max="5000"></label>
                    <label>{{tr('Output')}}<select v-model="draft.route" :disabled="scope==='library'"><option value="">{{tr('Windows default')}}</option><option v-for="o in report.outputs" :key="o.id" :value="o.id">{{o.name}}</option></select></label>
                  </div>
                  <details>
                    <summary>{{tr('Share a goal with another PC')}}</summary>
                    <p>{{tr('Only library and goal travel. The receiving PC calculates settings using its hardware.')}}</p>
                    <textarea v-model="portable" :aria-label="tr('Portable goal')" rows="5"></textarea>
                    <div class="row"><button class="btn" @click="portableGoal">{{tr('Generate')}}</button><button class="btn" :disabled="busy" @click="importGoal">{{tr('Preview here')}}</button></div>
                  </details>
                </template>
                <template v-if="tab===1">
                  <article v-if="game">
                    <h3>{{tr('Flicker check')}}</h3>
                    <p>{{tr('Arm the check, then focus the game and hold a still scene for up to 10 seconds. Only the matching window is sampled. This can miss fast flashes and monitor VRR flicker.')}}</p>
                    <div class="row"><label>{{tr('Brightness jump (5–220)')}}<input v-model.number="threshold" type="number" min="5" max="220"></label>
                      <button class="btn btn-cyan" :disabled="busy||!!changes.length||report.fault||!!report.incident" @click="capture(true)">{{tr('Check flicker')}}</button></div>
                    <template v-if="light&&!changes.length && threshold===light.threshold">
                      <p>{{light.screen}} · {{light.hdr==null?tr('Color mode unknown'):light.hdr?'HDR':'SDR'}} · PID {{light.pid}} · {{light.width}} × {{light.height}}</p>
                      <p>{{light.measuredHz}} {{tr('samples per second')}} · {{tr('Threshold')}} {{ light.threshold }} · {{new Date(light.atUtc).toLocaleTimeString()}}</p>
                      <p class="warn">{{tr(light.dark?'Inconclusive · black or protected frames':light.suspect?'Repeated brightness reversals detected':'No repeated large reversals in this sample')}}</p>
                      <p>{{light.values.length}} {{tr('samples')}} · {{light.jumps}} {{tr('jumps')}} · {{light.reversals}} {{tr('reversals')}}</p>
                      <svg viewBox="0 0 400 55" width="100%" height="64"><polyline fill="none" stroke="currentColor" stroke-width="2" :points="light.values.map((n,i)=>[400*i/Math.max(1,light.values.length-1),54-n/5].join(',')).join(' ')"/></svg>
                      <p>{{tr('Compare the same scene after one change. Check overlays and HDR transitions first. If only the physical screen flashes, compare fixed refresh with VRR.')}}</p>
                      <details><summary>{{tr('Sample readings')}}</summary><pre>{{fmt({brightness:light.values,elapsedMs:light.sampleMs})}}</pre></details>
                    </template>
                    <p>{{tr('If frame times fluctuate, try pacing on an eligible existing RTSS profile. This does not enable a disabled hook. Save the preview, relaunch, compare A and B, then Undo if worse.')}}</p>
                    <button class="btn" :disabled="busy||!!changes.length||report.fault||scope==='library'||!report.session.allowed||!report.gameInfo?.frameLimit?.eligible||report.effectiveSource!==report.source&&report.local||report.session.pacing==='hook-disabled'||report.legacy" @click="pace">{{tr('Preview session frame cap')}}</button>
                  </article>
                  <h3>{{tr('Automatic capture')}}</h3>
                  <p>{{tr('Arm while active, launch and measure, or return to the library to start this title. Stop cancels the measurement.')}}</p>
                  <p>{{game?tr('Keep the game in front and repeat the same scene. FPS uses counted frames and measured time. P99 requires frame intervals from PresentMon.'):video?tr('Use UCC’s mpv player. Playback must advance without a seek.'):tr('Checks the active audio session from Play here. Listening quality requires a human check.')}}</p>
                  <p v-if="video">{{tr('Default player')}} · {{report.defaultPlayer}}. {{tr('Launch & measure uses mpv once. Sync measures the audio and video clocks. Check subtitle timing separately.')}}</p>
                  <div class="ex-fields">
                    <label>{{tr('Run')}}<select v-model="limits.label"><option>A</option><option>B</option></select></label>
                    <label>{{tr('Duration (s)')}}<input v-model.number="limits.seconds" type="number" min="5" max="120"></label>
                    <label>{{tr('Wait for launch (s)')}}<input v-model.number="limits.wait" type="number" min="0" max="600"></label>
                    <label v-if="game">{{tr('Minimum mean FPS')}}<input v-model.number="limits.minFps" type="number" min="0" max="1000"></label>
                    <template v-if="video">
                      <label>{{tr('Maximum drops')}}<input v-model.number="limits.maxDrops" type="number" min="0" max="200"></label>
                      <label>{{tr('Maximum sync error (ms)')}}<input v-model.number="limits.maxSyncMs" type="number" min="0" max="500"></label>
                    </template>
                  </div>
                  <div class="row">
                    <button class="btn btn-cyan" :disabled="busy||!!changes.length" @click="capture()">{{tr('Arm capture')}}</button>
                    <button class="btn" :disabled="busy||!!changes.length||!limits.wait||!!report.incident||(kind!=='music'&&report.fault)" @click="capture(false,true)">{{tr('Launch & measure')}}</button>
                    <button v-if="video" class="btn" :disabled="busy||!!changes.length" @click="run(()=>inspect('sample'))">{{tr('Decode sample')}}</button>
                    <span v-if="video">{{report.media.state}}</span>
                  </div>
                  <p>{{tr('Pass covers the displayed measurements. Check perceived quality separately.')}}</p>
                  <h3>{{tr('Latest on this hardware')}}</h3>
                  <div class="ex-pair">
                    <article v-for="(x,i) in pair" :key="i">
                      <h3>{{i?'B':'A'}} · <span :class="x?.passed?'ok':'warn'">{{x?tr(x.passed?'Pass':'Failed'):tr('No result')}}</span></h3>
                      <template v-if="x">
                        <p>{{x.criterion}}</p>
                        <strong>{{game?x.fps+' FPS':video?x.drops+' '+tr('drops')+' · '+x.syncMs+' ms':x.output}}</strong>
                        <small>{{x.seconds}} s · {{new Date(x.when).toLocaleString()}}</small>
                        <small>{{x.source}} · {{x.scope}}</small>
                        <small>{{!x.profileConfirmed?tr('Settings unconfirmed'):x.plan===report.activePlan?tr(game?'Same saved settings · session proof only':'Current profile'):tr('Different profile')}}</small>
                        <div v-if="game">{{x.frames}} {{tr('frames')}} · P99 {{x.p99Ms!=null?x.p99Ms+' ms':tr('Unavailable')}}</div>
                        <div v-if="video">{{tr('Renderer')}} {{x.rendererDrops}} · {{tr('Decoder')}} {{x.decoderDrops}}</div>
                      </template>
                    </article>
                  </div>
                  <p v-if="comparisonError" class="warn">{{comparisonError}}</p>
                  <p v-else-if="game&&pair[0]&&pair[1]">B − A · {{(pair[1].fps-pair[0].fps).toFixed(2)}} FPS</p>
                  <details v-for="x in report.history" :key="x.when">
                    <summary>{{x.label}} · {{new Date(x.when).toLocaleString()}} · {{tr(x.passed?'Pass':'Failed')}} · {{comparable(x)?tr('Matched'):tr('Different hardware or file')}}</summary>
                    <pre>{{fmt(x)}}</pre>
                  </details>
                </template>
                <template v-if="tab===2">
                  <div v-for="d in report.drivers" :key="d.name">{{d.name}} · {{d.driver}} · {{tr('Windows device code')}} {{d.code}}</div>
                  <h3>{{report.hardware.cpuName}} · {{report.hardware.cpuThreads}} {{tr('threads')}}</h3>
                  <p>{{report.hardware.gpuVendor}} · {{report.hardware.gpuTier}} · {{tr('Texture budget')}} {{report.hardware.textureBudget}}</p>
                  <article v-for="o in report.outputs" :key="o.id">
                    <strong>{{o.name}}</strong> · {{o.channels}} ch · {{o.hz}} Hz
                    <span v-if="o.primary" class="ok"> · {{tr('Windows default')}}</span>
                    <span v-if="o.muted" class="warn"> · {{tr('Muted')}}</span>
                  </article>
                  <h3>{{tr('Controllers')}}</h3>
                  <pre>{{controllers.length?fmt(controllers):tr('No controller data')}}</pre>
                  <h3>{{tr('Windows input settings')}}</h3>
                  <p>{{tr('The esports preset changes Windows for every app. Mouse speed 10, acceleration and trails off, keyboard delay 0 and speed 31. Turns off Sticky, Filter and Toggle Keys shortcuts.')}}</p>
                  <div class="row">
                    <button class="btn" :disabled="busy||!!changes.length" @click="command('/api/devices/input/preset',{preset:'esports'},tr('Apply the listed Windows changes across all apps?'))">{{tr('Apply esports preset')}}</button>
                    <button class="btn" :disabled="busy||!!changes.length" @click="command('/api/devices/input/restore',{},tr('Restore the saved Windows input backup?'))">{{tr('Restore input backup')}}</button>
                  </div>
                  <pre>{{fmt(report.peripherals)}}</pre>
                </template>
                <template v-if="tab===3">
                  <article v-if="game">
                    <h3>CreamInstaller · {{tr('Read-only inspection')}}</h3>
                    <div v-if="installer">
                      <p v-for="location in installer.locations" :key="location.fullName">{{location.fullName}} · {{location.version||tr('Version unknown')}}</p>
                      <p v-if="!installer.installed">{{tr('No installation found in standard folders or checked drive roots.')}}</p>
                    </div>
                    <p>{{tr('Local inspection only. No tool is started and no files are changed.')}}</p>
                    <button class="btn" :disabled="busy" @click="scan">{{tr('Inspect game library')}}</button>
                    <div v-if="diagnostics">
                      <p>{{diagnostics.total}} {{tr('targets')}} · {{diagnostics.detected}} CreamAPI · {{diagnostics.overlap}} {{tr('with wrappers')}} · {{diagnostics.incomplete}} {{tr('incomplete')}}</p>
                      <details v-if="diagnostics.rows.length" open>
                        <summary>{{tr('Findings')}} · {{new Date(diagnostics.checkedAt).toLocaleString()}}</summary>
                        <label><input v-model="issuesOnly" type="checkbox">{{tr('Only show CreamAPI matches')}}</label>
                        <div class="ex-results">
                          <button v-for="d in diagnostics.rows.filter(v=>!issuesOnly||v.detected)" :key="d.id" class="btn" :disabled="busy" :aria-pressed="titleId===d.id" @click="select(d.id)">
                            {{d.title}} · {{d.files}} {{tr('files')}} {{d.detected?' · CreamAPI':''}} {{d.wrapper?' · '+tr('wrapper'):''}} {{d.partial?' · '+tr('incomplete'):''}}
                          </button>
                        </div>
                      </details>
                    </div>
                  </article>
                  <article v-if="game">
                    <h3>CreamAPI · {{report.title}}</h3>
                    <p v-if="report.gameInfo.inspection.partial" class="warn">{{tr('Some folders could not be checked.')}}</p>
                    <p>{{tr('Checks the executable folder and game root. File presence cannot establish ownership or activation.')}}</p>
                    <b :class="report.gameInfo.inspection.detected?'warn':''">{{tr(report.gameInfo.inspection.detected?'Configuration or library found':'No matching active filenames')}}</b>
                    <p v-if="report.gameInfo.inspection.wrapper" class="warn">{{tr('Graphics or input wrapper present. Review before changing mods or verifying files.')}}</p>
                    <pre v-if="report.gameInfo.inspection.artifacts.length">{{fmt(report.gameInfo.inspection.artifacts)}}</pre>
                    <div class="row">
                      <button class="btn btn-cyan" :disabled="busy" @click="store">{{tr('Look up official DLC')}}</button>
                      <button class="btn" :disabled="busy" @click="maintenance(true)">{{tr('DLC & integrity')}}</button>
                      <button class="btn" :disabled="busy" @click="check">{{tr('Check upstream versions')}}</button>
                      <button class="btn" :disabled="busy" @click="maintenance(false)">{{tr('Updates & rollback')}}</button>
                    </div>
                    <p>{{tr('Version checks contact external catalogs. Confirm installation in the official launcher.')}}</p>
                    <p>{{tr('DLC lookup sends the title or app ID to store catalogs. Confirm ownership and downloads in your launcher.')}}</p>
                    <section v-if="addons">
                      <h3>{{tr('Official catalog and local clues')}} · {{new Date(addons.checkedAt).toLocaleString()}}</h3>
                      <div v-if="addons.summary?.steamCoverage">Steam · {{ addons.summary.steamCoverage }} · {{ addons.summary.metadataCount }}/{{ addons.summary.totalSteamDlcs }} · {{ addons.summary.cachedCount }} cached</div>
                      <p v-if="!addons.matchedById" class="warn">{{tr('Title search only. Verify the store listing and edition.')}}</p>
                      <p>Steam {{addons.steamAppId||'—'}} · {{addons.summary.totalSteamDlcs}} {{tr('listings')}} · {{addons.summary.installedSteamDlcs}} {{tr('possible depot matches')}}</p>
                      <p>GOG · {{addons.summary.localGogDlcsInstalled}} {{tr('local records')}} · Epic · {{addons.summary.localEpicAddonsInstalled}} {{tr('local records')}} · {{addons.summary.localEnginePacksInstalled}} {{tr('local packs')}}</p>
                      <details v-if="addons.steam.length">
                        <summary>{{tr('Store listings')}}</summary>
                        <div v-for="item in addons.steam" :key="item.appId" class="row ex-tool">
                          <strong>{{item.name}}</strong> · {{item.isFree?tr('Free'):item.price||tr('Unknown')}} · {{tr('Ownership unknown')}}
                        </div>
                      </details>
                      <p v-else>{{tr('No Steam listings returned. Store data may be unavailable.')}}</p>
                    </section>
                    <pre v-if="update">{{fmt(update)}}</pre>
                  </article>
                  <p v-if="game&&tools.filter(x=>x.running&&['rtss','capframex','specialk'].includes(x.id)).length>1" class="warn">{{tr('Several monitoring tools are open. Check for overlapping overlays before measuring.')}}</p>
                  <div v-for="tool in tools.filter(t=>!t.diagnostic)" :key="tool.id" class="row ex-tool">
                    <strong>{{tool.name}}</strong><small>{{tool.version}}</small><span class="space"></span>
                    <span :class="tool.running?'ok':''">{{tr(tool.running?'Running':tool.installed?'Located':'Missing')}}</span>
                    <button v-if="!tool.installed" class="btn" :disabled="busy" @click="goSetup">{{tr('Open setup')}}</button>
                    <button v-if="tool.installed" class="btn" :disabled="busy" @click="command('/api/setup/launch',{id:tool.id,folder:tool.running||tool.isCliOnly},tool.name+' · '+tr(tool.running||tool.isCliOnly?'Open folder':'Launch'))">{{tr(tool.running||tool.isCliOnly?'Open folder':'Launch')}}</button>
                  </div>
                </template>
                <BenchmarkLab v-if="game&&tab===5" :key="titleId" :query="query" :selected="titleId" :report="report" :goals="gameGoals" :locked="busy"
                  :can-preview="scope==='title'&&!changes.length&&!report.fault&&!report.incident" @select="select($event,'title')" @preview="panel(0);suggest($event)" @tests="panel(1)" @settings="panel(0)" />
                <template v-if="tab===4">
                  <h3>{{tr('Technical evidence')}}</h3>
                  <p>{{tr('This is a snapshot. Refresh after changing devices or launching a title. The recommended profile is a proposal.')}}</p>
                  <pre>{{fmt(report)}}</pre>
                </template>
              </div>
              <footer v-if="!tab||changes.length||kind==='music'">
                <div v-if="changes.length" class="ex-diff"><span v-for="k in changes" :key="k">{{field(k)}} · {{String(report.profile[k])||'—'}} → {{String(draft[k])||'—'}}</span></div>
                <div class="row">
                  <button v-if="kind==='music'" class="btn btn-cyan" :disabled="busy||!!changes.length" @click="play">{{tr(runningTrack?'Stop music':'Play here')}}</button>
                  <template v-if="!tab||changes.length">
                    <button class="btn btn-cyan" :disabled="busy||!changes.length" @click="save('save')">{{tr('Save profile')}}</button>
                    <button class="btn" :disabled="busy||!changes.length" @click="draft={...report.profile}">{{tr('Discard')}}</button>
                    <button class="btn" :disabled="busy||!report.canUndo||!!changes.length" @click="save('undo')">{{tr('Undo')}}</button>
                    <button class="btn" :disabled="busy||!report.local||!!changes.length" @click="save('reset')">{{tr('Inherit')}}</button>
                    <small>{{tr('Scope')}} · {{tr(scope)}}</small>
                  </template>
                </div>
              </footer>
            </template>
          </div>
        </div>
      </section>
    </div>
  </Teleport>
</template>
<style scoped>
.ex-dock{position:fixed;right:18px;bottom:40px;z-index:1270;max-width:calc(100vw - 36px);padding:12px 14px;box-shadow:0 12px 48px #0007;border:1px solid var(--text-cyan);border-radius:12px;background:var(--bg-card);color:var(--text-main)}
.ex-dock>div{max-width:min(420px,60vw);min-width:0}
.ex-dock strong,.ex-dock small{overflow-wrap:anywhere;white-space:normal}
.ex-shade{position:fixed;inset:0;display:grid;place-items:center;z-index:1270;background:color-mix(in srgb,var(--bg-deep) 82%,transparent);backdrop-filter:blur(6px)}
.ex-window{width:min(1210px,96vw);height:min(870px,94vh);display:flex;flex-direction:column;background:var(--bg-card);color:var(--text-main);border:1px solid var(--border);border-radius:14px;overflow:hidden;font-size:13px;line-height:1.55}
.ex-window *{box-sizing:border-box}
.row{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
.space{flex:1}
header,footer,.ex-summary,nav,.ex-msg{padding:10px 18px;border-bottom:1px solid var(--border)}
header strong{font-size:16px;margin-right:8px}
.ex-columns{display:grid;grid-template-columns:26% minmax(0,1fr);flex:1;min-height:0}
aside,.ex-right{display:flex;flex-direction:column;min-height:0;min-width:0}
aside{background:var(--bg-deep);padding:14px;gap:10px;border-right:1px solid var(--border)}
.ex-list,.ex-scroll{flex:1;min-height:0;overflow:auto;scrollbar-gutter:stable}
.ex-scroll{padding:14px 20px 16px;scroll-padding-bottom:16px}
.ex-list button{display:block;width:100%;padding:10px 9px;border-radius:6px;border:1px solid transparent;text-align:left;background:transparent;color:inherit;cursor:pointer}
small,.ex-list button span{display:block;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;max-width:100%}
.ex-window button[aria-pressed=true],.ex-list button:hover{border-color:var(--text-cyan);color:var(--text-cyan);background:color-mix(in srgb,var(--text-cyan) 10%,transparent)}
small,p{color:var(--text-muted);font-size:12px}
h2,h3,p{margin:4px 0 8px}h2{font-size:19px;line-height:1.3}h3{font-size:14px;margin-top:12px}
article,details,pre{border:1px solid var(--border);background:var(--bg-deep);border-radius:8px;padding:12px;margin:10px 0;overflow-wrap:anywhere}
article h3{margin-top:0}article details{padding:0;border:none;margin-bottom:0}
summary{cursor:pointer;color:var(--text-cyan)}
pre{white-space:pre-wrap;font:12px/1.6 monospace;user-select:text}
.ex-fields,.ex-pair{display:grid;gap:12px;grid-template-columns:repeat(auto-fit,minmax(182px,1fr));margin:15px 0}
label{display:flex;flex-wrap:wrap;align-items:center;gap:6px;color:var(--text-muted)}
select,input,textarea{padding:7px;border-radius:6px;background:var(--bg-deep);color:var(--text-main);border:1px solid var(--border);max-width:100%;min-width:0}
label select,input:not([type=checkbox]),textarea{width:100%}
.ex-msg,.warn{color:var(--text-amber)}.ok{color:var(--text-emerald)}
.ex-check{display:grid;gap:6px}.ex-check label{font-size:11px}@media(max-width:780px){aside .ex-check{grid-column:span 2;display:flex;align-items:center}aside .ex-check small{display:none}}
.ex-results{display:grid;gap:6px;max-height:195px;overflow:auto;margin-top:8px}.ex-results button{text-align:left;white-space:normal}
.ex-tool{padding:9px 0;border-bottom:1px solid var(--border)}
footer{border-top:1px solid var(--border);border-bottom:0}
.ex-diff{display:flex;flex-wrap:wrap;gap:6px 16px;max-height:85px;overflow:auto;color:var(--text-cyan);margin-bottom:8px;overflow-wrap:anywhere}
@media(max-width:780px){.ex-columns{grid-template-columns:minmax(0,1fr);grid-template-rows:160px minmax(0,1fr)}aside{display:grid;grid-template-columns:1fr 1fr;padding:6px}.ex-list{grid-column:span 2}.ex-list button{display:inline-block;width:185px}.ex-list{white-space:nowrap}.ex-summary,nav,footer{padding:6px}.ex-scroll{padding:8px}.ex-window .btn{font-size:11px;padding:4px}.ex-right{overflow:auto}.ex-scroll{min-height:135px}}
.ex-intent{display:grid;gap:4px;padding:10px 12px;margin:9px 0;border-left:3px solid #3caec6;background:#3095b010;line-height:1.45;overflow-wrap:anywhere}
.ex-intent small{opacity:.82}
</style>
