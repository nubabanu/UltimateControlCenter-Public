using System.Diagnostics;

namespace UltimateControlCenter.Services;

// ============================================================================
// 1. HYBRID AI & VISION ROUTING OUTCOME UNION (C# 15 `union`)
// ============================================================================

public readonly record struct LocalLemonadeRouteHit(
    string ModelName,
    string EndpointUrl,
    bool ReuseKvCache,
    int ParallelSlots);

public readonly record struct CloudTurboRouteHit(
    string ProviderId,
    string DisplayName,
    string ModelName,
    bool IsZeroKeyEdge);

public readonly record struct OfflineHeuristicRouteFallback(
    string Reason,
    int AttemptedProviders);

public union AiRouteOutcome(
    LocalLemonadeRouteHit,
    CloudTurboRouteHit,
    OfflineHeuristicRouteFallback);

// ============================================================================
// 2. KARAOKE NEURAL / FFMPEG STEM SEPARATION OUTCOME UNION (C# 15 `union`)
// ============================================================================

public readonly record struct CloudGpuStemHit(
    string Provider,
    string InstrumentalPath,
    long OutputBytes);

public readonly record struct LocalOnnxBurstStemHit(
    string InstrumentalPath,
    string ExecutionProviderMode,
    bool SessionReleasedToZeroMb);

public readonly record struct LocalFfmpegPhaseFallback(
    string InstrumentalPath,
    string FilterMode);

public readonly record struct KaraokeStemFailure(
    string Reason,
    bool FallbackDisabled);

public union KaraokeStemOutcome(
    CloudGpuStemHit,
    LocalOnnxBurstStemHit,
    LocalFfmpegPhaseFallback,
    KaraokeStemFailure);

// ============================================================================
// 3. PRE-INSTRUCTION SUSPENDED GAME AFFINITY LAUNCH UNION (C# 15 `union`)
// ============================================================================

public readonly record struct PreInstructionSuspendedAffinityApplied(
    int ProcessId,
    string ExeName,
    nint AppliedAffinityMask,
    ProcessPriorityClass AppliedPriority);

public readonly record struct PostLaunchAffinityApplied(
    int ProcessId,
    string ExeName,
    nint? AppliedAffinityMask,
    ProcessPriorityClass AppliedPriority);

public readonly record struct AffinityNotRequestedOrLauncherStub(
    int ProcessId,
    string Target,
    string Reason);

public union GameAffinityLaunchOutcome(
    PreInstructionSuspendedAffinityApplied,
    PostLaunchAffinityApplied,
    AffinityNotRequestedOrLauncherStub);

// ============================================================================
// 4. NEURAL BURST POLICY (C# 14 `field` + Null-Conditional Assignment + C# 15 `[with(capacity:)]`)
// ============================================================================

public sealed class NeuralBurstExecutionPolicy
{
    public int MaxBurstThreads
    {
        get => field;
        set => field = Math.Clamp(value, 1, 64);
    } = Math.Clamp(Environment.ProcessorCount, 1, 64);

    public int IdleVramTargetMb
    {
        get => field;
        set => field = Math.Clamp(value, 0, 512);
    } = 0;

    public bool PreferDirectMlWhenGameIdle { get; set; } = true;

    public bool DisposeSessionImmediatelyAfterBurst { get; set; } = true;

    public static List<string> ApplyOptionalOverrides(
        NeuralBurstExecutionPolicy? policy,
        int? maxBurstThreads = null,
        int? idleVramTargetMb = null,
        bool? preferDirectMlWhenGameIdle = null,
        bool? disposeSessionImmediatelyAfterBurst = null,
        IEnumerable<string>? initial = null)
    {
        IEnumerable<string> seed = initial ?? Array.Empty<string>();
        List<string> notes = [with(capacity: 4), ..seed];

        if (maxBurstThreads.HasValue)
        {
            policy?.MaxBurstThreads = maxBurstThreads.Value;
            if (policy is not null)
                notes.Add($"MaxBurstThreads={policy.MaxBurstThreads}");
        }

        if (idleVramTargetMb.HasValue)
        {
            policy?.IdleVramTargetMb = idleVramTargetMb.Value;
            if (policy is not null)
                notes.Add($"IdleVramTargetMb={policy.IdleVramTargetMb}");
        }

        if (preferDirectMlWhenGameIdle.HasValue)
        {
            policy?.PreferDirectMlWhenGameIdle = preferDirectMlWhenGameIdle.Value;
            if (policy is not null)
                notes.Add($"PreferDirectMlWhenGameIdle={policy.PreferDirectMlWhenGameIdle}");
        }

        if (disposeSessionImmediatelyAfterBurst.HasValue)
        {
            policy?.DisposeSessionImmediatelyAfterBurst = disposeSessionImmediatelyAfterBurst.Value;
            if (policy is not null)
                notes.Add($"DisposeSessionImmediatelyAfterBurst={policy.DisposeSessionImmediatelyAfterBurst}");
        }

        return notes;
    }
}

