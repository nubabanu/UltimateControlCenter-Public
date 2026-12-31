using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class AiPromptToolsParamsAndCloudModelsTests
{
    [Fact]
    public void BuildEffectiveSystemPrompt_SupportsAppend_Override_RawExact_CustomToolHeader_AndPerToolDisabling()
    {
        // 1) Append mode: includes built-in prompt + custom instructions + rig digest + enabled tools
        var appendCfg = new AiAssistantConfig
        {
            SystemPromptMode = "append",
            CustomSystemPrompt = "Always answer concisely in bullet points.",
            IncludeToolsInPrompt = true,
            UseRigContext = true,
            DisabledTools = new List<string> { "web_search", "read_webpage" }
        };
        string appendOut = AiAssistantService.BuildEffectiveSystemPrompt(appendCfg, "[RIG_DIGEST_SAMPLE]", out int appendToolsCount);
        Assert.Contains("You are AI Copilot", appendOut);
        Assert.Contains("Always answer concisely in bullet points.", appendOut);
        Assert.Contains("[RIG_DIGEST_SAMPLE]", appendOut);
        Assert.DoesNotContain("- [READ] web_search:", appendOut);
        Assert.DoesNotContain("- [READ] read_webpage:", appendOut);
        Assert.Contains("- [READ] recommend_games:", appendOut);
        Assert.True(appendToolsCount >= 40);

        // 2) Override mode with custom tool instructions header: replaces built-in base prompt
        var overrideCfg = new AiAssistantConfig
        {
            SystemPromptMode = "override",
            CustomSystemPrompt = "You are a dedicated Windows Hardware Overclocking Specialist.",
            CustomToolInstructions = "CUSTOM_TOOL_HEADER:",
            IncludeToolsInPrompt = true,
            UseRigContext = true
        };
        string overrideOut = AiAssistantService.BuildEffectiveSystemPrompt(overrideCfg, "[RIG_DIGEST_SAMPLE]", out int overrideToolsCount);
        Assert.DoesNotContain("You are AI Copilot", overrideOut);
        Assert.StartsWith("You are a dedicated Windows Hardware Overclocking Specialist.", overrideOut);
        Assert.Contains("CUSTOM_TOOL_HEADER:", overrideOut);
        Assert.Contains("[RIG_DIGEST_SAMPLE]", overrideOut);
        Assert.True(overrideToolsCount > appendToolsCount);

        // 3) Raw Exact mode with 0 tools: 100% pure prompt verbatim (zero hidden rig digest, zero tool section)
        var rawCfg = new AiAssistantConfig
        {
            SystemPromptMode = "raw_exact",
            CustomSystemPrompt = "You are a pure creative fiction writer. Reply only with story prose.",
            IncludeToolsInPrompt = false,
            UseRigContext = true
        };
        string rawOut = AiAssistantService.BuildEffectiveSystemPrompt(rawCfg, "[RIG_DIGEST_SAMPLE]", out int rawToolsCount);
        Assert.Equal("You are a pure creative fiction writer. Reply only with story prose.", rawOut);
        Assert.Equal(0, rawToolsCount);
    }

    [Theory]
    [InlineData("--rope-scale 2.0 --no-mmap", true)]
    [InlineData("", true)]
    [InlineData("--rope-scale 2.0; calc.exe", false)]
    [InlineData("--rope-scale 2.0 | whoami", false)]
    [InlineData("--log-file evil.txt", false)]
    [InlineData("--api-key-file secrets.txt", false)]
    [InlineData("--path /etc", false)]
    public void ValidateAndSanitizeExtraLlamaArgs_EnforcesStrictLocalSandbox(string rawArgs, bool expectedOk)
    {
        var (ok, sanitized, reason) = AiAssistantService.ValidateAndSanitizeExtraLlamaArgs(rawArgs);
        Assert.Equal(expectedOk, ok);
        if (!expectedOk)
            Assert.False(string.IsNullOrWhiteSpace(reason));
        else if (!string.IsNullOrWhiteSpace(rawArgs))
            Assert.Equal(rawArgs.Trim(), sanitized);
    }

    [Fact]
    public void AiAssistantConfig_ExposesFullSamplingContextThinkingAndEngineDefaults()
    {
        var cfg = new AiAssistantConfig();
        Assert.Equal(2048, cfg.MaxOutputTokens);
        Assert.Equal(10, cfg.MaxHistoryMessages);
        Assert.Equal(2400, cfg.MaxTurnChars);
        Assert.Equal(0.3, cfg.Temperature);
        Assert.Equal(0.95, cfg.TopP);
        Assert.Equal(40, cfg.TopK);
        Assert.Equal(0.05, cfg.MinP);
        Assert.Equal(1.08, cfg.RepeatPenalty);
        Assert.Equal(0.0, cfg.PresencePenalty);
        Assert.Equal(0.0, cfg.FrequencyPenalty);
        Assert.Equal(-1, cfg.Seed);
        Assert.Equal("off", cfg.ReasoningMode);
        Assert.False(cfg.ShowThinkingProcess);
        Assert.Equal("q8_0", cfg.KvCacheTypeK);
        Assert.Equal("q8_0", cfg.KvCacheTypeV);
        Assert.Equal("on", cfg.FlashAttention);
        Assert.Equal(8, cfg.MaxAgentSteps);
        Assert.True(cfg.AutoDeterministicGrounding);
    }

    [Fact]
    public async Task HybridRouter_Exposes16CloudProviders_ZeroKeyNonLocalModels_AndPinnedCloudTargetResolution()
    {
        var defaults = AiHybridRouterConfig.CreateDefaultProviders();
        var ids = defaults.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("ucc_cloud_turbo", ids);
        Assert.Contains("openai", ids);
        Assert.Contains("anthropic", ids);
        Assert.Contains("deepseek", ids);
        Assert.Contains("gemini", ids);
        Assert.Contains("openrouter", ids);
        Assert.Contains("groq", ids);
        Assert.Contains("mistral", ids);
        Assert.Contains("cerebras", ids);
        Assert.Contains("sambanova", ids);
        Assert.Contains("ollama_local", ids);

        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProf = PcProfileManager.ProfilePath;
        bool prevIso = PcProfileManager.PortableIsolatedMode;

        string tempDir = Path.Combine(Path.GetTempPath(), $"ucc_ai_cloud_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            PcProfileManager.Initialize(tempDir, tempDir, Path.Combine(tempDir, "pc-profile.json"), isolatedMode: true);
            var runner = new ProcessRunner();
            var router = new AiHybridRouterAndVisionService(runner);

            var nonLocal = router.GetSelectableNonLocalModelsSnapshot();
            Assert.NotEmpty(nonLocal);
            string json = JsonSerializer.Serialize(nonLocal);
            Assert.Contains("cloud:ucc_cloud_turbo:ucc-turbo-auto", json);
            Assert.Contains("cloud:ucc_cloud_turbo:groq/llama-3.3-70b-versatile", json);

            // Even with CloudRoutingEnabled == false by default, pinning a Zero-Key UCC Cloud Turbo model resolves immediately!
            var pinned = await router.ResolvePinnedNonLocalTargetAsync("cloud:ucc_cloud_turbo:groq/llama-3.3-70b-versatile");
            Assert.NotNull(pinned);
            Assert.Equal("cloud", pinned!.Kind);
            Assert.Equal("ucc_cloud_turbo", pinned.ProviderId);
            Assert.Equal("groq/llama-3.3-70b-versatile", pinned.ModelName);
            Assert.Contains("/turbo/chat/completions", pinned.ChatEndpointUrl);
            Assert.False(string.IsNullOrWhiteSpace(pinned.BearerToken));

            // Curated remote model catalog fallback works offline without an API key
            var remoteList = await router.ListProviderModelsAsync("openrouter");
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(remoteList));
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("models").GetArrayLength() >= 3);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(prevGt))
                try { PcProfileManager.Initialize(prevGt, prevWs, string.IsNullOrWhiteSpace(prevProf) ? null : prevProf, prevIso); } catch { }
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
