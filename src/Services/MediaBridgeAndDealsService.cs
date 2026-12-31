using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

#region Media Bridge, Sound Studio & Deal Radar Models

public sealed class MediaBridgeAndDealsConfig
{
    // YouTube Premium 4K Trailers & Auto-OST Fallback
    public bool YtTrailerBridgeEnabled { get; set; } = true;
    public string YtCookiesBrowser { get; set; } = "none"; // none | chrome | edge | firefox (optional for YouTube Premium 4K ad-free)
    public bool AutoOstFallbackEnabled { get; set; } = true;
    public string PreferredOstStreamingFallback { get; set; } = "youtube_music"; // youtube_music | qobuz | local_only
    public bool SpotifyBridgeEnabled { get; set; } = true;

    // Freesound.org + Offline Synthesized Sound-Theme Studio
    public bool AutoPlayEventSounds { get; set; } = true;
    public int EventSoundVolumePct { get; set; } = 65;
    public bool FreesoundEnabled { get; set; } = false; // Optional live search; 8 offline themes always work!
    public string FreesoundApiKey { get; set; } = "";
    public string ActiveSoundTheme { get; set; } = "ps5"; // ps5 | xbox | arcade | platinum_chime | souls_victory | zelda_chest | scifi_holo | zen_bell | silent
    public Dictionary<string, string> EventSoundOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["achievement"] = "ps5",
        ["download_complete"] = "zen_bell",
        ["friend_online"] = "scifi_holo",
        ["thermal_alert"] = "arcade",
        ["scene_switch"] = "platinum_chime"
    };

    // Free Games, Multi-Account Steam Wishlist & Historical-Low Deal Radar
    public bool DealsRadarEnabled { get; set; } = true;
    public bool EnableEpicFreebies { get; set; } = true;
    public bool EnableGamerPowerFreebies { get; set; } = true;
    public bool EnableSteamWishlist { get; set; } = true;
    public bool EnableCheapSharkDeals { get; set; } = true;
    public bool EnableItadHistoricalLows { get; set; } = false;
    public string ItadApiKey { get; set; } = "";
    public string CustomSteamIdsCsv { get; set; } = "";
    public bool NotifyOnNewFreebies { get; set; } = true;
    public bool AutoCheckFreebiesEnabled { get; set; } = false; // User opt-in background freebie watcher
    public int AutoCheckIntervalHours { get; set; } = 6;
}

public sealed record FreebieItem(
    string Id,
    string Store,
    string Title,
    string Status,       // free_now | upcoming
    string EndsAt,
    string ClaimUrl,
    string ImageUrl,
    string Description,
    bool AlreadyOwnedInHousehold
);

public sealed record WishlistDealItem(
    string AppId,
    string Title,
    string OwnerProfile,
    double CurrentPriceEur,
    double NormalPriceEur,
    int DiscountPct,
    double HistoricalLowEur,
    string StoreUrl,
    bool AlreadyOwnedOnAnotherLauncher,
    string OwnedNote,
    int TasteMatchPct
);

public sealed record SpotifyTrackMatch(
    string Artist,
    string Title,
    bool MatchedLocally,
    string LocalPath,
    string LocalFormat,
    string QobuzSearchUrl,
    string YouTubeMusicSearchUrl
);

#endregion

