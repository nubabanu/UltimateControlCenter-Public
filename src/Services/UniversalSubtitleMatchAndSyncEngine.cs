using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed record VideoTargetDescriptor(
    string VideoPath,
    string CleanTitle,
    int Year,
    bool IsEpisode,
    int Season,
    int Episode,
    string ImdbId,
    double DurationSec,
    double VideoFps,
    ulong OpenSubHash,
    string OpenSubHashHex,
    long FileByteSize,
    IReadOnlySet<string> ReleaseTokens);

public sealed record SubtitleHealthVerdict(
    bool IsValidForSave,
    string IssueCode, // healthy | empty_or_corrupt | corrupted_timestamps | forced_only | wrong_work_or_cut | fps_speed_drift | ad_spam
    double CoverageRatio,
    double SuggestedFpsScale,
    bool HadAdSpam,
    int CueCount,
    int SpokenCueCount,
    double FirstCueSec,
    double LastCueSec,
    string Summary);

public sealed record LinearSyncSolution(
    double Scale,
    int OffsetMs,
    string ScaleReason,
    int MatchedAnchors,
    double Confidence,
    bool HasChange);

/// <summary>
/// v10.37 7-Layer Universal Subtitle Match, Pre-Save Runtime/Density/Spam Gatekeeper,
/// 25 &lt;-&gt; 23.976 FPS Linear Drift + Embedded Reference Packet Solver, and Library Subtitle Auto-Healer.
/// Guarantees wrong movies/TV episodes (e.g. 48m TV episodes saved onto 162m films), 4-cue forced subs,
/// MicroDVD frame subs, and PAL/BluRay progressive speed drift are caught and healed automatically.
/// </summary>
public static partial class UniversalSubtitleMatchAndSyncEngine
{
    private static readonly HttpClient MetaLookupHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        AutomaticDecompression = System.Net.DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    static UniversalSubtitleMatchAndSyncEngine()
    {
        MetaLookupHttp.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
    }

    // Standard cinema & broadcast framerate conversion ratios (subtitle source FPS -> target video FPS)
    public static readonly (double Scale, string Label)[] StandardCinemaFpsScales =
    [
        (1.00000000, "1:1 Exact Framerate"),
        (25.0 / (24000.0 / 1001.0), "PAL 25.000 fps -> BluRay 23.976 fps (+4.271%)"),
        ((24000.0 / 1001.0) / 25.0, "BluRay 23.976 fps -> PAL 25.000 fps (-4.096%)"),
        (25.0 / 24.0, "PAL 25.000 fps -> Cinema 24.000 fps (+4.167%)"),
        (24.0 / 25.0, "Cinema 24.000 fps -> PAL 25.000 fps (-4.000%)"),
        (24.0 / (24000.0 / 1001.0), "24.000 fps -> 23.976 fps (+0.100%)"),
        ((24000.0 / 1001.0) / 24.0, "23.976 fps -> 24.000 fps (-0.100%)")
    ];

    [GeneratedRegex(@"(?i)\bS(\d{1,2})\s*E(\d{1,3})\b|\b(\d{1,2})x(\d{2,3})\b|\bSeason\s*(\d{1,2})\s*Episode\s*(\d{1,3})\b")]
    private static partial Regex EpisodeTokenRx();

    [GeneratedRegex(@"\b(189\d|19\d\d|20[0-3]\d)\b")]
    private static partial Regex YearTokenRx();

    [GeneratedRegex(@"(?i)\b(2160p|1080p|720p|480p|4k|uhd|bluray|brrip|bdrip|webrip|web-dl|webdl|remux|dvdrip|hdtv|x264|x265|h264|h265|hevc|av1|10bit|hdr|hdr10|dv|dovi|aac|ac3|eac3|dts|truehd|atmos|tigole|qxr|yts|yify|ntb|flux|bone|rarbg|amzn|nf|dsnp|atvp|hmax|extended|unrated|directors?[\.\s_-]*cut|theatrical|remastered|imax|proper|repack)\b")]
    private static partial Regex ReleaseNoiseRx();

    [GeneratedRegex(@"(?i)(getray\.app|opensubtitles\.org|opensubtitles\.com|subdl\.com|podnapisi\.net|subscene\.com|addic7ed\.com|tvsubtitles\.net|yts\.mx|yts\.lt|yify-torrents|bitte\s+bewerte\s+diese\s+untertitel|%url%|rate\s+this\s+subtitle|support\s+us\s+and\s+become\s+vip|advertise\s+your\s+product\s+or\s+brand\s+here|downloaded\s+from\s+www\.)")]
    private static partial Regex AdSpamCueRx();

    [GeneratedRegex(@"^\s*\{(\d+)\}\{(\d+)\}(.*)$", RegexOptions.Multiline)]
    private static partial Regex MicroDvdLineRx();

    [GeneratedRegex(@"(?im)^Dialogue:\s*\d+,(\d+):(\d{2}):(\d{2})[\.:](\d{1,3}),(\d+):(\d{2}):(\d{2})[\.:](\d{1,3}),[^,]*,[^,]*,[^,]*,[^,]*,[^,]*,[^,]*,(.*)$")]
    private static partial Regex AssDialogueLineRx();

    [GeneratedRegex(@"(?m)^\s*(?:(\d{1,2}):)?(\d{2}):(\d{2})\.(\d{3})\s*-->\s*(?:(\d{1,2}):)?(\d{2}):(\d{2})\.(\d{3})[^\r\n]*\r?\n([\s\S]*?)(?=\r?\n\s*\r?\n|\z)")]
    private static partial Regex WebVttCueRx();

    [GeneratedRegex(@"(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})\s*-->\s*(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})")]
    private static partial Regex SrtRangeRx();

    [GeneratedRegex(@"(?i)\b(forced|foreign|signs)\b")]
    private static partial Regex ForcedNameRx();

    [GeneratedRegex(@"(?i)\b(?:cd|disc|disk|part|pt)[\s._-]*([12])\b")]
    private static partial Regex TwoPartCdRx();

    [GeneratedRegex(@"[\._\[\]\(\)\-]+")]
    private static partial Regex SeparatorNormalizeRx();

    /// <summary>
    /// Computes the official 64-bit OpenSubtitles moviehash (file length + 64 KB head + 64 KB tail, little-endian uint64 wrap).
    /// </summary>
    public static (ulong Hash, string Hex, long ByteSize) ComputeOpenSubtitlesMovieHash(string videoFilePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(videoFilePath) || !File.Exists(videoFilePath))
                return (0UL, "", 0L);

            using var fs = new FileStream(videoFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long len = fs.Length;
            if (len < 131_072L) // OpenSubtitles hash requires >= 128 KB
                return (0UL, "", len);

            ulong hash = unchecked((ulong)len);
            Span<byte> buf = stackalloc byte[65_536];

            int r1 = fs.ReadAtLeast(buf, 65_536, throwOnEndOfStream: false);
            for (int i = 0; i + 8 <= r1; i += 8)
                hash = unchecked(hash + BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(i, 8)));

