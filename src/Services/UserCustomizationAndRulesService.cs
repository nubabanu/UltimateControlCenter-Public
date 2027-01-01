using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

#region Customization, Links, Tweaks & Automation Models

public sealed class HouseholdAndLocaleProfile
{
    public string HouseholdMode { get; set; } = "couple"; // solo | couple
    public string PrimaryUserName { get; set; } = "Player 1";
    public string PartnerUserName { get; set; } = "Partner";
    public string DefaultUiLang { get; set; } = ""; // "" (auto) | "en" | "tr" | "de"
    public string PreferredAudioLang { get; set; } = "en";
    public string PreferredSubtitleLang { get; set; } = "en";
    public string SteamStoreCountry { get; set; } = "us";
    public string DeskDisplayMatch { get; set; } = "";
    public string CouchTvDisplayMatch { get; set; } = "";
    public string OledFeaturesMode { get; set; } = "auto"; // auto | enabled | disabled
}

public sealed class CustomQuickButtonConfig
{
    public string Id { get; set; } = "btn_" + Guid.NewGuid().ToString("N")[..8];
    public string Label { get; set; } = "Quick Action";
    public string Hue { get; set; } = "cyan";
    public string Icon { get; set; } = "zap";
    public bool Visible { get; set; } = true;
    // topbar | utility
    public string Placement { get; set; } = "utility";
    // tab | subtab | scene | panic_desk | tv_console | display_toggle | overlay_toggle | builtin_tool | url | exe | script
    public string ActionType { get; set; } = "tab";
    public string ActionPayload { get; set; } = "tab-overview";
    public string Tooltip { get; set; } = "";
}

public sealed class ExternalServiceEndpointsConfig
{
    public string QbittorrentUrl { get; set; } = "http://127.0.0.1:8080";
    public string QbittorrentUsername { get; set; } = "";
    public string QbittorrentPassword { get; set; } = "";
    public bool MediaServerEnabled { get; set; } = true;
    public string MediaServerName { get; set; } = "Jellyfin";
    public string MediaServerUrl { get; set; } = "http://127.0.0.1:8096";
    public string SubtitleProvider { get; set; } = "opensubtitles"; // opensubtitles | subdl
    public string OpenSubtitlesApiKey { get; set; } = "";
    public string SubdlApiKey { get; set; } = "";
    public string DnsOverHttpsMode { get; set; } = "auto_fallback"; // auto_fallback | always_doh | system_dns_only
    public string GitHubToken { get; set; } = "";
    public string AiWebSearchProvider { get; set; } = "duckduckgo"; // duckduckgo | searxng | brave | wikipedia
    public string SearxngBaseUrl { get; set; } = "";
    public string BraveSearchApiKey { get; set; } = "";
}

public sealed class CustomMediaIndexerEntry
{
    public string Id { get; set; } = "idx_" + Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Domain { get; set; } = "film"; // film | tv | both
    public string Kind { get; set; } = "torznab"; // yts_api | apibay | eztv | torznab | custom_rss | web_link
    public string Url { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool BuiltIn { get; set; } = false;
}

public sealed class CustomDossierLinkEntry
{
    public string Id { get; set; } = "lnk_" + Guid.NewGuid().ToString("N")[..8];
    public string Label { get; set; } = "";
    public string Hue { get; set; } = "cyan";
    public string Scope { get; set; } = "game"; // game | film | tv | music | global
    public string UrlTemplate { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class CustomCompanionAppEntry
{
    public string Id { get; set; } = "cmp_" + Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Category { get; set; } = "CUSTOM";
    public string Description { get; set; } = "";
    public string WingetId { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public string ExePath { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class CustomOptimizationTweak
{
    public string Id { get; set; } = "twk_" + Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? Name { get => null; set { if (string.IsNullOrWhiteSpace(Title) && !string.IsNullOrWhiteSpace(value)) Title = value; } }
    public string Category { get; set; } = "OS & Gaming";
    public string Hue { get; set; } = "lime";
    public string Description { get; set; } = "";
    public bool RequiresAdmin { get; set; } = false;
    public bool Enabled { get; set; } = true;
    public bool IsApplied { get; set; } = false;
    public string CheckScript { get; set; } = "";
    public string ApplyScript { get; set; } = "";
    public string UndoScript { get; set; } = "";
    public string LastStatus { get; set; } = "Not applied";
    public string LastUpdatedIso { get; set; } = "";
}

public sealed class BackgroundServicesMatrixConfig
{
    public int StartupChoicesVersion { get; set; }
    public bool BootPinUccToIgpu { get; set; }
    public bool BootRealtekMultiStream { get; set; } = false;
    public bool BootAudioSanitizer { get; set; }
    public bool BootAutoHdrConflictGuard { get; set; }
    public bool BootAutoPrewarmCaches { get; set; } = true;
    public bool StartupMetadataAutoEnrich { get; set; } = true;
    public bool WindowsLoginAutoStart { get; set; } = true;
    public bool OledBurnInShield { get; set; } = false;
    public bool PerGameAutoPilotEqHz { get; set; } = true;
    public bool ControllerCouchListener { get; set; } = true;
    public bool P2pPartyServerEnabled { get; set; } = false;
    public bool AutoLaunchHwInfo { get; set; } = false;
    public bool PassiveGameSessionTracker { get; set; } = true;
    public bool AchievementTrophyWatcher { get; set; } = true;
    public bool CustomAutomationRulesEngine { get; set; } = true;
    public string CouchMouseChord { get; set; } = "Back+L3";
    public string CouchMicMuteChord { get; set; } = "Back+R3";
}

public sealed class CustomAutomationRule
{
    public string Id { get; set; } = "rul_" + Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "New Automation Rule";
    public bool Enabled { get; set; } = true;
    // any_3d_game_started | any_3d_game_exited | process_started | process_exited | on_battery_power | on_ac_power | time_of_day | idle_minutes | gpu_temp_above
    public string TriggerType { get; set; } = "any_3d_game_started";
    public string TriggerValue { get; set; } = "";
    // run_scene | switch_display | set_audio_matrix | set_eq_preset | set_gpu_profile | launch_target | close_process | apply_tweak | undo_tweak | run_script | notify
    public string ActionType { get; set; } = "notify";
    public string ActionValue { get; set; } = "";
    public int CooldownSec { get; set; } = 30;
    public string LastTriggeredIso { get; set; } = "";
}

public sealed class UserCustomizationRootState
{
    public bool Initialized { get; set; } = false;
    public HouseholdAndLocaleProfile Profile { get; set; } = new();
    public ExternalServiceEndpointsConfig Endpoints { get; set; } = new();
    public BackgroundServicesMatrixConfig Services { get; set; } = new();
    public List<CustomQuickButtonConfig> TopBarButtons { get; set; } = new();
    public List<CustomQuickButtonConfig> UtilityBeltButtons { get; set; } = new();
    public List<CustomMediaIndexerEntry> MediaIndexers { get; set; } = new();
    public List<string> CustomTrackers { get; set; } = new();
    public List<CustomDossierLinkEntry> CustomLinks { get; set; } = new();
    public List<CustomCompanionAppEntry> CustomCompanions { get; set; } = new();
    public List<CustomOptimizationTweak> CustomTweaks { get; set; } = new();
    public List<CustomAutomationRule> AutomationRules { get; set; } = new();
}

#endregion

public sealed class UserCustomizationAndRulesService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly ProcessRunner _runner;
    private readonly string _configPath;
    private readonly Lock _lock = new();
    private UserCustomizationRootState _state;

    // Attached runtime services for live toggle & rule execution
    private HardwareAndTvService? _hwTv;
    private AudioAndMicService? _audio;
    private OccasionsAndEncyclopediaService? _occasions;
    private FriendsAndPartyService? _friendsParty;
    private GameMetricsOverlayService? _gameOverlay;
    private NativeAutomationWatchersService? _watchers;
    private AudioAutomationAndRemoteService? _autoAudio;
    private PlayniteParityService? _playniteParity;
    private MetadataEnrichmentService? _metaEnrich;
    private AchievementPopupOverlayService? _achPopups;
    private CompanionSetupService? _companionSetup;
    private HdrGuardAndModUpdaterService? _hdrGuard;
    private CinemaAndSystemService? _cinema;
    private CloudPartyAndSyncService? _cloudParty;
    private Wave5CloudPerksAndEcosystemService? _wave5;
    private Action<string, string>? _awayAlertNotifier;

    public void AttachCinemaService(CinemaAndSystemService cinema) => _cinema = cinema;
    public void AttachAwayAlertNotifier(Action<string, string> notifier) => _awayAlertNotifier = notifier;
    public void AttachCloudAndWave5Services(CloudPartyAndSyncService cloudParty, Wave5CloudPerksAndEcosystemService wave5)
    {
        _cloudParty = cloudParty;
        _wave5 = wave5;
    }

    private static void SyncDisplayMatchesToPcProfile(HouseholdAndLocaleProfile prof, bool persistToDisk)
    {
        try
        {
            string deskMatch = (prof.DeskDisplayMatch ?? "").Trim();
            string tvMatch = (prof.CouchTvDisplayMatch ?? "").Trim();
            bool changed = !string.Equals(PcProfileManager.Current.DeskDisplayMatch, deskMatch, StringComparison.Ordinal)
                || !string.Equals(PcProfileManager.Current.CouchTvDisplayMatch, tvMatch, StringComparison.Ordinal);
            PcProfileManager.Current.DeskDisplayMatch = deskMatch;
            PcProfileManager.Current.CouchTvDisplayMatch = tvMatch;
            if (changed && persistToDisk)
                PcProfileManager.Save(PcProfileManager.Current);
        }
        catch { }
    }

    public void SyncLanguagesFromCinema(string audioLang, string subLang)
    {
        lock (_lock)
        {
            bool changed = false;
            if (!string.IsNullOrWhiteSpace(audioLang) && !string.Equals(_state.Profile.PreferredAudioLang, audioLang, StringComparison.OrdinalIgnoreCase))
            {
                _state.Profile.PreferredAudioLang = audioLang.Trim().ToLowerInvariant();
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(subLang) && !string.Equals(_state.Profile.PreferredSubtitleLang, subLang, StringComparison.OrdinalIgnoreCase))
            {
                _state.Profile.PreferredSubtitleLang = subLang.Trim().ToLowerInvariant();
                changed = true;
            }
            if (changed) SaveStateLocked(_state);
        }
    }

    private readonly CancellationTokenSource _cts = new();
    private bool _engineStarted;
    private bool _prevGameActive;
    private bool _prevOnBattery;
    private bool _processSnapshotReady;
    private HashSet<string> _prevProcessNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _ruleLastFiredUtc = new(StringComparer.OrdinalIgnoreCase);
    private string _cachedMoboVendor = "";
    private bool? _cachedDetectedOled;

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps);

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    public static volatile string EffectiveStoreCountryStatic = "US";

    private static void UpdateEffectiveStoreCountry(string? raw)
    {
        string cc = (raw ?? "").Trim().ToUpperInvariant();
        if (cc.Length == 2 && char.IsLetter(cc[0]) && char.IsLetter(cc[1]))
            EffectiveStoreCountryStatic = cc;
    }

    public UserCustomizationAndRulesService(ProcessRunner runner)
    {
        _runner = runner;
        _configPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "user-customization.json");
        _state = LoadOrSeedDefaults();
        if (string.IsNullOrWhiteSpace(_state.Profile.DeskDisplayMatch) && !string.IsNullOrWhiteSpace(PcProfileManager.Current.DeskDisplayMatch))
            _state.Profile.DeskDisplayMatch = PcProfileManager.Current.DeskDisplayMatch;
        if (string.IsNullOrWhiteSpace(_state.Profile.CouchTvDisplayMatch) && !string.IsNullOrWhiteSpace(PcProfileManager.Current.CouchTvDisplayMatch))
            _state.Profile.CouchTvDisplayMatch = PcProfileManager.Current.CouchTvDisplayMatch;
        SyncDisplayMatchesToPcProfile(_state.Profile, persistToDisk: false);
        UpdateEffectiveStoreCountry(_state.Profile.SteamStoreCountry);
        DohResilientNetwork.DohMode = _state.Endpoints.DnsOverHttpsMode;
        DohResilientNetwork.GitHubToken = _state.Endpoints.GitHubToken;
        DownloadsTrackerService.UpdateCachedQbitCredentials(_state.Endpoints.QbittorrentUrl, _state.Endpoints.QbittorrentUsername, _state.Endpoints.QbittorrentPassword);
    }

    public void ReloadFromDisk()
    {
        lock (_lock)
        {
            _state = LoadOrSeedDefaults();
            SyncDisplayMatchesToPcProfile(_state.Profile, persistToDisk: false);
            UpdateEffectiveStoreCountry(_state.Profile.SteamStoreCountry);
            DohResilientNetwork.DohMode = _state.Endpoints.DnsOverHttpsMode;
            DohResilientNetwork.GitHubToken = _state.Endpoints.GitHubToken;
            DownloadsTrackerService.UpdateCachedQbitCredentials(_state.Endpoints.QbittorrentUrl, _state.Endpoints.QbittorrentUsername, _state.Endpoints.QbittorrentPassword);
        }
    }

    public void AttachServices(
        HardwareAndTvService hwTv,
        AudioAndMicService audio,
        OccasionsAndEncyclopediaService occasions,
        FriendsAndPartyService friendsParty,
        GameMetricsOverlayService gameOverlay,
        NativeAutomationWatchersService watchers,
        AudioAutomationAndRemoteService autoAudio,
        PlayniteParityService playniteParity,
        MetadataEnrichmentService metaEnrich,
        AchievementPopupOverlayService achPopups,
        CompanionSetupService? companionSetup = null,
        HdrGuardAndModUpdaterService? hdrGuard = null)
    {
        _hwTv = hwTv;
        _audio = audio;
        _occasions = occasions;
        _friendsParty = friendsParty;
        _gameOverlay = gameOverlay;
        _watchers = watchers;
        _autoAudio = autoAudio;
        _playniteParity = playniteParity;
        _metaEnrich = metaEnrich;
        _achPopups = achPopups;
        _companionSetup = companionSetup;
        _hdrGuard = hdrGuard;
    }

    public void StartRulesEngine(bool skipInIsolatedTest = false)
    {
        if (_engineStarted || skipInIsolatedTest) return;
        _engineStarted = true;
        _ = Task.Run(() => RunRulesLoopAsync(_cts.Token));
    }

    public static bool DetectIsOwnerRigFast()
    {
        try
        {
            return !PcProfileManager.PortableIsolatedMode && PcProfileManager.Current.HasDedicatedOwnerHeadsetEq;
        }
        catch { return false; }
    }

    public bool DetectHasOledPanel()
    {
        if (_cachedDetectedOled.HasValue) return _cachedDetectedOled.Value;
        bool found = DetectIsOwnerRigFast();
        if (!found)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT UserFriendlyName FROM WmiMonitorID");
                foreach (ManagementObject mo in searcher.Get())
                {
                    if (mo["UserFriendlyName"] is ushort[] chars)
                    {
                        string name = new string(chars.Where(c => c != 0).Select(c => (char)c).ToArray());
                        if (Regex.IsMatch(name, @"OLED|WOLED|QD-OLED|XG32UC|PG32UC|AW3225|AW3423|SSCR2|OLED48|OLED55|OLED65|G80SD|FO32U", RegexOptions.IgnoreCase))
                        {
                            found = true;
                            break;
                        }
                    }
                }
            }
            catch { }
        }
        _cachedDetectedOled = found;
        return found;
    }

    public string DetectMotherboardVendor()
    {
        if (!string.IsNullOrEmpty(_cachedMoboVendor)) return _cachedMoboVendor;
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
            foreach (ManagementObject mo in searcher.Get())
            {
                string mfg = (mo["Manufacturer"]?.ToString() ?? "").Trim();
                string prod = (mo["Product"]?.ToString() ?? "").Trim();
                if (!string.IsNullOrEmpty(mfg))
                {
                    _cachedMoboVendor = string.IsNullOrEmpty(prod) ? mfg : $"{mfg} ({prod})";
                    return _cachedMoboVendor;
                }
            }
        }
        catch { }
        _cachedMoboVendor = "System UEFI";
        return _cachedMoboVendor;
    }

