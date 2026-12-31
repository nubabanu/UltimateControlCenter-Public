using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace UltimateControlCenter.Services;

#region Friends & Party Models

public sealed class PartyConfigState
{
    public string DisplayNickname { get; set; } = Environment.UserName;
    public bool P2pServerEnabled { get; set; }
    public bool HostingChosen { get; set; } // Legacy saves did not distinguish exporting from hosting.
    public bool StartRoomWithUcc { get; set; }
    internal void RestoreStartupChoice()
    {
        P2pServerEnabled &= StartRoomWithUcc;
        // A forwarded game port belongs to the current session only.
        LanBroadcastRelayEnabled = false;
    }
    public int P2pPort { get; set; } = 47890;
    public string RoomKey { get; set; } = Guid.NewGuid().ToString("N")[..20];
    public bool HostOnlyControl { get; set; } = false;
    public bool LanAutoDiscovery { get; set; } = true;
    public bool LanBroadcastRelayEnabled { get; set; } = false;
    public List<int> LanRelayGamePorts { get; set; } = new() { 27015, 7777, 10777, 11777, 34197, 14242, 6112, 47624, 2302, 4445, 1234, 7808, 8088, 30814, 43384 };
    public List<SavedFriendPeer> SavedFriends { get; set; } = new();
}

public sealed class SavedFriendPeer
{
    public string Id { get; set; } = "fr_" + Guid.NewGuid().ToString("N")[..8];
    public string Nickname { get; set; } = "";
    public string HostIp { get; set; } = "";
    public int Port { get; set; } = 47890;
    public int RelayUdpPort { get; set; } = 47892;
    public string RoomKey { get; set; } = "";
    public string InviteUri { get; set; } = "";
    public string LastSeenIso { get; set; } = "";
}

public sealed class ConnectedPartyPeer
{
    public string PeerId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string IpAddress { get; set; } = "";
    public int Port { get; set; } = 47890;
    public int RelayUdpPort { get; set; } = 47892;
    public string CurrentActivity { get; set; } = "Idle in Lobby";
    public bool IsBuffering { get; set; }
    public double ReportedPosSec { get; set; }
    public DateTime LastHeartbeatUtc { get; set; } = DateTime.UtcNow;
}

public sealed class MediaTrackInfo
{
    public int Index { get; set; }          // Global stream index or 1-based mpv track index
    public int MpvTrackId { get; set; }     // 1-based audio/sub track number for mpv --aid / --sid
    public string Type { get; set; } = "";  // audio | sub
    public string Codec { get; set; } = "";
    public string Language { get; set; } = "und";
    public string Title { get; set; } = "";
    public string Channels { get; set; } = "";
    public bool IsExternalFile { get; set; }
    public string ExternalPath { get; set; } = "";
}

public sealed class WatchPartySessionState
{
    public bool Active { get; set; }
    public string SessionId { get; set; } = "";
    public string Domain { get; set; } = "film"; // film | tv | custom
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string EpisodeCode { get; set; } = "";
    public string HostedFilePath { get; set; } = "";
    public long FileSizeBytes { get; set; }
    public double DurationSec { get; set; }
    public bool IsPlaying { get; set; }
    public double BasePositionSec { get; set; }
    public long StateUpdatedUnixMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long Revision { get; set; } = 1;
    public bool HostOnlyControl { get; set; }
    public string WaitingForBufferPeer { get; set; } = "";
    public List<MediaTrackInfo> AudioTracks { get; set; } = new();
    public List<MediaTrackInfo> SubtitleTracks { get; set; } = new();
}

public sealed class CompactPeerGameDigest
{
    public string NormKey { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public string SteamAppId { get; set; } = "";
    public bool IsInstalled { get; set; }
    public bool IsCoop { get; set; }
    public string InstalledVersion { get; set; } = "";
    public string ExeHashShort { get; set; } = "";
}

public sealed class TailscaleMeshPeerInfo
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("hostName")]
    public string HostName { get; set; } = "";

    [JsonPropertyName("dnsName")]
    public string DnsName { get; set; } = "";

    [JsonPropertyName("os")]
    public string Os { get; set; } = "";

    [JsonPropertyName("ipv4")]
    public string Ipv4 { get; set; } = "";

    [JsonPropertyName("tailscaleIps")]
    public List<string> TailscaleIps { get; set; } = new();

    [JsonPropertyName("online")]
    public bool Online { get; set; }

    [JsonPropertyName("active")]
    public bool Active { get; set; }

    [JsonPropertyName("connectionMode")]
    public string ConnectionMode { get; set; } = "idle";

    [JsonPropertyName("curAddr")]
    public string CurAddr { get; set; } = "";

    [JsonPropertyName("relayCode")]
    public string RelayCode { get; set; } = "";

    [JsonPropertyName("rxBytes")]
    public long RxBytes { get; set; }

    [JsonPropertyName("txBytes")]
    public long TxBytes { get; set; }

    [JsonPropertyName("lastSeen")]
    public string LastSeen { get; set; } = "";

    [JsonPropertyName("suggestedPartyInviteHost")]
    public string SuggestedPartyInviteHost { get; set; } = "";
}

#endregion

/// <summary>
/// v9.0 Encrypted P2P Friends, Synchronized mpv/HTTP-Range Watch Party (Mode A Host-Stream + Mode B Dual-Local 4K HDR),
/// Shared Co-Op Library &amp; Version Parity Matcher, Native UDP LAN Broadcast Relay over Tailscale, and Friend Pack Exporter.
/// Runs an isolated user-mode Kestrel P2P server (zero Admin/URLACL needed) restricted strictly to LAN &amp; Tailscale IPs + RoomKey.
/// </summary>
public sealed class FriendsAndPartyService : IDisposable
{
    private const int DiscoveryUdpPort = 47891;
    private const int RelayTunnelUdpPort = 47892;
    private const string PartyMpvPipeName = "ucc-mpv-party";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient PeerHttp = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly HttpClient PeerLibraryHttp = new() { Timeout = TimeSpan.FromSeconds(25) };

    private readonly ProcessRunner _runner;
    private TasteDiscoveryAndSpaceService? _tasteSpace;
    private CinemaAndSystemService? _cinema;
    private TvSeriesService? _tvSeries;
    private UniversalGameUpdaterService? _gameUpdater;
    private HydraParityService? _hydraParity;
    private SteamParityService? _steamParity;
    private GameMetricsOverlayService? _gameOverlay;
    private MobileRemoteAndVoiceAlertsService? _mobileRemote;
    private CloudPartyAndSyncService? _cloudParty;
    private Func<string, string, bool>? _scopedFriendTokenVerifier;

    public void AttachScopedTokenVerifier(Func<string, string, bool> verifier) =>
        _scopedFriendTokenVerifier = verifier;

    public int ActualBoundP2pPort => _actualBoundP2pPort > 0 ? _actualBoundP2pPort : _cfg.P2pPort;
    internal event Action? SharingStopped;
    public bool IsP2pServerRunning => _p2pServer != null && _actualBoundP2pPort > 0;

    public void AttachMobileAndCloudServices(MobileRemoteAndVoiceAlertsService mobileRemote, CloudPartyAndSyncService cloudParty)
    {
        _mobileRemote = mobileRemote;
        _cloudParty = cloudParty;
        // Pre-arm deterministic Zero-Tailscale Cloud Relay Room ID from local RoomKey so friends pasting even a LAN ucc-party:// link can bridge over internet!
        if (!PcProfileManager.PortableIsolatedMode && _cloudParty.ShouldBroadcastWatchParty())
        {
            string rk, nk;
            lock (_lock) { rk = _cfg.RoomKey; nk = _cfg.DisplayNickname; }
            _cloudParty.BuildInternetInviteFromP2pKey(rk, nk, autoConnectHostInBackground: false);
        }
        _cloudParty.OnRemoteWatchSyncReceived += st =>
        {
            if (!st.Active || string.IsNullOrWhiteSpace(st.Title)) return;
            // Ignore self-echoed cloud sync events
            if (!string.IsNullOrWhiteSpace(st.UpdatedBy) && string.Equals(st.UpdatedBy, _cfg.DisplayNickname, StringComparison.OrdinalIgnoreCase))
                return;

            WatchPartySessionState? applySnap = null;
            lock (_lock)
            {
                long curRev = _activeRole == "host" ? _watch.Revision : (_lastRemoteWatchState?.Revision ?? 0);
                if (st.Revision > 0 && st.Revision <= curRev) return;

                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (_activeRole == "host" && _watch.Active)
                {
                    _watch.IsPlaying = st.IsPlaying;
                    _watch.BasePositionSec = Math.Max(0, st.PositionSec);
                    _watch.StateUpdatedUnixMs = nowMs;
                    _watch.Revision = st.Revision > _watch.Revision ? st.Revision : (_watch.Revision + 1);
                    applySnap = CloneWatchStateWithLivePosition(_watch);
                }
                else
                {
                    _lastRemoteWatchState ??= new WatchPartySessionState();
                    _lastRemoteWatchState.Active = true;
                    _lastRemoteWatchState.Title = st.Title;
                    _lastRemoteWatchState.Domain = st.Domain;
                    _lastRemoteWatchState.IsPlaying = st.IsPlaying;
                    _lastRemoteWatchState.BasePositionSec = Math.Max(0, st.PositionSec);
                    _lastRemoteWatchState.StateUpdatedUnixMs = nowMs;
                    _lastRemoteWatchState.Revision = st.Revision > 0 ? st.Revision : (_lastRemoteWatchState.Revision + 1);
                    applySnap = CloneWatchStateWithLivePosition(_lastRemoteWatchState);
                }
                // Suppress local echo so RunMpvWatchPartySyncLoopAsync never ping-pongs or snaps mpv back!
                _suppressLocalEchoUntilUtc = DateTime.UtcNow.AddMilliseconds(1500);
                _lastLocalMpvPaused = !st.IsPlaying;
                _lastLocalMpvPos = Math.Max(0, st.PositionSec);
            }

            if (applySnap != null)
            {
                var snapCopy = applySnap;
                _ = Task.Run(async () =>
                {
                    try { await ApplyRoomStateToLocalMpvAsync(snapCopy, forceSeek: true); } catch { }
                });
            }
        };
    }

    private readonly string _cfgPath;
    private readonly string _machinePeerId;
    private readonly Lock _lock = new();
    private PartyConfigState _cfg;
    private WatchPartySessionState _watch = new();
    private ActiveMultiplayerLobbyState _gameLobby = new();

    // If joined to a remote friend's room as Guest:
    private SavedFriendPeer? _joinedRemoteHost;
    private WatchPartySessionState? _lastRemoteWatchState;
    private ActiveMultiplayerLobbyState? _lastRemoteGameLobbyState;
    private string _activeRole = "host"; // host | guest

