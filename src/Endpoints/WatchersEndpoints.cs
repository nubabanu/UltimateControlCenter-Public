using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class WatchersEndpoints
{
    public static void MapWatchersEndpoints(this WebApplication app)
    {
        app.MapGet("/api/watchers/sharing", (FriendsAndPartyService friends,AudioAutomationAndRemoteService remote,UniversalSmartTvAndCastService tv) =>
            Results.Json(new {localOnly=PcProfileManager.LocalOnly,services=new[]{friends.ShareSummary(),remote.ShareSummary(),tv.ShareSummary()}}));

        app.MapGet("/api/watchers/status", async (HttpRequest req, NativeAutomationWatchersService watchers) =>
        {
            bool refresh = req.Query["refresh"].FirstOrDefault() is "1" or "true";
            return Results.Json(await watchers.GetStatusAsync(refresh));
        });

        app.MapPost("/api/watchers/config", (JsonElement body, NativeAutomationWatchersService watchers) =>
            Results.Json(watchers.UpdateConfigPatch(body)));

        app.MapPost("/api/watchers/oled-preview", (NativeAutomationWatchersService watchers) =>
            Results.Json(watchers.RequestOledPreview()));

        app.MapPost("/api/watchers/mode", async (JsonElement body, NativeAutomationWatchersService watchers) =>
        {
            bool useNative = !body.TryGetProperty("useNative", out var u) || u.GetBoolean();
            return Results.Json(await watchers.SetModeAsync(useNative));
        });

        app.MapPost("/api/watchers/recover", (NativeAutomationWatchersService watchers) =>
            Results.Json(watchers.RecoverWatcherSettings()));

        app.MapPost("/api/watchers/reset-defaults", (NativeAutomationWatchersService watchers) =>
            Results.Json(watchers.ResetDefaults()));

        app.MapPost("/api/watchers/reset-section", (JsonElement body, NativeAutomationWatchersService watchers) =>
        {
            string sec = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("section", out var s) ? (s.GetString() ?? "all") : "all";
            return Results.Json(watchers.ResetWatcherSection(sec));
        });

        app.MapPost("/api/watchers/autostart", (JsonElement body, NativeAutomationWatchersService watchers) =>
        {
            bool enable = !body.TryGetProperty("enable", out var e) || e.GetBoolean();
            return Results.Json(watchers.SetAutoStartEnabled(enable,body.TryGetProperty("tray",out var tray)?tray.GetBoolean():null));
        });

        app.MapGet("/api/watchers/shortcuts", (NativeAutomationWatchersService watchers) =>
            Results.Json(watchers.GetShortcutsSnapshot()));

        app.MapPost("/api/watchers/shortcuts", async (JsonElement body, NativeAutomationWatchersService watchers) =>
        {
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            List<GlobalShortcutBinding>? list = null;
            if (body.ValueKind == JsonValueKind.Array)
                list = JsonSerializer.Deserialize<List<GlobalShortcutBinding>>(body.GetRawText(), opts);
            else if (body.TryGetProperty("shortcuts", out var scEl))
                list = JsonSerializer.Deserialize<List<GlobalShortcutBinding>>(scEl.GetRawText(), opts);
            return Results.Json(await watchers.SaveShortcutsAsync(list ?? new List<GlobalShortcutBinding>()));
        });

        app.MapPost("/api/watchers/shortcuts/probe", (JsonElement body, NativeAutomationWatchersService watchers) =>
        {
            string hk = body.TryGetProperty("hotkey", out var hEl) ? (hEl.GetString() ?? "") : "";
            string? ignore = body.TryGetProperty("ignoreId", out var iEl) ? iEl.GetString() : null;
            return Results.Json(watchers.ProbeShortcut(hk, ignore));
        });

        app.MapPost("/api/watchers/shortcuts/reset", async (NativeAutomationWatchersService watchers) =>
            Results.Json(await watchers.ResetShortcutsAsync()));

        app.MapPost("/api/watchers/shortcuts/reset-one", async (JsonElement body, NativeAutomationWatchersService watchers) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(await watchers.ResetSingleShortcutAsync(id));
        });

        app.MapPost("/api/watchers/shortcuts/trigger", (JsonElement body, NativeAutomationWatchersService watchers) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(watchers.TriggerShortcutById(id));
        });

        app.MapPost("/api/watchers/shortcuts/reregister", async (NativeAutomationWatchersService watchers) =>
            Results.Json(await watchers.ReregisterAllShortcutsAsync()));

        app.MapGet("/api/watchers/shortcuts/inspect", (NativeAutomationWatchersService watchers) =>
            Results.Json(watchers.InspectSystemShortcuts()));
    }
}
