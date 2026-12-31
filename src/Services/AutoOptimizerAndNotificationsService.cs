using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class OptimalGameRecipe
{
    public string GameId { get; set; } = "";
    public string DisplayTarget { get; set; } = "Desk4K240";         // Desk4K240 | Desk1080p480 | Desk480CrtShaderBeam | CouchTv4K120Hgig | DualOledExtended
    public int FpsCap { get; set; } = 230;                           // 230 | 460 | 116 | 60 | 0
    public string HdrPipeline { get; set; } = "NativeOrModHdr";      // RenoDx16Bit | SpecialKScRgb | NativeHdr | AutoHdrSafe | SdrEsports
    public string UpscalerAndApi { get; set; } = "Native4KRaster";   // OptiScalerFsr4ZeroFg | Dxvk32AsyncVulkan | Native4KRaster
    public string GpuProfile { get; set; } = "Tuned";                // Tuned (347W) | Quiet (260W) | Stock
    public string AudioAndEq { get; set; } = "Surround71Atmos";      // Surround71Atmos | Surround71Footsteps | Surround71Racing | CoupleDualHeadphones | NucleusSplitHeadphones | Compat16Bit48kHz
    public bool IsUserOverridden { get; set; }
    public bool HasAntiCheatGuard { get; set; }
    public List<string> Rationale { get; set; } = new();
}

public sealed class OptimalFilmRecipe
{
    public string FilmId { get; set; } = "";
    public string ShaderProfile { get; set; } = "Reference35mm";     // Reference35mm | Restoration4K
    public string DisplayTarget { get; set; } = "CurrentActive";     // CurrentActive | Desk1300NitFp16 | CouchTv800NitFilmmaker
    public int PeakNits { get; set; } = 1300;                        // 1300 | 800
    public string AudioMode { get; set; } = "KeepCurrent";           // KeepCurrent | Solo71Atmos | CoupleDualHeadphones | TvPlusSpeakersRoom
    public string SubtitleStyle { get; set; } = "Silver150Nit";      // Silver150Nit | WarmCream120Nit
    public bool IsUserOverridden { get; set; }
    public List<string> Rationale { get; set; } = new();
}

public sealed class OptimalMusicRecipe
{
    public string ItemId { get; set; } = "";
    public string WasapiMode { get; set; } = "SharedEqCouple";       // SharedEqCouple | ExclusiveBitPerfect
    public string EqPreset { get; set; } = "neutral";                // neutral | cinematic | natural
    public string OutputRouting { get; set; } = "KeepCurrent";       // KeepCurrent | SoloHeadphone1 | DualHeadphonesSame | TvDarkRoom0Nit | AllTogether
    public string GpuAcousticMode { get; set; } = "Quiet";           // Quiet (0-RPM silent room) | KeepCurrent
    public bool IsUserOverridden { get; set; }
    public List<string> Rationale { get; set; } = new();
}

public sealed class OptimalTvRecipe
{
    public string SeriesId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Year { get; set; } = "";
    public string Genres { get; set; } = "";
    public string EpisodeCode { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string ShaderProfile { get; set; } = "Restoration4K";     // Reference35mm | Restoration4K
    public string DisplayTarget { get; set; } = "CurrentActive";     // CurrentActive | Desk1300NitFp16 | CouchTv800NitFilmmaker
    public int PeakNits { get; set; } = 1200;
    public string AudioMode { get; set; } = "KeepCurrent";           // KeepCurrent | Solo71Atmos | CoupleDualHeadphones | TvPlusSpeakersRoom | SoloSpeakers
    public string SubtitleStyle { get; set; } = "Silver150Nit";      // Silver150Nit | WarmCream120Nit
    public bool IsUserOverridden { get; set; }
    public List<string> Rationale { get; set; } = new();
}

public sealed class PerItemOverridesStore
{
    public Dictionary<string, OptimalGameRecipe> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, OptimalFilmRecipe> Films { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, OptimalTvRecipe> TvSeries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, OptimalMusicRecipe> Music { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class PopupCategoryToggles
{
    public bool DownloadStarted { get; set; } = true;
    public bool DownloadFinished { get; set; } = true;
    public bool ActionApplied { get; set; } = true;
    public bool SceneAutotune { get; set; } = true;
    public bool HardwareAudioDisplay { get; set; } = true;
    public bool PathHealed { get; set; } = true;
    public bool VramAutoUnload { get; set; } = true;
    public bool StorageThermalHealth { get; set; } = true;
    public bool PortableAndSync { get; set; } = true;
    public bool ErrorWarning { get; set; } = true;
}

public sealed class NotificationPolicyConfig
{
    // Defaults to 0 so legacy pre-v10.18 notification-policy.json files (which omit PopupsSchemaVersion)
    // automatically migrate to schema v2 (rich_popup ON unless GlobalSilenceActive was explicitly set).
    public int PopupsSchemaVersion { get; set; } = 0;
    public string UiMode { get; set; } = "rich_popup"; // rich_popup (default!) | minimal_toast | errors_only | silent_inline
    public bool SuppressScriptPopups { get; set; } = true;
    public bool GlobalSilenceActive { get; set; } = false;
    public bool PopupsMasterEnabled { get; set; } = true;
    public bool DesktopToastWhenMinimized { get; set; } = true;
    public bool PopupSoundEnabled { get; set; } = true;
    public string PopupPosition { get; set; } = "bottom-right"; // bottom-right | top-right | bottom-left | top-left
    public int PopupDurationSec { get; set; } = 6; // 3..15 seconds (pauses on hover)
    public bool AutoRefreshRelatedViews { get; set; } = true;
    public PopupCategoryToggles Categories { get; set; } = new();
}

public sealed class AutoTunePreSessionSnapshot
{
    public string Id { get; set; } = "ats_" + Guid.NewGuid().ToString("N")[..8];
    public string Domain { get; set; } = "game"; // game | film | tv
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string ProcessStemHint { get; set; } = "";
    public string PriorGpuProfile { get; set; } = "Quiet";
    public string PriorDisplayMode { get; set; } = "Desk";
    public int PriorPeakNits { get; set; } = 1200;
    public string PriorEqPreset { get; set; } = "neutral";
    public DateTime LaunchedUtc { get; set; } = DateTime.UtcNow;
    public bool HasSeenProcessAlive { get; set; }
    public DateTime? FirstObservedExitUtc { get; set; }
}

public sealed class AutoTuneRestorePersistenceState
{
    public bool AutoRestoreOnExit { get; set; } = true;
    public AutoTunePreSessionSnapshot? Pending { get; set; }
    public string LastRestoredSummary { get; set; } = "";
    public string LastRestoredIso { get; set; } = "";
}

public sealed class AutoOptimizerAndNotificationsService
{
    private readonly ProcessRunner _runner;
    private readonly HardwareAndTvService _hwTv;
    private readonly AudioAndMicService _audio;
    private readonly GamesCoopAndOverlaysService _gamesCoop;
    private readonly CinemaAndSystemService _cinema;
    private readonly TvSeriesService _tvSeries;
    private readonly MusicAndQobuzService _music;
    private readonly TasteDiscoveryAndSpaceService _taste;
    private readonly DevicesAndHistoryService _devices;

    private readonly string _overridesPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "per-item-optimal-overrides.json");
    private readonly string _notifPolicyPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "notification-policy.json");
    private readonly string _sessionRestorePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "autotune-session-restore.json");

    private PerItemOverridesStore? _overrides;
    private NotificationPolicyConfig? _notifPolicy;
    private readonly Lock _restoreLock = new();
    private AutoTuneRestorePersistenceState? _restoreState;
    private GameMetricsOverlayService? _gameOverlay;
    private HdrGuardAndModUpdaterService? _hdrGuard;
    private AudioAutomationAndRemoteService? _undoSvc;
    private CancellationTokenSource? _restoreCts;
    private bool _restoreMonitorStarted;

    public void AttachRuntimeLifecycleServices(GameMetricsOverlayService gameOverlay, HdrGuardAndModUpdaterService hdrGuard)
    {
        _gameOverlay = gameOverlay;
        _hdrGuard = hdrGuard;
    }

    public void AttachUndoService(AudioAutomationAndRemoteService undoSvc) => _undoSvc = undoSvc;

    private static readonly Regex OnlineAntiCheatRegex = new(
        @"(?i)\b(counter-strike|cs2|csgo|dota\s*2|team\s*fortress|valorant|rainbow\s*six|apex\s*legends|fortnite|pubg|battlefield|call\s*of\s*duty.*warzone|helldivers|rust|destiny\s*2|overwatch|rocket\s*league|elden\s*ring\s*nightreign)\b",
        RegexOptions.Compiled);

    private static readonly Regex ShooterRegex = new(
        @"(?i)\b(shooter|fps|sniper|counter-strike|doom|ultrakill|dusk|amid\s*evil|turbo\s*overkill|black\s*mesa|half-life|metro|stalker|prey|wolfenstein|bioshock|titanfall|left\s*4\s*dead)\b",
        RegexOptions.Compiled);

    private static readonly Regex RacingSimRegex = new(
        @"(?i)\b(racing|driving|assetto|beamng|forza|dirt|f1\s*20|project\s*cars|euro\s*truck|american\s*truck|wreckfest|sonic\s*&\s*all-stars\s*racing)\b",
        RegexOptions.Compiled);

    private static readonly Regex Lightweight2dOrStrategyRegex = new(
        @"(?i)\b(tis-100|baba\s*is\s*you|7\s*billion\s*humans|last\s*call\s*bbs|infinifactory|opus\s*magnum|shenzhen|balatro|slay\s*the\s*spire|vampire\s*survivors|ufo\s*50|ibb\s*&\s*obb|into\s*the\s*breach|ftl|papers\s*please|return\s*of\s*the\s*obra\s*dinn|disco\s*elysium|europa\s*universalis|hearts\s*of\s*iron|crusader\s*kings|civilization|factorio|prison\s*architect|rimworld|stardew|terraria|celeste|shovel\s*knight|dead\s*cells|crypt\s*of\s*the\s*necrodancer)\b",
        RegexOptions.Compiled);

    public AutoOptimizerAndNotificationsService(
        ProcessRunner runner,
        HardwareAndTvService hwTv,
        AudioAndMicService audio,
        GamesCoopAndOverlaysService gamesCoop,
        CinemaAndSystemService cinema,
        TvSeriesService tvSeries,
        MusicAndQobuzService music,
        TasteDiscoveryAndSpaceService taste,
        DevicesAndHistoryService devices)
    {
        _runner = runner;
        _hwTv = hwTv;
        _audio = audio;
        _gamesCoop = gamesCoop;
        _cinema = cinema;
        _tvSeries = tvSeries;
        _music = music;
        _taste = taste;
        _devices = devices;
    }

    private PerItemOverridesStore GetOverrides()
    {
        if (_overrides != null) return _overrides;
        if (File.Exists(_overridesPath))
        {
            try
            {
                _overrides = JsonSerializer.Deserialize<PerItemOverridesStore>(File.ReadAllText(_overridesPath));
                if (_overrides != null) return _overrides;
            }
            catch { }
        }
        _overrides = new PerItemOverridesStore();
        return _overrides;
    }

