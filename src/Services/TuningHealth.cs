using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Text;

namespace UltimateControlCenter.Services;

// A local comparison of observations. Neither the highest rate seen nor the
// optional comparison target establishes stability, firmware settings or cause.
internal static class TuningHealth
{
    internal sealed record Events(int? Count=null,DateTimeOffset? LatestUtc=null);
    internal sealed record Snapshot
    {
        public DateTimeOffset CheckedUtc {get;init;}
        public string KitId {get;init;}="";
        public string Kit {get;init;}="";
        public string Board {get;init;}="";
        public int Modules {get;init;}
        public int? CurrentMt {get;init;}
        public int? PriorBestMt {get;init;}
        public int? BestMt {get;init;}
        public int? TargetMt {get;init;}
        public int? ReferenceMt => TargetMt??PriorBestMt;
        public bool BelowReference => CurrentMt<ReferenceMt;
        public bool BaselineSaved {get;init;}
        public bool CanEditTarget {get;init;}
        public bool Ok {get;init;}=true;
        public string Message {get;init;}="";
        public string Status => CurrentMt==null ? "Configured memory rate unavailable for one or more modules."
            : ReferenceMt==null ? "No earlier comparison is available for this kit."
            : BelowReference ? (TargetMt.HasValue ? "Below your comparison target." : "Below the previous observed maximum.")
                +" This reading cannot identify why the rate changed."
            : TargetMt.HasValue ? "At or above your comparison target."
            : "At or above the previous observed maximum.";
        public Events UnexpectedShutdown {get;init;}=new();
        public Events DisplayReset {get;init;}=new();
        public Events Whea {get;init;}=new();
    }

    internal sealed record Module(string Slot,string Maker,string Part,string Serial,string Capacity,
        string Type,int ConfiguredMt);
    private sealed record Cached(Snapshot Value,bool Isolated,string Root,long Expires);
    private static readonly Lock Gate=new();
    private static volatile Cached? _cached;

    // A background overview must neither launch probes nor wait for a probe in progress.
    internal static Snapshot? Peek()
    {
        var entry=_cached;
        return entry!=null && entry.Expires>Environment.TickCount64 && entry.Isolated==PcProfileManager.LocalOnly &&
            entry.Root==ProcessRunner.GameToolsDir ? entry.Value : null;
    }

    internal static Snapshot Read()=>Peek()??Probe(false,null,null);
    internal static Snapshot SetTarget(string expectedKitId,int? targetMt)=>Probe(true,expectedKitId,targetMt);

    // Called only by the on-demand diagnostic endpoint, never a timer or startup hook.
    private static Snapshot Probe(bool edit,string? expectedKitId,int? targetMt)
    {
        lock(Gate)
        {
            if(!edit && Peek() is {} hit)return hit;
            _cached=null;
            bool isolated=PcProfileManager.LocalOnly;
            string root=ProcessRunner.GameToolsDir;
            var modules=Memory();
            var board=Board();
            var now=DateTimeOffset.UtcNow;
            var result=Inspect(modules,Environment.MachineName,board,root,isolated,edit,expectedKitId,targetMt);
            var logs=ReadEvents(now);
            var snapshot=result with {CheckedUtc=now,UnexpectedShutdown=logs.Shutdown,DisplayReset=logs.Display,Whea=logs.Whea};
            if(snapshot.Ok)
                _cached=new(edit?snapshot with {Message=snapshot.BaselineSaved?"":HistoryWarning}:snapshot,isolated,root,Environment.TickCount64+60000);
            return snapshot;
        }
    }

    private static string Field(ManagementObject row,string name) =>
        Convert.ToString(row[name],CultureInfo.InvariantCulture)?.Trim()??"";
    private static bool Unavailable(Exception ex)=>ex is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or ManagementException or System.Runtime.InteropServices.COMException or
        InvalidOperationException or ArgumentException or NotSupportedException or TimeoutException or
        System.ComponentModel.Win32Exception or EventLogException;

