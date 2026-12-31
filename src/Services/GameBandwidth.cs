using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed record BandwidthCaps(long Download,long Upload)
{
    internal static bool Allowed(long value)=>value is >=0 and <=2147482624 && value%1024==0;
    internal bool Valid=>Allowed(Download) && Allowed(Upload);
    public BandwidthCaps DuringGame(BandwidthCaps limit)
    {
        if(!Valid || !limit.Valid)throw new InvalidDataException("Choose whole KiB/s between 0 and 2097151.");
        static long Lower(long old,long next)=>next==0?old:old==0?next:Math.Min(old,next);
        return new(Lower(Download,limit.Download),Lower(Upload,limit.Upload));
    }
}

public sealed record BandwidthLease(string Client,bool Alternate,BandwidthCaps Before,BandwidthCaps Set,bool Confirmed)
{
    internal BandwidthCaps Restore(BandwidthCaps live) => new(
        Before.Download!=Set.Download && live.Download==Set.Download ? Before.Download : live.Download,
        Before.Upload!=Set.Upload && live.Upload==Set.Upload ? Before.Upload : live.Upload);
}

public sealed partial class DownloadsTrackerService
{
    private readonly SemaphoreSlim _rateGate=new(1,1);
    private string _guardMessage="";
    private bool _requiresReview;
    private long _retryAfter;
    private int _restoreAttempts;

    internal static long? LimitBytes(JsonElement body,string direction)
    {
        if(body.ValueKind!=JsonValueKind.Object)return null;
        long? result=null;
        foreach(var field in body.EnumerateObject())
        {
            string key=direction+"Limit";
            if(field.Name!=key && field.Name!=key+"Bytes" && field.Name!=key+"Kbps")continue;
            if(result!=null || field.Value.ValueKind!=JsonValueKind.Number || !field.Value.TryGetInt64(out long n) || n<0)return null;
            if(field.Name.EndsWith("Kbps",StringComparison.Ordinal))
            {
                if(n>2097151)return null;
                n*=1024;
            }
            if(!BandwidthCaps.Allowed(n))return null;
            result=n;
        }
        return result;
    }

    private void LoadPingGuardConfig()
    {
        lock(_pingGuardLock)
        {
            try
            {
                var raw=AtomicJsonStore.ReadTextOrRecoverPrev(PingGuardPath);
                if(raw==null)return;
                var cfg=JsonSerializer.Deserialize<TorrentPingGuardConfig>(raw,JsonSerializerOptions.Web)
                    ?? throw new InvalidDataException();
                if(cfg.ConsentVersion!=11)
                {
                    cfg.AutoGamePingGuardEnabled=false;
                    cfg.Lease=null;
                }
                if(!BandwidthCaps.Allowed(cfg.GameDownloadLimitBytes) || !BandwidthCaps.Allowed(cfg.GameUploadLimitBytes))
                    cfg.AutoGamePingGuardEnabled=false;
                _pingGuardCfg=cfg;
                if(cfg.Lease!=null)
                {
                    _requiresReview=true;
                    _guardMessage="A prior game left a limit change to review. Compare your current limits before restoring.";
                }
            }
            catch { _guardMessage="Could not read the previous limits. Automatic changes are off."; }
        }
    }

    private void SaveLease(BandwidthLease? lease,bool throttling=false)
    {
        lock(_pingGuardLock)
        {
            var old=_pingGuardCfg.Lease;
            try
            {
                _pingGuardCfg.Lease=lease;
                AtomicJsonStore.WriteJson(PingGuardPath,_pingGuardCfg);
            }
            catch { _pingGuardCfg.Lease=old;throw; }
            _pingGuardThrottlingNow=throttling;
            _requiresReview=lease is {Confirmed:false};
            if(lease==null){_activeGuardedGameExe="";_restoreAttempts=0;_retryAfter=0;}
        }
    }

    internal bool RetryGameLimits
    {
        get {lock(_pingGuardLock)return _pingGuardCfg.Lease is {Confirmed:true} && !_requiresReview &&
            _restoreAttempts<3 && _retryAfter>0 && Environment.TickCount64>=_retryAfter;}
    }

    public object GetPingGuardStatusSnapshot()
    {
        lock(_pingGuardLock)
        {
            var session=_pingGuardCfg.Lease;
            return new
            {
                autoGamePingGuardEnabled=_pingGuardCfg.AutoGamePingGuardEnabled,
                throttlingNow=_pingGuardThrottlingNow,
                activeGameExe=_activeGuardedGameExe,
                gameDownloadLimitBytes=_pingGuardCfg.GameDownloadLimitBytes,
                gameUploadLimitBytes=_pingGuardCfg.GameUploadLimitBytes,
                restoredDownloadLimitBytes=session?.Before.Download,
                restoredUploadLimitBytes=session?.Before.Upload,
                applied=session?.Set,
                alternate=session?.Alternate,
                review=_requiresReview,
                pending=session!=null,
                note=_guardMessage
            };
        }
    }

