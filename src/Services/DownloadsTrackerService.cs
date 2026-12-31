using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using MonoTorrent;
using MonoTorrent.Client;

namespace UltimateControlCenter.Services;

public sealed class TransientToolProgressJob
{
    public string Id { get; set; } = "";
    public string Tool { get; set; } = "external"; // 7zip | ffmpeg | yt-dlp | external
    public string Title { get; set; } = "";
    public string Status { get; set; } = "running"; // running | completed | failed | cancelled
    public double ProgressPct { get; set; }
    public string Detail { get; set; } = "";
    public string SpeedLabel { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedUtc { get; set; }
}

public sealed class TorrentPingGuardConfig
{
    public bool AutoGamePingGuardEnabled { get; set; } = true;
    public long GameDownloadLimitBytes { get; set; } = 2L * 1024 * 1024; // 2 MB/s while gaming
    public long GameUploadLimitBytes { get; set; } = 256L * 1024;        // 256 KB/s while gaming
    public long BaselineDownloadLimitBytes { get; set; } = 0;            // 0 = unlimited
    public long BaselineUploadLimitBytes { get; set; } = 0;              // 0 = unlimited
}

public sealed class DirectDownloadItem
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Url { get; set; } = "";
    public string SavePath { get; set; } = "";
    public string State { get; set; } = "queued"; // queued | downloading | paused | completed | failed | cancelled
    public long BytesDownloaded { get; set; }
    public long TotalBytes { get; set; }
    public double SpeedMbps { get; set; }
    public int Priority { get; set; } = 0;
    public int Pct => TotalBytes > 0 ? (int)Math.Clamp(BytesDownloaded * 100L / TotalBytes, 0, 100) : (State == "completed" ? 100 : 0);
    public string Error { get; set; } = "";
    public Dictionary<string, string>? CustomHeaders { get; set; }
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedUtc { get; set; }
}

public sealed class DownloadsTrackerService
{
    private readonly ProcessRunner _runner;
    private readonly HydraAndSteamService _hydraSteam;
    private HydraParityService? _hydraParity;
    private UserCustomizationAndRulesService? _userCustom;

    public void AttachUserCustomization(UserCustomizationAndRulesService uc)
    {
        _userCustom = uc;
        try
        {
            var ep = uc.GetRawStateSnapshot().Endpoints;
            UpdateCachedQbitCredentials(ep?.QbittorrentUrl, ep?.QbittorrentUsername, ep?.QbittorrentPassword);
        }
        catch { }
    }
    private static readonly CookieContainer QbitCookies = new();
    private static readonly HttpClient DownloadHttp = CreateDownloadHttp();
    private static readonly HttpClient LocalProbeHttp = new(new HttpClientHandler { CookieContainer = QbitCookies, UseCookies = true })
    {
        Timeout = TimeSpan.FromSeconds(3.5)
    };

