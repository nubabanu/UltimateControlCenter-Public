using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class SelfDoctorEndpoints
{
    public static void MapSelfDoctorEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/diagnostics/doctor", (HttpRequest req, SystemCrashAndSelfDoctorService doctor) =>
            Results.Json(doctor.GetFullDiagnosticReport(req.Query["refresh"] == "1")));

        app.MapPost("/api/diagnostics/repair", async (JsonElement body, SystemCrashAndSelfDoctorService doctor) =>
        {
            string action = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("action", out var a)
                ? (a.GetString() ?? "")
                : "";
            return Results.Json(await doctor.ApplyRepairAsync(action, body));
        });

        app.MapPost("/api/diagnostics/ui-error", (JsonElement body, SystemCrashAndSelfDoctorService doctor) =>
            Results.Json(doctor.RecordFrontendError(body)));

        // Pillar 6: Live Built-In Hardware & Subsystem Self-Test (BIST — All OR Single Probe!)
        app.MapGet("/api/diagnostics/self-test", async (HttpRequest req, LiveSubsystemBistService bist, SystemCrashAndSelfDoctorService doctor) =>
        {
            bool apiSweep = req.Query["apiSweep"] != "0";
            bool gdiCheck = req.Query["gdi"] != "0";
            bool autoHeal = req.Query["autoHeal"] != "0";
            string? probeId = req.Query["probeId"].FirstOrDefault();
            var rep = await bist.RunFullSelfTestAsync(apiSweep, gdiCheck, autoHeal, probeId);
            doctor.InvalidateCache();
            return Results.Json(rep);
        });

        // Live Runtime Fault Bus snapshot (lightweight poll for TopBar badge & Self-Doctor)
        app.MapGet("/api/diagnostics/faults", (HttpRequest req) =>
        {
            bool includeResolved = req.Query["all"] != "0";
            return Results.Json(SubsystemFaultBus.GetSnapshot(includeResolved, sanitize: false));
        });

        app.MapPost("/api/diagnostics/faults/resolve", (JsonElement body, SystemCrashAndSelfDoctorService doctor) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string note = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("note", out var n) ? (n.GetString() ?? "Marked resolved by user") : "Marked resolved by user";
            bool ok = SubsystemFaultBus.ResolveById(id, note);
            doctor.InvalidateCache();
            return Results.Json(new { ok, id, message = ok ? $"Marked fault '{id}' resolved." : $"Fault '{id}' not found." });
        });

        app.MapPost("/api/diagnostics/faults/dismiss", (JsonElement body, SystemCrashAndSelfDoctorService doctor) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            bool ok = SubsystemFaultBus.DismissById(id);
            doctor.InvalidateCache();
            return Results.Json(new { ok, id, message = ok ? $"Dismissed fault '{id}'." : $"Fault '{id}' not found." });
        });

        app.MapPost("/api/diagnostics/faults/clear", (JsonElement body, SystemCrashAndSelfDoctorService doctor) =>
        {
            bool onlyResolved = body.ValueKind == JsonValueKind.Object
                && body.TryGetProperty("onlyResolved", out var r)
                && r.ValueKind == JsonValueKind.True;
            SubsystemFaultBus.ClearAll(unresolvedToo: !onlyResolved);
            doctor.InvalidateCache();
            return Results.Json(new { ok = true, message = onlyResolved ? "Cleared resolved faults." : "Cleared Runtime Fault Bus." });
        });

        app.MapPost("/api/diagnostics/findings/acknowledge", (JsonElement body, SystemCrashAndSelfDoctorService doctor) =>
        {
            string? id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? i.GetString() : null;
            string? title = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("title", out var t) ? t.GetString() : null;
            string? domain = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("domain", out var d) ? d.GetString() : null;
            string? mode = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("mode", out var m) ? m.GetString() : null;
            bool ack = !(body.ValueKind == JsonValueKind.Object && body.TryGetProperty("acknowledged", out var a) && a.ValueKind == JsonValueKind.False);
            return Results.Json(doctor.AcknowledgeFinding(id, title, domain, ack, mode));
        });

        // 1-Click Sanitized Friend Debug Bundle (zero usernames/PC names/tokens)
        app.MapGet("/api/diagnostics/debug-bundle", async (LiveSubsystemBistService bist) =>
            Results.Json(await bist.BuildSanitizedDebugBundleAsync()));

        // =========================================================================
        // v10.9 ZERO-LLM COMPLETE SELF-SERVICE TROUBLESHOOTING WORKBENCH
        // =========================================================================
        app.MapGet("/api/diagnostics/workbench/audio-chain", (SelfTroubleshootingWorkbenchService wb) =>
            Results.Json(wb.InspectAudioMicSignalChain()));

        app.MapGet("/api/diagnostics/workbench/input-tracer", (SelfTroubleshootingWorkbenchService wb) =>
            Results.Json(wb.InspectInputAndHotkeyTracer()));

        app.MapGet("/api/diagnostics/workbench/conflicts", (SelfTroubleshootingWorkbenchService wb) =>
            Results.Json(wb.ScanConflictsAndBloat()));

        app.MapGet("/api/diagnostics/workbench/timeline", (SelfTroubleshootingWorkbenchService wb) =>
            Results.Json(wb.GetTimelineAndChangeLedger()));

        app.MapPost("/api/diagnostics/workbench/wizard", async (JsonElement body, SelfTroubleshootingWorkbenchService wb) =>
        {
            string sym = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("symptomId", out var s) ? (s.GetString() ?? "") : "";
            string target = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("targetGame", out var t) ? (t.GetString() ?? "") : "";
            return Results.Json(await wb.RunSymptomWizardAsync(sym, target));
        });

        app.MapPost("/api/diagnostics/workbench/preflight/game", (JsonElement body, SelfTroubleshootingWorkbenchService wb) =>
        {
            string name = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "Game") : "Game";
            string dir = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("dir", out var d) ? (d.GetString() ?? "") : "";
            string exe = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exe", out var e) ? (e.GetString() ?? "") : "";
            string src = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("source", out var sc) ? (sc.GetString() ?? "PC") : "PC";
            return Results.Json(new { ok = true, result = wb.PreflightInspectSingleGame(name, dir, exe, src) });
        });

        app.MapGet("/api/diagnostics/workbench/preflight/library", (SelfTroubleshootingWorkbenchService wb) =>
            Results.Json(wb.PreflightScanAllInstalledGames()));

        app.MapPost("/api/diagnostics/workbench/action", async (JsonElement body, SelfTroubleshootingWorkbenchService wb) =>
        {
            string action = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
            return Results.Json(await wb.ExecuteWorkbenchActionAsync(action, body));
        });

        // =========================================================================
        // v10.43 HOME & SCENES UNIFIED READY-TO-GO COMMAND DECK
        // (Live Hardware + Peripherals State • Active Problems/Crashes • Things To Do for Peak Performance & Experience)
        // =========================================================================
        app.MapGet("/api/overview/command-deck", async (
            HttpRequest req,
            SelfTroubleshootingWorkbenchService wb,
            PerformanceDriversService perf,
            CompanionSetupService setup,
            GamesCoopAndOverlaysService games,
            CollectionsAndMusicDlService musicDl,
            InputTuningService input) =>
        {
            bool refresh = req.Query["refresh"] == "1";
            return Results.Json(await wb.BuildHomeCommandDeckSnapshotAsync(perf, setup, games, musicDl, input, refresh));
        });

        app.MapPost("/api/overview/command-deck/action", async (
            JsonElement body,
            SelfTroubleshootingWorkbenchService wb,
            PerformanceDriversService perf,
            CompanionSetupService setup,
            GamesCoopAndOverlaysService games,
            CollectionsAndMusicDlService musicDl,
            InputTuningService input) =>
        {
            string action = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("action", out var a)
                ? (a.GetString() ?? "")
                : "";
            return Results.Json(await wb.ExecuteHomeCommandDeckActionAsync(action, body, perf, setup, games, musicDl, input));
        });
    }
}
