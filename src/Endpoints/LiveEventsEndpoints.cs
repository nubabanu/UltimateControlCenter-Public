using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class LiveEventsEndpoints
{
    public static void MapLiveEventsEndpoints(this IEndpointRouteBuilder app)
    {
        // Real-time Server-Sent Events push stream (zero polling latency, automatic catch-up via sinceSeq)
        app.MapGet("/api/events/stream", async (HttpContext ctx) =>
        {
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-cache, no-store";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            ctx.Response.Headers["Connection"] = "keep-alive";

            long sinceSeq = 0;
            if (long.TryParse(ctx.Request.Query["sinceSeq"].FirstOrDefault(), out long parsedSeq) && parsedSeq > 0)
                sinceSeq = parsedSeq;

            var ct = ctx.RequestAborted;
            var (subId, reader) = LiveEventBus.Subscribe();
            try
            {
                // Initial handshake with current sequence cursor
                string hello = JsonSerializer.Serialize(new { ok = true, latestSeq = LiveEventBus.GetLatestSeq() }, LiveEventBus.CamelJsonOpts);
                await ctx.Response.WriteAsync($"event: ready\ndata: {hello}\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);

                // Replay any events missed while reconnecting
                if (sinceSeq > 0)
                {
                    foreach (var missed in LiveEventBus.GetEventsSince(sinceSeq, 40))
                    {
                        string payload = JsonSerializer.Serialize(missed, LiveEventBus.CamelJsonOpts);
                        await ctx.Response.WriteAsync($"id: {missed.Seq}\nevent: live_event\ndata: {payload}\n\n", ct);
                    }
                    await ctx.Response.Body.FlushAsync(ct);
                }

                // Push live events with periodic 20s keepalive comment so proxies/WebView2 never stall
                while (!ct.IsCancellationRequested)
                {
                    using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    pingCts.CancelAfter(TimeSpan.FromSeconds(20));
                    try
                    {
                        if (await reader.WaitToReadAsync(pingCts.Token))
                        {
                            while (reader.TryRead(out var ev))
                            {
                                string payload = JsonSerializer.Serialize(ev, LiveEventBus.CamelJsonOpts);
                                await ctx.Response.WriteAsync($"id: {ev.Seq}\nevent: live_event\ndata: {payload}\n\n", ct);
                            }
                            await ctx.Response.Body.FlushAsync(ct);
                        }
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        await ctx.Response.WriteAsync($": ping {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\n\n", ct);
                        await ctx.Response.Body.FlushAsync(ct);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                LiveEventBus.Unsubscribe(subId);
            }
        });

        app.MapGet("/api/events/history", (HttpRequest req, AutoOptimizerAndNotificationsService notif) =>
        {
            string cat = req.Query["category"].FirstOrDefault() ?? "all";
            int limit = int.TryParse(req.Query["limit"].FirstOrDefault(), out int l) ? l : 120;
            return Results.Json(new
            {
                ok = true,
                latestSeq = LiveEventBus.GetLatestSeq(),
                events = LiveEventBus.GetHistory(cat, limit),
                notifState = notif.GetFullNotificationsState()
            });
        });

        app.MapPost("/api/events/clear", () =>
        {
            int cleared = LiveEventBus.ClearHistory();
            return Results.Json(new { ok = true, cleared, message = $"Cleared {cleared} event(s) from Live Event History." });
        });

        app.MapPost("/api/events/test", (JsonElement body, LiveEventBusService bus) =>
        {
            string kind = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("kind", out var kEl)
                ? (kEl.GetString() ?? "applied")
                : "applied";
            return Results.Json(bus.FireTestEvent(kind));
        });

        app.MapPost("/api/events/emit-ui", (JsonElement body) =>
        {
            string cat = body.TryGetProperty("category", out var cEl) ? (cEl.GetString() ?? "action_applied") : "action_applied";
            string title = body.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
            string summary = body.TryGetProperty("summary", out var sEl) ? (sEl.GetString() ?? "") : "";
            string severity = body.TryGetProperty("severity", out var svEl) ? (svEl.GetString() ?? "info") : "info";
            string beforeVal = body.TryGetProperty("beforeValue", out var bEl) ? (bEl.GetString() ?? "") : "";
            string afterVal = body.TryGetProperty("afterValue", out var aEl) ? (aEl.GetString() ?? "") : "";
            var details = body.TryGetProperty("details", out var dEl) && dEl.ValueKind == JsonValueKind.Array
                ? dEl.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => !string.IsNullOrWhiteSpace(x)).ToList()
                : null;
            var refreshes = body.TryGetProperty("refreshTargets", out var rEl) && rEl.ValueKind == JsonValueKind.Array
                ? rEl.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => !string.IsNullOrWhiteSpace(x)).ToList()
                : null;
            var ev = LiveEventBus.Emit(cat, title, summary, severity, beforeVal, afterVal, details, refreshes, source: "UI");
            return Results.Json(new { ok = true, @event = ev });
        });
    }
}
