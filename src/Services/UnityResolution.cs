using Microsoft.Win32;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed record UnityValue(string Name,int Original,int Target);
public sealed record UnityProposal(string Location,UnityValue[] Values,string Revision,bool Backup,string? Status=null);

public static partial class UnityResolution
{
    private static readonly Lock Gate=new();
    private sealed record Journal(string Location,UnityValue[] Values);
    [GeneratedRegex(@"^Screenmanager Resolution (Width|Height|Use Native)_h[0-9]+$",RegexOptions.CultureInvariant)]
    private static partial Regex NativeKey();
    public static bool SafeName(string name)=>!string.IsNullOrWhiteSpace(name) && name.Length<=160 && name is not ("." or "..")
        && !name.Any(c=>char.IsControl(c) || c is '/' or '\\' or ':');
    private static string BackupFile(string file)=>Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","av-recovery",
        CinemaAndSystemService.AvKey("game",file)+".json");
    public static UnityProposal? Inspect(string file,AvProfile profile,AvScreen screen,string action="inspect",string? token=null)
    {
        if(!profile.Valid() || !OperatingSystem.IsWindows())return null;
        string? dir=Path.GetDirectoryName(file);
        if(string.IsNullOrWhiteSpace(dir))return null;
        string info=Path.Combine(dir,Path.GetFileNameWithoutExtension(file)+"_Data","app.info");
        if(new FileInfo(info) is not {Exists:true,Length:>0 and <4096})return null;
        var id=File.ReadLines(info).Take(2).Select(x=>x.Trim()).ToArray();
        if(id.Length!=2 || !id.All(SafeName))return null;
        return Process(file,@"Software\"+string.Join('\\',id),profile,screen,action,token);
    }

    private static UnityProposal? Process(string file,string location,AvProfile profile,AvScreen screen,string action,string? token)
    {
        lock(Gate)
        {
            bool writing=action is "unity-apply" or "unity-restore";
            using var k=Registry.CurrentUser.OpenSubKey(location,writable:writing);
            if(k==null)return null;
            var size=GameSessionOptimizer.PixelSize(profile,screen);
            string backup=BackupFile(file);
            var prior=File.Exists(backup)?JsonSerializer.Deserialize<Journal>(File.ReadAllText(backup),UccJson.Web):null;
            bool edit=profile.UnityDisplay is "desktop" or "1080p";
            var before=new List<UnityValue>();
            foreach(string key in k.GetValueNames().Order(StringComparer.Ordinal))
            {
                var m=NativeKey().Match(key);
                if(!m.Success || k.GetValueKind(key)!=RegistryValueKind.DWord || k.GetValue(key) is not int v)continue;
                int next=m.Groups[1].Value switch
                {
                    "Width"=>size.Width, "Height"=>size.Height, _=>profile.UnityDisplay=="desktop"?1:0
                };
                before.Add(new(key,v,edit?next:v));
            }
            if(before.Count<2 || !before.Any(x=>x.Name.Contains("Width_",StringComparison.Ordinal)) ||
                !before.Any(x=>x.Name.Contains("Height_",StringComparison.Ordinal)) ||
                before.Select(v=>v.Name.Split("_h")[0]).Distinct().Count()!=before.Count)return null;
            string revision=AtomicJsonStore.ComputeSha256Hex(JsonSerializer.SerializeToUtf8Bytes(new{file,location,before,prior,screen},UccJson.Web));
            UnityProposal Result(string? status)
            {
                var shown=prior?.Location==location && prior.Values!=null
                    ? before.Select(v=>new UnityValue(v.Name,v.Original,prior.Values.FirstOrDefault(b=>b.Name==v.Name)?.Original??v.Original)).ToArray()
                    : before.ToArray();
                return new(location,shown,revision,prior!=null,status);
            }
            if(!writing && action!="unity-keep")return Result(null);
            if(token!=revision)return Result("stale-preview");
            if(action=="unity-keep")
            {
                if(prior?.Location!=location || prior.Values==null)return Result("restore-conflict");
                File.Move(backup,backup+"."+Guid.NewGuid().ToString("N")+".kept");
                return new(location,[..before],revision,false,"kept-current");
            }
            if(action=="unity-restore")
            {
                if(prior?.Location!=location || prior.Values==null || !prior.Values.All(x=>before.Any(b=>b.Name==x.Name &&
                    (b.Original==x.Target || b.Original==x.Original))))return Result("restore-conflict");
                Write(k,prior.Values,true);
                File.Delete(backup);
                return new(location,prior.Values,revision,false,"restored");
            }
            if(prior!=null)return Result("restore-first");
            var changed=before.Where(v=>v.Original!=v.Target).ToArray();
            if(changed.Length==0)return Result("unchanged");
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            AtomicJsonStore.WriteJson(backup,new Journal(location,changed),UccJson.Web);
            try{Write(k,changed,false);}
            catch
            {
                try{Write(k,changed,true);}catch{ /* The recovery journal is retained for retry. */ }
                throw;
            }
            return new(location,[..before],revision,true,"verified");
        }
    }

    private static void Write(RegistryKey key,UnityValue[] values,bool restore)
    {
        foreach(var v in values)
        {
            if(!NativeKey().IsMatch(v.Name) || key.GetValueKind(v.Name)!=RegistryValueKind.DWord ||
                key.GetValue(v.Name) is not int current || (current!=v.Original && (!restore || current!=v.Target)))
                throw new IOException("Unity setting changed after preview.");
            int value=restore?v.Original:v.Target;
            key.SetValue(v.Name,value,RegistryValueKind.DWord);
            if(key.GetValue(v.Name) is not int final || final!=value)throw new IOException("Unity setting verification failed.");
        }
    }
}
