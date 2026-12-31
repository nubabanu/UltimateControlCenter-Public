using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Numerics.Tensors;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace UltimateControlCenter.Services;

/// <summary>
/// 100% Offline Native C# Neural Karaoke Vocal Separator (UVR-MDX-NET-Inst_HQ_3 via OnnxRuntime 1.32.0).
/// Zero Python or PyTorch required: decodes stereo 44.1 kHz float32 audio, runs exact O(N log N)
/// mixed-radix (2^k, 3 * 2^k = 6144, and Bluestein Chirp-Z) Hann-windowed STFT -> overlapped
/// [1, 4, dimF, dimT] ONNX inference -> weighted overlap-add ISTFT -> stereo 16-bit WAV -> 256k MP3.
/// </summary>
public static class NativeOnnxVocalSeparator
{
    public const string ModelFileName = "UVR-MDX-NET-Inst_HQ_3.onnx";
    public const int TargetSampleRate = 44100;
    public const int DefaultDimF = 3072;
    public const int DefaultDimT = 256;
    public const int DefaultNFft = 6144;
    public const int DefaultHopLength = 1024;
    private const long MinValidDownloadedModelBytes = 10L * 1024L * 1024L;

    private static readonly string[] ModelDownloadUrls =
    {
        "https://github.com/TRvlvr/model_repo/releases/download/all_public_uvr_models/UVR-MDX-NET-Inst_HQ_3.onnx",
        "https://huggingface.co/TRvlvr/model_repo/resolve/main/mdx_model_data/mdx_c_configs/UVR-MDX-NET-Inst_HQ_3.onnx"
    };

    private static readonly HttpClient ModelDownloadHttp = CreateModelDownloadHttp();

