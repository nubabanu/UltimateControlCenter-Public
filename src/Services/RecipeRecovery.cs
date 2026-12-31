using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed partial class AutoOptimizerAndNotificationsService
{
    private readonly string _runId=Guid.NewGuid().ToString("N");
    private readonly SemaphoreSlim _restoreExecGate=new(1,1);
    private string CurrentPlayer()=>_cinema.LoadCinemaUserState().CinemaPlayer=="mpchc" ?
        UniversalPlatformResolver.ResolveToolExe("mpc-hc") : ProcessRunner.MpvExe;
    private string MachineKey()=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{Environment.MachineName}|{_hwTv.RecipeGpuName()}|{ProcessRunner.GameToolsDir}")));

    private AutoTuneRestorePersistenceState LoadSessionRestoreStateLocked()
    {
        if(_restoreState!=null)return _restoreState;
        var raw=AtomicJsonStore.ReadTextOrRecoverPrev(_sessionRestorePath);
        var state=raw==null && !File.Exists(_sessionRestorePath)?new AutoTuneRestorePersistenceState():
            JsonSerializer.Deserialize<AutoTuneRestorePersistenceState>(raw??"",JsonSerializerOptions.Web)
                ?? throw new InvalidDataException("Cannot read the recovery record. Restore it from backup.");
        if(state.OwnershipVersion!=11)state.AutoRestoreOnExit=false;
        if(state.Pending is {} prior)
        {
            prior.Review=true;
            prior.Note=prior.ProfileKey==""?"Older record without verified changes. Inspect Undo before dismissing.":
                "A previous session ended unexpectedly. Check the original and applied values before restoring.";
        }
        return _restoreState=state;
    }

    private void SaveSessionRestoreStateLocked()
    {
        if(_restoreState==null)return;
        try {AtomicJsonStore.WriteJson(_sessionRestorePath,_restoreState);}
        catch {_restoreState=null;throw;}
    }

    private sealed class TrackedRecipe(bool blocked,Action? complete=null) : IDisposable
    {
        internal bool Blocked=>blocked;
        public void Dispose()=>complete?.Invoke();
    }

    private TrackedRecipe StartTrackedRecipe(string domain,string id,string title,string player,string display,string gpu)
    {
        if(PcProfileManager.LocalOnly)return new(false);
        lock(_restoreLock)
        {
            var state=LoadSessionRestoreStateLocked();
            if(state.Pending!=null)return new(true);
            if(!state.AutoRestoreOnExit)return new(false);
            var prior=CinemaAndSystemService.ScreenNow();
            var snapshot=new AutoTunePreSessionSnapshot
            {
                Domain=domain,ItemId=id,Title=title,StartedBy=_runId,ProfileKey=MachineKey(),
                PriorDisplayMode=NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode,
                BeforeScreen=prior.Identity,PriorGpuProfile=_hwTv.GetCurrentGpuProfile(),
                ExpectedPlayer=Path.IsPathFullyQualified(player)?Path.GetFullPath(player):"",
                Review=true,Note="Waiting for the recipe to finish."
            };
            state.Pending=snapshot;
            SaveSessionRestoreStateLocked();
            return new(false,()=>
            {
                lock(_restoreLock)
                {
                    if(state.Pending!=snapshot || state!=_restoreState)return;
                    string target=display switch
                    {
                        "CouchTv800NitFilmmaker" or "CouchTv4K120Hgig"=>"TV",
                        "Desk1300NitFp16" or "Desk4K240"=>"Desk",
                        _=>""
                    };
                    if(target!="" && snapshot.PriorDisplayMode is "Desk" or "TV" && target!=snapshot.PriorDisplayMode &&
                       NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode==target)
                        snapshot.ExpectedScreen=CinemaAndSystemService.ScreenNow().Identity;
                    if(gpu is "Stock" or "Quiet" or "Tuned" && gpu!=snapshot.PriorGpuProfile && gpu==_hwTv.GetCurrentGpuProfile())
                        snapshot.ExpectedGpu=gpu;
                    if(snapshot.ExpectedGpu=="" && snapshot.ExpectedScreen=="")state.Pending=null;
                    snapshot.Review=snapshot.ExpectedPlayer=="";
                    snapshot.Note=snapshot.HasSeenProcessAlive?"Tracking the confirmed process.":snapshot.Review?"A precise executable was unavailable. Review manually.":"Waiting for the exact player or game.";
                    SaveSessionRestoreStateLocked();
                }
            });
        }
    }

    public object GetSessionRestoreStatus()
    {
        lock(_restoreLock)
        {
            var state=LoadSessionRestoreStateLocked();
            var p=state.Pending;
            return new {ok=true,state.AutoRestoreOnExit,hasPendingSession=p!=null,
                pending=p==null?null:new {p.Id,p.Title,p.Domain,p.LaunchedUtc,p.Note,p.Review,
                    p.PriorGpuProfile,p.PriorDisplayMode,p.ExpectedGpu,p.BeforeScreen,p.ExpectedScreen,
                    recoverable=p.ProfileKey!="" && (p.ExpectedScreen!="" || p.ExpectedGpu!="")},
                state.LastRestoredSummary,state.LastRestoredIso};
        }
    }

    internal static bool MayRestoreField(string desired,string applied,string current) =>
        !string.IsNullOrEmpty(desired) && !string.IsNullOrEmpty(applied) && desired!=applied && current==applied;
    internal static bool OwnsSession(AutoTunePreSessionSnapshot? p,string runId) =>
        p is {Review:false} && !string.IsNullOrEmpty(runId) && p.StartedBy==runId && !string.IsNullOrWhiteSpace(p.ExpectedPlayer);

    public async Task<object> ControlSessionRestoreAsync(bool? autoRestoreOnExit,bool restoreNow,bool clearPending,string? expectedId=null)
    {
        await _restoreExecGate.WaitAsync();
        try
        {
            AutoTunePreSessionSnapshot? p;
            lock(_restoreLock)
            {
                var state=LoadSessionRestoreStateLocked();
                p=state.Pending;
                if((restoreNow || clearPending) && (p==null || expectedId!=p.Id || restoreNow && clearPending))
                    return new {ok=false,message="Recovery changed. Refresh the preview.",state=GetSessionRestoreStatus()};
                if(autoRestoreOnExit.HasValue)
                {
                    state.AutoRestoreOnExit=autoRestoreOnExit.Value;
                    state.OwnershipVersion=11;
                }
                if(clearPending)state.Pending=null;
                SaveSessionRestoreStateLocked();
            }
            if(restoreNow && p!=null)return await RestoreRecipeAsync(p,true);
            return new {ok=true,state=GetSessionRestoreStatus(),message=clearPending?"Kept current settings.":"Updated session recovery."};
        }
        finally {_restoreExecGate.Release();}
    }

    private async Task<object> RestoreRecipeAsync(AutoTunePreSessionSnapshot p,bool manual)
    {
        var notes=new List<string>();
        bool eligible=!PcProfileManager.LocalOnly && p.ProfileKey!="" && p.ProfileKey==MachineKey() &&
            (manual || OwnsSession(p,_runId)) && GameSessionOptimizer.DisplayEligible(CinemaAndSystemService.ScreenNow(),true);
        if(!eligible)notes.Add("Hardware, driver or session cannot be confirmed.");
        if(eligible && p.ExpectedGpu!="")
        {
            string live=_hwTv.GetCurrentGpuProfile();
            if(live==p.PriorGpuProfile){p.ExpectedGpu="";notes.Add("GPU preset already restored.");}
            else if(!MayRestoreField(p.PriorGpuProfile,p.ExpectedGpu,live) || p.PriorGpuProfile is not ("Quiet" or "Stock" or "Tuned") ||
                p.PriorGpuProfile=="Tuned" && (!manual || AiAssistantService.IsDenseLlmPowerGuardActive) ||
                p.PriorGpuProfile!="Tuned" && NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic)
                notes.Add("GPU preset changed or requires manual review.");
            else
            {
                try
                {
                    var r=await _hwTv.SetGpuProfileAsync(p.PriorGpuProfile,fromAutomation:true,captureUndo:false);
                    if(r.Ok && _hwTv.GetCurrentGpuProfile()==p.PriorGpuProfile)
                    {p.ExpectedGpu="";notes.Add("UCC GPU preset restored.");}
                    else notes.Add("GPU preset readback failed.");
                }
                catch {notes.Add("GPU preset restoration failed.");}
            }
        }
        if(eligible && p.ExpectedScreen!="")
        {
            string live=CinemaAndSystemService.ScreenNow().Identity;
            if(live==p.BeforeScreen){p.ExpectedScreen="";notes.Add("Display already restored.");}
            else if(!MayRestoreField(p.BeforeScreen,p.ExpectedScreen,live) || p.PriorDisplayMode is not ("TV" or "Desk") || _hdrGuard==null)
                notes.Add("Display changed. Your current layout was kept.");
            else
            {
                try
                {
                    await NativeDisplaySwitchHelper.ToggleOrSwitchAsync(p.PriorDisplayMode,false,_runner,_audio,_hdrGuard,sessionOnly:true);
                    if(CinemaAndSystemService.ScreenNow().Identity==p.BeforeScreen)
                    {p.ExpectedScreen="";notes.Add("Display restored.");}
                    else notes.Add("Check Displays. Restoring the previous mode was not confirmed.");
                }
                catch {notes.Add("Display restoration failed.");}
            }
        }
        bool done=eligible && p.ExpectedGpu=="" && p.ExpectedScreen=="";
        string text=string.Join(" ",notes);
        lock(_restoreLock)
        {
            var st=LoadSessionRestoreStateLocked();
            if(st.Pending==p)
            {
                p.Review=true;
                p.Note=text;
                if(done)st.Pending=null;
                st.LastRestoredSummary=text;
                st.LastRestoredIso=DateTime.UtcNow.ToString("O");
                SaveSessionRestoreStateLocked();
            }
        }
        _runner.Log("Recipe recovery",text,"",!done);
        return new {ok=done,message=text,state=GetSessionRestoreStatus()};
    }

    private GameImage? _recipeAudioOwner;

    private void ConfirmRecipeProcess(GameImage image, string gameId, bool sharedAudio)
    {
        lock (_restoreLock)
        {
            if (sharedAudio)
            {
                _recipeAudioOwner = image;
                NativeAutomationWatchersService.IsAutoTuneGameSessionActiveStatic = true;
            }
            var p = LoadSessionRestoreStateLocked().Pending;
            if (p == null || p.Domain != "game" || p.ItemId != gameId || p.StartedBy != _runId || p.ExpectedPlayer.Length == 0
                || !CinemaAndSystemService.SameAbsoluteFile(image.Path,p.ExpectedPlayer)
                || image.StartedUtc < p.LaunchedUtc) return;
            p.HasSeenProcessAlive = true;
            p.PlayerPid = image.Pid;
            p.PlayerStart = image.StartedUtc.Ticks;
            p.FirstObservedExitUtc = null;
            SaveSessionRestoreStateLocked();
        }
    }

    private static bool ObserveExactProcess(AutoTunePreSessionSnapshot p)
    {
        if(p.HasSeenProcessAlive)
        {
            try
            {
                using var process=Process.GetProcessById(p.PlayerPid);
                return process.StartTime.ToUniversalTime().Ticks==p.PlayerStart && !process.HasExited;
            }
            catch(ArgumentException){return false;}
        }
        if(!Path.IsPathFullyQualified(p.ExpectedPlayer))return false;
        foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(p.ExpectedPlayer)))
        {
            using(process)
            try
            {
                var created=process.StartTime.ToUniversalTime();
                if(created<p.LaunchedUtc || !CinemaAndSystemService.SameAbsoluteFile(process.MainModule?.FileName,p.ExpectedPlayer))continue;
                p.PlayerPid=process.Id;
                p.PlayerStart=created.Ticks;
                return true;
            }
            catch { }
        }
        return false;
    }

    public void StartSessionRestoreMonitor(bool skipInIsolatedTest=false)
    {
        if(_restoreMonitorStarted || skipInIsolatedTest || PcProfileManager.LocalOnly)return;
        _restoreMonitorStarted=true;
        _restoreCts=new CancellationTokenSource();
        var ct=_restoreCts.Token;
        _=Task.Run(async ()=>
        {
            while(!ct.IsCancellationRequested)
            {
                try {await Task.Delay(2500,ct);await _restoreExecGate.WaitAsync(ct);}
                catch(OperationCanceledException){break;}
                try
                {
                    AutoTunePreSessionSnapshot? p;
                    lock(_restoreLock)
                    {
                        var state=LoadSessionRestoreStateLocked();
                        p=state.Pending;
                        if (_recipeAudioOwner is {} owner && GameStart.Find(owner.Path,default,owner.Pid,owner.StartedUtc)==null)
                            _recipeAudioOwner=null;
                        NativeAutomationWatchersService.IsAutoTuneGameSessionActiveStatic=_recipeAudioOwner!=null;
                        if(!state.AutoRestoreOnExit || p==null || !OwnsSession(p,_runId))continue;
                        if(ObserveExactProcess(p))
                        {
                            NativeAutomationWatchersService.IsAutoTuneGameSessionActiveStatic=p.Domain=="game";
                            p.FirstObservedExitUtc=null;
                            if(!p.HasSeenProcessAlive){p.HasSeenProcessAlive=true;p.Note="Tracking the confirmed process.";SaveSessionRestoreStateLocked();}
                            continue;
                        }
                        if(!p.HasSeenProcessAlive)
                        {
                            if(DateTime.UtcNow-p.LaunchedUtc>TimeSpan.FromSeconds(150))
                            {p.Review=true;p.Note="Launch not confirmed. Review recovery.";SaveSessionRestoreStateLocked();}
                            continue;
                        }
                        p.FirstObservedExitUtc??=DateTime.UtcNow;
                        if(DateTime.UtcNow-p.FirstObservedExitUtc.Value<TimeSpan.FromSeconds(5))continue;
                    }
                    await RestoreRecipeAsync(p,false);
                }
                catch(Exception ex){_runner.Log("Recipe recovery","Review the previous session.",ex.GetType().Name,true);}
                finally {_restoreExecGate.Release();}
            }
        },ct);
    }
}
