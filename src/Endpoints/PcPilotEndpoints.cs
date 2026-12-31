using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class PcPilotEndpoints
{
    public static void MapPcPilotEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/pilot/status", (PcPilotService pilot) =>
            Results.Json(pilot.GetStatusSnapshot()));

        app.MapPost("/api/pilot/config", (JsonElement body, PcPilotService pilot) =>
        {
            var updated = pilot.UpdateConfig(body);
            return Results.Json(new { ok = true, config = updated, status = pilot.GetStatusSnapshot() });
        });

        app.MapGet("/api/pilot/resume-profile", (PcPilotService pilot) =>
            Results.Json(new { ok = true, profile = pilot.GetResumeProfile() }));

        app.MapPost("/api/pilot/resume-profile", (PcPilotResumeProfile profile, PcPilotService pilot) =>
            Results.Json(new { ok = true, profile = pilot.UpdateResumeProfile(profile) }));

        app.MapPost("/api/pilot/missions/start", (JsonElement body, PcPilotService pilot) =>
        {
            string goal = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("goal", out var g) && g.ValueKind == JsonValueKind.String
                ? (g.GetString() ?? "").Trim()
                : "";
            string playbook = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("playbook", out var pb) && pb.ValueKind == JsonValueKind.String
                ? (pb.GetString() ?? "desktop").Trim()
                : "desktop";
            string source = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String
                ? (s.GetString() ?? "ui").Trim()
                : "ui";

            if (string.IsNullOrWhiteSpace(goal))
                return Results.Json(new { ok = false, message = "Mission goal is required." });
            if (!pilot.IsEnabled)
                return Results.Json(new { ok = false, message = "PC Pilot is currently OFF. Enable it first." });

            _ = Task.Run(() => pilot.StartMissionAsync(goal, source, playbook, CancellationToken.None));
            return Results.Json(new { ok = true, message = $"Started PC Pilot mission ({playbook})." });
        });

        app.MapPost("/api/pilot/missions/kill", (JsonElement body, PcPilotService pilot) =>
        {
            string reason = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String
                ? (r.GetString() ?? "ui_button")
                : "ui_button";
            var (ok, msg) = pilot.TriggerKillSwitch(reason);
            return Results.Json(new { ok, message = msg });
        });

        app.MapPost("/api/pilot/missions/approve", (JsonElement body, PcPilotService pilot) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("approvalId", out var a) && a.ValueKind == JsonValueKind.String
                ? (a.GetString() ?? "")
                : "";
            var (ok, msg) = pilot.ApprovePendingStep(id);
            return Results.Json(new { ok, message = msg });
        });

        app.MapPost("/api/pilot/missions/deny", (JsonElement body, PcPilotService pilot) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("approvalId", out var a) && a.ValueKind == JsonValueKind.String
                ? (a.GetString() ?? "")
                : "";
            var (ok, msg) = pilot.DenyPendingStep(id);
            return Results.Json(new { ok, message = msg });
        });

        app.MapGet("/api/pilot/missions/history", (HttpRequest req, PcPilotService pilot) =>
        {
            int limit = int.TryParse(req.Query["limit"].FirstOrDefault(), out int l) ? l : 20;
            return Results.Json(new { ok = true, runs = pilot.GetRecentRuns(limit) });
        });

        app.MapGet("/api/pilot/queue", (PcPilotService pilot) =>
            Results.Json(new { ok = true, enabled = pilot.IsChoreQueueEnabled, items = pilot.GetChoreQueue() }));

        app.MapPost("/api/pilot/queue/add", (JsonElement body, PcPilotService pilot) =>
        {
            string goal = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("goal", out var g) && g.ValueKind == JsonValueKind.String
                ? (g.GetString() ?? "").Trim()
                : "";
            string playbook = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("playbook", out var pb) && pb.ValueKind == JsonValueKind.String
                ? (pb.GetString() ?? "desktop").Trim()
                : "desktop";
            if (string.IsNullOrWhiteSpace(goal))
                return Results.Json(new { ok = false, message = "Chore goal is required." });
            var item = pilot.AddChore(goal, playbook);
            return Results.Json(new { ok = true, item, items = pilot.GetChoreQueue() });
        });

        app.MapPost("/api/pilot/queue/remove", (JsonElement body, PcPilotService pilot) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String
                ? (i.GetString() ?? "")
                : "";
            bool removed = pilot.RemoveChore(id);
            return Results.Json(new { ok = removed, items = pilot.GetChoreQueue() });
        });

        app.MapPost("/api/pilot/queue/toggle", (JsonElement body, PcPilotService pilot) =>
        {
            bool enabled = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
            return Results.Json(new { ok = true, enabled = pilot.SetChoreQueueEnabled(enabled) });
        });

        app.MapPost("/api/pilot/admin/install-task", async (PcPilotService pilot, CancellationToken ct) =>
        {
            var (ok, msg) = await pilot.InstallZeroUacAdminTaskAsync(ct);
            return Results.Json(new { ok, message = msg, status = pilot.GetStatusSnapshot() });
        });

        app.MapPost("/api/pilot/admin/remove-task", async (PcPilotService pilot, CancellationToken ct) =>
        {
            var (ok, msg) = await pilot.RemoveZeroUacAdminTaskAsync(ct);
            return Results.Json(new { ok, message = msg, status = pilot.GetStatusSnapshot() });
        });

        app.MapPost("/api/pilot/admin/relaunch-elevated", (PcPilotService pilot) =>
        {
            var (ok, msg, willExit) = pilot.RelaunchElevated();
            return Results.Json(new { ok, message = msg, willExit });
        });

        app.MapGet("/api/pilot/events", async (HttpContext ctx, PcPilotService pilot) =>
        {
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-cache";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";

            try
            {
                await foreach (string payload in pilot.SubscribeEventsAsync(ctx.RequestAborted))
                {
                    await ctx.Response.WriteAsync($"data: {payload}\n\n", ctx.RequestAborted);
                    await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                }
            }
            catch (OperationCanceledException)
            {
                // Client closed SSE stream cleanly
            }
        });
    }
}
