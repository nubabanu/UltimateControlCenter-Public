using System.Text.Json;
using System.Net;
using System.Net.NetworkInformation;

namespace UltimateControlCenter.Services;

// Keep installation and update eligibility independent of evidence of actual use.
// Only the open Companion Tools panel requests this read-only snapshot.
public sealed partial class CompanionSetupService
{
    internal sealed record CompanionObservation(string Level, string Detail, string Purpose, string Check);
    internal static readonly IReadOnlyDictionary<string,(string Purpose,string Check)> Checks =
        new Dictionary<string,(string,string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["7zip"] = ("Unpack a game archive when the installer requests it.",
                "Use a small test archive, extract it into an empty folder and compare file hashes."),
            ["ffmpeg"] = ("Inspect video streams, extract subtitles and create thumbnails.",
                "Check one film with ffprobe and decode a frame. Confirm the selected stream and color metadata."),
            ["ytdlp"] = ("Fetch supported online media on request.",
                "Check the selected format and output of a permitted download. An installed executable cannot verify a remote service."),
            ["qbittorrent"] = ("Send downloads to the client and read queue progress through its WebUI.",
                "Compare a local queue entry with Downloads. Saved WebUI preferences do not prove a live connection."),
            ["tailscale"] = ("Provide private network connectivity for friends.",
                "Check the peer status in Friends and test the intended destination. An interface address alone cannot prove peer reachability."),
            ["nucleus"] = ("Run local multiplayer for games with a compatible handler.",
                "Verify the exact handler, controller mapping and a separate save profile for each player."),
            ["rtss"] = ("Supply supported frame measurements, overlay data and frame limits.",
                "In a supported game check the frame source, measured FPS and limit. Compare frame times with the same scene."),
            ["hwinfo"] = ("Read motherboard, CPU and optional hardware sensors through shared memory.",
                "Check Live monitor for fresh sensor values. Open HWiNFO Sensors with shared memory enabled if your edition supports it."),
            ["capframex"] = ("Capture a second view of a benchmark when needed.",
                "Compare the same scene and capture duration. UCC can measure frames independently. Avoid duplicate overlays."),
            ["specialk"] = ("Provide optional display and frame pacing changes for supported offline games.",
                "Verify the renderer in the tool. Compare a clean launch against one enhancement, avoiding protected games and duplicate hooks."),
            ["renodx_kit"] = ("Use a compatible HDR enhancement for a specific game and display.",
                "Check the title, game build, HDR chain and renderer first. Compare with native HDR on an offline title without anti-cheat."),
            ["legendary"] = ("Provide command line access to supported Epic library tasks.",
                "Compare an owned game and its installed version with the launcher. Inspect the update plan before changes."),
            ["heroic"] = ("Use the launcher for supported Epic, GOG and Amazon games.",
                "Check store, selected runner and executable for one owned title against its launcher entry."),
            ["ludusavi"] = ("Back up supported saves to the selected vault.",
                "Preview the backup. Verify a copy by restoring into an empty test folder without replacing an active save."),
            ["vortex"] = ("Manage separate mod profiles for supported games.",
                "Check the selected game, active mod list and conflicts in Vortex before an offline launch."),
            ["hydra"] = ("Show compatible launcher entries in the catalog.",
                "Compare one installed game and its launch path with the launcher. Check for duplicate records."),
            ["eqapo"] = ("Process audio on selected Windows devices.",
                "Compare a temporary reduction in gain on the intended endpoint. A configuration file alone cannot prove active processing."),
            ["hesuvi"] = ("Apply headphone virtualization on the intended output.",
                "Use a channel identification test on headphones. Compare with Windows spatial processing disabled to avoid two virtualizers."),
            ["voicemeeter"] = ("Route or combine multiple audio inputs and outputs.",
                "Check the input and output meters and listen for delay or loops. Direct output is usually sufficient for one device."),
            ["ds4windows"] = ("Translate controller input for games without native support.",
                "Confirm a single controller in the game and check the intended buttons. Avoid overlapping input translation."),
            ["hidhide"] = ("Hide duplicate controller devices from selected applications.",
                "Confirm the intended controller still works in the game and management app. Record exclusions before editing."),
            ["openrgb"] = ("Control supported lighting through the local SDK.",
                "Check the device list and test a reversible color change. Keep one RGB controller per device."),
            ["mpchc"] = ("Play video with a compatible renderer when selected.",
                "Verify the selected renderer, HDR mode and audio device during playback."),
            ["mpv"] = ("Play films and TV using the selected UCC output strategy.",
                "Check the active renderer, color transfer, dropped frames and subtitle timing in playback statistics. Shader files alone do not prove HDR output."),
            ["vlc"] = ("Provide alternative local playback.",
                "Compare the same scene, subtitle and audio track with the default player."),
            ["kodi"] = ("Offer a TV-oriented playback interface.",
                "Check library paths, selected display mode and audio output for a local file."),
            ["jellyfin"] = ("Serve media to other devices when streaming is needed.",
                "Inspect one real session for direct play or transcoding. Check its selected tracks and playback device."),
            ["qobuz"] = ("Offer the companion streaming client.",
                "Verify the chosen output and streaming quality in the client. A running client cannot prove lossless delivery."),
            ["audio_analyzer"] = ("Analyze local audio for the music library.",
                "Analyze one selected local track and verify new results in Music. Another Python process is insufficient evidence."),
            ["lgtv"] = ("Control a paired compatible TV.",
                "Check discovery and power status on the intended TV. A Windows display entry alone does not establish pairing."),
            ["llamacpp"] = ("Run a compatible local model on demand.",
                "Select a local model and check the serving backend for one response, including any fallback and memory use."),
            ["lemonade_server"] = ("Provide a local inference server on supported hardware.",
                "Check the selected backend and model for a completed local response. A listening port does not verify model execution."),
            ["whisper_cpp"] = ("Transcribe voice locally when selected.",
                "Test a short phrase in the voice panel and check the reported provider. A server file does not establish that it is listening."),
        };