    private static Module[] Memory()
    {
        try
        {
            using var search=new ManagementObjectSearcher("SELECT DeviceLocator,Manufacturer,PartNumber,SerialNumber,Capacity,SMBIOSMemoryType,ConfiguredClockSpeed FROM Win32_PhysicalMemory");
            search.Options.Timeout=TimeSpan.FromSeconds(3);
            using var rows=search.Get();
            var values=new List<Module>();
            foreach(ManagementObject row in rows)
            using(row)
            {
                int.TryParse(Field(row,"ConfiguredClockSpeed"),NumberStyles.None,CultureInfo.InvariantCulture,out int rate);
                values.Add(new(Field(row,"DeviceLocator"),Field(row,"Manufacturer"),Field(row,"PartNumber"),
                    Field(row,"SerialNumber"),Field(row,"Capacity"),Field(row,"SMBIOSMemoryType"),rate));
            }
            return values.ToArray();
        }
        catch(Exception ex) when(Unavailable(ex)){return [];}
    }

    private static string Board()
    {
        try
        {
            using var search=new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
            search.Options.Timeout=TimeSpan.FromSeconds(3);
            using var rows=search.Get();
            foreach(ManagementObject row in rows)
            using(row)
                return (Field(row,"Manufacturer")+" "+Field(row,"Product")).Trim();
        }
        catch(Exception ex) when(Unavailable(ex)){}
        return "";
    }

    // Same identity as the local RAM check script. Serial numbers and machine
    // names are transient inputs, never returned as part of the snapshot.
    internal static string KitId(string computer,Module[] modules)
    {
        static string Normalize(string s)=>s.Trim().ToUpperInvariant();
        var lines=modules.Select(m=>string.Join("|",new[]{m.Slot,m.Maker,m.Part,m.Serial,m.Capacity,m.Type}
            .Select(Normalize))).Order(StringComparer.Ordinal);
        string payload=Normalize(computer)+"\n"+string.Join("\n",lines);
        return AtomicJsonStore.ComputeSha256Hex(Encoding.UTF8.GetBytes(payload))[..16];
    }

    private const string HistoryWarning="Memory history is unavailable or invalid. Check local storage.";