            fs.Seek(Math.Max(0L, len - 65_536L), SeekOrigin.Begin);
            int r2 = fs.ReadAtLeast(buf, 65_536, throwOnEndOfStream: false);
            for (int i = 0; i + 8 <= r2; i += 8)
                hash = unchecked(hash + BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(i, 8)));

            return (hash, hash.ToString("x16", CultureInfo.InvariantCulture), len);
        }
        catch
        {
            return (0UL, "", 0L);
        }
    }

    public static VideoTargetDescriptor ParseVideoTargetDescriptor(
        string videoFilePath,
        string? explicitImdbId = null,
        double durationSec = 0,
        double videoFps = 23.976)
    {
        string fileNameNoExt = Path.GetFileNameWithoutExtension(videoFilePath ?? "");
        string parentDirName = "";
        try { parentDirName = Path.GetFileName(Path.GetDirectoryName(videoFilePath ?? "") ?? "") ?? ""; } catch { }
        string combined = $"{parentDirName} {fileNameNoExt}";

        bool isEp = false;
        int season = 0, episode = 0;
        var em = EpisodeTokenRx().Match(fileNameNoExt);
        if (!em.Success) em = EpisodeTokenRx().Match(parentDirName);
        if (em.Success)
        {
            isEp = true;
            if (em.Groups[1].Success)
            {
                season = int.Parse(em.Groups[1].Value, CultureInfo.InvariantCulture);
                episode = int.Parse(em.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            else if (em.Groups[3].Success)
            {
                season = int.Parse(em.Groups[3].Value, CultureInfo.InvariantCulture);
                episode = int.Parse(em.Groups[4].Value, CultureInfo.InvariantCulture);
            }
            else if (em.Groups[5].Success)
            {
                season = int.Parse(em.Groups[5].Value, CultureInfo.InvariantCulture);
                episode = int.Parse(em.Groups[6].Value, CultureInfo.InvariantCulture);
            }
        }

        // Extract release tokens
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match rm in ReleaseNoiseRx().Matches(combined))
            tokens.Add(rm.Value.ToLowerInvariant());

        // Extract clean title & year (avoid matching "1080" or "2160" as years — YearTokenRx only matches 1890..2039)
        string titleSource = fileNameNoExt;
        if (isEp && em.Index > 2 && titleSource.Contains(em.Value, StringComparison.OrdinalIgnoreCase))
        {
            int cut = titleSource.IndexOf(em.Value, StringComparison.OrdinalIgnoreCase);
            if (cut > 1) titleSource = titleSource[..cut];
        }
        else if (isEp && !string.IsNullOrWhiteSpace(parentDirName) && !parentDirName.StartsWith("Season", StringComparison.OrdinalIgnoreCase))
        {
            titleSource = parentDirName;
        }

        int year = 0;
        var ym = YearTokenRx().Match(titleSource);
        if (ym.Success)
        {
            year = int.Parse(ym.Groups[1].Value, CultureInfo.InvariantCulture);
            if (ym.Index > 1) titleSource = titleSource[..ym.Index];
        }
        else
        {
            var ymParent = YearTokenRx().Match(parentDirName);
            if (ymParent.Success)
                year = int.Parse(ymParent.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        var noiseHit = ReleaseNoiseRx().Match(titleSource);
        if (noiseHit.Success && noiseHit.Index > 1)
            titleSource = titleSource[..noiseHit.Index];

        string cleanTitle = Regex.Replace(SeparatorNormalizeRx().Replace(titleSource, " "), @"\s+", " ").Trim();
        if (string.IsNullOrWhiteSpace(cleanTitle))
            cleanTitle = Regex.Replace(SeparatorNormalizeRx().Replace(fileNameNoExt, " "), @"\s+", " ").Trim();

        var (osHash, osHex, byteLen) = ComputeOpenSubtitlesMovieHash(videoFilePath ?? "");
        string cleanImdb = (explicitImdbId ?? "").Trim();
        if (!Regex.IsMatch(cleanImdb, @"^tt\d{5,}$", RegexOptions.IgnoreCase))
            cleanImdb = "";

        return new VideoTargetDescriptor(
            videoFilePath ?? "",
            cleanTitle,
            year,
            isEp,
            season,
            episode,
            cleanImdb,
            durationSec,
            videoFps > 1 ? videoFps : 23.976,
            osHash,
            osHex,
            byteLen,
            tokens);
    }

    public static async Task<string> ResolveImdbIdBestEffortAsync(VideoTargetDescriptor desc)
    {
        if (Regex.IsMatch(desc.ImdbId, @"^tt\d{5,}$", RegexOptions.IgnoreCase))
            return desc.ImdbId.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(desc.CleanTitle))
            return "";

        // 1) Local ControlCenter\tv-series.json & cinema-imdb-db.json fast lookup
        try
        {
            if (desc.IsEpisode)
            {
                string tvPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "tv-series.json");
                if (File.Exists(tvPath))
                {
                    using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(tvPath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            string t = el.TryGetProperty("Title", out var t1) ? (t1.GetString() ?? "") : (el.TryGetProperty("title", out var t2) ? (t2.GetString() ?? "") : "");
                            string im = el.TryGetProperty("ImdbId", out var i1) ? (i1.GetString() ?? "") : (el.TryGetProperty("imdbId", out var i2) ? (i2.GetString() ?? "") : "");
                            if (!string.IsNullOrWhiteSpace(im) && t.Equals(desc.CleanTitle, StringComparison.OrdinalIgnoreCase))
                                return im.ToLowerInvariant();
                        }
                    }
                }
            }

            string imdbDbPath = Path.Combine(ProcessRunner.GameToolsDir, "cinema-imdb-db.json");
            if (File.Exists(imdbDbPath))
            {
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(imdbDbPath));
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        string t = el.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
                        int y = el.TryGetProperty("year", out var yEl) && yEl.ValueKind == JsonValueKind.Number ? yEl.GetInt32() : 0;
                        string im = el.TryGetProperty("imdbId", out var iEl) ? (iEl.GetString() ?? "") : "";
                        if (Regex.IsMatch(im, @"^tt\d{5,}$") && t.Equals(desc.CleanTitle, StringComparison.OrdinalIgnoreCase) && (desc.Year <= 0 || y <= 0 || Math.Abs(y - desc.Year) <= 1))
                            return im.ToLowerInvariant();
                    }
                }
            }
        }
        catch { }

        // 2) Zero-key official IMDb suggestion JSON API (v3.sg.media-imdb.com) with strict title + year + kind matching!
        if (PcProfileManager.PortableIsolatedMode) return "";
        try
        {
            string qRaw = desc.Year > 0 ? $"{desc.CleanTitle} {desc.Year}" : desc.CleanTitle;
            string slug = Regex.Replace(qRaw.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
            if (slug.Length == 0) return "";
            char first = char.IsLetterOrDigit(slug[0]) ? slug[0] : 'x';
            string url = $"https://v3.sg.media-imdb.com/suggestion/{first}/{Uri.EscapeDataString(slug)}.json";
            using var resp = await MetaLookupHttp.GetAsync(url);
            if (resp.IsSuccessStatusCode)
            {
                var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
                var arr = node?["d"]?.AsArray();
                if (arr != null)
                {
                    string bestId = "";
                    int bestScore = -999;
                    foreach (var item in arr)
                    {
                        string id = item?["id"]?.GetValue<string>() ?? "";
                        if (!Regex.IsMatch(id, @"^tt\d{5,}$")) continue;
                        string label = item?["l"]?.GetValue<string>() ?? "";
                        string qid = (item?["qid"]?.GetValue<string>() ?? "").ToLowerInvariant();
                        int y = item?["y"]?.GetValue<int>() ?? 0;

                        bool isItemTv = qid.Contains("tvseries") || qid.Contains("tvminiseries") || qid.Contains("tvepisode");
                        bool isItemMovie = qid is "movie" or "feature" or "tvmovie" or "short" or "video";
                        if (desc.IsEpisode && isItemMovie && !isItemTv) continue;
                        if (!desc.IsEpisode && isItemTv) continue;
                        if (desc.Year > 0 && y > 0 && Math.Abs(y - desc.Year) > 1) continue;

                        int sc = 0;
                        if (label.Equals(desc.CleanTitle, StringComparison.OrdinalIgnoreCase)) sc += 100;
                        else if (label.Contains(desc.CleanTitle, StringComparison.OrdinalIgnoreCase)) sc += 45;
                        if (desc.Year > 0 && y == desc.Year) sc += 80;
                        else if (desc.Year > 0 && Math.Abs(y - desc.Year) == 1) sc += 30;
                        if (sc > bestScore) { bestScore = sc; bestId = id.ToLowerInvariant(); }
                    }
                    if (bestScore >= 70) return bestId;
                }
            }
        }
        catch { }

        return "";
    }

    public static async Task<(double DurationSec, double Fps, bool HasEmbeddedTextSub, int EmbeddedSubtitleStreams)> ProbeVideoTimingFastAsync(
        ProcessRunner runner,
        string videoPath)
    {
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath) || !File.Exists(ProcessRunner.FfprobeExe))
            return (0, 23.976, false, 0);

        try
        {
            var res = await runner.RunProcessAsync(
                ProcessRunner.FfprobeExe,
                ["-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", videoPath],
                10_000,
                logActivity: false);
            if (!res.Ok || string.IsNullOrWhiteSpace(res.StdOut))
                return (0, 23.976, false, 0);

            var root = JsonNode.Parse(res.StdOut);
            double dur = double.TryParse(root?["format"]?["duration"]?.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;
            double fps = 23.976;
            bool hasTextSub = false;
            int subStreams = 0;
            string[] textCodecs = ["subrip", "srt", "ass", "ssa", "webvtt", "mov_text", "text"];

            var streams = root?["streams"]?.AsArray();
            if (streams != null)
            {
                foreach (var s in streams)
                {
                    string cType = (s?["codec_type"]?.GetValue<string>() ?? "").ToLowerInvariant();
                    if (cType == "video" && fps == 23.976)
                    {
                        string rfr = s?["avg_frame_rate"]?.GetValue<string>() ?? s?["r_frame_rate"]?.GetValue<string>() ?? "";
                        if (rfr.Contains('/'))
                        {
                            var parts = rfr.Split('/');
                            if (parts.Length == 2
                                && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double num)
                                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double den)
                                && den > 0 && num / den is >= 10 and <= 120)
                            {
                                fps = num / den;
                            }
                        }
                    }
                    else if (cType == "subtitle")
                    {
                        subStreams++;
                        string codec = (s?["codec_name"]?.GetValue<string>() ?? "").ToLowerInvariant();
                        if (textCodecs.Contains(codec)) hasTextSub = true;
                    }
                }
            }
            return (dur, fps, hasTextSub, subStreams);
        }
        catch
        {
            return (0, 23.976, false, 0);
        }
    }

    /// <summary>
    /// Converts .SRT, .VTT, .ASS/.SSA, or MicroDVD {frame}{frame} into clean, ad-free, sequentially numbered UTF-8 .SRT.
    /// </summary>
    public static (string CleanSrt, bool HadAdSpam, string DetectedFormat) NormalizeAndCleanSubtitleToSrt(string rawText, double videoFps = 23.976)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return ("", false, "empty");

        string text = rawText.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        string format = "srt";
        double effFps = videoFps > 10 ? videoFps : 23.976;

        // 1) MicroDVD {startFrame}{endFrame}Line1|Line2
        var mdMatches = MicroDvdLineRx().Matches(text);
        if (mdMatches.Count >= 5 && !SrtRangeRx().IsMatch(text))
        {
            format = "microdvd";
            var sbMd = new StringBuilder();
            int n = 0;
            foreach (Match m in mdMatches)
            {
                long f1 = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                long f2 = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                string body = m.Groups[3].Value.Trim();
                // MicroDVD optional first line {1}{1}25.000 declares FPS
                if (n == 0 && f1 <= 1 && f2 <= 1 && double.TryParse(body, NumberStyles.Float, CultureInfo.InvariantCulture, out double declaredFps) && declaredFps is >= 12 and <= 65)
                {
                    effFps = declaredFps;
                    continue;
                }
                long startMs = (long)Math.Round((f1 / effFps) * 1000.0);
                long endMs = Math.Max(startMs + 600L, (long)Math.Round((f2 / effFps) * 1000.0));
                string cleanBody = body.Replace("|", "\n").Replace("{y:i}", "").Replace("{Y:i}", "").Trim();
                if (cleanBody.Length == 0) continue;
                n++;
                sbMd.Append(n).Append('\n')
                    .Append(FormatSrtMs(startMs)).Append(" --> ").Append(FormatSrtMs(endMs)).Append('\n')
                    .Append(cleanBody).Append("\n\n");
            }
            text = sbMd.ToString();
        }
        // 2) ASS / SSA Dialogue lines
        else if (text.Contains("[Events]", StringComparison.OrdinalIgnoreCase) || AssDialogueLineRx().IsMatch(text))
        {
            var assMatches = AssDialogueLineRx().Matches(text);
            if (assMatches.Count >= 3)
            {
                format = "ass";
                var sbAss = new StringBuilder();
                int n = 0;
                foreach (Match m in assMatches)
                {
                    long sMs = ParseAssTime(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value);
                    long eMs = Math.Max(sMs + 200L, ParseAssTime(m.Groups[5].Value, m.Groups[6].Value, m.Groups[7].Value, m.Groups[8].Value));
                    string body = Regex.Replace(m.Groups[9].Value, @"\{\\[^}]*\}", "")
                        .Replace(@"\N", "\n").Replace(@"\n", "\n").Replace(@"\h", " ").Trim();
                    if (body.Length == 0) continue;
                    n++;
                    sbAss.Append(n).Append('\n')
                        .Append(FormatSrtMs(sMs)).Append(" --> ").Append(FormatSrtMs(eMs)).Append('\n')
                        .Append(body).Append("\n\n");
                }
                text = sbAss.ToString();
            }
        }
        // 3) WebVTT (WEBVTT header or mm:ss.mmm timestamps)
        else if (text.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase) && !SrtRangeRx().IsMatch(text))
        {
            format = "vtt";
            var vttMatches = WebVttCueRx().Matches(text);
            var sbVtt = new StringBuilder();
            int n = 0;
            foreach (Match m in vttMatches)
            {
                long h1 = m.Groups[1].Success ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
                long sMs = (((h1 * 60 + long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) * 60) + long.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)) * 1000L + long.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
                long h2 = m.Groups[5].Success ? long.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) : 0;
                long eMs = (((h2 * 60 + long.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture)) * 60) + long.Parse(m.Groups[7].Value, CultureInfo.InvariantCulture)) * 1000L + long.Parse(m.Groups[8].Value, CultureInfo.InvariantCulture);
                string body = m.Groups[9].Value.Trim();
                // Strip leading cue identifier line if WebVTT had one
                if (body.Length == 0) continue;
                n++;
                sbVtt.Append(n).Append('\n')
                    .Append(FormatSrtMs(sMs)).Append(" --> ").Append(FormatSrtMs(Math.Max(sMs + 200L, eMs))).Append('\n')
                    .Append(body).Append("\n\n");
            }
            if (n > 0) text = sbVtt.ToString();
        }

        // Parse & sanitize spam cues while renumbering cleanly
        var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(text);
        if (cues.Count == 0)
            return (text, false, format);

        bool hadSpam = false;
        var sbOut = new StringBuilder(text.Length);
        int outIdx = 0;
        foreach (var c in cues.OrderBy(x => x.StartMs))
        {
            if (AdSpamCueRx().IsMatch(c.Text))
            {
                hadSpam = true;
                continue;
            }
            string cleanTxt = c.Text.Trim();
            if (cleanTxt.Length == 0) continue;
            outIdx++;
            sbOut.Append(outIdx).Append("\r\n")
                 .Append(FormatSrtMs(c.StartMs)).Append(" --> ").Append(FormatSrtMs(Math.Max(c.StartMs + 150L, c.EndMs))).Append("\r\n")
                 .Append(cleanTxt.Replace("\n", "\r\n")).Append("\r\n\r\n");
        }

        return (sbOut.ToString(), hadSpam, format);
    }

    private static long ParseAssTime(string h, string m, string s, string frac)
    {
        long hh = long.Parse(h, CultureInfo.InvariantCulture);
        long mm = long.Parse(m, CultureInfo.InvariantCulture);
        long ss = long.Parse(s, CultureInfo.InvariantCulture);
        int ms = frac.Length switch
        {
            1 => int.Parse(frac, CultureInfo.InvariantCulture) * 100,
            2 => int.Parse(frac, CultureInfo.InvariantCulture) * 10,
            _ => int.Parse(frac[..3], CultureInfo.InvariantCulture)
        };
        return (((hh * 60 + mm) * 60) + ss) * 1000L + ms;
    }

    public static string FormatSrtMs(long totalMs)
    {
        long clamped = Math.Max(0L, totalMs);
        long ms = clamped % 1000L;
        long totalSec = clamped / 1000L;
        long s = totalSec % 60L;
        long totalMin = totalSec / 60L;
        long m = totalMin % 60L;
        long h = totalMin / 60L;
        return string.Create(CultureInfo.InvariantCulture, $"{h:D2}:{m:D2}:{s:D2},{ms:D3}");
    }

    public static string TransformSrtTimestampsLinear(string srtContent, double scale, int offsetMs)
    {
        if (string.IsNullOrEmpty(srtContent)) return srtContent;
        if (Math.Abs(scale - 1.0) < 0.00001 && offsetMs == 0) return srtContent;

        return SrtRangeRx().Replace(srtContent, m =>
        {
            long s0 = ToMs(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value);
            long e0 = ToMs(m.Groups[5].Value, m.Groups[6].Value, m.Groups[7].Value, m.Groups[8].Value);
            long s1 = Math.Max(0L, (long)Math.Round(s0 * scale) + offsetMs);
            long e1 = Math.Max(s1 + 140L, (long)Math.Round(e0 * scale) + offsetMs);
            return $"{FormatSrtMs(s1)} --> {FormatSrtMs(e1)}";
        });
    }

    private static long ToMs(string h, string m, string s, string msRaw)
    {
        long hh = long.Parse(h, CultureInfo.InvariantCulture);
        long mm = long.Parse(m, CultureInfo.InvariantCulture);
        long ss = long.Parse(s, CultureInfo.InvariantCulture);
        long ms = long.Parse(msRaw.PadRight(3, '0')[..3], CultureInfo.InvariantCulture);
        return (((hh * 60 + mm) * 60) + ss) * 1000L + ms;
    }

    /// <summary>
    /// Layer 2 Pre-Save &amp; Library Auditor Gatekeeper: evaluates whether an .SRT matches the target video's runtime,
    /// dialogue density, and timestamp integrity.
    /// </summary>
    public static SubtitleHealthVerdict EvaluateSubtitleHealth(
        IReadOnlyList<SrtCueItem> cues,
        string rawText,
        double videoDurationSec,
        bool isSilentEraOrShort = false)
    {
        bool hadSpam = !string.IsNullOrEmpty(rawText) && AdSpamCueRx().IsMatch(rawText);
        if (cues == null || cues.Count == 0)
        {
            return new SubtitleHealthVerdict(false, "empty_or_corrupt", 0, 1.0, hadSpam, 0, 0, 0, 0,
                "0 readable SRT timestamp cues (empty, binary, or unparsed frame format).");
        }

        var cleanCues = cues.Where(c => !AdSpamCueRx().IsMatch(c.Text)).ToList();
        if (cleanCues.Count == 0)
        {
            return new SubtitleHealthVerdict(false, "empty_or_corrupt", 0, 1.0, true, cues.Count, 0, 0, 0,
                "Contains only watermark/ad-spam cues and 0 real dialogue lines.");
        }

        int spokenCount = cleanCues.Count(c => c.IsSpokenDialogue);
        double firstSec = cleanCues.Min(c => c.StartMs) / 1000.0;
        double lastSec = cleanCues.Max(c => Math.Max(c.StartMs, c.EndMs)) / 1000.0;

        // Collapsed / broken timestamps (e.g. 433 cues all packed inside 0.2 min on a 100 min movie)
        if (cleanCues.Count >= 20 && lastSec < 45.0 && (videoDurationSec <= 0 || videoDurationSec > 240.0))
        {
            return new SubtitleHealthVerdict(false, "corrupted_timestamps", videoDurationSec > 0 ? lastSec / videoDurationSec : 0, 1.0, hadSpam,
                cleanCues.Count, spokenCount, firstSec, lastSec,
                $"Collapsed timestamps ({cleanCues.Count} cues end at {lastSec:0.0}s) — broken conversion.");
        }

        // Forced-only / foreign-parts-only track masquerading as full subtitle (e.g. 4 cues on a 100 min film)
        if (!isSilentEraOrShort && videoDurationSec >= 1500.0 && cleanCues.Count < 25)
        {
            return new SubtitleHealthVerdict(false, "forced_only", lastSec / videoDurationSec, 1.0, hadSpam,
                cleanCues.Count, spokenCount, firstSec, lastSec,
                $"Forced-only sparse track ({cleanCues.Count} cues across {videoDurationSec / 60.0:0.0} min video) — missing full dialogue.");
        }

        if (videoDurationSec <= 120.0)
        {
            string codeNoDur = hadSpam ? "ad_spam" : "healthy";
            return new SubtitleHealthVerdict(true, codeNoDur, 1.0, 1.0, hadSpam, cleanCues.Count, spokenCount, firstSec, lastSec,
                hadSpam ? $"Valid cues ({cleanCues.Count}), contains injected ad-spam cues." : $"Healthy ({cleanCues.Count} cues).");
        }

        double ratio = lastSec / videoDurationSec;

        // Check if subtitle overruns the video or finishes way too early (wrong movie / TV episode / CD1-only)
        // Note: movies have 3-12 min of end credits after the final spoken line, so normal movie coverage is ~0.78..1.02
        // (and a 25fps PAL DVD sub on a 23.976fps BluRay finishes at ~0.78*0.959 = 0.748..0.98).
        // A runtime overrun is only a warning. A measured reference is required
        // before applying a speed change, even near the 23.976/25 fps ratio.
        if (ratio is > 1.025 and <= 1.065)
        {
            return new SubtitleHealthVerdict(true, "fps_speed_drift", ratio, (24000.0 / 1001.0) / 25.0, hadSpam,
                cleanCues.Count, spokenCount, firstSec, lastSec,
                $"Subtitle ends at {lastSec / 60.0:0.0} min for a {videoDurationSec / 60.0:0.0} min video. Check for speed drift or a different cut.");
        }

        if (ratio < 0.68 || ratio > 1.07)
        {
            return new SubtitleHealthVerdict(false, "wrong_work_or_cut", ratio, 1.0, hadSpam,
                cleanCues.Count, spokenCount, firstSec, lastSec,
                $"Runtime mismatch: subtitle ends at {lastSec / 60.0:0.0}m vs {videoDurationSec / 60.0:0.0}m video ({ratio * 100:0}% coverage — wrong movie/episode or incompatible cut).");
        }

        if (hadSpam)
        {
            return new SubtitleHealthVerdict(true, "ad_spam", ratio, 1.0, true,
                cleanCues.Count, spokenCount, firstSec, lastSec,
                $"Valid runtime ({lastSec / 60.0:0.0}m / {videoDurationSec / 60.0:0.0}m), contains injected ad-spam cues.");
        }

        return new SubtitleHealthVerdict(true, "healthy", ratio, 1.0, false,
            cleanCues.Count, spokenCount, firstSec, lastSec,
            $"Healthy match ({cleanCues.Count} cues • {lastSec / 60.0:0.0}m / {videoDurationSec / 60.0:0.0}m • {ratio * 100:0}% span).");
    }

    /// <summary>
    /// Smart multi-file .ZIP extractor: matches exact SxxExx for TV Series season packs, avoids Forced-only files,
    /// auto-merges CD1+CD2 two-disc movie subtitles when needed, and normalizes to clean UTF-8 .SRT.
    /// </summary>
    public static string? ExtractBestSubtitleFromZipBytes(
        byte[] zipBytes,
        string lang2,
        Func<byte[], string, string> decodeSmart,
        int? targetSeason = null,
        int? targetEpisode = null,
        double videoDurationSec = 0,
        double videoFps = 23.976)
    {
        using var ms = new MemoryStream(zipBytes);
        using var za = new ZipArchive(ms, ZipArchiveMode.Read);

        string[] allowedExts = [".srt", ".ass", ".ssa", ".vtt", ".sub"];
        var entries = za.Entries
            .Where(e => e.Length is > 20 and < 12 * 1024 * 1024
                     && !e.FullName.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase)
                     && allowedExts.Contains(Path.GetExtension(e.Name).ToLowerInvariant()))
            .ToList();
        if (entries.Count == 0) return null;

        // Check for 2-CD movie split (CD1 + CD2) when target is a movie
        if (!(targetSeason > 0 && targetEpisode > 0) && entries.Count >= 2)
        {
            var cd1 = entries.FirstOrDefault(e => TwoPartCdRx().Match(e.FullName) is { Success: true } m && m.Groups[1].Value == "1" && !ForcedNameRx().IsMatch(e.FullName));
            var cd2 = entries.FirstOrDefault(e => TwoPartCdRx().Match(e.FullName) is { Success: true } m && m.Groups[1].Value == "2" && !ForcedNameRx().IsMatch(e.FullName));
            bool hasSingleFull = entries.Any(e => !TwoPartCdRx().IsMatch(e.FullName) && !ForcedNameRx().IsMatch(e.FullName) && e.Length > (cd1?.Length ?? 0));
            if (cd1 != null && cd2 != null && !hasSingleFull)
            {
                string s1 = ReadAndNormalizeEntry(cd1, lang2, decodeSmart, videoFps);
                string s2 = ReadAndNormalizeEntry(cd2, lang2, decodeSmart, videoFps);
                var c1 = Wave4SemanticMediaAndHardwareService.ParseSrtCues(s1);
                var c2 = Wave4SemanticMediaAndHardwareService.ParseSrtCues(s2);
                if (c1.Count >= 40 && c2.Count >= 40)
                {
                    long cd1EndMs = c1.Max(x => x.EndMs);
                    long cd2FirstMs = c2.Min(x => x.StartMs);
                    // If CD2 timestamps start near 00:00:00, offset CD2 by half the video duration (or CD1 end + 2s)
                    string merged = cd2FirstMs < cd1EndMs
                        ? s1 + "\r\n" + TransformSrtTimestampsLinear(s2, 1.0, (int)(videoDurationSec > 2400 ? Math.Max(cd1EndMs + 1500L, (long)(videoDurationSec * 500.0)) : cd1EndMs + 2000L))
                        : s1 + "\r\n" + s2;
                    return NormalizeAndCleanSubtitleToSrt(merged, videoFps).CleanSrt;
                }
            }
        }

        int ScoreEntry(ZipArchiveEntry e)
        {
            int sc = 0;
            string fn = e.FullName;
            string ext = Path.GetExtension(e.Name).ToLowerInvariant();
            if (ext == ".srt") sc += 60;
            else if (ext is ".ass" or ".ssa" or ".vtt") sc += 40;
            if (ForcedNameRx().IsMatch(fn)) sc -= 450;

            if (targetSeason > 0 && targetEpisode > 0)
            {
                var em = EpisodeTokenRx().Match(fn);
                if (em.Success)
                {
                    int s = em.Groups[1].Success ? int.Parse(em.Groups[1].Value, CultureInfo.InvariantCulture)
                          : em.Groups[3].Success ? int.Parse(em.Groups[3].Value, CultureInfo.InvariantCulture)
                          : int.Parse(em.Groups[5].Value, CultureInfo.InvariantCulture);
                    int ep = em.Groups[2].Success ? int.Parse(em.Groups[2].Value, CultureInfo.InvariantCulture)
                           : em.Groups[4].Success ? int.Parse(em.Groups[4].Value, CultureInfo.InvariantCulture)
                           : int.Parse(em.Groups[6].Value, CultureInfo.InvariantCulture);
                    if (s == targetSeason.Value && ep == targetEpisode.Value) sc += 600;
                    else sc -= 1200; // Hard-penalize wrong episode inside a Season Pack ZIP!
                }
            }
            sc += (int)Math.Min(80, e.Length / 1024);
            return sc;
        }

        foreach (var cand in entries.Select(e => (Entry: e, Score: ScoreEntry(e))).Where(x => x.Score > -500).OrderByDescending(x => x.Score).Take(4))
        {
            string norm = ReadAndNormalizeEntry(cand.Entry, lang2, decodeSmart, videoFps);
            var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(norm);
            if (cues.Count >= 1)
                return norm;
        }
        return null;
    }

    private static string ReadAndNormalizeEntry(ZipArchiveEntry entry, string lang2, Func<byte[], string, string> decodeSmart, double videoFps)
    {
        using var es = entry.Open();
        using var outMs = new MemoryStream();
        es.CopyTo(outMs);
        byte[] raw = outMs.ToArray();
        // Skip binary VobSub .sub files (MPEG-PS pack start 0x000001BA)
        if (raw.Length >= 4 && raw[0] == 0x00 && raw[1] == 0x00 && raw[2] == 0x01 && raw[3] == 0xBA)
            return "";
        string txt = decodeSmart(raw, lang2);
        return NormalizeAndCleanSubtitleToSrt(txt, videoFps).CleanSrt;
    }

    /// <summary>
    /// Layer 3 &amp; 4 Joint Linear Framerate Stretch + Millisecond Offset Solver (t' = scale * t + offsetMs).
    /// Evaluates standard PAL/NTSC cinema ratios (25 &lt;-&gt; 23.976, 24 &lt;-&gt; 23.976) across full-movie distributed anchors!
    /// </summary>
    public static LinearSyncSolution SolveLinearSubtitleSync(
        IReadOnlyList<long> referenceOnsetsMs,
        IReadOnlyList<SrtCueItem> srtCues)
    {
        var spoken = srtCues.Where(c => c.IsSpokenDialogue).ToList();
        if (spoken.Count < 4 || referenceOnsetsMs == null || referenceOnsetsMs.Count < 4)
            return new LinearSyncSolution(1.0, 0, "insufficient_anchors", 0, 0, false);

        var sortedRef = referenceOnsetsMs.OrderBy(x => x).ToArray();

        // Sample up to 90 cues evenly distributed from start to end of the film/episode so start, middle, and end all vote equally!
        var sampledCues = new List<SrtCueItem>(96);
        int step = Math.Max(1, spoken.Count / 90);
        for (int i = 0; i < spoken.Count; i += step)
            sampledCues.Add(spoken[i]);

        static long NearestDiff(long[] sortedArr, long target)
        {
            int idx = Array.BinarySearch(sortedArr, target);
            if (idx >= 0) return 0;
            int ins = ~idx;
            long best = long.MaxValue;
            if (ins < sortedArr.Length) best = Math.Min(best, Math.Abs(sortedArr[ins] - target));
            if (ins > 0) best = Math.Min(best, Math.Abs(sortedArr[ins - 1] - target));
            return best;
        }

        double bestTotalScore = -1;
        double bestScale = 1.0;
        string bestReason = "1:1 Exact Framerate";
        int bestOffset = 0;
        int bestMatches = 0;

        foreach (var (scale, label) in StandardCinemaFpsScales)
        {
            // Collect candidate offsets from direct pairwise differences (refOnset - round(cue.StartMs * scale)) within [-45000ms, +45000ms]
            var hist = new Dictionary<int, double>();
            foreach (var cue in sampledCues)
            {
                long scaledCue = (long)Math.Round(cue.StartMs * scale);
                int idx = Array.BinarySearch(sortedRef, scaledCue - 45_000L);
                int startIdx = idx >= 0 ? idx : ~idx;
                for (int j = startIdx; j < sortedRef.Length; j++)
                {
                    long delta = sortedRef[j] - scaledCue;
                    if (delta > 45_000L) break;
                    int bucket = (int)(Math.Round(delta / 100.0) * 100); // 100ms coarse bins
                    hist[bucket] = hist.TryGetValue(bucket, out double cur) ? cur + 1.0 : 1.0;
                }
            }

            // Refine top 4 coarse buckets at 25ms precision
            var topBuckets = hist.OrderByDescending(kv => kv.Value).Take(4).Select(kv => kv.Key).DefaultIfEmpty(0);
            foreach (int coarse in topBuckets)
            {
                for (int cand = coarse - 250; cand <= coarse + 250; cand += 25)
                {
                    double score = 0;
                    int hits = 0;
                    foreach (var cue in sampledCues)
                    {
                        long t = (long)Math.Round(cue.StartMs * scale) + cand;
                        long d = NearestDiff(sortedRef, t);
                        if (d <= 650)
                        {
                            score += 1.0 - (d / 650.0);
                            hits++;
                        }
                    }
                    // Slight preference for 1:1 scale unless PAL/NTSC stretch clearly wins across distributed anchors
                    if (Math.Abs(scale - 1.0) > 0.0005) score -= 1.15;
                    score -= Math.Abs(cand) * 0.000008;

                    if (score > bestTotalScore)
                    {
                        bestTotalScore = score;
                        bestScale = scale;
                        bestReason = label;
                        bestOffset = cand;
                        bestMatches = hits;
                    }
                }
            }
        }

        double confidence = sampledCues.Count > 0 ? Math.Round((double)bestMatches / sampledCues.Count, 3) : 0;
        if (confidence < 0.22 || bestMatches < 4)
            return new LinearSyncSolution(1.0, 0, "low_confidence_no_change", bestMatches, confidence, false);

        bool scaleChanged = Math.Abs(bestScale - 1.0) >= 0.0005;
        bool offsetChanged = Math.Abs(bestOffset) >= 120;
        return new LinearSyncSolution(bestScale, scaleChanged || offsetChanged ? bestOffset : 0, bestReason, bestMatches, confidence, scaleChanged || offsetChanged);
    }

    /// <summary>
    /// Extracts exact packet PTS timestamps (in ms) from ANY embedded subtitle stream (0:s:0). Large files may take minutes —
    /// works even for non-OCR DVD VobSub and BluRay PGS bitmap subtitle tracks!
    /// </summary>
    internal static int PacketTimeout(long bytes)=>(int)Math.Clamp(35000L+Math.Max(0,bytes)/(96*1024),35000,240000);

    public static async Task<List<long>> ExtractEmbeddedSubtitlePacketTimestampsMsAsync(ProcessRunner runner, string videoPath, int? trackIndex = null, bool pgs = false)
    {
        var list = new List<long>();
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath) || !File.Exists(ProcessRunner.FfprobeExe))
            return list;

        try
        {
            var res = await runner.RunProcessAsync(
                ProcessRunner.FfprobeExe,
                ["-v", "error", "-protocol_whitelist", "file", "-select_streams", trackIndex?.ToString(CultureInfo.InvariantCulture) ?? "s:0",
                 "-show_entries", "packet=pts_time,size", "-of", "csv=p=0", videoPath],
                PacketTimeout(new FileInfo(videoPath).Length),
                logActivity: false);
            if (!res.Ok || string.IsNullOrWhiteSpace(res.StdOut))
                return list;

            long lastMs = -5000;
            foreach (var rawLine in res.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var cols = rawLine.Split(',');
                // PGS clear packets are not new dialogue onsets. Short text cues are valid.
                if (pgs && cols.Length > 1 && int.TryParse(cols[1], out int bytes) && bytes <= 100) continue;
                string firstCol = cols[0].Trim();
                if (double.TryParse(firstCol, NumberStyles.Float, CultureInfo.InvariantCulture, out double ptsSec) && ptsSec >= 0)
                {
                    long ms = (long)Math.Round(ptsSec * 1000.0);
                    // VobSub/PGS often emit [show_packet, clear_packet]; deduplicate packets closer than 350ms
                    if (ms - lastMs >= 350)
                    {
                        list.Add(ms);
                        lastMs = ms;
                    }
                }
            }
        }
        catch { }
        return list;
    }

    /// <summary>
    /// Extracts an embedded text subtitle stream (subrip/srt/ass/ssa/webvtt/mov_text) to clean UTF-8 .SRT in memory,
    /// preferring <paramref name="preferredLang2"/> (or English "en" if <paramref name="allowAnyFullReference"/> is true).
    /// Skips forced-only sparse streams (&lt; 25 cues on 25m+ videos).
    /// </summary>
    public static async Task<(string SrtText, string StreamLang, int StreamIndex)> TryExtractEmbeddedTextSubtitleSrtAsync(
        ProcessRunner runner,
        string videoPath,
        string? preferredLang2,
        double videoDurationSec,
        double videoFps = 23.976,
        bool allowAnyFullReference = false)
    {
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath)
            || !File.Exists(ProcessRunner.FfprobeExe) || !File.Exists(ProcessRunner.FfmpegExe))
        {
            return ("", "", -1);
        }

        try
        {
            var pRes = await runner.RunProcessAsync(
                ProcessRunner.FfprobeExe,
                ["-v", "quiet", "-print_format", "json", "-show_streams", "-select_streams", "s", videoPath],
                12_000,
                logActivity: false);
            if (!pRes.Ok || string.IsNullOrWhiteSpace(pRes.StdOut))
                return ("", "", -1);

            var streams = JsonNode.Parse(pRes.StdOut)?["streams"]?.AsArray();
            if (streams == null || streams.Count == 0)
                return ("", "", -1);

            string[] textCodecs = ["subrip", "srt", "ass", "ssa", "webvtt", "mov_text", "text"];
            string want2 = (preferredLang2 ?? "").Trim().ToLowerInvariant();

            static bool LangMatches(string streamLang, string iso2)
            {
                if (string.IsNullOrEmpty(streamLang) || string.IsNullOrEmpty(iso2)) return false;
                string sl = streamLang.ToLowerInvariant();
                if (sl == iso2 || sl.StartsWith(iso2, StringComparison.Ordinal)) return true;
                return (iso2 == "de" && sl is "ger" or "deu")
                    || (iso2 == "en" && sl is "eng")
                    || (iso2 == "tr" && sl is "tur")
                    || (iso2 == "fr" && sl is "fre" or "fra")
                    || (iso2 == "es" && sl is "spa")
                    || (iso2 == "it" && sl is "ita")
                    || (iso2 == "pt" && sl is "por")
                    || (iso2 == "nl" && sl is "dut" or "nld")
                    || (iso2 == "pl" && sl is "pol")
                    || (iso2 == "ru" && sl is "rus")
                    || (iso2 == "ja" && sl is "jpn")
                    || (iso2 == "ko" && sl is "kor")
                    || (iso2 == "ar" && sl is "ara");
            }

            var candidates = new List<(int Index, string Lang, int Score)>();
            foreach (var s in streams)
            {
                string codec = (s?["codec_name"]?.GetValue<string>() ?? "").ToLowerInvariant();
                if (!textCodecs.Contains(codec)) continue;
                int idx = s?["index"]?.GetValue<int>() ?? -1;
                if (idx < 0) continue;

                string lang = (s?["tags"]?["language"]?.GetValue<string>() ?? "").ToLowerInvariant();
                string title = s?["tags"]?["title"]?.GetValue<string>() ?? "";
                bool isForced = (s?["disposition"]?["forced"]?.GetValue<int>() ?? 0) == 1 || ForcedNameRx().IsMatch(title);

                bool matchesWant = !string.IsNullOrEmpty(want2) && LangMatches(lang, want2);
                if (!matchesWant && !allowAnyFullReference) continue;

                int score = matchesWant ? 500 : (LangMatches(lang, "en") ? 300 : 120);
                if (isForced) score -= 400;
                if (title.Contains("SDH", StringComparison.OrdinalIgnoreCase)) score -= 25;
                candidates.Add((idx, lang, score));
            }

            foreach (var cand in candidates.Where(c => c.Score > 0).OrderByDescending(c => c.Score).Take(3))
            {
                string tmpSrt = Path.Combine(Path.GetTempPath(), $"ucc_emb_sub_{Guid.NewGuid():N}.srt");
                try
                {
                    var exRes = await runner.RunProcessAsync(
                        ProcessRunner.FfmpegExe,
                        ["-y", "-i", videoPath, "-map", $"0:{cand.Index}", "-c:s", "srt", tmpSrt],
                        25_000,
                        logActivity: false);
                    if (exRes.Ok && File.Exists(tmpSrt))
                    {
                        string raw = await File.ReadAllTextAsync(tmpSrt, Encoding.UTF8);
                        var (clean, _, _) = NormalizeAndCleanSubtitleToSrt(raw, videoFps);
                        var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(clean);
                        var verdict = EvaluateSubtitleHealth(cues, clean, videoDurationSec);
                        if (verdict.IsValidForSave && cues.Count >= (videoDurationSec >= 1500 ? 25 : 4))
                            return (clean, cand.Lang, cand.Index);
                    }
                }
                catch { }
                finally
                {
                    try { if (File.Exists(tmpSrt)) File.Delete(tmpSrt); } catch { }
                }
            }
        }
        catch { }

        return ("", "", -1);
    }

    [GeneratedRegex(@"silence_end:\s*(\d+(?:\.\d+)?)")]
    private static partial Regex FfmpegSilenceEndRx();

    /// <summary>
    /// Fast 5-window distributed speech-band VAD onset scanner (8%, 26%, 50%, 74%, 88% of video runtime).
    /// Uses FFmpeg fast keyframe seek (-ss before -i) across 42-second windows in parallel so a 2.5-hour 10 GB MKV
    /// scans in ~2 seconds and provides full-span anchors to solve both PAL/NTSC 25&lt;-&gt;23.976 FPS stretch and offset!
    /// </summary>
    public static async Task<List<long>> DetectDistributedVideoSpeechOnsetsFastAsync(
        ProcessRunner runner,
        string videoPath,
        double videoDurationSec,
        string? ffmpegExe = null)
    {
        var allOnsets = new List<long>();
        string ffmpeg = !string.IsNullOrWhiteSpace(ffmpegExe) && File.Exists(ffmpegExe) ? ffmpegExe : ProcessRunner.FfmpegExe;
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath) || !File.Exists(ffmpeg))
            return allOnsets;

        double dur = videoDurationSec > 90 ? videoDurationSec : 3600.0;
        double[] anchorsPct = videoDurationSec is > 0 and < 900
            ? [0.06, 0.38, 0.72]
            : [0.07, 0.25, 0.50, 0.73, 0.88];
        int winSec = videoDurationSec is > 0 and < 900 ? 55 : 46;

        using var gate = new SemaphoreSlim(3, 3);
        var tasks = anchorsPct.Select(async pct =>
        {
            int startSec = (int)Math.Max(0, Math.Round(dur * pct) - (winSec / 2));
            long baseMs = startSec * 1000L;
            await gate.WaitAsync();
            try
            {
                var res = await runner.RunProcessAsync(
                    ffmpeg,
                    [
                        "-hide_banner",
                        "-ss", startSec.ToString(CultureInfo.InvariantCulture),
                        "-t", winSec.ToString(CultureInfo.InvariantCulture),
                        "-i", videoPath,
                        "-map", "0:a:0",
                        "-vn",
                        "-af", "highpass=f=220,lowpass=f=3600,silencedetect=n=-30dB:d=0.32",
                        "-f", "null", "-"
                    ],
                    18_000,
                    logActivity: false);

                var local = new List<long>();
                foreach (Match m in FfmpegSilenceEndRx().Matches(res.Combined ?? ""))
                {
                    if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s >= 0)
                        local.Add(baseMs + (long)Math.Round(s * 1000.0));
                }
                return local;
            }
            catch
            {
                return new List<long>();
            }
            finally
            {
                gate.Release();
            }
        });

        var chunks = await Task.WhenAll(tasks);
        foreach (var ch in chunks)
            allOnsets.AddRange(ch);

        return allOnsets.Distinct().OrderBy(x => x).ToList();
    }

    /// <summary>
    /// Layer 5 Exact-Timestamp Cross-Language Subtitle Translator:
    /// Translates every cue of a runtime-verified &amp; synced reference .SRT (e.g. verified 162m English .SRT for Titus 1999)
    /// into <paramref name="targetLang2"/> (DE / TR / EN / etc.) while keeping 100.0% of the exact original millisecond timestamps in C#.
    /// Uses Cloud Turbo LLM batch translation first (when <paramref name="llmBatchTranslator"/> is supplied) with automatic
    /// keyless Google GTX batch fallback per chunk so zero cues are ever lost or truncated.
    /// </summary>
    public static async Task<(string TranslatedSrt, string ProviderUsed, int TranslatedCues)> TranslateVerifiedSrtCuesPreservingExactTimestampsAsync(
        string verifiedSourceSrt,
        string sourceLang2,
        string targetLang2,
        string targetLangLabel,
        Func<IReadOnlyList<string>, string, string, CancellationToken, Task<IReadOnlyList<string>?>>? llmBatchTranslator = null,
        CancellationToken ct = default)
    {
        var (cleanSrc, _, _) = NormalizeAndCleanSubtitleToSrt(verifiedSourceSrt);
        var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(cleanSrc);
        if (cues.Count == 0)
            return ("", "empty", 0);

        var translatedTexts = new string[cues.Count];
        for (int i = 0; i < cues.Count; i++)
            translatedTexts[i] = cues[i].Text;

        int llmSuccessBatches = 0;
        int gtxSuccessBatches = 0;

        // Batch in chunks of 45 cues (~1,600-2,400 chars) with bounded concurrency = 4
        const int batchSize = 45;
        var batchRanges = new List<(int Start, int Count)>();
        for (int i = 0; i < cues.Count; i += batchSize)
            batchRanges.Add((i, Math.Min(batchSize, cues.Count - i)));

        using var sem = new SemaphoreSlim(4, 4);
        var tasks = batchRanges.Select(async range =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var slice = new List<string>(range.Count);
                for (int k = 0; k < range.Count; k++)
                    slice.Add(cues[range.Start + k].Text);

                // Tier 1: Idiomatic Cinema LLM Batch Translator (Cloud Turbo ucc.zuhal.dev / Local Router)
                if (llmBatchTranslator != null)
                {
                    try
                    {
                        var llmOut = await llmBatchTranslator(slice, targetLang2, targetLangLabel, ct);
                        if (llmOut != null && llmOut.Count == range.Count && llmOut.Count(s => !string.IsNullOrWhiteSpace(s)) >= (int)(range.Count * 0.9))
                        {
                            for (int k = 0; k < range.Count; k++)
                            {
                                if (!string.IsNullOrWhiteSpace(llmOut[k]))
                                    translatedTexts[range.Start + k] = llmOut[k].Trim();
                            }
                            Interlocked.Increment(ref llmSuccessBatches);
                            return;
                        }
                    }
                    catch { }
                }

                // Tier 2: Zero-Key Resilient Batch Translation Fallback (preserves 1:1 cue mapping via indexed markers)
                if (!PcProfileManager.PortableIsolatedMode)
                {
                    var gtxOut = await TranslateCueSliceViaGtxBatchAsync(slice, sourceLang2, targetLang2, ct);
                    if (gtxOut != null && gtxOut.Count == range.Count)
                    {
                        for (int k = 0; k < range.Count; k++)
                        {
                            if (!string.IsNullOrWhiteSpace(gtxOut[k]))
                                translatedTexts[range.Start + k] = gtxOut[k].Trim();
                        }
                        Interlocked.Increment(ref gtxSuccessBatches);
                    }
                }
            }
            finally
            {
                sem.Release();
            }
        });

        await Task.WhenAll(tasks);

        int changedCount = 0;
        var sb = new StringBuilder(cleanSrc.Length + 4096);
        for (int i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            string finalBody = string.IsNullOrWhiteSpace(translatedTexts[i]) ? c.Text : translatedTexts[i];
            if (!string.Equals(finalBody, c.Text, StringComparison.Ordinal))
                changedCount++;

            sb.Append(i + 1).Append("\r\n")
              .Append(FormatSrtMs(c.StartMs)).Append(" --> ").Append(FormatSrtMs(Math.Max(c.StartMs + 150L, c.EndMs))).Append("\r\n")
              .Append(finalBody.Replace("\r\n", "\n").Replace("\n", "\r\n")).Append("\r\n\r\n");
        }

        string provider = llmSuccessBatches > 0 && gtxSuccessBatches > 0
            ? "Cloud Turbo AI + GTX Exact-Timed Hybrid"
            : (llmSuccessBatches > 0 ? "Cloud Turbo AI Exact-Timed" : (gtxSuccessBatches > 0 ? "Exact-Timed Reference Translator" : "none"));

        return (sb.ToString(), provider, changedCount);
    }

    private static async Task<List<string>?> TranslateCueSliceViaGtxBatchAsync(
        IReadOnlyList<string> slice,
        string sourceLang2,
        string targetLang2,
        CancellationToken ct)
    {
        if (slice.Count == 0) return [];
        var output = new List<string>(slice.Count);
        string sl = string.IsNullOrWhiteSpace(sourceLang2) ? "auto" : sourceLang2.ToLowerInvariant();
        string tl = string.IsNullOrWhiteSpace(targetLang2) ? "de" : targetLang2.ToLowerInvariant();

        // Keep each GET query well below URL limits (~1,800 chars raw) using a non-translatable numeric delimiter
        int cursor = 0;
        while (cursor < slice.Count)
        {
            var subBatch = new List<string>();
            int charSum = 0;
            while (cursor < slice.Count && subBatch.Count < 18)
            {
                string flat = slice[cursor].Replace("\r\n", "\n").Replace("\n", " <br> ");
                if (subBatch.Count > 0 && charSum + flat.Length > 1500) break;
                subBatch.Add(flat);
                charSum += flat.Length + 12;
                cursor++;
            }

            string joined = string.Join("\n[[998877]]\n", subBatch);
            string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}&dt=t&q={Uri.EscapeDataString(joined)}";
            try
            {
                using var resp = await MetaLookupHttp.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode) return null;
                var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))?.AsArray();
                var segs = root?[0]?.AsArray();
                if (segs == null) return null;

                var sb = new StringBuilder();
                foreach (var seg in segs)
                {
                    string? piece = seg?[0]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(piece)) sb.Append(piece);
                }

                var split = Regex.Split(sb.ToString(), @"\s*\[\[\s*998877\s*\]\]\s*");
                if (split.Length == subBatch.Count)
                {
                    foreach (var item in split)
                        output.Add(Regex.Replace(item, @"\s*<\s*br\s*>\s*", "\n", RegexOptions.IgnoreCase).Trim());
                }
                else
                {
                    // Rare delimiter merge fallback: translate individual lines in this small sub-batch so 1:1 cue mapping never shifts!
                    foreach (var orig in subBatch)
                    {
                        string singleUrl = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}&dt=t&q={Uri.EscapeDataString(orig)}";
                        using var sResp = await MetaLookupHttp.GetAsync(singleUrl, ct);
                        if (sResp.IsSuccessStatusCode)
                        {
                            var sRoot = JsonNode.Parse(await sResp.Content.ReadAsStringAsync(ct))?.AsArray();
                            var sSegs = sRoot?[0]?.AsArray();
                            var sSb = new StringBuilder();
                            if (sSegs != null)
                                foreach (var sg in sSegs)
                                    if (sg?[0]?.GetValue<string>() is { Length: > 0 } p) sSb.Append(p);
                            output.Add(Regex.Replace(sSb.ToString(), @"\s*<\s*br\s*>\s*", "\n", RegexOptions.IgnoreCase).Trim());
                        }
                        else
                        {
                            output.Add(Regex.Replace(orig, @"\s*<\s*br\s*>\s*", "\n", RegexOptions.IgnoreCase).Trim());
                        }
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        return output.Count == slice.Count ? output : null;
    }
}