    private static HttpClient CreateDownloadHttp()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 64);
        handler.AutomaticDecompression = DecompressionMethods.None;
        handler.MaxAutomaticRedirections = 10;
        handler.InitialHttp2StreamWindowSize = 4 * 1024 * 1024;
        var c = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        return c;
    }

    /// <summary>
    /// Curated high-uptime public UDP/HTTP trackers automatically appended (deduplicated) to magnets
    /// so MonoTorrent &amp; qBittorrent connect to seeds in ~2 seconds instead of crawling DHT for minutes.
    /// </summary>
    public static readonly string[] HighSpeedPublicTrackers =
    {
        "udp://tracker.opentrackr.org:1337/announce",
        "udp://open.stealth.si:80/announce",
        "udp://tracker.torrent.eu.org:451/announce",
        "udp://exodus.desync.com:6969/announce",
        "udp://open.demonii.com:1337/announce",
        "udp://tracker.tiny-vps.com:6969/announce",
        "udp://explodie.org:6969/announce",
        "udp://tracker.dler.org:6969/announce",
        "udp://tracker.moeking.me:6969/announce",
        "udp://p4p.arenabg.com:1337/announce",
        "udp://tracker.bittor.pw:1337/announce",
        "udp://bt1.archive.org:6969/announce",
        "udp://bt2.archive.org:6969/announce",
        "http://tracker.opentrackr.org:1337/announce"
    };

    public static string BoostMagnetTrackers(string magnetUri, IEnumerable<string>? extraTrackers = null)
    {
        if (string.IsNullOrWhiteSpace(magnetUri) || !magnetUri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return magnetUri ?? "";

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(magnetUri, @"(?:^|[?&])tr=([^&]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            try { existing.Add(Uri.UnescapeDataString(m.Groups[1].Value).Trim()); } catch { }
        }

        var sb = new System.Text.StringBuilder(magnetUri.Trim());
        IEnumerable<string> pool = extraTrackers != null
            ? extraTrackers.Concat(HighSpeedPublicTrackers)
            : HighSpeedPublicTrackers;
        foreach (var rawTr in pool)
        {
            string tr = (rawTr ?? "").Trim();
            if (string.IsNullOrWhiteSpace(tr) || !existing.Add(tr)) continue;
            sb.Append("&tr=").Append(Uri.EscapeDataString(tr));
        }
        return sb.ToString();
    }

    private readonly ConcurrentDictionary<string, DirectDownloadItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TransientToolProgressJob> _transientToolJobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _qbitSeenInProgress = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _qbitNotifiedDone = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _ctsMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pauseRequested = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _histLock = new();
    private readonly Lock _pingGuardLock = new();
    private TorrentPingGuardConfig _pingGuardCfg = new();
    private bool _pingGuardThrottlingNow;
    private long _preGameDownloadLimitBytes;
    private long _preGameUploadLimitBytes;
    private string _activeGuardedGameExe = "";
    private static readonly FieldInfo? HydraJobsField = typeof(HydraParityService).GetField("_jobs", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly HashSet<string> SequentialVideoExts = new(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".avi", ".webm" };
    private string HistoryPath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "download-history.json");
    private string PingGuardPath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "torrent-ping-guard.json");

    public bool AutoGamePingGuardEnabled
    {
        get { lock (_pingGuardLock) return _pingGuardCfg.AutoGamePingGuardEnabled; }
        set
        {
            lock (_pingGuardLock)
            {
                _pingGuardCfg.AutoGamePingGuardEnabled = value;
                SavePingGuardConfigLocked();
            }
        }
    }

    static DownloadsTrackerService()
    {
        // DownloadHttp UA configured in CreateDownloadHttp()
    }

    public DownloadsTrackerService(ProcessRunner runner, HydraAndSteamService hydraSteam)
    {
        _runner = runner;
        _hydraSteam = hydraSteam;
        LoadHistory();
        LoadPingGuardConfig();
    }

    public void AttachHydraParity(HydraParityService hydraParity)
    {
        _hydraParity = hydraParity;
        _staticHydraRef = hydraParity;
    }

    private void LoadHistory()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(HistoryPath);
            if (string.IsNullOrWhiteSpace(raw)) return;
            var list = JsonSerializer.Deserialize<List<DirectDownloadItem>>(raw) ?? new();
            foreach (var it in list.Take(120))
            {
                if (string.IsNullOrWhiteSpace(it.Id)) continue;
                if (it.State is "downloading" or "queued") it.State = "paused";
                it.SpeedMbps = 0;
                _items[it.Id] = it;
            }
        }
        catch { }
    }

    private void SaveHistory()
    {
        lock (_histLock)
        {
            try
            {
                var snap = _items.Values.OrderByDescending(x => x.StartedUtc).Take(120).ToList();
                AtomicJsonStore.WriteJson(HistoryPath, snap, UccJson.Indented);
            }
            catch { }
        }
    }

    public event Action<string, string>? DownloadCompleted;

    public static bool IsProtocolHandlerRegistered(string scheme) =>
        !string.IsNullOrWhiteSpace(GetProtocolHandlerCommand(scheme));

    public static string? GetProtocolHandlerCommand(string scheme)
    {
        if (string.IsNullOrWhiteSpace(scheme)) return null;
        string key = scheme.Trim().TrimEnd(':');

        static string? ReadCommand(RegistryKey root, string subPath)
        {
            try
            {
                using var rk = root.OpenSubKey(subPath);
                string? cmd = rk?.GetValue("") as string;
                return string.IsNullOrWhiteSpace(cmd) ? null : cmd;
            }
            catch { return null; }
        }

        // 1. Modern Windows 10/11 per-user Default Apps UserChoice -> ProgId
        try
        {
            using var uc = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{key}\UserChoice");
            string? progId = uc?.GetValue("ProgId") as string;
            if (!string.IsNullOrWhiteSpace(progId))
            {
                string? cmd = ReadCommand(Registry.CurrentUser, $@"Software\Classes\{progId}\shell\open\command")
                           ?? ReadCommand(Registry.ClassesRoot, $@"{progId}\shell\open\command");
                if (cmd != null) return cmd;
            }
        }
        catch { }

        // 2. Classic HKCU / HKCR / HKLM scheme command
        string? direct = ReadCommand(Registry.CurrentUser, $@"Software\Classes\{key}\shell\open\command")
                      ?? ReadCommand(Registry.ClassesRoot, $@"{key}\shell\open\command")
                      ?? ReadCommand(Registry.LocalMachine, $@"SOFTWARE\Classes\{key}\shell\open\command");
        if (direct != null) return direct;

        // 3. Registered magnet ProgIds (e.g. qBittorrent 5.x registers qBittorrent.Url.Magnet before UserChoice is set)
        if (key.Equals("magnet", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var progId in new[] { "qBittorrent.Url.Magnet", "Transmission.Magnet", "Deluge.Magnet" })
            {
                string? cmd = ReadCommand(Registry.LocalMachine, $@"SOFTWARE\Classes\{progId}\shell\open\command")
                           ?? ReadCommand(Registry.CurrentUser, $@"Software\Classes\{progId}\shell\open\command")
                           ?? ReadCommand(Registry.ClassesRoot, $@"{progId}\shell\open\command");
                if (cmd != null) return cmd;
            }
        }

        return null;
    }

    private static bool IsPrivateOrLoopbackIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 10 || b[0] == 127 || b[0] == 0) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 169 && b[1] == 254) return true;
        }
        else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
            byte[] b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true;
        }
        return false;
    }

    private static async Task<bool> IsSafePublicUrlAsync(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return false;
        if (IPAddress.TryParse(uri.Host, out var ip)) return !IsPrivateOrLoopbackIp(ip);
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(uri.Host);
            var clean = addrs.Where(a => !DohResilientNetwork.IsSinkholeOrPrivateIp(a)).ToArray();
            if (clean.Length > 0) return clean.All(a => !IsPrivateOrLoopbackIp(a));
        }
        catch { }

        if (DohResilientNetwork.DohMode != "system_dns_only")
        {
            try
            {
                var dohAddrs = await DohResilientNetwork.ResolveViaDohAsync(uri.Host);
                if (dohAddrs.Length > 0) return dohAddrs.All(a => !IsPrivateOrLoopbackIp(a));
            }
            catch { }
        }
        return false;
    }

    /// <summary>
    /// Verifies free disk space before allocating large downloads (RandomAccess.SetLength / MonoTorrent).
    /// When autoPickLargestDrive is enabled and the target drive lacks space, automatically reroutes onto
    /// the fixed drive with the most available space so Friend laptops with small C: drives never hit 0 bytes!
    /// </summary>
    public static (bool Ok, string FinalPath, bool ReroutedDrive, string Message) ResolvePathWithDiskSpaceGuard(
        string targetFileOrFolderPath,
        long requiredBytes,
        bool isDirectoryPath = false,
        bool autoPickLargestDrive = true)
    {
        if (requiredBytes <= 0 || string.IsNullOrWhiteSpace(targetFileOrFolderPath))
            return (true, targetFileOrFolderPath, false, "");

        const long SafetyHeadroomBytes = 768L * 1024 * 1024; // Keep >= 768 MB OS breathing room
        long neededWithBuffer = requiredBytes + SafetyHeadroomBytes;

        try
        {
            string full = Path.GetFullPath(targetFileOrFolderPath);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root))
            {
                var curDrive = new DriveInfo(root);
                if (curDrive.IsReady && curDrive.AvailableFreeSpace >= neededWithBuffer)
                    return (true, full, false, "");

                long curFree = curDrive.IsReady ? curDrive.AvailableFreeSpace : 0;
                if (autoPickLargestDrive)
                {
                    var bestDrive = DriveInfo.GetDrives()
                        .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && !UniversalPlatformResolver.ShouldSkipSleepingStorage(d.RootDirectory.FullName))
                        .OrderByDescending(d => d.AvailableFreeSpace)
                        .FirstOrDefault(d => d.AvailableFreeSpace >= neededWithBuffer + 512L * 1024 * 1024);

                    if (bestDrive != null)
                    {
                        string leaf = Path.GetFileName(full.TrimEnd('\\', '/'));
                        string reroutedDir = Path.Combine(bestDrive.RootDirectory.FullName, "UCC-Downloads");
                        Directory.CreateDirectory(reroutedDir);
                        string reroutedPath = isDirectoryPath ? reroutedDir : Path.Combine(reroutedDir, leaf);
                        double needGb = requiredBytes / 1073741824.0;
                        double freeGb = bestDrive.AvailableFreeSpace / 1073741824.0;
                        return (true, reroutedPath, true,
                            string.Create(System.Globalization.CultureInfo.InvariantCulture,
                                $"Drive {root} was low on space; auto-rerouted {needGb:0.00} GB download to {bestDrive.Name} ({freeGb:0.0} GB free)."));
                    }
                }

                double reqGb = requiredBytes / 1073741824.0;
                double availGb = curFree / 1073741824.0;
                return (false, full, false,
                    string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"Insufficient free disk space on {root} — download needs {reqGb:0.00} GB (+0.75 GB OS buffer), but only {availGb:0.00} GB is free."));
            }
        }
        catch { }

        return (true, targetFileOrFolderPath, false, "");
    }

    internal static void ApplyCustomHeaders(HttpRequestMessage req, Dictionary<string, string>? headers)
    {
        if (headers == null || headers.Count == 0) return;
        foreach (var kv in headers)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value)) continue;
            req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Trim();
        return string.IsNullOrEmpty(name) ? $"download-{DateTime.Now:yyyyMMdd-HHmmss}.bin" : name;
    }

    public async Task<object> StartDirectDownloadAsync(string rawUrl, string? requestedFileName = null, string? overrideDir = null, Dictionary<string, string>? customHeaders = null)
    {
        if (!Uri.TryCreate(rawUrl?.Trim(), UriKind.Absolute, out var uri))
            return new { ok = false, message = "Invalid URL — provide a direct http:// or https:// link." };
        if (!await IsSafePublicUrlAsync(uri))
            return new { ok = false, message = "Blocked: only public http:// and https:// download URLs are allowed." };

        string leaf = !string.IsNullOrWhiteSpace(requestedFileName)
            ? requestedFileName.Trim()
            : Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(leaf) || !leaf.Contains('.'))
            leaf = string.IsNullOrWhiteSpace(leaf) ? $"download-{DateTime.Now:HHmmss}" : leaf;
        leaf = SanitizeFileName(leaf);

        string targetDir = (!string.IsNullOrWhiteSpace(overrideDir) && Path.IsPathRooted(overrideDir))
            ? overrideDir.Trim()
            : PcProfileManager.Current.DownloadsDir;
        if (string.IsNullOrWhiteSpace(targetDir))
            targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Directory.CreateDirectory(targetDir);

        string savePath = Path.Combine(targetDir, leaf);
        if (File.Exists(savePath))
        {
            string stem = Path.GetFileNameWithoutExtension(leaf);
            string ext = Path.GetExtension(leaf);
            savePath = Path.Combine(targetDir, $"{stem}-{DateTime.Now:HHmmss}{ext}");
            leaf = Path.GetFileName(savePath);
        }

        string id = Guid.NewGuid().ToString("N")[..10];
        var item = new DirectDownloadItem
        {
            Id = id,
            FileName = leaf,
            Url = uri.ToString(),
            SavePath = savePath,
            CustomHeaders = customHeaders != null && customHeaders.Count > 0 ? new Dictionary<string, string>(customHeaders, StringComparer.OrdinalIgnoreCase) : null,
            State = "downloading",
            StartedUtc = DateTime.UtcNow
        };
        var cts = new CancellationTokenSource();
        _items[id] = item;
        _ctsMap[id] = cts;
        SaveHistory();
        RunDirectWorker(item, uri, cts, resumeFromBytes: 0);
        LiveEventBus.Emit(
            category: "download_started",
            title: $"Download Started: {leaf}",
            summary: $"Direct multi-stream download -> {targetDir}",
            severity: "info",
            details: new[] { $"File: {leaf}", $"Folder: {targetDir}" },
            refreshTargets: new[] { "downloads" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "View Queue" },
            source: "Direct Downloader");
        return new { ok = true, id, item, message = $"Started downloading {leaf} to {targetDir}." };
    }

    private void RunDirectWorker(DirectDownloadItem item, Uri uri, CancellationTokenSource cts, long resumeFromBytes)
    {
        _ = Task.Run(async () =>
        {
            string id = item.Id;
            string savePath = item.SavePath;
            try
            {
                // Probe byte-range support on fresh downloads so files >= 8 MB run across 8 parallel streams (maxes out fiber/CDN caps!)
                bool useSegmented = false;
                long probedTotal = 0;
                if (resumeFromBytes <= 0)
                {
                    try
                    {
                        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                        probeCts.CancelAfter(TimeSpan.FromSeconds(8));
                        using var probeReq = new HttpRequestMessage(HttpMethod.Get, uri);
                        probeReq.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
                        ApplyCustomHeaders(probeReq, item.CustomHeaders);
                        using var probeResp = await DownloadHttp.SendAsync(probeReq, HttpCompletionOption.ResponseHeadersRead, probeCts.Token);
                        string? probeType = probeResp.Content.Headers.ContentType?.MediaType;
                        if (probeResp.StatusCode == HttpStatusCode.PartialContent
                            && (probeType == null || !probeType.Contains("text/html", StringComparison.OrdinalIgnoreCase)))
                        {
                            probedTotal = probeResp.Content.Headers.ContentRange?.Length ?? 0;
                            if (probedTotal >= 8L * 1024 * 1024) useSegmented = true;
                        }
                    }
                    catch { }
                }

                if (probedTotal > 0)
                {
                    var spaceCheck = ResolvePathWithDiskSpaceGuard(savePath, probedTotal, isDirectoryPath: false, autoPickLargestDrive: true);
                    if (!spaceCheck.Ok)
                    {
                        item.State = "failed";
                        item.Error = spaceCheck.Message;
                        item.FinishedUtc = DateTime.UtcNow;
                        return;
                    }
                    if (spaceCheck.ReroutedDrive)
                    {
                        savePath = spaceCheck.FinalPath;
                        item.SavePath = savePath;
                        _runner.Log("Disk Guard", spaceCheck.Message);
                    }
                }

                if (useSegmented && probedTotal >= 8L * 1024 * 1024)
                {
                    item.TotalBytes = probedTotal;
                    item.BytesDownloaded = 0;
                    int segCount = Math.Clamp(_hydraParity?.GetSegmentedConnections() ?? 8, 1, 16);
                    long chunkSize = probedTotal / segCount;
                    long downloaded = 0;
                    var sw = Stopwatch.StartNew();
                    long lastBytes = 0;
                    long lastMs = 0;

                    using var handle = File.OpenHandle(savePath, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite, FileOptions.Asynchronous);
                    RandomAccess.SetLength(handle, probedTotal);

                    using var speedTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(400));
                    using var speedCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    var sampler = Task.Run(async () =>
                    {
                        try
                        {
                            while (await speedTimer.WaitForNextTickAsync(speedCts.Token))
                            {
                                long cur = Interlocked.Read(ref downloaded);
                                long nowMs = sw.ElapsedMilliseconds;
                                double sec = Math.Max(0.05, (nowMs - lastMs) / 1000.0);
                                item.BytesDownloaded = cur;
                                item.SpeedMbps = Math.Round(((cur - lastBytes) / (1024.0 * 1024.0)) / sec, 2);
                                lastBytes = cur;
                                lastMs = nowMs;
                            }
                        }
                        catch { }
                    }, CancellationToken.None);

                    try
                    {
                        var segTasks = new List<Task>(segCount);
                        for (int idx = 0; idx < segCount; idx++)
                        {
                            long start = idx * chunkSize;
                            long end = (idx == segCount - 1) ? (probedTotal - 1) : (start + chunkSize - 1);
                            segTasks.Add(Task.Run(async () =>
                            {
                                using var segReq = new HttpRequestMessage(HttpMethod.Get, uri);
                                segReq.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(start, end);
                                ApplyCustomHeaders(segReq, item.CustomHeaders);
                                using var segResp = await DownloadHttp.SendAsync(segReq, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                                segResp.EnsureSuccessStatusCode();
                                await using var s = await segResp.Content.ReadAsStreamAsync(cts.Token);
                                byte[] buf = new byte[262144];
                                long pos = start;
                                int r;
                                while ((r = await s.ReadAsync(buf, cts.Token)) > 0)
                                {
                                    await RandomAccess.WriteAsync(handle, buf.AsMemory(0, r), pos, cts.Token);
                                    pos += r;
                                    Interlocked.Add(ref downloaded, r);
                                }
                            }, cts.Token));
                        }
                        await Task.WhenAll(segTasks);
                    }
                    finally
                    {
                        speedCts.Cancel();
                        try { await sampler; } catch { }
                    }

                    item.BytesDownloaded = Interlocked.Read(ref downloaded);
                    item.SpeedMbps = 0;
                    item.State = "completed";
                    item.FinishedUtc = DateTime.UtcNow;
                    try { DownloadCompleted?.Invoke(item.FileName, item.SavePath); } catch { }
                    return;
                }

                using var reqMsg = new HttpRequestMessage(HttpMethod.Get, uri);
                ApplyCustomHeaders(reqMsg, item.CustomHeaders);
                if (resumeFromBytes > 0 && File.Exists(savePath))
                    reqMsg.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(resumeFromBytes, null);

                using var resp = await DownloadHttp.SendAsync(reqMsg, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    item.State = "failed";
                    item.Error = $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}";
                    item.FinishedUtc = DateTime.UtcNow;
                    return;
                }

                string? ctype = resp.Content.Headers.ContentType?.MediaType;
                if (ctype != null && ctype.Contains("text/html", StringComparison.OrdinalIgnoreCase))
                {
                    item.State = "failed";
                    item.Error = "Host returned a web page instead of a file — open the link in your browser.";
                    item.FinishedUtc = DateTime.UtcNow;
                    return;
                }

                bool isPartial = resp.StatusCode == HttpStatusCode.PartialContent && resumeFromBytes > 0;
                if (!isPartial)
                {
                    item.BytesDownloaded = 0;
                    item.TotalBytes = resp.Content.Headers.ContentLength ?? 0;
                    if (item.TotalBytes > 0)
                    {
                        var spaceSingle = ResolvePathWithDiskSpaceGuard(savePath, item.TotalBytes, isDirectoryPath: false, autoPickLargestDrive: true);
                        if (!spaceSingle.Ok)
                        {
                            item.State = "failed";
                            item.Error = spaceSingle.Message;
                            item.FinishedUtc = DateTime.UtcNow;
                            return;
                        }
                        if (spaceSingle.ReroutedDrive)
                        {
                            savePath = spaceSingle.FinalPath;
                            item.SavePath = savePath;
                            _runner.Log("Disk Guard", spaceSingle.Message);
                        }
                    }
                }
                else
                {
                    item.BytesDownloaded = resumeFromBytes;
                    if (resp.Content.Headers.ContentRange?.Length is > 0)
                        item.TotalBytes = resp.Content.Headers.ContentRange.Length.Value;
                    else if (resp.Content.Headers.ContentLength is > 0)
                        item.TotalBytes = resumeFromBytes + resp.Content.Headers.ContentLength.Value;
                }

                await using var src = await resp.Content.ReadAsStreamAsync(cts.Token);
                await using var dst = new FileStream(savePath, isPartial ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 262144, useAsync: true);

                byte[] bufSingle = new byte[262144];
                var swSingle = Stopwatch.StartNew();
                long lastSingleBytes = item.BytesDownloaded;
                long lastSingleMs = 0;
                int read;
                while ((read = await src.ReadAsync(bufSingle, cts.Token)) > 0)
                {
                    await dst.WriteAsync(bufSingle.AsMemory(0, read), cts.Token);
                    item.BytesDownloaded += read;
                    long nowMs = swSingle.ElapsedMilliseconds;
                    if (nowMs - lastSingleMs >= 400)
                    {
                        double sec = (nowMs - lastSingleMs) / 1000.0;
                        item.SpeedMbps = Math.Round(((item.BytesDownloaded - lastSingleBytes) / (1024.0 * 1024.0)) / Math.Max(0.05, sec), 2);
                        lastSingleBytes = item.BytesDownloaded;
                        lastSingleMs = nowMs;
                    }
                }
                item.SpeedMbps = 0;
                item.State = "completed";
                item.FinishedUtc = DateTime.UtcNow;
                try { DownloadCompleted?.Invoke(item.FileName, item.SavePath); } catch { }
            }
            catch (OperationCanceledException)
            {
                bool isPause;
                lock (_pauseRequested) isPause = _pauseRequested.Remove(id);
                item.SpeedMbps = 0;
                if (isPause)
                {
                    item.State = "paused";
                }
                else
                {
                    item.State = "cancelled";
                    item.FinishedUtc = DateTime.UtcNow;
                    try { if (File.Exists(savePath)) File.Delete(savePath); } catch { }
                }
            }
            catch (Exception ex)
            {
                item.State = "failed";
                item.SpeedMbps = 0;
                item.Error = ex.Message;
                item.FinishedUtc = DateTime.UtcNow;
            }
            finally
            {
                _ctsMap.TryRemove(id, out _);
                cts.Dispose();
                SaveHistory();
            }
        });
    }

    public object PauseDownload(string id)
    {
        if (!_items.TryGetValue(id, out var it)) return new { ok = false, message = "Download not found." };
        if (_ctsMap.TryGetValue(id, out var cts))
        {
            lock (_pauseRequested) _pauseRequested.Add(id);
            it.State = "paused";
            it.SpeedMbps = 0;
            cts.Cancel();
            SaveHistory();
            return new { ok = true, message = $"Paused '{it.FileName}'." };
        }
        if (it.State == "queued")
        {
            it.State = "paused";
            SaveHistory();
            return new { ok = true, message = $"Paused '{it.FileName}'." };
        }
        return new { ok = false, message = "Download is not active." };
    }

    public async Task<object> ResumeDownloadAsync(string id)
    {
        if (!_items.TryGetValue(id, out var it)) return new { ok = false, message = "Download not found." };
        if (_ctsMap.ContainsKey(id)) return new { ok = false, message = "Already downloading." };
        if (!Uri.TryCreate(it.Url, UriKind.Absolute, out var uri) || !await IsSafePublicUrlAsync(uri))
            return new { ok = false, message = "Invalid or blocked URL." };

        long existing = File.Exists(it.SavePath) ? new FileInfo(it.SavePath).Length : 0;
        it.State = "downloading";
        it.Error = "";
        it.FinishedUtc = null;
        var cts = new CancellationTokenSource();
        _ctsMap[id] = cts;
        SaveHistory();
        RunDirectWorker(it, uri, cts, existing);
        return new { ok = true, message = $"Resumed '{it.FileName}'{(existing > 0 ? $" from {Math.Round(existing / (1024.0 * 1024.0), 1)} MB" : "")}." };
    }

    public object RemoveDownload(string id)
    {
        if (_ctsMap.TryGetValue(id, out var cts)) cts.Cancel();
        bool rem = _items.TryRemove(id, out _);
        SaveHistory();
        return new { ok = rem, message = rem ? "Removed from history." : "Item not found." };
    }

    public object MovePriority(string id, string dir)
    {
        if (!_items.TryGetValue(id, out var it)) return new { ok = false, message = "Item not found." };
        int maxP = _items.Values.Count > 0 ? _items.Values.Max(x => x.Priority) : 0;
        it.Priority = dir == "top" ? maxP + 10 : (dir == "up" ? it.Priority + 1 : Math.Max(0, it.Priority - 1));
        SaveHistory();
        return new { ok = true, message = "Updated queue priority." };
    }

    public object CancelDownload(string id)
    {
        if (_ctsMap.TryGetValue(id, out var cts))
        {
            cts.Cancel();
            return new { ok = true, message = "Cancelled download." };
        }
        if (_items.TryGetValue(id, out var it) && it.State is "paused" or "queued")
        {
            it.State = "cancelled";
            it.FinishedUtc = DateTime.UtcNow;
            SaveHistory();
            return new { ok = true, message = "Cancelled download." };
        }
        return new { ok = false, message = "Download is not currently active." };
    }

    public object ClearFinished()
    {
        int removed = 0;
        foreach (var kv in _items.ToList())
        {
            if (kv.Value.State is "completed" or "failed" or "cancelled")
            {
                if (_items.TryRemove(kv.Key, out _)) removed++;
            }
        }
        SaveHistory();
        return new { ok = true, removed, message = $"Cleared {removed} finished item(s)." };
    }

    public object OpenDownload(string id, bool folder)
    {
        if (!_items.TryGetValue(id, out var it))
            return new { ok = false, message = "Download item not found." };
        if (folder)
        {
            string? dir = Path.GetDirectoryName(it.SavePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                _runner.LaunchDetached("explorer.exe", File.Exists(it.SavePath) ? $"/select,\"{it.SavePath}\"" : $"\"{dir}\"");
                return new { ok = true, message = $"Opened {dir}." };
            }
        }
        else if (File.Exists(it.SavePath))
        {
            _runner.LaunchDetached(it.SavePath);
            return new { ok = true, message = $"Opened {it.FileName}." };
        }
        return new { ok = false, message = "File not available yet." };
    }

    private static bool IsQbitV53Plus(IEnumerable<string>? lines = null)
    {
        try
        {
            if (lines != null)
            {
                foreach (var raw in lines)
                {
                    var t = raw.Trim();
                    if (t.StartsWith("MigrationVersion=", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(t[(t.IndexOf('=') + 1)..].Trim(), out int mv) && mv >= 12)
                        return true;
                }
            }
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string? exe = new[] { Path.Combine(pf, @"qBittorrent\qbittorrent.exe"), Path.Combine(pf86, @"qBittorrent\qbittorrent.exe") }
                .FirstOrDefault(File.Exists);
            if (exe != null)
            {
                var fv = FileVersionInfo.GetVersionInfo(exe);
                if (fv.FileMajorPart > 5 || (fv.FileMajorPart == 5 && fv.FileMinorPart >= 3)) return true;
            }
        }
        catch { }
        return false;
    }

    private static string GenerateQbitPbkdf2ByteArray()
    {
        byte[] pwBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
        byte[] salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        string pw = Convert.ToBase64String(pwBytes);
        byte[] dk = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            pw, salt, 100000, System.Security.Cryptography.HashAlgorithmName.SHA512, 64);
        return $"\"@ByteArray({Convert.ToBase64String(salt)}:{Convert.ToBase64String(dk)})\"";
    }

    public static (bool WebUiEnabled, bool NoSeedConfigured) ReadQbitIniFlags()
    {
        bool webUiLegacy = false, webUiV53 = false, hasCredsV53 = false, maxRatio0 = false, removeAct = false;
        try
        {
            if (!File.Exists(QbitIniPath)) return (false, false);
            var lines = File.ReadAllLines(QbitIniPath);
            bool v53 = IsQbitV53Plus(lines);
            string curSec = "";
            foreach (var raw in lines)
            {
                string l = raw.Trim();
                if (l.StartsWith("[") && l.EndsWith("]"))
                {
                    curSec = l[1..^1].Trim();
                    continue;
                }
                if (curSec.Equals("WebUI", StringComparison.OrdinalIgnoreCase))
                {
                    if (l.Equals("Enabled=true", StringComparison.OrdinalIgnoreCase)) webUiV53 = true;
                    if (l.StartsWith("Password_PBKDF2=", StringComparison.OrdinalIgnoreCase) && l.Length > 20) hasCredsV53 = true;
                    if (l.StartsWith("Password=", StringComparison.OrdinalIgnoreCase) && l.Length > 10) hasCredsV53 = true;
                }
                else if (curSec.Equals("Preferences", StringComparison.OrdinalIgnoreCase))
                {
                    if (l.Equals("WebUI\\Enabled=true", StringComparison.OrdinalIgnoreCase)) webUiLegacy = true;
                }
                if (l.Equals("Session\\GlobalMaxRatio=0", StringComparison.OrdinalIgnoreCase)) maxRatio0 = true;
                if (l.Equals("Session\\ShareLimitAction=Remove", StringComparison.OrdinalIgnoreCase)) removeAct = true;
            }
            bool webUi = v53 ? (webUiV53 && hasCredsV53) : (webUiLegacy || (webUiV53 && hasCredsV53));
            return (webUi, maxRatio0 && removeAct);
        }
        catch { return (false, false); }
    }

    private async Task<object> ProbeLocalQbittorrentAsync()
    {
        var (iniWebUi, iniNoSeed) = ReadQbitIniFlags();
        var ep = _userCustom?.GetRawStateSnapshot().Endpoints;
        string baseUrl = (ep?.QbittorrentUrl ?? ResolveEffectiveQbitBaseUrl()).TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl)) baseUrl = "http://127.0.0.1:8080";
        UpdateCachedQbitCredentials(baseUrl, ep?.QbittorrentUsername, ep?.QbittorrentPassword);
        try
        {
            using var probeResp1 = await LocalProbeHttp.GetAsync($"{baseUrl}/api/v2/torrents/info");
            HttpResponseMessage activeResp = probeResp1;
            HttpResponseMessage? probeResp2 = null;
            try
            {
                if (probeResp1.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized && !string.IsNullOrWhiteSpace(ep?.QbittorrentUsername))
                {
                    if (await TryQbitLoginAsync(baseUrl, ep.QbittorrentUsername, ep.QbittorrentPassword))
                    {
                        probeResp2 = await LocalProbeHttp.GetAsync($"{baseUrl}/api/v2/torrents/info");
                        activeResp = probeResp2;
                    }
                }
                if (!activeResp.IsSuccessStatusCode)
                    return new { connected = false, items = Array.Empty<object>(), noSeedAutoRemove = PcProfileManager.Current.QbitNoSeedAutoRemove, iniWebUi, iniNoSeed };
                string json = await activeResp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return new { connected = false, items = Array.Empty<object>(), noSeedAutoRemove = PcProfileManager.Current.QbitNoSeedAutoRemove, iniWebUi, iniNoSeed };
                var items = new List<object>();
                var finishedHashes = new List<(string Hash, string Name, string SavePath)>();
                foreach (var t in doc.RootElement.EnumerateArray().Take(40))
                {
                    string hash = t.TryGetProperty("hash", out var h) ? (h.GetString() ?? "") : "";
                    string name = t.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                    double prog = t.TryGetProperty("progress", out var p) ? p.GetDouble() : 0;
                    long dlSpeed = t.TryGetProperty("dlspeed", out var sp) ? sp.GetInt64() : 0;
                    long upSpeed = t.TryGetProperty("upspeed", out var up) ? up.GetInt64() : 0;
                    long eta = t.TryGetProperty("eta", out var et) ? et.GetInt64() : 0;
                    int seeds = t.TryGetProperty("num_seeds", out var sd) ? sd.GetInt32() : 0;
                    string state = t.TryGetProperty("state", out var st) ? (st.GetString() ?? "") : "";
                    string savePath = t.TryGetProperty("save_path", out var sv) ? (sv.GetString() ?? "") : "";
                    long size = t.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;
                    bool isPaused = state.Contains("pause", StringComparison.OrdinalIgnoreCase) || state.Contains("stop", StringComparison.OrdinalIgnoreCase);

                    if (!string.IsNullOrWhiteSpace(hash))
                    {
                        if (prog < 0.999)
                        {
                            _qbitSeenInProgress[hash] = true;
                        }
                        else if (prog >= 0.9999 && _qbitSeenInProgress.TryRemove(hash, out _) && _qbitNotifiedDone.TryAdd(hash, true))
                        {
                            string dom = LiveEventBus.InferDomainFromPath(savePath);
                            var targets = new List<string> { "downloads", "quickhub" };
                            if (dom != "downloads") targets.Add(dom);
                            LiveEventBus.Emit(
                                category: "download_finished",
                                title: $"Download Finished: {name}",
                                summary: $"qBittorrent finished saving into {savePath}",
                                severity: "success",
                                details: new[] { $"Torrent: {name}", $"Folder: {savePath}", $"Refreshed: {string.Join(", ", targets)}" },
                                refreshTargets: targets,
                                jumpTarget: LiveEventBus.BuildJumpForDomain(dom),
                                source: "qBittorrent",
                                soundSlot: "download_complete");
                        }
                    }

                    if (PcProfileManager.Current.QbitNoSeedAutoRemove && prog >= 0.9999 && !string.IsNullOrWhiteSpace(hash))
                    {
                        finishedHashes.Add((hash, name, savePath));
                        continue;
                    }

                    items.Add(new
                    {
                        hash,
                        name,
                        pct = (int)Math.Round(prog * 100),
                        speedMbps = Math.Round(dlSpeed / (1024.0 * 1024.0), 2),
                        upSpeedMbps = Math.Round(upSpeed / (1024.0 * 1024.0), 2),
                        etaSec = (eta > 0 && eta < 8640000) ? eta : 0,
                        seeds,
                        savePath,
                        sizeGb = Math.Round(size / (1024.0 * 1024.0 * 1024.0), 2),
                        state,
                        isPaused
                    });
                }

                foreach (var (fh, fname, fpath) in finishedHashes)
                {
                    if (_qbitNotifiedDone.TryAdd(fh, true))
                    {
                        string dom = LiveEventBus.InferDomainFromPath(fpath);
                        var targets = new List<string> { "downloads", "quickhub" };
                        if (dom != "downloads") targets.Add(dom);
                        LiveEventBus.Emit(
                            category: "download_finished",
                            title: $"Download Finished: {fname}",
                            summary: $"Completed & auto-removed from seeding queue (files kept in {fpath})",
                            severity: "success",
                            details: new[] { $"Torrent: {fname}", $"Folder: {fpath}", "Zero-Seed auto-removed" },
                            refreshTargets: targets,
                            jumpTarget: LiveEventBus.BuildJumpForDomain(dom),
                            source: "qBittorrent",
                            soundSlot: "download_complete");
                    }
                    try
                    {
                        string qbBase = baseUrl.TrimEnd('/');
                        using var delReq = BuildQbitPost(
                            $"{qbBase}/api/v2/torrents/delete",
                            new FormUrlEncodedContent(new Dictionary<string, string> { ["hashes"] = fh, ["deleteFiles"] = "false" }),
                            qbBase);
                        using var delResp = await LocalProbeHttp.SendAsync(delReq);
                        if (delResp.IsSuccessStatusCode)
                            _runner.Log("qBittorrent", $"Auto-removed finished torrent (no seeding, files kept on disk): {fname}");
                        else
                            _runner.Log("qBittorrent", $"Auto-remove finished torrent '{fname}' returned HTTP {(int)delResp.StatusCode} (check qBittorrent WebUI localhost auth).");
                    }
                    catch { }
                }

                _lastKnownQbitBaseUrl = baseUrl.TrimEnd('/');
                return new { connected = true, items, noSeedAutoRemove = PcProfileManager.Current.QbitNoSeedAutoRemove, iniWebUi = true, iniNoSeed, autoRemovedCount = finishedHashes.Count };
            }
            finally
            {
                probeResp2?.Dispose();
            }
        }
        catch
        {
            _lastKnownQbitBaseUrl = baseUrl.TrimEnd('/');
            return new { connected = false, items = Array.Empty<object>(), noSeedAutoRemove = PcProfileManager.Current.QbitNoSeedAutoRemove, iniWebUi, iniNoSeed };
        }
    }

    private static volatile string _lastKnownQbitBaseUrl = "";
    private static volatile string _lastKnownQbitUser = "";
    private static volatile string _lastKnownQbitPass = "";
    private static HydraParityService? _staticHydraRef;

    internal static void UpdateCachedQbitCredentials(string? url, string? user, string? pass)
    {
        if (!string.IsNullOrWhiteSpace(url)) _lastKnownQbitBaseUrl = url.Trim().TrimEnd('/');
        _lastKnownQbitUser = user ?? "";
        _lastKnownQbitPass = pass ?? "";
    }

    private static string ResolveEffectiveQbitBaseUrl()
    {
        if (!string.IsNullOrWhiteSpace(_lastKnownQbitBaseUrl))
            return _lastKnownQbitBaseUrl.TrimEnd('/');
        try
        {
            if (File.Exists(QbitIniPath))
            {
                string raw = File.ReadAllText(QbitIniPath);
                // Support both qBittorrent v5.3+ [WebUI]\nPort=... and legacy Preferences WebUI\Port=...
                var m53 = System.Text.RegularExpressions.Regex.Match(raw, @"(?ims)^\[WebUI\][^\[]*?^\s*Port\s*=\s*(\d+)");
                if (m53.Success) return $"http://127.0.0.1:{m53.Groups[1].Value}";
                var m = System.Text.RegularExpressions.Regex.Match(raw, @"(?im)^WebUI\\Port\s*=\s*(\d+)");
                if (m.Success) return $"http://127.0.0.1:{m.Groups[1].Value}";
            }
        }
        catch { }
        return "http://127.0.0.1:8080";
    }

    private static HttpRequestMessage BuildQbitPost(string url, HttpContent content, string qbBase)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        req.Headers.TryAddWithoutValidation("Origin", qbBase);
        req.Headers.TryAddWithoutValidation("Referer", qbBase + "/");
        return req;
    }

    private static async Task<bool> TryQbitLoginAsync(string qbBase, string? user = null, string? pass = null)
    {
        string u = !string.IsNullOrWhiteSpace(user) ? user : _lastKnownQbitUser;
        string p = !string.IsNullOrWhiteSpace(user) ? (pass ?? "") : _lastKnownQbitPass;
        if (string.IsNullOrWhiteSpace(u)) return false;
        try
        {
            using var req = BuildQbitPost($"{qbBase}/api/v2/auth/login",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = u, ["password"] = p }),
                qbBase);
            using var resp = await LocalProbeHttp.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return false;
            string body = (await resp.Content.ReadAsStringAsync()).Trim();
            return body.Equals("Ok.", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static async Task<HttpResponseMessage> SendQbitPostWithAuthRetryAsync(string qbBase, string path, Func<HttpContent> contentFactory)
    {
        using var req1 = BuildQbitPost($"{qbBase}{path}", contentFactory(), qbBase);
        var resp1 = await LocalProbeHttp.SendAsync(req1);
        if (resp1.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized && !string.IsNullOrWhiteSpace(_lastKnownQbitUser))
        {
            if (await TryQbitLoginAsync(qbBase))
            {
                resp1.Dispose();
                using var req2 = BuildQbitPost($"{qbBase}{path}", contentFactory(), qbBase);
                return await LocalProbeHttp.SendAsync(req2);
            }
        }
        return resp1;
    }

    public static async Task<object> ControlQbittorrentAsync(string action, string hash)
    {
        string targetHashes = string.IsNullOrWhiteSpace(hash) ? "all" : hash.Trim();
        string qbBase = ResolveEffectiveQbitBaseUrl();
        Task<HttpResponseMessage> PostForm(string ep, Dictionary<string, string> kv) =>
            SendQbitPostWithAuthRetryAsync(qbBase, $"/api/v2/torrents/{ep}", () => new FormUrlEncodedContent(kv));
        try
        {
            HttpResponseMessage? resp = null;
            try
            {
                if (action is "pause" or "pauseAll")
                {
                    resp = await PostForm("pause", new() { ["hashes"] = action == "pauseAll" ? "all" : targetHashes });
                    if (resp.StatusCode == HttpStatusCode.NotFound)
                    {
                        resp.Dispose();
                        resp = await PostForm("stop", new() { ["hashes"] = action == "pauseAll" ? "all" : targetHashes });
                    }
                }
                else if (action is "resume" or "resumeAll")
                {
                    resp = await PostForm("resume", new() { ["hashes"] = action == "resumeAll" ? "all" : targetHashes });
                    if (resp.StatusCode == HttpStatusCode.NotFound)
                    {
                        resp.Dispose();
                        resp = await PostForm("start", new() { ["hashes"] = action == "resumeAll" ? "all" : targetHashes });
                    }
                }
                else if (action == "recheck")
                {
                    resp = await PostForm("recheck", new() { ["hashes"] = targetHashes });
                }
                else if (action == "delete")
                {
                    resp = await PostForm("delete", new() { ["hashes"] = targetHashes, ["deleteFiles"] = "false" });
                }
                else
                {
                    return new { ok = false, message = $"Unknown qBittorrent action: {action}" };
                }
                return resp.IsSuccessStatusCode
                    ? new { ok = true, message = $"qBittorrent: {action} applied." }
                    : new { ok = false, message = $"qBittorrent returned HTTP {(int)resp.StatusCode}." };
            }
            finally
            {
                resp?.Dispose();
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"qBittorrent WebUI unreachable: {ex.Message}" };
        }
    }

    public static object EnableQbittorrentWebUi(bool? noSeedAutoRemoveOverride = null)
    {
        if (ActiveProcessSnapshotService.Shared.IsRunning("qbittorrent", maxAgeMs: 0))
            return new { ok = false, message = "Close qBittorrent first so it does not overwrite qBittorrent.ini on exit." };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(QbitIniPath)!);
            var lines = File.Exists(QbitIniPath) ? File.ReadAllLines(QbitIniPath).ToList() : new List<string>();
            bool v53 = IsQbitV53Plus(lines);
            if (v53)
                lines.RemoveAll(l => l.TrimStart().StartsWith("WebUI\\", StringComparison.OrdinalIgnoreCase));

            void Upsert(string section, string key, string val)
            {
                int secIdx = lines.FindIndex(l => l.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
                if (secIdx < 0)
                {
                    if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add("");
                    lines.Add($"[{section}]");
                    lines.Add($"{key}={val}");
                    return;
                }
                int endIdx = lines.FindIndex(secIdx + 1, l => l.TrimStart().StartsWith("["));
                if (endIdx < 0) endIdx = lines.Count;
                for (int i = secIdx + 1; i < endIdx; i++)
                {
                    if (lines[i].TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i] = $"{key}={val}";
                        return;
                    }
                }
                lines.Insert(endIdx, $"{key}={val}");
            }
            bool HasKey(string section, string keyPrefix)
            {
                int secIdx = lines.FindIndex(l => l.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
                if (secIdx < 0) return false;
                int endIdx = lines.FindIndex(secIdx + 1, l => l.TrimStart().StartsWith("["));
                if (endIdx < 0) endIdx = lines.Count;
                for (int i = secIdx + 1; i < endIdx; i++)
                    if (lines[i].TrimStart().StartsWith(keyPrefix, StringComparison.OrdinalIgnoreCase) && lines[i].Length > keyPrefix.Length + 2)
                        return true;
                return false;
            }

            // Respect configured custom port from Endpoints.QbittorrentUrl (or preserve existing qBittorrent.ini port) instead of clobbering to 8080!
            string desiredPort = "8080";
            if (!string.IsNullOrWhiteSpace(_lastKnownQbitBaseUrl) && Uri.TryCreate(_lastKnownQbitBaseUrl, UriKind.Absolute, out var parsedQb) && parsedQb.Port > 0)
                desiredPort = parsedQb.Port.ToString();
            bool applyNoSeed = noSeedAutoRemoveOverride ?? PcProfileManager.Current.QbitNoSeedAutoRemove;

            if (v53)
            {
                // qBittorrent v5.3+ (MigrationVersion >= 12) moved WebUI settings to dedicated [WebUI] — keep CSRFProtection=true so browser pages cannot CSRF-RCE localhost!
                Upsert("WebUI", "Enabled", "true");
                Upsert("WebUI", "Address", "127.0.0.1");
                if (!HasKey("WebUI", "Port=") || !string.IsNullOrWhiteSpace(_lastKnownQbitBaseUrl))
                    Upsert("WebUI", "Port", desiredPort);
                Upsert("WebUI", "LocalHostAuth", "false");
                Upsert("WebUI", "CSRFProtection", "true");
                if (!HasKey("WebUI", "Username=")) Upsert("WebUI", "Username", "ucc-local");
                if (!HasKey("WebUI", "Password_PBKDF2=") && !HasKey("WebUI", "Password="))
                    Upsert("WebUI", "Password_PBKDF2", GenerateQbitPbkdf2ByteArray());
            }
            else
            {
                Upsert("Preferences", "WebUI\\Enabled", "true");
                Upsert("Preferences", "WebUI\\Address", "127.0.0.1");
                if (!HasKey("Preferences", "WebUI\\Port=") || !string.IsNullOrWhiteSpace(_lastKnownQbitBaseUrl))
                    Upsert("Preferences", "WebUI\\Port", desiredPort);
                Upsert("Preferences", "WebUI\\LocalHostAuth", "false");
                Upsert("Preferences", "WebUI\\CSRFProtection", "true");
                if (!HasKey("Preferences", "WebUI\\Password_PBKDF2=") && !HasKey("Preferences", "WebUI\\Password="))
                {
                    if (!HasKey("Preferences", "WebUI\\Username=")) Upsert("Preferences", "WebUI\\Username", "ucc-local");
                    Upsert("Preferences", "WebUI\\Password_PBKDF2", GenerateQbitPbkdf2ByteArray());
                }
            }
            if (applyNoSeed)
            {
                Upsert("BitTorrent", "Session\\GlobalMaxRatio", "0");
                Upsert("BitTorrent", "Session\\GlobalMaxSeedingMinutes", "0");
                Upsert("BitTorrent", "Session\\GlobalMaxInactiveSeedingMinutes", "0");
                Upsert("BitTorrent", "Session\\ShareLimitAction", "Remove");
            }
            else
            {
                Upsert("BitTorrent", "Session\\GlobalMaxRatio", "-1");
                Upsert("BitTorrent", "Session\\GlobalMaxSeedingMinutes", "-1");
                Upsert("BitTorrent", "Session\\GlobalMaxInactiveSeedingMinutes", "-1");
            }
            File.WriteAllLines(QbitIniPath, lines, new System.Text.UTF8Encoding(false));
            PcProfileManager.Current.QbitNoSeedAutoRemove = applyNoSeed;
            PcProfileManager.Save(PcProfileManager.Current);
            try { _staticHydraRef?.SyncStopSeedingFlag(applyNoSeed); } catch { }
            return new { ok = true, noSeedAutoRemove = applyNoSeed, format = v53 ? "v5.3+[WebUI]" : "legacy[Preferences]", message = $"Configured qBittorrent localhost WebUI (127.0.0.1:{desiredPort}, {(v53 ? "v5.3 [WebUI]" : "legacy [Preferences]")}) + No-Seed Auto-Remove={(applyNoSeed ? "ON (ratio 0, keeps files)" : "OFF (normal seeding)")}. Reopen qBittorrent to apply!" };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
    }

    public static async Task<object> ApplyQbittorrentNoSeedAsync(bool autoRemove)
    {
        PcProfileManager.Current.QbitNoSeedAutoRemove = autoRemove;
        PcProfileManager.Save(PcProfileManager.Current);
        try { _staticHydraRef?.SyncStopSeedingFlag(autoRemove); } catch { }

        // Try live WebUI API first (works even while qBittorrent is running, and honors autoRemove=false!)
        try
        {
            string prefsJson = autoRemove
                ? JsonSerializer.Serialize(new
                {
                    max_ratio_enabled = true,
                    max_ratio = 0,
                    max_seeding_time_enabled = true,
                    max_seeding_time = 0,
                    max_inactive_seeding_time_enabled = true,
                    max_inactive_seeding_time = 0,
                    max_ratio_act = 1 // 1 = Remove torrent (keep files on disk)
                })
                : JsonSerializer.Serialize(new
                {
                    max_ratio_enabled = false,
                    max_seeding_time_enabled = false,
                    max_inactive_seeding_time_enabled = false
                });
            string qbBase = ResolveEffectiveQbitBaseUrl();
            using var resp = await SendQbitPostWithAuthRetryAsync(
                qbBase,
                "/api/v2/app/setPreferences",
                () => new FormUrlEncodedContent(new Dictionary<string, string> { ["json"] = prefsJson }));
            if (resp.IsSuccessStatusCode)
            {
                return new
                {
                    ok = true,
                    noSeedAutoRemove = autoRemove,
                    message = autoRemove
                        ? "Live qBittorrent set to Ratio 0 / 0 min / Remove Torrent (files kept on disk, zero seeding)."
                        : "Live qBittorrent No-Seed Auto-Remove turned OFF (global ratio/time limits disabled)."
                };
            }
        }
        catch { }

        // WebUI not connected -> write INI if qBittorrent is closed (preserving requested autoRemove state!)
        if (ActiveProcessSnapshotService.IsProcessRunning("qbittorrent", maxAgeMs: 500))
            return new { ok = false, needsClose = true, noSeedAutoRemove = autoRemove, message = "Saved preference, but qBittorrent WebUI is unreachable while running. Close qBittorrent once and click Apply so qBittorrent.ini is updated cleanly." };

        return EnableQbittorrentWebUi(autoRemove);
    }

    public async Task<object> GetUnifiedDownloadsStatusAsync()
    {
        bool magnetOk = IsProtocolHandlerRegistered("magnet");
        bool hydraOk = IsProtocolHandlerRegistered("hydralauncher");
        bool qobuzOk = IsProtocolHandlerRegistered("qobuzapp");
        bool steamOk = IsProtocolHandlerRegistered("steam");
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        bool qbitInstalled = File.Exists(Path.Combine(pf, @"qBittorrent\qbittorrent.exe"))
                          || File.Exists(Path.Combine(pf86, @"qBittorrent\qbittorrent.exe"));

        object? steamState = null;
        try { steamState = _hydraSteam.GetSteamStatusAndDownloads(); } catch { }

        var directItems = _items.Values
            .OrderByDescending(i => i.State == "downloading")
            .ThenByDescending(i => i.State == "queued")
            .ThenByDescending(i => i.Priority)
            .ThenByDescending(i => i.StartedUtc)
            .Select(i => new
            {
                i.Id,
                i.FileName,
                i.Url,
                i.SavePath,
                i.State,
                i.Priority,
                downloadedMb = Math.Round(i.BytesDownloaded / (1024.0 * 1024.0), 2),
                totalMb = Math.Round(i.TotalBytes / (1024.0 * 1024.0), 2),
                i.Pct,
                i.SpeedMbps,
                i.Error,
                startedAt = i.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            }).ToList();

        var qbit = await ProbeLocalQbittorrentAsync();
        var hydraJobs = _hydraParity?.GetManagedJobsForUnifiedQueue() ?? new List<object>();
        int activeHydraCount = hydraJobs.Count(j =>
        {
            var el = JsonSerializer.SerializeToElement(j);
            string st = el.TryGetProperty("status", out var s) ? (s.GetString() ?? "") : "";
            return st is "Downloading" or "Metadata" or "Extracting" or "Queued";
        });
        var transientJobs = GetTransientToolProgressJobsSnapshot();
        int activeTransientCount = transientJobs.Count(t => t.Status == "running");

        return new
        {
            ok = true,
            downloadsDir = PcProfileManager.Current.DownloadsDir,
            handlers = new
            {
                magnet = true, // Built-in MonoTorrent handles magnets even without qBittorrent!
                osMagnetRegistered = magnetOk,
                magnetApp = magnetOk ? GetProtocolHandlerCommand("magnet") : "Built-in UCC MonoTorrent Engine",
                hydra = hydraOk,
                qobuz = qobuzOk,
                steam = steamOk,
                qbittorrentInstalled = qbitInstalled,
                ytDlpInstalled = File.Exists(ProcessRunner.YtDlpExe),
                builtInMonoTorrent = true
            },
            activeDirectCount = directItems.Count(d => d.State == "downloading"),
            activeHydraCount,
            activeTransientToolCount = activeTransientCount,
            pingGuard = GetPingGuardStatusSnapshot(),
            transientToolJobs = transientJobs,
            hydraJobs,
            directDownloads = directItems,
            steam = steamState,
            qbittorrent = qbit
        };
    }

    public static string QbitIniPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"qBittorrent\qBittorrent.ini");

    public static string GetQbittorrentDefaultSavePath()
    {
        try
        {
            if (!File.Exists(QbitIniPath)) return "";
            foreach (var line in File.ReadAllLines(QbitIniPath))
            {
                if (line.StartsWith("Session\\DefaultSavePath=", StringComparison.OrdinalIgnoreCase))
                    return line[(line.IndexOf('=') + 1)..].Trim().Replace('/', '\\');
                if (line.StartsWith("Downloads\\SavePath=", StringComparison.OrdinalIgnoreCase))
                    return line[(line.IndexOf('=') + 1)..].Trim().Replace('/', '\\');
            }
        }
        catch { }
        return "";
    }

    public static object SyncQbittorrentSavePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || !Path.IsPathRooted(rawPath))
            return new { ok = false, message = "Provide a valid full folder path (e.g. D:\\films or D:\\Series)." };
        if (ActiveProcessSnapshotService.IsProcessRunning("qbittorrent", maxAgeMs: 500))
            return new { ok = false, message = "Close qBittorrent first so it does not overwrite qBittorrent.ini on exit." };

        try
        {
            string full = Path.GetFullPath(rawPath.Trim()).TrimEnd('\\');
            Directory.CreateDirectory(full);
            string qPath = full.Replace('\\', '/');
            Directory.CreateDirectory(Path.GetDirectoryName(QbitIniPath)!);
            var lines = File.Exists(QbitIniPath) ? File.ReadAllLines(QbitIniPath).ToList() : new List<string>();

            void Upsert(string section, string key, string val)
            {
                int secIdx = lines.FindIndex(l => l.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
                if (secIdx < 0)
                {
                    if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add("");
                    lines.Add($"[{section}]");
                    lines.Add($"{key}={val}");
                    return;
                }
                int endIdx = lines.FindIndex(secIdx + 1, l => l.TrimStart().StartsWith("["));
                if (endIdx < 0) endIdx = lines.Count;
                for (int i = secIdx + 1; i < endIdx; i++)
                {
                    if (lines[i].TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i] = $"{key}={val}";
                        return;
                    }
                }
                lines.Insert(endIdx, $"{key}={val}");
            }

            Upsert("BitTorrent", "Session\\DefaultSavePath", qPath);
            Upsert("Preferences", "Downloads\\SavePath", qPath);
            File.WriteAllLines(QbitIniPath, lines, new System.Text.UTF8Encoding(false));
            return new { ok = true, savePath = full, message = $"Synced qBittorrent default save path to {full}." };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
    }

    public static async Task<object> RestartQbittorrentAndEnableAsync(ProcessRunner runner)
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string? exe = new[]
        {
            Path.Combine(pf, @"qBittorrent\qbittorrent.exe"),
            Path.Combine(pf86, @"qBittorrent\qbittorrent.exe")
        }.FirstOrDefault(File.Exists);

        if (ActiveProcessSnapshotService.IsProcessRunning("qbittorrent", maxAgeMs: 0))
        {
            ActiveProcessSnapshotService.ForEachProcessByName("qbittorrent", p => p.CloseMainWindow());
            for (int i = 0; i < 14; i++)
            {
                await Task.Delay(350);
                if (!ActiveProcessSnapshotService.IsProcessRunning("qbittorrent", maxAgeMs: 0)) break;
            }
            if (ActiveProcessSnapshotService.IsProcessRunning("qbittorrent", maxAgeMs: 0))
            {
                return new
                {
                    ok = false,
                    message = "qBittorrent is still sitting in the Windows system tray — right-click its tray icon -> Exit, then click 'Enable WebUI + No-Seed' again."
                };
            }
        }

        var writeRes = EnableQbittorrentWebUi();
        bool okWrite = JsonSerializer.Serialize(writeRes).Contains("\"ok\":true");
        if (!okWrite) return writeRes;

        if (!string.IsNullOrEmpty(exe))
        {
            runner.LaunchDetached(exe);
            return new { ok = true, restarted = true, message = "Restarted qBittorrent with localhost WebUI (127.0.0.1:8080) + No-Seed Auto-Remove (Ratio 0, Remove torrent, keep files)!" };
        }
        return writeRes;
    }

    public async Task<object> RouteMagnetSmartAsync(
        string magnetUri,
        string? domainHint = null,
        string? titleHint = null,
        string? customSaveDir = null,
        string? seriesTitle = null,
        bool forceQbittorrent = false)
    {
        string mag = (magnetUri ?? "").Trim();
        if (string.IsNullOrWhiteSpace(mag) || !mag.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return new { ok = false, message = "Invalid magnet link." };

        // Boost every magnet with 14 high-uptime public trackers so qBittorrent & MonoTorrent find seeds immediately!
        mag = BoostMagnetTrackers(mag, _userCustom?.GetRawStateSnapshot().CustomTrackers);

        // Extract dn= display name from magnet URI if titleHint is blank
        string dn = (titleHint ?? "").Trim();
        if (string.IsNullOrEmpty(dn))
        {
            var dnMatch = System.Text.RegularExpressions.Regex.Match(mag, @"[?&]dn=([^&]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (dnMatch.Success) dn = Uri.UnescapeDataString(dnMatch.Groups[1].Value.Replace('+', ' ')).Trim();
        }
        if (string.IsNullOrEmpty(dn)) dn = "Magnet Download";

        string dom = (domainHint ?? "auto").Trim().ToLowerInvariant();
        if (dom is "films" or "movie" or "movies") dom = "film";
        else if (dom is "tvseries" or "series" or "show") dom = "tv";
        else if (dom is "games") dom = "game";

        if (dom is "" or "auto")
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(dn, @"(?i)(\bS\d{1,2}(E\d{1,3})?\b|\bSeason\s*\d{1,2}\b|\bComplete\s+Series\b)"))
                dom = "tv";
            else if (System.Text.RegularExpressions.Regex.IsMatch(dn, @"(?i)\b(19|20)\d{2}\b.*\b(2160p|1080p|720p|4K|BluRay|BDRip|WEB-DL|WEBRip|HDR|x265|HEVC|YTS)\b"))
                dom = "film";
            else
                dom = "game";
        }

        var prof = PcProfileManager.Current;
        string targetDir = (customSaveDir ?? "").Trim();
        if (string.IsNullOrWhiteSpace(targetDir) || !Path.IsPathRooted(targetDir))
        {
            if (dom == "film")
            {
                targetDir = !string.IsNullOrWhiteSpace(prof.PrimaryFilmDir)
                    ? prof.PrimaryFilmDir
                    : Path.Combine(prof.DownloadsDir, "Movies");
            }
            else if (dom == "tv")
            {
                string tvRoot = prof.SeriesRoots.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r))
                             ?? Path.Combine(Path.GetDirectoryName(prof.PrimaryFilmDir) ?? prof.DownloadsDir, "TV Series");
                string cleanShow = (seriesTitle ?? "").Trim();
                if (!string.IsNullOrEmpty(cleanShow))
                {
                    foreach (char c in Path.GetInvalidFileNameChars()) cleanShow = cleanShow.Replace(c, '_');
                    cleanShow = cleanShow.Trim().TrimEnd('.');
                }
                targetDir = !string.IsNullOrEmpty(cleanShow) ? Path.Combine(tvRoot, cleanShow) : tvRoot;
            }
            else
            {
                targetDir = !string.IsNullOrWhiteSpace(prof.PrimaryGameVault)
                    ? prof.PrimaryGameVault
                    : prof.DownloadsDir;
            }
        }
        if (string.IsNullOrWhiteSpace(targetDir))
            targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        try { Directory.CreateDirectory(targetDir); } catch { }

        string category = dom == "film" ? "UCC-Films" : (dom == "tv" ? "UCC-TV" : "UCC-Games");
        string hubName = dom == "film" ? "Movies (SmartCinema)" : (dom == "tv" ? "TV Series Hub" : "Games Library");

        // Smart Torrent Routing:
        // When qBittorrent is actively running on this PC (WebUI + No-Seed Ready), prefer live qBittorrent first for full UPnP/µTP/PeX/LSD swarm reach,
        // and fall back automatically to built-in MonoTorrent whenever qBittorrent is not running (e.g. Friend PCs without qBittorrent)!
        bool qbLiveNow = ActiveProcessSnapshotService.IsProcessRunning("qbittorrent", maxAgeMs: 1500);
        bool preferEmbedded = !forceQbittorrent
                           && !qbLiveNow
                           && _hydraParity != null
                           && string.Equals(_hydraParity.GetTorrentBackend(), "embedded", StringComparison.OrdinalIgnoreCase);
        if (preferEmbedded)
        {
            var mtDirect = await _hydraParity!.StartSmartTorrentOrDebridAsync(
                mag,
                gameTitle: dn,
                saveDir: targetDir,
                autoInstall: dom == "game",
                forceMode: "embedded");
            var nodeDirect = JsonSerializer.SerializeToNode(mtDirect);
            bool mtOkDirect = nodeDirect?["ok"]?.GetValue<bool>() ?? true;
            if (mtOkDirect)
            {
                _runner.Log("Smart Magnet Router", $"Started built-in MonoTorrent job (TorrentBackend=embedded) for '{dn}' [{dom}] -> {targetDir}");
                string mtMsgDirect = nodeDirect?["message"]?.GetValue<string>() ?? $"Started built-in torrent download to {targetDir}!";
                return new { ok = true, engine = "builtin-monotorrent", domain = dom, targetDir, job = mtDirect, message = $"{mtMsgDirect} -> {targetDir} ({hubName})" };
            }
        }

        // Tier 1: Direct qBittorrent WebUI /api/v2/torrents/add with explicit savepath + category + conditional No-Seed (supports Origin CSRF & WebUI auth!)
        var epCfg = _userCustom?.GetRawStateSnapshot().Endpoints;
        string qbBase = (epCfg?.QbittorrentUrl ?? ResolveEffectiveQbitBaseUrl()).TrimEnd('/');
        if (string.IsNullOrWhiteSpace(qbBase)) qbBase = "http://127.0.0.1:8080";
        UpdateCachedQbitCredentials(qbBase, epCfg?.QbittorrentUsername, epCfg?.QbittorrentPassword);
        bool enforceNoSeed = PcProfileManager.Current.QbitNoSeedAutoRemove;
        try
        {
            var form = new Dictionary<string, string>
            {
                ["urls"] = mag,
                ["savepath"] = targetDir,
                ["category"] = category
            };
            if (enforceNoSeed)
            {
                form["ratioLimit"] = "0";
                form["seedingTimeLimit"] = "0";
            }
            using var resp = await SendQbitPostWithAuthRetryAsync(qbBase, "/api/v2/torrents/add", () => new FormUrlEncodedContent(form));
            if (resp.IsSuccessStatusCode)
            {
                _lastKnownQbitBaseUrl = qbBase;
                _runner.Log("Smart Magnet Router", $"Queued '{dn}' [{dom}] via qBittorrent WebUI -> {targetDir}");
                string seedTag = enforceNoSeed ? "No-Seed Ratio 0" : "Normal Seeding";
                LiveEventBus.Emit(
                    category: "download_started",
                    title: $"Download Started: {dn}",
                    summary: $"Queued in qBittorrent ({seedTag}) -> {targetDir}",
                    severity: "info",
                    details: new[] { $"Engine: qBittorrent WebUI ({category})", $"Folder: {targetDir}", $"Seeding: {seedTag}" },
                    refreshTargets: new[] { "downloads" },
                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "View Queue" },
                    source: "qBittorrent");
                return new
                {
                    ok = true,
                    engine = "qbittorrent-webui",
                    domain = dom,
                    targetDir,
                    category,
                    message = $"Queued '{dn}' in qBittorrent -> {targetDir} ({seedTag} • {hubName})!"
                };
            }
        }
        catch { }

        // Tier 2: Installed & configured/running qBittorrent CLI (with safe trailing-backslash & quote escaping)
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string? qbExe = new[]
        {
            Path.Combine(pf, @"qBittorrent\qbittorrent.exe"),
            Path.Combine(pf86, @"qBittorrent\qbittorrent.exe")
        }.FirstOrDefault(File.Exists);

        bool qbRunning = ActiveProcessSnapshotService.Shared.IsRunning("qbittorrent");
        var (iniWebUi, iniNoSeed) = ReadQbitIniFlags();
        if (!string.IsNullOrEmpty(qbExe) && (forceQbittorrent || qbRunning || iniWebUi || _hydraParity == null))
        {
            if ((!iniWebUi || (enforceNoSeed && !iniNoSeed)) && !qbRunning)
                EnableQbittorrentWebUi(enforceNoSeed);

            // Escape trailing backslash and quotes cleanly via ProcessStartInfo.ArgumentList (immune to CommandLineToArgvW quote escaping bugs!)
            string safeDir = targetDir.Length > 3 ? targetDir.TrimEnd('\\') : targetDir;
            string safeMag = mag.Replace("\"", "").Replace("\r", "").Replace("\n", "");
            var psi = new ProcessStartInfo { FileName = qbExe, UseShellExecute = false, CreateNoWindow = false };
            psi.ArgumentList.Add($"--save-path={safeDir}");
            psi.ArgumentList.Add(safeMag);
            using var _ = Process.Start(psi);
            _runner.Log("Smart Magnet Router", $"Launched qBittorrent CLI for '{dn}' [{dom}] -> {safeDir}");
            LiveEventBus.Emit(
                category: "download_started",
                title: $"Download Started: {dn}",
                summary: $"Sent to qBittorrent CLI -> {safeDir}",
                severity: "info",
                details: new[] { $"Engine: qBittorrent CLI ({hubName})", $"Folder: {safeDir}" },
                refreshTargets: new[] { "downloads" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "View Queue" },
                source: "qBittorrent");
            return new
            {
                ok = true,
                engine = "qbittorrent-cli",
                domain = dom,
                targetDir = safeDir,
                message = $"Sent '{dn}' directly to qBittorrent saving into {safeDir} ({hubName})!"
            };
        }

        // Tier 3: Built-In UCC MonoTorrent No-Seed / Debrid Engine (100% Zero External Torrent Client Needed!)
        if (_hydraParity != null)
        {
            var mtRes = await _hydraParity.StartSmartTorrentOrDebridAsync(
                mag,
                gameTitle: dn,
                saveDir: targetDir,
                autoInstall: dom == "game",
                forceMode: "embedded");
            _runner.Log("Smart Magnet Router", $"Started built-in MonoTorrent/Debrid job for '{dn}' [{dom}] -> {targetDir}");
            var node = JsonSerializer.SerializeToNode(mtRes);
            bool mtOk = node?["ok"]?.GetValue<bool>() ?? true;
            string mtMsg = node?["message"]?.GetValue<string>() ?? $"Started built-in No-Seed torrent download to {targetDir}!";
            return new
            {
                ok = mtOk,
                engine = "builtin-monotorrent",
                domain = dom,
                targetDir,
                job = mtRes,
                message = $"{mtMsg} -> {targetDir} ({hubName})"
            };
        }

        if (IsProtocolHandlerRegistered("magnet"))
        {
            _runner.LaunchDetached(mag);
            return new { ok = true, engine = "os-handler", domain = dom, targetDir, message = $"Opened '{dn}' in system magnet handler (target folder: {targetDir})." };
        }

        return new { ok = false, missingHandler = true, message = "Could not start magnet download." };
    }

    public static object LaunchQbittorrent(ProcessRunner runner)
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string? exe = new[]
        {
            Path.Combine(pf, @"qBittorrent\qbittorrent.exe"),
            Path.Combine(pf86, @"qBittorrent\qbittorrent.exe")
        }.FirstOrDefault(File.Exists);

        if (string.IsNullOrEmpty(exe))
            return new { ok = false, message = "qBittorrent is not installed in Program Files." };

        if (!ActiveProcessSnapshotService.IsProcessRunning("qbittorrent", maxAgeMs: 500))
        {
            // Ensure WebUI + No-Seed flags are up to date before launching!
            var (iniWebUi, iniNoSeed) = ReadQbitIniFlags();
            if (!iniWebUi || !iniNoSeed) EnableQbittorrentWebUi();
            runner.LaunchDetached(exe);
            return new { ok = true, launched = true, message = "Launched qBittorrent (WebUI 127.0.0.1:8080 + No-Seed Auto-Remove active)." };
        }
        return new { ok = true, launched = false, message = "qBittorrent is already running." };
    }

    public async Task<object> HandoffMonoTorrentJobToQbittorrentAsync(string jobId)
    {
        if (_hydraParity == null)
            return new { ok = false, message = "Built-in torrent engine is not attached." };

        var (ok, mag, title, saveDir, err) = await _hydraParity.PopMagnetJobForExternalHandoffAsync(jobId);
        if (!ok)
            return new { ok = false, message = err };

        return await RouteMagnetSmartAsync(
            magnetUri: mag,
            domainHint: "auto",
            titleHint: title,
            customSaveDir: saveDir,
            forceQbittorrent: true);
    }

    public List<DirectDownloadItem> GetCompletedDirectDownloadsSnapshot() =>
        _items.Values
            .Where(i => i.State == "completed"
                     && !string.IsNullOrWhiteSpace(i.SavePath)
                     && !i.SavePath.Contains(@"\Temp\ucc_dlbench", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => i.FinishedUtc ?? i.StartedUtc)
            .Take(30)
            .ToList();

    // =========================================================================
    // TOOL #4: QBITTORRENT DEEP WEBAPI v2 UPGRADES, MONOTORRENT FALLBACK,
    //          ONLINE GAME-PING BANDWIDTH GUARD & TRANSIENT TOOL PROGRESS
    // =========================================================================

    private void LoadPingGuardConfig()
    {
        lock (_pingGuardLock)
        {
            try
            {
                var loaded = AtomicJsonStore.ReadJsonOrDefault(PingGuardPath, null, () => new TorrentPingGuardConfig());
                if (loaded.GameDownloadLimitBytes < 0) loaded.GameDownloadLimitBytes = 2L * 1024 * 1024;
                if (loaded.GameUploadLimitBytes < 0) loaded.GameUploadLimitBytes = 256L * 1024;
                if (loaded.BaselineDownloadLimitBytes < 0) loaded.BaselineDownloadLimitBytes = 0;
                if (loaded.BaselineUploadLimitBytes < 0) loaded.BaselineUploadLimitBytes = 0;
                _pingGuardCfg = loaded;
                _preGameDownloadLimitBytes = loaded.BaselineDownloadLimitBytes;
                _preGameUploadLimitBytes = loaded.BaselineUploadLimitBytes;
            }
            catch
            {
                _pingGuardCfg = new TorrentPingGuardConfig();
            }
        }
    }

    private void SavePingGuardConfigLocked()
    {
        try
        {
            AtomicJsonStore.WriteJson(PingGuardPath, _pingGuardCfg, UccJson.Indented);
        }
        catch { }
    }

    public object GetPingGuardStatusSnapshot()
    {
        lock (_pingGuardLock)
        {
            return new
            {
                autoGamePingGuardEnabled = _pingGuardCfg.AutoGamePingGuardEnabled,
                throttlingNow = _pingGuardThrottlingNow,
                activeGameExe = _activeGuardedGameExe,
                gameDownloadLimitBytes = _pingGuardCfg.GameDownloadLimitBytes,
                gameUploadLimitBytes = _pingGuardCfg.GameUploadLimitBytes,
                restoredDownloadLimitBytes = _preGameDownloadLimitBytes,
                restoredUploadLimitBytes = _preGameUploadLimitBytes
            };
        }
    }

    private string PrepareEffectiveQbitBaseUrl()
    {
        var ep = _userCustom?.GetRawStateSnapshot().Endpoints;
        string baseUrl = (ep?.QbittorrentUrl ?? ResolveEffectiveQbitBaseUrl()).TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl)) baseUrl = "http://127.0.0.1:8080";
        UpdateCachedQbitCredentials(baseUrl, ep?.QbittorrentUsername, ep?.QbittorrentPassword);
        return baseUrl;
    }

    private static async Task<HttpResponseMessage> SendQbitGetWithAuthRetryAsync(string qbBase, string pathAndQuery)
    {
        using var req1 = new HttpRequestMessage(HttpMethod.Get, $"{qbBase}{pathAndQuery}");
        req1.Headers.TryAddWithoutValidation("Origin", qbBase);
        req1.Headers.TryAddWithoutValidation("Referer", qbBase + "/");
        var resp1 = await LocalProbeHttp.SendAsync(req1);
        if (resp1.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized && !string.IsNullOrWhiteSpace(_lastKnownQbitUser))
        {
            if (await TryQbitLoginAsync(qbBase))
            {
                resp1.Dispose();
                using var req2 = new HttpRequestMessage(HttpMethod.Get, $"{qbBase}{pathAndQuery}");
                req2.Headers.TryAddWithoutValidation("Origin", qbBase);
                req2.Headers.TryAddWithoutValidation("Referer", qbBase + "/");
                return await LocalProbeHttp.SendAsync(req2);
            }
        }
        return resp1;
    }

    private static string NormalizeTorrentIdOrHash(string? raw)
    {
        string s = (raw ?? "").Trim();
        if (s.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            string btih = HydraParityService.ExtractMagnetBtih(s);
            if (!string.IsNullOrWhiteSpace(btih)) return btih;
        }
        return s;
    }

    private HydraManagedDownloadJob? TryFindMonoTorrentJob(string? idOrHash)
    {
        if (_hydraParity == null || HydraJobsField == null) return null;
        string key = NormalizeTorrentIdOrHash(idOrHash);
        if (string.IsNullOrWhiteSpace(key)) return null;

        try
        {
            if (HydraJobsField.GetValue(_hydraParity) is not ConcurrentDictionary<string, HydraManagedDownloadJob> dict)
                return null;

            if (dict.TryGetValue(key, out var direct) && direct.TorrentMgr != null)
                return direct;

            foreach (var job in dict.Values)
            {
                if (job.TorrentMgr == null) continue;
                string mgrHash = "";
                try { mgrHash = job.TorrentMgr.InfoHashes.V1OrV2.ToHex(); } catch { }
                if (!string.IsNullOrEmpty(mgrHash) && mgrHash.Equals(key, StringComparison.OrdinalIgnoreCase))
                    return job;
                string srcBtih = HydraParityService.ExtractMagnetBtih(job.SourceUrl);
                if (!string.IsNullOrEmpty(srcBtih) && srcBtih.Equals(key, StringComparison.OrdinalIgnoreCase))
                    return job;
            }
        }
        catch { }
        return null;
    }

    private static bool IsSequentialVideoFile(string? pathOrName)
    {
        if (string.IsNullOrWhiteSpace(pathOrName)) return false;
        string ext = Path.GetExtension(pathOrName);
        return !string.IsNullOrEmpty(ext) && SequentialVideoExts.Contains(ext);
    }

    private static int MapMonoTorrentPriorityToQbit(Priority p) => p switch
    {
        Priority.DoNotDownload => 0,
        Priority.High => 6,
        Priority.Highest or Priority.Immediate => 7,
        _ => 1
    };

    private static Priority MapQbitPriorityToMonoTorrent(int priority) => priority switch
    {
        <= 0 => Priority.DoNotDownload,
        6 => Priority.High,
        >= 7 => Priority.Highest,
        _ => Priority.Normal
    };

    private static int NormalizeQbitFilePriority(int priority) => priority switch
    {
        <= 0 => 0,
        6 => 6,
        >= 7 => 7,
        _ => 1
    };

    /// <summary>
    /// Watch-While-Downloading Sequential Cinema Mode for both qBittorrent WebAPI v2 and built-in MonoTorrent.
    /// </summary>
    public async Task<object> ToggleSequentialStreamAsync(string idOrHash)
    {
        string target = NormalizeTorrentIdOrHash(idOrHash);
        if (string.IsNullOrWhiteSpace(target))
            return new { ok = false, message = "Torrent hash or job ID is required." };

        bool preferMonoFirst = target.StartsWith("hy_", StringComparison.OrdinalIgnoreCase);
        if (!preferMonoFirst)
        {
            string qbBase = PrepareEffectiveQbitBaseUrl();
            try
            {
                using var infoPre = await SendQbitGetWithAuthRetryAsync(qbBase, $"/api/v2/torrents/info?hashes={Uri.EscapeDataString(target)}");
                if (infoPre.IsSuccessStatusCode)
                {
                    using var preDoc = JsonDocument.Parse(await infoPre.Content.ReadAsStringAsync());
                    if (preDoc.RootElement.ValueKind == JsonValueKind.Array && preDoc.RootElement.GetArrayLength() > 0)
                    {
                        var preEl = preDoc.RootElement[0];
                        string realHash = preEl.TryGetProperty("hash", out var hEl) ? (hEl.GetString() ?? target) : target;

                        using (var rSeq = await SendQbitPostWithAuthRetryAsync(
                            qbBase,
                            "/api/v2/torrents/toggleSequentialDownload",
                            () => new FormUrlEncodedContent(new Dictionary<string, string> { ["hashes"] = realHash })))
                        { }

                        using (var rFl = await SendQbitPostWithAuthRetryAsync(
                            qbBase,
                            "/api/v2/torrents/toggleFirstLastPiecePrio",
                            () => new FormUrlEncodedContent(new Dictionary<string, string> { ["hashes"] = realHash })))
                        { }

                        bool sequential = true;
                        bool firstLastPrio = true;
                        string savePath = preEl.TryGetProperty("save_path", out var spPre) ? (spPre.GetString() ?? "") : "";
                        double overallProg = preEl.TryGetProperty("progress", out var prPre) && prPre.ValueKind == JsonValueKind.Number ? prPre.GetDouble() : 0.0;

                        using (var infoPost = await SendQbitGetWithAuthRetryAsync(qbBase, $"/api/v2/torrents/info?hashes={Uri.EscapeDataString(realHash)}"))
                        {
                            if (infoPost.IsSuccessStatusCode)
                            {
                                using var postDoc = JsonDocument.Parse(await infoPost.Content.ReadAsStringAsync());
                                if (postDoc.RootElement.ValueKind == JsonValueKind.Array && postDoc.RootElement.GetArrayLength() > 0)
                                {
                                    var postEl = postDoc.RootElement[0];
                                    if (postEl.TryGetProperty("seq_dl", out var sqEl) && sqEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                                        sequential = sqEl.GetBoolean();
                                    if (postEl.TryGetProperty("f_l_piece_prio", out var flEl) && flEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                                        firstLastPrio = flEl.GetBoolean();
                                    if (postEl.TryGetProperty("save_path", out var spEl) && !string.IsNullOrWhiteSpace(spEl.GetString()))
                                        savePath = spEl.GetString()!;
                                    if (postEl.TryGetProperty("progress", out var prEl) && prEl.ValueKind == JsonValueKind.Number)
                                        overallProg = prEl.GetDouble();
                                }
                            }
                        }

                        string bestVideoPath = "";
                        long bestVideoSize = -1;
                        double bestVideoProgress = overallProg;

                        using (var filesResp = await SendQbitGetWithAuthRetryAsync(qbBase, $"/api/v2/torrents/files?hash={Uri.EscapeDataString(realHash)}"))
                        {
                            if (filesResp.IsSuccessStatusCode)
                            {
                                using var filesDoc = JsonDocument.Parse(await filesResp.Content.ReadAsStringAsync());
                                if (filesDoc.RootElement.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (var fEl in filesDoc.RootElement.EnumerateArray())
                                    {
                                        string relName = fEl.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                                        if (!IsSequentialVideoFile(relName)) continue;
                                        long sz = fEl.TryGetProperty("size", out var szEl) && szEl.ValueKind == JsonValueKind.Number ? szEl.GetInt64() : 0;
                                        double fp = fEl.TryGetProperty("progress", out var fpEl) && fpEl.ValueKind == JsonValueKind.Number ? fpEl.GetDouble() : overallProg;
                                        if (sz > bestVideoSize)
                                        {
                                            bestVideoSize = sz;
                                            bestVideoProgress = fp;
                                            string normRel = relName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                                            bestVideoPath = !string.IsNullOrWhiteSpace(savePath)
                                                ? Path.GetFullPath(Path.Combine(savePath, normRel))
                                                : normRel;
                                        }
                                    }
                                }
                            }
                        }

                        double pct = Math.Round(Math.Clamp(bestVideoProgress * 100.0, 0.0, 100.0), 1);
                        bool playableNow = bestVideoProgress >= 0.05;
                        return new
                        {
                            ok = true,
                            engine = "qbittorrent",
                            hash = realHash,
                            sequential,
                            firstLastPiecePrio = firstLastPrio,
                            playableNow,
                            progress = Math.Round(bestVideoProgress, 4),
                            progressPct = pct,
                            videoPath = bestVideoPath,
                            message = sequential
                                ? (playableNow
                                    ? $"Sequential Cinema Mode ON ({pct:0.0}% buffered) — ready for instant Watch-While-Downloading playback!"
                                    : $"Sequential Cinema Mode + First/Last Piece Priority ON ({pct:0.0}% buffered — playable at 5.0%).")
                                : "Sequential download mode toggled OFF."
                        };
                    }
                }
            }
            catch { }
        }

        // Built-in MonoTorrent Watch-While-Downloading fallback
        var mtJob = TryFindMonoTorrentJob(target);
        if (mtJob?.TorrentMgr != null)
        {
            var mgr = mtJob.TorrentMgr;
            string hash = target;
            try { hash = mgr.InfoHashes.V1OrV2.ToHex().ToLowerInvariant(); } catch { }

            string videoPath = "";
            double progress = Math.Clamp(mgr.Progress / 100.0, 0.0, 1.0);
            if (mgr.HasMetadata && mgr.Files.Count > 0)
            {
                var largestVideo = mgr.Files
                    .Where(f => IsSequentialVideoFile(f.Path))
                    .OrderByDescending(f => f.Length)
                    .FirstOrDefault();

                if (largestVideo != null)
                {
                    if (largestVideo.Priority != Priority.DoNotDownload && largestVideo.Priority != Priority.Highest)
                    {
                        try { await mgr.SetFilePriorityAsync(largestVideo, Priority.Highest); } catch { }
                    }
                    videoPath = largestVideo.FullPath;
                    progress = Math.Clamp(largestVideo.BitField.PercentComplete / 100.0, 0.0, 1.0);
                }
            }

            double progressPct = Math.Round(progress * 100.0, 1);
            bool playableNow = progress >= 0.05;
            return new
            {
                ok = true,
                engine = "monotorrent",
                id = mtJob.Id,
                hash,
                sequential = true,
                firstLastPiecePrio = true,
                playableNow,
                progress = Math.Round(progress, 4),
                progressPct,
                videoPath,
                message = playableNow
                    ? $"MonoTorrent Sequential Cinema Mode active ({progressPct:0.0}% ready) — playable now!"
                    : $"MonoTorrent Sequential Cinema Mode active ({progressPct:0.0}% buffered — playable at 5.0%)."
            };
        }

        return new { ok = false, hash = target, message = "Torrent not found in active qBittorrent WebUI or built-in MonoTorrent queue." };
    }

    /// <summary>
    /// Per-file / episode picker reader for qBittorrent WebAPI v2 (/api/v2/torrents/files) with built-in MonoTorrent fallback.
    /// </summary>
    public async Task<object> GetTorrentFilesAsync(string idOrHash)
    {
        string target = NormalizeTorrentIdOrHash(idOrHash);
        if (string.IsNullOrWhiteSpace(target))
            return new { ok = false, files = Array.Empty<object>(), message = "Torrent hash or job ID is required." };

        bool preferMonoFirst = target.StartsWith("hy_", StringComparison.OrdinalIgnoreCase);
        if (!preferMonoFirst)
        {
            string qbBase = PrepareEffectiveQbitBaseUrl();
            try
            {
                using var resp = await SendQbitGetWithAuthRetryAsync(qbBase, $"/api/v2/torrents/files?hash={Uri.EscapeDataString(target)}");
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        var files = new List<object>();
                        int seqIdx = 0;
                        foreach (var fEl in doc.RootElement.EnumerateArray())
                        {
                            int idx = fEl.TryGetProperty("index", out var ixEl) && ixEl.ValueKind == JsonValueKind.Number ? ixEl.GetInt32() : seqIdx;
                            string name = fEl.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : $"file_{idx}";
                            long sizeBytes = fEl.TryGetProperty("size", out var szEl) && szEl.ValueKind == JsonValueKind.Number ? szEl.GetInt64() : 0;
                            double prog = fEl.TryGetProperty("progress", out var prEl) && prEl.ValueKind == JsonValueKind.Number ? prEl.GetDouble() : 0.0;
                            int prio = fEl.TryGetProperty("priority", out var pyEl) && pyEl.ValueKind == JsonValueKind.Number ? pyEl.GetInt32() : 1;
                            files.Add(new
                            {
                                index = idx,
                                name,
                                sizeBytes,
                                progress = Math.Round(prog, 4),
                                progressPct = Math.Round(prog * 100.0, 1),
                                priority = prio,
                                isVideo = IsSequentialVideoFile(name)
                            });
                            seqIdx++;
                        }
                        return new { ok = true, engine = "qbittorrent", hash = target, count = files.Count, files };
                    }
                }
            }
            catch { }
        }

        var mtJob = TryFindMonoTorrentJob(target);
        if (mtJob?.TorrentMgr != null)
        {
            var mgr = mtJob.TorrentMgr;
            string hash = target;
            try { hash = mgr.InfoHashes.V1OrV2.ToHex().ToLowerInvariant(); } catch { }

            if (!mgr.HasMetadata)
                return new { ok = false, engine = "monotorrent", hash, waitingForMetadata = true, files = Array.Empty<object>(), message = "Torrent metadata is still resolving from peers." };

            var files = mgr.Files.Select((f, idx) =>
            {
                double pct = Math.Clamp(f.BitField.PercentComplete, 0.0, 100.0);
                return (object)new
                {
                    index = idx,
                    name = f.Path,
                    sizeBytes = f.Length,
                    progress = Math.Round(pct / 100.0, 4),
                    progressPct = Math.Round(pct, 1),
                    priority = MapMonoTorrentPriorityToQbit(f.Priority),
                    isVideo = IsSequentialVideoFile(f.Path)
                };
            }).ToList();

            return new { ok = true, engine = "monotorrent", id = mtJob.Id, hash, count = files.Count, files };
        }

        return new { ok = false, hash = target, files = Array.Empty<object>(), message = "Torrent not found in qBittorrent WebUI or built-in MonoTorrent." };
    }

    /// <summary>
    /// Updates per-file download priority (0=DoNotDownload, 1=Normal, 6=High, 7=Maximal) in qBittorrent or MonoTorrent.
    /// </summary>
    public async Task<object> SetTorrentFilePriorityAsync(string idOrHash, int[] fileIndices, int priority)
    {
        string target = NormalizeTorrentIdOrHash(idOrHash);
        if (string.IsNullOrWhiteSpace(target))
            return new { ok = false, message = "Torrent hash or job ID is required." };
        if (fileIndices == null || fileIndices.Length == 0)
            return new { ok = false, message = "At least one file index is required." };

        var distinctIndices = fileIndices.Where(i => i >= 0).Distinct().OrderBy(i => i).ToArray();
        if (distinctIndices.Length == 0)
            return new { ok = false, message = "No valid non-negative file indices provided." };

        int normPrio = NormalizeQbitFilePriority(priority);
        bool preferMonoFirst = target.StartsWith("hy_", StringComparison.OrdinalIgnoreCase);

        if (!preferMonoFirst)
        {
            string qbBase = PrepareEffectiveQbitBaseUrl();
            try
            {
                string pipeIds = string.Join("|", distinctIndices);
                using var resp = await SendQbitPostWithAuthRetryAsync(
                    qbBase,
                    "/api/v2/torrents/filePrio",
                    () => new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["hash"] = target,
                        ["id"] = pipeIds,
                        ["priority"] = normPrio.ToString(CultureInfo.InvariantCulture)
                    }));

                if (resp.IsSuccessStatusCode)
                {
                    return new
                    {
                        ok = true,
                        engine = "qbittorrent",
                        hash = target,
                        updatedCount = distinctIndices.Length,
                        priority = normPrio,
                        message = $"Updated priority ({normPrio}) for {distinctIndices.Length} file(s) in qBittorrent."
                    };
                }
            }
            catch { }
        }

        var mtJob = TryFindMonoTorrentJob(target);
        if (mtJob?.TorrentMgr != null)
        {
            var mgr = mtJob.TorrentMgr;
            if (!mgr.HasMetadata)
                return new { ok = false, engine = "monotorrent", message = "Wait for torrent metadata before changing file priorities." };

            Priority monoPrio = MapQbitPriorityToMonoTorrent(normPrio);
            int updated = 0;
            foreach (int idx in distinctIndices)
            {
                if (idx < 0 || idx >= mgr.Files.Count) continue;
                await mgr.SetFilePriorityAsync(mgr.Files[idx], monoPrio);
                updated++;
            }
            mtJob.TotalBytes = mgr.Files.Where(f => f.Priority != Priority.DoNotDownload).Sum(f => f.Length);

            string hash = target;
            try { hash = mgr.InfoHashes.V1OrV2.ToHex().ToLowerInvariant(); } catch { }
            return new
            {
                ok = updated > 0,
                engine = "monotorrent",
                id = mtJob.Id,
                hash,
                updatedCount = updated,
                priority = normPrio,
                message = updated > 0
                    ? $"Updated priority ({monoPrio}) for {updated} file(s) in built-in MonoTorrent."
                    : "Requested file indices were out of range."
            };
        }

        return new { ok = false, hash = target, message = "Could not apply file priority — torrent not found in qBittorrent or MonoTorrent." };
    }

    private async Task<(bool Reachable, long DlLimit, long UlLimit)> QueryQbitCurrentSpeedLimitsAsync(string qbBase)
    {
        try
        {
            using var resp = await SendQbitGetWithAuthRetryAsync(qbBase, "/api/v2/transfer/info");
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var r = doc.RootElement;
                long dl = r.TryGetProperty("dl_rate_limit", out var dEl) && dEl.ValueKind == JsonValueKind.Number ? Math.Max(0, dEl.GetInt64()) : 0;
                long ul = r.TryGetProperty("up_rate_limit", out var uEl) && uEl.ValueKind == JsonValueKind.Number ? Math.Max(0, uEl.GetInt64()) : 0;
                return (true, dl, ul);
            }
        }
        catch { }
        return (false, 0, 0);
    }

    private async Task<(bool Ok, int HttpCode, string Error)> ApplyQbitSpeedLimitsRawAsync(long downloadLimitBytes, long uploadLimitBytes)
    {
        long dl = Math.Max(0, downloadLimitBytes);
        long ul = Math.Max(0, uploadLimitBytes);
        string qbBase = PrepareEffectiveQbitBaseUrl();
        try
        {
            using var dlResp = await SendQbitPostWithAuthRetryAsync(
                qbBase,
                "/api/v2/transfer/setDownloadLimit",
                () => new FormUrlEncodedContent(new Dictionary<string, string> { ["limit"] = dl.ToString(CultureInfo.InvariantCulture) }));
            using var ulResp = await SendQbitPostWithAuthRetryAsync(
                qbBase,
                "/api/v2/transfer/setUploadLimit",
                () => new FormUrlEncodedContent(new Dictionary<string, string> { ["limit"] = ul.ToString(CultureInfo.InvariantCulture) }));

            bool ok = dlResp.IsSuccessStatusCode && ulResp.IsSuccessStatusCode;
            return (ok, (int)(!dlResp.IsSuccessStatusCode ? dlResp.StatusCode : ulResp.StatusCode), "");
        }
        catch (Exception ex)
        {
            return (false, 0, ex.Message);
        }
    }

    /// <summary>
    /// Sets global torrent download &amp; upload speed limits in bytes/sec (0 = unlimited) via qBittorrent WebAPI v2.
    /// </summary>
    public async Task<object> SetGlobalTorrentSpeedLimitsAsync(long downloadLimitBytes, long uploadLimitBytes)
    {
        long dl = Math.Max(0, downloadLimitBytes);
        long ul = Math.Max(0, uploadLimitBytes);

        lock (_pingGuardLock)
        {
            if (!_pingGuardThrottlingNow)
            {
                _preGameDownloadLimitBytes = dl;
                _preGameUploadLimitBytes = ul;
                _pingGuardCfg.BaselineDownloadLimitBytes = dl;
                _pingGuardCfg.BaselineUploadLimitBytes = ul;
                SavePingGuardConfigLocked();
            }
        }

        var (ok, code, err) = await ApplyQbitSpeedLimitsRawAsync(dl, ul);
        string dlLabel = dl <= 0 ? "Unlimited" : $"{dl / (1024.0 * 1024.0):0.00} MB/s";
        string ulLabel = ul <= 0 ? "Unlimited" : $"{ul / 1024.0:0.0} KB/s";

        return new
        {
            ok,
            downloadLimitBytes = dl,
            uploadLimitBytes = ul,
            pingGuard = GetPingGuardStatusSnapshot(),
            message = ok
                ? $"Applied qBittorrent speed limits: Down {dlLabel} • Up {ulLabel}."
                : (string.IsNullOrEmpty(err)
                    ? $"qBittorrent WebUI returned HTTP {code} (saved baseline limits locally)."
                    : $"qBittorrent WebUI not currently reachable (saved baseline Down {dlLabel} / Up {ulLabel}).")
        };
    }

    /// <summary>
    /// Automatic Online Game-Ping Bandwidth Guard: caps torrent bandwidth (default 2 MB/s down, 256 KB/s up)
    /// while a 3D game is active and restores the user's previous limit (or 0 = unlimited) on game exit.
    /// </summary>
    public async Task<object> NotifyGameActivityForBandwidthGuardAsync(bool isGameActive, string? activeExe)
    {
        bool guardEnabled;
        bool alreadyThrottling;
        long guardDl, guardUl, restoreDl, restoreUl;

        lock (_pingGuardLock)
        {
            guardEnabled = _pingGuardCfg.AutoGamePingGuardEnabled;
            alreadyThrottling = _pingGuardThrottlingNow;
            guardDl = _pingGuardCfg.GameDownloadLimitBytes;
            guardUl = _pingGuardCfg.GameUploadLimitBytes;
            restoreDl = _preGameDownloadLimitBytes;
            restoreUl = _preGameUploadLimitBytes;
        }

        if (isGameActive)
        {
            if (!guardEnabled)
            {
                return new
                {
                    ok = true,
                    throttled = false,
                    autoGamePingGuardEnabled = false,
                    pingGuard = GetPingGuardStatusSnapshot(),
                    message = "Online Game-Ping Bandwidth Guard is disabled."
                };
            }

            if (!alreadyThrottling)
            {
                string qbBase = PrepareEffectiveQbitBaseUrl();
                var liveLimits = await QueryQbitCurrentSpeedLimitsAsync(qbBase);
                lock (_pingGuardLock)
                {
                    if (liveLimits.Reachable && !(liveLimits.DlLimit == guardDl && liveLimits.UlLimit == guardUl))
                    {
                        _preGameDownloadLimitBytes = liveLimits.DlLimit;
                        _preGameUploadLimitBytes = liveLimits.UlLimit;
                        _pingGuardCfg.BaselineDownloadLimitBytes = liveLimits.DlLimit;
                        _pingGuardCfg.BaselineUploadLimitBytes = liveLimits.UlLimit;
                        SavePingGuardConfigLocked();
                    }
                    else
                    {
                        _preGameDownloadLimitBytes = _pingGuardCfg.BaselineDownloadLimitBytes;
                        _preGameUploadLimitBytes = _pingGuardCfg.BaselineUploadLimitBytes;
                    }
                    _pingGuardThrottlingNow = true;
                    _activeGuardedGameExe = activeExe ?? "";
                }
            }
            else
            {
                lock (_pingGuardLock)
                {
                    if (!string.IsNullOrWhiteSpace(activeExe))
                        _activeGuardedGameExe = activeExe;
                }
            }

            var applied = await ApplyQbitSpeedLimitsRawAsync(guardDl, guardUl);
            if (applied.Ok)
                _runner.Log("Game Ping Guard", $"Active 3D game '{activeExe ?? "Game"}' -> capped qBittorrent to {guardDl / (1024.0 * 1024.0):0.0} MB/s down / {guardUl / 1024.0:0.0} KB/s up.");

            return new
            {
                ok = true,
                qbitApplied = applied.Ok,
                throttled = true,
                activeExe = activeExe ?? "",
                downloadLimitBytes = guardDl,
                uploadLimitBytes = guardUl,
                pingGuard = GetPingGuardStatusSnapshot(),
                message = $"Game-Ping Bandwidth Guard ENGAGED for '{(string.IsNullOrWhiteSpace(activeExe) ? "Active Game" : activeExe)}' ({guardDl / (1024.0 * 1024.0):0.0} MB/s down, {guardUl / 1024.0:0.0} KB/s up)."
            };
        }

        // Game exited -> restore previous limits if we were throttling
        if (alreadyThrottling)
        {
            lock (_pingGuardLock)
            {
                restoreDl = _preGameDownloadLimitBytes;
                restoreUl = _preGameUploadLimitBytes;
                _pingGuardThrottlingNow = false;
                _activeGuardedGameExe = "";
            }
            var restored = await ApplyQbitSpeedLimitsRawAsync(restoreDl, restoreUl);
            if (restored.Ok)
                _runner.Log("Game Ping Guard", $"Game exited -> restored qBittorrent limits (Down={(restoreDl == 0 ? "Unlimited" : $"{restoreDl / (1024.0 * 1024.0):0.00} MB/s")}, Up={(restoreUl == 0 ? "Unlimited" : $"{restoreUl / 1024.0:0.0} KB/s")}).");

            return new
            {
                ok = true,
                qbitApplied = restored.Ok,
                throttled = false,
                restoredDownloadLimitBytes = restoreDl,
                restoredUploadLimitBytes = restoreUl,
                pingGuard = GetPingGuardStatusSnapshot(),
                message = "Game exited — restored full torrent speed limits."
            };
        }

        return new
        {
            ok = true,
            throttled = false,
            pingGuard = GetPingGuardStatusSnapshot(),
            message = "No active Game-Ping throttle needed restoration."
        };
    }

    public async Task<object> ConfigureGamePingGuardAsync(
        bool? enabled = null,
        long? gameDownloadLimitBytes = null,
        long? gameUploadLimitBytes = null,
        bool? isGameActive = null,
        string? activeExe = null)
    {
        bool becameDisabledWhileThrottling = false;
        lock (_pingGuardLock)
        {
            if (enabled.HasValue)
            {
                if (!enabled.Value && _pingGuardThrottlingNow)
                    becameDisabledWhileThrottling = true;
                _pingGuardCfg.AutoGamePingGuardEnabled = enabled.Value;
            }
            if (gameDownloadLimitBytes is >= 0)
                _pingGuardCfg.GameDownloadLimitBytes = gameDownloadLimitBytes.Value;
            if (gameUploadLimitBytes is >= 0)
                _pingGuardCfg.GameUploadLimitBytes = gameUploadLimitBytes.Value;
            SavePingGuardConfigLocked();
        }

        if (becameDisabledWhileThrottling)
            return await NotifyGameActivityForBandwidthGuardAsync(false, null);

        if (isGameActive.HasValue)
            return await NotifyGameActivityForBandwidthGuardAsync(isGameActive.Value, activeExe);

        bool nowEnabled = AutoGamePingGuardEnabled;
        return new
        {
            ok = true,
            autoGamePingGuardEnabled = nowEnabled,
            pingGuard = GetPingGuardStatusSnapshot(),
            message = nowEnabled
                ? "Automatic Online Game-Ping Bandwidth Guard ENABLED."
                : "Automatic Online Game-Ping Bandwidth Guard DISABLED."
        };
    }

    /// <summary>
    /// Registers or updates live 0..100% progress for external background tools (7-Zip -bsp1, FFmpeg -progress pipe:1, 4K yt-dlp).
    /// </summary>
    public TransientToolProgressJob UpsertTransientToolProgressJob(
        string jobId,
        string title,
        double progressPct,
        string tool = "external",
        string? detail = null,
        string? outputPath = null,
        string? speedLabel = null)
    {
        string cleanId = string.IsNullOrWhiteSpace(jobId) ? ("tool_" + Guid.NewGuid().ToString("N")[..10]) : jobId.Trim();
        double clampedPct = Math.Round(Math.Clamp(progressPct, 0.0, 100.0), 1);
        var now = DateTime.UtcNow;

        var job = _transientToolJobs.AddOrUpdate(
            cleanId,
            _ => new TransientToolProgressJob
            {
                Id = cleanId,
                Tool = string.IsNullOrWhiteSpace(tool) ? "external" : tool.Trim(),
                Title = string.IsNullOrWhiteSpace(title) ? cleanId : title.Trim(),
                Status = "running",
                ProgressPct = clampedPct,
                Detail = detail ?? "",
                OutputPath = outputPath ?? "",
                SpeedLabel = speedLabel ?? "",
                StartedUtc = now,
                UpdatedUtc = now
            },
            (_, existing) =>
            {
                if (!string.IsNullOrWhiteSpace(tool)) existing.Tool = tool.Trim();
                if (!string.IsNullOrWhiteSpace(title)) existing.Title = title.Trim();
                existing.Status = "running";
                existing.ProgressPct = clampedPct;
                if (detail != null) existing.Detail = detail;
                if (outputPath != null) existing.OutputPath = outputPath;
                if (speedLabel != null) existing.SpeedLabel = speedLabel;
                existing.UpdatedUtc = now;
                existing.FinishedUtc = null;
                return existing;
            });

        PruneOldTransientToolJobs();
        return job;
    }

    /// <summary>
    /// Marks a transient external tool job (7-Zip, FFmpeg, yt-dlp) as completed or failed in the unified snapshot.
    /// </summary>
    public TransientToolProgressJob? CompleteTransientToolProgressJob(
        string jobId,
        bool ok = true,
        string? detail = null,
        string? outputPath = null)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return null;
        string cleanId = jobId.Trim();
        var now = DateTime.UtcNow;

        if (_transientToolJobs.TryGetValue(cleanId, out var existing))
        {
            existing.Status = ok ? "completed" : "failed";
            if (ok) existing.ProgressPct = 100.0;
            if (detail != null) existing.Detail = detail;
            if (!string.IsNullOrWhiteSpace(outputPath)) existing.OutputPath = outputPath;
            existing.SpeedLabel = "";
            existing.UpdatedUtc = now;
            existing.FinishedUtc = now;
            PruneOldTransientToolJobs();
            return existing;
        }

        var created = new TransientToolProgressJob
        {
            Id = cleanId,
            Title = cleanId,
            Status = ok ? "completed" : "failed",
            ProgressPct = ok ? 100.0 : 0.0,
            Detail = detail ?? "",
            OutputPath = outputPath ?? "",
            StartedUtc = now,
            UpdatedUtc = now,
            FinishedUtc = now
        };
        _transientToolJobs[cleanId] = created;
        PruneOldTransientToolJobs();
        return created;
    }

    private void PruneOldTransientToolJobs()
    {
        if (_transientToolJobs.Count <= 48) return;
        var cutoff = DateTime.UtcNow.AddMinutes(-20);
        foreach (var kv in _transientToolJobs)
        {
            if (kv.Value.Status != "running" && (kv.Value.FinishedUtc ?? kv.Value.UpdatedUtc) < cutoff)
                _transientToolJobs.TryRemove(kv.Key, out _);
        }
    }

    public List<TransientToolProgressJob> GetTransientToolProgressJobsSnapshot() =>
        _transientToolJobs.Values
            .OrderByDescending(j => j.Status == "running")
            .ThenByDescending(j => j.UpdatedUtc)
            .Take(40)
            .ToList();

    public object GetUnifiedDownloadsSnapshot()
    {
        var directItems = _items.Values
            .OrderByDescending(i => i.State == "downloading")
            .ThenByDescending(i => i.State == "queued")
            .ThenByDescending(i => i.Priority)
            .ThenByDescending(i => i.StartedUtc)
            .ToList();
        var transientJobs = GetTransientToolProgressJobsSnapshot();
        var hydraJobs = _hydraParity?.GetManagedJobsForUnifiedQueue() ?? new List<object>();

        return new
        {
            ok = true,
            downloadsDir = PcProfileManager.Current.DownloadsDir,
            activeDirectCount = directItems.Count(d => d.State == "downloading"),
            activeTransientToolCount = transientJobs.Count(t => t.Status == "running"),
            pingGuard = GetPingGuardStatusSnapshot(),
            transientToolJobs = transientJobs,
            directDownloads = directItems,
            hydraJobs
        };
    }
}