    private static int? ReadRate(string path)
    {
        if(!File.Exists(path))return null;
        if(new FileInfo(path).Length>32)throw new InvalidDataException();
        string value=File.ReadAllText(path).Trim();
        if(value.Length is >=1 and <=5 && int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int mt)
            && mt is >0 and <65535)return mt;
        throw new InvalidDataException();
    }

    internal static Snapshot Inspect(Module[] modules,string computer,string board,string root,bool isolated,
        bool edit=false,string? expectedKitId=null,int? targetMt=null)
    {
        int? current=modules.Length>0 && modules.All(m=>m.ConfiguredMt is >0 and <65535)
            ?modules.Min(m=>m.ConfiguredMt):null;
        string key=modules.Length==0?"":KitId(computer,modules);
        var state=new Snapshot{Modules=modules.Length,Board=board,KitId=key,CurrentMt=current,BestMt=current,
            Kit=string.Join(" + ",modules.Select(m=>(m.Maker.Trim()+" "+m.Part.Trim()).Trim())
                .Where(s=>s!="").Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal))};
        Snapshot Error(string reason)=>state with {Ok=!edit,Message=reason};
        if(current==null || !Path.IsPathFullyQualified(root))
            return Error("A complete kit reading and local storage are required to save comparisons.");
        if(edit && (isolated || expectedKitId!=key || targetMt is <=0 or >=65535))
            return Error(isolated?"Comparison targets are read-only in this session."
                : expectedKitId!=key?"Memory kit changed. Refresh and retry.":"Enter an integer from 1 to 65534 MT/s.");
        try
        {
            string baseline=Path.Combine(root,"logs",$"ram-baseline-{key}.txt");
            string target=Path.Combine(root,$"ram-target-{key}.txt");
            using var gate=new Mutex(false,@"Local\UCC_RamBaseline_"+key);
            try {if(!gate.WaitOne(1000))return Error("Memory history is busy. Refresh and retry.");}
            catch(AbandonedMutexException){} // The waiting thread now owns the mutex.
            try
            {
                // A missing history file can be learned. An unreadable one must
                // be preserved and must not hide an independent user target.
                string warning="";
                try
                {
                    int? previous=ReadRate(baseline);
                    int best=Math.Max(previous??0,current.Value);
                    state=state with {PriorBestMt=previous,BestMt=best,BaselineSaved=previous==best};
                    if(!isolated && previous!=best)
                    {
                        AtomicJsonStore.WriteText(baseline,best.ToString(CultureInfo.InvariantCulture));
                        state=state with {BaselineSaved=true};
                    }
                }
                catch(Exception ex) when(Unavailable(ex) || ex is InvalidDataException)
                {warning=HistoryWarning;}
                state=state with {CanEditTarget=!isolated};
                if(edit)
                {
                    if(targetMt.HasValue)AtomicJsonStore.WriteText(target,targetMt.Value.ToString(CultureInfo.InvariantCulture));
                    else File.Delete(target);
                }
                int? saved;
                try {saved=ReadRate(target);}
                catch(Exception ex) when(Unavailable(ex) || ex is InvalidDataException)
                {return Error(("The comparison target is unavailable or invalid. "+warning).TrimEnd());}
                if(edit && saved!=targetMt)return Error("Could not verify the saved comparison target.");
                string confirmation=!edit?"":saved.HasValue?"Comparison target saved. Hardware settings are unchanged."
                    :"Comparison target cleared. Hardware settings are unchanged.";
                return state with {TargetMt=saved,Message=(confirmation+" "+warning).Trim()};
            }
            finally {gate.ReleaseMutex();}
        }
        catch(Exception ex) when(Unavailable(ex) || ex is InvalidDataException)
        {return Error(edit?"Could not save the comparison target. Check local storage.":HistoryWarning);}
    }

    internal sealed record LogEntry(string Provider,int Id,DateTimeOffset Time);
    internal static (Events Shutdown,Events Display,Events Whea) Summarize(IEnumerable<LogEntry> entries,DateTimeOffset now)
    {
        Events shutdown=new(0),display=new(0),whea=new(0);
        static Events Add(Events e,DateTimeOffset at)=>new(e.Count+1,
            e.LatestUtc>at?e.LatestUtc:at.ToUniversalTime());
        var from=now.AddDays(-1);
        foreach(var e in entries)
        {
            if(e.Time<from || e.Time>now)continue;
            if(e.Id==6008 && e.Provider.Equals("EventLog",StringComparison.OrdinalIgnoreCase))shutdown=Add(shutdown,e.Time);
            else if(e.Id==4101 && e.Provider.Equals("Display",StringComparison.OrdinalIgnoreCase))display=Add(display,e.Time);
            else if(e.Provider.Equals("Microsoft-Windows-WHEA-Logger",StringComparison.OrdinalIgnoreCase))whea=Add(whea,e.Time);
        }
        return (shutdown,display,whea);
    }

    private static (Events Shutdown,Events Display,Events Whea) ReadEvents(DateTimeOffset now)
    {
        static IEnumerable<LogEntry> Entries(DateTimeOffset start)
        {
            string since=start.UtcDateTime.ToString("O",CultureInfo.InvariantCulture);
            string filter=$"*[System[TimeCreated[@SystemTime >= '{since}'] and ((Provider[@Name='EventLog'] and EventID=6008) or (Provider[@Name='Display'] and EventID=4101) or Provider[@Name='Microsoft-Windows-WHEA-Logger'])]]";
            using var reader=new EventLogReader(new EventLogQuery("System",PathType.LogName,filter){ReverseDirection=true});
            while(true)
            {
                using var record=reader.ReadEvent();
                if(record==null)yield break;
                if(record.TimeCreated is not { } at || record.ProviderName is not { } provider)
                    throw new InvalidDataException();
                yield return new(provider,record.Id,at.ToUniversalTime());
            }
        }
        try{return Summarize(Entries(now.AddDays(-1)),now);}
        catch(Exception ex) when(Unavailable(ex) || ex is InvalidDataException){return (new(),new(),new());}
    }
}
