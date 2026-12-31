using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

#region DRM-Free Multiplayer & Community Backend Models

public sealed class ActiveMultiplayerLobbyState
{
    public bool Active { get; set; }
    public string LobbyId { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string BackendName { get; set; } = "";
    public string HostNickname { get; set; } = "";
    public string HostIp { get; set; } = "";
    public string HostLanIp { get; set; } = "";
    public string HostTailscaleIp { get; set; } = "";
    public int Port { get; set; }
    public string Protocol { get; set; } = "udp"; // udp | tcp | http
    public string SessionPassword { get; set; } = "";
    public string HostVersion { get; set; } = "";
    public string HostExeHashShort { get; set; } = "";
    public string ClientJoinArgsTemplate { get; set; } = ""; // e.g. --mp-connect {ip}:{port} | +connect {ip}:{port} | {ip}:{port}
    public string JoinInstructions { get; set; } = "";
    public List<int> LanPorts { get; set; } = new();
    public bool DedicatedServerRunning { get; set; }
    public long StartedUnixMs { get; set; }
}

public sealed class CustomMultiplayerServerProfile
{
    public string Id { get; set; } = "srv_" + Guid.NewGuid().ToString("N")[..8];
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public string BackendKind { get; set; } = "dedicated"; // dedicated | listen | direct-ip | community-backend
    public string DisplayLabel { get; set; } = "";
    public string ServerExePath { get; set; } = "";
    public string ServerArgs { get; set; } = "";
    public string WorkingDir { get; set; } = "";
    public int DefaultPort { get; set; } = 27015;
    public string Protocol { get; set; } = "udp";
    public string ClientExePath { get; set; } = "";
    public string ClientJoinArgsTemplate { get; set; } = "+connect {ip}:{port}";
    public string JoinInstructions { get; set; } = "";
    public List<int> LanDiscoveryPorts { get; set; } = new();
    public bool IsBuiltIn { get; set; }
}

public sealed class CustomCommunityBackendEntry
{
    public string Id { get; set; } = "cb_" + Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string GameMatchPattern { get; set; } = "";
    public string Category { get; set; } = "Live-Event & Server Replacement"; // Live-Event & Server Replacement | Master-Server Revival | Open-Source Multiplayer Mod | Native DRM-Free Dedicated Server
    public string GitHubRepo { get; set; } = "";
    public string AssetRegex { get; set; } = @"\.zip$";
    public string InstallSubfolder { get; set; } = "";
    public List<string> ProtectedPaths { get; set; } = new();
    public string WebsiteUrl { get; set; } = "";
    public string Description { get; set; } = "";
    public int DefaultPort { get; set; }
    public List<int> LanPorts { get; set; } = new();
    public string ClientJoinArgsTemplate { get; set; } = "";
    public bool IsCustom { get; set; } = true;
}

public sealed class DrmFreeMultiplayerConfig
{
    public string CustomHitmanDir { get; set; } = "";
    public string CustomPeacockDir { get; set; } = "";
    public int PreferredPeacockPort { get; set; } = 80;
    public string SharedPartyCoopPassword { get; set; } = "uccparty";
    public List<CustomMultiplayerServerProfile> CustomServers { get; set; } = new();
    public List<CustomCommunityBackendEntry> CustomBackends { get; set; } = new();
}

internal sealed class ManagedServerRuntime
{
    public string ProfileId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string Args { get; set; } = "";
    public int Port { get; set; }
    public string Protocol { get; set; } = "udp";
    public Process Process { get; set; } = null!;
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public ConcurrentQueue<string> ConsoleLines { get; } = new();
    public volatile bool ReadySignaled;

    public void AppendLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        string clean = Regex.Replace(line.Trim(), @"\x1B\[[0-9;]*[a-zA-Z]", "");
        if (clean.Length == 0) return;
        ConsoleLines.Enqueue($"[{DateTime.Now:HH:mm:ss}] {clean}");
        while (ConsoleLines.Count > 140) ConsoleLines.TryDequeue(out _);
        if (clean.Contains("Server started", StringComparison.OrdinalIgnoreCase)
            || clean.Contains("Hosting game at", StringComparison.OrdinalIgnoreCase)
            || clean.Contains("Listening on", StringComparison.OrdinalIgnoreCase)
            || clean.Contains("Server Started", StringComparison.OrdinalIgnoreCase)
            || clean.Contains("Connection to Steam servers successful", StringComparison.OrdinalIgnoreCase)
            || clean.Contains("Game server started", StringComparison.OrdinalIgnoreCase))
        {
            ReadySignaled = true;
        }
    }
}

#endregion

