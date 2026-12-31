using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class DownloadsEndpoints
{
    public static void MapDownloadsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/downloads/status", async (DownloadsTrackerService dl) =>
            Results.Json(await dl.GetUnifiedDownloadsStatusAsync()));

        app.MapPost("/api/downloads/direct", async (JsonElement body, DownloadsTrackerService dl) =>
        {
            string url = body.TryGetProperty("url", out var u) ? (u.GetString() ?? "") : "";
            string? fn = body.TryGetProperty("fileName", out var f) ? f.GetString() : null;
            string? dir = body.TryGetProperty("targetDir", out var d) ? d.GetString() : null;
            if (url.TrimStart().StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                string? dom = body.TryGetProperty("domain", out var dm) ? dm.GetString() : null;
                return Results.Json(await dl.RouteMagnetSmartAsync(url, dom, fn, dir));
            }
            return Results.Json(await dl.StartDirectDownloadAsync(url, fn, dir));
        });

        app.MapPost("/api/downloads/magnet", async (JsonElement body, DownloadsTrackerService dl) =>
        {
            string mag = body.TryGetProperty("magnet", out var m) ? (m.GetString() ?? "") : (body.TryGetProperty("uri", out var u) ? (u.GetString() ?? "") : "");
            string? dom = body.TryGetProperty("domain", out var d) ? d.GetString() : null;
            string? title = body.TryGetProperty("title", out var t) ? t.GetString() : (body.TryGetProperty("label", out var l) ? l.GetString() : null);
            string? dir = body.TryGetProperty("targetDir", out var td) ? td.GetString() : null;
            string? seriesTitle = body.TryGetProperty("seriesTitle", out var st) ? st.GetString() : null;
            return Results.Json(await dl.RouteMagnetSmartAsync(mag, dom, title, dir, seriesTitle));
        });

        app.MapGet("/api/setup/download-locations", (CollectionsAndMusicDlService musicDl) =>
        {
            var p = PcProfileManager.Current;
            double FreeGb(string path)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(path)) return 0;
                    if (UniversalPlatformResolver.ShouldSkipSleepingStorage(path, p)) return 0;
                    string root = Path.GetPathRoot(path) ?? "";
                    if (string.IsNullOrEmpty(root)) return 0;
                    var di = new DriveInfo(root);
                    return di.IsReady ? Math.Round(di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1) : 0;
                }
                catch { return 0; }
            }

            var drives = new List<object>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Fixed) continue;
                    string r = d.RootDirectory.FullName;
                    if (UniversalPlatformResolver.ShouldSkipSleepingStorage(r, p)) continue;
                    if (!d.IsReady) continue;
                    drives.Add(new
                    {
                        root = r,
                        freeGb = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1),
                        totalGb = Math.Round(d.TotalSize / (1024.0 * 1024.0 * 1024.0), 1)
                    });
                }
            }
            catch { }

            string musicDir = musicDl.LibraryRootDir;
            string tvDir = p.SeriesRoots.FirstOrDefault() ?? Path.Combine(Path.GetDirectoryName(p.PrimaryFilmDir) ?? p.UserProfileDir, "Series");
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            bool qbitInstalled = File.Exists(Path.Combine(pf, @"qBittorrent\qbittorrent.exe"))
                              || File.Exists(Path.Combine(pf86, @"qBittorrent\qbittorrent.exe"))
                              || File.Exists(DownloadsTrackerService.QbitIniPath);
            bool qbitRunning = ActiveProcessSnapshotService.IsProcessRunning("qbittorrent");

            return Results.Json(new
            {
                ok = true,
                profilePath = PcProfileManager.ProfilePath,
                musicDir,
                musicFreeGb = FreeGb(musicDir),
                filmsDir = p.PrimaryFilmDir,
                filmsFreeGb = FreeGb(p.PrimaryFilmDir),
                tvDir,
                tvFreeGb = FreeGb(tvDir),
                gamesDir = p.PrimaryGameVault,
                gamesFreeGb = FreeGb(p.PrimaryGameVault),
                downloadsDir = p.DownloadsDir,
                downloadsFreeGb = FreeGb(p.DownloadsDir),
                extraMusicDirs = musicDl.GetExtraLibraryDirs(),
                drives,
                qbittorrent = new
                {
                    installed = qbitInstalled,
                    running = qbitRunning,
                    defaultSavePath = DownloadsTrackerService.GetQbittorrentDefaultSavePath(),
                    iniPath = DownloadsTrackerService.QbitIniPath
                }
            });
        });

        app.MapPost("/api/setup/download-locations", (JsonElement body, CollectionsAndMusicDlService musicDl, GamesCoopAndOverlaysService gamesCoop, PlayniteParityService playnite, CinemaAndSystemService cinema, TvSeriesService tvSvc, ProcessRunner runner) =>
        {
            var p = PcProfileManager.Current;
            var changed = new List<string>();
            static string? Clean(JsonElement b, string key) =>
                b.TryGetProperty(key, out var el) ? el.GetString()?.Trim() : null;

            void ApplyDir(string? raw, Action<string> setter, string label)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                if (!Path.IsPathRooted(raw)) return;
                string full = Path.GetFullPath(raw).TrimEnd('\\');
                if (full.Length == 2 && full[1] == ':') full += "\\";
                Directory.CreateDirectory(full);
                setter(full);
                changed.Add($"{label}={full}");
            }

            try
            {
                bool resetDefault = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("resetDefault", out var rdEl) && rdEl.ValueKind == JsonValueKind.True;
                if (resetDefault)
                {
                    string dom = (Clean(body, "domain") ?? "all").ToLowerInvariant();
                    var defs = PcProfileManager.GetDefaultMediaDirs(p.UserProfileDir);
                    if (dom is "all" or "musicdir" or "music") { p.MusicLibraryDir = defs.MusicDir; changed.Add($"Music={p.MusicLibraryDir}"); }
                    if (dom is "all" or "filmsdir" or "films")
                    {
                        p.PrimaryFilmDir = defs.MoviesDir;
                        if (!p.FilmRoots.Any(x => x.Equals(defs.MoviesDir, StringComparison.OrdinalIgnoreCase)))
                            p.FilmRoots.Insert(0, defs.MoviesDir);
                        changed.Add($"Films={p.PrimaryFilmDir}");
                    }
                    if (dom is "all" or "tvdir" or "tv")
                    {
                        string defTv = defs.TvSeriesDir;
                        p.SeriesRoots.RemoveAll(x => x.Equals(defTv, StringComparison.OrdinalIgnoreCase));
                        p.SeriesRoots.Insert(0, defTv);
                        changed.Add($"TV Series={defTv}");
                    }
                    if (dom is "all" or "gamesdir" or "games") { p.PrimaryGameVault = defs.GamesDir; changed.Add($"Games={p.PrimaryGameVault}"); }
                    if (dom is "all" or "downloadsdir" or "downloads") { p.DownloadsDir = defs.DownloadsDir; changed.Add($"Downloads={p.DownloadsDir}"); }
                }
                else
                {
                    ApplyDir(Clean(body, "musicDir"), d => { p.MusicLibraryDir = d; musicDl.AddExtraLibraryDir(d); }, "Music");
                    ApplyDir(Clean(body, "filmsDir"), d =>
                    {
                        p.PrimaryFilmDir = d;
                        if (!p.FilmRoots.Any(x => x.Equals(d, StringComparison.OrdinalIgnoreCase))) p.FilmRoots.Insert(0, d);
                    }, "Films");
                    ApplyDir(Clean(body, "tvDir"), d =>
                    {
                        p.SeriesRoots.RemoveAll(x => x.Equals(d, StringComparison.OrdinalIgnoreCase));
                        p.SeriesRoots.Insert(0, d);
                    }, "TV Series");
                    ApplyDir(Clean(body, "gamesDir"), d =>
                    {
                        p.PrimaryGameVault = d;
                        if (!p.ExtraGameVaults.Any(x => x.Equals(d, StringComparison.OrdinalIgnoreCase))) p.ExtraGameVaults.Add(d);
                    }, "Games Vault");
                    ApplyDir(Clean(body, "downloadsDir"), d => p.DownloadsDir = d, "Downloads");
                }

                PcProfileManager.Save(p);
                musicDl.GetLocalLibrary(rescan: true);
                try { gamesCoop.InvalidateGamesCache(); } catch { }
                try { playnite.InvalidateAllGameCaches(); } catch { }
                try { cinema.GetFilms(true, false, true); } catch { }
                try { tvSvc.GetSeriesLibrary(rescanLocal: true); } catch { }
                runner.Log("Downloads", $"Updated download locations: {string.Join(", ", changed)}");
                return Results.Json(new { ok = true, message = changed.Count > 0 ? $"Saved {changed.Count} download location(s) to pc-profile.json." : "No changes." });
            }
            catch (Exception ex) { return Results.Json(new { ok = false, message = ex.Message }); }
        });

        app.MapPost("/api/setup/pick-folder", (JsonElement body) =>
        {
            if (!Environment.UserInteractive)
                return Results.Json(new { ok = false, cancelled = true, message = "Folder picker requires interactive desktop mode." });
            string title = body.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "Choose Download Folder") : "Choose Download Folder";
            string initial = body.TryGetProperty("initialDir", out var iEl) ? (iEl.GetString() ?? "") : "";
            string? picked = null;
            bool ok = false;
            var th = new System.Threading.Thread(() =>
            {
                try
                {
                    using var dlg = new System.Windows.Forms.FolderBrowserDialog
                    {
                        Description = title,
                        UseDescriptionForTitle = true,
                        ShowNewFolderButton = true
                    };
                    if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial))
                        dlg.InitialDirectory = initial;
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                    {
                        picked = dlg.SelectedPath;
                        ok = true;
                    }
                }
                catch { }
            });
            th.SetApartmentState(System.Threading.ApartmentState.STA);
            th.Start();
            th.Join();
            return Results.Json(new { ok, cancelled = !ok, path = picked ?? "" });
        });

        app.MapPost("/api/setup/qbittorrent-sync", (JsonElement body) =>
        {
            string savePath = body.TryGetProperty("savePath", out var sp) ? (sp.GetString() ?? "") : "";
            return Results.Json(DownloadsTrackerService.SyncQbittorrentSavePath(savePath));
        });

        app.MapPost("/api/setup/open-dir", (JsonElement body, ProcessRunner runner) =>
        {
            string dir = (body.TryGetProperty("dir", out var el) ? (el.GetString() ?? "") : "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(dir) || !Path.IsPathRooted(dir))
                return Results.Json(new { ok = false, message = "Invalid folder path." });
            if (File.Exists(dir))
            {
                runner.LaunchDetached("explorer.exe", $"/select,\"{dir}\"");
                return Results.Json(new { ok = true, message = $"Selected {Path.GetFileName(dir)} in Explorer" });
            }
            if (!Directory.Exists(dir))
            {
                if (!string.IsNullOrEmpty(Path.GetExtension(dir)))
                {
                    string? parent = Path.GetDirectoryName(dir);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                    {
                        runner.LaunchDetached("explorer.exe", $"\"{parent}\"");
                        return Results.Json(new { ok = true, message = $"Opened {parent}" });
                    }
                    return Results.Json(new { ok = false, message = $"File or folder no longer exists: {dir}" });
                }
                Directory.CreateDirectory(dir);
            }
            runner.LaunchDetached("explorer.exe", $"\"{dir}\"");
            return Results.Json(new { ok = true, message = $"Opened {dir}" });
        });

        app.MapPost("/api/downloads/cancel", (JsonElement body, DownloadsTrackerService dl) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(dl.CancelDownload(id));
        });

        app.MapPost("/api/downloads/cancel-all", async (
            DownloadsTrackerService dl,
            CollectionsAndMusicDlService musicDl,
            HydraParityService hydra) =>
        {
            int cancelled = 0;
            try
            {
                using var mDoc = JsonDocument.Parse(JsonSerializer.Serialize(musicDl.CancelAllActiveJobs()));
                if (mDoc.RootElement.TryGetProperty("cancelled", out var mc) && mc.TryGetInt32(out int mCnt))
                    cancelled += mCnt;
            }
            catch { }

            try
            {
                var stObj = await dl.GetUnifiedDownloadsStatusAsync();
                using var stDoc = JsonDocument.Parse(JsonSerializer.Serialize(stObj));
                var root = stDoc.RootElement;

                if (root.TryGetProperty("directDownloads", out var dArr) && dArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in dArr.EnumerateArray())
                    {
                        string st = d.TryGetProperty("state", out var sEl) ? (sEl.GetString() ?? "") : "";
                        string id = d.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
                        if (!string.IsNullOrEmpty(id) && st is "downloading" or "queued" or "paused")
                        {
                            dl.CancelDownload(id);
                            cancelled++;
                        }
                    }
                }

                if (root.TryGetProperty("hydraJobs", out var hArr) && hArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var h in hArr.EnumerateArray())
                    {
                        string st = (h.TryGetProperty("status", out var sEl) ? (sEl.GetString() ?? "") : "").ToLowerInvariant();
                        string id = h.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
                        if (!string.IsNullOrEmpty(id) && st is not ("completed" or "error" or "cancelled" or "readytoinstallsetup"))
                        {
                            await hydra.ControlManagedJobAsync(id, "cancel");
                            cancelled++;
                        }
                    }
                }

                if (root.TryGetProperty("qbittorrent", out var qb) &&
                    qb.TryGetProperty("items", out var qArr) && qArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var q in qArr.EnumerateArray())
                    {
                        double pct = q.TryGetProperty("pct", out var pEl) && pEl.ValueKind == JsonValueKind.Number ? pEl.GetDouble() : 100;
                        string hash = q.TryGetProperty("hash", out var hEl) ? (hEl.GetString() ?? "") : "";
                        if (!string.IsNullOrEmpty(hash) && pct < 100)
                        {
                            await DownloadsTrackerService.ControlQbittorrentAsync("delete", hash);
                            cancelled++;
                        }
                    }
                }
            }
            catch { }

            return Results.Json(new
            {
                ok = true,
                cancelled,
                message = cancelled > 0
                    ? $"Cancelled {cancelled} active/queued download(s) across Music, Hydra, HTTP & Torrent queues."
                    : "No active or queued downloads to cancel."
            });
        });

        app.MapPost("/api/downloads/clear", (DownloadsTrackerService dl) =>
            Results.Json(dl.ClearFinished()));

        app.MapPost("/api/downloads/pause", (JsonElement body, DownloadsTrackerService dl) =>
            Results.Json(dl.PauseDownload(body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "")));

        app.MapPost("/api/downloads/resume", async (JsonElement body, DownloadsTrackerService dl) =>
            Results.Json(await dl.ResumeDownloadAsync(body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "")));

        app.MapPost("/api/downloads/remove", (JsonElement body, DownloadsTrackerService dl) =>
            Results.Json(dl.RemoveDownload(body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "")));

        app.MapPost("/api/downloads/priority", (JsonElement body, DownloadsTrackerService dl) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string dir = body.TryGetProperty("dir", out var d) ? (d.GetString() ?? "up") : "up";
            return Results.Json(dl.MovePriority(id, dir));
        });

        app.MapPost("/api/downloads/qbittorrent/control", async (JsonElement body) =>
        {
            string act = body.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
            string hash = body.TryGetProperty("hash", out var h) ? (h.GetString() ?? "") : "";
            return Results.Json(await DownloadsTrackerService.ControlQbittorrentAsync(act, hash));
        });

        app.MapPost("/api/downloads/qbittorrent/enable-webui", () =>
            Results.Json(DownloadsTrackerService.EnableQbittorrentWebUi()));

        app.MapPost("/api/downloads/qbittorrent/no-seed", async (JsonElement body) =>
        {
            if (body.ValueKind!=JsonValueKind.Object || !body.TryGetProperty("autoRemove",out var el) ||
                el.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !body.TryGetProperty("globalChangeReviewed",out var reviewed) || reviewed.ValueKind!=JsonValueKind.True)
                return Results.Json(new {ok=false,message="Review the global qBittorrent settings before applying."});
            bool autoRem = el.GetBoolean();
            return Results.Json(await DownloadsTrackerService.ApplyQbittorrentNoSeedAsync(autoRem));
        });

        app.MapPost("/api/downloads/qbittorrent/restart-and-enable", async (ProcessRunner runner) =>
            Results.Json(await DownloadsTrackerService.RestartQbittorrentAndEnableAsync(runner)));

        app.MapPost("/api/downloads/qbittorrent/launch", (ProcessRunner runner) =>
            Results.Json(DownloadsTrackerService.LaunchQbittorrent(runner)));

        app.MapPost("/api/downloads/handoff-to-qbit", async (JsonElement body, DownloadsTrackerService dl) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(await dl.HandoffMonoTorrentJobToQbittorrentAsync(id));
        });

        app.MapPost("/api/downloads/torrent/sequential", async (JsonElement body, DownloadsTrackerService dl) =>
        {
            string idOrHash = body.TryGetProperty("hash", out var h) ? (h.GetString() ?? "")
                : (body.TryGetProperty("idOrHash", out var ih) ? (ih.GetString() ?? "")
                : (body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : ""));
            return Results.Json(await dl.ToggleSequentialStreamAsync(idOrHash));
        });

        app.MapGet("/api/downloads/torrent/files", async (HttpRequest req, DownloadsTrackerService dl) =>
        {
            string idOrHash = req.Query["hash"].FirstOrDefault()
                ?? req.Query["idOrHash"].FirstOrDefault()
                ?? req.Query["id"].FirstOrDefault()
                ?? "";
            return Results.Json(await dl.GetTorrentFilesAsync(idOrHash));
        });

        app.MapPost("/api/downloads/torrent/file-priority", async (JsonElement body, DownloadsTrackerService dl) =>
        {
            string idOrHash = body.TryGetProperty("hash", out var h) ? (h.GetString() ?? "")
                : (body.TryGetProperty("idOrHash", out var ih) ? (ih.GetString() ?? "")
                : (body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : ""));
            int prio = body.TryGetProperty("priority", out var pEl) && pEl.ValueKind == JsonValueKind.Number ? pEl.GetInt32() : 1;

            var indices = new List<int>();
            if ((body.TryGetProperty("fileIndices", out var arrEl) || body.TryGetProperty("indices", out arrEl) || body.TryGetProperty("ids", out arrEl))
                && arrEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arrEl.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int idx))
                        indices.Add(idx);
                }
            }
            else if (body.TryGetProperty("fileIndices", out var strEl) && strEl.ValueKind == JsonValueKind.String)
            {
                foreach (var part in (strEl.GetString() ?? "").Split(new[] { '|', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    if (int.TryParse(part, out int idx)) indices.Add(idx);
            }
            else if (body.TryGetProperty("fileIndex", out var singleEl) && singleEl.ValueKind == JsonValueKind.Number && singleEl.TryGetInt32(out int sIdx))
            {
                indices.Add(sIdx);
            }

            return Results.Json(await dl.SetTorrentFilePriorityAsync(idOrHash, indices.ToArray(), prio));
        });

        app.MapPost("/api/downloads/torrent/speed-limit", async (JsonElement body, DownloadsTrackerService dl) =>
        {
            var down=DownloadsTrackerService.LimitBytes(body,"download");
            var up=DownloadsTrackerService.LimitBytes(body,"upload");
            if(!down.HasValue || !up.HasValue)
                return Results.Json(new {ok=false,message="Both rates are required in whole KiB/s. Use zero explicitly to remove a cap."});
            return Results.Json(await dl.SetGlobalTorrentSpeedLimitsAsync(down.Value,up.Value));
        });

        app.MapPost("/api/downloads/torrent/ping-guard", async (JsonElement body, DownloadsTrackerService dl) =>
        {
            if(body.ValueKind!=JsonValueKind.Object)
                return Results.Json(new {ok=false,message="Review the bandwidth settings first."});
            var changed=body.EnumerateObject().Select(x=>x.Name).ToList();
            if(changed.Count==0 || changed.Distinct().Count()!=changed.Count ||
                changed.Any(k=>k is not ("enabled" or "autoGamePingGuardEnabled" or "downloadLimitBytes" or "uploadLimitBytes" or "restore" or "keep")) ||
                changed.Contains("enabled") && changed.Contains("autoGamePingGuardEnabled"))
                return Results.Json(new{ok=false,message="Choose a supported bandwidth action."});
            bool ValidFlag(string key)=>!body.TryGetProperty(key,out var v) || v.ValueKind is JsonValueKind.True or JsonValueKind.False;
            if(!new[]{"enabled","autoGamePingGuardEnabled","restore","keep"}.All(ValidFlag))
                return Results.Json(new {ok=false,message="Invalid bandwidth switch."});
            bool? enabled=body.TryGetProperty("enabled",out var e) || body.TryGetProperty("autoGamePingGuardEnabled",out e)?e.GetBoolean():null;
            bool restore=body.TryGetProperty("restore",out var r) && r.GetBoolean();
            bool keep=body.TryGetProperty("keep",out var k) && k.GetBoolean();
            var down=DownloadsTrackerService.LimitBytes(body,"download");
            var up=DownloadsTrackerService.LimitBytes(body,"upload");
            if((keep || restore) && changed.Count!=1 || !down.HasValue && changed.Contains("downloadLimitBytes") ||
                !up.HasValue && changed.Contains("uploadLimitBytes"))
                return Results.Json(new{ok=false,message="Choose valid whole KiB/s or a single recovery action."});
            return Results.Json(await dl.ConfigureGamePingGuardAsync(enabled,down,up,restore:restore,keep:keep));
        });

        app.MapGet("/api/downloads/recent-all", (
            HttpRequest req,
            DownloadsTrackerService dl,
            CinemaAndSystemService cinema,
            TvSeriesService tv,
            GamesCoopAndOverlaysService games,
            CollectionsAndMusicDlService musicDl,
            MusicAndQobuzService musicOst) =>
        {
            string domainFilter = (req.Query["domain"].FirstOrDefault() ?? "all").Trim().ToLowerInvariant();
            var list = new List<(long Ts, object Row)>();

            if (domainFilter is "all" or "film")
            {
                foreach (var f in cinema.GetFilms(false, false, includeRescueVaults: true).OrderByDescending(x => x.FileAddedTs).Take(20))
                {
                    if (f.FileAddedTs <= 100000) continue;
                    list.Add((f.FileAddedTs, new
                    {
                        id = $"film_{f.Id}",
                        domain = "film",
                        title = f.Title,
                        subtitle = $"{f.DriveBadge} • {(f.Is4K ? "4K " : "")}{f.SizeGb} GB",
                        downloadedTs = f.FileAddedTs,
                        downloadedAt = DateTimeOffset.FromUnixTimeSeconds(f.FileAddedTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                        path = f.FolderPath,
                        tab = "tab-cinema"
                    }));
                }
            }

            if (domainFilter is "all" or "music")
            {
                foreach (var t in musicDl.GetRawLocalTracks().OrderByDescending(x => x.DownloadedTs).Take(20))
                {
                    if (t.DownloadedTs <= 100000) continue;
                    list.Add((t.DownloadedTs, new
                    {
                        id = $"music_{t.Id}",
                        domain = "music",
                        title = t.Title,
                        subtitle = $"{t.Artist} • {t.Album} • {t.Format} ({t.SizeMb} MB)",
                        downloadedTs = t.DownloadedTs,
                        downloadedAt = DateTimeOffset.FromUnixTimeSeconds(t.DownloadedTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                        path = Path.GetDirectoryName(t.FilePath) ?? musicDl.LibraryRootDir,
                        tab = "tab-music"
                    }));
                }
            }

            if (domainFilter is "all" or "game")
            {
                foreach (var g in games.GetAllGames(false)
                    .Where(x => (x["downloadedTs"]?.GetValue<long>() ?? 0) > 100000)
                    .OrderByDescending(x => x["downloadedTs"]?.GetValue<long>() ?? 0)
                    .Take(20))
                {
                    long ts = g["downloadedTs"]?.GetValue<long>() ?? 0;
                    string src = g["source"]?.GetValue<string>() ?? "Game";
                    double gb = g["sizeGb"]?.GetValue<double>() ?? 0;
                    list.Add((ts, new
                    {
                        id = $"game_{g["id"]?.GetValue<string>()}",
                        domain = "game",
                        title = g["name"]?.GetValue<string>() ?? "Game",
                        subtitle = $"{src}{(gb > 0 ? $" • {gb} GB" : "")}",
                        downloadedTs = ts,
                        downloadedAt = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                        path = g["dir"]?.GetValue<string>() ?? "",
                        tab = "tab-games"
                    }));
                }
            }

            if (domainFilter is "all" or "tv")
            {
                foreach (var s in tv.GetRawSeriesSnapshot())
                {
                    long ts = 0;
                    if (!string.IsNullOrWhiteSpace(s.LocalFolder) && !UniversalPlatformResolver.ShouldSkipSleepingStorage(s.LocalFolder) && Directory.Exists(s.LocalFolder))
                    {
                        try { ts = new DateTimeOffset(Directory.GetLastWriteTimeUtc(s.LocalFolder)).ToUnixTimeSeconds(); } catch { }
                    }
                    if (ts <= 100000) continue;
                    list.Add((ts, new
                    {
                        id = $"tv_{s.Id}",
                        domain = "tv",
                        title = s.Title,
                        subtitle = $"TV Series • {s.Year}",
                        downloadedTs = ts,
                        downloadedAt = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                        path = s.LocalFolder,
                        tab = "tab-tvseries"
                    }));
                }
            }

            if (domainFilter == "all")
            {
                foreach (var d in dl.GetCompletedDirectDownloadsSnapshot())
                {
                    long ts = new DateTimeOffset(d.FinishedUtc ?? d.StartedUtc).ToUnixTimeSeconds();
                    if (ts <= 100000) continue;
                    double mb = Math.Round(d.TotalBytes / (1024.0 * 1024.0), 1);
                    list.Add((ts, new
                    {
                        id = $"direct_{d.Id}",
                        domain = "direct",
                        title = d.FileName,
                        subtitle = $"Direct HTTP{(mb > 0 ? $" • {mb} MB" : "")}",
                        downloadedTs = ts,
                        downloadedAt = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                        path = Path.GetDirectoryName(d.SavePath) ?? d.SavePath,
                        tab = "tab-downloads"
                    }));
                }
            }

            var ordered = list.OrderByDescending(x => x.Ts).Take(40).Select(x => x.Row).ToList();
            return Results.Json(new { ok = true, count = ordered.Count, items = ordered });
        });

        app.MapPost("/api/downloads/open", (JsonElement body, DownloadsTrackerService dl) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            bool folder = body.TryGetProperty("folder", out var f) && f.ValueKind == JsonValueKind.True;
            return Results.Json(dl.OpenDownload(id, folder));
        });
    }
}
