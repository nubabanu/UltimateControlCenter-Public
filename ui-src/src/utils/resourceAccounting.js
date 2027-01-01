// The adapter total is the physical reading. Windows may attribute a shared
// resource to multiple processes. Never use summed PID allocations as the total.
export const finite=Number.isFinite;
export const mib=x=>finite(x)?x/1048576:null;
export const gib=x=>finite(x)?x/1073741824:null;
export const pct=(part,whole)=>finite(part)&&finite(whole)&&whole>0?100*part/whole:null;
export function sumKnown(items){
  let found=false, result=0;
  for(const n of items)if(finite(n)){found=true;result+=n;}
  return found?result:null;
}
export function gpuDevice(snapshot,choice){
  const cards=snapshot?.gpu?.adapters||[];
  if(choice)return cards.find(c=>c.device===choice)||null;
  const size=card=>finite(card?.dedicatedMb)?card.dedicatedMb:-1;
  return cards.reduce((a,b)=>a==null||size(b)>size(a)?b:a,null);
}
// Both readers use the same Windows FILETIME. Date.parse drops the final
// four digits of submillisecond precision, so retain them for identity checks.
function sameBirth(a,b) {
  if(typeof a!=='string'||typeof b!=='string')return false;
  const stamp=Date.parse(a);
  if(!finite(stamp)||stamp!==Date.parse(b))return false;
  const tail=t=>(t.match(/\.(\d{1,7})(?:Z|[+-]\d\d:\d\d)$/i)?.[1]||'').padEnd(7,'0').slice(3);
  return tail(a)===tail(b);
}
export function processRows(snapshot,device,grouped){
  const g=snapshot?.gpu||{};
  const memory=snapshot?.processes?.processes||[];
  const byPid=new Map(memory.map(p=>[p.pid,p]));
  const rows=new Map();
  function add(p,v){
    const name=p?.name||'Unattributed';
    const pid=p?.pid??v?.pid;
    const token=p?.startedUtc||v?.startedUtc||'';
    const key=(p?'known:':'unknown:')+(grouped?name.toLowerCase():[pid,name,token].join('|'));
    const old=rows.get(key);
    const used=old||{key,name,pids:[],startedUtc:token,cpu:null,ram:null,working:null,commit:null,vram:null,shared:null,gpu:null,engine:'',unknown:!p};
    used.pids.push(pid);
    for(const [k,n] of [['cpu',p?.cpuPct],['ram',mib(p?.privateResidentBytes)],['working',mib(p?.workingSetBytes)],
      ['commit',mib(p?.privateCommitBytes)],['vram',v?.dedicatedMb],['shared',v?.sharedMb]]){
      if(finite(n))used[k]=(used[k]??0)+n;
    }
    // A group shows the busiest single process engine, not a sum of unrelated engines.
    if(finite(v?.busyPct)&&v.busyPct>(used.gpu??-1)){used.gpu=v.busyPct;used.engine=v.engine;}
    rows.set(key,used);
  }
  for(const v of (g.processes||[])){
    if(!device||v.device!==device)continue;
    const p=byPid.get(v.pid);
    if(!p||!sameBirth(p.startedUtc,v.startedUtc)||!finite(Date.parse(g.capturedUtc))
        ||Date.parse(p.startedUtc)>Date.parse(g.capturedUtc)){
      add(null,v);continue;
    }
    add(p,v);byPid.delete(v.pid);
  }
  for(const p of byPid.values())add(p,null);
  return [...rows.values()];
}
export function historyPath(values,top){
  if(!finite(top)||top<=0||values.length===0)return '';
  let line='',up=false;
  for(let i=0;i<values.length;i++){
    const n=values[i];
    if(!finite(n)){up=false;continue;}
    const x=(values.length===1?100:i*100/(values.length-1)).toFixed(2);
    const y=(33-31*Math.min(1,Math.max(0,n/top))).toFixed(2);
    line+=(up?'L':'M')+x+' '+y;
    if(!up)line+='l0.01 0';
    up=true;
  }
  return line;
}
export function compareRows(a,b,k,desc){
  if(!finite(a[k])&&!finite(b[k]))return a.name.localeCompare(b.name);
  if(!finite(a[k]))return 1;
  if(!finite(b[k]))return -1;
  return (desc?b[k]-a[k]:a[k]-b[k])||a.name.localeCompare(b.name);
}

// An mpv player can outlive a file, and a seek can reset counters. Only quote
// a delta while successive observations cover the same continuous timeline.
export function continuousPlayback(previous,current,intervalMs){
  if(!previous?.session||previous.session!==current?.session||current.pid!==previous.pid||
    previous.paused||current.paused||previous.seeking||current.seeking||
    !finite(previous.speed)||previous.speed<=0||current.speed!==previous.speed)return false;
  const elapsed=current.sampleTick-previous.sampleTick;
  const played=current.position-previous.position;
  if(!finite(elapsed)||elapsed<=0||elapsed>intervalMs*2.5||!finite(played)||played<=0||
    Math.abs(played-elapsed*current.speed/1000)>0.75)return false;
  return ['outputDrops','decoderDrops'].every(key=>finite(previous[key])&&finite(current[key])&&current[key]>=previous[key]);
}
