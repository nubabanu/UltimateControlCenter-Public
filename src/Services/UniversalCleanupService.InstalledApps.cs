using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed partial class UniversalCleanupService
{
    private readonly Lock _installedAppsLock = new();
    private InstalledAppsScanDto? _cachedInstalledApps;
    private DateTime _cachedInstalledAppsUtc = DateTime.MinValue;
    private int _cachedUnusedDays = 90;
    private bool _cachedIncludeGames;

    private readonly string _installedAppIgnorePath = Path.Combine(
        ProcessRunner.GameToolsDir, "ControlCenter", "installed-app-ignores.json");

    [GeneratedRegex(@"^(?:Steam App \d+|Uplay Install \d+|\d+_is1)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StoreGameKeyRegex();

    [GeneratedRegex(@"^KB\d{5,9}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsKbUpdateRegex();

    [GeneratedRegex(@"(\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\})", RegexOptions.CultureInvariant)]
    private static partial Regex MsiGuidRegex();

    [GeneratedRegex(@"\bunins\d{3}\.exe\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InnoUninstallerRegex();

    public sealed class InstalledAppItemDto
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "win32"; // win32 | appx
        public string Scope { get; set; } = "Machine"; // Machine | User | Store
        public string Name { get; set; } = "";
        public string Publisher { get; set; } = "";
        public string Version { get; set; } = "";
        public string Category { get; set; } = "normal"; // harmful | bloatware | unused | normal
        public string Severity { get; set; } = "ok"; // critical | warn | info | ok
        public string RiskBadge { get; set; } = "Installed App";
        public string Reason { get; set; } = "";
        public double SizeMb { get; set; }
        public double SizeGb { get; set; }
        public string SizeLabel { get; set; } = "—";
        public string InstalledDate { get; set; } = "";
        public string LastUsedDate { get; set; } = "";
        public string LastUsedSource { get; set; } = "";
        public int? UnusedDays { get; set; }
        public int? InstalledAgeDays { get; set; }
        public bool IsRunningNow { get; set; }
        public bool IsCompanionTool { get; set; }
        public bool IsGameEntry { get; set; }
        public bool HasSilentUninstall { get; set; }
        public bool Ignored { get; set; }
        public string InstallLocation { get; set; } = "";
    }

    public sealed class InstalledAppsSummaryDto
    {
        public int TotalCount { get; set; }
        public int HarmfulCount { get; set; }
        public int BloatwareCount { get; set; }
        public int UnusedCount { get; set; }
        public int CompanionCount { get; set; }
        public int IgnoredCount { get; set; }
        public double TotalSizeGb { get; set; }
        public double HarmfulAndBloatGb { get; set; }
        public double UnusedSizeGb { get; set; }
    }

    public sealed class InstalledAppsScanDto
    {
        public bool Ok { get; set; } = true;
        public string ScannedAt { get; set; } = "";
        public long ScanMs { get; set; }
        public int UnusedThresholdDays { get; set; } = 90;
        public bool IncludeGames { get; set; }
        public InstalledAppsSummaryDto Summary { get; set; } = new();
        public List<InstalledAppItemDto> Apps { get; set; } = new();
    }

    private sealed record BloatSignatureRule(
        string MatchToken,
        string Category, // "harmful" | "bloatware"
        string Severity, // "critical" | "warn"
        string Badge,
        string Reason,
        bool MatchPublisherToo = false,
        string? ExcludeIfContains = null);

    private static readonly BloatSignatureRule[] HarmfulAndBloatRules =
    {
        // ── 1. ACTIVELY HARMFUL: Trial/OEM Antivirus Hooks, Browser Hijackers, PUPs & Fake Optimizers ──
        new("McAfee WebAdvisor", "harmful", "critical", "Browser Hijack / Adware",
            "Injects browser script hooks, hijacks search defaults, and adds background network inspection latency."),
        new("McAfee", "harmful", "warn", "OEM Trial Antivirus Bloat",
            "Pre-installed trial antivirus whose real-time filter driver collides with Windows Defender and slows game shader compilation & loading.", MatchPublisherToo: true),
        new("Norton Game Optimizer", "harmful", "critical", "Harmful Game Booster",
            "Hooks game processes and throttles Windows background threads aggressively, causing frame-time spikes and anti-cheat conflicts."),
        new("Norton 360", "harmful", "warn", "OEM Trial Antivirus Bloat",
            "Heavy background security suite with promo overlays, crypto/backup daemons, and duplicate file-system filter overhead alongside Windows Defender."),
        new("Norton Security", "harmful", "warn", "OEM Trial Antivirus Bloat",
            "Pre-installed security suite adding duplicate kernel file-filter overhead and popup notifications during fullscreen games."),
        new("Norton Utilities", "harmful", "warn", "Aggressive Registry Cleaner",
            "Background cleaner/tuner that runs scheduled telemetry and popup nag screens."),
        new("RAV Endpoint Protection", "harmful", "critical", "Bundled PUP Antivirus",
            "Frequently side-bundled with free installers; runs heavy background scans and conflicts with Windows Defender."),
        new("RAV VPN", "harmful", "warn", "Bundled PUP VPN",
            "Side-bundled VPN daemon that installs persistent network adapters and background tray nagware."),
        new("ReasonLabs", "harmful", "critical", "Bundled PUP Suite",
            "Bundled background security/VPN daemon known for high CPU spikes and intrusive notifications.", MatchPublisherToo: true),
        new("Segurazo", "harmful", "critical", "Fake Antivirus PUP",
            "Known potentially unwanted program (PUP) disguised as an antivirus scanner that degrades disk and CPU performance."),
        new("SANTIVIRUS", "harmful", "critical", "Fake Antivirus PUP",
            "Potentially unwanted background scanner that consumes CPU/RAM and displays false threat warnings."),
        new("ByteFence", "harmful", "critical", "Bundled Adware Scanner",
            "Bundled adware/PUP scanner that injects background services and browser changes."),
        new("Wave Browser", "harmful", "critical", "Browser Hijacker PUP",
            "Ad-injected Chromium fork that registers persistent scheduled tasks and background processes at login."),
        new("OneLaunch", "harmful", "critical", "Desktop Toolbar Adware",
            "Persistent desktop dock/browser hijacker that runs constant Chromium background processes and ads."),
        new("PC App Store", "harmful", "critical", "Adware App Bundler",
            "Potentially unwanted app-store wrapper that runs persistent background updaters and promotional popups."),
        new("Pokki", "harmful", "critical", "OEM Start-Menu Adware",
            "Legacy OEM adware launcher with unpatched background webviews."),
        new("WildTangent", "harmful", "warn", "Pre-Installed OEM Adware Games",
            "Pre-installed OEM casual game portal with background update/telemetry daemons.", MatchPublisherToo: true),
        new("Avast Secure Browser", "harmful", "warn", "Bundled Promo Browser",
            "Side-bundled browser installed alongside free utilities with auto-start background updaters."),
        new("Avast Driver Updater", "harmful", "critical", "Unsafe Driver Nagware",
            "Third-party driver scanner that triggers popup alerts and can install mismatched non-WHQL device drivers."),
        new("Avast Cleanup", "harmful", "warn", "Background Nagware Tuner",
            "Runs persistent background monitoring and promotional popups."),
        new("Avast Free Antivirus", "harmful", "warn", "Duplicate Antivirus Suite",
            "Runs heavy background hooks and promo popups duplicating built-in Windows Defender."),
        new("AVG Secure Browser", "harmful", "warn", "Bundled Promo Browser",
            "Side-bundled browser with persistent background auto-launch hooks."),
        new("AVG TuneUp", "harmful", "warn", "Background Nagware Tuner",
            "Runs constant background process watchers and upsell popups."),
        new("AVG AntiVirus", "harmful", "warn", "Duplicate Antivirus Suite",
            "Duplicates Windows Defender with extra kernel filter drivers and promotional notifications."),
        new("Driver Booster", "harmful", "critical", "Unsafe Third-Party Driver Installer",
            "Can overwrite validated AMD/NVIDIA/Chipset WHQL drivers with incompatible generic packages causing BSODs and stutters."),
        new("Advanced SystemCare", "harmful", "warn", "Aggressive System Cleaner Bloat",
            "Runs constant RAM/registry 'boost' daemons and popup overlays that cause gaming frame-time spikes."),
        new("TotalAV", "harmful", "warn", "Aggressive Scareware Antivirus",
            "Subscription nagware antivirus duplicating Windows Defender."),
        new("PC Protect", "harmful", "critical", "Bundled Scareware Scanner",
            "Aggressive promotional security clone that runs persistent background services."),
        new("WinZip Driver Updater", "harmful", "critical", "Driver Nagware PUP",
            "Potentially unwanted driver scanner that displays fabricated outdated-driver warnings."),

        // ── 2. OEM, PRE-INSTALLED & FPS-DRAINING BLOATWARE (Safe to Remove, Never Flags Razer Synapse!) ──
        new("Razer Cortex", "bloatware", "warn", "FPS-Draining Game Booster",
            "Hooks game launches and toggles process priorities/clipboard caches, often causing 1% low stutter (uninstalling keeps Razer Synapse mouse DPI & keyboard working!).",
            ExcludeIfContains: "Synapse"),
        new("Razer Axon", "bloatware", "info", "Heavy Animated Wallpaper Bloat",
            "Razer animated wallpaper engine that holds dedicated GPU VRAM and background CEF processes."),
        new("Overwolf", "bloatware", "warn", "Heavy CEF Ad-Overlay Daemon",
            "Injects multi-process Chromium overlays and ad video frames into DirectX/Vulkan games, hurting 1% low FPS.",
            ExcludeIfContains: "CurseForge"),
        new("Adobe Genuine Service", "bloatware", "info", "Background Telemetry Daemon",
            "Standalone Adobe background license-check daemon that runs independently even when no Adobe app is open."),
        new("Battlelog Web Plugins", "bloatware", "info", "Obsolete Browser Plugin",
            "Discontinued 2013 NPAPI browser plugin no longer used by modern Battlefield launches."),
        new("ESN Sonar", "bloatware", "info", "Obsolete Browser Voice Plugin",
            "Discontinued 2011 Battlelog browser voice plugin left behind by older Battlefield 3/4 installs."),
        new("Windows 10 Update Assistant", "bloatware", "info", "Obsolete OS Upgrade Helper",
            "Legacy Windows 10 upgrade assistant leftover not needed on Windows 11."),
        new("Windows 10-Update-Assistent", "bloatware", "info", "Obsolete OS Upgrade Helper",
            "Legacy Windows 10 upgrade assistant leftover not needed on Windows 11."),
        new("ASUS Giftbox", "bloatware", "info", "OEM Pre-Installed Promo App",
            "Pre-installed ASUS promotional app bundle suggestion utility."),
        new("MyASUS", "bloatware", "info", "OEM Promo & Telemetry Portal",
            "ASUS consumer support/promo app (not needed on custom desktop builds)."),
        new("MSI Companion", "bloatware", "info", "OEM Overlay Bloat",
            "MSI promotional overlay add-on."),
        new("Norton", "harmful", "warn", "OEM Trial Security Bloat",
            "Norton background security/promo package duplicating built-in Windows Defender.",
            ExcludeIfContains: "Commander"),
        new("HP JumpStarts", "bloatware", "info", "OEM Pre-Installed Promo App",
            "HP promotional onboarding bloatware."),
        new("OMEN Gaming Hub", "bloatware", "warn", "Heavy OEM Booster Bloat",
            "Heavy background telemetry and promotional gaming hub."),
        new("Lenovo Now", "bloatware", "info", "OEM Pre-Installed Promo App",
            "Lenovo promotional onboarding app."),
        new("Lenovo Welcome", "bloatware", "info", "OEM Pre-Installed Promo App",
            "Lenovo promotional welcome wizard."),
        new("Acer JumpStart", "bloatware", "info", "OEM Pre-Installed Promo App",
            "Acer promotional adware notifications."),
        new("Dell Digital Delivery", "bloatware", "info", "OEM Pre-Installed Bloat",
            "Dell pre-installed software delivery background agent."),
        new("ExpressVPN", "bloatware", "info", "Often Pre-Installed OEM Trial VPN",
            "Review if unused: OEM trial VPN service adds a background network tunnel driver."),

        // ── 3. WINDOWS 11 PRE-INSTALLED STORE (APPX) BLOATWARE ──
        new("Clipchamp.Clipchamp", "bloatware", "info", "Windows 11 Pre-Installed Bloat",
            "Pre-installed web-wrapper video editor stub bundled with Windows 11."),
        new("Microsoft.BingNews", "bloatware", "info", "MSN News Feed Bloat",
            "Pre-installed MSN news & ad feed app powering background widget notifications."),
        new("Microsoft.BingWeather", "bloatware", "info", "MSN Weather Bloat",
            "Pre-installed MSN weather app (safe to remove if you check weather in browser/phone)."),
        new("Microsoft.BingFinance", "bloatware", "info", "MSN Finance Bloat",
            "Pre-installed MSN finance/stocks promo app."),
        new("Microsoft.BingSports", "bloatware", "info", "MSN Sports Bloat",
            "Pre-installed MSN sports promo app."),
        new("Microsoft.MicrosoftOfficeHub", "bloatware", "info", "Microsoft 365 Promo Hub",
            "Pre-installed 'Microsoft 365 Copilot' promotional launcher stub (removing this does NOT touch real installed Word/Excel/Office)."),
        new("Microsoft.MicrosoftSolitaireCollection", "bloatware", "info", "Ad-Supported Pre-Installed Game",
            "Pre-installed Windows casual game bundle with video advertisements."),
        new("Microsoft.WindowsFeedbackHub", "bloatware", "info", "Windows Telemetry Feedback App",
            "Microsoft Insider/diagnostic feedback app (safe to remove on gaming PCs)."),
        new("Microsoft.Getstarted", "bloatware", "info", "Windows Tips Promo App",
            "Pre-installed Windows onboarding tips app."),
        new("Microsoft.549981C3F5F10", "bloatware", "info", "Deprecated Cortana Stub",
            "Discontinued legacy Cortana voice assistant stub."),
        new("Microsoft.Microsoft3DViewer", "bloatware", "info", "Legacy 3D Viewer Bloat",
            "Deprecated Windows 10/11 3D model viewer."),
        new("Microsoft.MixedReality.Portal", "bloatware", "info", "Deprecated WMR Portal",
            "Discontinued Windows Mixed Reality headset portal."),
        new("BytedancePte.Ltd.TikTok", "bloatware", "info", "Store Promo Stub",
            "Windows 11 Start-Menu promotional TikTok web wrapper."),
        new("king.com.CandyCrush", "bloatware", "info", "Pre-Installed Promo Game",
            "Pre-installed promotional Candy Crush package."),
        new("Disney.37853FC22B2CE", "bloatware", "info", "Store Promo Stub",
            "Windows 11 Start-Menu promotional Disney+ stub."),
        new("Facebook.Instagram", "bloatware", "info", "Store Promo Stub",
            "Windows 11 Start-Menu promotional Instagram web wrapper."),
        new("Facebook.Facebook", "bloatware", "info", "Store Promo Stub",
            "Windows 11 Start-Menu promotional Facebook web wrapper.")
    };

    private static readonly (string FriendlyTitle, string MatchPrefix)[] RemovableAppxCatalog =
    {
        ("Microsoft Clipchamp (Pre-Installed Video Stub)", "Clipchamp.Clipchamp"),
        ("MSN / Bing News Feed", "Microsoft.BingNews"),
        ("MSN / Bing Weather", "Microsoft.BingWeather"),
        ("MSN / Bing Money & Finance", "Microsoft.BingFinance"),
        ("MSN / Bing Sports", "Microsoft.BingSports"),
        ("Microsoft 365 (Office) Promo Hub", "Microsoft.MicrosoftOfficeHub"),
        ("Microsoft Solitaire Collection", "Microsoft.MicrosoftSolitaireCollection"),
        ("Windows Feedback Hub", "Microsoft.WindowsFeedbackHub"),
        ("Windows Tips (Get Started)", "Microsoft.Getstarted"),
        ("Legacy Cortana Assistant Stub", "Microsoft.549981C3F5F10"),
        ("Microsoft 3D Viewer", "Microsoft.Microsoft3DViewer"),
        ("Windows Mixed Reality Portal", "Microsoft.MixedReality.Portal"),
        ("Phone Link (YourPhone)", "Microsoft.YourPhone"),
        ("Windows Media Player (Zune Music)", "Microsoft.ZuneMusic"),
        ("Movies & TV (Zune Video)", "Microsoft.ZuneVideo"),
        ("TikTok Store App", "BytedancePte.Ltd.TikTok"),
        ("Candy Crush Saga", "king.com.CandyCrush"),
        ("Disney+ Store Stub", "Disney.37853FC22B2CE"),
        ("Instagram Store Stub", "Facebook.Instagram"),
        ("Facebook Store Stub", "Facebook.Facebook")
    };

    private static readonly string[] CompanionToolTokens =
    {
        "Equalizer APO", "HeSuVi", "Voicemeeter", "RivaTuner Statistics Server", "MSI Afterburner",
        "HWiNFO", "CapFrameX", "Special K", "HidHide", "DS4Windows", "OpenRGB", "Nucleus Co-Op",
        "Heroic", "Hydra", "Vortex", "Ludusavi", "qBittorrent", "MPC-HC", "mpv", "VLC media player",
        "Kodi", "Jellyfin", "Qobuz", "LGTV Companion", "Tailscale", "7-Zip", "FFmpeg", "Lemonade"
    };

    private List<InstalledAppItemDto>? _cachedHarmfulFast;
    private DateTime _cachedHarmfulFastUtc = DateTime.MinValue;

    public void InvalidateInstalledAppsCache()
    {
        lock (_installedAppsLock)
        {
            _cachedInstalledApps = null;
            _cachedInstalledAppsUtc = DateTime.MinValue;
            _cachedHarmfulFast = null;
            _cachedHarmfulFastUtc = DateTime.MinValue;
        }
    }

    private HashSet<string> LoadInstalledAppIgnores()
    {
        try
        {
            if (File.Exists(_installedAppIgnorePath))
            {
                var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_installedAppIgnorePath));
                if (list != null) return new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveInstalledAppIgnores(HashSet<string> set)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_installedAppIgnorePath)!);
            File.WriteAllText(_installedAppIgnorePath, JsonSerializer.Serialize(set.OrderBy(x => x).ToList(), UccJson.Indented), new UTF8Encoding(false));
        }
        catch { }
    }

    public object SetInstalledAppIgnore(string appId, bool ignored)
    {
        string clean = (appId ?? "").Trim();
        if (string.IsNullOrEmpty(clean))
            return new { ok = false, message = "App ID is required." };

        var set = LoadInstalledAppIgnores();
        if (clean == "*" && !ignored)
        {
            set.Clear();
            SaveInstalledAppIgnores(set);
            InvalidateInstalledAppsCache();
            return new { ok = true, ignoredIds = Array.Empty<string>(), message = "Restored all ignored apps to active bloatware & unused checks." };
        }

        if (ignored) set.Add(clean);
        else set.Remove(clean);
        SaveInstalledAppIgnores(set);
        InvalidateInstalledAppsCache();
        return new
        {
            ok = true,
            appId = clean,
            ignored,
            ignoredIds = set.OrderBy(x => x).ToList(),
            message = ignored
                ? "Marked app as Intentional Keep — excluded from bloatware/unused warnings."
                : "Restored app to active bloatware & unused checks."
        };
    }

    /// <summary>
    /// Ultra-fast (&lt;5 ms, cached, zero disk I/O or process-module probing) registry signature check used by System Doctor
    /// &amp; Home Command Deck to surface actively harmful installed software (McAfee, Norton, WebAdvisor, RAV, OneLaunch, Wave Browser, Driver Booster).
    /// </summary>
    public List<InstalledAppItemDto> GetActiveHarmfulInstalledAppsFast()
    {
        lock (_installedAppsLock)
        {
            if (_cachedHarmfulFast != null && (DateTime.UtcNow - _cachedHarmfulFastUtc).TotalMinutes < 5)
                return _cachedHarmfulFast;
        }

        var found = new List<InstalledAppItemDto>();
        try
        {
            var ignores = LoadInstalledAppIgnores();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hives = new (string HiveTag, string Scope, RegistryKey Root, string SubPath)[]
            {
                ("hklm64", "Machine", Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                ("hklm32", "Machine", Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                ("hkcu", "User", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall")
            };

            foreach (var (hiveTag, scope, rootKey, subPath) in hives)
            {
                try
                {
                    using var uninstRoot = rootKey.OpenSubKey(subPath);
                    if (uninstRoot == null) continue;
                    foreach (var keyName in uninstRoot.GetSubKeyNames())
                    {
                        if (string.IsNullOrWhiteSpace(keyName)) continue;
                        string appId = $"win32:{hiveTag}:{keyName}";
                        if (ignores.Contains(appId)) continue;

                        using var sk = uninstRoot.OpenSubKey(keyName);
                        if (sk == null) continue;
                        string displayName = (sk.GetValue("DisplayName")?.ToString() ?? "").Trim();
                        if (string.IsNullOrEmpty(displayName)) continue;
                        if (TryReadInt(sk.GetValue("SystemComponent")) == 1) continue;

                        string publisher = (sk.GetValue("Publisher")?.ToString() ?? "").Trim();
                        var (cat, sev, badge, reason) = EvaluateBloatSignature(displayName, publisher, keyName);
                        if (cat != "harmful") continue;

                        if (IsProtectedEssentialSoftware(displayName, publisher, keyName, ""))
                            continue;
                        if (!seen.Add(NormKey(displayName)))
                            continue;

                        long estKb = TryReadLong(sk.GetValue("EstimatedSize"));
                        double sizeMb = estKb > 0 ? Math.Round(estKb / 1024.0, 1) : 0;
                        found.Add(new InstalledAppItemDto
                        {
                            Id = appId,
                            Kind = "win32",
                            Scope = scope,
                            Name = displayName,
                            Publisher = publisher,
                            Version = (sk.GetValue("DisplayVersion")?.ToString() ?? "").Trim(),
                            Category = cat,
                            Severity = sev,
                            RiskBadge = badge,
                            Reason = reason,
                            SizeMb = sizeMb,
                            SizeGb = Math.Round(sizeMb / 1024.0, 2)
                        });
                    }
                }
                catch { }
            }
        }
        catch { }

        var ordered = found
            .OrderByDescending(a => a.Severity == "critical" ? 1 : 0)
            .ThenByDescending(a => a.SizeMb)
            .ToList();

        lock (_installedAppsLock)
        {
            _cachedHarmfulFast = ordered;
            _cachedHarmfulFastUtc = DateTime.UtcNow;
        }
        return ordered;
    }

    public Task<InstalledAppsScanDto> ScanInstalledAppsAsync(bool forceRefresh = false, int unusedThresholdDays = 90, bool includeGames = false)
    {
        int clampedDays = Math.Clamp(unusedThresholdDays, 30, 730);
        return Task.Run(() => ScanInstalledAppsCore(clampedDays, includeGames, forceRefresh));
    }

    private InstalledAppsScanDto ScanInstalledAppsCore(int unusedThresholdDays, bool includeGames, bool forceRefresh)
    {
        lock (_installedAppsLock)
        {
            if (!forceRefresh
                && _cachedInstalledApps != null
                && _cachedUnusedDays == unusedThresholdDays
                && _cachedIncludeGames == includeGames
                && (DateTime.UtcNow - _cachedInstalledAppsUtc).TotalMinutes < 5)
            {
                return _cachedInstalledApps;
            }
        }

        var sw = Stopwatch.StartNew();
        var sizeProbeBudget = Stopwatch.StartNew();
        var nowUtc = DateTime.UtcNow;
        var ignores = LoadInstalledAppIgnores();

        // 1. Snapshot currently running process names via zero-exception NT process table (never touch MainModule on system processes!)
        var runningNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var procs = Process.GetProcesses();
        try
        {
            foreach (var p in procs)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(p.ProcessName))
                        runningNames.Add(p.ProcessName);
                }
                catch { }
            }
        }
        finally
        {
            foreach (var p in procs) { try { p.Dispose(); } catch { } }
        }

        // 2. Snapshot configured game vault roots (<0.1 ms, zero multi-drive game discovery stall!)
        var gameVaultRoots = new List<string>();
        try
        {
            var prof = PcProfileManager.Current;
            if (!string.IsNullOrWhiteSpace(prof.PrimaryGameVault) && prof.PrimaryGameVault.Length >= 4)
                gameVaultRoots.Add(prof.PrimaryGameVault.TrimEnd('\\') + "\\");
            foreach (var ev in prof.ExtraGameVaults ?? new List<string>())
            {
                if (!string.IsNullOrWhiteSpace(ev) && ev.Length >= 4)
                    gameVaultRoots.Add(ev.TrimEnd('\\') + "\\");
            }
        }
        catch { }

        // 3. Read Windows UserAssist ROT13 execution timestamps + HKCU AppCompat Store (<4 ms native registry!)
        var activityByPathOrToken = ReadUserActivityTimestampsFast();

        // 4. Enumerate Win32 Uninstall hives (HKLM 64, HKLM 32, HKCU)
        var rawItems = new List<InstalledAppItemDto>();
        var seenDedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var hives = new (string HiveTag, string Scope, RegistryKey Root, string SubPath)[]
        {
            ("hklm64", "Machine", Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            ("hklm32", "Machine", Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            ("hkcu", "User", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall")
        };

        foreach (var (hiveTag, scope, rootKey, subPath) in hives)
        {
            try
            {
                using var uninstRoot = rootKey.OpenSubKey(subPath);
                if (uninstRoot == null) continue;

                foreach (var keyName in uninstRoot.GetSubKeyNames())
                {
                    if (string.IsNullOrWhiteSpace(keyName)) continue;
                    using var sk = uninstRoot.OpenSubKey(keyName);
                    if (sk == null) continue;

                    string displayName = (sk.GetValue("DisplayName")?.ToString() ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(displayName)) continue;

                    int sysComp = TryReadInt(sk.GetValue("SystemComponent"));
                    if (sysComp == 1) continue;

                    string parentKey = sk.GetValue("ParentKeyName")?.ToString() ?? "";
                    string releaseType = sk.GetValue("ReleaseType")?.ToString() ?? "";
                    if (!string.IsNullOrWhiteSpace(parentKey)) continue;
                    if (releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase)
                        || releaseType.Contains("Hotfix", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string uninstStr = (sk.GetValue("UninstallString")?.ToString() ?? "").Trim();
                    string quietStr = (sk.GetValue("QuietUninstallString")?.ToString() ?? "").Trim();
                    int noRemove = TryReadInt(sk.GetValue("NoRemove"));
                    if (noRemove == 1 || (string.IsNullOrEmpty(uninstStr) && string.IsNullOrEmpty(quietStr)))
                        continue;

                    string publisher = (sk.GetValue("Publisher")?.ToString() ?? "").Trim();
                    string version = (sk.GetValue("DisplayVersion")?.ToString() ?? "").Trim();
                    string installLoc = CleanPathToken(sk.GetValue("InstallLocation")?.ToString());
                    string displayIcon = CleanIconExePath(sk.GetValue("DisplayIcon")?.ToString());
                    string installDateRaw = (sk.GetValue("InstallDate")?.ToString() ?? "").Trim();
                    long estKb = TryReadLong(sk.GetValue("EstimatedSize"));

                    if (IsProtectedEssentialSoftware(displayName, publisher, keyName, installLoc))
                        continue;

                    bool isGame = IsLikelyGameUninstallEntry(keyName, displayName, publisher, installLoc, uninstStr, gameVaultRoots);
                    if (isGame && !includeGames)
                        continue;

                    string dedupKey = $"{NormKey(displayName)}|{NormKey(version)}";
                    if (!seenDedup.Add(dedupKey)) continue;

                    string appId = $"win32:{hiveTag}:{keyName}";
                    var dto = BuildEvaluatedAppDto(
                        appId: appId,
                        kind: "win32",
                        scope: scope,
                        keyOrPkgName: keyName,
                        displayName: displayName,
                        publisher: publisher,
                        version: version,
                        installLocation: installLoc,
                        displayIconPath: displayIcon,
                        installDateRaw: installDateRaw,
                        estimatedSizeKb: estKb,
                        hasSilent: !string.IsNullOrEmpty(quietStr)
                                   || MsiGuidRegex().IsMatch(uninstStr)
                                   || InnoUninstallerRegex().IsMatch(uninstStr),
                        isGameEntry: isGame,
                        ignored: ignores.Contains(appId),
                        unusedThresholdDays: unusedThresholdDays,
                        nowUtc: nowUtc,
                        runningNames: runningNames,
                        activityMap: activityByPathOrToken,
                        sizeProbeBudget: sizeProbeBudget);

                    rawItems.Add(dto);
                }
            }
            catch { }
        }

        // 5. Enumerate Removable Windows 11 Store (Appx) Bloatware (<6 ms registry read, zero PowerShell!)
        try
        {
            using var appxRoot = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (appxRoot != null)
            {
                var seenFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pkgFullName in appxRoot.GetSubKeyNames())
                {
                    if (string.IsNullOrWhiteSpace(pkgFullName)
                        || pkgFullName.Contains("_split.", StringComparison.OrdinalIgnoreCase)
                        || pkgFullName.Contains(" neutral_", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var matchCat = RemovableAppxCatalog.FirstOrDefault(c =>
                        pkgFullName.StartsWith(c.MatchPrefix + "_", StringComparison.OrdinalIgnoreCase));
                    if (string.IsNullOrEmpty(matchCat.MatchPrefix))
                        continue;
                    if (!seenFamilies.Add(matchCat.MatchPrefix))
                        continue;

                    using var pk = appxRoot.OpenSubKey(pkgFullName);
                    string pkgRootFolder = CleanPathToken(pk?.GetValue("PackageRootFolder")?.ToString());
                    string ver = ExtractAppxVersion(pkgFullName);
                    string appId = $"appx:{pkgFullName}";

                    var dto = BuildEvaluatedAppDto(
                        appId: appId,
                        kind: "appx",
                        scope: "Store",
                        keyOrPkgName: pkgFullName,
                        displayName: matchCat.FriendlyTitle,
                        publisher: matchCat.MatchPrefix.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ? "Microsoft Store (Pre-Installed)" : "Windows Store Partner",
                        version: ver,
                        installLocation: pkgRootFolder,
                        displayIconPath: "",
                        installDateRaw: "",
                        estimatedSizeKb: 0,
                        hasSilent: true,
                        isGameEntry: false,
                        ignored: ignores.Contains(appId),
                        unusedThresholdDays: unusedThresholdDays,
                        nowUtc: nowUtc,
                        runningNames: runningNames,
                        activityMap: activityByPathOrToken,
                        sizeProbeBudget: sizeProbeBudget);

                    rawItems.Add(dto);
                }
            }
        }
        catch { }

        // Sort: Actively Harmful first -> Bloatware -> Long-Unused -> Largest Size -> Name
        var ordered = rawItems
            .OrderBy(a => a.Ignored ? 1 : 0)
            .ThenBy(a => CategorySortRank(a.Category))
            .ThenByDescending(a => a.UnusedDays ?? -1)
            .ThenByDescending(a => a.SizeMb)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var activeNonIgnored = ordered.Where(a => !a.Ignored).ToList();
        var summary = new InstalledAppsSummaryDto
        {
            TotalCount = ordered.Count,
            HarmfulCount = activeNonIgnored.Count(a => a.Category == "harmful"),
            BloatwareCount = activeNonIgnored.Count(a => a.Category == "bloatware"),
            UnusedCount = activeNonIgnored.Count(a => a.Category == "unused"),
            CompanionCount = ordered.Count(a => a.IsCompanionTool),
            IgnoredCount = ordered.Count(a => a.Ignored),
            TotalSizeGb = Math.Round(ordered.Sum(a => a.SizeMb) / 1024.0, 2),
            HarmfulAndBloatGb = Math.Round(activeNonIgnored.Where(a => a.Category is "harmful" or "bloatware").Sum(a => a.SizeMb) / 1024.0, 2),
            UnusedSizeGb = Math.Round(activeNonIgnored.Where(a => a.Category == "unused").Sum(a => a.SizeMb) / 1024.0, 2)
        };

        sw.Stop();
        var result = new InstalledAppsScanDto
        {
            Ok = true,
            ScannedAt = DateTime.Now.ToString("HH:mm:ss"),
            ScanMs = sw.ElapsedMilliseconds,
            UnusedThresholdDays = unusedThresholdDays,
            IncludeGames = includeGames,
            Summary = summary,
            Apps = ordered
        };

        lock (_installedAppsLock)
        {
            _cachedInstalledApps = result;
            _cachedInstalledAppsUtc = DateTime.UtcNow;
            _cachedUnusedDays = unusedThresholdDays;
            _cachedIncludeGames = includeGames;
        }
        return result;
    }

    private static int CategorySortRank(string cat) => cat switch
    {
        "harmful" => 0,
        "bloatware" => 1,
        "unused" => 2,
        _ => 3
    };

    public static bool IsProtectedEssentialSoftware(string displayName, string publisher, string keyName, string installLocation)
    {
        string n = (displayName ?? "").Trim();
        string p = (publisher ?? "").Trim();
        string k = (keyName ?? "").Trim();
        if (string.IsNullOrEmpty(n)) return true;

        if (WindowsKbUpdateRegex().IsMatch(k) || WindowsKbUpdateRegex().IsMatch(n))
            return true;

        // Core Runtimes, Compilers, SDKs & Redistributables
        if (n.Contains("Microsoft Visual C++", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Visual Studio", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Microsoft .NET", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Windows App Runtime", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Windows Software Development Kit", StringComparison.OrdinalIgnoreCase)
            || n.Contains("WebView2 Runtime", StringComparison.OrdinalIgnoreCase)
            || n.Contains("DirectX", StringComparison.OrdinalIgnoreCase)
            || n.Contains("OpenAL", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Vulkan Run Time", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Vulkan SDK", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Microsoft XNA", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Microsoft Update Health Tools", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Windows PC Health Check", StringComparison.OrdinalIgnoreCase))
            return true;

        // Hardware Drivers & Core Vendor Silicon Suites (Razer Synapse kept safe while Razer Cortex is NOT protected!)
        if (n.Equals("AMD Software", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("AMD Chipset", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("AMD Install Manager", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("AMD Ryzen Master", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("NVIDIA Graphics Driver", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("NVIDIA HD Audio", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("NVIDIA PhysX", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("NVIDIA USBC", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("NVIDIA FrameView", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Intel(R) ", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Realtek ", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Razer Synapse", StringComparison.OrdinalIgnoreCase)
            || n.Contains("ViGEmBus", StringComparison.OrdinalIgnoreCase)
            || n.Contains("HidHide", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Equalizer APO", StringComparison.OrdinalIgnoreCase))
            return true;

        // Protect Ultimate Control Center, Primary Store Launchers, Password Vaults & Dev Tooling
        if (n.Contains("Ultimate Control Center", StringComparison.OrdinalIgnoreCase)
            || n.Equals("Steam", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("1Password", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Bitwarden", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("KeePass", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Antigravity", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Microsoft Edge", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Windows Driver Package", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(installLocation) && UniversalPlatformResolver.IsInsideWindowsSystemDirectory(installLocation))
            return true;

        _ = p;
        return false;
    }

    private static bool IsLikelyGameUninstallEntry(
        string keyName,
        string displayName,
        string publisher,
        string installLocation,
        string uninstallString,
        List<string> gameVaultRoots)
    {
        if (StoreGameKeyRegex().IsMatch(keyName))
            return true;
        if (publisher.Equals("GOG.com", StringComparison.OrdinalIgnoreCase))
            return true;
        if (uninstallString.Contains(@"\GOG Galaxy\Games\", StringComparison.OrdinalIgnoreCase)
            || uninstallString.Contains("goggame-", StringComparison.OrdinalIgnoreCase)
            || uninstallString.Contains(@"steam.exe"" steam://uninstall/", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var root in gameVaultRoots)
        {
            if ((!string.IsNullOrWhiteSpace(installLocation) && (installLocation.TrimEnd('\\') + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(uninstallString) && uninstallString.Contains(root, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            string normLoc = installLocation.TrimEnd('\\');
            if (normLoc.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase)
                || normLoc.Contains(@"\Epic Games\", StringComparison.OrdinalIgnoreCase)
                || normLoc.Contains(@"\Ubisoft Game Launcher\games\", StringComparison.OrdinalIgnoreCase))
                return true;

            try
            {
                if (Directory.Exists(normLoc)
                    && !UniversalPlatformResolver.ShouldSkipSleepingStorage(normLoc)
                    && (File.Exists(Path.Combine(normLoc, "UnityPlayer.dll"))
                        || File.Exists(Path.Combine(normLoc, "steam_api64.dll"))
                        || File.Exists(Path.Combine(normLoc, "steam_api.dll"))
                        || File.Exists(Path.Combine(normLoc, "goggame.sdb"))))
                    return true;
            }
            catch { }
        }

        _ = displayName;
        return false;
    }

    public static bool IsCompanionAppName(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return false;
        foreach (var tok in CompanionToolTokens)
        {
            if (displayName.Contains(tok, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static (string Category, string Severity, string Badge, string Reason) EvaluateBloatSignature(
        string displayName,
        string publisher,
        string keyOrPackageName)
    {
        string n = displayName ?? "";
        string p = publisher ?? "";
        string k = keyOrPackageName ?? "";

        foreach (var rule in HarmfulAndBloatRules)
        {
            if (!string.IsNullOrEmpty(rule.ExcludeIfContains)
                && (n.Contains(rule.ExcludeIfContains, StringComparison.OrdinalIgnoreCase)
                    || k.Contains(rule.ExcludeIfContains, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            bool hit = n.Contains(rule.MatchToken, StringComparison.OrdinalIgnoreCase)
                       || k.Contains(rule.MatchToken, StringComparison.OrdinalIgnoreCase)
                       || (rule.MatchPublisherToo && p.Contains(rule.MatchToken, StringComparison.OrdinalIgnoreCase));
            if (hit)
                return (rule.Category, rule.Severity, rule.Badge, rule.Reason);
        }

        return ("normal", "ok", "Installed App", "");
    }

    private static InstalledAppItemDto BuildEvaluatedAppDto(
        string appId,
        string kind,
        string scope,
        string keyOrPkgName,
        string displayName,
        string publisher,
        string version,
        string installLocation,
        string displayIconPath,
        string installDateRaw,
        long estimatedSizeKb,
        bool hasSilent,
        bool isGameEntry,
        bool ignored,
        int unusedThresholdDays,
        DateTime nowUtc,
        HashSet<string> runningNames,
        Dictionary<string, DateTime> activityMap,
        Stopwatch sizeProbeBudget)
    {
        bool isCompanion = IsCompanionAppName(displayName);
        var (sigCat, sigSev, sigBadge, sigReason) = EvaluateBloatSignature(displayName, publisher, keyOrPkgName);

        // Size calculation: prefer registry EstimatedSize (KB), fallback to bounded quick folder probe capped to 220 ms total across scan
        double sizeMb = estimatedSizeKb > 0 ? Math.Round(estimatedSizeKb / 1024.0, 1) : 0;
        if (sizeMb <= 0
            && sizeProbeBudget.ElapsedMilliseconds < 220
            && !string.IsNullOrEmpty(installLocation)
            && Directory.Exists(installLocation)
            && !UniversalPlatformResolver.ShouldSkipSleepingStorage(installLocation))
        {
            var (bytes, _, _) = FastMeasureDirectoryBounded(installLocation, maxMs: 25, maxFiles: 3000);
            if (bytes > 0) sizeMb = Math.Round(bytes / 1048576.0, 1);
        }
        double sizeGb = Math.Round(sizeMb / 1024.0, 2);
        string sizeLabel = sizeMb >= 1024.0
            ? $"{sizeGb.ToString("0.00", CultureInfo.InvariantCulture)} GB"
            : (sizeMb >= 1.0 ? $"{sizeMb.ToString("0.0", CultureInfo.InvariantCulture)} MB" : "—");

        // Parse InstallDate (yyyyMMdd) or fallback to directory/icon creation/write date (ignoring pre-2015 linker epoch artifacts)
        DateTime? installedUtc = TryParseRegistryInstallDateUtc(installDateRaw);
        if (installedUtc == null)
        {
            try
            {
                DateTime? fallbackDt = null;
                if (!string.IsNullOrEmpty(installLocation) && Directory.Exists(installLocation))
                    fallbackDt = Directory.GetLastWriteTimeUtc(installLocation);
                else if (!string.IsNullOrEmpty(displayIconPath) && File.Exists(displayIconPath))
                    fallbackDt = File.GetLastWriteTimeUtc(displayIconPath);

                if (fallbackDt.HasValue && fallbackDt.Value.Year >= 2016)
                    installedUtc = fallbackDt;
            }
            catch { }
        }
        if (installedUtc.HasValue && (installedUtc.Value.Year < 2015 || installedUtc.Value > nowUtc.AddDays(2)))
            installedUtc = null;

        int? installedAgeDays = installedUtc.HasValue
            ? Math.Max(0, (int)Math.Floor((nowUtc - installedUtc.Value).TotalDays))
            : null;

        // Check if currently running right now (fast stem match against zero-exception runningNames set)
        bool runningNow = false;
        if (!string.IsNullOrEmpty(displayIconPath))
        {
            string iconStem = Path.GetFileNameWithoutExtension(displayIconPath);
            if (!string.IsNullOrEmpty(iconStem) && iconStem.Length >= 3 && !iconStem.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && runningNames.Contains(iconStem))
                runningNow = true;
        }
        if (!runningNow)
        {
            string cleanStem = displayName.Split(' ', '(')[0].Trim();
            if (cleanStem.Length >= 4 && runningNames.Contains(cleanStem))
                runningNow = true;
        }

        // Match last-used execution timestamp from Windows UserAssist / BAM / AppCompat
        DateTime? lastUsedUtc = null;
        string lastUsedSrc = "";
        if (runningNow)
        {
            lastUsedUtc = nowUtc;
            lastUsedSrc = "Running Now";
        }
        else
        {
            if (!string.IsNullOrEmpty(displayIconPath) && activityMap.TryGetValue(displayIconPath, out var dtIcon))
            {
                lastUsedUtc = dtIcon;
                lastUsedSrc = "Windows UserAssist";
            }
            if (!string.IsNullOrEmpty(installLocation))
            {
                string locPrefix = installLocation.TrimEnd('\\') + "\\";
                foreach (var kv in activityMap)
                {
                    if (kv.Key.StartsWith(locPrefix, StringComparison.OrdinalIgnoreCase)
                        && (!lastUsedUtc.HasValue || kv.Value > lastUsedUtc.Value))
                    {
                        lastUsedUtc = kv.Value;
                        lastUsedSrc = "Windows UserAssist";
                    }
                }
            }
            // Match Squirrel / Electron auto-updating apps (e.g. Discord\app-1.0.x\Discord.exe) by canonical executable leaf name
            string appStem = displayName.Split(' ', '(', '-')[0].Trim();
            if (appStem.Length >= 4)
            {
                string leafExe = "\\" + appStem + ".exe";
                foreach (var kv in activityMap)
                {
                    if (kv.Key.EndsWith(leafExe, StringComparison.OrdinalIgnoreCase)
                        && (!lastUsedUtc.HasValue || kv.Value > lastUsedUtc.Value))
                    {
                        lastUsedUtc = kv.Value;
                        lastUsedSrc = "Windows UserAssist";
                    }
                }
            }
            if (kind == "appx" && !string.IsNullOrEmpty(keyOrPkgName))
            {
                int us = keyOrPkgName.IndexOf('_');
                string pkgPrefix = us > 0 ? keyOrPkgName[..us] : keyOrPkgName;
                foreach (var kv in activityMap)
                {
                    if (kv.Key.Contains(pkgPrefix, StringComparison.OrdinalIgnoreCase)
                        && (!lastUsedUtc.HasValue || kv.Value > lastUsedUtc.Value))
                    {
                        lastUsedUtc = kv.Value;
                        lastUsedSrc = "Windows Store Launch";
                    }
                }
            }
        }

        int? unusedDays = null;
        if (runningNow)
        {
            unusedDays = 0;
        }
        else if (lastUsedUtc.HasValue)
        {
            unusedDays = Math.Max(0, (int)Math.Floor((nowUtc - lastUsedUtc.Value).TotalDays));
            // If updated/reinstalled more recently than last launch, take the newer date conservatively
            if (installedAgeDays.HasValue && installedAgeDays.Value < unusedDays.Value)
                unusedDays = installedAgeDays.Value;
        }
        else if (installedAgeDays.HasValue)
        {
            unusedDays = installedAgeDays.Value;
            lastUsedSrc = "Install Date (Never Launched via Explorer)";
        }

        string finalCat = sigCat;
        string finalSev = sigSev;
        string finalBadge = sigBadge;
        string finalReason = sigReason;

        if (finalCat == "normal")
        {
            if (!runningNow
                && !isCompanion
                && unusedDays.HasValue
                && unusedDays.Value >= unusedThresholdDays
                && (!installedAgeDays.HasValue || installedAgeDays.Value >= unusedThresholdDays))
            {
                finalCat = "unused";
                finalSev = unusedDays.Value >= 180 ? "warn" : "info";
                finalBadge = $"Unused {unusedDays.Value}d";
                finalReason = lastUsedUtc.HasValue
                    ? $"Last opened {unusedDays.Value} days ago ({lastUsedUtc.Value:yyyy-MM-dd}) — uninstall to reclaim space if you no longer use it."
                    : $"Installed {unusedDays.Value} days ago with no recent Windows UserAssist launch activity.";
            }
            else if (isCompanion)
            {
                finalBadge = "Companion Tool";
                finalReason = "Integrated with Ultimate Control Center features (keep unless replacing).";
            }
            else if (runningNow)
            {
                finalBadge = "Active Now";
                finalReason = "Currently running in your active Windows session.";
            }
        }

        return new InstalledAppItemDto
        {
            Id = appId,
            Kind = kind,
            Scope = scope,
            Name = displayName,
            Publisher = publisher,
            Version = version,
            Category = finalCat,
            Severity = finalSev,
            RiskBadge = finalBadge,
            Reason = finalReason,
            SizeMb = sizeMb,
            SizeGb = sizeGb,
            SizeLabel = sizeLabel,
            InstalledDate = installedUtc?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            LastUsedDate = runningNow ? "Active Now" : (lastUsedUtc?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""),
            LastUsedSource = lastUsedSrc,
            UnusedDays = unusedDays,
            InstalledAgeDays = installedAgeDays,
            IsRunningNow = runningNow,
            IsCompanionTool = isCompanion,
            IsGameEntry = isGameEntry,
            HasSilentUninstall = hasSilent,
            Ignored = ignored,
            InstallLocation = installLocation
        };
    }

    public static string DecodeRot13(string input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        return string.Create(input.Length, input, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                if (c is >= 'A' and <= 'Z')
                    span[i] = (char)(((c - 'A' + 13) % 26) + 'A');
                else if (c is >= 'a' and <= 'z')
                    span[i] = (char)(((c - 'a' + 13) % 26) + 'a');
                else
                    span[i] = c;
            }
        });
    }

    private static Dictionary<string, DateTime> ReadUserActivityTimestampsFast()
    {
        var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var nowMax = DateTime.UtcNow.AddDays(2);
        var minValid = new DateTime(2015, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        string pf64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);

        string ExpandKnownFolderGuids(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw[0] != '{') return raw;
            int close = raw.IndexOf('}');
            if (close <= 1) return raw;
            string guid = raw[..(close + 1)];
            string rest = raw[(close + 1)..];
            string? mapped = guid.ToUpperInvariant() switch
            {
                "{6D809377-6AF0-444B-8957-A3773F02200E}" => pf64,
                "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}" => pf86,
                "{F38BF404-1D43-42F2-9305-67DE0B28FC23}" => winDir,
                "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}" => sys32,
                _ => null
            };
            return !string.IsNullOrEmpty(mapped) ? mapped.TrimEnd('\\') + rest : raw;
        }

        string[] uaGuids =
        {
            "{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}", // Executable launches
            "{F4E57C4B-2036-45F0-A9AB-443BCFE33D9F}"  // Shortcut launches
        };

        foreach (var g in uaGuids)
        {
            try
            {
                using var ck = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{g}\Count");
                if (ck == null) continue;
                foreach (var valName in ck.GetValueNames())
                {
                    if (ck.GetValue(valName) is not byte[] bytes || bytes.Length < 68) continue;
                    long ft = BitConverter.ToInt64(bytes, 60);
                    if (ft <= 129000000000000000L || ft >= 160000000000000000L) continue;
                    DateTime dt = DateTime.FromFileTimeUtc(ft);
                    if (dt < minValid || dt > nowMax) continue;

                    string decoded = ExpandKnownFolderGuids(DecodeRot13(valName).Trim());
                    if (string.IsNullOrWhiteSpace(decoded)) continue;
                    if (!map.TryGetValue(decoded, out var prev) || dt > prev)
                        map[decoded] = dt;
                }
            }
            catch { }
        }

        // Supplement with Windows BAM (Background Activity Moderator) per-user execution timestamps if readable
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            string? sid = id.User?.Value;
            if (!string.IsNullOrEmpty(sid))
            {
                using var bamKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings\{sid}");
                if (bamKey != null)
                {
                    foreach (var valName in bamKey.GetValueNames())
                    {
                        if (bamKey.GetValue(valName) is not byte[] bytes || bytes.Length < 8) continue;
                        long ft = BitConverter.ToInt64(bytes, 0);
                        if (ft <= 129000000000000000L || ft >= 160000000000000000L) continue;
                        DateTime dt = DateTime.FromFileTimeUtc(ft);
                        if (dt < minValid || dt > nowMax) continue;
                        if (!map.TryGetValue(valName, out var prev) || dt > prev)
                            map[valName] = dt;
                    }
                }
            }
        }
        catch { }

        return map;
    }

    public static (string FileName, string Arguments) BuildSafeWin32UninstallExecution(
        string uninstallString,
        string quietUninstallString,
        bool preferSilent)
    {
        string raw = (preferSilent && !string.IsNullOrWhiteSpace(quietUninstallString))
            ? quietUninstallString.Trim()
            : (uninstallString ?? "").Trim();

        if (string.IsNullOrWhiteSpace(raw))
            return ("", "");

        // Normalize MSI /I{GUID} -> /X{GUID} so Windows Installer actually uninstalls instead of opening Modify/Repair
        var msiMatch = MsiGuidRegex().Match(raw);
        if (msiMatch.Success && raw.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            string guid = msiMatch.Groups[1].Value;
            string msiArgs = preferSilent
                ? $"/X{guid} /qb-! /norestart"
                : $"/X{guid} /norestart";
            return ("msiexec.exe", msiArgs);
        }

        var (exe, args) = SplitExecutableAndArguments(raw);
        if (string.IsNullOrEmpty(exe))
            return ("", "");

        // Append non-blocking progress flag for standard Inno Setup unins000.exe when preferSilent is requested
        if (preferSilent
            && string.IsNullOrWhiteSpace(quietUninstallString)
            && InnoUninstallerRegex().IsMatch(exe)
            && !args.Contains("/SILENT", StringComparison.OrdinalIgnoreCase)
            && !args.Contains("/VERYSILENT", StringComparison.OrdinalIgnoreCase))
        {
            args = (args + " /SILENT /SUPPRESSMSGBOXES /NORESTART").Trim();
        }

        return (exe, args);
    }

    public static (string Exe, string Args) SplitExecutableAndArguments(string commandLine)
    {
        string s = (commandLine ?? "").Trim();
        if (string.IsNullOrEmpty(s)) return ("", "");

        if (s[0] == '"')
        {
            int endQuote = s.IndexOf('"', 1);
            if (endQuote > 1)
                return (s[1..endQuote].Trim(), s[(endQuote + 1)..].Trim());
        }

        int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
        {
            int cut = exeIdx + 4;
            if (cut == s.Length || char.IsWhiteSpace(s[cut]))
                return (s[..cut].Trim(), s[cut..].Trim());
        }

        int sp = s.IndexOf(' ');
        return sp > 0 ? (s[..sp].Trim(), s[(sp + 1)..].Trim()) : (s, "");
    }

    public async Task<object> UninstallInstalledAppsAsync(List<string>? appIds, bool preferSilent = true)
    {
        var ids = (appIds ?? new List<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (ids.Count == 0)
            return new { ok = false, message = "Select at least one installed app or bloatware item to uninstall." };

        if (PcProfileManager.PortableIsolatedMode)
        {
            return new
            {
                ok = true,
                simulated = true,
                uninstalledCount = ids.Count,
                failedCount = 0,
                logs = ids.Select(id => $"Simulated safe uninstall of '{id}' in isolated test mode.").ToList(),
                message = $"Simulated safe uninstall of {ids.Count} app(s) in isolated mode."
            };
        }

        var logs = new List<string>();
        int succeeded = 0, failed = 0;

        foreach (var id in ids)
        {
            if (id.StartsWith("appx:", StringComparison.OrdinalIgnoreCase))
            {
                string pkgFull = id["appx:".Length..].Trim();
                var (ok, msg) = await UninstallStoreAppxSafeAsync(pkgFull);
                if (ok) succeeded++; else failed++;
                logs.Add(msg);
            }
            else if (id.StartsWith("win32:", StringComparison.OrdinalIgnoreCase))
            {
                var parts = id.Split(':', 3);
                if (parts.Length < 3)
                {
                    failed++;
                    logs.Add($"Invalid app identifier '{id}'.");
                    continue;
                }
                var (ok, msg) = await UninstallWin32RegistryAppSafeAsync(parts[1], parts[2], preferSilent);
                if (ok) succeeded++; else failed++;
                logs.Add(msg);
            }
            else
            {
                failed++;
                logs.Add($"Unsupported app identifier '{id}'.");
            }
        }

        InvalidateInstalledAppsCache();
        return new
        {
            ok = succeeded > 0 && failed == 0,
            partialOk = succeeded > 0,
            uninstalledCount = succeeded,
            failedCount = failed,
            logs,
            message = logs.Count > 0 ? string.Join(" • ", logs.Take(4)) : "Uninstall finished."
        };
    }

    private static async Task<(bool Ok, string Message)> UninstallStoreAppxSafeAsync(string packageFullName)
    {
        if (string.IsNullOrWhiteSpace(packageFullName)
            || packageFullName.IndexOfAny(new[] { '\'', '"', ';', '`', '$', '|', '&', '\r', '\n' }) >= 0)
        {
            return (false, "Rejected malformed Windows Store package name.");
        }

        // Verify the package exists in HKCU AppModel Repository and matches our removable catalog
        bool allowed = RemovableAppxCatalog.Any(c =>
            packageFullName.StartsWith(c.MatchPrefix + "_", StringComparison.OrdinalIgnoreCase));
        if (!allowed)
            return (false, $"Safety Guard: Store package '{packageFullName}' is protected from removal.");

        using (var checkKey = Registry.CurrentUser.OpenSubKey(
            $@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages\{packageFullName}"))
        {
            if (checkKey == null)
                return (true, $"Store package '{packageFullName}' is already removed.");
        }

        string tempScript = Path.Combine(Path.GetTempPath(), $"ucc-rm-appx-{Guid.NewGuid():N}.ps1");
        try
        {
            string scriptBody = $"$ErrorActionPreference = 'Stop'\r\nRemove-AppxPackage -Package '{packageFullName}'\r\n";
            await File.WriteAllTextAsync(tempScript, scriptBody, new UTF8Encoding(false));

            using var proc = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{tempScript}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            });
            if (proc == null)
                return (false, $"Could not start PowerShell to remove '{packageFullName}'.");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await proc.WaitForExitAsync(cts.Token);
            string err = (await proc.StandardError.ReadToEndAsync()).Trim();
            if (proc.ExitCode == 0)
            {
                UnifiedChangeLedger.RecordChange(
                    feature: "App Uninstaller",
                    target: packageFullName,
                    beforeValue: "Installed (Windows Store)",
                    afterValue: "Uninstalled via Remove-AppxPackage");
                return (true, $"Uninstalled Windows Store bloatware '{packageFullName.Split('_')[0]}'!");
            }
            return (false, $"Could not remove '{packageFullName.Split('_')[0]}': {(string.IsNullOrEmpty(err) ? $"Exit {proc.ExitCode}" : err)}");
        }
        catch (Exception ex)
        {
            return (false, $"Appx removal error: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tempScript)) File.Delete(tempScript); } catch { }
        }
    }

    private static async Task<(bool Ok, string Message)> UninstallWin32RegistryAppSafeAsync(
        string hiveTag,
        string subKeyName,
        bool preferSilent)
    {
        if (string.IsNullOrWhiteSpace(subKeyName) || subKeyName.Contains('\\') || subKeyName.Contains('/'))
            return (false, "Invalid registry uninstall key.");

        (RegistryKey Root, string BasePath) target = hiveTag.ToLowerInvariant() switch
        {
            "hklm64" => (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            "hklm32" => (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            "hkcu" => (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            _ => default
        };
        if (target.Root == null)
            return (false, $"Unknown registry hive '{hiveTag}'.");

        string displayName;
        string publisher;
        string installLoc;
        string uninstStr;
        string quietStr;
        using (var sk = target.Root.OpenSubKey($@"{target.BasePath}\{subKeyName}"))
        {
            if (sk == null)
                return (true, $"'{subKeyName}' is already uninstalled.");

            displayName = (sk.GetValue("DisplayName")?.ToString() ?? subKeyName).Trim();
            publisher = (sk.GetValue("Publisher")?.ToString() ?? "").Trim();
            installLoc = CleanPathToken(sk.GetValue("InstallLocation")?.ToString());
            uninstStr = (sk.GetValue("UninstallString")?.ToString() ?? "").Trim();
            quietStr = (sk.GetValue("QuietUninstallString")?.ToString() ?? "").Trim();
        }

        if (IsProtectedEssentialSoftware(displayName, publisher, subKeyName, installLoc))
            return (false, $"Safety Guard: '{displayName}' is a protected driver, runtime, or core system component and cannot be uninstalled.");

        var (exe, args) = BuildSafeWin32UninstallExecution(uninstStr, quietStr, preferSilent);
        if (string.IsNullOrEmpty(exe))
            return (false, $"No valid uninstaller command found in registry for '{displayName}'.");

        // Politely ask any running user-session windows inside InstallLocation to close before running uninstaller
        if (!string.IsNullOrEmpty(installLoc) && Directory.Exists(installLoc) && installLoc.Length > 10
            && !UniversalPlatformResolver.IsInsideWindowsSystemDirectory(installLoc))
        {
            PoliteCloseProcessesInDirectory(installLoc);
        }

        try
        {
            Process? proc = null;
            bool elevatedPrompt = false;
            try
            {
                proc = Process.Start(new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = true,
                    WorkingDirectory = (!string.IsNullOrEmpty(installLoc) && Directory.Exists(installLoc))
                        ? installLoc
                        : Environment.GetFolderPath(Environment.SpecialFolder.System)
                });
            }
            catch (Win32Exception wex) when (wex.NativeErrorCode == 740) // ERROR_ELEVATION_REQUIRED
            {
                elevatedPrompt = true;
                proc = Process.Start(new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = true,
                    Verb = "runas"
                });
            }

            if (proc == null)
                return (false, $"Could not launch uninstaller for '{displayName}'.");

            using (proc)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(75));
                try
                {
                    await proc.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return (true, $"Launched uninstaller wizard for '{displayName}' — complete any remaining prompt on screen.");
                }

                // Check whether the Uninstall registry key is now gone (strongest proof of complete removal!)
                using var afterKey = target.Root.OpenSubKey($@"{target.BasePath}\{subKeyName}");
                bool keyRemoved = afterKey == null;

                if (keyRemoved || proc.ExitCode is 0 or 3010 or 1641)
                {
                    UnifiedChangeLedger.RecordChange(
                        feature: "App Uninstaller",
                        target: displayName,
                        beforeValue: "Installed",
                        afterValue: $"Uninstalled ({Path.GetFileName(exe)}{(elevatedPrompt ? ", UAC" : "")})");
                    string rebootNote = proc.ExitCode is 3010 or 1641 ? " (will finish cleanup on next reboot)" : "";
                    return (true, keyRemoved
                        ? $"Uninstalled '{displayName}' cleanly{rebootNote}!"
                        : $"Uninstaller for '{displayName}' completed{rebootNote} (refresh in a few seconds if background helper is finishing).");
                }

                return (false, $"Uninstaller for '{displayName}' exited with code {proc.ExitCode} (cancelled or requires manual confirmation).");
            }
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            return (false, $"UAC prompt cancelled for '{displayName}' — app was not modified.");
        }
        catch (Exception ex)
        {
            return (false, $"Uninstall failed for '{displayName}': {ex.Message}");
        }
    }

    private static void PoliteCloseProcessesInDirectory(string installDir)
    {
        string prefix = installDir.TrimEnd('\\') + "\\";
        var procs = Process.GetProcesses();
        try
        {
            foreach (var p in procs)
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    string? fn = p.MainModule?.FileName;
                    if (string.IsNullOrEmpty(fn) || !fn.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (p.MainWindowHandle != IntPtr.Zero)
                        p.CloseMainWindow();
                }
                catch { }
            }
        }
        finally
        {
            foreach (var p in procs) { try { p.Dispose(); } catch { } }
        }
    }

    private static int TryReadInt(object? val)
    {
        if (val == null) return 0;
        try { return Convert.ToInt32(val, CultureInfo.InvariantCulture); }
        catch { return 0; }
    }

    private static long TryReadLong(object? val)
    {
        if (val == null) return 0;
        try { return Convert.ToInt64(val, CultureInfo.InvariantCulture); }
        catch { return 0; }
    }

    private static string CleanPathToken(string? raw)
    {
        string s = (raw ?? "").Trim().Trim('"').Trim();
        if (string.IsNullOrWhiteSpace(s)) return "";
        try { return Path.GetFullPath(s).TrimEnd('\\'); }
        catch { return s.TrimEnd('\\'); }
    }

    private static string CleanIconExePath(string? raw)
    {
        string s = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(s)) return "";
        int comma = s.LastIndexOf(',');
        if (comma > 3 && s[(comma + 1)..].Trim().All(c => c == '-' || char.IsDigit(c)))
            s = s[..comma];
        s = s.Trim().Trim('"').Trim();
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? CleanPathToken(s) : "";
    }

    private static DateTime? TryParseRegistryInstallDateUtc(string? raw)
    {
        string s = (raw ?? "").Trim();
        if (s.Length == 8 && DateTime.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
            return dt;
        return null;
    }

    private static string ExtractAppxVersion(string packageFullName)
    {
        var parts = (packageFullName ?? "").Split('_');
        return parts.Length >= 2 ? parts[1] : "";
    }
}
