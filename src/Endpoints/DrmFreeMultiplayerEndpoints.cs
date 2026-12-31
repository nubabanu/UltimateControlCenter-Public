using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class DrmFreeMultiplayerEndpoints
{
    public static void MapDrmFreeMultiplayerEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/multiplayer/dashboard", async (HttpRequest req, DrmFreeMultiplayerService svc) =>
        {
            bool refresh = req.Query["refresh"].FirstOrDefault() == "1";
            return Results.Json(await svc.GetDashboardAsync(refresh));
        });

        // --- Hitman Peacock Live-Event, Special-Event & Ghost-Mode Studio ---
        app.MapGet("/api/multiplayer/peacock/status", async (HttpRequest req, DrmFreeMultiplayerService svc) =>
        {
            bool refresh = req.Query["refresh"].FirstOrDefault() == "1";
            return Results.Json(await svc.GetPeacockStatusAsync(refresh));
        });

        app.MapPost("/api/multiplayer/peacock/start", async (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            int? port = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number
                ? p.GetInt32()
                : null;
            return Results.Json(await svc.StartPeacockServerAsync(port));
        });

        app.MapPost("/api/multiplayer/peacock/stop", async (DrmFreeMultiplayerService svc) =>
            Results.Json(await svc.StopPeacockServerAsync()));

        app.MapPost("/api/multiplayer/peacock/update", async (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            string? dir = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("hitmanDir", out var d) ? d.GetString() : null;
            return Results.Json(await svc.UpdateOrInstallPeacockAsync(dir));
        });

        app.MapPost("/api/multiplayer/peacock/options", (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in opts.EnumerateObject())
                    dict[prop.Name] = prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? (prop.Value.GetBoolean() ? "true" : "false")
                        : (prop.Value.ToString() ?? "");
            }
            return Results.Json(svc.SavePeacockOptions(dict));
        });

        app.MapPost("/api/multiplayer/peacock/plugin-toggle", (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            string fn = body.TryGetProperty("fileName", out var f) ? (f.GetString() ?? "") : "";
            bool en = !body.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False;
            return Results.Json(svc.TogglePeacockPlugin(fn, en));
        });

        app.MapPost("/api/multiplayer/peacock/plugins-all", (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            bool en = !body.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False;
            return Results.Json(svc.ToggleAllPeacockPlugins(en));
        });

        app.MapPost("/api/multiplayer/peacock/launch", async (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            bool launchGame = !body.TryGetProperty("launchGame", out var l) || l.ValueKind != JsonValueKind.False;
            return Results.Json(await svc.LaunchHitmanWithPeacockAsync(launchGame));
        });

        // --- Universal Community Live-Event Backends & Master-Server Revival ---
        app.MapPost("/api/multiplayer/backends/install", async (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            string id = body.TryGetProperty("backendId", out var b) ? (b.GetString() ?? "") : "";
            return Results.Json(await svc.InstallOrUpdateCommunityBackendAsync(id));
        });

        app.MapPost("/api/multiplayer/backends/update-all", async (DrmFreeMultiplayerService svc) =>
            Results.Json(await svc.UpdateAllInstalledCommunityBackendsAsync()));

        app.MapPost("/api/multiplayer/backends/save-custom", (CustomCommunityBackendEntry entry, DrmFreeMultiplayerService svc) =>
            Results.Json(svc.SaveCustomCommunityBackend(entry)));

        app.MapPost("/api/multiplayer/backends/delete-custom", (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteCustomCommunityBackend(id));
        });

        app.MapPost("/api/multiplayer/master-revival/ut2004", async (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            string? dir = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("gameDir", out var d) ? d.GetString() : null;
            return Results.Json(await svc.PatchAndVerifyUt2004MasterServersAsync(dir));
        });

        app.MapPost("/api/multiplayer/coop-password/sync", (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            string pw = body.TryGetProperty("password", out var p) ? (p.GetString() ?? "") : "";
            string? dir = body.TryGetProperty("gameDir", out var d) ? d.GetString() : null;
            return Results.Json(svc.SyncEldenRingCoopPassword(pw, dir));
        });

        // --- Self-Hosted Dedicated Servers & Live P2P Party Game Lobbies ---
        app.MapPost("/api/multiplayer/servers/start", async (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            string id = body.TryGetProperty("profileId", out var p) ? (p.GetString() ?? "") : "";
            int? port = body.TryGetProperty("port", out var pt) && pt.ValueKind == JsonValueKind.Number ? pt.GetInt32() : null;
            string? pw = body.TryGetProperty("password", out var sp) ? sp.GetString() : null;
            bool announce = !body.TryGetProperty("announceToParty", out var a) || a.ValueKind != JsonValueKind.False;
            return Results.Json(await svc.StartDedicatedServerAsync(id, port, pw, announce));
        });

        app.MapPost("/api/multiplayer/servers/stop", (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            string id = body.TryGetProperty("profileId", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(svc.StopDedicatedServer(id));
        });

        app.MapPost("/api/multiplayer/servers/stop-all", async (DrmFreeMultiplayerService svc) =>
            Results.Json(await svc.StopAllRunningServersAsync()));

        app.MapPost("/api/multiplayer/servers/save-custom", (CustomMultiplayerServerProfile profile, DrmFreeMultiplayerService svc) =>
            Results.Json(svc.SaveCustomServerProfile(profile)));

        app.MapPost("/api/multiplayer/servers/delete-custom", (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteCustomServerProfile(id));
        });

        app.MapPost("/api/multiplayer/lobby/announce", (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            string gid = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            string gn = body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "") : "";
            int port = body.TryGetProperty("port", out var pt) && pt.ValueKind == JsonValueKind.Number ? pt.GetInt32() : 27015;
            string proto = body.TryGetProperty("protocol", out var pr) ? (pr.GetString() ?? "udp") : "udp";
            string pw = body.TryGetProperty("password", out var sp) ? (sp.GetString() ?? "") : "";
            string tmpl = body.TryGetProperty("joinArgsTemplate", out var j) ? (j.GetString() ?? "") : "";
            return Results.Json(svc.AnnounceCustomGameLobbyToParty(gid, gn, port, proto, pw, tmpl));
        });

        app.MapPost("/api/multiplayer/lobby/clear", (DrmFreeMultiplayerService svc) =>
            Results.Json(svc.ClearActivePartyLobby()));

        app.MapPost("/api/multiplayer/lobby/join", (JsonElement body, DrmFreeMultiplayerService svc) =>
        {
            bool dry = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("dryRun", out var d) && d.ValueKind == JsonValueKind.True;
            string? ip = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("hostIpOverride", out var h) ? h.GetString() : null;
            return Results.Json(svc.JoinActiveFriendLobby(dry, ip));
        });
    }
}
