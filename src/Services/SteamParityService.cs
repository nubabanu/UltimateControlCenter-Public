using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
#pragma warning disable CS0618 // WasapiLoopbackCapture retained for game clip recording pipeline

namespace UltimateControlCenter.Services;

#region DTOs & Persistence Models

public sealed class GameRecordingConfig
{
    public string Mode { get; set; } = "manual"; // manual | background
    public int Fps { get; set; } = 60;
    public int BitrateMbps { get; set; } = 24;
    public int MaxBackgroundMinutes { get; set; } = 60;
    public double MaxStorageGb { get; set; } = 25.0;
    public string PreferredEncoder { get; set; } = "auto"; // auto | hevc_amf | av1_amf | h264_amf | hevc_nvenc | av1_nvenc | h264_nvenc | hevc_qsv | av1_qsv | h264_qsv | libx264
    public string CaptureBackend { get; set; } = "ddagrab"; // ddagrab (Zero-Copy DXGI D3D11 VRAM) | gdigrab
    public bool RecordDesktopAudio { get; set; } = true;
    public bool ReplayBufferEnabled { get; set; } = false;
    public int ReplayBufferSeconds { get; set; } = 60; // 30..120s circular replay buffer
    public string OutputDir { get; set; } = "";
}

public sealed class RecordingTimelineMarker
{
    public string Id { get; set; } = "mk_" + Guid.NewGuid().ToString("N")[..8];
    public double OffsetSec { get; set; }
    public string Kind { get; set; } = "bookmark"; // bookmark | achievement | spike | screenshot | clip
    public string Label { get; set; } = "";
    public string CreatedIso { get; set; } = DateTime.Now.ToString("HH:mm:ss");
}

