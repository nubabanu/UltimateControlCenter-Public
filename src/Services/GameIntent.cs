using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

// Classify the gameplay goal once for preview, launch and the foreground lease.
// Labels are hints. A per-title override always wins over an inferred style.
public sealed record GameIntent(string Style,string Source,string Goal,string Priority,string Motion,int TimingLimit,string Output)
{
    internal static string LatencyOption(IEnumerable<HardwareAndTvService.AdapterState> adapters)
    {
        var vendors=adapters.Where(x=>x.Code==0 && !string.IsNullOrWhiteSpace(x.Driver)).Select(x=>
            x.Name.Contains("GeForce",StringComparison.OrdinalIgnoreCase)?"NVIDIA Reflex":
            x.Name.Contains("Radeon",StringComparison.OrdinalIgnoreCase)?"AMD Radeon Anti-Lag 2":"")
            .Distinct().ToArray();
        // A hybrid system can render on either GPU. Never infer the game's selection from enumeration order.
        return vendors.Length==1?vendors[0]:"";
    }
    internal static string NameKey(string title) =>
        Regex.Replace(title.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
    private static bool Has(string key,params string[] titles) =>
        titles.Any(t => key == t || key.StartsWith(t+" ",StringComparison.Ordinal));

    internal static string StyleFromTags(IEnumerable<string> input)
    {
        var tags=new HashSet<string>(input.Select(t=>t.Trim()),StringComparer.OrdinalIgnoreCase);
        if(tags.Overlaps(["Souls-like","Soulslike","Souls Like"]))return "souls";
        if(tags.Overlaps(["FPS","Tactical Shooter","Arena Shooter","First-Person Shooter","Third-Person Shooter","Shooter"]))return "shooter";
        if(tags.Overlaps(["Precision Platformer","Fighting","Rhythm","Bullet Hell"]))return "precision";
        if(tags.Overlaps(["Story Rich","Narrative","Cinematic","Visual Novel","Walking Simulator","Story Driven"]))return "story";
        if(tags.Overlaps(["Puzzle","Puzzle-Platformer","Platformer","2D Fighter","Beat 'em up"]))return "precision";
        return "";
    }

    // Imported display names can be paired with unrelated store search results.
    // Only use explicit Steam app records, and only the leading genre tags.
    internal static bool TrustedTagKey(string key) =>
        key.StartsWith("steam_",StringComparison.Ordinal) &&
        uint.TryParse(key.AsSpan(6),System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,out uint id) && id>0;

    private static readonly object CacheLock=new();
    private static Dictionary<string,string> _styles=new(StringComparer.OrdinalIgnoreCase);
    private static (string Path,DateTime Modified) _source;
    private static long _recheck;
    private static string MetadataStyle(string title)
    {
        if(string.IsNullOrWhiteSpace(title))return "";
        lock(CacheLock)
        {
            try
            {
                string path=Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","games-meta-db.json");
                if(_source.Path!=path || Environment.TickCount64>=_recheck)
                {
                    _recheck=Environment.TickCount64+15000;
                    var info=new FileInfo(path);
                    if(!info.Exists || info.Length is 0 or >67108864){_styles.Clear();_source=(path,default);return "";}
                    if(_source!=(path,info.LastWriteTimeUtc))
                    {
                        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                        using var doc=System.Text.Json.JsonDocument.Parse(stream);
                        var next=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                        foreach(var row in doc.RootElement.EnumerateObject())
                        {
                            if(!TrustedTagKey(row.Name))continue;
                            var v=row.Value;
                            if(v.ValueKind!=System.Text.Json.JsonValueKind.Object || !v.TryGetProperty("name",out var name) ||
                                name.ValueKind!=System.Text.Json.JsonValueKind.String || !v.TryGetProperty("tags",out var tags) ||
                                tags.ValueKind!=System.Text.Json.JsonValueKind.Array)continue;
                            string key=name.GetString()!.Trim();
                            string style=StyleFromTags(tags.EnumerateArray().Where(t=>t.ValueKind==System.Text.Json.JsonValueKind.String)
                                .Select(t=>t.GetString()!).Take(8));
                            if(!next.TryAdd(key,style) && next[key]!=style)next[key]="";
                        }
                        _styles=next;
                        _source=(path,info.LastWriteTimeUtc);
                    }
                }
                return _styles.GetValueOrDefault(title.Trim(),"");
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
            { return ""; }
        }
    }

    internal static GameIntent Resolve(AvProfile p,string title,bool competitive,bool legacy,bool unity,AvScreen screen)
    {
        string key=NameKey(title);
        bool souls=Has(key,"lies of p","dark souls","elden ring","sekiro","nioh","lords of the fallen",
            "the surge","mortal shell","remnant","black myth wukong","wo long","demon s souls","bloodborne","code vein",
            "thymesia","salt and sanctuary","blasphemous","hell is us");
        bool shooter=Has(key,"doom","quake","counter strike","half life","ion fury","battlefield","black mesa",
            "dusk","ultrakill","valorant","overwatch","apex legends","call of duty","straftat","sniper elite",
            "titanfall","cruelty squad","prey","destiny","f e a r","halo","quadrilateral cowboy","unreal tournament",
            "atomic heart","nightmare reaper","post void","turbo overkill","no one lives forever","void bastards",
            "bulletstorm","red faction","deceiveinc","system shock","otxo","nuclear throne","skin deep");
        bool story=Has(key,"carto","roadwarden","the book of unwritten tales","life is strange","red dead redemption",
            "the last of us","firewatch","disco elysium","a plague tale","hellblade","detroit become human","the witcher",
            "oxenfree","kentucky route zero","to the moon","what remains of edith finch","alan wake","god of war",
            "cyberpunk 2077","baldur s gate","resident evil","thief gold","spec ops the line","sentience",
            "tacoma","gone home","the roottrees are dead","devotion","no one lives under the lighthouse","neva",
            "a guidebook of babel","alba a wildlife adventure","beholder","between horizons","beyond blue","black book",
            "cassette beasts","child of light","creaks","critters for sale","cyber manhunt","day of the tentacle",
            "detective grimoire","eliza","eternal threads","forgotton anne","gerda","grand theft auto iv","hoa",
            "indika","inmost","impostor factory","ken follett","kingdom come","l a noire","lost words","lost in play",
            "mission it s complicated","no case","observation","oneshot","papetura","persona 5","planescape",
            "purrgatory","quern","rime","signalis","sable","sanitarium","south park","stories untold","subsurface circular",
            "tangle tower","the artful escape","the berlin apartment","the darkest files","the elder scrolls v",
            "the longest journey","the rise of the golden idol","the witness","the talos principle","thief 2","unavowed","va 11 hall a");
        bool precision=Has(key,"linelith","dyo","bleed 2","streets of rage 4","bastion","hollow knight","celeste",
            "fez","cuphead","dead cells","baba is you","missing translation","7 billion humans","star fetchers",
            "a hat in time","animal well","ape out","bionic commando","blazing beaks","blobby volley","braid",
            "capsized","castle crashers","castlevania","cave story","clustertruck","contra","crypt of the necrodancer",
            "cyber shadow","dead as disco","elechead","furi","geometry dash","guacamelee","hades","hi fi rush",
            "hyper light drifter","iconoclasts","islets","just shapes","kero blaster","la mulana","lumines",
            "mark of the ninja","n nplusplus","nplusplus","prince of persia","rain world","rhythm doctor",
            "rivals of aether","river city girls","rogue legacy","samurai gunn","scott pilgrim","shovel knight",
            "sonic mania","sonic adventure","spelunky","super meat boy","the end is nigh","thumper","towerfall","unsighted");
        string meta=p.GameStyle=="auto" && !(souls||shooter||competitive||story||precision)?MetadataStyle(title):"";
        string style=p.GameStyle!="auto"?p.GameStyle:souls?"souls":competitive || shooter?"shooter":
            precision?"precision":story?"story":meta.Length>0?meta:"balanced";
        string source=p.GameStyle!="auto"?"Your override":competitive && !souls?"Competitive profile":
            souls || shooter || precision || story?"Title rule":meta.Length>0?"Library tags":"Balanced fallback";
        int limit=Has(key,"dyo","bleed 2","streets of rage 4","bastion","thief gold","spec ops the line",
            "elden ring","dark souls","sekiro","fez")?60:Has(key,"linelith")?64:Has(key,"quadrilateral cowboy")?63:0;
        string goal=p.Quality!="optimal"?p.Quality:style switch{
            "shooter"=>"high_fps","story"=>"quality",_=>"balanced"};
        string priority=goal switch {
            "quality"=>"Image detail and native resolution",
            "high_fps"=>"Low latency and high frame rate",
            _ when style=="souls"=>"Fast response and even frame times",
            _ when style=="precision"=>"Consistent animation and input timing",
            _=>"Balance image detail and frame pacing"};
        string motion=limit>0?"Respect the title timing limit":legacy?"Preserve legacy engine timing":
            style=="souls"?"Check dodge timing and frame-time spikes":"Compare the same scene before and after";
        string output=p.Session=="off"?"Session off":!unity?"Verify output in game":
            p.UnityDisplay=="keep" || (legacy && p.UnityDisplay=="auto")?"Keep game setting":
            p.UnityDisplay=="1080p"?"1920 × 1080":p.UnityDisplay=="borderless"?"Borderless":
            screen.Width>0 && screen.Height>0?$"{screen.Width} × {screen.Height}":"Display size unavailable";
        return new(style,source,goal,priority,motion,limit,output);
    }
}