    private void SaveOverrides()
    {
        if (_overrides == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_overridesPath)!);
        File.WriteAllText(_overridesPath, JsonSerializer.Serialize(_overrides, UccJson.Indented), new UTF8Encoding(false));
    }

    public object GetAllCustomOverridesSummary()
    {
        var store = GetOverrides();
        return new
        {
            ok = true,
            gamesCount = store.Games.Count,
            filmsCount = store.Films.Count,
            tvCount = store.TvSeries.Count,
            musicCount = store.Music.Count,
            totalCount = store.Games.Count + store.Films.Count + store.TvSeries.Count + store.Music.Count,
            gameIds = store.Games.Keys.OrderBy(k => k).ToList(),
            filmIds = store.Films.Keys.OrderBy(k => k).ToList(),
            tvIds = store.TvSeries.Keys.OrderBy(k => k).ToList(),
            musicIds = store.Music.Keys.OrderBy(k => k).ToList()
        };
    }

    public object ResetAllAutoTuneOverrides(string domain = "all")
    {
        var store = GetOverrides();
        string dom = (domain ?? "all").Trim().ToLowerInvariant();
        int cleared = 0;
        if (dom is "all" or "game" or "games") { cleared += store.Games.Count; store.Games.Clear(); }
        if (dom is "all" or "film" or "films" or "movie" or "movies") { cleared += store.Films.Count; store.Films.Clear(); }
        if (dom is "all" or "tv" or "tvseries" or "series") { cleared += store.TvSeries.Count; store.TvSeries.Clear(); }
        if (dom is "all" or "music" or "audio") { cleared += store.Music.Count; store.Music.Clear(); }
        SaveOverrides();
        _runner.Log("Auto-Tune", $"Reset {cleared} custom Auto-Tune override(s) for domain '{dom}'.");
        return new
        {
            ok = true,
            domain = dom,
            clearedCount = cleared,
            summary = GetAllCustomOverridesSummary(),
            message = cleared > 0
                ? $"Reset {cleared} custom Auto-Tune override(s) in '{dom}' back to hardware auto-detection!"
                : $"No saved custom Auto-Tune overrides found in '{dom}'."
        };
    }

