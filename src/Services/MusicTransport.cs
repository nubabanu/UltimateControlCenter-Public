using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed record MusicCommand(string Action,string SessionId="",string ExpectedId="",double Value=0);

public sealed partial class CinemaAndSystemService
{
    // One active local stream and at most one paused candidate. Each uses its own
    // process and IPC endpoint so it cannot receive commands intended for cinema.
    private sealed record AudioLaunch(string Key,string Original,string Source,string Stamp,
        string Env,AvProfile Settings,string Pipe,int Pid);
    private sealed record MusicEnd(string SessionId,string Reason);
    private static readonly SemaphoreSlim TransportGate=new(1,1);
    private static volatile LocalMusic? _currentMusic;
    private static volatile LocalMusic? _preparingMusic;
    private static volatile MusicEnd? _lastEnd;
    private static AudioLaunch? PlayingTrack(string key) =>
        _currentMusic is {Alive:true} stream && stream.Launch.Key==key?stream.Launch:null;
    private static int MusicPid(string key)=>PlayingTrack(key)?.Pid??0;
    internal static bool IsMusicPlayer(int pid) => pid>0 &&
        (_currentMusic?.Launch.Pid==pid || _preparingMusic?.Launch.Pid==pid);
    internal static bool MusicActive=>_currentMusic is {Alive:true};
    internal static bool DedicatedAudio(AvProfile p) => p.Route.Length>0 || p.AudioMs!=0 ||
        p.Layout!="auto-safe" || p.PauseOnDisconnect || !p.DownmixHeadroom;
    internal static double PlayerVolume(double percent)=>100*Math.Cbrt(Math.Clamp(percent,0,100)/100d);
    internal static bool ReachedMusicEnd(string? reason,long entry,long ended,double seconds,double duration,bool interrupted) =>
        !interrupted && reason=="eof" && entry>=0 && entry==ended && duration>0 && double.IsFinite(duration) &&
        double.IsFinite(seconds) && seconds>0 && seconds>=duration-Math.Min(.85,duration*.20);

    private sealed class LocalMusic
    {
        internal readonly string Id=Guid.NewGuid().ToString("N");
        internal readonly AudioLaunch Launch;
        internal readonly string Title,Primary,Device;
        private readonly Process _player;
        private readonly NamedPipeClientStream _events;
        private readonly TaskCompletionSource<bool> _loaded=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string> _end=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _stopping,_paused=true;
        private int _closed;
        private long _entry=-1;
        private double _duration,_seconds,_volume;
        internal bool Alive
        {
            get { try {return Volatile.Read(ref _closed)==0 && !_player.HasExited && !_end.Task.IsCompleted;}
                catch(InvalidOperationException) {return false;} }
        }
        internal Task<string> End=>_end.Task;
        internal double Seconds=>Volatile.Read(ref _seconds);
        internal bool Paused=>_paused;
        internal object Snapshot()=>new {sessionId=Id,Launch.Key,Launch.Pid,Title,Device,Launch.Settings.Dynamics,
            Launch.Settings.Layout,Launch.Settings.AudioMs,Launch.Settings.PauseOnDisconnect,
            paused=_paused,seconds=Seconds,duration=Volatile.Read(ref _duration),volume=Math.Round(Volatile.Read(ref _volume),1),
            instrumental=Launch.Source.EndsWith(".instrumental.mp3",StringComparison.OrdinalIgnoreCase),
            alternative=Launch.Original!=Launch.Source && !Launch.Source.EndsWith(".instrumental.mp3",StringComparison.OrdinalIgnoreCase)?Path.GetFileName(Launch.Source):null};

