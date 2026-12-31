using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class FullScreenControlEndpoints
{
    public static void MapFullScreenControlEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/display/full/status", async (HttpRequest req, FullScreenControlService svc) =>
        {
            bool includeDdc = req.Query["ddc"] != "0";
            return Results.Json(await svc.GetFullStatusAsync(includeDdc));
        });

        app.MapPost("/api/display/full/mode", (JsonElement body, FullScreenControlService svc) =>
        {
            string gdi = body.TryGetProperty("gdiName", out var g) ? (g.GetString() ?? "") : "";
            int w = body.TryGetProperty("width", out var we) && we.TryGetInt32(out int wv) ? wv : 0;
            int h = body.TryGetProperty("height", out var he) && he.TryGetInt32(out int hv) ? hv : 0;
            int hz = body.TryGetProperty("hz", out var hze) && hze.TryGetInt32(out int hzv) ? hzv : 60;
            int orient = body.TryGetProperty("orientation", out var oe) && oe.TryGetInt32(out int ov) ? ov : 0;
            return Results.Json(svc.ApplyMonitorMode(gdi, w, h, hz, orient));
        });

        app.MapPost("/api/display/full/dpi", (JsonElement body, FullScreenControlService svc) =>
        {
            string gdi = body.TryGetProperty("gdiName", out var g) ? (g.GetString() ?? "") : "";
            int pct = body.TryGetProperty("scalePercent", out var p) && p.TryGetInt32(out int pv) ? pv : 100;
            return Results.Json(svc.ApplyMonitorDpi(gdi, pct));
        });

        app.MapPost("/api/display/full/sdr-white", (JsonElement body, FullScreenControlService svc) =>
        {
            string gdi = body.TryGetProperty("gdiName", out var g) ? (g.GetString() ?? "") : "";
            int nits = body.TryGetProperty("nits", out var n) && n.TryGetInt32(out int nv) ? nv : 200;
            return Results.Json(svc.ApplySdrWhiteLevel(gdi, nits));
        });

        app.MapPost("/api/display/full/acm", (JsonElement body, FullScreenControlService svc) =>
        {
            string gdi = body.TryGetProperty("gdiName", out var g) ? (g.GetString() ?? "") : "";
            bool en = body.TryGetProperty("enabled", out var e) && e.GetBoolean();
            return Results.Json(svc.ApplyAcmState(gdi, en));
        });

        app.MapPost("/api/display/full/icc", (JsonElement body, FullScreenControlService svc) =>
        {
            string key = body.TryGetProperty("icmSubKey", out var k) ? (k.GetString() ?? "") : "";
            bool isHdr = body.TryGetProperty("isHdr", out var h) && h.GetBoolean();
            string prof = body.TryGetProperty("profile", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(svc.SetMonitorIccProfile(key, isHdr, prof));
        });

        app.MapPost("/api/display/full/night-light", (JsonElement body, FullScreenControlService svc) =>
        {
            bool? active = body.TryGetProperty("active", out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False ? a.GetBoolean() : null;
            bool? sched = body.TryGetProperty("scheduleEnabled", out var s) && s.ValueKind is JsonValueKind.True or JsonValueKind.False ? s.GetBoolean() : null;
            int? sh = body.TryGetProperty("startHour", out var shE) && shE.TryGetInt32(out int shV) ? shV : null;
            int? sm = body.TryGetProperty("startMin", out var smE) && smE.TryGetInt32(out int smV) ? smV : null;
            int? eh = body.TryGetProperty("endHour", out var ehE) && ehE.TryGetInt32(out int ehV) ? ehV : null;
            int? em = body.TryGetProperty("endMin", out var emE) && emE.TryGetInt32(out int emV) ? emV : null;
            int? str = body.TryGetProperty("strengthPct", out var stE) && stE.TryGetInt32(out int stV) ? stV : null;
            return Results.Json(svc.ApplyNightLight(active, sched, sh, sm, eh, em, str));
        });

        app.MapPost("/api/display/full/gpu-color", (JsonElement body, FullScreenControlService svc) =>
        {
            int? br = body.TryGetProperty("brightness", out var bE) && bE.TryGetInt32(out int bV) ? bV : null;
            int? co = body.TryGetProperty("contrast", out var cE) && cE.TryGetInt32(out int cV) ? cV : null;
            int? sa = body.TryGetProperty("saturation", out var sE) && sE.TryGetInt32(out int sV) ? sV : null;
            int? hu = body.TryGetProperty("hue", out var hE) && hE.TryGetInt32(out int hV) ? hV : null;
            int? ct = body.TryGetProperty("colorTemp", out var tE) && tE.TryGetInt32(out int tV) ? tV : null;
            bool reset = body.TryGetProperty("reset", out var rE) && rE.GetBoolean();
            return Results.Json(svc.SetGpuColor(br, co, sa, hu, ct, reset));
        });

        app.MapPost("/api/display/full/oled-care", async (JsonElement body, FullScreenControlService svc) =>
        {
            string prop = body.TryGetProperty("property", out var p) ? (p.GetString() ?? "") : "";
            string val = body.TryGetProperty("value", out var v) ? v.ToString() : "";
            return Results.Json(await svc.SetExtendedOledCareRegisterAsync(prop, val));
        });

        app.MapPost("/api/display/full/vrr", (JsonElement body, FullScreenControlService svc) =>
        {
            bool en = body.TryGetProperty("enabled", out var e) && e.GetBoolean();
            return Results.Json(svc.SetGlobalVrr(en));
        });

        app.MapPost("/api/display/full/sleep-timeout", async (JsonElement body, FullScreenControlService svc) =>
        {
            int min = body.TryGetProperty("minutes", out var m) && m.TryGetInt32(out int mv) ? mv : 0;
            return Results.Json(await svc.SetScreenSleepTimeoutAsync(min));
        });

        app.MapPost("/api/display/full/wallpaper-black", (JsonElement body, FullScreenControlService svc) =>
        {
            bool black = body.TryGetProperty("pureBlack", out var b) && b.GetBoolean();
            return Results.Json(svc.SetOledBlackWallpaper(black));
        });
    }
}
