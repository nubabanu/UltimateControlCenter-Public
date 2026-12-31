using System.Text.Json;

namespace UltimateControlCenter.Services;

// Keep observations separate from a diagnosis. Never put this owner's history in a shared build.
internal static class GameIncident
{
    internal sealed record Entry(string Key,string Id,DateTime When,string Observation,DateTime? Reviewed=null);
    private static readonly Lock Gate=new();
    private static string PathFor(string key)
    {
        if(!key.StartsWith("game-",StringComparison.Ordinal) || key.Length!=29 || !key.Skip(5).All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Unknown game identity.");
        return Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","av-recovery","incidents",key+".json");
    }
    internal static Entry? Open(string path,string key)
    {
        if(!File.Exists(path))return null;
        try
        {
            var entry=JsonSerializer.Deserialize<Entry>(File.ReadAllText(path),UccJson.Web);
            if(entry!=null && entry.Key==key && Guid.TryParseExact(entry.Id,"N",out var id) && id!=Guid.Empty &&
                !string.IsNullOrWhiteSpace(entry.Observation) && entry.When.Kind==DateTimeKind.Utc &&
                entry.When>DateTime.UnixEpoch && entry.When<=DateTime.UtcNow.AddMinutes(5) &&
                (entry.Reviewed==null || entry.Reviewed.Value.Kind==DateTimeKind.Utc &&
                 entry.Reviewed>=entry.When && entry.Reviewed<=DateTime.UtcNow.AddMinutes(5)))
                return entry.Reviewed==null ? entry : null;
        }
        catch { }
        return new(key,"",default,"Incident history could not be read. Check the local recovery file.");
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
            if(string.IsNullOrEmpty(id) || pending==null || pending.Id!=id)return false;
            AtomicJsonStore.WriteJson(path,pending with {Reviewed=DateTime.UtcNow},UccJson.Web);
            return Open(path,key)==null;
        }
    }
    internal static bool Review(string key,string id)=>Acknowledge(PathFor(key),key,id);
    internal static string? Block(string file)=>For(file) is {} note ? note.Observation+" Open Experience for this game to review before launching." : null;
}
