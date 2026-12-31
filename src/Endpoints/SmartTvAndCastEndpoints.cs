using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class SmartTvAndCastEndpoints
{
    public static void MapSmartTvAndCastEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/smart-tv/state", (UniversalSmartTvAndCastService svc) =>
            Results.Json(svc.GetStateSnapshot()));

        app.MapPost("/api/smart-tv/discover", async (UniversalSmartTvAndCastService svc) =>
            Results.Json(await svc.DiscoverSmartTvsAsync()));

        app.MapPost("/api/smart-tv/save", (JsonElement body, UniversalSmartTvAndCastService svc) =>
            Results.Json(svc.SaveSettingsOrDevice(body)));

        app.MapPost("/api/smart-tv/pair", async (JsonElement body, UniversalSmartTvAndCastService svc) =>
        {
            string? id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("tvId", out var el) ? el.GetString() : null;
            return Results.Json(await svc.PairSmartTvAsync(id));
        });

        app.MapPost("/api/smart-tv/control", async (JsonElement body, UniversalSmartTvAndCastService svc) =>
        {
            string cmd = body.TryGetProperty("command", out var c) ? (c.GetString() ?? "") : "";
            string? arg = body.TryGetProperty("arg", out var a) ? a.GetString() : null;
            string? id = body.TryGetProperty("tvId", out var t) ? t.GetString() : null;
            var res = await svc.ControlSmartTvAsync(cmd, arg, id);
            return Results.Json(new { ok = res.Ok, message = res.Message, state = svc.GetStateSnapshot() });
        });

        app.MapPost("/api/smart-tv/server", async (JsonElement body, UniversalSmartTvAndCastService svc) =>
        {
            bool enabled = !body.TryGetProperty("enabled", out var e) || e.GetBoolean();
            int? port = body.TryGetProperty("port", out var p) && p.TryGetInt32(out int pv) ? pv : null;
            bool startWithApp = body.TryGetProperty("startWithApp", out var start) && start.ValueKind == JsonValueKind.True;
            return Results.Json(await svc.ConfigureWirelessServerAsync(enabled, port, startWithApp));
        });

        app.MapPost("/api/smart-tv/cast", async (JsonElement body, UniversalSmartTvAndCastService svc) =>
        {
            string path = body.TryGetProperty("filePath", out var fp) ? (fp.GetString() ?? "") :
                          (body.TryGetProperty("path", out var p2) ? (p2.GetString() ?? "") : "");
            string? title = body.TryGetProperty("title", out var t) ? t.GetString() : null;
            string? kind = body.TryGetProperty("kind", out var k) ? k.GetString() : null;
            string? tvId = body.TryGetProperty("tvId", out var id) ? id.GetString() : null;
            return Results.Json(await svc.CastMediaToTvAsync(path, title, kind, tvId));
        });

        app.MapPost("/api/smart-tv/miracast", (UniversalSmartTvAndCastService svc) =>
            Results.Json(svc.OpenWindowsMiracastWirelessDisplay()));
    }
}
