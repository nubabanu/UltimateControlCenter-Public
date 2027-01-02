using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class Wave4Endpoints
{
    public static void MapWave4Endpoints(this IEndpointRouteBuilder app)
    {
        // =====================================================================
        // 0. WAVE 4 STATUS & CONFIG (ALL FEATURES INDIVIDUALLY TOGGLEABLE)
        // =====================================================================
        app.MapGet("/api/wave4/status", (Wave4SemanticMediaAndHardwareService wave4) =>
            Results.Json(wave4.GetStatus()));

        app.MapPost("/api/wave4/config", (JsonElement body, Wave4SemanticMediaAndHardwareService wave4) =>
            Results.Json(wave4.UpdateConfig(body)));

        // =====================================================================
        // 1. ZERO-VRAM CPU INT8 MULTILINGUAL SEMANTIC SEARCH (E5-SMALL + BM25)
        // =====================================================================
        app.MapGet("/api/wave4/semantic/search", async (HttpRequest req, Wave4SemanticMediaAndHardwareService wave4, CancellationToken ct) =>
        {
            string q = req.Query["q"].FirstOrDefault() ?? "";
            string domain = req.Query["domain"].FirstOrDefault() ?? "all";
            int limit = int.TryParse(req.Query["limit"], out int lm) ? Math.Clamp(lm, 1, 80) : 24;
            return Results.Json(await wave4.SearchUniversalSemanticAsync(q, domain, limit, null, ct));
        });

        app.MapPost("/api/wave4/semantic/search", async (JsonElement body, Wave4SemanticMediaAndHardwareService wave4, CancellationToken ct) =>
        {
            string q = body.TryGetProperty("query", out var qe) ? (qe.GetString() ?? "")
                     : (body.TryGetProperty("prompt", out var pe) ? (pe.GetString() ?? "") : "");
            string domain = body.TryGetProperty("domain", out var de) ? (de.GetString() ?? "all") : "all";
            int limit = body.TryGetProperty("limit", out var le) && le.ValueKind == JsonValueKind.Number ? Math.Clamp(le.GetInt32(), 1, 80) : 24;
            return Results.Json(await wave4.SearchUniversalSemanticAsync(q, domain, limit, null, ct));
        });

        app.MapPost("/api/wave4/semantic/download-model", async (Wave4SemanticMediaAndHardwareService wave4, CancellationToken ct) =>
            Results.Json(await wave4.DownloadOnnxSemanticModelAsync(ct)));

        app.MapPost("/api/wave4/semantic/unload-model", (JsonElement body, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            bool del = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("deleteFiles", out var d) && d.ValueKind == JsonValueKind.True;
            return Results.Json(wave4.UnloadOrDeleteOnnxModel(del));
        });

        // =====================================================================
        // 2. SMART CINEMA SYNC: WHISPER OFFLINE .SRT & VOICE-ACTIVITY AUTO-SYNC
        // =====================================================================
        app.MapGet("/api/wave4/cinema/sub-files", (HttpRequest req, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string path = req.Query["path"].FirstOrDefault() ?? "";
            return Results.Json(new { ok = true, files = wave4.GetFilmSubtitleFiles(path) });
        });

        app.MapPost("/api/wave4/cinema/whisper-srt", async (JsonElement body, Wave4SemanticMediaAndHardwareService wave4, CancellationToken ct) =>
        {
            string path = body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "";
            string? lang = body.TryGetProperty("lang", out var l) ? l.GetString() : null;
            if(!LibraryAndModsEndpoints.OptionalIndex(body,"audioStreamIndex",out var audIdx))
                return Results.BadRequest(new {ok=false,message="Invalid source audio index."});
            return Results.Json(await wave4.GenerateOfflineWhisperSrtAsync(path, lang, audIdx, ct));
        });

        app.MapPost("/api/wave4/cinema/auto-align-sub", async (JsonElement body, Wave4SemanticMediaAndHardwareService wave4, CancellationToken ct) =>
        {
            string path = body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "";
            string? subPath = body.TryGetProperty("subPath", out var sp) ? sp.GetString() : null;
            if(!LibraryAndModsEndpoints.OptionalIndex(body,"manualShiftMs",out var shiftMs,signed:true))
                return Results.BadRequest(new {ok=false,message="Invalid timing offset."});
            bool dryRun = !body.TryGetProperty("dryRun", out var dr) || dr.ValueKind != JsonValueKind.False;
            string? reviewId=body.TryGetProperty("reviewId",out var id)?id.GetString():null;
            if(!LibraryAndModsEndpoints.OptionalIndex(body,"referenceIndex",out var referenceIndex))
                return Results.BadRequest(new {ok=false,message="Invalid timing reference."});
            double[][]? anchors=null;
            try { if(body.TryGetProperty("anchors",out var pairs))anchors=pairs.Deserialize<double[][]>(); }
            catch(JsonException){return Results.BadRequest(new {ok=false,message="Invalid dialogue times."});}
            return Results.Json(await wave4.AutoAlignSubtitleAsync(path, subPath, shiftMs, dryRun, ct,reviewId,referenceIndex,anchors));
        });

        app.MapPost("/api/wave4/cinema/rollback-sub-align", (JsonElement body, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string subPath = body.TryGetProperty("subPath", out var sp) ? (sp.GetString() ?? "") : "";
            return Results.Json(wave4.RollbackAlignedSubtitle(subPath));
        });

        app.MapPost("/api/wave4/cinema/align-dub", async (JsonElement body, Wave4SemanticMediaAndHardwareService wave4, CancellationToken ct) =>
        {
            string moviePath = body.TryGetProperty("moviePath", out var mp) ? (mp.GetString() ?? "")
                             : (body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "");
            string? externalDubPath = body.TryGetProperty("externalDubPath", out var edp) ? edp.GetString()
                                    : (body.TryGetProperty("dubPath", out var dp) ? dp.GetString() : null);
            double? manualOffsetMs = body.TryGetProperty("manualOffsetMs", out var mo) && mo.ValueKind == JsonValueKind.Number
                ? mo.GetDouble()
                : (body.TryGetProperty("offsetMs", out var om) && om.ValueKind == JsonValueKind.Number ? om.GetDouble() : null);
            return Results.Json(await wave4.AutoAlignDubAudioTrackAsync(moviePath, externalDubPath, manualOffsetMs, ct));
        });

        // =====================================================================
        // 3. LIVE TIME-SYNCED KARAOKE LYRICS (LOCAL .LRC + CACHE + LRCLIB)
        // =====================================================================
        app.MapGet("/api/wave4/music/lyrics", async (HttpRequest req, Wave4SemanticMediaAndHardwareService wave4, CancellationToken ct) =>
        {
            string artist = req.Query["artist"].FirstOrDefault() ?? "";
            string title = req.Query["title"].FirstOrDefault() ?? "";
            string? album = req.Query["album"].FirstOrDefault();
            double dur = double.TryParse(req.Query["duration"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double dv) ? dv : 0;
            string? fp = req.Query["filePath"].FirstOrDefault();
            return Results.Json(await wave4.GetSyncedLyricsAsync(artist, title, album, dur, fp, ct));
        });

        app.MapPost("/api/wave4/music/lyrics/save", (JsonElement body, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string artist = body.TryGetProperty("artist", out var a) ? (a.GetString() ?? "") : "";
            string title = body.TryGetProperty("title", out var t) ? (t.GetString() ?? "") : "";
            string text = body.TryGetProperty("lyrics", out var l) ? (l.GetString() ?? "") : "";
            string? fp = body.TryGetProperty("filePath", out var f) ? f.GetString() : null;
            return Results.Json(wave4.SaveCustomLyrics(artist, title, text, fp));
        });

        app.MapPost("/api/wave4/music/lyrics/auto-sync", async (JsonElement body, Wave4SemanticMediaAndHardwareService wave4, CancellationToken ct) =>
        {
            string artist = body.TryGetProperty("artist", out var a) ? (a.GetString() ?? "") : "";
            string title = body.TryGetProperty("title", out var t) ? (t.GetString() ?? "") : "";
            string? fp = body.TryGetProperty("filePath", out var f) ? f.GetString() : null;
            int? manualDeltaMs = body.TryGetProperty("manualShiftMs", out var ms) && ms.ValueKind == JsonValueKind.Number ? ms.GetInt32() : null;
            return Results.Json(await wave4.AutoSyncLyricsToAudioVocalOnsetAsync(artist, title, fp, manualDeltaMs, ct));
        });

        app.MapPost("/api/wave4/music/lyrics/transcribe", async (JsonElement body, Wave4SemanticMediaAndHardwareService wave4, CancellationToken ct) =>
        {
            string artist = body.TryGetProperty("artist", out var a) ? (a.GetString() ?? "") : "";
            string title = body.TryGetProperty("title", out var t) ? (t.GetString() ?? "") : "";
            string? fp = body.TryGetProperty("filePath", out var f) ? f.GetString() : null;
            string? lang = body.TryGetProperty("lang", out var l) ? l.GetString() : null;
            return Results.Json(await wave4.TranscribeAudioToSyncedLrcAsync(artist, title, fp, lang, ct));
        });

        // =====================================================================
        // 4A. HOUSEHOLD & FRIEND HARDWARE PACK: 216-HEADSET AUTOEQ HARMAN STUDIO
        // =====================================================================
        app.MapGet("/api/wave4/hardware/autoeq", (HttpRequest req, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string? q = req.Query["q"].FirstOrDefault();
            return Results.Json(wave4.GetAutoEqCatalog(q));
        });

        app.MapPost("/api/wave4/hardware/autoeq/apply", (JsonElement body, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string id = body.TryGetProperty("profileId", out var p) ? (p.GetString() ?? "") : "";
            double? bass = body.TryGetProperty("bassDeltaDb", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetDouble() : null;
            double? treble = body.TryGetProperty("trebleDeltaDb", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : null;
            string? dev = body.TryGetProperty("targetDeviceName", out var d) ? d.GetString() : null;
            bool? hesuvi = body.TryGetProperty("keepHeSuVi", out var h) && h.ValueKind is JsonValueKind.True or JsonValueKind.False ? h.GetBoolean() : null;
            return Results.Json(wave4.ApplyAutoEqProfile(id, bass, treble, dev, hesuvi));
        });

        app.MapPost("/api/wave4/hardware/autoeq/rollback", (Wave4SemanticMediaAndHardwareService wave4) =>
            Results.Json(wave4.RollbackAutoEq()));

        // =====================================================================
        // 4B. ANTI-CHEAT-SAFE NVIDIA DLSS 3/4 INSPECTOR & PRESET J/K SWITCHER
        // =====================================================================
        app.MapGet("/api/wave4/hardware/dlss", (HttpRequest req, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string name = req.Query["gameName"].FirstOrDefault() ?? "";
            string? dir = req.Query["gameDir"].FirstOrDefault();
            return Results.Json(wave4.InspectGameDlss(name, dir));
        });

        app.MapPost("/api/wave4/hardware/dlss/apply", (JsonElement body, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string name = body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "") : "";
            string dir = body.TryGetProperty("gameDir", out var d) ? (d.GetString() ?? "") : "";
            string preset = body.TryGetProperty("preset", out var pr) ? (pr.GetString() ?? "K") : "K";
            string? vaultDll = body.TryGetProperty("vaultDllPath", out var v) ? v.GetString() : null;
            return Results.Json(wave4.ApplyGameDlssPresetOrSwap(name, dir, preset, vaultDll));
        });

        app.MapPost("/api/wave4/hardware/dlss/rollback", (JsonElement body, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string name = body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "") : "";
            string dir = body.TryGetProperty("gameDir", out var d) ? (d.GetString() ?? "") : "";
            return Results.Json(wave4.RollbackGameDlss(name, dir));
        });

        // =====================================================================
        // 4C. 21:9 (3440x1440) & 32:9 ULTRAWIDE HOR+ FOV & PILLARBOX FIXER
        // =====================================================================
        app.MapGet("/api/wave4/hardware/ultrawide", (HttpRequest req, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string name = req.Query["gameName"].FirstOrDefault() ?? "";
            string? dir = req.Query["gameDir"].FirstOrDefault();
            return Results.Json(wave4.InspectGameUltrawide(name, dir));
        });

        app.MapPost("/api/wave4/hardware/ultrawide/apply", (JsonElement body, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string name = body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "") : "";
            string? dir = body.TryGetProperty("gameDir", out var d) ? d.GetString() : null;
            int w = body.TryGetProperty("targetWidth", out var tw) && tw.ValueKind == JsonValueKind.Number ? tw.GetInt32() : 3440;
            int h = body.TryGetProperty("targetHeight", out var th) && th.ValueKind == JsonValueKind.Number ? th.GetInt32() : 1440;
            return Results.Json(wave4.ApplyGameUltrawideFix(name, dir, w, h));
        });

        app.MapPost("/api/wave4/hardware/ultrawide/rollback", (JsonElement body, Wave4SemanticMediaAndHardwareService wave4) =>
        {
            string name = body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "") : "";
            string? dir = body.TryGetProperty("gameDir", out var d) ? d.GetString() : null;
            return Results.Json(wave4.RollbackGameUltrawideFix(name, dir));
        });
    }
}