    // P2P Server & Background Workers
    private WebApplication? _p2pServer;
    private int _actualBoundP2pPort;
    private int _actualBoundRelayTunnelUdpPort = RelayTunnelUdpPort;
    private readonly bool _headlessTestMode;
    private CancellationTokenSource? _discoveryLifetime;
    private void UpdateDiscovery()
    {
        lock(_lock)
        {
            if(_headlessTestMode || !IsP2pServerRunning || !_cfg.P2pServerEnabled || !_cfg.LanAutoDiscovery)
            {
                _discoveryLifetime?.Cancel();
                _discoveryLifetime?.Dispose();
                _discoveryLifetime=null;
                _lanBeacons.Clear();
                return;
            }
            if(_discoveryLifetime!=null)return;
            _discoveryLifetime=CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            var token=_discoveryLifetime.Token;
            _=Task.Run(()=>RunLanDiscoveryLoopAsync(token),token);
        }
    }
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, ConnectedPartyPeer> _connectedPeers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DateTime SeenUtc, string Nick, string Ip, int Port, string Activity)> _lanBeacons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (long Ticks, string Hash12)> _exeHashCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<ulong, long> _recentRelayedPacketHashes = new();
    private readonly HashSet<int> _reservedHostedServerPorts = new();
    private List<CompactPeerGameDigest>? _cachedLibraryDigest;
    private DateTime _cachedLibraryDigestUtc = DateTime.MinValue;
    private readonly Lock _digestBuildLock = new();

    // UDP LAN Broadcast Relay state
    private UdpClient? _relayTunnelUdp;
    private readonly List<UdpClient> _gamePortListeners = new();
    private long _relayedTxPackets;
    private long _relayedRxPackets;
    private string _lastRelayNote = "Stopped";

    // Local mpv sync tracking
    private double _lastLocalMpvPos;
    private bool _lastLocalMpvPaused = true;
    private long _lastAppliedRevision;
    private DateTime _suppressLocalEchoUntilUtc = DateTime.MinValue;
    private bool _guestTranscodeActive;
    private bool _guestLocalMode;
    private double _guestStreamStartOffsetSec;
    private DateTime _guestTranscodeSeekPendingUntilUtc = DateTime.MinValue;
    private string _guestSessionId = "";
    private int _guestAudioTrackId;
    private int _guestSubTrackId;
    private int _lastWatchPartyMpvPid;
    private readonly SemaphoreSlim _partyTranscodeSem = new(4, 4);

    public bool IsLocalWatchPartyMpvRunningFast() =>
        ProcessRunner.IsProcessRunningFast(Volatile.Read(ref _lastWatchPartyMpvPid));

    public FriendsAndPartyService(ProcessRunner runner, bool headlessTestMode = false)
    {
        _runner = runner;
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(ccDir);
        _cfgPath = Path.Combine(ccDir, "friends-party-config.json");
        _machinePeerId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName + "|" + Environment.UserName)))[..12].ToLowerInvariant();
        _headlessTestMode = headlessTestMode || PcProfileManager.LocalOnly;
        _cfg = LoadConfigOrDefault();

        if (_headlessTestMode || _cfg.P2pServerEnabled)
        {
            StartIsolatedP2pServer(_headlessTestMode);
        }
        UpdateDiscovery();
        _ = Task.Run(() => RunMpvWatchPartySyncLoopAsync(_cts.Token));
    }

    public void AttachServices(
        TasteDiscoveryAndSpaceService tasteSpace,
        CinemaAndSystemService cinema,
        TvSeriesService tvSeries,
        UniversalGameUpdaterService gameUpdater,
        HydraParityService hydraParity,
        SteamParityService steamParity,
        GameMetricsOverlayService gameOverlay)
    {
        _tasteSpace = tasteSpace;
        _cinema = cinema;
        _tvSeries = tvSeries;
        _gameUpdater = gameUpdater;
        _hydraParity = hydraParity;
        _steamParity = steamParity;
        _gameOverlay = gameOverlay;
    }

    private PartyConfigState LoadConfigOrDefault()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                var loaded = JsonSerializer.Deserialize<PartyConfigState>(File.ReadAllText(_cfgPath), JsonOpts);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.RoomKey) || loaded.RoomKey.Length < 12)
                        loaded.RoomKey = Guid.NewGuid().ToString("N")[..20];
                    if (string.IsNullOrWhiteSpace(loaded.DisplayNickname))
                        loaded.DisplayNickname = Environment.UserName;
                    if (loaded.P2pPort is < 1024 or > 65530) loaded.P2pPort = 47890;
                    loaded.LanRelayGamePorts ??= new() { 27015, 7777, 14242, 6112, 47624, 2302 };
                    loaded.SavedFriends ??= new();
                    loaded.RestoreStartupChoice();
                    return loaded;
                }
            }
        }
        catch { }
        var fresh = new PartyConfigState();
        SaveConfig(fresh);
        return fresh;
    }

    private bool SaveConfig(PartyConfigState? state = null)
    {
        try
        {
            var s = state ?? _cfg;
            string tmp = _cfgPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _cfgPath, overwrite: true);
            return true;
        }
        catch { return false; }
    }

    // =========================================================================
    // 1. ISOLATED P2P SERVER (USER-MODE KESTREL, LAN + TAILSCALE + ROOMKEY ONLY)
    // =========================================================================
    private static bool IsAllowedPeerIp(IPAddress? ip)
    {
        if (ip == null) return false;
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 127 || b[0] == 10) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            // Tailscale WireGuard CGNAT space: 100.64.0.0/10 (100.64.x.x .. 100.127.x.x)
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;
            return false;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
            byte[] b = ip.GetAddressBytes();
            // Tailscale IPv6 ULA fd7a:115c:a1e0::/48 & fc00::/7
            if ((b[0] & 0xFE) == 0xFC) return true;
        }
        return false;
    }

    private void StartIsolatedP2pServer(bool preferEphemeralIfBusy)
    {
        // A temporary wildcard bind is enough to trigger Windows Firewall,
        // even when the real listener is local. Let Kestrel allocate its port.
        bool local = _headlessTestMode || PcProfileManager.LocalOnly;
        int portToBind = local || preferEphemeralIfBusy ? 0 : _cfg.P2pPort;
        var address = local ? IPAddress.Loopback : IPAddress.Any;
        try
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(k =>
            {
                k.Listen(address, portToBind);
            });

            var app = builder.Build();

            // Strict P2P Firewall + RoomKey / Mobile Remote PIN Authentication Middleware
            app.Use(async (ctx, next) =>
            {
                var remoteIp = ctx.Connection.RemoteIpAddress;
                if (!IsAllowedPeerIp(remoteIp))
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await ctx.Response.WriteAsJsonAsync(new { ok = false, error = "P2P Party & Mobile Remote server only accepts LAN and Tailscale Mesh connections." });
                    return;
                }

                // Allow Mobile Couch Remote PWA routes (authenticated by Mobile Remote PIN)
                if (ctx.Request.Path.StartsWithSegments("/remote"))
                {
                    if (_mobileRemote == null || !_mobileRemote.IsRemoteEnabled())
                    {
                        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                        await ctx.Response.WriteAsJsonAsync(new { ok = false, error = "Mobile Couch Remote is disabled in UCC settings." });
                        return;
                    }
                    if (ctx.Request.Path.StartsWithSegments("/remote/api"))
                    {
                        string pin = ctx.Request.Headers["X-Remote-Pin"].FirstOrDefault()
                            ?? ctx.Request.Query["pin"].FirstOrDefault() ?? "";
                        if (!_mobileRemote.ValidateRemotePin(pin))
                        {
                            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            await ctx.Response.WriteAsJsonAsync(new { ok = false, error = "Invalid Mobile Remote PIN." });
                            return;
                        }
                    }
                    await next();
                    return;
                }

                string suppliedKey = ctx.Request.Headers["X-Party-Key"].FirstOrDefault()
                    ?? ctx.Request.Query["key"].FirstOrDefault()
                    ?? "";

                string expectedKey;
                lock (_lock) expectedKey = _cfg.RoomKey;

                bool keyValid = !string.IsNullOrEmpty(suppliedKey) &&
                    CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(suppliedKey), Encoding.UTF8.GetBytes(expectedKey));

                if (!keyValid && !string.IsNullOrEmpty(suppliedKey) && suppliedKey.StartsWith("ucc_ftk_", StringComparison.Ordinal))
                {
                    string deterministicRoomId = CloudPartyAndSyncService.DeriveDeterministicCloudRoomId(expectedKey);
                    string currentRoomId = _cloudParty?.GetRelayCredentials().RoomId ?? deterministicRoomId;
                    var verifier = _scopedFriendTokenVerifier;
                    if (verifier != null)
                    {
                        keyValid = verifier(suppliedKey, currentRoomId)
                            || (!string.Equals(currentRoomId, deterministicRoomId, StringComparison.OrdinalIgnoreCase)
                                && verifier(suppliedKey, deterministicRoomId));
                    }
                    else
                    {
                        keyValid = Wave5CloudPerksAndEcosystemService.VerifyLocalSignedFriendTokenStatic(suppliedKey, currentRoomId)
                            || (!string.Equals(currentRoomId, deterministicRoomId, StringComparison.OrdinalIgnoreCase)
                                && Wave5CloudPerksAndEcosystemService.VerifyLocalSignedFriendTokenStatic(suppliedKey, deterministicRoomId));
                    }
                }

                if (!keyValid)
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await ctx.Response.WriteAsJsonAsync(new { ok = false, error = "Invalid or expired Party Room Invite Key." });
                    return;
                }
                await next();
            });

            // Mobile Couch Remote PWA routes (ASUS ROG Phone 6 / Any Phone over LAN/Tailscale Wi-Fi)
            app.MapGet("/remote", () =>
                Results.Content(MobileRemoteAndVoiceAlertsService.BuildMobileRemoteHtml("", _mobileRemote?.GetTelemetryRefreshMs() ?? 1500), "text/html; charset=utf-8"));
            app.MapGet("/remote/manifest.webmanifest", () =>
                Results.Content(MobileRemoteAndVoiceAlertsService.BuildMobileManifestJson(), "application/manifest+json; charset=utf-8"));
            app.MapGet("/remote/api/telemetry", () =>
                Results.Json(_mobileRemote?.GetLiveMobileTelemetrySnapshot() ?? new { ok = false }, JsonOpts));
            app.MapPost("/remote/api/action", async (HttpContext ctx) =>
            {
                if (_mobileRemote == null) return Results.Json(new { ok = false, message = "Remote unavailable." });
                using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
                string act = doc.RootElement.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
                string val = doc.RootElement.TryGetProperty("value", out var v) ? (v.GetString() ?? "") : "";
                return Results.Json(await _mobileRemote.ExecuteMobileRemoteActionAsync(act, val), JsonOpts);
            });

            app.MapPost("/party/handshake", async (HttpContext ctx) =>
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
                var r = doc.RootElement;
                string pid = r.TryGetProperty("peerId", out var p) ? (p.GetString() ?? Guid.NewGuid().ToString("N")[..8]) : Guid.NewGuid().ToString("N")[..8];
                string nick = r.TryGetProperty("nickname", out var n) ? (n.GetString() ?? "Friend") : "Friend";
                int pPort = r.TryGetProperty("port", out var pt) && pt.ValueKind == JsonValueKind.Number ? pt.GetInt32() : 47890;
                int pRelayPort = r.TryGetProperty("relayUdpPort", out var rpt) && rpt.ValueKind == JsonValueKind.Number ? rpt.GetInt32() : RelayTunnelUdpPort;
                string act = r.TryGetProperty("activity", out var ac) ? (ac.GetString() ?? "Connected") : "Connected";
                bool buf = r.TryGetProperty("isBuffering", out var bf) && bf.ValueKind == JsonValueKind.True;
                double pos = r.TryGetProperty("positionSec", out var ps) && ps.ValueKind == JsonValueKind.Number ? ps.GetDouble() : 0;

                string remoteIpStr = ctx.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "127.0.0.1";
                _connectedPeers[pid] = new ConnectedPartyPeer
                {
                    PeerId = pid,
                    Nickname = nick,
                    IpAddress = remoteIpStr,
                    Port = pPort,
                    RelayUdpPort = pRelayPort > 0 ? pRelayPort : RelayTunnelUdpPort,
                    CurrentActivity = act,
                    IsBuffering = buf,
                    ReportedPosSec = pos,
                    LastHeartbeatUtc = DateTime.UtcNow
                };

                UpdateRoomBufferingHold();

                WatchPartySessionState watchSnap;
                ActiveMultiplayerLobbyState lobbySnap;
                string hostNick;
                lock (_lock)
                {
                    hostNick = _cfg.DisplayNickname;
                    watchSnap = CloneWatchStateWithLivePosition(_watch);
                    lobbySnap = _gameLobby;
                }

                return Results.Json(new
                {
                    ok = true,
                    hostPeerId = _machinePeerId,
                    hostNickname = hostNick,
                    hostActivity = GetCurrentLocalActivityLabel(),
                    port = _actualBoundP2pPort,
                    relayUdpPort = _actualBoundRelayTunnelUdpPort,
                    watchParty = watchSnap,
                    gameLobby = lobbySnap,
                    peers = GetActivePeersSnapshot()
                }, JsonOpts);
            });

            app.MapGet("/party/state", () =>
            {
                WatchPartySessionState watchSnap;
                ActiveMultiplayerLobbyState lobbySnap;
                string hostNick;
                lock (_lock)
                {
                    hostNick = _cfg.DisplayNickname;
                    watchSnap = CloneWatchStateWithLivePosition(_watch);
                    lobbySnap = _gameLobby;
                }
                return Results.Json(new
                {
                    ok = true,
                    hostPeerId = _machinePeerId,
                    hostNickname = hostNick,
                    hostActivity = GetCurrentLocalActivityLabel(),
                    relayUdpPort = _actualBoundRelayTunnelUdpPort,
                    watchParty = watchSnap,
                    gameLobby = lobbySnap,
                    peers = GetActivePeersSnapshot()
                }, JsonOpts);
            });

            app.MapPost("/party/command", async (HttpContext ctx) =>
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
                var r = doc.RootElement;
                string cmd = r.TryGetProperty("command", out var c) ? (c.GetString() ?? "") : "";
                double? seekSec = r.TryGetProperty("positionSec", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : null;
                string senderNick = r.TryGetProperty("nickname", out var n) ? (n.GetString() ?? "Friend") : "Friend";

                lock (_lock)
                {
                    if (!_watch.Active)
                        return Results.Json(new { ok = false, message = "No active Watch Party on host." }, JsonOpts);
                    if (_watch.HostOnlyControl)
                        return Results.Json(new { ok = false, message = "Host-Only Playback Lock is enabled." }, JsonOpts);
                }

                var updated = ApplyAuthoritativePlaybackCommand(cmd, seekSec, $"Peer {senderNick}");
                return Results.Json(new { ok = true, watchParty = updated }, JsonOpts);
            });

            app.MapGet("/party/library", () =>
            {
                var digest = BuildLocalLibraryDigest();
                return Results.Json(new
                {
                    ok = true,
                    hostNickname = _cfg.DisplayNickname,
                    count = digest.Count,
                    games = digest
                }, JsonOpts);
            });

            // Authenticated HTTP Range stream of ONLY the single explicitly hosted Watch Party video file
            app.MapGet("/party/stream", async (HttpContext ctx) =>
            {
                string hostedPath;
                lock (_lock) hostedPath = _watch.Active ? _watch.HostedFilePath : "";
                if (string.IsNullOrWhiteSpace(hostedPath) || !File.Exists(hostedPath))
                {
                    ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                    await ctx.Response.WriteAsync("No Watch Party video file is currently hosted.");
                    return;
                }

                bool transcode = ctx.Request.Query["transcode"].FirstOrDefault() == "1";
                int.TryParse(ctx.Request.Query["audioIdx"].FirstOrDefault() ?? "0", out int audioIdx);
                double.TryParse(ctx.Request.Query["startSec"].FirstOrDefault() ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out double startSec);

                if (!transcode)
                {
                    string ext = Path.GetExtension(hostedPath).ToLowerInvariant();
                    string mime = ext switch
                    {
                        ".mp4" or ".m4v" => "video/mp4",
                        ".webm" => "video/webm",
                        _ => "video/x-matroska"
                    };
                    await Results.File(hostedPath, mime, enableRangeProcessing: true).ExecuteAsync(ctx);
                    return;
                }

                // Live FFmpeg GPU/CPU fragmented MP4 stream with viewer's chosen audio track (capped to 4 concurrent transcodes)
                string? ffmpeg = ResolveFfmpegOrProbe("ffmpeg.exe");
                if (string.IsNullOrEmpty(ffmpeg))
                {
                    await Results.File(hostedPath, "video/x-matroska", enableRangeProcessing: true).ExecuteAsync(ctx);
                    return;
                }
                if (!await _partyTranscodeSem.WaitAsync(TimeSpan.FromSeconds(5), ctx.RequestAborted))
                {
                    ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    await ctx.Response.WriteAsync("Too many active Watch Party transcode streams.");
                    return;
                }
                try
                {
                    ctx.Response.ContentType = "video/mp4";
                    string ssArg = startSec > 0.5 ? $"-ss {startSec.ToString("0.##", CultureInfo.InvariantCulture)} " : "";
                    string mapAud = audioIdx > 0 ? $"0:a:{Math.Max(0, audioIdx - 1)}?" : "0:a:0?";
                    string gpuEncArgs = SelectPartyGpuH264Args();
                    string commonTail = "-c:a aac -b:a 192k -ac 2 -movflags +frag_keyframe+empty_moov+default_base_moof -f mp4 pipe:1";
                    string args = $"-hide_banner -loglevel error {ssArg}-i \"{hostedPath}\" -map 0:v:0 -map {mapAud} {gpuEncArgs} {commonTail}";

                    static Process? StartDrainedFfmpeg(string exe, string arguments)
                    {
                        var p = new Process
                        {
                            StartInfo = new ProcessStartInfo
                            {
                                FileName = exe,
                                Arguments = arguments,
                                UseShellExecute = false,
                                CreateNoWindow = true,
                                RedirectStandardOutput = true,
                                RedirectStandardError = true
                            }
                        };
                        // Drain stderr continuously so FFmpeg never deadlocks on the 4 KB Windows pipe buffer!
                        p.ErrorDataReceived += (_, _) => { };
                        if (!p.Start()) { p.Dispose(); return null; }
                        p.BeginErrorReadLine();
                        return p;
                    }

                    Process? proc = StartDrainedFfmpeg(ffmpeg, args);
                    await Task.Delay(480, ctx.RequestAborted);
                    if (proc == null || !ProcessRunner.IsProcessRunningFast(proc.Id))
                    {
                        try { proc?.Dispose(); } catch { }
                        string swArgs = $"-hide_banner -loglevel error {ssArg}-i \"{hostedPath}\" -map 0:v:0 -map {mapAud} -vf \"scale='min(1920,iw)':-2\" -c:v libx264 -preset ultrafast -crf 22 -pix_fmt yuv420p {commonTail}";
                        proc = StartDrainedFfmpeg(ffmpeg, swArgs);
                    }
                    if (proc == null) return;
                    using (proc)
                    {
                        try
                        {
                            await proc.StandardOutput.BaseStream.CopyToAsync(ctx.Response.Body, 65536, ctx.RequestAborted);
                        }
                        catch { }
                        finally
                        {
                            try
                            {
                                if (ProcessRunner.IsProcessRunningFast(proc.Id))
                                    _ = proc.SafeHandle.WaitForExitOrKillOnTimeout(TimeSpan.FromMilliseconds(150));
                            }
                            catch { try { proc.Kill(); } catch { } }
                        }
                    }
                }
                finally
                {
                    _partyTranscodeSem.Release();
                }
            });

            // Per-viewer independent subtitle track extraction to WebVTT/SRT
            app.MapGet("/party/subtitle", async (HttpContext ctx) =>
            {
                string hostedPath;
                List<MediaTrackInfo> subs;
                lock (_lock)
                {
                    hostedPath = _watch.Active ? _watch.HostedFilePath : "";
                    subs = _watch.SubtitleTracks.ToList();
                }
                if (string.IsNullOrWhiteSpace(hostedPath) || !File.Exists(hostedPath))
                    return Results.NotFound();

                int.TryParse(ctx.Request.Query["subId"].FirstOrDefault() ?? "1", out int subId);
                var track = subs.FirstOrDefault(s => s.MpvTrackId == subId) ?? subs.FirstOrDefault();
                if (track == null) return Results.NotFound();

                if (track.IsExternalFile && File.Exists(track.ExternalPath))
                    return Results.File(track.ExternalPath, "text/plain; charset=utf-8");

                string? ffmpeg = ResolveFfmpegOrProbe("ffmpeg.exe");
                if (string.IsNullOrEmpty(ffmpeg)) return Results.NotFound();

                int relSubIdx = Math.Max(0, subs.Where(s => !s.IsExternalFile).ToList().FindIndex(s => s.MpvTrackId == track.MpvTrackId));
                var res = await _runner.RunProcessAsync(
                    ffmpeg,
                    new[] { "-hide_banner", "-loglevel", "error", "-i", hostedPath, "-map", $"0:s:{relSubIdx}", "-f", "webvtt", "pipe:1" },
                    20000,
                    null,
                    false);
                return res.Ok && !string.IsNullOrWhiteSpace(res.StdOut)
                    ? Results.Text(res.StdOut, "text/vtt; charset=utf-8")
                    : Results.NotFound();
            });

            app.StartAsync().GetAwaiter().GetResult();
            _p2pServer = app;
            _actualBoundP2pPort = portToBind == 0 ? new Uri(app.Urls.Single()).Port : portToBind;
            _runner.Log("Friends P2P", $"Listening on {(local?"this PC only":"LAN/Tailscale")} · {_actualBoundP2pPort}");
        }
        catch (Exception ex)
        {
            _runner.Log("Friends P2P", $"Failed starting P2P Party listener: {ex.Message}");
        }
    }

    // =========================================================================
    // 2. NETWORK DETECTION, INVITE CODES & DASHBOARD STATUS
    // =========================================================================
    internal object ShareSummary()
    {
        lock(_lock)return new {name="Friends & Party",running=IsP2pServerRunning && _cfg.P2pServerEnabled,
            port=ActualBoundP2pPort,atStart=_cfg.StartRoomWithUcc,discoveryRequested=_discoveryLifetime!=null};
    }
    public bool GetP2pServerEnabled()
    {
        lock (_lock) return _cfg.P2pServerEnabled;
    }

    public sealed record PartyNetworkResult(bool ok,int p2pPort,bool lanAutoDiscovery,string message);

    public PartyNetworkResult UpdatePartyNetworkConfig(int? port,bool? discover)
    {
        lock(_lock)
        {
            int oldPort=_cfg.P2pPort;
            bool oldDiscovery=_cfg.LanAutoDiscovery;
            if(port.HasValue)_cfg.P2pPort=Math.Clamp(port.Value,1024,65530);
            if(discover.HasValue)_cfg.LanAutoDiscovery=discover.Value;
            if(!SaveConfig())
            {
                _cfg.P2pPort=oldPort;
                _cfg.LanAutoDiscovery=oldDiscovery;
                return new(false,oldPort,oldDiscovery,"Could not save network settings. Check write access and try again. No changes were applied.");
            }
            UpdateDiscovery();
            return new(true,_cfg.P2pPort,_cfg.LanAutoDiscovery,
                "Discovery updated. Port changes take effect on the next room start.");
        }
    }

    public object SetP2pServerEnabled(bool enabled, bool startWithUcc=false)
    {
        if(enabled && _headlessTestMode && !PcProfileManager.PortableIsolatedMode)
            return new {ok=false,message="Sharing is unavailable in a local preview."};
        lock (_lock)
        {
            if (!enabled) InvalidateHostPublication();
            // A one-session room cannot opt future sign-ins into sharing.
            _cfg.StartRoomWithUcc=enabled && startWithUcc;
            _cfg.P2pServerEnabled = enabled;
            SaveConfig();
        }
        if(!enabled)
        {
            UpdateDiscovery();
            if(_relayTunnelUdp!=null)SetLanBroadcastRelay(false,null);
            SharingStopped?.Invoke();
        }
        if (enabled && _p2pServer == null)
        {
            StartIsolatedP2pServer(_headlessTestMode);
            if (_p2pServer == null)
            {
                lock (_lock) { _cfg.P2pServerEnabled = false; _cfg.StartRoomWithUcc=false; SaveConfig(); }
                return new {ok=false,message="Could not start hosting on the selected port. Check the port in Friends & Party."};
            }
            UpdateDiscovery();
            if(!_headlessTestMode)BuildMyInviteUri(prepare:true);
        }
        else if (!enabled && _p2pServer != null)
        {
            var srv = _p2pServer;
            _p2pServer = null;
            _actualBoundP2pPort = 0;
            try
            {
                using var cts = new CancellationTokenSource(1200);
                srv.StopAsync(cts.Token).GetAwaiter().GetResult();
            }
            catch { }
        }
        return GetDashboardSnapshot();
    }

    public static (string TailscaleIp, bool TailscaleInstalled, bool TailscaleUp, string LanIp) DetectNetworkEndpoints()
    {
        string lanIp = PcProfileManager.DetectLanIp();
        string tsIp = "";
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] b = ua.Address.GetAddressBytes();
                    if (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                    {
                        tsIp = ua.Address.ToString();
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(tsIp)) break;
            }
        }
        catch { }

        bool tsInstalled = !string.IsNullOrEmpty(ResolveTailscaleExe())
            || !string.IsNullOrEmpty(tsIp);

        return (tsIp, tsInstalled, !string.IsNullOrEmpty(tsIp), lanIp);
    }

    public static string? ResolveTailscaleExe()
    {
        string?[] candidates =
        {
            UniversalPlatformResolver.ResolveToolExe("tailscale"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tailscale", "tailscale.exe"),
            PcProfileManager.FindOnLivePath("tailscale.exe")
        };

        foreach (var raw in candidates)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string clean = raw.Trim().Trim('"');
            if (clean.EndsWith("tailscale-ipn.exe", StringComparison.OrdinalIgnoreCase))
            {
                string sibling = Path.Combine(Path.GetDirectoryName(clean) ?? "", "tailscale.exe");
                if (File.Exists(sibling)) return sibling;
                continue;
            }
            if (File.Exists(clean)) return clean;
        }
        return null;
    }

    public string BuildLanOrTailscaleInviteUri()
    {
        var net = DetectNetworkEndpoints();
        string bestHost = !string.IsNullOrEmpty(net.TailscaleIp) ? net.TailscaleIp : net.LanIp;
        int port = _actualBoundP2pPort > 0 ? _actualBoundP2pPort : _cfg.P2pPort;
        string key;
        string nick;
        lock (_lock) { key = _cfg.RoomKey; nick = _cfg.DisplayNickname; }
        return $"ucc-party://{bestHost}:{port}/{key}?nick={Uri.EscapeDataString(nick)}";
    }

    private DateTime _lastCloudDigestPushUtc = DateTime.MinValue;
    private string _lastCloudDigestSlot = "";
    private int _hostPublicationGeneration;

    private void InvalidateHostPublication()
    {
        _hostPublicationGeneration++;
        _lastCloudDigestPushUtc=DateTime.MinValue;
    }

    private void PushMyLibraryDigestToCloudInBackground(string slot)
    {
        if (_cloudParty == null || PcProfileManager.PortableIsolatedMode || !_cloudParty.ShouldBroadcastWatchParty()) return;
        var cloud = _cloudParty;
        string roomId=cloud.GetRelayCredentials().RoomId;
        bool host=slot=="lib_host";
        int generation;
        string nickname;
        lock (_lock)
        {
            if (host && (!IsP2pServerRunning || !_cfg.P2pServerEnabled || _activeRole!="host")) return;
            if (_lastCloudDigestSlot == slot && (DateTime.UtcNow - _lastCloudDigestPushUtc).TotalSeconds < 45) return;
            _lastCloudDigestSlot = slot;
            _lastCloudDigestPushUtc = DateTime.UtcNow;
            generation=_hostPublicationGeneration;
            nickname=_cfg.DisplayNickname;
        }
        // Only explicit requests publish. Dashboard polling never initiates a retry.
        var ct=_cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                string json = JsonSerializer.Serialize(new { hostNickname = nickname, games = BuildLocalLibraryDigest() }, JsonOpts);
                for (int attempt=0;attempt<(host ? 3 : 1);attempt++)
                {
                    if(attempt>0) await Task.Delay(TimeSpan.FromSeconds(attempt==1 ? 5 : 20),ct);
                    if (ct.IsCancellationRequested || !cloud.ShouldBroadcastWatchParty() ||
                        cloud.GetRelayCredentials().RoomId!=roomId) return;
                    lock(_lock)
                    {
                        if (host && (generation!=_hostPublicationGeneration || !IsP2pServerRunning ||
                            !_cfg.P2pServerEnabled || _activeRole!="host")) return;
                    }
                    if (await cloud.PushEncryptedRoomJsonSlotAsync(slot,json,ct)) return;
                }
                lock(_lock)
                    if(generation==_hostPublicationGeneration && _lastCloudDigestSlot==slot)
                        _lastCloudDigestPushUtc=DateTime.MinValue;
                _runner.Log("Friends P2P","Library publication failed. Retry by requesting the shared library again.");
            }
            catch (OperationCanceledException) when(ct.IsCancellationRequested) { }
            catch (Exception ex) { _runner.Log("Friends P2P","Could not prepare shared library (" + ex.GetType().Name + ")."); }
        });
    }

    public string BuildMyInviteUri(bool prepare=false)
    {
        if(_headlessTestMode)return "";
        if(!IsP2pServerRunning)return "";
        var net = DetectNetworkEndpoints();
        string key, nick;
        lock (_lock) { key = _cfg.RoomKey; nick = _cfg.DisplayNickname; }

        // Always pre-connect Host to deterministic Cloud Relay room (even when Tailscale is installed!)
        // so Guests whose direct :47890 connection is blocked by Firewall/CGNAT seamlessly bridge into a live room!
        string? cloudInvite = null;
        if (_cloudParty != null && _cloudParty.ShouldBroadcastWatchParty())
        {
            cloudInvite = _cloudParty.BuildInternetInviteFromP2pKey(key, nick, autoConnectHostInBackground: prepare);
            if(prepare)PushMyLibraryDigestToCloudInBackground("lib_host");
        }

        if (string.IsNullOrEmpty(net.TailscaleIp) && !string.IsNullOrEmpty(cloudInvite))
        {
            return cloudInvite;
        }
        return BuildLanOrTailscaleInviteUri();
    }

    public static string ExtractCleanInviteToken(string? raw)
    {
        string s = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(s)) return "";
        var uriMatch = Regex.Match(s, @"ucc-(?:cloud|party)://[^\s""'<>]+", RegexOptions.IgnoreCase);
        if (uriMatch.Success) return uriMatch.Value.TrimEnd('.', ',', ';', ')');
        var firstLine = s.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().Trim('<', '>', '"', '\''))
            .FirstOrDefault(l => !string.IsNullOrEmpty(l)) ?? "";
        return firstLine;
    }

    public static bool TryParseInviteUri(string raw, out string host, out int port, out string roomKey, out string nick)
    {
        host = ""; port = 47890; roomKey = ""; nick = "Friend";
        string s = ExtractCleanInviteToken(raw);
        if (string.IsNullOrEmpty(s)) return false;

        if (s.StartsWith("ucc-party://", StringComparison.OrdinalIgnoreCase))
        {
            string normalized = Regex.Replace(s, @"\s+", "%20");
            if (Uri.TryCreate(normalized, UriKind.Absolute, out var u))
            {
                host = u.Host;
                port = u.Port > 0 ? u.Port : 47890;
                roomKey = u.AbsolutePath.Trim('/');
                var qm = Regex.Match(u.Query, @"(?:^\?|&)nick=([^&]+)", RegexOptions.IgnoreCase);
                if (qm.Success) nick = Uri.UnescapeDataString(qm.Groups[1].Value);
                return !string.IsNullOrEmpty(host) && !string.IsNullOrEmpty(roomKey);
            }
        }

        // Also accept "IP:Port/Key" or "IP/Key"
        var m = Regex.Match(s, @"^([0-9a-zA-Z.\-]+)(?::(\d+))?/([A-Za-z0-9_\-]{6,})(?:\?nick=([^\s&]+))?$");
        if (m.Success)
        {
            host = m.Groups[1].Value;
            if (int.TryParse(m.Groups[2].Value, out int p) && p > 0) port = p;
            roomKey = m.Groups[3].Value;
            if (m.Groups[4].Success && !string.IsNullOrWhiteSpace(m.Groups[4].Value))
                nick = Uri.UnescapeDataString(m.Groups[4].Value);
            return true;
        }
        return false;
    }

    private string GetCurrentLocalActivityLabel()
    {
        lock (_lock)
        {
            if (_watch.Active)
                return $"Watch Party: {_watch.Title}{(!string.IsNullOrEmpty(_watch.EpisodeCode) ? $" ({_watch.EpisodeCode})" : "")}";
            if (_gameLobby.Active)
                return $"Hosting {_gameLobby.GameName} (:{_gameLobby.Port})";
        }
        var snap = _gameOverlay?.GetLiveSnapshot();
        if (snap is { IsGameActive: true } && !string.IsNullOrWhiteSpace(snap.ActiveApp))
            return $"Playing {snap.ActiveApp}";
        return "Online in UCC";
    }

    public void SetActiveMultiplayerLobby(ActiveMultiplayerLobbyState lobby)
    {
        bool relayActive;
        lock (_lock)
        {
            lobby.HostNickname = _cfg.DisplayNickname;
            _gameLobby = lobby;
            if (lobby.LanPorts is { Count: > 0 })
            {
                foreach (var lp in lobby.LanPorts)
                {
                    if (lp is > 1024 and <= 65534 && lp != DiscoveryUdpPort && lp != RelayTunnelUdpPort && !_cfg.LanRelayGamePorts.Contains(lp))
                        _cfg.LanRelayGamePorts.Add(lp);
                }
                SaveConfig();
            }
            relayActive = _cfg.LanBroadcastRelayEnabled && _relayTunnelUdp != null;
        }
        if (relayActive)
            SetLanBroadcastRelay(true, null);
    }

    public void ClearActiveMultiplayerLobby()
    {
        lock (_lock)
        {
            _gameLobby = new ActiveMultiplayerLobbyState();
        }
    }

    public ActiveMultiplayerLobbyState GetActiveGameLobbySnapshot()
    {
        lock (_lock)
        {
            if (_activeRole == "guest" && _lastRemoteGameLobbyState is { Active: true })
                return _lastRemoteGameLobbyState;
            return _gameLobby;
        }
    }

    public void ReserveLocalHostedServerPort(int port, bool reserved)
    {
        bool relayActive;
        lock (_lock)
        {
            if (reserved) _reservedHostedServerPorts.Add(port);
            else _reservedHostedServerPorts.Remove(port);
            relayActive = _cfg.LanBroadcastRelayEnabled && _relayTunnelUdp != null;
        }
        if (relayActive)
            SetLanBroadcastRelay(true, null);
    }

    private List<ConnectedPartyPeer> GetActivePeersSnapshot()
    {
        var cutoff = DateTime.UtcNow.AddSeconds(-45);
        foreach (var kv in _connectedPeers)
        {
            if (kv.Value.LastHeartbeatUtc < cutoff)
                _connectedPeers.TryRemove(kv.Key, out _);
        }
        return _connectedPeers.Values.OrderBy(p => p.Nickname).ToList();
    }

    public object GetDashboardSnapshot()
    {
        var net = DetectNetworkEndpoints();
        bool hosting=IsP2pServerRunning && !_headlessTestMode;
        string invite = hosting ? BuildMyInviteUri(prepare:false) : "";
        string qrSvg = invite.Length>0 ? QrSvgGenerator.GenerateSvg(invite) : "";

        PartyConfigState cfgSnap;
        WatchPartySessionState watchSnap;
        ActiveMultiplayerLobbyState lobbySnap;
        SavedFriendPeer? remoteHost;
        string role;
        lock (_lock)
        {
            cfgSnap = _cfg;
            role = _activeRole;
            remoteHost = _joinedRemoteHost;
            watchSnap = role == "guest" && _lastRemoteWatchState != null
                ? CloneWatchStateWithLivePosition(_lastRemoteWatchState)
                : CloneWatchStateWithLivePosition(_watch);
            lobbySnap = role == "guest" && _lastRemoteGameLobbyState is { Active: true }
                ? _lastRemoteGameLobbyState
                : _gameLobby;
        }

        var nearbyLan = _lanBeacons.Values
            .Where(b => (DateTime.UtcNow - b.SeenUtc).TotalSeconds < 40)
            .Select(b => new { nickname = b.Nick, ip = b.Ip, port = b.Port, activity = b.Activity })
            .ToList();

        var allPeers = GetActivePeersSnapshot();
        if (_cloudParty != null && _cloudParty.IsConnected)
        {
            foreach (var cp in _cloudParty.GetPeersSnapshot())
            {
                if (string.Equals(cp.Nickname, cfgSnap.DisplayNickname, StringComparison.OrdinalIgnoreCase)) continue;
                if (!allPeers.Any(x => string.Equals(x.Nickname, cp.Nickname, StringComparison.OrdinalIgnoreCase)))
                {
                    allPeers.Add(new ConnectedPartyPeer
                    {
                        PeerId = cp.PeerId,
                        Nickname = cp.Nickname,
                        IpAddress = "Cloud Relay (<50ms)",
                        CurrentActivity = string.IsNullOrWhiteSpace(cp.Activity) ? "Online via Cloud Party" : cp.Activity,
                        IsBuffering = false,
                        LastHeartbeatUtc = DateTime.UtcNow
                    });
                }
            }
        }

        string directP2pInvite = hosting ? BuildLanOrTailscaleInviteUri() : "";
        return new
        {
            ok = true,
            machinePeerId = _machinePeerId,
            nickname = cfgSnap.DisplayNickname,
            role,
            joinedRemoteHost = remoteHost,
            p2pServerEnabled = hosting,
            hostingRequested=cfgSnap.P2pServerEnabled,
            startWithUcc=cfgSnap.StartRoomWithUcc && cfgSnap.P2pServerEnabled,
            localOnly=_headlessTestMode,
            p2pServerRunning = _p2pServer != null,
            p2pPort = _actualBoundP2pPort > 0 ? _actualBoundP2pPort : cfgSnap.P2pPort,
            roomKey = cfgSnap.RoomKey,
            inviteUri = invite,
            directP2pInviteUri = directP2pInvite,
            cloudRelayConnected = _cloudParty?.IsConnected ?? false,
            qrSvg,
            hostOnlyControl = cfgSnap.HostOnlyControl,
            network = new
            {
                tailscaleIp = net.TailscaleIp,
                tailscaleInstalled = net.TailscaleInstalled,
                tailscaleConnected = net.TailscaleUp,
                lanIp = net.LanIp
            },
            lanRelay = new
            {
                enabled = cfgSnap.LanBroadcastRelayEnabled && _relayTunnelUdp != null,
                tunnelPort = _actualBoundRelayTunnelUdpPort,
                ports = cfgSnap.LanRelayGamePorts,
                txPackets = Interlocked.Read(ref _relayedTxPackets),
                rxPackets = Interlocked.Read(ref _relayedRxPackets),
                statusNote = _lastRelayNote
            },
            connectedPeers = allPeers,
            savedFriends = cfgSnap.SavedFriends,
            nearbyLanFriends = nearbyLan,
            watchParty = watchSnap,
            gameLobby = lobbySnap
        };
    }

    public object UpdateSettings(string? nickname, bool? hostOnlyControl, bool? rotateRoomKey)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(nickname))
                _cfg.DisplayNickname = nickname.Trim();
            if (hostOnlyControl.HasValue)
            {
                _cfg.HostOnlyControl = hostOnlyControl.Value;
                _watch.HostOnlyControl = hostOnlyControl.Value;
            }
            if (rotateRoomKey == true)
            {
                InvalidateHostPublication();
                _cfg.RoomKey = Guid.NewGuid().ToString("N")[..20];
            }
            SaveConfig();
        }
        return GetDashboardSnapshot();
    }

    // =========================================================================
    // 3. CONNECT TO FRIEND ROOM, PRESENCE & SHARED LIBRARY VERSION MATCHER
    // =========================================================================
    private static bool IsDifferentPrivateHomeLan(string remoteHost, string myLanIp)
    {
        if (!PcProfileManager.IsPrivateLanIpv4(remoteHost, excludeVirtualBoxHostOnly: false)) return false;
        if (!PcProfileManager.IsPrivateLanIpv4(myLanIp, excludeVirtualBoxHostOnly: false)) return true;
        var rm = Regex.Match(remoteHost, @"^(\d+\.\d+\.\d+\.)");
        var lm = Regex.Match(myLanIp, @"^(\d+\.\d+\.\d+\.)");
        return rm.Success && lm.Success && !string.Equals(rm.Groups[1].Value, lm.Groups[1].Value, StringComparison.Ordinal);
    }

    private SavedFriendPeer UpsertCloudOrBridgedFriendPeer(string hostOrMarker, int port, string roomKey, string friendNick, string inviteUri, bool setActiveRoom)
    {
        var entry = new SavedFriendPeer
        {
            Nickname = string.IsNullOrWhiteSpace(friendNick) ? "Friend" : friendNick,
            HostIp = string.IsNullOrWhiteSpace(hostOrMarker) ? "cloud-relay" : hostOrMarker,
            Port = port > 0 ? port : 47890,
            RelayUdpPort = RelayTunnelUdpPort,
            RoomKey = roomKey,
            InviteUri = inviteUri,
            LastSeenIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
        };

        lock (_lock)
        {
            var existing = _cfg.SavedFriends.FirstOrDefault(f =>
                (!string.IsNullOrEmpty(roomKey) && string.Equals(f.RoomKey, roomKey, StringComparison.OrdinalIgnoreCase)) ||
                (f.HostIp.Equals(entry.HostIp, StringComparison.OrdinalIgnoreCase) && f.Port == entry.Port && f.HostIp != "cloud-relay"));
            if (existing != null)
            {
                existing.Nickname = entry.Nickname;
                existing.HostIp = entry.HostIp;
                existing.Port = entry.Port;
                if (!string.IsNullOrEmpty(roomKey)) existing.RoomKey = roomKey;
                existing.InviteUri = inviteUri;
                existing.LastSeenIso = entry.LastSeenIso;
                entry = existing;
            }
            else
            {
                _cfg.SavedFriends.Insert(0, entry);
            }

            if (setActiveRoom)
            {
                _activeRole = "guest";
                _joinedRemoteHost = entry;
            }
            SaveConfig();
        }
        return entry;
    }

    private async Task TryHydrateWatchPartyFromCloudAsync()
    {
        if (_cloudParty == null) return;
        try
        {
            string? slotJson = await _cloudParty.PullEncryptedRoomJsonSlotAsync("watch_host");
            if (!string.IsNullOrEmpty(slotJson))
            {
                var parsed = JsonSerializer.Deserialize<WatchPartySessionState>(slotJson, JsonOpts);
                if (parsed != null)
                {
                    lock (_lock) _lastRemoteWatchState = parsed;
                    return;
                }
            }
        }
        catch { }

        var wsWatch = _cloudParty.GetLatestWatchStateSnapshot();
        if (wsWatch is { Active: true } && !string.IsNullOrWhiteSpace(wsWatch.Title))
        {
            lock (_lock)
            {
                _lastRemoteWatchState ??= new WatchPartySessionState();
                _lastRemoteWatchState.Active = true;
                _lastRemoteWatchState.Title = wsWatch.Title;
                _lastRemoteWatchState.Domain = wsWatch.Domain;
                _lastRemoteWatchState.IsPlaying = wsWatch.IsPlaying;
                _lastRemoteWatchState.BasePositionSec = Math.Max(0, wsWatch.PositionSec);
                _lastRemoteWatchState.StateUpdatedUnixMs = wsWatch.ServerTimeMs > 0 ? wsWatch.ServerTimeMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _lastRemoteWatchState.Revision = wsWatch.Revision;
            }
        }
    }

    public async Task<object> JoinOrSaveFriendRoomAsync(string inviteOrHost, string? nicknameOverride = null, bool setActiveRoom = true)
    {
        string trimmedInvite = ExtractCleanInviteToken(inviteOrHost);
        // 1. Native support for Zero-Tailscale Cloud Relay invites (ucc-cloud://...) pasted right into the main Join box!
        if (trimmedInvite.StartsWith("ucc-cloud://", StringComparison.OrdinalIgnoreCase) && _cloudParty != null)
        {
            string myNick;
            lock (_lock) myNick = _cfg.DisplayNickname;
            await _cloudParty.JoinCloudRoomByCodeAsync(trimmedInvite, myNick);
            bool okCloud = _cloudParty.IsConnected;
            var qNick = Regex.Match(trimmedInvite, @"(?:[?&])nick=([^&]+)", RegexOptions.IgnoreCase);
            var qTok = Regex.Match(trimmedInvite, @"(?:[?&])token=([^&]+)", RegexOptions.IgnoreCase);
            string friendNick = !string.IsNullOrWhiteSpace(nicknameOverride)
                ? nicknameOverride.Trim()
                : (qNick.Success ? Uri.UnescapeDataString(qNick.Groups[1].Value) : "Cloud Friend");
            string cloudTok = qTok.Success ? Uri.UnescapeDataString(qTok.Groups[1].Value) : "";
            SavedFriendPeer? cloudFriend = null;
            if (okCloud)
            {
                cloudFriend = UpsertCloudOrBridgedFriendPeer("cloud-relay", 443, cloudTok, friendNick, trimmedInvite, setActiveRoom);
                PushMyLibraryDigestToCloudInBackground("lib_guest");
                await TryHydrateWatchPartyFromCloudAsync();
            }
            return new
            {
                ok = okCloud,
                friend = cloudFriend,
                bridgedViaCloudRelay = true,
                dashboard = GetDashboardSnapshot(),
                message = okCloud
                    ? $"Connected to {friendNick}'s Party Room over Internet via Zero-Tailscale Cloud Relay (<50 ms WebSocket)!"
                    : "Could not reach Cloud Party Relay — check internet connection or switch to Tailscale/LAN."
            };
        }

        if (!TryParseInviteUri(trimmedInvite, out string host, out int port, out string key, out string parsedNick))
            return new { ok = false, message = "Paste a valid ucc-cloud:// or ucc-party:// invite link from your friend." };

        var myNet = DetectNetworkEndpoints();
        bool crossHomePrivateLan = IsDifferentPrivateHomeLan(host, myNet.LanIp);

        string baseUrl = $"http://{host}:{port}";
        if (!crossHomePrivateLan)
        {
            try
            {
                var payload = new
                {
                    peerId = _machinePeerId,
                    nickname = _cfg.DisplayNickname,
                    port = _actualBoundP2pPort > 0 ? _actualBoundP2pPort : _cfg.P2pPort,
                    relayUdpPort = _actualBoundRelayTunnelUdpPort,
                    activity = GetCurrentLocalActivityLabel(),
                    isBuffering = false,
                    positionSec = _lastLocalMpvPos
                };
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2600));
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/party/handshake")
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload, JsonOpts), Encoding.UTF8, "application/json")
                };
                req.Headers.Add("X-Party-Key", key);

                using var resp = await PeerHttp.SendAsync(req, cts.Token);
                string raw = await resp.Content.ReadAsStringAsync(cts.Token);
                if (!resp.IsSuccessStatusCode)
                    return new { ok = false, message = $"Friend's room rejected connection (HTTP {(int)resp.StatusCode}): {raw}" };

                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                string remoteNick = !string.IsNullOrWhiteSpace(nicknameOverride)
                    ? nicknameOverride.Trim()
                    : (root.TryGetProperty("hostNickname", out var hn) ? (hn.GetString() ?? parsedNick) : parsedNick);

                int remoteRelayUdp = root.TryGetProperty("relayUdpPort", out var rru) && rru.ValueKind == JsonValueKind.Number
                    ? rru.GetInt32()
                    : RelayTunnelUdpPort;

                var entry = new SavedFriendPeer
                {
                    Nickname = remoteNick,
                    HostIp = host,
                    Port = port,
                    RelayUdpPort = remoteRelayUdp > 0 ? remoteRelayUdp : RelayTunnelUdpPort,
                    RoomKey = key,
                    InviteUri = $"ucc-party://{host}:{port}/{key}?nick={Uri.EscapeDataString(remoteNick)}",
                    LastSeenIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
                };

                lock (_lock)
                {
                    var existing = _cfg.SavedFriends.FirstOrDefault(f => f.HostIp.Equals(host, StringComparison.OrdinalIgnoreCase) && f.Port == port);
                    if (existing != null)
                    {
                        existing.Nickname = entry.Nickname;
                        existing.RelayUdpPort = entry.RelayUdpPort;
                        existing.RoomKey = key;
                        existing.InviteUri = entry.InviteUri;
                        existing.LastSeenIso = entry.LastSeenIso;
                        entry = existing;
                    }
                    else
                    {
                        _cfg.SavedFriends.Insert(0, entry);
                    }

                    if (setActiveRoom)
                    {
                        _activeRole = "guest";
                        _joinedRemoteHost = entry;
                        if (root.TryGetProperty("watchParty", out var wpEl) && wpEl.ValueKind == JsonValueKind.Object)
                            _lastRemoteWatchState = JsonSerializer.Deserialize<WatchPartySessionState>(wpEl.GetRawText(), JsonOpts);
                        if (root.TryGetProperty("gameLobby", out var glEl) && glEl.ValueKind == JsonValueKind.Object)
                            _lastRemoteGameLobbyState = JsonSerializer.Deserialize<ActiveMultiplayerLobbyState>(glEl.GetRawText(), JsonOpts);
                    }
                    SaveConfig();
                }

                _runner.Log("Friends P2P", $"Connected to friend '{remoteNick}' ({host}:{port})!");
                return new
                {
                    ok = true,
                    friend = entry,
                    dashboard = GetDashboardSnapshot(),
                    message = $"Connected to {remoteNick}'s Party Room ({host}:{port})!"
                };
            }
            catch (Exception ex)
            {
                // Fall through to automatic Zero-Tailscale Cloud Relay bridge below!
                _runner.Log("Friends P2P", $"Direct P2P {host}:{port} unreachable ({ex.Message}) — bridging via Zero-Tailscale Cloud Party Relay...");
            }
        }

        // 2. Automatic Zero-Tailscale Cloud Party Relay Bridge when direct P2P :47890 is blocked by Firewall/CGNAT or private LAN!
        if (_cloudParty != null && _cloudParty.ShouldBroadcastWatchParty() && key.Length >= 8)
        {
            string myNick;
            lock (_lock) myNick = _cfg.DisplayNickname;
            var cloudRes = await _cloudParty.JoinDeterministicRoomFromP2pKeyAsync(key, myNick);
            if (cloudRes.Ok)
            {
                string targetNick = !string.IsNullOrWhiteSpace(nicknameOverride) ? nicknameOverride.Trim() : parsedNick;
                var bridgedFriend = UpsertCloudOrBridgedFriendPeer(host, port, key, targetNick, trimmedInvite, setActiveRoom);
                PushMyLibraryDigestToCloudInBackground("lib_guest");
                await TryHydrateWatchPartyFromCloudAsync();
                return new
                {
                    ok = true,
                    friend = bridgedFriend,
                    bridgedViaCloudRelay = true,
                    cloudRoomId = cloudRes.RoomId,
                    dashboard = GetDashboardSnapshot(),
                    message = $"Direct port {host}:{port} was blocked — automatically bridged into {targetNick}'s room ({cloudRes.RoomId}) via Zero-Tailscale Cloud Relay (<50 ms)!"
                };
            }
        }

        return new
        {
            ok = false,
            message = $"Could not reach {host}:{port} directly (private home LAN IP works only on the same Wi-Fi unless Tailscale or Zero-Tailscale Cloud Relay is enabled)."
        };
    }

    public object LeaveRemoteRoom()
    {
        SharingStopped?.Invoke();
        lock (_lock)
        {
            _activeRole = "host";
            _joinedRemoteHost = null;
            _guestTranscodeActive = false;
            _guestStreamStartOffsetSec = 0;
            _lastRemoteWatchState = null;
            _lastRemoteGameLobbyState = null;
        }
        return GetDashboardSnapshot();
    }

    public object RemoveSavedFriend(string id)
    {
        lock (_lock)
        {
            _cfg.SavedFriends.RemoveAll(f => f.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
            if (_joinedRemoteHost?.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase) == true)
            {
                _joinedRemoteHost = null;
                _activeRole = "host";
            }
            SaveConfig();
        }
        return GetDashboardSnapshot();
    }

    public List<CompactPeerGameDigest> BuildLocalLibraryDigest(bool forceRefresh = false)
    {
        if (!forceRefresh && _cachedLibraryDigest != null && (DateTime.UtcNow - _cachedLibraryDigestUtc).TotalSeconds < 180)
            return _cachedLibraryDigest;

        lock (_digestBuildLock)
        {
            if (!forceRefresh && _cachedLibraryDigest != null && (DateTime.UtcNow - _cachedLibraryDigestUtc).TotalSeconds < 180)
                return _cachedLibraryDigest;

            var rawGames = _tasteSpace?.GetEnrichedGames(false) ?? new List<JsonObject>();
            var arr = new CompactPeerGameDigest?[rawGames.Count];
            var verRegex = new Regex(@"(?:^|[.\s_\-(])v?(\d+\.\d+(?:\.\d+){0,2}[a-z]?)(?:$|[.\s_\-)])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

            int digestDop = UniversalPlatformResolver.GetOptimalIoParallelism(ProcessRunner.GameToolsDir);
            System.Threading.Tasks.Parallel.For(0, rawGames.Count, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = digestDop }, i =>
            {
                var g = rawGames[i];
                if (g["isHidden"]?.GetValue<bool>() ?? false) return;
                string id = g["id"]?.GetValue<string>() ?? "";
                string name = g["name"]?.GetValue<string>() ?? "";
                string norm = NormalizeGameKey(name);
                if (norm.Length < 2) return;

                bool inst = g["isInstalled"]?.GetValue<bool>() ?? false;
                string exe = (g["exe"]?.GetValue<string>() ?? "").Trim().Trim('"');
                string dir = (g["dir"]?.GetValue<string>() ?? g["installDir"]?.GetValue<string>() ?? "").Trim().Trim('"');
                if (string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(exe))
                    dir = Path.GetDirectoryName(exe) ?? "";
                string hash12 = inst && !string.IsNullOrEmpty(exe) && File.Exists(exe) ? ComputeFastExeHashShort(exe) : "";

                string ver = "";
                if (inst && !string.IsNullOrEmpty(dir))
                {
                    var m = verRegex.Match(Path.GetFileName(dir.TrimEnd('\\', '/')));
                    if (m.Success) ver = m.Groups[1].Value;
                }

                arr[i] = new CompactPeerGameDigest
                {
                    NormKey = norm,
                    Id = id,
                    Name = name,
                    Source = g["source"]?.GetValue<string>() ?? "PC",
                    SteamAppId = g["steamAppId"]?.GetValue<string>() ?? "",
                    IsInstalled = inst,
                    IsCoop = g["isCoop"]?.GetValue<bool>() ?? false,
                    InstalledVersion = ver,
                    ExeHashShort = hash12
                };
            });

            var list = arr.Where(x => x != null).Select(x => x!).ToList();
            _cachedLibraryDigest = list;
            _cachedLibraryDigestUtc = DateTime.UtcNow;
            return list;
        }
    }

    public async Task<object> CompareSharedLibraryWithFriendAsync(string? friendId = null)
    {
        SavedFriendPeer? target;
        lock (_lock)
        {
            target = !string.IsNullOrWhiteSpace(friendId)
                ? _cfg.SavedFriends.FirstOrDefault(f => f.Id.Equals(friendId, StringComparison.OrdinalIgnoreCase))
                : (_joinedRemoteHost ?? _cfg.SavedFriends.FirstOrDefault());
        }
        if (target == null)
            return new { ok = false, message = "Connect to a friend's room first to compare shared Co-Op & Multiplayer libraries." };

        try
        {
            List<CompactPeerGameDigest>? friendGames = null;
            bool isCloudOnly = string.Equals(target.HostIp, "cloud-relay", StringComparison.OrdinalIgnoreCase);

            if (!isCloudOnly)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2400));
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"http://{target.HostIp}:{target.Port}/party/library");
                    req.Headers.Add("X-Party-Key", target.RoomKey);
                    using var resp = await PeerLibraryHttp.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                        friendGames = doc.RootElement.TryGetProperty("games", out var ga)
                            ? (JsonSerializer.Deserialize<List<CompactPeerGameDigest>>(ga.GetRawText(), JsonOpts) ?? new())
                            : new();
                    }
                }
                catch { }
            }

            if (friendGames == null && _cloudParty != null)
            {
                string roleNow;
                lock (_lock) roleNow = _activeRole;
                string primarySlot = roleNow == "guest" ? "lib_host" : "lib_guest";
                string fallbackSlot = roleNow == "guest" ? "lib_guest" : "lib_host";
                PushMyLibraryDigestToCloudInBackground(roleNow == "guest" ? "lib_guest" : "lib_host");

                string? rawSlot = await _cloudParty.PullEncryptedRoomJsonSlotAsync(primarySlot)
                               ?? await _cloudParty.PullEncryptedRoomJsonSlotAsync(fallbackSlot);
                if (!string.IsNullOrEmpty(rawSlot))
                {
                    using var doc = JsonDocument.Parse(rawSlot);
                    friendGames = doc.RootElement.TryGetProperty("games", out var ga)
                        ? (JsonSerializer.Deserialize<List<CompactPeerGameDigest>>(ga.GetRawText(), JsonOpts) ?? new())
                        : new();
                }
            }

            if (friendGames == null)
            {
                return new
                {
                    ok = true,
                    waitingForFriend = true,
                    friendNickname = target.Nickname,
                    friendIp = target.HostIp,
                    bothInstalledCount = 0,
                    bothOwnedCount = 0,
                    couchStreamCount = 0,
                    bothInstalled = new List<object>(),
                    bothOwned = new List<object>(),
                    couchStreamable = new List<object>(),
                    message = $"Connected to {target.Nickname}'s room via Cloud Relay — waiting for {target.Nickname}'s PC to publish its game digest (or click Allow Firewall on Host for direct P2P)."
                };
            }

            var myGames = BuildLocalLibraryDigest();
            var friendByNorm = friendGames
                .GroupBy(x => x.NormKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.IsInstalled).First(), StringComparer.OrdinalIgnoreCase);

            var bothInstalled = new List<object>();
            var bothOwned = new List<object>();
            var couchStreamOnly = new List<object>();

            foreach (var mg in myGames.GroupBy(x => x.NormKey, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(x => x.IsInstalled).First()))
            {
                if (friendByNorm.TryGetValue(mg.NormKey, out var fg))
                {
                    if (mg.IsInstalled && fg.IsInstalled)
                    {
                        bool verKnown = !string.IsNullOrEmpty(mg.InstalledVersion) && !string.IsNullOrEmpty(fg.InstalledVersion);
                        bool verMatch = !verKnown || mg.InstalledVersion.Equals(fg.InstalledVersion, StringComparison.OrdinalIgnoreCase);
                        bool hashKnown = !string.IsNullOrEmpty(mg.ExeHashShort) && !string.IsNullOrEmpty(fg.ExeHashShort);
                        bool hashMatch = !hashKnown || mg.ExeHashShort.Equals(fg.ExeHashShort, StringComparison.OrdinalIgnoreCase);
                        bool parityOk = verMatch && (verKnown || hashMatch);

                        bothInstalled.Add(new
                        {
                            id = mg.Id,
                            name = mg.Name,
                            isCoop = mg.IsCoop || fg.IsCoop,
                            mySource = mg.Source,
                            friendSource = fg.Source,
                            steamAppId = !string.IsNullOrEmpty(mg.SteamAppId) ? mg.SteamAppId : fg.SteamAppId,
                            myVersion = string.IsNullOrEmpty(mg.InstalledVersion) ? (string.IsNullOrEmpty(mg.ExeHashShort) ? "Installed" : $"PE:{mg.ExeHashShort[..6]}") : mg.InstalledVersion,
                            friendVersion = string.IsNullOrEmpty(fg.InstalledVersion) ? (string.IsNullOrEmpty(fg.ExeHashShort) ? "Installed" : $"PE:{fg.ExeHashShort[..6]}") : fg.InstalledVersion,
                            parityOk,
                            parityLabel = parityOk ? "Ready — Version Parity OK" : "Version Mismatch — Check Game Updates First!"
                        });
                    }
                    else
                    {
                        bothOwned.Add(new
                        {
                            id = mg.Id,
                            name = mg.Name,
                            isCoop = mg.IsCoop || fg.IsCoop,
                            myInstalled = mg.IsInstalled,
                            friendInstalled = fg.IsInstalled,
                            mySource = mg.Source,
                            friendSource = fg.Source
                        });
                    }
                }
                else if (mg.IsInstalled && mg.IsCoop)
                {
                    couchStreamOnly.Add(new
                    {
                        id = mg.Id,
                        name = mg.Name,
                        source = mg.Source,
                        steamAppId = mg.SteamAppId,
                        mode = "1-Copy Couch-Over-Internet (Sunshine 120 FPS / Remote Play Together)"
                    });
                }
            }

            return new
            {
                ok = true,
                friendNickname = target.Nickname,
                friendIp = target.HostIp,
                bothInstalledCount = bothInstalled.Count,
                bothOwnedCount = bothOwned.Count,
                couchStreamCount = couchStreamOnly.Count,
                bothInstalled = bothInstalled.OrderByDescending(x => ((dynamic)x).isCoop).ThenBy(x => ((dynamic)x).name).ToList(),
                bothOwned = bothOwned.OrderByDescending(x => ((dynamic)x).isCoop).Take(80).ToList(),
                couchStreamable = couchStreamOnly.Take(60).ToList()
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Library comparison failed: {ex.Message}" };
        }
    }

    private string ComputeFastExeHashShort(string exePath)
    {
        try
        {
            var fi = new FileInfo(exePath);
            long ticks = fi.LastWriteTimeUtc.Ticks ^ fi.Length;
            if (_exeHashCache.TryGetValue(exePath, out var hit) && hit.Ticks == ticks)
                return hit.Hash12;

            // Hash first 64 KB PE header (DOS + COFF TimeDateStamp/CheckSum/Section Table + EntryPoint) + 8-byte exact length (<0.2 ms per exe!)
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int toRead = (int)Math.Min(65536, fs.Length);
            byte[] buf = new byte[toRead + 8];
            int n = fs.Read(buf, 0, toRead);
            BitConverter.TryWriteBytes(buf.AsSpan(n, 8), fs.Length);
            string h = Convert.ToHexString(SHA256.HashData(buf.AsSpan(0, n + 8)))[..12].ToLowerInvariant();
            _exeHashCache[exePath] = (ticks, h);
            return h;
        }
        catch { return ""; }
    }

    private static string NormalizeGameKey(string title) =>
        Regex.Replace((title ?? "").ToLowerInvariant(), @"[^a-z0-9]+", "");

    // =========================================================================
    private static string SelectPartyGpuH264Args()
    {
        try
        {
            var top = NativeGpuTelemetryReader.EnumerateAllAdapters().OrderByDescending(a => a.DedicatedVramBytes).FirstOrDefault();
            string nm = top.Name ?? "";
            if (Regex.IsMatch(nm, @"(?i)(NVIDIA|GeForce|RTX|GTX)"))
                return "-vf \"scale='min(1920,iw)':-2\" -c:v h264_nvenc -preset p3 -b:v 8500k -maxrate 11000k -bufsize 16000k -pix_fmt yuv420p";
            if (Regex.IsMatch(nm, @"(?i)(Radeon|AMD|\bRX\s*\d)"))
                return "-vf \"scale='min(1920,iw)':-2\" -c:v h264_amf -usage transcoding -quality balanced -b:v 8500k -pix_fmt yuv420p";
            if (Regex.IsMatch(nm, @"(?i)(Arc|Iris|UHD|Intel)"))
                return "-vf \"scale='min(1920,iw)':-2\" -c:v h264_qsv -preset veryfast -b:v 8500k -pix_fmt nv12";
        }
        catch { }
        return "-vf \"scale='min(1920,iw)':-2\" -c:v libx264 -preset ultrafast -crf 22 -pix_fmt yuv420p";
    }

    public object GetSeriesEpisodesForWatchParty(string seriesId)
    {
        if (_tvSeries == null || string.IsNullOrWhiteSpace(seriesId))
            return new { ok = false, message = "Series ID is required.", episodes = Array.Empty<object>() };

        var s = _tvSeries.GetRawSeriesSnapshot().FirstOrDefault(x => x.Id.Equals(seriesId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (s == null || string.IsNullOrWhiteSpace(s.LocalFolder) || !Directory.Exists(s.LocalFolder))
            return new { ok = true, seriesId, seriesTitle = s?.Title ?? "", lastWatchedEp = s?.LastWatchedEp ?? "", recommendedFilePath = "", episodes = Array.Empty<object>() };

        var files = Directory.EnumerateFiles(s.LocalFolder, "*.*", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(Path.GetExtension(f), @"(?i)^\.(mkv|mp4|avi|webm|m4v)$"))
            .Select(f =>
            {
                string stem = Path.GetFileNameWithoutExtension(f);
                var m = Regex.Match(stem, @"(?i)\bS(\d{1,2})E(\d{1,3})\b");
                int sn = m.Success ? int.Parse(m.Groups[1].Value) : 99;
                int ep = m.Success ? int.Parse(m.Groups[2].Value) : 999;
                string code = m.Success ? $"S{sn:D2}E{ep:D2}" : "";
                double mb = Math.Round(new FileInfo(f).Length / (1024.0 * 1024.0), 1);
                return new { filePath = f, fileName = Path.GetFileName(f), stem, season = sn, episode = ep, episodeCode = code, sizeMb = mb };
            })
            .OrderBy(x => x.season)
            .ThenBy(x => x.episode)
            .ThenBy(x => x.fileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string recPath = files.FirstOrDefault()?.filePath ?? "";
        if (!string.IsNullOrWhiteSpace(s.LastWatchedEp))
        {
            int lwIdx = files.FindIndex(x =>
                (!string.IsNullOrEmpty(x.episodeCode) && x.episodeCode.Equals(s.LastWatchedEp, StringComparison.OrdinalIgnoreCase))
                || x.stem.Contains(s.LastWatchedEp, StringComparison.OrdinalIgnoreCase));
            if (lwIdx >= 0)
            {
                // Pre-select next episode after LastWatchedEp if available, otherwise LastWatchedEp itself
                recPath = lwIdx + 1 < files.Count ? files[lwIdx + 1].filePath : files[lwIdx].filePath;
            }
        }

        var dto = files.Select(x => new
        {
            x.filePath,
            x.fileName,
            x.season,
            x.episode,
            x.episodeCode,
            x.sizeMb,
            label = !string.IsNullOrEmpty(x.episodeCode) ? $"{x.episodeCode} — {x.fileName} ({x.sizeMb} MB)" : $"{x.fileName} ({x.sizeMb} MB)",
            isLastWatched = !string.IsNullOrWhiteSpace(s.LastWatchedEp) && x.episodeCode.Equals(s.LastWatchedEp, StringComparison.OrdinalIgnoreCase),
            isRecommended = x.filePath.Equals(recPath, StringComparison.OrdinalIgnoreCase)
        }).ToList();

        return new
        {
            ok = true,
            seriesId = s.Id,
            seriesTitle = s.Title,
            lastWatchedEp = s.LastWatchedEp ?? "",
            recommendedFilePath = recPath,
            episodes = dto
        };
    }

    private static (int Season, int Episode, string Path) ParseEpisodeSortKey(string filePath)
    {
        string fn = Path.GetFileNameWithoutExtension(filePath);
        var m = Regex.Match(fn, @"(?i)S(\d{1,2})\s*[.\-_ ]?E(\d{1,3})");
        if (m.Success)
            return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), filePath);
        var m2 = Regex.Match(fn, @"(?i)\b(\d{1,2})x(\d{1,3})\b");
        if (m2.Success)
            return (int.Parse(m2.Groups[1].Value), int.Parse(m2.Groups[2].Value), filePath);
        return (999, 999, filePath);
    }

    public async Task<object> AdvanceWatchPartyToNextEpisodeAsync()
    {
        string seriesId, curFile;
        lock (_lock)
        {
            if (!_watch.Active || !_activeRole.Equals("host", StringComparison.OrdinalIgnoreCase))
                return new { ok = false, message = "Only the active Watch Party host can advance episodes." };
            seriesId = _watch.ItemId;
            curFile = _watch.HostedFilePath;
        }

        string? dir = !string.IsNullOrWhiteSpace(curFile) ? Path.GetDirectoryName(curFile) : null;
        if (!string.IsNullOrWhiteSpace(seriesId) && _tvSeries != null)
        {
            var s = _tvSeries.GetRawSeriesSnapshot().FirstOrDefault(x => x.Id.Equals(seriesId, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(s?.LocalFolder) && Directory.Exists(s.LocalFolder))
                dir = s.LocalFolder;
        }
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return new { ok = false, message = "Could not locate series folder for next episode." };

        var allEps = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(Path.GetExtension(f), @"(?i)^\.(mkv|mp4|avi|webm|m4v)$"))
            .OrderBy(ParseEpisodeSortKey)
            .ToList();
        int curIdx = allEps.FindIndex(f => f.Equals(curFile, StringComparison.OrdinalIgnoreCase));
        if (curIdx < 0 || curIdx + 1 >= allEps.Count)
            return new { ok = false, message = "Already on the final available local episode!" };

        string nextEpPath = allEps[curIdx + 1];
        await SendMpvIpcCommandAsync(new object[] { "quit" });
        await Task.Delay(250);
        return await StartWatchPartyHostAsync("tv", seriesId, nextEpPath, autoLaunchLocalMpv: true);
    }

    // 4. WATCH MOVIES & TV SERIES TOGETHER (HOST-STREAM + DUAL-LOCAL MPV IPC)
    // =========================================================================
    public Task<object> StartWatchPartyHostAsync(string domain, string? itemId, string? explicitFilePath, bool autoLaunchLocalMpv = true, int audioTrackId = 0, int subTrackId = 0) =>
        StartWatchPartyHostCoreAsync(domain,itemId,explicitFilePath,autoLaunchLocalMpv,audioTrackId,subTrackId,null,CancellationToken.None);

    internal sealed class WatchStart : IDisposable
    {
        internal string SessionId = "";
        internal Process? Player;
        public void Dispose() => Player?.Dispose();
    }

    internal Task<object> StartStreamWatchAsync(string path,WatchStart attempt,CancellationToken token) =>
        StartWatchPartyHostCoreAsync("custom","",path,true,0,0,attempt,token);

    internal void CancelStreamWatch(WatchStart attempt)
    {
        // Never send quit over the shared party pipe. A newer watch may already own it.
        if (attempt.Player is {} player)
        {
            try
            {
                Interlocked.CompareExchange(ref _lastWatchPartyMpvPid,0,player.Id);
                if (!player.HasExited) player.Kill();
            }
            catch(Exception ex) { _runner.Log("Watch Party","Could not close the cancelled preview",ex.Message); }
        }
        lock (_lock)
        {
            if (attempt.SessionId.Length==0 || _watch.SessionId!=attempt.SessionId) return;
            _watch = new WatchPartySessionState {Active=false};
            BroadcastCloudWatchSync(_watch,0,0);
        }
    }

    private async Task<object> StartWatchPartyHostCoreAsync(string domain, string? itemId, string? explicitFilePath, bool autoLaunchLocalMpv, int audioTrackId, int subTrackId, WatchStart? attempt,CancellationToken token)
    {
        if(!IsP2pServerRunning || _headlessTestMode)
            return new {ok=false,message="Enable Room Server in Friends & Party before hosting. Sharing stays off until you choose it."};
        string resolvedPath = (explicitFilePath ?? "").Trim().Trim('"');
        string title = "";
        string epCode = "";

        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
        {
            if (domain.Equals("film", StringComparison.OrdinalIgnoreCase) && _cinema != null && !string.IsNullOrWhiteSpace(itemId))
            {
                var f = _cinema.GetFilms(false, false, true).FirstOrDefault(x => x.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase));
                if (f != null) { resolvedPath = f.FilePath; title = f.Title; }
            }
            else if (domain.Equals("tv", StringComparison.OrdinalIgnoreCase) && _tvSeries != null && !string.IsNullOrWhiteSpace(itemId))
            {
                var s = _tvSeries.GetRawSeriesSnapshot().FirstOrDefault(x => x.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase));
                if (s != null)
                {
                    title = s.Title;
                    if (!string.IsNullOrWhiteSpace(s.LocalFolder) && Directory.Exists(s.LocalFolder))
                    {
                        var allEps = Directory.EnumerateFiles(s.LocalFolder, "*.*", SearchOption.AllDirectories)
                            .Where(f => Regex.IsMatch(Path.GetExtension(f), @"(?i)^\.(mkv|mp4|avi|webm|m4v)$"))
                            .OrderBy(ParseEpisodeSortKey)
                            .ToList();
                        string? nextFile = null;
                        if (!string.IsNullOrWhiteSpace(s.LastWatchedEp))
                        {
                            int lastIdx = allEps.FindIndex(f => Path.GetFileNameWithoutExtension(f).Contains(s.LastWatchedEp, StringComparison.OrdinalIgnoreCase));
                            if (lastIdx >= 0 && lastIdx + 1 < allEps.Count)
                                nextFile = allEps[lastIdx + 1];
                            else if (lastIdx >= 0)
                                nextFile = allEps[lastIdx];
                        }
                        nextFile ??= allEps.FirstOrDefault();
                        if (!string.IsNullOrEmpty(nextFile)) resolvedPath = nextFile;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
            return new { ok = false, message = "Could not locate local video file on disk to host Watch Party." };

        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(resolvedPath);
        var epM = Regex.Match(Path.GetFileNameWithoutExtension(resolvedPath), @"(?i)\b(S\d{1,2}E\d{1,3})\b");
        if (epM.Success) epCode = epM.Groups[1].Value.ToUpperInvariant();

        token.ThrowIfCancellationRequested();
        var (durSec, audTracks, subTracks) = await ProbeMediaTracksAsync(resolvedPath,token);
        token.ThrowIfCancellationRequested();
        if (!IsP2pServerRunning || !GetP2pServerEnabled())
            return new {ok=false,message="Room Server has stopped."};

        WatchPartySessionState session;
        lock (_lock)
        {
            token.ThrowIfCancellationRequested();
            _activeRole = "host";
            _joinedRemoteHost = null;
            _guestTranscodeActive = false;
            _guestStreamStartOffsetSec = 0;
            _watch = new WatchPartySessionState
            {
                Active = true,
                SessionId = "wp_" + Guid.NewGuid().ToString("N")[..10],
                Domain = domain,
                ItemId = itemId ?? "",
                Title = title,
                EpisodeCode = epCode,
                HostedFilePath = resolvedPath,
                FileSizeBytes = new FileInfo(resolvedPath).Length,
                DurationSec = durSec,
                IsPlaying = true,
                BasePositionSec = 0,
                StateUpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Revision = 1,
                HostOnlyControl = _cfg.HostOnlyControl,
                AudioTracks = audTracks,
                SubtitleTracks = subTracks
            };
            if(attempt!=null) attempt.SessionId=_watch.SessionId;
            session = CloneWatchStateWithLivePosition(_watch);
        }

        bool launchedMpv = false;
        if (autoLaunchLocalMpv)
        {
            token.ThrowIfCancellationRequested();
            launchedMpv = LaunchWatchPartyMpv(resolvedPath, null, audioTrackId, subTrackId, 0,attempt);
            token.ThrowIfCancellationRequested();
            if(!launchedMpv)
            {
                lock(_lock)if (_watch.SessionId==session.SessionId)_watch=new WatchPartySessionState();
                return new {ok=false,launchedMpv=false,message="mpv did not launch. Check Companion Tools."};
            }
        }

        token.ThrowIfCancellationRequested();
        string inviteUri=BuildMyInviteUri(prepare:true);
        token.ThrowIfCancellationRequested();
        BroadcastCloudWatchSync(session, audioTrackId, subTrackId);

        _runner.Log("Watch Party", $"Hosting Watch Party: '{title}' ({audTracks.Count} audio, {subTracks.Count} subtitle tracks) — Invite ready!");
        return new
        {
            ok = true,
            launchedMpv,
            inviteUri,
            watchParty = session,
            message = $"Watch Party live for '{title}'! Share your ucc-party:// code — friends can stream directly (0 download) or sync their local 4K HDR copy."
        };
    }

    public async Task<object> JoinFriendWatchPartyPlaybackAsync(string mode = "stream", string? localFilePath = null, bool transcode = false, int audioTrackId = 0, int subTrackId = 0)
    {
        SavedFriendPeer? host;
        lock (_lock) host = _joinedRemoteHost ?? _cfg.SavedFriends.FirstOrDefault();
        if (host == null)
            return new { ok = false, message = "Join a friend's Party Room first using their ucc-party:// invite link." };

        // Pull latest authoritative Watch Party state from host (Direct P2P -> Cloud Relay E2E Fallback!)
        bool directP2pReachable = false;
        if (!string.Equals(host.HostIp, "cloud-relay", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2400));
                using var req = new HttpRequestMessage(HttpMethod.Get, $"http://{host.HostIp}:{host.Port}/party/state");
                req.Headers.Add("X-Party-Key", host.RoomKey);
                using var resp = await PeerHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    directP2pReachable = true;
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                    if (doc.RootElement.TryGetProperty("watchParty", out var wpEl))
                    {
                        lock (_lock)
                        {
                            _activeRole = "guest";
                            _joinedRemoteHost = host;
                            _lastRemoteWatchState = JsonSerializer.Deserialize<WatchPartySessionState>(wpEl.GetRawText(), JsonOpts);
                        }
                    }
                }
            }
            catch { }
        }

        if (!directP2pReachable)
        {
            await TryHydrateWatchPartyFromCloudAsync();
        }

        WatchPartySessionState? wp;
        lock (_lock) wp = _lastRemoteWatchState;
        if (wp == null || !wp.Active)
            return new { ok = false, message = $"{host.Nickname} does not have an active Watch Party open right now — ask them to click 'Start Watch Party (mpv)' first!" };

        double startPos = ComputeLivePosition(wp);
        bool useLocalMode = mode.Equals("local", StringComparison.OrdinalIgnoreCase);
        if (!useLocalMode && !directP2pReachable)
        {
            string autoMatched = !string.IsNullOrWhiteSpace(localFilePath) && File.Exists(localFilePath.Trim('"'))
                ? localFilePath.Trim('"')
                : (FindMatchingLocalVideoByTitle(wp.Title, wp.EpisodeCode) ?? "");
            if (!string.IsNullOrEmpty(autoMatched))
            {
                useLocalMode = true;
                localFilePath = autoMatched;
            }
            else
            {
                return new
                {
                    ok = false,
                    needsFirewallOrLocalCopy = true,
                    watchParty = wp,
                    message = $"Synced to '{wp.Title}' via Cloud Relay, but direct video stream port {host.HostIp}:{host.Port} is blocked by Firewall/NAT — click 'Allow Firewall' on {host.Nickname}'s PC for zero-download Tailscale streaming, or pick a local copy / use WebRTC Screen Stream!"
                };
            }
        }

        if (useLocalMode)
        {
            string resolvedLocal = (localFilePath ?? "").Trim().Trim('"');
            if (string.IsNullOrEmpty(resolvedLocal) || !File.Exists(resolvedLocal))
            {
                // Auto-match by film/episode title in local library!
                resolvedLocal = FindMatchingLocalVideoByTitle(wp.Title, wp.EpisodeCode) ?? "";
            }
            if (string.IsNullOrEmpty(resolvedLocal) || !File.Exists(resolvedLocal))
                return new { ok = false, message = $"No matching local copy of '{wp.Title}' found — switch to 'Zero-Download Host Stream' mode!" };

            bool okLocal = LaunchWatchPartyMpv(resolvedLocal, null, audioTrackId, subTrackId, startPos);
            lock (_lock)
            {
                _guestLocalMode = true;
                _guestTranscodeActive = false;
                _guestStreamStartOffsetSec = 0;
                _guestSessionId = wp.SessionId;
                _guestAudioTrackId = audioTrackId;
                _guestSubTrackId = subTrackId;
            }
            return new
            {
                ok = okLocal,
                mode = "local",
                filePath = resolvedLocal,
                watchParty = wp,
                message = okLocal
                    ? $"Launched Dual-Local 4K HDR mpv synced to {host.Nickname} at {FormatSec(startPos)}!"
                    : "mpv player not found — install mpv in Companion Setup Hub."
            };
        }

        // Mode A: Zero-Download Host Stream over Tailscale / LAN HTTP Range!
        string streamUrl = $"http://{host.HostIp}:{host.Port}/party/stream?key={Uri.EscapeDataString(host.RoomKey)}&transcode={(transcode ? "1" : "0")}&audioIdx={audioTrackId}&startSec={startPos.ToString("0.#", CultureInfo.InvariantCulture)}";
        // In Direct Stream mode (transcode=0), mpv already receives ALL embedded tracks (including Blu-ray PGS/VobSub!) natively via --sid; only pass /party/subtitle when transcoding or when track is an external .srt/.ass file!
        var chosenSubTrack = subTrackId > 0 ? wp.SubtitleTracks.FirstOrDefault(s => s.MpvTrackId == subTrackId) : null;
        string? extSubUrl = subTrackId > 0 && (transcode || chosenSubTrack?.IsExternalFile == true)
            ? $"http://{host.HostIp}:{host.Port}/party/subtitle?key={Uri.EscapeDataString(host.RoomKey)}&subId={subTrackId}"
            : null;

        bool okStream = LaunchWatchPartyMpv(streamUrl, extSubUrl, transcode ? 1 : audioTrackId, (transcode || extSubUrl != null) ? 0 : subTrackId, transcode ? 0 : startPos);
        lock (_lock)
        {
            _guestLocalMode = false;
            _guestTranscodeActive = transcode;
            _guestStreamStartOffsetSec = transcode ? startPos : 0;
            _guestTranscodeSeekPendingUntilUtc = transcode ? DateTime.UtcNow.AddSeconds(5) : DateTime.MinValue;
            _guestSessionId = wp.SessionId;
            _guestAudioTrackId = audioTrackId;
            _guestSubTrackId = subTrackId;
        }
        return new
        {
            ok = okStream,
            mode = "stream",
            streamUrl,
            watchParty = wp,
            message = okStream
                ? $"Streaming '{wp.Title}' live from {host.Nickname} in mpv (synced at {FormatSec(startPos)})!"
                : $"Could not launch mpv — you can also open the stream URL directly."
        };
    }

    public async Task<object> ControlWatchPartyAsync(string command, double? positionSec = null, int? audioTrackId = null, int? subTrackId = null)
    {
        // Local per-viewer live audio / subtitle switch over mpv IPC (never disturbs other viewers!)
        if (command.Equals("set-tracks", StringComparison.OrdinalIgnoreCase))
        {
            bool isGuestTranscode;
            SavedFriendPeer? host;
            int nextAud, nextSub;
            double curOffset;
            lock (_lock)
            {
                if (audioTrackId.HasValue) _guestAudioTrackId = audioTrackId.Value;
                if (subTrackId.HasValue) _guestSubTrackId = subTrackId.Value;
                isGuestTranscode = _activeRole == "guest" && _guestTranscodeActive;
                host = _joinedRemoteHost;
                nextAud = _guestAudioTrackId;
                nextSub = _guestSubTrackId;
                curOffset = _guestStreamStartOffsetSec;
            }
            if (isGuestTranscode && host != null)
            {
                if (audioTrackId.HasValue)
                {
                    var mpvSt = await QueryLocalMpvStateAsync();
                    double effPos = Math.Max(0, (mpvSt.Connected ? mpvSt.PositionSec : 0) + curOffset);
                    lock (_lock)
                    {
                        _guestStreamStartOffsetSec = effPos;
                        _guestTranscodeSeekPendingUntilUtc = DateTime.UtcNow.AddSeconds(5);
                    }
                    _suppressLocalEchoUntilUtc = DateTime.UtcNow.AddSeconds(5);
                    string url = $"http://{host.HostIp}:{host.Port}/party/stream?key={Uri.EscapeDataString(host.RoomKey)}&transcode=1&audioIdx={nextAud}&startSec={effPos.ToString("0.#", CultureInfo.InvariantCulture)}";
                    await SendMpvIpcCommandAsync(new object[] { "loadfile", url, "replace" });
                }
                if (subTrackId.HasValue)
                {
                    if (nextSub <= 0) await SendMpvIpcCommandAsync(new object[] { "set_property", "sid", "no" });
                    else
                    {
                        string subUrl = $"http://{host.HostIp}:{host.Port}/party/subtitle?key={Uri.EscapeDataString(host.RoomKey)}&subId={nextSub}";
                        await SendMpvIpcCommandAsync(new object[] { "sub-add", subUrl, "select" });
                    }
                }
                return new { ok = true, message = "Updated your live transcoded audio/subtitle track." };
            }
            if (audioTrackId.HasValue)
                await SendMpvIpcCommandAsync(new object[] { "set_property", "aid", audioTrackId.Value <= 0 ? "auto" : audioTrackId.Value });
            if (subTrackId.HasValue)
                await SendMpvIpcCommandAsync(new object[] { "set_property", "sid", subTrackId.Value < 0 ? "no" : (subTrackId.Value == 0 ? "auto" : subTrackId.Value) });
            return new { ok = true, message = "Updated your personal audio/subtitle tracks live in mpv." };
        }

        if (command.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            SharingStopped?.Invoke();
            WatchPartySessionState stopped;
            lock (_lock)
            {
                _watch = new WatchPartySessionState { Active = false };
                stopped = _watch;
            }
            BroadcastCloudWatchSync(stopped, 0, 0);
            await SendMpvIpcCommandAsync(new object[] { "quit" });
            return new { ok = true, dashboard = GetDashboardSnapshot(), message = "Ended Watch Party." };
        }

        string role;
        SavedFriendPeer? remoteHost;
        lock (_lock) { role = _activeRole; remoteHost = _joinedRemoteHost; }

        if (role == "guest" && remoteHost != null)
        {
            if (!string.Equals(remoteHost.HostIp, "cloud-relay", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2200));
                    var body = new { command, positionSec, nickname = _cfg.DisplayNickname };
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{remoteHost.HostIp}:{remoteHost.Port}/party/command")
                    {
                        Content = new StringContent(JsonSerializer.Serialize(body, JsonOpts), Encoding.UTF8, "application/json")
                    };
                    req.Headers.Add("X-Party-Key", remoteHost.RoomKey);
                    using var resp = await PeerHttp.SendAsync(req, cts.Token);
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                    bool ok = doc.RootElement.TryGetProperty("ok", out var o) && o.GetBoolean();
                    string msg = doc.RootElement.TryGetProperty("message", out var m) ? (m.GetString() ?? "") : "";
                    if (ok && doc.RootElement.TryGetProperty("watchParty", out var wpEl))
                    {
                        var wp = JsonSerializer.Deserialize<WatchPartySessionState>(wpEl.GetRawText(), JsonOpts);
                        if (wp != null)
                        {
                            lock (_lock) _lastRemoteWatchState = wp;
                            await ApplyRoomStateToLocalMpvAsync(wp, forceSeek: command == "seek");
                        }
                    }
                    return new { ok, dashboard = GetDashboardSnapshot(), message = ok ? $"Synced {command} across room!" : msg };
                }
                catch { }
            }

            // Cloud Relay WebSocket fallback when direct P2P :47890 is unreachable!
            WatchPartySessionState? cloudUpdated = null;
            lock (_lock)
            {
                if (_lastRemoteWatchState != null && _lastRemoteWatchState.Active)
                {
                    if (_lastRemoteWatchState.HostOnlyControl)
                        return new { ok = false, message = "Host-Only Playback Lock is enabled." };
                    double curPos = ComputeLivePosition(_lastRemoteWatchState);
                    switch ((command ?? "").ToLowerInvariant())
                    {
                        case "pause": _lastRemoteWatchState.BasePositionSec = positionSec ?? curPos; _lastRemoteWatchState.IsPlaying = false; break;
                        case "play": case "resume": if (positionSec.HasValue) _lastRemoteWatchState.BasePositionSec = Math.Max(0, positionSec.Value); _lastRemoteWatchState.IsPlaying = true; break;
                        case "toggle": _lastRemoteWatchState.BasePositionSec = curPos; _lastRemoteWatchState.IsPlaying = !_lastRemoteWatchState.IsPlaying; break;
                        case "seek": _lastRemoteWatchState.BasePositionSec = Math.Max(0, positionSec ?? curPos); break;
                    }
                    _lastRemoteWatchState.StateUpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _lastRemoteWatchState.Revision++;
                    _suppressLocalEchoUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
                    cloudUpdated = CloneWatchStateWithLivePosition(_lastRemoteWatchState);
                }
            }
            if (cloudUpdated != null)
            {
                BroadcastCloudWatchSync(cloudUpdated, _guestAudioTrackId, _guestSubTrackId);
                await ApplyRoomStateToLocalMpvAsync(cloudUpdated, forceSeek: command == "seek");
                return new { ok = true, dashboard = GetDashboardSnapshot(), message = $"Synced {command} across room via Cloud Relay!" };
            }
            return new { ok = false, message = "No active Watch Party to control." };
        }

        var updated = ApplyAuthoritativePlaybackCommand(command, positionSec, "Host");
        await ApplyRoomStateToLocalMpvAsync(updated, forceSeek: command == "seek");
        return new { ok = true, watchParty = updated, dashboard = GetDashboardSnapshot(), message = $"Watch Party: {command} @ {FormatSec(ComputeLivePosition(updated))}" };
    }

    private WatchPartySessionState ApplyAuthoritativePlaybackCommand(string command, double? seekSec, string actor)
    {
        lock (_lock)
        {
            double curPos = ComputeLivePosition(_watch);
            switch ((command ?? "").ToLowerInvariant())
            {
                case "pause":
                    _watch.BasePositionSec = seekSec ?? curPos;
                    _watch.IsPlaying = false;
                    break;
                case "play":
                case "resume":
                    if (seekSec.HasValue) _watch.BasePositionSec = Math.Max(0, seekSec.Value);
                    _watch.IsPlaying = true;
                    break;
                case "toggle":
                    _watch.BasePositionSec = curPos;
                    _watch.IsPlaying = !_watch.IsPlaying;
                    break;
                case "seek":
                    _watch.BasePositionSec = Math.Max(0, seekSec ?? curPos);
                    break;
            }
            _watch.StateUpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _watch.Revision++;
            _suppressLocalEchoUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
            _runner.Log("Watch Party", $"{actor} -> {command} ({FormatSec(_watch.BasePositionSec)}, playing={_watch.IsPlaying})");
            var snap = CloneWatchStateWithLivePosition(_watch);
            BroadcastCloudWatchSync(snap, _guestAudioTrackId, _guestSubTrackId);
            return snap;
        }
    }

    private void BroadcastCloudWatchSync(WatchPartySessionState st, int audioTrackId, int subTrackId)
    {
        if (_cloudParty == null || !_cloudParty.ShouldBroadcastWatchParty()) return;
        string updatedBy = _cfg.DisplayNickname;
        string roleNow;
        lock (_lock) roleNow = _activeRole;
        _ = Task.Run(async () =>
        {
            try
            {
                await _cloudParty.SendPresenceOrWatchSyncAsync(new
                {
                    type = "watch_sync",
                    active = st.Active,
                    title = st.Title,
                    domain = st.Domain,
                    isPlaying = st.IsPlaying,
                    positionSec = Math.Round(ComputeLivePosition(st), 2),
                    audioTrackId,
                    subTrackId,
                    revision = st.Revision,
                    updatedBy
                });
                if (roleNow == "host")
                {
                    string slotJson = JsonSerializer.Serialize(st, JsonOpts);
                    await _cloudParty.PushEncryptedRoomJsonSlotAsync("watch_host", slotJson);
                }
            }
            catch { }
        });
    }

    private void UpdateRoomBufferingHold()
    {
        lock (_lock)
        {
            if (!_watch.Active) return;
            var bufferingPeer = _connectedPeers.Values.FirstOrDefault(p => (DateTime.UtcNow - p.LastHeartbeatUtc).TotalSeconds < 15 && p.IsBuffering);
            if (bufferingPeer != null && string.IsNullOrEmpty(_watch.WaitingForBufferPeer))
            {
                _watch.BasePositionSec = ComputeLivePosition(_watch);
                _watch.IsPlaying = false;
                _watch.WaitingForBufferPeer = bufferingPeer.Nickname;
                _watch.StateUpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _watch.Revision++;
            }
            else if (bufferingPeer == null && !string.IsNullOrEmpty(_watch.WaitingForBufferPeer))
            {
                _watch.WaitingForBufferPeer = "";
                _watch.IsPlaying = true;
                _watch.StateUpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _watch.Revision++;
            }
        }
    }

    private static double ComputeLivePosition(WatchPartySessionState s)
    {
        if (!s.Active) return 0;
        if (!s.IsPlaying) return Math.Round(Math.Max(0, s.BasePositionSec), 2);
        long elapsedMs = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - s.StateUpdatedUnixMs);
        double pos = s.BasePositionSec + (elapsedMs / 1000.0);
        if (s.DurationSec > 1 && pos > s.DurationSec) pos = s.DurationSec;
        return Math.Round(pos, 2);
    }

    private static WatchPartySessionState CloneWatchStateWithLivePosition(WatchPartySessionState src) => new()
    {
        Active = src.Active,
        SessionId = src.SessionId,
        Domain = src.Domain,
        ItemId = src.ItemId,
        Title = src.Title,
        EpisodeCode = src.EpisodeCode,
        HostedFilePath = src.HostedFilePath,
        FileSizeBytes = src.FileSizeBytes,
        DurationSec = src.DurationSec,
        IsPlaying = src.IsPlaying,
        BasePositionSec = ComputeLivePosition(src),
        StateUpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        Revision = src.Revision,
        HostOnlyControl = src.HostOnlyControl,
        WaitingForBufferPeer = src.WaitingForBufferPeer,
        AudioTracks = src.AudioTracks.ToList(),
        SubtitleTracks = src.SubtitleTracks.ToList()
    };

    private string? FindMatchingLocalVideoByTitle(string title, string epCode)
    {
        string normWant = NormalizeGameKey(title);
        if (!string.IsNullOrEmpty(epCode) && _tvSeries != null)
        {
            foreach (var s in _tvSeries.GetRawSeriesSnapshot())
            {
                if (!NormalizeGameKey(s.Title).Contains(normWant) && !normWant.Contains(NormalizeGameKey(s.Title))) continue;
                if (!string.IsNullOrWhiteSpace(s.LocalFolder) && Directory.Exists(s.LocalFolder))
                {
                    var hitEp = Directory.EnumerateFiles(s.LocalFolder, "*.*", SearchOption.AllDirectories)
                        .FirstOrDefault(f => f.Contains(epCode, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(Path.GetExtension(f), @"(?i)^\.(mkv|mp4|avi|webm|m4v)$"));
                    if (!string.IsNullOrEmpty(hitEp)) return hitEp;
                }
            }
        }
        if (_cinema != null)
        {
            var f = _cinema.GetFilms(false, false, true)
                .FirstOrDefault(x => NormalizeGameKey(x.Title) == normWant && File.Exists(x.FilePath));
            if (f != null) return f.FilePath;
        }
        return null;
    }

    private bool LaunchWatchPartyMpv(string targetFileOrUrl, string? externalSubUrl, int audioTrackId, int subTrackId, double startSec, WatchStart? attempt=null)
    {
        string mpvExe = ProcessRunner.MpvExe;
        if (!File.Exists(mpvExe))
            mpvExe = UniversalPlatformResolver.ResolveToolExe("mpv");
        if (string.IsNullOrEmpty(mpvExe) || !File.Exists(mpvExe)) return false;

        var args = new StringBuilder();
        args.Append($"\"{targetFileOrUrl}\" --fullscreen {CinemaAndSystemService.PartyOptions(targetFileOrUrl)} --input-ipc-server=\\\\.\\pipe\\{PartyMpvPipeName}");
        if (startSec > 1.0)
            args.Append($" --start={startSec.ToString("0.##", CultureInfo.InvariantCulture)}");
        if (audioTrackId > 0)
            args.Append($" --aid={audioTrackId}");
        if (!string.IsNullOrEmpty(externalSubUrl))
            args.Append($" --sub-file=\"{externalSubUrl}\"");
        else if (subTrackId > 0)
            args.Append($" --sid={subTrackId}");
        else if (subTrackId < 0)
            args.Append(" --sid=no");

        _suppressLocalEchoUntilUtc = DateTime.UtcNow.AddSeconds(2.2);
        var launchUtc=DateTime.UtcNow;
        var mpvOutcome = _runner.LaunchDetachedWithPreInstructionAffinity(mpvExe, args.ToString(), Path.GetDirectoryName(mpvExe));
        int pid=CSharp15DomainUnionFormatters.GetLaunchedProcessId(mpvOutcome);
        if(pid<=0)return false;
        if(attempt!=null)
        {
            Process? player=null;
            try
            {
                player=Process.GetProcessById(pid);
                _=player.Handle;
                if(player.StartTime.ToUniversalTime()<launchUtc.AddSeconds(-1)
                    || !string.Equals(player.MainModule?.FileName,Path.GetFullPath(mpvExe),StringComparison.OrdinalIgnoreCase))return false;
                attempt.Player=player;
                player=null;
            }
            catch {return false;}
            finally {player?.Dispose();}
        }
        Volatile.Write(ref _lastWatchPartyMpvPid, pid);
        return true;
    }

    private async Task<(double DurationSec, List<MediaTrackInfo> Audio, List<MediaTrackInfo> Subs)> ProbeMediaTracksAsync(string videoPath,CancellationToken token)
    {
        var aud = new List<MediaTrackInfo>();
        var subs = new List<MediaTrackInfo>();
        double dur = 0;

        string? ffprobe = ResolveFfmpegOrProbe("ffprobe.exe");
        if (!string.IsNullOrEmpty(ffprobe))
        {
            try
            {
                var res = await ProcessRunner.RunAndCaptureTextFastAsync(
                    ffprobe,
                    new[] { "-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", videoPath },
                    10000,ct:token);
                if (res.Ok && !string.IsNullOrWhiteSpace(res.StdOut))
                {
                    using var doc = JsonDocument.Parse(res.StdOut);
                    if (doc.RootElement.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("duration", out var dEl))
                        double.TryParse(dEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out dur);

                    if (doc.RootElement.TryGetProperty("streams", out var stArr) && stArr.ValueKind == JsonValueKind.Array)
                    {
                        int aSeq = 0, sSeq = 0;
                        foreach (var st in stArr.EnumerateArray())
                        {
                            string ctype = st.TryGetProperty("codec_type", out var ct) ? (ct.GetString() ?? "") : "";
                            string codec = st.TryGetProperty("codec_name", out var cn) ? (cn.GetString() ?? "") : "";
                            int idx = st.TryGetProperty("index", out var ix) ? ix.GetInt32() : 0;
                            string lang = "und", title = "";
                            if (st.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var p in tags.EnumerateObject())
                                {
                                    if (p.Name.Equals("language", StringComparison.OrdinalIgnoreCase)) lang = p.Value.GetString() ?? "und";
                                    else if (p.Name.Equals("title", StringComparison.OrdinalIgnoreCase)) title = p.Value.GetString() ?? "";
                                }
                            }

                            if (ctype == "audio")
                            {
                                aSeq++;
                                int ch = st.TryGetProperty("channels", out var chEl) && chEl.ValueKind == JsonValueKind.Number ? chEl.GetInt32() : 2;
                                aud.Add(new MediaTrackInfo
                                {
                                    Index = idx,
                                    MpvTrackId = aSeq,
                                    Type = "audio",
                                    Codec = codec.ToUpperInvariant(),
                                    Language = lang.ToUpperInvariant(),
                                    Title = string.IsNullOrWhiteSpace(title) ? $"Audio #{aSeq} ({lang.ToUpperInvariant()} • {codec.ToUpperInvariant()} {ch}ch)" : title,
                                    Channels = $"{ch}ch"
                                });
                            }
                            else if (ctype == "subtitle")
                            {
                                sSeq++;
                                subs.Add(new MediaTrackInfo
                                {
                                    Index = idx,
                                    MpvTrackId = sSeq,
                                    Type = "sub",
                                    Codec = codec.ToUpperInvariant(),
                                    Language = lang.ToUpperInvariant(),
                                    Title = string.IsNullOrWhiteSpace(title) ? $"Subtitles #{sSeq} ({lang.ToUpperInvariant()} • {codec.ToUpperInvariant()})" : title
                                });
                            }
                        }
                    }
                }
            }
            catch { }
        }

        token.ThrowIfCancellationRequested();
        // Also scan sidecar .srt / .ass / .vtt files next to the video!
        try
        {
            string? dir = Path.GetDirectoryName(videoPath);
            string stem = Path.GetFileNameWithoutExtension(videoPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                int nextSid = subs.Count + 1;
                foreach (var sf in Directory.EnumerateFiles(dir, "*.*"))
                {
                    string ext = Path.GetExtension(sf).ToLowerInvariant();
                    if (ext is not (".srt" or ".ass" or ".vtt" or ".sub")) continue;
                    string sLeaf = Path.GetFileNameWithoutExtension(sf);
                    if (!sLeaf.StartsWith(stem[..Math.Min(10, stem.Length)], StringComparison.OrdinalIgnoreCase) && Directory.GetFiles(dir, "*.mkv").Length > 1)
                        continue;
                    subs.Add(new MediaTrackInfo
                    {
                        Index = 100 + nextSid,
                        MpvTrackId = nextSid++,
                        Type = "sub",
                        Codec = ext.TrimStart('.').ToUpperInvariant(),
                        Language = "EXT",
                        Title = $"External: {Path.GetFileName(sf)}",
                        IsExternalFile = true,
                        ExternalPath = sf
                    });
                }
            }
        }
        catch { }

        return (Math.Round(dur, 1), aud, subs);
    }

    private static string? ResolveFfmpegOrProbe(string exeName)
    {
        var candidates = new List<string>
        {
            exeName.StartsWith("ffprobe", StringComparison.OrdinalIgnoreCase) ? ProcessRunner.FfprobeExe : ProcessRunner.FfmpegExe,
            Path.Combine(ProcessRunner.GameToolsDir, @"tools\ffmpeg\bin", exeName),
            Path.Combine(ProcessRunner.GameToolsDir, @"JellyfinServer\jellyfin", exeName)
        };
        try
        {
            string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Packages");
            if (Directory.Exists(winget))
            {
                foreach (var d in Directory.GetDirectories(winget, "Gyan.FFmpeg*"))
                    candidates.AddRange(Directory.GetFiles(d, exeName, SearchOption.AllDirectories));
            }
        }
        catch { }
        foreach (var c in candidates) if (File.Exists(c)) return c;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string p = Path.Combine(dir.Trim(), exeName);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    // =========================================================================
    // 5. MPV JSON-IPC NAMED PIPE <40MS SYNCHRONIZATION LOOP
    // =========================================================================
    private async Task RunMpvWatchPartySyncLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                string role;
                SavedFriendPeer? remoteHost;
                bool hostWatchActive;
                lock (_lock)
                {
                    role = _activeRole;
                    remoteHost = _joinedRemoteHost;
                    hostWatchActive = _watch.Active;
                }

                if (!hostWatchActive && !(role == "guest" && remoteHost != null))
                {
                    try { await Task.Delay(1500, ct); } catch { break; }
                    continue;
                }

                // Read local mpv state if Watch Party pipe is open
                var mpvState = await QueryLocalMpvStateAsync();
                if (mpvState.Connected)
                {
                    double effLocalPos = mpvState.PositionSec + (role == "guest" && _guestTranscodeActive ? _guestStreamStartOffsetSec : 0.0);
                    bool prevPaused = _lastLocalMpvPaused;
                    double prevPos = _lastLocalMpvPos;
                    _lastLocalMpvPaused = mpvState.Paused;
                    _lastLocalMpvPos = effLocalPos;

                    // Detect if local user interacted directly inside mpv window (spacebar pause or arrow-key seek)
                    if (DateTime.UtcNow > _suppressLocalEchoUntilUtc)
                    {
                        bool userToggledPause = mpvState.Paused != prevPaused;
                        bool userSeeked = Math.Abs(effLocalPos - prevPos) > 2.4;

                        if (role == "host" && hostWatchActive && (userToggledPause || userSeeked))
                        {
                            ApplyAuthoritativePlaybackCommand(mpvState.Paused ? "pause" : "play", effLocalPos, "Host mpv");
                        }
                        else if (role == "guest" && remoteHost != null && (userToggledPause || userSeeked))
                        {
                            var lastRemote = _lastRemoteWatchState;
                            if (lastRemote is { Active: true, HostOnlyControl: false })
                            {
                                _ = ControlWatchPartyAsync(mpvState.Paused ? "pause" : "play", effLocalPos);
                            }
                        }
                    }
                }

                // Guest heartbeat + clock sync from Host
                if (role == "guest" && remoteHost != null)
                {
                    double guestReportedPos = mpvState.PositionSec + (_guestTranscodeActive ? _guestStreamStartOffsetSec : 0.0);
                    var hb = new
                    {
                        peerId = _machinePeerId,
                        nickname = _cfg.DisplayNickname,
                        port = _actualBoundP2pPort,
                        relayUdpPort = _actualBoundRelayTunnelUdpPort,
                        activity = GetCurrentLocalActivityLabel(),
                        isBuffering = mpvState.Connected && mpvState.Buffering,
                        positionSec = guestReportedPos
                    };
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{remoteHost.HostIp}:{remoteHost.Port}/party/handshake")
                    {
                        Content = new StringContent(JsonSerializer.Serialize(hb, JsonOpts), Encoding.UTF8, "application/json")
                    };
                    req.Headers.Add("X-Party-Key", remoteHost.RoomKey);
                    using var resp = await PeerHttp.SendAsync(req, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                        if (doc.RootElement.TryGetProperty("relayUdpPort", out var rru) && rru.ValueKind == JsonValueKind.Number && rru.GetInt32() > 0)
                            remoteHost.RelayUdpPort = rru.GetInt32();
                        if (doc.RootElement.TryGetProperty("gameLobby", out var glEl) && glEl.ValueKind == JsonValueKind.Object)
                        {
                            var gl = JsonSerializer.Deserialize<ActiveMultiplayerLobbyState>(glEl.GetRawText(), JsonOpts);
                            if (gl != null) lock (_lock) _lastRemoteGameLobbyState = gl;
                        }
                        if (doc.RootElement.TryGetProperty("watchParty", out var wpEl) && wpEl.ValueKind == JsonValueKind.Object)
                        {
                            var wp = JsonSerializer.Deserialize<WatchPartySessionState>(wpEl.GetRawText(), JsonOpts);
                            if (wp != null)
                            {
                                lock (_lock) _lastRemoteWatchState = wp;
                                if (mpvState.Connected && wp.Active)
                                    await ApplyRoomStateToLocalMpvAsync(wp, forceSeek: false);
                            }
                        }
                    }
                }
                else if (role == "host" && hostWatchActive && mpvState.Connected)
                {
                    UpdateRoomBufferingHold();
                    WatchPartySessionState snap;
                    lock (_lock) snap = CloneWatchStateWithLivePosition(_watch);
                    await ApplyRoomStateToLocalMpvAsync(snap, forceSeek: false);
                }
            }
            catch { }

            try { await Task.Delay(350, ct); } catch { break; }
        }
    }

    private async Task ApplyRoomStateToLocalMpvAsync(WatchPartySessionState target, bool forceSeek)
    {
        if (!target.Active) return;
        var cur = await QueryLocalMpvStateAsync();
        if (!cur.Connected) return;

        bool wantPaused = !target.IsPlaying;
        double wantPos = ComputeLivePosition(target);
        bool revChanged = target.Revision != _lastAppliedRevision;
        _lastAppliedRevision = target.Revision;

        if (cur.Paused != wantPaused)
        {
            _suppressLocalEchoUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
            await SendMpvIpcCommandAsync(new object[] { "set_property", "pause", wantPaused });
        }

        string role;
        bool isTranscode, isLocalMode;
        double startOffset;
        DateTime transcodePendingUntil;
        string prevSessId;
        SavedFriendPeer? remoteHost;
        int gAud, gSub;
        lock (_lock)
        {
            role = _activeRole;
            isTranscode = _guestTranscodeActive;
            isLocalMode = _guestLocalMode;
            startOffset = _guestStreamStartOffsetSec;
            transcodePendingUntil = _guestTranscodeSeekPendingUntilUtc;
            prevSessId = _guestSessionId;
            remoteHost = _joinedRemoteHost;
            gAud = _guestAudioTrackId;
            gSub = _guestSubTrackId;
        }

        // If host switched to Next Episode (new SessionId), preserve local 4K HDR mode if matching local file exists!
        if (role == "guest" && remoteHost != null && !string.IsNullOrEmpty(prevSessId) && target.SessionId != prevSessId)
        {
            lock (_lock)
            {
                _guestSessionId = target.SessionId;
                _guestStreamStartOffsetSec = isTranscode ? wantPos : 0.0;
                _guestTranscodeSeekPendingUntilUtc = isTranscode ? DateTime.UtcNow.AddSeconds(5) : DateTime.MinValue;
            }
            _suppressLocalEchoUntilUtc = DateTime.UtcNow.AddSeconds(5);

            if (isLocalMode)
            {
                string? localNext = FindMatchingLocalVideoByTitle(target.Title, target.EpisodeCode);
                if (!string.IsNullOrEmpty(localNext) && File.Exists(localNext))
                {
                    await SendMpvIpcCommandAsync(new object[] { "loadfile", localNext, "replace" });
                    return;
                }
            }

            string nextStreamUrl = $"http://{remoteHost.HostIp}:{remoteHost.Port}/party/stream?key={Uri.EscapeDataString(remoteHost.RoomKey)}&transcode={(isTranscode ? "1" : "0")}&audioIdx={gAud}&startSec={wantPos.ToString("0.#", CultureInfo.InvariantCulture)}";
            await SendMpvIpcCommandAsync(new object[] { "loadfile", nextStreamUrl, "replace" });
            if (isTranscode && gSub > 0)
            {
                string subUrl = $"http://{remoteHost.HostIp}:{remoteHost.Port}/party/subtitle?key={Uri.EscapeDataString(remoteHost.RoomKey)}&subId={gSub}";
                await SendMpvIpcCommandAsync(new object[] { "sub-add", subUrl, "select" });
            }
            return;
        }

        double effCurPos = cur.PositionSec + (role == "guest" && isTranscode ? startOffset : 0.0);
        double drift = Math.Abs(effCurPos - wantPos);

        if (role == "guest" && isTranscode && remoteHost != null)
        {
            // While FFmpeg/mpv is opening the newly reloaded transcode pipe, do NOT re-trigger loadfile or double-count old cur.PositionSec!
            if (DateTime.UtcNow < transcodePendingUntil && cur.PositionSec > 10.0)
                return;

            if (forceSeek || (revChanged && drift > 2.5) || drift > 4.5)
            {
                lock (_lock)
                {
                    _guestStreamStartOffsetSec = wantPos;
                    _guestTranscodeSeekPendingUntilUtc = DateTime.UtcNow.AddSeconds(5);
                }
                _suppressLocalEchoUntilUtc = DateTime.UtcNow.AddSeconds(5);
                string seekStreamUrl = $"http://{remoteHost.HostIp}:{remoteHost.Port}/party/stream?key={Uri.EscapeDataString(remoteHost.RoomKey)}&transcode=1&audioIdx={gAud}&startSec={wantPos.ToString("0.#", CultureInfo.InvariantCulture)}";
                await SendMpvIpcCommandAsync(new object[] { "loadfile", seekStreamUrl, "replace" });
            }
            return;
        }

        if (forceSeek || (revChanged && drift > 0.35) || drift > 0.85)
        {
            _suppressLocalEchoUntilUtc = DateTime.UtcNow.AddMilliseconds(950);
            await SendMpvIpcCommandAsync(new object[] { "set_property", "time-pos", wantPos });
        }
    }

    private static async Task<(bool Connected, bool Paused, double PositionSec, bool Buffering)> QueryLocalMpvStateAsync()
    {
        foreach (var pipeName in new[] { PartyMpvPipeName })
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(70);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 2048, leaveOpen: true);

                await writer.WriteLineAsync("{\"command\":[\"get_property\",\"pause\"],\"request_id\":1}");
                await writer.WriteLineAsync("{\"command\":[\"get_property\",\"time-pos\"],\"request_id\":2}");
                await writer.WriteLineAsync("{\"command\":[\"get_property\",\"paused-for-cache\"],\"request_id\":3}");

                bool paused = false, buffering = false;
                double pos = 0;
                int got = 0;
                var deadline = DateTime.UtcNow.AddMilliseconds(140);
                while (got < 3 && DateTime.UtcNow < deadline)
                {
                    var readTask = reader.ReadLineAsync();
                    if (await Task.WhenAny(readTask, Task.Delay(90)) != readTask) break;
                    string? ln = readTask.Result;
                    if (string.IsNullOrWhiteSpace(ln)) break;
                    using var doc = JsonDocument.Parse(ln);
                    if (!doc.RootElement.TryGetProperty("request_id", out var rid)) continue;
                    got++;
                    int id = rid.GetInt32();
                    if (doc.RootElement.TryGetProperty("data", out var data))
                    {
                        if (id == 1 && data.ValueKind is JsonValueKind.True or JsonValueKind.False) paused = data.GetBoolean();
                        else if (id == 2 && data.ValueKind == JsonValueKind.Number) pos = data.GetDouble();
                        else if (id == 3 && data.ValueKind is JsonValueKind.True or JsonValueKind.False) buffering = data.GetBoolean();
                    }
                }
                return (true, paused, pos, buffering);
            }
            catch { }
        }
        return (false, true, 0, false);
    }

    private static async Task<bool> SendMpvIpcCommandAsync(object[] cmd)
    {
        foreach (var pipeName in new[] { PartyMpvPipeName })
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(90);
                string json = JsonSerializer.Serialize(new { command = cmd }) + "\n";
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                await pipe.WriteAsync(bytes);
                await pipe.FlushAsync();
                return true;
            }
            catch { }
        }
        return false;
    }

    // =========================================================================
    // 6. NATIVE MULTI-ADAPTER WINIPBROADCAST & UDP LAN RELAY OVER TAILSCALE
    // =========================================================================
    public object SetLanBroadcastRelay(bool enabled, List<int>? customPorts)
    {
        if(enabled && (_headlessTestMode || PcProfileManager.LocalOnly || !GetP2pServerEnabled()))
            return new {ok=false,message="LAN relay requires an active desktop hosting session."};
        lock (_lock)
        {
            _cfg.LanBroadcastRelayEnabled = enabled;
            if (customPorts is { Count: > 0 })
            {
                _cfg.LanRelayGamePorts = customPorts.Where(p => p is > 1024 and <= 65534 && p != DiscoveryUdpPort && p != RelayTunnelUdpPort).Distinct().Take(24).ToList();
            }
            SaveConfig();
        }

        StopRelaySockets();
        if (!enabled)
        {
            _lastRelayNote = "Stopped";
            return GetDashboardSnapshot();
        }

        try
        {
            var tunnel = new UdpClient();
            int tunnelPort = RelayTunnelUdpPort;
            if (_headlessTestMode || !IsUdpPortAvailable(tunnelPort))
            {
                tunnel.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
                tunnelPort = ((IPEndPoint)tunnel.Client.LocalEndPoint!).Port;
            }
            else
            {
                tunnel.Client.Bind(new IPEndPoint(IPAddress.Any, tunnelPort));
            }
            _actualBoundRelayTunnelUdpPort = tunnelPort;
            _relayTunnelUdp = tunnel;
            _ = Task.Run(() => ListenRelayTunnelInboundAsync(tunnel, _cts.Token));

            List<int> ports;
            HashSet<int> reserved;
            lock (_lock)
            {
                ports = _cfg.LanRelayGamePorts.ToList();
                reserved = new HashSet<int>(_reservedHostedServerPorts);
            }
            int boundCount = 0;
            int yieldedCount = 0;
            foreach (int gp in ports)
            {
                if (gp == tunnelPort || reserved.Contains(gp))
                {
                    yieldedCount++;
                    continue;
                }
                try
                {
                    var u = new UdpClient();
                    u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    u.EnableBroadcast = true;
                    u.Client.Bind(new IPEndPoint(IPAddress.Any, gp));
                    _gamePortListeners.Add(u);
                    boundCount++;
                    _ = Task.Run(() => ListenLocalGameBroadcastPortAsync(u, gp, _cts.Token));
                }
                catch { }
            }

            string yieldNote = yieldedCount > 0 ? $", {yieldedCount} yielded to local hosted server" : "";
            _lastRelayNote = $"Active on UDP tunnel :{tunnelPort} ({boundCount}/{ports.Count} LAN discovery ports bridged + Multi-Adapter WinIPBroadcast{yieldNote})";
            _runner.Log("LAN Relay", _lastRelayNote);
        }
        catch (Exception ex)
        {
            _lastRelayNote = $"Relay bind error: {ex.Message}";
        }
        return GetDashboardSnapshot();
    }

    private static bool IsUdpPortAvailable(int port)
    {
        try
        {
            var props = IPGlobalProperties.GetIPGlobalProperties();
            return !props.GetActiveUdpListeners().Any(ep => ep.Port == port);
        }
        catch { return true; }
    }

    private void StopRelaySockets()
    {
        try { _relayTunnelUdp?.Close(); _relayTunnelUdp?.Dispose(); } catch { }
        _relayTunnelUdp = null;
        foreach (var u in _gamePortListeners)
        {
            try { u.Close(); u.Dispose(); } catch { }
        }
        _gamePortListeners.Clear();
    }

    private static ulong ComputeRelayPacketFingerprint(int port, byte[] payload)
    {
        ulong h = 14695981039346656037UL ^ (ulong)port;
        for (int i = 0; i < payload.Length; i++)
        {
            h ^= payload[i];
            h *= 1099511628211UL;
        }
        return h;
    }

    private bool IsRecentlyInjectedRelayPacket(int port, byte[] payload)
    {
        long nowMs = Environment.TickCount64;
        ulong fp = ComputeRelayPacketFingerprint(port, payload);
        if (_recentRelayedPacketHashes.TryGetValue(fp, out long seenMs) && (nowMs - seenMs) < 650)
            return true;

        if (_recentRelayedPacketHashes.Count > 256)
        {
            foreach (var kv in _recentRelayedPacketHashes)
                if ((nowMs - kv.Value) > 1500) _recentRelayedPacketHashes.TryRemove(kv.Key, out _);
        }
        return false;
    }

    private void MarkInjectedRelayPacket(int port, byte[] payload)
    {
        _recentRelayedPacketHashes[ComputeRelayPacketFingerprint(port, payload)] = Environment.TickCount64;
    }

    private async Task ListenLocalGameBroadcastPortAsync(UdpClient listener, int gamePort, CancellationToken ct)
    {
        var myIps = GetLocalIpv4Set();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var recv = await listener.ReceiveAsync(ct);
                if (recv.Buffer.Length is 0 or > 8192) continue;
                if (!myIps.Contains(recv.RemoteEndPoint.Address.ToString()) && !IPAddress.IsLoopback(recv.RemoteEndPoint.Address))
                    continue;

                // Loop prevention: ignore packets we just re-injected locally from the tunnel or multi-adapter broadcast!
                if (IsRecentlyInjectedRelayPacket(gamePort, recv.Buffer))
                    continue;

                // 1. Replicate across all active local adapters (WinIPBroadcast behavior for raw Tailscale/LAN/Wi-Fi adapters!)
                MarkInjectedRelayPacket(gamePort, recv.Buffer);
                await BroadcastPayloadAcrossAllAdaptersAsync(recv.Buffer, gamePort, includeLoopback: false);

                // 2. Tunnel over encrypted/Room-isolated UDP mesh to connected UCC Party Peers!
                var targets = CollectActiveRelayPeerEndpoints();
                if (targets.Count == 0 || _relayTunnelUdp == null) continue;

                // Frame v2 (Authenticated): [MAGIC 'U','2'] [2-byte origPort BE] [8-byte HMAC-SHA256 RoomKey Tag] [payload]
                string activeKey;
                lock (_lock) activeKey = _activeRole == "guest" && _joinedRemoteHost != null ? _joinedRemoteHost.RoomKey : _cfg.RoomKey;
                byte[] framed = new byte[12 + recv.Buffer.Length];
                framed[0] = (byte)'U';
                framed[1] = (byte)'2';
                framed[2] = (byte)((gamePort >> 8) & 0xFF);
                framed[3] = (byte)(gamePort & 0xFF);
                Buffer.BlockCopy(recv.Buffer, 0, framed, 12, recv.Buffer.Length);
                byte[] mac = ComputeRelayHmacTag(activeKey, framed, 2, 2, recv.Buffer);
                Buffer.BlockCopy(mac, 0, framed, 4, 8);

                foreach (var (peerIp, peerRelayPort) in targets)
                {
                    if (IPAddress.TryParse(peerIp, out var ip))
                    {
                        await _relayTunnelUdp.SendAsync(framed, framed.Length, new IPEndPoint(ip, peerRelayPort));
                        Interlocked.Increment(ref _relayedTxPackets);
                    }
                }
            }
            catch { break; }
        }
    }

    private static byte[] ComputeRelayHmacTag(string roomKey, byte[] portFrame, int portOff, int portLen, byte[] payload)
    {
        using var hmac = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes(roomKey ?? ""));
        byte[] data = new byte[portLen + payload.Length];
        Buffer.BlockCopy(portFrame, portOff, data, 0, portLen);
        Buffer.BlockCopy(payload, 0, data, portLen, payload.Length);
        return hmac.ComputeHash(data)[..8];
    }

    private async Task ListenRelayTunnelInboundAsync(UdpClient tunnel, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var recv = await tunnel.ReceiveAsync(ct);
                if (!IsAllowedPeerIp(recv.RemoteEndPoint.Address)) continue;
                byte[] buf = recv.Buffer;
                // Strictly require RoomKey-authenticated v2 frame ('U','2') + active allowlisted port!
                if (buf.Length < 13 || buf[0] != (byte)'U' || buf[1] != (byte)'2') continue;

                int destPort = (buf[2] << 8) | buf[3];
                bool portAllowed;
                string expectedKey;
                lock (_lock)
                {
                    portAllowed = _cfg.LanRelayGamePorts.Contains(destPort);
                    expectedKey = _activeRole == "guest" && _joinedRemoteHost != null ? _joinedRemoteHost.RoomKey : _cfg.RoomKey;
                }
                if (!portAllowed || destPort is < 1024 or > 65534) continue;

                byte[] payload = buf[12..];
                byte[] expectedMac = ComputeRelayHmacTag(expectedKey, buf, 2, 2, payload);
                if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(buf.AsSpan(4, 8), expectedMac))
                    continue;

                Interlocked.Increment(ref _relayedRxPackets);
                MarkInjectedRelayPacket(destPort, payload);
                await BroadcastPayloadAcrossAllAdaptersAsync(payload, destPort, includeLoopback: true);
            }
            catch { break; }
        }
    }

    /// <summary>
    /// Native C# WinIPBroadcast implementation: emits the game LAN discovery broadcast out of EVERY active IPv4 adapter
    /// (both directed subnet broadcast and 255.255.255.255) plus loopback so any local game socket receives it reliably.
    /// </summary>
    private static async Task BroadcastPayloadAcrossAllAdaptersAsync(byte[] payload, int destPort, bool includeLoopback)
    {
        if (includeLoopback)
        {
            try
            {
                using var lo = new UdpClient();
                await lo.SendAsync(payload, payload.Length, new IPEndPoint(IPAddress.Loopback, destPort));
            }
            catch { }
        }

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    try
                    {
                        using var sender = new UdpClient();
                        sender.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                        sender.EnableBroadcast = true;
                        sender.Client.Bind(new IPEndPoint(ua.Address, 0));

                        // Directed subnet broadcast (ip | ~mask)
                        if (ua.IPv4Mask != null)
                        {
                            byte[] ipBytes = ua.Address.GetAddressBytes();
                            byte[] maskBytes = ua.IPv4Mask.GetAddressBytes();
                            if (ipBytes.Length == 4 && maskBytes.Length == 4 && !maskBytes.All(b => b == 255))
                            {
                                byte[] dirBcast = new byte[4];
                                for (int i = 0; i < 4; i++) dirBcast[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                                await sender.SendAsync(payload, payload.Length, new IPEndPoint(new IPAddress(dirBcast), destPort));
                            }
                        }

                        // Global 255.255.255.255 broadcast pinned to this specific NIC
                        await sender.SendAsync(payload, payload.Length, new IPEndPoint(IPAddress.Broadcast, destPort));
                    }
                    catch { }
                }
            }
        }
        catch { }
    }

    private List<(string Ip, int RelayPort)> CollectActiveRelayPeerEndpoints()
    {
        var list = new List<(string Ip, int RelayPort)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string ip, int port)
        {
            if (string.IsNullOrWhiteSpace(ip)) return;
            int rp = port > 0 ? port : RelayTunnelUdpPort;
            // Never echo back onto our own relay tunnel port on loopback
            if ((ip == "127.0.0.1" || ip == "::1") && rp == _actualBoundRelayTunnelUdpPort) return;
            if (seen.Add($"{ip}:{rp}")) list.Add((ip, rp));
        }

        foreach (var p in GetActivePeersSnapshot())
            TryAdd(p.IpAddress, p.RelayUdpPort);

        lock (_lock)
        {
            if (_joinedRemoteHost != null)
                TryAdd(_joinedRemoteHost.HostIp, _joinedRemoteHost.RelayUdpPort);
        }
        return list;
    }

    private static HashSet<string> GetLocalIpv4Set()
    {
        var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "127.0.0.1" };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        s.Add(ua.Address.ToString());
        }
        catch { }
        return s;
    }

    // =========================================================================
    // 7. LOCAL LAN AUTO-DISCOVERY BEACON & SHAREABLE FRIEND PACK EXPORT/IMPORT
    // =========================================================================
    private async Task RunLanDiscoveryLoopAsync(CancellationToken ct)
    {
        UdpClient? udp = null;
        try
        {
            udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryUdpPort));
        }
        catch { udp?.Dispose(); return; }

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var r = await udp.ReceiveAsync(ct);
                    string msg = Encoding.UTF8.GetString(r.Buffer);
                    var parts = msg.Split('|');
                    if (parts.Length >= 5 && parts[0] == "UCC_LAN_V9" && parts[1] != _machinePeerId)
                    {
                        int.TryParse(parts[3], out int p);
                        _lanBeacons[parts[1]] = (DateTime.UtcNow, parts[2], r.RemoteEndPoint.Address.MapToIPv4().ToString(), p > 0 ? p : 47890, parts[4]);
                    }
                }
                catch { break; }
            }
        }, ct);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_cfg.LanAutoDiscovery)
                {
                    string pkt = $"UCC_LAN_V9|{_machinePeerId}|{_cfg.DisplayNickname}|{_actualBoundP2pPort}|{GetCurrentLocalActivityLabel()}";
                    byte[] bytes = Encoding.UTF8.GetBytes(pkt);
                    await udp.SendAsync(bytes, bytes.Length, new IPEndPoint(IPAddress.Broadcast, DiscoveryUdpPort));
                }
            }
            catch { }
            try { await Task.Delay(12000, ct); } catch { break; }
        }
        try { udp.Dispose(); } catch { }
    }

    public object ExportShareableFriendPack(bool includeInviteLink = true)
    {
        // Strict privacy sanitization: ZERO personal paths, ZERO API keys/Debrid tokens, ZERO personal history!
        var hydraSourceUrls = new List<object>();
        try
        {
            string hydraCfgPath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\hydra-sources-config.json");
            if (!File.Exists(hydraCfgPath))
                hydraCfgPath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\hydra-sources.json");
            if (File.Exists(hydraCfgPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(hydraCfgPath));
                JsonElement arrEl = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement
                    : ((doc.RootElement.TryGetProperty("customSources", out var cs) || doc.RootElement.TryGetProperty("CustomSources", out cs)) && cs.ValueKind == JsonValueKind.Array ? cs : default);
                if (arrEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in arrEl.EnumerateArray())
                    {
                        string url = (s.TryGetProperty("url", out var u) || s.TryGetProperty("Url", out u)) ? (u.GetString() ?? "") : "";
                        string name = (s.TryGetProperty("name", out var n) || s.TryGetProperty("Name", out n)) ? (n.GetString() ?? "") : "";
                        bool en = !(s.TryGetProperty("enabled", out var e) || s.TryGetProperty("Enabled", out e)) || e.ValueKind != JsonValueKind.False;
                        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !url.Contains("token=", StringComparison.OrdinalIgnoreCase) && !url.Contains("key=", StringComparison.OrdinalIgnoreCase))
                            hydraSourceUrls.Add(new { name, url, enabled = en });
                    }
                }
            }
        }
        catch { }

        var smartColls = new List<DynamicSmartCollectionRule>();
        try
        {
            string dynPath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\dynamic-collections.json");
            if (File.Exists(dynPath))
                smartColls = JsonSerializer.Deserialize<List<DynamicSmartCollectionRule>>(File.ReadAllText(dynPath), JsonOpts) ?? new();
        }
        catch { }

        return new
        {
            ok = true,
            schema = "ucc-friend-pack-v1",
            exportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            sharedBy = _cfg.DisplayNickname,
            hostInviteUri = includeInviteLink ? BuildMyInviteUri(prepare:false) : "",
            recommendedUi = new
            {
                experienceMode = "streamlined",
                theme = "breeze-dark",
                notificationMode = "silent_inline"
            },
            lanRelayGamePorts = _cfg.LanRelayGamePorts,
            hydraCatalogSources = hydraSourceUrls,
            dynamicSmartCollections = smartColls
        };
    }

    public async Task<object> ImportShareableFriendPackAsync(JsonElement pack)
    {
        int importedSources = 0, importedColls = 0;
        bool joinedHost = false;
        string hostNick = pack.TryGetProperty("sharedBy", out var sb) ? (sb.GetString() ?? "Friend") : "Friend";

        if (pack.TryGetProperty("lanRelayGamePorts", out var rp) && rp.ValueKind == JsonValueKind.Array)
        {
            var ports = new List<int>();
            foreach (var p in rp.EnumerateArray())
                if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int pv) && pv > 1024) ports.Add(pv);
            if (ports.Count > 0)
            {
                lock (_lock) { _cfg.LanRelayGamePorts = ports; SaveConfig(); }
            }
        }

        if (pack.TryGetProperty("dynamicSmartCollections", out var dc) && dc.ValueKind == JsonValueKind.Array && _steamParity != null)
        {
            foreach (var item in dc.EnumerateArray())
            {
                var rule = JsonSerializer.Deserialize<DynamicSmartCollectionRule>(item.GetRawText(), JsonOpts);
                if (rule != null && !string.IsNullOrWhiteSpace(rule.Name))
                {
                    _steamParity.SaveDynamicCollection(rule);
                    importedColls++;
                }
            }
        }

        if (pack.TryGetProperty("hydraCatalogSources", out var hs) && hs.ValueKind == JsonValueKind.Array && _hydraParity != null)
        {
            foreach (var s in hs.EnumerateArray())
            {
                string url = s.TryGetProperty("url", out var u) ? (u.GetString() ?? "") : "";
                string name = s.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        await _hydraParity.AddOrSyncCustomJsonSourceAsync(url, name);
                        importedSources++;
                    }
                    catch { }
                }
            }
        }

        if (pack.TryGetProperty("hostInviteUri", out var inv) && inv.ValueKind == JsonValueKind.String)
        {
            string uri = (inv.GetString() ?? "").Trim();
            if (uri.StartsWith("ucc-party://", StringComparison.OrdinalIgnoreCase))
            {
                var jr = await JoinOrSaveFriendRoomAsync(uri, hostNick, setActiveRoom: false);
                using var jd = JsonDocument.Parse(JsonSerializer.Serialize(jr, JsonOpts));
                joinedHost = jd.RootElement.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
                if (!joinedHost && TryParseInviteUri(uri, out string h, out int pt, out string k, out _))
                {
                    // Save friend card even if friend's PC is currently offline!
                    lock (_lock)
                    {
                        if (!_cfg.SavedFriends.Any(f => f.HostIp == h && f.Port == pt))
                        {
                            _cfg.SavedFriends.Insert(0, new SavedFriendPeer
                            {
                                Nickname = hostNick,
                                HostIp = h,
                                Port = pt,
                                RoomKey = k,
                                InviteUri = uri,
                                LastSeenIso = "Saved from Friend Pack"
                            });
                            SaveConfig();
                        }
                    }
                }
            }
        }

        return new
        {
            ok = true,
            importedSources,
            importedCollections = importedColls,
            connectedLive = joinedHost,
            dashboard = GetDashboardSnapshot(),
            message = $"Imported {hostNick}'s Friend Pack ({importedColls} Smart Collections, {importedSources} Catalog Sources{(joinedHost ? ", & connected live!" : " & saved room invite")})!"
        };
    }

    // =========================================================================
    // 8. TAILSCALE LIVE MESH AUTO-DISCOVERY, TAILDROP, PING & SERVE
    // =========================================================================
    private static readonly Regex SafeTailscalePeerTargetRx = new(
        @"^[A-Za-z0-9][A-Za-z0-9._\-]{0,127}$",
        RegexOptions.Compiled);

    private static bool TryNormalizeSafeTailscalePeerTarget(string? rawTarget, out string normalizedTarget)
    {
        normalizedTarget = "";
        string s = (rawTarget ?? "").Trim();
        if (string.IsNullOrEmpty(s)) return false;

        // Strip trailing Taildrop colon ("peer:" -> "peer") without mangling IPv6 addresses
        if (s.EndsWith(':') && !s.Contains("::", StringComparison.Ordinal))
            s = s.TrimEnd(':').Trim();

        if (string.IsNullOrEmpty(s) || s.Length > 128 || s.StartsWith('-') || s.Contains("..", StringComparison.Ordinal))
            return false;

        if (SafeTailscalePeerTargetRx.IsMatch(s))
        {
            normalizedTarget = s;
            return true;
        }

        string unbracketed = s.Trim('[', ']');
        if (IPAddress.TryParse(unbracketed, out var ip) && IsAllowedPeerIp(ip))
        {
            normalizedTarget = ip.ToString();
            return true;
        }

        return false;
    }

    private static List<string> DetectPassiveTailscaleNicIps(out string primaryIpv4)
    {
        primaryIpv4 = "";
        var ips = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    var addr = ua.Address;
                    if (addr.AddressFamily == AddressFamily.InterNetwork)
                    {
                        byte[] b = addr.GetAddressBytes();
                        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                        {
                            string ipStr = addr.ToString();
                            if (!ips.Contains(ipStr, StringComparer.OrdinalIgnoreCase))
                                ips.Add(ipStr);
                            if (string.IsNullOrEmpty(primaryIpv4))
                                primaryIpv4 = ipStr;
                        }
                    }
                    else if (addr.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        byte[] b = addr.GetAddressBytes();
                        // Tailscale ULA prefix fd7a:115c:a1e0::/48
                        if (b.Length >= 6 && b[0] == 0xFD && b[1] == 0x7A && b[2] == 0x11 && b[3] == 0x5C && b[4] == 0xA1 && b[5] == 0xE0)
                        {
                            string ip6 = addr.ToString();
                            int pct = ip6.IndexOf('%');
                            if (pct > 0) ip6 = ip6[..pct];
                            if (!ips.Contains(ip6, StringComparer.OrdinalIgnoreCase))
                                ips.Add(ip6);
                        }
                    }
                }
            }
        }
        catch { }
        return ips;
    }

    private static bool TryGetPropIgnoreCase(JsonElement obj, string name, out JsonElement val)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            if (obj.TryGetProperty(name, out val)) return true;
            foreach (var prop in obj.EnumerateObject())
            {
                if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    val = prop.Value;
                    return true;
                }
            }
        }
        val = default;
        return false;
    }

    private static string GetJsonStringCI(JsonElement obj, string name) =>
        TryGetPropIgnoreCase(obj, name, out var v) && v.ValueKind == JsonValueKind.String
            ? (v.GetString() ?? "").Trim()
            : "";

    private static bool GetJsonBoolCI(JsonElement obj, string name, bool fallback, out bool present)
    {
        if (TryGetPropIgnoreCase(obj, name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            present = true;
            return v.GetBoolean();
        }
        present = false;
        return fallback;
    }

    private static long GetJsonInt64CI(JsonElement obj, string name)
    {
        if (TryGetPropIgnoreCase(obj, name, out var v) && v.ValueKind == JsonValueKind.Number)
        {
            if (v.TryGetInt64(out long lv)) return lv;
            if (v.TryGetDouble(out double dv) && double.IsFinite(dv)) return (long)dv;
        }
        return 0L;
    }

    private static List<string> GetJsonStringListCI(JsonElement obj, string name)
    {
        var list = new List<string>();
        if (TryGetPropIgnoreCase(obj, name, out var v) && v.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in v.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    string s = (item.GetString() ?? "").Trim();
                    if (!string.IsNullOrEmpty(s)) list.Add(s);
                }
            }
        }
        return list;
    }

    private static string ExtractFirstIpv4(IEnumerable<string> ips)
    {
        foreach (var candidate in ips)
        {
            if (IPAddress.TryParse(candidate, out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
                return parsed.ToString();
        }
        return "";
    }

    public static bool TryParseTailscaleStatusJson(
        string? rawOutput,
        out string backendState,
        out string magicDnsSuffix,
        out (string HostName, string DnsName, string Ipv4, List<string> TailscaleIps, bool Online) selfNode,
        out List<TailscaleMeshPeerInfo> peers)
    {
        backendState = "";
        magicDnsSuffix = "";
        selfNode = (Environment.MachineName, "", "", new List<string>(), false);
        peers = new List<TailscaleMeshPeerInfo>();

        if (string.IsNullOrWhiteSpace(rawOutput)) return false;
        int start = rawOutput.IndexOf('{');
        int end = rawOutput.LastIndexOf('}');
        if (start < 0 || end <= start) return false;

        try
        {
            using var doc = JsonDocument.Parse(rawOutput[start..(end + 1)]);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            backendState = GetJsonStringCI(root, "BackendState");
            magicDnsSuffix = GetJsonStringCI(root, "MagicDNSSuffix").Trim('.');
            if (string.IsNullOrEmpty(magicDnsSuffix) && TryGetPropIgnoreCase(root, "CurrentTailnet", out var tn) && tn.ValueKind == JsonValueKind.Object)
                magicDnsSuffix = GetJsonStringCI(tn, "MagicDNSSuffix").Trim('.');

            bool backendRunning = string.Equals(backendState, "Running", StringComparison.OrdinalIgnoreCase);

            if (TryGetPropIgnoreCase(root, "Self", out var selfEl) && selfEl.ValueKind == JsonValueKind.Object)
            {
                string sHost = GetJsonStringCI(selfEl, "HostName");
                if (string.IsNullOrEmpty(sHost)) sHost = Environment.MachineName;
                string sDns = GetJsonStringCI(selfEl, "DNSName").TrimEnd('.');
                var sIps = GetJsonStringListCI(selfEl, "TailscaleIPs");
                if (sIps.Count == 0) sIps = GetJsonStringListCI(root, "TailscaleIPs");
                string sIpv4 = ExtractFirstIpv4(sIps);
                bool sOnline = GetJsonBoolCI(selfEl, "Online", backendRunning || !string.IsNullOrEmpty(sIpv4), out _);
                selfNode = (sHost, sDns, sIpv4, sIps, sOnline);
            }
            else
            {
                var rootIps = GetJsonStringListCI(root, "TailscaleIPs");
                string rIpv4 = ExtractFirstIpv4(rootIps);
                selfNode = (Environment.MachineName, "", rIpv4, rootIps, backendRunning || !string.IsNullOrEmpty(rIpv4));
            }

            if (TryGetPropIgnoreCase(root, "Peer", out var peerMapEl) && peerMapEl.ValueKind == JsonValueKind.Object)
            {
                var parsedPeers = new List<TailscaleMeshPeerInfo>();
                foreach (var kv in peerMapEl.EnumerateObject())
                {
                    var pObj = kv.Value;
                    if (pObj.ValueKind != JsonValueKind.Object) continue;

                    string id = GetJsonStringCI(pObj, "ID");
                    if (string.IsNullOrEmpty(id)) id = kv.Name;

                    string hostName = GetJsonStringCI(pObj, "HostName");
                    string dnsName = GetJsonStringCI(pObj, "DNSName").TrimEnd('.');
                    if (string.IsNullOrEmpty(hostName) && !string.IsNullOrEmpty(dnsName))
                        hostName = dnsName.Split('.')[0];

                    string os = GetJsonStringCI(pObj, "OS");
                    var tsIps = GetJsonStringListCI(pObj, "TailscaleIPs");
                    string ipv4 = ExtractFirstIpv4(tsIps);
                    bool online = GetJsonBoolCI(pObj, "Online", false, out _);
                    bool active = GetJsonBoolCI(pObj, "Active", false, out bool hasActiveProp);
                    string curAddr = GetJsonStringCI(pObj, "CurAddr");
                    string relayCode = GetJsonStringCI(pObj, "Relay");
                    long rxBytes = GetJsonInt64CI(pObj, "RxBytes");
                    long txBytes = GetJsonInt64CI(pObj, "TxBytes");
                    string lastSeen = GetJsonStringCI(pObj, "LastSeen");
                    if (lastSeen.StartsWith("0001-01-01", StringComparison.Ordinal))
                        lastSeen = "";

                    string connectionMode;
                    if (!string.IsNullOrWhiteSpace(curAddr))
                        connectionMode = "direct_p2p";
                    else if (active || (!hasActiveProp && online && !string.IsNullOrWhiteSpace(relayCode)))
                        connectionMode = "derp_relay";
                    else
                        connectionMode = "idle";

                    string suggestedInviteHost = !string.IsNullOrWhiteSpace(ipv4)
                        ? ipv4
                        : (!string.IsNullOrWhiteSpace(dnsName)
                            ? dnsName
                            : (tsIps.FirstOrDefault() ?? hostName));

                    parsedPeers.Add(new TailscaleMeshPeerInfo
                    {
                        Id = id,
                        HostName = hostName,
                        DnsName = dnsName,
                        Os = os,
                        Ipv4 = ipv4,
                        TailscaleIps = tsIps,
                        Online = online,
                        Active = active,
                        ConnectionMode = connectionMode,
                        CurAddr = curAddr,
                        RelayCode = relayCode,
                        RxBytes = rxBytes,
                        TxBytes = txBytes,
                        LastSeen = lastSeen,
                        SuggestedPartyInviteHost = suggestedInviteHost
                    });
                }

                peers = parsedPeers
                    .OrderByDescending(p => p.Online)
                    .ThenByDescending(p => p.Active)
                    .ThenBy(p => p.HostName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<object> GetTailscaleMeshPeersAsync()
    {
        var passiveIps = DetectPassiveTailscaleNicIps(out string passiveIpv4);
        string? tsExe = ResolveTailscaleExe();
        bool isolated = PcProfileManager.PortableIsolatedMode;

        if (!isolated && !string.IsNullOrEmpty(tsExe))
        {
            var res = await _runner.RunProcessAsync(tsExe, new[] { "status", "--json" }, timeoutMs: 5000, logActivity: false);
            if (!string.IsNullOrWhiteSpace(res.StdOut)
                && TryParseTailscaleStatusJson(res.StdOut, out string backendState, out string magicDnsSuffix, out var selfNode, out var peers))
            {
                string selfIpv4 = !string.IsNullOrEmpty(selfNode.Ipv4) ? selfNode.Ipv4 : passiveIpv4;
                var selfIps = selfNode.TailscaleIps.Count > 0 ? selfNode.TailscaleIps : passiveIps;
                bool connected = string.Equals(backendState, "Running", StringComparison.OrdinalIgnoreCase)
                    || selfNode.Online
                    || !string.IsNullOrEmpty(selfIpv4);
                int onlineCount = peers.Count(p => p.Online);

                return new
                {
                    ok = true,
                    installed = true,
                    cliAvailable = true,
                    mode = "cli_status_json",
                    backendState = string.IsNullOrEmpty(backendState) ? (connected ? "Running" : "Unknown") : backendState,
                    tailscaleConnected = connected,
                    magicDnsSuffix,
                    self = new
                    {
                        hostName = selfNode.HostName,
                        dnsName = selfNode.DnsName,
                        ipv4 = selfIpv4,
                        tailscaleIps = selfIps,
                        online = selfNode.Online || connected
                    },
                    peerCount = peers.Count,
                    onlinePeerCount = onlineCount,
                    peers,
                    p2pPort = ActualBoundP2pPort,
                    message = connected
                        ? $"Tailscale mesh active ({selfIpv4}) — {onlineCount}/{peers.Count} peer(s) online."
                        : $"Tailscale detected ({backendState}). Sign in or connect Tailscale to discover mesh peers."
                };
            }
        }

        bool passiveConnected = !string.IsNullOrEmpty(passiveIpv4);
        string fallbackState = isolated
            ? "PortableIsolated"
            : (passiveConnected ? "RunningPassiveNic" : (!string.IsNullOrEmpty(tsExe) ? "StoppedOrUnavailable" : "NotInstalled"));

        return new
        {
            ok = true,
            installed = !string.IsNullOrEmpty(tsExe) || passiveConnected,
            cliAvailable = false,
            mode = "passive_nic_fallback",
            backendState = fallbackState,
            tailscaleConnected = passiveConnected,
            magicDnsSuffix = "",
            self = new
            {
                hostName = Environment.MachineName,
                dnsName = "",
                ipv4 = passiveIpv4,
                tailscaleIps = passiveIps,
                online = passiveConnected
            },
            peerCount = 0,
            onlinePeerCount = 0,
            peers = new List<TailscaleMeshPeerInfo>(),
            p2pPort = ActualBoundP2pPort,
            message = isolated
                ? "Portable Isolated Mode active — degraded cleanly to passive 100.64.0.0/10 NIC check."
                : (passiveConnected
                    ? $"Tailscale 100.64.0.0/10 adapter detected ({passiveIpv4}); CLI peer roster unavailable."
                    : "Tailscale CLI is not installed or running — using Zero-Tailscale Cloud Relay or local LAN.")
        };
    }

    public async Task<object> SendTaildropFileAsync(string peerTarget, string localFilePath)
    {
        string cleanPath = (localFilePath ?? "").Trim().Trim('"');
        string rawFileName = string.IsNullOrWhiteSpace(cleanPath) ? "" : Path.GetFileName(cleanPath);

        if (!TryNormalizeSafeTailscalePeerTarget(peerTarget, out string cleanPeer))
        {
            return new
            {
                ok = false,
                peerTarget = (peerTarget ?? "").Trim(),
                fileName = rawFileName,
                sizeBytes = 0L,
                message = "Specify a valid Tailscale peer hostname, MagicDNS name, or 100.x.y.z IP."
            };
        }

        if (string.IsNullOrWhiteSpace(cleanPath) || !File.Exists(cleanPath))
        {
            return new
            {
                ok = false,
                peerTarget = cleanPeer,
                fileName = rawFileName,
                sizeBytes = 0L,
                message = "Local file does not exist for Taildrop transfer."
            };
        }

        var fi = new FileInfo(cleanPath);
        string fileName = fi.Name;
        long sizeBytes = fi.Length;

        if (PcProfileManager.PortableIsolatedMode)
        {
            return new
            {
                ok = false,
                peerTarget = cleanPeer,
                fileName,
                sizeBytes,
                message = "Taildrop CLI transfers are disabled in Portable Isolated Mode."
            };
        }

        string? tsExe = ResolveTailscaleExe();
        if (string.IsNullOrEmpty(tsExe))
        {
            return new
            {
                ok = false,
                peerTarget = cleanPeer,
                fileName,
                sizeBytes,
                message = "tailscale.exe was not found on this PC. Install Tailscale from System Setup first."
            };
        }

        var res = await _runner.RunProcessAsync(
            tsExe,
            new[] { "file", "cp", cleanPath, $"{cleanPeer}:" },
            timeoutMs: 120000,
            logActivity: true,
            logTitle: $"Taildrop Send ({fileName})");

        double sizeMb = sizeBytes / (1024.0 * 1024.0);
        string msg = res.Ok
            ? $"Sent '{fileName}' ({sizeMb:0.00} MB) to {cleanPeer} via encrypted Taildrop!"
            : $"Taildrop transfer to {cleanPeer} failed: {ProcessRunner.SanitizeSingleLine(res.Combined, 200)}";

        _runner.Log("Tailscale Taildrop", msg, res.Combined, !res.Ok);
        LiveEventBus.Emit(
            category: res.Ok ? "action_applied" : "error_warning",
            title: res.Ok ? $"Taildrop Sent: {fileName}" : $"Taildrop Failed: {fileName}",
            summary: msg,
            severity: res.Ok ? "success" : "warn",
            afterValue: cleanPeer,
            refreshTargets: new[] { "party" },
            source: "Tailscale Mesh");

        return new
        {
            ok = res.Ok,
            peerTarget = cleanPeer,
            fileName,
            sizeBytes,
            message = msg
        };
    }

    public async Task<object> ReceiveTaildropFilesAsync(string? destinationDir = null)
    {
        string targetDir = string.IsNullOrWhiteSpace(destinationDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Taildrop")
            : destinationDir.Trim().Trim('"');

        try
        {
            targetDir = Path.GetFullPath(targetDir);
        }
        catch
        {
            return new
            {
                ok = false,
                destinationDir = targetDir,
                files = Array.Empty<object>(),
                message = "Invalid Taildrop destination directory path."
            };
        }

        if (PcProfileManager.PortableIsolatedMode)
        {
            return new
            {
                ok = false,
                destinationDir = targetDir,
                files = Array.Empty<object>(),
                message = "Taildrop CLI receive is disabled in Portable Isolated Mode."
            };
        }

        try
        {
            Directory.CreateDirectory(targetDir);
        }
        catch (Exception ex)
        {
            return new
            {
                ok = false,
                destinationDir = targetDir,
                files = Array.Empty<object>(),
                message = $"Could not create Taildrop folder: {ex.Message}"
            };
        }

        static List<object> ListDirectoryFiles(string dir)
        {
            var items = new List<object>();
            try
            {
                if (!Directory.Exists(dir)) return items;
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                             .OrderByDescending(x => x.LastWriteTimeUtc)
                             .Take(250))
                {
                    items.Add(new
                    {
                        fileName = f.Name,
                        fullPath = f.FullName,
                        sizeBytes = f.Length,
                        lastModifiedUtc = f.LastWriteTimeUtc.ToString("o")
                    });
                }
            }
            catch { }
            return items;
        }

        string? tsExe = ResolveTailscaleExe();
        if (string.IsNullOrEmpty(tsExe))
        {
            return new
            {
                ok = false,
                destinationDir = targetDir,
                files = ListDirectoryFiles(targetDir),
                message = "tailscale.exe was not found on this PC. Install Tailscale from System Setup first."
            };
        }

        var res = await _runner.RunProcessAsync(
            tsExe,
            new[] { "file", "get", targetDir },
            timeoutMs: 60000,
            logActivity: true,
            logTitle: "Taildrop Receive");

        var files = ListDirectoryFiles(targetDir);
        string msg = res.Ok
            ? $"Taildrop inbox synced to '{targetDir}' ({files.Count} file(s) in folder)."
            : $"Taildrop receive returned exit {res.ExitCode}: {ProcessRunner.SanitizeSingleLine(res.Combined, 200)}";

        _runner.Log("Tailscale Taildrop", msg, res.Combined, !res.Ok);
        LiveEventBus.Emit(
            category: res.Ok ? "download_finished" : "error_warning",
            title: res.Ok ? "Taildrop Files Received" : "Taildrop Receive Failed",
            summary: msg,
            severity: res.Ok ? "success" : "warn",
            afterValue: $"{files.Count} file(s)",
            refreshTargets: new[] { "party" },
            source: "Tailscale Mesh");

        return new
        {
            ok = res.Ok,
            destinationDir = targetDir,
            files,
            message = msg
        };
    }

    public async Task<object> PingTailscalePeerAsync(string peerTarget)
    {
        if (!TryNormalizeSafeTailscalePeerTarget(peerTarget, out string cleanPeer))
        {
            return new
            {
                ok = false,
                peerTarget = (peerTarget ?? "").Trim(),
                latencyMs = 0.0,
                connectionMode = "invalid",
                via = "",
                relayCode = "",
                output = "",
                message = "Specify a valid Tailscale peer hostname, MagicDNS name, or 100.x.y.z IP."
            };
        }

        if (PcProfileManager.PortableIsolatedMode)
        {
            return new
            {
                ok = false,
                peerTarget = cleanPeer,
                latencyMs = 0.0,
                connectionMode = "isolated",
                via = "",
                relayCode = "",
                output = "",
                message = "Tailscale CLI ping is disabled in Portable Isolated Mode."
            };
        }

        string? tsExe = ResolveTailscaleExe();
        if (string.IsNullOrEmpty(tsExe))
        {
            return new
            {
                ok = false,
                peerTarget = cleanPeer,
                latencyMs = 0.0,
                connectionMode = "unavailable",
                via = "",
                relayCode = "",
                output = "",
                message = "tailscale.exe was not found on this PC."
            };
        }

        var res = await _runner.RunProcessAsync(
            tsExe,
            new[] { "ping", "--c", "1", "--timeout", "3s", cleanPeer },
            timeoutMs: 5500,
            logActivity: false);

        string combined = ProcessRunner.SanitizeSingleLine(res.Combined, 260);
        bool pong = combined.Contains("pong from", StringComparison.OrdinalIgnoreCase);

        double latencyMs = 0.0;
        var latMatch = Regex.Match(combined, @"\bin\s+([0-9]+(?:\.[0-9]+)?)\s*(µs|us|ms|s)\b", RegexOptions.IgnoreCase);
        if (latMatch.Success && double.TryParse(latMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
        {
            string unit = latMatch.Groups[2].Value.ToLowerInvariant();
            latencyMs = unit switch
            {
                "µs" or "us" => Math.Round(val / 1000.0, 2),
                "s" => Math.Round(val * 1000.0, 1),
                _ => Math.Round(val, 2)
            };
        }

        string via = "";
        string relayCode = "";
        var viaMatch = Regex.Match(combined, @"\bvia\s+([^\s]+)", RegexOptions.IgnoreCase);
        if (viaMatch.Success)
        {
            via = viaMatch.Groups[1].Value.Trim();
            var derpMatch = Regex.Match(via, @"^DERP\(([^)]+)\)$", RegexOptions.IgnoreCase);
            if (derpMatch.Success)
                relayCode = derpMatch.Groups[1].Value.Trim();
        }

        bool ok = res.Ok && (pong || !combined.Contains("timed out", StringComparison.OrdinalIgnoreCase));
        string mode = !ok
            ? "unreachable"
            : (!string.IsNullOrEmpty(relayCode) || via.StartsWith("DERP", StringComparison.OrdinalIgnoreCase)
                ? "derp_relay"
                : "direct_p2p");

        return new
        {
            ok,
            peerTarget = cleanPeer,
            latencyMs,
            connectionMode = mode,
            via,
            relayCode,
            output = combined,
            message = ok
                ? (string.IsNullOrEmpty(combined) ? $"Reached {cleanPeer} ({mode})." : combined)
                : (string.IsNullOrEmpty(combined) ? $"Ping to {cleanPeer} timed out." : combined)
        };
    }

    public async Task<object> ConfigureTailscaleServeAsync(bool enable, int? localPort = null)
    {
        int port = localPort is >= 1 and <= 65535
            ? localPort.Value
            : (ActualBoundP2pPort > 0 ? ActualBoundP2pPort : 47890);

        if (PcProfileManager.PortableIsolatedMode)
        {
            return new
            {
                ok = false,
                enabled = false,
                localPort = port,
                output = "",
                message = "Tailscale Serve configuration is disabled in Portable Isolated Mode."
            };
        }

        string? tsExe = ResolveTailscaleExe();
        if (string.IsNullOrEmpty(tsExe))
        {
            return new
            {
                ok = false,
                enabled = false,
                localPort = port,
                output = "",
                message = "tailscale.exe was not found on this PC. Install Tailscale from System Setup first."
            };
        }

        string[] args = enable
            ? new[] { "serve", "--bg", port.ToString(CultureInfo.InvariantCulture) }
            : new[] { "serve", "reset" };

        var res = await _runner.RunProcessAsync(
            tsExe,
            args,
            timeoutMs: 12000,
            logActivity: true,
            logTitle: enable ? $"Tailscale Serve (:{port})" : "Tailscale Serve Reset");

        string cleanOut = ProcessRunner.SanitizeSingleLine(res.Combined, 260);
        string msg = res.Ok
            ? (enable
                ? $"Tailscale Serve enabled in background for local port :{port}."
                : "Tailscale Serve configuration reset.")
            : $"Tailscale Serve command failed: {(string.IsNullOrEmpty(cleanOut) ? $"exit code {res.ExitCode}" : cleanOut)}";

        _runner.Log("Tailscale Serve", msg, res.Combined, !res.Ok);
        LiveEventBus.Emit(
            category: res.Ok ? "action_applied" : "error_warning",
            title: res.Ok
                ? (enable ? $"Tailscale Serve Enabled (:{port})" : "Tailscale Serve Reset")
                : "Tailscale Serve Failed",
            summary: msg,
            severity: res.Ok ? "success" : "warn",
            afterValue: enable ? $":{port}" : "Off",
            refreshTargets: new[] { "party" },
            source: "Tailscale Mesh");

        return new
        {
            ok = res.Ok,
            enabled = enable && res.Ok,
            localPort = port,
            output = cleanOut,
            message = msg
        };
    }

    private static string FormatSec(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        StopRelaySockets();
        try
        {
            using var stopCts = new CancellationTokenSource(1200);
            _p2pServer?.StopAsync(stopCts.Token).GetAwaiter().GetResult();
        }
        catch { }
    }
}
