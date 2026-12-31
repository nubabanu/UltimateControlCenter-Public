using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class UserCustomizationEndpoints
{
    public static void MapUserCustomizationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/customization/dashboard", (UserCustomizationAndRulesService svc) =>
            Results.Json(svc.GetFullDashboard()));

        app.MapPost("/api/customization/profile-endpoints", (JsonElement body, UserCustomizationAndRulesService svc) =>
            Results.Json(svc.UpdateProfileAndEndpoints(body)));

        app.MapPost("/api/customization/buttons", (JsonElement body, UserCustomizationAndRulesService svc) =>
            Results.Json(svc.SaveButtonsLayout(body)));

        app.MapPost("/api/customization/links-indexers", (JsonElement body, UserCustomizationAndRulesService svc) =>
            Results.Json(svc.SaveLinksIndexersAndCompanions(body)));

        app.MapPost("/api/customization/services-matrix", (JsonElement body, UserCustomizationAndRulesService svc) =>
            Results.Json(svc.UpdateBackgroundServicesMatrixPatch(body)));

        app.MapPost("/api/customization/tweaks/save", (CustomOptimizationTweak twk, UserCustomizationAndRulesService svc) =>
            Results.Json(svc.SaveCustomTweak(twk)));

        app.MapPost("/api/customization/tweaks/delete", (JsonElement body, UserCustomizationAndRulesService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteCustomTweak(id));
        });

        app.MapPost("/api/customization/tweaks/run", async (JsonElement body, UserCustomizationAndRulesService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string mode = body.TryGetProperty("mode", out var m) ? (m.GetString() ?? "check") : "check";
            return Results.Json(await svc.ExecuteCustomTweakActionAsync(id, mode));
        });

        app.MapPost("/api/customization/tweaks/undo", async (JsonElement body, UserCustomizationAndRulesService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? (i.GetString() ?? "")
                : (body.TryGetProperty("tweakId", out var t) && t.ValueKind == JsonValueKind.String ? (t.GetString() ?? "")
                : (body.TryGetProperty("entryId", out var e) && e.ValueKind == JsonValueKind.String ? (e.GetString() ?? "") : ""));
            return Results.Json(await svc.ExecuteCustomTweakActionAsync(id, "undo"));
        });

        app.MapPost("/api/customization/rules/save", (CustomAutomationRule rule, UserCustomizationAndRulesService svc) =>
            Results.Json(svc.SaveAutomationRule(rule)));

        app.MapPost("/api/customization/rules/delete", (JsonElement body, UserCustomizationAndRulesService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteAutomationRule(id));
        });

        app.MapPost("/api/customization/rules/test", async (JsonElement body, UserCustomizationAndRulesService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(await svc.TestRunAutomationRuleAsync(id));
        });

        app.MapPost("/api/customization/friend-pack/export", (JsonElement body, UserCustomizationAndRulesService svc) =>
        {
            bool sc = !body.TryGetProperty("includeScenes", out var a) || a.ValueKind != JsonValueKind.False;
            bool tw = !body.TryGetProperty("includeTweaks", out var b) || b.ValueKind != JsonValueKind.False;
            bool ln = !body.TryGetProperty("includeLinksAndIndexers", out var c) || c.ValueKind != JsonValueKind.False;
            bool rl = !body.TryGetProperty("includeAutomationRules", out var d) || d.ValueKind != JsonValueKind.False;
            bool inv = !body.TryGetProperty("includePartyInvite", out var e) || e.ValueKind != JsonValueKind.False;
            return Results.Json(svc.ExportSelectiveFriendPack(sc, tw, ln, rl, inv));
        });

        app.MapPost("/api/customization/friend-pack/import", async (JsonElement body, UserCustomizationAndRulesService svc) =>
            Results.Json(await svc.ImportSelectiveFriendPackAsync(body)));

        app.MapPost("/api/customization/portable-zip/build", (UserCustomizationAndRulesService svc, Wave3PartyPacksAndStreamingService wave3) =>
        {
            var res = svc.BuildCleanPortableFriendZip();
            try { wave3.GenerateWdsiPreClearanceBundle(); } catch { }
            return Results.Json(res);
        });

        app.MapPost("/api/customization/portable-exe/build", async (HttpContext ctx, UserCustomizationAndRulesService svc, Wave3PartyPacksAndStreamingService wave3) =>
        {
            string? friendName = null;
            string? preferredUiLang = null;
            bool includeFriendPack = true;
            bool mintScopedToken = true;

            if (ctx.Request.ContentLength is null or > 0)
            {
                try
                {
                    using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
                    var body = doc.RootElement;
                    if (body.ValueKind == JsonValueKind.Object)
                    {
                        if (body.TryGetProperty("friendName", out var fn) && fn.ValueKind == JsonValueKind.String)
                            friendName = fn.GetString();
                        if (body.TryGetProperty("preferredUiLang", out var lang) && lang.ValueKind == JsonValueKind.String)
                            preferredUiLang = lang.GetString();
                        if (body.TryGetProperty("includeFriendPack", out var fp) && fp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            includeFriendPack = fp.GetBoolean();
                        if (body.TryGetProperty("mintScopedToken", out var mt) && mt.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            mintScopedToken = mt.GetBoolean();
                    }
                }
                catch { }
            }

            var res = await svc.BuildAllInOneFriendExeAsync(friendName, preferredUiLang, includeFriendPack, mintScopedToken, ctx.RequestAborted);
            try { wave3.GenerateWdsiPreClearanceBundle(); } catch { }
            return Results.Json(res);
        });

        app.MapPost("/api/customization/wdsi-bundle", (Wave3PartyPacksAndStreamingService wave3) =>
            Results.Json(wave3.GenerateWdsiPreClearanceBundle()));

        app.MapPost("/api/customization/portable-zip/reveal", () =>
        {
            string dist = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "dist");
            Directory.CreateDirectory(dist);
            try { Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{dist}\"", UseShellExecute = true }); } catch { }
            return Results.Json(new { ok = true, path = dist });
        });
    }
}
