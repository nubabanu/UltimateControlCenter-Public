using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class GameLauncherInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ShortLabel { get; set; } = "";
    public bool Installed { get; set; }
    public bool Running { get; set; }
    public string ExePath { get; set; } = "";
    public string? InstallDir { get; set; }
    public int? GameCount { get; set; }
    public string CountLabel { get; set; } = "";
    public string StatusNote { get; set; } = "";
    public string OfficialUrl { get; set; } = "";
    public bool SupportsLiveDownloads { get; set; }
}

public sealed class GameLaunchersService
{
    private readonly ProcessRunner _runner;
    private readonly HydraAndSteamService _hydraSteam;

    private sealed record RegEntry(string DisplayName, string InstallLocation, string DisplayIcon);
    private sealed record LauncherDef(
        string Id,
        string Name,
        string ShortLabel,
        string RegPattern,
        string[] ExeNames,
        string[] KnownPaths,
        string[] ProcessNames,
        string OfficialUrl,
        bool SupportsLiveDownloads = false);

    public GameLaunchersService(ProcessRunner runner, HydraAndSteamService hydraSteam)
    {
        _runner = runner;
        _hydraSteam = hydraSteam;
    }

    private static List<LauncherDef> BuildDefs()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var cur = PcProfileManager.Current;

