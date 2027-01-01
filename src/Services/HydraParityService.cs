using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using MonoTorrent;
using MonoTorrent.Client;

namespace UltimateControlCenter.Services;

#region DTOs & Config Models

public sealed class HydraCustomJsonSource
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int ItemCount { get; set; }
    public string LastSyncedIso { get; set; } = "";
    public string LastError { get; set; } = "";
}

public sealed class HydraSourcesConfig
{
    public List<string> DisabledBuiltInSourceIds { get; set; } = new();
    public List<HydraCustomJsonSource> CustomSources { get; set; } = new();
    public string TorrentBackend { get; set; } = "embedded"; // embedded | qbittorrent
    public bool StopSeedingOnComplete { get; set; } = true;
    public bool AutoExtractAndInstall { get; set; } = true;
    public bool AutoOptimizeOnInstall { get; set; } = true;
    public bool AutoCreateDesktopShortcut { get; set; } = false;
    public bool AutoPickLargestDriveOnLowSpace { get; set; } = true;
    public int SegmentedConnections { get; set; } = 8;
}

public sealed class HydraDebridConfig
{
    public string PreferredProvider { get; set; } = "none"; // none | realdebrid | torbox | alldebrid
    public bool AutoRouteMagnets { get; set; } = true;
    public bool AutoUnrestrictHosters { get; set; } = true;
    public string RealDebridToken { get; set; } = "";
    public string TorBoxToken { get; set; } = "";
    public string AllDebridToken { get; set; } = "";
}

public sealed class HydraSaveSyncConfig
{
    public bool AutoBackupOnGameExit { get; set; } = true;
    public bool IncludeEmulatorSaves { get; set; } = true;
    public int MaxSnapshotsPerGame { get; set; } = 10;
    public string LocalVaultDir { get; set; } = "";
    public string CloudMirrorFolder { get; set; } = "";
}

public sealed class SaveSnapshotRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Source { get; set; } = "";
    public string ZipPath { get; set; } = "";
    public string MirrorZipPath { get; set; } = "";
    public List<string> OriginalSourceDirs { get; set; } = new();
    public long SizeBytes { get; set; }
    public string ContentSha256 { get; set; } = "";
    public string CreatedIso { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    public long CreatedTs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public string Trigger { get; set; } = "manual"; // post-exit | manual | pre-restore
}

public sealed class ScreenshotSouvenirRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string SteamAppId { get; set; } = "";
    public string FilePath { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public long SizeBytes { get; set; }
    public bool IsSouvenir { get; set; }
    public string AchievementApiName { get; set; } = "";
    public string AchievementTitle { get; set; } = "";
    public string AchievementDescription { get; set; } = "";
    public string AchievementIconUrl { get; set; } = "";
    public string CapturedIso { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    public long CapturedTs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}

public sealed class RetroAchievementsConfig
{
    public bool AutoCaptureSouvenirs { get; set; } = true;
    public string Username { get; set; } = "";
    public string WebApiKey { get; set; } = "";
}

public sealed class HydraThemeConfig
{
    public string ActivePresetId { get; set; } = "none";
    public string CustomCss { get; set; } = "";
    public List<CustomCssPresetItem> UserSavedThemes { get; set; } = new();
}

public sealed class CustomCssPresetItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Author { get; set; } = "UCC Theme Studio";
    public string Description { get; set; } = "";
    public string Css { get; set; } = "";
    public bool IsBuiltIn { get; set; }
}

public sealed class PersonalGameReview
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public int ScoreOutOf10 { get; set; } = 9;
    public bool Recommended { get; set; } = true;
    public string ReviewText { get; set; } = "";
    public string UpdatedIso { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
}

public sealed class GamerProfileConfig
{
    public string DisplayName { get; set; } = Environment.UserName;
    public string Tagline { get; set; } = "4K 240Hz HDR • Ultimate Control Center Cockpit";
    public string AvatarEmoji { get; set; } = "🎮";
    public string FavoriteGameId { get; set; } = "";
    public List<PersonalGameReview> Reviews { get; set; } = new();
}

public sealed class HydraManagedDownloadJob
{
    public string Id { get; set; } = "hy_" + Guid.NewGuid().ToString("N")[..10];
    public string Kind { get; set; } = "segmented"; // segmented | monotorrent | debrid | legendary | extract-install
    public string GameTitle { get; set; } = "";
    public string FileName { get; set; } = "";
    public string SourceLabel { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string OriginalHosterUrl { get; set; } = "";
    public Dictionary<string, string>? CustomHeaders { get; set; }
    public string TargetPath { get; set; } = "";
    public string SaveDir { get; set; } = "";
    public string Status { get; set; } = "Queued"; // Queued | Metadata | Downloading | Paused | Extracting | PasswordRequired | Completed | ReadyToInstallSetup | Cancelled | Error
    public long TotalBytes { get; set; }
    public long DownloadedBytes { get; set; }
    public double ProgressPct { get; set; }
    public double SpeedBps { get; set; }
    public int Segments { get; set; } = 1;
    public int Seeds { get; set; }
    public int Peers { get; set; }
    public bool AutoInstall { get; set; } = true;
    public string ArchivePassword { get; set; } = "";
    public bool PasswordRequired { get; set; }
    public string PendingArchivePath { get; set; } = "";
    public List<string> DefenderQuarantinedFiles { get; set; } = new();
    public List<string> MissingRedistPackages { get; set; } = new();
    public string DetectedExePath { get; set; } = "";
    public string RegisteredGameId { get; set; } = "";
    public string Error { get; set; } = "";
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
    public CancellationTokenSource? Cts { get; set; }
    public TorrentManager? TorrentMgr { get; set; }
    public Func<HydraManagedDownloadJob, string, Task>? CustomInPlaceUpgradeHandler { get; set; }
}

#endregion

public sealed partial class HydraParityService : IDisposable
{
    private readonly ProcessRunner _runner;
    private PlayniteParityService? _playniteParity;
    private TasteDiscoveryAndSpaceService? _tasteSpace;
    private HydraAndSteamService? _hydraSteam;
    private AchievementPopupOverlayService? _achPopups;
    private Action<string, string, string>? _onGameAutoInstalled;

    public void AttachPostInstallOptimizer(Action<string, string, string> onGameAutoInstalled)
        => _onGameAutoInstalled = onGameAutoInstalled;

    private readonly string _ccDir;
    private readonly string _feedsDir;
    private readonly string _screenshotsDir;
    private readonly string _sourcesCfgPath;
    private readonly string _debridCfgPath;
    private readonly string _saveSyncCfgPath;
    private readonly string _saveIndexPath;
    private readonly string _screenshotsIndexPath;
    private readonly string _raCfgPath;
    private readonly string _themeCfgPath;
    private readonly string _profileCfgPath;

    private readonly Lock _lock = new();
    private HydraSourcesConfig _sourcesCfg = new();
    private HydraDebridConfig _debridCfg = new();
    private HydraSaveSyncConfig _saveSyncCfg = new();
    private RetroAchievementsConfig _raCfg = new();
    private HydraThemeConfig _themeCfg = new();
    private GamerProfileConfig _profileCfg = new();
    private List<SaveSnapshotRecord> _saveSnapshots = new();
    private List<ScreenshotSouvenirRecord> _screenshots = new();