    private async Task<T> RateChange<T>(Func<Task<T>> action)
    {
        await _rateGate.WaitAsync();
        try {return await action();}
        finally {_rateGate.Release();}
    }

    private object RateResult(bool ok,string message,bool applied=false)
    {
        lock(_pingGuardLock)_guardMessage=message;
        return new {ok,message,qbitApplied=applied,pingGuard=GetPingGuardStatusSnapshot()};
    }

    private static async Task<bool> AlternativeMode(string url)
    {
        using var r=await SendQbitGetWithAuthRetryAsync(url,"/api/v2/transfer/speedLimitsMode");
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadAsStringAsync()).Trim() switch
        {
            "0"=>false,"1"=>true,_=>throw new InvalidDataException("Unknown rate mode.")
        };
    }

    internal static BandwidthCaps RatePair(JsonElement data,string dl,string ul)
    {
        long Read(string key)=>data.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.Number &&
            v.TryGetInt64(out var n) && BandwidthCaps.Allowed(n)?n:throw new InvalidDataException("Unverified qBittorrent limits.");
        return new(Read(dl),Read(ul));
    }

    private static async Task<BandwidthCaps> CurrentRates(string url,bool alt)
    {
        if(await AlternativeMode(url)!=alt)throw new InvalidDataException("The scheduler switched rate mode.");
        using var r=await SendQbitGetWithAuthRetryAsync(url,"/api/v2/transfer/info");
        r.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var live=RatePair(doc.RootElement,"dl_rate_limit","up_rate_limit");
        // qBittorrent presents these values as whole KiB/s in the client.
        // Confirm that both APIs agree in bytes/s before issuing a write.
        using var p=await SendQbitGetWithAuthRetryAsync(url,"/api/v2/app/preferences");
        p.EnsureSuccessStatusCode();
        using var prefs=JsonDocument.Parse(await p.Content.ReadAsStringAsync());
        string prefix=alt?"alt_":"";
        var saved=RatePair(prefs.RootElement,prefix+"dl_limit",prefix+"up_limit");
        if(saved!=live || await AlternativeMode(url)!=alt)throw new InvalidDataException("Limits changed during inspection.");
        return live;
    }

    internal static Dictionary<string,long> RatePatch(bool alternate,BandwidthCaps before,BandwidthCaps after)
    {
        if(!before.Valid || !after.Valid)throw new InvalidDataException("Invalid bandwidth limit.");
        var changes=new Dictionary<string,long>();
        string prefix=alternate?"alt_":"";
        if(before.Download!=after.Download)changes[prefix+"dl_limit"]=after.Download;
        if(before.Upload!=after.Upload)changes[prefix+"up_limit"]=after.Upload;
        return changes;
    }

    private static async Task CommitRates(string url,bool alt,BandwidthCaps before,BandwidthCaps after)
    {
        var changes=RatePatch(alt,before,after);
        if(changes.Count==0)return;
        if(await CurrentRates(url,alt)!=before)throw new InvalidDataException("The limits changed.");
        // A single, mode-specific partial update cannot spill over to a newly
        // selected profile when the scheduler changes modes during the request.
        string json=JsonSerializer.Serialize(changes);
        using var r=await SendQbitPostWithAuthRetryAsync(url,"/api/v2/app/setPreferences",
            ()=>new FormUrlEncodedContent(new Dictionary<string,string>{{"json",json}}));
        r.EnsureSuccessStatusCode();
        if(await CurrentRates(url,alt)!=after)throw new InvalidDataException("Rate readback did not match.");
    }

    private static string ClientKey(string url)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

    public Task<object> SetGlobalTorrentSpeedLimitsAsync(long downloadLimitBytes,long uploadLimitBytes)=>RateChange(async ()=>
    {
        var caps=new BandwidthCaps(downloadLimitBytes,uploadLimitBytes);
        if(!caps.Valid)return RateResult(false,"Use whole KiB/s. Zero explicitly removes a limit.");
        if(PcProfileManager.LocalOnly)return RateResult(false,"Manual bandwidth changes require a desktop session.");
        if(_pingGuardCfg.Lease!=null)return RateResult(false,"Review or restore the active game limits first.");
        try
        {
            string url=PrepareEffectiveQbitBaseUrl();
            var alt=await AlternativeMode(url);
            var live=await CurrentRates(url,alt);
            if(live==caps)return RateResult(true,"The requested limits are already active.");
            await CommitRates(url,alt,live,caps);
            return RateResult(true,"qBittorrent confirmed both limits.",true);
        }
        catch {return RateResult(false,"The new limits could not be verified. Check both rates in qBittorrent.");}
    });

    public Task<object> NotifyGameActivityForBandwidthGuardAsync(bool isGameActive,string? activeExe)=>
        RateChange(()=>TransitionGuard(isGameActive,activeExe,false));

    private async Task<object> TransitionGuard(bool game,string? exe,bool reviewed)
    {
        BandwidthLease? lease=_pingGuardCfg.Lease;
        if(_requiresReview && !reviewed)return RateResult(false,"Review the prior bandwidth change before starting another.");
        if(game && !_pingGuardCfg.AutoGamePingGuardEnabled || game && lease!=null || !game && lease==null)
            return RateResult(true,lease!=null?"The game limit is already active.":"No bandwidth change requested.");
        if(PcProfileManager.LocalOnly)return RateResult(false,"Game bandwidth changes require a desktop session.");
        try
        {
            string url=PrepareEffectiveQbitBaseUrl();
            if(!Uri.TryCreate(url,UriKind.Absolute,out var endpoint) || !endpoint.IsLoopback)
                return RateResult(false,"Automatic limits are available only for this PC’s local qBittorrent instance.");
            string client=ClientKey(url);
            if(lease!=null && (lease.Client!=client || !lease.Before.Valid || !lease.Set.Valid ||
                lease.Before.DuringGame(lease.Set)!=lease.Set))
                return RateResult(false,"This session belongs to another configuration. Its limits were left alone.");
            bool alt=await AlternativeMode(url);
            if(lease!=null && lease.Alternate!=alt)
            {
                lock(_pingGuardLock){_requiresReview=true;_pingGuardThrottlingNow=false;}
                return RateResult(false,"qBittorrent changed profiles. Return to the original speed mode to restore its limits.");
            }
            var live=await CurrentRates(url,alt);
            if(game)
            {
                var cap=live.DuringGame(new(_pingGuardCfg.GameDownloadLimitBytes,_pingGuardCfg.GameUploadLimitBytes));
                if(live==cap)return RateResult(true,"Existing limits are already as strict. No restoration needed.");
                var next=new BandwidthLease(client,alt,live,cap,false);
                SaveLease(next);
                await CommitRates(url,alt,live,cap);
                lock(_pingGuardLock)_activeGuardedGameExe=Path.GetFileName(exe)??"";
                SaveLease(next with {Confirmed=true},true);
                return RateResult(true,"qBittorrent confirmed the temporary game limits.",true);
            }
            var target=lease!.Restore(live);
            if(target!=live)await CommitRates(url,alt,live,target);
            SaveLease(null);
            return RateResult(true,target==lease.Before?"Verified the original qBittorrent rates.":"Preserved newer qBittorrent edits.",target!=live);
        }
        catch
        {
            lock(_pingGuardLock)
            {
                _pingGuardThrottlingNow=false;
                if(!game && lease?.Confirmed==true)
                {
                    _retryAfter=Environment.TickCount64+20000;
                    _requiresReview=reviewed || ++_restoreAttempts>=3;
                }
            }
            return RateResult(false,_pingGuardCfg.Lease==null?"Live limits unavailable. No game cap applied.":
                "Could not verify both limits. Original values retained for recovery. Check qBittorrent.");
        }
    }

    public Task<object> ConfigureGamePingGuardAsync(bool? enabled=null,long? gameDownloadLimitBytes=null,
        long? gameUploadLimitBytes=null,bool? isGameActive=null,string? activeExe=null,bool restore=false,bool keep=false)=>RateChange(async ()=>
    {
        if(restore && keep)return RateResult(false,"Choose one recovery action.");
        if(restore)return await TransitionGuard(false,null,true);
        if(keep)
        {
            try {SaveLease(null);return RateResult(true,"Kept current client settings and closed recovery.");}
            catch{return RateResult(false,"Could not close recovery.");}
        }
        lock(_pingGuardLock)
        {
            var caps=new BandwidthCaps(gameDownloadLimitBytes??_pingGuardCfg.GameDownloadLimitBytes,gameUploadLimitBytes??_pingGuardCfg.GameUploadLimitBytes);
            if(!caps.Valid)return RateResult(false,"Choose whole KiB/s between 0 and 2097151.");
            if(_pingGuardCfg.Lease!=null && enabled!=false)return RateResult(false,"Restore the current game limits or keep them first.");
            var next=new TorrentPingGuardConfig{ConsentVersion=11,Lease=_pingGuardCfg.Lease,
                AutoGamePingGuardEnabled=enabled??_pingGuardCfg.AutoGamePingGuardEnabled,
                GameDownloadLimitBytes=caps.Download,GameUploadLimitBytes=caps.Upload};
            try{AtomicJsonStore.WriteJson(PingGuardPath,next);_pingGuardCfg=next;}
            catch{return RateResult(false,"Could not save this setting.");}
        }
        if(enabled==false && _pingGuardCfg.Lease!=null)return await TransitionGuard(false,null,false);
        if(isGameActive.HasValue)return await TransitionGuard(isGameActive.Value,activeExe,false);
        return RateResult(true,AutoGamePingGuardEnabled?"Game limits enabled for the next launch. Zero leaves a direction unchanged.":"Game limits disabled.");
    });
}
