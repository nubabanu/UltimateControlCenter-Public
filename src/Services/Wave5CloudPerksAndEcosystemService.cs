using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

#region Wave 5 Configurable Cloud Perks & Multi-Tier Offline Fallback Models

public sealed class Wave5IssuedFriendToken
{
    public string TokenId { get; set; } = "";
    public string FriendLabel { get; set; } = "";
    public string RoomId { get; set; } = "";
    public string Provider { get; set; } = "local_hmac"; // unkey_cloud | local_hmac
    public string MaskedPreview { get; set; } = "";
    public string TokenSha256 { get; set; } = "";
    public string CreatedAtUtc { get; set; } = "";
    public string ExpiresAtUtc { get; set; } = "";
    public int RateLimitPerMin { get; set; } = 60;
    public bool Revoked { get; set; }
}

public sealed class HotConfigFlags
{
    public bool EnableCloudTurboChat { get; init; } = true;
    public bool EnableCloudTurboStt { get; init; } = true;
    public bool EnableCloudTurboSearch { get; init; } = true;
    public bool EnableCloudTurboExtract { get; init; } = true;
    public int PreferLiveKitSfuAbovePeers { get; init; } = 3;
    public IReadOnlyList<string> DisabledScrapers { get; init; } = Array.Empty<string>();
    public string MaintenanceBanner { get; init; } = "";
    public IReadOnlyDictionary<string, string> RawFlags { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool IsScraperDisabled(string? id, string? kind = null, string? name = null, string? url = null)
    {
        if (DisabledScrapers.Count == 0) return false;
        foreach (var raw in DisabledScrapers)
        {
            string ds = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(ds)) continue;
            if (!string.IsNullOrWhiteSpace(id) && string.Equals(id.Trim(), ds, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrWhiteSpace(kind) && string.Equals(kind.Trim(), ds, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrWhiteSpace(name) && (string.Equals(name.Trim(), ds, StringComparison.OrdinalIgnoreCase)
                || (ds.Length >= 4 && name.Contains(ds, StringComparison.OrdinalIgnoreCase))))
                return true;
            if (!string.IsNullOrWhiteSpace(url) && ds.Length >= 3 && url.Contains(ds, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}

public sealed class Wave5PerksConfig
{
    // 1A. Streaming Neural Voice TTS (Cartesia Sonic-3.6 / ElevenLabs v4 Turbo / Deepgram Aura / Edge -> Free Neural MP3 -> Offline SAPI5)
    public bool NeuralTtsEnabled { get; set; } = true;
    public string NeuralTtsMode { get; set; } = "auto_cascade"; // auto_cascade | cartesia | elevenlabs | deepgram | cloud_turbo_edge | local_only
    public bool AlwaysFallbackToOfflineTts { get; set; } = true;
    public bool CartesiaEnabled { get; set; } = true;
    public string CartesiaApiKey { get; set; } = "";
    public string CartesiaVoiceId { get; set; } = "694f9389-aac1-45b6-b726-9d9369183238";
    public string CartesiaModelId { get; set; } = "sonic-3.6";
    public bool ElevenLabsEnabled { get; set; } = true;
    public string ElevenLabsApiKey { get; set; } = "";
    public string ElevenLabsVoiceId { get; set; } = "JBFqnCBsd6RMkjVDRZzb";
    public string ElevenLabsModelId { get; set; } = "eleven_v4_turbo";
    public bool DeepgramEnabled { get; set; } = true;
    public string DeepgramApiKey { get; set; } = "";
    public string DeepgramTtsModel { get; set; } = "aura-2-thalia-en";

    // 1B. Ultra-Fast Cloud STT (Deepgram Nova-3 / Groq Whisper / Gladia / Edge Zero-Key -> Offline whisper-cli.exe -> Windows Speech)
    public bool CloudSttEnabled { get; set; } = true;
    public string CloudSttMode { get; set; } = "auto_cascade"; // auto_cascade | deepgram | groq_whisper | gladia | cloud_turbo_edge | local_only
    public bool AlwaysFallbackToLocalWhisper { get; set; } = true;
    public bool GroqAudioEnabled { get; set; } = true;
    public string GroqApiKey { get; set; } = "";
    public bool GladiaEnabled { get; set; } = true;
    public string GladiaApiKey { get; set; } = "";

    // 1C. Bot-Proof Web, PCGamingWiki & Patch-Notes Extraction (Firecrawl / Tavily / Exa / Brave / Edge -> PCGW API -> Offline Parser)
    public bool WebExtractEnabled { get; set; } = true;
    public string WebExtractMode { get; set; } = "auto_cascade"; // auto_cascade | firecrawl | tavily | exa | cloud_turbo_edge | local_only
    public bool AlwaysFallbackToLocalExtractor { get; set; } = true;
    public bool FirecrawlEnabled { get; set; } = true;
    public string FirecrawlApiKey { get; set; } = "";
    public bool TavilyEnabled { get; set; } = true;
    public string TavilyApiKey { get; set; } = "";
    public bool ExaEnabled { get; set; } = true;
    public string ExaApiKey { get; set; } = "";
    public bool BraveSearchEnabled { get; set; } = true;
    public string BraveApiKey { get; set; } = "";
    public bool AnchorBrowserEnabled { get; set; } = true;
    public string AnchorBrowserApiKey { get; set; } = "";
    public bool LlamaParseEnabled { get; set; } = true;
    public string LlamaCloudApiKey { get; set; } = "";
    public bool AlwaysFallbackToLocalPdfExtractor { get; set; } = true;

    // 2A. Multi-Friend Watch Party SFU (LiveKit Cloud SFU for 3-10+ Friends -> Cloudflare TURN TLS 443 -> STUN P2P -> MonoTorrent -> LAN)
    public bool LiveKitSfuEnabled { get; set; } = true;
    public string WatchPartyTopologyMode { get; set; } = "auto_smart"; // auto_smart | always_livekit_sfu | p2p_turn_only | monotorrent_only | lan_offline_only
    public int SfuAutoPeerThreshold { get; set; } = 3; // Use SFU when party size >= 3 (configurable 2..12)
    public bool UseEdgeMintedLiveKitTokens { get; set; } = true;
    public string LiveKitUrl { get; set; } = "";
    public string LiveKitApiKey { get; set; } = "";
    public string LiveKitApiSecret { get; set; } = "";
    public int MaxWatchPartyFps { get; set; } = 60;
    public int MaxWatchPartyBitrateKbps { get; set; } = 8000;
    public bool AlwaysFallbackToP2pAndLan { get; set; } = true;

    // 2B. Serverless Cloud GPU Turbo Media Offloader (Modal $30/mo GPU / fal.ai / Groq -> Local whisper-cli.exe & FFmpeg Karaoke Stems)
    public bool CloudGpuEnabled { get; set; } = true;
    public string CloudGpuMode { get; set; } = "auto_cloud_then_local"; // auto_cloud_then_local | modal | fal | groq_audio | local_cpu_only
    public bool AlwaysFallbackToLocalMediaTools { get; set; } = true;
    public string ModalSrtWebhookUrl { get; set; } = "";
    public string ModalDemucsWebhookUrl { get; set; } = "";
    public string ModalAuthToken { get; set; } = "";
    public string FalApiKey { get; set; } = "";
    public int CloudGpuTimeoutSec { get; set; } = 90;

    // 2C. Unkey Scoped Per-Friend Room Tokens (Unkey Cloud -> Offline Local HMAC-SHA256 Signed Scoped Tokens)
    public bool UnkeyEnabled { get; set; } = true;
    public string RoomTokenMode { get; set; } = "auto_unkey_then_local_hmac"; // auto_unkey_then_local_hmac | unkey_cloud | local_hmac_only
    public string UnkeyRootKey { get; set; } = "";
    public string UnkeyApiId { get; set; } = "";
    public int DefaultFriendTokenTtlHours { get; set; } = 72;
    public int FriendRateLimitPerMinute { get; set; } = 60;
    public string LocalHmacSigningSecret { get; set; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    public List<Wave5IssuedFriendToken> IssuedFriendTokens { get; set; } = new();

    // 3A. ConfigCat & Edge Zero-Rebuild Remote Hot-Config (User Local Override -> ConfigCat -> ucc.zuhal.dev -> Disk Cache -> Safe Defaults)
    public bool HotConfigEnabled { get; set; } = true;
    public string HotConfigMode { get; set; } = "auto_cascade"; // auto_cascade | configcat | ucc_edge | local_only | disabled
    public string ConfigCatSdkKey { get; set; } = "";
    public string CustomHotConfigUrl { get; set; } = "";
    public int HotConfigPollMinutes { get; set; } = 30;
    public Dictionary<string, string> LocalFlagOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // 3B. POEditor EN/TR/DE Locale Sync, Resend Quota/Rig Email Alerts & Optional 1Password CLI (op) Zero-Plaintext Vault Hydrator
    public bool PoEditorEnabled { get; set; } = false;
    public string PoEditorApiToken { get; set; } = "";
    public string PoEditorProjectId { get; set; } = "";
    public bool ResendAlertsEnabled { get; set; } = true;
    public string ResendApiKey { get; set; } = "";
    public string ResendAlertToEmail { get; set; } = "";
    public bool OnePasswordCliEnabled { get; set; } = false;
    public string OnePasswordVaultPrefix { get; set; } = "op://UCC";
}

#endregion

/// <summary>
/// Wave 5 (v10.25.0) — Unified Cloud Perks, Multi-Friend SFU Scaling, Cloud GPU Media Turbo &amp; Zero-Rebuild Hot-Config Engine.
/// Every single capability is individually toggleable/configurable and strictly enforces multi-tier automatic fallbacks
/// down to a 100% local/offline C# or FFmpeg/Whisper execution path.
/// </summary>
public sealed class Wave5CloudPerksAndEcosystemService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient SharedHttp = CreateSharedHttp();
    private static volatile Wave5CloudPerksAndEcosystemService? _sharedInstance;
    public static volatile HotConfigFlags CurrentEffectiveHotFlags = BuildHotConfigFlagsFromDict(DefaultHotFlags());

    private static HotConfigFlags BuildHotConfigFlagsFromDict(IReadOnlyDictionary<string, string> flags)
    {
        static bool ParseBool(IReadOnlyDictionary<string, string> d, string k, bool def) =>
            d.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)
                ? !(v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0" || v.Equals("no", StringComparison.OrdinalIgnoreCase))
                : def;

        static int ParseInt(IReadOnlyDictionary<string, string> d, string k, int def, int min, int max) =>
            d.TryGetValue(k, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                ? Math.Clamp(n, min, max)
                : def;

        var scrapers = new List<string>();
        if (flags.TryGetValue("disabledScrapers", out var dsRaw) && !string.IsNullOrWhiteSpace(dsRaw))
        {
            foreach (var part in dsRaw.Split(new[] { ',', ';', '|', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string clean = part.Trim().Trim('"', '\'', '[', ']');
                if (!string.IsNullOrEmpty(clean) && !scrapers.Contains(clean, StringComparer.OrdinalIgnoreCase))
                    scrapers.Add(clean);
            }
        }

        string banner = flags.TryGetValue("maintenanceBanner", out var mb) ? (mb ?? "").Trim() : "";
        var rawCopy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in flags) rawCopy[kv.Key] = kv.Value;

        return new HotConfigFlags
        {
            EnableCloudTurboChat = ParseBool(flags, "enableCloudTurboChat", true),
            EnableCloudTurboStt = ParseBool(flags, "enableCloudTurboStt", true),
            EnableCloudTurboSearch = ParseBool(flags, "enableCloudTurboSearch", true),
            EnableCloudTurboExtract = ParseBool(flags, "enableCloudTurboExtract", true),
            PreferLiveKitSfuAbovePeers = ParseInt(flags, "preferLiveKitSfuAbovePeers", 3, 2, 16),
            DisabledScrapers = scrapers,
            MaintenanceBanner = banner,
            RawFlags = rawCopy
        };
    }

    private static HttpClient CreateSharedHttp()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            MaxConnectionsPerServer = 16
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.UserAgent);
        return client;
    }

    private readonly ProcessRunner _runner;
    private readonly CloudPartyAndSyncService _cloudParty;
    private readonly OptimizedGuideImportAndPcgwService _pcgw;
    private readonly Wave4SemanticMediaAndHardwareService _wave4;
    private readonly AiHybridRouterAndVisionService? _aiRouter;
    private readonly SentryTelemetryAndUpdaterService? _sentry;

    private readonly string _cfgPath;
    private readonly string _hotConfigCachePath;
    private readonly string _localeOverridesPath;
    private readonly System.Threading.Lock _lock = new();
    private readonly CancellationTokenSource _bgCts = new();
    private CancellationTokenSource _pollWakeCts = new();
    private Wave5PerksConfig _cfg;

    private Dictionary<string, string> _remoteHotFlags = new(StringComparer.OrdinalIgnoreCase);
    private string _hotConfigLastSource = "compiled_defaults";
    private DateTime _hotConfigLastSyncUtc = DateTime.MinValue;
    private string _lastTtsProviderUsed = "standby";
    private string _lastSttProviderUsed = "standby";
    private string _lastExtractProviderUsed = "standby";
    private string _lastGpuMediaProviderUsed = "standby";
    private KaraokeStemOutcome _lastKaraokeStemOutcome = new KaraokeStemFailure("No karaoke stem separation executed yet.", false);

    public string LastTtsProviderUsed => _lastTtsProviderUsed;

    public KaraokeStemOutcome GetLastKaraokeStemOutcome()
    {
        lock (_lock) return _lastKaraokeStemOutcome;
    }

    private KaraokeStemOutcome RecordKaraokeStemOutcome(KaraokeStemOutcome outcome)
    {
        lock (_lock) _lastKaraokeStemOutcome = outcome;
        return outcome;
    }

    public static KaraokeStemOutcome ClassifyKaraokeStemOutcome(
        bool ok,
        string? provider,
        string? instrumentalPath,
        long outputBytes = 0,
        bool fallbackDisabled = false,
        string? failureReason = null)
    {
        if (!ok || string.IsNullOrWhiteSpace(instrumentalPath))
            return new KaraokeStemFailure(string.IsNullOrWhiteSpace(failureReason) ? "Karaoke stem separation failed." : failureReason, fallbackDisabled);

        string prov = (provider ?? "").Trim();
        if (prov.Equals("local-onnx-uvr-mdx-hq3", StringComparison.OrdinalIgnoreCase))
        {
            var (resident, burstMode) = NativeOnnxVocalSeparator.GetBurstTelemetryStatus();
            return new LocalOnnxBurstStemHit(instrumentalPath, burstMode, SessionReleasedToZeroMb: !resident);
        }

        if (prov.Equals("local-offline-ffmpeg-karaoke", StringComparison.OrdinalIgnoreCase))
            return new LocalFfmpegPhaseFallback(instrumentalPath, "bass-preserved-stereo-phase-cancellation");

        return new CloudGpuStemHit(string.IsNullOrEmpty(prov) ? "cloud-demucs-gpu" : prov, instrumentalPath, outputBytes);
    }

    public bool IsCloudTtsActiveWithoutOfflineFallback()
    {
        lock (_lock)
            return _cfg.NeuralTtsEnabled && !string.Equals(_cfg.NeuralTtsMode, "local_only", StringComparison.OrdinalIgnoreCase) && !_cfg.AlwaysFallbackToOfflineTts;
    }

    public (bool CloudSttActive, string Mode, bool AllowLocalWhisperFallback) GetCloudSttPolicy()
    {
        lock (_lock)
        {
            bool active = _cfg.CloudSttEnabled && !string.Equals(_cfg.CloudSttMode, "local_only", StringComparison.OrdinalIgnoreCase);
            return (active, _cfg.CloudSttMode ?? "auto_cascade", _cfg.AlwaysFallbackToLocalWhisper);
        }
    }

    // Transient in-memory 1Password CLI hydrated keys (never persisted to disk!)
    private readonly ConcurrentDictionary<string, string> _opVaultSecrets = new(StringComparer.OrdinalIgnoreCase);

    public static string TryGetHydratedVaultSecret(string? keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return "";
        var inst = _sharedInstance;
        if (inst != null && inst._opVaultSecrets.TryGetValue(keyName.Trim(), out var val) && !string.IsNullOrWhiteSpace(val))
            return val.Trim();
        return "";
    }

    internal void SetHydratedVaultSecretForTesting(string keyName, string secretValue)
    {
        if (!string.IsNullOrWhiteSpace(keyName) && !string.IsNullOrWhiteSpace(secretValue))
            _opVaultSecrets[keyName.Trim()] = secretValue.Trim();
    }

    public Wave5CloudPerksAndEcosystemService(
        ProcessRunner runner,
        CloudPartyAndSyncService cloudParty,
        OptimizedGuideImportAndPcgwService pcgw,
        Wave4SemanticMediaAndHardwareService wave4,
        FriendsAndPartyService? friendsParty = null,
        AiHybridRouterAndVisionService? aiRouter = null,
        SentryTelemetryAndUpdaterService? sentry = null)
    {
        _runner = runner;
        _cloudParty = cloudParty;
        _pcgw = pcgw;
        _wave4 = wave4;
        _aiRouter = aiRouter;
        _sentry = sentry;
        _sharedInstance = this;

        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(ccDir);
        _cfgPath = Path.Combine(ccDir, "wave5-cloud-perks-config.json");
        _hotConfigCachePath = Path.Combine(ccDir, "hot-config-cache.json");
        _localeOverridesPath = Path.Combine(ccDir, "locale-overrides.json");

        _cfg = AtomicJsonStore.ReadJsonOrDefault(_cfgPath, JsonOpts, () => new Wave5PerksConfig());
        _cfg.LocalFlagOverrides ??= new(StringComparer.OrdinalIgnoreCase);
        _cfg.IssuedFriendTokens ??= new();
        _cfg.HotConfigPollMinutes = Math.Clamp(_cfg.HotConfigPollMinutes <= 0 ? 30 : _cfg.HotConfigPollMinutes, 5, 180);
        if (string.IsNullOrWhiteSpace(_cfg.LocalHmacSigningSecret))
            _cfg.LocalHmacSigningSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

        friendsParty?.AttachScopedTokenVerifier((tok, rmId) => VerifyLocalSignedFriendToken(tok, rmId));
        NativeOnnxVocalSeparator.IsGameActiveProvider ??= () => NativeAutomationWatchersService.IsAnyGameActiveStatic;

        LoadCachedHotConfig();
        _ = GetEffectiveHotFlags();

        if (!PcProfileManager.PortableIsolatedMode)
        {
            StartHotConfigPeriodicRefreshLoop();
            // NEVER spawn interactive 1Password Desktop password popups on app startup!
            // Only auto-hydrate silently on boot if a headless zero-prompt OP_SERVICE_ACCOUNT_TOKEN is present.
            if (_cfg.OnePasswordCliEnabled && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OP_SERVICE_ACCOUNT_TOKEN")))
            {
                _ = Task.Run(async () =>
                {
                    try { await HydrateFrom1PasswordCliAsync(_bgCts.Token); } catch { }
                });
            }
        }
    }

    private void StartHotConfigPeriodicRefreshLoop()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), _bgCts.Token);
                while (!_bgCts.Token.IsCancellationRequested)
                {
                    bool shouldPoll;
                    int pollMins;
                    CancellationToken wakeToken;
                    lock (_lock)
                    {
                        shouldPoll = _cfg.HotConfigEnabled && _cfg.HotConfigMode is not ("disabled" or "local_only");
                        pollMins = Math.Clamp(_cfg.HotConfigPollMinutes, 5, 180);
                        wakeToken = _pollWakeCts.Token;
                    }

                    if (shouldPoll)
                    {
                        try { await RefreshHotConfigAsync(_bgCts.Token); } catch { }
                    }

                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(_bgCts.Token, wakeToken);
                    try
                    {
                        await Task.Delay(TimeSpan.FromMinutes(pollMins), linked.Token);
                    }
                    catch (OperationCanceledException) when (!_bgCts.Token.IsCancellationRequested)
                    {
                        // Woken early due to config update; loop immediately with updated poll interval!
                    }
                }
            }
            catch { }
        }, _bgCts.Token);
    }

    private void SignalHotConfigTimerWakeLocked()
    {
        var old = _pollWakeCts;
        _pollWakeCts = new CancellationTokenSource();
        try { old.Cancel(); old.Dispose(); } catch { }
    }

    private void SaveConfigLocked()
    {
        AtomicJsonStore.WriteText(_cfgPath, JsonSerializer.Serialize(_cfg, JsonOpts));
    }

    private string ResolveKey(string configuredVal, string opFieldName)
    {
        if (!string.IsNullOrWhiteSpace(configuredVal)) return configuredVal.Trim();
        if (_opVaultSecrets.TryGetValue(opFieldName, out var opVal) && !string.IsNullOrWhiteSpace(opVal))
            return opVal.Trim();
        return "";
    }

    private (string PrimaryRelay, string SecondaryRelay, string RoomId, string RoomToken) GetPartyRelayContext()
        => _cloudParty.GetRelayCredentials();

    // =========================================================================
    // 0. FULL MASKED STATUS, CONFIG UPDATE & 1-CLICK FACTORY RESET
    // =========================================================================
    public object GetStatus()
    {
        Wave5PerksConfig snap;
        Dictionary<string, string> remoteFlags;
        lock (_lock)
        {
            snap = JsonSerializer.Deserialize<Wave5PerksConfig>(JsonSerializer.Serialize(_cfg, JsonOpts), JsonOpts) ?? new Wave5PerksConfig();
            remoteFlags = new Dictionary<string, string>(_remoteHotFlags, StringComparer.OrdinalIgnoreCase);
        }

        string? opExe = ResolveOpCliExe();
        string? ffmpegExe = ResolveFfmpegExe();
        string? whisperExe = MobileRemoteAndVoiceAlertsService.ResolveWhisperCliExe();

        return new
        {
            ok = true,
            version = AppVersionInfo.Version,
            telemetry = new
            {
                lastTtsProviderUsed = _lastTtsProviderUsed,
                lastSttProviderUsed = _lastSttProviderUsed,
                lastExtractProviderUsed = _lastExtractProviderUsed,
                lastGpuMediaProviderUsed = _lastGpuMediaProviderUsed,
                hotConfigLastSource = _hotConfigLastSource,
                hotConfigLastSyncUtc = _hotConfigLastSyncUtc == DateTime.MinValue ? "" : _hotConfigLastSyncUtc.ToString("O"),
                opCliDetected = !string.IsNullOrEmpty(opExe),
                opDesktopInstalled = Is1PasswordDesktopInstalled(),
                opHydratedCount = _opVaultSecrets.Count,
                localFfmpegReady = !string.IsNullOrEmpty(ffmpegExe),
                localWhisperReady = !string.IsNullOrEmpty(whisperExe)
            },
            effectiveHotFlags = GetEffectiveHotFlags(),
            remoteHotFlags = remoteFlags,
            config = new
            {
                neuralTtsEnabled = snap.NeuralTtsEnabled,
                neuralTtsMode = snap.NeuralTtsMode,
                alwaysFallbackToOfflineTts = snap.AlwaysFallbackToOfflineTts,
                cartesiaEnabled = snap.CartesiaEnabled,
                hasCartesiaKey = !string.IsNullOrEmpty(ResolveKey(snap.CartesiaApiKey, "CARTESIA_API_KEY")),
                cartesiaVoiceId = snap.CartesiaVoiceId,
                cartesiaModelId = snap.CartesiaModelId,
                elevenLabsEnabled = snap.ElevenLabsEnabled,
                hasElevenLabsKey = !string.IsNullOrEmpty(ResolveKey(snap.ElevenLabsApiKey, "ELEVENLABS_API_KEY")),
                elevenLabsVoiceId = snap.ElevenLabsVoiceId,
                elevenLabsModelId = snap.ElevenLabsModelId,
                deepgramEnabled = snap.DeepgramEnabled,
                hasDeepgramKey = !string.IsNullOrEmpty(ResolveKey(snap.DeepgramApiKey, "DEEPGRAM_API_KEY")),
                deepgramTtsModel = snap.DeepgramTtsModel,

                cloudSttEnabled = snap.CloudSttEnabled,
                cloudSttMode = snap.CloudSttMode,
                alwaysFallbackToLocalWhisper = snap.AlwaysFallbackToLocalWhisper,
                groqAudioEnabled = snap.GroqAudioEnabled,
                hasGroqKey = !string.IsNullOrEmpty(ResolveKey(snap.GroqApiKey, "GROQ_API_KEY")),
                gladiaEnabled = snap.GladiaEnabled,
                hasGladiaKey = !string.IsNullOrEmpty(ResolveKey(snap.GladiaApiKey, "GLADIA_API_KEY")),

                webExtractEnabled = snap.WebExtractEnabled,
                webExtractMode = snap.WebExtractMode,
                alwaysFallbackToLocalExtractor = snap.AlwaysFallbackToLocalExtractor,
                firecrawlEnabled = snap.FirecrawlEnabled,
                hasFirecrawlKey = !string.IsNullOrEmpty(ResolveKey(snap.FirecrawlApiKey, "FIRECRAWL_API_KEY")),
                tavilyEnabled = snap.TavilyEnabled,
                hasTavilyKey = !string.IsNullOrEmpty(ResolveKey(snap.TavilyApiKey, "TAVILY_API_KEY")),
                exaEnabled = snap.ExaEnabled,
                hasExaKey = !string.IsNullOrEmpty(ResolveKey(snap.ExaApiKey, "EXA_API_KEY")),
                braveSearchEnabled = snap.BraveSearchEnabled,
                hasBraveKey = !string.IsNullOrEmpty(ResolveKey(snap.BraveApiKey, "BRAVE_API_KEY")),
                anchorBrowserEnabled = snap.AnchorBrowserEnabled,
                hasAnchorBrowserKey = !string.IsNullOrEmpty(ResolveKey(snap.AnchorBrowserApiKey, "ANCHOR_API_KEY")),
                llamaParseEnabled = snap.LlamaParseEnabled,
                hasLlamaCloudKey = !string.IsNullOrEmpty(ResolveKey(snap.LlamaCloudApiKey, "LLAMA_CLOUD_API_KEY")),
                alwaysFallbackToLocalPdfExtractor = snap.AlwaysFallbackToLocalPdfExtractor,

                liveKitSfuEnabled = snap.LiveKitSfuEnabled,
                watchPartyTopologyMode = snap.WatchPartyTopologyMode,
                sfuAutoPeerThreshold = snap.SfuAutoPeerThreshold,
                useEdgeMintedLiveKitTokens = snap.UseEdgeMintedLiveKitTokens,
                liveKitUrl = snap.LiveKitUrl,
                hasLiveKitCredentials = !string.IsNullOrEmpty(snap.LiveKitUrl)
                    && !string.IsNullOrEmpty(ResolveKey(snap.LiveKitApiKey, "LIVEKIT_API_KEY"))
                    && !string.IsNullOrEmpty(ResolveKey(snap.LiveKitApiSecret, "LIVEKIT_API_SECRET")),
                maxWatchPartyFps = snap.MaxWatchPartyFps,
                maxWatchPartyBitrateKbps = snap.MaxWatchPartyBitrateKbps,
                alwaysFallbackToP2pAndLan = snap.AlwaysFallbackToP2pAndLan,

                cloudGpuEnabled = snap.CloudGpuEnabled,
                cloudGpuMode = snap.CloudGpuMode,
                alwaysFallbackToLocalMediaTools = snap.AlwaysFallbackToLocalMediaTools,
                modalSrtWebhookUrl = snap.ModalSrtWebhookUrl,
                modalDemucsWebhookUrl = snap.ModalDemucsWebhookUrl,
                hasModalToken = !string.IsNullOrEmpty(ResolveKey(snap.ModalAuthToken, "MODAL_AUTH_TOKEN")),
                hasFalKey = !string.IsNullOrEmpty(ResolveKey(snap.FalApiKey, "FAL_API_KEY")),
                cloudGpuTimeoutSec = snap.CloudGpuTimeoutSec,

                unkeyEnabled = snap.UnkeyEnabled,
                roomTokenMode = snap.RoomTokenMode,
                hasUnkeyRootKey = !string.IsNullOrEmpty(ResolveKey(snap.UnkeyRootKey, "UNKEY_ROOT_KEY")),
                unkeyApiId = snap.UnkeyApiId,
                defaultFriendTokenTtlHours = snap.DefaultFriendTokenTtlHours,
                friendRateLimitPerMinute = snap.FriendRateLimitPerMinute,
                issuedFriendTokens = snap.IssuedFriendTokens,

                hotConfigEnabled = snap.HotConfigEnabled,
                hotConfigMode = snap.HotConfigMode,
                hasConfigCatSdkKey = !string.IsNullOrEmpty(ResolveKey(snap.ConfigCatSdkKey, "CONFIGCAT_SDK_KEY")),
                customHotConfigUrl = snap.CustomHotConfigUrl,
                hotConfigPollMinutes = snap.HotConfigPollMinutes,
                localFlagOverrides = snap.LocalFlagOverrides,

                poEditorEnabled = snap.PoEditorEnabled,
                hasPoEditorToken = !string.IsNullOrEmpty(ResolveKey(snap.PoEditorApiToken, "POEDITOR_API_TOKEN")),
                poEditorProjectId = snap.PoEditorProjectId,
                resendAlertsEnabled = snap.ResendAlertsEnabled,
                hasResendKey = !string.IsNullOrEmpty(ResolveKey(snap.ResendApiKey, "RESEND_API_KEY")),
                resendAlertToEmail = snap.ResendAlertToEmail,
                onePasswordCliEnabled = snap.OnePasswordCliEnabled,
                onePasswordVaultPrefix = snap.OnePasswordVaultPrefix
            }
        };
    }

    public object UpdateConfig(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return new { ok = false, message = "Expected JSON object." };

        static void SetBool(JsonElement b, string prop, Action<bool> setter)
        {
            if (b.TryGetProperty(prop, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
                setter(el.GetBoolean());
        }
        static void SetStr(JsonElement b, string prop, Action<string> setter, bool isSecret = false)
        {
            if (b.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
            {
                string val = (el.GetString() ?? "").Trim();
                if (isSecret && val == "••••••••") return;
                setter(val);
            }
        }
        static void SetInt(JsonElement b, string prop, int min, int max, Action<int> setter)
        {
            if (b.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v))
                setter(Math.Clamp(v, min, max));
        }

        lock (_lock)
        {
            SetBool(body, "neuralTtsEnabled", v => _cfg.NeuralTtsEnabled = v);
            SetStr(body, "neuralTtsMode", v => { if (v is "auto_cascade" or "cartesia" or "elevenlabs" or "deepgram" or "cloud_turbo_edge" or "local_only") _cfg.NeuralTtsMode = v; });
            SetBool(body, "alwaysFallbackToOfflineTts", v => _cfg.AlwaysFallbackToOfflineTts = v);
            SetBool(body, "cartesiaEnabled", v => _cfg.CartesiaEnabled = v);
            SetStr(body, "cartesiaApiKey", v => _cfg.CartesiaApiKey = v, isSecret: true);
            SetStr(body, "cartesiaVoiceId", v => { if (!string.IsNullOrEmpty(v)) _cfg.CartesiaVoiceId = v; });
            SetStr(body, "cartesiaModelId", v => { if (!string.IsNullOrEmpty(v)) _cfg.CartesiaModelId = v; });
            SetBool(body, "elevenLabsEnabled", v => _cfg.ElevenLabsEnabled = v);
            SetStr(body, "elevenLabsApiKey", v => _cfg.ElevenLabsApiKey = v, isSecret: true);
            SetStr(body, "elevenLabsVoiceId", v => { if (!string.IsNullOrEmpty(v)) _cfg.ElevenLabsVoiceId = v; });
            SetStr(body, "elevenLabsModelId", v => { if (!string.IsNullOrEmpty(v)) _cfg.ElevenLabsModelId = v; });
            SetBool(body, "deepgramEnabled", v => _cfg.DeepgramEnabled = v);
            SetStr(body, "deepgramApiKey", v => _cfg.DeepgramApiKey = v, isSecret: true);
            SetStr(body, "deepgramTtsModel", v => { if (!string.IsNullOrEmpty(v)) _cfg.DeepgramTtsModel = v; });

            SetBool(body, "cloudSttEnabled", v => _cfg.CloudSttEnabled = v);
            SetStr(body, "cloudSttMode", v => { if (v is "auto_cascade" or "deepgram" or "groq_whisper" or "gladia" or "cloud_turbo_edge" or "local_only") _cfg.CloudSttMode = v; });
            SetBool(body, "alwaysFallbackToLocalWhisper", v => _cfg.AlwaysFallbackToLocalWhisper = v);
            SetBool(body, "groqAudioEnabled", v => _cfg.GroqAudioEnabled = v);
            SetStr(body, "groqApiKey", v => _cfg.GroqApiKey = v, isSecret: true);
            SetBool(body, "gladiaEnabled", v => _cfg.GladiaEnabled = v);
            SetStr(body, "gladiaApiKey", v => _cfg.GladiaApiKey = v, isSecret: true);

            SetBool(body, "webExtractEnabled", v => _cfg.WebExtractEnabled = v);
            SetStr(body, "webExtractMode", v => { if (v is "auto_cascade" or "firecrawl" or "tavily" or "exa" or "brave" or "anchor" or "cloud_turbo_edge" or "local_only") _cfg.WebExtractMode = v; });
            SetBool(body, "alwaysFallbackToLocalExtractor", v => _cfg.AlwaysFallbackToLocalExtractor = v);
            SetBool(body, "firecrawlEnabled", v => _cfg.FirecrawlEnabled = v);
            SetStr(body, "firecrawlApiKey", v => _cfg.FirecrawlApiKey = v, isSecret: true);
            SetBool(body, "tavilyEnabled", v => _cfg.TavilyEnabled = v);
            SetStr(body, "tavilyApiKey", v => _cfg.TavilyApiKey = v, isSecret: true);
            SetBool(body, "exaEnabled", v => _cfg.ExaEnabled = v);
            SetStr(body, "exaApiKey", v => _cfg.ExaApiKey = v, isSecret: true);
            SetBool(body, "braveSearchEnabled", v => _cfg.BraveSearchEnabled = v);
            SetStr(body, "braveApiKey", v => _cfg.BraveApiKey = v, isSecret: true);
            SetBool(body, "anchorBrowserEnabled", v => _cfg.AnchorBrowserEnabled = v);
            SetStr(body, "anchorBrowserApiKey", v => _cfg.AnchorBrowserApiKey = v, isSecret: true);
            SetBool(body, "llamaParseEnabled", v => _cfg.LlamaParseEnabled = v);
            SetStr(body, "llamaCloudApiKey", v => _cfg.LlamaCloudApiKey = v, isSecret: true);
            SetBool(body, "alwaysFallbackToLocalPdfExtractor", v => _cfg.AlwaysFallbackToLocalPdfExtractor = v);

            SetBool(body, "liveKitSfuEnabled", v => _cfg.LiveKitSfuEnabled = v);
            SetStr(body, "watchPartyTopologyMode", v => { if (v is "auto_smart" or "always_livekit_sfu" or "p2p_turn_only" or "monotorrent_only" or "lan_offline_only") _cfg.WatchPartyTopologyMode = v; });
            SetInt(body, "sfuAutoPeerThreshold", 2, 12, v => _cfg.SfuAutoPeerThreshold = v);
            SetBool(body, "useEdgeMintedLiveKitTokens", v => _cfg.UseEdgeMintedLiveKitTokens = v);
            SetStr(body, "liveKitUrl", v => _cfg.LiveKitUrl = v);
            SetStr(body, "liveKitApiKey", v => _cfg.LiveKitApiKey = v, isSecret: true);
            SetStr(body, "liveKitApiSecret", v => _cfg.LiveKitApiSecret = v, isSecret: true);
            SetInt(body, "maxWatchPartyFps", 24, 120, v => _cfg.MaxWatchPartyFps = v);
            SetInt(body, "maxWatchPartyBitrateKbps", 1500, 35000, v => _cfg.MaxWatchPartyBitrateKbps = v);
            SetBool(body, "alwaysFallbackToP2pAndLan", v => _cfg.AlwaysFallbackToP2pAndLan = v);

            SetBool(body, "cloudGpuEnabled", v => _cfg.CloudGpuEnabled = v);
            SetStr(body, "cloudGpuMode", v => { if (v is "auto_cloud_then_local" or "modal" or "fal" or "groq_audio" or "cloud_turbo_edge" or "local_cpu_only") _cfg.CloudGpuMode = v; });
            SetBool(body, "alwaysFallbackToLocalMediaTools", v => _cfg.AlwaysFallbackToLocalMediaTools = v);
            SetStr(body, "modalSrtWebhookUrl", v => _cfg.ModalSrtWebhookUrl = v);
            SetStr(body, "modalDemucsWebhookUrl", v => _cfg.ModalDemucsWebhookUrl = v);
            SetStr(body, "modalAuthToken", v => _cfg.ModalAuthToken = v, isSecret: true);
            SetStr(body, "falApiKey", v => _cfg.FalApiKey = v, isSecret: true);
            SetInt(body, "cloudGpuTimeoutSec", 10, 600, v => _cfg.CloudGpuTimeoutSec = v);

            SetBool(body, "unkeyEnabled", v => _cfg.UnkeyEnabled = v);
            SetStr(body, "roomTokenMode", v => { if (v is "auto_unkey_then_local_hmac" or "unkey_cloud" or "local_hmac_only") _cfg.RoomTokenMode = v; });
            SetStr(body, "unkeyRootKey", v => _cfg.UnkeyRootKey = v, isSecret: true);
            SetStr(body, "unkeyApiId", v => _cfg.UnkeyApiId = v);
            SetInt(body, "defaultFriendTokenTtlHours", 1, 8760, v => _cfg.DefaultFriendTokenTtlHours = v);
            SetInt(body, "friendRateLimitPerMinute", 5, 1000, v => _cfg.FriendRateLimitPerMinute = v);

            SetBool(body, "hotConfigEnabled", v => _cfg.HotConfigEnabled = v);
            SetStr(body, "hotConfigMode", v => { if (v is "auto_cascade" or "configcat" or "ucc_edge" or "local_only" or "disabled") _cfg.HotConfigMode = v; });
            SetStr(body, "configCatSdkKey", v => _cfg.ConfigCatSdkKey = v, isSecret: true);
            SetStr(body, "customHotConfigUrl", v => _cfg.CustomHotConfigUrl = v);
            int prevPoll = _cfg.HotConfigPollMinutes;
            SetInt(body, "hotConfigPollMinutes", 5, 180, v => _cfg.HotConfigPollMinutes = v);
            if (_cfg.HotConfigPollMinutes != prevPoll)
                SignalHotConfigTimerWakeLocked();
            if (body.TryGetProperty("localFlagOverrides", out var lfo) && lfo.ValueKind == JsonValueKind.Object)
            {
                _cfg.LocalFlagOverrides.Clear();
                foreach (var prop in lfo.EnumerateObject())
                {
                    string val = prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? (prop.Value.GetBoolean() ? "true" : "false")
                        : (prop.Value.ToString() ?? "");
                    if (!string.IsNullOrWhiteSpace(prop.Name))
                        _cfg.LocalFlagOverrides[prop.Name.Trim()] = val;
                }
            }

            SetBool(body, "poEditorEnabled", v => _cfg.PoEditorEnabled = v);
            SetStr(body, "poEditorApiToken", v => _cfg.PoEditorApiToken = v, isSecret: true);
            SetStr(body, "poEditorProjectId", v => _cfg.PoEditorProjectId = v);
            SetBool(body, "resendAlertsEnabled", v => _cfg.ResendAlertsEnabled = v);
            SetStr(body, "resendApiKey", v => _cfg.ResendApiKey = v, isSecret: true);
            SetStr(body, "resendAlertToEmail", v => _cfg.ResendAlertToEmail = v);
            SetBool(body, "onePasswordCliEnabled", v => _cfg.OnePasswordCliEnabled = v);
            SetStr(body, "onePasswordVaultPrefix", v => { if (!string.IsNullOrEmpty(v)) _cfg.OnePasswordVaultPrefix = v; });

            SaveConfigLocked();
        }

        _ = GetEffectiveHotFlags();
        _runner.Log("Wave 5 Perks", "Saved Wave 5 Cloud Perks, SFU Watch-Party, Cloud GPU & Hot-Config settings.");
        LiveEventBus.Emit(
            category: "action_applied",
            title: "Saved Wave 5 Cloud Perks & Ecosystem Settings",
            summary: "Updated Neural TTS/STT, LiveKit SFU topology, Cloud GPU offloader & Remote Hot-Config rules.",
            severity: "success",
            refreshTargets: new[] { "wave5", "dashboard" },
            source: "Wave 5 Cloud Perks");
        return GetStatus();
    }

    public object ResetToDefaults()
    {
        lock (_lock)
        {
            var preservedTokens = _cfg.IssuedFriendTokens;
            _cfg = new Wave5PerksConfig { IssuedFriendTokens = preservedTokens };
            SignalHotConfigTimerWakeLocked();
            SaveConfigLocked();
        }
        _ = GetEffectiveHotFlags();
        LiveEventBus.Emit(
            category: "action_applied",
            title: "Reset Wave 5 Cloud Perks to Factory Defaults",
            summary: "Restored default multi-tier cloud & offline fallback configuration (preserved issued friend tokens).",
            severity: "info",
            refreshTargets: new[] { "wave5" },
            source: "Wave 5 Cloud Perks");
        return GetStatus();
    }

    // =========================================================================
    // 1A. STREAMING NEURAL VOICE TTS CASCADE (CARTESIA -> ELEVENLABS -> DEEPGRAM -> EDGE -> LOCAL FALLBACK)
    // =========================================================================
    public Task<(byte[]? Mp3Bytes, string ProviderUsed)> TrySynthesizeCloudNeuralTtsMp3Async(
        string text,
        string lang2,
        CancellationToken ct = default) =>
        TrySynthesizeCloudNeuralTtsMp3Async(text, lang2, 1, ct);

    public async Task<(byte[]? Mp3Bytes, string ProviderUsed)> TrySynthesizeCloudNeuralTtsMp3Async(
        string text,
        string lang2,
        int ttsRate,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, "empty");

        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;
        if (!snap.NeuralTtsEnabled || snap.NeuralTtsMode == "local_only")
        {
            _lastTtsProviderUsed = "local_fallback_configured";
            return (null, "local_only");
        }

        string cleanText = text.Trim();
        if (cleanText.Length > 1100) cleanText = cleanText[..1100];
        string lang = string.IsNullOrWhiteSpace(lang2) ? "en" : lang2.Trim().ToLowerInvariant();
        string mode = snap.NeuralTtsMode;
        int clampedRate = Math.Clamp(ttsRate, -5, 5);
        double speedFactor = clampedRate is 0 or 1
            ? 1.0
            : Math.Round(Math.Clamp(1.0 + ((clampedRate > 1 ? clampedRate - 1 : clampedRate) * 0.08), 0.65, 1.4), 2);
        string cartesiaSpeedLabel = clampedRate <= -4 ? "slowest"
            : (clampedRate <= -2 ? "slow"
                : (clampedRate >= 4 ? "fastest"
                    : (clampedRate >= 2 ? "fast" : "normal")));

        // 1. Cartesia Sonic-3.6 (<90ms streaming neural MP3)
        string cartKey = ResolveKey(snap.CartesiaApiKey, "CARTESIA_API_KEY");
        if (snap.CartesiaEnabled && (mode is "auto_cascade" or "cartesia") && !string.IsNullOrEmpty(cartKey))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.cartesia.ai/tts/bytes");
                req.Headers.TryAddWithoutValidation("X-API-Key", cartKey);
                req.Headers.TryAddWithoutValidation("Cartesia-Version", "2024-06-10");
                object voiceObj = cartesiaSpeedLabel == "normal"
                    ? new { mode = "id", id = snap.CartesiaVoiceId }
                    : new { mode = "id", id = snap.CartesiaVoiceId, __experimental_controls = new { speed = cartesiaSpeedLabel } };
                var body = new
                {
                    model_id = string.IsNullOrWhiteSpace(snap.CartesiaModelId) ? "sonic-3.6" : snap.CartesiaModelId,
                    transcript = cleanText,
                    voice = voiceObj,
                    language = lang is "en" or "tr" or "de" or "fr" or "es" ? lang : "en",
                    output_format = new { container = "mp3", bit_rate = 128000, sample_rate = 44100 }
                };
                req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    byte[] mp3 = await resp.Content.ReadAsByteArrayAsync(cts.Token);
                    if (mp3.Length > 256)
                    {
                        _lastTtsProviderUsed = "cartesia-sonic-3.6";
                        return (mp3, "cartesia-sonic-3.6");
                    }
                }
            }
            catch { }
        }

