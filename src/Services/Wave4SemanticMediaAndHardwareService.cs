using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.IO.Compression;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

#region Wave 4 DTOs — Semantic Search, Smart Cinema Sync, Karaoke Lyrics & Hardware Pack

public sealed class Wave4Config
{
    // 1. Multilingual Semantic Search (CPU INT8 ONNX + Trilingual BM25 Hybrid)
    public bool SemanticSearchEnabled { get; set; } = true;
    public bool UseNeuralOnnxWhenInstalled { get; set; } = true;
    public bool CrossLingualConceptExpansion { get; set; } = true;
    public bool AutoDownloadOnnxOnIdle { get; set; } = false;
    public bool IndexGames { get; set; } = true;
    public bool IndexFilms { get; set; } = true;
    public bool IndexTv { get; set; } = true;
    public bool IndexMusic { get; set; } = true;
    public bool IndexToolsAndGuides { get; set; } = true;

    // 2. Smart Cinema Dual-Subtitles & Whisper Studio
    public string DefaultSecondarySubLang { get; set; } = "off"; // off | en | tr | de | fr | es ...
    public string WhisperDefaultLang { get; set; } = "auto";     // auto | en | tr | de ...

    // 3. Live Time-Synced Karaoke Lyrics
    public bool LyricsEnabled { get; set; } = true;
    public bool LyricsOnlineLrclibEnabled { get; set; } = true;
    public bool AutoSaveSidecarLrc { get; set; } = true;
    public int GlobalLyricsOffsetMs { get; set; } = 0;

    // 4. Household & Friend Hardware Pack (AutoEq Harman 150+ Headsets)
    public string ActiveAutoEqProfileId { get; set; } = "";
    public double AutoEqBassDeltaDb { get; set; } = 0.0;
    public double AutoEqTrebleDeltaDb { get; set; } = 0.0;
    public string AutoEqTargetDeviceName { get; set; } = "";
    public bool AutoEqKeepHeSuVi { get; set; } = true;
}

public sealed class AutoEqFilterBand
{
    public string Type { get; set; } = "PK"; // LSC | PK | HSC
    public int Fc { get; set; }
    public double Gain { get; set; }
    public double Q { get; set; } = 1.4;
}

public sealed class AutoEqHeadsetProfile
{
    public string Id { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Model { get; set; } = "";
    public string FormFactor { get; set; } = "";
    public List<string> MatchKeywords { get; set; } = new();
    public double Preamp { get; set; }
    public List<AutoEqFilterBand> Filters { get; set; } = new();
}

public sealed record SrtCueItem(int Index, long StartMs, long EndMs, string Text, bool IsSpokenDialogue);

public sealed record LyricsLineDto(double TimeSec, string Text);

public sealed class SemanticCatalogDoc
{
    public string Key { get; init; } = "";
    public string Domain { get; init; } = ""; // game | film | tv | music | tool | guide
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string PassageText { get; init; } = "";
    public string TargetTab { get; init; } = "";
    public double QualityBoost { get; init; }
    public ulong ContentHash { get; init; }
    public string[] NormalizedTokens { get; init; } = Array.Empty<string>();
}

#endregion

/// <summary>
/// Wave 4 (v10.24.0):
/// 1) Zero-VRAM CPU INT8 Multilingual Semantic Search (multilingual-e5-small via Microsoft.ML.OnnxRuntime + Trilingual TR/DE/EN BM25 Hybrid),
/// 2) Smart Cinema Sync Studio (1-Click Offline Whisper .SRT Generator, Voice-Activity Out-of-Sync Subtitle Auto-Aligner, Bilingual Dual-Subtitles),
/// 3) Live Time-Synced Karaoke Lyrics (Local .LRC Sidecar -> Disk Cache -> Official Zero-Key LRCLIB API),
/// 4) Household &amp; Friend Hardware Pack (216-Headset Offline AutoEq Harman Parametric EQ Studio, Anti-Cheat-Safe NVIDIA DLSS 3/4 Inspector &amp; Preset Switcher, and 21:9 / 32:9 Ultrawide Hor+ FOV Fixer).
/// </summary>
public sealed partial class Wave4SemanticMediaAndHardwareService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient SharedHttp = CreateSharedHttp();
    private static readonly HttpClient ModelDownloadHttp = CreateModelDownloadHttp();