/// <summary>
/// v10.14 Media Bridge (YouTube Premium 4K Trailers / Auto-OST Fallback / Spotify-to-Local-FLAC-or-Qobuz Importer),
/// Freesound.org + 8 Offline Multi-Harmonic Sound-Theme Studio,
/// and Free Games + Multi-Account Steam Wishlist + Historical-Low Deal Radar (with offline cache fallback).
/// </summary>
public sealed class MediaBridgeAndDealsService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient SharedHttp = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        return c;
    }

    public static readonly (string Id, string Name, string Mood)[] OfflineSoundThemes =
    {
        ("ps5", "PlayStation 5 Trophy", "Crisp harmonic triad chime"),
        ("xbox", "Xbox Rare Achievement", "Warm glowing resonant chord"),
        ("platinum_chime", "Platinum Prestige", "Sparkling 4-note ascending crystal arpeggio"),
        ("souls_victory", "Souls Victory Fanfare", "Deep brass-like victorious fifth swell"),
        ("zelda_chest", "Adventure Chest Reveal", "Bright iconic rising discovery fanfare"),
        ("arcade", "Retro 8-Bit Arcade", "Classic square-wave coin & level-up"),
        ("scifi_holo", "Sci-Fi Holo Ping", "Futuristic dual-pulse cockpit chime"),
        ("zen_bell", "Subtle Zen Bell", "Soft singing-bowl notification"),
        ("silent", "Silent (Visual Only)", "Zero audio output")
    };

    private readonly ProcessRunner _runner;
    private readonly string _cfgPath;
    private readonly string _dealsCachePath;
    private readonly string _seenFreebiesPath;
    private readonly string _soundThemesDir;
    private readonly Lock _lock = new();
    private MediaBridgeAndDealsConfig _cfg;
    private CancellationTokenSource? _freebieWatcherCts;

    private CollectionsAndMusicDlService? _musicDl;
    private MusicAndQobuzService? _musicQobuz;
    private TasteDiscoveryAndSpaceService? _tasteSpace;
    private HouseholdProfilesService? _householdProfiles;
    private AchievementPopupOverlayService? _achPopups;

    public MediaBridgeAndDealsService(ProcessRunner runner)
    {
        _runner = runner;
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(ccDir);
        _cfgPath = Path.Combine(ccDir, "media-bridge-deals-sound.json");
        _dealsCachePath = Path.Combine(ccDir, "deals-radar-cache.json");
        _seenFreebiesPath = Path.Combine(ccDir, "seen-freebies.json");
        _soundThemesDir = Path.Combine(ccDir, "sound-themes");
        Directory.CreateDirectory(_soundThemesDir);
        _cfg = LoadConfig();
    }

    public void Dispose()
    {
        try { _freebieWatcherCts?.Cancel(); _freebieWatcherCts?.Dispose(); } catch { }
    }

    public void AttachServices(
        CollectionsAndMusicDlService musicDl,
        MusicAndQobuzService musicQobuz,
        TasteDiscoveryAndSpaceService tasteSpace,
        HouseholdProfilesService householdProfiles,
        AchievementPopupOverlayService achPopups)
    {
        _musicDl = musicDl;
        _musicQobuz = musicQobuz;
        _tasteSpace = tasteSpace;
        _householdProfiles = householdProfiles;
        _achPopups = achPopups;
    }

    private MediaBridgeAndDealsConfig LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                var loaded = JsonSerializer.Deserialize<MediaBridgeAndDealsConfig>(File.ReadAllText(_cfgPath), JsonOpts);
                if (loaded != null)
                {
                    loaded.EventSoundOverrides ??= new(StringComparer.OrdinalIgnoreCase);
                    return loaded;
                }
            }
        }
        catch { }
        return new MediaBridgeAndDealsConfig();
    }

    private void SaveConfig()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cfgPath)!);
            string tmp = _cfgPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_cfg, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _cfgPath, overwrite: true);
        }
        catch { }
    }

    public object GetConfigState()
    {
        MediaBridgeAndDealsConfig cfg;
        lock (_lock) cfg = _cfg;
        var customFiles = Directory.Exists(_soundThemesDir)
            ? Directory.EnumerateFiles(_soundThemesDir)
                .Where(f => f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
                .Select(f => new { fileName = Path.GetFileName(f), fullPath = f, sizeKb = Math.Round(new FileInfo(f).Length / 1024.0, 1) })
                .ToList()
            : new();

        return new
        {
            ok = true,
            offlineSoundThemes = OfflineSoundThemes.Select(t => new { id = t.Id, name = t.Name, mood = t.Mood }).ToList(),
            downloadedCustomSounds = customFiles,
            config = new
            {
                ytTrailerBridgeEnabled = cfg.YtTrailerBridgeEnabled,
                ytCookiesBrowser = cfg.YtCookiesBrowser,
                autoOstFallbackEnabled = cfg.AutoOstFallbackEnabled,
                preferredOstStreamingFallback = cfg.PreferredOstStreamingFallback,
                spotifyBridgeEnabled = cfg.SpotifyBridgeEnabled,
                autoPlayEventSounds = cfg.AutoPlayEventSounds,
                eventSoundVolumePct = cfg.EventSoundVolumePct,
                freesoundEnabled = cfg.FreesoundEnabled,
                freesoundApiKey = string.IsNullOrEmpty(cfg.FreesoundApiKey) ? "" : "••••••••",
                hasFreesoundApiKey = !string.IsNullOrEmpty(cfg.FreesoundApiKey),
                activeSoundTheme = cfg.ActiveSoundTheme,
                eventSoundOverrides = cfg.EventSoundOverrides,
                dealsRadarEnabled = cfg.DealsRadarEnabled,
                enableEpicFreebies = cfg.EnableEpicFreebies,
                enableGamerPowerFreebies = cfg.EnableGamerPowerFreebies,
                enableSteamWishlist = cfg.EnableSteamWishlist,
                enableCheapSharkDeals = cfg.EnableCheapSharkDeals,
                enableItadHistoricalLows = cfg.EnableItadHistoricalLows,
                itadApiKey = string.IsNullOrEmpty(cfg.ItadApiKey) ? "" : "••••••••",
                hasItadApiKey = !string.IsNullOrEmpty(cfg.ItadApiKey),
                customSteamIdsCsv = cfg.CustomSteamIdsCsv,
                notifyOnNewFreebies = cfg.NotifyOnNewFreebies,
                autoCheckFreebiesEnabled = cfg.AutoCheckFreebiesEnabled,
                autoCheckIntervalHours = cfg.AutoCheckIntervalHours
            }
        };
    }

    public object UpdateConfig(JsonElement body)
    {
        string? syncAchStyle = null;
        int? syncAchVol = null;
        lock (_lock)
        {
            bool GetBool(string k, bool cur) => body.TryGetProperty(k, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False ? el.GetBoolean() : cur;
            string GetStr(string k, string cur, bool skipMasked = false)
            {
                if (!body.TryGetProperty(k, out var el) || el.ValueKind != JsonValueKind.String) return cur;
                string v = (el.GetString() ?? "").Trim();
                if (skipMasked && v == "••••••••") return cur;
                return v;
            }

            _cfg.YtTrailerBridgeEnabled = GetBool("ytTrailerBridgeEnabled", _cfg.YtTrailerBridgeEnabled);
            string br = GetStr("ytCookiesBrowser", _cfg.YtCookiesBrowser).ToLowerInvariant();
            if (br is "none" or "chrome" or "edge" or "firefox") _cfg.YtCookiesBrowser = br;
            _cfg.AutoOstFallbackEnabled = GetBool("autoOstFallbackEnabled", _cfg.AutoOstFallbackEnabled);
            string ostFb = GetStr("preferredOstStreamingFallback", _cfg.PreferredOstStreamingFallback).ToLowerInvariant();
            if (ostFb is "youtube_music" or "qobuz" or "local_only") _cfg.PreferredOstStreamingFallback = ostFb;
            _cfg.SpotifyBridgeEnabled = GetBool("spotifyBridgeEnabled", _cfg.SpotifyBridgeEnabled);
            _cfg.AutoPlayEventSounds = GetBool("autoPlayEventSounds", _cfg.AutoPlayEventSounds);
            bool soundChanged = false;
            if (body.TryGetProperty("eventSoundVolumePct", out var esv) && esv.ValueKind == JsonValueKind.Number)
            {
                int nv = Math.Clamp(esv.GetInt32(), 0, 100);
                if (nv != _cfg.EventSoundVolumePct) { _cfg.EventSoundVolumePct = nv; soundChanged = true; }
            }

            _cfg.FreesoundEnabled = GetBool("freesoundEnabled", _cfg.FreesoundEnabled);
            _cfg.FreesoundApiKey = GetStr("freesoundApiKey", _cfg.FreesoundApiKey, skipMasked: true);
            string th = GetStr("activeSoundTheme", _cfg.ActiveSoundTheme);
            if (!string.IsNullOrWhiteSpace(th) && !string.Equals(th, _cfg.ActiveSoundTheme, StringComparison.Ordinal))
            {
                _cfg.ActiveSoundTheme = th;
                _cfg.EventSoundOverrides["achievement"] = th;
                soundChanged = true;
            }
            if (body.TryGetProperty("eventSoundOverrides", out var eso) && eso.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in eso.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        string sv = prop.Value.GetString() ?? "ps5";
                        _cfg.EventSoundOverrides[prop.Name] = sv;
                        if (prop.Name.Equals("achievement", StringComparison.OrdinalIgnoreCase) && !string.Equals(_cfg.ActiveSoundTheme, sv, StringComparison.Ordinal))
                        {
                            _cfg.ActiveSoundTheme = sv;
                            soundChanged = true;
                        }
                    }
                }
            }

            _cfg.DealsRadarEnabled = GetBool("dealsRadarEnabled", _cfg.DealsRadarEnabled);
            _cfg.EnableEpicFreebies = GetBool("enableEpicFreebies", _cfg.EnableEpicFreebies);
            _cfg.EnableGamerPowerFreebies = GetBool("enableGamerPowerFreebies", _cfg.EnableGamerPowerFreebies);
            _cfg.EnableSteamWishlist = GetBool("enableSteamWishlist", _cfg.EnableSteamWishlist);
            _cfg.EnableCheapSharkDeals = GetBool("enableCheapSharkDeals", _cfg.EnableCheapSharkDeals);
            _cfg.EnableItadHistoricalLows = GetBool("enableItadHistoricalLows", _cfg.EnableItadHistoricalLows);
            _cfg.ItadApiKey = GetStr("itadApiKey", _cfg.ItadApiKey, skipMasked: true);
            _cfg.CustomSteamIdsCsv = GetStr("customSteamIdsCsv", _cfg.CustomSteamIdsCsv);
            _cfg.NotifyOnNewFreebies = GetBool("notifyOnNewFreebies", _cfg.NotifyOnNewFreebies);
            _cfg.AutoCheckFreebiesEnabled = GetBool("autoCheckFreebiesEnabled", _cfg.AutoCheckFreebiesEnabled);
            if (body.TryGetProperty("autoCheckIntervalHours", out var aci) && aci.ValueKind == JsonValueKind.Number)
                _cfg.AutoCheckIntervalHours = Math.Clamp(aci.GetInt32(), 1, 72);
            SaveConfig();
            if (soundChanged)
            {
                syncAchStyle = _cfg.EventSoundOverrides.TryGetValue("achievement", out var av) && !string.IsNullOrWhiteSpace(av) ? av : _cfg.ActiveSoundTheme;
                syncAchVol = _cfg.EventSoundVolumePct;
            }
        }
        if (syncAchStyle != null)
            ApplyThemeToAchievementPopups(syncAchStyle, syncAchVol);
        return GetConfigState();
    }

    // =========================================================================
    // 1. YOUTUBE PREMIUM 4K TRAILER + AUTO-OST FALLBACK + SPOTIFY PLAYLIST BRIDGE
    // =========================================================================
    public async Task<object> ResolveTrailerOrOstAsync(string title, string kind = "ost", CancellationToken ct = default)
    {
        string clean = (title ?? "").Trim();
        if (string.IsNullOrWhiteSpace(clean)) return new { ok = false, message = "Title is required." };
        MediaBridgeAndDealsConfig cfg;
        lock (_lock) cfg = _cfg;

        string ytMusicUrl = $"https://music.youtube.com/search?q={Uri.EscapeDataString(clean + " original soundtrack")}";
        string qobuzUrl = $"https://play.qobuz.com/search/albums/{Uri.EscapeDataString(clean + " soundtrack")}";
        string ytTrailerSearchUrl = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(clean + " official 4K trailer")}";

        if (kind.Equals("ost", StringComparison.OrdinalIgnoreCase))
        {
            // Check local FLAC/MP3 Universal Music & Game OSTs FIRST (100% offline priority!)
            var localHits = new List<object>();
            try
            {
                string norm = Regex.Replace(clean.ToLowerInvariant(), @"[^a-z0-9]", "");
                var tracks = _musicDl?.GetLocalLibrary(false) ?? new();
                var albumMatches = tracks
                    .Where(t => $"{t.Album} {t.Artist} {t.Title}".Contains(clean, StringComparison.OrdinalIgnoreCase)
                             || (norm.Length >= 4 && Regex.Replace($"{t.Album}{t.Artist}".ToLowerInvariant(), @"[^a-z0-9]", "").Contains(norm)))
                    .GroupBy(t => $"{t.Artist} — {t.Album}")
                    .Take(5)
                    .Select(g => (object)new { label = g.Key, trackCount = g.Count(), format = g.First().Format, source = "local_music" })
                    .ToList();
                localHits.AddRange(albumMatches);
            }
            catch { }

            return new
            {
                ok = true,
                kind = "ost",
                title = clean,
                hasLocalOst = localHits.Count > 0,
                localMatches = localHits,
                fallbackMode = cfg.PreferredOstStreamingFallback,
                youTubeMusicUrl = cfg.AutoOstFallbackEnabled && cfg.PreferredOstStreamingFallback != "local_only" ? ytMusicUrl : "",
                qobuzUrl = cfg.AutoOstFallbackEnabled && cfg.PreferredOstStreamingFallback != "local_only" ? qobuzUrl : "",
                message = localHits.Count > 0
                    ? $"Found {localHits.Count} local OST match(es) for '{clean}' (playing locally with zero cloud dependency!)."
                    : (cfg.AutoOstFallbackEnabled ? $"No local OST folder for '{clean}' — ready to stream via YouTube Music / Qobuz fallback." : $"No local OST found for '{clean}' (streaming fallback is OFF).")
            };
        }

        // Trailer resolution: try yt-dlp (optionally using browser cookies for YouTube Premium 4K ad-free) -> cookie-less yt-dlp -> clean search URL fallback!
        string resolvedUrl = "";
        string resolvedTitle = "";
        string method = "search_link_fallback";
        string ytDlp = PcProfileManager.Current.YtDlpExe;
        if (cfg.YtTrailerBridgeEnabled && !string.IsNullOrWhiteSpace(ytDlp) && File.Exists(ytDlp))
        {
            string searchArg = $"ytsearch1:{clean} official 4K trailer";
            var argAttempts = new List<(string Label, string[] Args)>();
            if (cfg.YtCookiesBrowser is "chrome" or "edge" or "firefox")
                argAttempts.Add(($"yt_dlp_premium_{cfg.YtCookiesBrowser}", new[] { "--cookies-from-browser", cfg.YtCookiesBrowser, "--no-playlist", "--print", "%(webpage_url)s||%(title)s", "--skip-download", searchArg }));
            argAttempts.Add(("yt_dlp_anonymous_fallback", new[] { "--no-playlist", "--print", "%(webpage_url)s||%(title)s", "--skip-download", searchArg }));

            foreach (var attempt in argAttempts)
            {
                try
                {
                    var res = await _runner.RunProcessAsync(ytDlp, attempt.Args, 14000);
                    string line = (res.StdOut ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
                    if (res.ExitCode == 0 && line.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = line.Split("||");
                        resolvedUrl = parts[0].Trim();
                        resolvedTitle = parts.Length > 1 ? parts[1].Trim() : clean;
                        method = attempt.Label;
                        break;
                    }
                }
                catch { }
            }
        }

        return new
        {
            ok = true,
            kind = "trailer",
            title = clean,
            resolvedTitle = string.IsNullOrEmpty(resolvedTitle) ? $"{clean} — Official 4K Trailer" : resolvedTitle,
            watchUrl = string.IsNullOrEmpty(resolvedUrl) ? ytTrailerSearchUrl : resolvedUrl,
            method,
            cookiesBrowser = cfg.YtCookiesBrowser,
            message = string.IsNullOrEmpty(resolvedUrl)
                ? "Using clean YouTube search link fallback (works without yt-dlp or cookies)."
                : $"Resolved trailer via {method}: {resolvedTitle}"
        };
    }

    public static List<(string Artist, string Title)> ParseTrackListText(string rawText)
    {
        var tracks = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(rawText)) return tracks;
        foreach (var rawLine in rawText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length < 3 || line.StartsWith('#')) continue;
            // Strip leading numbering like "1. " or "01) "
            line = Regex.Replace(line, @"^\d+[\.\)]\s*", "");
            var sep = Regex.Match(line, @"\s+[-–—]\s+");
            if (sep.Success)
            {
                string artist = line[..sep.Index].Trim();
                string title = line[(sep.Index + sep.Length)..].Trim();
                if (!string.IsNullOrWhiteSpace(title)) tracks.Add((artist, title));
            }
            else
            {
                tracks.Add(("", line));
            }
        }
        return tracks.Take(200).ToList();
    }

    public async Task<object> ImportSpotifyOrTextPlaylistAsync(string input, CancellationToken ct = default)
    {
        MediaBridgeAndDealsConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.SpotifyBridgeEnabled)
            return new { ok = false, message = "Spotify Playlist Bridge is toggled OFF." };

        string raw = (input ?? "").Trim();
        if (string.IsNullOrWhiteSpace(raw))
            return new { ok = false, message = "Paste a public Spotify playlist URL or plain-text 'Artist - Track' lines." };

        var parsedTracks = new List<(string Artist, string Title)>();
        string sourceMode = "offline_text_list";
        string playlistName = "Imported Playlist";

        var spMatch = Regex.Match(raw, @"open\.spotify\.com/(?:intl-[a-z-]+/)?(playlist|album)/([A-Za-z0-9]{10,32})", RegexOptions.IgnoreCase);
        if (spMatch.Success)
        {
            string spType = spMatch.Groups[1].Value.ToLowerInvariant();
            string spId = spMatch.Groups[2].Value;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(12));
                string embedUrl = $"https://open.spotify.com/embed/{spType}/{spId}";
                string html = await SharedHttp.GetStringAsync(embedUrl, cts.Token);
                var nextMatch = Regex.Match(html, @"<script id=""__NEXT_DATA__""[^>]*>([\s\S]*?)</script>");
                if (nextMatch.Success)
                {
                    using var doc = JsonDocument.Parse(nextMatch.Groups[1].Value);
                    var entity = doc.RootElement.GetProperty("props").GetProperty("pageProps").GetProperty("state").GetProperty("data").GetProperty("entity");
                    if (entity.TryGetProperty("name", out var nEl)) playlistName = nEl.GetString() ?? playlistName;
                    if (entity.TryGetProperty("trackList", out var tArr) && tArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in tArr.EnumerateArray())
                        {
                            string tTitle = t.TryGetProperty("title", out var tt) ? (tt.GetString() ?? "") : "";
                            string tArtist = t.TryGetProperty("subtitle", out var ta) ? (ta.GetString() ?? "") : "";
                            if (!string.IsNullOrWhiteSpace(tTitle)) parsedTracks.Add((tArtist, tTitle));
                        }
                    }
                    sourceMode = "spotify_public_embed_zero_key";
                }
            }
            catch (Exception ex)
            {
                return new
                {
                    ok = false,
                    message = $"Could not fetch public Spotify embed ({ex.Message}). Fallback: paste 'Artist - Song' lines directly into the box to match offline against your local FLAC library!"
                };
            }
        }
        else
        {
            parsedTracks = ParseTrackListText(raw);
        }

        if (parsedTracks.Count == 0)
            return new { ok = false, message = "No tracks found. Make sure the Spotify playlist is Public, or paste 'Artist - Track' lines." };

        var localLib = _musicDl?.GetLocalLibrary(false) ?? new();
        static string Norm(string s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"[^a-z0-9]", "");

        var matches = new List<SpotifyTrackMatch>();
        int matchedCount = 0;
        foreach (var (artist, title) in parsedTracks)
        {
            string nTitle = Norm(title);
            string nArtist = Norm(artist);
            var hit = localLib.FirstOrDefault(lt =>
            {
                string ltTitle = Norm(lt.Title);
                if (string.IsNullOrEmpty(nTitle) || string.IsNullOrEmpty(ltTitle)) return false;
                bool titleOk = ltTitle == nTitle || (nTitle.Length >= 5 && (ltTitle.Contains(nTitle) || nTitle.Contains(ltTitle)));
                if (!titleOk) return false;
                if (string.IsNullOrEmpty(nArtist)) return true;
                string ltArt = Norm(lt.Artist);
                return ltArt.Contains(nArtist) || nArtist.Contains(ltArt);
            });
            if (hit != null) matchedCount++;
            string q = Uri.EscapeDataString($"{artist} {title}".Trim());
            matches.Add(new SpotifyTrackMatch(
                artist,
                title,
                hit != null,
                hit?.FilePath ?? "",
                hit?.Format ?? "",
                $"https://play.qobuz.com/search/tracks/{q}",
                $"https://music.youtube.com/search?q={q}"));
        }

        return new
        {
            ok = true,
            sourceMode,
            playlistName,
            totalTracks = matches.Count,
            matchedLocallyCount = matchedCount,
            missingCount = matches.Count - matchedCount,
            tracks = matches,
            message = $"Matched {matchedCount}/{matches.Count} track(s) in your local FLAC/MP3 library ({matches.Count - matchedCount} have 1-click Qobuz & YouTube Music fallbacks)."
        };
    }

    public object SaveMatchedSpotifyPlaylistToCollections(string playlistName, List<string> localPaths)
    {
        if (_musicDl == null) return new { ok = false, message = "Collections service unavailable." };
        string name = string.IsNullOrWhiteSpace(playlistName) ? $"Imported Playlist ({DateTime.Now:MMM dd})" : playlistName.Trim();
        var validPaths = (localPaths ?? new()).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (validPaths.Count == 0) return new { ok = false, message = "No locally matched tracks to save." };

        var localLib = _musicDl.GetLocalLibrary(false);
        var byPath = localLib.GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var colPayload = JsonSerializer.SerializeToElement(new { name, domain = "music", color = "emerald", description = $"Imported via Spotify/Playlist Bridge ({validPaths.Count} local tracks)" });
        var colRes = _musicDl.SaveCollection(colPayload);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(colRes, JsonOpts));
        string colId = doc.RootElement.TryGetProperty("collection", out var cEl) && cEl.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
        if (string.IsNullOrEmpty(colId)) return new { ok = false, message = "Could not create collection." };

        int added = 0;
        foreach (var fp in validPaths)
        {
            if (!byPath.TryGetValue(fp, out var tr)) continue;
            var addEl = JsonSerializer.SerializeToElement(new
            {
                collectionId = colId,
                action = "add",
                domain = "music",
                itemId = tr.Id,
                title = tr.Title,
                subtitle = $"{tr.Artist} — {tr.Album}",
                source = "local",
                queryOrPath = tr.FilePath,
                durationSec = tr.DurationSec
            });
            _musicDl.MutateCollectionItem(addEl);
            added++;
        }
        return new { ok = true, collectionId = colId, addedCount = added, message = $"Saved '{name}' with {added} local track(s) into Collections & Lists!" };
    }

    public async Task<object> QueueMissingSpotifyTracksAsync(string playlistName, List<string> queries, string quality = "flac")
    {
        if (_musicDl == null) return new { ok = false, message = "Universal Music Downloader unavailable." };
        var cleanQ = (queries ?? new()).Select(q => (q ?? "").Trim()).Where(q => q.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).Take(25).ToList();
        if (cleanQ.Count == 0) return new { ok = false, message = "No missing tracks to queue." };
        string alb = string.IsNullOrWhiteSpace(playlistName) ? "Imported Playlist" : playlistName.Trim();

        int queued = 0;
        string lastErr = "";
        foreach (var q in cleanQ)
        {
            var body = JsonSerializer.SerializeToElement(new
            {
                queryOrUrl = q,
                title = q,
                album = alb,
                quality = string.IsNullOrWhiteSpace(quality) ? "flac" : quality,
                isAlbum = false
            });
            var res = await _musicDl.StartDownloadAsync(body);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(res, JsonOpts));
            if (doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True)
                queued++;
            else if (doc.RootElement.TryGetProperty("message", out var mEl))
                lastErr = mEl.GetString() ?? lastErr;
        }
        return new
        {
            ok = queued > 0,
            queuedCount = queued,
            requestedCount = cleanQ.Count,
            message = queued > 0
                ? $"Queued {queued}/{cleanQ.Count} missing track(s) into Universal Music Downloader ({quality.ToUpperInvariant()})!"
                : $"Could not queue downloads: {lastErr}"
        };
    }

    // =========================================================================
    // 2. FREESOUND.ORG + 8 OFFLINE SYNTHESIZED SOUND-THEME STUDIO
    // =========================================================================
    public async Task<object> SearchFreesoundAsync(string query, CancellationToken ct = default)
    {
        string q = string.IsNullOrWhiteSpace(query) ? "achievement chime" : query.Trim();
        MediaBridgeAndDealsConfig cfg;
        lock (_lock) cfg = _cfg;

        if (cfg.FreesoundEnabled && !string.IsNullOrWhiteSpace(cfg.FreesoundApiKey))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                string url = $"https://freesound.org/apiv2/search/text/?query={Uri.EscapeDataString(q)}&filter=license:%22Creative%20Commons%200%22%20duration:[0.2%20TO%206]&fields=id,name,duration,username,license,previews&page_size=12&token={Uri.EscapeDataString(cfg.FreesoundApiKey.Trim())}";
                using var resp = await SharedHttp.GetAsync(url, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                    var hits = new List<object>();
                    if (doc.RootElement.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var r in arr.EnumerateArray())
                        {
                            string preview = "";
                            if (r.TryGetProperty("previews", out var pv) && pv.ValueKind == JsonValueKind.Object)
                            {
                                if (pv.TryGetProperty("preview-hq-mp3", out var hq)) preview = hq.GetString() ?? "";
                                else if (pv.TryGetProperty("preview-lq-mp3", out var lq)) preview = lq.GetString() ?? "";
                            }
                            hits.Add(new
                            {
                                id = r.TryGetProperty("id", out var idEl) ? idEl.ToString() : "",
                                name = r.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "",
                                durationSec = r.TryGetProperty("duration", out var dEl) && dEl.ValueKind == JsonValueKind.Number ? Math.Round(dEl.GetDouble(), 2) : 0,
                                author = r.TryGetProperty("username", out var uEl) ? (uEl.GetString() ?? "") : "",
                                previewUrl = preview,
                                license = "CC0"
                            });
                        }
                    }
                    return new { ok = true, offlineFallback = false, query = q, results = hits, message = $"Found {hits.Count} CC0 sound(s) on Freesound.org for '{q}'." };
                }
            }
            catch { }
        }

        // 100% Offline Built-In Multi-Harmonic Synthesizer Fallback!
        return new
        {
            ok = true,
            offlineFallback = true,
            query = q,
            results = OfflineSoundThemes.Select(t => new { id = t.Id, name = t.Name, durationSec = 0.9, author = "Built-In Offline Synth", previewUrl = "", license = "Built-In CC0", mood = t.Mood }).ToList(),
            message = cfg.FreesoundEnabled
                ? "Freesound API key missing or unreachable — showing all 8 built-in offline sound themes."
                : "Freesound cloud search is OFF — showing all 8 built-in 100% offline sound themes (enable Freesound + paste free API key anytime)."
        };
    }

    public async Task<object> DownloadFreesoundAndAssignAsync(string previewUrl, string name, string eventSlot, CancellationToken ct = default)
    {
        if (!Uri.TryCreate((previewUrl ?? "").Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || (!uri.Host.EndsWith("freesound.org", StringComparison.OrdinalIgnoreCase)))
            return new { ok = false, message = "Only https://*.freesound.org CC0 preview URLs are permitted." };

        string safeName = Regex.Replace(string.IsNullOrWhiteSpace(name) ? "sound" : name, @"[^A-Za-z0-9_-]", "_").Trim('_');
        if (safeName.Length > 40) safeName = safeName[..40];
        string ext = uri.AbsolutePath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? ".wav" : ".mp3";
        string dest = Path.Combine(_soundThemesDir, $"{safeName}{ext}");

        byte[] bytes = await SharedHttp.GetByteArrayAsync(uri, ct);
        if (bytes.Length == 0 || bytes.Length > 5_000_000)
            return new { ok = false, message = "Audio preview file size out of safe bounds (max 5 MB)." };
        await File.WriteAllBytesAsync(dest, bytes, ct);

        string slot = string.IsNullOrWhiteSpace(eventSlot) ? "achievement" : eventSlot.Trim().ToLowerInvariant();
        int curVol;
        lock (_lock)
        {
            _cfg.EventSoundOverrides[slot] = dest;
            if (slot == "achievement") _cfg.ActiveSoundTheme = dest;
            curVol = _cfg.EventSoundVolumePct;
            SaveConfig();
        }
        if (slot == "achievement" && _achPopups != null)
            ApplyThemeToAchievementPopups(dest, curVol);

        return new { ok = true, path = dest, slot, message = $"Saved '{Path.GetFileName(dest)}' and assigned to '{slot}' events!" };
    }

    public object PreviewAndApplySoundTheme(string styleOrPath, string eventSlot = "achievement", int volumePct = 70, bool apply = false)
    {
        string style = string.IsNullOrWhiteSpace(styleOrPath) ? "ps5" : styleOrPath.Trim();
        int vol = Math.Clamp(volumePct, 0, 100);
        if (apply)
        {
            lock (_lock)
            {
                _cfg.EventSoundOverrides[eventSlot] = style;
                _cfg.EventSoundVolumePct = vol;
                if (eventSlot == "achievement") _cfg.ActiveSoundTheme = style;
                SaveConfig();
            }
            if (eventSlot == "achievement") ApplyThemeToAchievementPopups(style, vol);
        }
        bool played = AchievementPopupOverlayService.PlaySoundStyleOrFile(style, vol);
        return new { ok = true, played, style, eventSlot, applied = apply, message = apply ? $"Applied '{style}' to '{eventSlot}' & played preview." : $"Played preview of '{style}'." };
    }

    public bool PlayConfiguredEventSound(string eventSlot)
    {
        if (AutoOptimizerAndNotificationsService.IsGlobalSilenceActiveStatic) return false;
        MediaBridgeAndDealsConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.AutoPlayEventSounds || cfg.EventSoundVolumePct <= 0) return false;
        string slot = string.IsNullOrWhiteSpace(eventSlot) ? "achievement" : eventSlot.Trim().ToLowerInvariant();
        string style = cfg.EventSoundOverrides.TryGetValue(slot, out var ov) && !string.IsNullOrWhiteSpace(ov)
            ? ov
            : cfg.ActiveSoundTheme;
        if (string.IsNullOrWhiteSpace(style) || style.Equals("silent", StringComparison.OrdinalIgnoreCase))
            return false;
        return AchievementPopupOverlayService.PlaySoundStyleOrFile(style, cfg.EventSoundVolumePct);
    }

    public object AssignLocalSoundFile(string filePath, string eventSlot = "achievement")
    {
        string src = (filePath ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
            return new { ok = false, message = "Selected audio file does not exist." };
        string ext = Path.GetExtension(src).ToLowerInvariant();
        if (ext is not (".wav" or ".mp3"))
            return new { ok = false, message = "Only .wav and .mp3 files are supported for sound themes." };
        var fi = new FileInfo(src);
        if (fi.Length == 0 || fi.Length > 15_000_000)
            return new { ok = false, message = "Sound file must be between 1 byte and 15 MB." };

        string safeName = Regex.Replace(Path.GetFileNameWithoutExtension(src), @"[^A-Za-z0-9_-]", "_").Trim('_');
        if (string.IsNullOrEmpty(safeName)) safeName = "custom_sound";
        if (safeName.Length > 48) safeName = safeName[..48];
        string dest = Path.Combine(_soundThemesDir, $"{safeName}{ext}");
        if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            File.Copy(src, dest, overwrite: true);

        string slot = string.IsNullOrWhiteSpace(eventSlot) ? "achievement" : eventSlot.Trim().ToLowerInvariant();
        int curVol;
        lock (_lock)
        {
            _cfg.EventSoundOverrides[slot] = dest;
            if (slot == "achievement") _cfg.ActiveSoundTheme = dest;
            curVol = _cfg.EventSoundVolumePct;
            SaveConfig();
        }
        if (slot == "achievement") ApplyThemeToAchievementPopups(dest, curVol);
        AchievementPopupOverlayService.PlaySoundStyleOrFile(dest, curVol);
        return new { ok = true, path = dest, slot, message = $"Assigned local sound '{Path.GetFileName(dest)}' to '{slot}' events!" };
    }

    public object ApplySoundThemeBulk(string action, string? style = null)
    {
        string act = (action ?? "").Trim().ToLowerInvariant();
        string[] allSlots = { "achievement", "download_complete", "friend_online", "thermal_alert", "scene_switch" };
        string? syncStyle = null;
        int? syncVol = null;
        string? msg = null;
        lock (_lock)
        {
            if (act == "apply_all")
            {
                string st = string.IsNullOrWhiteSpace(style) ? "ps5" : style.Trim();
                foreach (var sl in allSlots) _cfg.EventSoundOverrides[sl] = st;
                _cfg.ActiveSoundTheme = st;
                SaveConfig();
                syncStyle = st;
                syncVol = _cfg.EventSoundVolumePct;
                msg = $"Applied '{st}' to all 5 event sound slots!";
            }
            else if (act == "mute_all")
            {
                foreach (var sl in allSlots) _cfg.EventSoundOverrides[sl] = "silent";
                _cfg.ActiveSoundTheme = "silent";
                SaveConfig();
                syncStyle = "silent";
                syncVol = _cfg.EventSoundVolumePct;
                msg = "Muted all 5 event sound slots!";
            }
            else if (act == "reset_all")
            {
                _cfg.EventSoundOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["achievement"] = "ps5",
                    ["download_complete"] = "xbox",
                    ["friend_online"] = "zen_bell",
                    ["thermal_alert"] = "scifi_holo",
                    ["scene_switch"] = "arcade"
                };
                _cfg.ActiveSoundTheme = "ps5";
                _cfg.EventSoundVolumePct = 65;
                SaveConfig();
                syncStyle = "ps5";
                syncVol = 65;
                msg = "Reset all 5 event sounds back to built-in defaults!";
            }
        }
        if (syncStyle != null)
        {
            ApplyThemeToAchievementPopups(syncStyle, syncVol);
            return new { ok = true, config = GetConfigState(), message = msg };
        }
        return new { ok = false, message = $"Unknown sound bulk action '{act}'." };
    }

    public object DeleteCustomSoundFile(string fileName)
    {
        string leaf = Path.GetFileName((fileName ?? "").Trim());
        if (string.IsNullOrWhiteSpace(leaf)) return new { ok = false, message = "fileName required." };
        string full = Path.Combine(_soundThemesDir, leaf);
        if (!File.Exists(full)) return new { ok = false, message = $"Custom sound '{leaf}' not found." };
        try
        {
            File.Delete(full);
            lock (_lock)
            {
                foreach (var key in _cfg.EventSoundOverrides.Keys.ToList())
                {
                    if (_cfg.EventSoundOverrides[key].Equals(full, StringComparison.OrdinalIgnoreCase))
                        _cfg.EventSoundOverrides[key] = "ps5";
                }
                SaveConfig();
            }
            return new { ok = true, deleted = leaf, config = GetConfigState(), message = $"Deleted custom sound file '{leaf}'." };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
    }

    private void ApplyThemeToAchievementPopups(string styleOrPath, int? volumePct = null)
    {
        try
        {
            if (_achPopups == null) return;
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(_achPopups.GetState(), JsonOpts));
            if (doc.RootElement.TryGetProperty("config", out var cfgEl))
            {
                var cur = JsonSerializer.Deserialize<AchievementPopupConfig>(cfgEl.GetRawText(), JsonOpts) ?? new();
                cur.SoundStyle = styleOrPath;
                if (volumePct.HasValue) cur.VolumePct = Math.Clamp(volumePct.Value, 0, 100);
                _achPopups.UpdateConfig(cur);
            }
        }
        catch { }
    }

    public void SyncFromAchievementPopupConfig(string soundStyle, int volumePct)
    {
        lock (_lock)
        {
            bool changed = false;
            if (!string.IsNullOrWhiteSpace(soundStyle) && !string.Equals(_cfg.ActiveSoundTheme, soundStyle, StringComparison.OrdinalIgnoreCase))
            {
                _cfg.ActiveSoundTheme = soundStyle;
                _cfg.EventSoundOverrides["achievement"] = soundStyle;
                changed = true;
            }
            int v = Math.Clamp(volumePct, 0, 100);
            if (_cfg.EventSoundVolumePct != v)
            {
                _cfg.EventSoundVolumePct = v;
                changed = true;
            }
            if (changed) SaveConfig();
        }
    }

    // =========================================================================
    // 3. FREE GAMES, MULTI-ACCOUNT STEAM WISHLIST & HISTORICAL-LOW DEAL RADAR
    // =========================================================================
    public async Task<object> GetDealsAndFreebiesRadarAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        MediaBridgeAndDealsConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.DealsRadarEnabled)
            return new { ok = true, disabled = true, freebies = Array.Empty<object>(), wishlistDeals = Array.Empty<object>(), message = "Free Games & Deal Radar is toggled OFF." };

        // Return fresh <20 min cache unless forceRefresh
        if (!forceRefresh && File.Exists(_dealsCachePath) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(_dealsCachePath)).TotalMinutes < 20)
        {
            try
            {
                using var cached = JsonDocument.Parse(File.ReadAllText(_dealsCachePath));
                return JsonSerializer.Deserialize<object>(cached.RootElement.GetRawText())!;
            }
            catch { }
        }

        var ownedNorm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ownedSourceByNorm = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var g in _tasteSpace?.GetEnrichedGames(false) ?? new())
            {
                string gName = g["name"]?.ToString() ?? "";
                string gSrc = g["source"]?.ToString() ?? "Library";
                string nk = Regex.Replace(gName.ToLowerInvariant(), @"[^a-z0-9]", "");
                if (nk.Length >= 3)
                {
                    ownedNorm.Add(nk);
                    ownedSourceByNorm.TryAdd(nk, gSrc);
                }
            }
        }
        catch { }

        var freebies = new List<FreebieItem>();
        var wishlistDeals = new List<WishlistDealItem>();
        var feedErrors = new List<string>();

        // 1) Epic Games Store Official Weekly Freebies API (100% Free, Zero Key!)
        if (cfg.EnableEpicFreebies)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                string storeCc = UserCustomizationAndRulesService.EffectiveStoreCountryStatic;
                string epicJson = await SharedHttp.GetStringAsync($"https://store-site-backend-static-ipv4.ak.epicgames.com/freeGamesPromotions?locale=en-US&country={storeCc}&allowCountries={storeCc}", cts.Token);
                using var doc = JsonDocument.Parse(epicJson);
                var elems = doc.RootElement.GetProperty("data").GetProperty("Catalog").GetProperty("searchStore").GetProperty("elements");
                foreach (var el in elems.EnumerateArray())
                {
                    string title = el.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    string desc = el.TryGetProperty("description", out var dEl) ? (dEl.GetString() ?? "") : "";
                    string slug = el.TryGetProperty("productSlug", out var sEl) ? (sEl.GetString() ?? "") : "";
                    if (string.IsNullOrEmpty(slug) && el.TryGetProperty("catalogNs", out var cns) && cns.TryGetProperty("mappings", out var maps) && maps.ValueKind == JsonValueKind.Array && maps.GetArrayLength() > 0)
                        slug = maps[0].TryGetProperty("pageSlug", out var ps) ? (ps.GetString() ?? "") : "";
                    string img = "";
                    if (el.TryGetProperty("keyImages", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var ki in imgs.EnumerateArray())
                        {
                            if (ki.TryGetProperty("url", out var u)) { img = u.GetString() ?? ""; break; }
                        }
                    }

                    bool isFreeNow = false;
                    bool isUpcoming = false;
                    string endsAt = "";
                    if (el.TryGetProperty("promotions", out var pr) && pr.ValueKind == JsonValueKind.Object)
                    {
                        if (pr.TryGetProperty("promotionalOffers", out var po) && po.ValueKind == JsonValueKind.Array && po.GetArrayLength() > 0)
                        {
                            var offers = po[0].GetProperty("promotionalOffers");
                            if (offers.ValueKind == JsonValueKind.Array && offers.GetArrayLength() > 0)
                            {
                                var o0 = offers[0];
                                int disc = o0.TryGetProperty("discountSetting", out var ds) && ds.TryGetProperty("discountPercentage", out var dp) ? dp.GetInt32() : 100;
                                if (disc == 0) { isFreeNow = true; endsAt = o0.TryGetProperty("endDate", out var ed) ? (ed.GetString() ?? "") : ""; }
                            }
                        }
                        if (!isFreeNow && pr.TryGetProperty("upcomingPromotionalOffers", out var upo) && upo.ValueKind == JsonValueKind.Array && upo.GetArrayLength() > 0)
                        {
                            var offers = upo[0].GetProperty("promotionalOffers");
                            if (offers.ValueKind == JsonValueKind.Array && offers.GetArrayLength() > 0)
                            {
                                isUpcoming = true;
                                endsAt = offers[0].TryGetProperty("startDate", out var sd) ? (sd.GetString() ?? "") : "";
                            }
                        }
                    }

                    if (!isFreeNow && !isUpcoming) continue;
                    string nk = Regex.Replace(title.ToLowerInvariant(), @"[^a-z0-9]", "");
                    string claimUrl = !string.IsNullOrEmpty(slug) ? $"https://store.epicgames.com/en-US/p/{slug.TrimStart('/')}" : "https://store.epicgames.com/en-US/free-games";
                    freebies.Add(new FreebieItem("epic_" + nk, "Epic Games", title, isFreeNow ? "free_now" : "upcoming", endsAt, claimUrl, img, desc, ownedNorm.Contains(nk)));
                }
            }
            catch (Exception ex) { feedErrors.Add($"Epic: {ex.Message}"); }
        }

        // 2) GamerPower Free PC/Steam/GOG/Prime Giveaways (100% Free, Zero Key!)
        if (cfg.EnableGamerPowerFreebies)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                string gpJson = await SharedHttp.GetStringAsync("https://www.gamerpower.com/api/giveaways?platform=pc&type=game&sort-by=popularity", cts.Token);
                using var doc = JsonDocument.Parse(gpJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var g in doc.RootElement.EnumerateArray().Take(14))
                    {
                        string title = g.TryGetProperty("title", out var tEl) ? (g.GetString() ?? "") : "";
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        string nk = Regex.Replace(title.ToLowerInvariant(), @"[^a-z0-9]", "");
                        if (freebies.Any(f => f.Title.Equals(title, StringComparison.OrdinalIgnoreCase))) continue;
                        string plats = g.TryGetProperty("platforms", out var pEl) ? (pEl.GetString() ?? "PC") : "PC";
                        string url = g.TryGetProperty("open_giveaway_url", out var uEl) ? (uEl.GetString() ?? "") : "";
                        string img = g.TryGetProperty("thumbnail", out var iEl) ? (iEl.GetString() ?? "") : "";
                        string ends = g.TryGetProperty("end_date", out var eEl) ? (eEl.GetString() ?? "") : "";
                        string desc = g.TryGetProperty("description", out var dEl) ? (dEl.GetString() ?? "") : "";
                        freebies.Add(new FreebieItem("gp_" + nk, plats, title, "free_now", ends, url, img, desc, ownedNorm.Contains(nk)));
                    }
                }
            }
            catch (Exception ex) { feedErrors.Add($"GamerPower: {ex.Message}"); }
        }

        // 3) Multi-Account Steam Wishlist + CheapShark / IsThereAnyDeal Historical-Low Deals
        if (cfg.EnableSteamWishlist)
        {
            var steamTargets = _householdProfiles?.GetConfiguredWishlistSteamIds() ?? new();
            if (!string.IsNullOrWhiteSpace(cfg.CustomSteamIdsCsv))
            {
                foreach (var rawId in cfg.CustomSteamIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    string cleanId = rawId.Trim();
                    string? resolved64 = await ResolveSteamVanityToId64Async(cleanId, ct);
                    if (!string.IsNullOrEmpty(resolved64) && !steamTargets.Any(x => x.SteamId64 == resolved64))
                        steamTargets.Add((cleanId, resolved64));
                }
            }

            var wishApps = new List<(string AppId, string Owner)>();
            foreach (var (owner, sid) in steamTargets.Take(4))
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(8));
                    string wlJson = await SharedHttp.GetStringAsync($"https://api.steampowered.com/IWishlistService/GetWishlist/v1/?steamid={sid}", cts.Token);
                    using var doc = JsonDocument.Parse(wlJson);
                    if (doc.RootElement.TryGetProperty("response", out var resp)
                        && resp.TryGetProperty("items", out var items)
                        && items.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var it in items.EnumerateArray().Take(15))
                        {
                            if (it.TryGetProperty("appid", out var aid))
                            {
                                string aStr = aid.ToString();
                                if (!wishApps.Any(w => w.AppId == aStr))
                                    wishApps.Add((aStr, owner));
                            }
                        }
                    }
                }
                catch (Exception ex) { feedErrors.Add($"SteamWishlist({owner}): {ex.Message}"); }
            }

            // Also merge manual Watchlist entries from Steam Parity's deal-watchlist.json so both radars share one unified watchlist!
            try
            {
                string wlPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "deal-watchlist.json");
                if (File.Exists(wlPath))
                {
                    using var wlDoc = JsonDocument.Parse(File.ReadAllText(wlPath));
                    if (wlDoc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var w in wlDoc.RootElement.EnumerateArray())
                        {
                            string aid = w.TryGetProperty("steamAppId", out var sa) ? (sa.GetString() ?? "") : (w.TryGetProperty("SteamAppId", out var sa2) ? (sa2.GetString() ?? "") : "");
                            if (!string.IsNullOrWhiteSpace(aid) && !wishApps.Any(x => x.AppId == aid))
                                wishApps.Add((aid, "Watchlist"));
                        }
                    }
                }
            }
            catch { }

            if ((cfg.EnableCheapSharkDeals || (cfg.EnableItadHistoricalLows && !string.IsNullOrWhiteSpace(cfg.ItadApiKey))) && wishApps.Count > 0)
            {
                foreach (var (appId, owner) in wishApps.Take(12))
                {
                    try
                    {
                        double? itadLow = null;
                        double? itadCur = null;
                        if (cfg.EnableItadHistoricalLows && !string.IsNullOrWhiteSpace(cfg.ItadApiKey))
                        {
                            var itad = await TryFetchItadPriceAndLowAsync(appId, cfg.ItadApiKey, ct);
                            itadLow = itad.historicalLow;
                            itadCur = itad.currentPrice;
                        }

                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        cts.CancelAfter(TimeSpan.FromSeconds(6));
                        string csJson = await SharedHttp.GetStringAsync($"https://www.cheapshark.com/api/1.0/deals?steamAppID={appId}&pageSize=1", cts.Token);
                        using var doc = JsonDocument.Parse(csJson);
                        if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                        {
                            var d0 = doc.RootElement[0];
                            string title = d0.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? $"App {appId}") : $"App {appId}";
                            double.TryParse(d0.TryGetProperty("salePrice", out var sp) ? sp.GetString() : "0", System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double sale);
                            double.TryParse(d0.TryGetProperty("normalPrice", out var np) ? np.GetString() : "0", System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double normal);
                            double.TryParse(d0.TryGetProperty("savings", out var sv) ? sv.GetString() : "0", System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double sav);
                            string dealId = d0.TryGetProperty("dealID", out var di) ? (di.GetString() ?? "") : "";
                            string nk = Regex.Replace(title.ToLowerInvariant(), @"[^a-z0-9]", "");
                            bool ownedElsewhere = ownedSourceByNorm.TryGetValue(nk, out var srcName);
                            int matchPct = d0.TryGetProperty("steamRatingPercent", out var sr) && int.TryParse(sr.GetString(), out int srInt) && srInt > 0 ? srInt : 80;
                            double effCur = itadCur ?? sale;
                            double effLow = itadLow ?? Math.Min(effCur, sale);
                            wishlistDeals.Add(new WishlistDealItem(
                                appId,
                                title,
                                owner,
                                Math.Round(effCur, 2),
                                Math.Round(normal, 2),
                                (int)Math.Round(sav),
                                Math.Round(effLow, 2),
                                string.IsNullOrEmpty(dealId) ? $"https://store.steampowered.com/app/{appId}/" : $"https://www.cheapshark.com/redirect?dealID={dealId}",
                                ownedElsewhere,
                                ownedElsewhere ? $"Already owned ({srcName})!" : "",
                                matchPct));
                        }
                    }
                    catch { }
                }
            }
        }

        // If ALL online feeds failed and we have an offline cache, return the offline cache cleanly!
        if (freebies.Count == 0 && wishlistDeals.Count == 0 && feedErrors.Count > 0 && File.Exists(_dealsCachePath))
        {
            try
            {
                using var cached = JsonDocument.Parse(File.ReadAllText(_dealsCachePath));
                return new
                {
                    ok = true,
                    fromOfflineCache = true,
                    feedErrors,
                    cached = JsonSerializer.Deserialize<object>(cached.RootElement.GetRawText()),
                    message = "Live deal feeds unreachable — showing cached offline Freebies & Wishlist Radar."
                };
            }
            catch { }
        }

        var payload = new
        {
            ok = true,
            fromOfflineCache = false,
            updatedAtUtc = DateTime.UtcNow.ToString("O"),
            freebiesCount = freebies.Count,
            wishlistDealsCount = wishlistDeals.Count,
            freebies,
            wishlistDeals = wishlistDeals.OrderByDescending(w => w.DiscountPct).ThenByDescending(w => w.TasteMatchPct).ToList(),
            feedErrors,
            message = $"Loaded {freebies.Count} free game(s) & {wishlistDeals.Count} wishlist deal(s)."
        };

        try { File.WriteAllText(_dealsCachePath, JsonSerializer.Serialize(payload, JsonOpts), new UTF8Encoding(false)); } catch { }
        return payload;
    }

    public static string? ExtractSteamId64FromProfileXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        var m = Regex.Match(xml, @"<steamID64>\s*(\d{17})\s*</steamID64>", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static async Task<string?> ResolveSteamVanityToId64Async(string vanityOrId, CancellationToken ct)
    {
        string clean = (vanityOrId ?? "").Trim().Trim('/');
        if (string.IsNullOrWhiteSpace(clean)) return null;
        if (Regex.IsMatch(clean, @"^\d{17}$")) return clean;
        // Strip full steamcommunity.com/id/<vanity> URL if pasted
        var urlM = Regex.Match(clean, @"steamcommunity\.com/(?:id|profiles)/([^/?#]+)", RegexOptions.IgnoreCase);
        if (urlM.Success)
        {
            clean = urlM.Groups[1].Value;
            if (Regex.IsMatch(clean, @"^\d{17}$")) return clean;
        }
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));
            string xml = await SharedHttp.GetStringAsync($"https://steamcommunity.com/id/{Uri.EscapeDataString(clean)}/?xml=1", cts.Token);
            return ExtractSteamId64FromProfileXml(xml);
        }
        catch { return null; }
    }

    private static async Task<(double? currentPrice, double? historicalLow)> TryFetchItadPriceAndLowAsync(string appId, string apiKey, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));
            string lookupJson = await SharedHttp.GetStringAsync(
                $"https://api.isthereanydeal.com/games/lookup/v1?key={Uri.EscapeDataString(apiKey.Trim())}&appid={Uri.EscapeDataString(appId)}",
                cts.Token);
            using var ldoc = JsonDocument.Parse(lookupJson);
            if (!ldoc.RootElement.TryGetProperty("game", out var gEl) || !gEl.TryGetProperty("id", out var idEl))
                return (null, null);
            string itadId = idEl.GetString() ?? "";
            if (string.IsNullOrEmpty(itadId)) return (null, null);

            string itadCc = UserCustomizationAndRulesService.EffectiveStoreCountryStatic;
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"https://api.isthereanydeal.com/games/prices/v3?key={Uri.EscapeDataString(apiKey.Trim())}&country={itadCc}&nondeals=true")
            {
                Content = new StringContent(JsonSerializer.Serialize(new[] { itadId }), Encoding.UTF8, "application/json")
            };
            using var resp = await SharedHttp.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) return (null, null);
            using var pdoc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
            if (pdoc.RootElement.ValueKind != JsonValueKind.Array || pdoc.RootElement.GetArrayLength() == 0)
                return (null, null);
            var item = pdoc.RootElement[0];
            double? low = null;
            double? cur = null;
            if (item.TryGetProperty("historyLow", out var hl) && hl.TryGetProperty("all", out var all) && all.TryGetProperty("amount", out var am) && am.ValueKind == JsonValueKind.Number)
                low = am.GetDouble();
            if (item.TryGetProperty("deals", out var deals) && deals.ValueKind == JsonValueKind.Array && deals.GetArrayLength() > 0)
            {
                var d0 = deals[0];
                if (d0.TryGetProperty("price", out var pr) && pr.TryGetProperty("amount", out var pam) && pam.ValueKind == JsonValueKind.Number)
                    cur = pam.GetDouble();
            }
            return (cur, low);
        }
        catch { return (null, null); }
    }

    public void StartFreebiesAutoWatcher(bool disabled, Action<string, string>? onNewFreebiesFound = null)
    {
        if (disabled) return;
        _freebieWatcherCts?.Cancel();
        _freebieWatcherCts = new CancellationTokenSource();
        var token = _freebieWatcherCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(45), token);
                while (!token.IsCancellationRequested)
                {
                    MediaBridgeAndDealsConfig cfg;
                    lock (_lock) cfg = _cfg;
                    int waitHrs = Math.Clamp(cfg.AutoCheckIntervalHours, 1, 72);
                    if (cfg.DealsRadarEnabled && cfg.AutoCheckFreebiesEnabled)
                    {
                        try
                        {
                            var res = await GetDealsAndFreebiesRadarAsync(forceRefresh: true, ct: token);
                            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(res, JsonOpts));
                            if (cfg.NotifyOnNewFreebies && doc.RootElement.TryGetProperty("freebies", out var fArr) && fArr.ValueKind == JsonValueKind.Array)
                            {
                                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                if (File.Exists(_seenFreebiesPath))
                                {
                                    foreach (var s in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_seenFreebiesPath)) ?? new())
                                        seen.Add(s);
                                }
                                var fresh = new List<string>();
                                foreach (var f in fArr.EnumerateArray())
                                {
                                    string fid = f.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
                                    string st = f.TryGetProperty("status", out var stEl) ? (stEl.GetString() ?? "") : "";
                                    string t = f.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
                                    if (st == "free_now" && !string.IsNullOrEmpty(fid) && seen.Add(fid))
                                        fresh.Add(t);
                                }
                                File.WriteAllText(_seenFreebiesPath, JsonSerializer.Serialize(seen.TakeLast(200).ToList()), new UTF8Encoding(false));
                                if (fresh.Count > 0)
                                    onNewFreebiesFound?.Invoke($"{fresh.Count} New Free Game(s) Available!", string.Join(", ", fresh.Take(4)));
                            }
                        }
                        catch { }
                    }
                    await Task.Delay(TimeSpan.FromHours(waitHrs), token);
                }
            }
            catch (OperationCanceledException) { }
        }, token);
    }
}
