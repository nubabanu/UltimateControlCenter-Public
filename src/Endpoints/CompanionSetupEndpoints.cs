using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class CompanionSetupEndpoints
{
    public static void MapCompanionSetupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/setup/companions", (HttpRequest req, CompanionSetupService setup) =>
        {
            bool refresh = req.Query["refresh"].FirstOrDefault() is "1" or "true";
            return Results.Json(setup.GetCompanionsState(refresh));
        });

        app.MapGet("/api/setup/hardware", async (GameMetricsOverlayService overlay, CancellationToken ct) =>
            Results.Json(await HardwareCompanions.ScanAsync(overlay,ct)));

        app.MapPost("/api/setup/hardware/open", async (HardwareCompanions.OpenRequest request, HttpContext context, CancellationToken ct) =>
        {
            var a=context.Connection.RemoteIpAddress;
            if(a==null || !System.Net.IPAddress.IsLoopback(a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Json(await Task.Run(()=>HardwareCompanions.Open(request),ct));
        });

        app.MapGet("/api/setup/evidence", async (CompanionSetupService setup, GameMetricsOverlayService overlay) =>
            Results.Json(await setup.ReadCompanionEvidenceAsync(overlay)));

        app.MapGet("/api/setup/status", (CompanionSetupService setup) =>
            Results.Json(setup.GetJobStatus()));

        app.MapPost("/api/setup/install", (JsonElement body, CompanionSetupService setup) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            return Results.Json(setup.StartInstallSingle(id));
        });

        app.MapPost("/api/setup/install-all", (CompanionSetupService setup) =>
            Results.Json(setup.StartInstallAllMissing()));

        app.MapPost("/api/setup/install-batch", (JsonElement body, CompanionSetupService setup) =>
        {
            var ids = new List<string>();
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var el in arr.EnumerateArray()) if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString())) ids.Add(el.GetString()!);
            return Results.Json(setup.StartInstallBatch(ids));
        });

        app.MapPost("/api/setup/update-installed", (JsonElement body, CompanionSetupService setup) =>
            Results.Json(setup.StartUpdateInstalled(CompanionReview.Approvals(body))));

        app.MapPost("/api/setup/uninstall", async (JsonElement body, CompanionSetupService setup) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            return Results.Json(await setup.UninstallSingleAsync(id));
        });

        app.MapPost("/api/setup/install-pack", (JsonElement body, CompanionSetupService setup) =>
        {
            string packId = body.TryGetProperty("packId", out var pEl) ? (pEl.GetString() ?? "") : "";
            return Results.Json(setup.StartInstallPack(packId));
        });

        app.MapPost("/api/setup/configure", async (JsonElement body, CompanionSetupService setup) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            return Results.Json(await setup.AutoConfigureToolAsync(id, allowInteractiveUac: true));
        });

        app.MapPost("/api/setup/auto-configure-all", async (CompanionSetupService setup) =>
            Results.Json(await setup.AutoConfigureAllInstalledAsync()));

        app.MapPost("/api/setup/launch", (JsonElement body, CompanionSetupService setup) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            bool folder = body.TryGetProperty("folder", out var fEl) && fEl.ValueKind == JsonValueKind.True;
            return Results.Json(setup.LaunchCompanion(id, folder));
        });

        app.MapGet("/api/setup/readiness", (
            CompanionSetupService setup,
            AiAssistantService ai,
            GameMetricsOverlayService overlay,
            HardwareAndTvService hwTv,
            GamesCoopAndOverlaysService games,
            CollectionsAndMusicDlService musicDl) =>
            Results.Json(setup.BuildPcReadinessReport(ai, overlay, hwTv, games, musicDl)));

        app.MapPost("/api/setup/readiness/fix", async (
            JsonElement body,
            CompanionSetupService setup,
            AiAssistantService ai,
            GameMetricsOverlayService overlay,
            CollectionsAndMusicDlService musicDl) =>
        {
            string action = body.TryGetProperty("action", out var aEl) ? (aEl.GetString() ?? "") : "";
            return Results.Json(await setup.RunReadinessAutoFixAsync(action, ai, overlay, musicDl, body));
        });

        app.MapPost("/api/setup/mpv-tier", async (JsonElement body, CompanionSetupService setup) =>
        {
            string? tier = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("tier", out var tEl) ? tEl.GetString() : null;
            bool force = body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("forceRewrite", out var fEl) || fEl.GetBoolean();
            return Results.Json(await setup.ConfigureMpvForHardwareAsync(tier, force));
        });

        app.MapPost("/api/setup/friend-one-click", async (
            JsonElement body,
            CompanionSetupService setup,
            AiAssistantService ai,
            UniversalAutoOptimizerService autoOpt) =>
        {
            bool Chosen(string key)=>body.ValueKind==JsonValueKind.Object && body.TryGetProperty(key,out var item) && item.ValueKind==JsonValueKind.True;
            return Results.Json(await setup.RunFriendOneClickSetupAsync(Chosen("includeModsAndHdr"),Chosen("includePcAutoOptimize"),ai,autoOpt,Chosen("includeAi")));
        });

        // All-PC Windows Software Updater (winget upgrade across every installed program on the PC)
        app.MapGet("/api/setup/system-updates", async (HttpRequest req, CompanionSetupService setup) =>
        {
            bool refresh = req.Query["refresh"].FirstOrDefault() is "1" or "true";
            return Results.Json(await setup.ScanAllSystemWingetUpgradesAsync(refresh));
        });

        app.MapGet("/api/setup/system-updates/status", (CompanionSetupService setup) =>
            Results.Json(setup.GetSystemWingetUpdateJobStatus()));

        app.MapPost("/api/setup/system-updates/apply", async (JsonElement body, CompanionSetupService setup) =>
        {
            bool includeRunning = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("includeRunning", out var ir) && ir.ValueKind == JsonValueKind.True;
            return Results.Json(await setup.StartSystemWingetUpdateJobAsync(CompanionReview.Approvals(body), includeRunning));
        });

        app.MapPost("/api/setup/system-updates/cancel", (CompanionSetupService setup) =>
            Results.Json(setup.CancelSystemWingetUpdateJob()));

        // 1-Click In-Place Python 3.15+ & Librosa Audio Analyzer Venv Upgrade / Atomic Rebuild
        app.MapPost("/api/setup/audio-analyzer/rebuild", async (JsonElement body, CompanionSetupService setup) =>
        {
            bool force = body.ValueKind != JsonValueKind.Object
                || !body.TryGetProperty("forceRebuild", out var fEl)
                || fEl.ValueKind != JsonValueKind.False;
            return Results.Json(await setup.RebuildOrUpgradeAudioAnalyzerVenvAsync(force));
        });
    }
}
