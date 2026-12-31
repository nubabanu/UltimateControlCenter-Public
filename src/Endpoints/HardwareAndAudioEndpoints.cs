using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class HardwareAndAudioEndpoints
{
    public static void MapHardwareAndAudioEndpoints(this IEndpointRouteBuilder app)
    {
        // 1. Live Dashboard, RX 6950 XT Silicon Profiles, ASUS 32" OLED DDC/CI & 48" LG OLED TV
        app.MapGet("/api/dashboard", async (HttpRequest req, HardwareAndTvService hwTv) =>
        {
            bool forceGpu = req.Query["forceGpu"] == "1";
            return Results.Json(await hwTv.GetLiveDashboardAsync(forceGpu));
        });

        app.MapPost("/api/gpu/profile", async (JsonElement body, HardwareAndTvService hwTv) =>
        {
            string mode = body.GetProperty("mode").GetString() ?? "Tuned";
            var res = await hwTv.SetGpuProfileAsync(mode);
            return Results.Json(new { ok = res.Ok, message = res.Combined });
        });

        app.MapGet("/api/gpu/driver-guard", () =>
            Results.Json(HardwareAndTvService.GetGpuDriverGuardStatus(forceRefresh: true)));

        app.MapPost("/api/gpu/driver-guard/approve", async (HardwareAndTvService hwTv) =>
            Results.Json(await hwTv.ApproveCurrentGpuDriverForProfilesAsync()));

        app.MapGet("/api/oled/registers", async (HardwareAndTvService hwTv) =>
            Results.Json(await hwTv.GetAsusOledHardwareRegistersAsync()));

        app.MapPost("/api/oled/register", async (JsonElement body, HardwareAndTvService hwTv) =>
        {
            string prop = body.GetProperty("property").GetString() ?? "";
            int val = body.GetProperty("value").GetInt32();
            bool ok = await hwTv.SetAsusOledRegisterAsync(prop, val);
            return Results.Json(new { ok, message = ok ? $"Monitor DDC/CI {prop} set to {val}." : $"Failed to set {prop}." });
        });

        app.MapGet("/api/display/color-temp", async (HardwareAndTvService hwTv) =>
            Results.Json(await hwTv.GetDeskColorTempStatusAsync()));

        app.MapPost("/api/display/color-temp", async (JsonElement body, HardwareAndTvService hwTv) =>
        {
            int kelvin = body.TryGetProperty("kelvin", out var kEl) && kEl.TryGetInt32(out int kv) ? kv : 6500;
            return Results.Json(await hwTv.SetDeskColorTempAsync(kelvin));
        });

        app.MapPost("/api/system/toggle", async (JsonElement body, HardwareAndTvService hwTv) =>
        {
            string feature = body.GetProperty("feature").GetString() ?? "";
            return Results.Json(await hwTv.ToggleSystemFeatureAsync(feature, body));
        });

        app.MapGet("/api/tv/state", async (HardwareAndTvService hwTv) =>
            Results.Json(await hwTv.GetLgTvStateAsync(quickPing: false)));

        app.MapPost("/api/tv/settings", async (JsonElement body, HardwareAndTvService hwTv) =>
        {
            bool autoBoot = body.TryGetProperty("autoTurnOnWithPc", out var ab) && (ab.ValueKind == JsonValueKind.True || ab.ValueKind == JsonValueKind.False) && ab.GetBoolean();
            bool safeHdmi = body.TryGetProperty("safeHdmiPowerOff", out var sh) && (sh.ValueKind == JsonValueKind.True || sh.ValueKind == JsonValueKind.False) && sh.GetBoolean();
            bool blankIdle = body.TryGetProperty("blankWhenIdle", out var bi) && (bi.ValueKind == JsonValueKind.True || bi.ValueKind == JsonValueKind.False) && bi.GetBoolean();
            int blankMin = body.TryGetProperty("blankIdleMin", out var bm) && bm.TryGetInt32(out int bmv) ? bmv : 10;
            bool? syncTopo = body.TryGetProperty("syncWithDisplayTopology", out var st) && (st.ValueKind == JsonValueKind.True || st.ValueKind == JsonValueKind.False)
                ? st.GetBoolean()
                : null;
            bool? autoOffDesk = body.TryGetProperty("autoPowerOffOnDeskSwitch", out var ao) && (ao.ValueKind == JsonValueKind.True || ao.ValueKind == JsonValueKind.False)
                ? ao.GetBoolean()
                : null;
            bool? autoCloseConsole = body.TryGetProperty("autoCloseTvConsoleOnDeskSwitch", out var acc) && (acc.ValueKind == JsonValueKind.True || acc.ValueKind == JsonValueKind.False)
                ? acc.GetBoolean()
                : null;
            return Results.Json(await hwTv.UpdateLgTvCompanionSettingsAsync(autoBoot, safeHdmi, blankIdle, blankMin, syncTopo, autoOffDesk, autoCloseConsole));
        });

        app.MapPost("/api/tv/command", async (JsonElement body, HardwareAndTvService hwTv) =>
        {
            string cmd = body.GetProperty("command").GetString() ?? "";
            string? arg = body.TryGetProperty("arg", out var a) ? a.GetString() : null;
            return Results.Json(await hwTv.SendLgTvCommandAsync(cmd, arg));
        });

        // 2. Audio Matrix, Headphone Parametric EQ, 52-Room HeSuVi & Studio Microphone RNNoise
        app.MapGet("/api/audio/state", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.GetFullAudioAndMicState()));

        app.MapGet("/api/audio/discord/status", (AudioAndMicService audioMic) =>
        {
            var activeCapIds = new List<string>();
            bool apoCap = false;
            try
            {
                using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                foreach (var d in en.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active))
                    activeCapIds.Add(d.ID);
                string defCap = en.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.Role.Communications).ID;
                apoCap = File.Exists(UniversalPlatformResolver.ResolveEqualizerApoDll()) && AudioAndMicService.IsEqualizerApoHookedOnDevice("Capture", defCap);
            }
            catch { }
            bool rnnoiseOn = false;
            try
            {
                string micTxt = Path.Combine(UniversalPlatformResolver.ResolveEqualizerApoConfigDir(), PcProfileManager.Current.ActiveMicEqFile);
                if (File.Exists(micTxt))
                    rnnoiseOn = System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(micTxt), @"(?m)^\s*VSTPlugin:\s*Library\s+""rnnoise_stereo\.dll""", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }
            catch { }
            return Results.Json(audioMic.InspectDiscordVoiceSettings(apoCap, rnnoiseOn, activeCapIds, forceRefresh: true));
        });

        app.MapPost("/api/audio/discord/fix-subsystem", async (JsonElement body, AudioAndMicService audioMic) =>
        {
            bool relaunch = !body.TryGetProperty("relaunch", out var r) || r.GetBoolean();
            return Results.Json(await audioMic.FixDiscordAudioSubsystemAsync(relaunch));
        });

        app.MapPost("/api/audio/discord/open-voice-settings", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.OpenDiscordVoiceSettings()));

        app.MapGet("/api/audio/realtek-jack-health", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.InspectRealtekJackHealth(forceRefresh: true)));

        app.MapPost("/api/audio/open-realtek-console", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.OpenRealtekAudioConsole()));

        app.MapPost("/api/audio/switch-mic-rear-pink", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.SwitchDefaultMicToRearPink()));

        app.MapPost("/api/audio/volume", (JsonElement body, AudioAndMicService audioMic) =>
        {
            string id = body.GetProperty("id").GetString() ?? "";
            int? vol = body.TryGetProperty("volumePct", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            bool? mute = body.TryGetProperty("mute", out var m) && (m.ValueKind == JsonValueKind.True || m.ValueKind == JsonValueKind.False) ? m.GetBoolean() : null;
            bool isCap = body.TryGetProperty("isCapture", out var c) && c.GetBoolean();
            return Results.Json(audioMic.SetDeviceVolumeOrMute(id, vol, mute, isCap));
        });

        app.MapPost("/api/audio/matrix", async (JsonElement body, AudioAndMicService audioMic) =>
        {
            string mode = body.GetProperty("mode").GetString() ?? "SoloHeadphone1";
            return Results.Json(await audioMic.SetAudioMatrixModeAsync(mode));
        });

        app.MapPost("/api/audio/default-device", (JsonElement body, AudioAndMicService audioMic) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            string scope = body.TryGetProperty("scope", out var scEl) ? (scEl.GetString() ?? "all") : "all";
            return Results.Json(audioMic.SetDefaultAudioDeviceByRole(id, scope));
        });

        app.MapPost("/api/audio/custom-matrix", async (JsonElement body, AudioAndMicService audioMic) =>
        {
            string primary = body.TryGetProperty("primaryDeviceId", out var p) ? (p.GetString() ?? "") : "";
            string? sourceId = body.TryGetProperty("sourceDeviceId", out var src) ? src.GetString() : null;
            string? comms = body.TryGetProperty("commsDeviceId", out var c) ? c.GetString() : null;
            string? mic = body.TryGetProperty("micDeviceId", out var m) ? m.GetString() : null;
            string? commsMic = body.TryGetProperty("commsMicDeviceId", out var cm) ? cm.GetString() : null;
            bool pauseOnNucleus = !body.TryGetProperty("pauseOnNucleus", out var pn) || pn.GetBoolean();
            var mirrors = new List<string>();
            if (body.TryGetProperty("mirrorDeviceIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var x in arr.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString()))
                        mirrors.Add(x.GetString()!);
            List<OutputMirrorTargetConfig>? targets = null;
            if (body.TryGetProperty("outputTargets", out var tArr) && tArr.ValueKind == JsonValueKind.Array)
            {
                targets = new List<OutputMirrorTargetConfig>();
                foreach (var el in tArr.EnumerateArray())
                {
                    targets.Add(new OutputMirrorTargetConfig
                    {
                        DeviceId = el.TryGetProperty("deviceId", out var d) ? (d.GetString() ?? "") : "",
                        DeviceNameHint = el.TryGetProperty("deviceNameHint", out var h) ? (h.GetString() ?? "") : "",
                        GainPct = el.TryGetProperty("gainPct", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetInt32() : 100,
                        Muted = el.TryGetProperty("muted", out var mu) && mu.ValueKind == JsonValueKind.True,
                        DelayMs = el.TryGetProperty("delayMs", out var dl) && dl.ValueKind == JsonValueKind.Number ? dl.GetInt32() : 0,
                        DownmixHeadroom = !el.TryGetProperty("downmixHeadroom",out var headroom) || headroom.ValueKind!=JsonValueKind.False,
                        LfePct = el.TryGetProperty("lfePct",out var lfe) && lfe.ValueKind==JsonValueKind.Number && lfe.TryGetInt32(out int pct)?Math.Clamp(pct,0,100):35
                    });
                }
            }
            return Results.Json(await audioMic.ApplyCustomMultiOutputMatrixAsync(primary, mirrors, comms, mic, sourceId, targets, commsMic, pauseOnNucleus));
        });

        app.MapGet("/api/audio/router/status", (NativeAudioRouterService router) =>
            Results.Json(router.GetStatusSnapshot()));

        app.MapPost("/api/audio/router/output-group", (JsonElement body, NativeAudioRouterService router) =>
        {
            string? srcId = body.TryGetProperty("sourceDeviceId", out var s) ? s.GetString() : null;
            bool pauseOnNucleus = !body.TryGetProperty("pauseOnNucleus", out var pn) || pn.GetBoolean();
            bool syncVol = !body.TryGetProperty("syncVolumeWithSource", out var sv) || sv.GetBoolean();
            var targets = new List<OutputMirrorTargetConfig>();
            if (body.TryGetProperty("targets", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    targets.Add(new OutputMirrorTargetConfig
                    {
                        DeviceId = el.TryGetProperty("deviceId", out var d) ? (d.GetString() ?? "") : "",
                        DeviceNameHint = el.TryGetProperty("deviceNameHint", out var h) ? (h.GetString() ?? "") : "",
                        GainPct = el.TryGetProperty("gainPct", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetInt32() : 100,
                        Muted = el.TryGetProperty("muted", out var mu) && mu.ValueKind == JsonValueKind.True,
                        DelayMs = el.TryGetProperty("delayMs", out var dl) && dl.ValueKind == JsonValueKind.Number ? dl.GetInt32() : 0,
                        DownmixHeadroom = !el.TryGetProperty("downmixHeadroom",out var headroom) || headroom.ValueKind!=JsonValueKind.False,
                        LfePct = el.TryGetProperty("lfePct",out var lfe) && lfe.ValueKind==JsonValueKind.Number && lfe.TryGetInt32(out int pct)?Math.Clamp(pct,0,100):35
                    });
                }
            }
            var res = router.StartOutputGroup(srcId, targets, pauseOnNucleus, syncVol);
            return Results.Json(new { ok = res.Ok, message = res.Message, targets = res.Targets, errors = res.Errors, status = router.GetStatusSnapshot() });
        });

        app.MapPost("/api/audio/router/volume-sync", (JsonElement body, NativeAudioRouterService router) =>
        {
            bool enabled = !body.TryGetProperty("enabled", out var e) || e.GetBoolean();
            return Results.Json(router.SetVolumeSyncEnabled(enabled));
        });

        app.MapPost("/api/audio/router/output-target", (JsonElement body, NativeAudioRouterService router) =>
        {
            string id = body.TryGetProperty("deviceId", out var d) ? (d.GetString() ?? "") : "";
            int? gain = body.TryGetProperty("gainPct", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetInt32() : null;
            bool? muted = body.TryGetProperty("muted", out var mu) && mu.ValueKind is JsonValueKind.True or JsonValueKind.False ? mu.GetBoolean() : null;
            int? delay = body.TryGetProperty("delayMs", out var dl) && dl.ValueKind == JsonValueKind.Number ? dl.GetInt32() : null;
            return Results.Json(router.UpdateOutputTargetLive(id, gain, muted, delay));
        });

        app.MapPost("/api/audio/router/output-stop", (NativeAudioRouterService router) =>
            Results.Json(router.StopOutputGroup()));

        app.MapPost("/api/audio/router/input-routes", (JsonElement body, NativeAudioRouterService router) =>
        {
            var routes = new List<InputMixRouteConfig>();
            if (body.TryGetProperty("routes", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    routes.Add(new InputMixRouteConfig
                    {
                        Id = el.TryGetProperty("id", out var rid) && !string.IsNullOrWhiteSpace(rid.GetString()) ? rid.GetString()! : Guid.NewGuid().ToString("N")[..8],
                        InputDeviceId = el.TryGetProperty("inputDeviceId", out var i) ? (i.GetString() ?? "") : "",
                        InputNameHint = el.TryGetProperty("inputNameHint", out var ih) ? (ih.GetString() ?? "") : "",
                        OutputDeviceId = el.TryGetProperty("outputDeviceId", out var o) ? (o.GetString() ?? "") : "",
                        OutputNameHint = el.TryGetProperty("outputNameHint", out var oh) ? (oh.GetString() ?? "") : "",
                        GainPct = el.TryGetProperty("gainPct", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetInt32() : 100,
                        Muted = el.TryGetProperty("muted", out var mu) && mu.ValueKind == JsonValueKind.True
                    });
                }
            }
            var res = router.ApplyInputRoutes(routes);
            return Results.Json(new { ok = res.Ok, message = res.Message, routes = res.Targets, errors = res.Errors, status = router.GetStatusSnapshot() });
        });

        app.MapPost("/api/audio/router/input-route-update", (JsonElement body, NativeAudioRouterService router) =>
        {
            string id = body.TryGetProperty("id", out var rid) ? (rid.GetString() ?? "") : "";
            int? gain = body.TryGetProperty("gainPct", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetInt32() : null;
            bool? muted = body.TryGetProperty("muted", out var mu) && mu.ValueKind is JsonValueKind.True or JsonValueKind.False ? mu.GetBoolean() : null;
            return Results.Json(router.UpdateInputRouteLive(id, gain, muted));
        });

        app.MapPost("/api/audio/router/input-route-stop", (JsonElement body, NativeAudioRouterService router) =>
        {
            string id = body.TryGetProperty("id", out var rid) ? (rid.GetString() ?? "") : "";
            return Results.Json(router.StopSingleInputRoute(id));
        });

        app.MapPost("/api/audio/router/input-stop", (NativeAudioRouterService router) =>
            Results.Json(router.StopAllInputRoutes()));

        app.MapPost("/api/audio/nucleus-routing", (JsonElement body, AudioAndMicService audioMic) =>
        {
            string p1 = body.TryGetProperty("player1DeviceId", out var a) ? (a.GetString() ?? "") : "";
            string p2 = body.TryGetProperty("player2DeviceId", out var b) ? (b.GetString() ?? "") : "";
            return Results.Json(audioMic.SetNucleusPerPlayerAudio(p1, p2));
        });

        app.MapGet("/api/audio/apps", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.GetActiveAudioAppSessions()));

        app.MapPost("/api/audio/app-route", (JsonElement body, AudioAndMicService audioMic) =>
        {
            int pid = body.TryGetProperty("pid", out var p) ? p.GetInt32() : 0;
            string devId = body.TryGetProperty("deviceId", out var d) ? (d.GetString() ?? "") : "";
            string flow = body.TryGetProperty("flow", out var f) ? (f.GetString() ?? "render") : "render";
            return Results.Json(audioMic.RouteAppAudioEndpoint(pid, devId, flow));
        });

        app.MapPost("/api/audio/app-volume", (JsonElement body, AudioAndMicService audioMic) =>
        {
            int pid = body.TryGetProperty("pid", out var p) ? p.GetInt32() : 0;
            int? vol = body.TryGetProperty("volumePct", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            bool? mute = body.TryGetProperty("mute", out var m) && (m.ValueKind == JsonValueKind.True || m.ValueKind == JsonValueKind.False) ? m.GetBoolean() : null;
            return Results.Json(audioMic.SetAppSessionVolumeOrMute(pid, vol, mute));
        });

        app.MapPost("/api/audio/app-reset", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.ResetAllPerAppAudioRoutes()));

        app.MapPost("/api/audio/format", (JsonElement body, AudioAndMicService audioMic) =>
        {
            int ch = body.TryGetProperty("channels", out var c) ? c.GetInt32() : 2;
            int bits = body.TryGetProperty("bits", out var b) ? b.GetInt32() : 24;
            int rate = body.TryGetProperty("rate", out var r) ? r.GetInt32() : 48000;
            string? devId = body.TryGetProperty("deviceId", out var d) ? d.GetString() : null;
            return Results.Json(audioMic.SetDeviceFormatNative(ch, bits, rate, devId));
        });

        app.MapPost("/api/audio/realtek-console", (ProcessRunner runner) =>
        {
            runner.LaunchDetached("explorer.exe", "rtkuwp:");
            return Results.Json(new { ok = true, message = "Opened Realtek Audio Console." });
        });

        app.MapPost("/api/audio/test-device", async (JsonElement body, AudioAndMicService audioMic) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "logitech") : "logitech";
            return Results.Json(await audioMic.PlayDeviceTestChimeAsync(id));
        });

        app.MapPost("/api/audio/apo-configurator", (ProcessRunner runner) =>
        {
            string cfgExe = UniversalPlatformResolver.ResolveEqualizerApoConfiguratorExe();
            if (!File.Exists(cfgExe)) return Results.Json(new { ok = false, message = "Equalizer APO DeviceSelector.exe / Configurator.exe not found." });
            runner.LaunchDetached(cfgExe);
            return Results.Json(new { ok = true, message = "Opened Equalizer APO Device Selector." });
        });

        app.MapPost("/api/audio/eq", async (JsonElement body, AudioAndMicService audioMic) =>
        {
            string preset = body.GetProperty("preset").GetString() ?? "auto";
            double? bass = body.TryGetProperty("bassDb", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetDouble() : null;
            double? mud = body.TryGetProperty("mudDb", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetDouble() : null;
            double? treb = body.TryGetProperty("trebleDb", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : null;
            double? air = body.TryGetProperty("airDb", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetDouble() : null;
            string? targetDev = body.TryGetProperty("targetDeviceName", out var td) ? td.GetString() : null;
            bool pauseAuto = preset != "auto";
            return Results.Json(await audioMic.ApplyHeadphoneEqPresetOrCustomAsync(preset, bass, mud, treb, air, pauseAuto, targetDev));
        });

        app.MapPost("/api/audio/hesuvi", (JsonElement body, AudioAndMicService audioMic) =>
        {
            string mode = body.GetProperty("mode").GetString() ?? "SurroundOnly";
            string wav = body.GetProperty("hrir").GetString() ?? "atmos.wav";
            int lfe = body.TryGetProperty("lfePct", out var l) ? l.GetInt32() : 45;
            string? targetDev = body.TryGetProperty("targetDeviceName", out var td) ? td.GetString() : null;
            return Results.Json(audioMic.ApplyHeSuViRoomAndMode(mode, wav, lfe, targetDev));
        });

        app.MapPost("/api/audio/mic-dsp", (JsonElement body, AudioAndMicService audioMic) =>
        {
            bool rnn = body.GetProperty("rnnoiseEnabled").GetBoolean();
            double pre = body.GetProperty("preampDb").GetDouble();
            bool hpOn = body.GetProperty("highPassEnabled").GetBoolean();
            int hpHz = body.GetProperty("highPassHz").GetInt32();
            double mud = body.GetProperty("mudCutDb").GetDouble();
            double pres = body.GetProperty("presenceDb").GetDouble();
            float? hwBoost = body.TryGetProperty("hardwareBoostDb", out var hb) && hb.ValueKind == JsonValueKind.Number ? (float)hb.GetDouble() : null;
            string? targetDev = body.TryGetProperty("targetDeviceName", out var td) ? td.GetString() : null;
            return Results.Json(audioMic.UpdateMicDspConfig(rnn, pre, hpOn, hpHz, mud, pres, hwBoost, targetDev));
        });

        app.MapPost("/api/audio/mic-test", async (JsonElement body, AudioAndMicService audioMic) =>
        {
            string? capId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("captureDeviceId", out var c) ? c.GetString() : null;
            string? playId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("playbackDeviceId", out var p) ? p.GetString() : null;
            return Results.Json(await audioMic.RunFourSecondMicLoopbackTestAsync(capId, playId));
        });

        // 3. System Scheduled Tasks, Diagnostics, Rollbacks & Activity Log
        app.MapGet("/api/system/admin-state", async (HttpRequest req, CinemaAndSystemService cinemaSys) =>
            Results.Json(await cinemaSys.GetScheduledTasksAndRollbacksAsync(req.Query["refresh"] == "1")));

        app.MapPost("/api/system/task", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string name = body.GetProperty("name").GetString() ?? "";
            string act = body.GetProperty("action").GetString() ?? "";
            return Results.Json(await cinemaSys.ControlScheduledTaskAsync(name, act));
        });

        app.MapPost("/api/system/diagnostic", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string id = body.GetProperty("id").GetString() ?? "";
            return Results.Json(await cinemaSys.RunDiagnosticOrCleanerAsync(id, body));
        });

        app.MapPost("/api/system/rollback", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string path = (body.TryGetProperty("path", out var pEl) ? pEl.GetString()
                         : body.TryGetProperty("fullPath", out var fpEl) ? fpEl.GetString()
                         : null) ?? "";
            bool whatIf = !body.TryGetProperty("whatIf", out var w) || w.GetBoolean();
            return Results.Json(await cinemaSys.ExecuteRollbackScriptAsync(path, whatIf));
        });

        app.MapGet("/api/system/profile", () => Results.Json(new
        {
            ok = true,
            profilePath = PcProfileManager.ProfilePath,
            profileState=PcProfileManager.ProfileState, readOnly=PcProfileManager.ReadOnly,
            warning=PcProfileManager.LastSaveError,
            isolatedMode = PcProfileManager.PortableIsolatedMode,
            profile = PcProfileManager.Current
        }));

        app.MapPost("/api/system/profile", (PcProfile profile) =>
        {
            if (string.IsNullOrWhiteSpace(profile.GameToolsDir))
                profile.GameToolsDir = PcProfileManager.Current.GameToolsDir;
            if (string.IsNullOrWhiteSpace(profile.WorkspaceDir))
                profile.WorkspaceDir = PcProfileManager.Current.WorkspaceDir;
            return PcProfileManager.Save(profile)?Results.Json(new {ok=true,message="Saved pc-profile.json!",profile}):
                Results.Json(new {ok=false,message=PcProfileManager.LastSaveError});
        });

        app.MapPost("/api/system/profile/restore-backup", () => Results.Json(PcProfileManager.RestoreProfileBackup()));
        app.MapPost("/api/system/profile/autodetect", () =>
        {
            var fresh = PcProfileManager.ReAutoDetectAndSave();
            if(PcProfileManager.LastSaveError!="")return Results.Json(new {ok=false,message=PcProfileManager.LastSaveError});
            return Results.Json(new { ok = true, message = "Re-detected PC hardware, drives, Steam, and tools!", profile = fresh });
        });

        app.MapGet("/api/logs", (ProcessRunner runner) => Results.Json(runner.GetLogs()));
        app.MapPost("/api/logs/event", (JsonElement body, ProcessRunner runner) =>
        {
            string cat = body.TryGetProperty("category", out var c) && c.ValueKind == JsonValueKind.String ? (c.GetString() ?? "UI") : "UI";
            string title = body.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? (t.GetString() ?? "")
                : body.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? (m.GetString() ?? "") : "";
            string detail = body.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? (d.GetString() ?? "") : "";
            bool isErr = body.TryGetProperty("isError", out var e) && e.ValueKind == JsonValueKind.True;

            if (string.IsNullOrWhiteSpace(title))
                return Results.Json(new { ok = false, message = "Empty log title." });

            string safeTitle = ProcessRunner.SanitizeSingleLine(title, 180);
            string safeDetail = detail.Length > 600 ? detail[..600] + "…" : detail;
            runner.Log(cat, safeTitle, safeDetail, isErr);
            return Results.Json(new { ok = true, count = runner.LogCount });
        });
        app.MapPost("/api/logs/clear", (ProcessRunner runner) =>
        {
            runner.ClearLogs();
            return Results.Json(new { ok = true });
        });

        // Global Keyboard Volume Wheel & 4 Media Keys Everywhere (v7.98)
        app.MapGet("/api/audio/keyboard-media", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.GetKeyboardMediaStatus()));

        app.MapPost("/api/audio/keyboard-media/config", (JsonElement body, NativeAutomationWatchersService watchers, AudioAndMicService audioMic) =>
        {
            var cur = watchers.GetKeyboardMediaConfigSnapshot();
            var next = new KeyboardMediaConfig
            {
                Enabled = body.TryGetProperty("enabled", out var e) ? e.GetBoolean() : cur.Enabled,
                SyncVolumeWheelAcrossActiveOutputs = body.TryGetProperty("syncVolumeWheelAcrossActiveOutputs", out var s) ? s.GetBoolean() : cur.SyncVolumeWheelAcrossActiveOutputs,
                GlobalMuteAllOutputs = body.TryGetProperty("globalMuteAllOutputs", out var g) ? g.GetBoolean() : cur.GlobalMuteAllOutputs,
                RouteMediaKeysEverywhere = body.TryGetProperty("routeMediaKeysEverywhere", out var r) ? r.GetBoolean() : cur.RouteMediaKeysEverywhere,
                AutoHealKeyboardDriver = body.TryGetProperty("autoHealKeyboardDriver", out var h) ? h.GetBoolean() : cur.AutoHealKeyboardDriver,
                VolumeStepPct = body.TryGetProperty("volumeStepPct", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : cur.VolumeStepPct,
                WheelTargetMode = body.TryGetProperty("wheelTargetMode", out var wtm) && wtm.ValueKind == JsonValueKind.String ? (wtm.GetString() ?? cur.WheelTargetMode) : cur.WheelTargetMode,
                WheelTargetDeviceId = body.TryGetProperty("wheelTargetDeviceId", out var wtd) && wtd.ValueKind == JsonValueKind.String ? (wtd.GetString() ?? "") : cur.WheelTargetDeviceId,
                MuteAction = body.TryGetProperty("muteAction", out var ma) && ma.ValueKind == JsonValueKind.String ? (ma.GetString() ?? cur.MuteAction) : cur.MuteAction,
                PrevAction = body.TryGetProperty("prevAction", out var pa) && pa.ValueKind == JsonValueKind.String ? (pa.GetString() ?? cur.PrevAction) : cur.PrevAction,
                PlayPauseAction = body.TryGetProperty("playPauseAction", out var ppa) && ppa.ValueKind == JsonValueKind.String ? (ppa.GetString() ?? cur.PlayPauseAction) : cur.PlayPauseAction,
                StopAction = body.TryGetProperty("stopAction", out var sa) && sa.ValueKind == JsonValueKind.String ? (sa.GetString() ?? cur.StopAction) : cur.StopAction,
                NextAction = body.TryGetProperty("nextAction", out var na) && na.ValueKind == JsonValueKind.String ? (na.GetString() ?? cur.NextAction) : cur.NextAction
            };
            watchers.UpdateKeyboardMediaConfig(next);
            return Results.Json(new { ok = true, message = "Saved Keyboard Volume Wheel & Media Keys mapping live!", status = audioMic.GetKeyboardMediaStatus() });
        });

        app.MapPost("/api/audio/keyboard-media/clear-log", (AudioAndMicService audioMic) =>
        {
            audioMic.ClearKeyboardMediaEventLog();
            return Results.Json(new { ok = true, status = audioMic.GetKeyboardMediaStatus() });
        });

        app.MapPost("/api/audio/keyboard-media/test", async (JsonElement body, AudioAndMicService audioMic) =>
        {
            string act = body.TryGetProperty("action", out var a) ? (a.GetString() ?? "MediaPlayPause") : "MediaPlayPause";
            audioMic.HandleGlobalHardwareMediaOrVolumeKey(act, "TEST");
            await Task.Delay(45);
            return Results.Json(new { ok = true, action = act, status = audioMic.GetKeyboardMediaStatus() });
        });

        app.MapPost("/api/audio/keyboard-media/heal", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.EnsureKeyboardDriverHealthyIfConfigured()));

        app.MapPost("/api/audio/keyboard-media/align-volumes", (JsonElement body, AudioAndMicService audioMic) =>
        {
            int? pct = body.TryGetProperty("volumePct", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            return Results.Json(audioMic.AlignPhysicalOutputVolumes(pct));
        });

        app.MapPost("/api/audio/jukebox-state", (JsonElement body, AudioAndMicService audioMic) =>
        {
            bool active = body.TryGetProperty("active", out var a) && a.GetBoolean();
            bool playing = body.TryGetProperty("playing", out var p) && p.GetBoolean();
            string? title = body.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            bool onMusic = body.TryGetProperty("onMusicTab", out var m) && m.GetBoolean();
            string owner=body.TryGetProperty("owner",out var o) && o.ValueKind==JsonValueKind.String ? o.GetString()??"" : "";
            string[]? receipt=body.TryGetProperty("receipt",out var r) && r.ValueKind==JsonValueKind.Array
                ? r.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Take(32).Select(x=>x.GetString()??"").ToArray():null;
            return Results.Json(audioMic.UpdateJukeboxLiveState(active,playing,title,onMusic,owner,receipt));
        });

        app.MapPost("/api/audio/heal-apo", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.HealEqualizerApoAndFormats(force: true)));

        app.MapPost("/api/audio/park-virtual", (HttpRequest req, AudioAndMicService audioMic) =>
        {
            string? devId = req.Query["deviceId"].FirstOrDefault();
            return Results.Json(audioMic.ParkIdleVirtualAudioEndpoints(devId));
        });

        app.MapPost("/api/audio/restore-virtual", (HttpRequest req, AudioAndMicService audioMic) =>
        {
            string? devId = req.Query["deviceId"].FirstOrDefault();
            return Results.Json(audioMic.RestoreParkedVirtualAudioEndpoints(devId));
        });

        app.MapPost("/api/audio/bulk", async (JsonElement body, AudioAndMicService audioMic) =>
        {
            string act = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
            return Results.Json(await audioMic.ExecuteBulkAudioActionAsync(act, body));
        });

        // Voicemeeter Native C-API Bridge (VoicemeeterRemote64.dll) & Equalizer APO Device Hook Audit / Scene EQ Presets
        app.MapGet("/api/audio/voicemeeter/state", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.GetVoicemeeterMixerSnapshot()));

        app.MapPost("/api/audio/voicemeeter/set", (JsonElement body, AudioAndMicService audioMic) =>
        {
            if (body.ValueKind == JsonValueKind.Object)
            {
                string? xmlPath = body.TryGetProperty("xmlPath", out var xp) && xp.ValueKind == JsonValueKind.String ? xp.GetString()
                    : (body.TryGetProperty("profilePath", out var pp) && pp.ValueKind == JsonValueKind.String ? pp.GetString() : null);
                if (!string.IsNullOrWhiteSpace(xmlPath))
                    return Results.Json(audioMic.LoadVoicemeeterXmlProfile(xmlPath));

                if (body.TryGetProperty("script", out var scEl) && scEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(scEl.GetString()))
                    return Results.Json(audioMic.ApplyVoicemeeterScript(scEl.GetString()!));

                string? paramName = body.TryGetProperty("parameter", out var pmEl) && pmEl.ValueKind == JsonValueKind.String ? pmEl.GetString()
                    : (body.TryGetProperty("param", out var p2El) && p2El.ValueKind == JsonValueKind.String ? p2El.GetString() : null);
                if (!string.IsNullOrWhiteSpace(paramName) && body.TryGetProperty("value", out var valEl))
                {
                    string valLiteral = valEl.ValueKind switch
                    {
                        JsonValueKind.True => "1",
                        JsonValueKind.False => "0",
                        JsonValueKind.Number => valEl.GetDouble().ToString("0.##", CultureInfo.InvariantCulture),
                        JsonValueKind.String => "\"" + (valEl.GetString() ?? "").Replace("\"", "") + "\"",
                        _ => "0"
                    };
                    return Results.Json(audioMic.ApplyVoicemeeterScript($"{paramName.Trim()} = {valLiteral};"));
                }

                var sb = new StringBuilder();
                int? stripIdx = body.TryGetProperty("strip", out var stEl) && stEl.TryGetInt32(out int stv) ? stv
                    : (body.TryGetProperty("stripIndex", out var stiEl) && stiEl.TryGetInt32(out int stiv) ? stiv : null);
                if (stripIdx.HasValue && stripIdx.Value is >= 0 and <= 15)
                {
                    string prefix = $"Strip[{stripIdx.Value}]";
                    if (body.TryGetProperty("gainDb", out var gEl) && gEl.ValueKind == JsonValueKind.Number)
                        sb.Append(string.Create(CultureInfo.InvariantCulture, $"{prefix}.Gain = {gEl.GetDouble():0.0}; "));
                    else if (body.TryGetProperty("gain", out var g2El) && g2El.ValueKind == JsonValueKind.Number)
                        sb.Append(string.Create(CultureInfo.InvariantCulture, $"{prefix}.Gain = {g2El.GetDouble():0.0}; "));
                    if (body.TryGetProperty("mute", out var mEl) && mEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        sb.Append($"{prefix}.Mute = {(mEl.GetBoolean() ? 1 : 0)}; ");
                    if (body.TryGetProperty("solo", out var soEl) && soEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        sb.Append($"{prefix}.Solo = {(soEl.GetBoolean() ? 1 : 0)}; ");
                    if (body.TryGetProperty("mono", out var moEl) && moEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        sb.Append($"{prefix}.Mono = {(moEl.GetBoolean() ? 1 : 0)}; ");
                    if (body.TryGetProperty("gate", out var gtEl) && gtEl.ValueKind == JsonValueKind.Number)
                        sb.Append(string.Create(CultureInfo.InvariantCulture, $"{prefix}.Gate = {gtEl.GetDouble():0.0}; "));
                    if (body.TryGetProperty("comp", out var cpEl) && cpEl.ValueKind == JsonValueKind.Number)
                        sb.Append(string.Create(CultureInfo.InvariantCulture, $"{prefix}.Comp = {cpEl.GetDouble():0.0}; "));
                    foreach (var (prop, vmBus) in new[] { ("a1", "A1"), ("a2", "A2"), ("a3", "A3"), ("a4", "A4"), ("a5", "A5"), ("b1", "B1"), ("b2", "B2"), ("b3", "B3") })
                    {
                        if (body.TryGetProperty(prop, out var bRouteEl) && bRouteEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            sb.Append($"{prefix}.{vmBus} = {(bRouteEl.GetBoolean() ? 1 : 0)}; ");
                    }
                }

                int? busIdx = body.TryGetProperty("bus", out var buEl) && buEl.TryGetInt32(out int buv) ? buv
                    : (body.TryGetProperty("busIndex", out var buiEl) && buiEl.TryGetInt32(out int buiv) ? buiv : null);
                if (busIdx.HasValue && busIdx.Value is >= 0 and <= 15)
                {
                    string prefix = $"Bus[{busIdx.Value}]";
                    if (body.TryGetProperty("gainDb", out var bgEl) && bgEl.ValueKind == JsonValueKind.Number)
                        sb.Append(string.Create(CultureInfo.InvariantCulture, $"{prefix}.Gain = {bgEl.GetDouble():0.0}; "));
                    else if (body.TryGetProperty("gain", out var bg2El) && bg2El.ValueKind == JsonValueKind.Number)
                        sb.Append(string.Create(CultureInfo.InvariantCulture, $"{prefix}.Gain = {bg2El.GetDouble():0.0}; "));
                    if (body.TryGetProperty("mute", out var bmEl) && bmEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        sb.Append($"{prefix}.Mute = {(bmEl.GetBoolean() ? 1 : 0)}; ");
                    if (body.TryGetProperty("eqOn", out var eqEl) && eqEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        sb.Append($"{prefix}.EQ.on = {(eqEl.GetBoolean() ? 1 : 0)}; ");
                }

                if (sb.Length > 0)
                    return Results.Json(audioMic.ApplyVoicemeeterScript(sb.ToString().Trim()));
            }

            return Results.Json(audioMic.ApplyVoicemeeterScript(""));
        });

        app.MapPost("/api/audio/voicemeeter/restart-engine", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.RestartVoicemeeterAudioEngine()));

        app.MapGet("/api/audio/eqapo/hook-audit", (AudioAndMicService audioMic) =>
            Results.Json(audioMic.GetEqualizerApoDeviceHookAudit()));

        app.MapPost("/api/audio/eqapo/scene-preset", (JsonElement body, AudioAndMicService audioMic) =>
        {
            string presetId = body.ValueKind == JsonValueKind.Object
                ? (body.TryGetProperty("presetId", out var pidEl) && pidEl.ValueKind == JsonValueKind.String ? (pidEl.GetString() ?? "")
                    : body.TryGetProperty("preset", out var pEl) && pEl.ValueKind == JsonValueKind.String ? (pEl.GetString() ?? "")
                    : body.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? (idEl.GetString() ?? "")
                    : "")
                : "";
            string? targetDev = body.ValueKind == JsonValueKind.Object
                ? (body.TryGetProperty("targetDeviceName", out var tdEl) && tdEl.ValueKind == JsonValueKind.String ? tdEl.GetString()
                    : body.TryGetProperty("deviceName", out var dnEl) && dnEl.ValueKind == JsonValueKind.String ? dnEl.GetString()
                    : null)
                : null;
            return Results.Json(audioMic.ApplySceneEqPreset(presetId, targetDev));
        });

        // 4. Headless Virtual Display Driver (VDD / Virtual-Display-Driver) Zero-HDMI Streaming Manager
        app.MapGet("/api/display/virtual-headless/status", (HardwareAndTvService hwTv) =>
            Results.Json(hwTv.GetHeadlessVirtualDisplayStatus()));

        app.MapPost("/api/display/virtual-headless/install", async (HardwareAndTvService hwTv) =>
            Results.Json(await hwTv.InstallVirtualDisplayDriverAsync()));

        app.MapPost("/api/display/virtual-headless/toggle", async (JsonElement body, HardwareAndTvService hwTv) =>
        {
            bool enabled = !body.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False;
            int width = body.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : 3840;
            int height = body.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : 2160;
            int refreshHz = body.TryGetProperty("refreshHz", out var hz) && hz.ValueKind == JsonValueKind.Number ? hz.GetInt32() : 120;
            bool hdr = !body.TryGetProperty("hdr", out var hd) || hd.ValueKind != JsonValueKind.False;
            return Results.Json(await hwTv.SetHeadlessVirtualDisplayEnabledAsync(enabled, width, height, refreshHz, hdr));
        });

        // 5. Full Per-Game Advanced OptiScaler Tuning & Legitimate Installed Local DLC File Toggle
        app.MapPost("/api/games/optiscaler-advanced", (
            JsonElement body,
            GameOptimizationEngineService optEngine,
            TasteDiscoveryAndSpaceService taste) =>
        {
            string gameId = body.TryGetProperty("gameId", out var gid) ? (gid.GetString() ?? "") : "";
            string upscalerMode = body.TryGetProperty("upscalerMode", out var um) ? (um.GetString() ?? "fsr31") : "fsr31";
            string proxyDll = body.TryGetProperty("proxyDll", out var pd) ? (pd.GetString() ?? "dxgi.dll") : "dxgi.dll";
            string qualityRatio = body.TryGetProperty("qualityRatio", out var qr) ? (qr.GetString() ?? "auto") : "auto";
            double sharpness = body.TryGetProperty("sharpness", out var sh) && sh.ValueKind == JsonValueKind.Number ? sh.GetDouble() : 0.35;
            string inputApi = body.TryGetProperty("inputApi", out var ia) ? (ia.GetString() ?? "auto") : "auto";
            bool dxgiSpoof = body.TryGetProperty("dxgiSpoofNvidia", out var sp) && sp.ValueKind == JsonValueKind.True;

            string? gameDir = body.TryGetProperty("gameDir", out var gd) ? gd.GetString() : null;
            string? gameName = body.TryGetProperty("gameName", out var gn) ? gn.GetString() : null;
            string? exeName = body.TryGetProperty("exeName", out var ex) ? ex.GetString() : null;

            if (string.IsNullOrWhiteSpace(gameDir) && !string.IsNullOrWhiteSpace(gameId))
            {
                var hit = taste.GetEnrichedGames(false).FirstOrDefault(g =>
                    string.Equals(g["id"]?.ToString(), gameId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(g["name"]?.ToString(), gameId, StringComparison.OrdinalIgnoreCase));
                if (hit != null)
                {
                    gameDir = hit["dir"]?.ToString();
                    gameName ??= hit["name"]?.ToString();
                    exeName ??= hit["exe"]?.ToString();
                }
            }

            return Results.Json(optEngine.ConfigureAdvancedOptiScalerForGame(
                gameId, upscalerMode, proxyDll, qualityRatio, sharpness, inputApi, dxgiSpoof, gameDir, gameName, exeName));
        });

        app.MapPost("/api/dlc-integrity/toggle-local-dlc", (JsonElement body, DlcAndIntegrityService dlcSvc) =>
        {
            string gameId = body.TryGetProperty("gameId", out var gid) ? (gid.GetString() ?? "") : "";
            string dlcIdOrPath = body.TryGetProperty("dlcIdOrPath", out var dp) ? (dp.GetString() ?? "")
                               : (body.TryGetProperty("relativePath", out var rp) ? (rp.GetString() ?? "") : "");
            bool enabled = !body.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False;
            string? gameDir = body.TryGetProperty("gameDir", out var gd) ? gd.GetString() : null;
            bool preview = body.TryGetProperty("preview", out var pv) && pv.ValueKind == JsonValueKind.True;
            string approval = body.TryGetProperty("token", out var tok) ? tok.GetString() ?? "" : "";
            return Results.Json(dlcSvc.ToggleInstalledLocalDlcFile(gameId, dlcIdOrPath, enabled, gameDir, preview, approval));
        });
    }
}
