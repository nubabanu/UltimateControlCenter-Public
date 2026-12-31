using System.Text.Json;
using System.Security.Cryptography;

namespace UltimateControlCenter.Services;

// Keep observations separate from a diagnosis. Never put this owner's history in a shared build.
internal static class GameIncident
{
    internal sealed record Entry(string Key,string Id,DateTime When,string Observation,DateTime? Reviewed=null,string RepairRevision="");
    private static readonly Lock Gate=new();
    private static string PathFor(string key)
    {
        if(!key.StartsWith("game-",StringComparison.Ordinal) || key.Length!=29 || !key.Skip(5).All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Unknown game identity.");
        return Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","av-recovery","incidents",key+".json");
    }
    internal static Entry? Open(string path,string key)
    {
        byte[] content;
        try { content=File.ReadAllBytes(path); }
        catch(FileNotFoundException) { return null; }
        catch(DirectoryNotFoundException) { return null; }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { return new(key,"",default,"Incident history is inaccessible. Restore access to the recovery file before continuing."); }
        try
        {
            var entry=JsonSerializer.Deserialize<Entry>(content,UccJson.Web);
            if(entry!=null && entry.Key==key && Guid.TryParseExact(entry.Id,"N",out var id) && id!=Guid.Empty &&
                !string.IsNullOrWhiteSpace(entry.Observation) && entry.When.Kind==DateTimeKind.Utc &&
                entry.When>DateTime.UnixEpoch && entry.When<=DateTime.UtcNow.AddMinutes(5) &&
                (entry.Reviewed==null || entry.Reviewed.Value.Kind==DateTimeKind.Utc &&
                 entry.Reviewed>=entry.When && entry.Reviewed<=DateTime.UtcNow.AddMinutes(5)))
                return entry.Reviewed==null ? entry with { RepairRevision="" } : null;
        }
        catch { }
        return new(key,"",default,"Incident history is damaged. Review display health before quarantining this record.",
            RepairRevision:"repair-"+Convert.ToHexString(SHA256.HashData(content)));
    }
    internal static Entry? For(string file)
    {
        if(string.IsNullOrWhiteSpace(file))return null;
        string key=CinemaAndSystemService.AvKey("game",file);
        lock(Gate)return Open(PathFor(key),key);
    }
    internal static void Record(string path,string key,string text)
    {
        lock(Gate)
        {
            if(Open(path,key)!=null)return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicJsonStore.WriteJson(path,new Entry(key,Guid.NewGuid().ToString("N"),DateTime.UtcNow,text),UccJson.Web);
        }
    }
    internal static void ObserveFault(string file,IReadOnlyList<HardwareAndTvService.AdapterState> drivers)
    {
        if(PcProfileManager.LocalOnly || string.IsNullOrWhiteSpace(file))return;
        var faults=drivers.Where(d=>d.Code>0 && d.Code!=22).ToArray();
        if(faults.Length==0)return;
        var key=CinemaAndSystemService.AvKey("game",file);
        string observed="Windows reported "+string.Join(", ",faults.Select(d=>d.Name+" (code "+d.Code+")"))+
            " while this game was active. The cause was not established.";
        try{Record(PathFor(key),key,observed);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    internal static bool Acknowledge(string path,string key,string id)
    {
        lock(Gate)
        {
            var pending=Open(path,key);
            if(string.IsNullOrEmpty(id) || pending==null)return false;
            if (pending.Id.Length==0)
            {
                if(pending.RepairRevision!=id)return false;
                try
                {
                    using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                    if("repair-"+Convert.ToHexString(SHA256.HashData(file))!=id)return false;
                    string backup=path+"."+Guid.NewGuid().ToString("N")+".invalid";
                    File.Move(path,backup);
                    return Open(path,key)==null;
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {return false;}
            }
            if(pending.Id!=id)return false;
            AtomicJsonStore.WriteJson(path,pending with {Reviewed=DateTime.UtcNow},UccJson.Web);
            return Open(path,key)==null;
        }
    }
    internal static bool Review(string key,string id)=>Acknowledge(PathFor(key),key,id);
    internal static string? Block(string file)=>For(file) is {} note ? note.Observation+" Open Experience for this game to review before launching." : null;
}
