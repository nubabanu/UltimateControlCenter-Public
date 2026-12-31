using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class LearnedSignalItem
{
    public string Category { get; set; } = ""; // genre | director | cast | keyword | country | language | studio | decade | runtime | note_cue
    public string Value { get; set; } = "";
    public double CoupleDelta { get; set; }
    public double WifeDelta { get; set; }
    public double HusbandDelta { get; set; }
    public double AvgScore { get; set; }
    public int Count { get; set; }
}

public sealed class CoupleTasteModelV2
{
    public string UpdatedAt { get; set; } = "";
    public int TrainedFilmsCount { get; set; }
    public int TrainedTvCount { get; set; }
    public int TrainedGamesCount { get; set; }
    public int TrainedMusicCount { get; set; }
    public int RatedCount { get; set; }
    public int NotesCount { get; set; }
    public int NoteSentimentPos { get; set; }
    public int NoteSentimentNeg { get; set; }
    public Dictionary<string, LearnedSignalItem> Signals { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class CoupleTasteEngineV2
{
    private readonly ProcessRunner _runner;
    private CinemaAndSystemService? _cinema;
    private TvSeriesService? _tv;
    private TasteDiscoveryAndSpaceService? _taste;
    private MetadataEnrichmentService? _meta;
    private GamesCoopAndOverlaysService? _games;

    public void AttachGames(GamesCoopAndOverlaysService games)
    {
        _games = games;
        LoadModel();
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            try { Recompute(); } catch { }
        });
    }

