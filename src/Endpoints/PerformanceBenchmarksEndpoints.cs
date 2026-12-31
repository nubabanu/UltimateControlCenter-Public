using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class PerformanceBenchmarksEndpoints
{
    public static void MapPerformanceBenchmarksEndpoints(this WebApplication app)
    {
        app.MapGet("/api/benchmarks/overview", (PerformanceBenchmarkLabService lab) =>
            Results.Json(lab.GetLabOverview()));

        app.MapPost("/api/benchmarks/compare-game", (JsonElement body, PerformanceBenchmarkLabService lab) =>
        {
            string exe = body.TryGetProperty("exeName", out var e) ? (e.GetString() ?? "") : "";
            string? beforeId = body.TryGetProperty("beforeSessionId", out var b) ? b.GetString() : null;
            string? afterId = body.TryGetProperty("afterSessionId", out var a) ? a.GetString() : null;
            return Results.Json(lab.CompareGameSessions(exe, beforeId, afterId));
        });

        app.MapPost("/api/benchmarks/tag-session", (JsonElement body, PerformanceBenchmarkLabService lab) =>
        {
            string exe = body.TryGetProperty("exeName", out var e) ? (e.GetString() ?? "") : "";
            string sid = body.TryGetProperty("sessionId", out var s) ? (s.GetString() ?? "") : "";
            string lbl = body.TryGetProperty("label", out var l) ? (l.GetString() ?? "") : "";
            return Results.Json(lab.TagGameSession(exe, sid, lbl));
        });

        app.MapPost("/api/benchmarks/game-capture/start", async (JsonElement body, PerformanceBenchmarkLabService lab) =>
        {
            int dur = body.TryGetProperty("durationSec", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : 60;
            int cd = body.TryGetProperty("countdownSec", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 3;
            string? lbl = body.TryGetProperty("label", out var l) ? l.GetString() : null;
            string? exe = body.TryGetProperty("targetExe", out var t) ? t.GetString() : null;
            return Results.Json(await lab.StartInGameBenchmarkAsync(dur, cd, lbl, exe));
        });

        app.MapPost("/api/benchmarks/game-capture/stop", (PerformanceBenchmarkLabService lab) =>
            Results.Json(lab.CancelInGameBenchmark()));

        app.MapGet("/api/benchmarks/game-capture/status", (PerformanceBenchmarkLabService lab) =>
            Results.Json(new { ok = true, state = lab.GetCaptureStatus() }));

        app.MapPost("/api/benchmarks/micro/run", async (JsonElement body, PerformanceBenchmarkLabService lab) =>
        {
            string? lbl = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("label", out var l) ? l.GetString() : null;
            return Results.Json(await lab.RunWholePcMicroBenchmarkAsync(lbl));
        });

        app.MapPost("/api/benchmarks/micro/tag", (JsonElement body, PerformanceBenchmarkLabService lab) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string lbl = body.TryGetProperty("label", out var l) ? (l.GetString() ?? "") : "";
            return Results.Json(lab.TagMicroBenchmarkRun(id, lbl));
        });

        app.MapPost("/api/benchmarks/revert-tweak", async (JsonElement body, PerformanceBenchmarkLabService lab) =>
        {
            string? ledgerId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("ledgerId", out var l) ? l.GetString() : null;
            string? fixId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("diagFixId", out var f) ? f.GetString() : null;
            return Results.Json(await lab.RevertRegressionTweakAsync(ledgerId, fixId));
        });

        app.MapPost("/api/benchmarks/dismiss-regression", (PerformanceBenchmarkLabService lab) =>
            Results.Json(lab.DismissRegressionAlert()));
    }
}
