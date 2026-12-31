using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class FriendsPartyEndpoints
{
    public static void MapFriendsPartyEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/party/dashboard", (FriendsAndPartyService svc) =>
            Results.Json(svc.GetDashboardSnapshot()));

        app.MapPost("/api/party/server-toggle", (JsonElement body, FriendsAndPartyService svc) =>
        {
            if (body.ValueKind!=JsonValueKind.Object || !body.TryGetProperty("enabled", out var e) ||
                e.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return Results.Json(new {ok=false,message="Specify whether to enable the room server."});
            bool boot = body.TryGetProperty("startWithUcc", out var startup) && startup.ValueKind==JsonValueKind.True;
            return Results.Json(svc.SetP2pServerEnabled(e.GetBoolean(),boot));
        });

        app.MapPost("/api/party/settings", (JsonElement body, FriendsAndPartyService svc) =>
        {
            string? nick = body.TryGetProperty("nickname", out var n) ? n.GetString() : null;
            bool? hostOnly = body.TryGetProperty("hostOnlyControl", out var h) && h.ValueKind is JsonValueKind.True or JsonValueKind.False ? h.GetBoolean() : null;
            bool? rotate = body.TryGetProperty("rotateRoomKey", out var r) && r.ValueKind == JsonValueKind.True;
            return Results.Json(svc.UpdateSettings(nick, hostOnly, rotate));
        });

        app.MapPost("/api/party/join", async (JsonElement body, FriendsAndPartyService svc) =>
        {
            string inv = body.TryGetProperty("inviteUri", out var i) ? (i.GetString() ?? "") : "";
            string? nick = body.TryGetProperty("nickname", out var n) ? n.GetString() : null;
            bool active = !body.TryGetProperty("setActiveRoom", out var a) || a.ValueKind != JsonValueKind.False;
            return Results.Json(await svc.JoinOrSaveFriendRoomAsync(inv, nick, active));
        });

        app.MapPost("/api/party/leave", (FriendsAndPartyService svc) =>
            Results.Json(svc.LeaveRemoteRoom()));

        app.MapPost("/api/party/friend/remove", (JsonElement body, FriendsAndPartyService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.RemoveSavedFriend(id));
        });

        app.MapGet("/api/party/compare-library", async (HttpRequest req, FriendsAndPartyService svc) =>
        {
            string? fid = req.Query["friendId"].FirstOrDefault();
            return Results.Json(await svc.CompareSharedLibraryWithFriendAsync(fid));
        });

        app.MapGet("/api/party/tv-episodes", (HttpRequest req, FriendsAndPartyService svc) =>
        {
            string sid = req.Query["seriesId"].FirstOrDefault() ?? "";
            return Results.Json(svc.GetSeriesEpisodesForWatchParty(sid));
        });

        app.MapPost("/api/party/watch/next-episode", async (FriendsAndPartyService svc) =>
            Results.Json(await svc.AdvanceWatchPartyToNextEpisodeAsync()));

        app.MapPost("/api/party/watch/host", async (JsonElement body, FriendsAndPartyService svc) =>
        {
            string dom = body.TryGetProperty("domain", out var d) ? (d.GetString() ?? "film") : "film";
            string? id = body.TryGetProperty("itemId", out var i) ? i.GetString() : null;
            string? path = body.TryGetProperty("filePath", out var p) ? p.GetString() : null;
            bool launchMpv = !body.TryGetProperty("autoLaunchMpv", out var m) || m.ValueKind != JsonValueKind.False;
            int aid = body.TryGetProperty("audioTrackId", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 0;
            int sid = body.TryGetProperty("subTrackId", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : 0;
            return Results.Json(await svc.StartWatchPartyHostAsync(dom, id, path, launchMpv, aid, sid));
        });

        app.MapPost("/api/party/watch/join", async (JsonElement body, FriendsAndPartyService svc) =>
        {
            string mode = body.TryGetProperty("mode", out var m) ? (m.GetString() ?? "stream") : "stream";
            string? localPath = body.TryGetProperty("localFilePath", out var l) ? l.GetString() : null;
            bool transcode = body.TryGetProperty("transcode", out var t) && t.ValueKind == JsonValueKind.True;
            int aid = body.TryGetProperty("audioTrackId", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 0;
            int sid = body.TryGetProperty("subTrackId", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : 0;
            return Results.Json(await svc.JoinFriendWatchPartyPlaybackAsync(mode, localPath, transcode, aid, sid));
        });

        app.MapPost("/api/party/watch/control", async (JsonElement body, FriendsAndPartyService svc) =>
        {
            string cmd = body.TryGetProperty("command", out var c) ? (c.GetString() ?? "") : "";
            double? pos = body.TryGetProperty("positionSec", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;
            int? aid = body.TryGetProperty("audioTrackId", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : null;
            int? sid = body.TryGetProperty("subTrackId", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : null;
            return Results.Json(await svc.ControlWatchPartyAsync(cmd, pos, aid, sid));
        });

        app.MapPost("/api/party/lan-relay", (JsonElement body, FriendsAndPartyService svc) =>
        {
            bool en = body.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
            List<int>? ports = null;
            if (body.TryGetProperty("ports", out var pEl) && pEl.ValueKind == JsonValueKind.Array)
            {
                ports = new List<int>();
                foreach (var x in pEl.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out int pv)) ports.Add(pv);
            }
            return Results.Json(svc.SetLanBroadcastRelay(en, ports));
        });

        app.MapGet("/api/party/friend-pack/export", (HttpRequest req, FriendsAndPartyService svc) =>
        {
            bool incInv = req.Query["includeInvite"].FirstOrDefault() == "1";
            return Results.Json(svc.ExportShareableFriendPack(incInv));
        });

        app.MapPost("/api/party/friend-pack/import", async (JsonElement body, FriendsAndPartyService svc) =>
            Results.Json(await svc.ImportShareableFriendPackAsync(body)));

        // =====================================================================
        // WAVE 3: WEBRTC 60 FPS STREAM/VOICE SIGNALING, SEQUENTIAL MONOTORRENT & CO-OP PACKS
        // =====================================================================
        app.MapGet("/api/party/webrtc/ice-config", async (CloudPartyAndSyncService cloud, CancellationToken ct) =>
            Results.Json(await cloud.GetWebRtcIceConfigAsync(ct)));

        app.MapPost("/api/party/webrtc/signal", async (JsonElement body, CloudPartyAndSyncService cloud, CancellationToken ct) =>
        {
            string sigType = body.TryGetProperty("signalType", out var st) ? (st.GetString() ?? "offer") : "offer";
            string? target = body.TryGetProperty("targetPeerId", out var tp) ? tp.GetString() : null;
            string? nick = body.TryGetProperty("fromNickname", out var fn) ? fn.GetString() : null;
            string mediaKind = body.TryGetProperty("mediaKind", out var mk) ? (mk.GetString() ?? "watch_and_voice") : "watch_and_voice";
            JsonElement payload = body.TryGetProperty("sdpOrCandidate", out var sc) ? sc : default;
            bool ok = await cloud.SendWebRtcSignalAsync(sigType, target, payload, nick, mediaKind, ct);
            return Results.Json(new { ok });
        });

        app.MapGet("/api/party/webrtc/signals", (CloudPartyAndSyncService cloud) =>
            Results.Json(new { ok = true, selfPeerId = cloud.PeerId, signals = cloud.DrainPendingWebRtcSignals() }));

        app.MapPost("/api/party/watch/torrent-host", async (JsonElement body, Wave3PartyPacksAndStreamingService wave3, CancellationToken ct) =>
        {
            string path = body.TryGetProperty("filePath", out var fp) ? (fp.GetString() ?? "") : "";
            string? title = body.TryGetProperty("title", out var ti) ? ti.GetString() : null;
            bool launchMpv = !body.TryGetProperty("autoLaunchMpv", out var m) || m.ValueKind != JsonValueKind.False;
            return Results.Json(await wave3.HostPrivateSequentialWatchStreamAsync(path, title, launchMpv, ct));
        });

        app.MapPost("/api/party/watch/torrent-join", async (JsonElement body, Wave3PartyPacksAndStreamingService wave3, CancellationToken ct) =>
        {
            string? input = body.TryGetProperty("magnetOrTorrent", out var mt) ? mt.GetString() : null;
            bool launchMpv = !body.TryGetProperty("autoLaunchMpv", out var m) || m.ValueKind != JsonValueKind.False;
            return Results.Json(await wave3.JoinSequentialTorrentWatchStreamAsync(input, launchMpv, ct));
        });

        app.MapPost("/api/party/watch/torrent-stop", async (Wave3PartyPacksAndStreamingService wave3) =>
            Results.Json(await wave3.StopStreamsAsync()));

        app.MapGet("/api/party/watch/torrent-status", (Wave3PartyPacksAndStreamingService wave3) =>
            Results.Json(wave3.GetSequentialStreamsStatus()));

        app.MapMethods("/api/party/torrent-stream/{sessionId}", new[] { "GET", "HEAD" },
            async (HttpContext ctx, string sessionId, Wave3PartyPacksAndStreamingService wave3) =>
                await wave3.ServeSequentialTorrentHttpRangeAsync(ctx, sessionId));

        app.MapGet("/api/party/packs", (Wave3PartyPacksAndStreamingService wave3) =>
            Results.Json(new { ok = true, installedPacks = wave3.LoadInstalledPacks() }));

        app.MapPost("/api/party/packs/create", async (CoopPackCreateRequest req, Wave3PartyPacksAndStreamingService wave3, CancellationToken ct) =>
            Results.Json(await wave3.CreateAndShareCoopPackAsync(req, ct)));

        app.MapPost("/api/party/packs/install", async (JsonElement body, Wave3PartyPacksAndStreamingService wave3, CancellationToken ct) =>
        {
            string uriOrPath = body.TryGetProperty("packUriOrPath", out var p) ? (p.GetString() ?? "") : "";
            string? dirOverride = body.TryGetProperty("targetGameDir", out var d) ? d.GetString() : null;
            string? passOverride = body.TryGetProperty("passphrase", out var pw) ? pw.GetString() : null;
            return Results.Json(await wave3.InstallCoopPackAsync(uriOrPath, dirOverride, passOverride, ct));
        });

        app.MapPost("/api/party/packs/rollback", (JsonElement body, Wave3PartyPacksAndStreamingService wave3) =>
        {
            string packId = body.TryGetProperty("packId", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(wave3.RollbackInstalledCoopPack(packId));
        });

        // =====================================================================
        // CLOUD PARTY ROOM PACKS, LOBBY/VOICE STATE, SWARM & NETWORK CONFIG
        // =====================================================================
        app.MapPost("/api/party/network-config", (JsonElement body, FriendsAndPartyService svc) =>
        {
            int? p2pPort = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("p2pPort", out var pEl) && pEl.ValueKind == JsonValueKind.Number && pEl.TryGetInt32(out int pv)
                ? pv
                : null;
            bool? lanAuto = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("lanAutoDiscovery", out var lEl) && lEl.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? lEl.GetBoolean()
                : null;
            var res = svc.UpdatePartyNetworkConfig(p2pPort, lanAuto);
            return Results.Json(new
            {
                ok = res.ok,
                message = res.message,
                networkConfig = res,
                dashboard = svc.GetDashboardSnapshot()
            });
        });

        app.MapGet("/api/party/cloud-packs", async (CloudPartyAndSyncService cloud, CancellationToken ct) =>
            Results.Json(await cloud.ListCloudSharedPacksAsync(ct)));

        app.MapPost("/api/party/cloud-packs/delete", async (JsonElement body, CloudPartyAndSyncService cloud, CancellationToken ct) =>
        {
            string packId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("packId", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(await cloud.DeleteCloudSharedPackAsync(packId, ct));
        });

        app.MapPost("/api/party/cloud-sync/delete", async (JsonElement body, CloudPartyAndSyncService cloud, CancellationToken ct) =>
        {
            string slot = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("slot", out var s) ? (s.GetString() ?? "") : "";
            return Results.Json(await cloud.DeleteCloudSyncSlotAsync(slot, ct));
        });

        app.MapPost("/api/party/lobby-sync", async (JsonElement body, CloudPartyAndSyncService cloud, CancellationToken ct) =>
        {
            bool ok = await cloud.BroadcastLobbyStateAsync(body, ct);
            return Results.Json(new { ok, lobbyState = cloud.LatestLobbyState });
        });

        app.MapPost("/api/party/voice-state", async (JsonElement body, CloudPartyAndSyncService cloud, CancellationToken ct) =>
        {
            bool active = body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("active", out var aEl) || aEl.ValueKind != JsonValueKind.False;
            bool muted = body.ValueKind == JsonValueKind.Object
                && ((body.TryGetProperty("muted", out var m1) && m1.ValueKind == JsonValueKind.True)
                    || (body.TryGetProperty("micMuted", out var m2) && m2.ValueKind == JsonValueKind.True));
            string topology = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("topology", out var tEl) && tEl.ValueKind == JsonValueKind.String
                ? (tEl.GetString() ?? "p2p_turn")
                : "p2p_turn";
            bool sharingScreen = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("sharingScreen", out var sEl) && sEl.ValueKind == JsonValueKind.True;
            string? nick = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("nickname", out var nEl) && nEl.ValueKind == JsonValueKind.String
                ? nEl.GetString()
                : null;
            bool ok = await cloud.BroadcastVoiceStateAsync(active, muted, topology, sharingScreen, nick, ct);
            return Results.Json(new { ok });
        });

        app.MapGet("/api/party/cloud-swarm", async (HttpRequest req, CloudPartyAndSyncService cloud, CancellationToken ct) =>
        {
            string? infoHash = req.Query["infoHash"].FirstOrDefault();
            return Results.Json(await cloud.GetCloudSwarmStateAsync(infoHash, ct));
        });

        // =====================================================================
        // TAILSCALE LIVE MESH AUTO-DISCOVERY, TAILDROP, PING & SERVE
        // =====================================================================
        app.MapGet("/api/party/tailscale/peers", async (FriendsAndPartyService svc) =>
            Results.Json(await svc.GetTailscaleMeshPeersAsync()));

        app.MapPost("/api/party/tailscale/taildrop-send", async (JsonElement body, FriendsAndPartyService svc) =>
        {
            string peerTarget = "";
            string localFilePath = "";
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("peerTarget", out var pt) && pt.ValueKind == JsonValueKind.String)
                    peerTarget = pt.GetString() ?? "";
                else if (body.TryGetProperty("peer", out var p) && p.ValueKind == JsonValueKind.String)
                    peerTarget = p.GetString() ?? "";
                else if (body.TryGetProperty("target", out var t) && t.ValueKind == JsonValueKind.String)
                    peerTarget = t.GetString() ?? "";

                if (body.TryGetProperty("localFilePath", out var lfp) && lfp.ValueKind == JsonValueKind.String)
                    localFilePath = lfp.GetString() ?? "";
                else if (body.TryGetProperty("filePath", out var fp) && fp.ValueKind == JsonValueKind.String)
                    localFilePath = fp.GetString() ?? "";
                else if (body.TryGetProperty("path", out var pa) && pa.ValueKind == JsonValueKind.String)
                    localFilePath = pa.GetString() ?? "";
            }
            return Results.Json(await svc.SendTaildropFileAsync(peerTarget, localFilePath));
        });

        app.MapPost("/api/party/tailscale/taildrop-receive", async (JsonElement body, FriendsAndPartyService svc) =>
        {
            string? destinationDir = null;
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("destinationDir", out var dd) && dd.ValueKind == JsonValueKind.String)
                    destinationDir = dd.GetString();
                else if (body.TryGetProperty("targetDir", out var td) && td.ValueKind == JsonValueKind.String)
                    destinationDir = td.GetString();
                else if (body.TryGetProperty("directory", out var dir) && dir.ValueKind == JsonValueKind.String)
                    destinationDir = dir.GetString();
            }
            return Results.Json(await svc.ReceiveTaildropFilesAsync(destinationDir));
        });

        app.MapPost("/api/party/tailscale/ping", async (JsonElement body, FriendsAndPartyService svc) =>
        {
            string peerTarget = "";
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("peerTarget", out var pt) && pt.ValueKind == JsonValueKind.String)
                    peerTarget = pt.GetString() ?? "";
                else if (body.TryGetProperty("peer", out var p) && p.ValueKind == JsonValueKind.String)
                    peerTarget = p.GetString() ?? "";
                else if (body.TryGetProperty("target", out var t) && t.ValueKind == JsonValueKind.String)
                    peerTarget = t.GetString() ?? "";
            }
            return Results.Json(await svc.PingTailscalePeerAsync(peerTarget));
        });

        app.MapPost("/api/party/tailscale/serve", async (JsonElement body, FriendsAndPartyService svc) =>
        {
            bool enable = true;
            int? localPort = null;
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("enable", out var e1) && e1.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    enable = e1.GetBoolean();
                else if (body.TryGetProperty("enabled", out var e2) && e2.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    enable = e2.GetBoolean();

                if (body.TryGetProperty("localPort", out var lp) && lp.ValueKind == JsonValueKind.Number && lp.TryGetInt32(out int lpv) && lpv > 0)
                    localPort = lpv;
                else if (body.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int pv) && pv > 0)
                    localPort = pv;
            }
            return Results.Json(await svc.ConfigureTailscaleServeAsync(enable, localPort));
        });
    }
}