    // ================= 1. PER-GAME AUTOMATIC OPTIMAL RECIPE + FULL OVERRIDE =================
    public OptimalGameRecipe GetOptimalGameRecipe(string gameId)
    {
        var store = GetOverrides();
        var games = _taste.GetEnrichedGames(false);
        var g = games.FirstOrDefault(x => string.Equals(x["id"]?.GetValue<string>(), gameId, StringComparison.OrdinalIgnoreCase));
        if (g == null) return new OptimalGameRecipe { GameId = gameId };

        if (store.Games.TryGetValue(gameId, out var saved))
        {
            saved.IsUserOverridden = true;
            return saved;
        }

        string name = g["name"]?.GetValue<string>() ?? "";
        string engine = g["engine"]?.GetValue<string>() ?? "";
        string api = g["api"]?.GetValue<string>() ?? "";
        int bitness = g["bitness"]?.GetValue<int>() ?? 64;
        string hdrStatus = g["hdrStatus"]?.GetValue<string>() ?? "SDR";
        bool hasOpti = g["hasOptiScaler"]?.GetValue<bool>() ?? false;
        bool hasDxvk = g["hasDxvk"]?.GetValue<bool>() ?? false;
        bool is480 = g["isEsports480"]?.GetValue<bool>() ?? false;
        bool crtShelf = g["shelfCrtArcade"]?.GetValue<bool>() ?? false;
        bool isCoop = g["isCoop"]?.GetValue<bool>() ?? false;
        string coopTier = g["coopTier"]?.GetValue<string>() ?? "";
        string nuc = g["nucleusHandler"]?.GetValue<string>() ?? "";
        string genres = string.Join(" ", g["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
        string blob = $"{name} {genres} {engine} {api}";

        bool antiCheat = OnlineAntiCheatRegex.IsMatch(name);
        var rationale = new List<string>();

        // A. Hardware-Aware Display & Refresh Target + FPS Cap (works on ANY GPU / monitor!)
        var hw = _hwTv.GetHardwareTierProfile();
        int deskNits = PcProfileManager.Current.PeakNitsDesk4k;
        string displayTarget = "Desk4K240";
        int fpsCap = hw.IsOwnerRig ? (g["fpsCap4K240"]?.GetValue<int>() ?? hw.RecommendedVrrCap) : hw.RecommendedVrrCap;
        if (is480 && hw.MaxMonitorHz >= 360)
        {
            displayTarget = "Desk1080p480";
            fpsCap = hw.IsOwnerRig ? (g["fpsCapFHD480"]?.GetValue<int>() ?? hw.Recommended480Cap) : hw.Recommended480Cap;
            rationale.Add($"Native 1080p @ {hw.MaxMonitorHz}Hz ({fpsCap} FPS VRR cap): ultra-low motion persistence for competitive reaction speed.");
        }
        else
        {
            rationale.Add($"{hw.ActiveWidth}×{hw.ActiveHeight} @ {hw.ActiveHz}Hz ({fpsCap} FPS VRR cap): zero-tear FreeSync/G-Sync headroom on {hw.GpuName}.");
            if (!string.IsNullOrEmpty(nuc))
                rationale.Add($"Optional 2-Player Dual-OLED Nucleus handler ('{nuc}') available via Override or Wife & Me Co-Op Lounge.");
            else if (crtShelf && hw.MaxMonitorHz >= 360 && Lightweight2dOrStrategyRegex.IsMatch(name))
                rationale.Add("Optional 480Hz CRT ShaderBeam rolling scanout available via Override or Game Studio.");
        }

        // B. HDR Pipeline
        string hdrPipe;
        if (antiCheat)
        {
            hdrPipe = is480 ? "SdrEsports" : "AutoHdrSafe";
            rationale.Add("Anti-Cheat Safe Guard: blocks dxgi.dll hooks (RenoDX/Special K/OptiScaler) so kernel anti-cheat stays 100% clean.");
        }
        else if (hdrStatus.Contains("RenoDX", StringComparison.OrdinalIgnoreCase) || hdrStatus.Contains("Luma", StringComparison.OrdinalIgnoreCase))
        {
            hdrPipe = "RenoDx16Bit";
            rationale.Add("RenoDX/Luma 16-bit Shader HDR active (Windows Auto HDR disabled to prevent double tone-mapping).");
        }
        else if (hdrStatus.Contains("Special K", StringComparison.OrdinalIgnoreCase))
        {
            hdrPipe = "SpecialKScRgb";
            rationale.Add($"Special K 16-bit scRGB HDR active for crisp {deskNits:N0}-nit highlights.");
        }
        else if (hdrStatus == "Native HDR")
        {
            hdrPipe = "NativeHdr";
            rationale.Add($"Native Engine 10-bit/16-bit HDR output verified (calibrated target: {deskNits:N0} nits).");
        }
        else if (engine.Contains("Unreal", StringComparison.OrdinalIgnoreCase) || engine.Contains("Unity", StringComparison.OrdinalIgnoreCase))
        {
            hdrPipe = "RenoDx16Bit";
            rationale.Add($"SDR {engine} engine detected -> eligible for 1-click offline RenoDX 16-bit Native HDR upgrade!");
        }
        else
        {
            hdrPipe = "SpecialKScRgb";
            rationale.Add("SDR DirectX engine -> eligible for Special K 16-bit scRGB HDR promotion.");
        }

        // C. Upscaler & API (Strictly Zero Frame Generation — reads REAL live OptiScaler.ini + smart per-game recommendation!)
        string upscaler = "Native4KRaster";
        if (!antiCheat)
        {
            string gDir = g["dir"]?.GetValue<string>() ?? "";
            string liveOptiMode = hasOpti ? GameOptimizationEngineService.ReadLiveUpscalerLabelQuick(name, gDir) : "";
            var smartRec = GameOptimizationEngineService.RecommendUpscalerForGame(hw, name, is480, null);

            if (!string.IsNullOrEmpty(liveOptiMode))
            {
                upscaler = liveOptiMode.Contains("Native", StringComparison.OrdinalIgnoreCase) ? "Native4KRaster" : "OptiScalerFsr4ZeroFg";
                rationale.Add($"Live OptiScaler.ini active: {liveOptiMode} • Recommended: {smartRec.RecLabel} (runner-up: {smartRec.RunnerUpLabel}).");
            }
            else if (hasOpti || (hw.GpuTier is "Entry" or "Mid" && hw.ActiveHeight >= 1440))
            {
                upscaler = smartRec.RecMode == "native" ? "Native4KRaster" : "OptiScalerFsr4ZeroFg";
                rationale.Add($"Recommended: {smartRec.RecLabel} — {smartRec.Reason} (Textures: {hw.TextureBudget} for {hw.VramGb} GB VRAM).");
            }
            else if (hasDxvk || api.Contains("D3D9", StringComparison.OrdinalIgnoreCase) || (bitness == 32 && api.Contains("D3D11", StringComparison.OrdinalIgnoreCase)))
            {
                upscaler = "Dxvk32AsyncVulkan";
                rationale.Add("DXVK 3.2 Vulkan translation: eliminates legacy D3D9/32-bit draw-call driver stutters.");
            }
            else
            {
                rationale.Add($"Recommended: {smartRec.RecLabel} ({hw.TextureBudget} textures for {hw.VramGb} GB VRAM). {smartRec.Reason}");
            }
        }

        // D. GPU Silicon Profile (respect 24/7 Max OC Tuned lock so power-saving Quiet never downclocks!)
        string gpuProf = NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic
            ? "Tuned"
            : (Lightweight2dOrStrategyRegex.IsMatch(name) ? "Quiet" : "Tuned");
        if (hw.IsOwnerRig)
        {
            rationale.Add(gpuProf == "Quiet"
                ? "RX 6950 XT 260W Quiet Profile: game hits max refresh effortlessly while keeping fans near-silent & -87W cooler."
                : "RX 6950 XT 347W Max OC (2650 MHz @ 1165 mV): full silicon headroom for maximum 4K FPS & 1% lows.");
        }
        else
        {
            rationale.Add(gpuProf == "Quiet"
                ? $"Lightweight title ({hw.GpuTier} tier): Quiet GPU curve recommended for cool, near-silent operation."
                : $"Performance profile ({hw.GpuName} • {hw.GpuTier} tier): full boost clocks for highest 1% lows.");
        }

        // E. Audio & Headphone EQ
        string audioEq = "Surround71Atmos";
        if (name.Contains("Red Dead Redemption", StringComparison.OrdinalIgnoreCase) && !name.Contains("2"))
        {
            audioEq = "Compat16Bit48kHz";
            rationale.Add("16-Bit 48 kHz Compatibility Format: prevents RAGE engine audio crackle/cutout.");
        }
        else if (displayTarget == "DualOledExtended")
        {
            audioEq = "NucleusSplitHeadphones";
            rationale.Add("Independent Split Headphone Audio: P1 hears MMX 330 PRO, Wife hears Razer USB Headset.");
        }
        else if (coopTier == "Couple Favorite")
        {
            audioEq = "CoupleDualHeadphones";
            rationale.Add("Couple 2-Headphone Sync (~20ms): both headsets share synchronized game audio.");
        }
        else if (ShooterRegex.IsMatch(blob))
        {
            audioEq = "Surround71Footsteps";
            rationale.Add("Discrete 8ch 7.1 + GSX Spatial Room + FPS Footsteps Parametric EQ.");
        }
        else if (RacingSimRegex.IsMatch(blob))
        {
            audioEq = "Surround71Racing";
            rationale.Add("Discrete 8ch 7.1 + Sim-Racing Engine/Tire Transient EQ.");
        }
        else
        {
            rationale.Add("Discrete 8ch 7.1 -> HeSuVi Dolby Atmos Room + Cinematic Sub-Bass Shelf.");
        }

        return new OptimalGameRecipe
        {
            GameId = gameId,
            DisplayTarget = displayTarget,
            FpsCap = fpsCap,
            HdrPipeline = hdrPipe,
            UpscalerAndApi = upscaler,
            GpuProfile = gpuProf,
            AudioAndEq = audioEq,
            IsUserOverridden = false,
            HasAntiCheatGuard = antiCheat,
            Rationale = rationale
        };
    }

    public async Task<object> SaveOrExecuteOptimalGameAsync(OptimalGameRecipe recipe, bool executeAndLaunch, bool resetToAuto = false, bool saveOverride = false)
    {
        var store = GetOverrides();
        if (resetToAuto)
        {
            store.Games.Remove(recipe.GameId);
            SaveOverrides();
            return new { ok = true, recipe = GetOptimalGameRecipe(recipe.GameId), message = "Reset game to automatic hardware-detected optimal settings." };
        }

        if (saveOverride || !executeAndLaunch)
        {
            recipe.IsUserOverridden = true;
            store.Games[recipe.GameId] = recipe;
            SaveOverrides();
        }

        if (!executeAndLaunch)
            return new { ok = true, recipe, message = "Saved custom per-game optimal profile!" };

        var games = _taste.GetEnrichedGames(false);
        var g = games.FirstOrDefault(x => string.Equals(x["id"]?.GetValue<string>(), recipe.GameId, StringComparison.OrdinalIgnoreCase));
        if (g == null) return new { ok = false, message = "Game not found." };

        if (!(g["isInstalled"]?.GetValue<bool>() ?? true))
        {
            var installElem = JsonSerializer.Deserialize<JsonElement>(g.ToJsonString());
            return await _gamesCoop.ExecuteGameActionAsync("installGame", installElem);
        }

        // Capture pre-session rig baseline before applying per-game Auto-Tune changes so exit-restore returns cleanly to Desktop!
        string gameLabelForUndo = g["name"]?.GetValue<string>() ?? recipe.GameId;
        try { _undoSvc?.CapturePreSwitchSnapshot($"Auto-Tune Game: {gameLabelForUndo}"); } catch { }
        CapturePreSessionBaselineIfClean("game", recipe.GameId, gameLabelForUndo, Path.GetFileNameWithoutExtension(g["exe"]?.GetValue<string>() ?? ""));

        // 1. GPU Silicon Profile (only invoke Set-GpuProfile.ps1 if changing profile so Auto-Play launches near-instantly!)
        if (!string.Equals(_hwTv.GetCurrentGpuProfile(), recipe.GpuProfile, StringComparison.OrdinalIgnoreCase))
            await _hwTv.SetGpuProfileAsync(recipe.GpuProfile, fromAutomation: false, captureUndo: false);

        // 2. Audio & EQ Pipeline + Smart 7.1 -> 5.1 -> 2.0 48kHz Format Negotiation across ALL active mirrored outputs
        string audioFmtSummary = "";
        switch (recipe.AudioAndEq)
        {
            case "Compat16Bit48kHz":
            {
                var fm = _audio.ApplyBestFormatForActiveChain("compat", 48000);
                audioFmtSummary = JsonSerializer.SerializeToNode(fm)?["summaryLabel"]?.GetValue<string>() ?? "16-bit 48kHz";
                break;
            }
            case "CoupleDualHeadphones":
                await _audio.SetAudioMatrixModeAsync("DualHeadphonesSame", captureUndo: false);
                audioFmtSummary = JsonSerializer.SerializeToNode(_audio.ApplyBestFormatForActiveChain("surround", 48000))?["summaryLabel"]?.GetValue<string>() ?? "";
                break;
            case "NucleusSplitHeadphones":
                await _audio.SetAudioMatrixModeAsync("DualHeadphonesSplit", captureUndo: false);
                audioFmtSummary = JsonSerializer.SerializeToNode(_audio.ApplyBestFormatForActiveChain("surround", 48000))?["summaryLabel"]?.GetValue<string>() ?? "";
                break;
            case "Surround71Footsteps":
                audioFmtSummary = JsonSerializer.SerializeToNode(_audio.ApplyBestFormatForActiveChain("surround", 48000))?["summaryLabel"]?.GetValue<string>() ?? "";
                _audio.ApplyHeSuViRoomAndMode("SurroundOnly", "gsx-.wav", 35);
                await _audio.ApplyHeadphoneEqPresetOrCustomAsync("natural", null, null, null, null, false);
                break;
            case "Surround71Racing":
                audioFmtSummary = JsonSerializer.SerializeToNode(_audio.ApplyBestFormatForActiveChain("surround", 48000))?["summaryLabel"]?.GetValue<string>() ?? "";
                await _audio.ApplyHeadphoneEqPresetOrCustomAsync("racing", null, null, null, null, false);
                break;
            default:
                audioFmtSummary = JsonSerializer.SerializeToNode(_audio.ApplyBestFormatForActiveChain("surround", 48000))?["summaryLabel"]?.GetValue<string>() ?? "";
                _audio.ApplyHeSuViRoomAndMode("SurroundOnly", "atmos.wav", 45);
                await _audio.ApplyHeadphoneEqPresetOrCustomAsync("cinematic", null, null, null, null, false);
                break;
        }

        // 3. Apply custom per-game RTSS FPS Cap if specified in recipe, then Display & Refresh Mode + Launch
        if (recipe.FpsCap >= 30 && recipe.FpsCap <= 999)
        {
            int parsedCap = recipe.FpsCap;
            string exeLeaf = Path.GetFileName(g["exe"]?.GetValue<string>() ?? "");
            if (!string.IsNullOrEmpty(exeLeaf))
            {
                try { await _gamesCoop.UpdateGameRtssCapAsync(g["name"]?.GetValue<string>() ?? recipe.GameId, exeLeaf, parsedCap, Math.Min(460, parsedCap * 2), Math.Min(116, parsedCap)); }
                catch { }
            }
        }

        var gElem = JsonSerializer.Deserialize<JsonElement>(g.ToJsonString());
        if (recipe.DisplayTarget == "CouchTv4K120Hgig")
        {
            if (_hdrGuard != null)
                await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("TV", false, _runner, _audio, _hdrGuard);
            else
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-CouchTvMode.ps1"), new[] { "-Mode", "TV" }, 35000, true);
            await _hwTv.SendLgTvCommandAsync("pictureMode", "hdrGame");
            await _hwTv.SendLgTvCommandAsync("hdrDynamicTonemapping", "HGIG");
        }
        else if (recipe.DisplayTarget == "Desk4K240")
        {
            // Only switch back to Desk if currently on TV (NEVER disable 2nd monitor on dual-monitor desktop setups!)
            var curDisp = NativeDisplaySwitchHelper.GetActiveDisplayInfo();
            if (curDisp.Mode == "TV")
            {
                if (_hdrGuard != null)
                    await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("Desk", PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch, _runner, _audio, _hdrGuard);
                else
                    await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-MonitorMode.ps1"), new[] { "-Mode", "4K", "-Quiet" }, 15000, true);
            }
        }
        else if (recipe.DisplayTarget == "Desk1080p480")
        {
            if (_hdrGuard != null)
                await NativeDisplaySwitchHelper.ToggleMonitorDualModeAsync("480", _runner, _hdrGuard);
            else
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-MonitorMode.ps1"), new[] { "-Mode", "480", "-Quiet" }, 15000, true);
        }
        else if (recipe.DisplayTarget == "Desk480CrtShaderBeam")
        {
            return await _gamesCoop.ExecuteGameActionAsync("launchCrt480", gElem);
        }
        else if (recipe.DisplayTarget == "SingleMonitorNucleusSplit" || recipe.DisplayTarget == "SingleMonitorNucleusSplit32")
        {
            string audMode = recipe.AudioAndEq == "CoupleDualHeadphones" ? "DualHeadphonesSame" : "DualHeadphonesSplit";
            return await _gamesCoop.RunCustomCoopSessionAsync("Desk32", audMode, "launchNucleus", recipe.GameId);
        }
        else if (recipe.DisplayTarget == "SingleMonitorNucleusSplit48")
        {
            string audMode = recipe.AudioAndEq == "CoupleDualHeadphones" ? "DualHeadphonesSame" : "DualHeadphonesSplit";
            return await _gamesCoop.RunCustomCoopSessionAsync("Tv48", audMode, "launchNucleus", recipe.GameId);
        }
        else if (recipe.DisplayTarget == "DualOledExtended")
        {
            string audMode = recipe.AudioAndEq == "CoupleDualHeadphones" ? "DualHeadphonesSame" : "DualHeadphonesSplit";
            return await _gamesCoop.RunCustomCoopSessionAsync("BothExtend", audMode, "launchNucleus", recipe.GameId);
        }

        var launchRes = await _gamesCoop.ExecuteGameActionAsync("launch", gElem);
        var launchNode = JsonSerializer.SerializeToNode(launchRes);
        bool launchOk = launchNode?["ok"]?.GetValue<bool>() ?? true;
        string launchMsg = launchNode?["message"]?.GetValue<string>() ?? "";
        string gameDisplayName = g["name"]?.GetValue<string>() ?? recipe.GameId;
        LiveEventBus.Emit(
            category: launchOk ? "scene_autotune" : "error_warning",
            title: launchOk ? $"Auto-Tuned: {gameDisplayName}" : $"Auto-Tune Launch Issue: {gameDisplayName}",
            summary: launchOk
                ? $"{recipe.GpuProfile} GPU • {recipe.DisplayTarget} • {recipe.AudioAndEq}"
                : $"Auto-Tune applied, but launch failed: {launchMsg}",
            severity: launchOk ? "success" : "warn",
            details: new[]
            {
                $"GPU Profile: {recipe.GpuProfile}",
                $"Display: {recipe.DisplayTarget}",
                $"Audio & EQ: {recipe.AudioAndEq}{(string.IsNullOrEmpty(audioFmtSummary) ? "" : " (" + audioFmtSummary + ")")}",
                $"HDR Pipeline: {recipe.HdrPipeline} • FPS Cap: {(recipe.FpsCap > 0 ? recipe.FpsCap + " FPS" : "Uncapped")}"
            },
            refreshTargets: new[] { "dashboard", "audio", "perf" },
            undo: new LiveEventUndoAction { Kind = "undo_last_switch", Label = "Undo Auto-Tune" },
            source: "Auto-Tune",
            soundSlot: launchOk ? "scene_switch" : "");
        return new
        {
            ok = launchOk,
            recipe,
            launch = launchRes,
            message = launchOk
                ? $"Auto-Tuned ({recipe.GpuProfile} • {recipe.DisplayTarget} • {recipe.AudioAndEq}{(string.IsNullOrEmpty(audioFmtSummary) ? "" : " • " + audioFmtSummary)}) & {launchMsg}"
                : $"Auto-Tune applied, but launch failed: {launchMsg}"
        };
    }

    // ================= 2. PER-FILM AUTOMATIC OPTIMAL RECIPE + FULL OVERRIDE =================
    public OptimalFilmRecipe GetOptimalFilmRecipe(string filmId)
    {
        var store = GetOverrides();
        if (store.Films.TryGetValue(filmId, out var saved))
        {
            saved.IsUserOverridden = true;
            return saved;
        }

        var rawFilms = _cinema.GetFilms(false, false, true);
        var f = rawFilms.FirstOrDefault(x => x.Id.Equals(filmId, StringComparison.OrdinalIgnoreCase));
        if (f == null) return new OptimalFilmRecipe { FilmId = filmId };

        int.TryParse(f.Year, out int yr);
        bool pre2000 = yr > 1920 && yr < 2000;
        bool use35mm = f.IsArchivalMaster || f.Is4K || f.IsHdrOrDoVi || pre2000;

        var rationale = new List<string>();
        string shader = use35mm ? "Reference35mm" : "Restoration4K";
        rationale.Add(use35mm
            ? "Reference 35mm Shader Chain: preserves authentic celluloid grain & director modulation on Criterion/4K/Pre-2000 film stock."
            : "4K Restoration Shader Chain: engages AMD SuperResolution + debanding to clean macroblocking on compressed digital encode.");

        string subStyle = "Silver150Nit";
        rationale.Add(pre2000
            ? "Eye-Safe Neutral Silver Subtitles (#DCDCDC): avoids yellow color cast while protecting dark-adapted OLED eyes."
            : "Eye-Safe Neutral Silver Subtitles (#DCDCDC): protects dark-adapted eyes during 1,300-nit HDR scenes.");

        int calibratedNits = GetLiveCalibratedNits();
        rationale.Add($"16-Bit Float (FP16) Linear Light + Dolby Vision RPU / HDR10 Passthrough ({calibratedNits} nits calibrated) + Smart 7.1→5.1→2.0 24-bit 48kHz Audio.");

        return new OptimalFilmRecipe
        {
            FilmId = filmId,
            ShaderProfile = shader,
            DisplayTarget = "CurrentActive",
            PeakNits = calibratedNits,
            AudioMode = "KeepCurrent",
            SubtitleStyle = subStyle,
            IsUserOverridden = false,
            Rationale = rationale
        };
    }

    private int GetLiveCalibratedNits()
    {
        try
        {
            var hdrSvc = _hdrGuard ?? new HdrGuardAndModUpdaterService(_runner);
            var nCfg = hdrSvc.LoadNitsConfig();
            string mode = NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode ?? "";
            if (mode.Contains("TV", StringComparison.OrdinalIgnoreCase))
                return Math.Clamp(nCfg.Tv48PeakNits, 400, 1500);
            if (mode.Contains("480", StringComparison.OrdinalIgnoreCase))
                return Math.Clamp(nCfg.Desk480PeakNits, 400, 2000);
            if (nCfg.Desk32PeakNits >= 400)
                return Math.Clamp(nCfg.Desk32PeakNits, 400, 2000);
        }
        catch { }
        int profDesk = PcProfileManager.Current.PeakNitsDesk4k;
        if (profDesk >= 400) return Math.Clamp(profDesk, 400, 2000);
        return _hwTv.GetHardwareTierProfile().IsOwnerRig ? 1300 : 1000;
    }

    public async Task<object> SaveOrExecuteOptimalFilmAsync(OptimalFilmRecipe recipe, bool executeAndPlay, bool resetToAuto = false, bool saveOverride = false, string? secondarySubLang = null)
    {
        var store = GetOverrides();
        if (resetToAuto)
        {
            store.Films.Remove(recipe.FilmId);
            SaveOverrides();
            return new { ok = true, recipe = GetOptimalFilmRecipe(recipe.FilmId), message = "Reset film to automatic source-matched cinema profile." };
        }

        if (saveOverride || !executeAndPlay)
        {
            recipe.IsUserOverridden = true;
            store.Films[recipe.FilmId] = recipe;
            SaveOverrides();
        }

        if (!executeAndPlay)
            return new { ok = true, recipe, message = "Saved custom per-film cinema profile!" };

        var f = _cinema.GetFilms(false, false, true).FirstOrDefault(x => x.Id.Equals(recipe.FilmId, StringComparison.OrdinalIgnoreCase));
        if (f == null) return new { ok = false, message = "Film not found." };

        bool changesDisplay = recipe.DisplayTarget is "CouchTv800NitFilmmaker" or "Desk1300NitFp16";
        bool changesAudio = !string.IsNullOrWhiteSpace(recipe.AudioMode)
                            && !recipe.AudioMode.Equals("KeepCurrent", StringComparison.OrdinalIgnoreCase);

        if (changesDisplay || changesAudio)
        {
            try { _undoSvc?.CapturePreSwitchSnapshot($"Auto-Tune Film: {f.Title}"); } catch { }
            CapturePreSessionBaselineIfClean("film", recipe.FilmId, f.Title, "mpv");
        }

        string subHex = recipe.SubtitleStyle == "WarmCream120Nit" ? "#fff1cc" : "#dcdcdc";
        int subOsdBri = recipe.SubtitleStyle == "WarmCream120Nit" ? 2 : 1;
        int nits = recipe.DisplayTarget == "CouchTv800NitFilmmaker" ? 800 : recipe.PeakNits;

        var settingsJson = JsonSerializer.SerializeToElement(new
        {
            visualProfile = recipe.ShaderProfile,
            textureFormat = 16,
            hdrDisplayNits = nits,
            hdrOsdBrightness = subOsdBri,
            hdrPreferDoVi = true,
            colorHex = subHex
        });
        await _cinema.SaveCinemaEngineSettingsAsync(settingsJson, persistDisplayPeakNits: false);

        // Respect user's explicit AudioMode on TV instead of unconditionally invoking legacy CoupleCouchTv PS1 mirror (prevents double-audio echo!)
        if (recipe.DisplayTarget == "CouchTv800NitFilmmaker")
        {
            if (_hdrGuard != null)
                await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("TV", false, _runner, _audio, _hdrGuard);
            await _hwTv.SendLgTvCommandAsync("pictureMode", "hdrFilmMaker");
        }
        else if (recipe.DisplayTarget == "Desk1300NitFp16")
        {
            if (NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode == "TV" && _hdrGuard != null)
                await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("Desk", PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch, _runner, _audio, _hdrGuard);
        }

        if (recipe.AudioMode == "CoupleDualHeadphones")
            await _audio.SetAudioMatrixModeAsync("DualHeadphonesSame", captureUndo: false);
        else if (recipe.AudioMode == "TvPlusSpeakersRoom")
            await _audio.SetAudioMatrixModeAsync("TvPlusSpeakers", captureUndo: false);
        else if (recipe.AudioMode == "SoloSpeakers")
            await _audio.SetAudioMatrixModeAsync("SoloSpeakers", captureUndo: false);
        else if (recipe.AudioMode == "Solo71Atmos")
            await _audio.SetAudioMatrixModeAsync("SoloHeadphone1", captureUndo: false);

        if (changesAudio || changesDisplay)
        {
            // Negotiate best surround format (7.1 -> 5.1 -> 2.0 24-bit 48kHz) when switching target endpoints
            _audio.ApplyBestFormatForActiveChain("surround", 48000);
        }

        LiveEventBus.Emit(
            category: "scene_autotune",
            title: $"Cinema Auto-Tuned: {f.Title}",
            summary: $"{recipe.ShaderProfile} • {recipe.PeakNits} nits • {recipe.AudioMode}",
            severity: "success",
            details: new[]
            {
                $"Shader Chain: {recipe.ShaderProfile}",
                $"Display Target: {recipe.DisplayTarget} ({recipe.PeakNits} nits)",
                $"Audio Mode: {recipe.AudioMode}",
                $"Subtitles: {recipe.SubtitleStyle}"
            },
            refreshTargets: new[] { "dashboard", "audio" },
            undo: (changesAudio || changesDisplay) ? new LiveEventUndoAction { Kind = "undo_last_switch", Label = "Undo Auto-Tune" } : null,
            source: "SmartCinema Auto-Tune",
            soundSlot: "scene_switch");

        // Pass "SmartCinema" directly since display & native C# audio routing are already applied above!
        return await _cinema.PlayFilmAsync(
            f.FilePath,
            recipe.ShaderProfile,
            "SmartCinema",
            secondarySubOverride: string.IsNullOrWhiteSpace(secondarySubLang) ? null : secondarySubLang);
    }

    // ================= 2b. PER-TV SERIES AUTOMATIC OPTIMAL RECIPE + FULL OVERRIDE =================
    public OptimalTvRecipe GetOptimalTvRecipe(string seriesId, string? title = null, string? year = null, string? genres = null)
    {
        var store = GetOverrides();
        if (store.TvSeries.TryGetValue(seriesId, out var saved))
        {
            saved.IsUserOverridden = true;
            return saved;
        }

        int.TryParse(year ?? "", out int yr);
        bool pre2000 = yr > 1920 && yr < 2000;
        bool prestige = Regex.IsMatch($"{title} {genres}", @"(?i)(sci-fi|drama|thriller|crime|history|war|fantasy|prestige|cinema)");
        string shader = pre2000 || prestige ? "Reference35mm" : "Restoration4K";
        string subStyle = "Silver150Nit";
        int nits = GetLiveCalibratedNits();

        return new OptimalTvRecipe
        {
            SeriesId = seriesId,
            Title = title ?? seriesId,
            Year = year ?? "",
            Genres = genres ?? "",
            ShaderProfile = shader,
            DisplayTarget = "CurrentActive",
            PeakNits = nits,
            AudioMode = "KeepCurrent",
            SubtitleStyle = subStyle,
            IsUserOverridden = false,
            Rationale = new List<string>
            {
                shader == "Reference35mm"
                    ? "Reference 35mm Shader Chain: preserves film grain & natural contrast for prestige/classic series."
                    : "4K Restoration Shader Chain: applies SuperResolution & debanding for crisp streaming/compressed TV encodes.",
                $"Live Calibrated HDR Target ({nits} nits) + Eye-Safe {(subStyle == "WarmCream120Nit" ? "Warm Cream 120-Nit" : "Silver 150-Nit")} Subtitles.",
                "Smart 7.1→5.1→2.0 24-bit 48kHz negotiation across active output device(s) for zero-jitter playback."
            }
        };
    }

    public async Task<object> SaveOrExecuteOptimalTvAsync(OptimalTvRecipe recipe, bool executeAndPlay, bool resetToAuto = false, bool saveOverride = false)
    {
        var store = GetOverrides();
        if (resetToAuto)
        {
            store.TvSeries.Remove(recipe.SeriesId);
            SaveOverrides();
            return new { ok = true, recipe = GetOptimalTvRecipe(recipe.SeriesId, recipe.Title, recipe.Year, recipe.Genres), message = "Reset series to automatic optimal settings." };
        }
        if (saveOverride || !executeAndPlay)
        {
            recipe.IsUserOverridden = true;
            store.TvSeries[recipe.SeriesId] = recipe;
            SaveOverrides();
        }
        if (!executeAndPlay)
            return new { ok = true, recipe, message = "Saved custom per-series TV profile!" };

        string tvTitleLabel = string.IsNullOrWhiteSpace(recipe.Title) ? recipe.SeriesId : recipe.Title;
        bool tvChangesDisplay = recipe.DisplayTarget is "CouchTv800NitFilmmaker" or "Desk1300NitFp16";
        bool tvChangesAudio = !string.IsNullOrWhiteSpace(recipe.AudioMode)
                              && !recipe.AudioMode.Equals("KeepCurrent", StringComparison.OrdinalIgnoreCase);
        if (tvChangesDisplay || tvChangesAudio)
        {
            try { _undoSvc?.CapturePreSwitchSnapshot($"Auto-Tune TV: {tvTitleLabel}"); } catch { }
            CapturePreSessionBaselineIfClean("tv", recipe.SeriesId, tvTitleLabel, "mpv");
        }

        string subHex = recipe.SubtitleStyle == "WarmCream120Nit" ? "#fff1cc" : "#dcdcdc";
        int subOsdBri = recipe.SubtitleStyle == "WarmCream120Nit" ? 2 : 1;
        int nits = recipe.DisplayTarget == "CouchTv800NitFilmmaker" ? 800 : recipe.PeakNits;

        var settingsJson = JsonSerializer.SerializeToElement(new
        {
            visualProfile = recipe.ShaderProfile,
            textureFormat = 16,
            hdrDisplayNits = nits,
            hdrOsdBrightness = subOsdBri,
            hdrPreferDoVi = true,
            colorHex = subHex
        });
        await _cinema.SaveCinemaEngineSettingsAsync(settingsJson, persistDisplayPeakNits: false);

        if (recipe.AudioMode == "CoupleDualHeadphones")
            await _audio.SetAudioMatrixModeAsync("DualHeadphonesSame", captureUndo: false);
        else if (recipe.AudioMode == "TvPlusSpeakersRoom")
            await _audio.SetAudioMatrixModeAsync("TvPlusSpeakers", captureUndo: false);
        else if (recipe.AudioMode == "SoloSpeakers")
            await _audio.SetAudioMatrixModeAsync("SoloSpeakers", captureUndo: false);
        else if (recipe.AudioMode == "Solo71Atmos")
            await _audio.SetAudioMatrixModeAsync("SoloHeadphone1", captureUndo: false);

        if (tvChangesAudio || tvChangesDisplay)
            _audio.ApplyBestFormatForActiveChain("surround", 48000);

        if (recipe.DisplayTarget == "CouchTv800NitFilmmaker")
        {
            if (_hdrGuard != null)
                await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("TV", false, _runner, _audio, _hdrGuard);
            else
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-CouchTvMode.ps1"), new[] { "-Mode", "TV" }, 35000, true);
            await _hwTv.SendLgTvCommandAsync("pictureMode", "hdrFilmMaker");
        }
        else if (recipe.DisplayTarget == "Desk1300NitFp16")
        {
            if (NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode == "TV" && _hdrGuard != null)
                await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("Desk", PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch, _runner, _audio, _hdrGuard);
        }

        if (!string.IsNullOrWhiteSpace(recipe.EpisodeCode) && !string.IsNullOrWhiteSpace(recipe.FilePath))
            return await _tvSeries.PlayEpisodeAsync(recipe.SeriesId, recipe.EpisodeCode, recipe.FilePath);
        return await _tvSeries.PlayNextEpisodeAsync(recipe.SeriesId);
    }

    // ================= 3. PER-MUSIC ALBUM / PLAYLIST AUTOMATIC OPTIMAL RECIPE =================
    public OptimalMusicRecipe GetOptimalMusicRecipe(string itemId, string title, string genreHint, bool isLossless)
    {
        var store = GetOverrides();
        if (store.Music.TryGetValue(itemId, out var saved))
        {
            saved.IsUserOverridden = true;
            return saved;
        }

        string blob = $"{title} {genreHint}".ToLowerInvariant();
        bool heavyBass = Regex.IsMatch(blob, @"(doom|wukong|atomic\s*heart|cyberpunk|metal|rammstein|sabaton|hi-fi\s*rush|turbo\s*overkill|sektori|electronic|synth)");
        string eq = heavyBass ? "cinematic" : "neutral";

        bool isOwner = _hwTv.GetHardwareTierProfile().IsOwnerRig;
        var rationale = new List<string>
        {
            "2.0 24-Bit 48kHz Stereo + HeSuVi 'SurroundOnly' Guard across source & every mirrored target: bit-pure imaging with zero artificial upmix.",
            eq == "neutral"
                ? "Neutral Reference EQ: linearizes open-back headphone timbre for Classical, Choral, Jazz, Folk & orchestral vocals."
                : "Cinematic Sub-Bass Shelf (+7.5 dB <95 Hz): adds visceral dynamic slam for rock/metal/industrial/action soundtracks.",
            isOwner
                ? "Quiet Zero-RPM Acoustic Mode (260W): stops GPU fans below 50°C for a dead-silent listening room."
                : "Quiet GPU Acoustic Mode (when supported): minimizes fan noise for critical listening."
        };

        return new OptimalMusicRecipe
        {
            ItemId = itemId,
            WasapiMode = "SharedEqCouple",
            EqPreset = eq,
            OutputRouting = "KeepCurrent",
            GpuAcousticMode = "KeepCurrent",
            IsUserOverridden = false,
            Rationale = rationale
        };
    }

    public async Task<object> ApplyOptimalMusicRecipeAsync(OptimalMusicRecipe recipe, bool saveOverride = false, bool resetToAuto = false)
    {
        if (resetToAuto)
        {
            GetOverrides().Music.Remove(recipe.ItemId);
            SaveOverrides();
            var fresh = GetOptimalMusicRecipe(recipe.ItemId, recipe.ItemId, "", true);
            return new { ok = true, recipe = fresh, reset = true, message = "Reset music item back to Auto-Detected optimal audiophile chain!" };
        }
        if (saveOverride)
        {
            recipe.IsUserOverridden = true;
            GetOverrides().Music[recipe.ItemId] = recipe;
            SaveOverrides();
        }

        // Respect active gameplay: NEVER drop GPU to Quiet or force 2.0 Stereo while a 3D game is running!
        if (_gameOverlay?.IsGameCurrentlyActive() == true)
        {
            return new { ok = true, skippedForGame = true, recipe, message = "Skipped Music Auto-Tune chain while a 3D game is running (keeping game GPU & surround audio intact)." };
        }

        try { _undoSvc?.CapturePreSwitchSnapshot($"Auto-Tune Music: {recipe.ItemId}"); } catch { }

        if (!NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic && recipe.GpuAcousticMode == "Quiet" && _hwTv.GetHardwareTierProfile().GpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(_hwTv.GetCurrentGpuProfile(), "Quiet", StringComparison.OrdinalIgnoreCase))
            await _hwTv.SetGpuProfileAsync("Quiet", fromAutomation: true, captureUndo: false);

        _audio.ApplyHeSuViRoomAndMode("SurroundOnly", "atmos.wav", 45);
        await _audio.ApplyHeadphoneEqPresetOrCustomAsync(recipe.EqPreset, null, null, null, null, false);

        if (recipe.OutputRouting == "DualHeadphonesSame")
            await _audio.SetAudioMatrixModeAsync("DualHeadphonesSame", captureUndo: false);
        else if (recipe.OutputRouting == "SoloHeadphone1")
            await _audio.SetAudioMatrixModeAsync("SoloHeadphone1", captureUndo: false);
        else if (recipe.OutputRouting == "AllTogether")
            await _audio.SetAudioMatrixModeAsync("AllTogether", captureUndo: false);
        else if (recipe.OutputRouting == "TvDarkRoom0Nit")
            await _music.ExecuteQobuzOrMusicActionAsync("tvDarkRoomAudiophile", default);

        // Enforce 2.0 24-bit 48kHz across active source AND every mirrored target device
        var fmtRes = _audio.ApplyBestFormatForActiveChain("stereo", 48000);
        string fmtLabel = JsonSerializer.SerializeToNode(fmtRes)?["summaryLabel"]?.GetValue<string>() ?? "2.0 24-bit 48kHz";

        return new { ok = true, recipe, audioFormat = fmtRes, message = $"Applied Optimal Audiophile Chain ({fmtLabel} • {recipe.EqPreset} EQ • Quiet Room)!" };
    }

    // ================= 3b. RECOMMENDED SETUP & STAR-RATED EXPERIENCE MATRIX =================
    public object GetExperienceMatrix(string domain = "game", string? id = null, string? title = null)
    {
        string dom = (domain ?? "game").Trim().ToLowerInvariant();
        var prof = PcProfileManager.Current;
        var hwTier = _hwTv.GetHardwareTierProfile();
        var outDevs = _audio.GetActiveRenderDeviceSummaries();
        bool hasTvAudio = outDevs.Any(d => d.IsTv);
        int physOutCount = outDevs.Count;

        // Inspect live connected input / gaming equipment via fast non-blocking cache (0 ms PnP stall!)
        var (ctrlCount, mouseCount, kbdCount, wheelOrSimCount, detectedControllers, detectedWheels) = _devices.GetFastConnectedInputSummary();

        string tBlob = (title ?? "").ToLowerInvariant();
        bool isShooter = dom == "game" && ShooterRegex.IsMatch(tBlob);
        bool isRacing = dom == "game" && RacingSimRegex.IsMatch(tBlob);
        bool isCoop = dom == "game" && Regex.IsMatch(tBlob, @"(?i)(it\s*takes\s*two|split\s*fiction|overcooked|unravel|ibb|tango|portal\s*2|lovers|moving\s*out|escape|a\s*way\s*out)");

        // 1. Display Combinations (1-5 stars)
        var displays = new List<object>();
        if (dom == "music")
        {
            displays.Add(new { id = "CurrentActive", label = "Current Display / Dark Mode", stars = 5, recommended = true, why = "0% GPU contention; ideal for critical stereo listening." });
            displays.Add(new { id = "TvDarkRoom0Nit", label = $"{prof.TvDisplayLabel} (0-Nit Screen-Off)", stars = hasTvAudio ? 5 : 3, recommended = false, why = "OLED panel turned completely off while audio keeps playing cleanly." });
        }
        else if (dom is "film" or "tv")
        {
            displays.Add(new { id = "CouchTv800NitFilmmaker", label = $"{prof.TvDisplayLabel} (Filmmaker / Cinema)", stars = hasTvAudio || hwTier.IsOwnerRig ? 5 : 4, recommended = hasTvAudio, why = "True 10-foot cinema scale, Filmmaker tone curve & HDR10/DoVi." });
            displays.Add(new { id = "Desk1300NitFp16", label = $"{prof.DeskDisplayLabel} (FP16 HDR)", stars = 5, recommended = !hasTvAudio, why = "Highest specular peak nits & crisp desktop close-range reference." });
            displays.Add(new { id = "CurrentActive", label = "Keep Active Display", stars = 4, recommended = false, why = "Instant zero-handshake launch on whichever screen is active now." });
        }
        else
        {
            displays.Add(new { id = "Desk4K240", label = $"{prof.DeskDisplayLabel} (Native HDR)", stars = isShooter || isRacing ? 4 : 5, recommended = !isShooter && !isCoop, why = "Maximum sharpness, VRR cap & full peak HDR luminance." });
            displays.Add(new { id = "Desk1080p480", label = hwTier.IsOwnerRig ? "32\" 1080p @ 480Hz Esports" : "High-Refresh Esports Mode", stars = isShooter ? 5 : 3, recommended = isShooter, why = "2.08 ms motion persistence for fast shooters & tracking." });
            displays.Add(new { id = "Desk480CrtShaderBeam", label = "CRT ShaderBeam (60 FPS)", stars = Lightweight2dOrStrategyRegex.IsMatch(tBlob) ? 5 : 2, recommended = false, why = "True rolling-phosphor clarity for locked 60 FPS pixel/arcade classics." });
            displays.Add(new { id = "CouchTv4K120Hgig", label = $"{prof.TvDisplayLabel} (4K 120Hz HGiG)", stars = isCoop ? 5 : 4, recommended = isCoop && !isShooter, why = "10-foot couch immersion with HGiG game tone mapping." });
            displays.Add(new { id = "DualOledExtended", label = "Both Displays Extended (Co-Op Split)", stars = isCoop ? 5 : 2, recommended = false, why = "Dedicated full screen per player via Nucleus Co-Op." });
        }

        // 2. Audio Devices & Multi-Device Combos (with real live format/channel negotiation!)
        string chMode = dom == "music" ? "2.0 24-bit 48kHz" : "7.1→5.1→2.0 24-bit 48kHz";
        var audioCombos = new List<object>
        {
            new
            {
                id = "SoloHeadphone1",
                label = "Solo Primary Headset",
                format = dom == "music" ? "2.0 24-bit 48kHz (Bit-Pure)" : "7.1→5.1→2.0 24-bit 48kHz + HeSuVi",
                connected = physOutCount >= 1,
                stars = isCoop ? 3 : 5,
                recommended = !isCoop,
                why = dom == "music" ? "Zero artificial upmix, clean Shared 24-bit stereo." : "Lowest latency, spatial imaging & zero loopback overhead."
            },
            new
            {
                id = "DualHeadphonesSame",
                label = "Dual Headsets (Synced Same Audio)",
                format = $"{chMode} (Shared Loopback)",
                connected = physOutCount >= 2,
                stars = (isCoop || dom is "film" or "tv" or "music") ? 5 : 4,
                recommended = isCoop || dom is "film" or "tv",
                why = "Both listeners hear identical synced audio (~20ms) with individual gain/delay."
            },
            new
            {
                id = "DualHeadphonesSplit",
                label = "Dual Headsets (Split P1 / P2 Co-Op)",
                format = "Per-Process Independent Outputs",
                connected = physOutCount >= 2,
                stars = isCoop ? 5 : 2,
                recommended = false,
                why = "Ideal for Nucleus Co-Op: Player 1 & Player 2 hear separate game instances."
            },
            new
            {
                id = "SoloSpeakers",
                label = "Desk / Room Speakers",
                format = $"{chMode}",
                connected = physOutCount >= 2,
                stars = dom is "film" or "tv" or "music" ? 4 : 3,
                recommended = false,
                why = "Open-room soundstage with zero headset fatigue."
            },
            new
            {
                id = "TvPlusSpeakers",
                label = "TV + Desk Speakers Mirror",
                format = $"{chMode} (48kHz Matched Loopback)",
                connected = hasTvAudio && physOutCount >= 2,
                stars = dom is "film" or "tv" ? 5 : 4,
                recommended = false,
                why = "Combines TV front fill with room speakers; both locked to 48kHz to reduce jitter."
            },
            new
            {
                id = "AllTogether",
                label = $"All Connected Outputs ({physOutCount} active)",
                format = $"{chMode} (48kHz Synced Mirror)",
                connected = physOutCount >= 2,
                stars = dom == "music" ? 4 : 3,
                recommended = false,
                why = "Party/whole-room playback; mirrors master volume wheel across every output."
            }
        };

        // 3. Equipment & Input Devices Matrix (live-detected!)
        var equipment = new List<object>
        {
            new
            {
                id = "mouse_kbd",
                label = "Mouse & Keyboard (Esports 1:1)",
                connected = mouseCount + kbdCount > 0 || true,
                stars = isShooter || Lightweight2dOrStrategyRegex.IsMatch(tBlob) ? 5 : (isRacing || isCoop ? 2 : 4),
                recommended = isShooter || Lightweight2dOrStrategyRegex.IsMatch(tBlob),
                why = "Raw 1:1 pointer (accel off), Win-Key guard & low debounce for shooters/strategy.",
                tab = "tab-devices"
            },
            new
            {
                id = "controller_solo",
                label = ctrlCount > 0 ? $"Controller ({string.Join(", ", detectedControllers.Take(2))})" : "Controller (None Connected)",
                connected = ctrlCount >= 1,
                stars = ctrlCount >= 1 ? (dom is "film" or "tv" or "music" ? 4 : (isShooter ? 3 : 5)) : 2,
                recommended = ctrlCount >= 1 && !isShooter && !isRacing && !Lightweight2dOrStrategyRegex.IsMatch(tBlob),
                why = "Analog comfort + Couch Mouse (Back+L3) + Hold Guide 2s TV toggle + 90s replay chord.",
                tab = "tab-coop"
            },
            new
            {
                id = "controller_dual",
                label = $"Dual-Controller Co-Op ({ctrlCount} connected)",
                connected = ctrlCount >= 2,
                stars = isCoop ? 5 : 2,
                recommended = isCoop && ctrlCount >= 2,
                why = "Automatic P1/P2 mapping, battery alerts & split-screen audio pairing.",
                tab = "tab-coop"
            },
            new
            {
                id = "sim_wheel",
                label = wheelOrSimCount > 0 ? $"Wheel / Sim Gear ({string.Join(", ", detectedWheels.Take(2))})" : "Wheel / HOTAS / Sim Rig (Not Connected)",
                connected = wheelOrSimCount > 0,
                stars = isRacing ? (wheelOrSimCount > 0 ? 5 : 3) : 1,
                recommended = isRacing && wheelOrSimCount > 0,
                why = "Direct FFB wheel/pedal input paired with 7.1 Racing transient EQ & VRR lock.",
                tab = "tab-devices"
            }
        };

        return new
        {
            ok = true,
            domain = dom,
            title = title ?? "",
            devicesSummary = new
            {
                activeOutputs = outDevs.Select(d => new { d.Id, d.Name, channels = d.Channels, sampleRate = d.SampleRate, isDefault = d.IsDefault, isTv = d.IsTv }).ToList(),
                controllersConnected = ctrlCount,
                wheelsConnected = wheelOrSimCount
            },
            displays,
            audioCombos,
            equipment
        };
    }

    // ================= 4. COMPLETE NOTIFICATION & POPUP SILENCER (IN-APP + WINDOWS 11 + OVERLAYS) =================
    public NotificationPolicyConfig LoadNotifPolicy()
    {
        if (_notifPolicy != null) return _notifPolicy;
        if (File.Exists(_notifPolicyPath))
        {
            try
            {
                _notifPolicy = JsonSerializer.Deserialize<NotificationPolicyConfig>(File.ReadAllText(_notifPolicyPath));
                if (_notifPolicy != null)
                {
                    _notifPolicy.Categories ??= new PopupCategoryToggles();
                    if (_notifPolicy.PopupsSchemaVersion < 2)
                    {
                        _notifPolicy.PopupsSchemaVersion = 2;
                        if (!_notifPolicy.GlobalSilenceActive)
                        {
                            _notifPolicy.PopupsMasterEnabled = true;
                            _notifPolicy.UiMode = "rich_popup";
                        }
                        SaveNotifPolicy(_notifPolicy);
                    }
                    _notifPolicy.PopupDurationSec = Math.Clamp(_notifPolicy.PopupDurationSec <= 0 ? 6 : _notifPolicy.PopupDurationSec, 3, 15);
                    if (string.IsNullOrWhiteSpace(_notifPolicy.PopupPosition)) _notifPolicy.PopupPosition = "bottom-right";
                    IsGlobalSilenceActiveStatic = _notifPolicy.GlobalSilenceActive;
                    return _notifPolicy;
                }
            }
            catch { }
        }
        _notifPolicy = new NotificationPolicyConfig { PopupsSchemaVersion = 2, UiMode = "rich_popup", PopupsMasterEnabled = true, SuppressScriptPopups = true };
        SaveNotifPolicy(_notifPolicy);
        try { File.WriteAllText(Path.Combine(ProcessRunner.GameToolsDir, "quiet-popups.flag"), "quiet"); } catch { }
        return _notifPolicy;
    }

    public bool IsPopupCategoryEnabled(string? category)
    {
        var pol = LoadNotifPolicy();
        if (pol.GlobalSilenceActive || IsGlobalSilenceActiveStatic || !pol.PopupsMasterEnabled) return false;
        if (pol.UiMode.Equals("silent_inline", StringComparison.OrdinalIgnoreCase)) return false;
        string c = LiveEventBus.NormalizeCategory(category);
        if (pol.UiMode.Equals("errors_only", StringComparison.OrdinalIgnoreCase)) return c == "error_warning";
        var cats = pol.Categories ?? new PopupCategoryToggles();
        return c switch
        {
            "download_started" => cats.DownloadStarted,
            "download_finished" => cats.DownloadFinished,
            "action_applied" => cats.ActionApplied,
            "scene_autotune" => cats.SceneAutotune,
            "hardware_audio_display" => cats.HardwareAudioDisplay,
            "path_healed" => cats.PathHealed,
            "vram_unloaded" => cats.VramAutoUnload,
            "storage_thermal" => cats.StorageThermalHealth,
            "portable_sync" => cats.PortableAndSync,
            "error_warning" => cats.ErrorWarning,
            _ => cats.ActionApplied
        };
    }

    private void SaveNotifPolicy(NotificationPolicyConfig cfg)
    {
        _notifPolicy = cfg;
        Directory.CreateDirectory(Path.GetDirectoryName(_notifPolicyPath)!);
        File.WriteAllText(_notifPolicyPath, JsonSerializer.Serialize(cfg, UccJson.Indented), new UTF8Encoding(false));
    }

    public object GetFullNotificationsState()
    {
        var pol = LoadNotifPolicy();
        pol.Categories ??= new PopupCategoryToggles();

        int winToast = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PushNotifications", "ToastEnabled", 1) as int?) ?? 1;
        int nocToast = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings", "NOC_GLOBAL_SETTING_TOASTS_ENABLED", 1) as int?) ?? 1;
        bool windowsToastsSilenced = (winToast == 0) || (nocToast == 0);

        int gameBarStartup = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\GameBar", "ShowStartupPanel", 0) as int?) ?? 0;
        bool gameBarSilenced = gameBarStartup == 0;

        string amdOverlayStr = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\AMD\DVR", "ShowRSOverlay", "true") as string) ?? "true";
        bool amdToastsSilenced = amdOverlayStr.Equals("false", StringComparison.OrdinalIgnoreCase);

        bool quietScriptFlag = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "quiet-popups.flag"));

        return new
        {
            uiMode = pol.UiMode, // rich_popup | minimal_toast | errors_only | silent_inline
            popupsMasterEnabled = pol.PopupsMasterEnabled && !pol.GlobalSilenceActive && !IsGlobalSilenceActiveStatic,
            desktopToastWhenMinimized = pol.DesktopToastWhenMinimized,
            popupSoundEnabled = pol.PopupSoundEnabled,
            popupPosition = pol.PopupPosition,
            popupDurationSec = pol.PopupDurationSec,
            autoRefreshRelatedViews = pol.AutoRefreshRelatedViews,
            categories = new
            {
                downloadStarted = pol.Categories.DownloadStarted,
                downloadFinished = pol.Categories.DownloadFinished,
                actionApplied = pol.Categories.ActionApplied,
                sceneAutotune = pol.Categories.SceneAutotune,
                hardwareAudioDisplay = pol.Categories.HardwareAudioDisplay,
                pathHealed = pol.Categories.PathHealed,
                vramAutoUnload = pol.Categories.VramAutoUnload,
                storageThermalHealth = pol.Categories.StorageThermalHealth,
                portableAndSync = pol.Categories.PortableAndSync,
                errorWarning = pol.Categories.ErrorWarning
            },
            windowsToastsSilenced,
            gameBarSilenced,
            amdToastsSilenced,
            scriptPopupsSilenced = quietScriptFlag || pol.SuppressScriptPopups,
            globalSilenceActive = pol.GlobalSilenceActive || IsGlobalSilenceActiveStatic
        };
    }

