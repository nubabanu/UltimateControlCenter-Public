using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class EcosystemHubEndpoints
{
    public static void MapEcosystemHubEndpoints(this IEndpointRouteBuilder app)
    {
        // =====================================================================
        // 1. OPT-IN SENTRY TELEMETRY & IN-APP SILENT SELF-UPDATER
        // =====================================================================
        app.MapGet("/api/ecosystem/telemetry/status", (SentryTelemetryAndUpdaterService svc) =>
            Results.Json(svc.GetTelemetryStatus()));

        app.MapPost("/api/ecosystem/telemetry/config", (JsonElement body, SentryTelemetryAndUpdaterService svc) =>
            Results.Json(svc.UpdateTelemetryConfig(body)));

        app.MapPost("/api/ecosystem/telemetry/test", async (SentryTelemetryAndUpdaterService svc) =>
            Results.Json(await svc.SendTestPingAsync()));

        app.MapPost("/api/ecosystem/telemetry/clear", (SentryTelemetryAndUpdaterService svc) =>
            Results.Json(svc.ClearLocalTraces()));

        app.MapGet("/api/ecosystem/updater/progress", (SentryTelemetryAndUpdaterService svc) =>
            Results.Json(svc.GetTransfer()));

        app.MapGet("/api/ecosystem/updater/status", (SentryTelemetryAndUpdaterService svc) =>
            Results.Json(svc.GetUpdaterStatus()));

        app.MapPost("/api/ecosystem/updater/config", (JsonElement body, SentryTelemetryAndUpdaterService svc) =>
            Results.Json(svc.UpdateUpdaterConfig(body)));

        app.MapPost("/api/ecosystem/updater/check", async (SentryTelemetryAndUpdaterService svc, CancellationToken ct) =>
            Results.Json(await svc.CheckForUpdateAsync(ct)));

        app.MapPost("/api/ecosystem/updater/apply", async (HttpResponse response, JsonElement body, SentryTelemetryAndUpdaterService svc, CancellationToken ct) =>
        {
            string? zipPath = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("zipPath", out var z) ? z.GetString() : null;
            string? dlUrl = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("downloadUrl", out var d) ? d.GetString() : null;
            string? sha = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("expectedSha256", out var s) ? s.GetString() : null;
            bool dry = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("dryRunOnly", out var dr) && dr.ValueKind == JsonValueKind.True;
            string? offerId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("offerId", out var o) ? o.GetString() : null;
            return MaintenanceCenter.InstallerResponse(response, await svc.ApplyStagedUpdateAsync(zipPath, dlUrl, sha, dry, ct, offerId));
        });

        app.MapPost("/api/ecosystem/updater/rollback", (HttpResponse response, SentryTelemetryAndUpdaterService svc) =>
            MaintenanceCenter.InstallerResponse(response, svc.RollbackToPreviousVersion()));

        // =====================================================================
        // 1B. IN-APP FRAMEWORK, PACKAGE & CLOUD DEPLOY STUDIO + FRIEND CLOUD SYNC
        // =====================================================================
        app.MapGet("/api/devops/status", async (HttpRequest req, MaintainerDevOpsAndCloudDeployService devops) =>
        {
            bool checkOutdated = req.Query["checkOutdated"].FirstOrDefault() is "1" or "true";
            return Results.Json(await devops.GetStatusAsync(checkOutdated));
        });


        app.MapPost("/api/devops/sync-friend-cloud", async (MaintainerDevOpsAndCloudDeployService devops, CancellationToken ct) =>
            Results.Json(await devops.SyncFriendCloudAndCheckReleaseAsync(ct)));

        // =====================================================================
        // 2. HOUSEHOLD MULTI-ACCOUNT SWITCHER
        // =====================================================================
        app.MapGet("/api/ecosystem/profiles/state", (HttpRequest req, HouseholdProfilesService svc, TasteDiscoveryAndSpaceService taste) =>
            Results.Json(svc.GetState(taste, req.Query["full"].FirstOrDefault() is "1" or "true")));

        app.MapPost("/api/ecosystem/profiles/settings", (JsonElement body, HouseholdProfilesService svc) =>
            Results.Json(svc.UpdateSettings(body)));

        app.MapPost("/api/ecosystem/profiles/upsert", (JsonElement body, HouseholdProfilesService svc) =>
            Results.Json(svc.UpsertProfile(body)));

        app.MapPost("/api/ecosystem/profiles/delete", (JsonElement body, HouseholdProfilesService svc) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteProfile(id));
        });

        app.MapPost("/api/ecosystem/profiles/switch", (JsonElement body, HouseholdProfilesService svc) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("profileId", out var i) ? (i.GetString() ?? "") : "";
            bool? sw = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("switchSteamAutoLogin", out var s) && s.ValueKind is JsonValueKind.True or JsonValueKind.False ? s.GetBoolean() : null;
            return Results.Json(svc.SwitchActiveProfile(id, sw));
        });

        // =====================================================================
        // 3. ZERO-TAILSCALE CLOUD PARTY RELAY & E2E ENCRYPTED SYNC
        // =====================================================================
        app.MapGet("/api/ecosystem/cloud-party/status", (CloudPartyAndSyncService svc) =>
            Results.Json(svc.GetStatus()));

        app.MapPost("/api/ecosystem/cloud-party/config", (JsonElement body, CloudPartyAndSyncService svc) =>
            Results.Json(svc.UpdateConfig(body)));

        app.MapGet("/api/ecosystem/cloud-party/probe", async (CloudPartyAndSyncService svc, CancellationToken ct) =>
            Results.Json(await svc.ProbeRelayHealthAsync(ct)));

        app.MapPost("/api/ecosystem/cloud-party/probe-backup-kv", async (CloudPartyAndSyncService svc, CancellationToken ct) =>
            Results.Json(await svc.ProbeBackupKvRelayAsync(ct)));

        app.MapPost("/api/ecosystem/cloud-party/connect", async (JsonElement body, CloudPartyAndSyncService svc, CancellationToken ct) =>
        {
            string? nick = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("nickname", out var n) ? n.GetString() : null;
            string? code = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("shareCode", out var c) ? c.GetString() : null;
            if (!string.IsNullOrWhiteSpace(code))
                return Results.Json(await svc.JoinCloudRoomByCodeAsync(code, nick, ct));
            return Results.Json(await svc.ConnectCloudRoomAsync(nick, ct));
        });

        app.MapPost("/api/ecosystem/cloud-party/disconnect", (CloudPartyAndSyncService svc) =>
            Results.Json(svc.DisconnectCloudRoom()));

        app.MapPost("/api/ecosystem/cloud-party/sync/push", async (JsonElement body, CloudPartyAndSyncService svc, CancellationToken ct) =>
        {
            string slot = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("slot", out var s) ? (s.GetString() ?? "coop_bundle") : "coop_bundle";
            return Results.Json(await svc.PushEncryptedSyncBundleAsync(slot, ct));
        });

        app.MapPost("/api/ecosystem/cloud-party/sync/pull", async (JsonElement body, CloudPartyAndSyncService svc, CancellationToken ct) =>
        {
            string slot = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("slot", out var s) ? (s.GetString() ?? "coop_bundle") : "coop_bundle";
            bool prev = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("previewOnly", out var p) && p.ValueKind == JsonValueKind.True;
            return Results.Json(await svc.PullEncryptedSyncBundleAsync(slot, prev, ct));
        });

        app.MapPost("/api/ecosystem/cloud-party/sync/restore-bak", (JsonElement body, CloudPartyAndSyncService svc) =>
        {
            string slot = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("slot", out var s) ? (s.GetString() ?? "all") : "all";
            return Results.Json(svc.RestoreSyncBackups(slot));
        });

        // =====================================================================
        // 4. MOBILE COUCH REMOTE PWA, VOICE COPILOT & AWAY-FROM-PC ALERTS
        // =====================================================================
        app.MapGet("/api/ecosystem/remote-voice/status", (MobileRemoteAndVoiceAlertsService svc) =>
            Results.Json(svc.GetStatus()));

        app.MapPost("/api/ecosystem/remote-voice/config", (JsonElement body, MobileRemoteAndVoiceAlertsService svc) =>
            Results.Json(svc.UpdateConfig(body)));

        app.MapPost("/api/ecosystem/voice/command", async (JsonElement body, MobileRemoteAndVoiceAlertsService svc, CancellationToken ct) =>
        {
            string transcript = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("transcript", out var t) ? (t.GetString() ?? "") : "";
            bool? speak = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("speakReply", out var s) && s.ValueKind is JsonValueKind.True or JsonValueKind.False ? s.GetBoolean() : null;
            return Results.Json(await svc.ExecuteVoiceCommandAsync(transcript, speak, ct));
        });

        app.MapPost("/api/ecosystem/voice/listen", async (JsonElement body, MobileRemoteAndVoiceAlertsService svc, CancellationToken ct) =>
        {
            int? secs = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("durationSec", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : null;
            bool? speak = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("speakReply", out var s) && s.ValueKind is JsonValueKind.True or JsonValueKind.False ? s.GetBoolean() : null;
            return Results.Json(await svc.ListenFromLocalMicAsync(secs, speak, ct));
        });

        app.MapPost("/api/ecosystem/voice/install-whisper", async (JsonElement body, MobileRemoteAndVoiceAlertsService svc, CancellationToken ct) =>
        {
            string tier = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("tier", out var t) ? (t.GetString() ?? "base") : "base";
            return Results.Json(await svc.InstallOrEnsureWhisperAsync(tier, ct));
        });

        app.MapPost("/api/ecosystem/voice/mic-start", (JsonElement body, MobileRemoteAndVoiceAlertsService svc) =>
        {
            string? lang = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("lang", out var l) ? l.GetString() : null;
            return Results.Json(svc.StartInteractiveMicCapture(lang));
        });

        app.MapGet("/api/ecosystem/voice/mic-status", (MobileRemoteAndVoiceAlertsService svc) =>
            Results.Json(svc.GetInteractiveMicStatus()));

        app.MapPost("/api/ecosystem/voice/mic-stop", async (JsonElement body, MobileRemoteAndVoiceAlertsService svc, CancellationToken ct) =>
        {
            bool execCmd = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("executeCommand", out var e) && e.ValueKind == JsonValueKind.True;
            bool? speak = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("speakReply", out var s) && s.ValueKind is JsonValueKind.True or JsonValueKind.False ? s.GetBoolean() : null;
            return Results.Json(await svc.StopAndTranscribeInteractiveMicAsync(execCmd, speak, ct));
        });

        app.MapPost("/api/ecosystem/voice/mic-cancel", (MobileRemoteAndVoiceAlertsService svc) =>
            Results.Json(svc.CancelInteractiveMicCapture()));

        app.MapPost("/api/ecosystem/voice/speak", async (JsonElement body, MobileRemoteAndVoiceAlertsService svc) =>
        {
            string text = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("text", out var t) ? (t.GetString() ?? "") : "";
            string? lang = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("lang", out var l) ? l.GetString() : null;
            bool ok = await svc.SpeakTextMultilingualAsync(text, lang);
            return Results.Json(new { ok, isSpeaking = svc.IsSpeaking, detectedLang = MobileRemoteAndVoiceAlertsService.DetectTextLanguage(text, lang) });
        });

        app.MapPost("/api/ecosystem/voice/stop-speaking", (MobileRemoteAndVoiceAlertsService svc) =>
            Results.Json(svc.StopSpeaking()));

        app.MapPost("/api/ecosystem/alerts/test", async (JsonElement body, MobileRemoteAndVoiceAlertsService svc, CancellationToken ct) =>
        {
            string cat = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("category", out var c) ? (c.GetString() ?? "test") : "test";
            string title = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("title", out var t) ? (t.GetString() ?? "UCC Away Alert Test") : "UCC Away Alert Test";
            string msg = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("message", out var m) ? (m.GetString() ?? "Rig alert pipeline verified cleanly!") : "Rig alert pipeline verified cleanly!";
            string? ch = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("channel", out var chEl) ? chEl.GetString() : null;
            return Results.Json(await svc.SendAlertAsync(cat, title, msg, testMode: true, ct, channelOnly: ch));
        });

        // Localhost preview routes for Mobile Couch Remote PWA (no session token needed for /remote HTML; PIN-protected for /remote/api/*)
        app.MapGet("/remote", (MobileRemoteAndVoiceAlertsService svc) =>
            Results.Content(MobileRemoteAndVoiceAlertsService.BuildMobileRemoteHtml("", svc.GetTelemetryRefreshMs()), "text/html; charset=utf-8"));
        app.MapGet("/remote/manifest.webmanifest", () =>
            Results.Content(MobileRemoteAndVoiceAlertsService.BuildMobileManifestJson(), "application/manifest+json; charset=utf-8"));
        app.MapGet("/remote/api/telemetry", (HttpRequest req, MobileRemoteAndVoiceAlertsService svc) =>
        {
            string pin = req.Headers["X-Remote-Pin"].FirstOrDefault() ?? req.Query["pin"].FirstOrDefault() ?? "";
            if (!svc.ValidateRemotePin(pin)) return Results.Unauthorized();
            return Results.Json(svc.GetLiveMobileTelemetrySnapshot());
        });
        app.MapPost("/remote/api/action", async (HttpRequest req, JsonElement body, MobileRemoteAndVoiceAlertsService svc) =>
        {
            string pin = req.Headers["X-Remote-Pin"].FirstOrDefault() ?? req.Query["pin"].FirstOrDefault() ?? "";
            if (!svc.ValidateRemotePin(pin)) return Results.Unauthorized();
            string act = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
            string val = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("value", out var v) ? (v.GetString() ?? "") : "";
            return Results.Json(await svc.ExecuteMobileRemoteActionAsync(act, val));
        });

        // =====================================================================
        // 5. MEDIA BRIDGE, FREESOUND SOUND STUDIO & FREEBIES/WISHLIST DEAL RADAR
        // =====================================================================
        app.MapGet("/api/ecosystem/media-deals/config", (MediaBridgeAndDealsService svc) =>
            Results.Json(svc.GetConfigState()));

        app.MapPost("/api/ecosystem/media-deals/config", (JsonElement body, MediaBridgeAndDealsService svc) =>
            Results.Json(svc.UpdateConfig(body)));

        app.MapPost("/api/ecosystem/media/resolve", async (JsonElement body, MediaBridgeAndDealsService svc, CancellationToken ct) =>
        {
            string title = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("title", out var t) ? (t.GetString() ?? "") : "";
            string kind = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("kind", out var k) ? (k.GetString() ?? "ost") : "ost";
            return Results.Json(await svc.ResolveTrailerOrOstAsync(title, kind, ct));
        });

        app.MapPost("/api/ecosystem/media/spotify-bridge", async (JsonElement body, MediaBridgeAndDealsService svc, CancellationToken ct) =>
        {
            string input = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("input", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(await svc.ImportSpotifyOrTextPlaylistAsync(input, ct));
        });

        app.MapPost("/api/ecosystem/media/spotify-save-playlist", (JsonElement body, MediaBridgeAndDealsService svc) =>
        {
            string name = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("playlistName", out var n) ? (n.GetString() ?? "") : "";
            var paths = new List<string>();
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("localPaths", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                    if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                        paths.Add(el.GetString()!);
            }
            return Results.Json(svc.SaveMatchedSpotifyPlaylistToCollections(name, paths));
        });

        app.MapPost("/api/ecosystem/media/spotify-queue-missing", async (JsonElement body, MediaBridgeAndDealsService svc) =>
        {
            string name = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("playlistName", out var n) ? (n.GetString() ?? "") : "";
            string qual = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("quality", out var q) ? (q.GetString() ?? "flac") : "flac";
            var queries = new List<string>();
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("queries", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                    if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                        queries.Add(el.GetString()!);
            }
            return Results.Json(await svc.QueueMissingSpotifyTracksAsync(name, queries, qual));
        });

        app.MapPost("/api/ecosystem/sounds/assign-local", (JsonElement body, MediaBridgeAndDealsService svc) =>
        {
            string path = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("filePath", out var p) ? (p.GetString() ?? "") : "";
            string slot = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("eventSlot", out var s) ? (s.GetString() ?? "achievement") : "achievement";
            return Results.Json(svc.AssignLocalSoundFile(path, slot));
        });

        app.MapPost("/api/ecosystem/sounds/search", async (JsonElement body, MediaBridgeAndDealsService svc, CancellationToken ct) =>
        {
            string q = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("query", out var qEl) ? (qEl.GetString() ?? "") : "";
            return Results.Json(await svc.SearchFreesoundAsync(q, ct));
        });

        app.MapPost("/api/ecosystem/sounds/download", async (JsonElement body, MediaBridgeAndDealsService svc, CancellationToken ct) =>
        {
            string url = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("previewUrl", out var u) ? (u.GetString() ?? "") : "";
            string name = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("name", out var n) ? (n.GetString() ?? "sound") : "sound";
            string slot = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("eventSlot", out var s) ? (s.GetString() ?? "achievement") : "achievement";
            return Results.Json(await svc.DownloadFreesoundAndAssignAsync(url, name, slot, ct));
        });

        app.MapPost("/api/ecosystem/sounds/preview", (JsonElement body, MediaBridgeAndDealsService svc) =>
        {
            string style = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("style", out var s) ? (s.GetString() ?? "ps5") : "ps5";
            string slot = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("eventSlot", out var sl) ? (sl.GetString() ?? "achievement") : "achievement";
            int vol = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("volumePct", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 70;
            bool apply = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("apply", out var a) && a.ValueKind == JsonValueKind.True;
            return Results.Json(svc.PreviewAndApplySoundTheme(style, slot, vol, apply));
        });

        app.MapPost("/api/ecosystem/sounds/bulk", (JsonElement body, MediaBridgeAndDealsService svc) =>
        {
            string act = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
            string? style = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("style", out var s) ? s.GetString() : null;
            return Results.Json(svc.ApplySoundThemeBulk(act, style));
        });

        app.MapPost("/api/ecosystem/sounds/delete-custom", (JsonElement body, MediaBridgeAndDealsService svc) =>
        {
            string fn = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("fileName", out var f) ? (f.GetString() ?? "") : "";
            return Results.Json(svc.DeleteCustomSoundFile(fn));
        });

        app.MapGet("/api/ecosystem/deals/radar", async (HttpRequest req, MediaBridgeAndDealsService svc, CancellationToken ct) =>
        {
            bool force = req.Query["force"].FirstOrDefault() == "1";
            return Results.Json(await svc.GetDealsAndFreebiesRadarAsync(force, ct));
        });
    }
}