    private readonly Lock _lock = new();
    private CoupleTasteModelV2 _model = new();
    private bool _loaded;
    private readonly string _modelPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "couple-taste-model-v2.json");

    // Empirical Bayes shrinkage strength & temporal half-life (~18 months)
    private const double PriorMean = 6.8;
    private const double PriorStrength = 2.0;
    private const double HalfLifeDays = 540.0;
    private const double DisagreementPenalty = 0.35;

    private static readonly string[] PositiveNoteWords =
    {
        "masterpiece", "amazing", "brilliant", "loved", "love", "favorite", "favourite",
        "best", "incredible", "great", "perfect", "awesome", "phenomenal", "stunner",
        "stunning", "moving", "emotional", "unforgettable", "rewatch", "gem", "classic",
        "genial", "wunderbar", "großartig", "grossartig", "meisterwerk", "super",
        "fantastisch", "lieblings", "perfekt", "toll", "stark", "packend", "fesselnd"
    };

    private static readonly string[] NegativeNoteWords =
    {
        "boring", "bored", "slow", "dragged", "dragging", "hate", "hated", "awful",
        "terrible", "worst", "bad", "stupid", "dumb", "annoying", "disappointing",
        "disappointed", "skip", "mess", "pretentious", "overrated", "forgettable",
        "fell asleep", "turned off", "dropped", "abandon", "langweilig", "schlecht",
        "zu lang", "enttäuschend", "nervig", "furchtbar", "schwach", "abgebrochen", "eingeschlafen"
    };

    private static readonly string[] Negators =
    {
        "not", "no", "never", "hardly", "wasnt", "wasn't", "isnt", "isn't", "didnt", "didn't",
        "nicht", "nie", "kein", "keine"
    };

    private static readonly string[] VibeCues =
    {
        "twist", "ending", "soundtrack", "score", "music", "cinematography", "visuals",
        "acting", "dialogue", "funny", "hilarious", "scary", "jumpscare", "dark",
        "cozy", "wholesome", "slow", "pacing", "atmospheric", "intense", "mystery",
        "spannend", "humor", "kamera", "musik", "ende", "atmosphäre"
    };

    public CoupleTasteEngineV2(ProcessRunner runner)
    {
        _runner = runner;
    }

    public void AttachServices(
        CinemaAndSystemService cinema,
        TvSeriesService tv,
        TasteDiscoveryAndSpaceService taste,
        MetadataEnrichmentService meta)
    {
        _cinema = cinema;
        _tv = tv;
        _taste = taste;
        _meta = meta;
        LoadModel();
    }

    private void LoadModel()
    {
        lock (_lock)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (File.Exists(_modelPath))
                {
                    var m = JsonSerializer.Deserialize<CoupleTasteModelV2>(File.ReadAllText(_modelPath));
                    if (m != null)
                    {
                        m.Signals ??= new(StringComparer.OrdinalIgnoreCase);
                        _model = m;
                    }
                }
            }
            catch { _model = new(); }
        }
    }

    private void SaveModelLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_modelPath)!);
            File.WriteAllText(_modelPath, JsonSerializer.Serialize(_model, UccJson.Indented), new UTF8Encoding(false));
        }
        catch { }
    }

    private static string SignalKey(string category, string value) =>
        $"{category.ToLowerInvariant()}:{value.Trim().ToLowerInvariant()}";

    public static string RuntimeBucket(int runtimeMin)
    {
        if (runtimeMin <= 0) return "";
        if (runtimeMin < 95) return "Short (<95m)";
        if (runtimeMin <= 130) return "Standard (95-130m)";
        if (runtimeMin <= 165) return "Long (130-165m)";
        return "Epic (165m+)";
    }

    public static string DecadeBucket(string? year)
    {
        if (!int.TryParse(year, out int yr) || yr < 1920 || yr > 2035) return "";
        return $"{(yr / 10) * 10}s";
    }

    public static (double SentimentDelta, string Label, List<string> Cues) AnalyzeNoteSentiment(string? note)
    {
        var cues = new List<string>();
        if (string.IsNullOrWhiteSpace(note)) return (0, "neutral", cues);

        string clean = note.ToLowerInvariant();
        double score = 0;

        // Multi-word negative phrases
        foreach (var phrase in new[] { "too long", "fell asleep", "turned off", "zu lang" })
        {
            if (clean.Contains(phrase, StringComparison.Ordinal))
            {
                score -= 1.8;
                cues.Add(phrase);
            }
        }

        var tokens = Regex.Matches(clean, @"[a-zäöüß']+").Select(m => m.Value).ToList();
        for (int i = 0; i < tokens.Count; i++)
        {
            string tok = tokens[i];
            bool negated = (i > 0 && Negators.Contains(tokens[i - 1])) || (i > 1 && Negators.Contains(tokens[i - 2]));

            if (PositiveNoteWords.Contains(tok))
            {
                score += negated ? -1.1 : 1.3;
                cues.Add(negated ? $"not {tok}" : tok);
            }
            else if (NegativeNoteWords.Contains(tok))
            {
                score += negated ? 0.9 : -1.5;
                cues.Add(negated ? $"not {tok}" : tok);
            }
            else if (VibeCues.Contains(tok) && !cues.Contains(tok, StringComparer.OrdinalIgnoreCase))
            {
                cues.Add(tok);
            }
        }

        score = Math.Clamp(score, -2.5, 2.5);
        string lbl = score >= 0.6 ? "positive" : (score <= -0.6 ? "negative" : "neutral");
        return (Math.Round(score, 2), lbl, cues.Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList());
    }

    private static double RecencyWeight(long unixTs)
    {
        if (unixTs <= 100000) return 0.85;
        double ageDays = Math.Max(0, (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - unixTs) / 86400.0);
        return Math.Clamp(Math.Pow(0.5, ageDays / HalfLifeDays), 0.25, 1.0);
    }

    private static double CategoryScale(string category) => category switch
    {
        "director" => 3.2,
        "genre" => 2.6,
        "keyword" => 2.0,
        "country" => 2.0,
        "language" => 1.8,
        "cast" => 1.9,
        "studio" => 1.7,
        "decade" => 1.5,
        "runtime" => 1.4,
        "note_cue" => 2.2,
        "game_genre" => 2.4,
        "game_tag" => 1.9,
        "game_dev" => 2.6,
        "game_engine" => 1.4,
        "music_genre" => 2.2,
        "music_artist" => 2.4,
        "music_mood" => 2.0,
        "music_key" => 1.5,
        "music_tempo" => 1.6,
        _ => 1.5
    };

    private static List<string> ReadStrList(JsonObject? obj, string prop, int max)
    {
        if (obj?[prop] is not JsonArray arr) return new List<string>();
        var list = new List<string>(Math.Min(arr.Count, max));
        foreach (var n in arr)
        {
            string v = (n?.GetValue<string>() ?? "").Trim();
            if (!string.IsNullOrEmpty(v)) list.Add(v);
            if (list.Count >= max) break;
        }
        return list;
    }

    private sealed class Accum
    {
        public string Category = "";
        public string Value = "";
        public double WeightSum;
        public double CoupleSum;
        public double WifeSum;
        public double WifeWeight;
        public double HusSum;
        public double HusWeight;
        public double RawScoreSum;
        public int RawScoreCount;
        public int Count;
    }

    public CoupleTasteModelV2 Recompute()
    {
        LoadModel();
        if (_cinema == null || _taste == null) return _model;

        var accums = new Dictionary<string, Accum>(StringComparer.OrdinalIgnoreCase);
        void AddObs(string cat, string val, double coupleDelta, double? wifeDelta, double? husDelta, double rawScore, double w)
        {
            string v = (val ?? "").Trim();
            if (v.Length < 2) return;
            string k = SignalKey(cat, v);
            if (!accums.TryGetValue(k, out var a))
            {
                a = new Accum { Category = cat, Value = v };
                accums[k] = a;
            }
            a.WeightSum += w;
            a.CoupleSum += coupleDelta * w;
            if (wifeDelta.HasValue) { a.WifeSum += wifeDelta.Value * w; a.WifeWeight += w; }
            if (husDelta.HasValue) { a.HusSum += husDelta.Value * w; a.HusWeight += w; }
            if (rawScore > 0) { a.RawScoreSum += rawScore; a.RawScoreCount++; }
            a.Count++;
        }

        void FeedItem(
            string year, int runtimeMin,
            List<string> genres, List<string> directors, List<string> cast, List<string> keywords,
            List<string> countries, List<string> languages, List<string> studios,
            int wifeScore, int husScore, string watchStatus, string? manualRating,
            string? note, long lastTs, double resumePct)
        {
            var (noteDelta, _, noteCues) = AnalyzeNoteSentiment(note);
            bool hasScore = wifeScore > 0 || husScore > 0;
            bool isStaleAbandoned = watchStatus == "in_progress"
                && resumePct > 0 && resumePct < 40
                && lastTs > 100000
                && (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - lastTs) > 21 * 86400;

            bool hasSignal = hasScore || watchStatus == "finished" || manualRating is "love" or "like" or "dislike" || Math.Abs(noteDelta) > 0.1 || isStaleAbandoned;
            if (!hasSignal) return;

            double coupleDelta = 0;
            double? wifeDelta = null;
            double? husDelta = null;
            double rawCouple = 0;

            if (wifeScore > 0 && husScore > 0)
            {
                double mean = (wifeScore + husScore) / 2.0;
                double pen = DisagreementPenalty * Math.Abs(wifeScore - husScore);
                rawCouple = Math.Max(1.0, mean - pen);
                coupleDelta = (mean - pen) - PriorMean;
                wifeDelta = wifeScore - PriorMean;
                husDelta = husScore - PriorMean;
            }
            else if (wifeScore > 0)
            {
                rawCouple = wifeScore;
                coupleDelta = wifeScore - PriorMean;
                wifeDelta = wifeScore - PriorMean;
            }
            else if (husScore > 0)
            {
                rawCouple = husScore;
                coupleDelta = husScore - PriorMean;
                husDelta = husScore - PriorMean;
            }
            else if (manualRating == "love") { rawCouple = 9.5; coupleDelta = 2.7; }
            else if (manualRating == "like") { rawCouple = 8.2; coupleDelta = 1.4; }
            else if (manualRating == "dislike") { rawCouple = 3.5; coupleDelta = -3.3; }
            else if (watchStatus == "finished") { rawCouple = 7.5; coupleDelta = 0.7; }
            else if (isStaleAbandoned) { rawCouple = 5.0; coupleDelta = -1.2; }

            coupleDelta = Math.Clamp(coupleDelta + (noteDelta * 0.45), -4.5, 4.5);
            double w = RecencyWeight(lastTs);

            foreach (var g in genres.Distinct(StringComparer.OrdinalIgnoreCase)) AddObs("genre", g, coupleDelta, wifeDelta, husDelta, rawCouple, w);
            foreach (var d in directors.Distinct(StringComparer.OrdinalIgnoreCase)) AddObs("director", d, coupleDelta, wifeDelta, husDelta, rawCouple, w);
            foreach (var c in cast.Distinct(StringComparer.OrdinalIgnoreCase).Take(6)) AddObs("cast", c, coupleDelta, wifeDelta, husDelta, rawCouple, w);
            foreach (var kw in keywords.Distinct(StringComparer.OrdinalIgnoreCase).Take(12)) AddObs("keyword", kw, coupleDelta, wifeDelta, husDelta, rawCouple, w);
            foreach (var co in countries.Distinct(StringComparer.OrdinalIgnoreCase)) AddObs("country", co, coupleDelta, wifeDelta, husDelta, rawCouple, w);
            foreach (var la in languages.Distinct(StringComparer.OrdinalIgnoreCase)) AddObs("language", la, coupleDelta, wifeDelta, husDelta, rawCouple, w);
            foreach (var st in studios.Distinct(StringComparer.OrdinalIgnoreCase).Take(4)) AddObs("studio", st, coupleDelta, wifeDelta, husDelta, rawCouple, w);

            string dec = DecadeBucket(year);
            if (!string.IsNullOrEmpty(dec)) AddObs("decade", dec, coupleDelta, wifeDelta, husDelta, rawCouple, w);
            string rt = RuntimeBucket(runtimeMin);
            if (!string.IsNullOrEmpty(rt)) AddObs("runtime", rt, coupleDelta, wifeDelta, husDelta, rawCouple, w);

            if (Math.Abs(noteDelta) >= 0.4)
            {
                foreach (var cue in noteCues)
                    AddObs("note_cue", cue, noteDelta, wifeDelta, husDelta, rawCouple, w);
            }
        }

        int trainedFilms = 0, trainedTv = 0, trainedGames = 0, ratedCount = 0, notesCount = 0, posNotes = 0, negNotes = 0;
        var stCin = _cinema.LoadCinemaUserState();
        var imdbMap = _taste.GetFilmImdbCache(false);
        var ledger = _taste.GetLedger();
        var films = _cinema.GetFilmsForUi(false, false);

        foreach (dynamic f in films)
        {
            string id = f.Id;
            string ws = f.watchStatus;
            int wSc = f.wifeScore;
            int hSc = f.husbandScore;
            string note = f.notes ?? "";
            long lts = f.lastWatchedTs;
            string res = f.resumeAt ?? "";
            ledger.Films.TryGetValue(id, out var prog);
            imdbMap.TryGetValue(id, out var im);
            int rtMin = im?["runtimeMin"]?.GetValue<int>() ?? 0;
            double pct = (rtMin > 0 && !string.IsNullOrEmpty(res))
                ? Math.Clamp(CinemaAndSystemService.ParseResumeToMs(res) / (rtMin * 600.0), 0, 100)
                : 0;

            bool active = wSc > 0 || hSc > 0 || ws == "finished" || !string.IsNullOrWhiteSpace(note) || (prog?.Rating is "love" or "like" or "dislike");
            if (active) trainedFilms++;
            if (wSc > 0 || hSc > 0) ratedCount++;
            if (!string.IsNullOrWhiteSpace(note))
            {
                notesCount++;
                var (_, lbl, _) = AnalyzeNoteSentiment(note);
                if (lbl == "positive") posNotes++;
                else if (lbl == "negative") negNotes++;
            }

            FeedItem(
                (string)(f.Year ?? ""), rtMin,
                ReadStrList(im, "genres", 8),
                ReadStrList(im, "directors", 4),
                ReadStrList(im, "stars", 6),
                ReadStrList(im, "keywords", 12),
                ReadStrList(im, "countries", 5),
                ReadStrList(im, "languages", 5),
                ReadStrList(im, "studios", 4),
                wSc, hSc, ws, prog?.Rating, note, lts, pct);
        }

        if (_tv != null)
        {
            foreach (var s in _tv.GetRawSeriesSnapshot())
            {
                var im = _meta?.GetTvImdbEntry(s.ImdbId, s.TvMazeId);
                bool active = s.WifeScore > 0 || s.HusbandScore > 0 || s.WatchStatus == "finished" || !string.IsNullOrWhiteSpace(s.Notes);
                if (active) trainedTv++;
                if (s.WifeScore > 0 || s.HusbandScore > 0) ratedCount++;
                if (!string.IsNullOrWhiteSpace(s.Notes))
                {
                    notesCount++;
                    var (_, lbl, _) = AnalyzeNoteSentiment(s.Notes);
                    if (lbl == "positive") posNotes++;
                    else if (lbl == "negative") negNotes++;
                }

                var studios = ReadStrList(im, "studios", 4);
                string net = im?["network"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(net) && !studios.Contains(net, StringComparer.OrdinalIgnoreCase))
                    studios.Insert(0, net);

                double epPct = s.TotalEpisodes > 0 ? (s.WatchedEpisodes.Count * 100.0 / s.TotalEpisodes) : 0;
                FeedItem(
                    s.Year, im?["avgRuntimeMin"]?.GetValue<int>() ?? 0,
                    s.Genres.Count > 0 ? s.Genres : ReadStrList(im, "genres", 8),
                    ReadStrList(im, "directors", 4),
                    ReadStrList(im, "stars", 6),
                    ReadStrList(im, "keywords", 12),
                    ReadStrList(im, "countries", 5),
                    ReadStrList(im, "languages", 5),
                    studios,
                    s.WifeScore, s.HusbandScore, s.WatchStatus, null, s.Notes, s.LastWatchedTs, epPct);
            }
        }

        // Also learn from Games (manual love/like/dislike, finished, high playtime >= 15h, notes sentiment)
        if (_games != null)
        {
            var gMeta = _taste.GetGameMetaCache(false);
            foreach (var g in _games.GetAllGames(false))
            {
                string gid = g["id"]?.GetValue<string>() ?? "";
                if (string.IsNullOrEmpty(gid)) continue;
                ledger.Games.TryGetValue(gid, out var prog);
                double hrs = g["playtimeHours"]?.GetValue<double>() ?? 0;
                string gNote = prog?.Note ?? "";
                var (gNoteD, gLbl, gCues) = AnalyzeNoteSentiment(gNote);
                bool hasGameSig = (prog?.Rating is "love" or "like" or "dislike")
                    || (prog?.Status is "finished" or "mastered")
                    || hrs >= 15.0
                    || Math.Abs(gNoteD) > 0.1;
                if (!hasGameSig) continue;

                trainedGames++;
                if (!string.IsNullOrWhiteSpace(gNote))
                {
                    notesCount++;
                    if (gLbl == "positive") posNotes++;
                    else if (gLbl == "negative") negNotes++;
                }

                double gDelta = prog?.Rating switch
                {
                    "love" => 2.8,
                    "like" => 1.5,
                    "dislike" => -3.2,
                    _ => (prog?.Status is "finished" or "mastered") ? 1.4 : (hrs >= 40 ? 1.8 : (hrs >= 15 ? 0.9 : 0))
                };
                gDelta = Math.Clamp(gDelta + (gNoteD * 0.45), -4.5, 4.5);
                if (Math.Abs(gDelta) < 0.15) continue;

                gMeta.TryGetValue(gid, out var gm);
                var gGenres = ReadStrList(gm, "genres", 6);
                var gTags = ReadStrList(gm, "tags", 8);
                string dev = gm?["developer"]?.GetValue<string>() ?? g["snapshotDeveloper"]?.GetValue<string>() ?? "";
                string eng = g["engine"]?.GetValue<string>() ?? "";
                if (eng.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) eng = "";

                double rawG = Math.Clamp(PriorMean + gDelta, 1.0, 10.0);
                foreach (var gg in gGenres.Distinct(StringComparer.OrdinalIgnoreCase)) AddObs("game_genre", gg, gDelta, null, null, rawG, 1.0);
                foreach (var gt in gTags.Distinct(StringComparer.OrdinalIgnoreCase)) AddObs("game_tag", gt, gDelta, null, null, rawG, 0.85);
                if (!string.IsNullOrWhiteSpace(dev)) AddObs("game_dev", dev, gDelta, null, null, rawG, 1.0);
                if (!string.IsNullOrWhiteSpace(eng)) AddObs("game_engine", eng, gDelta, null, null, rawG, 0.7);
                if (Math.Abs(gNoteD) >= 0.4)
                    foreach (var cue in gCues) AddObs("note_cue", cue, gNoteD, null, null, rawG, 0.9);
            }
        }

        // Also learn from Music play history + local audio-analysis metadata
        int trainedMusic = 0;
        string musicHistPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "music-play-history.json");
        if (File.Exists(musicHistPath))
        {
            try
            {
                var hist = JsonSerializer.Deserialize<List<MusicPlayHistoryEntry>>(File.ReadAllText(musicHistPath)) ?? new();
                foreach (var h in hist)
                {
                    if (h.PlayCount < 1) continue;
                    var mm = _meta?.GetMusicMetaEntry(h.Artist, h.Title)
                             ?? _meta?.GetMusicMetaEntry(h.Artist, h.Album);
                    string mGenre = mm?["genre"]?.GetValue<string>() ?? "";
                    string mKey = mm?["musicalKey"]?.GetValue<string>() ?? "";
                    int mBpm = mm?["bpm"]?.GetValue<int>() ?? 0;
                    var mMoods = ReadStrList(mm, "mood", 4);
                    bool hasAny = !string.IsNullOrWhiteSpace(h.Artist) || !string.IsNullOrWhiteSpace(mGenre) || mMoods.Count > 0 || !string.IsNullOrWhiteSpace(mKey) || mBpm > 0;
                    if (!hasAny) continue;

                    trainedMusic++;
                    int plays = Math.Clamp(h.PlayCount, 1, 8);
                    double mDelta = Math.Clamp(0.65 + (plays - 1) * 0.25 + (h.Finished ? 0.35 : 0), 0.65, 2.75);
                    double mW = RecencyWeight(h.PlayedAtTs) * (0.75 + Math.Min(plays, 5) * 0.12);
                    double rawM = Math.Clamp(PriorMean + mDelta, 1.0, 10.0);

                    if (!string.IsNullOrWhiteSpace(h.Artist)) AddObs("music_artist", h.Artist, mDelta, null, null, rawM, mW);
                    if (!string.IsNullOrWhiteSpace(mGenre)) AddObs("music_genre", mGenre, mDelta, null, null, rawM, mW);
                    foreach (var md in mMoods.Distinct(StringComparer.OrdinalIgnoreCase)) AddObs("music_mood", md, mDelta, null, null, rawM, mW * 0.85);
                    if (!string.IsNullOrWhiteSpace(mKey) && !mKey.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                        AddObs("music_key", mKey, mDelta, null, null, rawM, mW * 0.65);
                    if (mBpm > 0)
                    {
                        string tempoBucket = mBpm < 90 ? "Slow (<90 BPM)" : (mBpm < 120 ? "Mid (90-119 BPM)" : (mBpm < 140 ? "Upbeat (120-139 BPM)" : "Fast (140+ BPM)"));
                        AddObs("music_tempo", tempoBucket, mDelta, null, null, rawM, mW * 0.75);
                    }
                }
            }
            catch { }
        }

        var signals = new Dictionary<string, LearnedSignalItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in accums)
        {
            var a = kv.Value;
            double scale = CategoryScale(a.Category);
            double cDelta = Math.Clamp((a.CoupleSum / (a.WeightSum + PriorStrength)) * scale, -14.0, 14.0);
            double wDelta = a.WifeWeight > 0 ? Math.Clamp((a.WifeSum / (a.WifeWeight + PriorStrength)) * scale, -14.0, 14.0) : 0;
            double hDelta = a.HusWeight > 0 ? Math.Clamp((a.HusSum / (a.HusWeight + PriorStrength)) * scale, -14.0, 14.0) : 0;
            if (Math.Abs(cDelta) < 0.15 && Math.Abs(wDelta) < 0.15 && Math.Abs(hDelta) < 0.15) continue;

            signals[kv.Key] = new LearnedSignalItem
            {
                Category = a.Category,
                Value = a.Value,
                CoupleDelta = Math.Round(cDelta, 2),
                WifeDelta = Math.Round(wDelta, 2),
                HusbandDelta = Math.Round(hDelta, 2),
                AvgScore = a.RawScoreCount > 0 ? Math.Round(a.RawScoreSum / a.RawScoreCount, 1) : 0,
                Count = a.Count
            };
        }

        var nextModel = new CoupleTasteModelV2
        {
            UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            TrainedFilmsCount = trainedFilms,
            TrainedTvCount = trainedTv,
            TrainedGamesCount = trainedGames,
            TrainedMusicCount = trainedMusic,
            RatedCount = ratedCount,
            NotesCount = notesCount,
            NoteSentimentPos = posNotes,
            NoteSentimentNeg = negNotes,
            Signals = signals
        };

        lock (_lock)
        {
            _model = nextModel;
            SaveModelLocked();
        }
        _taste.InvalidateEnrichedCaches();
        _runner.Log("Taste v2", $"Relearned from {trainedFilms} films + {trainedTv} TV + {trainedGames} games + {trainedMusic} music ({ratedCount} rated, {notesCount} notes) -> {signals.Count} signals.");
        return nextModel;
    }

    public (double GameDelta, List<string> Reasons) ScoreGameFeatures(IEnumerable<string> genres, IEnumerable<string> tags, string developer, string engine)
    {
        LoadModel();
        CoupleTasteModelV2 m;
        lock (_lock) m = _model;
        if (m.Signals.Count == 0) return (0, new List<string>());

        var matched = new List<(string Label, double D)>();
        void Check(string cat, string val, string prefix)
        {
            if (string.IsNullOrWhiteSpace(val)) return;
            if (!m.Signals.TryGetValue(SignalKey(cat, val), out var sig)) return;
            matched.Add(($"{prefix}: {sig.Value} (n={sig.Count})", sig.CoupleDelta));
        }

        foreach (var g in genres) Check("game_genre", g, "Game Genre");
        foreach (var t in tags.Take(6)) Check("game_tag", t, "Tag");
        Check("game_dev", developer, "Dev");
        Check("game_engine", engine, "Engine");

        double tot = Math.Clamp(matched.Sum(x => x.D), -18, 18);
        var reasons = matched
            .OrderByDescending(x => Math.Abs(x.D))
            .Take(3)
            .Select(x => string.Create(CultureInfo.InvariantCulture, $"{(x.D >= 0 ? "+" : "")}{x.D:F1} Learned {x.Label}"))
            .ToList();
        return (tot, reasons);
    }

    public (double CoupleDelta, double WifeDelta, double HusbandDelta, List<string> Reasons) ScoreFeatures(
        string year, int runtimeMin,
        IEnumerable<string> genres, IEnumerable<string> directors, IEnumerable<string> cast,
        IEnumerable<string> keywords, IEnumerable<string> countries, IEnumerable<string> languages,
        IEnumerable<string> studios)
    {
        LoadModel();
        CoupleTasteModelV2 m;
        lock (_lock) m = _model;
        if (m.Signals.Count == 0) return (0, 0, 0, new List<string>());

        var matched = new List<(string Label, double C, double W, double H)>();
        void Check(string cat, string val, string prefix)
        {
            if (string.IsNullOrWhiteSpace(val)) return;
            if (!m.Signals.TryGetValue(SignalKey(cat, val), out var sig)) return;
            string avgStr = sig.AvgScore > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{sig.AvgScore:F1}/10, n={sig.Count}")
                : $"n={sig.Count}";
            matched.Add(($"{prefix}: {sig.Value} ({avgStr})", sig.CoupleDelta, sig.WifeDelta, sig.HusbandDelta));
        }

        foreach (var g in genres) Check("genre", g, "Genre");
        foreach (var d in directors) Check("director", d, "Dir");
        foreach (var c in cast.Take(5)) Check("cast", c, "Cast");
        foreach (var kw in keywords.Take(10)) Check("keyword", kw, "Theme");
        foreach (var co in countries) Check("country", co, "Country");
        foreach (var la in languages) Check("language", la, "Lang");
        foreach (var st in studios.Take(3)) Check("studio", st, "Studio");
        Check("decade", DecadeBucket(year), "Era");
        Check("runtime", RuntimeBucket(runtimeMin), "Length");

        double cTot = Math.Clamp(matched.Sum(x => x.C), -26, 26);
        double wTot = Math.Clamp(matched.Sum(x => x.W), -26, 26);
        double hTot = Math.Clamp(matched.Sum(x => x.H), -26, 26);
        var reasons = matched
            .OrderByDescending(x => Math.Abs(x.C))
            .Take(4)
            .Select(x => string.Create(CultureInfo.InvariantCulture, $"{(x.C >= 0 ? "+" : "")}{x.C:F1} Diary {x.Label}"))
            .ToList();

        return (cTot, wTot, hTot, reasons);
    }

    public (int CouplePct, int WifePct, int HusbandPct, List<string> Reasons) ScoreTvSeries(
        TrackedTvSeries s, JsonObject? im)
    {
        double imdbRating = im?["rating"]?.GetValue<double>() ?? s.Rating;
        int imdbVotes = im?["votes"]?.GetValue<int>() ?? 0;
        int mcScore = im?["metacriticScore"]?.GetValue<int>() ?? 0;
        var genres = s.Genres.Count > 0 ? s.Genres : ReadStrList(im, "genres", 8);
        var dirs = ReadStrList(im, "directors", 4);
        var cast = ReadStrList(im, "stars", 6);
        var keywords = ReadStrList(im, "keywords", 12);
        var countries = ReadStrList(im, "countries", 5);
        var langs = ReadStrList(im, "languages", 5);
        var studios = ReadStrList(im, "studios", 4);
        string net = im?["network"]?.GetValue<string>() ?? "";
        if (!string.IsNullOrWhiteSpace(net) && !studios.Contains(net, StringComparer.OrdinalIgnoreCase)) studios.Insert(0, net);
        int rtMin = im?["avgRuntimeMin"]?.GetValue<int>() ?? 0;

        double basePts = 34.0;
        var reasons = new List<string>();
        if (mcScore >= 68)
        {
            double add = ((mcScore - 52) / 48.0) * 14.0;
            basePts += add;
            reasons.Add($"+{Math.Round(add)} Metacritic MC {mcScore}/100");
        }
        if (imdbRating >= 6.8)
        {
            double add = ((imdbRating - 5.8) / 3.4) * 24.0;
            basePts += add;
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"+{Math.Round(add)} Rating ★ {imdbRating:F1}/10{(imdbVotes > 0 ? $" ({imdbVotes:N0} votes)" : "")}"));
        }
        if (string.Join(" ", genres).Contains("Drama", StringComparison.OrdinalIgnoreCase) || string.Join(" ", genres).Contains("Thriller", StringComparison.OrdinalIgnoreCase) || string.Join(" ", genres).Contains("Sci-Fi", StringComparison.OrdinalIgnoreCase) || string.Join(" ", genres).Contains("Mystery", StringComparison.OrdinalIgnoreCase))
        {
            basePts += 9.0;
            reasons.Add("+9 Prestige TV Genre Fit");
        }

        var (cD, wD, hD, learnReasons) = ScoreFeatures(s.Year, rtMin, genres, dirs, cast, keywords, countries, langs, studios);
        reasons.AddRange(learnReasons);

        // If already rated, blend direct rating signal softly
        double ownBias = 0;
        if (s.WifeScore > 0 || s.HusbandScore > 0)
        {
            double cScore = CinemaAndSystemService.ComputeCoupleScore(s.WifeScore, s.HusbandScore);
            ownBias = (cScore - PriorMean) * 2.5;
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"{(ownBias >= 0 ? "+" : "")}{ownBias:F1} Your Diary Score ({cScore}/10)"));
        }

        return (
            Math.Clamp((int)Math.Round(basePts + cD + ownBias), 25, 99),
            Math.Clamp((int)Math.Round(basePts + wD + ownBias), 25, 99),
            Math.Clamp((int)Math.Round(basePts + hD + ownBias), 25, 99),
            reasons
        );
    }

    public object GetLearnedSignalsSummary()
    {
        LoadModel();
        CoupleTasteModelV2 m;
        lock (_lock) m = _model;
        var all = m.Signals.Values.ToList();
        return new
        {
            updatedAt = m.UpdatedAt,
            trainedFilmsCount = m.TrainedFilmsCount,
            trainedTvCount = m.TrainedTvCount,
            trainedGamesCount = m.TrainedGamesCount,
            trainedMusicCount = m.TrainedMusicCount,
            ratedCount = m.RatedCount,
            notesCount = m.NotesCount,
            noteSentimentPos = m.NoteSentimentPos,
            noteSentimentNeg = m.NoteSentimentNeg,
            totalSignals = all.Count,
            coupleLoves = all.Where(x => x.CoupleDelta >= 0.8 && !x.Category.StartsWith("game_", StringComparison.OrdinalIgnoreCase) && !x.Category.StartsWith("music_", StringComparison.OrdinalIgnoreCase) && x.Category != "note_cue").OrderByDescending(x => x.CoupleDelta).Take(12).ToList(),
            gameLoves = all.Where(x => x.CoupleDelta >= 0.5 && x.Category.StartsWith("game_", StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.CoupleDelta).Take(10).ToList(),
            musicLoves = all.Where(x => x.CoupleDelta >= 0.4 && x.Category.StartsWith("music_", StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.CoupleDelta).Take(10).ToList(),
            wifeLoves = all.Where(x => x.WifeDelta >= 0.8 && x.Category != "note_cue").OrderByDescending(x => x.WifeDelta).Take(8).ToList(),
            husbandLoves = all.Where(x => x.HusbandDelta >= 0.8 && x.Category != "note_cue").OrderByDescending(x => x.HusbandDelta).Take(8).ToList(),
            avoidSignals = all.Where(x => x.CoupleDelta <= -0.6 && x.Category != "note_cue").OrderBy(x => x.CoupleDelta).Take(10).ToList(),
            noteCues = all.Where(x => x.Category == "note_cue").OrderByDescending(x => Math.Abs(x.CoupleDelta)).Take(10).ToList(),
            decadesAndRuntime = all.Where(x => x.Category is "decade" or "runtime").OrderByDescending(x => x.CoupleDelta).ToList()
        };
    }

    public object GetUnifiedWatchedDiary(bool syncTelemetry = true)
    {
        if (_cinema == null || _taste == null) return new { ok = false, items = Array.Empty<object>() };
        int autoUpdated = 0;
        if (syncTelemetry)
            autoUpdated = _cinema.IngestWatchTelemetry(_tv);

        var films = _cinema.GetFilmsForUi(false, false);
        var imdbMap = _taste.GetFilmImdbCache(false);
        var items = new List<object>();

        int fFin = 0, fProg = 0, tvFin = 0, tvProg = 0, ratedCnt = 0, notesCnt = 0, autoCnt = 0;
        double wSum = 0, hSum = 0, gapSum = 0;
        int wCnt = 0, hCnt = 0, gapCnt = 0;

        foreach (dynamic f in films)
        {
            string id = f.Id;
            string ws = f.watchStatus;
            int wSc = f.wifeScore;
            int hSc = f.husbandScore;
            double cSc = f.coupleScore;
            string notes = f.notes ?? "";
            bool autoDone = f.autoFinished;
            long lts = f.lastWatchedTs;
            string lastW = f.lastWatched ?? "";
            string res = f.resumeAt ?? "";
            double pct = f.progressPct;
            if (ws == "unstarted" && wSc == 0 && hSc == 0 && string.IsNullOrWhiteSpace(notes)) continue;

            if (ws == "finished") fFin++;
            else if (ws == "in_progress") fProg++;
            if (wSc > 0 || hSc > 0) ratedCnt++;
            if (wSc > 0) { wSum += wSc; wCnt++; }
            if (hSc > 0) { hSum += hSc; hCnt++; }
            if (wSc > 0 && hSc > 0) { gapSum += Math.Abs(wSc - hSc); gapCnt++; }
            if (!string.IsNullOrWhiteSpace(notes)) notesCnt++;
            if (autoDone) autoCnt++;

            imdbMap.TryGetValue(id, out var im);
            var (_, sentiment, cues) = AnalyzeNoteSentiment(notes);
            var genres = ReadStrList(im, "genres", 6);
            var dirs = ReadStrList(im, "directors", 3);
            var cast = ReadStrList(im, "stars", 5);
            var kws = ReadStrList(im, "keywords", 8);
            var countries = ReadStrList(im, "countries", 3);
            var langs = ReadStrList(im, "languages", 3);
            var studios = ReadStrList(im, "studios", 3);
            int rtMin = im?["runtimeMin"]?.GetValue<int>() ?? 0;
            var (cD, wD, hD, lReasons) = ScoreFeatures((string)(f.Year ?? ""), rtMin, genres, dirs, cast, kws, countries, langs, studios);

            items.Add(new
            {
                domain = "film",
                id,
                title = (string)f.Title,
                year = (string)(f.Year ?? ""),
                posterUrl = $"/api/cinema/poster/{Uri.EscapeDataString(id)}",
                watchStatus = ws,
                autoDetected = autoDone,
                progressPct = (int)Math.Round(pct),
                resumeAt = res,
                lastWatchedTs = lts,
                lastWatched = lastW,
                wifeScore = wSc,
                husbandScore = hSc,
                coupleScore = cSc,
                notes,
                noteSentiment = sentiment,
                noteCues = cues,
                genres,
                directors = dirs,
                countries,
                languages = langs,
                runtimeMin = rtMin,
                watchedEpisodes = 0,
                totalEpisodes = 0,
                coupleFitDelta = Math.Round(cD, 1),
                wifeFitDelta = Math.Round(wD, 1),
                husbandFitDelta = Math.Round(hD, 1),
                learnedReasons = lReasons
            });
        }

        if (_tv != null)
        {
            foreach (var s in _tv.GetRawSeriesSnapshot())
            {
                bool autoDone = s.AutoFinished;
                if (s.WatchStatus == "unstarted" && s.WifeScore == 0 && s.HusbandScore == 0 && string.IsNullOrWhiteSpace(s.Notes) && s.WatchedEpisodes.Count == 0) continue;

                double cSc = CinemaAndSystemService.ComputeCoupleScore(s.WifeScore, s.HusbandScore);
                if (s.WatchStatus == "finished") tvFin++;
                else if (s.WatchStatus == "in_progress") tvProg++;
                if (s.WifeScore > 0 || s.HusbandScore > 0) ratedCnt++;
                if (s.WifeScore > 0) { wSum += s.WifeScore; wCnt++; }
                if (s.HusbandScore > 0) { hSum += s.HusbandScore; hCnt++; }
                if (s.WifeScore > 0 && s.HusbandScore > 0) { gapSum += Math.Abs(s.WifeScore - s.HusbandScore); gapCnt++; }
                if (!string.IsNullOrWhiteSpace(s.Notes)) notesCnt++;
                if (autoDone) autoCnt++;

                var im = _meta?.GetTvImdbEntry(s.ImdbId, s.TvMazeId);
                var (_, sentiment, cues) = AnalyzeNoteSentiment(s.Notes);
                var genres = s.Genres.Count > 0 ? s.Genres : ReadStrList(im, "genres", 6);
                var countries = ReadStrList(im, "countries", 3);
                var langs = ReadStrList(im, "languages", 3);
                var (cPct, wPct, hPct, tvReasons) = ScoreTvSeries(s, im);
                int epPct = s.TotalEpisodes > 0 ? Math.Min(100, (int)Math.Round(s.WatchedEpisodes.Count * 100.0 / s.TotalEpisodes)) : (s.WatchStatus == "finished" ? 100 : 0);

                items.Add(new
                {
                    domain = "tv",
                    id = s.Id,
                    title = s.Title,
                    year = s.Year,
                    posterUrl = s.PosterUrl,
                    watchStatus = s.WatchStatus,
                    autoDetected = autoDone,
                    progressPct = epPct,
                    resumeAt = s.ResumeAt,
                    lastWatchedTs = s.LastWatchedTs,
                    lastWatched = s.LastWatched,
                    wifeScore = s.WifeScore,
                    husbandScore = s.HusbandScore,
                    coupleScore = cSc,
                    notes = s.Notes,
                    noteSentiment = sentiment,
                    noteCues = cues,
                    genres,
                    directors = ReadStrList(im, "directors", 3),
                    countries,
                    languages = langs,
                    runtimeMin = im?["avgRuntimeMin"]?.GetValue<int>() ?? 0,
                    watchedEpisodes = s.WatchedEpisodes.Count,
                    totalEpisodes = s.TotalEpisodes,
                    coupleFitDelta = cPct - 60,
                    wifeFitDelta = wPct - 60,
                    husbandFitDelta = hPct - 60,
                    learnedReasons = tvReasons
                });
            }
        }

        return new
        {
            ok = true,
            autoUpdated,
            summary = new
            {
                total = items.Count,
                filmsFinished = fFin,
                filmsInProgress = fProg,
                tvFinished = tvFin,
                tvInProgress = tvProg,
                ratedCount = ratedCnt,
                notesCount = notesCnt,
                autoCompletedCount = autoCnt,
                wifeAvg = wCnt > 0 ? Math.Round(wSum / wCnt, 1) : 0,
                husbandAvg = hCnt > 0 ? Math.Round(hSum / hCnt, 1) : 0,
                agreementPct = gapCnt > 0 ? Math.Round(Math.Max(0, 100.0 - (gapSum / gapCnt) * 10.0), 0) : 0
            },
            items,
            learnedSignals = GetLearnedSignalsSummary()
        };
    }
}