    public static volatile bool IsGlobalSilenceActiveStatic = false;

    public object UpdateNotificationsPolicy(JsonElement body)
    {
        var pol = LoadNotifPolicy();
        pol.Categories ??= new PopupCategoryToggles();

        if (body.TryGetProperty("silenceEverythingNow", out var all) && all.GetBoolean())
        {
            pol.UiMode = "silent_inline";
            pol.PopupsMasterEnabled = false;
            pol.SuppressScriptPopups = true;
            pol.GlobalSilenceActive = true;
            SaveNotifPolicy(pol);
            IsGlobalSilenceActiveStatic = true;

            SetWindowsToastsSilenced(true);
            SetGameBarSilenced(true);
            File.WriteAllText(Path.Combine(ProcessRunner.GameToolsDir, "quiet-popups.flag"), "quiet");

            // Also silence Special K, OptiScaler, ShaderBeam & AMD startup banners!
            _gamesCoop.UpdateOverlaySetting("specialKBanner", JsonSerializer.SerializeToElement(new { silence = true }));
            _gamesCoop.UpdateOverlaySetting("optiScalerWatermarks", JsonSerializer.SerializeToElement(new { enable = false }));
            _gamesCoop.UpdateOverlaySetting("shaderBeamBanner", JsonSerializer.SerializeToElement(new { enable = false }));
            _gamesCoop.UpdateOverlaySetting("amdOverlay", JsonSerializer.SerializeToElement(new { enable = false }));

            _runner.Log("Quiet Guard", "Silenced all Windows Toasts, Game Bar, AMD popups, Overlay banners & In-App floating toasts");
            return new { ok = true, state = GetFullNotificationsState(), message = "Zero-Distraction Mode Active: Windows Toasts, Game Bar, AMD Toasts, Mod Banners & Floating Popups all silenced!" };
        }