// ============================================================================
// 5. EXHAUSTIVE C# 15 UNION FORMATTERS & CONVERTERS
// ============================================================================

public static class CSharp15DomainUnionFormatters
{
    public static string FormatRouteOutcome(AiRouteOutcome outcome) => outcome switch
    {
        LocalLemonadeRouteHit lem =>
            $"LocalLemonade({lem.ModelName}, kvReuse={lem.ReuseKvCache}, slots={lem.ParallelSlots})",
        CloudTurboRouteHit cloud =>
            $"CloudTurbo({cloud.ProviderId}:{cloud.ModelName}, zeroKeyEdge={cloud.IsZeroKeyEdge})",
        OfflineHeuristicRouteFallback offline =>
            $"OfflineFallback(attempted={offline.AttemptedProviders}, reason={offline.Reason})"
    };

    public static bool IsLocalOrOffline(AiRouteOutcome outcome) => outcome switch
    {
        LocalLemonadeRouteHit => true,
        CloudTurboRouteHit => false,
        OfflineHeuristicRouteFallback => true
    };

    public static string FormatKaraokeOutcome(KaraokeStemOutcome outcome) => outcome switch
    {
        CloudGpuStemHit gpu =>
            $"CloudGpu({gpu.Provider} -> {Path.GetFileName(gpu.InstrumentalPath)}, {gpu.OutputBytes / 1024.0:0.0} KB)",
        LocalOnnxBurstStemHit onnx =>
            $"LocalOnnxBurst({onnx.ExecutionProviderMode} -> {Path.GetFileName(onnx.InstrumentalPath)}, releasedTo0Mb={onnx.SessionReleasedToZeroMb})",
        LocalFfmpegPhaseFallback ff =>
            $"LocalFfmpegFallback({ff.FilterMode} -> {Path.GetFileName(ff.InstrumentalPath)})",
        KaraokeStemFailure fail =>
            $"KaraokeStemFailure(fallbackDisabled={fail.FallbackDisabled}: {fail.Reason})"
    };

    public static bool IsStemSuccess(KaraokeStemOutcome outcome) => outcome switch
    {
        CloudGpuStemHit => true,
        LocalOnnxBurstStemHit => true,
        LocalFfmpegPhaseFallback => true,
        KaraokeStemFailure => false
    };

    public static string GetStemProviderTag(KaraokeStemOutcome outcome) => outcome switch
    {
        CloudGpuStemHit gpu => gpu.Provider,
        LocalOnnxBurstStemHit => "local-onnx-uvr-mdx-hq3",
        LocalFfmpegPhaseFallback => "local-offline-ffmpeg-karaoke",
        KaraokeStemFailure fail => fail.FallbackDisabled ? "cloud_gpu_unavailable_fallback_disabled" : "failed"
    };

    public static string FormatAffinityLaunchOutcome(GameAffinityLaunchOutcome outcome) => outcome switch
    {
        PreInstructionSuspendedAffinityApplied pre =>
            $"PreInstructionSuspended(PID {pre.ProcessId}, {pre.ExeName}, mask=0x{(long)pre.AppliedAffinityMask:X}, priority={pre.AppliedPriority})",
        PostLaunchAffinityApplied post =>
            $"PostLaunchAffinity(PID {post.ProcessId}, {post.ExeName}, mask={(post.AppliedAffinityMask.HasValue ? $"0x{(long)post.AppliedAffinityMask.Value:X}" : "default")}, priority={post.AppliedPriority})",
        AffinityNotRequestedOrLauncherStub stub =>
            $"StandardLaunch(PID {stub.ProcessId}, {stub.Target}: {stub.Reason})"
    };

    public static int GetLaunchedProcessId(GameAffinityLaunchOutcome outcome) => outcome switch
    {
        PreInstructionSuspendedAffinityApplied pre => pre.ProcessId,
        PostLaunchAffinityApplied post => post.ProcessId,
        AffinityNotRequestedOrLauncherStub stub => stub.ProcessId
    };
}