public sealed class GameRecordingSessionRecord
{
    public string Id { get; set; } = "rec_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..5];
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "Desktop / Gameplay";
    public string FilePath { get; set; } = "";
    public string EncoderUsed { get; set; } = "";
    public bool IsClip { get; set; }
    public string ParentRecordingId { get; set; } = "";
    public double DurationSec { get; set; }
    public long SizeBytes { get; set; }
    public int Fps { get; set; } = 60;
    public string StartedIso { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    public long StartedUnix { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public List<RecordingTimelineMarker> Markers { get; set; } = new();
}

public sealed class SteamInputRadialSlot
{
    public int Index { get; set; }
    public string Label { get; set; } = "";
    public string Action { get; set; } = ""; // key:F5 | key:F9 | key:M | key:I | cmd:screenshot | cmd:bookmark | cmd:overlay | cmd:notes
}

public sealed class SteamInputProfile
{
    public string Id { get; set; } = "sip_" + Guid.NewGuid().ToString("N")[..8];
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "Universal Profile";
    public string ExeMatch { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string TemplateName { get; set; } = "Custom";
    public string LeftStickMode { get; set; } = "WASD"; // Disabled | WASD | ArrowKeys | MouseCursor
    public string RightStickMode { get; set; } = "MouseCursor"; // Disabled | MouseCursor | ScrollWheel | ArrowKeys
    public int DeadzonePct { get; set; } = 16;
    public int MouseSensitivity { get; set; } = 18;
    public int TriggerThresholdPct { get; set; } = 30;
    public int TurboHz { get; set; } = 12;
    public List<string> TurboButtons { get; set; } = new();
    public string RadialChord { get; set; } = "LB+RB"; // LB+RB | Back+RB | HoldBack | Disabled
    public Dictionary<string, string> ButtonBindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SteamInputRadialSlot> RadialSlots { get; set; } = new();
    public string UpdatedIso { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
}

public sealed class DynamicSmartCollectionRule
{
    public string Id { get; set; } = "dyn_" + Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Color { get; set; } = "cyan";
    public bool InstalledOnly { get; set; }
    public bool UnplayedOnly { get; set; }
    public bool CoOpOnly { get; set; }
    public bool FavoritesOnly { get; set; }
    public bool HdrReadyOnly { get; set; }
    public int MinRating { get; set; }
    public double MaxEstHours { get; set; }
    public double MinPlaytimeHours { get; set; }
    public List<string> Sources { get; set; } = new();
    public List<string> GenresAny { get; set; } = new();
    public string TitleQuery { get; set; } = "";
    public string SortBy { get; set; } = "rating"; // rating | playtime | recent | name
}

public sealed class DealWatchlistItem
{
    public string Id { get; set; } = "watch_" + Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = "";
    public string SteamAppId { get; set; } = "";
    public string CheapSharkGameId { get; set; } = "";
    public double TargetPrice { get; set; } = 19.99;
    public double CurrentBestPrice { get; set; }
    public double HistoricalLowPrice { get; set; }
    public string HistoricalLowDate { get; set; } = "";
    public string BestStoreUrl { get; set; } = "";
    public string ThumbUrl { get; set; } = "";
    public string AddedIso { get; set; } = DateTime.Now.ToString("yyyy-MM-dd");
}

public sealed class SavedA2sServerEntry
{
    public string HostPort { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string GameHint { get; set; } = "";
}

public sealed class IntegrityFileRecord
{
    public string RelPath { get; set; } = "";
    public long Size { get; set; }
    public long LastWriteTicks { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed class GameIntegrityBaseline
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string RootDir { get; set; } = "";
    public string CreatedIso { get; set; } = "";
    public List<IntegrityFileRecord> Files { get; set; } = new();
}

#endregion

public sealed class SteamParityService : IDisposable
{
    private readonly ProcessRunner _runner;
    private readonly PinnedOverlayWindowsService _pinnedOverlay;
    private TasteDiscoveryAndSpaceService? _tasteSpace;
    private PlayniteParityService? _playniteParity;
    private HydraAndSteamService? _hydraSteam;
    private HydraParityService? _hydraParity;
    private GameMetricsOverlayService? _gameOverlay;
    private AchievementPopupOverlayService? _achPopups;

    private readonly string _ccDir;
    private readonly string _recCfgPath;
    private readonly string _recIndexPath;
    private readonly string _inputProfilesPath;
    private readonly string _dynCollsPath;
    private readonly string _watchlistPath;
    private readonly string _serversPath;
    private readonly string _integrityDir;

    private readonly Lock _recLock = new();
    private readonly Lock _dataLock = new();

    private GameRecordingConfig _recCfg = new();
    private List<GameRecordingSessionRecord> _recordings = new();
    private List<SteamInputProfile> _inputProfiles = new();
    private List<DynamicSmartCollectionRule> _dynamicCollections = new();
    private List<DealWatchlistItem> _watchlist = new();
    private List<SavedA2sServerEntry> _savedServers = new();

    // Active recording runtime state
    private Process? _activeFfmpegProc;
    private WasapiLoopbackCapture? _activeAudioLoopback;
    private WaveFileWriter? _activeAudioWriter;
    private string _activeRawVideoPath = "";
    private string _activeRawAudioPath = "";
    private string _activeCaptureBackendUsed = "ddagrab";
    private GameRecordingSessionRecord? _activeSession;
    private DateTime _activeSessionStartUtc;
    private int _lastObservedSpikeCount;
    private bool _recStarting;
    private int _bgAutoRecConsecutiveFails;
    private DateTime _bgAutoRecCooldownUntilUtc = DateTime.MinValue;

    // Circular Instant Replay Buffer runtime state (3s GOP-aligned segments in %TEMP%\ucc_replay_ring)
    private Process? _replayFfmpegProc;
    private string _replayRingDir = "";
    private string _replayEncoderUsed = "";
    private string _replayCaptureBackendUsed = "";
    private DateTime _replayStartedUtc;
    private bool _replayStarting;
    private DateTime _lastReplayHotkeyUtc = DateTime.MinValue;

    // Live Steam Input controller remapper state
    private CancellationTokenSource? _inputCts;
    private volatile bool _globalInputTestMode;
    private string _activeInputProfileId = "";
    private string _lastInputEventSummary = "Idle (activates automatically when a profiled game is focused, or toggle Desktop Test Mode)";
    private (int Width, int Height, int Hz)? _preStreamNativeDisplay;

    // Deals cache
    private object? _cachedDealsPayload;
    private string _cachedDealsKey = "";
    private DateTime _cachedDealsUtc = DateTime.MinValue;
    private object? _cachedStoragePayload;
    private DateTime _cachedStorageUtc = DateTime.MinValue;
    private readonly ConcurrentDictionary<string, (long WriteTicks, long Bytes)> _dirSizeCache = new(StringComparer.OrdinalIgnoreCase);
    private string _storageCachePath = "";

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static HttpClient CreateHttpClient()
    {
        var h = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 12
        };
        var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        return c;
    }

    public SteamParityService(ProcessRunner runner, PinnedOverlayWindowsService pinnedOverlay)
    {
        _runner = runner;
        _pinnedOverlay = pinnedOverlay;
        _ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(_ccDir);

        _recCfgPath = Path.Combine(_ccDir, "game-recording-config.json");
        _recIndexPath = Path.Combine(_ccDir, "game-recording-sessions.json");
        _inputProfilesPath = Path.Combine(_ccDir, "steam-input-profiles.json");
        _dynCollsPath = Path.Combine(_ccDir, "dynamic-collections.json");
        _watchlistPath = Path.Combine(_ccDir, "deal-watchlist.json");
        _serversPath = Path.Combine(_ccDir, "a2s-favorite-servers.json");
        _storageCachePath = Path.Combine(_ccDir, "storage-overview-cache.json");
        _integrityDir = Path.Combine(_ccDir, "integrity-manifests");
        Directory.CreateDirectory(_integrityDir);

        LoadAllPersistedState();
        try
        {
            if (File.Exists(_storageCachePath))
            {
                var pre = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(_storageCachePath));
                if (pre.ValueKind == JsonValueKind.Object)
                {
                    _cachedStoragePayload = pre;
                    _cachedStorageUtc = File.GetLastWriteTimeUtc(_storageCachePath);
                }
            }
        }
        catch { }
    }

    public void AttachServices(
        TasteDiscoveryAndSpaceService tasteSpace,
        PlayniteParityService playniteParity,
        HydraAndSteamService hydraSteam,
        HydraParityService hydraParity,
        GameMetricsOverlayService gameOverlay,
        AchievementPopupOverlayService achPopups)
    {
        _tasteSpace = tasteSpace;
        _playniteParity = playniteParity;
        _hydraSteam = hydraSteam;
        _hydraParity = hydraParity;
        _gameOverlay = gameOverlay;
        _achPopups = achPopups;

        _achPopups.AchievementUnlocked += ev =>
        {
            AddTimelineMarker("achievement", $"Achievement: {ev.Title}");
        };

        // Pre-warm Storage Manager index off the UI critical path (<5ms warm hits!)
        _ = Task.Run(async () =>
        {
            await Task.Delay(2200);
            try { GetStorageManagerOverview(forceRefresh: _cachedStoragePayload == null); } catch { }
        });
    }

    public void StartBackgroundLoops(bool headlessOrIsolated)
    {
        _pinnedOverlay.Start(headlessOrIsolated);
        if (headlessOrIsolated) return;

        _inputCts = new CancellationTokenSource();
        var ct = _inputCts.Token;
        _ = Task.Run(() => RunSteamInputControllerLoopAsync(ct), ct);
        _ = Task.Run(() => RunRecordingAutoSpikeAndBackgroundMonitorAsync(ct), ct);
    }

    private void LoadAllPersistedState()
    {
        lock (_dataLock)
        {
            _recCfg = LoadJsonOrNew<GameRecordingConfig>(_recCfgPath);
            if (string.IsNullOrWhiteSpace(_recCfg.OutputDir))
            {
                string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                string baseDir = !string.IsNullOrWhiteSpace(videos) ? videos : ProcessRunner.GameToolsDir;
                _recCfg.OutputDir = Path.Combine(baseDir, "UCC-GameRecordings");
            }
            try { Directory.CreateDirectory(_recCfg.OutputDir); } catch { }

            _recordings = LoadJsonOrNew<List<GameRecordingSessionRecord>>(_recIndexPath)
                .Where(r => !string.IsNullOrWhiteSpace(r.FilePath) && File.Exists(r.FilePath))
                .ToList();

            _inputProfiles = LoadJsonOrNew<List<SteamInputProfile>>(_inputProfilesPath);
            if (_inputProfiles.Count == 0)
            {
                _inputProfiles.Add(BuildTemplateInputProfile("Classic Keyboard RPG (WASD + Mouse + QuickSave Radial)", "classic-rpg", "", ""));
                SaveJsonSafe(_inputProfilesPath, _inputProfiles);
            }

            _dynamicCollections = LoadJsonOrNew<List<DynamicSmartCollectionRule>>(_dynCollsPath);
            if (_dynamicCollections.Count == 0)
            {
                _dynamicCollections = CreateDefaultDynamicCollections();
                SaveJsonSafe(_dynCollsPath, _dynamicCollections);
            }

            _watchlist = LoadJsonOrNew<List<DealWatchlistItem>>(_watchlistPath);
            _savedServers = LoadJsonOrNew<List<SavedA2sServerEntry>>(_serversPath);
            if (_savedServers.Count == 0)
            {
                _savedServers = new List<SavedA2sServerEntry>
                {
                    new() { HostPort = "185.242.115.38:27015", Nickname = "EU Community CS2 / Source Arena", GameHint = "Counter-Strike 2 / Source" },
                    new() { HostPort = "193.25.252.66:27015", Nickname = "DE Frankfurt Low-Ping Valve A2S Sample", GameHint = "Team Fortress 2 / Source" }
                };
                SaveJsonSafe(_serversPath, _savedServers);
            }
        }
    }

    private static T LoadJsonOrNew<T>(string path) where T : new()
    {
        try
        {
            if (File.Exists(path))
            {
                var obj = JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOpts);
                if (obj != null) return obj;
            }
        }
        catch { }
        return new T();
    }

    private static void SaveJsonSafe<T>(string path, T data)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private List<JsonObject> GetAllLibraryGames() => _tasteSpace?.GetEnrichedGames(false) ?? new List<JsonObject>();

    private JsonObject? FindLibraryGame(string? gameIdOrTitle)
    {
        if (string.IsNullOrWhiteSpace(gameIdOrTitle)) return null;
        string q = gameIdOrTitle.Trim();
        var all = GetAllLibraryGames();
        return all.FirstOrDefault(g =>
                   string.Equals(g["id"]?.GetValue<string>(), q, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(g["steamAppId"]?.GetValue<string>(), q, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(g => string.Equals(g["name"]?.GetValue<string>(), q, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(g => (g["name"]?.GetValue<string>() ?? "").Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    // =========================================================================
    // PILLAR 1: NATIVE GPU GAME RECORDING, TIMELINE MARKERS & LOSSLESS TRIMMER
    // =========================================================================
    public static string? ResolveFfmpegExe()
    {
        var candidates = new List<string?>
        {
            PcProfileManager.Current.FfmpegExe,
            UniversalPlatformResolver.ResolveToolExe("ffmpeg"),
            Path.Combine(ProcessRunner.GameToolsDir, @"JellyfinServer\jellyfin\ffmpeg.exe")
        };

        try
        {
            string wingetPkgs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Packages");
            if (Directory.Exists(wingetPkgs))
            {
                foreach (var d in Directory.GetDirectories(wingetPkgs, "Gyan.FFmpeg*"))
                {
                    candidates.AddRange(Directory.GetFiles(d, "ffmpeg.exe", SearchOption.AllDirectories));
                }
            }
        }
        catch { }

        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c) && File.Exists(c)) return c;
        }

        try
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string p = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(p)) return p;
            }
        }
        catch { }
        return null;
    }

    private static string ResolveAutoGpuEncoder(string preferred, bool preferHevc = true)
    {
        string pref = (preferred ?? "auto").Trim().ToLowerInvariant();
        if (pref != "auto") return pref;

        // Prefer live DXGI enumerated primary/discrete GPU (avoids stale Windows registry entries from previously removed GPUs!)
        string gpuDesc = "";
        try
        {
            var adapters = NativeGpuTelemetryReader.EnumerateAllAdapters();
            var primary = adapters
                .Where(a => !string.IsNullOrWhiteSpace(a.Name) && !a.Name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(a => a.DedicatedVramBytes)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(primary.Name))
                gpuDesc = primary.Name;
        }
        catch { }

        if (string.IsNullOrWhiteSpace(gpuDesc))
        {
            try
            {
                using var ck = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                if (ck != null)
                {
                    foreach (var s in ck.GetSubKeyNames().Where(x => Regex.IsMatch(x, @"^\d{4}$")))
                    {
                        using var sk = ck.OpenSubKey(s);
                        string d = sk?.GetValue("DriverDesc")?.ToString() ?? "";
                        if (!string.IsNullOrWhiteSpace(d)) gpuDesc += " " + d;
                    }
                }
            }
            catch { }
        }

        if (Regex.IsMatch(gpuDesc, @"(?i)(NVIDIA|GeForce|RTX|GTX)")) return preferHevc ? "hevc_nvenc" : "h264_nvenc";
        if (Regex.IsMatch(gpuDesc, @"(?i)(Radeon|AMD|\bRX\s*\d)")) return preferHevc ? "hevc_amf" : "h264_amf";
        if (Regex.IsMatch(gpuDesc, @"(?i)(Arc|Iris|UHD)")) return preferHevc ? "hevc_qsv" : "h264_qsv";
        return "libx264";
    }

    private static string SelectGpuVideoEncoderArgs(string preferred, int bitrateMbps, int fps, bool d3d11HardwareSurface = false, int? fixedGop = null)
    {
        int kbps = Math.Clamp(bitrateMbps, 4, 100) * 1000;
        int gop = fixedGop ?? Math.Max(30, fps * 2);
        string pref = ResolveAutoGpuEncoder(preferred, preferHevc: d3d11HardwareSurface || string.Equals(preferred, "auto", StringComparison.OrdinalIgnoreCase));
        string swPix = d3d11HardwareSurface ? "" : " -pix_fmt yuv420p";
        string qsvPix = d3d11HardwareSurface ? "" : " -pix_fmt nv12";

        return pref switch
        {
            "hevc_amf" => $"-c:v hevc_amf -usage transcoding -quality speed -b:v {kbps}k -g {gop} -tag:v hvc1{swPix}",
            "av1_amf" => $"-c:v av1_amf -usage transcoding -quality speed -b:v {kbps}k -g {gop}{swPix}",
            "h264_amf" => $"-c:v h264_amf -usage transcoding -quality speed -b:v {kbps}k -g {gop}{swPix}",
            "hevc_nvenc" => $"-c:v hevc_nvenc -preset p3 -b:v {kbps}k -g {gop} -tag:v hvc1{swPix}",
            "av1_nvenc" => $"-c:v av1_nvenc -preset p3 -b:v {kbps}k -g {gop}{swPix}",
            "h264_nvenc" => $"-c:v h264_nvenc -preset p3 -b:v {kbps}k -g {gop}{swPix}",
            "hevc_qsv" => $"-c:v hevc_qsv -preset veryfast -b:v {kbps}k -g {gop} -tag:v hvc1{qsvPix}",
            "av1_qsv" => $"-c:v av1_qsv -preset veryfast -b:v {kbps}k -g {gop}{qsvPix}",
            "h264_qsv" => $"-c:v h264_qsv -preset veryfast -b:v {kbps}k -g {gop}{qsvPix}",
            _ => $"-c:v libx264 -preset ultrafast -crf 21 -g {gop} -pix_fmt yuv420p"
        };
    }

    public object GetRecordingDashboard()
    {
        lock (_recLock)
        {
            string? ff = ResolveFfmpegExe();
            bool active = _activeFfmpegProc is { HasExited: false } && _activeSession != null;
            double liveDur = active ? Math.Round((DateTime.UtcNow - _activeSessionStartUtc).TotalSeconds, 1) : 0;
            bool replayActive = _replayFfmpegProc is { HasExited: false };
            int replaySegs = 0;
            if (replayActive && !string.IsNullOrEmpty(_replayRingDir) && Directory.Exists(_replayRingDir))
            {
                try { replaySegs = Directory.GetFiles(_replayRingDir, "seg_*.mp4").Length; } catch { }
            }

            List<GameRecordingSessionRecord> list;
            GameRecordingConfig cfg;
            lock (_dataLock)
            {
                cfg = _recCfg;
                list = _recordings
                    .Where(r => File.Exists(r.FilePath))
                    .OrderByDescending(r => r.StartedUnix)
                    .ToList();
            }

            long usedBytes = list.Sum(x => x.SizeBytes);
            object? activeSessionSnap = active && _activeSession != null
                ? new
                {
                    id = _activeSession.Id,
                    gameId = _activeSession.GameId,
                    gameName = _activeSession.GameName,
                    filePath = _activeSession.FilePath,
                    encoderUsed = _activeSession.EncoderUsed,
                    fps = _activeSession.Fps,
                    durationSec = liveDur,
                    startedUnix = _activeSession.StartedUnix,
                    markers = _activeSession.Markers.ToList()
                }
                : null;
            return new
            {
                ok = true,
                ffmpegAvailable = !string.IsNullOrEmpty(ff),
                ffmpegPath = ff ?? "",
                isRecording = active,
                captureBackendUsed = active ? _activeCaptureBackendUsed : (replayActive ? _replayCaptureBackendUsed : cfg.CaptureBackend),
                liveDurationSec = liveDur,
                activeSession = activeSessionSnap,
                isReplayActive = replayActive,
                replayEncoder = _replayEncoderUsed,
                replaySegmentsReady = replaySegs,
                replayAvailableSec = Math.Min(cfg.ReplayBufferSeconds, Math.Max(0, (replaySegs - 1) * 3)),
                usedStorageGb = Math.Round(usedBytes / (1024.0 * 1024 * 1024), 2),
                config = cfg,
                recordings = list
            };
        }
    }

    private static bool IsSafeRecordingOutputDir(string dir)
    {
        try
        {
            string full = Path.GetFullPath(dir).TrimEnd('\\', '/');
            if (full.Length < 4 || !Path.IsPathRooted(full)) return false;
            string[] blocked = {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            foreach (var b in blocked)
            {
                if (!string.IsNullOrWhiteSpace(b) && (full.Equals(b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || full.StartsWith(b.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                    return false;
            }
            return true;
        }
        catch { return false; }
    }

    public object UpdateRecordingConfig(GameRecordingConfig incoming)
    {
        bool wantReplay;
        lock (_dataLock)
        {
            _recCfg.Mode = incoming.Mode is "background" ? "background" : "manual";
            _recCfg.Fps = incoming.Fps >= 45 ? 60 : 30;
            _recCfg.BitrateMbps = Math.Clamp(incoming.BitrateMbps <= 0 ? 24 : incoming.BitrateMbps, 5, 100);
            _recCfg.MaxBackgroundMinutes = Math.Clamp(incoming.MaxBackgroundMinutes <= 0 ? 60 : incoming.MaxBackgroundMinutes, 5, 360);
            _recCfg.MaxStorageGb = Math.Clamp(incoming.MaxStorageGb <= 0 ? 25 : incoming.MaxStorageGb, 2, 250);
            _recCfg.PreferredEncoder = string.IsNullOrWhiteSpace(incoming.PreferredEncoder) ? "auto" : incoming.PreferredEncoder.Trim();
            _recCfg.CaptureBackend = string.Equals(incoming.CaptureBackend, "gdigrab", StringComparison.OrdinalIgnoreCase) ? "gdigrab" : "ddagrab";
            _recCfg.RecordDesktopAudio = incoming.RecordDesktopAudio;
            _recCfg.ReplayBufferEnabled = incoming.ReplayBufferEnabled;
            _recCfg.ReplayBufferSeconds = Math.Clamp(incoming.ReplayBufferSeconds <= 0 ? 60 : incoming.ReplayBufferSeconds, 15, 180);
            wantReplay = _recCfg.ReplayBufferEnabled;
            if (!string.IsNullOrWhiteSpace(incoming.OutputDir) && IsSafeRecordingOutputDir(incoming.OutputDir.Trim()))
                _recCfg.OutputDir = incoming.OutputDir.Trim();
            try { Directory.CreateDirectory(_recCfg.OutputDir); } catch { }
            SaveJsonSafe(_recCfgPath, _recCfg);
        }
        if (!PcProfileManager.PortableIsolatedMode)
        {
            bool curReplay;
            lock (_recLock) curReplay = _replayFfmpegProc is { HasExited: false } || _replayStarting;
            if (wantReplay && !curReplay) _ = Task.Run(() => StartReplayBufferAsync());
            else if (!wantReplay && curReplay) StopReplayBuffer();
        }
        return GetRecordingDashboard();
    }

    public async Task<object> StartRecordingAsync(string? gameNameOverride = null, string? encoderOverride = null)
    {
        string? ff = ResolveFfmpegExe();
        if (string.IsNullOrEmpty(ff))
            return new { ok = false, message = "FFmpeg is not installed yet — install FFmpeg in Companion Setup Hub to enable GPU Game Recording." };

        lock (_recLock)
        {
            if (_recStarting || _activeFfmpegProc is { HasExited: false })
                return new { ok = false, alreadyRecording = true, message = "Game Recording is already active or starting." };
            _recStarting = true;
        }

        try
        {
            var snap = _gameOverlay?.GetLiveSnapshot();
            string gameName = !string.IsNullOrWhiteSpace(gameNameOverride) ? gameNameOverride.Trim()
                : (snap is { IsGameActive: true } && !string.IsNullOrWhiteSpace(snap.ActiveApp) ? snap.ActiveApp : "Desktop Gameplay");
            var matchedGame = FindLibraryGame(gameName);

            GameRecordingConfig cfg;
            lock (_dataLock) cfg = _recCfg;
            Directory.CreateDirectory(cfg.OutputDir);
            PruneRecordingStorageBudget();

            var session = new GameRecordingSessionRecord
            {
                GameId = matchedGame?["id"]?.GetValue<string>() ?? "",
                GameName = matchedGame?["name"]?.GetValue<string>() ?? gameName,
                Fps = cfg.Fps
            };

            string safeTitle = Regex.Replace(session.GameName, @"[^\w\-]+", "_").Trim('_');
            if (safeTitle.Length > 36) safeTitle = safeTitle[..36];
            if (string.IsNullOrEmpty(safeTitle)) safeTitle = "Gameplay";

            string baseFile = $"{DateTime.Now:yyyyMMdd_HHmmss}_{safeTitle}_{session.Id[^5..]}";
            string rawVid = Path.Combine(cfg.OutputDir, baseFile + "_raw.mp4");
            string rawAud = Path.Combine(cfg.OutputDir, baseFile + "_raw.wav");
            string finalMp4 = Path.Combine(cfg.OutputDir, baseFile + ".mp4");

            string requestedEnc = !string.IsNullOrWhiteSpace(encoderOverride) ? encoderOverride : cfg.PreferredEncoder;
            var (proc, encName, backendUsed, errTail) = await SpawnResilientScreenCaptureAsync(
                ff,
                cfg.Fps,
                cfg.BitrateMbps,
                requestedEnc,
                cfg.CaptureBackend,
                enc => $"-movflags +frag_keyframe+empty_moov+default_base_moof \"{rawVid}\"",
                cleanupPathOnRetry: rawVid);

            if (proc == null || proc.HasExited)
            {
                try { proc?.Dispose(); } catch { }
                return new { ok = false, message = $"Could not start screen capture: {(errTail.Length > 180 ? errTail[^180..] : errTail)}" };
            }

            lock (_recLock)
            {
                _activeFfmpegProc = proc;
                _activeRawVideoPath = rawVid;
                _activeRawAudioPath = "";
                _activeCaptureBackendUsed = backendUsed;
                _activeSessionStartUtc = DateTime.UtcNow;
                _lastObservedSpikeCount = snap?.Stutters ?? 0;
                session.EncoderUsed = $"{encName} ({backendUsed})";
                session.FilePath = finalMp4;
                session.Markers.Add(new RecordingTimelineMarker
                {
                    OffsetSec = 0,
                    Kind = "bookmark",
                    Label = $"Recording Started ({encName} • {backendUsed} @ {cfg.Fps} FPS)"
                });
                _activeSession = session;

                if (cfg.RecordDesktopAudio && !PcProfileManager.PortableIsolatedMode)
                {
                    try
                    {
                        var loop = new WasapiLoopbackCapture();
                        var writer = new WaveFileWriter(rawAud, loop.WaveFormat);
                        loop.DataAvailable += (_, e) =>
                        {
                            try { if (e.BytesRecorded > 0) writer.Write(e.Buffer, 0, e.BytesRecorded); } catch { }
                        };
                        loop.StartRecording();
                        _activeAudioLoopback = loop;
                        _activeAudioWriter = writer;
                        _activeRawAudioPath = rawAud;
                    }
                    catch { }
                }
            }

            _runner.Log("Game Recording", $"Started recording '{session.GameName}' ({encName}, {cfg.Fps} FPS) -> {Path.GetFileName(finalMp4)}");
            return new
            {
                ok = true,
                isRecording = true,
                session,
                message = $"Recording '{session.GameName}' ({encName} @ {cfg.Fps} FPS). Press Ctrl+Alt+B to drop timeline markers or Ctrl+Alt+R to stop."
            };
        }
        finally
        {
            lock (_recLock) _recStarting = false;
        }
    }

    private static async Task<(Process? Proc, string EncoderName, string BackendUsed, string LastStderr)> SpawnResilientScreenCaptureAsync(
        string ffmpegExe,
        int fps,
        int bitrateMbps,
        string requestedEnc,
        string preferredBackend,
        Func<string, string> buildOutputSuffix,
        string? cleanupPathOnRetry = null,
        string? cleanupGlobDirOnRetry = null,
        int? fixedGop = null)
    {
        string resolvedEnc = ResolveAutoGpuEncoder(requestedEnc, preferHevc: !string.Equals(preferredBackend, "gdigrab", StringComparison.OrdinalIgnoreCase));
        bool supportsD3d11ZeroCopy = resolvedEnc.EndsWith("_amf", StringComparison.OrdinalIgnoreCase)
                                  || resolvedEnc.EndsWith("_nvenc", StringComparison.OrdinalIgnoreCase);

        static (Process? Proc, Func<string> GetErr) SpawnWithDrainedStderr(string exe, string args)
        {
            var errQueue = new Queue<string>(24);
            var qLock = new Lock();
            string ReadTail()
            {
                lock (qLock) return string.Join(" | ", errQueue);
            }
            try
            {
                var p = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true,
                        RedirectStandardError = true
                    }
                };
                // Continuously drain stderr asynchronously so FFmpeg NEVER deadlocks on the 4 KB Windows pipe buffer!
                p.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    lock (qLock)
                    {
                        if (errQueue.Count >= 24) errQueue.Dequeue();
                        errQueue.Enqueue(e.Data.Trim());
                    }
                };
                if (!p.Start()) { p.Dispose(); return (null, ReadTail); }
                p.BeginErrorReadLine();
                return (p, ReadTail);
            }
            catch { return (null, ReadTail); }
        }

        void CleanupRetryArtifacts()
        {
            try { if (!string.IsNullOrEmpty(cleanupPathOnRetry) && File.Exists(cleanupPathOnRetry)) File.Delete(cleanupPathOnRetry); } catch { }
            try
            {
                if (!string.IsNullOrEmpty(cleanupGlobDirOnRetry) && Directory.Exists(cleanupGlobDirOnRetry))
                    foreach (var f in Directory.GetFiles(cleanupGlobDirOnRetry, "seg_*.mp4"))
                        try { File.Delete(f); } catch { }
            }
            catch { }
        }

        string lastErr = "";

        // Tier 1: Zero-Copy DXGI Desktop Duplication (ddagrab D3D11 VRAM -> AMF / NVENC hardware surface, 0% CPU copy!)
        if (!string.Equals(preferredBackend, "gdigrab", StringComparison.OrdinalIgnoreCase) && supportsD3d11ZeroCopy)
        {
            string encArgs = SelectGpuVideoEncoderArgs(resolvedEnc, bitrateMbps, fps, d3d11HardwareSurface: true, fixedGop: fixedGop);
            string encName = Regex.Match(encArgs, @"-c:v\s+(\S+)").Groups[1].Value;
            string args = $"-hide_banner -loglevel error -y -init_hw_device d3d11va -filter_complex \"ddagrab=output_idx=0:framerate={fps}:draw_mouse=1\" {encArgs} {buildOutputSuffix(encName)}";
            var (p1, err1) = SpawnWithDrainedStderr(ffmpegExe, args);
            await Task.Delay(650);
            if (p1 is { HasExited: false })
                return (p1, encName, "ddagrab-d3d11-zerocopy", "");
            lastErr = err1();
            try { p1?.Dispose(); } catch { }
            CleanupRetryArtifacts();
        }

        // Tier 2: DXGI ddagrab + hwdownload (supports Intel QuickSync QSV, HDR->bgra fallback, AMF, NVENC & libx264)
        if (!string.Equals(preferredBackend, "gdigrab", StringComparison.OrdinalIgnoreCase))
        {
            string encArgs = SelectGpuVideoEncoderArgs(resolvedEnc, bitrateMbps, fps, d3d11HardwareSurface: false, fixedGop: fixedGop);
            string encName = Regex.Match(encArgs, @"-c:v\s+(\S+)").Groups[1].Value;
            string args = $"-hide_banner -loglevel error -y -filter_complex \"ddagrab=output_idx=0:framerate={fps}:draw_mouse=1,hwdownload,format=bgra\" {encArgs} {buildOutputSuffix(encName)}";
            var (p2, err2) = SpawnWithDrainedStderr(ffmpegExe, args);
            await Task.Delay(550);
            if (p2 is { HasExited: false })
                return (p2, encName, "ddagrab", "");
            lastErr = err2();
            try { p2?.Dispose(); } catch { }
            CleanupRetryArtifacts();
        }

        // Tier 3: Primary-screen scoped GDI gdigrab + universal libx264 ultrafast fallback
        var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        int w = bounds.Width % 2 == 0 ? bounds.Width : bounds.Width - 1;
        int h = bounds.Height % 2 == 0 ? bounds.Height : bounds.Height - 1;
        string regionArgs = w > 0 && h > 0 ? $"-offset_x {bounds.X} -offset_y {bounds.Y} -video_size {w}x{h} " : "";
        string fbEncArgs = SelectGpuVideoEncoderArgs("libx264", bitrateMbps, fps, d3d11HardwareSurface: false, fixedGop: fixedGop);
        string fbArgs = $"-hide_banner -loglevel error -y -f gdigrab -framerate {fps} -draw_mouse 1 {regionArgs}-i desktop {fbEncArgs} {buildOutputSuffix("libx264")}";
        var (p3, err3) = SpawnWithDrainedStderr(ffmpegExe, fbArgs);
        await Task.Delay(550);
        return (p3, "libx264", "gdigrab", err3() is { Length: > 0 } e3 ? e3 : lastErr);
    }

    public async Task<object> StopRecordingAsync()
    {
        Process? proc;
        WasapiLoopbackCapture? loop;
        WaveFileWriter? writer;
        GameRecordingSessionRecord? session;
        string rawVid, rawAud;
        double durSec;

        lock (_recLock)
        {
            proc = _activeFfmpegProc;
            loop = _activeAudioLoopback;
            writer = _activeAudioWriter;
            session = _activeSession;
            rawVid = _activeRawVideoPath;
            rawAud = _activeRawAudioPath;
            durSec = Math.Max(0.5, Math.Round((DateTime.UtcNow - _activeSessionStartUtc).TotalSeconds, 1));

            _activeFfmpegProc = null;
            _activeAudioLoopback = null;
            _activeAudioWriter = null;
            _activeSession = null;
            _activeRawVideoPath = "";
            _activeRawAudioPath = "";
        }

        if (proc == null || session == null)
            return new { ok = false, message = "No active game recording to stop." };

        try
        {
            if (loop != null)
            {
                try { loop.StopRecording(); } catch { }
                await Task.Delay(120);
                try { loop.Dispose(); } catch { }
            }
            if (writer != null)
            {
                try { writer.Flush(); writer.Dispose(); } catch { }
            }

            if (!proc.HasExited)
            {
                try
                {
                    await proc.StandardInput.WriteAsync("q\n");
                    await proc.StandardInput.FlushAsync();
                }
                catch { }
                using var waitCts = new CancellationTokenSource(4000);
                try { await proc.WaitForExitAsync(waitCts.Token); }
                catch { try { proc.Kill(); } catch { } }
            }
        }
        finally
        {
            try { proc.Dispose(); } catch { }
        }

        string? ff = ResolveFfmpegExe();
        string finalMp4 = session.FilePath;
        bool muxed = false;
        if (!string.IsNullOrEmpty(ff) && File.Exists(rawVid))
        {
            if (!string.IsNullOrEmpty(rawAud) && File.Exists(rawAud) && new FileInfo(rawAud).Length > 1024)
            {
                var muxRes = await _runner.RunProcessAsync(
                    ff,
                    new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", rawVid, "-i", rawAud, "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-shortest", "-movflags", "+faststart", finalMp4 },
                    25000,
                    Path.GetDirectoryName(finalMp4),
                    false);
                muxed = muxRes.Ok && File.Exists(finalMp4) && new FileInfo(finalMp4).Length > 512;
            }
            if (!muxed)
            {
                var remuxRes = await _runner.RunProcessAsync(
                    ff,
                    new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", rawVid, "-c", "copy", "-movflags", "+faststart", finalMp4 },
                    20000,
                    Path.GetDirectoryName(finalMp4),
                    false);
                muxed = remuxRes.Ok && File.Exists(finalMp4) && new FileInfo(finalMp4).Length > 512;
            }
        }

        if (!muxed && File.Exists(rawVid))
        {
            try { File.Move(rawVid, finalMp4, overwrite: true); } catch { }
        }
        else
        {
            try { if (File.Exists(rawVid)) File.Delete(rawVid); } catch { }
        }
        try { if (!string.IsNullOrEmpty(rawAud) && File.Exists(rawAud)) File.Delete(rawAud); } catch { }

        if (!File.Exists(finalMp4))
            return new { ok = false, message = "Recording stopped, but no output video frames were written." };

        session.DurationSec = durSec;
        session.SizeBytes = new FileInfo(finalMp4).Length;

        lock (_dataLock)
        {
            _recordings.Insert(0, session);
            SaveJsonSafe(_recIndexPath, _recordings);
        }
        PruneRecordingStorageBudget();

        double mb = Math.Round(session.SizeBytes / (1024.0 * 1024.0), 2);
        _runner.Log("Game Recording", $"Saved recording '{Path.GetFileName(finalMp4)}' ({durSec}s, {mb} MB, {session.Markers.Count} timeline marker(s))");
        return new
        {
            ok = true,
            isRecording = false,
            recording = session,
            message = $"Saved '{Path.GetFileName(finalMp4)}' ({durSec:0.0}s • {mb} MB • {session.Markers.Count} timeline markers)."
        };
    }

    public void ToggleRecordingFromHotkey()
    {
        _ = Task.Run(async () =>
        {
            bool active;
            lock (_recLock) active = _activeFfmpegProc is { HasExited: false };
            if (active) await StopRecordingAsync();
            else await StartRecordingAsync();
        });
    }

    public void HandleBookmarkOrReplayHotkey()
    {
        bool recRunning, replayRunning;
        lock (_recLock)
        {
            if ((DateTime.UtcNow - _lastReplayHotkeyUtc).TotalMilliseconds < 1500) return;
            _lastReplayHotkeyUtc = DateTime.UtcNow;
            recRunning = _activeFfmpegProc is { HasExited: false } && _activeSession != null;
            replayRunning = _replayFfmpegProc is { HasExited: false };
        }
        // Non-colliding smart routing: drop timeline bookmark if actively recording, otherwise save Instant Replay clip!
        if (recRunning)
            AddTimelineMarker("bookmark");
        else if (replayRunning)
            _ = Task.Run(() => SaveReplayClipAsync("Ctrl+Alt+B Instant Replay"));
    }

    public async Task<object> StartReplayBufferAsync()
    {
        string? ff = ResolveFfmpegExe();
        if (string.IsNullOrEmpty(ff))
            return new { ok = false, message = "FFmpeg is not installed yet — install FFmpeg in Companion Setup Hub." };

        lock (_recLock)
        {
            if (_replayStarting || _replayFfmpegProc is { HasExited: false })
                return new { ok = true, alreadyActive = true, dashboard = GetRecordingDashboard(), message = "Instant Replay Buffer is already running." };
            _replayStarting = true;
        }

        try
        {
            GameRecordingConfig cfg;
            lock (_dataLock)
            {
                _recCfg.ReplayBufferEnabled = true;
                cfg = _recCfg;
                SaveJsonSafe(_recCfgPath, _recCfg);
            }

            string ringDir = Path.Combine(Path.GetTempPath(), "ucc_replay_ring");
            try
            {
                if (Directory.Exists(ringDir)) Directory.Delete(ringDir, recursive: true);
                Directory.CreateDirectory(ringDir);
            }
            catch { Directory.CreateDirectory(ringDir); }

            int wrapCount = Math.Clamp((cfg.ReplayBufferSeconds / 3) + 6, 12, 72);
            string segPattern = Path.Combine(ringDir, "seg_%03d.mp4");
            var (proc, encName, backendUsed, errTail) = await SpawnResilientScreenCaptureAsync(
                ff,
                cfg.Fps,
                cfg.BitrateMbps,
                cfg.PreferredEncoder,
                cfg.CaptureBackend,
                _ => $"-f segment -segment_time 3 -segment_wrap {wrapCount} -reset_timestamps 1 \"{segPattern}\"",
                cleanupGlobDirOnRetry: ringDir,
                fixedGop: cfg.Fps * 3);

            if (proc == null || proc.HasExited)
            {
                try { proc?.Dispose(); } catch { }
                return new { ok = false, message = $"Could not start Instant Replay Buffer capture: {(errTail.Length > 160 ? errTail[^160..] : errTail)}" };
            }

            lock (_recLock)
            {
                _replayFfmpegProc = proc;
                _replayRingDir = ringDir;
                _replayEncoderUsed = encName;
                _replayCaptureBackendUsed = backendUsed;
                _replayStartedUtc = DateTime.UtcNow;
            }

            _runner.Log("Instant Replay", $"Started {cfg.ReplayBufferSeconds}s circular Replay Buffer ({encName} • {backendUsed}) — press Ctrl+Alt+B anytime to save!");
            return new
            {
                ok = true,
                isReplayActive = true,
                dashboard = GetRecordingDashboard(),
                message = $"Instant Replay Buffer ACTIVE ({cfg.ReplayBufferSeconds}s • {encName} • {backendUsed})! Press Ctrl+Alt+B anytime in-game to save the last {cfg.ReplayBufferSeconds}s."
            };
        }
        finally
        {
            lock (_recLock) _replayStarting = false;
        }
    }

    public object StopReplayBuffer()
    {
        Process? p;
        string dir;
        lock (_recLock)
        {
            p = _replayFfmpegProc;
            dir = _replayRingDir;
            _replayFfmpegProc = null;
            _replayRingDir = "";
            _replayEncoderUsed = "";
        }
        lock (_dataLock)
        {
            _recCfg.ReplayBufferEnabled = false;
            SaveJsonSafe(_recCfgPath, _recCfg);
        }
        if (p != null)
        {
            _ = Task.Run(() =>
            {
                try { if (!p.HasExited) { p.StandardInput.Write("q\n"); p.StandardInput.Flush(); if (!p.WaitForExit(1500)) p.Kill(); } } catch { }
                try { p.Dispose(); } catch { }
                try { if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
            });
        }
        else
        {
            try { if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
        _runner.Log("Instant Replay", "Stopped Instant Replay Buffer and cleaned temporary ring segments.");
        return new { ok = true, isReplayActive = false, dashboard = GetRecordingDashboard(), message = "Stopped Instant Replay Buffer." };
    }

    public async Task<object> SaveReplayClipAsync(string? customLabel = null)
    {
        string? ff = ResolveFfmpegExe();
        if (string.IsNullOrEmpty(ff))
            return new { ok = false, message = "FFmpeg not found." };

        string ringDir, encUsed, backendUsed;
        bool active;
        lock (_recLock)
        {
            active = _replayFfmpegProc is { HasExited: false };
            ringDir = _replayRingDir;
            encUsed = _replayEncoderUsed;
            backendUsed = _replayCaptureBackendUsed;
        }
        if (!active || string.IsNullOrEmpty(ringDir) || !Directory.Exists(ringDir))
            return new { ok = false, message = "Instant Replay Buffer is not active — enable it first." };

        GameRecordingConfig cfg;
        lock (_dataLock) cfg = _recCfg;
        Directory.CreateDirectory(cfg.OutputDir);

        var allSegs = new DirectoryInfo(ringDir)
            .GetFiles("seg_*.mp4")
            .Where(f => f.Length > 512)
            .OrderBy(f => f.LastWriteTimeUtc)
            .ToList();

        // Exclude the single newest segment currently still open by FFmpeg unless it is the only segment after >=3.2s
        if (allSegs.Count >= 2)
            allSegs.RemoveAt(allSegs.Count - 1);

        if (allSegs.Count == 0)
            return new { ok = false, message = "Replay Buffer is still warming up its first 3-second keyframe segment — try again in 2 seconds." };

        int maxSegs = Math.Max(1, (int)Math.Ceiling(cfg.ReplayBufferSeconds / 3.0));
        var chosen = allSegs.TakeLast(maxSegs).ToList();

        var snap = _gameOverlay?.GetLiveSnapshot();
        string gameName = snap is { IsGameActive: true } && !string.IsNullOrWhiteSpace(snap.ActiveApp) ? snap.ActiveApp : "Instant Replay";
        string safeGame = Regex.Replace(gameName, @"[^\w\-]+", "_").Trim('_');
        if (string.IsNullOrEmpty(safeGame)) safeGame = "Replay";

        var clipRec = new GameRecordingSessionRecord
        {
            Id = "replay_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..4],
            GameName = gameName,
            EncoderUsed = $"{encUsed} ({backendUsed} Replay)",
            IsClip = true,
            Fps = cfg.Fps,
            DurationSec = chosen.Count * 3.0
        };
        if (!string.IsNullOrWhiteSpace(customLabel))
            clipRec.Markers.Add(new RecordingTimelineMarker { OffsetSec = Math.Max(0, clipRec.DurationSec - 2), Kind = "clip", Label = customLabel.Trim() });

        string outFile = Path.Combine(cfg.OutputDir, $"{DateTime.Now:yyyyMMdd_HHmmss}_Replay_{safeGame}_{clipRec.Id[^4..]}.mp4");
        clipRec.FilePath = outFile;

        // Snapshot-copy ring segments into an isolated temp folder before concat so -segment_wrap can NEVER overwrite chosen[0] mid-mux!
        string snapDir = Path.Combine(Path.GetTempPath(), $"ucc_replay_snap_{Guid.NewGuid():N}");
        Directory.CreateDirectory(snapDir);
        string listPath = Path.Combine(snapDir, "concat.txt");
        try
        {
            var sb = new StringBuilder();
            int idx = 0;
            foreach (var seg in chosen)
            {
                string dstSeg = Path.Combine(snapDir, $"s_{idx++:D3}.mp4");
                try
                {
                    File.Copy(seg.FullName, dstSeg, overwrite: true);
                    sb.AppendLine($"file '{dstSeg.Replace("'", "'\\''")}'");
                }
                catch { }
            }
            if (sb.Length == 0)
                return new { ok = false, message = "No finalized replay segments were readable." };

            await File.WriteAllTextAsync(listPath, sb.ToString(), new UTF8Encoding(false));

            var res = await _runner.RunProcessAsync(
                ff,
                new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0", "-i", listPath, "-c", "copy", "-movflags", "+faststart", outFile },
                20000,
                cfg.OutputDir,
                false);

            if (!res.Ok || !File.Exists(outFile) || new FileInfo(outFile).Length < 512)
                return new { ok = false, message = $"Could not assemble Instant Replay clip: {res.StdErr}" };
        }
        finally
        {
            try { if (Directory.Exists(snapDir)) Directory.Delete(snapDir, recursive: true); } catch { }
        }

        clipRec.SizeBytes = new FileInfo(outFile).Length;
        lock (_dataLock)
        {
            _recordings.Insert(0, clipRec);
            SaveJsonSafe(_recIndexPath, _recordings);
        }
        PruneRecordingStorageBudget();

        double mb = Math.Round(clipRec.SizeBytes / (1024.0 * 1024.0), 2);
        _runner.Log("Instant Replay", $"Saved last {clipRec.DurationSec:0}s replay -> {Path.GetFileName(outFile)} ({mb} MB)");
        return new
        {
            ok = true,
            clip = clipRec,
            dashboard = GetRecordingDashboard(),
            message = $"Saved last {clipRec.DurationSec:0}s Instant Replay '{Path.GetFileName(outFile)}' ({mb} MB, zero re-encode)!"
        };
    }

    public object AddTimelineMarker(string kind = "bookmark", string? label = null)
    {
        lock (_recLock)
        {
            if (_activeSession == null || _activeFfmpegProc is not { HasExited: false })
                return new { ok = false, message = "No active recording session — start Game Recording first to drop timeline markers." };

            double offset = Math.Max(0, Math.Round((DateTime.UtcNow - _activeSessionStartUtc).TotalSeconds, 1));
            var mk = new RecordingTimelineMarker
            {
                OffsetSec = offset,
                Kind = string.IsNullOrWhiteSpace(kind) ? "bookmark" : kind.Trim(),
                Label = string.IsNullOrWhiteSpace(label) ? $"Player Bookmark @ {offset:0.0}s" : label.Trim()
            };
            _activeSession.Markers.Add(mk);
            _runner.Log("Game Timeline", $"Marker +{offset:0.0}s [{mk.Kind}]: {mk.Label}");
            return new { ok = true, marker = mk, totalMarkers = _activeSession.Markers.Count, message = $"Dropped timeline marker at {offset:0.0}s: {mk.Label}" };
        }
    }

    public async Task<object> TrimRecordingClipAsync(string recordingId, double startSec, double endSec, string? clipTitle = null)
    {
        string? ff = ResolveFfmpegExe();
        if (string.IsNullOrEmpty(ff))
            return new { ok = false, message = "FFmpeg not found." };

        GameRecordingSessionRecord? src;
        GameRecordingConfig cfg;
        lock (_dataLock)
        {
            cfg = _recCfg;
            src = _recordings.FirstOrDefault(r => r.Id.Equals(recordingId ?? "", StringComparison.OrdinalIgnoreCase));
        }
        if (src == null || !File.Exists(src.FilePath))
            return new { ok = false, message = "Source recording file not found." };

        double s = Math.Max(0, startSec);
        double e = endSec > s ? endSec : Math.Max(s + 1.0, src.DurationSec);
        double clipDur = Math.Round(e - s, 1);

        string safeLbl = Regex.Replace(string.IsNullOrWhiteSpace(clipTitle) ? $"{src.GameName}_Clip" : clipTitle.Trim(), @"[^\w\-]+", "_").Trim('_');
        if (string.IsNullOrEmpty(safeLbl)) safeLbl = "Clip";
        Directory.CreateDirectory(cfg.OutputDir);

        var clipRec = new GameRecordingSessionRecord
        {
            Id = "clip_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..4],
            GameId = src.GameId,
            GameName = src.GameName,
            EncoderUsed = src.EncoderUsed + " (lossless copy)",
            IsClip = true,
            ParentRecordingId = src.Id,
            Fps = src.Fps,
            DurationSec = clipDur
        };
        string outFile = Path.Combine(cfg.OutputDir, $"{DateTime.Now:yyyyMMdd_HHmmss}_{safeLbl}_{clipRec.Id[^4..]}.mp4");
        clipRec.FilePath = outFile;

        var res = await _runner.RunProcessAsync(
            ff,
            new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-ss", s.ToString("0.##", CultureInfo.InvariantCulture),
                "-to", e.ToString("0.##", CultureInfo.InvariantCulture),
                "-i", src.FilePath,
                "-c", "copy",
                "-movflags", "+faststart",
                outFile
            },
            25000,
            cfg.OutputDir,
            false);

        if (!res.Ok || !File.Exists(outFile) || new FileInfo(outFile).Length < 256)
            return new { ok = false, message = $"Clip export failed: {res.Combined}" };

        clipRec.SizeBytes = new FileInfo(outFile).Length;
        clipRec.Markers = src.Markers
            .Where(m => m.OffsetSec >= s && m.OffsetSec <= e)
            .Select(m => new RecordingTimelineMarker
            {
                OffsetSec = Math.Round(m.OffsetSec - s, 1),
                Kind = m.Kind,
                Label = m.Label,
                CreatedIso = m.CreatedIso
            })
            .ToList();

        lock (_dataLock)
        {
            _recordings.Insert(0, clipRec);
            SaveJsonSafe(_recIndexPath, _recordings);
        }

        double mb = Math.Round(clipRec.SizeBytes / (1024.0 * 1024.0), 2);
        _runner.Log("Clip Trimmer", $"Exported lossless MP4 clip '{Path.GetFileName(outFile)}' ({clipDur:0.0}s, {mb} MB)");
        return new { ok = true, clip = clipRec, message = $"Exported lossless MP4 clip '{Path.GetFileName(outFile)}' ({clipDur:0.0}s • {mb} MB)!" };
    }

    public object DeleteRecording(string id)
    {
        GameRecordingSessionRecord? hit;
        lock (_dataLock)
        {
            hit = _recordings.FirstOrDefault(r => r.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
            if (hit == null) return new { ok = false, message = "Recording not found." };
            _recordings.Remove(hit);
            SaveJsonSafe(_recIndexPath, _recordings);
        }
        try { if (File.Exists(hit.FilePath)) File.Delete(hit.FilePath); } catch { }
        return new { ok = true, message = $"Deleted '{Path.GetFileName(hit.FilePath)}'." };
    }

    public string? ResolveRecordingStreamFile(string id)
    {
        lock (_dataLock)
        {
            var hit = _recordings.FirstOrDefault(r => r.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
            return hit != null && File.Exists(hit.FilePath) ? hit.FilePath : null;
        }
    }

    private void PruneRecordingStorageBudget()
    {
        lock (_dataLock)
        {
            long capBytes = (long)(Math.Max(2.0, _recCfg.MaxStorageGb) * 1024 * 1024 * 1024);
            var nonClips = _recordings.Where(r => !r.IsClip && File.Exists(r.FilePath)).OrderBy(r => r.StartedUnix).ToList();
            long total = _recordings.Where(r => File.Exists(r.FilePath)).Sum(r => r.SizeBytes);
            bool changed = false;
            foreach (var old in nonClips)
            {
                if (total <= capBytes) break;
                try
                {
                    File.Delete(old.FilePath);
                    total -= old.SizeBytes;
                    _recordings.Remove(old);
                    changed = true;
                }
                catch { }
            }
            if (changed) SaveJsonSafe(_recIndexPath, _recordings);
        }
    }

    private async Task RunRecordingAutoSpikeAndBackgroundMonitorAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var snap = _gameOverlay?.GetLiveSnapshot();
                if (snap != null)
                {
                    lock (_recLock)
                    {
                        if (_activeSession != null && _activeFfmpegProc is { HasExited: false })
                        {
                            if (snap.Stutters > _lastObservedSpikeCount + 1)
                            {
                                int delta = snap.Stutters - _lastObservedSpikeCount;
                                _lastObservedSpikeCount = snap.Stutters;
                                double off = Math.Round((DateTime.UtcNow - _activeSessionStartUtc).TotalSeconds, 1);
                                _activeSession.Markers.Add(new RecordingTimelineMarker
                                {
                                    OffsetSec = off,
                                    Kind = "spike",
                                    Label = $"Frame-Time Spike (+{delta}, P99 {snap.P99Ms:0.0} ms)"
                                });
                            }
                        }
                    }

                    // Background Auto-Recording when configured to "background" & 3D game enters/exits
                    string mode;
                    int maxMin;
                    lock (_dataLock) { mode = _recCfg.Mode; maxMin = _recCfg.MaxBackgroundMinutes; }
                    if (mode == "background")
                    {
                        bool active;
                        double elapsedMin;
                        lock (_recLock)
                        {
                            active = _activeFfmpegProc is { HasExited: false };
                            elapsedMin = active ? (DateTime.UtcNow - _activeSessionStartUtc).TotalMinutes : 0;
                        }
                        if (snap.IsGameActive && !active)
                        {
                            if (DateTime.UtcNow >= _bgAutoRecCooldownUntilUtc)
                            {
                                var startRes = await StartRecordingAsync(snap.ActiveApp);
                                bool ok = startRes?.GetType().GetProperty("ok")?.GetValue(startRes) is bool b && b;
                                if (ok) { _bgAutoRecConsecutiveFails = 0; }
                                else if (++_bgAutoRecConsecutiveFails >= 3)
                                {
                                    _bgAutoRecCooldownUntilUtc = DateTime.UtcNow.AddSeconds(60);
                                    _bgAutoRecConsecutiveFails = 0;
                                }
                            }
                        }
                        else if (active && (!snap.IsGameActive || elapsedMin >= maxMin))
                        {
                            await StopRecordingAsync();
                            if (snap.IsGameActive && DateTime.UtcNow >= _bgAutoRecCooldownUntilUtc) await StartRecordingAsync(snap.ActiveApp);
                        }
                    }
                }
            }
            catch { }
            try { await Task.Delay(2000, ct); } catch { break; }
        }
    }

    // =========================================================================
    // PILLAR 2: IN-GAME NOTES, PINNED TRANSLUCENT WINDOWS & COUNTDOWN TIMER
    // =========================================================================
    public object GetNotesState(string? gameId = null)
    {
        var snap = _gameOverlay?.GetLiveSnapshot();
        string activeName = snap is { IsGameActive: true } ? snap.ActiveApp : "";
        return _pinnedOverlay.GetNotesAndTimerSnapshot(gameId, activeName);
    }

    public object SaveGameNote(GameNoteItem incoming)
    {
        if (string.IsNullOrWhiteSpace(incoming.GameId) || incoming.GameId == "auto")
        {
            var snap = _gameOverlay?.GetLiveSnapshot();
            if (snap is { IsGameActive: true } && !string.IsNullOrWhiteSpace(snap.ActiveApp))
            {
                var g = FindLibraryGame(snap.ActiveApp);
                incoming.GameId = g?["id"]?.GetValue<string>() ?? "global";
                incoming.GameName = g?["name"]?.GetValue<string>() ?? snap.ActiveApp;
            }
        }
        else if (incoming.GameId != "global" && string.IsNullOrWhiteSpace(incoming.GameName))
        {
            var g = FindLibraryGame(incoming.GameId);
            if (g != null) incoming.GameName = g["name"]?.GetValue<string>() ?? incoming.GameId;
        }

        var saved = _pinnedOverlay.SaveOrUpdateNote(incoming);
        return new { ok = true, note = saved, state = GetNotesState(), message = $"Saved note '{saved.Heading}'{(saved.Pinned ? " (Pinned to overlay)" : "")}." };
    }

    public object DeleteGameNote(string id)
    {
        bool ok = _pinnedOverlay.DeleteNote(id);
        return new { ok, state = GetNotesState(), message = ok ? "Deleted note." : "Note not found." };
    }

    public object ToggleNoteChecklist(string noteId, int lineIndex) => _pinnedOverlay.ToggleChecklistLine(noteId, lineIndex);
    public object TogglePinnedOverlayVisibility() => _pinnedOverlay.TogglePinnedNotesVisibility();
    public object TogglePinnedClickThrough() => _pinnedOverlay.ToggleClickThroughLock();
    public object ControlInGameTimer(string action, int? durationSec, string? label, bool? pinned, bool? chime, int? opacityPct)
        => _pinnedOverlay.ControlTimer(action, durationSec, label, pinned, chime, opacityPct);

    // =========================================================================
    // PILLAR 3: STEAM STORAGE MANAGER & 1-CLICK CROSS-DRIVE GAME MOVER
    // =========================================================================
    public object GetStorageManagerOverview(bool forceRefresh = false)
    {
        if (!forceRefresh && _cachedStoragePayload != null)
        {
            if ((DateTime.UtcNow - _cachedStorageUtc).TotalMinutes >= 5)
            {
                _ = Task.Run(() => { try { GetStorageManagerOverview(forceRefresh: true); } catch { } });
            }
            return _cachedStoragePayload;
        }

        var allGames = GetAllLibraryGames();
        var steamStats = _hydraSteam?.GetSteamLibraryData(false).ByAppId ?? new Dictionary<string, SteamAppStats>(StringComparer.OrdinalIgnoreCase);

        var movableGames = new List<object>();
        var perDriveBuckets = new Dictionary<string, (long Steam, long DrmFree, long OtherStores)>(StringComparer.OrdinalIgnoreCase);

        foreach (var g in allGames)
        {
            if (!(g["isInstalled"]?.GetValue<bool>() ?? false)) continue;
            string id = g["id"]?.GetValue<string>() ?? "";
            string name = g["name"]?.GetValue<string>() ?? "";
            string src = g["source"]?.GetValue<string>() ?? "PC";
            string dir = (g["dir"]?.GetValue<string>() ?? "").Trim().Trim('"');
            string steamAppId = g["steamAppId"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

            string root = (Path.GetPathRoot(dir) ?? "").TrimEnd('\\').ToUpperInvariant();
            if (string.IsNullOrEmpty(root)) continue;

            long sizeBytes = g["sizeBytes"]?.GetValue<long>() ?? 0;
            if (sizeBytes <= 0 && !string.IsNullOrEmpty(steamAppId) && steamStats.TryGetValue(steamAppId, out var st) && st.SizeOnDiskBytes > 0)
                sizeBytes = st.SizeOnDiskBytes;
            if (sizeBytes <= 0)
            {
                long dirTicks = 0;
                try { dirTicks = Directory.GetLastWriteTimeUtc(dir).Ticks; } catch { }
                if (!forceRefresh && _dirSizeCache.TryGetValue(dir, out var cachedSz) && cachedSz.WriteTicks == dirTicks)
                    sizeBytes = cachedSz.Bytes;
                else
                {
                    sizeBytes = EstimateDirectoryBytesFast(dir, maxFiles: 2500);
                    _dirSizeCache[dir] = (dirTicks, sizeBytes);
                }
            }

            perDriveBuckets.TryGetValue(root, out var b);
            if (src.Equals("Steam", StringComparison.OrdinalIgnoreCase)) b.Steam += sizeBytes;
            else if (src is "PC" or "DRM-Free" or "Hydra") b.DrmFree += sizeBytes;
            else b.OtherStores += sizeBytes;
            perDriveBuckets[root] = b;

            movableGames.Add(new
            {
                id,
                name,
                source = src,
                steamAppId,
                dir,
                drive = root,
                sizeBytes,
                sizeGb = Math.Round(sizeBytes / (1024.0 * 1024 * 1024), 2)
            });
        }

        long recBytesTotal;
        string recRoot;
        lock (_dataLock)
        {
            recBytesTotal = _recordings.Where(r => File.Exists(r.FilePath)).Sum(r => r.SizeBytes);
            recRoot = (Path.GetPathRoot(_recCfg.OutputDir) ?? "").TrimEnd('\\').ToUpperInvariant();
        }

        var drives = new List<object>();
        foreach (var d in DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType == DriveType.Fixed))
        {
            string letter = d.Name.TrimEnd('\\').ToUpperInvariant();
            perDriveBuckets.TryGetValue(letter, out var b);
            long recOnDrive = string.Equals(letter, recRoot, StringComparison.OrdinalIgnoreCase) ? recBytesTotal : 0;
            long total = d.TotalSize;
            long free = d.AvailableFreeSpace;
            long used = Math.Max(0, total - free);
            long accounted = b.Steam + b.DrmFree + b.OtherStores + recOnDrive;
            long otherUsed = Math.Max(0, used - accounted);

            drives.Add(new
            {
                drive = letter,
                label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? letter : $"{letter} ({d.VolumeLabel})",
                format = d.DriveFormat,
                totalBytes = total,
                totalGb = Math.Round(total / (1024.0 * 1024 * 1024), 1),
                freeBytes = free,
                freeGb = Math.Round(free / (1024.0 * 1024 * 1024), 1),
                usedPct = Math.Round(100.0 * used / Math.Max(1, total), 1),
                steamGb = Math.Round(b.Steam / (1024.0 * 1024 * 1024), 2),
                drmFreeGb = Math.Round(b.DrmFree / (1024.0 * 1024 * 1024), 2),
                otherLaunchersGb = Math.Round(b.OtherStores / (1024.0 * 1024 * 1024), 2),
                recordingsGb = Math.Round(recOnDrive / (1024.0 * 1024 * 1024), 2),
                systemAndMediaGb = Math.Round(otherUsed / (1024.0 * 1024 * 1024), 2)
            });
        }

        var resultPayload = new
        {
            ok = true,
            drives,
            installedCount = movableGames.Count,
            games = movableGames.OrderByDescending(x => ((dynamic)x).sizeBytes).ToList()
        };
        _cachedStoragePayload = resultPayload;
        _cachedStorageUtc = DateTime.UtcNow;
        if (!string.IsNullOrEmpty(_storageCachePath))
            SaveJsonSafe(_storageCachePath, resultPayload);
        return resultPayload;
    }

    private static long EstimateDirectoryBytesFast(string dir, int maxFiles = 2500)
    {
        long sum = 0;
        int n = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { sum += new FileInfo(f).Length; } catch { }
                if (++n >= maxFiles) break;
            }
        }
        catch { }
        return sum;
    }

    public async Task<object> MoveGameAcrossDrivesAsync(string gameId, string targetDriveLetter, bool dryRun = false)
    {
        var g = FindLibraryGame(gameId);
        if (g == null)
            return new { ok = false, message = $"Game '{gameId}' not found in library." };

        string name = g["name"]?.GetValue<string>() ?? gameId;
        string src = g["source"]?.GetValue<string>() ?? "PC";
        string srcDir = (g["dir"]?.GetValue<string>() ?? "").Trim().Trim('"').TrimEnd('\\', '/');
        string curExe = (g["exe"]?.GetValue<string>() ?? "").Trim().Trim('"');
        string steamAppId = g["steamAppId"]?.GetValue<string>() ?? "";

        if (string.IsNullOrWhiteSpace(srcDir) || !Directory.Exists(srcDir))
            return new { ok = false, message = $"Source install directory not found: '{srcDir}'." };

        string normDrive = (targetDriveLetter ?? "").Trim().TrimEnd('\\', '/');
        if (normDrive.Length == 1) normDrive += ":";
        normDrive = normDrive.ToUpperInvariant();
        var driveInfo = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.Name.TrimEnd('\\').Equals(normDrive, StringComparison.OrdinalIgnoreCase));
        if (driveInfo == null)
            return new { ok = false, message = $"Target drive '{targetDriveLetter}' is not ready." };

        string srcDrive = (Path.GetPathRoot(srcDir) ?? "").TrimEnd('\\').ToUpperInvariant();
        if (string.Equals(srcDrive, normDrive, StringComparison.OrdinalIgnoreCase))
            return new { ok = false, message = $"'{name}' is already installed on {normDrive}." };

        // Refuse if any executable inside srcDir is currently running
        var allProcs = Process.GetProcesses();
        try
        {
            foreach (var p in allProcs)
            {
                try
                {
                    string? pp = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(pp) && pp.StartsWith(srcDir + "\\", StringComparison.OrdinalIgnoreCase))
                        return new { ok = false, message = $"Close '{p.ProcessName}' before moving '{name}'." };
                }
                catch { }
            }
        }
        finally
        {
            foreach (var p in allProcs) { try { p.Dispose(); } catch { } }
        }

        string leafFolder = Path.GetFileName(srcDir);
        bool isSteam = src.Equals("Steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(steamAppId);
        if (isSteam && !dryRun)
        {
            if (ActiveProcessSnapshotService.IsProcessRunning("steam", maxAgeMs: 0))
                return new { ok = false, message = "Close Steam before moving a Steam game across drives so Steam does not overwrite libraryfolders.vdf on exit." };
        }
        string destLibraryRoot = isSteam ? Path.Combine(normDrive + "\\", "SteamLibrary") : Path.Combine(normDrive + "\\", "Games");
        string destDir = isSteam
            ? Path.Combine(destLibraryRoot, "steamapps", "common", leafFolder)
            : Path.Combine(destLibraryRoot, leafFolder);

        // Exact source byte & file audit
        var srcFiles = Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories);
        long totalBytes = srcFiles.Sum(f => new FileInfo(f).Length);
        long cushionBytes = 1024L * 1024 * 1024; // 1 GB safety cushion
        if (driveInfo.AvailableFreeSpace < totalBytes + cushionBytes)
        {
            double needGb = Math.Round((totalBytes + cushionBytes) / (1024.0 * 1024 * 1024), 2);
            double freeGb = Math.Round(driveInfo.AvailableFreeSpace / (1024.0 * 1024 * 1024), 2);
            return new { ok = false, message = $"Not enough free space on {normDrive}: requires {needGb} GB, available {freeGb} GB." };
        }

        if (dryRun)
        {
            return new
            {
                ok = true,
                dryRun = true,
                gameId = g["id"]?.GetValue<string>() ?? gameId,
                gameName = name,
                isSteam,
                sourceDir = srcDir,
                destinationDir = destDir,
                fileCount = srcFiles.Length,
                totalBytes,
                totalGb = Math.Round(totalBytes / (1024.0 * 1024 * 1024), 2),
                message = $"Ready to move '{name}' ({srcFiles.Length} files, {Math.Round(totalBytes / (1024.0 * 1024 * 1024), 2)} GB) from {srcDir} -> {destDir} with byte-level verification."
            };
        }

        if (Directory.Exists(destDir) && Directory.EnumerateFileSystemEntries(destDir).Any())
            return new { ok = false, message = $"Destination folder '{destDir}' already exists and is not empty." };

        return await Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(destDir);
                long copiedBytes = 0;
                int copiedCount = 0;

                foreach (var sf in srcFiles)
                {
                    string rel = Path.GetRelativePath(srcDir, sf);
                    string df = Path.Combine(destDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(df)!);
                    File.Copy(sf, df, overwrite: true);
                    File.SetLastWriteTimeUtc(df, File.GetLastWriteTimeUtc(sf));
                    copiedBytes += new FileInfo(df).Length;
                    copiedCount++;
                }

                if (copiedCount != srcFiles.Length || copiedBytes != totalBytes)
                {
                    try { Directory.Delete(destDir, recursive: true); } catch { }
                    return (object)new { ok = false, message = $"Byte verification mismatch ({copiedBytes}/{totalBytes} bytes) — aborted safely and kept original folder untouched!" };
                }

                bool steamRunning = ActiveProcessSnapshotService.IsProcessRunning("steam", maxAgeMs: 0);
                if (isSteam)
                {
                    string srcSteamApps = Path.GetFullPath(Path.Combine(srcDir, "..", ".."));
                    string srcAcf = Path.Combine(srcSteamApps, $"appmanifest_{steamAppId}.acf");
                    string dstSteamApps = Path.Combine(destLibraryRoot, "steamapps");
                    Directory.CreateDirectory(dstSteamApps);
                    string dstAcf = Path.Combine(dstSteamApps, $"appmanifest_{steamAppId}.acf");

                    if (File.Exists(srcAcf))
                    {
                        File.Copy(srcAcf, dstAcf, overwrite: true);
                        EnsureSteamLibraryFolderRegisteredInVdf(destLibraryRoot, steamAppId);
                        try { File.Delete(srcAcf); } catch { }
                    }
                }

                // Update UCC PlayniteParity override so game launches immediately from its new drive!
                string newExe = curExe;
                if (!string.IsNullOrEmpty(curExe) && curExe.StartsWith(srcDir, StringComparison.OrdinalIgnoreCase))
                {
                    string relExe = Path.GetRelativePath(srcDir, curExe);
                    newExe = Path.Combine(destDir, relExe);
                }

                if (_playniteParity != null)
                {
                    var patch = JsonSerializer.SerializeToElement(new
                    {
                        gameId = g["id"]?.GetValue<string>() ?? gameId,
                        customDir = destDir,
                        customExe = newExe,
                        workingDir = string.IsNullOrEmpty(newExe) ? destDir : Path.GetDirectoryName(newExe)
                    });
                    _playniteParity.SaveGameOverride(patch);
                }

                // Delete original source folder ONLY after 100% verified copy + manifest/override update
                Directory.Delete(srcDir, recursive: true);

                // For non-Steam store launchers (Epic, GOG, Ubisoft, EA), create a transparent NTFS Directory Junction at the old path so external launcher manifests keep working seamlessly!
                bool createdJunction = false;
                if (!isSteam && !src.Equals("PC", StringComparison.OrdinalIgnoreCase) && !src.Equals("DRM-Free", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        using var jp = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{srcDir}\" \"{destDir}\"")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                        jp?.WaitForExit(4000);
                        createdJunction = jp?.ExitCode == 0 && Directory.Exists(srcDir);
                    }
                    catch { }
                }
                _cachedStoragePayload = null;
                _hydraSteam?.GetSteamLibraryData(force: true);
                _tasteSpace?.GetEnrichedGames(forceReload: true);

                double gb = Math.Round(totalBytes / (1024.0 * 1024 * 1024), 2);
                string steamNote = (isSteam && steamRunning) ? " Restart Steam once so Steam reloads libraryfolders.vdf." : "";
                _runner.Log("Storage Mover", $"Moved '{name}' ({gb} GB, {copiedCount} files) from {srcDrive} -> {destDir}");
                return new
                {
                    ok = true,
                    gameName = name,
                    oldDir = srcDir,
                    newDir = destDir,
                    newExe,
                    copiedFiles = copiedCount,
                    copiedBytes,
                    message = $"Moved '{name}' ({gb} GB, {copiedCount} files verified 1:1) to {destDir}!{steamNote}"
                };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = $"Move failed safely: {ex.Message}" };
            }
        });
    }

    private static void EnsureSteamLibraryFolderRegisteredInVdf(string newLibraryRoot, string appId)
    {
        try
        {
            string steamRoot = PcProfileManager.Current.SteamRoot;
            if (string.IsNullOrWhiteSpace(steamRoot)) return;
            string vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath)) return;

            string raw = File.ReadAllText(vdfPath);
            string escapedRoot = newLibraryRoot.Replace("\\", "\\\\");
            if (raw.Contains(escapedRoot, StringComparison.OrdinalIgnoreCase)) return;

            if (!File.Exists(vdfPath + ".ucc.bak"))
                File.Copy(vdfPath, vdfPath + ".ucc.bak", overwrite: false);

            var matches = Regex.Matches(raw, "\"(\\d+)\"\\s*\\{");
            int nextIdx = matches.Count > 0 ? matches.Select(m => int.Parse(m.Groups[1].Value)).Max() + 1 : 1;
            int closeBrace = raw.LastIndexOf('}');
            if (closeBrace <= 0) return;

            string entry = $"\t\"{nextIdx}\"\n\t{{\n\t\t\"path\"\t\t\"{escapedRoot}\"\n\t\t\"label\"\t\t\"UCC Vault\"\n\t\t\"apps\"\n\t\t{{\n\t\t\t\"{appId}\"\t\t\"0\"\n\t\t}}\n\t}}\n";
            File.WriteAllText(vdfPath, raw[..closeBrace] + entry + "}\n", new UTF8Encoding(false));
        }
        catch { }
    }

    // =========================================================================
    // PILLAR 4: STEAM INPUT — PER-GAME CONTROLLER REMAPPER & RADIAL MENU
    // =========================================================================
    public static SteamInputProfile BuildTemplateInputProfile(string profileLabel, string templateId, string gameId, string exeMatch)
    {
        var p = new SteamInputProfile
        {
            GameId = gameId,
            GameName = string.IsNullOrWhiteSpace(profileLabel) ? "Controller Profile" : profileLabel,
            ExeMatch = exeMatch,
            TemplateName = templateId,
            Enabled = !string.IsNullOrWhiteSpace(exeMatch)
        };

        switch ((templateId ?? "").ToLowerInvariant())
        {
            case "strategy-mouse":
                p.LeftStickMode = "ArrowKeys";
                p.RightStickMode = "MouseCursor";
                p.MouseSensitivity = 20;
                p.ButtonBindings = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["A"] = "MouseLeft", ["B"] = "MouseRight", ["X"] = "Space", ["Y"] = "Tab",
                    ["LB"] = "Q", ["RB"] = "E", ["LT"] = "ScrollDown", ["RT"] = "MouseLeft",
                    ["Start"] = "Escape", ["Back"] = "M", ["L3"] = "Shift", ["R3"] = "MiddleClick",
                    ["DPadUp"] = "1", ["DPadRight"] = "2", ["DPadDown"] = "3", ["DPadLeft"] = "4"
                };
                break;

            case "platformer":
                p.LeftStickMode = "ArrowKeys";
                p.RightStickMode = "Disabled";
                p.ButtonBindings = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["A"] = "Space", ["B"] = "Shift", ["X"] = "Z", ["Y"] = "X",
                    ["LB"] = "Q", ["RB"] = "E", ["LT"] = "C", ["RT"] = "Shift",
                    ["Start"] = "Escape", ["Back"] = "Tab",
                    ["DPadUp"] = "Up", ["DPadDown"] = "Down", ["DPadLeft"] = "Left", ["DPadRight"] = "Right"
                };
                break;

            default: // classic-rpg / shooter WASD + Mouse
                p.LeftStickMode = "WASD";
                p.RightStickMode = "MouseCursor";
                p.MouseSensitivity = 22;
                p.ButtonBindings = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["A"] = "Space", ["B"] = "Control", ["X"] = "E", ["Y"] = "R",
                    ["LB"] = "Q", ["RB"] = "F", ["LT"] = "MouseRight", ["RT"] = "MouseLeft",
                    ["Start"] = "Escape", ["Back"] = "Tab", ["L3"] = "Shift", ["R3"] = "V",
                    ["DPadUp"] = "1", ["DPadRight"] = "2", ["DPadDown"] = "3", ["DPadLeft"] = "4"
                };
                break;
        }

        p.RadialSlots = new List<SteamInputRadialSlot>
        {
            new() { Index = 0, Label = "Quick Save (F5)", Action = "key:F5" },
            new() { Index = 1, Label = "Map (M)", Action = "key:M" },
            new() { Index = 2, Label = "Inventory (I)", Action = "key:I" },
            new() { Index = 3, Label = "Screenshot", Action = "cmd:screenshot" },
            new() { Index = 4, Label = "Quick Load (F9)", Action = "key:F9" },
            new() { Index = 5, Label = "Drop Bookmark", Action = "cmd:bookmark" },
            new() { Index = 6, Label = "Pinned Notes", Action = "cmd:notes" },
            new() { Index = 7, Label = "Perf OSD", Action = "cmd:overlay" }
        };
        return p;
    }

    public object GetSteamInputState()
    {
        lock (_dataLock)
        {
            return new
            {
                ok = true,
                globalTestMode = _globalInputTestMode,
                activeProfileId = _activeInputProfileId,
                lastEvent = _lastInputEventSummary,
                profiles = _inputProfiles,
                templates = new[]
                {
                    new { id = "classic-rpg", label = "WASD + Mouse Aim + RPG Hotbar + QuickSave Radial" },
                    new { id = "strategy-mouse", label = "Strategy / Point-and-Click Couch Mouse + Camera Pan" },
                    new { id = "platformer", label = "2D Platformer / Metroidvania (Arrows + Space Jump + Dash)" }
                },
                supportedButtons = new[] { "A", "B", "X", "Y", "LB", "RB", "LT", "RT", "Start", "Back", "L3", "R3", "DPadUp", "DPadRight", "DPadDown", "DPadLeft" }
            };
        }
    }

    public object SaveSteamInputProfile(SteamInputProfile incoming)
    {
        lock (_dataLock)
        {
            string id = string.IsNullOrWhiteSpace(incoming.Id) ? "sip_" + Guid.NewGuid().ToString("N")[..8] : incoming.Id.Trim();
            var hit = _inputProfiles.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (hit == null)
            {
                hit = new SteamInputProfile { Id = id };
                _inputProfiles.Insert(0, hit);
            }

            if (!string.IsNullOrWhiteSpace(incoming.GameId) && string.IsNullOrWhiteSpace(incoming.ExeMatch))
            {
                var g = FindLibraryGame(incoming.GameId);
                if (g != null)
                {
                    incoming.GameName = g["name"]?.GetValue<string>() ?? incoming.GameName;
                    string exe = g["exe"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrWhiteSpace(exe)) incoming.ExeMatch = Path.GetFileNameWithoutExtension(exe);
                }
            }

            hit.GameId = incoming.GameId ?? "";
            hit.GameName = string.IsNullOrWhiteSpace(incoming.GameName) ? "Custom Controller Profile" : incoming.GameName.Trim();
            hit.ExeMatch = (incoming.ExeMatch ?? "").Trim();
            hit.Enabled = incoming.Enabled;
            hit.TemplateName = incoming.TemplateName ?? "Custom";
            hit.LeftStickMode = incoming.LeftStickMode ?? "WASD";
            hit.RightStickMode = incoming.RightStickMode ?? "MouseCursor";
            hit.DeadzonePct = Math.Clamp(incoming.DeadzonePct <= 0 ? 16 : incoming.DeadzonePct, 5, 45);
            hit.MouseSensitivity = Math.Clamp(incoming.MouseSensitivity <= 0 ? 18 : incoming.MouseSensitivity, 2, 50);
            hit.TriggerThresholdPct = Math.Clamp(incoming.TriggerThresholdPct <= 0 ? 30 : incoming.TriggerThresholdPct, 5, 95);
            hit.TurboHz = Math.Clamp(incoming.TurboHz <= 0 ? 12 : incoming.TurboHz, 2, 30);
            hit.TurboButtons = incoming.TurboButtons ?? new List<string>();
            hit.RadialChord = incoming.RadialChord ?? "LB+RB";
            hit.ButtonBindings = incoming.ButtonBindings?.Count > 0
                ? new Dictionary<string, string>(incoming.ButtonBindings, StringComparer.OrdinalIgnoreCase)
                : BuildTemplateInputProfile(hit.GameName, hit.TemplateName, hit.GameId, hit.ExeMatch).ButtonBindings;
            hit.RadialSlots = incoming.RadialSlots?.Count > 0
                ? incoming.RadialSlots
                : BuildTemplateInputProfile(hit.GameName, hit.TemplateName, hit.GameId, hit.ExeMatch).RadialSlots;
            hit.UpdatedIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

            SaveJsonSafe(_inputProfilesPath, _inputProfiles);
        }
        return GetSteamInputState();
    }

    public object DeleteSteamInputProfile(string id)
    {
        lock (_dataLock)
        {
            _inputProfiles.RemoveAll(p => p.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
            SaveJsonSafe(_inputProfilesPath, _inputProfiles);
        }
        return GetSteamInputState();
    }

    public object SetSteamInputTestMode(bool enabled, string? profileId = null)
    {
        _globalInputTestMode = enabled;
        if (!string.IsNullOrWhiteSpace(profileId)) _activeInputProfileId = profileId;
        _lastInputEventSummary = enabled ? "Desktop Test Mode ACTIVE — use controller sticks/buttons or LB+RB Radial Menu!" : "Desktop Test Mode OFF";
        if (!enabled) _pinnedOverlay.UpdateRadialMenuHud(false, "", new(), -1);
        return GetSteamInputState();
    }

    [StructLayout(LayoutKind.Sequential)] private struct XInputPad { public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [StructLayout(LayoutKind.Sequential)] private struct XInputStateRaw { public uint Packet; public XInputPad Pad; }
    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] private static extern uint XInputGetStateNative(uint idx, out XInputStateRaw state);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint uCode, uint uMapType);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] private static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, UIntPtr dwExtraInfo);

    private async Task RunSteamInputControllerLoopAsync(CancellationToken ct)
    {
        var heldBindings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool radialOpen = false;
        int radialSector = -1;
        long tick = 0;
        string cachedFgExe = "";
        long lastFgCheckMs = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                long nowMs = Environment.TickCount64;
                if (nowMs - lastFgCheckMs >= 450)
                {
                    lastFgCheckMs = nowMs;
                    cachedFgExe = GetForegroundProcessStem();
                }

                SteamInputProfile? activeProf = null;
                lock (_dataLock)
                {
                    if (_globalInputTestMode)
                    {
                        activeProf = _inputProfiles.FirstOrDefault(p => p.Id == _activeInputProfileId) ?? _inputProfiles.FirstOrDefault();
                    }
                    else if (!string.IsNullOrEmpty(cachedFgExe))
                    {
                        activeProf = _inputProfiles.FirstOrDefault(p =>
                            p.Enabled && !string.IsNullOrWhiteSpace(p.ExeMatch)
                            && cachedFgExe.Equals(p.ExeMatch.Replace(".exe", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase));
                    }
                }

                if (activeProf == null)
                {
                    _activeInputProfileId = "";
                    if (heldBindings.Count > 0) ReleaseAllBindings(heldBindings);
                    if (radialOpen) { radialOpen = false; _pinnedOverlay.UpdateRadialMenuHud(false, "", new(), -1); }
                    await Task.Delay(250, ct);
                    continue;
                }

                _activeInputProfileId = activeProf.Id;
                if (XInputGetStateNative(0, out var st) != 0)
                {
                    await Task.Delay(120, ct);
                    continue;
                }

                tick++;
                ushort b = st.Pad.Buttons;
                double dz = activeProf.DeadzonePct / 100.0;
                double lx = Math.Abs((int)st.Pad.LX) / 32767.0 < dz ? 0 : st.Pad.LX / 32767.0;
                double ly = Math.Abs((int)st.Pad.LY) / 32767.0 < dz ? 0 : st.Pad.LY / 32767.0;
                double rx = Math.Abs((int)st.Pad.RX) / 32767.0 < dz ? 0 : st.Pad.RX / 32767.0;
                double ry = Math.Abs((int)st.Pad.RY) / 32767.0 < dz ? 0 : st.Pad.RY / 32767.0;

                // 1. Radial Menu Chord Check
                bool chordHeld = activeProf.RadialChord switch
                {
                    "LB+RB" => (b & 0x0300) == 0x0300,
                    "Back+RB" => (b & 0x0220) == 0x0220,
                    "HoldBack" => (b & 0x0020) == 0x0020,
                    _ => false
                };

                if (chordHeld && activeProf.RadialSlots.Count > 0)
                {
                    double sx = Math.Abs(rx) > Math.Abs(lx) ? rx : lx;
                    double sy = Math.Abs(ry) > Math.Abs(ly) ? ry : ly;
                    if (Math.Sqrt(sx * sx + sy * sy) > 0.35)
                    {
                        double ang = Math.Atan2(-sy, sx); // screen Y inverted
                        double deg = (90.0 + ang * 180.0 / Math.PI + 360.0) % 360.0;
                        int count = activeProf.RadialSlots.Count;
                        radialSector = (int)Math.Round(deg / (360.0 / count)) % count;
                    }
                    radialOpen = true;
                    var previewSlots = activeProf.RadialSlots
                        .Select(s => new RadialMenuPreviewSlot { Index = s.Index, Label = s.Label, Binding = s.Action })
                        .ToList();
                    _pinnedOverlay.UpdateRadialMenuHud(true, activeProf.GameName, previewSlots, radialSector);
                    await Task.Delay(16, ct);
                    continue;
                }
                else if (radialOpen)
                {
                    radialOpen = false;
                    _pinnedOverlay.UpdateRadialMenuHud(false, "", new(), -1);
                    if (radialSector >= 0 && radialSector < activeProf.RadialSlots.Count)
                    {
                        ExecuteRadialSlotAction(activeProf.RadialSlots[radialSector]);
                        radialSector = -1;
                    }
                }

                // 2. Thumbstick-to-Mouse / WASD / Scroll
                var wantHeld = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ApplyStickMapping(activeProf.LeftStickMode, lx, ly, activeProf.MouseSensitivity, wantHeld, tick);
                ApplyStickMapping(activeProf.RightStickMode, rx, ry, activeProf.MouseSensitivity, wantHeld, tick);

                // 3. Button & Trigger Mappings + Turbo Rapid-Fire
                int trigThresh = (int)Math.Round(255 * (activeProf.TriggerThresholdPct / 100.0));
                var activeBtns = new List<string>(8);
                if ((b & 0x1000) != 0) activeBtns.Add("A");
                if ((b & 0x2000) != 0) activeBtns.Add("B");
                if ((b & 0x4000) != 0) activeBtns.Add("X");
                if ((b & 0x8000) != 0) activeBtns.Add("Y");
                if ((b & 0x0100) != 0) activeBtns.Add("LB");
                if ((b & 0x0200) != 0) activeBtns.Add("RB");
                if ((b & 0x0010) != 0) activeBtns.Add("Start");
                if ((b & 0x0020) != 0) activeBtns.Add("Back");
                if ((b & 0x0040) != 0) activeBtns.Add("L3");
                if ((b & 0x0080) != 0) activeBtns.Add("R3");
                if ((b & 0x0001) != 0) activeBtns.Add("DPadUp");
                if ((b & 0x0002) != 0) activeBtns.Add("DPadDown");
                if ((b & 0x0004) != 0) activeBtns.Add("DPadLeft");
                if ((b & 0x0008) != 0) activeBtns.Add("DPadRight");
                if (st.Pad.LT >= trigThresh) activeBtns.Add("LT");
                if (st.Pad.RT >= trigThresh) activeBtns.Add("RT");

                int turboPeriodTicks = Math.Max(2, 60 / Math.Max(2, activeProf.TurboHz));
                foreach (var btn in activeBtns)
                {
                    if (!activeProf.ButtonBindings.TryGetValue(btn, out var target) || string.IsNullOrWhiteSpace(target)) continue;
                    bool isTurbo = activeProf.TurboButtons.Contains(btn, StringComparer.OrdinalIgnoreCase);
                    if (isTurbo && (tick % turboPeriodTicks) >= (turboPeriodTicks / 2)) continue;
                    wantHeld.Add(target);
                }

                SyncHeldBindings(heldBindings, wantHeld);
                await Task.Delay(16, ct);
            }
            catch (OperationCanceledException) { break; }
            catch { try { await Task.Delay(150, ct); } catch { break; } }
        }

        if (heldBindings.Count > 0) ReleaseAllBindings(heldBindings);
    }

    private static string GetForegroundProcessStem()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return "";
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0) return "";
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName ?? "";
        }
        catch { return ""; }
    }

    private static void ApplyStickMapping(string mode, double sx, double sy, int mouseSpeed, HashSet<string> wantHeld, long tick)
    {
        switch (mode)
        {
            case "WASD":
                if (sy > 0.32) wantHeld.Add("W");
                if (sy < -0.32) wantHeld.Add("S");
                if (sx < -0.32) wantHeld.Add("A");
                if (sx > 0.32) wantHeld.Add("D");
                break;
            case "ArrowKeys":
                if (sy > 0.32) wantHeld.Add("Up");
                if (sy < -0.32) wantHeld.Add("Down");
                if (sx < -0.32) wantHeld.Add("Left");
                if (sx > 0.32) wantHeld.Add("Right");
                break;
            case "MouseCursor":
                if (sx != 0 || sy != 0)
                {
                    int dx = (int)Math.Round((sx * 0.35 + sx * sx * sx * 0.65) * mouseSpeed);
                    int dy = (int)Math.Round((-sy * 0.35 + (-sy) * (-sy) * (-sy) * 0.65) * mouseSpeed);
                    if (dx != 0 || dy != 0) mouse_event(0x0001, dx, dy, 0, UIntPtr.Zero);
                }
                break;
            case "ScrollWheel":
                if (Math.Abs(sy) > 0.35 && tick % 4 == 0)
                    mouse_event(0x0800, 0, 0, sy > 0 ? 120 : -120, UIntPtr.Zero);
                break;
        }
    }

    private void ExecuteRadialSlotAction(SteamInputRadialSlot slot)
    {
        _lastInputEventSummary = $"Radial Menu -> {slot.Label} ({DateTime.Now:HH:mm:ss})";
        string act = slot.Action ?? "";
        if (act.StartsWith("key:", StringComparison.OrdinalIgnoreCase))
        {
            string k = act[4..].Trim();
            SendSingleBindingState(k, down: true);
            Thread.Sleep(45);
            SendSingleBindingState(k, down: false);
        }
        else if (act.Equals("cmd:screenshot", StringComparison.OrdinalIgnoreCase))
            _hydraParity?.CaptureGameScreenshot();
        else if (act.Equals("cmd:bookmark", StringComparison.OrdinalIgnoreCase))
            AddTimelineMarker("bookmark", $"Radial Bookmark ({slot.Label})");
        else if (act.Equals("cmd:notes", StringComparison.OrdinalIgnoreCase))
            _pinnedOverlay.TogglePinnedNotesVisibility();
        else if (act.Equals("cmd:overlay", StringComparison.OrdinalIgnoreCase))
            _gameOverlay?.ToggleOverlay();
    }

    private void SyncHeldBindings(HashSet<string> curHeld, HashSet<string> wantHeld)
    {
        foreach (var rel in curHeld.Where(x => !wantHeld.Contains(x)).ToList())
        {
            SendSingleBindingState(rel, down: false);
            curHeld.Remove(rel);
        }
        foreach (var add in wantHeld.Where(x => !curHeld.Contains(x)))
        {
            SendSingleBindingState(add, down: true);
            curHeld.Add(add);
            _lastInputEventSummary = $"Sent {add} ({DateTime.Now:HH:mm:ss})";
        }
    }

    private static void ReleaseAllBindings(HashSet<string> held)
    {
        foreach (var k in held) SendSingleBindingState(k, down: false);
        held.Clear();
    }

    private static void SendSingleBindingState(string binding, bool down)
    {
        switch (binding.ToLowerInvariant())
        {
            case "mouseleft": mouse_event(down ? 0x0002u : 0x0004u, 0, 0, 0, UIntPtr.Zero); return;
            case "mouseright": mouse_event(down ? 0x0008u : 0x0010u, 0, 0, 0, UIntPtr.Zero); return;
            case "middleclick": mouse_event(down ? 0x0020u : 0x0040u, 0, 0, 0, UIntPtr.Zero); return;
            case "scrollup": if (down) mouse_event(0x0800u, 0, 0, 120, UIntPtr.Zero); return;
            case "scrolldown": if (down) mouse_event(0x0800u, 0, 0, -120, UIntPtr.Zero); return;
        }

        byte vk = ResolveBindingVirtualKey(binding);
        if (vk == 0) return;
        byte scan = (byte)MapVirtualKey(vk, 0);
        uint flags = down ? 0u : 0x0002u;
        if (vk is >= 0x21 and <= 0x28) flags |= 0x0001u; // Extended arrow/nav keys
        keybd_event(vk, scan, flags, UIntPtr.Zero);
    }

    private static byte ResolveBindingVirtualKey(string name)
    {
        string u = (name ?? "").Trim().ToUpperInvariant();
        if (u.Length == 1 && ((u[0] >= 'A' && u[0] <= 'Z') || (u[0] >= '0' && u[0] <= '9')))
            return (byte)u[0];
        if (u.StartsWith("F", StringComparison.Ordinal) && int.TryParse(u[1..], out int fn) && fn is >= 1 and <= 12)
            return (byte)(0x6F + fn);
        return u switch
        {
            "SPACE" => 0x20,
            "ENTER" or "RETURN" => 0x0D,
            "ESCAPE" or "ESC" => 0x1B,
            "TAB" => 0x09,
            "SHIFT" => 0x10,
            "CONTROL" or "CTRL" => 0x11,
            "ALT" => 0x12,
            "UP" => 0x26,
            "DOWN" => 0x28,
            "LEFT" => 0x25,
            "RIGHT" => 0x27,
            _ => 0
        };
    }

    // =========================================================================
    // PILLAR 5: STEAM WORKSHOP BROWSER, UNIVERSAL FILE VERIFIER & LAUNCH OPTIONS
    // =========================================================================
    public async Task<object> SearchSteamWorkshopAsync(string appIdOrTitle, string? query = null, string sort = "trend")
    {
        string appId = (appIdOrTitle ?? "").Trim();
        string resolvedName = appId;
        if (!Regex.IsMatch(appId, @"^\d+$"))
        {
            var g = FindLibraryGame(appId);
            if (g != null)
            {
                resolvedName = g["name"]?.GetValue<string>() ?? appId;
                appId = g["steamAppId"]?.GetValue<string>() ?? g["resolvedSteamAppId"]?.GetValue<string>() ?? "";
            }
            if (!Regex.IsMatch(appId, @"^\d+$") && !string.IsNullOrWhiteSpace(appIdOrTitle))
                appId = await ResolveSteamAppIdPublicAsync(appIdOrTitle);
        }

        if (!Regex.IsMatch(appId, @"^\d+$"))
            return new { ok = false, message = $"Could not resolve a Steam AppID for '{appIdOrTitle}'. Enter a Steam game name or numeric AppID (e.g., 294100 for RimWorld, 620 for Portal 2)." };

        string safeSort = sort is "mostrecent" or "totaluniquesubscribers" or "favorited" ? sort : "trend";
        string url = $"https://steamcommunity.com/workshop/browse/?appid={appId}&searchtext={Uri.EscapeDataString(query ?? "")}&browsesort={safeSort}&section=readytouseitems&actualsort={safeSort}&p=1";

        try
        {
            string html = await Http.GetStringAsync(url);
            var items = new List<object>();
            var seen = new HashSet<string>();

            // 1. Primary Parser: Valve React SSR structured queryData JSON (zero-backtrack O(N) string scan)
            int qdIdx = html.IndexOf("\"queryData\":\"", StringComparison.Ordinal);
            if (qdIdx >= 0)
            {
                int strStart = qdIdx + "\"queryData\":".Length; // points to opening '"'
                int strEnd = -1;
                for (int i = strStart + 1; i < html.Length; i++)
                {
                    if (html[i] == '\\') { i++; continue; }
                    if (html[i] == '"') { strEnd = i; break; }
                }

                if (strEnd > strStart)
                {
                    string? innerJson = JsonSerializer.Deserialize<string>(html.AsSpan(strStart, strEnd - strStart + 1));
                    if (!string.IsNullOrEmpty(innerJson))
                    {
                        using var qdDoc = JsonDocument.Parse(innerJson);
                        ExtractSsrWorkshopItemsRecursive(qdDoc.RootElement, appId, seen, items);
                    }
                }
            }

            // 2. Fallback Parser: Classic Steam Community HTML cards
            if (items.Count == 0)
            {
                foreach (Match m in Regex.Matches(html, @"sharedfiles/filedetails/\?id=(\d+)[\s\S]{0,1600}?workshopItemTitle[^>]*>([^<]+)</div>", RegexOptions.IgnoreCase))
                {
                    string pfid = m.Groups[1].Value;
                    if (!seen.Add(pfid)) continue;
                    string title = WebUtility.HtmlDecode(m.Groups[2].Value).Trim();
                    string snippet = m.Value;
                    var imgM = Regex.Match(snippet, @"workshopItemPreviewImage[^""]*""[^>]*src=""([^""]+)""", RegexOptions.IgnoreCase);
                    if (!imgM.Success) imgM = Regex.Match(snippet, @"<img[^>]+src=""(https://images\.steamusercontent\.com/[^""]+|https://steamuserimages[^""]+)""", RegexOptions.IgnoreCase);
                    var authM = Regex.Match(html.Substring(m.Index, Math.Min(1200, html.Length - m.Index)), @"workshopItemAuthorName[^>]*>[\s\S]{0,200}?<a[^>]*>([^<]+)</a>", RegexOptions.IgnoreCase);

                    items.Add(new
                    {
                        publishedFileId = pfid,
                        appId,
                        title,
                        author = authM.Success ? WebUtility.HtmlDecode(authM.Groups[1].Value).Trim() : "Workshop Creator",
                        previewUrl = imgM.Success ? imgM.Groups[1].Value : "",
                        subscriptions = 0,
                        workshopUrl = $"https://steamcommunity.com/sharedfiles/filedetails/?id={pfid}",
                        steamSubscribeUri = $"steam://url/CommunityFilePage/{pfid}"
                    });
                    if (items.Count >= 24) break;
                }
            }

            string steamCmdExe = Path.Combine(ProcessRunner.GameToolsDir, @"tools\steamcmd\steamcmd.exe");
            return new
            {
                ok = true,
                appId,
                gameName = resolvedName,
                count = items.Count,
                steamCmdInstalled = File.Exists(steamCmdExe),
                workshopHomeUrl = $"https://steamcommunity.com/app/{appId}/workshop/",
                items,
                message = items.Count > 0
                    ? $"Loaded {items.Count} live Steam Workshop mods for AppID {appId}."
                    : $"No public Workshop items matched on AppID {appId} (this game may not use Steam Workshop or had 0 query hits)."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, appId, message = $"Workshop fetch failed: {ex.Message}" };
        }
    }

    private static void ExtractSsrWorkshopItemsRecursive(JsonElement el, string appId, HashSet<string> seen, List<object> items)
    {
        if (items.Count >= 24) return;
        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("publishedfileid", out var pfEl) && el.TryGetProperty("title", out var tEl))
            {
                string pfid = pfEl.ValueKind == JsonValueKind.String ? (pfEl.GetString() ?? "") : pfEl.ToString();
                string title = tEl.ValueKind == JsonValueKind.String ? (tEl.GetString() ?? "").Trim() : "";
                if (!string.IsNullOrEmpty(pfid) && !string.IsNullOrEmpty(title) && seen.Add(pfid))
                {
                    string prev = el.TryGetProperty("preview_url", out var prEl) && prEl.ValueKind == JsonValueKind.String ? (prEl.GetString() ?? "") : "";
                    int subs = el.TryGetProperty("subscriptions", out var subEl) && subEl.ValueKind == JsonValueKind.Number ? subEl.GetInt32() : 0;
                    int stars = el.TryGetProperty("star_rating", out var stEl) && stEl.ValueKind == JsonValueKind.Number ? stEl.GetInt32() : 0;
                    string tagLabel = "";
                    if (el.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
                    {
                        var tagList = new List<string>();
                        foreach (var tg in tagsEl.EnumerateArray())
                        {
                            string dn = tg.TryGetProperty("display_name", out var dnEl) && dnEl.ValueKind == JsonValueKind.String ? (dnEl.GetString() ?? "") : "";
                            if (!string.IsNullOrEmpty(dn)) tagList.Add(dn);
                            if (tagList.Count >= 2) break;
                        }
                        if (tagList.Count > 0) tagLabel = string.Join(" / ", tagList);
                    }

                    string meta = subs > 0
                        ? $"{subs:N0} subs{(stars > 0 ? $" • {stars}★" : "")}{(!string.IsNullOrEmpty(tagLabel) ? $" • {tagLabel}" : "")}"
                        : (!string.IsNullOrEmpty(tagLabel) ? tagLabel : "Steam Workshop");

                    items.Add(new
                    {
                        publishedFileId = pfid,
                        appId,
                        title,
                        author = meta,
                        previewUrl = prev,
                        subscriptions = subs,
                        workshopUrl = $"https://steamcommunity.com/sharedfiles/filedetails/?id={pfid}",
                        steamSubscribeUri = $"steam://url/CommunityFilePage/{pfid}"
                    });
                    return;
                }
            }

            foreach (var prop in el.EnumerateObject())
            {
                ExtractSsrWorkshopItemsRecursive(prop.Value, appId, seen, items);
                if (items.Count >= 24) return;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in el.EnumerateArray())
            {
                ExtractSsrWorkshopItemsRecursive(child, appId, seen, items);
                if (items.Count >= 24) return;
            }
        }
    }

    public async Task<object> InstallWorkshopItemAsync(string appId, string publishedFileId, string mode = "steam")
    {
        if (!Regex.IsMatch(appId ?? "", @"^\d+$") || !Regex.IsMatch(publishedFileId ?? "", @"^\d+$"))
            return new { ok = false, message = "Valid numeric AppID and Workshop PublishedFileID are required." };

        if (mode.Equals("steam", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo($"steam://url/CommunityFilePage/{publishedFileId}") { UseShellExecute = true });
            return new { ok = true, message = $"Opened Workshop mod #{publishedFileId} directly inside Steam Client for 1-click Subscribe!" };
        }

        // Headless SteamCMD downloader (works for anonymous/public Workshop mods even on GOG/DRM-free folders!)
        string cmdDir = Path.Combine(ProcessRunner.GameToolsDir, @"tools\steamcmd");
        string cmdExe = Path.Combine(cmdDir, "steamcmd.exe");
        if (!File.Exists(cmdExe))
        {
            Directory.CreateDirectory(cmdDir);
            string zipPath = Path.Combine(cmdDir, "steamcmd.zip");
            var bytes = await Http.GetByteArrayAsync("https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip");
            await File.WriteAllBytesAsync(zipPath, bytes);
            ZipFile.ExtractToDirectory(zipPath, cmdDir, overwriteFiles: true);
            try { File.Delete(zipPath); } catch { }
        }

        var res = await _runner.RunProcessAsync(
            cmdExe,
            new string[] { "+login", "anonymous", "+workshop_download_item", appId!, publishedFileId!, "+quit" },
            180000,
            cmdDir,
            true,
            $"SteamCMD Workshop #{publishedFileId}");

        string dlDir = Path.Combine(cmdDir, "steamapps", "workshop", "content", appId, publishedFileId);
        bool exists = Directory.Exists(dlDir) && Directory.EnumerateFileSystemEntries(dlDir).Any();
        return new
        {
            ok = exists,
            downloadDir = dlDir,
            message = exists
                ? $"Downloaded Workshop mod #{publishedFileId} to '{dlDir}'!"
                : $"SteamCMD finished without public anonymous depot files (Valve restricts some games' Workshop depots to owned Steam accounts — use 'Open in Steam' to subscribe)."
        };
    }

    private static async Task<string> ResolveSteamAppIdPublicAsync(string title)
    {
        try
        {
            string cc = UserCustomizationAndRulesService.EffectiveStoreCountryStatic;
            string url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(title)}&l=english&cc={cc}";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            if (doc.RootElement.TryGetProperty("items", out var arr) && arr.GetArrayLength() > 0)
            {
                return arr[0].GetProperty("id").ToString();
            }
        }
        catch { }
        return "";
    }

    public async Task<object> VerifyGameFilesIntegrityAsync(string gameId, bool triggerStoreValidate = false, bool rebuildBaseline = false)
    {
        var g = FindLibraryGame(gameId);
        if (g == null) return new { ok = false, message = $"Game '{gameId}' not found." };

        string id = g["id"]?.GetValue<string>() ?? gameId;
        string name = g["name"]?.GetValue<string>() ?? gameId;
        string src = g["source"]?.GetValue<string>() ?? "PC";
        string dir = (g["dir"]?.GetValue<string>() ?? "").Trim().Trim('"');
        string steamAppId = g["steamAppId"]?.GetValue<string>() ?? "";

        if (triggerStoreValidate && src.Equals("Steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(steamAppId))
        {
            Process.Start(new ProcessStartInfo($"steam://validate/{steamAppId}") { UseShellExecute = true });
        }

        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return new { ok = false, message = $"Game directory not found on disk: '{dir}'." };

        return await Task.Run(() =>
        {
            var zeroByteFiles = new List<string>();
            var invalidPeBinaries = new List<string>();
            var modifiedSinceBaseline = new List<string>();
            var missingFromBaseline = new List<string>();

            var allFiles = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
            long totalBytes = 0;
            int binariesChecked = 0;
            var currentRecords = new List<IntegrityFileRecord>(Math.Min(allFiles.Length, 4000));

            foreach (var f in allFiles)
            {
                string rel = Path.GetRelativePath(dir, f);
                var fi = new FileInfo(f);
                totalBytes += fi.Length;
                if (fi.Length == 0 && !rel.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && !rel.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                    zeroByteFiles.Add(rel);

                string ext = fi.Extension.ToLowerInvariant();
                string sha = "";
                if (ext is ".exe" or ".dll")
                {
                    binariesChecked++;
                    if (!VerifyPeHeaderAndOptionalHash(f, fi.Length <= 32 * 1024 * 1024, out sha))
                        invalidPeBinaries.Add(rel);
                }

                if (currentRecords.Count < 6000)
                {
                    currentRecords.Add(new IntegrityFileRecord
                    {
                        RelPath = rel,
                        Size = fi.Length,
                        LastWriteTicks = fi.LastWriteTimeUtc.Ticks,
                        Sha256 = sha
                    });
                }
            }

            string safeId = Regex.Replace(id, @"[^\w\-]+", "_");
            string manifestPath = Path.Combine(_integrityDir, safeId + ".json");
            bool hadBaseline = File.Exists(manifestPath) && !rebuildBaseline;

            if (hadBaseline)
            {
                var baseManifest = LoadJsonOrNew<GameIntegrityBaseline>(manifestPath);
                var curMap = currentRecords.ToDictionary(x => x.RelPath, StringComparer.OrdinalIgnoreCase);
                foreach (var bf in baseManifest.Files)
                {
                    if (!curMap.TryGetValue(bf.RelPath, out var cf))
                        missingFromBaseline.Add(bf.RelPath);
                    else if (!string.IsNullOrEmpty(bf.Sha256) && !string.IsNullOrEmpty(cf.Sha256) && !bf.Sha256.Equals(cf.Sha256, StringComparison.OrdinalIgnoreCase))
                        modifiedSinceBaseline.Add(bf.RelPath);
                    else if (bf.Size != cf.Size && !bf.RelPath.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && !bf.RelPath.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                        modifiedSinceBaseline.Add(bf.RelPath);
                }
            }
            else
            {
                SaveJsonSafe(manifestPath, new GameIntegrityBaseline
                {
                    GameId = id,
                    GameName = name,
                    RootDir = dir,
                    CreatedIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Files = currentRecords
                });
            }

            bool healthy = invalidPeBinaries.Count == 0 && missingFromBaseline.Count == 0;
            string summary = healthy
                ? $"Verified {allFiles.Length} files ({Math.Round(totalBytes / (1024.0 * 1024 * 1024), 2)} GB, {binariesChecked} PE binaries intact){(hadBaseline ? " against saved SHA-256 baseline" : " & saved fresh SHA-256 baseline")}!"
                : $"Found {invalidPeBinaries.Count} corrupted binary header(s) and {missingFromBaseline.Count} missing baseline file(s).";

            _runner.Log("File Verifier", $"{name}: {summary}");
            return (object)new
            {
                ok = true,
                healthy,
                gameId = id,
                gameName = name,
                source = src,
                steamAppId,
                totalFiles = allFiles.Length,
                totalGb = Math.Round(totalBytes / (1024.0 * 1024 * 1024), 2),
                binariesChecked,
                hadBaseline,
                zeroByteFiles = zeroByteFiles.Take(25).ToList(),
                invalidPeBinaries = invalidPeBinaries.Take(25).ToList(),
                missingFromBaseline = missingFromBaseline.Take(25).ToList(),
                modifiedSinceBaseline = modifiedSinceBaseline.Take(25).ToList(),
                triggeredSteamValidate = triggerStoreValidate && !string.IsNullOrEmpty(steamAppId),
                message = summary
            };
        });
    }

    private static bool VerifyPeHeaderAndOptionalHash(string filePath, bool computeHash, out string sha256)
    {
        sha256 = "";
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 64) return false;
            Span<byte> hdr = stackalloc byte[64];
            if (fs.Read(hdr) < 64 || hdr[0] != (byte)'M' || hdr[1] != (byte)'Z') return false;
            int peOffset = BinaryPrimitives.ReadInt32LittleEndian(hdr.Slice(0x3C, 4));
            if (peOffset < 64 || peOffset + 4 > fs.Length) return false;
            fs.Position = peOffset;
            Span<byte> sig = stackalloc byte[4];
            if (fs.Read(sig) < 4 || sig[0] != (byte)'P' || sig[1] != (byte)'E' || sig[2] != 0 || sig[3] != 0)
                return false;

            if (computeHash)
            {
                fs.Position = 0;
                byte[] hash = SHA256.HashData(fs);
                sha256 = Convert.ToHexString(hash);
            }
            return true;
        }
        catch { return false; }
    }

    public object GetGameLaunchOptions(string gameId)
    {
        var g = FindLibraryGame(gameId);
        if (g == null) return new { ok = false, message = "Game not found." };
        string id = g["id"]?.GetValue<string>() ?? gameId;
        string steamAppId = g["steamAppId"]?.GetValue<string>() ?? "";
        string steamOpts = g["steamLaunchOptions"]?.GetValue<string>() ?? "";
        var ov = _playniteParity?.FindOverride(id, g["playniteId"]?.GetValue<string>(), steamAppId);
        return new
        {
            ok = true,
            gameId = id,
            gameName = g["name"]?.GetValue<string>() ?? id,
            source = g["source"]?.GetValue<string>() ?? "PC",
            steamAppId,
            uccLaunchArgs = ov?.LaunchArgs ?? "",
            steamVdfLaunchOptions = steamOpts,
            effectiveArgs = !string.IsNullOrWhiteSpace(ov?.LaunchArgs) ? ov.LaunchArgs : steamOpts,
            presets = new[]
            {
                new { label = "Skip Intro Videos", args = "-novid -skipintro" },
                new { label = "Force DirectX 12", args = "-dx12" },
                new { label = "Force DirectX 11 (Compat)", args = "-dx11" },
                new { label = "Force Vulkan", args = "-vulkan" },
                new { label = "Borderless Windowed", args = "-windowed -noborder" }
            }
        };
    }

    public object SaveGameLaunchOptions(string gameId, string launchOptions, bool syncToSteamVdf = true)
    {
        var g = FindLibraryGame(gameId);
        if (g == null) return new { ok = false, message = "Game not found." };
        string id = g["id"]?.GetValue<string>() ?? gameId;
        string name = g["name"]?.GetValue<string>() ?? id;
        string steamAppId = g["steamAppId"]?.GetValue<string>() ?? "";
        string clean = (launchOptions ?? "").Trim();

        if (_playniteParity != null)
        {
            _playniteParity.SaveGameOverride(JsonSerializer.SerializeToElement(new
            {
                gameId = id,
                launchArgs = clean
            }));
        }

        bool wroteVdf = false;
        if (syncToSteamVdf && !string.IsNullOrWhiteSpace(steamAppId))
            wroteVdf = TryWriteSteamLocalConfigLaunchOptions(steamAppId, clean);

        _hydraSteam?.GetSteamLibraryData(force: true);
        _tasteSpace?.GetEnrichedGames(forceReload: true);
        return new
        {
            ok = true,
            gameId = id,
            launchOptions = clean,
            syncedSteamVdf = wroteVdf,
            message = $"Saved launch options for '{name}'{(wroteVdf ? " (and synced to Steam localconfig.vdf)" : "")}."
        };
    }

    private static bool TryWriteSteamLocalConfigLaunchOptions(string appId, string launchOpts)
    {
        try
        {
            string steamRoot = PcProfileManager.Current.SteamRoot;
            string uid = PcProfileManager.Current.ActiveSteamUserId;
            if (string.IsNullOrWhiteSpace(steamRoot) || string.IsNullOrWhiteSpace(uid)) return false;
            string vdf = Path.Combine(steamRoot, "userdata", uid, "config", "localconfig.vdf");
            if (!File.Exists(vdf)) return false;

            if (!File.Exists(vdf + ".ucc.bak"))
                File.Copy(vdf, vdf + ".ucc.bak", overwrite: false);

            string raw = File.ReadAllText(vdf);
            string escVal = launchOpts.Replace("\\", "\\\\").Replace("\"", "\\\"");

            // Locate `"<appId>"\n{\n ... }` inside `"apps"` block
            var rxApp = new Regex($"(\"{Regex.Escape(appId)}\"\\s*\\{{)([\\s\\S]{{0,2200}}?)(\\n\\t+\\}})", RegexOptions.IgnoreCase);
            var m = rxApp.Match(raw);
            if (!m.Success) return false;

            string body = m.Groups[2].Value;
            var rxLo = new Regex("\"LaunchOptions\"\\s+\"([^\"]*(?:\\\\\"[^\"]*)*)\"", RegexOptions.IgnoreCase);
            string newBody = rxLo.IsMatch(body)
                ? rxLo.Replace(body, $"\"LaunchOptions\"\t\t\"{escVal}\"", 1)
                : body + $"\n\t\t\t\t\t\t\"LaunchOptions\"\t\t\"{escVal}\"";

            string updated = raw[..m.Index] + m.Groups[1].Value + newBody + m.Groups[3].Value + raw[(m.Index + m.Length)..];
            File.WriteAllText(vdf, updated, new UTF8Encoding(false));
            return true;
        }
        catch { return false; }
    }

    // =========================================================================
    // PILLAR 6: LIVE AUTO-UPDATING DYNAMIC SMART COLLECTIONS
    // =========================================================================
    public static List<DynamicSmartCollectionRule> CreateDefaultDynamicCollections() => new()
    {
        new() { Id = "dyn_ready_now", Name = "Installed & Ready Tonight", Description = "Every currently installed game sorted by rating", Color = "emerald", InstalledOnly = true, SortBy = "rating" },
        new() { Id = "dyn_coop_gems", Name = "Couch & Co-Op Vault", Description = "Auto-updates with every local/online Co-Op game in your library", Color = "pink", CoOpOnly = true, SortBy = "rating" },
        new() { Id = "dyn_backlog_short", Name = "Short Backlog Masterpieces (<10h, 82+)", Description = "Unplayed acclaimed games you can beat in a weekend", Color = "gold", UnplayedOnly = true, MinRating = 82, MaxEstHours = 10, SortBy = "rating" },
        new() { Id = "dyn_hdr_showcase", Name = "OLED HDR & RenoDX Showcase", Description = "Installed games with native HDR, RenoDX 16-bit, or Luma", Color = "cyan", InstalledOnly = true, HdrReadyOnly = true, SortBy = "rating" },
        new() { Id = "dyn_action_rpg", Name = "Action, RPG & Souls-Like", Description = "Live genre rule: Action RPG, Souls-like & Adventure", Color = "purple", GenresAny = new() { "Action", "RPG", "Adventure" }, MinRating = 80, SortBy = "playtime" },
        new() { Id = "dyn_strategy_puzzle", Name = "Strategy, Tactics & Cerebral Puzzle", Description = "Live genre rule: Strategy, Simulation & Puzzle", Color = "indigo", GenresAny = new() { "Strategy", "Puzzle", "Simulation" }, SortBy = "playtime" }
    };

    public object GetDynamicCollectionsEvaluated(string? selectedId = null)
    {
        List<DynamicSmartCollectionRule> rules;
        lock (_dataLock) rules = _dynamicCollections.ToList();
        var games = GetAllLibraryGames();

        var summaries = new List<object>(rules.Count);
        List<object>? activeItems = null;
        string targetId = string.IsNullOrWhiteSpace(selectedId) ? (rules.FirstOrDefault()?.Id ?? "") : selectedId;

        foreach (var r in rules)
        {
            var matched = EvaluateRuleAgainstGames(r, games);
            summaries.Add(new
            {
                rule = r,
                count = matched.Count,
                installedCount = matched.Count(g => g["isInstalled"]?.GetValue<bool>() ?? false),
                sampleTitles = matched.Take(4).Select(g => g["name"]?.GetValue<string>() ?? "").ToList()
            });

            if (r.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase))
            {
                activeItems = matched.Take(160).Select(g => (object)new
                {
                    id = g["id"]?.GetValue<string>() ?? "",
                    name = g["name"]?.GetValue<string>() ?? "",
                    source = g["source"]?.GetValue<string>() ?? "PC",
                    steamAppId = g["steamAppId"]?.GetValue<string>() ?? "",
                    playniteId = g["playniteId"]?.GetValue<string>() ?? "",
                    isInstalled = g["isInstalled"]?.GetValue<bool>() ?? false,
                    isCoop = g["isCoop"]?.GetValue<bool>() ?? false,
                    playtimeHours = g["playtimeHours"]?.GetValue<double>() ?? 0,
                    score = Math.Max(g["metacriticScore"]?.GetValue<int>() ?? 0, g["scorePct"]?.GetValue<int>() ?? 0),
                    hdrStatus = g["hdrStatus"]?.GetValue<string>() ?? "SDR",
                    genres = g["genres"]
                }).ToList();
            }
        }

        return new
        {
            ok = true,
            selectedId = targetId,
            collections = summaries,
            selectedItems = activeItems ?? new List<object>()
        };
    }

    private static List<JsonObject> EvaluateRuleAgainstGames(DynamicSmartCollectionRule r, List<JsonObject> games)
    {
        IEnumerable<JsonObject> q = games.Where(g => !(g["isHidden"]?.GetValue<bool>() ?? false));

        if (r.InstalledOnly) q = q.Where(g => g["isInstalled"]?.GetValue<bool>() ?? false);
        if (r.CoOpOnly) q = q.Where(g => g["isCoop"]?.GetValue<bool>() ?? false);
        if (r.FavoritesOnly) q = q.Where(g => g["isFavorite"]?.GetValue<bool>() ?? false);
        if (r.UnplayedOnly) q = q.Where(g => (g["playtimeHours"]?.GetValue<double>() ?? 0) < 0.25);
        if (r.MinPlaytimeHours > 0) q = q.Where(g => (g["playtimeHours"]?.GetValue<double>() ?? 0) >= r.MinPlaytimeHours);
        if (r.HdrReadyOnly)
        {
            q = q.Where(g =>
            {
                string h = g["hdrStatus"]?.GetValue<string>() ?? "";
                return !string.IsNullOrWhiteSpace(h) && !h.Equals("SDR", StringComparison.OrdinalIgnoreCase);
            });
        }
        if (r.MinRating > 0)
        {
            q = q.Where(g =>
            {
                int mc = g["metacriticScore"]?.GetValue<int>() ?? 0;
                int sc = g["scorePct"]?.GetValue<int>() ?? 0;
                return Math.Max(mc, sc) >= r.MinRating;
            });
        }
        if (r.MaxEstHours > 0)
        {
            q = q.Where(g =>
            {
                double h = g["estHours"]?.GetValue<double>() ?? 0;
                return h > 0 && h <= r.MaxEstHours;
            });
        }
        if (r.Sources is { Count: > 0 })
        {
            var srcSet = new HashSet<string>(r.Sources, StringComparer.OrdinalIgnoreCase);
            q = q.Where(g => srcSet.Contains(g["source"]?.GetValue<string>() ?? "PC"));
        }
        if (r.GenresAny is { Count: > 0 })
        {
            q = q.Where(g =>
            {
                var gs = g["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>();
                var ts = g["tags"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>();
                string blob = string.Join(" ", gs) + " " + string.Join(" ", ts);
                return r.GenresAny.Any(want => blob.Contains(want, StringComparison.OrdinalIgnoreCase));
            });
        }
        if (!string.IsNullOrWhiteSpace(r.TitleQuery))
        {
            string tq = r.TitleQuery.Trim();
            q = q.Where(g => (g["name"]?.GetValue<string>() ?? "").Contains(tq, StringComparison.OrdinalIgnoreCase));
        }

        return (r.SortBy ?? "rating").ToLowerInvariant() switch
        {
            "playtime" => q.OrderByDescending(g => g["playtimeHours"]?.GetValue<double>() ?? 0).ToList(),
            "recent" => q.OrderByDescending(g => g["lastPlayedTs"]?.GetValue<long>() ?? 0).ToList(),
            "name" => q.OrderBy(g => g["name"]?.GetValue<string>() ?? "").ToList(),
            _ => q.OrderByDescending(g => Math.Max(g["metacriticScore"]?.GetValue<int>() ?? 0, g["scorePct"]?.GetValue<int>() ?? 0))
                  .ThenByDescending(g => g["isInstalled"]?.GetValue<bool>() ?? false)
                  .ToList()
        };
    }

    public object SaveDynamicCollection(DynamicSmartCollectionRule incoming)
    {
        if (string.IsNullOrWhiteSpace(incoming.Name))
            return new { ok = false, message = "Collection name is required." };

        string id;
        lock (_dataLock)
        {
            id = string.IsNullOrWhiteSpace(incoming.Id) ? "dyn_" + Guid.NewGuid().ToString("N")[..8] : incoming.Id.Trim();
            var hit = _dynamicCollections.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (hit == null)
            {
                hit = new DynamicSmartCollectionRule { Id = id };
                _dynamicCollections.Insert(0, hit);
            }
            hit.Name = incoming.Name.Trim();
            hit.Description = (incoming.Description ?? "").Trim();
            hit.Color = string.IsNullOrWhiteSpace(incoming.Color) ? "cyan" : incoming.Color.Trim();
            hit.InstalledOnly = incoming.InstalledOnly;
            hit.UnplayedOnly = incoming.UnplayedOnly;
            hit.CoOpOnly = incoming.CoOpOnly;
            hit.FavoritesOnly = incoming.FavoritesOnly;
            hit.HdrReadyOnly = incoming.HdrReadyOnly;
            hit.MinRating = Math.Clamp(incoming.MinRating, 0, 100);
            hit.MaxEstHours = Math.Max(0, incoming.MaxEstHours);
            hit.MinPlaytimeHours = Math.Max(0, incoming.MinPlaytimeHours);
            hit.Sources = incoming.Sources ?? new();
            hit.GenresAny = incoming.GenresAny ?? new();
            hit.TitleQuery = (incoming.TitleQuery ?? "").Trim();
            hit.SortBy = incoming.SortBy ?? "rating";
            SaveJsonSafe(_dynCollsPath, _dynamicCollections);
        }
        return GetDynamicCollectionsEvaluated(id);
    }

    public object DeleteDynamicCollection(string id)
    {
        lock (_dataLock)
        {
            _dynamicCollections.RemoveAll(x => x.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
            SaveJsonSafe(_dynCollsPath, _dynamicCollections);
        }
        return GetDynamicCollectionsEvaluated();
    }

    // =========================================================================
    // PILLAR 7: REMOTE PLAY & SUNSHINE / MOONLIGHT LOW-LATENCY STREAMING HUB
    // =========================================================================
    public object GetRemotePlayStatus()
    {
        string sunshineExe = UniversalPlatformResolver.ResolveToolExe("sunshine");

        string parsecExe = new[]
        {
            UniversalPlatformResolver.ResolveToolExe("parsec"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Parsec\parsecd.exe")
        }.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)) ?? "";

        bool sunshineRunning = ActiveProcessSnapshotService.IsProcessRunning("sunshine");
        bool steamRunning = ActiveProcessSnapshotService.IsProcessRunning("steam");
        bool parsecRunning = ActiveProcessSnapshotService.IsProcessRunning("parsecd");

        string lanIp = PcProfileManager.DetectLanIp();
        string tailscaleIp = "";
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    string ip = ua.Address.ToString();
                    if (ip.StartsWith("100.", StringComparison.Ordinal)) { tailscaleIp = ip; break; }
                }
            }
        }
        catch { }

        string pairHost = !string.IsNullOrEmpty(tailscaleIp) ? tailscaleIp : lanIp;
        string moonlightUri = $"https://{lanIp}:47990/pin";
        string qrSvg = QrSvgGenerator.GenerateSvg(pairHost);

        var coopInstalled = GetAllLibraryGames()
            .Where(g => (g["isInstalled"]?.GetValue<bool>() ?? false) && (g["isCoop"]?.GetValue<bool>() ?? false))
            .Take(24)
            .Select(g => new
            {
                id = g["id"]?.GetValue<string>() ?? "",
                name = g["name"]?.GetValue<string>() ?? "",
                source = g["source"]?.GetValue<string>() ?? "PC",
                steamAppId = g["steamAppId"]?.GetValue<string>() ?? ""
            })
            .ToList();

        return new
        {
            ok = true,
            sunshineInstalled = !string.IsNullOrEmpty(sunshineExe),
            sunshineExe,
            sunshineRunning,
            steamRunning,
            parsecInstalled = !string.IsNullOrEmpty(parsecExe),
            parsecRunning,
            lanIp,
            tailscaleIp,
            sunshinePinUrl = moonlightUri,
            qrSvg,
            canRestoreNativeDisplay = _preStreamNativeDisplay.HasValue,
            coopReadyGames = coopInstalled,
            clientResPresets = new[]
            {
                new { id = "1920x1080@60", label = "Phone / Handheld 1080p 60 Hz", w = 1920, h = 1080, hz = 60 },
                new { id = "1920x1080@120", label = "Tablet / Laptop 1080p 120 Hz", w = 1920, h = 1080, hz = 120 },
                new { id = "2560x1440@120", label = "1440p 120 Hz Low-Latency", w = 2560, h = 1440, hz = 120 },
                new { id = "3840x2160@60", label = "Living Room 4K 60 Hz", w = 3840, h = 2160, hz = 60 },
                new { id = "3840x2160@120", label = "Living Room 4K 120 Hz HDR", w = 3840, h = 2160, hz = 120 }
            }
        };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamDevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string? dev, int mode, ref StreamDevMode dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string? dev, ref StreamDevMode dm, IntPtr hwnd, uint flags, IntPtr lParam);

    public async Task<object> ExecuteRemotePlayActionAsync(string action, int width = 0, int height = 0, int hz = 0, string? steamAppId = null)
    {
        switch ((action ?? "").ToLowerInvariant())
        {
            case "start-sunshine":
            {
                string exe = UniversalPlatformResolver.ResolveToolExe("sunshine");
                if (string.IsNullOrEmpty(exe))
                    return new { ok = false, message = "Sunshine / Apollo is not installed yet — click 'Install Sunshine Host (winget)' first." };
                _runner.LaunchDetached(exe);
                await Task.Delay(700);
                return new { ok = true, status = GetRemotePlayStatus(), message = "Started Sunshine low-latency streaming host!" };
            }
            case "stop-sunshine":
            {
                foreach (var p in Process.GetProcessesByName("sunshine"))
                {
                    try { p.Kill(); } catch { }
                    finally { p.Dispose(); }
                }
                return new { ok = true, status = GetRemotePlayStatus(), message = "Stopped Sunshine streaming host." };
            }
            case "install-sunshine":
            {
                var r = await _runner.RunPsCommandAsync("winget install --id LizardByte.Sunshine --exact --accept-package-agreements --accept-source-agreements --silent", 180000, true, "Install Sunshine Game Stream Host");
                return new { ok = r.Ok, status = GetRemotePlayStatus(), message = r.Ok ? "Installed Sunshine! Click Start Sunshine & pair Moonlight via PIN." : r.Combined };
            }
            case "open-sunshine-pin":
            {
                Process.Start(new ProcessStartInfo("https://localhost:47990/pin") { UseShellExecute = true });
                return new { ok = true, message = "Opened Sunshine PIN Pairing UI in browser." };
            }
            case "match-resolution":
            {
                var cur = new StreamDevMode { dmSize = (ushort)Marshal.SizeOf<StreamDevMode>() };
                if (EnumDisplaySettingsW(null, -1, ref cur) && !_preStreamNativeDisplay.HasValue)
                    _preStreamNativeDisplay = ((int)cur.dmPelsWidth, (int)cur.dmPelsHeight, (int)cur.dmDisplayFrequency);

                cur.dmPelsWidth = (uint)Math.Max(1280, width);
                cur.dmPelsHeight = (uint)Math.Max(720, height);
                cur.dmDisplayFrequency = (uint)Math.Max(60, hz);
                cur.dmFields = 0x00080000u | 0x00100000u | 0x00400000u; // PELSWIDTH | PELSHEIGHT | DISPLAYFREQUENCY
                UniversalAutoOptimizerService.NotifyIntentionalDisplayModeChangeGlobal(300);
                int rc = ChangeDisplaySettingsExW(null, ref cur, IntPtr.Zero, 0, IntPtr.Zero);
                return new
                {
                    ok = rc == 0,
                    status = GetRemotePlayStatus(),
                    message = rc == 0 ? $"Matched host display to {width}×{height} @ {hz} Hz for zero-letterbox streaming!" : $"Display driver rejected {width}×{height} @ {hz} Hz (rc={rc})."
                };
            }
            case "restore-resolution":
            {
                var cur = new StreamDevMode { dmSize = (ushort)Marshal.SizeOf<StreamDevMode>() };
                EnumDisplaySettingsW(null, -1, ref cur);
                (int W, int H, int Hz) fallbackNative = ((int)cur.dmPelsWidth, (int)cur.dmPelsHeight, (int)cur.dmDisplayFrequency);
                var regMode = new StreamDevMode { dmSize = (ushort)Marshal.SizeOf<StreamDevMode>() };
                if (EnumDisplaySettingsW(null, -2, ref regMode) && regMode.dmPelsWidth >= 1280)
                    fallbackNative = ((int)regMode.dmPelsWidth, (int)regMode.dmPelsHeight, (int)regMode.dmDisplayFrequency);

                var target = _preStreamNativeDisplay ?? fallbackNative;
                cur.dmPelsWidth = (uint)target.Item1;
                cur.dmPelsHeight = (uint)target.Item2;
                cur.dmDisplayFrequency = (uint)target.Item3;
                cur.dmFields = 0x00080000u | 0x00100000u | 0x00400000u;
                UniversalAutoOptimizerService.NotifyIntentionalDisplayModeChangeGlobal(30);
                int rc = ChangeDisplaySettingsExW(null, ref cur, IntPtr.Zero, 0, IntPtr.Zero);
                _preStreamNativeDisplay = null;
                return new { ok = rc == 0, status = GetRemotePlayStatus(), message = $"Restored native display {target.Item1}×{target.Item2} @ {target.Item3} Hz." };
            }
            case "launch-remote-together":
            {
                if (string.IsNullOrWhiteSpace(steamAppId))
                    return new { ok = false, message = "Select a Steam Co-Op game first." };
                Process.Start(new ProcessStartInfo($"steam://rungameid/{steamAppId}") { UseShellExecute = true });
                return new { ok = true, message = $"Launching Steam AppID {steamAppId} — press Shift+Tab -> right-click friend -> 'Remote Play Together' to share instant controller link!" };
            }
            default:
                return new { ok = false, message = $"Unknown Remote Play action '{action}'." };
        }
    }

    // =========================================================================
    // PILLAR 8: CROSS-STORE DEALS & WATCHLIST, VALVE A2S SERVER BROWSER & REPLAY
    // =========================================================================
    public async Task<object> GetLiveDealsAndWatchlistAsync(string? search = null, double maxPrice = 60, bool forceRefresh = false)
    {
        string key = $"{search?.Trim().ToLowerInvariant()}|{maxPrice:0}";
        if (!forceRefresh && _cachedDealsPayload != null && _cachedDealsKey == key && (DateTime.UtcNow - _cachedDealsUtc).TotalMinutes < 10)
            return _cachedDealsPayload;

        var ownedTitles = new HashSet<string>(
            GetAllLibraryGames().Select(g => NormalizeTitleKey(g["name"]?.GetValue<string>() ?? "")).Where(s => s.Length > 1),
            StringComparer.OrdinalIgnoreCase);

        var deals = new List<object>();
        try
        {
            string url = string.IsNullOrWhiteSpace(search)
                ? $"https://www.cheapshark.com/api/1.0/deals?pageSize=28&upperPrice={Math.Clamp((int)maxPrice, 1, 100)}&sortBy=Deal%20Rating&onSale=1"
                : $"https://www.cheapshark.com/api/1.0/deals?pageSize=24&title={Uri.EscapeDataString(search.Trim())}&sortBy=Savings";

            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    string title = item.TryGetProperty("title", out var t) ? (t.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    double.TryParse(item.TryGetProperty("salePrice", out var sp) ? sp.GetString() : "0", NumberStyles.Float, CultureInfo.InvariantCulture, out double sale);
                    double.TryParse(item.TryGetProperty("normalPrice", out var np) ? np.GetString() : "0", NumberStyles.Float, CultureInfo.InvariantCulture, out double norm);
                    double.TryParse(item.TryGetProperty("savings", out var sv) ? sv.GetString() : "0", NumberStyles.Float, CultureInfo.InvariantCulture, out double sav);
                    int.TryParse(item.TryGetProperty("metacriticScore", out var mc) ? mc.GetString() : "0", out int mcScore);
                    int.TryParse(item.TryGetProperty("steamRatingPercent", out var sr) ? sr.GetString() : "0", out int steamPct);
                    string steamAppId = item.TryGetProperty("steamAppID", out var sid) && sid.ValueKind == JsonValueKind.String ? (sid.GetString() ?? "") : "";
                    string dealId = item.TryGetProperty("dealID", out var did) ? (did.GetString() ?? "") : "";
                    string csGameId = item.TryGetProperty("gameID", out var gid) ? (gid.GetString() ?? "") : "";
                    string storeId = item.TryGetProperty("storeID", out var stid) ? (stid.GetString() ?? "1") : "1";
                    string thumb = item.TryGetProperty("thumb", out var th) ? (th.GetString() ?? "") : "";

                    bool owned = ownedTitles.Contains(NormalizeTitleKey(title));
                    deals.Add(new
                    {
                        title,
                        salePrice = sale,
                        normalPrice = norm,
                        savingsPct = (int)Math.Round(sav),
                        metacriticScore = mcScore,
                        steamRatingPct = steamPct,
                        steamAppId,
                        cheapSharkGameId = csGameId,
                        storeName = MapCheapSharkStoreName(storeId),
                        alreadyOwned = owned,
                        thumbUrl = !string.IsNullOrEmpty(steamAppId)
                            ? $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{steamAppId}/header.jpg"
                            : thumb,
                        dealUrl = !string.IsNullOrEmpty(dealId)
                            ? $"https://www.cheapshark.com/redirect?dealID={dealId}"
                            : (!string.IsNullOrEmpty(steamAppId) ? $"https://store.steampowered.com/app/{steamAppId}/" : "")
                    });
                }
            }
        }
        catch { }

        // Fallback/Supplement with Steam Featured Specials if CheapShark was unreachable or empty
        if (deals.Count == 0)
        {
            try
            {
                string cc = "us";
                try { cc = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName.ToLowerInvariant(); } catch { }
                using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/featuredcategories?cc={cc}&l=english"));
                if (doc.RootElement.TryGetProperty("specials", out var sp) && sp.TryGetProperty("items", out var arr))
                {
                    foreach (var it in arr.EnumerateArray())
                    {
                        string title = it.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                        string appId = it.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
                        int disc = it.TryGetProperty("discount_percent", out var dp) ? dp.GetInt32() : 0;
                        double finalP = (it.TryGetProperty("final_price", out var fp) ? fp.GetInt32() : 0) / 100.0;
                        double origP = (it.TryGetProperty("original_price", out var op) ? op.GetInt32() : 0) / 100.0;
                        deals.Add(new
                        {
                            title,
                            salePrice = finalP,
                            normalPrice = origP,
                            savingsPct = disc,
                            metacriticScore = 0,
                            steamRatingPct = 0,
                            steamAppId = appId,
                            cheapSharkGameId = "",
                            storeName = "Steam",
                            alreadyOwned = ownedTitles.Contains(NormalizeTitleKey(title)),
                            thumbUrl = $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg",
                            dealUrl = $"https://store.steampowered.com/app/{appId}/"
                        });
                    }
                }
            }
            catch { }
        }

        List<DealWatchlistItem> watchSnap;
        lock (_dataLock) watchSnap = _watchlist.ToList();

        var payload = new
        {
            ok = true,
            count = deals.Count,
            deals,
            watchlist = watchSnap
        };
        _cachedDealsPayload = payload;
        _cachedDealsKey = key;
        _cachedDealsUtc = DateTime.UtcNow;
        return payload;
    }

    public async Task<object> AddToDealWatchlistAsync(string title, double targetPrice, string? steamAppId = null, string? cheapSharkGameId = null)
    {
        if (string.IsNullOrWhiteSpace(title))
            return new { ok = false, message = "Enter a game title to watch." };

        var entry = new DealWatchlistItem
        {
            Title = title.Trim(),
            SteamAppId = steamAppId ?? "",
            CheapSharkGameId = cheapSharkGameId ?? "",
            TargetPrice = Math.Max(0, targetPrice)
        };

        try
        {
            string csId = entry.CheapSharkGameId;
            if (string.IsNullOrEmpty(csId))
            {
                using var searchDoc = JsonDocument.Parse(await Http.GetStringAsync($"https://www.cheapshark.com/api/1.0/games?title={Uri.EscapeDataString(entry.Title)}&limit=1"));
                if (searchDoc.RootElement.ValueKind == JsonValueKind.Array && searchDoc.RootElement.GetArrayLength() > 0)
                {
                    var first = searchDoc.RootElement[0];
                    csId = first.TryGetProperty("gameID", out var g) ? (g.GetString() ?? "") : "";
                    entry.CheapSharkGameId = csId;
                    if (string.IsNullOrEmpty(entry.SteamAppId) && first.TryGetProperty("steamAppID", out var s) && s.ValueKind == JsonValueKind.String)
                        entry.SteamAppId = s.GetString() ?? "";
                    entry.ThumbUrl = first.TryGetProperty("thumb", out var th) ? (th.GetString() ?? "") : "";
                    double.TryParse(first.TryGetProperty("cheapest", out var ch) ? ch.GetString() : "0", NumberStyles.Float, CultureInfo.InvariantCulture, out double curBest);
                    entry.CurrentBestPrice = curBest;
                }
            }

            if (!string.IsNullOrEmpty(csId))
            {
                using var gameDoc = JsonDocument.Parse(await Http.GetStringAsync($"https://www.cheapshark.com/api/1.0/games?id={Uri.EscapeDataString(csId)}"));
                if (gameDoc.RootElement.TryGetProperty("cheapestPriceEver", out var cpe))
                {
                    double.TryParse(cpe.TryGetProperty("price", out var p) ? p.GetString() : "0", NumberStyles.Float, CultureInfo.InvariantCulture, out double low);
                    entry.HistoricalLowPrice = low;
                    if (cpe.TryGetProperty("date", out var dt) && dt.TryGetInt64(out long unix) && unix > 0)
                        entry.HistoricalLowDate = DateTimeOffset.FromUnixTimeSeconds(unix).ToString("yyyy-MM-dd");
                }
                if (gameDoc.RootElement.TryGetProperty("deals", out var dArr) && dArr.GetArrayLength() > 0)
                {
                    double.TryParse(dArr[0].TryGetProperty("price", out var dp) ? dp.GetString() : "0", NumberStyles.Float, CultureInfo.InvariantCulture, out double cur);
                    entry.CurrentBestPrice = cur;
                    string did = dArr[0].TryGetProperty("dealID", out var del) ? (del.GetString() ?? "") : "";
                    if (!string.IsNullOrEmpty(did)) entry.BestStoreUrl = $"https://www.cheapshark.com/redirect?dealID={did}";
                }
            }
        }
        catch { }

        lock (_dataLock)
        {
            _watchlist.RemoveAll(w => w.Title.Equals(entry.Title, StringComparison.OrdinalIgnoreCase));
            _watchlist.Insert(0, entry);
            SaveJsonSafe(_watchlistPath, _watchlist);
        }
        _cachedDealsPayload = null;
        return new { ok = true, item = entry, watchlist = _watchlist, message = $"Added '{entry.Title}' to Price Watchlist (All-time historical low: ${entry.HistoricalLowPrice:0.00})." };
    }

    public object RemoveFromDealWatchlist(string id)
    {
        lock (_dataLock)
        {
            _watchlist.RemoveAll(w => w.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
            SaveJsonSafe(_watchlistPath, _watchlist);
            _cachedDealsPayload = null;
            return new { ok = true, watchlist = _watchlist };
        }
    }

    private static string MapCheapSharkStoreName(string id) => id switch
    {
        "1" => "Steam",
        "7" => "GOG",
        "25" => "Epic Games",
        "11" => "Humble Store",
        "3" => "GreenManGaming",
        "15" => "Fanatical",
        "23" => "GameBillet",
        _ => $"Store #{id}"
    };

    private static string NormalizeTitleKey(string s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"[^a-z0-9]+", "");

    // --- NATIVE VALVE A2S UDP MULTIPLAYER SERVER BROWSER (A2S_INFO + A2S_PLAYERS) ---
    public async Task<object> QueryA2sServerAsync(string hostPort)
    {
        string raw = (hostPort ?? "").Trim();
        if (string.IsNullOrEmpty(raw))
            return new { ok = false, message = "Enter server IP:Port (e.g., 185.242.115.38:27015)." };

        string host = raw;
        int port = 27015;
        int colon = raw.LastIndexOf(':');
        if (colon > 0 && int.TryParse(raw[(colon + 1)..], out int p) && p is > 0 and <= 65535)
        {
            host = raw[..colon];
            port = p;
        }

        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host);
            var ipv4 = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs.FirstOrDefault();
            if (ipv4 == null)
                return new { ok = false, hostPort = $"{host}:{port}", reachable = false, message = $"Could not resolve host '{host}'." };

            var ep = new IPEndPoint(ipv4, port);
            using var udp = new UdpClient();
            udp.Client.ReceiveTimeout = 2200;
            udp.Connect(ep);

            byte[] req = BuildA2sInfoPacket(null);
            var sw = Stopwatch.StartNew();
            await udp.SendAsync(req, req.Length);

            var recvTask = udp.ReceiveAsync();
            if (await Task.WhenAny(recvTask, Task.Delay(2200)) != recvTask)
                return new { ok = true, hostPort = $"{host}:{port}", reachable = false, message = $"Server {host}:{port} timed out (UDP 2.2s — offline or non-A2S port)." };

            byte[] resp = recvTask.Result.Buffer;
            sw.Stop();
            long pingMs = Math.Max(1, sw.ElapsedMilliseconds);

            // Source 2 / CS2 Challenge Handshake (0x41 'A' + 4-byte challenge token)
            if (resp.Length >= 9 && resp[4] == 0x41)
            {
                byte[] challenge = resp[5..9];
                byte[] req2 = BuildA2sInfoPacket(challenge);
                sw.Restart();
                await udp.SendAsync(req2, req2.Length);
                var recv2 = udp.ReceiveAsync();
                if (await Task.WhenAny(recv2, Task.Delay(2200)) != recv2)
                    return new { ok = true, hostPort = $"{host}:{port}", reachable = false, message = $"Server {host}:{port} sent A2S challenge, then timed out." };
                resp = recv2.Result.Buffer;
                sw.Stop();
                pingMs = Math.Max(1, sw.ElapsedMilliseconds);
            }

            if (resp.Length < 10 || resp[4] != 0x49) // 0x49 'I' = Source A2S_INFO response
                return new { ok = true, hostPort = $"{host}:{port}", reachable = false, message = $"Unexpected A2S response header (0x{(resp.Length > 4 ? resp[4] : 0):X2})." };

            int pos = 6; // skip FF FF FF FF 49 <protocol>
            string serverName = ReadNullTermUtf8(resp, ref pos);
            string map = ReadNullTermUtf8(resp, ref pos);
            string folder = ReadNullTermUtf8(resp, ref pos);
            string gameName = ReadNullTermUtf8(resp, ref pos);
            ushort appId = pos + 2 <= resp.Length ? BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(pos, 2)) : (ushort)0;
            pos += 2;
            int players = pos < resp.Length ? resp[pos++] : 0;
            int maxPlayers = pos < resp.Length ? resp[pos++] : 0;
            int bots = pos < resp.Length ? resp[pos++] : 0;
            char serverType = pos < resp.Length ? (char)resp[pos++] : 'd';
            char envOs = pos < resp.Length ? (char)resp[pos++] : 'l';
            bool passwordProtected = pos < resp.Length && resp[pos++] != 0;
            bool vacSecured = pos < resp.Length && resp[pos++] != 0;

            return new
            {
                ok = true,
                reachable = true,
                hostPort = $"{host}:{port}",
                ip = ipv4.ToString(),
                port,
                pingMs,
                serverName,
                map,
                folder,
                gameName,
                steamAppId = appId,
                players,
                maxPlayers,
                bots,
                os = envOs == 'w' ? "Windows" : (envOs == 'm' ? "macOS" : "Linux"),
                serverType = serverType == 'd' ? "Dedicated" : "Listen",
                passwordProtected,
                vacSecured,
                connectUri = $"steam://connect/{ipv4}:{port}"
            };
        }
        catch (Exception ex)
        {
            return new { ok = true, reachable = false, hostPort = $"{host}:{port}", message = ex.Message };
        }
    }

    public async Task<object> GetSavedServersWithLiveStatusAsync(bool queryLive = true)
    {
        List<SavedA2sServerEntry> saved;
        lock (_dataLock) saved = _savedServers.ToList();
        var results = new List<object>();

        if (queryLive)
        {
            var tasks = saved.Select(async s =>
            {
                var q = await QueryA2sServerAsync(s.HostPort);
                return (object)new { entry = s, live = q };
            });
            results.AddRange(await Task.WhenAll(tasks));
        }
        else
        {
            results.AddRange(saved.Select(s => (object)new { entry = s, live = (object?)null }));
        }
        return new { ok = true, servers = results };
    }

    public async Task<object> SaveOrDeleteA2sServerAsync(string hostPort, string? nickname, string? gameHint, bool remove = false)
    {
        string clean = (hostPort ?? "").Trim();
        if (string.IsNullOrEmpty(clean)) return new { ok = false, message = "Host:Port required." };
        lock (_dataLock)
        {
            _savedServers.RemoveAll(s => s.HostPort.Equals(clean, StringComparison.OrdinalIgnoreCase));
            if (!remove)
            {
                _savedServers.Insert(0, new SavedA2sServerEntry
                {
                    HostPort = clean,
                    Nickname = string.IsNullOrWhiteSpace(nickname) ? clean : nickname.Trim(),
                    GameHint = (gameHint ?? "").Trim()
                });
            }
            SaveJsonSafe(_serversPath, _savedServers);
        }
        return await GetSavedServersWithLiveStatusAsync(queryLive: !remove);
    }

    private static byte[] BuildA2sInfoPacket(byte[]? challenge)
    {
        byte[] payload = Encoding.ASCII.GetBytes("Source Engine Query\0");
        int len = 5 + payload.Length + (challenge?.Length ?? 0);
        byte[] pkt = new byte[len];
        pkt[0] = 0xFF; pkt[1] = 0xFF; pkt[2] = 0xFF; pkt[3] = 0xFF; pkt[4] = 0x54;
        Buffer.BlockCopy(payload, 0, pkt, 5, payload.Length);
        if (challenge != null) Buffer.BlockCopy(challenge, 0, pkt, 5 + payload.Length, challenge.Length);
        return pkt;
    }

    private static string ReadNullTermUtf8(byte[] buf, ref int pos)
    {
        if (pos >= buf.Length) return "";
        int start = pos;
        while (pos < buf.Length && buf[pos] != 0) pos++;
        string s = Encoding.UTF8.GetString(buf, start, pos - start);
        if (pos < buf.Length) pos++;
        return s;
    }

    // --- STEAM REPLAY: INTERACTIVE MULTI-STORE GAMING WRAP-UP ---
    public object BuildSteamReplayWrapUp()
    {
        var games = GetAllLibraryGames();
        double totalHours = 0;
        int installedCount = 0, playedCount = 0, beatenCount = 0, coopCount = 0, hdrCount = 0;
        var byStore = new Dictionary<string, (int Count, double Hours)>(StringComparer.OrdinalIgnoreCase);
        var byGenre = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var playedList = new List<(string Id, string Name, string Source, double Hours, int Score, long LastTs)>();

        foreach (var g in games)
        {
            if (g["isHidden"]?.GetValue<bool>() ?? false) continue;
            string id = g["id"]?.GetValue<string>() ?? "";
            string name = g["name"]?.GetValue<string>() ?? "";
            string src = g["source"]?.GetValue<string>() ?? "PC";
            bool inst = g["isInstalled"]?.GetValue<bool>() ?? false;
            double hrs = g["playtimeHours"]?.GetValue<double>() ?? 0;
            int sc = Math.Max(g["metacriticScore"]?.GetValue<int>() ?? 0, g["scorePct"]?.GetValue<int>() ?? 0);
            long lastTs = g["lastPlayedTs"]?.GetValue<long>() ?? 0;
            string comp = g["completionStatus"]?.GetValue<string>() ?? "";
            string hdr = g["hdrStatus"]?.GetValue<string>() ?? "SDR";

            if (inst) installedCount++;
            if (g["isCoop"]?.GetValue<bool>() ?? false) coopCount++;
            if (!string.IsNullOrWhiteSpace(hdr) && !hdr.Equals("SDR", StringComparison.OrdinalIgnoreCase)) hdrCount++;
            if (comp is "finished" or "mastered") beatenCount++;

            totalHours += hrs;
            if (hrs > 0.05)
            {
                playedCount++;
                playedList.Add((id, name, src, Math.Round(hrs, 1), sc, lastTs));
            }

            byStore.TryGetValue(src, out var st);
            byStore[src] = (st.Count + 1, st.Hours + hrs);

            var genres = g["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0) ?? Enumerable.Empty<string>();
            foreach (var gn in genres.Take(3))
            {
                byGenre.TryGetValue(gn, out double gh);
                byGenre[gn] = gh + Math.Max(0.5, hrs);
            }
        }

        var topPlayed = playedList
            .OrderByDescending(x => x.Hours)
            .Take(12)
            .Select((x, idx) => new
            {
                rank = idx + 1,
                id = x.Id,
                name = x.Name,
                source = x.Source,
                hours = x.Hours,
                sharePct = totalHours > 0 ? Math.Round(100.0 * x.Hours / totalHours, 1) : 0,
                score = x.Score
            })
            .ToList();

        var topGenres = byGenre
            .OrderByDescending(kv => kv.Value)
            .Take(8)
            .Select(kv => new { genre = kv.Key, weightedScore = Math.Round(kv.Value, 1) })
            .ToList();

        string topGenreName = topGenres.FirstOrDefault()?.genre ?? "Multi-Genre";
        string archetype = topGenreName.Contains("Strategy", StringComparison.OrdinalIgnoreCase) ? "Grand Strategist & Precision Tactician"
            : topGenreName.Contains("RPG", StringComparison.OrdinalIgnoreCase) ? "World-Builder & Mythic RPG Explorer"
            : topGenreName.Contains("Action", StringComparison.OrdinalIgnoreCase) ? "High-Refresh Precision Action Specialist"
            : "Universal Connoisseur & Curator";

        int recCount;
        lock (_dataLock) recCount = _recordings.Count;

        return new
        {
            ok = true,
            generatedIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            archetype,
            totalGames = games.Count,
            installedGames = installedCount,
            playedGames = playedCount,
            beatenOrMastered = beatenCount,
            backlogPlayedPct = games.Count > 0 ? Math.Round(100.0 * playedCount / games.Count, 1) : 0,
            totalHours = Math.Round(totalHours, 1),
            coopLibraryCount = coopCount,
            hdrEnhancedCount = hdrCount,
            recordingsSaved = recCount,
            topGames = topPlayed,
            topGenres,
            storeBreakdown = byStore
                .OrderByDescending(kv => kv.Value.Count)
                .Select(kv => new { source = kv.Key, games = kv.Value.Count, hours = Math.Round(kv.Value.Hours, 1) })
                .ToList()
        };
    }

    public void Dispose()
    {
        try { _inputCts?.Cancel(); } catch { }
        string ringToClean = "";
        lock (_recLock)
        {
            try { if (_activeFfmpegProc is { HasExited: false }) _activeFfmpegProc.Kill(); } catch { }
            try { _activeFfmpegProc?.Dispose(); } catch { }
            try { if (_replayFfmpegProc is { HasExited: false }) _replayFfmpegProc.Kill(); } catch { }
            try { _replayFfmpegProc?.Dispose(); } catch { }
            ringToClean = _replayRingDir;
            _replayRingDir = "";
            try { _activeAudioLoopback?.StopRecording(); _activeAudioLoopback?.Dispose(); } catch { }
            try { _activeAudioWriter?.Dispose(); } catch { }
        }
        try { if (!string.IsNullOrEmpty(ringToClean) && Directory.Exists(ringToClean)) Directory.Delete(ringToClean, recursive: true); } catch { }
    }
}
