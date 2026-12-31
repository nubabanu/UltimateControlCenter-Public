using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class Wave7Endpoints
{
    public static void MapWave7Endpoints(this WebApplication app)
    {
        app.MapGet("/api/wave7/status", async (HttpContext ctx, Wave7PortabilityAndSelfHealingService svc) =>
        {
            string? mode = ctx.Request.Query["mode"].FirstOrDefault();
            bool force = ctx.Request.Query["refresh"].FirstOrDefault() is "1" or "true";
            return Results.Json(await svc.GetFullStatusAsync(mode, force));
        });

        app.MapPost("/api/wave7/config", (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
            Results.Json(svc.UpdateStudioConfig(body)));

        // Pitch 1: Universal Path Doctor & NTFS FileId + 12 KB XxHash64 Auto-Healer
        app.MapPost("/api/wave7/path-doctor/scan", async (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
        {
            bool autoHeal = !body.TryGetProperty("autoHeal", out var ah) || ah.GetBoolean();
            var res = await svc.ScanAndHealPathsAsync(autoHealSafe: autoHeal, emitToastOnlyIfHealed: false);
            svc.InvalidateStatusCache();
            return Results.Json(res);
        });

        // Pitch 2: Zero-Footprint Portable NVMe/USB Mode
        app.MapPost("/api/wave7/portable-mode", (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
        {
            bool enabled = body.TryGetProperty("enabled", out var en) && en.GetBoolean();
            bool dualMerge = !body.TryGetProperty("dualLibraryMerge", out var dm) || dm.GetBoolean();
            var res = svc.SetPortableUsbMode(enabled, dualMerge);
            svc.InvalidateStatusCache();
            return Results.Json(res);
        });

        // Pitch 3: Native Multi-Device Equalizer APO Studio + Dual Pink Mic Binding
        app.MapGet("/api/wave7/eq-apo/status", (Wave7PortabilityAndSelfHealingService svc) =>
            Results.Json(svc.GetEqualizerApoMultiDeviceStatus()));

        app.MapPost("/api/wave7/eq-apo/bind-dual-mics", (Wave7PortabilityAndSelfHealingService svc) =>
        {
            var res = svc.EnsureDualPinkMicsBoundInEqualizerApo(emitToast: true);
            svc.InvalidateStatusCache();
            return Results.Json(res);
        });

        app.MapPost("/api/wave7/eq-apo/apply-per-device", (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (body.TryGetProperty("bindings", out var b) && b.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in b.EnumerateObject())
                    map[prop.Name] = prop.Value.GetString() ?? "";
            }
            var res = svc.ApplyPerDeviceEqualizerApoBindings(map);
            svc.InvalidateStatusCache();
            return Results.Json(res);
        });

        // Pitch 4: Local AI Multi-Cache Discovery, GGUF 4KB VRAM Math & Instant 0-MB VRAM Unloader
        app.MapGet("/api/wave7/local-ai/models", async (Wave7PortabilityAndSelfHealingService svc) =>
            Results.Json(await svc.DiscoverAllLocalAiModelsWithVramMathAsync()));

        app.MapPost("/api/wave7/local-ai/unload-vram", async (Wave7PortabilityAndSelfHealingService svc) =>
        {
            var res = await svc.UnloadAllLocalAiVramImmediatelyAsync("Manual 1-Click VRAM Eviction", emitToast: true);
            svc.InvalidateStatusCache();
            return Results.Json(res);
        });

        // Pitch 5: Hardware-Clean AES-256-GCM Cross-PC Identity & Save Sync
        app.MapPost("/api/wave7/cross-pc-sync/export", (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
        {
            string pass = body.TryGetProperty("passphrase", out var p) ? (p.GetString() ?? "") : "";
            bool saves = body.TryGetProperty("includeSaves", out var s) && s.GetBoolean();
            byte[] bytes = svc.BuildEncryptedCrossPcIdentityBundle(pass, saves);
            return Results.Json(new
            {
                ok = true,
                sizeKb = Math.Round(bytes.Length / 1024.0, 1),
                fileName = $"UCC-CrossPC-Sync-{DateTime.Now:yyyyMMdd-HHmm}.ucc-sync",
                base64 = Convert.ToBase64String(bytes),
                message = $"Created AES-256-GCM encrypted Cross-PC Sync bundle ({Math.Round(bytes.Length / 1024.0, 1)} KB, hardware paths excluded)!"
            });
        });

        app.MapPost("/api/wave7/cross-pc-sync/import", (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
        {
            try
            {
                string pass = body.TryGetProperty("passphrase", out var p) ? (p.GetString() ?? "") : "";
                string b64 = body.TryGetProperty("base64", out var b) ? (b.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(b64))
                    return Results.Json(new { ok = false, message = "Missing encrypted bundle payload." });
                byte[] packet = Convert.FromBase64String(b64.Trim());
                return Results.Json(svc.ImportEncryptedCrossPcIdentityBundle(packet, pass));
            }
            catch (Exception ex)
            {
                return Results.Json(new { ok = false, message = $"Decryption or import failed (check passphrase): {ex.Message}" });
            }
        });

        // Pitch 7: Auto-Synced Ludusavi config.yaml, Native JSON '--api' Time-Machine & Rescued Save Importer
        app.MapPost("/api/wave7/ludusavi/sync", (Wave7PortabilityAndSelfHealingService svc) =>
            Results.Json(svc.SyncLudusaviConfigFromProfile(emitToast: true)));

        app.MapGet("/api/wave7/ludusavi/backups", async (HttpRequest req, Wave7PortabilityAndSelfHealingService svc) =>
        {
            string? filter = req.Query["game"].FirstOrDefault() ?? req.Query["filter"].FirstOrDefault();
            return Results.Json(await svc.GetLudusaviBackupsCatalogAsync(filter));
        });

        app.MapPost("/api/wave7/ludusavi/backup-now", async (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
        {
            string? gameName = null;
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("gameName", out var gn) && gn.ValueKind == JsonValueKind.String)
                    gameName = gn.GetString();
                else if (body.TryGetProperty("game", out var g) && g.ValueKind == JsonValueKind.String)
                    gameName = g.GetString();
            }
            return Results.Json(await svc.RunLudusaviBackupApiAsync(gameName));
        });

        app.MapPost("/api/wave7/ludusavi/restore", async (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
        {
            string gameName = "";
            string? backupId = null;
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("gameName", out var gn) && gn.ValueKind == JsonValueKind.String)
                    gameName = gn.GetString() ?? "";
                else if (body.TryGetProperty("game", out var g) && g.ValueKind == JsonValueKind.String)
                    gameName = g.GetString() ?? "";
                if (body.TryGetProperty("backupId", out var bid) && bid.ValueKind == JsonValueKind.String)
                    backupId = bid.GetString();
            }
            return Results.Json(await svc.RestoreLudusaviBackupApiAsync(gameName, backupId));
        });

        app.MapPost("/api/wave7/ludusavi/import-rescued", (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
        {
            string folder = body.TryGetProperty("sourcePath", out var sp) ? (sp.GetString() ?? "") : "";
            return Results.Json(svc.ImportRescuedSaveFolderToVault(folder));
        });

        // Pitch 8: Multi-Game 480 Hz Competitive Roster & All-Engine HDR Peak-Nits Sync
        app.MapPost("/api/wave7/competitive/roster", (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
        {
            var list = new List<string>();
            if (body.TryGetProperty("games", out var ga) && ga.ValueKind == JsonValueKind.Array)
                foreach (var g in ga.EnumerateArray())
                    if (!string.IsNullOrWhiteSpace(g.GetString())) list.Add(g.GetString()!);
            return Results.Json(svc.UpdateCompetitiveRoster(list));
        });

        app.MapPost("/api/wave7/hdr/sync-all-engines", async (Wave7PortabilityAndSelfHealingService svc) =>
            Results.Json(await svc.SyncAllEnginesHdrPeakNitsAsync()));

        // Pitch 9: Volume GUIDs & Zero-Admin NVMe Thermal Health
        app.MapGet("/api/wave7/storage/health", () =>
            Results.Json(new
            {
                ok = true,
                drives = UniversalPlatformResolver.GetAllDriveHardwareSnapshots(),
                recentRemaps = UniversalPlatformResolver.GetRecentVolumeRemaps()
            }));

        // Pitch 10: Sanitized Zero-Secret '.ucc-blueprint.json' Exporter & Importer
        app.MapGet("/api/wave7/blueprint/export", (Wave7PortabilityAndSelfHealingService svc) =>
        {
            string json = svc.ExportSanitizedFriendBlueprintJson();
            return Results.Json(new
            {
                ok = true,
                fileName = $"UCC-Friend-Blueprint-{AppVersionInfo.DisplayVersion}.ucc-blueprint.json",
                blueprintJson = json
            });
        });

        app.MapPost("/api/wave7/blueprint/import", (JsonElement body, Wave7PortabilityAndSelfHealingService svc) =>
        {
            try
            {
                string raw = body.TryGetProperty("blueprintJson", out var bj)
                    ? (bj.ValueKind == JsonValueKind.String ? (bj.GetString() ?? "") : bj.GetRawText())
                    : body.GetRawText();
                return Results.Json(svc.ImportSanitizedFriendBlueprintJson(raw));
            }
            catch (Exception ex)
            {
                return Results.Json(new { ok = false, message = $"Blueprint import failed: {ex.Message}" });
            }
        });
    }
}
