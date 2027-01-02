using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class Wave5Endpoints
{
    public static void MapWave5Endpoints(this IEndpointRouteBuilder app)
    {
        // 0. Full Configurable Status, Per-Feature Update & 1-Click Factory Reset
        app.MapGet("/api/wave5/status", (Wave5CloudPerksAndEcosystemService wave5) =>
            Results.Json(wave5.GetStatus()));

        app.MapPost("/api/wave5/config", (JsonElement body, Wave5CloudPerksAndEcosystemService wave5) =>
            Results.Json(wave5.UpdateConfig(body)));

        app.MapPost("/api/wave5/reset", (Wave5CloudPerksAndEcosystemService wave5) =>
            Results.Json(wave5.ResetToDefaults()));

        app.MapGet("/api/wave5/ai-router/status", (AiHybridRouterAndVisionService router) =>
        {
            var cfg = router.GetRawConfigSnapshot();
            return Results.Json(new
            {
                ok = true,
                routingMode = cfg.RoutingMode,
                autoZeroVramWhileGaming = cfg.AutoZeroVramWhileGaming,
                autoFallbackToCloudTurboWhenLocalUnloaded = cfg.AutoFallbackToCloudTurboWhenLocalUnloaded,
                status = router.GetMaskedConfigStatus()
            });
        });

        // 1A. Test Streaming Neural TTS Cascade (with automatic local SAPI/Neural fallback)
        app.MapPost("/api/wave5/tts/speak-test", async (
            JsonElement body,
            MobileRemoteAndVoiceAlertsService voiceSvc,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            string text = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("text", out var t)
                ? (t.GetString() ?? "")
                : "Ultimate Control Center Wave 5 neural voice cascade is online with full local fallback.";
            string? lang = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("lang", out var l) ? l.GetString() : null;
            bool ok = await voiceSvc.SpeakTextMultilingualAsync(text, lang);
            string failMsg = wave5.IsCloudTtsActiveWithoutOfflineFallback()
                ? "Cloud Neural TTS unavailable and offline SAPI5 fallback is disabled."
                : "TTS muted or silent mode selected.";
            return Results.Json(new { ok, provider = wave5.LastTtsProviderUsed, message = ok ? "Speaking test phrase via active Neural / Offline TTS cascade." : failMsg });
        });

        // 1C. Bot-Proof Structured Web, PCGamingWiki & Patch-Notes Extractor (Firecrawl -> Tavily -> Exa -> Anchor -> Edge -> Local)
        app.MapPost("/api/wave5/extract/guide", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            string urlOrQuery = body.TryGetProperty("urlOrQuery", out var u) ? (u.GetString() ?? "") : "";
            string? gameName = body.TryGetProperty("gameName", out var g) ? g.GetString() : null;
            bool importToOpt = body.TryGetProperty("importToOptimizer", out var imp) && imp.ValueKind == JsonValueKind.True;
            return Results.Json(await wave5.ExtractCleanGuideOrPatchNotesAsync(urlOrQuery, gameName, importToOpt, ct));
        });

        // 1D. LlamaParse Cloud PDF Manual & Table OCR -> Edge Zero-Key -> 100% Offline Local PDF Parser
        app.MapPost("/api/wave5/extract/pdf", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            string pdfPath = body.TryGetProperty("pdfPath", out var p) ? (p.GetString() ?? "") : "";
            string? gameName = body.TryGetProperty("gameName", out var g) ? g.GetString() : null;
            bool importToOpt = body.TryGetProperty("importToOptimizer", out var imp) && imp.ValueKind == JsonValueKind.True;
            return Results.Json(await wave5.ExtractPdfManualOrGuideMarkdownAsync(pdfPath, gameName, importToOpt, ct));
        });

        // 2A. Multi-Friend Watch Party Topology & LiveKit SFU Session Minting (with TURN/P2P/MonoTorrent/LAN fallback)
        app.MapPost("/api/wave5/watch-party/resolve-topology", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            int peers = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("expectedPeers", out var p) && p.ValueKind == JsonValueKind.Number
                ? p.GetInt32()
                : 3;
            string nick = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("nickname", out var n)
                ? (n.GetString() ?? "Host")
                : "Host";
            return Results.Json(await wave5.ResolveOptimalWatchPartySessionAsync(peers, nick, ct));
        });

        // 2B. Serverless Cloud GPU Turbo Media Offloader (Subtitles & Karaoke Stems + 100% Local Whisper/FFmpeg Fallbacks)
        app.MapPost("/api/wave5/gpu-media/subtitles", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            string path = body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "";
            string? lang = body.TryGetProperty("lang", out var l) ? l.GetString() : "auto";
            if(!LibraryAndModsEndpoints.OptionalIndex(body,"audioStreamIndex",out var audIdx))
                return Results.BadRequest(new {ok=false,message="Invalid source audio index."});
            return Results.Json(await wave5.RunTurboSubtitleGenerationAsync(path, lang, audIdx, ct));
        });

        app.MapPost("/api/wave5/gpu-media/karaoke-instrumental", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            string path = body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(await wave5.GenerateKaraokeInstrumentalTrackAsync(path, ct));
        });

        // 2C. Unkey Scoped Friend Room Tokens + Offline Local HMAC-SHA256 Fallback
        app.MapPost("/api/wave5/auth/friend-token/create", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            string label = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("friendLabel", out var f) ? (f.GetString() ?? "Friend") : "Friend";
            int? ttl = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("ttlHours", out var th) && th.ValueKind == JsonValueKind.Number ? th.GetInt32() : null;
            return Results.Json(await wave5.CreateScopedFriendTokenAsync(label, ttl, ct));
        });

        app.MapPost("/api/wave5/auth/friend-token/revoke", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            string id = body.TryGetProperty("tokenId", out var t) ? (t.GetString() ?? "") : "";
            return Results.Json(await wave5.RevokeScopedFriendTokenAsync(id, ct));
        });

        app.MapGet("/api/wave5/auth/friend-tokens/cloud", async (
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
            Results.Json(await wave5.ListAndReconcileCloudFriendTokensAsync(ct)));

        // 3A. ConfigCat + Edge Zero-Rebuild Remote Hot-Config Refresh
        app.MapGet("/api/wave5/hot-config", (Wave5CloudPerksAndEcosystemService wave5) =>
            Results.Json(new
            {
                ok = true,
                effectiveFlags = wave5.GetEffectiveHotFlags(),
                typedFlags = Wave5CloudPerksAndEcosystemService.CurrentEffectiveHotFlags
            }));

        app.MapPost("/api/wave5/hot-config/refresh", async (Wave5CloudPerksAndEcosystemService wave5, CancellationToken ct) =>
            Results.Json(await wave5.RefreshHotConfigAsync(ct)));

        app.MapPost("/api/wave5/hot-config/publish", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
            Results.Json(await wave5.PublishHotConfigToRelayAsync(body, ct)));

        // 3B. POEditor EN/TR/DE Locale Parity Auditor, Merged Locale Overrides & 1Password CLI (op) Vault Hydrator
        app.MapPost("/api/wave5/locales/audit", async (Wave5CloudPerksAndEcosystemService wave5, CancellationToken ct) =>
            Results.Json(await wave5.AuditAndSyncLocalesAsync(null, ct)));

        app.MapGet("/api/wave5/locales/overrides", (Wave5CloudPerksAndEcosystemService wave5) =>
            Results.Json(wave5.GetLocaleOverrides()));

        app.MapPost("/api/wave5/locales/translate", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            string targetLang = body.TryGetProperty("targetLang", out var tl) ? (tl.GetString() ?? "tr") : "tr";
            string? srt = body.TryGetProperty("srt", out var srtEl) && srtEl.ValueKind == JsonValueKind.String ? srtEl.GetString() : null;
            string? srtPath = body.TryGetProperty("srtPath", out var spEl) && spEl.ValueKind == JsonValueKind.String ? spEl.GetString() : null;
            string? mediaPath = body.TryGetProperty("mediaPath", out var mpEl) && mpEl.ValueKind == JsonValueKind.String ? mpEl.GetString() : null;
            List<string>? items = null;
            if (body.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
            {
                items = itemsEl.EnumerateArray()
                    .Select(x => x.ValueKind == JsonValueKind.String ? (x.GetString() ?? "") : x.ToString())
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToList();
            }
            return Results.Json(await wave5.TranslateStringsOrSubtitleAsync(targetLang, srt, items, ct, srtPath, mediaPath));
        });

        app.MapPost("/api/wave5/1password/hydrate", async (Wave5CloudPerksAndEcosystemService wave5, CancellationToken ct) =>
            Results.Json(await wave5.HydrateFrom1PasswordCliAsync(ct)));

        app.MapPost("/api/wave5/1password/sync-to-vault", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            bool scrub = body.ValueKind == JsonValueKind.Object
                && body.TryGetProperty("scrubPlaintextFromDisk", out var sEl)
                && sEl.ValueKind == JsonValueKind.True;
            return Results.Json(await wave5.ExportLocalSecretsTo1PasswordVaultAsync(scrub, ct));
        });

        app.MapPost("/api/wave5/1password/open-desktop", (Wave5CloudPerksAndEcosystemService wave5) =>
            Results.Json(wave5.Open1PasswordDesktopApp()));

        app.MapPost("/api/wave5/alerts/email-test", async (
            JsonElement body,
            Wave5CloudPerksAndEcosystemService wave5,
            CancellationToken ct) =>
        {
            string subj = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("subject", out var s) ? (s.GetString() ?? "") : "";
            string msg = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("message", out var m) ? (m.GetString() ?? "") : "";
            return Results.Json(await wave5.SendResendAlertEmailAsync(subj, msg, ct));
        });
    }
}