    private static HttpClient CreateSharedHttp()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 12);
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.UserAgent);
        return c;
    }

    private static HttpClient CreateModelDownloadHttp()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 6);
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.UserAgent);
        return c;
    }

    private static string ApoConfigDir => UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
    private static string OwnerActiveEqPath => Path.Combine(ApoConfigDir, PcProfileManager.Current.ActiveHeadphoneEqFile);
    private static string UniversalActiveEqPath => Path.Combine(ApoConfigDir, "ucc-headphone-eq.txt");
    private static string HesuviCinPath => Path.Combine(ApoConfigDir, "hesuvi-cinematic.txt");

    private const string BgeM3ModelUrl = "https://huggingface.co/Xenova/bge-m3/resolve/main/onnx/model_quantized.onnx";
    private const string BgeM3TokenizerUrl = "https://huggingface.co/Xenova/bge-m3/resolve/main/tokenizer.json";
    private const int DefaultEmbeddingDim = 1024;

    private readonly ProcessRunner _runner;
    private readonly string _ccDir;
    private readonly string _cfgPath;
    private readonly string _bgeModelDir;
    private readonly string _legacyE5ModelDir;
    private string ActiveModelDir => (File.Exists(Path.Combine(_bgeModelDir, "model_quantized.onnx")) && File.Exists(Path.Combine(_bgeModelDir, "tokenizer.json")))
        || !File.Exists(Path.Combine(_legacyE5ModelDir, "model_quantized.onnx"))
        ? _bgeModelDir
        : _legacyE5ModelDir;
    private bool IsActiveModelBgeM3 => string.Equals(ActiveModelDir, _bgeModelDir, StringComparison.OrdinalIgnoreCase);
    private string ActiveOnnxPath => Path.Combine(ActiveModelDir, "model_quantized.onnx");
    private string ActiveTokenizerPath => Path.Combine(ActiveModelDir, "tokenizer.json");
    private string ActiveEmbCachePath => Path.Combine(ActiveModelDir, IsActiveModelBgeM3 ? "embeddings-bge-m3-v1.bin" : "embeddings-v1.bin");
    private readonly string _lyricsCacheDir;
    private readonly System.Threading.Lock _cfgLock = new();
    private Wave4Config _cfg;

    // Attached optional services for full-catalog indexing & audio/cinema integration
    private TasteDiscoveryAndSpaceService? _taste;
    private TvSeriesService? _tv;
    private MusicAndQobuzService? _music;
    private CollectionsAndMusicDlService? _universalMusic;
    private OccasionsAndEncyclopediaService? _occasions;
    private CinemaAndSystemService? _cinema;
    private AudioAndMicService? _audio;
    private CloudPartyAndSyncService? _cloudParty;

    // CPU INT8 ONNX Runtime state (0 MB GPU VRAM)
    private readonly SemaphoreSlim _onnxLock = new(1, 1);
    private InferenceSession? _onnxSession;
    private SentencePieceUnigramTokenizer? _tokenizer;
    private volatile bool _modelDownloading;
    private double _modelDownloadPct;
    private string _modelDownloadStatus = "idle";
    private readonly CancellationTokenSource _idleBgCts = new();
    private bool _idleWatcherStarted;
    private bool _idleAutoDownloadTriggered;
    private Func<bool>? _isGameActiveGetter;

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    private static double GetWindowsUserIdleSeconds()
    {
        try
        {
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (GetLastInputInfo(ref lii))
            {
                uint elapsedMs = unchecked((uint)Environment.TickCount - lii.dwTime);
                return elapsedMs / 1000.0;
            }
        }
        catch { }
        return 0;
    }

    // Cached semantic index & embeddings
    private List<SemanticCatalogDoc> _cachedDocs = new();
    private DateTime _docsBuiltUtc = DateTime.MinValue;
    private readonly ConcurrentDictionary<string, (ulong Hash, float[] Vec)> _docEmbeddings = new(StringComparer.Ordinal);
    private bool _embCacheLoaded;

    // AutoEq database cache
    private List<AutoEqHeadsetProfile>? _cachedAutoEqProfiles;

    public Wave4SemanticMediaAndHardwareService(ProcessRunner runner)
    {
        _runner = runner;
        _ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(_ccDir);
        _cfgPath = Path.Combine(_ccDir, "wave4-config.json");
        _bgeModelDir = Path.Combine(ProcessRunner.GameToolsDir, "LocalAI", "semantic-bge-m3");
        _legacyE5ModelDir = Path.Combine(ProcessRunner.GameToolsDir, "LocalAI", "semantic-e5-small");
        _lyricsCacheDir = Path.Combine(_ccDir, "lyrics-cache");
        Directory.CreateDirectory(_lyricsCacheDir);
        _cfg = AtomicJsonStore.ReadJsonOrDefault(_cfgPath, JsonOpts, () => new Wave4Config());
    }

    public void AttachServices(
        TasteDiscoveryAndSpaceService taste,
        TvSeriesService tv,
        MusicAndQobuzService music,
        CollectionsAndMusicDlService universalMusic,
        OccasionsAndEncyclopediaService occasions,
        CinemaAndSystemService cinema,
        AudioAndMicService audio)
    {
        _taste = taste;
        _tv = tv;
        _music = music;
        _universalMusic = universalMusic;
        _occasions = occasions;
        _cinema = cinema;
        _audio = audio;
    }

    public void AttachCloudParty(CloudPartyAndSyncService cloudParty)
    {
        _cloudParty = cloudParty;
    }

    public string GetDefaultSecondarySubLang()
    {
        lock (_cfgLock)
        {
            return string.IsNullOrWhiteSpace(_cfg.DefaultSecondarySubLang) ? "off" : _cfg.DefaultSecondarySubLang.Trim().ToLowerInvariant();
        }
    }

    public void StartIdleModelAutoDownloadWatcher(bool skipInIsolatedOrHeadless = false, Func<bool>? isGameActiveGetter = null)
    {
        if (skipInIsolatedOrHeadless || PcProfileManager.PortableIsolatedMode || _idleWatcherStarted)
            return;
        _idleWatcherStarted = true;
        _isGameActiveGetter = isGameActiveGetter;
        var ct = _idleBgCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
                while (await timer.WaitForNextTickAsync(ct))
                {
                    if (_idleAutoDownloadTriggered || _modelDownloading) continue;
                    bool autoDl;
                    lock (_cfgLock) autoDl = _cfg.AutoDownloadOnnxOnIdle;
                    if (!autoDl) continue;

                    if (File.Exists(ActiveOnnxPath) && File.Exists(ActiveTokenizerPath))
                    {
                        _idleAutoDownloadTriggered = true;
                        continue;
                    }

                    bool gameActive = NativeAutomationWatchersService.IsAnyGameActiveStatic || (_isGameActiveGetter?.Invoke() == true);
                    if (gameActive) continue;
                    if (GetWindowsUserIdleSeconds() < 60.0) continue;

                    _idleAutoDownloadTriggered = true;
                    _runner.Log("Semantic ONNX", "PC idle >= 60s with no 3D game active — auto-downloading BGE-M3 INT8 ONNX model in background...");
                    try { await DownloadNeuralOnnxModelAsync(ct); } catch { }
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }, ct);
    }

    public Wave4Config GetConfigSnapshot()
    {
        lock (_cfgLock)
        {
            return JsonSerializer.Deserialize<Wave4Config>(JsonSerializer.Serialize(_cfg, JsonOpts), JsonOpts) ?? new Wave4Config();
        }
    }

    public object UpdateConfig(JsonElement patch)
    {
        lock (_cfgLock)
        {
            if (patch.ValueKind == JsonValueKind.Object)
            {
                if (patch.TryGetProperty("semanticSearchEnabled", out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.SemanticSearchEnabled = p.GetBoolean();
                if (patch.TryGetProperty("useNeuralOnnxWhenInstalled", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.UseNeuralOnnxWhenInstalled = p.GetBoolean();
                if (patch.TryGetProperty("crossLingualConceptExpansion", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.CrossLingualConceptExpansion = p.GetBoolean();
                if (patch.TryGetProperty("autoDownloadOnnxOnIdle", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.AutoDownloadOnnxOnIdle = p.GetBoolean();
                if (patch.TryGetProperty("indexGames", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.IndexGames = p.GetBoolean();
                if (patch.TryGetProperty("indexFilms", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.IndexFilms = p.GetBoolean();
                if (patch.TryGetProperty("indexTv", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.IndexTv = p.GetBoolean();
                if (patch.TryGetProperty("indexMusic", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.IndexMusic = p.GetBoolean();
                if (patch.TryGetProperty("indexToolsAndGuides", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.IndexToolsAndGuides = p.GetBoolean();
                if (patch.TryGetProperty("defaultSecondarySubLang", out p) && p.ValueKind == JsonValueKind.String) _cfg.DefaultSecondarySubLang = (p.GetString() ?? "off").Trim().ToLowerInvariant();
                if (patch.TryGetProperty("whisperDefaultLang", out p) && p.ValueKind == JsonValueKind.String) _cfg.WhisperDefaultLang = (p.GetString() ?? "auto").Trim().ToLowerInvariant();
                if (patch.TryGetProperty("lyricsEnabled", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.LyricsEnabled = p.GetBoolean();
                if (patch.TryGetProperty("lyricsOnlineLrclibEnabled", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.LyricsOnlineLrclibEnabled = p.GetBoolean();
                if (patch.TryGetProperty("autoSaveSidecarLrc", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.AutoSaveSidecarLrc = p.GetBoolean();
                if (patch.TryGetProperty("globalLyricsOffsetMs", out p) && p.ValueKind == JsonValueKind.Number) _cfg.GlobalLyricsOffsetMs = Math.Clamp(p.GetInt32(), -15000, 15000);
                if (patch.TryGetProperty("autoEqBassDeltaDb", out p) && p.ValueKind == JsonValueKind.Number) _cfg.AutoEqBassDeltaDb = Math.Clamp(p.GetDouble(), -8.0, 8.0);
                if (patch.TryGetProperty("autoEqTrebleDeltaDb", out p) && p.ValueKind == JsonValueKind.Number) _cfg.AutoEqTrebleDeltaDb = Math.Clamp(p.GetDouble(), -8.0, 8.0);
                if (patch.TryGetProperty("autoEqKeepHeSuVi", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _cfg.AutoEqKeepHeSuVi = p.GetBoolean();
                if (patch.TryGetProperty("autoEqTargetDeviceName", out p) && p.ValueKind == JsonValueKind.String) _cfg.AutoEqTargetDeviceName = p.GetString() ?? "";
            }
            AtomicJsonStore.WriteJson(_cfgPath, _cfg, JsonOpts);
            _docsBuiltUtc = DateTime.MinValue;
        }
        return GetStatus();
    }

    public object GetStatus()
    {
        var cfg = GetConfigSnapshot();
        string onnxPath = ActiveOnnxPath;
        string tokPath = ActiveTokenizerPath;
        bool hasOnnx = File.Exists(onnxPath) && File.Exists(tokPath);
        bool isBge = IsActiveModelBgeM3;
        long onnxBytes = hasOnnx ? new FileInfo(onnxPath).Length : 0;
        var (whisperExe, whisperModel) = ResolveLocalWhisperPaths();
        return new
        {
            ok = true,
            config = cfg,
            semantic = new
            {
                onnxInstalled = hasOnnx,
                onnxLoadedInRam = _onnxSession != null,
                onnxSizeMb = Math.Round(onnxBytes / (1024.0 * 1024.0), 1),
                gpuVramMb = 0,
                executionProvider = "CPU INT8 SIMD (Zero GPU VRAM)",
                modelName = isBge ? "BAAI BGE-M3 (1024-dim INT8 Quantized ONNX)" : "multilingual-e5-small (384-dim INT8 Quantized)",
                downloading = _modelDownloading,
                downloadPct = Math.Round(_modelDownloadPct, 1),
                downloadStatus = _modelDownloadStatus,
                indexedDocCount = _cachedDocs.Count,
                cachedEmbeddingsCount = _docEmbeddings.Count,
                activeMode = !cfg.SemanticSearchEnabled ? "disabled"
                    : (hasOnnx && cfg.UseNeuralOnnxWhenInstalled ? (isBge ? "neural_bge_m3_int8_hybrid" : "neural_e5_int8_hybrid") : "trilingual_bm25_concept_graph")
            },
            whisper = new
            {
                available = !string.IsNullOrEmpty(whisperExe) && !string.IsNullOrEmpty(whisperModel),
                exePath = whisperExe,
                modelName = string.IsNullOrEmpty(whisperModel) ? "" : Path.GetFileName(whisperModel),
                ffmpegAvailable = !string.IsNullOrEmpty(ResolveFfmpegExe())
            },
            autoEq = new
            {
                totalProfiles = LoadAutoEqProfiles().Count,
                activeProfileId = cfg.ActiveAutoEqProfileId,
                equalizerApoInstalled = Directory.Exists(ApoConfigDir),
                hasRollbackBackup = HasAutoEqBackup()
            }
        };
    }

    // =========================================================================
    // 1. MULTILINGUAL SEMANTIC SEARCH (CPU INT8 E5-SMALL + TR/DE/EN CONCEPT BM25)
    // =========================================================================

    // Bidirectional Trilingual (EN <-> TR <-> DE) Concept Clusters for zero-download instant semantic recall
    private static readonly string[][] TrilingualConceptClusters =
    {
        new[] { "coop", "co-op", "two player", "2 player", "split screen", "splitscreen", "couple", "together", "local multiplayer", "eşli", "iki kişilik", "2 kişilik", "beraber", "ortak", "bölünmüş ekran", "sevgiliyle", "arkadaşla", "koop", "zwei spieler", "2 spieler", "zusammen", "geteilt", "lokaler mehrspieler" },
        new[] { "horror", "scary", "terrifying", "survival horror", "spooky", "zombie", "korku", "korkunç", "gerilim korku", "zombi", "ürpertici", "grusel", "unheimlich", "schrecken" },
        new[] { "puzzle", "brain", "logic", "riddle", "clever", "escape", "portal", "bulmaca", "zeka", "mantık", "kaçış", " bilmece", "rätsel", "denkspiel", "logik", "knobelei" },
        new[] { "cozy", "relaxing", "chill", "wholesome", "calm", "peaceful", "cute", "rahatlatıcı", "huzurlu", "sakin", "tatlı", "şirin", "kafa dağıtmalık", "gemütlich", "entspannend", "ruhig", "friedlich" },
        new[] { "thriller", "mystery", "suspense", "detective", "crime", "twist", "noir", "gerilim", "gizem", "polisiye", "suç", "dedektif", "ters köşe", "krimi", "spannung", "geheimnis", "detektiv" },
        new[] { "scifi", "sci-fi", "science fiction", "space", "cyberpunk", "futuristic", "alien", "time travel", "bilim kurgu", "bilimkurgu", "uzay", "gelecek", "uzaylı", "zaman yolculuğu", "weltraum", "zukunft", "zeitreise" },
        new[] { "fantasy", "magic", "medieval", "dragon", "sword", "souls", "soulslike", "fantastik", "büyü", "ortaçağ", "ejderha", "kılıç", "fantasie", "mittelalter", "magie", "drachen" },
        new[] { "rpg", "role playing", "story rich", "narrative", "choices", "open world", "hikayeli", "rol yapma", "açık dünya", "seçimli", "derin hikaye", "rollenspiel", "offene welt", "geschichte" },
        new[] { "fast", "action", "shooter", "fps", "boomer shooter", "arcade", "adrenaline", "aksiyon", "hızlı", "nişancı", "silah", "ateş", "schnell", "schooter", "gefecht" },
        new[] { "strategy", "tactical", "turn based", "city builder", "management", "rts", "strateji", "taktik", "sıra tabanlı", "şehir kurma", "yönetim", "aufbauspiel", "rundenbasiert", "taktik" },
        new[] { "roguelike", "roguelite", "deckbuilder", "procedural", "replayable", "kart oyunu", "tekrar oynanabilir", "karten", "wiederspielwert" },
        new[] { "comedy", "funny", "humor", "laugh", "komedi", "komik", "eğlenceli", "mizah", "komödie", "lustig", "witzig" },
        new[] { "drama", "emotional", "masterpiece", "classic", "cinema", "auteur", "duygusal", "dram", "başyapıt", "klasik", "ağlatan", "meisterwerk", "klassiker", "gefühlvoll" },
        new[] { "short", "quick", "brief", "under 2 hours", "weekend", "kısa", "çerezlik", "2 saatten kısa", "hafta sonu", "tek oturuşluk", "kurz", "unter 2 stunden", "wochenende" },
        new[] { "microphone", "mic", "voice", "discord", "quiet", "muted", "noise", "static", "apo", "rnnoise", "mikrofon", "ses gitmiyor", "cızırtı", "kısık", "konuşma", "gürültü", "mikro", "leise", "stumm", "rauschen", "sprachchat" },
        new[] { "stutter", "lag", "low fps", "frame drop", "tearing", "freeze", "black screen", "mpo", "vrr", "takılma", "donma", "kasma", "düşük fps", "ekran yırtılması", "siyah ekran", "ruckeln", "standbild", "schwarzer bildschirm", "fps einbrüche" },
        new[] { "hdr", "oled", "peak nits", "renodx", "special k", "dolby vision", "brightness", "washed out", "parlaklık", "soluk renk", "helligkeit", "blass", "kontrast" },
        new[] { "subtitle", "subtitles", "srt", "dubbing", "dub", "out of sync", "delay", "turkish", "german", "altyazı", "dublaj", "senkron", "kayma", "gecikme", "türkçe", "almanca", "untertitel", "synchronisation", "verzögerung", "versetzt", "deutsch" },
        new[] { "headphone", "headset", "equalizer", "eq", "bass", "surround", "7.1", "hesuvi", "speaker", "kulaklık", "hoparlör", "bas", "çevresel ses", "kopfhörer", "lautsprecher", "raumklang" },
        new[] { "ultrawide", "21:9", "3440x1440", "black bars", "fov", "aspect ratio", "pillarbox", "geniş ekran", "siyah bar", "görüş açısı", "breitbild", "schwarze balken", "seitenverhältnis" },
        new[] { "dlss", "fsr", "upscaling", "optiscaler", "nvidia", "frame generation", "anti-cheat", "görüntü yükseltme", "bulanıklık", "unscharf", "skalierung" },
        new[] { "controller", "gamepad", "xbox", "dualsense", "ps5", "wheel", "double input", "kol", "oyun kolu", "direksiyon", "çift basma", "lenkrad", "doppelte eingabe" },
        new[] { "download", "slow", "archive", "password", "rar", "defender", "quarantine", "missing dll", "indirme", "yavaş", "şifre", "arşiv", "açılmıyor", "eksik dll", "langsam", "passwort", "quarantäne", "startet nicht" },
        new[] { "watch party", "stream", "friends", "sync", "remote", "tv cast", "birlikte izle", "arkadaş", "uzaktan", "televizyona yansıt", "zusammen schauen", "freunde", "fernseher" }
    };

    public static (HashSet<string> PositiveTerms, HashSet<string> NegatedTerms) ExpandTrilingualQueryConcepts(string rawQuery, bool expandSynonyms = true)
    {
        var pos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var neg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rawQuery)) return (pos, neg);

        string low = NormalizeTextForTokens(rawQuery);

        // Detect explicit negations across EN / TR / DE:
        // e.g. "-horror", "no horror", "not scary", "without horror", "korku olmayan", "korkusuz", "korku hariç", "kein horror", "ohne horror"
        string rawLower = rawQuery.ToLowerInvariant();
        foreach (Match nm in EnDeNegationRx().Matches(rawLower))
        {
            AddConceptClusterTerms(nm.Groups[1].Value, neg, expandSynonyms);
        }
        foreach (Match trNeg in TrNegationRx().Matches(rawLower))
        {
            AddConceptClusterTerms(trNeg.Groups[1].Value, neg, expandSynonyms);
        }

        foreach (var tok in TokenizeNormalized(low))
        {
            if (neg.Contains(tok)) continue;
            pos.Add(tok);
        }

        if (expandSynonyms)
        {
            foreach (var cluster in TrilingualConceptClusters)
            {
                bool hitNeg = cluster.Any(term => neg.Contains(term) || ContainsPhrase(low, term) && IsPhraseNegatedInText(rawQuery.ToLowerInvariant(), term));
                if (hitNeg)
                {
                    foreach (var term in cluster)
                        foreach (var st in TokenizeNormalized(term)) neg.Add(st);
                    continue;
                }

                bool hitPos = cluster.Any(term => ContainsPhrase(low, term));
                if (hitPos)
                {
                    foreach (var term in cluster)
                        foreach (var st in TokenizeNormalized(term))
                            if (!neg.Contains(st)) pos.Add(st);
                }
            }
        }

        pos.ExceptWith(neg);
        return (pos, neg);
    }

    private static void AddConceptClusterTerms(string seed, HashSet<string> target, bool expand)
    {
        string norm = NormalizeTextForTokens(seed);
        foreach (var t in TokenizeNormalized(norm)) target.Add(t);
        if (!expand) return;
        foreach (var cluster in TrilingualConceptClusters)
        {
            if (cluster.Any(c => ContainsPhrase(c, norm) || ContainsPhrase(norm, c)))
            {
                foreach (var c in cluster)
                    foreach (var t in TokenizeNormalized(c)) target.Add(t);
            }
        }
    }

    private static bool ContainsPhrase(string haystackNormalized, string phrase)
    {
        string np = NormalizeTextForTokens(phrase);
        if (string.IsNullOrEmpty(np)) return false;
        if (np.Contains(' ')) return haystackNormalized.Contains(np, StringComparison.OrdinalIgnoreCase);
        return Regex.IsMatch(haystackNormalized, $@"\b{Regex.Escape(np)}\b", RegexOptions.IgnoreCase);
    }

    private static bool IsPhraseNegatedInText(string rawLower, string term)
    {
        string esc = Regex.Escape(term);
        return Regex.IsMatch(rawLower, $@"(-\s*{esc}|\b(?:no|not|without|kein|keine|ohne)\s+{esc}|{esc}\s+(?:olmayan|olmasın|hariç|dışında))", RegexOptions.IgnoreCase);
    }

    private static string NormalizeTextForTokens(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        // Preserve Turkish & German letters accurately in lower-case
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
        {
            char c = ch switch
            {
                'İ' => 'i',
                'I' => 'i',
                _ => char.ToLowerInvariant(ch)
            };
            if (char.IsLetterOrDigit(c) || c is '-' or '+') sb.Append(c);
            else sb.Append(' ');
        }
        return MultiWhitespaceRx().Replace(sb.ToString(), " ").Trim();
    }

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "that", "this", "from", "have", "want", "find", "show", "play", "watch", "game", "games", "movie", "movies", "film", "films",
        "bir", "için", "ile", "olan", "gibi", "bana", "oyun", "oyunu", "filmi", "dizi", "olmayan", "hariç",
        "und", "mit", "für", "ein", "eine", "spiel", "spiele", "filme", "bitte", "ohne", "kein", "keine"
    };

    private static string[] TokenizeNormalized(string normText)
    {
        if (string.IsNullOrWhiteSpace(normText)) return Array.Empty<string>();
        return normText.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim('-', '+'))
            .Where(t => t.Length >= 2 && !StopWords.Contains(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static ulong ComputeFnv1a64(string text)
    {
        ulong h = 14695981039346656037UL;
        foreach (char c in text)
        {
            h ^= c;
            h *= 1099511628211UL;
        }
        return h;
    }

    public Task<object> DownloadNeuralOnnxModelAsync(CancellationToken ct = default) =>
        DownloadOnnxSemanticModelAsync(ct);

    public async Task<object> DownloadOnnxSemanticModelAsync(CancellationToken ct = default)
    {
        if (_modelDownloading)
            return new { ok = true, downloading = true, pct = _modelDownloadPct, message = "Model download is already in progress." };

        Directory.CreateDirectory(_bgeModelDir);
        _modelDownloading = true;
        _modelDownloadPct = 1;
        _modelDownloadStatus = "Downloading BGE-M3 tokenizer.json...";
        string targetTokPath = Path.Combine(_bgeModelDir, "tokenizer.json");
        string targetOnnxPath = Path.Combine(_bgeModelDir, "model_quantized.onnx");

        try
        {
            string tokTmp = targetTokPath + ".tmp";
            using (var tokResp = await ModelDownloadHttp.GetAsync(BgeM3TokenizerUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                tokResp.EnsureSuccessStatusCode();
                await using (var fs = new FileStream(tokTmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await tokResp.Content.CopyToAsync(fs, ct);
                    fs.Flush(true);
                }
            }
            File.Move(tokTmp, targetTokPath, overwrite: true);

            _modelDownloadPct = 8;
            _modelDownloadStatus = "Downloading BGE-M3 1024-dim INT8 ONNX (~543 MB)...";
            string onnxTmp = targetOnnxPath + ".tmp";
            using (var resp = await ModelDownloadHttp.GetAsync(BgeM3ModelUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? 569_000_000L;
                long readTotal = 0;
                byte[] buffer = new byte[65536];
                await using (var net = await resp.Content.ReadAsStreamAsync(ct))
                await using (var fs = new FileStream(onnxTmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    int read;
                    while ((read = await net.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
                    {
                        await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                        readTotal += read;
                        if (total > 0)
                            _modelDownloadPct = 8 + Math.Min(90, (readTotal * 90.0) / total);
                    }
                    fs.Flush(true);
                }
            }
            File.Move(onnxTmp, targetOnnxPath, overwrite: true);
            _modelDownloadPct = 99;
            _modelDownloadStatus = "Initializing BGE-M3 CPU INT8 InferenceSession...";
            UnloadOrDeleteOnnxModel(deleteFiles: false);
            _embCacheLoaded = false;
            _docEmbeddings.Clear();
            await EnsureOnnxSessionLoadedAsync(ct);
            _modelDownloadPct = 100;
            _modelDownloadStatus = "Ready (BGE-M3 1024-dim CPU INT8 • 0 MB GPU VRAM)";

            LiveEventBus.Emit(
                category: "download_finished",
                title: "BGE-M3 Multilingual Semantic Model Ready",
                summary: "Installed BGE-M3 (1024-dim CPU INT8, 0 MB GPU VRAM) for TR / DE / EN conceptual search.",
                severity: "success",
                source: "Semantic Search");

            return GetStatus();
        }
        catch (Exception ex)
        {
            _modelDownloadStatus = $"Failed: {ex.Message} (Trilingual BM25 fallback remains 100% active)";
            return new { ok = false, message = $"Could not download ONNX model ({ex.Message}). Instant Trilingual BM25 conceptual search remains active!" };
        }
        finally
        {
            _modelDownloading = false;
        }
    }

    public object UnloadOrDeleteOnnxModel(bool deleteFiles = false)
    {
        _onnxLock.Wait();
        try
        {
            _onnxSession?.Dispose();
            _onnxSession = null;
            _tokenizer = null;
            if (deleteFiles)
            {
                foreach (var dir in new[] { _bgeModelDir, _legacyE5ModelDir })
                {
                    try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
                }
                _docEmbeddings.Clear();
            }
            _modelDownloadStatus = deleteFiles ? "Deleted (Trilingual BM25 fallback active)" : "Unloaded from RAM";
        }
        finally
        {
            _onnxLock.Release();
        }
        return GetStatus();
    }

    private async Task<bool> EnsureOnnxSessionLoadedAsync(CancellationToken ct = default)
    {
        if (_onnxSession != null && _tokenizer != null) return true;
        string onnxPath = ActiveOnnxPath;
        string tokPath = ActiveTokenizerPath;
        if (!File.Exists(onnxPath) || !File.Exists(tokPath)) return false;

        await _onnxLock.WaitAsync(ct);
        try
        {
            if (_onnxSession != null && _tokenizer != null) return true;
            _tokenizer = SentencePieceUnigramTokenizer.LoadFromTokenizerJson(tokPath);
            var opts = new SessionOptions
            {
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 6),
                InterOpNumThreads = 1,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                EnableMemoryPattern = true,
                EnableCpuMemArena = true
            };
            _onnxSession = new InferenceSession(onnxPath, opts);
            LoadEmbeddingCacheFromDisk();
            return true;
        }
        catch (Exception ex)
        {
            _runner.Log("Semantic ONNX", $"Fallback to Trilingual BM25 ({ex.Message})");
            _onnxSession?.Dispose();
            _onnxSession = null;
            _tokenizer = null;
            return false;
        }
        finally
        {
            _onnxLock.Release();
        }
    }

    private float[]? ComputeNeuralEmbedding(string prefixedText)
    {
        var batch = EmbedBatchOnnx(new[] { prefixedText }, maxBatchSize: 1);
        return batch.Length > 0 ? batch[0] : null;
    }

    /// <summary>
    /// True padded mini-batch ONNX embedding inference (up to 16 texts per Session.Run call)
    /// with masked mean pooling and AVX-512 / SIMD TensorPrimitives L2 normalization.
    /// </summary>
    public float[]?[] EmbedBatchOnnx(IReadOnlyList<string> texts, int maxBatchSize = 16)
    {
        if (texts == null || texts.Count == 0)
            return Array.Empty<float[]?>();

        var outputs = new float[]?[texts.Count];
        var sess = _onnxSession;
        var tok = _tokenizer;
        if (sess == null || tok == null)
            return outputs;

        int batchCap = Math.Clamp(maxBatchSize, 1, 64);
        long padId = tok.PadTokenId;
        bool hasTokenTypeIds = sess.InputMetadata.ContainsKey("token_type_ids");

        for (int offset = 0; offset < texts.Count; offset += batchCap)
        {
            int batchCount = Math.Min(batchCap, texts.Count - offset);
            try
            {
                var encoded = new long[batchCount][];
                int seqLen = 1;
                for (int b = 0; b < batchCount; b++)
                {
                    long[] ids = tok.Encode(texts[offset + b] ?? "", maxTokens: 128);
                    encoded[b] = ids;
                    if (ids.Length > seqLen) seqLen = ids.Length;
                }

                int totalElems = batchCount * seqLen;
                long[] inputIds = new long[totalElems];
                long[] attentionMask = new long[totalElems];
                Array.Fill(inputIds, padId);

                for (int b = 0; b < batchCount; b++)
                {
                    long[] ids = encoded[b];
                    int rowOffset = b * seqLen;
                    Array.Copy(ids, 0, inputIds, rowOffset, ids.Length);
                    Array.Fill(attentionMask, 1L, rowOffset, ids.Length);
                }

                int[] shape = new[] { batchCount, seqLen };
                var inputs = new List<NamedOnnxValue>(3)
                {
                    NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(inputIds, shape)),
                    NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(attentionMask, shape))
                };
                if (hasTokenTypeIds)
                {
                    long[] tokenTypeIds = new long[totalElems];
                    inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(tokenTypeIds, shape)));
                }

                using var results = sess.Run(inputs);
                var firstTensor = results.First().AsTensor<float>();
                var dims = firstTensor.Dimensions;
                int hidden = dims.Length == 3 ? dims[2] : (dims.Length == 2 ? dims[1] : DefaultEmbeddingDim);

                if (dims.Length == 3)
                {
                    int seqLenOut = dims[1];
                    if (firstTensor is DenseTensor<float> dense && dense.Buffer.Length >= batchCount * seqLenOut * hidden)
                    {
                        ReadOnlySpan<float> flat = dense.Buffer.Span;
                        for (int b = 0; b < batchCount; b++)
                        {
                            float[] vec = new float[hidden];
                            int validTokens = Math.Clamp(encoded[b].Length, 1, seqLenOut);
                            int itemBase = b * seqLenOut * hidden;
                            for (int t = 0; t < validTokens; t++)
                            {
                                TensorPrimitives.Add(vec, flat.Slice(itemBase + (t * hidden), hidden), vec);
                            }
                            if (validTokens > 1)
                            {
                                TensorPrimitives.Divide(vec, (float)validTokens, vec);
                            }
                            L2NormalizeInPlace(vec);
                            outputs[offset + b] = vec;
                        }
                    }
                    else
                    {
                        for (int b = 0; b < batchCount; b++)
                        {
                            float[] vec = new float[hidden];
                            int validTokens = Math.Clamp(encoded[b].Length, 1, seqLenOut);
                            for (int t = 0; t < validTokens; t++)
                            {
                                for (int h = 0; h < hidden; h++)
                                    vec[h] += firstTensor[b, t, h];
                            }
                            if (validTokens > 1)
                            {
                                TensorPrimitives.Divide(vec, (float)validTokens, vec);
                            }
                            L2NormalizeInPlace(vec);
                            outputs[offset + b] = vec;
                        }
                    }
                }
                else if (dims.Length == 2)
                {
                    for (int b = 0; b < batchCount; b++)
                    {
                        float[] vec = new float[hidden];
                        for (int h = 0; h < hidden; h++)
                            vec[h] = firstTensor[b, h];
                        L2NormalizeInPlace(vec);
                        outputs[offset + b] = vec;
                    }
                }
            }
            catch
            {
                if (batchCount > 1)
                {
                    for (int b = 0; b < batchCount; b++)
                        outputs[offset + b] = ComputeNeuralEmbedding(texts[offset + b] ?? "");
                }
            }
        }

        return outputs;
    }

    public static void L2NormalizeInPlace(float[] vec) => L2NormalizeInPlace(vec.AsSpan());

    public static void L2NormalizeInPlace(Span<float> vec)
    {
        if (vec.IsEmpty) return;
        float norm = TensorPrimitives.Norm(vec);
        if (norm <= 1e-6f || !float.IsFinite(norm)) return;
        TensorPrimitives.Divide(vec, norm, vec);
    }

    public static float CosineDotProductSimd(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int len = Math.Min(a.Length, b.Length);
        return len == 0 ? 0f : TensorPrimitives.Dot(a[..len], b[..len]);
    }

    private void LoadEmbeddingCacheFromDisk()
    {
        string cachePath = ActiveEmbCachePath;
        if (_embCacheLoaded || !File.Exists(cachePath)) return;
        _embCacheLoaded = true;
        try
        {
            using var fs = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 12) return;

            Span<byte> header = stackalloc byte[4];
            if (fs.Read(header) < 4) return;
            fs.Position = 0;

            bool isZstd = header[0] == 0x28 && header[1] == 0xB5 && header[2] == 0x2F && header[3] == 0xFD;
            using Stream payloadStream = isZstd
                ? new ZstandardStream(fs, CompressionMode.Decompress, leaveOpen: true)
                : fs;
            using var br = new BinaryReader(payloadStream, Encoding.UTF8, leaveOpen: true);

            int magic = br.ReadInt32();
            int dim = br.ReadInt32();
            int count = br.ReadInt32();
            if (magic != 0x34574355 || dim is < 128 or > 4096 || count < 0 || count > 100_000) return;

            for (int i = 0; i < count; i++)
            {
                string key = br.ReadString();
                ulong hash = br.ReadUInt64();
                float[] vec = new float[dim];
                Span<byte> vecBytes = MemoryMarshal.AsBytes(vec.AsSpan());
                int totalRead = 0;
                while (totalRead < vecBytes.Length)
                {
                    int n = br.Read(vecBytes[totalRead..]);
                    if (n <= 0) return;
                    totalRead += n;
                }
                _docEmbeddings[key] = (hash, vec);
            }
        }
        catch { }
    }

    private void SaveEmbeddingCacheToDisk()
    {
        try
        {
            string dir = ActiveModelDir;
            string cachePath = ActiveEmbCachePath;
            Directory.CreateDirectory(dir);
            int targetDim = _docEmbeddings.Values.Select(v => v.Vec?.Length ?? 0).FirstOrDefault(l => l >= 128);
            if (targetDim < 128) return;
            string tmp = cachePath + ".tmp";
            var snap = _docEmbeddings
                .Where(kv => kv.Value.Vec != null && kv.Value.Vec.Length == targetDim)
                .ToArray();
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var zstd = new ZstandardStream(fs, new ZstandardCompressionOptions { Quality = 3 }, leaveOpen: true))
                using (var bw = new BinaryWriter(zstd, Encoding.UTF8, leaveOpen: true))
                {
                    bw.Write(0x34574355);
                    bw.Write(targetDim);
                    bw.Write(snap.Length);
                    foreach (var kv in snap)
                    {
                        bw.Write(kv.Key);
                        bw.Write(kv.Value.Hash);
                        bw.Write(MemoryMarshal.AsBytes(kv.Value.Vec.AsSpan()));
                    }
                    bw.Flush();
                }
                fs.Flush(true);
            }
            File.Move(tmp, cachePath, overwrite: true);
        }
        catch { }
    }

    private List<SemanticCatalogDoc> EnsureCatalogDocsBuilt(Wave4Config cfg, bool forceRebuild = false)
    {
        if (!forceRebuild && _cachedDocs.Count > 0 && (DateTime.UtcNow - _docsBuiltUtc).TotalMinutes < 4)
            return _cachedDocs;

        var list = new List<SemanticCatalogDoc>(2500);

        // 1) Games
        if (cfg.IndexGames && _taste != null)
        {
            try
            {
                foreach (var g in _taste.GetEnrichedGames(false))
                {
                    string id = g["id"]?.GetValue<string>() ?? "";
                    string name = g["name"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    string genres = string.Join(", ", g["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                    string tags = string.Join(", ", g["tags"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                    bool isCoop = g["isCoop"]?.GetValue<bool>() ?? false;
                    string hdr = g["hdrStatus"]?.GetValue<string>() ?? "SDR";
                    string coopInfo = isCoop ? $"co-op 2-player multiplayer {g["coopMode"]} {g["coopVibe"]}" : "singleplayer";
                    int matchPct = g["matchPct"]?.GetValue<int>() ?? 50;
                    string passage = $"{name}. Genres: {genres}. Tags: {tags}. {coopInfo}. Display: {hdr}.";
                    list.Add(BuildDoc("game", id, name, string.IsNullOrEmpty(genres) ? "Game" : genres, passage, "tab-games", matchPct / 100.0));
                }
            }
            catch { }
        }

        // 2) Films
        if (cfg.IndexFilms && _taste != null)
        {
            try
            {
                foreach (var obj in _taste.GetEnrichedFilms(false, false))
                {
                    var j = JsonSerializer.SerializeToNode(obj)?.AsObject();
                    if (j == null) continue;
                    string id = j["Id"]?.GetValue<string>() ?? j["id"]?.GetValue<string>() ?? "";
                    string title = j["Title"]?.GetValue<string>() ?? j["title"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    string year = j["Year"]?.GetValue<string>() ?? j["year"]?.GetValue<string>() ?? "";
                    string genres = string.Join(", ", j["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                    string plot = j["plot"]?.GetValue<string>() ?? "";
                    string dirs = string.Join(", ", j["directors"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                    string stars = string.Join(", ", j["stars"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                    int rt = j["runtimeMin"]?.GetValue<int>() ?? 0;
                    double imdb = j["imdbRating"]?.GetValue<double>() ?? 0;
                    string lenHint = (rt > 0 && rt <= 118) ? "short under 2 hours quick movie" : "";
                    string castClause = !string.IsNullOrWhiteSpace(stars) ? $" Cast: {stars}." : "";
                    string passage = $"{title} ({year}). Genres: {genres}. Director: {dirs}.{castClause} {lenHint} {plot}";
                    list.Add(BuildDoc("film", id, title, $"{year} • {genres}".Trim(' ', '•'), passage, "tab-cinema", imdb / 10.0));
                }
            }
            catch { }
        }

        // 3) TV Series
        if (cfg.IndexTv && _tv != null)
        {
            try
            {
                var tvNode = JsonSerializer.SerializeToNode(_tv.GetSeriesLibrary(false))?.AsObject();
                var arr = (tvNode?["series"] ?? tvNode?["items"])?.AsArray();
                if (arr != null)
                {
                    foreach (var s in arr)
                    {
                        string id = s?["id"]?.ToString() ?? "";
                        string title = s?["title"]?.GetValue<string>() ?? "";
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        string genres = string.Join(", ", s?["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                        string summary = s?["summary"]?.GetValue<string>() ?? "";
                        list.Add(BuildDoc("tv", id, title, string.IsNullOrEmpty(genres) ? "TV Series" : genres, $"{title}. TV Series. {genres}. {summary}", "tab-tvseries", 0.75));
                    }
                }
            }
            catch { }
        }

        // 4) Music (OSTs + Universal Local Tracks)
        if (cfg.IndexMusic)
        {
            try
            {
                if (_music != null)
                {
                    foreach (var a in _music.GetOstAlbums(false))
                    {
                        list.Add(BuildDoc("music", a.Id, $"{a.GameName} — {a.AlbumTitle}", $"{a.PrimaryFormat} Soundtrack",
                            $"{a.GameName} {a.AlbumTitle} soundtrack OST music {a.PrimaryFormat} {(a.IsLossless ? "lossless flac hi-res" : "")}", "tab-music", a.IsLossless ? 0.85 : 0.65));
                    }
                }
                if (_universalMusic != null)
                {
                    var mNode = JsonSerializer.SerializeToNode(_universalMusic.GetLibrarySnapshot(false))?.AsObject();
                    var tracks = mNode?["tracks"]?.AsArray();
                    if (tracks != null)
                    {
                        foreach (var t in tracks.Take(600))
                        {
                            string id = t?["id"]?.ToString() ?? "";
                            string title = t?["title"]?.GetValue<string>() ?? "";
                            string artist = t?["artist"]?.GetValue<string>() ?? "";
                            string genre = t?["genre"]?.GetValue<string>() ?? "";
                            if (string.IsNullOrWhiteSpace(title)) continue;
                            list.Add(BuildDoc("music", id, title, artist, $"{artist} {title} {genre} song track music", "tab-music", 0.7));
                        }
                    }
                }
            }
            catch { }
        }

        // 5) PC Settings Encyclopedia, Occasions & Built-in Troubleshooting Capabilities
        if (cfg.IndexToolsAndGuides && _occasions != null)
        {
            try
            {
                foreach (var se in _occasions.GetSettingsEncyclopedia())
                {
                    list.Add(BuildDoc("guide", se.Id, se.Title, se.Category,
                        $"{se.Title}. {se.Category}. {se.WhatItDoes} {se.Advantages} {se.RecommendedForYou}", se.TargetTab, 0.9));
                }
                foreach (var oc in _occasions.GetOccasions())
                {
                    list.Add(BuildDoc("tool", oc.Id, oc.Title, $"Scene • {oc.Badge}",
                        $"{oc.Title}. {oc.Badge}. {oc.Description}", oc.TargetTab, 0.85));
                }
            }
            catch { }
        }

        _cachedDocs = list;
        _docsBuiltUtc = DateTime.UtcNow;
        return list;
    }

    private static SemanticCatalogDoc BuildDoc(string domain, string id, string title, string subtitle, string passage, string targetTab, double qualityBoost)
    {
        string norm = NormalizeTextForTokens($"{title} {subtitle} {passage}");
        return new SemanticCatalogDoc
        {
            Key = $"{domain}:{id}",
            Domain = domain,
            Id = id,
            Title = title,
            Subtitle = subtitle,
            PassageText = passage.Length > 420 ? passage[..420] : passage,
            TargetTab = targetTab,
            QualityBoost = Math.Clamp(qualityBoost, 0, 1.0),
            ContentHash = ComputeFnv1a64(passage),
            NormalizedTokens = TokenizeNormalized(norm)
        };
    }

    public async Task<object> SearchUniversalSemanticAsync(string query, string domain = "all", int limit = 24, IReadOnlyList<SemanticCatalogDoc>? customCorpusForTests = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        string q = (query ?? "").Trim();
        if (string.IsNullOrWhiteSpace(q))
            return new { ok = false, message = "Enter a search query in English, Türkçe, or Deutsch." };

        var cfg = GetConfigSnapshot();
        var corpus = customCorpusForTests ?? EnsureCatalogDocsBuilt(cfg);
        if (!string.IsNullOrWhiteSpace(domain) && !domain.Equals("all", StringComparison.OrdinalIgnoreCase))
            corpus = corpus.Where(d => d.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase)).ToList();

        var (posTerms, negTerms) = ExpandTrilingualQueryConcepts(q, cfg.CrossLingualConceptExpansion);
        string qNorm = NormalizeTextForTokens(q);

        // Compute IDF + average doc length for Okapi BM25
        int nDocs = Math.Max(1, corpus.Count);
        double avgDl = corpus.Count > 0 ? Math.Max(1.0, corpus.Average(d => d.NormalizedTokens.Length)) : 12.0;
        var dfMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var term in posTerms)
        {
            int df = 0;
            foreach (var d in corpus)
                if (d.NormalizedTokens.Contains(term, StringComparer.OrdinalIgnoreCase)) df++;
            dfMap[term] = df;
        }

        // Optional CPU INT8 Neural BGE-M3 (1024-dim) / E5-Small (384-dim) Embeddings (0 MB GPU VRAM)
        float[]? queryVec = null;
        bool usedNeural = false;
        bool isBge = IsActiveModelBgeM3;
        if (cfg.SemanticSearchEnabled && cfg.UseNeuralOnnxWhenInstalled && await EnsureOnnxSessionLoadedAsync(ct))
        {
            queryVec = ComputeNeuralEmbedding(isBge ? q : ("query: " + q));
            if (queryVec != null)
            {
                usedNeural = true;
                int newlyEmbedded = 0;
                // Cap per-query cold embedding budget to keep latency crisp; 16x padded mini-batch ONNX inference
                var uncachedDocs = new List<SemanticCatalogDoc>(256);
                foreach (var doc in corpus)
                {
                    if (_docEmbeddings.TryGetValue(doc.Key, out var existing) && existing.Hash == doc.ContentHash && existing.Vec.Length == queryVec.Length)
                        continue;
                    uncachedDocs.Add(doc);
                    if (uncachedDocs.Count >= 256) break;
                }

                if (uncachedDocs.Count > 0)
                {
                    var passages = new string[uncachedDocs.Count];
                    for (int i = 0; i < uncachedDocs.Count; i++)
                        passages[i] = isBge ? uncachedDocs[i].PassageText : ("passage: " + uncachedDocs[i].PassageText);

                    var batchVecs = EmbedBatchOnnx(passages, maxBatchSize: 16);
                    for (int i = 0; i < uncachedDocs.Count; i++)
                    {
                        var dVec = batchVecs[i];
                        if (dVec != null)
                        {
                            _docEmbeddings[uncachedDocs[i].Key] = (uncachedDocs[i].ContentHash, dVec);
                            newlyEmbedded++;
                        }
                    }
                    if (newlyEmbedded > 0) SaveEmbeddingCacheToDisk();
                }
            }
        }

        var scored = new List<(SemanticCatalogDoc Doc, double FinalScore, double NeuralCos, double Bm25Norm, List<string> MatchedConcepts)>(corpus.Count);
        double maxBm25 = 0.001;
        var rawBm25 = new double[corpus.Count];
        var matchedLists = new List<string>[corpus.Count];
        var negatedFlags = new bool[corpus.Count];

        for (int idx = 0; idx < corpus.Count; idx++)
        {
            var doc = corpus[idx];
            var matched = new List<string>(4);
            matchedLists[idx] = matched;

            if (negTerms.Count > 0 && doc.NormalizedTokens.Any(t => negTerms.Contains(t)))
            {
                negatedFlags[idx] = true;
                continue;
            }

            double bm25 = 0;
            if (!string.IsNullOrEmpty(qNorm) && doc.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                bm25 += 9.5;
                matched.Add("Exact Title");
            }

            double dl = doc.NormalizedTokens.Length;
            foreach (var term in posTerms)
            {
                bool inDoc = doc.NormalizedTokens.Contains(term, StringComparer.OrdinalIgnoreCase);
                bool prefixMatch = !inDoc && term.Length >= 4 && doc.NormalizedTokens.Any(dt => dt.StartsWith(term, StringComparison.OrdinalIgnoreCase) || term.StartsWith(dt, StringComparison.OrdinalIgnoreCase) && dt.Length >= 4);
                if (!inDoc && !prefixMatch) continue;

                double tf = inDoc ? 1.4 : 0.75;
                if (doc.Title.Contains(term, StringComparison.OrdinalIgnoreCase)) tf += 1.3;
                int df = dfMap.TryGetValue(term, out int c) ? c : 1;
                double idf = Math.Log(1.0 + (nDocs - df + 0.5) / (df + 0.5));
                const double k1 = 1.5;
                const double b = 0.75;
                bm25 += idf * ((tf * (k1 + 1.0)) / (tf + k1 * (1.0 - b + b * (dl / avgDl))));
                if (matched.Count < 4) matched.Add(term);
            }

            rawBm25[idx] = bm25;
            if (bm25 > maxBm25) maxBm25 = bm25;
        }

        for (int idx = 0; idx < corpus.Count; idx++)
        {
            if (negatedFlags[idx]) continue;
            var doc = corpus[idx];
            double bm25Norm = rawBm25[idx] / maxBm25;
            double neuralCos = 0;
            bool hasDocVec = false;

            if (usedNeural && queryVec != null && _docEmbeddings.TryGetValue(doc.Key, out var emb) && emb.Vec.Length == queryVec.Length)
            {
                hasDocVec = true;
                // BGE-M3 cosine similarity falls in [0.42, 0.84]; E5 falls in [0.68, 0.92]
                float rawCos = CosineDotProductSimd(queryVec, emb.Vec);
                neuralCos = isBge
                    ? Math.Clamp((rawCos - 0.42) / 0.42, 0.0, 1.0)
                    : Math.Clamp((rawCos - 0.68) / 0.24, 0.0, 1.0);
            }

            double finalScore = hasDocVec
                ? (0.68 * neuralCos) + (0.27 * bm25Norm) + (0.05 * doc.QualityBoost)
                : (0.90 * bm25Norm) + (0.10 * (rawBm25[idx] > 0 ? doc.QualityBoost : 0));

            double threshold = hasDocVec ? 0.24 : 0.08;
            if (finalScore >= threshold && (rawBm25[idx] > 0 || neuralCos >= 0.35))
                scored.Add((doc, finalScore, neuralCos, bm25Norm, matchedLists[idx]));
        }

        var top = scored
            .OrderByDescending(x => x.FinalScore)
            .Take(Math.Clamp(limit, 1, 80))
            .Select(x => new
            {
                domain = x.Doc.Domain,
                id = x.Doc.Id,
                title = x.Doc.Title,
                subtitle = x.Doc.Subtitle,
                targetTab = x.Doc.TargetTab,
                scorePct = (int)Math.Round(Math.Clamp(x.FinalScore * 100.0, 1, 99)),
                neuralScorePct = usedNeural ? (int)Math.Round(x.NeuralCos * 100.0) : 0,
                lexicalScorePct = (int)Math.Round(x.Bm25Norm * 100.0),
                matchedConcepts = x.MatchedConcepts
            })
            .ToList();

        sw.Stop();
        return new
        {
            ok = true,
            query = q,
            mode = usedNeural ? (isBge ? "neural_bge_m3_int8_hybrid" : "neural_e5_int8_hybrid") : "trilingual_bm25_concept_graph",
            elapsedMs = sw.ElapsedMilliseconds,
            expandedPositiveCount = posTerms.Count,
            negatedTerms = negTerms.ToArray(),
            totalIndexed = corpus.Count,
            hits = top
        };
    }

    // =========================================================================
    // 2. SMART CINEMA SYNC: WHISPER OFFLINE .SRT & VOICE-ACTIVITY AUTO-ALIGNER
    // =========================================================================

    private static string ResolveFfmpegExe()
    {
        string resolved = UniversalPlatformResolver.ResolveToolExe("ffmpeg", PcProfileManager.Current.FfmpegExe);
        if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved)) return resolved;
        if (File.Exists(ProcessRunner.FfmpegExe)) return ProcessRunner.FfmpegExe;
        string jf = Path.Combine(ProcessRunner.GameToolsDir, @"JellyfinServer\jellyfin\ffmpeg.exe");
        if (File.Exists(jf)) return jf;
        string local = Path.Combine(ProcessRunner.GameToolsDir, @"Tools\ffmpeg.exe");
        return File.Exists(local) ? local : "";
    }

    private static (string ExePath, string ModelPath) ResolveLocalWhisperPaths()
    {
        string[] whisperDirs =
        {
            Path.Combine(ProcessRunner.GameToolsDir, "LocalAI", "whisper-cpp"),
            Path.Combine(ProcessRunner.GameToolsDir, "LocalAI", "whisper")
        };
        string exe = "";
        string model = "";
        foreach (var whisperDir in whisperDirs)
        {
            if (!Directory.Exists(whisperDir)) continue;
            if (string.IsNullOrEmpty(exe))
            {
                string[] exeCandidates =
                {
                    Path.Combine(whisperDir, "whisper-cli.exe"),
                    Path.Combine(whisperDir, "Release", "whisper-cli.exe"),
                    Path.Combine(whisperDir, "main.exe")
                };
                exe = exeCandidates.FirstOrDefault(File.Exists)
                    ?? Directory.EnumerateFiles(whisperDir, "whisper-cli.exe", SearchOption.AllDirectories).FirstOrDefault()
                    ?? "";
            }
            if (string.IsNullOrEmpty(model))
            {
                model = Directory.EnumerateFiles(whisperDir, "*.bin", SearchOption.AllDirectories)
                    .Where(f => Path.GetFileName(f).StartsWith("ggml-", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => new FileInfo(f).Length)
                    .FirstOrDefault() ?? "";
            }
        }
        if (string.IsNullOrEmpty(exe))
            exe = UniversalPlatformResolver.FindViaPackageManagersAndPath("whisper-cli.exe", "*whisper*") ?? "";
        return (exe, model);
    }

    private static string ResolveVideoFile(string pathOrFolder)
    {
        if (File.Exists(pathOrFolder)) return pathOrFolder;
        if (Directory.Exists(pathOrFolder))
        {
            var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".avi", ".webm", ".m2ts", ".mov", ".m4v" };
            return Directory.EnumerateFiles(pathOrFolder, "*.*", SearchOption.AllDirectories)
                .Where(f => exts.Contains(Path.GetExtension(f)))
                .OrderByDescending(f => new FileInfo(f).Length)
                .FirstOrDefault() ?? "";
        }
        return "";
    }

    public List<object> GetFilmSubtitleFiles(string videoPathOrFolder)
    {
        string video = ResolveVideoFile(videoPathOrFolder);
        var result = new List<object>();
        if (string.IsNullOrEmpty(video) || !File.Exists(video)) return result;

        string dir = Path.GetDirectoryName(video)!;
        string stem = Path.GetFileNameWithoutExtension(video);
        foreach (var fp in Directory.EnumerateFiles(dir, "*.srt", SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileName(fp);
            if (!name.StartsWith(stem, StringComparison.OrdinalIgnoreCase) && Directory.EnumerateFiles(dir, "*.mkv").Count() + Directory.EnumerateFiles(dir, "*.mp4").Count() > 1)
                continue;
            result.Add(new
            {
                fileName = name,
                filePath = fp,
                sizeKb = Math.Round(new FileInfo(fp).Length / 1024.0, 1),
                hasAlignBackup = File.Exists(fp + ".ucc_align_bak")
            });
        }
        return result;
    }

    public async Task<object> GenerateOfflineWhisperSrtAsync(string videoPathOrFolder, string? lang = null, int? audioStreamIndex = null, CancellationToken ct = default)
    {
        string video = ResolveVideoFile(videoPathOrFolder);
        if (string.IsNullOrEmpty(video) || !File.Exists(video))
            return new { ok = false, message = "Video file not found on disk." };

        string ffmpeg = ResolveFfmpegExe();
        if (string.IsNullOrEmpty(ffmpeg))
            return new { ok = false, message = "FFmpeg is not installed yet — install FFmpeg in System, Setup & Help → Companion Setup Hub." };

        var (whisperExe, whisperModel) = ResolveLocalWhisperPaths();
        if (string.IsNullOrEmpty(whisperExe) || string.IsNullOrEmpty(whisperModel))
        {
            return new
            {
                ok = false,
                needsWhisperInstall = true,
                message = "Local Whisper STT is not installed yet — click '1-Click Install Local Whisper' in System, Setup & Help → Profiles, Remote & Voice (or Companion Setup) to generate 100% offline .SRT subtitles!"
            };
        }

        string effLang = string.IsNullOrWhiteSpace(lang) ? GetConfigSnapshot().WhisperDefaultLang : lang.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(effLang)) effLang = "auto";

        string tmpWav = Path.Combine(Path.GetTempPath(), $"ucc_whisper_{Guid.NewGuid():N}.wav");
        string tmpOutPrefix = Path.Combine(Path.GetTempPath(), $"ucc_wsrt_{Guid.NewGuid():N}");
        try
        {
            var ffArgs = new List<string> { "-y", "-i", video };
            if (audioStreamIndex.HasValue && audioStreamIndex.Value >= 0)
            {
                ffArgs.Add("-map");
                ffArgs.Add($"0:a:{audioStreamIndex.Value}");
            }
            ffArgs.AddRange(new[] { "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", tmpWav });

            var ffRes = await _runner.RunProcessAsync(ffmpeg, ffArgs, 300_000, logActivity: true, logTitle: $"Whisper Audio Extract: {Path.GetFileName(video)}");
            if (!ffRes.Ok || !File.Exists(tmpWav))
                return new { ok = false, message = $"FFmpeg audio extraction failed: {ffRes.Combined}" };

            int threads = Math.Clamp(Environment.ProcessorCount - 2, 2, 8);
            var wArgs = new List<string>
            {
                "-m", whisperModel,
                "-f", tmpWav,
                "-t", threads.ToString(CultureInfo.InvariantCulture),
                "-l", effLang,
                "-osrt",
                "-of", tmpOutPrefix
            };

            var wRes = await _runner.RunProcessAsync(whisperExe, wArgs, 1_200_000, logActivity: true, logTitle: $"Offline Whisper .SRT ({effLang.ToUpperInvariant()}): {Path.GetFileName(video)}");
            string generatedSrt = tmpOutPrefix + ".srt";
            if (!File.Exists(generatedSrt))
                return new { ok = false, message = $"Whisper transcription did not produce an .SRT output: {wRes.Combined}" };

            string srtContent = await File.ReadAllTextAsync(generatedSrt, Encoding.UTF8, ct);
            string langSuffix = effLang == "auto" ? "whisper" : effLang;
            string destSrt = Path.Combine(Path.GetDirectoryName(video)!, $"{Path.GetFileNameWithoutExtension(video)}.{langSuffix}.srt");
            if (File.Exists(destSrt))
                File.Copy(destSrt, destSrt + ".ucc_whisper_bak", overwrite: true);

            await File.WriteAllTextAsync(destSrt, srtContent, new UTF8Encoding(false), ct);
            _cinema?.InvalidateFilmsCache();

            LiveEventBus.Emit(
                category: "download_finished",
                title: $"Offline Whisper .SRT Generated ({langSuffix.ToUpperInvariant()})",
                summary: $"Saved {Path.GetFileName(destSrt)}",
                severity: "success",
                refreshTargets: new[] { "cinema" },
                source: "Whisper Subtitle Studio");

            return new
            {
                ok = true,
                srtPath = destSrt,
                fileName = Path.GetFileName(destSrt),
                lang = langSuffix,
                cueCount = ParseSrtCues(srtContent).Count,
                message = $"Generated offline Whisper subtitle: {Path.GetFileName(destSrt)}!"
            };
        }
        finally
        {
            try { if (File.Exists(tmpWav)) File.Delete(tmpWav); } catch { }
            try { if (File.Exists(tmpOutPrefix + ".srt")) File.Delete(tmpOutPrefix + ".srt"); } catch { }
        }
    }

    [GeneratedRegex(@"(?ms)^\s*(\d+)\s*\r?\n\s*(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})\s*-->\s*(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})[^\r\n]*\r?\n(.*?)(?=\r?\n\s*\r?\n\s*\d+\s*\r?\n|\z)")]
    private static partial Regex SrtBlockRx();

    [GeneratedRegex(@"(?:-\s*|(?:\bno|\bnot|\bwithout|\bkein|\bkeine|\bohne)\s+)([\p{L}\p{N}]+)")]
    private static partial Regex EnDeNegationRx();

    [GeneratedRegex(@"([\p{L}\p{N}]+)\s+(?:olmayan|olmasın|hariç|dışında|istemiyorum)")]
    private static partial Regex TrNegationRx();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRx();

    [GeneratedRegex(@"<[^>]+>|\{\\[^}]+\}")]
    private static partial Regex SrtTagStripRx();

    [GeneratedRegex(@"(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})\s*-->\s*(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})")]
    private static partial Regex SrtTimestampRangeRx();

    [GeneratedRegex(@"(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})")]
    private static partial Regex SrtSingleTimestampRx();

    [GeneratedRegex(@"silence_end:\s*(\d+(?:\.\d+)?)")]
    private static partial Regex SilenceEndRx();

    [GeneratedRegex(@"(?i)(^\s*[\[\(♪♫].*[\]\)♪♫]\s*$|subtitles?\s+by|translated\s+by|synced\s+by|opensubtitles|subdl|podnapisi|yify|www\.|çeviri\s*:)")]
    private static partial Regex NonSpeechCueRx();

    public static List<SrtCueItem> ParseSrtCues(string srtContent)
    {
        var list = new List<SrtCueItem>();
        if (string.IsNullOrWhiteSpace(srtContent)) return list;

        foreach (Match m in SrtBlockRx().Matches(srtContent))
        {
            int idx = int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ix) ? ix : (list.Count + 1);
            long start = ToMillis(m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value, m.Groups[5].Value);
            long end = ToMillis(m.Groups[6].Value, m.Groups[7].Value, m.Groups[8].Value, m.Groups[9].Value);
            string text = m.Groups[10].Value.Trim();
            string stripped = SrtTagStripRx().Replace(text, "").Trim();
            bool spoken = stripped.Length >= 3 && !NonSpeechCueRx().IsMatch(stripped);
            list.Add(new SrtCueItem(idx, start, end, text, spoken));
        }
        return list;
    }

    private static long ToMillis(string h, string m, string s, string msRaw)
    {
        long hh = long.Parse(h, CultureInfo.InvariantCulture);
        long mm = long.Parse(m, CultureInfo.InvariantCulture);
        long ss = long.Parse(s, CultureInfo.InvariantCulture);
        string padMs = msRaw.PadRight(3, '0')[..3];
        long ms = long.Parse(padMs, CultureInfo.InvariantCulture);
        return (((hh * 60 + mm) * 60) + ss) * 1000L + ms;
    }

    private static string FormatSrtTimestamp(long totalMs)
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

    public static string ShiftSrtTimestamps(string srtContent, int deltaMs)
    {
        if (string.IsNullOrEmpty(srtContent) || deltaMs == 0) return srtContent;
        return SrtTimestampRangeRx().Replace(
            srtContent,
            m =>
            {
                long start = Math.Max(0L, ToMillis(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value) + deltaMs);
                long end = Math.Max(start + 120L, ToMillis(m.Groups[5].Value, m.Groups[6].Value, m.Groups[7].Value, m.Groups[8].Value) + deltaMs);
                return $"{FormatSrtTimestamp(start)} --> {FormatSrtTimestamp(end)}";
            });
    }

    public static int EstimateSpeechDriftOffsetMs(IReadOnlyList<long> audioSpeechOnsetsMs, IReadOnlyList<SrtCueItem> srtCues, long windowStartMs = 0L, long windowEndMs = 300_000L)
    {
        var spokenCues = srtCues
            .Where(c => c.IsSpokenDialogue && c.StartMs >= Math.Max(0L, windowStartMs - 15_000L) && c.StartMs <= windowEndMs + 15_000L)
            .Take(28)
            .ToList();
        var onsets = audioSpeechOnsetsMs
            .Where(t => t >= Math.Max(250L, windowStartMs) && t <= windowEndMs)
            .Take(72)
            .ToList();
        if (spokenCues.Count == 0 || onsets.Count == 0) return 0;

        // Histogram / Parzen-window vote over candidate shifts in [-15000ms, +15000ms]
        int bestShift = 0;
        double bestScore = -1;
        for (int candidate = -15000; candidate <= 15000; candidate += 50)
        {
            double score = 0;
            foreach (var cue in spokenCues)
            {
                long shifted = cue.StartMs + candidate;
                long minDiff = long.MaxValue;
                foreach (var onset in onsets)
                {
                    long d = Math.Abs(shifted - onset);
                    if (d < minDiff) minDiff = d;
                }
                if (minDiff <= 750)
                    score += 1.0 - (minDiff / 750.0);
            }
            // Slight tie-break preference toward smaller magnitude shifts
            score -= Math.Abs(candidate) * 0.00001;
            if (score > bestScore)
            {
                bestScore = score;
                bestShift = candidate;
            }
        }
        return bestShift;
    }

    public static int EstimateAudioToAudioOffsetMs(IReadOnlyList<long> primaryOnsetsMs, IReadOnlyList<long> dubOnsetsMs)
    {
        if (primaryOnsetsMs.Count == 0 || dubOnsetsMs.Count == 0) return 0;
        var prim = primaryOnsetsMs.Take(80).ToList();
        var dub = dubOnsetsMs.Take(80).ToList();

        int bestShift = 0;
        double bestScore = -1;
        for (int candidate = -15000; candidate <= 15000; candidate += 25)
        {
            double score = 0;
            foreach (var dOnset in dub)
            {
                long shifted = dOnset + candidate;
                long minDiff = long.MaxValue;
                foreach (var pOnset in prim)
                {
                    long diff = Math.Abs(shifted - pOnset);
                    if (diff < minDiff) minDiff = diff;
                }
                if (minDiff <= 600)
                    score += 1.0 - (minDiff / 600.0);
            }
            score -= Math.Abs(candidate) * 0.00001;
            if (score > bestScore)
            {
                bestScore = score;
                bestShift = candidate;
            }
        }
        return bestShift;
    }

    private async Task<(List<long> OnsetsMs, string Method)> DetectAudioTrackSpeechOnsetsMsAsync(
        string mediaPath,
        string ffmpegExe,
        string audioStreamMap,
        int windowStartSec,
        int windowDurationSec,
        CancellationToken ct)
    {
        long baseOffsetMs = Math.Max(0, windowStartSec) * 1000L;
        var (whisperExe, whisperModel) = ResolveLocalWhisperPaths();

        // 1) Prefer neural speech onset timestamps via whisper-cli.exe -oj when installed!
        if (!string.IsNullOrEmpty(whisperExe) && File.Exists(whisperExe)
            && !string.IsNullOrEmpty(whisperModel) && File.Exists(whisperModel))
        {
            string tmpWav = Path.Combine(Path.GetTempPath(), $"ucc_align_wav_{Guid.NewGuid():N}.wav");
            string tmpJsonPrefix = Path.Combine(Path.GetTempPath(), $"ucc_align_oj_{Guid.NewGuid():N}");
            string tmpJsonFile = tmpJsonPrefix + ".json";
            try
            {
                var exArgs = new List<string>
                {
                    "-y",
                    "-ss", Math.Max(0, windowStartSec).ToString(CultureInfo.InvariantCulture),
                    "-t", Math.Clamp(windowDurationSec, 30, 300).ToString(CultureInfo.InvariantCulture),
                    "-i", mediaPath,
                    "-map", audioStreamMap,
                    "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le",
                    tmpWav
                };
                var exRes = await _runner.RunProcessAsync(ffmpegExe, exArgs, 60_000, logActivity: false);
                if (exRes.Ok && File.Exists(tmpWav) && new FileInfo(tmpWav).Length > 4096)
                {
                    int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
                    var wArgs = new[]
                    {
                        "-m", whisperModel,
                        "-f", tmpWav,
                        "-t", threads.ToString(CultureInfo.InvariantCulture),
                        "-l", "auto",
                        "-oj",
                        "-of", tmpJsonPrefix
                    };
                    var wRes = await _runner.RunProcessAsync(whisperExe, wArgs, 90_000, logActivity: true,
                        logTitle: $"Whisper -oj Speech Onset Scan ({audioStreamMap}): {Path.GetFileName(mediaPath)}");
                    if (wRes.Ok && File.Exists(tmpJsonFile))
                    {
                        var whisperOnsets = new List<long>();
                        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(tmpJsonFile, Encoding.UTF8, ct));
                        if (doc.RootElement.TryGetProperty("transcription", out var trArr) && trArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var seg in trArr.EnumerateArray())
                            {
                                string txt = seg.TryGetProperty("text", out var tEl) ? (tEl.GetString() ?? "").Trim() : "";
                                if (txt.Length < 2 || NonSpeechCueRx().IsMatch(txt) || txt.Equals("[BLANK_AUDIO]", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                long? segFromMs = null;
                                if (seg.TryGetProperty("offsets", out var offEl) && offEl.ValueKind == JsonValueKind.Object
                                    && offEl.TryGetProperty("from", out var fromEl) && fromEl.ValueKind == JsonValueKind.Number)
                                {
                                    segFromMs = fromEl.GetInt64();
                                }
                                else if (seg.TryGetProperty("timestamps", out var tsEl) && tsEl.ValueKind == JsonValueKind.Object
                                    && tsEl.TryGetProperty("from", out var tsFrom) && tsFrom.ValueKind == JsonValueKind.String)
                                {
                                    var tm = SrtSingleTimestampRx().Match(tsFrom.GetString() ?? "");
                                    if (tm.Success)
                                        segFromMs = ToMillis(tm.Groups[1].Value, tm.Groups[2].Value, tm.Groups[3].Value, tm.Groups[4].Value);
                                }

                                if (segFromMs.HasValue && segFromMs.Value >= 0)
                                    whisperOnsets.Add(baseOffsetMs + segFromMs.Value);
                            }
                        }

                        if (whisperOnsets.Count >= 2)
                            return (whisperOnsets.Distinct().OrderBy(x => x).ToList(), "whisper_cli_oj_speech_onset");
                    }
                }
            }
            catch { }
            finally
            {
                try { if (File.Exists(tmpWav)) File.Delete(tmpWav); } catch { }
                try { if (File.Exists(tmpJsonFile)) File.Delete(tmpJsonFile); } catch { }
            }
        }

        // 2) Universal Speech-Band Voice-Activity Detection (FFmpeg silencedetect) Fallback
        var vadArgs = new[]
        {
            "-hide_banner",
            "-ss", Math.Max(0, windowStartSec).ToString(CultureInfo.InvariantCulture),
            "-t", Math.Clamp(windowDurationSec, 30, 300).ToString(CultureInfo.InvariantCulture),
            "-i", mediaPath,
            "-map", audioStreamMap,
            "-vn",
            "-af", "highpass=f=220,lowpass=f=3600,silencedetect=n=-30dB:d=0.35",
            "-f", "null", "-"
        };
        var ffRes = await _runner.RunProcessAsync(
            ffmpegExe,
            vadArgs,
            45_000,
            logActivity: true,
            logTitle: $"Voice-Activity Speech Onset Scan ({audioStreamMap}): {Path.GetFileName(mediaPath)}");

        var onsetsMs = new List<long>();
        foreach (Match sm in SilenceEndRx().Matches(ffRes.Combined ?? ""))
        {
            if (double.TryParse(sm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec))
                onsetsMs.Add(baseOffsetMs + (long)Math.Round(sec * 1000.0));
        }
        if (onsetsMs.Count == 0 && baseOffsetMs == 0) onsetsMs.Add(0);
        return (onsetsMs.Distinct().OrderBy(x => x).ToList(), "ffmpeg_voice_band_vad");
    }

    public async Task<object> AutoAlignSubtitleAsync(string videoPathOrFolder, string? subPath = null, int? manualShiftMs = null, bool dryRun = false, CancellationToken ct = default)
    {
        string video = ResolveVideoFile(videoPathOrFolder);
        string targetSub = (subPath ?? "").Trim();
        bool extractedEmbeddedSub = false;

        if (string.IsNullOrEmpty(targetSub) && !string.IsNullOrEmpty(video) && File.Exists(video))
        {
            string dir = Path.GetDirectoryName(video)!;
            string stem = Path.GetFileNameWithoutExtension(video);
            targetSub = Directory.EnumerateFiles(dir, "*.srt", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(f => Path.GetFileName(f).StartsWith(stem, StringComparison.OrdinalIgnoreCase))
                ?? Directory.EnumerateFiles(dir, "*.srt", SearchOption.TopDirectoryOnly).FirstOrDefault()
                ?? "";
        }

        // Automatically extract embedded .MKV / container subtitle stream (0:s:0) via FFmpeg when no external .SRT exists!
        if ((string.IsNullOrEmpty(targetSub) || !File.Exists(targetSub)) && !string.IsNullOrEmpty(video) && File.Exists(video))
        {
            string ffmpegForExtract = UniversalPlatformResolver.ResolveToolExe("ffmpeg", PcProfileManager.Current.FfmpegExe);
            if (string.IsNullOrWhiteSpace(ffmpegForExtract) || !File.Exists(ffmpegForExtract))
                ffmpegForExtract = ResolveFfmpegExe();

            if (!string.IsNullOrWhiteSpace(ffmpegForExtract) && File.Exists(ffmpegForExtract))
            {
                string dir = Path.GetDirectoryName(video)!;
                string stem = Path.GetFileNameWithoutExtension(video);
                string candidateExtracted = Path.Combine(dir, $"{stem}.extracted.srt");
                var exSubRes = await _runner.RunProcessAsync(
                    ffmpegForExtract,
                    new[] { "-y", "-i", video, "-map", "0:s:0", "-c:s", "srt", candidateExtracted },
                    45_000,
                    logActivity: true,
                    logTitle: $"Extract Embedded Subtitle (0:s:0): {Path.GetFileName(video)}");

                if (exSubRes.Ok && File.Exists(candidateExtracted) && new FileInfo(candidateExtracted).Length > 32)
                {
                    targetSub = candidateExtracted;
                    extractedEmbeddedSub = true;
                    _cinema?.InvalidateFilmsCache();
                }
                else
                {
                    try { if (File.Exists(candidateExtracted)) File.Delete(candidateExtracted); } catch { }
                }
            }
        }

        if (string.IsNullOrEmpty(targetSub) || !File.Exists(targetSub))
            return new { ok = false, message = "No external .SRT or extractable embedded text subtitle track (0:s:0) found — fetch an .SRT or run Offline Whisper .SRT first." };

        var (durSec, videoFps, _, subStreamCount) = !string.IsNullOrEmpty(video) && File.Exists(video)
            ? await UniversalSubtitleMatchAndSyncEngine.ProbeVideoTimingFastAsync(_runner, video)
            : (0.0, 23.976, false, 0);

        string rawSrt = await File.ReadAllTextAsync(targetSub, Encoding.UTF8, ct);
        var (cleanNormalizedSrt, hadAdSpam, _) = UniversalSubtitleMatchAndSyncEngine.NormalizeAndCleanSubtitleToSrt(rawSrt, videoFps);
        var cues = ParseSrtCues(cleanNormalizedSrt);
        if (cues.Count == 0)
            return new { ok = false, message = $"{Path.GetFileName(targetSub)} contains 0 valid SRT timestamp cues." };

        int recommendedShiftMs;
        double appliedFpsScale = 1.0;
        string fpsScaleReason = "1:1 Exact Framerate";
        double syncConfidence = 1.0;
        string method;
        int detectedSpeechAnchors = 0;
        bool hasLinearChange;

        if (manualShiftMs.HasValue)
        {
            recommendedShiftMs = Math.Clamp(manualShiftMs.Value, -120_000, 120_000);
            hasLinearChange = recommendedShiftMs != 0 || hadAdSpam;
            method = "manual_offset";
        }
        else
        {
            if (string.IsNullOrEmpty(video) || !File.Exists(video))
                return new { ok = false, message = "Video file required for automatic speech-onset & framerate subtitle alignment." };

            string ffmpeg = UniversalPlatformResolver.ResolveToolExe("ffmpeg", PcProfileManager.Current.FfmpegExe);
            if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
                ffmpeg = ResolveFfmpegExe();
            if (string.IsNullOrEmpty(ffmpeg))
                return new { ok = false, message = "FFmpeg not found — use manual ±ms shift or install FFmpeg in Companion Setup." };

            List<long> refOnsetsMs = new();
            string detectedMethod = "";

            // Layer 3: Embedded Reference Subtitle Track Lock (Text cues < 2s, or DVD VobSub / BluRay PGS packet PTS timestamps!)
            if (subStreamCount > 0 && !extractedEmbeddedSub)
            {
                var (embRefSrt, embLang, _) = await UniversalSubtitleMatchAndSyncEngine.TryExtractEmbeddedTextSubtitleSrtAsync(
                    _runner, video, null, durSec, videoFps, allowAnyFullReference: true);
                if (!string.IsNullOrWhiteSpace(embRefSrt))
                {
                    var embCues = ParseSrtCues(embRefSrt);
                    if (embCues.Count >= 16)
                    {
                        refOnsetsMs = embCues.Where(c => c.IsSpokenDialogue).Select(c => c.StartMs).ToList();
                        detectedMethod = $"embedded_text_ref ({embLang})";
                    }
                }

                if (refOnsetsMs.Count < 16)
                {
                    var pkts = await UniversalSubtitleMatchAndSyncEngine.ExtractEmbeddedSubtitlePacketTimestampsMsAsync(_runner, video);
                    if (pkts.Count >= 16)
                    {
                        refOnsetsMs = pkts;
                        detectedMethod = $"embedded_vobsub_pgs_pts ({pkts.Count} pkts)";
                    }
                }
            }

            // Layer 4: Multi-Window Distributed Speech-Band VAD across 7%..88% of the video (catches 25<->23.976 fps progressive drift!)
            if (refOnsetsMs.Count < 16)
            {
                refOnsetsMs = await UniversalSubtitleMatchAndSyncEngine.DetectDistributedVideoSpeechOnsetsFastAsync(_runner, video, durSec, ffmpeg);
                detectedMethod = "distributed_5win_voice_vad";

                if (refOnsetsMs.Count < 6)
                {
                    long firstSpokenMs = cues.FirstOrDefault(c => c.IsSpokenDialogue)?.StartMs ?? 0L;
                    int winStartSec = (int)Math.Max(0L, (firstSpokenMs / 1000L) - 20L);
                    var (fallbackOnsets, fbMethod) = await DetectAudioTrackSpeechOnsetsMsAsync(video, ffmpeg, "0:a:0", winStartSec, 160, ct);
                    refOnsetsMs = refOnsetsMs.Concat(fallbackOnsets).Distinct().OrderBy(x => x).ToList();
                    detectedMethod = fbMethod;
                }
            }

            detectedSpeechAnchors = refOnsetsMs.Count;
            var linearSol = UniversalSubtitleMatchAndSyncEngine.SolveLinearSubtitleSync(refOnsetsMs, cues);
            appliedFpsScale = linearSol.Scale;
            recommendedShiftMs = linearSol.OffsetMs;
            fpsScaleReason = linearSol.ScaleReason;
            syncConfidence = linearSol.Confidence;
            hasLinearChange = linearSol.HasChange || hadAdSpam;
            method = Math.Abs(appliedFpsScale - 1.0) >= 0.0005
                ? $"{detectedMethod} + {fpsScaleReason}"
                : detectedMethod;
        }

        if (dryRun || !hasLinearChange)
        {
            if (extractedEmbeddedSub)
            {
                LiveEventBus.Emit(
                    category: "action_applied",
                    title: $"Extracted Embedded Subtitle: {Path.GetFileName(targetSub)}",
                    summary: $"Extracted 0:s:0 ({cues.Count} cues) from {Path.GetFileName(video)} via {method}",
                    severity: "success",
                    refreshTargets: new[] { "films", "cinema" },
                    source: "Smart Cinema Sync");
            }
            string scaleInfo = Math.Abs(appliedFpsScale - 1.0) >= 0.0005 ? $" + FPS Stretch ({fpsScaleReason})" : "";
            return new
            {
                ok = true,
                dryRun = true,
                extractedFromEmbedded = extractedEmbeddedSub,
                subPath = targetSub,
                fileName = Path.GetFileName(targetSub),
                recommendedShiftMs,
                appliedFpsScale = Math.Round(appliedFpsScale, 6),
                fpsScaleReason,
                confidence = syncConfidence,
                detectedSpeechAnchors,
                cueCount = cues.Count,
                method,
                hasBackup = File.Exists(targetSub + ".ucc_align_bak"),
                message = !hasLinearChange
                    ? $"{(extractedEmbeddedSub ? "Extracted embedded 0:s:0 subtitle — " : "")}{Path.GetFileName(targetSub)} already aligns cleanly (0 ms drift, 1:1 FPS via {method})!"
                    : $"{(extractedEmbeddedSub ? "Extracted embedded 0:s:0 subtitle & " : "")}Detected {recommendedShiftMs:+#;-#;0} ms offset{scaleInfo} across {cues.Count} cues via {method} (Preview — click Apply to sync .SRT)."
            };
        }

        string bakPath = targetSub + ".ucc_align_bak";
        if (!File.Exists(bakPath))
            File.Copy(targetSub, bakPath, overwrite: false);

        string transformed = UniversalSubtitleMatchAndSyncEngine.TransformSrtTimestampsLinear(cleanNormalizedSrt, appliedFpsScale, recommendedShiftMs);
        await File.WriteAllTextAsync(targetSub, transformed, new UTF8Encoding(false), ct);
        _cinema?.InvalidateFilmsCache();

        string stretchNote = Math.Abs(appliedFpsScale - 1.0) >= 0.0005 ? $" • {fpsScaleReason}" : "";
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Subtitle Synced ({recommendedShiftMs:+#;-#;0} ms{stretchNote})",
            summary: $"Aligned {cues.Count} cues in {Path.GetFileName(targetSub)} via {method}",
            severity: "success",
            beforeValue: "Unaligned .SRT",
            afterValue: $"{recommendedShiftMs:+#;-#;0} ms{stretchNote}",
            refreshTargets: new[] { "films", "cinema", "tv" },
            source: "Smart Cinema Sync");

        return new
        {
            ok = true,
            dryRun = false,
            extractedFromEmbedded = extractedEmbeddedSub,
            subPath = targetSub,
            fileName = Path.GetFileName(targetSub),
            appliedShiftMs = recommendedShiftMs,
            recommendedShiftMs,
            appliedFpsScale = Math.Round(appliedFpsScale, 6),
            fpsScaleReason,
            confidence = syncConfidence,
            detectedSpeechAnchors,
            cueCount = cues.Count,
            method,
            backupPath = bakPath,
            hasBackup = true,
            message = $"Synced {cues.Count} subtitle cues in {Path.GetFileName(targetSub)} ({recommendedShiftMs:+#;-#;0} ms{stretchNote}) via {method} (backup saved)!"
        };
    }

    public async Task<object> AutoAlignDubAudioTrackAsync(string moviePath, string? externalDubPath, double? manualOffsetMs = null, CancellationToken ct = default)
    {
        string video = ResolveVideoFile(moviePath);
        if (string.IsNullOrEmpty(video) || !File.Exists(video))
            return new { ok = false, message = "Movie video file not found on disk." };

        string ffmpeg = UniversalPlatformResolver.ResolveToolExe("ffmpeg", PcProfileManager.Current.FfmpegExe);
        if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
            ffmpeg = ResolveFfmpegExe();
        if (string.IsNullOrEmpty(ffmpeg))
            return new { ok = false, message = "FFmpeg not found — install FFmpeg in Companion Setup Hub to align dubbing audio." };

        string resolvedDubInput = "";
        string dubStreamMap = "0:a:0";
        bool usingEmbeddedSecondTrack = false;
        string dubLangTag = "dub";

        if (!string.IsNullOrWhiteSpace(externalDubPath) && File.Exists(externalDubPath))
        {
            resolvedDubInput = externalDubPath.Trim();
            var mLang = Regex.Match(Path.GetFileNameWithoutExtension(resolvedDubInput), @"\.([a-zA-Z]{2,3})(?:\.synced)?(?:\.dub)?$");
            if (mLang.Success) dubLangTag = mLang.Groups[1].Value.ToLowerInvariant();
        }
        else
        {
            var sidecarDubs = CinemaAndSystemService.DetectFilmDubAudioFiles(video);
            var chosenSidecar = sidecarDubs.FirstOrDefault(d => !d.FileName.Contains(".synced.", StringComparison.OrdinalIgnoreCase))
                             ?? sidecarDubs.FirstOrDefault();
            if (chosenSidecar != null && File.Exists(chosenSidecar.FilePath))
            {
                resolvedDubInput = chosenSidecar.FilePath;
                if (!string.IsNullOrWhiteSpace(chosenSidecar.Lang))
                    dubLangTag = chosenSidecar.Lang.ToLowerInvariant();
            }
            else
            {
                resolvedDubInput = video;
                dubStreamMap = "0:a:1";
                usingEmbeddedSecondTrack = true;
            }
        }

        double appliedOffsetMs;
        string method;
        int primaryAnchors = 0;
        int dubAnchors = 0;

        if (manualOffsetMs.HasValue)
        {
            appliedOffsetMs = Math.Clamp(manualOffsetMs.Value, -120_000.0, 120_000.0);
            method = "manual_offset";
        }
        else
        {
            var (prim1, pMeth) = await DetectAudioTrackSpeechOnsetsMsAsync(video, ffmpeg, "0:a:0", 45, 135, ct);
            var (dub1, dMeth) = await DetectAudioTrackSpeechOnsetsMsAsync(resolvedDubInput, ffmpeg, dubStreamMap, 45, 135, ct);

            if (prim1.Count < 3 || dub1.Count < 3)
            {
                var (prim0, pMeth0) = await DetectAudioTrackSpeechOnsetsMsAsync(video, ffmpeg, "0:a:0", 0, 120, ct);
                var (dub0, dMeth0) = await DetectAudioTrackSpeechOnsetsMsAsync(resolvedDubInput, ffmpeg, dubStreamMap, 0, 120, ct);
                prim1 = prim1.Concat(prim0).Distinct().OrderBy(x => x).ToList();
                dub1 = dub1.Concat(dub0).Distinct().OrderBy(x => x).ToList();
                if (pMeth0.StartsWith("whisper", StringComparison.Ordinal)) pMeth = pMeth0;
                if (dMeth0.StartsWith("whisper", StringComparison.Ordinal)) dMeth = dMeth0;
            }

            if (dub1.Count == 0 && usingEmbeddedSecondTrack)
                return new { ok = false, message = "No secondary embedded dubbing track (0:a:1) or external dubbing audio file found for this movie." };
            if (prim1.Count == 0 || dub1.Count == 0)
                return new { ok = false, message = "Could not detect enough speech onset anchors in primary or dubbing audio — enter a manual ±ms offset." };

            primaryAnchors = prim1.Count;
            dubAnchors = dub1.Count;
            appliedOffsetMs = EstimateAudioToAudioOffsetMs(prim1, dub1);
            method = pMeth == dMeth ? pMeth : $"{pMeth}+{dMeth}";
        }

        string movieDir = Path.GetDirectoryName(video)!;
        string movieStem = Path.GetFileNameWithoutExtension(video);
        string syncedOutPath = Path.Combine(movieDir, $"{movieStem}.{dubLangTag}.synced.dub.mka");
        string tempSyncedPath = Path.Combine(movieDir, $".ucc_dubsync_{Guid.NewGuid():N}.mka");

        double offsetSec = Math.Round(appliedOffsetMs / 1000.0, 3);
        string offsetSecStr = offsetSec.ToString("0.###", CultureInfo.InvariantCulture);

        var ffArgs = new List<string> { "-y" };
        if (offsetSec >= 0)
        {
            ffArgs.AddRange(new[] { "-itsoffset", offsetSecStr, "-i", resolvedDubInput });
        }
        else
        {
            string trimLeadSec = Math.Abs(offsetSec).ToString("0.###", CultureInfo.InvariantCulture);
            ffArgs.AddRange(new[] { "-ss", trimLeadSec, "-itsoffset", "0", "-i", resolvedDubInput });
        }
        ffArgs.AddRange(new[] { "-vn", "-sn", "-map", dubStreamMap, "-c:a", "copy", tempSyncedPath });

        try
        {
            var remuxRes = await _runner.RunProcessAsync(
                ffmpeg,
                ffArgs,
                180_000,
                logActivity: true,
                logTitle: $"Align Dub Audio ({appliedOffsetMs:+0.#;-0.#;0} ms): {Path.GetFileName(syncedOutPath)}");

            if (!remuxRes.Ok || !File.Exists(tempSyncedPath) || new FileInfo(tempSyncedPath).Length < 1024)
            {
                try { if (File.Exists(tempSyncedPath)) File.Delete(tempSyncedPath); } catch { }
                return new { ok = false, message = $"FFmpeg dub alignment remux failed: {remuxRes.Combined}" };
            }

            File.Move(tempSyncedPath, syncedOutPath, overwrite: true);
            _cinema?.InvalidateFilmsCache();

            LiveEventBus.Emit(
                category: "action_applied",
                title: $"Dubbing Audio Synced ({appliedOffsetMs:+0;-0;0} ms)",
                summary: $"Wrote lossless synced dub sidecar {Path.GetFileName(syncedOutPath)} via {method}",
                severity: "success",
                beforeValue: usingEmbeddedSecondTrack ? "Embedded 0:a:1" : Path.GetFileName(resolvedDubInput),
                afterValue: $"{Path.GetFileName(syncedOutPath)} ({appliedOffsetMs:+0;-0;0} ms)",
                refreshTargets: new[] { "films", "cinema" },
                source: "Smart Cinema Dub Sync");

            return new
            {
                ok = true,
                moviePath = video,
                sourceDub = usingEmbeddedSecondTrack ? "0:a:1 (Embedded)" : resolvedDubInput,
                syncedDubPath = syncedOutPath,
                fileName = Path.GetFileName(syncedOutPath),
                appliedOffsetMs = Math.Round(appliedOffsetMs, 1),
                offsetSeconds = offsetSec,
                primarySpeechAnchors = primaryAnchors,
                dubSpeechAnchors = dubAnchors,
                method,
                message = $"Synced dubbing audio by {appliedOffsetMs:+0;-0;0} ms ({method}) -> {Path.GetFileName(syncedOutPath)}!"
            };
        }
        finally
        {
            try { if (File.Exists(tempSyncedPath)) File.Delete(tempSyncedPath); } catch { }
        }
    }

    public object RollbackAlignedSubtitle(string subPath)
    {
        if (string.IsNullOrWhiteSpace(subPath))
            return new { ok = false, message = "Subtitle path required." };
        string bak = subPath + ".ucc_align_bak";
        if (!File.Exists(bak))
            return new { ok = false, message = "No alignment backup (.ucc_align_bak) exists for this subtitle file." };

        File.Copy(bak, subPath, overwrite: true);
        File.Delete(bak);
        return new { ok = true, subPath, message = $"Restored original unshifted subtitle: {Path.GetFileName(subPath)}!" };
    }

    // =========================================================================
    // 3. LIVE TIME-SYNCED KARAOKE LYRICS (LOCAL .LRC -> CACHE -> LRCLIB.NET)
    // =========================================================================

    [GeneratedRegex(@"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex LrcTimestampRx();

    [GeneratedRegex(@"(?i)\[offset:\s*([+-]?\d+)\s*\]")]
    private static partial Regex LrcOffsetHeaderRx();

    [GeneratedRegex(@"^\d+\s*[\.\-]\s*")]
    private static partial Regex TrackNumberPrefixRx();

    [GeneratedRegex(@"(?i)\s*[\(\[]\s*(?:official\s*(?:music\s*)?(?:video|audio|lyric\s*video|lyrics?|visualizer|hd|4k)|music\s*video|lyric\s*video|lyrics?|visualizer|audio(?:\s*only)?|hd|hq|4k(?:\s*remaster(?:ed)?)?|remastered(?:\s*\d{4})?|explicit|clean\s*version|full\s*hd|1080p|720p|prod\.?\s*by[^\)\]]*|[^\)\]]*version\s*officielle)\s*[\)\]]")]
    private static partial Regex YoutubeMusicNoiseTagRx();

    [GeneratedRegex(@"(?i)\s*(?:-\s*Topic|VEVO)\s*$")]
    private static partial Regex YoutubeArtistChannelSuffixRx();

    [GeneratedRegex(@"(?i)\s*(?:[\(\[]\s*(?:feat\.?|ft\.?|featuring)\s+[^\)\]]+[\)\]]|\b(?:feat\.?|ft\.?|featuring)\s+.+)$")]
    private static partial Regex FeaturingClauseRx();

    [GeneratedRegex(@"(?i)\.(mp3|flac|m4a|opus|ogg|wav|aac|webm)$")]
    private static partial Regex AudioFileExtRx();

    /// <summary>
    /// Cleans noisy YouTube / yt-dlp / SoundCloud / local filename metadata ("The Weeknd - Topic",
    /// "The Weeknd - Blinding Lights (Official Music Video) [4K]") into exact studio (Artist, Title, BaseTitleWithoutFeat)
    /// so LRCLIB &amp; YouTube Music synced lyrics match on the first lookup instead of failing or grabbing the wrong remix.
    /// </summary>
    public static (string CleanArtist, string CleanTitle, string BaseTitleWithoutFeat) CleanMusicTrackMetadataForLyrics(string? rawArtist, string? rawTitle)
    {
        string artist = YoutubeArtistChannelSuffixRx().Replace((rawArtist ?? "").Trim(), "").Trim();
        string title = AudioFileExtRx().Replace((rawTitle ?? "").Trim(), "").Trim();
        title = TrackNumberPrefixRx().Replace(title, "").Trim();
        title = YoutubeMusicNoiseTagRx().Replace(title, " ").Trim();
        title = Regex.Replace(title, @"\s*\|\s*.*$", "").Trim(); // strip trailing " | Channel / Label"
        title = MultiWhitespaceRx().Replace(title, " ").Trim();

        bool genericArtist = string.IsNullOrWhiteSpace(artist)
            || artist.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            || artist.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase)
            || artist.Equals("Various Artists", StringComparison.OrdinalIgnoreCase)
            || artist.Equals("YouTube", StringComparison.OrdinalIgnoreCase)
            || artist.Equals("YouTube Music", StringComparison.OrdinalIgnoreCase);

        // Split "Artist - Song Title" embedded inside title
        var dashMatch = Regex.Match(title, @"^(.{2,48}?)\s+[-–—]\s+(.{2,120})$");
        if (dashMatch.Success)
        {
            string left = YoutubeArtistChannelSuffixRx().Replace(dashMatch.Groups[1].Value.Trim(), "").Trim();
            string right = YoutubeMusicNoiseTagRx().Replace(dashMatch.Groups[2].Value.Trim(), "").Trim();
            if (!string.IsNullOrWhiteSpace(right))
            {
                if (genericArtist)
                {
                    artist = left;
                    title = right;
                }
                else if (left.Equals(artist, StringComparison.OrdinalIgnoreCase)
                      || left.Contains(artist, StringComparison.OrdinalIgnoreCase)
                      || artist.Contains(left, StringComparison.OrdinalIgnoreCase)
                      || !artist.Contains(' ')) // e.g. channel handle "DuaLipa" vs "Dua Lipa - Levitating"
                {
                    if (!artist.Contains(' ') && left.Contains(' '))
                        artist = left;
                    title = right;
                }
            }
        }

        title = YoutubeMusicNoiseTagRx().Replace(title, " ").Trim();
        title = MultiWhitespaceRx().Replace(title, " ").Trim(' ', '-', '–', '—');
        string baseNoFeat = FeaturingClauseRx().Replace(title, "").Trim();
        if (string.IsNullOrWhiteSpace(baseNoFeat)) baseNoFeat = title;

        return (artist, title, baseNoFeat);
    }

    private async Task<double> ProbeAudioFileDurationSecAsync(string? audioFilePath)
    {
        if (string.IsNullOrWhiteSpace(audioFilePath) || !File.Exists(audioFilePath) || !File.Exists(ProcessRunner.FfprobeExe))
            return 0;

        try
        {
            var res = await _runner.RunProcessAsync(
                ProcessRunner.FfprobeExe,
                ["-v", "error", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1", audioFilePath],
                6_000,
                logActivity: false);
            if (res.Ok && double.TryParse((res.StdOut ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 1)
                return Math.Round(d, 2);
        }
        catch { }
        return 0;
    }

    public static string FormatLrcLines(IEnumerable<LyricsLineDto> lines)
    {
        var sb = new StringBuilder();
        foreach (var ln in lines.OrderBy(x => x.TimeSec))
        {
            double clamped = Math.Max(0.0, ln.TimeSec);
            int totalCentis = (int)Math.Round(clamped * 100.0);
            int cs = totalCentis % 100;
            int totalSec = totalCentis / 100;
            int sec = totalSec % 60;
            int min = totalSec / 60;
            sb.Append(string.Create(CultureInfo.InvariantCulture, $"[{min:D2}:{sec:D2}.{cs:D2}] "))
              .Append((ln.Text ?? "").Replace("\r", "").Replace("\n", " ").Trim())
              .Append('\n');
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Solves the intro / music-video vocal entry offset (in ms) between detected audio vocal onsets and LRC lyric lines.
    /// Positive return value (+N ms) means vocals in the audio file start N ms LATER than the LRC timestamps
    /// (e.g. a YouTube Music Video with a 14.5s cinematic intro before the studio song begins).
    /// </summary>
    public static int SolveLrcVocalOnsetOffsetMs(IReadOnlyList<long> audioVocalOnsetsMs, IReadOnlyList<LyricsLineDto> lrcLines)
    {
        var validLines = lrcLines
            .Where(l => !string.IsNullOrWhiteSpace(l.Text) && l.Text != "♪" && !l.Text.StartsWith("[", StringComparison.Ordinal))
            .Take(40)
            .ToList();
        if (validLines.Count < 3 || audioVocalOnsetsMs == null || audioVocalOnsetsMs.Count < 2)
            return 0;

        var onsets = audioVocalOnsetsMs.OrderBy(x => x).ToArray();
        long firstLrcMs = (long)Math.Round(validLines[0].TimeSec * 1000.0);

        int bestShift = 0;
        double bestScore = -1;

        for (int cand = -45_000; cand <= 45_000; cand += 50)
        {
            double score = 0;
            for (int i = 0; i < validLines.Count; i++)
            {
                long shifted = (long)Math.Round(validLines[i].TimeSec * 1000.0) + cand;
                if (shifted < 0) continue;

                int idx = Array.BinarySearch(onsets, shifted);
                long minDiff;
                if (idx >= 0) minDiff = 0;
                else
                {
                    int ins = ~idx;
                    minDiff = long.MaxValue;
                    if (ins < onsets.Length) minDiff = Math.Min(minDiff, Math.Abs(onsets[ins] - shifted));
                    if (ins > 0) minDiff = Math.Min(minDiff, Math.Abs(onsets[ins - 1] - shifted));
                }

                // Weight the very first vocal entrance 2.5x higher so music-video intros lock onto first verse!
                double weight = i == 0 ? 2.5 : (i < 4 ? 1.5 : 1.0);
                if (minDiff <= 700)
                    score += weight * (1.0 - (minDiff / 700.0));
            }

            // Penalize shifting first lyric line BEFORE the first detected vocal onset in the audio!
            if (firstLrcMs + cand < onsets[0] - 800)
                score -= 1.8;

            score -= Math.Abs(cand) * 0.000012;
            if (score > bestScore)
            {
                bestScore = score;
                bestShift = cand;
            }
        }

        return Math.Abs(bestShift) < 150 ? 0 : bestShift;
    }

    public static List<LyricsLineDto> ParseLrcLines(string? lrcContent)
    {
        var lines = new List<LyricsLineDto>();
        if (string.IsNullOrWhiteSpace(lrcContent)) return lines;

        int headerOffsetMs = 0;
        var offMatch = LrcOffsetHeaderRx().Match(lrcContent);
        if (offMatch.Success)
            int.TryParse(offMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out headerOffsetMs);

        foreach (var rawLine in lrcContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
        {
            var matches = LrcTimestampRx().Matches(rawLine);
            if (matches.Count == 0) continue;

            int lastEnd = matches[^1].Index + matches[^1].Length;
            string lyricText = lastEnd < rawLine.Length ? rawLine[lastEnd..].Trim() : "";

            foreach (Match tm in matches)
            {
                int min = int.Parse(tm.Groups[1].Value, CultureInfo.InvariantCulture);
                int sec = int.Parse(tm.Groups[2].Value, CultureInfo.InvariantCulture);
                int fracMs = 0;
                if (tm.Groups[3].Success)
                {
                    string f = tm.Groups[3].Value;
                    fracMs = f.Length switch
                    {
                        1 => int.Parse(f, CultureInfo.InvariantCulture) * 100,
                        2 => int.Parse(f, CultureInfo.InvariantCulture) * 10,
                        _ => int.Parse(f[..3], CultureInfo.InvariantCulture)
                    };
                }
                double totalSec = Math.Max(0.0, ((min * 60 + sec) * 1000 + fracMs - headerOffsetMs) / 1000.0);
                lines.Add(new LyricsLineDto(Math.Round(totalSec, 3), string.IsNullOrEmpty(lyricText) ? "♪" : lyricText));
            }
        }

        return lines.OrderBy(x => x.TimeSec).ToList();
    }

    public async Task<object> GetSyncedLyricsAsync(string artist, string title, string? album = null, double durationSec = 0, string? filePath = null, CancellationToken ct = default)
    {
        var cfg = GetConfigSnapshot();
        if (!cfg.LyricsEnabled)
            return new { ok = false, disabled = true, message = "Karaoke lyrics are currently toggled off." };

        var (cleanArtist, cleanTitle, baseTitleNoFeat) = CleanMusicTrackMetadataForLyrics(artist, title);
        if (string.IsNullOrWhiteSpace(cleanTitle))
            return new { ok = false, message = "Track title is empty." };

        bool hasLocalAudio = !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath);
        double effDurationSec = durationSec > 2 ? durationSec : (hasLocalAudio ? await ProbeAudioFileDurationSecAsync(filePath) : 0);

        // 1) Local .lrc sidecar beside audio file
        if (hasLocalAudio)
        {
            string sidecar = Path.ChangeExtension(filePath!, ".lrc");
            if (File.Exists(sidecar))
            {
                string rawLrc = await File.ReadAllTextAsync(sidecar, Encoding.UTF8, ct);
                var parsed = ParseLrcLines(rawLrc);
                return new
                {
                    ok = true,
                    source = "local_lrc_sidecar",
                    cleanArtist,
                    cleanTitle,
                    trackDurationSec = effDurationSec,
                    lrclibDurationSec = effDurationSec,
                    durationDeltaSec = 0.0,
                    durationMatch = "exact",
                    canAutoSyncAudio = true,
                    synced = parsed.Count > 0,
                    instrumental = false,
                    offsetMs = cfg.GlobalLyricsOffsetMs,
                    lines = parsed,
                    plainLyrics = parsed.Count == 0 ? rawLrc : string.Join("\n", parsed.Select(x => x.Text))
                };
            }
        }

        // 2) Offline disk cache (duration-bucket aware so a Radio Edit and Music Video never poison each other!)
        string durBucket = effDurationSec > 5 ? ((int)Math.Round(effDurationSec / 5.0) * 5).ToString(CultureInfo.InvariantCulture) : "any";
        string cacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{cleanArtist.ToLowerInvariant()}|{cleanTitle.ToLowerInvariant()}|{durBucket}")))[..16].ToLowerInvariant();
        string legacyCacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{cleanArtist.ToLowerInvariant()}|{cleanTitle.ToLowerInvariant()}")))[..16].ToLowerInvariant();
        string cacheFile = Path.Combine(_lyricsCacheDir, $"{cacheKey}.json");
        string? hitCacheFile = File.Exists(cacheFile) ? cacheFile : (durBucket == "any" && File.Exists(Path.Combine(_lyricsCacheDir, $"{legacyCacheKey}.json")) ? Path.Combine(_lyricsCacheDir, $"{legacyCacheKey}.json") : null);

        if (hitCacheFile != null)
        {
            try
            {
                var cachedNode = JsonNode.Parse(await File.ReadAllTextAsync(hitCacheFile, Encoding.UTF8, ct))?.AsObject();
                if (cachedNode != null)
                {
                    string syncedRaw = cachedNode["syncedLyrics"]?.GetValue<string>() ?? "";
                    string plainRaw = cachedNode["plainLyrics"]?.GetValue<string>() ?? "";
                    bool inst = cachedNode["instrumental"]?.GetValue<bool>() ?? false;
                    double cachedLrcDur = cachedNode["lrclibDurationSec"]?.GetValue<double>() ?? effDurationSec;
                    double delta = effDurationSec > 5 && cachedLrcDur > 5 ? Math.Round(effDurationSec - cachedLrcDur, 1) : 0;
                    var parsed = ParseLrcLines(syncedRaw);
                    return new
                    {
                        ok = true,
                        source = "offline_lyrics_cache",
                        cleanArtist,
                        cleanTitle,
                        trackDurationSec = effDurationSec,
                        lrclibDurationSec = cachedLrcDur,
                        durationDeltaSec = delta,
                        durationMatch = Math.Abs(delta) <= 3.0 ? "exact" : (Math.Abs(delta) <= 9.0 ? "close" : "intro_delta"),
                        canAutoSyncAudio = hasLocalAudio,
                        synced = parsed.Count > 0,
                        instrumental = inst,
                        offsetMs = cfg.GlobalLyricsOffsetMs,
                        lines = parsed,
                        plainLyrics = plainRaw
                    };
                }
            }
            catch { }
        }

        if (!cfg.LyricsOnlineLrclibEnabled)
            return new { ok = false, canAutoSyncAudio = hasLocalAudio, message = "No local .lrc found and online LRCLIB lookup is disabled." };

        // 3) Official Zero-Key LRCLIB API (exact /api/get -> ranked duration-validated /api/search across clean & base-no-feat queries)
        try
        {
            JsonObject? hit = null;
            if (!string.IsNullOrWhiteSpace(cleanArtist))
            {
                var qs = new List<string>
                {
                    $"artist_name={Uri.EscapeDataString(cleanArtist)}",
                    $"track_name={Uri.EscapeDataString(cleanTitle)}"
                };
                if (!string.IsNullOrWhiteSpace(album)) qs.Add($"album_name={Uri.EscapeDataString(album)}");
                if (effDurationSec > 5) qs.Add($"duration={((int)Math.Round(effDurationSec)).ToString(CultureInfo.InvariantCulture)}");

                using var resp = await SharedHttp.GetAsync($"https://lrclib.net/api/get?{string.Join("&", qs)}", ct);
                if (resp.IsSuccessStatusCode)
                {
                    var cand = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))?.AsObject();
                    if (cand != null && (!string.IsNullOrWhiteSpace(cand["syncedLyrics"]?.GetValue<string>()) || cand["instrumental"]?.GetValue<bool>() == true))
                        hit = cand;
                }
            }

            var searchQueries = new List<string>();
            if (!string.IsNullOrWhiteSpace(cleanArtist))
                searchQueries.Add($"{cleanArtist} {cleanTitle}");
            searchQueries.Add(cleanTitle);
            if (!string.Equals(baseTitleNoFeat, cleanTitle, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(cleanArtist))
                    searchQueries.Add($"{cleanArtist} {baseTitleNoFeat}");
                searchQueries.Add(baseTitleNoFeat);
            }

            if (hit == null)
            {
                var candidates = new List<JsonObject>();
                foreach (var sq in searchQueries.Distinct(StringComparer.OrdinalIgnoreCase).Take(3))
                {
                    using var sResp = await SharedHttp.GetAsync($"https://lrclib.net/api/search?q={Uri.EscapeDataString(sq)}", ct);
                    if (!sResp.IsSuccessStatusCode) continue;
                    var arr = JsonNode.Parse(await sResp.Content.ReadAsStringAsync(ct))?.AsArray();
                    if (arr != null)
                    {
                        candidates.AddRange(arr.OfType<JsonObject>());
                        if (candidates.Any(c => !string.IsNullOrWhiteSpace(c["syncedLyrics"]?.GetValue<string>())))
                            break;
                    }
                }

                if (candidates.Count > 0)
                {
                    int ScoreLrclibCandidate(JsonObject c)
                    {
                        int sc = 0;
                        bool hasSync = !string.IsNullOrWhiteSpace(c["syncedLyrics"]?.GetValue<string>());
                        if (hasSync) sc += 500;
                        string cTrack = (c["trackName"]?.GetValue<string>() ?? c["name"]?.GetValue<string>() ?? "").Trim();
                        string cArt = (c["artistName"]?.GetValue<string>() ?? "").Trim();

                        if (cTrack.Equals(cleanTitle, StringComparison.OrdinalIgnoreCase) || cTrack.Equals(baseTitleNoFeat, StringComparison.OrdinalIgnoreCase))
                            sc += 260;
                        else if (cTrack.Contains(baseTitleNoFeat, StringComparison.OrdinalIgnoreCase) || baseTitleNoFeat.Contains(cTrack, StringComparison.OrdinalIgnoreCase))
                            sc += 110;

                        if (!string.IsNullOrWhiteSpace(cleanArtist))
                        {
                            if (cArt.Equals(cleanArtist, StringComparison.OrdinalIgnoreCase)) sc += 220;
                            else if (cArt.Contains(cleanArtist, StringComparison.OrdinalIgnoreCase) || cleanArtist.Contains(cArt, StringComparison.OrdinalIgnoreCase)) sc += 110;
                            else sc -= 120;
                        }

                        // Penalize live/remix/karaoke/sped-up versions unless user's track title actually asks for them!
                        bool userWantsAlt = Regex.IsMatch(cleanTitle, @"(?i)\b(remix|live|sped\s*up|slowed|acoustic|instrumental)\b");
                        if (!userWantsAlt && Regex.IsMatch(cTrack + " " + (c["albumName"]?.GetValue<string>() ?? ""), @"(?i)\b(remix|live\s+at|sped\s*up|slowed|reverb|karaoke\s+version)\b"))
                            sc -= 240;

                        double cDur = c["duration"]?.GetValue<double>() ?? 0;
                        if (effDurationSec > 5 && cDur > 5)
                        {
                            double diff = Math.Abs(cDur - effDurationSec);
                            if (diff <= 2.5) sc += 200;
                            else if (diff <= 7.0) sc += 95;
                            else if (diff <= 25.0) sc -= 20; // Possible YouTube music video intro
                            else if (diff <= 45.0) sc -= 130;
                            else sc -= 340; // Different edit/medley
                        }
                        return sc;
                    }

                    hit = candidates.OrderByDescending(ScoreLrclibCandidate).FirstOrDefault();
                }
            }

            if (hit == null)
                return new { ok = false, cleanArtist, cleanTitle, canAutoSyncAudio = hasLocalAudio, message = $"No lyrics found on LRCLIB for '{cleanArtist} — {cleanTitle}'." };

            string syncedLrc = hit["syncedLyrics"]?.GetValue<string>() ?? "";
            string plain = hit["plainLyrics"]?.GetValue<string>() ?? "";
            bool instrumental = hit["instrumental"]?.GetValue<bool>() ?? false;
            double lrcDur = hit["duration"]?.GetValue<double>() ?? 0;
            double durDelta = effDurationSec > 5 && lrcDur > 5 ? Math.Round(effDurationSec - lrcDur, 1) : 0;

            var parsedLines = ParseLrcLines(syncedLrc);
            int autoAppliedIntroShiftMs = 0;

            // Automatic Music-Video Intro Sync! If this is a local YouTube/yt-dlp track whose file duration differs from LRCLIB studio track
            // by 3.5s..60s (e.g. cinematic intro before vocals start), automatically align LRC lines to actual vocal onset!
            if (hasLocalAudio && parsedLines.Count >= 4 && Math.Abs(durDelta) is >= 3.5 and <= 60.0)
            {
                int detectedShift = await DetectAudioVocalIntroShiftMsInternalAsync(filePath!, parsedLines, ct);
                if (Math.Abs(detectedShift) >= 400)
                {
                    autoAppliedIntroShiftMs = detectedShift;
                    parsedLines = parsedLines
                        .Select(l => new LyricsLineDto(Math.Round(Math.Max(0.0, l.TimeSec + (detectedShift / 1000.0)), 3), l.Text))
                        .OrderBy(l => l.TimeSec)
                        .ToList();
                    syncedLrc = FormatLrcLines(parsedLines);
                }
            }

            AtomicJsonStore.WriteJson(cacheFile, new
            {
                artist = cleanArtist,
                title = cleanTitle,
                trackDurationSec = effDurationSec,
                lrclibDurationSec = lrcDur,
                autoVocalShiftMs = autoAppliedIntroShiftMs,
                syncedLyrics = syncedLrc,
                plainLyrics = plain,
                instrumental,
                cachedAtUtc = DateTime.UtcNow.ToString("O")
            }, JsonOpts);

            if (cfg.AutoSaveSidecarLrc && !string.IsNullOrWhiteSpace(syncedLrc) && hasLocalAudio)
            {
                try
                {
                    string sidecar = Path.ChangeExtension(filePath!, ".lrc");
                    if (!File.Exists(sidecar))
                        await File.WriteAllTextAsync(sidecar, syncedLrc, new UTF8Encoding(false), ct);
                }
                catch { }
            }

            return new
            {
                ok = true,
                source = autoAppliedIntroShiftMs != 0 ? "lrclib_live_vocal_synced" : "lrclib_live",
                cleanArtist,
                cleanTitle,
                trackDurationSec = effDurationSec,
                lrclibDurationSec = lrcDur,
                durationDeltaSec = durDelta,
                durationMatch = autoAppliedIntroShiftMs != 0
                    ? "auto_synced_to_audio"
                    : (Math.Abs(durDelta) <= 3.0 ? "exact" : (Math.Abs(durDelta) <= 9.0 ? "close" : "intro_delta")),
                autoVocalOffsetMs = autoAppliedIntroShiftMs,
                canAutoSyncAudio = hasLocalAudio,
                synced = parsedLines.Count > 0,
                instrumental,
                offsetMs = cfg.GlobalLyricsOffsetMs,
                lines = parsedLines,
                plainLyrics = plain
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, cleanArtist, cleanTitle, canAutoSyncAudio = hasLocalAudio, message = $"Lyrics lookup failed: {ex.Message}" };
        }
    }

    private async Task<int> DetectAudioVocalIntroShiftMsInternalAsync(string audioFilePath, IReadOnlyList<LyricsLineDto> lines, CancellationToken ct)
    {
        string ffmpeg = ResolveFfmpegExe();
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(audioFilePath) || lines.Count < 3)
            return 0;

        try
        {
            var res = await _runner.RunProcessAsync(
                ffmpeg,
                [
                    "-hide_banner",
                    "-t", "160",
                    "-i", audioFilePath,
                    "-vn",
                    "-af", "highpass=f=260,lowpass=f=3400,silencedetect=n=-28dB:d=0.28",
                    "-f", "null", "-"
                ],
                15_000,
                logActivity: false);

            var onsets = new List<long>();
            foreach (Match sm in SilenceEndRx().Matches(res.Combined ?? ""))
            {
                if (double.TryParse(sm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec) && sec >= 0)
                    onsets.Add((long)Math.Round(sec * 1000.0));
            }
            if (onsets.Count == 0) onsets.Add(0);
            return SolveLrcVocalOnsetOffsetMs(onsets, lines);
        }
        catch
        {
            return 0;
        }
    }

    public async Task<object> AutoSyncLyricsToAudioVocalOnsetAsync(
        string artist,
        string title,
        string? filePath,
        int? manualShiftMs = null,
        CancellationToken ct = default)
    {
        var (cleanArtist, cleanTitle, _) = CleanMusicTrackMetadataForLyrics(artist, title);
        if (string.IsNullOrWhiteSpace(cleanTitle))
            return new { ok = false, message = "Track title is required." };
        if (!manualShiftMs.HasValue && (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)))
            return new { ok = false, message = "Local audio file is required on disk for automatic vocal-onset lyrics alignment." };

        // Load existing lines from sidecar, cache, or LRCLIB
        List<LyricsLineDto> currentLines = new();
        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(Path.ChangeExtension(filePath, ".lrc")))
        {
            currentLines = ParseLrcLines(await File.ReadAllTextAsync(Path.ChangeExtension(filePath, ".lrc"), Encoding.UTF8, ct));
        }
        if (currentLines.Count == 0)
        {
            dynamic fetched = await GetSyncedLyricsAsync(cleanArtist, cleanTitle, null, 0, filePath, ct);
            bool fetchedOk = fetched.ok == true;
            if (fetchedOk)
            {
                object? rawLines = fetched.lines;
                if (rawLines is List<LyricsLineDto> fl)
                    currentLines = fl;
            }
        }
        if (currentLines.Count == 0)
            return new { ok = false, message = "No timestamped .LRC lyrics found yet — click 'AI Generate Synced .LRC' to transcribe directly from the song's audio!" };

        int shiftMs = manualShiftMs ?? await DetectAudioVocalIntroShiftMsInternalAsync(filePath!, currentLines, ct);
        var shiftedLines = currentLines
            .Select(l => new LyricsLineDto(Math.Round(Math.Max(0.0, l.TimeSec + (shiftMs / 1000.0)), 3), l.Text))
            .OrderBy(l => l.TimeSec)
            .ToList();
        string formattedLrc = FormatLrcLines(shiftedLines);

        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            string sidecar = Path.ChangeExtension(filePath, ".lrc");
            try
            {
                if (File.Exists(sidecar) && !File.Exists(sidecar + ".ucc_lrc_bak"))
                    File.Copy(sidecar, sidecar + ".ucc_lrc_bak", overwrite: false);
            }
            catch { }
        }

        SaveCustomLyrics(cleanArtist, cleanTitle, formattedLrc, filePath);
        return new
        {
            ok = true,
            appliedShiftMs = shiftMs,
            synced = true,
            source = "vocal_onset_synced",
            durationMatch = "auto_synced_to_audio",
            lines = shiftedLines,
            plainLyrics = string.Join("\n", shiftedLines.Select(x => x.Text)),
            message = shiftMs == 0
                ? $"Lyrics already lock cleanly to vocal onsets in '{cleanTitle}' (0 ms drift)!"
                : $"Aligned {shiftedLines.Count} lyric lines by {shiftMs:+#;-#;0} ms to match vocal onset in '{cleanTitle}'!"
        };
    }

    public async Task<object> TranscribeAudioToSyncedLrcAsync(
        string artist,
        string title,
        string? filePath,
        string? lang = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new { ok = false, message = "A local audio track on disk is required to generate AI time-synced .LRC lyrics." };

        var (cleanArtist, cleanTitle, _) = CleanMusicTrackMetadataForLyrics(artist, string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(filePath) : title);
        string ffmpeg = ResolveFfmpegExe();
        if (string.IsNullOrEmpty(ffmpeg))
            return new { ok = false, message = "FFmpeg is required for audio transcription (install in Companion Setup Hub)." };

        string effLang = string.IsNullOrWhiteSpace(lang) ? "auto" : lang.Trim().ToLowerInvariant();
        string srtText = "";
        string providerUsed = "";

        // Tier 1: Cloud Turbo Whisper Large-v3-Turbo on ucc.zuhal.dev (~2 seconds!)
        if (_cloudParty != null && !PcProfileManager.PortableIsolatedMode)
        {
            var (primaryRelay, secondaryRelay, roomId, roomTok) = _cloudParty.GetRelayCredentials();
            if (!string.IsNullOrWhiteSpace(roomTok) && !string.IsNullOrWhiteSpace(primaryRelay))
            {
                string tmpMp3 = Path.Combine(Path.GetTempPath(), $"ucc_lrc_turbo_{Guid.NewGuid():N}.mp3");
                try
                {
                    var ffRes = await _runner.RunProcessAsync(
                        ffmpeg,
                        ["-y", "-i", filePath, "-vn", "-ac", "1", "-ar", "16000", "-b:a", "48k", tmpMp3],
                        45_000,
                        logActivity: false);

                    if (ffRes.Ok && File.Exists(tmpMp3) && new FileInfo(tmpMp3).Length is > 512 and < 12_000_000)
                    {
                        byte[] mp3Bytes = await File.ReadAllBytesAsync(tmpMp3, ct);
                        string roomSeg = string.IsNullOrWhiteSpace(roomId) ? "ucc_turbo_default" : roomId.Trim();
                        foreach (var relayBase in new[] { primaryRelay, secondaryRelay }.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            try
                            {
                                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                cts.CancelAfter(TimeSpan.FromSeconds(45));
                                using var req = new HttpRequestMessage(HttpMethod.Post, $"{relayBase!.TrimEnd('/')}/api/room/{Uri.EscapeDataString(roomSeg)}/turbo/srt")
                                {
                                    Content = new ByteArrayContent(mp3Bytes)
                                };
                                req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/mpeg");
                                req.Headers.TryAddWithoutValidation("X-Room-Token", roomTok);
                                req.Headers.TryAddWithoutValidation("X-Audio-Lang", effLang);

                                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                                if (!resp.IsSuccessStatusCode) continue;
                                var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                                if (node?["ok"]?.GetValue<bool>() == true && node["srt"]?.GetValue<string>() is { Length: > 10 } sOut)
                                {
                                    srtText = sOut;
                                    providerUsed = node["provider"]?.GetValue<string>() ?? "cloud-turbo-whisper-v3";
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                }
                finally
                {
                    try { if (File.Exists(tmpMp3)) File.Delete(tmpMp3); } catch { }
                }
            }
        }

        // Tier 2: Offline Local whisper-cli.exe Fallback
        if (string.IsNullOrWhiteSpace(srtText))
        {
            var (whisperExe, whisperModel) = ResolveLocalWhisperPaths();
            if (string.IsNullOrEmpty(whisperExe) || string.IsNullOrEmpty(whisperModel))
            {
                return new
                {
                    ok = false,
                    needsWhisperInstall = true,
                    message = "No LRCLIB match and Local Whisper STT is not installed yet — connect Cloud Turbo or install Local Whisper in Companion Setup!"
                };
            }

            string tmpWav = Path.Combine(Path.GetTempPath(), $"ucc_lrc_wav_{Guid.NewGuid():N}.wav");
            string tmpPrefix = Path.Combine(Path.GetTempPath(), $"ucc_lrc_out_{Guid.NewGuid():N}");
            try
            {
                var ffRes = await _runner.RunProcessAsync(
                    ffmpeg,
                    ["-y", "-i", filePath, "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", tmpWav],
                    90_000,
                    logActivity: false);
                if (ffRes.Ok && File.Exists(tmpWav))
                {
                    int threads = Math.Clamp(Environment.ProcessorCount - 2, 2, 8);
                    await _runner.RunProcessAsync(
                        whisperExe,
                        ["-m", whisperModel, "-f", tmpWav, "-t", threads.ToString(CultureInfo.InvariantCulture), "-l", effLang, "-osrt", "-of", tmpPrefix],
                        300_000,
                        logActivity: true,
                        logTitle: $"Whisper Synced .LRC Transcription: {cleanTitle}");
                    if (File.Exists(tmpPrefix + ".srt"))
                    {
                        srtText = await File.ReadAllTextAsync(tmpPrefix + ".srt", Encoding.UTF8, ct);
                        providerUsed = "local-whisper-cli";
                    }
                }
            }
            finally
            {
                try { if (File.Exists(tmpWav)) File.Delete(tmpWav); } catch { }
                try { if (File.Exists(tmpPrefix + ".srt")) File.Delete(tmpPrefix + ".srt"); } catch { }
            }
        }

        var cues = ParseSrtCues(srtText);
        var lines = cues
            .Where(c => !string.IsNullOrWhiteSpace(c.Text) && !c.Text.Equals("[BLANK_AUDIO]", StringComparison.OrdinalIgnoreCase))
            .Select(c => new LyricsLineDto(Math.Round(c.StartMs / 1000.0, 3), SrtTagStripRx().Replace(c.Text, "").Replace("\r", "").Replace("\n", " ").Trim()))
            .Where(l => l.Text.Length > 0)
            .OrderBy(l => l.TimeSec)
            .ToList();

        if (lines.Count == 0)
            return new { ok = false, message = "Whisper transcription completed with 0 vocal lines (track may be instrumental)." };

        string lrcFormatted = FormatLrcLines(lines);
        SaveCustomLyrics(cleanArtist, cleanTitle, lrcFormatted, filePath);

        return new
        {
            ok = true,
            synced = true,
            source = providerUsed,
            durationMatch = "ai_transcribed_exact",
            canAutoSyncAudio = true,
            lines,
            plainLyrics = string.Join("\n", lines.Select(x => x.Text)),
            message = $"Generated {lines.Count} exact time-synced .LRC lyric lines directly from audio via {providerUsed}!"
        };
    }

    public object SaveCustomLyrics(string artist, string title, string lrcOrPlainText, string? filePath = null)
    {
        var (cleanArtist, cleanTitle, _) = CleanMusicTrackMetadataForLyrics(artist, title);
        if (string.IsNullOrWhiteSpace(cleanTitle))
            return new { ok = false, message = "Track title required." };

        var parsed = ParseLrcLines(lrcOrPlainText);
        double durSec = !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath)
            ? ProbeAudioFileDurationSecAsync(filePath).GetAwaiter().GetResult()
            : 0;
        string durBucket = durSec > 5 ? ((int)Math.Round(durSec / 5.0) * 5).ToString(CultureInfo.InvariantCulture) : "any";
        string cacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{cleanArtist.ToLowerInvariant()}|{cleanTitle.ToLowerInvariant()}|{durBucket}")))[..16].ToLowerInvariant();
        string cacheFile = Path.Combine(_lyricsCacheDir, $"{cacheKey}.json");
        AtomicJsonStore.WriteJson(cacheFile, new
        {
            artist = cleanArtist,
            title = cleanTitle,
            lrclibDurationSec = durSec,
            syncedLyrics = parsed.Count > 0 ? lrcOrPlainText : "",
            plainLyrics = parsed.Count == 0 ? lrcOrPlainText : string.Join("\n", parsed.Select(x => x.Text)),
            instrumental = false,
            cachedAtUtc = DateTime.UtcNow.ToString("O")
        }, JsonOpts);

        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath) && parsed.Count > 0)
        {
            try { File.WriteAllText(Path.ChangeExtension(filePath, ".lrc"), lrcOrPlainText, new UTF8Encoding(false)); } catch { }
        }

        return new
        {
            ok = true,
            synced = parsed.Count > 0,
            lines = parsed,
            plainLyrics = parsed.Count == 0 ? lrcOrPlainText : string.Join("\n", parsed.Select(x => x.Text)),
            message = $"Saved custom {(parsed.Count > 0 ? $"time-synced ({parsed.Count} lines)" : "plain")} lyrics for '{cleanTitle}'!"
        };
    }

    // =========================================================================
    // 4A. HOUSEHOLD & FRIEND HARDWARE PACK: 216-HEADSET AUTOEQ HARMAN STUDIO
    // =========================================================================

    public List<AutoEqHeadsetProfile> LoadAutoEqProfiles()
    {
        if (_cachedAutoEqProfiles != null && _cachedAutoEqProfiles.Count > 0)
            return _cachedAutoEqProfiles;

        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "Data", "autoeq-harman-150.json"),
            Path.Combine(_ccDir, "src", "Data", "autoeq-harman-150.json"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Data", "autoeq-harman-150.json")
        };
        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var loaded = JsonSerializer.Deserialize<List<AutoEqHeadsetProfile>>(File.ReadAllText(path, Encoding.UTF8), JsonOpts);
                if (loaded is { Count: > 0 })
                {
                    _cachedAutoEqProfiles = loaded;
                    return loaded;
                }
            }
            catch { }
        }
        return new List<AutoEqHeadsetProfile>();
    }

    public object GetAutoEqCatalog(string? searchQuery = null)
    {
        var profiles = LoadAutoEqProfiles();
        var cfg = GetConfigSnapshot();

        var connectedNames = new List<string>();
        if (!PcProfileManager.PortableIsolatedMode)
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                    connectedNames.Add(d.FriendlyName);
            }
            catch { }
        }
        if (PcProfileManager.Current.HasDedicatedOwnerHeadsetEq)
            connectedNames.Add("MMX 330 PRO");

        var detectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in profiles)
        {
            if (p.MatchKeywords.Any(kw => connectedNames.Any(cn => cn.Contains(kw, StringComparison.OrdinalIgnoreCase))))
                detectedIds.Add(p.Id);
        }

        IEnumerable<AutoEqHeadsetProfile> filtered = profiles;
        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var qTokens = searchQuery.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            filtered = profiles.Where(p =>
            {
                string blob = $"{p.Brand} {p.Model} {p.FormFactor} {string.Join(" ", p.MatchKeywords)}";
                return qTokens.All(tk => blob.Contains(tk, StringComparison.OrdinalIgnoreCase));
            });
        }

        var ordered = filtered
            .OrderByDescending(p => detectedIds.Contains(p.Id))
            .ThenBy(p => p.Brand, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Model, StringComparer.OrdinalIgnoreCase)
            .Select(p => new
            {
                p.Id,
                p.Brand,
                p.Model,
                p.FormFactor,
                p.Preamp,
                p.Filters,
                detectedOnThisPc = detectedIds.Contains(p.Id),
                isActive = p.Id.Equals(cfg.ActiveAutoEqProfileId, StringComparison.OrdinalIgnoreCase)
            })
            .ToList();

        return new
        {
            ok = true,
            totalCatalogCount = profiles.Count,
            matchingCount = ordered.Count,
            detectedProfileIds = detectedIds.ToArray(),
            activeProfileId = cfg.ActiveAutoEqProfileId,
            bassDeltaDb = cfg.AutoEqBassDeltaDb,
            trebleDeltaDb = cfg.AutoEqTrebleDeltaDb,
            keepHeSuVi = cfg.AutoEqKeepHeSuVi,
            autoEqTargetDeviceName = cfg.AutoEqTargetDeviceName,
            equalizerApoInstalled = Directory.Exists(ApoConfigDir),
            hasRollbackBackup = HasAutoEqBackup(),
            profiles = ordered
        };
    }

    public static string BuildAutoEqParametricText(AutoEqHeadsetProfile profile, double bassDeltaDb = 0.0, double trebleDeltaDb = 0.0, bool includeHeSuVi = false)
    {
        double maxPositiveBoost = 0;
        var adjusted = new List<(string Type, int Fc, double Gain, double Q)>(profile.Filters.Count + 2);

        bool appliedBassShelf = false;
        bool appliedTrebleShelf = false;

        foreach (var f in profile.Filters)
        {
            double g = f.Gain;
            if (f.Type.Equals("LSC", StringComparison.OrdinalIgnoreCase) && f.Fc <= 150)
            {
                g += bassDeltaDb;
                appliedBassShelf = true;
            }
            else if (f.Type.Equals("HSC", StringComparison.OrdinalIgnoreCase) && f.Fc >= 8000)
            {
                g += trebleDeltaDb;
                appliedTrebleShelf = true;
            }
            g = Math.Round(Math.Clamp(g, -15.0, 15.0), 1);
            if (g > maxPositiveBoost) maxPositiveBoost = g;
            adjusted.Add((f.Type.ToUpperInvariant(), f.Fc, g, f.Q));
        }

        if (!appliedBassShelf && Math.Abs(bassDeltaDb) >= 0.1)
        {
            double g = Math.Round(Math.Clamp(bassDeltaDb, -12.0, 12.0), 1);
            if (g > maxPositiveBoost) maxPositiveBoost = g;
            adjusted.Insert(0, ("LSC", 105, g, 0.70));
        }
        if (!appliedTrebleShelf && Math.Abs(trebleDeltaDb) >= 0.1)
        {
            double g = Math.Round(Math.Clamp(trebleDeltaDb, -12.0, 12.0), 1);
            if (g > maxPositiveBoost) maxPositiveBoost = g;
            adjusted.Add(("HSC", 10500, g, 0.71));
        }

        double safePreamp = Math.Min(profile.Preamp, -(maxPositiveBoost + 0.4));
        safePreamp = Math.Round(Math.Clamp(safePreamp, -15.0, 0.0), 1);

        var sb = new StringBuilder();
        sb.AppendLine($"# AutoEq Harman 2018 Target — {profile.Brand} {profile.Model} ({profile.FormFactor})");
        sb.AppendLine($"# Generated by Ultimate Control Center {AppVersionInfo.DisplayVersion} (Bass {bassDeltaDb:+0.#;-0.#;0} dB, Treble {trebleDeltaDb:+0.#;-0.#;0} dB)");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Preamp: {safePreamp:F1} dB"));
        for (int i = 0; i < adjusted.Count; i++)
        {
            var b = adjusted[i];
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Filter {i + 1}: ON {b.Type} Fc {b.Fc} Hz Gain {b.Gain:F1} dB Q {b.Q:F2}"));
        }
        if (includeHeSuVi)
            sb.AppendLine("Include: hesuvi-cinematic.txt");
        return sb.ToString();
    }

    private static string ResolveTargetApoEqPath() =>
        File.Exists(OwnerActiveEqPath) ? OwnerActiveEqPath : UniversalActiveEqPath;

    private bool HasAutoEqBackup()
    {
        string portableBak = Path.Combine(ProcessRunner.GameToolsDir, "EQ", "autoeq-active.txt.ucc_autoeq_bak");
        return File.Exists(ResolveTargetApoEqPath() + ".ucc_autoeq_bak") || File.Exists(portableBak);
    }

    public object ApplyAutoEqProfile(string profileId, double? bassDeltaDb = null, double? trebleDeltaDb = null, string? targetDeviceName = null, bool? keepHeSuVi = null)
    {
        var profile = LoadAutoEqProfiles().FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (profile == null)
            return new { ok = false, message = $"AutoEq profile '{profileId}' not found." };

        double bass = Math.Clamp(bassDeltaDb ?? GetConfigSnapshot().AutoEqBassDeltaDb, -8.0, 8.0);
        double treble = Math.Clamp(trebleDeltaDb ?? GetConfigSnapshot().AutoEqTrebleDeltaDb, -8.0, 8.0);
        bool hesuvi = (keepHeSuVi ?? GetConfigSnapshot().AutoEqKeepHeSuVi) && File.Exists(HesuviCinPath);

        string eqText = BuildAutoEqParametricText(profile, bass, treble, hesuvi);

        // Always write portable copy in GameTools\EQ\autoeq-active.txt
        string eqDir = Path.Combine(ProcessRunner.GameToolsDir, "EQ");
        Directory.CreateDirectory(eqDir);
        string portableEqPath = Path.Combine(eqDir, "autoeq-active.txt");
        if (File.Exists(portableEqPath) && !File.Exists(portableEqPath + ".ucc_autoeq_bak"))
            File.Copy(portableEqPath, portableEqPath + ".ucc_autoeq_bak", overwrite: false);
        File.WriteAllText(portableEqPath, eqText, new UTF8Encoding(false));

        bool appliedLiveToApo = false;
        string apoNote = "Saved portable Equalizer APO curve (install Equalizer APO in Companion Setup for live OS-wide filtering).";

        if (!PcProfileManager.PortableIsolatedMode && Directory.Exists(ApoConfigDir))
        {
            try
            {
                string apoEqPath = ResolveTargetApoEqPath();
                if (File.Exists(apoEqPath) && !File.Exists(apoEqPath + ".ucc_autoeq_bak"))
                    File.Copy(apoEqPath, apoEqPath + ".ucc_autoeq_bak", overwrite: false);

                File.WriteAllText(apoEqPath, eqText, new UTF8Encoding(false));

                string cfgTxt = Path.Combine(ApoConfigDir, "config.txt");
                string existing = File.Exists(cfgTxt) ? File.ReadAllText(cfgTxt) : "";
                string leaf = Path.GetFileName(apoEqPath);
                var (changedCfg, updatedCfg) = AudioAndMicService.UpsertEqualizerApoDeviceInclude(existing, leaf, targetDeviceName);
                if (changedCfg)
                {
                    if (File.Exists(cfgTxt) && !File.Exists(cfgTxt + ".ucc.bak"))
                        File.Copy(cfgTxt, cfgTxt + ".ucc.bak", overwrite: false);
                    File.WriteAllText(cfgTxt, updatedCfg, new UTF8Encoding(false));
                }
                if (!string.IsNullOrWhiteSpace(targetDeviceName))
                {
                    string autoeqLeaf = "ucc-autoeq-headset.txt";
                    if (!leaf.Equals(autoeqLeaf, StringComparison.OrdinalIgnoreCase)
                        && Regex.IsMatch(updatedCfg, $@"(?im)^\s*Include:\s*{Regex.Escape(autoeqLeaf)}\s*$"))
                    {
                        var (ch2, upd2) = AudioAndMicService.UpsertEqualizerApoDeviceInclude(updatedCfg, autoeqLeaf, targetDeviceName);
                        if (ch2) File.WriteAllText(cfgTxt, upd2, new UTF8Encoding(false));
                    }
                }
                appliedLiveToApo = true;
                apoNote = $"Applied live to Equalizer APO ({Path.GetFileName(apoEqPath)})!";
            }
            catch (Exception ex)
            {
                apoNote = $"Saved portable curve to {portableEqPath} (Equalizer APO folder needs 1-time Admin write access: {ex.Message}).";
            }
        }

        lock (_cfgLock)
        {
            _cfg.ActiveAutoEqProfileId = profile.Id;
            _cfg.AutoEqBassDeltaDb = bass;
            _cfg.AutoEqTrebleDeltaDb = treble;
            _cfg.AutoEqKeepHeSuVi = keepHeSuVi ?? _cfg.AutoEqKeepHeSuVi;
            if (targetDeviceName != null) _cfg.AutoEqTargetDeviceName = targetDeviceName;
            AtomicJsonStore.WriteJson(_cfgPath, _cfg, JsonOpts);
        }

        return new
        {
            ok = true,
            profileId = profile.Id,
            headset = $"{profile.Brand} {profile.Model}",
            appliedLiveToApo,
            portableEqPath,
            parametricEqText = eqText,
            hasRollbackBackup = HasAutoEqBackup(),
            message = $"{profile.Brand} {profile.Model} Harman 2018 AutoEq ready — {apoNote}"
        };
    }

    public object RollbackAutoEq()
    {
        bool restored = false;
        string portableEqPath = Path.Combine(ProcessRunner.GameToolsDir, "EQ", "autoeq-active.txt");
        if (File.Exists(portableEqPath + ".ucc_autoeq_bak"))
        {
            File.Copy(portableEqPath + ".ucc_autoeq_bak", portableEqPath, overwrite: true);
            File.Delete(portableEqPath + ".ucc_autoeq_bak");
            restored = true;
        }
        if (!PcProfileManager.PortableIsolatedMode && Directory.Exists(ApoConfigDir))
        {
            string apoEqPath = ResolveTargetApoEqPath();
            if (File.Exists(apoEqPath + ".ucc_autoeq_bak"))
            {
                try
                {
                    File.Copy(apoEqPath + ".ucc_autoeq_bak", apoEqPath, overwrite: true);
                    File.Delete(apoEqPath + ".ucc_autoeq_bak");
                    restored = true;
                }
                catch { }
            }
        }

        lock (_cfgLock)
        {
            _cfg.ActiveAutoEqProfileId = "";
            AtomicJsonStore.WriteJson(_cfgPath, _cfg, JsonOpts);
        }

        return new
        {
            ok = true,
            restored,
            message = restored ? "Restored your previous headphone EQ curve cleanly!" : "Cleared active AutoEq profile."
        };
    }

    // =========================================================================
    // 4B. REAL NVIDIA NVAPI DRS (nvapi64.dll) DLSS PRESET A..K OVERRIDE + OPTISCALER BRIDGE
    // =========================================================================

    [GeneratedRegex(@"(?i)\b(valorant|fortnite|apex\s*legends|call\s*of\s*duty|warzone|modern\s*warfare|black\s*ops\s*6|counter-strike\s*2|\bcs2\b|rainbow\s*six|pubg|battlegrounds|escape\s*from\s*tarkov|destiny\s*2|overwatch\s*2|\brust\b|dead\s*by\s*daylight|the\s*finals|delta\s*force|marvel\s*rivals|helldivers\s*2|ea\s*sports\s*fc|battlefield\s*2042|battlefield\s*v|battlefield\s*1|league\s*of\s*legends|genshin\s*impact|wuthering\s*waves)\b")]
    private static partial Regex AntiCheatTitleRx();

    private static readonly string[] AntiCheatMarkerPatterns =
    {
        "EasyAntiCheat", "BEService", "BEClient", "BattlEye", "EAAntiCheat",
        "vgk.sys", "vgc.exe", "Randgrid.sys", "PnkBstr", "equ8", "GameGuard"
    };

    public static (bool IsProtected, string Reason) DetectAntiCheatProtection(string? gameName, string? gameDir)
    {
        if (!string.IsNullOrWhiteSpace(gameName) && AntiCheatTitleRx().IsMatch(gameName))
            return (true, $"Protected online multiplayer title ('{gameName}') — DLL/binary modification is strictly blocked to protect your account.");

        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(gameDir, "*", SearchOption.AllDirectories).Take(2500))
                {
                    string name = Path.GetFileName(entry);
                    foreach (var marker in AntiCheatMarkerPatterns)
                    {
                        if (name.Contains(marker, StringComparison.OrdinalIgnoreCase))
                            return (true, $"Detected '{marker}' anti-cheat in game folder — DLL modification is strictly blocked.");
                    }
                }
            }
            catch { }
        }
        return (false, "");
    }

    private static string ClassifyDlssGeneration(string? versionStr)
    {
        if (string.IsNullOrWhiteSpace(versionStr)) return "Unknown";
        var m = Regex.Match(versionStr, @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return versionStr;
        int major = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int minor = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        if (major >= 310 || major == 4) return $"DLSS 4.0 Transformer ({versionStr})";
        if (major == 3 && minor >= 7) return $"DLSS 3.7+ Preset-E Ready ({versionStr})";
        if (major == 3) return $"DLSS 3.x CNN ({versionStr})";
        if (major == 2) return $"DLSS 2.x ({versionStr})";
        return $"DLSS {versionStr}";
    }

    private static class NativeNvApiDrsBridge
    {
        private const uint ID_NvAPI_Initialize = 0x0150E828;
        private const uint ID_NvAPI_DRS_CreateSession = 0x0694D52E;
        private const uint ID_NvAPI_DRS_DestroySession = 0xDAD9CFF8;
        private const uint ID_NvAPI_DRS_LoadSettings = 0x375DBD6B;
        private const uint ID_NvAPI_DRS_SaveSettings = 0xFCBC7E14;
        private const uint ID_NvAPI_DRS_FindProfileByName = 0x7E4A9A0B;
        private const uint ID_NvAPI_DRS_FindApplicationByName = 0xEEE566B2;
        private const uint ID_NvAPI_DRS_CreateProfile = 0xCC176068;
        private const uint ID_NvAPI_DRS_CreateApplication = 0x4347A9DE;
        private const uint ID_NvAPI_DRS_SetSetting = 0x577DD202;

        // Official NVIDIA R570+ NGX DLSS Super Resolution Override DRS Setting IDs
        private const uint NGX_DLSS_SR_OVERRIDE_ID = 0x10E41DF1;
        private const uint NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION_ID = 0x10E41DF3;

        private const int NVAPI_UNICODE_BYTES = 4096; // 2048 UTF-16 code units
        private const uint NVDRS_PROFILE_V1_VER = (1u << 16) | 4116u;       // 0x00011014
        private const uint NVDRS_APPLICATION_V1_VER = (1u << 16) | 12296u;  // 0x00013008
        private const uint NVDRS_SETTING_V1_VER = (1u << 16) | 12320u;      // 0x00013020

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string lpLibFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr NvApiQueryInterfaceFn(uint interfaceId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvApiInitializeFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DrsCreateSessionFn(out IntPtr phSession);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DrsSessionFn(IntPtr hSession);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DrsFindProfileByNameFn(IntPtr hSession, IntPtr pProfileNameUni, out IntPtr phProfile);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DrsFindApplicationByNameFn(IntPtr hSession, IntPtr pAppNameUni, out IntPtr phProfile, IntPtr pAppStruct);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DrsCreateProfileFn(IntPtr hSession, IntPtr pProfileInfo, out IntPtr phProfile);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DrsCreateApplicationFn(IntPtr hSession, IntPtr hProfile, IntPtr pAppStruct);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DrsSetSettingFn(IntPtr hSession, IntPtr hProfile, ref NVDRS_SETTING_V1 pSetting);

        [StructLayout(LayoutKind.Explicit, Size = 12320)]
        private struct NVDRS_SETTING_V1
        {
            [FieldOffset(0)] public uint version;
            [FieldOffset(4100)] public uint settingId;
            [FieldOffset(4104)] public uint settingType; // 0 = NVDRS_DWORD_TYPE
            [FieldOffset(4108)] public uint settingLocation; // 0 = NVDRS_CURRENT_PROFILE_LOCATION
            [FieldOffset(4112)] public uint isCurrentPredefined;
            [FieldOffset(4116)] public uint isPredefinedValid;
            [FieldOffset(4120)] public uint u32PredefinedValue;
            [FieldOffset(8220)] public uint u32CurrentValue;
        }

        private static void WriteNvUnicode(IntPtr dest, int byteOffset, string? text)
        {
            string s = text ?? "";
            if (s.Length > 2047) s = s[..2047];
            byte[] zero = new byte[NVAPI_UNICODE_BYTES];
            byte[] strBytes = Encoding.Unicode.GetBytes(s);
            Buffer.BlockCopy(strBytes, 0, zero, 0, Math.Min(strBytes.Length, NVAPI_UNICODE_BYTES - 2));
            Marshal.Copy(zero, 0, IntPtr.Add(dest, byteOffset), NVAPI_UNICODE_BYTES);
        }

        private static T? QueryDelegate<T>(NvApiQueryInterfaceFn qi, uint id) where T : Delegate
        {
            IntPtr fnPtr = qi(id);
            return fnPtr == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
        }

        public static bool IsNvApiGpuAvailable()
        {
            try
            {
                IntPtr hMod = LoadLibraryW("nvapi64.dll");
                if (hMod == IntPtr.Zero) return false;
                IntPtr qiPtr = GetProcAddress(hMod, "nvapi_QueryInterface");
                if (qiPtr == IntPtr.Zero) return false;
                var qi = Marshal.GetDelegateForFunctionPointer<NvApiQueryInterfaceFn>(qiPtr);
                var init = QueryDelegate<NvApiInitializeFn>(qi, ID_NvAPI_Initialize);
                return init != null && init() == 0;
            }
            catch
            {
                return false;
            }
        }

        public static (bool Applied, string ProfileUsed, string Detail) TryApplyDlssDrsOverride(
            string gameName,
            IReadOnlyList<string> gameExeNames,
            uint presetEnumVal)
        {
            IntPtr hSession = IntPtr.Zero;
            DrsSessionFn? destroySession = null;
            IntPtr uniBuf = IntPtr.Zero;
            IntPtr appBuf = IntPtr.Zero;
            IntPtr profBuf = IntPtr.Zero;

            try
            {
                IntPtr hMod = LoadLibraryW("nvapi64.dll");
                if (hMod == IntPtr.Zero)
                    return (false, "", "nvapi64.dll not present (non-NVIDIA GPU).");

                IntPtr qiPtr = GetProcAddress(hMod, "nvapi_QueryInterface");
                if (qiPtr == IntPtr.Zero)
                    return (false, "", "nvapi_QueryInterface export not found.");

                var qi = Marshal.GetDelegateForFunctionPointer<NvApiQueryInterfaceFn>(qiPtr);
                var nvInit = QueryDelegate<NvApiInitializeFn>(qi, ID_NvAPI_Initialize);
                if (nvInit == null) return (false, "", "NvAPI_Initialize unavailable.");
                int initRc = nvInit();
                if (initRc != 0)
                    return (false, "", $"NvAPI_Initialize returned {initRc} (no active NVIDIA display driver).");

                var createSession = QueryDelegate<DrsCreateSessionFn>(qi, ID_NvAPI_DRS_CreateSession);
                destroySession = QueryDelegate<DrsSessionFn>(qi, ID_NvAPI_DRS_DestroySession);
                var loadSettings = QueryDelegate<DrsSessionFn>(qi, ID_NvAPI_DRS_LoadSettings);
                var saveSettings = QueryDelegate<DrsSessionFn>(qi, ID_NvAPI_DRS_SaveSettings);
                var findProfileByName = QueryDelegate<DrsFindProfileByNameFn>(qi, ID_NvAPI_DRS_FindProfileByName);
                var findAppByName = QueryDelegate<DrsFindApplicationByNameFn>(qi, ID_NvAPI_DRS_FindApplicationByName);
                var createProfile = QueryDelegate<DrsCreateProfileFn>(qi, ID_NvAPI_DRS_CreateProfile);
                var createApp = QueryDelegate<DrsCreateApplicationFn>(qi, ID_NvAPI_DRS_CreateApplication);
                var setSetting = QueryDelegate<DrsSetSettingFn>(qi, ID_NvAPI_DRS_SetSetting);

                if (createSession == null || destroySession == null || loadSettings == null || saveSettings == null
                    || findProfileByName == null || createProfile == null || setSetting == null)
                    return (false, "", "Required NvAPI DRS entrypoints unavailable in driver.");

                int rc = createSession(out hSession);
                if (rc != 0 || hSession == IntPtr.Zero)
                    return (false, "", $"NvAPI_DRS_CreateSession failed ({rc}).");

                rc = loadSettings(hSession);
                if (rc != 0)
                    return (false, "", $"NvAPI_DRS_LoadSettings failed ({rc}).");

                uniBuf = Marshal.AllocHGlobal(NVAPI_UNICODE_BYTES);
                appBuf = Marshal.AllocHGlobal(12296);
                profBuf = Marshal.AllocHGlobal(4116);

                IntPtr hProfile = IntPtr.Zero;
                string matchedProfileLabel = "";

                // 1) Look up official NVIDIA driver profile by discovered game executable name(s) first
                if (findAppByName != null)
                {
                    foreach (var exe in gameExeNames)
                    {
                        string leaf = Path.GetFileName(exe).ToLowerInvariant();
                        if (string.IsNullOrWhiteSpace(leaf)) continue;
                        Marshal.Copy(new byte[12296], 0, appBuf, 12296);
                        Marshal.WriteInt32(appBuf, 0, unchecked((int)NVDRS_APPLICATION_V1_VER));
                        WriteNvUnicode(uniBuf, 0, leaf);
                        if (findAppByName(hSession, uniBuf, out IntPtr foundProf, appBuf) == 0 && foundProf != IntPtr.Zero)
                        {
                            hProfile = foundProf;
                            matchedProfileLabel = $"{gameName} (matched {leaf})";
                            break;
                        }
                    }
                }

                // 2) Try finding profile by exact gameName or "UCC - <gameName>"
                string uccProfName = $"UCC - {(string.IsNullOrWhiteSpace(gameName) ? "Game" : gameName.Trim())}";
                if (hProfile == IntPtr.Zero)
                {
                    foreach (var candidateName in new[] { (gameName ?? "").Trim(), uccProfName })
                    {
                        if (string.IsNullOrWhiteSpace(candidateName)) continue;
                        WriteNvUnicode(uniBuf, 0, candidateName);
                        if (findProfileByName(hSession, uniBuf, out IntPtr foundByName) == 0 && foundByName != IntPtr.Zero)
                        {
                            hProfile = foundByName;
                            matchedProfileLabel = candidateName;
                            break;
                        }
                    }
                }

                // 3) Create custom DRS profile if not yet in driver database
                if (hProfile == IntPtr.Zero)
                {
                    Marshal.Copy(new byte[4116], 0, profBuf, 4116);
                    Marshal.WriteInt32(profBuf, 0, unchecked((int)NVDRS_PROFILE_V1_VER));
                    WriteNvUnicode(profBuf, 4, uccProfName);
                    Marshal.WriteInt32(profBuf, 4100, 1); // gpuSupport: GeForce = 1
                    int cpRc = createProfile(hSession, profBuf, out hProfile);
                    if (cpRc != 0 || hProfile == IntPtr.Zero)
                        return (false, "", $"NvAPI_DRS_CreateProfile failed ({cpRc}).");
                    matchedProfileLabel = uccProfName;
                }

                // Bind discovered game executable(s) to custom profile so the driver applies overrides on launch
                if (createApp != null && matchedProfileLabel == uccProfName)
                {
                    foreach (var exe in gameExeNames.Take(6))
                    {
                        string leaf = Path.GetFileName(exe).ToLowerInvariant();
                        if (string.IsNullOrWhiteSpace(leaf)) continue;
                        Marshal.Copy(new byte[12296], 0, appBuf, 12296);
                        Marshal.WriteInt32(appBuf, 0, unchecked((int)NVDRS_APPLICATION_V1_VER));
                        WriteNvUnicode(appBuf, 8, leaf);
                        WriteNvUnicode(appBuf, 4104, string.IsNullOrWhiteSpace(gameName) ? leaf : gameName);
                        _ = createApp(hSession, hProfile, appBuf); // ignore NVAPI_EXECUTABLE_ALREADY_IN_USE
                    }
                }

                uint enableOverride = presetEnumVal > 0 ? 1u : 0u;
                var srOverrideSetting = new NVDRS_SETTING_V1
                {
                    version = NVDRS_SETTING_V1_VER,
                    settingId = NGX_DLSS_SR_OVERRIDE_ID,
                    settingType = 0, // NVDRS_DWORD_TYPE
                    settingLocation = 0,
                    u32CurrentValue = enableOverride
                };
                int setRc1 = setSetting(hSession, hProfile, ref srOverrideSetting);

                var presetSetting = new NVDRS_SETTING_V1
                {
                    version = NVDRS_SETTING_V1_VER,
                    settingId = NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION_ID,
                    settingType = 0, // NVDRS_DWORD_TYPE
                    settingLocation = 0,
                    u32CurrentValue = presetEnumVal
                };
                int setRc2 = setSetting(hSession, hProfile, ref presetSetting);

                if (setRc1 != 0 && setRc2 != 0)
                    return (false, matchedProfileLabel, $"NvAPI_DRS_SetSetting failed ({setRc1}/{setRc2} — requires NVIDIA R570+ driver or Administrator privileges).");

                int saveRc = saveSettings(hSession);
                if (saveRc != 0)
                    return (false, matchedProfileLabel, $"NvAPI_DRS_SaveSettings returned {saveRc} (run as Administrator to commit NVIDIA DRS profile).");

                return (true, matchedProfileLabel,
                    presetEnumVal > 0
                        ? $"NVIDIA NvAPI DRS committed (0x10E41DF1=1, 0x10E41DF3={presetEnumVal}) on profile '{matchedProfileLabel}'"
                        : $"NVIDIA NvAPI DRS reset to Game Default (0x10E41DF1=0, 0x10E41DF3=0) on profile '{matchedProfileLabel}'");
            }
            catch (Exception ex)
            {
                return (false, "", $"NvAPI DRS exception: {ex.Message}");
            }
            finally
            {
                if (uniBuf != IntPtr.Zero) Marshal.FreeHGlobal(uniBuf);
                if (appBuf != IntPtr.Zero) Marshal.FreeHGlobal(appBuf);
                if (profBuf != IntPtr.Zero) Marshal.FreeHGlobal(profBuf);
                if (hSession != IntPtr.Zero && destroySession != null)
                {
                    try { _ = destroySession(hSession); } catch { }
                }
            }
        }
    }

    private static List<string> DiscoverGameExecutablesForDrs(string gameDir)
    {
        var exes = new List<string>();
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return exes;
        string[] skipTokens = { "unins", "crash", "prereq", "redist", "dxsetup", "setup", "unitycrashhandler", "easyanticheat", "beservice", "cefprocess" };
        try
        {
            foreach (var fp in Directory.EnumerateFiles(gameDir, "*.exe", SearchOption.AllDirectories).Take(40))
            {
                string leaf = Path.GetFileName(fp);
                if (skipTokens.Any(t => leaf.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
                exes.Add(leaf);
            }
        }
        catch { }
        return exes
            .OrderByDescending(x => x.Contains("Shipping", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string PatchOptiScalerIniDlssPreset(string existingIni, int presetEnumVal)
    {
        const string section = "[DLSS]";
        string overrideVal = presetEnumVal > 0 ? "true" : "false";
        string presetVal = presetEnumVal > 0 ? presetEnumVal.ToString(CultureInfo.InvariantCulture) : "auto";

        var lines = (existingIni ?? "").Replace("\r\n", "\n").Split('\n').ToList();
        int secIdx = lines.FindIndex(l => l.Trim().Equals(section, StringComparison.OrdinalIgnoreCase));
        if (secIdx < 0)
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add("");
            lines.Add(section);
            lines.Add($"RenderPresetOverride={overrideVal}");
            lines.Add($"RenderPresetForAll={presetVal}");
            return string.Join("\r\n", lines) + "\r\n";
        }

        int secEnd = lines.Count;
        for (int i = secIdx + 1; i < lines.Count; i++)
        {
            string t = lines[i].Trim();
            if (t.StartsWith('[') && t.EndsWith(']')) { secEnd = i; break; }
        }

        void UpsertInSection(string key, string val)
        {
            var rx = new Regex($@"^\s*{Regex.Escape(key)}\s*=", RegexOptions.IgnoreCase);
            for (int i = secIdx + 1; i < secEnd; i++)
            {
                if (rx.IsMatch(lines[i]))
                {
                    lines[i] = $"{key}={val}";
                    return;
                }
            }
            int insertAt = secIdx + 1;
            lines.Insert(insertAt, $"{key}={val}");
            secEnd++;
        }

        UpsertInSection("RenderPresetForAll", presetVal);
        UpsertInSection("RenderPresetOverride", overrideVal);
        return string.Join("\r\n", lines);
    }

    public object InspectGameDlss(string gameName, string? gameDir)
    {
        var (acProtected, acReason) = DetectAntiCheatProtection(gameName, gameDir);
        var dlls = new List<object>();
        var optiInis = new List<string>();
        bool hasBackup = false;
        string activePreset = "Default";
        bool nvapiAvailable = !PcProfileManager.PortableIsolatedMode && NativeNvApiDrsBridge.IsNvApiGpuAvailable();

        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            string[] targetDllNames = { "nvngx_dlss.dll", "nvngx_dlssg.dll", "nvngx_dlssd.dll" };
            try
            {
                foreach (var fp in Directory.EnumerateFiles(gameDir, "nvngx_dlss*.dll", SearchOption.AllDirectories))
                {
                    string leaf = Path.GetFileName(fp);
                    if (!targetDllNames.Contains(leaf, StringComparer.OrdinalIgnoreCase)) continue;
                    string ver = "";
                    try
                    {
                        var fvi = FileVersionInfo.GetVersionInfo(fp);
                        ver = (fvi.FileVersion ?? fvi.ProductVersion ?? "").Replace(',', '.').Replace(" ", "");
                    }
                    catch { }
                    bool bakExists = File.Exists(fp + ".ucc_dlss_bak");
                    if (bakExists) hasBackup = true;
                    string role = leaf.ToLowerInvariant() switch
                    {
                        "nvngx_dlssg.dll" => "Frame Generation (DLSS-G)",
                        "nvngx_dlssd.dll" => "Ray Reconstruction (DLSS-D)",
                        _ => "Super Resolution (DLSS-SR)"
                    };
                    dlls.Add(new
                    {
                        fileName = leaf,
                        role,
                        relativePath = Path.GetRelativePath(gameDir, fp),
                        fullPath = fp,
                        version = ver,
                        generation = ClassifyDlssGeneration(ver),
                        sizeMb = Math.Round(new FileInfo(fp).Length / (1024.0 * 1024.0), 2),
                        hasBackup = bakExists
                    });
                }

                foreach (var oIni in Directory.EnumerateFiles(gameDir, "OptiScaler.ini", SearchOption.AllDirectories))
                {
                    optiInis.Add(Path.GetRelativePath(gameDir, oIni));
                    if (File.Exists(oIni + ".ucc_dlss_bak")) hasBackup = true;
                }

                string presetMarker = Path.Combine(gameDir, "ucc-dlss-preset.json");
                if (File.Exists(presetMarker))
                {
                    hasBackup = true;
                    string? rawMarker = AtomicJsonStore.ReadTextOrRecoverPrev(presetMarker);
                    var node = !string.IsNullOrWhiteSpace(rawMarker) ? JsonNode.Parse(rawMarker) : null;
                    activePreset = node?["preset"]?.GetValue<string>() ?? "Default";
                }
            }
            catch { }
        }

        // Check local offline DLSS-Vault for user-staged clean signed NVIDIA DLLs
        string vaultDir = Path.Combine(ProcessRunner.GameToolsDir, "DLSS-Vault");
        var vaultDlls = new List<object>();
        if (Directory.Exists(vaultDir))
        {
            foreach (var vfp in Directory.EnumerateFiles(vaultDir, "nvngx_dlss*.dll", SearchOption.AllDirectories))
            {
                string ver = "";
                try { ver = (FileVersionInfo.GetVersionInfo(vfp).FileVersion ?? "").Replace(',', '.').Replace(" ", ""); } catch { }
                vaultDlls.Add(new { fileName = Path.GetFileName(vfp), fullPath = vfp, version = ver, generation = ClassifyDlssGeneration(ver) });
            }
        }

        return new
        {
            ok = true,
            gameName,
            gameDir = gameDir ?? "",
            antiCheatProtected = acProtected,
            antiCheatReason = acReason,
            dlssDetected = dlls.Count > 0,
            nvapiAvailable,
            optiScalerDetected = optiInis.Count > 0,
            optiScalerFiles = optiInis,
            dlls,
            activePreset,
            hasRollbackBackup = hasBackup,
            vaultDir,
            vaultDlls,
            availablePresets = new[]
            {
                new { id = "Default", label = "Game Default Preset" },
                new { id = "E", label = "Preset E — Sharp CNN Quality / Balanced (DLSS 3.7+)" },
                new { id = "F", label = "Preset F — Ultra Quality / DLAA Anti-Ghosting" },
                new { id = "J", label = "Preset J — DLSS 4 Transformer High Sharpness" },
                new { id = "K", label = "Preset K — DLSS 4 Transformer Latest Stable (Recommended)" }
            }
        };
    }

    public object ApplyGameDlssPresetOrSwap(string gameName, string gameDir, string preset = "K", string? vaultDllPath = null)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new { ok = false, message = "Game installation folder does not exist." };

        var (acProtected, acReason) = DetectAntiCheatProtection(gameName, gameDir);
        if (acProtected)
            return new { ok = false, antiCheatBlocked = true, message = acReason };

        var validPresets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Default"] = 0,
            ["A"] = 1, ["B"] = 2, ["C"] = 3, ["D"] = 4, ["E"] = 5,
            ["F"] = 6, ["G"] = 7, ["H"] = 8, ["I"] = 9, ["J"] = 10, ["K"] = 11
        };
        string cleanPreset = validPresets.ContainsKey(preset ?? "K") ? preset!.Trim().ToUpperInvariant() : "K";
        if (cleanPreset == "DEFAULT") cleanPreset = "Default";
        int presetEnumVal = validPresets[cleanPreset];

        var swappedFiles = new List<string>();
        if (!string.IsNullOrWhiteSpace(vaultDllPath) && File.Exists(vaultDllPath))
        {
            string vaultLeaf = Path.GetFileName(vaultDllPath);
            foreach (var targetDll in Directory.EnumerateFiles(gameDir, vaultLeaf, SearchOption.AllDirectories))
            {
                string bak = targetDll + ".ucc_dlss_bak";
                if (!File.Exists(bak))
                    File.Copy(targetDll, bak, overwrite: false);
                File.Copy(vaultDllPath, targetDll, overwrite: true);
                swappedFiles.Add(Path.GetRelativePath(gameDir, targetDll));
            }
        }

        // 1) Real NVIDIA NvAPI DRS (nvapi64.dll) Driver Profile DLSS Override (0x10E41DF1 & 0x10E41DF3)
        bool nvapiApplied = false;
        string nvapiProfile = "";
        string nvapiDetail = "Skipped (Portable Isolated Mode)";
        if (!PcProfileManager.PortableIsolatedMode)
        {
            var gameExes = DiscoverGameExecutablesForDrs(gameDir);
            (nvapiApplied, nvapiProfile, nvapiDetail) = NativeNvApiDrsBridge.TryApplyDlssDrsOverride(gameName, gameExes, (uint)presetEnumVal);
        }

        // 2) Cross-Vendor OptiScaler.ini Bridge (works on AMD, Intel, AND NVIDIA!)
        var patchedOptiScalerInis = new List<string>();
        foreach (var optiIni in Directory.EnumerateFiles(gameDir, "OptiScaler.ini", SearchOption.AllDirectories).ToList())
        {
            try
            {
                if ((File.GetAttributes(optiIni) & FileAttributes.ReadOnly) != 0) continue;
                string bak = optiIni + ".ucc_dlss_bak";
                if (!File.Exists(bak))
                    File.Copy(optiIni, bak, overwrite: false);

                string patched = PatchOptiScalerIniDlssPreset(File.ReadAllText(optiIni), presetEnumVal);
                File.WriteAllText(optiIni, patched, new UTF8Encoding(false));
                patchedOptiScalerInis.Add(Path.GetRelativePath(gameDir, optiIni));
            }
            catch { }
        }
        bool optiApplied = patchedOptiScalerInis.Count > 0;

        if (!nvapiApplied && !optiApplied && swappedFiles.Count == 0)
        {
            return new
            {
                ok = false,
                preset = cleanPreset,
                nvapiApplied = false,
                nvapiDetail,
                optiScalerApplied = false,
                inspection = InspectGameDlss(gameName, gameDir),
                message = $"No active DLSS override backend available for '{gameName}': {nvapiDetail} And no OptiScaler.ini was found in '{gameDir}' — stage/install OptiScaler for this game first (on AMD/Intel/NVIDIA) or run on an NVIDIA GPU with R570+ drivers."
            };
        }

        var appliedBackends = new List<string>();
        if (nvapiApplied) appliedBackends.Add($"NVIDIA NvAPI DRS ({nvapiProfile})");
        if (optiApplied) appliedBackends.Add($"OptiScaler.ini [DLSS] ({patchedOptiScalerInis.Count} file)");
        if (swappedFiles.Count > 0) appliedBackends.Add($"DLSS Vault DLL Swap ({swappedFiles.Count} DLL)");
        string backendSummary = string.Join(" + ", appliedBackends);

        string markerPath = Path.Combine(gameDir, "ucc-dlss-preset.json");
        AtomicJsonStore.WriteJson(markerPath, new
        {
            gameName,
            preset = cleanPreset,
            presetEnumVal,
            nvapiApplied,
            nvapiProfile,
            nvapiDetail,
            optiScalerApplied = optiApplied,
            patchedOptiScalerInis,
            swappedFiles,
            appliedAtUtc = DateTime.UtcNow.ToString("O")
        }, JsonOpts);

        LiveEventBus.Emit(
            category: "action_applied",
            title: $"DLSS Preset {cleanPreset} Applied: {gameName}",
            summary: $"Applied via {backendSummary}",
            severity: "success",
            beforeValue: "Default DLSS Preset",
            afterValue: $"Preset {cleanPreset} ({backendSummary})",
            refreshTargets: new[] { "games" },
            source: "DLSS & OptiScaler Studio");

        return new
        {
            ok = true,
            preset = cleanPreset,
            presetEnumVal,
            nvapiApplied,
            nvapiProfile,
            nvapiDetail,
            optiScalerApplied = optiApplied,
            optiScalerFiles = patchedOptiScalerInis,
            swappedCount = swappedFiles.Count,
            appliedBackends,
            inspection = InspectGameDlss(gameName, gameDir),
            message = $"Applied DLSS Preset {cleanPreset} for {gameName} via {backendSummary}!"
        };
    }

    public object RollbackGameDlss(string gameName, string gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new { ok = false, message = "Game installation folder does not exist." };

        int restored = 0;
        foreach (var bak in Directory.EnumerateFiles(gameDir, "*.ucc_dlss_bak", SearchOption.AllDirectories).ToList())
        {
            string orig = bak[..^".ucc_dlss_bak".Length];
            File.Copy(bak, orig, overwrite: true);
            File.Delete(bak);
            restored++;
        }
        // Clean up any legacy nvngx.ini left by older builds
        foreach (var ini in Directory.EnumerateFiles(gameDir, "nvngx.ini", SearchOption.AllDirectories).ToList())
        {
            if (!File.Exists(ini + ".ucc_dlss_bak"))
            {
                try { File.Delete(ini); restored++; } catch { }
            }
        }

        bool nvapiReset = false;
        if (!PcProfileManager.PortableIsolatedMode && NativeNvApiDrsBridge.IsNvApiGpuAvailable())
        {
            var exes = DiscoverGameExecutablesForDrs(gameDir);
            var (okReset, _, _) = NativeNvApiDrsBridge.TryApplyDlssDrsOverride(gameName, exes, 0u);
            if (okReset) { nvapiReset = true; restored++; }
        }

        string marker = Path.Combine(gameDir, "ucc-dlss-preset.json");
        if (File.Exists(marker))
        {
            try { File.Delete(marker); } catch { }
            try { if (File.Exists(marker + ".prev")) File.Delete(marker + ".prev"); } catch { }
            try { if (File.Exists(marker + ".sha256")) File.Delete(marker + ".sha256"); } catch { }
        }

        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Rolled Back DLSS Override: {gameName}",
            summary: $"Restored {restored} item(s){(nvapiReset ? " + reset NVIDIA NvAPI DRS profile" : "")}",
            severity: "info",
            refreshTargets: new[] { "games" },
            source: "DLSS & OptiScaler Studio");

        return new
        {
            ok = true,
            restoredCount = restored,
            nvapiReset,
            inspection = InspectGameDlss(gameName, gameDir),
            message = $"Rolled back DLSS overrides{(nvapiReset ? " (incl. NVIDIA NvAPI DRS reset)" : "")} & restored original files ({restored} item(s)) for {gameName}!"
        };
    }

    // =========================================================================
    // 4C. 21:9 (3440x1440) & 32:9 ULTRAWIDE HOR+ FOV & PILLARBOX FIXER
    // =========================================================================

    [GeneratedRegex(@"(?i)elden\s*ring")]
    private static partial Regex UwEldenRingRx();

    [GeneratedRegex(@"(?i)sekiro")]
    private static partial Regex UwSekiroRx();

    [GeneratedRegex(@"(?i)armored\s*core\s*vi")]
    private static partial Regex UwAc6Rx();

    [GeneratedRegex(@"(?i)persona\s*(3\s*reload|5\s*royal)")]
    private static partial Regex UwPersonaRx();

    [GeneratedRegex(@"(?i)final\s*fantasy\s*xvi")]
    private static partial Regex UwFf16Rx();

    [GeneratedRegex(@"(?i)final\s*fantasy\s*vii\s*rebirth")]
    private static partial Regex UwFf7RebirthRx();

    [GeneratedRegex(@"(?i)metal\s*gear\s*solid")]
    private static partial Regex UwMgsRx();

    [GeneratedRegex(@"(?i)hollow\s*knight")]
    private static partial Regex UwHollowKnightRx();

    [GeneratedRegex(@"(?i)resident\s*evil\s*(2|3|4|7|village)")]
    private static partial Regex UwResidentEvilRx();

    private static readonly (Regex TitleRx, string ToolName, string Url, string Note)[] CuratedUltrawideCommunityFixes =
    {
        (UwEldenRingRx(), "Flawless Widescreen / ErPatcher (Offline Only!)", "https://www.flawlesswidescreen.org/", "Removes 16:9 black pillarboxes — run strictly with EAC offline!"),
        (UwSekiroRx(), "Sekiro FPS Unlocker & Ultrawide", "https://github.com/uberhalit/SekiroFpsUnlockAndMore", "Unlocks native 21:9 / 32:9 Hor+ FOV + 120+ FPS."),
        (UwAc6Rx(), "AC6 Ultrawide Cutscene Fix", "https://github.com/Lyall/AC6Fix", "Removes cutscene pillarboxing on 3440x1440 displays."),
        (UwPersonaRx(), "Lyall P3RFix / P5RFix", "https://github.com/Lyall/P3RFix", "Unlocks true 21:9 3440x1440 gameplay & UI alignment."),
        (UwFf16Rx(), "Lyall FFXVIFix", "https://github.com/Lyall/FFXVIFix", "Removes 16:9 pillarboxing, unlocks cutscene FPS & Hor+ FOV."),
        (UwFf7RebirthRx(), "Lyall FF7RebirthFix", "https://github.com/Lyall/FF7RebirthFix", "Native 21:9 / 32:9 aspect ratio & Hor+ FOV fix."),
        (UwMgsRx(), "Lyall MGSHDFix / MGSVFix", "https://github.com/Lyall/MGSHDFix", "True 21:9 widescreen & HUD centering."),
        (UwHollowKnightRx(), "Hollow Knight Ultrawide / Lyall", "https://www.pcgamingwiki.com/wiki/Hollow_Knight", "Expands 2D room camera viewport cleanly to 21:9."),
        (UwResidentEvilRx(), "REFramework Ultrawide FOV", "https://github.com/praydog/REFramework", "Enables Ultrawide Aspect Ratio & vignette removal in RE Engine.")
    };

    private static (int Width, int Height, string AspectLabel) DetectActiveDisplayAspect()
    {
        try
        {
            if (!PcProfileManager.PortableIsolatedMode)
            {
                var primary = System.Windows.Forms.Screen.PrimaryScreen?.Bounds;
                if (primary.HasValue && primary.Value.Width > 0 && primary.Value.Height > 0)
                {
                    int w = primary.Value.Width;
                    int h = primary.Value.Height;
                    double ratio = (double)w / h;
                    string lbl = ratio >= 3.2 ? $"32:9 Super-Ultrawide ({w}x{h})"
                        : ratio >= 2.1 ? $"21:9 Ultrawide ({w}x{h})"
                        : $"16:9 Standard ({w}x{h})";
                    return (w, h, lbl);
                }
            }
        }
        catch { }
        return (3440, 1440, "21:9 Ultrawide (3440x1440 Target)");
    }

    private static List<string> FindUnrealConfigDirs(string gameName, string? gameDir, string? overrideConfigRoot = null)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(overrideConfigRoot) && Directory.Exists(overrideConfigRoot))
        {
            dirs.Add(overrideConfigRoot);
            return dirs;
        }

        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            try
            {
                foreach (var d in Directory.EnumerateDirectories(gameDir, "Windows*", SearchOption.AllDirectories).Take(40))
                {
                    if (d.Contains(@"\Saved\Config\", StringComparison.OrdinalIgnoreCase))
                        dirs.Add(d);
                }
            }
            catch { }
        }

        if (!PcProfileManager.PortableIsolatedMode && !string.IsNullOrWhiteSpace(gameName))
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string compact = Regex.Replace(gameName, @"[^A-Za-z0-9]", "");
            if (compact.Length >= 3 && Directory.Exists(localApp))
            {
                try
                {
                    foreach (var top in Directory.EnumerateDirectories(localApp))
                    {
                        string leaf = Regex.Replace(Path.GetFileName(top), @"[^A-Za-z0-9]", "");
                        if (leaf.Length < 3) continue;
                        if (!leaf.Contains(compact, StringComparison.OrdinalIgnoreCase) && !compact.Contains(leaf, StringComparison.OrdinalIgnoreCase))
                            continue;
                        string savedCfg = Path.Combine(top, "Saved", "Config");
                        if (!Directory.Exists(savedCfg)) continue;
                        foreach (var sub in Directory.EnumerateDirectories(savedCfg, "Windows*"))
                            dirs.Add(sub);
                    }
                }
                catch { }
            }
        }

        return dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public object InspectGameUltrawide(string gameName, string? gameDir, string? overrideConfigRoot = null)
    {
        var (detW, detH, aspectLbl) = DetectActiveDisplayAspect();
        var (acProtected, acReason) = DetectAntiCheatProtection(gameName, gameDir);
        var ueDirs = FindUnrealConfigDirs(gameName, gameDir, overrideConfigRoot);

        bool isUnreal = ueDirs.Count > 0
            || (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir) && Directory.EnumerateFiles(gameDir, "*Unreal*", SearchOption.TopDirectoryOnly).Any())
            || (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(Path.Combine(gameDir ?? "", "Engine", "Binaries")));

        bool yfovApplied = false;
        bool hasBackup = false;
        foreach (var d in ueDirs)
        {
            string eng = Path.Combine(d, "Engine.ini");
            if (File.Exists(eng + ".ucc_uw_bak") || File.Exists(Path.Combine(d, "GameUserSettings.ini.ucc_uw_bak")))
                hasBackup = true;
            if (File.Exists(eng) && File.ReadAllText(eng).Contains("AspectRatio_MaintainYFOV", StringComparison.OrdinalIgnoreCase))
                yfovApplied = true;
        }

        var communityHit = CuratedUltrawideCommunityFixes.FirstOrDefault(c => !string.IsNullOrWhiteSpace(gameName) && c.TitleRx.IsMatch(gameName));

        return new
        {
            ok = true,
            gameName,
            gameDir = gameDir ?? "",
            detectedDisplay = new { width = detW, height = detH, label = aspectLbl },
            antiCheatProtected = acProtected,
            antiCheatReason = acReason,
            isUnrealEngine = isUnreal,
            unrealConfigDirs = ueDirs,
            horPlusYfovApplied = yfovApplied,
            hasRollbackBackup = hasBackup,
            communityFix = communityHit.ToolName != null
                ? new { toolName = communityHit.ToolName, url = communityHit.Url, note = communityHit.Note }
                : null
        };
    }

    public static string PatchUnrealEngineIniForHorPlus(string existingIni)
    {
        const string section = "[/Script/Engine.LocalPlayer]";
        const string keyVal = "AspectRatioAxisConstraint=AspectRatio_MaintainYFOV";

        string text = existingIni ?? "";
        if (Regex.IsMatch(text, @"(?im)^\s*AspectRatioAxisConstraint\s*="))
        {
            return Regex.Replace(text, @"(?im)^\s*AspectRatioAxisConstraint\s*=.*$", keyVal);
        }
        if (text.Contains(section, StringComparison.OrdinalIgnoreCase))
        {
            return Regex.Replace(text, Regex.Escape(section), $"{section}\r\n{keyVal}", RegexOptions.IgnoreCase);
        }
        var sb = new StringBuilder(text.TrimEnd());
        if (sb.Length > 0) sb.AppendLine().AppendLine();
        sb.AppendLine(section);
        sb.AppendLine(keyVal);
        return sb.ToString();
    }

    public static string PatchUnrealGameUserSettingsResolution(string existingIni, int width, int height)
    {
        string text = existingIni ?? "";
        var replacements = new (string Key, string Val)[]
        {
            ("ResolutionSizeX", width.ToString(CultureInfo.InvariantCulture)),
            ("ResolutionSizeY", height.ToString(CultureInfo.InvariantCulture)),
            ("LastUserConfirmedResolutionSizeX", width.ToString(CultureInfo.InvariantCulture)),
            ("LastUserConfirmedResolutionSizeY", height.ToString(CultureInfo.InvariantCulture)),
            ("FullscreenMode", "1")
        };

        foreach (var (k, v) in replacements)
        {
            if (Regex.IsMatch(text, $@"(?im)^\s*{k}\s*="))
                text = Regex.Replace(text, $@"(?im)^\s*{k}\s*=.*$", $"{k}={v}");
            else
                text = text.TrimEnd() + $"\r\n{k}={v}\r\n";
        }
        return text;
    }

    public object ApplyGameUltrawideFix(string gameName, string? gameDir, int targetWidth = 3440, int targetHeight = 1440, string? overrideConfigRoot = null)
    {
        var (acProtected, acReason) = DetectAntiCheatProtection(gameName, gameDir);
        if (acProtected)
            return new { ok = false, antiCheatBlocked = true, message = acReason };

        int w = Math.Clamp(targetWidth, 1280, 7680);
        int h = Math.Clamp(targetHeight, 720, 4320);

        var ueDirs = FindUnrealConfigDirs(gameName, gameDir, overrideConfigRoot);
        if (ueDirs.Count == 0 && !string.IsNullOrWhiteSpace(overrideConfigRoot))
        {
            Directory.CreateDirectory(overrideConfigRoot);
            ueDirs.Add(overrideConfigRoot);
        }
        if (ueDirs.Count == 0 && !string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            string fallbackCfg = Path.Combine(gameDir, "Saved", "Config", "WindowsNoEditor");
            Directory.CreateDirectory(fallbackCfg);
            ueDirs.Add(fallbackCfg);
        }

        if (ueDirs.Count == 0)
            return new { ok = false, message = "Could not locate game config folder — launch the game once first so it creates its config directory." };

        var patchedFiles = new List<string>();
        foreach (var d in ueDirs)
        {
            string engPath = Path.Combine(d, "Engine.ini");
            string existingEng = File.Exists(engPath) ? File.ReadAllText(engPath) : "";
            if (File.Exists(engPath) && !File.Exists(engPath + ".ucc_uw_bak"))
                File.Copy(engPath, engPath + ".ucc_uw_bak", overwrite: false);
            File.WriteAllText(engPath, PatchUnrealEngineIniForHorPlus(existingEng), new UTF8Encoding(false));
            patchedFiles.Add(engPath);

            string gusPath = Path.Combine(d, "GameUserSettings.ini");
            string existingGus = File.Exists(gusPath) ? File.ReadAllText(gusPath) : "[/Script/Engine.GameUserSettings]\r\n";
            if (File.Exists(gusPath) && !File.Exists(gusPath + ".ucc_uw_bak"))
                File.Copy(gusPath, gusPath + ".ucc_uw_bak", overwrite: false);
            File.WriteAllText(gusPath, PatchUnrealGameUserSettingsResolution(existingGus, w, h), new UTF8Encoding(false));
            patchedFiles.Add(gusPath);
        }

        return new
        {
            ok = true,
            targetWidth = w,
            targetHeight = h,
            patchedFiles,
            inspection = InspectGameUltrawide(gameName, gameDir, overrideConfigRoot),
            message = $"Applied Hor+ Ultrawide FOV (MaintainYFOV) & {w}x{h} borderless resolution across {patchedFiles.Count} config file(s)!"
        };
    }

    public object RollbackGameUltrawideFix(string gameName, string? gameDir, string? overrideConfigRoot = null)
    {
        var ueDirs = FindUnrealConfigDirs(gameName, gameDir, overrideConfigRoot);
        int restored = 0;
        foreach (var d in ueDirs)
        {
            foreach (var leaf in new[] { "Engine.ini", "GameUserSettings.ini" })
            {
                string fp = Path.Combine(d, leaf);
                string bak = fp + ".ucc_uw_bak";
                if (File.Exists(bak))
                {
                    File.Copy(bak, fp, overwrite: true);
                    File.Delete(bak);
                    restored++;
                }
            }
        }
        return new
        {
            ok = true,
            restoredCount = restored,
            inspection = InspectGameUltrawide(gameName, gameDir, overrideConfigRoot),
            message = restored > 0
                ? $"Restored {restored} original aspect-ratio config backup(s) for {gameName}!"
                : "No ultrawide backups needed restoration."
        };
    }

    public void Dispose()
    {
        try { _idleBgCts.Cancel(); _idleBgCts.Dispose(); } catch { }
        try { _onnxSession?.Dispose(); } catch { }
        try { _onnxLock.Dispose(); } catch { }
    }
}

/// <summary>
/// Pure C# XLM-RoBERTa / SentencePiece Unigram Tokenizer for multilingual-e5-small (reads HuggingFace tokenizer.json).
/// Zero native tokenizer DLL dependencies; supports 100+ languages including English, Türkçe, and Deutsch.
/// </summary>
internal sealed partial class SentencePieceUnigramTokenizer
{
    private readonly Dictionary<string, (int Id, float Score)> _vocab;
    private readonly int _maxPieceLen;
    private const int BosId = 0; // <s>
    private const int DefaultPadId = 1; // <pad>
    private const int EosId = 2; // </s>
    private const int UnkId = 3; // <unk>

    public long PadTokenId { get; }

    [GeneratedRegex(@"\s+")]
    private static partial Regex TokenizerWhitespaceRx();

    private SentencePieceUnigramTokenizer(Dictionary<string, (int Id, float Score)> vocab, int maxPieceLen)
    {
        _vocab = vocab;
        _maxPieceLen = maxPieceLen;
        PadTokenId = vocab.TryGetValue("<pad>", out var pad) ? pad.Id : DefaultPadId;
    }

    public static SentencePieceUnigramTokenizer LoadFromTokenizerJson(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var doc = JsonDocument.Parse(fs);
        var vocabArr = doc.RootElement.GetProperty("model").GetProperty("vocab");
        int cap = vocabArr.GetArrayLength();
        var dict = new Dictionary<string, (int Id, float Score)>(cap, StringComparer.Ordinal);
        int maxLen = 1;
        int id = 0;
        foreach (var entry in vocabArr.EnumerateArray())
        {
            string piece = entry[0].GetString() ?? "";
            float score = entry[1].GetSingle();
            if (piece.Length > 0)
            {
                dict[piece] = (id, score);
                if (piece.Length > maxLen) maxLen = piece.Length;
            }
            id++;
        }
        return new SentencePieceUnigramTokenizer(dict, Math.Min(maxLen, 32));
    }

    public long[] Encode(string text, int maxTokens = 128)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new long[] { BosId, EosId };

        string cleaned = TokenizerWhitespaceRx().Replace(text.Normalize(NormalizationForm.FormKC).Trim(), " ");
        string spText = "\u2581" + cleaned.Replace(" ", "\u2581");

        var ids = new List<long>(Math.Min(maxTokens, 64)) { BosId };
        int n = spText.Length;
        var bestScore = new float[n + 1];
        var bestPrev = new int[n + 1];
        var bestId = new int[n + 1];
        Array.Fill(bestScore, float.NegativeInfinity);
        bestScore[0] = 0f;

        for (int i = 0; i < n; i++)
        {
            if (float.IsNegativeInfinity(bestScore[i])) continue;
            int maxL = Math.Min(_maxPieceLen, n - i);
            bool matchedAny = false;
            for (int len = 1; len <= maxL; len++)
            {
                string sub = spText.Substring(i, len);
                if (_vocab.TryGetValue(sub, out var tok))
                {
                    matchedAny = true;
                    float cand = bestScore[i] + tok.Score;
                    if (cand > bestScore[i + len])
                    {
                        bestScore[i + len] = cand;
                        bestPrev[i + len] = i;
                        bestId[i + len] = tok.Id;
                    }
                }
            }
            if (!matchedAny)
            {
                int step = char.IsHighSurrogate(spText[i]) && i + 1 < n ? 2 : 1;
                float cand = bestScore[i] - 20f;
                if (cand > bestScore[i + step])
                {
                    bestScore[i + step] = cand;
                    bestPrev[i + step] = i;
                    bestId[i + step] = UnkId;
                }
            }
        }

        var rev = new List<int>(64);
        int cur = n;
        while (cur > 0)
        {
            rev.Add(bestId[cur]);
            int prev = bestPrev[cur];
            if (prev >= cur) break;
            cur = prev;
        }
        for (int k = rev.Count - 1; k >= 0 && ids.Count < maxTokens - 1; k--)
            ids.Add(rev[k]);

        ids.Add(EosId);
        return ids.ToArray();
    }
}