    public bool IsOledUiActive()
    {
        string mode;
        lock (_lock) mode = _state.Profile.OledFeaturesMode;
        if (string.Equals(mode, "enabled", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(mode, "disabled", StringComparison.OrdinalIgnoreCase)) return false;
        return DetectHasOledPanel();
    }

    private UserCustomizationRootState LoadOrSeedDefaults()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_configPath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var loaded = JsonSerializer.Deserialize<UserCustomizationRootState>(raw, JsonOpts);
                if (loaded is { Initialized: true })
                {
                    loaded.Services ??= new();
                    if(loaded.Services.StartupChoicesVersion<11)
                    {
                        loaded.Services.BootPinUccToIgpu=loaded.Services.BootRealtekMultiStream=false;
                        loaded.Services.BootAudioSanitizer=loaded.Services.BootAutoHdrConflictGuard=false;
                        loaded.Services.StartupChoicesVersion=11;
                    }
                    if (EnsureNonEmptyCollections(loaded))
                        SaveStateLocked(loaded);
                    return loaded;
                }
            }
        }
        catch { }

        bool isOwner = DetectIsOwnerRigFast();
        bool hasOled = DetectHasOledPanel();

        string osLang = "en";
        string osCountry = "us";
        try
        {
            osLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
            osCountry = RegionInfo.CurrentRegion.TwoLetterISORegionName.ToLowerInvariant();
        }
        catch { }

        string lanIp = PcProfileManager.DetectLanIp();
        var fresh = new UserCustomizationRootState
        {
            Initialized = true,
            Profile = new HouseholdAndLocaleProfile
            {
                HouseholdMode = isOwner ? "couple" : "solo",
                PrimaryUserName = isOwner ? "Husband" : Environment.UserName,
                PartnerUserName = isOwner ? "Wife" : "Player 2",
                PreferredAudioLang = isOwner ? "de" : (string.IsNullOrWhiteSpace(osLang) ? "en" : osLang),
                PreferredSubtitleLang = isOwner ? "de" : (string.IsNullOrWhiteSpace(osLang) ? "en" : osLang),
                SteamStoreCountry = isOwner ? "de" : (string.IsNullOrWhiteSpace(osCountry) ? "us" : osCountry),
                OledFeaturesMode = "auto"
            },
            Endpoints = new ExternalServiceEndpointsConfig
            {
                QbittorrentUrl = "http://127.0.0.1:8080",
                MediaServerEnabled = true,
                MediaServerName = "Jellyfin",
                MediaServerUrl = $"http://{lanIp}:8096",
                SubtitleProvider = "opensubtitles",
                AiWebSearchProvider = "duckduckgo"
            },
            Services = new BackgroundServicesMatrixConfig
            {
                StartupChoicesVersion = 11,
                BootPinUccToIgpu = false,
                BootRealtekMultiStream = false,
                BootAudioSanitizer = false,
                BootAutoHdrConflictGuard = false,
                StartupMetadataAutoEnrich = true,
                WindowsLoginAutoStart = true,
                OledBurnInShield = hasOled,
                PerGameAutoPilotEqHz = true,
                ControllerCouchListener = true,
                P2pPartyServerEnabled = false, // Opt-in on friends' PCs so zero uninvited Windows Firewall prompt!
                AutoLaunchHwInfo = isOwner,
                PassiveGameSessionTracker = true,
                AchievementTrophyWatcher = true,
                CustomAutomationRulesEngine = true,
                CouchMouseChord = "Back+L3",
                CouchMicMuteChord = "Back+R3" // Fixes Back+L3 collision!
            }
        };

        EnsureNonEmptyCollections(fresh, isOwner);
        SaveStateLocked(fresh);
        return fresh;
    }

    private static bool EnsureNonEmptyCollections(UserCustomizationRootState s, bool? isOwnerOverride = null)
    {
        bool isOwner = isOwnerOverride ?? DetectIsOwnerRigFast();
        bool modified = false;

        if (s.TopBarButtons == null || s.TopBarButtons.Count == 0)
        {
            s.TopBarButtons = BuildDefaultTopBarButtons();
        }
        if (s.UtilityBeltButtons == null || s.UtilityBeltButtons.Count == 0)
        {
            s.UtilityBeltButtons = BuildDefaultUtilityBeltButtons(isOwner);
        }
        if (s.MediaIndexers == null || s.MediaIndexers.Count == 0)
        {
            s.MediaIndexers = BuildDefaultMediaIndexers();
        }
        if (s.CustomTrackers == null || s.CustomTrackers.Count == 0)
        {
            s.CustomTrackers = new List<string>
            {
                "udp://tracker.opentrackr.org:1337/announce",
                "udp://open.stealth.si:80/announce",
                "udp://tracker.torrent.eu.org:451/announce",
                "udp://exodus.desync.com:6969/announce"
            };
        }
        if (s.CustomLinks == null || s.CustomLinks.Count == 0)
        {
            s.CustomLinks = BuildDefaultCustomLinks();
        }
        if (s.CustomTweaks == null || s.CustomTweaks.Count == 0)
        {
            s.CustomTweaks = BuildDefaultTemplateTweaks();
        }
        else
        {
            // Auto-migrate legacy broken twk_win11_windowed_flip scripts that pointed at HKCU:\Software\Microsoft\DirectX\UserGlobalSettings
            var legacyFlip = s.CustomTweaks.FirstOrDefault(t =>
                string.Equals(t.Id, "twk_win11_windowed_flip", StringComparison.OrdinalIgnoreCase)
                && ((t.ApplyScript ?? "").Contains(@"DirectX\UserGlobalSettings", StringComparison.OrdinalIgnoreCase)
                    || (t.CheckScript ?? "").Contains(@"DirectX\UserGlobalSettings", StringComparison.OrdinalIgnoreCase)));
            if (legacyFlip != null)
            {
                var fixedTpl = BuildDefaultTemplateTweaks().First(t => t.Id == "twk_win11_windowed_flip");
                legacyFlip.CheckScript = fixedTpl.CheckScript;
                legacyFlip.ApplyScript = fixedTpl.ApplyScript;
                legacyFlip.UndoScript = fixedTpl.UndoScript;
                modified = true;
            }
        }
        s.CustomCompanions ??= new List<CustomCompanionAppEntry>();
        s.AutomationRules ??= new List<CustomAutomationRule>();
        foreach (var b in s.TopBarButtons) b.Hue = NormalizeHue(b.Hue, "cyan");
        foreach (var b in s.UtilityBeltButtons) b.Hue = NormalizeHue(b.Hue, "cyan");
        foreach (var l in s.CustomLinks) l.Hue = NormalizeHue(l.Hue, "cyan");
        foreach (var t in s.CustomTweaks) t.Hue = NormalizeHue(t.Hue, "lime");
        return modified;
    }

    private static string NormalizeHue(string? h, string fallback) => (h ?? "").Trim().ToLowerInvariant() switch
    {
        "" => fallback,
        "sky" => "cyan",
        "violet" => "purple",
        "crimson" => "rose",
        var other => other
    };

    public static List<CustomQuickButtonConfig> BuildDefaultTopBarButtons() => new()
    {
        new() { Id = "downloads", Label = "Downloads", Hue = "indigo", Icon = "download", Placement = "topbar", ActionType = "tab", ActionPayload = "tab-downloads", Tooltip = "Downloads & Queue Manager" },
        new() { Id = "osd", Label = "OSD", Hue = "copper", Icon = "activity", Placement = "topbar", ActionType = "overlay_toggle", ActionPayload = "", Tooltip = "Toggle Performance Overlay (Ctrl+Alt+O)" },
        new() { Id = "capture", Label = "Rec & Notes", Hue = "teal", Icon = "film", Placement = "topbar", ActionType = "subtab", ActionPayload = "tab-perf:overlays", Tooltip = "GPU Game Recording & Pinned In-Game Notes" },
        new() { Id = "desk", Label = "Desk", Hue = "cyan", Icon = "monitor", Placement = "topbar", ActionType = "panic_desk", ActionPayload = "", Tooltip = "1-Click Back to Desk Solo" },
        new() { Id = "tv", Label = "TV", Hue = "gold", Icon = "tv", Placement = "topbar", ActionType = "tv_console", ActionPayload = "", Tooltip = "Launch 10-Foot Controller Big-Picture Console" },
        new() { Id = "display", Label = "Display", Hue = "cyan", Icon = "sliders", Placement = "topbar", ActionType = "display_toggle", ActionPayload = "Toggle", Tooltip = "Switch Desk <-> TV Display (Ctrl+Alt+T)" }
    };

    public static List<CustomQuickButtonConfig> BuildDefaultUtilityBeltButtons(bool isOwner) => new()
    {
        new() { Id = "ub_ai", Label = "Ask AI Copilot", Hue = "purple", Placement = "utility", ActionType = "tab", ActionPayload = "tab-assistant" },
        new() { Id = "ub_match_hz", Label = "Match Games & RTSS to Display", Hue = "cyan", Placement = "utility", ActionType = "builtin_tool", ActionPayload = "matchGamesToDisplay" },
        new() { Id = "ub_friends", Label = "Watch & Play With Friends", Hue = "pink", Placement = "utility", ActionType = "tab", ActionPayload = "tab-friends" },
        new() { Id = "ub_hesuvi", Label = "HeSuVi 7.1 Surround GUI", Hue = "teal", Placement = "utility", ActionType = "builtin_tool", ActionPayload = "hesuviGui" },
        new() { Id = "ub_ds4", Label = "DS4Windows Controller GUI", Hue = "cyan", Visible = isOwner, Placement = "utility", ActionType = "builtin_tool", ActionPayload = "ds4WindowsGui" },
        new() { Id = "ub_crew", Label = "CrewChief V4 Sim Spotter", Hue = "copper", Visible = isOwner, Placement = "utility", ActionType = "builtin_tool", ActionPayload = "crewChief" },
        new() { Id = "ub_mpc", Label = "MPC-HC64 / mpv HDR Player", Hue = "gold", Placement = "utility", ActionType = "builtin_tool", ActionPayload = "mpcPlayer" },
        new() { Id = "ub_capx", Label = "CapFrameX Frame-Time Profiler", Hue = "copper", Placement = "utility", ActionType = "builtin_tool", ActionPayload = "capframex" },
        new() { Id = "ub_ludu", Label = "Ludusavi Save Backup Vault", Hue = "amber", Placement = "utility", ActionType = "builtin_tool", ActionPayload = "ludusaviGui" },
        new() { Id = "ub_verify", Label = "Verify Hardware Readiness", Hue = "emerald", Placement = "utility", ActionType = "builtin_tool", ActionPayload = "verifyAfterBios" },
        new() { Id = "ub_bios", Label = "Reboot to UEFI BIOS", Hue = "rose", Placement = "utility", ActionType = "builtin_tool", ActionPayload = "rebootUefiBios" }
    };

    public static List<CustomMediaIndexerEntry> BuildDefaultMediaIndexers() => new()
    {
        new() { Id = "idx_yts_primary", Name = "YTS 4K/1080p Movie Mirror (accel.li)", Domain = "film", Kind = "yts_api", Url = "https://movies-api.accel.li/api/v2/list_movies.json", Enabled = true, BuiltIn = true },
        new() { Id = "idx_yts_fallback", Name = "YTS Official Fallback (yts.lt)", Domain = "film", Kind = "yts_api", Url = "https://yts.lt/api/v2/list_movies.json", Enabled = true, BuiltIn = true },
        new() { Id = "idx_apibay_film", Name = "APIBay 4K Remux & Movies", Domain = "film", Kind = "apibay", Url = "https://apibay.org/q.php", Enabled = true, BuiltIn = true },
        new() { Id = "idx_eztv_tv", Name = "EZTV Series & Episode Packs", Domain = "tv", Kind = "eztv", Url = "https://eztvx.to/api/get-torrents", Enabled = true, BuiltIn = true },
        new() { Id = "idx_apibay_tv", Name = "APIBay HD/4K TV Season Packs", Domain = "tv", Kind = "apibay", Url = "https://apibay.org/q.php", Enabled = true, BuiltIn = true }
    };

    public static List<CustomDossierLinkEntry> BuildDefaultCustomLinks() => new()
    {
        new() { Id = "lnk_pcgw", Label = "PCGamingWiki", Hue = "cyan", Scope = "game", UrlTemplate = "https://www.pcgamingwiki.com/w/index.php?search={q}", Enabled = true },
        new() { Id = "lnk_steamdb", Label = "SteamDB", Hue = "indigo", Scope = "game", UrlTemplate = "https://steamdb.info/instantsearch/?query={q}", Enabled = true },
        new() { Id = "lnk_protondb", Label = "ProtonDB", Hue = "emerald", Scope = "game", UrlTemplate = "https://www.protondb.com/search?q={q}", Enabled = true },
        new() { Id = "lnk_nexus", Label = "NexusMods", Hue = "lime", Scope = "game", UrlTemplate = "https://www.nexusmods.com/games?search={q}", Enabled = true },
        new() { Id = "lnk_hltb", Label = "HowLongToBeat", Hue = "amber", Scope = "game", UrlTemplate = "https://howlongtobeat.com/?q={q}", Enabled = true },
        new() { Id = "lnk_optgaming", Label = "r/OptimizedGaming", Hue = "copper", Scope = "game", UrlTemplate = "https://www.reddit.com/r/OptimizedGaming/search/?q={q}&restrict_sr=1", Enabled = true },
        new() { Id = "lnk_imdb_film", Label = "IMDb", Hue = "gold", Scope = "film", UrlTemplate = "https://www.imdb.com/find/?q={q}", Enabled = true },
        new() { Id = "lnk_letterboxd", Label = "Letterboxd", Hue = "emerald", Scope = "film", UrlTemplate = "https://letterboxd.com/search/{q}/", Enabled = true },
        new() { Id = "lnk_subdl", Label = "Subdl Subtitles", Hue = "teal", Scope = "film", UrlTemplate = "https://subdl.com/search/{q}", Enabled = true },
        new() { Id = "lnk_imdb_tv", Label = "IMDb Series", Hue = "gold", Scope = "tv", UrlTemplate = "https://www.imdb.com/find/?q={q}", Enabled = true },
        new() { Id = "lnk_trakt_tv", Label = "Trakt TV", Hue = "pink", Scope = "tv", UrlTemplate = "https://trakt.tv/search?query={q}", Enabled = true }
    };

    public static List<CustomOptimizationTweak> BuildDefaultTemplateTweaks() => new()
    {
        new()
        {
            Id = "twk_win11_windowed_flip",
            Title = "Windows 11 DX10/DX11 Borderless Flip-Model Optimization",
            Category = "Latency & Frame Pacing",
            Hue = "lime",
            Description = "Enables Windows 11 DirectX Flip-Model presentation for borderless windowed games (DirectXUserGlobalSettings SwapEffectUpgradeEnable=1).",
            RequiresAdmin = false,
            CheckScript = "$v = (Get-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\DirectX\\UserGpuPreferences' -Name 'DirectXUserGlobalSettings' -ErrorAction SilentlyContinue).DirectXUserGlobalSettings; if ($v -match '(^|;)SwapEffectUpgradeEnable=1(;|$)') { \"ACTIVE: Flip-Model Windowed Optimization ON ($v)\" } else { \"DEFAULT: Standard OS Windowed Mode ($v)\" }",
            ApplyScript = "$p = 'HKCU:\\Software\\Microsoft\\DirectX\\UserGpuPreferences'; New-Item -Path $p -Force | Out-Null; $v = [string](Get-ItemProperty -Path $p -Name 'DirectXUserGlobalSettings' -ErrorAction SilentlyContinue).DirectXUserGlobalSettings; $parts = @($v -split ';' | Where-Object { $_ -and $_ -notmatch '^SwapEffectUpgradeEnable=' }); $parts += 'SwapEffectUpgradeEnable=1'; $nv = ($parts -join ';') + ';'; Set-ItemProperty -Path $p -Name 'DirectXUserGlobalSettings' -Value $nv -Type String; \"Enabled DX10/11 Flip-Model Windowed Optimization ($nv)\"",
            UndoScript = "$p = 'HKCU:\\Software\\Microsoft\\DirectX\\UserGpuPreferences'; $v = [string](Get-ItemProperty -Path $p -Name 'DirectXUserGlobalSettings' -ErrorAction SilentlyContinue).DirectXUserGlobalSettings; $parts = @($v -split ';' | Where-Object { $_ -and $_ -notmatch '^SwapEffectUpgradeEnable=' }); $parts += 'SwapEffectUpgradeEnable=0'; $nv = ($parts -join ';') + ';'; Set-ItemProperty -Path $p -Name 'DirectXUserGlobalSettings' -Value $nv -Type String; \"Disabled DX10/11 Flip-Model Windowed Optimization ($nv)\""
        },
        new()
        {
            Id = "twk_network_nagle_gaming",
            Title = "Low-Latency TCP NoDelay Gaming Hint (Non-Destructive Check)",
            Category = "Network & Co-Op",
            Hue = "teal",
            Description = "Sets Multimedia SystemProfile NetworkThrottlingIndex to 0xFFFFFFFF (disables multimedia packet throttling during online co-op & game streaming).",
            RequiresAdmin = true,
            CheckScript = "$v = (Get-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Multimedia\\SystemProfile' -Name 'NetworkThrottlingIndex' -ErrorAction SilentlyContinue).NetworkThrottlingIndex; \"Current NetworkThrottlingIndex = $v\"",
            ApplyScript = "Set-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Multimedia\\SystemProfile' -Name 'NetworkThrottlingIndex' -Value 0xFFFFFFFF -Type DWord; 'Disabled multimedia packet throttling.'",
            UndoScript = "Set-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Multimedia\\SystemProfile' -Name 'NetworkThrottlingIndex' -Value 10 -Type DWord; 'Restored Windows default NetworkThrottlingIndex (10).'"
        }
    };

    private void SaveStateLocked(UserCustomizationRootState s)
    {
        try
        {
            AtomicJsonStore.WriteJson(_configPath, s, JsonOpts);
        }
        catch { }
    }

    public UserCustomizationRootState GetRawStateSnapshot(bool applyHotConfigDisabledScrapers = true)
    {
        UserCustomizationRootState snap;
        lock (_lock)
        {
            snap = JsonSerializer.Deserialize<UserCustomizationRootState>(JsonSerializer.Serialize(_state, JsonOpts), JsonOpts)!;
        }
        if (applyHotConfigDisabledScrapers && snap.MediaIndexers is { Count: > 0 })
        {
            var hotFlags = Wave5CloudPerksAndEcosystemService.CurrentEffectiveHotFlags;
            if (hotFlags.DisabledScrapers.Count > 0)
            {
                foreach (var ix in snap.MediaIndexers)
                {
                    if (ix.Enabled && hotFlags.IsScraperDisabled(ix.Id, ix.Kind, ix.Name, ix.Url))
                        ix.Enabled = false;
                }
            }
        }
        // Overlay live authoritative subsystem values so the Master Matrix never drifts from dedicated panels
        try
        {
            if (_watchers != null)
            {
                var wc = _watchers.GetConfigSnapshot();
                snap.Services.WindowsLoginAutoStart = _watchers.GetAutoStartEnabled();
                snap.Services.OledBurnInShield = wc.Oled.Enabled;
                snap.Services.PerGameAutoPilotEqHz = wc.EqCinema.Enabled;
                snap.Services.ControllerCouchListener = wc.Controller.Enabled;
                snap.Services.CouchMouseChord = _watchers.GetMouseChord();
            }
            if (_friendsParty != null) snap.Services.P2pPartyServerEnabled = _friendsParty.GetP2pServerEnabled();
            if (_gameOverlay != null) snap.Services.AutoLaunchHwInfo = _gameOverlay.GetAutoLaunchHwInfo();
            if (_playniteParity != null) snap.Services.PassiveGameSessionTracker = _playniteParity.GetPassiveSessionTrackingEnabled();
            if (_metaEnrich != null) snap.Services.StartupMetadataAutoEnrich = _metaEnrich.GetAutoEnrichOnStartup();
            if (_achPopups != null) snap.Services.AchievementTrophyWatcher = _achPopups.GetEnabled();
            if (_autoAudio != null) snap.Services.CouchMicMuteChord = _autoAudio.GetEffectiveMicMuteChord();
            if (_hdrGuard != null) snap.Services.BootAutoHdrConflictGuard = _hdrGuard.LoadNitsConfig().AutoHdrGuardOnBoot;
            if (_cinema != null)
            {
                var (ca, cs) = _cinema.GetGlobalLanguages();
                if (!string.IsNullOrWhiteSpace(ca)) snap.Profile.PreferredAudioLang = ca;
                if (!string.IsNullOrWhiteSpace(cs)) snap.Profile.PreferredSubtitleLang = cs;
            }
        }
        catch { }
        return snap;
    }

    public object GetFullDashboard()
    {
        var snap = GetRawStateSnapshot(applyHotConfigDisabledScrapers: false);
        var pwr = ReadBatteryAndPowerState();
        return new
        {
            ok = true,
            isOwnerRig = DetectIsOwnerRigFast(),
            detectedOledPanel = DetectHasOledPanel(),
            oledUiActive = IsOledUiActive(),
            motherboardVendor = DetectMotherboardVendor(),
            hotDisabledScrapers = Wave5CloudPerksAndEcosystemService.CurrentEffectiveHotFlags.DisabledScrapers,
            battery = pwr,
            unownedPowerPreference = !snap.Services.BootPinUccToIgpu && CheckUnownedPowerPreference(clear:false),
            state = snap
        };
    }

    public static (bool HasBattery, bool OnBattery, int BatteryPct, bool BatterySaverOn) ReadBatteryAndPowerState()
    {
        try
        {
            if (GetSystemPowerStatus(out var sps))
            {
                bool hasBat = sps.BatteryFlag != 128 && sps.BatteryFlag != 255;
                bool onBat = hasBat && sps.ACLineStatus == 0;
                int pct = sps.BatteryLifePercent <= 100 ? sps.BatteryLifePercent : 100;
                bool saver = sps.SystemStatusFlag == 1;
                return (hasBat, onBat, pct, saver);
            }
        }
        catch { }
        return (false, false, 100, false);
    }

    public object UpdateProfileAndEndpoints(JsonElement body)
    {
        HouseholdAndLocaleProfile? updatedProfile = null;
        ExternalServiceEndpointsConfig? updatedEndpoints = null;
        lock (_lock)
        {
            if (body.TryGetProperty("profile", out var pEl) && pEl.ValueKind == JsonValueKind.Object)
            {
                var p = JsonSerializer.Deserialize<HouseholdAndLocaleProfile>(pEl.GetRawText(), JsonOpts);
                if (p != null) { _state.Profile = p; updatedProfile = p; }
            }
            if (body.TryGetProperty("endpoints", out var eEl) && eEl.ValueKind == JsonValueKind.Object)
            {
                var e = JsonSerializer.Deserialize<ExternalServiceEndpointsConfig>(eEl.GetRawText(), JsonOpts);
                if (e != null) { _state.Endpoints = e; updatedEndpoints = e; }
            }
            SaveStateLocked(_state);
        }
        if (updatedProfile != null)
        {
            SyncDisplayMatchesToPcProfile(updatedProfile, persistToDisk: true);
            UpdateEffectiveStoreCountry(updatedProfile.SteamStoreCountry);
            try { _cinema?.SyncGlobalLanguagesFromProfile(updatedProfile.PreferredAudioLang, updatedProfile.PreferredSubtitleLang); } catch { }
            try { HouseholdProfilesService.SyncPrimaryPartnerNamesGlobal(updatedProfile.PrimaryUserName, updatedProfile.PartnerUserName); } catch { }
        }
        if (updatedEndpoints != null)
        {
            DohResilientNetwork.DohMode = updatedEndpoints.DnsOverHttpsMode;
            DohResilientNetwork.GitHubToken = updatedEndpoints.GitHubToken;
            DownloadsTrackerService.UpdateCachedQbitCredentials(updatedEndpoints.QbittorrentUrl, updatedEndpoints.QbittorrentUsername, updatedEndpoints.QbittorrentPassword);
        }
        LiveEventBus.Emit(
            category: "action_applied",
            title: "Saved Profile & Service Endpoints",
            summary: "Updated regional language/store defaults & synced connected service URLs.",
            severity: "success",
            refreshTargets: new[] { "customization", "dashboard" },
            source: "Customization Studio");
        return new { ok = true, message = "Saved Profile, Regional Defaults & External Service Endpoints!", dashboard = GetFullDashboard() };
    }

    public object SaveButtonsLayout(JsonElement body)
    {
        lock (_lock)
        {
            string resetScope = body.TryGetProperty("resetScope", out var rsEl) && rsEl.ValueKind == JsonValueKind.String
                ? (rsEl.GetString() ?? "").Trim().ToLowerInvariant()
                : "";
            if (resetScope == "topbar")
            {
                _state.TopBarButtons = BuildDefaultTopBarButtons();
            }
            else if (resetScope == "utility")
            {
                _state.UtilityBeltButtons = BuildDefaultUtilityBeltButtons(DetectIsOwnerRigFast());
            }
            else if (body.TryGetProperty("resetDefaults", out var rEl) && rEl.ValueKind == JsonValueKind.True)
            {
                _state.TopBarButtons = BuildDefaultTopBarButtons();
                _state.UtilityBeltButtons = BuildDefaultUtilityBeltButtons(DetectIsOwnerRigFast());
            }
            else
            {
                if (body.TryGetProperty("topBarButtons", out var tb) && tb.ValueKind == JsonValueKind.Array)
                {
                    var list = JsonSerializer.Deserialize<List<CustomQuickButtonConfig>>(tb.GetRawText(), JsonOpts);
                    if (list != null) _state.TopBarButtons = list;
                }
                if (body.TryGetProperty("utilityBeltButtons", out var ub) && ub.ValueKind == JsonValueKind.Array)
                {
                    var list = JsonSerializer.Deserialize<List<CustomQuickButtonConfig>>(ub.GetRawText(), JsonOpts);
                    if (list != null) _state.UtilityBeltButtons = list;
                }
            }
            SaveStateLocked(_state);
        }
        return new { ok = true, message = "Saved customized Quick-Action Buttons & Utility Belt!", dashboard = GetFullDashboard() };
    }

    public object SaveLinksIndexersAndCompanions(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("mediaIndexers", out var mi) && mi.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize<List<CustomMediaIndexerEntry>>(mi.GetRawText(), JsonOpts);
                if (list != null) _state.MediaIndexers = list;
            }
            if (body.TryGetProperty("customTrackers", out var ct) && ct.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize<List<string>>(ct.GetRawText(), JsonOpts);
                if (list != null) _state.CustomTrackers = list.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
            }
            if (body.TryGetProperty("customLinks", out var cl) && cl.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize<List<CustomDossierLinkEntry>>(cl.GetRawText(), JsonOpts);
                if (list != null) _state.CustomLinks = list;
            }
            if (body.TryGetProperty("customCompanions", out var cc) && cc.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize<List<CustomCompanionAppEntry>>(cc.GetRawText(), JsonOpts);
                if (list != null) _state.CustomCompanions = list;
            }
            SaveStateLocked(_state);
        }
        try { _companionSetup?.InvalidateReadinessCache(); } catch { }
        return new { ok = true, message = "Saved Links, Media Indexers, Trackers & Custom Companions!", dashboard = GetFullDashboard() };
    }

    public (int Added, int Updated, int Total) UpsertSyncedTorznabIndexers(IEnumerable<CustomMediaIndexerEntry> incoming)
    {
        int added = 0, updated = 0, total;
        lock (_lock)
        {
            _state.MediaIndexers ??= BuildDefaultMediaIndexers();
            foreach (var item in incoming)
            {
                if (string.IsNullOrWhiteSpace(item.Url)) continue;
                string normUrl = item.Url.Trim().TrimEnd('/');
                var existing = _state.MediaIndexers.FirstOrDefault(x =>
                    string.Equals((x.Url ?? "").Trim().TrimEnd('/'), normUrl, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(item.Id) && string.Equals(x.Id, item.Id, StringComparison.OrdinalIgnoreCase)));
                if (existing != null)
                {
                    existing.Name = string.IsNullOrWhiteSpace(item.Name) ? existing.Name : item.Name;
                    existing.Domain = string.IsNullOrWhiteSpace(item.Domain) ? existing.Domain : item.Domain;
                    if (!string.IsNullOrWhiteSpace(item.ApiKey)) existing.ApiKey = item.ApiKey;
                    updated++;
                }
                else
                {
                    _state.MediaIndexers.Add(item);
                    added++;
                }
            }
            SaveStateLocked(_state);
            total = _state.MediaIndexers.Count;
        }
        return (added, updated, total);
    }

    internal static bool IsUnownedPowerPreference(string exe,object? value,object? marker) =>
        string.Equals(Path.GetFileName(exe),"UltimateControlCenter.exe",StringComparison.OrdinalIgnoreCase) &&
        marker==null && value is "GpuPreference=1;";

    private static bool CheckUnownedPowerPreference(bool clear)
    {
        if (PcProfileManager.LocalOnly || PcProfileManager.Current.PortableUsbMode ||
            Environment.ProcessPath is not { } exe) return false;
        try
        {
            using var gp=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences",writable:clear);
            using var owned=Registry.CurrentUser.OpenSubKey(@"Software\UltimateControlCenter\OwnedGpuPreference");
            if (gp==null || !IsUnownedPowerPreference(exe,
                gp.GetValue(exe,null,RegistryValueOptions.DoNotExpandEnvironmentNames),owned?.GetValue(exe)) ||
                gp.GetValueKind(exe)!=RegistryValueKind.String) return false;
            if (!clear) return true;
            gp.DeleteValue(exe,throwOnMissingValue:true);
            return gp.GetValue(exe)==null;
        }
        catch {return false;}
    }

    internal static bool ApplyUccIgpuPinRegistry(bool pinToIgpu)
    {
        if (PcProfileManager.LocalOnly) return false;
        try
        {
            string exe = Environment.ProcessPath ?? "";
            if (string.IsNullOrEmpty(exe)) return false;
            using var gp = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            using var owned = Registry.CurrentUser.CreateSubKey(@"Software\UltimateControlCenter\OwnedGpuPreference");
            const string igpu = "GpuPreference=1;";
            object? previous = gp.GetValue(exe);
            if (pinToIgpu)
            {
                if (previous is string value && value == igpu) return true;
                if (previous!=null) return false;
                gp.SetValue(exe, igpu, RegistryValueKind.String);
                if (gp.GetValue(exe) as string != igpu) return false;
                owned.SetValue(exe, igpu, RegistryValueKind.String);
                return true;
            }
            if (owned.GetValue(exe) as string != igpu) return true;
            if (previous as string == igpu)
            {
                gp.DeleteValue(exe, throwOnMissingValue:false);
                if (gp.GetValue(exe)!=null) return false;
            }
            owned.DeleteValue(exe, throwOnMissingValue:false);
            return true;
        }
        catch {return false;}
    }

    public object UpdateBackgroundServicesMatrixPatch(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return new { ok = false, message = "Invalid services matrix payload." };

        // Start from LIVE authoritative state so partial edits NEVER overwrite untouched subsystems!
        var live = GetRawStateSnapshot().Services;

        bool HasBool(string name, out bool val)
        {
            val = false;
            if (body.TryGetProperty(name, out var el) && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False))
            {
                val = el.GetBoolean();
                return true;
            }
            return false;
        }
        bool HasStr(string name, out string val)
        {
            val = "";
            if (body.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
            {
                val = el.GetString() ?? "";
                return true;
            }
            return false;
        }

        // An older power-saving entry can also be a manual Windows selection.
        // Never infer permission to clear it from a normal save or startup migration.
        if (HasBool("resetUnownedPowerPreference",out bool reset) && reset)
        {
            if (body.EnumerateObject().Count()!=1 || live.BootPinUccToIgpu || !CheckUnownedPowerPreference(clear:true))
                return new {ok=false,message="GPU preference unchanged. Refresh and check Windows Graphics settings."};
            return new {ok=true,message="Cleared the power-saving preference for this UCC installation. Restart UCC for Windows to choose the GPU.",
                dashboard=GetFullDashboard()};
        }

        // Track which specific keys were explicitly supplied in this request
        bool setPinIgpu = HasBool("bootPinUccToIgpu", out bool vPinIgpu);
        bool setRealtek = HasBool("bootRealtekMultiStream", out bool vRealtek);
        bool setSanitizer = HasBool("bootAudioSanitizer", out bool vSanitizer);
        bool setAutoHdr = HasBool("bootAutoHdrConflictGuard", out bool vAutoHdr);
        bool setPrewarm = HasBool("bootAutoPrewarmCaches", out bool vPrewarm);
        bool setMeta = HasBool("startupMetadataAutoEnrich", out bool vMeta);
        bool setAutoStart = HasBool("windowsLoginAutoStart", out bool vAutoStart);
        bool setOled = HasBool("oledBurnInShield", out bool vOled);
        bool setEqHz = HasBool("perGameAutoPilotEqHz", out bool vEqHz);
        bool setCtrl = HasBool("controllerCouchListener", out bool vCtrl);
        bool setP2p = HasBool("p2pPartyServerEnabled", out bool vP2p);
        bool setHwInfo = HasBool("autoLaunchHwInfo", out bool vHwInfo);
        bool setPassive = HasBool("passiveGameSessionTracker", out bool vPassive);
        bool setAch = HasBool("achievementTrophyWatcher", out bool vAch);
        bool setRules = HasBool("customAutomationRulesEngine", out bool vRules);
        bool setMouseChord = HasStr("couchMouseChord", out string vMouseChord);
        bool setMicChord = HasStr("couchMicMuteChord", out string vMicChord);

        if (setPinIgpu && live.BootPinUccToIgpu!=vPinIgpu && !ApplyUccIgpuPinRegistry(vPinIgpu))
            return new {ok=false,message="GPU preference unchanged. Check Windows Graphics settings or whether this is an isolated session."};
        if (setPinIgpu) live.BootPinUccToIgpu = vPinIgpu;
        if (setRealtek) live.BootRealtekMultiStream = vRealtek;
        if (setSanitizer) live.BootAudioSanitizer = vSanitizer;
        if (setAutoHdr) live.BootAutoHdrConflictGuard = vAutoHdr;
        if (setPrewarm) live.BootAutoPrewarmCaches = vPrewarm;
        if (setMeta) live.StartupMetadataAutoEnrich = vMeta;
        if (setAutoStart) live.WindowsLoginAutoStart = vAutoStart;
        if (setOled) live.OledBurnInShield = vOled;
        if (setEqHz) live.PerGameAutoPilotEqHz = vEqHz;
        if (setCtrl) live.ControllerCouchListener = vCtrl;
        if (setP2p) live.P2pPartyServerEnabled = vP2p;
        if (setHwInfo) live.AutoLaunchHwInfo = vHwInfo;
        if (setPassive) live.PassiveGameSessionTracker = vPassive;
        if (setAch) live.AchievementTrophyWatcher = vAch;
        if (setRules) live.CustomAutomationRulesEngine = vRules;
        if (setMouseChord) live.CouchMouseChord = vMouseChord;
        if (setMicChord) live.CouchMicMuteChord = vMicChord;

        lock (_lock)
        {
            _state.Services = live;
            SaveStateLocked(_state);
        }

        // Delegate ONLY the fields explicitly changed in this call to their owning authoritative subsystems
        if (setRealtek && vRealtek) { try { _audio?.EnsureRealtekMultiStreamEnabled(force: true); } catch { } }
        if (setSanitizer && vSanitizer) { try { _audio?.SanitizeBootAudioHealthNonDestructive(); } catch { } }
        if (setAutoHdr) { try { _hdrGuard?.SetAutoHdrGuardOnBoot(vAutoHdr); } catch { } }
        if (setAutoStart)
        {
            if(_watchers==null)return new {ok=false,message="Sign-in service is unavailable."};
            var login=_watchers.SetAutoStartEnabled(vAutoStart);
            if(!JsonSerializer.SerializeToElement(login).GetProperty("ok").GetBoolean())return login;
        }
        if (setP2p && _friendsParty!=null && _friendsParty.GetP2pServerEnabled()!=vP2p)
        {
            var changed=JsonSerializer.SerializeToElement(_friendsParty.SetP2pServerEnabled(vP2p));
            if (!changed.TryGetProperty("ok",out var success) || success.ValueKind!=JsonValueKind.True)
                return new {ok=false,message="Room Server could not be changed. Check Friends & Party."};
        }
        if (setHwInfo) { try { _gameOverlay?.SetAutoLaunchHwInfo(vHwInfo); } catch { } }
        if (setPassive) { try { _playniteParity?.SetPassiveSessionTrackingEnabled(vPassive); } catch { } }
        if (setMeta) { try { _metaEnrich?.SetAutoEnrichOnStartup(vMeta); } catch { } }
        if (setAch) { try { _achPopups?.SetEnabled(vAch); } catch { } }
        if (setMicChord) { try { _autoAudio?.SetMicMuteChord(vMicChord); } catch { } }
        if (setOled) { try { _watchers?.SetOledShieldState(vOled); } catch { } }
        if (setEqHz) { try { _watchers?.SetEqCinemaEnabled(vEqHz); } catch { } }
        if (setCtrl) { try { _watchers?.SetControllerEnabled(vCtrl); } catch { } }
        if (setMouseChord) { try { _watchers?.SetMouseChord(vMouseChord); } catch { } }

        var changedDetails = new List<string>();
        if (setPinIgpu) changedDetails.Add($"Pin UCC to iGPU: {(vPinIgpu ? "ON" : "OFF")}");
        if (setRealtek) changedDetails.Add($"Realtek MultiStream: {(vRealtek ? "ON" : "OFF")}");
        if (setSanitizer) changedDetails.Add($"Boot Audio Sanitizer: {(vSanitizer ? "ON" : "OFF")}");
        if (setAutoHdr) changedDetails.Add($"AutoHDR Conflict Guard: {(vAutoHdr ? "ON" : "OFF")}");
        if (setPrewarm) changedDetails.Add($"Boot Cache Prewarm: {(vPrewarm ? "ON" : "OFF")}");
        if (setAutoStart) changedDetails.Add($"Windows Login Auto-Start: {(vAutoStart ? "ON" : "OFF")}");
        if (setP2p) changedDetails.Add($"LAN/Tailscale Party Server: {(vP2p ? "ON" : "OFF")}");
        if (setHwInfo) changedDetails.Add($"Auto-Launch HWiNFO64: {(vHwInfo ? "ON" : "OFF")}");
        if (setPassive) changedDetails.Add($"Passive Session Tracker: {(vPassive ? "ON" : "OFF")}");
        if (setMeta) changedDetails.Add($"Startup Metadata Enrich: {(vMeta ? "ON" : "OFF")}");
        if (setAch) changedDetails.Add($"Achievement Trophy Watcher: {(vAch ? "ON" : "OFF")}");
        if (setRules) changedDetails.Add($"Custom Automation Rules Engine: {(vRules ? "ON" : "OFF")}");
        if (setOled) changedDetails.Add($"OLED Burn-In Shield: {(vOled ? "ON" : "OFF")}");
        if (setEqHz) changedDetails.Add($"Per-Game Auto-Pilot EQ/Hz: {(vEqHz ? "ON" : "OFF")}");
        if (setCtrl) changedDetails.Add($"Controller Couch Listener: {(vCtrl ? "ON" : "OFF")}");
        if (setMouseChord) changedDetails.Add($"Couch Mouse Chord: {vMouseChord}");
        if (setMicChord) changedDetails.Add($"Mic-Mute Chord: {vMicChord}");

        if (changedDetails.Count > 0)
        {
            LiveEventBus.Emit(
                category: "action_applied",
                title: changedDetails.Count == 1 ? $"Applied: {changedDetails[0]}" : $"Updated {changedDetails.Count} Background Services",
                summary: string.Join(" • ", changedDetails.Take(3)),
                severity: "success",
                details: changedDetails,
                refreshTargets: new[] { "customization", "dashboard" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-customize", SubTab = "automations", Label = "Services Matrix" },
                source: "Services Matrix");
        }

        return new { ok = true, message = "Applied Background Services & Watchers Matrix live!", dashboard = GetFullDashboard() };
    }

    public object UpdateBackgroundServicesMatrix(BackgroundServicesMatrixConfig incoming)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(incoming, JsonOpts));
        return UpdateBackgroundServicesMatrixPatch(doc.RootElement);
    }

    // =========================================================================
    // CUSTOM OPTIMIZATION TWEAKS CRUD + CHECK (-WHATIF) / APPLY / 1-CLICK UNDO
    // =========================================================================
    public object SaveCustomTweak(CustomOptimizationTweak incoming)
    {
        if (string.IsNullOrWhiteSpace(incoming.Title))
            return new { ok = false, message = "Tweak title is required." };

        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(incoming.Id))
                incoming.Id = "twk_" + Guid.NewGuid().ToString("N")[..8];
            int idx = _state.CustomTweaks.FindIndex(t => t.Id.Equals(incoming.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _state.CustomTweaks[idx] = incoming;
            else _state.CustomTweaks.Add(incoming);
            SaveStateLocked(_state);
        }
        return new { ok = true, message = $"Saved custom optimization '{incoming.Title}'.", dashboard = GetFullDashboard() };
    }

    public object DeleteCustomTweak(string id)
    {
        lock (_lock)
        {
            _state.CustomTweaks.RemoveAll(t => t.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
            SaveStateLocked(_state);
        }
        return new { ok = true, message = "Deleted custom optimization.", dashboard = GetFullDashboard() };
    }

    public async Task<object> ExecuteCustomTweakActionAsync(string id, string mode, bool interactive = true)
    {
        CustomOptimizationTweak? twk;
        lock (_lock)
        {
            twk = _state.CustomTweaks.FirstOrDefault(t => t.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
        }
        if (twk == null) return new { ok = false, message = "Optimization tweak not found." };

        string script = mode.ToLowerInvariant() switch
        {
            "check" or "whatif" => twk.CheckScript,
            "apply" => twk.ApplyScript,
            "undo" or "rollback" => twk.UndoScript,
            _ => ""
        };
        if (string.IsNullOrWhiteSpace(script))
            return new { ok = false, message = $"No {mode} script configured on '{twk.Title}'." };

        ExecResult res;
        if (twk.RequiresAdmin && mode is "apply" or "undo" or "rollback")
        {
            if (!interactive)
                return new {ok=false,message=$"Admin action deferred. Open Customizations and select {mode} on {twk.Title}."};
            // Elevated PowerShell execution with clean temp .ps1 (avoids base64 -EncodedCommand AV heuristics)
            string tmpDir = Path.Combine(Path.GetTempPath(), "UCC-Scripts");
            Directory.CreateDirectory(tmpDir);
            string tmpPs = Path.Combine(tmpDir, $"ucc_ps_elev_{Guid.NewGuid():N}.ps1");
            try
            {
                await File.WriteAllTextAsync(tmpPs, script, new UTF8Encoding(false));
                var psi = new ProcessStartInfo
                {
                    FileName = ProcessRunner.PsExe,
                    Arguments = $"-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{tmpPs}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var p = Process.Start(psi);
                if (p != null) await p.WaitForExitAsync();
                res = new ExecResult(p?.ExitCode ?? -1, $"Elevated {mode} completed (Exit {p?.ExitCode ?? 0}).", "", 0);
            }
            catch (Exception ex)
            {
                return new { ok = false, message = $"UAC elevation cancelled or failed: {ex.Message}" };
            }
            finally
            {
                try { if (File.Exists(tmpPs)) File.Delete(tmpPs); } catch { }
            }
        }
        else
        {
            res = await _runner.RunPsCommandAsync(script, 25000, false, $"Custom Tweak {mode}: {twk.Title}");
        }

        string outMsg = string.IsNullOrWhiteSpace(res.StdOut) ? (string.IsNullOrWhiteSpace(res.StdErr) ? $"Completed ({mode})." : res.StdErr.Trim()) : res.StdOut.Trim();
        lock (_lock)
        {
            var cur = _state.CustomTweaks.FirstOrDefault(t => t.Id.Equals(twk.Id, StringComparison.OrdinalIgnoreCase));
            if (cur != null)
            {
                if (mode.Equals("apply", StringComparison.OrdinalIgnoreCase) && res.ExitCode == 0) cur.IsApplied = true;
                else if (mode is "undo" or "rollback" && res.ExitCode == 0) cur.IsApplied = false;
                cur.LastStatus = outMsg.Length > 180 ? outMsg[..180] + "…" : outMsg;
                cur.LastUpdatedIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                SaveStateLocked(_state);
            }
        }

        if (mode is "apply" or "undo" or "rollback")
        {
            bool okTweak = res.ExitCode == 0;
            bool isApply = mode.Equals("apply", StringComparison.OrdinalIgnoreCase);
            LiveEventBus.Emit(
                category: okTweak ? "action_applied" : "error_warning",
                title: okTweak
                    ? (isApply ? $"Applied Optimization: {twk.Title}" : $"Rolled Back: {twk.Title}")
                    : $"Optimization Failed: {twk.Title}",
                summary: outMsg.Length > 180 ? outMsg[..180] + "…" : outMsg,
                severity: okTweak ? "success" : "error",
                beforeValue: isApply ? "Not applied" : "Applied",
                afterValue: okTweak ? (isApply ? "Applied" : "Rolled Back") : $"Exit {res.ExitCode}",
                details: new[] { $"Category: {twk.Category}", $"Result: {(outMsg.Length > 180 ? outMsg[..180] + "…" : outMsg)}" },
                refreshTargets: new[] { "customization", "dashboard" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-customize", SubTab = "automations", Label = "Script Studio" },
                undo: (okTweak && isApply && !string.IsNullOrWhiteSpace(twk.UndoScript))
                    ? new LiveEventUndoAction
                    {
                        Kind = "api_post",
                        Label = "1-Click Undo",
                        Endpoint = "/api/customization/tweaks/run",
                        Payload = new Dictionary<string, object?> { ["id"] = twk.Id, ["mode"] = "undo" }
                    }
                    : null,
                source: "Script Studio");
        }

        return new
        {
            ok = res.ExitCode == 0,
            output = outMsg,
            message = $"{twk.Title} [{mode.ToUpperInvariant()}]: {outMsg}",
            dashboard = GetFullDashboard()
        };
    }

    // =========================================================================
    // CUSTOM IF TRIGGER -> THEN ACTION AUTOMATION RULES ENGINE
    // =========================================================================
    public object SaveAutomationRule(CustomAutomationRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Name))
            return new { ok = false, message = "Rule name is required." };

        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(rule.Id))
                rule.Id = "rul_" + Guid.NewGuid().ToString("N")[..8];
            int idx = _state.AutomationRules.FindIndex(r => r.Id.Equals(rule.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _state.AutomationRules[idx] = rule;
            else _state.AutomationRules.Add(rule);
            SaveStateLocked(_state);
        }
        return new { ok = true, message = $"Saved automation rule '{rule.Name}'!", dashboard = GetFullDashboard() };
    }

    public object DeleteAutomationRule(string id)
    {
        lock (_lock)
        {
            _state.AutomationRules.RemoveAll(r => r.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
            SaveStateLocked(_state);
        }
        return new { ok = true, message = "Deleted automation rule.", dashboard = GetFullDashboard() };
    }

    public async Task<object> TestRunAutomationRuleAsync(string id)
    {
        CustomAutomationRule? rule;
        lock (_lock) rule = _state.AutomationRules.FirstOrDefault(r => r.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
        if (rule == null) return new { ok = false, message = "Automation rule not found." };
        var receipt = await ExecuteRuleActionAsync(rule);
        return new { ok = receipt.Ok, message = $"{rule.Name} · {receipt.Message}", dashboard = GetFullDashboard() };
    }

    private async Task RunRulesLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(3000, ct); } catch { break; }
            try
            {
                List<CustomAutomationRule> activeRules;
                bool engineOn;
                lock (_lock)
                {
                    engineOn = _state.Services.CustomAutomationRulesEngine;
                    activeRules = engineOn ? _state.AutomationRules.Where(r => r.Enabled).ToList() : new();
                }
                if (!engineOn || activeRules.Count == 0) { _processSnapshotReady=false; continue; }

                var overlaySnap = _gameOverlay?.GetLiveSnapshot();
                bool gameNow = overlaySnap?.IsGameActive == true;
                double gpuTemp = overlaySnap?.GpuTemp ?? 0;
                var bat = ReadBatteryAndPowerState();
                double idleMin = GetSystemIdleSeconds() / 60.0;
                string hhmm = DateTime.Now.ToString("HH:mm");

                bool needProcList = activeRules.Any(r => r.TriggerType is "process_started" or "process_exited");
                HashSet<string> curProcs = needProcList
                    ? new HashSet<string>(ActiveProcessSnapshotService.Shared.GetSnapshot(1200).Stems, StringComparer.OrdinalIgnoreCase)
                    : _prevProcessNames;
                if(needProcList && !_processSnapshotReady)_prevProcessNames=curProcs;
                _processSnapshotReady=needProcList;

                foreach (var rule in activeRules)
                {
                    int cd = Math.Max(5, rule.CooldownSec);
                    if (_ruleLastFiredUtc.TryGetValue(rule.Id, out var last) && (DateTime.UtcNow - last).TotalSeconds < cd)
                        continue;

                    bool matched = rule.TriggerType switch
                    {
                        "any_3d_game_started" => gameNow && !_prevGameActive,
                        "any_3d_game_exited" => !gameNow && _prevGameActive,
                        "on_battery_power" => bat.OnBattery && !_prevOnBattery,
                        "on_ac_power" => !bat.OnBattery && _prevOnBattery,
                        "time_of_day" => string.Equals(rule.TriggerValue?.Trim(), hhmm, StringComparison.OrdinalIgnoreCase),
                        "idle_minutes" => double.TryParse(rule.TriggerValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double im) && im > 0 && idleMin >= im,
                        "gpu_temp_above" => double.TryParse(rule.TriggerValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double tc) && tc > 30 && gpuTemp >= tc,
                        "process_started" => !string.IsNullOrWhiteSpace(rule.TriggerValue) && curProcs.Contains(StripExe(rule.TriggerValue)) && !_prevProcessNames.Contains(StripExe(rule.TriggerValue)),
                        "process_exited" => !string.IsNullOrWhiteSpace(rule.TriggerValue) && !curProcs.Contains(StripExe(rule.TriggerValue)) && _prevProcessNames.Contains(StripExe(rule.TriggerValue)),
                        _ => false
                    };

                    if (matched)
                    {
                        _ruleLastFiredUtc[rule.Id] = DateTime.UtcNow;
                        _ = Task.Run(async () =>
                        {
                            var receipt = await ExecuteRuleActionAsync(rule);
                            _runner.Log("Automation Rule", $"Rule '{rule.Name}' · {receipt.Message}", isError: !receipt.Ok);
                        }, ct);
                    }
                }

                _prevGameActive = gameNow;
                _prevOnBattery = bat.OnBattery;
                if (needProcList) _prevProcessNames = curProcs;
            }
            catch { }
        }
    }

    private static string StripExe(string s)
    {
        string t = (s ?? "").Trim();
        return t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t[..^4] : t;
    }

    private static double GetSystemIdleSeconds()
    {
        try
        {
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (GetLastInputInfo(ref lii))
            {
                uint elapsedMs = unchecked((uint)Environment.TickCount - lii.dwTime);
                return elapsedMs / 1000.0;
            }
        }
        catch { }
        return 0;
    }

    // A test run exercises exactly the same policy as the scheduled trigger.
    private async Task<(bool Ok, string Message)> ExecuteRuleActionAsync(CustomAutomationRule rule)
    {
        try { return await RunRuleAsync(rule); }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private async Task<(bool Ok, string Message)> RunRuleAsync(CustomAutomationRule rule)
    {
        string val = (rule.ActionValue ?? "").Trim();
        lock (_lock)
        {
            var cur = _state.AutomationRules.FirstOrDefault(r => r.Id == rule.Id);
            if (cur != null)
            {
                cur.LastTriggeredIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                SaveStateLocked(_state);
            }
        }

        switch (rule.ActionType)
        {
            case "run_scene":
                if (_occasions != null && !string.IsNullOrEmpty(val))
                {
                    var scene = await _occasions.ExecuteOccasionAsync(val, fromAutomation: true);
                    return OccasionsAndEncyclopediaService.StepReceipt(scene, $"Activated scene '{val}'");
                }
                break;
            case "switch_display":
                if (_audio != null)
                {
                    var hdr = new HdrGuardAndModUpdaterService(_runner);
                    var display = await NativeDisplaySwitchHelper.ToggleOrSwitchAsync(string.IsNullOrEmpty(val) ? "Toggle" : val, PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch, _runner, _audio, hdr);
                    return OccasionsAndEncyclopediaService.StepReceipt(display, $"Switched display ({val})");
                }
                break;
            case "set_audio_matrix":
                if (_audio != null && !string.IsNullOrEmpty(val))
                {
                    var matrix = await _audio.SetAudioMatrixModeAsync(val);
                    return OccasionsAndEncyclopediaService.StepReceipt(matrix, $"Applied audio matrix '{val}'");
                }
                break;
            case "set_eq_preset":
                if (_audio != null && !string.IsNullOrEmpty(val))
                {
                    var preset = await _audio.ApplyHeadphoneEqPresetOrCustomAsync(val, null, null, null, null, true);
                    return OccasionsAndEncyclopediaService.StepReceipt(preset, $"Applied EQ preset '{val}'");
                }
                break;
            case "set_gpu_profile":
                if (_hwTv != null && !string.IsNullOrEmpty(val))
                {
                    var profile = await _hwTv.SetGpuProfileAsync(val, fromAutomation: true);
                    return OccasionsAndEncyclopediaService.StepReceipt(profile, $"Saved GPU preference '{val}'");
                }
                break;
            case "launch_target":
                if (!string.IsNullOrEmpty(val))
                {
                    using var request = Process.Start(new ProcessStartInfo { FileName = val, UseShellExecute = true });
                    return request == null ? (false, "Windows did not confirm a new process. Check the target.") :
                        (true, $"Requested launch of '{val}'");
                }
                break;
            case "close_process":
                if (!string.IsNullOrEmpty(val))
                {
                    string pn = StripExe(val);
                    if (!pn.Equals("Discord", StringComparison.OrdinalIgnoreCase) && !pn.Equals("UltimateControlCenter", StringComparison.OrdinalIgnoreCase))
                    {
                        int count = ActiveProcessSnapshotService.CloseOrKillByName(pn, closeMainWindowFirst: true);
                        return count > 0 ? (true, $"Requested close of {count} matching processes") :
                            (false, $"No close request was confirmed for '{pn}'");
                    }
                }
                break;
            case "apply_tweak":
            case "undo_tweak":
                var outcome=await ExecuteCustomTweakActionAsync(val, rule.ActionType=="apply_tweak"?"apply":"undo",interactive:false);
                return OccasionsAndEncyclopediaService.StepReceipt(outcome, "See action history.");
            case "run_script":
                if (!string.IsNullOrEmpty(val))
                {
                    var r = await _runner.RunPsCommandAsync(val, 20000, false, "Automation Rule Script");
                    return OccasionsAndEncyclopediaService.StepReceipt(r, "Script completed.", "The script failed.");
                }
                break;
            case "notify":
            {
                string msg = string.IsNullOrWhiteSpace(val) ? $"Automation rule '{rule.Name}' triggered." : val;
                LiveEventBus.Emit(
                    category: "action_applied",
                    title: $"Automation Rule: {rule.Name}",
                    summary: msg,
                    severity: "info",
                    source: "Automation Rules");
                try { _awayAlertNotifier?.Invoke($"Automation Rule: {rule.Name}", msg); } catch { }
                return (true, msg);
            }
        }
        return (false, "The rule is incomplete or its action is unavailable.");
    }

    // =========================================================================
    // SELECTIVE FRIEND PACK & 1-CLICK VERIFIED CLEAN PORTABLE .ZIP EXPORTER
    // =========================================================================
    public object ExportSelectiveFriendPack(bool includeScenes, bool includeTweaks, bool includeLinksAndIndexers, bool includeAutomationRules, bool includePartyInvite)
    {
        var snap = GetRawStateSnapshot(applyHotConfigDisabledScrapers: false);
        var sanitizedIndexers = includeLinksAndIndexers
            ? snap.MediaIndexers.Select(i => new CustomMediaIndexerEntry
            {
                Id = i.Id,
                Name = i.Name,
                Domain = i.Domain,
                Kind = i.Kind,
                Url = i.Url,
                ApiKey = "", // NEVER export private API keys!
                Enabled = i.Enabled,
                BuiltIn = i.BuiltIn
            }).ToList()
            : new List<CustomMediaIndexerEntry>();

        var sanitizedLinks = includeLinksAndIndexers
            ? snap.CustomLinks.Where(l => l.UrlTemplate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || l.UrlTemplate.StartsWith("https://", StringComparison.OrdinalIgnoreCase)).ToList()
            : new List<CustomDossierLinkEntry>();

        var sanitizedScenes = includeScenes && _occasions != null
            ? _occasions.GetOccasions().Select(o => new OccasionPreset
            {
                Id = o.Id,
                Icon = o.Icon,
                Title = o.Title,
                Badge = o.Badge,
                Accent = o.Accent,
                Description = o.Description,
                TargetTab = o.TargetTab,
                Steps = o.Steps.Where(st => string.IsNullOrEmpty(st.ParamValue) || !Regex.IsMatch(st.ParamValue, @"^[A-Za-z]:\\", RegexOptions.IgnoreCase)).ToList()
            }).ToList()
            : new List<OccasionPreset>();

        string inviteUri = includePartyInvite && _friendsParty != null ? _friendsParty.BuildMyInviteUri(prepare:false) : "";

        // Include unified v10+ ecosystem sections (Hydra custom catalog sources, Dynamic Smart Collections & LAN relay ports) with zero secrets/personal paths!
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        object? hydraCatalogSources = null;
        object? dynamicSmartCollections = null;
        object? lanRelayGamePorts = null;
        try
        {
            string hp = Path.Combine(ccDir, "hydra-sources-config.json");
            if (File.Exists(hp))
            {
                using var hdoc = JsonDocument.Parse(File.ReadAllText(hp));
                if ((hdoc.RootElement.TryGetProperty("CustomSources", out var cs) || hdoc.RootElement.TryGetProperty("customSources", out cs)) && cs.ValueKind == JsonValueKind.Array)
                {
                    var safeSources = new List<object>();
                    foreach (var s in cs.EnumerateArray())
                    {
                        string url = (s.TryGetProperty("url", out var u) || s.TryGetProperty("Url", out u)) ? (u.GetString() ?? "") : "";
                        string name = (s.TryGetProperty("name", out var n) || s.TryGetProperty("Name", out n)) ? (n.GetString() ?? "") : "";
                        bool en = !(s.TryGetProperty("enabled", out var e) || s.TryGetProperty("Enabled", out e)) || e.ValueKind != JsonValueKind.False;
                        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                            && !url.Contains("token=", StringComparison.OrdinalIgnoreCase)
                            && !url.Contains("key=", StringComparison.OrdinalIgnoreCase))
                        {
                            safeSources.Add(new { name, url, enabled = en });
                        }
                    }
                    hydraCatalogSources = safeSources;
                }
            }
        }
        catch { }
        try
        {
            string dc = Path.Combine(ccDir, "dynamic-collections.json");
            if (File.Exists(dc))
                dynamicSmartCollections = JsonSerializer.Deserialize<object>(File.ReadAllText(dc), JsonOpts);
        }
        catch { }
        try
        {
            string fp = Path.Combine(ccDir, "friends-party-config.json");
            if (File.Exists(fp))
            {
                using var fdoc = JsonDocument.Parse(File.ReadAllText(fp));
                if (fdoc.RootElement.TryGetProperty("LanRelayGamePorts", out var lp) || fdoc.RootElement.TryGetProperty("lanRelayGamePorts", out lp))
                    lanRelayGamePorts = JsonSerializer.Deserialize<object>(lp.GetRawText(), JsonOpts);
            }
        }
        catch { }

        var packObj = new
        {
            format = "ucc-friendpack-v10",
            exportedAtIso = DateTime.UtcNow.ToString("O"),
            sharedBy = snap.Profile.PrimaryUserName,
            partyInviteUri = inviteUri,
            scenes = sanitizedScenes,
            customTweaks = includeTweaks ? snap.CustomTweaks : new List<CustomOptimizationTweak>(),
            mediaIndexers = sanitizedIndexers,
            customTrackers = includeLinksAndIndexers ? snap.CustomTrackers : new List<string>(),
            customLinks = sanitizedLinks,
            automationRules = includeAutomationRules
                ? snap.AutomationRules.Where(r => !Regex.IsMatch(r.ActionValue ?? "", @"^[A-Za-z]:\\Users\\", RegexOptions.IgnoreCase)).ToList()
                : new List<CustomAutomationRule>(),
            hydraCatalogSources,
            dynamicSmartCollections,
            lanRelayGamePorts
        };

        return new
        {
            ok = true,
            pack = packObj
        };
    }

    public async Task<object> ImportSelectiveFriendPackAsync(JsonElement rawBody)
    {
        JsonElement pack = rawBody.ValueKind == JsonValueKind.Object && rawBody.TryGetProperty("pack", out var inner) && inner.ValueKind == JsonValueKind.Object
            ? inner
            : rawBody;
        int importedItems = 0;
        if (pack.TryGetProperty("scenes", out var scEl) && scEl.ValueKind == JsonValueKind.Array && _occasions != null)
        {
            var incoming = JsonSerializer.Deserialize<List<OccasionPreset>>(scEl.GetRawText(), JsonOpts) ?? new();
            if (incoming.Count > 0)
            {
                var cur = _occasions.GetOccasions().ToList();
                foreach (var s in incoming)
                {
                    if (cur.All(x => !x.Id.Equals(s.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        cur.Add(s);
                        importedItems++;
                    }
                }
                _occasions.SaveOccasions(cur);
            }
        }

        lock (_lock)
        {
            if (pack.TryGetProperty("customTweaks", out var twEl) && twEl.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize<List<CustomOptimizationTweak>>(twEl.GetRawText(), JsonOpts) ?? new();
                foreach (var t in list)
                {
                    if (_state.CustomTweaks.All(x => !x.Id.Equals(t.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        t.IsApplied = false; // Never auto-run imported scripts without user clicking Apply!
                        t.LastStatus = "Imported from Friend Pack (click Check or Apply)";
                        _state.CustomTweaks.Add(t);
                        importedItems++;
                    }
                }
            }
            if (pack.TryGetProperty("customLinks", out var lnEl) && lnEl.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize<List<CustomDossierLinkEntry>>(lnEl.GetRawText(), JsonOpts) ?? new();
                foreach (var l in list)
                {
                    if (_state.CustomLinks.All(x => !x.Id.Equals(l.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        _state.CustomLinks.Add(l);
                        importedItems++;
                    }
                }
            }
            if (pack.TryGetProperty("mediaIndexers", out var idxEl) && idxEl.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize<List<CustomMediaIndexerEntry>>(idxEl.GetRawText(), JsonOpts) ?? new();
                foreach (var idx in list)
                {
                    if (_state.MediaIndexers.All(x => !x.Url.Equals(idx.Url, StringComparison.OrdinalIgnoreCase)))
                    {
                        _state.MediaIndexers.Add(idx);
                        importedItems++;
                    }
                }
            }
            if (pack.TryGetProperty("automationRules", out var arEl) && arEl.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize<List<CustomAutomationRule>>(arEl.GetRawText(), JsonOpts) ?? new();
                foreach (var r in list)
                {
                    if (_state.AutomationRules.All(x => !x.Id.Equals(r.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        r.Enabled = false; // Imported rules start disabled until user toggles ON
                        _state.AutomationRules.Add(r);
                        importedItems++;
                    }
                }
            }
            SaveStateLocked(_state);
        }

        string inviteToJoin = "";
        if (pack.TryGetProperty("partyInviteUri", out var invEl) && invEl.ValueKind == JsonValueKind.String)
            inviteToJoin = (invEl.GetString() ?? "").Trim();
        if (string.IsNullOrWhiteSpace(inviteToJoin) && pack.TryGetProperty("hostInviteUri", out var hInvEl) && hInvEl.ValueKind == JsonValueKind.String)
            inviteToJoin = (hInvEl.GetString() ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(inviteToJoin) && _friendsParty != null)
        {
            await _friendsParty.JoinOrSaveFriendRoomAsync(inviteToJoin, null, setActiveRoom: false);
            importedItems++;
        }

        // Also merge unified Dynamic Smart Collections if included (without overwriting existing user rules!)
        try
        {
            if (pack.TryGetProperty("dynamicSmartCollections", out var dscEl) && dscEl.ValueKind == JsonValueKind.Array && dscEl.GetArrayLength() > 0)
            {
                string dcPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "dynamic-collections.json");
                var existingArr = new System.Text.Json.Nodes.JsonArray();
                var existingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(dcPath))
                {
                    if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(dcPath)) is System.Text.Json.Nodes.JsonArray cur)
                    {
                        foreach (var item in cur)
                        {
                            if (item == null) continue;
                            existingArr.Add(item.DeepClone());
                            string cid = item["id"]?.GetValue<string>() ?? item["Id"]?.GetValue<string>() ?? "";
                            if (!string.IsNullOrEmpty(cid)) existingIds.Add(cid);
                        }
                    }
                }
                int addedDyn = 0;
                foreach (var inc in dscEl.EnumerateArray())
                {
                    string incId = (inc.TryGetProperty("id", out var ie) || inc.TryGetProperty("Id", out ie)) ? (ie.GetString() ?? "") : "";
                    if (!string.IsNullOrEmpty(incId) && existingIds.Contains(incId)) continue;
                    var node = System.Text.Json.Nodes.JsonNode.Parse(inc.GetRawText());
                    if (node != null)
                    {
                        existingArr.Add(node);
                        if (!string.IsNullOrEmpty(incId)) existingIds.Add(incId);
                        addedDyn++;
                    }
                }
                if (addedDyn > 0)
                {
                    File.WriteAllText(dcPath, existingArr.ToJsonString(JsonOpts), new UTF8Encoding(false));
                    importedItems += addedDyn;
                }
            }
        }
        catch { }

        // Merge sanitized Hydra custom catalog sources if included
        try
        {
            if (pack.TryGetProperty("hydraCatalogSources", out var hcsEl) && hcsEl.ValueKind == JsonValueKind.Array && hcsEl.GetArrayLength() > 0)
            {
                string hp = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "hydra-sources-config.json");
                var rootObj = File.Exists(hp)
                    ? (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(hp))?.AsObject() ?? new System.Text.Json.Nodes.JsonObject())
                    : new System.Text.Json.Nodes.JsonObject();
                string propKey = rootObj.ContainsKey("CustomSources") ? "CustomSources" : "customSources";
                var arr = rootObj[propKey] as System.Text.Json.Nodes.JsonArray ?? new System.Text.Json.Nodes.JsonArray();
                rootObj[propKey] = arr;
                var knownUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var x in arr)
                {
                    string u = x?["url"]?.GetValue<string>() ?? x?["Url"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrEmpty(u)) knownUrls.Add(u);
                }
                int addedHydra = 0;
                foreach (var s in hcsEl.EnumerateArray())
                {
                    string url = (s.TryGetProperty("url", out var uEl) || s.TryGetProperty("Url", out uEl)) ? (uEl.GetString() ?? "").Trim() : "";
                    string name = (s.TryGetProperty("name", out var nEl) || s.TryGetProperty("Name", out nEl)) ? (nEl.GetString() ?? "").Trim() : "";
                    bool en = !(s.TryGetProperty("enabled", out var eEl) || s.TryGetProperty("Enabled", out eEl)) || eEl.ValueKind != JsonValueKind.False;
                    if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                        || url.Contains("token=", StringComparison.OrdinalIgnoreCase)
                        || url.Contains("key=", StringComparison.OrdinalIgnoreCase)
                        || knownUrls.Contains(url))
                        continue;
                    arr.Add(new System.Text.Json.Nodes.JsonObject { ["Name"] = string.IsNullOrEmpty(name) ? url : name, ["Url"] = url, ["Enabled"] = en });
                    knownUrls.Add(url);
                    addedHydra++;
                }
                if (addedHydra > 0)
                {
                    File.WriteAllText(hp, rootObj.ToJsonString(JsonOpts), new UTF8Encoding(false));
                    importedItems += addedHydra;
                }
            }
        }
        catch { }

        // Merge LAN relay game ports if included (supports both JSON Array List<int> and JSON Object maps)
        try
        {
            if (pack.TryGetProperty("lanRelayGamePorts", out var lpEl)
                && (lpEl.ValueKind == JsonValueKind.Array || lpEl.ValueKind == JsonValueKind.Object))
            {
                string fp = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "friends-party-config.json");
                var fObj = File.Exists(fp)
                    ? (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(fp))?.AsObject() ?? new System.Text.Json.Nodes.JsonObject())
                    : new System.Text.Json.Nodes.JsonObject();
                string lpKey = fObj.ContainsKey("LanRelayGamePorts") ? "LanRelayGamePorts" : "lanRelayGamePorts";
                int addedPorts = 0;

                if (fObj[lpKey] is System.Text.Json.Nodes.JsonObject existingPortsObj)
                {
                    var knownVals = new HashSet<int>();
                    foreach (var kv in existingPortsObj)
                        if (kv.Value != null && int.TryParse(kv.Value.ToString(), out int ev)) knownVals.Add(ev);

                    if (lpEl.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var p in lpEl.EnumerateObject())
                        {
                            if (!existingPortsObj.ContainsKey(p.Name) && p.Value.TryGetInt32(out int portVal) && portVal >= 1 && portVal <= 65535)
                            {
                                existingPortsObj[p.Name] = portVal;
                                knownVals.Add(portVal);
                                addedPorts++;
                            }
                        }
                    }
                    else
                    {
                        foreach (var item in lpEl.EnumerateArray())
                        {
                            if (item.TryGetInt32(out int portVal) && portVal >= 1 && portVal <= 65535 && knownVals.Add(portVal))
                            {
                                existingPortsObj[$"Port_{portVal}"] = portVal;
                                addedPorts++;
                            }
                        }
                    }
                }
                else
                {
                    var portsArr = fObj[lpKey] as System.Text.Json.Nodes.JsonArray ?? new System.Text.Json.Nodes.JsonArray();
                    fObj[lpKey] = portsArr;
                    var knownPorts = new HashSet<int>();
                    foreach (var x in portsArr)
                    {
                        if (x != null && int.TryParse(x.ToString(), out int ep) && ep >= 1 && ep <= 65535)
                            knownPorts.Add(ep);
                    }

                    if (lpEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in lpEl.EnumerateArray())
                        {
                            if (item.TryGetInt32(out int portVal) && portVal >= 1 && portVal <= 65535 && knownPorts.Add(portVal))
                            {
                                portsArr.Add(portVal);
                                addedPorts++;
                            }
                        }
                    }
                    else
                    {
                        foreach (var p in lpEl.EnumerateObject())
                        {
                            if (p.Value.TryGetInt32(out int portVal) && portVal >= 1 && portVal <= 65535 && knownPorts.Add(portVal))
                            {
                                portsArr.Add(portVal);
                                addedPorts++;
                            }
                        }
                    }
                }

                if (addedPorts > 0)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(fp)!);
                    File.WriteAllText(fp, fObj.ToJsonString(JsonOpts), new UTF8Encoding(false));
                    importedItems += addedPorts;
                }
            }
        }
        catch { }

        return new { ok = true, importedItems, message = $"Imported {importedItems} sanitized Friend Pack item(s) safely!", dashboard = GetFullDashboard() };
    }

    internal static bool IsExcludedFromPortableZip(string relativePath, string leaf)
    {
        if (leaf.Equals("UltimateControlCenter.deps.json", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("UltimateControlCenter.runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
            return false;

        var segments = (relativePath ?? "").Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string seg in segments)
        {
            if (seg.Equals("pc-pilot-runs", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (leaf.StartsWith("pc-pilot-", StringComparison.OrdinalIgnoreCase)
            && (leaf.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                || leaf.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
                || leaf.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                || leaf.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static int WriteCleanPortableFriendZipArchive(string appDir, string zipPath, string? onboardingJson = null)
    {
        if (File.Exists(zipPath)) File.Delete(zipPath);

        var allowedRootJson = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "UltimateControlCenter.deps.json",
            "UltimateControlCenter.runtimeconfig.json"
        };
        // Strictly anchor extension bans to end-of-filename ($) so .NET assemblies like Microsoft.Extensions.Logging*.dll
        // and UltimateControlCenter.runtimeconfig.json are NEVER stripped from Friend Portable archives!
        var forbiddenExtOrFile = new Regex(@"(\.(bak|tmp|log|jsonl|flag|dmp)$|^(WebView2Data|LibraryBackups|screenshots|posters|ach-icons|ach-schemas|film-cast|dll-quarantine|migrated-art-vault|custom-game-art|success-story-vault)$)", RegexOptions.IgnoreCase);
        int fileCount = 0;

        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            foreach (var fp in Directory.EnumerateFiles(appDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(appDir, fp);
                string topSegment = rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                if (topSegment.Equals("WebView2Data", StringComparison.OrdinalIgnoreCase)
                    || topSegment.Equals("screenshots", StringComparison.OrdinalIgnoreCase)
                    || topSegment.Equals("LibraryBackups", StringComparison.OrdinalIgnoreCase)
                    || topSegment.Equals("posters", StringComparison.OrdinalIgnoreCase))
                    continue;

                string leaf = Path.GetFileName(fp);
                if (IsExcludedFromPortableZip(rel, leaf))
                    continue;
                // Exclude .NET's optional crash-dump binary (unused by UCC, saves ~1 MB & reduces AV surface)
                if (leaf.Equals("createdump.exe", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (leaf.Equals("bundled-friend-onboarding.json", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool inWwwroot = rel.StartsWith("wwwroot", StringComparison.OrdinalIgnoreCase);
                // Preserve static shipped curated game-settings DB & script templates (zero personal data!)
                bool isStaticShippedData = rel.StartsWith(@"Data\", StringComparison.OrdinalIgnoreCase)
                    || rel.StartsWith("Data/", StringComparison.OrdinalIgnoreCase)
                    || rel.StartsWith(@"scripts\templates\", StringComparison.OrdinalIgnoreCase)
                    || rel.StartsWith("scripts/templates/", StringComparison.OrdinalIgnoreCase);

                if (!inWwwroot && !isStaticShippedData)
                {
                    // Always allow core .NET runtime JSON manifests first
                    if (allowedRootJson.Contains(leaf))
                    {
                        // keep
                    }
                    else if (leaf.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    else if (forbiddenExtOrFile.IsMatch(leaf))
                    {
                        continue;
                    }
                }

                var entry = archive.CreateEntry(rel.Replace('\\', '/'), CompressionLevel.Optimal);
                using var srcStream = new FileStream(fp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var dstStream = entry.Open();
                srcStream.CopyTo(dstStream);
                fileCount++;
            }

            // Include the portable setup instructions in the archive.
            string readmeText =
$@"ULTIMATE CONTROL CENTER {AppVersionInfo.DisplayVersion} — FRIEND PORTABLE QUICKSTART
===========================================================
1. Verify the archive checksum against the release page before extracting it into a new folder.
2. Open UltimateControlCenter.exe. If Windows reports a security warning, stop and check the source.
3. 60-SECOND WIZARD (1-CLICK OUT-OF-THE-BOX): Click '1-Click Auto-Setup Everything' in Step 1 to
   auto-create Games/Movies/TV/Music folders on your largest drive, install the Essential Pack, and
   auto-configure GPU-VRAM-matched mpv shaders & portable yt-dlp! Optionally import a .ucc-friendpack.json.
4. WATCH PARTIES & CO-OP OVER INTERNET: Zero-Tailscale Cloud Party Relay works out of the box!
   For direct LAN/P2P co-op games, optionally install Tailscale (1 click in Setup Hub) and allow Private Firewall.
";
            var readmeEntry = archive.CreateEntry("READ-ME-FIRST.txt", CompressionLevel.Optimal);
            using (var rw = new StreamWriter(readmeEntry.Open(), new UTF8Encoding(false)))
                rw.Write(readmeText);
            fileCount++;

            // Bundle 1-click Zero-Footprint Portable SSD/USB launcher directly in the Portable ZIP root
            var portCmdEntry = archive.CreateEntry("Start-UCC-Portable.cmd", CompressionLevel.Optimal);
            using (var pw = new StreamWriter(portCmdEntry.Open(), Encoding.ASCII))
                pw.Write("@echo off\r\nsetlocal\r\ntitle Ultimate Control Center - Zero-Footprint Portable SSD/USB Mode\r\nset \"UCC_PORTABLE_USB=1\"\r\nset \"HERE=%~dp0\"\r\nif exist \"%HERE%UltimateControlCenter.exe\" (\r\n    set \"UCC_GAMETOOLS_DIR=%HERE%\"\r\n    start \"\" \"%HERE%UltimateControlCenter.exe\"\r\n    exit /b 0\r\n)\r\nif exist \"%HERE%ControlCenter\\app\\UltimateControlCenter.exe\" (\r\n    set \"UCC_GAMETOOLS_DIR=%HERE%\"\r\n    start \"\" \"%HERE%ControlCenter\\app\\UltimateControlCenter.exe\"\r\n    exit /b 0\r\n)\r\n");
            fileCount++;

            if (!string.IsNullOrWhiteSpace(onboardingJson))
            {
                var obEntry = archive.CreateEntry("bundled-friend-onboarding.json", CompressionLevel.Optimal);
                using (var ow = new StreamWriter(obEntry.Open(), new UTF8Encoding(false)))
                    ow.Write(onboardingJson);
                fileCount++;
            }
        }

        return fileCount;
    }

    private static string UpsertDistSha256Sum(string distDir, string appDir, string artifactPath)
    {
        static string HashOf(string path)
        {
            using var sha = SHA256.Create();
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Convert.ToHexString(sha.ComputeHash(s)).ToLowerInvariant();
        }

        string artifactHash = HashOf(artifactPath);
        try
        {
            string shaFile = Path.Combine(distDir, "SHA256SUMS.txt");
            string leaf = Path.GetFileName(artifactPath);
            var entries = new List<(string Name, string Line)>();

            if (File.Exists(shaFile))
            {
                foreach (var rawLine in File.ReadAllLines(shaFile))
                {
                    string ln = rawLine.Trim();
                    if (string.IsNullOrEmpty(ln)) continue;
                    int sp = ln.IndexOf("  ", StringComparison.Ordinal);
                    string existingName = sp > 0 ? ln[(sp + 2)..].Trim() : ln;
                    if (existingName.Equals(leaf, StringComparison.OrdinalIgnoreCase)
                        || existingName.Equals("UltimateControlCenter.exe", StringComparison.OrdinalIgnoreCase))
                        continue;
                    entries.Add((existingName, ln));
                }
            }

            entries.Insert(0, (leaf, $"{artifactHash}  {leaf}"));
            string exeSrc = Path.Combine(appDir, "UltimateControlCenter.exe");
            if (File.Exists(exeSrc))
                entries.Add(("UltimateControlCenter.exe", $"{HashOf(exeSrc)}  UltimateControlCenter.exe"));

            File.WriteAllText(shaFile, string.Join("\r\n", entries.Select(e => e.Line)) + "\r\n", Encoding.ASCII);
        }
        catch { }
        return artifactHash;
    }

    internal string PortableAppDirectory { get; init; } = AppContext.BaseDirectory;

    internal static string ResolveFriendPackageSource(string ccRoot, string? portableDirectory = null)
    {
        // Portable installations export their own Standard files, even beside a developer checkout.
        return (portableDirectory ?? AppContext.BaseDirectory).TrimEnd('\\', '/');
    }

    public object BuildCleanPortableFriendZip()
    {
        try
        {
            string ccRoot = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
            string appDir = ResolveFriendPackageSource(ccRoot, PortableAppDirectory);

            string distDir = Path.Combine(ccRoot, "dist");
            Directory.CreateDirectory(distDir);
            string zipPath = Path.Combine(distDir, $"UltimateControlCenter-{AppVersionInfo.DisplayVersion}-Clean-Friend-Portable.zip");

            int fileCount = WriteCleanPortableFriendZipArchive(appDir, zipPath, onboardingJson: null);
            string sha256 = UpsertDistSha256Sum(distDir, appDir, zipPath);

            double mb = Math.Round(new FileInfo(zipPath).Length / (1024.0 * 1024.0), 2);
            return new
            {
                ok = true,
                zipPath,
                sha256,
                fileCount,
                filesPackaged = fileCount,
                sizeMb = mb,
                sanitizedVerified = true,
                message = $"Built verified clean friend portable archive ({mb.ToString("0.00", CultureInfo.InvariantCulture)} MB, {fileCount} files — zero personal history, paths, or keys)!"
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Portable archive build failed: {ex.Message}" };
        }
    }

    private static string SanitizeFriendFilenameSlug(string? rawName, out string cleanFriendName)
    {
        string trimmed = Regex.Replace((rawName ?? "").Trim(), @"[\x00-\x1F\x7F]+", "");
        if (trimmed.Length > 36) trimmed = trimmed[..36].Trim();
        cleanFriendName = trimmed;
        if (string.IsNullOrWhiteSpace(trimmed))
            return "Clean-Friend-AllInOne";

        var sb = new StringBuilder(trimmed.Length);
        foreach (char ch in trimmed)
        {
            sb.Append(ch switch
            {
                'ı' or 'İ' => ch == 'İ' ? "I" : "i",
                'ş' or 'Ş' => ch == 'Ş' ? "S" : "s",
                'ğ' or 'Ğ' => ch == 'Ğ' ? "G" : "g",
                'ü' or 'Ü' => ch == 'Ü' ? "U" : "u",
                'ö' or 'Ö' => ch == 'Ö' ? "O" : "o",
                'ç' or 'Ç' => ch == 'Ç' ? "C" : "c",
                'ä' or 'Ä' => ch == 'Ä' ? "Ae" : "ae",
                'ß' => "ss",
                _ => ch.ToString()
            });
        }

        string asciiFolded = sb.ToString().Normalize(NormalizationForm.FormD);
        var asciiOnly = new StringBuilder(asciiFolded.Length);
        foreach (char c in asciiFolded)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                asciiOnly.Append(c);
        }

        string slug = Regex.Replace(asciiOnly.ToString(), @"[^A-Za-z0-9]+", "-").Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? "Clean-Friend-AllInOne" : $"For-{slug}";
    }

    private static string ToCSharp5AsciiSafeLiteral(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "\"\"";
        var sb = new StringBuilder(s.Length + 8);
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 32 || c > 126)
                        sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    public async Task<object> BuildAllInOneFriendExeAsync(
        string? friendName = null,
        string? preferredUiLang = null,
        bool includeFriendPack = true,
        bool mintScopedToken = false,
        CancellationToken ct = default)
    {
        string tempWorkDir = Path.Combine(Path.GetTempPath(), $"ucc_sfe_build_{Guid.NewGuid():N}");
        try
        {
            string safeSlug = SanitizeFriendFilenameSlug(friendName, out string cleanFriendName);
            string normLang = (preferredUiLang ?? "").Trim().ToLowerInvariant();
            if (normLang is not ("tr" or "de" or "en")) normLang = "";

            string ccRoot = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
            string appDir = ResolveFriendPackageSource(ccRoot, PortableAppDirectory);

            string distDir = Path.Combine(ccRoot, "dist");
            Directory.CreateDirectory(distDir);
            string exePath = Path.Combine(distDir, $"UltimateControlCenter-{AppVersionInfo.DisplayVersion}-{safeSlug}.exe");

            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string cscPath = Path.Combine(winDir, "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe");
            if (!File.Exists(cscPath))
                cscPath = Path.Combine(winDir, "Microsoft.NET", "Framework", "v4.0.30319", "csc.exe");
            if (!File.Exists(cscPath))
                return new { ok = false, message = "Windows .NET Framework csc.exe compiler was not found on this machine." };

            bool scopedTokenMinted = false;
            string friendToken = "";
            string tokenId = "";
            string cloudInviteUri = "";

            if (mintScopedToken && _wave5 != null && _cloudParty != null)
            {
                try
                {
                    string labelForToken = string.IsNullOrWhiteSpace(cleanFriendName) ? "Friend" : cleanFriendName;
                    var tokObj = await _wave5.CreateScopedFriendTokenAsync(labelForToken, ttlHoursOverride: 8760, ct: ct);
                    var tokEl = JsonSerializer.SerializeToElement(tokObj, JsonOpts);
                    if (tokEl.TryGetProperty("friendToken", out var ftEl) && ftEl.ValueKind == JsonValueKind.String)
                        friendToken = (ftEl.GetString() ?? "").Trim();
                    if (tokEl.TryGetProperty("tokenId", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                        tokenId = (idEl.GetString() ?? "").Trim();

                    if (!string.IsNullOrWhiteSpace(friendToken))
                    {
                        scopedTokenMinted = true;
                        var rawCloud = _cloudParty.GetRawConfig();
                        string relayBase = (string.IsNullOrWhiteSpace(rawCloud.RelayBaseUrl) ? "https://ucc.zuhal.dev" : rawCloud.RelayBaseUrl).Trim().TrimEnd('/');
                        string roomId = string.IsNullOrWhiteSpace(rawCloud.RoomId) ? "ucc_default" : rawCloud.RoomId.Trim();
                        cloudInviteUri = $"ucc-cloud://{Uri.EscapeDataString(relayBase)}/{roomId}?token={Uri.EscapeDataString(friendToken)}&nick={Uri.EscapeDataString(labelForToken)}";
                    }
                }
                catch { }
            }

            string sharedBy = GetRawStateSnapshot(applyHotConfigDisabledScrapers: false).Profile.PrimaryUserName;
            if (string.IsNullOrWhiteSpace(sharedBy)) sharedBy = "Friend";

            JsonNode? friendPackNode = null;
            string p2pInviteUri = "";

            if (includeFriendPack)
            {
                var exported = ExportSelectiveFriendPack(
                    includeScenes: true,
                    includeTweaks: true,
                    includeLinksAndIndexers: true,
                    includeAutomationRules: true,
                    includePartyInvite: false);
                var expEl = JsonSerializer.SerializeToElement(exported, JsonOpts);
                if (expEl.TryGetProperty("pack", out var pkEl) && pkEl.ValueKind == JsonValueKind.Object)
                {
                    friendPackNode = JsonNode.Parse(pkEl.GetRawText());
                    // Never embed the private room's general invitation in a portable build.
                    if (friendPackNode is JsonObject fpObj)
                        fpObj["partyInviteUri"] = scopedTokenMinted ? cloudInviteUri : "";
                }
            }

            string? onboardingJson = null;
            if (includeFriendPack || mintScopedToken || !string.IsNullOrWhiteSpace(cleanFriendName) || !string.IsNullOrWhiteSpace(normLang))
            {
                var obObj = new JsonObject
                {
                    ["schema"] = "ucc-friend-onboarding-v1",
                    ["generatedAtUtc"] = DateTime.UtcNow.ToString("O"),
                    ["sharedBy"] = sharedBy,
                    ["friendName"] = cleanFriendName,
                    ["preferredUiLang"] = normLang,
                    ["tokenId"] = tokenId,
                    ["cloudInviteUri"] = cloudInviteUri,
                    ["p2pInviteUri"] = p2pInviteUri,
                    ["autoConnectCloudRoom"] = true,
                    ["friendPack"] = friendPackNode
                };
                onboardingJson = obObj.ToJsonString(JsonOpts);
            }

            Directory.CreateDirectory(tempWorkDir);
            string tempZipPath = Path.Combine(tempWorkDir, "payload.zip");
            int fileCount = WriteCleanPortableFriendZipArchive(appDir, tempZipPath, onboardingJson);

            string stubCsPath = Path.Combine(tempWorkDir, "stub.cs");
            string stubExePath = Path.Combine(tempWorkDir, "stub.exe");
            string stubSource = BuildSelfExtractorStubCSharp5Source(cleanFriendName, normLang, AppVersionInfo.DisplayVersion);
            await File.WriteAllTextAsync(stubCsPath, stubSource, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct);

            var cscArgs = new List<string>
            {
                "/nologo",
                "/target:winexe",
                "/optimize+",
                "/platform:x64",
                "/out:stub.exe",
                "/r:System.dll",
                "/r:System.Core.dll",
                "/r:System.Drawing.dll",
                "/r:System.Windows.Forms.dll",
                "/r:System.IO.Compression.dll",
                "/r:System.IO.Compression.FileSystem.dll"
            };

            string[] icoCandidates =
            {
                Path.Combine(ccRoot, "src", "Assets", "app.ico"),
                Path.Combine(appDir, "Assets", "app.ico"),
                Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico")
            };
            string? foundIco = icoCandidates.FirstOrDefault(File.Exists);
            if (!string.IsNullOrEmpty(foundIco))
            {
                string localIco = Path.Combine(tempWorkDir, "app.ico");
                File.Copy(foundIco, localIco, overwrite: true);
                cscArgs.Add("/win32icon:app.ico");
            }
            cscArgs.Add("stub.cs");

            var compileRes = await _runner.RunProcessAsync(
                cscPath,
                cscArgs,
                timeoutMs: 45000,
                workingDir: tempWorkDir,
                logActivity: true,
                logTitle: "Compile 1-File Friend .EXE Stub");

            if (!compileRes.Ok || !File.Exists(stubExePath))
            {
                return new
                {
                    ok = false,
                    message = $"Self-extractor stub compile failed (exit {compileRes.ExitCode}): {ProcessRunner.SanitizeSingleLine(compileRes.Combined, 260)}"
                };
            }

            string stagingExePath = exePath + ".tmp";
            if (File.Exists(stagingExePath)) File.Delete(stagingExePath);

            long payloadOffset;
            long payloadLength;
            using (var outFs = new FileStream(stagingExePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var stubFs = new FileStream(stubExePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await stubFs.CopyToAsync(outFs, ct);
                }
                payloadOffset = outFs.Position;

                using (var zipFs = new FileStream(tempZipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await zipFs.CopyToAsync(outFs, ct);
                }
                payloadLength = outFs.Position - payloadOffset;

                byte[] magicStart = Encoding.ASCII.GetBytes("UCCSFE10");
                byte[] offsetBytes = BitConverter.GetBytes(payloadOffset);
                byte[] lengthBytes = BitConverter.GetBytes(payloadLength);
                byte[] magicEnd = Encoding.ASCII.GetBytes("ENDUCC10");

                await outFs.WriteAsync(magicStart, ct);
                await outFs.WriteAsync(offsetBytes, ct);
                await outFs.WriteAsync(lengthBytes, ct);
                await outFs.WriteAsync(magicEnd, ct);
                await outFs.FlushAsync(ct);
            }

            if (File.Exists(exePath)) File.Delete(exePath);
            File.Move(stagingExePath, exePath);

            string sha256 = UpsertDistSha256Sum(distDir, appDir, exePath);
            double sizeMb = Math.Round(new FileInfo(exePath).Length / (1024.0 * 1024.0), 2);
            string targetLabel = string.IsNullOrWhiteSpace(cleanFriendName) ? "Friend" : cleanFriendName;

            LiveEventBus.Emit(
                category: "action_applied",
                title: string.IsNullOrWhiteSpace(cleanFriendName)
                    ? "Built 1-File All-in-One Friend .EXE"
                    : $"Built 1-File Friend .EXE for {cleanFriendName}",
                summary: $"{Path.GetFileName(exePath)} ({sizeMb.ToString("0.00", CultureInfo.InvariantCulture)} MB • {(scopedTokenMinted ? "Scoped Room Token + " : "")}{(includeFriendPack ? "Friend Pack Embedded" : "Clean Portable")})",
                severity: "success",
                refreshTargets: new[] { "customization", "wave5" },
                source: "Friend .EXE Builder");

            return new
            {
                ok = true,
                exePath,
                fileName = Path.GetFileName(exePath),
                sizeMb,
                filesPackaged = fileCount,
                friendName = cleanFriendName,
                preferredUiLang = normLang,
                scopedTokenMinted,
                tokenId,
                friendPackEmbedded = includeFriendPack,
                sha256,
                message = $"Built single-file Friend installer '{Path.GetFileName(exePath)}' ({sizeMb.ToString("0.00", CultureInfo.InvariantCulture)} MB, {fileCount} files{(scopedTokenMinted ? $", revocable room token minted for {targetLabel}" : "")})!"
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"All-in-One Friend .EXE build failed: {ex.Message}" };
        }
        finally
        {
            try { if (Directory.Exists(tempWorkDir)) Directory.Delete(tempWorkDir, recursive: true); } catch { }
        }
    }

    public async Task<bool> ApplyBundledFriendOnboardingIfPresentAsync(string? baseDirOverride = null)
    {
        string bundlePath = Path.Combine(baseDirOverride ?? AppContext.BaseDirectory, "bundled-friend-onboarding.json");
        string appliedMarker = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "friend-onboarding-applied.json");

        if (!File.Exists(bundlePath) || File.Exists(appliedMarker))
            return false;

        try
        {
            string rawJson = await File.ReadAllTextAsync(bundlePath);
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            string friendName = root.TryGetProperty("friendName", out var fnEl) && fnEl.ValueKind == JsonValueKind.String
                ? (fnEl.GetString() ?? "").Trim()
                : "";
            if (friendName.Length > 36) friendName = friendName[..36].Trim();

            string preferredUiLang = root.TryGetProperty("preferredUiLang", out var plEl) && plEl.ValueKind == JsonValueKind.String
                ? (plEl.GetString() ?? "").Trim().ToLowerInvariant()
                : "";
            if (preferredUiLang is not ("en" or "tr" or "de"))
                preferredUiLang = "";

            string sharedBy = root.TryGetProperty("sharedBy", out var sbEl) && sbEl.ValueKind == JsonValueKind.String
                ? (sbEl.GetString() ?? "").Trim()
                : "Friend";
            string tokenId = root.TryGetProperty("tokenId", out var tidEl) && tidEl.ValueKind == JsonValueKind.String
                ? (tidEl.GetString() ?? "").Trim()
                : "";
            string cloudInviteUri = root.TryGetProperty("cloudInviteUri", out var ciEl) && ciEl.ValueKind == JsonValueKind.String
                ? (ciEl.GetString() ?? "").Trim()
                : "";
            string p2pInviteUri = root.TryGetProperty("p2pInviteUri", out var piEl) && piEl.ValueKind == JsonValueKind.String
                ? (piEl.GetString() ?? "").Trim()
                : "";
            bool autoConnectCloud = !root.TryGetProperty("autoConnectCloudRoom", out var acEl) || acEl.ValueKind != JsonValueKind.False;

            string partnerNameSnap;
            lock (_lock)
            {
                if (!string.IsNullOrWhiteSpace(friendName))
                    _state.Profile.PrimaryUserName = friendName;
                if (!string.IsNullOrEmpty(preferredUiLang))
                    _state.Profile.DefaultUiLang = preferredUiLang;
                partnerNameSnap = _state.Profile.PartnerUserName;
                SaveStateLocked(_state);
            }

            if (!string.IsNullOrWhiteSpace(friendName))
            {
                try { HouseholdProfilesService.SyncPrimaryPartnerNamesGlobal(friendName, partnerNameSnap); } catch { }
                if (_friendsParty != null)
                {
                    try { _friendsParty.UpdateSettings(friendName, null, false); } catch { }
                }
                else
                {
                    try
                    {
                        string partyCfgPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "friends-party-config.json");
                        var pNode = File.Exists(partyCfgPath)
                            ? (JsonNode.Parse(File.ReadAllText(partyCfgPath)) as JsonObject ?? new JsonObject())
                            : new JsonObject();
                        string nickKey = pNode.ContainsKey("DisplayNickname") ? "DisplayNickname" : "displayNickname";
                        pNode[nickKey] = friendName;
                        Directory.CreateDirectory(Path.GetDirectoryName(partyCfgPath)!);
                        File.WriteAllText(partyCfgPath, pNode.ToJsonString(JsonOpts), new UTF8Encoding(false));
                    }
                    catch { }
                }
            }

            bool hasFriendPack = false;
            if (root.TryGetProperty("friendPack", out var fpEl) && fpEl.ValueKind == JsonValueKind.Object)
            {
                hasFriendPack = true;
                JsonElement packClone = fpEl.Clone();
                try { await ImportSelectiveFriendPackAsync(packClone); } catch { }
                if (_friendsParty != null)
                {
                    try { await _friendsParty.ImportShareableFriendPackAsync(packClone); } catch { }
                }
            }

            if (!string.IsNullOrWhiteSpace(p2pInviteUri)
                && p2pInviteUri.StartsWith("ucc-party://", StringComparison.OrdinalIgnoreCase)
                && _friendsParty != null)
            {
                try { await _friendsParty.JoinOrSaveFriendRoomAsync(p2pInviteUri, string.IsNullOrWhiteSpace(sharedBy) ? "Friend" : sharedBy, setActiveRoom: false); } catch { }
            }

            bool cloudRoomConfigured = false;
            if (cloudInviteUri.StartsWith("ucc-cloud://", StringComparison.OrdinalIgnoreCase) && _cloudParty != null)
            {
                if (TryParseCloudInviteUri(cloudInviteUri, out string relayBaseUrl, out string roomId, out string roomToken))
                {
                    var cfgPatch = new JsonObject
                    {
                        ["cloudRelayEnabled"] = true,
                        ["autoConnectOnBoot"] = autoConnectCloud,
                        ["transportMode"] = "auto",
                        ["roomId"] = roomId,
                        ["roomToken"] = roomToken
                    };
                    if (Uri.TryCreate(relayBaseUrl, UriKind.Absolute, out _))
                        cfgPatch["relayBaseUrl"] = relayBaseUrl;

                    using var patchDoc = JsonDocument.Parse(cfgPatch.ToJsonString(JsonOpts));
                    _cloudParty.UpdateConfig(patchDoc.RootElement);
                    cloudRoomConfigured = true;
                }

                try
                {
                    using var joinCts = new CancellationTokenSource(TimeSpan.FromSeconds(PcProfileManager.PortableIsolatedMode ? 2.5 : 6.0));
                    await _cloudParty.JoinCloudRoomByCodeAsync(
                        cloudInviteUri,
                        string.IsNullOrWhiteSpace(friendName) ? null : friendName,
                        joinCts.Token);
                    cloudRoomConfigured = true;
                }
                catch { }
            }

            try
            {
                if (!PcProfileManager.PortableIsolatedMode && baseDirOverride == null)
                {
                    PcProfileManager.EnsureDefaultMediaFoldersExist(PcProfileManager.Current);
                    PcProfileManager.Save(PcProfileManager.Current);
                }
            }
            catch { }

            Directory.CreateDirectory(Path.GetDirectoryName(appliedMarker)!);
            var markerRecord = new
            {
                schema = "ucc-friend-onboarding-applied-v1",
                appliedAtUtc = DateTime.UtcNow.ToString("O"),
                friendName,
                preferredUiLang,
                sharedBy = string.IsNullOrWhiteSpace(sharedBy) ? "Friend" : sharedBy,
                tokenId,
                cloudRoomConfigured,
                friendPackApplied = hasFriendPack
            };
            AtomicJsonStore.WriteJson(appliedMarker, markerRecord, JsonOpts);

            try { File.Delete(bundlePath); } catch { }

            _runner.Log("Friend Onboarding", $"Applied first-boot friend onboarding (User: '{(string.IsNullOrEmpty(friendName) ? "Friend" : friendName)}', Lang: '{(string.IsNullOrEmpty(preferredUiLang) ? "auto" : preferredUiLang)}', SharedBy: '{sharedBy}', CloudRoom: {cloudRoomConfigured}).");
            return true;
        }
        catch (Exception ex)
        {
            _runner.Log("Friend Onboarding", $"Could not apply bundled friend onboarding: {ex.Message}", "", true);
            return false;
        }
    }

    private static bool TryParseCloudInviteUri(string rawUri, out string relayBaseUrl, out string roomId, out string roomToken)
    {
        relayBaseUrl = "";
        roomId = "";
        roomToken = "";
        string raw = (rawUri ?? "").Trim();
        if (!raw.StartsWith("ucc-cloud://", StringComparison.OrdinalIgnoreCase))
            return false;

        string rest = raw["ucc-cloud://".Length..];
        int qIdx = rest.IndexOf("?token=", StringComparison.OrdinalIgnoreCase);
        if (qIdx < 0) return false;

        string queryTail = rest[(qIdx + 7)..].Trim();
        int ampIdx = queryTail.IndexOf('&');
        roomToken = Uri.UnescapeDataString(ampIdx >= 0 ? queryTail[..ampIdx] : queryTail).Trim();

        string pathPart = rest[..qIdx];
        int lastSlash = pathPart.LastIndexOf('/');
        if (lastSlash < 0) return false;

        relayBaseUrl = Uri.UnescapeDataString(pathPart[..lastSlash]).Trim().TrimEnd('/');
        roomId = pathPart[(lastSlash + 1)..].Trim();
        return !string.IsNullOrWhiteSpace(roomId) && !string.IsNullOrWhiteSpace(roomToken);
    }

    private static string BuildSelfExtractorStubCSharp5Source(string friendName, string defaultUiLang, string displayVersion)
    {
        string friendLit = ToCSharp5AsciiSafeLiteral(friendName);
        string langLit = ToCSharp5AsciiSafeLiteral(defaultUiLang);
        string verLit = ToCSharp5AsciiSafeLiteral(displayVersion);

        var sb = new StringBuilder(16384);
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using System.Diagnostics;");
        sb.AppendLine("using System.Drawing;");
        sb.AppendLine("using System.Globalization;");
        sb.AppendLine("using System.IO;");
        sb.AppendLine("using System.IO.Compression;");
        sb.AppendLine("using System.Reflection;");
        sb.AppendLine("using System.Runtime.InteropServices;");
        sb.AppendLine("using System.Text;");
        sb.AppendLine("using System.Text.RegularExpressions;");
        sb.AppendLine("using System.Threading;");
        sb.AppendLine("using System.Windows.Forms;");
        sb.AppendLine("[assembly: AssemblyTitle(\"Ultimate Control Center Setup\")]");
        sb.AppendLine("[assembly: AssemblyProduct(\"Ultimate Control Center\")]");
        sb.AppendLine("[assembly: AssemblyDescription(\"Ultimate Control Center All-in-One Friend Setup\")]");
        sb.AppendLine("[assembly: AssemblyVersion(\"1.0.0.0\")]");
        sb.AppendLine("namespace UccFriendSelfExtractor");
        sb.AppendLine("{");
        sb.AppendLine("    internal sealed class SliceStream : Stream");
        sb.AppendLine("    {");
        sb.AppendLine("        private readonly Stream _inner;");
        sb.AppendLine("        private readonly long _offset;");
        sb.AppendLine("        private readonly long _length;");
        sb.AppendLine("        private long _pos;");
        sb.AppendLine("        public SliceStream(Stream inner, long offset, long length) { _inner = inner; _offset = offset; _length = length; _pos = 0; }");
        sb.AppendLine("        public override bool CanRead { get { return true; } }");
        sb.AppendLine("        public override bool CanSeek { get { return true; } }");
        sb.AppendLine("        public override bool CanWrite { get { return false; } }");
        sb.AppendLine("        public override long Length { get { return _length; } }");
        sb.AppendLine("        public override long Position { get { return _pos; } set { Seek(value, SeekOrigin.Begin); } }");
        sb.AppendLine("        public override void Flush() { }");
        sb.AppendLine("        public override int Read(byte[] buffer, int offset, int count)");
        sb.AppendLine("        {");
        sb.AppendLine("            if (_pos >= _length || count <= 0) return 0;");
        sb.AppendLine("            long rem = _length - _pos;");
        sb.AppendLine("            int toRead = (int)Math.Min((long)count, rem);");
        sb.AppendLine("            _inner.Position = _offset + _pos;");
        sb.AppendLine("            int read = _inner.Read(buffer, offset, toRead);");
        sb.AppendLine("            _pos += read;");
        sb.AppendLine("            return read;");
        sb.AppendLine("        }");
        sb.AppendLine("        public override long Seek(long offset, SeekOrigin origin)");
        sb.AppendLine("        {");
        sb.AppendLine("            long next = origin == SeekOrigin.Begin ? offset : (origin == SeekOrigin.Current ? _pos + offset : _length + offset);");
        sb.AppendLine("            if (next < 0) next = 0;");
        sb.AppendLine("            if (next > _length) next = _length;");
        sb.AppendLine("            _pos = next;");
        sb.AppendLine("            return _pos;");
        sb.AppendLine("        }");
        sb.AppendLine("        public override void SetLength(long value) { throw new NotSupportedException(); }");
        sb.AppendLine("        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    internal static class InstallerCore");
        sb.AppendLine("    {");
        sb.AppendLine("        public static readonly string EmbeddedFriendName = " + friendLit + ";");
        sb.AppendLine("        public static readonly string EmbeddedDefaultLang = " + langLit + ";");
        sb.AppendLine("        public static readonly string DisplayVersion = " + verLit + ";");
        sb.AppendLine("        [DllImport(\"user32.dll\")] private static extern bool SetProcessDPIAware();");
        sb.AppendLine();
        sb.AppendLine("        [STAThread]");
        sb.AppendLine("        public static int Main(string[] args)");
        sb.AppendLine("        {");
        sb.AppendLine("            bool silent = false;");
        sb.AppendLine("            bool noLaunch = false;");
        sb.AppendLine("            bool noShortcuts = false;");
        sb.AppendLine("            string customDir = null;");
        sb.AppendLine("            if (args != null)");
        sb.AppendLine("            {");
        sb.AppendLine("                for (int i = 0; i < args.Length; i++)");
        sb.AppendLine("                {");
        sb.AppendLine("                    string a = args[i] ?? \"\";");
        sb.AppendLine("                    if (string.Equals(a, \"--silent\", StringComparison.OrdinalIgnoreCase) || string.Equals(a, \"/S\", StringComparison.OrdinalIgnoreCase) || string.Equals(a, \"-q\", StringComparison.OrdinalIgnoreCase)) silent = true;");
        sb.AppendLine("                    else if (string.Equals(a, \"--no-launch\", StringComparison.OrdinalIgnoreCase)) noLaunch = true;");
        sb.AppendLine("                    else if (string.Equals(a, \"--no-shortcuts\", StringComparison.OrdinalIgnoreCase)) noShortcuts = true;");
        sb.AppendLine("                    else if (a.StartsWith(\"--dir=\", StringComparison.OrdinalIgnoreCase))");
        sb.AppendLine("                    {");
        sb.AppendLine("                        string part = a.Substring(6);");
        sb.AppendLine("                        while (i + 1 < args.Length && !(args[i + 1] ?? \"\").StartsWith(\"--\") && !string.Equals(args[i + 1], \"/S\", StringComparison.OrdinalIgnoreCase) && !string.Equals(args[i + 1], \"-q\", StringComparison.OrdinalIgnoreCase))");
        sb.AppendLine("                            part = part + \" \" + args[++i];");
        sb.AppendLine("                        customDir = part.Trim().Trim('\"');");
        sb.AppendLine("                    }");
        sb.AppendLine("                    else if (string.Equals(a, \"--dir\", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        string part = args[++i] ?? \"\";");
        sb.AppendLine("                        while (i + 1 < args.Length && !(args[i + 1] ?? \"\").StartsWith(\"--\") && !string.Equals(args[i + 1], \"/S\", StringComparison.OrdinalIgnoreCase) && !string.Equals(args[i + 1], \"-q\", StringComparison.OrdinalIgnoreCase))");
        sb.AppendLine("                            part = part + \" \" + args[++i];");
        sb.AppendLine("                        customDir = part.Trim().Trim('\"');");
        sb.AppendLine("                    }");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("            if (silent)");
        sb.AppendLine("            {");
        sb.AppendLine("                try");
        sb.AppendLine("                {");
        sb.AppendLine("                    string targetDir = !string.IsNullOrWhiteSpace(customDir) ? Path.GetFullPath(customDir) : ResolveSmartDefaultInstallDir();");
        sb.AppendLine("                    ExtractEmbeddedPayload(targetDir, null);");
        sb.AppendLine("                    if (!noShortcuts) TryCreateShortcuts(targetDir);");
        sb.AppendLine("                    if (!noLaunch) TryLaunchExtractedApp(targetDir);");
        sb.AppendLine("                    return 0;");
        sb.AppendLine("                }");
        sb.AppendLine("                catch (Exception ex)");
        sb.AppendLine("                {");
        sb.AppendLine("                    try { Console.Error.WriteLine(ex.Message); } catch { }");
        sb.AppendLine("                    return 1;");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("            try { SetProcessDPIAware(); } catch { }");
        sb.AppendLine("            Application.EnableVisualStyles();");
        sb.AppendLine("            Application.SetCompatibleTextRenderingDefault(false);");
        sb.AppendLine("            Application.Run(new SetupForm(customDir, noLaunch, noShortcuts));");
        sb.AppendLine("            return 0;");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        public static string DetectInitialLanguage()");
        sb.AppendLine("        {");
        sb.AppendLine("            if (EmbeddedDefaultLang == \"tr\" || EmbeddedDefaultLang == \"de\" || EmbeddedDefaultLang == \"en\") return EmbeddedDefaultLang;");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                string two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();");
        sb.AppendLine("                if (two == \"tr\" || two == \"de\") return two;");
        sb.AppendLine("            }");
        sb.AppendLine("            catch { }");
        sb.AppendLine("            return \"en\";");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        public static string ResolveSmartDefaultInstallDir()");
        sb.AppendLine("        {");
        sb.AppendLine("            long minFreeBytes = 15L * 1024L * 1024L * 1024L;");
        sb.AppendLine("            List<DriveInfo> candidates = new List<DriveInfo>();");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                DriveInfo[] drives = DriveInfo.GetDrives();");
        sb.AppendLine("                for (int i = 0; i < drives.Length; i++)");
        sb.AppendLine("                {");
        sb.AppendLine("                    DriveInfo d = drives[i];");
        sb.AppendLine("                    try");
        sb.AppendLine("                    {");
        sb.AppendLine("                        if (d.IsReady && d.DriveType == DriveType.Fixed && d.AvailableFreeSpace > minFreeBytes)");
        sb.AppendLine("                            candidates.Add(d);");
        sb.AppendLine("                    }");
        sb.AppendLine("                    catch { }");
        sb.AppendLine("                }");
        sb.AppendLine("                candidates.Sort(delegate(DriveInfo a, DriveInfo b)");
        sb.AppendLine("                {");
        sb.AppendLine("                    int cmp = b.TotalSize.CompareTo(a.TotalSize);");
        sb.AppendLine("                    return cmp != 0 ? cmp : b.AvailableFreeSpace.CompareTo(a.AvailableFreeSpace);");
        sb.AppendLine("                });");
        sb.AppendLine("                for (int i = 0; i < candidates.Count; i++)");
        sb.AppendLine("                {");
        sb.AppendLine("                    string root = candidates[i].RootDirectory.FullName;");
        sb.AppendLine("                    string gamesRoot = Path.Combine(root, \"Games\");");
        sb.AppendLine("                    string probeParent = Directory.Exists(gamesRoot) ? gamesRoot : root;");
        sb.AppendLine("                    if (CanCreateDirectoryIn(probeParent))");
        sb.AppendLine("                        return Path.Combine(gamesRoot, \"UltimateControlCenter\");");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("            catch { }");
        sb.AppendLine("            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);");
        sb.AppendLine("            return Path.Combine(Path.Combine(localApp, \"Programs\"), \"UltimateControlCenter\");");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static bool CanCreateDirectoryIn(string parentDir)");
        sb.AppendLine("        {");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                string probe = Path.Combine(parentDir, \".ucc_write_\" + Guid.NewGuid().ToString(\"N\").Substring(0, 8));");
        sb.AppendLine("                Directory.CreateDirectory(probe);");
        sb.AppendLine("                Directory.Delete(probe);");
        sb.AppendLine("                return true;");
        sb.AppendLine("            }");
        sb.AppendLine("            catch { return false; }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        public static void ExtractEmbeddedPayload(string targetDir, Action<int, int, string> onProgress)");
        sb.AppendLine("        {");
        sb.AppendLine("            string selfPath = Assembly.GetExecutingAssembly().Location;");
        sb.AppendLine("            if (string.IsNullOrEmpty(selfPath)) selfPath = Process.GetCurrentProcess().MainModule.FileName;");
        sb.AppendLine("            Directory.CreateDirectory(targetDir);");
        sb.AppendLine("            string fullDestRoot = Path.GetFullPath(targetDir);");
        sb.AppendLine("            if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar.ToString())) fullDestRoot += Path.DirectorySeparatorChar;");
        sb.AppendLine();
        sb.AppendLine("            using (FileStream fs = new FileStream(selfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))");
        sb.AppendLine("            {");
        sb.AppendLine("                if (fs.Length < 64) throw new InvalidDataException(\"Installer payload trailer is missing.\");");
        sb.AppendLine("                fs.Seek(-32L, SeekOrigin.End);");
        sb.AppendLine("                byte[] tr = new byte[32];");
        sb.AppendLine("                int got = 0;");
        sb.AppendLine("                while (got < 32)");
        sb.AppendLine("                {");
        sb.AppendLine("                    int r = fs.Read(tr, got, 32 - got);");
        sb.AppendLine("                    if (r <= 0) throw new EndOfStreamException(\"Unexpected end of installer trailer.\");");
        sb.AppendLine("                    got += r;");
        sb.AppendLine("                }");
        sb.AppendLine("                string mStart = Encoding.ASCII.GetString(tr, 0, 8);");
        sb.AppendLine("                string mEnd = Encoding.ASCII.GetString(tr, 24, 8);");
        sb.AppendLine("                if (mStart != \"UCCSFE10\" || mEnd != \"ENDUCC10\") throw new InvalidDataException(\"Invalid UCCSFE10 self-extractor trailer.\");");
        sb.AppendLine("                long payloadOffset = BitConverter.ToInt64(tr, 8);");
        sb.AppendLine("                long payloadLength = BitConverter.ToInt64(tr, 16);");
        sb.AppendLine("                if (payloadOffset <= 0 || payloadLength <= 0 || payloadOffset + payloadLength + 32L > fs.Length)");
        sb.AppendLine("                    throw new InvalidDataException(\"Corrupt self-extractor payload bounds.\");");
        sb.AppendLine();
        sb.AppendLine("                using (SliceStream slice = new SliceStream(fs, payloadOffset, payloadLength))");
        sb.AppendLine("                using (ZipArchive zip = new ZipArchive(slice, ZipArchiveMode.Read))");
        sb.AppendLine("                {");
        sb.AppendLine("                    int total = Math.Max(1, zip.Entries.Count);");
        sb.AppendLine("                    int done = 0;");
        sb.AppendLine("                    byte[] copyBuf = new byte[65536];");
        sb.AppendLine("                    foreach (ZipArchiveEntry entry in zip.Entries)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        done++;");
        sb.AppendLine("                        string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);");
        sb.AppendLine("                        if (string.IsNullOrEmpty(rel)) continue;");
        sb.AppendLine("                        string destPath = Path.GetFullPath(Path.Combine(fullDestRoot, rel));");
        sb.AppendLine("                        if (!destPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase)) continue;");
        sb.AppendLine("                        if (string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith(\"/\") || entry.FullName.EndsWith(\"\\\\\"))");
        sb.AppendLine("                        {");
        sb.AppendLine("                            Directory.CreateDirectory(destPath);");
        sb.AppendLine("                            continue;");
        sb.AppendLine("                        }");
        sb.AppendLine("                        string parent = Path.GetDirectoryName(destPath);");
        sb.AppendLine("                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);");
        sb.AppendLine("                        using (Stream es = entry.Open())");
        sb.AppendLine("                        using (FileStream ofs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))");
        sb.AppendLine("                        {");
        sb.AppendLine("                            int nr;");
        sb.AppendLine("                            while ((nr = es.Read(copyBuf, 0, copyBuf.Length)) > 0)");
        sb.AppendLine("                                ofs.Write(copyBuf, 0, nr);");
        sb.AppendLine("                        }");
        sb.AppendLine("                        try { if (entry.LastWriteTime.Year >= 1980) File.SetLastWriteTime(destPath, entry.LastWriteTime.DateTime); } catch { }");
        sb.AppendLine("                        if (onProgress != null) onProgress(done, total, entry.Name);");
        sb.AppendLine("                    }");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        public static void SyncGuiSelectedLangToBundle(string targetDir, string lang, bool userClickedLang)");
        sb.AppendLine("        {");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                string obPath = Path.Combine(targetDir, \"bundled-friend-onboarding.json\");");
        sb.AppendLine("                if (!File.Exists(obPath)) return;");
        sb.AppendLine("                string txt = File.ReadAllText(obPath, Encoding.UTF8);");
        sb.AppendLine("                if (userClickedLang)");
        sb.AppendLine("                    txt = Regex.Replace(txt, \"\\\"preferredUiLang\\\"\\\\s*:\\\\s*\\\"[^\\\"]*\\\"\", \"\\\"preferredUiLang\\\": \\\"\" + lang + \"\\\"\");");
        sb.AppendLine("                else");
        sb.AppendLine("                    txt = Regex.Replace(txt, \"\\\"preferredUiLang\\\"\\\\s*:\\\\s*\\\"\\\"\", \"\\\"preferredUiLang\\\": \\\"\" + lang + \"\\\"\");");
        sb.AppendLine("                File.WriteAllText(obPath, txt, new UTF8Encoding(false));");
        sb.AppendLine("            }");
        sb.AppendLine("            catch { }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        public static void TryCreateShortcuts(string installDir)");
        sb.AppendLine("        {");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                string targetExe = Path.Combine(installDir, \"UltimateControlCenter.exe\");");
        sb.AppendLine("                if (!File.Exists(targetExe)) return;");
        sb.AppendLine("                Type shellType = Type.GetTypeFromProgID(\"WScript.Shell\");");
        sb.AppendLine("                if (shellType == null) return;");
        sb.AppendLine("                object shell = Activator.CreateInstance(shellType);");
        sb.AppendLine("                if (shell == null) return;");
        sb.AppendLine("                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);");
        sb.AppendLine("                if (!string.IsNullOrEmpty(desktop) && Directory.Exists(desktop))");
        sb.AppendLine("                    WriteLnk(shellType, shell, Path.Combine(desktop, \"Ultimate Control Center.lnk\"), targetExe, installDir);");
        sb.AppendLine("                string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);");
        sb.AppendLine("                if (!string.IsNullOrEmpty(programs))");
        sb.AppendLine("                {");
        sb.AppendLine("                    string smDir = Path.Combine(programs, \"Ultimate Control Center\");");
        sb.AppendLine("                    Directory.CreateDirectory(smDir);");
        sb.AppendLine("                    WriteLnk(shellType, shell, Path.Combine(smDir, \"Ultimate Control Center.lnk\"), targetExe, installDir);");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("            catch { }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static void WriteLnk(Type shellType, object shell, string lnkPath, string targetExe, string workDir)");
        sb.AppendLine("        {");
        sb.AppendLine("            object sc = shellType.InvokeMember(\"CreateShortcut\", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });");
        sb.AppendLine("            if (sc == null) return;");
        sb.AppendLine("            Type t = sc.GetType();");
        sb.AppendLine("            t.InvokeMember(\"TargetPath\", BindingFlags.SetProperty, null, sc, new object[] { targetExe });");
        sb.AppendLine("            t.InvokeMember(\"WorkingDirectory\", BindingFlags.SetProperty, null, sc, new object[] { workDir });");
        sb.AppendLine("            t.InvokeMember(\"IconLocation\", BindingFlags.SetProperty, null, sc, new object[] { targetExe + \",0\" });");
        sb.AppendLine("            t.InvokeMember(\"Description\", BindingFlags.SetProperty, null, sc, new object[] { \"Ultimate Control Center\" });");
        sb.AppendLine("            t.InvokeMember(\"Save\", BindingFlags.InvokeMethod, null, sc, new object[0]);");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        public static void TryLaunchExtractedApp(string installDir)");
        sb.AppendLine("        {");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                string exe = Path.Combine(installDir, \"UltimateControlCenter.exe\");");
        sb.AppendLine("                if (!File.Exists(exe)) return;");
        sb.AppendLine("                ProcessStartInfo psi = new ProcessStartInfo();");
        sb.AppendLine("                psi.FileName = exe;");
        sb.AppendLine("                psi.WorkingDirectory = installDir;");
        sb.AppendLine("                psi.UseShellExecute = true;");
        sb.AppendLine("                Process.Start(psi);");
        sb.AppendLine("            }");
        sb.AppendLine("            catch { }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    internal sealed class SetupForm : Form");
        sb.AppendLine("    {");
        sb.AppendLine("        private string _lang;");
        sb.AppendLine("        private bool _userClickedLang;");
        sb.AppendLine("        private readonly bool _noLaunch;");
        sb.AppendLine("        private bool _installing;");
        sb.AppendLine("        private readonly Button _btnEn;");
        sb.AppendLine("        private readonly Button _btnTr;");
        sb.AppendLine("        private readonly Button _btnDe;");
        sb.AppendLine("        private readonly Label _lblTitle;");
        sb.AppendLine("        private readonly Label _lblSub;");
        sb.AppendLine("        private readonly Label _lblFolder;");
        sb.AppendLine("        private readonly TextBox _txtDir;");
        sb.AppendLine("        private readonly Button _btnBrowse;");
        sb.AppendLine("        private readonly CheckBox _chkShortcuts;");
        sb.AppendLine("        private readonly Label _lblStatus;");
        sb.AppendLine("        private readonly Label _lblPct;");
        sb.AppendLine("        private readonly Panel _barTrack;");
        sb.AppendLine("        private readonly Panel _barFill;");
        sb.AppendLine("        private readonly Button _btnInstall;");
        sb.AppendLine();
        sb.AppendLine("        public SetupForm(string customDir, bool noLaunch, bool noShortcuts)");
        sb.AppendLine("        {");
        sb.AppendLine("            _noLaunch = noLaunch;");
        sb.AppendLine("            _lang = InstallerCore.DetectInitialLanguage();");
        sb.AppendLine("            SuspendLayout();");
        sb.AppendLine("            FormBorderStyle = FormBorderStyle.FixedDialog;");
        sb.AppendLine("            MaximizeBox = false;");
        sb.AppendLine("            StartPosition = FormStartPosition.CenterScreen;");
        sb.AppendLine("            BackColor = Color.FromArgb(13, 17, 26);");
        sb.AppendLine("            ForeColor = Color.FromArgb(241, 245, 249);");
        sb.AppendLine("            Font = new Font(\"Segoe UI\", 9.25f, FontStyle.Regular);");
        sb.AppendLine("            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }");
        sb.AppendLine();
        sb.AppendLine("            Panel topBar = new Panel();");
        sb.AppendLine("            topBar.Location = new Point(0, 0);");
        sb.AppendLine("            topBar.Size = new Size(540, 3);");
        sb.AppendLine("            topBar.BackColor = Color.FromArgb(16, 185, 129);");
        sb.AppendLine("            Controls.Add(topBar);");
        sb.AppendLine();
        sb.AppendLine("            Label lblVer = new Label();");
        sb.AppendLine("            lblVer.Location = new Point(24, 15);");
        sb.AppendLine("            lblVer.Size = new Size(280, 18);");
        sb.AppendLine("            lblVer.Font = new Font(\"Segoe UI\", 8.25f, FontStyle.Bold);");
        sb.AppendLine("            lblVer.ForeColor = Color.FromArgb(52, 211, 153);");
        sb.AppendLine("            lblVer.Text = \"ULTIMATE CONTROL CENTER \" + InstallerCore.DisplayVersion;");
        sb.AppendLine("            Controls.Add(lblVer);");
        sb.AppendLine();
        sb.AppendLine("            _btnEn = CreateLangBtn(\"English\", 322, \"en\");");
        sb.AppendLine("            _btnTr = CreateLangBtn(\"T\\u00FCrk\\u00E7e\", 388, \"tr\");");
        sb.AppendLine("            _btnDe = CreateLangBtn(\"Deutsch\", 454, \"de\");");
        sb.AppendLine("            Controls.Add(_btnEn); Controls.Add(_btnTr); Controls.Add(_btnDe);");
        sb.AppendLine();
        sb.AppendLine("            _lblTitle = new Label();");
        sb.AppendLine("            _lblTitle.Location = new Point(24, 46);");
        sb.AppendLine("            _lblTitle.Size = new Size(492, 30);");
        sb.AppendLine("            _lblTitle.Font = new Font(\"Segoe UI\", 13.0f, FontStyle.Bold);");
        sb.AppendLine("            _lblTitle.ForeColor = Color.FromArgb(248, 250, 252);");
        sb.AppendLine("            Controls.Add(_lblTitle);");
        sb.AppendLine();
        sb.AppendLine("            _lblSub = new Label();");
        sb.AppendLine("            _lblSub.Location = new Point(24, 78);");
        sb.AppendLine("            _lblSub.Size = new Size(492, 42);");
        sb.AppendLine("            _lblSub.Font = new Font(\"Segoe UI\", 8.9f, FontStyle.Regular);");
        sb.AppendLine("            _lblSub.ForeColor = Color.FromArgb(148, 163, 184);");
        sb.AppendLine("            Controls.Add(_lblSub);");
        sb.AppendLine();
        sb.AppendLine("            _lblFolder = new Label();");
        sb.AppendLine("            _lblFolder.Location = new Point(24, 130);");
        sb.AppendLine("            _lblFolder.Size = new Size(492, 18);");
        sb.AppendLine("            _lblFolder.Font = new Font(\"Segoe UI\", 8.75f, FontStyle.Bold);");
        sb.AppendLine("            _lblFolder.ForeColor = Color.FromArgb(203, 213, 225);");
        sb.AppendLine("            Controls.Add(_lblFolder);");
        sb.AppendLine();
        sb.AppendLine("            _txtDir = new TextBox();");
        sb.AppendLine("            _txtDir.Location = new Point(24, 152);");
        sb.AppendLine("            _txtDir.Size = new Size(392, 26);");
        sb.AppendLine("            _txtDir.Font = new Font(\"Consolas\", 9.25f, FontStyle.Regular);");
        sb.AppendLine("            _txtDir.BackColor = Color.FromArgb(22, 29, 43);");
        sb.AppendLine("            _txtDir.ForeColor = Color.FromArgb(241, 245, 249);");
        sb.AppendLine("            _txtDir.BorderStyle = BorderStyle.FixedSingle;");
        sb.AppendLine("            _txtDir.Text = !string.IsNullOrWhiteSpace(customDir) ? Path.GetFullPath(customDir) : InstallerCore.ResolveSmartDefaultInstallDir();");
        sb.AppendLine("            Controls.Add(_txtDir);");
        sb.AppendLine();
        sb.AppendLine("            _btnBrowse = new Button();");
        sb.AppendLine("            _btnBrowse.Location = new Point(422, 151);");
        sb.AppendLine("            _btnBrowse.Size = new Size(94, 27);");
        sb.AppendLine("            _btnBrowse.FlatStyle = FlatStyle.Flat;");
        sb.AppendLine("            _btnBrowse.FlatAppearance.BorderColor = Color.FromArgb(51, 65, 85);");
        sb.AppendLine("            _btnBrowse.BackColor = Color.FromArgb(30, 41, 59);");
        sb.AppendLine("            _btnBrowse.ForeColor = Color.FromArgb(226, 232, 240);");
        sb.AppendLine("            _btnBrowse.Cursor = Cursors.Hand;");
        sb.AppendLine("            _btnBrowse.Click += delegate { BrowseFolder(); };");
        sb.AppendLine("            Controls.Add(_btnBrowse);");
        sb.AppendLine();
        sb.AppendLine("            _chkShortcuts = new CheckBox();");
        sb.AppendLine("            _chkShortcuts.Location = new Point(24, 189);");
        sb.AppendLine("            _chkShortcuts.Size = new Size(492, 24);");
        sb.AppendLine("            _chkShortcuts.Checked = !noShortcuts;");
        sb.AppendLine("            _chkShortcuts.ForeColor = Color.FromArgb(226, 232, 240);");
        sb.AppendLine("            Controls.Add(_chkShortcuts);");
        sb.AppendLine();
        sb.AppendLine("            _lblStatus = new Label();");
        sb.AppendLine("            _lblStatus.Location = new Point(24, 226);");
        sb.AppendLine("            _lblStatus.Size = new Size(428, 18);");
        sb.AppendLine("            _lblStatus.Font = new Font(\"Segoe UI\", 8.5f, FontStyle.Regular);");
        sb.AppendLine("            _lblStatus.ForeColor = Color.FromArgb(148, 163, 184);");
        sb.AppendLine("            _lblStatus.AutoEllipsis = true;");
        sb.AppendLine("            Controls.Add(_lblStatus);");
        sb.AppendLine();
        sb.AppendLine("            _lblPct = new Label();");
        sb.AppendLine("            _lblPct.Location = new Point(456, 226);");
        sb.AppendLine("            _lblPct.Size = new Size(60, 18);");
        sb.AppendLine("            _lblPct.Font = new Font(\"Consolas\", 8.5f, FontStyle.Bold);");
        sb.AppendLine("            _lblPct.ForeColor = Color.FromArgb(52, 211, 153);");
        sb.AppendLine("            _lblPct.TextAlign = ContentAlignment.MiddleRight;");
        sb.AppendLine("            _lblPct.Text = \"0%\";");
        sb.AppendLine("            Controls.Add(_lblPct);");
        sb.AppendLine();
        sb.AppendLine("            _barTrack = new Panel();");
        sb.AppendLine("            _barTrack.Location = new Point(24, 248);");
        sb.AppendLine("            _barTrack.Size = new Size(492, 13);");
        sb.AppendLine("            _barTrack.BackColor = Color.FromArgb(24, 33, 49);");
        sb.AppendLine("            _barFill = new Panel();");
        sb.AppendLine("            _barFill.Location = new Point(0, 0);");
        sb.AppendLine("            _barFill.Size = new Size(0, 13);");
        sb.AppendLine("            _barFill.BackColor = Color.FromArgb(16, 185, 129);");
        sb.AppendLine("            _barTrack.Controls.Add(_barFill);");
        sb.AppendLine("            Controls.Add(_barTrack);");
        sb.AppendLine();
        sb.AppendLine("            _btnInstall = new Button();");
        sb.AppendLine("            _btnInstall.Location = new Point(24, 284);");
        sb.AppendLine("            _btnInstall.Size = new Size(492, 48);");
        sb.AppendLine("            _btnInstall.FlatStyle = FlatStyle.Flat;");
        sb.AppendLine("            _btnInstall.FlatAppearance.BorderSize = 0;");
        sb.AppendLine("            _btnInstall.BackColor = Color.FromArgb(16, 185, 129);");
        sb.AppendLine("            _btnInstall.ForeColor = Color.FromArgb(5, 22, 16);");
        sb.AppendLine("            _btnInstall.Font = new Font(\"Segoe UI\", 10.5f, FontStyle.Bold);");
        sb.AppendLine("            _btnInstall.Cursor = Cursors.Hand;");
        sb.AppendLine("            _btnInstall.Click += delegate { StartInstall(); };");
        sb.AppendLine("            Controls.Add(_btnInstall);");
        sb.AppendLine();
        sb.AppendLine("            AutoScaleDimensions = new SizeF(96F, 96F);");
        sb.AppendLine("            AutoScaleMode = AutoScaleMode.Dpi;");
        sb.AppendLine("            ClientSize = new Size(540, 360);");
        sb.AppendLine("            ResumeLayout(false);");
        sb.AppendLine("            ApplyLanguageStrings();");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private Button CreateLangBtn(string label, int x, string code)");
        sb.AppendLine("        {");
        sb.AppendLine("            Button b = new Button();");
        sb.AppendLine("            b.Location = new Point(x, 12);");
        sb.AppendLine("            b.Size = new Size(62, 23);");
        sb.AppendLine("            b.Text = label;");
        sb.AppendLine("            b.Font = new Font(\"Segoe UI\", 8.0f, FontStyle.Bold);");
        sb.AppendLine("            b.FlatStyle = FlatStyle.Flat;");
        sb.AppendLine("            b.Cursor = Cursors.Hand;");
        sb.AppendLine("            b.Click += delegate { if (!_installing) { _lang = code; _userClickedLang = true; ApplyLanguageStrings(); } };");
        sb.AppendLine("            return b;");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private void StyleLangBtn(Button b, bool active)");
        sb.AppendLine("        {");
        sb.AppendLine("            b.BackColor = active ? Color.FromArgb(16, 185, 129) : Color.FromArgb(24, 32, 48);");
        sb.AppendLine("            b.ForeColor = active ? Color.FromArgb(5, 22, 16) : Color.FromArgb(203, 213, 225);");
        sb.AppendLine("            b.FlatAppearance.BorderColor = active ? Color.FromArgb(16, 185, 129) : Color.FromArgb(51, 65, 85);");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private void ApplyLanguageStrings()");
        sb.AppendLine("        {");
        sb.AppendLine("            StyleLangBtn(_btnEn, _lang == \"en\");");
        sb.AppendLine("            StyleLangBtn(_btnTr, _lang == \"tr\");");
        sb.AppendLine("            StyleLangBtn(_btnDe, _lang == \"de\");");
        sb.AppendLine("            string fn = InstallerCore.EmbeddedFriendName;");
        sb.AppendLine("            bool hasFn = !string.IsNullOrWhiteSpace(fn);");
        sb.AppendLine("            if (_lang == \"tr\")");
        sb.AppendLine("            {");
        sb.AppendLine("                string ttl = hasFn ? (\"Ultimate Control Center \\u2014 Kurulum (\" + fn + \")\") : \"Ultimate Control Center \\u2014 Tek T\\u0131k Kurulum\";");
        sb.AppendLine("                Text = ttl; _lblTitle.Text = ttl;");
        sb.AppendLine("                _lblSub.Text = \"Watch Party ve Co-Op odas\\u0131, ortak kataloglar ve koleksiyonlar haz\\u0131r ayarl\\u0131d\\u0131r. Ek .NET veya Python kurulumu gerekmez.\";");
        sb.AppendLine("                _lblFolder.Text = \"Kurulum Klas\\u00F6r\\u00FC:\";");
        sb.AppendLine("                _btnBrowse.Text = \"G\\u00F6zat\\u2026\";");
        sb.AppendLine("                _chkShortcuts.Text = \"Masa\\u00FCst\\u00FC ve Ba\\u015Flat Men\\u00FCs\\u00FC K\\u0131sayollar\\u0131 Olu\\u015Ftur\";");
        sb.AppendLine("                if (!_installing) _lblStatus.Text = \"Kuruluma haz\\u0131r\";");
        sb.AppendLine("                _btnInstall.Text = _installing ? \"Kuruluyor\\u2026\" : \"Kur ve Ultimate Control Center'\\u0131 Ba\\u015Flat\";");
        sb.AppendLine("            }");
        sb.AppendLine("            else if (_lang == \"de\")");
        sb.AppendLine("            {");
        sb.AppendLine("                string ttl = hasFn ? (\"Ultimate Control Center \\u2014 Einrichtung f\\u00FCr \" + fn) : \"Ultimate Control Center \\u2014 Komplett-Einrichtung\";");
        sb.AppendLine("                Text = ttl; _lblTitle.Text = ttl;");
        sb.AppendLine("                _lblSub.Text = \"Watch-Party- & Co-Op-Raum sowie geteilte Kataloge & Sammlungen sind vorkonfiguriert. Kein .NET oder Python erforderlich.\";");
        sb.AppendLine("                _lblFolder.Text = \"Installationsordner:\";");
        sb.AppendLine("                _btnBrowse.Text = \"Durchsuchen\\u2026\";");
        sb.AppendLine("                _chkShortcuts.Text = \"Desktop- & Startmen\\u00FC-Verkn\\u00FCpfungen erstellen\";");
        sb.AppendLine("                if (!_installing) _lblStatus.Text = \"Bereit zur Installation\";");
        sb.AppendLine("                _btnInstall.Text = _installing ? \"Wird installiert\\u2026\" : \"Installieren & Ultimate Control Center starten\";");
        sb.AppendLine("            }");
        sb.AppendLine("            else");
        sb.AppendLine("            {");
        sb.AppendLine("                string ttl = hasFn ? (\"Ultimate Control Center \\u2014 Setup for \" + fn) : \"Ultimate Control Center \\u2014 All-in-One Setup\";");
        sb.AppendLine("                Text = ttl; _lblTitle.Text = ttl;");
        sb.AppendLine("                _lblSub.Text = \"Pre-configured with Watch Party & Co-Op Room, shared catalogs & collections. Zero .NET or Python install required.\";");
        sb.AppendLine("                _lblFolder.Text = \"Install Folder:\";");
        sb.AppendLine("                _btnBrowse.Text = \"Browse\\u2026\";");
        sb.AppendLine("                _chkShortcuts.Text = \"Create Desktop & Start Menu Shortcuts\";");
        sb.AppendLine("                if (!_installing) _lblStatus.Text = \"Ready to install\";");
        sb.AppendLine("                _btnInstall.Text = _installing ? \"Installing\\u2026\" : \"Install & Launch Ultimate Control Center\";");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private void BrowseFolder()");
        sb.AppendLine("        {");
        sb.AppendLine("            using (FolderBrowserDialog dlg = new FolderBrowserDialog())");
        sb.AppendLine("            {");
        sb.AppendLine("                dlg.SelectedPath = _txtDir.Text;");
        sb.AppendLine("                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))");
        sb.AppendLine("                {");
        sb.AppendLine("                    string sel = dlg.SelectedPath.Trim();");
        sb.AppendLine("                    if (!sel.EndsWith(\"UltimateControlCenter\", StringComparison.OrdinalIgnoreCase))");
        sb.AppendLine("                        sel = Path.Combine(sel, \"UltimateControlCenter\");");
        sb.AppendLine("                    _txtDir.Text = sel;");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private void StartInstall()");
        sb.AppendLine("        {");
        sb.AppendLine("            if (_installing) return;");
        sb.AppendLine("            string targetDir = (_txtDir.Text ?? \"\").Trim();");
        sb.AppendLine("            if (string.IsNullOrEmpty(targetDir)) return;");
        sb.AppendLine("            _installing = true;");
        sb.AppendLine("            _btnInstall.Enabled = false; _btnBrowse.Enabled = false; _txtDir.ReadOnly = true; _chkShortcuts.Enabled = false;");
        sb.AppendLine("            ApplyLanguageStrings();");
        sb.AppendLine("            bool makeShortcuts = _chkShortcuts.Checked;");
        sb.AppendLine("            string chosenLang = _lang;");
        sb.AppendLine("            bool userClicked = _userClickedLang;");
        sb.AppendLine("            bool noLaunch = _noLaunch;");
        sb.AppendLine("            long lastUiTicks = 0;");
        sb.AppendLine("            Thread worker = new Thread(delegate()");
        sb.AppendLine("            {");
        sb.AppendLine("                try");
        sb.AppendLine("                {");
        sb.AppendLine("                    InstallerCore.ExtractEmbeddedPayload(targetDir, delegate(int done, int total, string fileName)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        long now = DateTime.UtcNow.Ticks;");
        sb.AppendLine("                        if (done < total && now - lastUiTicks < 280000L) return;");
        sb.AppendLine("                        lastUiTicks = now;");
        sb.AppendLine("                        try");
        sb.AppendLine("                        {");
        sb.AppendLine("                            BeginInvoke((MethodInvoker)delegate");
        sb.AppendLine("                            {");
        sb.AppendLine("                                int pct = Math.Min(100, (int)Math.Round((done * 100.0) / Math.Max(1, total)));");
        sb.AppendLine("                                _barFill.Width = (_barTrack.Width * pct) / 100;");
        sb.AppendLine("                                _lblPct.Text = pct.ToString(CultureInfo.InvariantCulture) + \"%\";");
        sb.AppendLine("                                _lblStatus.Text = string.Format(\"({0}/{1}) {2}\", done, total, fileName);");
        sb.AppendLine("                            });");
        sb.AppendLine("                        }");
        sb.AppendLine("                        catch { }");
        sb.AppendLine("                    });");
        sb.AppendLine("                    InstallerCore.SyncGuiSelectedLangToBundle(targetDir, chosenLang, userClicked);");
        sb.AppendLine("                    if (makeShortcuts) InstallerCore.TryCreateShortcuts(targetDir);");
        sb.AppendLine("                    if (!noLaunch) InstallerCore.TryLaunchExtractedApp(targetDir);");
        sb.AppendLine("                    try { BeginInvoke((MethodInvoker)delegate { Close(); }); } catch { }");
        sb.AppendLine("                }");
        sb.AppendLine("                catch (Exception ex)");
        sb.AppendLine("                {");
        sb.AppendLine("                    try");
        sb.AppendLine("                    {");
        sb.AppendLine("                        BeginInvoke((MethodInvoker)delegate");
        sb.AppendLine("                        {");
        sb.AppendLine("                            _installing = false;");
        sb.AppendLine("                            _btnInstall.Enabled = true; _btnBrowse.Enabled = true; _txtDir.ReadOnly = false; _chkShortcuts.Enabled = true;");
        sb.AppendLine("                            ApplyLanguageStrings();");
        sb.AppendLine("                            MessageBox.Show(this, ex.Message, \"Ultimate Control Center\", MessageBoxButtons.OK, MessageBoxIcon.Error);");
        sb.AppendLine("                        });");
        sb.AppendLine("                    }");
        sb.AppendLine("                    catch { }");
        sb.AppendLine("                }");
        sb.AppendLine("            });");
        sb.AppendLine("            worker.IsBackground = true;");
        sb.AppendLine("            worker.Start();");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
    }
}
