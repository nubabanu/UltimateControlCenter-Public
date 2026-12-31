using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class AiAssistantEndpoints
{
    private static readonly JsonSerializerOptions SseJsonOpts = new(JsonSerializerDefaults.Web);

    public static void MapAiAssistantEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/assistant/status", (AiAssistantService ai) =>
            Results.Json(ai.GetStatus()));

        app.MapGet("/api/assistant/test-backend", async (AiAssistantService ai) =>
            Results.Json(await ai.TestBackendHealthAsync()));

        app.MapPost("/api/assistant/config", (AiAssistantConfig cfg, AiAssistantService ai) =>
            Results.Json(ai.UpdateConfig(cfg)));

        app.MapGet("/api/assistant/history", (AiAssistantService ai) =>
            Results.Json(ai.GetHistory()));

        app.MapPost("/api/assistant/history/clear", (AiAssistantService ai) =>
            Results.Json(ai.ClearHistory()));

        app.MapPost("/api/assistant/stop", (AiAssistantService ai) =>
            Results.Json(ai.StopServer()));

        app.MapPost("/api/assistant/chat", async (JsonElement body, AiAssistantService ai) =>
            Results.Json(await ai.ChatAsync(body)));

        app.MapPost("/api/assistant/chat-stream", async (HttpContext ctx, AiAssistantService ai) =>
        {
            JsonElement body;
            try
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
                body = doc.RootElement.Clone();
            }
            catch
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ctx.Response.WriteAsJsonAsync(new { ok = false, message = "Invalid JSON request body." });
                return;
            }

            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-cache";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";

            var writeLock = new SemaphoreSlim(1, 1);
            async Task EmitAsync(string evt, object payload)
            {
                await writeLock.WaitAsync(ctx.RequestAborted);
                try
                {
                    string json = JsonSerializer.Serialize(new { type = evt, data = payload }, SseJsonOpts);
                    await ctx.Response.WriteAsync($"data: {json}\n\n", ctx.RequestAborted);
                    await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                }
                catch { }
                finally { writeLock.Release(); }
            }

            await ai.ChatStreamAsync(body, EmitAsync, ctx.RequestAborted);
        });

        app.MapGet("/api/assistant/prompt-preview", (HttpRequest req, AiAssistantService ai) =>
        {
            string inc = req.Query["includeRig"].ToString();
            bool includeRig = inc == "1" || string.Equals(inc, "true", StringComparison.OrdinalIgnoreCase);
            return Results.Json(ai.BuildCompiledSystemPromptPreview(includeRig));
        });

        app.MapGet("/api/assistant/tools", (AiAssistantService ai) =>
            Results.Json(ai.GetToolsManifest()));

        app.MapPost("/api/assistant/tools/selection", (JsonElement body, AiAssistantService ai) =>
            Results.Json(ai.UpdateToolSelection(body)));

        app.MapPost("/api/assistant/tools/execute", async (JsonElement body, AiAssistantService ai) =>
            Results.Json(await ai.ExecuteToolDirectFromUiAsync(body)));

        app.MapPost("/api/assistant/models/list-remote", async (JsonElement body, AiHybridRouterAndVisionService router, CancellationToken ct) =>
        {
            string? providerId = null;
            string? baseUrl = null;
            string? apiKey = null;
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("providerId", out var p) && p.ValueKind == JsonValueKind.String) providerId = p.GetString();
                else if (body.TryGetProperty("id", out var pid) && pid.ValueKind == JsonValueKind.String) providerId = pid.GetString();
                else if (body.TryGetProperty("provider", out var pr) && pr.ValueKind == JsonValueKind.String) providerId = pr.GetString();

                if (body.TryGetProperty("baseUrl", out var b) && b.ValueKind == JsonValueKind.String) baseUrl = b.GetString();
                else if (body.TryGetProperty("customBaseUrl", out var cb) && cb.ValueKind == JsonValueKind.String) baseUrl = cb.GetString();

                if (body.TryGetProperty("apiKey", out var k) && k.ValueKind == JsonValueKind.String) apiKey = k.GetString();
                else if (body.TryGetProperty("customApiKey", out var ck) && ck.ValueKind == JsonValueKind.String) apiKey = ck.GetString();
            }
            return Results.Json(await router.ListProviderModelsAsync(providerId, baseUrl, apiKey, ct));
        });

        app.MapPost("/api/assistant/prompt-presets/save", (JsonElement body, AiAssistantService ai) =>
            Results.Json(ai.SavePromptPreset(body)));

        app.MapPost("/api/assistant/prompt-presets/delete", (JsonElement body, AiAssistantService ai) =>
        {
            string id = "";
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String) id = i.GetString() ?? "";
                else if (body.TryGetProperty("presetId", out var pi) && pi.ValueKind == JsonValueKind.String) id = pi.GetString() ?? "";
            }
            return Results.Json(ai.DeletePromptPreset(id));
        });

        app.MapPost("/api/assistant/models/download", (JsonElement body, AiAssistantService ai) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("modelId", out var m) ? (m.GetString() ?? "") : "";
            return Results.Json(ai.StartModelDownload(id));
        });

        app.MapPost("/api/assistant/backend/install", async (JsonElement body, AiAssistantService ai) =>
        {
            string flavor = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("flavor", out var f) ? (f.GetString() ?? "auto") : "auto";
            return Results.Json(await ai.InstallLlamaBackendAsync(flavor));
        });

        app.MapPost("/api/assistant/models/pause", (AiAssistantService ai) =>
            Results.Json(ai.PauseModelDownload()));

        app.MapPost("/api/assistant/models/delete", (JsonElement body, AiAssistantService ai) =>
        {
            string fn = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("fileName", out var f) ? (f.GetString() ?? "") : "";
            return Results.Json(ai.DeleteModelFile(fn));
        });

        app.MapPost("/api/assistant/models/hf-inspect", async (JsonElement body, AiAssistantService ai) =>
        {
            string input = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("input", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(await ai.InspectHuggingFaceAsync(input));
        });

        app.MapPost("/api/assistant/models/hf-search", async (JsonElement body, AiAssistantService ai, CancellationToken ct) =>
        {
            string q = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("query", out var qEl) ? (qEl.GetString() ?? "") : "";
            return Results.Json(await ai.SearchHuggingFaceGgufAsync(q, ct));
        });

        app.MapGet("/api/assistant/hybrid/status", (AiHybridRouterAndVisionService router) =>
            Results.Json(router.GetMaskedConfigStatus()));

        app.MapPost("/api/assistant/hybrid/config", (JsonElement body, AiHybridRouterAndVisionService router) =>
            Results.Json(router.UpdateConfig(body)));

        app.MapGet("/api/assistant/hybrid/probe", async (AiHybridRouterAndVisionService router, CancellationToken ct) =>
            Results.Json(await router.ProbeAllBackendsAsync(ct)));

        app.MapPost("/api/assistant/hybrid/probe-one", async (JsonElement body, AiHybridRouterAndVisionService router, CancellationToken ct) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("providerId", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(await router.ProbeSingleProviderAsync(id, ct));
        });

        app.MapPost("/api/assistant/hybrid/reset-cooldowns", (JsonElement body, AiHybridRouterAndVisionService router) =>
        {
            string? id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("providerId", out var p) ? p.GetString() : null;
            return Results.Json(router.ResetCircuitBreakers(id));
        });

        app.MapPost("/api/assistant/hybrid/reset-defaults", (AiHybridRouterAndVisionService router) =>
            Results.Json(router.ResetHybridDefaults()));

        app.MapPost("/api/assistant/hybrid/provider/add", (JsonElement body, AiHybridRouterAndVisionService router) =>
            Results.Json(router.AddCustomCloudProvider(body)));

        app.MapPost("/api/assistant/hybrid/provider/remove", (JsonElement body, AiHybridRouterAndVisionService router) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(router.RemoveCloudProvider(id));
        });

        app.MapPost("/api/assistant/vision-diagnose", async (JsonElement body, AiAssistantService ai, CancellationToken ct) =>
            Results.Json(await ai.DiagnoseScreenshotAsync(body, ct)));

        app.MapPost("/api/assistant/models/custom/add", (JsonElement body, AiAssistantService ai) =>
            Results.Json(ai.AddCustomModel(body)));

        app.MapPost("/api/assistant/models/custom/remove", (JsonElement body, AiAssistantService ai) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("modelId", out var m) ? (m.GetString() ?? "") : "";
            return Results.Json(ai.RemoveCustomModel(id));
        });

        app.MapPost("/api/assistant/execute-action", async (JsonElement body, AiAssistantService ai) =>
        {
            string msgId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("messageId", out var m) ? (m.GetString() ?? "") : "";
            bool cancel = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("cancel", out var c) && c.ValueKind == JsonValueKind.True;
            return Results.Json(await ai.ExecutePendingActionAsync(msgId, cancel));
        });

        // Managed AMD Lemonade Server (:13305 & :8000) Lifecycle, VRAM Eviction & Reranking
        app.MapPost("/api/ai/lemonade/start", async (AiHybridRouterAndVisionService router, CancellationToken ct) =>
            Results.Json(await router.StartManagedLemonadeServerAsync(ct)));

        app.MapPost("/api/ai/lemonade/stop", async (AiHybridRouterAndVisionService router) =>
            Results.Json(await router.StopManagedLemonadeServerAsync()));

        app.MapPost("/api/ai/lemonade/unload", async (AiHybridRouterAndVisionService router, CancellationToken ct) =>
            Results.Json(await router.UnloadLemonadeModelsAsync(ct)));

        app.MapPost("/api/ai/lemonade/rerank", async (JsonElement body, AiHybridRouterAndVisionService router, CancellationToken ct) =>
        {
            string query = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String
                ? (q.GetString() ?? "")
                : "";
            var docs = new List<string>();
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("documents", out var dArr) && dArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in dArr.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                        docs.Add(item.GetString() ?? "");
                    else
                        docs.Add(item.ToString());
                }
            }
            return Results.Json(await router.RerankWithLemonadeAsync(query, docs, ct));
        });
    }
}