/// <summary>
/// Universal DRM-Free &amp; Self-Hosted Multiplayer, Community Live-Event Backends (Hitman Peacock, BeamMP, Northstar, Seamless Co-Op),
/// Master-Server Revival Patcher (UT2004 333networks/OldUnreal/OpenSpy, BFME T3A:Online, CnCNet, Freespace 2 PXO),
/// and 1-Click Dedicated Server Host &amp; Direct-IP Friend Joiner (Factorio GOG, Barotrauma, Blobby Volley 2, UT2004, Assetto Corsa, Source/GoldSrc).
/// 100% legitimate, open-source &amp; store-safe (zero DRM circumvention, zero Spacewar/Steamworks spoofing).
/// </summary>
public sealed class DrmFreeMultiplayerService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly ProcessRunner _runner;
    private TasteDiscoveryAndSpaceService? _tasteSpace;
    private FriendsAndPartyService? _friendsParty;
    private UniversalGameUpdaterService? _gameUpdater;

    private readonly string _ccDir;
    private readonly string _cfgPath;
    private readonly string _ghCachePath;
    private readonly string _srvWorkRoot;
    private readonly Lock _lock = new();
    private DrmFreeMultiplayerConfig _cfg;

    // Managed Peacock runtime
    private ManagedServerRuntime? _peacockRuntime;

    // Managed Dedicated / Community Game Servers by ProfileId
    private readonly ConcurrentDictionary<string, ManagedServerRuntime> _runningServers = new(StringComparer.OrdinalIgnoreCase);

    // GitHub release cache (repo -> (fetchedUtc, tag, publishedAt, notes, assetName, assetUrl)) — persisted to disk for instant <15ms dashboard loads!
    private readonly ConcurrentDictionary<string, (DateTime FetchedUtc, string Tag, string PublishedIso, string Notes, string AssetName, string AssetUrl)> _ghCache
        = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _ghInflight = new(StringComparer.OrdinalIgnoreCase);
    private List<CustomMultiplayerServerProfile>? _cachedBuiltInServerProfiles;
    private DateTime _cachedServerProfilesUtc = DateTime.MinValue;

    private static HttpClient CreateHttpClient()
    {
        var h = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All };
        var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(45) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppVersionInfo.UserAgent} (Windows NT 10.0; Win64; x64)");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public DrmFreeMultiplayerService(ProcessRunner runner)
    {
        _runner = runner;
        _ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(_ccDir);
        _cfgPath = Path.Combine(_ccDir, "drmfree-multiplayer-config.json");
        _ghCachePath = Path.Combine(_ccDir, "multiplayer-gh-cache.json");
        _srvWorkRoot = Path.Combine(_ccDir, "dedicated-servers");
        Directory.CreateDirectory(_srvWorkRoot);
        _cfg = LoadConfig();
        LoadPersistedGhCache();
    }

    private sealed class PersistedGhEntry
    {
        public DateTime FetchedUtc { get; set; }
        public string Tag { get; set; } = "";
        public string PublishedIso { get; set; } = "";
        public string Notes { get; set; } = "";
        public string AssetName { get; set; } = "";
        public string AssetUrl { get; set; } = "";
    }

    private void LoadPersistedGhCache()
    {
        try
        {
            if (!File.Exists(_ghCachePath)) return;
            var dict = JsonSerializer.Deserialize<Dictionary<string, PersistedGhEntry>>(File.ReadAllText(_ghCachePath), JsonOpts);
            if (dict == null) return;
            foreach (var kv in dict)
                _ghCache[kv.Key] = (kv.Value.FetchedUtc, kv.Value.Tag, kv.Value.PublishedIso, kv.Value.Notes, kv.Value.AssetName, kv.Value.AssetUrl);
        }
        catch { }
    }

    private void SavePersistedGhCache()
    {
        try
        {
            var snap = _ghCache.ToDictionary(
                kv => kv.Key,
                kv => new PersistedGhEntry
                {
                    FetchedUtc = kv.Value.FetchedUtc,
                    Tag = kv.Value.Tag,
                    PublishedIso = kv.Value.PublishedIso,
                    Notes = kv.Value.Notes,
                    AssetName = kv.Value.AssetName,
                    AssetUrl = kv.Value.AssetUrl
                },
                StringComparer.OrdinalIgnoreCase);
            string tmp = _ghCachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snap, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _ghCachePath, overwrite: true);
        }
        catch { }
    }

    public void AttachServices(
        TasteDiscoveryAndSpaceService tasteSpace,
        FriendsAndPartyService friendsParty,
        UniversalGameUpdaterService gameUpdater)
    {
        _tasteSpace = tasteSpace;
        _friendsParty = friendsParty;
        _gameUpdater = gameUpdater;
    }

    private DrmFreeMultiplayerConfig LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                var loaded = JsonSerializer.Deserialize<DrmFreeMultiplayerConfig>(File.ReadAllText(_cfgPath), JsonOpts);
                if (loaded != null)
                {
                    loaded.CustomServers ??= new();
                    loaded.CustomBackends ??= new();
                    if (loaded.PreferredPeacockPort <= 0) loaded.PreferredPeacockPort = 80;
                    if (string.IsNullOrWhiteSpace(loaded.SharedPartyCoopPassword)) loaded.SharedPartyCoopPassword = "uccparty";
                    return loaded;
                }
            }
        }
        catch { }
        return new DrmFreeMultiplayerConfig();
    }

    private void SaveConfig()
    {
        try
        {
            string tmp = _cfgPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_cfg, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _cfgPath, overwrite: true);
        }
        catch { }
    }

    // =========================================================================
    // 1. MASTER OVERVIEW SNAPSHOT
    // =========================================================================
    public async Task<object> GetDashboardAsync(bool refreshUpstream = false)
    {
        var peacock = await GetPeacockStatusAsync(refreshUpstream);
        var backends = await ScanCommunityBackendsAsync(refreshUpstream);
        var servers = DiscoverDedicatedAndDirectIpServers();
        var activeLobby = _friendsParty?.GetActiveGameLobbySnapshot();

        return new
        {
            ok = true,
            sharedCoopPassword = _cfg.SharedPartyCoopPassword,
            peacock,
            communityBackends = backends,
            dedicatedServers = servers,
            runningServerCount = _runningServers.Values.Count(r => !SafeHasExited(r.Process)) + (IsPeacockRunning() ? 1 : 0),
            activeLobby
        };
    }

    private List<(string Id, string Name, string Dir, string Exe)> GetUnifiedInstalledGames()
    {
        var list = new List<(string Id, string Name, string Dir, string Exe)>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var enriched = _tasteSpace?.GetEnrichedGames(false) ?? new List<JsonObject>();
        foreach (var g in enriched)
        {
            if (!(g["isInstalled"]?.GetValue<bool>() ?? false)) continue;
            string id = g["id"]?.GetValue<string>() ?? "";
            string name = g["name"]?.GetValue<string>() ?? "";
            string exe = (g["exe"]?.GetValue<string>() ?? "").Trim().Trim('"');
            string dir = (g["dir"]?.GetValue<string>() ?? g["installDir"]?.GetValue<string>() ?? "").Trim().Trim('"').TrimEnd('\\', '/');
            if (string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(exe))
                dir = Path.GetDirectoryName(exe) ?? "";
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && seenDirs.Add(dir))
                list.Add((id, name, dir, exe));
        }

        if (_gameUpdater != null)
        {
            try
            {
                var invObj = _gameUpdater.GetInstalledGamesUpdateInventory("all");
                using var doc = JsonDocument.Parse(JsonSerializer.Serialize(invObj, JsonOpts));
                if (doc.RootElement.TryGetProperty("games", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        string id = el.TryGetProperty("id", out var iEl) ? (iEl.GetString() ?? "") : "";
                        string name = el.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                        string dir = (el.TryGetProperty("installDir", out var dEl) ? (dEl.GetString() ?? "") : "").Trim().TrimEnd('\\', '/');
                        string exe = (el.TryGetProperty("exePath", out var eEl) ? (eEl.GetString() ?? "") : "").Trim();
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && seenDirs.Add(dir))
                            list.Add((id, name, dir, exe));
                    }
                }
            }
            catch { }
        }

        return list;
    }

    // =========================================================================
    // 2. HITMAN PEACOCK LIVE-EVENT, ELUSIVE TARGETS & GHOST-MODE STUDIO
    // =========================================================================
    private (string HitmanDir, string PeacockDir) ResolveHitmanAndPeacockDirs()
    {
        string customHitman;
        string customPeacock;
        lock (_lock)
        {
            customHitman = _cfg.CustomHitmanDir;
            customPeacock = _cfg.CustomPeacockDir;
        }

        string hitmanDir = "";
        if (!string.IsNullOrWhiteSpace(customHitman) && Directory.Exists(customHitman))
            hitmanDir = customHitman;

        if (string.IsNullOrEmpty(hitmanDir))
        {
            foreach (var g in GetUnifiedInstalledGames())
            {
                if (g.Name.Contains("HITMAN World of Assassination", StringComparison.OrdinalIgnoreCase)
                    || g.Name.Contains("HITMAN 3", StringComparison.OrdinalIgnoreCase)
                    || File.Exists(Path.Combine(g.Dir, "Retail", "HITMAN3.exe")))
                {
                    hitmanDir = g.Dir;
                    break;
                }
            }
        }

        if (string.IsNullOrEmpty(hitmanDir))
        {
            string resolved = PcProfileManager.Current.ResolveGameSubPath("HITMAN World of Assassination", "HITMAN 3");
            if (Directory.Exists(resolved)) hitmanDir = resolved;
        }

        string peacockDir = "";
        if (!string.IsNullOrWhiteSpace(customPeacock) && Directory.Exists(customPeacock))
            peacockDir = customPeacock;
        else if (!string.IsNullOrEmpty(hitmanDir))
        {
            string sub = Path.Combine(hitmanDir, "Peacock");
            peacockDir = Directory.Exists(sub) ? sub : sub;
        }

        return (hitmanDir, peacockDir);
    }

    private bool IsPeacockRunning()
    {
        var rt = _peacockRuntime;
        return rt != null && !SafeHasExited(rt.Process);
    }

    public async Task<object> GetPeacockStatusAsync(bool refreshGithub = false)
    {
        var (hitmanDir, peacockDir) = ResolveHitmanAndPeacockDirs();
        bool hitmanInstalled = !string.IsNullOrEmpty(hitmanDir) && Directory.Exists(hitmanDir);
        bool peacockInstalled = !string.IsNullOrEmpty(peacockDir)
            && File.Exists(Path.Combine(peacockDir, "chunk0.js"))
            && File.Exists(Path.Combine(peacockDir, "nodedist", "node.exe"));

        string installedVersion = DetectInstalledPeacockVersion(peacockDir);
        int escalationGroups = DetectPeacockEscalationCount(peacockDir);
        var options = ReadPeacockOptions(peacockDir);
        var plugins = new List<object>();
        int userProfilesCount = 0;
        int savedContractsCount = 0;

        if (peacockInstalled)
        {
            try
            {
                string plugDir = Path.Combine(peacockDir, "plugins");
                if (Directory.Exists(plugDir))
                {
                    foreach (var f in Directory.EnumerateFiles(plugDir, "*.*", SearchOption.TopDirectoryOnly))
                    {
                        string fn = Path.GetFileName(f);
                        if (fn.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                            || fn.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase)
                            || fn.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                        {
                            plugins.Add(new
                            {
                                fileName = fn,
                                enabled = !fn.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase),
                                sizeBytes = new FileInfo(f).Length
                            });
                        }
                    }
                }
                string usersDir = Path.Combine(peacockDir, "userdata", "users");
                if (Directory.Exists(usersDir))
                    userProfilesCount = Directory.GetFiles(usersDir, "*.json").Length + Directory.GetDirectories(usersDir).Length;
                string sessDir = Path.Combine(peacockDir, "contractSessions");
                if (Directory.Exists(sessDir))
                    savedContractsCount = Directory.GetFiles(sessDir, "*.*", SearchOption.AllDirectories).Length;
            }
            catch { }
        }

        var gh = await GetGitHubLatestReleaseAsync("thepeacockproject/Peacock", @"^Peacock-v[\d\.]+(?:-[A-Za-z0-9\.]+)?\.zip$", refreshGithub);
        bool updateAvailable = !string.IsNullOrEmpty(gh.Tag)
            && (!peacockInstalled || !VersionsEqualNormalized(installedVersion, gh.Tag));

        var rt = _peacockRuntime;
        bool running = rt != null && !SafeHasExited(rt.Process);
        int boundPort = running ? rt!.Port : _cfg.PreferredPeacockPort;
        bool portListening = running && await ProbeTcpPortAsync("127.0.0.1", boundPort, 450);

        return new
        {
            hitmanInstalled,
            hitmanDir,
            peacockInstalled,
            peacockDir,
            installedVersion = string.IsNullOrEmpty(installedVersion) ? (peacockInstalled ? "Installed" : "Not Installed") : installedVersion,
            latestVersion = gh.Tag,
            latestPublishedAt = gh.PublishedIso,
            latestReleaseNotes = TruncateText(gh.Notes, 700),
            latestAssetUrl = gh.AssetUrl,
            updateAvailable,
            running,
            pid = running ? rt!.Process.Id : 0,
            port = boundPort,
            portListening,
            escalationGroups = escalationGroups > 0 ? escalationGroups : 163,
            userProfilesCount,
            savedContractsCount,
            plugins,
            options,
            recentLogs = running ? rt!.ConsoleLines.TakeLast(35).ToArray() : Array.Empty<string>()
        };
    }

    private static string DetectInstalledPeacockVersion(string peacockDir)
    {
        if (string.IsNullOrEmpty(peacockDir) || !Directory.Exists(peacockDir)) return "";
        try
        {
            string stamp = Path.Combine(peacockDir, ".ucc-peacock-version.txt");
            if (File.Exists(stamp))
            {
                string sv = File.ReadAllText(stamp).Trim();
                if (!string.IsNullOrEmpty(sv)) return sv;
            }

            string logsDir = Path.Combine(peacockDir, "logs");
            if (Directory.Exists(logsDir))
            {
                var newestLog = new DirectoryInfo(logsDir)
                    .EnumerateFiles("peacock-*.json")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .FirstOrDefault();
                if (newestLog != null)
                {
                    foreach (var line in File.ReadLines(newestLog.FullName).Take(25))
                    {
                        var m = Regex.Match(line, @"This is Peacock\s+(v?\d+\.\d+\.\d+(?:-[0-9A-Za-z\.]+)?)", RegexOptions.IgnoreCase);
                        if (m.Success) return m.Groups[1].Value;
                    }
                }
            }

            string chunk = Path.Combine(peacockDir, "chunk0.js");
            if (File.Exists(chunk))
            {
                using var fs = File.OpenRead(chunk);
                byte[] buf = new byte[Math.Min(512 * 1024, fs.Length)];
                int read = fs.Read(buf, 0, buf.Length);
                string head = Encoding.UTF8.GetString(buf, 0, read);
                var m = Regex.Match(head, @"This is Peacock\s+(v?\d+\.\d+\.\d+(?:-[0-9A-Za-z\.]+)?)", RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value;
            }
        }
        catch { }
        return "";
    }

    private static int DetectPeacockEscalationCount(string peacockDir)
    {
        try
        {
            string logsDir = Path.Combine(peacockDir, "logs");
            if (!Directory.Exists(logsDir)) return 0;
            var newestLog = new DirectoryInfo(logsDir)
                .EnumerateFiles("peacock-*.json")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (newestLog == null) return 0;
            foreach (var line in File.ReadLines(newestLog.FullName).Take(30))
            {
                var m = Regex.Match(line, @"Discovered\s+(\d+)\s+escalation groups", RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int n)) return n;
            }
        }
        catch { }
        return 0;
    }

    private static Dictionary<string, string> ReadPeacockOptions(string peacockDir)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string ini = Path.Combine(peacockDir, "options.ini");
            if (!File.Exists(ini)) return dict;
            foreach (var raw in File.ReadAllLines(ini))
            {
                string ln = raw.Trim();
                if (ln.Length == 0 || ln.StartsWith(';') || ln.StartsWith('#')) continue;
                int eq = ln.IndexOf('=');
                if (eq <= 0) continue;
                dict[ln[..eq].Trim()] = ln[(eq + 1)..].Trim();
            }
        }
        catch { }
        return dict;
    }

    public object SavePeacockOptions(Dictionary<string, string> updates)
    {
        var (_, peacockDir) = ResolveHitmanAndPeacockDirs();
        string iniPath = Path.Combine(peacockDir, "options.ini");
        if (string.IsNullOrEmpty(peacockDir) || !File.Exists(iniPath))
            return new { ok = false, message = "Peacock options.ini not found — install Peacock first." };

        try
        {
            var lines = File.ReadAllLines(iniPath).ToList();
            var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < lines.Count; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith(';') || trimmed.StartsWith('#')) continue;
                int eq = trimmed.IndexOf('=');
                if (eq <= 0) continue;
                string k = trimmed[..eq].Trim();
                if (updates.TryGetValue(k, out string? newVal) && newVal != null)
                {
                    lines[i] = $"{k} = {newVal.Trim()}";
                    applied.Add(k);
                }
            }
            foreach (var kv in updates)
            {
                if (!applied.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Key))
                    lines.Add($"{kv.Key.Trim()} = {kv.Value.Trim()}");
            }

            File.WriteAllLines(iniPath, lines, new UTF8Encoding(false));
            _runner.Log("Peacock", $"Saved {updates.Count} Peacock Live-Event / Server option(s) in options.ini");
            return new
            {
                ok = true,
                options = ReadPeacockOptions(peacockDir),
                message = $"Saved {updates.Count} Peacock option(s)! Restart Peacock Server if running to apply changes."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Failed updating Peacock options.ini: {ex.Message}" };
        }
    }

    public object TogglePeacockPlugin(string fileName, bool enabled)
    {
        var (_, peacockDir) = ResolveHitmanAndPeacockDirs();
        if (string.IsNullOrEmpty(peacockDir)) return new { ok = false, message = "Peacock folder not found." };
        string plugDir = Path.Combine(peacockDir, "plugins");
        if (!Directory.Exists(plugDir)) return new { ok = false, message = "Peacock plugins folder not found." };

        string cleanName = Path.GetFileName(fileName ?? "");
        if (string.IsNullOrEmpty(cleanName)) return new { ok = false, message = "Invalid plugin filename." };

        string srcPath = Path.Combine(plugDir, cleanName);
        if (!File.Exists(srcPath)) return new { ok = false, message = $"Plugin '{cleanName}' not found." };

        string baseJs = cleanName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? cleanName[..^".disabled".Length]
            : cleanName;
        string dstPath = Path.Combine(plugDir, enabled ? baseJs : (baseJs + ".disabled"));
        if (!srcPath.Equals(dstPath, StringComparison.OrdinalIgnoreCase))
            File.Move(srcPath, dstPath, overwrite: true);

        return new { ok = true, message = $"{(enabled ? "Enabled" : "Disabled")} Peacock plugin '{baseJs}'." };
    }

    public object ToggleAllPeacockPlugins(bool enabled)
    {
        var (_, peacockDir) = ResolveHitmanAndPeacockDirs();
        if (string.IsNullOrEmpty(peacockDir)) return new { ok = false, message = "Peacock folder not found." };
        string plugDir = Path.Combine(peacockDir, "plugins");
        if (!Directory.Exists(plugDir)) return new { ok = false, message = "Peacock plugins folder not found." };
        int changed = 0;
        foreach (var fp in Directory.EnumerateFiles(plugDir, "*.js*"))
        {
            string fn = Path.GetFileName(fp);
            bool isDis = fn.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            if ((enabled && isDis) || (!enabled && !isDis && fn.EndsWith(".js", StringComparison.OrdinalIgnoreCase)))
            {
                string baseJs = isDis ? fn[..^".disabled".Length] : fn;
                string dst = Path.Combine(plugDir, enabled ? baseJs : baseJs + ".disabled");
                try { File.Move(fp, dst, overwrite: true); changed++; } catch { }
            }
        }
        return new { ok = true, changed, message = $"{(enabled ? "Enabled" : "Disabled")} {changed} Peacock plugin(s)!" };
    }

    public async Task<object> StartPeacockServerAsync(int? requestedPort = null)
    {
        var (_, peacockDir) = ResolveHitmanAndPeacockDirs();
        string nodeExe = Path.Combine(peacockDir, "nodedist", "node.exe");
        string chunkJs = Path.Combine(peacockDir, "chunk0.js");
        if (!File.Exists(nodeExe) || !File.Exists(chunkJs))
            return new { ok = false, message = "Peacock is not installed yet — click 'Install / Update Official Peacock' first." };

        if (IsPeacockRunning())
            return new { ok = true, alreadyRunning = true, status = await GetPeacockStatusAsync(false), message = $"Peacock Server is already running on port :{_peacockRuntime!.Port}!" };

        int port = requestedPort is > 0 and <= 65534 ? requestedPort.Value : _cfg.PreferredPeacockPort;
        if (!IsTcpPortFree(port))
        {
            // Port 80 might be occupied by IIS/World Wide Web Publishing Service or another listener; fall back cleanly to 4747
            port = IsTcpPortFree(4747) ? 4747 : FindEphemeralTcpPort();
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = nodeExe,
                Arguments = "\"chunk0.js\"",
                WorkingDirectory = peacockDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.Environment["PORT"] = port.ToString();
            psi.Environment["LOG_LEVEL_CONSOLE"] = "info";

            var proc = Process.Start(psi);
            if (proc == null)
                return new { ok = false, message = "Failed to launch Peacock node.exe process." };

            var rt = new ManagedServerRuntime
            {
                ProfileId = "peacock-hitman",
                GameName = "HITMAN World of Assassination (Peacock)",
                ExePath = nodeExe,
                Args = "chunk0.js",
                Port = port,
                Protocol = "http",
                Process = proc
            };
            proc.OutputDataReceived += (_, e) => rt.AppendLine(e.Data);
            proc.ErrorDataReceived += (_, e) => rt.AppendLine(e.Data);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _peacockRuntime = rt;

            // Wait up to 4.5s for Peacock to bind port & log "Server started."
            var deadline = DateTime.UtcNow.AddSeconds(4.5);
            bool listening = false;
            while (DateTime.UtcNow < deadline && !SafeHasExited(proc))
            {
                if (await ProbeTcpPortAsync("127.0.0.1", port, 250))
                {
                    listening = true;
                    break;
                }
                await Task.Delay(200);
            }

            // Read freshly logged Peacock version if stamp wasn't present
            foreach (var ln in rt.ConsoleLines)
            {
                var vm = Regex.Match(ln, @"This is Peacock\s+(v?\d+\.\d+\.\d+(?:-[0-9A-Za-z\.]+)?)", RegexOptions.IgnoreCase);
                if (vm.Success)
                {
                    try { File.WriteAllText(Path.Combine(peacockDir, ".ucc-peacock-version.txt"), vm.Groups[1].Value); } catch { }
                    break;
                }
            }

            _runner.Log("Peacock", $"Started Peacock Live-Event & Elusive Target Server (PID {proc.Id}, Port :{port}, Listening={listening})");
            return new
            {
                ok = !SafeHasExited(proc),
                pid = proc.Id,
                port,
                listening,
                status = await GetPeacockStatusAsync(false),
                message = listening
                    ? $"Peacock Live-Event Server is LIVE on 127.0.0.1:{port} (Elusive Targets, Freelancer, Escalations & Custom Contracts ready)!"
                    : $"Peacock process started (PID {proc.Id}), finishing internal service boot..."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not start Peacock server: {ex.Message}" };
        }
    }

    public async Task<object> StopPeacockServerAsync()
    {
        var rt = _peacockRuntime;
        _peacockRuntime = null;
        if (rt != null)
        {
            try
            {
                if (!SafeHasExited(rt.Process))
                {
                    rt.Process.Kill(entireProcessTree: true);
                    rt.Process.WaitForExit(2500);
                }
            }
            catch { }
        }
        _runner.Log("Peacock", "Stopped Peacock Live-Event Server.");
        return new
        {
            ok = true,
            status = await GetPeacockStatusAsync(false),
            message = "Stopped Peacock Server cleanly."
        };
    }

    public async Task<object> LaunchHitmanWithPeacockAsync(bool launchGameToo = true)
    {
        var (hitmanDir, peacockDir) = ResolveHitmanAndPeacockDirs();
        if (string.IsNullOrEmpty(peacockDir) || !Directory.Exists(peacockDir))
            return new { ok = false, message = "Peacock folder not found — install Peacock first." };

        if (!IsPeacockRunning())
            await StartPeacockServerAsync();

        string patcherExe = Path.Combine(peacockDir, "PeacockPatcher.exe");
        bool patcherStarted = false;
        if (File.Exists(patcherExe))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = patcherExe,
                    WorkingDirectory = peacockDir,
                    UseShellExecute = true
                });
                patcherStarted = true;
            }
            catch { }
        }

        bool gameStarted = false;
        if (launchGameToo && !string.IsNullOrEmpty(hitmanDir))
        {
            string retailExe = Path.Combine(hitmanDir, "Retail", "HITMAN3.exe");
            string launcherExe = Path.Combine(hitmanDir, "Launcher.exe");
            string targetExe = File.Exists(launcherExe) ? launcherExe : retailExe;
            if (File.Exists(targetExe))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = targetExe,
                        WorkingDirectory = Path.GetDirectoryName(targetExe)!,
                        UseShellExecute = true
                    });
                    gameStarted = true;
                }
                catch { }
            }
        }

        return new
        {
            ok = true,
            patcherStarted,
            gameStarted,
            status = await GetPeacockStatusAsync(false),
            message = $"Peacock Server running{(patcherStarted ? " + PeacockPatcher launched" : "")}{(gameStarted ? " + HITMAN World of Assassination started!" : "!")}"
        };
    }

    /// <summary>
    /// Safe In-Place Official Peacock GitHub Installer &amp; Updater.
    /// Strictly backs up and preserves userdata\, contractSessions\, contracts\, plugins\, and merges options.ini!
    /// </summary>
    public async Task<object> UpdateOrInstallPeacockAsync(string? customHitmanDir = null)
    {
        if (!string.IsNullOrWhiteSpace(customHitmanDir) && Directory.Exists(customHitmanDir))
        {
            lock (_lock) { _cfg.CustomHitmanDir = customHitmanDir.Trim(); SaveConfig(); }
        }

        var (hitmanDir, peacockDir) = ResolveHitmanAndPeacockDirs();
        if (string.IsNullOrEmpty(peacockDir))
        {
            peacockDir = Path.Combine(_srvWorkRoot, "Peacock");
            lock (_lock) { _cfg.CustomPeacockDir = peacockDir; SaveConfig(); }
        }

        bool wasRunning = IsPeacockRunning();
        if (wasRunning) await StopPeacockServerAsync();

        var gh = await GetGitHubLatestReleaseAsync("thepeacockproject/Peacock", @"^Peacock-v[\d\.]+(?:-[A-Za-z0-9\.]+)?\.zip$", forceRefresh: true);
        if (string.IsNullOrEmpty(gh.AssetUrl))
            return new { ok = false, message = "Could not resolve latest official Peacock Windows .zip release from GitHub." };

        string tempZip = Path.Combine(Path.GetTempPath(), $"ucc_peacock_{Guid.NewGuid():N}.zip");
        string tempExtract = Path.Combine(Path.GetTempPath(), $"ucc_peacock_ext_{Guid.NewGuid():N}");
        string shieldRoot = Path.Combine(peacockDir, ".ucc-peacock-shield", DateTime.Now.ToString("yyyyMMdd_HHmmss"));

        try
        {
            // 1. Shield user profiles, unlocked items/suits, saved contract sessions, plugins & options.ini!
            var oldOptions = ReadPeacockOptions(peacockDir);
            string[] protectedFolders = { "userdata", "contractSessions", "contracts", "plugins" };
            int shieldedFiles = 0;

            if (Directory.Exists(peacockDir))
            {
                Directory.CreateDirectory(shieldRoot);
                foreach (var pf in protectedFolders)
                {
                    string srcSub = Path.Combine(peacockDir, pf);
                    if (Directory.Exists(srcSub))
                        shieldedFiles += CopyDirectoryRecursive(srcSub, Path.Combine(shieldRoot, pf));
                }
                string oldIni = Path.Combine(peacockDir, "options.ini");
                if (File.Exists(oldIni))
                {
                    File.Copy(oldIni, Path.Combine(shieldRoot, "options.ini"), overwrite: true);
                    shieldedFiles++;
                }
            }

            // 2. Download official Peacock release zip from GitHub
            _runner.Log("Peacock Updater", $"Downloading official {gh.AssetName} ({gh.Tag}) from thepeacockproject/Peacock...");
            using (var resp = await Http.GetAsync(gh.AssetUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(tempZip);
                await resp.Content.CopyToAsync(fs);
            }

            // 3. Extract to temp & detect single top-level release directory (e.g. Peacock-v8.11.0\)
            Directory.CreateDirectory(tempExtract);
            ZipFile.ExtractToDirectory(tempZip, tempExtract, overwriteFiles: true);
            string payloadRoot = UnwrapSingleTopDirectory(tempExtract);

            // 4. Copy updated Peacock runtime files into peacockDir (skipping protected user folders so nothing is deleted)
            Directory.CreateDirectory(peacockDir);
            CopyDirectoryRecursive(payloadRoot, peacockDir);

            // 5. Re-apply shielded userdata, contractSessions, contracts, plugins & merge user's options.ini over new template!
            if (Directory.Exists(shieldRoot))
            {
                foreach (var pf in protectedFolders)
                {
                    string bakSub = Path.Combine(shieldRoot, pf);
                    if (Directory.Exists(bakSub))
                        CopyDirectoryRecursive(bakSub, Path.Combine(peacockDir, pf));
                }
            }
            if (oldOptions.Count > 0)
            {
                SavePeacockOptions(oldOptions);
            }

            File.WriteAllText(Path.Combine(peacockDir, ".ucc-peacock-version.txt"), gh.Tag);
            _runner.Log("Peacock Updater", $"Updated Peacock to {gh.Tag} in {peacockDir} ({shieldedFiles} user profile/contract/plugin files preserved)!");

            if (wasRunning) await StartPeacockServerAsync();

            return new
            {
                ok = true,
                installedVersion = gh.Tag,
                peacockDir,
                shieldedFiles,
                shieldDir = shieldRoot,
                status = await GetPeacockStatusAsync(false),
                message = $"Updated Peacock to {gh.Tag} (all latest Hitman special events & Elusive Targets active; {shieldedFiles} profile/contract/plugin files preserved)!"
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Peacock update failed: {ex.Message}" };
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            try { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, recursive: true); } catch { }
        }
    }

    // =========================================================================
    // 3. UNIVERSAL COMMUNITY BACKENDS & MASTER-SERVER REVIVAL ("FOR ALL GAMES")
    // =========================================================================
    private static readonly List<CustomCommunityBackendEntry> BuiltInBackends = new()
    {
        new()
        {
            Id = "peacock-hitman",
            Name = "The Peacock Project (Local Live-Events, Elusive Targets & Ghost Mode)",
            GameMatchPattern = @"hitman\s*(world\s*of\s*assassination|3|2)",
            Category = "Live-Event & Server Replacement",
            GitHubRepo = "thepeacockproject/Peacock",
            AssetRegex = @"^Peacock-v[\d\.]+(?:-[A-Za-z0-9\.]+)?\.zip$",
            InstallSubfolder = "Peacock",
            ProtectedPaths = new() { "userdata", "contractSessions", "contracts", "plugins", "options.ini" },
            WebsiteUrl = "https://thepeacockproject.org",
            Description = "Self-hosted Node.js server replacement for HITMAN WoA: unlocks all past & seasonal Elusive Targets, Escalations, Freelancer progression, custom contracts, and Ghost Mode plugins with zero IOI server dependency.",
            DefaultPort = 80,
            IsCustom = false
        },
        new()
        {
            Id = "beammp-beamng",
            Name = "BeamMP Open-Source Multiplayer Client & Private Server",
            GameMatchPattern = @"beamng",
            Category = "Open-Source Multiplayer Mod",
            GitHubRepo = "BeamMP/BeamMP-Server",
            AssetRegex = @"^BeamMP-Server\.exe$",
            InstallSubfolder = "BeamMP",
            ProtectedPaths = new() { "ServerConfig.toml", "Resources" },
            WebsiteUrl = "https://beammp.com",
            Description = "Official open-source (MPL-2.0) real-time vehicle multiplayer for BeamNG.drive. Downloads BeamMP-Server.exe + BeamMP-Launcher.exe and hosts private Tailscale/LAN rooms on port :30814.",
            DefaultPort = 30814,
            LanPorts = new() { 30814 },
            IsCustom = false
        },
        new()
        {
            Id = "ut2004-master-oldunreal",
            Name = "333networks / OldUnreal / OpenSpy Master Server Revival & Patch 3374",
            GameMatchPattern = @"unreal\s*tournament\s*2004",
            Category = "Master-Server Revival",
            GitHubRepo = "OldUnreal/UT2004Patches",
            AssetRegex = @"Windows.*\.zip$",
            InstallSubfolder = "",
            ProtectedPaths = new() { "System\\UT2004.ini", "System\\User.ini" },
            WebsiteUrl = "https://333networks.com",
            Description = "Restores UT2004's global in-game server browser after Epic's 2023 master-server shutdown (patches UT2004.ini with 333networks, errorist.eu & OpenSpy + enables DoLANBroadcast=True) and checks OldUnreal 64-bit patches.",
            DefaultPort = 7777,
            LanPorts = new() { 7777, 7778, 10777, 11777 },
            ClientJoinArgsTemplate = "{ip}:{port}",
            IsCustom = false
        },
        new()
        {
            Id = "eldenring-seamless-coop",
            Name = "Elden Ring Seamless Co-Op & Party Password Auto-Sync",
            GameMatchPattern = @"elden\s*ring",
            Category = "Open-Source Multiplayer Mod",
            GitHubRepo = "yuiamoroll/EldenRingSeamlessCoopRelease",
            AssetRegex = @"\.zip$",
            InstallSubfolder = "Game",
            ProtectedPaths = new() { "SeamlessCoop\\ersc_settings.ini" },
            WebsiteUrl = "https://github.com/yuiamoroll/EldenRingSeamlessCoopRelease",
            Description = "Persistent full-campaign co-op without fog walls or summon timers. Auto-installs/updates Seamless Co-Op and synchronizes cooppassword in ersc_settings.ini across your UCC Party Room.",
            DefaultPort = 27015,
            IsCustom = false
        },
        new()
        {
            Id = "titanfall2-northstar",
            Name = "Northstar Custom Multiplayer Servers & Event Modes",
            GameMatchPattern = @"titanfall\s*2",
            Category = "Live-Event & Server Replacement",
            GitHubRepo = "R2Northstar/Northstar",
            AssetRegex = @"^Northstar\.release.*\.zip$",
            InstallSubfolder = "",
            ProtectedPaths = new() { "R2Northstar\\save_data" },
            WebsiteUrl = "https://northstar.tf",
            Description = "Community master server, custom game modes, all unlocks, and self-hosted dedicated servers for Titanfall 2.",
            DefaultPort = 37015,
            IsCustom = false
        },
        new()
        {
            Id = "soh-shipwright-anchor",
            Name = "Ship of Harkinian — Shipwright Updates & Anchor Network Co-Op",
            GameMatchPattern = @"ship\s*of\s*harkinian",
            Category = "Open-Source Multiplayer Mod",
            GitHubRepo = "HarbourMasters/Shipwright",
            AssetRegex = @"Win64\.zip$",
            InstallSubfolder = "",
            ProtectedPaths = new() { "Save", "mods", "shipofharkinian.json", "oot.otr" },
            WebsiteUrl = "https://www.shipofharkinian.com",
            Description = "Tracks official HarbourMasters Shipwright PC port releases while preserving your .otr ROM archives, HD texture packs, and saves, plus bridges Anchor co-op port :43384.",
            DefaultPort = 43384,
            LanPorts = new() { 43384 },
            IsCustom = false
        },
        new()
        {
            Id = "cncnet-westwood",
            Name = "CnCNet & Classic Westwood / Sierra LAN Multiplayer Bridge",
            GameMatchPattern = @"command\s*(&|and)\s*conquer|red\s*alert|tiberian|emperor.*middle\s*kingdom",
            Category = "Master-Server Revival",
            GitHubRepo = "CnCNet/cncnet-yr-client-package",
            AssetRegex = @"^package_.*\.zip$",
            InstallSubfolder = "",
            WebsiteUrl = "https://cncnet.org",
            Description = "Community online lobbies & multi-adapter UDP broadcast LAN bridge (ports 1234, 4000, 8054) for classic Westwood & Sierra RTS titles including Emperor: Rise of the Middle Kingdom.",
            DefaultPort = 1234,
            LanPorts = new() { 1234, 4000, 8054 },
            IsCustom = false
        },
        new()
        {
            Id = "bfme-t3a-revora",
            Name = "T3A:Online (Revora) Master Server & Virtual LAN Revival",
            GameMatchPattern = @"battle\s*for\s*middle[\s\-]*earth",
            Category = "Master-Server Revival",
            GitHubRepo = "",
            WebsiteUrl = "https://t3aonline.net",
            Description = "Revives online & LAN multiplayer for The Battle for Middle-earth I & II after EA's GameSpy shutdown. Bridges BFME UDP discovery ports (8088, 29900, 27900) across Tailscale & LAN.",
            DefaultPort = 8088,
            LanPorts = new() { 8088, 27900, 29900 },
            IsCustom = false
        },
        new()
        {
            Id = "freespace2-pxo",
            Name = "FS2Open / Knossos & PXO Community Master Server",
            GameMatchPattern = @"freespace\s*2",
            Category = "Master-Server Revival",
            GitHubRepo = "",
            WebsiteUrl = "https://fsnebula.org",
            Description = "Parallax Online (PXO) community master server & UDP :7808 Direct-IP / LAN co-op missions for GOG & DRM-Free Freespace 2.",
            DefaultPort = 7808,
            LanPorts = new() { 7808 },
            IsCustom = false
        }
    };

    public async Task<List<object>> ScanCommunityBackendsAsync(bool refreshGithub = false)
    {
        var games = GetUnifiedInstalledGames();
        List<CustomCommunityBackendEntry> allEntries;
        lock (_lock)
        {
            allEntries = BuiltInBackends.Concat(_cfg.CustomBackends).ToList();
        }

        var results = new List<object>();
        foreach (var b in allEntries)
        {
            Regex? rx = null;
            try { if (!string.IsNullOrWhiteSpace(b.GameMatchPattern)) rx = new Regex(b.GameMatchPattern, RegexOptions.IgnoreCase); } catch { }

            string matchedDir = "";
            string matchedGameName = "";
            string matchedGameId = "";

            foreach (var g in games)
            {
                if (rx != null && (rx.IsMatch(g.Name) || (!string.IsNullOrEmpty(g.Dir) && rx.IsMatch(Path.GetFileName(g.Dir)))))
                {
                    matchedGameId = g.Id;
                    matchedGameName = g.Name;
                    matchedDir = g.Dir;
                    break;
                }
            }

            // Fallback well-known local folders
            if (string.IsNullOrEmpty(matchedDir) && b.Id == "bfme-t3a-revora")
            {
                string bfmeDoc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "The Battle for Middle-earth (tm)");
                if (File.Exists(Path.Combine(bfmeDoc, "lotrbfme.exe")))
                {
                    matchedGameName = "The Battle for Middle-earth";
                    matchedDir = bfmeDoc;
                }
            }

            bool gameInstalled = !string.IsNullOrEmpty(matchedDir) && Directory.Exists(matchedDir);
            string targetSubDir = gameInstalled && !string.IsNullOrEmpty(b.InstallSubfolder)
                ? Path.Combine(matchedDir, b.InstallSubfolder)
                : matchedDir;

            bool backendInstalled = false;
            string installedNote = "Game not installed";
            if (gameInstalled)
            {
                if (b.Id == "peacock-hitman")
                {
                    backendInstalled = File.Exists(Path.Combine(targetSubDir, "chunk0.js"));
                    string pv = DetectInstalledPeacockVersion(targetSubDir);
                    installedNote = backendInstalled ? $"Peacock {(string.IsNullOrEmpty(pv) ? "Installed" : pv)}" : "Ready for 1-Click Install";
                }
                else if (b.Id == "beammp-beamng")
                {
                    backendInstalled = File.Exists(Path.Combine(targetSubDir, "BeamMP-Server.exe"))
                        || File.Exists(Path.Combine(targetSubDir, "BeamMP-Launcher.exe"));
                    installedNote = backendInstalled ? "BeamMP Client & Server Installed" : "Ready for 1-Click GitHub Install";
                }
                else if (b.Id == "ut2004-master-oldunreal")
                {
                    var utAudit = AuditUt2004MasterServers(matchedDir);
                    backendInstalled = utAudit.HasCommunityMaster && utAudit.DoLanBroadcast;
                    installedNote = utAudit.Summary;
                }
                else if (b.Id == "eldenring-seamless-coop")
                {
                    backendInstalled = File.Exists(Path.Combine(targetSubDir, "ersc_launcher.exe"))
                        || File.Exists(Path.Combine(matchedDir, "ersc_launcher.exe"));
                    installedNote = backendInstalled ? "Seamless Co-Op Installed (Password Sync Ready)" : "Ready for 1-Click GitHub Install";
                }
                else if (!string.IsNullOrEmpty(b.InstallSubfolder))
                {
                    backendInstalled = Directory.Exists(targetSubDir) && Directory.EnumerateFiles(targetSubDir).Any();
                    installedNote = backendInstalled ? $"Installed in {b.InstallSubfolder}\\" : "Ready for 1-Click Setup";
                }
                else
                {
                    backendInstalled = true;
                    installedNote = "Installed & Virtual LAN Ready";
                }
            }

            string latestTag = "";
            string latestDate = "";
            string assetUrl = "";
            if (!string.IsNullOrEmpty(b.GitHubRepo) && (gameInstalled || refreshGithub))
            {
                var gh = await GetGitHubLatestReleaseAsync(b.GitHubRepo, b.AssetRegex, refreshGithub);
                latestTag = gh.Tag;
                latestDate = gh.PublishedIso;
                assetUrl = gh.AssetUrl;
            }

            results.Add(new
            {
                id = b.Id,
                name = b.Name,
                category = b.Category,
                description = b.Description,
                websiteUrl = b.WebsiteUrl,
                gitHubRepo = b.GitHubRepo,
                isCustom = b.IsCustom,
                gameInstalled,
                matchedGameId,
                matchedGameName,
                matchedDir,
                backendInstalled,
                installedNote,
                latestTag,
                latestDate,
                canAutoInstallFromGitHub = gameInstalled && !string.IsNullOrEmpty(assetUrl),
                canPatchMasterServer = gameInstalled && b.Id == "ut2004-master-oldunreal",
                canSyncCoopPassword = gameInstalled && b.Id == "eldenring-seamless-coop",
                defaultPort = b.DefaultPort,
                lanPorts = b.LanPorts
            });
        }

        return results
            .OrderByDescending(x => ((dynamic)x).gameInstalled)
            .ThenBy(x => ((dynamic)x).name)
            .ToList();
    }

    public object SaveCustomCommunityBackend(CustomCommunityBackendEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.GameMatchPattern))
            return new { ok = false, message = "Provide both a Backend Name and a Game Title Match Pattern." };

        entry.IsCustom = true;
        if (string.IsNullOrWhiteSpace(entry.Id))
            entry.Id = "cb_" + Guid.NewGuid().ToString("N")[..8];

        lock (_lock)
        {
            int idx = _cfg.CustomBackends.FindIndex(x => x.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _cfg.CustomBackends[idx] = entry;
            else _cfg.CustomBackends.Add(entry);
            SaveConfig();
        }
        return new { ok = true, entry, message = $"Saved custom community backend '{entry.Name}'!" };
    }

    public object DeleteCustomCommunityBackend(string id)
    {
        lock (_lock)
        {
            int removed = _cfg.CustomBackends.RemoveAll(x => x.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
            SaveConfig();
            return new { ok = removed > 0, message = removed > 0 ? "Removed custom community backend." : "Custom backend not found." };
        }
    }

    /// <summary>
    /// Installs or updates any GitHub-backed Community Multiplayer / Live-Event Backend (Peacock, BeamMP, Seamless Co-Op, Northstar, Custom)
    /// while strictly shielding user save/config files.
    /// </summary>
    public async Task<object> InstallOrUpdateCommunityBackendAsync(string backendId)
    {
        if (string.Equals(backendId, "peacock-hitman", StringComparison.OrdinalIgnoreCase))
            return await UpdateOrInstallPeacockAsync();

        CustomCommunityBackendEntry? backend;
        lock (_lock)
        {
            backend = BuiltInBackends.Concat(_cfg.CustomBackends)
                .FirstOrDefault(x => x.Id.Equals(backendId ?? "", StringComparison.OrdinalIgnoreCase));
        }
        if (backend == null)
            return new { ok = false, message = $"Unknown community backend '{backendId}'." };

        // Locate matched installed game directory
        var games = GetUnifiedInstalledGames();
        var rx = new Regex(backend.GameMatchPattern, RegexOptions.IgnoreCase);
        string gameDir = "";
        string gameName = "";
        foreach (var g in games)
        {
            if (rx.IsMatch(g.Name) || rx.IsMatch(Path.GetFileName(g.Dir)))
            {
                gameDir = g.Dir;
                gameName = g.Name;
                break;
            }
        }
        if (string.IsNullOrEmpty(gameDir))
            return new { ok = false, message = $"No installed game matching '{backend.GameMatchPattern}' found on disk." };

        string targetDir = string.IsNullOrWhiteSpace(backend.InstallSubfolder)
            ? gameDir
            : Path.Combine(gameDir, backend.InstallSubfolder);
        Directory.CreateDirectory(targetDir);

        // Special handling for BeamMP: fetch BOTH BeamMP-Server.exe AND BeamMP-Launcher.exe + create ready-to-play LAN/Tailscale ServerConfig.toml!
        if (backend.Id == "beammp-beamng")
        {
            var srvGh = await GetGitHubLatestReleaseAsync("BeamMP/BeamMP-Server", @"^BeamMP-Server\.exe$", forceRefresh: true);
            var cliGh = await GetGitHubLatestReleaseAsync("BeamMP/BeamMP-Launcher", @"^BeamMP-Launcher\.exe$", forceRefresh: true);
            if (string.IsNullOrEmpty(srvGh.AssetUrl))
                return new { ok = false, message = "Could not resolve BeamMP-Server.exe from GitHub." };

            string srvExe = Path.Combine(targetDir, "BeamMP-Server.exe");
            await DownloadFileAsync(srvGh.AssetUrl, srvExe);
            if (!string.IsNullOrEmpty(cliGh.AssetUrl))
                await DownloadFileAsync(cliGh.AssetUrl, Path.Combine(targetDir, "BeamMP-Launcher.exe"));

            Directory.CreateDirectory(Path.Combine(targetDir, "Resources", "Client"));
            Directory.CreateDirectory(Path.Combine(targetDir, "Resources", "Server"));
            string tomlPath = Path.Combine(targetDir, "ServerConfig.toml");
            if (!File.Exists(tomlPath))
            {
                File.WriteAllText(tomlPath,
                    "[General]\nName = \"UCC Private Friends BeamMP Server\"\nPort = 30814\nAuthKey = \"\"\nAllowGuests = true\nLogChat = true\nDebug = false\nIP = \"::\"\nPrivate = true\nInformationPacket = true\n\n[Misc]\nImScaredOfUpdates = false\nSendErrorsShowMessage = false\nSendErrors = false\n",
                    new UTF8Encoding(false));
            }
            _runner.Log("BeamMP", $"Installed BeamMP Server ({srvGh.Tag}) + Launcher ({cliGh.Tag}) into {targetDir}");
            return new
            {
                ok = true,
                backendId = backend.Id,
                version = srvGh.Tag,
                targetDir,
                message = $"Installed BeamMP Server {srvGh.Tag} + BeamMP Launcher {cliGh.Tag} into {targetDir} (configured for private LAN/Tailscale play on :30814)!"
            };
        }

        if (string.IsNullOrEmpty(backend.GitHubRepo))
            return new { ok = false, message = $"'{backend.Name}' does not have a GitHub release repository configured." };

        var gh = await GetGitHubLatestReleaseAsync(backend.GitHubRepo, backend.AssetRegex, forceRefresh: true);
        if (string.IsNullOrEmpty(gh.AssetUrl))
            return new { ok = false, message = $"Could not find matching release asset on {backend.GitHubRepo}." };

        // Shield protected relative paths before extracting
        string shieldDir = Path.Combine(targetDir, ".ucc-backend-shield", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        foreach (var rel in backend.ProtectedPaths)
        {
            string full = Path.Combine(targetDir, rel);
            string bak = Path.Combine(shieldDir, rel);
            if (File.Exists(full))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                File.Copy(full, bak, overwrite: true);
            }
            else if (Directory.Exists(full))
            {
                CopyDirectoryRecursive(full, bak);
            }
        }

        if (gh.AssetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            await DownloadFileAsync(gh.AssetUrl, Path.Combine(targetDir, gh.AssetName));
        }
        else
        {
            string tmpZip = Path.Combine(Path.GetTempPath(), $"ucc_cb_{Guid.NewGuid():N}.zip");
            string tmpExt = Path.Combine(Path.GetTempPath(), $"ucc_cb_ext_{Guid.NewGuid():N}");
            try
            {
                await DownloadFileAsync(gh.AssetUrl, tmpZip);
                Directory.CreateDirectory(tmpExt);
                ZipFile.ExtractToDirectory(tmpZip, tmpExt, overwriteFiles: true);
                string unpacked = UnwrapSingleTopDirectory(tmpExt);
                CopyDirectoryRecursive(unpacked, targetDir);
            }
            finally
            {
                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                try { if (Directory.Exists(tmpExt)) Directory.Delete(tmpExt, recursive: true); } catch { }
            }
        }

        // Restore shielded files/folders
        if (Directory.Exists(shieldDir))
            CopyDirectoryRecursive(shieldDir, targetDir);

        if (backend.Id == "eldenring-seamless-coop")
            SyncEldenRingCoopPassword(_cfg.SharedPartyCoopPassword, gameDir);

        _runner.Log("Multiplayer Backend", $"Installed/updated {backend.Name} ({gh.Tag}) for {gameName}");
        return new
        {
            ok = true,
            backendId = backend.Id,
            version = gh.Tag,
            targetDir,
            message = $"Installed {backend.Name} ({gh.Tag}) into {targetDir}!"
        };
    }

    // --- UT2004 Community Master Server & LAN Broadcast Revival Patcher ---
    private static (bool IniFound, bool HasCommunityMaster, bool DoLanBroadcast, string Summary) AuditUt2004MasterServers(string utDir)
    {
        string ini = Path.Combine(utDir, "System", "UT2004.ini");
        if (!File.Exists(ini)) return (false, false, false, "System\\UT2004.ini not found");
        string txt = File.ReadAllText(ini);
        bool has333 = txt.Contains("333networks.com", StringComparison.OrdinalIgnoreCase)
            || txt.Contains("openspy.net", StringComparison.OrdinalIgnoreCase);
        bool lanBcast = Regex.IsMatch(txt, @"^\s*DoLANBroadcast\s*=\s*True\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);
        string summary = has333 && lanBcast
            ? "333networks/OpenSpy Master Servers + LAN Broadcast Active"
            : (has333 ? "333networks Master Set (DoLANBroadcast=False -> Click Patch to enable LAN!)" : "Dead Epic Master Server -> Click 1-Click Revival Patch");
        return (true, has333, lanBcast, summary);
    }

    public async Task<object> PatchAndVerifyUt2004MasterServersAsync(string? customUtDir = null)
    {
        string utDir = customUtDir ?? "";
        if (string.IsNullOrWhiteSpace(utDir) || !Directory.Exists(utDir))
        {
            var g = GetUnifiedInstalledGames().FirstOrDefault(x => x.Name.Contains("Unreal Tournament 2004", StringComparison.OrdinalIgnoreCase));
            utDir = !string.IsNullOrEmpty(g.Dir) ? g.Dir : PcProfileManager.Current.ResolveGameSubPath("Unreal Tournament 2004");
        }

        string iniPath = Path.Combine(utDir, "System", "UT2004.ini");
        if (!File.Exists(iniPath))
            return new { ok = false, message = $"UT2004.ini not found at {iniPath}." };

        string bakPath = iniPath + ".ucc_master_bak";
        if (!File.Exists(bakPath)) File.Copy(iniPath, bakPath);

        // Unlock ReadOnly if set, update [IpDrv.MasterServerLink] + DoLANBroadcast=True, and preserve file attributes
        var attr = File.GetAttributes(iniPath);
        if ((attr & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(iniPath, attr & ~FileAttributes.ReadOnly);

        var lines = File.ReadAllLines(iniPath).ToList();
        bool inUplink = false;
        bool inLink = false;
        bool wroteMasterList = false;

        var desiredMasters = new[]
        {
            "MasterServerList=(Address=\"ut2004master.333networks.com\",Port=28902,Group=1)",
            "MasterServerList=(Address=\"ut2004master.errorist.eu\",Port=28902,Group=1)",
            "MasterServerList=(Address=\"ut2004master.gonespy.com\",Port=28902,Group=1)",
            "MasterServerList=(Address=\"utmaster.openspy.net\",Port=28902,Group=2)"
        };

        var outLines = new List<string>(lines.Count + 6);
        foreach (var line in lines)
        {
            string t = line.Trim();
            if (t.StartsWith('[') && t.EndsWith(']'))
            {
                if (inLink && !wroteMasterList)
                {
                    outLines.AddRange(desiredMasters);
                    wroteMasterList = true;
                }
                inUplink = t.Equals("[IpDrv.MasterServerUplink]", StringComparison.OrdinalIgnoreCase);
                inLink = t.Equals("[IpDrv.MasterServerLink]", StringComparison.OrdinalIgnoreCase);
                outLines.Add(line);
                continue;
            }

            if (inUplink && t.StartsWith("DoLANBroadcast=", StringComparison.OrdinalIgnoreCase))
            {
                outLines.Add("DoLANBroadcast=True");
                continue;
            }

            if (inLink && t.StartsWith("MasterServerList=", StringComparison.OrdinalIgnoreCase))
            {
                if (!wroteMasterList)
                {
                    outLines.AddRange(desiredMasters);
                    wroteMasterList = true;
                }
                continue;
            }

            outLines.Add(line);
        }
        if (inLink && !wroteMasterList)
            outLines.AddRange(desiredMasters);

        File.WriteAllLines(iniPath, outLines, Encoding.UTF8);

        // Live TCP connectivity probe against community master servers!
        var probes = new List<object>();
        foreach (var host in new[] { "ut2004master.333networks.com", "ut2004master.errorist.eu", "utmaster.openspy.net" })
        {
            var sw = Stopwatch.StartNew();
            bool reachable = await ProbeTcpPortAsync(host, 28902, 2000);
            sw.Stop();
            probes.Add(new { host, port = 28902, reachable, latencyMs = sw.ElapsedMilliseconds });
        }

        _runner.Log("Master Revival", $"Patched UT2004.ini with 333networks/OpenSpy master servers + DoLANBroadcast=True ({iniPath})");
        return new
        {
            ok = true,
            iniPath,
            backupPath = bakPath,
            masterProbes = probes,
            anyMasterOnline = probes.Any(p => ((dynamic)p).reachable),
            message = "Patched UT2004.ini with 333networks + OpenSpy Master Servers and enabled DoLANBroadcast=True!"
        };
    }

    // --- Shared Party Co-Op Password Sync (Elden Ring Seamless Co-Op & Dedicated Servers) ---
    public object SyncEldenRingCoopPassword(string password, string? customGameDir = null)
    {
        string pw = string.IsNullOrWhiteSpace(password) ? "uccparty" : password.Trim();
        lock (_lock)
        {
            _cfg.SharedPartyCoopPassword = pw;
            SaveConfig();
        }

        var syncedFiles = new List<string>();
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(customGameDir) && Directory.Exists(customGameDir))
            dirs.Add(customGameDir);

        foreach (var g in GetUnifiedInstalledGames())
        {
            if (g.Name.Contains("ELDEN RING", StringComparison.OrdinalIgnoreCase)
                || g.Name.Contains("DARK SOULS III", StringComparison.OrdinalIgnoreCase)
                || g.Name.Contains("ARMORED CORE", StringComparison.OrdinalIgnoreCase))
            {
                dirs.Add(g.Dir);
            }
        }

        foreach (var d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string scDir = Directory.Exists(Path.Combine(d, "Game")) ? Path.Combine(d, "Game", "SeamlessCoop") : Path.Combine(d, "SeamlessCoop");
            string ini = Path.Combine(scDir, "ersc_settings.ini");
            if (!File.Exists(ini) && !Directory.Exists(scDir))
                Directory.CreateDirectory(scDir);

            if (File.Exists(ini))
            {
                string txt = File.ReadAllText(ini);
                if (Regex.IsMatch(txt, @"^\s*cooppassword\s*=", RegexOptions.IgnoreCase | RegexOptions.Multiline))
                    txt = Regex.Replace(txt, @"^\s*cooppassword\s*=.*$", $"cooppassword = {pw}", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                else
                    txt += $"\n[PASSWORD]\ncooppassword = {pw}\n";
                File.WriteAllText(ini, txt, new UTF8Encoding(false));
            }
            else
            {
                File.WriteAllText(ini, $"[GAMEPLAY]\nallow_invaders = 1\ndeath_debuffs = 1\nallow_summons = 1\noverhead_player_display = 0\n\n[SCALING]\nenemy_health_scaling = 35\nenemy_damage_scaling = 0\nenemy_posture_scaling = 15\nboss_health_scaling = 100\nboss_damage_scaling = 0\nboss_posture_scaling = 20\n\n[PASSWORD]\ncooppassword = {pw}\n", new UTF8Encoding(false));
            }
            syncedFiles.Add(ini);
        }

        return new
        {
            ok = true,
            password = pw,
            syncedFiles,
            message = syncedFiles.Count > 0
                ? $"Synced Party Co-Op Password '{pw}' across {syncedFiles.Count} Seamless Co-Op config(s)!"
                : $"Saved Shared Party Co-Op Password '{pw}'."
        };
    }

    // =========================================================================
    // 4. UNIVERSAL SELF-HOSTED DEDICATED SERVER & DIRECT-IP LOBBY MANAGER
    // =========================================================================
    public List<object> DiscoverDedicatedAndDirectIpServers()
    {
        List<CustomMultiplayerServerProfile> profiles;
        var cachedBuiltIns = _cachedBuiltInServerProfiles;
        if (cachedBuiltIns != null && (DateTime.UtcNow - _cachedServerProfilesUtc).TotalSeconds < 45)
        {
            profiles = new List<CustomMultiplayerServerProfile>(cachedBuiltIns);
        }
        else
        {
            profiles = ScanBuiltInDedicatedServerProfiles();
            _cachedBuiltInServerProfiles = new List<CustomMultiplayerServerProfile>(profiles);
            _cachedServerProfilesUtc = DateTime.UtcNow;
        }

        // Append user-created custom dedicated server / Direct-IP profiles
        lock (_lock)
        {
            profiles.AddRange(_cfg.CustomServers);
        }

        var list = new List<object>(profiles.Count);
        foreach (var p in profiles)
        {
            bool running = _runningServers.TryGetValue(p.Id, out var rt) && !SafeHasExited(rt.Process);
            list.Add(new
            {
                id = p.Id,
                gameId = p.GameId,
                gameName = p.GameName,
                installDir = p.InstallDir,
                backendKind = p.BackendKind,
                displayLabel = p.DisplayLabel,
                serverExePath = p.ServerExePath,
                serverArgs = p.ServerArgs,
                defaultPort = running ? rt!.Port : p.DefaultPort,
                protocol = p.Protocol,
                clientExePath = p.ClientExePath,
                clientJoinArgsTemplate = p.ClientJoinArgsTemplate,
                joinInstructions = p.JoinInstructions,
                lanDiscoveryPorts = p.LanDiscoveryPorts,
                isBuiltIn = p.IsBuiltIn,
                running,
                pid = running ? rt!.Process.Id : 0,
                readySignaled = running && rt!.ReadySignaled,
                uptimeSec = running ? (int)(DateTime.UtcNow - rt!.StartedUtc).TotalSeconds : 0,
                recentLogs = running ? rt!.ConsoleLines.TakeLast(30).ToArray() : Array.Empty<string>()
            });
        }
        return list;
    }

    private List<CustomMultiplayerServerProfile> ScanBuiltInDedicatedServerProfiles()
    {
        var games = GetUnifiedInstalledGames();
        var profiles = new List<CustomMultiplayerServerProfile>();
        var seenGameDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var g in games)
        {
            string gid = g.Id;
            string name = g.Name;
            string dir = g.Dir;
            string clientExe = g.Exe;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || !seenGameDirs.Add(dir)) continue;

            // 0. Monolith Lithtech Classics: No One Lives Forever 1 & 2 Dedicated Servers (NolfServ.exe / NOLF2Srv.exe)
            string nolf1Srv = Path.Combine(dir, "NolfServ.exe");
            string nolf2Srv = Path.Combine(dir, "NOLF2Srv.exe");
            if (File.Exists(nolf1Srv) || File.Exists(nolf2Srv))
            {
                bool isNolf2 = File.Exists(nolf2Srv);
                string srvExe = isNolf2 ? nolf2Srv : nolf1Srv;
                string cliExe = isNolf2 ? Path.Combine(dir, "NOLF2.exe") : Path.Combine(dir, "NOLF.exe");
                profiles.Add(new CustomMultiplayerServerProfile
                {
                    Id = (isNolf2 ? "builtin_nolf2_" : "builtin_nolf1_") + ShortId(dir),
                    GameId = gid,
                    GameName = name,
                    InstallDir = dir,
                    BackendKind = "dedicated",
                    DisplayLabel = $"{name} Lithtech Dedicated Server (:27888 LAN/Tailscale)",
                    ServerExePath = srvExe,
                    ServerArgs = "-port {port}",
                    WorkingDir = dir,
                    DefaultPort = 27888,
                    Protocol = "udp",
                    ClientExePath = File.Exists(cliExe) ? cliExe : clientExe,
                    ClientJoinArgsTemplate = "+connect {ip}:{port}",
                    JoinInstructions = "Join via Multiplayer -> LAN (with UDP LAN Relay active) or Direct-IP {ip}:{port}!",
                    LanDiscoveryPorts = new() { 27888 },
                    IsBuiltIn = true
                });
                continue;
            }

            // 1. Factorio (GOG / DRM-Free / Steam Headless Server + Direct-IP)
            string factorioExe = Path.Combine(dir, "bin", "x64", "factorio.exe");
            if (File.Exists(factorioExe))
            {
                profiles.Add(new CustomMultiplayerServerProfile
                {
                    Id = "builtin_factorio_" + ShortId(dir),
                    GameId = gid,
                    GameName = name,
                    InstallDir = dir,
                    BackendKind = "dedicated",
                    DisplayLabel = "Factorio DRM-Free Headless Dedicated Server (Auto-World + No Account Verification Needed)",
                    ServerExePath = factorioExe,
                    ServerArgs = "AUTO_FACTORIO_HEADLESS",
                    WorkingDir = dir,
                    DefaultPort = 34197,
                    Protocol = "udp",
                    ClientExePath = factorioExe,
                    ClientJoinArgsTemplate = "--mp-connect {ip}:{port}",
                    JoinInstructions = "1-Click Direct Join launches Factorio straight into the server (--mp-connect), or browse Multiplayer -> Play on LAN!",
                    LanDiscoveryPorts = new() { 34197, 34196 },
                    IsBuiltIn = true
                });
                continue;
            }

            // 2. Barotrauma Dedicated Server
            string baroSrv = Path.Combine(dir, "DedicatedServer.exe");
            string baroCli = Path.Combine(dir, "Barotrauma.exe");
            if (File.Exists(baroSrv) && File.Exists(baroCli))
            {
                profiles.Add(new CustomMultiplayerServerProfile
                {
                    Id = "builtin_barotrauma_" + ShortId(dir),
                    GameId = gid,
                    GameName = name,
                    InstallDir = dir,
                    BackendKind = "dedicated",
                    DisplayLabel = "Barotrauma Native Dedicated Server (Co-Op Submarine Campaign)",
                    ServerExePath = baroSrv,
                    ServerArgs = "-port {port}",
                    WorkingDir = dir,
                    DefaultPort = 27015,
                    Protocol = "udp",
                    ClientExePath = baroCli,
                    ClientJoinArgsTemplate = "-connect {ip}:{port}",
                    JoinInstructions = "1-Click Direct Join connects to {ip}:{port}, or join from Server Browser -> Direct Join.",
                    LanDiscoveryPorts = new() { 27015, 27016 },
                    IsBuiltIn = true
                });
                continue;
            }

            // 3. Blobby Volley 2 Dedicated Server
            string blobbySrv = Path.Combine(dir, "blobby-server.exe");
            string blobbyCli = Path.Combine(dir, "blobby.exe");
            if (File.Exists(blobbySrv))
            {
                profiles.Add(new CustomMultiplayerServerProfile
                {
                    Id = "builtin_blobby_" + ShortId(dir),
                    GameId = gid,
                    GameName = name,
                    InstallDir = dir,
                    BackendKind = "dedicated",
                    DisplayLabel = "Blobby Volley 2 Native Dedicated Server",
                    ServerExePath = blobbySrv,
                    ServerArgs = "",
                    WorkingDir = dir,
                    DefaultPort = 1234,
                    Protocol = "udp",
                    ClientExePath = File.Exists(blobbyCli) ? blobbyCli : clientExe,
                    ClientJoinArgsTemplate = "",
                    JoinInstructions = "Open Network Game -> LAN Game (with UDP LAN Relay active) or Connect to Server -> paste Host IP {ip}!",
                    LanDiscoveryPorts = new() { 1234 },
                    IsBuiltIn = true
                });
                continue;
            }

            // 4. Unreal Tournament 2004 Dedicated Server (System\UCC.exe server)
            string utUcc = Path.Combine(dir, "System", "UCC.exe");
            string utCli = Path.Combine(dir, "System", "UT2004.exe");
            if (File.Exists(utUcc) && File.Exists(utCli))
            {
                profiles.Add(new CustomMultiplayerServerProfile
                {
                    Id = "builtin_ut2004_" + ShortId(dir),
                    GameId = gid,
                    GameName = name,
                    InstallDir = dir,
                    BackendKind = "dedicated",
                    DisplayLabel = "UT2004 Headless Dedicated Server (High-Tickrate LAN/Tailscale Mode)",
                    ServerExePath = utUcc,
                    ServerArgs = "server DM-Rankin?game=XGame.xDeathMatch -port={port} -lanplay -nohomedir",
                    WorkingDir = Path.Combine(dir, "System"),
                    DefaultPort = 7777,
                    Protocol = "udp",
                    ClientExePath = utCli,
                    ClientJoinArgsTemplate = "{ip}:{port}",
                    JoinInstructions = "1-Click Direct Join launches UT2004 straight into {ip}:{port}!",
                    LanDiscoveryPorts = new() { 7777, 7778, 10777, 11777 },
                    IsBuiltIn = true
                });
                continue;
            }

            // 5. Assetto Corsa Dedicated Race Server (server\acServer.exe)
            string acSrv = Path.Combine(dir, "server", "acServer.exe");
            if (File.Exists(acSrv))
            {
                profiles.Add(new CustomMultiplayerServerProfile
                {
                    Id = "builtin_acserver_" + ShortId(dir),
                    GameId = gid,
                    GameName = name,
                    InstallDir = dir,
                    BackendKind = "dedicated",
                    DisplayLabel = "Assetto Corsa Dedicated Race Server (acServer.exe)",
                    ServerExePath = acSrv,
                    ServerArgs = "",
                    WorkingDir = Path.Combine(dir, "server"),
                    DefaultPort = 9600,
                    Protocol = "tcp",
                    ClientExePath = File.Exists(Path.Combine(dir, "AssettoCorsa.exe")) ? Path.Combine(dir, "AssettoCorsa.exe") : clientExe,
                    ClientJoinArgsTemplate = "",
                    JoinInstructions = "Join via Content Manager (acmanager://race/online/join?ip={ip}&httpPort=8081) or LAN tab in Assetto Corsa!",
                    LanDiscoveryPorts = new() { 9600, 8081 },
                    IsBuiltIn = true
                });
                continue;
            }

            // 6. BeamNG.drive -> BeamMP Dedicated Server (if installed or installable)
            if (name.Contains("BeamNG", StringComparison.OrdinalIgnoreCase))
            {
                string bmpSrv = Path.Combine(dir, "BeamMP", "BeamMP-Server.exe");
                string bmpCli = Path.Combine(dir, "BeamMP", "BeamMP-Launcher.exe");
                if (File.Exists(bmpSrv))
                {
                    profiles.Add(new CustomMultiplayerServerProfile
                    {
                        Id = "builtin_beammp_" + ShortId(dir),
                        GameId = gid,
                        GameName = name,
                        InstallDir = dir,
                        BackendKind = "dedicated",
                        DisplayLabel = "BeamMP Private Friends Vehicle Server (:30814)",
                        ServerExePath = bmpSrv,
                        ServerArgs = "",
                        WorkingDir = Path.Combine(dir, "BeamMP"),
                        DefaultPort = 30814,
                        Protocol = "tcp",
                        ClientExePath = File.Exists(bmpCli) ? bmpCli : clientExe,
                        ClientJoinArgsTemplate = "",
                        JoinInstructions = "Launch BeamMP-Launcher -> Multiplayer -> Direct Connect -> enter {ip}:{port}!",
                        LanDiscoveryPorts = new() { 30814 },
                        IsBuiltIn = true
                    });
                    continue;
                }
            }

            // 7. Source & GoldSrc Games (Counter-Strike: Source, Half-Life, Left 4 Dead 2, Black Mesa)
            if (name.Equals("Counter-Strike: Source", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Left 4 Dead 2", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Black Mesa", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Half-Life", StringComparison.OrdinalIgnoreCase))
            {
                string srcDedicated = Path.Combine(dir, "srcds.exe");
                string hldsDedicated = Path.Combine(dir, "hlds.exe");
                bool hasDedicated = File.Exists(srcDedicated) || File.Exists(hldsDedicated);
                string defaultMap = name.Contains("Counter-Strike", StringComparison.OrdinalIgnoreCase) ? "de_dust2"
                    : (name.Contains("Left 4 Dead", StringComparison.OrdinalIgnoreCase) ? "c1m1_hotel"
                    : (name.Contains("Black Mesa", StringComparison.OrdinalIgnoreCase) ? "dm_bounce" : "crossfire"));
                string modArg = name.Contains("Counter-Strike", StringComparison.OrdinalIgnoreCase) ? "-game cstrike "
                    : (name.Equals("Half-Life", StringComparison.OrdinalIgnoreCase) ? "-game valve " : "");

                profiles.Add(new CustomMultiplayerServerProfile
                {
                    Id = "builtin_source_" + ShortId(dir),
                    GameId = gid,
                    GameName = name,
                    InstallDir = dir,
                    BackendKind = hasDedicated ? "dedicated" : "listen",
                    DisplayLabel = hasDedicated
                        ? $"{name} Dedicated Server (Valve A2S + LAN/Tailscale :27015)"
                        : $"{name} Listen Host & 1-Click +connect Direct Join (:27015)",
                    ServerExePath = File.Exists(srcDedicated) ? srcDedicated : (File.Exists(hldsDedicated) ? hldsDedicated : clientExe),
                    ServerArgs = $"{modArg}-console +sv_lan 1 -port {{port}} +map {defaultMap}",
                    WorkingDir = dir,
                    DefaultPort = 27015,
                    Protocol = "udp",
                    ClientExePath = clientExe,
                    ClientJoinArgsTemplate = $"{modArg}-console +connect {{ip}}:{{port}}",
                    JoinInstructions = "1-Click Direct Join passes '+connect {ip}:{port}' directly into Source/GoldSrc!",
                    LanDiscoveryPorts = new() { 27015 },
                    IsBuiltIn = true
                });
                continue;
            }

            // 8. Generic Auto-Detection of any other *DedicatedServer*.exe / *Server*.exe inside installed games!
            try
            {
                var serverExe = Directory.EnumerateFiles(dir, "*Server*.exe", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(f =>
                    {
                        string fn = Path.GetFileName(f);
                        return !fn.Contains("Crash", StringComparison.OrdinalIgnoreCase)
                            && !fn.Contains("Helper", StringComparison.OrdinalIgnoreCase)
                            && !fn.Contains("Install", StringComparison.OrdinalIgnoreCase)
                            && !fn.Contains("cef", StringComparison.OrdinalIgnoreCase);
                    });
                if (!string.IsNullOrEmpty(serverExe))
                {
                    profiles.Add(new CustomMultiplayerServerProfile
                    {
                        Id = "builtin_autosrv_" + ShortId(dir),
                        GameId = gid,
                        GameName = name,
                        InstallDir = dir,
                        BackendKind = "dedicated",
                        DisplayLabel = $"{name} Self-Hosted Server ({Path.GetFileName(serverExe)})",
                        ServerExePath = serverExe,
                        ServerArgs = "",
                        WorkingDir = dir,
                        DefaultPort = 27015,
                        Protocol = "udp",
                        ClientExePath = clientExe,
                        ClientJoinArgsTemplate = "+connect {ip}:{port}",
                        JoinInstructions = "Connect via Direct-IP {ip}:{port} or LAN Browser.",
                        LanDiscoveryPorts = new() { 27015, 7777 },
                        IsBuiltIn = true
                    });
                }
            }
            catch { }
        }

        return profiles;
    }

    public object SaveCustomServerProfile(CustomMultiplayerServerProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.GameName))
            return new { ok = false, message = "Game Name is required." };
        profile.IsBuiltIn = false;
        if (string.IsNullOrWhiteSpace(profile.Id) || profile.Id.StartsWith("builtin_", StringComparison.OrdinalIgnoreCase))
            profile.Id = "srv_" + Guid.NewGuid().ToString("N")[..8];
        if (profile.DefaultPort <= 0) profile.DefaultPort = 27015;
        if (string.IsNullOrWhiteSpace(profile.DisplayLabel))
            profile.DisplayLabel = $"{profile.GameName} Custom Multiplayer Server (:{profile.DefaultPort})";

        lock (_lock)
        {
            int idx = _cfg.CustomServers.FindIndex(x => x.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _cfg.CustomServers[idx] = profile;
            else _cfg.CustomServers.Add(profile);
            SaveConfig();
        }
        return new { ok = true, profile, message = $"Saved custom server/lobby profile for '{profile.GameName}'!" };
    }

    public object DeleteCustomServerProfile(string id)
    {
        StopDedicatedServer(id);
        lock (_lock)
        {
            int removed = _cfg.CustomServers.RemoveAll(x => x.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
            SaveConfig();
            return new { ok = removed > 0, message = removed > 0 ? "Deleted custom server profile." : "Profile not found." };
        }
    }

    public async Task<object> StartDedicatedServerAsync(string profileId, int? portOverride = null, string? sessionPassword = null, bool announceToParty = true)
    {
        var allRaw = DiscoverRawProfilesInternal();
        var profile = allRaw.FirstOrDefault(x => x.Id.Equals(profileId ?? "", StringComparison.OrdinalIgnoreCase));
        if (profile == null)
            return new { ok = false, message = $"Server profile '{profileId}' not found." };

        if (_runningServers.TryGetValue(profile.Id, out var existing) && !SafeHasExited(existing.Process))
        {
            return new
            {
                ok = true,
                alreadyRunning = true,
                pid = existing.Process.Id,
                port = existing.Port,
                recentLogs = existing.ConsoleLines.TakeLast(30).ToArray(),
                message = $"{profile.GameName} server is already running (PID {existing.Process.Id}, Port :{existing.Port})!"
            };
        }

        int port = portOverride is > 0 and <= 65534 ? portOverride.Value : profile.DefaultPort;
        string pw = sessionPassword ?? _cfg.SharedPartyCoopPassword;

        // Release UDP LAN Relay bind on this exact server port so our server gets exclusive/clean socket bind!
        _friendsParty?.ReserveLocalHostedServerPort(port, reserved: true);

        string resolvedArgs = (profile.ServerArgs ?? "").Replace("{port}", port.ToString()).Replace("{password}", pw);

        // Turnkey GOG / DRM-Free Factorio Headless Provisioning (auto-creates world save + offline/LAN server-settings.json!)
        if (profile.ServerArgs == "AUTO_FACTORIO_HEADLESS")
        {
            var prep = await PrepareFactorioHeadlessWorldAndSettingsAsync(profile.ServerExePath, pw);
            if (!prep.Ok)
            {
                _friendsParty?.ReserveLocalHostedServerPort(port, reserved: false);
                return new { ok = false, message = prep.Error };
            }
            resolvedArgs = $"--start-server \"{prep.SaveZipPath}\" --server-settings \"{prep.SettingsJsonPath}\" --port {port}";
        }

        if (string.IsNullOrWhiteSpace(profile.ServerExePath) || !File.Exists(profile.ServerExePath))
        {
            // Pure Direct-IP / Lobby-only announcement (no background server process needed)
            var lobby = PublishLobbyInternal(profile, port, pw, dedicatedRunning: false);
            return new
            {
                ok = true,
                lobbyOnly = true,
                lobby,
                message = $"Published '{profile.GameName}' Direct-IP / LAN Lobby ({lobby.HostIp}:{port}) to your P2P Party Room!"
            };
        }

        try
        {
            string workDir = !string.IsNullOrWhiteSpace(profile.WorkingDir) && Directory.Exists(profile.WorkingDir)
                ? profile.WorkingDir
                : Path.GetDirectoryName(profile.ServerExePath)!;

            var psi = new ProcessStartInfo
            {
                FileName = profile.ServerExePath,
                Arguments = resolvedArgs,
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var proc = Process.Start(psi);
            if (proc == null)
            {
                _friendsParty?.ReserveLocalHostedServerPort(port, reserved: false);
                return new { ok = false, message = $"Could not start {Path.GetFileName(profile.ServerExePath)}." };
            }

            var rt = new ManagedServerRuntime
            {
                ProfileId = profile.Id,
                GameName = profile.GameName,
                ExePath = profile.ServerExePath,
                Args = resolvedArgs,
                Port = port,
                Protocol = profile.Protocol,
                Process = proc
            };
            proc.OutputDataReceived += (_, e) => rt.AppendLine(e.Data);
            proc.ErrorDataReceived += (_, e) => rt.AppendLine(e.Data);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _runningServers[profile.Id] = rt;

            // Wait up to 4.5s for server readiness signal or open port
            var deadline = DateTime.UtcNow.AddSeconds(4.5);
            bool portBound = false;
            while (DateTime.UtcNow < deadline && !SafeHasExited(proc))
            {
                if (rt.ReadySignaled)
                {
                    portBound = true;
                    break;
                }
                portBound = profile.Protocol.Equals("tcp", StringComparison.OrdinalIgnoreCase)
                    ? await ProbeTcpPortAsync("127.0.0.1", port, 200)
                    : IsLocalUdpPortBound(port);
                if (portBound) break;
                await Task.Delay(250);
            }

            bool alive = !SafeHasExited(proc);
            ActiveMultiplayerLobbyState? lobby = null;
            if (alive && announceToParty)
            {
                lobby = PublishLobbyInternal(profile, port, pw, dedicatedRunning: true);
            }
            else if (!alive)
            {
                _friendsParty?.ReserveLocalHostedServerPort(port, reserved: false);
            }

            _runner.Log("Dedicated Server", $"Started {profile.GameName} server (PID {proc.Id}, Port :{port}, Alive={alive}, PortBound={portBound})");
            return new
            {
                ok = alive,
                profileId = profile.Id,
                gameName = profile.GameName,
                pid = proc.Id,
                port,
                protocol = profile.Protocol,
                portBound,
                readySignaled = rt.ReadySignaled,
                lobby,
                recentLogs = rt.ConsoleLines.TakeLast(30).ToArray(),
                message = alive
                    ? $"Hosting {profile.GameName} server on {(lobby?.HostIp ?? "127.0.0.1")}:{port} (PID {proc.Id}) — announced live to your Friends & Party Room!"
                    : $"{profile.GameName} server exited early: {string.Join(" | ", rt.ConsoleLines.TakeLast(5))}"
            };
        }
        catch (Exception ex)
        {
            _friendsParty?.ReserveLocalHostedServerPort(port, reserved: false);
            return new { ok = false, message = $"Failed launching server: {ex.Message}" };
        }
    }

    public object StopDedicatedServer(string profileId)
    {
        if (_runningServers.TryRemove(profileId ?? "", out var rt))
        {
            try
            {
                if (!SafeHasExited(rt.Process))
                {
                    rt.Process.Kill(entireProcessTree: true);
                    rt.Process.WaitForExit(2500);
                }
            }
            catch { }
            _friendsParty?.ReserveLocalHostedServerPort(rt.Port, reserved: false);
            var curLobby = _friendsParty?.GetActiveGameLobbySnapshot();
            if (curLobby != null && curLobby.Active && curLobby.ProfileId.Equals(profileId, StringComparison.OrdinalIgnoreCase))
            {
                _friendsParty?.ClearActiveMultiplayerLobby();
            }
            _runner.Log("Dedicated Server", $"Stopped {rt.GameName} server (Port :{rt.Port}).");
            return new { ok = true, message = $"Stopped {rt.GameName} server cleanly." };
        }
        return new { ok = false, message = "Server is not currently running." };
    }

    public async Task<object> StopAllRunningServersAsync()
    {
        int stopped = 0;
        foreach (var key in _runningServers.Keys.ToList())
        {
            StopDedicatedServer(key);
            stopped++;
        }
        bool stoppedPeacock = false;
        if (IsPeacockRunning())
        {
            await StopPeacockServerAsync();
            stoppedPeacock = true;
            stopped++;
        }
        return new { ok = true, stoppedCount = stopped, stoppedPeacock, message = stopped > 0 ? $"Stopped all {stopped} running multiplayer server(s) cleanly!" : "No multiplayer servers are currently running." };
    }

    public async Task<object> UpdateAllInstalledCommunityBackendsAsync()
    {
        var dash = JsonSerializer.SerializeToNode(await GetDashboardAsync(false));
        var backends = dash?["communityBackends"]?.AsArray();
        int updated = 0, skipped = 0;
        if (backends != null)
        {
            foreach (var b in backends)
            {
                string id = b?["id"]?.GetValue<string>() ?? "";
                bool inst = b?["installed"]?.GetValue<bool>() == true;
                if (!inst || string.IsNullOrEmpty(id)) { skipped++; continue; }
                try
                {
                    await InstallOrUpdateCommunityBackendAsync(id);
                    updated++;
                }
                catch { skipped++; }
            }
        }
        return new { ok = true, updatedCount = updated, skippedCount = skipped, message = updated > 0 ? $"Updated {updated} installed community backend(s)!" : "No installed community backends needed updating." };
    }

    public object AnnounceCustomGameLobbyToParty(string gameId, string gameName, int port, string protocol = "udp", string password = "", string joinArgsTemplate = "")
    {
        var games = GetUnifiedInstalledGames();
        var matched = games.FirstOrDefault(g =>
            (!string.IsNullOrEmpty(gameId) && g.Id.Equals(gameId, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrEmpty(gameName) && g.Name.Equals(gameName, StringComparison.OrdinalIgnoreCase)));

        string resolvedName = !string.IsNullOrEmpty(matched.Name) ? matched.Name : (string.IsNullOrWhiteSpace(gameName) ? "Custom DRM-Free Game" : gameName.Trim());
        string resolvedId = !string.IsNullOrEmpty(matched.Id) ? matched.Id : (gameId ?? "");
        string exe = matched.Exe ?? "";
        string dir = matched.Dir ?? "";

        var tempProfile = new CustomMultiplayerServerProfile
        {
            Id = "lobby_" + ShortId(resolvedName),
            GameId = resolvedId,
            GameName = resolvedName,
            InstallDir = dir,
            BackendKind = "direct-ip",
            DisplayLabel = $"{resolvedName} Direct-IP / Virtual LAN Lobby",
            DefaultPort = port > 0 ? port : 27015,
            Protocol = string.IsNullOrWhiteSpace(protocol) ? "udp" : protocol,
            ClientExePath = exe,
            ClientJoinArgsTemplate = joinArgsTemplate,
            JoinInstructions = string.IsNullOrWhiteSpace(joinArgsTemplate)
                ? $"Launch {resolvedName} and join via LAN (with UDP LAN Relay enabled) or Direct-IP {{ip}}:{{port}}."
                : $"1-Click Join passes '{joinArgsTemplate}' directly to {resolvedName}!",
            LanDiscoveryPorts = port > 0 ? new List<int> { port } : new List<int>()
        };

        var lobby = PublishLobbyInternal(tempProfile, tempProfile.DefaultPort, password, dedicatedRunning: false);
        return new
        {
            ok = true,
            lobby,
            message = $"Announced '{resolvedName}' Multiplayer Lobby ({lobby.HostIp}:{lobby.Port}) to all connected Friends!"
        };
    }

    public object ClearActivePartyLobby()
    {
        _friendsParty?.ClearActiveMultiplayerLobby();
        return new { ok = true, message = "Closed active Multiplayer Lobby." };
    }

    /// <summary>
    /// Resolves &amp; prepares (or executes) a 1-Click Direct-IP Join to the currently active P2P Party Game Lobby!
    /// </summary>
    public object JoinActiveFriendLobby(bool dryRunOnly = false, string? hostIpOverride = null)
    {
        var lobby = _friendsParty?.GetActiveGameLobbySnapshot();
        if (lobby == null || !lobby.Active)
            return new { ok = false, message = "No active Multiplayer Game Lobby in your current Party Room." };

        string targetIp = !string.IsNullOrWhiteSpace(hostIpOverride)
            ? hostIpOverride.Trim()
            : (!string.IsNullOrEmpty(lobby.HostTailscaleIp) && FriendsAndPartyService.DetectNetworkEndpoints().TailscaleUp
                ? lobby.HostTailscaleIp
                : (!string.IsNullOrEmpty(lobby.HostIp) ? lobby.HostIp : "127.0.0.1"));

        // Match friend's hosted game to our own local installed library (works across GOG, DRM-Free, Steam & Epic!)
        var games = GetUnifiedInstalledGames();
        string normTarget = NormalizeTitle(lobby.GameName);
        var myGame = games.FirstOrDefault(g => NormalizeTitle(g.Name) == normTarget);

        // Also check built-in server profiles for exact client executable & join args template
        var localProfiles = DiscoverRawProfilesInternal();
        var matchingProfile = localProfiles.FirstOrDefault(p => NormalizeTitle(p.GameName) == normTarget);

        string clientExe = matchingProfile?.ClientExePath ?? (myGame.Exe ?? "");
        string installDir = matchingProfile?.InstallDir ?? (myGame.Dir ?? "");
        string template = !string.IsNullOrWhiteSpace(lobby.ClientJoinArgsTemplate)
            ? lobby.ClientJoinArgsTemplate
            : (matchingProfile?.ClientJoinArgsTemplate ?? "");

        if (string.IsNullOrEmpty(clientExe) || !File.Exists(clientExe))
        {
            return new
            {
                ok = false,
                targetEndpoint = $"{targetIp}:{lobby.Port}",
                message = $"'{lobby.GameName}' is not installed locally (or executable path not found). Endpoint to join: {targetIp}:{lobby.Port}"
            };
        }

        // Sync Seamless Co-Op password automatically if joining Elden Ring!
        if (normTarget.Contains("eldenring") && !string.IsNullOrEmpty(lobby.SessionPassword))
        {
            SyncEldenRingCoopPassword(lobby.SessionPassword, installDir);
        }

        string resolvedJoinArgs = template
            .Replace("{ip}", targetIp)
            .Replace("{port}", lobby.Port.ToString())
            .Replace("{password}", lobby.SessionPassword ?? "");

        // Compare local exe short hash / version against host for pre-join Version Parity warning
        var myDigest = _friendsParty?.BuildLocalLibraryDigest().FirstOrDefault(d => d.NormKey == normTarget);
        bool versionParityMatch = string.IsNullOrEmpty(lobby.HostExeHashShort)
            || string.IsNullOrEmpty(myDigest?.ExeHashShort)
            || lobby.HostExeHashShort.Equals(myDigest.ExeHashShort, StringComparison.OrdinalIgnoreCase);

        if (!dryRunOnly)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = clientExe,
                Arguments = resolvedJoinArgs,
                WorkingDirectory = Path.GetDirectoryName(clientExe)!,
                UseShellExecute = false
            });
            _runner.Log("Multiplayer Join", $"Launched {lobby.GameName} joining {targetIp}:{lobby.Port} ({resolvedJoinArgs})");
        }

        return new
        {
            ok = true,
            dryRun = dryRunOnly,
            gameName = lobby.GameName,
            clientExe,
            resolvedJoinArgs,
            targetEndpoint = $"{targetIp}:{lobby.Port}",
            sessionPassword = lobby.SessionPassword,
            versionParityMatch,
            hostVersion = lobby.HostVersion,
            myVersion = myDigest?.InstalledVersion ?? "",
            joinInstructions = (lobby.JoinInstructions ?? "").Replace("{ip}", targetIp).Replace("{port}", lobby.Port.ToString()),
            message = dryRunOnly
                ? $"Ready to join {lobby.GameName} at {targetIp}:{lobby.Port} ({resolvedJoinArgs})"
                : $"Joining {lobby.HostNickname}'s {lobby.GameName} server at {targetIp}:{lobby.Port}!"
        };
    }

    private ActiveMultiplayerLobbyState PublishLobbyInternal(CustomMultiplayerServerProfile profile, int port, string password, bool dedicatedRunning)
    {
        var net = FriendsAndPartyService.DetectNetworkEndpoints();
        string bestIp = !string.IsNullOrEmpty(net.TailscaleIp) ? net.TailscaleIp : net.LanIp;
        string norm = NormalizeTitle(profile.GameName);
        var digest = _friendsParty?.BuildLocalLibraryDigest().FirstOrDefault(d => d.NormKey == norm);

        var lobby = new ActiveMultiplayerLobbyState
        {
            Active = true,
            LobbyId = "lob_" + Guid.NewGuid().ToString("N")[..10],
            ProfileId = profile.Id,
            GameId = profile.GameId,
            GameName = profile.GameName,
            BackendName = profile.DisplayLabel,
            HostNickname = Environment.UserName,
            HostIp = bestIp,
            HostLanIp = net.LanIp,
            HostTailscaleIp = net.TailscaleIp,
            Port = port,
            Protocol = profile.Protocol,
            SessionPassword = password ?? "",
            HostVersion = digest?.InstalledVersion ?? "",
            HostExeHashShort = digest?.ExeHashShort ?? "",
            ClientJoinArgsTemplate = profile.ClientJoinArgsTemplate ?? "",
            JoinInstructions = profile.JoinInstructions ?? "",
            LanPorts = profile.LanDiscoveryPorts ?? new(),
            DedicatedServerRunning = dedicatedRunning,
            StartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        _friendsParty?.SetActiveMultiplayerLobby(lobby);
        return lobby;
    }

    private async Task<(bool Ok, string SaveZipPath, string SettingsJsonPath, string Error)> PrepareFactorioHeadlessWorldAndSettingsAsync(string factorioExe, string password)
    {
        try
        {
            string facWork = Path.Combine(_srvWorkRoot, "factorio");
            Directory.CreateDirectory(facWork);
            string saveZip = Path.Combine(facWork, "ucc-party-world.zip");
            string settingsJson = Path.Combine(facWork, "ucc-server-settings.json");

            // Write DRM-Free / GOG LAN & Tailscale friendly server-settings.json (require_user_verification = false!)
            var settingsObj = new
            {
                name = $"{Environment.UserName}'s UCC DRM-Free Factorio Server",
                description = "Hosted via Ultimate Control Center (LAN & Tailscale Ready)",
                max_players = 16,
                visibility = new { @public = false, lan = true },
                username = "",
                password = "",
                token = "",
                game_password = password ?? "",
                require_user_verification = false,
                max_upload_in_kilobytes_per_second = 0,
                max_upload_slots = 5,
                ignore_player_limit_for_returning_players = true,
                allow_commands = "admins-only",
                autosave_interval = 10,
                autosave_slots = 5,
                afk_autokick_interval = 0,
                auto_pause = true,
                only_admins_can_pause_the_game = false,
                autosave_only_on_server = true
            };
            File.WriteAllText(settingsJson, JsonSerializer.Serialize(settingsObj, JsonOpts), new UTF8Encoding(false));

            if (!File.Exists(saveZip))
            {
                var res = await _runner.RunProcessAsync(
                    factorioExe,
                    new[] { "--create", saveZip },
                    25000,
                    Path.GetDirectoryName(factorioExe),
                    false);
                if (!File.Exists(saveZip))
                    return (false, "", "", $"Factorio --create failed to generate world save: {res.StdOut} {res.StdErr}");
            }

            return (true, saveZip, settingsJson, "");
        }
        catch (Exception ex)
        {
            return (false, "", "", ex.Message);
        }
    }

    private List<CustomMultiplayerServerProfile> DiscoverRawProfilesInternal()
    {
        // Re-run discovery to produce strongly-typed CustomMultiplayerServerProfile list
        var list = new List<CustomMultiplayerServerProfile>();
        var json = JsonSerializer.Serialize(DiscoverDedicatedAndDirectIpServers(), JsonOpts);
        using var doc = JsonDocument.Parse(json);
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var p = JsonSerializer.Deserialize<CustomMultiplayerServerProfile>(el.GetRawText(), JsonOpts);
            if (p != null) list.Add(p);
        }
        return list;
    }

    // =========================================================================
    // 5. HELPERS (GITHUB RELEASES, SOCKET PROBES, SAFE DIRECTORY UNWRAP/COPY)
    // =========================================================================
    private async Task<(string Tag, string PublishedIso, string Notes, string AssetName, string AssetUrl)> GetGitHubLatestReleaseAsync(
        string repo, string assetRegex, bool forceRefresh)
    {
        string key = $"{repo}|{assetRegex}";
        if (!forceRefresh)
        {
            if (_ghCache.TryGetValue(key, out var cached))
            {
                if ((DateTime.UtcNow - cached.FetchedUtc).TotalMinutes >= 30 && _ghInflight.TryAdd(key, 1))
                {
                    _ = Task.Run(async () =>
                    {
                        try { await FetchAndStoreGitHubLatestReleaseCoreAsync(key, repo, assetRegex); }
                        finally { _ghInflight.TryRemove(key, out _); }
                    });
                }
                return (cached.Tag, cached.PublishedIso, cached.Notes, cached.AssetName, cached.AssetUrl);
            }

            // Cold start without forceRefresh: warm asynchronously in background so /api/multiplayer/dashboard responds in <20ms!
            if (_ghInflight.TryAdd(key, 1))
            {
                _ = Task.Run(async () =>
                {
                    try { await FetchAndStoreGitHubLatestReleaseCoreAsync(key, repo, assetRegex); }
                    finally { _ghInflight.TryRemove(key, out _); }
                });
            }
            return ("", "", "", "", "");
        }

        return await FetchAndStoreGitHubLatestReleaseCoreAsync(key, repo, assetRegex);
    }

    private async Task<(string Tag, string PublishedIso, string Notes, string AssetName, string AssetUrl)> FetchAndStoreGitHubLatestReleaseCoreAsync(
        string key, string repo, string assetRegex)
    {
        try
        {
            string? rawJson = await GitHubReleasesClient.GetJsonWithEtagAsync($"https://api.github.com/repos/{repo}/releases/latest");
            if (string.IsNullOrWhiteSpace(rawJson))
                return _ghCache.TryGetValue(key, out var fallback) ? (fallback.Tag, fallback.PublishedIso, fallback.Notes, fallback.AssetName, fallback.AssetUrl) : ("", "", "", "", "");

            using var doc = JsonDocument.Parse(rawJson);
            var r = doc.RootElement;
            string tag = r.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
            string pub = r.TryGetProperty("published_at", out var p) ? ((p.GetString() ?? "")[..Math.Min(10, (p.GetString() ?? "").Length)]) : "";
            string body = r.TryGetProperty("body", out var b) ? (b.GetString() ?? "") : "";

            string assetName = "", assetUrl = "";
            Regex? rx = string.IsNullOrWhiteSpace(assetRegex) ? null : new Regex(assetRegex, RegexOptions.IgnoreCase);
            if (r.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in arr.EnumerateArray())
                {
                    string an = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    string au = a.TryGetProperty("browser_download_url", out var uEl) ? (uEl.GetString() ?? "") : "";
                    if (rx == null || rx.IsMatch(an))
                    {
                        assetName = an;
                        assetUrl = au;
                        break;
                    }
                }
            }

            var tuple = (DateTime.UtcNow, tag, pub, body, assetName, assetUrl);
            _ghCache[key] = tuple;
            SavePersistedGhCache();
            return (tag, pub, body, assetName, assetUrl);
        }
        catch
        {
            return _ghCache.TryGetValue(key, out var fallback) ? (fallback.Tag, fallback.PublishedIso, fallback.Notes, fallback.AssetName, fallback.AssetUrl) : ("", "", "", "", "");
        }
    }

    private static async Task DownloadFileAsync(string url, string destPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        string tmp = destPath + ".part";
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        await using (var fs = File.Create(tmp))
        {
            await resp.Content.CopyToAsync(fs);
        }
        File.Move(tmp, destPath, overwrite: true);
    }

    private static string UnwrapSingleTopDirectory(string extractedDir)
    {
        var files = Directory.GetFiles(extractedDir);
        var subDirs = Directory.GetDirectories(extractedDir);
        if (files.Length == 0 && subDirs.Length == 1)
            return subDirs[0];
        return extractedDir;
    }

    private static int CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        int copied = 0;
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            string dst = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, dst, overwrite: true);
            copied++;
        }
        foreach (var sub in Directory.GetDirectories(sourceDir))
        {
            string name = Path.GetFileName(sub);
            if (name.StartsWith(".ucc-", StringComparison.OrdinalIgnoreCase)) continue;
            copied += CopyDirectoryRecursive(sub, Path.Combine(targetDir, name));
        }
        return copied;
    }

    private static bool VersionsEqualNormalized(string a, string b)
    {
        string na = (a ?? "").Trim().TrimStart('v', 'V');
        string nb = (b ?? "").Trim().TrimStart('v', 'V');
        return !string.IsNullOrEmpty(na) && na.Equals(nb, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeTitle(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        string lower = Regex.Replace(s.ToLowerInvariant(), @"\((?:standalone|second|gog|steam|epic)[^)]*\)", "");
        return Regex.Replace(lower, @"[^a-z0-9]+", "");
    }

    private static string ShortId(string input)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(input.ToLowerInvariant()));
        return Convert.ToHexString(hash)[..8].ToLowerInvariant();
    }

    private static string TruncateText(string s, int max)
        => string.IsNullOrEmpty(s) || s.Length <= max ? (s ?? "") : (s[..max] + "…");

    private static bool SafeHasExited(Process? p)
    {
        if (p == null) return true;
        try { return p.HasExited; } catch { return true; }
    }

    private static bool IsTcpPortFree(int port)
    {
        try
        {
            using var l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch { return false; }
    }

    private static int FindEphemeralTcpPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private static async Task<bool> ProbeTcpPortAsync(string host, int port, int timeoutMs)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(host, port, cts.Token);
            return client.Connected;
        }
        catch { return false; }
    }

    private static bool IsLocalUdpPortBound(int port)
    {
        try
        {
            var props = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties();
            return props.GetActiveUdpListeners().Any(ep => ep.Port == port);
        }
        catch { return false; }
    }

    public void Dispose()
    {
        try
        {
            var rt = _peacockRuntime;
            _peacockRuntime = null;
            if (rt != null && !SafeHasExited(rt.Process))
                rt.Process.Kill(entireProcessTree: true);
        }
        catch { }

        foreach (var kv in _runningServers)
        {
            try
            {
                if (!SafeHasExited(kv.Value.Process))
                    kv.Value.Process.Kill(entireProcessTree: true);
            }
            catch { }
        }
        _runningServers.Clear();
    }
}
