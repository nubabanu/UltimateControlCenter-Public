using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed record GameDisplayRecipe(string Engine, string Mode, string Arguments, string Reason)
{
    public bool Ready => Arguments.Length != 0;
    internal GameDisplayRecipe Keep(string reason) => this with { Arguments="", Reason=reason };
}

// Only generate session arguments. No registry changes or writes to game or launcher files.
internal static partial class GameDisplayLaunch
{
    internal const string Unknown="Unverified", GoldSrc="GoldSrc", Source="Source",
        Unreal="Unreal Engine 4/5", Unity="Unity";

    // Both routes accept exactly the forms emitted below. Do not mix engine grammars
    // or forward free-form launch options to the Steam client.
    [GeneratedRegex(@"\A(?:-screen-width [1-9][0-9]{0,4} -screen-height [1-9][0-9]{0,4}|-screen-fullscreen 1 -window-mode borderless|-w [1-9][0-9]{0,4} -h [1-9][0-9]{0,4}|-ResX=[1-9][0-9]{0,4} -ResY=[1-9][0-9]{0,4})\z", RegexOptions.CultureInvariant)]
    private static partial Regex DisplayArgs();
    internal static bool ValidArguments(string args) => args.Length is >0 and <100 && DisplayArgs().IsMatch(args);

    internal static GameDisplayRecipe Compose(string engine, AvScreen display, AvProfile policy, bool legacy)
    {
        // Keep the existing saved field name so per-title and per-device overrides survive upgrades.
        string mode=policy.UnityDisplay;
        GameDisplayRecipe Keep(string reason) => new(engine, mode, "", reason);
        if (!policy.Valid()) return Keep("Invalid display policy. Review the saved settings.");
        if (policy.Session=="off") return Keep("Session optimization is off.");
        if (mode=="keep") return Keep("Keep the game's current display settings.");
        if (engine is not (Unity or Source or GoldSrc or Unreal))
            return Keep("No verified display switches for this executable. Set resolution in the game.");
        if (engine==Unity && legacy && mode=="auto")
            return Keep("Legacy Unity profile. Choose Desktop to request the display size explicitly.");
        if (mode=="borderless" && engine!=Unity)
            return Keep("Borderless is not verified for this engine. Select it in the game.");
        if (display.Width is <320 or >65535 || display.Height is <200 or >65535)
            return Keep("Display size unavailable. Check the active Windows display.");
        var (w,h)=GameSessionOptimizer.PixelSize(policy,display);
        if (w>display.Width || h>display.Height)
            return Keep("The requested size exceeds the active display. Choose Desktop or Keep.");
        string args=engine switch
        {
            Unity when mode=="borderless" => "-screen-fullscreen 1 -window-mode borderless",
            Unity => FormattableString.Invariant($"-screen-width {w} -screen-height {h}"),
            GoldSrc or Source => FormattableString.Invariant($"-w {w} -h {h}"),
            Unreal => FormattableString.Invariant($"-ResX={w} -ResY={h}"),
            _ => ""
        };
        if (!ValidArguments(args)) return Keep("Unsupported display arguments.");
        return new(engine,mode,args,display.Simulated
            ? "Simulated display. UCC checks the active display again at launch."
            : "Launch request only. The game may ignore it or remember the chosen size. Verify in game.");
    }