        if (body.TryGetProperty("restoreAllPopups", out var restoreAll) && restoreAll.GetBoolean())
        {
            pol.UiMode = "rich_popup";
            pol.PopupsMasterEnabled = true;
            pol.DesktopToastWhenMinimized = true;
            pol.PopupSoundEnabled = true;
            pol.AutoRefreshRelatedViews = true;
            pol.Categories = new PopupCategoryToggles();
            pol.SuppressScriptPopups = false;
            pol.GlobalSilenceActive = false;
            SaveNotifPolicy(pol);
            IsGlobalSilenceActiveStatic = false;

            SetWindowsToastsSilenced(false);
            SetGameBarSilenced(false);
            string flag = Path.Combine(ProcessRunner.GameToolsDir, "quiet-popups.flag");
            if (File.Exists(flag)) try { File.Delete(flag); } catch { }

            _gamesCoop.UpdateOverlaySetting("specialKBanner", JsonSerializer.SerializeToElement(new { silence = false }));
            _gamesCoop.UpdateOverlaySetting("amdOverlay", JsonSerializer.SerializeToElement(new { enable = true }));

            _runner.Log("Quiet Guard", "Restored Live Event Popups, Windows Toasts, Game Bar, AMD Overlay & Script popups to default enabled state");
            return new { ok = true, state = GetFullNotificationsState(), message = "Restored Live Event Popups, Windows Toasts, Game Bar, AMD Overlay & Script popups!" };
        }

