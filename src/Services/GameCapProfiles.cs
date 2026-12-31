using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

namespace UltimateControlCenter.Services;

/// <summary>RTSS selects a per-application profile by filename, never by installation path.</summary>
internal static class GameCapProfiles
{
    internal sealed record Numbers(int Desk, int Fast, int Tv)
    {
        internal bool Valid=>Desk is >=0 and <=1000 && Fast is >=0 and <=1000 && Tv is >=0 and <=1000;
        internal JsonObject ToJson() => new(){["4K240"]=Desk,["FHD480"]=Fast,["TV120"]=Tv};
    }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int,(GameImage Image,int Limit)> RequestedCaps=new();
    internal static void Attach(GameImage image,int cap)
    {
        if(cap is >=1 and <=1000)RequestedCaps[image.Pid]=(image,cap);
    }
    internal static void Forget(int pid,DateTime started)
    {
        if(RequestedCaps.TryGetValue(pid,out var value) && value.Image.StartedUtc==started)
            RequestedCaps.TryRemove(new KeyValuePair<int,(GameImage Image,int Limit)>(pid,value));
    }
    internal static int? OverrideFor(string file,int pid)
    {
        if(!RequestedCaps.TryGetValue(pid,out var value) || GameStart.Read(pid) is not { } found ||
            !GameStart.Matches(file,found,default,pid,value.Image.StartedUtc) ||
            !file.Equals(value.Image.Path,StringComparison.OrdinalIgnoreCase))return null;
        return value.Limit;
    }
    private static volatile Dictionary<string,string[]> _files=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock TableLock=new();
    internal static string Table => Path.Combine(ProcessRunner.GameToolsDir,"rtss-caps.json");
    internal static string Stamp(string path) => File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "new";
    internal static Dictionary<string,string[]> Index(IEnumerable<string> paths) =>
        paths.Select(GameStart.Target).Where(x=>x.Length>0).Distinct(StringComparer.OrdinalIgnoreCase)
            .GroupBy(x=>Path.GetFileName(x),StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.OrdinalIgnoreCase);
    internal static void Publish(IEnumerable<string> paths)=>_files=Index(paths);
    internal static int Count(string path)=>_files.GetValueOrDefault(Path.GetFileName(path))?.Length??0;
    internal static bool Unique(string path,Dictionary<string,string[]>? source=null)
    {
        string target=GameStart.Target(path);
        return target.Length>0 && (source??_files).TryGetValue(Path.GetFileName(target),out var values)
            && values.Length==1 && values[0].Equals(target,StringComparison.OrdinalIgnoreCase);
    }
    internal static bool Unshared(string file,int processId)
    {
        if(!Unique(file))return false;
        if(!ActiveProcessSnapshotService.Shared.GetSnapshot(1000).PidsByStem.TryGetValue(Path.GetFileNameWithoutExtension(file),out var pids))
            return false;
        return pids.Count==1 && pids[0]==processId;
    }

