using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace UltimateControlCenter.Services;

public record OstTrackEntry(
    int Index,
    string Title,
    string FileName,
    string FilePath,
    string Format,
    double SizeMb
);

public record OstAlbumEntry(
    string Id,
    string AlbumTitle,
    string GameName,
    string FolderPath,
    string PrimaryFormat,
    bool IsLossless,
    int TrackCount,
    double TotalSizeMb,
    string? LocalCoverPath,
    List<OstTrackEntry> Tracks
);

public sealed class MusicAndQobuzService
{
    private readonly ProcessRunner _runner;
    private readonly AudioAndMicService _audio;
    private readonly HardwareAndTvService _hwTv;
    private MetadataEnrichmentService? _metaEnrich;

    public void AttachMetadataEnrichment(MetadataEnrichmentService svc) => _metaEnrich = svc;

    public void InvalidateMusicCache()
    {
        _cachedAlbums = null;
        _lastQobuzMetaUtc = DateTime.MinValue;
    }

    private List<OstAlbumEntry>? _cachedAlbums;
    private readonly string _ostCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "ost-albums-cache.json");

    private static readonly string QobuzRoamingDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Qobuz");
    private static readonly string QobuzDbPath = Path.Combine(QobuzRoamingDir, "qobuz.db");
    private static readonly string QobuzPlayerJsonPath = Path.Combine(QobuzRoamingDir, "player-0.json");
    private static readonly string QobuzLocalUserPath = Path.Combine(QobuzRoamingDir, "localuser.json");
    private static readonly string QobuzStubExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Qobuz\Qobuz.exe");
    private static readonly string QobuzDownloaderExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Qobuz downloader\qobuz_downloader.exe");

    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".flac", ".wav", ".mp3", ".m4a", ".ogg"
    };

    private static readonly Regex OstDirHintRegex = new(
        @"(?i)(\bost\b|soundtracks?|b-side|acoustic\s*sessions|bonus\s*osts?|dlc004_sound|_ost|music\s*pack|orchestra|concert|flac|masters\s*digital)",
        RegexOptions.Compiled);

    private static readonly Regex GameAssetExcludeRegex = new(
        @"(?i)\\(StreamingAssets|Content\\Paks|Data\\Sound|sfx|voice|voices|speech|dialog|dialogue|fmod|wwise|audiobanks?|mods|downloaded_|logs|saves?|shadercache|binaries|plugins|engine)\\",
        RegexOptions.Compiled);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
    private const byte VK_MEDIA_PREV_TRACK = 0xB1;
    private const byte VK_MEDIA_STOP = 0xB2;
    private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private const uint WM_APPCOMMAND = 0x0319;
    private const int APPCOMMAND_MEDIA_NEXTTRACK = 11;
    private const int APPCOMMAND_MEDIA_PREVIOUSTRACK = 12;
    private const int APPCOMMAND_MEDIA_STOP = 13;
    private const int APPCOMMAND_MEDIA_PLAY_PAUSE = 14;

    private sealed record QobuzDbEnrichedTrack(
        long TrackId,
        string Title,
        string Artist,
        string Album,
        string ReleaseId,
        int DurationSec,
        int BitDepth,
        int SampleRate,
        bool IsHiRes,
        string CoverUrl
    );

    private readonly Lock _qobuzLiveLock = new();
    private string _qobuzTrackedSignature = "";
    private double _qobuzEstimatedPositionSec;
    private long _qobuzLastTickMs;
    private bool _qobuzWasSessionActive;
    private string _cachedQobuzRawWindowTitle = "";
    private QobuzDbEnrichedTrack? _cachedQobuzDbTrack;
    private string _cachedQobuzLyricsSignature = "";
    private object? _cachedQobuzLyricsPayload;

    public MusicAndQobuzService(ProcessRunner runner, AudioAndMicService audio, HardwareAndTvService hwTv)
    {
        _runner = runner;
        _audio = audio;
        _hwTv = hwTv;
    }

    private static string ResolveQobuzExe()
    {
        if (File.Exists(QobuzStubExe)) return QobuzStubExe;
        string localQobuzRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Qobuz");
        if (Directory.Exists(localQobuzRoot))
        {
            var appExe = Directory.GetDirectories(localQobuzRoot, "app-*")
                .OrderByDescending(x => x)
                .Select(d => Path.Combine(d, "Qobuz.exe"))
                .FirstOrDefault(File.Exists);
            if (appExe != null) return appExe;
        }
        return QobuzStubExe;
    }

    // --- 1. QOBUZ STUDIO STATE, WASAPI EXCLUSIVE/SHARED INSPECTOR & SQLITE 12-PLAYLIST READER ---
    private int _cachedQobuzFileCount;
    private double _cachedQobuzCacheMb;
    private List<object>? _cachedQobuzPlaylists;
    private DateTime _lastQobuzMetaUtc = DateTime.MinValue;

    public object GetQobuzAndMusicOverview(bool refreshOst = false)
    {
        bool qobuzInstalled = File.Exists(ResolveQobuzExe());
        bool qobuzRunning = ActiveProcessSnapshotService.IsProcessRunning("Qobuz");
        bool downloaderInstalled = File.Exists(QobuzDownloaderExe);

        string accountLabel = "Qobuz Studio";
        string storeRegion = "DE-de";
        if (File.Exists(QobuzLocalUserPath))
        {
            try
            {
                var lu = JsonNode.Parse(File.ReadAllText(QobuzLocalUserPath));
                string? login = lu?["data"]?["displayName"]?.GetValue<string>()
                             ?? lu?["data"]?["login"]?.GetValue<string>()
                             ?? lu?["displayName"]?.GetValue<string>();
                string? sub = lu?["data"]?["subscription"]?["offer"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(login))
                    accountLabel = !string.IsNullOrWhiteSpace(sub) ? $"{login} ({sub})" : login;
            }
            catch { }
        }

        bool exclusiveMode = false;
        string currentOutput = UserCustomizationAndRulesService.DetectIsOwnerRigFast()
            ? "Lautsprecher (Realtek(R) Audio)"
            : "System Default Output";
        string connectionMode = "Wasapi";
        if (File.Exists(QobuzPlayerJsonPath))
        {
            try
            {
                var pj = JsonNode.Parse(File.ReadAllText(QobuzPlayerJsonPath));
                var ao = pj?["audioOutputs"]?["data"];
                currentOutput = ao?["current"]?.GetValue<string>() ?? currentOutput;
                exclusiveMode = ao?["globalSettings"]?["exclusiveMode"]?.GetValue<bool>() ?? false;
                string? dictConn = ao?["dictionnary"]?[currentOutput]?["connectionMode"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(dictConn))
                {
                    connectionMode = dictConn;
                    if (dictConn.Contains("Exclusive", StringComparison.OrdinalIgnoreCase))
                        exclusiveMode = true;
                }
            }
            catch { }
        }

        // Streaming cache stats & SQLite playlists (cached 60s so 7,337 cache files aren't stat()'d on every open!)
        int cachedTrackFiles = _cachedQobuzFileCount;
        double cacheMb = _cachedQobuzCacheMb;
        List<object> playlists;
        if (refreshOst || _cachedQobuzPlaylists == null || (DateTime.UtcNow - _lastQobuzMetaUtc).TotalSeconds > 60)
        {
            string cacheDir = Path.Combine(QobuzRoamingDir, @"tmp\Cache");
            cachedTrackFiles = 0;
            cacheMb = 0;
            if (Directory.Exists(cacheDir))
            {
                try
                {
                    var files = Directory.GetFiles(cacheDir, "*", SearchOption.AllDirectories);
                    cachedTrackFiles = files.Length;
                    cacheMb = Math.Round(files.Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } }) / (1024.0 * 1024.0), 1);
                }
                catch { }
            }
            playlists = ReadQobuzPlaylistsFromSqlite();
            _cachedQobuzFileCount = cachedTrackFiles;
            _cachedQobuzCacheMb = cacheMb;
            _cachedQobuzPlaylists = playlists;
            _lastQobuzMetaUtc = DateTime.UtcNow;
        }
        else
        {
            playlists = _cachedQobuzPlaylists;
        }
        var albums = GetOstAlbums(refreshOst);

        var interactiveApps = new List<object>();
        foreach (var (title, exe) in new[]
        {
            ("ELDEN RING Digital Artbook & Original Soundtrack", PcProfileManager.Current.ResolveGameSubPath(@"ELDEN RING\ArtbookOST\ELDEN RING Digital Artbook & Soundtrack.exe")),
            ("ELDEN RING Shadow of the Erdtree Artbook & OST", PcProfileManager.Current.ResolveGameSubPath(@"ELDEN RING\ERD_ArtbookOST\ELDEN RING Shadow of the Erdtree Digital Artbook & Original Soundtrack.exe"))
        })
        {
            if (File.Exists(exe))
                interactiveApps.Add(new { title, exePath = exe });
        }

        return new
        {
            qobuz = new
            {
                installed = qobuzInstalled,
                running = qobuzRunning,
                downloaderInstalled,
                accountLabel,
                storeRegion,
                currentOutput,
                exclusiveMode,
                connectionMode,
                synergyWarning = exclusiveMode
                    ? "WASAPI Exclusive Mode is ON: Qobuz currently bypasses your Equalizer APO curve, blocks game/Discord audio, and prevents 2-Headphone Sync. Switch to Shared Mode below for Multi-Output & EQ synergy!"
                    : "Multi-Output & Equalizer APO Shared Mode ACTIVE: Parametric EQ + 2-Headphone Audio Router + simultaneous game/voice audio all work seamlessly!",
                cachedTrackFiles,
                cacheMb,
                playlists
            },
            ostLibrary = new
            {
                albumCount = albums.Count,
                losslessCount = albums.Count(a => a.IsLossless),
                totalTracks = albums.Sum(a => a.TrackCount),
                totalSizeGb = Math.Round(albums.Sum(a => a.TotalSizeMb) / 1024.0, 2),
                interactiveApps,
                albums = albums.Select(a =>
                {
                    var m = _metaEnrich?.GetMusicMetaEntry(a.GameName, a.AlbumTitle);
                    long addedTs = 0;
                    if (!string.IsNullOrWhiteSpace(a.FolderPath) && !UniversalPlatformResolver.ShouldSkipSleepingStorage(a.FolderPath))
                    {
                        try
                        {
                            if (Directory.Exists(a.FolderPath))
                                addedTs = Math.Max(
                                    new DateTimeOffset(Directory.GetCreationTimeUtc(a.FolderPath)).ToUnixTimeSeconds(),
                                    new DateTimeOffset(Directory.GetLastWriteTimeUtc(a.FolderPath)).ToUnixTimeSeconds());
                        }
                        catch { }
                    }
                    return new
                    {
                        a.Id,
                        a.AlbumTitle,
                        a.GameName,
                        a.FolderPath,
                        a.PrimaryFormat,
                        a.IsLossless,
                        a.TrackCount,
                        a.TotalSizeMb,
                        downloadedTs = addedTs,
                        hasCover = !string.IsNullOrEmpty(a.LocalCoverPath),
                        @explicit = m?["explicit"]?.GetValue<string>() ?? "",
                        genre = m?["genre"]?.GetValue<string>() ?? "",
                        releaseYear = m?["releaseYear"]?.GetValue<int>() ?? 0,
                        sampleRate = m?["sampleRate"]?.GetValue<int>() ?? 0,
                        bitDepth = m?["bitDepth"]?.GetValue<int>() ?? 0,
                        bitrateKbps = m?["bitrateKbps"]?.GetValue<int>() ?? 0,
                        bpm = m?["bpm"]?.GetValue<int>() ?? 0,
                        musicalKey = m?["musicalKey"]?.GetValue<string>() ?? "",
                        energy = m?["energy"]?.GetValue<int>() ?? 0,
                        mood = m?["mood"]?.DeepClone() as JsonArray ?? new JsonArray(),
                        enrichedV2 = m?["enrichedV2"]?.GetValue<bool>() ?? false
                    };
                })
            }
        };
    }

    private List<object> ReadQobuzPlaylistsFromSqlite()
    {
        var list = new List<object>();
        if (!File.Exists(QobuzDbPath)) return list;

        try
        {
            string cs = new SqliteConnectionStringBuilder
            {
                DataSource = QobuzDbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Shared
            }.ToString();

            using var conn = new SqliteConnection(cs);
            conn.Open();

            // Fetch all playlists from Collection_Item
            var rawPlaylists = new List<(string Id, string Name, int TracksCount, int DurationSec)>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    SELECT item_id, item_name, COALESCE(tracks_count, 0), COALESCE(duration, 0)
                    FROM Collection_Item
                    WHERE item_type = 'playlist'
                    ORDER BY COALESCE(tracks_count, 0) DESC, item_name ASC";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    rawPlaylists.Add((r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3)));
                }
            }

            // For each playlist, grab up to 4 distinct cover URLs & 3 preview artist/track names from S_Playlist_Track -> S_Track
            foreach (var pl in rawPlaylists)
            {
                var covers = new List<string>();
                var sampleArtists = new List<string>();
                if (long.TryParse(pl.Id, out long pid))
                {
                    using var tcmd = conn.CreateCommand();
                    tcmd.CommandText = @"
                        SELECT t.release_image_small, t.track_artists_names, t.title
                        FROM S_Playlist_Track pt
                        JOIN S_Track t ON t.id = pt.track_id
                        WHERE pt.playlist_id = $pid
                        ORDER BY pt.sort ASC
                        LIMIT 18";
                    tcmd.Parameters.AddWithValue("$pid", pid);
                    using var tr = tcmd.ExecuteReader();
                    while (tr.Read())
                    {
                        string img = tr.IsDBNull(0) ? "" : tr.GetString(0);
                        string art = tr.IsDBNull(1) ? "" : tr.GetString(1);
                        if (!string.IsNullOrWhiteSpace(img) && !covers.Contains(img) && covers.Count < 4)
                            covers.Add(img.Replace("_230.jpg", "_600.jpg"));
                        if (!string.IsNullOrWhiteSpace(art) && !sampleArtists.Contains(art) && sampleArtists.Count < 4)
                            sampleArtists.Add(art);
                    }
                }

                list.Add(new
                {
                    id = pl.Id,
                    name = pl.Name,
                    tracksCount = pl.TracksCount,
                    durationMin = Math.Round(pl.DurationSec / 60.0, 0),
                    deepLink = $"qobuzapp://playlist/{pl.Id}",
                    coverUrl = covers.FirstOrDefault() ?? "",
                    mosaicCovers = covers,
                    artistsPreview = string.Join(", ", sampleArtists)
                });
            }
        }
        catch (Exception ex)
        {
            _runner.Log("Qobuz DB", "SQLite playlist read note", ex.Message, false);
        }

        return list;
    }

    public object GetQobuzPlaylistTracks(string playlistId)
    {
        var tracks = new List<object>();
        if (!File.Exists(QobuzDbPath) || !long.TryParse(playlistId, out long pid))
            return new { ok = false, tracks };

        try
        {
            string cs = new SqliteConnectionStringBuilder
            {
                DataSource = QobuzDbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Shared
            }.ToString();

            using var conn = new SqliteConnection(cs);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT t.id, t.title,
                       COALESCE(NULLIF(t.track_artists_names, ''), NULLIF(t.release_artists_names, ''), t.composer_name, ''),
                       t.release_name, t.release_id,
                       t.duration, t.genre_name, t.release_image_small
                FROM S_Playlist_Track pt
                JOIN S_Track t ON t.id = pt.track_id
                WHERE pt.playlist_id = $pid
                ORDER BY pt.sort ASC";
            cmd.Parameters.AddWithValue("$pid", pid);

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long tid = r.GetInt64(0);
                string relId = r.IsDBNull(4) ? "" : r.GetString(4);
                string img = r.IsDBNull(7) ? "" : r.GetString(7);
                tracks.Add(new
                {
                    id = tid,
                    title = r.IsDBNull(1) ? "" : r.GetString(1),
                    artist = r.IsDBNull(2) ? "" : r.GetString(2),
                    album = r.IsDBNull(3) ? "" : r.GetString(3),
                    releaseId = relId,
                    durationSec = r.IsDBNull(5) ? 0 : r.GetInt32(5),
                    genre = r.IsDBNull(6) ? "" : r.GetString(6),
                    coverUrl = img,
                    albumDeepLink = !string.IsNullOrWhiteSpace(relId) ? $"qobuzapp://album/{relId}" : $"qobuzapp://playlist/{playlistId}"
                });
            }
            return new { ok = true, playlistId, count = tracks.Count, tracks };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message, tracks };
        }
    }

    public object SearchSyncedQobuzTracks(string query)
    {
        var tracks = new List<object>();
        if (!File.Exists(QobuzDbPath)) return new { ok = false, tracks };

        try
        {
            string cs = new SqliteConnectionStringBuilder
            {
                DataSource = QobuzDbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Shared
            }.ToString();

            using var conn = new SqliteConnection(cs);
            conn.Open();
            using var cmd = conn.CreateCommand();
            string q = $"%{(query ?? "").Trim()}%";
            cmd.CommandText = @"
                SELECT id, title,
                       COALESCE(NULLIF(track_artists_names, ''), NULLIF(release_artists_names, ''), composer_name, ''),
                       release_name, release_id, duration, genre_name, release_image_small
                FROM S_Track
                WHERE title LIKE $q
                   OR track_artists_names LIKE $q
                   OR release_artists_names LIKE $q
                   OR composer_name LIKE $q
                   OR work LIKE $q
                   OR release_name LIKE $q
                   OR genre_name LIKE $q
                ORDER BY release_artists_names ASC, title ASC
                LIMIT 80";
            cmd.Parameters.AddWithValue("$q", q);

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string relId = r.IsDBNull(4) ? "" : r.GetString(4);
                tracks.Add(new
                {
                    id = r.GetInt64(0),
                    title = r.IsDBNull(1) ? "" : r.GetString(1),
                    artist = r.IsDBNull(2) ? "" : r.GetString(2),
                    album = r.IsDBNull(3) ? "" : r.GetString(3),
                    releaseId = relId,
                    durationSec = r.IsDBNull(5) ? 0 : r.GetInt32(5),
                    genre = r.IsDBNull(6) ? "" : r.GetString(6),
                    coverUrl = r.IsDBNull(7) ? "" : r.GetString(7),
                    albumDeepLink = !string.IsNullOrWhiteSpace(relId) ? $"qobuzapp://album/{relId}" : "qobuzapp://search/all"
                });
            }
            return new { ok = true, count = tracks.Count, tracks };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message, tracks };
        }
    }

    // --- 2. QOBUZ DEEP-LINKS, SHARED vs EXCLUSIVE WASAPI SWITCHER & COUPLE AUDIO PRESETS ---
    public async Task<object> ExecuteQobuzOrMusicActionAsync(string action, JsonElement payload)
    {
        switch (action)
        {
            case "launchQobuz":
            {
                string exe = ResolveQobuzExe();
                if (!File.Exists(exe)) return new { ok = false, message = "Qobuz Desktop executable not found." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Launched Qobuz Studio Desktop!" };
            }
            case "launchDownloader":
            {
                if (!File.Exists(QobuzDownloaderExe)) return new { ok = false, message = "Qobuz Downloader not found." };
                _runner.LaunchDetached(QobuzDownloaderExe);
                return new { ok = true, message = "Launched Official Qobuz Hi-Res FLAC Purchase Downloader!" };
            }
            case "deepLink":
            {
                string uri = payload.TryGetProperty("uri", out var u) ? (u.GetString() ?? "qobuzapp://discover") : "qobuzapp://discover";
                if (!uri.StartsWith("qobuzapp://", StringComparison.OrdinalIgnoreCase))
                    return new { ok = false, message = "Invalid Qobuz URI scheme." };
                if (!DownloadsTrackerService.IsProtocolHandlerRegistered("qobuzapp"))
                {
                    return new
                    {
                        ok = false,
                        missingHandler = true,
                        message = "Qobuz Desktop is not installed on this PC — use Preview / Deezer / iTunes / YouTube, or install Qobuz via Companion Setup Hub."
                    };
                }
                _runner.LaunchDetached(uri);
                return new { ok = true, message = $"Opened in Qobuz Studio: {uri}" };
            }
            case "setAudioMode":
            {
                bool exclusive = payload.TryGetProperty("exclusive", out var ex) && ex.GetBoolean();
                bool relaunch = !payload.TryGetProperty("relaunch", out var rl) || rl.GetBoolean();
                return await SetQobuzWasapiModeAsync(exclusive, relaunch);
            }
            case "coupleMusicLounge":
            {
                // 1) Ensure Qobuz is in Shared Mode so Equalizer APO + MultiAudioRouter mirror audio to both headphones
                await SetQobuzWasapiModeAsync(exclusive: false, relaunchIfWasRunning: false);
                // 2) Set Realtek to 2-channel 24-bit stereo for bit-pure music + RTINGS MMX 330 PRO EQ
                await _audio.SetRealtekChannelFormatAsync(2, 24);
                // 3) Engage 2-Headphone Couple Sync (MMX 330 PRO + Wife's Razer USB Sound Card)
                await _audio.SetAudioMatrixModeAsync("DualHeadphonesSame");
                // 4) Launch Qobuz Favorites / Playlists
                _runner.LaunchDetached("qobuzapp://user-library");
                return new
                {
                    ok = true,
                    message = "Couple Hi-Res Music Lounge Active: Qobuz set to Equalizer APO Shared Mode + 24-bit Stereo + Both Headphones (MMX 330 PRO & Wife's Razer Headset) synchronized!"
                };
            }
            case "tvDarkRoomAudiophile":
            {
                await SetQobuzWasapiModeAsync(exclusive: false, relaunchIfWasRunning: false);
                await _audio.SetAudioMatrixModeAsync("TvPlusSpeakers");
                await _hwTv.SendLgTvCommandAsync("wake", null);
                await Task.Delay(1200);
                await _hwTv.SendLgTvCommandAsync("screenOff", null);
                return new
                {
                    ok = true,
                    message = "48\" LG OLED Dark-Room Audiophile Mode Active: Music routed to LG TV + Logitech Speakers with 0-nit Screen-Off OLED protection!"
                };
            }
            case "mediaKey":
            {
                string key = payload.TryGetProperty("key", out var k) ? (k.GetString() ?? "playPause") : "playPause";
                return SendTargetedQobuzTransport(key);
            }
            case "launchInteractiveOst":
            {
                string exe = payload.TryGetProperty("exePath", out var ep) ? (ep.GetString() ?? "") : "";
                if (!File.Exists(exe) || !exe.Contains("ELDEN RING", StringComparison.OrdinalIgnoreCase))
                    return new { ok = false, message = "Interactive Artbook & OST executable not found." };
                _runner.LaunchDetached(exe, "", Path.GetDirectoryName(exe));
                return new { ok = true, message = $"Launched {Path.GetFileNameWithoutExtension(exe)}!" };
            }
            case "openOstFolder":
            {
                string folder = payload.TryGetProperty("folder", out var f) ? (f.GetString() ?? "") : "";
                if (Directory.Exists(folder)) _runner.LaunchDetached("explorer.exe", $"\"{folder}\"");
                return new { ok = true, message = $"Opened {folder}" };
            }
            default:
                return new { ok = false, message = $"Unknown music action: {action}" };
        }
    }

    private async Task<object> SetQobuzWasapiModeAsync(bool exclusive, bool relaunchIfWasRunning)
    {
        if (!File.Exists(QobuzPlayerJsonPath))
            return new { ok = false, message = "Qobuz player-0.json config not found." };

        string backupPath = Path.Combine(QobuzRoamingDir, "player-0.ucc-backup.json");
        if (!File.Exists(backupPath))
            File.Copy(QobuzPlayerJsonPath, backupPath, overwrite: false);

        bool wasRunning = ActiveProcessSnapshotService.IsProcessRunning("Qobuz", maxAgeMs: 0);
        if (wasRunning)
        {
            ActiveProcessSnapshotService.ForEachProcessByName("Qobuz", p => p.CloseMainWindow());
            await Task.Delay(1200);
            ActiveProcessSnapshotService.CloseOrKillByName("Qobuz", closeMainWindowFirst: false);
            await Task.Delay(500);
        }

        var root = JsonNode.Parse(await File.ReadAllTextAsync(QobuzPlayerJsonPath))?.AsObject();
        if (root == null) return new { ok = false, message = "Failed to parse player-0.json." };

        var data = root["audioOutputs"]?["data"]?.AsObject();
        if (data != null)
        {
            if (data["globalSettings"] is JsonObject gs)
                gs["exclusiveMode"] = exclusive;
            else
                data["globalSettings"] = new JsonObject { ["exclusiveMode"] = exclusive };

            if (data["dictionnary"] is JsonObject dict)
            {
                foreach (var kv in dict)
                {
                    if (kv.Value is not JsonObject dev) continue;
                    string drv = dev["driverType"]?.GetValue<string>() ?? "";
                    if (drv.Contains("ASIO", StringComparison.OrdinalIgnoreCase)) continue;

                    dev["driverType"] = exclusive ? "Windows Audio (Exclusive Mode)" : "Windows Audio";
                    dev["connectionMode"] = exclusive ? "Wasapi (Exclusive Mode)" : "Wasapi";
                }
            }
        }

        await File.WriteAllTextAsync(QobuzPlayerJsonPath, root.ToJsonString(UccJson.Default), new UTF8Encoding(false));
        _runner.Log("Qobuz Audio", $"Switched Qobuz to {(exclusive ? "WASAPI Exclusive (24-bit/192kHz Solo Bit-Perfect)" : "WASAPI Shared (Equalizer APO + 2-Headphone Couple Ready)")}");

        if (wasRunning && relaunchIfWasRunning)
        {
            string exe = ResolveQobuzExe();
            if (File.Exists(exe)) _runner.LaunchDetached(exe);
        }

        return new
        {
            ok = true,
            exclusiveMode = exclusive,
            message = exclusive
                ? "Qobuz switched to Solo 24-bit/192 kHz WASAPI Exclusive Mode (bypasses Windows mixer & EQ)."
                : "Qobuz switched to Couple & Equalizer APO Shared Mode (MMX 330 PRO EQ + 2-Headphone Sync + Game audio unlocked)!"
        };
    }

    private static bool IsInsideUniversalMusicLibrary(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        string normDir = dir.TrimEnd('\\', '/') + "\\";
        var candidates = new List<string>();
        string profMusic = PcProfileManager.Current.MusicLibraryDir;
        if (!string.IsNullOrWhiteSpace(profMusic)) candidates.Add(profMusic);
        string defUcc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "UCC Library");
        candidates.Add(defUcc);
        foreach (var root in candidates)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string normRoot = root.TrimEnd('\\', '/') + "\\";
            if (normDir.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // --- 3. 48 GB HI-RES LOSSLESS GAME SOUNDTRACK (OST) SCANNER & STREAMER ---
    public List<OstAlbumEntry> GetOstAlbums(bool forceRescan = false)
    {
        if (!forceRescan && _cachedAlbums != null) return _cachedAlbums;

        if (!forceRescan && File.Exists(_ostCachePath))
        {
            try
            {
                var cached = JsonSerializer.Deserialize<List<OstAlbumEntry>>(File.ReadAllText(_ostCachePath));
                if (cached != null && cached.Count > 0)
                {
                    var cleaned = cached
                        .Where(a => !IsInsideUniversalMusicLibrary(a.FolderPath))
                        .Select(a =>
                        {
                            if (a.GameName.Equals("Steam", StringComparison.OrdinalIgnoreCase) ||
                                a.GameName.Equals("Users", StringComparison.OrdinalIgnoreCase) ||
                                a.GameName.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase))
                            {
                                var (fixedGame, fixedAlb) = DeriveGameAndAlbumNames(a.FolderPath);
                                return a with { GameName = fixedGame, AlbumTitle = fixedAlb };
                            }
                            return a;
                        })
                        .ToList();
                    _cachedAlbums = cleaned;
                    return _cachedAlbums;
                }
            }
            catch { }
        }

        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootsList = new List<string>();
        foreach (var v in PcProfileManager.Current.AllGameVaults())
        {
            rootsList.Add(v);
            string steamCommon = Path.Combine(v, @"SteamLibrary\steamapps\common");
            if (Directory.Exists(steamCommon)) rootsList.Add(steamCommon);
        }
        if (!PcProfileManager.PortableIsolatedMode)
        {
            string sRoot = Path.Combine(PcProfileManager.Current.SteamRoot, @"steamapps\common");
            if (Directory.Exists(sRoot)) rootsList.Add(sRoot);
            rootsList.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        }
        else
        {
            rootsList.Add(Path.Combine(ProcessRunner.GameToolsDir, "MockMusic"));
        }
        var roots = rootsList.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            CollectOstDirectories(root, currentDepth: 0, maxDepth: 5, candidateDirs);
        }

        var rawAlbums = new List<OstAlbumEntry>();
        foreach (var dir in candidateDirs)
        {
            try
            {
                var files = Directory.EnumerateFiles(dir)
                    .Where(f => AudioExts.Contains(Path.GetExtension(f)))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (files.Count < 3) continue;

                // Prefer lossless tracks inside the same folder if both WAV/FLAC and MP3 sit side-by-side in one folder
                var losslessFiles = files.Where(f =>
                {
                    string ext = Path.GetExtension(f);
                    return ext.Equals(".flac", StringComparison.OrdinalIgnoreCase) || ext.Equals(".wav", StringComparison.OrdinalIgnoreCase);
                }).ToList();

                var chosenFiles = losslessFiles.Count >= 3 ? losslessFiles : files;
                double totalMb = Math.Round(chosenFiles.Sum(f => new FileInfo(f).Length) / (1024.0 * 1024.0), 1);
                if (totalMb < 8.0) continue; // Ignore tiny SFX snippets

                string primaryExt = Path.GetExtension(chosenFiles[0]).TrimStart('.').ToUpperInvariant();
                bool isLossless = primaryExt is "FLAC" or "WAV";

                var (gameName, albumTitle) = DeriveGameAndAlbumNames(dir);
                string? cover = FindBestAlbumCover(dir);
                string id = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(dir.ToLowerInvariant())))[..12].ToLowerInvariant();

                var tracks = chosenFiles.Select((f, idx) =>
                {
                    var fi = new FileInfo(f);
                    string cleanTitle = Regex.Replace(Path.GetFileNameWithoutExtension(fi.Name), @"^\s*\d+[\.\-\s_]+", "").Replace('_', ' ').Trim();
                    if (string.IsNullOrWhiteSpace(cleanTitle)) cleanTitle = Path.GetFileNameWithoutExtension(fi.Name);
                    return new OstTrackEntry(
                        idx,
                        cleanTitle,
                        fi.Name,
                        fi.FullName,
                        fi.Extension.TrimStart('.').ToUpperInvariant(),
                        Math.Round(fi.Length / (1024.0 * 1024.0), 2)
                    );
                }).ToList();

                rawAlbums.Add(new OstAlbumEntry(
                    id,
                    albumTitle,
                    gameName,
                    dir,
                    primaryExt,
                    isLossless,
                    tracks.Count,
                    totalMb,
                    cover,
                    tracks
                ));
            }
            catch { }
        }

        // If a soundtrack exists as both "...\OST\FLAC" and "...\OST\MP3", keep both or rank Lossless first!
        _cachedAlbums = rawAlbums
            .OrderByDescending(a => a.IsLossless)
            .ThenBy(a => a.GameName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.AlbumTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_ostCachePath)!);
            File.WriteAllText(_ostCachePath, JsonSerializer.Serialize(_cachedAlbums), new UTF8Encoding(false));
        }
        catch { }

        return _cachedAlbums;
    }

    private static void CollectOstDirectories(string dir, int currentDepth, int maxDepth, HashSet<string> results)
    {
        if (currentDepth > maxDepth) return;
        if (IsInsideUniversalMusicLibrary(dir)) return;
        if (GameAssetExcludeRegex.IsMatch(dir + "\\")) return;

        string leaf = Path.GetFileName(dir);
        bool matchesOstHint = OstDirHintRegex.IsMatch(dir);

        try
        {
            if (matchesOstHint)
            {
                if (Directory.EnumerateFiles(dir).Any(f => AudioExts.Contains(Path.GetExtension(f))))
                    results.Add(dir);
            }
            else if (currentDepth == 1)
            {
                // Catch top-level game dirs like D:\Games\Rail Route where numbered soundtrack WAVs sit directly in root
                var numberedAudio = Directory.EnumerateFiles(dir)
                    .Where(f => AudioExts.Contains(Path.GetExtension(f)) && Regex.IsMatch(Path.GetFileName(f), @"^\d{1,2}[\.\s\-_]"))
                    .Take(4)
                    .Count();
                if (numberedAudio >= 3) results.Add(dir);
            }

            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                string subName = Path.GetFileName(sub);
                if (subName.StartsWith(".", StringComparison.Ordinal)) continue;
                CollectOstDirectories(sub, currentDepth + 1, maxDepth, results);
            }
        }
        catch { }
    }

    public static (string GameName, string AlbumTitle) DeriveGameAndAlbumNames(string dir)
    {
        var parts = dir.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        string gameRaw = "";

        // 1. Standard Steam / SteamLibrary path anywhere on disk: ...\steamapps\common\<GameName>\...
        for (int i = 0; i < parts.Length - 2; i++)
        {
            if (parts[i].Equals("steamapps", StringComparison.OrdinalIgnoreCase) &&
                parts[i + 1].Equals("common", StringComparison.OrdinalIgnoreCase))
            {
                gameRaw = parts[i + 2];
                break;
            }
        }

        // 2. Configured Game Vaults (any depth, e.g. D:\Games\<Game>\..., C:\GOG Games\<Game>\..., D:\Epic Games\<Game>\...)
        if (string.IsNullOrEmpty(gameRaw))
        {
            string normDir = dir.Replace('/', '\\').TrimEnd('\\') + "\\";
            foreach (var v in PcProfileManager.Current.AllGameVaults())
            {
                if (string.IsNullOrWhiteSpace(v)) continue;
                string normVault = v.Replace('/', '\\').TrimEnd('\\') + "\\";
                if (normDir.StartsWith(normVault, StringComparison.OrdinalIgnoreCase) && normDir.Length > normVault.Length)
                {
                    string rel = normDir[normVault.Length..];
                    string firstSeg = rel.Split('\\', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                    if (!string.IsNullOrEmpty(firstSeg) && !firstSeg.Equals("SteamLibrary", StringComparison.OrdinalIgnoreCase))
                    {
                        gameRaw = firstSeg;
                        break;
                    }
                }
            }
        }

        // 3. Common store folders or Users\<User>\Music\<ArtistOrGame>\...
        if (string.IsNullOrEmpty(gameRaw))
        {
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (Regex.IsMatch(parts[i], @"^(Games|Spiele|GOG Games|Epic Games|XboxGames|Ubisoft Game Launcher)$", RegexOptions.IgnoreCase))
                {
                    string cand = parts[i + 1];
                    if (cand.Equals("games", StringComparison.OrdinalIgnoreCase) && i + 2 < parts.Length)
                        cand = parts[i + 2];
                    gameRaw = cand;
                    break;
                }
                if (parts[i].Equals("Users", StringComparison.OrdinalIgnoreCase) && i + 3 < parts.Length &&
                    Regex.IsMatch(parts[i + 2], @"^(Music|Musik|My Music)$", RegexOptions.IgnoreCase))
                {
                    gameRaw = parts[i + 3];
                    break;
                }
            }
        }

        // 4. Safe fallback that skips generic OS/store directory names
        if (string.IsNullOrEmpty(gameRaw))
        {
            var genericFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Program Files", "Program Files (x86)", "Steam", "SteamLibrary", "steamapps", "common",
                "Users", Environment.UserName, "Music", "Musik", "Documents", "Downloads",
                "FLAC", "WAV", "MP3", "OST", "Soundtrack", "Soundtracks", "Bonus", "Extras"
            };
            gameRaw = parts.Skip(1).FirstOrDefault(p => !genericFolders.Contains(p)) ?? Path.GetFileName(dir);
        }
        if (parts.Length >= 2 && parts[1].Equals("Persona 5 Royal", StringComparison.OrdinalIgnoreCase))
            gameRaw = "Persona 5 Royal";

        string cleanGame = Regex.Replace(gameRaw, @"(-SteamRIP\.com|-InsaneRamZes|\.Digital\.Deluxe.*|\.v\d+.*)$", "", RegexOptions.IgnoreCase)
            .Replace('.', ' ')
            .Trim();

        string leaf = Path.GetFileName(dir.TrimEnd('\\', '/'));
        string parent = parts.Length >= 2 ? parts[^2] : leaf;
        string albumTitle = Regex.IsMatch(leaf, @"^(flac|wav|mp3|\.wav|ost|soundtrack)$", RegexOptions.IgnoreCase)
            ? $"{parent} ({leaf.Trim('.').ToUpperInvariant()})"
            : leaf;

        if (albumTitle.Equals(gameRaw, StringComparison.OrdinalIgnoreCase))
            albumTitle = $"{cleanGame} Original Soundtrack";

        return (cleanGame, albumTitle.Replace('_', ' ').Trim());
    }

    private static string? FindBestAlbumCover(string dir)
    {
        string? cur = dir;
        for (int i = 0; i < 3 && !string.IsNullOrWhiteSpace(cur) && Directory.Exists(cur); i++)
        {
            try
            {
                var imgs = Directory.EnumerateFiles(cur)
                    .Where(f =>
                    {
                        string ext = Path.GetExtension(f);
                        return ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".png", StringComparison.OrdinalIgnoreCase);
                    })
                    .ToList();

                var best = imgs.FirstOrDefault(f => Regex.IsMatch(Path.GetFileName(f), @"(?i)(cover|folder|front|album|art|ost|poster)"))
                        ?? imgs.FirstOrDefault();
                if (best != null) return best;
            }
            catch { }
            cur = Path.GetDirectoryName(cur);
        }
        return null;
    }

    public OstAlbumEntry? GetAlbumById(string albumId)
    {
        return GetOstAlbums(false).FirstOrDefault(a => a.Id.Equals(albumId, StringComparison.OrdinalIgnoreCase));
    }

    public object GetAllOstTracksFlat()
    {
        var albums = GetOstAlbums(false);
        var list = new List<object>(albums.Sum(a => a.TrackCount));
        foreach (var a in albums)
        {
            var m = _metaEnrich?.GetMusicMetaEntry(a.GameName, a.AlbumTitle);
            int bpm = m?["bpm"]?.GetValue<int>() ?? 0;
            string mk = m?["musicalKey"]?.GetValue<string>() ?? "";
            int en = m?["energy"]?.GetValue<int>() ?? 0;
            string genre = m?["genre"]?.GetValue<string>() ?? "";
            var moodArr = m?["mood"] as JsonArray;
            var moods = moodArr != null ? moodArr.Select(x => x?.GetValue<string>() ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList() : new List<string>();
            bool hasCover = !string.IsNullOrEmpty(a.LocalCoverPath);
            long addedTs = 0;
            if (!string.IsNullOrWhiteSpace(a.FolderPath) && !UniversalPlatformResolver.ShouldSkipSleepingStorage(a.FolderPath))
            {
                try
                {
                    if (Directory.Exists(a.FolderPath))
                        addedTs = Math.Max(
                            new DateTimeOffset(Directory.GetCreationTimeUtc(a.FolderPath)).ToUnixTimeSeconds(),
                            new DateTimeOffset(Directory.GetLastWriteTimeUtc(a.FolderPath)).ToUnixTimeSeconds());
                }
                catch { }
            }
            foreach (var t in a.Tracks)
            {
                list.Add(new
                {
                    id = $"ost_{a.Id}_{t.Index}",
                    itemId = $"{a.Id}::{t.Index}",
                    albumId = a.Id,
                    trackIndex = t.Index,
                    title = t.Title,
                    artist = a.GameName,
                    album = a.AlbumTitle,
                    format = t.Format,
                    isLossless = a.IsLossless,
                    sizeMb = t.SizeMb,
                    downloadedTs = addedTs,
                    source = "ost",
                    hasCover,
                    genre,
                    bpm,
                    musicalKey = mk,
                    energy = en,
                    mood = moods
                });
            }
        }
        return new { ok = true, count = list.Count, tracks = list };
    }

    private void SaveOstCacheSafe(List<OstAlbumEntry> updated)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_ostCachePath)!);
            File.WriteAllText(_ostCachePath, JsonSerializer.Serialize(updated, UccJson.Default), new UTF8Encoding(false));
        }
        catch { }
    }

    public object DeleteOstAlbum(string albumId)
    {
        var all = GetOstAlbums(false).ToList();
        var alb = all.FirstOrDefault(a => a.Id.Equals(albumId, StringComparison.OrdinalIgnoreCase));
        if (alb == null) return new { ok = false, message = "OST album not found." };
        try
        {
            if (Directory.Exists(alb.FolderPath))
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(
                    alb.FolderPath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            all.RemoveAll(a => a.Id.Equals(albumId, StringComparison.OrdinalIgnoreCase));
            _cachedAlbums = all;
            SaveOstCacheSafe(all);
            return new { ok = true, message = $"Moved OST album '{alb.AlbumTitle}' ({alb.TrackCount} tracks) to Recycle Bin." };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
    }

    public object DeleteOstTrack(string albumId, int trackIndex)
    {
        var all = GetOstAlbums(false).ToList();
        int idx = all.FindIndex(a => a.Id.Equals(albumId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return new { ok = false, message = "OST album not found." };
        var alb = all[idx];
        var tr = alb.Tracks.FirstOrDefault(t => t.Index == trackIndex);
        if (tr == null) return new { ok = false, message = "OST track not found." };
        try
        {
            if (File.Exists(tr.FilePath))
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                    tr.FilePath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            var remaining = alb.Tracks
                .Where(t => t.Index != trackIndex)
                .Select((t, i) => t with { Index = i })
                .ToList();
            if (remaining.Count == 0)
            {
                all.RemoveAt(idx);
            }
            else
            {
                all[idx] = alb with
                {
                    TrackCount = remaining.Count,
                    TotalSizeMb = Math.Round(remaining.Sum(x => x.SizeMb), 1),
                    Tracks = remaining
                };
            }
            _cachedAlbums = all;
            SaveOstCacheSafe(all);
            return new { ok = true, message = $"Moved '{tr.Title}' to Recycle Bin." };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
    }

    public (string? FilePath, string ContentType) ResolveValidatedTrackStream(string albumId, int trackIndex)
    {
        var album = GetAlbumById(albumId);
        if (album == null || trackIndex < 0 || trackIndex >= album.Tracks.Count)
            return (null, "");

        string path = album.Tracks[trackIndex].FilePath;
        if (!File.Exists(path)) return (null, "");

        string mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".flac" => "audio/flac",
            ".wav" => "audio/wav",
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".ogg" => "audio/ogg",
            _ => "application/octet-stream"
        };
        return (path, mime);
    }

    // =========================================================================
    // TOOL #28: QOBUZ DESKTOP LIVE NOW-PLAYING, SYNCED LYRICS BRIDGE & TRANSPORT
    // =========================================================================

    private static (bool Running, IntPtr MainWindowHandle, string MainWindowTitle, HashSet<int> Pids) InspectRunningQobuzProcesses()
    {
        var pids = new HashSet<int>();
        IntPtr bestHwnd = IntPtr.Zero;
        string bestTitle = "";

        Process[] procs = Array.Empty<Process>();
        try
        {
            procs = Process.GetProcessesByName("Qobuz");
            foreach (var p in procs)
            {
                try
                {
                    pids.Add(p.Id);
                    IntPtr hwnd = p.MainWindowHandle;
                    if (hwnd != IntPtr.Zero)
                    {
                        string t = (p.MainWindowTitle ?? "").Trim();
                        if (bestHwnd == IntPtr.Zero || (!string.IsNullOrWhiteSpace(t) && !t.Equals("Qobuz", StringComparison.OrdinalIgnoreCase)))
                        {
                            bestHwnd = hwnd;
                            if (!string.IsNullOrWhiteSpace(t)) bestTitle = t;
                        }
                    }
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            foreach (var p in procs)
            {
                try { p.Dispose(); } catch { }
            }
        }

        return (pids.Count > 0, bestHwnd, bestTitle, pids);
    }

    private static (bool HasTrack, string Track, string Artist) ParseQobuzWindowTitle(string rawTitle)
    {
        string s = (rawTitle ?? "").Trim();
        if (string.IsNullOrWhiteSpace(s)) return (false, "", "");

        foreach (var suffix in new[] { " - Qobuz", " — Qobuz", " – Qobuz", " | Qobuz" })
        {
            if (s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                s = s[..^suffix.Length].Trim();
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(s)
            || s.Equals("Qobuz", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Qobuz Desktop", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Qobuz Player", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "", "");
        }

        foreach (var sep in new[] { " - ", " — ", " – " })
        {
            if (!s.Contains(sep, StringComparison.Ordinal)) continue;
            var parts = s.Split(sep, StringSplitOptions.TrimEntries);
            if (parts.Length >= 2)
            {
                string track = string.Join(sep, parts[..^1]).Trim();
                string artist = parts[^1].Trim();
                if (!string.IsNullOrEmpty(track))
                    return (true, track, artist);
            }
        }

        return (true, s, "");
    }

    private static (bool SessionFound, bool IsActive, float PeakValue, int EndpointSampleRate, int EndpointBitDepth) InspectQobuzWasapiSession(HashSet<int> qobuzPids)
    {
        if (qobuzPids.Count == 0) return (false, false, 0f, 0, 0);

        bool found = false;
        bool active = false;
        float maxPeak = 0f;
        int epRate = 0;
        int epBits = 0;

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    var sessions = dev.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var s = sessions[i];
                        int pid = 0;
                        try { pid = (int)s.GetProcessID; } catch { }
                        bool match = pid > 0 && qobuzPids.Contains(pid);
                        if (!match)
                        {
                            try
                            {
                                string sid = s.GetSessionIdentifier ?? "";
                                if (sid.Contains("Qobuz.exe", StringComparison.OrdinalIgnoreCase))
                                    match = true;
                            }
                            catch { }
                        }
                        if (!match) continue;

                        found = true;
                        try
                        {
                            if (s.State == AudioSessionState.AudioSessionStateActive)
                                active = true;
                        }
                        catch { }
                        try
                        {
                            float pk = s.AudioMeterInformation.MasterPeakValue;
                            if (pk > maxPeak) maxPeak = pk;
                        }
                        catch { }

                        if (epRate == 0)
                        {
                            try
                            {
                                using var ac = dev.CreateAudioClient();
                                var mix = ac.MixFormat;
                                epRate = mix.SampleRate;
                                epBits = mix.BitsPerSample;
                            }
                            catch { }
                        }
                    }
                }
                catch { }
                finally
                {
                    try { dev.Dispose(); } catch { }
                }
            }
        }
        catch { }

        return (found, active, maxPeak, epRate, epBits);
    }

    private QobuzDbEnrichedTrack? LookupQobuzTrackInSqlite(string parsedTrack, string parsedArtist)
    {
        if (!File.Exists(QobuzDbPath) || string.IsNullOrWhiteSpace(parsedTrack))
            return null;

        try
        {
            string cs = new SqliteConnectionStringBuilder
            {
                DataSource = QobuzDbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Shared
            }.ToString();

            using var conn = new SqliteConnection(cs);
            conn.Open();

            static (long Id, string Title, string Artist, string Album, string ReleaseId, int DurationSec, string CoverUrl)? QueryCandidate(
                SqliteConnection c,
                string wantTitle,
                string wantArtist,
                bool exactTitle)
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = exactTitle
                    ? @"
                        SELECT id, title,
                               COALESCE(NULLIF(track_artists_names, ''), NULLIF(release_artists_names, ''), composer_name, ''),
                               COALESCE(release_name, ''), COALESCE(release_id, ''),
                               COALESCE(duration, 0), COALESCE(release_image_small, '')
                        FROM S_Track
                        WHERE LOWER(title) = LOWER($title)
                          AND ($artist = '' OR LOWER(COALESCE(track_artists_names, '')) LIKE $artistLike OR LOWER(COALESCE(release_artists_names, '')) LIKE $artistLike OR LOWER(COALESCE(composer_name, '')) LIKE $artistLike)
                        LIMIT 1"
                    : @"
                        SELECT id, title,
                               COALESCE(NULLIF(track_artists_names, ''), NULLIF(release_artists_names, ''), composer_name, ''),
                               COALESCE(release_name, ''), COALESCE(release_id, ''),
                               COALESCE(duration, 0), COALESCE(release_image_small, '')
                        FROM S_Track
                        WHERE LOWER(title) LIKE $titleLike
                          AND ($artist = '' OR LOWER(COALESCE(track_artists_names, '')) LIKE $artistLike OR LOWER(COALESCE(release_artists_names, '')) LIKE $artistLike OR LOWER(COALESCE(composer_name, '')) LIKE $artistLike)
                        ORDER BY LENGTH(title) ASC
                        LIMIT 1";
                cmd.Parameters.AddWithValue("$title", wantTitle);
                cmd.Parameters.AddWithValue("$titleLike", $"%{wantTitle.ToLowerInvariant()}%");
                cmd.Parameters.AddWithValue("$artist", wantArtist ?? "");
                cmd.Parameters.AddWithValue("$artistLike", $"%{(wantArtist ?? "").ToLowerInvariant()}%");

                using var r = cmd.ExecuteReader();
                if (!r.Read()) return null;
                string img = r.IsDBNull(6) ? "" : r.GetString(6);
                if (!string.IsNullOrWhiteSpace(img))
                    img = img.Replace("_230.jpg", "_600.jpg", StringComparison.OrdinalIgnoreCase);

                return (
                    r.GetInt64(0),
                    r.IsDBNull(1) ? wantTitle : r.GetString(1),
                    r.IsDBNull(2) ? (wantArtist ?? "") : r.GetString(2),
                    r.IsDBNull(3) ? "" : r.GetString(3),
                    r.IsDBNull(4) ? "" : r.GetString(4),
                    r.IsDBNull(5) ? 0 : r.GetInt32(5),
                    img);
            }

            var hit = QueryCandidate(conn, parsedTrack, parsedArtist, exactTitle: true)
                   ?? (!string.IsNullOrWhiteSpace(parsedArtist) ? QueryCandidate(conn, parsedArtist, parsedTrack, exactTitle: true) : null)
                   ?? QueryCandidate(conn, parsedTrack, parsedArtist, exactTitle: false)
                   ?? (!string.IsNullOrWhiteSpace(parsedArtist) ? QueryCandidate(conn, parsedTrack, "", exactTitle: true) : null);

            if (hit == null) return null;
            var h = hit.Value;

            int bitDepth = 0;
            int sampleRate = 0;
            int durSec = h.DurationSec;
            bool isHiRes = false;

            // Enrich exact bit_depth & sampling_rate from L_Track cache table when available
            try
            {
                using var lcmd = conn.CreateCommand();
                lcmd.CommandText = @"
                    SELECT COALESCE(bit_depth, 0), COALESCE(sampling_rate, 0), COALESCE(duration, 0)
                    FROM L_Track
                    WHERE CAST(track_id AS TEXT) = $tid
                    ORDER BY is_completed DESC, id DESC
                    LIMIT 1";
                lcmd.Parameters.AddWithValue("$tid", h.Id.ToString(CultureInfo.InvariantCulture));
                using var lr = lcmd.ExecuteReader();
                if (lr.Read())
                {
                    bitDepth = lr.IsDBNull(0) ? 0 : lr.GetInt32(0);
                    double rawRate = lr.IsDBNull(1) ? 0.0 : lr.GetDouble(1);
                    if (rawRate > 0)
                        sampleRate = rawRate < 1000.0 ? (int)Math.Round(rawRate * 1000.0) : (int)Math.Round(rawRate);
                    if (durSec <= 0 && !lr.IsDBNull(2))
                        durSec = (int)Math.Round(lr.GetDouble(2));
                }
            }
            catch { }

            // Check Collection_Item hires flag for the track or parent release
            try
            {
                using var ccmd = conn.CreateCommand();
                ccmd.CommandText = @"
                    SELECT COALESCE(hires, 0)
                    FROM Collection_Item
                    WHERE item_id = $tid OR ($relId != '' AND (item_id = $relId OR release_id = $relId))
                    ORDER BY COALESCE(hires, 0) DESC
                    LIMIT 1";
                ccmd.Parameters.AddWithValue("$tid", h.Id.ToString(CultureInfo.InvariantCulture));
                ccmd.Parameters.AddWithValue("$relId", h.ReleaseId);
                using var cr = ccmd.ExecuteReader();
                if (cr.Read() && !cr.IsDBNull(0))
                    isHiRes = cr.GetInt32(0) != 0;
            }
            catch { }

            if (bitDepth > 16 || sampleRate > 48000)
                isHiRes = true;
            if (bitDepth <= 0)
                bitDepth = isHiRes ? 24 : 16;
            if (sampleRate <= 0)
                sampleRate = isHiRes ? 96000 : 44100;

            return new QobuzDbEnrichedTrack(
                h.Id,
                h.Title,
                h.Artist,
                h.Album,
                h.ReleaseId,
                durSec,
                bitDepth,
                sampleRate,
                isHiRes,
                h.CoverUrl);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Tool #28: Live Qobuz Desktop Now-Playing + WASAPI Active/Peak Detector + Read-Only qobuz.db Enrichment + Monotonic Playhead &amp; Lyrics Bridge.
    /// </summary>
    public async Task<object> GetQobuzLivePlaybackAsync(Wave4SemanticMediaAndHardwareService? lyricsSvc = null, bool includeLyrics = true)
    {
        var procSnap = InspectRunningQobuzProcesses();
        if (!procSnap.Running)
        {
            lock (_qobuzLiveLock)
            {
                _qobuzTrackedSignature = "";
                _qobuzEstimatedPositionSec = 0;
                _qobuzWasSessionActive = false;
                _qobuzLastTickMs = Environment.TickCount64;
            }
            return new
            {
                ok = true,
                running = false,
                isPlaying = false,
                isOutputtingAudio = false,
                wasapiSessionState = "None",
                peakLevel = 0.0,
                title = "",
                artist = "",
                album = "",
                durationSec = 0,
                estimatedPositionSec = 0.0,
                bitDepth = 0,
                sampleRate = 0,
                isHiRes = false,
                coverUrl = "",
                windowTitle = ""
            };
        }

        var parsed = ParseQobuzWindowTitle(procSnap.MainWindowTitle);
        var wasapi = InspectQobuzWasapiSession(procSnap.Pids);

        QobuzDbEnrichedTrack? dbHit = null;
        if (parsed.HasTrack)
        {
            lock (_qobuzLiveLock)
            {
                if (string.Equals(_cachedQobuzRawWindowTitle, procSnap.MainWindowTitle, StringComparison.Ordinal))
                    dbHit = _cachedQobuzDbTrack;
            }
            if (dbHit == null && !string.Equals(_cachedQobuzRawWindowTitle, procSnap.MainWindowTitle, StringComparison.Ordinal))
            {
                dbHit = LookupQobuzTrackInSqlite(parsed.Track, parsed.Artist);
                lock (_qobuzLiveLock)
                {
                    _cachedQobuzRawWindowTitle = procSnap.MainWindowTitle;
                    _cachedQobuzDbTrack = dbHit;
                }
            }
        }

        string title = dbHit?.Title ?? parsed.Track;
        string artist = dbHit?.Artist ?? parsed.Artist;
        string album = dbHit?.Album ?? "";
        int durationSec = dbHit?.DurationSec ?? 0;
        int bitDepth = dbHit?.BitDepth ?? (wasapi.EndpointBitDepth > 0 ? wasapi.EndpointBitDepth : (parsed.HasTrack ? 16 : 0));
        int sampleRate = dbHit?.SampleRate ?? (wasapi.EndpointSampleRate > 0 ? wasapi.EndpointSampleRate : (parsed.HasTrack ? 44100 : 0));
        bool isHiRes = dbHit?.IsHiRes ?? (bitDepth > 16 || sampleRate > 48000);
        string coverUrl = dbHit?.CoverUrl ?? "";

        if (parsed.HasTrack && durationSec <= 0 && _metaEnrich != null)
        {
            var meta = _metaEnrich.GetMusicMetaEntry(artist, title);
            if (meta != null)
            {
                durationSec = meta["durationSec"]?.GetValue<int>() ?? 0;
                if (dbHit == null)
                {
                    int mBd = meta["bitDepth"]?.GetValue<int>() ?? 0;
                    int mSr = meta["sampleRate"]?.GetValue<int>() ?? 0;
                    if (mBd > 0) bitDepth = mBd;
                    if (mSr > 0) sampleRate = mSr;
                    isHiRes = bitDepth > 16 || sampleRate > 48000;
                }
            }
        }

        string trackSig = parsed.HasTrack ? $"{artist}|{title}" : "";
        bool sessionActive = wasapi.IsActive;
        bool isOutputtingAudio = sessionActive && wasapi.PeakValue > 0.0001f;
        bool isPlaying = parsed.HasTrack && sessionActive;

        double estimatedPosSec;
        lock (_qobuzLiveLock)
        {
            long nowMs = Environment.TickCount64;
            if (!parsed.HasTrack)
            {
                _qobuzTrackedSignature = "";
                _qobuzEstimatedPositionSec = 0.0;
                _qobuzWasSessionActive = false;
                _qobuzLastTickMs = nowMs;
            }
            else if (!string.Equals(trackSig, _qobuzTrackedSignature, StringComparison.OrdinalIgnoreCase))
            {
                _qobuzTrackedSignature = trackSig;
                _qobuzEstimatedPositionSec = 0.0;
                _qobuzWasSessionActive = sessionActive;
                _qobuzLastTickMs = nowMs;
            }
            else
            {
                if (_qobuzWasSessionActive && sessionActive && _qobuzLastTickMs > 0)
                {
                    double deltaSec = Math.Max(0.0, (nowMs - _qobuzLastTickMs) / 1000.0);
                    _qobuzEstimatedPositionSec += deltaSec;
                    if (durationSec > 0 && _qobuzEstimatedPositionSec > durationSec)
                        _qobuzEstimatedPositionSec = durationSec;
                }
                _qobuzWasSessionActive = sessionActive;
                _qobuzLastTickMs = nowMs;
            }
            estimatedPosSec = Math.Round(_qobuzEstimatedPositionSec, 2);
        }

        object? lyricsPayload = null;
        if (parsed.HasTrack && includeLyrics && lyricsSvc != null && !string.IsNullOrWhiteSpace(title))
        {
            lock (_qobuzLiveLock)
            {
                if (string.Equals(_cachedQobuzLyricsSignature, trackSig, StringComparison.OrdinalIgnoreCase))
                    lyricsPayload = _cachedQobuzLyricsPayload;
            }
            if (lyricsPayload == null)
            {
                try
                {
                    using var lrcCts = new CancellationTokenSource(TimeSpan.FromSeconds(3.5));
                    lyricsPayload = await lyricsSvc.GetSyncedLyricsAsync(artist, title, album, durationSec, null, lrcCts.Token);
                    lock (_qobuzLiveLock)
                    {
                        _cachedQobuzLyricsSignature = trackSig;
                        _cachedQobuzLyricsPayload = lyricsPayload;
                    }
                }
                catch { }
            }
        }

        return new
        {
            ok = true,
            running = true,
            hasWindow = procSnap.MainWindowHandle != IntPtr.Zero,
            windowTitle = procSnap.MainWindowTitle,
            isPlaying,
            isPaused = parsed.HasTrack && !sessionActive,
            isOutputtingAudio,
            wasapiSessionState = wasapi.SessionFound ? (sessionActive ? "Active" : "Inactive") : "None",
            peakLevel = Math.Round(wasapi.PeakValue, 4),
            peakPct = Math.Round(wasapi.PeakValue * 100.0, 1),
            trackId = dbHit?.TrackId ?? 0,
            releaseId = dbHit?.ReleaseId ?? "",
            title,
            track = title,
            artist,
            album,
            durationSec,
            estimatedPositionSec = estimatedPosSec,
            bitDepth,
            sampleRate,
            isHiRes,
            coverUrl,
            matchedInQobuzDb = dbHit != null,
            lyrics = lyricsPayload
        };
    }

    /// <summary>
    /// Tool #28: Manually aligns / scrubs the Qobuz monotonic playhead tracker (e.g. for exact karaoke lyrics alignment).
    /// </summary>
    public object SyncQobuzPlayheadOffset(double positionSec)
    {
        double clamped = Math.Max(0.0, double.IsFinite(positionSec) ? positionSec : 0.0);
        string sig;
        lock (_qobuzLiveLock)
        {
            _qobuzEstimatedPositionSec = clamped;
            _qobuzLastTickMs = Environment.TickCount64;
            sig = _qobuzTrackedSignature;
        }
        return new
        {
            ok = true,
            estimatedPositionSec = Math.Round(clamped, 2),
            trackSignature = sig,
            message = $"Synced Qobuz playhead tracker to {clamped:0.0}s."
        };
    }

    /// <summary>
    /// Tool #28: Sends Win32 WM_APPCOMMAND directly to Qobuz's MainWindowHandle first so transport controls
    /// target Qobuz even when mpv or YouTube was focused last, falling back to keybd_event only if MainWindowHandle == IntPtr.Zero.
    /// </summary>
    public object SendTargetedQobuzTransport(string action)
    {
        string norm = (action ?? "playPause").Trim().ToLowerInvariant();
        (int appCmd, byte vk, string label) = norm switch
        {
            "next" or "nexttrack" or "skip" => (APPCOMMAND_MEDIA_NEXTTRACK, VK_MEDIA_NEXT_TRACK, "next"),
            "prev" or "previous" or "prevtrack" => (APPCOMMAND_MEDIA_PREVIOUSTRACK, VK_MEDIA_PREV_TRACK, "prev"),
            "stop" => (APPCOMMAND_MEDIA_STOP, VK_MEDIA_STOP, "stop"),
            _ => (APPCOMMAND_MEDIA_PLAY_PAUSE, VK_MEDIA_PLAY_PAUSE, "playPause")
        };

        if (label is "next" or "prev" or "stop")
        {
            lock (_qobuzLiveLock)
            {
                _qobuzEstimatedPositionSec = 0.0;
                _qobuzLastTickMs = Environment.TickCount64;
            }
        }

        var procSnap = InspectRunningQobuzProcesses();
        if (procSnap.MainWindowHandle != IntPtr.Zero)
        {
            IntPtr lParam = (IntPtr)(appCmd << 16);
            bool posted = PostMessage(procSnap.MainWindowHandle, WM_APPCOMMAND, IntPtr.Zero, lParam);
            if (posted)
            {
                return new
                {
                    ok = true,
                    targeted = true,
                    method = "WM_APPCOMMAND",
                    action = label,
                    hwnd = procSnap.MainWindowHandle.ToInt64(),
                    message = $"Sent targeted Qobuz transport command ({label}) directly to Qobuz window."
                };
            }
        }

        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        return new
        {
            ok = true,
            targeted = false,
            method = "keybd_event",
            action = label,
            message = $"Qobuz window handle unavailable — sent global media key fallback ({label})."
        };
    }
}
