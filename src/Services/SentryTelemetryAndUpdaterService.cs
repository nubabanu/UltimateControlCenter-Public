using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

#region Sentry Telemetry & Self-Updater Config Models

public sealed class SentryTelemetryConfig
{
    public bool Enabled { get; set; } = false; // STRICTLY OFF by default — explicit opt-in!
    public string Dsn { get; set; } = "";      // e.g. https://<key>@oXXXX.ingest.sentry.io/<projectId>
    public bool HoneybadgerEnabled { get; set; } = false; // Optional Honeybadger check-in & fault monitor (strictly opt-in!)
    public string HoneybadgerApiKey { get; set; } = "";
    public string HoneybadgerCheckInUrl { get; set; } = ""; // e.g. https://api.honeybadger.io/v1/check_in/<id>
    public bool IncludeCrashFaults { get; set; } = true;
    public bool IncludeAiSpans { get; set; } = true;
    public bool ScrubPii { get; set; } = true;
    public string Environment { get; set; } = "production";
    public bool LocalTraceLogEnabled { get; set; } = true; // Always-available 100% offline fallback
}

public sealed record LocalTelemetrySpan(
    string Id,
    string TimestampUtc,
    string Category,    // crash_fault | ai_span | updater | custom
    string Operation,
    string ProviderOrSubsystem,
    long DurationMs,
    bool Ok,
    string Message,
    bool SentToSentry
);

public sealed class SelfUpdaterConfig
{
    public bool Enabled { get; set; } = true;
    public bool AutoCheckOnStartup { get; set; } = true;
    public string Mode { get; set; } = "notify"; // notify | manual | auto
    public string SourceMode { get; set; } = "github_releases"; // cloudflare_portal | github_releases | local_folder
    public string PortalReleaseUrl { get; set; } = "https://ucc.zuhal.dev/api/release/latest";
    public string SecondaryPortalReleaseUrl { get; set; } = "https://ucc.zuhalkaradavut.me/api/release/latest";
    public string GitHubRepo { get; set; } = "nubabanu/UltimateControlCenter-Public";
    public string GitHubToken { get; set; } = ""; // Optional PAT for private repo direct checks
    public string LocalDropFolder { get; set; } = ""; // 100% offline LAN / USB folder fallback
    public bool AutoFallbackSources { get; set; } = true;
    public bool VerifySha256 { get; set; } = true;
}

public sealed class UpdateCheckResult
{
    public bool Ok { get; set; }
    public string CurrentVersion { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public bool UpdateAvailable { get; set; }
    public bool DirectDownloadAvailable { get; set; } = true;
    public string SourceUsed { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public string LocalZipPath { get; set; } = "";
    public string ExpectedSha256 { get; set; } = "";
    public string OfferId => ReviewedFiles.Digest(new { CurrentVersion, LatestVersion, SourceUsed, LocalZipPath, DownloadUrl, ExpectedSha256, PublishedAt });
    public string ReleaseNotes { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public bool UsedFallbackSource { get; set; }
    public string Message { get; set; } = "";
}

#endregion

/// <summary>
/// v10.14 Opt-In Privacy-Scrubbed Sentry Crash &amp; AI-Span Telemetry (with 100% local offline JSONL trace fallback)
/// AND In-App Silent Self-Updater with 3-tier failover (Cloudflare Friend Portal -> GitHub Releases -> Local/LAN Folder).
/// </summary>
public sealed class SentryTelemetryAndUpdaterService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient SharedHttp = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(25) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.UserAgent);
        return c;
    }

    private readonly ProcessRunner _runner;
    private readonly string _sentryCfgPath;
    private readonly string _updaterCfgPath;
    private readonly string _localTracePath;
    private readonly Lock _lock = new();
    private SentryTelemetryConfig _sentryCfg;
    private SelfUpdaterConfig _updaterCfg;
    private readonly ConcurrentQueue<LocalTelemetrySpan> _recentSpans = new();
    private long _sentrySentCount;
    private long _sentryFailCount;
    private string _lastSentryStatus = "Opt-in disabled (local offline trace log active)";
    private volatile UpdateCheckResult? _lastUpdateCheck;
    private long _checkGeneration;
    private readonly SemaphoreSlim _stageGate = new(1, 1);
    private sealed record Transfer(string Phase, long Received = 0, long? Total = null, string? Message = null);
    private volatile Transfer _transfer = new("idle");
    private Process? _installer;

