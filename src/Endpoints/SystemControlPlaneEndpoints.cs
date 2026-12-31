using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class SystemControlPlaneEndpoints
{
    public static void MapSystemControlPlaneEndpoints(this IEndpointRouteBuilder app)
    {
        // Overview: Equalizer APO + HDR Peak-Nits Quick-Sync pills + Companion Dependency Matrix + Checkpoint summary
        app.MapGet("/api/system-control/overview", (HttpRequest req, SystemControlPlaneService svc) =>
            Results.Json(svc.GetControlPlaneOverview(req.Query["refresh"] == "1")));

        // 1-Click Verify & Repair All Companions
        app.MapPost("/api/system-control/companions/verify-repair", async (SystemControlPlaneService svc) =>
            Results.Json(await svc.VerifyAndRepairAllCompanionsAsync()));

        // 1-Click Sync / Elevated Repair for Display-Aware RTSS Global + Per-Game VRR Caps & PassiveWait=0
        app.MapPost("/api/system-control/rtss-vrr/sync", async (SystemControlPlaneService svc) =>
            Results.Json(await svc.SyncOrRepairRtssVrrCapsAsync(allowInteractiveUac: true)));

        // Live Global RTSS VRR Policy Configure (ON/OFF with active uncap, Auto VRR, Uncapped Safe/All, Custom FPS)
        app.MapPost("/api/system-control/rtss-vrr/configure", async (JsonElement body, SystemControlPlaneService svc) =>
            Results.Json(await svc.ConfigureRtssVrrPolicyAsync(body)));

        // 1-Click "Test All Connections" Health Matrix (parallel latency probe)
        app.MapPost("/api/system-control/connections/test-all", async (SystemControlPlaneService svc, CancellationToken ct) =>
            Results.Json(await svc.TestAllConnectionsAsync(ct)));

        // Automatic & 1-Click Configuration Checkpoints
        app.MapGet("/api/system-control/checkpoints", (SystemControlPlaneService svc) =>
            Results.Json(svc.ListCheckpoints()));

        app.MapPost("/api/system-control/checkpoints/create", (JsonElement body, SystemControlPlaneService svc) =>
        {
            string label = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("label", out var l)
                ? (l.GetString() ?? "")
                : "Manual Configuration Checkpoint";
            return Results.Json(svc.CreateCheckpoint(label, "manual"));
        });

        app.MapPost("/api/system-control/checkpoints/restore", (JsonElement body, SystemControlPlaneService svc) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            List<string>? sections = null;
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("selectedSections", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                sections = arr.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            }
            return Results.Json(svc.RestoreCheckpoint(id, sections, createPreRestoreBackup: true));
        });

        app.MapPost("/api/system-control/checkpoints/delete", (JsonElement body, SystemControlPlaneService svc) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteCheckpoint(id));
        });

        // Visual Before -> After Diff Preview & Selective Apply (Friend Pack / Blueprint / Checkpoint)
        app.MapPost("/api/system-control/diff/preview", (JsonElement body, SystemControlPlaneService svc) =>
        {
            string kind = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("kind", out var k)
                ? (k.GetString() ?? "friendpack")
                : "friendpack";
            return Results.Json(svc.BuildVisualDiffPreview(kind, body));
        });

        app.MapPost("/api/system-control/diff/apply", async (JsonElement body, SystemControlPlaneService svc) =>
        {
            string kind = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("kind", out var k)
                ? (k.GetString() ?? "friendpack")
                : "friendpack";
            return Results.Json(await svc.ApplySelectiveDiffImportAsync(kind, body));
        });

        // Power-User Live Config JSON Inspector & Schema Validator
        app.MapGet("/api/system-control/configs", (SystemControlPlaneService svc) =>
            Results.Json(svc.ListInspectableConfigs()));

        app.MapGet("/api/system-control/configs/read", (HttpRequest req, SystemControlPlaneService svc) =>
        {
            string id = req.Query["id"].FirstOrDefault() ?? "pc-profile";
            bool redact = req.Query["redact"] == "1";
            return Results.Json(svc.ReadConfigFile(id, redact));
        });

        app.MapPost("/api/system-control/configs/validate", (JsonElement body, SystemControlPlaneService svc) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string content = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("content", out var c) ? (c.GetString() ?? "") : "";
            return Results.Json(svc.ValidateConfigContent(id, content));
        });

        app.MapPost("/api/system-control/configs/save", (JsonElement body, SystemControlPlaneService svc) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string content = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("content", out var c) ? (c.GetString() ?? "") : "";
            return Results.Json(svc.SaveConfigContent(id, content));
        });

        // Granular "Reset This Section Only to Optimal Defaults"
        app.MapPost("/api/system-control/reset-section", async (JsonElement body, SystemControlPlaneService svc) =>
        {
            string sec = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("sectionId", out var s) ? (s.GetString() ?? "") : "";
            return Results.Json(await svc.ResetSectionToOptimalDefaultsAsync(sec));
        });

        // 1-Click Master Heal & Verify System Sweep
        app.MapPost("/api/system-control/master-heal", async (SystemControlPlaneService svc) =>
            Results.Json(await svc.RunMasterHealAndVerifySweepAsync()));

        // Live UCC Subsystem Resource Monitor & Startup/Watcher Profiler
        app.MapGet("/api/system-control/telemetry", (SystemControlPlaneService svc) =>
            Results.Json(svc.GetLiveSubsystemTelemetryAndWatcherProfile()));

        app.MapPost("/api/system-control/links/register", (JsonElement body) =>
            body.ValueKind == JsonValueKind.Object && body.TryGetProperty("registerMissing", out var confirmed) && confirmed.ValueKind == JsonValueKind.True
                ? Results.Json(Program.UserProtocolStatus(true))
                : Results.Json(new {ok=false, message="Review the missing URL handlers first."}));

        app.MapPost("/api/system-control/watchers/toggle", (JsonElement body, SystemControlPlaneService svc) =>
        {
            string key = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? (k.GetString() ?? "") : "";
            if (body.ValueKind!=JsonValueKind.Object || !body.TryGetProperty("enabled", out var e)
                || e.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return Results.Json(new { ok=false, message="Choose enable or disable." });
            bool enabled = e.GetBoolean();
            return Results.Json(svc.ToggleBackgroundWatcherInstant(key, enabled));
        });

        // 1-Click Sanitized Diagnostic Support Bundle (.zip download)
        app.MapGet("/api/system-control/support-bundle.zip", async (SystemControlPlaneService svc) =>
        {
            byte[] zipBytes = await svc.BuildSanitizedSupportBundleZipAsync();
            string fileName = $"UCC-Sanitized-Support-Bundle-{DateTime.UtcNow:yyyy-MM-dd}.zip";
            return Results.File(zipBytes, "application/zip", fileName);
        });
    }
}