        internal LocalMusic(AudioLaunch plan,string title,AvOutput output,string primary,double volume)
        {
            Title=title;
            Device=output.Name;
            Primary=primary;
            _volume=volume;
            var p=plan.Settings;
            var info=new ProcessStartInfo(ProcessRunner.MpvExe){UseShellExecute=false,CreateNoWindow=true};
            foreach(string arg in new[]{"--no-config","--no-terminal","--idle=once","--keep-open=no","--pause",
                "--no-video","--no-ytdl","--no-resume-playback","--save-position-on-quit=no","--no-audio-display",
                "--audio-file-auto=no","--sub-auto=no","--ao=wasapi","--audio-normalize-downmix="+(p.DownmixHeadroom?"yes":"no"),
                "--audio-channels="+p.Layout,"--audio-delay="+(p.AudioMs/1000d).ToString(CultureInfo.InvariantCulture),
                "--volume="+PlayerVolume(volume).ToString("0.######",CultureInfo.InvariantCulture)})
                info.ArgumentList.Add(arg);
            if(WasapiRoute(p.Route) is {} route)info.ArgumentList.Add("--audio-device="+route);
            if(AudioFilter(p.Dynamics) is {} filter)info.ArgumentList.Add("--af-add="+filter);
            info.ArgumentList.Add(@"--input-ipc-server=\\.\pipe\"+plan.Pipe);
            _events=new NamedPipeClientStream(".",plan.Pipe,PipeDirection.InOut,PipeOptions.Asynchronous);
            _player=Process.Start(info)??throw new InvalidOperationException("mpv did not start.");
            Launch=plan with {Pid=_player.Id};
        }
        private void Observe(JsonElement e)
        {
            string? type=e.TryGetProperty("event",out var name)?name.GetString():null;
            long file=e.TryGetProperty("playlist_entry_id",out var entry) && entry.TryGetInt64(out long value)?value:-1;
            switch(type)
            {
                case "start-file":
                    if(_entry!=-1 || file<0)_end.TrySetResult("unexpected-file");
                    else _entry=file;
                    break;
                case "file-loaded":_loaded.TrySetResult(_entry>=0);break;
                case "end-file":
                    string reason=e.TryGetProperty("reason",out var r)?r.ToString():"unknown";
                    bool completed=ReachedMusicEnd(reason,_entry,file,Seconds,Volatile.Read(ref _duration),_stopping);
                    _end.TrySetResult(completed?"ended":_stopping?"stopped":reason=="eof"?"incomplete":"interrupted");
                    break;
                case "property-change":
                    if(!e.TryGetProperty("name",out var n) || !e.TryGetProperty("data",out var data))break;
                    if(n.ToString()=="pause" && data.ValueKind is JsonValueKind.True or JsonValueKind.False)_paused=data.GetBoolean();
                    if(data.ValueKind!=JsonValueKind.Number || !data.TryGetDouble(out double v) || !double.IsFinite(v))break;
                    if(n.ToString()=="time-pos")Volatile.Write(ref _seconds,v);
                    if(n.ToString()=="volume")Volatile.Write(ref _volume,100*Math.Pow(v/100,3));
                    if(n.ToString()=="duration")Volatile.Write(ref _duration,v);
                    break;
                case "shutdown":_end.TrySetResult(_stopping?"stopped":"interrupted");break;
            }
        }

        private async Task ReadEvents()
        {
            try
            {
                using var reader=new StreamReader(_events,Encoding.UTF8,false,4096,true);
                while(!_end.Task.IsCompleted && await reader.ReadLineAsync() is string line)
                {
                    using var reply=JsonDocument.Parse(line);
                    Observe(reply.RootElement);
                }
            }
            catch(Exception e) when(e is IOException or ObjectDisposedException or InvalidOperationException or JsonException){}
            finally {_loaded.TrySetResult(false);_end.TrySetResult(_stopping?"stopped":"disconnected");}
        }

        internal async Task<bool> PrepareAsync(CancellationToken ct)
        {
            await _events.ConnectAsync(3600,ct);
            if(!GetNamedPipeServerProcessId(_events.SafePipeHandle,out uint pid) || pid!=Launch.Pid)return false;
            _=ReadEvents();
            var payload=new StringBuilder();
            int id=0;
            foreach(string property in new[]{"time-pos","duration","pause","volume"})
                payload.AppendLine(JsonSerializer.Serialize(new{command=new object[]{"observe_property",++id,property}}));
            payload.AppendLine(JsonSerializer.Serialize(new{command=new[]{"loadfile",Launch.Source,"replace"},request_id=10}));
            await _events.WriteAsync(Encoding.UTF8.GetBytes(payload.ToString()),ct);
            await _events.FlushAsync(ct);
            if(!await _loaded.Task.WaitAsync(TimeSpan.FromSeconds(8),ct))return false;
            for(int i=0;i<16 && Alive;i++)
            {
                var state=await QueryMpvIpcPropertiesAsync(["path","pid","pause","current-ao","audio-device","duration"],650,Launch.Pipe);
                if(state!=null && state.GetValueOrDefault(2).ToString()==Launch.Pid.ToString(CultureInfo.InvariantCulture) &&
                    SameAbsoluteFile(state.GetValueOrDefault(1).ToString(),Launch.Source) &&
                    state.GetValueOrDefault(3).ValueKind==JsonValueKind.True && state.GetValueOrDefault(4).ToString()=="wasapi" &&
                    (Launch.Settings.Route=="" || state.GetValueOrDefault(5).ToString().Equals(WasapiRoute(Launch.Settings.Route),StringComparison.OrdinalIgnoreCase)))
                {
                    if(state.TryGetValue(6,out var duration) && duration.ValueKind==JsonValueKind.Number && duration.GetDouble()>0)
                        Volatile.Write(ref _duration,duration.GetDouble());
                    return Alive;
                }
                await Task.Delay(60,ct);
            }
            return false;
        }
        internal async Task<bool> Command(params object[] command)
        {
            if(!Alive)return false;
            var result=await SendMpvIpcCommandsAsync([command],1000,Launch.Pid,Launch.Pipe);
            return result.Ok;
        }
        internal async Task<bool> Pause(bool pause)
        {
            if(!await Command("set_property","pause",pause))return false;
            for(int i=0;i<16 && Alive && _paused!=pause;i++)await Task.Delay(25);
            return Alive && _paused==pause;
        }
        internal async Task<bool> CloseAsync()
        {
            if(Interlocked.Exchange(ref _closed,1)!=0)return true;
            _stopping=true;
            try
            {
                if(!_player.HasExited)
                {
                    // A quit may close the pipe before replying. Confirm through this process handle.
                    await SendMpvIpcCommandsAsync([["quit"]],300,Launch.Pid,Launch.Pipe);
                    try {await _player.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(850));}
                    catch(TimeoutException)
                    {
                        if(!_player.HasExited)_player.Kill();
                        await _player.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(1400));
                    }
                }
                _end.TrySetResult("stopped");
                _events.Dispose();
                _player.Dispose();
                return true;
            }
            catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
            {Volatile.Write(ref _closed,0);return false;}
        }
    }

    private static async Task WatchMusicAsync(LocalMusic stream)
    {
        if(stream.Launch.Settings.PauseOnDisconnect)
        {
            while(stream.Alive && _currentMusic==stream)
            {
                await Task.WhenAny(stream.End,Task.Delay(500));
                if(!stream.Alive || _currentMusic!=stream)break;
                if(!stream.Paused && ShouldPauseForLoss(stream.Launch.Settings,stream.Primary,Outputs()))await stream.Pause(true);
            }
        }
        string reason=await stream.End;
        await TransportGate.WaitAsync();
        try
        {
            if(_currentMusic!=stream)return;
            _lastEnd=new(stream.Id,reason);
            if(await stream.CloseAsync())_currentMusic=null;
        }
        finally {TransportGate.Release();}
    }

    private static async Task ExpirePreparedMusicAsync(LocalMusic stream)
    {
        await Task.WhenAny(stream.End,Task.Delay(TimeSpan.FromSeconds(30)));
        await TransportGate.WaitAsync();
        try {if(_preparingMusic==stream && await stream.CloseAsync())_preparingMusic=null;}
        finally {TransportGate.Release();}
    }

    internal static object MusicState(bool ok=true,string? message=null) =>
        new {ok,message,session=_currentMusic?.Snapshot(),lastEnd=_lastEnd};

    internal static bool MusicAdvanced(double before,double requested,double observed) =>
        double.IsFinite(observed) && observed>Math.Max(0,Math.Max(before,requested));

    private static async Task<string?> StartPreparedMusicAsync(LocalMusic next,string expectedId,double requested=0)
    {
        var old=_currentMusic;
        if(!next.Alive || (old?.Id??"")!=expectedId)return "The current player has changed. Select the track again.";
        var plan=next.Launch;
        var devices=Outputs();
        if (TrackStamp(plan.Original,plan.Source)!=plan.Stamp || ActiveRules(plan.Key,ScreenNow(),devices)!=plan.Settings ||
            !devices.Any(o=>o.Primary && o.Id.Equals(next.Primary,StringComparison.OrdinalIgnoreCase)) ||
            plan.Settings.Route!="" && !devices.Any(o=>o.Id.Equals(plan.Settings.Route,StringComparison.OrdinalIgnoreCase)))
            return "The recording, profile or output changed. Review the current route.";
        bool resume=old is {Alive:true,Paused:false};
        if(resume && !await old!.Pause(true))return "Could not pause the previous track.";
        double before=next.Seconds;
        bool started=await next.Pause(false);
        for(int i=0;i<26 && started && !MusicAdvanced(before,requested,next.Seconds) && next.Alive;i++)await Task.Delay(35);
        if(!started || !MusicAdvanced(before,requested,next.Seconds) || !next.Alive)
        {
            await next.CloseAsync();
            if(resume && old!.Alive)await old.Pause(false);
            return "The selected recording did not advance on this output.";
        }
        if(old!=null && !await old.CloseAsync())
        {
            await next.CloseAsync();
            if(resume && old.Alive)await old.Pause(false);
            return "The prior track could not be closed. Try Stop again.";
        }
        _preparingMusic=null;
        _currentMusic=next;
        _lastEnd=null;
        _=WatchMusicAsync(next);
        return null;
    }

    private static async Task<(string? Id,string? Error)> PrepareMusicAsync(string key,string file,AvProfile profile,
        string original,string env,string stamp,string title,double volume,bool start,CancellationToken ct)
    {
        if (!File.Exists(ProcessRunner.MpvExe))return (null,"Install mpv in Companion Tools or choose browser playback for a compatible output.");
        if(!double.IsFinite(volume) || volume<0 || volume>100)return (null,"Choose a volume between 0 and 100.");
        await TransportGate.WaitAsync(ct);
        LocalMusic? stream=null;
        try
        {
            if(start && _currentMusic!=null)return (null,"Stop the current track or use the music queue.");
            if(_preparingMusic is {} stale && !await stale.CloseAsync())return (null,"The previous preview could not be closed.");
            _preparingMusic=null;
            var devices=Outputs();
            var primary=devices.FirstOrDefault(o=>o.Primary);
            var device=profile.Route==""?primary:devices.FirstOrDefault(o=>o.Id.Equals(profile.Route,StringComparison.OrdinalIgnoreCase));
            if(primary==null || device==null || profile.Route!="" && WasapiRoute(profile.Route)==null)
                return (null,"Selected output is offline. Reconnect it or change the profile.");
            string pipe="ucc-listen-"+Guid.NewGuid().ToString("N");
            stream=new(new(key,original,file,stamp,env,profile,pipe,0),title,device,primary.Id,volume);
            _preparingMusic=stream;
            if(!await stream.PrepareAsync(ct))return (null,"mpv could not verify the recording and WASAPI output. No queued track was replaced.");
            if(start)
            {
                string? error=await StartPreparedMusicAsync(stream,"");
                if(error!=null)return (null,error);
            }
            else _=ExpirePreparedMusicAsync(stream);
            string id=stream.Id;
            stream=null;
            return (id,null);
        }
        catch(Exception ex) when(ex is IOException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {return (null,"Could not prepare the local audio player. Check mpv, the recording and the selected output.");}
        finally
        {
            if(stream!=null && await stream.CloseAsync() && _preparingMusic==stream)_preparingMusic=null;
            TransportGate.Release();
        }
    }

    internal static async Task<object> MusicControlAsync(MusicCommand command)
    {
        if(command.Action=="status")return MusicState();
        await TransportGate.WaitAsync();
        try
        {
            if(command.Action is "start" or "cancel")
            {
                if(_preparingMusic is not {} next || next.Id!=command.SessionId)return MusicState(false,"This preview has expired.");
                string? error=null;
                if(command.Action=="start")
                {
                    if(command.Value>0 && (!double.IsFinite(command.Value) || !await next.Command("seek",command.Value,"absolute+exact")))
                        error="The new recording could not resume at the same position.";
                    else error=await StartPreparedMusicAsync(next,command.ExpectedId,command.Value);
                }
                if(command.Action=="cancel" || error!=null)
                {
                    if(!await next.CloseAsync())return MusicState(false,"Could not close the prepared track.");
                    _preparingMusic=null;
                }
                return MusicState(error==null,error);
            }
            if(_currentMusic is not {} current || current.Id!=command.SessionId)
                return MusicState(false,"This playback session has ended. The current track was left alone.");
            if(command.Action=="stop")
            {
                if(!await current.CloseAsync())return MusicState(false,"Stop could not be confirmed.");
                _lastEnd=new(current.Id,"stopped");
                _currentMusic=null;
                return MusicState();
            }
            if(command.Action is "play" or "toggle" && current.Paused &&
                ShouldPauseForLoss(current.Launch.Settings,current.Primary,Outputs()))return MusicState(false,"Reconnect the selected output first.");
            bool success=command.Action switch
            {
                "play"=>await current.Pause(false),
                "pause"=>await current.Pause(true),
                "toggle"=>await current.Pause(!current.Paused),
                "seek" when command.Value>=0 && double.IsFinite(command.Value)=>await current.Command("seek",command.Value,"absolute+exact"),
                "volume" when command.Value is >=0 and <=100=>await current.Command("set_property","volume",PlayerVolume(command.Value)),
                _=>false
            };
            return MusicState(success,success?null:"The player did not confirm the command.");
        }
        finally {TransportGate.Release();}
    }

    internal static async Task CloseLocalMusicAsync()
    {
        await TransportGate.WaitAsync();
        try
        {
            if(_preparingMusic is {} pending && await pending.CloseAsync())_preparingMusic=null;
            if(_currentMusic is {} stream && await stream.CloseAsync())_currentMusic=null;
        }
        finally {TransportGate.Release();}
    }
}
