using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace UltimateControlCenter.Services;

public sealed class ImportTrackPreview
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public int DurationSec { get; set; }
    public string CoverUrl { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public bool IsLocal { get; set; }
    public string LocalPath { get; set; } = "";
}

public sealed class ImportGroupPreview
{
    public string GroupName { get; set; } = "Imported Playlist";
    public string GroupType { get; set; } = "playlist"; // playlist | album | songs
    public string CoverUrl { get; set; } = "";
    public string Color { get; set; } = "indigo";
    public List<ImportTrackPreview> Tracks { get; set; } = new();
}

public sealed class MusicImportService
{
    private readonly ProcessRunner _runner;
    private readonly CollectionsAndMusicDlService _colDl;
    private readonly MusicAndQobuzService _qobuz;

    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };
    private static readonly HashSet<string> PlaylistExts = new(StringComparer.OrdinalIgnoreCase) { ".m3u", ".m3u8", ".pls", ".xspf" };
    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase) { ".flac", ".wav", ".mp3", ".m4a", ".opus", ".ogg", ".aac", ".wma" };

    private static readonly string QobuzDbPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Qobuz", "qobuz.db");

    static MusicImportService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
    }

    public MusicImportService(ProcessRunner runner, CollectionsAndMusicDlService colDl, MusicAndQobuzService qobuz)
    {
        _runner = runner;
        _colDl = colDl;
        _qobuz = qobuz;
    }

    private static string MakeId(string seed) =>
        "imp_" + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(seed ?? Guid.NewGuid().ToString("N"))))[..10].ToLowerInvariant();

    // ========================= 1. IMPORT FROM WEBSITE / PUBLIC URL =========================

    public async Task<object> PreviewFromUrlAsync(string rawUrl)
    {
        string url = (rawUrl ?? "").Trim();
        if (string.IsNullOrWhiteSpace(url))
            return new { ok = false, message = "Paste a public playlist, album, or track URL." };
        if (!await CollectionsAndMusicDlService.IsSafePublicUrlAsync(url))
            return new { ok = false, message = "Blocked: only public http:// and https:// URLs are allowed." };

        var warnings = new List<string>();

        // 1A. Deezer (public API, zero key, full tracklists + durations + covers)
        var dzMatch = Regex.Match(url, @"deezer\.com/(?:[a-z-]+/)?(playlist|album|track)/(\d+)", RegexOptions.IgnoreCase);
        if (dzMatch.Success)
        {
            string kind = dzMatch.Groups[1].Value.ToLowerInvariant();
            string dzId = dzMatch.Groups[2].Value;
            try
            {
                string raw = await Http.GetStringAsync($"https://api.deezer.com/{kind}/{dzId}");
                var j = JsonNode.Parse(raw);
                if (j != null && j["error"] == null)
                {
                    if (kind == "track")
                    {
                        var tr = new ImportTrackPreview
                        {
                            Id = $"dz_trk_{dzId}",
                            Title = j["title"]?.GetValue<string>() ?? "Track",
                            Artist = j["artist"]?["name"]?.GetValue<string>() ?? "",
                            Album = j["album"]?["title"]?.GetValue<string>() ?? "Singles",
                            DurationSec = j["duration"]?.GetValue<int>() ?? 0,
                            CoverUrl = j["album"]?["cover_big"]?.GetValue<string>() ?? "",
                            SourceUrl = $"{j["artist"]?["name"]?.GetValue<string>()} - {j["title"]?.GetValue<string>()}"
                        };
                        return OkResult("Deezer", new List<ImportGroupPreview>
                        {
                            new() { GroupName = tr.Album, GroupType = "songs", CoverUrl = tr.CoverUrl, Tracks = new() { tr } }
                        }, warnings);
                    }
                    string grpName = j["title"]?.GetValue<string>() ?? $"Deezer {kind}";
                    string grpCover = j["picture_big"]?.GetValue<string>() ?? j["cover_big"]?.GetValue<string>() ?? "";
                    var arr = j["tracks"]?["data"]?.AsArray() ?? new JsonArray();
                    var tracks = new List<ImportTrackPreview>();
                    foreach (var it in arr)
                    {
                        string t = it?["title"]?.GetValue<string>() ?? "";
                        string a = it?["artist"]?["name"]?.GetValue<string>() ?? j["artist"]?["name"]?.GetValue<string>() ?? "";
                        string al = it?["album"]?["title"]?.GetValue<string>() ?? grpName;
                        tracks.Add(new ImportTrackPreview
                        {
                            Id = $"dz_trk_{it?["id"]}",
                            Title = t,
                            Artist = a,
                            Album = al,
                            DurationSec = it?["duration"]?.GetValue<int>() ?? 0,
                            CoverUrl = it?["album"]?["cover_big"]?.GetValue<string>() ?? grpCover,
                            SourceUrl = $"{a} - {t}"
                        });
                    }
                    if (tracks.Count > 0)
                        return OkResult($"Deezer Public {char.ToUpper(kind[0]) + kind[1..]}", new List<ImportGroupPreview>
                        {
                            new() { GroupName = grpName, GroupType = kind == "album" ? "album" : "playlist", CoverUrl = grpCover, Tracks = tracks }
                        }, warnings);
                }
            }
            catch (Exception ex) { warnings.Add($"Deezer API note: {ex.Message}"); }
        }

        // 1B. Spotify public playlist / album / track (embed metadata JSON — zero DRM bypass, zero login!)
        var spMatch = Regex.Match(url, @"open\.spotify\.com/(?:intl-[a-z-]+/)?(playlist|album|track)/([A-Za-z0-9]+)", RegexOptions.IgnoreCase);
        if (spMatch.Success)
        {
            string kind = spMatch.Groups[1].Value.ToLowerInvariant();
            string spId = spMatch.Groups[2].Value;
            try
            {
                string html = await Http.GetStringAsync($"https://open.spotify.com/embed/{kind}/{spId}");
                var mNext = Regex.Match(html, @"<script id=""__NEXT_DATA__""[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                if (mNext.Success)
                {
                    var node = JsonNode.Parse(mNext.Groups[1].Value);
                    var ent = node?["props"]?["pageProps"]?["state"]?["data"]?["entity"];
                    if (ent != null)
                    {
                        string gName = ent["name"]?.GetValue<string>() ?? ent["title"]?.GetValue<string>() ?? $"Spotify {kind}";
                        string gCover = ent["coverArt"]?["sources"]?[0]?["url"]?.GetValue<string>() ?? ent["visualIdentity"]?["image"]?[0]?["url"]?.GetValue<string>() ?? "";
                        var list = ent["trackList"]?.AsArray();
                        var tracks = new List<ImportTrackPreview>();
                        if (list != null && list.Count > 0)
                        {
                            foreach (var it in list)
                            {
                                string title = it?["title"]?.GetValue<string>() ?? "";
                                string artist = (it?["subtitle"]?.GetValue<string>() ?? "").Replace('\u00A0', ' ').Trim();
                                int durMs = it?["duration"]?.GetValue<int>() ?? 0;
                                tracks.Add(new ImportTrackPreview
                                {
                                    Id = MakeId($"sp_{spId}_{artist}_{title}"),
                                    Title = title,
                                    Artist = artist,
                                    Album = kind == "album" ? gName : "",
                                    DurationSec = durMs > 0 ? durMs / 1000 : 0,
                                    CoverUrl = gCover,
                                    SourceUrl = $"{artist} - {title}"
                                });
                            }
                            if (tracks.Count >= 100)
                                warnings.Add("Spotify public embed preview exposes up to 100 tracks. For 100+ song playlists, export CSV with Exportify/TuneMyMusic and drop it in the File / Paste tab.");
                            warnings.Add("Metadata imported cleanly from Spotify public embed (no DRM bypass). Downloads match public audio streams via yt-dlp.");
                            return OkResult($"Spotify Public {char.ToUpper(kind[0]) + kind[1..]} (Embed)", new List<ImportGroupPreview>
                            {
                                new() { GroupName = gName, GroupType = kind == "album" ? "album" : "playlist", CoverUrl = gCover, Color = "emerald", Tracks = tracks }
                            }, warnings);
                        }
                        if (kind == "track")
                        {
                            string title = ent["name"]?.GetValue<string>() ?? ent["title"]?.GetValue<string>() ?? "";
                            string artist = ent["artists"]?[0]?["name"]?.GetValue<string>() ?? "";
                            int durMs = ent["duration"]?.GetValue<int>() ?? 0;
                            if (!string.IsNullOrWhiteSpace(title))
                            {
                                return OkResult("Spotify Track (Embed)", new List<ImportGroupPreview>
                                {
                                    new()
                                    {
                                        GroupName = "Spotify Singles", GroupType = "songs", CoverUrl = gCover, Color = "emerald",
                                        Tracks = new() { new() { Id = MakeId($"sp_{spId}"), Title = title, Artist = artist, Album = "Singles", DurationSec = durMs / 1000, CoverUrl = gCover, SourceUrl = $"{artist} - {title}" } }
                                    }
                                }, warnings);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { warnings.Add($"Spotify embed note: {ex.Message}"); }
            return new
            {
                ok = false,
                message = "Could not read Spotify tracklist (it may be private or blocked). Export it as CSV via Exportify / TuneMyMusic / Soundiiz and drop it in the File / Paste tab!"
            };
        }

        // 1C. Apple Music public album / track / playlist
        if (url.Contains("music.apple.com", StringComparison.OrdinalIgnoreCase))
        {
            var trackParam = Regex.Match(url, @"[?&]i=(\d+)");
            var numMatch = Regex.Match(url, @"/(\d{6,})(?:\?|$|/)");
            string? lookupId = trackParam.Success ? trackParam.Groups[1].Value : (numMatch.Success ? numMatch.Groups[1].Value : null);
            if (!string.IsNullOrEmpty(lookupId))
            {
                try
                {
                    string raw = await Http.GetStringAsync($"https://itunes.apple.com/lookup?id={lookupId}&entity=song&limit=200");
                    var resArr = JsonNode.Parse(raw)?["results"]?.AsArray();
                    if (resArr != null && resArr.Count > 0)
                    {
                        string gName = "Apple Music";
                        string gCover = "";
                        var tracks = new List<ImportTrackPreview>();
                        foreach (var r in resArr)
                        {
                            string wt = r?["wrapperType"]?.GetValue<string>() ?? "";
                            if (wt == "collection")
                            {
                                gName = r?["collectionName"]?.GetValue<string>() ?? gName;
                                gCover = (r?["artworkUrl100"]?.GetValue<string>() ?? "").Replace("100x100bb", "600x600bb");
                            }
                            else if (wt == "track")
                            {
                                string title = r?["trackName"]?.GetValue<string>() ?? "";
                                string artist = r?["artistName"]?.GetValue<string>() ?? "";
                                string album = r?["collectionName"]?.GetValue<string>() ?? gName;
                                string cov = (r?["artworkUrl100"]?.GetValue<string>() ?? gCover).Replace("100x100bb", "600x600bb");
                                tracks.Add(new ImportTrackPreview
                                {
                                    Id = MakeId($"am_{r?["trackId"]}"),
                                    Title = title,
                                    Artist = artist,
                                    Album = album,
                                    DurationSec = (r?["trackTimeMillis"]?.GetValue<int>() ?? 0) / 1000,
                                    CoverUrl = cov,
                                    SourceUrl = $"{artist} - {title}"
                                });
                            }
                        }
                        if (tracks.Count > 0)
                        {
                            warnings.Add("Metadata imported via public iTunes API (no DRM bypass). Downloads match public audio streams via yt-dlp.");
                            return OkResult("Apple Music / iTunes Public API", new List<ImportGroupPreview>
                            {
                                new() { GroupName = gName, GroupType = "album", CoverUrl = gCover, Color = "pink", Tracks = tracks }
                            }, warnings);
                        }
                    }
                }
                catch (Exception ex) { warnings.Add($"Apple lookup note: {ex.Message}"); }
            }
            // Fallback: JSON-LD MusicRecording on public Apple Music playlist pages
            var ld = await TryParseJsonLdMusicAsync(url, "Apple Music", "pink", warnings);
            if (ld != null) return ld;
            return new { ok = false, message = "Apple Music playlist is login/JS-gated. Export it as .m3u/.m3u8/.txt in Apple Music or CSV via TuneMyMusic, then use the File / Paste tab!" };
        }

        // 1D. Universal yt-dlp extractor (YouTube, YT Music, SoundCloud, Bandcamp, Mixcloud, Archive.org, 1,000+ sites!)
        if (File.Exists(ProcessRunner.YtDlpExe))
        {
            var res = await _runner.RunProcessAsync(ProcessRunner.YtDlpExe,
                new[] { "--flat-playlist", "--dump-single-json", "--no-warnings", "--playlist-end", "500", url },
                35000, logActivity: false);
            if (res.Ok && !string.IsNullOrWhiteSpace(res.StdOut))
            {
                try
                {
                    var j = JsonNode.Parse(res.StdOut);
                    bool isPlaylist = j?["_type"]?.GetValue<string>() == "playlist" && j["entries"] is JsonArray;
                    string topTitle = j?["title"]?.GetValue<string>() ?? url;
                    string topThumb = j?["thumbnail"]?.GetValue<string>() ?? "";
                    string src = j?["extractor_key"]?.GetValue<string>() ?? "Web";
                    var tracks = new List<ImportTrackPreview>();
                    if (isPlaylist)
                    {
                        foreach (var e in j!["entries"]!.AsArray())
                        {
                            string eu = e?["url"]?.GetValue<string>() ?? "";
                            if (!string.IsNullOrEmpty(eu) && !eu.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                            {
                                eu = src.Contains("Youtube", StringComparison.OrdinalIgnoreCase)
                                    ? $"https://www.youtube.com/watch?v={eu}"
                                    : url;
                            }
                            string t = e?["title"]?.GetValue<string>() ?? "";
                            if (string.IsNullOrWhiteSpace(t) || t == "[Deleted video]" || t == "[Private video]") continue;
                            tracks.Add(new ImportTrackPreview
                            {
                                Id = MakeId($"yt_{e?["id"]}_{eu}"),
                                Title = t,
                                Artist = e?["uploader"]?.GetValue<string>() ?? j["uploader"]?.GetValue<string>() ?? "",
                                Album = topTitle,
                                DurationSec = (int)Math.Round(e?["duration"]?.GetValue<double>() ?? 0),
                                CoverUrl = e?["thumbnails"]?[0]?["url"]?.GetValue<string>() ?? topThumb,
                                SourceUrl = eu
                            });
                        }
                        if (tracks.Count >= 500) warnings.Add("Preview capped at first 500 tracks.");
                        return OkResult($"{src} Playlist", new List<ImportGroupPreview>
                        {
                            new() { GroupName = topTitle, GroupType = "playlist", CoverUrl = topThumb, Color = "indigo", Tracks = tracks }
                        }, warnings);
                    }
                    else
                    {
                        string t = j?["title"]?.GetValue<string>() ?? topTitle;
                        string a = j?["artist"]?.GetValue<string>() ?? j?["uploader"]?.GetValue<string>() ?? "";
                        string al = j?["album"]?.GetValue<string>() ?? "Singles";
                        tracks.Add(new ImportTrackPreview
                        {
                            Id = MakeId($"yt_{j?["id"]}_{url}"),
                            Title = t,
                            Artist = a,
                            Album = al,
                            DurationSec = (int)Math.Round(j?["duration"]?.GetValue<double>() ?? 0),
                            CoverUrl = topThumb,
                            SourceUrl = url
                        });
                        return OkResult($"{src} Track", new List<ImportGroupPreview>
                        {
                            new() { GroupName = al, GroupType = "songs", CoverUrl = topThumb, Color = "indigo", Tracks = tracks }
                        }, warnings);
                    }
                }
                catch (Exception ex) { warnings.Add($"yt-dlp JSON parse note: {ex.Message}"); }
            }
        }

        // 1E. Generic JSON-LD MusicRecording / MusicAlbum fallback (Tidal, Bandcamp pages, blogs, etc.)
        var generic = await TryParseJsonLdMusicAsync(url, "Web Page (JSON-LD)", "indigo", warnings);
        if (generic != null) return generic;

        return new
        {
            ok = false,
            message = "This URL could not be parsed directly (it may be private, DRM-gated, or unsupported). Export the playlist as .csv / .m3u / .txt (e.g. via Exportify, TuneMyMusic, or Soundiiz) and use the File / Paste tab!"
        };
    }

    private async Task<object?> TryParseJsonLdMusicAsync(string url, string sourceLabel, string color, List<string> warnings)
    {
        try
        {
            string html = await Http.GetStringAsync(url);
            var ogTitle = Regex.Match(html, @"<meta[^>]+property=[""']og:title[""'][^>]+content=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            var ogImg = Regex.Match(html, @"<meta[^>]+property=[""']og:image[""'][^>]+content=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            string grpName = ogTitle.Success ? System.Net.WebUtility.HtmlDecode(ogTitle.Groups[1].Value) : sourceLabel;
            string grpCover = ogImg.Success ? System.Net.WebUtility.HtmlDecode(ogImg.Groups[1].Value) : "";
            var tracks = new List<ImportTrackPreview>();

            foreach (Match m in Regex.Matches(html, @"<script[^>]+type=[""']application/ld\+json[""'][^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                try
                {
                    var node = JsonNode.Parse(m.Groups[1].Value.Trim());
                    ExtractMusicRecordings(node, grpName, grpCover, tracks);
                }
                catch { }
            }
            if (tracks.Count > 0)
            {
                warnings.Add($"Parsed {tracks.Count} track(s) from public page metadata ({sourceLabel}).");
                return OkResult(sourceLabel, new List<ImportGroupPreview>
                {
                    new() { GroupName = grpName, GroupType = "playlist", CoverUrl = grpCover, Color = color, Tracks = tracks }
                }, warnings);
            }
        }
        catch { }
        return null;
    }

    private static void ExtractMusicRecordings(JsonNode? node, string albumName, string cover, List<ImportTrackPreview> outList)
    {
        if (node == null || outList.Count >= 300) return;
        if (node is JsonArray arr)
        {
            foreach (var item in arr) ExtractMusicRecordings(item, albumName, cover, outList);
            return;
        }
        if (node is JsonObject obj)
        {
            string? type = obj["@type"]?.GetValue<string>();
            if (type != null && type.Equals("MusicRecording", StringComparison.OrdinalIgnoreCase))
            {
                string title = obj["name"]?.GetValue<string>() ?? "";
                string artist = "";
                if (obj["byArtist"] is JsonObject ba) artist = ba["name"]?.GetValue<string>() ?? "";
                else if (obj["byArtist"] is JsonArray baa) artist = baa[0]?["name"]?.GetValue<string>() ?? "";
                int dur = ParseIsoDuration(obj["duration"]?.GetValue<string>());
                if (!string.IsNullOrWhiteSpace(title))
                {
                    outList.Add(new ImportTrackPreview
                    {
                        Id = MakeId($"ld_{artist}_{title}"),
                        Title = title,
                        Artist = artist,
                        Album = albumName,
                        DurationSec = dur,
                        CoverUrl = cover,
                        SourceUrl = string.IsNullOrWhiteSpace(artist) ? title : $"{artist} - {title}"
                    });
                }
                return;
            }
            if (obj["track"] != null) ExtractMusicRecordings(obj["track"], obj["name"]?.GetValue<string>() ?? albumName, cover, outList);
            if (obj["itemListElement"] != null) ExtractMusicRecordings(obj["itemListElement"], albumName, cover, outList);
            if (obj["item"] != null) ExtractMusicRecordings(obj["item"], albumName, cover, outList);
        }
    }

    private static int ParseIsoDuration(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return 0;
        var m = Regex.Match(iso, @"PT(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?", RegexOptions.IgnoreCase);
        if (!m.Success) return 0;
        int h = int.TryParse(m.Groups[1].Value, out var hv) ? hv : 0;
        int min = int.TryParse(m.Groups[2].Value, out var mv) ? mv : 0;
        int s = int.TryParse(m.Groups[3].Value, out var sv) ? sv : 0;
        return h * 3600 + min * 60 + s;
    }

    // ========================= 2. IMPORT FROM FILE / PASTE =========================

    public object PreviewFromFileOrText(string fileName, string content, string defaultGroupName = "")
    {
        string text = (content ?? "").Trim('\uFEFF', '\r', '\n', ' ');
        if (string.IsNullOrWhiteSpace(text))
            return new { ok = false, message = "Paste a tracklist or pick a playlist file (.csv, .m3u, .m3u8, .pls, .xspf, .json, .txt)." };

        string ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        string baseName = !string.IsNullOrWhiteSpace(defaultGroupName)
            ? defaultGroupName.Trim()
            : (!string.IsNullOrWhiteSpace(fileName) ? Path.GetFileNameWithoutExtension(fileName) : "Imported Playlist");

        string baseDir = "";
        try { if (!string.IsNullOrWhiteSpace(fileName) && Path.IsPathRooted(fileName)) baseDir = Path.GetDirectoryName(fileName) ?? ""; } catch { }

        List<ImportTrackPreview> tracks;
        string detected;
        var warnings = new List<string>();

        if (ext is ".m3u" or ".m3u8" || text.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
        {
            detected = "M3U / M3U8 Playlist";
            tracks = ParseM3u(text, baseDir, baseName);
        }
        else if (ext == ".pls" || text.StartsWith("[playlist]", StringComparison.OrdinalIgnoreCase))
        {
            detected = "PLS Playlist";
            tracks = ParsePls(text, baseDir, baseName);
        }
        else if (ext == ".xspf" || text.Contains("<playlist", StringComparison.OrdinalIgnoreCase))
        {
            detected = "XSPF Playlist";
            tracks = ParseXspf(text, baseName);
        }
        else if (ext == ".json" || text.StartsWith("[") || text.StartsWith("{"))
        {
            detected = "JSON Tracklist";
            tracks = ParseJsonTracks(text, baseName);
        }
        else if (ext is ".csv" or ".tsv" || LooksLikeCsv(text))
        {
            detected = "CSV / Exportify / TuneMyMusic";
            tracks = ParseCsv(text, ext == ".tsv" ? '\t' : DetectCsvDelimiter(text), baseName);
        }
        else
        {
            detected = "Plain Text Tracklist";
            tracks = ParsePlainText(text, baseName);
        }

        if (tracks.Count == 0)
            return new { ok = false, message = "No tracks could be parsed from that input. Try 'Artist - Title' lines, a CSV export, or an M3U/PLS file." };

        int localCount = tracks.Count(t => t.IsLocal);
        if (localCount > 0)
            warnings.Add($"{localCount} track(s) already exist locally on disk and will link offline without re-downloading.");

        // If tracks contain >=2 distinct albums, group cleanly option is shown in UI (send single group or split)
        var groups = new List<ImportGroupPreview>
        {
            new() { GroupName = baseName, GroupType = "playlist", Color = "indigo", Tracks = tracks }
        };
        return OkResult(detected, groups, warnings);
    }

    private static List<ImportTrackPreview> ParseM3u(string text, string baseDir, string defaultAlbum)
    {
        var list = new List<ImportTrackPreview>();
        int pendingDur = 0;
        string pendingTitle = "";
        foreach (var rawLine in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                var m = Regex.Match(line, @"^#EXTINF:(-?\d+)[^,]*,(.*)$");
                if (m.Success)
                {
                    pendingDur = int.TryParse(m.Groups[1].Value, out var d) && d > 0 ? d : 0;
                    pendingTitle = m.Groups[2].Value.Trim();
                }
                continue;
            }
            if (line.StartsWith("#")) continue;

            string resolved = line;
            if (!line.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !Path.IsPathRooted(line) && !string.IsNullOrEmpty(baseDir))
            {
                try { resolved = Path.GetFullPath(Path.Combine(baseDir, line)); } catch { }
            }
            bool isLocal = !resolved.StartsWith("http", StringComparison.OrdinalIgnoreCase) && File.Exists(resolved) && AudioExts.Contains(Path.GetExtension(resolved));
            string artist = "", title = pendingTitle;
            if (string.IsNullOrWhiteSpace(title)) title = Path.GetFileNameWithoutExtension(line);
            int dash = title.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0) { artist = title[..dash].Trim(); title = title[(dash + 3)..].Trim(); }

            list.Add(new ImportTrackPreview
            {
                Id = MakeId($"m3u_{resolved}_{title}"),
                Title = title,
                Artist = artist,
                Album = defaultAlbum,
                DurationSec = pendingDur,
                SourceUrl = resolved.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? resolved : (string.IsNullOrEmpty(artist) ? title : $"{artist} - {title}"),
                IsLocal = isLocal,
                LocalPath = isLocal ? resolved : ""
            });
            pendingDur = 0;
            pendingTitle = "";
        }
        return list;
    }

    private static List<ImportTrackPreview> ParsePls(string text, string baseDir, string defaultAlbum)
    {
        var files = new Dictionary<int, string>();
        var titles = new Dictionary<int, string>();
        var lens = new Dictionary<int, int>();
        foreach (var rawLine in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(rawLine.Trim(), @"^(File|Title|Length)(\d+)=(.+)$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            string key = m.Groups[1].Value.ToLowerInvariant();
            int n = int.Parse(m.Groups[2].Value);
            string val = m.Groups[3].Value.Trim();
            if (key == "file") files[n] = val;
            else if (key == "title") titles[n] = val;
            else if (key == "length" && int.TryParse(val, out var l) && l > 0) lens[n] = l;
        }
        var list = new List<ImportTrackPreview>();
        foreach (var kv in files.OrderBy(x => x.Key))
        {
            string resolved = kv.Value;
            if (!resolved.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !Path.IsPathRooted(resolved) && !string.IsNullOrEmpty(baseDir))
                try { resolved = Path.GetFullPath(Path.Combine(baseDir, resolved)); } catch { }
            bool isLocal = File.Exists(resolved) && AudioExts.Contains(Path.GetExtension(resolved));
            string full = titles.TryGetValue(kv.Key, out var t) ? t : Path.GetFileNameWithoutExtension(kv.Value);
            string artist = "", title = full;
            int dash = full.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0) { artist = full[..dash].Trim(); title = full[(dash + 3)..].Trim(); }
            list.Add(new ImportTrackPreview
            {
                Id = MakeId($"pls_{resolved}_{title}"),
                Title = title,
                Artist = artist,
                Album = defaultAlbum,
                DurationSec = lens.TryGetValue(kv.Key, out var sec) ? sec : 0,
                SourceUrl = resolved.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? resolved : (string.IsNullOrEmpty(artist) ? title : $"{artist} - {title}"),
                IsLocal = isLocal,
                LocalPath = isLocal ? resolved : ""
            });
        }
        return list;
    }

    private static List<ImportTrackPreview> ParseXspf(string xmlText, string defaultAlbum)
    {
        var list = new List<ImportTrackPreview>();
        try
        {
            var doc = XDocument.Parse(xmlText);
            foreach (var tr in doc.Descendants().Where(e => e.Name.LocalName.Equals("track", StringComparison.OrdinalIgnoreCase)))
            {
                string title = tr.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim() ?? "";
                string artist = tr.Elements().FirstOrDefault(e => e.Name.LocalName == "creator")?.Value.Trim() ?? "";
                string album = tr.Elements().FirstOrDefault(e => e.Name.LocalName == "album")?.Value.Trim() ?? defaultAlbum;
                string durRaw = tr.Elements().FirstOrDefault(e => e.Name.LocalName == "duration")?.Value.Trim() ?? "0";
                string loc = tr.Elements().FirstOrDefault(e => e.Name.LocalName == "location")?.Value.Trim() ?? "";
                int durSec = int.TryParse(durRaw, out var ms) && ms > 0 ? ms / 1000 : 0;
                bool isLocal = false;
                string lp = "";
                if (loc.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
                {
                    lp = Uri.UnescapeDataString(loc[8..]).Replace('/', '\\');
                    isLocal = File.Exists(lp) && AudioExts.Contains(Path.GetExtension(lp));
                }
                if (string.IsNullOrWhiteSpace(title)) continue;
                list.Add(new ImportTrackPreview
                {
                    Id = MakeId($"xspf_{artist}_{title}"),
                    Title = title,
                    Artist = artist,
                    Album = album,
                    DurationSec = durSec,
                    SourceUrl = loc.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? loc : (string.IsNullOrEmpty(artist) ? title : $"{artist} - {title}"),
                    IsLocal = isLocal,
                    LocalPath = isLocal ? lp : ""
                });
            }
        }
        catch { }
        return list;
    }

    private static List<ImportTrackPreview> ParseJsonTracks(string jsonText, string defaultAlbum)
    {
        var list = new List<ImportTrackPreview>();
        try
        {
            var root = JsonNode.Parse(jsonText);
            var arr = root as JsonArray ?? root?["tracks"]?.AsArray() ?? root?["items"]?.AsArray();
            if (arr == null) return list;
            foreach (var it in arr)
            {
                var o = it?["track"] ?? it;
                string title = o?["title"]?.GetValue<string>() ?? o?["name"]?.GetValue<string>() ?? o?["trackName"]?.GetValue<string>() ?? "";
                string artist = o?["artist"]?.GetValue<string>() ?? o?["artistName"]?.GetValue<string>() ?? o?["artists"]?[0]?["name"]?.GetValue<string>() ?? "";
                string album = o?["album"]?.GetValue<string>() ?? o?["albumName"]?.GetValue<string>() ?? o?["album"]?["name"]?.GetValue<string>() ?? defaultAlbum;
                int dur = o?["durationSec"]?.GetValue<int>() ?? 0;
                if (dur == 0 && o?["duration_ms"] != null) dur = (o["duration_ms"]!.GetValue<int>()) / 1000;
                if (dur == 0 && o?["duration"] != null) dur = o["duration"]!.GetValue<int>();
                string url = o?["sourceUrl"]?.GetValue<string>() ?? o?["url"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(title)) continue;
                list.Add(new ImportTrackPreview
                {
                    Id = MakeId($"js_{artist}_{title}"),
                    Title = title,
                    Artist = artist,
                    Album = album,
                    DurationSec = dur,
                    SourceUrl = !string.IsNullOrWhiteSpace(url) ? url : (string.IsNullOrEmpty(artist) ? title : $"{artist} - {title}")
                });
            }
        }
        catch { }
        return list;
    }

    private static bool LooksLikeCsv(string text)
    {
        string first = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return (first.Contains(',') || first.Contains(';') || first.Contains('\t'))
            && Regex.IsMatch(first, @"(?i)(track|title|song|artist|album)");
    }

    private static char DetectCsvDelimiter(string text)
    {
        string first = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        int c = first.Count(x => x == ',');
        int s = first.Count(x => x == ';');
        int t = first.Count(x => x == '\t');
        if (t >= c && t >= s && t > 0) return '\t';
        if (s > c) return ';';
        return ',';
    }

    private static List<string> SplitCsvLine(string line, char delim)
    {
        var cols = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else inQuotes = !inQuotes;
            }
            else if (ch == delim && !inQuotes)
            {
                cols.Add(sb.ToString().Trim());
                sb.Clear();
            }
            else sb.Append(ch);
        }
        cols.Add(sb.ToString().Trim());
        return cols;
    }

    private static List<ImportTrackPreview> ParseCsv(string text, char delim, string defaultAlbum)
    {
        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2) return new();
        var header = SplitCsvLine(lines[0], delim).Select(h => Regex.Replace(h.ToLowerInvariant(), @"[^a-z0-9]+", "")).ToList();
        int FindCol(params string[] names) => header.FindIndex(h => names.Any(n => h == n || h.Contains(n)));

        int iTitle = FindCol("trackname", "title", "songname", "song", "name");
        int iArtist = FindCol("artistnames", "artistname", "artists", "artist", "creator", "performer");
        int iAlbum = FindCol("albumname", "album");
        int iDurMs = FindCol("durationms", "tracktimemillis", "lengthms");
        int iDurSec = iDurMs >= 0 ? -1 : FindCol("duration", "length", "time");
        int iUrl = FindCol("url", "link", "uri");

        if (iTitle < 0) iTitle = 0;
        if (iArtist < 0 && header.Count > 1) iArtist = 1;

        var list = new List<ImportTrackPreview>();
        for (int li = 1; li < lines.Length && list.Count < 1000; li++)
        {
            var cols = SplitCsvLine(lines[li], delim);
            if (iTitle >= cols.Count) continue;
            string title = cols[iTitle];
            if (string.IsNullOrWhiteSpace(title)) continue;
            string artist = (iArtist >= 0 && iArtist < cols.Count) ? cols[iArtist].Replace(';', ',') : "";
            string album = (iAlbum >= 0 && iAlbum < cols.Count && !string.IsNullOrWhiteSpace(cols[iAlbum])) ? cols[iAlbum] : defaultAlbum;
            int durSec = 0;
            if (iDurMs >= 0 && iDurMs < cols.Count && double.TryParse(cols[iDurMs], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ms)) durSec = (int)Math.Round(ms / 1000.0);
            else if (iDurSec >= 0 && iDurSec < cols.Count) durSec = ParseFlexDuration(cols[iDurSec]);
            string url = (iUrl >= 0 && iUrl < cols.Count && cols[iUrl].StartsWith("http", StringComparison.OrdinalIgnoreCase)) ? cols[iUrl] : "";

            list.Add(new ImportTrackPreview
            {
                Id = MakeId($"csv_{li}_{artist}_{title}"),
                Title = title,
                Artist = artist,
                Album = album,
                DurationSec = durSec,
                SourceUrl = !string.IsNullOrWhiteSpace(url) ? url : (string.IsNullOrEmpty(artist) ? title : $"{artist} - {title}")
            });
        }
        return list;
    }

    private static int ParseFlexDuration(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        if (raw.Contains(':'))
        {
            var parts = raw.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], out var m) && int.TryParse(parts[1], out var s)) return m * 60 + s;
            if (parts.Length == 3 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var mm) && int.TryParse(parts[2], out var ss)) return h * 3600 + mm * 60 + ss;
        }
        if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) return d > 3600 ? (int)(d / 1000.0) : (int)d;
        return 0;
    }

    private static List<ImportTrackPreview> ParsePlainText(string text, string defaultAlbum)
    {
        var list = new List<ImportTrackPreview>();
        foreach (var rawLine in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = Regex.Replace(rawLine.Trim(), @"^\d+[\.\)\-\s]+", "").Trim();
            if (line.Length < 2) continue;
            string artist = "", title = line;
            int dash = line.IndexOf(" - ", StringComparison.Ordinal);
            if (dash < 0) dash = line.IndexOf(" – ", StringComparison.Ordinal);
            if (dash > 0) { artist = line[..dash].Trim(); title = line[(dash + 3)..].Trim(); }
            list.Add(new ImportTrackPreview
            {
                Id = MakeId($"txt_{artist}_{title}"),
                Title = title,
                Artist = artist,
                Album = defaultAlbum,
                SourceUrl = string.IsNullOrEmpty(artist) ? title : $"{artist} - {title}"
            });
            if (list.Count >= 500) break;
        }
        return list;
    }

    // ========================= 3. LOCAL APPS (QOBUZ, FOLDERS, PLAYLIST FILES) =========================

    public object ScanLocalSources()
    {
        var qobuzPlaylists = new List<object>();
        bool qobuzAvailable = File.Exists(QobuzDbPath);
        if (qobuzAvailable)
        {
            var ov = _qobuz.GetQobuzAndMusicOverview(false);
            var ovJson = JsonNode.Parse(JsonSerializer.Serialize(ov));
            var arr = ovJson?["qobuz"]?["playlists"]?.AsArray();
            if (arr != null)
            {
                foreach (var p in arr)
                {
                    qobuzPlaylists.Add(new
                    {
                        id = p?["id"]?.ToString() ?? "",
                        name = p?["name"]?.GetValue<string>() ?? "Playlist",
                        tracksCount = p?["tracksCount"]?.GetValue<int>() ?? 0,
                        durationMin = p?["durationMin"]?.GetValue<double>() ?? 0,
                        coverUrl = p?["coverUrl"]?.GetValue<string>() ?? ""
                    });
                }
            }
        }

        // Auto-discover .m3u/.m3u8/.pls/.xspf files in watched folders + MyMusic
        var localPlaylists = new List<object>();
        var scanDirs = new HashSet<string>(_colDl.GetExtraLibraryDirs(), StringComparer.OrdinalIgnoreCase);
        string myMusic = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (Directory.Exists(myMusic)) scanDirs.Add(myMusic);
        foreach (var dir in scanDirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 4 };
                foreach (var fp in Directory.EnumerateFiles(dir, "*.*", opts))
                {
                    if (!PlaylistExts.Contains(Path.GetExtension(fp))) continue;
                    localPlaylists.Add(new { filePath = fp, name = Path.GetFileNameWithoutExtension(fp), format = Path.GetExtension(fp).TrimStart('.').ToUpperInvariant(), dir = Path.GetDirectoryName(fp) ?? "" });
                    if (localPlaylists.Count >= 100) break;
                }
            }
            catch { }
        }

        return new
        {
            ok = true,
            qobuzAvailable,
            qobuzPlaylists,
            localPlaylists,
            extraLibraryDirs = _colDl.GetExtraLibraryDirs(),
            libraryDir = _colDl.LibraryRootDir,
            freeSpaceGb = _colDl.GetLibraryFreeSpaceGb(),
            defaultMusicDir = myMusic,
            downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        };
    }

    public object PreviewQobuzPlaylists(List<string>? playlistIds)
    {
        if (!File.Exists(QobuzDbPath))
            return new { ok = false, message = "Qobuz database (qobuz.db) not found on this PC." };

        var ovJson = JsonNode.Parse(JsonSerializer.Serialize(_qobuz.GetQobuzAndMusicOverview(false)));
        var allPls = ovJson?["qobuz"]?["playlists"]?.AsArray() ?? new JsonArray();
        var filterSet = (playlistIds != null && playlistIds.Count > 0)
            ? new HashSet<string>(playlistIds, StringComparer.OrdinalIgnoreCase)
            : null;

        var groups = new List<ImportGroupPreview>();
        foreach (var pl in allPls)
        {
            string pid = pl?["id"]?.ToString() ?? "";
            if (filterSet != null && !filterSet.Contains(pid)) continue;
            string pname = pl?["name"]?.GetValue<string>() ?? $"Qobuz {pid}";
            string pcover = pl?["coverUrl"]?.GetValue<string>() ?? "";
            var trObj = _qobuz.GetQobuzPlaylistTracks(pid);
            var trJson = JsonNode.Parse(JsonSerializer.Serialize(trObj));
            var arr = trJson?["tracks"]?.AsArray() ?? new JsonArray();
            var tracks = new List<ImportTrackPreview>();
            foreach (var t in arr)
            {
                string title = t?["title"]?.GetValue<string>() ?? "";
                string artist = t?["artist"]?.GetValue<string>() ?? "";
                string album = t?["album"]?.GetValue<string>() ?? "";
                tracks.Add(new ImportTrackPreview
                {
                    Id = MakeId($"qb_{pid}_{t?["id"]}"),
                    Title = title,
                    Artist = artist,
                    Album = album,
                    DurationSec = t?["durationSec"]?.GetValue<int>() ?? 0,
                    CoverUrl = t?["coverUrl"]?.GetValue<string>() ?? pcover,
                    SourceUrl = string.IsNullOrEmpty(artist) ? title : $"{artist} - {title}"
                });
            }
            if (tracks.Count > 0)
                groups.Add(new ImportGroupPreview { GroupName = pname, GroupType = "playlist", CoverUrl = pcover, Color = "indigo", Tracks = tracks });
        }

        return OkResult("Qobuz Synced Playlists (SQLite)", groups, new List<string>
        {
            "Imported from your local Qobuz SQLite database as Qobuz-free custom albums — stream online or download offline in any quality."
        });
    }

    public object PreviewLocalPlaylistFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || !PlaylistExts.Contains(Path.GetExtension(filePath)))
            return new { ok = false, message = "Playlist file not found or unsupported format." };
        string content = File.ReadAllText(filePath);
        return PreviewFromFileOrText(filePath, content, Path.GetFileNameWithoutExtension(filePath));
    }

    // ========================= 4. COMMIT IMPORT (+ OPTIONAL OFFLINE DOWNLOAD) =========================

    public async Task<object> CommitImportAsync(JsonElement body)
    {
        string mode = body.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? "import_only") : "import_only";
        string quality = body.TryGetProperty("quality", out var qEl) ? (qEl.GetString() ?? "mp3_320") : "mp3_320";
        string targetColId = body.TryGetProperty("targetCollectionId", out var tcEl) ? (tcEl.GetString() ?? "").Trim() : "";
        bool downloadMissing = mode.Equals("import_and_download", StringComparison.OrdinalIgnoreCase);

        if (!body.TryGetProperty("groups", out var groupsEl) || groupsEl.ValueKind != JsonValueKind.Array)
            return new { ok = false, message = "No groups/tracks supplied to import." };

        int collectionsCreated = 0;
        int tracksAdded = 0;
        int jobsQueued = 0;
        int skippedLocalDl = 0;
        var durationsForEst = new List<int>();
        var createdIds = new List<string>();
        bool addedExtDir = false;

        foreach (var grp in groupsEl.EnumerateArray())
        {
            string gName = grp.TryGetProperty("groupName", out var gn) ? (gn.GetString() ?? "Imported Album").Trim() : "Imported Album";
            string gColor = grp.TryGetProperty("color", out var gc) ? (gc.GetString() ?? "indigo").Trim() : "indigo";
            string gCover = grp.TryGetProperty("coverUrl", out var gv) ? (gv.GetString() ?? "").Trim() : "";
            if (!grp.TryGetProperty("tracks", out var trArr) || trArr.ValueKind != JsonValueKind.Array || trArr.GetArrayLength() == 0)
                continue;

            string colId = !string.IsNullOrEmpty(targetColId)
                ? targetColId
                : _colDl.CreateCollectionInternal(gName, "music", gColor, $"Imported {DateTime.Now:yyyy-MM-dd}", gCover);
            if (string.IsNullOrEmpty(targetColId))
            {
                collectionsCreated++;
                createdIds.Add(colId);
            }

            foreach (var tr in trArr.EnumerateArray())
            {
                string title = tr.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "").Trim() : "";
                if (string.IsNullOrWhiteSpace(title)) continue;
                string artist = tr.TryGetProperty("artist", out var aEl) ? (aEl.GetString() ?? "").Trim() : "";
                string album = tr.TryGetProperty("album", out var alEl) ? (alEl.GetString() ?? gName).Trim() : gName;
                int durSec = tr.TryGetProperty("durationSec", out var dEl) && dEl.ValueKind == JsonValueKind.Number ? dEl.GetInt32() : 0;
                string cover = tr.TryGetProperty("coverUrl", out var cEl) ? (cEl.GetString() ?? gCover).Trim() : gCover;
                string srcUrl = tr.TryGetProperty("sourceUrl", out var sEl) ? (sEl.GetString() ?? "").Trim() : (string.IsNullOrEmpty(artist) ? title : $"{artist} - {title}");
                bool isLocal = tr.TryGetProperty("isLocal", out var lEl) && lEl.ValueKind == JsonValueKind.True;
                string localPath = tr.TryGetProperty("localPath", out var lpEl) ? (lpEl.GetString() ?? "").Trim() : "";
                string itemId = tr.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? MakeId(srcUrl)) : MakeId(srcUrl);

                if (isLocal && !string.IsNullOrEmpty(localPath) && File.Exists(localPath))
                {
                    string? parentDir = Path.GetDirectoryName(localPath);
                    if (!string.IsNullOrEmpty(parentDir) && CollectionsAndMusicDlService.IsSafeLibraryFolder(parentDir))
                    {
                        _colDl.AddExtraLibraryDir(parentDir);
                        addedExtDir = true;
                    }
                    string localId = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(localPath.ToLowerInvariant())))[..12].ToLowerInvariant();
                    _colDl.AddItemToCollectionInternal(colId, new CollectionItemRef
                    {
                        Domain = "music",
                        ItemId = localId,
                        Title = title,
                        Subtitle = string.IsNullOrEmpty(artist) ? album : $"{artist} • {album}",
                        CoverUrl = cover,
                        Source = "local",
                        QueryOrPath = localPath,
                        DurationSec = durSec
                    });
                    tracksAdded++;
                    skippedLocalDl++;
                    continue;
                }

                _colDl.AddItemToCollectionInternal(colId, new CollectionItemRef
                {
                    Domain = "music",
                    ItemId = itemId,
                    Title = title,
                    Subtitle = string.IsNullOrEmpty(artist) ? album : artist,
                    CoverUrl = cover,
                    Source = "online",
                    QueryOrPath = srcUrl,
                    DurationSec = durSec
                });
                tracksAdded++;
                durationsForEst.Add(durSec);

                if (downloadMissing)
                {
                    var payload = JsonSerializer.SerializeToElement(new
                    {
                        queryOrUrl = srcUrl,
                        title,
                        artist,
                        album = gName,
                        coverUrl = cover,
                        quality,
                        isAlbum = false,
                        durationSec = durSec,
                        targetCollectionId = colId
                    });
                    var dlRes = await _colDl.StartDownloadAsync(payload);
                    var dlNode = JsonNode.Parse(JsonSerializer.Serialize(dlRes));
                    if (dlNode?["ok"]?.GetValue<bool>() == true) jobsQueued++;
                }
            }
        }

        if (addedExtDir) _colDl.InvalidateLibraryCache();
        double estMb = CollectionsAndMusicDlService.EstimateSizeMb(durationsForEst, quality);
        _runner.Log("Music Import", $"Imported {tracksAdded} track(s) into {collectionsCreated} album(s), queued {jobsQueued} offline download(s) (~{estMb} MB, {quality})");

        return new
        {
            ok = true,
            collectionsCreated,
            createdCollectionIds = createdIds,
            tracksAdded,
            downloadJobsQueued = jobsQueued,
            skippedLocalAlreadyOnDisk = skippedLocalDl,
            estimatedMb = downloadMissing ? estMb : 0,
            message = downloadMissing
                ? $"Imported {tracksAdded} track(s) into {collectionsCreated} album(s) and queued {jobsQueued} offline download(s) (~{estMb} MB)!"
                : $"Imported {tracksAdded} track(s) into {collectionsCreated} custom album(s) ready to stream online (0 MB downloaded)!"
        };
    }

    private object OkResult(string sourceName, List<ImportGroupPreview> groups, List<string> warnings)
    {
        var allTracks = groups.SelectMany(g => g.Tracks).ToList();
        return new
        {
            ok = true,
            sourceName,
            groups,
            totalGroups = groups.Count,
            totalTracks = allTracks.Count,
            localTracks = allTracks.Count(t => t.IsLocal),
            totalDurationSec = allTracks.Sum(t => t.DurationSec),
            warnings,
            qualityTiers = CollectionsAndMusicDlService.GetQualityTiers(),
            freeSpaceGb = _colDl.GetLibraryFreeSpaceGb()
        };
    }
}
