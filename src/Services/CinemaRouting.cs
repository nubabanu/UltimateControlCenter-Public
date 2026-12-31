using System.Diagnostics;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed partial class CinemaAndSystemService
{
    internal sealed record SceneOutputs(AvOutput? Headphones,AvOutput? SecondHeadphones,AvOutput? Speakers,AvOutput? Tv);
    internal static SceneOutputs MatchSceneOutputs(CinemaDevices roles,IEnumerable<AvOutput> devices,bool owner,string? tvName,string? deskName=null)
    {
        var all=devices.Where(o=>o.Id.Length>0 && WasapiRoute(o.Id)!=null).ToArray();
        static bool Has(AvOutput o,params string[] tokens) => tokens.Any(t=>!string.IsNullOrWhiteSpace(t) &&
            o.Name.Contains(t,StringComparison.OrdinalIgnoreCase));
        bool Tv(AvOutput o) => !(deskName?.Trim().Length>=3 && Has(o,deskName.Trim())) &&
            (Has(o," TV "," TV (","Fernseher") || o.Name.StartsWith("TV ",StringComparison.OrdinalIgnoreCase) ||
             o.Name.EndsWith(" TV",StringComparison.OrdinalIgnoreCase) || tvName?.Trim().Length>=3 && Has(o,tvName.Trim()));
        static bool Jack(AvOutput o)=>Has(o,"Lautsprecher (Realtek","Speakers (Realtek");
        static bool Front(AvOutput o)=>Has(o,"Kopfhörer (Realtek","Headphones (Realtek","2nd output");
        bool Headset(AvOutput o)=>!Tv(o) && !(owner && Front(o)) &&
            Has(o,"Headset","Headphones","Kopfhörer","Earbuds","AirPods","Kulaklık");
        bool Speaker(AvOutput o)=>!Tv(o) && !(owner && Jack(o)) &&
            (Has(o,"Speakers","Lautsprecher","Hoparlör") || owner && Front(o));
        AvOutput? Match(string? id,Func<AvOutput,bool> classifier)
        {
            var possible=all.Where(o=>!string.IsNullOrWhiteSpace(id)?o.Id.Equals(id,StringComparison.OrdinalIgnoreCase):
                !NativeAudioRouterService.IsAnyVirtualDeviceName(o.Name) && !Has(o,"Virtual","Remote Audio") && classifier(o)).Take(2).ToArray();
            return possible.Length==1?possible[0]:null;
        }
        var first=Match(roles.Headphones,o=>(owner?Jack(o):Headset(o)) &&
            !o.Id.Equals(roles.SecondHeadphones,StringComparison.OrdinalIgnoreCase));
        var second=Match(roles.SecondHeadphones,o=>Headset(o) && o.Id!=first?.Id);
        return new(first,second,Match(roles.Speakers,Speaker),Match(roles.Tv,Tv));
    }

    internal static (AvOutput? Source,AvOutput? Mirror,string? Error) ScenePlan(string scene,SceneOutputs outputs,bool waitForTv=false)
    {
        (AvOutput? source,AvOutput? target)=scene switch
        {
            "CoupleCouchTv"=>(outputs.Headphones,outputs.SecondHeadphones),
            "TvPlusSpeakersCinema"=>(outputs.Tv,outputs.Speakers),
            "TvSpeakersCinema"=>(outputs.Tv,(AvOutput?)null),
            _=>throw new ArgumentOutOfRangeException(nameof(scene))
        };
        bool headphones=scene=="CoupleCouchTv";
        if(source==null && (headphones || !waitForTv) || target==null && scene!="TvSpeakersCinema" ||
            source!=null && target!=null && source.Id.Equals(target.Id,StringComparison.OrdinalIgnoreCase))
        {
            string need=headphones?"two distinct headphones":scene=="TvPlusSpeakersCinema"?"a TV and separate room speakers":"a TV audio device";
            return (null,null,$"Connect or assign {need} in Movies → Playback preferences. Check that the selected devices are online.");
        }
        if((source?.Muted??false) || (target?.Muted??false))
            return (null,null,"One of the selected devices is muted or at zero volume. Adjust it in Audio & Mic first.");
        return (source,target,null);
    }

    // Only the two explicit multi-output scenes mirror an endpoint. A session
    // owns its own group and never stops another group or unmutes a device.
    private sealed class MovieScene(CinemaAndSystemService cinema,string name,CinemaDevices roles) : IAsyncDisposable
    {
        private static readonly SemaphoreSlim Gate=new(1,1);
        private AvOutput? _source,_mirror;
        private bool _locked,_restoreDesk,_launched;
        private string? _tvIdentity;
        private NativeAudioRouterService Router=>cinema._playbackAudio!.MovieRouter;
        public string Device=>_source!.Id;
        public bool Mirrored=>_mirror!=null;
        public string Summary=>_source!.Name+(_mirror==null?"":" + "+_mirror.Name+" · Windows mix");
        public AvProfile Override(AvProfile saved)=>saved with {Route=Device,PauseOnDisconnect=true,Follow=false};
        private SceneOutputs Detect()=>MatchSceneOutputs(roles,Outputs(),UserCustomizationAndRulesService.DetectIsOwnerRigFast(),
            PcProfileManager.Current.CouchTvDisplayMatch,PcProfileManager.Current.DeskDisplayMatch);

        internal async Task<string?> PrepareAsync(bool mirrorConfirmed)
        {
            if(PcProfileManager.LocalOnly || cinema._playbackAudio==null || cinema._playbackHdr==null)
                return "Use the desktop app for display and audio switching.";
            if(name!="TvSpeakersCinema" && !mirrorConfirmed)
                return "Confirm mirroring of the whole Windows output in Movies.";
            if(!(_locked=await Gate.WaitAsync(0)))return "Another TV scene is starting.";
            if(Router.HasMirror)return "A mirror is already running. Review it in Audio & Mic first.";
            if(await QueryMpvIpcPropertiesAsync(["pid"],130)!=null)
                return "An existing UCC player is open. Close it before starting a TV scene.";
            if(!GameSessionOptimizer.DisplayEligible(ScreenNow(),true))return "Check the Windows display driver before switching to TV.";
            var before=NativeDisplaySwitchHelper.GetActiveDisplayInfo();
            bool wasTv=before.Mode=="TV";
            if(!wasTv && before.Mode!="Desk")return "Choose the TV in Displays first to keep your multi-screen setup intact.";
            var preflight=ScenePlan(name,Detect(),!wasTv);
            if(preflight.Error!=null)return preflight.Error;
            if(!wasTv)
            {
                _restoreDesk=true;
                var result=JsonSerializer.SerializeToElement(await NativeDisplaySwitchHelper.ToggleOrSwitchAsync(
                    "TV",false,cinema._runner,cinema._playbackAudio,cinema._playbackHdr,sessionOnly:true));
                if(!result.TryGetProperty("ok",out var ok) || ok.ValueKind!=JsonValueKind.True)
                    return result.TryGetProperty("message",out var issue)?issue.GetString()??"TV switch failed.":"TV switch failed.";
            }
            var tv=ScreenNow();
            if(!tv.Mode.StartsWith("TV",StringComparison.Ordinal) || !GameSessionOptimizer.DisplayEligible(tv,true))
                return "Windows did not confirm a working TV screen. Check Displays before retrying.";
            _tvIdentity=tv.Identity;
            for(int i=0;;i++)
            {
                var ready=ScenePlan(name,Detect());
                if(ready.Error==null)
                {
                    (_source,_mirror)=(ready.Source,ready.Mirror);
                    return null;
                }
                if(wasTv || i>=15)return ready.Error;
                await Task.Delay(300);
            }
        }

        public async Task<string?> ConfirmAsync(Process player,string path)
        {
            string? problem;
            try { problem=await ConfirmCoreAsync(player,path); }
            catch(Exception ex){problem="Playback verification failed. "+ex.Message;}
            if(_launched || player.HasExited)return problem;
            EndMirror();
            try
            {
                var quit=await SendMpvIpcCommandsAsync([["quit"]],700,player.Id);
                using var timeout=new CancellationTokenSource(quit.Ok?3000:1000);
                await player.WaitForExitAsync(timeout.Token);
            }
            catch(Exception ex){cinema._runner.Log("Cinema","Player shutdown could not be confirmed.",ex.Message,true);}
            if(player.HasExited)return problem;
            _restoreDesk=false;
            return problem+" Playback may still be running. Close mpv and restore the display manually.";
        }

        private async Task<string?> ConfirmCoreAsync(Process player,string path)
        {
            // The one-launch player is paused until its file and exact WASAPI device agree.
            {
                var timeout=Stopwatch.StartNew();
                while(timeout.ElapsedMilliseconds<18000 && !player.HasExited)
                {
                    var current=await QueryMpvIpcPropertiesAsync(["path","pid","audio-device","pause","time-pos"],650);
                    if(current!=null && current.TryGetValue(1,out var playing) && playing.ValueKind==JsonValueKind.String &&
                       path.Equals(playing.GetString(),StringComparison.OrdinalIgnoreCase) &&
                       current.TryGetValue(2,out var pid) && pid.ValueKind==JsonValueKind.Number && pid.GetInt32()==player.Id &&
                       current.TryGetValue(4,out var paused) && paused.ValueKind==JsonValueKind.True &&
                       current.TryGetValue(5,out var pos) && pos.ValueKind==JsonValueKind.Number)
                    {
                        if(!current.TryGetValue(3,out var device) || !string.Equals(device.ToString(),WasapiRoute(Device),StringComparison.OrdinalIgnoreCase))
                            return "mpv did not select the requested output.";
                        if(ScreenNow().Identity!=_tvIdentity)return "The TV display changed during launch.";
                        var plan=ScenePlan(name,Detect());
                        if(plan.Error!=null || plan.Source?.Id!=Device || plan.Mirror?.Id!=_mirror?.Id || Router.HasMirror)
                            return plan.Error??"Audio outputs changed during launch.";
                        if(_mirror!=null)
                        {
                            var group=Router.StartOutputGroup(Device,[new(){DeviceId=_mirror.Id,GainPct=100,DownmixHeadroom=true}],
                                pauseOnNucleus:false,syncVolumeWithSource:false,movieOwner:this);
                            if(!group.Ok)return group.Message;
                        }
                        var start=await SendMpvIpcCommandsAsync([["set_property","pause",false]],1000,player.Id);
                        if(!start.Ok)return "mpv could not confirm playback.";
                        for(int i=0;i<18 && !player.HasExited;i++)
                        {
                            await Task.Delay(200);
                            var outputs=Outputs(new HashSet<int>{player.Id});
                            if(!outputs.Any(o=>o.Id==Device && o.InUse && !o.Muted))continue;
                            if(_mirror!=null)
                            {
                                Router.MoviePlayback(this,true);
                                if(!MirrorActive(outputs,true))continue;
                            }
                            if(player.HasExited || ScreenNow().Identity!=_tvIdentity)
                                return "The player closed or the TV changed during audio setup.";
                            _launched=true;
                            return null;
                        }
                        return "Couldn't confirm a live Windows audio session on the chosen output.";
                    }
                    await Task.Delay(180);
                }
                return "mpv did not confirm the requested film and output in time.";
            }
        }
        internal void Forward(bool playing)
        {
            if(_mirror!=null)Router.MoviePlayback(this,playing);
        }

        internal bool MirrorActive(List<AvOutput> outputs,bool needFrames=false)=>_mirror==null ||
            outputs.Any(o=>o.Id==_mirror.Id && !o.Muted) && Router.IsMovieMirror(this,_mirror.Id,needFrames);
        internal void EndMirror()
        {
            if(_mirror!=null)Router.StopOutputGroup(silent:true,movieOwner:this);
        }

        public async ValueTask DisposeAsync()
        {
            if(!_locked)return;
            try
            {
                if(_launched)return;
                EndMirror();
                if(_restoreDesk && NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode=="TV" &&
                    (_tvIdentity==null || ScreenNow().Identity==_tvIdentity))
                {
                    await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("Desk",false,cinema._runner,
                        cinema._playbackAudio!,cinema._playbackHdr!,sessionOnly:true);
                    if(NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode!="Desk")
                        cinema._runner.Log("Cinema","Failed to restore Desk. Check Displays.","",true);
                }
            }
            catch(Exception ex){cinema._runner.Log("Cinema","Check your display and audio outputs.",ex.Message,true);}
            finally {Gate.Release();}
        }
    }
}
