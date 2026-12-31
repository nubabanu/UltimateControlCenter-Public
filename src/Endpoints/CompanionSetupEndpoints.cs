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
        {
            var ids = new List<string>();
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var el in arr.EnumerateArray()) if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString())) ids.Add(el.GetString()!);
            else if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(idEl.GetString()))
                ids.Add(idEl.GetString()!);
            return Results.Json(setup.StartUpdateInstalled(ids.Count > 0 ? ids : null));
        });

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
            return Results.Json(await setup.RunReadinessAutoFixAsync(action, ai, overlay, musicDl));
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
            bool includeMods = body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("includeModsAndHdr", out var mEl) || mEl.GetBoolean();
            bool includeOpt = body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("includePcAutoOptimize", out var oEl) || oEl.GetBoolean();
            return Results.Json(await setup.RunFriendOneClickSetupAsync(includeMods, includeOpt, ai, autoOpt));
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
            var ids = new List<string>();
            bool includeRunning = false;
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                        if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                            ids.Add(el.GetString()!);
                }
                else if (body.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(idEl.GetString()))
                {
                    ids.Add(idEl.GetString()!);
                }

                if (body.TryGetProperty("includeRunning", out var ir) && ir.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    includeRunning = ir.GetBoolean();
            }
            return Results.Json(await setup.StartSystemWingetUpdateJobAsync(ids.Count > 0 ? ids : null, includeRunning));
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
