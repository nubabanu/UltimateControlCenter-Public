using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

#region Hybrid AI Router, Lemonade & Vision Models

public sealed class CloudAiProviderConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = false;
    public string BaseUrl { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string ChatModel { get; set; } = "";
    public string VisionModel { get; set; } = "";
    public bool SupportsVision { get; set; } = true;
    public int Priority { get; set; } = 10;
    public string Notes { get; set; } = "";
}

public sealed class AiTaskRoutingConfig
{
    public string Chat { get; set; } = "auto";        // auto | lemonade | local_llama | cloud
    public string Diagnostics { get; set; } = "auto"; // auto | lemonade | local_llama | cloud
    public string Vision { get; set; } = "cloud_then_local"; // cloud_then_local | local_then_cloud | offline_heuristic
}

public sealed class AiHybridRouterConfig
{
    public string RoutingMode { get; set; } = "auto_hybrid"; // auto_hybrid | lemonade_first | cloud_first | local_llama_only | lemonade_only | cloud_only
    public bool LemonadeEnabled { get; set; } = true;
    public string LemonadeBaseUrl { get; set; } = "http://127.0.0.1:8000/api/v1";
    public string LemonadeModel { get; set; } = ""; // empty = auto-pick first loaded model
    public bool LemonadeReuseKvCache { get; set; } = true;
    public int LemonadeParallelSlots { get; set; } = 4;
    public bool CloudRoutingEnabled { get; set; } = false; // Toggleable — OFF by default for 100% privacy/offline first
    public bool AutoFallbackToLocal { get; set; } = true;  // Always falls back to Lemonade / llama.cpp if credits end or cloud is down
    public bool AutoZeroVramWhileGaming { get; set; } = true; // Configurable: prefer 0-VRAM Cloud/Edge first while a 3D game is running
    public bool AutoFallbackToCloudTurboWhenLocalUnloaded { get; set; } = true; // Zero-key ucc_cloud_turbo automatic failover when Local AI (llama-server.exe) is unloaded for gaming
    public int CircuitBreakerCooldownSec { get; set; } = 300;
    public string HuggingFaceToken { get; set; } = "";     // Optional for gated HF GGUF repos
    // Configurable Dense-LLM PSU Transient Guard (STRICTLY OPT-IN: Maximum Performance is default unless user enables!)
    public bool AutoPsuGuardEnabled { get; set; } = false;
    public double AutoPsuGuardThresholdGb { get; set; } = 8.5;
    public string AutoPsuGuardTargetProfile { get; set; } = "None"; // None | Stock | Quiet
    public bool AutoPsuGuardMicroBatchThrottle { get; set; } = false;
    public AiTaskRoutingConfig TaskRoutes { get; set; } = new();
    public List<CloudAiProviderConfig> CloudProviders { get; set; } = CreateDefaultProviders();

    public static readonly HashSet<string> BuiltInProviderIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "ucc_cloud_turbo", "cerebras", "groq", "sambanova", "mistral", "fireworks",
        "cohere", "openrouter", "gemini", "nebius", "openai", "anthropic",
        "deepseek", "ollama_local", "xai", "custom_openai"
    };

    public static List<CloudAiProviderConfig> CreateDefaultProviders() => new()
    {
        new()
        {
            Id = "ucc_cloud_turbo",
            Name = "UCC Cloud Turbo Edge (Zero-Key Llama 3.3 70B + Llama-4 / Pixtral Vision • ucc.zuhal.dev)",
            Enabled = true,
            BaseUrl = "https://ucc.zuhal.dev/api/room/auto/turbo",
            ChatModel = "ucc-turbo-auto",
            VisionModel = "ucc-turbo-vision",
            SupportsVision = true,
            Priority = 1,
            Notes = "Zero API key required — uses your Room Token on ucc.zuhal.dev (Groq Llama-4 Vision, Mistral Pixtral, SambaNova & Workers AI Llama-3.3-70B) and auto-falls back offline."
        },
        new()
        {
            Id = "cerebras",
            Name = "Cerebras Wafer-Scale Inference (2,200+ tok/s)",
            Enabled = false,
            BaseUrl = "https://api.cerebras.ai/v1",
            ChatModel = "gpt-oss-120b",
            VisionModel = "",
            SupportsVision = false,
            Priority = 2,
            Notes = "Ultra-low-latency (<0.25s) 0-VRAM inference via Cerebras free/developer tier."
        },
        new()
        {
            Id = "groq",
            Name = "Groq LPU Console (800+ tok/s + Llama-4 Vision)",
            Enabled = false,
            BaseUrl = "https://api.groq.com/openai/v1",
            ChatModel = "llama-3.3-70b-versatile",
            VisionModel = "meta-llama/llama-4-scout-17b-16e-instruct",
            SupportsVision = true,
            Priority = 3,
            Notes = "Instant LPU chat + multimodal Llama-4 Scout Screenshot Vision Debugger."
        },
        new()
        {
            Id = "sambanova",
            Name = "SambaNova Cloud RDU",
            Enabled = false,
            BaseUrl = "https://api.sambanova.ai/v1",
            ChatModel = "Meta-Llama-3.3-70B-Instruct",
            VisionModel = "Llama-3.2-11B-Vision-Instruct",
            SupportsVision = true,
            Priority = 4,
            Notes = "High-speed RDU open-weight Llama & Vision models."
        },
        new()
        {
            Id = "mistral",
            Name = "Mistral AI (La Plateforme + Pixtral Vision)",
            Enabled = false,
            BaseUrl = "https://api.mistral.ai/v1",
            ChatModel = "mistral-small-latest",
            VisionModel = "pixtral-12b-2409",
            SupportsVision = true,
            Priority = 5,
            Notes = "Strong multilingual EN / TR / DE chat + Pixtral 12B screenshot vision."
        },
        new()
        {
            Id = "fireworks",
            Name = "Fireworks AI Inference",
            Enabled = false,
            BaseUrl = "https://api.fireworks.ai/inference/v1",
            ChatModel = "accounts/fireworks/models/llama-v3p3-70b-instruct",
            VisionModel = "accounts/fireworks/models/llama-v3p2-11b-vision-instruct",
            SupportsVision = true,
            Priority = 6,
            Notes = "Fast serverless Llama / Qwen / DeepSeek inference & vision."
        },
        new()
        {
            Id = "cohere",
            Name = "Cohere Compatibility API (Multilingual EN/TR/DE)",
            Enabled = false,
            BaseUrl = "https://api.cohere.ai/compatibility/v1",
            ChatModel = "command-a-03-2025",
            VisionModel = "",
            SupportsVision = false,
            Priority = 7,
            Notes = "High-accuracy multilingual Command reasoning & RAG."
        },
        new()
        {
            Id = "openrouter",
            Name = "OpenRouter (Multi-Model Gateway)",
            Enabled = false,
            BaseUrl = "https://openrouter.ai/api/v1",
            ChatModel = "google/gemini-2.5-flash",
            VisionModel = "google/gemini-2.5-flash",
            SupportsVision = true,
            Priority = 8,
            Notes = "One key reaches Gemini, Claude, GPT, Qwen, Llama & free-tier community models."
        },
        new()
        {
            Id = "gemini",
            Name = "Google Gemini API (OpenAI-Compat)",
            Enabled = false,
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
            ChatModel = "gemini-2.5-flash",
            VisionModel = "gemini-2.5-flash",
            SupportsVision = true,
            Priority = 9,
            Notes = "Free-tier AI Studio API key; fast vision + long-context troubleshooting."
        },
        new()
        {
            Id = "nebius",
            Name = "Nebius AI Token Factory",
            Enabled = false,
            BaseUrl = "https://api.studio.nebius.com/v1",
            ChatModel = "Qwen/Qwen2.5-72B-Instruct",
            VisionModel = "Qwen/Qwen2-VL-72B-Instruct",
            SupportsVision = true,
            Priority = 10,
            Notes = "High-throughput hosted open-weight models via Nebius AI Cloud."
        },
        new()
        {
            Id = "openai",
            Name = "OpenAI API (GPT-4.1 / o4-mini)",
            Enabled = false,
            BaseUrl = "https://api.openai.com/v1",
            ChatModel = "gpt-4.1",
            VisionModel = "gpt-4.1",
            SupportsVision = true,
            Priority = 11,
            Notes = "Official OpenAI API for GPT-4.1, GPT-4o, and o4-mini reasoning & vision."
        },
        new()
        {
            Id = "anthropic",
            Name = "Anthropic Claude API (OpenAI-Compat)",
            Enabled = false,
            BaseUrl = "https://api.anthropic.com/v1",
            ChatModel = "claude-sonnet-4-20250514",
            VisionModel = "claude-sonnet-4-20250514",
            SupportsVision = true,
            Priority = 12,
            Notes = "Official Anthropic OpenAI-compatible endpoint for Claude Sonnet 4 & Opus 4."
        },
        new()
        {
            Id = "deepseek",
            Name = "DeepSeek API (DeepSeek-V3 / R1)",
            Enabled = false,
            BaseUrl = "https://api.deepseek.com/v1",
            ChatModel = "deepseek-chat",
            VisionModel = "",
            SupportsVision = false,
            Priority = 13,
            Notes = "Official DeepSeek API for DeepSeek-V3 (deepseek-chat) and DeepSeek-R1 (deepseek-reasoner)."
        },
        new()
        {
            Id = "ollama_local",
            Name = "Ollama / LM Studio Endpoint",
            Enabled = false,
            BaseUrl = "http://127.0.0.1:11434/v1",
            ChatModel = "qwen3:8b",
            VisionModel = "llava",
            SupportsVision = true,
            Priority = 14,
            Notes = "Local Ollama (:11434/v1) or LM Studio (:1234/v1) OpenAI-compatible runtime."
        },
        new()
        {
            Id = "xai",
            Name = "xAI Grok API",
            Enabled = false,
            BaseUrl = "https://api.x.ai/v1",
            ChatModel = "grok-3-mini",
            VisionModel = "grok-2-vision-1212",
            SupportsVision = true,
            Priority = 15,
            Notes = "Fast reasoning & vision models via xAI API."
        },
        new()
        {
            Id = "custom_openai",
            Name = "Custom OpenAI-Compatible (Ollama / LM Studio / Local LAN)",
            Enabled = false,
            BaseUrl = "http://127.0.0.1:11434/v1",
            ChatModel = "llama3",
            VisionModel = "llava",
            SupportsVision = true,
            Priority = 16,
            Notes = "Any local or self-hosted OpenAI-compatible server (Ollama, LM Studio, vLLM)."
        }
    };
}

public sealed record AiResolvedRouteTarget(
    string Kind,        // lemonade | cloud | local_llama
    string ProviderId,
    string DisplayName,
    string ChatEndpointUrl,
    string? BearerToken,
    string? ModelName,
    bool SupportsVision,
    bool IsLocal
)
{
    public bool ReuseKvCache { get; init; } = true;
    public int ParallelSlots { get; init; } = 4;
}

public sealed record GgufHardwareFitScore(
    string Quant,
    string Architecture,
    double FileGb,
    double EstimatedVramGb,
    string FitBadge,
    string PsuSafetyBadge,
    int FitScore,
    string Note
);

public sealed record OfflineImageForensics(
    int Width,
    int Height,
    double MeanLuminance,
    double ClippedHighlightsPct,
    double CrushedBlacksPct,
    double MeanSaturation,
    string ForegroundWindowTitle,
    string ForegroundProcessName,
    List<string> DetectedIssues,
    List<string> RecommendedFixes
);

#endregion