    internal static string Identify(JsonObject card, string file, string root)
    {
        if (GameSessionOptimizer.IsUnity(file)) return Unity;
        string family=card["engine"]?.ToString().ToLowerInvariant()??"";
        string leaf=Path.GetFileName(file).ToLowerInvariant();
        string app=card["steamAppId"]?.ToString()??"";
        // Never send Valve arguments to similarly named tools, SDK mods, or Source 2.
        if (card["verifiedSteamInstall"]?.GetValue<bool>()==true &&
            string.Equals(Path.GetDirectoryName(file),Path.TrimEndingDirectorySeparator(root),StringComparison.OrdinalIgnoreCase))
        {
            if (family=="goldsrc" && app=="70" && leaf=="hl.exe" &&
                File.Exists(Path.Combine(root,"valve","liblist.gam")) && File.Exists(Path.Combine(root,"hw.dll")))
                return GoldSrc;
            string content=(app,leaf) switch
            {
                ("362890","bms.exe") => "bms",
                ("220" or "380" or "420","hl2.exe") => "hl2",
                ("400","hl2.exe") => "portal",
                ("620","portal2.exe") => "portal2",
                _ => ""
            };
            if (family=="source" && content!="" && File.Exists(Path.Combine(root,"bin","engine.dll")) &&
                File.Exists(Path.Combine(root,content,"gameinfo.txt"))) return Source;
        }
        if (family is "unreal" or "unreal4" or "unreal5" or "ue4" or "ue5")
        {
            var platform=Directory.GetParent(file);
            var binaries=platform?.Parent;
            var project=binaries?.Parent;
            if (project?.Parent!=null && platform?.Name is "Win32" or "Win64" &&
                string.Equals(binaries?.Name,"Binaries",StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(Path.Combine(project.FullName,"Content")) &&
                Directory.Exists(Path.Combine(project.Parent.FullName,"Engine")) &&
                (leaf.EndsWith("-shipping.exe",StringComparison.Ordinal) ||
                    leaf==project.Name.ToLowerInvariant()+".exe" && File.Exists(Path.Combine(project.FullName,project.Name+".uproject"))))
                return Unreal;
        }
        return Unknown;
    }

    internal static string? CatalogRestriction(JsonObject card)
    {
        if (card["isInstalled"]?.GetValue<bool>()!=true) return "Game installation is unverified.";
        if (card["isCustomGame"]?.GetValue<bool>()==true || card["isEmulatorRom"]?.GetValue<bool>()==true)
            return "Custom and emulator launch settings take priority.";
        if (card["steamDisplayProtected"]?.GetValue<bool>()==true)
            return "The game profile specifies launch arguments, an exclusion or online protection.";
        if (!string.IsNullOrWhiteSpace(card["steamLaunchOptions"]?.ToString()) ||
            !string.IsNullOrWhiteSpace(card["launchArgs"]?.ToString()))
            return "Existing launch options take priority.";
        string source=card["source"]?.ToString()??"";
        if (source.Equals("Steam",StringComparison.OrdinalIgnoreCase) && card["verifiedSteamInstall"]?.GetValue<bool>()!=true)
            return "Steam installation could not be verified.";
        return null;
    }

    internal static GameDisplayRecipe Preview(JsonObject game, AvScreen selected, AvProfile profile)
    {
        var unavailable=new GameDisplayRecipe(Unknown,profile.UnityDisplay,"","Game executable unavailable.");
        try
        {
            string file=GameStart.Target(game["exe"]?.ToString());
            string root=game["dir"]?.ToString()??"";
            if (file=="" || !Path.IsPathFullyQualified(root) || UniversalPlatformResolver.ShouldSkipSleepingStorage(file) ||
                !file.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(file))
                return unavailable;
            var plan=Compose(Identify(game,file,root),selected,profile,GameSessionOptimizer.IsLegacy(game));
            if (CatalogRestriction(game) is string reason) return plan.Keep(reason);
            if (!plan.Ready) return plan;
            string name=game["name"]?.ToString()??"";
            if (!GameSessionOptimizer.Allowed(name,file)) return plan.Keep("Disabled or excluded in automatic optimization.");
            if (GameIncident.For(file)!=null) return plan.Keep("Review this game's graphics incident before applying settings.");
            if (Wave4SemanticMediaAndHardwareService.DetectAntiCheatProtection(name,null).IsProtected)
                return plan.Keep("Protected game. Keep the existing launch settings.");
            return plan;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or System.Security.SecurityException)
        {
            return unavailable.Keep("Game or profile data could not be verified.");
        }
    }
}
