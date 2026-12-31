using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using MonoTorrent;
using MonoTorrent.Client;

namespace UltimateControlCenter.Services;

#region Wave 3 DTOs — Co-Op Mod / Turkish Patch / Save Packs, Sequential Swarm & WDSI

public sealed class CoopPackFileEntry
{
    public string RelativePath { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed class CoopPackManifest
{
    public int Schema { get; set; } = 1;
    public string PackId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Kind { get; set; } = "coop_mod"; // coop_mod | turkish_patch | config_preset | save_bundle
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string CreatedAtUtc { get; set; } = DateTime.UtcNow.ToString("O");
    public List<CoopPackFileEntry> Files { get; set; } = new();
}

public sealed class InstalledCoopPackRecord
{
    public string PackId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string TargetGameDir { get; set; } = "";
    public string BackupDir { get; set; } = "";
    public int FileCount { get; set; }
    public string InstalledAtIso { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    public bool RolledBack { get; set; }
    public List<string> OverwrittenRelativePaths { get; set; } = new();
    public List<string> NewlyCreatedRelativePaths { get; set; } = new();
}

public sealed class CoopPackCreateRequest
{
    public string GameName { get; set; } = "";
    public string? GameDir { get; set; }
    public string Kind { get; set; } = "coop_mod"; // coop_mod | turkish_patch | config_preset | save_bundle
    public string? Title { get; set; }
    public List<string>? ExplicitRelativePaths { get; set; }
    public bool UploadToCloudRelay { get; set; } = true;
    public string? PeerX25519PublicKeyBase64 { get; set; }
}

#endregion

/// <summary>
/// Wave 3 (v10.23.0):
/// 1) Sequential Private MonoTorrent Piece Streamer (zero-DHT room-scoped swarm -> HTTP 206 Range straight into mpv &lt;40ms sync),
/// 2) 1-Click AES-256-GCM Encrypted Co-Op Mod / Turkish Patch / Config / Save Pack Builder &amp; Installer (ucc-pack://) with automatic backup &amp; rollback,
/// 3) Microsoft Defender file submission manifest.
/// </summary>
public sealed partial class Wave3PartyPacksAndStreamingService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient SharedRelayHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

    private readonly ProcessRunner _runner;
    private readonly CloudPartyAndSyncService _cloudParty;
    private readonly FriendsAndPartyService _friendsParty;
    private readonly TasteDiscoveryAndSpaceService? _tasteSpace;
    private readonly string _ccDir;
    private readonly string _installedPacksPath;
    private readonly Lock _packsLock = new();

    private readonly SemaphoreSlim _engineGate = new(1, 1);
    private ClientEngine? _privateEngine;
    private int _privateListenPort;
    private int _localWebPort;
    private string _localSessionToken = "";

    private sealed class ActiveSequentialStreamSession
    {
        public string SessionId { get; init; } = "";
        public string Title { get; init; } = "";
        public string InfoHash { get; init; } = "";
        public bool IsHostSeeder { get; init; }
        public TorrentManager Manager { get; init; } = null!;
        public ITorrentManagerFile VideoFile { get; init; } = null!;
        public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    }

    private readonly ConcurrentDictionary<string, ActiveSequentialStreamSession> _streamSessions = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _swarmAnnounceCts;
    private string _cachedExternalWanIp = "";
    private DateTime _cachedExternalWanIpUtc = DateTime.MinValue;

    public Wave3PartyPacksAndStreamingService(
        ProcessRunner runner,
        CloudPartyAndSyncService cloudParty,
        FriendsAndPartyService friendsParty,
        TasteDiscoveryAndSpaceService? tasteSpace = null)
    {
        _runner = runner;
        _cloudParty = cloudParty;
        _friendsParty = friendsParty;
        _friendsParty.SharingStopped += RequestStreamStop;
        _tasteSpace = tasteSpace;
        _ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(_ccDir);
        _installedPacksPath = Path.Combine(_ccDir, "installed-coop-packs.json");
    }

    public void AttachLocalLoopbackContext(int port, string sessionToken)
    {
        _localWebPort = port;
        _localSessionToken = sessionToken;
    }

    // =========================================================================
    // 1. SEQUENTIAL PRIVATE MONOTORRENT WATCH-PARTY PIECE STREAMER -> MPV
    // =========================================================================
    private async Task<ClientEngine> EnsurePrivateStreamEngineAsync()
    {
        if (_privateEngine != null) return _privateEngine;
        await _engineGate.WaitAsync();
        try
        {
            if (_privateEngine != null) return _privateEngine;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                _privateListenPort = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }
            string cacheDir = Path.Combine(_ccDir, "party-monotorrent-cache");
            Directory.CreateDirectory(cacheDir);
            var settings = new EngineSettingsBuilder
            {
                CacheDirectory = cacheDir,
                ListenEndPoints = new Dictionary<string, IPEndPoint>
                {
                    ["ipv4"] = new IPEndPoint(IPAddress.Any, _privateListenPort)
                },
                AllowPortForwarding = false,
                AllowLocalPeerDiscovery = false,
                AutoSaveLoadDhtCache = false,
                AutoSaveLoadFastResume = true,
                MaximumConnections = 80,
                DiskCacheBytes = 32 * 1024 * 1024
            }.ToSettings();
            _privateEngine = new ClientEngine(settings);
            return _privateEngine;
        }
        finally
        {
            _engineGate.Release();
        }
    }

    private async Task<string> ResolveExternalWanIpv4Async(CancellationToken ct = default)
    {
        if (PcProfileManager.PortableIsolatedMode) return "";
        if (!string.IsNullOrEmpty(_cachedExternalWanIp) && (DateTime.UtcNow - _cachedExternalWanIpUtc).TotalMinutes < 5)
            return _cachedExternalWanIp;

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(2.5));
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://1.1.1.1/cdn-cgi/trace");
            using var resp = await SharedRelayHttp.SendAsync(req, cts.Token);
            if (resp.IsSuccessStatusCode)
            {
                string trace = await resp.Content.ReadAsStringAsync(cts.Token);
                foreach (var rawLine in trace.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    string line = rawLine.Trim();
                    if (!line.StartsWith("ip=", StringComparison.OrdinalIgnoreCase)) continue;
                    string candidate = line[3..].Trim();
                    if (IPAddress.TryParse(candidate, out var parsed)
                        && (parsed.AddressFamily == AddressFamily.InterNetwork || parsed.AddressFamily == AddressFamily.InterNetworkV6)
                        && !IPAddress.IsLoopback(parsed))
                    {
                        _cachedExternalWanIp = parsed.ToString();
                        _cachedExternalWanIpUtc = DateTime.UtcNow;
                        return _cachedExternalWanIp;
                    }
                }
            }
        }
        catch { }
        return _cachedExternalWanIp;
    }

    private async Task<List<string>> CollectMySwarmEndpointsAsync(ClientEngine engine, CancellationToken ct = default)
    {
        var eps = new List<string>();
        int listenPort = _privateListenPort > 0 ? _privateListenPort : 55123;

        string wanIp = await ResolveExternalWanIpv4Async(ct);
        if (!string.IsNullOrWhiteSpace(wanIp))
        {
            string fmtHost = wanIp.Contains(':', StringComparison.Ordinal) ? $"[{wanIp}]" : wanIp;
            try
            {
                var mappedPorts = engine.PortMappings?.Created;
                if (mappedPorts != null)
                {
                    foreach (var m in mappedPorts)
                    {
                        if (m.PublicPort > 0)
                        {
                            string mappedEp = $"{fmtHost}:{m.PublicPort}";
                            if (!eps.Contains(mappedEp, StringComparer.OrdinalIgnoreCase))
                                eps.Add(mappedEp);
                        }
                    }
                }
            }
            catch { }

            string wanEp = $"{fmtHost}:{listenPort}";
            if (!eps.Contains(wanEp, StringComparer.OrdinalIgnoreCase))
                eps.Add(wanEp);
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
                    string ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                    string ep = $"{ip}:{listenPort}";
                    if (!eps.Contains(ep, StringComparer.OrdinalIgnoreCase)) eps.Add(ep);
                }
            }
        }
        catch { }
        return eps;
    }

    private readonly SemaphoreSlim _streamChange = new(1,1);
    private CancellationTokenSource? _inFlight;
    private volatile bool _streamDisposed;
    private (string Hash,string OfferId,string RoomId)? _hostedOffer;
    private FriendsAndPartyService.WatchStart? _pendingWatch;

    private async Task RetractOfferAsync()
    {
        if (_hostedOffer is not {} offer) return;
        _hostedOffer=null;
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            // Check before writing for older relays. Updated relays also check ownership atomically.
            var cfg=_cloudParty.GetRawConfig();
            if(cfg.RoomId!=offer.RoomId || !cfg.CloudRelayEnabled)return;
            using var state=await FetchRoomStateJsonAsync(cfg,limit.Token).ConfigureAwait(false);
            if(state==null) { _runner.Log("Watch Party","Could not confirm room offer removal. The relay is unavailable."); return; }
            if(!state.RootElement.TryGetProperty("torrentState",out var ts) || ts.ValueKind!=JsonValueKind.Object
                || !ts.TryGetProperty("offerId",out var id) || id.GetString()!=offer.OfferId
                || !ts.TryGetProperty("infoHash",out var hash) || hash.GetString()!=offer.Hash)return;
            using var cleared=await _cloudParty.ExchangePrivateSwarmPeersAsync(offer.Hash,new(),
                new {active=false,offerId=offer.OfferId,infoHash=offer.Hash},limit.Token,offer.RoomId).ConfigureAwait(false);
            if(cleared==null)_runner.Log("Watch Party","Room offer removal was not confirmed.");
        }
        catch(Exception ex) { _runner.Log("Watch Party","Room offer removal failed",ex.Message); }
    }

    private void RequestStreamStop() => _ = StopStreamsAsync();
    public async Task<object> StopStreamsAsync()
    {
        try { Volatile.Read(ref _inFlight)?.Cancel(); } catch(ObjectDisposedException) { }
        await _streamChange.WaitAsync().ConfigureAwait(false);
        try
        {
            await CloseEngineAsync().ConfigureAwait(false);
            return new {ok=true,message="Stopped stream transfers. Files kept."};
        }
        catch(Exception ex){return new {ok=false,message=ex.Message};}
        finally{ _streamChange.Release(); }
    }

    private async Task CloseEngineAsync()
    {
        var publishing=Interlocked.Exchange(ref _swarmAnnounceCts,null);
        publishing?.Cancel();
        publishing?.Dispose();
        _streamSessions.Clear();
        await RetractOfferAsync().ConfigureAwait(false);
        var engine=_privateEngine;
        if(engine==null)return;
        foreach(var manager in engine.Torrents.ToArray())
        {
            try { await manager.StopAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch(Exception ex) { _runner.Log("Watch Party","Stream stop",ex.Message); }
        }
        engine.Dispose();
        _privateEngine=null;
        _privateListenPort=0;
    }

    private async Task<object> BeginStreamAsync(Func<CancellationToken,Task<object>> begin,CancellationToken ct)
    {
        if(PcProfileManager.LocalOnly || _streamDisposed)
            return new {ok=false,message="Network streaming requires a desktop sharing session."};
        if(!await _streamChange.WaitAsync(0,ct))
            return new {ok=false,message="Another stream change is in progress."};
        bool clean=false;
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            if (_streamDisposed || _privateEngine!=null)
                return new {ok=false,message="Stop the existing stream first."};
            clean=true;
            Volatile.Write(ref _inFlight,lifetime);
            var result=await begin(lifetime.Token).ConfigureAwait(false);
            lifetime.Token.ThrowIfCancellationRequested();
            var response=JsonSerializer.SerializeToElement(result);
            if(response.TryGetProperty("ok",out var ok) && ok.ValueKind==JsonValueKind.True)clean=false;
            return result;
        }
        catch(OperationCanceledException) {return new {ok=false,message="Stream cancelled."};}
        catch(Exception ex){return new {ok=false,message=ex.Message};}
        finally
        {
            Volatile.Write(ref _inFlight,null);
            try
            {
                using var pending=_pendingWatch;
                _pendingWatch=null;
                if(clean)
                {
                    try {if(pending!=null)_friendsParty.CancelStreamWatch(pending);}
                    finally {await CloseEngineAsync().ConfigureAwait(false);}
                }
            }
            finally{ _streamChange.Release(); }
        }
    }

    public Task<object> HostPrivateSequentialWatchStreamAsync(string filePath, string? title = null, bool autoLaunchMpv = true, CancellationToken ct = default)
        => BeginStreamAsync(cancel=>HostStreamAsync(filePath,title,autoLaunchMpv,cancel),ct);

    private async Task<object> HostStreamAsync(string filePath,string? title,bool autoLaunchMpv,CancellationToken ct)
    {
        if(!_friendsParty.IsP2pServerRunning || !_friendsParty.GetP2pServerEnabled())
            return new {ok=false,message="Enable Room Server in Friends & Party before hosting."};
        string cleanPath = (filePath ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(cleanPath) || !VideoExtRx().IsMatch(cleanPath) || !File.Exists(cleanPath))
            return new { ok = false, message = "Select an existing local .mkv / .mp4 video file to host Sequential Private Torrent Streaming." };

        var roomId=_cloudParty.GetRawConfig().RoomId;
        var fi = new FileInfo(cleanPath);
        string displayTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(cleanPath) : title.Trim();
        int pieceLen = fi.Length > 4L * 1024 * 1024 * 1024 ? 2 * 1024 * 1024 : 1024 * 1024;

        var creator = new TorrentCreator(TorrentType.V1Only)
        {
            Private = true, // STRICTLY PRIVATE — zero public DHT leakage!
            PieceLength = pieceLen,
            CreatedBy = AppVersionInfo.UserAgent,
            Comment = "UCC Private Watch Party Sequential Swarm"
        };

        var bencoded = await creator.CreateAsync(new TorrentFileSource(cleanPath), ct);
        byte[] torrentBytes = bencoded.Encode();
        var torrent = await Torrent.LoadAsync(torrentBytes);
        string infoHash = torrent.InfoHashes.V1OrV2.ToHex().ToLowerInvariant();
        const int InlineTorrentMaxBytes = 180 * 1024;
        string torrentB64 = torrentBytes.Length <= InlineTorrentMaxBytes ? Convert.ToBase64String(torrentBytes) : "";
        string tmetaPackId = "";

        if (torrentBytes.Length > InlineTorrentMaxBytes)
        {
            string infoHash16 = infoHash[..Math.Min(16, infoHash.Length)];
            string candidatePackId = $"tmeta_{infoHash16}";
            var cloudCfg = _cloudParty.GetRawConfig();
            string passphrase = !string.IsNullOrWhiteSpace(cloudCfg.EncryptionPassphrase)
                ? cloudCfg.EncryptionPassphrase
                : cloudCfg.RoomToken;
            if (!string.IsNullOrWhiteSpace(passphrase))
            {
                try
                {
                    string cipherMeta = CloudPartyAndSyncService.EncryptPayloadAesGcm(torrentBytes, passphrase);
                    var upMeta = await _cloudParty.UploadEncryptedPackToRelayAsync(
                        candidatePackId,
                        cipherMeta,
                        new
                        {
                            kind = "torrent_meta",
                            infoHash,
                            title = displayTitle,
                            rawBytes = torrentBytes.Length
                        },
                        ct);
                    if (upMeta.Ok)
                        tmetaPackId = candidatePackId;
                }
                catch { }
            }
        }

        ct.ThrowIfCancellationRequested();
        if(!_friendsParty.IsP2pServerRunning || !_friendsParty.GetP2pServerEnabled())
            return new {ok=false,message="Sharing has stopped."};
        var engine = await EnsurePrivateStreamEngineAsync();
        var existing = engine.Torrents.FirstOrDefault(t => t.InfoHashes == torrent.InfoHashes);
        if (existing != null)
        {
            try { await existing.StopAsync(); await engine.RemoveAsync(existing); } catch { }
        }

        var tSettings = new TorrentSettingsBuilder
        {
            CreateContainingDirectory = false,
            AllowDht = false,
            AllowPeerExchange = true,
            MaximumConnections = 40,
            UploadSlots = 16
        }.ToSettings();

        var mgr = await engine.AddAsync(torrent, Path.GetDirectoryName(cleanPath)!, tSettings);
        await mgr.StartAsync();

        string sessionId = "seq_" + infoHash[..Math.Min(12, infoHash.Length)];
        var videoFile = mgr.Files.OrderByDescending(f => f.Length).First();
        _streamSessions[sessionId] = new ActiveSequentialStreamSession
        {
            SessionId = sessionId,
            Title = displayTitle,
            InfoHash = infoHash,
            IsHostSeeder = true,
            Manager = mgr,
            VideoFile = videoFile
        };

        var myEndpoints = await CollectMySwarmEndpointsAsync(engine, ct);
        string magnetUri = $"magnet:?xt=urn:btih:{infoHash}&dn={Uri.EscapeDataString(displayTitle)}";
        string offerId=Guid.NewGuid().ToString("N");
        var torrentMeta = new
        {
            active = true,
            offerId,
            title = displayTitle,
            infoHash,
            magnetUri,
            torrentB64,
            tmetaPackId,
            fileSizeBytes = fi.Length,
            hostNickname = Environment.UserName,
            serverTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        object? hostRes = null;
        if (autoLaunchMpv)
        {
            ct.ThrowIfCancellationRequested();
            _pendingWatch=new FriendsAndPartyService.WatchStart();
            hostRes = await _friendsParty.StartStreamWatchAsync(cleanPath,_pendingWatch,ct);
            var response=JsonSerializer.SerializeToElement(hostRes);
            if (!response.TryGetProperty("ok",out var ok) || ok.ValueKind!=JsonValueKind.True ||
                !response.TryGetProperty("launchedMpv",out var mpv) || mpv.ValueKind!=JsonValueKind.True)
                return new {ok=false,message="Playback was not confirmed. Closed the stream.",hostWatchParty=hostRes};
        }

        ct.ThrowIfCancellationRequested();
        if(_cloudParty.GetRawConfig().RoomId!=roomId)return new {ok=false,message="Room changed. Stream cancelled."};
        _hostedOffer=(infoHash,offerId,roomId);
        using var published=await _cloudParty.ExchangePrivateSwarmPeersAsync(infoHash,myEndpoints,torrentMeta,ct,roomId);
        ct.ThrowIfCancellationRequested();
        StartBackgroundSwarmRefreshLoop(infoHash,mgr,engine,roomId);
        return new
        {
            ok = true,
            roomConfirmed=published!=null,
            sessionId,
            infoHash,
            magnetUri,
            tmetaPackId,
            hasEmbeddedMetadata = !string.IsNullOrEmpty(torrentB64) || !string.IsNullOrEmpty(tmetaPackId),
            endpoints = myEndpoints,
            fileSizeMb = Math.Round(fi.Length / (1024.0 * 1024.0), 1),
            hostWatchParty = hostRes,
            message = published==null ? "Local stream started. The relay did not confirm the room offer." : $"Sharing '{displayTitle}' in this session. Reachability depends on your network."
        };
    }

    private async Task<byte[]?> TryFetchRemoteTorrentMetadataPackAsync(string infoHash, string? explicitPackId, CancellationToken ct)
    {
        string cleanHash = NonHexRx().Replace(infoHash ?? "", "").ToLowerInvariant();
        string packId = !string.IsNullOrWhiteSpace(explicitPackId)
            ? explicitPackId.Trim()
            : (cleanHash.Length >= 16 ? $"tmeta_{cleanHash[..16]}" : "");
        if (string.IsNullOrWhiteSpace(packId)) return null;

        try
        {
            var cloudCfg = _cloudParty.GetRawConfig();
            if (string.IsNullOrWhiteSpace(cloudCfg.RoomId) || string.IsNullOrWhiteSpace(cloudCfg.RoomToken))
                return null;

            var dl = await _cloudParty.DownloadEncryptedPackFromRelayAsync(null, cloudCfg.RoomId, packId, cloudCfg.RoomToken, ct);
            if (!dl.Ok || string.IsNullOrWhiteSpace(dl.CipherPayload))
                return null;

            string primaryPass = !string.IsNullOrWhiteSpace(cloudCfg.EncryptionPassphrase)
                ? cloudCfg.EncryptionPassphrase
                : cloudCfg.RoomToken;

            foreach (var pass in new[] { primaryPass, cloudCfg.RoomToken }.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal))
            {
                try
                {
                    byte[] decrypted = CloudPartyAndSyncService.DecryptPayloadAesGcm(dl.CipherPayload, pass);
                    if (decrypted.Length > 32) return decrypted;
                }
                catch { }
            }

            try
            {
                byte[] rawB64 = Convert.FromBase64String(dl.CipherPayload);
                if (rawB64.Length > 32) return rawB64;
            }
            catch { }
        }
        catch { }
        return null;
    }

    public Task<object> JoinSequentialTorrentWatchStreamAsync(string? magnetOrTorrentB64 = null, bool autoLaunchMpv = true, CancellationToken ct = default)
        => BeginStreamAsync(cancel=>JoinStreamAsync(magnetOrTorrentB64,autoLaunchMpv,cancel),ct);

    private async Task<object> JoinStreamAsync(string? magnetOrTorrentB64,bool autoLaunchMpv,CancellationToken ct)
    {

        string input = (magnetOrTorrentB64 ?? "").Trim();
        string infoHash = "";
        string tmetaPackId = "";
        string title = "Watch Party Stream";
        byte[]? torrentBytes = null;
        var remoteEndpoints = new List<string>();

        // 1. If blank, pull active room torrentState + swarm peers from ucc.zuhal.dev
        if (string.IsNullOrWhiteSpace(input))
        {
            var cfg = _cloudParty.GetRawConfig();
            using var snapResp = await FetchRoomStateJsonAsync(cfg, ct);
            if (snapResp == null || !snapResp.RootElement.TryGetProperty("torrentState", out var ts) || ts.ValueKind != JsonValueKind.Object
                || !ts.TryGetProperty("active",out var active) || active.ValueKind!=JsonValueKind.True)
                return new {ok=false,message="No active room stream is available."};
            {
                infoHash = ts.TryGetProperty("infoHash", out var ih) ? (ih.GetString() ?? "") : "";
                title = ts.TryGetProperty("title", out var ti) ? (ti.GetString() ?? title) : title;
                tmetaPackId = ts.TryGetProperty("tmetaPackId", out var tp) ? (tp.GetString() ?? "") : "";
                string b64 = ts.TryGetProperty("torrentB64", out var tb) ? (tb.GetString() ?? "") : "";
                if (!string.IsNullOrWhiteSpace(b64))
                {
                    try { torrentBytes = Convert.FromBase64String(b64); } catch { }
                }
                if (torrentBytes == null && ts.TryGetProperty("magnetUri", out var mu))
                    input = mu.GetString() ?? "";
            }
        }
        else if (!input.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) && !File.Exists(input))
        {
            try { torrentBytes = Convert.FromBase64String(input); } catch { }
        }

        if (torrentBytes == null && string.IsNullOrWhiteSpace(infoHash) && input.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)
            && MagnetLink.TryParse(input, out var preParsedMagnet))
        {
            infoHash = preParsedMagnet.InfoHashes.V1OrV2.ToHex().ToLowerInvariant();
        }

        // Fetch large (>180 KB) .torrent metadata from the room's encrypted pack endpoint (/api/pack/<roomId>/tmeta_<infoHash16>) before starting MonoTorrent!
        if (torrentBytes == null && (!string.IsNullOrWhiteSpace(tmetaPackId) || infoHash.Length >= 16))
        {
            torrentBytes = await TryFetchRemoteTorrentMetadataPackAsync(infoHash, tmetaPackId, ct);
        }

        Torrent? metadata = torrentBytes!=null ? await Torrent.LoadAsync(torrentBytes) :
            input.EndsWith(".torrent",StringComparison.OrdinalIgnoreCase) && File.Exists(input)?await Torrent.LoadAsync(input):null;
        if (metadata!=null && !metadata.Files.Any(f=>VideoExtRx().IsMatch(f.Path)))
            return new {ok=false,message="This stream contains no playable video."};
        MagnetLink? link=null;
        if (metadata==null && (!input.StartsWith("magnet:",StringComparison.OrdinalIgnoreCase) || !MagnetLink.TryParse(input,out link)))
            return new {ok=false,message="No playable stream was found. Check the room or choose a valid torrent."};
        string resolvedHash=(metadata?.InfoHashes??link!.InfoHashes).V1OrV2.ToHex().ToLowerInvariant();
        if (infoHash.Length!=0 && !string.Equals(infoHash,resolvedHash,StringComparison.OrdinalIgnoreCase))
            return new {ok=false,message="The file does not match the selected stream."};
        infoHash=resolvedHash;
        title=metadata?.Name??link?.Name??title;
        ct.ThrowIfCancellationRequested();
        string stageDir=Path.Combine(_ccDir,"party-stream-staging");
        Directory.CreateDirectory(stageDir);
        var tSettings=new TorrentSettingsBuilder
        {
            CreateContainingDirectory=true, AllowDht=false, AllowPeerExchange=false, MaximumConnections=60
        }.ToSettings();
        var engine=await EnsurePrivateStreamEngineAsync();
        var myEndpoints=await CollectMySwarmEndpointsAsync(engine,ct);
        TorrentManager mgr=metadata!=null ? await engine.AddAsync(metadata,stageDir,tSettings)
            : await engine.AddAsync(link!,stageDir,tSettings);

        if (!string.IsNullOrWhiteSpace(infoHash))
        {
            using var swarmDoc = await _cloudParty.ExchangePrivateSwarmPeersAsync(infoHash, myEndpoints, null, ct);
            if (swarmDoc != null && swarmDoc.RootElement.TryGetProperty("peers", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pArr.EnumerateArray())
                {
                    if (p.TryGetProperty("endpoints", out var epArr) && epArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var e in epArr.EnumerateArray())
                        {
                            string epStr = e.GetString() ?? "";
                            if (!string.IsNullOrWhiteSpace(epStr)) remoteEndpoints.Add(epStr);
                        }
                    }
                }
            }
        }

        // PrioritizeStreamProvider is enabled automatically whenever StreamProvider.CreateStreamAsync is called!
        await mgr.StartAsync();
        await InjectPeersIntoManagerAsync(mgr, remoteEndpoints);
        StartBackgroundSwarmRefreshLoop(infoHash, mgr, engine);

        // Wait up to 12s for metadata if joined via bare magnet
        var sw = Stopwatch.StartNew();
        while (!mgr.HasMetadata && sw.Elapsed.TotalSeconds < 12 && !ct.IsCancellationRequested)
            await Task.Delay(250, ct);

        if (!mgr.HasMetadata || mgr.Files.Count == 0)
            return new { ok = false, infoHash, message = "Waiting for torrent metadata from swarm peers — keep room open and retry in a few seconds." };

        if (!mgr.Files.Any(f=>VideoExtRx().IsMatch(f.Path)))
            return new {ok=false,message="Stream contains no playable video."};
        var videoFile = mgr.Files
            .OrderByDescending(f => VideoExtRx().IsMatch(f.Path) ? 1 : 0)
            .ThenByDescending(f => f.Length)
            .First();

        for (int i = 0; i < mgr.Files.Count; i++)
        {
            var f = mgr.Files[i];
            await mgr.SetFilePriorityAsync(f, ReferenceEquals(f, videoFile) ? Priority.Highest : Priority.DoNotDownload);
        }

        string sessionId = "seq_" + infoHash[..Math.Min(12, infoHash.Length)];
        _streamSessions[sessionId] = new ActiveSequentialStreamSession
        {
            SessionId = sessionId,
            Title = title,
            InfoHash = infoHash,
            IsHostSeeder = false,
            Manager = mgr,
            VideoFile = videoFile
        };

        string streamUrl = $"http://127.0.0.1:{_localWebPort}/api/party/torrent-stream/{sessionId}?token={Uri.EscapeDataString(_localSessionToken)}";
        bool launchedMpv = false;
        if (autoLaunchMpv && !PcProfileManager.PortableIsolatedMode)
        {
            ct.ThrowIfCancellationRequested();
            launchedMpv = TryLaunchSequentialMpv(streamUrl, title);
            if(!launchedMpv)return new {ok=false,message="mpv did not launch. Stream stopped."};
        }

        return new
        {
            ok = true,
            sessionId,
            infoHash,
            title,
            streamUrl,
            launchedMpv,
            connectedPeerEndpoints = remoteEndpoints.Count,
            videoFileName = Path.GetFileName(videoFile.Path),
            videoSizeMb = Math.Round(videoFile.Length / (1024.0 * 1024.0), 1),
            message = launchedMpv
                ? $"Streaming '{title}' to mpv. Check synchronization during playback."
                : $"Sequential MonoTorrent HTTP Range stream ready at {streamUrl}!"
        };
    }

    private bool TryLaunchSequentialMpv(string streamUrl, string title)
    {
        try
        {
            string mpvExe = UniversalPlatformResolver.ResolveToolExe("mpv", PcProfileManager.Current.MpvExe);
            if (string.IsNullOrWhiteSpace(mpvExe) || !File.Exists(mpvExe))
            {
                string legacyMpv = Path.Combine(ProcessRunner.GameToolsDir, @"mpv\mpv.exe");
                mpvExe = File.Exists(legacyMpv) ? legacyMpv : "";
            }
            if (string.IsNullOrWhiteSpace(mpvExe))
                return false;

            var psi = new ProcessStartInfo
            {
                FileName = mpvExe,
                Arguments = $"{CinemaAndSystemService.PartyOptions(null)} --force-window=immediate --title=\"{title.Replace("\"", "'")} (UCC Sequential Watch Party)\" --input-ipc-server=\\\\.\\pipe\\ucc-mpv-party --cache=yes --demuxer-max-bytes=150MiB \"{streamUrl}\"",
                UseShellExecute = false,
                CreateNoWindow = false
            };
            Process.Start(psi);
            return true;
        }
        catch { return false; }
    }

    public async Task ServeSequentialTorrentHttpRangeAsync(HttpContext ctx, string sessionId)
    {
        if (!_streamSessions.TryGetValue(sessionId ?? "", out var sess) || sess.Manager.StreamProvider == null)
        {
            ctx.Response.StatusCode = 404;
            await ctx.Response.WriteAsync("Sequential torrent session not found.");
            return;
        }

        long totalLen = sess.VideoFile.Length;
        string ext = Path.GetExtension(sess.VideoFile.Path).ToLowerInvariant();
        string mime = ext switch
        {
            ".mp4" or ".m4v" => "video/mp4",
            ".webm" => "video/webm",
            ".avi" => "video/x-msvideo",
            _ => "video/x-matroska"
        };

        long start = 0;
        long end = totalLen - 1;
        bool isRange = false;

        string rangeHdr = ctx.Request.Headers.Range.ToString();
        if (!string.IsNullOrWhiteSpace(rangeHdr) && rangeHdr.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var m = HttpByteRangeRx().Match(rangeHdr);
            if (m.Success)
            {
                isRange = true;
                if (long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long s)) start = s;
                if (long.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long e) && e < totalLen) end = e;
            }
        }

        start = Math.Clamp(start, 0, Math.Max(0, totalLen - 1));
        end = Math.Clamp(end, start, Math.Max(0, totalLen - 1));
        long contentLen = (end - start) + 1;

        ctx.Response.Headers.AcceptRanges = "bytes";
        ctx.Response.ContentType = mime;
        ctx.Response.ContentLength = contentLen;
        if (isRange)
        {
            ctx.Response.StatusCode = StatusCodes.Status206PartialContent;
            ctx.Response.Headers.ContentRange = $"bytes {start}-{end}/{totalLen}";
        }
        else
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
        }

        if (HttpMethods.IsHead(ctx.Request.Method)) return;

        await using var pieceStream = await sess.Manager.StreamProvider.CreateStreamAsync(sess.VideoFile, prebuffer: false, ctx.RequestAborted);
        if (start > 0) pieceStream.Seek(start, SeekOrigin.Begin);

        byte[] buf = new byte[131072];
        long remaining = contentLen;
        while (remaining > 0 && !ctx.RequestAborted.IsCancellationRequested)
        {
            int toRead = (int)Math.Min(buf.Length, remaining);
            int read = await pieceStream.ReadAsync(buf.AsMemory(0, toRead), ctx.RequestAborted);
            if (read <= 0) break;
            await ctx.Response.Body.WriteAsync(buf.AsMemory(0, read), ctx.RequestAborted);
            remaining -= read;
        }
    }

    public object GetSequentialStreamsStatus()
    {
        var list = _streamSessions.Values.Select(s => new
        {
            s.SessionId,
            s.Title,
            s.InfoHash,
            s.IsHostSeeder,
            state = s.Manager.State.ToString(),
            progressPct = Math.Round(s.Manager.Progress, 2),
            downloadRateKbps = Math.Round(s.Manager.Monitor.DownloadRate / 1024.0, 1),
            uploadRateKbps = Math.Round(s.Manager.Monitor.UploadRate / 1024.0, 1),
            peers = s.Manager.Peers.Seeds + s.Manager.Peers.Leechs
        }).ToList();
        return new { ok = true, running=_privateEngine!=null, sessions = list };
    }

    private static async Task InjectPeersIntoManagerAsync(TorrentManager mgr, IEnumerable<string> endpoints)
    {
        var peers = new List<PeerInfo>();
        foreach (var ep in endpoints.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string scheme = ep.StartsWith("[", StringComparison.Ordinal) ? "ipv6" : "ipv4";
            if (Uri.TryCreate($"{scheme}://{ep}", UriKind.Absolute, out var u))
                peers.Add(new PeerInfo(u));
        }
        if (peers.Count > 0)
        {
            try { await mgr.AddPeersAsync(peers); } catch { }
        }
    }

    private void StartBackgroundSwarmRefreshLoop(string infoHash, TorrentManager mgr, ClientEngine engine,string? expectedRoomId=null)
    {
        if (string.IsNullOrWhiteSpace(infoHash)) return;
        try { _swarmAnnounceCts?.Cancel(); } catch { }
        expectedRoomId??=_cloudParty.GetRawConfig().RoomId;
        var cts = new CancellationTokenSource();
        _swarmAnnounceCts = cts;
        var token=cts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested && mgr.State is not (TorrentState.Stopped or TorrentState.Error))
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(25), token);
                    var myEps = await CollectMySwarmEndpointsAsync(engine, token);
                    using var doc = await _cloudParty.ExchangePrivateSwarmPeersAsync(infoHash, myEps, null, token,expectedRoomId);
                    if (doc != null && doc.RootElement.TryGetProperty("peers", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
                    {
                        var remote = new List<string>();
                        foreach (var p in pArr.EnumerateArray())
                            if (p.TryGetProperty("endpoints", out var ea) && ea.ValueKind == JsonValueKind.Array)
                                foreach (var e in ea.EnumerateArray())
                                    if (!string.IsNullOrWhiteSpace(e.GetString())) remote.Add(e.GetString()!);
                        await InjectPeersIntoManagerAsync(mgr, remote);
                    }
                }
                catch { break; }
            }
        }, cts.Token);
    }

    private async Task<JsonDocument?> FetchRoomStateJsonAsync(CloudPartySyncConfig cfg, CancellationToken ct)
    {
        foreach (var baseUrl in _cloudParty.GetOrderedRelayBaseUrls(cfg))
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/room/{cfg.RoomId}/state");
                req.Headers.TryAddWithoutValidation("X-Room-Token", cfg.RoomToken);
                using var resp = await SharedRelayHttp.SendAsync(req, timeoutCts.Token);
                if (resp.IsSuccessStatusCode)
                    return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(timeoutCts.Token));
            }
            catch { }
        }
        return null;
    }

    // =========================================================================
    // 2. 1-CLICK ENCRYPTED CO-OP MOD / TURKISH PATCH / SAVE PACKS (ucc-pack://)
    // =========================================================================
    public static bool IsSafeRelativeGamePath(string? relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return false;
        string norm = relPath.Replace('/', '\\').Trim();
        if (norm.StartsWith('\\') || norm.Contains(':') || norm.Contains('\0')) return false;
        var segments = norm.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return false;
        foreach (var seg in segments)
        {
            if (seg is "." or ".." || seg.Equals(".ucc-pack-backups", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static byte[] BuildPackKeyAssociatedData(string? packId) =>
        string.IsNullOrWhiteSpace(packId)
            ? Array.Empty<byte>()
            : Encoding.UTF8.GetBytes("ucc-pack-key-v1:" + packId.Trim());

    public static string WrapPackKeyForPeerX25519(
        string packKey,
        ReadOnlySpan<byte> peerPublicKeySpki,
        string? packId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packKey);
        byte[] aad = BuildPackKeyAssociatedData(packId);
        return X25519ForwardSecrecyHelper.SealUtf8ToBase64Url(packKey, peerPublicKeySpki, aad);
    }

    public static string WrapPackKeyForPeerX25519(
        string packKey,
        string peerPublicKeyBase64,
        string? packId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(peerPublicKeyBase64);
        byte[] spki = X25519ForwardSecrecyHelper.DecodeBase64OrBase64Url(peerPublicKeyBase64.AsSpan().Trim());
        return WrapPackKeyForPeerX25519(packKey, spki, packId);
    }

    public static string UnwrapPackKeyFromPeerX25519(
        string wrappedKeyBase64Url,
        X25519DiffieHellman recipientPrivateKey,
        string? packId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wrappedKeyBase64Url);
        ArgumentNullException.ThrowIfNull(recipientPrivateKey);
        byte[] aad = BuildPackKeyAssociatedData(packId);
        return X25519ForwardSecrecyHelper.OpenBase64UrlToUtf8(wrappedKeyBase64Url, recipientPrivateKey, aad);
    }

    private string? ResolveInstalledGameDirectory(string gameName, string? explicitDir = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitDir) && Directory.Exists(explicitDir.Trim().Trim('"')))
            return Path.GetFullPath(explicitDir.Trim().Trim('"'));

        string wanted = NonAlnumRunRx().Replace((gameName ?? "").ToLowerInvariant(), "");
        if (wanted.Length < 2) return null;

        if (_tasteSpace == null) return null;
        foreach (var g in _tasteSpace.GetEnrichedGames(false))
        {
            if (!(g["isInstalled"]?.GetValue<bool>() ?? false)) continue;
            string nm = g["name"]?.GetValue<string>() ?? "";
            string norm = NonAlnumRunRx().Replace(nm.ToLowerInvariant(), "");
            if (norm == wanted || (wanted.Length >= 5 && norm.Contains(wanted, StringComparison.Ordinal)))
            {
                string dir = (g["dir"]?.GetValue<string>() ?? g["installDir"]?.GetValue<string>() ?? "").Trim().Trim('"');
                if (string.IsNullOrEmpty(dir))
                {
                    string exe = (g["exe"]?.GetValue<string>() ?? "").Trim().Trim('"');
                    if (!string.IsNullOrEmpty(exe)) dir = Path.GetDirectoryName(exe) ?? "";
                }
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    return Path.GetFullPath(dir);
            }
        }
        return null;
    }

    private static List<string> AutoDiscoverPackCandidateFiles(string gameDir, string kind)
    {
        var found = new List<string>();
        string k = (kind ?? "coop_mod").Trim().ToLowerInvariant();
        long maxPerFile = 18L * 1024 * 1024;
        long runningBytes = 0;
        long maxTotalBytes = 24L * 1024 * 1024;

        foreach (var fp in Directory.EnumerateFiles(gameDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(gameDir, fp).Replace('\\', '/');
            if (!IsSafeRelativeGamePath(rel)) continue;
            var fi = new FileInfo(fp);
            if (fi.Length <= 0 || fi.Length > maxPerFile) continue;

            string lowerRel = rel.ToLowerInvariant();
            string leaf = Path.GetFileName(fp).ToLowerInvariant();
            bool match = k switch
            {
                "turkish_patch" => lowerRel.Contains("turk") || lowerRel.Contains("tr_tr") || lowerRel.Contains("/tr/") ||
                                   leaf.Contains("turkce") || leaf.Contains("türkçe") ||
                                   ((lowerRel.Contains("localiz") || lowerRel.Contains("lang")) && LocalizationExtRx().IsMatch(leaf)),
                "config_preset" => ConfigPresetExtRx().IsMatch(leaf) || leaf is "dxgi.ini" or "reshadepreset.ini" or "optiscaler.ini",
                "save_bundle" => lowerRel.Contains("save") || lowerRel.Contains("profile/") || lowerRel.Contains("userdata/") || lowerRel.Contains("steam_settings/saves"),
                _ => lowerRel.StartsWith("seamlesscoop/") || lowerRel.StartsWith("steam_settings/") ||
                     lowerRel.StartsWith("bepinex/plugins/") || lowerRel.StartsWith("bepinex/config/") ||
                     lowerRel.Contains("onlinefix") || leaf is "onlinefix.ini" or "onlinefix64.dll" or "ersc.dll" or "ersc_settings.ini" or "dinput8.dll" or "winmm.dll" or "version.dll" ||
                     leaf.EndsWith(".asi", StringComparison.Ordinal)
            };

            if (match)
            {
                if (runningBytes + fi.Length > maxTotalBytes) break;
                runningBytes += fi.Length;
                found.Add(rel);
            }
        }
        return found;
    }

    public async Task<object> CreateAndShareCoopPackAsync(CoopPackCreateRequest req, CancellationToken ct = default)
    {
        string? gameDir = ResolveInstalledGameDirectory(req.GameName, req.GameDir);
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new { ok = false, message = $"Could not locate installed game folder for '{req.GameName}'. Provide GameDir or pick an installed game." };

        string kind = (req.Kind ?? "coop_mod").Trim().ToLowerInvariant();
        if (kind is not ("coop_mod" or "turkish_patch" or "config_preset" or "save_bundle")) kind = "coop_mod";

        var relPaths = (req.ExplicitRelativePaths != null && req.ExplicitRelativePaths.Count > 0)
            ? req.ExplicitRelativePaths.Where(IsSafeRelativeGamePath).Select(p => p.Replace('\\', '/').Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : AutoDiscoverPackCandidateFiles(gameDir, kind);

        if (relPaths.Count == 0)
            return new { ok = false, message = $"No matching {kind.Replace('_', ' ')} files found in '{gameDir}'. You can specify explicit relative file paths." };

        string packId = "pk_" + Guid.NewGuid().ToString("N")[..12];
        string author = !string.IsNullOrWhiteSpace(HouseholdProfilesService.ActiveDisplayNameStatic)
            ? HouseholdProfilesService.ActiveDisplayNameStatic
            : Environment.UserName;
        string gameLabel = string.IsNullOrWhiteSpace(req.GameName) ? Path.GetFileName(gameDir.TrimEnd('\\', '/')) : req.GameName.Trim();
        string packTitle = !string.IsNullOrWhiteSpace(req.Title) ? req.Title.Trim() : $"{gameLabel} ({kind.Replace('_', ' ')})";

        var manifest = new CoopPackManifest
        {
            PackId = packId,
            GameName = gameLabel,
            Kind = kind,
            Title = packTitle,
            Author = author
        };

        using var zipMs = new MemoryStream();
        await using (var zip = await ZipArchive.CreateAsync(zipMs, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8, ct))
        {
            foreach (var rel in relPaths)
            {
                string abs = Path.GetFullPath(Path.Combine(gameDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!abs.StartsWith(gameDir, StringComparison.OrdinalIgnoreCase) || !File.Exists(abs)) continue;

                byte[] raw = await File.ReadAllBytesAsync(abs, ct);
                string sha = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
                manifest.Files.Add(new CoopPackFileEntry
                {
                    RelativePath = rel,
                    SizeBytes = raw.Length,
                    Sha256 = sha
                });

                var entry = zip.CreateEntry("files/" + rel, CompressionLevel.Optimal);
                await using var es = await entry.OpenAsync(ct);
                await es.WriteAsync(raw, ct);
            }

            if (manifest.Files.Count == 0)
                return new { ok = false, message = "Selected relative files did not exist inside the target game folder." };

            var manEntry = zip.CreateEntry("pack-manifest.json", CompressionLevel.Optimal);
            await using (var manStream = await manEntry.OpenAsync(ct))
            await using (var mw = new StreamWriter(manStream, new UTF8Encoding(false)))
                await mw.WriteAsync(JsonSerializer.Serialize(manifest, JsonOpts));
        }

        var cloudCfg = _cloudParty.GetRawConfig();
        bool usePeerX25519Pfs = !string.IsNullOrWhiteSpace(req.PeerX25519PublicKeyBase64);
        string passphrase = usePeerX25519Pfs
            ? $"uccpfs_{Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant()}"
            : (!string.IsNullOrWhiteSpace(cloudCfg.EncryptionPassphrase)
                ? cloudCfg.EncryptionPassphrase.Trim()
                : (!string.IsNullOrWhiteSpace(cloudCfg.RoomToken)
                    ? cloudCfg.RoomToken.Trim()
                    : $"uccpk_{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}"));
        string? wrappedPeerKey = usePeerX25519Pfs
            ? WrapPackKeyForPeerX25519(passphrase, req.PeerX25519PublicKeyBase64!, packId)
            : null;
        string cipherPayload = CloudPartyAndSyncService.EncryptPayloadAesGcm(zipMs.ToArray(), passphrase);

        // Always save a local offline .ucc-pack backup copy too (100% local fallback!)
        string packsOutDir = Path.Combine(_ccDir, "dist", "shared-packs");
        Directory.CreateDirectory(packsOutDir);
        string localPackFile = Path.Combine(packsOutDir, $"{packId}-{UnsafePackSlugRunRx().Replace(gameLabel, "_")}.ucc-pack");
        await File.WriteAllTextAsync(localPackFile, cipherPayload, new UTF8Encoding(false), ct);

        bool uploadedCloud = false;
        string relayHost = "ucc.zuhal.dev";
        string cloudNote = "";
        if (req.UploadToCloudRelay && cipherPayload.Length <= 16_000_000)
        {
            var up = await _cloudParty.UploadEncryptedPackToRelayAsync(packId, cipherPayload, new
            {
                packId,
                gameName = gameLabel,
                kind,
                title = packTitle,
                author,
                fileCount = manifest.Files.Count,
                pfsWrapped = usePeerX25519Pfs
            }, ct);
            uploadedCloud = up.Ok;
            if (up.Ok && Uri.TryCreate(up.RelayUrl, UriKind.Absolute, out var ru))
                relayHost = ru.Host;
            else if (!up.Ok)
                cloudNote = up.Error;
        }

        string authQuery = wrappedPeerKey is not null
            ? $"pfsKey={Uri.EscapeDataString(wrappedPeerKey)}&packId={Uri.EscapeDataString(packId)}"
            : $"token={Uri.EscapeDataString(passphrase)}";
        string shareUri = uploadedCloud
            ? $"ucc-pack://{relayHost}/{cloudCfg.RoomId}/{packId}?{authQuery}&game={Uri.EscapeDataString(gameLabel)}&kind={Uri.EscapeDataString(kind)}"
            : $"ucc-pack://local/{Uri.EscapeDataString(localPackFile)}?{authQuery}&game={Uri.EscapeDataString(gameLabel)}&kind={Uri.EscapeDataString(kind)}";

        return new
        {
            ok = true,
            packId,
            shareUri,
            uploadedCloud,
            localPackFile,
            pfsWrapped = usePeerX25519Pfs,
            wrappedPeerKey,
            fileCount = manifest.Files.Count,
            encryptedSizeKb = Math.Round(cipherPayload.Length / 1024.0, 1),
            manifest,
            cloudNote,
            message = uploadedCloud
                ? $"Created & uploaded E2E encrypted pack '{packTitle}' ({manifest.Files.Count} files) to {relayHost}! Send the ucc-pack:// link to your friend."
                : $"Saved E2E encrypted pack '{packTitle}' ({manifest.Files.Count} files) locally to {localPackFile}!"
        };
    }

    public async Task<object> InstallCoopPackAsync(string packUriOrPath, string? targetGameDirOverride = null, string? passphraseOverride = null, CancellationToken ct = default)
    {
        string rawInput = (packUriOrPath ?? "").Trim();
        if (string.IsNullOrWhiteSpace(rawInput))
            return new { ok = false, message = "Paste a ucc-pack:// link or local .ucc-pack file path." };

        var cloudCfg = _cloudParty.GetRawConfig();
        string token = !string.IsNullOrWhiteSpace(passphraseOverride)
            ? passphraseOverride.Trim()
            : (!string.IsNullOrWhiteSpace(cloudCfg.EncryptionPassphrase) ? cloudCfg.EncryptionPassphrase : cloudCfg.RoomToken);
        string cipherPayload = "";
        string gameHint = "";

        if (rawInput.StartsWith("ucc-pack://", StringComparison.OrdinalIgnoreCase))
        {
            string withoutScheme = rawInput["ucc-pack://".Length..];
            int qIdx = withoutScheme.IndexOf('?');
            string pathPart = qIdx >= 0 ? withoutScheme[..qIdx] : withoutScheme;
            string queryPart = qIdx >= 0 ? withoutScheme[(qIdx + 1)..] : "";

            string? wrappedPfsKey = null;
            string? queryPackId = null;

            foreach (var kv in queryPart.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = kv.Split('=', 2);
                if (eq.Length != 2) continue;
                string k = eq[0].ToLowerInvariant();
                string v = Uri.UnescapeDataString(eq[1]);
                if (k == "token" && !string.IsNullOrWhiteSpace(v)) token = v;
                else if (k is "pfskey" or "x25519key" && !string.IsNullOrWhiteSpace(v)) wrappedPfsKey = v;
                else if (k == "packid" && !string.IsNullOrWhiteSpace(v)) queryPackId = v;
                else if (k == "game") gameHint = v;
            }

            string? resolvedPackId = queryPackId;
            if (pathPart.StartsWith("local/", StringComparison.OrdinalIgnoreCase))
            {
                string localPath = Uri.UnescapeDataString(pathPart["local/".Length..]);
                if (!File.Exists(localPath))
                    return new { ok = false, message = $"Local .ucc-pack file not found: {localPath}" };
                cipherPayload = await File.ReadAllTextAsync(localPath, ct);
            }
            else
            {
                var segs = pathPart.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segs.Length < 3)
                    return new { ok = false, message = "Invalid ucc-pack:// link format (expected ucc-pack://<host>/<roomId>/<packId>?token=...)." };
                string host = segs[0];
                string roomId = segs[1];
                string packId = segs[2];
                resolvedPackId ??= packId;
                string explicitBase = host.Contains("://", StringComparison.Ordinal) ? host : $"https://{host}";
                string relayAuthToken = !string.IsNullOrWhiteSpace(cloudCfg.RoomToken) ? cloudCfg.RoomToken : token;
                var dl = await _cloudParty.DownloadEncryptedPackFromRelayAsync(explicitBase, roomId, packId, relayAuthToken, ct);
                if (!dl.Ok)
                    return new { ok = false, message = dl.Error };
                cipherPayload = dl.CipherPayload;
            }

            if (!string.IsNullOrWhiteSpace(wrappedPfsKey))
            {
                try
                {
                    token = !string.IsNullOrWhiteSpace(resolvedPackId)
                        ? _cloudParty.OpenForwardSecretRoomPayload(wrappedPfsKey, BuildPackKeyAssociatedData(resolvedPackId))
                        : _cloudParty.OpenForwardSecretRoomPayload(wrappedPfsKey);
                }
                catch (CryptographicException)
                {
                    try
                    {
                        token = _cloudParty.OpenForwardSecretRoomPayload(wrappedPfsKey);
                    }
                    catch (CryptographicException)
                    {
                        return new { ok = false, message = "X25519 forward-secret key unwrap failed — pack was sealed for a different peer session key." };
                    }
                }
            }
        }
        else
        {
            string cleanFile = rawInput.Trim('"');
            if (!File.Exists(cleanFile))
                return new { ok = false, message = $"Pack file does not exist: {cleanFile}" };
            cipherPayload = await File.ReadAllTextAsync(cleanFile, ct);
        }

        byte[] zipBytes;
        try
        {
            zipBytes = CloudPartyAndSyncService.DecryptPayloadAesGcm(cipherPayload, token);
        }
        catch (CryptographicException)
        {
            return new { ok = false, message = "AES-256-GCM decryption failed — verify that the ucc-pack:// token matches the sender." };
        }

        using var zipMs = new ReadOnlyMemoryStream(zipBytes);
        await using var zip = await ZipArchive.CreateAsync(zipMs, ZipArchiveMode.Read, leaveOpen: true, Encoding.UTF8, ct);
        var manEntry = zip.GetEntry("pack-manifest.json");
        if (manEntry == null)
            return new { ok = false, message = "Invalid pack archive: missing pack-manifest.json." };

        CoopPackManifest? manifest;
        await using (var manStream = await manEntry.OpenAsync(ct))
        using (var sr = new StreamReader(manStream, Encoding.UTF8))
            manifest = JsonSerializer.Deserialize<CoopPackManifest>(await sr.ReadToEndAsync(ct), JsonOpts);

        if (manifest == null || manifest.Files.Count == 0)
            return new { ok = false, message = "Pack manifest is empty." };

        // Pre-verify EVERY file's path safety & SHA-256 digest in memory BEFORE touching disk!
        var verifiedPayloads = new List<(string RelPath, byte[] Bytes)>();
        foreach (var f in manifest.Files)
        {
            if (!IsSafeRelativeGamePath(f.RelativePath))
                return new { ok = false, message = $"Blocked unsafe relative path in pack: '{f.RelativePath}'" };

            var zEntry = zip.GetEntry("files/" + f.RelativePath.Replace('\\', '/'));
            if (zEntry == null)
                return new { ok = false, message = $"Pack missing declared file: '{f.RelativePath}'" };

            using var ems = new MemoryStream();
            await using (var es = await zEntry.OpenAsync(ct)) await es.CopyToAsync(ems, ct);
            byte[] data = ems.ToArray();
            string actualSha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            if (!actualSha.Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
                return new { ok = false, message = $"SHA-256 integrity mismatch on '{f.RelativePath}' — installation aborted safely." };

            verifiedPayloads.Add((f.RelativePath.Replace('/', Path.DirectorySeparatorChar), data));
        }

        string effectiveGame = !string.IsNullOrWhiteSpace(manifest.GameName) ? manifest.GameName : gameHint;
        string? targetDir = ResolveInstalledGameDirectory(effectiveGame, targetGameDirOverride);
        if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
            return new { ok = false, requiresGameDir = true, gameName = effectiveGame, message = $"Could not auto-locate '{effectiveGame}' on this PC — select the game folder to install '{manifest.Title}'." };

        string safePackId = UnsafePackIdCharRx().Replace(manifest.PackId ?? "pk_custom", "");
        string backupDir = Path.Combine(targetDir, ".ucc-pack-backups", safePackId);
        Directory.CreateDirectory(backupDir);

        var record = new InstalledCoopPackRecord
        {
            PackId = safePackId,
            GameName = effectiveGame,
            Kind = manifest.Kind,
            Title = manifest.Title,
            Author = manifest.Author,
            TargetGameDir = targetDir,
            BackupDir = backupDir,
            FileCount = verifiedPayloads.Count
        };

        foreach (var (relNative, bytes) in verifiedPayloads)
        {
            string destAbs = Path.GetFullPath(Path.Combine(targetDir, relNative));
            if (!destAbs.StartsWith(targetDir, StringComparison.OrdinalIgnoreCase))
                continue;

            if (File.Exists(destAbs))
            {
                string bkAbs = Path.Combine(backupDir, "files", relNative);
                Directory.CreateDirectory(Path.GetDirectoryName(bkAbs)!);
                File.Copy(destAbs, bkAbs, overwrite: true);
                record.OverwrittenRelativePaths.Add(relNative);
            }
            else
            {
                record.NewlyCreatedRelativePaths.Add(relNative);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
            await File.WriteAllBytesAsync(destAbs, bytes, ct);
        }

        AtomicJsonStore.WriteJson(Path.Combine(backupDir, "backup-ledger.json"), record, JsonOpts);
        SaveInstalledPackRecord(record);

        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Installed Pack: {manifest.Title}",
            summary: $"Applied {verifiedPayloads.Count} verified file(s) to '{effectiveGame}' (pre-install backup saved for 1-click rollback).",
            severity: "success",
            source: "Co-Op & Patch Packs");

        return new
        {
            ok = true,
            packId = safePackId,
            gameName = effectiveGame,
            targetGameDir = targetDir,
            installedFiles = verifiedPayloads.Count,
            backedUpOriginalFiles = record.OverwrittenRelativePaths.Count,
            record,
            message = $"Installed '{manifest.Title}' ({verifiedPayloads.Count} SHA-256 verified files) into {effectiveGame} — 1-click rollback armed!"
        };
    }

    public object RollbackInstalledCoopPack(string packId)
    {
        var list = LoadInstalledPacks();
        var rec = list.FirstOrDefault(x => x.PackId.Equals(packId ?? "", StringComparison.OrdinalIgnoreCase) && !x.RolledBack);
        if (rec == null)
            return new { ok = false, message = $"No active installed pack found with ID '{packId}'." };

        int restored = 0, removed = 0;
        foreach (var rel in rec.NewlyCreatedRelativePaths)
        {
            if (!IsSafeRelativeGamePath(rel)) continue;
            string abs = Path.GetFullPath(Path.Combine(rec.TargetGameDir, rel));
            if (abs.StartsWith(rec.TargetGameDir, StringComparison.OrdinalIgnoreCase) && File.Exists(abs))
            {
                try { File.Delete(abs); removed++; } catch { }
            }
        }

        foreach (var rel in rec.OverwrittenRelativePaths)
        {
            if (!IsSafeRelativeGamePath(rel)) continue;
            string bkAbs = Path.Combine(rec.BackupDir, "files", rel);
            string destAbs = Path.GetFullPath(Path.Combine(rec.TargetGameDir, rel));
            if (destAbs.StartsWith(rec.TargetGameDir, StringComparison.OrdinalIgnoreCase) && File.Exists(bkAbs))
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
                    File.Copy(bkAbs, destAbs, overwrite: true);
                    restored++;
                }
                catch { }
            }
        }

        try { if (Directory.Exists(rec.BackupDir)) Directory.Delete(rec.BackupDir, recursive: true); } catch { }

        rec.RolledBack = true;
        lock (_packsLock)
        {
            AtomicJsonStore.WriteJson(_installedPacksPath, list, JsonOpts);
        }

        return new
        {
            ok = true,
            packId = rec.PackId,
            restoredOriginals = restored,
            removedNewFiles = removed,
            installedPacks = list,
            message = $"Rolled back '{rec.Title}' cleanly ({restored} original file(s) restored, {removed} added file(s) removed)!"
        };
    }

    public List<InstalledCoopPackRecord> LoadInstalledPacks()
    {
        lock (_packsLock)
        {
            return AtomicJsonStore.ReadJsonOrDefault(_installedPacksPath, JsonOpts, () => new List<InstalledCoopPackRecord>());
        }
    }

    private void SaveInstalledPackRecord(InstalledCoopPackRecord rec)
    {
        lock (_packsLock)
        {
            var list = AtomicJsonStore.ReadJsonOrDefault(_installedPacksPath, JsonOpts, () => new List<InstalledCoopPackRecord>());
            list.RemoveAll(x => x.PackId.Equals(rec.PackId, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, rec);
            AtomicJsonStore.WriteJson(_installedPacksPath, list, JsonOpts);
        }
    }

    // =========================================================================
    // Microsoft Defender file submission manifest.
    public object GenerateWdsiPreClearanceBundle(string? distDirOverride = null)
    {
        string distDir = !string.IsNullOrWhiteSpace(distDirOverride)
            ? distDirOverride
            : Path.Combine(_ccDir, "dist");
        Directory.CreateDirectory(distDir);

        string appDir = Path.Combine(_ccDir, "app");
        if (!Directory.Exists(appDir)) appDir = AppContext.BaseDirectory.TrimEnd('\\', '/');

        var artifacts = new List<object>();
        static object? HashArtifact(string path, string role)
        {
            if (!File.Exists(path)) return null;
            var fi = new FileInfo(path);
            byte[] sha256, sha1;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                sha256 = SHA256.HashData(fs);
                fs.Position = 0;
                sha1 = SHA1.HashData(fs);
            }
            string fileVer = "";
            string prodName = "";
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(path);
                fileVer = fvi.FileVersion ?? "";
                prodName = fvi.ProductName ?? "";
            }
            catch { }

            return new
            {
                role,
                fileName = fi.Name,
                sizeBytes = fi.Length,
                sizeMb = Math.Round(fi.Length / (1024.0 * 1024.0), 2),
                sha256 = Convert.ToHexString(sha256).ToLowerInvariant(),
                sha1 = Convert.ToHexString(sha1).ToLowerInvariant(),
                peFileVersion = fileVer,
                peProductName = prodName
            };
        }

        var exeArt = HashArtifact(Path.Combine(appDir, "UltimateControlCenter.exe"), "primary_executable");
        if (exeArt != null) artifacts.Add(exeArt);
        var dllArt = HashArtifact(Path.Combine(appDir, "UltimateControlCenter.dll"), "managed_core_assembly");
        if (dllArt != null) artifacts.Add(dllArt);
        string zipPath = Path.Combine(distDir, $"UltimateControlCenter-{AppVersionInfo.DisplayVersion}-Clean-Friend-Portable.zip");
        var zipArt = HashArtifact(zipPath, "friend_portable_zip");
        if (zipArt != null) artifacts.Add(zipArt);

        string manifestPath = Path.Combine(distDir, $"WDSI-PreClearance-Manifest-{AppVersionInfo.DisplayVersion}.json");
        var payload = new
        {
            schema = "ucc-wdsi-preclearance-v1",
            version = AppVersionInfo.Version,
            displayVersion = AppVersionInfo.DisplayVersion,
            generatedAtUtc = DateTime.UtcNow.ToString("O"),
            submissionPortalUrl = "https://www.microsoft.com/en-us/wdsi/filesubmission",
            primaryRelayDomain = "https://ucc.zuhal.dev",
            secondaryRelayDomain = "https://ucc.zuhalkaradavut.me",
            securityPosture = new
            {
                uacManifestLevel = "asInvoker",
                encodedPowerShellCommands = 0,
                e2eRelayEncryption = "AES-256-GCM-PBKDF2",
            },
            artifacts
        };
        AtomicJsonStore.WriteJson(manifestPath, payload, JsonOpts);

        string guidePath = Path.Combine(distDir, "WDSI-Developer-Submission-Guide.txt");
        string guideText =
$@"ULTIMATE CONTROL CENTER {AppVersionInfo.DisplayVersion} — MICROSOFT DEFENDER WDSI PRE-CLEARANCE
================================================================================
1. Open Microsoft Security Intelligence Developer Submission Portal:
   https://www.microsoft.com/en-us/wdsi/filesubmission
2. Choose 'Software developer' -> 'Microsoft Defender SmartScreen / Antivirus'.
3. Upload UltimateControlCenter.exe (or UltimateControlCenter-{AppVersionInfo.DisplayVersion}-Clean-Friend-Portable.zip)
   and paste the SHA-256 hashes from:
   {Path.GetFileName(manifestPath)}
4. Verify the SHA-256 checksum against the release before installing.
";
        File.WriteAllText(guidePath, guideText, new UTF8Encoding(false));

        return new
        {
            ok = true,
            version = AppVersionInfo.DisplayVersion,
            manifestPath,
            guidePath,
            submissionPortalUrl = "https://www.microsoft.com/en-us/wdsi/filesubmission",
            artifacts,
                message = $"Generated the Microsoft Defender submission manifest for {AppVersionInfo.DisplayVersion}."
        };
    }

    public void Dispose()
    {
        _streamDisposed=true;
        _friendsParty.SharingStopped-=RequestStreamStop;
        try { StopStreamsAsync().GetAwaiter().GetResult(); } catch { }
    }

    [GeneratedRegex(@"(?i)\.(mkv|mp4|webm|avi|m4v|mov)$")]
    private static partial Regex VideoExtRx();

    [GeneratedRegex(@"[^a-fA-F0-9]")]
    private static partial Regex NonHexRx();

    [GeneratedRegex(@"bytes=(\d*)-(\d*)")]
    private static partial Regex HttpByteRangeRx();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonAlnumRunRx();

    [GeneratedRegex(@"\.(pak|locres|json|csv|po|txt|xml)$")]
    private static partial Regex LocalizationExtRx();

    [GeneratedRegex(@"\.(ini|cfg|addon64|addon32)$")]
    private static partial Regex ConfigPresetExtRx();

    [GeneratedRegex(@"[^A-Za-z0-9_-]+")]
    private static partial Regex UnsafePackSlugRunRx();

    [GeneratedRegex(@"[^A-Za-z0-9_-]")]
    private static partial Regex UnsafePackIdCharRx();
}