/// <summary>
/// v10.14 Hybrid Local + Cloud AI Router, AMD Lemonade Server (v2026.52.0+) First-Class Integration,
/// Screenshot Vision Debugger (Cloud / Local Vision + 100% Offline Pixel/HDR Forensics Fallback),
/// and Hugging Face GGUF Model Store with GPU VRAM &amp; PSU Transient Fit Scoring.
/// Every cloud capability is 100% toggleable and falls back automatically to local inference on failure/quota exhaustion.
/// </summary>
public sealed class AiHybridRouterAndVisionService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            MaxConnectionsPerServer = 12
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.RepoUserAgent);
        return c;
    }

    private readonly ProcessRunner _runner;
    private readonly string _cfgPath;
    private readonly Lock _lock = new();
    private AiHybridRouterConfig _cfg;

    // Circuit-breaker cooldown per provider id (auto-skips failed/out-of-credit providers without stalling every turn!)
    private readonly ConcurrentDictionary<string, (DateTime UntilUtc, string Reason)> _cooldowns = new(StringComparer.OrdinalIgnoreCase);
    private string _lastActiveProvider = "local_llama";
    private string _lastFailoverNote = "";
    private string _cachedLemonadeModel = "";
    private string[] _cachedLemonadeModels = Array.Empty<string>();
    private string _activeLemonadeBaseUrl = "";
    private DateTime _cachedLemonadeModelUtc = DateTime.MinValue;
    private Process? _managedLemonadeProc;
    private readonly Lock _lemonadeProcLock = new();
    private Func<(string RelayBaseUrl, string RoomId, string RoomToken)>? _cloudPartyResolver;
    private Func<bool>? _isGameActiveResolver;

    public Action<string, string, long, bool, string>? OnAiSpanRecorded;
    private AiRouteOutcome _lastRouteOutcome = new OfflineHeuristicRouteFallback("Not yet evaluated", 0);

    public AiRouteOutcome GetLastRouteOutcome()
    {
        lock (_lock) return _lastRouteOutcome;
    }

    public static AiRouteOutcome ClassifyRouteOutcome(
        AiResolvedRouteTarget? hitTarget,
        string fallbackReason = "Offline heuristic / local fallback active",
        int attemptedProviders = 0)
    {
        if (hitTarget == null)
            return new OfflineHeuristicRouteFallback(fallbackReason, attemptedProviders);

        if (hitTarget.Kind.Equals("lemonade", StringComparison.OrdinalIgnoreCase) ||
            hitTarget.Kind.Equals("local_llama", StringComparison.OrdinalIgnoreCase))
        {
            return new LocalLemonadeRouteHit(
                ModelName: string.IsNullOrWhiteSpace(hitTarget.ModelName) ? hitTarget.ProviderId : hitTarget.ModelName,
                EndpointUrl: hitTarget.ChatEndpointUrl,
                ReuseKvCache: hitTarget.ReuseKvCache,
                ParallelSlots: hitTarget.ParallelSlots);
        }

        return new CloudTurboRouteHit(
            ProviderId: hitTarget.ProviderId,
            DisplayName: hitTarget.DisplayName,
            ModelName: hitTarget.ModelName ?? "auto",
            IsZeroKeyEdge: hitTarget.ProviderId.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase));
    }

    public async Task<AiRouteOutcome> EvaluatePrimaryRouteOutcomeAsync(
        string taskKind,
        int localLlamaPort = 18080,
        bool hasLocalLlamaReady = false,
        CancellationToken ct = default)
    {
        var ordered = await ResolveOrderedTargetsAsync(taskKind, localLlamaPort, hasLocalLlamaReady, ct);
        var outcome = ordered.Count > 0
            ? ClassifyRouteOutcome(ordered[0], attemptedProviders: 0)
            : new OfflineHeuristicRouteFallback($"No live route configured for '{taskKind}'", AttemptedProviders: 0);
        lock (_lock) _lastRouteOutcome = outcome;
        return outcome;
    }

    public void AttachCloudPartyAndGameContext(
        Func<(string RelayBaseUrl, string RoomId, string RoomToken)>? cloudPartyResolver,
        Func<bool>? isGameActiveResolver = null)
    {
        _cloudPartyResolver = cloudPartyResolver;
        _isGameActiveResolver = isGameActiveResolver;
    }

    private static (string AutoRoomId, string AutoRoomToken) DeriveZeroKeyMachineTurboCredentials()
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"ucc-zero-key-turbo|{Environment.MachineName}|{Environment.UserName}"));
        string hex = Convert.ToHexString(hash).ToLowerInvariant();
        return ($"ucc_{hex[..12]}", $"uccturbo_{hex[12..28]}");
    }

    private (string BaseUrl, string Token) ResolveEffectiveProviderCredentials(CloudAiProviderConfig p)
    {
        if (p.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase))
        {
            (string RelayBaseUrl, string RoomId, string RoomToken) cp = _cloudPartyResolver != null
                ? _cloudPartyResolver()
                : ("https://ucc.zuhal.dev", "", "");
            string relay = string.IsNullOrWhiteSpace(cp.RelayBaseUrl) ? "https://ucc.zuhal.dev" : cp.RelayBaseUrl.Trim().TrimEnd('/');
            var (autoRoom, autoTok) = DeriveZeroKeyMachineTurboCredentials();
            bool hasConfiguredPartyRoom = !string.IsNullOrWhiteSpace(cp.RoomId) && (cp.RoomToken?.Trim().Length ?? 0) >= 8;
            string room = hasConfiguredPartyRoom ? cp.RoomId.Trim() : autoRoom;
            string explicitKey = (p.ApiKey ?? "").Trim();
            string tok = explicitKey.Length >= 8
                ? explicitKey
                : (hasConfiguredPartyRoom ? cp.RoomToken!.Trim() : autoTok);
            string url = (string.IsNullOrWhiteSpace(p.BaseUrl) || p.BaseUrl.Contains("/room/auto/", StringComparison.OrdinalIgnoreCase))
                ? $"{relay}/api/room/{Uri.EscapeDataString(room)}/turbo"
                : p.BaseUrl.Trim().TrimEnd('/');
            return (url, tok);
        }
        string directTok = (p.ApiKey ?? "").Trim();
        if (string.IsNullOrEmpty(directTok) && !string.IsNullOrWhiteSpace(p.Id))
        {
            directTok = Wave5CloudPerksAndEcosystemService.TryGetHydratedVaultSecret(MapProviderIdTo1PasswordKeyName(p.Id));
        }
        return ((p.BaseUrl ?? "").Trim().TrimEnd('/'), directTok);
    }

    public static string MapProviderIdTo1PasswordKeyName(string providerId)
    {
        string clean = Regex.Replace((providerId ?? "").Trim().ToUpperInvariant(), @"[^A-Z0-9]+", "_").Trim('_');
        return string.IsNullOrEmpty(clean) ? "" : $"{clean}_API_KEY";
    }

    public int ScrubSecretsFromDisk(ISet<string> verifiedVaultKeys)
    {
        if (verifiedVaultKeys == null || verifiedVaultKeys.Count == 0) return 0;
        int scrubbed = 0;
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(_cfg.HuggingFaceToken) && verifiedVaultKeys.Contains("HUGGINGFACE_TOKEN"))
            {
                _cfg.HuggingFaceToken = "";
                scrubbed++;
            }
            foreach (var p in _cfg.CloudProviders)
            {
                string opKey = MapProviderIdTo1PasswordKeyName(p.Id);
                if (!string.IsNullOrWhiteSpace(p.ApiKey) && !string.IsNullOrEmpty(opKey) && verifiedVaultKeys.Contains(opKey))
                {
                    p.ApiKey = "";
                    scrubbed++;
                }
            }
            if (scrubbed > 0) SaveConfig();
        }
        return scrubbed;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    public AiHybridRouterAndVisionService(ProcessRunner runner)
    {
        _runner = runner;
        string dir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(dir);
        _cfgPath = Path.Combine(dir, "ai-hybrid-router.json");
        _cfg = LoadConfig();
    }

    private AiHybridRouterConfig LoadConfig()
    {
        bool needsPersist = !File.Exists(_cfgPath);
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_cfgPath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var loaded = JsonSerializer.Deserialize<AiHybridRouterConfig>(raw, JsonOpts);
                if (loaded != null)
                {
                    if (!raw.Contains("autoFallbackToCloudTurboWhenLocalUnloaded", StringComparison.OrdinalIgnoreCase))
                    {
                        loaded.AutoFallbackToCloudTurboWhenLocalUnloaded = true;
                        needsPersist = true;
                    }
                    loaded.TaskRoutes ??= new();
                    loaded.CloudProviders ??= AiHybridRouterConfig.CreateDefaultProviders();
                    // Ensure all default provider templates (including zero-key ucc_cloud_turbo) exist & are persisted
                    foreach (var def in AiHybridRouterConfig.CreateDefaultProviders())
                    {
                        var existingProv = loaded.CloudProviders.FirstOrDefault(p => p.Id.Equals(def.Id, StringComparison.OrdinalIgnoreCase));
                        if (existingProv == null)
                        {
                            loaded.CloudProviders.Add(def);
                            needsPersist = true;
                        }
                        else if (existingProv.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(existingProv.VisionModel))
                        {
                            existingProv.VisionModel = "ucc-turbo-vision";
                            existingProv.SupportsVision = true;
                            existingProv.Name = def.Name;
                            existingProv.Notes = def.Notes;
                            needsPersist = true;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(loaded.LemonadeBaseUrl))
                        loaded.LemonadeBaseUrl = "http://127.0.0.1:8000/api/v1";
                    if (string.IsNullOrWhiteSpace(loaded.RoutingMode))
                        loaded.RoutingMode = "auto_hybrid";
                    if (needsPersist && !PcProfileManager.PortableIsolatedMode)
                    {
                        try { AtomicJsonStore.WriteJson(_cfgPath, loaded, JsonOpts); } catch { }
                    }
                    return loaded;
                }
            }
        }
        catch { }

        var fresh = new AiHybridRouterConfig();
        if (!PcProfileManager.PortableIsolatedMode)
        {
            try { AtomicJsonStore.WriteJson(_cfgPath, fresh, JsonOpts); } catch { }
        }
        return fresh;
    }

    private void SaveConfig()
    {
        try
        {
            AtomicJsonStore.WriteJson(_cfgPath, _cfg, JsonOpts);
        }
        catch { }
    }

    public AiHybridRouterConfig GetRawConfigSnapshot()
    {
        lock (_lock)
        {
            return new AiHybridRouterConfig
            {
                RoutingMode = _cfg.RoutingMode,
                LemonadeEnabled = _cfg.LemonadeEnabled,
                LemonadeBaseUrl = _cfg.LemonadeBaseUrl,
                LemonadeModel = _cfg.LemonadeModel,
                LemonadeReuseKvCache = _cfg.LemonadeReuseKvCache,
                LemonadeParallelSlots = _cfg.LemonadeParallelSlots,
                CloudRoutingEnabled = _cfg.CloudRoutingEnabled,
                AutoFallbackToLocal = _cfg.AutoFallbackToLocal,
                AutoZeroVramWhileGaming = _cfg.AutoZeroVramWhileGaming,
                AutoFallbackToCloudTurboWhenLocalUnloaded = _cfg.AutoFallbackToCloudTurboWhenLocalUnloaded,
                CircuitBreakerCooldownSec = _cfg.CircuitBreakerCooldownSec,
                HuggingFaceToken = _cfg.HuggingFaceToken,
                AutoPsuGuardEnabled = _cfg.AutoPsuGuardEnabled,
                AutoPsuGuardThresholdGb = _cfg.AutoPsuGuardThresholdGb,
                AutoPsuGuardTargetProfile = _cfg.AutoPsuGuardTargetProfile,
                AutoPsuGuardMicroBatchThrottle = _cfg.AutoPsuGuardMicroBatchThrottle,
                TaskRoutes = new AiTaskRoutingConfig
                {
                    Chat = _cfg.TaskRoutes.Chat,
                    Diagnostics = _cfg.TaskRoutes.Diagnostics,
                    Vision = _cfg.TaskRoutes.Vision
                },
                CloudProviders = _cfg.CloudProviders.Select(p => new CloudAiProviderConfig
                {
                    Id = p.Id,
                    Name = p.Name,
                    Enabled = p.Enabled,
                    BaseUrl = p.BaseUrl,
                    ApiKey = p.ApiKey,
                    ChatModel = p.ChatModel,
                    VisionModel = p.VisionModel,
                    SupportsVision = p.SupportsVision,
                    Priority = p.Priority,
                    Notes = p.Notes
                }).ToList()
            };
        }
    }

    public static string BuildLemonadeLaunchArgs(AiHybridRouterConfig snap)
    {
        int parallel = Math.Clamp(snap.LemonadeParallelSlots, 1, 8);
        var parts = new List<string>
        {
            "lemonade-server",
            "serve",
            $"--parallel {parallel}"
        };
        if (!string.IsNullOrWhiteSpace(snap.LemonadeModel))
            parts.Add($"--model \"{snap.LemonadeModel.Trim()}\"");
        if (snap.LemonadeReuseKvCache)
            parts.Add("--cache-reuse");
        return string.Join(" ", parts);
    }

    public static void ApplyLemonadeChatPayloadOptions(IDictionary<string, object?> payload, bool reuseKvCache, int parallelSlots)
    {
        payload["cache_prompt"] = reuseKvCache;
        if (parallelSlots <= 1)
            payload["slot_id"] = 0;
    }

    public object GetMaskedConfigStatus()
    {
        var snap = GetRawConfigSnapshot();
        string lemonadeCliHint = BuildLemonadeLaunchArgs(snap);
        var activeCooldowns = _cooldowns
            .Where(kv => kv.Value.UntilUtc > DateTime.UtcNow)
            .ToDictionary(kv => kv.Key, kv => new
            {
                remainingSec = Math.Max(1, (int)(kv.Value.UntilUtc - DateTime.UtcNow).TotalSeconds),
                reason = kv.Value.Reason
            });

        return new
        {
            ok = true,
            lastActiveProvider = _lastActiveProvider,
            lastFailoverNote = _lastFailoverNote,
            lemonadeLaunchArgs = lemonadeCliHint,
            cooldowns = activeCooldowns,
            config = new
            {
                routingMode = snap.RoutingMode,
                lemonadeEnabled = snap.LemonadeEnabled,
                lemonadeBaseUrl = snap.LemonadeBaseUrl,
                lemonadeModel = snap.LemonadeModel,
                lemonadeReuseKvCache = snap.LemonadeReuseKvCache,
                lemonadeParallelSlots = snap.LemonadeParallelSlots,
                lemonadeLaunchArgs = lemonadeCliHint,
                cloudRoutingEnabled = snap.CloudRoutingEnabled,
                autoFallbackToLocal = snap.AutoFallbackToLocal,
                autoZeroVramWhileGaming = snap.AutoZeroVramWhileGaming,
                autoFallbackToCloudTurboWhenLocalUnloaded = snap.AutoFallbackToCloudTurboWhenLocalUnloaded,
                circuitBreakerCooldownSec = snap.CircuitBreakerCooldownSec,
                huggingFaceToken = (string.IsNullOrEmpty(snap.HuggingFaceToken) && string.IsNullOrEmpty(Wave5CloudPerksAndEcosystemService.TryGetHydratedVaultSecret("HUGGINGFACE_TOKEN"))) ? "" : "••••••••",
                hasHuggingFaceToken = !string.IsNullOrEmpty(snap.HuggingFaceToken) || !string.IsNullOrEmpty(Wave5CloudPerksAndEcosystemService.TryGetHydratedVaultSecret("HUGGINGFACE_TOKEN")),
                autoPsuGuardEnabled = snap.AutoPsuGuardEnabled,
                autoPsuGuardThresholdGb = snap.AutoPsuGuardThresholdGb,
                autoPsuGuardTargetProfile = snap.AutoPsuGuardTargetProfile,
                autoPsuGuardMicroBatchThrottle = snap.AutoPsuGuardMicroBatchThrottle,
                taskRoutes = snap.TaskRoutes,
                cloudProviders = snap.CloudProviders.OrderBy(p => p.Priority).Select(p =>
                {
                    string hydrated = Wave5CloudPerksAndEcosystemService.TryGetHydratedVaultSecret(MapProviderIdTo1PasswordKeyName(p.Id));
                    bool hasAnyKey = !string.IsNullOrEmpty(p.ApiKey) || !string.IsNullOrEmpty(hydrated);
                    return new
                    {
                        id = p.Id,
                        name = p.Name,
                        enabled = p.Enabled,
                        baseUrl = p.BaseUrl,
                        apiKey = hasAnyKey ? "••••••••" : "",
                        hasKey = hasAnyKey || p.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase),
                        zeroKeyReady = p.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase),
                        chatModel = p.ChatModel,
                        visionModel = p.VisionModel,
                        supportsVision = p.SupportsVision,
                        priority = p.Priority,
                        notes = p.Notes
                    };
                }).ToList()
            }
        };
    }

    public object UpdateConfig(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("routingMode", out var rm) && rm.ValueKind == JsonValueKind.String)
            {
                string m = (rm.GetString() ?? "auto_hybrid").Trim().ToLowerInvariant();
                if (m is "auto_hybrid" or "lemonade_first" or "cloud_first" or "local_llama_only" or "lemonade_only" or "cloud_only")
                    _cfg.RoutingMode = m;
            }
            if (body.TryGetProperty("lemonadeEnabled", out var le) && le.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.LemonadeEnabled = le.GetBoolean();
            if (body.TryGetProperty("lemonadeBaseUrl", out var lu) && lu.ValueKind == JsonValueKind.String)
            {
                string u = (lu.GetString() ?? "").Trim().TrimEnd('/');
                if (!string.IsNullOrWhiteSpace(u)) _cfg.LemonadeBaseUrl = u;
            }
            if (body.TryGetProperty("lemonadeModel", out var lm) && lm.ValueKind == JsonValueKind.String)
                _cfg.LemonadeModel = (lm.GetString() ?? "").Trim();
            if (body.TryGetProperty("lemonadeReuseKvCache", out var lk) && lk.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.LemonadeReuseKvCache = lk.GetBoolean();
            if (body.TryGetProperty("lemonadeParallelSlots", out var lp) && lp.ValueKind == JsonValueKind.Number)
                _cfg.LemonadeParallelSlots = Math.Clamp(lp.GetInt32(), 1, 16);
            if (body.TryGetProperty("cloudRoutingEnabled", out var ce) && ce.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.CloudRoutingEnabled = ce.GetBoolean();
            if (body.TryGetProperty("autoFallbackToLocal", out var af) && af.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoFallbackToLocal = af.GetBoolean();
            if (body.TryGetProperty("autoZeroVramWhileGaming", out var azv) && azv.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoZeroVramWhileGaming = azv.GetBoolean();
            if (body.TryGetProperty("autoFallbackToCloudTurboWhenLocalUnloaded", out var afct) && afct.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoFallbackToCloudTurboWhenLocalUnloaded = afct.GetBoolean();
            if (body.TryGetProperty("circuitBreakerCooldownSec", out var cb) && cb.ValueKind == JsonValueKind.Number)
                _cfg.CircuitBreakerCooldownSec = Math.Clamp(cb.GetInt32(), 30, 3600);
            if (body.TryGetProperty("huggingFaceToken", out var hft) && hft.ValueKind == JsonValueKind.String)
            {
                string t = (hft.GetString() ?? "").Trim();
                if (t != "••••••••") _cfg.HuggingFaceToken = t;
            }
            if (body.TryGetProperty("autoPsuGuardEnabled", out var apg) && apg.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoPsuGuardEnabled = apg.GetBoolean();
            if (body.TryGetProperty("autoPsuGuardThresholdGb", out var apt) && apt.ValueKind == JsonValueKind.Number)
                _cfg.AutoPsuGuardThresholdGb = Math.Clamp(apt.GetDouble(), 2.0, 48.0);
            if (body.TryGetProperty("autoPsuGuardTargetProfile", out var app) && app.ValueKind == JsonValueKind.String)
            {
                string pv = (app.GetString() ?? "Quiet").Trim();
                if (pv is "Quiet" or "Stock" or "None") _cfg.AutoPsuGuardTargetProfile = pv;
            }
            if (body.TryGetProperty("autoPsuGuardMicroBatchThrottle", out var apm) && apm.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoPsuGuardMicroBatchThrottle = apm.GetBoolean();
            if (body.TryGetProperty("taskRoutes", out var tr) && tr.ValueKind == JsonValueKind.Object)
            {
                if (tr.TryGetProperty("chat", out var trc) && trc.ValueKind == JsonValueKind.String)
                    _cfg.TaskRoutes.Chat = (trc.GetString() ?? "auto").Trim().ToLowerInvariant();
                if (tr.TryGetProperty("diagnostics", out var trd) && trd.ValueKind == JsonValueKind.String)
                    _cfg.TaskRoutes.Diagnostics = (trd.GetString() ?? "auto").Trim().ToLowerInvariant();
                if (tr.TryGetProperty("vision", out var trv) && trv.ValueKind == JsonValueKind.String)
                    _cfg.TaskRoutes.Vision = (trv.GetString() ?? "cloud_then_local").Trim().ToLowerInvariant();
            }
            if (body.TryGetProperty("cloudProviders", out var cps) && cps.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in cps.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string id = item.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "").Trim() : "";
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var existing = _cfg.CloudProviders.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                    if (existing == null)
                    {
                        existing = new CloudAiProviderConfig { Id = id, Name = id };
                        _cfg.CloudProviders.Add(existing);
                    }
                    if (item.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(nEl.GetString()))
                        existing.Name = nEl.GetString()!.Trim();
                    if (item.TryGetProperty("enabled", out var enEl) && enEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        existing.Enabled = enEl.GetBoolean();
                    if (item.TryGetProperty("baseUrl", out var buEl) && buEl.ValueKind == JsonValueKind.String)
                        existing.BaseUrl = (buEl.GetString() ?? "").Trim().TrimEnd('/');
                    if (item.TryGetProperty("apiKey", out var akEl) && akEl.ValueKind == JsonValueKind.String)
                    {
                        string k = (akEl.GetString() ?? "").Trim();
                        if (k != "••••••••") existing.ApiKey = k;
                    }
                    if (item.TryGetProperty("chatModel", out var cmEl) && cmEl.ValueKind == JsonValueKind.String)
                        existing.ChatModel = (cmEl.GetString() ?? "").Trim();
                    if (item.TryGetProperty("visionModel", out var vmEl) && vmEl.ValueKind == JsonValueKind.String)
                        existing.VisionModel = (vmEl.GetString() ?? "").Trim();
                    if (item.TryGetProperty("supportsVision", out var svEl) && svEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        existing.SupportsVision = svEl.GetBoolean();
                    if (item.TryGetProperty("priority", out var prEl) && prEl.ValueKind == JsonValueKind.Number)
                        existing.Priority = Math.Clamp(prEl.GetInt32(), 1, 99);
                }
            }
            SaveConfig();
        }
        _cooldowns.Clear();
        _runner.Log("Hybrid AI Router", $"Updated router config: mode={_cfg.RoutingMode}, lemonade={_cfg.LemonadeEnabled}, cloud={_cfg.CloudRoutingEnabled}, fallback={_cfg.AutoFallbackToLocal}.");
        return GetMaskedConfigStatus();
    }

    public object AddCustomCloudProvider(JsonElement body)
    {
        string name = body.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "").Trim() : "";
        string baseUrl = body.TryGetProperty("baseUrl", out var uEl) ? (uEl.GetString() ?? "").Trim().TrimEnd('/') : "";
        string chatModel = body.TryGetProperty("chatModel", out var cEl) ? (cEl.GetString() ?? "").Trim() : "";
        string visionModel = body.TryGetProperty("visionModel", out var vEl) ? (vEl.GetString() ?? "").Trim() : "";
        string apiKey = body.TryGetProperty("apiKey", out var kEl) ? (kEl.GetString() ?? "").Trim() : "";
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out _))
            return new { ok = false, message = "Provide a valid provider name and http(s):// Base URL." };

        string id = "custom_" + Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
        if (id.Length > 28) id = id[..28];
        id += "_" + Guid.NewGuid().ToString("N")[..4];

        lock (_lock)
        {
            _cfg.CloudProviders.Add(new CloudAiProviderConfig
            {
                Id = id,
                Name = name,
                Enabled = true,
                BaseUrl = baseUrl,
                ApiKey = apiKey,
                ChatModel = string.IsNullOrWhiteSpace(chatModel) ? "default" : chatModel,
                VisionModel = visionModel,
                SupportsVision = !string.IsNullOrWhiteSpace(visionModel),
                Priority = _cfg.CloudProviders.Count + 1,
                Notes = "User-added custom OpenAI-compatible provider"
            });
            SaveConfig();
        }
        return GetMaskedConfigStatus();
    }

    public object RemoveCloudProvider(string id)
    {
        string clean = (id ?? "").Trim();
        var builtIns = AiHybridRouterConfig.BuiltInProviderIds;
        if (builtIns.Contains(clean))
            return new { ok = false, message = "Built-in provider templates can be toggled OFF instead of deleted." };
        lock (_lock)
        {
            int removed = _cfg.CloudProviders.RemoveAll(p => p.Id.Equals(clean, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return new { ok = false, message = "Provider not found." };
            SaveConfig();
        }
        return GetMaskedConfigStatus();
    }

    public bool HasAnyNonLlamaRouteConfigured()
    {
        var snap = GetRawConfigSnapshot();
        if (snap.LemonadeEnabled && !string.IsNullOrWhiteSpace(snap.LemonadeBaseUrl))
        {
            if ((DateTime.UtcNow - _cachedLemonadeModelUtc).TotalSeconds < 60 && !string.IsNullOrEmpty(_cachedLemonadeModel))
                return true;
        }
        if (snap.AutoFallbackToCloudTurboWhenLocalUnloaded)
        {
            var turbo = snap.CloudProviders.FirstOrDefault(x => x.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase) && x.Enabled);
            if (turbo != null && ((_isGameActiveResolver?.Invoke() ?? false) || !ActiveProcessSnapshotService.IsProcessRunning("llama-server")))
                return true;
        }
        if (snap.CloudRoutingEnabled)
        {
            foreach (var p in snap.CloudProviders.Where(x => x.Enabled))
            {
                var (effUrl, effTok) = ResolveEffectiveProviderCredentials(p);
                bool local = effUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase) || effUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(effUrl) && (local || !string.IsNullOrWhiteSpace(effTok)))
                    return true;
            }
        }
        return false;
    }

    public object ResetCircuitBreakers(string? providerId = null)
    {
        if (!string.IsNullOrWhiteSpace(providerId))
        {
            string clean = providerId.Trim();
            bool rem = _cooldowns.TryRemove(clean, out _);
            return new { ok = true, providerId = clean, cleared = rem, message = rem ? $"Cleared cooldown for '{clean}'." : $"Provider '{clean}' had no active cooldown.", state = GetMaskedConfigStatus() };
        }
        _cooldowns.Clear();
        _lastFailoverNote = "";
        return new { ok = true, message = "Cleared all provider cooldowns — all enabled providers are eligible again.", state = GetMaskedConfigStatus() };
    }

    public object ResetHybridDefaults()
    {
        lock (_lock)
        {
            _cfg = new AiHybridRouterConfig();
            SaveConfig();
        }
        _cooldowns.Clear();
        _lastFailoverNote = "";
        return new { ok = true, message = "Reset Hybrid AI Router & AMD Lemonade configuration to factory defaults.", state = GetMaskedConfigStatus() };
    }

    public async Task<object> ProbeSingleProviderAsync(string providerId, CancellationToken ct = default)
    {
        string id = (providerId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(id)) return new { ok = false, message = "providerId is required." };
        if (id.Equals("lemonade", StringComparison.OrdinalIgnoreCase))
        {
            var snapLem = GetRawConfigSnapshot();
            var (lemOk, lemModels, lemDetail) = await ProbeLemonadeAsync(ct);
            return new { ok = true, id = "lemonade", status = lemOk ? "pass" : "warn", alive = lemOk, models = lemModels, launchArgs = BuildLemonadeLaunchArgs(snapLem), detail = lemDetail };
        }
        var snap = GetRawConfigSnapshot();
        var p = snap.CloudProviders.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (p == null) return new { ok = false, message = $"Provider '{id}' not found." };
        bool inCd = IsProviderInCooldown(p.Id, out string cdReason);
        var (probeUrl, probeKey) = ResolveEffectiveProviderCredentials(p);
        bool requiresKey = !probeUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                        && !probeUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase);
        if (requiresKey && string.IsNullOrWhiteSpace(probeKey))
            return new { ok = true, id = p.Id, name = p.Name, status = "warn", detail = "No API key entered yet (auto-skipped until key added)." };
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            bool isTurboEdge = p.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase);
            string probeEndpoint = isTurboEdge && Uri.TryCreate(probeUrl, UriKind.Absolute, out var turboUri)
                ? $"{turboUri.Scheme}://{turboUri.Authority}/api/health"
                : $"{probeUrl.TrimEnd('/')}/models";
            using var req = new HttpRequestMessage(HttpMethod.Get, probeEndpoint);
            if (!string.IsNullOrWhiteSpace(probeKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", probeKey);
            using var resp = await SharedHttp.SendAsync(req, cts.Token);
            bool ok = resp.IsSuccessStatusCode;
            return new
            {
                ok = true,
                id = p.Id,
                name = p.Name,
                status = ok ? (inCd ? "warn" : "pass") : "fail",
                detail = ok ? $"Connected (HTTP {(int)resp.StatusCode}{(isTurboEdge ? " • Cloudflare Workers AI Llama-3.3-70B Zero-Key Ready" : "")}){(inCd ? $" • In cooldown: {cdReason}" : "")}" : $"HTTP {(int)resp.StatusCode} — auto-fallback armed."
            };
        }
        catch (Exception ex)
        {
            return new { ok = true, id = p.Id, name = p.Name, status = "fail", detail = $"Unreachable: {ex.Message} — auto-fallback armed." };
        }
    }

    public bool IsProviderInCooldown(string providerId, out string reason)
    {
        if (_cooldowns.TryGetValue(providerId, out var cd))
        {
            if (cd.UntilUtc > DateTime.UtcNow)
            {
                reason = cd.Reason;
                return true;
            }
            _cooldowns.TryRemove(providerId, out _);
        }
        reason = "";
        return false;
    }

    public void RecordProviderFailure(string providerId, string reason, int? overrideCooldownSec = null)
    {
        int sec = overrideCooldownSec ?? Math.Clamp(_cfg.CircuitBreakerCooldownSec, 30, 3600);
        _cooldowns[providerId] = (DateTime.UtcNow.AddSeconds(sec), reason);
        _lastFailoverNote = $"{providerId} unavailable ({reason}) — auto-failed over for {sec}s.";
        _runner.Log("Hybrid AI Failover", _lastFailoverNote, "", true);
    }

    public void RecordProviderSuccess(string providerId, string? failoverNote = null)
    {
        _cooldowns.TryRemove(providerId, out _);
        _lastActiveProvider = providerId;
        if (failoverNote != null) _lastFailoverNote = failoverNote;
    }

    // =========================================================================
    // 1. AMD LEMONADE SERVER PROBE (:13305 & :8000), MANAGED DAEMON, RERANK & STT
    // =========================================================================
    private List<string> BuildCandidateLemonadeUrls(AiHybridRouterConfig snap)
    {
        string configured = (snap.LemonadeBaseUrl ?? "http://127.0.0.1:8000/api/v1").Trim().TrimEnd('/');
        var list = new List<string>();
        void AddUnique(string u)
        {
            if (!string.IsNullOrWhiteSpace(u) && Uri.TryCreate(u, UriKind.Absolute, out _)
                && !list.Contains(u, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(u);
            }
        }

        if (!string.IsNullOrWhiteSpace(_activeLemonadeBaseUrl))
            AddUnique(_activeLemonadeBaseUrl);

        AddUnique(configured);

        bool isDefault8000 = configured.Contains("127.0.0.1:8000", StringComparison.OrdinalIgnoreCase)
                          || configured.Contains("localhost:8000", StringComparison.OrdinalIgnoreCase);
        bool isDefault13305 = configured.Contains("127.0.0.1:13305", StringComparison.OrdinalIgnoreCase)
                           || configured.Contains("localhost:13305", StringComparison.OrdinalIgnoreCase);

        if (isDefault8000)
            AddUnique("http://127.0.0.1:13305/api/v1");
        else if (isDefault13305)
            AddUnique("http://127.0.0.1:8000/api/v1");
        else
        {
            AddUnique("http://127.0.0.1:13305/api/v1");
            AddUnique("http://127.0.0.1:8000/api/v1");
        }
        return list;
    }

    public string ResolveActiveLemonadeBaseUrl(AiHybridRouterConfig? snapOverride = null)
    {
        var snap = snapOverride ?? GetRawConfigSnapshot();
        if (!string.IsNullOrWhiteSpace(_activeLemonadeBaseUrl))
            return _activeLemonadeBaseUrl;
        return (snap.LemonadeBaseUrl ?? "http://127.0.0.1:13305/api/v1").Trim().TrimEnd('/');
    }

    public static string? LocateLemonadeServerExecutable()
    {
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string gt = PcProfileManager.Current.GameToolsDir;

        string?[] directCandidates =
        {
            Path.Combine(lad, @"lemonade_server\bin\lemonade-server.exe"),
            Path.Combine(lad, @"lemonade_server\bin\lemond.exe"),
            Path.Combine(lad, @"Programs\lemonade-server\lemonade-server.exe"),
            Path.Combine(lad, @"Programs\lemonade-server\lemond.exe"),
            Path.Combine(pf, @"Lemonade\lemonade-server.exe"),
            Path.Combine(pf, @"Lemonade\bin\lemonade-server.exe"),
            Path.Combine(pf, @"Lemonade\lemond.exe"),
            Path.Combine(gt, @"LocalAI\lemonade\lemonade-server.exe"),
            Path.Combine(gt, @"LocalAI\lemonade\lemond.exe"),
            Path.Combine(gt, @"LocalAI\lemonade\lemonade.exe"),
            PcProfileManager.FindOnLivePath("lemonade-server.exe"),
            PcProfileManager.FindOnLivePath("lemond.exe"),
            UniversalPlatformResolver.FindViaUninstallRegistry("Lemonade", "lemonade-server.exe"),
            UniversalPlatformResolver.FindViaUninstallRegistry("Lemonade", "lemond.exe")
        };

        foreach (var cand in directCandidates)
        {
            if (!string.IsNullOrWhiteSpace(cand) && File.Exists(cand))
                return cand;
        }

        // Check embeddable .lemonade-runtime\bin\lemonade-* folders
        try
        {
            var roots = new List<string>();
            if (!string.IsNullOrWhiteSpace(ProcessRunner.WorkspaceDir) && Directory.Exists(ProcessRunner.WorkspaceDir))
                roots.Add(ProcessRunner.WorkspaceDir);
            string localAi = Path.Combine(gt, "LocalAI");
            if (Directory.Exists(localAi)) roots.Add(localAi);
            foreach (var root in roots)
            {
                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    string rtBin = Path.Combine(sub, ".lemonade-runtime", "bin");
                    if (!Directory.Exists(rtBin)) continue;
                    foreach (var emb in Directory.EnumerateDirectories(rtBin, "lemonade*"))
                    {
                        foreach (var exe in new[] { "lemonade-server.exe", "lemond.exe", "lemonade.exe" })
                        {
                            string p = Path.Combine(emb, exe);
                            if (File.Exists(p)) return p;
                        }
                    }
                }
            }
        }
        catch { }
        return null;
    }

    public async Task<(bool alive, List<string> models, string detail)> ProbeLemonadeAsync(CancellationToken ct = default)
    {
        var snap = GetRawConfigSnapshot();
        var candidates = BuildCandidateLemonadeUrls(snap);
        if (candidates.Count == 0)
            return (false, new(), "Invalid Lemonade Base URL.");

        string lastError = "Unreachable";
        foreach (var baseUrl in candidates)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromMilliseconds(1100));
                using var resp = await SharedHttp.GetAsync($"{baseUrl}/models", cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    lastError = $"HTTP {(int)resp.StatusCode} at {baseUrl}";
                    continue;
                }

                string raw = await resp.Content.ReadAsStringAsync(cts.Token);
                var models = new List<string>();
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in arr.EnumerateArray())
                    {
                        if (m.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                        {
                            string id = idEl.GetString() ?? "";
                            if (!string.IsNullOrWhiteSpace(id)) models.Add(id);
                        }
                    }
                }

                _activeLemonadeBaseUrl = baseUrl;
                _cachedLemonadeModels = models.ToArray();
                if (models.Count > 0)
                {
                    _cachedLemonadeModel = models[0];
                    _cachedLemonadeModelUtc = DateTime.UtcNow;
                }
                int clampedSlots = Math.Clamp(snap.LemonadeParallelSlots, 1, 8);
                string cliHint = BuildLemonadeLaunchArgs(snap);
                return (true, models, models.Count > 0
                    ? $"AMD Lemonade Server online at {baseUrl} ({models.Count} model(s), KV-cache reuse {(snap.LemonadeReuseKvCache ? "ON" : "OFF")}, --parallel {clampedSlots})"
                    : $"AMD Lemonade Server reachable at {baseUrl} (no models reported yet • CLI hint: {cliHint})");
            }
            catch (Exception ex)
            {
                lastError = $"{baseUrl}: {ex.Message}";
            }
        }

        return (false, new(), $"Not running on :13305 or :8000 ({lastError}) — launch with `{BuildLemonadeLaunchArgs(snap)}` or auto-falls back to local llama.cpp.");
    }

    public async Task<object> StartManagedLemonadeServerAsync(CancellationToken ct = default)
    {
        var probe = await ProbeLemonadeAsync(ct);
        if (probe.alive)
        {
            return new
            {
                ok = true,
                alreadyRunning = true,
                baseUrl = ResolveActiveLemonadeBaseUrl(),
                models = probe.models,
                message = probe.detail
            };
        }

        string? exe = LocateLemonadeServerExecutable();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            return new
            {
                ok = false,
                installed = false,
                message = "AMD Lemonade Server executable (lemonade-server.exe / lemond.exe) not found — install it in 1 click from Companion Setup Hub."
            };
        }

        var snap = GetRawConfigSnapshot();
        string leaf = Path.GetFileName(exe);
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? ProcessRunner.GameToolsDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        if (!leaf.Equals("lemond.exe", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add("serve");
        }
        psi.ArgumentList.Add("--no-tray");

        Process? proc;
        lock (_lemonadeProcLock)
        {
            if (_managedLemonadeProc is { HasExited: false })
            {
                proc = _managedLemonadeProc;
            }
            else
            {
                try
                {
                    proc = Process.Start(psi);
                }
                catch (Exception ex)
                {
                    return new { ok = false, installed = true, exePath = exe, message = $"Could not start {leaf}: {ex.Message}" };
                }

                if (proc == null)
                    return new { ok = false, installed = true, exePath = exe, message = $"Failed to spawn {leaf}." };

                UniversalPlatformResolver.DisableProcessEcoQosAndBoost(proc, boostAboveNormal: !NativeAutomationWatchersService.IsAnyGameActiveStatic);
                proc.OutputDataReceived += (_, _) => { };
                proc.ErrorDataReceived += (_, _) => { };
                try { proc.BeginOutputReadLine(); proc.BeginErrorReadLine(); } catch { }
                _managedLemonadeProc = proc;
            }
        }

        // If "--no-tray" was unrecognized on an older/embeddable binary and exited immediately, retry plain `serve`!
        await Task.Delay(400, ct);
        if (proc != null && proc.HasExited)
        {
            var retryPsi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? ProcessRunner.GameToolsDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (!leaf.Equals("lemond.exe", StringComparison.OrdinalIgnoreCase))
                retryPsi.ArgumentList.Add("serve");

            lock (_lemonadeProcLock)
            {
                proc = Process.Start(retryPsi);
                if (proc != null)
                {
                    UniversalPlatformResolver.DisableProcessEcoQosAndBoost(proc, boostAboveNormal: !NativeAutomationWatchersService.IsAnyGameActiveStatic);
                    proc.OutputDataReceived += (_, _) => { };
                    proc.ErrorDataReceived += (_, _) => { };
                    try { proc.BeginOutputReadLine(); proc.BeginErrorReadLine(); } catch { }
                    _managedLemonadeProc = proc;
                }
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(14);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            var live = await ProbeLemonadeAsync(ct);
            if (live.alive)
            {
                _cooldowns.TryRemove("lemonade", out _);
                _runner.Log("AMD Lemonade", $"Started managed Lemonade Server ({exe}) -> {ResolveActiveLemonadeBaseUrl()}");
                return new
                {
                    ok = true,
                    started = true,
                    exePath = exe,
                    baseUrl = ResolveActiveLemonadeBaseUrl(snap),
                    models = live.models,
                    message = $"Started AMD Lemonade Server at {ResolveActiveLemonadeBaseUrl(snap)} ({live.models.Count} model(s) available)!"
                };
            }
            if (proc != null && proc.HasExited)
                break;
            await Task.Delay(450, ct);
        }

        return new
        {
            ok = false,
            installed = true,
            exePath = exe,
            message = $"Launched {leaf}, but neither :13305 nor :8000 responded within 14s."
        };
    }

    public async Task<object> UnloadLemonadeModelsAsync(CancellationToken ct = default)
    {
        var snap = GetRawConfigSnapshot();
        var unloaded = new List<string>();
        foreach (var baseUrl in BuildCandidateLemonadeUrls(snap))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3));
                using var content = new StringContent("{}", Encoding.UTF8, "application/json");
                using var resp = await SharedHttp.PostAsync($"{baseUrl}/unload", content, cts.Token);
                if (resp.IsSuccessStatusCode)
                    unloaded.Add(baseUrl);
            }
            catch { }
        }

        _cachedLemonadeModel = "";
        _cachedLemonadeModels = Array.Empty<string>();
        _cachedLemonadeModelUtc = DateTime.MinValue;
        if (unloaded.Count > 0)
            _runner.Log("AMD Lemonade", $"Evicted loaded Lemonade model(s) from VRAM ({string.Join(", ", unloaded)}).");

        return new
        {
            ok = true,
            unloadedCount = unloaded.Count,
            endpoints = unloaded,
            message = unloaded.Count > 0
                ? $"Unloaded AMD Lemonade models and freed GPU VRAM ({string.Join(", ", unloaded)})!"
                : "No active AMD Lemonade model was loaded on :13305 or :8000."
        };
    }

    public async Task<object> StopManagedLemonadeServerAsync()
    {
        await UnloadLemonadeModelsAsync();

        bool killedManaged = false;
        Process? managed;
        lock (_lemonadeProcLock)
        {
            managed = _managedLemonadeProc;
            _managedLemonadeProc = null;
        }

        if (managed != null)
        {
            try
            {
                if (!managed.HasExited)
                {
                    managed.Kill(entireProcessTree: true);
                    killedManaged = true;
                }
            }
            catch { }
            finally { try { managed.Dispose(); } catch { } }
        }

        string? exe = LocateLemonadeServerExecutable();
        if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe) && Path.GetFileName(exe).Equals("lemonade-server.exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await _runner.RunProcessAsync(exe, new[] { "stop" }, timeoutMs: 5000);
            }
            catch { }
        }

        if (!PcProfileManager.PortableIsolatedMode)
        {
            foreach (var stem in new[] { "lemonade-server", "lemond" })
            {
                foreach (var p in Process.GetProcessesByName(stem))
                {
                    try
                    {
                        p.Kill(entireProcessTree: true);
                        killedManaged = true;
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
        }

        _activeLemonadeBaseUrl = "";
        _cachedLemonadeModel = "";
        _cachedLemonadeModels = Array.Empty<string>();
        _cachedLemonadeModelUtc = DateTime.MinValue;
        _runner.Log("AMD Lemonade", "Stopped AMD Lemonade Server daemon.");

        return new
        {
            ok = true,
            stopped = killedManaged,
            message = killedManaged
                ? "Stopped AMD Lemonade Server and released 100% GPU VRAM."
                : "AMD Lemonade Server is already stopped."
        };
    }

    public async Task<object> RerankWithLemonadeAsync(string query, IReadOnlyList<string> documents, CancellationToken ct = default)
    {
        string cleanQuery = (query ?? "").Trim();
        var docs = documents ?? Array.Empty<string>();
        if (docs.Count == 0)
            return new { ok = true, provider = "none", usedFallback = false, results = Array.Empty<object>() };

        var snap = GetRawConfigSnapshot();
        var probe = await ProbeLemonadeAsync(ct);
        if (probe.alive)
        {
            string baseUrl = ResolveActiveLemonadeBaseUrl(snap);
            string rerankModel = probe.models.FirstOrDefault(m => m.Contains("rerank", StringComparison.OrdinalIgnoreCase) || m.Contains("bge-reranker", StringComparison.OrdinalIgnoreCase))
                              ?? (!string.IsNullOrWhiteSpace(snap.LemonadeModel) ? snap.LemonadeModel : (probe.models.FirstOrDefault() ?? "rerank"));
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(12));
                var payload = new
                {
                    model = rerankModel,
                    query = cleanQuery,
                    documents = docs,
                    top_n = docs.Count
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/reranking")
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
                };
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                    JsonElement arr = default;
                    bool hasArr = (doc.RootElement.TryGetProperty("results", out arr) && arr.ValueKind == JsonValueKind.Array)
                               || (doc.RootElement.TryGetProperty("data", out arr) && arr.ValueKind == JsonValueKind.Array);
                    if (hasArr)
                    {
                        var ranked = new List<object>();
                        foreach (var item in arr.EnumerateArray())
                        {
                            int idx = item.TryGetProperty("index", out var idxEl) && idxEl.TryGetInt32(out int iv) ? iv : -1;
                            if (idx < 0 || idx >= docs.Count) continue;
                            double score = item.TryGetProperty("relevance_score", out var rsEl) && rsEl.TryGetDouble(out double rv) ? rv
                                         : (item.TryGetProperty("score", out var scEl) && scEl.TryGetDouble(out double sv) ? sv : 0.0);
                            ranked.Add(new
                            {
                                index = idx,
                                relevanceScore = Math.Round(score, 4),
                                document = docs[idx]
                            });
                        }
                        if (ranked.Count > 0)
                        {
                            return new
                            {
                                ok = true,
                                provider = "lemonade",
                                baseUrl,
                                model = rerankModel,
                                usedFallback = false,
                                results = ranked
                            };
                        }
                    }
                }
            }
            catch { }
        }

        // Graceful deterministic BM25-style lexical overlap fallback when Lemonade /api/v1/reranking is offline
        var queryTokens = Regex.Split(cleanQuery.ToLowerInvariant(), @"[^\p{L}\p{N}]+")
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var fallbackRanked = docs
            .Select((d, idx) =>
            {
                string lowDoc = (d ?? "").ToLowerInvariant();
                double hits = 0;
                foreach (var qt in queryTokens)
                {
                    if (lowDoc.Contains(qt, StringComparison.OrdinalIgnoreCase))
                        hits += qt.Length >= 5 ? 1.5 : 1.0;
                }
                if (!string.IsNullOrEmpty(cleanQuery) && lowDoc.Contains(cleanQuery.ToLowerInvariant(), StringComparison.Ordinal))
                    hits += 3.0;
                double norm = queryTokens.Length > 0 ? Math.Min(1.0, hits / (queryTokens.Length * 1.4)) : 0.0;
                return new { index = idx, relevanceScore = Math.Round(norm, 4), document = d ?? "" };
            })
            .OrderByDescending(x => x.relevanceScore)
            .ThenBy(x => x.index)
            .Cast<object>()
            .ToList();

        return new
        {
            ok = true,
            provider = "offline_lexical_fallback",
            usedFallback = true,
            results = fallbackRanked
        };
    }

    public async Task<(bool Ok, string Transcript, string Provider, bool UsedFallback, string Detail)> TranscribeAudioWithLemonadeAsync(
        string wavPath,
        string? language = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(wavPath) || !File.Exists(wavPath))
            return (false, "", "none", false, "Audio WAV file not found.");

        string cleanLang = (language ?? "").Trim().ToLowerInvariant();
        if (cleanLang == "auto") cleanLang = "";

        var snap = GetRawConfigSnapshot();
        var probe = await ProbeLemonadeAsync(ct);
        if (probe.alive)
        {
            string baseUrl = ResolveActiveLemonadeBaseUrl(snap);
            string sttModel = probe.models.FirstOrDefault(m => m.Contains("whisper", StringComparison.OrdinalIgnoreCase))
                           ?? "Whisper-Large-v3-Turbo";
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(25));
                using var form = new MultipartFormDataContent();
                byte[] wavBytes = await File.ReadAllBytesAsync(wavPath, cts.Token);
                var fileContent = new ByteArrayContent(wavBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(fileContent, "file", Path.GetFileName(wavPath));
                form.Add(new StringContent(sttModel), "model");
                form.Add(new StringContent("json"), "response_format");
                if (!string.IsNullOrWhiteSpace(cleanLang))
                    form.Add(new StringContent(cleanLang), "language");

                using var resp = await SharedHttp.PostAsync($"{baseUrl}/audio/transcriptions", form, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    string raw = await resp.Content.ReadAsStringAsync(cts.Token);
                    using var doc = JsonDocument.Parse(raw);
                    string txt = doc.RootElement.TryGetProperty("text", out var tEl) ? (tEl.GetString() ?? "").Trim() : "";
                    txt = MobileRemoteAndVoiceAlertsService.ScrubWhisperTranscript(txt);
                    if (!string.IsNullOrWhiteSpace(txt))
                        return (true, txt, $"lemonade ({sttModel})", false, "");
                }
            }
            catch { }
        }

        // Graceful fallback to local warm whisper-server.exe (:18179) / whisper-cli.exe
        var fallback = await MobileRemoteAndVoiceAlertsService.TryTranscribeWithLocalWhisperStaticAsync(wavPath, language, "json", ct);
        if (fallback.Ok && !string.IsNullOrWhiteSpace(fallback.Output))
            return (true, fallback.Output, fallback.Engine, true, "Lemonade STT unavailable — fell back cleanly to local Whisper.");

        return (false, "", "unavailable", true, "Neither AMD Lemonade /api/v1/audio/transcriptions nor local Whisper recognized speech.");
    }

    public async Task<object> ProbeAllBackendsAsync(CancellationToken ct = default)
    {
        var snap = GetRawConfigSnapshot();
        var (lemOk, lemModels, lemDetail) = await ProbeLemonadeAsync(ct);

        var cloudResults = new List<object>();
        foreach (var p in snap.CloudProviders.OrderBy(x => x.Priority))
        {
            bool inCd = IsProviderInCooldown(p.Id, out string cdReason);
            if (!p.Enabled)
            {
                cloudResults.Add(new { id = p.Id, name = p.Name, enabled = false, status = "disabled", detail = "Disabled by user toggle.", model = p.ChatModel, visionModel = p.VisionModel });
                continue;
            }
            var (probeUrl, probeKey) = ResolveEffectiveProviderCredentials(p);
            bool requiresKey = !probeUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                            && !probeUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase);
            if (requiresKey && string.IsNullOrWhiteSpace(probeKey))
            {
                cloudResults.Add(new { id = p.Id, name = p.Name, enabled = true, status = "warn", detail = "Enabled, but no API key entered yet (auto-skipped until key added).", model = p.ChatModel, visionModel = p.VisionModel });
                continue;
            }
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(4));
                bool isTurboEdge = p.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase);
                string probeEndpoint = isTurboEdge && Uri.TryCreate(probeUrl, UriKind.Absolute, out var turboUri)
                    ? $"{turboUri.Scheme}://{turboUri.Authority}/api/health"
                    : $"{probeUrl.TrimEnd('/')}/models";
                using var req = new HttpRequestMessage(HttpMethod.Get, probeEndpoint);
                if (!string.IsNullOrWhiteSpace(probeKey))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", probeKey);
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                bool ok = resp.IsSuccessStatusCode;
                cloudResults.Add(new
                {
                    id = p.Id,
                    name = p.Name,
                    enabled = true,
                    status = ok ? (inCd ? "warn" : "pass") : "fail",
                    detail = ok ? $"Connected (HTTP {(int)resp.StatusCode}{(isTurboEdge ? " • Zero-Key Edge Ready" : "")}){(inCd ? $" • In cooldown: {cdReason}" : "")}" : $"HTTP {(int)resp.StatusCode} — auto-fallback armed.",
                    model = p.ChatModel,
                    visionModel = p.VisionModel
                });
            }
            catch (Exception ex)
            {
                cloudResults.Add(new { id = p.Id, name = p.Name, enabled = true, status = "fail", detail = $"Unreachable: {ex.Message} — auto-fallback armed.", model = p.ChatModel, visionModel = p.VisionModel });
            }
        }

        return new
        {
            ok = true,
            routingMode = snap.RoutingMode,
            autoFallbackToLocal = snap.AutoFallbackToLocal,
            lemonade = new { enabled = snap.LemonadeEnabled, alive = lemOk, baseUrl = lemOk ? ResolveActiveLemonadeBaseUrl(snap) : snap.LemonadeBaseUrl, models = lemModels, launchArgs = BuildLemonadeLaunchArgs(snap), detail = lemDetail },
            cloudRoutingEnabled = snap.CloudRoutingEnabled,
            cloudProviders = cloudResults
        };
    }

    /// <summary>
    /// Computes the ordered failover route list for a given task ("chat" | "diagnostics" | "vision").
    /// Always guarantees safe local failover when AutoFallbackToLocal is enabled.
    /// </summary>
    public async Task<List<AiResolvedRouteTarget>> ResolveOrderedTargetsAsync(string taskKind, int localLlamaPort, bool hasLocalLlamaReady, CancellationToken ct = default)
    {
        var snap = GetRawConfigSnapshot();
        var targets = new List<AiResolvedRouteTarget>();
        bool wantVision = taskKind.Equals("vision", StringComparison.OrdinalIgnoreCase);

        // Build individual candidate buckets
        AiResolvedRouteTarget? lemonadeTarget = null;
        if (snap.LemonadeEnabled && !IsProviderInCooldown("lemonade", out _))
        {
            string chosenModel = snap.LemonadeModel;
            bool lemAlive = false;
            if ((DateTime.UtcNow - _cachedLemonadeModelUtc).TotalSeconds < 30 && !string.IsNullOrEmpty(_cachedLemonadeModel))
            {
                lemAlive = true;
                if (string.IsNullOrWhiteSpace(chosenModel)) chosenModel = _cachedLemonadeModel;
            }
            else
            {
                var probe = await ProbeLemonadeAsync(ct);
                lemAlive = probe.alive;
                if (string.IsNullOrWhiteSpace(chosenModel) && probe.models.Count > 0)
                    chosenModel = probe.models[0];
            }

            if (lemAlive)
            {
                string activeLemUrl = ResolveActiveLemonadeBaseUrl(snap);
                lemonadeTarget = new AiResolvedRouteTarget(
                    Kind: "lemonade",
                    ProviderId: "lemonade",
                    DisplayName: $"AMD Lemonade ({(string.IsNullOrEmpty(chosenModel) ? "auto" : chosenModel)})",
                    ChatEndpointUrl: $"{activeLemUrl.TrimEnd('/')}/chat/completions",
                    BearerToken: null,
                    ModelName: string.IsNullOrWhiteSpace(chosenModel) ? "default" : chosenModel,
                    SupportsVision: true,
                    IsLocal: true)
                {
                    ReuseKvCache = snap.LemonadeReuseKvCache,
                    ParallelSlots = Math.Clamp(snap.LemonadeParallelSlots, 1, 8)
                };
            }
        }

        bool isGameActive = _isGameActiveResolver?.Invoke() ?? false;
        bool localLlamaAlive = ActiveProcessSnapshotService.IsProcessRunning("llama-server");
        bool localLlamaUnloadedForGaming = snap.AutoFallbackToCloudTurboWhenLocalUnloaded
            && (!hasLocalLlamaReady || !localLlamaAlive || (isGameActive && snap.AutoZeroVramWhileGaming));
        bool allowZeroKeyTurboVision = wantVision && snap.AutoFallbackToCloudTurboWhenLocalUnloaded && lemonadeTarget == null;

        var cloudTargets = new List<AiResolvedRouteTarget>();
        if (snap.CloudRoutingEnabled || (!wantVision && localLlamaUnloadedForGaming) || allowZeroKeyTurboVision)
        {
            foreach (var p in snap.CloudProviders.Where(x => x.Enabled).OrderBy(x => x.Priority))
            {
                if (!snap.CloudRoutingEnabled && !p.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (IsProviderInCooldown(p.Id, out _)) continue;
                if (wantVision && !p.SupportsVision) continue;
                var (effUrl, effKey) = ResolveEffectiveProviderCredentials(p);
                bool isZeroKeyTurbo = p.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase);
                bool requiresKey = !isZeroKeyTurbo
                                && !effUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                                && !effUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase);
                if (requiresKey && string.IsNullOrWhiteSpace(effKey)) continue;
                if (string.IsNullOrWhiteSpace(effUrl)) continue;
                string model = wantVision && !string.IsNullOrWhiteSpace(p.VisionModel) ? p.VisionModel : p.ChatModel;
                if (string.IsNullOrWhiteSpace(model)) continue;

                cloudTargets.Add(new AiResolvedRouteTarget(
                    Kind: "cloud",
                    ProviderId: p.Id,
                    DisplayName: $"{p.Name} ({model})",
                    ChatEndpointUrl: $"{effUrl.TrimEnd('/')}/chat/completions",
                    BearerToken: string.IsNullOrWhiteSpace(effKey) ? null : effKey,
                    ModelName: model,
                    SupportsVision: p.SupportsVision,
                    IsLocal: !requiresKey && !isZeroKeyTurbo));
            }
        }

        AiResolvedRouteTarget? llamaTarget = hasLocalLlamaReady
            ? new AiResolvedRouteTarget(
                Kind: "local_llama",
                ProviderId: "local_llama",
                DisplayName: "Local llama.cpp Server",
                ChatEndpointUrl: $"http://127.0.0.1:{localLlamaPort}/v1/chat/completions",
                BearerToken: null,
                ModelName: null,
                SupportsVision: false,
                IsLocal: true)
            : null;

        // Task-specific override
        string taskPref = taskKind.ToLowerInvariant() switch
        {
            "vision" => snap.TaskRoutes.Vision,
            "diagnostics" => snap.TaskRoutes.Diagnostics,
            _ => snap.TaskRoutes.Chat
        };

        void AddIfNotNull(AiResolvedRouteTarget? t) { if (t != null && !targets.Any(x => x.ProviderId == t.ProviderId)) targets.Add(t); }
        void AddCloud() { foreach (var c in cloudTargets) AddIfNotNull(c); }

        if (wantVision)
        {
            if (taskPref == "offline_heuristic") return targets;
            if (taskPref == "local_then_cloud")
            {
                AddIfNotNull(lemonadeTarget);
                AddCloud();
            }
            else
            {
                AddCloud();
                AddIfNotNull(lemonadeTarget);
            }
            return targets;
        }

        if (taskPref == "cloud" || snap.RoutingMode == "cloud_first" || snap.RoutingMode == "cloud_only")
        {
            AddCloud();
            if (snap.AutoFallbackToLocal && snap.RoutingMode != "cloud_only")
            {
                AddIfNotNull(lemonadeTarget);
                AddIfNotNull(llamaTarget);
            }
        }
        else if (taskPref == "lemonade" || snap.RoutingMode == "lemonade_first" || snap.RoutingMode == "lemonade_only")
        {
            AddIfNotNull(lemonadeTarget);
            if (snap.AutoFallbackToLocal && snap.RoutingMode != "lemonade_only")
            {
                AddIfNotNull(llamaTarget);
                AddCloud();
            }
        }
        else if (taskPref == "local_llama" || snap.RoutingMode == "local_llama_only")
        {
            AddIfNotNull(llamaTarget);
            if (snap.AutoFallbackToLocal && snap.RoutingMode != "local_llama_only")
            {
                AddIfNotNull(lemonadeTarget);
                AddCloud();
            }
        }
        else // auto_hybrid: while gaming (or when Local AI llama-server.exe is unloaded for gaming), prioritize 0-VRAM Cloud Turbo first -> then local fallback!
        {
            bool gamingZeroVram = isGameActive
                && ((snap.AutoZeroVramWhileGaming && snap.CloudRoutingEnabled)
                    || (snap.AutoFallbackToCloudTurboWhenLocalUnloaded && (!localLlamaAlive || snap.AutoZeroVramWhileGaming)));
            if (gamingZeroVram && cloudTargets.Count > 0)
            {
                AddCloud();
                if (snap.AutoFallbackToLocal)
                {
                    AddIfNotNull(lemonadeTarget);
                    AddIfNotNull(llamaTarget);
                }
            }
            else
            {
                AddIfNotNull(lemonadeTarget);
                AddIfNotNull(llamaTarget);
                AddCloud();
            }
        }

        return targets;
    }

    private static readonly (string ModelId, string Label, string OwnedBy, bool SupportsVision)[] ZeroKeyTurboCatalog =
    {
        ("ucc-turbo-auto", "UCC Cloud Turbo — Auto Best 70B Cascade (Zero-Key)", "ucc-edge-cascade", true),
        ("groq/llama-3.3-70b-versatile", "UCC Cloud Turbo — Groq Llama 3.3 70B (Zero-Key)", "groq", false),
        ("groq/meta-llama/llama-4-scout-17b-16e-instruct", "UCC Cloud Turbo — Groq Llama 4 Scout 17B (Zero-Key)", "groq", true),
        ("groq/qwen-qwq-32b", "UCC Cloud Turbo — Groq Qwen QwQ 32B Reasoning (Zero-Key)", "groq", false),
        ("mistral/mistral-large-latest", "UCC Cloud Turbo — Mistral Large (Zero-Key)", "mistral", false),
        ("mistral/codestral-latest", "UCC Cloud Turbo — Mistral Codestral (Zero-Key)", "mistral", false),
        ("sambanova/DeepSeek-V3-0324", "UCC Cloud Turbo — SambaNova DeepSeek-V3 (Zero-Key)", "sambanova", false),
        ("sambanova/DeepSeek-R1", "UCC Cloud Turbo — SambaNova DeepSeek-R1 (Zero-Key)", "sambanova", false),
        ("cloudflare/@cf/meta/llama-3.3-70b-instruct-fp8-fast", "UCC Cloud Turbo — Workers AI Llama 3.3 70B (Zero-Key)", "cloudflare-workers-ai", false),
        ("cloudflare/@cf/qwen/qwen2.5-coder-32b-instruct", "UCC Cloud Turbo — Workers AI Qwen2.5 Coder 32B (Zero-Key)", "cloudflare-workers-ai", false)
    };

    private static List<(string Id, string Label, string OwnedBy)> GetCuratedDefaultModelsForProvider(
        string providerId,
        string? configuredChatModel = null,
        string? configuredVisionModel = null)
    {
        string pid = (providerId ?? "").Trim().ToLowerInvariant();
        var list = new List<(string Id, string Label, string OwnedBy)>();

        void Add(string id, string label, string owned)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            if (!list.Any(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                list.Add((id, label, owned));
        }

        if (!string.IsNullOrWhiteSpace(configuredChatModel) && !configuredChatModel.Equals("default", StringComparison.OrdinalIgnoreCase))
            Add(configuredChatModel.Trim(), $"{configuredChatModel.Trim()} (Configured Default)", pid);

        switch (pid)
        {
            case "ucc_cloud_turbo":
                list.Clear();
                foreach (var z in ZeroKeyTurboCatalog)
                    Add(z.ModelId, z.Label, z.OwnedBy);
                Add("ucc-turbo-vision", "UCC Cloud Turbo — Multimodal Vision Cascade (Zero-Key)", "ucc-edge-vision-cascade");
                break;
            case "openai":
                Add("gpt-4.1", "GPT-4.1 (Flagship Coding & Instruction)", "openai");
                Add("gpt-4.1-mini", "GPT-4.1 Mini (Fast & Balanced)", "openai");
                Add("gpt-4.1-nano", "GPT-4.1 Nano (Ultra-Low Latency)", "openai");
                Add("o4-mini", "o4-mini (Fast Frontier Reasoning)", "openai");
                Add("o3", "o3 (Deep Reasoning)", "openai");
                Add("gpt-4o", "GPT-4o (Multimodal Omni)", "openai");
                Add("gpt-4o-mini", "GPT-4o Mini", "openai");
                break;
            case "anthropic":
                Add("claude-sonnet-4-20250514", "Claude Sonnet 4 (2025-05-14)", "anthropic");
                Add("claude-opus-4-20250514", "Claude Opus 4 (2025-05-14)", "anthropic");
                Add("claude-3-7-sonnet-latest", "Claude 3.7 Sonnet (Extended Thinking)", "anthropic");
                Add("claude-3-5-haiku-latest", "Claude 3.5 Haiku (Fast)", "anthropic");
                break;
            case "deepseek":
                Add("deepseek-chat", "DeepSeek-V3 (deepseek-chat)", "deepseek");
                Add("deepseek-reasoner", "DeepSeek-R1 (deepseek-reasoner)", "deepseek");
                break;
            case "gemini":
                Add("gemini-2.5-flash", "Gemini 2.5 Flash (Fast Reasoning & Vision)", "google");
                Add("gemini-2.5-pro", "Gemini 2.5 Pro (1M Context Frontier)", "google");
                Add("gemini-2.0-flash", "Gemini 2.0 Flash", "google");
                break;
            case "groq":
                Add("llama-3.3-70b-versatile", "Llama 3.3 70B Versatile (800+ tok/s)", "groq");
                Add("meta-llama/llama-4-scout-17b-16e-instruct", "Llama 4 Scout 17B 16E (Multimodal)", "groq");
                Add("meta-llama/llama-4-maverick-17b-128e-instruct", "Llama 4 Maverick 17B 128E", "groq");
                Add("qwen-qwq-32b", "Qwen QwQ 32B Reasoning", "groq");
                Add("llama-3.1-8b-instant", "Llama 3.1 8B Instant", "groq");
                break;
            case "cerebras":
                Add("llama-3.3-70b", "Llama 3.3 70B (2,200+ tok/s Wafer-Scale)", "cerebras");
                Add("qwen-3-32b", "Qwen 3 32B (Wafer-Scale)", "cerebras");
                Add("llama3.1-8b", "Llama 3.1 8B (Ultra-Fast)", "cerebras");
                break;
            case "sambanova":
                Add("Meta-Llama-3.3-70B-Instruct", "Meta Llama 3.3 70B Instruct", "sambanova");
                Add("DeepSeek-V3-0324", "DeepSeek-V3-0324", "sambanova");
                Add("DeepSeek-R1", "DeepSeek-R1", "sambanova");
                Add("Llama-4-Maverick-17B-128E-Instruct", "Llama 4 Maverick 17B 128E", "sambanova");
                Add("Llama-3.2-11B-Vision-Instruct", "Llama 3.2 11B Vision", "sambanova");
                break;
            case "mistral":
                Add("mistral-large-latest", "Mistral Large (Flagship)", "mistral");
                Add("mistral-medium-latest", "Mistral Medium 3", "mistral");
                Add("mistral-small-latest", "Mistral Small 3.1 (Multilingual & Vision)", "mistral");
                Add("codestral-latest", "Codestral (Coding Specialist)", "mistral");
                Add("pixtral-12b-2409", "Pixtral 12B Vision", "mistral");
                break;
            case "openrouter":
                Add("google/gemini-2.5-flash", "Google Gemini 2.5 Flash", "openrouter");
                Add("anthropic/claude-sonnet-4", "Anthropic Claude Sonnet 4", "openrouter");
                Add("openai/gpt-4.1", "OpenAI GPT-4.1", "openrouter");
                Add("deepseek/deepseek-chat-v3-0324:free", "DeepSeek V3 0324 (Free Tier)", "openrouter");
                Add("deepseek/deepseek-r1:free", "DeepSeek R1 (Free Tier)", "openrouter");
                Add("meta-llama/llama-3.3-70b-instruct:free", "Llama 3.3 70B Instruct (Free Tier)", "openrouter");
                Add("qwen/qwen3-235b-a22b", "Qwen3 235B A22B MoE", "openrouter");
                break;
            case "fireworks":
                Add("accounts/fireworks/models/llama-v3p3-70b-instruct", "Llama 3.3 70B Instruct", "fireworks");
                Add("accounts/fireworks/models/deepseek-v3", "DeepSeek V3", "fireworks");
                Add("accounts/fireworks/models/deepseek-r1", "DeepSeek R1", "fireworks");
                Add("accounts/fireworks/models/llama-v3p2-11b-vision-instruct", "Llama 3.2 11B Vision", "fireworks");
                break;
            case "cohere":
                Add("command-a-03-2025", "Command A (03-2025 Multilingual)", "cohere");
                Add("command-r-plus-08-2024", "Command R+ (08-2024)", "cohere");
                Add("command-r7b-12-2024", "Command R7B (Fast)", "cohere");
                break;
            case "nebius":
                Add("Qwen/Qwen2.5-72B-Instruct", "Qwen 2.5 72B Instruct", "nebius");
                Add("deepseek-ai/DeepSeek-V3", "DeepSeek V3", "nebius");
                Add("deepseek-ai/DeepSeek-R1", "DeepSeek R1", "nebius");
                Add("Qwen/Qwen2-VL-72B-Instruct", "Qwen2-VL 72B Vision", "nebius");
                break;
            case "xai":
                Add("grok-3", "Grok 3", "xai");
                Add("grok-3-mini", "Grok 3 Mini (Fast Reasoning)", "xai");
                Add("grok-2-vision-1212", "Grok 2 Vision", "xai");
                break;
            case "lemonade":
                Add("auto", "AMD Lemonade — Auto Active Loaded Model", "lemonade");
                Add("Qwen3-8B-GGUF", "Qwen3-8B-GGUF (Lemonade)", "lemonade");
                Add("Qwen3-30B-A3B-GGUF", "Qwen3-30B-A3B-GGUF MoE (Lemonade)", "lemonade");
                Add("Gemma-3-12B-IT-GGUF", "Gemma-3-12B-IT-GGUF (Lemonade)", "lemonade");
                break;
            default: // ollama_local, custom_openai, external, custom_*
                Add("qwen3:8b", "Qwen3 8B (Ollama / Local)", "local");
                Add("qwen3:14b", "Qwen3 14B (Ollama / Local)", "local");
                Add("qwen3:30b-a3b", "Qwen3 30B-A3B MoE (Ollama / Local)", "local");
                Add("gemma3:12b", "Gemma 3 12B Multimodal (Ollama / Local)", "local");
                Add("llama3.3:70b", "Llama 3.3 70B (Ollama / Local)", "local");
                Add("deepseek-r1:14b", "DeepSeek-R1 14B (Ollama / Local)", "local");
                Add("llava", "LLaVA Vision (Ollama / Local)", "local");
                break;
        }

        if (!string.IsNullOrWhiteSpace(configuredVisionModel))
            Add(configuredVisionModel.Trim(), $"{configuredVisionModel.Trim()} (Vision)", pid);

        return list;
    }

    /// <summary>
    /// Resolves a direct user-pinned non-local model selector ("cloud:&lt;providerId&gt;:&lt;modelId&gt;", "cloud:&lt;providerId&gt;",
    /// "lemonade:&lt;modelId&gt;", or "lemonade") even when global CloudRoutingEnabled is false.
    /// </summary>
    public async Task<AiResolvedRouteTarget?> ResolvePinnedNonLocalTargetAsync(string selector, CancellationToken ct = default)
    {
        string sel = (selector ?? "").Trim();
        if (string.IsNullOrWhiteSpace(sel)) return null;

        var snap = GetRawConfigSnapshot();

        if (sel.StartsWith("cloud:", StringComparison.OrdinalIgnoreCase))
        {
            string rest = sel["cloud:".Length..].Trim();
            if (string.IsNullOrWhiteSpace(rest)) return null;

            int colonIdx = rest.IndexOf(':');
            string providerId = (colonIdx >= 0 ? rest[..colonIdx] : rest).Trim();
            string overrideModel = colonIdx >= 0 ? rest[(colonIdx + 1)..].Trim() : "";
            if (string.IsNullOrWhiteSpace(providerId)) return null;

            var p = snap.CloudProviders.FirstOrDefault(x => x.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase))
                 ?? AiHybridRouterConfig.CreateDefaultProviders().FirstOrDefault(x => x.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase));
            if (p == null) return null;

            var (effUrl, effKey) = ResolveEffectiveProviderCredentials(p);
            if (string.IsNullOrWhiteSpace(effUrl)) return null;

            bool isZeroKeyTurbo = p.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase);
            bool isLocalEndpoint = effUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                                || effUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase);
            if (!isZeroKeyTurbo && !isLocalEndpoint && string.IsNullOrWhiteSpace(effKey))
                return null;

            string model = !string.IsNullOrWhiteSpace(overrideModel)
                ? overrideModel
                : (!string.IsNullOrWhiteSpace(p.ChatModel) ? p.ChatModel : "default");

            string shortName = p.Name.Contains(" (", StringComparison.Ordinal) ? p.Name.Split(" (")[0].Trim() : p.Name;
            string displayLabel = isZeroKeyTurbo
                ? (ZeroKeyTurboCatalog.FirstOrDefault(z => z.ModelId.Equals(model, StringComparison.OrdinalIgnoreCase)).Label ?? $"UCC Cloud Turbo ({model})")
                : $"{shortName} ({model})";

            return new AiResolvedRouteTarget(
                Kind: "cloud",
                ProviderId: p.Id,
                DisplayName: displayLabel,
                ChatEndpointUrl: $"{effUrl.TrimEnd('/')}/chat/completions",
                BearerToken: string.IsNullOrWhiteSpace(effKey) ? null : effKey,
                ModelName: model,
                SupportsVision: p.SupportsVision || model.Contains("vision", StringComparison.OrdinalIgnoreCase) || model.Contains("scout", StringComparison.OrdinalIgnoreCase) || model.Contains("pixtral", StringComparison.OrdinalIgnoreCase),
                IsLocal: isLocalEndpoint && !isZeroKeyTurbo);
        }

        if (sel.Equals("lemonade", StringComparison.OrdinalIgnoreCase) || sel.StartsWith("lemonade:", StringComparison.OrdinalIgnoreCase))
        {
            string overrideModel = sel.StartsWith("lemonade:", StringComparison.OrdinalIgnoreCase)
                ? sel["lemonade:".Length..].Trim()
                : "";
            if (overrideModel.Equals("auto", StringComparison.OrdinalIgnoreCase))
                overrideModel = "";

            bool lemAlive = false;
            string chosenModel = overrideModel;
            if ((DateTime.UtcNow - _cachedLemonadeModelUtc).TotalSeconds < 30 && !string.IsNullOrEmpty(_cachedLemonadeModel))
            {
                lemAlive = true;
                if (string.IsNullOrWhiteSpace(chosenModel)) chosenModel = !string.IsNullOrWhiteSpace(snap.LemonadeModel) ? snap.LemonadeModel : _cachedLemonadeModel;
            }
            else
            {
                var probe = await ProbeLemonadeAsync(ct);
                lemAlive = probe.alive;
                if (string.IsNullOrWhiteSpace(chosenModel))
                {
                    chosenModel = !string.IsNullOrWhiteSpace(snap.LemonadeModel)
                        ? snap.LemonadeModel
                        : (probe.models.Count > 0 ? probe.models[0] : "default");
                }
            }

            if (!lemAlive) return null;

            string activeLemUrl = ResolveActiveLemonadeBaseUrl(snap);
            return new AiResolvedRouteTarget(
                Kind: "lemonade",
                ProviderId: "lemonade",
                DisplayName: $"AMD Lemonade ({(string.IsNullOrWhiteSpace(chosenModel) ? "auto" : chosenModel)})",
                ChatEndpointUrl: $"{activeLemUrl.TrimEnd('/')}/chat/completions",
                BearerToken: null,
                ModelName: string.IsNullOrWhiteSpace(chosenModel) ? "default" : chosenModel,
                SupportsVision: true,
                IsLocal: true)
            {
                ReuseKvCache = snap.LemonadeReuseKvCache,
                ParallelSlots = Math.Clamp(snap.LemonadeParallelSlots, 1, 8)
            };
        }

        return null;
    }

    /// <summary>
    /// Queries live /models for any configured cloud provider, UCC Cloud Turbo edge relay, AMD Lemonade, or custom OpenAI/Ollama endpoint
    /// (5s timeout), falling back automatically to a curated selectable catalog when offline or before an API key is entered.
    /// </summary>
    public async Task<object> ListProviderModelsAsync(
        string? providerId,
        string? customBaseUrl = null,
        string? customApiKey = null,
        CancellationToken ct = default)
    {
        string pid = (providerId ?? "").Trim();
        string pidLower = pid.ToLowerInvariant();
        var snap = GetRawConfigSnapshot();

        if (pidLower == "lemonade")
        {
            var probe = await ProbeLemonadeAsync(ct);
            if (probe.alive && probe.models.Count > 0)
            {
                var liveLem = new List<object>
                {
                    new { id = "auto", label = $"AMD Lemonade — Auto ({probe.models[0]})", ownedBy = "lemonade", selector = "lemonade:auto" }
                };
                foreach (var m in probe.models)
                {
                    liveLem.Add(new { id = m, label = $"AMD Lemonade — {m}", ownedBy = "lemonade", selector = $"lemonade:{m}" });
                }
                return new
                {
                    ok = true,
                    providerId = "lemonade",
                    baseUrl = ResolveActiveLemonadeBaseUrl(snap),
                    liveFetched = true,
                    hasKey = true,
                    count = liveLem.Count,
                    detail = probe.detail,
                    message = probe.detail,
                    models = liveLem
                };
            }

            var fallbackLem = GetCuratedDefaultModelsForProvider("lemonade", snap.LemonadeModel)
                .Select(m => (object)new { id = m.Id, label = m.Label, ownedBy = m.OwnedBy, selector = $"lemonade:{m.Id}" })
                .ToList();
            return new
            {
                ok = true,
                providerId = "lemonade",
                baseUrl = snap.LemonadeBaseUrl,
                liveFetched = false,
                hasKey = true,
                count = fallbackLem.Count,
                detail = probe.detail,
                message = probe.detail,
                models = fallbackLem
            };
        }

        bool isExternalMode = pidLower is "external" or "external_openai";
        var prov = !string.IsNullOrWhiteSpace(pid) && !isExternalMode
            ? (snap.CloudProviders.FirstOrDefault(x => x.Id.Equals(pid, StringComparison.OrdinalIgnoreCase))
               ?? AiHybridRouterConfig.CreateDefaultProviders().FirstOrDefault(x => x.Id.Equals(pid, StringComparison.OrdinalIgnoreCase)))
            : null;

        string effUrl = "";
        string effKey = "";
        if (prov != null)
        {
            (effUrl, effKey) = ResolveEffectiveProviderCredentials(prov);
            pid = prov.Id;
            pidLower = pid.ToLowerInvariant();
        }
        if (!string.IsNullOrWhiteSpace(customBaseUrl))
            effUrl = customBaseUrl.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(customApiKey) && customApiKey.Trim() != "••••••••")
            effKey = customApiKey.Trim();

        if (string.IsNullOrWhiteSpace(effUrl) && isExternalMode)
            effUrl = "http://127.0.0.1:11434/v1";

        string selectorPrefix = isExternalMode
            ? "external:"
            : $"cloud:{(string.IsNullOrWhiteSpace(pid) ? "custom_openai" : pid)}:";

        bool isZeroKeyTurbo = pidLower == "ucc_cloud_turbo";
        bool isLocal = effUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                    || effUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase);
        bool hasKey = isZeroKeyTurbo || isLocal || !string.IsNullOrWhiteSpace(effKey);

        var fetched = new List<(string Id, string Label, string OwnedBy)>();
        bool liveFetched = false;
        string detailNote = "";

        if (!string.IsNullOrWhiteSpace(effUrl) && hasKey && Uri.TryCreate(effUrl, UriKind.Absolute, out var parsedBase))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));

                string modelsUrl = $"{effUrl.TrimEnd('/')}/models";
                using var req = new HttpRequestMessage(HttpMethod.Get, modelsUrl);
                if (!string.IsNullOrWhiteSpace(effKey))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", effKey);
                    if (isZeroKeyTurbo)
                    {
                        req.Headers.TryAddWithoutValidation("X-Room-Token", effKey);
                        req.Headers.TryAddWithoutValidation("X-UCC-Client", AppVersionInfo.UserAgent);
                    }
                    if (effUrl.Contains("api.anthropic.com", StringComparison.OrdinalIgnoreCase) || pidLower == "anthropic")
                    {
                        req.Headers.TryAddWithoutValidation("x-api-key", effKey);
                        req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
                    }
                }

                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    string raw = await resp.Content.ReadAsStringAsync(cts.Token);
                    ParseRemoteModelsJson(raw, pidLower, fetched);
                }
                else if (isLocal && (parsedBase.Port == 11434 || effUrl.Contains(":11434", StringComparison.Ordinal)))
                {
                    // Fallback to native Ollama /api/tags when /v1/models is unavailable on older Ollama builds
                    string ollamaTagsUrl = $"{parsedBase.Scheme}://{parsedBase.Authority}/api/tags";
                    using var resp2 = await SharedHttp.GetAsync(ollamaTagsUrl, cts.Token);
                    if (resp2.IsSuccessStatusCode)
                        ParseRemoteModelsJson(await resp2.Content.ReadAsStringAsync(cts.Token), pidLower, fetched);
                    else
                        detailNote = $"HTTP {(int)resp.StatusCode} from {modelsUrl} — showing curated catalog.";
                }
                else
                {
                    detailNote = $"HTTP {(int)resp.StatusCode} from {modelsUrl} — showing curated catalog.";
                }

                if (fetched.Count > 0)
                {
                    liveFetched = true;
                    if (isZeroKeyTurbo)
                    {
                        // Ensure all 10 curated Zero-Key Cloud Turbo friendly labels & choices remain selectable
                        foreach (var z in ZeroKeyTurboCatalog)
                        {
                            int idx = fetched.FindIndex(x => x.Id.Equals(z.ModelId, StringComparison.OrdinalIgnoreCase));
                            if (idx >= 0) fetched[idx] = (fetched[idx].Id, z.Label, fetched[idx].OwnedBy);
                            else fetched.Add((z.ModelId, z.Label, z.OwnedBy));
                        }
                    }
                    detailNote = $"Fetched {fetched.Count} live model(s) from {modelsUrl}.";
                }
            }
            catch (Exception ex)
            {
                detailNote = $"Live /models probe unreachable ({ex.Message}) — showing curated catalog.";
            }
        }
        else if (!hasKey)
        {
            detailNote = "No API key configured yet — showing curated default models for this provider.";
        }

        if (fetched.Count == 0)
        {
            fetched = GetCuratedDefaultModelsForProvider(
                string.IsNullOrWhiteSpace(pidLower) ? "custom_openai" : pidLower,
                prov?.ChatModel,
                prov?.VisionModel);
            if (string.IsNullOrWhiteSpace(detailNote))
                detailNote = $"Showing {fetched.Count} curated model(s).";
        }

        var resultItems = fetched
            .Select(m => (object)new
            {
                id = m.Id,
                label = m.Label,
                ownedBy = m.OwnedBy,
                selector = $"{selectorPrefix}{m.Id}"
            })
            .ToList();

        return new
        {
            ok = true,
            providerId = string.IsNullOrWhiteSpace(pid) ? (isExternalMode ? "external" : "custom_openai") : pid,
            baseUrl = effUrl,
            liveFetched,
            hasKey,
            count = resultItems.Count,
            detail = detailNote,
            message = detailNote,
            models = resultItems
        };
    }

    private static void ParseRemoteModelsJson(string raw, string providerIdLower, List<(string Id, string Label, string OwnedBy)> dest)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;

        JsonElement arr = default;
        bool hasArr = false;
        if (root.ValueKind == JsonValueKind.Array)
        {
            arr = root;
            hasArr = true;
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("data", out arr) && arr.ValueKind == JsonValueKind.Array) hasArr = true;
            else if (root.TryGetProperty("models", out arr) && arr.ValueKind == JsonValueKind.Array) hasArr = true;
        }
        if (!hasArr) return;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in arr.EnumerateArray())
        {
            string id = "";
            string label = "";
            string ownedBy = providerIdLower;

            if (item.ValueKind == JsonValueKind.String)
            {
                id = (item.GetString() ?? "").Trim();
            }
            else if (item.ValueKind == JsonValueKind.Object)
            {
                if (item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    id = (idEl.GetString() ?? "").Trim();
                else if (item.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                    id = (nEl.GetString() ?? "").Trim();
                else if (item.TryGetProperty("model", out var mEl) && mEl.ValueKind == JsonValueKind.String)
                    id = (mEl.GetString() ?? "").Trim();

                if (item.TryGetProperty("display_name", out var dnEl) && dnEl.ValueKind == JsonValueKind.String)
                    label = (dnEl.GetString() ?? "").Trim();
                else if (item.TryGetProperty("name", out var nmEl) && nmEl.ValueKind == JsonValueKind.String && !string.Equals(nmEl.GetString(), id, StringComparison.Ordinal))
                    label = (nmEl.GetString() ?? "").Trim();

                if (item.TryGetProperty("owned_by", out var obEl) && obEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(obEl.GetString()))
                    ownedBy = obEl.GetString()!.Trim();
            }

            if (string.IsNullOrWhiteSpace(id)) continue;
            // Strip Google OpenAI-compat "models/" prefix if returned raw
            if (providerIdLower == "gemini" && id.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                id = id["models/".Length..];

            // Skip obvious non-chat embedding / moderation / audio-only model IDs so chat selector stays clean
            if (Regex.IsMatch(id, @"(?i)(^text-embedding|embedding-|moderation|^tts-|^whisper-|^dall-e|^gpt-image|^babbage|^davinci-002|^omni-moderation)"))
                continue;

            if (!seen.Add(id)) continue;
            string display = !string.IsNullOrWhiteSpace(label) ? $"{label} ({id})" : id;
            dest.Add((id, display, ownedBy));
            if (dest.Count >= 120) break;
        }
    }

    /// <summary>
    /// Fast synchronous non-local model catalog for GET /api/assistant/status (`nonLocalModels`).
    /// Always includes Zero-Key UCC Cloud Turbo models (0 MB VRAM, works out of the box), AMD Lemonade, and configured Cloud/Local API providers.
    /// </summary>
    public List<object> GetSelectableNonLocalModelsSnapshot()
    {
        var snap = GetRawConfigSnapshot();
        var list = new List<object>(32);

        // 1. Always-Ready Zero-Key UCC Cloud Turbo choices (ucc.zuhal.dev • 0 MB local VRAM)
        foreach (var z in ZeroKeyTurboCatalog)
        {
            list.Add(new
            {
                selector = $"cloud:ucc_cloud_turbo:{z.ModelId}",
                id = z.ModelId,
                modelId = z.ModelId,
                label = z.Label,
                providerId = "ucc_cloud_turbo",
                providerName = "UCC Cloud Turbo Edge",
                group = "Zero-Key Cloud Turbo (0 MB VRAM)",
                ready = true,
                zeroKey = true,
                zeroVram = true,
                supportsVision = z.SupportsVision
            });
        }

        // 2. AMD Lemonade Local Runtime (:13305 / :8000)
        bool lemCachedWarm = (DateTime.UtcNow - _cachedLemonadeModelUtc).TotalSeconds < 120 && !string.IsNullOrEmpty(_cachedLemonadeModel);
        string lemDefaultHint = !string.IsNullOrWhiteSpace(snap.LemonadeModel)
            ? snap.LemonadeModel
            : (!string.IsNullOrEmpty(_cachedLemonadeModel) ? _cachedLemonadeModel : "Auto Loaded Model");
        list.Add(new
        {
            selector = "lemonade:auto",
            id = "auto",
            modelId = "auto",
            label = $"AMD Lemonade — {lemDefaultHint}{(lemCachedWarm ? " (Online)" : "")}",
            providerId = "lemonade",
            providerName = "AMD Lemonade Server",
            group = "AMD Lemonade Local Runtime",
            ready = snap.LemonadeEnabled && (lemCachedWarm || !string.IsNullOrWhiteSpace(_activeLemonadeBaseUrl)),
            zeroKey = true,
            zeroVram = false,
            supportsVision = true
        });
        foreach (var lm in _cachedLemonadeModels)
        {
            if (string.IsNullOrWhiteSpace(lm)) continue;
            list.Add(new
            {
                selector = $"lemonade:{lm}",
                id = lm,
                modelId = lm,
                label = $"AMD Lemonade — {lm}",
                providerId = "lemonade",
                providerName = "AMD Lemonade Server",
                group = "AMD Lemonade Local Runtime",
                ready = true,
                zeroKey = true,
                zeroVram = false,
                supportsVision = true
            });
        }

        // 3. Configured & Built-In Cloud / Local API Providers
        foreach (var p in snap.CloudProviders.OrderBy(x => x.Priority))
        {
            if (p.Id.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(p.ChatModel) &&
                    !ZeroKeyTurboCatalog.Any(z => z.ModelId.Equals(p.ChatModel, StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add(new
                    {
                        selector = $"cloud:ucc_cloud_turbo:{p.ChatModel}",
                        id = p.ChatModel,
                        modelId = p.ChatModel,
                        label = $"UCC Cloud Turbo — {p.ChatModel} (Zero-Key)",
                        providerId = "ucc_cloud_turbo",
                        providerName = "UCC Cloud Turbo Edge",
                        group = "Zero-Key Cloud Turbo (0 MB VRAM)",
                        ready = true,
                        zeroKey = true,
                        zeroVram = true,
                        supportsVision = p.SupportsVision
                    });
                }
                continue;
            }

            var (effUrl, effKey) = ResolveEffectiveProviderCredentials(p);
            bool isLocal = effUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                        || effUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase);
            bool hasKey = !string.IsNullOrWhiteSpace(effKey);
            bool ready = !string.IsNullOrWhiteSpace(effUrl) && (hasKey || isLocal);
            string chatModel = !string.IsNullOrWhiteSpace(p.ChatModel) ? p.ChatModel.Trim() : "default";
            string shortProv = p.Name.Contains(" (", StringComparison.Ordinal) ? p.Name.Split(" (")[0].Trim() : p.Name;

            list.Add(new
            {
                selector = $"cloud:{p.Id}:{chatModel}",
                id = chatModel,
                modelId = chatModel,
                label = $"{shortProv} — {chatModel}{(ready ? "" : " (Key Needed)")}",
                providerId = p.Id,
                providerName = shortProv,
                group = isLocal ? "Local OpenAI-Compat Runtimes (Ollama / LM Studio)" : "Cloud API Providers (0 MB VRAM)",
                ready,
                zeroKey = isLocal,
                zeroVram = !isLocal,
                supportsVision = p.SupportsVision
            });
        }

        return list;
    }

    // =========================================================================
    // 2. SCREENSHOT VISION DEBUGGER (MULTIMODAL + 100% OFFLINE FORENSICS FALLBACK)
    // =========================================================================
    public async Task<object> DiagnoseScreenshotAsync(JsonElement body, string rigDigest, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        string mode = body.TryGetProperty("captureMode", out var cm) ? (cm.GetString() ?? "screen").Trim().ToLowerInvariant() : "screen";
        string question = body.TryGetProperty("question", out var qEl) && qEl.ValueKind == JsonValueKind.String
            ? (qEl.GetString() ?? "").Trim()
            : "";
        if (string.IsNullOrWhiteSpace(question))
            question = "Diagnose any visual defect, HDR washout/clipping, crash dialog, error code, stutter graph, or DPI scaling problem in this screenshot and list exact fixes.";

        string rawB64 = body.TryGetProperty("imageBase64", out var bEl) && bEl.ValueKind == JsonValueKind.String
            ? (bEl.GetString() ?? "").Trim()
            : "";

        byte[]? jpegBytes;
        string captureSource;
        OfflineImageForensics forensics;

        try
        {
            if (!string.IsNullOrWhiteSpace(rawB64))
            {
                int comma = rawB64.IndexOf(',');
                string cleanB64 = comma >= 0 ? rawB64[(comma + 1)..] : rawB64;
                byte[] inputBytes = Convert.FromBase64String(cleanB64);
                using var ms = new MemoryStream(inputBytes);
                using var bmp = new Bitmap(ms);
                (jpegBytes, forensics) = ResizeAndAnalyzeBitmap(bmp, "Uploaded/Pasted Image", "");
                captureSource = "uploaded_image";
            }
            else
            {
                var (fgTitle, fgProc, fgRect) = GetForegroundWindowInfo();
                using var bmp = CaptureScreenBitmap(mode == "active_window" ? fgRect : null);
                (jpegBytes, forensics) = ResizeAndAnalyzeBitmap(bmp, fgTitle, fgProc);
                captureSource = mode == "active_window" ? "active_window" : "primary_screen";
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not capture or decode screenshot: {ex.Message}" };
        }

        string dataUri = $"data:image/jpeg;base64,{Convert.ToBase64String(jpegBytes)}";

        // Attempt Vision-capable Cloud or Local Lemonade model first (respecting user toggle & circuit breaker)
        var snap = GetRawConfigSnapshot();
        var visionTargets = await ResolveOrderedTargetsAsync("vision", 18080, false, ct);
        string? aiDiagnosis = null;
        string usedProvider = "offline_pixel_forensics";
        AiResolvedRouteTarget? winningTarget = null;
        List<string> failoverNotes = [with(capacity: 4)];

        foreach (var target in visionTargets)
        {
            try
            {
                var callSw = Stopwatch.StartNew();
                var (ok, text, err) = await CallVisionOpenAiAsync(target, dataUri, question, forensics, rigDigest, snap, ct);
                callSw.Stop();
                OnAiSpanRecorded?.Invoke("vision_diagnose", target.ProviderId, callSw.ElapsedMilliseconds, ok, ok ? "ok" : (err ?? "error"));
                if (ok && !string.IsNullOrWhiteSpace(text))
                {
                    aiDiagnosis = text;
                    usedProvider = target.DisplayName;
                    winningTarget = target;
                    RecordProviderSuccess(target.ProviderId);
                    break;
                }
                string reason = err ?? "empty response";
                failoverNotes.Add($"{target.DisplayName}: {reason}");
                RecordProviderFailure(target.ProviderId, reason);
            }
            catch (Exception ex)
            {
                failoverNotes.Add($"{target.DisplayName}: {ex.Message}");
                RecordProviderFailure(target.ProviderId, ex.Message);
            }
        }

        var routeOutcome = ClassifyRouteOutcome(
            winningTarget,
            failoverNotes.Count > 0 ? string.Join(" | ", failoverNotes) : "Offline pixel forensics fallback",
            failoverNotes.Count);
        lock (_lock) _lastRouteOutcome = routeOutcome;

        sw.Stop();
        bool usedOfflineFallback = string.IsNullOrWhiteSpace(aiDiagnosis);
        if (usedOfflineFallback)
        {
            var sb = new StringBuilder();
            sb.AppendLine("**Offline Local Pixel, HDR & Window Forensics (Zero-Cloud Fallback):**");
            sb.AppendLine($"- Frame: `{forensics.Width}×{forensics.Height}` • Window: `{(string.IsNullOrEmpty(forensics.ForegroundWindowTitle) ? "Desktop" : forensics.ForegroundWindowTitle)}` (`{forensics.ForegroundProcessName}`)");
            sb.AppendLine($"- Luminance Mean: `{forensics.MeanLuminance:0.0}/255` • Clipped Highlights (>245): `{forensics.ClippedHighlightsPct:0.0}%` • Crushed Blacks (<10): `{forensics.CrushedBlacksPct:0.0}%` • Mean Saturation: `{forensics.MeanSaturation:0.0}%`");
            if (forensics.DetectedIssues.Count > 0)
            {
                sb.AppendLine("\n**Detected Visual / Window Signals:**");
                foreach (var iss in forensics.DetectedIssues) sb.AppendLine($"- {iss}");
            }
            else
            {
                sb.AppendLine("\n- No severe HDR clipping, crushed black floor, or crash dialog window detected in pixel telemetry.");
            }
            if (forensics.RecommendedFixes.Count > 0)
            {
                sb.AppendLine("\n**Recommended Instant UCC Actions:**");
                foreach (var fix in forensics.RecommendedFixes) sb.AppendLine($"- {fix}");
            }
            if (failoverNotes.Count > 0)
                sb.AppendLine($"\n*(Cloud/Local Vision fallback note: {string.Join(" | ", failoverNotes)})*");
            else
                sb.AppendLine("\n*(Tip: Enable any Vision-capable Cloud provider like Gemini/OpenRouter or local multimodal AMD Lemonade in Hybrid AI Studio for full OCR & visual scene understanding.)*");
            aiDiagnosis = sb.ToString().Trim();
        }

        return new
        {
            ok = true,
            captureSource,
            provider = usedProvider,
            routeOutcome = CSharp15DomainUnionFormatters.FormatRouteOutcome(routeOutcome),
            usedOfflineFallback,
            failoverNotes,
            durationMs = sw.ElapsedMilliseconds,
            previewDataUri = dataUri,
            forensics,
            diagnosis = aiDiagnosis
        };
    }

    private static (string title, string procName, Rectangle? rect) GetForegroundWindowInfo()
    {
        try
        {
            IntPtr hWnd = GetForegroundWindow();
            if (hWnd == IntPtr.Zero) return ("", "", null);
            var sb = new StringBuilder(256);
            _ = GetWindowText(hWnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            string procName = "";
            try
            {
                _ = GetWindowThreadProcessId(hWnd, out uint pid);
                int pidInt = (int)pid;
                if (pidInt > 0 && ProcessRunner.IsProcessRunningFast(pidInt))
                {
                    var snap = ActiveProcessSnapshotService.Shared.GetSnapshot(800);
                    foreach (var kv in snap.PidsByStem)
                    {
                        if (kv.Value.Contains(pidInt))
                        {
                            procName = kv.Key;
                            break;
                        }
                    }
                }
            }
            catch { }

            Rectangle? rect = null;
            if (GetWindowRect(hWnd, out var r))
            {
                int w = r.Right - r.Left;
                int h = r.Bottom - r.Top;
                if (w >= 200 && h >= 150) rect = new Rectangle(r.Left, r.Top, w, h);
            }
            return (title, procName, rect);
        }
        catch { return ("", "", null); }
    }

    private static Bitmap CaptureScreenBitmap(Rectangle? windowRect)
    {
        Rectangle bounds = windowRect ?? System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        bounds.Width = Math.Max(64, Math.Min(bounds.Width, 7680));
        bounds.Height = Math.Max(64, Math.Min(bounds.Height, 4320));
        var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        return bmp;
    }

    public static (byte[] jpegBytes, OfflineImageForensics forensics) ResizeAndAnalyzeBitmap(Bitmap src, string fgTitle, string fgProc)
    {
        int origW = src.Width;
        int origH = src.Height;
        int targetW = origW;
        int targetH = origH;
        const int maxDim = 1280;
        if (origW > maxDim || origH > maxDim)
        {
            double scale = Math.Min((double)maxDim / origW, (double)maxDim / origH);
            targetW = Math.Max(1, (int)Math.Round(origW * scale));
            targetH = Math.Max(1, (int)Math.Round(origH * scale));
        }

        using var resized = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, 0, 0, targetW, targetH);
        }

        // Fast grid sampling (~16,000 pixels) for HDR clipping / black crush / washout detection (<10 ms!)
        int stepX = Math.Max(1, targetW / 128);
        int stepY = Math.Max(1, targetH / 128);
        long count = 0, clipped = 0, crushed = 0;
        double sumLum = 0, sumSat = 0;

        for (int y = 0; y < targetH; y += stepY)
        {
            for (int x = 0; x < targetW; x += stepX)
            {
                Color c = resized.GetPixel(x, y);
                double lum = 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
                int maxC = Math.Max(c.R, Math.Max(c.G, c.B));
                int minC = Math.Min(c.R, Math.Min(c.G, c.B));
                double sat = maxC > 0 ? (maxC - minC) * 100.0 / maxC : 0;
                sumLum += lum;
                sumSat += sat;
                if (lum >= 245) clipped++;
                if (lum <= 10) crushed++;
                count++;
            }
        }

        double meanLum = count > 0 ? Math.Round(sumLum / count, 1) : 0;
        double clippedPct = count > 0 ? Math.Round(100.0 * clipped / count, 1) : 0;
        double crushedPct = count > 0 ? Math.Round(100.0 * crushed / count, 1) : 0;
        double meanSat = count > 0 ? Math.Round(sumSat / count, 1) : 0;

        var issues = new List<string>();
        var fixes = new List<string>();

        if (clippedPct >= 18.0)
        {
            issues.Add($"Severe highlight clipping ({clippedPct:0.0}% pixels >= 245) — classic symptom of Windows Auto HDR / wrong Peak Nits tone-mapping or blown-out exposure.");
            fixes.Add("Run Displays & TV → Auto-HDR Conflict Guard and verify 3-Tier OLED Peak Nits calibration.");
        }
        if (meanLum > 60 && meanLum < 165 && meanSat < 14 && crushedPct < 1.0)
        {
            issues.Add($"Washed-out grey veil detected (mean lum {meanLum:0.0}, low saturation {meanSat:0.0}%, near-zero true blacks {crushedPct:0.0}%) — typical SDR game rendered inside HDR / Limited RGB range mismatch.");
            fixes.Add("Disable Windows Auto HDR for this title or toggle RGB Full (0–255) in GPU driver / RenoDX HDR mod.");
        }
        if (crushedPct >= 62.0 && meanLum < 25)
        {
            issues.Add($"Heavy black crush / near-black screen ({crushedPct:0.0}% pixels <= 10) — possible black-screen freeze, exclusive fullscreen deadlock, or dark-level mismatch.");
            fixes.Add("Switch game to Borderless Fullscreen, verify discrete GPU pin, and check Self-Doctor for DXGI/TDR 4101 timeouts.");
        }
        if (Regex.IsMatch(fgTitle + " " + fgProc, @"(?i)(crash|fatal error|unhandled exception|ue4-|ue5-|bugsplat|werfault|dxgi_error)"))
        {
            issues.Add($"Active crash dialog detected: '{fgTitle}' ({fgProc}).");
            fixes.Add("Open System → Crash & Root-Cause Doctor to decode the exact faulting DLL and apply 1-click repair.");
        }

        byte[] jpeg;
        using (var outMs = new MemoryStream())
        {
            var jpgCodec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);
            if (jpgCodec != null)
            {
                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 82L);
                resized.Save(outMs, jpgCodec, ep);
            }
            else
            {
                resized.Save(outMs, ImageFormat.Jpeg);
            }
            jpeg = outMs.ToArray();
        }

        var forensics = new OfflineImageForensics(origW, origH, meanLum, clippedPct, crushedPct, meanSat, fgTitle, fgProc, issues, fixes);
        return (jpeg, forensics);
    }

    private static async Task<(bool ok, string text, string? err)> CallVisionOpenAiAsync(
        AiResolvedRouteTarget target,
        string imageDataUri,
        string question,
        OfflineImageForensics forensics,
        string rigDigest,
        AiHybridRouterConfig snap,
        CancellationToken ct)
    {
        string sys = "You are Ultimate Control Center's Screenshot Vision Debugger. Inspect the screenshot + local pixel/HDR telemetry and give a concise, actionable technical diagnosis (identify error codes, HDR washout, DPI crop, stutter graphs, or settings misconfigurations) with exact fix steps.";
        string userText = $"{question}\n\n[Local Pixel Telemetry: {forensics.Width}x{forensics.Height}, Window='{forensics.ForegroundWindowTitle}' ({forensics.ForegroundProcessName}), MeanLum={forensics.MeanLuminance}, ClippedPct={forensics.ClippedHighlightsPct}%, CrushedBlackPct={forensics.CrushedBlacksPct}%, MeanSat={forensics.MeanSaturation}%]\n{(rigDigest.Length > 600 ? rigDigest[..600] : rigDigest)}";

        var payload = new Dictionary<string, object?>
        {
            ["model"] = target.ModelName ?? "default",
            ["max_tokens"] = 550,
            ["temperature"] = 0.2,
            ["messages"] = new object[]
            {
                new { role = "system", content = sys },
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = userText },
                        new { type = "image_url", image_url = new { url = imageDataUri } }
                    }
                }
            }
        };
        if (target.Kind.Equals("lemonade", StringComparison.OrdinalIgnoreCase))
        {
            payload["cache_prompt"] = snap.LemonadeReuseKvCache;
            if (snap.LemonadeParallelSlots <= 1)
                payload["slot_id"] = 0;
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, target.ChatEndpointUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(target.BearerToken))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.BearerToken);
            if (target.ProviderId.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase))
                req.Headers.TryAddWithoutValidation("X-Room-Token", target.BearerToken);
        }
        if (target.ProviderId == "openrouter")
            req.Headers.TryAddWithoutValidation("HTTP-Referer", "https://github.com/nubabanu/UltimateControlCenter-Public");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(45));
        using var resp = await SharedHttp.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
        {
            string b = "";
            try { b = (await resp.Content.ReadAsStringAsync(cts.Token)).Trim(); if (b.Length > 180) b = b[..180]; } catch { }
            return (false, "", $"HTTP {(int)resp.StatusCode}{(string.IsNullOrEmpty(b) ? "" : $": {b}")}");
        }
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
        string reply = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
        return (!string.IsNullOrWhiteSpace(reply), reply, string.IsNullOrWhiteSpace(reply) ? "Empty vision response." : null);
    }

    private Func<(int Port, bool Ready)>? _localLlamaResolver;
    private static readonly object TurboRateLock = new();
    private static readonly Queue<DateTime> TurboPilotTimestamps = new();

    internal void AttachLocalLlamaResolver(Func<(int Port, bool Ready)> resolver) => _localLlamaResolver = resolver;

    internal static bool TryAcquireTurboPilotSlot(int maxPerMinute = 24)
    {
        DateTime now = DateTime.UtcNow;
        lock (TurboRateLock)
        {
            while (TurboPilotTimestamps.Count > 0 && (now - TurboPilotTimestamps.Peek()).TotalSeconds >= 60.0)
                TurboPilotTimestamps.Dequeue();
            if (TurboPilotTimestamps.Count >= Math.Max(1, maxPerMinute))
                return false;
            TurboPilotTimestamps.Enqueue(now);
            return true;
        }
    }

    internal async Task<(bool Ok, string RawText, string ProviderUsed, string? Error)> CompletePilotStepAsync(
        string systemPrompt,
        string userPrompt,
        string? imageDataUri,
        bool requireVision,
        CancellationToken ct = default)
    {
        var snap = GetRawConfigSnapshot();
        var (llamaPort, llamaReady) = _localLlamaResolver?.Invoke() ?? (18080, false);
        var targets = await ResolveOrderedTargetsAsync(requireVision ? "vision" : "chat", llamaPort, llamaReady, ct);
        if (targets.Count == 0)
            return (false, "", "none", requireVision ? "No Vision-capable provider configured or online." : "No AI provider configured or online.");

        var errors = new List<string>(4);
        foreach (var target in targets)
        {
            if (target.ProviderId.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase)
                && !TryAcquireTurboPilotSlot(24))
            {
                errors.Add($"{target.DisplayName}: local 24 req/min safety throttle reached");
                continue;
            }
            var callSw = Stopwatch.StartNew();
            try
            {
                object userContent = string.IsNullOrWhiteSpace(imageDataUri)
                    ? userPrompt
                    : new object[]
                    {
                        new { type = "text", text = userPrompt },
                        new { type = "image_url", image_url = new { url = imageDataUri } }
                    };

                var payload = new Dictionary<string, object?>
                {
                    ["model"] = target.ModelName ?? "default",
                    ["max_tokens"] = 600,
                    ["temperature"] = 0.1,
                    ["messages"] = new object[]
                    {
                        new { role = "system", content = systemPrompt },
                        new { role = "user", content = userContent }
                    }
                };
                if (target.Kind.Equals("lemonade", StringComparison.OrdinalIgnoreCase))
                {
                    payload["cache_prompt"] = snap.LemonadeReuseKvCache;
                    if (snap.LemonadeParallelSlots <= 1)
                        payload["slot_id"] = 0;
                }

                using var req = new HttpRequestMessage(HttpMethod.Post, target.ChatEndpointUrl)
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrWhiteSpace(target.BearerToken))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.BearerToken);
                    if (target.ProviderId.Equals("ucc_cloud_turbo", StringComparison.OrdinalIgnoreCase))
                        req.Headers.TryAddWithoutValidation("X-Room-Token", target.BearerToken);
                }
                if (target.ProviderId == "openrouter")
                    req.Headers.TryAddWithoutValidation("HTTP-Referer", "https://github.com/nubabanu/UltimateControlCenter-Public");

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(45));
                using var resp = await SharedHttp.SendAsync(req, cts.Token);
                callSw.Stop();
                if (!resp.IsSuccessStatusCode)
                {
                    string b = "";
                    try { b = (await resp.Content.ReadAsStringAsync(cts.Token)).Trim(); if (b.Length > 160) b = b[..160]; } catch { }
                    string errMsg = $"HTTP {(int)resp.StatusCode}{(string.IsNullOrEmpty(b) ? "" : $": {b}")}";
                    OnAiSpanRecorded?.Invoke("pilot_step", target.ProviderId, callSw.ElapsedMilliseconds, false, errMsg);
                    RecordProviderFailure(target.ProviderId, errMsg);
                    errors.Add($"{target.DisplayName}: {errMsg}");
                    continue;
                }

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                string reply = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
                if (!string.IsNullOrWhiteSpace(reply))
                {
                    OnAiSpanRecorded?.Invoke("pilot_step", target.ProviderId, callSw.ElapsedMilliseconds, true, "ok");
                    RecordProviderSuccess(target.ProviderId);
                    return (true, reply, target.DisplayName, null);
                }

                errors.Add($"{target.DisplayName}: empty reply");
                RecordProviderFailure(target.ProviderId, "empty reply");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                callSw.Stop();
                OnAiSpanRecorded?.Invoke("pilot_step", target.ProviderId, callSw.ElapsedMilliseconds, false, ex.Message);
                RecordProviderFailure(target.ProviderId, ex.Message);
                errors.Add($"{target.DisplayName}: {ex.Message}");
            }
        }

        return (false, "", "failover_exhausted", string.Join(" | ", errors));
    }

    // =========================================================================
    // 3. HUGGING FACE GGUF MODEL EXPLORER & GPU/PSU TRANSIENT FIT SCORER
    // =========================================================================
    public static GgufHardwareFitScore ScoreGgufModelForRig(string fileName, long sizeBytes, double gpuVramGb, string gpuName = "")
    {
        string fn = (fileName ?? "").Trim();
        string low = fn.ToLowerInvariant();
        double fileGb = sizeBytes > 0 ? Math.Round(sizeBytes / 1073741824.0, 2) : 0;

        string quant = "GGUF";
        var qm = Regex.Match(fn, @"(?i)(MXFP4(?:_MOE)?|IQ4_XS|IQ4_NL|IQ3_XXS|IQ3_XS|IQ2_XXS|Q8_0|Q6_K|Q5_K_M|Q5_K_S|Q4_K_M|Q4_K_S|Q4_0|Q3_K_XL|Q3_K_M|Q3_K_S|Q2_K|BF16|F16)");
        if (qm.Success) quant = qm.Groups[1].Value.ToUpperInvariant();

        bool isMmproj = low.Contains("mmproj");
        bool isMoe = Regex.IsMatch(low, @"(?:a[234]b|moe|mixtral|26b-a4b|35b-a3b|30b-a3b|16b-a2\.7b|mxfp4_moe)");
        string arch = isMmproj ? "Vision Adapter (mmproj)" : (isMoe ? "MoE (Low Active Params)" : "Dense");

        // KV-cache + Vulkan/CUDA overhead estimate
        double kvOverhead = fileGb <= 0 ? 1.5 : (isMoe ? Math.Max(1.0, fileGb * 0.14) : Math.Max(0.9, fileGb * 0.16));
        double estVram = fileGb > 0 ? Math.Round(fileGb + kvOverhead, 2) : 0;

        string fitBadge;
        int score;
        if (isMmproj)
        {
            fitBadge = "Vision Companion";
            score = 85;
        }
        else if (fileGb <= 0)
        {
            fitBadge = "Unknown Size";
            score = 50;
        }
        else if (estVram <= gpuVramGb - 1.5)
        {
            fitBadge = estVram >= gpuVramGb * 0.45 ? "Optimal Fit" : "Fits Easily";
            score = estVram >= gpuVramGb * 0.45 ? 96 : 88;
        }
        else if (estVram <= gpuVramGb + 0.5)
        {
            fitBadge = "Tight VRAM Fit";
            score = 72;
        }
        else if (fileGb <= gpuVramGb + 6.0)
        {
            fitBadge = "Partial RAM Offload";
            score = 48;
        }
        else
        {
            fitBadge = "Too Large for VRAM";
            score = 18;
        }

        string psuBadge;
        string note;
        bool isDenseHeavy = !isMoe && !isMmproj && fileGb >= 8.5;
        if (isMmproj)
        {
            psuBadge = "Light Vision Projector";
            note = "Pairs with a multimodal base GGUF for local Screenshot Vision Debugging.";
        }
        else if (isMoe)
        {
            psuBadge = "PSU Safe (MoE)";
            note = $"Mixture-of-Experts fires only a small active parameter subset per token (~180–220W steady, low transient spike). Quant: {quant}.";
            score = Math.Min(100, score + 4);
        }
        else if (isDenseHeavy)
        {
            psuBadge = "PSU Guarded (-8% + ubatch 64)";
            note = $"Dense >=8.5 GB model — UCC automatically engages Dense-LLM PSU Transient Guard (steps Tuned OC -> Quiet + -b 256 -ub 64). Quant: {quant}.";
        }
        else
        {
            psuBadge = "PSU Safe (Light)";
            note = $"Fits cleanly with low thermal/power draw on {gpuVramGb:0.#} GB VRAM ({(string.IsNullOrEmpty(gpuName) ? "GPU" : gpuName)}). Quant: {quant}.";
        }

        return new GgufHardwareFitScore(quant, arch, fileGb, estVram, fitBadge, psuBadge, Math.Clamp(score, 0, 100), note);
    }

    public async Task<object> SearchHuggingFaceGgufAsync(string query, double gpuVramGb, string gpuName, CancellationToken ct = default)
    {
        string q = (query ?? "").Trim();
        if (string.IsNullOrWhiteSpace(q)) q = "Qwen3 GGUF";
        var snap = GetRawConfigSnapshot();

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(12));
            string url = $"https://huggingface.co/api/models?search={Uri.EscapeDataString(q)}&filter=gguf&sort=downloads&direction=-1&limit=18";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(snap.HuggingFaceToken))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", snap.HuggingFaceToken.Trim());

            using var resp = await SharedHttp.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"Hugging Face returned HTTP {(int)resp.StatusCode}");

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
            var repos = new List<object>();
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in doc.RootElement.EnumerateArray())
                {
                    string id = m.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    long downloads = m.TryGetProperty("downloads", out var dlEl) && dlEl.ValueKind == JsonValueKind.Number ? dlEl.GetInt64() : 0;
                    long likes = m.TryGetProperty("likes", out var lkEl) && lkEl.ValueKind == JsonValueKind.Number ? lkEl.GetInt64() : 0;
                    bool gated = m.TryGetProperty("gated", out var gEl) && gEl.ValueKind == JsonValueKind.True;
                    bool isMoe = Regex.IsMatch(id, @"(?i)(a[234]b|moe|mixtral|mxfp4)");
                    bool isVision = Regex.IsMatch(id, @"(?i)(vl|vision|gemma-3|gemma-4|llava|pixtral|qwen2\.5-vl)");
                    repos.Add(new
                    {
                        repoId = id,
                        repoUrl = $"https://huggingface.co/{id}",
                        downloads,
                        likes,
                        gated,
                        isMoe,
                        isVision,
                        recommendedTag = isMoe ? "MoE • PSU Safe" : (isVision ? "Multimodal Vision" : "GGUF Repo")
                    });
                }
            }

            return new
            {
                ok = true,
                offlineFallback = false,
                query = q,
                gpuName,
                gpuVramGb,
                repos,
                message = $"Found {repos.Count} GGUF repository(ies) on Hugging Face for '{q}'."
            };
        }
        catch (Exception ex)
        {
            // 100% Offline Curated GGUF Fallback Catalog (works with zero internet!)
            var fallbackRepos = new[]
            {
                new { repoId = "unsloth/gemma-4-26B-A4B-it-GGUF", repoUrl = "https://huggingface.co/unsloth/gemma-4-26B-A4B-it-GGUF", downloads = 500000L, likes = 1200L, gated = false, isMoe = true, isVision = true, recommendedTag = "MoE • PSU Safe • 16GB Optimal" },
                new { repoId = "unsloth/Qwen3-8B-GGUF", repoUrl = "https://huggingface.co/unsloth/Qwen3-8B-GGUF", downloads = 450000L, likes = 950L, gated = false, isMoe = false, isVision = false, recommendedTag = "8GB+ Universal Fast" },
                new { repoId = "unsloth/Qwen3-14B-GGUF", repoUrl = "https://huggingface.co/unsloth/Qwen3-14B-GGUF", downloads = 320000L, likes = 780L, gated = false, isMoe = false, isVision = false, recommendedTag = "12GB+ Dense • PSU Guarded" },
                new { repoId = "unsloth/Qwen3-4B-GGUF", repoUrl = "https://huggingface.co/unsloth/Qwen3-4B-GGUF", downloads = 380000L, likes = 620L, gated = false, isMoe = false, isVision = false, recommendedTag = "4–6GB Laptop Safe" },
                new { repoId = "unsloth/gemma-3-4b-it-GGUF", repoUrl = "https://huggingface.co/unsloth/gemma-3-4b-it-GGUF", downloads = 290000L, likes = 540L, gated = false, isMoe = false, isVision = true, recommendedTag = "Multimodal Vision • 6GB+" },
                new { repoId = "unsloth/Qwen3-30B-A3B-GGUF", repoUrl = "https://huggingface.co/unsloth/Qwen3-30B-A3B-GGUF", downloads = 260000L, likes = 810L, gated = false, isMoe = true, isVision = false, recommendedTag = "MoE • MXFP4/IQ4_XS • PSU Safe" }
            };
            return new
            {
                ok = true,
                offlineFallback = true,
                query = q,
                gpuName,
                gpuVramGb,
                repos = fallbackRepos,
                message = $"Hugging Face Hub unreachable ({ex.Message}) — showing curated offline GGUF recommendations."
            };
        }
    }
}
