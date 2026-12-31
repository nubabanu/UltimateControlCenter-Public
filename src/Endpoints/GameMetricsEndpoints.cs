using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class GameMetricsEndpoints
{
    public static void MapGameMetricsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/overlay/status", (GameMetricsOverlayService svc) =>
            Results.Json(svc.GetStatus()));

        app.MapPost("/api/overlay/toggle", (JsonElement body, GameMetricsOverlayService svc) =>
        {
            bool? vis = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("visible", out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
                ? v.GetBoolean()
                : null;
            string? mode = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("mode", out var m) ? m.GetString() : null;
            return Results.Json(svc.ToggleOverlay(vis, mode));
        });

        app.MapPost("/api/overlay/config", (GameOverlayConfig cfg, GameMetricsOverlayService svc) =>
            Results.Json(svc.UpdateConfig(cfg)));

        app.MapGet("/api/overlay/game-stats", (GameMetricsOverlayService svc) =>
            Results.Json(svc.GetGameStats()));

        app.MapPost("/api/overlay/game-stats/clear", (JsonElement body, GameMetricsOverlayService svc) =>
        {
            string? exe = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exeName", out var e) ? e.GetString() : null;
            return Results.Json(svc.ClearGameStats(exe));
        });

        app.MapPost("/api/overlay/game-stats/archive-baseline", (JsonElement body, GameMetricsOverlayService svc) =>
        {
            string? exe = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exeName", out var e) ? e.GetString() : null;
            return Results.Json(svc.ArchivePreFixBaseline(exe));
        });

        app.MapPost("/api/overlay/fixes/rtss-review", (JsonElement body, GamesCoopAndOverlaysService games) =>
            Results.Json(games.PreviewGameCap(body.ValueKind==JsonValueKind.Object && body.TryGetProperty("exeName",out var exe)?exe.ToString():"")));

        app.MapPost("/api/overlay/game-stats/quick-fix", async (JsonElement body, GameAutoDiagnosticsService diag, GameMetricsOverlayService svc) =>
        {
            string exe = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exeName", out var e) ? (e.GetString() ?? "").Trim() : "";
            string gameName = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("gameName", out var g) ? (g.GetString() ?? exe).Trim() : exe;
            bool archiveBaseline = !(body.ValueKind == JsonValueKind.Object && body.TryGetProperty("archiveBaseline", out var ab) && ab.ValueKind == JsonValueKind.False);
            if (string.IsNullOrEmpty(exe))
                return Results.Json(new { ok = false, message = "exeName is required." });

            var fixPayload = JsonSerializer.SerializeToElement(new
            {
                exeName = exe,
                gameName,
                review=body.TryGetProperty("review",out var review)?review:JsonSerializer.SerializeToElement(new {}),
                fixId = "quick_rtss_vrr_cap",
                title = $"Lock Display-Aware RTSS VRR Cap (230 / 460 / 116 FPS) for {gameName}",
                actionType = "setRtssCap",
                @params = new { exeName = exe, cap240 = 230, cap480 = 460, cap120 = 116 }
            });
            var fixRes = await diag.ApplyFixAsync(fixPayload);
            var status=JsonSerializer.SerializeToElement(fixRes);
            if(!status.TryGetProperty("ok",out var success) || success.ValueKind!=JsonValueKind.True ||
               status.TryGetProperty("changed",out var changed) && changed.ValueKind==JsonValueKind.False)
                return Results.Json(fixRes);
            object? archRes = archiveBaseline ? svc.ArchivePreFixBaseline(exe) : null;
            return Results.Json(new
            {
                ok = true,
                exeName = exe,
                fixResult = fixRes,
                archiveResult = archRes,
                message = status.GetProperty("message").ToString()+
                    (archiveBaseline && archRes!=null && JsonSerializer.SerializeToElement(archRes).TryGetProperty("ok",out var archived) &&
                     archived.ValueKind==JsonValueKind.True?" Baseline archived.":archiveBaseline?" Baseline archival was not confirmed.":"")
            });
        });

        app.MapPost("/api/overlay/game-stats/import-capframex", (GameMetricsOverlayService svc) =>
            Results.Json(svc.ImportCapFrameXCaptures()));

        // v7.78 Auto-Diagnostics, PCGamingWiki Fix Finder, Undoable Apply & Before/After Verification
        app.MapGet("/api/overlay/diagnose", async (string? exe, string? name, string? pcgw, GameAutoDiagnosticsService diag) =>
            Results.Json(await diag.DiagnoseAndFindFixesAsync(exe, name, pcgw != "0")));

        app.MapPost("/api/overlay/fixes/apply", async (JsonElement body, GameAutoDiagnosticsService diag) =>
            Results.Json(await diag.ApplyFixAsync(body)));

        app.MapPost("/api/overlay/fixes/revert", async (JsonElement body, GameAutoDiagnosticsService diag) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("recordId", out var r) ? (r.GetString() ?? "") : "";
            return Results.Json(await diag.RevertFixAsync(id));
        });

        app.MapGet("/api/overlay/fixes/history", (string? exe, GameAutoDiagnosticsService diag) =>
            Results.Json(diag.GetFixHistory(exe)));

        app.MapPost("/api/overlay/fixes/verify", (JsonElement body, GameAutoDiagnosticsService diag) =>
        {
            string exe = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exeName", out var e) ? (e.GetString() ?? "") : "";
            return Results.Json(diag.VerifyLatestRun(exe));
        });

        app.MapGet("/api/overlay/fixes/ini-scan", (string? exe, string? name, string? path, GameAutoDiagnosticsService diag) =>
            Results.Json(diag.GetIniTweaksReport(exe ?? "", name ?? "", path)));

        // v7.80 On-Demand Local AI (llama.cpp Vulkan, :18080, 0 MB idle VRAM) Fix Summarizer
        app.MapGet("/api/overlay/ai/status", (GameAutoDiagnosticsService diag) =>
            Results.Json(diag.GetLocalAiStatus()));

        app.MapPost("/api/overlay/diagnose/ai-summary", async (JsonElement body, GameAutoDiagnosticsService diag) =>
        {
            string exe = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exeName", out var e) ? (e.GetString() ?? "") : "";
            string name = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "") : "";
            return Results.Json(await diag.SummarizeFixesWithLocalAiAsync(exe, name));
        });
    }
}