        bool dirty = false;
        if (body.TryGetProperty("popupsMasterEnabled", out var pm) && pm.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            bool enabled = pm.GetBoolean();
            pol.PopupsMasterEnabled = enabled;
            if (enabled)
            {
                if (pol.UiMode.Equals("silent_inline", StringComparison.OrdinalIgnoreCase)) pol.UiMode = "rich_popup";
                pol.GlobalSilenceActive = false;
                IsGlobalSilenceActiveStatic = false;
            }
            else
            {
                pol.UiMode = "silent_inline";
            }
            dirty = true;
        }
        if (body.TryGetProperty("uiMode", out var um) && um.ValueKind == JsonValueKind.String)
        {
            pol.UiMode = um.GetString() ?? "rich_popup";
            if (pol.UiMode.Equals("silent_inline", StringComparison.OrdinalIgnoreCase))
            {
                pol.PopupsMasterEnabled = false;
            }
            else
            {
                pol.PopupsMasterEnabled = true;
                pol.GlobalSilenceActive = false;
                IsGlobalSilenceActiveStatic = false;
            }
            dirty = true;
        }
        if (body.TryGetProperty("desktopToastWhenMinimized", out var dt) && dt.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            pol.DesktopToastWhenMinimized = dt.GetBoolean();
            dirty = true;
        }
        if (body.TryGetProperty("popupSoundEnabled", out var ps) && ps.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            pol.PopupSoundEnabled = ps.GetBoolean();
            dirty = true;
        }
        if (body.TryGetProperty("popupPosition", out var pp) && pp.ValueKind == JsonValueKind.String)
        {
            string pos = (pp.GetString() ?? "bottom-right").Trim().ToLowerInvariant();
            if (pos is "bottom-right" or "top-right" or "bottom-left" or "top-left") { pol.PopupPosition = pos; dirty = true; }
        }
        if (body.TryGetProperty("popupDurationSec", out var pd) && pd.TryGetInt32(out int dur))
        {
            pol.PopupDurationSec = Math.Clamp(dur, 3, 15);
            dirty = true;
        }
        if (body.TryGetProperty("autoRefreshRelatedViews", out var ar) && ar.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            pol.AutoRefreshRelatedViews = ar.GetBoolean();
            dirty = true;
        }
        if (body.TryGetProperty("categories", out var catEl) && catEl.ValueKind == JsonValueKind.Object)
        {
            bool GetCat(string k, bool cur) => catEl.TryGetProperty(k, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False ? el.GetBoolean() : cur;
            pol.Categories.DownloadStarted = GetCat("downloadStarted", pol.Categories.DownloadStarted);
            pol.Categories.DownloadFinished = GetCat("downloadFinished", pol.Categories.DownloadFinished);
            pol.Categories.ActionApplied = GetCat("actionApplied", pol.Categories.ActionApplied);
            pol.Categories.SceneAutotune = GetCat("sceneAutotune", pol.Categories.SceneAutotune);
            pol.Categories.HardwareAudioDisplay = GetCat("hardwareAudioDisplay", pol.Categories.HardwareAudioDisplay);
            pol.Categories.PathHealed = GetCat("pathHealed", pol.Categories.PathHealed);
            pol.Categories.VramAutoUnload = GetCat("vramAutoUnload", pol.Categories.VramAutoUnload);
            pol.Categories.StorageThermalHealth = GetCat("storageThermalHealth", pol.Categories.StorageThermalHealth);
            pol.Categories.PortableAndSync = GetCat("portableAndSync", pol.Categories.PortableAndSync);
            pol.Categories.ErrorWarning = GetCat("errorWarning", pol.Categories.ErrorWarning);
            dirty = true;
        }
        if (dirty) SaveNotifPolicy(pol);

        if (body.TryGetProperty("windowsToastsSilenced", out var wt))
            SetWindowsToastsSilenced(wt.GetBoolean());
        if (body.TryGetProperty("gameBarSilenced", out var gb))
            SetGameBarSilenced(gb.GetBoolean());
        if (body.TryGetProperty("amdToastsSilenced", out var at))
            _gamesCoop.UpdateOverlaySetting("amdOverlay", JsonSerializer.SerializeToElement(new { enable = !at.GetBoolean() }));
        if (body.TryGetProperty("scriptPopupsSilenced", out var sp))
        {
            bool q = sp.GetBoolean();
            pol.SuppressScriptPopups = q;
            if (!q)
            {
                pol.GlobalSilenceActive = false;
                IsGlobalSilenceActiveStatic = false;
            }
            SaveNotifPolicy(pol);
            string flag = Path.Combine(ProcessRunner.GameToolsDir, "quiet-popups.flag");
            if (q) File.WriteAllText(flag, "quiet");
            else if (File.Exists(flag)) File.Delete(flag);
        }

        return new { ok = true, state = GetFullNotificationsState(), message = "Updated notification & popup controls." };
    }

