using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Board = UltimateControlCenter.Services.NativeGpuTelemetryReader.Board;

namespace UltimateControlCenter.Services;

// These are optional, local diagnostic integrations. They never enter first-run setup,
// companion readiness denominators, automatic installation or the update queue.
internal static class HardwareCompanions
{
    internal sealed record OpenRequest(string Id,string Key,bool Confirmed);
    internal sealed record ToolFile(string File,string? Version,string? Publisher,bool Trusted,bool Running,
        string? Key,string? Sha256,long? Bytes);
    internal sealed record Card(string Id,string Name,string Url,string Compatibility,bool ConsoleOnly,
        string Publisher,ToolFile[] Files,bool ProcessSeen,bool Signal);
    private sealed record Source(string Id,string Name,string Url,string Publisher,string[] Paths);
    private static readonly SemaphoreSlim ScanGate=new(1,1);
    private static readonly Lock LaunchGate=new();

    internal static bool IsOptional(string? id)=>id?.ToLowerInvariant() is "trixx" or "adrenalin" or "occt" or "cpuz" or "presentmon";
    internal static string? ExpectedSigner(string? id)=>id switch
    {
        "trixx"=>"Sapphire Technology Limited",
        "adrenalin"=>"Advanced Micro Devices",
        "occt"=>"OCBASE",
        "cpuz"=>"CPUID",
        "presentmon"=>"Intel Corporation",
        _=>null
    };

    internal static bool IsSapphire(Board board)=>board.VendorId==0x1002 && (board.SubSystemId&0xffff)==0x1da2;
    internal static string Compatibility(string id,IReadOnlyList<Board> cards)
    {
        if(id is not ("trixx" or "adrenalin"))return "general";
        if(cards.Count==0)return "unknown";
        if(id=="adrenalin")return cards.Any(b=>b.VendorId==0x1002) ? "radeon" : "other";
        if(cards.Any(IsSapphire))return "check-model"; // Subsystem vendor does not imply NITRO+ Fan Health support.
        return cards.Any(b=>b.VendorId==0x1002 && (b.SubSystemId&0xffff) is 0 or 0xffff) ? "unknown" : "other";
    }

    private static IEnumerable<Source> Definitions(string? presentMon)
    {
        var tools=PerformanceDriversService.GetOcToolDefs();
        foreach(string id in new[]{"trixx","adrenalin","cpuz","occt"})
        {
            var d=tools.Single(d=>d.Id==id);
            yield return new(id,d.Name,id=="occt"?"https://www.ocbase.com/download-personal":d.Url,ExpectedSigner(id)!,d.Paths);
        }
        bool recognized=!string.IsNullOrEmpty(presentMon) && GameMetricsOverlayService.IsPresentMonCli(presentMon);
        yield return new("presentmon","PresentMon CLI","https://github.com/GameTechDev/PresentMon/releases",
            ExpectedSigner("presentmon")!,recognized?[presentMon!]:[]);
    }

    internal static bool HasFrameSignal(OverlayLiveSnapshot s,long tick)=>s.IsGameActive && s.FrameSource=="PresentMon" &&
        s.MeasurementTick>0 && tick-s.MeasurementTick is >=0 and <=3000 && s.LiveFps>0 && double.IsFinite(s.LiveFps);

