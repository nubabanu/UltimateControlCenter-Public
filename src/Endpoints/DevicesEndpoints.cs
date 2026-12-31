using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class DevicesEndpoints
{
    public static void MapDevicesEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/devices/all", (HttpRequest req, DevicesAndHistoryService devices) =>
        {
            bool rescan = req.Query["rescan"] == "1";
            bool includeHidden = req.Query["includeHidden"] == "1";
            bool includeGhosts = req.Query["includeGhosts"] == "1";
            return Results.Json(devices.GetAllDevicesAndHistory(rescan, includeHidden, includeGhosts));
        });

        app.MapPost("/api/devices/prefs", (JsonElement body, DevicesAndHistoryService devices) =>
            Results.Json(devices.SaveDevicePreferences(body)));

        app.MapPost("/api/devices/forget", (JsonElement body, DevicesAndHistoryService devices) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            return Results.Json(devices.ForgetDevice(id));
        });

        app.MapPost("/api/devices/bulk", (JsonElement body, DevicesAndHistoryService devices) =>
        {
            string act = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
            var ids = new List<string>();
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                    if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                        ids.Add(el.GetString()!);
            }
            return Results.Json(devices.ExecuteBulkDeviceLedgerAction(act, ids));
        });

        app.MapPost("/api/devices/display-mode", async (JsonElement body, DevicesAndHistoryService devices, HardwareAndTvService hwTv) =>
        {
            string mode = body.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? "") : "";
            bool? powerOffOverride = body.TryGetProperty("powerOffTv", out var pEl) && (pEl.ValueKind == JsonValueKind.True || pEl.ValueKind == JsonValueKind.False)
                ? pEl.GetBoolean()
                : null;
            return Results.Json(await devices.SwitchDisplayTopologyAsync(mode, hwTv, powerOffOverride));
        });

        app.MapPost("/api/devices/open-settings", (JsonElement body, DevicesAndHistoryService devices) =>
        {
            string target = body.TryGetProperty("target", out var tEl) ? (tEl.GetString() ?? "") : "";
            return Results.Json(devices.OpenWindowsDeviceSettings(target));
        });

        // Native Windows Mouse & Keyboard Tuning
        app.MapGet("/api/devices/input", (InputTuningService input) =>
            Results.Json(input.GetState()));

        app.MapPost("/api/devices/input/apply", (InputSettingsSnapshot snap, InputTuningService input) =>
            Results.Json(input.ApplySettings(snap)));

        app.MapPost("/api/devices/input/preset", (JsonElement body, InputTuningService input) =>
        {
            string preset = body.TryGetProperty("preset", out var pEl) ? (pEl.GetString() ?? "") : "";
            return Results.Json(input.ApplyPreset(preset));
        });

        app.MapPost("/api/devices/input/restore", (InputTuningService input) =>
            Results.Json(input.RestoreBackup()));

        app.MapPost("/api/devices/input/launch-vendor", (JsonElement body, InputTuningService input) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            return Results.Json(input.LaunchVendorApp(id));
        });

        app.MapPost("/api/devices/input/open-cpl", (JsonElement body, InputTuningService input) =>
        {
            string target = body.TryGetProperty("target", out var tEl) ? (tEl.GetString() ?? "") : "";
            return Results.Json(input.OpenControlPanel(target));
        });

        // v7.99 Universal Per-Device Deep Inspector, Live Controller/Wheel Telemetry & Hardware Troubleshooter
        app.MapGet("/api/devices/inspect", async (HttpRequest req, DeviceControlAndDiagnosticsService diag) =>
        {
            string id = req.Query["id"].FirstOrDefault() ?? "";
            return Results.Json(await diag.InspectDeviceDeepAsync(id));
        });

        app.MapGet("/api/devices/controller-live", (DeviceControlAndDiagnosticsService diag) =>
            Results.Json(diag.PollLiveControllerTelemetry()));

        app.MapPost("/api/devices/action", async (JsonElement body, DeviceControlAndDiagnosticsService diag) =>
            Results.Json(await diag.ExecuteDeviceActionAsync(body)));

        // v10.11 Universal Peripherals, Sim-Rig (Wheels/Pedals/Shifters), HidHide, Native DDC/CI, RGB, Layout Guard & Webcam/BT
        app.MapGet("/api/devices/peripherals/studio", async (UniversalPeripheralEngineService periph) =>
            Results.Json(await periph.GetFullPeripheralStudioSnapshotAsync()));

        app.MapGet("/api/devices/ddc", async (UniversalPeripheralEngineService periph) =>
            Results.Json(await periph.GetUniversalDdcMonitorsAsync()));

        app.MapPost("/api/devices/ddc/set", async (JsonElement body, UniversalPeripheralEngineService periph) =>
        {
            int idx = body.TryGetProperty("monitorIndex", out var mEl) && mEl.TryGetInt32(out int mv) ? mv : 0;
            string feat = body.TryGetProperty("feature", out var fEl) ? (fEl.GetString() ?? "brightness") : "brightness";
            string val = body.TryGetProperty("value", out var vEl) ? (vEl.ValueKind == JsonValueKind.String ? (vEl.GetString() ?? "") : vEl.ToString()) : "";
            return Results.Json(await periph.SetUniversalDdcFeatureAsync(idx, feat, val));
        });

        app.MapPost("/api/devices/ddc/set-all", async (JsonElement body, UniversalPeripheralEngineService periph) =>
        {
            string feat = body.TryGetProperty("feature", out var fEl) ? (fEl.GetString() ?? "brightness") : "brightness";
            string val = body.TryGetProperty("value", out var vEl) ? (vEl.ValueKind == JsonValueKind.String ? (vEl.GetString() ?? "") : vEl.ToString()) : "";
            return Results.Json(await periph.SetAllUniversalDdcFeatureAsync(feat, val));
        });

        app.MapGet("/api/devices/sim-live", (UniversalPeripheralEngineService periph) =>
            Results.Json(periph.PollAllJoysticksAndSimGear()));

        app.MapPost("/api/devices/sim/ffb-test", async (JsonElement body, UniversalPeripheralEngineService periph) =>
        {
            int pct = body.TryGetProperty("strengthPct", out var sEl) && sEl.TryGetInt32(out int sv) ? sv : 25;
            return Results.Json(await periph.TestWheelForceFeedbackAsync(pct));
        });

        app.MapPost("/api/devices/sim/launch-tool", (JsonElement body, UniversalPeripheralEngineService periph) =>
        {
            string id = body.TryGetProperty("id", out var iEl) ? (iEl.GetString() ?? "") : "";
            return Results.Json(periph.LaunchSimTool(id));
        });

        app.MapGet("/api/devices/hidhide", async (UniversalPeripheralEngineService periph) =>
            Results.Json(await periph.GetHidHideStatusAsync()));

        app.MapPost("/api/devices/hidhide/action", async (JsonElement body, UniversalPeripheralEngineService periph) =>
        {
            string action = body.TryGetProperty("action", out var aEl) ? (aEl.GetString() ?? "") : "";
            string target = body.TryGetProperty("targetPath", out var tEl) ? (tEl.GetString() ?? "") : "";
            return Results.Json(await periph.ExecuteHidHideActionAsync(action, target));
        });

        app.MapGet("/api/devices/rgb", (UniversalPeripheralEngineService periph) =>
            Results.Json(periph.GetRgbHubStatus()));

        app.MapPost("/api/devices/rgb/apply", async (JsonElement body, UniversalPeripheralEngineService periph) =>
        {
            string action = body.TryGetProperty("action", out var aEl) ? (aEl.GetString() ?? "set_color") : "set_color";
            string hex = body.TryGetProperty("hexColor", out var hEl) ? (hEl.GetString() ?? "#38BDF8") : "#38BDF8";
            int bri = body.TryGetProperty("brightness", out var bEl) && bEl.TryGetInt32(out int bv) ? bv : 45;
            string mode = body.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? "Static") : "Static";
            string prof = body.TryGetProperty("profileName", out var pEl) ? (pEl.GetString() ?? "") : "";
            int? devIdx = body.TryGetProperty("deviceIndex", out var dEl) && dEl.TryGetInt32(out int dv) && dv >= 0 ? dv : null;
            return Results.Json(await periph.ApplyRgbControlAsync(action, hex, bri, mode, prof, devIdx));
        });

        app.MapGet("/api/devices/keyboard-layout", (UniversalPeripheralEngineService periph) =>
            Results.Json(periph.GetKeyboardLayoutGuardState()));

        app.MapPost("/api/devices/keyboard-layout/guard", (JsonElement body, UniversalPeripheralEngineService periph) =>
        {
            bool dis = !body.TryGetProperty("disableAltShiftHijack", out var dEl) || dEl.GetBoolean();
            return Results.Json(periph.SetKeyboardLayoutToggleGuard(dis));
        });

        app.MapGet("/api/devices/webcam-bluetooth", (UniversalPeripheralEngineService periph) =>
            Results.Json(periph.GetWebcamAndBluetoothStatus()));

        // OpenRGB Loopback TCP :6742 Binary SDK, 0-Lux Dark-Room Blackout & Per-Controller Live Lighting
        app.MapPost("/api/devices/openrgb/start-sdk", async (UniversalPeripheralEngineService periph) =>
            Results.Json(await periph.EnsureOpenRgbSdkServerRunningAsync()));

        app.MapPost("/api/devices/openrgb/dark-room", async (HttpRequest req, UniversalPeripheralEngineService periph) =>
        {
            bool enter = true;
            try
            {
                if (req.ContentLength is null or > 0)
                {
                    using var doc = await JsonDocument.ParseAsync(req.Body);
                    var body = doc.RootElement;
                    if (body.ValueKind == JsonValueKind.Object)
                    {
                        if (body.TryGetProperty("enterDarkRoom", out var ed) && ed.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            enter = ed.GetBoolean();
                        else if (body.TryGetProperty("enabled", out var en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            enter = en.GetBoolean();
                        else if (body.TryGetProperty("active", out var ac) && ac.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            enter = ac.GetBoolean();
                        else if (body.TryGetProperty("darkRoom", out var dr) && dr.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            enter = dr.GetBoolean();
                    }
                }
            }
            catch { }
            return Results.Json(await periph.SetCinemaDarkRoomBlackoutAsync(enter));
        });

        app.MapGet("/api/devices/openrgb/controllers", async (UniversalPeripheralEngineService periph) =>
            Results.Json(await periph.GetOpenRgbControllersAsync()));

        // DS4Windows Multi-Path Status, Slot Profile Switcher, Gyro UDP :26760 & Native DualSense Auto-Suspend
        app.MapGet("/api/devices/ds4windows/status", (UniversalPeripheralEngineService periph) =>
            Results.Json(periph.GetDs4WindowsProfilesAndStatus()));

        app.MapPost("/api/devices/ds4windows/action", async (JsonElement body, UniversalPeripheralEngineService periph) =>
        {
            string action = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("action", out var aEl) && aEl.ValueKind == JsonValueKind.String
                ? (aEl.GetString() ?? "")
                : "";
            int slot = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("slot", out var sEl) && sEl.TryGetInt32(out int sv)
                ? sv
                : 0;
            string profileName = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("profileName", out var pEl) && pEl.ValueKind == JsonValueKind.String
                ? (pEl.GetString() ?? "")
                : (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("profile", out var p2El) && p2El.ValueKind == JsonValueKind.String
                    ? (p2El.GetString() ?? "")
                    : "");
            bool? autoSuspend = null;
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("autoSuspendForNativeDualSense", out var asEl) && asEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    autoSuspend = asEl.GetBoolean();
                else if (body.TryGetProperty("autoSuspend", out var as2El) && as2El.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    autoSuspend = as2El.GetBoolean();
                else if (body.TryGetProperty("enabled", out var enEl) && enEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    autoSuspend = enEl.GetBoolean();
            }
            return Results.Json(await periph.ExecuteDs4WindowsActionAsync(action, slot, profileName, autoSuspend));
        });
    }
}
