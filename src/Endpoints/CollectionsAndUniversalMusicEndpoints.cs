using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class CollectionsAndUniversalMusicEndpoints
{
    private static readonly HttpClient ProxyHttp = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromMinutes(20)
    };

    public static void MapCollectionsAndUniversalMusicEndpoints(this WebApplication app)
    {
        // ==================== QUICK ENTERTAINMENT & CONTINUE HUB ====================
        app.MapGet("/api/quick-hub", (QuickHubService qh) =>
            Results.Json(qh.GetQuickHubSnapshot()));

        app.MapPost("/api/quick-hub/finish", (JsonElement body, QuickHubService qh) =>
            Results.Json(qh.SetItemFinished(body)));

        app.MapPost("/api/quick-hub/hide", (JsonElement body, QuickHubService qh) =>
            Results.Json(qh.HideOrRestoreItem(body)));

        app.MapPost("/api/quick-hub/dismiss-rec", (JsonElement body, QuickHubService qh) =>
            Results.Json(qh.DismissOrRestoreRec(body)));

        app.MapPost("/api/music/history/record", (JsonElement body, QuickHubService qh) =>
            Results.Json(qh.RecordMusicPlay(body)));

        // ==================== UNIVERSAL COLLECTIONS, CUSTOM ALBUMS & LABELS ====================
        app.MapGet("/api/collections", (CollectionsAndMusicDlService svc) =>
            Results.Json(svc.GetCollectionsSnapshot()));

        app.MapPost("/api/collections/save", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.SaveCollection(body)));

        app.MapPost("/api/collections/delete", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.DeleteCollection(body.TryGetProperty("id", out var el) ? (el.GetString() ?? "") : "")));

        app.MapPost("/api/collections/item", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.MutateCollectionItem(body)));

        app.MapPost("/api/collections/label", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.MutateItemLabel(body)));

        // ==================== HYDRA-STYLE UNIFIED SAVED LIBRARY (ALL 4 DOMAINS) ====================
        app.MapGet("/api/library/saved", (HttpRequest req, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.GetSavedLibrary(req.Query["domain"].FirstOrDefault())));

        app.MapPost("/api/library/add", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.SaveLibraryItem(body)));

        app.MapPost("/api/library/remove", (JsonElement body, CollectionsAndMusicDlService svc) =>
        {
            string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "") : "";
            string id = body.TryGetProperty("id", out var iEl) ? (iEl.GetString() ?? "") : "";
            return Results.Json(svc.RemoveLibraryItem(domain, id));
        });

        // ==================== DISK-BACKED UI PREFS & USER DATA BACKUP/RESTORE ====================
        app.MapGet("/api/system/ui-prefs", (CollectionsAndMusicDlService svc) =>
            Results.Json(new { ok = true, prefs = svc.GetUiPrefs() }));

        app.MapPost("/api/system/ui-prefs", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.SaveUiPrefs(body)));

        app.MapGet("/api/system/export-user-data", (CollectionsAndMusicDlService svc) =>
            Results.Json(svc.ExportUserDataBundle()));

        app.MapPost("/api/system/import-user-data", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.ImportUserDataBundle(body)));

        // ==================== UNIVERSAL MUSIC DOWNLOADER & OFFLINE/ONLINE PLAYER ====================
        app.MapGet("/api/music/universal/library", (HttpRequest req, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.GetLibrarySnapshot(req.Query["rescan"] == "1")));

        app.MapPost("/api/music/universal/search", async (JsonElement body, CollectionsAndMusicDlService svc) =>
        {
            string q = body.TryGetProperty("query", out var qEl) ? (qEl.GetString() ?? "") : "";
            string mode = body.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? "track") : "track";
            return Results.Json(await svc.SearchUniversalAsync(q, mode));
        });

        app.MapPost("/api/music/universal/download", async (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(await svc.StartDownloadAsync(body)));

        app.MapGet("/api/music/universal/downloads", (CollectionsAndMusicDlService svc) =>
            Results.Json(svc.GetDownloadsSnapshot()));

        app.MapPost("/api/music/universal/cancel", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.CancelJob(body.TryGetProperty("id", out var el) ? (el.GetString() ?? "") : "")));

        app.MapPost("/api/music/universal/cancel-all", (CollectionsAndMusicDlService svc) =>
            Results.Json(svc.CancelAllActiveJobs()));

        app.MapPost("/api/music/universal/clear-finished", (CollectionsAndMusicDlService svc) =>
            Results.Json(svc.ClearFinishedJobs()));

        app.MapPost("/api/music/universal/pause", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.PauseJob(body.TryGetProperty("id", out var el) ? (el.GetString() ?? "") : "")));

        app.MapPost("/api/music/universal/resume", async (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(await svc.ResumeOrRetryJobAsync(body.TryGetProperty("id", out var el) ? (el.GetString() ?? "") : "")));

        app.MapPost("/api/music/universal/remove", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.RemoveJob(body.TryGetProperty("id", out var el) ? (el.GetString() ?? "") : "")));

        app.MapPost("/api/music/universal/priority", (JsonElement body, CollectionsAndMusicDlService svc) =>
        {
            string id = body.TryGetProperty("id", out var el) ? (el.GetString() ?? "") : "";
            string dir = body.TryGetProperty("dir", out var dEl) ? (dEl.GetString() ?? "up") : "up";
            return Results.Json(svc.MoveJobPriority(id, dir));
        });

        app.MapPost("/api/music/universal/delete-track", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.DeleteLocalTrack(body.TryGetProperty("id", out var el) ? (el.GetString() ?? "") : "")));

        app.MapPost("/api/music/universal/delete-album", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.DeleteLocalAlbum(body.TryGetProperty("album", out var el) ? (el.GetString() ?? "") : "",
                body.TryGetProperty("editionKey", out var edition) ? (edition.GetString() ?? "") : "")));

        app.MapPost("/api/music/universal/retry-incomplete", async (JsonElement body, CollectionsAndMusicDlService svc) =>
        {
            string alb = body.TryGetProperty("album", out var el) ? (el.GetString() ?? "") : "";
            string q = body.TryGetProperty("quality", out var qEl) ? (qEl.GetString() ?? "flac") : "flac";
            string key = body.TryGetProperty("editionKey", out var edition) ? (edition.GetString() ?? "") : "";
            return Results.Json(await svc.RetryIncompleteAlbumAsync(alb, q, key));
        });

        app.MapPost("/api/music/universal/open-folder", (CollectionsAndMusicDlService svc, ProcessRunner runner) =>
        {
            string dir = svc.LibraryRootDir;
            if (Directory.Exists(dir)) runner.LaunchDetached("explorer.exe", $"\"{dir}\"");
            return Results.Json(new { ok = true, message = $"Opened {dir}" });
        });

        app.MapPost("/api/music/universal/dirs/add", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.AddExtraLibraryDir(body.TryGetProperty("dir", out var el) ? (el.GetString() ?? "") : "")));

        app.MapPost("/api/music/universal/dirs/remove", (JsonElement body, CollectionsAndMusicDlService svc) =>
            Results.Json(svc.RemoveExtraLibraryDir(body.TryGetProperty("dir", out var el) ? (el.GetString() ?? "") : "")));

        // ==================== UNIVERSAL MUSIC IMPORTER (URLS, QOBUZ, LOCAL FOLDERS, CSV/M3U/PLS/XSPF/TEXT) ====================
        app.MapPost("/api/music/import/url", async (JsonElement body, MusicImportService imp) =>
            Results.Json(await imp.PreviewFromUrlAsync(body.TryGetProperty("url", out var el) ? (el.GetString() ?? "") : "")));

        app.MapPost("/api/music/import/file", (JsonElement body, MusicImportService imp) =>
        {
            string fn = body.TryGetProperty("fileName", out var fEl) ? (fEl.GetString() ?? "") : "";
            string ct = body.TryGetProperty("content", out var cEl) ? (cEl.GetString() ?? "") : "";
            string gn = body.TryGetProperty("groupName", out var gEl) ? (gEl.GetString() ?? "") : "";
            return Results.Json(imp.PreviewFromFileOrText(fn, ct, gn));
        });

        app.MapGet("/api/music/import/local-sources", (MusicImportService imp) =>
            Results.Json(imp.ScanLocalSources()));

        app.MapPost("/api/music/import/qobuz-preview", (JsonElement body, MusicImportService imp) =>
        {
            var ids = new List<string>();
            if (body.TryGetProperty("playlistIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in arr.EnumerateArray())
                {
                    var s = x.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) ids.Add(s);
                }
            }
            return Results.Json(imp.PreviewQobuzPlaylists(ids));
        });

        app.MapPost("/api/music/import/local-playlist", (JsonElement body, MusicImportService imp) =>
            Results.Json(imp.PreviewLocalPlaylistFile(body.TryGetProperty("filePath", out var el) ? (el.GetString() ?? "") : "")));

        app.MapPost("/api/music/import/commit", async (JsonElement body, MusicImportService imp) =>
            Results.Json(await imp.CommitImportAsync(body)));

        app.MapGet("/api/music/universal/stream/{trackId}", (string trackId, CollectionsAndMusicDlService svc) =>
        {
            var (fp, mime) = svc.ResolveLocalTrackStream(trackId);
            if (fp == null) return Results.NotFound();
            return Results.File(fp, mime, enableRangeProcessing: true);
        });

        app.MapGet("/api/music/universal/file-stream", (HttpRequest req, CollectionsAndMusicDlService svc) =>
        {
            var (fp, mime) = svc.ResolveSafeAudioFileStream(req.Query["path"].FirstOrDefault());
            if (fp == null) return Results.NotFound();
            return Results.File(fp, mime, enableRangeProcessing: true);
        });

        app.MapGet("/api/music/universal/cover/{trackId}", (string trackId, CollectionsAndMusicDlService svc) =>
        {
            var (fp, mime) = svc.ResolveLocalTrackCover(trackId);
            if (fp == null) return Results.NotFound();
            return Results.File(fp, mime);
        });

        app.MapGet("/api/music/universal/online-stream", async (HttpRequest req, HttpResponse res, CollectionsAndMusicDlService svc, CancellationToken ct) =>
        {
            string q = req.Query["q"].FirstOrDefault() ?? "";
            string? resolvedUrl = await svc.ResolveOnlineAudioStreamUrlAsync(q);
            if (string.IsNullOrEmpty(resolvedUrl))
            {
                res.StatusCode = 404;
                return;
            }

            using var upstreamReq = new HttpRequestMessage(HttpMethod.Get, resolvedUrl);
            if (req.Headers.TryGetValue("Range", out var rng) && RangeHeaderValue.TryParse(rng.ToString(), out var parsed))
                upstreamReq.Headers.Range = parsed;
            upstreamReq.Headers.UserAgent.ParseAdd("Mozilla/5.0");

            using var upstreamResp = await ProxyHttp.SendAsync(upstreamReq, HttpCompletionOption.ResponseHeadersRead, ct);
            res.StatusCode = (int)upstreamResp.StatusCode;
            res.ContentType = upstreamResp.Content.Headers.ContentType?.MediaType ?? "audio/mp4";
            if (upstreamResp.Content.Headers.ContentLength.HasValue)
                res.ContentLength = upstreamResp.Content.Headers.ContentLength.Value;
            if (upstreamResp.Content.Headers.ContentRange != null)
                res.Headers["Content-Range"] = upstreamResp.Content.Headers.ContentRange.ToString();
            res.Headers["Accept-Ranges"] = "bytes";

            await using var stream = await upstreamResp.Content.ReadAsStreamAsync(ct);
            await stream.CopyToAsync(res.Body, ct);
        });

        // ==================== TOOL #3: YT-DLP SPONSORBLOCK, CHAPTER SPLIT & SELF-UPDATE ====================
        app.MapPost("/api/universal-music/ytdlp/split-chapters", async (JsonElement body, CollectionsAndMusicDlService svc) =>
        {
            string url = body.TryGetProperty("url", out var uEl) ? (uEl.GetString() ?? "") : "";
            string? fmt = body.TryGetProperty("audioFormat", out var fEl) ? fEl.GetString()
                : (body.TryGetProperty("format", out var fmEl) ? fmEl.GetString() : "mp3");
            return Results.Json(await svc.DownloadAndSplitChaptersAsync(url, fmt));
        });

        app.MapPost("/api/universal-music/ytdlp/self-update", async (CollectionsAndMusicDlService svc) =>
            Results.Json(await svc.SelfUpdateYtDlpAsync()));

        app.MapPost("/api/universal-music/ytdlp/sponsorblock-toggle", (JsonElement body, CollectionsAndMusicDlService svc) =>
        {
            bool? enabled = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("enabled", out var eEl) && eEl.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? eEl.GetBoolean()
                : (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("useSponsorBlockMusicClean", out var sbEl) && sbEl.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? sbEl.GetBoolean()
                    : null);
            return Results.Json(svc.SetUseSponsorBlockMusicClean(enabled));
        });

        // ==================== TOOL #28: QOBUZ DESKTOP LIVE NOW-PLAYING, LYRICS BRIDGE & TARGETED TRANSPORT ====================
        app.MapGet("/api/qobuz/live-now-playing", async (HttpRequest req, MusicAndQobuzService qobuz, Wave4SemanticMediaAndHardwareService wave4) =>
            Results.Json(await qobuz.GetQobuzLivePlaybackAsync(wave4, req.Query["lyrics"] != "0")));

        app.MapPost("/api/qobuz/sync-playhead", (JsonElement body, MusicAndQobuzService qobuz) =>
        {
            double posSec = body.TryGetProperty("positionSec", out var pEl) && pEl.ValueKind == JsonValueKind.Number
                ? pEl.GetDouble()
                : (body.TryGetProperty("position", out var p2) && p2.ValueKind == JsonValueKind.Number
                    ? p2.GetDouble()
                    : (body.TryGetProperty("offsetSec", out var oEl) && oEl.ValueKind == JsonValueKind.Number ? oEl.GetDouble() : 0.0));
            return Results.Json(qobuz.SyncQobuzPlayheadOffset(posSec));
        });

        app.MapPost("/api/qobuz/transport", (JsonElement body, MusicAndQobuzService qobuz) =>
        {
            string act = body.TryGetProperty("action", out var aEl) ? (aEl.GetString() ?? "playPause")
                : (body.TryGetProperty("command", out var cEl) ? (cEl.GetString() ?? "playPause")
                : (body.TryGetProperty("key", out var kEl) ? (kEl.GetString() ?? "playPause") : "playPause"));
            return Results.Json(qobuz.SendTargetedQobuzTransport(act));
        });
    }
}
