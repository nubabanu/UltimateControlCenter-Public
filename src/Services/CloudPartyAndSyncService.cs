using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UltimateControlCenter.Services;

#region Cloud Party Relay & Encrypted Sync Models

public sealed class CloudPartySyncConfig
{
    public string TransportMode { get; set; } = "auto"; // auto | cloudflare | custom_relay | backup_kv | lan_tailscale_only | offline
    public bool CloudRelayEnabled { get; set; } = true;
    public string RelayBaseUrl { get; set; } = "https://ucc.zuhal.dev";
    public string SecondaryRelayBaseUrl { get; set; } = "https://ucc.zuhalkaradavut.me";
    public string OriginFallbackBaseUrl { get; set; } = "https://ucc-party-relay.sicimzuhal.workers.dev";
    public string CustomRelayBaseUrl { get; set; } = "";
    // Optional Multi-Cloud Backup Relay (Upstash Redis REST or Turso Edge SQLite HTTP over standard HTTPS 443)
    public string BackupKvRelayType { get; set; } = "none"; // none | upstash_redis | turso_http
    public string BackupKvRelayUrl { get; set; } = "";
    public string BackupKvRelayToken { get; set; } = "";
    // Room-Token Cloud Turbo Proxy (Zero raw API keys in client ZIP; auto-falls back 100% to local Whisper / DuckDuckGo!)
    public string CloudTurboVoiceMode { get; set; } = "auto_turbo";  // auto_turbo | local_only
    public string CloudTurboSearchMode { get; set; } = "auto_turbo"; // auto_turbo | local_only
    // Optional Client-Side LiveKit / Custom TURN over TLS 443 for strict CGNAT WebRTC
    public string CustomTurnUrl { get; set; } = "";
    public string CustomTurnUsername { get; set; } = "";
    public string CustomTurnCredential { get; set; } = "";
    public string RoomId { get; set; } = "ucc_" + Guid.NewGuid().ToString("N")[..10];
    public string RoomToken { get; set; } = Guid.NewGuid().ToString("N")[..20];
    public string EncryptionPassphrase { get; set; } = ""; // Client-side AES-256-GCM passphrase (falls back to RoomToken)
    public bool WatchPartyCloudSyncEnabled { get; set; } = true;
    public bool AutoConnectOnBoot { get; set; } = false;            // User-configurable Auto vs Manual connect!
    public bool AutoBroadcastPresence { get; set; } = true;         // Toggleable presence heartbeat while connected
    public bool AutoPushEncryptedSyncOnExit { get; set; } = false;  // Opt-in automatic E2E backup push on shutdown
    public string SyncBackend { get; set; } = "auto"; // auto | cloudflare | backup_kv | local_folder | disabled
    public string LocalSyncFolder { get; set; } = ""; // Offline/Google Drive/Syncthing folder alternative!
    public bool SyncJournalAndRatings { get; set; } = true;
    public bool SyncCustomizations { get; set; } = true;
    public bool SyncLudusaviIndex { get; set; } = true;
}

public sealed record CloudPeerPresence(
    string PeerId,
    string Nickname,
    string Activity,
    int Fps,
    string Gpu,
    long LastSeenMs
);

public sealed record CloudWatchSyncState(
    bool Active,
    string Title,
    string Domain,
    bool IsPlaying,
    double PositionSec,
    int AudioTrackId,
    int SubTrackId,
    long Revision,
    string UpdatedBy,
    long ServerTimeMs
);

public sealed record CloudLobbySyncState(
    bool Active,
    string Game,
    string HostNickname,
    string JoinNote,
    int Port,
    string HostIp,
    long ServerTimeMs
);

public sealed record CloudPeerVoiceState(
    string PeerId,
    string Nickname,
    bool Active,
    bool MicMuted,
    bool SharingScreen,
    string Topology,
    long ServerTimeMs
);

#endregion

