using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class SteamParityEndpoints
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static void MapSteamParityEndpoints(this IEndpointRouteBuilder app)
    {
        // --- 1. GAME RECORDING, TIMELINE MARKERS & LOSSLESS MP4 CLIP TRIMMER ---
        app.MapGet("/api/steam-parity/recording/dashboard", (SteamParityService svc) =>
            Results.Json(svc.GetRecordingDashboard()));

        app.MapPost("/api/steam-parity/recording/config", (JsonElement body, SteamParityService svc) =>
        {
            var cfg = JsonSerializer.Deserialize<GameRecordingConfig>(body.GetRawText(), JsonOpts) ?? new GameRecordingConfig();
            return Results.Json(svc.UpdateRecordingConfig(cfg));
        });

        app.MapPost("/api/steam-parity/recording/start", async (JsonElement body, SteamParityService svc) =>
        {
            string? gameName = body.TryGetProperty("gameName", out var g) ? g.GetString() : null;
            string? encoder = body.TryGetProperty("encoder", out var e) ? e.GetString() : null;
            return Results.Json(await svc.StartRecordingAsync(gameName, encoder));
        });

        app.MapPost("/api/steam-parity/recording/stop", async (SteamParityService svc) =>
            Results.Json(await svc.StopRecordingAsync()));

        app.MapPost("/api/steam-parity/recording/replay/toggle", async (JsonElement body, SteamParityService svc) =>
        {
            bool enable = !body.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False;
            return Results.Json(enable ? await svc.StartReplayBufferAsync() : svc.StopReplayBuffer());
        });

        app.MapPost("/api/steam-parity/recording/replay/save", async (JsonElement body, SteamParityService svc) =>
        {
            string? lbl = body.TryGetProperty("label", out var l) ? l.GetString() : null;
            return Results.Json(await svc.SaveReplayClipAsync(lbl));
        });

        app.MapPost("/api/steam-parity/recording/marker", (JsonElement body, SteamParityService svc) =>
        {
            string kind = body.TryGetProperty("kind", out var k) ? (k.GetString() ?? "bookmark") : "bookmark";
            string? label = body.TryGetProperty("label", out var l) ? l.GetString() : null;
            return Results.Json(svc.AddTimelineMarker(kind, label));
        });

        app.MapPost("/api/steam-parity/recording/trim", async (JsonElement body, SteamParityService svc) =>
        {
            string id = body.TryGetProperty("recordingId", out var r) ? (r.GetString() ?? "") : "";
            double start = body.TryGetProperty("startSec", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0;
            double end = body.TryGetProperty("endSec", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 10;
            string? title = body.TryGetProperty("title", out var t) ? t.GetString() : null;
            return Results.Json(await svc.TrimRecordingClipAsync(id, start, end, title));
        });

        app.MapPost("/api/steam-parity/recording/delete", (JsonElement body, SteamParityService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteRecording(id));
        });

        app.MapGet("/api/steam-parity/recording/stream", (HttpRequest req, SteamParityService svc) =>
        {
            string id = req.Query["id"].FirstOrDefault() ?? "";
            string? path = svc.ResolveRecordingStreamFile(id);
            if (string.IsNullOrEmpty(path))
                return Results.NotFound(new { ok = false, message = "Recording file not found." });
            return Results.File(path, "video/mp4", enableRangeProcessing: true);
        });

        // --- 2. IN-GAME NOTES, PINNED TRANSLUCENT WINDOWS & COUNTDOWN TIMER ---
        app.MapGet("/api/steam-parity/notes", (HttpRequest req, SteamParityService svc) =>
        {
            string? gameId = req.Query["gameId"].FirstOrDefault();
            return Results.Json(svc.GetNotesState(gameId));
        });

        app.MapPost("/api/steam-parity/notes/save", (JsonElement body, SteamParityService svc) =>
        {
            var note = JsonSerializer.Deserialize<GameNoteItem>(body.GetRawText(), JsonOpts) ?? new GameNoteItem();
            return Results.Json(svc.SaveGameNote(note));
        });

        app.MapPost("/api/steam-parity/notes/delete", (JsonElement body, SteamParityService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteGameNote(id));
        });

        app.MapPost("/api/steam-parity/notes/checklist", (JsonElement body, SteamParityService svc) =>
        {
            string id = body.TryGetProperty("noteId", out var i) ? (i.GetString() ?? "") : "";
            int line = body.TryGetProperty("lineIndex", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt32() : 0;
            return Results.Json(svc.ToggleNoteChecklist(id, line));
        });

        app.MapPost("/api/steam-parity/notes/toggle-visible", (SteamParityService svc) =>
            Results.Json(svc.TogglePinnedOverlayVisibility()));

        app.MapPost("/api/steam-parity/notes/toggle-clickthrough", (SteamParityService svc) =>
            Results.Json(svc.TogglePinnedClickThrough()));

        app.MapPost("/api/steam-parity/timer", (JsonElement body, SteamParityService svc) =>
        {
            string action = body.TryGetProperty("action", out var a) ? (a.GetString() ?? "set") : "set";
            int? dur = body.TryGetProperty("durationSec", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : null;
            string? lbl = body.TryGetProperty("label", out var l) ? l.GetString() : null;
            bool? pin = body.TryGetProperty("pinnedToOverlay", out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : null;
            bool? chime = body.TryGetProperty("chimeOnFinish", out var c) && c.ValueKind is JsonValueKind.True or JsonValueKind.False ? c.GetBoolean() : null;
            int? op = body.TryGetProperty("opacityPct", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetInt32() : null;
            return Results.Json(svc.ControlInGameTimer(action, dur, lbl, pin, chime, op));
        });

        // --- 3. STORAGE MANAGER & 1-CLICK CROSS-DRIVE GAME MOVER ---
        app.MapGet("/api/steam-parity/storage", (HttpRequest req, SteamParityService svc) =>
            Results.Json(svc.GetStorageManagerOverview(req.Query["refresh"].FirstOrDefault() == "1")));

        app.MapPost("/api/steam-parity/storage/move", async (JsonElement body, SteamParityService svc) =>
        {
            string gameId = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            string drive = body.TryGetProperty("targetDrive", out var d) ? (d.GetString() ?? "") : "";
            bool dryRun = body.TryGetProperty("dryRun", out var dr) && dr.ValueKind == JsonValueKind.True;
            return Results.Json(await svc.MoveGameAcrossDrivesAsync(gameId, drive, dryRun));
        });

        // --- 4. STEAM INPUT PER-GAME CONTROLLER REMAPPER & RADIAL MENU ---
        app.MapGet("/api/steam-parity/input", (SteamParityService svc) =>
            Results.Json(svc.GetSteamInputState()));

        app.MapPost("/api/steam-parity/input/save", (JsonElement body, SteamParityService svc) =>
        {
            var prof = JsonSerializer.Deserialize<SteamInputProfile>(body.GetRawText(), JsonOpts) ?? new SteamInputProfile();
            return Results.Json(svc.SaveSteamInputProfile(prof));
        });

        app.MapPost("/api/steam-parity/input/template", (JsonElement body, SteamParityService svc) =>
        {
            string label = body.TryGetProperty("label", out var l) ? (l.GetString() ?? "") : "";
            string tpl = body.TryGetProperty("templateId", out var t) ? (t.GetString() ?? "classic-rpg") : "classic-rpg";
            string gid = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            string exe = body.TryGetProperty("exeMatch", out var e) ? (e.GetString() ?? "") : "";
            var built = SteamParityService.BuildTemplateInputProfile(label, tpl, gid, exe);
            return Results.Json(svc.SaveSteamInputProfile(built));
        });

        app.MapPost("/api/steam-parity/input/delete", (JsonElement body, SteamParityService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteSteamInputProfile(id));
        });

        app.MapPost("/api/steam-parity/input/test-mode", (JsonElement body, SteamParityService svc) =>
        {
            bool en = body.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
            string? pid = body.TryGetProperty("profileId", out var p) ? p.GetString() : null;
            return Results.Json(svc.SetSteamInputTestMode(en, pid));
        });

        // --- 5. STEAM WORKSHOP, UNIVERSAL FILE VERIFIER & LAUNCH OPTIONS ---
        app.MapGet("/api/steam-parity/workshop/search", async (HttpRequest req, SteamParityService svc) =>
        {
            string app = req.Query["app"].FirstOrDefault() ?? "";
            string q = req.Query["q"].FirstOrDefault() ?? "";
            string sort = req.Query["sort"].FirstOrDefault() ?? "trend";
            return Results.Json(await svc.SearchSteamWorkshopAsync(app, q, sort));
        });

        app.MapPost("/api/steam-parity/workshop/install", async (JsonElement body, SteamParityService svc) =>
        {
            string appId = body.TryGetProperty("appId", out var a) ? (a.GetString() ?? "") : "";
            string pfid = body.TryGetProperty("publishedFileId", out var p) ? (p.GetString() ?? "") : "";
            string mode = body.TryGetProperty("mode", out var m) ? (m.GetString() ?? "steam") : "steam";
            return Results.Json(await svc.InstallWorkshopItemAsync(appId, pfid, mode));
        });

        app.MapPost("/api/steam-parity/integrity/verify", async (JsonElement body, SteamParityService svc) =>
        {
            string gid = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            bool storeVal = body.TryGetProperty("triggerStoreValidate", out var s) && s.ValueKind == JsonValueKind.True;
            bool rebuild = body.TryGetProperty("rebuildBaseline", out var r) && r.ValueKind == JsonValueKind.True;
            return Results.Json(await svc.VerifyGameFilesIntegrityAsync(gid, storeVal, rebuild));
        });

        app.MapGet("/api/steam-parity/launch-options", (HttpRequest req, SteamParityService svc) =>
        {
            string gid = req.Query["gameId"].FirstOrDefault() ?? "";
            return Results.Json(svc.GetGameLaunchOptions(gid));
        });

        app.MapPost("/api/steam-parity/launch-options", (JsonElement body, SteamParityService svc) =>
        {
            string gid = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            string opts = body.TryGetProperty("launchOptions", out var o) ? (o.GetString() ?? "") : "";
            bool syncVdf = !body.TryGetProperty("syncToSteamVdf", out var s) || s.ValueKind != JsonValueKind.False;
            return Results.Json(svc.SaveGameLaunchOptions(gid, opts, syncVdf));
        });

        // --- 6. DYNAMIC SMART COLLECTIONS ---
        app.MapGet("/api/steam-parity/dynamic-collections", (HttpRequest req, SteamParityService svc) =>
        {
            string? id = req.Query["selectedId"].FirstOrDefault();
            return Results.Json(svc.GetDynamicCollectionsEvaluated(id));
        });

        app.MapPost("/api/steam-parity/dynamic-collections/save", (JsonElement body, SteamParityService svc) =>
        {
            var rule = JsonSerializer.Deserialize<DynamicSmartCollectionRule>(body.GetRawText(), JsonOpts) ?? new DynamicSmartCollectionRule();
            return Results.Json(svc.SaveDynamicCollection(rule));
        });

        app.MapPost("/api/steam-parity/dynamic-collections/delete", (JsonElement body, SteamParityService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteDynamicCollection(id));
        });

        // --- 7. REMOTE PLAY & SUNSHINE / MOONLIGHT HUB ---
        app.MapGet("/api/steam-parity/remote-play", (SteamParityService svc) =>
            Results.Json(svc.GetRemotePlayStatus()));

        app.MapPost("/api/steam-parity/remote-play/action", async (JsonElement body, SteamParityService svc) =>
        {
            string act = body.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
            int w = body.TryGetProperty("width", out var pw) && pw.ValueKind == JsonValueKind.Number ? pw.GetInt32() : 0;
            int h = body.TryGetProperty("height", out var ph) && ph.ValueKind == JsonValueKind.Number ? ph.GetInt32() : 0;
            int hz = body.TryGetProperty("hz", out var phz) && phz.ValueKind == JsonValueKind.Number ? phz.GetInt32() : 0;
            string? appId = body.TryGetProperty("steamAppId", out var sa) ? sa.GetString() : null;
            return Results.Json(await svc.ExecuteRemotePlayActionAsync(act, w, h, hz, appId));
        });

        // --- 8. STORE DEALS, PRICE WATCHLIST, VALVE A2S SERVER BROWSER & REPLAY ---
        app.MapGet("/api/steam-parity/deals", async (HttpRequest req, SteamParityService svc) =>
        {
            string? q = req.Query["q"].FirstOrDefault();
            double.TryParse(req.Query["maxPrice"].FirstOrDefault() ?? "60", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double mp);
            bool force = req.Query["refresh"].FirstOrDefault() == "1";
            return Results.Json(await svc.GetLiveDealsAndWatchlistAsync(q, mp <= 0 ? 60 : mp, force));
        });

        app.MapPost("/api/steam-parity/watchlist/add", async (JsonElement body, SteamParityService svc) =>
        {
            string title = body.TryGetProperty("title", out var t) ? (t.GetString() ?? "") : "";
            double target = body.TryGetProperty("targetPrice", out var tp) && tp.ValueKind == JsonValueKind.Number ? tp.GetDouble() : 19.99;
            string? appId = body.TryGetProperty("steamAppId", out var s) ? s.GetString() : null;
            string? csId = body.TryGetProperty("cheapSharkGameId", out var c) ? c.GetString() : null;
            return Results.Json(await svc.AddToDealWatchlistAsync(title, target, appId, csId));
        });

        app.MapPost("/api/steam-parity/watchlist/remove", (JsonElement body, SteamParityService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.RemoveFromDealWatchlist(id));
        });

        app.MapGet("/api/steam-parity/servers", async (HttpRequest req, SteamParityService svc) =>
        {
            bool live = req.Query["live"].FirstOrDefault() != "0";
            return Results.Json(await svc.GetSavedServersWithLiveStatusAsync(live));
        });

        app.MapPost("/api/steam-parity/servers/query", async (JsonElement body, SteamParityService svc) =>
        {
            string hp = body.TryGetProperty("hostPort", out var h) ? (h.GetString() ?? "") : "";
            return Results.Json(await svc.QueryA2sServerAsync(hp));
        });

        app.MapPost("/api/steam-parity/servers/save", async (JsonElement body, SteamParityService svc) =>
        {
            string hp = body.TryGetProperty("hostPort", out var h) ? (h.GetString() ?? "") : "";
            string? nick = body.TryGetProperty("nickname", out var n) ? n.GetString() : null;
            string? game = body.TryGetProperty("gameHint", out var g) ? g.GetString() : null;
            bool rem = body.TryGetProperty("remove", out var r) && r.ValueKind == JsonValueKind.True;
            return Results.Json(await svc.SaveOrDeleteA2sServerAsync(hp, nick, game, rem));
        });

        app.MapGet("/api/steam-parity/replay", (SteamParityService svc) =>
            Results.Json(svc.BuildSteamReplayWrapUp()));
    }
}