        return new List<LauncherDef>
        {
            new("steam", "Steam", "Steam", @"^Steam$",
                new[] { "steam.exe" },
                new[] { Path.Combine(cur.SteamRoot, "steam.exe"), Path.Combine(pf86, @"Steam\steam.exe"), Path.Combine(pf, @"Steam\steam.exe") },
                new[] { "steam" },
                "https://store.steampowered.com/about/", true),
            new("hydra", "Hydra Neo", "Hydra", @"(?i)^Hydra",
                new[] { "Hydra Neo.exe", "Hydra.exe" },
                new[] { cur.HydraExe, Path.Combine(lad, @"Programs\Hydra Neo\Hydra Neo.exe"), Path.Combine(lad, @"Programs\Hydra\Hydra.exe") },
                new[] { "Hydra Neo", "Hydra" },
                "https://github.com/hydralauncher/hydra/releases"),
            new("playnite", "Playnite", "Playnite", @"(?i)^Playnite",
                new[] { "Playnite.DesktopApp.exe" },
                new[] { Path.Combine(lad, @"Playnite\Playnite.DesktopApp.exe"), Path.Combine(pf, @"Playnite\Playnite.DesktopApp.exe") },
                new[] { "Playnite.DesktopApp", "Playnite.FullscreenApp" },
                "https://playnite.link/"),
            new("gog", "GOG Galaxy", "GOG", @"(?i)^GOG GALAXY",
                new[] { "GalaxyClient.exe" },
                new[] { Path.Combine(pf86, @"GOG Galaxy\GalaxyClient.exe"), Path.Combine(pf, @"GOG Galaxy\GalaxyClient.exe") },
                new[] { "GalaxyClient" },
                "https://www.gog.com/galaxy"),
            new("epic", "Epic Games Launcher", "Epic", @"(?i)^Epic Games Launcher",
                new[] { "EpicGamesLauncher.exe" },
                new[] {
                    Path.Combine(lad, @"Epic Games\Launcher\EpicGamesLauncher.exe"),
                    Path.Combine(pf86, @"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe"),
                    Path.Combine(pf, @"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe")
                },
                new[] { "EpicGamesLauncher" },
                "https://store.epicgames.com/download"),
            new("heroic", "Heroic Games Launcher", "Heroic", @"(?i)^Heroic",
                new[] { "Heroic.exe" },
                new[] { Path.Combine(pf, @"Heroic\Heroic.exe"), Path.Combine(lad, @"Programs\heroic\Heroic.exe") },
                new[] { "Heroic" },
                "https://heroicgameslauncher.com/"),
            new("ea", "EA App", "EA", @"(?i)^EA app$",
                new[] { "EADesktop.exe" },
                new[] { Path.Combine(pf, @"Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe") },
                new[] { "EADesktop" },
                "https://www.ea.com/ea-app"),
            new("ubisoft", "Ubisoft Connect", "Ubisoft", @"(?i)^Ubisoft Connect",
                new[] { "UbisoftConnect.exe", "upc.exe" },
                new[] { Path.Combine(pf86, @"Ubisoft\Ubisoft Game Launcher\UbisoftConnect.exe"), Path.Combine(pf, @"Ubisoft\Ubisoft Game Launcher\UbisoftConnect.exe") },
                new[] { "upc", "UbisoftConnect" },
                "https://ubisoftconnect.com/"),
            new("battlenet", "Battle.net", "Battle.net", @"(?i)^Battle\.net",
                new[] { "Battle.net.exe", "Battle.net Launcher.exe" },
                new[] { Path.Combine(pf86, @"Battle.net\Battle.net.exe"), Path.Combine(pf86, @"Battle.net\Battle.net Launcher.exe") },
                new[] { "Battle.net" },
                "https://www.blizzard.com/apps/battle.net/desktop"),
            new("amazon", "Amazon Games", "Amazon", @"(?i)^Amazon Games",
                new[] { "Amazon Games.exe" },
                new[] { Path.Combine(lad, @"Amazon Games\App\Amazon Games.exe") },
                new[] { "Amazon Games" },
                "https://gaming.amazon.com/"),
            new("rockstar", "Rockstar Games Launcher", "Rockstar", @"(?i)^Rockstar Games Launcher",
                new[] { "Launcher.exe" },
                new[] { Path.Combine(pf, @"Rockstar Games\Launcher\Launcher.exe") },
                new[] { "Launcher", "LauncherPatcher" },
                "https://socialclub.rockstargames.com/rockstar-games-launcher"),
            new("xbox", "Xbox / Game Pass", "Xbox", @"(?i)^Xbox$",
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "XboxPcApp", "XboxApp" },
                "https://www.xbox.com/apps/xbox-app-for-pc")
        };
    }

    private static List<RegEntry> ReadUninstallEntries()
    {
        var list = new List<RegEntry>();
        var roots = new (RegistryKey Hive, string SubKey)[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        };
        foreach (var (hive, sub) in roots)
        {
            try
            {
                using var rk = hive.OpenSubKey(sub);
                if (rk == null) continue;
                foreach (string name in rk.GetSubKeyNames())
                {
                    try
                    {
                        using var sk = rk.OpenSubKey(name);
                        if (sk == null) continue;
                        string dn = (sk.GetValue("DisplayName") as string ?? "").Trim();
                        if (dn.Length == 0) continue;
                        string il = (sk.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                        string di = (sk.GetValue("DisplayIcon") as string ?? "").Trim();
                        list.Add(new RegEntry(dn, il, di));
                    }
                    catch { }
                }
            }
            catch { }
        }
        return list;
    }

    private static string CleanIconExePath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim();
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end > 1) s = s[1..end];
        }
        else
        {
            int comma = s.IndexOf(',');
            if (comma > 0) s = s[..comma];
        }
        return s.Trim();
    }

    private static string ResolveExe(LauncherDef def, List<RegEntry> regEntries)
    {
        foreach (var p in def.KnownPaths)
        {
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                return p;
        }
        var rx = new Regex(def.RegPattern);
        foreach (var entry in regEntries)
        {
            if (!rx.IsMatch(entry.DisplayName)) continue;
            string iconExe = CleanIconExePath(entry.DisplayIcon);
            if (!string.IsNullOrEmpty(iconExe) && iconExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && !iconExe.Contains("unins", StringComparison.OrdinalIgnoreCase)
                && !iconExe.Contains("installer", StringComparison.OrdinalIgnoreCase)
                && File.Exists(iconExe))
            {
                return iconExe;
            }
            if (!string.IsNullOrEmpty(entry.InstallLocation) && Directory.Exists(entry.InstallLocation))
            {
                foreach (var exe in def.ExeNames)
                {
                    string cand = Path.Combine(entry.InstallLocation, exe);
                    if (File.Exists(cand)) return cand;
                }
            }
        }
        return "";
    }

    public static string FindLauncherExe(string id)
    {
        var def = BuildDefs().FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (def == null) return "";
        return ResolveExe(def, ReadUninstallEntries());
    }

    private static bool IsXboxAppInstalled()
    {
        try
        {
            string winApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            // WindowsApps may deny listing; check Appx registration under CurrentUser\Packages instead (always readable)
            using var pkgKey = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (pkgKey != null)
            {
                foreach (string name in pkgKey.GetSubKeyNames())
                {
                    if (name.StartsWith("Microsoft.GamingApp_", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static int CountXboxGames(out string? dir)
    {
        dir = null;
        int total = 0;
        try
        {
            foreach (var drv in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                string xdir = Path.Combine(drv.RootDirectory.FullName, "XboxGames");
                if (!Directory.Exists(xdir)) continue;
                dir ??= xdir;
                foreach (var sub in Directory.EnumerateDirectories(xdir))
                {
                    string leaf = Path.GetFileName(sub);
                    if (leaf.Equals("GameSave", StringComparison.OrdinalIgnoreCase) || leaf.StartsWith(".")) continue;
                    total++;
                }
            }
        }
        catch { }
        return total;
    }

    private static int CountGogGames()
    {
        string dbPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"GOG.com\Galaxy\storage\galaxy-2.0.db");
        if (File.Exists(dbPath))
        {
            try
            {
                using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM InstalledBaseProducts";
                object? val = cmd.ExecuteScalar();
                if (val != null && val != DBNull.Value) return Convert.ToInt32(val);
            }
            catch { }
        }
        try
        {
            using var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
            if (rk != null) return rk.GetSubKeyNames().Length;
        }
        catch { }
        return 0;
    }

    private static int CountEpicGames()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(dir)) return 0;
        try { return Directory.GetFiles(dir, "*.item").Length; } catch { return 0; }
    }

    private static int CountHeroicInstalled()
    {
        string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"heroic\store_cache");
        if (!Directory.Exists(cacheDir)) return 0;
        int total = 0;
        foreach (string fn in new[] { "legendary_install_info.json", "gog_install_info.json", "nile_install_info.json" })
        {
            string p = Path.Combine(cacheDir, fn);
            if (!File.Exists(p)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(p));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("installed", out var arr) && arr.ValueKind == JsonValueKind.Array)
                        total += arr.GetArrayLength();
                    else
                        total += doc.RootElement.EnumerateObject().Count();
                }
            }
            catch { }
        }
        return total;
    }

    private static int CountEaGames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in new[] { @"SOFTWARE\EA Games", @"SOFTWARE\WOW6432Node\EA Games" })
        {
            try
            {
                using var rk = Registry.LocalMachine.OpenSubKey(path);
                if (rk == null) continue;
                foreach (var n in rk.GetSubKeyNames()) names.Add(n);
            }
            catch { }
        }
        return names.Count;
    }

    private static int CountUbisoftGames()
    {
        try
        {
            using var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
            return rk?.GetSubKeyNames().Length ?? 0;
        }
        catch { return 0; }
    }

    private static int CountBattleNetTracked()
    {
        string cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Battle.net\Battle.net.config");
        if (!File.Exists(cfg)) return 0;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
            if (doc.RootElement.TryGetProperty("Games", out var games) && games.ValueKind == JsonValueKind.Object)
                return games.EnumerateObject().Count(p => !p.Name.Equals("battle_net", StringComparison.OrdinalIgnoreCase));
        }
        catch { }
        return 0;
    }

    private static int CountAmazonGames()
    {
        string dbPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Amazon Games\Data\Games\Sql\GameInstallInfo.sqlite");
        if (!File.Exists(dbPath)) return 0;
        try
        {
            using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM DbSet WHERE Installed = 1";
            object? val = cmd.ExecuteScalar();
            if (val != null && val != DBNull.Value) return Convert.ToInt32(val);
        }
        catch { }
        return 0;
    }

    private static int CountRockstarGames()
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Launcher", "Rockstar Games Social Club", "Steam" };
        try
        {
            using var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Rockstar Games");
            if (rk == null) return 0;
            return rk.GetSubKeyNames().Count(n => !skip.Contains(n));
        }
        catch { return 0; }
    }

    private static int? CountPlayniteSnapshot()
    {
        string migrated = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\ucc-migrated-library-snapshot.json");
        string snap = File.Exists(migrated)
            ? migrated
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Playnite\ExtensionsData\ultimate_library_snapshot.json");
        if (!File.Exists(snap)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(snap));
            if (doc.RootElement.ValueKind == JsonValueKind.Array) return doc.RootElement.GetArrayLength();
            if (doc.RootElement.TryGetProperty("games", out var g) && g.ValueKind == JsonValueKind.Array) return g.GetArrayLength();
        }
        catch { }
        return null;
    }

    public object GetAllLaunchersState()
    {
        var defs = BuildDefs();
        var regEntries = ReadUninstallEntries();

        // Single process snapshot for zero overhead
        var runningSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var procPathByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                runningSet.Add(p.ProcessName);
                if (p.ProcessName.Equals("Launcher", StringComparison.OrdinalIgnoreCase))
                {
                    try { procPathByName[p.ProcessName] = p.MainModule?.FileName ?? ""; } catch { }
                }
            }
            catch { }
            finally { p.Dispose(); }
        }

        int steamCount = 0;
        try { steamCount = _hydraSteam.GetSteamLibraryData().ByAppId.Count; } catch { }

        var items = new List<GameLauncherInfo>(defs.Count);
        foreach (var def in defs)
        {
            bool installed;
            string exePath = "";
            string? installDir = null;
            int? count = null;
            string countLabel = "";
            string note = "";

            if (def.Id == "xbox")
            {
                int xbCount = CountXboxGames(out var xbDir);
                installed = IsXboxAppInstalled() || xbCount > 0;
                installDir = xbDir;
                count = xbCount;
                countLabel = xbCount > 0 ? $"{xbCount} installed" : "0 installed";
                note = installed ? "Microsoft Store / Game Pass" : "Xbox PC App not installed";
            }
            else
            {
                exePath = ResolveExe(def, regEntries);
                installed = !string.IsNullOrEmpty(exePath);
                if (installed) installDir = Path.GetDirectoryName(exePath);

                switch (def.Id)
                {
                    case "steam":
                        count = steamCount;
                        countLabel = $"{steamCount} installed";
                        note = "Live download monitor below";
                        break;
                    case "hydra":
                        count = HydraAndSteamService.ActiveHydraSources.Length;
                        countLabel = $"{count} sources";
                        note = "Catalogue & magnet finder below";
                        break;
                    case "playnite":
                        count = CountPlayniteSnapshot();
                        bool retired = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\playnite-retired.flag"));
                        countLabel = retired ? $"{count ?? 0} migrated to UCC" : (count.HasValue ? $"{count} unified" : "Desktop + 4K FS");
                        note = retired ? "Retired (0 MB RAM • Standalone UCC)" : "Aggregates all libraries";
                        break;
                    case "gog":
                        count = CountGogGames();
                        countLabel = $"{count} installed";
                        note = "DRM-free Galaxy library";
                        break;
                    case "epic":
                        count = CountEpicGames();
                        countLabel = $"{count} installed";
                        note = count == 0 ? "No active Epic installs" : "Manifest scan";
                        break;
                    case "heroic":
                        count = CountHeroicInstalled();
                        countLabel = $"{count} installed";
                        note = "Epic / GOG / Amazon alt client";
                        break;
                    case "ea":
                        count = CountEaGames();
                        countLabel = $"{count} installed";
                        note = "Registry install scan";
                        break;
                    case "ubisoft":
                        count = CountUbisoftGames();
                        countLabel = $"{count} installed";
                        note = "Registry install scan";
                        break;
                    case "battlenet":
                        count = CountBattleNetTracked();
                        countLabel = $"{count} tracked";
                        note = "From Battle.net.config";
                        break;
                    case "amazon":
                        count = CountAmazonGames();
                        countLabel = $"{count} installed";
                        note = "Prime Gaming SQLite scan";
                        break;
                    case "rockstar":
                        count = CountRockstarGames();
                        countLabel = $"{count} installed";
                        note = "Registry title scan";
                        break;
                }
            }

            bool running = false;
            if (installed)
            {
                if (def.Id == "rockstar")
                {
                    running = runningSet.Contains("LauncherPatcher")
                        || (procPathByName.TryGetValue("Launcher", out var mp) && mp.Contains("Rockstar", StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    running = def.ProcessNames.Any(n => runningSet.Contains(n));
                }
            }

            items.Add(new GameLauncherInfo
            {
                Id = def.Id,
                Name = def.Name,
                ShortLabel = def.ShortLabel,
                Installed = installed,
                Running = running,
                ExePath = exePath,
                InstallDir = installDir,
                GameCount = count,
                CountLabel = countLabel,
                StatusNote = note,
                OfficialUrl = def.OfficialUrl,
                SupportsLiveDownloads = def.SupportsLiveDownloads
            });
        }

        // Put installed (running first) ahead of not-installed
        var ordered = items
            .OrderByDescending(i => i.Installed)
            .ThenByDescending(i => i.Running)
            .ThenByDescending(i => i.SupportsLiveDownloads)
            .ToList();

        return new
        {
            ok = true,
            installedCount = ordered.Count(i => i.Installed),
            runningCount = ordered.Count(i => i.Running),
            totalCount = ordered.Count,
            hydraSourcesCount = HydraAndSteamService.ActiveHydraSources.Length,
            launchers = ordered
        };
    }

    public object LaunchOrOpen(string id, string mode = "default")
    {
        var def = BuildDefs().FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (def == null) return new { ok = false, message = $"Unknown launcher '{id}'." };

        if (def.Id == "xbox")
        {
            if (IsXboxAppInstalled())
            {
                _runner.LaunchDetached("explorer.exe", @"shell:AppsFolder\Microsoft.GamingApp_8wekyb3d8bbwe!Microsoft.Xbox.App");
                return new { ok = true, message = "Launched Xbox App." };
            }
            _runner.LaunchDetached(def.OfficialUrl);
            return new { ok = true, message = "Xbox App not installed — opened official Xbox download page." };
        }

        string exe = ResolveExe(def, ReadUninstallEntries());
        if (string.IsNullOrEmpty(exe))
        {
            _runner.LaunchDetached(def.OfficialUrl);
            return new { ok = true, message = $"{def.Name} not installed — opened official download page." };
        }

        if (def.Id == "playnite" && mode.Equals("fullscreen", StringComparison.OrdinalIgnoreCase))
        {
            string fsExe = Path.Combine(Path.GetDirectoryName(exe) ?? "", "Playnite.FullscreenApp.exe");
            if (File.Exists(fsExe)) exe = fsExe;
        }

        if (mode.Equals("folder", StringComparison.OrdinalIgnoreCase))
        {
            string? dir = Path.GetDirectoryName(exe);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                _runner.LaunchDetached("explorer.exe", $"\"{dir}\"");
                return new { ok = true, message = $"Opened {def.Name} folder." };
            }
        }

        _runner.LaunchDetached(exe);
        return new { ok = true, message = $"Launched {def.Name}." };
    }
}