    private static void SetWindowsToastsSilenced(bool silence)
    {
        using (var k1 = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\PushNotifications"))
        {
            k1.SetValue("ToastEnabled", silence ? 0 : 1, RegistryValueKind.DWord);
        }
        using (var k2 = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings"))
        {
            k2.SetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED", silence ? 0 : 1, RegistryValueKind.DWord);
            k2.SetValue("NOC_GLOBAL_SETTING_ALLOW_NOTIFICATION_SOUND", silence ? 0 : 1, RegistryValueKind.DWord);
        }
    }

    private static void SetGameBarSilenced(bool silence)
    {
        using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar");
        k.SetValue("ShowStartupPanel", silence ? 0 : 1, RegistryValueKind.DWord);
        k.SetValue("GamePanelStartupTipIndex", 3, RegistryValueKind.DWord);
    }

    // ================= 5. AUTOMATIC POST-SESSION RIG STATE RESTORE STACK =================
    private AutoTuneRestorePersistenceState LoadSessionRestoreStateLocked()
    {
        if (_restoreState != null) return _restoreState;
        try
        {
            if (File.Exists(_sessionRestorePath))
            {
                var parsed = JsonSerializer.Deserialize<AutoTuneRestorePersistenceState>(File.ReadAllText(_sessionRestorePath));
                if (parsed != null)
                {
                    _restoreState = parsed;
                    return _restoreState;
                }
            }
        }
        catch { }
        _restoreState = new AutoTuneRestorePersistenceState();
        return _restoreState;
    }

    private void SaveSessionRestoreStateLocked()
    {
        if (_restoreState == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_sessionRestorePath)!);
            File.WriteAllText(_sessionRestorePath, JsonSerializer.Serialize(_restoreState, UccJson.Indented), new UTF8Encoding(false));
        }
        catch { }
    }