    // Recognize an unambiguous backup.path and restore.path only. An unfamiliar
    // YAML document is left untouched and shown for review.
    internal static bool MatchesSaveVault(string yaml, string expected)
    {
        if(string.IsNullOrWhiteSpace(expected))return false;
        string? group=null;
        int indent=-1;
        HashSet<string> sections=[],matched=[];
        string canonical=expected.Replace('\\','/').TrimEnd('/');
        foreach(var raw in yaml.Split('\n'))
        {
            string line=raw.Trim();
            if(line.Length==0 || line.StartsWith('#'))continue;
            int n=raw.Length-raw.TrimStart(' ').Length;
            if(n==0)
            {
                group=line switch { "backup:"=>"backup","restore:"=>"restore",_=>null };
                if(group==null && (line.StartsWith("backup:",StringComparison.Ordinal)
                    || line.StartsWith("restore:",StringComparison.Ordinal)))return false;
                if(group!=null && !sections.Add(group))return false;
                indent=-1;
                continue;
            }
            if(group==null)continue;
            if(indent<0)indent=n;
            if(n<indent)return false;
            if(n!=indent || !line.StartsWith("path:",StringComparison.Ordinal))continue;
            string value=line[5..].Trim();
            if(value.Length>=2 && value[0]=='"' && value[^1]=='"')
            {
                try { value=JsonSerializer.Deserialize<string>(value)??""; }
                catch(JsonException) { return false; }
            }
            else if(value.Length>=2 && value[0]=='\'' && value[^1]=='\'')value=value[1..^1].Replace("''","'");
            if(!value.Replace('\\','/').TrimEnd('/').Equals(canonical,StringComparison.OrdinalIgnoreCase)
                || !matched.Add(group))return false;
        }
        return matched.Count==2;
    }

