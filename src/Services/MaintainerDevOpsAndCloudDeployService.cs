using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class DevOpsOutdatedPackageDto
{
    public string Ecosystem { get; init; } = ""; // nuget | npm
    public string Project { get; init; } = "";
    public string Name { get; init; } = "";
    public string CurrentVersion { get; init; } = "";
    public string LatestVersion { get; init; } = "";
}

/// <summary>
/// v10.48.0 In-App Source Framework, Package Upgrade &amp; Cloud Worker Deployment Studio (Maintainer Mode)
/// + Live Cloud Edge &amp; Self-Contained Engine Sync (Friend / Portable Mode).
/// </summary>
public sealed class MaintainerDevOpsAndCloudDeployService
{
    private static readonly HttpClient SharedHttp = CreateSharedHttp();

    private static HttpClient CreateSharedHttp()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(8)
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.RepoUserAgent);
        return client;
    }

    private readonly UserCustomizationAndRulesService _userCustom;
    private readonly Wave3PartyPacksAndStreamingService _wave3;
    private readonly Wave5CloudPerksAndEcosystemService _wave5;
    private readonly SentryTelemetryAndUpdaterService _updater;
    private readonly Wave4SemanticMediaAndHardwareService _wave4;


    public MaintainerDevOpsAndCloudDeployService(
        UserCustomizationAndRulesService userCustom,
        Wave3PartyPacksAndStreamingService wave3,
        Wave5CloudPerksAndEcosystemService wave5,
        SentryTelemetryAndUpdaterService updater,
        Wave4SemanticMediaAndHardwareService wave4)
    {
        _userCustom = userCustom;
        _wave3 = wave3;
        _wave5 = wave5;
        _updater = updater;
        _wave4 = wave4;
    }


    public static (string TargetFramework, string Version, Dictionary<string, string> Packages) ParseCsprojSummary(string csprojXml)
    {
        var pkgs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(csprojXml))
            return ("", "", pkgs);

        string tfm = Regex.Match(csprojXml, @"<TargetFramework>\s*([^<\s]+)\s*</TargetFramework>").Groups[1].Value.Trim();
        string ver = Regex.Match(csprojXml, @"<Version>\s*([^<\s]+)\s*</Version>").Groups[1].Value.Trim();
        foreach (Match m in Regex.Matches(csprojXml, @"<PackageReference\s+Include=""([^""]+)""\s+Version=""([^""]+)"""))
        {
            pkgs[m.Groups[1].Value.Trim()] = m.Groups[2].Value.Trim();
        }
        return (tfm, ver, pkgs);
    }

    public static (string Name, string CompatibilityDate) ParseWranglerJsoncSummary(string jsonc)
    {
        if (string.IsNullOrWhiteSpace(jsonc)) return ("", "");
        string name = Regex.Match(jsonc, @"""name""\s*:\s*""([^""]+)""").Groups[1].Value.Trim();
        string compat = Regex.Match(jsonc, @"""compatibility_date""\s*:\s*""(\d{4}-\d{2}-\d{2})""").Groups[1].Value.Trim();
        return (name, compat);
    }

    private object GetRuntimeStack()
    {
        var w4Json = JsonSerializer.SerializeToElement(_wave4.GetStatus());
        string semanticModel = w4Json.TryGetProperty("semantic", out var sem) && sem.TryGetProperty("modelName", out var sm)
            ? (sm.GetString() ?? "")
            : "";
        string whisperModel = w4Json.TryGetProperty("whisper", out var wh) && wh.TryGetProperty("modelName", out var wm)
            ? (wm.GetString() ?? "")
            : "";

        return new
        {
            appVersion = AppVersionInfo.Version,
            displayVersion = AppVersionInfo.DisplayVersion,
            dotnetRuntime = RuntimeInformation.FrameworkDescription,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            semanticModel,
            whisperModel,
            primaryRelay = "https://ucc.zuhal.dev",
            hotConfigActive = Wave5CloudPerksAndEcosystemService.CurrentEffectiveHotFlags != null
        };
    }

    // A distribution build stays in friend mode even if it runs beside a source tree.
    public Task<object> GetStatusAsync(bool checkOutdated = false, string? repoRootOverride = null)
        => Task.FromResult<object>(new
        {
            ok = true,
            isMaintainerRepo = false,
            runtimeStack = GetRuntimeStack(),
            repo = (object?)null,
            outdatedChecked = false,
            outdatedCount = 0,
            outdatedPackages = Array.Empty<DevOpsOutdatedPackageDto>(),
            job = (object?)null
        });

    public async Task<object> SyncFriendCloudAndCheckReleaseAsync(CancellationToken ct = default)
    {
        var hotRes = await _wave5.RefreshHotConfigAsync(ct);
        var updRes = await _updater.CheckForUpdateAsync(ct);

        string edgeVersion = "";
        bool edgeReachable = false;
        try
        {
            using var resp = await SharedHttp.GetAsync("https://ucc.zuhal.dev/api/canary", ct);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                edgeReachable = doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
                if (doc.RootElement.TryGetProperty("version", out var vEl))
                    edgeVersion = vEl.GetString() ?? "";
            }
        }
        catch { }

        var updEl = JsonSerializer.SerializeToElement(updRes);
        bool updateAvail = updEl.TryGetProperty("updateAvailable", out var ua) && ua.ValueKind == JsonValueKind.True;
        string updMsg = updEl.TryGetProperty("message", out var m) ? (m.GetString() ?? "") : "";

        return new
        {
            ok = true,
            edgeReachable,
            edgeVersion,
            currentVersion = AppVersionInfo.Version,
            updateAvailable = updateAvail,
            hotConfig = hotRes,
            releaseCheck = updRes,
            message = updateAvail
                ? $"Synced live edge cascades from ucc.zuhal.dev — newer engine release ({edgeVersion}) is ready to 1-click apply!"
                : $"Synced live edge AI/TTS cascades & hot-config (ucc.zuhal.dev {(edgeReachable ? $"online v{edgeVersion}" : "cached")}) — {updMsg}"
        };
    }



}