    private readonly SemaphoreSlim _restoreExecGate = new(1, 1);

    private static string DetectActiveEqPresetHint()
    {
        try
        {
            string apoCfg = UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
            string[] candidates =
            {
                Path.Combine(apoCfg, PcProfileManager.Current.ActiveHeadphoneEqFile),
                Path.Combine(apoCfg, "ucc-headphone-eq.txt")
            };
            foreach (var eqPath in candidates)
            {
                if (!File.Exists(eqPath)) continue;
                string txt = File.ReadAllText(eqPath);
                if (txt.Contains("Competitive FPS", StringComparison.OrdinalIgnoreCase)) return "natural";
                if (txt.Contains("Sim-Racing", StringComparison.OrdinalIgnoreCase)) return "racing";
                if (txt.Contains("Cinematic", StringComparison.OrdinalIgnoreCase)) return "cinematic";
            }
        }
        catch { }
        return "neutral";
    }

    public void CapturePreSessionBaselineIfClean(string domain, string itemId, string title, string processStemHint)
    {
        lock (_restoreLock)
        {
            var st = LoadSessionRestoreStateLocked();
            if (!st.AutoRestoreOnExit) return;
            if (st.Pending != null)
            {
                st.Pending.Domain = domain;
                st.Pending.ItemId = itemId;
                st.Pending.Title = title;
                if (!string.IsNullOrWhiteSpace(processStemHint))
                    st.Pending.ProcessStemHint = ProcessTableSnapshot.NormalizeStem(processStemHint);
                st.Pending.LaunchedUtc = DateTime.UtcNow;
                st.Pending.HasSeenProcessAlive = false;
                st.Pending.FirstObservedExitUtc = null;
                SaveSessionRestoreStateLocked();
                return;
            }

            st.Pending = new AutoTunePreSessionSnapshot
            {
                Domain = domain,
                ItemId = itemId,
                Title = title,
                ProcessStemHint = ProcessTableSnapshot.NormalizeStem(processStemHint),
                PriorGpuProfile = _hwTv.GetCurrentGpuProfile(),
                PriorDisplayMode = NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode,
                PriorPeakNits = GetLiveCalibratedNits(),
                PriorEqPreset = DetectActiveEqPresetHint(),
                LaunchedUtc = DateTime.UtcNow
            };
            SaveSessionRestoreStateLocked();
        }
    }

    public object GetSessionRestoreStatus()
    {
        lock (_restoreLock)
        {
            var st = LoadSessionRestoreStateLocked();
            return new
            {
                ok = true,
                autoRestoreOnExit = st.AutoRestoreOnExit,
                hasPendingSession = st.Pending != null,
                pending = st.Pending,
                lastRestoredSummary = st.LastRestoredSummary,
                lastRestoredIso = st.LastRestoredIso
            };
        }
    }

    public async Task<object> ControlSessionRestoreAsync(bool? autoRestoreOnExit, bool restoreNow, bool clearPending)
    {
        AutoTunePreSessionSnapshot? toRestore = null;
        lock (_restoreLock)
        {
            var st = LoadSessionRestoreStateLocked();
            if (autoRestoreOnExit.HasValue)
                st.AutoRestoreOnExit = autoRestoreOnExit.Value;
            if (restoreNow && st.Pending != null)
            {
                toRestore = st.Pending;
                st.Pending = null;
            }
            else if (clearPending)
            {
                st.Pending = null;
            }
            SaveSessionRestoreStateLocked();
        }

        if (toRestore != null)
        {
            string msg = await ApplyPreSessionSnapshotRestoreAsync(toRestore);
            return new { ok = true, restored = true, message = msg, state = GetSessionRestoreStatus() };
        }
        return new { ok = true, restored = false, state = GetSessionRestoreStatus(), message = "Updated Auto-Tune post-session restore settings." };
    }

    private async Task<string> ApplyPreSessionSnapshotRestoreAsync(AutoTunePreSessionSnapshot snap)
    {
        await _restoreExecGate.WaitAsync();
        try
        {
            var actions = new List<string>();
            try
            {
                // Never boost back to Tuned while Dense-LLM PSU Guard is active, and never drop to Quiet while 24/7 GPU Max OC Lock is active!
                bool skipTunedForAi = string.Equals(snap.PriorGpuProfile, "Tuned", StringComparison.OrdinalIgnoreCase) && AiAssistantService.IsDenseLlmPowerGuardActive;
                bool skipQuietForLock = string.Equals(snap.PriorGpuProfile, "Quiet", StringComparison.OrdinalIgnoreCase) && NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic;
                if (!skipTunedForAi && !skipQuietForLock && !string.IsNullOrWhiteSpace(snap.PriorGpuProfile) && !string.Equals(_hwTv.GetCurrentGpuProfile(), snap.PriorGpuProfile, StringComparison.OrdinalIgnoreCase))
                {
                    await _hwTv.SetGpuProfileAsync(snap.PriorGpuProfile, fromAutomation: true);
                    actions.Add($"GPU->{snap.PriorGpuProfile}");
                }
            }
            catch { }

            try
            {
                string curDisp = NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode;
                if (!string.IsNullOrWhiteSpace(snap.PriorDisplayMode) && !string.Equals(curDisp, snap.PriorDisplayMode, StringComparison.OrdinalIgnoreCase) && _hdrGuard != null)
                {
                    // Keep couch TV powered ON after closing mpv / game (never unexpectedly turn off the TV between movies!)
                    await NativeDisplaySwitchHelper.ToggleOrSwitchAsync(snap.PriorDisplayMode, powerOffTv: false, _runner, _audio, _hdrGuard);
                    actions.Add($"Display->{snap.PriorDisplayMode}");
                }
            }
            catch { }

            try
            {
                if (!string.IsNullOrWhiteSpace(snap.PriorEqPreset))
                {
                    await _audio.ApplyHeadphoneEqPresetOrCustomAsync(snap.PriorEqPreset, null, null, null, null, false);
                    actions.Add($"EQ->{snap.PriorEqPreset}");
                }
            }
            catch { }

            try
            {
                if (snap.PriorPeakNits is >= 400 and <= 4000)
                {
                    string mpvConf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mpv", "mpv.conf");
                    if (File.Exists(mpvConf))
                    {
                        string raw = File.ReadAllText(mpvConf);
                        string next = Regex.Replace(raw, @"(?m)^target-peak=\d+", $"target-peak={snap.PriorPeakNits}");
                        if (next != raw) File.WriteAllText(mpvConf, next, new UTF8Encoding(false));
                    }
                    using var vrKey = Registry.CurrentUser.OpenSubKey(@"Software\MPC-BE Filters\MPC Video Renderer", writable: true);
                    vrKey?.SetValue("HdrDisplayNits", snap.PriorPeakNits, RegistryValueKind.DWord);
                    actions.Add($"Nits->{snap.PriorPeakNits}");
                }
            }
            catch { }

            string summary = actions.Count > 0
                ? $"Restored pre-session rig state after '{snap.Title}' exited ({string.Join(", ", actions)})."
                : $"Verified rig already at pre-session baseline after '{snap.Title}' exited.";

            lock (_restoreLock)
            {
                var st = LoadSessionRestoreStateLocked();
                st.LastRestoredSummary = summary;
                st.LastRestoredIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                SaveSessionRestoreStateLocked();
            }
            _runner.Log("Auto-Tune Restore", summary);
            return summary;
        }
        finally
        {
            _restoreExecGate.Release();
        }
    }

    public void StartSessionRestoreMonitor(bool skipInIsolatedTest = false)
    {
        if (_restoreMonitorStarted || skipInIsolatedTest) return;
        _restoreMonitorStarted = true;
        _restoreCts = new CancellationTokenSource();
        var ct = _restoreCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(2500, ct); } catch { break; }
                AutoTunePreSessionSnapshot? readyToPop = null;
                try
                {
                    var procSnap = ActiveProcessSnapshotService.Shared.GetSnapshot(1200);
                    bool game3dActive = _gameOverlay?.IsGameCurrentlyActive() == true;

                    lock (_restoreLock)
                    {
                        var st = LoadSessionRestoreStateLocked();
                        var p = st.Pending;
                        NativeAutomationWatchersService.IsAutoTuneGameSessionActiveStatic = p != null && p.Domain == "game";
                        if (!st.AutoRestoreOnExit || p == null) continue;

                        bool isAliveNow = p.Domain == "game"
                            ? (game3dActive || (!string.IsNullOrEmpty(p.ProcessStemHint) && procSnap.IsRunning(p.ProcessStemHint)))
                            : (procSnap.IsRunning("mpv") || procSnap.IsRunning("mpc-hc64") || procSnap.IsRunning("mpc-be64") || procSnap.IsRunning("vlc") || procSnap.IsRunning("kodi"));

                        if (isAliveNow)
                        {
                            bool firstSeen = !p.HasSeenProcessAlive;
                            p.HasSeenProcessAlive = true;
                            p.FirstObservedExitUtc = null;
                            if (firstSeen) SaveSessionRestoreStateLocked();
                        }
                        else if (p.HasSeenProcessAlive)
                        {
                            p.FirstObservedExitUtc ??= DateTime.UtcNow;
                            if ((DateTime.UtcNow - p.FirstObservedExitUtc.Value).TotalSeconds >= 5.0)
                            {
                                readyToPop = p;
                                st.Pending = null;
                                SaveSessionRestoreStateLocked();
                            }
                        }
                        else if ((DateTime.UtcNow - p.LaunchedUtc).TotalSeconds > 150.0)
                        {
                            // Launch failed or never appeared after 150s: restore baseline instead of leaking rig changes!
                            readyToPop = p;
                            st.Pending = null;
                            SaveSessionRestoreStateLocked();
                        }
                    }

                    if (readyToPop != null)
                    {
                        NativeAutomationWatchersService.IsAutoTuneGameSessionActiveStatic = false;
                        await ApplyPreSessionSnapshotRestoreAsync(readyToPop);
                    }
                }
                catch { }
            }
        }, ct);
    }
}