    internal static bool IsTailscaleAddress(string name, string description, IPAddress address)
    {
        if (!name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
            && !description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)) return false;
        byte[] bytes = address.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127;
    }

    internal static bool HasRunningExecutable(string? exe, ProcessTableSnapshot table)
    {
        if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathFullyQualified(exe)
            || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        return table.GetPids(Path.GetFileName(exe)).Any(pid =>
            string.Equals(GameMetricsOverlayService.TryQueryProcessImagePathFast(pid),exe,StringComparison.OrdinalIgnoreCase));
    }

    internal static bool RelatedProcess(string id, ProcessTableSnapshot table)
    {
        // Only specific names. A shared python.exe or a helper's presence is
        // never sufficient evidence that the actual tool performed any work.
        string[] names = id switch
        {
            "lgtv"=>["LGTVdaemon","LGTVsvc"],
            "hidhide"=>["HidHideWatchdog"],
            "tailscale"=>["tailscale-ipn","tailscaled"],
            "rtss"=>["RTSS"],
            "hwinfo"=>["HWiNFO64","HWiNFO32"],
            "openrgb"=>["OpenRGB"],
            "lemonade_server"=>["lemond","lemonade-server"],
            "whisper_cpp"=>["whisper-server","whisper-cli"],
            _=>[]
        };
        return names.Any(table.IsRunning);
    }

    internal static CompanionObservation DescribeCompanion(CompanionToolInfo item, OverlayLiveSnapshot live,
        long now, bool pathRunning)
    {
        static bool Recent(long tick, long current, int maxAge) =>
            tick > 0 && current >= tick && current - tick <= maxAge;
        var (purpose, check) = Checks.TryGetValue(item.Id, out var entry)
            ? entry : (item.Description, "Inspect this tool in its own application.");
        CompanionObservation Result(string level, string detail) => new(level, detail, purpose, check);

        if (item.Id == "hwinfo" && live.HwInfoConnected && live.HwInfoSource == "sm2_shared_memory"
            && !live.HwInfoSm2Expired && Recent(live.HwInfoReadAtTick, now, 5000))
            return Result("signal", "UCC read the HWiNFO shared memory feed in the last five seconds.");
        if (item.Id == "rtss" && live.RtssConnected && live.IsGameActive && live.FrameSource == "RTSS"
            && live.LiveFps > 0 && Recent(live.MeasurementTick, now, 3000))
            return Result("signal", "UCC received game frames from RTSS in the last three seconds.");
        if (!item.Installed) return Result("missing", "No recognized installation path was found.");
        if (pathRunning)
            return Result("running", "Windows matched the running executable path. Feature use is unverified.");
        if (item.Id == "hwinfo" && live.HwInfoSource == "registry_vsb_gadget"
            && Recent(live.HwInfoReadAtTick, now, 5000))
            return Result("setup", "UCC read registry values. Their sensor timestamps are unverified.");
        if (item.Configured && item.Id is "mpv" or "qbittorrent" or "eqapo" or "ludusavi")
            return Result("setup", "UCC found configuration evidence at the last scan. Verify the effect in use.");
        if (item.Configured && item.Id == "tailscale")
            return Result("setup", "UCC found a matching network interface at the last scan. Peer access is untested.");
        return Result("installed", "UCC found this tool. No active feature was verified by this check.");
    }

    public async Task<object> ReadCompanionEvidenceAsync(GameMetricsOverlayService overlay)
    {
        List<CompanionToolInfo> tools;
        DateTime scanned;
        lock (_readinessCacheLock)
        {
            if (_cachedCompanionItems == null)
                return new {ok=false,message="Scan Companion Tools before checking activity."};
            tools = [.. _cachedCompanionItems];
            scanned = _cachedCompanionsUtc;
        }
        var table = ActiveProcessSnapshotService.Shared.GetSnapshot(250);
        var live = overlay.GetLiveSnapshot();
        var now = Environment.TickCount64;
        var observations = tools.ToDictionary(i => i.Id,
            i => DescribeCompanion(i, live, now, i.Installed && HasRunningExecutable(i.ExePath, table)),
            StringComparer.OrdinalIgnoreCase);
        foreach(var item in tools)
        {
            if(item.Installed && observations[item.Id].Level is "installed" or "setup"
                && RelatedProcess(item.Id,table))
                observations[item.Id]=observations[item.Id] with {Level="related",
                    Detail="A related process name was found. The main executable and feature use remain unconfirmed."};
        }
        var player=await CinemaAndSystemService.ReadPlayerActivityAsync(table);
        if(player!=null && observations.TryGetValue("mpv",out var mpv))
            observations["mpv"]=mpv with {Level="signal",Detail=player.Paused
                ?"mpv reported a paused video on the UCC playback channel."
                :"mpv reported an active video on the UCC playback channel."};
        return new {ok=true,checkedUtc=DateTime.UtcNow,inventoryUtc=scanned,observations,player};
    }
}
