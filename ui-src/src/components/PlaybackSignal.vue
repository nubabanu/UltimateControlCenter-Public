<script setup>
import {computed} from 'vue';
import {translatePhrase as tr} from '../composables/useI18n';
const props=defineProps({player:{type:Object,required:true},reference:{type:Object,default:null}});
const fmt=(n,d=0)=>Number.isFinite(n)?n.toLocaleString(undefined,{maximumFractionDigits:d}):'—';
const dropped=computed(()=>{
  const p=props.player,r=props.reference;
  if(!r?.session||p.session!==r.session||p.pid!==r.pid||
    ![p.outputDrops,p.decoderDrops,r.outputDrops,r.decoderDrops].every(Number.isFinite)||
    p.outputDrops<r.outputDrops||p.decoderDrops<r.decoderDrops)return null;
  return {output:p.outputDrops-r.outputDrops,decoder:p.decoderDrops-r.decoderDrops};
});
</script>

<template>
  <div class="playback-signal">
    <strong>mpv · {{tr(player.paused?'Paused':'Video open')}} · {{fmt(player.width)}} × {{fmt(player.height)}} · {{fmt(player.sourceFps,3)}} FPS / {{fmt(player.displayHz,2)}} Hz</strong>
    <div>{{tr('Renderer')}} {{player.videoOutput}} {{player.graphicsApi||''}} {{player.softwareRenderer===true?tr('· WARP requested'):''}}
      · {{tr('Decode')}} {{player.decoder==='no'?tr('Software'):player.decoder||'—'}}
      · {{tr('External shaders configured')}} {{fmt(player.shaderCount)}}</div>
    <div>{{tr('Source')}} {{player.sourcePrimaries||'—'}} / {{player.sourceGamma||'—'}} → {{tr('Render target')}} {{player.targetPrimaries||'—'}} / {{player.targetGamma||'—'}}</div>
    <div>{{player.audioOutput||'—'}} · {{fmt(player.sourceChannels)}} {{tr('channels')}} @ {{fmt(player.sourceRate)}} Hz → {{fmt(player.outputChannels)}} {{tr('channels')}} @ {{fmt(player.outputRate)}} Hz</div>
    <div>{{tr('Output drops')}} {{fmt(player.outputDrops)}} <strong v-if="dropped!==null">(+{{fmt(dropped.output)}} {{tr('since baseline')}})</strong>
      · {{tr('Decoder drops')}} {{fmt(player.decoderDrops)}} <strong v-if="dropped">(+{{fmt(dropped.decoder)}} {{tr('since baseline')}})</strong> · {{tr('A/V offset')}} {{fmt(player.syncMs,2)}} ms
      · {{tr('Subtitle delay')}} {{fmt(player.subtitleOffsetMs)}} ms</div>
    <small v-if="player.softwareRenderer===true">{{tr('CPU compatibility mode can raise CPU usage. Review Presentation in Experience for this title, display or library after a graphics incident.')}}</small>
    <small>{{tr('Compare drop counts during uninterrupted playback. Seeking can affect them. Output and delay readings cannot verify the panel image or the subtitle match.')}}</small>
    <small v-if="dropped&&(dropped.output>0||dropped.decoder>0)" class="playback-warn">{{tr('New frame drops recorded. Check CPU use, other captures and decoder drops, then compare the same scene.')}}</small>
  </div>
</template>

<style scoped>
.playback-signal{display:grid;gap:3px;background:var(--surface-subtle);border:1px solid var(--border-subtle);border-left:3px solid #53cbbd;border-radius:6px;padding:10px 12px;line-height:1.55;overflow-wrap:anywhere;font-size:12px;font-variant-numeric:tabular-nums}
.playback-signal small{font-size:11.5px;color:var(--text-muted)}.playback-signal .playback-warn{color:#e6984a}
</style>