    private static HttpClient CreateModelDownloadHttp()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 6);
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(180) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.UserAgent);
        return client;
    }

    private static readonly SemaphoreSlim SessionGate = new(1, 1);
    private static InferenceSession? _cachedSession;
    private static string _cachedSessionModelPath = "";
    private static bool _cachedSessionGameActive;
    private static string _activeBurstProviderMode = "";
    private static bool? _lastExecutedGameActiveState;

    private static readonly MethodInfo? DirectMlAppendMethod =
        typeof(SessionOptions).GetMethod("AppendExecutionProvider_DML", BindingFlags.Public | BindingFlags.Instance, binder: null, [typeof(int)], modifiers: null);

    public static Func<bool>? IsGameActiveProvider { get; set; }

    public static NeuralBurstExecutionPolicy BurstPolicy { get; } = new()
    {
        PreferDirectMlWhenGameIdle = true,
        DisposeSessionImmediatelyAfterBurst = true,
        MaxBurstThreads = Environment.ProcessorCount,
        IdleVramTargetMb = 0
    };

    private static bool EvaluateIsGameActiveSafe()
    {
        try
        {
            return IsGameActiveProvider?.Invoke() ?? false;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryAttachDirectMlExecutionProvider(SessionOptions opts, int deviceId = 0)
    {
        if (DirectMlAppendMethod == null)
            return false;

        try
        {
            DirectMlAppendMethod.Invoke(opts, [deviceId]);
            return true;
        }
        catch
        {
            // CPU-only onnxruntime.dll or headless VM without DX12 DirectML — degrade silently to full-core SIMD CPU.
            return false;
        }
    }

    public static SessionOptions BuildBurstSessionOptions(bool gameActive, out string providerMode)
    {
        var opts = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };

        if (!gameActive)
        {
            int intra = Math.Clamp(Environment.ProcessorCount, 2, Math.Max(2, BurstPolicy.MaxBurstThreads));
            int inter = Math.Clamp(Environment.ProcessorCount / 4, 1, 4);
            opts.ExecutionMode = ExecutionMode.ORT_PARALLEL;
            opts.IntraOpNumThreads = intra;
            opts.InterOpNumThreads = inter;
            opts.EnableMemoryPattern = true;
            opts.EnableCpuMemArena = true;

            bool dmlAttached = BurstPolicy.PreferDirectMlWhenGameIdle && TryAttachDirectMlExecutionProvider(opts, deviceId: 0);
            providerMode = dmlAttached
                ? $"DirectML-GPU0+ORT_PARALLEL({intra}T/{inter}I)"
                : $"CPU-AVX512-ORT_PARALLEL({intra}T/{inter}I)";
        }
        else
        {
            opts.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            opts.IntraOpNumThreads = 2;
            opts.InterOpNumThreads = 1;
            opts.EnableMemoryPattern = false;
            opts.EnableCpuMemArena = false;
            providerMode = "GameActive-Throttled-CPU-ORT_SEQUENTIAL(2T)";
        }

        return opts;
    }

    public static void ReleaseCachedSession()
    {
        SessionGate.Wait();
        try
        {
            ReleaseCachedSessionLocked();
        }
        finally
        {
            SessionGate.Release();
        }
    }

    private static void ReleaseCachedSessionLocked()
    {
        var existing = Interlocked.Exchange(ref _cachedSession, null);
        existing?.Dispose();
        _cachedSessionModelPath = "";
    }

    public static (bool IsSessionResidentInMemory, string ActiveBurstProviderMode) GetBurstTelemetryStatus()
    {
        bool resident = Volatile.Read(ref _cachedSession) != null;
        bool gameActiveNow = EvaluateIsGameActiveSafe();
        string recordedMode = Volatile.Read(ref _activeBurstProviderMode);

        if (!string.IsNullOrEmpty(recordedMode) && (resident || _lastExecutedGameActiveState == gameActiveNow))
        {
            string suffix = !resident && BurstPolicy.DisposeSessionImmediatelyAfterBurst ? " [Released-0MB]" : "";
            return (resident, recordedMode + suffix);
        }

        int intra = gameActiveNow ? 2 : Math.Clamp(Environment.ProcessorCount, 2, Math.Max(2, BurstPolicy.MaxBurstThreads));
        string plannedMode = gameActiveNow
            ? "GameActive-Throttled-CPU-ORT_SEQUENTIAL(2T)"
            : $"Idle-Burst-ORT_PARALLEL({intra}T; DirectML={(BurstPolicy.PreferDirectMlWhenGameIdle ? "Auto" : "Off")})";
        return (resident, plannedMode);
    }

    private static readonly ConcurrentDictionary<int, IFftPlan> FftPlanCache = new();
    private static readonly ConcurrentDictionary<int, float[]> HannWindowCache = new();

    public static string ResolvePrimaryModelPath() =>
        Path.Combine(ProcessRunner.GameToolsDir, "models", "uvr", ModelFileName);

    public static string? ResolveExistingModelPath()
    {
        string primary = ResolvePrimaryModelPath();
        if (File.Exists(primary) && new FileInfo(primary).Length > 0)
            return primary;

        if (!PcProfileManager.PortableIsolatedMode)
        {
            string bundled = Path.Combine(AppContext.BaseDirectory, "models", "uvr", ModelFileName);
            if (File.Exists(bundled) && new FileInfo(bundled).Length > 0)
                return bundled;
        }

        return null;
    }

    public static bool IsModelInstalled() => ResolveExistingModelPath() != null;

    /// <summary>
    /// Separates the instrumental karaoke stem locally via UVR-MDX-NET-Inst_HQ_3.onnx.
    /// Returns false cleanly (without throwing) when offline and the ONNX model is not installed,
    /// allowing callers to fall back to zero-download FFmpeg stereo phase cancellation.
    /// </summary>
    public static async Task<bool> TrySeparateInstrumentalAsync(
        string audioPath,
        string outInstrumentalMp3Path,
        string? ffmpegExe = null,
        ProcessRunner? runner = null,
        bool allowAutoDownload = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
            return false;
        if (string.IsNullOrWhiteSpace(outInstrumentalMp3Path))
            return false;

        try
        {
            bool gameActive = EvaluateIsGameActiveSafe();
            float[] instLeft;
            float[] instRight;
            int dimF;
            int dimT;
            int nFft;
            string activeMode;

            // Pre-check model availability before decoding audio so missing offline models fast-return in <1 ms
            if (!allowAutoDownload && ResolveExistingModelPath() == null)
                return false;

            var (left, right) = await DecodeToStereo44kFloat32Async(audioPath, ffmpegExe, runner, ct);
            if (left.Length < 64 || right.Length < 64)
                return false;

            ct.ThrowIfCancellationRequested();

            await SessionGate.WaitAsync(ct);
            try
            {
                var session = await EnsureSessionLoadedLockedAsync(allowAutoDownload, gameActive, runner, ct);
                if (session == null)
                    return false;

                activeMode = Volatile.Read(ref _activeBurstProviderMode);
                string inputName;
                (inputName, dimF, dimT, nFft) = InspectMdxModelDimensions(session);
                const int hop = DefaultHopLength;

                (instLeft, instRight) = RunMdxInstrumentalInference(
                    session,
                    inputName,
                    left,
                    right,
                    dimF,
                    dimT,
                    nFft,
                    hop,
                    ct);
            }
            finally
            {
                if (BurstPolicy.DisposeSessionImmediatelyAfterBurst)
                {
                    ReleaseCachedSessionLocked();
                }
                SessionGate.Release();
            }

            if (instLeft.Length == 0 || instRight.Length == 0)
                return false;

            string outDir = Path.GetDirectoryName(outInstrumentalMp3Path) ?? Path.GetTempPath();
            Directory.CreateDirectory(outDir);

            if (outInstrumentalMp3Path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                string tmpOutWav = outInstrumentalMp3Path + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    WriteStereoPcm16Wav(tmpOutWav, instLeft, instRight, TargetSampleRate);
                    File.Move(tmpOutWav, outInstrumentalMp3Path, overwrite: true);
                    return File.Exists(outInstrumentalMp3Path) && new FileInfo(outInstrumentalMp3Path).Length > 1024;
                }
                finally
                {
                    try { if (File.Exists(tmpOutWav)) File.Delete(tmpOutWav); } catch { }
                }
            }

            if (string.IsNullOrWhiteSpace(ffmpegExe) || !File.Exists(ffmpegExe))
                return false;

            string tempWav = Path.Combine(Path.GetTempPath(), $"ucc_uvr_mdx_{Guid.NewGuid():N}.wav");
            string tempMp3 = outInstrumentalMp3Path + $".{Guid.NewGuid():N}.tmp.mp3";
            try
            {
                WriteStereoPcm16Wav(tempWav, instLeft, instRight, TargetSampleRate);
                var encRunner = runner ?? new ProcessRunner();
                var encRes = await encRunner.RunProcessAsync(
                    ffmpegExe,
                    new[] { "-y", "-i", tempWav, "-vn", "-ar", "44100", "-ac", "2", "-b:a", "256k", tempMp3 },
                    timeoutMs: 180_000,
                    logActivity: runner != null,
                    logTitle: $"UVR-MDX-NET Encode 256k MP3: {Path.GetFileName(outInstrumentalMp3Path)}");

                if (!encRes.Ok || !File.Exists(tempMp3) || new FileInfo(tempMp3).Length <= 1024)
                    return false;

                File.Move(tempMp3, outInstrumentalMp3Path, overwrite: true);
                runner?.Log(
                    "UVR-MDX-NET",
                    $"Offline neural karaoke separation completed -> {Path.GetFileName(outInstrumentalMp3Path)} ({activeMode}, dimF={dimF}, dimT={dimT}, nFft={nFft}, releasedTo0Mb={BurstPolicy.DisposeSessionImmediatelyAfterBurst}).");
                return File.Exists(outInstrumentalMp3Path) && new FileInfo(outInstrumentalMp3Path).Length > 1024;
            }
            finally
            {
                try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { }
                try { if (File.Exists(tempMp3)) File.Delete(tempMp3); } catch { }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            runner?.Log("UVR-MDX-NET", $"Offline ONNX vocal separation skipped ({ex.Message}) — falling back cleanly.");
            return false;
        }
    }

    private static async Task<InferenceSession?> EnsureSessionLoadedLockedAsync(
        bool allowAutoDownload,
        bool gameActive,
        ProcessRunner? runner,
        CancellationToken ct)
    {
        try
        {
            string? existingPath = ResolveExistingModelPath();
            if (existingPath == null)
            {
                if (!allowAutoDownload || PcProfileManager.PortableIsolatedMode)
                    return null;

                existingPath = await TryAutoDownloadModelLockedAsync(runner, ct);
                if (string.IsNullOrEmpty(existingPath) || !File.Exists(existingPath))
                    return null;
            }

            if (_cachedSession != null &&
                _cachedSessionGameActive == gameActive &&
                string.Equals(_cachedSessionModelPath, existingPath, StringComparison.OrdinalIgnoreCase))
            {
                return _cachedSession;
            }

            ReleaseCachedSessionLocked();

            using var opts = BuildBurstSessionOptions(gameActive, out string providerMode);
            var created = new InferenceSession(existingPath, opts);
            Volatile.Write(ref _cachedSession, created);
            _cachedSessionModelPath = existingPath;
            _cachedSessionGameActive = gameActive;
            _lastExecutedGameActiveState = gameActive;
            Volatile.Write(ref _activeBurstProviderMode, providerMode);
            return created;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            runner?.Log("UVR-MDX-NET", $"Could not initialize ONNX InferenceSession: {ex.Message}");
            ReleaseCachedSessionLocked();
            return null;
        }
    }

    private static async Task<string?> TryAutoDownloadModelLockedAsync(ProcessRunner? runner, CancellationToken ct)
    {
        string destPath = ResolvePrimaryModelPath();
        string destDir = Path.GetDirectoryName(destPath)!;
        Directory.CreateDirectory(destDir);

        foreach (var url in ModelDownloadUrls)
        {
            string tmpPath = destPath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                runner?.Log("UVR-MDX-NET", $"Downloading {ModelFileName} for 100% offline neural karaoke separation...");
                using var resp = await ModelDownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!resp.IsSuccessStatusCode)
                    continue;

                await using (var net = await resp.Content.ReadAsStreamAsync(ct))
                await using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    await net.CopyToAsync(fs, 65536, ct);
                    await fs.FlushAsync(ct);
                    fs.Flush(true);
                }

                long downloadedBytes = new FileInfo(tmpPath).Length;
                if (downloadedBytes <= MinValidDownloadedModelBytes)
                    continue;

                File.Move(tmpPath, destPath, overwrite: true);
                runner?.Log("UVR-MDX-NET", $"Installed {ModelFileName} ({downloadedBytes / (1024.0 * 1024.0):0.0} MB).");
                return destPath;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Try next mirror cleanly
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }

        return null;
    }

    private static (string InputName, int DimF, int DimT, int NFft) InspectMdxModelDimensions(InferenceSession session)
    {
        var first = session.InputMetadata.First();
        string inputName = first.Key;
        int[] dims = first.Value.Dimensions;

        int dimF = (dims.Length >= 3 && dims[2] > 0) ? dims[2] : DefaultDimF;
        int dimT = (dims.Length >= 4 && dims[3] > 0) ? dims[3] : DefaultDimT;

        int nFft;
        if (dimF == 3072)
        {
            nFft = 6144;
        }
        else
        {
            int rawFft = Math.Max(512, dimF * 2);
            nFft = (IsPowerOfTwo(rawFft) || (rawFft % 3 == 0 && IsPowerOfTwo(rawFft / 3)))
                ? rawFft
                : (int)BitOperations.RoundUpToPowerOf2((uint)rawFft);
        }

        return (inputName, dimF, dimT, nFft);
    }

    private static async Task<(float[] Left, float[] Right)> DecodeToStereo44kFloat32Async(
        string audioPath,
        string? ffmpegExe,
        ProcessRunner? runner,
        CancellationToken ct)
    {
        // 1) Primary fast path via FFmpeg raw float32 stereo 44,100 Hz PCM
        if (!string.IsNullOrWhiteSpace(ffmpegExe) && File.Exists(ffmpegExe))
        {
            string tmpPcm = Path.Combine(Path.GetTempPath(), $"ucc_uvr_in_{Guid.NewGuid():N}.f32le");
            try
            {
                var decRunner = runner ?? new ProcessRunner();
                var ffRes = await decRunner.RunProcessAsync(
                    ffmpegExe,
                    new[] { "-y", "-i", audioPath, "-vn", "-ac", "2", "-ar", "44100", "-f", "f32le", "-acodec", "pcm_f32le", tmpPcm },
                    timeoutMs: 180_000,
                    logActivity: false);

                if (ffRes.Ok && File.Exists(tmpPcm))
                {
                    byte[] rawBytes = await File.ReadAllBytesAsync(tmpPcm, ct);
                    int totalFloats = rawBytes.Length / sizeof(float);
                    int frames = totalFloats / 2;
                    if (frames > 0)
                    {
                        ReadOnlySpan<float> interleaved = MemoryMarshal.Cast<byte, float>(rawBytes.AsSpan(0, frames * 2 * sizeof(float)));
                        float[] left = new float[frames];
                        float[] right = new float[frames];
                        for (int i = 0; i < frames; i++)
                        {
                            left[i] = interleaved[2 * i];
                            right[i] = interleaved[2 * i + 1];
                        }
                        return (left, right);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch { }
            finally
            {
                try { if (File.Exists(tmpPcm)) File.Delete(tmpPcm); } catch { }
            }
        }

        // 2) Pure C# NAudio fallback (AudioFileReader + WdlResamplingSampleProvider)
        using var reader = new AudioFileReader(audioPath);
        ISampleProvider provider = reader;
        if (provider.WaveFormat.Channels == 1)
        {
            provider = new MonoToStereoSampleProvider(provider);
        }
        if (provider.WaveFormat.SampleRate != TargetSampleRate)
        {
            provider = new WdlResamplingSampleProvider(provider, TargetSampleRate);
        }

        int channels = provider.WaveFormat.Channels;
        var leftList = new List<float>(TargetSampleRate * 60);
        var rightList = new List<float>(TargetSampleRate * 60);
        float[] readBuf = new float[16384 * Math.Max(1, channels)];
        int read;
        while ((read = provider.Read(readBuf.AsSpan())) > 0)
        {
            ct.ThrowIfCancellationRequested();
            int framesRead = read / channels;
            for (int f = 0; f < framesRead; f++)
            {
                int baseIdx = f * channels;
                float l = readBuf[baseIdx];
                float r = channels >= 2 ? readBuf[baseIdx + 1] : l;
                leftList.Add(l);
                rightList.Add(r);
            }
        }

        return (leftList.ToArray(), rightList.ToArray());
    }

    private static void WriteStereoPcm16Wav(string wavPath, ReadOnlySpan<float> left, ReadOnlySpan<float> right, int sampleRate)
    {
        int frames = Math.Min(left.Length, right.Length);
        const short channels = 2;
        const short bitsPerSample = 16;
        short blockAlign = (short)(channels * (bitsPerSample / 8));
        int byteRate = sampleRate * blockAlign;
        int dataBytes = frames * blockAlign;

        using var fs = new FileStream(wavPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        using var bw = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: true);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(byteRate);
        bw.Write(blockAlign);
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataBytes);

        byte[] chunkBytes = ArrayPool<byte>.Shared.Rent(16384 * blockAlign);
        try
        {
            int pos = 0;
            while (pos < frames)
            {
                int batch = Math.Min(16384, frames - pos);
                Span<short> pcm16 = MemoryMarshal.Cast<byte, short>(chunkBytes.AsSpan(0, batch * blockAlign));
                for (int i = 0; i < batch; i++)
                {
                    float l = Math.Clamp(left[pos + i], -1.0f, 1.0f);
                    float r = Math.Clamp(right[pos + i], -1.0f, 1.0f);
                    pcm16[2 * i] = (short)MathF.Round(l * 32767.0f);
                    pcm16[2 * i + 1] = (short)MathF.Round(r * 32767.0f);
                }
                fs.Write(chunkBytes, 0, batch * blockAlign);
                pos += batch;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunkBytes);
        }

        bw.Flush();
        fs.Flush(true);
    }

    private static (float[] InstLeft, float[] InstRight) RunMdxInstrumentalInference(
        InferenceSession session,
        string inputName,
        ReadOnlySpan<float> left,
        ReadOnlySpan<float> right,
        int dimF,
        int dimT,
        int nFft,
        int hop,
        CancellationToken ct)
    {
        int signalLen = Math.Min(left.Length, right.Length);
        if (signalLen == 0)
            return (Array.Empty<float>(), Array.Empty<float>());

        int activeBins = Math.Min(dimF, (nFft / 2) + 1);

        // Compute complex STFT [activeBins, numFrames] for Left and Right
        var (inLRe, inLIm, numFrames) = ComputeStft(left[..signalLen], nFft, hop, activeBins);
        var (inRRe, inRIm, _) = ComputeStft(right[..signalLen], nFft, hop, activeBins);

        float[] outLRe = new float[activeBins * numFrames];
        float[] outLIm = new float[activeBins * numFrames];
        float[] outRRe = new float[activeBins * numFrames];
        float[] outRIm = new float[activeBins * numFrames];
        float[] frameWeightSum = new float[numFrames];

        int fadeFrames = numFrames > dimT ? Math.Min(32, dimT / 4) : 0;
        int chunkStep = Math.Max(1, dimT - (fadeFrames * 2));
        float[] chunkWin = BuildChunkCrossfadeWindow(dimT, fadeFrames);

        int planeSize = dimF * dimT;
        float[] inputBuffer = new float[4 * planeSize];
        var inputTensor = new DenseTensor<float>(inputBuffer, new[] { 1, 4, dimF, dimT });
        var inputs = new[] { NamedOnnxValue.CreateFromTensor(inputName, inputTensor) };

        var chunkStarts = BuildChunkStarts(numFrames, dimT, chunkStep);

        foreach (int chunkStart in chunkStarts)
        {
            ct.ThrowIfCancellationRequested();
            Array.Clear(inputBuffer, 0, inputBuffer.Length);

            int validFrames = Math.Min(dimT, numFrames - chunkStart);
            int offLRe = 0;
            int offLIm = planeSize;
            int offRRe = 2 * planeSize;
            int offRIm = 3 * planeSize;

            for (int f = 0; f < activeBins; f++)
            {
                int srcRow = f * numFrames + chunkStart;
                int dstRow = f * dimT;
                inLRe.AsSpan(srcRow, validFrames).CopyTo(inputBuffer.AsSpan(offLRe + dstRow, validFrames));
                inLIm.AsSpan(srcRow, validFrames).CopyTo(inputBuffer.AsSpan(offLIm + dstRow, validFrames));
                inRRe.AsSpan(srcRow, validFrames).CopyTo(inputBuffer.AsSpan(offRRe + dstRow, validFrames));
                inRIm.AsSpan(srcRow, validFrames).CopyTo(inputBuffer.AsSpan(offRIm + dstRow, validFrames));
            }

            using var results = session.Run(inputs);
            var outTensor = results.First().AsTensor<float>();

            if (outTensor is DenseTensor<float> denseOut && denseOut.Buffer.Length >= 4 * planeSize)
            {
                ReadOnlySpan<float> outSpan = denseOut.Buffer.Span;
                for (int t = 0; t < validFrames; t++)
                {
                    frameWeightSum[chunkStart + t] += chunkWin[t];
                }

                for (int f = 0; f < activeBins; f++)
                {
                    int dstRow = f * numFrames + chunkStart;
                    int srcRow = f * dimT;
                    for (int t = 0; t < validFrames; t++)
                    {
                        float w = chunkWin[t];
                        outLRe[dstRow + t] += outSpan[offLRe + srcRow + t] * w;
                        outLIm[dstRow + t] += outSpan[offLIm + srcRow + t] * w;
                        outRRe[dstRow + t] += outSpan[offRRe + srcRow + t] * w;
                        outRIm[dstRow + t] += outSpan[offRIm + srcRow + t] * w;
                    }
                }
            }
            else
            {
                for (int t = 0; t < validFrames; t++)
                {
                    float w = chunkWin[t];
                    frameWeightSum[chunkStart + t] += w;
                    int dstT = chunkStart + t;
                    for (int f = 0; f < activeBins; f++)
                    {
                        int dstIdx = f * numFrames + dstT;
                        outLRe[dstIdx] += outTensor[0, 0, f, t] * w;
                        outLIm[dstIdx] += outTensor[0, 1, f, t] * w;
                        outRRe[dstIdx] += outTensor[0, 2, f, t] * w;
                        outRIm[dstIdx] += outTensor[0, 3, f, t] * w;
                    }
                }
            }
        }

        for (int t = 0; t < numFrames; t++)
        {
            float invW = frameWeightSum[t] > 1e-8f ? (1.0f / frameWeightSum[t]) : 1.0f;
            if (MathF.Abs(invW - 1.0f) <= 1e-6f) continue;
            for (int f = 0; f < activeBins; f++)
            {
                int idx = f * numFrames + t;
                outLRe[idx] *= invW;
                outLIm[idx] *= invW;
                outRRe[idx] *= invW;
                outRIm[idx] *= invW;
            }
        }

        float[] instLeft = ComputeIstft(outLRe, outLIm, numFrames, activeBins, nFft, hop, signalLen);
        float[] instRight = ComputeIstft(outRRe, outRIm, numFrames, activeBins, nFft, hop, signalLen);
        return (instLeft, instRight);
    }

    private static List<int> BuildChunkStarts(int numFrames, int dimT, int chunkStep)
    {
        var starts = new List<int>(Math.Max(1, (numFrames / chunkStep) + 2));
        if (numFrames <= dimT)
        {
            starts.Add(0);
            return starts;
        }

        for (int pos = 0; pos < numFrames; pos += chunkStep)
        {
            if (pos + dimT >= numFrames)
            {
                int tailStart = numFrames - dimT;
                if (starts.Count == 0 || starts[^1] != tailStart)
                    starts.Add(tailStart);
                break;
            }
            starts.Add(pos);
        }
        return starts;
    }

    private static float[] BuildChunkCrossfadeWindow(int dimT, int fadeFrames)
    {
        float[] win = new float[dimT];
        Array.Fill(win, 1.0f);
        if (fadeFrames <= 0)
            return win;

        for (int i = 0; i < fadeFrames; i++)
        {
            float w = (i + 1) / (float)(fadeFrames + 1);
            win[i] = w;
            win[dimT - 1 - i] = w;
        }
        return win;
    }

    /// <summary>
    /// Runs a full stereo Hann-windowed STFT -> ISTFT round-trip for unit test verification
    /// (supports mixed-radix nFft = 6144 = 3 * 2048, Radix-2 4096 / 8192, and arbitrary nFft via Bluestein).
    /// </summary>
    public static (float[] Left, float[] Right) StftIstftRoundTripForTest(
        ReadOnlySpan<float> left,
        ReadOnlySpan<float> right,
        int nFft = DefaultNFft,
        int hop = DefaultHopLength)
    {
        if (nFft < 4 || (nFft & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(nFft), "nFft must be a positive even integer >= 4.");
        if (hop < 1 || hop > nFft / 2)
            throw new ArgumentOutOfRangeException(nameof(hop), "hop must be in [1, nFft / 2].");

        float[] outL = RoundTripSingleChannel(left, nFft, hop);
        float[] outR = RoundTripSingleChannel(right, nFft, hop);
        return (outL, outR);
    }

    private static float[] RoundTripSingleChannel(ReadOnlySpan<float> signal, int nFft, int hop)
    {
        if (signal.IsEmpty)
            return Array.Empty<float>();

        int fullBins = (nFft / 2) + 1;
        var (specRe, specIm, numFrames) = ComputeStft(signal, nFft, hop, fullBins);
        return ComputeIstft(specRe, specIm, numFrames, fullBins, nFft, hop, signal.Length);
    }

    private static (float[] SpecRe, float[] SpecIm, int NumFrames) ComputeStft(
        ReadOnlySpan<float> signal,
        int nFft,
        int hop,
        int keepBins)
    {
        int len = signal.Length;
        int pad = nFft / 2;
        int basePaddedLen = len + (2 * pad);
        int rem = (basePaddedLen - nFft) % hop;
        int extraRight = rem == 0 ? 0 : (hop - rem);
        int totalPaddedLen = basePaddedLen + extraRight;
        int numFrames = 1 + ((totalPaddedLen - nFft) / hop);

        float[] window = GetPeriodicHannWindow(nFft);
        IFftPlan plan = GetFftPlan(nFft);

        float[] padded = ArrayPool<float>.Shared.Rent(totalPaddedLen);
        float[] frameRe = ArrayPool<float>.Shared.Rent(nFft);
        float[] frameIm = ArrayPool<float>.Shared.Rent(nFft);
        try
        {
            for (int i = 0; i < pad; i++)
                padded[i] = signal[ReflectIndex(i - pad, len)];

            signal.CopyTo(padded.AsSpan(pad, len));

            for (int i = 0; i < pad; i++)
                padded[pad + len + i] = signal[ReflectIndex(len + i, len)];

            if (extraRight > 0)
                Array.Clear(padded, basePaddedLen, extraRight);

            float[] specRe = new float[keepBins * numFrames];
            float[] specIm = new float[keepBins * numFrames];
            Span<float> reSpan = frameRe.AsSpan(0, nFft);
            Span<float> imSpan = frameIm.AsSpan(0, nFft);

            for (int t = 0; t < numFrames; t++)
            {
                int frameOffset = t * hop;
                TensorPrimitives.Multiply(padded.AsSpan(frameOffset, nFft), window, reSpan);
                imSpan.Clear();

                plan.ExecuteForward(reSpan, imSpan);

                for (int f = 0; f < keepBins; f++)
                {
                    int idx = f * numFrames + t;
                    specRe[idx] = reSpan[f];
                    specIm[idx] = imSpan[f];
                }
            }

            return (specRe, specIm, numFrames);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(padded);
            ArrayPool<float>.Shared.Return(frameRe);
            ArrayPool<float>.Shared.Return(frameIm);
        }
    }

    private static float[] ComputeIstft(
        ReadOnlySpan<float> specRe,
        ReadOnlySpan<float> specIm,
        int numFrames,
        int storedBins,
        int nFft,
        int hop,
        int targetLength)
    {
        if (targetLength <= 0 || numFrames <= 0)
            return Array.Empty<float>();

        int pad = nFft / 2;
        int halfFft = nFft / 2;
        int totalPaddedLen = nFft + ((numFrames - 1) * hop);

        float[] window = GetPeriodicHannWindow(nFft);
        IFftPlan plan = GetFftPlan(nFft);

        float[] outPadded = ArrayPool<float>.Shared.Rent(totalPaddedLen);
        float[] winSumSq = ArrayPool<float>.Shared.Rent(totalPaddedLen);
        float[] frameRe = ArrayPool<float>.Shared.Rent(nFft);
        float[] frameIm = ArrayPool<float>.Shared.Rent(nFft);
        float[] winSq = ArrayPool<float>.Shared.Rent(nFft);
        try
        {
            Array.Clear(outPadded, 0, totalPaddedLen);
            Array.Clear(winSumSq, 0, totalPaddedLen);

            Span<float> reSpan = frameRe.AsSpan(0, nFft);
            Span<float> imSpan = frameIm.AsSpan(0, nFft);
            Span<float> winSqSpan = winSq.AsSpan(0, nFft);
            TensorPrimitives.Multiply(window, window, winSqSpan);

            int copyBins = Math.Min(storedBins, halfFft + 1);

            for (int t = 0; t < numFrames; t++)
            {
                reSpan.Clear();
                imSpan.Clear();

                for (int f = 0; f < copyBins; f++)
                {
                    int idx = f * numFrames + t;
                    reSpan[f] = specRe[idx];
                    imSpan[f] = specIm[idx];
                }

                // DC and Nyquist bins of a real-valued time signal must be strictly real
                imSpan[0] = 0f;
                imSpan[halfFft] = 0f;

                // Restore Hermitian conjugate symmetry for negative frequencies
                for (int b = 1; b < halfFft; b++)
                {
                    reSpan[nFft - b] = reSpan[b];
                    imSpan[nFft - b] = -imSpan[b];
                }

                ExecuteInverseWithPlan(plan, reSpan, imSpan);

                int frameOffset = t * hop;
                Span<float> dstOut = outPadded.AsSpan(frameOffset, nFft);
                Span<float> dstWin = winSumSq.AsSpan(frameOffset, nFft);

                // Overlap-add synthesis: dstOut += reSpan * window; dstWin += window^2
                TensorPrimitives.Multiply(reSpan, window, imSpan);
                TensorPrimitives.Add(dstOut, imSpan, dstOut);
                TensorPrimitives.Add(dstWin, winSqSpan, dstWin);
            }

            float[] result = new float[targetLength];
            int avail = Math.Min(targetLength, Math.Max(0, totalPaddedLen - pad));
            for (int i = 0; i < avail; i++)
            {
                float denom = winSumSq[pad + i];
                result[i] = denom > 1e-8f ? (outPadded[pad + i] / denom) : 0f;
            }
            return result;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(outPadded);
            ArrayPool<float>.Shared.Return(winSumSq);
            ArrayPool<float>.Shared.Return(frameRe);
            ArrayPool<float>.Shared.Return(frameIm);
            ArrayPool<float>.Shared.Return(winSq);
        }
    }

    private static int ReflectIndex(int idx, int len)
    {
        if (len <= 1) return 0;
        int period = 2 * (len - 1);
        int m = idx % period;
        if (m < 0) m += period;
        return m < len ? m : (period - m);
    }

    private static float[] GetPeriodicHannWindow(int nFft) =>
        HannWindowCache.GetOrAdd(nFft, static n =>
        {
            float[] w = new float[n];
            double scale = 2.0 * Math.PI / n;
            for (int i = 0; i < n; i++)
                w[i] = (float)(0.5 * (1.0 - Math.Cos(scale * i)));
            return w;
        });

    // =========================================================================
    // EXACT O(N log N) PURE C# MIXED-RADIX (2^k, 3 * 2^k) + BLUESTEIN FFT/IFFT
    // =========================================================================

    public static void FftInPlace(Span<float> real, Span<float> imag)
    {
        if (real.Length != imag.Length)
            throw new ArgumentException("Real and imaginary buffers must have identical length.");
        if (real.Length <= 1)
            return;

        GetFftPlan(real.Length).ExecuteForward(real, imag);
    }

    public static void IfftInPlace(Span<float> real, Span<float> imag)
    {
        if (real.Length != imag.Length)
            throw new ArgumentException("Real and imaginary buffers must have identical length.");
        if (real.Length <= 1)
            return;

        ExecuteInverseWithPlan(GetFftPlan(real.Length), real, imag);
    }

    private static void ExecuteInverseWithPlan(IFftPlan plan, Span<float> real, Span<float> imag)
    {
        int n = real.Length;
        // IDFT(X) = conj(DFT(conj(X))) / N
        TensorPrimitives.Multiply(imag, -1.0f, imag);
        plan.ExecuteForward(real, imag);
        float invN = 1.0f / n;
        TensorPrimitives.Multiply(real, invN, real);
        TensorPrimitives.Multiply(imag, -invN, imag);
    }

    private static bool IsPowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;

    private static IFftPlan GetFftPlan(int n) =>
        FftPlanCache.GetOrAdd(n, static size =>
        {
            if (size <= 1)
                return IdentityFftPlan.Instance;
            if (IsPowerOfTwo(size))
                return new Radix2FftPlan(size);
            if (size % 3 == 0 && IsPowerOfTwo(size / 3))
                return new Radix3TimesPow2FftPlan(size);
            return new BluesteinFftPlan(size);
        });

    private interface IFftPlan
    {
        void ExecuteForward(Span<float> real, Span<float> imag);
    }

    private sealed class IdentityFftPlan : IFftPlan
    {
        public static readonly IdentityFftPlan Instance = new();
        public void ExecuteForward(Span<float> real, Span<float> imag) { }
    }

    private sealed class Radix2FftPlan : IFftPlan
    {
        private readonly int _n;
        private readonly int[] _bitRev;
        private readonly float[] _cosTable;
        private readonly float[] _sinTable;

        public Radix2FftPlan(int n)
        {
            _n = n;
            int bits = BitOperations.Log2((uint)n);
            _bitRev = new int[n];
            for (int i = 0; i < n; i++)
            {
                int rev = 0;
                int val = i;
                for (int b = 0; b < bits; b++)
                {
                    rev = (rev << 1) | (val & 1);
                    val >>= 1;
                }
                _bitRev[i] = rev;
            }

            int half = n >> 1;
            _cosTable = new float[half];
            _sinTable = new float[half];
            double stepAngle = -2.0 * Math.PI / n;
            for (int k = 0; k < half; k++)
            {
                double angle = stepAngle * k;
                _cosTable[k] = (float)Math.Cos(angle);
                _sinTable[k] = (float)Math.Sin(angle);
            }
        }

        public void ExecuteForward(Span<float> real, Span<float> imag)
        {
            int n = _n;
            int[] bitRev = _bitRev;
            for (int i = 0; i < n; i++)
            {
                int j = bitRev[i];
                if (i < j)
                {
                    (real[i], real[j]) = (real[j], real[i]);
                    (imag[i], imag[j]) = (imag[j], imag[i]);
                }
            }

            float[] cosTab = _cosTable;
            float[] sinTab = _sinTable;
            for (int len = 2; len <= n; len <<= 1)
            {
                int half = len >> 1;
                int step = n / len;
                for (int i = 0; i < n; i += len)
                {
                    int twIdx = 0;
                    for (int j = 0; j < half; j++, twIdx += step)
                    {
                        float wr = cosTab[twIdx];
                        float wi = sinTab[twIdx];
                        int uIdx = i + j;
                        int vIdx = uIdx + half;

                        float rv = real[vIdx];
                        float iv = imag[vIdx];
                        float vr = rv * wr - iv * wi;
                        float vi = rv * wi + iv * wr;

                        float ur = real[uIdx];
                        float ui = imag[uIdx];
                        real[uIdx] = ur + vr;
                        imag[uIdx] = ui + vi;
                        real[vIdx] = ur - vr;
                        imag[vIdx] = ui - vi;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Exact O(N log N) Cooley-Tukey Mixed-Radix FFT for N = 3 * 2^k (e.g. nFft = 6144 = 3 * 2048).
    /// Decomposes into three 2^k Radix-2 sub-FFTs + one linear Radix-3 butterfly pass.
    /// </summary>
    private sealed class Radix3TimesPow2FftPlan : IFftPlan
    {
        private const float Half = 0.5f;
        private const float Sqrt3Over2 = 0.8660254037844386f;

        private readonly int _m;
        private readonly Radix2FftPlan _subPlan;
        private readonly float[] _tw1Re;
        private readonly float[] _tw1Im;
        private readonly float[] _tw2Re;
        private readonly float[] _tw2Im;

        public Radix3TimesPow2FftPlan(int n)
        {
            _m = n / 3;
            _subPlan = new Radix2FftPlan(_m);
            _tw1Re = new float[_m];
            _tw1Im = new float[_m];
            _tw2Re = new float[_m];
            _tw2Im = new float[_m];

            double baseAngle = -2.0 * Math.PI / n;
            for (int m = 0; m < _m; m++)
            {
                double a1 = baseAngle * m;
                double a2 = a1 * 2.0;
                _tw1Re[m] = (float)Math.Cos(a1);
                _tw1Im[m] = (float)Math.Sin(a1);
                _tw2Re[m] = (float)Math.Cos(a2);
                _tw2Im[m] = (float)Math.Sin(a2);
            }
        }

        public void ExecuteForward(Span<float> real, Span<float> imag)
        {
            int m = _m;
            float[] scratch = ArrayPool<float>.Shared.Rent(6 * m);
            try
            {
                Span<float> aRe = scratch.AsSpan(0, m);
                Span<float> aIm = scratch.AsSpan(m, m);
                Span<float> bRe = scratch.AsSpan(2 * m, m);
                Span<float> bIm = scratch.AsSpan(3 * m, m);
                Span<float> cRe = scratch.AsSpan(4 * m, m);
                Span<float> cIm = scratch.AsSpan(5 * m, m);

                for (int i = 0; i < m; i++)
                {
                    int idx = 3 * i;
                    aRe[i] = real[idx];
                    aIm[i] = imag[idx];
                    bRe[i] = real[idx + 1];
                    bIm[i] = imag[idx + 1];
                    cRe[i] = real[idx + 2];
                    cIm[i] = imag[idx + 2];
                }

                _subPlan.ExecuteForward(aRe, aIm);
                _subPlan.ExecuteForward(bRe, bIm);
                _subPlan.ExecuteForward(cRe, cIm);

                int twoM = 2 * m;
                for (int k = 0; k < m; k++)
                {
                    float ar = aRe[k];
                    float ai = aIm[k];

                    float w1r = _tw1Re[k];
                    float w1i = _tw1Im[k];
                    float br = bRe[k] * w1r - bIm[k] * w1i;
                    float bi = bRe[k] * w1i + bIm[k] * w1r;

                    float w2r = _tw2Re[k];
                    float w2i = _tw2Im[k];
                    float cr = cRe[k] * w2r - cIm[k] * w2i;
                    float ci = cRe[k] * w2i + cIm[k] * w2r;

                    float sr = br + cr;
                    float si = bi + ci;
                    float dr = br - cr;
                    float di = bi - ci;

                    float baseR = ar - Half * sr;
                    float baseI = ai - Half * si;

                    // -i * (sqrt(3)/2) * (dr + i*di) = (sqrt(3)/2) * (di - i*dr)
                    float rotR = Sqrt3Over2 * di;
                    float rotI = -Sqrt3Over2 * dr;

                    real[k] = ar + sr;
                    imag[k] = ai + si;

                    real[k + m] = baseR + rotR;
                    imag[k + m] = baseI + rotI;

                    real[k + twoM] = baseR - rotR;
                    imag[k + twoM] = baseI - rotI;
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(scratch);
            }
        }
    }

    /// <summary>
    /// Exact O(N log N) Bluestein Chirp-Z FFT for any arbitrary integer length N.
    /// </summary>
    private sealed class BluesteinFftPlan : IFftPlan
    {
        private readonly int _n;
        private readonly int _m;
        private readonly Radix2FftPlan _convPlan;
        private readonly float[] _chirpRe;
        private readonly float[] _chirpIm;
        private readonly float[] _filterFftRe;
        private readonly float[] _filterFftIm;

        public BluesteinFftPlan(int n)
        {
            _n = n;
            _m = (int)BitOperations.RoundUpToPowerOf2((uint)(2 * n - 1));
            _convPlan = new Radix2FftPlan(_m);
            _chirpRe = new float[n];
            _chirpIm = new float[n];

            long twoN = 2L * n;
            for (int k = 0; k < n; k++)
            {
                long k2Mod = ((long)k * k) % twoN;
                double angle = -Math.PI * k2Mod / n;
                _chirpRe[k] = (float)Math.Cos(angle);
                _chirpIm[k] = (float)Math.Sin(angle);
            }

            _filterFftRe = new float[_m];
            _filterFftIm = new float[_m];
            _filterFftRe[0] = _chirpRe[0];
            _filterFftIm[0] = -_chirpIm[0];
            for (int k = 1; k < n; k++)
            {
                float cr = _chirpRe[k];
                float ci = -_chirpIm[k];
                _filterFftRe[k] = cr;
                _filterFftIm[k] = ci;
                _filterFftRe[_m - k] = cr;
                _filterFftIm[_m - k] = ci;
            }
            _convPlan.ExecuteForward(_filterFftRe, _filterFftIm);
        }

        public void ExecuteForward(Span<float> real, Span<float> imag)
        {
            int n = _n;
            int m = _m;
            float[] scratch = ArrayPool<float>.Shared.Rent(2 * m);
            try
            {
                Span<float> aRe = scratch.AsSpan(0, m);
                Span<float> aIm = scratch.AsSpan(m, m);
                aRe.Clear();
                aIm.Clear();

                for (int i = 0; i < n; i++)
                {
                    float wr = _chirpRe[i];
                    float wi = _chirpIm[i];
                    float xr = real[i];
                    float xi = imag[i];
                    aRe[i] = xr * wr - xi * wi;
                    aIm[i] = xr * wi + xi * wr;
                }

                _convPlan.ExecuteForward(aRe, aIm);

                for (int i = 0; i < m; i++)
                {
                    float ar = aRe[i];
                    float ai = aIm[i];
                    float br = _filterFftRe[i];
                    float bi = _filterFftIm[i];
                    aRe[i] = ar * br - ai * bi;
                    aIm[i] = ar * bi + ai * br;
                }

                ExecuteInverseWithPlan(_convPlan, aRe, aIm);

                for (int k = 0; k < n; k++)
                {
                    float wr = _chirpRe[k];
                    float wi = _chirpIm[k];
                    float cr = aRe[k];
                    float ci = aIm[k];
                    real[k] = cr * wr - ci * wi;
                    imag[k] = cr * wi + ci * wr;
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(scratch);
            }
        }
    }
}