/// <summary>
/// v10.14 Zero-Tailscale Cloud Party Relay (Cloudflare Workers + SQLite Durable Object WebSockets)
/// + End-to-End Client-Encrypted (AES-256-GCM) Sync for Co-Op Journal, Boss Checklists, Taste Ratings &amp; Ludusavi Index.
/// 100% toggleable with automatic failover to LAN/Tailscale P2P &amp; Local/Google-Drive Sync Folder when offline or disabled.
/// </summary>
public sealed class CloudPartyAndSyncService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    { Timeout = TimeSpan.FromSeconds(12) };

    private readonly ProcessRunner _runner;
    private readonly string _cfgPath;
    private readonly string _peerId;
    private readonly Lock _lock = new();
    private CloudPartySyncConfig _cfg;

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _wsCts;
    private readonly SemaphoreSlim _wsSendLock = new(1, 1);
    private volatile bool _wsConnected;
    private string _activeTransport = "standby"; // cloudflare_ws | cloudflare_http | custom_relay | lan_tailscale_fallback | offline
    private string _lastStatusNote = "Ready (Zero-Tailscale Cloud Relay armed with automatic LAN/Tailscale fallback)";
    private List<CloudPeerPresence> _peers = new();
    private CloudWatchSyncState? _latestWatchState;
    private CloudLobbySyncState? _latestLobbyState;
    private readonly ConcurrentDictionary<string, CloudPeerVoiceState> _peerVoiceStates = new(StringComparer.OrdinalIgnoreCase);
    private string _lastRemoteSyncSlot = "";
    private long _lastRemoteSyncUpdatedAtMs;
    private DateTime _lastSyncPushUtc = DateTime.MinValue;
    private DateTime _lastSyncPullUtc = DateTime.MinValue;

    public event Action<CloudWatchSyncState>? OnRemoteWatchSyncReceived;
    public event Action<CloudLobbySyncState>? OnRemoteLobbySyncReceived;
    public event Action<string, long>? OnRemoteSyncUpdated;
    public event Action<string, string>? OnFriendOnlineOrInviteEvent; // (kind: "friend_online"|"watch_invite", summary)
    public event Action<List<string>>? OnSyncFilesRestored;
    public event Action<string>? OnRawWebRtcSignalJsonReceived;
    public event Action<string>? OnTorrentSwarmJsonReceived;
    private readonly HashSet<string> _seenOnlinePeerIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<JsonElement> _pendingWebRtcSignals = new();
    private string _lastHealthyRelayUrl = "";
    private X25519DiffieHellman? _localX25519PrivateKey;
    private byte[]? _localX25519PublicSpki;
    private string? _localX25519PublicBase64;

    public string PeerId => _peerId;
    public CloudLobbySyncState? LatestLobbyState { get { lock (_lock) return _latestLobbyState; } }
    public string LastRemoteSyncSlot { get { lock (_lock) return _lastRemoteSyncSlot; } }
    public long LastRemoteSyncUpdatedAtMs { get { lock (_lock) return _lastRemoteSyncUpdatedAtMs; } }

    public CloudPartySyncConfig GetRawConfig() { lock (_lock) return _cfg; }
    public bool IsConnected => _wsConnected;

    public List<CloudPeerPresence> GetPeersSnapshot()
    {
        lock (_lock) return _peers.ToList();
    }

    public static string DeriveDeterministicCloudRoomId(string roomKey)
    {
        string clean = System.Text.RegularExpressions.Regex.Replace(roomKey ?? "", @"[^A-Za-z0-9]", "").ToLowerInvariant();
        if (clean.Length < 6) clean = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(roomKey ?? "ucc"))).ToLowerInvariant();
        return "rm_" + clean[..Math.Min(12, clean.Length)];
    }

    public string BuildInternetInviteFromP2pKey(string roomKey, string nickname, bool autoConnectHostInBackground = true)
    {
        string roomId = DeriveDeterministicCloudRoomId(roomKey);
        string baseUrl;
        bool needConnect = false;
        lock (_lock)
        {
            baseUrl = ResolveActiveRelayBaseUrl(_cfg);
            if (_cfg.RoomId.StartsWith("ucc_", StringComparison.OrdinalIgnoreCase) || string.Equals(_cfg.RoomId, roomId, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(_cfg.RoomId, roomId, StringComparison.Ordinal) || !string.Equals(_cfg.RoomToken, roomKey, StringComparison.Ordinal))
                {
                    _cfg.RoomId = roomId;
                    _cfg.RoomToken = roomKey;
                    SaveConfig(_cfg);
                    needConnect = true;
                }
            }
            else
            {
                // Keep user's custom roomId/roomToken if they explicitly joined a custom room
                roomId = _cfg.RoomId;
                roomKey = _cfg.RoomToken;
            }
            if (!_wsConnected) needConnect = true;
        }

        if (autoConnectHostInBackground && needConnect && !PcProfileManager.PortableIsolatedMode && ShouldBroadcastWatchParty())
        {
            _ = Task.Run(async () =>
            {
                try { await ConnectCloudRoomAsync(nickname); } catch { }
            });
        }

        return $"ucc-cloud://{Uri.EscapeDataString(baseUrl)}/{roomId}?token={Uri.EscapeDataString(roomKey)}&nick={Uri.EscapeDataString(nickname ?? "Friend")}";
    }

    public async Task<(bool Ok, string RoomId, string Message)> JoinDeterministicRoomFromP2pKeyAsync(string roomKey, string? nickname = null, CancellationToken ct = default)
    {
        string roomId = DeriveDeterministicCloudRoomId(roomKey);
        lock (_lock)
        {
            _cfg.RoomId = roomId;
            _cfg.RoomToken = roomKey;
            _cfg.CloudRelayEnabled = true;
            if (_cfg.TransportMode is "offline" or "lan_tailscale_only") _cfg.TransportMode = "auto";
            SaveConfig(_cfg);
        }
        await ConnectCloudRoomAsync(nickname, ct);
        return (_wsConnected, roomId, _lastStatusNote);
    }

    public bool ShouldBroadcastWatchParty()
    {
        lock (_lock) return _cfg.CloudRelayEnabled && _cfg.WatchPartyCloudSyncEnabled && _cfg.TransportMode is not ("offline" or "lan_tailscale_only");
    }

    public CloudPartyAndSyncService(ProcessRunner runner)
    {
        _runner = runner;
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(ccDir);
        _cfgPath = Path.Combine(ccDir, "cloud-party-sync.json");
        _peerId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName + "|" + Environment.UserName + "|cloud")))[..12].ToLowerInvariant();
        _cfg = LoadConfig();
    }

    private CloudPartySyncConfig LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                var loaded = JsonSerializer.Deserialize<CloudPartySyncConfig>(File.ReadAllText(_cfgPath), JsonOpts);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.RoomId)) loaded.RoomId = "ucc_" + Guid.NewGuid().ToString("N")[..10];
                    if (string.IsNullOrWhiteSpace(loaded.RoomToken) || loaded.RoomToken.Length < 10) loaded.RoomToken = Guid.NewGuid().ToString("N")[..20];
                    if (string.IsNullOrWhiteSpace(loaded.RelayBaseUrl) ||
                        loaded.RelayBaseUrl.Equals("https://ucc-party-relay.sicimzuhal.workers.dev", StringComparison.OrdinalIgnoreCase))
                        loaded.RelayBaseUrl = "https://ucc.zuhal.dev";
                    if (string.IsNullOrWhiteSpace(loaded.SecondaryRelayBaseUrl))
                        loaded.SecondaryRelayBaseUrl = "https://ucc.zuhalkaradavut.me";
                    if (string.IsNullOrWhiteSpace(loaded.OriginFallbackBaseUrl))
                        loaded.OriginFallbackBaseUrl = "https://ucc-party-relay.sicimzuhal.workers.dev";
                    return loaded;
                }
            }
        }
        catch { }
        var fresh = new CloudPartySyncConfig();
        SaveConfig(fresh);
        return fresh;
    }

    private void SaveConfig(CloudPartySyncConfig? cfg = null)
    {
        try
        {
            AtomicJsonStore.WriteJson(_cfgPath, cfg ?? _cfg, JsonOpts);
        }
        catch { }
    }

    public List<string> GetOrderedRelayBaseUrls(CloudPartySyncConfig? cfgOverride = null)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = cfgOverride ?? _cfg;
        var list = new List<string>();
        void AddUrl(string? u)
        {
            string clean = (u ?? "").Trim().TrimEnd('/');
            if (clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (!list.Contains(clean, StringComparer.OrdinalIgnoreCase))
                    list.Add(clean);
            }
        }

        if (cfg.TransportMode == "custom_relay" && !string.IsNullOrWhiteSpace(cfg.CustomRelayBaseUrl))
        {
            AddUrl(cfg.CustomRelayBaseUrl);
            return list;
        }
        if (!string.IsNullOrWhiteSpace(_lastHealthyRelayUrl)) AddUrl(_lastHealthyRelayUrl);
        AddUrl(cfg.RelayBaseUrl);
        AddUrl("https://ucc.zuhal.dev");
        AddUrl(cfg.SecondaryRelayBaseUrl);
        AddUrl("https://ucc.zuhalkaradavut.me");
        AddUrl(cfg.OriginFallbackBaseUrl);
        AddUrl("https://ucc-party-relay.sicimzuhal.workers.dev");
        return list;
    }

    private string ResolveActiveRelayBaseUrl(CloudPartySyncConfig cfg)
    {
        if (cfg.TransportMode == "custom_relay" && !string.IsNullOrWhiteSpace(cfg.CustomRelayBaseUrl))
            return cfg.CustomRelayBaseUrl.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(_lastHealthyRelayUrl))
            return _lastHealthyRelayUrl;
        return (string.IsNullOrWhiteSpace(cfg.RelayBaseUrl) ? "https://ucc.zuhal.dev" : cfg.RelayBaseUrl).Trim().TrimEnd('/');
    }

    private async Task<HttpResponseMessage?> SendWithRelayFailoverAsync(
        Func<string, HttpRequestMessage> requestBuilder,
        TimeSpan perAttemptTimeout,
        CancellationToken ct = default)
    {
        var urls = GetOrderedRelayBaseUrls();
        foreach (var baseUrl in urls)
        {
            try
            {
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(perAttemptTimeout);
                using var req = requestBuilder(baseUrl);
                var resp = await SharedHttp.SendAsync(req, attemptCts.Token);
                if ((int)resp.StatusCode < 500)
                {
                    _lastHealthyRelayUrl = baseUrl;
                    return resp;
                }
                resp.Dispose();
            }
            catch
            {
                // Try next relay domain automatically!
            }
        }
        return null;
    }

    private string ResolveEffectivePassphrase(CloudPartySyncConfig cfg) =>
        !string.IsNullOrWhiteSpace(cfg.EncryptionPassphrase) ? cfg.EncryptionPassphrase : cfg.RoomToken;

    public (string PrimaryRelay, string SecondaryRelay, string RoomId, string RoomToken) GetRelayCredentials()
    {
        lock (_lock)
        {
            string primary = ResolveActiveRelayBaseUrl(_cfg);
            string secondary = string.IsNullOrWhiteSpace(_cfg.SecondaryRelayBaseUrl)
                ? "https://ucc.zuhalkaradavut.me"
                : _cfg.SecondaryRelayBaseUrl.Trim().TrimEnd('/');
            string roomId = string.IsNullOrWhiteSpace(_cfg.RoomId) ? "ucc_default" : _cfg.RoomId.Trim();
            string token = (_cfg.RoomToken ?? "").Trim();
            return (primary, secondary, roomId, token);
        }
    }

    public object GetStatus()
    {
        CloudPartySyncConfig cfg;
        List<CloudPeerPresence> peers;
        CloudWatchSyncState? watch;
        CloudLobbySyncState? lobby;
        string lastRemSlot;
        long lastRemMs;
        lock (_lock)
        {
            cfg = _cfg;
            peers = _peers.ToList();
            watch = _latestWatchState;
            lobby = _latestLobbyState;
            lastRemSlot = _lastRemoteSyncSlot;
            lastRemMs = _lastRemoteSyncUpdatedAtMs;
        }
        var voiceStates = _peerVoiceStates.Values.OrderByDescending(v => v.ServerTimeMs).ToList();
        string baseUrl = ResolveActiveRelayBaseUrl(cfg);
        string shareCode = $"ucc-cloud://{Uri.EscapeDataString(baseUrl)}/{cfg.RoomId}?token={cfg.RoomToken}";
        return new
        {
            ok = true,
            connected = _wsConnected,
            activeTransport = _activeTransport,
            statusNote = _lastStatusNote,
            peerId = _peerId,
            x25519PublicKey = X25519ForwardSecrecyHelper.IsSupported ? GetLocalX25519PublicKeyBase64() : "",
            shareCode,
            portalUrl = baseUrl,
            relayDomains = GetOrderedRelayBaseUrls(cfg),
            peers,
            watchState = watch,
            lobbyState = lobby,
            latestLobbyState = lobby,
            voiceStates,
            lastRemoteSyncSlot = lastRemSlot,
            lastRemoteSyncUpdatedAtMs = lastRemMs,
            lastRemoteSyncIso = lastRemMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(lastRemMs).UtcDateTime.ToString("O") : "",
            lastSyncPushIso = _lastSyncPushUtc == DateTime.MinValue ? "" : _lastSyncPushUtc.ToString("O"),
            lastSyncPullIso = _lastSyncPullUtc == DateTime.MinValue ? "" : _lastSyncPullUtc.ToString("O"),
            config = new
            {
                transportMode = cfg.TransportMode,
                cloudRelayEnabled = cfg.CloudRelayEnabled,
                relayBaseUrl = cfg.RelayBaseUrl,
                secondaryRelayBaseUrl = cfg.SecondaryRelayBaseUrl,
                customRelayBaseUrl = cfg.CustomRelayBaseUrl,
                backupKvRelayType = cfg.BackupKvRelayType,
                backupKvRelayUrl = cfg.BackupKvRelayUrl,
                hasBackupKvToken = !string.IsNullOrWhiteSpace(ResolveEffectiveBackupKvToken(cfg)),
                cloudTurboVoiceMode = cfg.CloudTurboVoiceMode,
                cloudTurboSearchMode = cfg.CloudTurboSearchMode,
                customTurnUrl = cfg.CustomTurnUrl,
                customTurnUsername = cfg.CustomTurnUsername,
                hasCustomTurnCredential = !string.IsNullOrWhiteSpace(cfg.CustomTurnCredential),
                roomId = cfg.RoomId,
                roomToken = cfg.RoomToken,
                hasCustomPassphrase = !string.IsNullOrWhiteSpace(cfg.EncryptionPassphrase),
                watchPartyCloudSyncEnabled = cfg.WatchPartyCloudSyncEnabled,
                autoConnectOnBoot = cfg.AutoConnectOnBoot,
                autoBroadcastPresence = cfg.AutoBroadcastPresence,
                autoPushEncryptedSyncOnExit = cfg.AutoPushEncryptedSyncOnExit,
                syncBackend = cfg.SyncBackend,
                localSyncFolder = cfg.LocalSyncFolder,
                syncJournalAndRatings = cfg.SyncJournalAndRatings,
                syncCustomizations = cfg.SyncCustomizations,
                syncLudusaviIndex = cfg.SyncLudusaviIndex
            }
        };
    }

    public object UpdateConfig(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("transportMode", out var tm) && tm.ValueKind == JsonValueKind.String)
            {
                string m = (tm.GetString() ?? "auto").Trim().ToLowerInvariant();
                if (m is "auto" or "cloudflare" or "custom_relay" or "backup_kv" or "lan_tailscale_only" or "offline") _cfg.TransportMode = m;
            }
            if (body.TryGetProperty("cloudRelayEnabled", out var ce) && ce.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.CloudRelayEnabled = ce.GetBoolean();
            if (body.TryGetProperty("relayBaseUrl", out var ru) && ru.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(ru.GetString()))
                _cfg.RelayBaseUrl = ru.GetString()!.Trim().TrimEnd('/');
            if (body.TryGetProperty("secondaryRelayBaseUrl", out var sru) && sru.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(sru.GetString()))
                _cfg.SecondaryRelayBaseUrl = sru.GetString()!.Trim().TrimEnd('/');
            if (body.TryGetProperty("customRelayBaseUrl", out var cu) && cu.ValueKind == JsonValueKind.String)
                _cfg.CustomRelayBaseUrl = (cu.GetString() ?? "").Trim().TrimEnd('/');
            if (body.TryGetProperty("backupKvRelayType", out var bkt) && bkt.ValueKind == JsonValueKind.String)
            {
                string v = (bkt.GetString() ?? "none").Trim().ToLowerInvariant();
                if (v is "none" or "upstash_redis" or "turso_http") _cfg.BackupKvRelayType = v;
            }
            if (body.TryGetProperty("backupKvRelayUrl", out var bku) && bku.ValueKind == JsonValueKind.String)
                _cfg.BackupKvRelayUrl = (bku.GetString() ?? "").Trim().TrimEnd('/');
            if (body.TryGetProperty("backupKvRelayToken", out var btok) && btok.ValueKind == JsonValueKind.String)
            {
                string t = (btok.GetString() ?? "").Trim();
                if (t != "••••••••") _cfg.BackupKvRelayToken = t;
            }
            if (body.TryGetProperty("cloudTurboVoiceMode", out var ctv) && ctv.ValueKind == JsonValueKind.String)
            {
                string v = (ctv.GetString() ?? "auto_turbo").Trim().ToLowerInvariant();
                if (v is "auto_turbo" or "local_only") _cfg.CloudTurboVoiceMode = v;
            }
            if (body.TryGetProperty("cloudTurboSearchMode", out var ctsm) && ctsm.ValueKind == JsonValueKind.String)
            {
                string v = (ctsm.GetString() ?? "auto_turbo").Trim().ToLowerInvariant();
                if (v is "auto_turbo" or "local_only") _cfg.CloudTurboSearchMode = v;
            }
            if (body.TryGetProperty("customTurnUrl", out var tu) && tu.ValueKind == JsonValueKind.String)
                _cfg.CustomTurnUrl = (tu.GetString() ?? "").Trim();
            if (body.TryGetProperty("customTurnUsername", out var tus) && tus.ValueKind == JsonValueKind.String)
                _cfg.CustomTurnUsername = (tus.GetString() ?? "").Trim();
            if (body.TryGetProperty("customTurnCredential", out var tcr) && tcr.ValueKind == JsonValueKind.String)
            {
                string tc = (tcr.GetString() ?? "").Trim();
                if (tc != "••••••••") _cfg.CustomTurnCredential = tc;
            }
            if (body.TryGetProperty("roomId", out var ri) && ri.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(ri.GetString()))
                _cfg.RoomId = System.Text.RegularExpressions.Regex.Replace(ri.GetString()!.Trim(), @"[^A-Za-z0-9_-]", "");
            if (body.TryGetProperty("roomToken", out var rt) && rt.ValueKind == JsonValueKind.String && (rt.GetString() ?? "").Trim().Length >= 8)
                _cfg.RoomToken = rt.GetString()!.Trim();
            if (body.TryGetProperty("encryptionPassphrase", out var ep) && ep.ValueKind == JsonValueKind.String)
            {
                string p = (ep.GetString() ?? "").Trim();
                if (p != "••••••••") _cfg.EncryptionPassphrase = p;
            }
            if (body.TryGetProperty("watchPartyCloudSyncEnabled", out var wp) && wp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.WatchPartyCloudSyncEnabled = wp.GetBoolean();
            if (body.TryGetProperty("autoConnectOnBoot", out var acb) && acb.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoConnectOnBoot = acb.GetBoolean();
            if (body.TryGetProperty("autoBroadcastPresence", out var abp) && abp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoBroadcastPresence = abp.GetBoolean();
            if (body.TryGetProperty("autoPushEncryptedSyncOnExit", out var ape) && ape.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoPushEncryptedSyncOnExit = ape.GetBoolean();
            if (body.TryGetProperty("syncBackend", out var sb) && sb.ValueKind == JsonValueKind.String)
            {
                string s = (sb.GetString() ?? "auto").Trim().ToLowerInvariant();
                if (s is "auto" or "cloudflare" or "backup_kv" or "local_folder" or "disabled") _cfg.SyncBackend = s;
            }
            if (body.TryGetProperty("localSyncFolder", out var lf) && lf.ValueKind == JsonValueKind.String)
                _cfg.LocalSyncFolder = (lf.GetString() ?? "").Trim();
            if (body.TryGetProperty("syncJournalAndRatings", out var sj) && sj.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.SyncJournalAndRatings = sj.GetBoolean();
            if (body.TryGetProperty("syncCustomizations", out var sc) && sc.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.SyncCustomizations = sc.GetBoolean();
            if (body.TryGetProperty("syncLudusaviIndex", out var sl) && sl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.SyncLudusaviIndex = sl.GetBoolean();
            SaveConfig();
        }
        return GetStatus();
    }

    public async Task<object> JoinCloudRoomByCodeAsync(string shareCode, string? nickname = null, CancellationToken ct = default)
    {
        string raw = (shareCode ?? "").Trim();
        if (raw.StartsWith("ucc-cloud://", StringComparison.OrdinalIgnoreCase))
        {
            string rest = raw["ucc-cloud://".Length..];
            int qIdx = rest.IndexOf("?token=", StringComparison.OrdinalIgnoreCase);
            if (qIdx < 0) return new { ok = false, message = "Invalid ucc-cloud:// invite code (missing ?token=)." };
            string queryTail = rest[(qIdx + 7)..].Trim();
            int ampIdx = queryTail.IndexOf('&');
            string tok = Uri.UnescapeDataString(ampIdx >= 0 ? queryTail[..ampIdx] : queryTail).Trim();
            string pathPart = rest[..qIdx];
            int lastSlash = pathPart.LastIndexOf('/');
            if (lastSlash < 0) return new { ok = false, message = "Invalid ucc-cloud:// invite code (missing roomId)." };
            string encodedBase = pathPart[..lastSlash];
            string roomId = pathPart[(lastSlash + 1)..];
            string baseUrl = Uri.UnescapeDataString(encodedBase);

            lock (_lock)
            {
                if (Uri.TryCreate(baseUrl, UriKind.Absolute, out _)) _cfg.RelayBaseUrl = baseUrl.TrimEnd('/');
                _cfg.RoomId = roomId;
                _cfg.RoomToken = tok;
                _cfg.CloudRelayEnabled = true;
                if (_cfg.TransportMode is "offline" or "lan_tailscale_only") _cfg.TransportMode = "auto";
                SaveConfig();
            }
        }
        return await ConnectCloudRoomAsync(nickname, ct);
    }

    public async Task<object> ProbeRelayHealthAsync(CancellationToken ct = default)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only")
            return new { ok = true, mode = cfg.TransportMode, reachable = false, message = "Cloud Relay toggled OFF — using 100% local LAN/Tailscale P2P mode." };

        var urls = GetOrderedRelayBaseUrls(cfg);
        var domainProbes = new List<object>();
        string? winnerUrl = null;
        long winnerMs = 0;
        string winnerBody = "";

        foreach (var u in urls)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(4));
                using var resp = await SharedHttp.GetAsync($"{u}/api/health", cts.Token);
                sw.Stop();
                string b = await resp.Content.ReadAsStringAsync(cts.Token);
                domainProbes.Add(new { url = u, ok = resp.IsSuccessStatusCode, status = (int)resp.StatusCode, latencyMs = sw.ElapsedMilliseconds });
                if (resp.IsSuccessStatusCode && winnerUrl == null)
                {
                    winnerUrl = u;
                    winnerMs = sw.ElapsedMilliseconds;
                    winnerBody = b;
                    _lastHealthyRelayUrl = u;
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                domainProbes.Add(new { url = u, ok = false, status = 0, latencyMs = sw.ElapsedMilliseconds, error = ex.Message });
            }
        }

        if (winnerUrl != null)
        {
            return new
            {
                ok = true,
                reachable = true,
                latencyMs = winnerMs,
                url = winnerUrl,
                domainProbes,
                message = $"Multi-Domain Edge Relay healthy via {winnerUrl} ({winnerMs} ms • {domainProbes.Count} domain(s) checked)",
                raw = winnerBody.Length > 260 ? winnerBody[..260] : winnerBody
            };
        }

        return new
        {
            ok = false,
            reachable = false,
            latencyMs = 0L,
            url = urls.FirstOrDefault() ?? "https://ucc.zuhal.dev",
            domainProbes,
            message = "All Cloud Relay domains unreachable — automatically falls back to Backup KV / Local LAN & Tailscale P2P."
        };
    }

    public async Task<object> ProbeBackupKvRelayAsync(CancellationToken ct = default)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (cfg.BackupKvRelayType == "none" || string.IsNullOrWhiteSpace(cfg.BackupKvRelayUrl))
            return new { ok = false, message = "Backup KV Relay is set to 'none' or URL is empty." };

        var sw = System.Diagnostics.Stopwatch.StartNew();
        string probeKey = $"ucc_probe:{cfg.RoomId}";
        string probeVal = $"ok_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
        bool writeOk = await TryPushBackupKvRelayAsync(cfg, probeKey, probeVal, ct);
        string? readVal = writeOk ? await TryPullBackupKvRelayAsync(cfg, probeKey, ct) : null;
        sw.Stop();
        bool roundTripOk = writeOk && string.Equals(readVal, probeVal, StringComparison.Ordinal);
        return new
        {
            ok = roundTripOk,
            type = cfg.BackupKvRelayType,
            latencyMs = sw.ElapsedMilliseconds,
            message = roundTripOk
                ? $"Backup KV Relay ({cfg.BackupKvRelayType}) SET/GET round-trip healthy in {sw.ElapsedMilliseconds} ms!"
                : $"Backup KV Relay ({cfg.BackupKvRelayType}) check failed — verify REST URL & Bearer token."
        };
    }

    public async Task<object> ConnectCloudRoomAsync(string? nickname = null, CancellationToken ct = default)
    {
        DisconnectCloudRoom();
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;

        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only")
        {
            _activeTransport = cfg.TransportMode == "offline" ? "offline" : "lan_tailscale_fallback";
            _lastStatusNote = "Cloud Relay disabled — running in 100% local LAN/Tailscale P2P mode.";
            return new { ok = true, connected = false, fallback = true, message = _lastStatusNote, status = GetStatus() };
        }

        string defaultNick = !string.IsNullOrWhiteSpace(HouseholdProfilesService.ActiveDisplayNameStatic)
            ? HouseholdProfilesService.ActiveDisplayNameStatic
            : Environment.UserName;
        string nick = string.IsNullOrWhiteSpace(nickname) ? defaultNick : nickname.Trim();

        var candidateUrls = GetOrderedRelayBaseUrls(cfg);
        Exception? lastErr = null;

        foreach (var baseUrl in candidateUrls)
        {
            string wsBase = baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? "wss://" + baseUrl["https://".Length..]
                : (baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "ws://" + baseUrl["http://".Length..] : baseUrl);
            string wsUrl = $"{wsBase}/ws/{cfg.RoomId}?token={Uri.EscapeDataString(cfg.RoomToken)}&peerId={Uri.EscapeDataString(_peerId)}&nick={Uri.EscapeDataString(nick)}";

            ClientWebSocket? ws = null;
            CancellationTokenSource? cts = null;
            bool attached = false;
            try
            {
                ws = new ClientWebSocket();
                cts = new CancellationTokenSource();
                using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                await ws.ConnectAsync(new Uri(wsUrl), connectTimeout.Token);
                _lastHealthyRelayUrl = baseUrl;
                lock (_lock)
                {
                    _ws = ws;
                    _wsCts = cts;
                    attached = true;
                    _wsConnected = true;
                    _activeTransport = cfg.TransportMode == "custom_relay" ? "custom_relay" : "cloudflare_ws";
                    _lastStatusNote = $"Connected live via {new Uri(baseUrl).Host} to room '{cfg.RoomId}' (<50 ms zero-VPN sync)";
                }
                var liveWs = ws;
                var liveCts = cts;
                _ = Task.Run(() => ReceiveLoopAsync(liveWs, liveCts.Token));
                if (cfg.AutoBroadcastPresence)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            while (!liveCts.Token.IsCancellationRequested && liveWs.State == WebSocketState.Open)
                            {
                                await SendPresenceOrWatchSyncAsync(new { type = "presence", peerId = _peerId, nickname = nick, status = "online", machine = Environment.MachineName }, liveCts.Token);
                                await Task.Delay(TimeSpan.FromSeconds(45), liveCts.Token);
                            }
                        }
                        catch { }
                    }, liveCts.Token);
                }
                _runner.Log("Cloud Party", _lastStatusNote);
                return new { ok = true, connected = true, activeRelayUrl = baseUrl, message = _lastStatusNote, status = GetStatus() };
            }
            catch (Exception ex)
            {
                lastErr = ex;
                if (!attached)
                {
                    try { cts?.Cancel(); } catch { }
                    try { ws?.Dispose(); } catch { }
                    try { cts?.Dispose(); } catch { }
                }
            }
        }

        _wsConnected = false;
        _activeTransport = "lan_tailscale_fallback";
        _lastStatusNote = $"Cloud WebSockets unreachable ({lastErr?.Message ?? "no route"}) — automatically fell back to LAN/Tailscale P2P.";
        _runner.Log("Cloud Party", _lastStatusNote, "", true);
        return new { ok = false, connected = false, fallback = true, message = _lastStatusNote, status = GetStatus() };
    }

    public object DisconnectCloudRoom()
    {
        ClientWebSocket? ws;
        CancellationTokenSource? cts;
        lock (_lock)
        {
            ws = _ws;
            cts = _wsCts;
            _ws = null;
            _wsCts = null;
            _wsConnected = false;
            _activeTransport = "standby";
            _lastStatusNote = "Disconnected from Cloud Party Relay.";
        }
        try { cts?.Cancel(); } catch { }
        try { ws?.Dispose(); } catch { }
        try { cts?.Dispose(); } catch { }
        return new { ok = true, message = "Disconnected from Cloud Party Relay.", status = GetStatus() };
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[16384];
        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult res;
                do
                {
                    res = await ws.ReceiveAsync(buf, ct);
                    if (res.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buf, 0, res.Count);
                } while (!res.EndOfMessage);

                string json = Encoding.UTF8.GetString(ms.ToArray());
                ProcessIncomingRelayMessage(json);
            }
        }
        catch { }
        finally
        {
            _wsConnected = false;
            if (_activeTransport is "cloudflare_ws" or "custom_relay")
                _activeTransport = "lan_tailscale_fallback";
        }
    }

    private void ProcessIncomingRelayMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var tEl) ? (tEl.GetString() ?? "") : "";
            if (type is "snapshot" or "peers_update")
            {
                if (root.TryGetProperty("peers", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
                {
                    var list = new List<CloudPeerPresence>();
                    foreach (var p in pArr.EnumerateArray())
                    {
                        list.Add(new CloudPeerPresence(
                            p.TryGetProperty("peer_id", out var pi) ? (pi.GetString() ?? "") : "",
                            p.TryGetProperty("nickname", out var pn) ? (pn.GetString() ?? "Friend") : "Friend",
                            p.TryGetProperty("activity", out var pa) ? (pa.GetString() ?? "") : "",
                            p.TryGetProperty("fps", out var pf) && pf.ValueKind == JsonValueKind.Number ? pf.GetInt32() : 0,
                            p.TryGetProperty("gpu", out var pg) ? (pg.GetString() ?? "") : "",
                            p.TryGetProperty("last_seen", out var pl) && pl.ValueKind == JsonValueKind.Number ? pl.GetInt64() : 0));
                    }
                    var newlyJoined = new List<string>();
                    lock (_lock)
                    {
                        foreach (var pr in list)
                        {
                            if (!string.Equals(pr.PeerId, _peerId, StringComparison.OrdinalIgnoreCase) && _seenOnlinePeerIds.Add(pr.PeerId))
                                newlyJoined.Add(pr.Nickname);
                        }
                        _peers = list;
                    }
                    if (type == "peers_update" && newlyJoined.Count > 0)
                        OnFriendOnlineOrInviteEvent?.Invoke("friend_online", $"{string.Join(", ", newlyJoined)} joined Cloud Party!");
                }
            }
            if (type is "snapshot" or "watch_sync")
            {
                var stEl = type == "snapshot"
                    ? (root.TryGetProperty("watchState", out var ws1) ? ws1 : default)
                    : (root.TryGetProperty("state", out var ws2) ? ws2 : default);
                if (stEl.ValueKind == JsonValueKind.Object)
                {
                    var state = new CloudWatchSyncState(
                        stEl.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.True,
                        stEl.TryGetProperty("title", out var ti) ? (ti.GetString() ?? "") : "",
                        stEl.TryGetProperty("domain", out var dm) ? (dm.GetString() ?? "film") : "film",
                        stEl.TryGetProperty("isPlaying", out var ip) && ip.ValueKind == JsonValueKind.True,
                        stEl.TryGetProperty("positionSec", out var ps) && ps.ValueKind == JsonValueKind.Number ? ps.GetDouble() : 0,
                        stEl.TryGetProperty("audioTrackId", out var ai) && ai.ValueKind == JsonValueKind.Number ? ai.GetInt32() : 0,
                        stEl.TryGetProperty("subTrackId", out var si) && si.ValueKind == JsonValueKind.Number ? si.GetInt32() : 0,
                        stEl.TryGetProperty("revision", out var rv) && rv.ValueKind == JsonValueKind.Number ? rv.GetInt64() : 1,
                        stEl.TryGetProperty("updatedBy", out var ub) ? (ub.GetString() ?? "") : "",
                        stEl.TryGetProperty("serverTimeMs", out var stm) && stm.ValueKind == JsonValueKind.Number ? stm.GetInt64() : 0);
                    bool wasActive;
                    lock (_lock) { wasActive = _latestWatchState?.Active == true && _latestWatchState?.Title == state.Title; _latestWatchState = state; }
                    if (type == "watch_sync" || (type == "snapshot" && state.Active))
                    {
                        OnRemoteWatchSyncReceived?.Invoke(state);
                        if (type == "watch_sync" && state.Active && !wasActive && !string.IsNullOrWhiteSpace(state.Title))
                            OnFriendOnlineOrInviteEvent?.Invoke("watch_invite", $"{state.UpdatedBy} started Watch Party: {state.Title}");
                    }
                }
            }
            if (type is "snapshot" or "lobby_sync")
            {
                JsonElement lobEl = default;
                if (type == "snapshot")
                {
                    if (root.TryGetProperty("lobbyState", out var ls1)) lobEl = ls1;
                }
                else
                {
                    if (root.TryGetProperty("lobby", out var ls2)) lobEl = ls2;
                    else if (root.TryGetProperty("lobbyState", out var ls3)) lobEl = ls3;
                    else lobEl = root;
                }

                if (lobEl.ValueKind == JsonValueKind.Object)
                {
                    var lobbyState = new CloudLobbySyncState(
                        lobEl.TryGetProperty("active", out var la) && la.ValueKind == JsonValueKind.True,
                        lobEl.TryGetProperty("game", out var lg) ? (lg.GetString() ?? "")
                            : (lobEl.TryGetProperty("gameName", out var lgn) ? (lgn.GetString() ?? "") : ""),
                        lobEl.TryGetProperty("hostNickname", out var lh) ? (lh.GetString() ?? "Host") : "Host",
                        lobEl.TryGetProperty("joinNote", out var lj) ? (lj.GetString() ?? "") : "",
                        lobEl.TryGetProperty("port", out var lp) && lp.ValueKind == JsonValueKind.Number ? lp.GetInt32() : 0,
                        lobEl.TryGetProperty("hostIp", out var lhip) ? (lhip.GetString() ?? "") : "",
                        lobEl.TryGetProperty("serverTimeMs", out var lstm) && lstm.ValueKind == JsonValueKind.Number
                            ? lstm.GetInt64()
                            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

                    lock (_lock) { _latestLobbyState = lobbyState; }
                    OnRemoteLobbySyncReceived?.Invoke(lobbyState);

                    if (type == "lobby_sync")
                    {
                        while (_pendingWebRtcSignals.Count > 120) _pendingWebRtcSignals.TryDequeue(out _);
                        _pendingWebRtcSignals.Enqueue(root.Clone());
                        OnRawWebRtcSignalJsonReceived?.Invoke(json);
                        LiveEventBus.Emit(
                            category: "portable_sync",
                            title: lobbyState.Active && !string.IsNullOrWhiteSpace(lobbyState.Game)
                                ? $"Party Game Lobby: {lobbyState.Game}"
                                : "Party Game Lobby Updated",
                            summary: lobbyState.Active
                                ? $"{lobbyState.HostNickname} is hosting {lobbyState.Game}{(string.IsNullOrWhiteSpace(lobbyState.JoinNote) ? "" : $" — {lobbyState.JoinNote}")}"
                                : "Multiplayer game lobby closed.",
                            severity: "info",
                            refreshTargets: new[] { "party" },
                            jumpTarget: new LiveEventJumpTarget { Tab = "tab-friends", SubTab = "games", Label = "Open Party Lobby" },
                            source: "Cloud Party");
                    }
                }
            }
            if (type == "sync_updated")
            {
                string slotName = root.TryGetProperty("slot", out var slEl) ? (slEl.GetString() ?? "") : "";
                long updatedMs = root.TryGetProperty("updatedAt", out var uaEl) && uaEl.ValueKind == JsonValueKind.Number
                    ? uaEl.GetInt64()
                    : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                lock (_lock)
                {
                    _lastRemoteSyncSlot = slotName;
                    _lastRemoteSyncUpdatedAtMs = updatedMs;
                }
                OnRemoteSyncUpdated?.Invoke(slotName, updatedMs);
                LiveEventBus.Emit(
                    category: "portable_sync",
                    title: "Cloud Room Sync Updated",
                    summary: string.IsNullOrWhiteSpace(slotName)
                        ? "A friend updated E2E-encrypted room sync data."
                        : $"Shared sync slot '{slotName}' was updated in your Cloud Party room.",
                    severity: "info",
                    refreshTargets: new[] { "party", "collections", "customization" },
                    source: "Cloud Party Sync");
            }
            if (type is "webrtc_signal" or "voice_state" or "pack_shared")
            {
                while (_pendingWebRtcSignals.Count > 120) _pendingWebRtcSignals.TryDequeue(out _);
                _pendingWebRtcSignals.Enqueue(root.Clone());
                OnRawWebRtcSignalJsonReceived?.Invoke(json);

                if (type == "voice_state")
                {
                    string vpId = root.TryGetProperty("peerId", out var vpi) ? (vpi.GetString() ?? "") : "";
                    string vNick = root.TryGetProperty("nickname", out var vn) ? (vn.GetString() ?? "Friend") : "Friend";
                    bool vActive = !root.TryGetProperty("active", out var va) || va.ValueKind != JsonValueKind.False;
                    bool vMuted = (root.TryGetProperty("micMuted", out var vm1) && vm1.ValueKind == JsonValueKind.True)
                               || (root.TryGetProperty("muted", out var vm2) && vm2.ValueKind == JsonValueKind.True);
                    bool vShare = root.TryGetProperty("sharingScreen", out var vs) && vs.ValueKind == JsonValueKind.True;
                    string vTopo = root.TryGetProperty("topology", out var vt) ? (vt.GetString() ?? "p2p_turn") : "p2p_turn";
                    long vTs = root.TryGetProperty("serverTimeMs", out var vtm) && vtm.ValueKind == JsonValueKind.Number
                        ? vtm.GetInt64()
                        : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    if (!string.IsNullOrWhiteSpace(vpId))
                        _peerVoiceStates[vpId] = new CloudPeerVoiceState(vpId, vNick, vActive, vMuted, vShare, vTopo, vTs);

                    LiveEventBus.Emit(
                        category: "hardware_audio_display",
                        title: $"Party Voice: {vNick}",
                        summary: vActive ? $"{vNick} ({(vMuted ? "Muted" : "Live Mic")} • {vTopo})" : $"{vNick} left party voice.",
                        severity: "info",
                        refreshTargets: new[] { "party" },
                        source: "Cloud Party Voice",
                        suppressPopup: true);
                }
                else if (type == "pack_shared")
                {
                    string sharedPackId = root.TryGetProperty("packId", out var pidEl) ? (pidEl.GetString() ?? "") : "";
                    string sharedTitle = "";
                    if (root.TryGetProperty("meta", out var pmEl) && pmEl.ValueKind == JsonValueKind.Object)
                    {
                        sharedTitle = pmEl.TryGetProperty("title", out var ptEl) ? (ptEl.GetString() ?? "")
                            : (pmEl.TryGetProperty("gameName", out var pgEl) ? (pgEl.GetString() ?? "") : "");
                    }
                    LiveEventBus.Emit(
                        category: "portable_sync",
                        title: "Friend Shared a Co-Op / Mod Pack",
                        summary: !string.IsNullOrWhiteSpace(sharedTitle)
                            ? $"New shared pack '{sharedTitle}' ({sharedPackId}) is ready to install with 1-click rollback."
                            : $"New encrypted Co-Op / Mod pack ({sharedPackId}) was shared to your room.",
                        severity: "success",
                        refreshTargets: new[] { "party" },
                        jumpTarget: new LiveEventJumpTarget { Tab = "tab-friends", SubTab = "games", Label = "Open Shared Packs" },
                        source: "Cloud Party");
                }
            }
            if (type is "snapshot" or "torrent_sync")
            {
                OnTorrentSwarmJsonReceived?.Invoke(json);
            }
        }
        catch { }
    }

    public async Task<bool> SendPresenceOrWatchSyncAsync(object payload, CancellationToken ct = default)
    {
        CloudPartySyncConfig cfg;
        ClientWebSocket? ws;
        lock (_lock) { cfg = _cfg; ws = _ws; }
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only") return false;

        if (ws != null && ws.State == WebSocketState.Open)
        {
            bool acquired = false;
            try
            {
                await _wsSendLock.WaitAsync(ct);
                acquired = true;
                if (ws.State == WebSocketState.Open)
                {
                    await WriteJsonOverWebSocketStreamAsync(ws, payload, JsonOpts, ct);
                    return true;
                }
            }
            catch { }
            finally
            {
                if (acquired)
                {
                    try { _wsSendLock.Release(); } catch { }
                }
            }
        }

        string json = JsonSerializer.Serialize(payload, JsonOpts);

        // HTTP Multi-Domain Failover Fallback if WebSocket isn't open
        try
        {
            using var resp = await SendWithRelayFailoverAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/room/{cfg.RoomId}/event")
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                return req;
            }, TimeSpan.FromSeconds(4), ct);
            return resp != null && resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public CloudWatchSyncState? GetLatestWatchStateSnapshot()
    {
        lock (_lock) return _latestWatchState;
    }

    public async Task<bool> PushEncryptedRoomJsonSlotAsync(string slot, string rawJson, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(slot) || string.IsNullOrWhiteSpace(rawJson)) return false;
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only") return false;
        if (string.IsNullOrWhiteSpace(cfg.RoomId) || string.IsNullOrWhiteSpace(cfg.RoomToken)) return false;

        try
        {
            string safeSlot = System.Text.RegularExpressions.Regex.Replace(slot, @"[^A-Za-z0-9_-]", "");
            string encrypted = EncryptPayloadAesGcm(Encoding.UTF8.GetBytes(rawJson), cfg.RoomToken);
            string bodyJson = JsonSerializer.Serialize(new
            {
                cipherPayload = encrypted,
                meta = new { pushedAtUtc = DateTime.UtcNow.ToString("O") }
            });
            using var resp = await SendWithRelayFailoverAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Put, $"{baseUrl}/api/sync/{cfg.RoomId}/{safeSlot}")
                {
                    Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                return req;
            }, TimeSpan.FromSeconds(5), ct);
            return resp != null && resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public async Task<string?> PullEncryptedRoomJsonSlotAsync(string slot, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(slot)) return null;
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only") return null;
        if (string.IsNullOrWhiteSpace(cfg.RoomId) || string.IsNullOrWhiteSpace(cfg.RoomToken)) return null;

        try
        {
            string safeSlot = System.Text.RegularExpressions.Regex.Replace(slot, @"[^A-Za-z0-9_-]", "");
            using var resp = await SendWithRelayFailoverAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/sync/{cfg.RoomId}/{safeSlot}");
                req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                return req;
            }, TimeSpan.FromSeconds(4), ct);
            if (resp == null || !resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("exists", out var ex) || ex.ValueKind != JsonValueKind.True) return null;
            string? encrypted = doc.RootElement.GetProperty("cipherPayload").GetString();
            if (string.IsNullOrEmpty(encrypted)) return null;
            byte[] plain = DecryptPayloadAesGcm(encrypted, cfg.RoomToken);
            return Encoding.UTF8.GetString(plain);
        }
        catch { return null; }
    }

    // =========================================================================
    // CLIENT-SIDE AES-256-GCM ENCRYPTION (ZERO PLAINTEXT EVER LEAVES PC!)
    // =========================================================================
    public static string EncryptPayloadAesGcm(byte[] plaintext, string passphrase)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, 100_000, HashAlgorithmName.SHA256, 32);
        byte[] cipher = new byte[plaintext.Length];
        byte[] tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plaintext, cipher, tag);
        }
        return JsonSerializer.Serialize(new
        {
            v = 1,
            alg = "AES-256-GCM-PBKDF2",
            salt = Convert.ToBase64String(salt),
            nonce = Convert.ToBase64String(nonce),
            tag = Convert.ToBase64String(tag),
            ct = Convert.ToBase64String(cipher)
        });
    }

    public static byte[] DecryptPayloadAesGcm(string packedJson, string passphrase)
    {
        using var doc = JsonDocument.Parse(packedJson);
        var r = doc.RootElement;
        byte[] salt = Convert.FromBase64String(r.GetProperty("salt").GetString()!);
        byte[] nonce = Convert.FromBase64String(r.GetProperty("nonce").GetString()!);
        byte[] tag = Convert.FromBase64String(r.GetProperty("tag").GetString()!);
        byte[] cipher = Convert.FromBase64String(r.GetProperty("ct").GetString()!);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, 100_000, HashAlgorithmName.SHA256, 32);
        byte[] plain = new byte[cipher.Length];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Decrypt(nonce, cipher, tag, plain);
        }
        return plain;
    }

    public async Task<object> PushEncryptedSyncBundleAsync(string slot = "coop_bundle", CancellationToken ct = default)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (cfg.SyncBackend == "disabled")
            return new { ok = false, message = "Encrypted Cloud/Folder Sync is toggled OFF." };

        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        string safeSlot = System.Text.RegularExpressions.Regex.Replace(slot ?? "coop_bundle", @"[^A-Za-z0-9_-]", "");
        if (string.IsNullOrWhiteSpace(safeSlot)) safeSlot = "coop_bundle";
        bool isBundle = safeSlot.Equals("coop_bundle", StringComparison.OrdinalIgnoreCase);

        var filesMap = new Dictionary<string, string>();
        void TryPack(string key, string path)
        {
            try { if (File.Exists(path) && new FileInfo(path).Length < 800_000) filesMap[key] = File.ReadAllText(path); } catch { }
        }
        if ((isBundle && cfg.SyncJournalAndRatings) || safeSlot.Equals("couple_taste", StringComparison.OrdinalIgnoreCase))
        {
            TryPack("couple-taste", Path.Combine(ccDir, "couple-taste-model-v2.json"));
            TryPack("couple-taste-weights", Path.Combine(ccDir, "taste-weights.json"));
        }
        if ((isBundle && cfg.SyncJournalAndRatings) || safeSlot.Equals("coop_journals", StringComparison.OrdinalIgnoreCase))
            TryPack("coop-journals", Path.Combine(ProcessRunner.GameToolsDir, "couple-journal.json"));
        if ((isBundle && cfg.SyncJournalAndRatings) || safeSlot.Equals("media_diary", StringComparison.OrdinalIgnoreCase))
        {
            TryPack("media-diary", Path.Combine(ccDir, "cinema-user-state.json"));
            TryPack("media-diary-tv", Path.Combine(ccDir, "tv-series-tracker.json"));
        }
        if ((isBundle && cfg.SyncCustomizations) || safeSlot.Equals("user_customizations", StringComparison.OrdinalIgnoreCase))
            TryPack("user-customizations", Path.Combine(ccDir, "user-customization.json"));
        if ((isBundle && cfg.SyncLudusaviIndex) || safeSlot.Equals("ludusavi_meta", StringComparison.OrdinalIgnoreCase))
            TryPack("ludusavi-meta", Path.Combine(ccDir, "hydra-save-snapshots.json"));

        byte[] plainBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            schema = 1,
            slot = safeSlot,
            exportedAtUtc = DateTime.UtcNow.ToString("O"),
            files = filesMap
        }));
        string encrypted = EncryptPayloadAesGcm(plainBytes, ResolveEffectivePassphrase(cfg));

        // 1) Try Cloudflare Multi-Domain Relay encrypted slot first (ucc.zuhal.dev -> ucc.zuhalkaradavut.me -> workers.dev)
        if (cfg.SyncBackend is "auto" or "cloudflare" && cfg.CloudRelayEnabled && cfg.TransportMode is not ("offline" or "lan_tailscale_only"))
        {
            try
            {
                string bodyJson = JsonSerializer.Serialize(new
                {
                    cipherPayload = encrypted,
                    meta = new { fileCount = filesMap.Count, pushedAtUtc = DateTime.UtcNow.ToString("O") }
                });
                using var resp = await SendWithRelayFailoverAsync(baseUrl =>
                {
                    var req = new HttpRequestMessage(HttpMethod.Put, $"{baseUrl}/api/sync/{cfg.RoomId}/{safeSlot}")
                    {
                        Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
                    };
                    req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                    return req;
                }, TimeSpan.FromSeconds(5), ct);
                if (resp != null && resp.IsSuccessStatusCode)
                {
                    _lastSyncPushUtc = DateTime.UtcNow;
                    return new { ok = true, backend = "cloudflare_e2e", relayUrl = _lastHealthyRelayUrl, slot = safeSlot, fileCount = filesMap.Count, encryptedBytes = encrypted.Length, message = $"Pushed E2E AES-256-GCM encrypted bundle ({filesMap.Count} files) to {_lastHealthyRelayUrl} room '{cfg.RoomId}'." };
                }
            }
            catch { }
        }

        // 1B) Optional Multi-Cloud Backup KV Relay (Upstash Redis REST or Turso Edge SQLite HTTP over standard HTTPS 443)
        if (cfg.SyncBackend is "auto" or "backup_kv" && cfg.BackupKvRelayType is "upstash_redis" or "turso_http" && !string.IsNullOrWhiteSpace(cfg.BackupKvRelayUrl))
        {
            bool pushedBackup = await TryPushBackupKvRelayAsync(cfg, $"ucc_sync:{cfg.RoomId}:{safeSlot}", encrypted, ct);
            if (pushedBackup)
            {
                _lastSyncPushUtc = DateTime.UtcNow;
                return new { ok = true, backend = cfg.BackupKvRelayType, slot = safeSlot, fileCount = filesMap.Count, encryptedBytes = encrypted.Length, message = $"Pushed E2E AES-256-GCM encrypted bundle ({filesMap.Count} files) via backup relay ({cfg.BackupKvRelayType})." };
            }
        }

        // 2) Automatic Fallback: Local / Google Drive / Syncthing Sync Folder (100% offline/zero-cloud!)
        string localDir = !string.IsNullOrWhiteSpace(cfg.LocalSyncFolder)
            ? cfg.LocalSyncFolder
            : Path.Combine(ccDir, "encrypted-sync-vault");
        Directory.CreateDirectory(localDir);
        string dest = Path.Combine(localDir, $"{safeSlot}.ucc-enc.json");
        File.WriteAllText(dest, encrypted, new UTF8Encoding(false));
        _lastSyncPushUtc = DateTime.UtcNow;
        return new
        {
            ok = true,
            backend = "local_folder_fallback",
            slot = safeSlot,
            path = dest,
            fileCount = filesMap.Count,
            encryptedBytes = encrypted.Length,
            message = $"Saved E2E AES-256-GCM encrypted sync bundle ({filesMap.Count} files) locally to {dest}."
        };
    }

    public async Task<object> PullEncryptedSyncBundleAsync(string slot = "coop_bundle", bool previewOnly = false, CancellationToken ct = default)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        string safeSlot = System.Text.RegularExpressions.Regex.Replace(slot ?? "coop_bundle", @"[^A-Za-z0-9_-]", "");
        if (string.IsNullOrWhiteSpace(safeSlot)) safeSlot = "coop_bundle";

        string? encrypted = null;
        string backendUsed = "";

        if (cfg.SyncBackend is "auto" or "cloudflare" && cfg.CloudRelayEnabled && cfg.TransportMode is not ("offline" or "lan_tailscale_only"))
        {
            try
            {
                using var resp = await SendWithRelayFailoverAsync(baseUrl =>
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/sync/{cfg.RoomId}/{safeSlot}");
                    req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                    return req;
                }, TimeSpan.FromSeconds(5), ct);
                if (resp != null && resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("exists", out var ex) && ex.ValueKind == JsonValueKind.True)
                    {
                        encrypted = doc.RootElement.GetProperty("cipherPayload").GetString();
                        backendUsed = "cloudflare_e2e";
                    }
                }
            }
            catch { }
        }

        if (string.IsNullOrEmpty(encrypted) && cfg.SyncBackend is "auto" or "backup_kv" && cfg.BackupKvRelayType is "upstash_redis" or "turso_http" && !string.IsNullOrWhiteSpace(cfg.BackupKvRelayUrl))
        {
            encrypted = await TryPullBackupKvRelayAsync(cfg, $"ucc_sync:{cfg.RoomId}:{safeSlot}", ct);
            if (!string.IsNullOrEmpty(encrypted)) backendUsed = cfg.BackupKvRelayType;
        }

        if (string.IsNullOrEmpty(encrypted))
        {
            string localDir = !string.IsNullOrWhiteSpace(cfg.LocalSyncFolder)
                ? cfg.LocalSyncFolder
                : Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "encrypted-sync-vault");
            string src = Path.Combine(localDir, $"{safeSlot}.ucc-enc.json");
            if (File.Exists(src))
            {
                encrypted = File.ReadAllText(src);
                backendUsed = "local_folder_fallback";
            }
        }

        if (string.IsNullOrEmpty(encrypted))
            return new { ok = false, message = $"No encrypted sync snapshot found for slot '{safeSlot}'." };

        try
        {
            byte[] plain = DecryptPayloadAesGcm(encrypted, ResolveEffectivePassphrase(cfg));
            using var doc = JsonDocument.Parse(plain);
            var files = doc.RootElement.GetProperty("files");
            var restored = new List<string>();
            string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
            if (!previewOnly && files.ValueKind == JsonValueKind.Object)
            {
                void RestoreKey(string key, string targetPath)
                {
                    if (!files.TryGetProperty(key, out var val) || val.ValueKind != JsonValueKind.String) return;
                    if (File.Exists(targetPath)) File.Copy(targetPath, targetPath + ".ucc_sync_bak", true);
                    File.WriteAllText(targetPath, val.GetString()!, new UTF8Encoding(false));
                    restored.Add(key);
                }
                bool isBundle = safeSlot.Equals("coop_bundle", StringComparison.OrdinalIgnoreCase);
                if ((isBundle && cfg.SyncJournalAndRatings) || safeSlot.Equals("couple_taste", StringComparison.OrdinalIgnoreCase))
                {
                    RestoreKey("couple-taste", Path.Combine(ccDir, "couple-taste-model-v2.json"));
                    RestoreKey("couple-taste-weights", Path.Combine(ccDir, "taste-weights.json"));
                }
                if ((isBundle && cfg.SyncJournalAndRatings) || safeSlot.Equals("coop_journals", StringComparison.OrdinalIgnoreCase))
                    RestoreKey("coop-journals", Path.Combine(ProcessRunner.GameToolsDir, "couple-journal.json"));
                if ((isBundle && cfg.SyncJournalAndRatings) || safeSlot.Equals("media_diary", StringComparison.OrdinalIgnoreCase))
                {
                    RestoreKey("media-diary", Path.Combine(ccDir, "cinema-user-state.json"));
                    RestoreKey("media-diary-tv", Path.Combine(ccDir, "tv-series-tracker.json"));
                }
                if ((isBundle && cfg.SyncCustomizations) || safeSlot.Equals("user_customizations", StringComparison.OrdinalIgnoreCase))
                    RestoreKey("user-customizations", Path.Combine(ccDir, "user-customization.json"));
                if ((isBundle && cfg.SyncLudusaviIndex) || safeSlot.Equals("ludusavi_meta", StringComparison.OrdinalIgnoreCase))
                    RestoreKey("ludusavi-meta", Path.Combine(ccDir, "hydra-save-snapshots.json"));
                _lastSyncPullUtc = DateTime.UtcNow;
                if (restored.Count > 0)
                {
                    try { OnSyncFilesRestored?.Invoke(restored.ToList()); } catch { }
                }
            }
            return new
            {
                ok = true,
                backend = backendUsed,
                slot = safeSlot,
                previewOnly,
                restoredKeys = restored,
                exportedAtUtc = doc.RootElement.TryGetProperty("exportedAtUtc", out var ea) ? (ea.GetString() ?? "") : "",
                message = previewOnly
                    ? $"Decrypted E2E snapshot '{safeSlot}' cleanly via {backendUsed}."
                    : $"Decrypted & restored {restored.Count} synced file(s) from '{safeSlot}' via {backendUsed} (.ucc_sync_bak backups preserved)."
            };
        }
        catch (CryptographicException)
        {
            return new { ok = false, message = "Decryption failed — check that your Room Passphrase / Room Token matches the sender." };
        }
    }

    public object RestoreSyncBackups(string slot = "all")
    {
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        string s = (slot ?? "all").Trim().ToLowerInvariant();
        var targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["couple_taste"] = Path.Combine(ccDir, "couple-taste-model-v2.json"),
            ["couple_taste_weights"] = Path.Combine(ccDir, "taste-weights.json"),
            ["coop_journals"] = Path.Combine(ProcessRunner.GameToolsDir, "couple-journal.json"),
            ["media_diary"] = Path.Combine(ccDir, "cinema-user-state.json"),
            ["media_diary_tv"] = Path.Combine(ccDir, "tv-series-tracker.json"),
            ["user_customizations"] = Path.Combine(ccDir, "user-customization.json"),
            ["ludusavi_meta"] = Path.Combine(ccDir, "hydra-save-snapshots.json")
        };
        var restored = new List<string>();
        foreach (var kv in targets)
        {
            if (s is not ("all" or "coop_bundle") && !kv.Key.Equals(s, StringComparison.OrdinalIgnoreCase)) continue;
            string bak = kv.Value + ".ucc_sync_bak";
            if (File.Exists(bak))
            {
                try
                {
                    File.Copy(bak, kv.Value, overwrite: true);
                    restored.Add(kv.Key);
                }
                catch { }
            }
        }
        if (restored.Count > 0)
        {
            try { OnSyncFilesRestored?.Invoke(restored.ToList()); } catch { }
        }
        return new
        {
            ok = true,
            slot = s,
            restoredCount = restored.Count,
            restored,
            message = restored.Count > 0
                ? $"Restored {restored.Count} pre-sync backup file(s) ({string.Join(", ", restored)})!"
                : $"No .ucc_sync_bak backup files found for '{s}'."
        };
    }

    // =========================================================================
    // WAVE 3: BACKUP KV RELAY (UPSTASH / TURSO), CLOUD TURBO PROXY, WEBRTC & PACKS
    // =========================================================================
    private static string ResolveEffectiveBackupKvToken(CloudPartySyncConfig cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.BackupKvRelayToken))
            return cfg.BackupKvRelayToken.Trim();
        return Wave5CloudPerksAndEcosystemService.TryGetHydratedVaultSecret("UPSTASH_REDIS_REST_TOKEN");
    }

    public bool ScrubBackupKvTokenFromDisk()
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(_cfg.BackupKvRelayToken)) return false;
            _cfg.BackupKvRelayToken = "";
            SaveConfig(_cfg);
            return true;
        }
    }

    private static async Task<bool> TryPushBackupKvRelayAsync(CloudPartySyncConfig cfg, string key, string cipherVal, CancellationToken ct)
    {
        try
        {
            string baseUrl = cfg.BackupKvRelayUrl.TrimEnd('/');
            string kvTok = ResolveEffectiveBackupKvToken(cfg);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            if (cfg.BackupKvRelayType == "upstash_redis")
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new[] { "SET", key, cipherVal, "EX", "1209600" }), Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrWhiteSpace(kvTok))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {kvTok}");
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                return resp.IsSuccessStatusCode;
            }
            if (cfg.BackupKvRelayType == "turso_http")
            {
                var pipeline = new
                {
                    requests = new object[]
                    {
                        new { type = "execute", stmt = new { sql = "CREATE TABLE IF NOT EXISTS ucc_kv (k TEXT PRIMARY KEY, v TEXT NOT NULL, updated_at INTEGER NOT NULL)" } },
                        new
                        {
                            type = "execute",
                            stmt = new
                            {
                                sql = "INSERT OR REPLACE INTO ucc_kv (k, v, updated_at) VALUES (?, ?, ?)",
                                args = new object[]
                                {
                                    new { type = "text", value = key },
                                    new { type = "text", value = cipherVal },
                                    new { type = "integer", value = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString() }
                                }
                            }
                        },
                        new { type = "close" }
                    }
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v2/pipeline")
                {
                    Content = new StringContent(JsonSerializer.Serialize(pipeline), Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrWhiteSpace(kvTok))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {kvTok}");
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                return resp.IsSuccessStatusCode;
            }
        }
        catch { }
        return false;
    }

    private static async Task<string?> TryPullBackupKvRelayAsync(CloudPartySyncConfig cfg, string key, CancellationToken ct)
    {
        try
        {
            string baseUrl = cfg.BackupKvRelayUrl.TrimEnd('/');
            string kvTok = ResolveEffectiveBackupKvToken(cfg);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            if (cfg.BackupKvRelayType == "upstash_redis")
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/get/{Uri.EscapeDataString(key)}");
                if (!string.IsNullOrWhiteSpace(kvTok))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {kvTok}");
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (!resp.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                return doc.RootElement.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.String ? res.GetString() : null;
            }
            if (cfg.BackupKvRelayType == "turso_http")
            {
                var pipeline = new
                {
                    requests = new object[]
                    {
                        new
                        {
                            type = "execute",
                            stmt = new { sql = "SELECT v FROM ucc_kv WHERE k = ?", args = new object[] { new { type = "text", value = key } } }
                        },
                        new { type = "close" }
                    }
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v2/pipeline")
                {
                    Content = new StringContent(JsonSerializer.Serialize(pipeline), Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrWhiteSpace(kvTok))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {kvTok}");
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (!resp.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                var rows = doc.RootElement.GetProperty("results")[0].GetProperty("response").GetProperty("result").GetProperty("rows");
                if (rows.GetArrayLength() > 0)
                    return rows[0][0].GetProperty("value").GetString();
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Room-Token-gated Cloud Turbo STT (Deepgram Nova-3 &lt;200ms). Zero raw API keys in client ZIP;
    /// returns (false, "", "") immediately when disabled, unconfigured, capped, or offline so local Whisper runs seamlessly.
    /// </summary>
    public async Task<(bool Ok, string Transcript, string Provider)> TryTurboTranscribeWavAsync(string wavPath, string langHint = "auto", CancellationToken ct = default)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only" || cfg.CloudTurboVoiceMode == "local_only")
            return (false, "", "");
        if (!File.Exists(wavPath)) return (false, "", "");

        try
        {
            byte[] wavBytes = await File.ReadAllBytesAsync(wavPath, ct);
            if (wavBytes.Length is < 512 or > 10_000_000) return (false, "", "");

            using var resp = await SendWithRelayFailoverAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/room/{cfg.RoomId}/turbo/stt")
                {
                    Content = new ByteArrayContent(wavBytes)
                };
                req.Content.Headers.TryAddWithoutValidation("Content-Type", "audio/wav");
                req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                req.Headers.TryAddWithoutValidation("X-Audio-Lang", string.IsNullOrWhiteSpace(langHint) ? "auto" : langHint);
                return req;
            }, TimeSpan.FromSeconds(3.8), ct);

            if (resp == null || !resp.IsSuccessStatusCode) return (false, "", "");
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var r = doc.RootElement;
            if (r.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True)
            {
                string tx = r.TryGetProperty("transcript", out var tEl) ? (tEl.GetString() ?? "").Trim() : "";
                string prov = r.TryGetProperty("provider", out var pEl) ? (pEl.GetString() ?? "cloud-turbo-stt") : "cloud-turbo-stt";
                if (!string.IsNullOrWhiteSpace(tx)) return (true, tx, prov);
            }
        }
        catch { }
        return (false, "", "");
    }

    /// <summary>
    /// Room-Token-gated Cloud Turbo Web Search (Serper / Brave). Falls back in &lt;50ms to local DuckDuckGo/SearXNG/Wikipedia when unconfigured or offline.
    /// </summary>
    public async Task<List<(string Title, string Url, string Snippet)>> TryTurboWebSearchAsync(string query, int count = 5, CancellationToken ct = default)
    {
        var list = new List<(string Title, string Url, string Snippet)>();
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only" || cfg.CloudTurboSearchMode == "local_only")
            return list;
        if (string.IsNullOrWhiteSpace(query)) return list;

        try
        {
            string bodyJson = JsonSerializer.Serialize(new { query = query.Trim(), count = Math.Clamp(count, 1, 10) });
            using var resp = await SendWithRelayFailoverAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/room/{cfg.RoomId}/turbo/search")
                {
                    Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                return req;
            }, TimeSpan.FromSeconds(3.5), ct);

            if (resp == null || !resp.IsSuccessStatusCode) return list;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var r = doc.RootElement;
            if (r.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True &&
                r.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in arr.EnumerateArray())
                {
                    string t = it.TryGetProperty("title", out var te) ? (te.GetString() ?? "") : "";
                    string u = it.TryGetProperty("url", out var ue) ? (ue.GetString() ?? "") : "";
                    string s = it.TryGetProperty("snippet", out var se) ? (se.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(t) && !string.IsNullOrWhiteSpace(u))
                        list.Add((t, u, s));
                }
            }
        }
        catch { }
        return list;
    }

    public async Task<object> GetWebRtcIceConfigAsync(CancellationToken ct = default)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        var iceServers = new List<object>
        {
            new { urls = new[] { "stun:stun.cloudflare.com:3478", "stun:stun.l.google.com:19302" } }
        };
        string turnProvider = "stun_cloudflare";

        if (cfg.CloudRelayEnabled && cfg.TransportMode is not ("offline" or "lan_tailscale_only"))
        {
            try
            {
                using var resp = await SendWithRelayFailoverAsync(baseUrl =>
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/room/{cfg.RoomId}/ice-config");
                    req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                    return req;
                }, TimeSpan.FromSeconds(3.5), ct);
                if (resp != null && resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("iceServers", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        iceServers.Clear();
                        foreach (var el in arr.EnumerateArray()) iceServers.Add(el.Clone());
                    }
                    if (doc.RootElement.TryGetProperty("turnProvider", out var tp) && tp.ValueKind == JsonValueKind.String)
                        turnProvider = tp.GetString() ?? turnProvider;
                }
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(cfg.CustomTurnUrl) && !string.IsNullOrWhiteSpace(cfg.CustomTurnUsername))
        {
            iceServers.Add(new
            {
                urls = cfg.CustomTurnUrl.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                username = cfg.CustomTurnUsername,
                credential = cfg.CustomTurnCredential
            });
            turnProvider = turnProvider == "stun_cloudflare" ? "custom_turn_tls443" : $"{turnProvider}+custom_turn";
        }

        return new
        {
            ok = true,
            selfPeerId = _peerId,
            roomId = cfg.RoomId,
            turnProvider,
            cgnatReady = turnProvider != "stun_cloudflare",
            iceServers
        };
    }

    public Task<bool> SendWebRtcSignalAsync(string signalType, string? targetPeerId, JsonElement sdpOrCandidate, string? fromNickname = null, string mediaKind = "watch_and_voice", CancellationToken ct = default)
    {
        string nick = !string.IsNullOrWhiteSpace(fromNickname)
            ? fromNickname.Trim()
            : (!string.IsNullOrWhiteSpace(HouseholdProfilesService.ActiveDisplayNameStatic) ? HouseholdProfilesService.ActiveDisplayNameStatic : Environment.UserName);

        return SendPresenceOrWatchSyncAsync(new
        {
            type = "webrtc_signal",
            signalType,
            fromPeerId = _peerId,
            fromNickname = nick,
            targetPeerId = targetPeerId ?? "",
            sdpOrCandidate,
            mediaKind
        }, ct);
    }

    public List<JsonElement> DrainPendingWebRtcSignals()
    {
        var list = new List<JsonElement>();
        while (_pendingWebRtcSignals.TryDequeue(out var sig))
            list.Add(sig);
        return list;
    }

    public async Task<JsonDocument?> ExchangePrivateSwarmPeersAsync(string infoHash, List<string> endpoints, object? torrentMeta = null, CancellationToken ct = default, string? expectedRoomId = null)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if(expectedRoomId is not null && cfg.RoomId!=expectedRoomId) return null;
        string roomId=cfg.RoomId, roomToken=cfg.RoomToken;
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only") return null;

        try
        {
            string bodyJson = JsonSerializer.Serialize(new
            {
                infoHash,
                peerId = _peerId,
                endpoints,
                torrentMeta
            }, JsonOpts);
            using var resp = await SendWithRelayFailoverAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/room/{roomId}/swarm")
                {
                    Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("X-Room-Token", roomToken);
                return req;
            }, TimeSpan.FromSeconds(5), ct);
            if (resp != null && resp.IsSuccessStatusCode)
                return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        }
        catch { }
        return null;
    }

    public async Task<(bool Ok, string RelayUrl, string Error)> UploadEncryptedPackToRelayAsync(string packId, string cipherPayload, object meta, CancellationToken ct = default)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only")
            return (false, "", "Cloud Relay is disabled.");

        try
        {
            string bodyJson = JsonSerializer.Serialize(new { cipherPayload, meta }, JsonOpts);
            using var resp = await SendWithRelayFailoverAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Put, $"{baseUrl}/api/pack/{cfg.RoomId}/{packId}")
                {
                    Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                return req;
            }, TimeSpan.FromSeconds(20), ct);
            if (resp != null && resp.IsSuccessStatusCode)
                return (true, _lastHealthyRelayUrl, "");
            string err = resp != null ? await resp.Content.ReadAsStringAsync(ct) : "No relay reachable";
            return (false, "", err);
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }

    public async Task<(bool Ok, string CipherPayload, JsonElement Meta, string Error)> DownloadEncryptedPackFromRelayAsync(
        string? explicitBaseUrl, string roomId, string packId, string roomToken, CancellationToken ct = default)
    {
        var urls = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitBaseUrl) &&
            (explicitBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || explicitBaseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            urls.Add(explicitBaseUrl.Trim().TrimEnd('/'));
        foreach (var u in GetOrderedRelayBaseUrls())
            if (!urls.Contains(u, StringComparer.OrdinalIgnoreCase)) urls.Add(u);

        foreach (var baseUrl in urls)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(18));
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/pack/{roomId}/{packId}");
                req.Headers.TryAddWithoutValidation("X-Room-Token", roomToken);
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (!resp.IsSuccessStatusCode) continue;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                if (doc.RootElement.TryGetProperty("exists", out var ex) && ex.ValueKind == JsonValueKind.True)
                {
                    string cp = doc.RootElement.GetProperty("cipherPayload").GetString() ?? "";
                    JsonElement meta = doc.RootElement.TryGetProperty("meta", out var mEl) ? mEl.Clone() : default;
                    return (true, cp, meta, "");
                }
            }
            catch { }
        }
        return (false, "", default, "Could not fetch encrypted pack from any Cloud Relay domain.");
    }

    public async Task<bool> BroadcastLobbyStateAsync(object lobbyPayload, CancellationToken ct = default)
    {
        JsonElement el = lobbyPayload is JsonElement je ? je : JsonSerializer.SerializeToElement(lobbyPayload, JsonOpts);
        string defaultNick = !string.IsNullOrWhiteSpace(HouseholdProfilesService.ActiveDisplayNameStatic)
            ? HouseholdProfilesService.ActiveDisplayNameStatic
            : Environment.UserName;

        bool active = el.ValueKind == JsonValueKind.Object && (!el.TryGetProperty("active", out var aEl) || aEl.ValueKind != JsonValueKind.False);
        string game = el.ValueKind == JsonValueKind.Object && el.TryGetProperty("game", out var g1) ? (g1.GetString() ?? "")
            : (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("gameName", out var g2) ? (g2.GetString() ?? "") : "");
        string hostNick = el.ValueKind == JsonValueKind.Object && el.TryGetProperty("hostNickname", out var hEl) && !string.IsNullOrWhiteSpace(hEl.GetString())
            ? hEl.GetString()!.Trim()
            : defaultNick;
        string joinNote = el.ValueKind == JsonValueKind.Object && el.TryGetProperty("joinNote", out var jEl) ? (jEl.GetString() ?? "") : "";
        int port = el.ValueKind == JsonValueKind.Object && el.TryGetProperty("port", out var pEl) && pEl.ValueKind == JsonValueKind.Number ? pEl.GetInt32() : 0;
        string hostIp = el.ValueKind == JsonValueKind.Object && el.TryGetProperty("hostIp", out var ipEl) ? (ipEl.GetString() ?? "") : "";
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var state = new CloudLobbySyncState(active, game, hostNick, joinNote, port, hostIp, nowMs);
        lock (_lock) { _latestLobbyState = state; }

        bool sent = await SendPresenceOrWatchSyncAsync(new
        {
            type = "lobby_sync",
            active,
            game,
            hostNickname = hostNick,
            joinNote,
            port,
            hostIp,
            serverTimeMs = nowMs
        }, ct);

        LiveEventBus.Emit(
            category: "portable_sync",
            title: active && !string.IsNullOrWhiteSpace(game) ? $"Broadcasted Lobby: {game}" : "Updated Party Game Lobby",
            summary: active ? $"Hosting {game} as {hostNick}{(string.IsNullOrWhiteSpace(joinNote) ? "" : $" ({joinNote})")}" : "Cleared active game lobby.",
            severity: "info",
            refreshTargets: new[] { "party" },
            source: "Cloud Party",
            suppressPopup: true);

        return sent;
    }

    public Task<bool> BroadcastVoiceStateAsync(bool active, bool muted, string topology, CancellationToken ct = default) =>
        BroadcastVoiceStateAsync(active, muted, topology, sharingScreen: false, nickname: null, ct: ct);

    public async Task<bool> BroadcastVoiceStateAsync(
        bool active,
        bool muted,
        string topology,
        bool sharingScreen,
        string? nickname,
        CancellationToken ct = default)
    {
        string nick = !string.IsNullOrWhiteSpace(nickname)
            ? nickname.Trim()
            : (!string.IsNullOrWhiteSpace(HouseholdProfilesService.ActiveDisplayNameStatic)
                ? HouseholdProfilesService.ActiveDisplayNameStatic
                : Environment.UserName);
        string cleanTopo = string.IsNullOrWhiteSpace(topology) ? "p2p_turn" : topology.Trim();
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        _peerVoiceStates[_peerId] = new CloudPeerVoiceState(_peerId, nick, active, muted, sharingScreen, cleanTopo, nowMs);

        bool sent = await SendPresenceOrWatchSyncAsync(new
        {
            type = "voice_state",
            peerId = _peerId,
            nickname = nick,
            active,
            micMuted = muted,
            muted,
            topology = cleanTopo,
            sharingScreen,
            serverTimeMs = nowMs
        }, ct);

        LiveEventBus.Emit(
            category: "hardware_audio_display",
            title: "Party Voice State Synced",
            summary: active ? $"{nick}: {(muted ? "Mic Muted" : "Mic Active")} ({cleanTopo})" : $"{nick}: Disconnected from party voice",
            severity: "info",
            refreshTargets: new[] { "party" },
            source: "Cloud Party Voice",
            suppressPopup: true);

        return sent;
    }

    public async Task<object> ListCloudSharedPacksAsync(CancellationToken ct = default)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only")
            return new { ok = true, cloudEnabled = false, roomId = cfg.RoomId, packs = Array.Empty<object>(), message = "Cloud Relay disabled — using local .ucc-pack mode." };

        try
        {
            using var resp = await SendWithRelayFailoverAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/room/{Uri.EscapeDataString(cfg.RoomId)}/packs");
                req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                return req;
            }, TimeSpan.FromSeconds(5), ct);

            if (resp == null || !resp.IsSuccessStatusCode)
                return new { ok = false, roomId = cfg.RoomId, packs = Array.Empty<object>(), message = resp != null ? $"Relay returned HTTP {(int)resp.StatusCode}." : "Cloud Relay unreachable." };

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var packs = new List<JsonElement>();
            if (doc.RootElement.TryGetProperty("packs", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pArr.EnumerateArray())
                    packs.Add(item.Clone());
            }
            return new
            {
                ok = true,
                roomId = cfg.RoomId,
                relayUrl = _lastHealthyRelayUrl,
                count = packs.Count,
                packs
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, roomId = cfg.RoomId, packs = Array.Empty<object>(), message = ex.Message };
        }
    }

    public async Task<object> DeleteCloudSharedPackAsync(string packId, CancellationToken ct = default)
    {
        string cleanId = System.Text.RegularExpressions.Regex.Replace(packId ?? "", @"[^A-Za-z0-9_-]", "");
        if (string.IsNullOrWhiteSpace(cleanId))
            return new { ok = false, message = "Valid packId is required." };

        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only")
            return new { ok = false, packId = cleanId, message = "Cloud Relay is disabled." };

        try
        {
            using var resp = await SendWithRelayFailoverAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Delete, $"{baseUrl}/api/pack/{Uri.EscapeDataString(cfg.RoomId)}/{Uri.EscapeDataString(cleanId)}");
                req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                return req;
            }, TimeSpan.FromSeconds(5), ct);

            if (resp == null || !resp.IsSuccessStatusCode)
                return new { ok = false, packId = cleanId, message = resp != null ? $"Relay returned HTTP {(int)resp.StatusCode}." : "Cloud Relay unreachable." };

            LiveEventBus.Emit(
                category: "portable_sync",
                title: $"Removed Cloud Pack: {cleanId}",
                summary: $"Deleted encrypted shared pack '{cleanId}' from room '{cfg.RoomId}'.",
                severity: "info",
                refreshTargets: new[] { "party" },
                source: "Cloud Party",
                suppressPopup: true);

            return new { ok = true, deleted = true, roomId = cfg.RoomId, packId = cleanId };
        }
        catch (Exception ex)
        {
            return new { ok = false, packId = cleanId, message = ex.Message };
        }
    }

    public async Task<object> DeleteCloudSyncSlotAsync(string slot, CancellationToken ct = default)
    {
        string safeSlot = System.Text.RegularExpressions.Regex.Replace(slot ?? "", @"[^A-Za-z0-9_-]", "");
        if (string.IsNullOrWhiteSpace(safeSlot))
            return new { ok = false, message = "Valid sync slot name is required." };

        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;

        bool deletedLocal = false;
        try
        {
            string localDir = !string.IsNullOrWhiteSpace(cfg.LocalSyncFolder)
                ? cfg.LocalSyncFolder
                : Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "encrypted-sync-vault");
            string localFile = Path.Combine(localDir, $"{safeSlot}.ucc-enc.json");
            if (File.Exists(localFile))
            {
                File.Delete(localFile);
                deletedLocal = true;
            }
        }
        catch { }

        bool deletedCloud = false;
        if (cfg.CloudRelayEnabled && cfg.TransportMode is not ("offline" or "lan_tailscale_only"))
        {
            try
            {
                using var resp = await SendWithRelayFailoverAsync(baseUrl =>
                {
                    var req = new HttpRequestMessage(HttpMethod.Delete, $"{baseUrl}/api/sync/{Uri.EscapeDataString(cfg.RoomId)}/{Uri.EscapeDataString(safeSlot)}");
                    req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                    return req;
                }, TimeSpan.FromSeconds(5), ct);
                deletedCloud = resp != null && resp.IsSuccessStatusCode;
            }
            catch { }
        }

        if (deletedCloud || deletedLocal)
        {
            LiveEventBus.Emit(
                category: "portable_sync",
                title: $"Cleared Sync Slot: {safeSlot}",
                summary: $"Removed encrypted sync slot '{safeSlot}' ({(deletedCloud ? "Cloud Relay" : "Local Vault")}).",
                severity: "info",
                refreshTargets: new[] { "party", "collections", "customization" },
                source: "Cloud Party Sync",
                suppressPopup: true);
        }

        return new
        {
            ok = deletedCloud || deletedLocal,
            deleted = deletedCloud || deletedLocal,
            deletedCloud,
            deletedLocal,
            roomId = cfg.RoomId,
            slot = safeSlot
        };
    }

    public Task<object> GetCloudSwarmStateAsync(CancellationToken ct = default) =>
        GetCloudSwarmStateAsync(null, ct);

    public async Task<object> GetCloudSwarmStateAsync(string? infoHash, CancellationToken ct = default)
    {
        CloudPartySyncConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.CloudRelayEnabled || cfg.TransportMode is "offline" or "lan_tailscale_only")
            return new { ok = true, cloudEnabled = false, roomId = cfg.RoomId, infoHash = infoHash ?? "", peers = Array.Empty<object>(), torrentState = (object?)null };

        string cleanHash = System.Text.RegularExpressions.Regex.Replace(infoHash ?? "", @"[^A-Za-z0-9_-]", "").ToLowerInvariant();
        string querySuffix = string.IsNullOrEmpty(cleanHash) ? "" : $"?infoHash={Uri.EscapeDataString(cleanHash)}";

        try
        {
            using var resp = await SendWithRelayFailoverAsync(baseUrl =>
            {
                var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/room/{Uri.EscapeDataString(cfg.RoomId)}/swarm{querySuffix}");
                req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                return req;
            }, TimeSpan.FromSeconds(5), ct);

            if (resp == null || !resp.IsSuccessStatusCode)
                return new { ok = false, roomId = cfg.RoomId, infoHash = cleanHash, peers = Array.Empty<object>(), message = resp != null ? $"Relay returned HTTP {(int)resp.StatusCode}." : "Cloud Relay unreachable." };

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            string resolvedHash = root.TryGetProperty("infoHash", out var ihEl) ? (ihEl.GetString() ?? cleanHash) : cleanHash;
            var peers = new List<JsonElement>();
            if (root.TryGetProperty("peers", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pArr.EnumerateArray())
                    peers.Add(p.Clone());
            }
            JsonElement? torrentState = root.TryGetProperty("torrentState", out var tsEl) && tsEl.ValueKind != JsonValueKind.Null
                ? tsEl.Clone()
                : null;

            return new
            {
                ok = true,
                roomId = cfg.RoomId,
                relayUrl = _lastHealthyRelayUrl,
                infoHash = resolvedHash,
                peers,
                torrentState
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, roomId = cfg.RoomId, infoHash = cleanHash, peers = Array.Empty<object>(), message = ex.Message };
        }
    }

    public object UpdatePartyNetworkConfig(int? p2pPort, bool? lanAutoDiscovery)
    {
        string partyCfgPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "friends-party-config.json");
        lock (_lock)
        {
            JsonObject root;
            try
            {
                string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(partyCfgPath);
                root = (!string.IsNullOrWhiteSpace(raw) ? JsonNode.Parse(raw) as JsonObject : null) ?? new JsonObject();
            }
            catch
            {
                root = new JsonObject();
            }

            int curPort = root["p2pPort"]?.GetValue<int>() ?? 47890;
            bool curLan = root["lanAutoDiscovery"]?.GetValue<bool>() ?? true;

            if (p2pPort.HasValue)
                curPort = Math.Clamp(p2pPort.Value, 1024, 65530);
            if (lanAutoDiscovery.HasValue)
                curLan = lanAutoDiscovery.Value;

            root["p2pPort"] = curPort;
            root["lanAutoDiscovery"] = curLan;
            AtomicJsonStore.WriteText(partyCfgPath, root.ToJsonString(UccJson.Indented));

            LiveEventBus.Emit(
                category: "action_applied",
                title: "Saved Party Network Configuration",
                summary: $"P2P Port: :{curPort} • LAN Auto-Discovery: {(curLan ? "ON" : "OFF")}",
                severity: "success",
                refreshTargets: new[] { "party" },
                source: "Friends & Party");

            return new
            {
                ok = true,
                p2pPort = curPort,
                lanAutoDiscovery = curLan,
                message = $"Saved Party P2P Port (:{curPort}) and LAN Auto-Discovery ({(curLan ? "ON" : "OFF")})."
            };
        }
    }

    // =========================================================================
    // .NET 11 X25519 PERFECT FORWARD SECRECY & WEBSOCKETSTREAM JSON HELPERS
    // =========================================================================
    private (byte[] PublicSpki, string PublicBase64, X25519DiffieHellman PrivateKey) EnsureLocalX25519Identity()
    {
        lock (_lock)
        {
            if (_localX25519PrivateKey is null || _localX25519PublicSpki is null || _localX25519PublicBase64 is null)
            {
                (_localX25519PublicSpki, _localX25519PrivateKey) = X25519ForwardSecrecyHelper.GenerateKeyPair();
                _localX25519PublicBase64 = Convert.ToBase64String(_localX25519PublicSpki);
            }
            return (_localX25519PublicSpki, _localX25519PublicBase64, _localX25519PrivateKey);
        }
    }

    public string GetLocalX25519PublicKeyBase64() => EnsureLocalX25519Identity().PublicBase64;

    public string SealForwardSecretRoomPayload(string plaintextJson, string peerPublicKeyBase64) =>
        SealForwardSecretRoomPayload(plaintextJson, peerPublicKeyBase64, ReadOnlySpan<byte>.Empty);

    public string SealForwardSecretRoomPayload(
        string plaintextJson,
        string peerPublicKeyBase64,
        ReadOnlySpan<byte> associatedData)
    {
        ArgumentNullException.ThrowIfNull(plaintextJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(peerPublicKeyBase64);
        return X25519ForwardSecrecyHelper.SealUtf8ToBase64Url(plaintextJson, peerPublicKeyBase64, associatedData);
    }

    public string OpenForwardSecretRoomPayload(string sealedEnvelopeBase64) =>
        OpenForwardSecretRoomPayload(sealedEnvelopeBase64, ReadOnlySpan<byte>.Empty);

    public string OpenForwardSecretRoomPayload(
        string sealedEnvelopeBase64,
        ReadOnlySpan<byte> associatedData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sealedEnvelopeBase64);
        X25519DiffieHellman privateKey = EnsureLocalX25519Identity().PrivateKey;
        return X25519ForwardSecrecyHelper.OpenBase64UrlToUtf8(sealedEnvelopeBase64, privateKey, associatedData);
    }

    public static async Task<T?> ReadJsonOverWebSocketStreamAsync<T>(
        WebSocket webSocket,
        JsonSerializerOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(webSocket);
        await using WebSocketStream readable = WebSocketStream.CreateReadableMessageStream(webSocket);
        return await JsonSerializer.DeserializeAsync<T>(readable, options ?? UccJson.Web, ct).ConfigureAwait(false);
    }

    public static async Task WriteJsonOverWebSocketStreamAsync<T>(
        WebSocket webSocket,
        T payload,
        JsonSerializerOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(webSocket);
        await using WebSocketStream writable = WebSocketStream.CreateWritableMessageStream(webSocket, WebSocketMessageType.Text);
        await JsonSerializer.SerializeAsync(writable, payload, options ?? UccJson.Web, ct).ConfigureAwait(false);
        await writable.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        DisconnectCloudRoom();
        X25519DiffieHellman? x25519;
        lock (_lock)
        {
            x25519 = _localX25519PrivateKey;
            _localX25519PrivateKey = null;
            _localX25519PublicSpki = null;
            _localX25519PublicBase64 = null;
        }
        try { x25519?.Dispose(); } catch { }
    }
}