    internal static bool UpdateOverlapsSettings(string appDir, string root)
    {
        string app = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDir));
        string settings = Path.GetFullPath(Path.Combine(root, "ControlCenter"));
        return settings.Equals(app, StringComparison.OrdinalIgnoreCase)
            || settings.StartsWith(app + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || Path.GetPathRoot(app) == app;
    }

    private const string SharedFolderMessage = "Settings and app files share a folder. Extract the update to a separate app folder to keep your data.";

    private void EndTransfer(bool restarting)
    {
        var installer = Interlocked.Exchange(ref _installer, null);
        if (!restarting || installer == null)
        {
            installer?.Dispose();
            _stageGate.Release();
            return;
        }
        // On success this process exits first. A helper that exits while UCC is
        // still running cancelled the swap, so let the user retry from this session.
        _ = ObserveInstallerAsync(installer);
    }

    private async Task ObserveInstallerAsync(Process installer)
    {
        try { await installer.WaitForExitAsync(); }
        catch (InvalidOperationException) { }
        finally
        {
            installer.Dispose();
            _transfer = new("failed", Message: "The installer stopped before UCC closed. Save your work and try again.");
            _stageGate.Release();
        }
    }

    public object GetTransfer() => new { ok = true, transfer = _transfer, lastCheck = _lastUpdateCheck };

    internal static void MigrateReleaseSource(SelfUpdaterConfig cfg)
    {
        // Preserve custom sources and LAN installations. Only migrate the old project default.
        if (string.Equals(cfg.GitHubRepo, "nubabanu/" + "UltimateControlCenter", StringComparison.OrdinalIgnoreCase))
        {
            cfg.GitHubRepo = "nubabanu/UltimateControlCenter-Public";
            cfg.GitHubToken = "";
            if (cfg.SourceMode == "cloudflare_portal" &&
                string.Equals(cfg.PortalReleaseUrl, new SelfUpdaterConfig().PortalReleaseUrl, StringComparison.OrdinalIgnoreCase))
                cfg.SourceMode = "github_releases";
        }
    }

    private Func<(string PrimaryRelay, string SecondaryRelay, string RoomId, string RoomToken)>? _relayCredsResolver;

    public void AttachCloudParty(CloudPartyAndSyncService cloudParty)
    {
        _relayCredsResolver = () => cloudParty.GetRelayCredentials();
    }

    public SentryTelemetryAndUpdaterService(ProcessRunner runner)
    {
        _runner = runner;
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(ccDir);
        _sentryCfgPath = Path.Combine(ccDir, "sentry-telemetry-config.json");
        _updaterCfgPath = Path.Combine(ccDir, "self-updater-config.json");
        _localTracePath = Path.Combine(ccDir, "telemetry-spans.jsonl");
        _sentryCfg = LoadJsonOrDefault(_sentryCfgPath, new SentryTelemetryConfig());
        _updaterCfg = LoadJsonOrDefault(_updaterCfgPath, new SelfUpdaterConfig());
        if (string.IsNullOrWhiteSpace(_updaterCfg.PortalReleaseUrl) ||
            _updaterCfg.PortalReleaseUrl.Equals("https://ucc-party-relay.sicimzuhal.workers.dev/api/release/latest", StringComparison.OrdinalIgnoreCase))
            _updaterCfg.PortalReleaseUrl = "https://ucc.zuhal.dev/api/release/latest";
        if (string.IsNullOrWhiteSpace(_updaterCfg.SecondaryPortalReleaseUrl))
            _updaterCfg.SecondaryPortalReleaseUrl = "https://ucc.zuhalkaradavut.me/api/release/latest";
        MigrateReleaseSource(_updaterCfg);
        LoadRecentLocalSpans();
    }

    private static T LoadJsonOrDefault<T>(string path, T fallback) where T : class
    {
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOpts);
                if (loaded != null) return loaded;
            }
        }
        catch { }
        return fallback;
    }

    private static void SaveJsonAtomic<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private void LoadRecentLocalSpans()
    {
        try
        {
            if (!File.Exists(_localTracePath)) return;
            foreach (var line in File.ReadLines(_localTracePath).TakeLast(80))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var sp = JsonSerializer.Deserialize<LocalTelemetrySpan>(line, JsonOpts);
                if (sp != null) _recentSpans.Enqueue(sp);
            }
        }
        catch { }
    }

    public static string GetCurrentAppVersion() => AppVersionInfo.Version;

    public bool ShouldAutoCheckOnStartup()
    {
        lock (_lock) return _updaterCfg.Enabled && _updaterCfg.AutoCheckOnStartup && !_updaterCfg.Mode.Equals("manual", StringComparison.OrdinalIgnoreCase);
    }

    public string GetUpdaterMode()
    {
        lock (_lock) return _updaterCfg.Mode ?? "notify";
    }

    // =========================================================================
    // 1. OPT-IN SENTRY TELEMETRY + PII SCRUBBER + LOCAL OFFLINE JSONL FALLBACK
    // =========================================================================
    public static string ScrubPiiText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw;
        // Strip Windows user profile paths (<Drive>:\Users\<name>\...)
        s = Regex.Replace(s, @"(?i)[A-Z]:\\Users\\[^\\\s""']+", @"<SYSTEM_DRIVE>\Users\<REDACTED>");
        s = Regex.Replace(s, @"(?i)/Users/[^/\s""']+", "/Users/<REDACTED>");
        // Strip current username & machine name if >= 4 chars
        string user = Environment.UserName ?? "";
        if (user.Length >= 4) s = Regex.Replace(s, Regex.Escape(user), "<USER>", RegexOptions.IgnoreCase);
        string mach = Environment.MachineName ?? "";
        if (mach.Length >= 4) s = Regex.Replace(s, Regex.Escape(mach), "<HOST>", RegexOptions.IgnoreCase);
        // Strip Bearer tokens, API keys, PATs, passwords
        s = Regex.Replace(s, @"(?i)(Bearer\s+)[A-Za-z0-9._\-]{10,}", "$1<REDACTED>");
        s = Regex.Replace(s, @"\b(sk-[A-Za-z0-9\-_]{16,}|ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AIza[0-9A-Za-z\-_]{25,}|xai-[A-Za-z0-9\-_]{16,}|hf_[A-Za-z0-9]{16,})\b", "<REDACTED_KEY>");
        // Strip private & Tailscale IPs + MAC addresses
        s = Regex.Replace(s, @"\b(?:10\.\d{1,3}\.\d{1,3}\.\d{1,3}|192\.168\.\d{1,3}\.\d{1,3}|100\.(?:6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.\d{1,3}\.\d{1,3})\b", "<LAN_IP>");
        s = Regex.Replace(s, @"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", "<MAC>");
        return s;
    }

    public static (bool ok, string envelopeUrl, string publicKey, string projectId, string err) ParseSentryDsn(string? dsn)
    {
        if (string.IsNullOrWhiteSpace(dsn)) return (false, "", "", "", "DSN is empty.");
        if (!Uri.TryCreate(dsn.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return (false, "", "", "", "Sentry DSN must be a valid https:// URL.");
        string key = (uri.UserInfo ?? "").Split(':')[0].Trim();
        string proj = uri.AbsolutePath.Trim('/').Split('/').LastOrDefault() ?? "";
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(proj) || !Regex.IsMatch(proj, @"^\d+$"))
            return (false, "", "", "", "Sentry DSN must match https://<publicKey>@<host>/<numericProjectId>.");
        string envUrl = $"https://{uri.Host}/api/{proj}/envelope/";
        return (true, envUrl, key, proj, "");
    }

    private static string ResolveEffectiveDsn(SentryTelemetryConfig cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.Dsn)) return cfg.Dsn.Trim();
        return Wave5CloudPerksAndEcosystemService.TryGetHydratedVaultSecret("SENTRY_DSN");
    }

    private static string ResolveEffectiveHoneybadgerKey(SentryTelemetryConfig cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.HoneybadgerApiKey)) return cfg.HoneybadgerApiKey.Trim();
        return Wave5CloudPerksAndEcosystemService.TryGetHydratedVaultSecret("HONEYBADGER_API_KEY");
    }

    public (string Dsn, string HoneybadgerApiKey) GetRawTelemetrySecretsSnapshot()
    {
        lock (_lock) return (_sentryCfg.Dsn ?? "", _sentryCfg.HoneybadgerApiKey ?? "");
    }

    public int ScrubTelemetrySecretsFromDisk(ISet<string> verifiedVaultKeys)
    {
        if (verifiedVaultKeys == null || verifiedVaultKeys.Count == 0) return 0;
        int scrubbed = 0;
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(_sentryCfg.Dsn) && verifiedVaultKeys.Contains("SENTRY_DSN"))
            {
                _sentryCfg.Dsn = "";
                scrubbed++;
            }
            if (!string.IsNullOrWhiteSpace(_sentryCfg.HoneybadgerApiKey) && verifiedVaultKeys.Contains("HONEYBADGER_API_KEY"))
            {
                _sentryCfg.HoneybadgerApiKey = "";
                scrubbed++;
            }
            if (scrubbed > 0) SaveJsonAtomic(_sentryCfgPath, _sentryCfg);
        }
        return scrubbed;
    }

    public object GetTelemetryStatus()
    {
        SentryTelemetryConfig cfg;
        lock (_lock) cfg = _sentryCfg;
        string effDsn = ResolveEffectiveDsn(cfg);
        string effHb = ResolveEffectiveHoneybadgerKey(cfg);
        var parsed = ParseSentryDsn(effDsn);
        return new
        {
            ok = true,
            config = new
            {
                enabled = cfg.Enabled,
                dsn = string.IsNullOrWhiteSpace(effDsn) ? "" : MaskDsn(effDsn),
                hasDsn = !string.IsNullOrWhiteSpace(effDsn),
                dsnValid = parsed.ok,
                honeybadgerEnabled = cfg.HoneybadgerEnabled,
                hasHoneybadgerKey = !string.IsNullOrWhiteSpace(effHb),
                honeybadgerCheckInUrl = cfg.HoneybadgerCheckInUrl,
                includeCrashFaults = cfg.IncludeCrashFaults,
                includeAiSpans = cfg.IncludeAiSpans,
                scrubPii = cfg.ScrubPii,
                environment = cfg.Environment,
                localTraceLogEnabled = cfg.LocalTraceLogEnabled
            },
            stats = new
            {
                sentrySentCount = Interlocked.Read(ref _sentrySentCount),
                sentryFailCount = Interlocked.Read(ref _sentryFailCount),
                lastSentryStatus = _lastSentryStatus,
                localTraceFile = _localTracePath
            },
            recentSpans = _recentSpans.Reverse().Take(30).ToList()
        };
    }

    private static string MaskDsn(string dsn)
    {
        if (!Uri.TryCreate(dsn.Trim(), UriKind.Absolute, out var u)) return "••••••••";
        string key = (u.UserInfo ?? "").Split(':')[0];
        string masked = key.Length > 6 ? key[..4] + "••••" + key[^2..] : "••••";
        return $"https://{masked}@{u.Host}{u.AbsolutePath}";
    }

    public object UpdateTelemetryConfig(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("enabled", out var en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _sentryCfg.Enabled = en.GetBoolean();
            if (body.TryGetProperty("dsn", out var dsnEl) && dsnEl.ValueKind == JsonValueKind.String)
            {
                string val = (dsnEl.GetString() ?? "").Trim();
                if (!val.Contains("••••")) _sentryCfg.Dsn = val;
            }
            if (body.TryGetProperty("honeybadgerEnabled", out var hbe) && hbe.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _sentryCfg.HoneybadgerEnabled = hbe.GetBoolean();
            if (body.TryGetProperty("honeybadgerApiKey", out var hbk) && hbk.ValueKind == JsonValueKind.String)
            {
                string val = (hbk.GetString() ?? "").Trim();
                if (!val.Contains("••••")) _sentryCfg.HoneybadgerApiKey = val;
            }
            if (body.TryGetProperty("honeybadgerCheckInUrl", out var hbu) && hbu.ValueKind == JsonValueKind.String)
                _sentryCfg.HoneybadgerCheckInUrl = (hbu.GetString() ?? "").Trim();
            if (body.TryGetProperty("includeCrashFaults", out var ic) && ic.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _sentryCfg.IncludeCrashFaults = ic.GetBoolean();
            if (body.TryGetProperty("includeAiSpans", out var ia) && ia.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _sentryCfg.IncludeAiSpans = ia.GetBoolean();
            if (body.TryGetProperty("scrubPii", out var sp) && sp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _sentryCfg.ScrubPii = sp.GetBoolean();
            if (body.TryGetProperty("localTraceLogEnabled", out var lt) && lt.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _sentryCfg.LocalTraceLogEnabled = lt.GetBoolean();
            SaveJsonAtomic(_sentryCfgPath, _sentryCfg);
            _lastSentryStatus = _sentryCfg.Enabled
                ? (ParseSentryDsn(_sentryCfg.Dsn).ok ? "Enabled & ready (PII scrubbing ON)" : "Enabled, waiting for valid Sentry DSN — logging locally")
                : "Opt-in disabled (local offline trace log active)";
        }
        return GetTelemetryStatus();
    }

    public void RecordSpanOrFault(string category, string operation, string providerOrSubsystem, long durationMs, bool ok, string message)
    {
        SentryTelemetryConfig cfg;
        lock (_lock) cfg = _sentryCfg;

        string cleanMsg = cfg.ScrubPii ? ScrubPiiText(message) : (message ?? "");
        string cleanOp = cfg.ScrubPii ? ScrubPiiText(operation) : (operation ?? "");
        bool shouldSend = cfg.Enabled
            && ((category == "crash_fault" && cfg.IncludeCrashFaults) || (category == "ai_span" && cfg.IncludeAiSpans) || category == "test_ping")
            && ParseSentryDsn(ResolveEffectiveDsn(cfg)).ok;

        var span = new LocalTelemetrySpan(
            Id: Guid.NewGuid().ToString("N")[..12],
            TimestampUtc: DateTime.UtcNow.ToString("O"),
            Category: category,
            Operation: cleanOp,
            ProviderOrSubsystem: providerOrSubsystem,
            DurationMs: durationMs,
            Ok: ok,
            Message: cleanMsg.Length > 400 ? cleanMsg[..400] : cleanMsg,
            SentToSentry: shouldSend);

        _recentSpans.Enqueue(span);
        while (_recentSpans.Count > 120) _recentSpans.TryDequeue(out _);

        if (cfg.LocalTraceLogEnabled)
        {
            try
            {
                lock (_lock)
                {
                    File.AppendAllText(_localTracePath, JsonSerializer.Serialize(span, JsonOpts) + "\n", new UTF8Encoding(false));
                }
            }
            catch { }
        }

        if (shouldSend)
        {
            _ = Task.Run(() => SendToSentryEnvelopeAsync(cfg, span));
        }
        if (cfg.HoneybadgerEnabled && (!ok || category is "crash_fault" or "test_ping"))
        {
            _ = Task.Run(() => SendToHoneybadgerAsync(cfg, span));
        }
    }

    private static async Task SendToHoneybadgerAsync(SentryTelemetryConfig cfg, LocalTelemetrySpan span)
    {
        try
        {
            if (span.Category == "test_ping" && !string.IsNullOrWhiteSpace(cfg.HoneybadgerCheckInUrl) &&
                cfg.HoneybadgerCheckInUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await SharedHttp.GetAsync(cfg.HoneybadgerCheckInUrl.Trim(), cts.Token);
            }
            string effHb = ResolveEffectiveHoneybadgerKey(cfg);
            if (!string.IsNullOrWhiteSpace(effHb) && !span.Ok)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                var notice = new
                {
                    notifier = new { name = "UltimateControlCenter", version = GetCurrentAppVersion(), url = "https://ucc.zuhal.dev" },
                    error = new { @class = span.ProviderOrSubsystem, message = span.Message },
                    server = new { environment_name = cfg.Environment }
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.honeybadger.io/v1/notices")
                {
                    Content = new StringContent(JsonSerializer.Serialize(notice), Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("X-API-Key", effHb);
                await SharedHttp.SendAsync(req, cts.Token);
            }
        }
        catch { }
    }

    public async Task<object> SendTestPingAsync()
    {
        SentryTelemetryConfig cfg;
        lock (_lock) cfg = _sentryCfg;
        var span = new LocalTelemetrySpan(
            Guid.NewGuid().ToString("N")[..12],
            DateTime.UtcNow.ToString("O"),
            "test_ping",
            "ucc.telemetry.test",
            "UltimateControlCenter",
            1,
            true,
            $"Opt-in telemetry test ping from Ultimate Control Center v{GetCurrentAppVersion()}",
            cfg.Enabled);

        if (!cfg.Enabled)
        {
            RecordSpanOrFault("test_ping", "ucc.telemetry.test", "LocalTrace", 1, true, "Local offline telemetry trace verified (Sentry cloud upload is OFF).");
            return new { ok = true, sentToCloud = false, message = "Sentry upload is toggled OFF — verified local offline JSONL trace recording instead." };
        }

        var (ok, detail) = await SendToSentryEnvelopeAsync(cfg, span);
        return new { ok, sentToCloud = ok, message = detail };
    }

    private async Task<(bool ok, string detail)> SendToSentryEnvelopeAsync(SentryTelemetryConfig cfg, LocalTelemetrySpan span)
    {
        string effDsn = ResolveEffectiveDsn(cfg);
        var parsed = ParseSentryDsn(effDsn);
        if (!parsed.ok) return (false, parsed.err);
        try
        {
            string eventId = Guid.NewGuid().ToString("N");
            var headerJson = JsonSerializer.Serialize(new
            {
                event_id = eventId,
                sent_at = DateTime.UtcNow.ToString("O"),
                dsn = effDsn
            });
            var itemHeader = JsonSerializer.Serialize(new { type = "event" });
            var eventPayload = JsonSerializer.Serialize(new
            {
                event_id = eventId,
                timestamp = DateTime.UtcNow.ToString("O"),
                platform = "csharp",
                level = span.Ok ? "info" : "error",
                environment = cfg.Environment,
                release = $"ultimate-control-center@{GetCurrentAppVersion()}",
                logger = span.ProviderOrSubsystem,
                message = new { formatted = $"[{span.Category}] {span.Operation}: {span.Message}" },
                tags = new Dictionary<string, string>
                {
                    ["ucc.category"] = span.Category,
                    ["ucc.subsystem"] = span.ProviderOrSubsystem,
                    ["ucc.ok"] = span.Ok ? "true" : "false"
                },
                extra = new Dictionary<string, object>
                {
                    ["duration_ms"] = span.DurationMs,
                    ["pii_scrubbed"] = cfg.ScrubPii
                }
            });

            string envelope = $"{headerJson}\n{itemHeader}\n{eventPayload}\n";
            using var req = new HttpRequestMessage(HttpMethod.Post, parsed.envelopeUrl)
            {
                Content = new StringContent(envelope, Encoding.UTF8, "application/x-sentry-envelope")
            };
            req.Headers.TryAddWithoutValidation("X-Sentry-Auth", $"Sentry sentry_version=7, sentry_client=ucc/{GetCurrentAppVersion()}, sentry_key={parsed.publicKey}");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var resp = await SharedHttp.SendAsync(req, cts.Token);
            if (resp.IsSuccessStatusCode)
            {
                Interlocked.Increment(ref _sentrySentCount);
                _lastSentryStatus = $"Last event delivered to Sentry ({DateTime.Now:HH:mm:ss})";
                return (true, $"Sent scrubbed event {eventId[..8]} to Sentry successfully.");
            }
            Interlocked.Increment(ref _sentryFailCount);
            _lastSentryStatus = $"Sentry HTTP {(int)resp.StatusCode} — kept safely in local trace log";
            return (false, $"Sentry returned HTTP {(int)resp.StatusCode} — saved to local offline trace log.");
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _sentryFailCount);
            _lastSentryStatus = $"Sentry unreachable ({ex.Message}) — kept in local trace log";
            return (false, $"Sentry unreachable ({ex.Message}) — saved to local offline trace log.");
        }
    }

    public object ClearLocalTraces()
    {
        while (_recentSpans.TryDequeue(out _)) { }
        try { lock (_lock) { if (File.Exists(_localTracePath)) File.Delete(_localTracePath); } } catch { }
        return new { ok = true, message = "Cleared local telemetry trace log." };
    }

    // =========================================================================
    // 2. IN-APP SILENT SELF-UPDATER (CLOUDFLARE PORTAL -> GITHUB -> LOCAL FOLDER)
    // =========================================================================
    public object GetUpdaterStatus()
    {
        SelfUpdaterConfig cfg;
        lock (_lock) cfg = _updaterCfg;
        string rollbackDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "app_prev_rollback");
        return new
        {
            ok = true,
            currentVersion = GetCurrentAppVersion(),
            hasRollbackBackup = File.Exists(Path.Combine(rollbackDir, "UltimateControlCenter.exe")),
            lastRestart = AppUpdatePackage.LastReport(Path.GetDirectoryName(rollbackDir)!),
            rollbackDir,
            lastCheck = _lastUpdateCheck,
            transfer = _transfer,
            edition = FileVersionInfo.GetVersionInfo(typeof(AppVersionInfo).Assembly.Location).ProductName,
            config = new
            {
                enabled = cfg.Enabled,
                autoCheckOnStartup = cfg.AutoCheckOnStartup,
                mode = cfg.Mode,
                sourceMode = cfg.SourceMode,
                portalReleaseUrl = cfg.PortalReleaseUrl,
                gitHubRepo = cfg.GitHubRepo,
                gitHubToken = string.IsNullOrEmpty(cfg.GitHubToken) ? "" : "••••••••",
                hasGitHubToken = !string.IsNullOrEmpty(cfg.GitHubToken),
                localDropFolder = cfg.LocalDropFolder,
                autoFallbackSources = cfg.AutoFallbackSources,
                verifySha256 = cfg.VerifySha256
            }
        };
    }

    public object UpdateUpdaterConfig(JsonElement body)
    {
        lock (_lock)
        {
            if (_stageGate.CurrentCount == 0) return new { ok = false, message = "Wait for the current transfer before changing sources." };
            _checkGeneration++;
            _lastUpdateCheck = null;
            _transfer = new("idle");
            if (body.TryGetProperty("enabled", out var en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _updaterCfg.Enabled = en.GetBoolean();
            if (body.TryGetProperty("autoCheckOnStartup", out var ac) && ac.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _updaterCfg.AutoCheckOnStartup = ac.GetBoolean();
            if (body.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String)
            {
                string mv = (m.GetString() ?? "notify").Trim().ToLowerInvariant();
                if (mv is "notify" or "manual" or "auto") _updaterCfg.Mode = mv;
            }
            if (body.TryGetProperty("sourceMode", out var sm) && sm.ValueKind == JsonValueKind.String)
            {
                string sv = (sm.GetString() ?? "cloudflare_portal").Trim().ToLowerInvariant();
                if (sv is "cloudflare_portal" or "github_releases" or "local_folder") _updaterCfg.SourceMode = sv;
            }
            if (body.TryGetProperty("portalReleaseUrl", out var pu) && pu.ValueKind == JsonValueKind.String)
                _updaterCfg.PortalReleaseUrl = (pu.GetString() ?? "").Trim();
            if (body.TryGetProperty("gitHubRepo", out var gr) && gr.ValueKind == JsonValueKind.String)
                _updaterCfg.GitHubRepo = (gr.GetString() ?? "").Trim();
            if (body.TryGetProperty("gitHubToken", out var gt) && gt.ValueKind == JsonValueKind.String)
            {
                string tv = (gt.GetString() ?? "").Trim();
                if (tv != "••••••••") _updaterCfg.GitHubToken = tv;
            }
            if (body.TryGetProperty("localDropFolder", out var lf) && lf.ValueKind == JsonValueKind.String)
                _updaterCfg.LocalDropFolder = (lf.GetString() ?? "").Trim();
            if (body.TryGetProperty("autoFallbackSources", out var af) && af.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _updaterCfg.AutoFallbackSources = af.GetBoolean();
            if (body.TryGetProperty("verifySha256", out var vs) && vs.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _updaterCfg.VerifySha256 = vs.GetBoolean();
            SaveJsonAtomic(_updaterCfgPath, _updaterCfg);
        }
        return GetUpdaterStatus();
    }

    public static int CompareSemVer(string a, string b)
    {
        static int[] Parse(string s) => Regex.Matches(s ?? "", @"\d+").Select(m => int.TryParse(m.Value, out int n) ? n : 0).Take(4).ToArray();
        var pa = Parse(a);
        var pb = Parse(b);
        int len = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < pa.Length ? pa[i] : 0;
            int vb = i < pb.Length ? pb[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return 0;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        string cur = GetCurrentAppVersion();
        SelfUpdaterConfig cfg;
        long generation;
        lock (_lock)
        {
            generation = ++_checkGeneration;
            _lastUpdateCheck = null;
            cfg = JsonSerializer.SerializeToElement(_updaterCfg).Deserialize<SelfUpdaterConfig>()!;
        }
        UpdateCheckResult Store(UpdateCheckResult result)
        {
            lock (_lock)
            {
                if (generation != _checkGeneration) return new UpdateCheckResult
                {
                    Ok = false, CurrentVersion = cur, DirectDownloadAvailable = false,
                    Message = "This result was superseded. Check the selected source again."
                };
                _lastUpdateCheck = result;
                return result;
            }
        }

        if (!cfg.Enabled)
        {
            var dis = new UpdateCheckResult { Ok = true, CurrentVersion = cur, LatestVersion = cur, UpdateAvailable = false, DirectDownloadAvailable = false, SourceUsed = "disabled", Message = "Self-updater is toggled OFF." };
            return Store(dis);
        }

        const string PrivateZipDistributionMsg =
            "No installable ZIP in this release. Choose a local Standard Edition ZIP or try again later.";

        var order = new List<string> { cfg.SourceMode };
        if (cfg.AutoFallbackSources)
        {
            foreach (var s in new[] { "cloudflare_portal", "github_releases", "local_folder" })
                if (!order.Contains(s)) order.Add(s);
        }

        var errors = new List<string>();
        for (int i = 0; i < order.Count; i++)
        {
            string src = order[i];
            try
            {
                UpdateCheckResult? res = src switch
                {
                    "cloudflare_portal" => await CheckCloudflarePortalAsync(cfg, cur, ct),
                    "github_releases" => await CheckGitHubReleasesAsync(cfg, cur, ct),
                    "local_folder" => CheckLocalDropFolder(cfg, cur),
                    _ => null
                };
                if (res != null && res.Ok)
                {
                    res.UsedFallbackSource = i > 0;
                    if (src == "cloudflare_portal" && string.IsNullOrWhiteSpace(res.DownloadUrl))
                    {
                        bool resolvedViaGitHub = false;
                        if (!string.IsNullOrWhiteSpace(cfg.GitHubRepo))
                        {
                            try
                            {
                                var ghRes = await CheckGitHubReleasesAsync(cfg, cur, ct);
                                if (ghRes.Ok && !string.IsNullOrWhiteSpace(ghRes.DownloadUrl) && CompareSemVer(ghRes.LatestVersion, res.LatestVersion) >= 0)
                                {
                                    res.DownloadUrl = ghRes.DownloadUrl;
                                    res.ExpectedSha256 = ghRes.ExpectedSha256;
                                    res.DirectDownloadAvailable = true;
                                    res.UsedFallbackSource = true;
                                    res.SourceUsed = $"{res.SourceUsed} + github_releases";
                                    if (CompareSemVer(ghRes.LatestVersion, res.LatestVersion) >= 0)
                                    {
                                        res.LatestVersion = ghRes.LatestVersion;
                                        res.UpdateAvailable = ghRes.UpdateAvailable;
                                    }
                                    res.Message = res.UpdateAvailable
                                        ? $"Update v{res.LatestVersion} available via GitHub Releases!"
                                        : $"Up to date (v{cur} matches v{res.LatestVersion}).";
                                    resolvedViaGitHub = true;
                                }
                            }
                            catch { }
                        }

                        if (!resolvedViaGitHub)
                        {
                            res.DirectDownloadAvailable = false;
                            res.Message = PrivateZipDistributionMsg;
                        }
                    }
                    return Store(res);
                }
                if (res != null && !string.IsNullOrWhiteSpace(res.Message)) errors.Add($"{src}: {res.Message}");
            }
            catch (Exception ex)
            {
                errors.Add($"{src}: {ex.Message}");
            }
        }

        var fail = new UpdateCheckResult
        {
            Ok = false,
            CurrentVersion = cur,
            LatestVersion = cur,
            UpdateAvailable = false,
            DirectDownloadAvailable = false,
            SourceUsed = "none",
            Message = $"No update source reachable ({string.Join(" | ", errors)}). App continues running 100% locally."
        };
        return Store(fail);
    }

    private static async Task<UpdateCheckResult> CheckCloudflarePortalAsync(SelfUpdaterConfig cfg, string cur, CancellationToken ct)
    {
        var candidateUrls = new List<string>();
        void AddPortalUrl(string? u)
        {
            if (!string.IsNullOrWhiteSpace(u) && u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !candidateUrls.Contains(u.Trim(), StringComparer.OrdinalIgnoreCase))
                candidateUrls.Add(u.Trim());
        }
        AddPortalUrl(cfg.PortalReleaseUrl);
        AddPortalUrl("https://ucc.zuhal.dev/api/release/latest");
        AddPortalUrl(cfg.SecondaryPortalReleaseUrl);
        AddPortalUrl("https://ucc.zuhalkaradavut.me/api/release/latest");
        AddPortalUrl("https://ucc-party-relay.sicimzuhal.workers.dev/api/release/latest");

        string lastErr = "Portal release URL is empty.";
        foreach (var portalUrl in candidateUrls)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                using var resp = await SharedHttp.GetAsync(portalUrl, cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    lastErr = $"{portalUrl} -> HTTP {(int)resp.StatusCode}";
                    continue;
                }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                var r = doc.RootElement;
                string latest = r.TryGetProperty("version", out var v) ? (v.GetString() ?? cur).TrimStart('v', 'V') : cur;
                string dl = r.TryGetProperty("downloadUrl", out var d) ? (d.GetString() ?? "") : "";
                string sha = r.TryGetProperty("sha256", out var s) ? (s.GetString() ?? "") : "";
                string notes = r.TryGetProperty("notes", out var n) ? (n.GetString() ?? "") : "";
                string pub = r.TryGetProperty("publishedAt", out var p) ? (p.GetString() ?? "") : "";
                bool newer = CompareSemVer(latest, cur) > 0;
                bool hasDirectDl = !string.IsNullOrWhiteSpace(dl);
                string host = new Uri(portalUrl).Host;
                return new UpdateCheckResult
                {
                    Ok = true,
                    CurrentVersion = cur,
                    LatestVersion = latest,
                    UpdateAvailable = newer,
                    DirectDownloadAvailable = hasDirectDl,
                    SourceUsed = $"cloudflare_portal ({host})",
                    DownloadUrl = dl,
                    ExpectedSha256 = sha,
                    ReleaseNotes = notes,
                    PublishedAt = pub,
                    Message = hasDirectDl
                        ? (newer ? $"Update v{latest} available via {host}!" : $"Up to date (v{cur} matches {host} v{latest}).")
                        : "No installable ZIP in this release. Choose a local Standard Edition ZIP or try again later."
                };
            }
            catch (Exception ex)
            {
                lastErr = $"{portalUrl}: {ex.Message}";
            }
        }
        return new UpdateCheckResult { Ok = false, Message = lastErr };
    }

    private static async Task<UpdateCheckResult> CheckGitHubReleasesAsync(SelfUpdaterConfig cfg, string cur, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.GitHubRepo) || !cfg.GitHubRepo.Contains('/'))
            return new UpdateCheckResult { Ok = false, Message = "GitHub repo not configured." };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(8));
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{cfg.GitHubRepo}/releases/latest");
        if (!string.IsNullOrWhiteSpace(cfg.GitHubToken))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.GitHubToken.Trim());
        using var resp = await SharedHttp.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
            return new UpdateCheckResult { Ok = false, Message = $"GitHub API HTTP {(int)resp.StatusCode}" };
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
        var r = doc.RootElement;
        string tag = r.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? cur) : cur;
        string latest = tag.TrimStart('v', 'V');
        string dl = "";
        string sha256 = "";
        if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                string name = a.TryGetProperty("name", out var an) ? (an.GetString() ?? "") : "";
                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && name.Contains("UltimateControlCenter", StringComparison.OrdinalIgnoreCase))
                {
                    dl = a.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "") : "";
                    if (a.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String
                        && digest.GetString() is string hash && hash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                        && hash.Length == 71 && hash.AsSpan(7).IndexOfAnyExcept("0123456789ABCDEFabcdef") < 0)
                        sha256 = hash[7..];
                    break;
                }
            }
        }
        bool newer = CompareSemVer(latest, cur) > 0;
        bool hasDirectDl = !string.IsNullOrWhiteSpace(dl);
        return new UpdateCheckResult
        {
            Ok = true,
            CurrentVersion = cur,
            LatestVersion = latest,
            UpdateAvailable = newer,
            DirectDownloadAvailable = hasDirectDl,
            SourceUsed = "github_releases",
            DownloadUrl = dl,
            ExpectedSha256 = sha256,
            ReleaseNotes = r.TryGetProperty("body", out var b) ? (b.GetString() ?? "") : "",
            PublishedAt = r.TryGetProperty("published_at", out var p) ? (p.GetString() ?? "") : "",
            Message = hasDirectDl
                ? (newer ? $"Update v{latest} available on GitHub Releases!" : $"Up to date (v{cur} matches GitHub v{latest}).")
                : "No installable ZIP in this release. Choose a local Standard Edition ZIP or try again later."
        };
    }

    private static UpdateCheckResult CheckLocalDropFolder(SelfUpdaterConfig cfg, string cur)
    {
        string dir = cfg.LocalDropFolder;
        if (string.IsNullOrWhiteSpace(dir))
            dir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "dist");
        if (!Directory.Exists(dir))
            return new UpdateCheckResult { Ok = false, Message = $"Local update folder not found: {dir}" };

        var zips = Directory.EnumerateFiles(dir, "UltimateControlCenter-v*.zip")
            .Select(f =>
            {
                var m = Regex.Match(Path.GetFileName(f), @"v(\d+\.\d+(?:\.\d+)?)");
                string ver = m.Success ? m.Groups[1].Value : "0.0.0";
                return (Path: f, Version: ver);
            })
            .OrderByDescending(x => x.Version, Comparer<string>.Create(CompareSemVer))
            .ToList();

        if (zips.Count == 0)
            return new UpdateCheckResult { Ok = false, Message = $"No UltimateControlCenter-v*.zip archives found in {dir}" };

        var best = zips[0];
        bool newer = CompareSemVer(best.Version, cur) > 0;
        return new UpdateCheckResult
        {
            Ok = true,
            CurrentVersion = cur,
            LatestVersion = best.Version,
            UpdateAvailable = newer,
            DirectDownloadAvailable = true,
            SourceUsed = "local_folder",
            LocalZipPath = best.Path,
            ExpectedSha256 = newer ? ComputeFileSha256(best.Path) : "",
            Message = newer ? $"Local update archive v{best.Version} ready in {dir}!" : $"Local folder latest is v{best.Version} (installed: v{cur})."
        };
    }

    public async Task<object> ApplyStagedUpdateAsync(string? zipPathOverride, string? downloadUrlOverride, string? expectedSha256, bool dryRunOnly = false, CancellationToken ct = default, string? offerId = null)
    {
        if (!await _stageGate.WaitAsync(0, ct))
            return new { ok = false, message = "Another update is already in progress." };
        bool restarting = false;
        try
        {
            _transfer = new("preparing");
            var result = await StageCoreAsync(zipPathOverride, downloadUrlOverride, expectedSha256, dryRunOnly, ct, offerId);
            var info = JsonSerializer.SerializeToElement(result);
            restarting = info.TryGetProperty("restarting", out var r) && r.GetBoolean();
            bool success = info.TryGetProperty("ok", out var ok) && ok.GetBoolean();
            _transfer = new(success ? (restarting ? "restarting" : "ready") : "failed",
                Message: info.TryGetProperty("message", out var msg) ? msg.GetString() : null);
            return result;
        }
        catch (Exception ex)
        {
            _transfer = new("failed", Message: $"Update stopped ({ex.GetType().Name}). Retry when ready.");
            return new { ok = false, message = _transfer.Message };
        }
        finally { EndTransfer(restarting); }
    }

    private async Task<object> StageCoreAsync(string? zipPathOverride, string? downloadUrlOverride, string? expectedSha256, bool dryRunOnly, CancellationToken ct, string? offerId)
    {
        SelfUpdaterConfig cfg;
        UpdateCheckResult? reviewed;
        bool localTest;
        lock (_lock)
        {
            cfg = _updaterCfg;
            reviewed = _lastUpdateCheck;
            localTest = offerId == null && dryRunOnly && !string.IsNullOrWhiteSpace(zipPathOverride) && string.IsNullOrWhiteSpace(downloadUrlOverride) && reviewed?.LocalZipPath != zipPathOverride;
            if (!localTest && (reviewed == null || !reviewed.Ok || !reviewed.DirectDownloadAvailable ||
                (offerId != null && reviewed.OfferId != offerId) ||
                (!dryRunOnly && !reviewed.UpdateAvailable) ||
                reviewed.LocalZipPath != (zipPathOverride ?? "") || reviewed.DownloadUrl != (downloadUrlOverride ?? "") ||
                !string.Equals(reviewed.ExpectedSha256, expectedSha256 ?? "", StringComparison.OrdinalIgnoreCase)))
                return new { ok = false, message = "The selected source or release changed. Check for updates again." };
        }

        if (UpdateOverlapsSettings(AppContext.BaseDirectory, ProcessRunner.GameToolsDir))
            return new { ok = false, message = SharedFolderMessage };
        string stageRoot = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "_update_stage");
        Directory.CreateDirectory(stageRoot);
        string targetZip = Path.Combine(stageRoot, "ucc-update.zip");

        bool fromWeb = !string.IsNullOrWhiteSpace(downloadUrlOverride) && string.IsNullOrWhiteSpace(zipPathOverride);
        if (fromWeb && cfg.VerifySha256 && !Regex.IsMatch(expectedSha256 ?? "", "^[a-fA-F0-9]{64}$"))
            return new { ok = false, message = "The release has no valid SHA-256 checksum. Download cancelled." };
        if (fromWeb && !string.IsNullOrEmpty(expectedSha256) && File.Exists(targetZip)
            && ComputeFileSha256(targetZip).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            _transfer = new("verifying");
        }
        else if (!string.IsNullOrWhiteSpace(zipPathOverride) && File.Exists(zipPathOverride))
        {
            File.Copy(zipPathOverride, targetZip, overwrite: true);
        }
        else if (!string.IsNullOrWhiteSpace(downloadUrlOverride) && Uri.TryCreate(downloadUrlOverride, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            var candidateUris = new List<Uri> { uri };
            if (uri.AbsolutePath.Contains("/api/release/download", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var fallbackHost in new[] { "https://ucc.zuhal.dev", "https://ucc.zuhalkaradavut.me", "https://ucc-party-relay.sicimzuhal.workers.dev" })
                {
                    if (Uri.TryCreate($"{fallbackHost}{uri.PathAndQuery}", UriKind.Absolute, out var fbUri)
                        && !candidateUris.Any(u => u.Host.Equals(fbUri.Host, StringComparison.OrdinalIgnoreCase)))
                    {
                        candidateUris.Add(fbUri);
                    }
                }
            }

            (string PrimaryRelay, string SecondaryRelay, string RoomId, string RoomToken) creds = _relayCredsResolver != null
                ? _relayCredsResolver()
                : ("https://ucc.zuhal.dev", "https://ucc.zuhalkaradavut.me", "", "");
            byte[] machineHash = SHA256.HashData(Encoding.UTF8.GetBytes($"ucc-zero-key-turbo|{Environment.MachineName}|{Environment.UserName}"));
            string hex = Convert.ToHexString(machineHash).ToLowerInvariant();
            string effectiveRoomId = !string.IsNullOrWhiteSpace(creds.RoomId) ? creds.RoomId.Trim() : $"ucc_{hex[..12]}";
            string effectiveRoomTok = !string.IsNullOrWhiteSpace(creds.RoomToken) && creds.RoomToken.Trim().Length >= 8
                ? creds.RoomToken.Trim()
                : $"uccturbo_{hex[12..28]}";

            bool downloaded = false;
            int lastHttpStatus = 0;
            string lastDlErr = "";
            foreach (var dlUri in candidateUris)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, dlUri);
                    req.Headers.TryAddWithoutValidation("X-UCC-Client", AppVersionInfo.UserAgent);
                    if (dlUri.Host.Contains("github", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(cfg.GitHubToken))
                            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.GitHubToken.Trim());
                    }
                    else if (dlUri.AbsolutePath.Contains("/api/release/download", StringComparison.OrdinalIgnoreCase))
                    {
                        req.Headers.TryAddWithoutValidation("X-Room-Id", effectiveRoomId);
                        req.Headers.TryAddWithoutValidation("X-Room-Token", effectiveRoomTok);
                    }

                    using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                    lastHttpStatus = (int)resp.StatusCode;
                    if (!resp.IsSuccessStatusCode)
                    {
                        lastDlErr = $"HTTP {lastHttpStatus} from {dlUri.Host}";
                        continue;
                    }
                    await using (var fs = File.Create(targetZip))
                    {
                        long received = 0;
                        long? total = resp.Content.Headers.ContentLength;
                        _transfer = new("downloading", 0, total);
                        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                        byte[] buffer = new byte[81920];
                        int n;
                        while ((n = await stream.ReadAsync(buffer.AsMemory(), ct)) != 0)
                        {
                            await fs.WriteAsync(buffer.AsMemory(0, n), ct);
                            received += n;
                            _transfer = new("downloading", received, total);
                        }
                    }
                    downloaded = true;
                    break;
                }
                catch (Exception ex)
                {
                    lastDlErr = $"{dlUri.Host}: {ex.Message}";
                }
            }

            if (!downloaded)
                return new { ok = false, message = $"Download failed ({(string.IsNullOrEmpty(lastDlErr) ? $"HTTP {lastHttpStatus}" : lastDlErr)})." };
        }
        else
        {
            return new { ok = false, message = "Provide either a local release ZIP path or a verified https:// downloadUrl." };
        }

        _transfer = new("verifying");
        string actualSha = ComputeFileSha256(targetZip);
        if (!string.IsNullOrWhiteSpace(expectedSha256)
            && !actualSha.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(targetZip); } catch { }
            return new { ok = false, message = $"SHA-256 verification FAILED! Got {actualSha[..12]}.... Aborted safely." };
        }

        string extractDir = Path.Combine(stageRoot, "extracted");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        _transfer = new("extracting");
        ZipFile.ExtractToDirectory(targetZip, extractDir, true);

        string? foundExe = Directory.EnumerateFiles(extractDir, "UltimateControlCenter.exe", SearchOption.AllDirectories).SingleOrDefault();
        if (string.IsNullOrEmpty(foundExe))
            return new { ok = false, message = "Archive does not contain UltimateControlCenter.exe — aborted safely." };

        string stagedAppDir = Path.GetDirectoryName(foundExe)!;
        if (localTest)
            return new { ok = true, dryRun = true, verified = false, sha256 = actualSha, stagedAppDir, message = "Archive readable. Check a release before installing." };
        AppUpdatePackage.Validate(stagedAppDir, reviewed!.LatestVersion);
        lock (_lock)
        {
            if (reviewed.OfferId != _lastUpdateCheck?.OfferId)
                return new { ok = false, message = "Release changed during staging. Check again." };
            if (string.IsNullOrEmpty(reviewed.ExpectedSha256))
            {
                reviewed.ExpectedSha256 = actualSha;
                return new { ok = dryRunOnly, dryRun = true, sha256 = actualSha, message = "No published checksum. Review the downloaded SHA-256 before installing." };
            }
        }
        if (dryRunOnly)
        {
            return new { ok = true, dryRun = true, sha256 = actualSha, stagedAppDir, message = $"Verified update archive (SHA-256 {actualSha[..12]}...) — ready to apply." };
        }

        string scriptPath = Path.Combine(AppContext.BaseDirectory, "scripts", "Apply-UccSelfUpdate.ps1");
        if (!File.Exists(scriptPath))
            return new { ok = false, message = "Updater script Apply-UccSelfUpdate.ps1 not found." };

        string liveAppDir = AppContext.BaseDirectory.TrimEnd('\\');
        string rollbackDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "app_prev_rollback");

        var psi = AppUpdatePackage.Installer(scriptPath, stagedAppDir, liveAppDir, rollbackDir);
        _installer = Process.Start(psi) ?? throw new InvalidOperationException("Installer did not start.");
        _runner.Log("Self-Updater", $"Launched atomic update swapper (SHA-256 {actualSha[..12]}...). Waiting for graceful shutdown.");
        return new { ok = true, sha256 = actualSha, restarting = true, message = "The update is ready. UCC will restart after closing." };
    }

    public object RollbackToPreviousVersion()
    {
        if (!_stageGate.Wait(0)) return new { ok = false, message = "Update already in progress." };
        bool restarting = false;
        try
        {
            object result = StartRollback();
            var info = JsonSerializer.SerializeToElement(result);
            restarting = info.TryGetProperty("restarting", out var r) && r.GetBoolean();
            if (restarting) _transfer = new("restarting");
            return result;
        }
        finally { EndTransfer(restarting); }
    }

    private object StartRollback()
    {
        string rollbackDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "app_prev_rollback");
        if (UpdateOverlapsSettings(AppContext.BaseDirectory, ProcessRunner.GameToolsDir))
            return new { ok = false, message = SharedFolderMessage };
        string rollbackExe = Path.Combine(rollbackDir, "UltimateControlCenter.exe");
        if (!File.Exists(rollbackExe))
            return new { ok = false, message = "No previous rollback backup found yet (a backup is created automatically when applying an update)." };

        string scriptPath = Path.Combine(AppContext.BaseDirectory, "scripts", "Apply-UccSelfUpdate.ps1");
        if (!File.Exists(scriptPath))
            return new { ok = false, message = "Updater script Apply-UccSelfUpdate.ps1 not found." };

        string liveAppDir = AppContext.BaseDirectory.TrimEnd('\\');
        string swapStage = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "_rollback_stage");
        try
        {
            if (Directory.Exists(swapStage)) Directory.Delete(swapStage, true);
            CopyDirectoryRecursive(rollbackDir, swapStage);
            AppUpdatePackage.Validate(swapStage, null);
            var psi = AppUpdatePackage.Installer(scriptPath, swapStage, liveAppDir, rollbackDir);
            _installer = Process.Start(psi) ?? throw new InvalidOperationException("Installer did not start.");
            _runner.Log("Self-Updater", "Started 1-click rollback to previous Ultimate Control Center build.");
            return new { ok = true, restarting = true, message = "Restoring previous build — Ultimate Control Center will restart in 2 seconds with all settings intact." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Rollback failed: {ex.Message}" };
        }
    }

    private static void CopyDirectoryRecursive(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (var file in Directory.EnumerateFiles(srcDir))
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), overwrite: true);
        foreach (var sub in Directory.EnumerateDirectories(srcDir))
            CopyDirectoryRecursive(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }
}