    private readonly ConcurrentDictionary<string, HydraManagedDownloadJob> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, JsonObject> _storeInspectCache = new(StringComparer.OrdinalIgnoreCase);
    private ClientEngine? _torrentEngine;
    private readonly SemaphoreSlim _torrentGate = new(1, 1);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient Http = BuildHttpClient();
    private static readonly HttpClient DownloadHttp = BuildDownloadHttpClient();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static HttpClient BuildHttpClient()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 32);
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        return client;
    }

    private static HttpClient BuildDownloadHttpClient()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 64);
        handler.AutomaticDecompression = DecompressionMethods.None;
        handler.MaxAutomaticRedirections = 10;
        handler.InitialHttp2StreamWindowSize = 4 * 1024 * 1024;
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        return client;
    }

    public HydraParityService(ProcessRunner runner)
    {
        _runner = runner;
        _ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        _feedsDir = Path.Combine(_ccDir, "hydra-json-feeds");
        _screenshotsDir = Path.Combine(_ccDir, "screenshots");
        _sourcesCfgPath = Path.Combine(_ccDir, "hydra-sources-config.json");
        _debridCfgPath = Path.Combine(_ccDir, "hydra-debrid-config.json");
        _saveSyncCfgPath = Path.Combine(_ccDir, "hydra-savesync-config.json");
        _saveIndexPath = Path.Combine(_ccDir, "hydra-save-snapshots.json");
        _screenshotsIndexPath = Path.Combine(_screenshotsDir, "screenshots-index.json");
        _raCfgPath = Path.Combine(_ccDir, "hydra-retroachievements-config.json");
        _themeCfgPath = Path.Combine(_ccDir, "hydra-theme-config.json");
        _profileCfgPath = Path.Combine(_ccDir, "hydra-gamer-profile.json");

        Directory.CreateDirectory(_ccDir);
        Directory.CreateDirectory(_feedsDir);
        Directory.CreateDirectory(_screenshotsDir);

        LoadAllConfigs();
    }

    public void AttachServices(
        PlayniteParityService playniteParity,
        TasteDiscoveryAndSpaceService tasteSpace,
        HydraAndSteamService hydraSteam,
        AchievementPopupOverlayService achPopups)
    {
        _playniteParity = playniteParity;
        _tasteSpace = tasteSpace;
        _hydraSteam = hydraSteam;
        _achPopups = achPopups;
    }

    private DownloadsTrackerService? _dlTracker;
    private UserCustomizationAndRulesService? _userCustom;

    public void AttachDownloadAndCustomServices(DownloadsTrackerService dlTracker, UserCustomizationAndRulesService userCustom)
    {
        _dlTracker = dlTracker;
        _userCustom = userCustom;
    }

    public void ReloadSaveSnapshotsFromDisk()
    {
        lock (_lock)
        {
            _saveSnapshots = LoadJsonOrNew<List<SaveSnapshotRecord>>(_saveIndexPath);
        }
    }

    public string GetTorrentBackend() { lock (_lock) return _sourcesCfg.TorrentBackend; }
    public int GetSegmentedConnections() { lock (_lock) return Math.Clamp(_sourcesCfg.SegmentedConnections, 1, 16); }
    public bool GetStopSeedingOnComplete() { lock (_lock) return _sourcesCfg.StopSeedingOnComplete; }

    public void SyncStopSeedingFlag(bool stopSeeding)
    {
        lock (_lock)
        {
            if (_sourcesCfg.StopSeedingOnComplete == stopSeeding) return;
            _sourcesCfg.StopSeedingOnComplete = stopSeeding;
            SaveJsonAtomic(_sourcesCfgPath, _sourcesCfg);
        }
    }

    private void LoadAllConfigs()
    {
        _sourcesCfg = LoadJsonOrNew<HydraSourcesConfig>(_sourcesCfgPath);
        _debridCfg = LoadJsonOrNew<HydraDebridConfig>(_debridCfgPath);
        _saveSyncCfg = LoadJsonOrNew<HydraSaveSyncConfig>(_saveSyncCfgPath);
        if (string.IsNullOrWhiteSpace(_saveSyncCfg.LocalVaultDir))
        {
            bool isTemp = _ccDir.Contains(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase) || PcProfileManager.PortableIsolatedMode;
            string configuredRoot = PcProfileManager.Current.ResolveSaveBackupRoot();
            _saveSyncCfg.LocalVaultDir = (!isTemp && !string.IsNullOrWhiteSpace(configuredRoot))
                ? Path.Combine(configuredRoot, "UCC-SaveTimeline")
                : Path.Combine(_ccDir, "SaveTimeline");
        }
        _raCfg = LoadJsonOrNew<RetroAchievementsConfig>(_raCfgPath);
        _themeCfg = LoadJsonOrNew<HydraThemeConfig>(_themeCfgPath);
        _profileCfg = LoadJsonOrNew<GamerProfileConfig>(_profileCfgPath);
        _saveSnapshots = LoadJsonOrNew<List<SaveSnapshotRecord>>(_saveIndexPath);
        // Clean up any leftover automated test MockHero v809 snapshot artifacts
        int purgedMock = _saveSnapshots.RemoveAll(s =>
        {
            bool isMock = (s.GameName ?? "").Contains("MockHero v809", StringComparison.OrdinalIgnoreCase)
                       || (s.GameId ?? "").Contains("mockhero", StringComparison.OrdinalIgnoreCase);
            if (isMock && !string.IsNullOrEmpty(s.ZipPath) && File.Exists(s.ZipPath))
            {
                try { File.Delete(s.ZipPath); } catch { }
            }
            return isMock;
        });
        if (purgedMock > 0) SaveJsonAtomic(_saveIndexPath, _saveSnapshots);
        _screenshots = LoadJsonOrNew<List<ScreenshotSouvenirRecord>>(_screenshotsIndexPath);
    }

    private static T LoadJsonOrNew<T>(string path) where T : new() =>
        AtomicJsonStore.ReadJsonOrDefault(path, JsonOpts, () => new T());

    private static void SaveJsonAtomic<T>(string path, T data) =>
        AtomicJsonStore.WriteJson(path, data, JsonOpts);

    // =========================================================================
    // 1. CUSTOM JSON DOWNLOAD SOURCES MANAGER + OFFLINE FEED SEARCH
    // =========================================================================
    public static readonly (string Id, string Name, string Category)[] BuiltInHydraCatalogSources =
    {
        ("2RLK2Zga", "SteamRip (Pre-Installed)", "Direct / Portable"),
        ("89nGD7g6", "FitGirl Repacks", "Repack"),
        ("8QjOZPL2", "GOG Games (DRM-Free)", "DRM-Free"),
        ("mbjQRYn3", "DODI Repacks", "Repack"),
        ("v6n5BBgm", "OnlineFix (Co-Op / Multiplayer)", "Co-Op"),
        ("2RLKZga9", "Rutracker & Rutor", "Torrent"),
        ("KOnDXenE", "Iris Hub (Multi-Mirror)", "Multi-Mirror"),
        ("0Wg84gdM", "Shisuy", "Community"),
        ("YXLpGg14", "SteamGG (Pre-Installed)", "Direct / Portable"),
        ("kWgeevgz", "Xatab Repacks", "Repack"),
        ("JZgdM9Lo", "nnmclub", "Torrent"),
        ("ykj6RjPz", "KaOsKrew Repacks", "Repack"),
        ("9nG89Zyg", "RexaGames", "Direct / Portable"),
        ("WgeerJ5g", "Kazumi", "Community"),
        ("qygRqnVJ", "AtopGames", "Direct / Portable"),
        ("VjxXKG7j", "AnkerGames", "Direct / Portable"),
        ("OnWrp93j", "Redump Archive (Disc ROMs)", "Retro ROMs"),
        ("enJbGexn", "No-Intro ROMs", "Retro ROMs"),
        ("enJbGoyn", "PsxRoms Vault", "Retro ROMs"),
        ("aqjvEKLP", "TinyRepacks", "Repack"),
        ("BVnamDnv", "0xEMPRESS", "Torrent"),
        ("wnlZwYQL", "Sanctuary Archive", "Community"),
        ("VnamV0on", "freetp (Multiplayer)", "Co-Op"),
        ("ygR7xZ9L", "FONTE Multi-Source", "Multi-Mirror")
    };

    public string[] GetActiveBuiltInSourceIds()
    {
        lock (_lock)
        {
            var disabled = new HashSet<string>(_sourcesCfg.DisabledBuiltInSourceIds, StringComparer.OrdinalIgnoreCase);
            var active = BuiltInHydraCatalogSources.Where(s => !disabled.Contains(s.Id)).Select(s => s.Id).ToArray();
            return active.Length > 0 ? active : BuiltInHydraCatalogSources.Select(s => s.Id).ToArray();
        }
    }

    public object GetSourcesManagerState()
    {
        lock (_lock)
        {
            var disabled = new HashSet<string>(_sourcesCfg.DisabledBuiltInSourceIds, StringComparer.OrdinalIgnoreCase);
            var builtIn = BuiltInHydraCatalogSources.Select(s => new
            {
                id = s.Id,
                name = s.Name,
                category = s.Category,
                enabled = !disabled.Contains(s.Id)
            }).ToList();

            return new
            {
                ok = true,
                torrentBackend = _sourcesCfg.TorrentBackend,
                stopSeedingOnComplete = _sourcesCfg.StopSeedingOnComplete,
                autoExtractAndInstall = _sourcesCfg.AutoExtractAndInstall,
                autoOptimizeOnInstall = _sourcesCfg.AutoOptimizeOnInstall,
                autoCreateDesktopShortcut = _sourcesCfg.AutoCreateDesktopShortcut,
                autoPickLargestDriveOnLowSpace = _sourcesCfg.AutoPickLargestDriveOnLowSpace,
                segmentedConnections = _sourcesCfg.SegmentedConnections,
                builtInCount = builtIn.Count,
                enabledBuiltInCount = builtIn.Count(x => x.enabled),
                builtInSources = builtIn,
                customSources = _sourcesCfg.CustomSources.ToList(),
                totalCustomItems = _sourcesCfg.CustomSources.Where(c => c.Enabled).Sum(c => c.ItemCount)
            };
        }
    }

    public object UpdateDownloadPipelineSettings(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("torrentBackend", out var tb) && tb.ValueKind == JsonValueKind.String)
                _sourcesCfg.TorrentBackend = tb.GetString() == "qbittorrent" ? "qbittorrent" : "embedded";
            if (body.TryGetProperty("stopSeedingOnComplete", out var ss) && (ss.ValueKind == JsonValueKind.True || ss.ValueKind == JsonValueKind.False))
            {
                bool val = ss.GetBoolean();
                _sourcesCfg.StopSeedingOnComplete = val;
                PcProfileManager.Current.QbitNoSeedAutoRemove = val;
                PcProfileManager.Save(PcProfileManager.Current);
            }
            if (body.TryGetProperty("autoExtractAndInstall", out var ae) && (ae.ValueKind == JsonValueKind.True || ae.ValueKind == JsonValueKind.False))
                _sourcesCfg.AutoExtractAndInstall = ae.GetBoolean();
            if (body.TryGetProperty("autoOptimizeOnInstall", out var ao) && (ao.ValueKind == JsonValueKind.True || ao.ValueKind == JsonValueKind.False))
                _sourcesCfg.AutoOptimizeOnInstall = ao.GetBoolean();
            if (body.TryGetProperty("autoCreateDesktopShortcut", out var ds) && (ds.ValueKind == JsonValueKind.True || ds.ValueKind == JsonValueKind.False))
                _sourcesCfg.AutoCreateDesktopShortcut = ds.GetBoolean();
            if (body.TryGetProperty("autoPickLargestDriveOnLowSpace", out var apl) && (apl.ValueKind == JsonValueKind.True || apl.ValueKind == JsonValueKind.False))
                _sourcesCfg.AutoPickLargestDriveOnLowSpace = apl.GetBoolean();
            if (body.TryGetProperty("segmentedConnections", out var sc) && sc.TryGetInt32(out int segs))
                _sourcesCfg.SegmentedConnections = Math.Clamp(segs, 1, 16);

            SaveJsonAtomic(_sourcesCfgPath, _sourcesCfg);
        }
        return GetSourcesManagerState();
    }

    public object ToggleSource(string kind, string id, bool enabled)
    {
        lock (_lock)
        {
            if (kind.Equals("builtin", StringComparison.OrdinalIgnoreCase))
            {
                _sourcesCfg.DisabledBuiltInSourceIds.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (!enabled) _sourcesCfg.DisabledBuiltInSourceIds.Add(id);
            }
            else
            {
                var c = _sourcesCfg.CustomSources.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (c != null) c.Enabled = enabled;
            }
            SaveJsonAtomic(_sourcesCfgPath, _sourcesCfg);
        }
        return GetSourcesManagerState();
    }

    public async Task<object> AddOrSyncCustomJsonSourceAsync(string urlOrPath, string? customName = null)
    {
        urlOrPath = (urlOrPath ?? "").Trim();
        if (string.IsNullOrWhiteSpace(urlOrPath))
            return new { ok = false, message = "Please provide a valid JSON URL or local .json path." };

        string rawJson;
        try
        {
            if (File.Exists(urlOrPath))
            {
                rawJson = await File.ReadAllTextAsync(urlOrPath);
            }
            else if (Uri.TryCreate(urlOrPath, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                rawJson = await Http.GetStringAsync(uri);
            }
            else
            {
                return new { ok = false, message = "Source must be an http(s):// JSON URL or an existing local .json file." };
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not fetch JSON feed: {ex.Message}" };
        }

        try
        {
            var node = JsonNode.Parse(rawJson);
            JsonArray? downloads = node?["downloads"] as JsonArray ?? node as JsonArray;
            if (downloads == null)
                return new { ok = false, message = "Invalid Hydra JSON schema: expected a root object with a 'downloads' array (or a JSON array of download entries)." };

            string feedName = !string.IsNullOrWhiteSpace(customName)
                ? customName.Trim()
                : (node?["name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(urlOrPath));
            if (string.IsNullOrWhiteSpace(feedName)) feedName = "Custom JSON Feed";

            HydraCustomJsonSource entry;
            lock (_lock)
            {
                entry = _sourcesCfg.CustomSources.FirstOrDefault(x => x.Url.Equals(urlOrPath, StringComparison.OrdinalIgnoreCase))
                        ?? new HydraCustomJsonSource { Url = urlOrPath };
                entry.Name = feedName;
                entry.ItemCount = downloads.Count;
                entry.LastSyncedIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                entry.LastError = "";
                entry.Enabled = true;

                if (!_sourcesCfg.CustomSources.Any(x => x.Id == entry.Id))
                    _sourcesCfg.CustomSources.Add(entry);

                File.WriteAllText(Path.Combine(_feedsDir, $"{entry.Id}.json"), rawJson, new UTF8Encoding(false));
                SaveJsonAtomic(_sourcesCfgPath, _sourcesCfg);
            }

            _runner.Log("Hydra Sources", $"Synced JSON source '{feedName}' ({downloads.Count} entries).");
            return new { ok = true, message = $"Synced '{feedName}' ({downloads.Count:N0} items cached offline).", source = entry, state = GetSourcesManagerState() };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"JSON parse error: {ex.Message}" };
        }
    }

    public async Task<object> RefreshAllCustomJsonSourcesAsync()
    {
        List<HydraCustomJsonSource> list;
        lock (_lock) list = _sourcesCfg.CustomSources.ToList();
        int okCount = 0;
        foreach (var src in list)
        {
            var r = await AddOrSyncCustomJsonSourceAsync(src.Url, src.Name);
            var el = JsonSerializer.SerializeToElement(r);
            if (el.TryGetProperty("ok", out var okEl) && okEl.GetBoolean()) okCount++;
            else
            {
                lock (_lock)
                {
                    var target = _sourcesCfg.CustomSources.FirstOrDefault(x => x.Id == src.Id);
                    if (target != null)
                    {
                        target.LastError = el.TryGetProperty("message", out var m) ? (m.GetString() ?? "Sync failed") : "Sync failed";
                        SaveJsonAtomic(_sourcesCfgPath, _sourcesCfg);
                    }
                }
            }
        }
        return new { ok = true, refreshed = okCount, total = list.Count, state = GetSourcesManagerState(), message = $"Refreshed {okCount}/{list.Count} custom JSON feed(s)." };
    }

    public object DeleteCustomJsonSource(string id)
    {
        lock (_lock)
        {
            _sourcesCfg.CustomSources.RemoveAll(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            string cached = Path.Combine(_feedsDir, $"{id}.json");
            if (File.Exists(cached)) File.Delete(cached);
            _parsedFeedCache.TryRemove(id, out _);
            SaveJsonAtomic(_sourcesCfgPath, _sourcesCfg);
        }
        return GetSourcesManagerState();
    }

    public int RegisterDiscoveredCustomSourceUrls(IEnumerable<(string Url, string Name)> discovered)
    {
        int added = 0;
        lock (_lock)
        {
            foreach (var (urlRaw, nameRaw) in discovered)
            {
                string url = (urlRaw ?? "").Trim();
                if (string.IsNullOrWhiteSpace(url)) continue;
                if (_sourcesCfg.CustomSources.Any(x => x.Url.Equals(url, StringComparison.OrdinalIgnoreCase)))
                    continue;

                string name = string.IsNullOrWhiteSpace(nameRaw) ? Path.GetFileNameWithoutExtension(url) : nameRaw.Trim();
                _sourcesCfg.CustomSources.Add(new HydraCustomJsonSource
                {
                    Name = string.IsNullOrWhiteSpace(name) ? "Hydra Community Feed" : name,
                    Url = url,
                    Enabled = true
                });
                added++;
            }
            if (added > 0)
                SaveJsonAtomic(_sourcesCfgPath, _sourcesCfg);
        }
        return added;
    }

    private sealed record CachedCustomFeedEntry(string Title, string NormTitle, string FileSize, string UploadDate, string? Password, List<object> Links);
    private readonly ConcurrentDictionary<string, (DateTime WriteUtc, List<CachedCustomFeedEntry> Entries)> _parsedFeedCache = new(StringComparer.OrdinalIgnoreCase);

    private List<CachedCustomFeedEntry> GetOrLoadParsedCustomFeed(string feedId, string path)
    {
        var wt = File.GetLastWriteTimeUtc(path);
        if (_parsedFeedCache.TryGetValue(feedId, out var hit) && hit.WriteUtc == wt)
            return hit.Entries;

        var list = new List<CachedCustomFeedEntry>();
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path));
            var arr = node?["downloads"] as JsonArray ?? node as JsonArray;
            if (arr != null)
            {
                foreach (var item in arr.OfType<JsonObject>())
                {
                    string dlTitle = item["title"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrWhiteSpace(dlTitle)) continue;
                    var uris = item["uris"]?.AsArray()?.Select(u => u?.ToString() ?? "").Where(u => !string.IsNullOrWhiteSpace(u)).ToList()
                            ?? new List<string>();
                    if (uris.Count == 0) continue;

                    string fileSize = item["fileSize"]?.ToString() ?? "Custom JSON";
                    string uploadDate = item["uploadDate"]?.GetValue<string>() ?? "";
                    if (uploadDate.Length >= 10) uploadDate = uploadDate[..10];
                    list.Add(new CachedCustomFeedEntry(
                        dlTitle,
                        NormalizeTitleForMatch(dlTitle),
                        fileSize,
                        uploadDate,
                        item["filePassword"]?.GetValue<string>(),
                        uris.Select(ClassifyDownloadUri).ToList()));
                }
            }
        }
        catch { }

        _parsedFeedCache[feedId] = (wt, list);
        return list;
    }

    public List<object> MatchCustomJsonSourcesForGame(string gameTitleOrQuery, int maxResults = 40)
    {
        var results = new List<object>();
        if (string.IsNullOrWhiteSpace(gameTitleOrQuery)) return results;

        string normQuery = NormalizeTitleForMatch(gameTitleOrQuery);
        if (normQuery.Length < 2) return results;
        var tokens = normQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return results;

        string anchorToken = tokens[0];
        for (int i = 1; i < tokens.Length; i++)
        {
            if (tokens[i].Length > anchorToken.Length)
                anchorToken = tokens[i];
        }
        var anchorSv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(new[] { anchorToken });

        List<HydraCustomJsonSource> activeFeeds;
        lock (_lock) activeFeeds = _sourcesCfg.CustomSources.Where(c => c.Enabled).ToList();

        foreach (var feed in activeFeeds)
        {
            string path = Path.Combine(_feedsDir, $"{feed.Id}.json");
            if (!File.Exists(path)) continue;
            var entries = GetOrLoadParsedCustomFeed(feed.Id, path);
            if (entries.Count == 0) continue;
            string srcLabel = $"{feed.Name} (Custom JSON)";

            if (entries.Count >= 512)
            {
                string fp = $"{entries.Count}:{entries[0].Title}:{entries[^1].Title}";
                string ftsDomain = $"hydra_feed_{feed.Id}";
                SqliteCatalogFtsCacheService.Shared.UpsertDomainCatalog(
                    ftsDomain,
                    fp,
                    entries.Select((e, idx) => (idx.ToString(), e.Title, e.NormTitle)));

                var candidateIds = SqliteCatalogFtsCacheService.Shared.SearchIds(ftsDomain, normQuery, Math.Max(maxResults * 4, 250));
                if (candidateIds.Count > 0)
                {
                    foreach (string idStr in candidateIds)
                    {
                        if (!int.TryParse(idStr, out int idx) || idx < 0 || idx >= entries.Count) continue;
                        var entry = entries[idx];
                        if (!SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(entry.NormTitle, anchorSv)
                            || !SqliteCatalogFtsCacheService.MatchesAllTokensFast(entry.NormTitle, tokens))
                            continue;

                        results.Add(new
                        {
                            sourceName = srcLabel,
                            isCustomJson = true,
                            title = entry.Title,
                            fileSize = entry.FileSize,
                            uploadDate = entry.UploadDate,
                            password = entry.Password,
                            links = entry.Links
                        });
                        if (results.Count >= maxResults) return results;
                    }
                    if (results.Count >= maxResults) return results;
                    continue;
                }
            }

            foreach (var entry in entries)
            {
                bool matches = SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(entry.NormTitle, anchorSv)
                            && (entry.NormTitle.Contains(normQuery, StringComparison.OrdinalIgnoreCase)
                                || SqliteCatalogFtsCacheService.MatchesAllTokensFast(entry.NormTitle, tokens));
                if (!matches) continue;

                results.Add(new
                {
                    sourceName = srcLabel,
                    isCustomJson = true,
                    title = entry.Title,
                    fileSize = entry.FileSize,
                    uploadDate = entry.UploadDate,
                    password = entry.Password,
                    links = entry.Links
                });
                if (results.Count >= maxResults) return results;
            }
        }
        return results;
    }

    public static object ClassifyDownloadUri(string u)
    {
        bool isMagnet = u.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        bool isTorrent = u.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);
        bool isGofile = u.Contains("gofile.io", StringComparison.OrdinalIgnoreCase);
        bool isBuzz = u.Contains("buzzheavier", StringComparison.OrdinalIgnoreCase);
        bool isPixel = u.Contains("pixeldrain", StringComparison.OrdinalIgnoreCase);
        bool isFuckingFast = u.Contains("fuckingfast", StringComparison.OrdinalIgnoreCase);
        bool isMediaFire = u.Contains("mediafire.com", StringComparison.OrdinalIgnoreCase);
        string btih = ExtractMagnetBtih(u);
        string label = isMagnet ? "Magnet / Torrent"
            : isTorrent ? ".Torrent File"
            : isPixel ? "Pixeldrain (Direct API)"
            : isGofile ? "Gofile (Direct Guest API)"
            : isBuzz ? "Buzzheavier Direct"
            : isFuckingFast ? "FuckingFast Direct"
            : isMediaFire ? "MediaFire Direct"
            : "Direct HTTP / Hoster";
        return new
        {
            uri = u,
            isMagnet,
            isTorrent,
            isGofile,
            isPixeldrain = isPixel,
            btih,
            canInAppResolve = isMagnet || isTorrent || isPixel || isGofile || isBuzz || isFuckingFast || isMediaFire || u.StartsWith("http", StringComparison.OrdinalIgnoreCase),
            label
        };
    }

    public static string ExtractMagnetBtih(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return "";
        var m = MagnetBtihRx().Match(uri);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : "";
    }

    private static string NormalizeTitleForMatch(string s) =>
        NonLowerAlnumRunRx().Replace(s.ToLowerInvariant(), " ").Trim();

    // =========================================================================
    // 2. NATIVE DEBRID INTEGRATIONS (REAL-DEBRID, TORBOX, ALLDEBRID)
    // =========================================================================
    public object GetDebridState()
    {
        lock (_lock)
        {
            return new
            {
                ok = true,
                preferredProvider = _debridCfg.PreferredProvider,
                autoRouteMagnets = _debridCfg.AutoRouteMagnets,
                autoUnrestrictHosters = _debridCfg.AutoUnrestrictHosters,
                hasRealDebrid = !string.IsNullOrWhiteSpace(_debridCfg.RealDebridToken),
                hasTorBox = !string.IsNullOrWhiteSpace(_debridCfg.TorBoxToken),
                hasAllDebrid = !string.IsNullOrWhiteSpace(_debridCfg.AllDebridToken),
                realDebridMask = MaskSecret(_debridCfg.RealDebridToken),
                torBoxMask = MaskSecret(_debridCfg.TorBoxToken),
                allDebridMask = MaskSecret(_debridCfg.AllDebridToken)
            };
        }
    }

    private static string MaskSecret(string s) =>
        string.IsNullOrWhiteSpace(s) ? "" : (s.Length <= 6 ? "••••••" : $"{s[..3]}••••••{s[^3..]}");

    public object SaveDebridConfig(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("preferredProvider", out var pp) && pp.ValueKind == JsonValueKind.String)
                _debridCfg.PreferredProvider = pp.GetString() ?? "none";
            if (body.TryGetProperty("autoRouteMagnets", out var arm) && (arm.ValueKind == JsonValueKind.True || arm.ValueKind == JsonValueKind.False))
                _debridCfg.AutoRouteMagnets = arm.GetBoolean();
            if (body.TryGetProperty("autoUnrestrictHosters", out var auh) && (auh.ValueKind == JsonValueKind.True || auh.ValueKind == JsonValueKind.False))
                _debridCfg.AutoUnrestrictHosters = auh.GetBoolean();

            if (body.TryGetProperty("realDebridToken", out var rd) && rd.ValueKind == JsonValueKind.String)
            {
                string v = rd.GetString()?.Trim() ?? "";
                if (!v.Contains('•')) _debridCfg.RealDebridToken = v;
            }
            if (body.TryGetProperty("torBoxToken", out var tb) && tb.ValueKind == JsonValueKind.String)
            {
                string v = tb.GetString()?.Trim() ?? "";
                if (!v.Contains('•')) _debridCfg.TorBoxToken = v;
            }
            if (body.TryGetProperty("allDebridToken", out var ad) && ad.ValueKind == JsonValueKind.String)
            {
                string v = ad.GetString()?.Trim() ?? "";
                if (!v.Contains('•')) _debridCfg.AllDebridToken = v;
            }
            SaveJsonAtomic(_debridCfgPath, _debridCfg);
        }
        return GetDebridState();
    }

    public async Task<object> VerifyDebridAccountAsync(string provider)
    {
        string p = (provider ?? "").Trim().ToLowerInvariant();
        string token;
        lock (_lock)
        {
            token = p switch
            {
                "realdebrid" => _debridCfg.RealDebridToken,
                "torbox" => _debridCfg.TorBoxToken,
                "alldebrid" => _debridCfg.AllDebridToken,
                _ => ""
            };
        }
        if (string.IsNullOrWhiteSpace(token))
            return new { ok = false, provider = p, message = $"No API token saved for {provider}." };

        try
        {
            if (p == "realdebrid")
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.real-debrid.com/rest/1.0/user");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var resp = await Http.SendAsync(req);
                string txt = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode) return new { ok = false, provider = p, message = $"Real-Debrid HTTP {(int)resp.StatusCode}: {txt}" };
                var j = JsonNode.Parse(txt);
                return new
                {
                    ok = true,
                    provider = "realdebrid",
                    username = j?["username"]?.ToString() ?? "RD User",
                    plan = j?["type"]?.ToString() ?? "premium",
                    expiration = j?["expiration"]?.ToString() ?? "",
                    message = $"Real-Debrid connected: {j?["username"]} ({j?["type"]})"
                };
            }
            if (p == "torbox")
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.torbox.app/v1/api/user/me");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var resp = await Http.SendAsync(req);
                string txt = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode) return new { ok = false, provider = p, message = $"TorBox HTTP {(int)resp.StatusCode}: {txt}" };
                var d = JsonNode.Parse(txt)?["data"];
                return new
                {
                    ok = true,
                    provider = "torbox",
                    username = d?["email"]?.ToString() ?? "TorBox User",
                    plan = $"Plan {d?["plan"]}",
                    expiration = d?["premium_expires_at"]?.ToString() ?? "",
                    message = $"TorBox connected ({d?["email"]})"
                };
            }
            if (p == "alldebrid")
            {
                string url = $"https://api.alldebrid.com/v4/user?agent=UltimateControlCenter&apikey={Uri.EscapeDataString(token)}";
                string txt = await Http.GetStringAsync(url);
                var j = JsonNode.Parse(txt);
                if (j?["status"]?.ToString() != "success")
                    return new { ok = false, provider = p, message = j?["error"]?["message"]?.ToString() ?? "AllDebrid auth failed." };
                var u = j?["data"]?["user"];
                return new
                {
                    ok = true,
                    provider = "alldebrid",
                    username = u?["username"]?.ToString() ?? "AllDebrid User",
                    plan = (u?["isPremium"]?.GetValue<bool>() ?? false) ? "Premium" : "Free",
                    message = $"AllDebrid connected: {u?["username"]}"
                };
            }
            return new { ok = false, message = $"Unknown provider '{provider}'." };
        }
        catch (Exception ex)
        {
            return new { ok = false, provider = p, message = ex.Message };
        }
    }

    public async Task<Dictionary<string, bool>> CheckDebridInstantCacheAsync(IEnumerable<string> btihHashes)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var hashes = btihHashes.Where(h => !string.IsNullOrWhiteSpace(h) && h.Length >= 32).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
        if (hashes.Count == 0) return result;

        string provider, token;
        lock (_lock)
        {
            provider = _debridCfg.PreferredProvider;
            token = provider switch
            {
                "torbox" => _debridCfg.TorBoxToken,
                "alldebrid" => _debridCfg.AllDebridToken,
                "realdebrid" => _debridCfg.RealDebridToken,
                _ => ""
            };
        }
        if (string.IsNullOrWhiteSpace(token) || provider == "none") return result;

        try
        {
            if (provider == "torbox")
            {
                string csv = string.Join(",", hashes);
                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.torbox.app/v1/api/torrents/checkcached?hash={Uri.EscapeDataString(csv)}&format=list");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var resp = await Http.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    var arr = JsonNode.Parse(await resp.Content.ReadAsStringAsync())?["data"] as JsonArray;
                    if (arr != null)
                    {
                        foreach (var item in arr)
                        {
                            string? h = item?["hash"]?.ToString() ?? item?.ToString();
                            if (!string.IsNullOrEmpty(h)) result[h] = true;
                        }
                    }
                }
            }
            else if (provider == "alldebrid")
            {
                string qs = string.Join("&", hashes.Select(h => $"magnets[]={Uri.EscapeDataString(h)}"));
                string url = $"https://api.alldebrid.com/v4/magnet/instant?agent=UltimateControlCenter&apikey={Uri.EscapeDataString(token)}&{qs}";
                var magnets = JsonNode.Parse(await Http.GetStringAsync(url))?["data"]?["magnets"] as JsonArray;
                if (magnets != null)
                {
                    foreach (var m in magnets.OfType<JsonObject>())
                    {
                        string h = m["hash"]?.ToString() ?? m["magnet"]?.ToString() ?? "";
                        bool inst = m["instant"]?.GetValue<bool>() ?? false;
                        if (!string.IsNullOrEmpty(h)) result[h] = inst;
                    }
                }
            }
        }
        catch { }
        return result;
    }

    public async Task<(bool Ok, string Message, List<(string FileName, string DirectUrl, long SizeBytes)> Files)> ResolveLinkOrMagnetViaDebridAsync(
        string uri,
        int[]? selectedOneBasedFileIds = null)
    {
        var files = new List<(string FileName, string DirectUrl, long SizeBytes)>();
        string provider, token;
        lock (_lock)
        {
            provider = _debridCfg.PreferredProvider;
            token = provider switch
            {
                "realdebrid" => _debridCfg.RealDebridToken,
                "torbox" => _debridCfg.TorBoxToken,
                "alldebrid" => _debridCfg.AllDebridToken,
                _ => ""
            };
        }
        if (provider == "none" || string.IsNullOrWhiteSpace(token))
            return (false, "No active Debrid provider configured.", files);

        bool isMagnet = uri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);

        try
        {
            if (provider == "realdebrid")
            {
                if (!isMagnet)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.real-debrid.com/rest/1.0/unrestrict/link")
                    {
                        Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("link", uri) })
                    };
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var resp = await Http.SendAsync(req);
                    string txt = await resp.Content.ReadAsStringAsync();
                    if (!resp.IsSuccessStatusCode) return (false, $"RD unrestrict failed: {txt}", files);
                    var j = JsonNode.Parse(txt);
                    string dl = j?["download"]?.ToString() ?? "";
                    string fn = j?["filename"]?.ToString() ?? "download.bin";
                    long sz = j?["filesize"]?.GetValue<long>() ?? 0;
                    if (!string.IsNullOrEmpty(dl)) files.Add((fn, dl, sz));
                    return (files.Count > 0, files.Count > 0 ? "Resolved via Real-Debrid." : "RD returned empty link.", files);
                }
                else
                {
                    using var addReq = new HttpRequestMessage(HttpMethod.Post, "https://api.real-debrid.com/rest/1.0/torrents/addMagnet")
                    {
                        Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("magnet", uri) })
                    };
                    addReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var addResp = await Http.SendAsync(addReq);
                    string addTxt = await addResp.Content.ReadAsStringAsync();
                    if (!addResp.IsSuccessStatusCode) return (false, $"RD addMagnet failed: {addTxt}", files);
                    string tid = JsonNode.Parse(addTxt)?["id"]?.ToString() ?? "";

                    string selVal = (selectedOneBasedFileIds is { Length: > 0 })
                        ? string.Join(",", selectedOneBasedFileIds)
                        : "all";
                    using var selReq = new HttpRequestMessage(HttpMethod.Post, $"https://api.real-debrid.com/rest/1.0/torrents/selectFiles/{tid}")
                    {
                        Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("files", selVal) })
                    };
                    selReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var selResp = await Http.SendAsync(selReq);

                    using var infoReq = new HttpRequestMessage(HttpMethod.Get, $"https://api.real-debrid.com/rest/1.0/torrents/info/{tid}");
                    infoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var infoResp = await Http.SendAsync(infoReq);
                    var infoJson = JsonNode.Parse(await infoResp.Content.ReadAsStringAsync());
                    string status = infoJson?["status"]?.ToString() ?? "";
                    var links = infoJson?["links"] as JsonArray;
                    if (links == null || links.Count == 0)
                        return (false, $"Real-Debrid caching magnet on cloud servers (status: {status}). Try again once cached.", files);

                    foreach (var lk in links)
                    {
                        string rawLink = lk?.ToString() ?? "";
                        if (string.IsNullOrEmpty(rawLink)) continue;
                        var unr = await ResolveLinkOrMagnetViaDebridAsync(rawLink);
                        files.AddRange(unr.Files);
                    }
                    return (files.Count > 0, $"Resolved {files.Count} high-speed HTTPS stream(s) via Real-Debrid!", files);
                }
            }

            if (provider == "torbox" && isMagnet)
            {
                using var mp = new MultipartFormDataContent();
                mp.Add(new StringContent(uri), "magnet");
                using var createReq = new HttpRequestMessage(HttpMethod.Post, "https://api.torbox.app/v1/api/torrents/createtorrent") { Content = mp };
                createReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var createResp = await Http.SendAsync(createReq);
                var cj = JsonNode.Parse(await createResp.Content.ReadAsStringAsync());
                string tid = cj?["data"]?["torrent_id"]?.ToString() ?? "";
                if (string.IsNullOrEmpty(tid)) return (false, cj?["detail"]?.ToString() ?? "TorBox create torrent failed.", files);

                using var listReq = new HttpRequestMessage(HttpMethod.Get, $"https://api.torbox.app/v1/api/torrents/mylist?id={tid}");
                listReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var listResp = await Http.SendAsync(listReq);
                var dataNode = JsonNode.Parse(await listResp.Content.ReadAsStringAsync())?["data"];
                JsonObject? tObj = dataNode as JsonObject ?? (dataNode as JsonArray)?.FirstOrDefault() as JsonObject;
                if (!(tObj?["download_present"]?.GetValue<bool>() ?? false))
                    return (false, "TorBox accepted magnet and is caching it in cloud storage.", files);

                var tbFiles = tObj?["files"] as JsonArray;
                if (tbFiles != null)
                {
                    foreach (var f in tbFiles.OfType<JsonObject>())
                    {
                        int fid = f["id"]?.GetValue<int>() ?? 0;
                        if (selectedOneBasedFileIds is { Length: > 0 } && !selectedOneBasedFileIds.Contains(fid + 1) && !selectedOneBasedFileIds.Contains(fid))
                            continue;
                        string fn = Path.GetFileName(f["name"]?.ToString() ?? $"file_{fid}.bin");
                        long sz = f["size"]?.GetValue<long>() ?? 0;
                        string reqDl = $"https://api.torbox.app/v1/api/torrents/requestdl?token={Uri.EscapeDataString(token)}&torrent_id={tid}&file_id={fid}";
                        var dlJson = JsonNode.Parse(await Http.GetStringAsync(reqDl));
                        string direct = dlJson?["data"]?.ToString() ?? "";
                        if (!string.IsNullOrEmpty(direct)) files.Add((fn, direct, sz));
                    }
                }
                return (files.Count > 0, $"Resolved {files.Count} cached HTTPS stream(s) via TorBox!", files);
            }

            if (provider == "alldebrid" && !isMagnet)
            {
                string url = $"https://api.alldebrid.com/v4/link/unlock?agent=UltimateControlCenter&apikey={Uri.EscapeDataString(token)}&link={Uri.EscapeDataString(uri)}";
                var j = JsonNode.Parse(await Http.GetStringAsync(url));
                if (j?["status"]?.ToString() != "success")
                    return (false, j?["error"]?["message"]?.ToString() ?? "AllDebrid unlock failed.", files);
                var d = j?["data"];
                string dl = d?["link"]?.ToString() ?? "";
                string fn = d?["filename"]?.ToString() ?? "download.bin";
                long sz = d?["filesize"]?.GetValue<long>() ?? 0;
                if (!string.IsNullOrEmpty(dl)) files.Add((fn, dl, sz));
                return (files.Count > 0, "Resolved via AllDebrid!", files);
            }

            return (false, $"Unsupported URI/provider combination ({provider}).", files);
        }
        catch (Exception ex)
        {
            return (false, $"Debrid resolution error: {ex.Message}", files);
        }
    }

    // =========================================================================
    // 3. PUBLIC FILE-HOSTER DIRECT RESOLVER + MULTI-SEGMENT HTTP RANGE ENGINE
    // =========================================================================
    public async Task<object> ResolveAndStartDirectOrHosterDownloadAsync(
        string url,
        string? gameTitle = null,
        string? targetDir = null,
        bool? autoInstall = null,
        string? archivePassword = null)
    {
        if (string.IsNullOrWhiteSpace(url))
            return new { ok = false, message = "URL is empty." };

        bool shouldAutoInstall;
        bool tryDebridFirst;
        int segments;
        lock (_lock)
        {
            shouldAutoInstall = autoInstall ?? _sourcesCfg.AutoExtractAndInstall;
            tryDebridFirst = _debridCfg.PreferredProvider != "none" && _debridCfg.AutoUnrestrictHosters;
            segments = _sourcesCfg.SegmentedConnections;
        }

        string destFolder = !string.IsNullOrWhiteSpace(targetDir)
            ? targetDir
            : (!string.IsNullOrWhiteSpace(PcProfileManager.Current.DownloadsDir)
                ? PcProfileManager.Current.DownloadsDir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        Directory.CreateDirectory(destFolder);

        var resolvedFiles = new List<(string FileName, string DirectUrl, long SizeBytes, string SourceLabel, Dictionary<string, string>? Headers)>();

        // 1. Try Debrid unrestrict first if user configured a Debrid account
        if (tryDebridFirst)
        {
            var deb = await ResolveLinkOrMagnetViaDebridAsync(url);
            if (deb.Ok && deb.Files.Count > 0)
            {
                foreach (var f in deb.Files)
                    resolvedFiles.Add((f.FileName, f.DirectUrl, f.SizeBytes, $"Debrid ({_debridCfg.PreferredProvider})", null));
            }
        }

        // 2. Public API resolvers (Pixeldrain single/list, Gofile 2026 dynamic wt + Cookie, Buzzheavier HX, MediaFire, direct HTTP)
        if (resolvedFiles.Count == 0)
        {
            var pub = await TryResolvePublicHosterWithHeadersAsync(url);
            if (!pub.Ok)
            {
                return new
                {
                    ok = false,
                    requiresBrowserFallback = pub.RequiresBrowser,
                    fallbackUrl = url,
                    message = pub.Message
                };
            }
            resolvedFiles.AddRange(pub.Files);
        }

        var startedJobs = new List<object>();
        foreach (var f in resolvedFiles)
        {
            var job = EnqueueSegmentedDownloadJob(f.DirectUrl, f.FileName, destFolder, gameTitle ?? f.FileName, f.SourceLabel, f.SizeBytes, segments, shouldAutoInstall, f.Headers, url, archivePassword);
            startedJobs.Add(SerializeJob(job));
        }

        return new
        {
            ok = true,
            queuedCount = startedJobs.Count,
            jobs = startedJobs,
            message = $"Queued {startedJobs.Count} high-speed segmented download(s) ({segments}x parallel connections)!"
        };
    }

    public async Task<(bool Ok, bool RequiresBrowser, string Message, List<(string FileName, string DirectUrl, long SizeBytes, string SourceLabel)> Files)> TryResolvePublicHosterDirectUrlsAsync(string url)
    {
        var r = await TryResolvePublicHosterWithHeadersAsync(url);
        return (r.Ok, r.RequiresBrowser, r.Message, r.Files.Select(f => (f.FileName, f.DirectUrl, f.SizeBytes, f.SourceLabel)).ToList());
    }

    public async Task<(bool Ok, bool RequiresBrowser, string Message, List<(string FileName, string DirectUrl, long SizeBytes, string SourceLabel, Dictionary<string, string>? Headers)> Files)> TryResolvePublicHosterWithHeadersAsync(string url)
    {
        var list = new List<(string FileName, string DirectUrl, long SizeBytes, string SourceLabel, Dictionary<string, string>? Headers)>();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return (false, false, "Invalid URL.", list);

        string host = uri.Host.ToLowerInvariant();

        // A. Pixeldrain Official Public REST API (/u/{id} and /l/{listId})
        var pdFile = PixeldrainFileRx().Match(url);
        if (pdFile.Success)
        {
            string id = pdFile.Groups[1].Value;
            string fileName = $"pixeldrain_{id}.bin";
            long size = 0;
            try
            {
                var info = JsonNode.Parse(await Http.GetStringAsync($"https://pixeldrain.com/api/file/{id}/info"));
                fileName = info?["name"]?.GetValue<string>() ?? fileName;
                size = info?["size"]?.GetValue<long>() ?? 0;
            }
            catch { }
            list.Add((SanitizeFileName(fileName), $"https://pixeldrain.com/api/file/{id}?download", size, "Pixeldrain Direct API", null));
            return (true, false, "Resolved Pixeldrain direct API stream.", list);
        }

        var pdList = PixeldrainListRx().Match(url);
        if (pdList.Success)
        {
            string lid = pdList.Groups[1].Value;
            try
            {
                var info = JsonNode.Parse(await Http.GetStringAsync($"https://pixeldrain.com/api/list/{lid}"));
                var files = info?["files"] as JsonArray;
                if (files != null)
                {
                    foreach (var f in files.OfType<JsonObject>())
                    {
                        string fid = f["id"]?.ToString() ?? "";
                        string fn = f["name"]?.ToString() ?? $"part_{fid}.bin";
                        long sz = f["size"]?.GetValue<long>() ?? 0;
                        if (!string.IsNullOrEmpty(fid))
                            list.Add((SanitizeFileName(fn), $"https://pixeldrain.com/api/file/{fid}?download", sz, "Pixeldrain Album API", null));
                    }
                }
                if (list.Count > 0) return (true, false, $"Resolved {list.Count} files from Pixeldrain list.", list);
            }
            catch (Exception ex)
            {
                return (false, true, $"Pixeldrain list lookup failed ({ex.Message}).", list);
            }
        }

        // B. Gofile 2026 Official Guest API + Dynamic X-Website-Token (wt) + Cookie: accountToken
        if (url.Contains("gofile.io/d/", StringComparison.OrdinalIgnoreCase))
        {
            var gf = await ModernHosterResolver.TryResolveGofileAsync(Http, url);
            if (gf.Ok && gf.Files.Count > 0)
            {
                foreach (var f in gf.Files)
                    list.Add((SanitizeFileName(f.FileName), f.DirectUrl, f.SizeBytes, "Gofile Direct", f.Headers));
                return (true, false, gf.Message, list);
            }
            return (false, true, gf.Message, list);
        }

        // B2. Buzzheavier / bzzhr.co / bhvr.cc Direct HTMX Resolver (HX-Request -> hx-redirect)
        if (BuzzheavierHostRx().IsMatch(host))
        {
            var bz = await ModernHosterResolver.TryResolveBuzzheavierAsync(Http, url);
            if (bz.Ok && !string.IsNullOrEmpty(bz.DirectUrl))
            {
                list.Add((SanitizeFileName(bz.FileName), bz.DirectUrl, 0, "Buzzheavier Direct",
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Referer"] = url }));
                return (true, false, "Resolved Buzzheavier direct CDN stream.", list);
            }
        }

        // B3. MediaFire Direct Download Extractor
        if (host.Contains("mediafire.com", StringComparison.OrdinalIgnoreCase))
        {
            var mf = await ModernHosterResolver.TryResolveMediaFireAsync(Http, url);
            if (mf.Ok && !string.IsNullOrEmpty(mf.DirectUrl))
            {
                list.Add((SanitizeFileName(mf.FileName), mf.DirectUrl, 0, "MediaFire Direct", null));
                return (true, false, "Resolved MediaFire direct binary stream.", list);
            }
        }

        // B4. FuckingFast Direct HTML Link Extractor (plain public window.open("https://fuckingfast.co/dl/..."))
        if (host.Contains("fuckingfast.", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string ffHtml = await Http.GetStringAsync(uri);
                var dlMatch = FuckingFastWindowOpenRx().Match(ffHtml);
                if (dlMatch.Success)
                {
                    string directDl = dlMatch.Groups[1].Value;
                    int hashIdx = url.IndexOf('#');
                    string fn = hashIdx > 0 && hashIdx + 1 < url.Length
                        ? Uri.UnescapeDataString(url[(hashIdx + 1)..])
                        : "fuckingfast_update.rar";
                    list.Add((SanitizeFileName(fn), directDl, 0, "FuckingFast Direct", null));
                    return (true, false, "Resolved FuckingFast direct stream.", list);
                }
            }
            catch { }
        }

        // C. Standard Direct HTTP Stream Inspection (Archive.org, GitHub Releases, direct CDN files)
        try
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Get, uri);
            headReq.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await Http.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead);
            string mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";

            if (resp.IsSuccessStatusCode && !mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase))
            {
                long total = resp.Content.Headers.ContentRange?.Length
                          ?? resp.Content.Headers.ContentLength
                          ?? 0;
                string fn = resp.Content.Headers.ContentDisposition?.FileNameStar
                         ?? resp.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                         ?? Path.GetFileName(resp.RequestMessage?.RequestUri?.LocalPath ?? uri.LocalPath);
                if (string.IsNullOrWhiteSpace(fn) || !fn.Contains('.')) fn = "download.bin";
                list.Add((SanitizeFileName(fn), resp.RequestMessage?.RequestUri?.ToString() ?? url, total, host, null));
                return (true, false, "Verified direct binary HTTP stream.", list);
            }

            return (false, true, $"Hoster '{host}' returned an interactive web page ({mediaType}). Configure Real-Debrid/TorBox/AllDebrid or open in browser.", list);
        }
        catch (Exception ex)
        {
            return (false, true, $"Direct stream probe failed: {ex.Message}", list);
        }
    }

    private HydraManagedDownloadJob EnqueueSegmentedDownloadJob(
        string directUrl,
        string fileName,
        string destFolder,
        string gameTitle,
        string sourceLabel,
        long knownSize,
        int maxSegments,
        bool autoInstall,
        Dictionary<string, string>? customHeaders = null,
        string? originalHosterUrl = null,
        string? archivePassword = null)
    {
        string safeFn = SanitizeFileName(fileName);
        string targetPath = Path.Combine(destFolder, safeFn);
        var cts = new CancellationTokenSource();
        var job = new HydraManagedDownloadJob
        {
            Kind = "segmented",
            GameTitle = string.IsNullOrWhiteSpace(gameTitle) ? Path.GetFileNameWithoutExtension(safeFn) : gameTitle,
            FileName = safeFn,
            SourceLabel = sourceLabel,
            SourceUrl = directUrl,
            OriginalHosterUrl = originalHosterUrl ?? "",
            CustomHeaders = customHeaders != null && customHeaders.Count > 0 ? new Dictionary<string, string>(customHeaders, StringComparer.OrdinalIgnoreCase) : null,
            ArchivePassword = archivePassword ?? "",
            SaveDir = destFolder,
            TargetPath = targetPath,
            TotalBytes = knownSize,
            Segments = Math.Clamp(maxSegments, 1, 16),
            AutoInstall = autoInstall,
            Status = "Downloading",
            Cts = cts
        };
        _jobs[job.Id] = job;
        LiveEventBus.Emit(
            category: "download_started",
            title: $"Download Started: {job.GameTitle}",
            summary: $"{sourceLabel} ({job.Segments} streams) -> {destFolder}",
            severity: "info",
            details: new[] { $"File: {safeFn}", $"Source: {sourceLabel}", $"Folder: {destFolder}" },
            refreshTargets: new[] { "downloads" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "View Queue" },
            source: "Hydra Downloader");
        _ = Task.Run(() => RunSegmentedDownloadWorkerAsync(job));
        return job;
    }

    private async Task RunSegmentedDownloadWorkerAsync(HydraManagedDownloadJob job)
    {
        var token = job.Cts?.Token ?? CancellationToken.None;
        try
        {
            // Probe Range support & exact Content-Length (+ automatic Debrid failover on Pixeldrain/Hoster 403/429 quota limit!)
            bool supportsRanges = false;
            long totalLen = job.TotalBytes;
            using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                probeCts.CancelAfter(TimeSpan.FromSeconds(15));
                using var probeReq = new HttpRequestMessage(HttpMethod.Get, job.SourceUrl);
                probeReq.Headers.Range = new RangeHeaderValue(0, 0);
                DownloadsTrackerService.ApplyCustomHeaders(probeReq, job.CustomHeaders);
                using var probeResp = await DownloadHttp.SendAsync(probeReq, HttpCompletionOption.ResponseHeadersRead, probeCts.Token);

                if ((probeResp.StatusCode == HttpStatusCode.Forbidden || probeResp.StatusCode == HttpStatusCode.TooManyRequests)
                    && _debridCfg.PreferredProvider != "none")
                {
                    string failUrl = !string.IsNullOrWhiteSpace(job.OriginalHosterUrl) ? job.OriginalHosterUrl : job.SourceUrl;
                    var debFailover = await ResolveLinkOrMagnetViaDebridAsync(failUrl);
                    if (debFailover.Ok && debFailover.Files.Count > 0)
                    {
                        job.SourceUrl = debFailover.Files[0].DirectUrl;
                        job.CustomHeaders = null;
                        job.SourceLabel = $"Debrid Failover ({_debridCfg.PreferredProvider})";
                        _runner.Log("Debrid Failover", $"Hoster returned HTTP {(int)probeResp.StatusCode} — seamlessly switched '{job.FileName}' to {_debridCfg.PreferredProvider}!");
                        using var retryReq = new HttpRequestMessage(HttpMethod.Get, job.SourceUrl);
                        retryReq.Headers.Range = new RangeHeaderValue(0, 0);
                        using var retryResp = await DownloadHttp.SendAsync(retryReq, HttpCompletionOption.ResponseHeadersRead, probeCts.Token);
                        retryResp.EnsureSuccessStatusCode();
                        supportsRanges = retryResp.StatusCode == HttpStatusCode.PartialContent;
                        totalLen = supportsRanges ? (retryResp.Content.Headers.ContentRange?.Length ?? totalLen) : (retryResp.Content.Headers.ContentLength ?? totalLen);
                    }
                    else
                    {
                        probeResp.EnsureSuccessStatusCode();
                    }
                }
                else
                {
                    probeResp.EnsureSuccessStatusCode();
                    if (probeResp.StatusCode == HttpStatusCode.PartialContent)
                    {
                        supportsRanges = true;
                        totalLen = probeResp.Content.Headers.ContentRange?.Length ?? totalLen;
                    }
                    else
                    {
                        totalLen = probeResp.Content.Headers.ContentLength ?? totalLen;
                    }
                }
            }

            job.TotalBytes = totalLen;

            // Pre-Download Disk Space Guard (auto-picks largest fixed drive when C: is low!)
            bool autoPickDrive;
            lock (_lock) autoPickDrive = _sourcesCfg.AutoPickLargestDriveOnLowSpace;
            if (totalLen > 0)
            {
                var diskGuard = DownloadsTrackerService.ResolvePathWithDiskSpaceGuard(job.TargetPath, totalLen, isDirectoryPath: false, autoPickLargestDrive: autoPickDrive);
                if (!diskGuard.Ok)
                    throw new IOException(diskGuard.Message);
                if (diskGuard.ReroutedDrive)
                {
                    job.TargetPath = diskGuard.FinalPath;
                    job.SaveDir = Path.GetDirectoryName(diskGuard.FinalPath) ?? job.SaveDir;
                    _runner.Log("Disk Space Guard", diskGuard.Message);
                    LiveEventBus.Emit("hardware_audio_display", "Smart Disk Space Guard", diskGuard.Message, "info", refreshTargets: new[] { "downloads" }, source: "Disk Space Guard");
                }
            }

            int segCount = (supportsRanges && totalLen >= 8L * 1024 * 1024) ? job.Segments : 1;
            job.Segments = segCount;

            string partPath = job.TargetPath + ".uccpart";
            string segMetaPath = partPath + ".segstate.json";
            Directory.CreateDirectory(Path.GetDirectoryName(partPath)!);

            long[] segWritten = new long[segCount];
            if (File.Exists(partPath) && File.Exists(segMetaPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<long[]>(File.ReadAllText(segMetaPath));
                    if (loaded != null && loaded.Length == segCount && new FileInfo(partPath).Length == totalLen)
                        segWritten = loaded;
                }
                catch { }
            }
            else if (segCount == 1 && supportsRanges && File.Exists(partPath))
            {
                long existingSingle = new FileInfo(partPath).Length;
                if (existingSingle > 0 && (totalLen <= 0 || existingSingle < totalLen))
                    segWritten[0] = existingSingle;
            }

            long progressBytes = segWritten.Sum();
            var speedSw = Stopwatch.StartNew();
            long lastSampleBytes = progressBytes;
            long lastSampleMs = 0;

            using var speedTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            using var speedCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var samplerTask = Task.Run(async () =>
            {
                try
                {
                    while (await speedTimer.WaitForNextTickAsync(speedCts.Token))
                    {
                        long cur = Interlocked.Read(ref progressBytes);
                        long ms = speedSw.ElapsedMilliseconds;
                        long dt = Math.Max(1, ms - lastSampleMs);
                        job.DownloadedBytes = cur;
                        job.SpeedBps = (cur - lastSampleBytes) * 1000.0 / dt;
                        lastSampleBytes = cur;
                        lastSampleMs = ms;
                    }
                }
                catch { }
            }, CancellationToken.None);

            try
            {
                if (segCount == 1)
                {
                    long resumeFrom = supportsRanges ? segWritten[0] : 0;
                    using var singleReq = new HttpRequestMessage(HttpMethod.Get, job.SourceUrl);
                    DownloadsTrackerService.ApplyCustomHeaders(singleReq, job.CustomHeaders);
                    if (resumeFrom > 0) singleReq.Headers.Range = new RangeHeaderValue(resumeFrom, null);
                    using var resp = await DownloadHttp.SendAsync(singleReq, HttpCompletionOption.ResponseHeadersRead, token);
                    resp.EnsureSuccessStatusCode();
                    bool resumedOk = resumeFrom > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                    if (!resumedOk) { resumeFrom = 0; Interlocked.Exchange(ref progressBytes, 0); }
                    if (job.TotalBytes <= 0) job.TotalBytes = (resp.Content.Headers.ContentLength ?? 0) + resumeFrom;
                    await using var netStream = await resp.Content.ReadAsStreamAsync(token);
                    await using var fs = new FileStream(partPath, resumedOk ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 262144, useAsync: true);
                    byte[] buf = new byte[262144];
                    int read;
                    while ((read = await netStream.ReadAsync(buf, token)) > 0)
                    {
                        await fs.WriteAsync(buf.AsMemory(0, read), token);
                        Interlocked.Add(ref progressBytes, read);
                    }
                }
                else
                {
                    bool reusingPart = File.Exists(partPath) && new FileInfo(partPath).Length == totalLen && segWritten.Sum() > 0;
                    using var handle = File.OpenHandle(partPath, reusingPart ? FileMode.OpenOrCreate : FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite, FileOptions.Asynchronous);
                    if (!reusingPart) RandomAccess.SetLength(handle, totalLen);

                    long chunkSize = totalLen / segCount;
                    var segTasks = new List<Task>(segCount);
                    for (int idx = 0; idx < segCount; idx++)
                    {
                        int segIdx = idx;
                        long start = segIdx * chunkSize;
                        long end = (segIdx == segCount - 1) ? (totalLen - 1) : (start + chunkSize - 1);
                        segTasks.Add(Task.Run(async () =>
                        {
                            long already = segWritten[segIdx];
                            long reqStart = start + already;
                            if (reqStart > end) return;
                            using var segReq = new HttpRequestMessage(HttpMethod.Get, job.SourceUrl);
                            DownloadsTrackerService.ApplyCustomHeaders(segReq, job.CustomHeaders);
                            segReq.Headers.Range = new RangeHeaderValue(reqStart, end);
                            using var segResp = await DownloadHttp.SendAsync(segReq, HttpCompletionOption.ResponseHeadersRead, token);
                            segResp.EnsureSuccessStatusCode();
                            await using var s = await segResp.Content.ReadAsStreamAsync(token);
                            byte[] buf = new byte[262144];
                            long writePos = reqStart;
                            int r;
                            while ((r = await s.ReadAsync(buf, token)) > 0)
                            {
                                await RandomAccess.WriteAsync(handle, buf.AsMemory(0, r), writePos, token);
                                writePos += r;
                                Interlocked.Add(ref segWritten[segIdx], r);
                                Interlocked.Add(ref progressBytes, r);
                            }
                        }, token));
                    }
                    try
                    {
                        await Task.WhenAll(segTasks);
                    }
                    catch
                    {
                        try { File.WriteAllText(segMetaPath, JsonSerializer.Serialize(segWritten)); } catch { }
                        throw;
                    }
                }
            }
            finally
            {
                speedCts.Cancel();
                try { await samplerTask; } catch { }
            }

            job.DownloadedBytes = Interlocked.Read(ref progressBytes);
            if (job.TotalBytes <= 0) job.TotalBytes = job.DownloadedBytes;
            job.SpeedBps = 0;

            try { if (File.Exists(segMetaPath)) File.Delete(segMetaPath); } catch { }
            if (File.Exists(job.TargetPath)) File.Delete(job.TargetPath);
            File.Move(partPath, job.TargetPath);

            _runner.Log("Segmented DL", $"Completed {job.FileName} ({Math.Round(job.DownloadedBytes / (1024.0 * 1024), 1)} MB via {segCount} stream(s)).");

            if (job.CustomInPlaceUpgradeHandler != null)
            {
                await job.CustomInPlaceUpgradeHandler(job, job.TargetPath);
            }
            else if (job.AutoInstall && IsExtractableArchive(job.TargetPath))
            {
                await RunAutomatedExtractAndInstallPipelineAsync(job, job.TargetPath);
            }
            else
            {
                job.Status = "Completed";
                job.CompletedUtc = DateTime.UtcNow;
                string dom = LiveEventBus.InferDomainFromPath(job.SaveDir);
                var targets = new List<string> { "downloads", "quickhub" };
                if (dom != "downloads") targets.Add(dom);
                LiveEventBus.Emit(
                    category: "download_finished",
                    title: $"Download Finished: {job.GameTitle}",
                    summary: $"{job.FileName} ({Math.Round(job.DownloadedBytes / (1024.0 * 1024), 1)} MB) ready in {job.SaveDir}",
                    severity: "success",
                    details: new[] { $"File: {job.FileName}", $"Saved to: {job.SaveDir}", $"Refreshed: {string.Join(", ", targets)}" },
                    refreshTargets: targets,
                    jumpTarget: LiveEventBus.BuildJumpForDomain(dom),
                    source: "Hydra Downloader",
                    soundSlot: "download_complete");
            }
        }
        catch (OperationCanceledException)
        {
            job.SpeedBps = 0;
            if (job.Status != "Paused") job.Status = "Cancelled";
        }
        catch (Exception ex)
        {
            job.SpeedBps = 0;
            job.Status = "Error";
            job.Error = ex.Message;
            _runner.Log("Segmented DL", $"Failed {job.FileName}: {ex.Message}", isError: true);
            LiveEventBus.Emit(
                category: "error_warning",
                title: $"Download Failed: {job.GameTitle}",
                summary: ex.Message,
                severity: "error",
                refreshTargets: new[] { "downloads" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "Open Queue" },
                source: "Hydra Downloader");
        }
    }

    // =========================================================================
    // 3B. SMART REMOTE HTTP RANGE .ZIP CENTRAL-DIRECTORY DELTA PATCH ENGINE
    //     Downloads ONLY the 64KB-2MB Central Directory + changed file byte ranges!
    // =========================================================================
    public sealed record ZipCentralDirEntry(
        string RawName,
        string NormalizedPath,
        ushort Flags,
        ushort CompressionMethod,
        uint Crc32,
        long CompressedSize,
        long UncompressedSize,
        long LocalHeaderOffset);

    public sealed record SmartZipDeltaStartResult(
        bool Supported,
        bool AlreadyIdentical,
        string Reason,
        HydraManagedDownloadJob? Job,
        int ChangedFiles,
        int TotalFiles,
        long ChangedCompBytes,
        long FullArchiveBytes);

    private static readonly uint[] Crc32Table = BuildCrc32Table();
    private static uint[] BuildCrc32Table()
    {
        var tbl = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            tbl[i] = c;
        }
        return tbl;
    }

    public static uint ComputeBytesCrc32(ReadOnlySpan<byte> data, uint seed = 0u)
    {
        uint crc = ~seed;
        foreach (byte b in data)
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    public static uint ComputeFileCrc32(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 131072);
        byte[] buf = new byte[131072];
        uint crc = 0xFFFFFFFFu;
        int r;
        while ((r = fs.Read(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i < r; i++)
                crc = Crc32Table[(crc ^ buf[i]) & 0xFF] ^ (crc >> 8);
        }
        return ~crc;
    }

    public static bool TryLocateZipCentralDirectoryFromTail(
        ReadOnlySpan<byte> tailBytes,
        long tailStartOffsetInArchive,
        out long cdOffset,
        out long cdSize,
        out long zip64EocdOffsetNeeded)
    {
        cdOffset = 0;
        cdSize = 0;
        zip64EocdOffsetNeeded = -1;
        if (tailBytes.Length < 22) return false;

        int eocdPos = -1;
        for (int p = tailBytes.Length - 22; p >= 0; p--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tailBytes.Slice(p, 4)) == 0x06054b50u)
            {
                int commentLen = BinaryPrimitives.ReadUInt16LittleEndian(tailBytes.Slice(p + 20, 2));
                if (p + 22 + commentLen <= tailBytes.Length)
                {
                    eocdPos = p;
                    break;
                }
            }
        }
        if (eocdPos < 0) return false;

        uint cdSize32 = BinaryPrimitives.ReadUInt32LittleEndian(tailBytes.Slice(eocdPos + 12, 4));
        uint cdOffset32 = BinaryPrimitives.ReadUInt32LittleEndian(tailBytes.Slice(eocdPos + 16, 4));

        // Check ZIP64 End of Central Directory Locator (20 bytes right before EOCD)
        if (eocdPos >= 20 && BinaryPrimitives.ReadUInt32LittleEndian(tailBytes.Slice(eocdPos - 20, 4)) == 0x07064b50u)
        {
            long z64Off = (long)BinaryPrimitives.ReadUInt64LittleEndian(tailBytes.Slice(eocdPos - 20 + 8, 8));
            long relZ64 = z64Off - tailStartOffsetInArchive;
            if (relZ64 >= 0 && relZ64 + 56 <= tailBytes.Length &&
                BinaryPrimitives.ReadUInt32LittleEndian(tailBytes.Slice((int)relZ64, 4)) == 0x06064b50u)
            {
                cdSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(tailBytes.Slice((int)relZ64 + 40, 8));
                cdOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(tailBytes.Slice((int)relZ64 + 48, 8));
                return cdSize > 0 && cdOffset >= 0;
            }
            zip64EocdOffsetNeeded = z64Off;
            return true;
        }

        if (cdSize32 == 0xFFFFFFFFu || cdOffset32 == 0xFFFFFFFFu)
            return false;

        cdSize = cdSize32;
        cdOffset = cdOffset32;
        return cdSize > 0;
    }

    public static List<ZipCentralDirEntry> ParseZipCentralDirectoryEntries(ReadOnlySpan<byte> cdBytes, out bool hasEncryptedOrUnsupported)
    {
        var entries = new List<ZipCentralDirEntry>();
        hasEncryptedOrUnsupported = false;
        int p = 0;
        while (p + 46 <= cdBytes.Length)
        {
            uint sig = BinaryPrimitives.ReadUInt32LittleEndian(cdBytes.Slice(p, 4));
            if (sig != 0x02014b50u) break;

            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(cdBytes.Slice(p + 8, 2));
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(cdBytes.Slice(p + 10, 2));
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(cdBytes.Slice(p + 16, 4));
            uint comp32 = BinaryPrimitives.ReadUInt32LittleEndian(cdBytes.Slice(p + 20, 4));
            uint uncomp32 = BinaryPrimitives.ReadUInt32LittleEndian(cdBytes.Slice(p + 24, 4));
            ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(cdBytes.Slice(p + 28, 2));
            ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(cdBytes.Slice(p + 30, 2));
            ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(cdBytes.Slice(p + 32, 2));
            uint localOff32 = BinaryPrimitives.ReadUInt32LittleEndian(cdBytes.Slice(p + 42, 4));

            int nextPos = p + 46 + nameLen + extraLen + commentLen;
            if (nextPos > cdBytes.Length) break;

            if ((flags & 0x0001) != 0) // Encrypted ZIP entry
            {
                hasEncryptedOrUnsupported = true;
                return entries;
            }

            string rawName = Encoding.UTF8.GetString(cdBytes.Slice(p + 46, nameLen));
            long uncomp = uncomp32;
            long comp = comp32;
            long localOff = localOff32;

            if (uncomp32 == 0xFFFFFFFFu || comp32 == 0xFFFFFFFFu || localOff32 == 0xFFFFFFFFu)
            {
                var extra = cdBytes.Slice(p + 46 + nameLen, extraLen);
                int ep = 0;
                while (ep + 4 <= extra.Length)
                {
                    ushort eid = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(ep, 2));
                    ushort esz = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(ep + 2, 2));
                    if (ep + 4 + esz > extra.Length) break;
                    if (eid == 0x0001)
                    {
                        int zp = ep + 4;
                        int zEnd = ep + 4 + esz;
                        if (uncomp32 == 0xFFFFFFFFu && zp + 8 <= zEnd) { uncomp = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(zp, 8)); zp += 8; }
                        if (comp32 == 0xFFFFFFFFu && zp + 8 <= zEnd) { comp = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(zp, 8)); zp += 8; }
                        if (localOff32 == 0xFFFFFFFFu && zp + 8 <= zEnd) { localOff = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(zp, 8)); zp += 8; }
                        break;
                    }
                    ep += 4 + esz;
                }
            }

            bool isDir = rawName.EndsWith("/") || rawName.EndsWith("\\");
            if (!isDir)
            {
                string norm = rawName.Replace('/', '\\').TrimStart('\\');
                if (!string.IsNullOrWhiteSpace(norm) && !norm.Split('\\').Any(seg => seg == ".."))
                {
                    entries.Add(new ZipCentralDirEntry(rawName, norm, flags, method, crc, comp, uncomp, localOff));
                }
            }
            p = nextPos;
        }
        return entries;
    }

    public static List<(ZipCentralDirEntry Entry, string AlignedRelPath)> AlignZipEntriesToInstallDir(
        IReadOnlyList<ZipCentralDirEntry> entries,
        string localInstallDir)
    {
        if (entries.Count == 0) return new();

        // Check if all entries share a common top-level wrapper folder (e.g. "GameTitle v1.2\...")
        string? commonRoot = null;
        bool allHaveCommonRoot = true;
        foreach (var e in entries)
        {
            int slash = e.NormalizedPath.IndexOf('\\');
            if (slash <= 0) { allHaveCommonRoot = false; break; }
            string top = e.NormalizedPath[..slash];
            if (commonRoot == null) commonRoot = top;
            else if (!commonRoot.Equals(top, StringComparison.OrdinalIgnoreCase)) { allHaveCommonRoot = false; break; }
        }

        bool stripRoot = false;
        if (allHaveCommonRoot && !string.IsNullOrEmpty(commonRoot))
        {
            // Strip wrapper if commonRoot is NOT itself an existing subfolder of installDir (e.g. "b1" or "Engine" IS a real subfolder!)
            if (!Directory.Exists(Path.Combine(localInstallDir, commonRoot)))
            {
                stripRoot = true;
            }
            else
            {
                int hitsStripped = entries.Take(40).Count(e => File.Exists(Path.Combine(localInstallDir, e.NormalizedPath[(commonRoot.Length + 1)..])));
                int hitsUnstripped = entries.Take(40).Count(e => File.Exists(Path.Combine(localInstallDir, e.NormalizedPath)));
                if (hitsStripped > hitsUnstripped) stripRoot = true;
            }
        }

        int prefixLen = stripRoot && commonRoot != null ? commonRoot.Length + 1 : 0;
        return entries
            .Select(e => (e, prefixLen > 0 ? e.NormalizedPath[prefixLen..] : e.NormalizedPath))
            .Where(x => !string.IsNullOrWhiteSpace(x.Item2))
            .ToList();
    }

    private static async Task<byte[]> FetchHttpByteRangeAsync(
        string directUrl,
        Dictionary<string, string>? customHeaders,
        long startInclusive,
        long endInclusive,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, directUrl);
        req.Headers.Range = new RangeHeaderValue(startInclusive, endInclusive);
        DownloadsTrackerService.ApplyCustomHeaders(req, customHeaders);
        using var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (resp.StatusCode != HttpStatusCode.PartialContent)
            throw new IOException($"Server returned HTTP {(int)resp.StatusCode} instead of 206 Partial Content.");
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<SmartZipDeltaStartResult> TryStartSmartZipRangeDeltaDownloadAsync(
        string url,
        string gameTitle,
        string localInstallDir,
        string stageRootDir,
        HttpClient? customHttpForTests = null)
    {
        url = (url ?? "").Trim();
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(localInstallDir) || !Directory.Exists(localInstallDir))
            return new(false, false, "Invalid URL or install directory.", null, 0, 0, 0, 0);

        // Quick skip if URL obviously points to a solid .rar or .7z archive
        if (SolidArchiveUrlRx().IsMatch(url))
            return new(false, false, "Solid .rar/.7z archive does not support per-file HTTP byte-range random access.", null, 0, 0, 0, 0);

        string directUrl = url;
        string fileName = "update.zip";
        Dictionary<string, string>? headers = null;
        string sourceLabel = "HTTP Range ZIP Delta";

        if (customHttpForTests == null)
        {
            string debridPref;
            bool useDebrid;
            lock (_lock)
            {
                debridPref = _debridCfg.PreferredProvider;
                useDebrid = debridPref != "none" && _debridCfg.AutoUnrestrictHosters;
            }

            if (useDebrid)
            {
                var deb = await ResolveLinkOrMagnetViaDebridAsync(url);
                if (deb.Ok && deb.Files.Count == 1)
                {
                    directUrl = deb.Files[0].DirectUrl;
                    fileName = deb.Files[0].FileName;
                    sourceLabel = $"Smart ZIP Delta ({debridPref})";
                }
            }

            if (directUrl == url)
            {
                var pub = await TryResolvePublicHosterWithHeadersAsync(url);
                if (!pub.Ok || pub.Files.Count != 1)
                    return new(false, false, pub.Message, null, 0, 0, 0, 0);
                fileName = pub.Files[0].FileName;
                directUrl = pub.Files[0].DirectUrl;
                headers = pub.Files[0].Headers;
                sourceLabel = $"Smart ZIP Delta ({pub.Files[0].SourceLabel})";
            }
        }

        if (NonZipExtRx().IsMatch(fileName))
            return new(false, false, $"Archive '{fileName}' is not a .zip archive.", null, 0, 0, 0, 0);

        var http = customHttpForTests ?? DownloadHttp;
        try
        {
            using var probeCts = new CancellationTokenSource(TimeSpan.FromSeconds(14));
            long totalLen;
            using (var headReq = new HttpRequestMessage(HttpMethod.Get, directUrl))
            {
                headReq.Headers.Range = new RangeHeaderValue(0, 3);
                DownloadsTrackerService.ApplyCustomHeaders(headReq, headers);
                using var headResp = await http.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, probeCts.Token);
                if (headResp.StatusCode != HttpStatusCode.PartialContent)
                    return new(false, false, "Remote hoster does not support HTTP 206 byte ranges.", null, 0, 0, 0, 0);
                totalLen = headResp.Content.Headers.ContentRange?.Length ?? 0;
                byte[] magic = await headResp.Content.ReadAsByteArrayAsync(probeCts.Token);
                if (totalLen < 64 || magic.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(magic) != 0x04034b50u)
                    return new(false, false, "Remote stream is not a standard PKZIP archive.", null, 0, 0, 0, 0);
            }

            long tailLen = Math.Min(131072L, totalLen);
            long tailStart = totalLen - tailLen;
            byte[] tailBuf;
            using (var tailReq = new HttpRequestMessage(HttpMethod.Get, directUrl))
            {
                tailReq.Headers.Range = new RangeHeaderValue(tailStart, totalLen - 1);
                DownloadsTrackerService.ApplyCustomHeaders(tailReq, headers);
                using var tailResp = await http.SendAsync(tailReq, HttpCompletionOption.ResponseHeadersRead, probeCts.Token);
                if (tailResp.StatusCode != HttpStatusCode.PartialContent)
                    return new(false, false, "Tail range probe rejected.", null, 0, 0, 0, 0);
                tailBuf = await tailResp.Content.ReadAsByteArrayAsync(probeCts.Token);
            }

            if (!TryLocateZipCentralDirectoryFromTail(tailBuf, tailStart, out long cdOffset, out long cdSize, out long z64OffNeeded))
                return new(false, false, "Could not locate ZIP End of Central Directory.", null, 0, 0, 0, totalLen);

            if (z64OffNeeded >= 0)
            {
                using var zReq = new HttpRequestMessage(HttpMethod.Get, directUrl);
                zReq.Headers.Range = new RangeHeaderValue(z64OffNeeded, Math.Min(totalLen - 1, z64OffNeeded + 55));
                DownloadsTrackerService.ApplyCustomHeaders(zReq, headers);
                using var zResp = await http.SendAsync(zReq, HttpCompletionOption.ResponseHeadersRead, probeCts.Token);
                byte[] zBuf = await zResp.Content.ReadAsByteArrayAsync(probeCts.Token);
                if (zBuf.Length < 56 || BinaryPrimitives.ReadUInt32LittleEndian(zBuf) != 0x06064b50u)
                    return new(false, false, "Invalid ZIP64 EOCD header.", null, 0, 0, 0, totalLen);
                cdSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(zBuf.AsSpan(40, 8));
                cdOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(zBuf.AsSpan(48, 8));
            }

            if (cdSize <= 0 || cdSize > 64L * 1024 * 1024 || cdOffset < 0 || cdOffset + cdSize > totalLen)
                return new(false, false, "ZIP Central Directory out of bounds.", null, 0, 0, 0, totalLen);

            byte[] cdBuf;
            if (cdOffset >= tailStart && cdOffset + cdSize <= tailStart + tailBuf.Length)
            {
                cdBuf = tailBuf.AsSpan((int)(cdOffset - tailStart), (int)cdSize).ToArray();
            }
            else
            {
                using var cdReq = new HttpRequestMessage(HttpMethod.Get, directUrl);
                cdReq.Headers.Range = new RangeHeaderValue(cdOffset, cdOffset + cdSize - 1);
                DownloadsTrackerService.ApplyCustomHeaders(cdReq, headers);
                using var cdResp = await http.SendAsync(cdReq, HttpCompletionOption.ResponseHeadersRead, probeCts.Token);
                if (cdResp.StatusCode != HttpStatusCode.PartialContent)
                    return new(false, false, "Central Directory range fetch failed.", null, 0, 0, 0, totalLen);
                cdBuf = await cdResp.Content.ReadAsByteArrayAsync(probeCts.Token);
            }

            var rawEntries = ParseZipCentralDirectoryEntries(cdBuf, out bool encrypted);
            if (encrypted || rawEntries.Count == 0)
                return new(false, false, "Encrypted or empty ZIP archive.", null, 0, 0, 0, totalLen);

            var aligned = AlignZipEntriesToInstallDir(rawEntries, localInstallDir);
            if (aligned.Count == 0)
                return new(false, false, "No alignable files in ZIP archive.", null, 0, 0, 0, totalLen);

            var changed = new List<(ZipCentralDirEntry Entry, string AlignedRelPath)>();
            int unchangedCount = 0;
            long changedCompBytes = 0;

            foreach (var item in aligned)
            {
                string localFile = Path.Combine(localInstallDir, item.AlignedRelPath);
                bool matchesLocal = false;
                if (File.Exists(localFile))
                {
                    try
                    {
                        var fi = new FileInfo(localFile);
                        if (fi.Length == item.Entry.UncompressedSize)
                        {
                            if (item.Entry.UncompressedSize == 0 || ComputeFileCrc32(localFile) == item.Entry.Crc32)
                                matchesLocal = true;
                        }
                    }
                    catch { }
                }

                if (matchesLocal)
                {
                    unchangedCount++;
                }
                else
                {
                    // Only Store (0) and Deflate (8) are natively decompressible without downloading whole solid container
                    if (item.Entry.CompressionMethod is not (0 or 8))
                        return new(false, false, $"Changed entry uses compression method {item.Entry.CompressionMethod}.", null, 0, aligned.Count, 0, totalLen);
                    changed.Add(item);
                    changedCompBytes += item.Entry.CompressedSize + 64 + Encoding.UTF8.GetByteCount(item.Entry.RawName);
                }
            }

            if (changed.Count == 0)
            {
                return new(true, true, $"All {aligned.Count} files already match remote ZIP CRC-32 checksums (0 bytes needed)!", null, 0, aligned.Count, 0, totalLen);
            }

            // Require either meaningful overlap (>=1 unchanged file) or a small delta archive (<600 MB), and real bandwidth savings (<88% of full ZIP)
            if (unchangedCount == 0 || changedCompBytes >= (long)(totalLen * 0.88))
            {
                return new(false, false, "Most files in archive differ from local install; full segmented stream is faster.", null, changed.Count, aligned.Count, changedCompBytes, totalLen);
            }

            string deltaOutDir = Path.Combine(stageRootDir, "smart-zip-delta-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(deltaOutDir);

            double savedMb = Math.Round(Math.Max(0, totalLen - changedCompBytes) / (1024.0 * 1024.0), 1);
            int savedPct = totalLen > 0 ? (int)Math.Round((1.0 - (double)changedCompBytes / totalLen) * 100.0) : 0;

            var cts = new CancellationTokenSource();
            var job = new HydraManagedDownloadJob
            {
                Kind = "segmented",
                GameTitle = gameTitle,
                FileName = $"{Path.GetFileNameWithoutExtension(fileName)} [Smart Delta: {changed.Count}/{aligned.Count} files]",
                SourceLabel = $"{sourceLabel} • Saved {savedMb} MB ({savedPct}%)",
                SourceUrl = directUrl,
                OriginalHosterUrl = url,
                CustomHeaders = headers,
                SaveDir = stageRootDir,
                TargetPath = deltaOutDir,
                TotalBytes = changedCompBytes,
                Segments = Math.Min(4, changed.Count),
                AutoInstall = true,
                Status = "Downloading",
                Cts = cts
            };
            _jobs[job.Id] = job;

            LiveEventBus.Emit(
                category: "download_started",
                title: $"Smart Delta Patch Started: {gameTitle}",
                summary: $"Downloading only {changed.Count}/{aligned.Count} changed files ({Math.Round(changedCompBytes / (1024.0 * 1024.0), 1)} MB instead of {Math.Round(totalLen / (1024.0 * 1024.0), 1)} MB — saved {savedPct}%!)",
                severity: "info",
                details: new[] { $"Changed Files: {changed.Count} of {aligned.Count}", $"Bandwidth Saved: {savedMb} MB ({savedPct}%)" },
                refreshTargets: new[] { "downloads" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "View Queue" },
                source: "Smart ZIP Range Delta");

            _ = Task.Run(() => RunSmartZipRangeDeltaWorkerAsync(job, http, directUrl, headers, changed, totalLen));
            return new(true, false, $"Smart ZIP Range Delta active ({changed.Count}/{aligned.Count} changed files, saving {savedMb} MB / {savedPct}%).", job, changed.Count, aligned.Count, changedCompBytes, totalLen);
        }
        catch (Exception ex)
        {
            return new(false, false, $"ZIP Range Delta probe skipped: {ex.Message}", null, 0, 0, 0, 0);
        }
    }

    private async Task RunSmartZipRangeDeltaWorkerAsync(
        HydraManagedDownloadJob job,
        HttpClient http,
        string directUrl,
        Dictionary<string, string>? headers,
        List<(ZipCentralDirEntry Entry, string AlignedRelPath)> changedEntries,
        long fullArchiveLen)
    {
        var token = job.Cts?.Token ?? CancellationToken.None;
        long downloaded = 0;
        using var speedCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var sampler = Task.Run(async () =>
        {
            long prev = 0;
            var sw = Stopwatch.StartNew();
            while (!speedCts.IsCancellationRequested)
            {
                await Task.Delay(750, speedCts.Token);
                long cur = Interlocked.Read(ref downloaded);
                double sec = sw.Elapsed.TotalSeconds;
                if (sec > 0.1)
                {
                    job.SpeedBps = Math.Max(0, (cur - prev) / sec);
                    job.DownloadedBytes = cur;
                    prev = cur;
                    sw.Restart();
                }
            }
        }, speedCts.Token);

        try
        {
            using var sem = new SemaphoreSlim(4, 4);
            var tasks = changedEntries.Select(async item =>
            {
                await sem.WaitAsync(token);
                try
                {
                    var e = item.Entry;
                    int estHeader = 30 + Encoding.UTF8.GetByteCount(e.RawName) + 256;
                    long reqStart = e.LocalHeaderOffset;
                    long reqEnd = Math.Min(fullArchiveLen - 1, reqStart + estHeader + e.CompressedSize - 1);

                    byte[] slice;
                    using (var req = new HttpRequestMessage(HttpMethod.Get, directUrl))
                    {
                        req.Headers.Range = new RangeHeaderValue(reqStart, reqEnd);
                        DownloadsTrackerService.ApplyCustomHeaders(req, headers);
                        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
                        if (resp.StatusCode != HttpStatusCode.PartialContent)
                            throw new IOException($"Range request failed with HTTP {(int)resp.StatusCode}.");
                        slice = await resp.Content.ReadAsByteArrayAsync(token);
                    }

                    if (slice.Length < 30 || BinaryPrimitives.ReadUInt32LittleEndian(slice) != 0x04034b50u)
                        throw new InvalidDataException($"Invalid ZIP local file header for '{e.RawName}'.");

                    ushort lNameLen = BinaryPrimitives.ReadUInt16LittleEndian(slice.AsSpan(26, 2));
                    ushort lExtraLen = BinaryPrimitives.ReadUInt16LittleEndian(slice.AsSpan(28, 2));
                    int dataOffset = 30 + lNameLen + lExtraLen;
                    long neededTotal = dataOffset + e.CompressedSize;

                    byte[] compPayload;
                    if (neededTotal <= slice.Length)
                    {
                        compPayload = slice.AsSpan(dataOffset, (int)e.CompressedSize).ToArray();
                    }
                    else
                    {
                        // Local extra field was larger than 256 bytes — fetch exact compressed payload range
                        long exactDataStart = reqStart + dataOffset;
                        long exactDataEnd = exactDataStart + e.CompressedSize - 1;
                        using var req2 = new HttpRequestMessage(HttpMethod.Get, directUrl);
                        req2.Headers.Range = new RangeHeaderValue(exactDataStart, exactDataEnd);
                        DownloadsTrackerService.ApplyCustomHeaders(req2, headers);
                        using var resp2 = await http.SendAsync(req2, HttpCompletionOption.ResponseHeadersRead, token);
                        if (resp2.StatusCode != HttpStatusCode.PartialContent)
                            throw new IOException($"Payload range request failed with HTTP {(int)resp2.StatusCode}.");
                        compPayload = await resp2.Content.ReadAsByteArrayAsync(token);
                    }

                    Interlocked.Add(ref downloaded, compPayload.Length + dataOffset);

                    string outFile = Path.Combine(job.TargetPath, item.AlignedRelPath);
                    string? outParent = Path.GetDirectoryName(outFile);
                    if (!string.IsNullOrEmpty(outParent)) Directory.CreateDirectory(outParent);

                    uint crc = 0xFFFFFFFFu;
                    long written = 0;
                    await using (var outFs = new FileStream(outFile, FileMode.Create, FileAccess.Write, FileShare.None, 131072))
                    {
                        if (e.CompressionMethod == 0)
                        {
                            await outFs.WriteAsync(compPayload, token);
                            written = compPayload.Length;
                            for (int i = 0; i < compPayload.Length; i++)
                                crc = Crc32Table[(crc ^ compPayload[i]) & 0xFF] ^ (crc >> 8);
                        }
                        else
                        {
                            using var inMs = new MemoryStream(compPayload, writable: false);
                            await using var ds = new DeflateStream(inMs, CompressionMode.Decompress);
                            byte[] buf = new byte[131072];
                            int r;
                            while ((r = await ds.ReadAsync(buf, token)) > 0)
                            {
                                await outFs.WriteAsync(buf.AsMemory(0, r), token);
                                written += r;
                                for (int i = 0; i < r; i++)
                                    crc = Crc32Table[(crc ^ buf[i]) & 0xFF] ^ (crc >> 8);
                            }
                        }
                    }

                    uint finalCrc = ~crc;
                    if (written != e.UncompressedSize || finalCrc != e.Crc32)
                        throw new InvalidDataException($"CRC-32 / size mismatch on delta file '{item.AlignedRelPath}' (expected CRC 0x{e.Crc32:X8}, got 0x{finalCrc:X8}).");
                }
                finally
                {
                    sem.Release();
                }
            });

            await Task.WhenAll(tasks);
            speedCts.Cancel();
            try { await sampler; } catch { }

            job.DownloadedBytes = job.TotalBytes;
            job.SpeedBps = 0;
            _runner.Log("Smart ZIP Delta", $"Extracted & CRC-32 verified {changedEntries.Count} changed file(s) for '{job.GameTitle}'.");

            if (job.CustomInPlaceUpgradeHandler != null)
            {
                await job.CustomInPlaceUpgradeHandler(job, job.TargetPath);
            }
            else
            {
                job.Status = "Completed";
                job.CompletedUtc = DateTime.UtcNow;
            }
        }
        catch (OperationCanceledException)
        {
            speedCts.Cancel();
            job.SpeedBps = 0;
            if (job.Status != "Paused") job.Status = "Cancelled";
        }
        catch (Exception ex)
        {
            speedCts.Cancel();
            job.SpeedBps = 0;
            job.Status = "Error";
            job.Error = ex.Message;
            _runner.Log("Smart ZIP Delta", $"Failed '{job.GameTitle}': {ex.Message}", isError: true);
        }
    }

    // =========================================================================
    // 4. EMBEDDED ZERO-SETUP BITTORRENT ENGINE (MONOTORRENT) + FILE PICKER
    // =========================================================================
    private static TorrentSettings BuildTurboTorrentSettings() => new TorrentSettingsBuilder
    {
        CreateContainingDirectory = true,
        AllowDht = true,
        AllowPeerExchange = true,
        MaximumConnections = 160,
        UploadSlots = 16,
        MaximumDownloadRate = 0,
        MaximumUploadRate = 0
    }.ToSettings();

    private async Task<ClientEngine> EnsureTorrentEngineAsync()
    {
        if (_torrentEngine != null) return _torrentEngine;
        await _torrentGate.WaitAsync();
        try
        {
            if (_torrentEngine != null) return _torrentEngine;
            string cacheDir = Path.Combine(_ccDir, "monotorrent-cache");
            Directory.CreateDirectory(cacheDir);
            var settings = new EngineSettingsBuilder
            {
                CacheDirectory = cacheDir,
                AllowPortForwarding = true,
                AllowLocalPeerDiscovery = true,
                AutoSaveLoadDhtCache = true,
                AutoSaveLoadFastResume = true,
                AutoSaveLoadMagnetLinkMetadata = true,
                MaximumConnections = 350,
                MaximumHalfOpenConnections = 48,
                DiskCacheBytes = 64 * 1024 * 1024,
                MaximumDownloadRate = 0,
                MaximumUploadRate = 0,
                ConnectionTimeout = TimeSpan.FromSeconds(8),
                StaleRequestTimeout = TimeSpan.FromSeconds(15)
            }.ToSettings();
            _torrentEngine = new ClientEngine(settings);
            return _torrentEngine;
        }
        finally
        {
            _torrentGate.Release();
        }
    }

    public async Task<object> PreviewTorrentFilesAsync(string magnetOrPath, int timeoutSec = 22)
    {
        magnetOrPath = (magnetOrPath ?? "").Trim();
        if (string.IsNullOrWhiteSpace(magnetOrPath))
            return new { ok = false, message = "Magnet link or .torrent path is empty." };

        // Fast path A: Local .torrent file -> instant 0 ms parse!
        if (File.Exists(magnetOrPath) && magnetOrPath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var t = await Torrent.LoadAsync(magnetOrPath);
                var files = t.Files.Select((f, idx) =>
                {
                    bool opt = OptionalTorrentFileRx().IsMatch(f.Path);
                    return new
                    {
                        index = idx,
                        path = f.Path,
                        sizeBytes = f.Length,
                        sizeMb = Math.Round(f.Length / (1024.0 * 1024.0), 2),
                        isOptional = opt,
                        selected = !opt
                    };
                }).ToList();
                return new
                {
                    ok = true,
                    source = "torrent-file",
                    name = t.Name,
                    totalSizeBytes = t.Size,
                    optionalSavingsBytes = files.Where(x => x.isOptional).Sum(x => x.sizeBytes),
                    files
                };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = $"Could not parse .torrent file: {ex.Message}" };
            }
        }

        // Fast path B: Embedded MonoTorrent live metadata resolution from DHT/Trackers (with 14-tracker + custom tracker booster)
        string boostedPreviewMag = DownloadsTrackerService.BoostMagnetTrackers(magnetOrPath, _userCustom?.GetRawStateSnapshot().CustomTrackers);
        if (!MagnetLink.TryParse(boostedPreviewMag, out var magnet))
            return new { ok = false, message = "Invalid magnet URI or .torrent path." };

        var engine = await EnsureTorrentEngineAsync();
        string tempMetaSave = Path.Combine(_ccDir, "monotorrent-preview");
        Directory.CreateDirectory(tempMetaSave);

        TorrentManager? mgr = null;
        try
        {
            mgr = engine.Torrents.FirstOrDefault(x => x.InfoHashes == magnet.InfoHashes);
            bool ownedTemp = false;
            if (mgr == null)
            {
                mgr = await engine.AddAsync(magnet, tempMetaSave, BuildTurboTorrentSettings());
                ownedTemp = true;
                await mgr.StartAsync();
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(timeoutSec, 5, 45)));
            while (!mgr.HasMetadata && !cts.IsCancellationRequested)
            {
                await Task.Delay(300, cts.Token);
            }

            if (!mgr.HasMetadata)
            {
                if (ownedTemp)
                {
                    try { await mgr.StopAsync(); await engine.RemoveAsync(mgr); } catch { }
                }
                return new
                {
                    ok = false,
                    timedOut = true,
                    name = magnet.Name ?? "Magnet Download",
                    message = "DHT/Tracker metadata still connecting — you can start the download directly (files will auto-resolve in the background) or use Debrid."
                };
            }

            var fileList = mgr.Files.Select((f, idx) =>
            {
                bool opt = OptionalTorrentFileRx().IsMatch(f.Path);
                return new
                {
                    index = idx,
                    path = f.Path,
                    sizeBytes = f.Length,
                    sizeMb = Math.Round(f.Length / (1024.0 * 1024.0), 2),
                    isOptional = opt,
                    selected = !opt
                };
            }).ToList();

            if (ownedTemp)
            {
                try { await mgr.StopAsync(); await engine.RemoveAsync(mgr); } catch { }
            }

            return new
            {
                ok = true,
                source = "monotorrent-dht",
                name = mgr.Torrent?.Name ?? magnet.Name ?? "Torrent",
                totalSizeBytes = fileList.Sum(x => x.sizeBytes),
                optionalSavingsBytes = fileList.Where(x => x.isOptional).Sum(x => x.sizeBytes),
                files = fileList
            };
        }
        catch (OperationCanceledException)
        {
            if (mgr != null)
            {
                try { await mgr.StopAsync(); await engine.RemoveAsync(mgr); } catch { }
            }
            return new
            {
                ok = false,
                timedOut = true,
                name = magnet.Name ?? "Magnet Download",
                message = "Metadata preview timed out waiting for peers — you can start downloading immediately and MonoTorrent will fetch metadata in the background."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Torrent preview failed: {ex.Message}" };
        }
    }

    public async Task<object> StartSmartTorrentOrDebridAsync(
        string magnetOrPath,
        string? gameTitle = null,
        string? saveDir = null,
        int[]? selectedFileIndices = null,
        bool? autoInstall = null,
        string? forceMode = null,
        string? localSeedSourceDir = null)
    {
        magnetOrPath = (magnetOrPath ?? "").Trim();
        if (string.IsNullOrWhiteSpace(magnetOrPath))
            return new { ok = false, message = "Empty magnet or torrent path." };

        bool hasLocalDeltaSeed = !string.IsNullOrWhiteSpace(localSeedSourceDir) && Directory.Exists(localSeedSourceDir);
        string backend, debridPref;
        bool useDebrid, shouldAutoInstall, stopSeed;
        lock (_lock)
        {
            // When pre-seeding local game files for piece-hash delta patching, use embedded MonoTorrent so unchanged 4MB pieces are skipped!
            backend = hasLocalDeltaSeed && string.IsNullOrEmpty(forceMode) ? "embedded" : (forceMode ?? _sourcesCfg.TorrentBackend);
            debridPref = _debridCfg.PreferredProvider;
            useDebrid = !hasLocalDeltaSeed
                        && (string.IsNullOrEmpty(forceMode) || forceMode.Equals("embedded", StringComparison.OrdinalIgnoreCase))
                        && debridPref != "none" && _debridCfg.AutoRouteMagnets && magnetOrPath.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
            shouldAutoInstall = autoInstall ?? _sourcesCfg.AutoExtractAndInstall;
            stopSeed = _sourcesCfg.StopSeedingOnComplete;
        }

        string destDir = !string.IsNullOrWhiteSpace(saveDir)
            ? saveDir
            : (!string.IsNullOrWhiteSpace(PcProfileManager.Current.PrimaryGameVault) && Directory.Exists(PcProfileManager.Current.PrimaryGameVault)
                ? PcProfileManager.Current.PrimaryGameVault
                : PcProfileManager.Current.DownloadsDir);
        Directory.CreateDirectory(destDir);

        // 1. Try Debrid instant HTTPS resolution if enabled
        if (useDebrid || string.Equals(forceMode, "debrid", StringComparison.OrdinalIgnoreCase))
        {
            int[]? oneBased = selectedFileIndices?.Select(i => i + 1).ToArray();
            var deb = await ResolveLinkOrMagnetViaDebridAsync(magnetOrPath, oneBased);
            if (deb.Ok && deb.Files.Count > 0)
            {
                var started = deb.Files.Select(f =>
                    SerializeJob(EnqueueSegmentedDownloadJob(f.DirectUrl, f.FileName, destDir, gameTitle ?? f.FileName, $"Debrid ({debridPref})", f.SizeBytes, _sourcesCfg.SegmentedConnections, shouldAutoInstall))).ToList();
                return new
                {
                    ok = true,
                    engine = $"debrid-{debridPref}",
                    jobs = started,
                    message = $"Resolved magnet via {debridPref} into {started.Count} max-speed HTTPS download(s)!"
                };
            }
            if (string.Equals(forceMode, "debrid", StringComparison.OrdinalIgnoreCase))
                return new { ok = false, message = deb.Message };
        }

        // 2. External qBittorrent option if user explicitly selected qbittorrent — route through DownloadsTrackerService WebUI/CLI so save path, custom trackers & ratio limits apply!
        if (backend.Equals("qbittorrent", StringComparison.OrdinalIgnoreCase))
        {
            if (_dlTracker != null)
                return await _dlTracker.RouteMagnetSmartAsync(magnetOrPath, domainHint: "game", titleHint: gameTitle, customSaveDir: destDir, forceQbittorrent: true);
            if (DownloadsTrackerService.IsProtocolHandlerRegistered("magnet"))
            {
                _runner.LaunchDetached(DownloadsTrackerService.BoostMagnetTrackers(magnetOrPath, _userCustom?.GetRawStateSnapshot().CustomTrackers));
                return new { ok = true, engine = "qbittorrent", message = $"Sent magnet to qBittorrent (save vault: {destDir})." };
            }
        }

        // 3. Built-in Zero-Setup MonoTorrent Engine (Turbo-tuned: 160 peer conn/torrent + 14-tracker & custom tracker booster)!
        var engine = await EnsureTorrentEngineAsync();
        TorrentManager mgr;
        string displayTitle = gameTitle ?? "Torrent Download";
        var turboSettings = BuildTurboTorrentSettings();

        if (File.Exists(magnetOrPath) && magnetOrPath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        {
            var t = await Torrent.LoadAsync(magnetOrPath);
            displayTitle = string.IsNullOrWhiteSpace(gameTitle) ? t.Name : gameTitle!;
            mgr = await engine.AddAsync(t, destDir, turboSettings);
        }
        else if (MagnetLink.TryParse(DownloadsTrackerService.BoostMagnetTrackers(magnetOrPath, _userCustom?.GetRawStateSnapshot().CustomTrackers), out var magnet))
        {
            if (string.IsNullOrWhiteSpace(gameTitle) && !string.IsNullOrWhiteSpace(magnet.Name))
                displayTitle = magnet.Name;
            var existing = engine.Torrents.FirstOrDefault(x => x.InfoHashes == magnet.InfoHashes);
            if (existing != null)
            {
                try { await existing.StopAsync(); await engine.RemoveAsync(existing); } catch { }
            }
            mgr = await engine.AddAsync(magnet, destDir, turboSettings);
        }
        else
        {
            return new { ok = false, message = "Invalid magnet link or .torrent file." };
        }

        var cts = new CancellationTokenSource();
        var job = new HydraManagedDownloadJob
        {
            Kind = "monotorrent",
            GameTitle = displayTitle,
            FileName = displayTitle,
            SourceLabel = "Built-In BitTorrent (MonoTorrent)",
            SourceUrl = magnetOrPath,
            SaveDir = destDir,
            TargetPath = mgr.ContainingDirectory ?? destDir,
            Status = mgr.HasMetadata ? "Downloading" : "Metadata",
            AutoInstall = shouldAutoInstall,
            TorrentMgr = mgr,
            Cts = cts
        };
        _jobs[job.Id] = job;
        LiveEventBus.Emit(
            category: "download_started",
            title: $"Torrent Started: {displayTitle}",
            summary: $"Built-in BitTorrent (MonoTorrent) -> {destDir}",
            severity: "info",
            details: new[] { $"Title: {displayTitle}", $"Folder: {destDir}", $"Zero-Seed Auto-Stop: {(stopSeed ? "ON" : "OFF")}" },
            refreshTargets: new[] { "downloads" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "View Queue" },
            source: "Built-In MonoTorrent");

        _ = Task.Run(() => MonitorEmbeddedTorrentJobAsync(job, selectedFileIndices, stopSeed, localSeedSourceDir));
        _runner.Log("MonoTorrent", $"Started embedded torrent '{displayTitle}' -> {destDir}");
        return new
        {
            ok = true,
            engine = "monotorrent",
            job = SerializeJob(job),
            message = hasLocalDeltaSeed
                ? $"Started '{displayTitle}' with Smart Local-File Piece-Hash Delta Sync (reusing unchanged local files, downloading modified pieces only)!"
                : $"Started '{displayTitle}' in UCC's built-in BitTorrent engine (zero external setup required)!"
        };
    }

    private async Task<long> PreSeedLocalFilesForTorrentDeltaAsync(
        TorrentManager mgr,
        HydraManagedDownloadJob job,
        string localSeedSourceDir,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(localSeedSourceDir) || !Directory.Exists(localSeedSourceDir) || mgr.Files.Count == 0)
            return 0;

        // Skip pre-seeding if the torrent is just packed setup/rar/7z containers rather than raw game files
        int archiveLikeCount = mgr.Files.Count(f => TorrentContainerFileRx().IsMatch(f.Path));
        if (archiveLikeCount > 0 && archiveLikeCount >= mgr.Files.Count / 2)
            return 0;

        // Index local files by relative path AND by unique (FileName, Length) for fast lookup
        var localByRel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var localByNameAndLen = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string rootNorm = Path.GetFullPath(localSeedSourceDir).TrimEnd('\\', '/');

        foreach (string lf in Directory.EnumerateFiles(rootNorm, "*", SearchOption.AllDirectories))
        {
            string rel = lf[(rootNorm.Length + 1)..].Replace('/', '\\');
            if (rel.StartsWith(".ucc-update-", StringComparison.OrdinalIgnoreCase)) continue;
            localByRel[rel] = lf;
            try
            {
                long len = new FileInfo(lf).Length;
                if (len >= 262144) // >=256 KB
                {
                    string key = $"{Path.GetFileName(lf)}|{len}";
                    localByNameAndLen[key] = localByNameAndLen.ContainsKey(key) ? null : lf; // null marks non-unique
                }
            }
            catch { }
        }

        var matches = new List<(ITorrentManagerFile TFile, string LocalPath)>();
        long matchedBytes = 0;
        foreach (var tf in mgr.Files)
        {
            if (tf.Priority == Priority.DoNotDownload || tf.Length <= 0) continue;
            string tRel = tf.Path.Replace('/', '\\').TrimStart('\\');
            string? src = null;
            if (localByRel.TryGetValue(tRel, out string? directHit))
            {
                src = directHit;
            }
            else
            {
                int slash = tRel.IndexOf('\\');
                if (slash > 0 && localByRel.TryGetValue(tRel[(slash + 1)..], out string? strippedHit))
                    src = strippedHit;
            }
            if (src == null && tf.Length >= 262144 &&
                localByNameAndLen.TryGetValue($"{Path.GetFileName(tRel)}|{tf.Length}", out string? uniqueHit) &&
                !string.IsNullOrEmpty(uniqueHit))
            {
                src = uniqueHit;
            }

            if (src != null)
            {
                matches.Add((tf, src));
                matchedBytes += tf.Length;
            }
        }

        // Only pause & pre-seed if at least 16 MB of local files match
        if (matchedBytes < 16L * 1024 * 1024)
            return 0;

        await mgr.StopAsync();
        job.Status = "Extracting";
        long copiedBytes = 0;
        foreach (var (tf, localSrc) in matches)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string dst = tf.FullPath;
                if (File.Exists(dst) && new FileInfo(dst).Length == tf.Length)
                {
                    copiedBytes += tf.Length;
                    continue;
                }
                string? parent = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Copy(localSrc, dst, overwrite: true);
                copiedBytes += tf.Length;
            }
            catch { }
        }

        if (copiedBytes > 0)
        {
            double gb = Math.Round(copiedBytes / (1024.0 * 1024.0 * 1024.0), 2);
            double mb = Math.Round(copiedBytes / (1024.0 * 1024.0), 1);
            job.SourceLabel = $"Smart BitTorrent Piece-Delta ({(gb >= 1.0 ? $"{gb} GB" : $"{mb} MB")} reused locally)";
            _runner.Log("Smart Torrent Delta", $"Pre-seeded {matches.Count} existing local file(s) ({mb} MB) for '{job.GameTitle}' -> running fast piece hash-diff!");
        }

        await mgr.HashCheckAsync(autoStart: true);
        return copiedBytes;
    }

    private async Task MonitorEmbeddedTorrentJobAsync(HydraManagedDownloadJob job, int[]? selectedIndices, bool stopSeedingOnComplete, string? localSeedSourceDir = null)
    {
        var mgr = job.TorrentMgr!;
        var token = job.Cts?.Token ?? CancellationToken.None;
        bool prioritiesApplied = false;

        try
        {
            await mgr.StartAsync();

            while (!token.IsCancellationRequested)
            {
                if (mgr.HasMetadata && !prioritiesApplied)
                {
                    prioritiesApplied = true;
                    job.FileName = mgr.Torrent?.Name ?? job.GameTitle;
                    job.TargetPath = mgr.ContainingDirectory ?? job.SaveDir;

                    if (selectedIndices is { Length: > 0 })
                    {
                        var allow = new HashSet<int>(selectedIndices);
                        for (int i = 0; i < mgr.Files.Count; i++)
                        {
                            var prio = allow.Contains(i) ? Priority.Normal : Priority.DoNotDownload;
                            await mgr.SetFilePriorityAsync(mgr.Files[i], prio);
                        }
                    }

                    job.TotalBytes = mgr.Files.Where(f => f.Priority != Priority.DoNotDownload).Sum(f => f.Length);
                    bool autoPickTorrentDrive;
                    lock (_lock) autoPickTorrentDrive = _sourcesCfg.AutoPickLargestDriveOnLowSpace;
                    var torrentSpace = DownloadsTrackerService.ResolvePathWithDiskSpaceGuard(job.SaveDir, job.TotalBytes, isDirectoryPath: true, autoPickLargestDrive: false);
                    if (!torrentSpace.Ok && !autoPickTorrentDrive)
                    {
                        await mgr.PauseAsync();
                        job.Status = "Error";
                        job.Error = torrentSpace.Message;
                        break;
                    }

                    if (!string.IsNullOrWhiteSpace(localSeedSourceDir))
                    {
                        try { await PreSeedLocalFilesForTorrentDeltaAsync(mgr, job, localSeedSourceDir, token); }
                        catch (OperationCanceledException) { throw; }
                        catch { if (mgr.State == TorrentState.Stopped) await mgr.StartAsync(); }
                    }
                }

                if (mgr.State == TorrentState.Paused)
                {
                    job.Status = "Paused";
                    job.SpeedBps = 0;
                }
                else if (!mgr.HasMetadata || mgr.State == TorrentState.Metadata)
                {
                    job.Status = "Metadata";
                }
                else
                {
                    job.Status = "Downloading";
                    if (job.TotalBytes <= 0 && mgr.Torrent != null) job.TotalBytes = mgr.Torrent.Size;
                    job.DownloadedBytes = (long)Math.Round((mgr.Progress / 100.0) * job.TotalBytes);
                    job.SpeedBps = mgr.Monitor.DownloadRate;
                    job.Seeds = mgr.Peers.Seeds;
                    job.Peers = mgr.Peers.Leechs + mgr.Peers.Seeds;
                }

                bool finished = mgr.HasMetadata && (mgr.Complete || mgr.State == TorrentState.Seeding || mgr.Progress >= 99.99);
                if (finished)
                {
                    job.DownloadedBytes = job.TotalBytes;
                    job.SpeedBps = 0;
                    if (stopSeedingOnComplete)
                    {
                        try { await mgr.StopAsync(); } catch { }
                    }

                    _runner.Log("MonoTorrent", $"Completed torrent '{job.FileName}' (Zero-Seed auto-stop={stopSeedingOnComplete}).");

                    if (job.CustomInPlaceUpgradeHandler != null)
                        await job.CustomInPlaceUpgradeHandler(job, mgr.ContainingDirectory ?? job.SaveDir);
                    else if (job.AutoInstall)
                        await RunAutomatedExtractAndInstallPipelineAsync(job, mgr.ContainingDirectory ?? job.SaveDir);
                    else
                    {
                        job.Status = "Completed";
                        job.CompletedUtc = DateTime.UtcNow;
                        string dom = LiveEventBus.InferDomainFromPath(job.SaveDir);
                        var targets = new List<string> { "downloads", "quickhub" };
                        if (dom != "downloads") targets.Add(dom);
                        LiveEventBus.Emit(
                            category: "download_finished",
                            title: $"Torrent Finished: {job.GameTitle}",
                            summary: $"Completed cleanly (Zero-Seed={stopSeedingOnComplete}) in {job.SaveDir}",
                            severity: "success",
                            details: new[] { $"Title: {job.GameTitle}", $"Folder: {job.SaveDir}", $"Refreshed: {string.Join(", ", targets)}" },
                            refreshTargets: targets,
                            jumpTarget: LiveEventBus.BuildJumpForDomain(dom),
                            source: "Built-In MonoTorrent",
                            soundSlot: "download_complete");
                    }
                    break;
                }

                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException)
        {
            job.SpeedBps = 0;
            try { await mgr.StopAsync(); } catch { }
            if (job.Status != "Paused") job.Status = "Cancelled";
        }
        catch (Exception ex)
        {
            job.SpeedBps = 0;
            job.Status = "Error";
            job.Error = ex.Message;
        }
    }

    public async Task<object> ControlManagedJobAsync(string id, string action)
    {
        if (!_jobs.TryGetValue(id, out var job))
            return new { ok = false, message = $"Job '{id}' not found." };

        action = (action ?? "").Trim().ToLowerInvariant();
        if (action == "pause")
        {
            if (job.TorrentMgr != null) await job.TorrentMgr.PauseAsync();
            else { job.Status = "Paused"; job.Cts?.Cancel(); }
            return new { ok = true, job = SerializeJob(job), message = $"Paused '{job.FileName}'." };
        }
        if (action == "resume")
        {
            if (job.TorrentMgr != null)
            {
                await job.TorrentMgr.StartAsync();
                job.Status = "Downloading";
                return new { ok = true, job = SerializeJob(job), message = $"Resumed '{job.FileName}'." };
            }
            if (job.Kind == "segmented" && !string.IsNullOrEmpty(job.SourceUrl))
            {
                job.Cts = new CancellationTokenSource();
                job.Status = "Downloading";
                _ = Task.Run(() => RunSegmentedDownloadWorkerAsync(job));
                return new { ok = true, job = SerializeJob(job), message = $"Restarted '{job.FileName}'." };
            }
            if (job.Kind == "legendary" && !string.IsNullOrEmpty(job.SourceUrl) && job.SourceUrl.StartsWith("legendary://", StringComparison.OrdinalIgnoreCase))
            {
                string exe = FindLegendaryExecutable();
                if (string.IsNullOrEmpty(exe))
                    return new { ok = false, message = "legendary.exe not found." };
                string payload = job.SourceUrl["legendary://".Length..];
                int sl = payload.IndexOf('/');
                string lMode = sl > 0 ? payload[..sl] : "update";
                string appName = sl > 0 ? payload[(sl + 1)..] : payload;
                job.Cts = new CancellationTokenSource();
                job.Status = "Downloading";
                job.Error = "";
                string args = lMode.Equals("install", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(job.SaveDir)
                    ? $"install \"{appName}\" --base-path \"{job.SaveDir}\" -y"
                    : $"update \"{appName}\" -y";
                _ = Task.Run(() => RunLegendaryWorkerAsync(job, exe, args, job.Cts.Token));
                return new { ok = true, job = SerializeJob(job), message = $"Resumed Epic Legendary job '{job.FileName}'!" };
            }
        }
        if (action == "cancel" || action == "remove")
        {
            job.Cts?.Cancel();
            if (job.TorrentMgr != null && _torrentEngine != null)
            {
                try { await job.TorrentMgr.StopAsync(); await _torrentEngine.RemoveAsync(job.TorrentMgr); } catch { }
            }
            job.Status = "Cancelled";
            if (action == "remove") _jobs.TryRemove(id, out _);
            return new { ok = true, message = $"{(action == "remove" ? "Removed" : "Cancelled")} '{job.FileName}'." };
        }
        return new { ok = false, message = $"Unknown job action '{action}'." };
    }

    public async Task<(bool Ok, string MagnetUri, string Title, string SaveDir, string Message)> PopMagnetJobForExternalHandoffAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !_jobs.TryGetValue(id, out var job))
            return (false, "", "", "", "Torrent job not found.");
        if (string.IsNullOrWhiteSpace(job.SourceUrl) || !job.SourceUrl.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return (false, "", "", "", "Only magnet torrent jobs can be handed off to qBittorrent.");

        string mag = job.SourceUrl;
        string title = !string.IsNullOrWhiteSpace(job.GameTitle) ? job.GameTitle : job.FileName;
        string saveDir = !string.IsNullOrWhiteSpace(job.SaveDir) ? job.SaveDir : job.TargetPath;

        job.Cts?.Cancel();
        if (job.TorrentMgr != null && _torrentEngine != null)
        {
            try { await job.TorrentMgr.StopAsync(); await _torrentEngine.RemoveAsync(job.TorrentMgr); } catch { }
        }
        job.Status = "Cancelled";
        _jobs.TryRemove(id, out _);
        return (true, mag, title, saveDir, "");
    }

    public List<object> GetManagedJobsForUnifiedQueue() =>
        _jobs.Values.OrderByDescending(j => j.StartedUtc).Select(SerializeJob).ToList();

    private static object SerializeJob(HydraManagedDownloadJob j)
    {
        double pct = j.Status == "Extracting"
            ? Math.Round(Math.Clamp(j.ProgressPct, 0, 100), 1)
            : (j.TotalBytes > 0
                ? Math.Round(Math.Clamp(j.DownloadedBytes * 100.0 / j.TotalBytes, 0, 100), 1)
                : (j.Status is "Completed" or "ReadyToInstallSetup" ? 100.0 : Math.Round(Math.Clamp(j.ProgressPct, 0, 100), 1)));
        int? etaSec = (j.Status != "Extracting" && j.SpeedBps > 1024 && j.TotalBytes > j.DownloadedBytes)
            ? (int)Math.Round((j.TotalBytes - j.DownloadedBytes) / j.SpeedBps)
            : null;
        return new
        {
            id = j.Id,
            kind = j.Kind,
            isMagnet = !string.IsNullOrWhiteSpace(j.SourceUrl) && j.SourceUrl.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase),
            gameTitle = j.GameTitle,
            fileName = j.FileName,
            sourceLabel = j.SourceLabel,
            targetPath = j.TargetPath,
            saveDir = j.SaveDir,
            status = j.Status,
            totalBytes = j.TotalBytes,
            downloadedBytes = j.DownloadedBytes,
            progressPct = pct,
            speedMbps = Math.Round(j.SpeedBps / (1024.0 * 1024.0), 2),
            etaSeconds = etaSec,
            segments = j.Segments,
            seeds = j.Seeds,
            peers = j.Peers,
            passwordRequired = j.PasswordRequired,
            defenderQuarantinedFiles = j.DefenderQuarantinedFiles,
            missingRedistPackages = j.MissingRedistPackages,
            detectedExePath = j.DetectedExePath,
            registeredGameId = j.RegisteredGameId,
            error = j.Error
        };
    }

    // =========================================================================
    // 5. END-TO-END AUTOMATED INSTALL PIPELINE + SHORTCUT CREATOR (.LNK + STEAM VDF)
    // =========================================================================
    private static bool IsExtractableArchive(string path)
    {
        string lower = path.ToLowerInvariant();
        if (SecondaryRarPartRx().IsMatch(lower)) return false; // only trigger on part01 / part1
        if (Secondary7zPartRx().IsMatch(lower)) return false;
        return lower.EndsWith(".7z") || lower.EndsWith(".zip") || lower.EndsWith(".rar") || lower.EndsWith(".7z.001");
    }

    public async Task<object> TriggerManualArchiveAutoInstallAsync(string archiveOrFolderPath, string? customTitle = null)
    {
        if (string.IsNullOrWhiteSpace(archiveOrFolderPath) || (!File.Exists(archiveOrFolderPath) && !Directory.Exists(archiveOrFolderPath)))
            return new { ok = false, message = $"Path not found: {archiveOrFolderPath}" };

        string title = !string.IsNullOrWhiteSpace(customTitle)
            ? customTitle.Trim()
            : CleanArchiveGameTitle(Path.GetFileNameWithoutExtension(archiveOrFolderPath));

        var job = new HydraManagedDownloadJob
        {
            Kind = "extract-install",
            GameTitle = title,
            FileName = Path.GetFileName(archiveOrFolderPath),
            SourceLabel = "Hydra Auto-Installer",
            TargetPath = archiveOrFolderPath,
            Status = "Extracting",
            AutoInstall = true
        };
        _jobs[job.Id] = job;
        await RunAutomatedExtractAndInstallPipelineAsync(job, archiveOrFolderPath);
        return new
        {
            ok = job.Status != "Error",
            job = SerializeJob(job),
            message = job.Status == "ReadyToInstallSetup"
                ? $"Extracted repack installer for '{title}': click Setup.exe when ready ({job.DetectedExePath})."
                : $"Auto-installed '{title}' into your Games Library ({job.DetectedExePath})!"
        };
    }

    public static string Get7ZipPath() => Find7ZipExecutable();

    public bool AttachInPlaceUpgradeCallback(string jobId, Func<HydraManagedDownloadJob, string, Task> handler)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !_jobs.TryGetValue(jobId, out var job)) return false;
        job.CustomInPlaceUpgradeHandler = handler;
        return true;
    }

    public async Task<List<(string AppName, string Title, string OldVersion, string NewVersion)>> CheckLegendaryUpdatesListAsync()
    {
        var updates = new List<(string AppName, string Title, string OldVersion, string NewVersion)>();
        string exe = FindLegendaryExecutable();
        if (string.IsNullOrEmpty(exe)) return updates;
        string userJson = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".config\legendary\user.json");
        if (!File.Exists(userJson)) return updates;

        try
        {
            var (code, stdout, _) = await RunCliCaptureAsync(exe, "list-installed --check-updates --json", 25);
            if (code == 0 && !string.IsNullOrWhiteSpace(stdout) && JsonNode.Parse(stdout) is JsonArray arr)
            {
                foreach (var g in arr.OfType<JsonObject>())
                {
                    string appName = g["app_name"]?.ToString() ?? "";
                    string title = g["title"]?.ToString() ?? appName;
                    string curVer = g["version"]?.ToString() ?? "";
                    bool hasUpd = g["has_update"]?.GetValue<bool>() ?? false;
                    string newVer = g["new_version"]?.ToString() ?? "";
                    if (hasUpd || (!string.IsNullOrEmpty(newVer) && !string.Equals(curVer, newVer, StringComparison.OrdinalIgnoreCase)))
                        updates.Add((appName, title, curVer, string.IsNullOrEmpty(newVer) ? "Latest" : newVer));
                }
            }
        }
        catch { }
        return updates;
    }

    public object EnqueueLegendaryUpdate(string appName, string title)
    {
        string exe = FindLegendaryExecutable();
        if (string.IsNullOrEmpty(exe))
            return new { ok = false, message = "legendary.exe not found." };
        if (string.IsNullOrWhiteSpace(appName))
            return new { ok = false, message = "Epic appName is required." };

        var cts = new CancellationTokenSource();
        var job = new HydraManagedDownloadJob
        {
            Kind = "legendary",
            SourceUrl = $"legendary://update/{appName}",
            GameTitle = string.IsNullOrWhiteSpace(title) ? appName : title,
            FileName = $"Update: {(string.IsNullOrWhiteSpace(title) ? appName : title)}",
            SourceLabel = "Legendary (Headless Epic Update)",
            Status = "Downloading",
            Cts = cts
        };
        _jobs[job.Id] = job;

        _ = Task.Run(() => RunLegendaryWorkerAsync(job, exe, $"update \"{appName}\" -y", cts.Token));

        _runner.Log("Legendary", $"Queued headless Epic update for '{title}' ({appName})!");
        return new { ok = true, job = SerializeJob(job), message = $"Queued headless Epic update for '{title}'!" };
    }

    private async Task RunLegendaryWorkerAsync(HydraManagedDownloadJob job, string exe, string arguments, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            string? line;
            while ((line = await p.StandardError.ReadLineAsync()) != null)
            {
                if (ct.IsCancellationRequested) { try { p.Kill(true); } catch { } break; }
                var pm = LegendaryProgressRx().Match(line);
                if (pm.Success && double.TryParse(pm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out double pct))
                {
                    job.TotalBytes = 10000;
                    job.DownloadedBytes = (long)(pct * 100);
                }
                var sm = LegendarySpeedRx().Match(line);
                if (sm.Success && double.TryParse(sm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out double mib))
                    job.SpeedBps = mib * 1024 * 1024;
            }
            await p.WaitForExitAsync();
            job.SpeedBps = 0;
            if (ct.IsCancellationRequested)
            {
                if (job.Status != "Paused") job.Status = "Cancelled";
            }
            else
            {
                job.Status = p.ExitCode == 0 ? "Completed" : "Error";
                job.CompletedUtc = DateTime.UtcNow;
                if (p.ExitCode != 0) job.Error = $"Legendary exited with code {p.ExitCode}.";
                else _playniteParity?.InvalidateAllGameCaches();
            }
        }
        catch (Exception ex)
        {
            job.SpeedBps = 0;
            job.Status = "Error";
            job.Error = ex.Message;
        }
    }

    private static readonly string[] CommonArchivePasswordRing =
    {
        "",
        "online-fix.me",
        "cs.rin.ru",
        "steamrip.com",
        "ankergames.net",
        "rexagames.com",
        "gog-games.to",
        "freetp.org",
        "123"
    };

    public static (bool AllPresent, string MissingNote) VerifyMultiPartArchiveCompleteness(string firstPartPath)
    {
        if (string.IsNullOrWhiteSpace(firstPartPath) || !File.Exists(firstPartPath))
            return (false, "Archive file does not exist.");

        string dir = Path.GetDirectoryName(firstPartPath) ?? "";
        string file = Path.GetFileName(firstPartPath);

        // If any sibling .uccpart is still actively downloading in the same folder for the same stem, wait!
        var mRar = FirstRarPartRx().Match(file);
        if (mRar.Success)
        {
            string stem = mRar.Groups[1].Value;
            int width = mRar.Groups[2].Value.Length;
            var activeParts = Directory.GetFiles(dir, $"{stem}.part*.rar.uccpart");
            if (activeParts.Length > 0)
                return (false, $"Multi-part download still in progress ({Path.GetFileName(activeParts[0])}). Extraction will run when all parts finish.");

            var existingParts = Directory.GetFiles(dir, $"{stem}.part*.rar")
                .Select(Path.GetFileName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Check contiguous numbering up to highest part number found on disk
            int maxPart = 1;
            foreach (var p in existingParts)
            {
                if (p == null) continue;
                var pm = AnyRarPartNumberRx().Match(p);
                if (pm.Success && int.TryParse(pm.Groups[1].Value, out int n) && n > maxPart) maxPart = n;
            }
            for (int i = 1; i <= maxPart; i++)
            {
                string expected = $"{stem}.part{i.ToString().PadLeft(width, '0')}.rar";
                if (!existingParts.Contains(expected))
                    return (false, $"Missing multi-part volume '{expected}' in {dir}. Download all parts before extracting.");
            }
        }

        var m7z = First7zPartRx().Match(file);
        if (m7z.Success)
        {
            string stem = m7z.Groups[1].Value;
            int width = m7z.Groups[2].Value.Length;
            var activeParts = Directory.GetFiles(dir, $"{stem}.*.uccpart");
            if (activeParts.Length > 0)
                return (false, $"Multi-part .7z download still in progress ({Path.GetFileName(activeParts[0])}).");

            var existingParts = Directory.GetFiles(dir, $"{stem}.*")
                .Select(Path.GetFileName)
                .Where(n => n != null && TrailingDotDigitsRx().IsMatch(n))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            int maxPart = 1;
            foreach (var p in existingParts)
            {
                if (p == null) continue;
                var pm = TrailingZeroPaddedDigitsRx().Match(p);
                if (pm.Success && int.TryParse(pm.Groups[1].Value, out int n) && n > maxPart) maxPart = n;
            }
            for (int i = 1; i <= maxPart; i++)
            {
                string expected = $"{stem}.{i.ToString().PadLeft(width, '0')}";
                if (!existingParts.Contains(expected))
                    return (false, $"Missing multi-part volume '{expected}' in {dir}.");
            }
        }

        return (true, "");
    }

    private async Task<(int ExitCode, string CombinedOutput)> Run7ZipExtractWithLiveProgressAsync(
        string sevenZipExe,
        string archivePath,
        string installFolder,
        string password,
        HydraManagedDownloadJob? job)
    {
        var psi = new ProcessStartInfo
        {
            FileName = sevenZipExe,
            WorkingDirectory = installFolder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("x");
        psi.ArgumentList.Add(archivePath);
        psi.ArgumentList.Add($"-o{installFolder}");
        psi.ArgumentList.Add($"-p{password}");
        psi.ArgumentList.Add("-bsp1");
        psi.ArgumentList.Add("-bso1");
        psi.ArgumentList.Add("-y");

        using var proc = new Process { StartInfo = psi };
        proc.Start();
        try
        {
            UniversalPlatformResolver.DisableProcessEcoQosAndBoost(
                proc,
                boostAboveNormal: !NativeAutomationWatchersService.IsAnyGameActiveStatic);
        }
        catch { }

        if (job != null) job.ProgressPct = 0;

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var linkedCts = job?.Cts != null
            ? CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, job.Cts.Token)
            : CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
        var ct = linkedCts.Token;

        var outSb = new StringBuilder();
        var readOutTask = Task.Run(async () =>
        {
            char[] buf = new char[512];
            string rollingTail = "";
            while (!ct.IsCancellationRequested)
            {
                int n = await proc.StandardOutput.ReadAsync(buf.AsMemory(), ct);
                if (n <= 0) break;
                string chunk = new string(buf, 0, n);
                if (outSb.Length < 65_536)
                    outSb.Append(chunk);

                string window = rollingTail + chunk;
                var matches = SevenZipLiveProgressRx().Matches(window);
                if (matches.Count > 0 && job != null)
                {
                    var last = matches[^1];
                    if (int.TryParse(last.Groups[1].Value, out int pctVal))
                        job.ProgressPct = Math.Clamp(pctVal, 0, 100);
                }
                rollingTail = window.Length > 24 ? window[^24..] : window;
            }
        }, ct);

        var readErrTask = proc.StandardError.ReadToEndAsync(ct);

        try
        {
            await proc.WaitForExitAsync(ct);
            try { await Task.WhenAll(readOutTask, readErrTask); } catch { }
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (-1, "Archive extraction cancelled or timed out.");
        }

        string errText = "";
        try { if (readErrTask.IsCompletedSuccessfully) errText = readErrTask.Result; } catch { }
        if (proc.ExitCode == 0 && job != null)
            job.ProgressPct = 100;

        string combined = string.IsNullOrWhiteSpace(errText)
            ? outSb.ToString().Trim()
            : (outSb.ToString().Trim() + "\n" + errText.Trim()).Trim();
        return (proc.ExitCode, combined);
    }

    public async Task<object> VerifyArchiveWith7ZipAsync(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return new { ok = false, valid = false, message = $"Archive not found: {archivePath}" };

        string sevenZip = Find7ZipExecutable();
        if (string.IsNullOrEmpty(sevenZip))
            return new { ok = false, valid = false, message = "7z.exe not found on this PC." };

        var res = await _runner.RunProcessAsync(
            sevenZip,
            new[] { "t", archivePath, "-p", "-y" },
            timeoutMs: 15 * 60 * 1000,
            workingDir: Path.GetDirectoryName(archivePath),
            logActivity: false);

        string combined = res.Combined ?? "";
        bool encrypted = SevenZipEncryptedErrorRx().IsMatch(combined);
        return new
        {
            ok = res.ExitCode == 0,
            valid = res.ExitCode == 0,
            archivePath,
            exitCode = res.ExitCode,
            passwordRequired = encrypted,
            output = ProcessRunner.SanitizeSingleLine(combined, 280),
            message = res.ExitCode == 0
                ? $"7-Zip integrity check passed for '{Path.GetFileName(archivePath)}'!"
                : (encrypted
                    ? $"Archive '{Path.GetFileName(archivePath)}' is password-encrypted."
                    : $"7-Zip integrity test failed (code {res.ExitCode}): {ProcessRunner.SanitizeSingleLine(combined, 200)}")
        };
    }

    public async Task<object> CreateLzma2BackupArchiveAsync(string sourceDir, string target7zPath)
    {
        if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
            return new { ok = false, message = $"Source directory not found: {sourceDir}" };
        if (string.IsNullOrWhiteSpace(target7zPath))
            return new { ok = false, message = "Target .7z archive path is required." };

        string sevenZip = Find7ZipExecutable();
        if (string.IsNullOrEmpty(sevenZip))
            return new { ok = false, message = "7z.exe not found on this PC." };

        string fullTarget = Path.GetFullPath(target7zPath.Trim().Trim('"'));
        string? parentDir = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrWhiteSpace(parentDir))
            Directory.CreateDirectory(parentDir);

        string wildcardSource = Path.Combine(sourceDir.TrimEnd('\\', '/'), "*");
        var res = await _runner.RunProcessAsync(
            sevenZip,
            new[] { "a", "-t7z", "-mx=5", "-mmt=on", fullTarget, wildcardSource, "-y" },
            timeoutMs: 20 * 60 * 1000,
            workingDir: sourceDir,
            logActivity: true,
            logTitle: $"7-Zip LZMA2 Backup -> {Path.GetFileName(fullTarget)}");

        bool created = res.ExitCode == 0 && File.Exists(fullTarget);
        long sizeBytes = created ? new FileInfo(fullTarget).Length : 0;
        return new
        {
            ok = created,
            sourceDir,
            target7zPath = fullTarget,
            sizeBytes,
            sizeMb = Math.Round(sizeBytes / (1024.0 * 1024.0), 2),
            exitCode = res.ExitCode,
            message = created
                ? $"Created multithreaded LZMA2 .7z archive '{Path.GetFileName(fullTarget)}' ({Math.Round(sizeBytes / (1024.0 * 1024.0), 2)} MB)!"
                : $"7-Zip LZMA2 compression failed (code {res.ExitCode}): {ProcessRunner.SanitizeSingleLine(res.Combined, 220)}"
        };
    }

    public async Task<object> ComputeFast7zHashAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
            return new { ok = false, message = $"Target file or directory not found: {path}" };

        string sevenZip = Find7ZipExecutable();
        if (string.IsNullOrEmpty(sevenZip))
        {
            if (File.Exists(path))
            {
                await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                string fallbackHash = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
                return new { ok = true, path, sha256 = fallbackHash, engine = "dotnet-sha256-fallback", message = $"SHA-256: {fallbackHash}" };
            }
            return new { ok = false, message = "7z.exe not found for directory hashing." };
        }

        var res = await _runner.RunProcessAsync(
            sevenZip,
            new[] { "h", "-scrcSHA256", path },
            timeoutMs: 10 * 60 * 1000,
            workingDir: File.Exists(path) ? Path.GetDirectoryName(path) : path,
            logActivity: false);

        string combined = res.Combined ?? "";
        string sha256 = "";
        var dataMatch = Regex.Match(combined, @"SHA256\s+for\s+data:\s*([A-Fa-f0-9]{64})", RegexOptions.IgnoreCase);
        if (dataMatch.Success)
        {
            sha256 = dataMatch.Groups[1].Value.ToLowerInvariant();
        }
        else
        {
            var anyHex = Regex.Match(combined, @"\b([A-Fa-f0-9]{64})\b");
            if (anyHex.Success) sha256 = anyHex.Groups[1].Value.ToLowerInvariant();
        }

        bool ok = res.ExitCode == 0 && !string.IsNullOrEmpty(sha256);
        return new
        {
            ok,
            path,
            sha256,
            engine = "7z-scrcSHA256",
            exitCode = res.ExitCode,
            message = ok
                ? $"Computed fast 7-Zip SHA-256 for '{Path.GetFileName(path.TrimEnd('\\', '/'))}': {sha256}"
                : $"7-Zip SHA-256 hash failed: {ProcessRunner.SanitizeSingleLine(combined, 200)}"
        };
    }

    private async Task<(bool Ok, bool NeedsPassword, string ErrorMessage)> ExtractArchiveWithPasswordRingAsync(
        string sevenZipExe,
        string archivePath,
        string installFolder,
        string? explicitPassword,
        HydraManagedDownloadJob? job = null)
    {
        var partCheck = VerifyMultiPartArchiveCompleteness(archivePath);
        if (!partCheck.AllPresent)
            return (false, false, partCheck.MissingNote);

        // Fast 7z t pre-verify for compact single-file archives (<256 MB) when no explicit password was supplied yet
        if (string.IsNullOrWhiteSpace(explicitPassword))
        {
            try
            {
                long archiveLen = new FileInfo(archivePath).Length;
                if (archiveLen > 0 && archiveLen <= 256L * 1024 * 1024)
                {
                    var preTest = await _runner.RunProcessAsync(
                        sevenZipExe,
                        new[] { "t", archivePath, "-p", "-y" },
                        timeoutMs: 3 * 60 * 1000,
                        workingDir: Path.GetDirectoryName(archivePath),
                        logActivity: false);
                    if (preTest.ExitCode != 0 && !SevenZipEncryptedErrorRx().IsMatch(preTest.Combined ?? ""))
                    {
                        string preErr = string.IsNullOrWhiteSpace(preTest.Combined)
                            ? $"7-Zip pre-verify failed with code {preTest.ExitCode}."
                            : ProcessRunner.SanitizeSingleLine(preTest.Combined, 240);
                        return (false, false, preErr);
                    }
                }
            }
            catch { }
        }

        var ring = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitPassword)) ring.Add(explicitPassword.Trim());
        foreach (var p in CommonArchivePasswordRing)
            if (!ring.Contains(p, StringComparer.Ordinal)) ring.Add(p);

        string lastError = "";
        bool sawWrongPassword = false;

        foreach (var pwd in ring)
        {
            // Always supply -p{pwd} + -bsp1 -bso1 so 7z.exe streams live % to stdout and NEVER blocks on stdin!
            var (exitCode, combined) = await Run7ZipExtractWithLiveProgressAsync(
                sevenZipExe,
                archivePath,
                installFolder,
                pwd,
                job);

            if (exitCode == 0)
            {
                if (!string.IsNullOrEmpty(pwd))
                    _runner.Log("Archive Password Ring", $"Unlocked '{Path.GetFileName(archivePath)}' automatically using known community password.");
                return (true, false, "");
            }

            if (SevenZipEncryptedErrorRx().IsMatch(combined))
            {
                sawWrongPassword = true;
                lastError = "Archive is password-protected — enter the archive password to finish extraction.";
                // Clean partial 0-byte stub files before trying next password in ring
                try
                {
                    foreach (var zeroFile in Directory.EnumerateFiles(installFolder, "*", SearchOption.AllDirectories))
                    {
                        if (new FileInfo(zeroFile).Length == 0) File.Delete(zeroFile);
                    }
                }
                catch { }
                continue;
            }

            // Non-password extraction failure (corrupt archive, disk full, etc.) -> stop immediately
            lastError = string.IsNullOrWhiteSpace(combined)
                ? $"7-Zip exited with code {exitCode}."
                : ProcessRunner.SanitizeSingleLine(combined, 240);
            return (false, false, lastError);
        }

        return (false, sawWrongPassword, string.IsNullOrEmpty(lastError) ? "Archive extraction failed." : lastError);
    }

    public async Task<object> RetryArchiveWithPasswordAsync(string jobId, string password)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !_jobs.TryGetValue(jobId, out var job))
            return new { ok = false, message = $"Download job '{jobId}' not found." };
        if (string.IsNullOrWhiteSpace(password))
            return new { ok = false, message = "Password cannot be empty." };

        string targetArchive = !string.IsNullOrWhiteSpace(job.PendingArchivePath) && File.Exists(job.PendingArchivePath)
            ? job.PendingArchivePath
            : job.TargetPath;

        job.ArchivePassword = password.Trim();
        job.PasswordRequired = false;
        job.Error = "";
        job.Status = "Extracting";

        await RunAutomatedExtractAndInstallPipelineAsync(job, targetArchive);
        return new
        {
            ok = job.Status is "Completed" or "ReadyToInstallSetup",
            job = SerializeJob(job),
            message = job.PasswordRequired
                ? "Password was still rejected by 7-Zip — double-check the release page password."
                : (job.Status == "Error" ? job.Error : $"Unlocked & installed '{job.GameTitle}'!")
        };
    }

    private async Task RunAutomatedExtractAndInstallPipelineAsync(HydraManagedDownloadJob job, string archiveOrDirPath)
    {
        if (job.CustomInPlaceUpgradeHandler != null)
        {
            await job.CustomInPlaceUpgradeHandler(job, archiveOrDirPath);
            return;
        }
        try
        {
            string vaultRoot = !string.IsNullOrWhiteSpace(PcProfileManager.Current.PrimaryGameVault)
                ? PcProfileManager.Current.PrimaryGameVault
                : Path.Combine(ProcessRunner.GameToolsDir, "GamesVault");
            Directory.CreateDirectory(vaultRoot);

            string installFolder = archiveOrDirPath;

            if (File.Exists(archiveOrDirPath) && IsExtractableArchive(archiveOrDirPath))
            {
                job.Status = "Extracting";
                job.ProgressPct = 0;
                job.PendingArchivePath = archiveOrDirPath;
                string sevenZip = Find7ZipExecutable();
                if (string.IsNullOrEmpty(sevenZip))
                {
                    job.Status = "Error";
                    job.Error = "7z.exe not found for archive extraction (install 7-Zip in 1 click via Companion Setup).";
                    return;
                }

                string cleanDirName = SanitizeFileName(CleanArchiveGameTitle(job.GameTitle));
                if (string.IsNullOrWhiteSpace(cleanDirName)) cleanDirName = "ExtractedGame";
                installFolder = Path.Combine(vaultRoot, cleanDirName);
                Directory.CreateDirectory(installFolder);

                var exRes = await ExtractArchiveWithPasswordRingAsync(sevenZip, archiveOrDirPath, installFolder, job.ArchivePassword, job);
                if (!exRes.Ok)
                {
                    if (exRes.NeedsPassword)
                    {
                        job.Status = "PasswordRequired";
                        job.PasswordRequired = true;
                        job.Error = exRes.ErrorMessage;
                        LiveEventBus.Emit("error_warning", $"Archive Password Needed: {job.GameTitle}",
                            "Enter the archive password in Downloads & Queue to complete extraction.",
                            "warn", refreshTargets: new[] { "downloads" },
                            jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "Enter Password" },
                            source: "Archive Unpacker");
                        return;
                    }
                    job.Status = "Error";
                    job.Error = exRes.ErrorMessage;
                    return;
                }
            }
            else if (Directory.Exists(archiveOrDirPath))
            {
                // Check if downloaded torrent folder contains a nested archive that needs unpacking
                var nestedArchive = Directory.EnumerateFiles(archiveOrDirPath, "*.*", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(IsExtractableArchive);
                var anyExe = Directory.EnumerateFiles(archiveOrDirPath, "*.exe", SearchOption.AllDirectories).Any();
                if (nestedArchive != null && !anyExe)
                {
                    string sevenZip = Find7ZipExecutable();
                    if (!string.IsNullOrEmpty(sevenZip))
                    {
                        job.Status = "Extracting";
                        job.ProgressPct = 0;
                        job.PendingArchivePath = nestedArchive;
                        string cleanDirName = SanitizeFileName(CleanArchiveGameTitle(job.GameTitle));
                        installFolder = Path.Combine(vaultRoot, cleanDirName);
                        Directory.CreateDirectory(installFolder);
                        var exRes = await ExtractArchiveWithPasswordRingAsync(sevenZip, nestedArchive, installFolder, job.ArchivePassword, job);
                        if (!exRes.Ok)
                        {
                            if (exRes.NeedsPassword)
                            {
                                job.Status = "PasswordRequired";
                                job.PasswordRequired = true;
                                job.Error = exRes.ErrorMessage;
                                return;
                            }
                            job.Status = "Error";
                            job.Error = exRes.ErrorMessage;
                            return;
                        }
                    }
                }
            }

            // Windows Defender Post-Extraction Quarantine Detector
            var quarantined = WindowsDefenderQuarantineDetector.CheckRecentQuarantinesForFolder(installFolder, lookbackHours: 24);
            if (quarantined.Count > 0)
            {
                job.DefenderQuarantinedFiles = quarantined.Select(q => Path.GetFileName(q.QuarantinedPath)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string qNames = string.Join(", ", job.DefenderQuarantinedFiles);
                _runner.Log("Defender Guard", $"Windows Defender quarantined {qNames} inside '{installFolder}'!", isError: true);
                LiveEventBus.Emit("error_warning", $"Windows Defender Quarantined File: {job.GameTitle}",
                    $"Defender moved {qNames} to Protection History. Restore & allow the game folder if you trust this source.",
                    "warn", details: quarantined.Select(q => $"{q.ThreatName}: {q.QuarantinedPath}"),
                    refreshTargets: new[] { "downloads", "games" },
                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-doctor", SubTab = "doctor", Label = "Open Self-Doctor" },
                    source: "Defender Detector");
            }

            // Unwrap single nested subfolder if archive extracted GameName\GameName\Game.exe
            if (Directory.Exists(installFolder))
            {
                var topFiles = Directory.GetFiles(installFolder);
                var topDirs = Directory.GetDirectories(installFolder);
                if (topFiles.Length == 0 && topDirs.Length == 1)
                    installFolder = topDirs[0];
            }

            var (bestExe, isRepackSetup) = DetectPrimaryGameExecutable(installFolder);
            job.DetectedExePath = bestExe;

            if (string.IsNullOrEmpty(bestExe))
            {
                job.Status = "Completed";
                job.CompletedUtc = DateTime.UtcNow;
                string dom = LiveEventBus.InferDomainFromPath(installFolder);
                var targets = new List<string> { "downloads", "quickhub" };
                if (dom != "downloads") targets.Add(dom);
                LiveEventBus.Emit(
                    category: "download_finished",
                    title: $"Download Finished: {job.GameTitle}",
                    summary: $"Extracted & ready in {installFolder}",
                    severity: "success",
                    refreshTargets: targets,
                    jumpTarget: LiveEventBus.BuildJumpForDomain(dom),
                    source: "Auto-Extract",
                    soundSlot: "download_complete");
                return;
            }

            if (isRepackSetup)
            {
                job.Status = "ReadyToInstallSetup";
                job.CompletedUtc = DateTime.UtcNow;
                _runner.Log("Auto-Install", $"Repack setup detected for '{job.GameTitle}': {bestExe} (waiting for user approval to run installer).");
                LiveEventBus.Emit(
                    category: "download_finished",
                    title: $"Ready to Install: {job.GameTitle}",
                    summary: $"Setup detected ({Path.GetFileName(bestExe)}) — click to review & run installer.",
                    severity: "success",
                    details: new[] { $"Setup: {bestExe}", "Waiting for your approval before running installer" },
                    refreshTargets: new[] { "downloads", "games" },
                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "Run Installer" },
                    source: "Auto-Install",
                    soundSlot: "download_complete");
                return;
            }

            // Ready-to-play portable game -> run PE dependency preflight & auto-register in Installed Games Library!
            var depCheck = ScanGameDependencies(bestExe);
            try
            {
                var depEl = JsonSerializer.SerializeToElement(depCheck);
                if (depEl.TryGetProperty("recommendedRedistPackages", out var recArr) && recArr.ValueKind == JsonValueKind.Array)
                {
                    job.MissingRedistPackages = recArr.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s.Length > 0).ToList();
                    if (job.MissingRedistPackages.Count > 0)
                    {
                        _runner.Log("PE Runtime Doctor", $"'{job.GameTitle}' requires missing runtime(s): {string.Join(", ", job.MissingRedistPackages)} — auto-installing via official Microsoft HTTPS/WinGet...");
                        foreach (var pkgId in job.MissingRedistPackages)
                        {
                            try { await InstallCommonRedistPackageAsync(pkgId); } catch { }
                        }
                    }
                }
            }
            catch { }
            if (_playniteParity != null)
            {
                var payload = JsonSerializer.SerializeToElement(new
                {
                    name = CleanArchiveGameTitle(job.GameTitle),
                    launchKind = "exe",
                    targetPath = bestExe,
                    installDir = Path.GetDirectoryName(bestExe) ?? installFolder,
                    source = "Hydra Vault",
                    platform = "PC (Windows)"
                });
                var regRes = JsonSerializer.SerializeToElement(_playniteParity.AddOrUpdateCustomGame(payload));
                if (regRes.TryGetProperty("game", out var gEl) && gEl.TryGetProperty("Id", out var idEl))
                    job.RegisteredGameId = idEl.GetString() ?? "";
                else if (regRes.TryGetProperty("game", out var gEl2) && gEl2.TryGetProperty("id", out var idEl2))
                    job.RegisteredGameId = idEl2.GetString() ?? "";
            }

            bool makeDesktopShortcut;
            bool autoOpt;
            lock (_lock)
            {
                makeDesktopShortcut = _sourcesCfg.AutoCreateDesktopShortcut;
                autoOpt = _sourcesCfg.AutoOptimizeOnInstall;
            }
            if (autoOpt && _onGameAutoInstalled != null)
            {
                try
                {
                    _onGameAutoInstalled(CleanArchiveGameTitle(job.GameTitle), Path.GetDirectoryName(bestExe) ?? installFolder, bestExe);
                    _runner.Log("Auto-Install", $"Auto-optimized '{job.GameTitle}' for this PC's GPU/display (dGPU pin, DPI/LAA, Unity gfx-jobs).");
                }
                catch { }
            }
            if (makeDesktopShortcut)
                CreateGameShortcuts(CleanArchiveGameTitle(job.GameTitle), bestExe, desktop: true, startMenu: false, steamNonSteam: false);

            job.Status = "Completed";
            job.CompletedUtc = DateTime.UtcNow;
            _runner.Log("Auto-Install", $"Registered '{job.GameTitle}' ({bestExe}) in Installed Games Library!");
            LiveEventBus.Emit(
                category: "download_finished",
                title: $"Installed & Ready: {CleanArchiveGameTitle(job.GameTitle)}",
                summary: "Extracted, registered in Games Library, and auto-optimized for your PC!",
                severity: "success",
                details: new[] { $"Executable: {bestExe}", "Auto-refreshed Games Library & Quick Continue" },
                refreshTargets: new[] { "downloads", "games", "quickhub" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-games", Modal = string.IsNullOrEmpty(job.RegisteredGameId) ? "" : "game", ItemId = job.RegisteredGameId, Label = "Open Game" },
                source: "Auto-Install",
                soundSlot: "download_complete");
        }
        catch (Exception ex)
        {
            job.Status = "Error";
            job.Error = ex.Message;
            _runner.Log("Auto-Install", $"Pipeline failed for '{job.GameTitle}': {ex.Message}", isError: true);
        }
    }

    public static (string ExePath, bool IsRepackSetup) DetectPrimaryGameExecutable(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return ("", false);

        var allExes = Directory.EnumerateFiles(folder, "*.exe", SearchOption.AllDirectories)
            .Where(f => !f[folder.Length..].Contains(".ucc-update-", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (allExes.Count == 0) return ("", false);

        // Check for FitGirl / DODI / GOG repack installer signature (setup.exe alongside .bin/.doi)
        var setupExe = allExes.FirstOrDefault(f => Path.GetFileName(f).Equals("setup.exe", StringComparison.OrdinalIgnoreCase));
        bool hasRepackBins = Directory.EnumerateFiles(folder, "*.bin", SearchOption.TopDirectoryOnly).Any()
                          || Directory.EnumerateFiles(folder, "*.doi", SearchOption.TopDirectoryOnly).Any();
        var nonHelperExes = allExes.Where(f => !IsHelperOrRedistExe(f)).ToList();

        if (setupExe != null && (hasRepackBins || nonHelperExes.Count == 0))
            return (setupExe, true);

        if (nonHelperExes.Count == 0)
        {
            var installer = allExes.FirstOrDefault(f =>
                Path.GetFileName(f).StartsWith("setup_", StringComparison.OrdinalIgnoreCase));
            return installer is null ? ("", false) : (installer, true);
        }

        // Match a client only when its companion tool is in the same directory.
        // Never let a nested tool in a backup folder override a working installation.
        var candidates = new HashSet<string>(allExes, StringComparer.OrdinalIgnoreCase);
        var clients = nonHelperExes.Where(f =>
        {
            var relative = Path.GetRelativePath(folder, f);
            if (relative.Split('\\', '/').SkipLast(1).Any(seg => seg.StartsWith('_'))) return false;
            string? companion = Path.GetFileName(f).ToLowerInvariant() switch
            {
                "cs2.exe" => "vconsole2.exe",
                "hl.exe" => "hlds.exe",
                "lotrbfme.exe" => "worldbuilder.exe",
                "rdr.exe" => "PlayRDR.exe",
                _ => null
            };
            return companion != null && candidates.Contains(Path.Combine(Path.GetDirectoryName(f)!, companion));
        }).Take(2).ToList();
        if (clients.Count == 1)
        {
            // The installed client may have lost its tool while a deeper backup retained it.
            // Resolve same-name clients by depth first. Leave ties to the normal ranking.
            var nearest=nonHelperExes.Where(f=>Path.GetFileName(f).Equals(Path.GetFileName(clients[0]),StringComparison.OrdinalIgnoreCase))
                .Select(f=>(File:f,Dirs:Path.GetRelativePath(folder,f).Split('\\','/').SkipLast(1).ToArray()))
                .Where(x=>!x.Dirs.Any(d=>d.StartsWith('_') || d.Equals("backup",StringComparison.OrdinalIgnoreCase) ||
                    d.Equals("backups",StringComparison.OrdinalIgnoreCase)))
                .OrderBy(x=>x.Dirs.Length).Take(2).ToList();
            if (nearest.Count==1 || nearest.Count==2 && nearest[0].Dirs.Length<nearest[1].Dirs.Length)
                return (nearest[0].File,false);
        }

        string folderLeaf = Path.GetFileName(folder.TrimEnd('\\', '/')) ?? "";
        // Convert Roman numerals II/III/IV -> 2/3/4 for stem matching (e.g. "Hades II" -> "hades2")
        string folderRomanNorm = RomanFourRx().Replace(folderLeaf, "4");
        folderRomanNorm = RomanThreeRx().Replace(folderRomanNorm, "3");
        folderRomanNorm = RomanTwoRx().Replace(folderRomanNorm, "2");
        string folderNorm = NonLowerAlnumRunRx().Replace(folderRomanNorm.ToLowerInvariant(), "");
        string folderInitials = string.Concat(
            AsciiAlnumWordRx().Matches(folderRomanNorm)
                .Select(m => char.IsDigit(m.Value[0]) ? m.Value : m.Value[..1].ToLowerInvariant()));

        // Prefer Shipping binaries (Unreal Engine), folder-matching game stems, or largest main executable near top directory;
        // penalize _backup/_crack folders, SDK tools, config helpers, and *Trial/*Demo/*Server/*Editor binaries.
        var ranked = nonHelperExes
            .Select(f =>
            {
                long sz = 0;
                try { sz = new FileInfo(f).Length; } catch { }
                string rel = f[folder.Length..].TrimStart('\\', '/');
                int depth = rel.Count(c => c == '\\' || c == '/');
                bool inUnderscoreBackupDir = rel.Split('\\', '/').SkipLast(1).Any(seg => seg.StartsWith("_", StringComparison.Ordinal)
                    || seg.Equals("backup",StringComparison.OrdinalIgnoreCase) || seg.Equals("backups",StringComparison.OrdinalIgnoreCase));
                string stem = Path.GetFileNameWithoutExtension(f);
                string stemNorm = NonLowerAlnumRunRx().Replace(stem.ToLowerInvariant(), "");

                bool isShipping = f.Contains("-Win64-Shipping.exe", StringComparison.OrdinalIgnoreCase)
                               || f.Contains("-WinGDK-Shipping.exe", StringComparison.OrdinalIgnoreCase)
                               || (stem.StartsWith("fs2_open_", StringComparison.OrdinalIgnoreCase) && !stem.Contains("FASTDBG", StringComparison.OrdinalIgnoreCase));
                bool isGenericEngineRunner = stem.Equals("lithtech", StringComparison.OrdinalIgnoreCase);
                bool isTrialOrSecondary = TrialOrSecondaryStemRx().IsMatch(stem);
                bool matchesFolderTitle = !isTrialOrSecondary && stemNorm.Length >= 3 && (
                    stemNorm == folderNorm
                    || (folderNorm.Length >= 5 && folderNorm.StartsWith(stemNorm, StringComparison.Ordinal))
                    || (stemNorm.Length >= 5 && stemNorm.StartsWith(folderNorm, StringComparison.Ordinal))
                    || (folderInitials.Length >= 3 && (stemNorm == folderInitials || stemNorm.StartsWith(folderInitials, StringComparison.Ordinal))));

                double score = (isShipping ? 500_000_000 : 0)
                             + (matchesFolderTitle ? 350_000_000 : 0)
                             + sz
                             - (depth * 8_000_000)
                             - (isGenericEngineRunner ? 120_000_000 : 0)
                             - (isTrialOrSecondary ? 400_000_000 : 0)
                             - (inUnderscoreBackupDir ? 1_500_000_000 : 0);
                return (Path: f, Score: score);
            })
            .OrderByDescending(x => x.Score)
            .First();

        return (PreferPairedClient(folder, ranked.Path), false);
    }

    // Both saved render hints and size-based folder scans can point to an auxiliary
    // program. Require a known layout and an existing client inside this installation.
    internal static string PreferPairedClient(string folder, string selected)
    {
        string? client = Path.GetFileName(selected).ToLowerInvariant() switch
        {
            "hoblauncher.exe" => "HOB.exe",
            "mod manager.exe" when selected.EndsWith(@"\SMF\Mod Manager\Mod Manager.exe", StringComparison.OrdinalIgnoreCase)
                => @"..\..\Retail\HITMAN3.exe",
            "language.exe" => @"GameData\sweaw.exe",
            "lotr the return of the king tm_ez.exe" when selected.EndsWith(@"\Support\LOTR The Return of the King tm_EZ.exe", StringComparison.OrdinalIgnoreCase)
                => @"..\ROTK.exe",
            _ => null
        };
        if (client == null) return selected;
        string candidate = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(selected)!, client));
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate)
            ? candidate : selected;
    }

    public static bool IsSecondaryOrHelperExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (IsHelperOrRedistExe(path)) return true;
        string leaf = Path.GetFileName(path);
        if (PartNumberExeRx().IsMatch(leaf)) return true;
        string stem = Path.GetFileNameWithoutExtension(path);
        return SecondaryOrCrashStemRx().IsMatch(stem);
    }

    private static bool IsHelperOrRedistExe(string path)
    {
        string name = Path.GetFileName(path);
        if (PartNumberExeRx().IsMatch(name)) return true;
        return HelperOrRedistExeRx().IsMatch(name);
    }

    /// <summary>
    /// Fast (&lt;0.1 ms) structural check verifying that an installed directory contains a genuine, playable game binary
    /// rather than an unextracted repack/ISO staging folder or a partial rescue stub missing UnityPlayer.dll / Unreal Shipping binaries.
    /// </summary>
    public static bool IsHealthyPlayableInstall(string? dir, string? exePath)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        try
        {
            if (File.Exists(Path.Combine(dir, ".off-stub-folder"))) return false;

            string resolvedExe = (exePath ?? "").Trim().Trim('"');
            if (!string.IsNullOrEmpty(resolvedExe) && !Path.IsPathRooted(resolvedExe))
                resolvedExe = Path.Combine(dir, resolvedExe);

            if (string.IsNullOrEmpty(resolvedExe) || !File.Exists(resolvedExe) || IsSecondaryOrHelperExecutable(resolvedExe))
            {
                var (detected, isRepackSetup) = DetectPrimaryGameExecutable(dir);
                if (isRepackSetup || string.IsNullOrEmpty(detected) || !File.Exists(detected) || IsSecondaryOrHelperExecutable(detected))
                    return false;
                resolvedExe = detected;
            }

            var fi = new FileInfo(resolvedExe);
            if (fi.Length < 4096) return false;

            string exeDir = Path.GetDirectoryName(resolvedExe) ?? dir;

            // 1. Unity 2017.2+ thin bootstrapper (< 2.5 MB) alongside *_Data folder REQUIRES UnityPlayer.dll next to the .exe
            if (fi.Length < 2_500_000
                && Directory.GetDirectories(exeDir, "*_Data", SearchOption.TopDirectoryOnly).Length > 0
                && !File.Exists(Path.Combine(exeDir, "UnityPlayer.dll")))
            {
                return false;
            }

            // 2. Unreal Engine 4/5 root bootstrapper (< 1.5 MB) alongside Engine\ folder REQUIRES a real Binaries\Win*\*.exe binary
            if (fi.Length < 1_500_000
                && Directory.Exists(Path.Combine(dir, "Engine"))
                && !resolvedExe.Contains("Binaries", StringComparison.OrdinalIgnoreCase))
            {
                bool hasWinBin = false;
                foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
                {
                    string leaf = Path.GetFileName(sub);
                    if (leaf.Equals("Engine", StringComparison.OrdinalIgnoreCase)) continue;
                    string win64 = Path.Combine(sub, "Binaries", "Win64");
                    string win32 = Path.Combine(sub, "Binaries", "Win32");
                    string winGdk = Path.Combine(sub, "Binaries", "WinGDK");
                    if ((Directory.Exists(win64) && Directory.EnumerateFiles(win64, "*.exe").Any())
                        || (Directory.Exists(win32) && Directory.EnumerateFiles(win32, "*.exe").Any())
                        || (Directory.Exists(winGdk) && Directory.EnumerateFiles(winGdk, "*.exe").Any()))
                    {
                        hasWinBin = true;
                        break;
                    }
                }
                if (!hasWinBin) return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string Find7ZipExecutable()
    {
        string hydra7z = Path.Combine(UniversalPlatformResolver.LocalAppDataDir, @"Programs\Hydra Neo\7z.exe");
        if (File.Exists(hydra7z)) return hydra7z;
        return UniversalPlatformResolver.ResolveToolExe("7z", PcProfileManager.Current.HydraSevenZipExe);
    }

    public object CreateGameShortcuts(string gameName, string exePath, bool desktop = true, bool startMenu = false, bool steamNonSteam = false, string? launchArgs = null)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return new { ok = false, message = $"Executable does not exist: {exePath}" };

        string cleanTitle = SanitizeFileName(string.IsNullOrWhiteSpace(gameName) ? Path.GetFileNameWithoutExtension(exePath) : gameName);
        string workDir = Path.GetDirectoryName(exePath) ?? "";
        var created = new List<string>();

        if (desktop || startMenu)
        {
            var targets = new List<string>();
            if (desktop) targets.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{cleanTitle}.lnk"));
            if (startMenu) targets.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), $"{cleanTitle}.lnk"));

            foreach (var lnk in targets)
            {
                if (TryCreateWindowsShellShortcut(lnk, exePath, workDir, launchArgs ?? ""))
                    created.Add(lnk);
            }
        }

        if (steamNonSteam)
        {
            if (TryAddNonSteamShortcutVdf(gameName, exePath, workDir, launchArgs ?? "", out string vdfPath))
                created.Add($"Steam Non-Steam ({vdfPath})");
        }

        return new
        {
            ok = created.Count > 0,
            created,
            message = created.Count > 0
                ? $"Created {created.Count} shortcut(s) for '{gameName}': {string.Join(" • ", created.Select(Path.GetFileName))}"
                : "No shortcuts were created."
        };
    }

    private static bool TryCreateWindowsShellShortcut(string lnkPath, string targetExe, string workingDir, string args)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return false;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(lnkPath);
            sc.TargetPath = targetExe;
            sc.WorkingDirectory = workingDir;
            if (!string.IsNullOrWhiteSpace(args)) sc.Arguments = args;
            sc.IconLocation = $"{targetExe},0";
            sc.Description = $"Launch via Ultimate Control Center";
            sc.Save();
            return File.Exists(lnkPath);
        }
        catch { return false; }
    }

    private static bool TryAddNonSteamShortcutVdf(string appName, string exePath, string startDir, string launchOptions, out string updatedVdfPath)
    {
        updatedVdfPath = "";
        try
        {
            string steamRoot = UniversalPlatformResolver.ResolveSteamRoot(PcProfileManager.Current.SteamRoot);
            string steamUserdata = Path.Combine(steamRoot, "userdata");
            if (!Directory.Exists(steamUserdata)) return false;
            var userDir = Directory.GetDirectories(steamUserdata)
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (userDir == null) return false;

            string cfgDir = Path.Combine(userDir, "config");
            Directory.CreateDirectory(cfgDir);
            string vdfPath = Path.Combine(cfgDir, "shortcuts.vdf");
            updatedVdfPath = vdfPath;

            byte[] existing = File.Exists(vdfPath) ? File.ReadAllBytes(vdfPath) : Array.Empty<byte>();
            // Skip duplicate if exePath already in shortcuts.vdf
            if (existing.Length > 0 && Encoding.UTF8.GetString(existing).Contains(exePath, StringComparison.OrdinalIgnoreCase))
                return true;

            using var ms = new MemoryStream();
            int nextIndex = 0;
            if (existing.Length > 13 && existing[^1] == 0x08 && existing[^2] == 0x08)
            {
                // Keep existing entries before final two 0x08 terminators
                ms.Write(existing, 0, existing.Length - 2);
                nextIndex = Math.Max(1, existing.Count(b => b == 0x00) / 10);
            }
            else
            {
                ms.WriteByte(0x00);
                WriteNullTermUtf8(ms, "shortcuts");
            }

            uint appId = ComputeSteamShortcutAppId(exePath, appName);
            ms.WriteByte(0x00);
            WriteNullTermUtf8(ms, nextIndex.ToString());

            WriteVdfInt32(ms, "appid", unchecked((int)appId));
            WriteVdfString(ms, "AppName", appName);
            WriteVdfString(ms, "Exe", $"\"{exePath}\"");
            WriteVdfString(ms, "StartDir", $"\"{startDir}\"");
            WriteVdfString(ms, "icon", exePath);
            WriteVdfString(ms, "ShortcutPath", "");
            WriteVdfString(ms, "LaunchOptions", launchOptions);
            WriteVdfInt32(ms, "IsHidden", 0);
            WriteVdfInt32(ms, "AllowDesktopConfig", 1);
            WriteVdfInt32(ms, "AllowOverlay", 1);
            WriteVdfInt32(ms, "OpenVR", 0);
            ms.WriteByte(0x00);
            WriteNullTermUtf8(ms, "tags");
            ms.WriteByte(0x08); // end tags

            ms.WriteByte(0x08); // end entry
            ms.WriteByte(0x08); // end shortcuts
            ms.WriteByte(0x08); // end root

            File.WriteAllBytes(vdfPath, ms.ToArray());
            return true;
        }
        catch { return false; }
    }

    private static void WriteNullTermUtf8(Stream s, string text)
    {
        byte[] b = Encoding.UTF8.GetBytes(text);
        s.Write(b, 0, b.Length);
        s.WriteByte(0x00);
    }

    private static void WriteVdfString(Stream s, string key, string val)
    {
        s.WriteByte(0x01);
        WriteNullTermUtf8(s, key);
        WriteNullTermUtf8(s, val);
    }

    private static void WriteVdfInt32(Stream s, string key, int val)
    {
        s.WriteByte(0x02);
        WriteNullTermUtf8(s, key);
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, val);
        s.Write(b);
    }

    private static uint ComputeSteamShortcutAppId(string exe, string name)
    {
        byte[] data = Encoding.UTF8.GetBytes($"\"{exe}\"{name}");
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
        }
        return (~crc | 0x80000000u);
    }

    private static string CleanArchiveGameTitle(string raw)
    {
        string s = ArchiveTrailingExtRx().Replace(raw ?? "", "");
        s = RepackVersionSuffixRx().Replace(s, "");
        return s.Replace('.', ' ').Replace('_', ' ').Trim();
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Trim().TrimEnd('.');
    }

    // =========================================================================
    // 6. 1-CLICK COMMONREDIST AUTO-INSTALLER & PE IMPORT DLL PREFLIGHT
    // =========================================================================
    private static readonly (string Id, string Name, string WingetId, string LocalInstallerName, string[] IndicatorDlls32, string[] IndicatorDlls64)[] CommonRedistPackages =
    {
        ("vcredist_x64", "Visual C++ 2015–2022 Redistributable (x64)", "Microsoft.VCRedist.2015+.x64", "VisualCppRedist_AIO_x86_x64.exe",
            Array.Empty<string>(), new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll" }),
        ("vcredist_x86", "Visual C++ 2015–2022 Redistributable (x86)", "Microsoft.VCRedist.2015+.x86", "VisualCppRedist_AIO_x86_x64.exe",
            new[] { "vcruntime140.dll", "msvcp140.dll" }, Array.Empty<string>()),
        ("directx_june2010", "DirectX End-User Runtime (D3DX9 / XInput / XAudio2)", "Microsoft.DirectX", "directx_Jun2010_redist.exe",
            new[] { "d3dx9_43.dll", "xinput1_3.dll", "x3daudio1_7.dll" }, new[] { "d3dx9_43.dll", "d3dcompiler_43.dll", "xinput1_3.dll", "x3daudio1_7.dll" }),
        ("openal", "OpenAL 3D Audio Runtime (openal32.dll)", "OpenAL.OpenAL", "oalinst.exe",
            new[] { "openal32.dll" }, new[] { "openal32.dll" }),
        ("xna40", "Microsoft XNA Framework Redistributable 4.0", "Microsoft.XNARedist", "xnafx40_redist.msi",
            Array.Empty<string>(), Array.Empty<string>()),
        ("dotnet_desktop8", ".NET Desktop Runtime 8 / 9", "Microsoft.DotNet.DesktopRuntime.8", "dotNetFx40_Full_setup.exe",
            Array.Empty<string>(), Array.Empty<string>())
    };

    public object GetCommonRedistStatus()
    {
        string sys64 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
        string hydraRedistDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"hydralauncher-native\CommonRedist");
        string uccRedistDir = Path.Combine(_ccDir, "CommonRedist");

        bool xnaInstalled = Directory.Exists(Path.Combine(UniversalPlatformResolver.WindowsDir, @"Microsoft.NET\assembly\GAC_32\Microsoft.Xna.Framework"));
        bool dotnetInstalled = Directory.Exists(Path.Combine(UniversalPlatformResolver.ProgramFilesDir, @"dotnet\shared\Microsoft.WindowsDesktop.App"));

        var items = CommonRedistPackages.Select(pkg =>
        {
            var missingDlls = new List<string>();
            foreach (var d in pkg.IndicatorDlls64)
                if (!File.Exists(Path.Combine(sys64, d))) missingDlls.Add($"System32\\{d}");
            foreach (var d in pkg.IndicatorDlls32)
                if (!string.IsNullOrEmpty(sys32) && !File.Exists(Path.Combine(sys32, d))) missingDlls.Add($"SysWOW64\\{d}");

            bool installed = pkg.Id == "xna40" ? xnaInstalled
                           : pkg.Id == "dotnet_desktop8" ? dotnetInstalled
                           : missingDlls.Count == 0;

            string localInstaller = new[] { Path.Combine(uccRedistDir, pkg.LocalInstallerName), Path.Combine(hydraRedistDir, pkg.LocalInstallerName) }
                .FirstOrDefault(File.Exists) ?? "";

            return new
            {
                id = pkg.Id,
                name = pkg.Name,
                installed,
                missingDlls,
                wingetId = pkg.WingetId,
                hasCachedInstaller = !string.IsNullOrEmpty(localInstaller),
                cachedInstallerPath = localInstaller
            };
        }).ToList();

        return new
        {
            ok = true,
            allHealthy = items.All(x => x.installed),
            installedCount = items.Count(x => x.installed),
            totalCount = items.Count,
            packages = items
        };
    }

    public async Task<object> InstallCommonRedistPackageAsync(string packageId)
    {
        var pkg = CommonRedistPackages.FirstOrDefault(p => p.Id.Equals(packageId, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(pkg.Id))
            return new { ok = false, message = $"Unknown redistributable '{packageId}'." };

        string hydraRedistDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"hydralauncher-native\CommonRedist");
        string uccRedistDir = Path.Combine(_ccDir, "CommonRedist");
        string local = new[] { Path.Combine(uccRedistDir, pkg.LocalInstallerName), Path.Combine(hydraRedistDir, pkg.LocalInstallerName) }
            .FirstOrDefault(File.Exists) ?? "";

        try
        {
            if (!string.IsNullOrEmpty(local) && pkg.LocalInstallerName.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            {
                using var p = Process.Start(new ProcessStartInfo("msiexec.exe", $"/i \"{local}\" /passive /norestart") { UseShellExecute = true });
                if (p != null) await p.WaitForExitAsync();
                return new { ok = true, status = GetCommonRedistStatus(), message = $"Installed {pkg.Name} from local cache!" };
            }
            if (!string.IsNullOrEmpty(local) && pkg.Id.StartsWith("vcredist"))
            {
                using var p = Process.Start(new ProcessStartInfo(local, "/y") { UseShellExecute = true });
                if (p != null) await p.WaitForExitAsync();
                return new { ok = true, status = GetCommonRedistStatus(), message = $"Installed {pkg.Name} AIO bundle!" };
            }

            // Official winget package install (with automatic winget-less direct Microsoft HTTPS fallback for stripped Gaming Windows ISOs!)
            bool wingetSucceeded = false;
            string? wgExe = PcProfileManager.FindOnLivePath("winget.exe")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
            if (!string.IsNullOrEmpty(wgExe) && File.Exists(wgExe))
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = wgExe,
                        Arguments = $"install --id {pkg.WingetId} -e --accept-package-agreements --accept-source-agreements --silent",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using var wp = Process.Start(psi);
                    if (wp != null)
                    {
                        await wp.WaitForExitAsync();
                        wingetSucceeded = wp.ExitCode == 0;
                    }
                }
                catch { }
            }

            if (!wingetSucceeded)
            {
                var directFallbacks = new Dictionary<string, (string Url, string FileName, string Args)>(StringComparer.OrdinalIgnoreCase)
                {
                    ["vcredist_x64"] = ("https://aka.ms/vs/17/release/vc_redist.x64.exe", "vc_redist.x64.exe", "/install /passive /norestart"),
                    ["vcredist_x86"] = ("https://aka.ms/vs/17/release/vc_redist.x86.exe", "vc_redist.x86.exe", "/install /passive /norestart"),
                    ["directx_june2010"] = ("https://download.microsoft.com/download/1/7/1/1718CCC4-6315-4D8E-9543-8E28A4E18C4C/dxwebsetup.exe", "dxwebsetup.exe", "/Q")
                };
                if (directFallbacks.TryGetValue(pkg.Id, out var fb))
                {
                    Directory.CreateDirectory(uccRedistDir);
                    string dlTarget = Path.Combine(uccRedistDir, fb.FileName);
                    if (!File.Exists(dlTarget) || new FileInfo(dlTarget).Length < 50_000)
                    {
                        byte[] bytes = await Http.GetByteArrayAsync(fb.Url);
                        await File.WriteAllBytesAsync(dlTarget, bytes);
                    }
                    using var dp = Process.Start(new ProcessStartInfo(dlTarget, fb.Args) { UseShellExecute = true });
                    if (dp != null) await dp.WaitForExitAsync();
                    return new
                    {
                        ok = true,
                        status = GetCommonRedistStatus(),
                        message = $"Installed official {pkg.Name} via direct Microsoft HTTPS fallback (no winget needed)!"
                    };
                }
            }

            return new
            {
                ok = wingetSucceeded,
                status = GetCommonRedistStatus(),
                message = wingetSucceeded
                    ? $"Completed official {pkg.Name} setup ({pkg.WingetId})."
                    : $"Could not auto-install {pkg.Name} (winget unavailable on this Windows build)."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Redistributable install failed: {ex.Message}" };
        }
    }

    public object ScanGameDependencies(string exeOrFolderPath)
    {
        string exePath = exeOrFolderPath;
        if (Directory.Exists(exeOrFolderPath))
            exePath = DetectPrimaryGameExecutable(exeOrFolderPath).ExePath;

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return new { ok = false, message = $"Executable not found: {exeOrFolderPath}" };

        try
        {
            var (is64Bit, importedDlls) = ReadPeImportedDlls(exePath);
            string gameDir = Path.GetDirectoryName(exePath) ?? "";
            string sysDir = is64Bit
                ? Environment.GetFolderPath(Environment.SpecialFolder.System)
                : Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            var missing = new List<string>();
            var resolved = new List<string>();
            var recommendedRedistIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var dll in importedDlls)
            {
                if (dll.StartsWith("api-ms-win-", StringComparison.OrdinalIgnoreCase) ||
                    dll.StartsWith("ext-ms-", StringComparison.OrdinalIgnoreCase))
                {
                    resolved.Add(dll);
                    continue;
                }

                bool found = File.Exists(Path.Combine(gameDir, dll))
                          || File.Exists(Path.Combine(sysDir, dll))
                          || File.Exists(Path.Combine(winDir, dll))
                          || File.Exists(Path.Combine(gameDir, "Microsoft.VC90.CRT", dll))
                          || File.Exists(Path.Combine(gameDir, "Microsoft.VC80.CRT", dll))
                          || IsWinSxSVcRuntimePresent(winDir, is64Bit, dll);
                if (found)
                {
                    resolved.Add(dll);
                }
                else
                {
                    missing.Add(dll);
                    string low = dll.ToLowerInvariant();
                    if (low.Contains("vcruntime") || low.Contains("msvcp") || low.Contains("msvcr") || low.Contains("concrt") || low.Contains("vcomp"))
                        recommendedRedistIds.Add(is64Bit ? "vcredist_x64" : "vcredist_x86");
                    else if (low.StartsWith("d3dx") || low.StartsWith("xinput") || low.StartsWith("x3daudio") || low.StartsWith("xapofx") || low.StartsWith("d3dcompiler"))
                        recommendedRedistIds.Add("directx_june2010");
                    else if (low.Contains("openal"))
                        recommendedRedistIds.Add("openal");
                }
            }

            return new
            {
                ok = true,
                exePath,
                architecture = is64Bit ? "x64 (PE32+)" : "x86 (PE32)",
                importedCount = importedDlls.Count,
                missingCount = missing.Count,
                healthy = missing.Count == 0,
                missingDlls = missing,
                importedDlls,
                recommendedRedistPackages = recommendedRedistIds.ToList(),
                message = missing.Count == 0
                    ? $"All {importedDlls.Count} PE DLL imports verified present ({(is64Bit ? "x64" : "x86")})!"
                    : $"Found {missing.Count} missing runtime DLL(s): {string.Join(", ", missing)}"
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"PE dependency scan failed: {ex.Message}" };
        }
    }

    private static bool IsWinSxSVcRuntimePresent(string winDir, bool is64Bit, string dll)
    {
        string low = dll.ToLowerInvariant();
        string? verToken = (low is "msvcr80.dll" or "msvcp80.dll" or "msvcm80.dll") ? "vc80.crt"
            : (low is "msvcr90.dll" or "msvcp90.dll" or "msvcm90.dll") ? "vc90.crt"
            : null;
        if (verToken == null) return false;
        try
        {
            string sxs = Path.Combine(winDir, "WinSxS");
            string archPrefix = is64Bit ? "amd64_microsoft." : "x86_microsoft.";
            foreach (var d in Directory.EnumerateDirectories(sxs, $"{archPrefix}{verToken}_*", SearchOption.TopDirectoryOnly))
            {
                if (File.Exists(Path.Combine(d, dll))) return true;
            }
        }
        catch { }
        return false;
    }

    private static (bool Is64Bit, List<string> ImportedDlls) ReadPeImportedDlls(string exePath)
    {
        var dlls = new List<string>();
        using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var br = new BinaryReader(fs);

        if (fs.Length < 256 || br.ReadUInt16() != 0x5A4D) return (true, dlls); // MZ
        fs.Seek(0x3C, SeekOrigin.Begin);
        int peOffset = br.ReadInt32();
        if (peOffset <= 0 || peOffset + 120 >= fs.Length) return (true, dlls);

        fs.Seek(peOffset, SeekOrigin.Begin);
        if (br.ReadUInt32() != 0x00004550) return (true, dlls); // PE\0\0

        ushort machine = br.ReadUInt16();
        ushort numSections = br.ReadUInt16();
        fs.Seek(12, SeekOrigin.Current); // TimeDateStamp, PtrToSymbolTable, NumSymbols
        ushort sizeOfOptHeader = br.ReadUInt16();
        fs.Seek(2, SeekOrigin.Current); // Characteristics

        long optHeaderStart = fs.Position;
        ushort magic = br.ReadUInt16();
        bool is64 = magic == 0x20B || machine == 0x8664;

        // Import Table DataDirectory[1] is at OptionalHeader + 104 (PE32) or + 120 (PE32+)
        long importDirPos = optHeaderStart + (is64 ? 120 : 104);
        fs.Seek(importDirPos, SeekOrigin.Begin);
        uint importRva = br.ReadUInt32();
        uint importSize = br.ReadUInt32();
        if (importRva == 0) return (is64, dlls);

        // Read section headers
        fs.Seek(optHeaderStart + sizeOfOptHeader, SeekOrigin.Begin);
        var sections = new List<(uint VirtualAddress, uint VirtualSize, uint RawPtr, uint RawSize)>(numSections);
        for (int i = 0; i < numSections; i++)
        {
            fs.Seek(8, SeekOrigin.Current); // Name
            uint vsize = br.ReadUInt32();
            uint vaddr = br.ReadUInt32();
            uint rsize = br.ReadUInt32();
            uint rptr = br.ReadUInt32();
            fs.Seek(16, SeekOrigin.Current);
            sections.Add((vaddr, Math.Max(vsize, rsize), rptr, rsize));
        }

        long RvaToOffset(uint rva)
        {
            foreach (var s in sections)
            {
                if (rva >= s.VirtualAddress && rva < s.VirtualAddress + s.VirtualSize)
                    return s.RawPtr + (rva - s.VirtualAddress);
            }
            return -1;
        }

        long descOffset = RvaToOffset(importRva);
        if (descOffset < 0 || descOffset + 20 >= fs.Length) return (is64, dlls);

        for (int idx = 0; idx < 256; idx++)
        {
            long pos = descOffset + idx * 20L;
            if (pos + 20 > fs.Length) break;
            fs.Seek(pos, SeekOrigin.Begin);
            uint origFirstThunk = br.ReadUInt32();
            br.ReadUInt32(); // TimeDateStamp
            br.ReadUInt32(); // ForwarderChain
            uint nameRva = br.ReadUInt32();
            uint firstThunk = br.ReadUInt32();
            if (origFirstThunk == 0 && nameRva == 0 && firstThunk == 0) break;

            long nameOff = RvaToOffset(nameRva);
            if (nameOff > 0 && nameOff < fs.Length)
            {
                fs.Seek(nameOff, SeekOrigin.Begin);
                var sb = new StringBuilder(64);
                int b;
                while (sb.Length < 128 && (b = fs.ReadByte()) > 0)
                    sb.Append((char)b);
                string dllName = sb.ToString().Trim();
                if (!string.IsNullOrEmpty(dllName) && !dlls.Contains(dllName, StringComparer.OrdinalIgnoreCase))
                    dlls.Add(dllName);
            }
        }
        return (is64, dlls);
    }

    // =========================================================================
    // 7. HEADLESS EPIC GAMES STORE CLIENT (LEGENDARY CLI INTEGRATION)
    // =========================================================================
    public static string FindLegendaryExecutable()
    {
        string resolvedFromParity = PlayniteParityService.ResolveLegendaryCliPath();
        if (!string.IsNullOrEmpty(resolvedFromParity) && File.Exists(resolvedFromParity))
            return resolvedFromParity;

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] candidates =
        {
            Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\tools\legendary.exe"),
            Path.Combine(progFiles, @"Heroic\resources\app.asar.unpacked\build\bin\win32\legendary.exe"),
            Path.Combine(progFiles, @"Heroic\resources\app.asar.unpacked\build\bin\x64\win32\legendary.exe"),
            Path.Combine(localAppData, @"Programs\heroic\resources\app.asar.unpacked\build\bin\win32\legendary.exe"),
            Path.Combine(localAppData, @"Programs\heroic\resources\app.asar.unpacked\build\bin\x64\win32\legendary.exe"),
            Path.Combine(localAppData, @"Heroic\resources\app.asar.unpacked\build\bin\win32\legendary.exe"),
            Path.Combine(localAppData, @"Heroic\resources\app.asar.unpacked\build\bin\x64\win32\legendary.exe"),
            Path.Combine(localAppData, @"Programs\Hydra Neo\legendary\legendary.exe"),
            Path.Combine(localAppData, @"legendary\legendary.exe")
        };
        return candidates.FirstOrDefault(File.Exists) ?? (PcProfileManager.FindOnLivePath("legendary.exe") ?? "");
    }

    private static string ResolveLegendaryConfigDir()
    {
        string homeCfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".config\legendary");
        if (File.Exists(Path.Combine(homeCfg, "user.json"))) return homeCfg;
        string heroicCfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"heroic\legendaryConfig\legendary");
        if (File.Exists(Path.Combine(heroicCfg, "user.json"))) return heroicCfg;
        return homeCfg;
    }

    public object GetLegendaryState()
    {
        string exe = FindLegendaryExecutable();
        string cfgDir = ResolveLegendaryConfigDir();
        string userJson = Path.Combine(cfgDir, "user.json");
        string installedJson = Path.Combine(cfgDir, "installed.json");

        bool signedIn = false;
        string displayName = "";
        int installedCount = 0;

        if (File.Exists(userJson))
        {
            try
            {
                var u = JsonNode.Parse(File.ReadAllText(userJson));
                displayName = u?["displayName"]?.ToString() ?? "";
                signedIn = !string.IsNullOrWhiteSpace(displayName) || u?["access_token"] != null;
            }
            catch { }
        }
        if (File.Exists(installedJson))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(installedJson)) is JsonObject obj)
                    installedCount = obj.Count;
            }
            catch { }
        }

        return new
        {
            ok = true,
            installed = !string.IsNullOrEmpty(exe),
            exePath = exe,
            signedIn,
            epicDisplayName = displayName,
            legendaryInstalledGames = installedCount,
            epicLoginUrl = "https://www.epicgames.com/id/api/redirect?clientId=34a02cf8f4414e29b15921876da36f9a&responseType=code"
        };
    }

    public async Task<object> InstallLegendaryCliAsync()
    {
        string existing = FindLegendaryExecutable();
        if (!string.IsNullOrEmpty(existing))
            return new { ok = true, state = GetLegendaryState(), message = $"Legendary CLI is already available at {existing}!" };

        try
        {
            string toolsDir = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\tools");
            Directory.CreateDirectory(toolsDir);
            string destExe = Path.Combine(toolsDir, "legendary.exe");

            string? relJson = await GitHubReleasesClient.GetJsonWithEtagAsync("https://api.github.com/repos/derrod/legendary/releases/latest");
            if (string.IsNullOrWhiteSpace(relJson))
                return new { ok = false, message = "Could not query official derrod/legendary GitHub release." };
            var root = JsonNode.Parse(relJson);
            string? dlUrl = null;
            if (root?["assets"] is JsonArray assets)
            {
                foreach (var a in assets.OfType<JsonObject>())
                {
                    string an = a["name"]?.ToString() ?? "";
                    if (an.Equals("legendary.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        dlUrl = a["browser_download_url"]?.ToString();
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(dlUrl))
                return new { ok = false, message = "Could not locate legendary.exe in official derrod/legendary GitHub release." };

            byte[] bytes = await Http.GetByteArrayAsync(dlUrl);
            await File.WriteAllBytesAsync(destExe, bytes);
            _runner.Log("Legendary CLI", $"Downloaded official derrod/legendary CLI ({Math.Round(bytes.Length / 1048576.0, 1)} MB) -> {destExe}");
            return new
            {
                ok = true,
                state = GetLegendaryState(),
                message = $"Installed official Legendary CLI ({Math.Round(bytes.Length / 1048576.0, 1)} MB) into {destExe}!"
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Legendary CLI install failed: {ex.Message}" };
        }
    }

    public async Task<object> AuthenticateLegendaryAsync(string authCodeOrJson)
    {
        string exe = FindLegendaryExecutable();
        if (string.IsNullOrEmpty(exe))
            return new { ok = false, message = "legendary.exe not found on this PC." };

        string code = (authCodeOrJson ?? "").Trim();
        if (code.StartsWith("{"))
        {
            try { code = JsonNode.Parse(code)?["authorizationCode"]?.ToString() ?? code; } catch { }
        }
        if (string.IsNullOrWhiteSpace(code))
            return new { ok = false, message = "Paste the authorizationCode from Epic's login redirect." };

        var (exitCode, stdout, stderr) = await RunCliCaptureAsync(exe, $"auth --code \"{code.Replace("\"", "")}\"", 25);
        var st = GetLegendaryState();
        return new
        {
            ok = exitCode == 0,
            state = st,
            output = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout,
            message = exitCode == 0 ? "Signed into Epic Games headlessly via Legendary!" : $"Legendary auth failed: {stderr}"
        };
    }

    public async Task<object> ListLegendaryGamesAsync()
    {
        string exe = FindLegendaryExecutable();
        if (string.IsNullOrEmpty(exe))
            return new { ok = true, installed = false, signedIn = false, count = 0, games = Array.Empty<object>(), message = "Legendary CLI is not installed on this PC." };

        string cfgDir = ResolveLegendaryConfigDir();
        string userJson = Path.Combine(cfgDir, "user.json");
        bool signedIn = false;
        if (File.Exists(userJson))
        {
            try
            {
                var u = JsonNode.Parse(File.ReadAllText(userJson));
                string dn = u?["displayName"]?.ToString() ?? "";
                signedIn = !string.IsNullOrWhiteSpace(dn) || u?["access_token"] != null;
            }
            catch { }
        }
        if (!signedIn)
        {
            return new
            {
                ok = true,
                installed = true,
                signedIn = false,
                count = 0,
                games = Array.Empty<object>(),
                message = "Legendary CLI is installed and ready — sign into your Epic account to browse owned games."
            };
        }
        if (!signedIn)
            return new { ok = true, installed = true, signedIn = false, count = 0, games = Array.Empty<object>(), message = "Sign into Epic Games in Legendary first to browse your Epic cloud library." };

        var (code, stdout, stderr) = await RunCliCaptureAsync(exe, "list --json", 30);
        if (code != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            string cleanErr = (stderr ?? "")
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .LastOrDefault(l => !l.StartsWith("File \"", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("Traceback", StringComparison.OrdinalIgnoreCase))
                ?? "Sign into Epic in Legendary first.";
            return new { ok = false, installed = true, signedIn, message = cleanErr, games = Array.Empty<object>() };
        }

        var list = new List<object>();
        try
        {
            if (JsonNode.Parse(stdout) is JsonArray arr)
            {
                foreach (var g in arr.OfType<JsonObject>())
                {
                    string appName = g["app_name"]?.ToString() ?? "";
                    string title = g["app_title"]?.ToString() ?? appName;
                    bool isDlc = g["is_dlc"]?.GetValue<bool>() ?? false;
                    if (isDlc || string.IsNullOrEmpty(appName)) continue;
                    list.Add(new
                    {
                        appName,
                        title,
                        version = g["app_version"]?.ToString() ?? ""
                    });
                }
            }
        }
        catch { }
        return new { ok = true, installed = true, signedIn, count = list.Count, games = list };
    }

    public object EnqueueLegendaryInstallOrLaunch(string appName, string title, string mode, string? installDir = null)
    {
        string exe = FindLegendaryExecutable();
        if (string.IsNullOrEmpty(exe))
            return new { ok = false, message = "legendary.exe not found." };
        if (string.IsNullOrWhiteSpace(appName))
            return new { ok = false, message = "Epic appName is required." };

        if (mode.Equals("launch", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"launch \"{appName}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            _runner.Log("Legendary", $"Launched Epic game '{title}' headlessly (0 MB EpicGamesLauncher)!");
            return new { ok = true, message = $"Launched '{title}' directly via Legendary (zero Epic Launcher bloat)!" };
        }

        string baseDir = !string.IsNullOrWhiteSpace(installDir) ? installDir : PcProfileManager.Current.PrimaryGameVault;
        Directory.CreateDirectory(baseDir);

        var cts = new CancellationTokenSource();
        var job = new HydraManagedDownloadJob
        {
            Kind = "legendary",
            SourceUrl = $"legendary://install/{appName}",
            GameTitle = string.IsNullOrWhiteSpace(title) ? appName : title,
            FileName = string.IsNullOrWhiteSpace(title) ? appName : title,
            SourceLabel = "Legendary (Headless Epic)",
            SaveDir = baseDir,
            TargetPath = baseDir,
            Status = "Downloading",
            Cts = cts
        };
        _jobs[job.Id] = job;

        _ = Task.Run(() => RunLegendaryWorkerAsync(job, exe, $"install \"{appName}\" --base-path \"{baseDir}\" -y", cts.Token));

        return new { ok = true, job = SerializeJob(job), message = $"Queued headless Epic install for '{title}' into {baseDir}!" };
    }

    public async Task<object> SyncLegendarySavesAsync(string appName)
    {
        appName = (appName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(appName))
            return new { ok = false, message = "Epic appName is required." };

        string exe = FindLegendaryExecutable();
        if (string.IsNullOrEmpty(exe))
            return new { ok = false, message = "legendary.exe not found on this PC." };

        string safeApp = appName.Replace("\"", "");
        var (exitCode, stdout, stderr) = await RunCliCaptureAsync(exe, $"sync-saves \"{safeApp}\" -y", 120);
        string combined = string.IsNullOrWhiteSpace(stdout) ? stderr : (string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}");
        _runner.Log("Legendary Cloud Saves", $"sync-saves {safeApp} -> exit {exitCode}", ProcessRunner.SanitizeSingleLine(combined, 240), exitCode != 0);
        return new
        {
            ok = exitCode == 0,
            appName = safeApp,
            exitCode,
            output = combined.Trim(),
            message = exitCode == 0
                ? $"Synced Epic Cloud Saves for '{safeApp}' via Legendary!"
                : $"Legendary sync-saves failed (code {exitCode}): {ProcessRunner.SanitizeSingleLine(combined, 220)}"
        };
    }

    public async Task<object> VerifyLegendaryInstallAsync(string appName)
    {
        appName = (appName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(appName))
            return new { ok = false, message = "Epic appName is required." };

        string exe = FindLegendaryExecutable();
        if (string.IsNullOrEmpty(exe))
            return new { ok = false, message = "legendary.exe not found on this PC." };

        string safeApp = appName.Replace("\"", "");
        var (exitCode, stdout, stderr) = await RunCliCaptureAsync(exe, $"verify \"{safeApp}\" -y", 600);
        string combined = string.IsNullOrWhiteSpace(stdout) ? stderr : (string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}");
        _runner.Log("Legendary Verify", $"verify {safeApp} -> exit {exitCode}", ProcessRunner.SanitizeSingleLine(combined, 240), exitCode != 0);
        return new
        {
            ok = exitCode == 0,
            appName = safeApp,
            exitCode,
            output = combined.Trim(),
            message = exitCode == 0
                ? $"Verified Epic game files for '{safeApp}' via Legendary!"
                : $"Legendary verify failed (code {exitCode}): {ProcessRunner.SanitizeSingleLine(combined, 220)}"
        };
    }

    public async Task<object> ImportLegendaryFolderAsync(string appName, string folderPath)
    {
        appName = (appName ?? "").Trim();
        folderPath = (folderPath ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(appName))
            return new { ok = false, message = "Epic appName is required." };
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return new { ok = false, message = $"Game folder does not exist: {folderPath}" };

        string exe = FindLegendaryExecutable();
        if (string.IsNullOrEmpty(exe))
            return new { ok = false, message = "legendary.exe not found on this PC." };

        string safeApp = appName.Replace("\"", "");
        var (exitCode, stdout, stderr) = await RunCliCaptureAsync(exe, $"import \"{safeApp}\" \"{folderPath}\"", 180);
        string combined = string.IsNullOrWhiteSpace(stdout) ? stderr : (string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}");
        if (exitCode == 0)
            _playniteParity?.InvalidateAllGameCaches();

        _runner.Log("Legendary Import", $"import {safeApp} from {folderPath} -> exit {exitCode}", ProcessRunner.SanitizeSingleLine(combined, 240), exitCode != 0);
        return new
        {
            ok = exitCode == 0,
            appName = safeApp,
            folderPath,
            exitCode,
            output = combined.Trim(),
            message = exitCode == 0
                ? $"Imported existing Epic game folder '{folderPath}' for '{safeApp}' into Legendary!"
                : $"Legendary import failed (code {exitCode}): {ProcessRunner.SanitizeSingleLine(combined, 220)}"
        };
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCliCaptureAsync(string fileName, string args, int timeoutSec)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
            var outTask = p.StandardOutput.ReadToEndAsync(cts.Token);
            var errTask = p.StandardError.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            return (p.ExitCode, await outTask, await errTask);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    // =========================================================================
    // 8. ACHIEVEMENT "SOUVENIRS" + IN-GAME SCREENSHOT GALLERY + RETROACHIEVEMENTS
    // =========================================================================
    public object CaptureGameScreenshot(string? gameId = null, string? gameName = null, string? steamAppId = null, TrophyToastEvent? souvenirEvent = null)
    {
        try
        {
            if (souvenirEvent != null)
            {
                lock (_lock)
                {
                    if (!_raCfg.AutoCaptureSouvenirs)
                        return new { ok = false, skipped = true, message = "Souvenir auto-capture is disabled." };
                }
            }

            // Auto-attribute to currently running game session if gameId/gameName omitted
            if (string.IsNullOrWhiteSpace(gameId) && _playniteParity != null)
            {
                try
                {
                    var sessEl = JsonSerializer.SerializeToElement(_playniteParity.GetPlaytimeAndSessions(null, 1));
                    if (sessEl.TryGetProperty("activeSessions", out var actArr) && actArr.ValueKind == JsonValueKind.Array && actArr.GetArrayLength() > 0)
                    {
                        var first = actArr[0];
                        gameId = first.TryGetProperty("GameId", out var g1) ? g1.GetString() : (first.TryGetProperty("gameId", out var g2) ? g2.GetString() : "");
                        gameName = first.TryGetProperty("GameName", out var n1) ? n1.GetString() : (first.TryGetProperty("gameName", out var n2) ? n2.GetString() : "");
                    }
                }
                catch { }
            }

            if (souvenirEvent != null && string.IsNullOrWhiteSpace(steamAppId))
                steamAppId = souvenirEvent.AppId;

            if (string.IsNullOrWhiteSpace(gameName))
                gameName = souvenirEvent != null ? souvenirEvent.Source.Split('•')[0].Trim() : "Desktop / In-Game Capture";
            if (string.IsNullOrWhiteSpace(gameId))
                gameId = !string.IsNullOrWhiteSpace(steamAppId) ? $"steam_{steamAppId}" : "global";

            Screen screen = Screen.PrimaryScreen ?? Screen.AllScreens.FirstOrDefault()!;
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero) screen = Screen.FromHandle(fg);
            }
            catch { }

            Rectangle bounds = screen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            string folderKey = SanitizeFileName(gameId);
            string outDir = Path.Combine(_screenshotsDir, folderKey);
            Directory.CreateDirectory(outDir);

            string prefix = souvenirEvent != null ? "souvenir" : "shot";
            string fileName = $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
            string fullPath = Path.Combine(outDir, fileName);

            using (var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
                }
                bmp.Save(fullPath, ImageFormat.Png);
            }

            var fi = new FileInfo(fullPath);
            var rec = new ScreenshotSouvenirRecord
            {
                GameId = gameId!,
                GameName = gameName!,
                SteamAppId = steamAppId ?? "",
                FilePath = fullPath,
                Width = bounds.Width,
                Height = bounds.Height,
                SizeBytes = fi.Length,
                IsSouvenir = souvenirEvent != null,
                AchievementApiName = souvenirEvent?.ApiName ?? "",
                AchievementTitle = souvenirEvent?.Title ?? "",
                AchievementDescription = souvenirEvent?.Description ?? "",
                AchievementIconUrl = souvenirEvent?.IconUrl ?? ""
            };

            lock (_lock)
            {
                _screenshots.Insert(0, rec);
                if (_screenshots.Count > 1000) _screenshots.RemoveRange(1000, _screenshots.Count - 1000);
                SaveJsonAtomic(_screenshotsIndexPath, _screenshots);
            }

            _runner.Log(rec.IsSouvenir ? "Souvenir" : "Screenshot",
                rec.IsSouvenir
                    ? $"Captured Achievement Souvenir for '{rec.AchievementTitle}' ({rec.GameName})"
                    : $"Captured {bounds.Width}x{bounds.Height} screenshot for '{rec.GameName}'");

            return new { ok = true, record = rec, message = $"Saved {(rec.IsSouvenir ? "Achievement Souvenir" : "Screenshot")} ({bounds.Width}×{bounds.Height})!" };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Screenshot capture failed: {ex.Message}" };
        }
    }

    public object GetScreenshotsAndSouvenirs(string? gameId = null, string? steamAppId = null, bool souvenirsOnly = false, int limit = 120)
    {
        lock (_lock)
        {
            IEnumerable<ScreenshotSouvenirRecord> q = _screenshots.Where(s => File.Exists(s.FilePath));
            if (souvenirsOnly) q = q.Where(s => s.IsSouvenir);
            if (!string.IsNullOrWhiteSpace(gameId) || !string.IsNullOrWhiteSpace(steamAppId))
            {
                q = q.Where(s =>
                    (!string.IsNullOrWhiteSpace(gameId) && s.GameId.Equals(gameId, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(steamAppId) && !string.IsNullOrWhiteSpace(s.SteamAppId) && s.SteamAppId.Equals(steamAppId, StringComparison.OrdinalIgnoreCase)));
            }
            var items = q.Take(Math.Clamp(limit, 1, 500)).ToList();
            return new
            {
                ok = true,
                autoCaptureSouvenirs = _raCfg.AutoCaptureSouvenirs,
                totalCount = _screenshots.Count,
                souvenirsCount = _screenshots.Count(x => x.IsSouvenir),
                items
            };
        }
    }

    public string? ResolveScreenshotFilePath(string id)
    {
        lock (_lock)
        {
            var r = _screenshots.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            return (r != null && File.Exists(r.FilePath)) ? r.FilePath : null;
        }
    }

    public object DeleteScreenshot(string id)
    {
        lock (_lock)
        {
            var r = _screenshots.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (r == null) return new { ok = false, message = "Screenshot not found." };
            if (File.Exists(r.FilePath)) File.Delete(r.FilePath);
            _screenshots.Remove(r);
            SaveJsonAtomic(_screenshotsIndexPath, _screenshots);
            return new { ok = true, message = "Deleted screenshot." };
        }
    }

    public object GetRetroAchievementsConfigState()
    {
        lock (_lock)
        {
            return new
            {
                ok = true,
                autoCaptureSouvenirs = _raCfg.AutoCaptureSouvenirs,
                username = _raCfg.Username,
                hasApiKey = !string.IsNullOrWhiteSpace(_raCfg.WebApiKey),
                apiKeyMask = MaskSecret(_raCfg.WebApiKey)
            };
        }
    }

    public object SaveRetroAchievementsConfig(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("autoCaptureSouvenirs", out var acs) && (acs.ValueKind == JsonValueKind.True || acs.ValueKind == JsonValueKind.False))
                _raCfg.AutoCaptureSouvenirs = acs.GetBoolean();
            if (body.TryGetProperty("username", out var u) && u.ValueKind == JsonValueKind.String)
                _raCfg.Username = u.GetString()?.Trim() ?? "";
            if (body.TryGetProperty("webApiKey", out var k) && k.ValueKind == JsonValueKind.String)
            {
                string val = k.GetString()?.Trim() ?? "";
                if (!val.Contains('•')) _raCfg.WebApiKey = val;
            }
            SaveJsonAtomic(_raCfgPath, _raCfg);
        }
        return GetRetroAchievementsConfigState();
    }

    public async Task<object> FetchRetroAchievementsSummaryAsync(int? raGameId = null)
    {
        string user, key;
        lock (_lock) { user = _raCfg.Username; key = _raCfg.WebApiKey; }
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(key))
            return new { ok = true, configured = false, message = "Enter your RetroAchievements.org username & Web API key to track retro console trophies." };

        try
        {
            if (raGameId is > 0)
            {
                string url = $"https://retroachievements.org/API/API_GetGameInfoAndUserProgress.php?z={Uri.EscapeDataString(user)}&y={Uri.EscapeDataString(key)}&u={Uri.EscapeDataString(user)}&g={raGameId.Value}";
                var j = JsonNode.Parse(await Http.GetStringAsync(url));
                return new { ok = true, configured = true, mode = "game", data = j };
            }
            else
            {
                string url = $"https://retroachievements.org/API/API_GetUserSummary.php?z={Uri.EscapeDataString(user)}&y={Uri.EscapeDataString(key)}&u={Uri.EscapeDataString(user)}&g=6&a=10";
                var j = JsonNode.Parse(await Http.GetStringAsync(url));
                return new
                {
                    ok = true,
                    configured = true,
                    mode = "summary",
                    user = j?["User"]?.ToString() ?? user,
                    totalPoints = j?["TotalPoints"]?.ToString() ?? "0",
                    totalTruePoints = j?["TotalTruePoints"]?.ToString() ?? "0",
                    rank = j?["Rank"]?.ToString() ?? "",
                    motto = j?["Motto"]?.ToString() ?? "",
                    recentGames = j?["RecentGames"]
                };
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, configured = true, message = $"RetroAchievements API error: {ex.Message}" };
        }
    }

    // =========================================================================
    // 9. AUTOMATED POST-EXIT SAVE SYNC & EMULATOR MEMORY-CARD VERSIONING
    // =========================================================================
    public object GetSaveSyncState(string? gameId = null)
    {
        lock (_lock)
        {
            var snaps = string.IsNullOrWhiteSpace(gameId)
                ? _saveSnapshots.Take(100).ToList()
                : _saveSnapshots.Where(s => s.GameId.Equals(gameId, StringComparison.OrdinalIgnoreCase)).Take(50).ToList();
            return new
            {
                ok = true,
                config = _saveSyncCfg,
                totalSnapshots = _saveSnapshots.Count,
                totalTrackedGames = _saveSnapshots.Select(s => s.GameId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                emulatorSaveRoots = (_saveSyncCfg.IncludeEmulatorSaves
                    ? DiscoverInstalledEmulatorSaveFolders()
                    : Enumerable.Empty<(string EmulatorId, string Label, string Path)>())
                    .Select(e => new { emulatorId = e.EmulatorId, label = e.Label, path = e.Path }).ToList(),
                snapshots = snaps
            };
        }
    }

    public object SaveSaveSyncConfig(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("autoBackupOnGameExit", out var ab) && (ab.ValueKind == JsonValueKind.True || ab.ValueKind == JsonValueKind.False))
                _saveSyncCfg.AutoBackupOnGameExit = ab.GetBoolean();
            if (body.TryGetProperty("includeEmulatorSaves", out var ie) && (ie.ValueKind == JsonValueKind.True || ie.ValueKind == JsonValueKind.False))
                _saveSyncCfg.IncludeEmulatorSaves = ie.GetBoolean();
            if (body.TryGetProperty("maxSnapshotsPerGame", out var ms) && ms.TryGetInt32(out int m))
                _saveSyncCfg.MaxSnapshotsPerGame = Math.Clamp(m, 2, 50);
            if (body.TryGetProperty("localVaultDir", out var lv) && lv.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(lv.GetString()))
                _saveSyncCfg.LocalVaultDir = lv.GetString()!.Trim();
            if (body.TryGetProperty("cloudMirrorFolder", out var cm) && cm.ValueKind == JsonValueKind.String)
                _saveSyncCfg.CloudMirrorFolder = cm.GetString()!.Trim();

            SaveJsonAtomic(_saveSyncCfgPath, _saveSyncCfg);
        }
        return GetSaveSyncState();
    }

    public static List<(string EmulatorId, string Label, string Path)> DiscoverInstalledEmulatorSaveFolders()
    {
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        (string Id, string Label, string Path)[] candidates =
        {
            ("pcsx2", "PCSX2 PS2 Memory Cards", Path.Combine(docs, @"PCSX2\memcards")),
            ("pcsx2", "PCSX2 AppData Memory Cards", Path.Combine(appData, @"PCSX2\memcards")),
            ("duckstation", "DuckStation PS1 Memory Cards", Path.Combine(docs, @"DuckStation\memcards")),
            ("duckstation", "DuckStation AppData Memory Cards", Path.Combine(localApp, @"DuckStation\memcards")),
            ("rpcs3", "RPCS3 PS3 Savedata", Path.Combine(appData, @"rpcs3\dev_hdd0\home\00000001\savedata")),
            ("ppsspp", "PPSSPP PSP Savedata", Path.Combine(docs, @"PPSSPP\PSP\SAVEDATA")),
            ("dolphin_gc", "Dolphin GameCube Memory Cards", Path.Combine(docs, @"Dolphin Emulator\GC")),
            ("dolphin_wii", "Dolphin Wii NAND Saves", Path.Combine(docs, @"Dolphin Emulator\Wii\title")),
            ("cemu", "Cemu Wii U Saves", Path.Combine(appData, @"Cemu\mlc01\usr\save")),
            ("ryujinx", "Ryujinx Switch Saves", Path.Combine(appData, @"Ryujinx\bis\user\save")),
            ("citra", "Citra / Azahar 3DS Saves", Path.Combine(appData, @"Citra\sdmc\Nintendo 3DS")),
            ("azahar", "Azahar 3DS Saves", Path.Combine(appData, @"Azahar\sdmc\Nintendo 3DS")),
            ("retroarch", "RetroArch SRAM Saves", Path.Combine(appData, @"RetroArch\saves")),
            ("vita3k", "Vita3K PS Vita Saves", Path.Combine(appData, @"Vita3K\Vita3K\ux0\user\00\savedata")),
            ("xemu", "xemu Original Xbox HDD/Saves", Path.Combine(appData, @"xemu\xemu"))
        };

        return candidates.Where(c => Directory.Exists(c.Path)).ToList();
    }

    public async Task OnGameSessionExitedAutoBackupAsync(string gameId, string gameName, string source, string? gameDir)
    {
        bool enabled;
        lock (_lock) enabled = _saveSyncCfg.AutoBackupOnGameExit;
        if (!enabled) return;
        await CreateSaveSnapshotAsync(gameId, gameName, source, gameDir, "post-exit");
    }

    public async Task<object> CreateSaveSnapshotAsync(string gameId, string gameName, string? source = null, string? gameDir = null, string trigger = "manual")
    {
        if (string.IsNullOrWhiteSpace(gameName))
            return new { ok = false, message = "Game name is required." };
        if (string.IsNullOrWhiteSpace(gameId))
            gameId = "game_" + NormalizeTitleForMatch(gameName).Replace(' ', '_');

        var saveDirs = await LocateSaveDirectoriesForGameAsync(gameId, gameName, source ?? "PC", gameDir);
        if (saveDirs.Count == 0)
            return new { ok = false, foundPaths = 0, message = $"No save folder detected yet for '{gameName}'." };

        string vaultRoot, mirrorRoot;
        int maxSnaps;
        lock (_lock)
        {
            vaultRoot = _saveSyncCfg.LocalVaultDir;
            mirrorRoot = _saveSyncCfg.CloudMirrorFolder;
            maxSnaps = _saveSyncCfg.MaxSnapshotsPerGame;
        }

        string slug = SanitizeFileName(gameId);
        string gameVault = Path.Combine(vaultRoot, slug);
        Directory.CreateDirectory(gameVault);

        string zipName = $"{slug}_{DateTime.Now:yyyyMMdd_HHmmss}.zip";
        string zipPath = Path.Combine(gameVault, zipName);

        long rawBytes = 0;
        bool inaccessibleOrOversized = false;
        using var sha = SHA256.Create();
        try
        {
            using (var zf = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var manifestObj = new { gameId, gameName, source = source ?? "PC", createdAt = DateTime.UtcNow, roots = saveDirs };
                var manEntry = zf.CreateEntry("_ucc_save_manifest.json", CompressionLevel.Fastest);
                await using (var ms = manEntry.Open())
                {
                    await ms.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifestObj, JsonOpts)));
                }

                for (int rIdx = 0; rIdx < saveDirs.Count; rIdx++)
                {
                    string root = saveDirs[rIdx];
                    if (!Directory.Exists(root)) { inaccessibleOrOversized = true; continue; }
                    foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
                    {
                        var fi = new FileInfo(file);
                        if (fi.Length > 150L * 1024 * 1024) { inaccessibleOrOversized = true; continue; } // skip huge shader caches inside AppData
                        if (file.Contains("ShaderCache", StringComparison.OrdinalIgnoreCase) ||
                            file.Contains("CrashReport", StringComparison.OrdinalIgnoreCase) ||
                            file.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string rel = Path.GetRelativePath(root, file);
                        string entryName = $"root_{rIdx}/{rel.Replace('\\', '/')}";
                        var entry = zf.CreateEntry(entryName, CompressionLevel.Optimal);
                        entry.LastWriteTime = fi.LastWriteTime;
                        await using var srcStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        await using var dstStream = entry.Open();
                        byte[] buf = new byte[65536];
                        int n;
                        while ((n = await srcStream.ReadAsync(buf)) > 0)
                        {
                            await dstStream.WriteAsync(buf.AsMemory(0, n));
                            sha.TransformBlock(buf, 0, n, null, 0);
                            rawBytes += n;
                        }
                    }
                }
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            string hashHex = Convert.ToHexString(sha.Hash ?? Array.Empty<byte>());

            if (rawBytes == 0)
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
                if (inaccessibleOrOversized)
                    return new { ok = false, message = "A save folder was unavailable or exceeded the snapshot limit. Check your saves before continuing." };
                return new { ok = false, emptySave = true, message = $"Save folder for '{gameName}' is currently empty." };
            }

            // Deduplicate if unchanged since the latest snapshot on post-exit
            lock (_lock)
            {
                var latest = _saveSnapshots.FirstOrDefault(s => s.GameId.Equals(gameId, StringComparison.OrdinalIgnoreCase));
                if (trigger == "post-exit" && latest != null && latest.ContentSha256 == hashHex && File.Exists(latest.ZipPath))
                {
                    File.Delete(zipPath);
                    return new { ok = true, unchanged = true, snapshot = latest, message = $"Saves for '{gameName}' unchanged since last snapshot." };
                }
            }

            string mirrorZipPath = "";
            if (!string.IsNullOrWhiteSpace(mirrorRoot))
            {
                try
                {
                    string mDir = Path.Combine(mirrorRoot, slug);
                    Directory.CreateDirectory(mDir);
                    mirrorZipPath = Path.Combine(mDir, zipName);
                    File.Copy(zipPath, mirrorZipPath, overwrite: true);
                }
                catch { mirrorZipPath = ""; }
            }

            var rec = new SaveSnapshotRecord
            {
                GameId = gameId,
                GameName = gameName,
                Source = source ?? "PC",
                ZipPath = zipPath,
                MirrorZipPath = mirrorZipPath,
                OriginalSourceDirs = saveDirs,
                SizeBytes = new FileInfo(zipPath).Length,
                ContentSha256 = hashHex,
                Trigger = trigger
            };

            lock (_lock)
            {
                _saveSnapshots.Insert(0, rec);
                var forGame = _saveSnapshots.Where(s => s.GameId.Equals(gameId, StringComparison.OrdinalIgnoreCase)).ToList();
                if (forGame.Count > maxSnaps)
                {
                    foreach (var old in forGame.Skip(maxSnaps))
                    {
                        try { if (File.Exists(old.ZipPath)) File.Delete(old.ZipPath); } catch { }
                        _saveSnapshots.Remove(old);
                    }
                }
                SaveJsonAtomic(_saveIndexPath, _saveSnapshots);
            }

            _runner.Log("Save Sync", $"Snapshotted '{gameName}' ({Math.Round(rec.SizeBytes / 1024.0, 1)} KB, trigger={trigger}{(string.IsNullOrEmpty(mirrorZipPath) ? "" : ", mirrored to Cloud folder")}).");
            return new { ok = true, snapshot = rec, message = $"Saved versioned backup for '{gameName}' ({Math.Round(rec.SizeBytes / 1024.0, 1)} KB)!" };
        }
        catch (Exception ex)
        {
            if (File.Exists(zipPath)) try { File.Delete(zipPath); } catch { }
            return new { ok = false, message = $"Save snapshot failed: {ex.Message}" };
        }
    }

    public object DeleteSaveSnapshot(string snapshotId)
    {
        SaveSnapshotRecord? snap;
        lock (_lock)
        {
            snap = _saveSnapshots.FirstOrDefault(s => s.Id.Equals(snapshotId ?? "", StringComparison.OrdinalIgnoreCase));
            if (snap == null) return new { ok = false, message = "Save snapshot not found." };
            _saveSnapshots.Remove(snap);
            SaveJsonAtomic(_saveIndexPath, _saveSnapshots);
        }
        if (!string.IsNullOrEmpty(snap.ZipPath) && File.Exists(snap.ZipPath))
        {
            try { File.Delete(snap.ZipPath); } catch { }
        }
        return new { ok = true, message = $"Deleted save snapshot for '{snap.GameName}' ({snap.CreatedIso}).", state = GetSaveSyncState() };
    }

    public object RestoreSaveSnapshot(string snapshotId)
    {
        SaveSnapshotRecord? snap;
        lock (_lock)
            snap = _saveSnapshots.FirstOrDefault(s => s.Id.Equals(snapshotId, StringComparison.OrdinalIgnoreCase));

        if (snap == null || !File.Exists(snap.ZipPath))
            return new { ok = false, message = "Save snapshot archive not found on disk." };

        try
        {
            int restoredFiles = 0;
            using var zf = ZipFile.OpenRead(snap.ZipPath);
            foreach (var entry in zf.Entries)
            {
                if (entry.FullName == "_ucc_save_manifest.json" || string.IsNullOrEmpty(entry.Name)) continue;
                var m = SaveSnapshotRootEntryRx().Match(entry.FullName);
                if (!m.Success) continue;
                int rootIdx = int.Parse(m.Groups[1].Value);
                if (rootIdx < 0 || rootIdx >= snap.OriginalSourceDirs.Count) continue;

                string baseRoot = snap.OriginalSourceDirs[rootIdx];
                string fullDest = Path.GetFullPath(Path.Combine(baseRoot, m.Groups[2].Value.Replace('/', Path.DirectorySeparatorChar)));
                string normalizedBase = Path.GetFullPath(baseRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!fullDest.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase)) continue; // Zip-Slip guard!

                Directory.CreateDirectory(Path.GetDirectoryName(fullDest)!);
                entry.ExtractToFile(fullDest, overwrite: true);
                restoredFiles++;
            }

            _runner.Log("Save Sync", $"Restored {restoredFiles} save file(s) for '{snap.GameName}' from {snap.CreatedIso}.");
            return new { ok = true, restoredFiles, message = $"Restored {restoredFiles} save file(s) for '{snap.GameName}' ({snap.CreatedIso})!" };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Save restore failed: {ex.Message}" };
        }
    }

    private async Task<List<string>> LocateSaveDirectoriesForGameAsync(string gameId, string gameName, string source, string? gameDir)
    {
        var found = new List<string>();
        bool includeEmu;
        lock (_lock) includeEmu = _saveSyncCfg.IncludeEmulatorSaves;

        // 1. Emulator memory-card matching if gameId is a scanned ROM (rom_{emuId}_...) and IncludeEmulatorSaves is enabled
        if (includeEmu && (gameId.StartsWith("rom_", StringComparison.OrdinalIgnoreCase) || source.Contains("Emulator", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var emu in DiscoverInstalledEmulatorSaveFolders())
            {
                if (gameId.Contains(emu.EmulatorId.Split('_')[0], StringComparison.OrdinalIgnoreCase))
                    found.Add(emu.Path);
            }
            if (found.Count > 0) return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        else if (!includeEmu && (gameId.StartsWith("rom_", StringComparison.OrdinalIgnoreCase) || source.Contains("Emulator", StringComparison.OrdinalIgnoreCase)))
        {
            return found;
        }

        // 2. Ludusavi dry-run path discovery if ludusavi.exe is installed
        string? ludusavi = UniversalPlatformResolver.ResolveToolExe("ludusavi");
        if (string.IsNullOrEmpty(ludusavi))
            ludusavi = PcProfileManager.FindOnLivePath("ludusavi.exe");
        if (!string.IsNullOrEmpty(ludusavi) && File.Exists(ludusavi))
        {
            var (code, stdout, _) = await RunCliCaptureAsync(ludusavi, $"backup --preview --api \"{gameName.Replace("\"", "")}\"", 10);
            if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
            {
                try
                {
                    var filesNode = JsonNode.Parse(stdout)?["games"]?[gameName]?["files"] as JsonObject;
                    if (filesNode != null)
                    {
                        foreach (var kv in filesNode)
                        {
                            string? dir = Path.GetDirectoryName(kv.Key);
                            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) found.Add(dir);
                        }
                    }
                }
                catch { }
            }
        }

        // 3. Fast standard Windows save folder heuristics (Saved Games, Documents\My Games, LocalLow, AppData\Roaming, AppData\Local, Steam userdata)
        string norm = NormalizeTitleForMatch(gameName).Replace(" ", "");
        if (norm.Length >= 4)
        {
            string userProf = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] bases =
            {
                Path.Combine(userProf, "Saved Games"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games"),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Path.Combine(userProf, @"AppData\LocalLow"),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            };

            foreach (var b in bases.Where(Directory.Exists))
            {
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(b))
                    {
                        string subNorm = NormalizeTitleForMatch(Path.GetFileName(sub)).Replace(" ", "");
                        if (subNorm.Equals(norm, StringComparison.OrdinalIgnoreCase) ||
                            (norm.Length >= 6 && subNorm.Contains(norm, StringComparison.OrdinalIgnoreCase)))
                        {
                            found.Add(sub);
                        }
                    }
                }
                catch { }
            }
        }

        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            foreach (var rel in new[] { "Saves", "Save", "SaveData", @"Profile\Saves" })
            {
                string cand = Path.Combine(gameDir, rel);
                if (Directory.Exists(cand)) found.Add(cand);
            }
        }

        return found.Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
    }

    // =========================================================================
    // 10. STORE & RIG INSPECTOR, CUSTOM CSS THEME STORE & GAMER PROFILE SHOWCASE
    // =========================================================================
    public async Task<object> InspectStoreGameAsync(string shop, string objectId, string? fallbackTitle = null)
    {
        objectId = (objectId ?? "").Trim();
        string cacheKey = $"{shop}:{objectId}";
        JsonObject? appData = null;

        if (!string.IsNullOrEmpty(objectId) && objectId.All(char.IsDigit))
        {
            if (!_storeInspectCache.TryGetValue(cacheKey, out appData))
            {
                try
                {
                    string url = $"https://store.steampowered.com/api/appdetails?appids={objectId}&l=english";
                    var parsed = JsonNode.Parse(await Http.GetStringAsync(url))?[objectId];
                    if (parsed?["success"]?.GetValue<bool>() == true)
                    {
                        appData = parsed["data"] as JsonObject;
                        if (appData != null) _storeInspectCache[cacheKey] = appData;
                    }
                }
                catch { }
            }
        }

        string title = appData?["name"]?.GetValue<string>() ?? fallbackTitle ?? $"App {objectId}";
        string shortDesc = WebUtility.HtmlDecode(appData?["short_description"]?.GetValue<string>() ?? "");
        string releaseDate = appData?["release_date"]?["date"]?.GetValue<string>() ?? "";
        int metacritic = appData?["metacritic"]?["score"]?.GetValue<int>() ?? 0;
        var developers = appData?["developers"]?.AsArray()?.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
        var publishers = appData?["publishers"]?.AsArray()?.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
        var genres = appData?["genres"]?.AsArray()?.Select(x => x?["description"]?.ToString() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
        var screenshots = appData?["screenshots"]?.AsArray()?
            .Select(x => new { thumb = x?["path_thumbnail"]?.ToString() ?? "", full = x?["path_full"]?.ToString() ?? "" })
            .Where(x => !string.IsNullOrEmpty(x.full))
            .Take(12)
            .ToList();

        var firstMovie = appData?["movies"]?.AsArray()?.FirstOrDefault();
        string trailerUrl = firstMovie?["mp4"]?["max"]?.ToString()
                         ?? firstMovie?["webm"]?["max"]?.ToString()
                         ?? firstMovie?["hls_h264"]?.ToString() ?? "";

        string minHtml = appData?["pc_requirements"]?["minimum"]?.GetValue<string>() ?? "";
        string recHtml = appData?["pc_requirements"]?["recommended"]?.GetValue<string>() ?? "";
        string minPlain = StripHtmlToLines(minHtml);
        string recPlain = StripHtmlToLines(recHtml);

        var rigCheck = EvaluateRigVsRequirements(minPlain, recPlain);

        // Fetch Hydra + Custom JSON download options + Debrid cache badges
        object? sourcesObj = _hydraSteam != null
            ? await _hydraSteam.GetHydraGameDownloadSourcesAsync(shop, objectId, title)
            : new { options = MatchCustomJsonSourcesForGame(title) };

        return new
        {
            ok = true,
            shop,
            objectId,
            title,
            shortDescription = shortDesc,
            releaseDate,
            metacritic,
            developers,
            publishers,
            genres,
            headerImage = appData?["header_image"]?.ToString() ?? $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{objectId}/header.jpg",
            trailerUrl,
            screenshots,
            minimumRequirements = minPlain,
            recommendedRequirements = recPlain,
            rigCheck,
            downloadSources = sourcesObj
        };
    }

    private static string StripHtmlToLines(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        string s = HtmlLineBreakTagRx().Replace(html, "\n");
        s = HtmlAnyTagRx().Replace(s, " ");
        s = WebUtility.HtmlDecode(s);
        var lines = s.Split('\n').Select(l => MultiWhitespaceRx().Replace(l, " ").Trim()).Where(l => l.Length > 0);
        return string.Join("\n", lines);
    }

    private static object EvaluateRigVsRequirements(string minText, string recText)
    {
        string combined = $"{recText}\n{minText}";
        double neededDiskGb = 0;
        var diskMatch = SysReqStorageRx().Match(combined);
        if (diskMatch.Success && double.TryParse(diskMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out double dv))
            neededDiskGb = diskMatch.Groups[2].Value.Equals("MB", StringComparison.OrdinalIgnoreCase) ? Math.Round(dv / 1024.0, 1) : dv;

        int neededRamGb = 0;
        var ramMatch = SysReqRamRx().Match(combined);
        if (ramMatch.Success && int.TryParse(ramMatch.Groups[1].Value, out int rv)) neededRamGb = rv;

        double totalRamGb = Math.Round(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024), 1);
        double freeVaultGb = 0;
        string vaultPath = PcProfileManager.Current.PrimaryGameVault;
        try
        {
            string root = Path.GetPathRoot(vaultPath) ?? "";
            if (!string.IsNullOrEmpty(root))
            {
                var di = new DriveInfo(root);
                if (di.IsReady) freeVaultGb = Math.Round(di.AvailableFreeSpace / (1024.0 * 1024 * 1024), 1);
            }
        }
        catch { }

        bool ramOk = neededRamGb == 0 || totalRamGb + 1 >= neededRamGb;
        bool diskOk = neededDiskGb == 0 || freeVaultGb >= neededDiskGb;

        return new
        {
            rigRamGb = totalRamGb,
            neededRamGb,
            ramOk,
            vaultPath,
            freeVaultGb,
            neededDiskGb,
            diskOk,
            gpuName = NativeGpuTelemetryReader.EnumerateAllAdapters().OrderByDescending(a => a.DedicatedVramBytes).Select(a => a.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "Gaming GPU",
            verdict = (ramOk && diskOk) ? "Rig & Storage Ready (Exceeds Specs)" : (!diskOk ? $"Low Disk Space ({freeVaultGb} GB free vs {neededDiskGb} GB required)" : "Check RAM Requirement")
        };
    }

    // --- Custom CSS Theme Store ---
    private static readonly CustomCssPresetItem[] BuiltInCssPresets =
    {
        new()
        {
            Id = "none",
            Name = "None (Pure Base Theme)",
            Author = "UCC Design System",
            Description = "Uses your selected TopBar base theme (Breeze Dark, Linear, OLED 0-Nit, or Light) with zero overrides.",
            Css = "",
            IsBuiltIn = true
        },
        new()
        {
            Id = "hydra-midnight",
            Name = "Hydra Midnight Emerald",
            Author = "Hydra Studio",
            Description = "Deep carbon obsidian surfaces with crisp emerald glow borders & glass cards inspired by Hydra Neo.",
            Css = ":root { --bg-oled: #080a0c; --bg-panel: #0d1014; --bg-card: #12171d; --bg-card-hover: #182028; --border: #1f2933; --accent: #2ec474; --accent-hover: #42d988; --accent-dim: rgba(46,196,116,0.16); }",
            IsBuiltIn = true
        },
        new()
        {
            Id = "steamos-deck-glass",
            Name = "SteamOS Deck Glass",
            Author = "UCC Community",
            Description = "Valve Steam Deck slate-navy palette with electric sky-blue highlights.",
            Css = ":root { --bg-oled: #0e141b; --bg-panel: #151d26; --bg-card: #1b2633; --bg-card-hover: #233142; --border: #2b3b4e; --accent: #1a9fff; --accent-hover: #47b2ff; }",
            IsBuiltIn = true
        },
        new()
        {
            Id = "cyberpunk-oled-gold",
            Name = "Night City OLED 0-Nit Gold",
            Author = "UCC Community",
            Description = "True 0-nit black OLED canvas with high-contrast gold & cyan accents.",
            Css = ":root { --bg-oled: #000000; --bg-panel: #050507; --bg-card: #0c0d12; --bg-card-hover: #141620; --border: #2a2614; --accent: #e8da48; --accent-hover: #f5ec88; --accent-dim: rgba(232,218,72,0.16); }",
            IsBuiltIn = true
        },
        new()
        {
            Id = "catppuccin-mocha",
            Name = "Catppuccin Mocha",
            Author = "UCC Community",
            Description = "Soothing pastel lavender & warm mocha dark surfaces for long evening sessions.",
            Css = ":root { --bg-oled: #11111b; --bg-panel: #181825; --bg-card: #1e1e2e; --bg-card-hover: #28283d; --border: #313244; --text-main: #cdd6f4; --text-muted: #a6adc8; --accent: #b4befe; --accent-hover: #cba6f7; }",
            IsBuiltIn = true
        },
        new()
        {
            Id = "nordic-frost",
            Name = "Nordic Frost",
            Author = "UCC Community",
            Description = "Arctic polar night slate surfaces paired with frost ice-teal accents.",
            Css = ":root { --bg-oled: #242933; --bg-panel: #2e3440; --bg-card: #3b4252; --bg-card-hover: #434c5e; --border: #4c566a; --text-main: #eceff4; --accent: #88c0d0; --accent-hover: #8fbcbb; }",
            IsBuiltIn = true
        }
    };

    public object GetThemesState()
    {
        lock (_lock)
        {
            var allPresets = BuiltInCssPresets.Concat(_themeCfg.UserSavedThemes).ToList();
            var activePreset = allPresets.FirstOrDefault(p => p.Id.Equals(_themeCfg.ActivePresetId, StringComparison.OrdinalIgnoreCase));
            string effectiveCss = (activePreset?.Css ?? "") + (string.IsNullOrWhiteSpace(_themeCfg.CustomCss) ? "" : "\n" + _themeCfg.CustomCss);

            return new
            {
                ok = true,
                activePresetId = _themeCfg.ActivePresetId,
                customCss = _themeCfg.CustomCss,
                effectiveCss,
                presets = allPresets
            };
        }
    }

    public object SaveThemeConfig(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("activePresetId", out var pid) && pid.ValueKind == JsonValueKind.String)
                _themeCfg.ActivePresetId = pid.GetString() ?? "none";
            if (body.TryGetProperty("customCss", out var css) && css.ValueKind == JsonValueKind.String)
                _themeCfg.CustomCss = css.GetString() ?? "";

            if (body.TryGetProperty("saveAsPresetName", out var spn) && spn.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(spn.GetString()))
            {
                string nm = spn.GetString()!.Trim();
                string id = "user_" + NormalizeTitleForMatch(nm).Replace(' ', '_');
                var existing = _themeCfg.UserSavedThemes.FirstOrDefault(x => x.Id == id);
                if (existing == null)
                {
                    existing = new CustomCssPresetItem { Id = id, IsBuiltIn = false };
                    _themeCfg.UserSavedThemes.Add(existing);
                }
                existing.Name = nm;
                existing.Description = "User saved custom CSS theme";
                existing.Css = _themeCfg.CustomCss;
                _themeCfg.ActivePresetId = id;
            }

            if (body.TryGetProperty("deletePresetId", out var dpid) && dpid.ValueKind == JsonValueKind.String)
            {
                string delId = dpid.GetString() ?? "";
                _themeCfg.UserSavedThemes.RemoveAll(x => x.Id.Equals(delId, StringComparison.OrdinalIgnoreCase));
                if (_themeCfg.ActivePresetId.Equals(delId, StringComparison.OrdinalIgnoreCase))
                    _themeCfg.ActivePresetId = "none";
            }

            SaveJsonAtomic(_themeCfgPath, _themeCfg);
        }
        return GetThemesState();
    }

    // --- Gamer Profile Showcase & Personal Game Reviews ---
    public object GetGamerProfileShowcase()
    {
        var games = _tasteSpace?.GetEnrichedGames(false) ?? new List<JsonObject>();
        int totalGames = games.Count;
        int installedGames = 0;
        double totalPlaytimeHours = 0;
        var genreCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var topPlayed = new List<object>();

        var rows = new List<(string Id, string Name, string Source, double Hours, string SteamAppId)>();
        foreach (var g in games)
        {
            string id = g["id"]?.ToString() ?? "";
            string name = g["name"]?.ToString() ?? "";
            string src = g["source"]?.ToString() ?? "PC";
            bool inst = g["isInstalled"]?.GetValue<bool>() ?? false;
            double hrs = g["playtimeHours"]?.GetValue<double>() ?? 0;
            string stId = g["steamAppId"]?.ToString() ?? "";
            if (inst) installedGames++;
            totalPlaytimeHours += hrs;
            if (hrs > 0) rows.Add((id, name, src, hrs, stId));

            if (g["genres"] is JsonArray ga)
            {
                foreach (var gn in ga.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0))
                    genreCounts[gn] = genreCounts.TryGetValue(gn, out int c) ? c + 1 : 1;
            }
        }

        topPlayed.AddRange(rows.OrderByDescending(r => r.Hours).Take(10).Select(r => (object)new
        {
            id = r.Id,
            name = r.Name,
            source = r.Source,
            hours = Math.Round(r.Hours, 1),
            steamAppId = r.SteamAppId
        }));

        var topGenres = genreCounts.OrderByDescending(kv => kv.Value).Take(6)
            .Select(kv => new { genre = kv.Key, count = kv.Value }).ToList();

        object? recentSessions = _playniteParity?.GetPlaytimeAndSessions(null, 12);

        GamerProfileConfig prof;
        List<ScreenshotSouvenirRecord> souvenirs;
        int snapCount;
        lock (_lock)
        {
            prof = _profileCfg;
            souvenirs = _screenshots.Where(s => File.Exists(s.FilePath)).Take(16).ToList();
            snapCount = _saveSnapshots.Count;
        }

        string favId = (prof.FavoriteGameId ?? "").Trim();
        string favName = "";
        if (!string.IsNullOrEmpty(favId))
        {
            var matchedGame = games.FirstOrDefault(g =>
                string.Equals(g["id"]?.ToString(), favId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(g["steamAppId"]?.ToString(), favId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(g["name"]?.ToString(), favId, StringComparison.OrdinalIgnoreCase));
            favName = matchedGame?["name"]?.ToString()
                ?? prof.Reviews.FirstOrDefault(r => string.Equals(r.GameId, favId, StringComparison.OrdinalIgnoreCase))?.GameName
                ?? favId;
        }

        return new
        {
            ok = true,
            profile = prof,
            favoriteGameId = favId,
            favoriteGameName = favName,
            stats = new
            {
                totalGames,
                installedGames,
                totalPlaytimeHours = Math.Round(totalPlaytimeHours, 1),
                souvenirsUnlocked = souvenirs.Count(s => s.IsSouvenir),
                screenshotsCaptured = _screenshots.Count,
                saveSnapshotsCount = snapCount,
                reviewsWritten = prof.Reviews.Count
            },
            topPlayed,
            topGenres,
            recentSessions,
            recentSouvenirs = souvenirs
        };
    }

    public object SaveGamerProfileOrReview(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.String)
                _profileCfg.DisplayName = dn.GetString()?.Trim() ?? Environment.UserName;
            if (body.TryGetProperty("tagline", out var tl) && tl.ValueKind == JsonValueKind.String)
                _profileCfg.Tagline = tl.GetString()?.Trim() ?? "";
            if (body.TryGetProperty("avatarEmoji", out var ae) && ae.ValueKind == JsonValueKind.String)
                _profileCfg.AvatarEmoji = ae.GetString()?.Trim() ?? "🎮";
            if (body.TryGetProperty("favoriteGameId", out var fg) && fg.ValueKind == JsonValueKind.String)
                _profileCfg.FavoriteGameId = fg.GetString()?.Trim() ?? "";

            if (body.TryGetProperty("review", out var revEl) && revEl.ValueKind == JsonValueKind.Object)
            {
                string gid = revEl.TryGetProperty("gameId", out var gEl) ? (gEl.GetString() ?? "") : "";
                if (!string.IsNullOrWhiteSpace(gid))
                {
                    bool del = revEl.TryGetProperty("delete", out var dEl) && dEl.ValueKind == JsonValueKind.True;
                    _profileCfg.Reviews.RemoveAll(r => r.GameId.Equals(gid, StringComparison.OrdinalIgnoreCase));
                    if (!del)
                    {
                        _profileCfg.Reviews.Insert(0, new PersonalGameReview
                        {
                            GameId = gid,
                            GameName = revEl.TryGetProperty("gameName", out var gnEl) ? (gnEl.GetString() ?? gid) : gid,
                            ScoreOutOf10 = revEl.TryGetProperty("scoreOutOf10", out var scEl) && scEl.TryGetInt32(out int sc) ? Math.Clamp(sc, 1, 10) : 9,
                            Recommended = !revEl.TryGetProperty("recommended", out var rcEl) || rcEl.ValueKind != JsonValueKind.False,
                            ReviewText = revEl.TryGetProperty("reviewText", out var rtEl) ? (rtEl.GetString() ?? "") : ""
                        });
                    }
                }
            }

            SaveJsonAtomic(_profileCfgPath, _profileCfg);
        }
        return GetGamerProfileShowcase();
    }

    public string ExportShareableProfileHtml()
    {
        var data = JsonSerializer.SerializeToElement(GetGamerProfileShowcase());
        string name = WebUtility.HtmlEncode(_profileCfg.DisplayName);
        string tag = WebUtility.HtmlEncode(_profileCfg.Tagline);
        string favGameName = data.TryGetProperty("favoriteGameName", out var fgEl) && fgEl.ValueKind == JsonValueKind.String
            ? (fgEl.GetString() ?? "")
            : "";
        var st = data.GetProperty("stats");

        var sb = new StringBuilder();
        sb.AppendLine("<!doctype html><html lang='en'><head><meta charset='utf-8'><title>").Append(name).AppendLine(" — Gamer Profile</title>");
        sb.AppendLine("<style>body{background:#0b0e14;color:#eff0f1;font-family:'Segoe UI',system-ui,sans-serif;max-width:920px;margin:32px auto;padding:24px}");
        sb.AppendLine(".card{background:#151a23;border:1px solid #283242;border-radius:12px;padding:22px;margin-bottom:18px}");
        sb.AppendLine(".grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(160px,1fr));gap:12px}.stat{background:#0e1219;padding:14px;border-radius:8px;border:1px solid #222b38}");
        sb.AppendLine(".val{font-size:24px;font-weight:700;color:#2ec474}.lbl{font-size:12px;color:#9aa4b2;text-transform:uppercase}</style></head><body>");
        sb.AppendLine($"<div class='card'><h1>{WebUtility.HtmlEncode(_profileCfg.AvatarEmoji)} {name}</h1><p style='color:#9aa4b2'>{tag}</p>");
        if (!string.IsNullOrWhiteSpace(favGameName))
            sb.AppendLine($"<p style='color:#3daee9;font-weight:600;margin-top:6px'>★ Favorite Game: {WebUtility.HtmlEncode(favGameName)}</p>");
        sb.AppendLine("<div class='grid'>");
        sb.AppendLine($"<div class='stat'><div class='val'>{st.GetProperty("totalGames")}</div><div class='lbl'>Total Games</div></div>");
        sb.AppendLine($"<div class='stat'><div class='val'>{st.GetProperty("installedGames")}</div><div class='lbl'>Installed</div></div>");
        sb.AppendLine($"<div class='stat'><div class='val'>{st.GetProperty("totalPlaytimeHours")} h</div><div class='lbl'>Total Playtime</div></div>");
        sb.AppendLine($"<div class='stat'><div class='val'>{st.GetProperty("souvenirsUnlocked")}</div><div class='lbl'>Achievement Souvenirs</div></div>");
        sb.AppendLine($"<div class='stat'><div class='val'>{st.GetProperty("reviewsWritten")}</div><div class='lbl'>Reviews</div></div>");
        sb.AppendLine("</div></div>");

        sb.AppendLine("<div class='card'><h2>Most Played Games</h2><ul>");
        foreach (var g in data.GetProperty("topPlayed").EnumerateArray())
            sb.AppendLine($"<li><strong>{WebUtility.HtmlEncode(g.GetProperty("name").GetString())}</strong> — {g.GetProperty("hours")} hrs ({WebUtility.HtmlEncode(g.GetProperty("source").GetString())})</li>");
        sb.AppendLine("</ul></div>");

        if (_profileCfg.Reviews.Count > 0)
        {
            sb.AppendLine("<div class='card'><h2>Personal Game Reviews</h2>");
            foreach (var r in _profileCfg.Reviews)
                sb.AppendLine($"<div style='margin-bottom:14px;padding-bottom:10px;border-bottom:1px solid #222b38'><strong>{WebUtility.HtmlEncode(r.GameName)}</strong> — <span style='color:#2ec474'>{r.ScoreOutOf10}/10 {(r.Recommended ? "👍 Recommended" : "👎 Not Recommended")}</span><p>{WebUtility.HtmlEncode(r.ReviewText)}</p></div>");
            sb.AppendLine("</div>");
        }
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    public void Dispose()
    {
        foreach (var j in _jobs.Values)
        {
            try { j.Cts?.Cancel(); } catch { }
        }
        if (_torrentEngine != null)
        {
            try { _torrentEngine.StopAllAsync().GetAwaiter().GetResult(); _torrentEngine.Dispose(); } catch { }
        }
    }

    [GeneratedRegex(@"xt=urn:btih:([a-fA-F0-9]{40}|[a-zA-Z2-7]{32})", RegexOptions.IgnoreCase)]
    private static partial Regex MagnetBtihRx();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonLowerAlnumRunRx();

    [GeneratedRegex(@"pixeldrain\.com/(?:u|api/file)/([a-zA-Z0-9_-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex PixeldrainFileRx();

    [GeneratedRegex(@"pixeldrain\.com/l/([a-zA-Z0-9_-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex PixeldrainListRx();

    [GeneratedRegex(@"(?i)(buzzheavier\.com|bzzhr\.co|bhvr\.cc)")]
    private static partial Regex BuzzheavierHostRx();

    [GeneratedRegex(@"window\.open\([""'](https://fuckingfast\.[^""']+/dl/[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex FuckingFastWindowOpenRx();

    [GeneratedRegex(@"(?i)\.(rar|7z|001)(\?|$|#)")]
    private static partial Regex SolidArchiveUrlRx();

    [GeneratedRegex(@"(?i)\.(rar|7z|exe|iso)$")]
    private static partial Regex NonZipExtRx();

    [GeneratedRegex(@"(?i)(fg-optional-|optional[-_]|bonus[-_]|soundtrack|\bost\b|artbook|wallpaper|voiceover|french|german|spanish|italian|russian|japanese|brazilian|chinese|polish|4k[-_ ]videos)")]
    private static partial Regex OptionalTorrentFileRx();

    [GeneratedRegex(@"(?i)(\.(rar|7z|zip|iso|r\d\d)$|fg-\d+\.bin$|setup-\d+\.bin$)")]
    private static partial Regex TorrentContainerFileRx();

    [GeneratedRegex(@"\.part0*(?:[2-9]|\d{2,})\.rar$")]
    private static partial Regex SecondaryRarPartRx();

    [GeneratedRegex(@"\.7z\.0*(?:[2-9]|\d{2,})$")]
    private static partial Regex Secondary7zPartRx();

    [GeneratedRegex(@"Progress:\s*([\d\.]+)%")]
    private static partial Regex LegendaryProgressRx();

    [GeneratedRegex(@"Download\s*-\s*([\d\.]+)\s*MiB/s")]
    private static partial Regex LegendarySpeedRx();

    [GeneratedRegex(@"^(.+)\.part(0*1)\.rar$", RegexOptions.IgnoreCase)]
    private static partial Regex FirstRarPartRx();

    [GeneratedRegex(@"\.part0*(\d+)\.rar$", RegexOptions.IgnoreCase)]
    private static partial Regex AnyRarPartNumberRx();

    [GeneratedRegex(@"^(.+\.7z)\.(0*1)$", RegexOptions.IgnoreCase)]
    private static partial Regex First7zPartRx();

    [GeneratedRegex(@"\.\d+$")]
    private static partial Regex TrailingDotDigitsRx();

    [GeneratedRegex(@"\.0*(\d+)$")]
    private static partial Regex TrailingZeroPaddedDigitsRx();

    [GeneratedRegex(@"\b(\d{1,3})%")]
    private static partial Regex SevenZipLiveProgressRx();

    [GeneratedRegex(@"(?i)(Wrong password|Can not open encrypted archive|Data Error in encrypted file)")]
    private static partial Regex SevenZipEncryptedErrorRx();

    [GeneratedRegex(@"\bIV\b", RegexOptions.IgnoreCase)]
    private static partial Regex RomanFourRx();

    [GeneratedRegex(@"\bIII\b", RegexOptions.IgnoreCase)]
    private static partial Regex RomanThreeRx();

    [GeneratedRegex(@"\bII\b", RegexOptions.IgnoreCase)]
    private static partial Regex RomanTwoRx();

    [GeneratedRegex(@"[A-Za-z0-9]+")]
    private static partial Regex AsciiAlnumWordRx();

    [GeneratedRegex(@"(?i)(trial|demo|benchmark|dedicated|server|srv|editor|modtools|publish|workshop|uploader|authoring|reporter|launcher_helper|config|settings|setup|patch)$")]
    private static partial Regex TrialOrSecondaryStemRx();

    [GeneratedRegex(@"(?i)\.part0*\d+\.exe$")]
    private static partial Regex PartNumberExeRx();

    [GeneratedRegex(@"(?i)(trial|demo|benchmark|dedicated|server|srv|editor|modtools|publish|workshop|uploader|authoring|reporter|launcher_helper|config|settings|setup|patch|crashdumper)$")]
    private static partial Regex SecondaryOrCrashStemRx();

    [GeneratedRegex(@"^(?i)(unins\d*|uninstall|UnityCrashHandler\d*|CrashReportClient|CrashSender\d*|CrashHandler\d*|.*CrashDumper.*|crashpad_handler|BugSplat.*|BsSndRpt\d*|F10|UE4PrereqSetup.*|UEPrereqSetup.*|DXSETUP|dxwebsetup|vc_redist.*|vcredist.*|dotnet.*|oalinst|PhysX.*|EasyAntiCheat.*|EAAntiCheat.*|EOSBootstrapper.*|BEService.*|BattlEye.*|QuickSFV|Verify.*|LanguageSelector|Launcher_helper|ActivationUI|Touchup|Cleanup|CaptiveAppEntry|SaveConverter|ShaderConverter|PeacockPatcher|PATCH|Setup|setup_.*|hlds|vconsole2|worldbuilder|Rockstar-Games-Launcher|Social-Club-Setup|SierraUp|Join_by_IP|lithtechdev|NolfServ|NOLF2Srv|NOLFTools.*|FRED2.*|qtfred.*|ProtoInput.*|EasyHook.*|Nucleus\.IJ.*|cnc-ddraw.*|dgVoodooCpl|IPXConfig|elementviewer|hammer|hammerplusplus|hlmv|hlfaceposer|studiomdl|vrad.*|vvis.*|vbsp.*|bspzip|captioncompiler|dcsetup|wmad|logagent|_wmanscp|DEdit|FxED|lipcompiler|LithRez|LTC|LTDMTest|ModelEdit|Model_Packer|RenderStylesEditor|RenderStylesViewer|RenderStyle_Packer|TSCompiler|WaveEdit|WinLTC|winpacker)\.exe$")]
    private static partial Regex HelperOrRedistExeRx();

    [GeneratedRegex(@"(?i)\.(part\d+|7z|zip|rar)$")]
    private static partial Regex ArchiveTrailingExtRx();

    [GeneratedRegex(@"(?i)[._\- ]+(v?\d+(\.\d+)+|fitgirl.*|dodi.*|steamrip.*|repack.*|multi\d+.*|x64|win64)$")]
    private static partial Regex RepackVersionSuffixRx();

    [GeneratedRegex(@"^root_(\d+)/(.+)$")]
    private static partial Regex SaveSnapshotRootEntryRx();

    [GeneratedRegex(@"<br\s*/?>|</li>|</p>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlLineBreakTagRx();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlAnyTagRx();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRx();

    [GeneratedRegex(@"(?:Storage|Hard Drive|Disk Space)\s*:\s*(\d+(?:\.\d+)?)\s*(GB|MB)", RegexOptions.IgnoreCase)]
    private static partial Regex SysReqStorageRx();

    [GeneratedRegex(@"Memory\s*:\s*(\d+)\s*GB", RegexOptions.IgnoreCase)]
    private static partial Regex SysReqRamRx();
}
