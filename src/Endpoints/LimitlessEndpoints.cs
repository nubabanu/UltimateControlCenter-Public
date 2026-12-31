using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class LimitlessEndpoints
{
    public static void MapLimitlessEndpoints(this WebApplication app)
    {
        // 1. Engine-Specific Performance Modules (UE4/5, Creation, RE, REDengine)
        app.MapPost("/api/limitless/engine-apply", (EngineTuneRequest req, LimitlessEngineOptimizerService svc) =>
            Results.Json(svc.ApplyEnginePerformanceProfile(req)));

        app.MapPost("/api/limitless/engine-revert", (JsonElement body, LimitlessEngineOptimizerService svc) =>
        {
            string gid = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            return Results.Json(svc.RevertEngineProfile(gid));
        });

        // 2. Portable Upscaler DLL Scanner & Backup-Protected Updater
        app.MapGet("/api/limitless/dll-scan", (HttpRequest req, LimitlessEngineOptimizerService svc) =>
            Results.Json(svc.ScanUpscalerDlls(req.Query["overrideRoot"].FirstOrDefault())));

        app.MapPost("/api/limitless/dll-update", (JsonElement body, LimitlessEngineOptimizerService svc) =>
        {
            string target = body.TryGetProperty("targetDllPath", out var t) ? (t.GetString() ?? "") : "";
            string repl = body.TryGetProperty("replacementDllPath", out var r) ? (r.GetString() ?? "") : "";
            string game = body.TryGetProperty("gameLabel", out var g) ? (g.GetString() ?? "") : "";
            return Results.Json(svc.ReplaceDllWithBackup(target, repl, game));
        });

        app.MapPost("/api/limitless/dll-revert", (JsonElement body, LimitlessEngineOptimizerService svc) =>
        {
            string gid = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            return Results.Json(svc.RevertDllUpdate(gid));
        });

        // 3. Official OptiScaler GitHub Release Check & Spatial FSR1/CAS Fallback
        app.MapGet("/api/limitless/optiscaler-release", async (LimitlessEngineOptimizerService svc) =>
            Results.Json(await svc.GetLatestOptiScalerReleaseAsync()));

        app.MapPost("/api/limitless/optiscaler-download", async (JsonElement body, LimitlessEngineOptimizerService svc) =>
        {
            string? target = body.TryGetProperty("targetGameDir", out var t) ? t.GetString() : null;
            bool skipProxy = !body.TryGetProperty("skipIfProxyExists", out var sp) || sp.GetBoolean();
            return Results.Json(await svc.DownloadAndStageOptiScalerAsync(target, skipProxy));
        });

        app.MapPost("/api/limitless/spatial-cas-stage", (JsonElement body, LimitlessEngineOptimizerService svc) =>
        {
            string? dir = body.TryGetProperty("targetGameDir", out var d) ? d.GetString() : null;
            return Results.Json(svc.StageSpatialCasPreset(dir));
        });

        // 4. System-Level Frame-Pacing Inspector & CPU Core Affinity
        app.MapGet("/api/limitless/frame-pacing", (LimitlessEngineOptimizerService svc) =>
            Results.Json(svc.GetSystemFramePacingState()));

        app.MapPost("/api/limitless/cpu-affinity", (JsonElement body, LimitlessEngineOptimizerService svc) =>
        {
            string proc = body.TryGetProperty("processName", out var p) ? (p.GetString() ?? "") : "";
            string mode = body.TryGetProperty("mode", out var m) ? (m.GetString() ?? "firstHalf") : "firstHalf";
            return Results.Json(svc.SetProcessCpuAffinity(proc, mode));
        });

        // 5. Automated Before/After CapFrameX Benchmark Comparator
        app.MapGet("/api/limitless/benchmark-compare", (HttpRequest req, LimitlessEngineOptimizerService svc) =>
        {
            string? gn = req.Query["gameName"].FirstOrDefault();
            string? bf = req.Query["beforeFile"].FirstOrDefault();
            string? af = req.Query["afterFile"].FirstOrDefault();
            string? ed = req.Query["extraCaptureDir"].FirstOrDefault();
            return Results.Json(svc.CompareCapFrameXBenchmarks(gn, bf, af, ed));
        });
    }
}