    private static JsonObject? Item(JsonObject table,string name)
    {
        if (table["caps"] is not JsonArray list)throw new InvalidDataException("Review the RTSS cap table format.");
        var matching=list.OfType<JsonObject>().Where(node=>string.Equals(node["file"]?.ToString(),name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matching.Length>1)throw new InvalidDataException("Review duplicate RTSS entries for this game first.");
        return matching.FirstOrDefault();
    }

    internal static bool CanUndo(JsonObject? row) => row?["uccLastEdit"] is JsonObject change &&
        change.ContainsKey("before") && change["after"] is JsonObject && JsonNode.DeepEquals(change["after"],row["limits"]) &&
        (!string.Equals(change["created"]?.ToString(),"true",StringComparison.OrdinalIgnoreCase) || row.Count==5 &&
            row["game"]?.ToString()==change["title"]?.ToString() && row["why"]?.ToString()=="Configured in UCC");

    internal static string Edit(string path,string file,string title,string revision,Numbers? next)
    {
        string target=GameStart.Target(file);
        if(target.Length==0 || next is {Valid:false})throw new InvalidDataException("Choose a valid game and FPS limits from 0 to 1000.");
        lock(TableLock)
        {
            if (Stamp(path)!=revision)throw new InvalidOperationException("Cap table changed. Refresh and review the current limits.");
            string name=Path.GetFileName(target)+".cfg";
            var root=File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : new JsonObject{["caps"]=new JsonArray()};
            if(root==null)throw new InvalidDataException("Review the RTSS cap table first.");
            var row=Item(root,name);
            var entries=root["caps"]!.AsArray();
            if(next==null)
            {
                if(!CanUndo(row))throw new InvalidOperationException("The selected entry changed or has no saved undo.");
                var edit=row!["uccLastEdit"]!.AsObject();
                if (edit["created"]?.GetValue<bool>()==true)
                {
                    if(row.Count!=5 || row["game"]?.ToString()!=edit["title"]?.ToString() || row["why"]?.ToString()!="Configured in UCC")
                        throw new InvalidOperationException("The new entry was edited elsewhere. Preserve it and review.");
                    entries.Remove(row);
                }
                else
                {
                    row["limits"]=edit["before"]?.DeepClone();
                    row.Remove("uccLastEdit");
                }
            }
            else
            {
                bool created=row==null;
                if(row==null)
                {
                    row=new JsonObject{["file"]=name,["game"]=title,["why"]="Configured in UCC"};
                    entries.Add(row);
                }
                var before=row["limits"];
                if(!created && before is not JsonObject)throw new InvalidDataException("Existing profile limits have an unknown format.");
                var limits=(before?.DeepClone() as JsonObject)??new JsonObject();
                foreach(var field in next.ToJson())limits[field.Key]=field.Value?.DeepClone();
                if(JsonNode.DeepEquals(limits,before))return revision;
                row["uccLastEdit"]=new JsonObject{["before"]=before?.DeepClone(),["after"]=limits.DeepClone(),["created"]=created,["title"]=title};
                row["limits"]=limits;
            }
            if(Stamp(path)!=revision)throw new InvalidOperationException("Another process changed this cap table. Refresh first.");
            AtomicJsonStore.WriteJson(path,root,UccJson.Web);
            var saved=File.ReadAllBytes(path);
            if(!JsonNode.DeepEquals(root,JsonNode.Parse(saved)))
                throw new IOException("The saved limits were not verified. Check the cap table before continuing.");
            return Convert.ToHexString(SHA256.HashData(saved));
        }
    }

    internal static object Preview(string file,AvGamePlan plan,AvScreen screen,bool legacy)
    {
        bool unique=Unique(file);
        string name=Path.GetFileName(file);
        bool? hook=GameMetricsOverlayService.ReadRtssProfileHookEnabled(name);
        bool running=ActiveProcessSnapshotService.IsProcessRunning("RTSS");
        int? current=unique && hook==true && running && GameMetricsOverlayService.TryGetRtssFramerateLimitDirect(name,out int cap)
            && cap is >=0 and <=1000 ? cap : null;
        int target=plan.TargetFps>0 && current>0 ? Math.Min(plan.TargetFps,current.Value):0;
        string why=!plan.Allowed?"Session tuning is off or excluded":!unique?"Shared or unknown executable name":
            hook==false?"Hook disabled":hook==null?"Missing or unreadable per-game hook setting":
            !running?"RTSS is not running":current==null?"Could not verify an integer RTSS profile limit":
            current==0?"No cap to lower":legacy && plan.TargetFps==0?"Preserving engine timing":
            target<=0?"No confirmed refresh rate":target==current?"Keep the tighter existing limit":"Can lower this profile during play";
        bool eligible=plan.Allowed && unique && hook==true && running && current>0 && target>0;
        return new {unique,hook,running,current,why,eligible,activeTarget=eligible?target:(int?)null,
            suggested=legacy?0:GameSessionOptimizer.SuggestedCap(screen.Refresh),screen.Refresh};
    }

    internal static bool Active(string path, int pid, int expected)
    {
        string name=Path.GetFileName(path);
        return expected is >0 and <=1000 && Unshared(path,pid) && ActiveProcessSnapshotService.IsProcessRunning("RTSS")
            && GameMetricsOverlayService.ReadRtssProfileHookEnabled(name)==true
            && GameMetricsOverlayService.TryGetRtssFramerateLimitDirect(name,out int actual) && actual==expected;
    }
}
