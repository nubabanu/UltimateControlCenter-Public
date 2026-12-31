using System.Diagnostics;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class DotNet11CSharp15AndModernJsUnlockTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "UltimateControlCenter.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate ControlCenter repo root.");
    }

    [Fact]
    public void NativeBclZstandard_DictionaryTraining_AndZeroCopyReadOnlyMemoryStream_RoundTrip()
    {
        var samples = Enumerable.Range(1, 24)
            .Select(i => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(
                $$"""{"id":"game_{{i}}","hdrStatus":"RenoDX Native HDR","upscaler":"FSR 4 INT8","rtssVrrCap":230,"coOp":true}"""))
            .ToList();

        using var dict = FastCompressionHelper.TrainDictionary(samples, maxDictionarySize: 8192);
        byte[] target = Encoding.UTF8.GetBytes(
            """{"id":"game_999","hdrStatus":"RenoDX Native HDR","upscaler":"FSR 4 INT8","rtssVrrCap":460,"coOp":true}""");

        byte[] compressedWithDict = FastCompressionHelper.CompressWithDictionary(target, dict, level: 3);
        Assert.True(FastCompressionHelper.IsZstdPayload(compressedWithDict));

        byte[] restoredFromDict = FastCompressionHelper.DecompressWithDictionary((ReadOnlyMemory<byte>)compressedWithDict, dict);
        Assert.Equal(target, restoredFromDict);

        // Zero-copy ReadOnlyMemory<byte> slice decompression without .ToArray() copy
        byte[] paddedBuffer = new byte[compressedWithDict.Length + 16];
        Buffer.BlockCopy(compressedWithDict, 0, paddedBuffer, 8, compressedWithDict.Length);
        ReadOnlyMemory<byte> slice = paddedBuffer.AsMemory(8, compressedWithDict.Length);
        Assert.Equal(target, FastCompressionHelper.DecompressWithDictionary(slice, dict));

        byte[] plainZstd = FastCompressionHelper.CompressZstd(target, level: 3);
        ReadOnlyMemory<byte> plainSlice = plainZstd.AsMemory();
        Assert.Equal(target, FastCompressionHelper.DecompressAuto(plainSlice));
    }

    [Fact]
    public async Task UccJsonSourceGenerator_PipeReader_AndJsonLinesStreaming_WorkEndToEnd()
    {
        var ev = new LiveAppEvent
        {
            Id = "ev_1035",
            Category = "action_applied",
            Title = "Zero-Race Game Affinity Applied",
            Summary = "Pinned before instruction 1 via StartSuspended",
            Severity = "success",
            Source = "ProcessRunner"
        };

        string json = System.Text.Json.JsonSerializer.Serialize(ev, UccJsonContext.Default.LiveAppEvent);
        Assert.Contains("Zero-Race Game Affinity Applied", json);

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(json));
        await pipe.Writer.CompleteAsync();

        var fromPipe = await UccJson.DeserializeFromPipeAsync<LiveAppEvent>(pipe.Reader);
        Assert.NotNull(fromPipe);
        Assert.Equal("ev_1035", fromPipe!.Id);
        Assert.Equal("action_applied", fromPipe.Category);

        static async IAsyncEnumerable<Dictionary<string, string>> YieldLines()
        {
            yield return new Dictionary<string, string> { ["k"] = "one" };
            await Task.Yield();
            yield return new Dictionary<string, string> { ["k"] = "two" };
        }

        using var ms = new MemoryStream();
        await UccJson.SerializeJsonLinesAsync(ms, YieldLines());
        string jsonl = Encoding.UTF8.GetString(ms.ToArray());
        Assert.Contains("\"one\"", jsonl);
        Assert.Contains("\"two\"", jsonl);
    }

    [Fact]
    public void X25519DiffieHellman_PerfectForwardSecrecy_RoomAndPackKeyWrapping_RoundTripsAndRejectsTampering()
    {
        Assert.True(X25519ForwardSecrecyHelper.IsSupported);

        var (alicePub, alicePriv) = X25519ForwardSecrecyHelper.GenerateKeyPair();
        var (bobPub, bobPriv) = X25519ForwardSecrecyHelper.GenerateKeyPair();
        using (alicePriv)
        using (bobPriv)
        {
            byte[] aad = "room:coop_lobby_42"u8.ToArray();
            string secretMsg = "ucc-party://100.64.0.37:47890/forward-secret-key?lang=tr-de";

            string sealedEnv = X25519ForwardSecrecyHelper.SealUtf8ToBase64Url(secretMsg, bobPub, aad);
            string opened = X25519ForwardSecrecyHelper.OpenBase64UrlToUtf8(sealedEnv, bobPriv, aad);
            Assert.Equal(secretMsg, opened);

            // Wrong recipient private key or wrong AAD must fail authentication closed
            Assert.ThrowsAny<CryptographicException>(() =>
                X25519ForwardSecrecyHelper.OpenBase64UrlToUtf8(sealedEnv, alicePriv, aad));
            Assert.ThrowsAny<CryptographicException>(() =>
                X25519ForwardSecrecyHelper.OpenBase64UrlToUtf8(sealedEnv, bobPriv, "room:wrong"u8));

            // Co-Op Pack X25519 peer key wrapping
            string wrappedPackKey = Wave3PartyPacksAndStreamingService.WrapPackKeyForPeerX25519("uccpk_0123456789abcdef", bobPub, "pk_77");
            string unwrappedPackKey = Wave3PartyPacksAndStreamingService.UnwrapPackKeyFromPeerX25519(wrappedPackKey, bobPriv, "pk_77");
            Assert.Equal("uccpk_0123456789abcdef", unwrappedPackKey);
        }

        var runner = new ProcessRunner();
        using var cloudA = new CloudPartyAndSyncService(runner);
        using var cloudB = new CloudPartyAndSyncService(runner);
        string pubB = cloudB.GetLocalX25519PublicKeyBase64();
        string sealedRoom = cloudA.SealForwardSecretRoomPayload("{\"watch\":\"Dune Part Two\"}", pubB);
        Assert.Equal("{\"watch\":\"Dune Part Two\"}", cloudB.OpenForwardSecretRoomPayload(sealedRoom));
    }

    [Fact]
    public async Task DotNet11Process_SafeProcessHandleFastProbe_RunAndCaptureText_AndSuspendedPreInstructionAffinity()
    {
        Assert.True(ProcessRunner.IsProcessRunningFast(Environment.ProcessId));
        Assert.False(ProcessRunner.IsProcessRunningFast(-1));
        Assert.False(ProcessRunner.IsProcessRunningFast(999_999_991));

        string cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var cap = await ProcessRunner.RunAndCaptureTextFastAsync(cmdExe, new[] { "/c", "echo", "UCC_NET11_PROC_OK" }, timeoutMs: 10_000);
        Assert.True(cap.Ok);
        Assert.Contains("UCC_NET11_PROC_OK", cap.StdOut);

        var outcome = ProcessRunner.LaunchWithPreInstructionAffinity(
            cmdExe,
            new[] { "/c", "exit", "0" },
            cpuAffinityMask: 1,
            priority: ProcessPriorityClass.BelowNormal);

        int pid = CSharp15DomainUnionFormatters.GetLaunchedProcessId(outcome);
        Assert.True(pid > 0);
        Assert.Contains("cmd", CSharp15DomainUnionFormatters.FormatAffinityLaunchOutcome(outcome), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CSharp15Unions_FieldKeyword_NullConditionalAssignment_ModernLinq_AndOnnxBurstZeroIdleVram()
    {
        // C# 15 Union exhaustive switch formatting
        AiRouteOutcome localHit = new LocalLemonadeRouteHit("Qwen3.6-35B-A3B", "http://127.0.0.1:18080", true, 4);
        AiRouteOutcome cloudHit = new CloudTurboRouteHit("groq", "Groq LPU", "llama-3.3-70b", false);
        Assert.True(CSharp15DomainUnionFormatters.IsLocalOrOffline(localHit));
        Assert.False(CSharp15DomainUnionFormatters.IsLocalOrOffline(cloudHit));
        Assert.Contains("Qwen3.6-35B-A3B", CSharp15DomainUnionFormatters.FormatRouteOutcome(localHit));

        KaraokeStemOutcome stemHit = Wave5CloudPerksAndEcosystemService.ClassifyKaraokeStemOutcome(
            ok: true, provider: "local-onnx-uvr-mdx-hq3", instrumentalPath: "song.instrumental.mp3", outputBytes: 4_096_000);
        Assert.True(CSharp15DomainUnionFormatters.IsStemSuccess(stemHit));
        Assert.Contains("local-onnx", CSharp15DomainUnionFormatters.GetStemProviderTag(stemHit), StringComparison.OrdinalIgnoreCase);

        // C# 14 field keyword clamping + null-conditional assignment + C# 15 [with(capacity:)]
        var policy = new NeuralBurstExecutionPolicy { MaxBurstThreads = 999, IdleVramTargetMb = -50 };
        Assert.Equal(64, policy.MaxBurstThreads);
        Assert.Equal(0, policy.IdleVramTargetMb);

        var notes = NeuralBurstExecutionPolicy.ApplyOptionalOverrides(policy, maxBurstThreads: 12, idleVramTargetMb: 0, initial: new[] { "boot" });
        Assert.Equal(12, policy.MaxBurstThreads);
        Assert.Contains("boot", notes);
        var nullNotes = NeuralBurstExecutionPolicy.ApplyOptionalOverrides(null, maxBurstThreads: 8);
        Assert.NotNull(nullNotes);

        // Modern .NET 11 LINQ CountBy / AggregateBy / Shuffle / Index
        var items = new[]
        {
            (Name: "BG3", Genres: (IEnumerable<string>)new[] { "RPG", "Co-Op" }, Hours: 120.0),
            (Name: "KCD2", Genres: (IEnumerable<string>)new[] { "RPG" }, Hours: 80.0),
            (Name: "Split Fiction", Genres: (IEnumerable<string>)new[] { "Co-Op", "Action" }, Hours: 30.0)
        };
        var (counts, weights, picks) = TasteDiscoveryAndSpaceService.SummarizeAndSpinRoulette(
            items, x => x.Genres, x => x.Hours, rouletteTake: 2);
        Assert.Equal(2, counts["RPG"]);
        Assert.Equal(200.0, weights["RPG"]);
        Assert.Equal(2, picks.Count);
        Assert.Equal(0, picks[0].RouletteSlot);
        Assert.Equal(1, picks[1].RouletteSlot);

        // On-Demand ONNX Burst options vs Game-Active throttled options + 0 MB idle release
        using (var idleOpts = NativeOnnxVocalSeparator.BuildBurstSessionOptions(gameActive: false, out string idleMode))
        {
            Assert.Equal(ExecutionMode.ORT_PARALLEL, idleOpts.ExecutionMode);
            Assert.False(string.IsNullOrWhiteSpace(idleMode));
        }
        using (var gameOpts = NativeOnnxVocalSeparator.BuildBurstSessionOptions(gameActive: true, out _))
        {
            Assert.Equal(ExecutionMode.ORT_SEQUENTIAL, gameOpts.ExecutionMode);
        }
        NativeOnnxVocalSeparator.ReleaseCachedSession();
        Assert.False(NativeOnnxVocalSeparator.GetBurstTelemetryStatus().IsSessionResidentInMemory);
    }

    [Fact]
    public void RuntimeAsync_KestrelZstd_WebView2SharedBuffer_MarkRaw_Es2026FacetWorker_AndLightningCss_Invariants()
    {
        string root = FindRepoRoot();

        string csproj = File.ReadAllText(Path.Combine(root, "src", "UltimateControlCenter.csproj"));
        Assert.Contains("<Features>runtime-async=on</Features>", csproj);
        Assert.DoesNotContain("ZstdSharp", csproj);

        foreach (string csFile in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("using ZstdSharp", File.ReadAllText(csFile));
        }

        string programCs = File.ReadAllText(Path.Combine(root, "src", "Program.cs"));
        Assert.Contains("ZstandardCompressionProvider", programCs);
        Assert.Contains(".ShortCircuit()", programCs);
        Assert.Contains("SetVirtualHostNameToFolderMapping", programCs);
        Assert.Contains("ReadOnlyMemoryStream", programCs);
        Assert.Contains("PostSharedBufferToScript", programCs);

        string viteCfg = File.ReadAllText(Path.Combine(root, "ui-src", "vite.config.js"));
        Assert.Contains("lightningcss", viteCfg);

        string appStore = File.ReadAllText(Path.Combine(root, "ui-src", "src", "stores", "appStore.js"));
        Assert.Contains("markRaw", appStore);
        Assert.Contains("freezeCatalogItemsRaw", appStore);
        Assert.Contains("startViewTransition", appStore);
        Assert.Contains("sharedbufferreceived", appStore);

        string facetEngine = File.ReadAllText(Path.Combine(root, "ui-src", "src", "utils", "facetEngine.js"));
        Assert.Contains("isDisjointFrom", facetEngine);
        Assert.Contains("isSubsetOf", facetEngine);
        Assert.Contains("Object.groupBy", facetEngine);
        Assert.Contains("Iterator.from", facetEngine);
        Assert.Contains("RegExp.escape", facetEngine);
        Assert.Contains("computeFacetCountsAsync", facetEngine);
        Assert.True(File.Exists(Path.Combine(root, "ui-src", "src", "utils", "facet.worker.js")));

        string mlStats = File.ReadAllText(Path.Combine(root, "ui-src", "src", "utils", "mlStats.js"));
        Assert.Contains("Math.sumPrecise", mlStats);

        string visPoll = File.ReadAllText(Path.Combine(root, "ui-src", "src", "utils", "visibilityPoll.js"));
        Assert.Contains("startVisibilityAwarePoll", visPoll);

        string themeCss = File.ReadAllText(Path.Combine(root, "ui-src", "src", "styles", "theme.css"));
        Assert.Contains("content-visibility: auto", themeCss);
        Assert.Contains("::view-transition-old(root)", themeCss);
    }
}