    private static string? InstalledFile(string candidate)
    {
        try
        {
            if(!Path.IsPathFullyQualified(candidate) || !File.Exists(candidate))return null;
            var info=new FileInfo(candidate);
            string file=(info.ResolveLinkTarget(true)??info).FullName;
            return !file.StartsWith(@"\\",StringComparison.Ordinal) && file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)
                ? file : null;
        }
        catch(Exception) { return null; }
    }

    internal static bool CanOpen(string id,string? observed,string? requested,bool trusted,bool confirmed) =>
        confirmed && trusted && id is ("trixx" or "cpuz" or "occt" or "adrenalin") &&
        observed?.Length==64 && string.Equals(observed,requested,StringComparison.Ordinal);

    internal static bool AcceptedSignature(string id,(bool IsValidSignature,string SignerSubject) signature)=>
        ExpectedSigner(id) is string publisher && signature.IsValidSignature &&
        (string.Equals(signature.SignerSubject,publisher,StringComparison.OrdinalIgnoreCase) ||
         id=="adrenalin" && string.Equals(signature.SignerSubject,"Advanced Micro Devices, Inc.",StringComparison.OrdinalIgnoreCase));

    // OPEN requests carry an opaque choice. Both the resolved file and its contents have
    // to match the version the user inspected. No caller-supplied path or arguments.
    private static ToolFile Inspect(Source d,string file,FileStream stream,ProcessTableSnapshot processes)
    {
        string sha=Convert.ToHexString(SHA256.HashData(stream));
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(d.Id+"\n"+file.ToUpperInvariant()+"\n"+sha)));
        var signature=CompanionPublisher.Read(stream);
        bool trusted=AcceptedSignature(d.Id,signature);
        string? version=FileVersionInfo.GetVersionInfo(file).FileVersion;
        if(!trusted || string.IsNullOrWhiteSpace(version) || version.Length>60)version=null;
        return new(file,version,signature.SignerSubject,trusted,CompanionSetupService.HasRunningExecutable(file,processes),
            trusted?key:null,sha,stream.Length);
    }

    private static IEnumerable<string> Existing(Source d)=>d.Paths.Select(InstalledFile).OfType<string>()
        .Distinct(StringComparer.OrdinalIgnoreCase);

    private static Card Observe(Source d,List<Board> boards,ProcessTableSnapshot table,bool frames,CancellationToken cancel)
    {
        List<ToolFile> files=[];
        foreach(string file in Existing(d))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                using var stream=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                files.Add(Inspect(d,file,stream,table));
            }
            catch(Exception) { files.Add(new(file,null,null,false,false,null,null,null)); }
        }
        string[] names=d.Id switch
        {
            "trixx"=>["TRIXX"],"adrenalin"=>["RadeonSoftware"],"cpuz"=>["cpuz","cpuz_x64"],"occt"=>["OCCT"],_=>[]
        };
        bool seen=names.Any(table.IsRunning) || files.Any(f=>f.Running);
        return new(d.Id,d.Name,d.Url,Compatibility(d.Id,boards),d.Id=="presentmon",d.Publisher,files.ToArray(),
            seen,d.Id=="presentmon" && frames);
    }

    internal static Task<object> ScanAsync(GameMetricsOverlayService overlay,CancellationToken token) =>
        Task.Run<object>(()=>
        {
            if(!ScanGate.Wait(0))return new {ok=false,state="busy"};
            try
            {
                var boards=NativeGpuTelemetryReader.EnumerateBoards();
                string path=overlay.ResolvePresentMonExePublic(true);
                var table=ActiveProcessSnapshotService.Shared.GetSnapshot(250);
                var tools=Definitions(path).Select(d=>Observe(d,boards,table,false,token)).ToArray();
                var current=GpuTuningReadback.Read();
                var s=overlay.SampleLivePanel();
                var tick=Environment.TickCount64;
                var live=s.PanelReading(tick);
                if(HasFrameSignal(s,tick))
                    tools=tools.Select(d=>d.Id=="presentmon"?d with {Signal=true}:d).ToArray();
                return new {ok=true,checkedUtc=DateTime.UtcNow,tools,
                    boards=boards.Select(b=>new {b.Name,sapphire=IsSapphire(b),amd=b.VendorId==0x1002,
                        model=$"{b.VendorId:X4}-{b.DeviceId:X4}-{b.SubSystemId:X8}"}).ToArray(),
                    limits=current?.Profile,curve=current?.FanCurve,
                    reading=live==null?null:new {s.PrimaryGpuName,live.GpuFanRpm,live.GpuFanPct,live.GpuEdgeTemp,
                        live.GpuHotSpotTemp,live.GpuPowerW},fps=HasFrameSignal(s,tick)?s.LiveFps:(double?)null};
            }
            finally { ScanGate.Release(); }
        },token);

    // A locked or stale alternative must not block opening another verified copy.
    // Once selected, hold the file through the shell request, and never retry a launch.
    private static FileStream? Match(Source d,string file,string? userKey,ProcessTableSnapshot table,out bool running)
    {
        running=false;
        FileStream? stream=null;
        try
        {
            stream=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            var item=Inspect(d,file,stream,table);
            if(CanOpen(d.Id,item.Key,userKey??item.Key,item.Trusted,true))
            {
                running=item.Running;
                return stream;
            }
        }
        catch(Exception) { /* Scan treats this path as unverified, independently of other files. */ }
        stream?.Dispose();
        return null;
    }

    private static object Result(bool ok,string state,string message)=>new {ok,state,message};
    private static object Refused()=>Result(false,"refresh","The selected diagnostic tool changed or is unavailable. Check the files again.");
    internal static object Open(OpenRequest request)
    {
        if(!request.Confirmed || request.Key?.Length!=64 || ExpectedSigner(request.Id)==null || request.Id=="presentmon")
            return Refused();
        return Launch(request.Id,request.Key);
    }
    internal static object OpenPreferred(string id)=>Launch(id.ToLowerInvariant(),null);
    private static object Launch(string id,string? userKey)
    {
        if(ExpectedSigner(id)==null || id=="presentmon")return Refused();
        lock(LaunchGate)
        {
            try
            {
                var d=Definitions(null).Single(x=>x.Id==id);
                if(Compatibility(id,NativeGpuTelemetryReader.EnumerateBoards())=="other")
                    return Result(false,"other","This hardware companion targets another graphics board.");
                var table=ActiveProcessSnapshotService.Shared.GetSnapshot(0);
                foreach(var file in Existing(d))
                {
                    using var stream=Match(d,file,userKey,table,out bool running);
                    if(stream==null)continue;
                    if(running)return Result(true,"running",$"{d.Name} is already running. Use Alt+Tab to switch to it.");
                    using var started=Process.Start(new ProcessStartInfo
                    {
                        FileName=file,WorkingDirectory=Path.GetDirectoryName(file)!,UseShellExecute=true
                    });
                    return started==null?Result(false,"unconfirmed","Windows did not confirm a new process. Check the app."):
                        Result(true,"requested",$"Asked Windows to open {d.Name}. No test or tuning was requested.");
                }
            }
            catch(Win32Exception ex) when(ex.NativeErrorCode==1223)
            { return Result(false,"cancelled","The Windows approval was cancelled. No test or tuning was requested."); }
            catch(Exception) { return Result(false,"failed","The application could not be opened. Check its installation and permissions."); }
        }
        return Refused();
    }
}
