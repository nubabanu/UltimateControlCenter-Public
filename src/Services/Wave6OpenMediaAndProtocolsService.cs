using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace UltimateControlCenter.Services;

#region Wave 6 Configurable Open Media, Quality Picker & Indexer Sync Models

public sealed class Wave6OpenMediaConfig
{
    // 1. Internet Archive (Games, Public-Domain Films & Lossless Live/Classical FLAC Music)
    public bool InternetArchiveEnabled { get; set; } = true;
    public string ArchiveBaseUrl { get; set; } = "https://archive.org";

    // 2. itch.io Free DRM-Free Indie Games + Thunderstore Co-Op Modpacks + ModDB Total Conversions
    public bool ItchIoEnabled { get; set; } = true;
    public string ItchIoApiKey { get; set; } = ""; // Optional: friends/users can plug in their own itch.io API key for owned DRM-free builds
    public bool ThunderstoreEnabled { get; set; } = true;
    public string DefaultThunderstoreCommunity { get; set; } = "lethal-company";
    public bool ModDbEnabled { get; set; } = true;

    // 3. Free Lossless/HD Music & Global Live Radio (40,000+ Radio Browser Mirrors + Jamendo / Archive Lossless)
    public bool RadioBrowserEnabled { get; set; } = true;
    public List<string> RadioBrowserMirrors { get; set; } = new()
    {
        "https://de1.api.radio-browser.info",
        "https://fi1.api.radio-browser.info",
        "https://nl1.api.radio-browser.info",
        "https://at1.api.radio-browser.info"
    };
    public bool JamendoEnabled { get; set; } = true;
    public string JamendoClientId { get; set; } = ""; // Optional: auto-falls back to Archive.org Lossless FLAC/MP3 catalog when empty

    // 4. Default Preferred Quality Tiers Across All Domains (Always Overridable Per-Download!)
    public string DefaultVideoQuality { get; set; } = "1080p_balanced"; // master_4k_remux | 1080p_balanced | 720p_compact | smallest_sd
    public string DefaultAudioQuality { get; set; } = "flac"; // wav | flac | mp3_320 | m4a_256 | mp3_192 | opus_160 | mp3_128 | opus_96
    public string DefaultRadioQuality { get; set; } = "hd_192_plus"; // flac_lossless | hd_320 | hd_192_plus | compact_low_data | any
    public string DefaultGameEdition { get; set; } = "full"; // full | compact

    // 5. Prowlarr & Jackett 1-Click Bulk Torznab Sync
    public string ProwlarrUrl { get; set; } = "http://127.0.0.1:9696";
    public string ProwlarrApiKey { get; set; } = "";
    public string JackettUrl { get; set; } = "http://127.0.0.1:9117";
    public string JackettApiKey { get; set; } = "";
}

public sealed class Wave6QualityOption
{
    public string TierId { get; set; } = "";
    public string Label { get; set; } = "";
    public string Format { get; set; } = "";
    public string ResolutionOrBitrate { get; set; } = "";
    public string FileName { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public long SizeBytes { get; set; }
    public string SizeLabel { get; set; } = "";
    public bool IsTorrent { get; set; }
    public bool IsLossless { get; set; }
    public bool Recommended { get; set; }
}

#endregion

/// <summary>
/// Wave 6 (v10.26.0) — Configurable Legitimate Open Media Providers, Per-Download Quality Selector &amp; 1-Click Prowlarr/Jackett Bulk Sync.
/// Every provider is individually toggleable, supports user/friend personal API keys, and enforces multi-mirror + offline fallbacks.
/// </summary>
public sealed class Wave6OpenMediaAndProtocolsService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient Http = CreateResilientClient();

