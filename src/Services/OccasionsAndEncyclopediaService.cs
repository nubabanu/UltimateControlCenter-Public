using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class OccasionStepConfig
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string StepType { get; set; } = "";   // optional parameterized type: display_mode | audio_matrix | audio_device | eq_preset | gpu_profile | launch_target | close_process | run_script | hdr_nits
    public string ParamValue { get; set; } = ""; // parameter payload for user-created steps
}

public sealed class OccasionPreset
{
    public string Id { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Title { get; set; } = "";
    public string Badge { get; set; } = "";
    public string Accent { get; set; } = "cyan";
    public string Description { get; set; } = "";
    public string TargetTab { get; set; } = "tab-overview";
    public bool Hidden { get; set; } = false;
    public List<OccasionStepConfig> Steps { get; set; } = new();
}

public record SettingEncyclopediaEntry(
    string Id,
    string Category,
    string Title,
    string WhatItDoes,
    string Advantages,
    string Disadvantages,
    string RecommendedForYou,
    string TargetTab
);

public sealed class OccasionsAndEncyclopediaService
{
    private static readonly HttpClient LocalAiConciergeHttp = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(4) };
    private readonly ProcessRunner _runner;
    private readonly HardwareAndTvService _hwTv;
    private readonly AudioAndMicService _audio;
    private readonly GamesCoopAndOverlaysService _gamesCoop;
    private readonly MusicAndQobuzService _music;
    private readonly TasteDiscoveryAndSpaceService _taste;
    private readonly AudioAutomationAndRemoteService _autoAudio;