        // 2. ElevenLabs v4 Turbo (Multilingual EN/TR/DE)
        string elKey = ResolveKey(snap.ElevenLabsApiKey, "ELEVENLABS_API_KEY");
        if (snap.ElevenLabsEnabled && (mode is "auto_cascade" or "elevenlabs") && !string.IsNullOrEmpty(elKey))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(6));
                string vid = string.IsNullOrWhiteSpace(snap.ElevenLabsVoiceId) ? "JBFqnCBsd6RMkjVDRZzb" : snap.ElevenLabsVoiceId.Trim();
                using var req = new HttpRequestMessage(HttpMethod.Post, $"https://api.elevenlabs.io/v1/text-to-speech/{Uri.EscapeDataString(vid)}");
                req.Headers.TryAddWithoutValidation("xi-api-key", elKey);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("audio/mpeg"));
                object body = Math.Abs(speedFactor - 1.0) > 0.01
                    ? new
                    {
                        text = cleanText,
                        model_id = string.IsNullOrWhiteSpace(snap.ElevenLabsModelId) ? "eleven_v4_turbo" : snap.ElevenLabsModelId,
                        voice_settings = new { stability = 0.5, similarity_boost = 0.75, speed = Math.Clamp(speedFactor, 0.7, 1.2) }
                    }
                    : new
                    {
                        text = cleanText,
                        model_id = string.IsNullOrWhiteSpace(snap.ElevenLabsModelId) ? "eleven_v4_turbo" : snap.ElevenLabsModelId
                    };
                req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    byte[] mp3 = await resp.Content.ReadAsByteArrayAsync(cts.Token);
                    if (mp3.Length > 256)
                    {
                        _lastTtsProviderUsed = "elevenlabs-v4-turbo";
                        return (mp3, "elevenlabs-v4-turbo");
                    }
                }
            }
            catch { }
        }

        // 3. Deepgram Aura-2
        string dgKey = ResolveKey(snap.DeepgramApiKey, "DEEPGRAM_API_KEY");
        if (snap.DeepgramEnabled && (mode is "auto_cascade" or "deepgram") && !string.IsNullOrEmpty(dgKey) && lang == "en")
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                string mdl = string.IsNullOrWhiteSpace(snap.DeepgramTtsModel) ? "aura-2-thalia-en" : snap.DeepgramTtsModel.Trim();
                using var req = new HttpRequestMessage(HttpMethod.Post, $"https://api.deepgram.com/v1/speak?model={Uri.EscapeDataString(mdl)}&encoding=mp3");
                req.Headers.TryAddWithoutValidation("Authorization", $"Token {dgKey}");
                req.Content = new StringContent(JsonSerializer.Serialize(new { text = cleanText }), Encoding.UTF8, "application/json");
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    byte[] mp3 = await resp.Content.ReadAsByteArrayAsync(cts.Token);
                    if (mp3.Length > 256)
                    {
                        _lastTtsProviderUsed = "deepgram-aura-2";
                        return (mp3, "deepgram-aura-2");
                    }
                }
            }
            catch { }
        }

        // 4. UCC Edge Cloud Turbo (/turbo/tts — zero raw API keys in client ZIP!)
        if (mode is "auto_cascade" or "cloud_turbo_edge")
        {
            var (primary, secondary, roomId, roomTok) = GetPartyRelayContext();
            if (!string.IsNullOrWhiteSpace(roomTok))
            {
                foreach (var relay in new[] { primary, secondary }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                {
                    try
                    {
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        cts.CancelAfter(TimeSpan.FromSeconds(5));
                        using var req = new HttpRequestMessage(HttpMethod.Post, $"{relay}/api/room/{Uri.EscapeDataString(roomId)}/turbo/tts");
                        req.Headers.TryAddWithoutValidation("X-Room-Token", roomTok);
                        req.Content = new StringContent(JsonSerializer.Serialize(new { text = cleanText, lang, rate = clampedRate, speed = speedFactor }), Encoding.UTF8, "application/json");
                        using var resp = await SharedHttp.SendAsync(req, cts.Token);
                        if (resp.IsSuccessStatusCode && resp.Content.Headers.ContentType?.MediaType?.Contains("audio", StringComparison.OrdinalIgnoreCase) == true)
                        {
                            byte[] mp3 = await resp.Content.ReadAsByteArrayAsync(cts.Token);
                            if (mp3.Length > 256)
                            {
                                string edgeProv = resp.Headers.TryGetValues("X-Tts-Provider", out var pv) ? (pv.FirstOrDefault() ?? "edge-tts") : "edge-tts";
                                _lastTtsProviderUsed = edgeProv;
                                return (mp3, edgeProv);
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        if (!snap.AlwaysFallbackToOfflineTts)
        {
            _lastTtsProviderUsed = "cloud_tts_failed_fallback_disabled";
            return (null, "cloud_failed_no_fallback");
        }

        // Automatic Fallback -> caller runs Free Neural Translate MP3 -> 100% Offline Windows SAPI5!
        _lastTtsProviderUsed = "local_neural_or_sapi_fallback";
        return (null, "local_fallback");
    }

    // =========================================================================
    // 1B. DIRECT ULTRA-FAST CLOUD STT CASCADE (DEEPGRAM / GROQ WHISPER / GLADIA -> EDGE -> LOCAL WHISPER)
    // =========================================================================
    public async Task<(bool Ok, string Transcript, string Provider)> TryTranscribeDirectCloudSttAsync(
        string wavPath,
        string lang,
        CancellationToken ct = default)
    {
        if (!File.Exists(wavPath)) return (false, "", "missing_file");

        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;
        if (!snap.CloudSttEnabled || snap.CloudSttMode == "local_only")
            return (false, "", "local_only");

        byte[] wavBytes = await File.ReadAllBytesAsync(wavPath, ct);
        if (wavBytes.Length < 512 || wavBytes.Length > 18_000_000) return (false, "", "size_out_of_range");
        string cleanLang = (lang ?? "auto").Trim().ToLowerInvariant();
        string mode = snap.CloudSttMode;

        // 1. Direct Deepgram Nova-3
        string dgKey = ResolveKey(snap.DeepgramApiKey, "DEEPGRAM_API_KEY");
        if (snap.DeepgramEnabled && (mode is "auto_cascade" or "deepgram") && !string.IsNullOrEmpty(dgKey))
        {
            try
            {
                string q = cleanLang != "auto" && cleanLang.Length == 2 ? $"model=nova-3&smart_format=true&language={cleanLang}" : "model=nova-3&smart_format=true&detect_language=true";
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                using var req = new HttpRequestMessage(HttpMethod.Post, $"https://api.deepgram.com/v1/listen?{q}");
                req.Headers.TryAddWithoutValidation("Authorization", $"Token {dgKey}");
                req.Content = new ByteArrayContent(wavBytes);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                    string tr = doc.RootElement.GetProperty("results").GetProperty("channels")[0].GetProperty("alternatives")[0].GetProperty("transcript").GetString() ?? "";
                    if (!string.IsNullOrWhiteSpace(tr))
                    {
                        _lastSttProviderUsed = "deepgram-nova-3-direct";
                        return (true, tr.Trim(), "deepgram-nova-3");
                    }
                }
            }
            catch { }
        }

        // 2. Direct Groq Whisper-Large-v3-Turbo
        string groqKey = ResolveKey(snap.GroqApiKey, "GROQ_API_KEY");
        if (snap.GroqAudioEnabled && (mode is "auto_cascade" or "groq_whisper") && !string.IsNullOrEmpty(groqKey))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                using var form = new MultipartFormDataContent();
                var fileContent = new ByteArrayContent(wavBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(fileContent, "file", "speech.wav");
                form.Add(new StringContent("whisper-large-v3-turbo"), "model");
                if (cleanLang != "auto" && cleanLang.Length == 2)
                    form.Add(new StringContent(cleanLang), "language");

                using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/audio/transcriptions") { Content = form };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", groqKey);
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                    string tr = doc.RootElement.TryGetProperty("text", out var te) ? (te.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(tr))
                    {
                        _lastSttProviderUsed = "groq-whisper-large-v3-turbo";
                        return (true, tr.Trim(), "groq-whisper-large-v3-turbo");
                    }
                }
            }
            catch { }
        }

        // 3. Direct Gladia v2 Pre-Recorded STT (POST /v2/upload -> POST /v2/pre-recorded -> poll result_url up to 25s)
        string gladiaKey = ResolveKey(snap.GladiaApiKey, "GLADIA_API_KEY");
        if (snap.GladiaEnabled && (mode is "auto_cascade" or "gladia") && !string.IsNullOrEmpty(gladiaKey))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(25));

                using var uploadForm = new MultipartFormDataContent();
                var audioPart = new ByteArrayContent(wavBytes);
                audioPart.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                uploadForm.Add(audioPart, "audio", "speech.wav");

                using var upReq = new HttpRequestMessage(HttpMethod.Post, "https://api.gladia.io/v2/upload") { Content = uploadForm };
                upReq.Headers.TryAddWithoutValidation("x-gladia-key", gladiaKey);
                using var upResp = await SharedHttp.SendAsync(upReq, cts.Token);
                if (upResp.IsSuccessStatusCode)
                {
                    using var upDoc = JsonDocument.Parse(await upResp.Content.ReadAsStringAsync(cts.Token));
                    string audioUrl = upDoc.RootElement.TryGetProperty("audio_url", out var auEl) ? (auEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(audioUrl))
                    {
                        object preBody = (cleanLang != "auto" && cleanLang.Length == 2)
                            ? new { audio_url = audioUrl, language_config = new { languages = new[] { cleanLang }, code_switching = false } }
                            : new { audio_url = audioUrl };

                        using var preReq = new HttpRequestMessage(HttpMethod.Post, "https://api.gladia.io/v2/pre-recorded")
                        {
                            Content = new StringContent(JsonSerializer.Serialize(preBody), Encoding.UTF8, "application/json")
                        };
                        preReq.Headers.TryAddWithoutValidation("x-gladia-key", gladiaKey);
                        using var preResp = await SharedHttp.SendAsync(preReq, cts.Token);
                        if (preResp.IsSuccessStatusCode)
                        {
                            using var preDoc = JsonDocument.Parse(await preResp.Content.ReadAsStringAsync(cts.Token));
                            string resultUrl = preDoc.RootElement.TryGetProperty("result_url", out var ruEl) ? (ruEl.GetString() ?? "") : "";
                            if (!string.IsNullOrWhiteSpace(resultUrl))
                            {
                                var sw = Stopwatch.StartNew();
                                while (sw.Elapsed.TotalSeconds < 24.5 && !cts.Token.IsCancellationRequested)
                                {
                                    await Task.Delay(700, cts.Token);
                                    using var pollReq = new HttpRequestMessage(HttpMethod.Get, resultUrl);
                                    pollReq.Headers.TryAddWithoutValidation("x-gladia-key", gladiaKey);
                                    using var pollResp = await SharedHttp.SendAsync(pollReq, cts.Token);
                                    if (!pollResp.IsSuccessStatusCode) break;

                                    using var pollDoc = JsonDocument.Parse(await pollResp.Content.ReadAsStringAsync(cts.Token));
                                    string st = pollDoc.RootElement.TryGetProperty("status", out var stEl) ? (stEl.GetString() ?? "") : "";
                                    if (st.Equals("done", StringComparison.OrdinalIgnoreCase))
                                    {
                                        string tr = "";
                                        if (pollDoc.RootElement.TryGetProperty("result", out var resEl) &&
                                            resEl.TryGetProperty("transcription", out var trObj))
                                        {
                                            if (trObj.TryGetProperty("full_transcript", out var ftEl))
                                                tr = ftEl.GetString() ?? "";
                                            if (string.IsNullOrWhiteSpace(tr) && trObj.TryGetProperty("utterances", out var uttArr) && uttArr.ValueKind == JsonValueKind.Array)
                                            {
                                                tr = string.Join(" ", uttArr.EnumerateArray()
                                                    .Select(u => u.TryGetProperty("text", out var ut) ? (ut.GetString() ?? "").Trim() : "")
                                                    .Where(s => !string.IsNullOrEmpty(s)));
                                            }
                                        }
                                        if (!string.IsNullOrWhiteSpace(tr))
                                        {
                                            _lastSttProviderUsed = "gladia-v2";
                                            return (true, tr.Trim(), "gladia-v2");
                                        }
                                        break;
                                    }
                                    if (st.Equals("error", StringComparison.OrdinalIgnoreCase))
                                        break;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        if (!snap.AlwaysFallbackToLocalWhisper)
        {
            _lastSttProviderUsed = "cloud_stt_failed_fallback_disabled";
            return (false, "", $"cloud_stt_unavailable ({mode})");
        }

        return (false, "", "fallback_to_edge_or_local");
    }

    // =========================================================================
    // 1C. BOT-PROOF STRUCTURED WEB, PCGAMINGWIKI & PATCH-NOTES EXTRACTOR
    // Cascade: Firecrawl -> Tavily -> Exa -> UCC Edge Zero-Key Reader -> Local PCGW API & Offline HTML/Markdown Parser
    // =========================================================================
    public async Task<object> ExtractCleanGuideOrPatchNotesAsync(
        string urlOrQuery,
        string? gameName = null,
        bool importToOptimizer = false,
        CancellationToken ct = default)
    {
        string input = (urlOrQuery ?? "").Trim();
        if (string.IsNullOrWhiteSpace(input) && !string.IsNullOrWhiteSpace(gameName))
            input = $"{gameName.Trim()} optimized graphics settings PCGamingWiki";
        if (string.IsNullOrWhiteSpace(input))
            return new { ok = false, message = "Provide a URL or search query / game title." };

        bool isUrl = Uri.TryCreate(input, UriKind.Absolute, out var parsedUri)
                     && (parsedUri.Scheme == Uri.UriSchemeHttp || parsedUri.Scheme == Uri.UriSchemeHttps);

        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;

        string markdown = "";
        string providerUsed = "";
        var attempted = new List<string>();

        if (snap.WebExtractEnabled && snap.WebExtractMode != "local_only")
        {
            string mode = snap.WebExtractMode;

            // 1. Firecrawl (/v1/scrape clean Markdown)
            string fcKey = ResolveKey(snap.FirecrawlApiKey, "FIRECRAWL_API_KEY");
            if (isUrl && snap.FirecrawlEnabled && (mode is "auto_cascade" or "firecrawl") && !string.IsNullOrEmpty(fcKey))
            {
                attempted.Add("firecrawl");
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(12));
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.firecrawl.dev/v1/scrape");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", fcKey);
                    req.Content = new StringContent(JsonSerializer.Serialize(new { url = input, formats = new[] { "markdown" }, onlyMainContent = true }), Encoding.UTF8, "application/json");
                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                        if (doc.RootElement.TryGetProperty("data", out var d) && d.TryGetProperty("markdown", out var mdEl))
                            markdown = (mdEl.GetString() ?? "").Trim();
                        if (!string.IsNullOrWhiteSpace(markdown)) providerUsed = "firecrawl";
                    }
                }
                catch { }
            }

            // 2. Tavily (/extract for URLs, /search for queries)
            string tvKey = ResolveKey(snap.TavilyApiKey, "TAVILY_API_KEY");
            if (string.IsNullOrEmpty(markdown) && snap.TavilyEnabled && (mode is "auto_cascade" or "tavily") && !string.IsNullOrEmpty(tvKey))
            {
                attempted.Add("tavily");
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(10));
                    if (isUrl)
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.tavily.com/extract");
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tvKey);
                        req.Content = new StringContent(JsonSerializer.Serialize(new { urls = new[] { input } }), Encoding.UTF8, "application/json");
                        using var resp = await SharedHttp.SendAsync(req, cts.Token);
                        if (resp.IsSuccessStatusCode)
                        {
                            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                            if (doc.RootElement.TryGetProperty("results", out var rs) && rs.GetArrayLength() > 0 && rs[0].TryGetProperty("raw_content", out var rc))
                                markdown = (rc.GetString() ?? "").Trim();
                            if (!string.IsNullOrWhiteSpace(markdown)) providerUsed = "tavily-extract";
                        }
                    }
                    else
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.tavily.com/search");
                        req.Content = new StringContent(JsonSerializer.Serialize(new { api_key = tvKey, query = input, include_answer = true, max_results = 5 }), Encoding.UTF8, "application/json");
                        using var resp = await SharedHttp.SendAsync(req, cts.Token);
                        if (resp.IsSuccessStatusCode)
                        {
                            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                            var sb = new StringBuilder();
                            if (doc.RootElement.TryGetProperty("answer", out var ans) && !string.IsNullOrWhiteSpace(ans.GetString()))
                                sb.AppendLine($"## Answer\n{ans.GetString()}\n");
                            if (doc.RootElement.TryGetProperty("results", out var rs))
                            {
                                foreach (var item in rs.EnumerateArray())
                                {
                                    string t = item.TryGetProperty("title", out var te) ? (te.GetString() ?? "") : "";
                                    string u = item.TryGetProperty("url", out var ue) ? (ue.GetString() ?? "") : "";
                                    string c = item.TryGetProperty("content", out var ce) ? (ce.GetString() ?? "") : "";
                                    sb.AppendLine($"### {t}\n{u}\n{c}\n");
                                }
                            }
                            markdown = sb.ToString().Trim();
                            if (!string.IsNullOrWhiteSpace(markdown)) providerUsed = "tavily-search";
                        }
                    }
                }
                catch { }
            }

            // 3. Exa Neural Contents / Search
            string exaKey = ResolveKey(snap.ExaApiKey, "EXA_API_KEY");
            if (string.IsNullOrEmpty(markdown) && snap.ExaEnabled && (mode is "auto_cascade" or "exa") && !string.IsNullOrEmpty(exaKey))
            {
                attempted.Add("exa");
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(10));
                    string ep = isUrl ? "https://api.exa.ai/contents" : "https://api.exa.ai/search";
                    object payload = isUrl
                        ? new { urls = new[] { input }, text = true }
                        : new { query = input, numResults = 5, contents = new { text = true } };
                    using var req = new HttpRequestMessage(HttpMethod.Post, ep);
                    req.Headers.TryAddWithoutValidation("x-api-key", exaKey);
                    req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                        if (doc.RootElement.TryGetProperty("results", out var rs))
                        {
                            var sb = new StringBuilder();
                            foreach (var r in rs.EnumerateArray())
                            {
                                string t = r.TryGetProperty("title", out var te) ? (te.GetString() ?? "") : "";
                                string u = r.TryGetProperty("url", out var ue) ? (ue.GetString() ?? "") : "";
                                string txt = r.TryGetProperty("text", out var tx) ? (tx.GetString() ?? "") : "";
                                if (txt.Length > 4500) txt = txt[..4500];
                                sb.AppendLine($"### {t}\n{u}\n{txt}\n");
                            }
                            markdown = sb.ToString().Trim();
                            if (!string.IsNullOrWhiteSpace(markdown)) providerUsed = "exa";
                        }
                    }
                }
                catch { }
            }

            // 3B. Direct Local Brave Search API (GET https://api.search.brave.com/res/v1/web/search?q=...)
            string braveKey = ResolveKey(snap.BraveApiKey, "BRAVE_API_KEY");
            if (string.IsNullOrEmpty(markdown) && snap.BraveSearchEnabled && (mode is "auto_cascade" or "brave") && !string.IsNullOrEmpty(braveKey))
            {
                attempted.Add("brave");
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(8));
                    string braveUrl = $"https://api.search.brave.com/res/v1/web/search?q={Uri.EscapeDataString(input)}&count=6";
                    using var req = new HttpRequestMessage(HttpMethod.Get, braveUrl);
                    req.Headers.TryAddWithoutValidation("X-Subscription-Token", braveKey);
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                        if (doc.RootElement.TryGetProperty("web", out var webObj) &&
                            webObj.TryGetProperty("results", out var rs) &&
                            rs.ValueKind == JsonValueKind.Array)
                        {
                            var sb = new StringBuilder();
                            foreach (var r in rs.EnumerateArray())
                            {
                                string t = r.TryGetProperty("title", out var te) ? (te.GetString() ?? "") : "";
                                string u = r.TryGetProperty("url", out var ue) ? (ue.GetString() ?? "") : "";
                                string desc = r.TryGetProperty("description", out var de) ? (de.GetString() ?? "") : "";
                                if (string.IsNullOrWhiteSpace(t) && string.IsNullOrWhiteSpace(u)) continue;
                                sb.AppendLine($"### {t}\n{u}\n{desc}");
                                if (r.TryGetProperty("extra_snippets", out var exArr) && exArr.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (var sn in exArr.EnumerateArray().Take(3))
                                    {
                                        string snTxt = (sn.GetString() ?? "").Trim();
                                        if (!string.IsNullOrEmpty(snTxt)) sb.AppendLine($"- {snTxt}");
                                    }
                                }
                                sb.AppendLine();
                            }
                            markdown = sb.ToString().Trim();
                            if (!string.IsNullOrWhiteSpace(markdown)) providerUsed = "brave-search";
                        }
                    }
                }
                catch { }
            }

            // 3C. Direct Anchor Browser Headless JS-Rendered Webpage Fetch (Tier-4 Anti-Bot SPA Fallback)
            string anchorKey = ResolveKey(snap.AnchorBrowserApiKey, "ANCHOR_API_KEY");
            if (string.IsNullOrEmpty(markdown) && isUrl && parsedUri != null && !parsedUri.IsLoopback
                && snap.AnchorBrowserEnabled && (mode is "auto_cascade" or "anchor") && !string.IsNullOrEmpty(anchorKey))
            {
                attempted.Add("anchor_browser");
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(14));
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anchorbrowser.io/v1/tools/fetch-webpage");
                    req.Headers.TryAddWithoutValidation("anchor-api-key", anchorKey);
                    req.Content = new StringContent(JsonSerializer.Serialize(new { url = input, format = "markdown" }), Encoding.UTF8, "application/json");
                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        string raw = (await resp.Content.ReadAsStringAsync(cts.Token)).Trim();
                        if (raw.StartsWith("{", StringComparison.Ordinal))
                        {
                            using var doc = JsonDocument.Parse(raw);
                            var root = doc.RootElement;
                            if (root.TryGetProperty("data", out var dEl) && dEl.ValueKind == JsonValueKind.Object)
                            {
                                markdown = dEl.TryGetProperty("markdown", out var m1) ? (m1.GetString() ?? "").Trim()
                                    : (dEl.TryGetProperty("content", out var c1) ? (c1.GetString() ?? "").Trim() : "");
                            }
                            else
                            {
                                markdown = root.TryGetProperty("markdown", out var m2) ? (m2.GetString() ?? "").Trim()
                                    : (root.TryGetProperty("content", out var c2) ? (c2.GetString() ?? "").Trim() : "");
                            }
                        }
                        else
                        {
                            markdown = raw;
                        }
                        if (!string.IsNullOrWhiteSpace(markdown)) providerUsed = "anchor-browser-headless";
                    }
                }
                catch { }
            }

            // 4. UCC Edge Cloud Turbo (/turbo/extract — Zero-Key Reader + Edge Firecrawl/Tavily/Exa/Anchor)
            if (string.IsNullOrEmpty(markdown) && (mode is "auto_cascade" or "cloud_turbo_edge") && CurrentEffectiveHotFlags.EnableCloudTurboExtract)
            {
                attempted.Add("ucc_edge_turbo");
                var (primary, secondary, roomId, roomTok) = GetPartyRelayContext();
                if (!string.IsNullOrWhiteSpace(roomTok))
                {
                    foreach (var relay in new[] { primary, secondary }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                    {
                        try
                        {
                            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            cts.CancelAfter(TimeSpan.FromSeconds(10));
                            using var req = new HttpRequestMessage(HttpMethod.Post, $"{relay}/api/room/{Uri.EscapeDataString(roomId)}/turbo/extract");
                            req.Headers.TryAddWithoutValidation("X-Room-Token", roomTok);
                            req.Content = new StringContent(JsonSerializer.Serialize(new { url = isUrl ? input : "", query = isUrl ? "" : input }), Encoding.UTF8, "application/json");
                            using var resp = await SharedHttp.SendAsync(req, cts.Token);
                            if (resp.IsSuccessStatusCode)
                            {
                                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                                if (doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True &&
                                    doc.RootElement.TryGetProperty("markdown", out var mdEl))
                                {
                                    markdown = (mdEl.GetString() ?? "").Trim();
                                    providerUsed = doc.RootElement.TryGetProperty("provider", out var pe) ? (pe.GetString() ?? "ucc-edge") : "ucc-edge";
                                    if (!string.IsNullOrWhiteSpace(markdown)) break;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
        }

        // 5. 100% LOCAL FALLBACK: Official PCGamingWiki MediaWiki JSON API + Direct Local HTML-to-Markdown Converter!
        if (string.IsNullOrEmpty(markdown) && (snap.AlwaysFallbackToLocalExtractor || !snap.WebExtractEnabled || snap.WebExtractMode == "local_only"))
        {
            attempted.Add("local_fallback_extractor");
            if (isUrl && parsedUri != null && !parsedUri.IsLoopback)
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(10));
                    using var req = new HttpRequestMessage(HttpMethod.Get, input);
                    req.Headers.TryAddWithoutValidation("User-Agent", AppVersionInfo.BrowserUserAgent);
                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        string html = await resp.Content.ReadAsStringAsync(cts.Token);
                        markdown = ConvertHtmlToCleanMarkdownLocal(html, input);
                        if (!string.IsNullOrWhiteSpace(markdown))
                            providerUsed = "local_html_markdown_fallback";
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(markdown))
            {
                string lookupGame = !string.IsNullOrWhiteSpace(gameName)
                    ? gameName.Trim()
                    : Regex.Replace(input, @"(?i)\b(optimized|graphics|settings|pcgamingwiki|patch\s*notes|guide)\b", " ").Trim();
                if (!string.IsNullOrWhiteSpace(lookupGame))
                {
                    var pcgwRes = await _pcgw.FetchPcgwInfoAsync(lookupGame);
                    var node = JsonSerializer.SerializeToNode(pcgwRes);
                    if (node?["ok"]?.GetValue<bool>() == true)
                    {
                        markdown = $"# {node["title"]} — PCGamingWiki Official Specs\n" +
                                   $"- URL: {node["url"]}\n" +
                                   $"- Engine: {node["engine"]}\n" +
                                   $"- APIs: {node["apis"]}\n" +
                                   $"- HDR: {node["hdr"]} | Ultrawide: {node["ultrawide"]} | High FPS: {node["highFps"]}\n";
                        providerUsed = "local_pcgamingwiki_api_fallback";
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(markdown))
        {
            return new
            {
                ok = false,
                attempted,
                message = "Could not extract remote content (offline or unreachable) — paste guide text directly into Game Studio -> Import Guide for 100% offline parsing."
            };
        }

        if (markdown.Length > 24000) markdown = markdown[..24000];
        _lastExtractProviderUsed = providerUsed;

        object? importedGuide = null;
        if (importToOptimizer && !string.IsNullOrWhiteSpace(gameName))
        {
            try
            {
                importedGuide = _pcgw.ImportOptimizedGuide(gameName.Trim(), markdown, $"Wave 5 ({providerUsed})");
            }
            catch { }
        }

        return new
        {
            ok = true,
            provider = providerUsed,
            usedLocalFallback = providerUsed.StartsWith("local_", StringComparison.OrdinalIgnoreCase),
            attempted,
            markdownLength = markdown.Length,
            markdown,
            importedGuide
        };
    }

    public static string ConvertHtmlToCleanMarkdownLocal(string html, string sourceUrl = "")
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        string s = Regex.Replace(html, @"<(script|style|noscript|nav|footer|svg)\b[^>]*>[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<h1\b[^>]*>([\s\S]*?)</h1>", "\n# $1\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<h2\b[^>]*>([\s\S]*?)</h2>", "\n## $1\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<h3\b[^>]*>([\s\S]*?)</h3>", "\n### $1\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<li\b[^>]*>([\s\S]*?)</li>", "\n- $1", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"</tr>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<t[dh]\b[^>]*>([\s\S]*?)</t[dh]>", " | $1 ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<(br|p|div)\b[^>]*>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<[^>]+>", " ");
        s = WebUtility.HtmlDecode(s);
        s = Regex.Replace(s, @"[ \t]+", " ");
        s = Regex.Replace(s, @"\n{3,}", "\n\n").Trim();
        if (s.Length > 24000) s = s[..24000];
        return string.IsNullOrWhiteSpace(sourceUrl) ? s : $"Source: {sourceUrl}\n\n{s}";
    }

    // =========================================================================
    // 1D. LLAMAPARSE CLOUD PDF MANUAL & TABLE OCR + 100% OFFLINE LOCAL PDF FALLBACK
    // =========================================================================
    public async Task<object> ExtractPdfManualOrGuideMarkdownAsync(
        string pdfPath,
        string? gameName = null,
        bool importToOptimizer = false,
        CancellationToken ct = default)
    {
        string cleanPath = (pdfPath ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(cleanPath) || !File.Exists(cleanPath))
            return new { ok = false, message = "PDF file not found on disk." };

        var fi = new FileInfo(cleanPath);
        if (fi.Length < 64 || fi.Length > 25_000_000)
            return new { ok = false, message = "PDF file must be between 64 bytes and 25 MB." };

        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;

        byte[] pdfBytes = await File.ReadAllBytesAsync(cleanPath, ct);
        string markdown = "";
        string providerUsed = "";
        var attempted = new List<string>();

        if (snap.LlamaParseEnabled && snap.WebExtractMode != "local_only")
        {
            // Tier 1: Direct LlamaParse Cloud API (Global -> EU failover)
            string llamaKey = ResolveKey(snap.LlamaCloudApiKey, "LLAMA_CLOUD_API_KEY");
            if (!string.IsNullOrEmpty(llamaKey))
            {
                attempted.Add("llamaparse_direct");
                foreach (var baseUrl in new[] { "https://api.cloud.llamaindex.ai", "https://api.cloud.eu.llamaindex.ai" })
                {
                    try
                    {
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        cts.CancelAfter(TimeSpan.FromSeconds(30));
                        using var form = new MultipartFormDataContent();
                        var pdfPart = new ByteArrayContent(pdfBytes);
                        pdfPart.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                        form.Add(pdfPart, "file", Path.GetFileName(cleanPath));

                        using var upReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/parsing/upload") { Content = form };
                        upReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", llamaKey);
                        using var upResp = await SharedHttp.SendAsync(upReq, cts.Token);
                        if ((int)upResp.StatusCode is 401 or 403) continue;
                        if (!upResp.IsSuccessStatusCode) break;

                        using var upDoc = JsonDocument.Parse(await upResp.Content.ReadAsStringAsync(cts.Token));
                        string jobId = upDoc.RootElement.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "").Trim() : "";
                        if (string.IsNullOrEmpty(jobId)) break;

                        var sw = Stopwatch.StartNew();
                        while (sw.Elapsed.TotalSeconds < 26 && !cts.Token.IsCancellationRequested)
                        {
                            await Task.Delay(850, cts.Token);
                            using var stReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/parsing/job/{Uri.EscapeDataString(jobId)}");
                            stReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", llamaKey);
                            using var stResp = await SharedHttp.SendAsync(stReq, cts.Token);
                            if (!stResp.IsSuccessStatusCode) break;
                            using var stDoc = JsonDocument.Parse(await stResp.Content.ReadAsStringAsync(cts.Token));
                            string st = stDoc.RootElement.TryGetProperty("status", out var stEl) ? (stEl.GetString() ?? "").ToUpperInvariant() : "";
                            if (st == "SUCCESS")
                            {
                                using var mdReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/parsing/job/{Uri.EscapeDataString(jobId)}/result/markdown");
                                mdReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", llamaKey);
                                using var mdResp = await SharedHttp.SendAsync(mdReq, cts.Token);
                                if (mdResp.IsSuccessStatusCode)
                                {
                                    using var mdDoc = JsonDocument.Parse(await mdResp.Content.ReadAsStringAsync(cts.Token));
                                    markdown = mdDoc.RootElement.TryGetProperty("markdown", out var mEl) ? (mEl.GetString() ?? "").Trim() : "";
                                    if (!string.IsNullOrWhiteSpace(markdown)) providerUsed = "llamaparse-direct-ocr";
                                }
                                break;
                            }
                            if (st is "ERROR" or "CANCELED") break;
                        }
                        if (!string.IsNullOrWhiteSpace(markdown)) break;
                    }
                    catch { }
                }
            }

            // Tier 2: Zero-Key UCC Edge Proxy (/turbo/ocr-pdf on ucc.zuhal.dev -> friends need zero keys!)
            if (string.IsNullOrEmpty(markdown) && pdfBytes.Length <= 16_000_000 && CurrentEffectiveHotFlags.EnableCloudTurboExtract)
            {
                attempted.Add("ucc_edge_llamaparse");
                var (primary, secondary, roomId, roomTok) = GetPartyRelayContext();
                if (!string.IsNullOrWhiteSpace(roomTok))
                {
                    foreach (var relay in new[] { primary, secondary }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                    {
                        try
                        {
                            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            cts.CancelAfter(TimeSpan.FromSeconds(28));
                            using var req = new HttpRequestMessage(HttpMethod.Post, $"{relay}/api/room/{Uri.EscapeDataString(roomId)}/turbo/ocr-pdf");
                            req.Headers.TryAddWithoutValidation("X-Room-Token", roomTok);
                            req.Headers.TryAddWithoutValidation("X-File-Name", Path.GetFileNameWithoutExtension(cleanPath));
                            req.Content = new ByteArrayContent(pdfBytes);
                            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                            using var resp = await SharedHttp.SendAsync(req, cts.Token);
                            if (resp.IsSuccessStatusCode)
                            {
                                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                                if (doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True &&
                                    doc.RootElement.TryGetProperty("markdown", out var mdEl))
                                {
                                    markdown = (mdEl.GetString() ?? "").Trim();
                                    providerUsed = doc.RootElement.TryGetProperty("provider", out var pEl) ? (pEl.GetString() ?? "ucc-edge-llamaparse") : "ucc-edge-llamaparse";
                                    if (!string.IsNullOrWhiteSpace(markdown)) break;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
        }

        // Tier 3: 100% Offline Local C# PDF Stream Text Extractor Fallback (Zero Internet / Zero Dependencies)
        if (string.IsNullOrEmpty(markdown) && (snap.AlwaysFallbackToLocalPdfExtractor || !snap.LlamaParseEnabled || snap.WebExtractMode == "local_only"))
        {
            attempted.Add("local_offline_pdf_parser");
            markdown = ExtractTextFromPdfOffline(pdfBytes, Path.GetFileName(cleanPath));
            if (!string.IsNullOrWhiteSpace(markdown))
                providerUsed = "local_offline_pdf_parser";
        }

        if (string.IsNullOrWhiteSpace(markdown))
        {
            return new
            {
                ok = false,
                attempted,
                message = "PDF appears to be a scanned image-only document and cloud OCR was unreachable/disabled."
            };
        }

        if (markdown.Length > 28000) markdown = markdown[..28000];
        _lastExtractProviderUsed = providerUsed;

        object? importedGuide = null;
        if (importToOptimizer && !string.IsNullOrWhiteSpace(gameName))
        {
            try { importedGuide = _pcgw.ImportOptimizedGuide(gameName.Trim(), markdown, $"Wave 5 PDF ({providerUsed})"); } catch { }
        }

        return new
        {
            ok = true,
            provider = providerUsed,
            usedLocalFallback = providerUsed.StartsWith("local_", StringComparison.OrdinalIgnoreCase),
            attempted,
            markdownLength = markdown.Length,
            markdown,
            importedGuide
        };
    }

    public static string ExtractTextFromPdfOffline(byte[] pdfBytes, string fileName = "document.pdf")
    {
        if (pdfBytes == null || pdfBytes.Length < 16) return "";
        string rawLatin1 = Encoding.Latin1.GetString(pdfBytes);
        var chunks = new List<string>();

        static void ParsePdfTextOperators(string content, List<string> acc)
        {
            foreach (Match bt in Regex.Matches(content, @"BT\b([\s\S]*?)\bET", RegexOptions.CultureInvariant))
            {
                var lineSb = new StringBuilder();
                foreach (Match tok in Regex.Matches(bt.Groups[1].Value, @"\((?:\\.|[^\\)])*\)|<[0-9A-Fa-f\s]{2,}>|\bT[dD*]\b"))
                {
                    string v = tok.Value;
                    if (v.StartsWith("(", StringComparison.Ordinal) && v.EndsWith(")", StringComparison.Ordinal))
                    {
                        string inner = v[1..^1]
                            .Replace("\\n", "\n")
                            .Replace("\\r", " ")
                            .Replace("\\t", " ")
                            .Replace("\\(", "(")
                            .Replace("\\)", ")")
                            .Replace("\\\\", "\\");
                        lineSb.Append(inner);
                    }
                    else if (v.StartsWith("<", StringComparison.Ordinal) && v.EndsWith(">", StringComparison.Ordinal))
                    {
                        string hex = Regex.Replace(v[1..^1], @"\s+", "");
                        if (hex.Length >= 4 && hex.StartsWith("FEFF", StringComparison.OrdinalIgnoreCase) && hex.Length % 4 == 0)
                        {
                            byte[] utf16 = Convert.FromHexString(hex[4..]);
                            lineSb.Append(Encoding.BigEndianUnicode.GetString(utf16));
                        }
                        else if (hex.Length >= 2 && hex.Length % 2 == 0)
                        {
                            byte[] b = Convert.FromHexString(hex);
                            lineSb.Append(Encoding.Latin1.GetString(b));
                        }
                    }
                    else
                    {
                        lineSb.Append('\n');
                    }
                }
                string cleaned = Regex.Replace(lineSb.ToString(), @"[^\u0009\u000A\u0020-\u007E\u00A0-\u024F]", " ");
                cleaned = Regex.Replace(cleaned, @"[ \t]{2,}", " ").Trim();
                if (!string.IsNullOrWhiteSpace(cleaned)) acc.Add(cleaned);
            }
        }

        // 1. Parse any uncompressed BT...ET blocks directly
        ParsePdfTextOperators(rawLatin1, chunks);

        // 2. Decompress FlateDecode zlib streams
        foreach (Match sm in Regex.Matches(rawLatin1, @"stream\r?\n", RegexOptions.CultureInvariant))
        {
            int start = sm.Index + sm.Length;
            int end = rawLatin1.IndexOf("endstream", start, StringComparison.Ordinal);
            if (end <= start || end - start > 4_000_000) continue;
            int len = end - start;
            while (len > 0 && (pdfBytes[start + len - 1] == '\n' || pdfBytes[start + len - 1] == '\r')) len--;
            if (len < 6) continue;

            try
            {
                using var ms = new MemoryStream(pdfBytes, start, len);
                using var z = new ZLibStream(ms, CompressionMode.Decompress);
                using var outMs = new MemoryStream();
                z.CopyTo(outMs);
                string inflated = Encoding.Latin1.GetString(outMs.ToArray());
                ParsePdfTextOperators(inflated, chunks);
            }
            catch { }
        }

        if (chunks.Count == 0) return "";
        string body = string.Join("\n", chunks);
        body = Regex.Replace(body, @"\n{3,}", "\n\n").Trim();
        if (string.IsNullOrWhiteSpace(body)) return "";
        return $"# {fileName} (Offline Local PDF Extract)\n\n{body}";
    }

    // =========================================================================
    // 2A. MULTI-FRIEND WATCH-PARTY SFU STUDIO (LIVEKIT SFU -> CLOUDFLARE TURN -> P2P -> MONOTORRENT -> LAN)
    // =========================================================================
    public static string MintLocalLiveKitJwt(
        string apiKey,
        string apiSecret,
        string roomName,
        string identity,
        string displayName,
        int ttlSeconds = 21600)
    {
        static string B64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string headerJson = JsonSerializer.Serialize(new { alg = "HS256", typ = "JWT" });
        var payloadObj = new Dictionary<string, object>
        {
            ["iss"] = apiKey,
            ["sub"] = identity,
            ["name"] = string.IsNullOrWhiteSpace(displayName) ? identity : displayName,
            ["nbf"] = now - 10,
            ["exp"] = now + Math.Clamp(ttlSeconds, 300, 86400),
            ["video"] = new
            {
                roomJoin = true,
                room = roomName,
                canPublish = true,
                canSubscribe = true,
                canPublishData = true
            }
        };
        string payloadJson = JsonSerializer.Serialize(payloadObj);
        string unsigned = $"{B64Url(Encoding.UTF8.GetBytes(headerJson))}.{B64Url(Encoding.UTF8.GetBytes(payloadJson))}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(apiSecret));
        byte[] sig = hmac.ComputeHash(Encoding.UTF8.GetBytes(unsigned));
        return $"{unsigned}.{B64Url(sig)}";
    }

    public async Task<object> ResolveOptimalWatchPartySessionAsync(
        int expectedPeers,
        string nickname = "Host",
        CancellationToken ct = default)
    {
        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;

        int peers = Math.Clamp(expectedPeers, 1, 24);
        string mode = snap.WatchPartyTopologyMode;
        var fallbackChain = new List<string>
        {
            "1. LiveKit Cloud WebRTC SFU (1 Host Upload -> 3–10+ Viewers + Spatial Voice)",
            "2. Cloudflare Realtime TURN over TLS 443 (CGNAT-Proof P2P WebRTC)",
            "3. Direct STUN P2P WebRTC (<40 ms Low-Latency)",
            "4. Private Room Sequential MonoTorrent Swarm -> Local mpv HDR",
            "5. 100% Offline LAN / Tailscale Direct TCP (:47890)"
        };

        if (mode == "lan_offline_only")
        {
            return new
            {
                ok = true,
                selectedTopology = "lan_offline_p2p",
                peerCount = peers,
                sfuAvailable = false,
                sfuUsed = false,
                fallbackChain,
                message = "Configured for 100% Offline LAN / Tailscale P2P (:47890) — zero internet or cloud required."
            };
        }

        if (mode == "monotorrent_only")
        {
            return new
            {
                ok = true,
                selectedTopology = "monotorrent_sequential_mpv",
                peerCount = peers,
                sfuAvailable = false,
                sfuUsed = false,
                fallbackChain,
                message = "Configured for Bitrate-Perfect Sequential Private MonoTorrent Swarm -> mpv (<40 ms JSON-IPC sync)."
            };
        }

        int effectiveThreshold = snap.SfuAutoPeerThreshold != 3
            ? snap.SfuAutoPeerThreshold
            : CurrentEffectiveHotFlags.PreferLiveKitSfuAbovePeers;
        bool wantSfu = snap.LiveKitSfuEnabled && (mode == "always_livekit_sfu" || (mode == "auto_smart" && peers >= effectiveThreshold));
        var (primary, secondary, roomId, roomTok) = GetPartyRelayContext();
        string peerIdentity = "ucc_" + Guid.NewGuid().ToString("N")[..8];

        if (wantSfu)
        {
            // Path A: Local LiveKit Cloud API key/secret configured on host
            string lkUrl = (snap.LiveKitUrl ?? "").Trim();
            string lkKey = ResolveKey(snap.LiveKitApiKey, "LIVEKIT_API_KEY");
            string lkSec = ResolveKey(snap.LiveKitApiSecret, "LIVEKIT_API_SECRET");
            if (!string.IsNullOrEmpty(lkUrl) && !string.IsNullOrEmpty(lkKey) && !string.IsNullOrEmpty(lkSec))
            {
                string jwt = MintLocalLiveKitJwt(lkKey, lkSec, $"ucc_{roomId}", peerIdentity, nickname);
                return new
                {
                    ok = true,
                    selectedTopology = "livekit_cloud_sfu",
                    sfuAvailable = true,
                    sfuUsed = true,
                    tokenSource = "local_hmac_jwt",
                    livekitUrl = lkUrl,
                    roomName = $"ucc_{roomId}",
                    token = jwt,
                    maxFps = snap.MaxWatchPartyFps,
                    maxBitrateKbps = snap.MaxWatchPartyBitrateKbps,
                    peerCount = peers,
                    fallbackChain,
                    message = $"LiveKit Cloud SFU active for {peers} peers (Host uploads 1 stream @ {snap.MaxWatchPartyFps} FPS; SFU fans out to all friends!)."
                };
            }

            // Path B: Edge-minted LiveKit SFU token via ucc.zuhal.dev (zero secrets on client!)
            if (snap.UseEdgeMintedLiveKitTokens && !string.IsNullOrWhiteSpace(roomTok))
            {
                foreach (var relay in new[] { primary, secondary }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                {
                    try
                    {
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        cts.CancelAfter(TimeSpan.FromSeconds(5));
                        using var req = new HttpRequestMessage(HttpMethod.Post, $"{relay}/api/room/{Uri.EscapeDataString(roomId)}/livekit-token");
                        req.Headers.TryAddWithoutValidation("X-Room-Token", roomTok);
                        req.Content = new StringContent(JsonSerializer.Serialize(new { peerId = peerIdentity, nickname, peerCount = peers }), Encoding.UTF8, "application/json");
                        using var resp = await SharedHttp.SendAsync(req, cts.Token);
                        if (resp.IsSuccessStatusCode)
                        {
                            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                            if (doc.RootElement.TryGetProperty("sfuAvailable", out var sfuEl) && sfuEl.ValueKind == JsonValueKind.True)
                            {
                                return new
                                {
                                    ok = true,
                                    selectedTopology = "livekit_cloud_sfu",
                                    sfuAvailable = true,
                                    sfuUsed = true,
                                    tokenSource = "ucc_edge_relay",
                                    livekitUrl = doc.RootElement.GetProperty("livekitUrl").GetString(),
                                    roomName = doc.RootElement.GetProperty("roomName").GetString(),
                                    token = doc.RootElement.GetProperty("token").GetString(),
                                    maxFps = snap.MaxWatchPartyFps,
                                    maxBitrateKbps = snap.MaxWatchPartyBitrateKbps,
                                    peerCount = peers,
                                    fallbackChain,
                                    message = $"Edge-minted LiveKit Cloud SFU ready for {peers} friends!"
                                };
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        if (!snap.AlwaysFallbackToP2pAndLan && (mode == "always_livekit_sfu" || wantSfu))
        {
            return new
            {
                ok = false,
                selectedTopology = "none",
                sfuAvailable = false,
                sfuUsed = false,
                fallbackDisabled = true,
                peerCount = peers,
                maxFps = snap.MaxWatchPartyFps,
                maxBitrateKbps = snap.MaxWatchPartyBitrateKbps,
                fallbackChain,
                message = !snap.LiveKitSfuEnabled
                    ? "Watch Party topology is set to 'always_livekit_sfu', LiveKit SFU is toggled OFF, and P2P/LAN fallback is disabled."
                    : "LiveKit Cloud SFU is unconfigured or unreachable, and fallback to P2P / TURN / LAN is disabled."
            };
        }

        // Automatic Fallback -> Built-in Cloudflare TURN TLS 443 WebRTC + Sequential MonoTorrent Swarm + Offline LAN!
        string fallbackTopology = peers >= 4 ? "monotorrent_sequential_plus_turn_voice" : "p2p_cloudflare_turn_tls443";
        return new
        {
            ok = true,
            selectedTopology = fallbackTopology,
            sfuAvailable = false,
            sfuUsed = false,
            peerCount = peers,
            maxFps = snap.MaxWatchPartyFps,
            maxBitrateKbps = snap.MaxWatchPartyBitrateKbps,
            fallbackChain,
            message = peers >= 4
                ? $"Auto-selected Hybrid Sequential Private Swarm + Cloudflare TURN TLS 443 Voice for {peers} friends (zero host upload bottleneck; add LiveKit keys anytime to enable 1-upload WebRTC SFU video)."
                : $"Auto-selected Low-Latency WebRTC over Cloudflare TURN TLS 443 for {peers} peers (CGNAT-proof + 100% offline LAN fallback armed)."
        };
    }

    // =========================================================================
    // 2B. SERVERLESS CLOUD GPU TURBO MEDIA OFFLOADER + 100% OFFLINE LOCAL FALLBACKS
    //   - Fast Movie .SRT Subtitles: Modal GPU Webhook -> Groq Whisper Turbo -> Offline Local whisper-cli.exe
    //   - Karaoke Instrumental Track: Modal Demucs GPU -> Offline Local FFmpeg Center-Vocal Phase-Cancellation
    // =========================================================================
    public async Task<object> RunTurboSubtitleGenerationAsync(
        string mediaPath,
        string? lang = "auto",
        int? audioStreamIndex = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
            return new { ok = false, message = "Media file not found on disk." };

        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;

        string cleanLang = string.IsNullOrWhiteSpace(lang) ? "auto" : lang.Trim().ToLowerInvariant();
        string mode = snap.CloudGpuMode;

        if (snap.CloudGpuEnabled && mode != "local_cpu_only")
        {
            string? ffmpeg = ResolveFfmpegExe();
            string modalUrl = (snap.ModalSrtWebhookUrl ?? "").Trim();
            string modalTok = ResolveKey(snap.ModalAuthToken, "MODAL_AUTH_TOKEN");
            string falKey = ResolveKey(snap.FalApiKey, "FAL_API_KEY");
            string groqKey = ResolveKey(snap.GroqApiKey, "GROQ_API_KEY");
            var (primaryRelay, secondaryRelay, partyRoomId, partyRoomTok) = GetPartyRelayContext();
            bool hasEdgeSrtRoute = !string.IsNullOrWhiteSpace(partyRoomTok)
                && (mode is "auto_cloud_then_local" or "cloud_turbo_edge" or "groq_audio");

            if (!string.IsNullOrEmpty(ffmpeg) && (!string.IsNullOrEmpty(modalUrl) || !string.IsNullOrEmpty(falKey) || !string.IsNullOrEmpty(groqKey) || hasEdgeSrtRoute))
            {
                string tmpMp3 = Path.Combine(Path.GetTempPath(), $"ucc_gpu_stt_{Guid.NewGuid():N}.mp3");
                try
                {
                    string mapArg = audioStreamIndex.HasValue ? $"0:a:{Math.Max(0, audioStreamIndex.Value)}" : "0:a:0";
                    // 20 kbps 16 kHz mono fits a full 2.6-hour feature film under 24 MB with full Whisper speech fidelity
                    var ffRes = await _runner.RunProcessAsync(
                        ffmpeg,
                        new[] { "-y", "-i", mediaPath, "-vn", "-map", mapArg, "-ac", "1", "-ar", "16000", "-b:a", "20k", tmpMp3 },
                        timeoutMs: 180_000);
                    if (ffRes.ExitCode == 0 && File.Exists(tmpMp3) && new FileInfo(tmpMp3).Length > 23_800_000)
                    {
                        // 3+ hour epic film: re-pack at 14 kbps mono speech so it still fits cleanly in a single <24 MB Cloud GPU upload
                        await _runner.RunProcessAsync(
                            ffmpeg,
                            new[] { "-y", "-i", mediaPath, "-vn", "-map", mapArg, "-ac", "1", "-ar", "16000", "-b:a", "14k", tmpMp3 },
                            timeoutMs: 180_000);
                    }

                    if (ffRes.ExitCode == 0 && File.Exists(tmpMp3))
                    {
                        long mp3Len = new FileInfo(tmpMp3).Length;

                        // 1. Modal Serverless GPU Whisper-Large-v3 Webhook
                        if ((mode is "auto_cloud_then_local" or "modal") && !string.IsNullOrEmpty(modalUrl) && mp3Len > 512)
                        {
                            try
                            {
                                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                cts.CancelAfter(TimeSpan.FromSeconds(snap.CloudGpuTimeoutSec));
                                byte[] audioBytes = await File.ReadAllBytesAsync(tmpMp3, cts.Token);
                                using var req = new HttpRequestMessage(HttpMethod.Post, modalUrl);
                                if (!string.IsNullOrEmpty(modalTok))
                                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", modalTok);
                                req.Headers.TryAddWithoutValidation("X-Audio-Lang", cleanLang);
                                req.Content = new ByteArrayContent(audioBytes);
                                req.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
                                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                                if (resp.IsSuccessStatusCode)
                                {
                                    string srtText = await resp.Content.ReadAsStringAsync(cts.Token);
                                    if (srtText.TrimStart().StartsWith("{", StringComparison.Ordinal))
                                    {
                                        using var doc = JsonDocument.Parse(srtText);
                                        srtText = doc.RootElement.TryGetProperty("srt", out var se) ? (se.GetString() ?? "") : "";
                                    }
                                    if (srtText.Contains("-->", StringComparison.Ordinal))
                                    {
                                        string outSrt = await CinemaAndSystemService.SaveGeneratedSubtitleAsync(mediaPath, cleanLang, srtText);
                                        _lastGpuMediaProviderUsed = "modal-serverless-gpu-whisper-v3";
                                        LiveEventBus.Emit(
                                            category: "action_applied",
                                            title: $"Generated .SRT Subtitles: {Path.GetFileName(outSrt)}",
                                            summary: $"Transcribed via Modal Serverless GPU Whisper-v3 ({cleanLang}).",
                                            severity: "success",
                                            source: "Wave 5 Cloud GPU");
                                        return new { ok = true, provider = "modal-serverless-gpu", usedLocalFallback = false, srtPath = outSrt, message = $"Generated .SRT via Modal Serverless GPU -> {Path.GetFileName(outSrt)}" };
                                    }
                                }
                            }
                            catch { }
                        }

                        // 2. fal.ai Cloud GPU Wizper (Whisper v3 Large Turbo — POST https://fal.run/fal-ai/wizper)
                        if ((mode is "auto_cloud_then_local" or "fal") && !string.IsNullOrEmpty(falKey) && mp3Len > 512 && mp3Len <= 20_000_000)
                        {
                            try
                            {
                                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                cts.CancelAfter(TimeSpan.FromSeconds(snap.CloudGpuTimeoutSec));
                                byte[] audioBytes = await File.ReadAllBytesAsync(tmpMp3, cts.Token);
                                string dataUri = $"data:audio/mpeg;base64,{Convert.ToBase64String(audioBytes)}";
                                var falPayload = new Dictionary<string, object>
                                {
                                    ["audio_url"] = dataUri,
                                    ["task"] = "transcribe",
                                    ["chunk_level"] = "segment",
                                    ["version"] = "3"
                                };
                                if (cleanLang != "auto" && cleanLang.Length == 2)
                                    falPayload["language"] = cleanLang;

                                using var req = new HttpRequestMessage(HttpMethod.Post, "https://fal.run/fal-ai/wizper")
                                {
                                    Content = new StringContent(JsonSerializer.Serialize(falPayload), Encoding.UTF8, "application/json")
                                };
                                req.Headers.TryAddWithoutValidation("Authorization", $"Key {falKey}");
                                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                                if (resp.IsSuccessStatusCode)
                                {
                                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                                    string srt = BuildSrtFromFalWizperJson(doc.RootElement);
                                    if (srt.Contains("-->", StringComparison.Ordinal))
                                    {
                                        string outSrt = await CinemaAndSystemService.SaveGeneratedSubtitleAsync(mediaPath, cleanLang, srt);
                                        _lastGpuMediaProviderUsed = "fal-ai-wizper-gpu";
                                        LiveEventBus.Emit(
                                            category: "action_applied",
                                            title: $"Generated .SRT Subtitles: {Path.GetFileName(outSrt)}",
                                            summary: $"Transcribed via fal.ai Cloud GPU Wizper ({cleanLang}).",
                                            severity: "success",
                                            source: "Wave 5 Cloud GPU");
                                        return new { ok = true, provider = "fal-ai-wizper", usedLocalFallback = false, srtPath = outSrt, message = $"Generated .SRT via fal.ai Cloud GPU Wizper -> {Path.GetFileName(outSrt)}" };
                                    }
                                }
                            }
                            catch { }
                        }

                        // 3. Groq Cloud LPU Whisper-Large-v3-Turbo (verbose_json segments -> .SRT!)
                        if ((mode is "auto_cloud_then_local" or "groq_audio") && !string.IsNullOrEmpty(groqKey) && mp3Len > 512 && mp3Len <= 24_000_000)
                        {
                            try
                            {
                                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                cts.CancelAfter(TimeSpan.FromSeconds(snap.CloudGpuTimeoutSec));
                                using var form = new MultipartFormDataContent();
                                var fc = new ByteArrayContent(await File.ReadAllBytesAsync(tmpMp3, cts.Token));
                                fc.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
                                form.Add(fc, "file", "track.mp3");
                                form.Add(new StringContent("whisper-large-v3-turbo"), "model");
                                form.Add(new StringContent("verbose_json"), "response_format");
                                if (cleanLang != "auto" && cleanLang.Length == 2)
                                    form.Add(new StringContent(cleanLang), "language");

                                using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/audio/transcriptions") { Content = form };
                                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", groqKey);
                                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                                if (resp.IsSuccessStatusCode)
                                {
                                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                                    string srt = BuildSrtFromVerboseWhisperJson(doc.RootElement);
                                    if (srt.Contains("-->", StringComparison.Ordinal))
                                    {
                                        string outSrt = await CinemaAndSystemService.SaveGeneratedSubtitleAsync(mediaPath, cleanLang, srt);
                                        _lastGpuMediaProviderUsed = "groq-lpu-whisper-large-v3-turbo";
                                        LiveEventBus.Emit(
                                            category: "action_applied",
                                            title: $"Generated .SRT Subtitles: {Path.GetFileName(outSrt)}",
                                            summary: $"Transcribed in seconds via Groq LPU Whisper-v3-Turbo ({cleanLang}).",
                                            severity: "success",
                                            source: "Wave 5 Cloud GPU");
                                        return new { ok = true, provider = "groq-lpu-whisper-v3-turbo", usedLocalFallback = false, srtPath = outSrt, message = $"Generated .SRT in seconds via Groq LPU Whisper-v3-Turbo -> {Path.GetFileName(outSrt)}" };
                                    }
                                }
                            }
                            catch { }
                        }

                        // 3B. Zero-Key UCC Edge Cloud Turbo .SRT (ucc.zuhal.dev -> Groq LPU / Workers AI Whisper-v3-Turbo; works for all friends!)
                        if (hasEdgeSrtRoute && mp3Len > 512 && mp3Len <= 24_200_000)
                        {
                            byte[] edgeAudioBytes = await File.ReadAllBytesAsync(tmpMp3, ct);
                            foreach (var relay in new[] { primaryRelay, secondaryRelay }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                            {
                                try
                                {
                                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                    cts.CancelAfter(TimeSpan.FromSeconds(snap.CloudGpuTimeoutSec));
                                    using var req = new HttpRequestMessage(HttpMethod.Post, $"{relay}/api/room/{Uri.EscapeDataString(partyRoomId)}/turbo/srt");
                                    req.Headers.TryAddWithoutValidation("X-Room-Token", partyRoomTok);
                                    req.Headers.TryAddWithoutValidation("X-Audio-Lang", cleanLang);
                                    req.Content = new ByteArrayContent(edgeAudioBytes);
                                    req.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
                                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                                    if (!resp.IsSuccessStatusCode) continue;

                                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                                    if (doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True &&
                                        doc.RootElement.TryGetProperty("srt", out var srtEl))
                                    {
                                        string srt = (srtEl.GetString() ?? "").Trim();
                                        if (srt.Contains("-->", StringComparison.Ordinal))
                                        {
                                            string prov = doc.RootElement.TryGetProperty("provider", out var pEl) ? (pEl.GetString() ?? "ucc-edge-whisper-v3-turbo") : "ucc-edge-whisper-v3-turbo";
                                            string outSrt = await CinemaAndSystemService.SaveGeneratedSubtitleAsync(mediaPath, cleanLang, srt);
                                            _lastGpuMediaProviderUsed = prov;
                                            LiveEventBus.Emit(
                                                category: "action_applied",
                                                title: $"Generated .SRT Subtitles: {Path.GetFileName(outSrt)}",
                                                summary: $"Transcribed in seconds via {prov} ({cleanLang}).",
                                                severity: "success",
                                                source: "Wave 5 Cloud Turbo");
                                            return new { ok = true, provider = prov, usedLocalFallback = false, srtPath = outSrt, message = $"Generated .SRT in seconds via {prov} -> {Path.GetFileName(outSrt)}" };
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                }
                finally
                {
                    try { if (File.Exists(tmpMp3)) File.Delete(tmpMp3); } catch { }
                }
            }
        }

        if (!snap.AlwaysFallbackToLocalMediaTools && mode != "local_cpu_only")
        {
            _lastGpuMediaProviderUsed = "cloud_gpu_unavailable_fallback_disabled";
            return new
            {
                ok = false,
                provider = "none",
                usedLocalFallback = false,
                fallbackDisabled = true,
                cloudGpuAvailable = false,
                message = !snap.CloudGpuEnabled
                    ? "Cloud GPU media offloader is toggled OFF and local CPU Whisper/FFmpeg fallback is disabled."
                    : "Cloud GPU subtitle endpoint unavailable or unconfigured, and local CPU whisper-cli.exe fallback is disabled."
            };
        }

        // 4. 100% OFFLINE LOCAL FALLBACK -> Local whisper-cli.exe (ggml-base.bin)
        _lastGpuMediaProviderUsed = "local-offline-whisper-cpp";
        var localRes = await _wave4.GenerateOfflineWhisperSrtAsync(mediaPath, cleanLang, audioStreamIndex, ct);
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Offline Whisper .SRT Finished: {Path.GetFileName(mediaPath)}",
            summary: $"Processed subtitles locally via offline whisper-cli ({cleanLang}).",
            severity: "success",
            source: "Wave 5 Local Fallback");
        return localRes;
    }

    public Task<object> SeparateKaraokeStemAsync(string audioPath, CancellationToken ct = default) =>
        GenerateKaraokeInstrumentalTrackAsync(audioPath, ct);

    public async Task<KaraokeStemOutcome> EvaluateKaraokeInstrumentalOutcomeAsync(string audioPath, CancellationToken ct = default)
    {
        _ = await GenerateKaraokeInstrumentalTrackAsync(audioPath, ct);
        return GetLastKaraokeStemOutcome();
    }

    public async Task<object> GenerateKaraokeInstrumentalTrackAsync(string audioPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
        {
            var missingOutcome = RecordKaraokeStemOutcome(new KaraokeStemFailure("Audio file not found on disk.", FallbackDisabled: false));
            return new { ok = false, outcomeSummary = CSharp15DomainUnionFormatters.FormatKaraokeOutcome(missingOutcome), message = "Audio file not found on disk." };
        }

        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;

        string dir = Path.GetDirectoryName(audioPath)!;
        string stem = Path.GetFileNameWithoutExtension(audioPath);
        string outPath = Path.Combine(dir, $"{stem}.instrumental.mp3");
        string? ffmpeg = ResolveFfmpegExe();

        // 1A. Optional Modal Serverless GPU Demucs 4-Stem Separation
        string modalDemucs = (snap.ModalDemucsWebhookUrl ?? "").Trim();
        string modalTok = ResolveKey(snap.ModalAuthToken, "MODAL_AUTH_TOKEN");
        if (snap.CloudGpuEnabled && snap.CloudGpuMode is "auto_cloud_then_local" or "modal" && !string.IsNullOrEmpty(modalDemucs))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(snap.CloudGpuTimeoutSec));
                using var req = new HttpRequestMessage(HttpMethod.Post, modalDemucs);
                if (!string.IsNullOrEmpty(modalTok))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", modalTok);
                req.Content = new ByteArrayContent(await File.ReadAllBytesAsync(audioPath, cts.Token));
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    byte[] instBytes = await resp.Content.ReadAsByteArrayAsync(cts.Token);
                    if (instBytes.Length > 4096)
                    {
                        await File.WriteAllBytesAsync(outPath, instBytes, ct);
                        _lastGpuMediaProviderUsed = "modal-demucs-gpu";
                        var modalOutcome = RecordKaraokeStemOutcome(new CloudGpuStemHit("modal-demucs-gpu", outPath, instBytes.Length));
                        LiveEventBus.Emit(
                            category: "action_applied",
                            title: $"Created Karaoke Instrumental: {Path.GetFileName(outPath)}",
                            summary: "Separated neural Demucs stems via Modal Serverless GPU.",
                            severity: "success",
                            source: "Wave 5 Cloud GPU");
                        return new
                        {
                            ok = true,
                            provider = "modal-demucs-gpu",
                            usedLocalFallback = false,
                            instrumentalPath = outPath,
                            outcomeSummary = CSharp15DomainUnionFormatters.FormatKaraokeOutcome(modalOutcome),
                            message = $"Created neural Demucs karaoke instrumental -> {Path.GetFileName(outPath)}"
                        };
                    }
                }
            }
            catch { }
        }

        // 1B. Optional fal.ai Cloud GPU Demucs (POST https://fal.run/fal-ai/demucs)
        string falKey = ResolveKey(snap.FalApiKey, "FAL_API_KEY");
        if (snap.CloudGpuEnabled && (snap.CloudGpuMode is "auto_cloud_then_local" or "fal") && !string.IsNullOrEmpty(falKey))
        {
            string? tempUploadMp3 = null;
            var tempStemFiles = new List<string>();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(snap.CloudGpuTimeoutSec));

                string uploadSourcePath = audioPath;
                string uploadMime = Path.GetExtension(audioPath).ToLowerInvariant() switch
                {
                    ".mp3" => "audio/mpeg",
                    ".wav" => "audio/wav",
                    ".flac" => "audio/flac",
                    ".ogg" => "audio/ogg",
                    ".m4a" or ".mp4" => "audio/mp4",
                    _ => "audio/mpeg"
                };

                if (new FileInfo(audioPath).Length > 15_000_000 && !string.IsNullOrEmpty(ffmpeg))
                {
                    tempUploadMp3 = Path.Combine(Path.GetTempPath(), $"ucc_fal_demucs_in_{Guid.NewGuid():N}.mp3");
                    var conv = await _runner.RunProcessAsync(
                        ffmpeg,
                        new[] { "-y", "-i", audioPath, "-vn", "-b:a", "192k", tempUploadMp3 },
                        timeoutMs: 120_000);
                    if (conv.ExitCode == 0 && File.Exists(tempUploadMp3))
                    {
                        uploadSourcePath = tempUploadMp3;
                        uploadMime = "audio/mpeg";
                    }
                }

                byte[] srcBytes = await File.ReadAllBytesAsync(uploadSourcePath, cts.Token);
                if (srcBytes.Length <= 22_000_000)
                {
                    string dataUri = $"data:{uploadMime};base64,{Convert.ToBase64String(srcBytes)}";
                    var demucsBody = new
                    {
                        audio_url = dataUri,
                        model = "htdemucs",
                        output_format = "mp3"
                    };

                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://fal.run/fal-ai/demucs")
                    {
                        Content = new StringContent(JsonSerializer.Serialize(demucsBody), Encoding.UTF8, "application/json")
                    };
                    req.Headers.TryAddWithoutValidation("Authorization", $"Key {falKey}");
                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                        var root = doc.RootElement;

                        static string ExtractStemUrl(JsonElement parent, string key)
                        {
                            if (!parent.TryGetProperty(key, out var el)) return "";
                            if (el.ValueKind == JsonValueKind.String) return (el.GetString() ?? "").Trim();
                            if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("url", out var uEl))
                                return (uEl.GetString() ?? "").Trim();
                            return "";
                        }

                        string directInstUrl = FirstNonEmptyStr(
                            ExtractStemUrl(root, "accompaniment"),
                            ExtractStemUrl(root, "instrumental"),
                            ExtractStemUrl(root, "no_vocals"),
                            ExtractStemUrl(root, "music"));

                        bool savedInstrumental = false;
                        if (!string.IsNullOrEmpty(directInstUrl))
                        {
                            byte[] dlBytes = await SharedHttp.GetByteArrayAsync(directInstUrl, cts.Token);
                            if (dlBytes.Length > 4096)
                            {
                                if (!directInstUrl.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(ffmpeg))
                                {
                                    string tmpRaw = Path.Combine(Path.GetTempPath(), $"ucc_fal_inst_{Guid.NewGuid():N}.wav");
                                    tempStemFiles.Add(tmpRaw);
                                    await File.WriteAllBytesAsync(tmpRaw, dlBytes, cts.Token);
                                    var enc = await _runner.RunProcessAsync(ffmpeg, new[] { "-y", "-i", tmpRaw, "-b:a", "256k", outPath }, timeoutMs: 90_000);
                                    savedInstrumental = enc.ExitCode == 0 && File.Exists(outPath);
                                }
                                if (!savedInstrumental)
                                {
                                    await File.WriteAllBytesAsync(outPath, dlBytes, cts.Token);
                                    savedInstrumental = true;
                                }
                            }
                        }
                        else
                        {
                            var stemUrls = new[] { ExtractStemUrl(root, "other"), ExtractStemUrl(root, "drums"), ExtractStemUrl(root, "bass") }
                                .Where(u => !string.IsNullOrEmpty(u))
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .ToList();

                            if (stemUrls.Count > 0)
                            {
                                foreach (var su in stemUrls)
                                {
                                    byte[] sb = await SharedHttp.GetByteArrayAsync(su, cts.Token);
                                    if (sb.Length > 1024)
                                    {
                                        string sf = Path.Combine(Path.GetTempPath(), $"ucc_fal_stem_{Guid.NewGuid():N}.mp3");
                                        await File.WriteAllBytesAsync(sf, sb, cts.Token);
                                        tempStemFiles.Add(sf);
                                    }
                                }

                                if (tempStemFiles.Count == 1 || string.IsNullOrEmpty(ffmpeg))
                                {
                                    if (tempStemFiles.Count > 0)
                                    {
                                        File.Copy(tempStemFiles[0], outPath, overwrite: true);
                                        savedInstrumental = true;
                                    }
                                }
                                else if (tempStemFiles.Count >= 2 && !string.IsNullOrEmpty(ffmpeg))
                                {
                                    var mixArgs = new List<string> { "-y" };
                                    foreach (var sf in tempStemFiles) { mixArgs.Add("-i"); mixArgs.Add(sf); }
                                    mixArgs.Add("-filter_complex");
                                    mixArgs.Add($"amix=inputs={tempStemFiles.Count}:normalize=0");
                                    mixArgs.Add("-b:a");
                                    mixArgs.Add("256k");
                                    mixArgs.Add(outPath);
                                    var mixRes = await _runner.RunProcessAsync(ffmpeg, mixArgs, timeoutMs: 120_000);
                                    savedInstrumental = mixRes.ExitCode == 0 && File.Exists(outPath);
                                }
                            }
                        }

                        if (savedInstrumental && File.Exists(outPath))
                        {
                            _lastGpuMediaProviderUsed = "fal-ai-demucs-gpu";
                            var falOutcome = RecordKaraokeStemOutcome(new CloudGpuStemHit("fal-ai-demucs", outPath, new FileInfo(outPath).Length));
                            LiveEventBus.Emit(
                                category: "action_applied",
                                title: $"Created Karaoke Instrumental: {Path.GetFileName(outPath)}",
                                summary: "Separated neural Demucs instrumental stems via fal.ai Cloud GPU.",
                                severity: "success",
                                source: "Wave 5 Cloud GPU");
                            return new
                            {
                                ok = true,
                                provider = "fal-ai-demucs",
                                usedLocalFallback = false,
                                instrumentalPath = outPath,
                                outcomeSummary = CSharp15DomainUnionFormatters.FormatKaraokeOutcome(falOutcome),
                                message = $"Created neural Demucs karaoke instrumental via fal.ai -> {Path.GetFileName(outPath)}"
                            };
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (!string.IsNullOrEmpty(tempUploadMp3)) { try { if (File.Exists(tempUploadMp3)) File.Delete(tempUploadMp3); } catch { } }
                foreach (var sf in tempStemFiles) { try { if (File.Exists(sf)) File.Delete(sf); } catch { } }
            }
        }

        // 1C. Cloud Turbo Edge Relay (`/api/room/<roomId>/turbo/demucs`) — Modal GPU / ZeroGPU `UVR-MDX-NET-Inst_HQ_3.onnx` (Works on Friend PCs with 0 local keys!)
        if (snap.CloudGpuEnabled && snap.CloudGpuMode is "auto_cloud_then_local" or "cloud_turbo_edge" or "modal")
        {
            string? tempEdgeMp3 = null;
            try
            {
                var (primaryRelay, secondaryRelay, partyRoomId, partyRoomTok) = GetPartyRelayContext();
                if (!string.IsNullOrWhiteSpace(partyRoomTok) && !string.IsNullOrWhiteSpace(primaryRelay))
                {
                    string uploadPath = audioPath;
                    if (new FileInfo(audioPath).Length > 18_000_000 && !string.IsNullOrEmpty(ffmpeg))
                    {
                        tempEdgeMp3 = Path.Combine(Path.GetTempPath(), $"ucc_edge_demucs_{Guid.NewGuid():N}.mp3");
                        var conv = await _runner.RunProcessAsync(
                            ffmpeg,
                            new[] { "-y", "-i", audioPath, "-vn", "-b:a", "192k", tempEdgeMp3 },
                            timeoutMs: 90_000);
                        if (conv.ExitCode == 0 && File.Exists(tempEdgeMp3))
                            uploadPath = tempEdgeMp3;
                    }

                    byte[] payloadBytes = await File.ReadAllBytesAsync(uploadPath, ct);
                    if (payloadBytes.Length is > 1024 and <= 24_000_000)
                    {
                        string roomSeg = string.IsNullOrWhiteSpace(partyRoomId) ? "ucc_turbo_default" : partyRoomId.Trim();
                        string mime = Path.GetExtension(uploadPath).ToLowerInvariant() switch
                        {
                            ".wav" => "audio/wav",
                            ".flac" => "audio/flac",
                            _ => "audio/mpeg"
                        };

                        foreach (var relayBase in new[] { primaryRelay, secondaryRelay }.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            try
                            {
                                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(60, snap.CloudGpuTimeoutSec)));
                                string endpoint = $"{relayBase!.TrimEnd('/')}/api/room/{Uri.EscapeDataString(roomSeg)}/turbo/demucs";
                                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                                {
                                    Content = new ByteArrayContent(payloadBytes)
                                };
                                req.Content.Headers.ContentType = new MediaTypeHeaderValue(mime);
                                req.Headers.TryAddWithoutValidation("X-Room-Token", partyRoomTok);
                                req.Headers.TryAddWithoutValidation("X-UCC-Client", AppVersionInfo.UserAgent);

                                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                                if (resp.IsSuccessStatusCode &&
                                    (resp.Content.Headers.ContentType?.MediaType?.Contains("audio", StringComparison.OrdinalIgnoreCase) ?? false))
                                {
                                    byte[] instBytes = await resp.Content.ReadAsByteArrayAsync(cts.Token);
                                    if (instBytes.Length > 4096)
                                    {
                                        await File.WriteAllBytesAsync(outPath, instBytes, ct);
                                        string edgeProv = resp.Headers.TryGetValues("X-Demucs-Provider", out var pv)
                                            ? (pv.FirstOrDefault() ?? "edge-zerogpu-uvr-mdx-hq3")
                                            : "edge-zerogpu-uvr-mdx-hq3";
                                        _lastGpuMediaProviderUsed = edgeProv;
                                        var edgeOutcome = RecordKaraokeStemOutcome(new CloudGpuStemHit(edgeProv, outPath, instBytes.Length));
                                        LiveEventBus.Emit(
                                            category: "action_applied",
                                            title: $"Created Neural Karaoke Instrumental: {Path.GetFileName(outPath)}",
                                            summary: $"Separated studio neural stems via Cloud Edge ({edgeProv}).",
                                            severity: "success",
                                            source: "Wave 5 Cloud GPU");
                                        return new
                                        {
                                            ok = true,
                                            provider = edgeProv,
                                            usedLocalFallback = false,
                                            instrumentalPath = outPath,
                                            outcomeSummary = CSharp15DomainUnionFormatters.FormatKaraokeOutcome(edgeOutcome),
                                            message = $"Created neural karaoke instrumental ({edgeProv}) -> {Path.GetFileName(outPath)}"
                                        };
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (!string.IsNullOrEmpty(tempEdgeMp3)) { try { if (File.Exists(tempEdgeMp3)) File.Delete(tempEdgeMp3); } catch { } }
            }
        }

        if (!snap.AlwaysFallbackToLocalMediaTools && snap.CloudGpuMode != "local_cpu_only")
        {
            _lastGpuMediaProviderUsed = "cloud_gpu_unavailable_fallback_disabled";
            string disabledMsg = !snap.CloudGpuEnabled
                ? "Cloud GPU media offloader is toggled OFF and local CPU FFmpeg fallback is disabled."
                : "Cloud Demucs GPU endpoint is unconfigured or unreachable, and local CPU FFmpeg karaoke fallback is disabled.";
            var disabledOutcome = RecordKaraokeStemOutcome(new KaraokeStemFailure(disabledMsg, FallbackDisabled: true));
            return new
            {
                ok = false,
                provider = "none",
                usedLocalFallback = false,
                fallbackDisabled = true,
                cloudGpuAvailable = false,
                outcomeSummary = CSharp15DomainUnionFormatters.FormatKaraokeOutcome(disabledOutcome),
                message = disabledMsg
            };
        }

        // 2A. 100% OFFLINE NATIVE C# ONNX NEURAL SEPARATION (UVR-MDX-NET-Inst_HQ_3 via OnnxRuntime 1.32.0)
        try
        {
            if (await NativeOnnxVocalSeparator.TrySeparateInstrumentalAsync(
                    audioPath,
                    outPath,
                    ffmpeg,
                    _runner,
                    allowAutoDownload: snap.CloudGpuEnabled,
                    ct))
            {
                _lastGpuMediaProviderUsed = "local-onnx-uvr-mdx-hq3";
                var (sessionResident, burstMode) = NativeOnnxVocalSeparator.GetBurstTelemetryStatus();
                var onnxOutcome = RecordKaraokeStemOutcome(new LocalOnnxBurstStemHit(outPath, burstMode, SessionReleasedToZeroMb: !sessionResident));
                LiveEventBus.Emit(
                    category: "action_applied",
                    title: $"Created Offline Neural Karaoke Instrumental: {Path.GetFileName(outPath)}",
                    summary: "Separated studio neural instrumental stems locally via OnnxRuntime (local-onnx-uvr-mdx-hq3).",
                    severity: "success",
                    source: "Wave 5 Offline Neural ONNX");
                return new
                {
                    ok = true,
                    provider = "local-onnx-uvr-mdx-hq3",
                    usedLocalFallback = true,
                    neuralOffline = true,
                    instrumentalPath = outPath,
                    burstMode,
                    sessionReleasedToZeroMb = !sessionResident,
                    outcomeSummary = CSharp15DomainUnionFormatters.FormatKaraokeOutcome(onnxOutcome),
                    message = $"Created 100% offline neural karaoke instrumental (UVR-MDX-NET-Inst_HQ_3) -> {Path.GetFileName(outPath)}"
                };
            }
        }
        catch { }

        // 2B. 100% OFFLINE ZERO-DOWNLOAD FALLBACK: FFmpeg Stereo Center-Vocal Phase Cancellation + Bass Preservation!
        if (string.IsNullOrEmpty(ffmpeg))
        {
            const string noFfmpegMsg = "FFmpeg not found — install FFmpeg in Companion Setup for offline karaoke stem creation.";
            var noFfOutcome = RecordKaraokeStemOutcome(new KaraokeStemFailure(noFfmpegMsg, FallbackDisabled: false));
            return new { ok = false, outcomeSummary = CSharp15DomainUnionFormatters.FormatKaraokeOutcome(noFfOutcome), message = noFfmpegMsg };
        }

        // Preserves center sub-bass (<130 Hz) while cancelling center-panned lead vocals (130 Hz - 7 kHz)!
        const string filter = "asplit=2[lo][hi];[lo]lowpass=f=130[bass];[hi]stereotools=mode=lr>ll:mlev=0.06[side];[bass][side]amix=inputs=2:weights=1 1.35";
        string appliedFfmpegFilterMode = "bass-preserved-stereotools";
        var res = await _runner.RunProcessAsync(
            ffmpeg,
            new[] { "-y", "-i", audioPath, "-af", filter, "-b:a", "256k", outPath },
            timeoutMs: 120_000);

        if (res.ExitCode != 0 || !File.Exists(outPath))
        {
            // Ultra-compatible pan fallback if older FFmpeg build lacks stereotools
            appliedFfmpegFilterMode = "stereo-pan-phase-cancel";
            var res2 = await _runner.RunProcessAsync(
                ffmpeg,
                new[] { "-y", "-i", audioPath, "-af", "pan=stereo|c0=c0-c1|c1=c1-c0", "-b:a", "256k", outPath },
                timeoutMs: 120_000);
            if (res2.ExitCode != 0 || !File.Exists(outPath))
            {
                string ffErrMsg = $"Offline FFmpeg karaoke filter failed: {res2.StdErr}";
                var ffFailOutcome = RecordKaraokeStemOutcome(new KaraokeStemFailure(ffErrMsg, FallbackDisabled: false));
                return new { ok = false, outcomeSummary = CSharp15DomainUnionFormatters.FormatKaraokeOutcome(ffFailOutcome), message = ffErrMsg };
            }
        }

        _lastGpuMediaProviderUsed = "local-offline-ffmpeg-karaoke";
        var ffOutcome = RecordKaraokeStemOutcome(new LocalFfmpegPhaseFallback(outPath, appliedFfmpegFilterMode));
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Created Offline Karaoke Instrumental: {Path.GetFileName(outPath)}",
            summary: "Applied bass-preserved stereo vocal phase-cancellation locally via FFmpeg.",
            severity: "success",
            source: "Wave 5 Local Fallback");
        return new
        {
            ok = true,
            provider = "local-offline-ffmpeg-karaoke",
            usedLocalFallback = true,
            instrumentalPath = outPath,
            outcomeSummary = CSharp15DomainUnionFormatters.FormatKaraokeOutcome(ffOutcome),
            message = $"Created offline karaoke instrumental (bass-preserved stereo vocal cancellation) -> {Path.GetFileName(outPath)}"
        };
    }

    private static string FirstNonEmptyStr(params string?[] vals) =>
        vals.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

    private static string BuildSrtFromFalWizperJson(JsonElement root)
    {
        if (root.TryGetProperty("chunks", out var chunks) && chunks.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            int idx = 1;
            foreach (var ch in chunks.EnumerateArray())
            {
                string tx = (ch.TryGetProperty("text", out var tEl) ? (tEl.GetString() ?? "") : "").Trim();
                if (string.IsNullOrEmpty(tx)) continue;

                double st = 0;
                double en = 2.5;
                if (ch.TryGetProperty("timestamp", out var tsArr) && tsArr.ValueKind == JsonValueKind.Array && tsArr.GetArrayLength() >= 1)
                {
                    if (tsArr[0].ValueKind == JsonValueKind.Number && tsArr[0].TryGetDouble(out double s0))
                        st = s0;
                    en = st + 2.5;
                    if (tsArr.GetArrayLength() >= 2 && tsArr[1].ValueKind == JsonValueKind.Number && tsArr[1].TryGetDouble(out double e1) && e1 > st)
                        en = e1;
                }
                else
                {
                    if (ch.TryGetProperty("start", out var sEl) && sEl.TryGetDouble(out double sv)) st = sv;
                    en = ch.TryGetProperty("end", out var eEl) && eEl.TryGetDouble(out double ev) && ev > st ? ev : st + 2.5;
                }

                sb.AppendLine(idx.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine($"{FormatSrtTime(st)} --> {FormatSrtTime(en)}");
                sb.AppendLine(tx);
                sb.AppendLine();
                idx++;
            }
            if (idx > 1) return sb.ToString();
        }

        if (root.TryGetProperty("segments", out _))
            return BuildSrtFromVerboseWhisperJson(root);

        string fallbackTxt = (root.TryGetProperty("text", out var txtEl) ? (txtEl.GetString() ?? "") : "").Trim();
        if (!string.IsNullOrEmpty(fallbackTxt))
            return $"1\n{FormatSrtTime(0)} --> {FormatSrtTime(5)}\n{fallbackTxt}\n\n";

        return "";
    }

    private static string BuildSrtFromVerboseWhisperJson(JsonElement root)
    {
        if (!root.TryGetProperty("segments", out var segs) || segs.ValueKind != JsonValueKind.Array)
            return "";
        var sb = new StringBuilder();
        int idx = 1;
        foreach (var seg in segs.EnumerateArray())
        {
            double st = seg.TryGetProperty("start", out var sEl) && sEl.TryGetDouble(out double sv) ? sv : 0;
            double en = seg.TryGetProperty("end", out var eEl) && eEl.TryGetDouble(out double ev) ? ev : st + 2.0;
            string tx = (seg.TryGetProperty("text", out var tEl) ? (tEl.GetString() ?? "") : "").Trim();
            if (string.IsNullOrEmpty(tx)) continue;
            sb.AppendLine(idx.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine($"{FormatSrtTime(st)} --> {FormatSrtTime(en)}");
            sb.AppendLine(tx);
            sb.AppendLine();
            idx++;
        }
        return sb.ToString();
    }

    private static string FormatSrtTime(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2},{ts.Milliseconds:D3}";
    }

    // =========================================================================
    // 2C. UNKEY SCOPED FRIEND ROOM TOKENS + 100% OFFLINE LOCAL HMAC-SHA256 FALLBACK
    // =========================================================================
    public async Task<object> CreateScopedFriendTokenAsync(
        string friendLabel,
        int? ttlHoursOverride = null,
        CancellationToken ct = default)
    {
        string cleanLabel = string.IsNullOrWhiteSpace(friendLabel) ? "Friend" : friendLabel.Trim();
        if (cleanLabel.Length > 40) cleanLabel = cleanLabel[..40];

        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;

        int ttlHours = Math.Clamp(ttlHoursOverride ?? snap.DefaultFriendTokenTtlHours, 1, 8760);
        DateTime nowUtc = DateTime.UtcNow;
        DateTime expUtc = nowUtc.AddHours(ttlHours);
        var (_, _, roomId, _) = GetPartyRelayContext();

        string rawToken = "";
        string tokenId = "ftk_" + Guid.NewGuid().ToString("N")[..12];
        string provider = "local_hmac";

        string unkeyRoot = ResolveKey(snap.UnkeyRootKey, "UNKEY_ROOT_KEY");
        if (snap.UnkeyEnabled && snap.RoomTokenMode is "auto_unkey_then_local_hmac" or "unkey_cloud"
            && !string.IsNullOrEmpty(unkeyRoot) && !string.IsNullOrWhiteSpace(snap.UnkeyApiId))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(6));
                using var reqV2 = new HttpRequestMessage(HttpMethod.Post, "https://api.unkey.com/v2/keys.createKey");
                reqV2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", unkeyRoot);
                var payloadV2 = new
                {
                    apiId = snap.UnkeyApiId.Trim(),
                    prefix = "ucc",
                    name = $"{cleanLabel} ({roomId})",
                    expires = new DateTimeOffset(expUtc).ToUnixTimeMilliseconds(),
                    meta = new { roomId, friend = cleanLabel }
                };
                reqV2.Content = new StringContent(JsonSerializer.Serialize(payloadV2), Encoding.UTF8, "application/json");
                using var respV2 = await SharedHttp.SendAsync(reqV2, cts.Token);
                if (respV2.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await respV2.Content.ReadAsStringAsync(cts.Token));
                    var root = doc.RootElement.TryGetProperty("data", out var dEl) && dEl.ValueKind == JsonValueKind.Object ? dEl : doc.RootElement;
                    rawToken = root.TryGetProperty("key", out var ke) ? (ke.GetString() ?? "") : "";
                    tokenId = root.TryGetProperty("keyId", out var ide) ? (ide.GetString() ?? tokenId) : tokenId;
                    if (!string.IsNullOrEmpty(rawToken)) provider = "unkey_cloud";
                }
                else if ((int)respV2.StatusCode == 404)
                {
                    using var reqV1 = new HttpRequestMessage(HttpMethod.Post, "https://api.unkey.dev/v1/keys.createKey");
                    reqV1.Headers.Authorization = new AuthenticationHeaderValue("Bearer", unkeyRoot);
                    var payloadV1 = new
                    {
                        apiId = snap.UnkeyApiId.Trim(),
                        prefix = "ucc",
                        name = $"{cleanLabel} ({roomId})",
                        expires = new DateTimeOffset(expUtc).ToUnixTimeMilliseconds(),
                        ratelimit = new { async = true, type = "fast", limit = snap.FriendRateLimitPerMinute, refillRate = snap.FriendRateLimitPerMinute, refillInterval = 60000 },
                        meta = new { roomId, friend = cleanLabel }
                    };
                    reqV1.Content = new StringContent(JsonSerializer.Serialize(payloadV1), Encoding.UTF8, "application/json");
                    using var respV1 = await SharedHttp.SendAsync(reqV1, cts.Token);
                    if (respV1.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await respV1.Content.ReadAsStringAsync(cts.Token));
                        rawToken = doc.RootElement.TryGetProperty("key", out var ke) ? (ke.GetString() ?? "") : "";
                        tokenId = doc.RootElement.TryGetProperty("keyId", out var ide) ? (ide.GetString() ?? tokenId) : tokenId;
                        if (!string.IsNullOrEmpty(rawToken)) provider = "unkey_cloud";
                    }
                }
            }
            catch { }
        }

        // 100% Offline Local HMAC-SHA256 Signed Scoped Friend Token Fallback!
        if (string.IsNullOrEmpty(rawToken))
        {
            long expUnix = new DateTimeOffset(expUtc).ToUnixTimeSeconds();
            string bodyPart = $"{tokenId}.{roomId}.{expUnix}";
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(snap.LocalHmacSigningSecret));
            string sigHex = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(bodyPart))).ToLowerInvariant()[..24];
            rawToken = $"ucc_{bodyPart}.{sigHex}";
            provider = "local_hmac";
        }

        string tokenSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken))).ToLowerInvariant();
        bool relayRegistered = false;
        if (provider == "local_hmac")
        {
            long expiresAtMs = new DateTimeOffset(expUtc).ToUnixTimeMilliseconds();
            relayRegistered = await SyncFriendTokenWithEdgeRelayAsync(
                HttpMethod.Post,
                roomId,
                new { tokenHash = rawToken, label = cleanLabel, expiresAtMs },
                ct);
        }

        var record = new Wave5IssuedFriendToken
        {
            TokenId = tokenId,
            FriendLabel = cleanLabel,
            RoomId = roomId,
            Provider = provider,
            MaskedPreview = rawToken.Length > 12 ? $"{rawToken[..8]}...{rawToken[^4..]}" : "ucc_***",
            TokenSha256 = tokenSha256,
            CreatedAtUtc = nowUtc.ToString("O"),
            ExpiresAtUtc = expUtc.ToString("O"),
            RateLimitPerMin = snap.FriendRateLimitPerMinute,
            Revoked = false
        };

        lock (_lock)
        {
            _cfg.IssuedFriendTokens.Insert(0, record);
            if (_cfg.IssuedFriendTokens.Count > 50)
                _cfg.IssuedFriendTokens.RemoveRange(50, _cfg.IssuedFriendTokens.Count - 50);
            SaveConfigLocked();
        }

        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Minted Scoped Friend Token: {cleanLabel}",
            summary: $"Issued {ttlHours}h token via {provider}{(relayRegistered ? " (synced live to ucc.zuhal.dev)" : "")}.",
            severity: "success",
            source: "Wave 5 Room Auth");

        return new
        {
            ok = true,
            provider,
            usedLocalFallback = provider == "local_hmac",
            relayRegistered,
            tokenId,
            friendToken = rawToken, // Shown once at creation time so host can copy/send to friend
            record
        };
    }

    public object RevokeFriendToken(string tokenId) =>
        RevokeScopedFriendTokenAsync(tokenId).GetAwaiter().GetResult();

    public async Task<object> RevokeScopedFriendTokenAsync(string tokenId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tokenId))
            return new { ok = false, message = "tokenId required." };

        Wave5IssuedFriendToken? target;
        string unkeyRoot;
        string localHmacSecret;
        lock (_lock)
        {
            target = _cfg.IssuedFriendTokens.FirstOrDefault(t => t.TokenId.Equals(tokenId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (target == null) return new { ok = false, message = "Token not found." };
            target.Revoked = true;
            SaveConfigLocked();
            unkeyRoot = ResolveKey(_cfg.UnkeyRootKey, "UNKEY_ROOT_KEY");
            localHmacSecret = _cfg.LocalHmacSigningSecret;
        }

        if (target.Provider == "unkey_cloud" && !string.IsNullOrEmpty(unkeyRoot))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                using var reqV2 = new HttpRequestMessage(HttpMethod.Post, "https://api.unkey.com/v2/keys.deleteKey");
                reqV2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", unkeyRoot);
                reqV2.Content = new StringContent(JsonSerializer.Serialize(new { keyId = target.TokenId }), Encoding.UTF8, "application/json");
                using var respV2 = await SharedHttp.SendAsync(reqV2, cts.Token);
                if ((int)respV2.StatusCode == 404)
                {
                    using var reqV1 = new HttpRequestMessage(HttpMethod.Post, "https://api.unkey.dev/v1/keys.deleteKey");
                    reqV1.Headers.Authorization = new AuthenticationHeaderValue("Bearer", unkeyRoot);
                    reqV1.Content = new StringContent(JsonSerializer.Serialize(new { keyId = target.TokenId }), Encoding.UTF8, "application/json");
                    _ = await SharedHttp.SendAsync(reqV1, cts.Token);
                }
            }
            catch { }
        }
        else if (target.Provider == "local_hmac")
        {
            string tokenHashToDelete = target.TokenSha256;
            if (string.IsNullOrWhiteSpace(tokenHashToDelete) && DateTimeOffset.TryParse(target.ExpiresAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedExp))
            {
                long expUnix = parsedExp.ToUnixTimeSeconds();
                string bodyPart = $"{target.TokenId}.{target.RoomId}.{expUnix}";
                using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(localHmacSecret));
                string sigHex = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(bodyPart))).ToLowerInvariant()[..24];
                tokenHashToDelete = $"ucc_{bodyPart}.{sigHex}";
            }

            if (!string.IsNullOrWhiteSpace(tokenHashToDelete))
            {
                string targetRoom = !string.IsNullOrWhiteSpace(target.RoomId) ? target.RoomId : GetPartyRelayContext().RoomId;
                _ = await SyncFriendTokenWithEdgeRelayAsync(
                    HttpMethod.Delete,
                    targetRoom,
                    new { tokenHash = tokenHashToDelete, label = target.FriendLabel },
                    ct);
            }
        }

        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Revoked Friend Token: {target.FriendLabel}",
            summary: $"Immediately revoked token {target.MaskedPreview} across local P2P & Cloud Relay.",
            severity: "info",
            source: "Wave 5 Room Auth");

        return new { ok = true, tokenId = target.TokenId, revoked = true, message = $"Revoked friend token for '{target.FriendLabel}'." };
    }

    public async Task<object> ListAndReconcileCloudFriendTokensAsync(CancellationToken ct = default)
    {
        List<Wave5IssuedFriendToken> localSnap;
        lock (_lock)
        {
            localSnap = JsonSerializer.Deserialize<List<Wave5IssuedFriendToken>>(JsonSerializer.Serialize(_cfg.IssuedFriendTokens, JsonOpts), JsonOpts) ?? new();
        }

        var rawCfg = _cloudParty.GetRawConfig();
        string roomId = string.IsNullOrWhiteSpace(rawCfg.RoomId) ? "ucc_default" : rawCfg.RoomId.Trim();
        string masterRoomToken = (rawCfg.RoomToken ?? "").Trim();

        if (PcProfileManager.PortableIsolatedMode || !rawCfg.CloudRelayEnabled || rawCfg.TransportMode is "offline" or "lan_tailscale_only" || string.IsNullOrWhiteSpace(masterRoomToken))
        {
            return new
            {
                ok = true,
                cloudReachable = false,
                roomId,
                cloudCount = 0,
                reconciledRevokedCount = 0,
                cloudTokens = Array.Empty<object>(),
                issuedFriendTokens = localSnap,
                message = "Cloud Relay offline or disabled — showing local issued friend tokens."
            };
        }

        string usedRelay = "";
        JsonDocument? cloudDoc = null;
        int lastHttpStatus = 0;
        string lastError = "";
        try
        {
            foreach (var relay in _cloudParty.GetOrderedRelayBaseUrls(rawCfg))
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(5));
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"{relay}/api/room/{Uri.EscapeDataString(roomId)}/friend-tokens");
                    req.Headers.TryAddWithoutValidation("X-Room-Token", masterRoomToken);
                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    lastHttpStatus = (int)resp.StatusCode;
                    if (resp.IsSuccessStatusCode)
                    {
                        cloudDoc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                        usedRelay = relay;
                        break;
                    }
                    if (lastHttpStatus is >= 400 and < 500)
                    {
                        lastError = $"HTTP {lastHttpStatus}";
                        break;
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
            }

            if (cloudDoc == null)
            {
                return new
                {
                    ok = true,
                    cloudReachable = false,
                    roomId,
                    status = lastHttpStatus,
                    cloudCount = 0,
                    reconciledRevokedCount = 0,
                    cloudTokens = Array.Empty<object>(),
                    issuedFriendTokens = localSnap,
                    message = string.IsNullOrEmpty(lastError) ? "Cloud Relay unreachable — showing local issued friend tokens." : $"Cloud friend-token list unavailable ({lastError}) — showing local issued friend tokens."
                };
            }

            var activeCloudHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeCloudLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cloudTokens = new List<object>();

            if (cloudDoc.RootElement.TryGetProperty("tokens", out var tokArr) && tokArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in tokArr.EnumerateArray())
                {
                    string th = t.TryGetProperty("tokenHash", out var th1) ? (th1.GetString() ?? "")
                        : (t.TryGetProperty("token_hash", out var th2) ? (th2.GetString() ?? "") : "");
                    string lbl = t.TryGetProperty("label", out var lEl) ? (lEl.GetString() ?? "Friend") : "Friend";
                    long expMs = t.TryGetProperty("expiresAtMs", out var em1) && em1.ValueKind == JsonValueKind.Number ? em1.GetInt64()
                        : (t.TryGetProperty("expires_at", out var em2) && em2.ValueKind == JsonValueKind.Number ? em2.GetInt64() : 0);
                    long crMs = t.TryGetProperty("createdAtMs", out var cm1) && cm1.ValueKind == JsonValueKind.Number ? cm1.GetInt64()
                        : (t.TryGetProperty("created_at", out var cm2) && cm2.ValueKind == JsonValueKind.Number ? cm2.GetInt64() : 0);

                    if (!string.IsNullOrWhiteSpace(th)) activeCloudHashes.Add(th.Trim());
                    if (!string.IsNullOrWhiteSpace(lbl)) activeCloudLabels.Add(lbl.Trim());

                    cloudTokens.Add(new
                    {
                        tokenHash = th,
                        label = lbl,
                        expiresAtMs = expMs,
                        expiresAtUtc = expMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(expMs).UtcDateTime.ToString("O") : "",
                        createdAtMs = crMs,
                        createdAtUtc = crMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(crMs).UtcDateTime.ToString("O") : ""
                    });
                }
            }

            int reconciled = 0;
            lock (_lock)
            {
                foreach (var localTok in _cfg.IssuedFriendTokens)
                {
                    if (localTok.Revoked) continue;
                    if (!string.Equals(localTok.Provider, "local_hmac", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(localTok.RoomId, roomId, StringComparison.OrdinalIgnoreCase)) continue;

                    bool expiredLocally = DateTimeOffset.TryParse(localTok.ExpiresAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expDto)
                        && expDto <= DateTimeOffset.UtcNow;
                    bool presentOnCloud = (!string.IsNullOrWhiteSpace(localTok.TokenSha256) && activeCloudHashes.Contains(localTok.TokenSha256))
                        || (activeCloudHashes.Count == 0 && activeCloudLabels.Contains(localTok.FriendLabel));

                    if (expiredLocally || !presentOnCloud)
                    {
                        localTok.Revoked = true;
                        reconciled++;
                    }
                }
                if (reconciled > 0)
                    SaveConfigLocked();
                localSnap = JsonSerializer.Deserialize<List<Wave5IssuedFriendToken>>(JsonSerializer.Serialize(_cfg.IssuedFriendTokens, JsonOpts), JsonOpts) ?? new();
            }

            return new
            {
                ok = true,
                cloudReachable = true,
                relayUrl = usedRelay,
                roomId,
                cloudCount = cloudTokens.Count,
                reconciledRevokedCount = reconciled,
                tokens = cloudTokens,
                cloudTokens,
                issuedFriendTokens = localSnap
            };
        }
        finally
        {
            cloudDoc?.Dispose();
        }
    }

    private async Task<bool> SyncFriendTokenWithEdgeRelayAsync(HttpMethod method, string roomId, object payload, CancellationToken ct)
    {
        if (PcProfileManager.PortableIsolatedMode) return false;
        var rawCfg = _cloudParty.GetRawConfig();
        if (!rawCfg.CloudRelayEnabled || rawCfg.TransportMode is "offline" or "lan_tailscale_only")
            return false;

        string masterRoomToken = (rawCfg.RoomToken ?? "").Trim();
        string cleanRoomId = string.IsNullOrWhiteSpace(roomId) ? (rawCfg.RoomId ?? "") : roomId.Trim();
        if (string.IsNullOrWhiteSpace(masterRoomToken) || string.IsNullOrWhiteSpace(cleanRoomId))
            return false;

        string json = JsonSerializer.Serialize(payload);
        foreach (var relay in _cloudParty.GetOrderedRelayBaseUrls(rawCfg))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(4.5));
                using var req = new HttpRequestMessage(method, $"{relay}/api/room/{Uri.EscapeDataString(cleanRoomId)}/friend-tokens")
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("X-Room-Token", masterRoomToken);
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                    return true;
                if ((int)resp.StatusCode is >= 400 and < 500)
                    return false;
            }
            catch { }
        }
        return false;
    }

    public static bool VerifyLocalSignedFriendTokenStatic(string rawToken, string? expectedRoomId = null) =>
        _sharedInstance != null && _sharedInstance.VerifyLocalSignedFriendToken(rawToken, expectedRoomId, out _);

    public bool VerifyLocalSignedFriendToken(string rawToken, string? expectedRoomId = null) =>
        VerifyLocalSignedFriendToken(rawToken, expectedRoomId, out _);

    public bool VerifyLocalSignedFriendToken(string rawToken, out string reason) =>
        VerifyLocalSignedFriendToken(rawToken, null, out reason);

    public bool VerifyLocalSignedFriendToken(string rawToken, string? expectedRoomId, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(rawToken) || !rawToken.StartsWith("ucc_ftk_", StringComparison.Ordinal))
        {
            reason = "not_local_hmac_token";
            return false;
        }
        string inner = rawToken[4..]; // ftk_<id>.<roomId>.<expUnix>.<sigHex>
        var parts = inner.Split('.');
        if (parts.Length != 4 || !long.TryParse(parts[2], out long expUnix))
        {
            reason = "malformed";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(expectedRoomId) &&
            !string.Equals(parts[1], expectedRoomId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            reason = "wrong_room";
            return false;
        }

        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;

        var rec = snap.IssuedFriendTokens.FirstOrDefault(t => t.TokenId.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (rec?.Revoked == true)
        {
            reason = "revoked";
            return false;
        }
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expUnix)
        {
            reason = "expired";
            return false;
        }

        string bodyPart = $"{parts[0]}.{parts[1]}.{parts[2]}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(snap.LocalHmacSigningSecret));
        string expectedSig = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(bodyPart))).ToLowerInvariant()[..24];
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expectedSig), Encoding.ASCII.GetBytes(parts[3].ToLowerInvariant())))
        {
            reason = "bad_signature";
            return false;
        }

        reason = "valid";
        return true;
    }

    // =========================================================================
    // 3A. ZERO-REBUILD REMOTE HOT-CONFIG (USER LOCAL OVERRIDE -> CONFIGCAT -> EDGE -> DISK CACHE -> DEFAULTS)
    // =========================================================================
    private static Dictionary<string, string> DefaultHotFlags() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["enableCloudTurboChat"] = "true",
        ["enableCloudTurboStt"] = "true",
        ["enableCloudTurboSearch"] = "true",
        ["enableCloudTurboExtract"] = "true",
        ["preferLiveKitSfuAbovePeers"] = "3",
        ["disabledScrapers"] = "",
        ["maintenanceBanner"] = ""
    };

    private void LoadCachedHotConfig()
    {
        var cached = AtomicJsonStore.ReadJsonOrDefault(_hotConfigCachePath, JsonOpts, DefaultHotFlags);
        lock (_lock)
        {
            _remoteHotFlags = new Dictionary<string, string>(DefaultHotFlags(), StringComparer.OrdinalIgnoreCase);
            foreach (var kv in cached) _remoteHotFlags[kv.Key] = kv.Value;
            if (File.Exists(_hotConfigCachePath)) _hotConfigLastSource = "local_disk_cache";
        }
    }

    public Dictionary<string, string> GetEffectiveHotFlags()
    {
        Dictionary<string, string> merged;
        lock (_lock)
        {
            merged = new Dictionary<string, string>(DefaultHotFlags(), StringComparer.OrdinalIgnoreCase);
            if (_cfg.HotConfigEnabled && _cfg.HotConfigMode != "disabled")
            {
                if (_cfg.HotConfigMode != "local_only")
                {
                    foreach (var kv in _remoteHotFlags)
                        merged[kv.Key] = kv.Value;
                }
                // User's own LocalFlagOverrides ALWAYS have top priority!
                foreach (var kv in _cfg.LocalFlagOverrides)
                    merged[kv.Key] = kv.Value;
            }
        }
        CurrentEffectiveHotFlags = BuildHotConfigFlagsFromDict(merged);
        return merged;
    }

    public async Task<object> RefreshHotConfigAsync(CancellationToken ct = default)
    {
        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;

        if (!snap.HotConfigEnabled || snap.HotConfigMode is "disabled" or "local_only")
        {
            _hotConfigLastSource = "local_overrides_only";
            return new { ok = true, source = _hotConfigLastSource, effectiveFlags = GetEffectiveHotFlags() };
        }

        var fetched = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string sourceUsed = "";

        // 1. ConfigCat Global CDN (config_v6.json)
        string ccKey = ResolveKey(snap.ConfigCatSdkKey, "CONFIGCAT_SDK_KEY");
        if ((snap.HotConfigMode is "auto_cascade" or "configcat") && !string.IsNullOrEmpty(ccKey))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                string url = $"https://cdn-global.configcat.com/configuration-files/{Uri.EscapeDataString(ccKey)}/config_v6.json";
                using var resp = await SharedHttp.SendAsync(new HttpRequestMessage(HttpMethod.Get, url), cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                    if (doc.RootElement.TryGetProperty("f", out var fObj) && fObj.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in fObj.EnumerateObject())
                        {
                            if (prop.Value.TryGetProperty("v", out var vObj))
                            {
                                foreach (var sub in vObj.EnumerateObject())
                                {
                                    fetched[prop.Name] = sub.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
                                        ? (sub.Value.GetBoolean() ? "true" : "false")
                                        : (sub.Value.ToString() ?? "");
                                }
                            }
                        }
                        if (fetched.Count > 0) sourceUsed = "configcat_cdn";
                    }
                }
            }
            catch { }
        }

        // 2. UCC Edge Relay (/api/hot-config across Primary -> Secondary -> Custom URL)
        if (fetched.Count == 0 && (snap.HotConfigMode is "auto_cascade" or "ucc_edge"))
        {
            var (primary, secondary, _, _) = GetPartyRelayContext();
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(snap.CustomHotConfigUrl)) candidates.Add(snap.CustomHotConfigUrl.Trim());
            candidates.Add($"{primary}/api/hot-config");
            candidates.Add($"{secondary}/api/hot-config");

            foreach (var u in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(5));
                    using var resp = await SharedHttp.SendAsync(new HttpRequestMessage(HttpMethod.Get, u), cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                        if (doc.RootElement.TryGetProperty("flags", out var fl) && fl.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var prop in fl.EnumerateObject())
                            {
                                fetched[prop.Name] = prop.Value.ValueKind is JsonValueKind.Array
                                    ? string.Join(",", prop.Value.EnumerateArray().Select(x => x.ToString()))
                                    : (prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
                                        ? (prop.Value.GetBoolean() ? "true" : "false")
                                        : (prop.Value.ToString() ?? ""));
                            }
                            sourceUsed = u;
                            break;
                        }
                    }
                }
                catch { }
            }
        }

        if (fetched.Count > 0)
        {
            lock (_lock)
            {
                foreach (var kv in fetched) _remoteHotFlags[kv.Key] = kv.Value;
                _hotConfigLastSource = sourceUsed;
                _hotConfigLastSyncUtc = DateTime.UtcNow;
                AtomicJsonStore.WriteText(_hotConfigCachePath, JsonSerializer.Serialize(_remoteHotFlags, JsonOpts));
            }
            return new { ok = true, source = sourceUsed, usedFallback = false, effectiveFlags = GetEffectiveHotFlags() };
        }

        // 3. Offline Disk Cache / Safe Defaults Fallback
        return new
        {
            ok = true,
            source = _hotConfigLastSource,
            usedFallback = true,
            effectiveFlags = GetEffectiveHotFlags(),
            message = "Remote hot-config unreachable — serving atomic local cache / user overrides cleanly."
        };
    }

    public async Task<object> PublishHotConfigToRelayAsync(JsonElement body, CancellationToken ct = default)
    {
        bool roomScoped = body.ValueKind == JsonValueKind.Object
            && body.TryGetProperty("roomScoped", out var rsEl)
            && rsEl.ValueKind == JsonValueKind.True;

        string adminToken = body.ValueKind == JsonValueKind.Object
            && body.TryGetProperty("adminToken", out var atEl)
            && atEl.ValueKind == JsonValueKind.String
                ? (atEl.GetString() ?? "").Trim()
                : "";
        if (string.IsNullOrEmpty(adminToken))
            adminToken = ResolveKey("", "HOT_CONFIG_ADMIN_TOKEN");

        var flagsToPublish = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("flags", out var fEl) && fEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in fEl.EnumerateObject())
                flagsToPublish[prop.Name] = prop.Value.Clone();
        }
        else
        {
            foreach (var kv in GetEffectiveHotFlags())
                flagsToPublish[kv.Key] = kv.Value;
        }

        var rawCfg = _cloudParty.GetRawConfig();
        string roomId = string.IsNullOrWhiteSpace(rawCfg.RoomId) ? "" : rawCfg.RoomId.Trim();
        string masterRoomToken = (rawCfg.RoomToken ?? "").Trim();

        if (roomScoped)
        {
            if (string.IsNullOrWhiteSpace(roomId) || string.IsNullOrWhiteSpace(masterRoomToken))
                return new { ok = false, roomScoped = true, message = "A configured Cloud Party Room ID and Master Room Token are required to publish room-scoped hot-config." };
        }
        else
        {
            if (string.IsNullOrWhiteSpace(adminToken))
                return new { ok = false, roomScoped = false, message = "adminToken is required to publish global hot-config (PUT /api/hot-config)." };
        }

        string payloadJson = JsonSerializer.Serialize(flagsToPublish, JsonOpts);
        int lastStatus = 0;
        string lastErr = "";

        foreach (var relay in _cloudParty.GetOrderedRelayBaseUrls(rawCfg))
        {
            string targetUrl = roomScoped
                ? $"{relay}/api/room/{Uri.EscapeDataString(roomId)}/hot-config"
                : $"{relay}/api/hot-config";
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(6));
                using var req = new HttpRequestMessage(HttpMethod.Put, targetUrl)
                {
                    Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
                };
                if (roomScoped)
                {
                    req.Headers.TryAddWithoutValidation("X-Room-Token", masterRoomToken);
                    if (!string.IsNullOrWhiteSpace(adminToken))
                        req.Headers.TryAddWithoutValidation("X-Admin-Token", adminToken);
                }
                else
                {
                    req.Headers.TryAddWithoutValidation("X-Admin-Token", adminToken);
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
                }

                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                lastStatus = (int)resp.StatusCode;
                string respText = await resp.Content.ReadAsStringAsync(cts.Token);

                if (resp.IsSuccessStatusCode)
                {
                    lock (_lock)
                    {
                        foreach (var kv in flagsToPublish)
                        {
                            string strVal = kv.Value is JsonElement je
                                ? (je.ValueKind is JsonValueKind.Array
                                    ? string.Join(",", je.EnumerateArray().Select(x => x.ToString()))
                                    : (je.ValueKind is JsonValueKind.True or JsonValueKind.False
                                        ? (je.GetBoolean() ? "true" : "false")
                                        : (je.ToString() ?? "")))
                                : (kv.Value?.ToString() ?? "");
                            _remoteHotFlags[kv.Key] = strVal;
                        }
                        _hotConfigLastSource = targetUrl;
                        _hotConfigLastSyncUtc = DateTime.UtcNow;
                        if (!PcProfileManager.PortableIsolatedMode)
                            AtomicJsonStore.WriteText(_hotConfigCachePath, JsonSerializer.Serialize(_remoteHotFlags, JsonOpts));
                    }

                    var eff = GetEffectiveHotFlags();
                    LiveEventBus.Emit(
                        category: "action_applied",
                        title: roomScoped ? $"Published Room Hot-Config ({roomId})" : "Published Global Edge Hot-Config",
                        summary: $"Updated {flagsToPublish.Count} hot-config flag(s) live on {relay}.",
                        severity: "success",
                        refreshTargets: new[] { "wave5", "dashboard" },
                        source: "Wave 5 Hot-Config");

                    return new
                    {
                        ok = true,
                        saved = true,
                        roomScoped,
                        scope = roomScoped ? roomId : "global_hot_config",
                        relayUrl = relay,
                        publishedFlags = flagsToPublish,
                        effectiveFlags = eff,
                        message = $"Published {(roomScoped ? $"room '{roomId}'" : "global")} hot-config live to {relay}!"
                    };
                }

                if (lastStatus is >= 400 and < 500)
                {
                    string errDetail = respText;
                    try
                    {
                        using var doc = JsonDocument.Parse(respText);
                        if (doc.RootElement.TryGetProperty("error", out var eEl))
                            errDetail = eEl.GetString() ?? respText;
                    }
                    catch { }
                    return new { ok = false, status = lastStatus, roomScoped, message = $"Relay rejected hot-config publish (HTTP {lastStatus}): {errDetail}" };
                }
            }
            catch (Exception ex)
            {
                lastErr = ex.Message;
            }
        }

        return new
        {
            ok = false,
            status = lastStatus,
            roomScoped,
            message = string.IsNullOrEmpty(lastErr) ? "Could not reach Cloud Relay to publish hot-config." : $"Cloud Relay unreachable: {lastErr}"
        };
    }

    // =========================================================================
    // 3B. POEDITOR EN/TR/DE LOCALE PARITY AUDITOR, OVERRIDES & 1PASSWORD CLI HYDRATOR
    // =========================================================================
    private static readonly string[] CanonicalCompiledI18nKeys =
    {
        "brand.cockpit", "brand.streamlined",
        "top.search", "top.undo", "top.layout", "top.downloads", "top.osd", "top.capture", "top.desk", "top.tv", "top.display", "top.langTitle",
        "nav.group.home", "nav.group.entertainment", "nav.group.hardware", "nav.group.system", "nav.group.custom",
        "nav.tab-overview", "nav.tab-quick", "nav.tab-assistant", "nav.tab-friends", "nav.tab-brain",
        "nav.tab-games", "nav.tab-cinema", "nav.tab-tvseries", "nav.tab-music", "nav.tab-collections", "nav.tab-downloads",
        "nav.tab-perf", "nav.tab-displays", "nav.tab-audio", "nav.tab-devices", "nav.tab-cleanup", "nav.tab-setup", "nav.tab-customize", "nav.tab-doctor", "nav.tab-manual", "nav.tab-system",
        "confirm.defaultTitle", "confirm.ok", "confirm.cancel",
        "ribbon.expand", "ribbon.collapse",
        "dock.play", "dock.resume", "dock.autotune", "dock.party", "dock.dossier", "dock.cast", "dock.preflight", "dock.collection", "dock.folder"
    };

    public object GetLocaleOverrides()
    {
        var dict = AtomicJsonStore.ReadJsonOrDefault(
            _localeOverridesPath,
            JsonOpts,
            () => new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["en"] = new(StringComparer.Ordinal),
                ["tr"] = new(StringComparer.Ordinal),
                ["de"] = new(StringComparer.Ordinal)
            });

        string updatedAtUtc = File.Exists(_localeOverridesPath)
            ? File.GetLastWriteTimeUtc(_localeOverridesPath).ToString("O")
            : "";

        return new
        {
            ok = true,
            hasOverrides = dict.Values.Any(d => d != null && d.Count > 0),
            updatedAtUtc,
            counts = new
            {
                en = dict.TryGetValue("en", out var en) && en != null ? en.Count : 0,
                tr = dict.TryGetValue("tr", out var tr) && tr != null ? tr.Count : 0,
                de = dict.TryGetValue("de", out var de) && de != null ? de.Count : 0
            },
            overrides = dict
        };
    }

    public async Task<object> TranslateStringsOrSubtitleAsync(
        string targetLang,
        string? srtContent,
        IReadOnlyList<string>? items,
        CancellationToken ct = default,
        string? srtPath = null,
        string? mediaPath = null)
    {
        string lang = string.IsNullOrWhiteSpace(targetLang) ? "tr" : targetLang.Trim().ToLowerInvariant();
        if (lang is not ("tr" or "de" or "en")) lang = "tr";

        if (string.IsNullOrWhiteSpace(srtContent) && !string.IsNullOrWhiteSpace(srtPath) && File.Exists(srtPath))
        {
            srtContent = await File.ReadAllTextAsync(srtPath, ct);
        }

        bool hasSrt = !string.IsNullOrWhiteSpace(srtContent);
        bool hasItems = items != null && items.Count > 0;
        if (!hasSrt && !hasItems)
            return new { ok = false, message = "Provide either srt/srtPath content or an items array to translate." };

        var (primaryRelay, secondaryRelay, partyRoomId, partyRoomTok) = GetPartyRelayContext();
        if (!string.IsNullOrWhiteSpace(partyRoomTok) && !string.IsNullOrWhiteSpace(primaryRelay))
        {
            string roomSeg = string.IsNullOrWhiteSpace(partyRoomId) ? "ucc_turbo_default" : partyRoomId.Trim();
            string payloadJson = JsonSerializer.Serialize(new
            {
                targetLang = lang,
                srt = hasSrt ? srtContent : null,
                items = hasItems ? items : null
            });

            foreach (var relayBase in new[] { primaryRelay, secondaryRelay }.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(45));
                    string endpoint = $"{relayBase!.TrimEnd('/')}/api/room/{Uri.EscapeDataString(roomSeg)}/turbo/translate";
                    using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                    {
                        Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
                    };
                    req.Headers.TryAddWithoutValidation("X-Room-Token", partyRoomTok);
                    req.Headers.TryAddWithoutValidation("X-UCC-Client", AppVersionInfo.UserAgent);

                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        string raw = await resp.Content.ReadAsStringAsync(cts.Token);
                        using var doc = JsonDocument.Parse(raw);
                        if (doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True)
                        {
                            if (hasSrt && !string.IsNullOrWhiteSpace(srtPath) &&
                                doc.RootElement.TryGetProperty("srt", out var outSrtEl) &&
                                !string.IsNullOrWhiteSpace(outSrtEl.GetString()))
                            {
                                string anchor = !string.IsNullOrWhiteSpace(mediaPath) && File.Exists(mediaPath) ? mediaPath : srtPath!;
                                var original=Wave4SemanticMediaAndHardwareService.ParseSrtCues(srtContent!);
                                var translated=Wave4SemanticMediaAndHardwareService.ParseSrtCues(outSrtEl.GetString()!);
                                if(original.Count==0 || !original.Select(c=>(c.StartMs,c.EndMs)).SequenceEqual(translated.Select(c=>(c.StartMs,c.EndMs))))
                                    return new {ok=false,message="Translation changed the cue timing or count. File preserved."};
                                string outSrtFile;
                                try { outSrtFile=await CinemaAndSystemService.SaveGeneratedSubtitleAsync(anchor,lang,outSrtEl.GetString()!); }
                                catch(IOException ex){return new {ok=false,message=ex.Message};}
                                LiveEventBus.Emit(
                                    category: "action_applied",
                                    title: $"Translated Subtitle ({lang.ToUpperInvariant()}): {Path.GetFileName(outSrtFile)}",
                                    summary: $"Translated SRT into {lang.ToUpperInvariant()} via Cloud Turbo.",
                                    severity: "success",
                                    source: "Wave 5 Localization",
                                    refreshTargets: new[] { "cinema" });
                                return new
                                {
                                    ok = true,
                                    targetLang = lang,
                                    srtPath = outSrtFile,
                                    message = $"Saved translated {lang.ToUpperInvariant()} subtitle -> {Path.GetFileName(outSrtFile)}"
                                };
                            }
                            if(hasSrt && !string.IsNullOrWhiteSpace(srtPath))return new {ok=false,message="Translation provider returned no subtitles."};
                            return JsonSerializer.Deserialize<JsonElement>(raw);
                        }
                    }
                }
                catch { }
            }
        }

        return new
        {
            ok = false,
            targetLang = lang,
            message = "Cloud Turbo translation endpoint unreachable; connect to ucc.zuhal.dev or use built-in TR/DE bundle."
        };
    }

    public async Task<object> AuditAndSyncLocalesAsync(string? repoUiRootOverride = null, CancellationToken ct = default)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(repoUiRootOverride)) candidates.Add(repoUiRootOverride);
        candidates.Add(Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\ui-src\src\composables\useI18n.js"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, @"..\ui-src\src\composables\useI18n.js"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, @"..\..\ui-src\src\composables\useI18n.js"));

        string? localesFile = candidates.FirstOrDefault(File.Exists);
        string localeSource = "ui-src/useI18n.js";
        var keysByLang = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = new(StringComparer.Ordinal),
            ["tr"] = new(StringComparer.Ordinal),
            ["de"] = new(StringComparer.Ordinal)
        };

        if (!string.IsNullOrEmpty(localesFile))
        {
            string raw = await File.ReadAllTextAsync(localesFile, ct);
            foreach (var lang in new[] { "en", "tr", "de" })
            {
                var blockMatch = Regex.Match(raw, $@"(?m)^\s*{lang}\s*:\s*\{{([\s\S]*?)^\s*\}}\s*(?:,|\}};)", RegexOptions.Multiline);
                if (blockMatch.Success)
                {
                    foreach (Match km in Regex.Matches(blockMatch.Groups[1].Value, @"^\s*([A-Za-z0-9_.-]+|'[^']+'|""[^""]+"")\s*:", RegexOptions.Multiline))
                        keysByLang[lang].Add(km.Groups[1].Value.Trim('\'', '"'));
                }
            }
        }
        else
        {
            // Packaged app\ fallback (without ui-src\): extract bundled DICT from wwwroot\assets\index-*.js
            var assetDirs = new[]
            {
                Path.Combine(AppContext.BaseDirectory, @"wwwroot\assets"),
                Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\app\wwwroot\assets"),
                Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\src\wwwroot\assets")
            };

            string? bundledIndexJs = null;
            foreach (var ad in assetDirs.Where(Directory.Exists))
            {
                bundledIndexJs = Directory.EnumerateFiles(ad, "index-*.js").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if (!string.IsNullOrEmpty(bundledIndexJs)) break;
            }

            if (!string.IsNullOrEmpty(bundledIndexJs))
            {
                try
                {
                    string bundleText = await File.ReadAllTextAsync(bundledIndexJs, ct);
                    int anchor = bundleText.IndexOf("brand.cockpit", StringComparison.Ordinal);
                    if (anchor >= 0)
                    {
                        int winStart = Math.Max(0, anchor - 120);
                        int winLen = Math.Min(24000, bundleText.Length - winStart);
                        string window = bundleText.Substring(winStart, winLen);
                        var dictMatch = Regex.Match(window, @"\{\s*en\s*:\s*\{(?<en>[^{}]+)\}\s*,\s*tr\s*:\s*\{(?<tr>[^{}]+)\}\s*,\s*de\s*:\s*\{(?<de>[^{}]+)\}\s*\}");
                        if (dictMatch.Success)
                        {
                            localeSource = $"packaged_wwwroot_bundle ({Path.GetFileName(bundledIndexJs)})";
                            foreach (var lang in new[] { "en", "tr", "de" })
                            {
                                string body = dictMatch.Groups[lang].Value;
                                foreach (Match km in Regex.Matches(body, @"(?:""(?<k>[^""]+)""|'(?<k>[^']+)'|(?<![A-Za-z0-9_.-])(?<k>[A-Za-z_][A-Za-z0-9_.-]*))\s*:"))
                                {
                                    string key = km.Groups["k"].Value.Trim();
                                    if (!string.IsNullOrEmpty(key)) keysByLang[lang].Add(key);
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            if (keysByLang["en"].Count == 0)
            {
                localeSource = "compiled_canonical_fallback";
                foreach (var lang in new[] { "en", "tr", "de" })
                    foreach (var k in CanonicalCompiledI18nKeys)
                        keysByLang[lang].Add(k);
            }
        }

        // Optional POEditor Cloud Real Pull & Merge (https://api.poeditor.com/v2/terms/list for en, tr, de -> locale-overrides.json)
        object? poEditorCloud = null;
        bool overridesSaved = false;
        var pulledTermCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["en"] = 0, ["tr"] = 0, ["de"] = 0 };

        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;
        string poTok = ResolveKey(snap.PoEditorApiToken, "POEDITOR_API_TOKEN");
        if (snap.PoEditorEnabled && !string.IsNullOrEmpty(poTok) && !string.IsNullOrWhiteSpace(snap.PoEditorProjectId))
        {
            var mergedOverrides = AtomicJsonStore.ReadJsonOrDefault(
                _localeOverridesPath,
                JsonOpts,
                () => new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase));

            foreach (var l in new[] { "en", "tr", "de" })
            {
                if (!mergedOverrides.TryGetValue(l, out var sub) || sub == null)
                    mergedOverrides[l] = new Dictionary<string, string>(StringComparer.Ordinal);
            }

            bool anyPulled = false;
            string projId = snap.PoEditorProjectId.Trim();
            foreach (var lang in new[] { "en", "tr", "de" })
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(8));
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.poeditor.com/v2/terms/list")
                    {
                        Content = new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["api_token"] = poTok,
                            ["id"] = projId,
                            ["language"] = lang
                        })
                    };
                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    if (!resp.IsSuccessStatusCode) continue;

                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                    if (doc.RootElement.TryGetProperty("result", out var resObj) &&
                        resObj.TryGetProperty("terms", out var termsArr) &&
                        termsArr.ValueKind == JsonValueKind.Array)
                    {
                        int langPulled = 0;
                        foreach (var termEl in termsArr.EnumerateArray())
                        {
                            string termKey = termEl.TryGetProperty("term", out var tk) ? (tk.GetString() ?? "").Trim() : "";
                            if (string.IsNullOrEmpty(termKey)) continue;

                            string valStr = "";
                            if (termEl.TryGetProperty("translation", out var trObj) && trObj.ValueKind == JsonValueKind.Object &&
                                trObj.TryGetProperty("content", out var cEl))
                            {
                                if (cEl.ValueKind == JsonValueKind.String)
                                    valStr = (cEl.GetString() ?? "").Trim();
                                else if (cEl.ValueKind == JsonValueKind.Object)
                                {
                                    if (cEl.TryGetProperty("other", out var oEl) && oEl.ValueKind == JsonValueKind.String)
                                        valStr = (oEl.GetString() ?? "").Trim();
                                    else if (cEl.TryGetProperty("one", out var oneEl) && oneEl.ValueKind == JsonValueKind.String)
                                        valStr = (oneEl.GetString() ?? "").Trim();
                                }
                            }

                            if (!string.IsNullOrEmpty(valStr))
                            {
                                mergedOverrides[lang][termKey] = valStr;
                                keysByLang[lang].Add(termKey);
                                langPulled++;
                            }
                        }
                        pulledTermCounts[lang] = langPulled;
                        anyPulled = true;
                    }
                }
                catch { }
            }

            if (anyPulled)
            {
                AtomicJsonStore.WriteJson(_localeOverridesPath, mergedOverrides, JsonOpts);
                overridesSaved = true;
                poEditorCloud = new
                {
                    synced = true,
                    projectId = projId,
                    pulledCounts = pulledTermCounts,
                    overridesPath = _localeOverridesPath
                };
            }
        }

        // Also include any previously cached locale-overrides.json keys in parity counts
        if (File.Exists(_localeOverridesPath))
        {
            var existingOverrides = AtomicJsonStore.ReadJsonOrDefault(
                _localeOverridesPath,
                JsonOpts,
                () => new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase));
            foreach (var lang in new[] { "en", "tr", "de" })
            {
                if (existingOverrides.TryGetValue(lang, out var dict) && dict != null)
                    foreach (var k in dict.Keys)
                        if (!string.IsNullOrWhiteSpace(k)) keysByLang[lang].Add(k);
            }
        }

        var union = new HashSet<string>(keysByLang["en"].Concat(keysByLang["tr"]).Concat(keysByLang["de"]), StringComparer.Ordinal);
        var missingInTr = union.Except(keysByLang["tr"]).OrderBy(x => x).ToList();
        var missingInDe = union.Except(keysByLang["de"]).OrderBy(x => x).ToList();
        var missingInEn = union.Except(keysByLang["en"]).OrderBy(x => x).ToList();

        return new
        {
            ok = true,
            localesFileFound = !string.IsNullOrEmpty(localesFile),
            localeSource,
            totalKeys = union.Count,
            counts = new { en = keysByLang["en"].Count, tr = keysByLang["tr"].Count, de = keysByLang["de"].Count },
            hundredPercentParity = missingInTr.Count == 0 && missingInDe.Count == 0 && missingInEn.Count == 0,
            missingInTr,
            missingInDe,
            missingInEn,
            overridesSaved,
            poEditorCloud
        };
    }

    public async Task<object> SendResendAlertEmailAsync(string subject, string message, CancellationToken ct = default)
    {
        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;

        if (!snap.ResendAlertsEnabled)
            return new { ok = false, usedLocalFallback = true, message = "Resend email alerts are toggled OFF — using local offline toast alerts." };

        string cleanSubj = string.IsNullOrWhiteSpace(subject) ? $"[UCC Rig Alert] Health & Quota Check ({Environment.MachineName})" : subject.Trim();
        string cleanMsg = string.IsNullOrWhiteSpace(message) ? $"Ultimate Control Center v{AppVersionInfo.Version} verified email alerting via alerts@zuhal.dev." : message.Trim();

        // Tier 1: Direct Resend API if local / 1Password RESEND_API_KEY + recipient email configured
        string resendKey = ResolveKey(snap.ResendApiKey, "RESEND_API_KEY");
        string toEmail = (snap.ResendAlertToEmail ?? "").Trim();
        if (!string.IsNullOrEmpty(resendKey) && toEmail.Contains('@', StringComparison.Ordinal))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resendKey);
                req.Content = new StringContent(JsonSerializer.Serialize(new
                {
                    from = "UCC Edge Relay <alerts@zuhal.dev>",
                    to = new[] { toEmail },
                    subject = cleanSubj,
                    text = cleanMsg
                }), Encoding.UTF8, "application/json");
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                    return new { ok = true, provider = "resend-direct", usedLocalFallback = false, message = $"Delivered alert email via Resend (alerts@zuhal.dev -> {toEmail})!" };
            }
            catch { }
        }

        // Tier 2: UCC Edge Relay (/turbo/alert-email on ucc.zuhal.dev using master room token)
        var (primary, secondary, roomId, roomTok) = GetPartyRelayContext();
        if (!string.IsNullOrWhiteSpace(roomTok))
        {
            foreach (var relay in new[] { primary, secondary }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(8));
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"{relay}/api/room/{Uri.EscapeDataString(roomId)}/turbo/alert-email");
                    req.Headers.TryAddWithoutValidation("X-Room-Token", roomTok);
                    req.Content = new StringContent(JsonSerializer.Serialize(new { subject = cleanSubj, message = cleanMsg }), Encoding.UTF8, "application/json");
                    using var resp = await SharedHttp.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                        if (doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True)
                            return new { ok = true, provider = "ucc-edge-resend", usedLocalFallback = false, message = "Delivered alert email via ucc.zuhal.dev (alerts@zuhal.dev)!" };
                    }
                }
                catch { }
            }
        }

        // Tier 3: Offline Local LiveEventBus Toast Fallback
        LiveEventBus.Emit(
            category: "action_applied",
            title: cleanSubj,
            summary: cleanMsg,
            severity: "info",
            source: "Local Alert Fallback");
        return new { ok = true, provider = "local_toast_fallback", usedLocalFallback = true, message = "Cloud email relay offline or room uninitialized — delivered via local desktop alert fallback." };
    }

    private static readonly string[] AllSupported1PasswordSecretNames =
    {
        "CARTESIA_API_KEY", "ELEVENLABS_API_KEY", "DEEPGRAM_API_KEY", "GROQ_API_KEY",
        "GLADIA_API_KEY", "FIRECRAWL_API_KEY", "TAVILY_API_KEY", "EXA_API_KEY",
        "BRAVE_API_KEY", "ANCHOR_API_KEY", "LLAMA_CLOUD_API_KEY",
        "LIVEKIT_API_KEY", "LIVEKIT_API_SECRET", "MODAL_AUTH_TOKEN",
        "FAL_API_KEY", "UNKEY_ROOT_KEY", "CONFIGCAT_SDK_KEY", "POEDITOR_API_TOKEN", "RESEND_API_KEY",
        "UPSTASH_REDIS_REST_TOKEN", "SENTRY_DSN", "HONEYBADGER_API_KEY",
        "CEREBRAS_API_KEY", "SAMBANOVA_API_KEY", "MISTRAL_API_KEY", "FIREWORKS_API_KEY",
        "COHERE_API_KEY", "OPENROUTER_API_KEY", "GEMINI_API_KEY", "NEBIUS_API_KEY", "XAI_API_KEY",
        "HUGGINGFACE_TOKEN", "TMDB_API_KEY", "STEAMGRIDDB_API_KEY", "IGDB_CLIENT_ID", "IGDB_CLIENT_SECRET", "HOT_CONFIG_ADMIN_TOKEN"
    };

    public static string Extract1PasswordVaultName(string? prefix)
    {
        string raw = (prefix ?? "op://UCC").Trim();
        if (raw.StartsWith("op://", StringComparison.OrdinalIgnoreCase))
            raw = raw[5..];
        string vault = raw.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "UCC";
        vault = Regex.Replace(vault, @"[^A-Za-z0-9 _.-]", "").Trim();
        return string.IsNullOrWhiteSpace(vault) ? "UCC" : vault;
    }

    internal static string Build1PasswordApiCredentialTemplateJson(string title, string secretValue, string? notes = null)
    {
        var obj = new
        {
            title = (title ?? "").Trim(),
            category = "API_CREDENTIAL",
            fields = new object[]
            {
                new
                {
                    id = "credential",
                    label = "credential",
                    type = "CONCEALED",
                    value = secretValue ?? ""
                },
                new
                {
                    id = "notesPlain",
                    label = "notesPlain",
                    type = "STRING",
                    purpose = "NOTES",
                    value = string.IsNullOrWhiteSpace(notes)
                        ? $"Synced by Ultimate Control Center v{AppVersionInfo.Version} (zero-plaintext vault hydrator)"
                        : notes.Trim()
                }
            }
        };
        return JsonSerializer.Serialize(obj);
    }

    public static bool Is1PasswordDesktopInstalled()
    {
        try
        {
            if (Process.GetProcessesByName("1Password").Length > 0) return true;
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localApp))
            {
                if (File.Exists(Path.Combine(localApp, @"Microsoft\WindowsApps\1Password.exe"))) return true;
                if (File.Exists(Path.Combine(localApp, @"1Password\app\8\1Password.exe"))) return true;
                string pkgs = Path.Combine(localApp, "Packages");
                if (Directory.Exists(pkgs) && Directory.EnumerateDirectories(pkgs, "Agilebits.1Password_*").Any())
                    return true;
            }
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(pf) && File.Exists(Path.Combine(pf, @"1Password\app\8\1Password.exe")))
                return true;
        }
        catch { }
        return false;
    }

    public object Open1PasswordDesktopApp()
    {
        try
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pkgs = string.IsNullOrEmpty(localApp) ? "" : Path.Combine(localApp, "Packages");
            string? msixPkgDir = (!string.IsNullOrEmpty(pkgs) && Directory.Exists(pkgs))
                ? Directory.EnumerateDirectories(pkgs, "Agilebits.1Password_*").FirstOrDefault()
                : null;

            if (!string.IsNullOrEmpty(msixPkgDir))
            {
                string pkgFamily = Path.GetFileName(msixPkgDir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"shell:AppsFolder\\{pkgFamily}!Agilebits.OnePassword",
                    UseShellExecute = true
                });
                return new
                {
                    ok = true,
                    launched = true,
                    message = "Opened 1Password Desktop! In 1Password -> Settings -> Developer, tick 'Integrate with 1Password CLI', then click 'Push Local Keys -> op://UCC'."
                };
            }

            string[] exeCandidates =
            {
                string.IsNullOrEmpty(localApp) ? "" : Path.Combine(localApp, @"Microsoft\WindowsApps\1Password.exe"),
                string.IsNullOrEmpty(localApp) ? "" : Path.Combine(localApp, @"1Password\app\8\1Password.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"1Password\app\8\1Password.exe")
            };
            foreach (var exe in exeCandidates.Where(p => !string.IsNullOrEmpty(p) && File.Exists(p)))
            {
                Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
                return new
                {
                    ok = true,
                    launched = true,
                    message = "Opened 1Password Desktop! Enable Settings -> Developer -> 'Integrate with 1Password CLI', then click 'Push Local Keys -> op://UCC'."
                };
            }

            return new
            {
                ok = false,
                launched = false,
                message = "1Password Desktop app is not installed yet (install via: winget install --id AgileBits.1Password -e)."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, launched = false, message = $"Could not launch 1Password Desktop: {ex.Message}" };
        }
    }

    private static async Task<ExecResult> RunOpCliClosedStdinAsync(
        string opExe,
        IEnumerable<string> args,
        int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        // Redirect stdin from Windows character device `< NUL` so Go's `(os.Stdin.Stat().Mode() & os.ModeCharDevice) != 0`
        // evaluates to true inside non-TTY GUI apps (otherwise `op item create --template` fails with
        // "cannot create an item from template and stdin at the same time").
        static string QuoteCmdArg(string a) =>
            string.IsNullOrEmpty(a) ? "\"\"" : (Regex.IsMatch(a, @"[\s""&|<>^]") ? $"\"{a.Replace("\"", "\"\"")}\"" : a);

        string cmdInner = $"\"{opExe}\" {string.Join(" ", args.Select(QuoteCmdArg))} < NUL";
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/d /s /c \"{cmdInner}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var proc = new Process { StartInfo = psi };
        try
        {
            proc.Start();
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                sw.Stop();
                return new ExecResult(-1, "", $"op timed out after {timeoutMs} ms.", sw.ElapsedMilliseconds);
            }
            sw.Stop();
            return new ExecResult(proc.ExitCode, await outTask, await errTask, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ExecResult(-2, "", ex.Message, sw.ElapsedMilliseconds);
        }
    }

    private async Task<ExecResult> RunOpProcessWithTemplateFileAsync(
        string opExe,
        IReadOnlyList<string> prefixArgs,
        string templateJson,
        IReadOnlyList<string> suffixArgs,
        int timeoutMs)
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"ucc_op_tpl_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tmpFile, templateJson, new UTF8Encoding(false));
            var fullArgs = new List<string>(prefixArgs.Count + 2 + suffixArgs.Count);
            fullArgs.AddRange(prefixArgs);
            fullArgs.Add("--template");
            fullArgs.Add(tmpFile);
            fullArgs.AddRange(suffixArgs);
            return await RunOpCliClosedStdinAsync(opExe, fullArgs, timeoutMs);
        }
        finally
        {
            try
            {
                if (File.Exists(tmpFile))
                {
                    File.WriteAllText(tmpFile, "{}", new UTF8Encoding(false));
                    File.Delete(tmpFile);
                }
            }
            catch { }
        }
    }

    private Dictionary<string, string> CollectNonEmptyLocalSecretsSnapshot()
    {
        var collected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void AddIfPresent(string keyName, string? val)
        {
            string clean = (val ?? "").Trim();
            if (!string.IsNullOrEmpty(clean) && clean != "••••••••")
                collected[keyName] = clean;
        }

        lock (_lock)
        {
            AddIfPresent("CARTESIA_API_KEY", _cfg.CartesiaApiKey);
            AddIfPresent("ELEVENLABS_API_KEY", _cfg.ElevenLabsApiKey);
            AddIfPresent("DEEPGRAM_API_KEY", _cfg.DeepgramApiKey);
            AddIfPresent("GROQ_API_KEY", _cfg.GroqApiKey);
            AddIfPresent("GLADIA_API_KEY", _cfg.GladiaApiKey);
            AddIfPresent("FIRECRAWL_API_KEY", _cfg.FirecrawlApiKey);
            AddIfPresent("TAVILY_API_KEY", _cfg.TavilyApiKey);
            AddIfPresent("EXA_API_KEY", _cfg.ExaApiKey);
            AddIfPresent("BRAVE_API_KEY", _cfg.BraveApiKey);
            AddIfPresent("ANCHOR_API_KEY", _cfg.AnchorBrowserApiKey);
            AddIfPresent("LLAMA_CLOUD_API_KEY", _cfg.LlamaCloudApiKey);
            AddIfPresent("LIVEKIT_API_KEY", _cfg.LiveKitApiKey);
            AddIfPresent("LIVEKIT_API_SECRET", _cfg.LiveKitApiSecret);
            AddIfPresent("MODAL_AUTH_TOKEN", _cfg.ModalAuthToken);
            AddIfPresent("FAL_API_KEY", _cfg.FalApiKey);
            AddIfPresent("UNKEY_ROOT_KEY", _cfg.UnkeyRootKey);
            AddIfPresent("CONFIGCAT_SDK_KEY", _cfg.ConfigCatSdkKey);
            AddIfPresent("POEDITOR_API_TOKEN", _cfg.PoEditorApiToken);
            AddIfPresent("RESEND_API_KEY", _cfg.ResendApiKey);
        }

        var cpCfg = _cloudParty.GetRawConfig();
        AddIfPresent("UPSTASH_REDIS_REST_TOKEN", cpCfg.BackupKvRelayToken);

        if (_aiRouter != null)
        {
            var aiSnap = _aiRouter.GetRawConfigSnapshot();
            AddIfPresent("HUGGINGFACE_TOKEN", aiSnap.HuggingFaceToken);
            foreach (var p in aiSnap.CloudProviders)
            {
                if (p.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase)) continue;
                string opKey = AiHybridRouterAndVisionService.MapProviderIdTo1PasswordKeyName(p.Id);
                if (!string.IsNullOrEmpty(opKey))
                    AddIfPresent(opKey, p.ApiKey);
            }
        }

        if (_sentry != null)
        {
            var (dsn, hbKey) = _sentry.GetRawTelemetrySecretsSnapshot();
            AddIfPresent("SENTRY_DSN", dsn);
            AddIfPresent("HONEYBADGER_API_KEY", hbKey);
        }

        return collected;
    }

    private int ScrubVerifiedWave5SecretsFromDisk(ISet<string> verifiedKeys)
    {
        if (verifiedKeys.Count == 0) return 0;
        int scrubbed = 0;
        lock (_lock)
        {
            void Scrub(string keyName, Func<string> getter, Action<string> setter)
            {
                if (verifiedKeys.Contains(keyName) && !string.IsNullOrWhiteSpace(getter()))
                {
                    setter("");
                    scrubbed++;
                }
            }

            Scrub("CARTESIA_API_KEY", () => _cfg.CartesiaApiKey, v => _cfg.CartesiaApiKey = v);
            Scrub("ELEVENLABS_API_KEY", () => _cfg.ElevenLabsApiKey, v => _cfg.ElevenLabsApiKey = v);
            Scrub("DEEPGRAM_API_KEY", () => _cfg.DeepgramApiKey, v => _cfg.DeepgramApiKey = v);
            Scrub("GROQ_API_KEY", () => _cfg.GroqApiKey, v => _cfg.GroqApiKey = v);
            Scrub("GLADIA_API_KEY", () => _cfg.GladiaApiKey, v => _cfg.GladiaApiKey = v);
            Scrub("FIRECRAWL_API_KEY", () => _cfg.FirecrawlApiKey, v => _cfg.FirecrawlApiKey = v);
            Scrub("TAVILY_API_KEY", () => _cfg.TavilyApiKey, v => _cfg.TavilyApiKey = v);
            Scrub("EXA_API_KEY", () => _cfg.ExaApiKey, v => _cfg.ExaApiKey = v);
            Scrub("BRAVE_API_KEY", () => _cfg.BraveApiKey, v => _cfg.BraveApiKey = v);
            Scrub("ANCHOR_API_KEY", () => _cfg.AnchorBrowserApiKey, v => _cfg.AnchorBrowserApiKey = v);
            Scrub("LLAMA_CLOUD_API_KEY", () => _cfg.LlamaCloudApiKey, v => _cfg.LlamaCloudApiKey = v);
            Scrub("LIVEKIT_API_KEY", () => _cfg.LiveKitApiKey, v => _cfg.LiveKitApiKey = v);
            Scrub("LIVEKIT_API_SECRET", () => _cfg.LiveKitApiSecret, v => _cfg.LiveKitApiSecret = v);
            Scrub("MODAL_AUTH_TOKEN", () => _cfg.ModalAuthToken, v => _cfg.ModalAuthToken = v);
            Scrub("FAL_API_KEY", () => _cfg.FalApiKey, v => _cfg.FalApiKey = v);
            Scrub("UNKEY_ROOT_KEY", () => _cfg.UnkeyRootKey, v => _cfg.UnkeyRootKey = v);
            Scrub("CONFIGCAT_SDK_KEY", () => _cfg.ConfigCatSdkKey, v => _cfg.ConfigCatSdkKey = v);
            Scrub("POEDITOR_API_TOKEN", () => _cfg.PoEditorApiToken, v => _cfg.PoEditorApiToken = v);
            Scrub("RESEND_API_KEY", () => _cfg.ResendApiKey, v => _cfg.ResendApiKey = v);

            _cfg.OnePasswordCliEnabled = true;
            SaveConfigLocked();
        }
        return scrubbed;
    }

    public async Task<object> ExportLocalSecretsTo1PasswordVaultAsync(
        bool scrubPlaintextFromDiskAfterSync = false,
        CancellationToken ct = default)
    {
        if (PcProfileManager.PortableIsolatedMode)
        {
            return new
            {
                ok = false,
                opDetected = false,
                opDesktopInstalled = false,
                syncedCount = 0,
                scrubbedCount = 0,
                message = "Isolated test mode — skipping host 1Password CLI invocation so zero desktop prompts are triggered."
            };
        }

        string? opExe = ResolveOpCliExe();
        bool desktopInstalled = Is1PasswordDesktopInstalled();
        if (string.IsNullOrEmpty(opExe))
        {
            return new
            {
                ok = false,
                opDetected = false,
                opDesktopInstalled = desktopInstalled,
                syncedCount = 0,
                scrubbedCount = 0,
                message = "1Password CLI (op.exe) is not installed yet (install via: winget install --id AgileBits.1Password.CLI -e). Local keys remain safely untouched."
            };
        }

        string vaultName;
        lock (_lock) vaultName = Extract1PasswordVaultName(_cfg.OnePasswordVaultPrefix);

        // Pre-flight check: verify 1Password Desktop CLI bridge or service account is connected & unlocked
        ExecResult acctChk;
        try
        {
            acctChk = await RunOpCliClosedStdinAsync(opExe, new[] { "account", "list", "--format=json" }, timeoutMs: 4000);
        }
        catch (Exception ex)
        {
            return new
            {
                ok = false,
                opDetected = true,
                opDesktopInstalled = desktopInstalled,
                syncedCount = 0,
                scrubbedCount = 0,
                message = $"Could not invoke 1Password CLI: {ProcessRunner.SanitizeSingleLine(ex.Message, 140)}"
            };
        }

        if (acctChk.ExitCode != 0 || string.IsNullOrWhiteSpace(acctChk.StdOut) || acctChk.StdOut.Trim() == "[]")
        {
            return new
            {
                ok = false,
                needsDesktopCliToggle = true,
                opDetected = true,
                opDesktopInstalled = desktopInstalled,
                syncedCount = 0,
                scrubbedCount = 0,
                message = desktopInstalled
                    ? "1Password Desktop & op CLI are installed! Sign in to my.1password.eu inside 1Password Desktop -> Settings -> Developer -> tick 'Integrate with 1Password CLI', then click 'Push Local Keys -> op://UCC' again."
                    : "No 1Password account is connected to op CLI yet. Install/open 1Password Desktop -> Settings -> Developer -> tick 'Integrate with 1Password CLI'."
            };
        }

        var localSecrets = CollectNonEmptyLocalSecretsSnapshot();
        if (localSecrets.Count == 0)
        {
            return new
            {
                ok = true,
                opDetected = true,
                opDesktopInstalled = desktopInstalled,
                vault = $"op://{vaultName}",
                syncedCount = 0,
                scrubbedCount = 0,
                message = $"No plaintext keys found on disk to export (already hydrated {_opVaultSecrets.Count} key(s) in memory from op://{vaultName})."
            };
        }

        // Ensure vault exists (prompts Windows Hello / 1Password unlock once if locked)
        var vaultGet = await RunOpCliClosedStdinAsync(opExe, new[] { "vault", "get", vaultName, "--format=json" }, timeoutMs: 25000);
        if (vaultGet.ExitCode != 0)
        {
            var vaultCreate = await RunOpCliClosedStdinAsync(opExe, new[] { "vault", "create", vaultName, "--description", "Ultimate Control Center API Credentials", "--format=json" }, timeoutMs: 25000);
            if (vaultCreate.ExitCode != 0)
            {
                return new
                {
                    ok = false,
                    opDetected = true,
                    opDesktopInstalled = desktopInstalled,
                    syncedCount = 0,
                    scrubbedCount = 0,
                    message = $"1Password vault '{vaultName}' is locked or authorization was cancelled ({ProcessRunner.SanitizeSingleLine(vaultCreate.StdErr, 140)}). Local keys were left untouched."
                };
            }
        }

        var syncedNames = new List<string>();
        var verifiedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (keyName, secretValue) in localSecrets)
        {
            ct.ThrowIfCancellationRequested();
            bool wroteOk = false;

            // Check if item already exists in vault; if so, update via shredded template file + < NUL (never passing secret on command line!)
            var existing = await RunOpCliClosedStdinAsync(opExe, new[] { "item", "get", keyName, "--vault", vaultName, "--format=json" }, timeoutMs: 8000);
            if (existing.ExitCode == 0 && !string.IsNullOrWhiteSpace(existing.StdOut))
            {
                try
                {
                    var node = JsonNode.Parse(existing.StdOut)?.AsObject();
                    string? itemId = node?["id"]?.GetValue<string>();
                    if (node != null && !string.IsNullOrWhiteSpace(itemId))
                    {
                        var fieldsArr = node["fields"] as JsonArray ?? new JsonArray();
                        node["fields"] = fieldsArr;
                        bool updatedField = false;
                        foreach (var fNode in fieldsArr)
                        {
                            if (fNode is JsonObject fObj)
                            {
                                string fId = fObj["id"]?.GetValue<string>() ?? "";
                                string fLabel = fObj["label"]?.GetValue<string>() ?? "";
                                if (fId.Equals("credential", StringComparison.OrdinalIgnoreCase)
                                    || fLabel.Equals("credential", StringComparison.OrdinalIgnoreCase)
                                    || fId.Equals("password", StringComparison.OrdinalIgnoreCase))
                                {
                                    fObj["value"] = secretValue;
                                    updatedField = true;
                                    break;
                                }
                            }
                        }
                        if (!updatedField)
                        {
                            fieldsArr.Add(new JsonObject
                            {
                                ["id"] = "credential",
                                ["label"] = "credential",
                                ["type"] = "CONCEALED",
                                ["value"] = secretValue
                            });
                        }

                        var editRes = await RunOpProcessWithTemplateFileAsync(
                            opExe,
                            new[] { "item", "edit", itemId },
                            node.ToJsonString(),
                            new[] { "--vault", vaultName, "--format=json" },
                            timeoutMs: 15000);
                        wroteOk = editRes.ExitCode == 0;
                    }
                }
                catch { }
            }

            if (!wroteOk)
            {
                string templateJson = Build1PasswordApiCredentialTemplateJson(keyName, secretValue);
                var createRes = await RunOpProcessWithTemplateFileAsync(
                    opExe,
                    new[] { "item", "create" },
                    templateJson,
                    new[] { "--vault", vaultName, "--format=json" },
                    timeoutMs: 15000);
                wroteOk = createRes.ExitCode == 0;
            }

            if (!wroteOk) continue;

            // Round-trip verify via op read BEFORE marking verified or scrubbing disk plaintext!
            var readBack = await RunOpCliClosedStdinAsync(
                opExe,
                new[] { "read", "--no-newline", $"op://{vaultName}/{keyName}/credential" },
                timeoutMs: 8000);
            string readVal = (readBack.StdOut ?? "").Trim();
            byte[] aBytes = Encoding.UTF8.GetBytes(secretValue);
            byte[] bBytes = Encoding.UTF8.GetBytes(readVal);
            if (readBack.ExitCode == 0 && aBytes.Length == bBytes.Length && CryptographicOperations.FixedTimeEquals(aBytes, bBytes))
            {
                _opVaultSecrets[keyName] = secretValue;
                syncedNames.Add(keyName);
                verifiedSet.Add(keyName);
            }
        }

        lock (_lock)
        {
            if (verifiedSet.Count > 0)
            {
                // Only enable startup CLI mode if plaintext keys were scrubbed from disk (prevents unwanted boot password prompts!)
                if (scrubPlaintextFromDiskAfterSync)
                    _cfg.OnePasswordCliEnabled = true;
                _cfg.OnePasswordVaultPrefix = $"op://{vaultName}";
                SaveConfigLocked();
            }
        }

        int scrubbedCount = 0;
        if (scrubPlaintextFromDiskAfterSync && verifiedSet.Count > 0)
        {
            scrubbedCount += ScrubVerifiedWave5SecretsFromDisk(verifiedSet);
            if (verifiedSet.Contains("UPSTASH_REDIS_REST_TOKEN") && _cloudParty.ScrubBackupKvTokenFromDisk())
                scrubbedCount++;
            if (_aiRouter != null)
                scrubbedCount += _aiRouter.ScrubSecretsFromDisk(verifiedSet);
            if (_sentry != null)
                scrubbedCount += _sentry.ScrubTelemetrySecretsFromDisk(verifiedSet);
        }

        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Synced {verifiedSet.Count} Key(s) to 1Password (op://{vaultName})",
            summary: scrubPlaintextFromDiskAfterSync
                ? $"Verified {verifiedSet.Count} item(s) in op://{vaultName} and scrubbed {scrubbedCount} plaintext disk field(s)."
                : $"Verified {verifiedSet.Count} item(s) in op://{vaultName} and enabled in-memory 1Password CLI hydration.",
            severity: verifiedSet.Count > 0 ? "success" : "warn",
            refreshTargets: new[] { "wave5", "dashboard" },
            source: "1Password Vault Sync");

        return new
        {
            ok = verifiedSet.Count > 0,
            opDetected = true,
            opDesktopInstalled = desktopInstalled,
            vault = $"op://{vaultName}",
            attemptedCount = localSecrets.Count,
            syncedCount = verifiedSet.Count,
            syncedKeys = syncedNames,
            scrubbedCount,
            message = verifiedSet.Count > 0
                ? $"Synced & round-trip verified {verifiedSet.Count}/{localSecrets.Count} secret(s) in 1Password (op://{vaultName}){(scrubbedCount > 0 ? $" — scrubbed {scrubbedCount} plaintext key(s) from local JSON files!" : "!")}"
                : $"Could not write items to op://{vaultName} — check that vault write permission is allowed in 1Password Desktop."
        };
    }

    public async Task<object> HydrateFrom1PasswordCliAsync(CancellationToken ct = default)
    {
        if (PcProfileManager.PortableIsolatedMode)
        {
            return new
            {
                ok = false,
                opDetected = false,
                opDesktopInstalled = false,
                hydratedCount = 0,
                usedLocalFallback = true,
                message = "Isolated test mode — skipping host 1Password CLI."
            };
        }

        Wave5PerksConfig snap;
        lock (_lock) snap = _cfg;

        string? opExe = ResolveOpCliExe();
        if (string.IsNullOrEmpty(opExe))
        {
            return new
            {
                ok = false,
                opDetected = false,
                opDesktopInstalled = Is1PasswordDesktopInstalled(),
                usedLocalFallback = true,
                message = "1Password CLI (op.exe) is not installed — using local AtomicJsonStore config safely."
            };
        }

        // Direct op.exe call (NO cmd.exe wrapper!) so 1Password Desktop sees UltimateControlCenter.exe as a single stable parent process
        try
        {
            var acctChk = await _runner.RunProcessAsync(opExe, new[] { "account", "list", "--format=json" }, timeoutMs: 2500);
            if (acctChk.ExitCode != 0 || string.IsNullOrWhiteSpace(acctChk.StdOut) || acctChk.StdOut.Trim() == "[]")
            {
                return new
                {
                    ok = true,
                    opDetected = true,
                    opDesktopInstalled = Is1PasswordDesktopInstalled(),
                    hydratedCount = 0,
                    usedLocalFallback = true,
                    message = "1Password Desktop & op CLI v2 installed ✓ — enable 'Integrate with 1Password CLI' in 1Password Desktop -> Settings -> Developer to hydrate op://UCC secrets (using local config fallback cleanly)."
                };
            }
        }
        catch { }

        string vaultName = Extract1PasswordVaultName(snap.OnePasswordVaultPrefix);
        string prefix = $"op://{vaultName}";

        // ONE single op.exe process listing items + ONE single `op inject` batch file call (at most 1 prompt ever, NEVER 30!)
        var existingTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var listRes = await _runner.RunProcessAsync(opExe, new[] { "item", "list", "--vault", vaultName, "--format=json" }, timeoutMs: 12000);
            if (listRes.ExitCode == 0 && !string.IsNullOrWhiteSpace(listRes.StdOut))
            {
                using var doc = JsonDocument.Parse(listRes.StdOut);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (el.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String)
                        {
                            string title = (tEl.GetString() ?? "").Trim();
                            if (!string.IsNullOrEmpty(title)) existingTitles.Add(title);
                        }
                    }
                }
            }
        }
        catch { }

        // Only hydrate keys that exist in the vault AND are not already present on disk
        var alreadyOnDisk = CollectNonEmptyLocalSecretsSnapshot();
        var keysToHydrate = AllSupported1PasswordSecretNames
            .Where(k => existingTitles.Contains(k) && !alreadyOnDisk.ContainsKey(k))
            .ToList();

        int hydrated = 0;
        if (keysToHydrate.Count > 0)
        {
            string tmpIn = Path.Combine(Path.GetTempPath(), $"ucc_op_inj_in_{Guid.NewGuid():N}.txt");
            string tmpOut = Path.Combine(Path.GetTempPath(), $"ucc_op_inj_out_{Guid.NewGuid():N}.txt");
            try
            {
                var sb = new StringBuilder();
                foreach (var k in keysToHydrate)
                    sb.Append(k).Append('=').Append("{{ ").Append(prefix).Append('/').Append(k).Append("/credential }}").Append('\n');
                await File.WriteAllTextAsync(tmpIn, sb.ToString(), new UTF8Encoding(false), ct);

                var injRes = await _runner.RunProcessAsync(
                    opExe,
                    new[] { "inject", "--no-warning", "-f", "-i", tmpIn, "-o", tmpOut },
                    timeoutMs: 15000);

                if (injRes.ExitCode == 0 && File.Exists(tmpOut))
                {
                    foreach (var line in await File.ReadAllLinesAsync(tmpOut, Encoding.UTF8, ct))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line[..eq].Trim();
                        string v = line[(eq + 1)..].Trim();
                        if (!string.IsNullOrEmpty(v) && !v.StartsWith("{{", StringComparison.Ordinal))
                        {
                            _opVaultSecrets[k] = v;
                            hydrated++;
                        }
                    }
                }
            }
            catch { }
            finally
            {
                foreach (var f in new[] { tmpIn, tmpOut })
                {
                    try
                    {
                        if (File.Exists(f))
                        {
                            File.WriteAllText(f, "", new UTF8Encoding(false));
                            File.Delete(f);
                        }
                    }
                    catch { }
                }
            }
        }

        return new
        {
            ok = true,
            opDetected = true,
            opDesktopInstalled = Is1PasswordDesktopInstalled(),
            vaultItemsFound = existingTitles.Count,
            hydratedCount = hydrated,
            usedLocalFallback = hydrated == 0,
            message = hydrated > 0
                ? $"Hydrated {hydrated} missing secret(s) in ONE batch call from 1Password ({prefix}) — zero repeated prompts!"
                : (existingTitles.Count > 0
                    ? $"Verified {existingTitles.Count} key(s) backed up in {prefix} (all active keys are already present locally — zero prompts needed!)."
                    : $"1Password CLI connected, no items in {prefix} yet — using local config fallback.")
        };
    }

    public static string? ResolveOpCliExe()
    {
        string? onPath = FindExecutableOnPath("op.exe");
        if (!string.IsNullOrEmpty(onPath)) return onPath;

        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localApp))
        {
            string wingetLink = Path.Combine(localApp, @"Microsoft\WinGet\Links\op.exe");
            if (File.Exists(wingetLink)) return wingetLink;

            string wingetPkgs = Path.Combine(localApp, @"Microsoft\WinGet\Packages");
            if (Directory.Exists(wingetPkgs))
            {
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(wingetPkgs, "AgileBits.1Password.CLI*"))
                    {
                        string direct = Path.Combine(dir, "op.exe");
                        if (File.Exists(direct)) return direct;
                        string? nested = Directory.EnumerateFiles(dir, "op.exe", SearchOption.AllDirectories).FirstOrDefault();
                        if (!string.IsNullOrEmpty(nested)) return nested;
                    }
                }
                catch { }
            }
        }

        string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"1Password CLI\op.exe");
        return File.Exists(pf) ? pf : null;
    }

    private static string? FindExecutableOnPath(string exeName)
    {
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    private static string? ResolveFfmpegExe()
    {
        string resolved = UniversalPlatformResolver.ResolveToolExe("ffmpeg", PcProfileManager.Current.FfmpegExe);
        if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
            return resolved;

        string[] local =
        {
            Path.Combine(ProcessRunner.GameToolsDir, @"Tools\ffmpeg\bin\ffmpeg.exe"),
            Path.Combine(ProcessRunner.GameToolsDir, @"Tools\ffmpeg\ffmpeg.exe"),
            Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\ffmpeg\ffmpeg.exe")
        };
        foreach (var p in local) if (File.Exists(p)) return p;
        return FindExecutableOnPath("ffmpeg.exe");
    }

    public void Dispose()
    {
        try { _bgCts.Cancel(); } catch { }
        try { _pollWakeCts.Cancel(); } catch { }
    }
}
