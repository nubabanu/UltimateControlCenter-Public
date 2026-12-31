using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class CompanionToolInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
    public string? WingetId { get; set; }
    public string InstallMethod { get; set; } = "winget"; // winget | github_zip | direct_installer
    public string OfficialUrl { get; set; } = "";
    public bool Installed { get; set; }
    public bool IsCliOnly { get; set; }
    public string? ExePath { get; set; }
    public string InstalledVersion { get; set; } = "";
    public string AvailableVersion { get; set; } = "";
    public bool UpdateAvailable { get; set; }
    public bool Configured { get; set; } = true;
    public string ConfigStatus { get; set; } = "";
    public string ConfigAction { get; set; } = "";
}

public sealed class CompanionInstallResult
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Ok { get; set; }
    public int ExitCode { get; set; }
    public string Message { get; set; } = "";
    public string OfficialUrl { get; set; } = "";
}

public sealed partial class CompanionSetupService
{
    private readonly ProcessRunner _runner;
    private UserCustomizationAndRulesService? _userCustom;
    private HardwareAndTvService? _hwTv;
    private static readonly HttpClient Http = CreateHttpClient();

    private readonly Lock _jobLock = new();
    private bool _jobRunning;
    private string _currentTool = "";
    private string _currentId = "";
    private int _completed;
    private int _total;
    private readonly List<string> _logs = new();
    private readonly List<CompanionInstallResult> _results = new();
    private DateTime? _lastFinishedUtc;

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.RepoUserAgent);
        return c;
    }

    private sealed record Def(
        string Id,
        string Name,
        string Category,
        string Desc,
        string? WingetId,
        string InstallMethod,
        string? GithubRepo,
        string? GithubAssetPattern,
        string? DirectExeUrl,
        string? TargetSubDir,
        string Url,
        bool IsCliOnly,
        Func<string?> LocateExe);

    public CompanionSetupService(ProcessRunner runner)
    {
        _runner = runner;
    }

    public void AttachUserCustomization(UserCustomizationAndRulesService userCustom)
    {
        _userCustom = userCustom;
        InvalidateReadinessCache();
    }

    public void AttachHardwareService(HardwareAndTvService hwTv)
    {
        _hwTv = hwTv;
    }

    /// <summary>
    /// Automatically chooses the optimal mpv shader &amp; decode tier for the user's actual GPU VRAM
    /// so friends on 4 GB laptops or iGPUs never hit 15 FPS slideshows from 4K neural shaders,
    /// while 10+ GB GPUs get full Neural 4K HDR automatically (and users can switch tiers anytime).
    /// </summary>
    public static string SelectMpvQualityTier(double vramGb, bool isDiscreteGpu, string? overrideTier = null)
    {
        string ov = (overrideTier ?? "").Trim().ToLowerInvariant();
        if (ov is "ultra" or "balanced" or "smooth_laptop") return ov;
        if (isDiscreteGpu && vramGb >= 10.0) return "ultra";
        if (isDiscreteGpu && vramGb >= 6.0) return "balanced";
        return "smooth_laptop";
    }

    public static string BuildHardwareMatchedMpvConfig(string tier, int peakNits, bool isOwnerRig = false, string? preferredAudioLang = null, string? preferredSubLang = null)
    {
        int clampedNits = Math.Clamp(peakNits > 0 ? peakNits : 400, 250, 2000);
        string t = SelectMpvQualityTier(0, false, tier);
        string alangLine = CinemaAndSystemService.BuildMpvLangLine(preferredAudioLang, "en");
        string slangLine = CinemaAndSystemService.BuildMpvLangLine(preferredSubLang, "en");

        string langBlock = $"alang={alangLine}\nslang={slangLine}\n";

        if (t == "ultra")
        {
            return $@"# Ultimate Control Center — Hardware-Matched mpv Config (Tier: Ultra Neural 4K HDR)
vo=gpu-next
gpu-api=d3d11
d3d11-flip=no
profile=high-quality
fbo-format=rgba16f
hwdec=auto-copy-safe
target-colorspace-hint=auto
target-peak={clampedNits}
inverse-tone-mapping=no
target-prim=auto
target-trc=auto
hdr-compute-peak=yes
tone-mapping=bt.2446a
gamut-mapping-mode=perceptual
dither-depth=auto
dither=fruit
scale=ewa_lanczossharp
cscale=ewa_lanczos
dscale=mitchell
correct-downscaling=yes
linear-downscaling=no
sigmoid-upscaling=yes
glsl-shaders=""~~/shaders/FSRCNNX_x2_16-0-4-1.glsl;~~/shaders/KrigBilateral.glsl;~~/shaders/SSimDownscaler.glsl""
deband=yes
deband-iterations=2
deband-threshold=35
deband-range=16
deband-grain=12
fullscreen=yes
idle=no
keep-open=yes
video-sync=audio
interpolation=no
save-position-on-quit=yes
resume-playback=yes
write-filename-in-watch-later-config=yes
" + langBlock;
        }
        if (t == "balanced")
        {
            return $@"# Ultimate Control Center — Hardware-Matched mpv Config (Tier: Balanced 6-9 GB GPU Quality)
vo=gpu-next
gpu-api=d3d11
d3d11-flip=no
profile=high-quality
hwdec=auto-safe
target-colorspace-hint=auto
target-peak={clampedNits}
hdr-compute-peak=yes
tone-mapping=bt.2446a
dither-depth=auto
scale=spline36
cscale=spline36
dscale=mitchell
glsl-shaders=""~~/shaders/KrigBilateral.glsl""
deband=yes
deband-iterations=1
fullscreen=yes
idle=no
keep-open=yes
video-sync=audio
interpolation=no
save-position-on-quit=yes
resume-playback=yes
write-filename-in-watch-later-config=yes
" + langBlock;
        }
        return $@"# Ultimate Control Center — Hardware-Matched mpv Config (Tier: Smooth Laptop / iGPU Zero-Drop)
vo=gpu-next
gpu-api=d3d11
d3d11-flip=no
profile=fast
hwdec=d3d11va
target-colorspace-hint=auto
target-peak={clampedNits}
tone-mapping=bt.2446a
scale=spline36
fullscreen=yes
idle=no
keep-open=yes
video-sync=audio
interpolation=no
save-position-on-quit=yes
resume-playback=yes
write-filename-in-watch-later-config=yes
" + langBlock;
    }

    private static string? FirstFile(params string?[] paths) =>
        paths.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));

    private static string? FindWinGetPkgExe(string pkgPattern, string exeName)
    {
        try
        {
            string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string link = Path.Combine(lad, @"Microsoft\WinGet\Links", exeName);
            if (File.Exists(link)) return link;
            string root = Path.Combine(lad, @"Microsoft\WinGet\Packages");
            if (!Directory.Exists(root)) return null;
            foreach (var dir in Directory.GetDirectories(root, pkgPattern))
            {
                var found = Directory.EnumerateFiles(dir, exeName, SearchOption.AllDirectories).FirstOrDefault();
                if (found != null) return found;
            }
        }
        catch { }
        return null;
    }

    private static string? FindInUninstallRegistry(string displayNameRegex, params string[] exeNames)
    {
        var rx = new Regex(displayNameRegex);
        var roots = new (RegistryKey Hive, string Sub)[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        };
        foreach (var (hive, sub) in roots)
        {
            try
            {
                using var rk = hive.OpenSubKey(sub);
                if (rk == null) continue;
                foreach (string name in rk.GetSubKeyNames())
                {
                    try
                    {
                        using var sk = rk.OpenSubKey(name);
                        if (sk == null) continue;
                        string dn = (sk.GetValue("DisplayName") as string ?? "").Trim();
                        if (!rx.IsMatch(dn)) continue;

                        string il = (sk.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                        if (!string.IsNullOrEmpty(il) && Directory.Exists(il))
                        {
                            foreach (var exe in exeNames)
                            {
                                string cand = Path.Combine(il, exe);
                                if (File.Exists(cand)) return cand;
                            }
                        }

                        string di = (sk.GetValue("DisplayIcon") as string ?? "").Trim();
                        if (di.StartsWith('"'))
                        {
                            int end = di.IndexOf('"', 1);
                            if (end > 1) di = di[1..end];
                        }
                        else
                        {
                            int comma = di.IndexOf(',');
                            if (comma > 0) di = di[..comma];
                        }
                        di = di.Trim();
                        if (di.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                            && !di.Contains("unins", StringComparison.OrdinalIgnoreCase)
                            && File.Exists(di))
                        {
                            return di;
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
        return null;
    }

    private List<Def> BuildDefs()
    {
        var defs = BuildBuiltInDefs();
        try
        {
            var customList = _userCustom?.GetRawStateSnapshot().CustomCompanions;
            if (customList != null)
            {
                foreach (var c in customList.Where(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Name)))
                {
                    string id = string.IsNullOrWhiteSpace(c.Id) ? "cmp_" + c.Name.ToLowerInvariant().Replace(' ', '_') : c.Id;
                    if (defs.Any(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
                    string? wgId = string.IsNullOrWhiteSpace(c.WingetId) ? null : c.WingetId.Trim();
                    string? dlUrl = string.IsNullOrWhiteSpace(c.DownloadUrl) ? null : c.DownloadUrl.Trim();
                    string method = !string.IsNullOrEmpty(wgId) ? "winget" : (!string.IsNullOrEmpty(dlUrl) ? "direct_installer" : "winget");
                    string url = dlUrl ?? "https://github.com/";
                    string exeTarget = (c.ExePath ?? "").Trim().Trim('"');
                    string exeLeaf = string.IsNullOrEmpty(exeTarget) ? "" : Path.GetFileName(exeTarget);
                    defs.Add(new Def(
                        id,
                        c.Name.Trim(),
                        string.IsNullOrWhiteSpace(c.Category) ? "Custom" : c.Category.Trim(),
                        string.IsNullOrWhiteSpace(c.Description) ? "User-defined custom companion utility" : c.Description.Trim(),
                        wgId,
                        method,
                        null,
                        null,
                        dlUrl,
                        null,
                        url,
                        false,
                        () => FirstFile(
                            exeTarget,
                            !string.IsNullOrEmpty(exeLeaf) ? PcProfileManager.FindOnLivePath(exeLeaf) : null)));
                }
            }
        }
        catch { }
        return defs;
    }

    private static string? FindEmbeddableLemonadeExe()
    {
        try
        {
            var roots = new List<string>();
            if (!string.IsNullOrWhiteSpace(ProcessRunner.WorkspaceDir) && Directory.Exists(ProcessRunner.WorkspaceDir))
                roots.Add(ProcessRunner.WorkspaceDir);
            string localAi = Path.Combine(PcProfileManager.Current.GameToolsDir, "LocalAI");
            if (Directory.Exists(localAi)) roots.Add(localAi);

            foreach (var root in roots)
            {
                // Check direct sub-projects containing .lemonade-runtime\bin\lemonade-embeddable-*\lemond.exe or lemonade.exe
                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    string rtBin = Path.Combine(sub, ".lemonade-runtime", "bin");
                    if (!Directory.Exists(rtBin)) continue;
                    foreach (var emb in Directory.EnumerateDirectories(rtBin, "lemonade*"))
                    {
                        foreach (var exe in new[] { "lemond.exe", "lemonade-server.exe", "lemonade.exe" })
                        {
                            string cand = Path.Combine(emb, exe);
                            if (File.Exists(cand)) return cand;
                        }
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static List<Def> BuildBuiltInDefs()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string ad = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string gt = PcProfileManager.Current.GameToolsDir;

        return new List<Def>
        {
            new("7zip", "7-Zip", "Core", "Fast game archive extraction (.7z, .zip, .rar)", "7zip.7zip", "winget", null, null, null, null,
                "https://www.7-zip.org/", false,
                () => FirstFile(
                    Path.Combine(pf, @"7-Zip\7zFM.exe"),
                    Path.Combine(pf86, @"7-Zip\7zFM.exe"),
                    Path.Combine(pf, @"7-Zip\7z.exe"),
                    Path.Combine(gt, @"tools\7z\7zFM.exe"),
                    Path.Combine(gt, @"tools\7z\7z.exe"),
                    PcProfileManager.Current.HydraSevenZipExe,
                    FindWinGetPkgExe("7zip.7zip*", "7z.exe"),
                    PcProfileManager.FindOnLivePath("7z.exe"))),

            new("ffmpeg", "FFmpeg", "Core", "Media probing, subtitle extraction & HDR screenshots", "Gyan.FFmpeg", "winget", null, null, null, null,
                "https://ffmpeg.org/", true,
                () => FirstFile(
                    PcProfileManager.Current.FfmpegExe,
                    FindWinGetPkgExe("Gyan.FFmpeg*", "ffmpeg.exe"),
                    Path.Combine(gt, @"tools\ffmpeg\bin\ffmpeg.exe"),
                    PcProfileManager.FindOnLivePath("ffmpeg.exe"))),

            new("ytdlp", "yt-dlp", "Core", "4K HDR trailer streaming & YouTube downloads", "yt-dlp.yt-dlp", "winget", null, null, null, null,
                "https://github.com/yt-dlp/yt-dlp", true,
                () => FirstFile(
                    PcProfileManager.Current.YtDlpExe,
                    FindWinGetPkgExe("yt-dlp.yt-dlp*", "yt-dlp.exe"),
                    Path.Combine(gt, @"tools\yt-dlp\yt-dlp.exe"),
                    PcProfileManager.FindOnLivePath("yt-dlp.exe"))),

            new("qbittorrent", "qBittorrent", "Core", "Open-source BitTorrent client (optional local WebUI progress monitor)", "qBittorrent.qBittorrent", "winget", null, null, null, null,
                "https://www.qbittorrent.org/", false,
                () => FirstFile(
                    Path.Combine(pf, @"qBittorrent\qbittorrent.exe"),
                    Path.Combine(pf86, @"qBittorrent\qbittorrent.exe"),
                    FindInUninstallRegistry(@"(?i)^qBittorrent", "qbittorrent.exe"))),

            new("rtss", "RivaTuner Statistics Server (RTSS)", "Gaming & Perf", "Rock-solid VRR FPS caps & frame-time graphs", "Guru3D.RTSS", "winget", null, null, null, null,
                "https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download/", false,
                () => FirstFile(
                    Path.Combine(pf86, @"RivaTuner Statistics Server\RTSS.exe"),
                    Path.Combine(pf, @"RivaTuner Statistics Server\RTSS.exe"),
                    FindInUninstallRegistry(@"(?i)RivaTuner Statistics Server", "RTSS.exe"))),

            new("hwinfo", "HWiNFO64", "Gaming & Perf", "Optional CPU die temp (Tctl/Tdie), motherboard VRM/+12V & WHEA Shared Memory sensors", "REALiX.HWiNFO", "winget", null, null, null, null,
                "https://www.hwinfo.com/download/", false,
                () => FirstFile(
                    Path.Combine(pf, @"HWiNFO64\HWiNFO64.exe"),
                    Path.Combine(pf86, @"HWiNFO64\HWiNFO64.exe"),
                    FindWinGetPkgExe("REALiX.HWiNFO*", "HWiNFO64.exe"),
                    FindInUninstallRegistry(@"(?i)HWiNFO", "HWiNFO64.exe"))),

            new("capframex", "CapFrameX", "Gaming & Perf", "Avg / 1% low / 0.1% low stutter benchmarking", "CXWorld.CapFrameX", "winget", null, null, null, null,
                "https://www.capframex.com/", false,
                () => FirstFile(
                    Path.Combine(pf86, @"CapFrameX\CapFrameX.exe"),
                    Path.Combine(pf, @"CapFrameX\CapFrameX.exe"),
                    Path.Combine(gt, @"CapFrameX\CapFrameX.exe"),
                    FindWinGetPkgExe("CXWorld.CapFrameX*", "CapFrameX.exe"),
                    FindInUninstallRegistry(@"(?i)^CapFrameX", "CapFrameX.exe"))),

            new("specialk", "Special K", "Gaming & Perf", "16-bit HDR promotion & frame pacing", "SpecialK.SpecialK", "winget", null, null, null, null,
                "https://www.special-k.info/", false,
                () => FirstFile(
                    Path.Combine(lad, @"Programs\Special K\SKIF.exe"),
                    Path.Combine(lad, @"Programs\Special K\SpecialK64.dll"),
                    Path.Combine(gt, @"tools\SpecialK\SpecialK64.dll"),
                    Path.Combine(docs, @"My Mods\SpecialK\SKIF.exe"),
                    FindWinGetPkgExe("SpecialK.SpecialK*", "SKIF.exe"),
                    FindInUninstallRegistry(@"(?i)^Special K", "SKIF.exe"))),

            new("renodx_kit", "RenoDX + ReShade Native HDR Kit", "Gaming & Perf", "1-click portable ReShade Addon + RenoDX Unity/Unreal 16-bit HDR injectors", null, "renodx_bundle", null, null, null, @"tools\RenoDX",
                "https://github.com/clshortfuse/renodx", true,
                () => FirstFile(
                    Path.Combine(gt, @"tools\RenoDX\ReShade64.dll"),
                    Path.Combine(gt, @"tools\RenoDX\renodx-unrealengine.addon64"),
                    Path.Combine(gt, @"ReShadeAddons\ReShade64.dll"))),

            new("legendary", "Legendary (Epic Games CLI)", "Gaming & Perf", "Headless Epic Games Store updater, DLC scanner & zero-launcher runner", "derrod.legendary", "winget", null, null, null, null,
                "https://github.com/legendary-gl/legendary", true,
                () => FirstFile(
                    Path.Combine(gt, @"tools\legendary\legendary.exe"),
                    FindWinGetPkgExe("derrod.legendary*", "legendary.exe"),
                    PcProfileManager.FindOnLivePath("legendary.exe"))),

            new("heroic", "Heroic Games Launcher", "Gaming & Perf", "Open-source Epic, GOG & Amazon Games launcher (auto-detected by UCC)", "HeroicGamesLauncher.HeroicGamesLauncher", "winget", null, null, null, null,
                "https://heroicgameslauncher.com/", false,
                () => FirstFile(
                    Path.Combine(lad, @"Programs\heroic\Heroic.exe"),
                    Path.Combine(pf, @"Heroic\Heroic.exe"),
                    FindInUninstallRegistry(@"(?i)^Heroic", "Heroic.exe"))),

            new("tailscale", "Tailscale (Friends P2P Mesh)", "Friends & Multiplayer", "Zero-config private mesh VPN for Watch Parties & DRM-Free Co-Op over the internet (no router port forwarding)", "Tailscale.Tailscale", "winget", null, null, null, null,
                "https://tailscale.com/download/windows", false,
                () => FirstFile(
                    Path.Combine(pf, @"Tailscale\tailscale-ipn.exe"),
                    Path.Combine(pf, @"Tailscale\tailscale.exe"),
                    FindInUninstallRegistry(@"(?i)^Tailscale", "tailscale-ipn.exe", "tailscale.exe"),
                    PcProfileManager.FindOnLivePath("tailscale.exe"))),

            new("ludusavi", "Ludusavi", "Gaming & Perf", "Automated game save backup & restore vault", "mtkennerly.ludusavi", "winget", null, null, null, null,
                "https://github.com/mtkennerly/ludusavi", false,
                () => FirstFile(
                    Path.Combine(lad, @"Programs\ludusavi\ludusavi.exe"),
                    Path.Combine(pf, @"ludusavi\ludusavi.exe"),
                    Path.Combine(gt, @"Ludusavi\ludusavi.exe"),
                    FindWinGetPkgExe("mtkennerly.ludusavi*", "ludusavi.exe"),
                    PcProfileManager.FindOnLivePath("ludusavi.exe"))),

            new("vortex", "Vortex Mod Manager", "Gaming & Perf", "NexusMods manager & load order tool", "NexusMods.Vortex", "winget", null, null, null, null,
                "https://www.nexusmods.com/about/vortex/", false,
                () => FirstFile(
                    Path.Combine(pf, @"Black Tree Gaming Ltd\Vortex\Vortex.exe"),
                    Path.Combine(pf86, @"Black Tree Gaming Ltd\Vortex\Vortex.exe"),
                    FindInUninstallRegistry(@"(?i)^Vortex$", "Vortex.exe"))),

            new("hydra", "Hydra Launcher", "Gaming & Perf", "24-source game catalogue & downloads", "HydraLauncher.Hydra", "winget", null, null, null, null,
                "https://github.com/hydralauncher/hydra/releases", false,
                () => FirstFile(
                    PcProfileManager.Current.HydraExe,
                    Path.Combine(lad, @"Programs\Hydra Neo\Hydra Neo.exe"),
                    Path.Combine(lad, @"Programs\Hydra\Hydra.exe"),
                    Path.Combine(lad, @"Programs\hydralauncher\Hydra.exe"),
                    FindWinGetPkgExe("HydraLauncher.Hydra*", "Hydra.exe"),
                    FindInUninstallRegistry(@"(?i)^Hydra", "Hydra Neo.exe", "Hydra.exe"))),

            new("eqapo", "Equalizer APO", "Audio & Co-Op", "System-wide parametric EQ & RNNoise mic processing", null, "direct_installer", null, null,
                "https://sourceforge.net/projects/equalizerapo/files/latest/download", null,
                "https://sourceforge.net/projects/equalizerapo/", false,
                () => FirstFile(
                    Path.Combine(pf, @"EqualizerAPO\Editor.exe"),
                    FindInUninstallRegistry(@"(?i)^Equalizer APO", "Editor.exe"))),

            new("hesuvi", "HeSuVi (7.1 Surround)", "Audio & Co-Op", "Binaural 7.1 headphone surround for Equalizer APO", null, "direct_installer", null, null,
                "https://sourceforge.net/projects/hesuvi/files/latest/download", null,
                "https://sourceforge.net/projects/hesuvi/", false,
                () => FirstFile(
                    Path.Combine(pf, @"EqualizerAPO\config\HeSuVi\HeSuVi.exe"))),

            new("voicemeeter", "VB-Audio Voicemeeter", "Audio & Co-Op", "Virtual audio mixer & virtual mic cable for multi-mic Discord/OBS mixing", "VB-Audio.Voicemeeter", "winget", null, null, null, null,
                "https://vb-audio.com/Voicemeeter/", false,
                () => FirstFile(
                    Path.Combine(pf86, @"VB\Voicemeeter\voicemeeter.exe"),
                    Path.Combine(pf86, @"VB\Voicemeeter\voicemeeterpro.exe"),
                    Path.Combine(pf, @"VB\Voicemeeter\voicemeeter.exe"),
                    FindInUninstallRegistry(@"(?i)Voicemeeter", "voicemeeter.exe"))),

            new("ds4windows", "DS4Windows", "Audio & Co-Op", "PlayStation DualSense / Switch Pro controller bridge (active GPL-3.0 fork)", null, "github_zip",
                "Pav-Osmolski/DS4Windows", @"(?i)^DS4Windows.*x64\.zip$", null, "DS4Windows",
                "https://github.com/Pav-Osmolski/DS4Windows/releases", false,
                () => FirstFile(
                    Path.Combine(gt, @"DS4Windows\DS4Windows.exe"),
                    Path.Combine(gt, @"DS4Windows\DS4Windows\DS4Windows.exe"),
                    Path.Combine(ad, @"DS4Windows\DS4Windows.exe"))),

            new("hidhide", "Nefarius HidHide", "Audio & Co-Op", "Cloaks gamepads during Sim Racing or wheels/pedals/shifters during action games (stops spinning cameras & double-input)", "Nefarius.HidHide", "winget", null, null, null, null,
                "https://github.com/nefarius/HidHide/releases", false,
                () => FirstFile(
                    Path.Combine(pf, @"Nefarius Software Solutions\HidHide\x64\HidHideClient.exe"),
                    Path.Combine(pf, @"Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe"),
                    FindInUninstallRegistry(@"(?i)HidHide", "HidHideClient.exe"))),

            new("nucleus", "Nucleus Co-Op", "Friends & Multiplayer", "Split-screen & dual-monitor local co-op engine", null, "github_zip",
                "SplitScreen-Me/splitscreenme-nucleus", @"(?i)NucleusApp.*\.zip$", null, "NucleusCoop",
                "https://github.com/SplitScreen-Me/splitscreenme-nucleus/releases", false,
                () => FirstFile(
                    Path.Combine(gt, @"NucleusCoop\NucleusCoop.exe"),
                    !string.IsNullOrWhiteSpace(PcProfileManager.Current.NucleusCoopDir) ? Path.Combine(PcProfileManager.Current.NucleusCoopDir, "NucleusCoop.exe") : null,
                    UniversalPlatformResolver.ResolveToolExe("nucleus"))),

            new("openrgb", "OpenRGB", "Audio & Co-Op", "Open-source cross-brand keyboard & desk RGB", "OpenRGB.OpenRGB", "winget", null, null, null, null,
                "https://openrgb.org/", false,
                () => FirstFile(
                    Path.Combine(pf, @"OpenRGB\OpenRGB.exe"),
                    Path.Combine(lad, @"Programs\OpenRGB\OpenRGB.exe"),
                    Path.Combine(gt, @"OpenRGB\OpenRGB.exe"),
                    FindWinGetPkgExe("OpenRGB.OpenRGB*", "OpenRGB.exe"),
                    FindInUninstallRegistry(@"(?i)^OpenRGB", "OpenRGB.exe"))),

            new("mpchc", "MPC-HC (64-bit)", "Cinema & Music", "HDR passthrough video player with madVR/MPC-VR", "clsid2.mpc-hc", "winget", null, null, null, null,
                "https://github.com/clsid2/mpc-hc/releases", false,
                () => FirstFile(
                    Path.Combine(pf, @"MPC-HC\mpc-hc64.exe"),
                    Path.Combine(pf86, @"K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe"),
                    Path.Combine(pf, @"K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe"),
                    FindInUninstallRegistry(@"(?i)MPC-HC", "mpc-hc64.exe"))),

            new("mpv", "mpv Player", "Cinema & Music", "Lightweight shader-driven 4K HDR player", "shinchiro.mpv", "winget", null, null, null, null,
                "https://mpv.io/", false,
                () => FirstFile(
                    PcProfileManager.Current.MpvExe,
                    Path.Combine(pf, @"MPV Player\mpv.exe"),
                    Path.Combine(pf, @"mpv\mpv.exe"),
                    Path.Combine(gt, @"tools\mpv\mpv.exe"),
                    FindWinGetPkgExe("shinchiro.mpv*", "mpv.exe"),
                    PcProfileManager.FindOnLivePath("mpv.exe"))),

            new("vlc", "VLC Media Player", "Cinema & Music", "Universal backup media player", "VideoLAN.VLC", "winget", null, null, null, null,
                "https://www.videolan.org/", false,
                () => FirstFile(
                    PcProfileManager.Current.VlcExe,
                    Path.Combine(pf, @"VideoLAN\VLC\vlc.exe"),
                    Path.Combine(pf86, @"VideoLAN\VLC\vlc.exe"),
                    FindInUninstallRegistry(@"(?i)^VLC media player", "vlc.exe"))),

            new("kodi", "Kodi", "Cinema & Music", "10-foot living-room couch cinema frontend", "XBMCFoundation.Kodi", "winget", null, null, null, null,
                "https://kodi.tv/", false,
                () => FirstFile(
                    Path.Combine(pf, @"Kodi\kodi.exe"),
                    Path.Combine(gt, @"Kodi\kodi.exe"),
                    FindInUninstallRegistry(@"(?i)^Kodi$", "kodi.exe"))),

            new("jellyfin", "Jellyfin Server", "Cinema & Music", "Local home-network film streaming server", "Jellyfin.Server", "winget", null, null, null, null,
                "https://jellyfin.org/", false,
                () => FirstFile(
                    Path.Combine(pf, @"Jellyfin\Server\jellyfin.exe"),
                    Path.Combine(gt, @"JellyfinServer\jellyfin\jellyfin.exe"),
                    Path.Combine(gt, @"JellyfinServer\jellyfin.exe"),
                    FindInUninstallRegistry(@"(?i)^Jellyfin Server", "jellyfin.exe"))),

            new("qobuz", "Qobuz Desktop", "Cinema & Music", "24-bit Hi-Res FLAC streaming client", "Qobuz.Qobuz", "winget", null, null, null, null,
                "https://www.qobuz.com/applications", false,
                () => FirstFile(
                    Path.Combine(lad, @"Qobuz\Qobuz.exe"),
                    Path.Combine(pf, @"Qobuz\Qobuz.exe"),
                    FindInUninstallRegistry(@"(?i)^Qobuz", "Qobuz.exe"))),

            new("audio_analyzer", "Audio Analyzer (BPM / Key / Mood)", "Cinema & Music",
                "Local Python librosa sidecar for BPM, musical key, energy & mood filters (Windows-native alternative to Essentia)",
                "Python.Python.3.12", "pip_venv", null, null, null, null,
                "https://librosa.org/", true,
                () =>
                {
                    string vp = Path.Combine(gt, @"tools\audio-analyzer-venv\Scripts\python.exe");
                    string mk = Path.Combine(gt, @"tools\audio-analyzer-venv\.ucc_ready");
                    return (File.Exists(vp) && File.Exists(mk)) ? vp : null;
                }),

            new("lgtv", "LGTV Companion", "Displays", "LG webOS TV Wake-on-LAN & WebSocket power/picture control", "JPersson77.LGTVCompanion", "winget", null, null, null, null,
                "https://github.com/JPersson77/LGTVCompanion", false,
                () => FirstFile(
                    Path.Combine(pf, @"LGTV Companion\LGTV Companion.exe"),
                    PcProfileManager.Current.LgTvCliExe,
                    FindInUninstallRegistry(@"(?i)^LGTV Companion", "LGTV Companion.exe"))),

            new("llamacpp", "llama.cpp Vulkan (Local AI)", "AI & Smart Hub",
                "Local GPU AI runtime (Vulkan for AMD/Intel/NVIDIA) powering the AI Assistant & Fix Summarizer — 0 MB idle VRAM",
                null, "github_zip", "ggml-org/llama.cpp", @"(?i)bin-win-vulkan-x64\.zip$", null, @"LocalAI\llama-vulkan",
                "https://github.com/ggml-org/llama.cpp/releases", true,
                () => FirstFile(
                    Path.Combine(gt, @"LocalAI\llama-vulkan\llama-server.exe"),
                    Path.Combine(gt, @"LocalAI\llama-cuda\llama-server.exe"),
                    Path.Combine(gt, @"LocalAI\llama-cpu\llama-server.exe"),
                    Path.Combine(docs, @"LocalAI\llama-vulkan\llama-server.exe"),
                    Path.Combine(docs, @"LocalAI\llama-cuda\llama-server.exe"))),

            new("lemonade_server", "AMD Lemonade Server (High-Speed Local AI)", "AI & Smart Hub",
                "AMD Lemonade OpenAI-compatible server with multi-slot parallel serving & 98.7% KV-cache reuse for Radeon/Ryzen AI (auto-falls back to llama.cpp)",
                null, "direct_installer", "lemonade-sdk/lemonade", @"(?i)lemonade.*server.*installer.*\.exe$", null, @"LocalAI\lemonade",
                "https://lemonade-server.ai/", false,
                () => FirstFile(
                    Path.Combine(lad, @"lemonade_server\bin\lemonade-server.exe"),
                    Path.Combine(lad, @"Programs\lemonade-server\lemonade-server.exe"),
                    Path.Combine(pf, @"Lemonade\lemonade-server.exe"),
                    Path.Combine(gt, @"LocalAI\lemonade\lemonade-server.exe"),
                    Path.Combine(gt, @"LocalAI\lemonade\lemond.exe"),
                    Path.Combine(gt, @"LocalAI\lemonade\lemonade.exe"),
                    FindEmbeddableLemonadeExe(),
                    PcProfileManager.FindOnLivePath("lemonade-server.exe"),
                    PcProfileManager.FindOnLivePath("lemond.exe"),
                    FindInUninstallRegistry(@"(?i)Lemonade", "lemonade-server.exe"))),

            new("whisper_cpp", "whisper.cpp (Offline Voice STT)", "AI & Smart Hub",
                "100% offline local speech-to-text engine for Hands-Free Couch Voice Copilot (auto-falls back to Windows Speech Recognition)",
                null, "github_zip", "ggml-org/whisper.cpp", @"(?i)whisper-(?:vulkan-bin|blas-bin|bin)-x64\.zip$", null, @"LocalAI\whisper-cpp",
                "https://github.com/ggml-org/whisper.cpp/releases", true,
                () => FirstFile(
                    Path.Combine(gt, @"LocalAI\whisper-cpp\whisper-cli.exe"),
                    Path.Combine(gt, @"LocalAI\whisper-cpp\whisper-server.exe"),
                    Path.Combine(gt, @"LocalAI\whisper-cpp\Release\whisper-cli.exe"),
                    Path.Combine(gt, @"LocalAI\whisper-cpp\Release\whisper-server.exe"),
                    Path.Combine(gt, @"LocalAI\whisper-cpp\bin\whisper-cli.exe"),
                    Path.Combine(gt, @"LocalAI\whisper-cpp\bin\whisper-server.exe"),
                    Path.Combine(gt, @"LocalAI\whisper-cpp\main.exe")))
        };
    }

    // =========================================================================
    // CURATED 1-CLICK STARTER PACKS (FRIENDS & NEW PC ONBOARDING)
    // =========================================================================
    public sealed record StarterPackDef(string Id, string Name, string Badge, string Description, string[] ToolIds);

    public static readonly StarterPackDef[] StarterPacks =
    {
        new("essentials", "Essential Friend Pack (Recommended)", "Core 6 + Auto-Config",
            "Installs 7-Zip, FFmpeg, yt-dlp, mpv (+ 4K HDR shaders & mpv.conf), RTSS (auto-started) & llama.cpp Vulkan AI — ready in 1 click!",
            new[] { "7zip", "ffmpeg", "ytdlp", "mpv", "rtss", "llamacpp" }),
        new("friends", "Play & Watch With Friends Pack", "Co-Op & Watch Party",
            "Installs Tailscale (zero-router-setup internet P2P room), Nucleus Co-Op (split-screen) & qBittorrent (auto-configured WebUI + Zero-Seed).",
            new[] { "tailscale", "nucleus", "qbittorrent" }),
        new("sim_controllers", "Sim-Rig, Controllers & RGB Pack", "Wheels, Pads & LEDs",
            "Installs Nefarius HidHide (stops spinning cameras & double-input), DS4Windows (DualSense/Switch Pro) & OpenRGB (cross-brand lighting).",
            new[] { "hidhide", "ds4windows", "openrgb" }),
        new("audiophile_hdr", "Audiophile, HDR Mods & Save Vault", "Pro Audio & 16-bit HDR",
            "Installs Equalizer APO, HeSuVi 7.1, RenoDX + ReShade Native HDR Kit, Special K & Ludusavi automated Save Vault.",
            new[] { "eqapo", "hesuvi", "renodx_kit", "specialk", "ludusavi" })
    };

    /// <summary>
    /// Resolves matching GitHub release assets from EITHER a single release object (/releases/latest)
    /// OR a release list array (/releases?per_page=15). Prevents failures when a repo's 'latest' tag is
    /// a tiny metadata tag (e.g. ggml-org/llama.cpp v1.2.0 nightly-tag.txt while binaries live on b13xxx tags).
    /// </summary>
    public static List<(string Tag, string AssetName, string DownloadUrl)> FindMatchingAssetsInReleasesJson(string json, string assetPattern)
    {
        var matches = new List<(string Tag, string AssetName, string DownloadUrl)>();
        if (string.IsNullOrWhiteSpace(json)) return matches;
        var rx = new Regex(string.IsNullOrWhiteSpace(assetPattern) ? @"(?i)\.zip$" : assetPattern);

        using var doc = JsonDocument.Parse(json);
        IEnumerable<JsonElement> releases = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray().ToList()
            : new List<JsonElement> { doc.RootElement };

        foreach (var rel in releases)
        {
            if (rel.ValueKind != JsonValueKind.Object) continue;
            if (rel.TryGetProperty("draft", out var dr) && dr.ValueKind == JsonValueKind.True) continue;
            string tag = rel.TryGetProperty("tag_name", out var tEl) ? (tEl.GetString() ?? "latest") : "latest";
            if (!rel.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;

            var relHits = new List<(string Tag, string AssetName, string DownloadUrl)>();
            foreach (var a in assets.EnumerateArray())
            {
                string name = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                string url = a.TryGetProperty("browser_download_url", out var uEl) ? (uEl.GetString() ?? "") : "";
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;
                if (rx.IsMatch(name))
                    relHits.Add((tag, name, url));
            }
            if (relHits.Count > 0)
                return relHits; // Return all matching assets from the newest release that actually carries them!
        }
        return matches;
    }

    private static string? FindWingetExe()
    {
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
        if (File.Exists(local)) return local;
        return PcProfileManager.FindOnLivePath("winget.exe");
    }

    private void AddLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        string clean = Regex.Replace(line, @"[\r\x00-\x08\x0B\x0C\x0E-\x1F]", "").Trim();
        if (clean.Length == 0) return;
        lock (_jobLock)
        {
            _logs.Add($"[{DateTime.Now:HH:mm:ss}] {clean}");
            if (_logs.Count > 120) _logs.RemoveRange(0, _logs.Count - 120);
        }
    }

    private readonly Lock _readinessCacheLock = new();
    private List<CompanionToolInfo>? _cachedCompanionItems;
    private bool? _cachedWingetAvail;
    private int _cachedBundledScriptsCount;
    private DateTime _cachedCompanionsUtc = DateTime.MinValue;
    private Dictionary<string, (string InstalledVer, string AvailableVer)>? _cachedWingetUpgrades;
    private DateTime _cachedWingetUpgradesUtc = DateTime.MinValue;
    private object? _cachedReadinessReport;
    private DateTime _cachedReadinessUtc = DateTime.MinValue;
    private int _bgReadinessRunning;

    public void InvalidateReadinessCache()
    {
        lock (_readinessCacheLock)
        {
            _cachedCompanionItems = null;
            _cachedCompanionsUtc = DateTime.MinValue;
            _cachedWingetUpgrades = null;
            _cachedWingetUpgradesUtc = DateTime.MinValue;
            _cachedReadinessReport = null;
            _cachedReadinessUtc = DateTime.MinValue;
        }
    }

    internal static Dictionary<string, (string InstalledVer, string AvailableVer)> ParseWingetUpgradeMapByKnownIds(string rawOutput, IEnumerable<string> knownWingetIds)
    {
        var result = new Dictionary<string, (string InstalledVer, string AvailableVer)>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rawOutput)) return result;

        var idList = knownWingetIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (idList.Count == 0) return result;

        foreach (var rawLine in rawOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length < 10) continue;
            foreach (var wid in idList)
            {
                int idx = line.IndexOf(wid, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;
                // Ensure exact token boundary around WingetId
                bool leftOk = idx == 0 || char.IsWhiteSpace(line[idx - 1]);
                int afterIdx = idx + wid.Length;
                bool rightOk = afterIdx < line.Length && char.IsWhiteSpace(line[afterIdx]);
                if (!leftOk || !rightOk) continue;

                string tail = line[afterIdx..].Trim();
                // Tail has: <InstalledVersion (may contain spaces/parens)> <AvailableVersion> [winget|msstore]
                var tokens = tail.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length < 2) continue;

                int availIdx = tokens.Length - 1;
                if (tokens[^1].Equals("winget", StringComparison.OrdinalIgnoreCase) ||
                    tokens[^1].Equals("msstore", StringComparison.OrdinalIgnoreCase))
                {
                    availIdx = tokens.Length - 2;
                }
                if (availIdx < 1) continue;

                string availVer = tokens[availIdx].Trim();
                string instVer = string.Join(' ', tokens[..availIdx]).Trim().TrimStart('<', ' ');
                if (!string.IsNullOrWhiteSpace(availVer) && !string.Equals(instVer, availVer, StringComparison.OrdinalIgnoreCase))
                {
                    result[wid] = (instVer, availVer);
                }
                break;
            }
        }
        return result;
    }

    private Dictionary<string, (string InstalledVer, string AvailableVer)> QueryWingetUpgradesForCompanions(IEnumerable<string> wingetIds, bool forceRefresh)
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        lock (_readinessCacheLock)
        {
            if (!forceRefresh && _cachedWingetUpgrades != null && (DateTime.UtcNow - _cachedWingetUpgradesUtc).TotalMinutes < 3)
                return new Dictionary<string, (string, string)>(_cachedWingetUpgrades, StringComparer.OrdinalIgnoreCase);
        }

        string? wg = FindWingetExe();
        if (wg == null)
            return new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var psi = new ProcessStartInfo(wg, "upgrade --accept-source-agreements --disable-interactivity")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(12000);
                var parsed = ParseWingetUpgradeMapByKnownIds(stdout, wingetIds);
                lock (_readinessCacheLock)
                {
                    _cachedWingetUpgrades = parsed;
                    _cachedWingetUpgradesUtc = DateTime.UtcNow;
                }
                return parsed;
            }
        }
        catch { }
        return new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
    }

    private static string DetectInstalledExeVersion(Def d, string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return "";
        try
        {
            if (!string.IsNullOrWhiteSpace(d.TargetSubDir))
            {
                string tagFile = Path.Combine(PcProfileManager.Current.GameToolsDir, d.TargetSubDir, ".ucc_release_tag.txt");
                if (File.Exists(tagFile))
                {
                    string tag = File.ReadAllText(tagFile).Trim();
                    if (!string.IsNullOrEmpty(tag)) return tag;
                }
            }
            // For Python venvs (e.g. audio-analyzer-venv), read pyvenv.cfg 'version_info = 3.15.3' so exact Python 3.15 version displays accurately
            if (Path.GetFileName(exePath).Equals("python.exe", StringComparison.OrdinalIgnoreCase))
            {
                string? scriptsDir = Path.GetDirectoryName(exePath);
                string? venvRoot = !string.IsNullOrEmpty(scriptsDir) ? Path.GetDirectoryName(scriptsDir) : null;
                string cfgFile = !string.IsNullOrEmpty(venvRoot) ? Path.Combine(venvRoot, "pyvenv.cfg") : "";
                if (!string.IsNullOrEmpty(cfgFile) && File.Exists(cfgFile))
                {
                    foreach (var line in File.ReadLines(cfgFile))
                    {
                        if (line.StartsWith("version_info", StringComparison.OrdinalIgnoreCase)
                            || line.StartsWith("version", StringComparison.OrdinalIgnoreCase))
                        {
                            int eq = line.IndexOf('=');
                            if (eq > 0)
                            {
                                string pv = line[(eq + 1)..].Trim();
                                int dotCount = 0;
                                int cut = pv.Length;
                                for (int idx = 0; idx < pv.Length; idx++)
                                {
                                    if (pv[idx] == '.')
                                    {
                                        dotCount++;
                                        if (dotCount == 3) { cut = idx; break; }
                                    }
                                    else if (!char.IsDigit(pv[idx]))
                                    {
                                        cut = idx;
                                        break;
                                    }
                                }
                                string cleanPyVer = pv[..cut].Trim('.');
                                if (!string.IsNullOrEmpty(cleanPyVer)) return cleanPyVer;
                            }
                        }
                    }
                }
            }

            var fvi = FileVersionInfo.GetVersionInfo(exePath);
            string raw = !string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.ProductVersion : (fvi.FileVersion ?? "");
            if (!string.IsNullOrWhiteSpace(raw))
            {
                int plus = raw.IndexOf('+');
                if (plus > 0) raw = raw[..plus];
                int paren = raw.IndexOf('(');
                if (paren > 0) raw = raw[..paren];
                raw = raw.Trim();
                if (raw is not ("0.0.0.0" or "0, 0, 0, 0"))
                {
                    if (raw.Length > 24) raw = raw[..24].Trim();
                    return raw;
                }
            }

            // Fallback for MinGW/Qt6 binaries whose PE header embeds 0.0.0.0 (e.g. OpenRGB 1.1.0): read DisplayVersion from Windows Uninstall registry
            string regVer = TryReadRegistryDisplayVersion(d.Name);
            if (!string.IsNullOrEmpty(regVer))
                return regVer;
        }
        catch { }
        return "";
    }

    public object GetCompanionsState(bool forceRefresh = false)
    {
        List<CompanionToolInfo> items;
        bool wingetAvail;
        int bundledScriptsCount;

        if (forceRefresh) InvalidateReadinessCache();

        lock (_readinessCacheLock)
        {
            if (!forceRefresh && _cachedCompanionItems != null && (DateTime.UtcNow - _cachedCompanionsUtc).TotalSeconds < 60)
            {
                return new
                {
                    ok = true,
                    wingetAvailable = _cachedWingetAvail ?? false,
                    installedCount = _cachedCompanionItems.Count(i => i.Installed),
                    missingCount = _cachedCompanionItems.Count(i => !i.Installed),
                    updatesAvailableCount = _cachedCompanionItems.Count(i => i.Installed && i.UpdateAvailable),
                    needsConfigCount = _cachedCompanionItems.Count(i => i.Installed && !i.Configured),
                    totalCount = _cachedCompanionItems.Count,
                    bundledScriptsCount = _cachedBundledScriptsCount,
                    starterPacks = BuildStarterPacksStatus(_cachedCompanionItems),
                    items = _cachedCompanionItems,
                    job = GetJobStatusInternal()
                };
            }
        }

        var defs = BuildDefs();
        var wgUpgrades = QueryWingetUpgradesForCompanions(
            defs.Where(d => !string.IsNullOrWhiteSpace(d.WingetId)).Select(d => d.WingetId!),
            forceRefresh);

        items = defs.Select(d =>
        {
            string? exe = d.LocateExe();
            bool inst = !string.IsNullOrEmpty(exe);
            var (cfgOk, cfgStatus, cfgAct) = EvaluateToolConnectionStatus(d.Id, inst);
            string instVer = inst ? DetectInstalledExeVersion(d, exe) : "";
            string availVer = "";
            bool hasUpd = false;
            if (inst && !string.IsNullOrWhiteSpace(d.WingetId) && wgUpgrades.TryGetValue(d.WingetId, out var upg))
            {
                hasUpd = true;
                availVer = upg.AvailableVer;
                if (!string.IsNullOrWhiteSpace(upg.InstalledVer))
                    instVer = upg.InstalledVer;
            }
            else if (inst && d.Id.Equals("audio_analyzer", StringComparison.OrdinalIgnoreCase) && IsPythonVenvBelowTargetMinor(instVer, 3, 15))
            {
                hasUpd = true;
                availVer = "3.15 (In-Place Venv Rebuild)";
            }
            return new CompanionToolInfo
            {
                Id = d.Id,
                Name = d.Name,
                Category = d.Category,
                Description = d.Desc,
                WingetId = d.WingetId,
                InstallMethod = d.InstallMethod,
                OfficialUrl = d.Url,
                Installed = inst,
                IsCliOnly = d.IsCliOnly,
                ExePath = exe,
                InstalledVersion = instVer,
                AvailableVersion = availVer,
                UpdateAvailable = hasUpd,
                Configured = cfgOk,
                ConfigStatus = cfgStatus,
                ConfigAction = cfgAct
            };
        }).ToList();

        string bundledScriptsDir = Path.Combine(AppContext.BaseDirectory, "scripts");
        bundledScriptsCount = Directory.Exists(bundledScriptsDir) ? Directory.GetFiles(bundledScriptsDir, "*.ps1").Length : 0;
        wingetAvail = FindWingetExe() != null;

        lock (_readinessCacheLock)
        {
            _cachedCompanionItems = items;
            _cachedWingetAvail = wingetAvail;
            _cachedBundledScriptsCount = bundledScriptsCount;
            _cachedCompanionsUtc = DateTime.UtcNow;
        }

        return new
        {
            ok = true,
            wingetAvailable = wingetAvail,
            installedCount = items.Count(i => i.Installed),
            missingCount = items.Count(i => !i.Installed),
            updatesAvailableCount = items.Count(i => i.Installed && i.UpdateAvailable),
            needsConfigCount = items.Count(i => i.Installed && !i.Configured),
            totalCount = items.Count,
            bundledScriptsCount,
            starterPacks = BuildStarterPacksStatus(items),
            items,
            job = GetJobStatusInternal()
        };
    }

    private static List<object> BuildStarterPacksStatus(List<CompanionToolInfo> items)
    {
        var byId = items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
        return StarterPacks.Select(p =>
        {
            int installed = p.ToolIds.Count(id => byId.TryGetValue(id, out var it) && it.Installed);
            int missing = p.ToolIds.Length - installed;
            int needsCfg = p.ToolIds.Count(id => byId.TryGetValue(id, out var it) && it.Installed && !it.Configured);
            return (object)new
            {
                id = p.Id,
                name = p.Name,
                badge = p.Badge,
                description = p.Description,
                toolIds = p.ToolIds,
                installedCount = installed,
                missingCount = missing,
                needsConfigCount = needsCfg,
                totalCount = p.ToolIds.Length,
                allReady = missing == 0 && needsCfg == 0
            };
        }).ToList();
    }

    private static (bool Configured, string Status, string Action) EvaluateToolConnectionStatus(string id, bool installed)
    {
        if (!installed) return (false, "", "");
        switch (id.ToLowerInvariant())
        {
            case "mpv":
            {
                string mpvDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mpv");
                bool hasConf = File.Exists(Path.Combine(mpvDir, "mpv.conf"));
                bool hasFsrcnnx = File.Exists(Path.Combine(mpvDir, "shaders", "FSRCNNX_x2_16-0-4-1.glsl"));
                return (hasConf && hasFsrcnnx)
                    ? (true, "4K HDR Shaders Active ✓", "")
                    : (false, "Needs 4K HDR Auto-Config", "mpv");
            }
            case "qbittorrent":
            {
                var (webUi, noSeed) = DownloadsTrackerService.ReadQbitIniFlags();
                return (webUi && noSeed)
                    ? (true, "WebUI + Zero-Seed ✓", "")
                    : (false, "Needs WebUI + No-Seed", "qbittorrent");
            }
            case "rtss":
            {
                bool running = ActiveProcessSnapshotService.IsProcessRunning("RTSS");
                return running
                    ? (true, "Running in Tray ✓", "")
                    : (false, "Not Running (Click Start)", "rtss");
            }
            case "eqapo":
            {
                string apoDir = UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
                bool writable = false;
                if (Directory.Exists(apoDir))
                {
                    try { string p = Path.Combine(apoDir, ".ucc_p"); File.WriteAllText(p, "1"); File.Delete(p); writable = true; }
                    catch { writable = false; }
                }
                return writable
                    ? (true, "Zero-UAC Unlocked ✓", "")
                    : (false, "Write-Locked (Unlock Once)", "eqapo");
            }
            case "tailscale":
            {
                bool meshUp = false;
                try
                {
                    foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                        if (ni.GetIPProperties().UnicastAddresses.Any(u =>
                            u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                            && u.Address.ToString().StartsWith("100.")))
                        {
                            meshUp = true;
                            break;
                        }
                    }
                }
                catch { }
                return meshUp
                    ? (true, "Mesh Connected ✓", "")
                    : (false, "Sign In to Connect Friends", "tailscale");
            }
            case "ludusavi":
            {
                string cfg = ResolveCanonicalLudusaviConfigPath();
                string canonicalVault = ResolveCanonicalLudusaviVaultDir();
                bool linked = File.Exists(cfg);
                if (linked)
                {
                    try
                    {
                        string raw = File.ReadAllText(cfg);
                        string normVault = canonicalVault.Replace("\\", "/");
                        linked = raw.Contains(normVault, StringComparison.OrdinalIgnoreCase);
                    }
                    catch { }
                }
                return linked
                    ? (true, "Save Vault Linked ✓", "")
                    : (false, "Link Save Vault", "ludusavi");
            }
            case "lemonade_server":
            {
                var (alive, port) = ProbeLemonadeLoopbackPortFast();
                return alive
                    ? (true, $"Server Online (:{port}) ✓", "")
                    : (true, "On-Demand Ready ✓", "");
            }
            case "whisper_cpp":
            {
                string whisperRoot = Path.Combine(PcProfileManager.Current.GameToolsDir, @"LocalAI\whisper-cpp");
                bool hasServer = File.Exists(Path.Combine(whisperRoot, "whisper-server.exe"))
                              || File.Exists(Path.Combine(whisperRoot, @"Release\whisper-server.exe"))
                              || File.Exists(Path.Combine(whisperRoot, @"bin\whisper-server.exe"));
                return hasServer
                    ? (true, "Warm Daemon + CLI Ready ✓", "")
                    : (true, "CLI Ready ✓", "");
            }
            default:
                return (true, "Ready ✓", "");
        }
    }

    private object GetJobStatusInternal()
    {
        lock (_jobLock)
        {
            return new
            {
                running = _jobRunning,
                currentId = _currentId,
                currentTool = _currentTool,
                completed = _completed,
                total = _total,
                lastFinishedUtc = _lastFinishedUtc,
                logs = _logs.TakeLast(40).ToList(),
                results = _results.ToList()
            };
        }
    }

    public object GetJobStatus() => new { ok = true, job = GetJobStatusInternal() };

    public object LaunchCompanion(string id, bool openFolder = false)
    {
        var def = BuildDefs().FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (def == null) return new { ok = false, message = $"Unknown companion tool '{id}'." };
        string? exe = def.LocateExe();
        if (string.IsNullOrEmpty(exe))
            return new { ok = false, message = $"{def.Name} is not installed yet." };

        if (openFolder || def.IsCliOnly)
        {
            string? dir = Path.GetDirectoryName(exe);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                _runner.LaunchDetached("explorer.exe", $"\"{dir}\"");
                return new { ok = true, message = $"Opened {def.Name} folder." };
            }
        }

        _runner.LaunchDetached(exe);
        return new { ok = true, message = $"Launched {def.Name}." };
    }

    public object StartInstallSingle(string id)
    {
        var def = BuildDefs().FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (def == null) return new { ok = false, message = $"Unknown companion tool '{id}'." };
        return StartInstallQueue(new List<Def> { def });
    }

    public object StartInstallBatch(IEnumerable<string> ids)
    {
        var wanted = new HashSet<string>(ids ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var defs = BuildDefs().Where(d => wanted.Contains(d.Id) && string.IsNullOrEmpty(d.LocateExe())).ToList();
        if (defs.Count == 0) return new { ok = true, started = false, count = 0, message = "All selected tools are already installed!" };
        return StartInstallQueue(defs);
    }

    public object StartInstallPack(string packId)
    {
        var pack = StarterPacks.FirstOrDefault(p => p.Id.Equals((packId ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        if (pack == null)
            return new { ok = false, message = $"Unknown starter pack '{packId}'." };

        var allDefs = BuildDefs();
        var missing = allDefs.Where(d => pack.ToolIds.Contains(d.Id, StringComparer.OrdinalIgnoreCase) && string.IsNullOrEmpty(d.LocateExe())).ToList();
        if (missing.Count == 0)
        {
            // All pack tools installed — run auto-configuration on them immediately!
            _ = Task.Run(async () =>
            {
                foreach (var tid in pack.ToolIds)
                    await AutoConfigureToolAsync(tid, allowInteractiveUac: false);
                InvalidateReadinessCache();
            });
            return new { ok = true, started = false, count = 0, message = $"All {pack.ToolIds.Length} tools in '{pack.Name}' are already installed — synced & auto-configured them!" };
        }
        return StartInstallQueue(missing);
    }

    public object StartInstallAllMissing()
    {
        var defs = BuildDefs();
        var missing = defs.Where(d => string.IsNullOrEmpty(d.LocateExe())).ToList();
        if (missing.Count == 0) return new { ok = true, message = $"All {defs.Count} companion tools are already installed!" };
        return StartInstallQueue(missing);
    }

    public object StartUpdateInstalled(IEnumerable<string>? ids = null)
    {
        var all = BuildDefs();
        var filter = ids != null ? new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase) : null;
        List<Def> targets;
        if (filter != null && filter.Count > 0)
        {
            targets = all.Where(d => !string.IsNullOrEmpty(d.LocateExe()) && filter.Contains(d.Id)).ToList();
        }
        else
        {
            // When clicking 'Update Outdated', upgrade ONLY tools that actually have a real pending update!
            var wgUpgrades = QueryWingetUpgradesForCompanions(
                all.Where(d => !string.IsNullOrWhiteSpace(d.WingetId)).Select(d => d.WingetId!),
                forceRefresh: true);
            targets = all.Where(d =>
            {
                string? exe = d.LocateExe();
                if (string.IsNullOrEmpty(exe)) return false;
                if (!string.IsNullOrWhiteSpace(d.WingetId) && wgUpgrades.ContainsKey(d.WingetId)) return true;
                if (d.InstallMethod is "github_zip" or "renodx_bundle") return true;
                if (d.InstallMethod == "pip_venv" && IsPythonVenvBelowTargetMinor(DetectInstalledExeVersion(d, exe), 3, 15)) return true;
                return false;
            }).ToList();
            if (targets.Count == 0)
            {
                InvalidateReadinessCache();
                return new { ok = true, started = false, count = 0, message = "All installed companion tools are already on their latest versions!" };
            }
        }
        if (targets.Count == 0)
            return new { ok = false, started = false, count = 0, message = "No matching installed companion tools to update." };
        return StartInstallQueue(targets, isUpgrade: true);
    }

    public async Task<object> UninstallSingleAsync(string id)
    {
        var def = BuildDefs().FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (def == null) return new { ok = false, message = $"Unknown companion tool '{id}'." };
        if (string.IsNullOrWhiteSpace(def.WingetId))
            return new { ok = false, message = $"'{def.Name}' is a portable/manual tool — open its folder to remove it safely." };
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "winget.exe",
                Arguments = $"uninstall --id {def.WingetId} --silent --accept-source-agreements",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            string stdout = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            InvalidateReadinessCache();
            bool ok = p.ExitCode == 0;
            return new { ok, id = def.Id, exitCode = p.ExitCode, message = ok ? $"Uninstalled {def.Name} via winget." : $"winget uninstall exited ({p.ExitCode}): {stdout.Trim()}" };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
    }

    /// <summary>
    /// Automatically configures &amp; connects an installed companion tool so friends never have to hunt settings!
    /// Safe &amp; idempotent: preserves existing user configs and never triggers surprise UAC unless explicitly clicked.
    /// </summary>
    public async Task<object> AutoConfigureToolAsync(string id, bool allowInteractiveUac = true)
    {
        InvalidateReadinessCache();
        string key = (id ?? "").Trim().ToLowerInvariant();
        switch (key)
        {
            case "mpv":
                return await ConfigureMpvForHardwareAsync(overrideTier: null, forceRewrite: false);

            case "qbittorrent":
                return await DownloadsTrackerService.RestartQbittorrentAndEnableAsync(_runner);

            case "rtss":
            {
                if (ActiveProcessSnapshotService.IsProcessRunning("RTSS"))
                    return new { ok = true, message = "RTSS is already running in tray and feeding live FPS!" };
                return LaunchCompanion("rtss");
            }

            case "hwinfo":
            {
                try
                {
                    using var k = Registry.CurrentUser.CreateSubKey(@"Software\HWiNFO64\VSB");
                    k?.SetValue("SharedMemorySupport", 1, RegistryValueKind.DWord);
                }
                catch { }
                return new { ok = true, message = "Enabled HWiNFO64 Shared Memory Support preference — launch HWiNFO64 Sensors anytime for CPU die temps." };
            }

            case "ludusavi":
            {
                string vaultDir = ResolveCanonicalLudusaviVaultDir();
                Directory.CreateDirectory(vaultDir);
                string cfgPath = ResolveCanonicalLudusaviConfigPath();
                Directory.CreateDirectory(Path.GetDirectoryName(cfgPath)!);
                string safePath = vaultDir.Replace("\\", "/");
                if (!File.Exists(cfgPath))
                {
                    await File.WriteAllTextAsync(
                        cfgPath,
                        $"backup:\n  path: \"{safePath}\"\n  retention:\n    full: 3\n    differential: 7\nrestore:\n  path: \"{safePath}\"\n",
                        new System.Text.UTF8Encoding(false));
                }
                else
                {
                    string existingYaml = await File.ReadAllTextAsync(cfgPath);
                    string legacyDir = Path.Combine(ProcessRunner.GameToolsDir, "LudusaviBackups").Replace("\\", "/");
                    if (existingYaml.Contains(legacyDir, StringComparison.OrdinalIgnoreCase)
                        || !existingYaml.Contains(safePath, StringComparison.OrdinalIgnoreCase))
                    {
                        string updatedYaml = Regex.Replace(
                            existingYaml,
                            @"(?m)^(\s*path:\s*)""[^""]+""",
                            $"$1\"{safePath}\"");
                        if (!updatedYaml.Contains("restore:", StringComparison.OrdinalIgnoreCase))
                            updatedYaml = updatedYaml.TrimEnd() + $"\nrestore:\n  path: \"{safePath}\"\n";
                        if (updatedYaml != existingYaml)
                            await File.WriteAllTextAsync(cfgPath, updatedYaml, new System.Text.UTF8Encoding(false));
                    }
                }
                return new { ok = true, vaultPath = vaultDir, configPath = cfgPath, message = $"Linked canonical Ludusavi Save Vault at {vaultDir}!" };
            }

            case "eqapo":
            {
                if (!allowInteractiveUac)
                    return new { ok = true, message = "Equalizer APO installed — click 'Configure' once to unlock write permissions & open Device Selector." };
                string apoDir = UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
                if (!Directory.Exists(apoDir))
                    return new { ok = false, message = "Equalizer APO is not installed yet." };
                var psi = new ProcessStartInfo
                {
                    FileName = "icacls.exe",
                    Arguments = $"\"{apoDir}\" /grant \"*S-1-5-32-545:(OI)(CI)M\" /T",
                    Verb = "runas",
                    UseShellExecute = true
                };
                using var p = Process.Start(psi);
                if (p != null) await p.WaitForExitAsync();
                string devSel = UniversalPlatformResolver.ResolveEqualizerApoConfiguratorExe();
                if (File.Exists(devSel)) _runner.LaunchDetached(devSel);
                return new { ok = p?.ExitCode == 0, message = p?.ExitCode == 0 ? "Unlocked Equalizer APO config folder & opened Device Selector — tick your headset & mic!" : "UAC prompt cancelled." };
            }

            case "tailscale":
            {
                if (!allowInteractiveUac)
                    return new { ok = true, message = "Tailscale installed — open it once & sign in to join Friends Watch Parties over the internet." };
                return LaunchCompanion("tailscale");
            }

            default:
                PcProfileManager.RefreshInstalledTools();
                return new { ok = true, message = $"Refreshed {id} path in pc-profile.json." };
        }
    }

    public async Task<object> AutoConfigureAllInstalledAsync()
    {
        PcProfileManager.RefreshInstalledTools();
        var defs = BuildDefs();
        var installed = defs.Where(d => !string.IsNullOrEmpty(d.LocateExe())).Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var notes = new List<string>();

        foreach (var tid in new[] { "mpv", "qbittorrent", "ludusavi", "hwinfo", "rtss" })
        {
            if (!installed.Contains(tid)) continue;
            try
            {
                var r = await AutoConfigureToolAsync(tid, allowInteractiveUac: false);
                var n = JsonSerializer.SerializeToNode(r);
                string m = n?["message"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(m)) notes.Add($"{tid}: {m}");
            }
            catch { }
        }
        InvalidateReadinessCache();
        return new
        {
            ok = true,
            configuredCount = notes.Count,
            details = notes,
            message = notes.Count > 0
                ? $"Auto-configured & connected {notes.Count} installed companion(s) (mpv 4K HDR shaders, qBittorrent WebUI/No-Seed, Save Vault, RTSS/HWiNFO & pc-profile.json)!"
                : "Refreshed pc-profile.json — install tools from any Starter Pack first."
        };
    }

    private object StartInstallQueue(List<Def> queue, bool isUpgrade = false)
    {
        lock (_jobLock)
        {
            if (_jobRunning)
                return new { ok = false, message = $"Already {(isUpgrade ? "updating" : "installing")} {_currentTool} ({_completed}/{_total}). Please wait for it to finish." };
            _jobRunning = true;
            _completed = 0;
            _total = queue.Count;
            _currentId = queue[0].Id;
            _currentTool = queue[0].Name;
            _logs.Clear();
            _results.Clear();
        }

        string verbTitle = isUpgrade ? "Updating" : "Installing";
        LiveEventBus.Emit(
            category: "download_started",
            title: queue.Count == 1 ? $"{verbTitle} Companion: {queue[0].Name}" : $"{verbTitle} {queue.Count} Companion Tools",
            summary: $"{(isUpgrade ? "Upgrading" : "Downloading & auto-configuring")}: {string.Join(", ", queue.Select(q => q.Name).Take(4))}",
            severity: "info",
            details: queue.Select(q => q.Name).ToList(),
            refreshTargets: new[] { "companions" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-setup", SubTab = "companions", Label = "Companion Hub" },
            source: "Companion Setup");

        _ = Task.Run(async () =>
        {
            try
            {
                AddLog($"Starting {(isUpgrade ? "upgrade" : "setup")} for {queue.Count} tool(s)...");
                foreach (var def in queue)
                {
                    lock (_jobLock)
                    {
                        _currentId = def.Id;
                        _currentTool = def.Name;
                    }
                    bool toolAlreadyPresent = isUpgrade || !string.IsNullOrEmpty(def.LocateExe());
                    var res = await InstallOneAsync(def, toolAlreadyPresent);
                    if (res.Ok)
                    {
                        try
                        {
                            // Keep portable GameTools\tools\7z synchronized if system 7-Zip was upgraded
                            if (def.Id.Equals("7zip", StringComparison.OrdinalIgnoreCase))
                            {
                                SyncPortable7ZipFromSystemIfPresent();
                            }
                            // Automatically wire & configure the newly installed tool (zero-UAC safe mode) so it works out of the box!
                            if (def.Id is "mpv" or "qbittorrent" or "ludusavi" or "hwinfo" or "rtss")
                            {
                                AddLog($"[{def.Name}] Running post-install auto-configuration...");
                                await AutoConfigureToolAsync(def.Id, allowInteractiveUac: false);
                            }
                        }
                        catch { }
                    }
                    lock (_jobLock)
                    {
                        _results.Add(res);
                        _completed++;
                    }
                    AddLog(res.Ok ? $"OK: {def.Name} — {res.Message}" : $"FAIL: {def.Name} — {res.Message}");
                }
                // Immediately refresh PcProfile tool paths so the rest of the app can use newly installed tools with ZERO restart!
                try
                {
                    PcProfileManager.RefreshInstalledTools();
                    AddLog("Refreshed pc-profile.json tool paths automatically.");
                }
                catch { }
            }
            finally
            {
                List<CompanionInstallResult> resSnap;
                lock (_jobLock)
                {
                    _jobRunning = false;
                    _currentId = "";
                    _currentTool = "";
                    _lastFinishedUtc = DateTime.UtcNow;
                    resSnap = _results.ToList();
                }
                InvalidateReadinessCache();
                AddLog("Setup queue finished.");
                int okCnt = resSnap.Count(r => r.Ok);
                int failCnt = resSnap.Count - okCnt;
                LiveEventBus.Emit(
                    category: failCnt > 0 && okCnt == 0 ? "error_warning" : "download_finished",
                    title: resSnap.Count == 1
                        ? (okCnt == 1 ? $"Installed: {resSnap[0].Name}" : $"Install Failed: {resSnap[0].Name}")
                        : $"Companion Setup Finished ({okCnt}/{resSnap.Count} Ready)",
                    summary: okCnt > 0
                        ? $"Auto-configured tools and refreshed pc-profile.json with zero restart!"
                        : (resSnap.FirstOrDefault()?.Message ?? "Companion installation did not succeed."),
                    severity: failCnt > 0 ? (okCnt > 0 ? "warn" : "error") : "success",
                    details: resSnap.Select(r => $"{(r.Ok ? "✓" : "✕")} {r.Name}: {r.Message}").ToList(),
                    refreshTargets: new[] { "companions", "dashboard" },
                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-setup", SubTab = "companions", Label = "Open Companion Hub" },
                    source: "Companion Setup",
                    soundSlot: okCnt > 0 ? "download_complete" : "");
            }
        });

        string msg = queue.Count == 1
            ? $"Installing {queue[0].Name} in-app — watch live progress below."
            : $"Installing {queue.Count} missing tools sequentially — watch live progress below.";
        return new { ok = true, started = true, count = queue.Count, message = msg };
    }

    private static void SyncPortable7ZipFromSystemIfPresent()
    {
        try
        {
            string sysDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip");
            string portDir = Path.Combine(PcProfileManager.Current.GameToolsDir, @"tools\7z");
            if (!Directory.Exists(sysDir) || !Directory.Exists(portDir)) return;
            foreach (var fn in new[] { "7z.exe", "7z.dll" })
            {
                string src = Path.Combine(sysDir, fn);
                string dst = Path.Combine(portDir, fn);
                if (File.Exists(src) && File.Exists(dst))
                    File.Copy(src, dst, overwrite: true);
            }
        }
        catch { }
    }

    private async Task<CompanionInstallResult> InstallOneAsync(Def def, bool isUpgrade = false)
    {
        try
        {
            return def.InstallMethod switch
            {
                "github_zip" => await InstallFromGithubZipAsync(def),
                "direct_installer" => await DownloadAndLaunchInstallerAsync(def),
                "pip_venv" => await InstallPipVenvAsync(def, isUpgrade),
                "renodx_bundle" => await InstallRenoDxBundleAsync(def),
                _ => await InstallWithWingetAsync(def, isUpgrade)
            };
        }
        catch (Exception ex)
        {
            return new CompanionInstallResult { Id = def.Id, Name = def.Name, Ok = false, ExitCode = -1, Message = ex.Message, OfficialUrl = def.Url };
        }
    }

    private async Task<CompanionInstallResult> InstallWithWingetAsync(Def def, bool isUpgrade = false)
    {
        string? wg = FindWingetExe();
        if (wg == null)
        {
            var directFallback = await TryInstallPortableWithoutWingetAsync(def);
            if (directFallback != null) return directFallback;

            _runner.LaunchDetached(def.Url);
            return new CompanionInstallResult { Id = def.Id, Name = def.Name, Ok = false, ExitCode = -1, Message = "winget not found — opened official download page.", OfficialUrl = def.Url };
        }

        string wgCmd = isUpgrade ? "upgrade" : "install";
        AddLog($"[{def.Name}] winget {wgCmd} --id {def.WingetId} --exact --source winget");
        var (exit, tail) = await RunWingetDirectAsync(wg, def.WingetId!, useWingetSource: true, isUpgrade: isUpgrade);

        // Retry once without --source winget if source cache rejected it
        if (exit != 0 && !IsAlreadyInstalledOrNoUpgradeExit(exit))
        {
            AddLog($"[{def.Name}] Retrying winget {wgCmd} without --source pin (prev exit {exit})...");
            (exit, tail) = await RunWingetDirectAsync(wg, def.WingetId!, useWingetSource: false, isUpgrade: isUpgrade);
        }

        if (exit == 0 || IsAlreadyInstalledOrNoUpgradeExit(exit))
        {
            UniversalPlatformResolver.InvalidateToolCache();
            InvalidateReadinessCache();
            return new CompanionInstallResult
            {
                Id = def.Id,
                Name = def.Name,
                Ok = true,
                ExitCode = exit,
                Message = IsAlreadyInstalledOrNoUpgradeExit(exit)
                    ? "Already on the latest version ✓"
                    : (isUpgrade ? "Upgraded to latest version via winget ✓" : "Installed via winget ✓"),
                OfficialUrl = def.Url
            };
        }

        // If winget failed on a stripped Gaming Windows 11 ISO, try direct portable HTTPS fallback automatically!
        var postFailFallback = await TryInstallPortableWithoutWingetAsync(def);
        if (postFailFallback is { Ok: true }) return postFailFallback;

        string errDetail = string.IsNullOrWhiteSpace(tail) ? $"winget exited with code {exit}" : tail;
        return new CompanionInstallResult
        {
            Id = def.Id,
            Name = def.Name,
            Ok = false,
            ExitCode = exit,
            Message = $"{errDetail} — use Download link if UAC/network blocked.",
            OfficialUrl = def.Url
        };
    }

    private async Task<CompanionInstallResult?> TryInstallPortableWithoutWingetAsync(Def def)
    {
        try
        {
            string toolsDir = Path.Combine(ProcessRunner.GameToolsDir, "tools");
            Directory.CreateDirectory(toolsDir);

            if (def.Id.Equals("ytdlp", StringComparison.OrdinalIgnoreCase))
            {
                string dest = Path.Combine(toolsDir, "yt-dlp.exe");
                AddLog("[yt-dlp] winget unavailable — downloading official portable yt-dlp.exe directly via HTTPS...");
                byte[] bytes = await Http.GetByteArrayAsync("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe");
                await File.WriteAllBytesAsync(dest, bytes);
                return new CompanionInstallResult { Id = def.Id, Name = def.Name, Ok = true, ExitCode = 0, Message = "Installed portable yt-dlp.exe via direct HTTPS fallback!", OfficialUrl = def.Url };
            }

            if (def.Id.Equals("legendary", StringComparison.OrdinalIgnoreCase))
            {
                string? relJson = await GitHubReleasesClient.GetJsonWithEtagAsync("https://api.github.com/repos/derrod/legendary/releases/latest");
                var matched = !string.IsNullOrWhiteSpace(relJson) ? FindMatchingAssetsInReleasesJson(relJson, @"(?i)^legendary\.exe$") : new();
                if (matched.Count > 0)
                {
                    string dest = Path.Combine(toolsDir, "legendary.exe");
                    byte[] bytes = await Http.GetByteArrayAsync(matched[0].DownloadUrl);
                    await File.WriteAllBytesAsync(dest, bytes);
                    return new CompanionInstallResult { Id = def.Id, Name = def.Name, Ok = true, ExitCode = 0, Message = "Installed portable legendary.exe via direct GitHub HTTPS fallback!", OfficialUrl = def.Url };
                }
            }

            if (def.Id.Equals("7zip", StringComparison.OrdinalIgnoreCase))
            {
                string? relJson = await GitHubReleasesClient.GetJsonWithEtagAsync("https://api.github.com/repos/ip7z/7zip/releases/latest");
                var matched = !string.IsNullOrWhiteSpace(relJson) ? FindMatchingAssetsInReleasesJson(relJson, @"(?i)7z\d+-x64\.exe$") : new();
                if (matched.Count > 0)
                {
                    string tmpExe = Path.Combine(Path.GetTempPath(), matched[0].AssetName);
                    AddLog($"[7-Zip] Downloading official 7-Zip x64 installer ({matched[0].AssetName}) via direct HTTPS...");
                    await File.WriteAllBytesAsync(tmpExe, await Http.GetByteArrayAsync(matched[0].DownloadUrl));
                    using var p = Process.Start(new ProcessStartInfo(tmpExe, "/S") { UseShellExecute = true });
                    if (p != null) await p.WaitForExitAsync();
                    UniversalPlatformResolver.InvalidateToolCache();
                    if (File.Exists(UniversalPlatformResolver.ResolveToolExe("7z")))
                        return new CompanionInstallResult { Id = def.Id, Name = def.Name, Ok = true, ExitCode = 0, Message = "Installed 7-Zip via direct HTTPS fallback (no winget needed)!", OfficialUrl = def.Url };
                }
            }

            if (def.Id.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase))
            {
                string? relJson = await GitHubReleasesClient.GetJsonWithEtagAsync("https://api.github.com/repos/BtbN/FFmpeg-Builds/releases/latest");
                var matched = !string.IsNullOrWhiteSpace(relJson) ? FindMatchingAssetsInReleasesJson(relJson, @"(?i)win64-gpl\.zip$") : new();
                if (matched.Count > 0)
                {
                    string ffDir = Path.Combine(toolsDir, "ffmpeg");
                    Directory.CreateDirectory(ffDir);
                    string tmpZip = Path.Combine(Path.GetTempPath(), "ucc-ffmpeg-win64.zip");
                    AddLog("[FFmpeg] Downloading official portable FFmpeg x64 build via direct HTTPS...");
                    await File.WriteAllBytesAsync(tmpZip, await Http.GetByteArrayAsync(matched[0].DownloadUrl));
                    System.IO.Compression.ZipFile.ExtractToDirectory(tmpZip, ffDir, overwriteFiles: true);
                    foreach (var bin in Directory.EnumerateFiles(ffDir, "*.exe", SearchOption.AllDirectories))
                    {
                        string bn = Path.GetFileName(bin);
                        if (bn.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) || bn.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                            File.Copy(bin, Path.Combine(toolsDir, bn), overwrite: true);
                    }
                    try { File.Delete(tmpZip); } catch { }
                    return new CompanionInstallResult { Id = def.Id, Name = def.Name, Ok = true, ExitCode = 0, Message = "Installed portable FFmpeg & FFprobe via direct HTTPS fallback!", OfficialUrl = def.Url };
                }
            }
        }
        catch { }
        return null;
    }

    private static string ResolveCanonicalLudusaviVaultDir()
    {
        var p = PcProfileManager.Current;
        if (!string.IsNullOrWhiteSpace(p.SaveBackupRoot))
            return Path.Combine(UniversalPlatformResolver.ExpandPortableTokens(p.SaveBackupRoot, p), "Ludusavi");
        return Path.Combine(p.GameToolsDir, "SaveBackups", "Ludusavi");
    }

    private static string ResolveCanonicalLudusaviConfigPath()
    {
        var p = PcProfileManager.Current;
        if (p.PortableUsbMode || PcProfileManager.PortableIsolatedMode)
        {
            string portDir = Path.Combine(p.ResolveSystemStateDir(), "ludusavi-portable");
            Directory.CreateDirectory(portDir);
            return Path.Combine(portDir, "config.yaml");
        }
        string appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ludusavi");
        return Path.Combine(appDataDir, "config.yaml");
    }

    public static (bool Alive, int Port) ProbeLemonadeLoopbackPortFast(int timeoutMs = 180)
    {
        foreach (int port in new[] { 13305, 8000 })
        {
            try
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                var ar = tcp.BeginConnect("127.0.0.1", port, null, null);
                if (ar.AsyncWaitHandle.WaitOne(timeoutMs) && tcp.Connected)
                {
                    try { tcp.EndConnect(ar); } catch { }
                    return (true, port);
                }
            }
            catch { }
        }
        return (false, 0);
    }

    public static string EnsureAudioAnalyzerScript()
    {
        string toolsDir = Path.Combine(ProcessRunner.GameToolsDir, "tools");
        Directory.CreateDirectory(toolsDir);
        string scriptPath = Path.Combine(toolsDir, "audio_analyze.py");
        const string pyCode = @"import json, math, os, subprocess, sys
import numpy as np
import librosa

SR = 22050
HOP = 512
FRAME = 2048
KEYS = ['C', 'C#', 'D', 'D#', 'E', 'F', 'F#', 'G', 'G#', 'A', 'A#', 'B']
MAJOR_PROF = np.array([6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88])
MINOR_PROF = np.array([6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17])
CAMELOT_MAP = {
    'C major': '8B', 'G major': '9B', 'D major': '10B', 'A major': '11B',
    'E major': '12B', 'B major': '1B', 'F# major': '2B', 'C# major': '3B',
    'G# major': '4B', 'D# major': '5B', 'A# major': '6B', 'F major': '7B',
    'A minor': '8A', 'E minor': '9A', 'B minor': '10A', 'F# minor': '11A',
    'C# minor': '12A', 'G# minor': '1A', 'D# minor': '2A', 'A# minor': '3A',
    'F minor': '4A', 'C minor': '5A', 'G minor': '6A', 'D minor': '7A'
}

def load_audio(path, ffmpeg_exe):
    if ffmpeg_exe and os.path.isfile(ffmpeg_exe):
        cmd0 = [ffmpeg_exe, '-v', 'error', '-t', '300', '-i', path, '-ac', '1', '-ar', str(SR), '-f', 'f32le', 'pipe:1']
        try:
            r = subprocess.run(cmd0, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=25)
            if r.returncode == 0 and len(r.stdout) >= SR * 4:
                return np.frombuffer(r.stdout, dtype=np.float32).copy(), SR
        except Exception:
            pass
    y, sr = librosa.load(path, sr=SR, mono=True, duration=300.0)
    return y, sr

def estimate_lufs_and_bounds(y, sr):
    total_sec = round(float(len(y)) / float(sr), 2)
    rms_frames = librosa.feature.rms(y=y, frame_length=FRAME, hop_length=HOP)[0]
    if len(rms_frames) == 0:
        return -60.0, 0.0, total_sec, 0.0
    powers = np.square(rms_frames.astype(np.float64))
    abs_gate = math.pow(10.0, (-70.0 + 0.691) / 10.0)
    gated = powers[powers > abs_gate]
    if len(gated) == 0:
        lufs = -60.0
    else:
        rel_gate = float(np.mean(gated)) * 0.1
        gated2 = gated[gated >= rel_gate]
        mean_p = float(np.mean(gated2 if len(gated2) > 0 else gated))
        lufs = round(max(-60.0, min(0.0, -0.691 + 10.0 * math.log10(mean_p + 1e-12))), 1)

    p95 = float(np.percentile(rms_frames, 95))
    if p95 <= 1e-6:
        return lufs, 0.0, total_sec, float(np.mean(rms_frames))
    thresh = max(1e-4, p95 * 0.12)
    active_idx = np.where(rms_frames >= thresh)[0]
    if len(active_idx) == 0:
        return lufs, 0.0, total_sec, float(np.mean(rms_frames))
    intro_end = round(float(active_idx[0] * HOP) / float(sr), 2)
    outro_start = round(min(total_sec, float((active_idx[-1] + 1) * HOP) / float(sr)), 2)
    return lufs, intro_end, outro_start, float(np.mean(rms_frames[active_idx]))

def detect_key(y, sr):
    chroma = librosa.feature.chroma_stft(y=y, sr=sr)
    vec = np.mean(chroma, axis=1)
    if np.linalg.norm(vec) == 0:
        return 'Unknown', 'major'
    best_r, best_name, best_mode = -2.0, 'C major', 'major'
    for i in range(12):
        maj_r = float(np.corrcoef(vec, np.roll(MAJOR_PROF, i))[0, 1])
        min_r = float(np.corrcoef(vec, np.roll(MINOR_PROF, i))[0, 1])
        if math.isfinite(maj_r) and maj_r > best_r:
            best_r, best_name, best_mode = maj_r, f'{KEYS[i]} major', 'major'
        if math.isfinite(min_r) and min_r > best_r:
            best_r, best_name, best_mode = min_r, f'{KEYS[i]} minor', 'minor'
    return best_name, best_mode

def derive_moods(bpm, mode, energy, brightness):
    moods = []
    if energy >= 68 and bpm >= 118:
        moods.append('Energetic')
    elif energy >= 60 and mode == 'minor':
        moods.append('Intense')
    if energy <= 38 and bpm < 105:
        moods.append('Chill')
    elif energy <= 45 and brightness <= 45:
        moods.append('Ambient')
    if mode == 'minor' and energy < 60:
        moods.append('Melancholic')
    if mode == 'major' and brightness >= 52 and energy >= 45:
        moods.append('Uplifting')
    if brightness < 42:
        moods.append('Dark')
    elif brightness >= 64:
        moods.append('Bright')
    if bpm >= 132 and energy >= 58:
        moods.append('Driving')
    if not moods:
        moods.append('Balanced' if mode == 'major' else 'Moody')
    return moods[:3]

def analyze_one(path, ffmpeg_exe, include_path=False):
    base = {'path': path} if include_path else {}
    if not os.path.isfile(path):
        return {**base, 'ok': False, 'error': 'File not found'}
    y_full, sr = load_audio(path, ffmpeg_exe)
    if len(y_full) < sr:
        return {**base, 'ok': False, 'error': 'Audio too short'}
    lufs, intro_sec, outro_sec, active_rms = estimate_lufs_and_bounds(y_full, sr)
    # Slice up to 60s of the active non-silent body for fast beat & key analysis
    start_samp = int(min(max(0.0, intro_sec), max(0.0, len(y_full) / sr - 5.0)) * sr)
    if len(y_full) - start_samp > sr * 72:
        start_samp = max(start_samp, int(12 * sr))
    y_body = y_full[start_samp:start_samp + int(60 * sr)]
    if len(y_body) < sr:
        y_body = y_full
    tempo, _ = librosa.beat.beat_track(y=y_body, sr=sr)
    bpm_val = float(np.atleast_1d(tempo)[0])
    bpm = int(round(bpm_val)) if math.isfinite(bpm_val) and bpm_val > 0 else 0
    key_name, mode = detect_key(y_body, sr)
    camelot = CAMELOT_MAP.get(key_name, '')
    energy = int(max(0, min(100, round(active_rms * 360.0))))
    cent = float(np.mean(librosa.feature.spectral_centroid(y=y_body, sr=sr)))
    brightness = int(max(0, min(100, round((cent / (sr * 0.35)) * 100.0))))
    moods = derive_moods(bpm, mode, energy, brightness)
    return {
        **base,
        'ok': True,
        'bpm': bpm,
        'key': key_name,
        'musicalKey': key_name,
        'camelot': camelot,
        'lufs': lufs,
        'introEndSec': intro_sec,
        'outroStartSec': outro_sec,
        'energy': energy,
        'brightness': brightness,
        'mood': moods
    }

def main():
    args = sys.argv[1:]
    if not args:
        print(json.dumps({'ok': False, 'error': 'Missing audio file path'}))
        return
    if args[0] == '--batch':
        ffmpeg_exe = ''
        files = []
        idx = 1
        while idx < len(args):
            if args[idx] == '--ffmpeg' and idx + 1 < len(args):
                ffmpeg_exe = args[idx + 1]
                idx += 2
            else:
                files.append(args[idx])
                idx += 1
        results = []
        for fp in files:
            try:
                results.append(analyze_one(fp, ffmpeg_exe, include_path=True))
            except Exception as ex:
                results.append({'path': fp, 'ok': False, 'error': str(ex)})
        print(json.dumps(results))
        return
    path = args[0]
    ffmpeg_exe = args[1] if len(args) >= 2 else ''
    print(json.dumps(analyze_one(path, ffmpeg_exe, include_path=False)))

if __name__ == '__main__':
    try:
        main()
    except Exception as ex:
        print(json.dumps({'ok': False, 'error': str(ex)}))
";
        try
        {
            if (!File.Exists(scriptPath) || File.ReadAllText(scriptPath) != pyCode)
                File.WriteAllText(scriptPath, pyCode, new System.Text.UTF8Encoding(false));
        }
        catch { }
        return scriptPath;
    }

    private static string TryReadRegistryDisplayVersion(string? toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return "";
        string prefix = toolName.Split('(')[0].Trim();
        if (prefix.Length < 3) return "";
        foreach (var (root, sub) in new (Microsoft.Win32.RegistryKey, string)[]
        {
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Microsoft.Win32.Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall")
        })
        {
            try
            {
                using var rk = root.OpenSubKey(sub);
                if (rk == null) continue;
                foreach (var kn in rk.GetSubKeyNames())
                {
                    using var sk = rk.OpenSubKey(kn);
                    string dn = sk?.GetValue("DisplayName")?.ToString() ?? "";
                    if (!dn.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string dv = (sk?.GetValue("DisplayVersion")?.ToString() ?? "").Trim();
                    if (!string.IsNullOrEmpty(dv) && dv != "0.0.0.0")
                        return dv;
                }
            }
            catch { }
        }
        return "";
    }

    private static string? FindSystemPython3()
    {
        var cands = new List<string>();
        // Prefer uv-managed Python 3.15+ inside GameTools\tools\uv-python first
        string uvPyRoot = Path.Combine(ProcessRunner.GameToolsDir, @"tools\uv-python");
        if (Directory.Exists(uvPyRoot))
        {
            try
            {
                foreach (var d in Directory.EnumerateDirectories(uvPyRoot, "cpython-3.*").OrderByDescending(x => x))
                {
                    string py = Path.Combine(d, "python.exe");
                    if (File.Exists(py)) cands.Add(py);
                }
            }
            catch { }
        }

        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var root in new[] { pf, Path.Combine(lad, @"Programs\Python") })
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var d in Directory.EnumerateDirectories(root, "Python3*").OrderByDescending(x => x))
                {
                    string py = Path.Combine(d, "python.exe");
                    if (File.Exists(py)) cands.Add(py);
                }
            }
            catch { }
        }

        string? onPath = PcProfileManager.FindOnLivePath("python.exe");
        if (!string.IsNullOrEmpty(onPath) && !onPath.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            cands.Add(onPath);

        return cands.FirstOrDefault();
    }

    private async Task<int> RunStreamedAsync(string exe, string[] args, string label, int timeoutMs = 300000)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi);
        if (proc == null) return -1;

        async Task PumpAsync(StreamReader r)
        {
            while (await r.ReadLineAsync() is { } ln)
            {
                string t = ln.Trim();
                if (t.Length > 0) AddLog($"[{label}] {t}");
            }
        }
        var t1 = PumpAsync(proc.StandardOutput);
        var t2 = PumpAsync(proc.StandardError);
        using var cts = new CancellationTokenSource(timeoutMs);
        try { await proc.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { proc.Kill(true); } catch { } return -1; }
        await Task.WhenAll(t1, t2);
        return proc.ExitCode;
    }

    private async Task<CompanionInstallResult> InstallPipVenvAsync(Def def, bool isUpgrade = false)
    {
        return await BuildOrUpgradeAudioAnalyzerVenvCoreAsync(def, forceRebuild: isUpgrade);
    }

    // 0x8A15002B (No applicable upgrade / package already installed), 0x8A150031, 0x8A150061, 0x8A15010D (Update not applicable)
    private static bool IsAlreadyInstalledOrNoUpgradeExit(int code) =>
        code == -1978335189 || code == -1978335183 || code == -1978335135 || code == -1978334963;

    private async Task<(int ExitCode, string LastLine)> RunWingetDirectAsync(string wingetExe, string packageId, bool useWingetSource, bool isUpgrade = false)
    {
        var psi = new ProcessStartInfo
        {
            FileName = wingetExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add(isUpgrade ? "upgrade" : "install");
        psi.ArgumentList.Add("--id");
        psi.ArgumentList.Add(packageId);
        psi.ArgumentList.Add("--exact");
        if (useWingetSource)
        {
            psi.ArgumentList.Add("--source");
            psi.ArgumentList.Add("winget");
        }
        psi.ArgumentList.Add("--accept-source-agreements");
        psi.ArgumentList.Add("--accept-package-agreements");
        psi.ArgumentList.Add("--disable-interactivity");

        using var proc = Process.Start(psi);
        if (proc == null) return (-1, "Failed to start winget.exe");

        string lastLine = "";
        async Task PumpAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                string trimmed = Regex.Replace(line, @"[\r\x00-\x1F]", "").Trim();
                if (trimmed.Length < 3 || trimmed.All(c => c is '-' or '\\' or '|' or '/' or '█' or '░' or '▒' or ' ')) continue;
                lastLine = trimmed.Length > 140 ? trimmed[..140] : trimmed;
                AddLog(lastLine);
            }
        }

        var tOut = PumpAsync(proc.StandardOutput);
        var tErr = PumpAsync(proc.StandardError);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (-2, "Timed out after 6 minutes");
        }
        await Task.WhenAll(tOut, tErr);
        return (proc.ExitCode, lastLine);
    }

    private async Task<CompanionInstallResult> InstallFromGithubZipAsync(Def def)
    {
        AddLog($"[{def.Name}] Fetching latest official release from github.com/{def.GithubRepo}...");
        string pattern = def.GithubAssetPattern ?? @"(?i)\.zip$";
        var matched = new List<(string Tag, string AssetName, string DownloadUrl)>();

        try
        {
            string? latestJson = await GitHubReleasesClient.GetJsonWithEtagAsync($"https://api.github.com/repos/{def.GithubRepo}/releases/latest");
            if (!string.IsNullOrWhiteSpace(latestJson))
                matched = FindMatchingAssetsInReleasesJson(latestJson, pattern);
        }
        catch { }

        // Fallback: walk recent releases (fixes repos like ggml-org/llama.cpp where /releases/latest points to a metadata tag while b13xxx carries win-vulkan-x64.zip!)
        if (matched.Count == 0)
        {
            AddLog($"[{def.Name}] Checking recent GitHub builds (including latest prerelease binaries)...");
            string? listJson = await GitHubReleasesClient.GetJsonWithEtagAsync($"https://api.github.com/repos/{def.GithubRepo}/releases?per_page=15");
            if (!string.IsNullOrWhiteSpace(listJson))
                matched = FindMatchingAssetsInReleasesJson(listJson, pattern);
        }

        if (matched.Count == 0)
        {
            _runner.LaunchDetached(def.Url);
            return new CompanionInstallResult { Id = def.Id, Name = def.Name, Ok = false, ExitCode = -1, Message = "No matching zip asset found — opened GitHub releases.", OfficialUrl = def.Url };
        }

        if (def.Id.Equals("whisper_cpp", StringComparison.OrdinalIgnoreCase) && matched.Count > 1)
        {
            matched = matched
                .OrderByDescending(a =>
                    a.AssetName.Contains("vulkan", StringComparison.OrdinalIgnoreCase) ? 3
                    : a.AssetName.Contains("blas", StringComparison.OrdinalIgnoreCase) ? 2
                    : 1)
                .ToList();
        }

        var (tag, assetName, assetUrl) = matched[0];

        string tempDir = Path.Combine(Path.GetTempPath(), "UCC-Setup");
        Directory.CreateDirectory(tempDir);
        string zipFile = Path.Combine(tempDir, assetName);

        AddLog($"[{def.Name}] Downloading {assetName} ({tag})...");
        await using (var src = await Http.GetStreamAsync(assetUrl))
        await using (var dst = File.Create(zipFile))
            await src.CopyToAsync(dst);

        string targetRoot = Path.GetFullPath(Path.Combine(PcProfileManager.Current.GameToolsDir, def.TargetSubDir!));
        Directory.CreateDirectory(targetRoot);
        AddLog($"[{def.Name}] Extracting to {targetRoot}...");

        // Zip-slip safe extraction
        using (var za = ZipFile.OpenRead(zipFile))
        {
            foreach (var entry in za.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string destPath = Path.GetFullPath(Path.Combine(targetRoot, entry.FullName));
                if (!destPath.StartsWith(targetRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                entry.ExtractToFile(destPath, overwrite: true);
            }
        }
        try { File.Delete(zipFile); } catch { }
        try { await File.WriteAllTextAsync(Path.Combine(targetRoot, ".ucc_release_tag.txt"), tag); } catch { }

        return new CompanionInstallResult
        {
            Id = def.Id,
            Name = def.Name,
            Ok = true,
            ExitCode = 0,
            Message = $"Downloaded & extracted {tag} into {targetRoot}.",
            OfficialUrl = def.Url
        };
    }

    private async Task<CompanionInstallResult> DownloadAndLaunchInstallerAsync(Def def)
    {
        string? downloadUrl = def.DirectExeUrl;
        string installerExt = ".exe";

        if (string.IsNullOrWhiteSpace(downloadUrl) && !string.IsNullOrWhiteSpace(def.GithubRepo))
        {
            AddLog($"[{def.Name}] Resolving latest official installer from github.com/{def.GithubRepo}...");
            var matched = new List<(string Tag, string AssetName, string DownloadUrl)>();
            try
            {
                string? relJson = await GitHubReleasesClient.GetJsonWithEtagAsync($"https://api.github.com/repos/{def.GithubRepo}/releases/latest");
                if (!string.IsNullOrWhiteSpace(relJson))
                {
                    if (!string.IsNullOrWhiteSpace(def.GithubAssetPattern))
                        matched = FindMatchingAssetsInReleasesJson(relJson, def.GithubAssetPattern);
                    if (matched.Count == 0)
                        matched = FindMatchingAssetsInReleasesJson(relJson, @"(?i)\.(exe|msi)$");
                }
            }
            catch { }

            if (matched.Count == 0)
            {
                try
                {
                    string? listJson = await GitHubReleasesClient.GetJsonWithEtagAsync($"https://api.github.com/repos/{def.GithubRepo}/releases?per_page=10");
                    if (!string.IsNullOrWhiteSpace(listJson))
                    {
                        if (!string.IsNullOrWhiteSpace(def.GithubAssetPattern))
                            matched = FindMatchingAssetsInReleasesJson(listJson, def.GithubAssetPattern);
                        if (matched.Count == 0)
                            matched = FindMatchingAssetsInReleasesJson(listJson, @"(?i)\.(exe|msi)$");
                    }
                }
                catch { }
            }

            if (matched.Count > 0)
            {
                downloadUrl = matched[0].DownloadUrl;
                string ext = Path.GetExtension(matched[0].AssetName);
                if (ext.Equals(".msi", StringComparison.OrdinalIgnoreCase) || ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    installerExt = ext.ToLowerInvariant();
                AddLog($"[{def.Name}] Selected {matched[0].AssetName} ({matched[0].Tag})");
            }
        }

        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            _runner.LaunchDetached(def.Url);
            return new CompanionInstallResult { Id = def.Id, Name = def.Name, Ok = false, ExitCode = -1, Message = "No direct installer asset found — opened official download page.", OfficialUrl = def.Url };
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "UCC-Setup");
        Directory.CreateDirectory(tempDir);
        string file = Path.Combine(tempDir, $"{def.Id}-setup{installerExt}");

        AddLog($"[{def.Name}] Downloading official installer...");
        using var resp = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode)
        {
            _runner.LaunchDetached(def.Url);
            return new CompanionInstallResult { Id = def.Id, Name = def.Name, Ok = false, ExitCode = (int)resp.StatusCode, Message = $"HTTP {(int)resp.StatusCode} — opened official download page.", OfficialUrl = def.Url };
        }

        byte[] data = await resp.Content.ReadAsByteArrayAsync();
        bool isMsi = installerExt.Equals(".msi", StringComparison.OrdinalIgnoreCase);
        bool validHeader = data.Length >= 65536 && (isMsi
            ? (data[0] == 0xD0 && data[1] == 0xCF)
            : (data[0] == 0x4D && data[1] == 0x5A));
        // Verify PE/MZ or MSI Compound File header (reject HTML/challenge pages cleanly!)
        if (!validHeader)
        {
            _runner.LaunchDetached(def.Url);
            return new CompanionInstallResult { Id = def.Id, Name = def.Name, Ok = false, ExitCode = -1, Message = "Official host returned a web page instead of installer — opened official download page.", OfficialUrl = def.Url };
        }

        await File.WriteAllBytesAsync(file, data);
        AddLog($"[{def.Name}] Launching official setup wizard ({data.Length / (1024.0 * 1024.0):F1} MB)...");
        Process.Start(new ProcessStartInfo { FileName = file, UseShellExecute = true });

        return new CompanionInstallResult
        {
            Id = def.Id,
            Name = def.Name,
            Ok = true,
            ExitCode = 0,
            Message = "Official installer launched — complete the wizard, then click Rescan.",
            OfficialUrl = def.Url
        };
    }

    private async Task<CompanionInstallResult> InstallRenoDxBundleAsync(Def def)
    {
        string targetDir = Path.Combine(PcProfileManager.Current.GameToolsDir, @"tools\RenoDX");
        Directory.CreateDirectory(targetDir);

        // 1. Fetch official ReShade Addon setup archive dynamically from reshade.me (with fallback warning if homepage format changes)
        string reshadeUrl = "https://reshade.me/downloads/ReShade_Setup_6.9.1_Addon.exe";
        bool scrapedLatestReShade = false;
        try
        {
            string homeHtml = await Http.GetStringAsync("https://reshade.me/");
            var m = Regex.Match(homeHtml, @"(/downloads/ReShade_Setup_[\d.]+_Addon\.exe)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                reshadeUrl = "https://reshade.me" + m.Groups[1].Value;
                scrapedLatestReShade = true;
            }
        }
        catch { }
        if (!scrapedLatestReShade)
            AddLog($"[{def.Name}] Could not scrape latest ReShade Addon link from reshade.me — using verified fallback {reshadeUrl}.");

        string tmpSetup = Path.Combine(Path.GetTempPath(), "UCC-ReShade-Addon.exe");
        AddLog($"[{def.Name}] Downloading {reshadeUrl}...");
        await using (var rs = await Http.GetStreamAsync(reshadeUrl))
        await using (var fs = File.Create(tmpSetup))
            await rs.CopyToAsync(fs);

        // ReShade_Setup_*_Addon.exe is a PE self-extracting wrapper with an embedded ZIP payload starting at PK\x03\x04.
        // Slice from the embedded ZIP header so System.IO.Compression.ZipArchive opens it reliably without needing 7-Zip!
        byte[] sfxBytes = await File.ReadAllBytesAsync(tmpSetup);
        bool extractedAny = false;
        int searchPos = 0;
        while (searchPos <= sfxBytes.Length - 4)
        {
            int pk = -1;
            for (int i = searchPos; i <= sfxBytes.Length - 4; i++)
            {
                if (sfxBytes[i] == 0x50 && sfxBytes[i + 1] == 0x4B && sfxBytes[i + 2] == 0x03 && sfxBytes[i + 3] == 0x04)
                {
                    pk = i;
                    break;
                }
            }
            if (pk < 0) break;
            searchPos = pk + 4;
            try
            {
                using var ms = new MemoryStream(sfxBytes, pk, sfxBytes.Length - pk, writable: false);
                using var za = new ZipArchive(ms, ZipArchiveMode.Read);
                foreach (var entry in za.Entries)
                {
                    if (entry.Name.Equals("ReShade64.dll", StringComparison.OrdinalIgnoreCase) ||
                        entry.Name.Equals("ReShade32.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        entry.ExtractToFile(Path.Combine(targetDir, entry.Name), overwrite: true);
                        extractedAny = true;
                    }
                }
                if (extractedAny) break;
            }
            catch { }
        }
        if (!extractedAny)
        {
            // Fallback to 7-Zip CLI if present
            string? sz = FirstFile(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"7-Zip\7z.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"7-Zip\7z.exe"),
                PcProfileManager.Current.HydraSevenZipExe,
                PcProfileManager.FindOnLivePath("7z.exe"));
            if (!string.IsNullOrEmpty(sz))
            {
                await _runner.RunProcessAsync(sz, new[] { "e", "-y", $"-o{targetDir}", tmpSetup, "ReShade64.dll", "ReShade32.dll" }, 30000);
            }
        }
        try { File.Delete(tmpSetup); } catch { }

        // 2. Download official RenoDX Unreal & Unity generic HDR addons
        var addons = new (string FileName, string Url)[]
        {
            ("renodx-unrealengine.addon64", "https://clshortfuse.github.io/renodx/renodx-unrealengine.addon64"),
            ("renodx-unityengine.addon64", "https://notvoosh.github.io/renodx/renodx-unityengine.addon64"),
            ("renodx-unityengine.addon32", "https://notvoosh.github.io/renodx/renodx-unityengine.addon32")
        };
        int okAddons = 0;
        foreach (var (fn, url) in addons)
        {
            try
            {
                AddLog($"[{def.Name}] Downloading {fn}...");
                await using var s = await Http.GetStreamAsync(url);
                await using var d = File.Create(Path.Combine(targetDir, fn));
                await s.CopyToAsync(d);
                okAddons++;
            }
            catch (Exception ex)
            {
                AddLog($"[{def.Name}] Optional {fn} skipped: {ex.Message}");
            }
        }

        bool hasCore = File.Exists(Path.Combine(targetDir, "ReShade64.dll")) && okAddons > 0;
        return new CompanionInstallResult
        {
            Id = def.Id,
            Name = def.Name,
            Ok = hasCore,
            ExitCode = hasCore ? 0 : -1,
            Message = hasCore
                ? $"Installed ReShade64/32 + {okAddons} RenoDX HDR addon(s) into {targetDir}!"
                : "Could not finish downloading ReShade/RenoDX binaries.",
            OfficialUrl = def.Url
        };
    }

    // =========================================================================
    // UNIVERSAL PC READINESS & PORTABILITY DOCTOR (What works, what doesn't, why & 1-click fix!)
    // =========================================================================
    public object BuildPcReadinessReport(
        AiAssistantService ai,
        GameMetricsOverlayService overlay,
        HardwareAndTvService hwTv,
        GamesCoopAndOverlaysService games,
        CollectionsAndMusicDlService musicDl)
    {
        bool isJobActive;
        lock (_jobLock) isJobActive = _jobRunning;

        if (!isJobActive)
        {
            lock (_readinessCacheLock)
            {
                if (_cachedReadinessReport != null)
                {
                    if ((DateTime.UtcNow - _cachedReadinessUtc).TotalSeconds >= 60 && Interlocked.CompareExchange(ref _bgReadinessRunning, 1, 0) == 0)
                    {
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                var fresh = BuildPcReadinessReportCore(ai, overlay, hwTv, games, musicDl);
                                lock (_readinessCacheLock)
                                {
                                    _cachedReadinessReport = fresh;
                                    _cachedReadinessUtc = DateTime.UtcNow;
                                }
                            }
                            catch { }
                            finally { Interlocked.Exchange(ref _bgReadinessRunning, 0); }
                        });
                    }
                    return _cachedReadinessReport;
                }
            }
        }

        var report = BuildPcReadinessReportCore(ai, overlay, hwTv, games, musicDl);
        if (!isJobActive)
        {
            lock (_readinessCacheLock)
            {
                _cachedReadinessReport = report;
                _cachedReadinessUtc = DateTime.UtcNow;
            }
        }
        return report;
    }

    private object BuildPcReadinessReportCore(
        AiAssistantService ai,
        GameMetricsOverlayService overlay,
        HardwareAndTvService hwTv,
        GamesCoopAndOverlaysService games,
        CollectionsAndMusicDlService musicDl)
    {
        var defs = BuildDefs().ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        bool IsInstalled(string id) => defs.TryGetValue(id, out var d) && !string.IsNullOrEmpty(d.LocateExe());

        var tier = hwTv.GetHardwareTierProfile();
        var liveSnap = overlay.GetLiveSnapshot();
        using var aiDoc = JsonDocument.Parse(JsonSerializer.Serialize(ai.GetStatus(), UccJson.Web));
        var aiRoot = aiDoc.RootElement;
        bool llamaInstalled = aiRoot.TryGetProperty("llamaInstalled", out var li) && li.GetBoolean();
        int aiModelCount = aiRoot.TryGetProperty("installedModels", out var im) && im.ValueKind == JsonValueKind.Array ? im.GetArrayLength() : 0;
        string selectedAiModel = aiRoot.TryGetProperty("selectedModel", out var sm) ? (sm.GetString() ?? "") : "";
        double gpuVramGb = aiRoot.TryGetProperty("gpuVramGb", out var gv) ? gv.GetDouble() : tier.VramGb;
        string dlState = "", dlMsg = "", dlFile = "";
        if (aiRoot.TryGetProperty("download", out var dlEl) && dlEl.ValueKind == JsonValueKind.Object)
        {
            dlState = dlEl.TryGetProperty("state", out var ds) ? (ds.GetString() ?? "") : "";
            dlMsg = dlEl.TryGetProperty("message", out var dm) ? (dm.GetString() ?? "") : "";
            dlFile = dlEl.TryGetProperty("fileName", out var df) ? (df.GetString() ?? "") : "";
        }
        var (bestModelId, bestModelName) = AiAssistantService.PickBestCatalogModelForVram(gpuVramGb);

        var items = new List<object>();

        // 1) GPU & Native Silicon Telemetry (AMD ADL2 / NVIDIA NVML / Intel DXGI+PDH)
        bool hasNativeGpuSensors = liveSnap.AdlConnected || liveSnap.NvmlConnected || liveSnap.HwInfoConnected;
        string backendLabel = liveSnap.AdlConnected ? "AMD ADL2 Direct Silicon"
            : (liveSnap.NvmlConnected ? "NVIDIA NVML Direct Silicon"
            : (liveSnap.HwInfoConnected ? "HWiNFO64 Shared Memory" : "Windows DXGI + PDH"));
        if (hasNativeGpuSensors)
        {
            string cpuNote = liveSnap.HwInfoConnected
                ? "CPU Tctl/Tdie & +12V also LIVE via HWiNFO64 SM2."
                : "GPU temps, clocks, power & VRAM stealers work with zero extra apps (open HWiNFO64 SM2 anytime if you also want CPU die temp & +12V).";
            items.Add(new
            {
                id = "gpu_telemetry", category = "Hardware & Overlay", title = $"GPU Silicon Telemetry ({tier.GpuName})",
                status = "ready",
                summary = $"Live via {backendLabel} • {gpuVramGb:0.#} GB VRAM • {cpuNote}",
                whatDoesntWork = "", why = "", steps = Array.Empty<string>(),
                fixAction = "", fixLabel = "", tab = "tab-perf"
            });
        }
        else
        {
            bool hwInstalled = IsInstalled("hwinfo");
            items.Add(new
            {
                id = "gpu_telemetry", category = "Hardware & Overlay", title = $"GPU & CPU Thermal Sensors ({tier.GpuName})",
                status = "action_needed",
                summary = $"VRAM ({gpuVramGb:0.#} GB), GPU 3D % & VRAM Stealers work natively via Windows DXGI+PDH.",
                whatDoesntWork = "GPU/CPU temperatures (°C), wattage (W), and fan speeds are not shown in the overlay yet.",
                why = $"Detected {tier.GpuVendor} adapter without direct AMD ADL2 / NVIDIA NVML telemetry, and HWiNFO64 Shared Memory (SM2) is currently off.",
                steps = new[]
                {
                    hwInstalled ? "1. Click '1-Click Launch HWiNFO64' below." : "1. Click '1-Click Install HWiNFO64' below.",
                    "2. In HWiNFO64 Settings → tick 'Shared Memory Support' and click OK.",
                    "3. Leave HWiNFO64 Sensors minimized in your system tray."
                },
                fixAction = hwInstalled ? "launch_hwinfo" : "install_tool:hwinfo",
                fixLabel = hwInstalled ? "1-Click Launch HWiNFO64" : "1-Click Install HWiNFO64",
                tab = "tab-perf"
            });
        }

        // 2) In-Game FPS, 1% Low & Frame-Time Graph (RTSS)
        bool rtssInstalled = IsInstalled("rtss");
        bool rtssRunning = liveSnap.RtssConnected || ActiveProcessSnapshotService.IsProcessRunning("RTSS");
        if (rtssRunning)
        {
            items.Add(new
            {
                id = "fps_overlay", category = "Hardware & Overlay", title = "In-Game FPS, 1% Low & Stutter Analyzer (RTSS)",
                status = "ready",
                summary = "RivaTuner Statistics Server is running — live FPS, 1% Low, 0.1% Low & frame-time graph ready (Ctrl+Alt+O).",
                whatDoesntWork = "", why = "", steps = Array.Empty<string>(),
                fixAction = "", fixLabel = "", tab = "tab-perf"
            });
        }
        else
        {
            items.Add(new
            {
                id = "fps_overlay", category = "Hardware & Overlay", title = "In-Game FPS, 1% Low & Stutter Analyzer (RTSS)",
                status = "action_needed",
                summary = "Desktop CPU/GPU/VRAM/RAM overlay works right now, awaiting RTSS for 3D game FPS percentiles.",
                whatDoesntWork = "In-game live FPS, 1% Low, 0.1% Low, frame-time sparkline, and per-game stutter session recording won't populate yet.",
                why = rtssInstalled
                    ? "RivaTuner Statistics Server (RTSS) is installed on this PC, but it is not currently running."
                    : "RivaTuner Statistics Server (RTSS) is not installed on this PC yet.",
                steps = rtssInstalled
                    ? new[] { "1. Click '1-Click Launch RTSS' below (it stays quietly in the Windows tray).", "2. Launch any 3D game and press Ctrl+Alt+O to toggle the overlay." }
                    : new[] { "1. Click '1-Click Install RTSS' below (installs automatically via winget).", "2. Click 'Launch RTSS' once installed so UCC reads frame times automatically." },
                fixAction = rtssInstalled ? "launch_rtss" : "install_tool:rtss",
                fixLabel = rtssInstalled ? "1-Click Launch RTSS" : "1-Click Install RTSS",
                tab = "tab-perf"
            });
        }

        // 3) Local AI Copilot (llama.cpp Vulkan + GPU-matched GGUF model)
        if (llamaInstalled && aiModelCount > 0)
        {
            items.Add(new
            {
                id = "ai_copilot", category = "AI Assistant", title = "Local AI Copilot (Vulkan GPU Engine + Model)",
                status = "ready",
                summary = $"Ready with {aiModelCount} local model(s) (Active: {selectedAiModel}) • 0 MB idle VRAM when not chatting.",
                whatDoesntWork = "", why = "", steps = Array.Empty<string>(),
                fixAction = "", fixLabel = "", tab = "tab-assistant"
            });
        }
        else
        {
            bool isDl = dlState == "downloading";
            string whyAi = !llamaInstalled && aiModelCount == 0
                ? $"Neither llama.cpp Vulkan nor a local .gguf model is installed yet (auto-matched model for your {gpuVramGb:0.#} GB GPU: {bestModelName})."
                : (!llamaInstalled
                    ? "A .gguf model is on disk, but llama.cpp Vulkan (llama-server.exe) is not installed yet."
                    : (isDl
                        ? $"Currently downloading {dlFile}: {dlMsg}"
                        : $"llama.cpp Vulkan is installed, but no complete .gguf model is in LocalAI\\models yet (recommended for {gpuVramGb:0.#} GB VRAM: {bestModelName})."));
            items.Add(new
            {
                id = "ai_copilot", category = "AI Assistant", title = $"Local AI Copilot — Matched for {gpuVramGb:0.#} GB VRAM",
                status = "action_needed",
                summary = isDl ? $"Downloading {dlFile}: {dlMsg}" : $"Best fit for {tier.GpuName}: {bestModelName}",
                whatDoesntWork = "AI Copilot chat, recommendations, web research, and local game-stutter fix summaries cannot run until the engine & model finish downloading.",
                why = whyAi,
                steps = new[]
                {
                    $"1. Click '1-Click Auto-Setup AI ({bestModelName})' below.",
                    "2. UCC automatically downloads llama.cpp Vulkan (works on NVIDIA, AMD & Intel) + the right GGUF model for your GPU VRAM.",
                    "3. Open the AI Assistant tab anytime to watch live download speed or pause/resume."
                },
                fixAction = isDl ? "" : "auto_setup_ai",
                fixLabel = isDl ? "Downloading AI Model…" : $"1-Click Auto-Setup AI ({bestModelName.Split('(')[0].Trim()})",
                tab = "tab-assistant"
            });
        }

        // 4) SmartCinema 4K HDR Media Player (mpv / MPC-HC / VLC)
        bool hasMpv = IsInstalled("mpv");
        bool hasAnyPlayer = hasMpv || IsInstalled("mpchc") || IsInstalled("vlc");
        if (hasMpv)
        {
            items.Add(new
            {
                id = "cinema_player", category = "Cinema & Media", title = "SmartCinema Neural 4K HDR Player (mpv)",
                status = "ready",
                summary = "mpv Player installed — 10-bit HDR passthrough, FSRCNNX Neural 4K upscaling & auto-resume active.",
                whatDoesntWork = "", why = "", steps = Array.Empty<string>(),
                fixAction = "", fixLabel = "", tab = "tab-cinema"
            });
        }
        else
        {
            items.Add(new
            {
                id = "cinema_player", category = "Cinema & Media", title = "SmartCinema Neural 4K HDR Player (mpv)",
                status = "action_needed",
                summary = hasAnyPlayer ? "Backup player (MPC-HC/VLC) found, mpv missing for Neural 4K shaders." : "No external 4K HDR video player installed yet.",
                whatDoesntWork = hasAnyPlayer
                    ? "Movies can play in your backup player, but mpv Neural 4K shader upscaling & watch-later resume won't engage."
                    : "Clicking Play on Movies or TV Series cannot open SmartCinema video playback yet.",
                why = "mpv.exe was not found on this PC.",
                steps = new[]
                {
                    "1. Click '1-Click Install mpv Player' below.",
                    "2. UCC links mpv.exe into pc-profile.json automatically with zero restart."
                },
                fixAction = "install_tool:mpv",
                fixLabel = "1-Click Install mpv Player",
                tab = "tab-cinema"
            });
        }

        // 5) Core Media & Archive CLI Tools (yt-dlp + ffmpeg + 7-Zip)
        var missingCli = new List<string>();
        if (!IsInstalled("ytdlp")) missingCli.Add("yt-dlp");
        if (!IsInstalled("ffmpeg")) missingCli.Add("FFmpeg");
        if (!IsInstalled("7zip")) missingCli.Add("7-Zip");
        if (missingCli.Count == 0)
        {
            items.Add(new
            {
                id = "media_tools", category = "Cinema & Media", title = "Music Downloader, Audio Probing & Archive Tools",
                status = "ready",
                summary = "yt-dlp, FFmpeg, and 7-Zip are all installed and linked.",
                whatDoesntWork = "", why = "", steps = Array.Empty<string>(),
                fixAction = "", fixLabel = "", tab = "tab-music"
            });
        }
        else
        {
            items.Add(new
            {
                id = "media_tools", category = "Cinema & Media", title = $"Core Media & Archive Tools (Missing: {string.Join(", ", missingCli)})",
                status = "action_needed",
                summary = $"{3 - missingCli.Count}/3 core CLI tools installed.",
                whatDoesntWork = "YouTube/OST music downloads (yt-dlp), FLAC/audio track transcoding & screenshots (FFmpeg), or .7z/.rar archive extraction (7-Zip) won't work until installed.",
                why = $"Missing on this PC: {string.Join(", ", missingCli)}.",
                steps = new[]
                {
                    "1. Click '1-Click Install Missing Core Tools' below.",
                    "2. Wait ~20–45 seconds while winget installs and auto-links them."
                },
                fixAction = "install_core_cli",
                fixLabel = "1-Click Install Missing Core Tools",
                tab = "tab-music"
            });
        }

        // 6) PC Game Libraries (Steam / Playnite / Local Vaults)
        int gameCount = 0;
        try { gameCount = games.GetFastReadinessGameCount(); } catch { }
        if (gameCount > 0)
        {
            items.Add(new
            {
                id = "games_library", category = "Libraries", title = "Games Library Discovery (Steam / Playnite / Local)",
                status = "ready",
                summary = $"Auto-detected {gameCount} game(s) across Steam, Playnite & local game drives.",
                whatDoesntWork = "", why = "", steps = Array.Empty<string>(),
                fixAction = "", fixLabel = "", tab = "tab-games"
            });
        }
        else
        {
            items.Add(new
            {
                id = "games_library", category = "Libraries", title = "Games Library Discovery",
                status = "action_needed",
                summary = "0 games detected so far on this PC.",
                whatDoesntWork = "The Games tab, Co-Op Lounge, and AI game recommendations have no local games to display yet.",
                why = $"No Steam libraryfolders.vdf, Playnite database, or Games folder was found under '{PcProfileManager.Current.PrimaryGameVault}'.",
                steps = new[]
                {
                    "1. Install/sign into Steam or put games inside a 'Games' folder on any drive.",
                    "2. Click '1-Click Re-Scan Drives & Steam' below (or set your custom folder in Machine Profile)."
                },
                fixAction = "autodetect_profile",
                fixLabel = "1-Click Re-Scan Drives & Steam",
                tab = "tab-setup"
            });
        }

        // 7) Movies, TV Series & Music Folders
        var prof = PcProfileManager.Current;
        bool hasFilmDir = !string.IsNullOrWhiteSpace(prof.PrimaryFilmDir) && Directory.Exists(prof.PrimaryFilmDir);
        bool hasTvDir = prof.SeriesRoots.Any(Directory.Exists);
        bool hasMusicDir = !string.IsNullOrWhiteSpace(musicDl.LibraryRootDir) && Directory.Exists(musicDl.LibraryRootDir);
        if (hasFilmDir && hasTvDir && hasMusicDir)
        {
            items.Add(new
            {
                id = "media_folders", category = "Libraries", title = "Movies, TV Series & Music Library Folders",
                status = "ready",
                summary = $"Movies: {prof.PrimaryFilmDir} • Music: {musicDl.LibraryRootDir}",
                whatDoesntWork = "", why = "", steps = Array.Empty<string>(),
                fixAction = "", fixLabel = "", tab = "tab-cinema"
            });
        }
        else
        {
            var missingDirs = new List<string>();
            if (!hasFilmDir) missingDirs.Add("Movies");
            if (!hasTvDir) missingDirs.Add("TV Series");
            if (!hasMusicDir) missingDirs.Add("Music");
            items.Add(new
            {
                id = "media_folders", category = "Libraries", title = $"Media Library Folders ({string.Join(", ", missingDirs)} not set up)",
                status = "action_needed",
                summary = "Standard media folders haven't been created on this PC yet.",
                whatDoesntWork = $"New downloads and library scans for {string.Join(", ", missingDirs)} don't have a dedicated home folder yet (Downloads folder is still scanned automatically).",
                why = $"Configured path(s) do not exist on disk yet on {prof.MachineName}.",
                steps = new[]
                {
                    "1. Click '1-Click Create Standard Media Folders' below to create & link Videos\\Movies, Videos\\TV Series & Music\\UCC Library automatically.",
                    "2. Or pick any existing external/SSD drive folders in Download Locations below."
                },
                fixAction = "create_media_folders",
                fixLabel = "1-Click Create Standard Media Folders",
                tab = "tab-setup"
            });
        }

        // 8) qBittorrent Live Queue & Zero-Seed Automation
        bool qbitInstalled = IsInstalled("qbittorrent");
        var (qbitWebUi, qbitNoSeed) = DownloadsTrackerService.ReadQbitIniFlags();
        if (qbitInstalled && qbitWebUi && qbitNoSeed)
        {
            items.Add(new
            {
                id = "qbittorrent", category = "Downloads", title = "qBittorrent Live Queue & Zero-Seed Auto-Remove",
                status = "ready",
                summary = "Installed with localhost WebUI (:8080) + GlobalMaxRatio=0 No-Seed protection active.",
                whatDoesntWork = "", why = "", steps = Array.Empty<string>(),
                fixAction = "", fixLabel = "", tab = "tab-downloads"
            });
        }
        else if (qbitInstalled)
        {
            items.Add(new
            {
                id = "qbittorrent", category = "Downloads", title = "qBittorrent Live Progress & Zero-Seed Rule",
                status = "action_needed",
                summary = $"qBittorrent is installed (WebUI: {(qbitWebUi ? "ON" : "OFF")}, No-Seed: {(qbitNoSeed ? "ON" : "OFF")}).",
                whatDoesntWork = "Downloads & Queue Manager cannot display live torrent speed/progress bars or pause/resume torrents inside UCC until localhost WebUI + No-Seed is enabled.",
                why = "qBittorrent's localhost WebUI (:8080) or GlobalMaxRatio=0 No-Seed flag is not enabled in qBittorrent.ini yet.",
                steps = new[]
                {
                    "1. Click '1-Click Enable WebUI + No-Seed' below.",
                    "2. UCC safely writes localhost-only WebUI + Ratio=0 Auto-Remove into qBittorrent.ini and restarts qBittorrent if open."
                },
                fixAction = "enable_qbit_webui",
                fixLabel = "1-Click Enable WebUI + No-Seed",
                tab = "tab-downloads"
            });
        }
        else
        {
            items.Add(new
            {
                id = "qbittorrent", category = "Downloads", title = "qBittorrent Client (Optional Torrent Engine)",
                status = "optional_hardware",
                summary = "Not installed — Built-in MonoTorrent (No-Seed), Direct HTTP, Steam & Music yt-dlp downloads already work without qBittorrent.",
                whatDoesntWork = "External qBittorrent WebUI live sync is optional (UCC's built-in MonoTorrent engine handles magnet/.torrent downloads automatically).",
                why = "qBittorrent is not installed on this PC.",
                steps = new[]
                {
                    "1. Click '1-Click Install qBittorrent' if you want torrent support.",
                    "2. Then click 'Enable WebUI + No-Seed' once so torrents never seed after finishing."
                },
                fixAction = "install_tool:qbittorrent",
                fixLabel = "1-Click Install qBittorrent",
                tab = "tab-downloads"
            });
        }

        // 9) Equalizer APO Parametric Headphone EQ & Mic DSP
        string apoCfgDir = UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
        bool apoInstalled = Directory.Exists(apoCfgDir);
        bool apoWritable = false;
        if (apoInstalled)
        {
            try
            {
                string probe = Path.Combine(apoCfgDir, ".ucc_write_probe");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                apoWritable = true;
            }
            catch { apoWritable = false; }
        }
        if (apoInstalled && apoWritable)
        {
            items.Add(new
            {
                id = "audio_eq", category = "Audio & Displays", title = "System-Wide Headphone Parametric EQ & Mic DSP",
                status = "ready",
                summary = "Equalizer APO is installed and unlocked for instant zero-UAC EQ & Mic DSP switching.",
                whatDoesntWork = "", why = "", steps = Array.Empty<string>(),
                fixAction = "", fixLabel = "", tab = "tab-audio"
            });
        }
        else if (apoInstalled)
        {
            items.Add(new
            {
                id = "audio_eq", category = "Audio & Displays", title = "Equalizer APO Live EQ Folder Permission",
                status = "action_needed",
                summary = "Equalizer APO is installed, but Windows Program Files write lock blocks non-admin EQ edits.",
                whatDoesntWork = "Volume, mute, and audio device switching work, but changing 4-band Parametric EQ curves or Studio Mic DSP will fail with Access Denied.",
                why = $"Windows restricts '{apoCfgDir}' until user write permission is granted once.",
                steps = new[]
                {
                    "1. Click '1-Click Unlock Equalizer APO Folder (UAC)' below and click Yes on the Windows prompt once.",
                    "2. Make sure your headphones & mic are ticked inside Equalizer APO Configurator."
                },
                fixAction = "grant_eqapo_access",
                fixLabel = "1-Click Unlock Equalizer APO Folder (UAC)",
                tab = "tab-audio"
            });
        }
        else
        {
            items.Add(new
            {
                id = "audio_eq", category = "Audio & Displays", title = "Equalizer APO (Optional Parametric EQ & Mic DSP)",
                status = "optional_hardware",
                summary = "Standard Windows volume, mute, device switching & stereo speaker test work out of the box.",
                whatDoesntWork = "4-band Parametric Headphone EQ, HeSuVi 7.1 binaural rooms, and Studio Mic EQ/RNNoise require Equalizer APO.",
                why = "Equalizer APO is not installed on this PC.",
                steps = new[]
                {
                    "1. Click '1-Click Install Equalizer APO' below to launch the official setup.",
                    "2. In the Configurator popup, tick your headphones & microphone and reboot once.",
                    "3. Return here and click 'Unlock Equalizer APO Folder' once for zero-UAC live presets."
                },
                fixAction = "install_tool:eqapo",
                fixLabel = "1-Click Install Equalizer APO",
                tab = "tab-audio"
            });
        }

        // 10) Multi-Display & Smart TV Topology
        int screens = System.Windows.Forms.Screen.AllScreens.Length;
        bool hasLgTv = File.Exists(UniversalPlatformResolver.ResolveLgTvCompanionConfigPath()) || !string.IsNullOrWhiteSpace(prof.LgTvMac);
        if (screens >= 2 || hasLgTv)
        {
            items.Add(new
            {
                id = "display_topology", category = "Audio & Displays", title = "Multi-Display & Couch TV Topology",
                status = "ready",
                summary = $"{screens} active display(s){(hasLgTv ? " + Paired LG webOS Smart TV Wake-on-LAN" : "")} • Windows HDR & DisplaySwitch ready.",
                whatDoesntWork = "", why = "", steps = Array.Empty<string>(),
                fixAction = "", fixLabel = "", tab = "tab-displays"
            });
        }
        else
        {
            items.Add(new
            {
                id = "display_topology", category = "Audio & Displays", title = "Single-Monitor Mode (Couch TV / 2nd Screen Optional)",
                status = "optional_hardware",
                summary = $"Primary display ({tier.ActiveWidth}×{tier.ActiveHeight} @ {tier.ActiveHz}Hz) & Windows HDR controls work natively.",
                whatDoesntWork = "Couch TV switching, Dual-Screen Split Co-Op, and LG webOS TV remote buttons are inactive.",
                why = "Only 1 monitor is currently connected to this PC and no LG webOS Smart TV is paired.",
                steps = new[]
                {
                    "1. No action needed for single-monitor desk gaming & cinema!",
                    "2. If you connect a 2nd monitor or HDMI TV later, Couch TV & Multi-Display modes unlock automatically.",
                    "3. For LG webOS TVs on Wi-Fi/LAN, install 'LGTV Companion' below to enable automatic Wake-on-LAN."
                },
                fixAction = "",
                fixLabel = "",
                tab = "tab-displays"
            });
        }

        int readyCnt = 0, actionCnt = 0, optCnt = 0;
        foreach (dynamic it in items)
        {
            string st = it.status;
            if (st == "ready") readyCnt++;
            else if (st == "action_needed") actionCnt++;
            else optCnt++;
        }

        var essentialIds = new[] { "mpv", "ytdlp", "ffmpeg", "7zip", "rtss", "llamacpp" }
            .Where(id => !IsInstalled(id))
            .ToList();

        return new
        {
            ok = true,
            machineName = prof.MachineName,
            isOwnerRig = tier.IsOwnerRig,
            gpuName = tier.GpuName,
            gpuVendor = tier.GpuVendor,
            gpuVramGb = Math.Round(gpuVramGb, 1),
            cpuName = tier.CpuName,
            telemetryBackend = backendLabel,
            readyCount = readyCnt,
            actionNeededCount = actionCnt,
            optionalCount = optCnt,
            totalCount = items.Count,
            recommendedAiModelId = bestModelId,
            recommendedAiModelName = bestModelName,
            essentialMissingIds = essentialIds,
            canOneClickEssentialSetup = essentialIds.Count > 0 || aiModelCount == 0 || !hasFilmDir || !hasTvDir || !hasMusicDir,
            job = GetJobStatusInternal(),
            items
        };
    }

    public async Task<object> RunReadinessAutoFixAsync(
        string action,
        AiAssistantService ai,
        GameMetricsOverlayService overlay,
        CollectionsAndMusicDlService musicDl)
    {
        InvalidateReadinessCache();
        string act = (action ?? "").Trim();
        if (string.IsNullOrEmpty(act)) return new { ok = false, message = "Missing fix action." };

        if (act.StartsWith("install_tool:", StringComparison.OrdinalIgnoreCase))
        {
            string toolId = act["install_tool:".Length..].Trim();
            return StartInstallSingle(toolId);
        }

        switch (act.ToLowerInvariant())
        {
            case "install_essentials":
            {
                var msgs = new List<string>();
                // 1) Create standard media folders if missing
                var p = PcProfileManager.Current;
                bool profDirty = false;
                string stdMovies = Path.Combine(p.UserProfileDir, "Videos", "Movies");
                string stdSeries = Path.Combine(p.UserProfileDir, "Videos", "TV Series");
                string stdMusic = string.IsNullOrWhiteSpace(p.MusicLibraryDir) ? Path.Combine(p.UserProfileDir, "Music", "UCC Library") : p.MusicLibraryDir;
                if (string.IsNullOrWhiteSpace(p.PrimaryFilmDir) || !Directory.Exists(p.PrimaryFilmDir))
                {
                    Directory.CreateDirectory(stdMovies);
                    p.PrimaryFilmDir = stdMovies;
                    if (!p.FilmRoots.Contains(stdMovies, StringComparer.OrdinalIgnoreCase)) p.FilmRoots.Add(stdMovies);
                    profDirty = true;
                }
                if (!p.SeriesRoots.Any(Directory.Exists))
                {
                    Directory.CreateDirectory(stdSeries);
                    if (!p.SeriesRoots.Contains(stdSeries, StringComparer.OrdinalIgnoreCase)) p.SeriesRoots.Add(stdSeries);
                    profDirty = true;
                }
                if (!Directory.Exists(stdMusic))
                {
                    Directory.CreateDirectory(stdMusic);
                    p.MusicLibraryDir = stdMusic;
                    profDirty = true;
                }
                if (profDirty)
                {
                    PcProfileManager.Save(p);
                    msgs.Add("Created & linked Movies/TV/Music folders");
                }

                // 2) Queue missing essential companions (mpv, ytdlp, ffmpeg, 7zip, rtss, llamacpp)
                var batchRes = StartInstallBatch(new[] { "mpv", "ytdlp", "ffmpeg", "7zip", "rtss", "llamacpp" });
                msgs.Add("Queued essential companion tools");

                // 3) Start GPU-matched GGUF model download if no model exists yet
                var aiAuto = ai.StartAutoBestModelDownload();
                using var ad = JsonDocument.Parse(JsonSerializer.Serialize(aiAuto));
                if (ad.RootElement.TryGetProperty("message", out var am))
                    msgs.Add(am.GetString() ?? "");

                return new { ok = true, started = true, message = string.Join(" • ", msgs.Where(s => !string.IsNullOrWhiteSpace(s))), batch = batchRes };
            }
            case "auto_setup_ai":
            {
                var parts = new List<string>();
                var llamaDef = BuildDefs().FirstOrDefault(d => d.Id == "llamacpp");
                bool startedJob = false;
                if (llamaDef != null && string.IsNullOrEmpty(llamaDef.LocateExe()))
                {
                    StartInstallSingle("llamacpp");
                    startedJob = true;
                    parts.Add("Installing llama.cpp Vulkan engine");
                }
                var dlRes = ai.StartAutoBestModelDownload();
                using var dd = JsonDocument.Parse(JsonSerializer.Serialize(dlRes));
                if (dd.RootElement.TryGetProperty("message", out var mEl) && !string.IsNullOrWhiteSpace(mEl.GetString()))
                    parts.Add(mEl.GetString()!);
                return new { ok = true, started = startedJob, message = string.Join(" + ", parts) };
            }
            case "install_core_cli":
                return StartInstallBatch(new[] { "7zip", "ffmpeg", "ytdlp" });
            case "launch_rtss":
                return LaunchCompanion("rtss");
            case "launch_hwinfo":
                return LaunchCompanion("hwinfo");
            case "create_media_folders":
            {
                var p = PcProfileManager.Current;
                string stdMovies = !string.IsNullOrWhiteSpace(p.PrimaryFilmDir) ? p.PrimaryFilmDir : Path.Combine(p.UserProfileDir, "Videos", "Movies");
                string stdSeries = p.SeriesRoots.FirstOrDefault() ?? Path.Combine(p.UserProfileDir, "Videos", "TV Series");
                string stdMusic = !string.IsNullOrWhiteSpace(p.MusicLibraryDir) ? p.MusicLibraryDir : Path.Combine(p.UserProfileDir, "Music", "UCC Library");
                Directory.CreateDirectory(stdMovies);
                Directory.CreateDirectory(stdSeries);
                Directory.CreateDirectory(stdMusic);
                p.PrimaryFilmDir = stdMovies;
                if (!p.FilmRoots.Contains(stdMovies, StringComparer.OrdinalIgnoreCase)) p.FilmRoots.Add(stdMovies);
                if (!p.SeriesRoots.Contains(stdSeries, StringComparer.OrdinalIgnoreCase)) p.SeriesRoots.Add(stdSeries);
                p.MusicLibraryDir = stdMusic;
                PcProfileManager.Save(p);
                return new { ok = true, message = $"Created & linked folders: {stdMovies}, {stdSeries}, and {stdMusic}." };
            }
            case "autodetect_profile":
            {
                var fresh = PcProfileManager.ReAutoDetectAndSave();
                return new { ok = true, message = $"Re-scanned drives & Steam libraries (Primary vault: {fresh.PrimaryGameVault})." };
            }
            case "enable_qbit_webui":
                return await DownloadsTrackerService.RestartQbittorrentAndEnableAsync(_runner);
            case "open_eqapo_configurator":
            {
                string cfgExe = UniversalPlatformResolver.ResolveEqualizerApoConfiguratorExe();
                if (!File.Exists(cfgExe)) return new { ok = false, message = "Equalizer APO DeviceSelector.exe / Configurator.exe not found." };
                _runner.LaunchDetached(cfgExe);
                return new { ok = true, message = "Opened Equalizer APO Device Selector — tick your headphones & microphone if needed." };
            }
            case "grant_eqapo_access":
            {
                string apoDir = UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
                if (!Directory.Exists(apoDir)) return new { ok = false, message = "Equalizer APO is not installed yet." };
                // Locale-independent Built-in Users SID (*S-1-5-32-545) works on English, German, Turkish & all Windows locales!
                var psi = new ProcessStartInfo
                {
                    FileName = "icacls.exe",
                    Arguments = $"\"{apoDir}\" /grant \"*S-1-5-32-545:(OI)(CI)M\" /T",
                    Verb = "runas",
                    UseShellExecute = true
                };
                using var p = Process.Start(psi);
                if (p != null) await p.WaitForExitAsync();
                return new { ok = p?.ExitCode == 0, message = p?.ExitCode == 0 ? "Unlocked Equalizer APO config folder! Live zero-UAC EQ & Mic DSP switching is now ready." : "UAC prompt was cancelled or icacls returned non-zero." };
            }
            default:
                return new { ok = false, message = $"Unknown readiness fix action '{act}'." };
        }
    }

    public async Task<object> ConfigureMpvForHardwareAsync(string? overrideTier = null, bool forceRewrite = false)
    {
        string mpvDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mpv");
        string shadersDir = Path.Combine(mpvDir, "shaders");
        Directory.CreateDirectory(shadersDir);

        var hw = _hwTv?.GetHardwareTierProfile();
        double vramGb = hw?.VramGb ?? 8;
        bool isDiscrete = hw?.IsDiscreteGpu ?? true;
        string tier = SelectMpvQualityTier(vramGb, isDiscrete, overrideTier);

        var neededShaders = tier == "ultra"
            ? new (string FileName, string Url)[]
            {
                ("FSRCNNX_x2_16-0-4-1.glsl", "https://github.com/igv/FSRCNN-TensorFlow/releases/download/1.1/FSRCNNX_x2_16-0-4-1.glsl"),
                ("KrigBilateral.glsl", "https://gist.githubusercontent.com/igv/a015fc885d5c22e6891820ad89555637/raw/KrigBilateral.glsl"),
                ("SSimDownscaler.glsl", "https://gist.githubusercontent.com/igv/36508af3ffc84410fe39761d6969be10/raw/SSimDownscaler.glsl")
            }
            : (tier == "balanced"
                ? new (string FileName, string Url)[]
                {
                    ("KrigBilateral.glsl", "https://gist.githubusercontent.com/igv/a015fc885d5c22e6891820ad89555637/raw/KrigBilateral.glsl")
                }
                : Array.Empty<(string, string)>());

        int downloaded = 0;
        foreach (var (fn, url) in neededShaders)
        {
            string dest = Path.Combine(shadersDir, fn);
            if (File.Exists(dest) && new FileInfo(dest).Length > 2000) continue;
            try
            {
                byte[] bytes = await Http.GetByteArrayAsync(url);
                if (bytes.Length > 2000)
                {
                    await File.WriteAllBytesAsync(dest, bytes);
                    downloaded++;
                }
            }
            catch { }
        }

        string confPath = Path.Combine(mpvDir, "mpv.conf");
        bool wroteConf = false;
        if (forceRewrite || !File.Exists(confPath))
        {
            if (File.Exists(confPath) && forceRewrite)
            {
                try { File.Copy(confPath, confPath + ".ucc_bak", overwrite: true); } catch { }
            }
            int peakNits = PcProfileManager.Current.PeakNitsDesk4k;
            var custProf = _userCustom?.GetRawStateSnapshot().Profile;
            string conf = BuildHardwareMatchedMpvConfig(tier, peakNits, hw?.IsOwnerRig == true, custProf?.PreferredAudioLang, custProf?.PreferredSubtitleLang);
            await File.WriteAllTextAsync(confPath, conf, new System.Text.UTF8Encoding(false));
            wroteConf = true;
        }
        else
        {
            wroteConf = CinemaAndSystemService.PatchMpvConfForZeroFlash240Hz(confPath);
        }
        CinemaAndSystemService.EnsureMediaPlayersVrrOptOut(force: true);

        string tierLabel = tier switch
        {
            "ultra" => "Ultra Neural 4K HDR (10+ GB GPU)",
            "balanced" => "Balanced 6–9 GB GPU Quality",
            _ => "Smooth Laptop / iGPU Zero-Drop"
        };
        InvalidateReadinessCache();
        return new
        {
            ok = File.Exists(confPath),
            tier,
            tierLabel,
            downloadedShaders = downloaded,
            message = $"mpv configured for {tierLabel} ({(wroteConf ? "wrote hardware-matched mpv.conf" : "kept existing custom mpv.conf")}, {downloaded} shader(s) installed)."
        };
    }

    /// <summary>
    /// Single-button Out-of-the-Box Setup for non-tech-savvy Friends:
    /// 1) Creates/links smart Games/Movies/TV/Music folders on their best drive
    /// 2) Installs &amp; auto-configures essential media, game extraction, AI &amp; optional Mods/HDR companions
    /// 3) Auto-downloads VRAM-matched local AI model
    /// 4) Runs safe, 100% undoable PC, Display, Audio &amp; Installed Games optimization
    /// </summary>
    public async Task<object> RunFriendOneClickSetupAsync(
        bool includeModsAndHdr,
        bool includePcAutoOptimize,
        AiAssistantService ai,
        UniversalAutoOptimizerService autoOpt)
    {
        InvalidateReadinessCache();
        var msgs = new List<string>();
        var p = PcProfileManager.Current;
        PcProfileManager.EnsureDefaultMediaFoldersExist(p);
        PcProfileManager.Save(p);
        msgs.Add($"Ready folders: Games ({p.PrimaryGameVault}), Movies ({p.PrimaryFilmDir}), TV ({p.SeriesRoots.FirstOrDefault()}), Music ({p.MusicLibraryDir})");

        var toolIds = new List<string> { "7zip", "ffmpeg", "ytdlp", "mpv", "rtss", "llamacpp" };
        if (includeModsAndHdr)
        {
            toolIds.Add("vortex");
            toolIds.Add("renodx_kit");
        }
        var batchRes = StartInstallBatch(toolIds);
        msgs.Add($"Queued {toolIds.Count} hardware-matched companion tool(s)");

        try
        {
            var aiAuto = ai.StartAutoBestModelDownload();
            using var ad = JsonDocument.Parse(JsonSerializer.Serialize(aiAuto));
            if (ad.RootElement.TryGetProperty("message", out var am) && !string.IsNullOrWhiteSpace(am.GetString()))
                msgs.Add(am.GetString()!);
        }
        catch { }

        if (includePcAutoOptimize)
        {
            try
            {
                var optRes = await autoOpt.RunFullPcGamesAndDevicesAutoOptimizeAsync(
                    includeOsAndPower: true,
                    includeDevices: true,
                    includeAllGames: true,
                    unpackDormantSfx: true);
                using var od = JsonDocument.Parse(JsonSerializer.Serialize(optRes));
                if (od.RootElement.TryGetProperty("message", out var om) && !string.IsNullOrWhiteSpace(om.GetString()))
                    msgs.Add(om.GetString()!);
            }
            catch { }
        }

        return new
        {
            ok = true,
            started = true,
            queuedTools = toolIds,
            batch = batchRes,
            message = string.Join(" • ", msgs)
        };
    }
}