    private static HttpClient CreateResilientClient()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 16);
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(18) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        return client;
    }

    public static readonly (string Slug, string Label)[] ThunderstoreCommunities =
    {
        ("lethal-company", "Lethal Company"),
        ("repo", "R.E.P.O."),
        ("riskofrain2", "Risk of Rain 2"),
        ("valheim", "Valheim"),
        ("content-warning", "Content Warning"),
        ("hollow-knight", "Hollow Knight"),
        ("subnautica", "Subnautica"),
        ("ultrakill", "ULTRAKILL"),
        ("gtfo", "GTFO"),
        ("balatro", "Balatro"),
        ("cities-skylines-ii", "Cities: Skylines II"),
        ("cult-of-the-lamb", "Cult of the Lamb")
    };

    private readonly ProcessRunner _runner;
    private readonly DownloadsTrackerService _downloads;
    private readonly CollectionsAndMusicDlService _musicDl;
    private readonly UserCustomizationAndRulesService _userCustom;
    private readonly string _cfgPath;
    private readonly string _cacheDir;
    private readonly Lock _lock = new();
    private Wave6OpenMediaConfig _cfg;

    public Wave6OpenMediaAndProtocolsService(
        ProcessRunner runner,
        DownloadsTrackerService downloads,
        CollectionsAndMusicDlService musicDl,
        UserCustomizationAndRulesService userCustom)
    {
        _runner = runner;
        _downloads = downloads;
        _musicDl = musicDl;
        _userCustom = userCustom;
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(ccDir);
        _cfgPath = Path.Combine(ccDir, "wave6-open-media.json");
        _cacheDir = Path.Combine(ccDir, "wave6-cache");
        Directory.CreateDirectory(_cacheDir);
        _cfg = LoadConfig();
    }

    private Wave6OpenMediaConfig LoadConfig()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_cfgPath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var loaded = JsonSerializer.Deserialize<Wave6OpenMediaConfig>(raw, JsonOpts);
                if (loaded != null)
                {
                    if (loaded.RadioBrowserMirrors == null || loaded.RadioBrowserMirrors.Count == 0)
                        loaded.RadioBrowserMirrors = new Wave6OpenMediaConfig().RadioBrowserMirrors;
                    return loaded;
                }
            }
        }
        catch { }
        return new Wave6OpenMediaConfig();
    }

    private void SaveConfigLocked()
    {
        try { AtomicJsonStore.WriteJson(_cfgPath, _cfg, JsonOpts); } catch { }
    }

    private static string MaskSecret(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return "";
        string t = v.Trim();
        return t.Length <= 6 ? "••••••" : $"{t[..3]}••••{t[^3..]}";
    }

    public object GetStatus()
    {
        Wave6OpenMediaConfig snap;
        lock (_lock)
        {
            snap = JsonSerializer.Deserialize<Wave6OpenMediaConfig>(JsonSerializer.Serialize(_cfg, JsonOpts), JsonOpts) ?? new Wave6OpenMediaConfig();
        }

        return new
        {
            ok = true,
            config = new
            {
                internetArchiveEnabled = snap.InternetArchiveEnabled,
                archiveBaseUrl = snap.ArchiveBaseUrl,
                itchIoEnabled = snap.ItchIoEnabled,
                hasItchIoApiKey = !string.IsNullOrWhiteSpace(snap.ItchIoApiKey),
                itchIoApiKeyMask = MaskSecret(snap.ItchIoApiKey),
                thunderstoreEnabled = snap.ThunderstoreEnabled,
                defaultThunderstoreCommunity = snap.DefaultThunderstoreCommunity,
                modDbEnabled = snap.ModDbEnabled,
                radioBrowserEnabled = snap.RadioBrowserEnabled,
                radioBrowserMirrors = snap.RadioBrowserMirrors,
                jamendoEnabled = snap.JamendoEnabled,
                hasJamendoClientId = !string.IsNullOrWhiteSpace(snap.JamendoClientId),
                jamendoClientIdMask = MaskSecret(snap.JamendoClientId),
                defaultVideoQuality = snap.DefaultVideoQuality,
                defaultAudioQuality = snap.DefaultAudioQuality,
                defaultRadioQuality = snap.DefaultRadioQuality,
                defaultGameEdition = snap.DefaultGameEdition,
                prowlarrUrl = snap.ProwlarrUrl,
                hasProwlarrApiKey = !string.IsNullOrWhiteSpace(snap.ProwlarrApiKey),
                prowlarrApiKeyMask = MaskSecret(snap.ProwlarrApiKey),
                jackettUrl = snap.JackettUrl,
                hasJackettApiKey = !string.IsNullOrWhiteSpace(snap.JackettApiKey),
                jackettApiKeyMask = MaskSecret(snap.JackettApiKey)
            },
            communities = ThunderstoreCommunities.Select(c => new { slug = c.Slug, label = c.Label }).ToArray()
        };
    }

    public object UpdateConfig(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return new { ok = false, message = "Expected JSON configuration object." };

        lock (_lock)
        {
            if (body.TryGetProperty("internetArchiveEnabled", out var ia) && ia.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.InternetArchiveEnabled = ia.GetBoolean();
            if (body.TryGetProperty("archiveBaseUrl", out var ab) && ab.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(ab.GetString()))
                _cfg.ArchiveBaseUrl = ab.GetString()!.Trim().TrimEnd('/');
            if (body.TryGetProperty("itchIoEnabled", out var it) && it.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.ItchIoEnabled = it.GetBoolean();
            if (body.TryGetProperty("itchIoApiKey", out var ik) && ik.ValueKind == JsonValueKind.String)
            {
                string val = ik.GetString()!.Trim();
                if (!val.Contains('•')) _cfg.ItchIoApiKey = val;
            }
            if (body.TryGetProperty("thunderstoreEnabled", out var ts) && ts.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.ThunderstoreEnabled = ts.GetBoolean();
            if (body.TryGetProperty("defaultThunderstoreCommunity", out var tc) && tc.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(tc.GetString()))
                _cfg.DefaultThunderstoreCommunity = tc.GetString()!.Trim();
            if (body.TryGetProperty("modDbEnabled", out var md) && md.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.ModDbEnabled = md.GetBoolean();
            if (body.TryGetProperty("radioBrowserEnabled", out var rb) && rb.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.RadioBrowserEnabled = rb.GetBoolean();
            if (body.TryGetProperty("radioBrowserMirrors", out var rm) && rm.ValueKind == JsonValueKind.Array)
            {
                var list = rm.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString()))
                    .Select(x => x.GetString()!.Trim().TrimEnd('/'))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (list.Count > 0) _cfg.RadioBrowserMirrors = list;
            }
            if (body.TryGetProperty("jamendoEnabled", out var jm) && jm.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.JamendoEnabled = jm.GetBoolean();
            if (body.TryGetProperty("jamendoClientId", out var jk) && jk.ValueKind == JsonValueKind.String)
            {
                string val = jk.GetString()!.Trim();
                if (!val.Contains('•')) _cfg.JamendoClientId = val;
            }
            if (body.TryGetProperty("defaultVideoQuality", out var dv) && dv.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(dv.GetString()))
                _cfg.DefaultVideoQuality = dv.GetString()!.Trim();
            if (body.TryGetProperty("defaultAudioQuality", out var da) && da.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(da.GetString()))
                _cfg.DefaultAudioQuality = da.GetString()!.Trim();
            if (body.TryGetProperty("defaultRadioQuality", out var dr) && dr.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(dr.GetString()))
                _cfg.DefaultRadioQuality = dr.GetString()!.Trim();
            if (body.TryGetProperty("defaultGameEdition", out var dg) && dg.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(dg.GetString()))
                _cfg.DefaultGameEdition = dg.GetString()!.Trim();
            if (body.TryGetProperty("prowlarrUrl", out var pu) && pu.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(pu.GetString()))
                _cfg.ProwlarrUrl = pu.GetString()!.Trim().TrimEnd('/');
            if (body.TryGetProperty("prowlarrApiKey", out var pk) && pk.ValueKind == JsonValueKind.String)
            {
                string val = pk.GetString()!.Trim();
                if (!val.Contains('•')) _cfg.ProwlarrApiKey = val;
            }
            if (body.TryGetProperty("jackettUrl", out var ju) && ju.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(ju.GetString()))
                _cfg.JackettUrl = ju.GetString()!.Trim().TrimEnd('/');
            if (body.TryGetProperty("jackettApiKey", out var jkey) && jkey.ValueKind == JsonValueKind.String)
            {
                string val = jkey.GetString()!.Trim();
                if (!val.Contains('•')) _cfg.JackettApiKey = val;
            }

            SaveConfigLocked();
        }

        return GetStatus();
    }

    public object ResetToDefaults()
    {
        lock (_lock)
        {
            _cfg = new Wave6OpenMediaConfig();
            SaveConfigLocked();
        }
        return GetStatus();
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "Size N/A";
        double gb = bytes / (1024.0 * 1024.0 * 1024.0);
        if (gb >= 1.0) return $"{gb:0.00} GB";
        double mb = bytes / (1024.0 * 1024.0);
        if (mb >= 1.0) return $"{mb:0.0} MB";
        return $"{Math.Max(1, bytes / 1024)} KB";
    }

    // =========================================================================
    // 1. INTERNET ARCHIVE (PUBLIC-DOMAIN FILMS, FREEWARE/CLASSIC GAMES & FLAC MUSIC)
    // =========================================================================
    public async Task<object> SearchInternetArchiveAsync(string? query, string domain = "film", int limit = 36, CancellationToken ct = default, int page = 1, string sortBy = "downloads", string orderBy = "desc")
    {
        bool enabled;
        string baseUrl;
        lock (_lock)
        {
            enabled = _cfg.InternetArchiveEnabled;
            baseUrl = _cfg.ArchiveBaseUrl;
        }
        if (!enabled)
            return new { ok = false, disabled = true, message = "Internet Archive provider is toggled OFF in Open Media Studio.", items = Array.Empty<object>(), hasMore = false };

        string normDomain = (domain ?? "film").Trim().ToLowerInvariant();
        limit = Math.Clamp(limit, 4, 80);
        page = Math.Max(1, page);
        string cleanQ = (query ?? "").Trim();
        string rawSort = (sortBy ?? "downloads").Trim().ToLowerInvariant();
        if (rawSort == "year_asc") { rawSort = "year"; orderBy = "asc"; }
        string ord = string.Equals(orderBy, "asc", StringComparison.OrdinalIgnoreCase) ? "asc" : "desc";
        string iaSortField = rawSort switch
        {
            "year" => "year",
            "title" => "titleSorter",
            "rating" => "avg_rating",
            "added" or "date_added" => "publicdate",
            _ => "downloads"
        };

        string mediaClause = normDomain switch
        {
            "game" or "games" => "mediatype:software AND (collection:classicpcgames OR collection:softwarelibrary_msdos_games OR collection:open_source_software OR subject:game)",
            "music" or "audio" => "mediatype:audio AND (format:Flac OR format:\"24bit Flac\" OR format:\"VBR MP3\")",
            _ => "mediatype:movies AND (collection:feature_films OR collection:SciFi_Horror OR collection:Film_Noir OR collection:silent_films OR collection:classic_tv)"
        };
        if (iaSortField == "year")
            mediaClause = $"({mediaClause}) AND year:[1880 TO 2030]";

        string fullQuery = string.IsNullOrEmpty(cleanQ)
            ? mediaClause
            : $"({mediaClause}) AND (title:({cleanQ}) OR creator:({cleanQ}) OR description:({cleanQ}))";

        string cacheFile = Path.Combine(_cacheDir, $"ia2_{normDomain}_{SanitizeCacheKey(cleanQ)}_{iaSortField}_{ord}_p{page}.json");

        try
        {
            string apiUrl = $"{baseUrl}/advancedsearch.php?q={Uri.EscapeDataString(fullQuery)}" +
                            "&fl[]=identifier&fl[]=title&fl[]=creator&fl[]=year&fl[]=description&fl[]=downloads&fl[]=item_size&fl[]=format" +
                            $"&sort[]={iaSortField}+{ord}&rows={limit}&page={page}&output=json";

            string raw = await Http.GetStringAsync(apiUrl, ct);
            var respNode = JsonNode.Parse(raw)?["response"];
            int numFound = respNode?["numFound"]?.GetValue<int>() ?? 0;
            var docs = respNode?["docs"]?.AsArray();
            if (docs != null && docs.Count > 0)
            {
                var items = new List<object>(docs.Count);
                foreach (var d in docs)
                {
                    string id = d?["identifier"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    string title = d?["title"]?.ToString() ?? id;
                    string creator = ExtractFirstString(d?["creator"]);
                    string year = ExtractFirstString(d?["year"]);
                    string desc = StripHtml(ExtractFirstString(d?["description"]), 240);
                    long itemSize = ParseLongSafe(d?["item_size"]);
                    int downloads = (int)Math.Min(int.MaxValue, ParseLongSafe(d?["downloads"]));
                    var formats = ExtractStringList(d?["format"]);
                    bool hasFlac = formats.Any(f => f.Contains("Flac", StringComparison.OrdinalIgnoreCase));
                    bool hasHdVideo = formats.Any(f => f.Contains("Matroska", StringComparison.OrdinalIgnoreCase) || f.Contains("MPEG4", StringComparison.OrdinalIgnoreCase) || f.Contains("h.264", StringComparison.OrdinalIgnoreCase));

                    items.Add(new
                    {
                        identifier = id,
                        domain = normDomain,
                        title,
                        creator,
                        year,
                        description = desc,
                        downloads,
                        totalSizeBytes = itemSize,
                        totalSizeLabel = FormatBytes(itemSize),
                        coverUrl = $"{baseUrl}/services/img/{Uri.EscapeDataString(id)}",
                        detailsUrl = $"{baseUrl}/details/{Uri.EscapeDataString(id)}",
                        hasLosslessFlac = hasFlac,
                        hasHdVideo,
                        availableFormats = formats.Take(6).ToArray()
                    });
                }

                try { AtomicJsonStore.WriteJson(cacheFile, items, JsonOpts); } catch { }
                bool hasMore = (page * limit) < numFound && items.Count >= Math.Min(limit, 8);
                return new { ok = true, sourceUsed = "internet_archive_live", domain = normDomain, page, totalCount = numFound, hasMore, count = items.Count, items };
            }
        }
        catch { }

        // Automatic Fallback 1: Local Disk Cache
        if (File.Exists(cacheFile))
        {
            try
            {
                string? cached = AtomicJsonStore.ReadTextOrRecoverPrev(cacheFile);
                if (!string.IsNullOrWhiteSpace(cached))
                {
                    var node = JsonSerializer.Deserialize<JsonElement>(cached);
                    return new { ok = true, sourceUsed = "disk_cache_fallback", domain = normDomain, items = node };
                }
            }
            catch { }
        }

        // Automatic Fallback 2: Built-In Verified Public-Domain Seed Catalog
        var fallback = GetBuiltInArchiveFallback(normDomain, cleanQ, baseUrl);
        return new { ok = true, sourceUsed = "offline_curated_fallback", domain = normDomain, count = fallback.Count, items = fallback };
    }

    /// <summary>
    /// Inspects every real file inside an Internet Archive item and builds clean, user-selectable Quality Tiers
    /// (e.g. Original Master/MKV vs 1080p/720p H.264 MP4 vs Compact SD vs .torrent; or 24-bit/16-bit FLAC vs MP3 320/VBR vs Ogg vs 128k MP3).
    /// </summary>
    public async Task<object> InspectArchiveQualitiesAsync(string identifier, string domain = "film", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            return new { ok = false, message = "Missing archive identifier." };

        string baseUrl;
        string prefVideo, prefAudio, prefGame;
        lock (_lock)
        {
            baseUrl = _cfg.ArchiveBaseUrl;
            prefVideo = _cfg.DefaultVideoQuality;
            prefAudio = _cfg.DefaultAudioQuality;
            prefGame = _cfg.DefaultGameEdition;
        }

        string normDomain = (domain ?? "film").Trim().ToLowerInvariant();
        string cleanId = identifier.Trim();

        try
        {
            string raw = await Http.GetStringAsync($"{baseUrl}/metadata/{Uri.EscapeDataString(cleanId)}", ct);
            var root = JsonNode.Parse(raw);
            var files = root?["files"]?.AsArray();
            string itemTitle = root?["metadata"]?["title"]?.ToString() ?? cleanId;
            string creator = ExtractFirstString(root?["metadata"]?["creator"]);

            var options = ClassifyArchiveFilesIntoQualityTiers(cleanId, normDomain, baseUrl, files, prefVideo, prefAudio, prefGame);
            return new
            {
                ok = true,
                identifier = cleanId,
                title = itemTitle,
                creator,
                domain = normDomain,
                qualityCount = options.Count,
                qualities = options
            };
        }
        catch (Exception ex)
        {
            // Fallback deterministic direct download links if metadata endpoint is temporarily slow
            var fb = new List<Wave6QualityOption>
            {
                new()
                {
                    TierId = "torrent_swarm",
                    Label = "Official Archive .torrent Swarm (All Original Files)",
                    Format = "BitTorrent",
                    ResolutionOrBitrate = "Original Master",
                    FileName = $"{cleanId}_archive.torrent",
                    DownloadUrl = $"{baseUrl}/download/{Uri.EscapeDataString(cleanId)}/{Uri.EscapeDataString(cleanId)}_archive.torrent",
                    SizeLabel = "Swarm Metadata",
                    IsTorrent = true,
                    Recommended = true
                }
            };
            return new
            {
                ok = true,
                sourceUsed = "torrent_fallback",
                identifier = cleanId,
                title = cleanId,
                domain = normDomain,
                note = ex.Message,
                qualityCount = fb.Count,
                qualities = fb
            };
        }
    }

    internal static List<Wave6QualityOption> ClassifyArchiveFilesIntoQualityTiers(
        string identifier,
        string normDomain,
        string baseUrl,
        JsonArray? files,
        string prefVideo,
        string prefAudio,
        string prefGame)
    {
        var list = new List<Wave6QualityOption>();
        if (files == null) return list;

        foreach (var f in files)
        {
            string name = f?["name"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(name)) continue;
            string lower = name.ToLowerInvariant();
            if (lower.EndsWith(".xml") || lower.EndsWith(".sqlite") || lower.EndsWith(".jpg") || lower.EndsWith(".png")
                || lower.EndsWith(".gif") || lower.EndsWith("__ia_thumb.jpg") || lower.EndsWith(".txt") || lower.EndsWith(".nfo")
                || lower.EndsWith(".afpk") || lower.EndsWith(".pk") || lower.Contains("_thumbs/"))
                continue;

            string fmt = f?["format"]?.GetValue<string>() ?? "";
            long size = ParseLongSafe(f?["size"]);
            int height = (int)ParseLongSafe(f?["height"]);
            int width = (int)ParseLongSafe(f?["width"]);
            string dlUrl = $"{baseUrl}/download/{Uri.EscapeDataString(identifier)}/{ string.Join("/", name.Split('/').Select(Uri.EscapeDataString)) }";

            if (lower.EndsWith(".torrent"))
            {
                list.Add(new Wave6QualityOption
                {
                    TierId = "torrent_swarm",
                    Label = "Archive BitTorrent Swarm (.torrent)",
                    Format = "TORRENT",
                    ResolutionOrBitrate = "Full Package",
                    FileName = Path.GetFileName(name),
                    DownloadUrl = dlUrl,
                    SizeBytes = size,
                    SizeLabel = FormatBytes(size),
                    IsTorrent = true
                });
                continue;
            }

            if (normDomain is "music" or "audio")
            {
                bool isFlac = lower.EndsWith(".flac") || fmt.Contains("Flac", StringComparison.OrdinalIgnoreCase);
                bool isWav = lower.EndsWith(".wav") || fmt.Contains("WAVE", StringComparison.OrdinalIgnoreCase);
                bool isMp3 = lower.EndsWith(".mp3") || fmt.Contains("MP3", StringComparison.OrdinalIgnoreCase);
                bool isOgg = lower.EndsWith(".ogg") || fmt.Contains("Ogg", StringComparison.OrdinalIgnoreCase);
                bool isZip = lower.EndsWith(".zip");
                if (!isFlac && !isWav && !isMp3 && !isOgg && !isZip) continue;

                string tierId = isWav ? "wav"
                    : isFlac ? "flac"
                    : (fmt.Contains("VBR", StringComparison.OrdinalIgnoreCase) || fmt.Contains("320", StringComparison.OrdinalIgnoreCase) ? "mp3_320"
                    : isOgg ? "opus_160"
                    : isMp3 ? "mp3_128" : "album_zip");

                string resBit = isWav ? "Uncompressed PCM Lossless"
                    : isFlac ? (fmt.Contains("24bit", StringComparison.OrdinalIgnoreCase) ? "24-bit Studio FLAC" : "16-bit Lossless FLAC")
                    : tierId == "mp3_320" ? "High VBR / 320 kbps MP3"
                    : isOgg ? "Ogg Vorbis"
                    : isMp3 ? "Compact 128 kbps MP3"
                    : "Complete Archive ZIP";

                list.Add(new Wave6QualityOption
                {
                    TierId = tierId,
                    Label = $"{resBit} — {Path.GetFileName(name)}",
                    Format = isFlac ? "FLAC" : isWav ? "WAV" : isOgg ? "OGG" : isMp3 ? "MP3" : "ZIP",
                    ResolutionOrBitrate = resBit,
                    FileName = Path.GetFileName(name),
                    DownloadUrl = dlUrl,
                    SizeBytes = size,
                    SizeLabel = FormatBytes(size),
                    IsLossless = isFlac || isWav
                });
            }
            else if (normDomain is "game" or "games")
            {
                if (!(lower.EndsWith(".zip") || lower.EndsWith(".7z") || lower.EndsWith(".iso") || lower.EndsWith(".exe") || lower.EndsWith(".rar") || lower.EndsWith(".cue") || lower.EndsWith(".bin")))
                    continue;
                bool isIsoOrFull = lower.EndsWith(".iso") || lower.EndsWith(".bin") || size >= 400L * 1024 * 1024;
                string tierId = isIsoOrFull ? "full" : "compact";
                string editionLbl = isIsoOrFull ? "Full Disc / Complete Archive" : "Compact / Portable Package";
                list.Add(new Wave6QualityOption
                {
                    TierId = tierId,
                    Label = $"{editionLbl} ({Path.GetExtension(name).TrimStart('.').ToUpperInvariant()}) — {Path.GetFileName(name)}",
                    Format = Path.GetExtension(name).TrimStart('.').ToUpperInvariant(),
                    ResolutionOrBitrate = editionLbl,
                    FileName = Path.GetFileName(name),
                    DownloadUrl = dlUrl,
                    SizeBytes = size,
                    SizeLabel = FormatBytes(size),
                    IsLossless = isIsoOrFull
                });
            }
            else
            {
                // Film / Video
                if (!(lower.EndsWith(".mkv") || lower.EndsWith(".mp4") || lower.EndsWith(".avi") || lower.EndsWith(".ogv") || lower.EndsWith(".webm") || lower.EndsWith(".mov")))
                    continue;

                string tierId;
                string resLabel;
                if (height >= 1440 || lower.EndsWith(".mkv") || size >= 2200L * 1024 * 1024)
                {
                    tierId = "master_4k_remux";
                    resLabel = height > 0 ? $"{width}x{height} Master / Remux" : "Original Master / Remux";
                }
                else if (height >= 900 || size >= 900L * 1024 * 1024 || fmt.Contains("HD", StringComparison.OrdinalIgnoreCase))
                {
                    tierId = "1080p_balanced";
                    resLabel = height > 0 ? $"{width}x{height} Full HD" : "1080p / High Bitrate MP4";
                }
                else if (height >= 540 || size >= 350L * 1024 * 1024 || fmt.Contains("h.264", StringComparison.OrdinalIgnoreCase))
                {
                    tierId = "720p_compact";
                    resLabel = height > 0 ? $"{width}x{height} Balanced H.264" : "720p / Standard H.264 MP4";
                }
                else
                {
                    tierId = "smallest_sd";
                    resLabel = height > 0 ? $"{width}x{height} Compact SD" : "Compact / Fast-Download SD";
                }

                list.Add(new Wave6QualityOption
                {
                    TierId = tierId,
                    Label = $"{resLabel} ({Path.GetExtension(name).TrimStart('.').ToUpperInvariant()} • {FormatBytes(size)})",
                    Format = Path.GetExtension(name).TrimStart('.').ToUpperInvariant(),
                    ResolutionOrBitrate = resLabel,
                    FileName = Path.GetFileName(name),
                    DownloadUrl = dlUrl,
                    SizeBytes = size,
                    SizeLabel = FormatBytes(size),
                    IsLossless = lower.EndsWith(".mkv")
                });
            }
        }

        // Order largest/highest-fidelity first, keeping torrent at the bottom as an explicit swarm option
        var ordered = list
            .OrderBy(x => x.IsTorrent ? 1 : 0)
            .ThenByDescending(x => x.IsLossless ? 1 : 0)
            .ThenByDescending(x => x.SizeBytes)
            .Take(40)
            .ToList();

        string wanted = normDomain is "music" or "audio" ? prefAudio
            : normDomain is "game" or "games" ? prefGame
            : prefVideo;

        var rec = ordered.FirstOrDefault(x => !x.IsTorrent && string.Equals(x.TierId, wanted, StringComparison.OrdinalIgnoreCase))
                  ?? ordered.FirstOrDefault(x => !x.IsTorrent)
                  ?? ordered.FirstOrDefault();
        if (rec != null) rec.Recommended = true;

        return ordered;
    }

    // =========================================================================
    // 2. ITCH.IO FREE DRM-FREE GAMES + THUNDERSTORE CO-OP MODS + MODDB FEEDS
    // =========================================================================
    public async Task<object> SearchIndieAndModsAsync(
        string provider,
        string? communityOrTag = null,
        string? query = null,
        int limit = 36,
        CancellationToken ct = default,
        int offset = 0)
    {
        string prov = (provider ?? "itch_free").Trim().ToLowerInvariant();
        string q = (query ?? "").Trim();
        limit = Math.Clamp(limit, 4, 80);
        offset = Math.Max(0, offset);

        if (prov == "thunderstore")
            return await SearchThunderstoreModsAsync(communityOrTag, q, limit, offset, ct);
        if (prov == "moddb")
            return await SearchModDbRssAsync(q, limit, ct);
        return await SearchItchIoGamesAsync(communityOrTag, q, limit, ct);
    }

    private async Task<object> SearchItchIoGamesAsync(string? tag, string query, int limit, CancellationToken ct)
    {
        bool enabled;
        string apiKey;
        lock (_lock)
        {
            enabled = _cfg.ItchIoEnabled;
            apiKey = _cfg.ItchIoApiKey;
        }
        if (!enabled)
            return new { ok = false, disabled = true, message = "itch.io DRM-Free provider is toggled OFF.", items = Array.Empty<object>() };

        var results = new List<object>();

        // Optional: If user/friend configured their personal itch.io API key, pull their owned DRM-free library keys first!
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://itch.io/api/1/key/my-owned-keys");
                req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {apiKey}");
                using var resp = await Http.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync(ct);
                    var owned = JsonNode.Parse(json)?["owned_keys"]?.AsArray();
                    if (owned != null)
                    {
                        foreach (var okItem in owned)
                        {
                            var g = okItem?["game"];
                            string title = g?["title"]?.GetValue<string>() ?? "";
                            if (string.IsNullOrWhiteSpace(title)) continue;
                            if (!string.IsNullOrEmpty(query) && !title.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                            results.Add(new
                            {
                                id = "itch_owned_" + (g?["id"]?.ToString() ?? Guid.NewGuid().ToString("N")[..8]),
                                provider = "itch.io (Your Account)",
                                title,
                                author = g?["user"]?["display_name"]?.GetValue<string>() ?? g?["user"]?["username"]?.GetValue<string>() ?? "Indie Creator",
                                summary = g?["short_text"]?.GetValue<string>() ?? "Owned DRM-Free itch.io build",
                                coverUrl = g?["cover_url"]?.GetValue<string>() ?? "",
                                pageUrl = g?["url"]?.GetValue<string>() ?? "",
                                downloadKeyId = okItem?["id"]?.ToString() ?? "",
                                isOwnedAccountItem = true,
                                editions = new[]
                                {
                                    new { tierId = "full", label = "Windows 64-bit DRM-Free Build", note = "Direct via personal itch.io key" }
                                }
                            });
                        }
                    }
                }
            }
            catch { }
        }

        string cleanTag = Regex.Replace((tag ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9\-]", "");
        string rssUrl = string.IsNullOrEmpty(cleanTag)
            ? "https://itch.io/games/free/platform-windows.xml"
            : $"https://itch.io/games/free/platform-windows/tag-{cleanTag}.xml";

        try
        {
            string xml = await Http.GetStringAsync(rssUrl, ct);
            var doc = XDocument.Parse(xml);
            foreach (var item in doc.Descendants("item"))
            {
                string rawTitle = item.Element("title")?.Value?.Trim() ?? "";
                string plainTitle = item.Element("plainTitle")?.Value?.Trim() ?? rawTitle;
                string link = item.Element("link")?.Value?.Trim() ?? "";
                string descRaw = item.Element("description")?.Value ?? "";
                string img = item.Element("imageurl")?.Value?.Trim() ?? ExtractFirstImgSrc(descRaw);
                string pubDate = item.Element("pubDate")?.Value?.Trim() ?? "";
                string cleanDesc = StripHtml(descRaw, 220);

                if (string.IsNullOrWhiteSpace(plainTitle)) continue;
                if (!string.IsNullOrEmpty(query)
                    && !plainTitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                    && !cleanDesc.Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;

                results.Add(new
                {
                    id = "itch_" + Math.Abs(link.GetHashCode()).ToString(CultureInfo.InvariantCulture),
                    provider = "itch.io Free DRM-Free",
                    title = plainTitle,
                    author = cleanTag.Length > 0 ? $"#{cleanTag}" : "Indie Windows Free",
                    summary = cleanDesc,
                    coverUrl = img,
                    pageUrl = link,
                    publishedAt = pubDate,
                    isOwnedAccountItem = false,
                    editions = new[]
                    {
                        new { tierId = "full", label = "DRM-Free Windows Standalone", note = "Official Creator Page" }
                    }
                });

                if (results.Count >= limit) break;
            }

            if (results.Count > 0)
                return new { ok = true, sourceUsed = "itch_rss_live", count = results.Count, items = results };
        }
        catch { }

        var fb = GetBuiltInIndieFallback(query);
        return new { ok = true, sourceUsed = "offline_indie_fallback", count = fb.Count, items = fb };
    }

    private async Task<object> SearchThunderstoreModsAsync(string? community, string query, int limit, int offset, CancellationToken ct)
    {
        bool enabled;
        string defComm;
        lock (_lock)
        {
            enabled = _cfg.ThunderstoreEnabled;
            defComm = _cfg.DefaultThunderstoreCommunity;
        }
        if (!enabled)
            return new { ok = false, disabled = true, message = "Thunderstore Mod Feed is toggled OFF.", items = Array.Empty<object>() };

        string comm = string.IsNullOrWhiteSpace(community) ? defComm : community.Trim().ToLowerInvariant();
        string cachePath = Path.Combine(_cacheDir, $"thunderstore_compact_{SanitizeCacheKey(comm)}.json");

        try
        {
            List<JsonObject>? compactIndex = null;
            if (File.Exists(cachePath) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath)).TotalMinutes < 30)
            {
                string cachedRaw = await File.ReadAllTextAsync(cachePath, ct);
                compactIndex = JsonSerializer.Deserialize<List<JsonObject>>(cachedRaw, JsonOpts);
            }

            if (compactIndex == null || compactIndex.Count == 0)
            {
                compactIndex = new List<JsonObject>(300);
                using var resp = await Http.GetAsync($"https://thunderstore.io/c/{Uri.EscapeDataString(comm)}/api/v1/package/", HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);

                // Stream-parse without buffering multi-hundred-MB raw community dumps into RAM or SSD!
                await foreach (var pkg in JsonSerializer.DeserializeAsyncEnumerable<JsonObject>(stream, JsonOpts, ct))
                {
                    if (pkg == null || pkg["is_deprecated"]?.GetValue<bool>() == true) continue;
                    string name = pkg["name"]?.GetValue<string>() ?? "";
                    string owner = pkg["owner"]?.GetValue<string>() ?? "";
                    var versions = pkg["versions"]?.AsArray();
                    var latest = versions?.FirstOrDefault() as JsonObject;
                    if (latest == null) continue;

                    var verArr = new JsonArray();
                    int idx = 0;
                    foreach (var v in versions!.Take(4))
                    {
                        long sz = ParseLongSafe(v?["file_size"]);
                        string verNum = v?["version_number"]?.GetValue<string>() ?? "1.0.0";
                        verArr.Add(new JsonObject
                        {
                            ["tierId"] = idx == 0 ? "latest" : $"v_{verNum}",
                            ["version"] = verNum,
                            ["label"] = idx == 0 ? $"Latest v{verNum} ({FormatBytes(sz)})" : $"Rollback v{verNum} ({FormatBytes(sz)})",
                            ["sizeBytes"] = sz,
                            ["sizeLabel"] = FormatBytes(sz),
                            ["downloadUrl"] = v?["download_url"]?.GetValue<string>() ?? "",
                            ["fileName"] = $"{owner}-{name}-{verNum}.zip"
                        });
                        idx++;
                    }

                    compactIndex.Add(new JsonObject
                    {
                        ["id"] = pkg["uuid4"]?.GetValue<string>() ?? $"{owner}-{name}",
                        ["provider"] = $"Thunderstore ({comm})",
                        ["community"] = comm,
                        ["title"] = name.Replace('_', ' '),
                        ["author"] = owner,
                        ["summary"] = latest["description"]?.GetValue<string>() ?? "",
                        ["rating"] = pkg["rating_score"]?.GetValue<int>() ?? 0,
                        ["coverUrl"] = latest["icon"]?.GetValue<string>() ?? "",
                        ["pageUrl"] = pkg["package_url"]?.GetValue<string>() ?? "",
                        ["qualities"] = verArr
                    });

                    // Cap compact disk cache at 1,200 active packages (~1.4 MB JSON vs 326 MB raw!) for deep infinite scrolling
                    if (compactIndex.Count >= 1200) break;
                }

                try { AtomicJsonStore.WriteJson(cachePath, compactIndex, JsonOpts); } catch { }
            }

            var matchingAll = compactIndex
                .Where(p => string.IsNullOrEmpty(query)
                            || (p["title"]?.GetValue<string>() ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
                            || (p["author"]?.GetValue<string>() ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
                            || (p["summary"]?.GetValue<string>() ?? "").Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var filtered = matchingAll.Skip(offset).Take(limit).ToList();
            bool hasMore = (offset + filtered.Count) < matchingAll.Count;

            return new { ok = true, sourceUsed = "thunderstore_stream_compact", community = comm, totalCount = matchingAll.Count, offset, hasMore, count = filtered.Count, items = filtered };
        }
        catch { }

        return new
        {
            ok = true,
            sourceUsed = "thunderstore_offline_fallback",
            community = comm,
            count = 1,
            items = new[]
            {
                new
                {
                    id = "bepinex_pack",
                    provider = $"Thunderstore ({comm})",
                    community = comm,
                    title = "BepInEx Co-Op Modding Framework Pack",
                    author = "BepInEx",
                    summary = "Core Unity/Mono/IL2CPP modding loader required by co-op modpacks.",
                    rating = 9999,
                    coverUrl = "",
                    pageUrl = $"https://thunderstore.io/c/{comm}/",
                    qualities = Array.Empty<object>()
                }
            }
        };
    }

    private async Task<object> SearchModDbRssAsync(string query, int limit, CancellationToken ct)
    {
        bool enabled;
        lock (_lock) enabled = _cfg.ModDbEnabled;
        if (!enabled)
            return new { ok = false, disabled = true, message = "ModDB provider is toggled OFF.", items = Array.Empty<object>() };

        try
        {
            string xml = await Http.GetStringAsync("https://rss.moddb.com/downloads/feed/rss.xml", ct);
            var doc = XDocument.Parse(xml);
            var items = new List<object>();
            foreach (var it in doc.Descendants("item"))
            {
                string title = it.Element("title")?.Value?.Trim() ?? "";
                string link = it.Element("link")?.Value?.Trim() ?? "";
                string desc = StripHtml(it.Element("description")?.Value ?? "", 220);
                if (string.IsNullOrWhiteSpace(title)) continue;
                if (!string.IsNullOrEmpty(query)
                    && !title.Contains(query, StringComparison.OrdinalIgnoreCase)
                    && !desc.Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;

                items.Add(new
                {
                    id = "moddb_" + Math.Abs(link.GetHashCode()).ToString(CultureInfo.InvariantCulture),
                    provider = "ModDB Total Conversions",
                    title,
                    author = "ModDB Community",
                    summary = desc,
                    coverUrl = ExtractFirstImgSrc(it.Element("description")?.Value ?? ""),
                    pageUrl = link
                });
                if (items.Count >= limit) break;
            }
            return new { ok = true, sourceUsed = "moddb_rss_live", count = items.Count, items };
        }
        catch (Exception ex)
        {
            return new { ok = true, sourceUsed = "moddb_fallback", note = ex.Message, count = 0, items = Array.Empty<object>() };
        }
    }

    // =========================================================================
    // 3. GLOBAL LOSSLESS & HD LIVE RADIO (40,000+ STATIONS) + JAMENDO / LOSSLESS MUSIC
    // =========================================================================
    public async Task<object> SearchLiveRadioAsync(
        string? query = null,
        string? tag = null,
        string? country = null,
        string? qualityTier = null,
        int limit = 36,
        CancellationToken ct = default,
        int offset = 0)
    {
        bool enabled;
        List<string> mirrors;
        string defTier;
        lock (_lock)
        {
            enabled = _cfg.RadioBrowserEnabled;
            mirrors = _cfg.RadioBrowserMirrors.ToList();
            defTier = _cfg.DefaultRadioQuality;
        }
        if (!enabled)
            return new { ok = false, disabled = true, message = "Global Live Radio provider is toggled OFF.", items = Array.Empty<object>(), hasMore = false };

        string tier = string.IsNullOrWhiteSpace(qualityTier) ? defTier : qualityTier.Trim().ToLowerInvariant();
        limit = Math.Clamp(limit, 4, 80);
        offset = Math.Max(0, offset);

        var qs = new List<string>
        {
            "hidebroken=true",
            "order=clickcount",
            "reverse=true",
            $"limit={limit}",
            $"offset={offset}"
        };
        if (!string.IsNullOrWhiteSpace(query)) qs.Add($"name={Uri.EscapeDataString(query.Trim())}");
        if (!string.IsNullOrWhiteSpace(tag)) qs.Add($"tag={Uri.EscapeDataString(tag.Trim())}");
        if (!string.IsNullOrWhiteSpace(country)) qs.Add($"countrycode={Uri.EscapeDataString(country.Trim().ToUpperInvariant())}");

        switch (tier)
        {
            case "flac_lossless":
                qs.Add("codec=FLAC");
                break;
            case "hd_320":
                qs.Add("bitrateMin=256");
                break;
            case "hd_192_plus":
                qs.Add("bitrateMin=192");
                break;
            case "compact_low_data":
                qs.Add("bitrateMax=128");
                break;
        }

        string queryString = string.Join("&", qs);

        foreach (string mirror in mirrors)
        {
            try
            {
                string raw = await Http.GetStringAsync($"{mirror.TrimEnd('/')}/json/stations/search?{queryString}", ct);
                var arr = JsonNode.Parse(raw)?.AsArray();
                if (arr != null && arr.Count > 0)
                {
                    var stations = arr.Select(s =>
                    {
                        string codec = (s?["codec"]?.GetValue<string>() ?? "MP3").ToUpperInvariant();
                        int bitrate = s?["bitrate"]?.GetValue<int>() ?? 0;
                        bool isFlac = codec.Contains("FLAC", StringComparison.OrdinalIgnoreCase);
                        return (object)new
                        {
                            id = s?["stationuuid"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N"),
                            name = s?["name"]?.GetValue<string>()?.Trim() ?? "Live Station",
                            streamUrl = s?["url_resolved"]?.GetValue<string>() ?? s?["url"]?.GetValue<string>() ?? "",
                            homepage = s?["homepage"]?.GetValue<string>() ?? "",
                            favicon = s?["favicon"]?.GetValue<string>() ?? "",
                            country = s?["countrycode"]?.GetValue<string>() ?? "",
                            tags = s?["tags"]?.GetValue<string>() ?? "",
                            codec,
                            bitrateKbps = bitrate,
                            isLossless = isFlac,
                            qualityBadge = isFlac ? "Lossless FLAC" : (bitrate > 0 ? $"{codec} {bitrate} kbps" : codec)
                        };
                    }).ToList();

                    return new { ok = true, sourceUsed = mirror, qualityTier = tier, offset, hasMore = stations.Count >= limit, count = stations.Count, items = stations };
                }
            }
            catch { }
        }

        var fbStations = GetBuiltInAudiophileRadioFallback(query, tier);
        return new { ok = true, sourceUsed = "offline_audiophile_radio_fallback", qualityTier = tier, offset = 0, hasMore = false, count = fbStations.Count, items = fbStations };
    }

    public async Task<object> SearchOpenLosslessMusicAsync(string? query, string? qualityTier = null, int limit = 36, CancellationToken ct = default, int page = 1)
    {
        bool jamendoOn;
        string jamendoId, defAudio;
        lock (_lock)
        {
            jamendoOn = _cfg.JamendoEnabled;
            jamendoId = _cfg.JamendoClientId;
            defAudio = _cfg.DefaultAudioQuality;
        }

        string tier = string.IsNullOrWhiteSpace(qualityTier) ? defAudio : qualityTier.Trim().ToLowerInvariant();
        string q = (query ?? "").Trim();
        page = Math.Max(1, page);

        // Tier 1: If user or friend entered their personal Jamendo Client ID, query Jamendo REST v3 directly with exact audioformat
        if (jamendoOn && !string.IsNullOrWhiteSpace(jamendoId))
        {
            try
            {
                int clampedLimit = Math.Clamp(limit, 4, 60);
                int jamOffset = (page - 1) * clampedLimit;
                string jFmt = tier is "flac" or "wav" ? "flac" : (tier.StartsWith("opus") ? "ogg" : "mp32");
                string url = $"https://api.jamendo.com/v3.0/tracks/?client_id={Uri.EscapeDataString(jamendoId)}&format=json&limit={clampedLimit}&offset={jamOffset}&audioformat={jFmt}&audiodlformat={jFmt}&namesearch={Uri.EscapeDataString(q)}";
                string raw = await Http.GetStringAsync(url, ct);
                var results = JsonNode.Parse(raw)?["results"]?.AsArray();
                if (results != null && results.Count > 0)
                {
                    var tracks = results.Select(t => (object)new
                    {
                        identifier = "jamendo_" + (t?["id"]?.ToString() ?? ""),
                        domain = "music",
                        title = t?["name"]?.GetValue<string>() ?? "Track",
                        creator = t?["artist_name"]?.GetValue<string>() ?? "",
                        album = t?["album_name"]?.GetValue<string>() ?? "Jamendo CC",
                        durationSec = t?["duration"]?.GetValue<int>() ?? 0,
                        coverUrl = t?["image"]?.GetValue<string>() ?? "",
                        streamUrl = t?["audio"]?.GetValue<string>() ?? "",
                        downloadUrl = t?["audiodownload"]?.GetValue<string>() ?? t?["audio"]?.GetValue<string>() ?? "",
                        hasLosslessFlac = jFmt == "flac",
                        selectedQuality = jFmt.ToUpperInvariant()
                    }).ToList();

                    return new { ok = true, sourceUsed = "jamendo_user_key", qualityTier = tier, page, hasMore = tracks.Count >= clampedLimit, count = tracks.Count, items = tracks };
                }
            }
            catch { }
        }

        // Tier 2 (Zero-Key Default): Cascade automatically to Internet Archive Lossless FLAC / VBR MP3 Music Catalog!
        return await SearchInternetArchiveAsync(string.IsNullOrEmpty(q) ? "classical OR jazz OR soundtrack" : q, "music", limit, ct, page);
    }

    // =========================================================================
    // 4. UNIFIED QUALITY-SELECTABLE DOWNLOAD DISPATCHER (ALL DOMAINS)
    // =========================================================================
    public async Task<object> StartQualityDownloadAsync(JsonElement body, CancellationToken ct = default)
    {
        string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "film").Trim().ToLowerInvariant() : "film";
        string url = body.TryGetProperty("url", out var uEl) ? (uEl.GetString() ?? "").Trim() : "";
        string title = body.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "Download").Trim() : "Download";
        string artist = body.TryGetProperty("artist", out var aEl) ? (aEl.GetString() ?? "").Trim() : "";
        string fileName = body.TryGetProperty("fileName", out var fEl) ? (fEl.GetString() ?? "").Trim() : "";
        string quality = body.TryGetProperty("quality", out var qEl) ? (qEl.GetString() ?? "").Trim() : "";

        if (string.IsNullOrWhiteSpace(url))
            return new { ok = false, message = "Download URL is empty." };

        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return await _downloads.RouteMagnetSmartAsync(url, domain, title);

        var prof = PcProfileManager.Current;

        if (domain is "music" or "audio")
        {
            // If user picked a specific transcode tier (wav / flac / mp3_320 / m4a_256 / mp3_192 / opus_160 / mp3_128 / opus_96)
            // and the URL is a web stream or the user requested exact format conversion, route through Universal Music Downloader!
            bool directAudioExt = url.EndsWith(".flac", StringComparison.OrdinalIgnoreCase)
                                  || url.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
                                  || url.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
                                  || url.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);

            bool wantsExactTranscode = !string.IsNullOrEmpty(quality) &&
                                       !(quality.Equals("flac", StringComparison.OrdinalIgnoreCase) && url.EndsWith(".flac", StringComparison.OrdinalIgnoreCase)) &&
                                       !(quality.StartsWith("mp3", StringComparison.OrdinalIgnoreCase) && url.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase));

            if (!directAudioExt || wantsExactTranscode)
            {
                var payload = JsonSerializer.SerializeToElement(new
                {
                    title,
                    artist = string.IsNullOrWhiteSpace(artist) ? "Open Audio Archive" : artist,
                    album = "Open Lossless Library",
                    queryOrUrl = url,
                    quality = string.IsNullOrWhiteSpace(quality) ? _cfg.DefaultAudioQuality : quality,
                    isAlbum = false
                });
                return await _musicDl.StartDownloadAsync(payload);
            }

            string musicDir = _musicDl.LibraryRootDir;
            Directory.CreateDirectory(musicDir);
            string safeFn = string.IsNullOrWhiteSpace(fileName) ? SanitizeFileName(title) + Path.GetExtension(new Uri(url).AbsolutePath) : SanitizeFileName(fileName);
            return await _downloads.StartDirectDownloadAsync(url, safeFn, musicDir);
        }

        string targetDir = domain switch
        {
            "film" or "movie" => prof.PrimaryFilmDir,
            "tv" or "series" => prof.SeriesRoots.FirstOrDefault() ?? Path.Combine(Path.GetDirectoryName(prof.PrimaryFilmDir) ?? prof.DownloadsDir, "Series"),
            "game" or "games" => prof.PrimaryGameVault,
            "mod" or "mods" => Path.Combine(prof.DownloadsDir, "Mods"),
            _ => prof.DownloadsDir
        };

        Directory.CreateDirectory(targetDir);
        string outFile = !string.IsNullOrWhiteSpace(fileName)
            ? SanitizeFileName(fileName)
            : SanitizeFileName(title) + GuessExtensionFromUrl(url, ".bin");

        _ = ct;
        return await _downloads.StartDirectDownloadAsync(url, outFile, targetDir);
    }

    // =========================================================================
    // 5. 1-CLICK PROWLARR / JACKETT BULK TORZNAB INDEXER AUTO-SYNC
    // =========================================================================
    public async Task<object> SyncProwlarrOrJackettAsync(JsonElement body, CancellationToken ct = default)
    {
        string kind = body.TryGetProperty("kind", out var kEl) ? (kEl.GetString() ?? "prowlarr").Trim().ToLowerInvariant() : "prowlarr";
        string urlIn = body.TryGetProperty("url", out var uEl) ? (uEl.GetString() ?? "").Trim() : "";
        string keyIn = body.TryGetProperty("apiKey", out var aEl) ? (aEl.GetString() ?? "").Trim() : "";

        string baseUrl, apiKey;
        lock (_lock)
        {
            if (kind == "jackett")
            {
                if (!string.IsNullOrWhiteSpace(urlIn)) _cfg.JackettUrl = urlIn.TrimEnd('/');
                if (!string.IsNullOrWhiteSpace(keyIn) && !keyIn.Contains('•')) _cfg.JackettApiKey = keyIn;
                baseUrl = _cfg.JackettUrl;
                apiKey = _cfg.JackettApiKey;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(urlIn)) _cfg.ProwlarrUrl = urlIn.TrimEnd('/');
                if (!string.IsNullOrWhiteSpace(keyIn) && !keyIn.Contains('•')) _cfg.ProwlarrApiKey = keyIn;
                baseUrl = _cfg.ProwlarrUrl;
                apiKey = _cfg.ProwlarrApiKey;
            }
            SaveConfigLocked();
        }

        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
            return new { ok = false, message = $"Enter your {kind} Base URL and API Key first (found in {kind} -> Settings -> General)." };

        var discovered = new List<CustomMediaIndexerEntry>();

        try
        {
            if (kind == "jackett")
            {
                string ep = $"{baseUrl.TrimEnd('/')}/api/v2.0/indexers/all/results/torznab/api?t=indexers&configured=true&apikey={Uri.EscapeDataString(apiKey)}";
                string xml = await Http.GetStringAsync(ep, ct);
                var doc = XDocument.Parse(xml);
                foreach (var ix in doc.Descendants("indexer"))
                {
                    string id = ix.Attribute("id")?.Value ?? "";
                    string configured = ix.Attribute("configured")?.Value ?? "true";
                    if (string.IsNullOrWhiteSpace(id) || configured.Equals("false", StringComparison.OrdinalIgnoreCase)) continue;
                    string title = ix.Element("title")?.Value?.Trim() ?? id;

                    var catIds = ix.Descendants("category")
                        .Select(c => int.TryParse(c.Attribute("id")?.Value, out int n) ? n : 0)
                        .ToList();
                    bool hasMovies = catIds.Any(c => c is >= 2000 and < 3000);
                    bool hasTv = catIds.Any(c => c is >= 5000 and < 6000);
                    if (!hasMovies && !hasTv && catIds.Count > 0) continue;

                    string domain = (hasMovies && hasTv) || catIds.Count == 0 ? "both" : (hasMovies ? "film" : "tv");
                    discovered.Add(new CustomMediaIndexerEntry
                    {
                        Id = $"jkt_{SanitizeCacheKey(id)}",
                        Name = $"Jackett • {title}",
                        Domain = domain,
                        Kind = "torznab",
                        Url = $"{baseUrl.TrimEnd('/')}/api/v2.0/indexers/{Uri.EscapeDataString(id)}/results/torznab/api",
                        ApiKey = apiKey,
                        Enabled = true,
                        BuiltIn = false
                    });
                }
            }
            else
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl.TrimEnd('/')}/api/v1/indexer");
                req.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);
                using var resp = await Http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode)
                    return new { ok = false, message = $"Prowlarr returned HTTP {(int)resp.StatusCode} — check URL ({baseUrl}) and API Key." };

                string json = await resp.Content.ReadAsStringAsync(ct);
                var arr = JsonNode.Parse(json)?.AsArray();
                if (arr != null)
                {
                    foreach (var ix in arr)
                    {
                        bool enable = ix?["enable"]?.GetValue<bool>() ?? true;
                        string protocol = ix?["protocol"]?.GetValue<string>() ?? "torrent";
                        if (!enable || !protocol.Contains("torrent", StringComparison.OrdinalIgnoreCase)) continue;

                        int id = ix?["id"]?.GetValue<int>() ?? 0;
                        if (id <= 0) continue;
                        string name = ix?["name"]?.GetValue<string>() ?? $"Indexer {id}";

                        var catIds = new List<int>();
                        var cats = ix?["capabilities"]?["categories"]?.AsArray();
                        if (cats != null)
                        {
                            foreach (var c in cats)
                            {
                                int cid = c?["id"]?.GetValue<int>() ?? 0;
                                if (cid > 0) catIds.Add(cid);
                            }
                        }

                        bool hasMovies = catIds.Any(c => c is >= 2000 and < 3000);
                        bool hasTv = catIds.Any(c => c is >= 5000 and < 6000);
                        if (!hasMovies && !hasTv && catIds.Count > 0) continue;

                        string domain = (hasMovies && hasTv) || catIds.Count == 0 ? "both" : (hasMovies ? "film" : "tv");
                        discovered.Add(new CustomMediaIndexerEntry
                        {
                            Id = $"prw_{id}",
                            Name = $"Prowlarr • {name}",
                            Domain = domain,
                            Kind = "torznab",
                            Url = $"{baseUrl.TrimEnd('/')}/{id}/api",
                            ApiKey = apiKey,
                            Enabled = true,
                            BuiltIn = false
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not reach {kind} at {baseUrl}: {ex.Message}" };
        }

        if (discovered.Count == 0)
            return new { ok = false, message = $"Connected to {kind}, but found 0 enabled Movie/TV Torznab indexers." };

        var (added, updated, total) = _userCustom.UpsertSyncedTorznabIndexers(discovered);
        return new
        {
            ok = true,
            added,
            updated,
            total,
            syncedCount = discovered.Count,
            message = $"Synced {discovered.Count} Torznab indexer(s) from {kind} ({added} added, {updated} updated)!",
            dashboard = _userCustom.GetFullDashboard()
        };
    }

    // =========================================================================
    // HELPERS & VERIFIED PUBLIC-DOMAIN / LOSSLESS OFFLINE FALLBACKS
    // =========================================================================
    private static List<object> GetBuiltInArchiveFallback(string normDomain, string q, string baseUrl)
    {
        var seeds = normDomain switch
        {
            "game" or "games" => new (string Id, string Title, string Creator, string Year, string Desc)[]
            {
                ("BattleForWesnoth1.18", "The Battle for Wesnoth (Open-Source Turn-Based Fantasy Strategy)", "Wesnoth Team", "2024", "Complete DRM-free open-source tactical fantasy strategy game."),
                ("OpenTTD_Portable", "OpenTTD (Open-Source Transport Tycoon Deluxe)", "OpenTTD Team", "2024", "Classic transport & rail network simulation."),
                ("msdos_DOOM_1993", "DOOM Shareware Episode (Classic DOS)", "id Software", "1993", "Historic shareware episode from the Internet Archive software collection.")
            },
            "music" or "audio" => new (string Id, string Title, string Creator, string Year, string Desc)[]
            {
                ("GoldbergVariations_Complete", "J.S. Bach: Goldberg Variations (Open Goldberg Project • 24-bit Studio FLAC)", "Kimiko Ishizaka", "2012", "Public-domain CC0 studio master recorded in 24-bit lossless FLAC & MP3."),
                ("HolstThePlanetsOp.32", "Gustav Holst: The Planets, Op. 32 (Complete Orchestral Recording)", "USAF Heritage of America Band", "1998", "Public-domain full orchestral suite in lossless FLAC & VBR MP3."),
                ("BeethovenSymphonyNo.9_201805", "Ludwig van Beethoven: Symphony No. 9 in D Minor", "Open Classical Archive", "2018", "Choral symphony available in lossless FLAC and compact MP3.")
            },
            _ => new (string Id, string Title, string Creator, string Year, string Desc)[]
            {
                ("night_of_the_living_dead", "Night of the Living Dead (1968 • Restored HD Public Domain)", "George A. Romero", "1968", "Landmark 1968 horror classic in the public domain with HD & compact encodes."),
                ("HisGirlFriday1940", "His Girl Friday (1940 • Howard Hawks Screwball Classic)", "Howard Hawks", "1940", "Cary Grant & Rosalind Russell fast-talking newspaper comedy."),
                ("house_on_haunted_hill_ipod", "House on Haunted Hill (1959 • Vincent Price)", "William Castle", "1959", "Classic Vincent Price mystery thriller in the public domain."),
                ("Charade1963_4K", "Charade (1963 • Cary Grant & Audrey Hepburn)", "Stanley Donen", "1963", "Parisian mystery thriller scored by Henry Mancini.")
            }
        };

        return seeds
            .Where(s => string.IsNullOrEmpty(q) || s.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || s.Creator.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(s => (object)new
            {
                identifier = s.Id,
                domain = normDomain,
                title = s.Title,
                creator = s.Creator,
                year = s.Year,
                description = s.Desc,
                downloads = 10000,
                totalSizeBytes = 0L,
                totalSizeLabel = "Inspect Qualities",
                coverUrl = $"{baseUrl}/services/img/{s.Id}",
                detailsUrl = $"{baseUrl}/details/{s.Id}",
                hasLosslessFlac = normDomain is "music" or "audio",
                hasHdVideo = normDomain == "film",
                availableFormats = normDomain is "music" or "audio" ? new[] { "FLAC", "VBR MP3" } : new[] { "MPEG4", "Matroska" }
            })
            .ToList();
    }

    private static List<object> GetBuiltInIndieFallback(string q)
    {
        var items = new[]
        {
            new { id = "itch_mindustry", provider = "itch.io Free DRM-Free", title = "Mindustry (Open-Source Factory Tower-Defense Co-Op)", author = "Anuke", summary = "DRM-free Windows co-op sandbox factory & RTS tower defense.", coverUrl = "", pageUrl = "https://anuke.itch.io/mindustry", isOwnedAccountItem = false },
            new { id = "itch_unciv", provider = "itch.io Free DRM-Free", title = "Unciv (Open-Source 4X Civilization Strategy)", author = "Yairm210", summary = "Fast, moddable DRM-free 4X empire-building strategy with multiplayer.", coverUrl = "", pageUrl = "https://yairm210.itch.io/unciv", isOwnedAccountItem = false },
            new { id = "itch_endless_sky", provider = "Open-Source DRM-Free", title = "Endless Sky (Space Trading & Combat Sandbox)", author = "Endless Sky Team", summary = "Explore star systems, trade, and customize fleets completely free & DRM-free.", coverUrl = "", pageUrl = "https://endless-sky.github.io/", isOwnedAccountItem = false }
        };
        return items
            .Where(x => string.IsNullOrEmpty(q) || x.title.Contains(q, StringComparison.OrdinalIgnoreCase) || x.summary.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Cast<object>()
            .ToList();
    }

    private static List<object> GetBuiltInAudiophileRadioFallback(string? query, string tier)
    {
        var list = new[]
        {
            new { id = "rp_main_flac", name = "Radio Paradise Main Mix (Lossless FLAC)", streamUrl = "https://stream.radioparadise.com/flacm", homepage = "https://radioparadise.com", favicon = "", country = "US", tags = "eclectic,rock,indie,flac", codec = "FLAC", bitrateKbps = 1000, isLossless = true, qualityBadge = "Lossless FLAC" },
            new { id = "rp_mellow_flac", name = "Radio Paradise Mellow Mix (Lossless FLAC)", streamUrl = "https://stream.radioparadise.com/mellow-flacm", homepage = "https://radioparadise.com", favicon = "", country = "US", tags = "chill,acoustic,flac", codec = "FLAC", bitrateKbps = 950, isLossless = true, qualityBadge = "Lossless FLAC" },
            new { id = "rp_world_flac", name = "Radio Paradise Global / World Mix (Lossless FLAC)", streamUrl = "https://stream.radioparadise.com/global-flacm", homepage = "https://radioparadise.com", favicon = "", country = "US", tags = "world,folk,flac", codec = "FLAC", bitrateKbps = 950, isLossless = true, qualityBadge = "Lossless FLAC" },
            new { id = "somafm_groovesalad", name = "SomaFM Groove Salad (Ambient / Downtempo 320k)", streamUrl = "https://ice2.somafm.com/groovesalad-256-mp3", homepage = "https://somafm.com", favicon = "", country = "US", tags = "ambient,chillout,electronic", codec = "MP3", bitrateKbps = 256, isLossless = false, qualityBadge = "MP3 256 kbps" },
            new { id = "fip_france", name = "FIP Radio France (Eclectic Jazz / World / Classical HD)", streamUrl = "https://icecast.radiofrance.fr/fip-hifi.aac", homepage = "https://www.radiofrance.fr/fip", favicon = "", country = "FR", tags = "jazz,world,eclectic", codec = "AAC", bitrateKbps = 192, isLossless = false, qualityBadge = "AAC 192 kbps" }
        };

        string q = (query ?? "").Trim();
        return list
            .Where(s => (tier != "flac_lossless" || s.isLossless)
                        && (string.IsNullOrEmpty(q) || s.name.Contains(q, StringComparison.OrdinalIgnoreCase) || s.tags.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Cast<object>()
            .ToList();
    }

    private static string ExtractFirstString(JsonNode? node)
    {
        if (node == null) return "";
        if (node is JsonArray arr) return arr.FirstOrDefault()?.ToString() ?? "";
        return node.ToString();
    }

    private static List<string> ExtractStringList(JsonNode? node)
    {
        var list = new List<string>();
        if (node is JsonArray arr)
        {
            foreach (var x in arr)
            {
                string s = x?.ToString() ?? "";
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
            }
        }
        else if (node != null)
        {
            string s = node.ToString();
            if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
        }
        return list;
    }

    private static long ParseLongSafe(JsonNode? node)
    {
        if (node == null) return 0;
        if (long.TryParse(node.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out long v)) return v;
        if (double.TryParse(node.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double dv)) return (long)dv;
        return 0;
    }

    private static string StripHtml(string raw, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string plain = WebUtility.HtmlDecode(Regex.Replace(raw, "<[^>]+>", " "));
        plain = Regex.Replace(plain, @"\s+", " ").Trim();
        return plain.Length <= maxLen ? plain : plain[..maxLen].TrimEnd() + "…";
    }

    private static string ExtractFirstImgSrc(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var m = Regex.Match(html, "<img[^>]+src=[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase);
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : "";
    }

    private static string SanitizeCacheKey(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "top";
        string c = Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9_\-]", "_");
        return c.Length <= 48 ? c : c[..48];
    }

    private static string SanitizeFileName(string name)
    {
        string clean = name;
        foreach (char c in Path.GetInvalidFileNameChars())
            clean = clean.Replace(c, '_');
        return string.IsNullOrWhiteSpace(clean) ? "download.bin" : clean.Trim();
    }

    private static string GuessExtensionFromUrl(string url, string fallback)
    {
        try
        {
            string ext = Path.GetExtension(new Uri(url).AbsolutePath);
            return string.IsNullOrWhiteSpace(ext) ? fallback : ext;
        }
        catch { return fallback; }
    }
}