    private readonly string _occasionsPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "occasions-config.json");
    private List<OccasionPreset>? _occasions;
    private Wave4SemanticMediaAndHardwareService? _wave4;

    public void AttachWave4Semantic(Wave4SemanticMediaAndHardwareService wave4) => _wave4 = wave4;

    public OccasionsAndEncyclopediaService(
        ProcessRunner runner,
        HardwareAndTvService hwTv,
        AudioAndMicService audio,
        GamesCoopAndOverlaysService gamesCoop,
        MusicAndQobuzService music,
        TasteDiscoveryAndSpaceService taste,
        AudioAutomationAndRemoteService autoAudio)
    {
        _runner = runner;
        _hwTv = hwTv;
        _audio = audio;
        _gamesCoop = gamesCoop;
        _music = music;
        _taste = taste;
        _autoAudio = autoAudio;
    }

    public List<OccasionPreset> GetOccasions()
    {
        if (_occasions != null) return _occasions;
        if (File.Exists(_occasionsPath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<List<OccasionPreset>>(File.ReadAllText(_occasionsPath), UccJson.CaseInsensitive);
                if (loaded != null)
                {
                    // Refresh only unchanged factory text. Preserve custom labels and enabled selections.
                    foreach(var preset in loaded)
                    {
                        if(preset.Title=="Solo High-Refresh HDR Max Squeeze")preset.Title="Solo high refresh";
                        if(preset.Badge=="Tuned OC + Peak HDR")preset.Badge="GPU + OLED controls";
                        if(preset.Description=="Unleashes peak HDR highlights on your primary display, engages your tuned GPU performance profile (AMD ADL2), routes solo headset audio, and activates Game Mode.")preset.Description="Requests the desk display, a tuned GPU profile and solo headset audio. Changes the monitor’s dimming and LED options where supported.";
                        if(preset.Title=="Competitive High-Hz Zero-Latency Esports")preset.Title="Competitive gaming";
                        if(preset.Description=="Switches compatible dual-mode OLEDs to max-refresh 1080p esports mode, applies FPS EQ (with Equalizer APO), engages tuned GPU clocks, and blocks the Windows key.")preset.Description="Requests 1080p at high refresh on a compatible monitor, the tuned GPU profile and a headset EQ preset. Check frame times in Experience.";
                        foreach(var step in preset.Steps)
                        {
                            if(step.Id=="gamemode_on" && step.Label=="Engage Game Mode & Block Accidental Windows Key")step.Label="Review Windows Game Mode in Settings";
                            if(step.Id=="oled_1300nit" && step.Label=="OLED Peak HDR Mode (Compatible DDC/CI Monitors)")step.Label="Disable uniform brightness, outer dimming and LED";
                        }
                    }
                    _occasions = loaded;
                    return _occasions;
                }
            }
            catch { }
        }

        _occasions = BuildDefaultOccasions();
        SaveOccasions(_occasions);
        return _occasions;
    }

    public object ResetDefaultOccasions()
    {
        _occasions = BuildDefaultOccasions();
        SaveOccasions(_occasions);
        return new { ok = true, occasions = _occasions, message = "Restored all default Entertainment Scenes!" };
    }

    public object ResetSingleDefaultOccasion(string occasionId)
    {
        var def = BuildDefaultOccasions().FirstOrDefault(o => o.Id.Equals(occasionId, StringComparison.OrdinalIgnoreCase));
        if (def == null) return new { ok = false, message = $"'{occasionId}' is a custom scene (not a built-in default)." };
        var list = GetOccasions();
        int idx = list.FindIndex(o => o.Id.Equals(occasionId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) list[idx] = def; else list.Add(def);
        SaveOccasions(list);
        return new { ok = true, occasions = list, message = $"Reset '{def.Title}' back to its factory default steps (other scenes untouched)!" };
    }

    public object UnhideAllOccasions()
    {
        var list = GetOccasions();
        int unhidden = 0;
        foreach (var o in list) { if (o.Hidden) { o.Hidden = false; unhidden++; } }
        SaveOccasions(list);
        return new { ok = true, unhidden, occasions = list, message = unhidden > 0 ? $"Unhid {unhidden} hidden scene(s)!" : "All scenes are already visible." };
    }

    public object SaveOccasions(List<OccasionPreset> list)
    {
        _occasions = list ?? new List<OccasionPreset>();
        Directory.CreateDirectory(Path.GetDirectoryName(_occasionsPath)!);
        File.WriteAllText(_occasionsPath, JsonSerializer.Serialize(_occasions, UccJson.WebIndented), new UTF8Encoding(false));
        return new { ok = true, occasions = _occasions, message = "Saved customized Entertainment Scenes!" };
    }

    private static List<OccasionPreset> BuildDefaultOccasions() => new()
    {
        new OccasionPreset
        {
            Id = "couple_couch_coop",
            Icon = "",
            Title = "Cozy Couch TV Co-Op",
            Badge = "TV + 2 Headsets",
            Accent = "pink",
            TargetTab = "tab-coop",
            Description = "Switches to your living-room TV in 4K HDR Game Mode (when configured), mirrors audio to both headsets, syncs wireless controllers, and dims compatible keyboard RGB.",
            Steps = new()
            {
                new() { Id = "sync_pads", Label = "Sync Wireless Controllers & Cloak Sim Wheel", Enabled = true },
                new() { Id = "switch_tv", Label = "Request TV display", Enabled = true },
                new() { Id = "tv_hgig", Label = "Set Compatible LG TV to HDR Game Optimizer + HGiG", Enabled = true },
                new() { Id = "audio_dual_same", Label = "Synchronize Both Headphones (Primary + Secondary)", Enabled = true },
                new() { Id = "ember_rgb", Label = "Dim Compatible Keyboards to Warm 2700K Ember", Enabled = true }
            }
        },
        new OccasionPreset
        {
            Id = "dual_oled_split_coop",
            Icon = "",
            Title = "Dual-Screen Asymmetric 2-Player Co-Op",
            Badge = "Split Audio & Screens",
            Accent = "pink",
            TargetTab = "tab-coop",
            Description = "Extends desktop across both displays and separates headphone streams so Player 1 and Player 2 hear independent audio via Nucleus Co-Op (if installed).",
            Steps = new()
            {
                new() { Id = "sync_pads", Label = "Sync Wireless Controllers & Cloak Sim Wheel", Enabled = true },
                new() { Id = "dual_oled_nucleus", Label = "Enable Dual-Display Extended + Split Headphone Routing", Enabled = true },
                new() { Id = "gpu_347w", Label = "Engage Tuned GPU Performance Profile", Enabled = true }
            }
        },
        new OccasionPreset
        {
            Id = "couple_cinema_headphones",
            Icon = "",
            Title = "TV Cinema Night (Quiet 2-Headphone)",
            Badge = "Filmmaker HDR + 2-HP",
            Accent = "gold",
            TargetTab = "tab-cinema",
            Description = "Switches to your TV in D65 HDR Filmmaker Mode (when supported), mirrors 7.1 binaural audio across both headsets, and dims compatible desk lighting.",
            Steps = new()
            {
                new() { Id = "switch_tv", Label = "Wake TV Display & Switch Output", Enabled = true },
                new() { Id = "tv_filmmaker", Label = "Switch Compatible LG TV to HDR Filmmaker Mode", Enabled = true },
                new() { Id = "audio_8ch", Label = "Configure 8-Channel 7.1 Surround into HeSuVi (if installed)", Enabled = true },
                new() { Id = "audio_dual_same", Label = "Synchronize Both Headphones (Primary + Secondary)", Enabled = true },
                new() { Id = "bezel_dark", Label = "Dim Monitor LED (if supported) & Keyboard RGB", Enabled = true }
            }
        },
        new OccasionPreset
        {
            Id = "couple_cinema_room",
            Icon = "",
            Title = "Room Surround Theater (TV + Speakers)",
            Badge = "Room Speakers",
            Accent = "gold",
            TargetTab = "tab-cinema",
            Description = "Headphone-free living-room movie night: TV in HDR Filmmaker Mode (when supported) with synchronized audio across TV & Desk Speakers.",
            Steps = new()
            {
                new() { Id = "switch_tv", Label = "Wake TV Display & Switch Output", Enabled = true },
                new() { Id = "tv_filmmaker", Label = "Switch Compatible LG TV to HDR Filmmaker Mode", Enabled = true },
                new() { Id = "audio_tv_speakers", Label = "Route Audio to TV + Desk Speakers Together", Enabled = true },
                new() { Id = "bezel_dark", Label = "Dim Monitor LED (if supported) & Keyboard RGB", Enabled = true }
            }
        },
        new OccasionPreset
        {
            Id = "couple_hires_music",
            Icon = "",
            Title = "Late-Night Hi-Res Music & OST Lounge",
            Badge = "24-Bit Stereo + Quiet",
            Accent = "indigo",
            TargetTab = "tab-music",
            Description = "Switches to shared EQ stereo mode, sets GPU to Quiet Efficiency (where supported), dims compatible keyboard glow, and prepares lossless OST / Qobuz playback.",
            Steps = new()
            {
                new() { Id = "qobuz_couple", Label = "Shared EQ Mode + 2.0 24-Bit Stereo + 2-Headphone Sync", Enabled = true },
                new() { Id = "gpu_quiet", Label = "Switch GPU to Quiet Efficiency Profile", Enabled = true },
                new() { Id = "ember_rgb", Label = "Warm 2700K Ambient Keyboard Glow", Enabled = true }
            }
        },
        new OccasionPreset
        {
            Id = "solo_4k240_hdr_max",
            Icon = "",
            Title = "Solo high refresh",
            Badge = "GPU + OLED controls",
            Accent = "copper",
            TargetTab = "tab-games",
            Description = "Requests the desk display, a tuned GPU profile and solo headset audio. Changes the monitor’s dimming and LED options where supported.",
            Steps = new()
            {
                new() { Id = "switch_desk_4k", Label = "Primary Desk Display High-Refresh Mode", Enabled = true },
                new() { Id = "gpu_347w", Label = "Engage Tuned GPU Performance Profile", Enabled = true },
                new() { Id = "oled_1300nit", Label = "Disable uniform brightness, outer dimming and LED", Enabled = true },
                new() { Id = "audio_solo_71", Label = "Solo Primary Headset + 7.1 Surround (if configured)", Enabled = true },
                new() { Id = "gamemode_on", Label = "Review Windows Game Mode in Settings", Enabled = false }
            }
        },
        new OccasionPreset
        {
            Id = "esports_480hz",
            Icon = "",
            Title = "Competitive gaming",
            Badge = "Max Hz + Footsteps EQ",
            Accent = "emerald",
            TargetTab = "tab-games",
            Description = "Requests 1080p at high refresh on a compatible monitor, the tuned GPU profile and a headset EQ preset. Check frame times in Experience.",
            Steps = new()
            {
                new() { Id = "monitor_480", Label = "Switch Compatible Display to Max-Hz Esports Mode", Enabled = true },
                new() { Id = "gpu_347w", Label = "Engage Tuned GPU Performance Profile", Enabled = true },
                new() { Id = "eq_footsteps", Label = "Apply FPS Footsteps EQ + Solo Primary Headset", Enabled = true },
                new() { Id = "gamemode_on", Label = "Review Windows Game Mode in Settings", Enabled = false }
            }
        },
        new OccasionPreset
        {
            Id = "late_night_quiet",
            Icon = "",
            Title = "Whisper-Quiet Late-Night Solo Session",
            Badge = "Cool & Silent",
            Accent = "emerald",
            TargetTab = "tab-games",
            Description = "Great for strategy games, puzzles, or late-night browsing: Quiet GPU Efficiency profile (AMD ADL2), steady desktop brightness (DDC/CI), and solo headset routing.",
            Steps = new()
            {
                new() { Id = "gpu_quiet", Label = "Switch GPU to Quiet Efficiency Profile", Enabled = true },
                new() { Id = "oled_steady", Label = "OLED Uniform Brightness ON & LED OFF (Compatible Monitors)", Enabled = true },
                new() { Id = "audio_solo_71", Label = "Solo Primary Headset (Speakers & TV Muted)", Enabled = true }
            }
        }
    };

    public event Action<string>? OccasionExecuted;

    public async Task<object> ExecuteSingleOccasionStepAsync(string occasionId, string stepId)
    {
        var occ = GetOccasions().FirstOrDefault(o => o.Id.Equals(occasionId, StringComparison.OrdinalIgnoreCase));
        if (occ == null) return new { ok = false, message = $"Occasion '{occasionId}' not found." };
        var step = occ.Steps.FirstOrDefault(s => s.Id.Equals(stepId, StringComparison.OrdinalIgnoreCase));
        if (step == null) return new { ok = false, message = $"Step '{stepId}' not found in '{occ.Title}'." };
        var clone = new OccasionPreset
        {
            Id = occ.Id, Title = $"{occ.Title} (Step: {step.Label})", TargetTab = occ.TargetTab,
            Steps = new List<OccasionStepConfig> { new() { Id = step.Id, Label = step.Label, Enabled = true, StepType = step.StepType, ParamValue = step.ParamValue } }
        };
        return await ExecuteOccasionPresetInternalAsync(clone);
    }

    public Task<object> ExecuteOccasionAsync(string occasionId) =>
        ExecuteOccasionAsync(occasionId, fromAutomation: false);

    internal async Task<object> ExecuteOccasionAsync(string occasionId, bool fromAutomation)
    {
        var occ = GetOccasions().FirstOrDefault(o => o.Id.Equals(occasionId, StringComparison.OrdinalIgnoreCase));
        if (occ == null) return new { ok = false, message = $"Occasion '{occasionId}' not found." };
        return await ExecuteOccasionPresetInternalAsync(occ, fromAutomation);
    }

    private readonly SemaphoreSlim _sceneGate=new(1,1);
    internal static bool StepAccepted(object? result)
    {
        if(result is bool flag)return flag;
        if(result is ExecResult execution)return execution.Ok;
        if(result==null)return false;
        var prop=result.GetType().GetProperty("ok")??result.GetType().GetProperty("Ok");
        return prop?.GetValue(result) is true;
    }

    internal static (bool Ok, string Message) StepReceipt(object? result, string accepted, string denied = "Device did not confirm the action.")
    {
        bool ok = StepAccepted(result);
        var detail = result is ExecResult execution ? execution.Combined :
            result?.GetType().GetProperty("message")?.GetValue(result) as string;
        return (ok, string.IsNullOrWhiteSpace(detail) ? (ok ? accepted : denied) : detail.Trim());
    }

    private static void Ensure(object? result)
    {
        var receipt = StepReceipt(result, "");
        if (!receipt.Ok) throw new InvalidOperationException(receipt.Message);
    }

    internal static string? Preflight(IEnumerable<OccasionStepConfig> steps,string display,bool locked)
    {
        foreach(var step in steps.Where(x=>x.Enabled))
        {
            string type=(step.StepType??"").Trim().ToLowerInvariant();
            string value=(step.ParamValue??"").Trim();
            if(type.Length>0)
            {
                if(type is not ("display_mode" or "hdr_nits" or "audio_matrix" or "audio_device" or "eq_preset" or "gpu_profile" or "launch_target" or "close_process" or "run_script") || value.Length==0)
                    return $"Review the type and value of {step.Label}. No steps ran.";
                if(type=="gpu_profile" && !new[]{"Quiet","Tuned","Stock"}.Contains(value,StringComparer.OrdinalIgnoreCase))return "Choose an existing GPU profile.";
                if(type=="gpu_profile" && locked && !value.Equals("Tuned",StringComparison.OrdinalIgnoreCase))return "The GPU profile is locked.";
                if(type=="display_mode")display=value;
                continue;
            }
            if(step.Id=="gpu_quiet" && locked)return "The GPU profile is locked. No steps ran.";
            if(step.Id=="monitor_480" && (display=="TV" || display=="External"))
                return "Switch to a compatible desk display before requesting 480 Hz. No steps ran.";
            if(step.Id=="switch_desk_4k")display="Desk";
            if(step.Id=="switch_tv")display="TV";
            if(step.Id is not ("audio_8ch" or "audio_dual_same" or "audio_solo_71" or "audio_tv_speakers" or "bezel_dark" or
                "dual_oled_nucleus" or "ember_rgb" or "eq_footsteps" or "gamemode_on" or "gpu_347w" or "gpu_quiet" or
                "monitor_480" or "oled_1300nit" or "oled_steady" or "qobuz_couple" or "switch_desk_4k" or "switch_tv" or
                "sync_pads" or "tv_filmmaker" or "tv_hgig") && !step.Id.StartsWith("audio_scene:",StringComparison.OrdinalIgnoreCase))
                return $"Unknown step {step.Label}. No steps ran.";
        }
        return null;
    }

    private async Task<object> ExecuteOccasionPresetInternalAsync(OccasionPreset occ, bool fromAutomation = false)
    {

        if(!await _sceneGate.WaitAsync(0))return new {ok=false,message="Another scene is still running."};
        try
        {
        var enabled=occ.Steps.Where(s=>s.Enabled).ToList();
        if (enabled.Count==0)return new {ok=false,message="Choose at least one step in the scene editor."};
        string? blocked=Preflight(enabled,NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode,
            NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic);
        if(blocked!=null)return new {ok=false,message=blocked};
        var executed = new List<string>();
        var requests = new List<string>();
        _autoAudio.CapturePreSwitchSnapshot($"Occasion: {occ.Title}");
        foreach (var step in enabled)
        {
            try
            {
            // Handle user-created parameterized steps first!
            if (!string.IsNullOrWhiteSpace(step.StepType))
            {
                string pv = (step.ParamValue ?? "").Trim();
                switch (step.StepType.ToLowerInvariant())
                {
                    case "display_mode":
                    {
                        string dm = string.IsNullOrEmpty(pv) ? "Toggle" : pv;
                        bool autoOff = PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch;
                        if (dm.Equals("Internal", StringComparison.OrdinalIgnoreCase))
                            Ensure(await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("Desk", autoOff, _runner, _audio, new HdrGuardAndModUpdaterService(_runner)));
                        else if (dm.Equals("External", StringComparison.OrdinalIgnoreCase))
                            Ensure(await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("TV", autoOff, _runner, _audio, new HdrGuardAndModUpdaterService(_runner)));
                        else
                            Ensure(await NativeDisplaySwitchHelper.ToggleOrSwitchAsync(dm, autoOff, _runner, _audio, new HdrGuardAndModUpdaterService(_runner)));
                        break;
                    }
                    case "hdr_nits":
                    {
                        var hdrSvc = new HdrGuardAndModUpdaterService(_runner);
                        if (int.TryParse(pv, out int explicitNits) && explicitNits >= 400)
                            Ensure(hdrSvc.SyncPeakNitsForDisplay("Desk", explicitNits));
                        else
                            Ensure(hdrSvc.SyncPeakNitsForDisplay(string.IsNullOrEmpty(pv) ? "Desk" : pv));
                        break;
                    }
                    case "audio_matrix":
                    {
                        if (!string.IsNullOrEmpty(pv))
                        {
                            string mapped = pv.ToLowerInvariant() switch
                            {
                                "solo" => "SoloHeadphone1",
                                "coupleheadphones" => "DualHeadphonesSame",
                                "tvspeakers" => "TvPlusSpeakers",
                                "splitdesktv" => "NucleusDeskAndTv",
                                _ => pv
                            };
                            Ensure(await _audio.SetAudioMatrixModeAsync(mapped,false));
                        }
                        break;
                    }
                    case "audio_device":
                    {
                        if (!string.IsNullOrEmpty(pv))
                        {
                            if (pv.StartsWith("{0.0.", StringComparison.OrdinalIgnoreCase))
                                Ensure(_audio.SetDefaultAudioDeviceByRole(pv, "all"));
                            else
                                Ensure(_audio.SetDefaultByPattern(NAudio.CoreAudioApi.DataFlow.Render, pv).Ok);
                        }
                        break;
                    }
                    case "eq_preset":
                    {
                        if (!string.IsNullOrEmpty(pv))
                        {
                            string eq = pv.ToLowerInvariant() switch
                            {
                                "cinema" => "cinematic",
                                "footsteps" => "natural",
                                "music" => "neutral",
                                "night" => "cinematic",
                                _ => pv
                            };
                            Ensure(await _audio.ApplyHeadphoneEqPresetOrCustomAsync(eq, null, null, null, null, false));
                        }
                        break;
                    }
                    case "gpu_profile":
                        if (!string.IsNullOrEmpty(pv)) Ensure(await _hwTv.SetGpuProfileAsync(pv, fromAutomation: fromAutomation, captureUndo: false));
                        break;
                    case "launch_target":
                    {
                        using var request=Process.Start(new ProcessStartInfo {FileName=pv,UseShellExecute=true});
                        requests.Add(step.Label);
                        continue;
                    }
                    case "close_process":
                    {
                        string name=pv.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?pv[..^4]:pv;
                        var matches=Process.GetProcessesByName(name);
                        try
                        {
                            if(matches.Length!=1 || matches[0].Id==Environment.ProcessId || !matches[0].CloseMainWindow())
                                throw new InvalidOperationException("Choose a single app with a visible window. Nothing was force-closed.");
                        }
                        finally{foreach(var match in matches)match.Dispose();}
                        requests.Add(step.Label);
                        continue;
                    }
                    case "run_script":
                        Ensure(await _runner.RunPsCommandAsync(pv,20000,false,"Occasion Custom Script"));
                        break;
                    default:throw new InvalidOperationException("Unsupported custom step.");
                }
                executed.Add(string.IsNullOrWhiteSpace(step.Label) ? $"{step.StepType}: {pv}" : step.Label);
                continue;
            }

            if (step.Id.StartsWith("audio_scene:", StringComparison.OrdinalIgnoreCase))
            {
                Ensure(await _autoAudio.ApplyAudioSceneAsync(step.Id["audio_scene:".Length..],false));
                executed.Add(step.Label);
                continue;
            }
            switch (step.Id)
            {
                case "sync_pads":
                    Ensure(await _gamesCoop.TriggerCoopDateNightPresetAsync("SyncPadsNow"));
                    break;
                case "switch_tv":
                    Ensure(await _hwTv.SwitchDisplayModeAsync("TV"));
                    break;
                case "tv_hgig":
                    Ensure(await _hwTv.SendLgTvCommandAsync("pictureMode", "hdrGame"));
                    Ensure(await _hwTv.SendLgTvCommandAsync("hdrDynamicTonemapping", "HGIG"));
                    break;
                case "tv_filmmaker":
                    Ensure(await _hwTv.SendLgTvCommandAsync("pictureMode", "hdrFilmMaker"));
                    break;
                case "audio_dual_same":
                    Ensure(await _audio.SetAudioMatrixModeAsync("DualHeadphonesSame",false));
                    break;
                case "audio_tv_speakers":
                    Ensure(await _audio.SetAudioMatrixModeAsync("TvPlusSpeakers",false));
                    break;
                case "audio_8ch":
                    Ensure(await _audio.SetRealtekChannelFormatAsync(8, 24));
                    break;
                case "audio_solo_71":
                    Ensure(await _audio.SetAudioMatrixModeAsync("SoloHeadphone1",false));
                    Ensure(await _audio.SetRealtekChannelFormatAsync(8, 24));
                    break;
                case "eq_footsteps":
                    Ensure(await _audio.SetAudioMatrixModeAsync("SoloHeadphone1",false));
                    Ensure(await _audio.ApplyHeadphoneEqPresetOrCustomAsync("natural", null, null, null, null, false));
                    break;
                case "dual_oled_nucleus":
                    Ensure(await _gamesCoop.TriggerCoopDateNightPresetAsync("DualOledNucleusSplit"));
                    break;
                case "qobuz_couple":
                    Ensure(await _music.ExecuteQobuzOrMusicActionAsync("coupleMusicLounge", default));
                    break;
                case "gpu_347w":
                    Ensure(await _hwTv.SetGpuProfileAsync("Tuned", fromAutomation: true,captureUndo:false));
                    break;
                case "gpu_quiet":
                    if (!NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic)
                        Ensure(await _hwTv.SetGpuProfileAsync("Quiet", fromAutomation: true,captureUndo:false));
                    break;
                case "switch_desk_4k":
                    Ensure(await _hwTv.SwitchDisplayModeAsync("Desk"));
                    Ensure(await _hwTv.ToggleSystemFeatureAsync("monitorDualMode", JsonSerializer.SerializeToElement(new {mode="4K",skipUndoCapture=true})));
                    break;
                case "monitor_480":
                    Ensure(await _hwTv.ToggleSystemFeatureAsync("monitorDualMode", JsonSerializer.SerializeToElement(new {mode="480",skipUndoCapture=true})));
                    break;
                case "oled_1300nit":
                    Ensure(await _runner.SetOledDdcAsync("OledUniformBrightness", 0));
                    Ensure(await _runner.SetOledDdcAsync("OledOuterDimming", 0));
                    Ensure(await _runner.SetOledDdcAsync("PowerIndicator", 0));
                    break;
                case "oled_steady":
                    Ensure(await _runner.SetOledDdcAsync("OledUniformBrightness", 1));
                    Ensure(await _runner.SetOledDdcAsync("PowerIndicator", 0));
                    break;
                case "bezel_dark":
                    Ensure(await _runner.SetOledDdcAsync("PowerIndicator", 0));
                    Ensure(await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-DynamicLighting.ps1"), new[] { "-Mode", "Custom", "-HexColor", "#E07828", "-Brightness", "10" }, 8000, false));
                    break;
                case "ember_rgb":
                    Ensure(await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-DynamicLighting.ps1"), new[] { "-Mode", "Custom", "-HexColor", "#E07828", "-Brightness", "15" }, 8000, false));
                    break;
                case "gamemode_on":
                    requests.Add("Review Windows Game Mode in Settings → Gaming");
                    continue;
                default: throw new InvalidOperationException("Unsupported scene step.");
            }
            executed.Add(step.Label);
            }
            catch(Exception ex)
            {
                string detail=$"Stopped at {step.Label}. {ex.Message}";
                _runner.Log("Occasion",detail,null,true);
                return new {ok=false,executedSteps=executed,requests,failed=step.Id,
                    skipped=enabled.Skip(enabled.IndexOf(step)+1).Select(x=>x.Label).ToArray(),
                    message=$"{detail} {executed.Count} steps accepted. Review partial changes before retrying."};
            }
        }

        _runner.Log("Occasion", $"Activated '{occ.Title}' ({executed.Count} steps)");
        try { OccasionExecuted?.Invoke(occ.Title); } catch { }
        return new
        {
            ok = true,
            targetTab = occ.TargetTab,
            executedSteps = executed,
            requests,
            message=$"{occ.Title} · {executed.Count} accepted. "+string.Join(" · ",requests)
        };
        }
        finally{_sceneGate.Release();}
    }

    // --- ZERO-BLACK-BOX SETTINGS ENCYCLOPEDIA (WHAT IT DOES / ADVANTAGES / DISADVANTAGES / OPTIMAL RECOMMENDATION) ---
    public List<SettingEncyclopediaEntry> GetSettingsEncyclopedia() => new()
    {
        new("gpu_347w_vs_260w", "GPU Silicon", "RX 6950 XT 347W Max OC (2650 MHz @ 1165 mV) vs. 260W Quiet Profile",
            "Programs AMD Overdrive8 hardware voltage-frequency curve, +20% (347W) vs -10% (260W) board power limit, and validated acoustic fan curve.",
            "347W Max OC delivers maximum 4K rasterization FPS & 1% lows (-35 mV undervolt boosts higher than stock at cooler temps). 260W Quiet cuts 87W of heat & fan noise while keeping ~95–96% of gaming FPS.",
            "347W draws ~85W more wall power under full 4K torture load (your PSU handles it easily). VRAM is intentionally kept at stock 2248 MHz because overclocking VRAM broke memory idle downclocking on Dual-OLED.",
            "Keep 347W Tuned as default for 4K AAA gaming; tap 260W Quiet for late-night strategy/indie sessions.", "tab-overview"),

        new("oled_uniform_brightness", "32\" ASUS OLED", "ASUS OLED Uniform Brightness (Hardware I2C Scalar Register)",
            "Locks the 32\" WOLED panel's peak luminance curve across all window sizes so Automatic Brightness Limiter (ABL) never dims or brightens when resizing white browser/code windows.",
            "ON eliminates jarring white-window brightness jumps on Windows desktop. OFF unlocks the panel's full 1,300-nit HDR specular highlights (explosions, sun, neon, torches) in games and movies.",
            "Leaving Uniform Brightness ON during HDR games/films caps small highlight peaks to ~250–300 nits, flattening HDR punch.",
            "Auto-managed for you: ON on Desktop, automatically switched OFF when Game Mode or Smart Cinema starts!", "tab-displays"),

        new("oled_outer_dimming", "32\" ASUS OLED", "ASUS OLED Outer Edge Dimming (Convex Power Saver Vignette)",
            "ASUS firmware register (OledOuterDimming) that artificially darkens the outer 15% border of the 32\" screen.",
            "Slightly lowers static HUD corner wear if left on 24/7 static spreadsheets.",
            "Creates a visible dark vignette around the edges of movies and games, dulling peripheral immersion and cinematography.",
            "Keep OFF (0) — our 0-Nit Software Burn-In Curtain protects static idle desktop without hurting image uniformity.", "tab-displays"),

        new("monitor_480hz_dual", "32\" ASUS OLED", "Dual-Mode 4K @ 240Hz vs. Native 1080p @ 480Hz Scalar",
            "Reconfigures the XG32UCWMG internal ASIC scalar from 3840×2160 @ 240Hz (4.17 ms persistence) to true native 1920×1080 @ 480Hz (2.08 ms persistence).",
            "Halves motion blur and input scanout latency in CS2, ULTRAKILL, DUSK, R6 Siege, and unlocks 480Hz ShaderBeam CRT rolling scanout for 60 FPS retro games.",
            "Drops pixel resolution from 4K (8.3 MP) to 1080p (2.1 MP), so fine distant foliage in open-world AAA games looks softer.",
            "Keep 4K @ 240Hz for AAA/RPG/Strategy/Films; let Auto-480Hz flip automatically only for your listed fast esports shooters.", "tab-displays"),

        new("shaderbeam_crt", "32\" ASUS OLED", "480Hz ShaderBeam CRT Rolling Scanout (Sub-Refresh BFI)",
            "Uses 8 sub-frames per 60Hz game frame at 480Hz to simulate a real cathode-ray phosphor electron beam scanning top-to-bottom.",
            "Gives 60 FPS pixel-art, arcade, Metroidvania & emulator games razor-sharp CRT motion clarity with zero sample-and-hold blur.",
            "Reduces average screen brightness (like real BFI/CRT) and requires the game to hold a locked 60 FPS at 480Hz refresh.",
            "Use 'Play with 480Hz CRT ShaderBeam' on 60 FPS 2D/arcade gems (Hollow Knight, Shovel Knight, UFO 50, Streets of Rage 4).", "tab-games"),

        new("lgtv_hgig_vs_filmmaker", "48\" LG OLED TV", "LG C1 HDR Game Optimizer (HGiG) vs. HDR Filmmaker Mode",
            "Switches WebOS picture processing & tone-mapping curve over LAN via LGTV Companion.",
            "HGiG disables double tone-mapping in games (~4.5 ms lowest input lag, accurate 800-nit clipping). Filmmaker Mode engages true D65 cinema white point & 24p 5:5 Real Cinema cadence without soap-opera interpolation.",
            "Filmmaker Mode adds ~80 ms display processing latency (great for films, sluggish for gamepads); Dynamic Tone Mapping ON brightens dark rooms but blows out bright cloud/fire detail.",
            "Use Game Optimizer + HGiG for all Couch/Co-Op gaming; use HDR Filmmaker Mode for movies.", "tab-displays"),

        new("audio_matrix_router", "Audio & Couple Sync", "4-Device WASAPI Multi-Audio Router vs. Nucleus Split Mode",
            "C# NAudio low-latency WASAPI loopback & SmartChannelAdapter (7.1/5.1 -> 2.0 ITU downmix + WDL resampler + <65 ms drift clamp) mirroring audio to Wife's Razer USB Headset, Logitech Speakers & 48\" TV.",
            "Lets two USB/analog headphones + speakers play the exact same movie, music, or couch co-op game together, and automatically pauses itself whenever Nucleus Co-Op launches so P1 & P2 hear separate private game worlds!",
            "Secondary mirrored devices have ~18–25 ms resampler buffer offset relative to primary Realtek analog jack (imperceptible on headphones, tiny echo if open-back headset + loud room speakers are right next to each other).",
            "Ctrl+Alt+1 for Solo, Ctrl+Alt+2 for Couple 2-Headphone Movies/Co-Op/Music, Ctrl+Alt+3 for Speakers, Ctrl+Alt+4 for Party.", "tab-audio"),

        new("qobuz_shared_vs_exclusive", "Qobuz & Hi-Res", "Qobuz Couple/EQ Shared WASAPI vs. Solo Bit-Perfect Exclusive WASAPI",
            "Controls whether Qobuz locks Realtek hardware directly via JUCE WASAPI Exclusive or routes through Windows 24-bit float audio engine.",
            "Shared Mode preserves your MMX 330 PRO RTINGS Equalizer APO sub-bass/treble calibration, allows 2-Headphone Couple Sync, and lets game/Discord sound play simultaneously. Exclusive Mode switches hardware DAC clock per track (44.1 -> 192 kHz).",
            "WASAPI Exclusive Mode completely bypasses Equalizer APO (making MMX 330 PRO brighter/leaner), blocks 2-Headphone mirroring, and mutes all other PC apps.",
            "Keep Couple & Equalizer APO Shared Mode ON (24-bit stereo); only toggle Exclusive when testing an external DAC solo.", "tab-music"),

        new("hesuvi_71_binaural", "Audio & 3D DSP", "Realtek Discrete 8-Channel (7.1) + HeSuVi 52-Room HRIR Convolution",
            "Exposes Realtek to Windows/games/LAV Audio as a true 8-channel 7.1 surround receiver (0x63F) and convolves all 7 speaker angles + .1 LFE bass into binaural 3D headphone cues.",
            "Games and Blu-ray films render genuine front/side/rear discrete positional audio instead of flat stereo; 'SurroundOnly' mode keeps 2.0 stereo music 100% untouched & bit-pure!",
            "If Realtek drops to 2ch format, games stop outputting rear surround channels; 'Full 3D' mode upmixes stereo music which can color vocals.",
            "Keep Realtek at 7.1 Surround (8ch, 24-bit) and HeSuVi on 'SurroundOnly' with atmos.wav (films/RPGs) or gsx.wav (esports).", "tab-audio"),

        new("mic_rnnoise_dsp", "Studio Microphone", "RNNoise Neural AI Voice Isolation + 85Hz Butterworth HPF",
            "Runs a <0.5% CPU recurrent neural network denoiser + desk-rumble high-pass + 240Hz mud cut + 4.5kHz presence boost inside Equalizer APO on your MMX 330 PRO mic.",
            "Completely erases mechanical keyboard clacks, PC fan hum, and open-back headphone bleed in Discord/co-op chat with <10 ms latency and 0.0% GPU usage (unlike AMD Noise Suppression).",
            "Very quiet whispering or acoustic guitar played into the vocal mic may be gated as background noise by RNNoise.",
            "Keep RNNoise ON + 85 Hz HPF + +20 dB Hardware Boost; use the 4-second Loopback Test button anytime to hear yourself.", "tab-audio"),

        new("renodx_vs_specialk_hdr", "Game HDR Mods", "RenoDX 16-Bit Shader HDR vs. Special K scRGB HDR vs. Windows Auto HDR",
            "RenoDX rewrites the game engine's actual HLSL/SPIR-V pixel shaders from 8-bit SDR clamping to true 16-bit float HDR. Special K promotes DirectX render targets & swapchains to 16-bit scRGB.",
            "Unlocks authentic 1,300-nit highlights and deep 0-nit OLED blacks without washing out UI text or raising black floors (unlike Windows Auto HDR).",
            "Must NOT be injected into online kernel-anticheat shooters (CS2, Valorant, Apex, R6) where any dxgi.dll hook is blocked.",
            "Priority: Native Engine HDR -> RenoDX/Luma 16-bit Addon -> Special K scRGB -> Windows Auto HDR (auto-disabled when RenoDX/SK is installed so double-tonemapping never happens).", "tab-games"),

        new("optiscaler_fsr4_nofg", "Upscaling & Latency", "OptiScaler 0.9.5 (FSR 4 INT8 Upscaling — Frame Generation Strictly OFF)",
            "Intercepts DLSS/FSR2/XeSS game inputs and upgrades upscaling to sharp AI temporal reconstruction while locking [FrameGen] Enabled=false / nofg.",
            "Eliminates shimmering foliage & TAA blur at 4K Quality/Balanced mode while adding ZERO frame-generation input latency or HUD ghosting.",
            "Incompatible with online anti-cheat games; adds a tiny ~0.4 ms compute pass well outweighed by the 35–55% 4K FPS boost.",
            "Use on heavy singleplayer UE5/DX12 titles (Wukong, Lies of P, Lords of the Fallen); Frame Gen remains locked OFF globally.", "tab-games"),

        new("mpcvr_cinema_profiles", "Cinema Engine", "MPC-HC64 + MPCVR FP16: Reference 35mm Grain vs. 4K SuperRes Restoration",
            "Renders video in 16-bit float (FP16) linear light with Dolby Vision RPU & HDR10 passthrough, switching post-processing shaders by film source.",
            "Reference 35mm preserves authentic celluloid film grain on Criterion/Remux/4K masters. 4K Restoration applies AMD Video SuperResolution + debanding on compressed 720p/1080p streams.",
            "Applying SuperResolution/sharpening onto a high-bitrate 35mm Criterion master would artificially sharpen film grain into digital noise.",
            "Leave on 'Auto' — Smart Cinema automatically chooses Reference 35mm for Remux/4K/Criterion masters and 4K Restoration for older encodes!", "tab-cinema"),

        new("windows_mpo_linux_parity", "OS & Kernel", "Windows MPO Glitch Fix (OS-Build-Aware: DisableOverlays=1 on 25H2/26H2, OverlayTestMode=5+OverlayMinFPS=0 on 24H2) & Bare-Metal Hypervisor Toggle",
            "Disables buggy Windows DWM Multi-Plane Overlay hardware plane flips over DSC 4K 240Hz and optionally disables VBS/HVCI virtualization overhead.",
            "Eliminates the 1-frame black-wedge/flash glitch in Lies of P & borderless DX12 VRR games at 0 FPS cost; Bare-Metal Hypervisor OFF recovers ~4–7% CPU/L3 cache gaming 1% lows.",
            "Turning Hypervisor OFF temporarily disables WSL2 / Docker / Windows Sandbox until toggled back ON.",
            "Keep Windows MPO Fix ACTIVE permanently; toggle Bare-Metal Boot whenever you don't need WSL2/Docker.", "tab-perf")
    };

    // --- UNIVERSAL NATURAL-LANGUAGE "DESCRIBE WHAT YOU WANT" OMNIBOX ENGINE (<10 ms + Optional Local AI Pitch) ---
    public async Task<object> AskOmniboxAsync(string rawPrompt)
    {
        string q = (rawPrompt ?? "").Trim();
        if (string.IsNullOrWhiteSpace(q))
            return new { ok = false, message = "Describe any mood, game, film, soundtrack, or PC setting you want!" };

        string low = q.ToLowerInvariant();
        var tokens = Regex.Matches(low, @"[\p{L}\p{N}]{2,}")
            .Select(m => m.Value)
            .Where(t => t is not ("the" or "and" or "for" or "with" or "that" or "want" or "something" or "like" or "find" or "show" or "play" or "watch" or "from" or "have"))
            .Distinct()
            .ToList();

        // Parse semantic intent flags from plain-English description!
        bool wantCouple = Regex.IsMatch(low, @"\b(wife|couple|co-?op|2\s*player|two\s*player|together|split\s*screen|couch|date\s*night)\b");
        bool wantShort = Regex.IsMatch(low, @"\b(short|quick|tonight|weekend|under\s*2|under\s*10|<\s*10|90\s*min|100\s*min|brief)\b");
        bool wantHdrOr4k = Regex.IsMatch(low, @"\b(hdr|4k|2160p|oled|dolby|dovi|1200|1300)\b");
        bool want35mmClassic = Regex.IsMatch(low, @"\b(classic|35mm|criterion|old|noir|vintage|50s|60s|70s|80s|90s|auteur|art\s*house)\b");
        bool wantLossless = Regex.IsMatch(low, @"\b(flac|wav|lossless|hi-?res|24-?bit|audiophile)\b");
        bool want480 = Regex.IsMatch(low, @"\b(480|crt|arcade|retro|esports|fast)\b");

        int? targetDecade = null;
        var decM = Regex.Match(low, @"\b(19[3-9]0|20[0-2]0)s?\b");
        if (decM.Success) targetDecade = int.Parse(decM.Groups[1].Value);
        else if (Regex.IsMatch(low, @"\b([5-9]0)s\b")) targetDecade = 1900 + int.Parse(Regex.Match(low, @"\b([5-9]0)s\b").Groups[1].Value);

        // 1. Score Installed Games
        var allGames = _taste.GetEnrichedGames(false);
        var matchedGames = allGames
            .Select(g =>
            {
                int s = 0;
                var why = new List<string>();
                string name = g["name"]?.GetValue<string>() ?? "";
                string genres = string.Join(" ", g["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                string tags = string.Join(" ", g["tags"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                string vibe = (g["coopVibe"]?.GetValue<string>() ?? "") + " " + (g["coopMode"]?.GetValue<string>() ?? "");
                string blob = $"{name} {genres} {tags} {vibe} {g["engine"]} {g["hdrStatus"]}".ToLowerInvariant();

                if (name.Contains(q, StringComparison.OrdinalIgnoreCase)) { s += 70; why.Add("Exact Title Match"); }
                foreach (var tk in tokens)
                    if (blob.Contains(tk)) s += name.Contains(tk, StringComparison.OrdinalIgnoreCase) ? 22 : 13;

                if (wantCouple)
                {
                    if (g["isCoop"]?.GetValue<bool>() ?? false) { s += 35; why.Add("2-Player Co-Op"); } else s -= 25;
                }
                if (wantShort && (g["shelfBeatWeekend"]?.GetValue<bool>() ?? false)) { s += 28; why.Add("<10h Weekend Length"); }
                if (wantHdrOr4k && (g["hdrStatus"]?.GetValue<string>() ?? "SDR") != "SDR") { s += 22; why.Add(g["hdrStatus"]!.GetValue<string>()); }
                if (want480 && (g["shelfCrtArcade"]?.GetValue<bool>() ?? false)) { s += 26; why.Add("480Hz / CRT Ready"); }

                if (s > 0) s += (g["matchPct"]?.GetValue<int>() ?? 50) / 5;
                return (Game: g, Score: s, Why: why);
            })
            .Where(x => x.Score >= 24)
            .OrderByDescending(x => x.Score)
            .Take(8)
            .Select(x => new
            {
                id = x.Game["id"]?.GetValue<string>(),
                playniteId = x.Game["playniteId"]?.GetValue<string>(),
                steamAppId = x.Game["steamAppId"]?.GetValue<string>(),
                storeGameId = x.Game["storeGameId"]?.GetValue<string>(),
                source = x.Game["source"]?.GetValue<string>(),
                isInstalled = x.Game["isInstalled"]?.GetValue<bool>() ?? true,
                name = x.Game["name"]?.GetValue<string>(),
                hdrStatus = x.Game["hdrStatus"]?.GetValue<string>(),
                metacriticScore = x.Game["metacriticScore"]?.GetValue<int>() ?? 0,
                metacriticUrl = x.Game["metacriticUrl"]?.GetValue<string>(),
                scorePct = x.Game["scorePct"]?.GetValue<int>() ?? 0,
                matchPct = x.Game["matchPct"]?.GetValue<int>() ?? 0,
                isCoop = x.Game["isCoop"]?.GetValue<bool>() ?? false,
                genres = x.Game["genres"],
                why = x.Why.Count > 0 ? string.Join(" • ", x.Why) : $"Taste Match {x.Game["matchPct"]}%"
            })
            .ToList();

        // 2. Score Installed Films
        var allFilms = _taste.GetEnrichedFilms(false, false);
        var matchedFilms = allFilms
            .Select(obj =>
            {
                var j = JsonSerializer.SerializeToNode(obj)!.AsObject();
                int s = 0;
                var why = new List<string>();
                string title = j["Title"]?.GetValue<string>() ?? j["title"]?.GetValue<string>() ?? "";
                string year = j["Year"]?.GetValue<string>() ?? j["year"]?.GetValue<string>() ?? "";
                string plot = j["plot"]?.GetValue<string>() ?? "";
                string genres = string.Join(" ", j["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                string dirs = string.Join(" ", j["directors"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                string stars = string.Join(" ", j["stars"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                string blob = $"{title} {year} {genres} {dirs} {stars} {plot}".ToLowerInvariant();

                if (title.Contains(q, StringComparison.OrdinalIgnoreCase)) { s += 70; why.Add("Title Match"); }
                foreach (var tk in tokens)
                    if (blob.Contains(tk)) s += title.Contains(tk, StringComparison.OrdinalIgnoreCase) ? 20 : 12;

                int rt = j["runtimeMin"]?.GetValue<int>() ?? 0;
                double rating = j["imdbRating"]?.GetValue<double>() ?? 0;
                bool is4K = j["Is4K"]?.GetValue<bool>() ?? j["is4K"]?.GetValue<bool>() ?? false;
                bool isHdr = j["IsHdrOrDoVi"]?.GetValue<bool>() ?? j["isHdrOrDoVi"]?.GetValue<bool>() ?? false;
                bool isMaster = j["IsArchivalMaster"]?.GetValue<bool>() ?? j["isArchivalMaster"]?.GetValue<bool>() ?? false;

                if (wantShort && rt > 0 && rt <= 118) { s += 26; why.Add($"{rt} min (<2h)"); }
                if (wantHdrOr4k && (is4K || isHdr)) { s += 26; why.Add(is4K ? "4K UHD" : "HDR/DoVi"); }
                if (want35mmClassic && isMaster) { s += 22; why.Add("35mm / Criterion Master"); }
                if (targetDecade.HasValue && int.TryParse(year, out int yr) && (yr / 10) * 10 == targetDecade.Value)
                {
                    s += 32;
                    why.Add($"{targetDecade}s Cinema");
                }
                if (rating >= 7.8 && s > 0) { s += 12; why.Add($"IMDb ★ {rating:F1}"); }

                return (Film: j, Score: s, Why: why);
            })
            .Where(x => x.Score >= 22)
            .OrderByDescending(x => x.Score)
            .Take(8)
            .Select(x => new
            {
                id = x.Film["Id"]?.GetValue<string>() ?? x.Film["id"]?.GetValue<string>(),
                title = x.Film["Title"]?.GetValue<string>() ?? x.Film["title"]?.GetValue<string>(),
                year = x.Film["Year"]?.GetValue<string>() ?? x.Film["year"]?.GetValue<string>(),
                filePath = x.Film["FilePath"]?.GetValue<string>() ?? x.Film["filePath"]?.GetValue<string>(),
                imdbRating = x.Film["imdbRating"]?.GetValue<double>() ?? 0,
                runtimeMin = x.Film["runtimeMin"]?.GetValue<int>() ?? 0,
                genres = x.Film["genres"],
                why = x.Why.Count > 0 ? string.Join(" • ", x.Why) : "Vault Match"
            })
            .ToList();

        // 3. Score Music (OST Albums + Qobuz Synced Tracks)
        var ostAlbums = _music.GetOstAlbums(false);
        var matchedMusic = ostAlbums
            .Select(a =>
            {
                int s = 0;
                string blob = $"{a.GameName} {a.AlbumTitle} {a.PrimaryFormat}".ToLowerInvariant();
                if (blob.Contains(low)) s += 55;
                foreach (var tk in tokens) if (blob.Contains(tk)) s += 18;
                if (wantLossless && a.IsLossless) s += 26;
                return (Album: a, Score: s);
            })
            .Where(x => x.Score >= 18)
            .OrderByDescending(x => x.Score)
            .Take(6)
            .Select(x => new
            {
                id = x.Album.Id,
                title = x.Album.AlbumTitle,
                gameName = x.Album.GameName,
                format = x.Album.PrimaryFormat,
                isLossless = x.Album.IsLossless,
                trackCount = x.Album.TrackCount
            })
            .ToList();

        // 4. Score Settings Encyclopedia & Occasions
        var matchedSettings = GetSettingsEncyclopedia()
            .Select(se =>
            {
                int s = 0;
                string blob = $"{se.Category} {se.Title} {se.WhatItDoes} {se.Advantages} {se.Disadvantages}".ToLowerInvariant();
                foreach (var tk in tokens) if (blob.Contains(tk)) s += se.Title.Contains(tk, StringComparison.OrdinalIgnoreCase) ? 25 : 12;
                return (Entry: se, Score: s);
            })
            .Where(x => x.Score >= 16)
            .OrderByDescending(x => x.Score)
            .Take(5)
            .Select(x => x.Entry)
            .ToList();

        var matchedOccasions = GetOccasions()
            .Where(o => tokens.Any(tk => $"{o.Title} {o.Description}".Contains(tk, StringComparison.OrdinalIgnoreCase)) || (wantCouple && o.Id.StartsWith("couple")))
            .Take(3)
            .ToList();

        // 5. Optional Local AI Llama.cpp (:18080) Concierge Note if running!
        string? aiConciergeNote = null;
        if (ActiveProcessSnapshotService.IsProcessRunning("llama-server"))
        {
            try
            {
                var http = LocalAiConciergeHttp;
                string topG = string.Join(", ", matchedGames.Take(3).Select(g => g.name));
                string topF = string.Join(", ", matchedFilms.Take(3).Select(f => f.title));
                var reqBody = new
                {
                    messages = new[]
                    {
                        new { role = "system", content = "You are a concise home-theater & gaming concierge. Reply in at most 2 crisp sentences." },
                        new { role = "user", content = $"User asked: '{q}'. Top matched local games: [{topG}]. Top matched local films: [{topF}]. Give a warm 2-sentence recommendation." }
                    },
                    max_tokens = 95,
                    temperature = 0.5
                };
                using var content = new StringContent(JsonSerializer.Serialize(reqBody), Encoding.UTF8, "application/json");
                using var resp = await http.PostAsync("http://127.0.0.1:18080/v1/chat/completions", content);
                if (resp.IsSuccessStatusCode)
                {
                    var j = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
                    aiConciergeNote = j?["choices"]?[0]?["message"]?["content"]?.GetValue<string>()?.Trim();
                }
            }
            catch { }
        }

        object? semanticSearch = null;
        if (_wave4 != null)
        {
            try { semanticSearch = await _wave4.SearchUniversalSemanticAsync(q, "all", 16); } catch { }
        }

        return new
        {
            ok = true,
            query = q,
            parsedIntent = new { wantCouple, wantShort, wantHdrOr4k, want35mmClassic, wantLossless, want480, targetDecade },
            aiConciergeNote,
            semanticSearch,
            games = matchedGames,
            films = matchedFilms,
            music = matchedMusic,
            settings = matchedSettings,
            occasions = matchedOccasions
        };
    }
}
